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

using System.Collections.Generic;
using GeZi.Core.Models;

namespace GeZi.Providers.Shared
{
    /// <summary>
    /// 「从一批取链结果里挑一条能用的」。
    ///
    /// <para>
    /// 2026-12-05 取链收敛 S4：这条判据原来在换链、续传、入队、单请求兜底里各写一遍
    /// （<c>links.FirstOrDefault(l =&gt; !string.IsNullOrEmpty(l.DownloadUrl))</c>），
    /// 共 6~7 处。写错一次的表现是「链取到了却判成没取到」，比取不到更难查。
    /// </para>
    ///
    /// <para>
    /// 🚨 返回的是**整个 DownloadLink**，不是只取 URL：哈希（Md5/Sha1/Sha256）与
    /// Size/StoredId 都挂在同一个对象上，只返回 string 会把它们丢掉（完成校验就只剩"未校验"）。
    /// 调用方要「只取 URL」时自己取 <c>?.DownloadUrl</c> —— 那是调用方的语义差异，不是这里的事。
    /// </para>
    /// </summary>
    public static class LinkPick
    {
        /// <summary>取第一个带非空 download_url 的链；集合为空或全不可用返回 null。</summary>
        public static DownloadLink FirstUsable(IEnumerable<DownloadLink> links)
        {
            if (links == null) return null;
            foreach (var l in links)
            {
                if (l != null && !string.IsNullOrEmpty(l.DownloadUrl))
                    return l;
            }
            return null;
        }
    }
}
