using GeZi.DownloadEngine.Framework.Extensions.Logging;
using GeZi.DownloadEngine.Storage;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace GeZi.DownloadEngine.Framework;

public class DownloadPackage : IDisposable
{
    public bool IsSaving { get; set; }
    public bool IsSaveComplete { get; set; }
    public double SaveProgress { get; set; }
    public DownloadStatus Status { get; set; } = DownloadStatus.None;
    public string[] Urls { get; set; }
    public long TotalFileSize { get; set; }
    public string FileName { get; set; }
    public Chunk[] Chunks { get; set; }
    /// <summary>
    /// 抢占切出来的「尾巴分片」已下载的字节数。
    ///
    /// **为什么必须单独记**：<see cref="DownloadService.TrySplitChunk"/> 把原分片的
    /// <c>End</c> 改小、把后半段做成**新的 Chunk 对象**放进 <c>_splitChunks</c> 字典，
    /// 而 <see cref="Chunks"/> 数组里仍然是原来那个（已被缩短的）对象。
    /// 于是 <c>Sum(Chunks.Position)</c> 会**永久漏掉**所有尾巴分片的进度 ——
    /// 实测后果：79.mp4 下完后进度条停在 96.8%（60.96 / 62.96 MB），
    /// 差的 2 MB 正是被抢占切走的部分。
    /// </summary>
    public long ExtraReceivedBytes { get; set; }

    public long ReceivedBytesSize => (Chunks?.Sum(chunk => chunk.Position) ?? 0) + ExtraReceivedBytes;

    /// <summary>
    /// 「真实已落盘字节数」—— 用于进度显示、播放判据与完成判据。
    ///
    /// <para>
    /// 🚨🚨 2026-11-06 修「界面显示已下 20MB、文件却是 0KB」：
    /// <see cref="ReceivedBytesSize"/> 只是各分片对象里 <c>Position</c> 的累加
    /// （网络收到 + 交给落盘层就算数），跟磁盘上文件多长**完全无关**。
    /// 顺序写把数据收进内存重排窗口、等连续前缀到齐才刷盘，
    /// 一旦头部有缺口，两者可以差整个文件（实测 45MB 文件全程显示 0KB，
    /// 收尾 FlushAsync 才一口气跳到 45MB）。
    /// </para>
    /// <para>
    /// 顺序写用 <see cref="Storage"/>.Length（= 已连续刷盘偏移），共写保持原值 ——
    /// 共写预分配后文件长度恒等于总长，不能用它当进度，否则一开局就 100%。
    /// </para>
    /// </summary>
    public long EffectiveReceivedBytes
    {
        get
        {
            // 🚨 2026-11-22：顺序写原来返回 Storage.Length（已连续刷盘偏移），
            //   于是「进度」和「速度」是两把尺子：速度按网络算，进度按磁盘前缀算。
            //   512 路并发时头片要几十秒才完成，界面就会出现「8 MB/s 却只有 3.9%」，
            //   最后一次性跳到 100%（实测 117MB / 512 路）。
            //   现在统一用「已接收」当进度，与速度同源，也和 aria2（completedLength 含
            //   in-flight）、gopeed（各连接 Downloaded 累加）的口径一致。
            //   磁盘事实没有丢：完成判据仍然看 Storage.Length + 校验，播放判据看前缀，
            //   谁都不冒充谁（红线 13）。
            //   共写本来就是返回 ReceivedBytesSize，这一改对它零影响。
            return ReceivedBytesSize;
        }
    }

    /// <summary>
    /// 已连续写入磁盘的字节数（顺序写 = 可信任的前缀；共写 = 文件长度，预分配后恒为总长）。
    /// 供完成判据、播放判据与界面「已写入」使用，**不再参与进度百分比**。
    /// </summary>
    public long FlushedBytes
    {
        get
        {
            try
            {
                return Storage != null ? Storage.Length : ReceivedBytesSize;
            }
            catch
            {
                return ReceivedBytesSize;
            }
        }
    }

    /// <summary>
    /// 当前阶段说明（收尾/校验）。null = 正常下载阶段。见 <see cref="DownloadProgressChangedEventArgs.Phase"/>。
    /// </summary>
    public string Phase { get; set; }
    public bool IsSupportDownloadInRange { get; set; } = true;
    public bool InMemoryStream => string.IsNullOrWhiteSpace(FileName);
    /// <summary>
    /// 落盘策略实例。具体实现由 <see cref="BuildStorage"/> 按
    /// <see cref="DownloadConfiguration.StorageMode"/> 选择。
    /// </summary>
    public IChunkStorage Storage { get; set; }

    public void Clear()
    {
        if (Chunks != null)
        {
            foreach (Chunk chunk in Chunks)
                chunk.Clear();
        }
        Chunks = null;
    }

