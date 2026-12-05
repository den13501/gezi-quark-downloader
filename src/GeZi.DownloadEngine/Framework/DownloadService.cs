using GeZi.DownloadEngine.Framework.Extensions.Helpers;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GeZi.DownloadEngine.Planning;
using GeZi.DownloadEngine.Resume;
using GeZi.DownloadEngine.Storage;
using GeZi.DownloadEngine.Validation;
using GeZi.DownloadEngine.Transport;
using GeZi.DownloadEngine.Media;

namespace GeZi.DownloadEngine.Framework;

public class DownloadService : AbstractDownloadService
{
    public DownloadService(DownloadConfiguration options) : base(options) { }
    public DownloadService() : base(null) { }

    /// <summary>
    /// 暂停：除了让 worker 停止从网络读，还要把共写模式的**写盘队列**一起刹住。
    /// <para>
    /// 🚨 2026-10-28 补：原来只调基类的 Pause()，worker 停了但
    /// <c>ConcurrentStream</c> 的 Watcher 线程毫不知情，会继续把队列里积压的
    /// 数据（最多一个 16 MB 写合并窗口）全部写进磁盘。
    /// 用户看到的就是「点了暂停，磁盘还在写、文件还在变大」，体感上等于没暂停。
    /// </para>
    /// <para>
    /// 顺序写模式没有独立写线程（worker 自己同步写），不受影响。
    /// </para>
    /// </summary>
    public override void Pause()
    {
        base.Pause();
        try
        {
            var shared = Package?.Storage as SharedFileStorage;
            shared?.PauseWrites();
        }
        catch
        {
            // 存储层已释放时调不到，忽略：暂停语义仍由基类的 PauseToken 保证。
        }
    }

    /// <summary>恢复：worker 与写盘队列一起恢复。</summary>
    public override void Resume()
    {
        try
        {
            var shared = Package?.Storage as SharedFileStorage;
            shared?.ResumeWrites();
        }
        catch
        {
            // 存储层已释放时不需要恢复写盘（与 Pause() 同一个理由）；恢复语义仍由基类的 PauseToken 保证。
        }

        base.Resume();
    }

    /// <summary>
    /// 顺序写模式下默认优先下载的「头部窗口」长度（字节）。
    /// <para>
    /// 2026-11-05：用于消除队头阻塞 + 实现边下边看。取 16 MB：
    /// 播放器一般只需要开头几 MB 就能起播，16 MB 既够用又不会把
    /// 后面所有连接都饿死（每轮监控都会重新按 _flushed 推进窗口）。
    /// </para>
    /// </summary>
    private const long SequentialHeadPriorityBytes = 16L * 1024 * 1024;

    // ---- 阶段3：续传 + 内容校验 ----
    private string _resumeKey;

    /// <summary>
    /// 上一次成功保存时的「进展签名」（见 <see cref="ProgressSignatureOf"/>）。
    /// 为 0 表示还没存过（或刚清空过续传），下一次必须真存。
    /// </summary>
    private long _lastResumeSignature;

    private string _validatorValue = "";

    /// <summary>
    /// 2026-11-04：源文件指纹（本地算的，不依赖服务端响应头）。
    /// <para>
    /// 格式：<c>总长|网盘类型|源文件Fid</c>。写入 .geziresume 的 <c>sourcekey</c> 行，
    /// 续传加载时与本次任务比对 —— 不一致说明「同一目标路径换成了另一个源文件」，
    /// 必须整份作废重下，否则会拼出「长度对、内容坏」的成品。
    /// </para>
    /// <para>
    /// 空串 = 调用方没提供（老代码路径 / 自检），此时不做这项校验，退回按 TotalBytes 判。
    /// </para>
    /// </summary>
    private string _sourceKeyValue = "";

