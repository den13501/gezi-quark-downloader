using GeZi.DownloadEngine.Framework.Extensions.Helpers;
using GeZi.DownloadEngine.Framework.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using GeZi.DownloadEngine.Validation;
using GeZi.DownloadEngine.Transport;
using GeZi.DownloadEngine.Storage;

namespace GeZi.DownloadEngine.Framework;

internal class ChunkDownloader
{
    private readonly ILogger _logger;
    private readonly DownloadConfiguration _configuration;
    private readonly int _timeoutIncrement = 10;
    private ThrottledStream _sourceStream;
    private IChunkStorage _storage;
    internal Chunk Chunk { get; set; }

    public event EventHandler<DownloadProgressChangedEventArgs> DownloadProgressChanged;

    private readonly IChunkTransport _transport;
    private readonly IContentValidator _validator;
    private readonly string _validatorValue;
    /// <summary>本分片当前所属直链序号（0 = 主链），用于分链速度统计。</summary>
    private int _linkIndex;

    public ChunkDownloader(Chunk chunk, DownloadConfiguration config, IChunkStorage storage,
        ILogger logger = null, IChunkTransport transport = null,
        IContentValidator validator = null, string validatorValue = null)
    {
        Chunk = chunk;
        _configuration = config;
        _storage = storage;
        _logger = logger;
        _transport = transport ?? config?.Transport ?? HttpChunkTransport.Instance;
        _validator = validator ?? config?.Validator ?? IfRangeValidator.Instance;
        _validatorValue = validatorValue ?? "";
        _configuration.PropertyChanged += ConfigurationPropertyChanged;
    }

    private void ConfigurationPropertyChanged(object sender, PropertyChangedEventArgs e)
    {
        _logger?.LogDebug($"配置项 {e.PropertyName} 已变更");
        if (e.PropertyName == nameof(_configuration.MaximumBytesPerSecond))
        {
            // 全局限速器直接吃总速率，不再按并发均分。
            GlobalRateLimiter.Instance.SetRate(_configuration.MaximumBytesPerSecond);
            if (_sourceStream?.CanRead == true)
                _sourceStream.BandwidthLimit = _configuration.MaximumSpeedPerChunk;
        }
    }