    /// <summary>
    /// 收尾刷盘 —— **必须 force**：即使处于暂停也要把已收下的数据真正落盘，
    /// 否则「暂停 → 取消下载」会丢掉最后一个窗口的数据。
    /// </summary>
    public async Task FlushAsync()
    {
        if (Storage?.CanWrite == true)
            await Storage.FlushAsync(force: true).ConfigureAwait(false);
    }

    [Obsolete("This method has been deprecated. Please use FlushAsync instead.")]
    public void Flush()
    {
        IChunkStorage storage = Storage;
        if (storage?.CanWrite == true)
        {
            // 🚨 2026-12-04（T12 死锁）：原来直接 <c>FlushAsync(force: true).Wait()</c>。
            //    FlushAsync 的实现若在 await 处捕获了调用方的 SynchronizationContext
            //    （WPF UI 线程），续体就要回 UI 线程才能跑完；而 UI 线程正卡在 Wait() 上
            //    → 死锁。IChunkStorage 是公开接口，不能假设所有实现都 ConfigureAwait(false)。
            //    放到没有任何同步上下文的线程池线程上执行，再同步取结果，
            //    既保留「同步刷盘完成才返回」的语义，又不会被调用方上下文卡住。
            Task.Run(() => storage.FlushAsync(force: true)).GetAwaiter().GetResult();
        }
    }

    public void Validate()
    {
        foreach (var chunk in Chunks)
        {
            if (chunk.IsValidPosition() == false)
            {
                var realLength = Storage?.Length ?? 0;
                if (realLength <= chunk.Position)
                {
                    chunk.Clear();
                }
            }

            if (!IsSupportDownloadInRange)
                chunk.Clear();
        }
    }

    /// <summary>
    /// 按落盘策略创建存储。
    /// </summary>
    /// <param name="reserveFileSize">仅共写模式使用：是否预分配成满尺寸。
    /// 顺序模式永远不预分配 —— 目标是「从 0 连续增长」，预分配会在尾部留下零填充的假长度，
    /// 让「看文件大小判断进度」和「边下边看」同时失效。</param>
    /// <param name="maxMemoryBufferBytes">仅共写模式使用：内存缓冲上限。</param>
    /// <param name="logger">日志。</param>
    /// <param name="mode">落盘策略；默认顺序。</param>
    /// <param name="sequentialWindowBytes">顺序模式的重排窗口；0 = 默认 32 MB。</param>
    /// <param name="preserveExisting">续传命中时为 true：保留目标文件已有内容。</param>
    /// <param name="preserveFromOffset">续传时「已可信的连续前缀」长度（第一个未完成分片的起点）。
    /// 传 -1 表示退回用文件长度。为什么不能直接用文件长度：续传表可能要求重下某些已完成区域
    /// （ApplyResume 的 64 KB 安全余量），文件里那段是旧数据，当成已刷盘会把重下的数据整段丢弃。</param>
    public void BuildStorage(bool reserveFileSize, long maxMemoryBufferBytes = 0, ILogger logger = null,
        StorageMode mode = StorageMode.Shared, long sequentialWindowBytes = 0,
        bool preserveExisting = false, long preserveFromOffset = -1,
        int batchMaxCount = 0, long batchMaxBytes = 0, bool fragmentMerge = false)
    {
        bool memory = string.IsNullOrWhiteSpace(FileName);

        if (mode == StorageMode.Shared)
        {
            Storage = memory
                ? new SharedFileStorage(maxMemoryBufferBytes, logger)
                : new SharedFileStorage(FileName, reserveFileSize ? TotalFileSize : 0, maxMemoryBufferBytes, logger,
                    batchMaxCount, batchMaxBytes);
        }
        else if (fragmentMerge && !memory && TotalFileSize > 0)
        {
            // 顺序模式（新实现，2026-11-22）：分片独立落盘 + 流式按序合并。
            // ⚠️ 总长未知（TotalFileSize == 0）时不走这条：没有总长就没有「最后一片」，
            //    片永远判不完整、合并永远不启动 —— 那种极少见的情况退回旧实现。
            // 每个临时片自己顺序追加、后台按序拼进目标文件 —— 没有重排窗口、没有背压、
            // 没有队头阻塞（详见 FragmentMergeStorage 的说明）。
            // preserveExisting / preserveFromOffset 的语义与旧实现完全一致：
            // 只信任「已合并的连续前缀」，其余作废重下。
            Storage = new FragmentMergeStorage(FileName, TotalFileSize, preserveExisting, preserveFromOffset);
        }
        else
        {
            // 顺序模式（旧实现，保留作回退）：内存重排窗口 + 严格按序追加。
            // preserveExisting 只在「续传命中」时为 true —— 那时必须保留已有内容。
            Storage = new SequentialFileStorage(
                FileName, TotalFileSize, sequentialWindowBytes, preserveExisting, preserveFromOffset);
        }
    }

    public void Dispose()
    {
        Clear();
        Storage?.Dispose();
    }
}