// GeZi —— 多网盘下载器 (WPF/net48)
// Copyright (C) 2026  GeZi Contributors
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU Affero General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU Affero General Public License for more details.
//
// You should have received a copy of the GNU Affero General Public License
// along with this program.  If not, see <https://www.gnu.org/licenses/agpl-3.0>.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GeZi.Core.Models;

namespace GeZi.Providers.Shared
{
    /// <summary>一条「为什么没取到直链」的原因，按发生阶段区分。</summary>
    public enum LinkFetchFailureStage
    {
        /// <summary>批量接口整体抛异常（限流 / 风控 / 接口改版）。</summary>
        BatchError,

        /// <summary>批量接口成功，但返回里没有这个文件的 download_url。</summary>
        BatchMissingUrl,

        /// <summary>逐个单请求也没返回 download_url。</summary>
        SingleMissingUrl,

        /// <summary>逐个单请求抛异常。</summary>
        SingleError,
    }

    /// <summary>一条失败原因（阶段 + 原始消息），文案由 <see cref="Describe"/> 统一给。</summary>
    public sealed class LinkFetchFailure
    {
        public LinkFetchFailureStage Stage { get; set; }

        /// <summary>异常消息等附加信息；<see cref="LinkFetchFailureStage.BatchMissingUrl"/> 等无附加信息时为 null。</summary>
        public string Detail { get; set; }

        /// <summary>给用户看的一句话。文案与搬进管线前逐字一致（用户靠它判断是额度还是风控）。</summary>
        public string Describe()
        {
            switch (Stage)
            {
                case LinkFetchFailureStage.BatchError:
                    return "接口报错: " + (Detail ?? "");
                case LinkFetchFailureStage.BatchMissingUrl:
                    return "接口未返回该文件的 download_url";
                case LinkFetchFailureStage.SingleMissingUrl:
                    return "单个请求仍未返回 download_url";
                case LinkFetchFailureStage.SingleError:
                    return "单个请求报错: " + (Detail ?? "");
                default:
                    return "未知";
            }
        }
    }

    /// <summary>取链管线的结果。</summary>
    public sealed class LinkFetchOutcome
    {
        /// <summary>fid → 完整取链结果（含 download_url 与内容哈希）。</summary>
        public Dictionary<string, DownloadLink> Links { get; } = new Dictionary<string, DownloadLink>();

        /// <summary>最终仍然没取到链的目标（保持输入顺序）。</summary>
        public List<LinkTarget> Missing { get; } = new List<LinkTarget>();

        /// <summary>fid → 失败原因（只对 <see cref="Missing"/> 里的项有值）。</summary>
        public Dictionary<string, LinkFetchFailure> Failures { get; } =
            new Dictionary<string, LinkFetchFailure>();

        /// <summary>命中直链缓存、没有发请求的条数。</summary>
        public int Cached { get; set; }
    }

    /// <summary>管线参数。默认值与搬进管线前的硬编码值逐个一致。</summary>
    public sealed class LinkFetchOptions
    {
        public static readonly LinkFetchOptions Default = new LinkFetchOptions();

        /// <summary>每轮重试前的等待；数组长度 = 轮数。第一项必须是 0（首轮不等待）。</summary>
        public int[] DelaysMs { get; set; } = { 0, 800, 1600, 3000, 5000 };

        /// <summary>单次批量请求包含的文件数。</summary>
        public int BatchSize { get; set; } = 20;

        /// <summary>同时进行的批次数（真正限流靠 QuarkSession 的令牌桶，这里只是叠网络往返）。</summary>
        public int BatchConcurrency { get; set; } = 4;

        /// <summary>剩多少条以内才值得逐个单请求兜底。</summary>
        public int SingleRetryMax { get; set; } = 30;

        /// <summary>逐个单请求之间的间隔。</summary>
        public int SingleRetryDelayMs { get; set; } = 150;
    }