    public async Task<Chunk> Download(Request downloadRequest, PauseToken pause, CancellationToken cancelToken)
    {
        try
        {
            _logger?.LogDebug($"开始下载分片 {Chunk.Id}");
            await DownloadChunk(downloadRequest, pause, cancelToken).ConfigureAwait(false);
            return Chunk;
        }
        catch (FatalChunkException)
        {
            // 资源变更 / 区间不符 —— 重试无意义，直接上抛让任务失败并作废
            _logger?.LogCritical($"分片 {Chunk.Id} 致命错误：源文件已变化或区间不符");
            throw;
        }
        catch (RangeIgnoredException ignored)
        {
            // 🚨🚨 2026-11-07 新增：「服务端这次没按规矩回 206，但还在容忍范围内」。
            //   与 SlowReconnectException 的区别：那个是「换一条更快的连接」，零退避；
            //   这个是「服务端这次没按规矩回」，应当**稍等再试** —— 真降级时
            //   立刻重连只会再撞一次，退避能让服务端缓过来。
            //   这一步走普通重试路径（吃 FailoverCount、并放大 Timeout），
            //   因为它确实是「一次失败的请求」，不是主动放弃。
            //   ⚠️ 关键差别在任务层：**不再抛致命错误、不再清续传**，
            //   只有窗口内超过容忍次数才会由 DownloadChunk 抛 FatalChunkException。
            _logger?.LogWarning(
                $"分片 {Chunk.Id} 服务端忽略了 Range（第 {ignored.Occurrence} 次，仍在容忍范围内），"
                + "本次按普通失败重试，不判定下载失败");
            return await ContinueWithDelay(downloadRequest, pause, cancelToken).ConfigureAwait(false);
        }
        catch (LinkRefreshedException refreshed)
        {
            // 换链成功：零退避、不消耗 FailoverCount、不动 Timeout ——
            // 这不是失败，只是这条链的签名到期了。下一次 DownloadChunk 会用新地址
            // 从 Chunk.Position 接着拉（已下字节一个不重下）。
            _logger?.LogInfo(
                $"分片 {Chunk.Id} 直链已更新（{refreshed.StatusCode}），原地继续，进度 "
                + Chunk.Position + "/" + Chunk.Length);
            return await Download(downloadRequest, pause, cancelToken).ConfigureAwait(false);
        }
        catch (SlowReconnectException slow)
        {
            // 🚨🚨 2026-11-05 新增：慢连接换连接 —— **零退避、零代价**。
            //
            // 与下面几个 catch 的关键区别（照抄 refs/YunX 的 PreemptedException 语义）：
            //   · **不走 ContinueWithDelay** → 不等 150~5000ms 的指数退避；
            //   · **不动 Chunk.FailoverCount** → 不占用「真出错」的重试预算；
            //   · **不动 Chunk.Timeout** → 读超时窗口保持原样。
            //
            // 为什么可以零退避：这不是失败，是**主动放弃一条慢连接**。
            //   已写字节全部保留在 Chunk.Position 里，下一轮 DownloadChunk 会以
            //   `Start + Position` 作 Range 起点继续拉，一个字节都不重下。
            //   而退避原本是给「服务器限流/503」用的 —— 那种情况立刻重连只会再撞一次；
            //   慢连接恰恰相反：**换一条新连接本身就可能落到快节点**，等待纯属浪费。
            //
            // ⚠️ 上限仍由 SpeedReconnectCount < MaxSpeedReconnects 在抛出点控制（默认 3），
            //    不会无限重连。达到上限后这条连接就老老实实慢慢啃，
            //    剩余区间交给 PreemptRound / TryRefillTail 切给别的 worker。
            int slowDelay = _configuration.SlowReconnectDelayMs;
            _logger?.LogWarning(
                $"分片 {Chunk.Id} 慢连接换连接（" + (slowDelay > 0 ? slowDelay + "ms 退避" : "零退避")
                + "），已下 " + Chunk.Position + "/" + Chunk.Length
                + "，剩余 " + Chunk.EmptyLength + "，实测 " + slow.MeasuredBps.ToString("F0") + " B/s");
            // 🚨 2026-11-22：所有直链在同一主机时，零退避等于对同一台机器反复握手。
            // 慢连接判据又是相对的，高并发下每路本来就低于线 —— 全体重连只会把
            // 服务端看一眼的次数翻几十倍，速度一点不涨。这里按上层给的间隔等一下。
            if (slowDelay > 0)
            {
                await Task.Delay(slowDelay, cancelToken).ConfigureAwait(false);
            }
            return await Download(downloadRequest, pause, cancelToken).ConfigureAwait(false);
        }
        // 🚨🚨 2026-11-07 修「主动暂停/删除却刷几十条 [critical] 分片 N 发生致命错误」：
        //   取消时 HTTP 层抛的可能是 WebException / IOException，不是 TaskCanceledException，
        //   会穿过上面两个具体的 catch 落到最下面的兜底 catch，被打成「致命错误」并 throw。
        //   175 条连接同时取消 = 175 条 critical 日志，纯噪音且刷屏卡顿。
        //   正解：**任何**异常只要取消已请求，就静默重抛（不打日志、不重试、不计失败）。
        //   放在所有 catch 之前，且用异常过滤器（when）不改变原有异常类型分发。
        catch (Exception) when (cancelToken.IsCancellationRequested)
        {
            throw;
        }
        catch (TaskCanceledException error) // when stream reader timeout occurred 
        {
            // 取消和「读超时」抛的是同一种异常，必须分开：
            // 以前不判 cancelToken，用户点暂停/取消时这一片会被当成超时去重试
            // （还要吃 150ms~5s 的指数退避 + 重新握手），表现就是「点了取消还在跑」。
            if (cancelToken.IsCancellationRequested) throw;
            _logger?.LogError(error, $"分片 {Chunk.Id} 读取超时，准备重试");
            return await ContinueWithDelay(downloadRequest, pause, cancelToken).ConfigureAwait(false);
        }
        catch (ObjectDisposedException error) // when stream reader cancel/timeout occurred 
        {
            // 同上：取消时 cancelToken 注册的 stream.Close 也会抛这个。
            if (cancelToken.IsCancellationRequested) throw;
            _logger?.LogError(error, $"分片 {Chunk.Id} 连接被关闭，准备重试");
            return await ContinueWithDelay(downloadRequest, pause, cancelToken).ConfigureAwait(false);
        }
        // 🚨 2026-12-04（T17）：**顺序不能反**。
        //    CanTryAgainOnFailover() 会 FailoverCount++（真消耗重试预算），
        //    而原来的写法把它放在 && 左边：任何异常（含参数错、磁盘错、取消）进来
        //    都会先被吃掉一次预算，然后 IsMomentumError 为 false 再往外抛。
        //    结果是「不是网络抖动的错误」把网络重试的寿命耗光，真正需要重试时已经没额度了。
        //    改成先判类型（纯函数、无副作用），只有动量类错误才消耗预算。
        catch (Exception error) when (error.IsMomentumError() && Chunk.CanTryAgainOnFailover())
        {
            _logger?.LogError(error, $"分片 {Chunk.Id} 下载出错，准备重试");

            // 🚨🚨 2026-11-14 「失败永不判死」的熔断：连续若干轮一个字节都没下动就收手。
            //
            // 为什么要这一步：上面的重试额度是 int.MaxValue（无限），一条彻底死掉或
            // 被 CDN 限速到 0 的连接会永远在「失败 → 退避 → 重连 → 再失败」里打转，
            // 界面卡在 99.x% 看起来像死机（用户 issue #21「下载到 99.7% 就没反应了」）。
            //
            // 🚨🚨 2026-11-22 改成分片级隔离（用户诊断包实测）：
            //   原来这里抛 ChunkStalledException，异常一路抛到 worker → 取消全局 →
            //   **整个任务判死**。而迅雷按并发限流时，往往是「个别分片持续 503、
            //   其余十五路照常下、总进度还在涨」—— 一片被限流就打断整个任务，
            //   于是 12:31~12:45 连续九次「融合引擎失败 → 自动重试 → 再从 41% 爬」。
            //   现在改成：只让这一片退场歇一会儿（连接立刻让给别的分片），
            //   冷却到点由 worker 自动放回队列重试。任务本身一秒都不中断。
            int stallRounds = _configuration.StalledChunkRounds;
            if (stallRounds > 0)
            {
                int rounds = Chunk.MarkNoProgress();
                if (rounds >= stallRounds)
                {
                    int cooldown = _configuration.StalledChunkCooldownSeconds;
                    Chunk.MarkCooldown(cooldown);
                    // 计数当场清零：冷却结束重试时重新给满一整窗机会，
                    // 否则它带着 30 回来，第一次失败就又是 31 → 立刻再熔断，永远循环。
                    Chunk.TouchProgress();
                    _logger?.LogWarning(
                        $"分片 {Chunk.Id} 连续 {rounds} 轮没有任何进展"
                        + $"（已下 {Chunk.Position}/{Chunk.Length}），"
                        + $"让出连接 {cooldown} 秒，其它分片继续；"
                        + "到点自动重试，续传点已保留，不会重下。");
                    return Chunk;
                }
            }

            return await ContinueWithDelay(downloadRequest, pause, cancelToken).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            // Can't handle this exception
            _logger?.LogCritical(error, $"分片 {Chunk.Id} 发生致命错误");
            throw;
        }
        finally
        {
            _logger?.LogDebug($"分片 {Chunk.Id} 下载方法退出");

            // 🚨 2026-12-04（优化）：退订配置变更。
            //    原来只在构造里 +=、全工程没有一处 -=：
            //    4096 片就是 4096 个委托挂在同一个 DownloadConfiguration 上，
            //    而 PreemptRound 每 2 秒改一次 DynamicSlowThresholdBps 会全量广播 ——
            //    每个 handler 第一句还无条件写一条 LogDebug（字符串拼接 + 日志队列），
            //    并且把每个实例手里的 _sourceStream（已释放的连接）钉在内存里。
            //    分片下载结束即退订，生命周期与实例一致。
            try { _configuration.PropertyChanged -= ConfigurationPropertyChanged; } catch { }

            await Task.Yield();
        }
    }

