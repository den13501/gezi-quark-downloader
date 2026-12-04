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

/// <summary>完成审计的结论。故意只有三档：证据不足时绝不判坏。</summary>
public enum CompletionAuditStatus
{
    /// <summary>信息不足，<b>什么都不判</b>（不是失败，也不是通过）。</summary>
    Unknown = 0,

    /// <summary>可证明「每一字节都交给过落盘层」。</summary>
    Complete = 1,

    /// <summary>可证明「有区域从来没被写过」。注意这是「没下完」，不是「文件损坏」。</summary>
    Incomplete = 2,
}

/// <summary>完成审计的输入（纯数据，不含任何落盘实现细节）。</summary>
public sealed class CompletionAuditInput
{
    /// <summary>计划写入的总字节数（= <c>Package.TotalFileSize</c>）。0 表示空文件。</summary>
    public long PlannedBytes { get; set; }

    /// <summary>磁盘上文件的实际长度；-1 表示未知（不参与判定）。</summary>
    public long ActualFileLength { get; set; } = -1;

    /// <summary>落盘层是否提供了覆盖账本。没有就返回「未知」，绝不猜。</summary>
    public bool CoverageAvailable { get; set; }

    /// <summary>账本条目溢出（记不全了）——此时任何结论都不可信。</summary>
    public bool CoverageOverflowed { get; set; }

    /// <summary>已写入区间（升序、互不重叠、互不相邻）。</summary>
    public IReadOnlyList<ByteRange> CoveredRanges { get; set; }

    /// <summary>
    /// 「不用重写也算数」的可信区间（续传时已完成的区域）。
    /// 缺了它，每次续传都会被判成「有大洞」—— 这是本判据唯一的误判来源。
    /// </summary>
    public IReadOnlyList<ByteRange> TrustedRanges { get; set; }
}

/// <summary>完成审计的结论与依据。</summary>
public sealed class CompletionAuditResult
{
    public CompletionAuditStatus Status { get; private set; }

    /// <summary>给日志/界面看的一句话结论。</summary>
    public string Reason { get; private set; } = "";

    /// <summary>是否找到了「从来没被写过」的区域（仅 <see cref="CompletionAuditStatus.Incomplete"/> 时为 true）。</summary>
    public bool HasHole { get; private set; }

    public long FirstHoleStart { get; private set; } = -1;

    public long FirstHoleEnd { get; private set; } = -1;

    public long FirstHoleLength => HasHole ? FirstHoleEnd - FirstHoleStart + 1 : 0;

    public bool IsComplete => Status == CompletionAuditStatus.Complete;

    public bool IsIncomplete => Status == CompletionAuditStatus.Incomplete;

    internal static CompletionAuditResult Of(CompletionAuditStatus status, string reason)
    {
        return new CompletionAuditResult { Status = status, Reason = reason ?? "" };
    }

    internal static CompletionAuditResult Hole(long start, long end, string reason)
    {
        return new CompletionAuditResult
        {
            Status = CompletionAuditStatus.Incomplete,
            HasHole = true,
            FirstHoleStart = start,
            FirstHoleEnd = end,
            Reason = reason ?? "",
        };
    }

    public override string ToString()
    {
        return Status + (HasHole ? " 首个空洞 [" + FirstHoleStart + ", " + FirstHoleEnd + "]" : "")
               + "：" + Reason;
    }
}

