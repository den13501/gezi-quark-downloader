// GeZi 鸽子下载器
// Copyright (C) 2026 GeZi contributors
// SPDX-License-Identifier: AGPL-3.0-or-later
//
// 取流实现：HTTP/2 多路复用（WinHTTP + WinHttpHandler）。
//
// 为什么要有它：
//   现在的 h1 实现每个分片占一条 TCP。512 路并发 = 512 条连接到 CDN，
//   启动瞬间要打 512 次 TLS 握手，代理/路由器/网卡全在这里排队，
//   用户体感就是「一开始卡住、速度曲线一蹦一蹦」。
//   夸克下载 CDN 实测支持 h2：ALPN 协商到 h2，服务端给 128 条并发流/连接、
//   16MB 最大帧。也就是说 4 条 TCP 就够承载 512 路分片。
//
// 为什么是 4 条连接：
//   .NET Framework 版 WinHttpHandler 没有 EnableMultipleHttp2Connections，
//   一个 handler 只会开一条 h2 连接。要 128×N 条流就得自己建 N 个 handler，
//   这里取 4 个（4×128 = 512，正好覆盖默认并发）。
//
// ⚠️ 这是**可选**通道，默认不启用（见 FusionDownloader 里 job.UseH2 的判断）。
//    环境变量 GEZI_H2=1 才切过来，为的是能和 h1 直接对比、出问题一键退回。

using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using GeZi.Core.Support;

namespace GeZi.DownloadEngine.Transport
{
    /// <summary>
    /// 基于 <see cref="WinHttpHandler"/> 的 HTTP/2 取流实现。
    /// </summary>
    public sealed class H2ChunkTransport : IChunkTransport
    {
        /// <summary>共享单例。</summary>
        public static readonly H2ChunkTransport Instance = new H2ChunkTransport();

        /// <summary>
        /// 每个 host 开几条 h2 连接。4 × 128 条流 = 512，与默认并发档位对齐。
        /// </summary>
        private const int ConnectionsPerHost = 4;

        private readonly object _gate = new object();
        private readonly Dictionary<string, HttpClient[]> _byHost =
            new Dictionary<string, HttpClient[]>(StringComparer.OrdinalIgnoreCase);
        private int _rr;

        /// <inheritdoc />
        public string Name
        {
            get { return "h2"; }
        }

        /// <summary>
        /// 按 host 轮询取一条连接。
        /// <para>
        /// 相同 host 的分片会被摊到 4 条连接上，每条连接各自跑满 128 条流；
        /// 不同 host（多 CDN 节点）各有一组，互不干扰。
        /// </para>
        /// </summary>
        private HttpClient Pick(string host)
        {
            HttpClient[] arr;
            lock (_gate)
            {
                if (!_byHost.TryGetValue(host, out arr))
                {
                    arr = new HttpClient[ConnectionsPerHost];
                    for (int i = 0; i < arr.Length; i++)
                    {
                        var handler = new WinHttpHandler();
                        // 不解压：量的是原始载荷，与 h1 通道行为一致。
                        handler.AutomaticDecompression = DecompressionMethods.None;
                        handler.SendTimeout = TimeSpan.FromSeconds(30);
                        handler.ReceiveHeadersTimeout = TimeSpan.FromSeconds(30);
                        // 读数据超时给足：大分片在弱网下慢是正常的，由分片看门狗判定卡死，
                        // 这里只防「连接彻底没响应」。
                        handler.ReceiveDataTimeout = TimeSpan.FromSeconds(60);

                        var client = new HttpClient(handler);
                        // 请求级超时交给 handler 的四个超时；HttpClient 自己的超时会把
                        // 长时间传输的请求整体掐掉，正是 h1 通道被慢连接拖垮的原因之一。
                        client.Timeout = Timeout.InfiniteTimeSpan;
                        arr[i] = client;
                    }
                    _byHost[host] = arr;
                }
            }

            int n = Interlocked.Increment(ref _rr);
            return arr[(n & int.MaxValue) % arr.Length];
        }