    private async Task<Chunk> ContinueWithDelay(Request request, PauseToken pause, CancellationToken cancelToken)
    {
        _logger?.LogDebug($"分片 {Chunk.Id} 进入退避重试");
        await request.ThrowIfIsNotSupportDownloadInRange().ConfigureAwait(false);

        // 🚨 重试间隔必须是指数退避，不能直接等 Chunk.Timeout（2026-10-24 实测）。
        // 原实现 Task.Delay(Chunk.Timeout)，而 Chunk.Timeout 初始就是 15 秒 ——
        // 一旦 CDN 限流（迅雷 32 并发时大面积返回 HTTP 503），每个失败分片都要
        // 干等 15 秒才重试，于是并发越高越慢，吞吐**反向崩塌**：
        //   16 线程 5.0 MB/s → 32 线程 1.74 MB/s（自研引擎同期稳定 9.7~10.4 MB/s）。
        // 改成 150ms 起、每次翻倍、封顶 5 秒后，同样的 503 只是短暂让路而不是卡死。
        int attempt = Chunk.FailoverCount;
        if (attempt < 0) attempt = 0;
        if (attempt > 10) attempt = 10;

        long delay = _configuration.RetryBaseDelayMs;
        for (int i = 0; i < attempt; i++)
        {
            delay *= 2;
            if (delay >= _configuration.RetryMaxDelayMs)
            {
                delay = _configuration.RetryMaxDelayMs;
                break;
            }
        }
        if (delay > _configuration.RetryMaxDelayMs)
            delay = _configuration.RetryMaxDelayMs;

        // 退避期间仍然响应取消，避免卡在等待里退不出去
        await Task.Delay((int)delay, cancelToken).ConfigureAwait(false);

        // 读超时继续放大，减少「正常但慢」的连接被误判为超时
        Chunk.Timeout += _timeoutIncrement;
        // re-request and continue downloading
        return await Download(request, pause, cancelToken).ConfigureAwait(false);
    }