    /// <summary>
    /// 「一批文件取直链」的通用编排：**缓存 → 多轮批量重试 → 逐个单请求兜底 → 逐条归因**。
    ///
    /// <para>
    /// 2026-12-05 从 <c>MainWindow.FetchUrlsWithRetryAsync</c> 搬出来（取链收敛 S2）。搬的理由：
    /// 这套机制原来只服务一处调用，但它的四个要点（缓存、重试轮、单请求兜底、失败原因不吞掉）
    /// 对「换链」「续传补链」同样成立，留在 UI 里意味着下一个调用方要么抄一遍、要么绕开它。
    /// </para>
    ///
    /// <para>
    /// 🚨 设计边界（避免出现「两处编排互相打架」）：
    /// 管线**只做编排**，不认识任何网盘 —— 「这一批该找哪个客户端、走分享还是自有」由调用方
    /// 以 <c>fetchBatch</c> 委托给出（下一个迭代里那部分会下沉到 gateway）。管线也不碰 UI：
    /// 日志走 <c>logDetail</c>/<c>log</c> 两个委托，线程模型与搬进管线前完全相同。
    /// </para>
    ///
    /// <para>
    /// 🚨 这里**故意不写** <c>ConfigureAwait(false)</c>：日志委托会把文本推进 UI 队列
    /// （<c>[详细]</c> 行还要经过界面去重），切到线程池会把「在哪个线程上写日志」这件事
    /// 悄悄改掉。要改成 false 的前提是日志出口先做成线程无关的。
    /// </para>
    /// </summary>
    public static class LinkFetchPipeline
    {
        /// <summary>
        /// 取一批文件的直链。
        /// </summary>
        /// <param name="targets">待取链目标（顺序会被保留到 <see cref="LinkFetchOutcome.Missing"/>）。</param>
        /// <param name="cacheGet">读直链缓存；返回 null = 未命中。</param>
        /// <param name="cachePut">写回直链缓存（成功的链与哈希都要写）。</param>
        /// <param name="fetchBatch">取一批的原始实现；抛异常表示这一批整体失败。</param>
        /// <param name="logDetail">写 <c>[详细]</c> 日志（排障主入口）。</param>
        /// <param name="log">写普通日志（用户在界面上能看到的通知）。</param>
        public static async Task<LinkFetchOutcome> FetchAsync(
            IList<LinkTarget> targets,
            Func<string, DownloadLink> cacheGet,
            Action<DownloadLink> cachePut,
            Func<IList<LinkTarget>, Task<List<DownloadLink>>> fetchBatch,
            Action<string> logDetail,
            Action<string> log,
            CancellationToken ct = default(CancellationToken),
            LinkFetchOptions options = null)
        {
            if (targets == null) throw new ArgumentNullException(nameof(targets));
            if (cacheGet == null) throw new ArgumentNullException(nameof(cacheGet));
            if (cachePut == null) throw new ArgumentNullException(nameof(cachePut));
            if (fetchBatch == null) throw new ArgumentNullException(nameof(fetchBatch));

            var opt = options ?? LinkFetchOptions.Default;
            ct.ThrowIfCancellationRequested();

            var outcome = new LinkFetchOutcome();
            var urls = outcome.Links;
            var pending = new List<LinkTarget>(targets);

            // ---- 先查直链缓存（对应 Python 的 LINK_TTL 复用）----
            // 命中的直接从 pending 里摘掉，不再发请求。
            var miss = new List<LinkTarget>();
            foreach (var t in pending)
            {
                var hit = cacheGet(t.Fid);
                if (hit != null) { urls[t.Fid] = hit; outcome.Cached++; }
                else miss.Add(t);
            }
            if (outcome.Cached > 0)
                logDetail?.Invoke(string.Format("{0} 个文件命中直链缓存（10 分钟内有效），跳过取链。", outcome.Cached));
            pending = miss;

            int[] delays = opt.DelaysMs ?? new int[0];
            for (int round = 0; round < delays.Length && pending.Count > 0; round++)
            {
                ct.ThrowIfCancellationRequested();
                if (round > 0)
                {
                    logDetail?.Invoke(string.Format("{0} 个文件未返回直链，重试第 {1} 轮…", pending.Count, round));
                    await Task.Delay(delays[round], ct);
                }
                var next = new List<LinkTarget>();

                // 并发取链：原来是 20 个一批纯串行，2000 个文件要排队上百轮，每轮都要干等一次网络往返。
                // 现在仍然一批 BatchSize 个，但让 BatchConcurrency 批同时跑，把「等网络往返」的时间叠起来。
                // 注意：真正限制请求频率的是 QuarkSession 的令牌桶，这里的并发不会提高对服务端的请求频率。
                var batches = new List<List<LinkTarget>>();
                int batchSize = opt.BatchSize > 0 ? opt.BatchSize : 20;
                for (int i = 0; i < pending.Count; i += batchSize)
                    batches.Add(pending.Skip(i).Take(batchSize).ToList());

                var sync = new object();
                using (var gate = new SemaphoreSlim(opt.BatchConcurrency > 0 ? opt.BatchConcurrency : 1))
                {
                    async Task RunBatchAsync(List<LinkTarget> batch)
                    {
                        await gate.WaitAsync(ct);
                        try
                        {
                            List<DownloadLink> links = null;
                            string err = null;
                            try { links = await fetchBatch(batch); }
                            catch (OperationCanceledException) { throw; }
                            catch (Exception ex) { err = ex.Message; }

                            var got = new Dictionary<string, DownloadLink>();
                            if (links != null)
                            {
                                foreach (var l in links)
                                {
                                    if (!string.IsNullOrEmpty(l.Fid) && !string.IsNullOrEmpty(l.DownloadUrl))
                                        got[l.Fid] = l;
                                }
                            }

                            lock (sync)
                            {
                                if (err != null)
                                {
                                    foreach (var t in batch)
                                        outcome.Failures[t.Fid] = new LinkFetchFailure
                                        {
                                            Stage = LinkFetchFailureStage.BatchError,
                                            Detail = err,
                                        };
                                }
                                foreach (var t in batch)
                                {
                                    DownloadLink link;
                                    if (got.TryGetValue(t.Fid, out link))
                                    {
                                        urls[t.Fid] = link;
                                    }
                                    else
                                    {
                                        if (err == null)
                                            outcome.Failures[t.Fid] = new LinkFetchFailure
                                            {
                                                Stage = LinkFetchFailureStage.BatchMissingUrl,
                                            };
                                        next.Add(t);
                                    }
                                }
                            }
                        }
                        finally { gate.Release(); }
                    }

                    var tasks = new List<Task>(batches.Count);
                    foreach (var b in batches) tasks.Add(RunBatchAsync(b));
                    await Task.WhenAll(tasks);
                }
                pending = next;
            }

            // 逐个单请求兜底：批量接口更容易被限流，剩少量文件时单独问成功率明显更高。
            if (pending.Count > 0 && pending.Count <= opt.SingleRetryMax)
            {
                logDetail?.Invoke(string.Format("对剩余 {0} 个文件逐个单独重试…", pending.Count));
                var still = new List<LinkTarget>();
                foreach (var t in pending)
                {
                    ct.ThrowIfCancellationRequested();
                    if (opt.SingleRetryDelayMs > 0)
                        await Task.Delay(opt.SingleRetryDelayMs, ct);
                    try
                    {
                        var one = await fetchBatch(new List<LinkTarget> { t });
                        var hit = one == null ? null : one.FirstOrDefault(l => !string.IsNullOrEmpty(l.DownloadUrl));
                        if (hit != null)
                        {
                            urls[t.Fid] = hit;
                        }
                        else
                        {
                            outcome.Failures[t.Fid] = new LinkFetchFailure
                            {
                                Stage = LinkFetchFailureStage.SingleMissingUrl,
                            };
                            still.Add(t);
                        }
                    }
                    catch (Exception ex)
                    {
                        outcome.Failures[t.Fid] = new LinkFetchFailure
                        {
                            Stage = LinkFetchFailureStage.SingleError,
                            Detail = ex.Message,
                        };
                        still.Add(t);
                    }
                }
                pending = still;
            }

            if (pending.Count > 0)
            {
                log?.Invoke(string.Format("仍有 {0} 个文件未取得直链，逐条原因:", pending.Count));
                foreach (var t in pending)
                {
                    LinkFetchFailure f;
                    outcome.Failures.TryGetValue(t.Fid, out f);
                    log?.Invoke(string.Format("  - {0}  ->  {1}", t.Name, f == null ? "未知" : f.Describe()));
                    outcome.Missing.Add(t);
                }
                logDetail?.Invoke("判断: 接口报错或 code 非 0 多为账号/权限/限流；"
                    + "「无 download_url」多为会员额度或文件被风控；"
                    + "分享直链还可能是分享者已关闭直链，或超出游客可获取的大小限制。");
            }

            // ---- 写回缓存：本次取到的链 + 哈希在 TTL 内可被后续操作复用 ----
            foreach (var kv in urls)
                cachePut(kv.Value);

            return outcome;
        }
    }
}