        /// <inheritdoc />
        public async Task<ChunkResponse> OpenAsync(ChunkRequest request, CancellationToken cancel)
        {
            if (request == null) throw new ArgumentNullException("request");

            var req = new HttpRequestMessage(HttpMethod.Get, request.Url);
            // 只有显式要 2.0，WinHTTP 才会去谈 ALPN；服务端不支持时它会自动退 h1.1，
            // 所以这里不需要自己探测协议版本。
            req.Version = new Version(2, 0);

            if (request.End >= request.Start)
                req.Headers.TryAddWithoutValidation("Range", "bytes=" + request.Start + "-" + request.End);
            else if (request.Start > 0)
                req.Headers.TryAddWithoutValidation("Range", "bytes=" + request.Start + "-");

            if (!string.IsNullOrEmpty(request.UserAgent))
                req.Headers.TryAddWithoutValidation("User-Agent", request.UserAgent);
            if (!string.IsNullOrEmpty(request.Referer))
                req.Headers.TryAddWithoutValidation("Referer", request.Referer);
            if (!string.IsNullOrEmpty(request.Origin))
                req.Headers.TryAddWithoutValidation("Origin", request.Origin);
            if (!string.IsNullOrEmpty(request.Cookie))
                req.Headers.TryAddWithoutValidation("Cookie", request.Cookie);
            if (!string.IsNullOrEmpty(request.IfRange))
                req.Headers.TryAddWithoutValidation("If-Range", request.IfRange);

            // h1 通道由 HttpWebRequest 补这个头，h2 这边要自己写。
            req.Headers.TryAddWithoutValidation("Accept", "*/*");

            if (request.ExtraHeaders != null)
            {
                foreach (var kv in request.ExtraHeaders)
                {
                    if (string.IsNullOrEmpty(kv.Key)) continue;
                    if (string.Equals(kv.Key, "Cookie", StringComparison.OrdinalIgnoreCase)) continue;
                    if (string.Equals(kv.Key, "Host", StringComparison.OrdinalIgnoreCase)) continue;
                    if (string.Equals(kv.Key, "Content-Length", StringComparison.OrdinalIgnoreCase)) continue;
                    if (string.Equals(kv.Key, "Range", StringComparison.OrdinalIgnoreCase)) continue;
                    if (string.Equals(kv.Key, "If-Range", StringComparison.OrdinalIgnoreCase)) continue;
                    if (string.Equals(kv.Key, "Accept", StringComparison.OrdinalIgnoreCase)) continue;
                    if (string.Equals(kv.Key, "User-Agent", StringComparison.OrdinalIgnoreCase)) continue;
                    if (string.Equals(kv.Key, "Referer", StringComparison.OrdinalIgnoreCase)) continue;
                    if (string.Equals(kv.Key, "Origin", StringComparison.OrdinalIgnoreCase)) continue;
                    req.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
                }
            }

            HttpResponseMessage resp;
            try
            {
                resp = await Pick(request.Host)
                    .SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancel)
                    .ConfigureAwait(false);
            }
            catch
            {
                req.Dispose();
                throw;
            }

            Stream body = null;
            try
            {
                body = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);

                var result = new ChunkResponse();
                result.StatusCode = (int)resp.StatusCode;
                result.Stream = new H2BodyStream(resp, body);
                result.ETag = HeaderOrNull(resp, "ETag");
                result.LastModified = HeaderOrNull(resp, "Last-Modified");

                string range = HeaderOrNull(resp, "Content-Range");
                if (!string.IsNullOrEmpty(range))
                {
                    // bytes 0-1023/186678707
                    int slash = range.IndexOf('/');
                    int dash = range.IndexOf('-');
                    if (dash > 0)
                    {
                        string startTxt = range.Substring(0, dash).Trim();
                        int sp = startTxt.IndexOf(' ');
                        if (sp >= 0) startTxt = startTxt.Substring(sp + 1).Trim();
                        long v;
                        if (long.TryParse(startTxt, out v)) result.ContentRangeStart = v;
                    }
                    if (slash > 0 && slash + 1 < range.Length)
                    {
                        long v;
                        if (long.TryParse(range.Substring(slash + 1).Trim(), out v))
                            result.ContentRangeTotal = v;
                    }
                }

                ConnectionCounter.OnOpened();
                result.Counted = true;
                return result;
            }
            catch
            {
                if (body != null) { try { body.Dispose(); } catch { } }
                try { resp.Dispose(); } catch { }
                throw;
            }
        }

        private static string HeaderOrNull(HttpResponseMessage resp, string name)
        {
            IEnumerable<string> values;
            if (resp.Headers.TryGetValues(name, out values))
            {
                foreach (var v in values) return v;
            }
            return null;
        }
    }

    /// <summary>
    /// 把 h2 响应体包一层，保证 <c>Dispose</c> 时连响应一起放掉。
    /// <para>
    /// 只用 <c>ReadAsStreamAsync</c> 拿到的流、不释放 <see cref="HttpResponseMessage"/>，
    /// 会让这条流在连接上一直挂着不 reset —— 512 路并发下很快就把 128 条流槽占满，
    /// 表现是「下到一半所有分片一起停住」。这不是理论问题，必须成对释放。
    /// </para>
    /// </summary>
    internal sealed class H2BodyStream : Stream
    {
        private readonly HttpResponseMessage _resp;
        private readonly Stream _inner;

        public H2BodyStream(HttpResponseMessage resp, Stream inner)
        {
            _resp = resp;
            _inner = inner;
        }

        public override bool CanRead { get { return true; } }
        public override bool CanSeek { get { return false; } }
        public override bool CanWrite { get { return false; } }
        public override long Length { get { throw new NotSupportedException(); } }
        public override long Position
        {
            get { throw new NotSupportedException(); }
            set { throw new NotSupportedException(); }
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            return _inner.Read(buffer, offset, count);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct)
        {
            return _inner.ReadAsync(buffer, offset, count, ct);
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
        public override void SetLength(long value) { throw new NotSupportedException(); }
        public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try { _inner.Dispose(); } catch { }
                try { _resp.Dispose(); } catch { }
            }
            base.Dispose(disposing);
        }
    }
}