    private async Task DownloadChunk(Request downloadRequest, PauseToken pauseToken, CancellationToken cancelToken)
    {
        cancelToken.ThrowIfCancellationRequested();
        _logger?.LogDebug($"开始下载分片 {Chunk.Id}");
        if (Chunk.IsDownloadCompleted() == false)
        {
            // 取流走 IChunkTransport：默认 SChannel（HttpWebRequest），
            // UC 换成 OpenSSL —— 它的 CDN 会按 TLS ClientHello 指纹拒绝 SChannel。
            ChunkRequest chunkRequest = BuildChunkRequest(downloadRequest);
            using (ChunkResponse response = await _transport.OpenAsync(chunkRequest, cancelToken).ConfigureAwait(false))
            {
                // 🚨 2026-11-22 用户诉求「换链要无形」：
                //   签名过期时不要让整个任务失败、更不要重建服务实例（那会把速度曲线
                //   和连接车道全部打回 0）。就地换一条链、立刻重试 —— 同一个 service、
                //   同一批连接，用户看不出换过链。
                //   取不到新链时保持原行为（当作普通失败，交给上层重试/自愈）。
                if (response.StatusCode == 401 || response.StatusCode == 403 || response.StatusCode == 412)
                {
                    string fresh = await _configuration.TryRefreshLinkAsync(cancelToken)
                        .ConfigureAwait(false);
                    if (!string.IsNullOrEmpty(fresh) && downloadRequest.Redirect(fresh))
                    {
                        throw new LinkRefreshedException(
                            $"分片 {Chunk.Id} 收到 {response.StatusCode}，已换新直链原地重试", response.StatusCode);
                    }
                }

                // 🚨 2026-11-22：502/503/504 也走换链。
                //   实测（用户诊断包 12:31~12:45）迅雷按并发限流时，个别分片会被持续回 503，
                //   而它们往往只是被分配到了某一条已经过载的直链/节点 —— 换一条链立刻就好。
                //   ⚠️ 与 401/403 的关键差别：这里**记一轮无进展**。
                //     401/403 是「签名到期」，换了就一定好，不该计入；
                //     503 可能是服务端整体不可用，换链也救不回来，必须有界，
                //     否则会在「换链 → 还是 503 → 再换链」里空转（不吃退避、不计数）。
                //     计满 30 轮后由上面的熔断让这一片歇会儿，把连接让给别的分片。
                if (response.StatusCode == 502 || response.StatusCode == 503 || response.StatusCode == 504)
                {
                    string fresh = await _configuration.TryRefreshLinkAsync(cancelToken)
                        .ConfigureAwait(false);
                    if (!string.IsNullOrEmpty(fresh) && downloadRequest.Redirect(fresh))
                    {
                        Chunk.MarkNoProgress();
                        throw new LinkRefreshedException(
                            $"分片 {Chunk.Id} 收到 {response.StatusCode}，已换新直链重试", response.StatusCode);
                    }
                }

                if (response.StatusCode == 200 || response.StatusCode == 206 ||
                    response.StatusCode == 201 || response.StatusCode == 202 ||
                    response.StatusCode == 205)
                {
                    ChunkGuardResult guard = _validator.GuardChunk(chunkRequest, response);
                    if (guard == ChunkGuardResult.ResourceChanged)
                    {
                        // 🚨🚨 2026-11-07 修「大文件下到 90% 因为一次偶发 200 全部作废」：
                        //   原实现无条件抛 FatalChunkException → DownloadService 走
                        //   ClearResumeAsync()，任务失败 + 续传文件一并删除。
                        //   现在先问容忍闸门（对齐 refs/YunX 的 RANGE_IGNORED_TOLERANCE = 3）：
                        //     · 窗口内未超容忍 → 抛 RangeIgnoredException，由 Download() 接住当普通失败重试；
                        //     · 窗口内超过容忍 → 才认定「服务端真的不支持 Range」，保持原致命行为不变。
                        //   ⚠️ 闸门为 null（老调用方没注入）时**完全退回原行为**，默认等价。
                        GeZi.Core.Support.RangeDowngradeGate gate = _configuration.RangeDowngrade;
                        if (gate != null)
                        {
                            bool exceeded = gate.Observe(
                                Environment.TickCount,
                                _configuration.RangeDowngradeTolerance,
                                _configuration.RangeDowngradeWindowMs);
                            if (!exceeded)
                            {
                                throw new RangeIgnoredException(
                                    $"分片 {Chunk.Id} 请求区间但服务端回了 200（第 {gate.Count} 次，在容忍范围内）",
                                    gate.Count);
                            }
                        }

                        throw new FatalChunkException(
                            $"资源在下载期间发生变化（分片 {Chunk.Id} 请求区间，服务端回了 200 而非 206）。" +
                            "为避免产出损坏文件，本次下载作废。");
                    }

                    if (guard == ChunkGuardResult.StartMismatch)
                    {
                        throw new FatalChunkException(
                            $"服务端返回的区间起点不符（分片 {Chunk.Id} 请求 {chunkRequest.Start}，" +
                            $"服务端 {response.ContentRangeStart}）。为避免写错位，本次下载作废。");
                    }

                    _logger?.LogDebug($"分片 {Chunk.Id} 已连接：HTTP {response.StatusCode}，通道 {_transport.Name}");
                    if (response.Stream != null)
                    {
                        // 走全局限速：所有分片共享一个令牌桶，而不是每片均分的固定额度。
                        using (_sourceStream = new ThrottledStream(response.Stream,
                            _configuration.MaximumSpeedPerChunk, GlobalRateLimiter.Instance))
                        {
                            await ReadStream(_sourceStream, pauseToken, cancelToken).ConfigureAwait(false);
                        }
                    }
                }
                else
                {
                    throw new WebException($"Download response status of the chunk {Chunk.Id} was {response.StatusCode}");
                }
            }
        }
    }

