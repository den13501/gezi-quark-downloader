// GeZi —— 多网盘下载器 (Multi-cloud downloader)
// Copyright (C) 2026  Yi Yuan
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

namespace GeZi.DownloadEngine.Resume
{
    /// <summary>
    /// 「资源标识（ETag / Last-Modified）这一关该不该放行」的唯一判据。
    /// <para>
    /// 🚨 2026-11-22 修「换链后进度倒退」：<c>FusionDownloader</c> 每换一次直链都会
    /// 重新 <c>new DownloadService()</c> 再下，新实例会重新探测资源标识并重读续传状态。
    /// 而换链拿到的往往是**另一个 CDN 节点的新签名地址** —— ETag 跟着变是常态，
    /// 原来「标识变了就清空续传状态」的判据把这种情况当成「换了另一个文件」，
    /// 于是每次换链都把已下进度删掉从头来，用户看到的就是「越换链越倒退」。
    /// </para>
    /// <para>
    /// 正确的关系是：资源标识只能**证明相同**，不能单独**证明不同** ——
    /// 后者要靠本地源文件指纹（总长|网盘|fid，来自任务定义、与网络无关）。
    /// 只有指纹也说不一致时，才允许丢弃旧状态。
    /// </para>
    /// </summary>
    public static class ResumeGuard
    {
        /// <summary>
        /// 这次探测到的资源标识，还能不能沿用旧续传状态。
        /// </summary>
        /// <param name="oldValidator">续传记录里存的标识（可能为空 = 老记录）。</param>
        /// <param name="nowValidator">本次探测到的标识（可能为空 = 探测失败/CDN 不回）。</param>
        /// <param name="oldSourceKey">续传记录里的源文件指纹。</param>
        /// <param name="nowSourceKey">本次任务的源文件指纹。</param>
        /// <returns>true = 保留旧状态接着续；false = 这不是同一个文件，丢弃。</returns>
        public static bool ValidatorUsable(string oldValidator, string nowValidator,
            string oldSourceKey, string nowSourceKey)
        {
            bool hasOld = !string.IsNullOrEmpty(oldValidator);
            bool hasNow = !string.IsNullOrEmpty(nowValidator);

            // 老记录没有标识 → 向后兼容，放行（后面还有指纹与总长两道）
            if (!hasOld) return true;

            // 两边都有且完全一致 → 铁证，放行
            if (hasNow && string.Equals(oldValidator, nowValidator, StringComparison.Ordinal))
                return true;

            // 到这里是两种情况：
            //   ① 本次没探测到标识（CDN 不回 / OpenSSL 桥 / 探测超时）；
            //   ② 探测到了但与旧的不同（换链换节点最常见）。
            // 都不能单独判死 —— 交给本地源文件指纹裁决。
            return SourceKeyRule.Same(oldSourceKey, nowSourceKey);
        }

        /// <summary>续传安全余量的下限（字节）。</summary>
        public const long MinResumeSafetyMargin = 64L * 1024;

        /// <summary>安全余量向下对齐的粒度（字节）。</summary>
        private const long ResumeMarginAlign = 4L * 1024;

        /// <summary>
        /// 崩溃续传时每个「下了半截」的分片该回退多少字节（纯判据，便于自检）。
        /// <para>
        /// 🚨 2026-12-03（P3-11）：<c>.geziresume</c> 记的是**已交给写队列**的字节，
        /// 而写队列是全局一个、崩溃时最多还有一整批（默认 16 MB，机械盘 64 MB）没落盘。
        /// 只退 64 KB 时，恢复后会跳过这段没写进磁盘的区域 → 文件留空洞，
        /// 而快速校验只看分片覆盖 + 长度，看不出来。
        /// </para>
        /// <para>
        /// 但这批未落盘数据是**当时所有在飞分片共同分摊**的，所以按「有进度的分片数」摊，
        /// 而不是每片都退一整批 —— 否则 100 个半片 × 16 MB 会白下 1.6 GB。
        /// 结果保证不小于 64 KB、且 4 KB 对齐（落盘层按 4 KB 处理）。
        /// </para>
        /// </summary>
        /// <param name="batchBytes">写合并批的字节上限；≤0 表示默认 16 MB。</param>
        /// <param name="partialChunks">有进度但未下完的分片数。</param>
        public static long ResumeSafetyMargin(long batchBytes, int partialChunks)
        {
            if (batchBytes <= 0) batchBytes = 16L * 1024 * 1024;
            if (batchBytes < MinResumeSafetyMargin) batchBytes = MinResumeSafetyMargin;

            long margin = partialChunks > 1 ? batchBytes / partialChunks : batchBytes;
            if (margin < MinResumeSafetyMargin) margin = MinResumeSafetyMargin;

            return margin - margin % ResumeMarginAlign;
        }

        /// <summary>
        /// 续传位图与数据文件是否对得上：文件存在，且长度盖住位图里所有**已落盘**的字节。
        /// <para>
        /// 🚨 2026-12-03（T10）：位图可信 ≠ 数据还在。用户删掉目标文件、清理磁盘、
        /// 或拿一个同名空文件顶上去，<c>.geziresume</c> 却还留在盘上 ——
        /// 这时分片表全是「已完成」，下载会瞬间"成功"，随后长度核对失败。
        /// 用户看到的是「下载完了但文件坏的」，再点一次结局一样。
        /// </para>
        /// <para>
        /// 判据取「每片 <c>Start + Position</c> 的最大值」，而不是文件总长：
        /// 共写模式按偏移原地写，文件长度必然涨到已写的右端，
        /// 所以「长度 &lt; 已下字节」只可能是文件被删/被截断，不可能是正常写入的中间态。
        /// 未预分配时文件长度本来就可能小于总长，因此不能拿总长当门槛。
        /// </para>
        /// </summary>
        /// <param name="state">读出来的续传状态。</param>
        /// <param name="path">目标数据文件的路径。</param>
        /// <param name="needed">位图要求磁盘上至少有的字节数；0 表示位图里没有已完成的进度。</param>
        /// <param name="actual">数据文件当前长度；-1 表示文件不存在。</param>
        /// <returns>true = 可以接着续；false = 位图与磁盘脱节，应作废重下。</returns>
        public static bool DataFileMatchesResume(ResumeState state, string path,
            out long needed, out long actual)
        {
            needed = 0;
            actual = -1;

            if (state?.Chunks == null || state.Chunks.Length == 0 || string.IsNullOrEmpty(path))
            {
                return true;    // 没有进度可核对（或没有目标路径）：维持原有行为
            }

            foreach (ResumeChunk c in state.Chunks)
            {
                if (c == null || c.Position <= 0) continue;
                long end = c.Start + c.Position;
                if (end > needed) needed = end;
            }

            // 位图里一个字节都没下完 → 数据文件存不存在都不影响续传（下载自己会建）
            if (needed <= 0) return true;
            if (!System.IO.File.Exists(path)) return false;

            try
            {
                actual = new System.IO.FileInfo(path).Length;
            }
            catch
            {
                // 读不到长度（权限/被占用）时不擅自作废进度：交给后面真实的写入错误暴露。
                return true;
            }

            return actual >= needed;
        }
    }
}
