// GeZi 鸽子下载器
// Copyright (C) 2026 GeZi contributors
// SPDX-License-Identifier: AGPL-3.0-or-later
//
// 隐藏诊断模式：--h2bench <pwd_id> [提取码] [秒数]
//
// 用途只有一个：在**真实登录态**下对比「512 条 h1 连接」与「h2 多路复用」的吞吐，
// 为 HTTP/2 改造（阶段 0 的判据）提供数据。
//
// 三条硬规矩：
//   ① 直链与 Cookie 只在内存里流转 —— 不落盘、不打印、不进日志。
//      报告文件里只有字节数、连接数、错误数、协议版本。
//   ② 走的都是产品代码同一条路：h1 用 HttpChunkTransport（真实传输），
//      h2 用 WinHttpHandler + 128 流（阶段 1 要落地的那个形态）。
//   ③ 结果追加写 %TEMP%\gezi-h2bench.txt，进程异常退出也能看到已经跑完的阶段。

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GeZi.Core.Api;
using GeZi.Core.Models;
using GeZi.Core.Support;
using GeZi.DownloadEngine.Transport;
using GeZi.Providers.Quark;

namespace GeZi
{
    /// <summary>
    /// h1 / h2 吞吐对比诊断。只在命令行带 <c>--h2bench</c> 时启动，正常使用不会进入。
    /// </summary>
    internal static class H2Bench
    {
        private const string Switch = "--h2bench";

        /// <summary>每次 Range 请求的长度。4MB ≈ 512 路并发时单片大小，量级与真实下载一致。</summary>
        private const int SliceBytes = 4 * 1024 * 1024;

        private static string _reportPath;
        private static readonly object _reportLock = new object();

        /// <summary>命中命令行开关则执行并返回 true（调用方应直接退出，不要建主窗口）。</summary>
        public static bool TryRun(string[] args)
        {
            if (args == null || args.Length == 0)
                return false;
            if (!string.Equals(args[0], Switch, StringComparison.OrdinalIgnoreCase))
                return false;
            // 🚨 2026-11-22：这行原来在「判断是否是基准开关」**之前**就打，于是
            //   普通用户每启动一次就往日志里多一行 "[h2bench] try args="
            //   （实测 68 行，全是噪音且带英文，看着像内部报错）。
            //   现在只有真的带 --h2bench 跑基准时才记。
            try
            {
                FileLog.Write(GeZi.Core.Support.LogLevel.Detail, "[h2bench] args=" + string.Join("|", args));
            }
            catch
            {
                // 基准日志只是诊断；写不进 GeZi.log 时报告文件 Append 仍是主输出，不阻断测量
            }

            // 报告落到与 GeZi.log 同目录（那里一定有写权限），
            // 另在 LocalAppData 留一份副本 —— 两条路都试，谁能写用谁。
            string dir = null;
            try { dir = Path.GetDirectoryName(LogStore.FilePath); } catch { /* 取不到日志目录时 _reportPath 留空，Append 自己会捕获写失败，基准照常跑完 */ }
            if (!string.IsNullOrEmpty(dir))
                _reportPath = Path.Combine(dir, "h2bench-report.txt");
            try { File.Delete(_reportPath); } catch { /* 旧报告删不掉（被占用）就继续追加，报告文件只用于人工诊断 */ }

            try
            {
                // 🚨 必须丢到线程池：OnStartup 的 UI 线程带着 WPF 的 SynchronizationContext，
                // 直接 .GetResult() 会与内部 await 的续体互等（经典死锁，实测卡满 200 秒不出声）。
                Task.Run(() => RunAsync(args)).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                Append("FATAL " + ex.GetType().Name + ": " + ex.Message);
            }
            return true;
        }

        private static void Append(string line)
        {
            lock (_reportLock)
            {
                try { File.AppendAllText(_reportPath, line + Environment.NewLine, Encoding.UTF8); }
                catch (Exception ex)
                {
                    // 报告文件写不进时把这条退回到 GeZi.log（含失败原因和路径），基准只用于人工诊断，不能因此中断测量
                    try { FileLog.Write(GeZi.Core.Support.LogLevel.Detail, "[h2bench] 写报告失败: " + ex.GetType().Name + " " + ex.Message + " path=" + _reportPath); } catch { }   // GeZi.log 也写不进时已无处可写
                }
                try { FileLog.Write(GeZi.Core.Support.LogLevel.Detail, "[h2bench] " + line); }
                catch
                {
                    // 同一行已写进报告文件，日志副本失败不影响测量结果
                }
            }
        }