    /// <summary>
    /// 把 bezzad 的 Request + 当前分片状态翻译成一次取流请求。
    /// Range 语义与原来的 SetRequestRange 保持一致。
    /// </summary>
    /// <summary>
    /// 给这个分片挑一条直链。
    /// <para>
    /// 按分片起点取模而不是按 Id 哈希：同一条直链拿到的始终是同一批分片，
    /// 断点续传时「哪个分片属于哪条链」不会变，重连后行为可复现。
    /// </para>
    /// <para>没有备用链（或只有一条）时直接返回主地址，行为与改造前逐字一致。</para>
    /// </summary>
    private string PickChunkUrl(string primary, out int linkIndex)
    {
        linkIndex = 0;
        IList<string> alts = _configuration.AlternateUrls;
        if (alts == null || alts.Count < 2) return primary;

        int idx = (int)(Chunk.Start % alts.Count);
        if (idx < 0) idx = 0;
        string picked = alts[idx];
        if (string.IsNullOrEmpty(picked)) return primary;
        // 索引与 AlternateUrls 的下标对齐，供分链速度统计区分「这是第几条链」。
        linkIndex = idx;
        return picked;
    }

    private ChunkRequest BuildChunkRequest(Request downloadRequest)
    {
        var chunkRequest = new ChunkRequest();
        int linkIndex;
        chunkRequest.Url = PickChunkUrl(downloadRequest.Address.AbsoluteUri, out linkIndex);
        _linkIndex = linkIndex;
        // 多链时按链分池：同域名也能各走各的 TCP 连接，否则三条链挤一个池等于没分流。
        if (linkIndex > 0)
            chunkRequest.PoolKey = chunkRequest.Host + "#" + (linkIndex + 1);

        var startOffset = Chunk.Start + Chunk.Position;
        chunkRequest.Start = startOffset;

        // 与原 SetRequestRange 一致：只有「多片 / 已读了一部分 / 显式指定区间」才限制上界
        bool limitRange = Chunk.End > 0 &&
            (_configuration.ChunkCount > 1 || Chunk.Position > 0 || _configuration.RangeDownload);
        if (limitRange && startOffset < Chunk.End)
            chunkRequest.End = Chunk.End;
        else
            chunkRequest.End = -1;

        chunkRequest.TimeoutMs = _configuration.RequestConfiguration != null
            ? _configuration.RequestConfiguration.Timeout
            : 30000;

        RequestConfiguration cfg = downloadRequest.Configuration;
        if (cfg != null)
        {
            chunkRequest.UserAgent = cfg.UserAgent;
            chunkRequest.Referer = cfg.Referer;

            if (cfg.Headers != null)
            {
                chunkRequest.Cookie = cfg.Headers["Cookie"];
                chunkRequest.Origin = cfg.Headers["Origin"];
                chunkRequest.IfRange = cfg.Headers["If-Range"];

                var extra = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (string key in cfg.Headers.AllKeys)
                {
                    if (string.IsNullOrEmpty(key)) continue;
                    if (string.Equals(key, "Cookie", StringComparison.OrdinalIgnoreCase)) continue;
                    if (string.Equals(key, "Origin", StringComparison.OrdinalIgnoreCase)) continue;
                    if (string.Equals(key, "If-Range", StringComparison.OrdinalIgnoreCase)) continue;
                    if (string.Equals(key, "Host", StringComparison.OrdinalIgnoreCase)) continue;
                    if (string.Equals(key, "Content-Length", StringComparison.OrdinalIgnoreCase)) continue;
                    if (string.Equals(key, "Range", StringComparison.OrdinalIgnoreCase)) continue;
                    extra[key] = cfg.Headers[key];
                }
                if (extra.Count > 0) chunkRequest.ExtraHeaders = extra;
            }
        }

        // 探测阶段捕获的强 ETag / Last-Modified 在这里补上 If-Range；
        // 调用方显式指定过 Headers["If-Range"] 时 Guard 不会覆盖。
        _validator.Guard(chunkRequest, _validatorValue);

        return chunkRequest;
    }