/// <summary>
/// 下载完成时的<b>落盘覆盖审计</b> —— 「合并前重算分片哈希」在共写模式下没有对应阶段之后的替代判据。
///
/// <para><b>它替代了什么</b>：原方案想靠「合并前逐个分片重算哈希」证明每一片都对。
/// 共写模式没有合并阶段（数据直接随机写进最终文件），而且分片与文件区域并不一一对应
/// （抢占会把一片切成两片、重试会重写同一段），所以「逐片重算」在这里既没有落点，
/// 也会因为重复覆盖而给出假阳性。能替代它的最低风险判据是<b>按区间而不是按分片</b>：
/// 落盘层收到过的写入区间求并集后，必须完整覆盖 [0, 计划长度)。</para>
///
/// <para><b>判定顺序（顺序即策略）</b>：</para>
/// <list type="number">
/// <item>计划长度为 0 → 空文件，结论 <see cref="CompletionAuditStatus.Complete"/>（无事可做）。</item>
/// <item>
/// 实际文件长度 <b>短于</b>计划长度 → <see cref="CompletionAuditStatus.Incomplete"/>。
/// 只判「短」不判「长」：共写会预分配、顺序写会为 moov 预分配，文件比计划长是正常形态；
/// 而比计划短一定是没写完。
/// </item>
/// <item>没有账本 → <see cref="CompletionAuditStatus.Unknown"/>。</item>
/// <item>账本溢出 → <see cref="CompletionAuditStatus.Unknown"/>（记不全 ≠ 没写）。</item>
/// <item>并集 ∪ 可信区间仍未覆盖 [0, 计划长度) → <see cref="CompletionAuditStatus.Incomplete"/>，报出首个空洞。</item>
/// <item>否则 <see cref="CompletionAuditStatus.Complete"/>。</item>
/// </list>
///
/// <para>
/// ⚠️ 这是<b>纯函数</b>：同样的输入永远得到同样的结论，不碰磁盘、不碰时间。
/// 上层拿到 <see cref="CompletionAuditStatus.Incomplete"/> 时应当按「没下完」处理
/// （重试/续传/重取链），而不是直接告诉用户「文件损坏」—— 损坏与否只有内容哈希能说。
/// </para>
/// </summary>
public static class CompletionAudit
{
    public static CompletionAuditResult Evaluate(CompletionAuditInput input)
    {
        if (input == null)
        {
            return CompletionAuditResult.Of(CompletionAuditStatus.Unknown, "没有审计输入");
        }

        if (input.PlannedBytes < 0)
        {
            return CompletionAuditResult.Of(CompletionAuditStatus.Unknown,
                "计划长度非法：" + input.PlannedBytes);
        }

        if (input.PlannedBytes == 0)
        {
            return CompletionAuditResult.Of(CompletionAuditStatus.Complete, "空文件，无需写入");
        }

        // ① 长度只判「短」。比计划长是预分配的常态，不是问题。
        if (input.ActualFileLength >= 0 && input.ActualFileLength < input.PlannedBytes)
        {
            return CompletionAuditResult.Of(CompletionAuditStatus.Incomplete,
                string.Format("文件比计划短（实际 {0} 字节，计划 {1} 字节）",
                    input.ActualFileLength, input.PlannedBytes));
        }

        if (!input.CoverageAvailable)
        {
            return CompletionAuditResult.Of(CompletionAuditStatus.Unknown,
                "落盘层没有提供写入账本，无法核对覆盖范围");
        }

        if (input.CoverageOverflowed)
        {
            return CompletionAuditResult.Of(CompletionAuditStatus.Unknown,
                "写入账本条目溢出（区间过多），放弃精确判定");
        }

        // ② 并集 ∪ 可信区间，找第一个没被覆盖的偏移。
        long holeStart;
        long holeEnd;
        if (TryFindFirstHole(input.PlannedBytes, input.CoveredRanges, input.TrustedRanges,
                out holeStart, out holeEnd))
        {
            return CompletionAuditResult.Hole(holeStart, holeEnd,
                string.Format("有 {0} 字节从未被写入：[{1}, {2}]", holeEnd - holeStart + 1, holeStart, holeEnd));
        }

        return CompletionAuditResult.Of(CompletionAuditStatus.Complete,
            string.Format("已写入区间完整覆盖 [0, {0})", input.PlannedBytes));
    }

    /// <summary>
    /// 在 [0, planned) 里找第一个既不在 <paramref name="covered"/> 也不在
    /// <paramref name="trusted"/> 里的偏移。两份区间的输入都假定「升序、互不重叠」，
    /// 合并时再夹取到 [0, planned) 并顺手容错（乱序/重叠也不会抛）。
    /// </summary>
    public static bool TryFindFirstHole(long planned, IReadOnlyList<ByteRange> covered,
        IReadOnlyList<ByteRange> trusted, out long holeStart, out long holeEnd)
    {
        holeStart = -1;
        holeEnd = -1;

        if (planned <= 0)
        {
            return false;
        }

        var merged = new List<ByteRange>(
            (covered?.Count ?? 0) + (trusted?.Count ?? 0));
        AppendClamped(merged, covered, planned);
        AppendClamped(merged, trusted, planned);
        merged.Sort(CompareByStart);

        long cursor = 0;
        foreach (ByteRange range in merged)
        {
            if (range.End < cursor)
            {
                continue;
            }

            if (range.Start > cursor)
            {
                holeStart = cursor;
                holeEnd = range.Start - 1;
                return true;
            }

            cursor = range.End + 1;
            if (cursor >= planned)
            {
                return false;
            }
        }

        if (cursor < planned)
        {
            holeStart = cursor;
            holeEnd = planned - 1;
            return true;
        }

        return false;
    }

    private static void AppendClamped(List<ByteRange> into, IReadOnlyList<ByteRange> ranges, long planned)
    {
        if (ranges == null)
        {
            return;
        }

        foreach (ByteRange range in ranges)
        {
            long start = range.Start < 0 ? 0 : range.Start;
            long end = range.End > planned - 1 ? planned - 1 : range.End;
            if (end >= start)
            {
                into.Add(new ByteRange(start, end));
            }
        }
    }

    private static int CompareByStart(ByteRange a, ByteRange b)
    {
        int cmp = a.Start.CompareTo(b.Start);
        return cmp != 0 ? cmp : a.End.CompareTo(b.End);
    }
}