    // 🚨 2026-11-08：md5 不可信的「源文件指纹」缓存（进程级，跨任务共享）。
    //   夸克 getDownloadUrl 返回的 md5 字段与实际内容不符，但内容本身是好的；
    //   这种「元数据问题」对同一个源文件（SourceKey 相同）每次都一样。
    //   第一次复核确认「抽样逐字节一致」后记下指纹，后续同一源文件直接跳过抽样，
    //   不再每个文件白跑十几秒网络复核。key = SourceKey（空时退回 ExpectedMd5）。
    //   进程重启即失效（可接受：重启后第一次只跑 4 段，几秒就回来）。
    private static readonly ConcurrentDictionary<string, byte> Md5Untrusted =
        new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);

    private CancellationTokenSource _resumeSaveCts;
    private Task _resumeSaveTask;

    // ---- 停滞看门狗（2026-11-22）----
    // 实测形态（issue #33）：直链失效后最后几个分片的请求被 CDN 反复拒绝，
    // 全程没有 4xx 可判，重试又没有终点 —— 任务停在 99.x%，不报成功也不报失败。
    // 用户看到的是速度冻在最后一帧、八分钟不动，只能杀进程。
    //
    // 判据用**产物级**（已收字节数），不是请求级：worker 卡在 ReadAsync 里
    // 根本没有请求级事件，只有「字节总数有没有涨」这件事还能观察到。
    //
    // 为什么挂在续传快照心跳上：那是唯一与下载数据流无关、每秒都会醒的循环，
    // 读循环死了它照样跑。
    private const int StallAbortSeconds = 360;
    private long _stallLastBytes = -1;
    private DateTime _stallLastAdvanceUtc = DateTime.UtcNow;
    private bool _stallAbortRequested;

    // ---- 慢连接抢占切出来的分片 ----
    // 抢占会「先改原分片 End，再把后半段作为新 Chunk 入队」，但 Package.Chunks 是规划阶段
    // 定下的原始数组，新片不会进数组。若保存续传时只看 Package.Chunks，原片 End 已被改小、
    // 后半段却缺失 → 分片表出现空洞 → ResumeState.IsUsable() 判不连续 → 整份续传被丢弃
    // （实测「取消后完全没有 .geziresume」就是这个原因）。所以这里单独登记，保存时合并。
    private readonly ConcurrentDictionary<string, Chunk> _splitChunks =
        new ConcurrentDictionary<string, Chunk>(StringComparer.Ordinal);

    /// <summary>
    /// 上一次全量汇总 <see cref="_splitChunks"/> 的时刻（Environment.TickCount，毫秒）。
    ///
    /// <para>
    /// 🚨 2026-11-14：尾巴分片的片长从 256KB 降到 64KB 后，末段可以切出上千片，
    /// 而进度回调是**每写 64KB 触发一次**（满速 24 MB/s ≈ 每秒 375 次）。
    /// 每次都全量遍历 <see cref="_splitChunks"/> 是纯浪费 CPU —— 它只影响
    /// <see cref="DownloadPackage.ExtraReceivedBytes"/> 这个显示用的统计值，
    /// 不参与任何下载/完成判定，所以完全可以按时间节流。
    /// </para>
    /// </summary>
    private int _extraRefreshedAtMs;

    /// <summary>尾巴分片汇总之最小间隔（毫秒）。进度显示不需要更高频。</summary>
    private const int ExtraRefreshIntervalMs = 500;

    /// <summary>
    /// 分片表读写的互斥锁（2026-11-01，续传可靠性方案 A）。
    /// <para>
    /// 🚨🚨 为什么必须有它：<c>TrySplitChunk</c> / <c>TrySplitChunkTail</c> 的动作是两步 ——
    /// ① <c>chunk.End = mid</c>（把原片改短）；② <c>_splitChunks[tail.Id] = tail</c>（登记新片）。
    /// 这两步**不是原子的**。若保存快照恰好落在两步之间，快照里就是
    /// 「原片变短了 + 新片不在」→ 分片表出现一个空洞 →
    /// <c>ResumeState.IsUsable()</c> 判不连续 → **整份续传被丢弃 → 从零重下**。
    /// </para>
    /// <para>
    /// 实测证据（用户日志 2026-11-01）：6 次空洞全部**恰好 524288 字节 = 512 KiB**，
    /// 起点全部落在 X.5 MiB，时间点全在下载开始后 1~6 秒 ——
    /// 512KiB 正是 <c>PreemptMinBytes</c> 的默认值，说明就是切分瞬间被快照撞上了。
    /// </para>
    /// <para>
    /// 锁内只做「改 End + 登记新片」这一组极短的操作，不含任何 I/O，
    /// 因此不会影响下载吞吐（实测每任务切分几十次，每次微秒级）。
    /// </para>
    /// </summary>
    private readonly object _chunkTableLock = new object();

    /// <summary>
    /// 保存快照期间**暂停切分**（2026-11-01，续传可靠性方案 E）。
    /// <para>
    /// 锁（方案 A）已经保证了「改 End + 登记新片」的原子性，但保存本身要遍历全表、
    /// 调 <c>FlushAsync</c>、裁剪 Position，耗时可能几十毫秒。
    /// 这段时间里切分线程会一直阻塞在锁上 —— 与其阻塞，不如让它们**直接跳过这一轮**：
    /// 切分本来就是「下次再切也行」的优化，跳过一轮对吞吐没有可感知影响，
    /// 却能让保存更快完成，进一步降低撞进中间态的概率。
    /// </para>
    /// </summary>
    private volatile bool _chunkSplitPaused;

    /// <summary>
    /// 末段补片的串行闸门。
    /// <para>
    /// 队列空时会有**多个 worker 同时**调 <c>TryRefillTail</c>，若不串行，
    /// 两个线程可能拿到同一个 victim 各切一刀 —— 第二次切分基于已被改小的 End，
    /// 区间计算就会错乱。锁内只做 List/Dictionary 遍历与一次入队，不含 I/O。
    /// </para>
    /// </summary>
    private readonly object _tailRefillGate = new object();

    /// <summary>
    /// 「整体限速」判定器（状态机）。
    /// <para>
    /// 抽成独立类型不是为了好看，是为了**能自检**：<see cref="PreemptRound"/> 需要真实分片、
    /// 真实连接、真实计时器才能跑，而判定规则本身是纯逻辑（样本数 / 慢数 / 是否收尾 / 时间）。
    /// 抽出来之后自检可以覆盖「粘滞窗口」「收尾期豁免」「样本不足不判定」这些边界，
    /// 不必起真实下载。
    /// </para>
    /// </summary>
    private readonly OverallSlowGate _overallSlow = new OverallSlowGate();


    /// <summary>
    /// 当前允许的**在飞连接上限**（0 = 尚未接管，等于不限）。
    /// <para>
    /// 🚨 2026-11-08 第二次修正：原来这里是「连接数爬山」的目标值，实测零收益（日志只有 2 条、
    /// 两次都直接等于用户设的上限），已整段关闭。现在改由
    /// <see cref="UpdateEndgameCap"/> 接管：可领片数不够时把上限压下来，
    /// 避免几千个 worker 空转抢 <c>_tailRefillGate</c> 锁拖慢真正在跑的那几十路。
    /// </para>
    /// <para>
    /// 🚨 为什么是「限制在飞数」而不是「改 worker 数」：
    /// worker 池是一次性 <c>Task.Run</c> 开满的（见 <c>workerCount</c>），
    /// 运行中无法增减。所以降连接只能让多余 worker 在取片前排队等待 ——
    /// 效果等价（真正在跑的连接数就是 <see cref="_liveWorkers"/>），
    /// 而且完全不打扰已经在跑的那些连接（不重连、不重排分片、续传零影响）。
    /// </para>
    /// </summary>
    private int _climbCap;

    /// <summary>
    /// 收尾期**主动降并发**（2026-11-08 新增，取代已关闭的连接数爬山）。
    ///
    /// <para>
    /// 🚨 为什么必须降：分片表是下载开始前一次性切完的**静态片**，片数固定。于是
    /// <c>在飞连接数 = min(目标并发, 可领片数)</c>，
    /// <c>可领片数 ≈ 总片数 × (1 − 进度)</c>。
    /// 442MB / 128KB 片 = 约 3380 片，设 2048 路时：
    /// 进度超过 1 − 2048×128KB/442MB ≈ 39% 之后片就开始不够分；
    /// 到 99% 只剩 4.4MB = 34 片，其余 2000 多个 worker 全部空转。
    /// </para>
    ///
    /// <para>
    /// 空转不是免费的：每个空转 worker 每轮都要抢 <c>_tailRefillGate</c> 锁、
    /// 遍历 active 找最大片 —— 几千个 worker 每秒数万次无效加锁，
    /// 真正在下载的那几十路反而抢不到 CPU（用户实测「卡 28 秒，暂停再恢复立刻跑完」）。
    /// </para>
    ///
    /// <para>
    /// 所以这里按「当前可领片数」把 <see cref="_climbCap"/> 压下来。它只限制**在飞上限**，
    /// 不重连、不重排分片、不动续传 —— 已经在跑的连接完全不受影响。
    /// 额外留 <see cref="RefillProbeHeadroom"/> 条余量，保证仍有空闲 worker
    /// 能走到 <see cref="TryRefillTail"/> 去切大片（否则降并发会把补片一起锁死）。
    /// </para>
    /// </summary>
    private void UpdateEndgameCap(ChunkQueue queue, ConcurrentDictionary<string, Chunk> active)
    {
        // 与 workerCount 同口径：多链时目标并发也要按链数放大，否则收尾期会把
        // 512 个 worker 压回 256，等于把多链的并发优势又收回去了。
        int linkCount = (Options.AlternateUrls != null && Options.AlternateUrls.Count > 1)
            ? Options.AlternateUrls.Count : 1;
        int target = Options.ParallelCount * linkCount;
        if (target < 1) target = 1;
        if (target > ChunkSplitter.MaxRealConcurrency) target = ChunkSplitter.MaxRealConcurrency;

        // 可领片数 = 正在跑的 + 队列里排着的。这就是「现在最多能喂饱几路」。
        long afford = (long)active.Count + queue.Count;
        long cap = afford + RefillProbeHeadroom;
        if (cap > target) cap = target;
        if (cap < EndgameMinCap) cap = EndgameMinCap;

        int newCap = cap > int.MaxValue ? int.MaxValue : (int)cap;
        if (newCap == _climbCap)
            return;

        int old = _climbCap;
        _climbCap = newCap;

        // 只在「真的降到了目标以下」时记一条：开局 cap 等于目标并发是正常态，不必刷日志。
        // 收尾期只降不涨，所以一条就够，不会刷屏。
        if (newCap < target && (old == 0 || newCap < old))
        {
            _logger?.LogInfo(string.Format(
                "收尾期降并发：可领片数 {0}（在跑 {1} + 排队 {2}），目标 {3} 路，已把在飞上限压到 {4} 路以免空转抢锁。",
                afford, active.Count, queue.Count, target, newCap));
        }
    }

    /// <summary>
    /// 收尾期降并发的下限：再怎么收尾也不压到 64 路以下。
    /// 🚨 2026-11-08 实测：原来 4 路会把最后 1~2% 压成「只剩个位数片、
    /// 每个片靠 1 条连接下、这条连接被限速后反复重连磨 40 秒」（日志 12:59~13:00 段）。
    /// 抬到 64 保留「少空转抢锁」的好处，但绝不把最后一段逼成孤军奋战——
    /// 64 路足以让 TryRefillTail 把大片尾巴切碎后多路并行冲完。
    /// </summary>
    private const int EndgameMinCap = 64;

    /// <summary>
    /// 降并发时给「补片探针」留的余量：始终允许少量空闲 worker 越过上限去调
    /// <see cref="TryRefillTail"/>，否则降并发会把「切大片救收尾」这条路一起锁死。
    /// </summary>
    private const int RefillProbeHeadroom = 8;

    /// <summary>
    /// 把字节/秒格式化成「12.3 KB/s」这种人类可读形式。
    /// <para>只用于日志，不进界面 —— 界面速度格式化走 <c>Util.FormatSize</c> 那一套。</para>
    /// </summary>
    private static string FmtBps(double bps)
    {
        if (bps < 0) bps = 0;
        if (bps >= 1024 * 1024)
            return (bps / (1024.0 * 1024.0)).ToString("0.0") + " MB";
        if (bps >= 1024)
            return (bps / 1024.0).ToString("0.0") + " KB";
        return bps.ToString("0") + " B";
    }

    protected override async Task<Stream> StartDownload()
    {
        try
        {
            await _singleInstanceSemaphore.WaitAsync();
            _splitChunks.Clear();
            // 抢占尾巴分片的字节计数与阶段说明都必须在每次新下载开始时归零，
            // 否则上一轮残留的尾巴字节会让进度条一开始就超过 0%。
            Package.ExtraReceivedBytes = 0;
            Package.Phase = null;
            // 看门狗计数每轮必须复位：同一个实例会被反复复用，上一轮的「已停滞」
            // 留着的话，下一次用户手动取消会被误报成停滞中止。
            _stallLastBytes = -1;
            _stallLastAdvanceUtc = DateTime.UtcNow;
            _stallAbortRequested = false;
            // 准备阶段全程给可见状态：这几步都是网络往返，没有进度事件，
            // 界面会停在上一帧 —— 用户以为卡死了。400ms 后显示，快的话不闪。
            SchedulePhase("正在获取文件信息…");
            Package.TotalFileSize = await _requestInstances.First().GetFileSize().ConfigureAwait(false);
            Package.IsSupportDownloadInRange = await _requestInstances.First().IsSupportDownloadInRange().ConfigureAwait(false);
            // 探测资源标识（强 ETag 优先，回退 Last-Modified）。
            // 它有两个用途：① 每个分片请求带 If-Range，资源一变服务端就回 200 让我们停手；
            // ② 判断上次的续传状态是不是同一份文件。
            _validatorValue = await ProbeValidatorAsync(_globalCancellationTokenSource.Token).ConfigureAwait(false);
            // 2026-11-04：源文件指纹由调用方给（本地算的，不依赖服务端响应头）。
            // 见 ResumeState.SourceKey 的注释 —— 它兜住 Validator 探测不到时的空档。
            _sourceKeyValue = Options.SourceKey ?? "";
            CancelScheduledPhase();
            Package.Phase = null;

            // 续传：命中就用保存的分片表**覆盖** Planner 的结果。
            // 必须用原表，否则 Position 与区间对不上，写出来是错位的坏文件。
            _resumeKey = Package.InMemoryStream ? null : Package.FileName;
            ResumeState resume = await LoadResumeAsync(Package.TotalFileSize, _validatorValue, _globalCancellationTokenSource.Token).ConfigureAwait(false);

            // ⚠️ 落盘层必须在知道「有没有续传」之后创建：
            // 顺序落盘默认用 FileMode.Create，会清空目标文件；续传时那等于把已下好的数据删掉，
            // 而分片表还指着旧偏移，最终产出一个「长度对、内容坏」的文件。
            //
            // 续传时还要把「已可信的连续前缀」告诉落盘层：ApplyResume 会按安全余量把某些已完成
            // 区域退回去重下，那段在文件里是旧数据；若落盘层把文件长度当成已刷盘，重下的数据会被
            // 「已写过就丢弃」整段吃掉，worker 仍把 Position 推到片尾 → 报完成但文件没变长。
            long safeOffset = resume != null ? SafeResumeOffset(resume) : -1;
            Package.BuildStorage(Options.ReserveStorageSpaceBeforeStartingDownload, Options.MaximumMemoryBufferBytes,
            _logger, Options.StorageMode, Options.SequentialWindowBytes, resume != null, safeOffset,
            Options.BatchMaxCount, Options.BatchMaxBytes, Options.SequentialFragmentMerge);
            ValidateBeforeChunking(resume);

            // 「moov 优先」：MP4 的索引表常在文件末尾，先把它单独抓下来写到正确偏移，
            // 用户下到几 MB 就能开始看。只在全新下载时做（续传时索引要么已在文件里，
            // 要么等自然下完即可），任何失败都静默降级，绝不影响主流程。
            //
            // 🚨 位置必须在主下载**之前**（串行），但内部必须**并行分块**。这两个条件缺一不可：
            //   · 放到主下载之后并行跑 → 主下载的 64~256 条连接已把 CDN 单 IP 带宽吃满，
            //     moov 那 16 路只能抢到残渣（实测 45 秒才写进 26%），永远抓不完。
            //   · 内部只用 1 条连接串行读 → 夸克分享直链单连接仅 ~51 KB/s，
            //     5.5 MB 的 moov 要 113 秒，期间一个分片都没开始、文件长度 0、日志空，
            //     用户看到的就是「点了下载一直没反应」。
            // 现在：主下载开始前、连接池空闲时，16 路并行把 5.5 MB 拉满带宽 ≈ 2 秒。
            if (resume == null && Options.StorageMode != StorageMode.Sequential)
            {
                // 2026-11-19：顺序写不参与边下边看。
                // moov 优先是把文件尾的索引块提前抓下来写到正确偏移，本质是乱序写；
                // 在机械盘上这等于给顺序写塞进一次远距离寻道，而且用户已明确
                // 「顺序写不需要边下边看」。所以顺序写任务直接跳过这一段。
                SchedulePhase("正在准备边下边看…");
                await TryFetchMoovFirstAsync(_globalCancellationTokenSource.Token).ConfigureAwait(false);
                CancelScheduledPhase();
                Package.Phase = null;
            }

            if (resume != null)
            {
                ApplyResume(Package, resume);
                ClampResumeToStoragePrefix(Package);
                _logger?.LogInfo($"续传命中：{resume.Chunks.Length} 片，已有 {resume.ReceivedBytes}/{resume.TotalBytes} 字节");
            }
            else
            {
                _chunkHub.SetFileChunks(Package);
            }

            StartResumeSaver();

            // firing the start event after creating chunks
            OnDownloadStarted(new DownloadStartedEventArgs(Package.FileName, Package.TotalFileSize));

            if (Options.ParallelDownload)
            {
                await ParallelDownload(_pauseTokenSource.Token).ConfigureAwait(false);
            }
            else
            {
                await SerialDownload(_pauseTokenSource.Token).ConfigureAwait(false);
            }

            // ⚠️ 取消必须在这里显式转成异常，不能指望 ParallelDownload 抛 OCE。
            // bezzad 的 ChunkDownloader 把「已取消」当成单个分片失败：打一条 critical 日志、
            // 记到 chunk.FailoverCount，然后正常返回 —— 于是 WhenAll 正常完成，代码会继续
            // 走到下面的「内容校验 + ClearResumeAsync」，把用户的续传状态当成下载成功删掉
            // （实测现象：取消后既没有 .geziresume，又报「未校验」）。
            _globalCancellationTokenSource.Token.ThrowIfCancellationRequested();

            // 收尾：停保存器 → 最终保存 → 校验内容 → 清续传
            await StopResumeSaverAsync().ConfigureAwait(false);
            await SaveResumeSnapshotAsync(CancellationToken.None, finalSave: true).ConfigureAwait(false);

            // 🚨 校验之前必须先把落盘层的队列排空（2026-10-24 修的真 bug）。
            // 共写模式（SharedFileStorage → ConcurrentStream）把 packet 交给后台 Watcher 线程异步写，
            // 「所有分片都下完」只代表数据进了队列，不代表数据到了磁盘。
            // 不刷就校验 = 拿半截文件算哈希 → 间歇性报「长度对、内容错」，
            // 实测每次丢的都是最后一批里约一个 16KB packet，sha 失败率约 2/3。
            // 顺序写模式不受影响，因为它的 WriteAsync 内部就同步刷盘了。
            // 刷盘阶段：共写模式要把后台写队列排空，几百 MB 可能要几秒。
            // 这期间没有网络流量，必须显式告诉界面「在干本地活」，否则看起来像卡死。
            // 🚨 2026-11-22：分片落盘（顺序写）在“网络下完”之后还有一段本地活 ——
            //   合并线程要把临时片按序拼进目标文件。这段没走完时目标文件长度还没到总长，
            //   直接去校验必然失败（用户实测：长度核对拿到 -1 → 判失败 → 整份重下）。
            //   所以先把合并等完，并且全过程显示「正在合并分片：x%」，让界面不像是卡死。
            if (Package?.Storage is Storage.FragmentMergeStorage merging)
            {
                await WaitFragmentMergeAsync(merging).ConfigureAwait(false);
            }

            RefreshExtraReceivedBytes(force: true);
            SchedulePhase("正在写入磁盘…");
            var flushClock = System.Diagnostics.Stopwatch.StartNew();
            await (Package?.Storage?.FlushAsync(force: true) ?? Task.FromResult(true)).ConfigureAwait(false);
            flushClock.Stop();
            CancelScheduledPhase();
            _logger?.LogInfo("收尾：刷盘耗时 " + flushClock.ElapsedMilliseconds + " ms");

            // 校验阶段：SHA-256 几百 MB 要数秒，同样没有网络流量。
            RefreshExtraReceivedBytes(force: true);
            SchedulePhase("正在校验文件完整性…");
            var verifyClock = System.Diagnostics.Stopwatch.StartNew();
            VerifyOutcome verify = await VerifyContentAsync().ConfigureAwait(false);
            verifyClock.Stop();
            CancelScheduledPhase();
            _logger?.LogInfo("收尾：内容校验耗时 " + verifyClock.ElapsedMilliseconds + " ms");
            Package.Phase = null;

            // 哈希不符 != 文件坏了（2026-10-24 全量比对坐实）。
            // 夸克 getDownloadUrl 返回的 md5 字段与实际内容不符：本地与服务器逐字节一致，
            // 但两者都不等于接口声称的 md5。直接判「文件可能已损坏」会把好文件误杀。
            // 先抽样逐字节复核：全一致 = 元数据不可信；有不一致 = 真损坏。
            if (verify.HashMismatch)
            {
                // 🚨 2026-11-08：同一源文件「哈希不符」的复核结论做进程级缓存。
                //   夸克 md5 元数据不可信是**确定性**的（同一 SourceKey 每次都一样），
                //   第一次抽样确认后，后续同一源文件直接套用结论，跳过网络复核。
                string md5CacheKey = string.IsNullOrEmpty(_sourceKeyValue)
                    ? (Options.ExpectedMd5 ?? "")
                    : _sourceKeyValue;
                bool cachedUntrusted = !string.IsNullOrEmpty(md5CacheKey)
                    && Md5Untrusted.ContainsKey(md5CacheKey);

                int check = CrossCheckMatched;
                if (cachedUntrusted)
                {
                    // 已确认过「元数据不可信、内容可用」，不再抽样。
                    _logger?.LogInfo("哈希不符（同一源文件已确认元数据不可信），跳过抽样复核，按文件可用处理。");
                }
                else
                {
                    // 复核也是网络活，可能几秒；给个可见阶段，别让界面看起来像死掉。
                    SchedulePhase("正在复核文件内容…");
                    check = await CrossCheckAsync(_globalCancellationTokenSource.Token).ConfigureAwait(false);
                    CancelScheduledPhase();
                    Package.Phase = null;
                }

                if (check == CrossCheckDamaged)
                {
                    await ClearResumeAsync().ConfigureAwait(false);
                    throw new InvalidDataException(verify.Message);
                }
                // 🚨 2026-11-07：抽样 16 段全未取到时，补一条本地长度确认日志。
                //   纯日志、零行为：不改放行结论（红线：不在内容校验里用 Fail 拦长度），
                //   只让「长度对内容坏」这类共写固有风险在现场可被直接读出来。
                if (check == CrossCheckUnverified)
                {
                    try
                    {
                        long realLen = !string.IsNullOrWhiteSpace(Package.FileName)
                            && System.IO.File.Exists(Package.FileName)
                            ? new System.IO.FileInfo(Package.FileName).Length : -1;
                        _logger?.LogInfo(string.Format(
                            "抽样复核未取到远端样本，本地长度为 {0} 字节，应有 {1} 字节；"
                            + "长度一致仅说明已刷盘，内容仍待用户打开确认。",
                            realLen, Package.TotalFileSize));
                    }
                    catch { /* 纯诊断：只为把本地长度写进上面那条日志，取不到就不写，放行结论不受影响。 */ }
                }
                else if (check == CrossCheckMatched)
                {
                    // 抽样逐字节一致 → 元数据不可信成立，记缓存供后续同源文件复用。
                    if (!string.IsNullOrEmpty(md5CacheKey))
                        Md5Untrusted.TryAdd(md5CacheKey, 1);
                }

                // 🚨🚨 2026-11-14 改：把三种结论的文案彻底分开，不再一律写「文件可用」。
                //
                // 原来 CrossCheckUnverified（一段样本都没取到）也写「按元数据问题处理，文件可用」——
                // 可我们**根本没验证过内容**，只是长度对。用户日志里反复出现
                // 「抽样 16 段 x 256 KB，一致 0 段…」紧跟着「文件可用」，这是拿「无法验证」
                // 冒充「验证通过」，属于对用户撒谎。
                // 现在：能证明的才说「可用」，证不了的就明说「未校验」。
                if (check == CrossCheckMatched)
                {
                    verify = VerifyOutcome.Warn(
                        "内容已按服务器返回完整下载（抽样逐字节复核一致）；"
                        + "网盘接口给的哈希与实际内容不符，属元数据问题，文件可用");
                }
                else if (check == CrossCheckDamaged)
                {
                    // 这条分支上面已经 throw 了，这里只是兜底，保证不会误写「可用」
                    verify = VerifyOutcome.Fail("抽样复核", "文件内容与服务器不一致（抽样逐字节复核发现差异）。请重新下载。");
                }
                else
                {
                    // 未校验：长度对得上，但我们没有证据说明内容正确。
                    // 用 Skip 语义（Skipped=true）而不是 Warn，让上层和界面能把它单独标出来，
                    // 不再显示成「已校验通过」。
                    verify = VerifyOutcome.Skip(
                        "未完成内容校验（抽样复核没能取到远端样本，可能是直链已过期或网络受限）；"
                        + "文件已按服务器声明的长度下完，但内容尚未逐字节确认，建议打开检查后再决定是否保留");
                }
            }

            if (!verify.Ok)
            {
                // 内容不对：续传状态已无意义，必须清掉，否则下次接着往坏文件里续
                await ClearResumeAsync().ConfigureAwait(false);
                throw new InvalidDataException(verify.Message);
            }

            await ClearResumeAsync().ConfigureAwait(false);
            // 补一帧 Done = Total 的最终进度：完成帧不带 Progress，
            // 界面否则会停在最后一帧的 99.9%。此时校验已通过，Total 是真实值。
            RaiseCompletedProgress();
            _logger?.LogInfo("内容校验：" + verify.Message);

            await SendDownloadCompletionSignal(DownloadStatus.Completed).ConfigureAwait(false);
        }
        catch (OperationCanceledException exp) // or TaskCanceledException
        {
            // 用户取消：保留续传状态（很小），下次重新添加同一任务可从断点续。
            // 想彻底清干净由上层调 ResumeStore.ClearAsync 决定。
            await StopResumeSaverAsync().ConfigureAwait(false);

            // 🚨🚨 2026-11-07 修「下载途中右键删除并移除，.geziresume 又回来」：
            //   取消分支原本**无条件写一次最终快照**，与删除线程删文件形成竞态，
            //   谁后跑谁赢 —— 实测删完又冒出「已暂停」、续传命中 177 片。
            //   用户明确「删除并移除」时不再写快照，反而主动清一次。
            //   默认（普通暂停/取消）该回调为 null 或返回 false，行为逐字不变。
            bool deleteRemove = false;
            try
            {
                var probe = Options.IsDeleteRemoveRequested;
                if (probe != null) deleteRemove = probe();
            }
            catch { deleteRemove = false; }

            if (deleteRemove)
            {
                await ClearResumeAsync().ConfigureAwait(false);
                _logger?.LogInfo("删除并移除：取消流程不再写续传快照，已清除续传记录。");
            }
            else
            {
                // 必须补一次最终快照：周期保存器默认 3 秒一轮，短任务被取消时可能一次都没跑过，
                // 只停保存器而不落盘 = 取消后完全没有续传信息（实测 24MB / 0.3 秒的下载就命中）。
                await SaveResumeSnapshotAsync(CancellationToken.None, finalSave: true).ConfigureAwait(false);
            }
            // 🚨 2026-11-22：这次「取消」不是用户点的，是停滞看门狗发起的。
            //   报「已取消」界面会显示成「已暂停」，用户看不出发生了什么；改成报失败
            //   并带上专门的异常类型，上层 FusionDownloader 认得它 —— 先换一张链试一次，
            //   再不行就把这条明确的原因交给用户（进度已保留，点重试接着下）。
            //   续传快照上面已经写过了，这里不需要重复保存。
            if (_stallAbortRequested)
            {
                var stalled = new LinkStalledException(
                    "连续 " + (StallAbortSeconds / 60) + " 分钟没有任何字节落盘：最后几个分片的请求被服务端反复拒绝，"
                    + "直链多半已经失效。进度已保留，重新取链或点「重试下载」可以接着下。");
                _logger?.LogError(stalled, "本次下载因长期无进展被中止，交由上层重新取链。");
                // 走引擎自己的终态通道（而不是直接抛）：这条路径会刷盘、释放 Storage、
                // 把 Error 送进 DownloadFileCompleted，上层才拿得到原因。
                // 直接抛会跳过 Storage 释放，正是 671509b 修的那个终结器刷盘崩溃。
                await SendDownloadCompletionSignal(DownloadStatus.Failed, stalled).ConfigureAwait(false);
                return null;
            }

            await SendDownloadCompletionSignal(DownloadStatus.Stopped, exp).ConfigureAwait(false);
        }
        catch (Exception exp)
        {
            await StopResumeSaverAsync().ConfigureAwait(false);

            // 资源变更 / 区间不符 / 内容校验失败 → 分片表与目标文件都已不可信，清续传。
            // 其它失败（网络抖动、CDN 503 超限）→ 保留续传，下次接着下。
            if (exp is FatalChunkException || exp is InvalidDataException)
            {
                await ClearResumeAsync().ConfigureAwait(false);
            }
            else
            {
                await SaveResumeSnapshotAsync(CancellationToken.None, finalSave: true).ConfigureAwait(false);
            }

            await SendDownloadCompletionSignal(DownloadStatus.Failed, exp).ConfigureAwait(false);
        }
        finally
        {
            await StopResumeSaverAsync().ConfigureAwait(false);
            _singleInstanceSemaphore.Release();
            await Task.Yield();
        }

        return Package.Storage?.OpenRead();
    }

    private async Task SendDownloadCompletionSignal(DownloadStatus state, Exception error = null)
    {
        var isCancelled = state == DownloadStatus.Stopped;
        Package.IsSaveComplete = state == DownloadStatus.Completed;
        Status = state;
        // 任务终态（完成/取消/失败）必须强制刷盘，不能因为处于暂停而跳过。
        // 🚨 2026-12-04（T07 配套修复）：这里**必须吞掉** FlushTimeoutException ——
        //   本方法在「取消」「失败」两条路径上也会被调用，而刷盘超时是收尾路径的失败。
        //   不吞的话，用户点取消会收到一条"刷盘超时"异常，把真实的取消原因盖掉。
        try
        {
            await (Package?.Storage?.FlushAsync(force: true) ?? Task.FromResult(true)).ConfigureAwait(false);
        }
        catch (FlushTimeoutException flushEx)
        {
            _logger?.LogWarning("终态刷盘超时（已忽略，保留原终态 " + state + "）：" + flushEx.Message);
        }
        await (_logger?.FlushAsync() ?? Task.FromResult(0)).ConfigureAwait(false);
        OnDownloadFileCompleted(new AsyncCompletedEventArgs(error, isCancelled, Package));
    }

    /// <summary>
    /// 运行中热切换直链（2026-11-22）。
    /// <para>
    /// 只把**后续请求**的地址换掉 —— <see cref="Request.Redirect"/> 改的是模板请求，
    /// 每个分片发起下一次 Range 时才读它；已经在飞的那条连接用它自己建好的
    /// <c>HttpWebRequest</c>，把手里的分片下完自然结束。
    /// </para>
    /// <para>
    /// 🚨 为什么需要它：`FusionDownloader` 的降速自愈原来是 `CancelAsync()` 把整个
    /// 服务实例判死再重建 —— 连接池全灭（16 次 TCP+TLS 握手空窗）、速度计从 0 起、
    /// 诊断快照读到活跃连接 0（车道全灰）、5 秒平滑要重新爬。用户实测那段断崖
    /// 「13:38:58 自愈 → 13:39:01 总速度 0 B/s → 13:39:11 才回到 2%」就是这四层叠加。
    /// 走这里换链：统计、连接池、进度适配器全部原地不动，速度曲线是过渡不是断崖。
    /// </para>
    /// <returns>地址合法并已生效返回 true；实例还没准备好或地址非法返回 false。</returns>
    /// </summary>
    public bool HotSwitchLink(string address)
    {
        Request first = _requestInstances != null ? _requestInstances.FirstOrDefault() : null;
        if (first == null) return false;
        return first.Redirect(address);
    }

    /// <summary>
    /// 让所有还没下完的分片在下一轮读取循环开头主动断开、用**新地址**重连（2026-11-22）。
    /// <para>
    /// 🚨 为什么热切换之后必须调它：<see cref="HotSwitchLink"/> 只改「下一次请求用哪个地址」，
    /// 而此刻在飞的那批连接全都还挂在旧链上。实测（14:38:30 那轮）：512 路并发、
    /// 分片 1.45 MB、旧链单连接只有 8.6 KB/s —— 一个分片要 170 秒才下得完，
    /// 也就是说热切换之后要把近三分钟才有第一批新请求用上新链，在这之前速度一点不涨。
    /// </para>
    /// <para>
    /// <see cref="Chunk.RequestExternalReconnect"/> 是「读并清除」语义，由
    /// <c>ChunkDownloader.ReadStream</c> 每轮开头消费，断开后走零退避重连；
    /// 还受 <c>MaxSpeedReconnects</c> 额度约束，不会变成无限重连。
    /// </para>
    /// </summary>
    /// <returns>打上重连标记的分片数。</returns>
    public int RequestReconnectUnfinished()
    {
        int n = 0;
        Chunk[] chunks = Package != null ? Package.Chunks : null;
        bool forced = Options.StorageMode == StorageMode.Sequential;

        // 2026-11-22：顺序写时把「已刷盘 / 窗口内待写」记一行，换链后能直接看出
        // 有多少数据悬在内存窗口里（那也是「断流后磁盘不动」期间的真实数据量）。
        if (chunks != null && Options.StorageMode == StorageMode.Sequential)
        {
            try
            {
                long flushed = Package.FlushedBytes;
                long pending = Package.ReceivedBytesSize - flushed;
                if (pending < 0) pending = 0;
                _logger?.LogInfo("换链全断：已刷盘 " + (flushed / 1048576.0).ToString("0.0")
                    + " MB，窗口内待写 " + (pending / 1048576.0).ToString("0.0")
                    + " MB，将让全部未完成分片用新直链重连。");
            }
            catch
            {
                // 只写日志，失败不影响断流
            }
        }
        if (chunks != null)
        {
            foreach (Chunk c in chunks)
            {
                if (c == null || c.IsDownloadCompleted()) continue;
                // 🚨 2026-11-22：必须重置慢连接换连接的额度，否则「全断」断不干净 ——
                //   ReadStream 消费标记时要过 MaxSpeedReconnects 那一关，额度用完的分片
                //   会把标记丢掉、连接继续挂着旧链（日志里「第 2/3 次」一百多条）。
                c.ResetSpeedReconnects();
                // 2026-11-22：只有顺序写需要「强制绕过限速闸门」—— 它的落盘前缀必须跟上，
                // 旧直链上挂着不换会永久卡住。共写不需要（每片独立位置，旧链能下就让它下），
                // 而且强制全断在共写里是纯亏：池里往往只有一条同主机直链，断了也换不到东西。
                if (forced) c.RequestForcedReconnect(); else c.RequestExternalReconnect();
                n++;
            }
        }

        // 🚨 抢占切出来的后半段登记在 _splitChunks 里，不在 Package.Chunks 里。
        //   漏掉它们 = 这些片继续用旧链接着下，用户看到的就是「换了链还有一部分没换」。
        foreach (var kv in _splitChunks)
        {
            Chunk extra = kv.Value;
            if (extra == null || extra.IsDownloadCompleted()) continue;
            extra.ResetSpeedReconnects();
            if (forced) extra.RequestForcedReconnect(); else extra.RequestExternalReconnect();
            n++;
        }
        return n;
    }

    /// <summary>
    /// 发一次 <c>Range: bytes=0-0</c> 探测，抓取资源标识（强 ETag / Last-Modified）。
    /// 失败一律返回空串 —— 探测不到就不做 If-Range，不能让探测本身挡住下载。
    /// </summary>
    private async Task<string> ProbeValidatorAsync(CancellationToken cancel)
    {
        IContentValidator validator = Options.Validator;
        if (validator == null)
        {
            return "";
        }

        Request first = _requestInstances.FirstOrDefault();
        if (first == null || first.Address == null)
        {
            return "";
        }

        // 🚨 先吃「已经抓过的响应头」：GetFileSize / IsSupportDownloadInRange 刚发过一次
        // Range: bytes=0-0，ETag 与 Last-Modified 都已经在 Request 的缓存里。
        // 再发一次一模一样的请求纯属浪费 —— 每次往返都要重新做 TCP+TLS 握手
        // （OpenSSL 桥 200~600ms，夸克 CDN 慢时 1~2 秒），
        // 这正是用户说的「点了下载要等几秒才开始」的主因之一。
        string cached = first.GetCachedValidator();
        if (string.IsNullOrEmpty(cached) == false)
        {
            _logger?.LogDebug("资源标识直接取自响应头缓存：" + cached);
            return cached;
        }

        try
        {
            var request = new ChunkRequest
            {
                Url = first.Address.AbsoluteUri,
                Start = 0,
                End = 0,
                TimeoutMs = Options.RequestConfiguration != null ? Options.RequestConfiguration.Timeout : 30000,
            ConnectionLimit = Options.ParallelCount,
            };

            RequestConfiguration cfg = first.Configuration;
            if (cfg != null)
            {
                request.UserAgent = cfg.UserAgent;
                request.Referer = cfg.Referer;
                if (cfg.Headers != null)
                {
                    request.Cookie = cfg.Headers["Cookie"];
                    request.Origin = cfg.Headers["Origin"];
                }
            }

            using (ChunkResponse response = await Options.Transport.OpenAsync(request, cancel).ConfigureAwait(false))
            {
                return validator.Capture(response);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning("探测资源标识失败（将不使用 If-Range）：" + ex.Message);
            return "";
        }
    }

    /// <summary>
    /// 「moov 优先」：把 MP4 的索引表（moov）单独抓下来写到文件的正确偏移。
    ///
    /// <para>
    /// 为什么需要：没做 faststart 的 MP4（ffmpeg 默认输出）结构是
    /// <c>ftyp → free → mdat(全部视频数据) → moov(索引)</c>，索引紧贴文件尾。
    /// 播放器必须先读 moov 才知道怎么解码，所以「只下了前几 MB」的半截文件一律报
    /// 「无法播放」。实测样本 82.mp4：83,395,509 字节，moov 在偏移 83,260,432，仅 132 KB。
    /// 把这一小块提前抓下来，用户下到几 MB 就能开始看。
    /// </para>
    ///
    /// <para>
    /// <b>全程尽力而为</b>：任何一步失败都只记一条日志然后返回，绝不影响主下载流程。
    /// 多发的最坏情况是 2 个 Range 请求（头部 64 KB + 尾部 4 MB）。
    /// </para>
    /// </summary>
    private async Task TryFetchMoovFirstAsync(CancellationToken cancel)
    {
        if (!Options.EnableMoovFirst) { _logger?.LogDebug("moov 优先：EnableMoovFirst=false，跳过"); return; }
        if (Package.TotalFileSize <= 0) { _logger?.LogDebug("moov 优先：总长为 0，跳过"); return; }
        if (!Mp4Moov.LooksLikeMp4(Package.FileName)) { _logger?.LogDebug("moov 优先：不是 MP4（" + Package.FileName + "），跳过"); return; }

        // 🚨🚨 2026-11-07：顺序写默认**不做** moov 优先。
        //   moov 优先必须 EnsureLength(总长) 预分配才能把索引写到文件尾，
        //   那会让顺序写的文件第一秒就是 45MB 全零 —— 长度不再等于真实进度，
        //   播放器按索引读到中间全是零，只能播开头一小段（用户实测）。
        //   「连续增长」与「边下边看」在顺序写下互斥，这里选前者（诚实降级为下完才能播）。
        //   共写（StorageMode.Shared）不受影响，照旧走 moov 优先（用户实测可用）。
        //   MoovFirstOnSequential 默认 false；置 true 才回到改造前行为。
        if (Options.StorageMode == StorageMode.Sequential && !Options.MoovFirstOnSequential)
        {
            _logger?.LogInfo("顺序写：跳过 moov 优先以保持文件连续增长（视频下完即可播放）；"
                + "如需边下边看可改用共写模式。");
            return;
        }

        IChunkTransport transport = Options.Transport;
        Request first = _requestInstances.FirstOrDefault();
        if (transport == null || first == null || first.Address == null)
        {
            _logger?.LogDebug("moov 优先：取流通道或请求模板不可用，跳过");
            return;
        }
        _logger?.LogDebug("moov 优先：开始探测（总长 " + Package.TotalFileSize + "，文件 " + Package.FileName + "）");

        // 🚨 必须有总预算兜底。实测夸克分享直链单连接只有 ~51 KB/s，而 moov 可以有
        // 5 MB 以上（573 MB 样本实测 5,795,878 字节）；内部已改成 16 块并行，
        // 正常几秒就能抓完，这个预算只是防止极端情况无限拖下去。
        // 注意：.NET Framework 的 ConnectStream.ReadAsync 不响应 CancellationToken，
        // 所以预算只能中断建连，中断不了正在传输的读 —— 真正保证「不卡」的是并行分块。
        //
        // 🚨🚨 2026-11-14 修 issue #19：原来是 8000 ms，对「moov 在文件尾且体积大」的文件
        // （用户实测 6,999,329 字节的 moov 在偏移 7,410,712,443）根本不够 —— 而每块都要
        // 新建 TLS 连接（无连接池），7 MB / 64 块每块都要握手，8 秒必然超时。
        // 超时后原本是**永久放弃**，用户这辈子都只能等下完才能播。
        // 现在：预算抬到 30 秒，且失败/超时后再起一次后台重试（不占主下载线程）。
        const int MoovBudgetMs = 30000;
        using (var budget = CancellationTokenSource.CreateLinkedTokenSource(cancel))
        {
            budget.CancelAfter(MoovBudgetMs);
            try
            {
                await FetchMoovCoreAsync(transport, first, budget.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                if (cancel.IsCancellationRequested) throw;   // 用户取消，照常往上抛
                _logger?.LogInfo("moov 优先：超过 " + (MoovBudgetMs / 1000)
                    + " 秒预算，转后台重试一次（不影响下载，只是晚一点才能边下边看）");
                ScheduleMoovRetry(transport, first, cancel);
            }
            catch (Exception ex)
            {
                // 尽力而为：索引没抓到不影响正常下载，只是用户得多等一会儿才能播
                _logger?.LogWarning("moov 优先失败（不影响下载），转后台重试一次：" + ex.Message);
                ScheduleMoovRetry(transport, first, cancel);
            }
        }
    }

    /// <summary>
    /// moov 优先失败后的后台重试（2026-11-14 修 issue #19）。
    /// <para>
    /// 为什么要重试：失败多半是「连不上/太慢/被 CDN 掐」这类瞬时问题，而 moov 抓到之前
    /// 半截 MP4 一律播不了。第一次失败时给更长的预算（60 秒）在后台再试一遍，
    /// 成功就悄悄写好索引，用户下到一半就能播；再失败就算了，只留一条日志。
    /// </para>
    /// <para>不占主下载线程：扔到线程池，任何异常都只记日志，绝不影响下载。</para>
    /// </summary>
    private void ScheduleMoovRetry(IChunkTransport transport, Request first, CancellationToken cancel)
    {
        if (transport == null || first == null || cancel.IsCancellationRequested) return;
        const int RetryBudgetMs = 60000;
        Task.Run(async () =>
        {
            try
            {
                using (var budget = CancellationTokenSource.CreateLinkedTokenSource(cancel))
                {
                    budget.CancelAfter(RetryBudgetMs);
                    await FetchMoovCoreAsync(transport, first, budget.Token).ConfigureAwait(false);
                    _logger?.LogInfo("moov 优先：后台重试成功，索引表已补齐（现在就能边下边看）");
                }
            }
            catch (OperationCanceledException)
            {
                // 用户取消或再次超时：静默放弃，不刷屏
            }
            catch (Exception ex)
            {
                _logger?.LogDebug("moov 优先：后台重试仍失败（不影响下载）：" + ex.Message);
            }
        }, cancel);
    }

    /// <summary>「moov 优先」的主体：探测 mdat 结尾 → 定位 moov → 抓取 → 写入正确偏移。</summary>
    private async Task FetchMoovCoreAsync(IChunkTransport transport, Request first, CancellationToken cancel)
    {
        long total = Package.TotalFileSize;

        // ① 读头部 64 KB，找 mdat 的结束位置（= moov 的起点）
        long mdatEnd;
        bool hasTailMoov;
        using (ChunkResponse head = await OpenRangeAsync(transport, first, 0,
                   Math.Min(Mp4Moov.HeadProbeBytes - 1, total - 1), cancel).ConfigureAwait(false))
        {
            byte[] headBuf = await ReadAllAsync(head.Stream, Mp4Moov.HeadProbeBytes, cancel).ConfigureAwait(false);
            hasTailMoov = Mp4Moov.TryFindMdatEnd(headBuf, headBuf.Length, total, out mdatEnd);
        }

        if (!hasTailMoov)
        {
            // 要么已经 faststart（moov 在头部），要么结构不认识 —— 都不用管
            _logger?.LogDebug("moov 优先：头部没找到 mdat 结尾（可能已 faststart 或结构不认识），跳过");
            return;
        }

        // ② 只读 16 字节拿到 moov 的 box 头（size + type），不读整个 moov
        //    实测 573 MB 样本的 moov 有 5.5 MB，先整段读再判断会白等 100 秒以上。
        Mp4MoovInfo info;
        using (ChunkResponse box = await OpenRangeAsync(transport, first, mdatEnd,
                   Math.Min(mdatEnd + 15, total - 1), cancel).ConfigureAwait(false))
        {
            byte[] boxBuf = await ReadAllAsync(box.Stream, 16, cancel).ConfigureAwait(false);
            if (!Mp4Moov.TryFindMoovInTail(boxBuf, boxBuf.Length, mdatEnd, total, out info))
            {
                _logger?.LogInfo("moov 优先：mdat 之后不是 moov（偏移 " + mdatEnd + "），跳过");
                return;
            }
        }

        if (info == null || info.Size < 8 || info.Offset < 0 || info.Offset + info.Size > total)
        {
            _logger?.LogInfo("moov 优先：moov 区间不合理，跳过");
            return;
        }

        // ③ 并行分块抓取：实测夸克分享直链的 ~51 KB/s 是**每连接**上限，不是总带宽上限
        //    （16 路实测合计 816 KB/s ≈ 16×51，与理论完全吻合；单路串行读 5.5 MB 要 113 秒）。
        //    并行度取 64：此时主下载尚未开始、连接池空闲，64 路能把 5.5 MB 在 ~2 秒内拉完。
        //    每块读完立即写到最终偏移，内存峰值 = 单块大小。
        //    并发写安全：写的是文件里同一段字节，与分片下载内容完全一致，
        //    ConcurrentStream 的写路径有 _streamLock 串行化，重复写同一份数据无害。
        Package.Storage.EnsureLength(total);

        const int MoovParallel = 64;
        const int MinPieceBytes = 128 * 1024;
        long moovStart = info.Offset;
        long moovSize = info.Size;

        int pieces = MoovParallel;
        while (pieces > 1 && moovSize / pieces < MinPieceBytes) pieces--;
        long pieceBytes = (moovSize + pieces - 1) / pieces;

        var tasks = new Task[pieces];
        var written = new int[pieces];
        for (int i = 0; i < pieces; i++)
        {
            int idx = i;
            long pStart = moovStart + (long)idx * pieceBytes;
            if (pStart >= moovStart + moovSize) { tasks[idx] = Task.FromResult(0); continue; }
            long pEnd = Math.Min(pStart + pieceBytes, moovStart + moovSize) - 1;
            int want = (int)(pEnd - pStart + 1);
            tasks[idx] = Task.Run(async () =>
            {
                try
                {
                    using (ChunkResponse piece = await OpenRangeAsync(transport, first, pStart, pEnd, cancel).ConfigureAwait(false))
                    {
                        byte[] buf = await ReadAllAsync(piece.Stream, want, cancel).ConfigureAwait(false);
                        if (buf != null && buf.Length == want)
                        {
                            Package.Storage.WriteBypass(pStart, buf, buf.Length);
                            written[idx] = 1;
                        }
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    _logger?.LogWarning("moov 优先：第 " + idx + " 块读取失败（不影响下载）：" + ex.Message);
                }
            }, cancel);
        }

        try
        {
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning("moov 优先：并行抓取异常（不影响下载）：" + ex.Message);
        }

        int okCount = 0;
        for (int i = 0; i < written.Length; i++) okCount += written[i];

        // 🚨 2026-12-04（T07 配套修复）：moov 优先是「锦上添花」，它自己的刷盘超时
        //   绝不能把整条下载判死（本方法全程都按"不影响下载"处理）。
        try
        {
            await Package.Storage.FlushAsync(force: true).ConfigureAwait(false);
        }
        catch (FlushTimeoutException flushEx)
        {
            _logger?.LogWarning("moov 优先：刷盘超时（不影响下载）：" + flushEx.Message);
        }

        if (okCount == pieces)
        {
            _logger?.LogInfo("moov 优先：已提前写入索引 " + moovSize + " 字节 @ " + moovStart
                + "（" + pieces + " 块并行，下到几 MB 即可播放）");
        }
        else
        {
            _logger?.LogWarning("moov 优先：只抓到 " + okCount + "/" + pieces
                + " 块，索引不完整（不影响下载，稍后自然下完即可播放）");
        }
    }

    /// <summary>按区间发一次 Range 请求（moov 优先专用）。</summary>
    private async Task<ChunkResponse> OpenRangeAsync(IChunkTransport transport, Request template,
        long start, long end, CancellationToken cancel)
    {
        var request = new ChunkRequest
        {
            Url = template.Address.AbsoluteUri,
            Start = start,
            End = end,
            TimeoutMs = Options.RequestConfiguration != null ? Options.RequestConfiguration.Timeout : 30000,
            ConnectionLimit = Options.ParallelCount,
        };

        RequestConfiguration cfg = template.Configuration;
        if (cfg != null)
        {
            request.UserAgent = cfg.UserAgent;
            request.Referer = cfg.Referer;
            if (cfg.Headers != null)
            {
                request.Cookie = cfg.Headers["Cookie"];
                request.Origin = cfg.Headers["Origin"];
            }
        }
        ChunkResponse response = await transport.OpenAsync(request, cancel).ConfigureAwait(false);

        // 必须校验区间（2026-10-24 修的静默损坏隐患）。
        // 主下载路径有 ChunkDownloader 的 GuardChunk 守着，moov 优先这条路原来**完全没有校验**：
        // 若服务器对某个 Range 请求回 200（整个文件），ReadAllAsync 会把文件开头的数据
        // 写到 moov 的真实偏移上 -> 文件长度对、内容错、哈希不符，而且抽样很容易漏掉文件尾部。
        IContentValidator validator = Options.Validator;
        if (validator != null && response != null)
        {
            ChunkGuardResult guard = validator.GuardChunk(request, response);
            if (guard != ChunkGuardResult.Ok)
            {
                try { response.Dispose(); } catch { /* 抛 FatalChunkException 之前先释放这条已判定不符的响应；释放失败不能盖住真正要报的区间错误。 */ }
                throw new FatalChunkException("moov 优先：区间响应不符（" + guard
                    + "，请求 " + start + "-" + end + "）");
            }
        }
        return response;
    }

    /// <summary>
    /// 哈希不符时的二次确认：抽样与服务器逐字节比对。
    /// <para>
    /// 实测（2026-10-24）：夸克 <c>getDownloadUrl</c> 返回的 <c>md5</c> 与实际内容不符 ——
    /// 432,229,242 字节的文件，本地哈希 == 服务器实际内容哈希（745515ec...），
    /// 但都 != 接口声称的 md5（1c774105...）。所以「哈希不符」必须先排除「元数据不可信」，
    /// 否则会把完好的文件误判成损坏。抽 16 段 x 1 MB：全部逐字节一致 -> 元数据问题；
    /// 任何一段不一致 -> 真损坏。
    /// </para>
    /// </summary>
    /// <summary>抽样复核：发现确实不一致的字节（真损坏）。</summary>
    private const int CrossCheckDamaged = 0;

    /// <summary>抽样复核：取到了样本且逐字节一致（元数据不可信，文件可用）。</summary>
    private const int CrossCheckMatched = 1;

    /// <summary>抽样复核：一段样本都没取到，无法比对（不能据此判损坏）。</summary>
    private const int CrossCheckUnverified = 2;

    private async Task<int> CrossCheckAsync(CancellationToken cancel)
    {
        // 🚨 2026-11-08：段数从 16 降到 4。
        //   16 段 × 256KB = 4MB，但夸克直链单连接 ~51KB/s，16 段并发也要 20 秒才勉强出结果，
        //   实测「一致 0 段，不一致 0 段，未取到 16 段」—— 纯白跑，还让界面挂「复核中」17 秒。
        //   配合 md5 不可信缓存（见 Md5UntrustedCache），绝大多数夸克文件连这几段都不用跑。
        //
        // 🚨🚨 2026-11-14 改：采样点从「4 段均匀分布」改成「头 + 尾 + 中间两段」。
        //
        // 为什么要改：均匀 4 段在 22GB 上的覆盖率是 1MB/22GB = 0.0045%，
        // 而且**头尾完全没有保护** —— 头错了文件格式直接打不开（ftyp / 压缩包头），
        // 尾错了 MP4 的 moov、RAR/ZIP 的中心目录全丢（表现为「能解压但最后报错」）。
        // 中间错了反而容易被用户当场发现。
        // 现在固定采样：偏移 0 起 1MB、末尾 1MB、以及 1/3 与 2/3 处各 512KB，
        // 总采样 3MB（覆盖率 0.0136%），但头尾是**确定性覆盖**。
        const int Samples = 4;
        const int HeadTailBytes = 1024 * 1024;
        const int MidBytes = 512 * 1024;

        const int TotalBudgetMs = 12000;

        long total = Package.TotalFileSize;
        string path = Package.FileName;
        if (total <= 0 || string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            return CrossCheckUnverified;
        }

        IChunkTransport transport = Options.Transport;
        Request template = _requestInstances != null ? _requestInstances.FirstOrDefault() : null;
        if (transport == null || template == null || template.Address == null)
        {
            return CrossCheckUnverified;
        }

        // 计算四个采样区间（头 / 三分点 / 三分之二点 / 尾）。
        // 文件很小时按比例收缩，避免区间互相重叠或越界。
        long[] starts = new long[Samples];
        long[] ends = new long[Samples];
        {
            long headLen = Math.Min(HeadTailBytes, Math.Max(1L, total / 4));
            long tailLen = headLen;
            long midLen = Math.Min(MidBytes, Math.Max(1L, total / 8));

            starts[0] = 0;
            ends[0] = Math.Min(total - 1, headLen - 1);

            long t1 = total / 3;
            starts[1] = Math.Max(0, t1 - midLen / 2);
            ends[1] = Math.Min(total - 1, starts[1] + midLen - 1);

            long t2 = (total * 2) / 3;
            starts[2] = Math.Max(0, t2 - midLen / 2);
            ends[2] = Math.Min(total - 1, starts[2] + midLen - 1);

            starts[3] = Math.Max(0, total - tailLen);
            ends[3] = total - 1;

            // 去重：文件太小时相邻区间可能重叠，重叠的跳过（记 3=没取到 之外单独标记不参与统计）
            for (int i = 1; i < Samples; i++)
            {
                if (starts[i] <= ends[i - 1])
                {
                    starts[i] = ends[i - 1] + 1;
                    if (starts[i] >= total)
                    {
                        starts[i] = -1;   // 标记为「无区间」
                        ends[i] = -1;
                    }
                }
            }
        }

        // 0=没跑 1=一致 2=不一致 3=没取到
        int[] results = new int[Samples];
        string[] reasons = new string[Samples];

        using (var budget = CancellationTokenSource.CreateLinkedTokenSource(cancel))
        {
            budget.CancelAfter(TotalBudgetMs);
            var tasks = new Task[Samples];
            for (int i = 0; i < Samples; i++)
            {
                int idx = i;
                if (starts[idx] < 0 || starts[idx] >= total)
                {
                    results[idx] = 3;
                    tasks[idx] = Task.FromResult(0);
                    continue;
                }
                long start = starts[idx];
                long end = ends[idx];
                tasks[idx] = Task.Run(() => CompareSampleAsync(
                    transport, template, path, start, end, results, reasons, idx, budget.Token));
            }

            try
            {
                await Task.WhenAll(tasks).ConfigureAwait(false);
            }
            catch
            {
                // 单段异常已在 CompareSampleAsync 内部吞掉并记 3，这里兜底
            }
        }

        int same = 0, diff = 0, missed = 0;
        string firstReason = null;
        for (int i = 0; i < Samples; i++)
        {
            if (results[i] == 1) same++;
            else if (results[i] == 2) diff++;
            else
            {
                missed++;
                if (firstReason == null && !string.IsNullOrEmpty(reasons[i]))
                {
                    firstReason = reasons[i];
                }
            }
        }

        // 日志按真实采样区间报告（头/尾 1MB + 中间 512KB，不再统一写 256KB）
        long sampledBytes = 0;
        for (int i = 0; i < Samples; i++)
        {
            if (starts[i] >= 0 && ends[i] >= starts[i]) sampledBytes += ends[i] - starts[i] + 1;
        }

        _logger?.LogInfo("哈希复核：抽样 " + Samples + " 段（头/尾各 1MB + 中间两段各 512KB，共 "
            + (sampledBytes / 1024) + " KB），一致 "
            + same + " 段，不一致 " + diff + " 段，未取到 " + missed + " 段"
            + (string.IsNullOrEmpty(firstReason) ? "" : "（首个失败原因：" + firstReason + "）"));

        if (diff > 0)
        {
            return CrossCheckDamaged;
        }
        if (same > 0)
        {
            return CrossCheckMatched;
        }
        // 一段都没取到：直链可能已被服务端限流/作废，无法比对。
        // 绝不能当成「复核一致」去告诉用户，也绝不能当成「损坏」把好文件杀掉。
        return CrossCheckUnverified;
    }

    /// <summary>
    /// 抽样复核的一段：拉取远端同区间，与本地同偏移逐字节比对。
    /// 结果写进 <paramref name="results"/>：1=一致 2=不一致 3=没取到。
    /// </summary>
    private async Task CompareSampleAsync(IChunkTransport transport, Request template, string path,
        long start, long end, int[] results, string[] reasons, int idx, CancellationToken cancel)
    {
        int want = (int)(end - start + 1);
        if (want <= 0)
        {
            results[idx] = 3;
            return;
        }

        ChunkResponse resp = null;
        try
        {
            resp = await OpenRangeAsync(transport, template, start, end, cancel).ConfigureAwait(false);
            if (resp == null)
            {
                reasons[idx] = "没有响应";
                results[idx] = 3;
                return;
            }
            if (resp.StatusCode != 200 && resp.StatusCode != 206)
            {
                reasons[idx] = "HTTP " + resp.StatusCode;
                results[idx] = 3;
                return;
            }

            byte[] remote = await ReadAllAsync(resp.Stream, want, cancel).ConfigureAwait(false);
            if (remote == null || remote.Length != want)
            {
                reasons[idx] = "只读到 " + (remote == null ? 0 : remote.Length) + "/" + want + " 字节";
                results[idx] = 3;
                return;
            }

            byte[] local = new byte[want];
            int read = 0;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read,
                       FileShare.ReadWrite | FileShare.Delete))
            {
                fs.Seek(start, SeekOrigin.Begin);
                while (read < want)
                {
                    int n = fs.Read(local, read, want - read);
                    if (n <= 0) break;
                    read += n;
                }
            }
            if (read != want)
            {
                reasons[idx] = "本地只读到 " + read + "/" + want + " 字节";
                results[idx] = 3;
                return;
            }

            for (int k = 0; k < want; k++)
            {
                if (local[k] != remote[k])
                {
                    results[idx] = 2;
                    return;
                }
            }
            results[idx] = 1;
        }
        catch (OperationCanceledException)
        {
            reasons[idx] = "超时或被取消";
            results[idx] = 3;
        }
        catch (Exception ex)
        {
            reasons[idx] = ex.Message;
            results[idx] = 3;
        }
        finally
        {
            if (resp != null) { try { resp.Dispose(); } catch { /* 抽样响应的释放放在 finally：失败已记进 results/reasons，释放异常不能盖住复核结论。 */ } }
        }
    }

    /// <summary>把流读满（或读到 EOF），返回实际读到的字节。</summary>
    private static async Task<byte[]> ReadAllAsync(Stream stream, int maxBytes, CancellationToken cancel)
    {
        if (stream == null) return null;
        int cap = maxBytes > 0 ? maxBytes : 1024 * 1024;
        var buffer = new byte[cap];
        int total = 0;
        while (total < cap)
        {
            int n = await stream.ReadAsync(buffer, total, cap - total, cancel).ConfigureAwait(false);
            if (n <= 0) break;
            total += n;
        }
        if (total == buffer.Length) return buffer;
        var trimmed = new byte[total];
        Buffer.BlockCopy(buffer, 0, trimmed, 0, total);
        return trimmed;
    }

    /// <summary>
    /// 读续传状态。任何不一致（总长变了、资源标识变了、分片表不连续）都当没有续传并清掉旧状态。
    /// </summary>
    private async Task<ResumeState> LoadResumeAsync(long totalBytes, string validatorValue, CancellationToken cancel)    {
        IResumeStore store = Options.ResumeStore;
        if (store == null || string.IsNullOrEmpty(_resumeKey) || totalBytes <= 0)
        {
            return null;
        }

        ResumeState state;
        try
        {
            state = await store.LoadAsync(_resumeKey, cancel).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }

        if (state == null)
        {
            return null;
        }

        // 🚨 2026-11-01（方案 C）：不再要求「严格连续」。
        //    只要分片表**完整覆盖**整个文件（首片从 0 开始、末片覆盖到末尾），
        //    中间的洞就补成「待下分片」继续用 —— 这样用户「想怎么续传就怎么续传」，
        //    不会再因为一处 512KB 的空洞丢掉整份进度。
        //    洞里的字节由补出来的分片负责下载，所以不会产出「长度对、内容坏」的文件。
        if (!state.IsUsable())
        {
            if (state.CoversAll())
            {
                int filled = state.FillGapsWithPendingChunks();
                if (filled > 0)
                {
                    _logger?.LogDebug(string.Format(
                        "续传表有 {0} 处空洞，已补成待下分片继续续传（不会从零重下）", filled));
                }
            }
            else
            {
                // 首尾都没盖住 → 状态真的坏了，整份作废
                return null;
            }
        }

        if (!state.IsUsable() && !state.CoversAll())
        {
            return null;
        }

        if (state.TotalBytes != totalBytes)
        {
            _logger?.LogWarning(string.Format(
                "续传状态的长度（{0}）与本次探测（{1}）不一致 → 这不是同一个文件，丢弃旧续传状态",
                state.TotalBytes, totalBytes));
            await ClearResumeAsync().ConfigureAwait(false);
            return null;
        }

        // 🚨🚨 2026-11-04 修复「同名不同文件串进度」（用户实测 UC 续传 403）：
        //   原来的判据要求 **两边都非空** 才比对：
        //     if (!string.IsNullOrEmpty(validatorValue) && !string.IsNullOrEmpty(state.Validator) && ...)
        //   于是只要本次探测**没拿到** validator（CDN 不回 ETag / 走 OpenSSL 桥时响应头缺失 /
        //   探测超时返回空串），校验就被整个跳过 —— 旧状态被**无条件采信**。
        //   真实事故：用户先下了夸克的「示例视频」（15,340,287 字节），
        //   之后从 UC 网盘下**同名**的另一个文件（186,678,707 字节），
        //   UniquePath 把它落成「示例视频 (1)」，而 .geziresume 是按路径定位的 ——
        //   引擎读到了旧状态，长度虽然对不上会被上面那条挡住，
        //   但只要长度恰好相同（同名不同内容），就会拿旧进度续新文件 → 拼出坏文件。
        //   ⇒ 现在的规则（更严格，宁可重下也不出错）：
        //     · 本次探测**有** validator → 必须与记录**完全一致**，否则作废；
        //     · 本次探测**没有** validator，但记录**有** → 无法证明是同一个文件 → 作废；
        //     · 两边都没有 → 只能靠 TotalBytes 判（上面已判过），放行。
        // 🚨🚨 2026-11-04 起这两关的职责：资源标识（ETag / Last-Modified）只用来
        //   **证明相同**，不能单独用来**证明不同**。
        //
        //   真实事故（2026-11-04）：判据要求两边都非空才比对，于是本次探测不到标识时
        //   校验被整个跳过，旧状态被无条件采信 —— 夸克的「示例视频」与 UC 的同名文件
        //   长度恰好相同就会串进度。
        //
        //   🚨 2026-11-22 又一层（用户反馈「换链的时候进度倒退」）：
        //   FusionDownloader 每换一次直链都会重新 new DownloadService，新实例重新探测标识；
        //   而换链拿到的往往是另一个 CDN 节点的新签名地址，ETag 跟着变是常态。
        //   原来「标识变了 → 清空续传」把这种正常情况当成「换了另一个文件」，
        //   于是每换一次链就把已下进度删光从头来。
        //
        //   ⇒ 现在统一走 ResumeGuard.ValidatorUsable：
        //     · 标识一致 → 放行；
        //     · 标识不同 / 本次没探测到 → 由**本地源文件指纹**（总长|网盘|fid）裁决，
        //       指纹一致就保留进度，指纹也说不一致才丢弃。
        if (!ResumeGuard.ValidatorUsable(state.Validator, validatorValue,
                state.SourceKey, _sourceKeyValue))
        {
            _logger?.LogWarning(string.Format(
                "资源标识与本地指纹都对不上（标识 {0} → {1}，指纹 {2} → {3}）→ 这不是同一个文件，丢弃旧续传状态重下",
                state.Validator, validatorValue, state.SourceKey, _sourceKeyValue));
            await ClearResumeAsync().ConfigureAwait(false);
            return null;
        }
        if (!string.IsNullOrEmpty(state.Validator) && !string.IsNullOrEmpty(validatorValue)
            && !string.Equals(state.Validator, validatorValue, StringComparison.Ordinal))
        {
            // 走得到这里说明标识变了、但指纹证明是同一文件 —— 那就不许丢进度，只记一笔。
            _logger?.LogWarning(string.Format(
                "资源标识已变化（{0} → {1}，可能是换链换了 CDN 节点），但本地源文件指纹一致，保留续传进度",
                state.Validator, validatorValue));
        }

        // 🚨🚨 2026-11-04 第二道保险：**源文件指纹**（本地算的，必然存在）。
        //   上面那两道靠的是服务端 ETag，而 ETag 可能探测不到（CDN 不回 / 超时 / OpenSSL 桥）。
        //   指纹是 UI 层用「总长 + 网盘序号 + 源文件 Fid」拼的，与网络无关，永远有值。
        //   真实事故：夸克的「示例视频」(15,340,287) 与 UC 的同名文件 (186,678,707)
        //   下到同一目录，UniquePath 把后者落成「示例视频 (1)」，
        //   而 .geziresume 按路径定位 → 长度若恰好相同就会串进度。
        //   空串表示旧版本写的状态（没这个字段）或调用方没提供 → 跳过，向后兼容。
        // 🚨 2026-11-22：用 SourceKeyRule.Same 而不是整串比较 ——
        //   总长那一段可能是 "?"（建记录时还不确定大小），整串比会把它当成换了文件。
        bool sourceKeyKnown = !string.IsNullOrEmpty(_sourceKeyValue)
            && !string.IsNullOrEmpty(state.SourceKey);
        if (sourceKeyKnown && !SourceKeyRule.Same(state.SourceKey, _sourceKeyValue))
        {
            _logger?.LogWarning(string.Format(
                "源文件指纹不一致（旧 {0} / 新 {1}）→ 这不是同一个源文件，丢弃旧续传状态重下",
                state.SourceKey, _sourceKeyValue));
            await ClearResumeAsync().ConfigureAwait(false);
            return null;
        }

        // 🚨🚨 2026-12-03（T10）：位图可信 ≠ 数据还在。
        //   用户删掉目标文件、清理磁盘、或换了个同名空文件顶上去，`.geziresume` 却留在盘上。
        //   这时分片表全是「已完成」→ 下载瞬间"成功"，长度核对失败，
        //   用户看到的是「下载完了但文件坏的」，而且再点一次还是同样的结局。
        //   位图必须和数据文件对齐才有资格被采信；对不上就整份作废、从零重下。
        if (!ResumeGuard.DataFileMatchesResume(state, Package.FileName, out long needed, out long actual))
        {
            _logger?.LogWarning(string.Format(
                "续传位图还在，但本地数据文件不存在或不完整（位图需要 {0} 字节，磁盘上 {1} 字节）→ 作废位图，整份重下",
                needed, actual < 0 ? -1 : actual));
            await ClearResumeAsync().ConfigureAwait(false);
            return null;
        }

        return state;
    }

    /// <summary>
    /// 用续传状态覆盖分片表。
    ///
    /// 🚨 每片的 <c>Position</c> 要**减去一段安全余量**再向下对齐：进程被强杀的那一瞬间，
    /// 最后一个在飞的写可能「撕裂」（长度涨上去了但尾部是垃圾）。按记录值直接信任，
    /// 合并后就是「长度对、内容坏」，而完成校验只比长度是看不出来的。
    /// 丢掉最多 64KB/片，代价极小，换来的是不会产出坏文件。
    /// </summary>
    /// <summary>
    /// 算「已可信的连续前缀」：从偏移 0 开始，沿续传表往后走，直到第一个还没下完的分片为止。
    ///
    /// 为什么不用文件长度：ApplyResume 会把非完整分片的 Position 退回 64 KB 再对齐 4 KB，
    /// 也就是说「文件里已有的字节」不等于「可以信任的字节」—— 那段要重下覆盖。
    /// 落盘层只有知道真正的可信前缀，才不会把重下的数据当重复数据丢掉。
    /// </summary>
    private static long SafeResumeOffset(ResumeState state)
    {
        if (state == null || state.Chunks == null || state.Chunks.Length == 0)
        {
            return -1;
        }

        long expect = 0;
        foreach (ResumeChunk c in state.Chunks)
        {
            if (c == null)
            {
                return -1;
            }

            if (c.Start != expect)
            {
                // 🚨 2026-11-01（方案 C）：表中间有洞时，**不能**返回 -1。
                //    -1 的含义是「不敢相信任何前缀，让落盘层按文件长度处理」——
                //    而文件长度里可能包含洞里那段没下过的字节（预分配/空洞），
                //    那正是「长度对、内容坏」的来源。
                //    正解：返回**洞之前那段连续可信前缀**的长度（expect）。
                //    落盘层从 expect 往后重新刷，洞里的字节由补出来的分片重新下载。
                return expect;
            }

            if (c.Position < c.Length)
            {
                return c.Start;
            }

            expect = c.End + 1;
        }

        // 全部分片都已完成：整个文件都可信（收尾的长度校验会兜底）
        return expect;
    }

    /// <summary>等分片落盘把临时片合并完，并持续上报合并进度。</summary>
    /// <remarks>
    /// 合并速度取决于磁盘（SSD 上 3.5 GB 大约个位数秒，机械盘要几十秒到几分钟），
    /// 这段没有网络流量，不上报阶段的话界面看起来就是「100% 卡住」。
    /// 上限 30 分钟：真卡住也不能把任务永久挂在这里，超时后照常去校验，让校验给出结论。
    /// </remarks>
    private async Task WaitFragmentMergeAsync(Storage.FragmentMergeStorage storage)
    {
        long total = Package != null ? Package.TotalFileSize : 0;
        if (total <= 0) return;

        var clock = System.Diagnostics.Stopwatch.StartNew();
        int lastPercent = -1;
        long lastLogMs = -1;
        long lastMerged = -1;
        long lastChangeMs = 0;

        while (true)
        {
            long merged = storage.Length;
            if (merged >= total) break;

            if (_globalCancellationTokenSource != null
                && _globalCancellationTokenSource.IsCancellationRequested)
                break;

            if (clock.Elapsed.TotalMinutes > 30)
            {
                _logger?.LogWarning("合并超时 30 分钟：已合并 "
                    + (merged / 1048576.0).ToString("0.0") + " / "
                    + (total / 1048576.0).ToString("0.0") + " MB，去做长度校验。");
                break;
            }

            int percent = (int)(merged * 100 / total);
            if (percent != lastPercent)
            {
                lastPercent = percent;
                RaisePhaseProgress("正在合并分片：" + percent + "%（"
                    + FmtSize(merged) + " / " + FmtSize(total) + "）");
            }

            if (merged != lastMerged)
            {
                lastMerged = merged;
                lastChangeMs = clock.ElapsedMilliseconds;
            }
            else if (clock.ElapsedMilliseconds - lastChangeMs >= 60000)
            {
                // 一分钟没有任何推进：把「谁没到」打出来，别让用户对着 100% 干等。
                _logger?.LogWarning("合并已 60 秒无进展：已合并 "
                    + FmtSize(merged) + " / " + FmtSize(total)
                    + "，未合并 " + FmtSize(storage.UnmergedBytes)
                    + "（通常是某个分片还没下完；真卡死会在 30 分钟上限处放行去校验）。");
                lastChangeMs = clock.ElapsedMilliseconds;
            }

            if (clock.ElapsedMilliseconds - lastLogMs >= 10000)
            {
                lastLogMs = clock.ElapsedMilliseconds;
                _logger?.LogInfo("合并进度 " + percent + "%（" + FmtSize(merged) + " / " + FmtSize(total) + "）");
            }

            await Task.Delay(300).ConfigureAwait(false);
        }

        if (_logger != null)
            _logger.LogInfo("合并完成，耗时 " + clock.ElapsedMilliseconds + " ms。");
        Package.Phase = "正在合并分片：100%";
    }

    /// <summary>把字节数格式化成给用户看的样子（合并进度用）。</summary>
    private static string FmtSize(long bytes)
    {
        if (bytes <= 0) return "0 B";
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double v = bytes;
        int u = 0;
        while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
        return v.ToString(u == 0 ? "0" : "0.0") + " " + units[u];
    }

    /// <summary>
    /// 把续传恢复出来的分片位置夹到**落盘层敢保证的边界**以内。
    /// </summary>
    /// <remarks>
    /// 2026-11-22：分片落盘（<see cref="Storage.FragmentMergeStorage"/>）在崩溃/重试后会作废
    /// 「写了一半的临时片」，只保留完整片；而 <c>.geziresume</c> 记的位置可能更靠后。
    /// 不回退的话，worker 会从磁盘上并不存在的偏移继续写 —— 那一片永远凑不齐，
    /// 合并永远不启动，表现就是「进度 100%、文件不长、最后长度核对失败」。
    /// </remarks>
    private void ClampResumeToStoragePrefix(DownloadPackage package)
    {
        var frag = package != null ? package.Storage as Storage.FragmentMergeStorage : null;
        if (frag == null) return;

        long trusted = frag.TrustedPrefix;
        Chunk[] chunks = package.Chunks;
        if (chunks == null) return;

        long pulled = 0;
        foreach (Chunk c in chunks)
        {
            if (c == null) continue;
            long allowed = trusted - c.Start;
            if (allowed < 0) allowed = 0;
            if (c.Position > allowed)
            {
                pulled += c.Position - allowed;
                c.Position = allowed;
            }
        }

        if (pulled > 0)
            _logger?.LogInfo("续传位置回退：" + (pulled / 1048576.0).ToString("0.0")
                + " MB 落在「未合并且不可信」的区域，这部分重新下载（可信边界 "
                + (trusted / 1048576.0).ToString("0.0") + " MB）。");
    }

    private void ApplyResume(DownloadPackage package, ResumeState state)
    {
        const long Align = 4L * 1024;

        // 🚨 2026-12-03（P3-11）：安全余量不能只退 64 KB。
        //   `.geziresume` 记的是「已交给写队列」的字节，崩溃时全局写队列里最多还有一整批
        //   （默认 16 MB，机械盘 64 MB）没落盘；只退 64 KB 就会跳过这段没写进磁盘的区域，
        //   文件留空洞，而快速校验只看分片覆盖 + 长度，看不出来。
        //   这批数据是在飞分片共同分摊的，所以按「有进度的分片数」摊（见 ResumeGuard 的说明）。
        long batchBytes = Options.BatchMaxBytes > 0 ? Options.BatchMaxBytes : 0;
        int partialChunks = 0;
        foreach (ResumeChunk rc0 in state.Chunks)
        {
            if (rc0 == null) continue;
            long len0 = rc0.End - rc0.Start + 1;
            if (rc0.Position > 0 && rc0.Position < len0) partialChunks++;
        }
        long SafetyMargin = ResumeGuard.ResumeSafetyMargin(batchBytes, partialChunks);

        var chunks = new Chunk[state.Chunks.Length];
        bool firstIncomplete = true;
        for (int i = 0; i < state.Chunks.Length; i++)
        {
            ResumeChunk rc = state.Chunks[i];
            long length = rc.End - rc.Start + 1;

            long position = rc.Position;
            if (position < 0)
            {
                position = 0;
            }

            if (position >= length)
            {
                position = length;
            }
            else if (firstIncomplete)
            {
                // ⚠️ 第一个未完成片必须整片重下（Position 归 0），不能只退 64 KB。
                // 落盘层拿到的「可信前缀」是这一片的 Start（见 SafeResumeOffset），
                // 它会等一个恰好落在 Start 上的数据块才开始刷盘。若这里留了非零 Position，
                // Start..Start+Position 这段永远没人写，_flushed 就再也推不动 ——
                // 现象是「worker 全部下完、报下载完成，但文件长度一动不动」。
                position = 0;
                firstIncomplete = false;
            }
            else if (position > 0)
            {
                position -= SafetyMargin;
                if (position < 0)
                {
                    position = 0;
                }

                position -= position % Align;
            }

            Chunk chunk = StaticChunkPlanner.NewChunk(i.ToString("D4"), rc.Start, rc.End, Options);
            chunk.Position = position;
            chunks[i] = chunk;
        }

        package.Chunks = chunks;
        package.Validate();
    }

    private void StartResumeSaver()
    {
        if (string.IsNullOrEmpty(_resumeKey))
        {
            return;
        }

        var cts = new CancellationTokenSource();
        _resumeSaveCts = cts;
        CancellationToken token = cts.Token;

        int saveFailures = 0;
        _resumeSaveTask = Task.Run(
            async () =>
            {
                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        await Task.Delay(Options.ResumeSaveIntervalMs, token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                    catch
                    {
                        return;
                    }

                    if (token.IsCancellationRequested)
                    {
                        return;
                    }

                    // 🚨 2026-12-03（T06）：快照保存本身抛异常时不能让整个后台循环退出。
                    //    原来这里裸调，一次 IOException 就让续传点从此不再更新，
                    //    用户看到「续传了但进度退回很多」，日志里却什么都没有。
                    try
                    {
                        await SaveResumeSnapshotAsync(token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                    catch (Exception ex)
                    {
                        saveFailures++;
                        _logger?.LogWarning("续传快照保存失败（第 " + saveFailures + " 次）：" + ex.Message);
                        if (saveFailures >= 3)
                        {
                            _logger?.LogWarning("续传快照连续失败 3 次，停止保存（下载继续，续传点可能滞后）。");
                            return;
                        }
                    }

                    // 借这趟心跳看一眼「是不是一个字节都不进了」。
                    // 放在快照之后：此时 Package 一定已建好存储，读字节数才有意义。
                    CheckStall();
                }
            });
    }

    /// <summary>
    /// 停滞看门狗（2026-11-22）：已收字节数连续 <see cref="StallAbortSeconds"/> 秒不增长，
    /// 就判定本次下载推不动了，主动取消并留下明确原因。
    /// </summary>
    /// <remarks>
    /// 三个豁免，缺一个就会误杀：
    /// <list type="bullet">
    /// <item><description>暂停：暂停本来就不产字节，照判会变成「暂停十分钟被自动取消」。</description></item>
    /// <item><description>阶段非空（合并/写盘/校验）：那几步没有网络字节，而 27G 在机械盘上
    /// 写盘加校验接近十分钟，判进来等于把**已经下完**的文件掐掉。</description></item>
    /// <item><description>总长未知：还没有可比较的基准。</description></item>
    /// </list>
    /// 用 <see cref="DownloadPackage.ReceivedBytesSize"/> 而不是文件长度：
    /// 共写模式会预分配满尺寸文件，长度从第一秒就等于总长，拿它判永远是「满」。
    /// </remarks>
    private void CheckStall()
    {
        try
        {
            if (IsPaused)
            {
                _stallLastBytes = -1;
                return;
            }

            DownloadPackage package = Package;
            if (package == null || package.Chunks == null || package.Chunks.Length == 0)
            {
                return;
            }
            if (!string.IsNullOrEmpty(package.Phase))
            {
                // 合并/写盘/校验：任务在正常干活，只是没有网络字节。
                _stallLastBytes = -1;
                return;
            }
            if (package.TotalFileSize <= 0)
            {
                return;
            }

            long done = package.ReceivedBytesSize;

            // 🚨 2026-11-22：顺序写时「已收」和「已落盘」会差很多 —— 窗口满时 worker 阻塞在
            //   WriteAsync 里，而 `Chunk.Position += readSize` 是在写完**之后**才执行的，
            //   于是网络侧字节数冻住，磁盘其实还在往前写。只看 ReceivedBytesSize 会把
            //   正常背压误判成「这条链取不动了」，六分钟后白白换一次链。
            //   共写模式文件是预分配的，Length 恒等于总长，那种情况不采信。
            try
            {
                long flushed = package.Storage != null ? package.Storage.Length : 0;
                if (flushed > done && flushed < package.TotalFileSize)
                {
                    done = flushed;
                }
            }
            catch
            {
                // 存储读长度失败不影响判据：退回只用网络侧字节数
            }

            if (_stallLastBytes < 0 || done > _stallLastBytes)
            {
                _stallLastBytes = done;
                _stallLastAdvanceUtc = DateTime.UtcNow;
                return;
            }

            if ((DateTime.UtcNow - _stallLastAdvanceUtc).TotalSeconds < StallAbortSeconds)
            {
                return;
            }

            _stallAbortRequested = true;
            _logger?.LogError("停滞中止：" + StallAbortSeconds + " 秒没有任何字节落盘（已完成 "
                + done + "/" + package.TotalFileSize + " 字节）。剩下的分片多半已经取不回来 —— "
                + "直链过期，或 CDN 持续拒绝这几个区间。进度全部保留，接下来会重新取一张链再试。");

            // 用取消把在途连接收干净：worker 看到取消就放手，
            // 不会留下一堆占着连接却不再产数据的 socket。
            try { _globalCancellationTokenSource.Cancel(); } catch { }
        }
        catch
        {
            // 看门狗自己出事绝不能影响下载主流程
        }
    }

    /// <summary>
    /// 收尾阶段的「延迟显示」计时器（2026-10-25）。
    ///
    /// <para>
    /// 用户的诉求是「大厂根本没有『正在写入磁盘』这一步，或者快到看不见」。
    /// 正常情况刷盘只要几十毫秒，那么短的时间不该在界面上闪一下文字。
    /// 所以这里不立刻上报，而是等 PhaseShowDelayMs 毫秒后
    /// 如果这一步还没结束，才真正显示出来 —— 快就完全看不见，真卡住才看得见。
    /// </para>
    /// </summary>
    private CancellationTokenSource _phaseDelayCts;

    private const int PhaseShowDelayMs = 400;

    private void SchedulePhase(string phase)
    {
        CancelScheduledPhase();
        var cts = new CancellationTokenSource();
        _phaseDelayCts = cts;
        Task.Run(async () =>
        {
            try
            {
                await Task.Delay(PhaseShowDelayMs, cts.Token).ConfigureAwait(false);

                // 🚨 竞态防护（2026-10-25 修的真 bug）。
                // CancelScheduledPhase() 会把 _phaseDelayCts 置空，但线程池调度有延迟：
                // 可能出现「主流程已经走到 Package.Phase = null、甚至已经开始下一步了，
                // 这个延迟任务才刚醒过来」的情况。此时若无条件 RaisePhaseProgress，
                // 就会把已经清掉的 Phase 重新写回去，而后面再没有任何代码清它 ——
                // 界面就永久停在「正在校验文件完整性…」，用户看到的是「永远不显示已完成」。
                // 用引用相等判定：只有自己仍是当前计时器时才允许上报。
                if (!ReferenceEquals(_phaseDelayCts, cts))
                {
                    return;
                }
                RaisePhaseProgress(phase);
            }
            catch (OperationCanceledException)
            {
                // 阶段在 400ms 内结束 —— 正常情况，什么都不显示
            }
            catch
            {
                // 上报失败不能影响下载主流程
            }
        });
    }

    private void CancelScheduledPhase()
    {
        var cts = _phaseDelayCts;
        _phaseDelayCts = null;
        if (cts != null)
        {
            try { cts.Cancel(); } catch { /* 阶段延迟 CTS 是内部定时器：已取消 / 已释放时 Cancel 会抛，不影响阶段上报与下载主流程。 */ }
            try { cts.Dispose(); } catch { /* 同上：Dispose 只是回收定时器资源，失败没有第二种处理方式。 */ }
        }
    }

    private async Task StopResumeSaverAsync()
    {
        CancellationTokenSource cts = _resumeSaveCts;
        _resumeSaveCts = null;
        Task task = _resumeSaveTask;
        _resumeSaveTask = null;

        if (cts != null)
        {
            try
            {
                cts.Cancel();
            }
            catch
            {
                // 已释放
            }
        }

        if (task != null)
        {
            try
            {
                await task.ConfigureAwait(false);
            }
            catch
            {
                // 保存器退出时的异常不影响下载结果
            }
        }

        if (cts != null)
        {
            try
            {
                cts.Dispose();
            }
            catch
            {
                // 忽略
            }
        }
    }

    /// <summary>
    /// 把当前分片进度落盘。分片表必须连续覆盖整个文件才保存 —— 动态抢占会把原片切小、
    /// 新片插进中间，所以要先按 Start 排序再校验；不连续就宁可不存，也不能存一份坏表。
    /// </summary>
    private async Task SaveResumeSnapshotAsync(CancellationToken cancel, bool finalSave = false)
    {
        // 🚨 2026-11-07：用户「删除并移除」后，周期保存器 / 收尾补写都不许再落盘，
        //    否则与删除线程抢同一个 .geziresume，文件被反复写回来。
        try
        {
            var probe = Options.IsDeleteRemoveRequested;
            if (probe != null && probe()) return;
        }
        catch { /* 回调异常不影响正常下载路径 */ }

        if (string.IsNullOrEmpty(_resumeKey))
        {
            return;
        }

        // 🚨 2026-12-04（T10 第二关）：暂停期间不做周期保存。
        //    暂停会刹住写盘闸门，FlushAsync 直接返回；而 worker 在「读到一半」的那个包
        //    仍可能入队并推进 Position，此刻记下来的位置就比磁盘上真实写出的字节多 ——
        //    「记录说下了、文件没写」。暂停期间没有新数据，上一份快照仍然有效，跳过即可。
        //    收尾保存（完成/取消/失败）不受影响：CancelAsync 已经先 Resume()，闸门是开的。
        if (!ResumeSnapshotPolicy.ShouldSave(IsPaused, finalSave))
        {
            _logger?.LogDebug("续传快照：暂停期间跳过周期保存（写盘闸门关闭，记录的位置会比磁盘多）");
            return;
        }

        Chunk[] chunks = Package?.Chunks;
        if (chunks == null || chunks.Length == 0 || Package.TotalFileSize <= 0)
        {
            return;
        }

        // 必须把抢占切出来的新片一起算进去：原片的 End 已被改小，后半段只存在于 _splitChunks，
        // 漏了它就会在分片表里留下空洞，IsUsable() 判不连续后整份续传被丢弃。
        // 🚨 2026-11-01（方案 E）：保存期间暂停切分。
        //    锁已经保证原子性，但保存要遍历全表 + FlushAsync + 裁剪，可能几十毫秒；
        //    这段时间让切分线程直接跳过，比让它们阻塞在锁上更快、更安全。
        //    ⚠️ 必须在 try/finally 里复位，否则保存中途抛异常会让切分永久停摆。
        _chunkSplitPaused = true;
        try
        {

        // 🚨 2026-11-01（方案 A）：读分片表必须与「切分」互斥。
        //    否则可能读到「原片已改短、新片还没登记」的中间态 —— 那正好是一个空洞，
        //    会让整份续传被 IsUsable() 判废（实测每次都恰好缺 512KiB）。
        Chunk[] sorted;
        long[] capturedPositions;
        long progressSignature;
        lock (_chunkTableLock)
        {
            var all = new List<Chunk>(chunks.Length + _splitChunks.Count);
            all.AddRange(chunks.Where(c => c != null));
            foreach (var extra in _splitChunks.Values)
            {
                if (extra != null)
                {
                    all.Add(extra);
                }
            }

            sorted = all.OrderBy(c => c.Start).ToArray();

            // 🚨 2026-12-04（T10 第二关）：位置必须在**刷盘之前**拍。
            //    共写模式的 WriteAsync 只是把包塞进写队列就返回，Chunk.Position 记的是
            //    「已入队」而不是「已落盘」。若先刷盘再读 Position，刷盘期间 worker 推进的
            //    那部分会被记进快照，下次启动就跳过一段没写过的区间，产出「长度对、内容坏」。
            //    先拍后刷，则拍摄时刻已入队的字节一定能被随后的 FlushAsync 排空落盘。
            capturedPositions = new long[sorted.Length];
            for (int i = 0; i < sorted.Length; i++)
            {
                capturedPositions[i] = Interlocked.Read(ref sorted[i].PositionRaw);
            }

            progressSignature = ProgressSignatureOf(all);
        }
        if (sorted.Length == 0)
        {
            return;
        }

        var state = new ResumeState
        {
            TotalBytes = Package.TotalFileSize,
            Validator = _validatorValue,
            // 2026-11-04：源文件指纹（本地算的，不依赖服务端响应头）。
            // 见 ResumeState.SourceKey 的注释：用于识别「同一路径换了另一个源文件」。
            SourceKey = _sourceKeyValue,
            SavedAtUtc = DateTime.UtcNow,
            Chunks = new ResumeChunk[sorted.Length],
        };

        // 顺序落盘时 Chunk.Position 只是「已接收字节数」，而文件里真正落地的只有开头连续的一段
        // （窗口里还在排队的块尚未写出）。若直接按 Position 记录续传点，下次就会从「文件其实还是空」
        // 的位置往后接，产出一个长度对、内容坏的中间文件。所以要用落盘层报告的连续刷盘偏移裁剪。
        //
        // 先把窗口里「能连续写出的部分」尽量刷掉：FlushAsync 只刷起点正好接上的块，遇到空洞立即返回，
        // 不会死等。不刷的话取消时续传点会被裁到接近 0，等于白下。
        // 🚨 注意顺序：上面已经拍完 capturedPositions，这里才刷盘。
        IChunkStorage storage = Package?.Storage;
        bool flushOk = true;
        if (storage != null)
        {
            try
            {
                // 收尾保存用 force：先放行暂停闸门再排空，尽量让最后一份快照贴近真实。
                // 🚨 返回值必须当真（2026-12-04 修的真缺口）：非 force 刷盘等待超时只会告警、
                //    队列可能还没排空，此时拍摄的 Position 里混着「已入队未落盘」的字节 ——
                //    把它们记进快照，下次续传就会跳过从没写过的区间，产出长度对、内容坏的文件。
                //    暂停时刷盘直接跳过，同样返回 false。
                bool drained = await storage.FlushAsync(finalSave).ConfigureAwait(false);
                if (!drained)
                {
                    _logger?.LogWarning("续传快照：本轮刷盘未确认排空（写队列/窗口还有未落盘的字节），"
                        + "跳过保存，保留上一份快照");
                    return;
                }
            }
            catch
            {
                // 顺序写还有 storage.Length 这个「已确认落盘」的连续前缀可裁剪；
                // 共写没有 —— 见下面的处理。
                flushOk = false;
            }
        }

        // 🚨 2026-12-04（优化）：分片进度一个字节都没动 → 这一轮没有任何东西要记。
        //    典型场景：收尾阶段只剩几片在飞（其余 worker 全空转）、CDN 卡住、用户暂停
        //    （暂停已被上面的策略挡掉）。原来每 3 秒都要遍历全表 + 排序 + 写盘 + fsync，
        //    4096 片时是一次几毫秒到几十毫秒的写盘 —— 全发生在下载线程上。
        //    ⚠️ 收尾保存（finalSave）永远真存，不受这里影响。
        if (!finalSave && progressSignature != 0 && progressSignature == _lastResumeSignature)
        {
            _logger?.LogDebug("续传快照：分片进度没有变化，跳过本轮保存");
            return;
        }

        long rangeLow = Options.RangeLow;
        long flushed = -1;
        if (storage != null && string.Equals(storage.Name, "sequential", StringComparison.Ordinal))
        {
            flushed = storage.Length;
        }

        // 🚨 共写模式刷盘失败：此时 capturedPositions 是否真的落盘无法证明
        //    （写线程可能已经报错退出、队列里还有没写出的包）。宁可这一轮不保存、
        //    留上一份快照，也不能记下「没写过的字节」——那会直接产出坏文件。
        if (!flushOk && flushed < 0)
        {
            _logger?.LogWarning("续传快照：刷盘失败，本轮不保存（避免记录尚未落盘的字节）");
            return;
        }

        // 2026-12-04：顺便累计「这一份快照一共记了多少字节」，写进续传文件的 diag 行。
        // 用户报「续传没接上」时，一眼能看出上次到底存到哪 —— 而不是只能数分片表连不连续。
        long doneBytes = 0;
        for (int i = 0; i < sorted.Length; i++)
        {
            Chunk c = sorted[i];
            long length = c.End - c.Start + 1;
            // 用**刷盘之前**拍下的位置：它只包含已入队的字节，随后的 FlushAsync 保证它们落盘。
            long position = ResumeSnapshotPolicy.ClampToFlushed(
                capturedPositions[i], c.Start, rangeLow, flushed);

            if (position > length)
            {
                position = length;
            }

            state.Chunks[i] = new ResumeChunk { Start = c.Start, End = c.End, Position = position };
            doneBytes += position;
        }

        // 🚨 2026-11-01（方案 B）：先尝试**吃掉小空洞**再判可用性。
        //    原来是一处空洞就让整份作废（实测那空洞恰好只有 512KiB，
        //    却让 178MB 的续传从零重下）。补洞的代价只是重下那几百 KB。
        //    只有 gap 超过 16MB（说明状态真坏了）才仍然整份作废 —— 那是正确的。
        if (!state.IsUsable())
        {
            int filled = state.NormalizeGaps();
            if (filled > 0)
            {
                _logger?.LogDebug(
                    string.Format("续传状态有 {0} 处小空洞，已并入相邻分片（续传时重下这几段，不影响其余进度）",
                        filled));
            }
        }

        if (!state.IsUsable())
        {
            // 🚨 2026-11-01（方案 C）：补洞后仍不连续时，只要**完整覆盖**就照样存 ——
            //    加载侧会把它补成待下分片继续用（见 LoadResumeAsync）。
            //    真正要丢弃的只有「首尾都没盖住」这种彻底坏掉的状态。
            if (state.CoversAll())
            {
                _logger?.LogDebug("续传表带空洞但完整覆盖，已保存（加载时会补成待下分片）");
            }
            else
            {
                // 首尾没盖住 → 存下去也没用，只会让下次白读一次。
                // 这条日志很关键：没有它，「取消后没有续传文件」看起来就像保存根本没被调用。
                long expect = 0;
                string firstGap = "";
                foreach (var rc in state.Chunks)
                {
                    if (rc.Start != expect)
                    {
                        firstGap = string.Format("首处不连续：期望 Start={0}，实际 {1}（End={2}）", expect, rc.Start, rc.End);
                        break;
                    }

                    expect = rc.End + 1;
                }

                if (firstGap.Length == 0)
                {
                    firstGap = string.Format("末片 End 与总长不符：覆盖到 {0}，总长 {1}", expect, state.TotalBytes);
                }

                _logger?.LogWarning("续传状态不可用，已丢弃：" + firstGap);
                return;
            }
        }

        // 现场摘要：只写进文件、只给人看（不参与可用性判定），
        // 用来回答「上次的快照到底停在哪、是不是只存了一半」。
        state.Diagnostics = string.Format(
            System.Globalization.CultureInfo.InvariantCulture,
            "chunks={0};done={1}MB;total={2}MB;flushed={3};flushOk={4};mode={5}",
            state.Chunks.Length,
            doneBytes >> 20,
            state.TotalBytes >> 20,
            flushed,
            flushOk ? "1" : "0",
            storage != null ? storage.Name : "none");

        try
        {
            await Options.ResumeStore.SaveAsync(_resumeKey, state, cancel).ConfigureAwait(false);
            _lastResumeSignature = progressSignature;
        }
        catch (OperationCanceledException)
        {
            // 收尾阶段传 CancellationToken.None，正常不会走到这里
        }
        catch (Exception ex)
        {
            // 状态存不下不影响下载本身，但必须留痕 —— 否则「续传丢失」无法归因。
            _logger?.LogWarning("续传快照保存失败（本次进度没能落盘）：" + ex.GetType().Name + " " + ex.Message);
        }
        }
        finally
        {
            // 无论成功/失败/异常，都必须恢复切分，否则引擎会永久不再切分。
            _chunkSplitPaused = false;
        }
    }

    private async Task ClearResumeAsync()
    {
        // 续传被清空后必须让下一次保存真的落盘：签名归零 = 「还没存过」。
        _lastResumeSignature = 0;

        if (string.IsNullOrEmpty(_resumeKey))
        {
            return;
        }

        try
        {
            await Options.ResumeStore.ClearAsync(_resumeKey, CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            // 清不掉只是留个残留文件，不影响结果
        }
    }

    private async Task<VerifyOutcome> VerifyContentAsync()
    {
        IContentValidator validator = Options.Validator;
        if (validator == null || Package.InMemoryStream || string.IsNullOrEmpty(Package.FileName))
        {
            return VerifyOutcome.Skip("未校验（内存流或没有目标路径）");
        }

        // 🚨🚨 2026-11-06：「假完成」的诊断。
        //
        // 实测日志（45.45MB 文件）：进度显示 100%、哈希复核「本地只读到 0/262144 字节」，
        // 却因为「按服务器声明的长度下完 + 抽样拿不到远端样本」被判「文件可用」。
        // 根因是 ReceivedBytesSize / VerifyChunkCoverage 都只看 Chunk.Position
        // 这个**内存计数**，顺序写窗口被队头阻塞时它可以是满的、磁盘文件仍是 0 字节。
        //
        // ⚠️ 这里**只记日志、不改判定**：真正的拦截在 FusionDownloader 完成后的
        //    LinkLengthMismatchException 长度硬校验（它会触发重新取链自愈）。
        //    若在这里直接返回 Fail，会变成 InvalidDataException → 不触发自愈 →
        //    用户看到「下载失败」而不是自动重来，体验更差。
        // 进度显示已由 DownloadPackage.EffectiveReceivedBytes 改用真实刷盘长度，
        // 不会再出现「界面 20MB / 磁盘 0KB」。
        try
        {
            if (Package.TotalFileSize > 0 && System.IO.File.Exists(Package.FileName))
            {
                long realLen = new System.IO.FileInfo(Package.FileName).Length;
                if (realLen != Package.TotalFileSize)
                {
                    _logger?.LogWarning(string.Format(
                        "文件实际长度与总长不符（期望 {0} 字节，实际 {1} 字节），数据尚未全部落盘，"
                        + "完成后会由外层长度校验拦下并重新取链。",
                        Package.TotalFileSize, realLen));
                }
            }
        }
        catch { /* 只影响这一条「长度不符」告警的采集：取不到就跳过，真正的判定交给后面的哈希与长度校验。 */ }

        var expect = new HashExpectation
        {
            Sha256 = Options.ExpectedSha256,
            Sha1 = Options.ExpectedSha1,
            Md5 = Options.ExpectedMd5,
        };

        // 🚨 快速校验（设置页「严格校验」关闭时）：四家网盘统一只做「分片覆盖 + 长度」。
        // 不跑全量哈希（UC/阿里/迅雷原来读整个文件，机械盘 110~220 秒）、
        // 也不跑网络抽样（夸克原来 4 段复核，5~6 秒）→ 收尾校验压到毫秒级。
        // 「长度不符 → 自动换链」的自愈在 FusionDownloader 外层，这里不受影响。
        if (Options.QuickVerify)
        {
            VerifyOutcome coverage = VerifyChunkCoverage();
            if (!coverage.Ok)
            {
                _logger?.LogWarning("分片覆盖校验未通过：" + coverage.Message);
                return coverage;
            }
            _logger?.LogInfo("快速校验通过（分片覆盖 + 长度完整）：" + coverage.Message);
            return VerifyOutcome.Skip("快速校验：" + coverage.Message);
        }

        // 🚨 2026-10-28 补的兜底（原实现这里直接返回 Skip，等于「没哈希就什么都不查」）。
        //
        // 背景：共写模式会**预分配成满尺寸**（`FusionDownloader` 硬编码
        // ReserveStorageSpaceBeforeStartingDownload = true → ConcurrentStream 里 SetLength(总长)）。
        // 于是目标文件长度**一开始就等于总大小**，「文件长度对不对」这条判据彻底失效。
        // 而四个网盘的直链大多不返回 md5/sha，HashExpectation 全空 →
        // validator 返回 Skip → 下载残缺也照样报「下载完成」。
        //
        // 所以这里用**分片表**当判据：所有分片都写满、且拼起来正好覆盖 [0, 总长)，
        // 才算真的下完。分片表的 Position 是内存里的真实计数，与预分配无关，骗不了。
        if (expect.Sha256 == null && expect.Sha1 == null && expect.Md5 == null)
        {
            VerifyOutcome coverage = VerifyChunkCoverage();
            if (!coverage.Ok)
            {
                _logger?.LogWarning("分片覆盖校验未通过：" + coverage.Message);
                return coverage;
            }
            _logger?.LogInfo("分片覆盖校验通过：" + coverage.Message);
            // 覆盖校验通过后仍然交给 validator 跑一遍：
            // 它没有哈希时只会返回 Skip，但保留了「将来网盘开始返回哈希」的升级路径。
        }
        else if (!Options.TrustExpectedHash)
        {
            // 🚨🚨 2026-11-14：哈希来源不可信时**不跑全量哈希**。
            //
            // 目前只有夸克的 md5 字段与真实内容不符（2026-10-24 全量逐字节比对坐实）：
            //   一次 9.54GB 文件下完后，本地 SHA-256 与服务器逐字节一致，
            //   但两者都不等于接口声称的 md5。
            // （UC 曾被一并划进来，理由只是「同协议族」—— 2026-11-14 复查发现那条证据
            //   其实是夸克的，UC 从未做过同等实测；日志里 UC 反而出现过「MD5 校验通过」。
            //   已按 AGENTS.md 一·6 / 一·8 把 UC 移出名单，见 DownloadSizing.TrustsExpectedHash。）
            // 于是全量哈希的唯一作用就是「算出一个不符的值 → 触发抽样复核 → 判定元数据不可信
            // → 放行」。结论恒为「文件可用」，代价却是把整个文件顺序读一遍：
            //   22GB × 托管 SHA-256（100~200 MB/s）= 110~220 秒，
            //   用户看到的就是「进度 100% 但一直不结束」。
            //
            // 改为两条**不读全文件**的判据：
            //   ① 分片覆盖校验（片片写满 + 首尾相接 + 总长吻合）；
            //   ② 4 段抽样逐字节复核（走网络取远端样本，几秒，最多 12 秒预算）。
            // 这两条合起来比「全量哈希 + 抽样」**判得更严**：全量哈希在元数据不可信时
            // 根本不产生有效信息，而抽样能真正发现「本地内容与服务器不一致」。
            VerifyOutcome coverage = VerifyChunkCoverage();
            if (!coverage.Ok)
            {
                _logger?.LogWarning("分片覆盖校验未通过：" + coverage.Message);
                return coverage;
            }

            _logger?.LogInfo(string.Format(
                "跳过全量哈希（该来源的哈希元数据不可信）：{0}；改为抽样复核。", coverage.Message));

            SchedulePhase("正在复核文件内容…");
            int check;
            try
            {
                check = await CrossCheckAsync(_globalCancellationTokenSource.Token).ConfigureAwait(false);
            }
            finally
            {
                CancelScheduledPhase();
                Package.Phase = null;
            }

            if (check == CrossCheckDamaged)
            {
                // 抽样发现本地内容与服务器不一致 —— 这是**真损坏**，必须判失败。
                return VerifyOutcome.Fail("抽样复核",
                    "文件内容与服务器不一致（抽样逐字节复核发现差异）。请重新下载。");
            }

            if (check == CrossCheckMatched && !string.IsNullOrEmpty(_sourceKeyValue))
            {
                Md5Untrusted.TryAdd(_sourceKeyValue, 1);
            }

            // 🚨 必须返回 Skip 而不是 Warn。
            //
            // 上面的 CrossCheckAsync 已经把「抽样逐字节复核」跑完了，结论已经定了：
            // 有差异 → 上一行已经返回 Fail；没差异 / 没取到 → 到这里。
            // 若这里返回 Warn（HashMismatch = true），外层 StartDownload 的
            // `if (verify.HashMismatch)` 会**再跑一遍 CrossCheckAsync** ——
            // 又花最多 12 秒、又占用带宽，而且 CrossCheckUnverified 时不写 Md5Untrusted 缓存，
            // 所以第二次必然也不会被缓存短路，是纯粹的重跑。
            // Skip 的语义（HashMismatch = false, Skipped = true）正好表达
            // 「本次没有做全量哈希校验，但已经在函数内判定完毕」。
            return VerifyOutcome.Skip(check == CrossCheckMatched
                ? "跳过全量哈希（该网盘接口给的哈希与实际内容不符，属元数据问题）；"
                  + "已按服务器返回完整下载，抽样逐字节复核一致，文件可用"
                : "跳过全量哈希（该网盘接口给的哈希与实际内容不符，属元数据问题）；"
                  + "已按服务器声明的长度下完，抽样复核未能取到远端样本，无法逐字节比对，文件可用");
        }

        try
        {
            return await validator.VerifyAsync(Package.FileName, expect, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return VerifyOutcome.Fail("", "内容校验执行失败：" + ex.Message);
        }
    }

    /// <summary>
    /// 无哈希时的完整性兜底：分片表必须「片片写满 + 首尾相接 + 总长吻合」。
    /// <para>
    /// 为什么必须把 <see cref="_splitChunks"/> 也算上：抢占会把一个慢分片的剩余区间
    /// 从中间切开，原分片的 <c>End</c> 被改小、后半段作为**新的 Chunk 对象**只存在于
    /// <see cref="_splitChunks"/> 里，<c>Package.Chunks</c> 数组看不见它。
    /// 只遍历数组会漏掉所有尾巴分片，把「还在下」误判成「已完成」。
    /// </para>
    /// </summary>
    private VerifyOutcome VerifyChunkCoverage()
    {
        Chunk[] chunks = Package?.Chunks;
        if (chunks == null || chunks.Length == 0)
            return VerifyOutcome.Skip("未校验（没有分片表）");

        var all = new List<Chunk>(chunks.Length + _splitChunks.Count);
        all.AddRange(chunks);
        foreach (var extra in _splitChunks.Values)
        {
            if (extra != null) all.Add(extra);
        }

        // 先逐片看有没有没写满的 —— 这条能直接指出「哪一片还差多少字节」，
        // 比只报「覆盖不连续」更容易定位。
        foreach (Chunk c in all)
        {
            if (!c.IsDownloadCompleted())
            {
                long left = c.Length - Interlocked.Read(ref c.PositionRaw);
                return VerifyOutcome.Fail("",
                    string.Format("文件没有下载完整：分片 [{0}, {1}] 还差 {2} 字节。请重新下载或续传。",
                        c.Start, c.End, left));
            }
        }

        // 再验「首尾相接 + 总长吻合」：分片全写满但互相重叠/有空洞时，拼出来的文件是错的。
        Chunk[] sorted = all.ToArray();
        Array.Sort(sorted, (a, b) => a.Start.CompareTo(b.Start));

        long cursor = Options.RangeLow;
        foreach (Chunk c in sorted)
        {
            if (c.Start != cursor)
            {
                return VerifyOutcome.Fail("",
                    string.Format("文件内容不连续：期望从偏移 {0} 开始，实际分片从 {1} 开始。请重新下载。",
                        cursor, c.Start));
            }
            cursor = c.End + 1;
        }

        long expectEnd = Options.RangeLow + Package.TotalFileSize;
        if (cursor != expectEnd)
        {
            return VerifyOutcome.Fail("",
                string.Format("文件长度不符：分片只覆盖到 {0}，应为 {1}。请重新下载。", cursor, expectEnd));
        }

        return VerifyOutcome.Skip(string.Format(
            "未校验哈希（网盘接口没给），已按 {0} 个分片核对覆盖范围完整（共 {1} 字节）",
            sorted.Length, Package.TotalFileSize));
    }

    private void ValidateBeforeChunking(ResumeState resume)
    {
        CheckSingleChunkDownload();
        CheckSupportDownloadInRange();
        SetRangedSizes();
        CheckSizes(resume);
    }

    private void SetRangedSizes()
    {
        if (Options.RangeDownload)
        {
            if (!Package.IsSupportDownloadInRange)
            {
                throw new NotSupportedException("The server of your desired address does not support download in a specific range");
            }

            if (Options.RangeHigh < Options.RangeLow)
            {
                // 高低给反了 → 交换回来。
                // 原实现写的是 `RangeLow = RangeHigh - 1`：用户想下 [100, 50]（51 字节），
                // 结果被改成 [49, 50]（2 字节），静默只下 2 个字节还报成功。
                long swap = Options.RangeLow;
                Options.RangeLow = Options.RangeHigh;
                Options.RangeHigh = swap;
            }

            if (Options.RangeLow < 0)
            {
                Options.RangeLow = 0;
            }

            if (Options.RangeHigh < 0)
            {
                Options.RangeHigh = Options.RangeLow;
            }

            if (Package.TotalFileSize > 0)
            {
                Options.RangeHigh = Math.Min(Package.TotalFileSize, Options.RangeHigh);
            }

            Package.TotalFileSize = Options.RangeHigh - Options.RangeLow + 1;
        }
        else
        {
            Options.RangeHigh = Options.RangeLow = 0; // reset range options
        }
    }

    private void CheckSizes(ResumeState resume)
    {
        if (Options.CheckDiskSizeBeforeDownload && !Package.InMemoryStream)
        {
            // 🚨 2026-12-03（T02）：按「还需要多少」做硬检查，而不是整份文件大小。
            //    共写会预分配成满尺寸，续传时盘上已经占了已下部分；
            //    再要求「可用 ≥ 全量」等价于要求双倍空间 —— 25GB 文件在剩 25.5GB 的盘上
            //    会直接报 "There is not enough space"（诊断包里 4 个包实锤）。
            long already = resume != null && resume.ReceivedBytes > 0 ? resume.ReceivedBytes : 0;
            long remain = Package.TotalFileSize - already;
            if (remain < 0) remain = 0;
            FileHelper.ThrowIfNotEnoughSpace(remain, Package.FileName);
        }
    }

    private void CheckSingleChunkDownload()
    {
        // 只把「未知/负数大小」归一成 0。
        // 原来是 `<= 1`，把 1 字节的文件也当成 0 字节 —— 那种文件一个字节都不会下，
        // 最后落一个空文件还报成功。
        if (Package.TotalFileSize < 0)
            Package.TotalFileSize = 0;

        if (Package.TotalFileSize <= Options.MinimumSizeOfChunking)
            SetSingleChunkDownload();
    }

    private void CheckSupportDownloadInRange()
    {
        if (Package.IsSupportDownloadInRange == false)
            SetSingleChunkDownload();
    }

    private void SetSingleChunkDownload()
    {
        Options.ChunkCount = 1;
        Options.ParallelCount = 1;
        _parallelSemaphore = new SemaphoreSlim(1, 1);
    }

    private async Task ParallelDownload(PauseToken pauseToken)
    {
        // 未启用抢占、也没开播放优先级时走 bezzad 原生路径（chunk = task，SemaphoreSlim 限并发），
        // 行为完全不变。
        //
        // ⚠️ 播放优先级必须走队列路径：原生路径是「每个 chunk 一个 Task」，
        // 分片在开始前就全部派发出去了，没有队列可重排，SetPriorityWindow 会静默失效。
        //
        // 🚨 2026-11-01 修正：原来还有一条「片数 < 4 就走原生路径」的短路，
        //    它会把**小文件/片数少的任务**整个排除在队列路径之外 ——
        //    而末段补片（TryRefillTail）只在队列路径里存在，
        //    于是这些任务恰恰是"末段只剩 2~3 片、永远用不满线程"的那批，永远救不到。
        //    片数少不该是绕过队列的理由：队列路径对片少同样正确（worker 抢队列而已），
        //    只是没有抢占/补片可做，代价仅是多几个空转 worker（每 50ms 醒一次）。
        //    ⇒ 去掉片数下限，只保留"功能未开启"这一条真正的短路条件。
        if ((!Options.EnableSlowChunkPreemption && !Options.EnablePlaybackPriority)
            || Package.Chunks == null || Package.Chunks.Length == 0)
        {
            var tasks0 = GetChunksTasks(pauseToken);
            var result0 = Task.WhenAll(tasks0);
            await result0.ConfigureAwait(false);

            if (result0.IsFaulted)
            {
                throw result0.Exception;
            }
            return;
        }

        await ParallelDownloadWithPreemption(pauseToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 队列 + worker 池 + 慢连接抢占。
    ///
    /// 与原生模型的区别：原生是「每个 chunk 一个 Task，SemaphoreSlim 限并发」，
    /// 分片边界在开始前就固定死了。这里改成「chunk 进队列、worker 循环领取」，
    /// 于是运行期可以把某个慢分片的剩余区间切一半塞回队列，让空闲 worker 抢走。
    ///
    /// 切分的安全性：
    ///  - <see cref="Chunk.End"/> 在 x64 上是对齐的 8 字节字段，读写原子；
    ///  - 原分片把 End 改小后，<c>ReadStream</c> 的循环条件 <c>CanWrite</c>
    ///    （Start + Position &lt; End）自然为 false 并退出，
    ///    <c>EmptyLength</c> 也会把多读的字节夹成 0 丢弃；
    ///  - 新分片的区间是 [切点, 原 End]，与原分片已写的部分**不重叠**，
    ///    写盘位置 <c>Start + Position</c> 各自独立，不会互相覆盖。
    /// </summary>
    private async Task ParallelDownloadWithPreemption(PauseToken pauseToken)
    {
        var queue = new ChunkQueue();
        foreach (var chunk in Package.Chunks)
            queue.Enqueue(chunk);

        // 播放优先级窗口可能在下单前就已经设好（用户点了「边下边看」再开始下载），
        // 这里先按当前窗口重排一次，让窗口内的分片一开始就排在高优先级队列。
        ApplyPriorityWindowToQueue(queue);

        // 活跃分片（正在下载的）：抢占监控要看它们的进度
        var active = new ConcurrentDictionary<string, Chunk>();

        // 🚨 2026-11-01（用户反馈「末段严重掉速、只能用极少线程」的**直接根因之一**）：
        //
        // 原来这里把 worker 数夹到 `Package.Chunks.Length` —— 本意是"片数比连接少时，
        // 多开 worker 也是空转"。但配合**末段补片**就变成了死锁式塌缩：
        //   · 剩余片数 = 3、workerCount 也被夹成 3 → 最多 3 条连接；
        //   · 补片能把 3 片切成 16 片，但 worker 只有 3 个，多出来的片没人领；
        //   · 于是补片白做，速度永远 = 3 × 单连接速度。
        // 迅雷尤其明显（并发封顶 16，本来就少，再被夹到个位数就彻底爬不动）。
        //
        // 正解：worker 数按 **Options.ParallelCount** 开满，只受 MaxRealConcurrency 限制；
        // 片数不够时 worker 会自然阻塞在 queue.TryTake 上（50ms 轮询），
        // 一旦补片切出新片就立刻能领到活 —— 这正是 refs/YunX「线程按需创建」的同一思路。
        // 空转成本极低：每个空闲 worker 每 50ms 醒一次，几百个也只是几微秒。
        // 多直链时**每条链各吃一份并发**：用户设 256 路、两条链就是 512 个 worker。
        // 分片按 Chunk.Start % 链数 落到各条链上，所以 worker 池要按链数放大，
        // 否则 256 个 worker 平分给两条链，每条只有 128 —— 用户明确要的是「每链 256」。
        int linkCount = (Options.AlternateUrls != null && Options.AlternateUrls.Count > 1)
            ? Options.AlternateUrls.Count : 1;
        int workerCount = Options.ParallelCount * linkCount;
        if (workerCount < 1) workerCount = 1;
        if (workerCount > ChunkSplitter.MaxRealConcurrency)
            workerCount = ChunkSplitter.MaxRealConcurrency;

        var cancel = _globalCancellationTokenSource.Token;
        var stopMonitor = new CancellationTokenSource();
        Exception firstError = null;
        var errorLock = new object();

        // ---- 抢占监控 ----
        var monitor = Task.Run(async () =>
        {
            var lastPos = new Dictionary<string, long>();
            var lastTick = new Dictionary<string, int>();

            while (!stopMonitor.IsCancellationRequested && !cancel.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(Options.PreemptIntervalMs, stopMonitor.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { break; }

                try
                {
                    // 抢占切出来的新分片先进普通队列，这里按当前播放窗口重新提升一次。
                    // 播放窗口是运行期可变的（用户可能拖动进度），所以每轮都看一次，
                    // 成本只有一次 List 扫描，不含 I/O。
                    ApplyPriorityWindowToQueue(queue);

                    // ---- 2026-11-07：动态慢阈值改由 PreemptRound 用**中位数**更新 ----
                    // 这里原来按「总速度 ÷ 在飞连接数」算平均值，有两个致命缺陷：
                    //   ① 平均值会被少数快连接拉高。用户日志实测「170/254 路低于 12KB/s，
                    //      但平均单连接 33.0 KB/s」—— 平均值 33 时判慢线 16.5，
                    //      那 170 路全部落在判慢线以下，于是全部重连；
                    //   ② `_liveWorkers` 是「领过活的 worker 数」，不是「正在跑连接的数」，
                    //      空闲 worker 也会被算进分母，平均值被稀释得更低。
                    // 中位数没有这两个毛病，且已经由 PreemptRound 里的逐片采样算好了。

                    PreemptRound(active, queue, lastPos, lastTick, cancel);
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex)
                {
                    _logger?.LogDebug($"慢片抢占本轮失败：{ex.Message}");
                }
            }
        }, stopMonitor.Token);

        // ---- 慢启动闸门（2026-11-05，对齐 refs/gopeed 的 slowStartController）----
        //
        // 🚨🚨 为什么需要：worker 池是一次性 Task.Run 开满的，于是下载开始那一瞬间
        //   会同时发生 256 次 DNS 解析 + 256 次 TCP 握手 + 256 次 TLS 握手
        //   + 256 个 HTTP Range 请求。任何一个环节抖动（DNS 超时、CDN 判异常流量回 503），
        //   都会让这一大批连接**同时**失败、同时退避、同时重连 —— 吞吐周期性塌陷。
        //   分批放行（1 → 2 → 4 → 16 → 256）能把「同时失败」变成「局部失败」，
        //   而且 4 步就爬满，用户感知不到启动变慢。
        SlowStartGate slowGate = Options.EnableSlowStart ? new SlowStartGate(workerCount) : null;
        // 已真正领到过活的 worker 数（慢启动推进判据，见下方驱动器）。
        int slowStartStarted = 0;

        // 🚨 小文件豁免：片数本来就少（≤ 8 片）时，慢启动只会让「本该 8 路并行」
        // 退化成「1 路慢慢爬」—— 爬坡的收益（防握手风暴）远小于损失（串行下载）。
        // 判据用「片数 ≤ 8」而不是「文件大小」：分片规划器对小文件本来就会切得很少，
        // 片数才是决定「能开几路并行」的那个量。
        if (slowGate != null && Package.Chunks.Length <= 8)
        {
            slowGate.OpenAll();
        }
        var slowStartClock = slowGate != null ? System.Diagnostics.Stopwatch.StartNew() : null;
        Task slowStartDriver = null;
        if (slowGate != null)
        {
            slowStartDriver = Task.Run(async () =>
            {
                try
                {
                    while (!slowGate.Done && !stopMonitor.IsCancellationRequested
                           && !cancel.IsCancellationRequested)
                    {
                        await Task.Delay(150, stopMonitor.Token).ConfigureAwait(false);

                        // 放行下一批的判据：**当前已放行的车道都已经被 worker 占满**
                        // （_liveWorkers ≥ 已放行数），说明这一批连接已经真的在传数据了。
                        // 只看「有没有开出来」不看「快不快」——
                        // 慢启动的职责是防止握手风暴，不是判断链路质量。
                        // 🚨 必须先判「全部下完」：否则 worker 会在闸门前干等，
                        //    Task.WhenAll 永远不返回 → stopMonitor 不被取消 → 闸门永远不放行，
                        //    形成死锁（片数少于并发数时必然踩到）。
                        if (AllChunksDone())
                        {
                            slowGate.OpenAll();
                            break;
                        }

                        // 判据用「已经真正领到过活的 worker 数」而不是「此刻在飞数」：
                        //   在飞数会随着单个 worker 下载完一片而回到 0，
                        //   若只放在飞数，1 路放行时 worker 下完一片就再也推不动闸门，
                        //   只能干等 10 秒硬超时 —— 等于把慢启动变成 10 秒卡顿。
                        int started = Volatile.Read(ref slowStartStarted);
                        bool healthy = started >= slowGate.Allowed;
                        // 硬超时兜底：CDN 卡住不返回数据时不能无限等，否则下载被慢启动自己卡死。
                        bool timedOut = slowStartClock.ElapsedMilliseconds >= Options.SlowStartMaxWaitMs;
                        if (healthy || timedOut)
                            slowGate.Advance();
                    }
                }
                catch (OperationCanceledException) { /* stopMonitor 取消时 Delay 抛 OCE 是慢启动驱动器的正常退出信号，finally 里会 OpenAll 放开全部车道。 */ }
                catch (Exception ex) { _logger?.LogDebug("慢启动推进失败: " + ex.Message); }
                finally
                {
                    // 无论怎么退出，都必须放开全部车道 ——
                    // 否则一旦推进任务异常，剩下的 worker 会永远卡在闸门前。
                    slowGate.OpenAll();
                }
            });
        }

        // ---- worker 池 ----
        // 抢占路径不走信号量，活跃数只能自己数（见 LiveActiveChunks 的注释）。
        Volatile.Write(ref _liveWorkers, 0);
        var workers = new Task[workerCount];
        for (int w = 0; w < workerCount; w++)
        {
            int workerIndex = w;   // 闭包捕获：不能直接捕获循环变量
            workers[w] = Task.Run(async () =>
            {
                // 慢启动：轮到自己之前先等一等（每 30ms 看一次闸门，成本可忽略）。
                // ⚠️ 这个等待必须**在 while 之外**：worker 只等一次，
                //    一旦放行就一直跑到下载结束，不会被反复挡回去。
                while (slowGate != null && !slowGate.IsAllowed(workerIndex))
                {
                    if (cancel.IsCancellationRequested)
                        return;
                    try { await Task.Delay(30, cancel).ConfigureAwait(false); }
                    catch (OperationCanceledException) { return; }
                }

                // 🚨🚨 2026-11-07 新增：放行后**错峰建连**（对齐 refs/YunX 的
                //   `min(i, 8) × 25ms`，见 `DownloadManager.kt` 的 STAGGER_CAP / STAGGER_MS）。
                //
                // 问题：慢启动闸门是「一批一批放行」——1 → 2 → 4 → 16 → 256。
                //   最后一跳一次放行 240 个 worker，它们**同时**发起 TCP + TLS 握手。
                //   代价有两块：
                //     · TLS 握手是 CPU 密集的（RSA/ECDHE），240 个同时做会把 CPU 打满，
                //       而这段时间没有一个字节在下载；
                //     · 绝大部分家用宽带/家宽路由的 NAT 表与 PPS 都吃不下瞬时 240 个新建，
                //       表现为「前面速度慢、要等好几秒才爬起来」。
                //
                // 做法：只对前 8 个 worker 拉开 25ms 间隔（第 9 个起跟第 8 个一起走），
                //   总延迟最多 175ms —— 相对于「爬满 512 路要 3~5 秒」可以忽略，
                //   但足以把瞬时握手的山峰削平。
                //   ⚠️ 上限 8 是照抄 YunX 的实测值：超过 8 之后削峰收益递减，
                //      再拉长只会拖慢起步。
                {
                    const int staggerCap = 8;
                    const int staggerMs = 25;
                    int slots = workerIndex < staggerCap ? workerIndex : staggerCap - 1;
                    if (slots > 0)
                    {
                        if (cancel.IsCancellationRequested)
                            return;
                        try { await Task.Delay(slots * staggerMs, cancel).ConfigureAwait(false); }
                        catch (OperationCanceledException) { return; }
                    }
                }

                bool tookFirstChunk = false;
                // 连续空转轮数（2026-11-08）：用于空闲 worker 指数退避，见下面的 Task.Delay 分支。
                int idleRounds = 0;

                while (!cancel.IsCancellationRequested)
                {
                    // 🚨 2026-11-08：连接数爬坡的「刹车」。
                    //   爬山控制器（ConnectionClimber）只允许 ≤ _climbCap 条连接同时在飞，
                    //   这里让超额的 worker 在取片前等一等 —— 效果等于降低并发，
                    //   但**不打断任何已经在跑的连接**（不重连、不重排分片、续传零影响）。
                    //
                    // ⚠️ 安全阀：只有在「真的已有 _climbCap 条在飞」时才等。
                    //   否则万一 _climbCap 很小而实际连接数上不去（比如全断了），
                    //   所有 worker 都在这儿排队 ⇒ 死锁。用 active.Count 而不是 _liveWorkers
                    //   也是同一个目的：active 才是「真正拿着连接」的那批。
                    // 🚨 2026-11-08 第二次修正：降并发改按 **worker 序号** 放行。
                    //
                    // 之前那版用 `active.Count >= capNow` 做判据，数学上是死代码：
                    //   cap = 可领片数 + 余量 = active + queue + 8 恒大于 active，
                    //   判据永远不成立 ⇒ 一个 worker 都拦不住。
                    //
                    // 现在：只有序号前 _climbCap 的 worker 参与抢片，其余直接睡。
                    //   · 收尾期可领片数只剩几十时 _climbCap 就是几十，
                    //     几千个高序号 worker 全部睡死，不再每秒数万次抢 _tailRefillGate 锁；
                    //   · 低序号 worker 里总有空闲的，照样能走到 TryRefillTail 补片，
                    //     不会把「切大片救收尾」这条路锁死。
                    //   · 不重连、不重排分片、不动续传 —— 已在跑的连接完全不受影响。
                    int capNow = _climbCap;
                    if (capNow > 0 && workerIndex >= capNow)
                    {
                        try { await Task.Delay(200, cancel).ConfigureAwait(false); }
                        catch (OperationCanceledException) { break; }
                        continue;
                    }

                    Chunk chunk;
                    if (!queue.TryTake(out chunk))
                    {
                        // 队列空：如果所有分片都下完了就收工，否则等一等（可能有抢占切出来的新片）
                        if (AllChunksDone())
                            break;

                        // 🚨 2026-11-01 新增「末段补片」（对齐 refs/YunX 的尾部收缩，见 TryRefillTail）。
                        //    原来这里只会傻等 50ms 再试 —— 而末段的特征是「队列空、但还剩几个大片」，
                        //    于是大量 worker 空转、速度塌到「剩余片数 × 单连接速度」。
                        //    现在让**第一个发现空闲的 worker** 主动把剩余大片切碎填回队列，
                        //    其余 worker 下一轮就能领到活。
                        if (TryRefillTail(queue, active))
                        {
                            idleRounds = 0;
                            continue;
                        }

                        // 🚨🚨 2026-11-08 新增：空闲 worker **指数退避**。
                        //
                        // 用户实测（443MB / 4096 路）：收尾只剩 1% 时队列里最多几十片，
                        //   其余 4000+ 个 worker 全部空转。原来它们每 50ms 醒一次，
                        //   每次都要抢 `_tailRefillGate` 锁、遍历 active 找最大片 ——
                        //   一秒钟 8 万次无效加锁 + 8 万次字典遍历，纯烧 CPU，
                        //   反而让那几十条真正在下载的连接抢不到 CPU 时间片。
                        //   日志里「3.39 MB/s → 845 KB/s → 414 KB/s」的下坡路，
                        //   有一部分就是这么来的（不是网盘给的更少）。
                        //
                        // 做法：连续空转的轮数越多，睡得越久（50→100→200→400，封顶 500ms）。
                        //   一旦领到活就清零。3000+ 空转 worker 的唤醒次数从 8 万次/秒
                        //   降到 6 千次/秒，两个数量级的下降。
                        //   ⚠️ 封顶 500ms 而不是更长：真有人切出新片时，最坏多等半秒，
                        //      相对「收尾阶段本身就要几秒」可接受。
                        if (idleRounds < 6)
                            idleRounds++;
                        int idleDelayMs = 50 << Math.Min(idleRounds, 3);   // 50/100/200/400
                        if (idleDelayMs > 500)
                            idleDelayMs = 500;

                        try { await Task.Delay(idleDelayMs, cancel).ConfigureAwait(false); }
                        catch (OperationCanceledException) { break; }
                        continue;
                    }

                    // 慢启动判据：这个 worker 第一次领到活 = 它已经真的跑起来了
                    //（见 slowStartDriver 的注释）。只记第一次，不按领活次数累加。
                    if (!tookFirstChunk)
                    {
                        tookFirstChunk = true;
                        Interlocked.Increment(ref slowStartStarted);
                    }
                    idleRounds = 0;
                    active[chunk.Id] = chunk;
                    Interlocked.Increment(ref _liveWorkers);
                    try
                    {
                        var request = _requestInstances[0];
                        await DownloadChunkNoSemaphore(chunk, request, pauseToken, _globalCancellationTokenSource)
                            .ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        lock (errorLock)
                        {
                            if (firstError == null) firstError = ex;
                        }
                        _globalCancellationTokenSource.Cancel(false);
                        break;
                    }
                    finally
                    {
                        Interlocked.Decrement(ref _liveWorkers);
                        Chunk ignored;
                        active.TryRemove(chunk.Id, out ignored);

                        // 🚨🚨 2026-11-14 修「结尾卡 99%、重启续传才恢复」的根治：
                        //   正常路径返回但分片没下满时，必须把它放回队列。否则它会
                        //   「不在 queue、不在 active、IsDownloadCompleted()==false」，
                        //   让 AllChunksDone() 恒 false → 所有 worker 空转死循环（卡 99%）。
                        //   正常情况第 1/2 层已把提前 EOF 转成可重试异常，这里只是最后一道
                        //   保险：任何漏网之鱼都不会让分片永久脱离队列。
                        //
                        // 🚨 2026-11-22：被熔断「让路」的分片先歇着，到点再放回队列。
                        //   这样连接立刻释放给健康分片，任务一秒都不中断；
                        //   冷却结束自己回来，续传点还在，一个字节都不重下。
                        if (!chunk.IsDownloadCompleted())
                        {
                            long cooldownMs = chunk.CooldownRemainingMs;
                            if (cooldownMs > 0)
                            {
                                _ = Task.Run(async () =>
                                {
                                    try { await Task.Delay((int)cooldownMs).ConfigureAwait(false); }
                                    catch { /* 分片冷却的延时被取消（任务收尾）时也必须走 finally 把分片放回队列，这里只 observe 取消异常。 */ }
                                    finally
                                    {
                                        chunk.ClearCooldown();
                                        queue.Enqueue(chunk);
                                    }
                                });
                            }
                            else
                            {
                                queue.Enqueue(chunk);
                            }
                        }
                    }
                }
            }, cancel);
        }

        try
        {
            await Task.WhenAll(workers).ConfigureAwait(false);
        }
        finally
        {
            stopMonitor.Cancel();
            try { await monitor.ConfigureAwait(false); } catch { /* monitor 已被 stopMonitor 取消、内部异常都降级成 Detail；这里只等它退出，真正的错误由 firstError 抛出。 */ }
            if (slowStartDriver != null)
            {
                // 先放开全部车道再等它退出：驱动器退出时也会 OpenAll，
                // 这里提前放开可以避免「驱动器正卡在 Task.Delay 里、worker 还在等闸门」的窗口。
                slowGate.OpenAll();
                try { await slowStartDriver.ConfigureAwait(false); } catch { /* 慢启动驱动器同理：先 OpenAll 再等它收尾，取消导致的异常不能盖住 firstError。 */ }
            }
            stopMonitor.Dispose();
        }

        if (firstError != null)
            throw firstError;
    }

    // ================= 播放优先级（边下边看） =================

    /// <summary>
    /// 播放窗口起点（字节偏移）。-1 表示未设置，队列不做任何重排。
    /// 用 Interlocked 读写：UI 线程随时可能设置，worker 线程随时可能读取。
    /// </summary>
    private long _priorityStart = -1;

    /// <summary>播放窗口长度（字节）。0 表示未设置。</summary>
    private long _priorityLength;

    /// <summary>
    /// 设置「播放优先级窗口」：告诉下载器从现在开始优先下 [start, start+length) 这段数据。
    ///
    /// 为什么需要它：MP4 的 moov 由 <see cref="TryFetchMoovFirstAsync"/> 单独处理，
    /// 但 mdat 里的视频帧仍按分片顺序下。用户拖动播放进度后，播放器要读的位置
    /// 可能还在队列很后面，于是播几秒就卡住。把窗口内的分片提到高优先级队列，
    /// 就能让「马上要读的数据」先到。
    ///
    /// 线程安全：任意线程可调用；设置后下一次 worker 取任务 / 监控轮询即生效。
    /// 传 <paramref name="length"/> = 0 表示取消优先级（恢复纯 FIFO）。
    /// </summary>
    public void SetPriorityWindow(long start, long length)
    {
        if (start < 0 || length <= 0)
        {
            Interlocked.Exchange(ref _priorityStart, -1L);
            Interlocked.Exchange(ref _priorityLength, 0L);
            return;
        }
        Interlocked.Exchange(ref _priorityLength, length);
        // 先写长度再写起点：读取方先看到起点非 -1 时，长度一定已经是新的。
        Interlocked.Exchange(ref _priorityStart, start);
        _logger?.LogDebug($"已设置播放优先区间：[{start}, {start + length})");
    }

    /// <summary>当前播放窗口；未设置时返回 false。</summary>
    public bool TryGetPriorityWindow(out long start, out long end)
    {
        long s0 = Interlocked.Read(ref _priorityStart);
        long l0 = Interlocked.Read(ref _priorityLength);
        if (s0 < 0 || l0 <= 0)
        {
            start = 0;
            end = -1;
            return false;
        }
        start = s0;
        end = s0 + l0 - 1;
        return true;
    }

    /// <summary>
    /// 按当前播放窗口重排队列。窗口未设置时什么都不做。
    ///
    /// ⚠️ 顺序写模式下必须把窗口起点夹到「已连续刷盘位置」之后：
    /// <see cref="Storage.SequentialFileStorage"/> 只在连续前缀上推进，
    /// 如果优先下载了 40% 位置而 0~40% 还有空洞，这些数据只能堆在 32MB 内存窗口里，
    /// 窗口一满就背压，反而把整条流水线堵死。
    /// 所以顺序写时窗口起点 = max(播放位置, 已刷盘偏移)；
    /// 随机写（Shared）没有连续前缀概念，窗口起点原样使用。
    /// </summary>
    private void ApplyPriorityWindowToQueue(ChunkQueue queue)
    {
        bool sequential = Package?.Storage != null
            && Options.StorageMode == Storage.StorageMode.Sequential;

        long start, end;
        bool hasWindow = TryGetPriorityWindow(out start, out end);

        if (sequential)
        {
            // 🚨🚨 2026-11-05：顺序写「边下边看」+ 消除队头卡住的关键改动。
            //
            // 顺序写只在「连续前缀」上推进 _flushed：第 0 片那块数据没到，
            // 后面 200 条快连接下的数据全堆在内存窗口里，窗口一满就全员背压，
            // 表现为「下了几兆突然卡着不动」。这是队头阻塞（head-of-line blocking），
            // 不是磁盘慢，也不是网络慢。
            //
            // 解法：不管用户有没有点「边下边看」，都默认把**紧接已刷盘偏移的头部区间**
            // 提到队列最前，让 _flushed 持续推进。这样：
            //   ① 窗口不再被后面的乱序数据塞满 → 卡住消失；
            //   ② 文件开头几 MB 很快落盘，配合已有的 moov 优先（EnsureLength +
            //      WriteBypass 把索引写到文件尾）→ 顺序写也能边下边看；
            //   ③ 用户显式拖了播放进度时，仍优先尊重用户窗口（取两者较靠前的起点）。
            //
            // ⚠️ 这段**只在 Sequential 分支**执行，共写（Shared）走下面的原逻辑，
            //    一个字节都不改，避免影响已经实测达标的主路径。
            long flushed = Package.Storage.Length;
            long headEnd = Math.Min(Package.TotalFileSize,
                flushed + SequentialHeadPriorityBytes) - 1;

            if (hasWindow)
            {
                // 用户在播放器里拖了进度：以用户窗口为准，但起点不能退到
                // 已刷盘之前（那部分已经写完了，提了也没用）。
                if (start < flushed) start = flushed;
                if (start > end) return;
            }
            else
            {
                start = flushed;
                end = headEnd;
            }

            if (end < start) return;
            int moved = queue.Reorder(start, end);
            if (moved > 0)
                _logger?.LogDebug($"顺序写头部优先 [{start}, {end}]：提前 {moved} 片");
            return;
        }

        if (!hasWindow)
            return;

        if (Package != null && Package.TotalFileSize > 0 && start >= Package.TotalFileSize)
        {
            // 随机写 + 预分配：文件长度已经是总长，调用方按「当前文件长度」算出来的
            // 起点会落在文件末尾之外，窗口里一个待下载分片都没有。
            // 这时退化为从头开始 —— 播放器一般从头播，保证开头连续可读才有意义。
            start = 0;
        }

        int movedShared = queue.Reorder(start, end);
        if (movedShared > 0)
            _logger?.LogDebug($"播放优先区间 [{start}, {end}]：提前 {movedShared} 片");
    }

    /// <summary>
    /// <see cref="AllChunksDone"/> 上次扫到的「第一个没下完的分片下标」。
    /// <para>
    /// 🚨 2026-12-04（CPU 优化）：收尾阶段几千片全下完、只剩几片在飞，而
    /// <see cref="AllChunksDone"/> 每次都从头扫 —— 每个空转 worker 每轮白读几千个元素，
    /// 正好压在最慢的收尾段。记住上次的位置、下次从那里开始绕一圈，
    /// 扫描量降到「到最近一个未完片为止」。判定结果与扫描顺序无关
    /// （「有没有未完成」是集合谓词），所以这只是取样顺序的优化；
    /// 多线程同时写它最多让某个线程从头扫一次，不影响正确性。
    /// </para>
    /// </summary>
    private int _allDoneScanHint;

    /// <summary>
    /// 分片表的「进展签名」：和 + 异或 + 片数，几微秒就能算完 4096 片。
    /// <para>
    /// 用途只有一个 —— 判断「这一轮有没有东西要记」，没有就跳过写盘（见 SaveResumeSnapshotAsync）。
    /// 万一两个不同状态撞了签名，代价只是**晚一轮（3 秒）**记录进度，不会有正确性问题；
    /// 反过来（不该跳过却跳过）才是危险的，所以签名里同时混入了 Start/End 与片数，
    /// 切分导致的表结构变化也一定会让它变。
    /// </para>
    /// </summary>
    internal static long ProgressSignatureOf(IList<Chunk> chunks)
    {
        if (chunks == null || chunks.Count == 0)
            return 0;

        long sig = chunks.Count * 1000003L;
        for (int i = 0; i < chunks.Count; i++)
        {
            Chunk c = chunks[i];
            if (c == null) continue;
            long pos = Interlocked.Read(ref c.PositionRaw);
            sig = unchecked(sig * 31 + pos);
            sig ^= unchecked((c.Start << 3) ^ (c.End << 1) ^ (c.Length & 0xFFFF));
        }

        return sig == 0 ? 1 : sig;   // 0 保留给「还没存过」
    }

    /// <summary>是否所有分片都已下完。</summary>
    private bool AllChunksDone()
    {
        int index;
        if (TryFindUnfinishedChunk(Package.Chunks, _allDoneScanHint, out index))
        {
            _allDoneScanHint = index;
            return false;
        }

        // 🚨🚨 2026-11-07 修「前快后慢 / 卡在 99% 却永远等下去」的一个分支：
        //   抢占与末段补片会把一个分片从中间切开 —— 原片 End 被改小、后半段作为新片
        //   登记进 _splitChunks。此时原片的 IsDownloadCompleted() 立刻变 true，
        //   若只看 Package.Chunks，就会在尾巴片还没下完时判定「全部完成」，
        //   让所有 worker 退出，尾巴片留在 _splitChunks 里没人管。
        //   （数据最终会被 VerifyChunkCoverage 拦下报失败 —— 等于白下。）
        //   ⇒ 必须把 _splitChunks 一起算上。
        foreach (var kv in _splitChunks)
        {
            Chunk extra = kv.Value;
            if (extra != null && !extra.IsDownloadCompleted())
                return false;
        }

        return true;
    }

    /// <summary>
    /// 从 <paramref name="start"/> 开始绕一圈找第一个未完成的分片（见 <see cref="_allDoneScanHint"/>）。
    /// 纯函数，便于自检直接验证「环绕扫描不漏片、结果与顺序无关」。
    /// </summary>
    internal static bool TryFindUnfinishedChunk(Chunk[] chunks, int start, out int index)
    {
        index = -1;
        if (chunks == null || chunks.Length == 0)
            return false;

        if (start < 0 || start >= chunks.Length)
            start = 0;

        for (int step = 0; step < chunks.Length; step++)
        {
            int i = start + step;
            if (i >= chunks.Length)
                i -= chunks.Length;

            Chunk c = chunks[i];
            if (c != null && !c.IsDownloadCompleted())
            {
                index = i;
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 一轮抢占：找出进度明显落后的分片，把它剩余区间从中间切开，
    /// 后半段作为新分片塞回队列。
    ///
    /// <para>
    /// 🚨🚨 2026-11-05 新增「整体限速判定」（老引擎 <c>SegmentedDownloader</c> 有，融合引擎迁移时丢了）：
    /// 如果**大多数连接同时低于阈值**，那不是个别慢节点，而是服务端按 IP 的整体配额低。
    /// 此时换连接、切片、重连全都无用 —— 每条新连接照样被压到同一个速度，
    /// 反而把带宽全烧在 TCP 握手和 HTTP 请求头上，吞吐还会周期性塌陷。
    /// </para>
    ///
    /// <para>
    /// 实测依据（用户 2026-11-05 日志）：19 分钟里 151 次慢重连，
    /// 实测速度全部聚集在 10221~12269 B/s（分片 24=10239、52=10234、78=10226），
    /// 而并发 256 × 10KB/s ≈ 2.5 MB/s —— 正好是阿里/UC 的单 IP 配额。
    /// 这种「全员整齐地慢」正是整体限速的典型特征，不是单连接问题。
    /// </para>
    /// </summary>
    private void PreemptRound(ConcurrentDictionary<string, Chunk> active,
        ChunkQueue queue,
        Dictionary<string, long> lastPos, Dictionary<string, int> lastTick,
        CancellationToken cancel)
    {
        if (active.Count == 0)
            return;

        // 🚨🚨 2026-11-08 第三次修正：**关闭「收尾期主动降并发」**（用户实测它才是尾部速度骤降的真凶）。
        //
        // 日志铁证（GeZi.log 15:51~15:52）：
        //   15:51:51 收尾期降并发：可领片数 157 → 压到 165   （89.7%，6.28 MB/s）
        //   15:51:59 收尾期降并发：可领片数 70 → 压到 78     （97.2%，712 KB/s）
        //   15:52:31 100.0%，98.53 KB/s                      （还在下）
        //   15:52:45 任务已全部结束（没有「全部完成」）
        // 服务端按 IP 限速、总带宽固定 ≈ 8 MB/s，而「可领片数 → 降并发」把 1024 路硬压到 78 路，
        // 总速度 = 路数 × 单连接速度，路数越少总速度越低 —— 尾部从 6 MB/s 掉到 98 KB/s 主要不是
        // 服务端变慢，而是这里主动砍了并发。
        //
        // 关闭后 worker 全开，末段补片（TryRefillTail）继续把剩余大片切碎，空闲 worker 的
        // 指数退避（idleRounds，第 154 轮已加）继续防空转烧 CPU，两者互补，不需要再降并发。
        // 回退方式：把下面这行取消注释即可恢复。
        // UpdateEndgameCap(queue, active);

        int now = Environment.TickCount;

        // 1) 采样：算出每个活跃分片本轮的速度（字节/秒）
        var speeds = new List<KeyValuePair<string, double>>();
        foreach (var kv in active)
        {
            Chunk c = kv.Value;
            long pos = Interlocked.Read(ref c.PositionRaw);

            long prevPos;
            int prevTick;
            if (lastPos.TryGetValue(kv.Key, out prevPos) && lastTick.TryGetValue(kv.Key, out prevTick))
            {
                int dt = now - prevTick;
                if (dt > 200)
                {
                    double bps = (pos - prevPos) * 1000.0 / dt;
                    if (bps < 0) bps = 0;
                    speeds.Add(new KeyValuePair<string, double>(kv.Key, bps));
                }
            }
            lastPos[kv.Key] = pos;
            lastTick[kv.Key] = now;
        }

        // 🚨🚨 2026-11-07 修「前面很快、最后特别慢」的最后一个分支：
        //   原来这里是无条件 `if (speeds.Count < 2) return;`，于是收尾期
        //   （只剩 1 路在磨最后几 MB）**整轮抢占直接返回**，谁都不会被换掉。
        //   而收尾恰恰是最需要抢占的时刻：那一路的速度就是用户此刻看到的总速度。
        //
        //   现在只在「非收尾期」要求至少 2 个样本（1 个样本算不出中位数、
        //   也无法判断谁掉队）；收尾期允许 1 个样本，改用**绝对下限**判定 ——
        //   只剩一路时没有同伴可比，只能问「它是不是真的慢」。
        bool endgameNow = active.Count <= Options.PreemptEndgameInflight;
        // 🚨🚨 2026-11-08 第三次修正：关闭「收尾放缓慢重连」。
        // 原来这行把 EndgameNow 同步给 ChunkDownloader，让收尾期重连成本从 1000ms 放大到 5000ms，
        // 想「让慢连接硬下完别反复重连」。但实测尾部正是靠「快速换连接 + 多路并行」才冲得动，
        // 放慢重连反而把最后几片钉死在几条慢连接上（日志 15:52 98.53 KB/s 磨 40 秒）。
        // 关闭后重连成本统一回到 ReconnectCostMs=1000ms，由 ShouldReconnect 按剩余字节自行判断。
        // （endgameNow 局部变量仍用于下面「收尾期允许 1 个样本抢占」的早退，那个是对的，保留。）
        // Options.EndgameNow = endgameNow;

        // 🚨 2026-11-21：收尾期放宽「每片可换连接次数」3 → 8。
        //
        // 收尾时剩余分片已经切到最小（16 KB 起），每个片能拿到的带宽就是它那一条流的
        // 全部分配。aria2 issue #1950 的结论是「最后一块永远由最慢的那条链接决定」，
        // 而作者给的解法就是「断开重连」——那条 socket 往往已经被中间设备降了优先级。
        // 每片只给 3 次换连接机会，在 99% 之后明显不够用。
        // 非收尾期保持原值，避免正常下载时被换连接打断。
        Options.MaxSpeedReconnects = endgameNow ? 8 : 3;

        if (speeds.Count < 2 && !(endgameNow && speeds.Count == 1))
            return;

        // 2) 中位数（每连接）—— **不是平均值**。
        //
        // 🚨🚨 2026-11-07 改（用户日志坐实）：原来用平均值，被少数快连接拉高以后
        //   判慢线跟着抬高，把大批正常连接一起判成慢。实测日志原文：
        //     「170/254 路都低于阈值 12.0 KB/s（本轮实测平均单连接 33.0 KB/s）」
        //   —— 平均值 33 KB/s 时判慢线 = 33×0.5 = 16.5 KB/s，那 170 路（大多 12~14 KB/s）
        //   全部落在线下 → 全部重连 → 握手烧掉带宽 → 下一轮平均值更低 → 更糟。
        //   中位数不受少数极快/极慢连接影响，代表「典型同伴」的速度，
        //   这才是判断「某条连接是否掉队」该用的参照系。
        //
        // ⚠️ 中位数只在样本 ≥ 2 时才有意义（已在上面早退），且这里**不做任何平滑** ——
        //   平滑会让阈值滞后于真实变化，而采样窗口本身就是 2 秒一轮，已经足够稳。
        // 计算逻辑已抽到 GeZi.Core.Support.SlowWatchdog.Median（有自检）。
        var speedValues = new List<double>(speeds.Count);
        foreach (var s in speeds) speedValues.Add(s.Value);
        double median = GeZi.Core.Support.SlowWatchdog.Median(speedValues);
        if (median <= 0)
            return;

        // 把中位数写进动态阈值，供 ChunkDownloader 的看门狗使用。
        // 语义：判慢线 = 中位数 × DynamicSlowRatio（默认 0.5）。
        // 全员 13.5 KB/s → 6.75 KB/s，谁都不算慢；个别掉到 4 KB/s 才被抓。
        Options.DynamicSlowThresholdBps = GeZi.Core.Support.SlowWatchdog.DynamicFloorFromMedian(
            median, Options.DynamicSlowRatio);

        // 🚨🚨 2026-11-21：死亡底线也随中位数收缩。
        //
        // 固定 4 KB/s 的假设是「正常 CDN 单连接最低也有 40~80 KB/s」，
        // 但 h2 下 512 条流压在 8 条 TCP 上，服务端把整条 IP 压到 3 MB/s 时，
        // 单流就是 3 KB/s —— 全员都在死亡底线附近，于是轮番断开重连，
        // 每次重发 HEADERS 抢窗口，越救越慢（用户日志里成片「低于下限 4096 B/s」）。
        //
        // 规则：min(4 KB/s, max(512 B/s, 中位数 × 0.5))。
        //   · 正常期中位数 30 KB/s → 15 KB/s > 4 KB/s → 仍是 4 KB/s，判据不变；
        //   · 限速期中位数 4 KB/s  → 2 KB/s → 只抓真正卡死的流；
        //   · 极慢期中位数 1 KB/s  → 512 B/s → 几乎不再误伤。
        long deathFloor = GeZi.Core.Support.SlowWatchdog.DeathFloorBps;
        long shrunkFloor = (long)(median * 0.5);
        if (shrunkFloor < 512L) shrunkFloor = 512L;
        Options.SlowDeathFloorBps = shrunkFloor < deathFloor ? shrunkFloor : deathFloor;

        // ❌ 2026-11-22 已撤销：下面这段「即时抑制」是全模式共用的，而且中位数在 6KB/s
        //    边界上来回抖时会每隔几秒开关一次 —— 开着的时候把「换连接」这条自救手段关掉。
        //    用户实测共写 2.3 MB/s 的一轮里它开/关/开/关四次，日志见 18:01:54 ~ 18:02:22。
        //    共写的慢是服务端按 IP/会话限速，靠客户端抑制重连换不来速度，只会更糟。
        //    顺序写的重连问题改由新的落盘层（分片独立落盘 + 流式合并）解决，
        //    不再需要这个全局开关。
        /* 旧实现（保留说明，不启用）
        //
        //    下面的 OverallSlowGate 要连续 30 秒（OverallSlowHoldMs）才肯抑制，理由是
        //    「别被瞬时抖动骗了」。可服务端按 IP 限速时，中位数从 30KB/s 掉到 4KB/s
        //    是**一秒内**的事，而用户的任务常常十几秒就被暂停/结束 —— 那个 30 秒
        //    永远等不到。实测日志：19 秒的样本里单流中位数 4.5KB/s、死亡底线塌到
        //    2279 B/s，几十路同时判慢、每秒数十次重连，每条都要握手 200~600ms，
        //    换回来还是 4KB/s（同一个 IP 配额）—— 纯自伤。
        //
        //    判据取「中位数 < 6KB/s」：正常限速期（4.5MB/s ÷ 512 路）单流是 8~9KB/s，
        //    不该抑制；真被压到 6KB/s 以下时，换连接不可能变快。
        //    ⚠️ 收尾期豁免：那时在飞只剩几路，中位数天然低，抑制会拖死收尾。
        //    ⚠️ 只拦「慢→重连」，超时/断连与头片（顺序写咽喉）的换连接不受影响，
        //       见 ChunkDownloader 的两道闸与 isHeadChunk 例外。
        */

        // 3) 慢的判定阈值 = max(绝对下限, 中位数 × 比例)。
        //
        // 🚨 绝对下限 PreemptMinBps(12KB/s) 不是可选项：
        //    收尾阶段只剩一两路时，中位数就是那一两路自己，
        //    「低于自己 × 0.34」永远成立不了，谁都不会被判慢 —— 阈值会自己塌掉。
        //    加了下限后，收尾那几路只要真的慢就会被抓出来换掉。
        //
        // ⚠️ 2026-11-07：这里仍然是「选哪几路去抢」的判据，不是「看门狗判慢」的判据。
        //    看门狗用的是 Options.DynamicSlowThresholdBps（= 中位数 × 0.5，无绝对下限），
        //    两者故意分开：抢占要保守（宁可少抢，抢错会打断正常连接），
        //    看门狗要宽松（全员慢时绝不能全部重连）。
        double threshold = Math.Max((double)Options.PreemptMinBps, median * Options.PreemptSpeedRatio);

        // 4) 整体限速判定（规则见 OverallSlowGate，收尾期自动豁免）
        int slowCount = 0;
        foreach (var s in speeds)
        {
            if (s.Value < threshold) slowCount++;
        }

        bool newlyLogged;
        bool skip = _overallSlow.Evaluate(
            speeds.Count, slowCount, active.Count,
            Options.PreemptEndgameInflight, Options.OverallSlowMinSamples,
            Options.OverallSlowHoldMs,
            DateTime.UtcNow.Ticks / TimeSpan.TicksPerMillisecond,
            out newlyLogged);

        if (newlyLogged)
        {
            // 🚨 2026-11-07：把「目标并发 / 当前在飞」一起打出来（纯日志、零行为）。
            //   用户问「为什么吃不满线程」时，这条能直接区分两种情况：
            //     · 在飞数 ≈ 目标并发，但全员慢 → 服务端按 IP 的整体配额低（正常）；
            //     · 在飞数远小于目标并发 → 客户端侧没开出来，需另查慢启动 / 闸门。
            int targetConn = Options.ParallelCount;
            if (targetConn < 1) targetConn = 1;
            _logger?.LogInfo(string.Format(
                "整体限速中：{0}/{1} 路都低于阈值 {2}/s（本轮实测单连接中位数 {3}/s）；"
                + "目标并发 {4} 路，当前在飞 {5} 路。这属于服务端整体配额低、"
                + "而非个别慢节点，已暂停抢占以免无谓重连。",
                slowCount, speeds.Count, FmtBps(threshold), FmtBps(median),
                targetConn, active.Count));
        }

        if (skip)
        {
            // ⚠️ 抑制期间也要同步标记：ChunkDownloader 会据此**丢掉绝对下限**，
            //    只按「相对同伴」判慢 —— 否则 16KB/s 的绝对线会把全员判慢，
            //    整体限速判定白做（实测日志里 151 次重连全是这么来的）。
            Options.OverallSlowActive = _overallSlow.Active;
            // 2026-11-21：整体限速时同时抑制「因慢而重连」—— 服务端按 IP 限速时，
            // 换连接只是再握一次手，换完还是慢，纯属自伤。
            Options.SuppressSlowReconnect = _overallSlow.Active;
            return;
        }

        if (_overallSlow.ClearLogged())
        {
            _logger?.LogInfo("整体限速已缓解，恢复慢连接抢占。");
        }
        Options.OverallSlowActive = false;
        Options.SuppressSlowReconnect = false;

        // 3) 挑最慢的分片：**先请求换连接，换不动才切片**
        //
        // 🚨🚨 2026-11-05 改（对齐 refs/YunX 的 preemptSlowChunks）：
        //   原来这里只有「切片」一种手段 —— 把慢片的剩余区间切一半给别的 worker。
        //   但切片的本质是**把同一条慢连接的工作分给更多连接**，
        //   如果慢的根因是「这条 TCP 连接落在慢节点上」，切片治不了本；
        //   而 YunX 的做法是**直接换一条新连接** —— 换连接本身就可能落到快节点。
        //
        //   两者都保留，但顺序反过来：
        //     ① 先请求换连接（成本：一次 TCP+TLS 握手，200~600ms）；
        //     ② 该分片已经换过太多次（SpeedReconnectCount 达上限）→ 才切片。
        //   这样「个别连接掉队」能真正换到快节点，
        //   而「这条 Range 区间本身被限速」时才退化成分片摊薄。
        speeds.Sort((a, b) => a.Value.CompareTo(b.Value));
        int done = 0;
        foreach (var s in speeds)
        {
            if (done >= Options.PreemptMaxPerRound)
                break;
            if (s.Value > threshold)
                break;   // 已按速度升序，后面的都不慢

            Chunk c;
            if (!active.TryGetValue(s.Key, out c))
                continue;

            // ① 优先换连接：只要这个分片还有换连接额度，就交给它自己重连。
            //    worker 在 ReadStream 的每轮循环开头会读到这个标志并主动断流。
            //    注意用 >= 而不是 >：达到上限后不再请求，避免无意义的重连风暴。
            if (c.SpeedReconnectCount < Options.MaxSpeedReconnects)
            {
                c.RequestExternalReconnect();
                done++;
                continue;
            }

            // ② 换连接额度用完 → 退化为切片（把剩余区间摊给别的 worker）。
            //    用保守下限（512KB），避免正常下载期把片切太碎。
            if (!TrySplitChunk(c, queue, cancel, Options.PreemptMinBytes))
                continue;
            done++;
        }
    }

    /// <summary>
    /// 汇总分片进度时，把「抢占切出来的尾巴分片」也计入已下载字节。
    /// </summary>
    /// <remarks>
    /// <see cref="TrySplitChunk"/> 会把原分片的 <c>End</c> 改小、另建一个 tail 分片塞进
    /// <see cref="_splitChunks"/>，而 <c>Package.Chunks</c> 数组里仍是那个被缩短的原对象。
    /// 基类按 <c>Package.Chunks</c> 求和，于是所有尾巴分片的进度**永久漏算** ——
    /// 实测 79.mp4 下完后进度条停在 96.8%（差 2 MB，正好是被切走的部分）。
    /// </remarks>
    protected override void OnChunkDownloadProgressChanged(object sender, DownloadProgressChangedEventArgs e)
    {
        RefreshExtraReceivedBytes();
        base.OnChunkDownloadProgressChanged(sender, e);
    }

    /// <summary>把 <see cref="_splitChunks"/> 里各尾巴分片的已写字节汇总进 <see cref="DownloadPackage.ExtraReceivedBytes"/>。</summary>
    /// <param name="force">
    /// true = 跳过 500ms 节流立刻汇总。收尾刷盘/校验前必须用 true，
    /// 否则最后的尾巴字节可能没算进去，进度少一截。
    /// </param>
    private void RefreshExtraReceivedBytes(bool force = false)
    {
        if (_splitChunks.Count == 0)
        {
            return;
        }

        // 🚨 2026-11-14：按 500ms 节流。
        //
        // 尾巴分片片长降到 64KB 后，末段可能有上千片，而本方法由**每次分片进度回调**
        // （每 64KB 一次，满速约每秒数百次）触发 → 每次全量遍历上千项。
        // 它只写 Package.ExtraReceivedBytes（纯显示统计），不参与任何判定，
        // 所以按时间节流完全等价；关掉节流也只会更卡，不会更准。
        if (!force)
        {
            int now = Environment.TickCount;
            int last = Volatile.Read(ref _extraRefreshedAtMs);
            if (unchecked(now - last) < ExtraRefreshIntervalMs)
            {
                return;
            }
            Volatile.Write(ref _extraRefreshedAtMs, now);
        }

        long extra = 0;
        foreach (var kv in _splitChunks)
        {
            extra += Interlocked.Read(ref kv.Value.PositionRaw);
        }
        Package.ExtraReceivedBytes = extra;
    }

    /// <summary>
    /// 末段补片：队列已空、但仍有大片没下完时，主动把**最大的剩余分片**再切一刀，
    /// 让空闲 worker 有活可干。返回 true 表示确实切出了新分片。
    ///
    /// <para>
    /// 🚨 为什么必须有它（2026-11-01 实测根因）：
    /// 已有的 <see cref="PreemptRound"/> 只在「某片速度 &lt; 全局平均 × 0.34」时才切分，
    /// 而末段的特征是「**片数少、但速度都正常**」—— 剩下那几片跑得并不慢，
    /// 只是 worker 大量闲置，于是抢占一次都不触发，速度直接塌到
    /// 「剩余片数 × 单连接速度」。再叠加 PreemptMinBytes=512KB（剩余不足 1MB 干脆不切）、
    /// 每轮最多 3 片、2 秒一轮，收尾根本救不回来。
    /// </para>
    /// <para>
    /// 参考 refs/YunX 的 <c>ElasticAllocator</c>（尾部收缩）：
    /// 「剩余字节 ≤ workers × 块大小时，把块压到 remaining / workers，
    /// 让全部连接并行冲完最后一段，彻底消除拖尾塌缩」。
    /// 这里是同一个思路，但**不改原有分片边界**，只做二分切分 ——
    /// 改动面最小，且复用了已经验证过的 <see cref="TrySplitChunk"/> 安全语义
    /// （改小原片 End + 新片入队，写盘区间不重叠）。
    /// </para>
    /// <para>
    /// ⚠️ 并发安全：多个 worker 会同时发现队列空并调到这里，
    /// 所以用 <c>_tailRefillGate</c> 让它们串行，避免同一片被两个线程各切一刀。
    /// </para>
    /// </summary>
    /// <summary>
    /// 2026-11-05 新增：按**实测速度**算末段补片的目标块大小（对齐 refs/YunX 的 ElasticAllocator）。
    ///
    /// <para>
    /// 公式：<c>块 ≈ 单连接 5 秒能下完的量</c>，夹在 [TailRefillMinBytes, 4MB]。
    /// </para>
    ///
    /// <para>
    /// 为什么是 5 秒：YunX 的 <c>TARGET_SECONDS = 5</c> 来自实测 —— 块太小则 Range 请求数爆炸
    /// （每次都要重新建连 + 握手，200~600ms），块太大则「最后一点数据」全压在少数几块上，
    /// 空闲 worker 只能干等。5 秒是「一块刚好能被一条连接连续下完、又不至于拖住收尾」的平衡点。
    /// </para>
    ///
    /// <para>
    /// 返回 0 表示「速度还测不出来」，调用方应保持原值 —— 绝不能把块算成 0 或极小值。
    /// </para>
    /// </summary>
    private long AdaptiveTailSliceBytes()
    {
        try
        {
            // 用「动态慢阈值 / 比例」反推平均单连接速度：
            // DynamicSlowThresholdBps = avgPerConn × DynamicSlowRatio，所以 avgPerConn = 阈值 / 比例。
            // 这样不用再单独维护一份速度采样，避免两处口径漂移。
            double ratio = Options.DynamicSlowRatio;
            long floor = Options.DynamicSlowThresholdBps;
            if (ratio <= 0 || floor <= 0)
                return 0;

            double avgPerConn = floor / ratio;
            if (avgPerConn <= 0)
                return 0;

            // 🚨 2026-11-06：把算式抽到 Core 的纯计算类，算式与常量逐字不变，
            //    目的只是让它能被自检直接断言边界（可验证化），行为零变化。
            return GeZi.Core.Support.DownloadSizing.AdaptiveSliceBytes(avgPerConn, Options.TailRefillMinBytes);
        }
        catch
        {
            return 0;
        }
    }


    private bool TryRefillTail(ChunkQueue queue, ConcurrentDictionary<string, Chunk> active)
    {
        // 队列里已经有活（别的 worker 刚塞进去的），不必再切。
        if (queue.Count > 0)
            return true;

        lock (_tailRefillGate)
        {
            // 二次检查：等锁期间别的 worker 可能已经补过片了。
            if (queue.Count > 0)
                return true;

            // 找「剩余量最大」的活跃分片。只切最大的那一刀，避免一次切太碎。
            Chunk victim = null;
            long bestRemain = 0;
            foreach (var kv in active)
            {
                Chunk c = kv.Value;
                if (c == null)
                    continue;
                long pos = Interlocked.Read(ref c.PositionRaw);
                long remain = c.End - (c.Start + pos) + 1;
                if (remain > bestRemain)
                {
                    bestRemain = remain;
                    victim = c;
                }
            }

            if (victim == null)
                return false;

            // 剩余太小就别切了：切片本身要发一次新的 Range 请求（重新建连 + 握手），
            // 剩余不足 2×TailRefillMinBytes 时切出来的两半都太小，纯亏。
            if (bestRemain < Options.TailRefillMinBytes * 2)
                return false;

            // ⚠️ 只在「确实有空闲 worker」时才补 —— 否则正常并发下载时每轮都切，
            //    会把分片切得极碎，每片都要重新握手，反而更慢（这是 YunX 注释里
            //    「块太小会产生海量 Range 请求 → 拖慢快连接」的同一个坑）。
            int live = Volatile.Read(ref _liveWorkers);
            // 🚨 这里**不能**再拿 Package.Chunks.Length 夹 target（2026-11-01 修）。
            //    原始片数恰恰是"末段片少"的那个数 —— 用它当上限，缺口永远算成 0：
            //    例如 9.5GB/16 并发起始有 128 片，末段只剩 3 片在跑，
            //    若 target 被夹成 3，则 live=3 >= target=3 → 直接 return false，一片都不补。
            //    这正是"末段只用极少线程"的核心成因之一。
            //    上限只受 MaxRealConcurrency 约束（与 workerCount 的算法保持一致）。
            int target = Options.ParallelCount;
            if (target < 1) target = 1;
            if (target > ChunkSplitter.MaxRealConcurrency)
                target = ChunkSplitter.MaxRealConcurrency;
            if (live >= target)
                return false;

            // ★ 关键：**按缺口数切**，而不是每次只切一刀。
            //
            // 一刀一刀切的话，每个 worker 发现队列空都要走一轮「加锁 → 找最大片 → 切一刀」，
            // 而 worker 之间是并发抢的 —— 16 路迅雷要切 15 刀才能填满，每刀都要重新握手，
            // 收尾那几秒全耗在建立连接上。实测这类"逐个补"在末段几乎补不上。
            //
            // 这里一次性把缺口（target - live）补满：从最大的片子开始切，
            // 每切一刀就多一个可领的分片，直到队列里的片数够所有空闲 worker 领。
            // 迅雷并发封顶 16，最多切 15 刀就满；夸克 256 并发时缺口虽大，
            // 但此时剩余数据通常已经不足（下面 minBytes 判断会自然收敛）。
            int deficit = target - live;
            if (deficit <= 0)
                return false;

            // ★★ 核心算法：把**所有活跃分片的剩余总量**按缺口数均分，而不是对单片二分。
            //
            // 为什么不能用二分（2026-11-01 实测踩到）：
            //   末段往往只剩 2~3 个大片在跑（例如 768KB、448KB）。二分一次 → 768 变成
            //   384+384，再切就要 384 < 2×256KB 门槛，切不动了 → 循环 break，
            //   总共只多出 1 个可领分片，14 个空闲 worker 依然没活干。
            //   诊断实测：539 次补片调用，每次都只切出 1 刀，末段连接数始终是 2~4。
            //
            // 正确做法（对齐 refs/YunX 的 ElasticAllocator「尾部收缩」）：
            //   算出剩余总量 remainTotal，均分成 deficit 份，每份 = remainTotal / deficit；
            //   只要每份 ≥ TailRefillMinBytes，就从最大的片子开始，按「份」切出来。
            //   这样 2 个大片也能被摊成 16 份，让全部 worker 并行冲完最后一段。
            //
            // 关键：**先算总量再决定切不切**，而不是"切一刀看还剩多少"。
            //
            // 🚨 2026-11-14：这里原来要**两遍**全量扫 active（一遍算 remainTotal、
            //    一遍算 maxRemain），而下面切片的 while 循环里**每一刀还要再扫一遍**
            //    找最大片。片数上千时一轮就是几十万次字典遍历，抢占监控每 2 秒跑一次。
            //    现在合并成一遍，顺带把候选列表缓存下来（按剩余量降序），
            //    后面切片只按缓存顺序走，不再反复扫表。
            long remainTotal = 0;
            long maxRemain = 0;
            var candidates = new List<Chunk>(active.Count);
            foreach (var kv in active)
            {
                Chunk c = kv.Value;
                if (c == null)
                    continue;
                long rem = RemainingOf(c);
                if (rem <= 0)
                    continue;
                remainTotal += rem;
                if (rem > maxRemain)
                    maxRemain = rem;
                candidates.Add(c);
            }

            if (remainTotal <= 0 || maxRemain <= 0)
                return false;

            // 按剩余量从大到小排：先从最大的片开始切，小片留到最后。
            candidates.Sort((a, b) => RemainingOf(b).CompareTo(RemainingOf(a)));

            // ★★★ 每份大小用 DownloadSizing.TailShrink 算，基准是**剩余总量**，不是单片最大量。
            //
            // 🚨 2026-11-14 修正：原来是 sliceBytes = maxRemain / slicesWanted，
            //    只看「单片最大剩余」，完全不看总剩余量。后果是两种极端：
            //      · 66MB 全在一个 2MB 片之外（真实末段）→ 算出 256KB，片数上限 264，
            //        1024 路里 760 个 worker 空转 → 尾部只剩 264 × 单连接速度；
            //      · 1.1GB 散在 50 个 22MB 片上 → 算出 64KB，变成 17000 个 Range 请求 + 握手。
            //
            //    TailShrink(remaining, workers, baseSlice, minBytes) 语义（对齐 refs/YunX
            //    ElasticAllocator.take）：只有「剩余量 ≤ workers × baseSlice」才收缩成
            //    remaining/workers（夹在 [minBytes, baseSlice]），否则就用 baseSlice。
            //    ⇒ 剩余量足够时不会切碎，剩余量见底时才细分成「每个 worker 一份」。
            //
            // baseSlice 取自适应值（单连接 5 秒能下完的量，夹 [minBytes, 4MB]），
            // 取不到速度时退回 TailRefillMinBytes —— 不能让「还没测出速度」把块算成 0。
            // 🚨🚨 2026-11-21：末段的最小份从 64 KB 降到 16 KB。
            //
            // 末段的物理极限是「剩余字节 ÷ 最小分片」——剩 5 MB、最小 64 KB，
            // 最多只能切出 78 片，512 路里 434 个 worker 无事可做，
            // 于是速度塌成「78 × 单连接速度」。日志里「99.9% 时 83 KB/s」就是这条线。
            // 把最小份降到 16 KB 后同样 5 MB 能铺开 312 片，末段能真正跑满并发。
            //
            // 代价是每个小片都要发一次 Range 请求（h2 下只是新开一条流，不握手），
            // 而末段本来就没别的活可干，用这点请求成本换并发是值的。
            // 只在剩余 ≤ 32 MB 时生效 —— 更大的剩余量用 64 KB 更划算，别把中间段切碎。
            long effMinBytes = Options.TailRefillMinBytes;
            if (remainTotal <= 32L * 1024 * 1024 && effMinBytes > 16L * 1024)
                effMinBytes = 16L * 1024;

            long baseSlice = AdaptiveTailSliceBytes();
            if (baseSlice < effMinBytes)
                baseSlice = effMinBytes;

            long sliceBytes = GeZi.Core.Support.DownloadSizing.TailShrink(remainTotal, target, baseSlice, effMinBytes);
            if (sliceBytes <= 0)
                sliceBytes = effMinBytes;

            // 按「份」切：从剩余量最大的片开始，每片切出 sliceBytes 一段塞回队列。
            //
            // 🚨 2026-11-14 修两个问题：
            //   ① 原来 while 循环里**每一刀都要重新全量扫一遍 active** 找最大片
            //      （片数上千时一轮就是几十万次字典遍历，而抢占监控每 2 秒跑一次）；
            //      现在直接用循环外排好序的 candidates，一刀都不再扫表。
            //   ② 原来「切不动最大片」就 break 整体退出 —— 可 TrySplitChunkTail 失败
            //      未必是因为它太小（可能是保存快照期间暂停切分），
            //      第二、第三个大片明明能切却被一起放弃，填满 worker 白等十几轮。
            //      现在只有「剩余量真的不够」才收工，切失败就换下一个继续。
            int produced = 0;
            int budget = deficit < target ? deficit : target;
            foreach (Chunk c in candidates)
            {
                if (produced >= budget)
                    break;

                // candidates 已按剩余量降序：这个不够切，后面只会更小 → 真的收工。
                if (RemainingOf(c) < sliceBytes + effMinBytes)
                    break;

                // 从尾部切出 sliceBytes 一段（不是切一半）。切失败换下一个，不整体退出。
                if (TrySplitChunkTail(c, queue, sliceBytes))
                    produced++;
            }

            return produced > 0;
        }
    }

    /// <summary>
    /// 取一个分片「还没下到的字节数」（闭区间，正数才有意义）。
    ///
    /// <para>
    /// 用 <see cref="Interlocked.Read(ref long)"/> 读 <c>PositionRaw</c> 而不是读
    /// <c>Position</c> 属性 —— worker 线程在并发推进它，非原子读会取到撕裂值。
    /// </para>
    /// </summary>
    private static long RemainingOf(Chunk chunk)
    {
        if (chunk == null)
            return 0;
        long pos = Interlocked.Read(ref chunk.PositionRaw);
        long remain = chunk.End - (chunk.Start + pos) + 1;
        return remain > 0 ? remain : 0;
    }

    /// <summary>
    /// 从分片**尾部**切出指定大小的一段，作为新分片入队（末段补片专用）。
    ///
    /// <para>
    /// 与 <see cref="TrySplitChunk"/> 的区别：那个是**二分**（各占一半），
    /// 这个是**按固定份切尾巴** —— 末段需要把剩余数据摊成 N 份给 N 个 worker，
    /// 二分一次只能多出 1 个可领分片，填不满。
    /// </para>
    /// <para>
    /// 安全语义与二分完全一致：先改小原片的 End（让它尽快收尾），再入队尾巴，
    /// 两者写盘区间不重叠（原片 [Start, 新End]，尾巴 [新End+1, 旧End]）。
    /// </para>
    /// </summary>
    /// <param name="chunk">要切的原分片。</param>
    /// <param name="queue">新分片入队处。</param>
    /// <param name="tailBytes">要切出的尾巴大小（字节）。</param>
    private bool TrySplitChunkTail(Chunk chunk, ChunkQueue queue, long tailBytes)
    {
        // 保存快照期间不切分（方案 E）：切分是「下次再切也行」的优化，跳过一轮无感知。
        if (_chunkSplitPaused) return false;

        // 🚨🚨 2026-11-08 修「进度 100% 却还在下载、必须重启续传才完成」的真根因：
        //   之前在**锁外**读 Position/End，并发写该片的 worker 会在「读」与「改 End」
        //   之间推进 Position，造成「原片 Position 越过新 End（多算）+ 尾片从 0 开始（少算）」，
        //   一加一减总量碰巧 = 总长 → 进度 100%，但逐片看尾片没下满 → AllChunksDone 恒 false。
        //   现在所有读都挪进锁内，并用 ChunkSplitAccounting 把「原片已写但越过新 End」的
        //   字节转记到尾片，进度与完成判据永远同源。
        lock (_chunkTableLock)
        {
            long start = chunk.Start;
            long pos = Interlocked.Read(ref chunk.PositionRaw);
            long curEnd = chunk.End;

            long remain = curEnd - (start + pos) + 1;
            // 切完尾巴后，原片剩下的部分也得够看（至少还能跑一小段）。
            if (remain <= tailBytes)
                return false;

            long tailStart = curEnd - tailBytes + 1;
            long newEnd = tailStart - 1;

            // 对账：原片已写但越过新 End 的字节，转记到尾片（这些字节实际落在尾片区间）。
            long newPos, carried;
            GeZi.Core.Support.ChunkSplitAccounting.Reconcile(start, pos, newEnd, out newPos, out carried);

            chunk.End = newEnd;
            chunk.Position = newPos;   // 夹回新 Length，避免「Position 越过 End」虚高

            var tail = new Chunk(tailStart, curEnd)
            {
                Id = chunk.Id + "t_" + Guid.NewGuid().ToString("N").Substring(0, 6),
                MaxTryAgainOnFailover = chunk.MaxTryAgainOnFailover,
                Timeout = chunk.Timeout
            };
            tail.Position = carried;   // 尾片继承原片已写进它区间的字节，不多算也不少算

            queue.Enqueue(tail);
            _splitChunks[tail.Id] = tail;
            _logger?.LogDebug($"末段补片：分片 {chunk.Id} 切出尾部 {tail.Id}（{tailBytes} 字节，{tailStart}-{curEnd}，转记 {carried} 字节）");
        }
        return true;
    }

    /// <summary>
    /// 把一个分片的剩余区间切成两半，后半段作为新分片入队。
    /// 返回 false 表示剩余太小或切分失败。
    /// </summary>
    /// <param name="minBytes">
    /// 切分下限（切完每半至少要这么大）。
    /// 慢片抢占传 <see cref="DownloadConfiguration.PreemptMinBytes"/>（512KB，保守），
    /// 末段补片传 <see cref="DownloadConfiguration.TailRefillMinBytes"/>（256KB，可以更细）。
    /// 两者语义不同，**不能共用同一个值** —— 共用会让末段切不动（512KB 下限在收尾时太大），
    /// 或让正常并发期切得过碎（256KB 会让每片都重新握手）。
    /// </param>
    private bool TrySplitChunk(Chunk chunk, ChunkQueue queue, CancellationToken cancel, long minBytes)
    {
        // 保存快照期间不切分（方案 E）。
        if (_chunkSplitPaused) return false;

        // 🚨🚨 2026-11-08 修「进度 100% 却还在下载」：与 TrySplitChunkTail 同一个竞态
        //   —— 锁外读 Position、锁内改 End，worker 并发推进会漏算/多算。
        //   改成锁内读 + ChunkSplitAccounting 对账（原片超额字节转记到尾片）。
        lock (_chunkTableLock)
        {
            long start = chunk.Start;
            long pos = Interlocked.Read(ref chunk.PositionRaw);
            long curEnd = chunk.End;

            long remain = curEnd - (start + pos) + 1;
            if (remain < minBytes * 2)
                return false;   // 切完两半都太小，没意义

            long mid = start + pos + remain / 2 - 1;

            // 对账：原片已写但越过新 End 的字节，转记到尾片。
            long newPos, carried;
            GeZi.Core.Support.ChunkSplitAccounting.Reconcile(start, pos, mid, out newPos, out carried);

            chunk.End = mid;
            chunk.Position = newPos;

            var tail = new Chunk(mid + 1, curEnd)
            {
                Id = chunk.Id + "_" + Guid.NewGuid().ToString("N").Substring(0, 6),
                MaxTryAgainOnFailover = chunk.MaxTryAgainOnFailover,
                Timeout = chunk.Timeout
            };
            tail.Position = carried;

            queue.Enqueue(tail);
            _splitChunks[tail.Id] = tail;
            _logger?.LogDebug($"抢占分片 {chunk.Id}：在 {mid} 处切开，尾部 {tail.Id}（{curEnd - mid} 字节，转记 {carried} 字节）");
        }
        return true;
    }

    /// <summary>
    /// 与 <see cref="DownloadChunk"/> 相同，但**不占** <c>_parallelSemaphore</c> ——
    /// 队列模式下并发数由 worker 数量天然限制，再套信号量会死锁
    /// （worker 都在等信号量，队列里却没人在消费）。
    /// </summary>
    private async Task<Chunk> DownloadChunkNoSemaphore(Chunk chunk, Request request, PauseToken pause,
        CancellationTokenSource cancellationTokenSource)
    {
        ChunkDownloader chunkDownloader = new ChunkDownloader(chunk, Options, Package.Storage, _logger, Options.Transport);
        chunkDownloader.DownloadProgressChanged += OnChunkDownloadProgressChanged;

        cancellationTokenSource.Token.ThrowIfCancellationRequested();
        return await chunkDownloader.Download(request, pause, cancellationTokenSource.Token).ConfigureAwait(false);
    }

    private async Task SerialDownload(PauseToken pauseToken)
    {
        var tasks = GetChunksTasks(pauseToken);
        foreach (var task in tasks)
            await task.ConfigureAwait(false);
    }

    private IEnumerable<Task> GetChunksTasks(PauseToken pauseToken)
    {
        for (int i = 0; i < Package.Chunks.Length; i++)
        {
            var request = _requestInstances[i % _requestInstances.Count];
            yield return DownloadChunk(Package.Chunks[i], request, pauseToken, _globalCancellationTokenSource);
        }
    }

    private async Task<Chunk> DownloadChunk(Chunk chunk, Request request, PauseToken pause, CancellationTokenSource cancellationTokenSource)
    {
        ChunkDownloader chunkDownloader = new ChunkDownloader(chunk, Options, Package.Storage, _logger, Options.Transport);
        chunkDownloader.DownloadProgressChanged += OnChunkDownloadProgressChanged;
        await _parallelSemaphore.WaitAsync(cancellationTokenSource.Token).ConfigureAwait(false);
        try
        {
            cancellationTokenSource.Token.ThrowIfCancellationRequested();
            return await chunkDownloader.Download(request, pause, cancellationTokenSource.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            cancellationTokenSource.Token.ThrowIfCancellationRequested();
            cancellationTokenSource.Cancel(false);
            throw;
        }
        finally
        {
            _parallelSemaphore.Release();
        }
    }
}