    internal async Task ReadStream(Stream stream, PauseToken pauseToken, CancellationToken cancelToken)
    {
        int readSize = 1;
        CancellationToken? innerToken = null;

        // 慢连接看门狗（aria2 --lowest-speed-limit 的等价物）。
        // 已有的 Chunk.Timeout 只抓「完全卡住」，抓不到「一直很慢但没停」的连接 ——
        // 一条 20 KB/s 的连接读满 64 KB 只要 3.2 秒，永远碰不到 15 秒读超时。
        // 🚨🚨 2026-11-05 改：慢阈值 = max(绝对下限, 动态相对阈值)。
        //
        // 原来只用绝对值 LowestSpeedLimit(16KB/s)。用户把并发开到 256/512 时，
        // 带宽摊到每条连接必然低于 16KB/s（实测 512 路 ≈ 10KB/s），
        // 于是**几乎所有连接同时被判慢** → 重连风暴 → 吞吐周期性塌陷。
        // 用户日志里那条 `10239 B/s` 正好落在阈值下方，就是这个原因。
        //
        // 现在叠加「本任务平均单连接速度 × 0.5」（对齐 refs/YunX 的 avgPerConn/2）：
        //   · 并发高、单连接普遍慢时，阈值跟着降 → 不再全员误判；
        //   · 个别连接真的掉队时（远低于同伴），仍然会被抓住换掉；
        //   · 绝对下限 LowestSpeedLimit 永远兜底，防「收尾只剩一两路、平均值被自己拉低」。
        //
        // ⚠️ 每轮循环重新读取（而不是开头读一次）：动态阈值由监控任务周期更新，
        //    读一次就固定下来的话，这条分片永远用着建连那一刻的旧阈值。
        int lowestSpeedSeconds = _configuration.LowestSpeedLimitSeconds;
        bool speedWatchEnabled = _configuration.MaxSpeedReconnects > 0;
        long speedWindowStartTicks = DateTime.UtcNow.Ticks;
        long speedWindowBytes = 0;

        try
        {
            // close stream on cancellation because, it's not work on .Net Framework
            using var _ = cancelToken.Register(stream.Close);
            while (readSize > 0 && Chunk.CanWrite)
            {
                cancelToken.ThrowIfCancellationRequested();
                await pauseToken.WaitWhilePausedAsync().ConfigureAwait(false);

                // 🚨🚨 2026-11-05 新增：检查「外部请求换连接」。
                //
                // PreemptRound 的监控线程会比较「这条连接 vs 同伴的速度」，
                // 发现它掉队就置位这个标志。这里每轮读取检查一次 ——
                // 命中就主动断流、抛 SlowReconnectException，走零退避换连接。
                //
                // ⚠️ 为什么放在**每轮循环开头**而不是只在慢检测窗口里：
                //   慢检测窗口默认 10 秒才评估一次，而外部标志可能随时被置位。
                //   每轮检查的开销只是一次 Interlocked.Exchange，可忽略。
                //
                // ⚠️ 上限同样受 MaxSpeedReconnects 约束：达到上限就不再响应外部请求，
                //   否则一条被 CDN 稳定限速的连接会无限重连，把带宽全花在握手。
                // ⚠️ 先把标志「取出来」再判断额度：
                //   TakeExternalReconnectRequest() 是**读并清除**语义，
                //   如果写成 `Take() && 额度够`，额度不足时标志已被清掉，
                //   这次请求就白丢了（下次还得等监控再置一次）。
                //   取出来再判，额度不足时也不残留脏标志。
                // ⚠️ 必须先取强制标记：它是「换链全断」写的，跟掉队连接共用同一个标志位。
                bool forcedReconnect = Chunk.TakeForcedReconnect();
                if (Chunk.TakeExternalReconnectRequest())
                {
                    // 🚨 2026-11-22：这条路径原来只查「每片重连次数」，没查整体限速与全局限速闸门 ——
                    //   实测限速期一轮漏出 605 次「掉队连接」重连，全打在同一个 IP 上。
                    //   慢检测分支（下面那段）早就有这两道闸，这里口径必须一致。
                    // 🚨 2026-11-22：换链全断（forcedReconnect）**不受**这两道闸约束 ——
                    //   换链只在限速期发生，被它们拦住就等于「换了链大部分连接没换」。
                    //   掉队连接（PreemptRound 置的标志）仍走原来的两道闸。
                    if (Chunk.SpeedReconnectCount < _configuration.MaxSpeedReconnects
                        && (forcedReconnect
                            || (!_configuration.SuppressSlowReconnect && SpeedReconnectGovernor.TryAcquire())))
                    {
                        Chunk.SpeedReconnectCount++;
                        _logger?.LogWarning(
                            $"分片 {Chunk.Id} 被判定为掉队连接，主动换连接（第 {Chunk.SpeedReconnectCount}/"
                            + $"{_configuration.MaxSpeedReconnects} 次），已下 {Chunk.Position}/{Chunk.Length}");
                        stream.Close();
                        throw new SlowReconnectException(
                            $"chunk {Chunk.Id} preempted by external watchdog (peer-relative slow)",
                            0);
                    }
                    // 额度用尽：忽略这次请求，让这条连接继续慢慢啃。
                    // 剩余区间会由 PreemptRound 的**切片**分支摊给别的 worker。
                }
                byte[] buffer = new byte[_configuration.BufferBlockSize];
                using var innerCts = CancellationTokenSource.CreateLinkedTokenSource(cancelToken);
                innerToken = innerCts.Token;
                innerCts.CancelAfter(Chunk.Timeout);
                using (innerToken.Value.Register(stream.Close))
                {
                    // if innerToken timeout occurs, close the stream just during the reading stream
                    readSize = await stream.ReadAsync(buffer, 0, buffer.Length, innerToken.Value).ConfigureAwait(false);
                }

                readSize = (int)Math.Min(Chunk.EmptyLength, readSize);
                if (readSize > 0)
                {
                    await _storage.WriteAsync(Chunk.Start + Chunk.Position - _configuration.RangeLow, buffer, readSize).ConfigureAwait(false);
                    Chunk.Position += readSize;
                    // 分链速度统计：这笔字节记在本分片所属的那条直链上（null = 没开统计）。
                    _configuration.LinkCounter?.Add(_linkIndex, readSize);

                    // 🚨 2026-11-08：分片可能在写期间被抢占/末段补片切分（End 缩小）。
                    // 切分线程会把原片 Position 夹回新 Length，但若本 worker 在切分**之后**才
                    // 完成 `Position += readSize`，又会让 Position 越过新 Length（竞态）。
                    // 这里补一道防御性夹取：Position 永不超过 Length，保证「进度账」与
                    // 「完成判据」不漂移（真正写进尾片区间的字节由尾片重新下，无害）。
                    long clampLen = Chunk.Length;
                    if (Chunk.Position > clampLen)
                        Chunk.Position = clampLen;

                    // 2026-11-14：这一轮真的读进数据了，把「连续零进展」熔断计数清零
                    Chunk.TouchProgress();

                    // 🚨 2026-11-21：不再每次进度都复制一份字节数组。
                    //   这里原来是 `buffer.Take(readSize).ToArray()`，每次读取（默认 1KB）
                    //   都新建一个数组 —— 256 并发下每秒数千次分配，纯垃圾，而且
                    //   全仓唯一的消费者 FusionDownloader 只读 ReceivedBytesSize /
                    //   TotalBytesToReceive / BytesPerSecondSpeed / DisplaySpeed / Phase，
                    //   从不读 ReceivedBytes。留 null 即符合「没有 live streaming 消费者」的现状。
                    OnDownloadProgressChanged(new DownloadProgressChangedEventArgs(Chunk.Id) {
                        TotalBytesToReceive = Chunk.Length,
                        ReceivedBytesSize = Chunk.Position,
                        ProgressedByteSize = readSize,
                        ReceivedBytes = null
                    });

                    if (speedWatchEnabled)
                    {
                        speedWindowBytes += readSize;
                        long nowTicks = DateTime.UtcNow.Ticks;
                        long elapsedMs = (nowTicks - speedWindowStartTicks) / TimeSpan.TicksPerMillisecond;
                        if (elapsedMs >= lowestSpeedSeconds * 1000L)
                        {
                            double bps = speedWindowBytes * 1000.0 / elapsedMs;
                            // 每轮重算有效阈值：**相对判据优先**，绝对只有一个「彻底死了」的底线。
                            //
                            // 🚨🚨 2026-11-07 重做（用户实测日志坐实）：旧逻辑会自伤。
                            //   连接速度 13.5 KB/s < 绝对下限 16 KB/s → 全部判慢；
                            //   而「整体限速」要求全员低于 12 KB/s 才触发 —— 13.5 又刚好不够低，
                            //   所以 OverallSlowActive 一直是 false、绝对下限 16 KB/s 全程生效，
                            //   → 每一轮上千次断开重连 → 握手 200~600ms 占 3~5% → 平均更低。
                            //   用户日志里 747 次「连接被强制关闭」就是它。
                            //
                            // 新判据：**只跟同伴比**。
                            //   动态阈值 = 同时在飞连接速度的**中位数** × DynamicSlowRatio（默认 0.5）。
                            //   · 全员 13.5 KB/s → 阈值 6.75 KB/s → 全员合格，零重连 ✓
                            //   · 9 条 4 KB/s + 160 条 14 KB/s → 中位数 14 → 阈值 7 → 只抓那 9 条 ✓
                            //   · 真死掉的（0.5 KB/s）无论中位数多少都低于 4 KB/s 死亡底线 → 抓 ✓
                            //   · 收尾只剩一两路时中位数就是它自己，会把自己判慢 ——
                            //     所以中位数在样本 < 2 时**不更新**，保留上一轮的值。
                            long dynamicFloor = _configuration.DynamicSlowThresholdBps;
                            long absoluteFloor = _configuration.LowestSpeedLimit;
                            // 判慢线计算已抽成纯函数（GeZi.Core.Support.SlowWatchdog），
                            // 那边有完整的自检与「为什么用中位数、为什么不 max 绝对线」的长注释。
                            // 这里只负责把本分片的实测速度喂进去。
                            // 死亡底线用配置里的实时值（DownloadService 每轮按同伴中位数收缩），
                            // 不再用固定的 4 KB/s —— 限速期固定底线会把全员判慢（见
                            // DownloadConfiguration.SlowDeathFloorBps 的注释）。
                            long lowestSpeed = GeZi.Core.Support.SlowWatchdog.EffectiveFloor(
                                dynamicFloor, absoluteFloor, _configuration.SlowDeathFloorBps);
                            // 剩余量太少就不值得重连：重连要付 TCP+TLS 握手和
                            // 重发请求头的代价（实测 200~600ms）。
                            // 🚨 判据必须按「时间」而不是「字节数」：
                            // 固定 2MB 门槛会把 1MB 的小分片全部排除掉（8MB 文件切 8 片
                            // 就是 1MB/片），自适应分片器在网盘场景下每片常只有几百 KB 到几 MB。
                            //
                            // 🚨🚨 2026-11-08 修「收尾卡死、必须暂停再恢复才动」：
                            //   旧判据 `bps > 0 && (EmptyLength / bps) > 2.0` 有两个致命缺陷：
                            //   ① 窗口内读到 0 字节时 bps == 0 → 第一项直接 false →
                            //      一条彻底挂死的连接永远不会被判慢、永远不重连，只能干等超时。
                            //      用户日志「11:18:16 3.39 MB/s → 11:18:36 414 KB/s →
                            //      卡 28 秒无进展，手动暂停再恢复立刻跑完」就是它。
                            //   ② 固定 2 秒基准偏高：收尾每片只剩几十 KB，按 6 KB/s 算
                            //      剩余时间远小于 2 秒 → 一律判「不值得重连」，收尾全是慢连接在啃。
                            //      重连成本实测 200~600ms，剩余 1 秒以上就该换。
                            //   判据已抽到 GeZi.Core.Support.SlowWatchdog.ShouldReconnect（有自检）：
                            //   · 已下完 → 不重连；· 零字节 → 只要还有剩余就重连；
                            //   · 否则按当前速度还要下 > 1 秒才重连。
                            bool worthReconnect = GeZi.Core.Support.SlowWatchdog.ShouldReconnect(
                                bps, Chunk.EmptyLength,
                                _configuration.EndgameNow
                                    ? GeZi.Core.Support.SlowWatchdog.EndgameReconnectCostMs
                                    : GeZi.Core.Support.SlowWatchdog.ReconnectCostMs);
                            // 🚨 2026-11-21：整体限速时**不因慢而重连**。
                            //   服务端按 IP 限速时，换一条连接只是再握一次手，换完还是慢；
                            //   每换一次都丢掉 200~600ms 的握手时间，反而让总速更低。
                            //   只拦「慢但还活着」，错误重连（超时/断连）不受影响。
                            // 🚨 2026-11-22：头片（覆盖当前已刷盘位置的那一片）是顺序写流水线的咽喉。
                            //   它卡在一条坏连接上时，后面所有数据都堆在内存窗口里、窗口一满全员背压，
                            //   表现就是「下到一半卡住、磁盘不动」。所以整体限速时别的片不换，
                            //   头片仍然值得换一次（上限仍是 MaxSpeedReconnects）。
                            bool isHeadChunk = false;
                            try
                            {
                                long flushed = _storage != null ? _storage.Length : 0;
                                isHeadChunk = flushed >= Chunk.Start && flushed < Chunk.End;
                            }
                            catch
                            {
                                isHeadChunk = false;
                            }

                            if (bps < lowestSpeed && worthReconnect &&
                                Chunk.SpeedReconnectCount < _configuration.MaxSpeedReconnects &&
                                (isHeadChunk || (!_configuration.SuppressSlowReconnect && SpeedReconnectGovernor.TryAcquire())))
                            {
                                Chunk.SpeedReconnectCount++;
                                _logger?.LogWarning(
                                    $"分片 {Chunk.Id} 速度 {bps:F0} B/s 低于下限 {lowestSpeed} B/s，" +
                                    $"主动断开重连（第 {Chunk.SpeedReconnectCount}/{_configuration.MaxSpeedReconnects} 次），" +
                                    $"已下 {Chunk.Position}/{Chunk.Length}，剩余 {Chunk.EmptyLength}");
                                // 🚨🚨 2026-11-05 改：抛**专用异常**，不再抛 TaskCanceledException。
                                //   原来复用它 → 被 Download() 里「读超时也重试」的分支接住 →
                                //   走 ContinueWithDelay → 干等指数退避 + 吃掉 FailoverCount
                                //   + 永久放大 Chunk.Timeout。三者叠加让「换连接」变得比不换还慢。
                                //   现在由 Download() 单独 catch：立即重连、零退避、不消耗任何预算。
                                //   已写字节全部保留（Chunk.Position 不动），重连从断点续传。
                                stream.Close();
                                throw new SlowReconnectException(
                                    $"分片 {Chunk.Id} 读取速度过慢（{bps:F0} B/s），已重新连接",
                                    bps);
                            }

                            // 无论判不判慢，都开新窗口继续观察
                            speedWindowStartTicks = nowTicks;
                            speedWindowBytes = 0;
                        }
                    }
                }
            }
        }
        catch (ObjectDisposedException exp) // When closing stream manually, ObjectDisposedException will be thrown
        {
            _logger?.LogError(exp, $"分片 {Chunk.Id} 的连接被服务端关闭或强制取消");
            cancelToken.ThrowIfCancellationRequested();
            if (innerToken?.IsCancellationRequested == true)
            {
                _logger?.LogError(exp, $"分片 {Chunk.Id} 读取超时");
                throw new TaskCanceledException($"分片 {Chunk.Id} 读取超时", exp);
            }

            throw; // throw origin stack trace of exception 
        }

        // 🚨🚨 2026-11-14 修「结尾卡 99%」兜底：
        //   循环因 readSize==0（读到 EOF）退出时，若分片还没下满，说明服务端提前关闭了
        //   连接但没抛异常（短读）。必须转成可重试异常让 Download() 重连续传，
        //   绝不能静默返回半个 chunk（半个 chunk 脱离队列会让 worker 空转死锁）。
        //   ⚠️ 被抢占切分的原片 End 已缩小、Position 已夹到新 Length，IsDownloadCompleted()
        //      为 true，不会走到这；只有「真没下满且没被切分」才触发。
        //   ⚠️ 消息含「连接已关闭」命中 IsTransportIo，走可重试路径不判死。
        if (!Chunk.IsDownloadCompleted())
            throw new IOException(
                $"连接已关闭（分片 {Chunk.Id} 读到 EOF 但未下满，已下 {Chunk.Position}/{Chunk.Length} 字节）");

        _logger?.LogDebug($"分片 {Chunk.Id} 数据流读取完成");
    }

    private void OnDownloadProgressChanged(DownloadProgressChangedEventArgs e)
    {
        DownloadProgressChanged?.Invoke(this, e);
    }
}
