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
using System.Text.RegularExpressions;

namespace GeZi.Core.Support
{
    /// <summary>
    /// 诊断包的**深度脱敏**（T48，2026-12-04）。
    ///
    /// <para>
    /// 和 <see cref="LogRedactor.Redact"/> 分开的原因：运行日志里的路径、盘符是排查证据，
    /// 不能抹；而诊断包是**要贴到 issue 里给外人看**的，路径里的用户名、目录名、
    /// 内网地址都属于可识别信息。两层各自独立，行为能分别断言。
    /// </para>
    ///
    /// <para>
    /// 🚨 硬约束：
    /// <list type="bullet">
    /// <item>纯函数、幂等；只替换命中片段，绝不吞整行。</item>
    /// <item>版本号不能被当成 IP：`4.4.5.0` / `10.0.0.1` 必须原样保留（首段 ≤ 10 直接跳过）。</item>
    /// <item>路径保留盘符与文件名（`E:\***\a.rar`）：盘符决定介质判定，文件名决定问题定位。</item>
    /// </list>
    /// </para>
    /// </summary>
    public static class PackRedactor
    {
        /// <summary>盘符路径：保留盘符，中间目录整体打码，只留文件名。</summary>
        private static readonly Regex WindowsPath = new Regex(
            @"(?<![A-Za-z0-9])(?<drive>[A-Za-z]):\\(?:[^\\/:*?""<>|\r\n]+\\)+(?<file>[^\\/:*?""<>|\r\n]+)",
            RegexOptions.Compiled);

        /// <summary>UNC 路径：\\server\share\dir\file → \\***。</summary>
        private static readonly Regex UncPath = new Regex(
            @"\\\\[^\\/:*?""<>|\r\n]+(?:\\[^\\/:*?""<>|\r\n]+)+",
            RegexOptions.Compiled);

        /// <summary>邮箱：保留域名，本地部分打码。</summary>
        private static readonly Regex Email = new Regex(
            @"(?<![A-Za-z0-9._%+-])[A-Za-z0-9._%+-]{1,64}@(?<domain>[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)+)",
            RegexOptions.Compiled);

        /// <summary>中国大陆手机号（11 位，1 开头）。</summary>
        private static readonly Regex Phone = new Regex(
            @"(?<!\d)1[3-9]\d{9}(?!\d)",
            RegexOptions.Compiled);

        /// <summary>
        /// IPv4。⚠️ 首段必须 ≥ 11：版本号（4.4.5.0）与常见内网段（10.x）不会被误伤。
        /// </summary>
        private static readonly Regex Ipv4 = new Regex(
            @"(?<![\d.])(?:1[1-9]|[2-9]\d|1\d{2}|2[0-4]\d|25[0-5])\.\d{1,3}\.\d{1,3}\.\d{1,3}(?![\d.])",
            RegexOptions.Compiled);

        /// <summary>深度脱敏：先走通用脱敏，再抹路径中间层、邮箱、手机号、IPv4。</summary>
        public static string Redact(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;

            string s = LogRedactor.Redact(text);

            s = WindowsPath.Replace(s, m =>
                m.Groups["drive"].Value + @":\***\" + m.Groups["file"].Value);

            s = UncPath.Replace(s, @"\\***");

            s = Email.Replace(s, m => "***@" + m.Groups["domain"].Value);

            s = Phone.Replace(s, "1**********");

            s = Ipv4.Replace(s, "***.***.***.***");

            return s;
        }
    }
}
