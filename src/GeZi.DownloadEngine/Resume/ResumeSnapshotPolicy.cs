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

namespace GeZi.DownloadEngine.Resume;

/// <summary>
/// 续传快照的「保存时刻」判据（2026-12-04，T10 第二关）。
///
/// <para>
/// 🚨 为什么要单独抽出来：续传快照记录的是 <c>Chunk.Position</c>，而它的语义是
/// 「已经交给落盘层的字节数」——<b>不等于</b>「已经写进文件的字节数」。
/// 共写模式（<c>SharedFileStorage</c> → <c>ConcurrentStream</c>）里 <c>WriteAsync</c>
/// 只是把包塞进写队列就返回，真正落盘由 Watcher 线程异步完成。若在刷盘之前就把
/// Position 记进快照，下次启动会跳过一段「记录说下了、文件其实没写」的区间，
/// 产出「长度对、内容坏」的文件。两条规则因此必须固定下来：
/// </para>
/// <list type="number">
/// <item><b>先拍位置，再刷盘</b>：只有拍摄时刻已经入队的字节，才能被随后的
///   FlushAsync 保证落盘（顺序写没有这个问题，它有连续前缀可裁）。</item>
/// <item><b>暂停期间不做周期保存</b>：暂停会刹住写盘闸门，FlushAsync 直接返回，
///   此刻 Position 里含「已入队、未落盘」的字节；暂停期间又没有新数据，
///   保留上一份快照即可。</item>
/// </list>
///
/// <para>
/// 这里的两个函数做成纯函数，是为了让自检能直接钉死语义，而不必启动真实下载。
/// </para>
/// </summary>
public static class ResumeSnapshotPolicy
{
    /// <summary>
    /// 这一轮是否应该写快照。
    /// </summary>
    /// <param name="paused">当前是否处于暂停（暂停时写盘闸门关闭，刷盘是空操作）。</param>
    /// <param name="finalSave">
    /// 是否是收尾保存（完成 / 取消 / 失败）。收尾路径会先 <c>Resume()</c> 再保存，
    /// 闸门是打开的，必须照常写。
    /// </param>
    public static bool ShouldSave(bool paused, bool finalSave)
    {
        return finalSave || !paused;
    }

    /// <summary>
    /// 把「拍摄时刻」的分片内偏移裁到「已确认落盘」的范围。
    ///
    /// <para>
    /// 口径：<c>position</c> 是分片内偏移；<c>flushed</c> 是落盘层报告的连续已刷盘
    /// <b>文件偏移</b>。分片起点对应的文件偏移是 <c>chunkStart - rangeLow</c>，
    /// 所以该分片能信任的长度 = <c>flushed - (chunkStart - rangeLow)</c>。
    /// </para>
    ///
    /// <para>
    /// <paramref name="flushed"/> &lt; 0 表示该落盘策略没有「连续前缀」概念（共写），
    /// 不做裁剪 —— 它的正确性由「先拍后刷」的时序保证。
    /// </para>
    /// </summary>
    public static long ClampToFlushed(long position, long chunkStart, long rangeLow, long flushed)
    {
        if (position < 0)
        {
            position = 0;
        }

        if (flushed < 0)
        {
            return position;
        }

        long allowed = flushed + rangeLow - chunkStart;
        if (allowed < 0)
        {
            allowed = 0;
        }

        return position > allowed ? allowed : position;
    }
}