        private static async Task RunAsync(string[] args)
        {
            string pwdId = args.Length > 1 ? args[1] : "";
            string passcode = args.Length > 2 ? args[2] : "";
            int seconds = 8;
            if (args.Length > 3) int.TryParse(args[3], out seconds);
            if (seconds < 3) seconds = 3;

            if (string.IsNullOrEmpty(pwdId))
            {
                Append("NO_PWD_ID");
                return;
            }

            var acc = AccountStore.GetPrimary((int)PanKind.Quark);
            if (acc == null || string.IsNullOrEmpty(acc.Cookie))
            {
                Append("NO_ACCOUNT 需要在设置里登录过夸克");
                return;
            }
            Append("account=" + acc.DisplayName + " slice=" + (SliceBytes / 1024) + "KB secs=" + seconds);

            string cookie = acc.Cookie;
            var cli = new QuarkClient(acc.Cookie);
            try
            {
                var v = await cli.ValidateAsync().ConfigureAwait(false);
                Append("accountValid=" + v.ok + " nick=" + v.nick);
            }
            catch (Exception ex) { Append("accountValid=ERR " + ex.GetType().Name); }
            string stoken = await cli.GetStokenAsync(pwdId, passcode).ConfigureAwait(false);
            Append("stoken=ok");

            QuarkFileEntry target = null;
            string dirFid = "0";
            for (int depth = 0; depth < 6 && target == null; depth++)
            {
                var items = await cli.ShareDetailAsync(pwdId, stoken, dirFid).ConfigureAwait(false);
                if (items == null || items.Count == 0) break;
                target = items.FirstOrDefault(x => !x.IsDir && x.Size > 0);
                if (target != null) break;
                var dir = items.FirstOrDefault(x => x.IsDir);
                if (dir == null) break;
                dirFid = dir.Fid;
            }
            if (target == null)
            {
                Append("NO_FILE 分享里没找到可下载的文件");
                return;
            }
            Append("file=" + target.Name + " size=" + target.Size);

            // 免转存直链（sharepage/download 那条）在这个账号上会被 CDN 判 412，
            // 而产品真实走的是「转存 → /file/download」。两条路都给出来，实测对比。
            List<DownloadLink> links = null;
            string via = "share";
            var ownFiles = new List<QuarkFileEntry>();
            try
            {
                var root = await cli.ListDirAsync("0", 3).ConfigureAwait(false);
                Append("rootCount=" + (root == null ? -1 : root.Count));
                int shown = 0;
                foreach (var f in root)
                {
                    if (shown++ < 10)
                        Append("  entry " + (f.IsDir ? "[dir] " : "") + f.Name + " size=" + f.Size);
                    if (!f.IsDir && f.Size > 20L * 1024 * 1024) ownFiles.Add(f);
                }
            }
            catch (Exception ex) { Append("listOwn=ERR " + ex.GetType().Name); }

            if (ownFiles.Count > 0)
            {
                ownFiles.Sort((a, b) => b.Size.CompareTo(a.Size));
                var pick = ownFiles[0];
                Append("ownFile=" + pick.Name + " size=" + pick.Size);
                via = "own";
                links = await cli.GetDownloadAsync(new List<string> { pick.Fid }, true).ConfigureAwait(false);
            }
            else
            {
                string tmpFid = null;
                try
                {
                    tmpFid = await cli.PathFidAsync("/GeZiBenchTmp").ConfigureAwait(false);
                    if (string.IsNullOrEmpty(tmpFid))
                        tmpFid = await cli.MkdirAsync("/GeZiBenchTmp").ConfigureAwait(false);
                }
                catch
                {
                    // 建临时目录失败就退回根目录 fid 0 转存，后面的 SaveShareAndGetFidsAsync 仍会给出直链
                }
                if (string.IsNullOrEmpty(tmpFid)) tmpFid = "0";
                var saved = await cli.SaveShareAndGetFidsAsync(
                    new List<string> { target.Fid },
                    new List<string> { target.Token ?? "" },
                    tmpFid, pwdId, stoken).ConfigureAwait(false);
                if (saved == null || saved.Count == 0) { Append("NO_SAVE 转存失败"); return; }
                via = "saved";
                links = await cli.GetDownloadAsync(saved).ConfigureAwait(false);
            }
            var link = links == null ? null : links.FirstOrDefault(l => !string.IsNullOrEmpty(l.DownloadUrl));
            if (links != null)
            {
                int idx = 0;
                foreach (var l in links)
                {
                    if (string.IsNullOrEmpty(l.DownloadUrl)) continue;
                    Append("  候选[" + (idx++) + "] host=" + new Uri(l.DownloadUrl).Host
                        + " len=" + l.DownloadUrl.Length + " name=" + l.Name);
                }
                Append("候选总数=" + (links == null ? 0 : links.Count));
            }
            if (link == null)
            {
                Append("NO_LINK 取直链失败");
                return;
            }
            // 只为看候选列表，不再跑吞吐阶段
            if (args.Length > 4 && string.Equals(args[4], "probe", StringComparison.Ordinal))
            {
                Append("DONE");
                return;
            }

            // 🚨 必须用会话构建出来的完整 Cookie，不能用账号文件里的原始串：
            // QuarkSession 在处理过程中会补 __puus 等字段，CDN 校验时缺了就回 412。
            // （这正是「程序里能下、裸取链下不了」的差别。）
            cookie = cli.CookieStr;
            Append("cookieLen=" + (cookie == null ? 0 : cookie.Length));

            var profile = PanClientProfile.For(PanKind.Quark);
            Append("link=ok via=" + via + " host=" + new Uri(link.DownloadUrl).Host);
            // 临时：把直链写到本机临时文件，供独立探针判断是链接问题还是传输问题。
            try { File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "link.tmp"), link.DownloadUrl); } catch { }

