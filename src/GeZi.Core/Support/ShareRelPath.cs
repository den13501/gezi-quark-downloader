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

namespace GeZi.Core.Support
{
    /// <summary>
    /// 「文件在分享内的相对目录」切段。
    ///
    /// <para>
    /// 2026-12-05 从 <c>MainWindow.TryReResolveShareTokenAsync</c> 原样抽出：重解析时要从
    /// 进入目录沿这条路径**逐级下钻**找目标文件，路径写法在别处也会用到（缓存键、日志），
    /// 抽成纯函数才能钉住语义并断言。
    /// </para>
    ///
    /// <para>
    /// 🚨 语义必须与抽出前**逐字一致**：先 <c>Replace('/', '\\')</c> 再 <c>Trim('\\')</c>，
    /// 然后按反斜杠切并**丢掉空段**，但**不 trim 段内空格** —— 分享里的目录名可以带首尾空格，
    /// 顺手 trim 会让「带空格的目录」永远找不到。
    /// </para>
    /// </summary>
    public static class ShareRelPath
    {
        /// <summary>切出相对目录的各段；空/null/纯斜杠返回空数组。</summary>
        public static string[] Segments(string shareRelDir)
        {
            string rel = (shareRelDir ?? "").Replace('/', '\\').Trim('\\');
            if (rel.Length == 0)
                return new string[0];

            var segs = new List<string>();
            foreach (string seg in rel.Split('\\'))
            {
                if (seg.Length == 0)
                    continue;
                segs.Add(seg);
            }
            return segs.ToArray();
        }
    }
}
