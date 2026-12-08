// GeZi 鸽子下载器 — 多网盘下载器
// Copyright (C) 2026  GeZi contributors
//
// 本程序是自由软件：你可以再分发和/或修改它，依据 GNU Affero 通用公共许可证
// 第 3 版（或更新版本）的条款，由自由软件基金会发布。
// 本程序基于「希望它有用」的目的分发，但不提供任何担保。
// 详见 <https://www.gnu.org/licenses/>。

using System;
using System.Collections.Generic;

namespace GeZi.DownloadEngine.Storage;

/// <summary>
/// 文件内的半开区间写成含端点的 [<see cref="Start"/>, <see cref="End"/>]。
/// 用含端点是因为整个引擎（<c>Chunk</c>、HTTP Content-Range）都按含端点表述。
/// </summary>
public readonly struct ByteRange
{
    public readonly long Start;

    /// <summary>结束偏移（<b>含</b>）。</summary>
    public readonly long End;

    public ByteRange(long start, long end)
    {
        Start = start;
        End = end;
    }

    public long Length => End >= Start ? End - Start + 1 : 0;

    public bool IsEmpty => End < Start;

    public override string ToString()
    {
        return "[" + Start + ", " + End + "]";
    }
}

/// <summary>
/// 「落盘层实际收到过写入」的<b>区间并集</b>账本。
///
/// <para><b>为什么需要它</b>（T45）：</para>
/// <para>
/// 共写模式没有「分片文件 + 合并」阶段，所以那句「合并前重算分片哈希」在这里没有落点。
/// 而共写又是唯一一种<b>「文件长度永远等于总长」</b>的落盘方式（预分配），
/// 于是「按长度判断下没下完」在共写里彻底失效 —— 这正是历史上「进度 100%、长度对、
/// 内容缺一截」能一路走到底的原因。
/// </para>
/// <para>
/// 能替代它的最低风险判据是：<b>把落盘层真正收到过的写入区间求并集，看它是否完整覆盖
/// [0, 计划长度)</b>。这个判据与分片计数器是<b>两个独立的真相来源</b>：
/// 分片计数器只说明 worker 认为自己读到了多少，账本说明数据真的交给了落盘层；
/// 只要中间有任何一段被吞掉（缓冲队列关闭、写入被丢弃、异常被 catch），
/// 两者就会分叉。
/// </para>
/// <para><b>为什么不会误判正常文件</b>：</para>
/// <list type="bullet">
/// <item>重复写、乱序写、重试重写同一段：并集把它们算成一段，不会重复计数，也不会因此判坏。</item>
/// <item>续传时「没有重写」的已完成区域：由调用方通过可信区间传入，同样不会判坏。</item>
/// <item>条目数超过上限（病态输入）：<see cref="Overflowed"/> 为 true，审计直接返回「未知」，
///       <b>绝不</b>把「记不全」当成「没写」。</item>
/// </list>
/// <para><b>它证明不了什么</b>：账本记录的是「已交给落盘层」而不是「已落到盘上」。
/// 落盘层内部的队列若在刷盘超时后丢包，账本看不出来 —— 那种情况由收尾的全量哈希兜底。
/// 所以这个判据是「必要不充分」，只能用来<b>发现</b>问题，不能用来担保文件正确。
/// </para>
/// </summary>
public sealed class ChunkWriteLedger
{
    /// <summary>
    /// 最多保留多少个不连续区间。正常下载的区间数 ≈ 同时在写的分片数（几十到几百），
    /// 16384 已经远超任何真实场景；超过说明输入病态，此时宁可放弃精确判定。
    /// 每条 16 字节，上限内存约 256 KB。
    /// </summary>
    public const int DefaultMaxSegments = 16384;

    private readonly object _gate = new object();
    private readonly List<ByteRange> _ranges = new List<ByteRange>(64);
    private readonly int _maxSegments;

    private long _coveredBytes;
    private long _recordedBytes;
    private bool _overflowed;

    public ChunkWriteLedger(int maxSegments = DefaultMaxSegments)
    {
        _maxSegments = maxSegments > 0 ? maxSegments : DefaultMaxSegments;
    }

    /// <summary>区间数超过上限，账本已不再精确（审计必须据此返回「未知」）。</summary>
    public bool Overflowed
    {
        get { lock (_gate) return _overflowed; }
    }

    /// <summary>去重后的覆盖字节数（同一段写十次只算一次）。</summary>
    public long CoveredBytes
    {
        get { lock (_gate) return _coveredBytes; }
    }

    /// <summary>累计被请求写入的字节数（含重复写，仅用于诊断对照）。</summary>
    public long RecordedBytes
    {
        get { lock (_gate) return _recordedBytes; }
    }

    /// <summary>
    /// 记一段写入。位置与长度按「文件内绝对偏移」理解（已扣除 RangeLow）。
    /// 非法输入（负偏移、非正长度）直接忽略 —— 账本只负责观测，不负责校验参数。
    /// </summary>
    public void Record(long position, long length)
    {
        if (length <= 0 || position < 0)
        {
            return;
        }

        lock (_gate)
        {
            _recordedBytes += length;

            if (_overflowed)
            {
                // 已经记不全了，继续记只会给出「看似精确」的错数据，直接放弃。
                return;
            }

            long start = position;
            long end = position + length - 1;

            // 二分找到第一个 Start > start 的位置
            int lo = 0;
            int hi = _ranges.Count - 1;
            int idx = _ranges.Count;
            while (lo <= hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                if (_ranges[mid].Start <= start) lo = mid + 1;
                else hi = mid - 1;
            }
            idx = lo;

            // 与前一个区间相邻/重叠 → 从它开始合并
            if (idx > 0 && _ranges[idx - 1].End + 1 >= start)
            {
                idx--;
                if (_ranges[idx].Start < start) start = _ranges[idx].Start;
                if (_ranges[idx].End > end) end = _ranges[idx].End;
                _coveredBytes -= _ranges[idx].Length;
                _ranges.RemoveAt(idx);
            }

            // 合并所有与 [start, end] 相邻/重叠的后继区间
            while (idx < _ranges.Count && _ranges[idx].Start <= end + 1)
            {
                if (_ranges[idx].End > end) end = _ranges[idx].End;
                _coveredBytes -= _ranges[idx].Length;
                _ranges.RemoveAt(idx);
            }

            if (_ranges.Count >= _maxSegments)
            {
                _overflowed = true;
                return;
            }

            _ranges.Insert(idx, new ByteRange(start, end));
            _coveredBytes += end - start + 1;
        }
    }

    /// <summary>取一份当前并集的快照（按起点升序、互不重叠、互不相邻）。</summary>
    public IReadOnlyList<ByteRange> Snapshot()
    {
        lock (_gate)
        {
            return _ranges.ToArray();
        }
    }

    /// <summary>清空账本（换目标文件 / 重开存储时用）。</summary>
    public void Reset()
    {
        lock (_gate)
        {
            _ranges.Clear();
            _coveredBytes = 0;
            _recordedBytes = 0;
            _overflowed = false;
        }
    }
}