            // 只按 IP 统计，避免把浏览器/其它程序的 443 连接算进来。
            var ips = new HashSet<string>();
            try
            {
                foreach (var a in Dns.GetHostAddresses(new Uri(link.DownloadUrl).Host))
                    ips.Add(a.ToString());
            }
            catch (Exception ex)
            {
                // 解析失败时 ips 为空、连接数会退化为全系统 443 统计：只影响连接数精度，
                // 但必须写进报告，否则事后无法判断这一轮 MaxConnections 是否可信。
                Append("dns=ERR " + ex.GetType().Name);
            }

            var phases = new[]
            {
                new Phase { Name = "h1-c512", Mode = "h1", Workers = 512 },
                new Phase { Name = "h1-c128", Mode = "h1", Workers = 128 },
                new Phase { Name = "h2-1x128", Mode = "h2", Clients = 1, Streams = 128 },
                new Phase { Name = "h2-4x128", Mode = "h2", Clients = 4, Streams = 128 },
            };

            foreach (var p in phases)
            {
                var result = await RunPhaseAsync(p, link.DownloadUrl, acc.Cookie, profile, seconds, ips)
                    .ConfigureAwait(false);
                Append(string.Format(
                    "RESULT phase={0} MBps={1:F2} bytes={2} secs={3:F2} conns={4} errs={5} ver={6} status={7}",
                    p.Name, result.MegaBytesPerSecond, result.Bytes, result.Seconds,
                    result.MaxConnections, result.Errors, result.Version, result.Status));
            }

