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
    }
}
