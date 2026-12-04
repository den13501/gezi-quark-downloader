// GeZi - 鸽子下载器
// Copyright (C) 2026 Yi Yuan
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
// along with this program.  If not, see <https://www.gnu.org/licenses/>.

using System.Collections.Generic;

namespace GeZi.DownloadEngine.Validation;

/// <summary>
/// 一次哈希尝试的实测结果。
/// <para>
/// <see cref="Actual"/> 为 null 表示<b>没算出摘要</b>（文件被独占、读盘失败等），
/// 这与「算出来了但不相等」是两件完全不同的事，判定时必须分开 ——
/// 混为一谈会把「无法验证」写成「不一致」，进而污染上层的元数据不可信缓存。
/// </para>
/// </summary>
public sealed class HashProbe
{
    public string Algorithm { get; set; } = "";

    public string Expected { get; set; } = "";

    /// <summary>实际摘要；null = 计算失败（见 <see cref="Error"/>）。</summary>
    public string Actual { get; set; }

    /// <summary>计算失败的原因（仅 <see cref="Actual"/> 为 null 时有意义）。</summary>
    public string Error { get; set; } = "";

    public bool Computed => Actual != null;

    public bool Matched =>
        Computed && string.Equals(Actual, Expected, System.StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// 内容校验的<b>全部事实</b>（只描述观测到的结果，不含任何判定策略）。
/// 判定策略集中在 <see cref="VerifyDecision.Decide"/> 一个地方，
/// 这样「什么算通过、什么算未校验、什么算真不一致」就只有一份定义。
/// </summary>
public sealed class VerifyFacts
{
    /// <summary>待校验文件是否存在。</summary>
    public bool FileExists { get; set; } = true;

    /// <summary>文件实际长度；-1 表示读不到（未知）。</summary>
    public long ActualLength { get; set; } = -1;

    /// <summary>接口声明的期望长度；0 表示<b>未提供</b>（不参与判定）。</summary>
    public long ExpectedLength { get; set; }

    /// <summary>按可信度从高到低排好的哈希尝试结果。</summary>
    public List<HashProbe> Probes { get; set; } = new List<HashProbe>(3);
}

/// <summary>
/// 内容校验的<b>纯判定函数</b>。
///
/// <para><b>为什么必须收敛成一个纯函数</b>：</para>
/// <para>
/// 2026-11 之前，判定散落在 <c>IfRangeValidator.VerifyCore</c> 的 if-else 与
/// <c>DownloadService.VerifyContentAsync</c> 的分支里，两边各写一套「什么算通过」，
/// 于是出现了三类真实缺陷：
/// </para>
/// <list type="number">
/// <item>
/// <b>算不出摘要被当成不一致</b>：三个算法全部抛出异常时，原实现把它们拼进
/// <c>mismatches</c> 后返回 <c>Warn</c>（HashMismatch = true）。上层会拿这个「不一致」
/// 去跑网络抽样，抽样一致就把源文件记进「元数据不可信」缓存 ——
/// 于是一次临时的文件占用，变成该源文件永久跳过全量哈希。
/// </item>
/// <item>
/// <b>未校验冒充通过</b>：<c>Skip</c> 的 <c>Ok</c> 是 true，而 <c>Skipped</c> 标志
/// 从来没有被界面读过，用户看到的就是一条普普通通的「完成」。
/// </item>
/// <item>
/// <b>长度完全不参与判定</b>：哈希相符但文件被尾部追加过、或没有哈希时文件短一截，
/// 都不会被这里发现。
/// </item>
/// </list>
///
/// <para><b>判定顺序（顺序本身是判定的一部分）</b>：</para>
/// <list type="number">
/// <item>文件不存在 → <see cref="VerifyOutcome.Fail"/>（没有可校验的对象）。</item>
/// <item>
/// 期望长度已知且实际长度不符 → <see cref="VerifyOutcome.Fail"/>。
/// 长度不符是<b>硬事实</b>：多出来的字节或缺失的字节一定不是源文件内容。
/// 这里不会误判 —— 共写模式预分配后长度恒等于总长，顺序模式刷完盘长度也等于总长，
/// 只有真的没写完（或写完又被追加）才会走到这一条。
/// </item>
/// <item>任一算法匹配 → <see cref="VerifyOutcome.Pass"/>。</item>
/// <item>
/// 有哈希但全部没算出来（<b>一次比较都没发生过</b>）→
/// <see cref="VerifyOutcome.Skip"/>，绝不算「不一致」。
/// </item>
/// <item>算出来了但全部不等 → <see cref="VerifyOutcome.Warn"/>（交给上层抽样复核）。</item>
/// <item>接口压根没给哈希 → <see cref="VerifyOutcome.Skip"/>（未校验，不是通过）。</item>
/// </list>
/// </summary>
public static class VerifyDecision
{
    /// <summary>把观测事实翻译成唯一一份校验结论。</summary>
    public static VerifyOutcome Decide(VerifyFacts facts)
    {
        if (facts == null)
        {
            return VerifyOutcome.Fail("", "内容校验缺少观测数据");
        }

        if (!facts.FileExists)
        {
            return VerifyOutcome.Fail("", "待校验文件不存在");
        }

        // ① 长度是硬事实，先于哈希判断 —— 长度不对时连哈希都不用算。
        if (facts.ExpectedLength > 0 && facts.ActualLength >= 0
            && facts.ActualLength != facts.ExpectedLength)
        {
            return VerifyOutcome.Fail("长度",
                string.Format("文件长度不符（期望 {0} 字节，实际 {1} 字节），文件没有下载完整。请重新下载或续传。",
                    facts.ExpectedLength, facts.ActualLength));
        }

        List<HashProbe> probes = facts.Probes;
        int probeCount = probes?.Count ?? 0;

        if (probeCount == 0)
        {
            // 接口没给哈希：这是「未校验」，不是「通过」。上层据此显示未校验文案。
            return VerifyOutcome.Skip("未校验（接口未提供哈希）");
        }

        // ② 任一算法匹配即通过（夸克的 md5 元数据不可信，sha1/sha256 才是真的）。
        for (int i = 0; i < probeCount; i++)
        {
            HashProbe probe = probes[i];
            if (probe == null || !probe.Matched)
            {
                continue;
            }

            // 首选算法直接过 → 用默认文案；靠后面的算法救回来 → 把过程写清楚，便于排查。
            if (i == 0)
            {
                return VerifyOutcome.Pass(probe.Algorithm);
            }

            return VerifyOutcome.Pass(probe.Algorithm + "（多算法复核，其余算法不符）");
        }

        // ③ 一次比较都没发生（全部计算失败）→ 未校验。
        //    🚨 这是本函数存在的主要理由：原实现把「读取失败」写成「不一致」。
        bool anyCompared = false;
        var details = new List<string>(probeCount);
        foreach (HashProbe probe in probes)
        {
            if (probe == null)
            {
                continue;
            }

            if (probe.Computed)
            {
                anyCompared = true;
                details.Add(probe.Algorithm + " 不一致（期望 " + probe.Expected + "，实际 " + probe.Actual + "）");
            }
            else
            {
                details.Add(probe.Algorithm + " 计算失败：" + (probe.Error ?? ""));
            }
        }

        if (!anyCompared)
        {
            return VerifyOutcome.Skip("未校验（哈希无法计算：" + string.Join("；", details) + "）");
        }

        // ④ 真的算了、真的不等。仍然不直接判失败：网盘接口的哈希可能只是上传时的元数据
        //    （实测夸克就是这样），上层要用抽样逐字节复核来区分「元数据不可信」与「真损坏」。
        return VerifyOutcome.Warn(string.Join("；", details));
    }
}