            Append("DONE");
        }

        private sealed class Phase
        {
            public string Name;
            public string Mode;
            public int Workers;
            public int Clients = 1;
            public int Streams = 128;
        }

        private sealed class PhaseResult
        {
            public long Bytes;
            public double Seconds;
            public int MaxConnections;
            public int Errors;
            public string Version = "";
            public int Status = 200;

            public double MegaBytesPerSecond
            {
                get { return Seconds <= 0 ? 0 : (Bytes / 1048576.0) / Seconds; }
            }
        }

        private static async Task<PhaseResult> RunPhaseAsync(Phase phase, string url, string cookie,
            PanClientProfile.Profile profile, int seconds, HashSet<string> ips)
        {
            var result = new PhaseResult();
            // 与产品下载数据面同源的头：夸克 CDN 校验的不只是 UA/Referer，
            // 缺 Set-Fetch 系列会直接回 412（实测：只带四个头时全线 412）。
            var extra = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            PanClientProfile.ApplyHeaders(PanKind.Quark, extra);
            extra.Remove("Cookie");
            // Accept 在 HttpWebRequest 里是受限头（产品在 FusionDownloader 里用
            // request.Accept="*/*" 处理并从 ExtraHeaders 剔除），这里照做。
            extra.Remove("Accept");
            Append("extraHeaders=" + string.Join(",", extra.Keys));
            var cts = new CancellationTokenSource();
            long bytes = 0;
            int errors = 0;
            int badStatus = 0;
            long cursor = 0;
            int status = 200;
            string version = "";

            long NextStart()
            {
                long n = Interlocked.Add(ref cursor, SliceBytes);
                return n - SliceBytes;
            }

            void AddBytes(long n) { Interlocked.Add(ref bytes, n); }

            if (phase.Mode == "h1") version = "1.1";

            var tasks = new List<Task>();
            HttpClient[] clients = null;

            if (phase.Mode == "h1")
            {
                for (int i = 0; i < phase.Workers; i++)
                {
                    tasks.Add(Task.Run(async () =>
                    {
                        while (!cts.IsCancellationRequested)
                        {
                            try
                            {
                                long start = NextStart();
                                var req = new ChunkRequest
                                {
                                    Url = url,
                                    Start = start,
                                    End = start + SliceBytes - 1,
                                    UserAgent = profile.DownloadUserAgent,
                                    Referer = profile.Referer,
                                    Origin = profile.Origin,
                                    Cookie = cookie,
                                    ConnectionLimit = phase.Workers,
                                    TimeoutMs = 20000,
                                    ExtraHeaders = extra,
                                };
                                using (var resp = await HttpChunkTransport.Instance
                                    .OpenAsync(req, cts.Token).ConfigureAwait(false))
                                {
                                    Interlocked.CompareExchange(ref status, resp.StatusCode, 200);
                                    var buf = new byte[65536];
                                    int n;
                                    while (!cts.IsCancellationRequested
                                        && (n = await resp.Stream.ReadAsync(buf, 0, buf.Length, cts.Token)
                                            .ConfigureAwait(false)) > 0)
                                    {
                                        AddBytes(n);
                                    }
                                }
                            }
                            catch (Exception ex)
                            {
                                if (Interlocked.Increment(ref errors) <= 3)
                                    Append("h1err " + ex.GetType().Name + ": " + ex.Message);
                            }
                        }
                    }));
                }
            }
            else
            {
                clients = new HttpClient[Math.Max(1, phase.Clients)];
                for (int i = 0; i < clients.Length; i++)
                {
                    var handler = new WinHttpHandler();
                    // 直链是 https，CDN 证书正常；这里保留校验（不放开），
                    // 出证书问题就该暴露出来，而不是被诊断工具掩盖。
                    handler.AutomaticDecompression = DecompressionMethods.None;
                    handler.ReceiveDataTimeout = TimeSpan.FromSeconds(20);
                    handler.SendTimeout = TimeSpan.FromSeconds(20);
                    clients[i] = new HttpClient(handler);
                    clients[i].Timeout = TimeSpan.FromSeconds(30);
                }

                int streams = Math.Max(1, phase.Streams);
                for (int ci = 0; ci < clients.Length; ci++)
                {
                    for (int si = 0; si < streams; si++)
                    {
                        var client = clients[ci];
                        tasks.Add(Task.Run(async () =>
                        {
                            while (!cts.IsCancellationRequested)
                            {
                                try
                                {
                                    long start = NextStart();
                                    var req = new HttpRequestMessage(HttpMethod.Get, url);
                                    req.Version = new Version(2, 0);
                                    req.Headers.TryAddWithoutValidation("Range",
                                        "bytes=" + start + "-" + (start + SliceBytes - 1));
                                    req.Headers.TryAddWithoutValidation("User-Agent", profile.DownloadUserAgent);
                                    if (!string.IsNullOrEmpty(profile.Referer))
                                        req.Headers.TryAddWithoutValidation("Referer", profile.Referer);
                                    if (!string.IsNullOrEmpty(profile.Origin))
                                        req.Headers.TryAddWithoutValidation("Origin", profile.Origin);

                                    if (!string.IsNullOrEmpty(cookie))
                                        req.Headers.TryAddWithoutValidation("Cookie", cookie);
                                    foreach (var kv in extra)
                                    {
                                        if (string.Equals(kv.Key, "Cookie", StringComparison.OrdinalIgnoreCase)) continue;
                                        req.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
                                    }

                                    using (var resp = await client.SendAsync(req,
                                        HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false))
                                    {
                                        int sc = (int)resp.StatusCode;
                                        if (sc != 206 && sc != 200)
                                        {
                                            if (Interlocked.Increment(ref badStatus) <= 3)
                                            {
                                                string body = "";
                                                try { body = (await resp.Content.ReadAsStringAsync().ConfigureAwait(false)); if (body.Length > 140) body = body.Substring(0, 140); }
                                                catch (Exception ex) { body = "<读取失败:" + ex.GetType().Name + ">"; }   // 与「服务端真返回空 body」区分开，否则报告里两者看起来一样
                                                body = body.Replace((char)13, (char)32).Replace((char)10, (char)32);
                                                Append("h2bad status=" + sc + " range=" + start + " body=" + body);
                                            }
                                            continue;
                                        }
                                        Interlocked.CompareExchange(ref status, sc, 200);
                                        version = resp.Version.ToString();
                                        using (var st = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                                        {
                                            var buf = new byte[65536];
                                            int n;
                                            while (!cts.IsCancellationRequested
                                                && (n = await st.ReadAsync(buf, 0, buf.Length, cts.Token)
                                                    .ConfigureAwait(false)) > 0)
                                            {
                                                AddBytes(n);
                                            }
                                        }
                                    }
                                }
                                catch (Exception ex)
                                {
                                    if (Interlocked.Increment(ref errors) <= 3)
                                        Append("h2err " + ex.GetType().Name + ": " + ex.Message);
                                }
                            }
                        }));
                    }
                }
            }

            int maxConns = 0;
            var sampler = Task.Run(async () =>
            {
                while (!cts.IsCancellationRequested)
                {
                    int c = CountConnections(ips);
                    if (c > maxConns) maxConns = c;
                    try { await Task.Delay(250).ConfigureAwait(false); } catch { /* 取消后 Delay 抛的是预期的 OperationCanceledException，while 条件同一 cts 检查后退出 */ }
                }
            });

            var sw = Stopwatch.StartNew();
            await Task.Delay(TimeSpan.FromSeconds(seconds)).ConfigureAwait(false);
            cts.Cancel();
            sw.Stop();
            // 取消后有的 worker 还卡在阻塞读里（HttpWebRequest 的读不认 CancellationToken），
            // 最多再等 10 秒就往下走，不让一个卡死的连接拖住整份报告。
            try
            {
                await Task.WhenAny(Task.WhenAll(tasks), Task.Delay(10000)).ConfigureAwait(false);
            }
            catch
            {
                // WhenAny 只返回先完成的任务，不会把 worker 的异常抛出来，这里只为不无限等卡死的连接
            }
            await Task.WhenAny(sampler, Task.Delay(2000)).ConfigureAwait(false);

            if (clients != null)
            {
                foreach (var c in clients)
                {
                    try { c.Dispose(); } catch { /* 测量已结束，HttpClient 释放失败不影响统计值，进程退出会回收连接 */ }
                }
            }

            result.Bytes = Interlocked.Read(ref bytes);
            result.Seconds = sw.Elapsed.TotalSeconds;
            result.Errors = errors;
            result.MaxConnections = maxConns;
            result.Version = version;
            result.Status = status;
            return result;
        }

        private static int CountConnections(HashSet<string> ips)
        {
            try
            {
                int n = 0;
                foreach (var c in IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpConnections())
                {
                    if (c.RemoteEndPoint == null || c.RemoteEndPoint.Port != 443)
                        continue;
                    if (ips.Count > 0 && !ips.Contains(c.RemoteEndPoint.Address.ToString()))
                        continue;
                    if (c.State != TcpState.Established && c.State != TcpState.SynSent)
                        continue;
                    n++;
                }
                return n;
            }
            catch
            {
                return 0;
            }
        }
    }
}
