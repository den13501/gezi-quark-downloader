// GeZi —— 多网盘下载器 (Multi-cloud downloader)
// Copyright (C) 2026  Yi Yuan
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU Affero General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU Affero General Public License for more details.
// You should have received a copy of the GNU Affero General Public License
// along with this program.  If not, see <https://www.gnu.org/licenses/agpl-3.0>.

using System;
using System.Globalization;
using System.Text.RegularExpressions;
using GeZi.Core.Api;
using GeZi.Core.Models;
using GeZi.Core.Support;

namespace GeZi.Services
{
    /// <summary>
    /// 版本号（主.次.补 + 繁中修訂號），用于更新检查。
    /// 前三段对应上游版本；<see cref="Revision"/> 是繁體中文版自己的修訂號，
    /// 对应 tag 后缀 <c>-zh-Hant.N</c>（例如 <c>v2.3.1-zh-Hant.2</c>）与程序集版本的第 4 段
    /// （<c>2.3.1.2</c>）。只改繁中版、上游版本不变时，靠它让使用者收到更新提醒。
    /// 上游自己的发布（三段）修訂號视为 0。
    /// </summary>
    public sealed class UpdateVersion : IComparable<UpdateVersion>, IEquatable<UpdateVersion>
    {
        // 容許的 tag 後綴：-zh-Hant.N（大小寫不拘）。其他任何後綴都視為格式錯誤，避免誤報。
        private static readonly Regex ZhHantSuffix =
            new Regex(@"^(?<core>[0-9.]+)-zh-Hant\.(?<rev>[0-9]+)$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public int Major { get; private set; }
        public int Minor { get; private set; }
        public int Patch { get; private set; }

        /// <summary>繁中版修訂號（0 = 无）。</summary>
        public int Revision { get; private set; }

        public UpdateVersion(int major, int minor, int patch)
            : this(major, minor, patch, 0)
        {
        }

        public UpdateVersion(int major, int minor, int patch, int revision)
        {
            Major = major;
            Minor = minor;
            Patch = patch;
            Revision = revision;
        }

        /// <summary>
        /// 解析版本字符串，如 <c>2.2.0</c> / <c>v2.2.0</c> / <c>2.2.0.1</c> / <c>v2.3.1-zh-Hant.1</c>。
        /// </summary>
        /// <remarks>
        /// · 允许可选的 <c>v</c>/<c>V</c> 前缀；
        /// · 接受 1~4 段，第 4 段为繁中修訂號；缺的段按 0 补（<c>"2"</c> → 2.0.0）；
        /// · 允许 <c>-zh-Hant.N</c> 后缀（N 即修訂號），此时不可同时再写第 4 段；
        /// · 其他后缀（如 <c>-beta</c>）一律视为无法解析。
        /// </remarks>
        public static bool TryParse(string text, out UpdateVersion result)
        {
            result = null;
            if (string.IsNullOrWhiteSpace(text)) return false;

            string s = text.Trim();
            if (s[0] == 'v' || s[0] == 'V') s = s.Substring(1);
            if (s.Length == 0) return false;

            int suffixRevision = -1;
            var m = ZhHantSuffix.Match(s);
            if (m.Success)
            {
                if (!int.TryParse(m.Groups["rev"].Value, NumberStyles.None,
                        CultureInfo.InvariantCulture, out suffixRevision))
                    return false;
                s = m.Groups["core"].Value;
            }

            string[] parts = s.Split('.');
            if (parts.Length < 1 || parts.Length > 4) return false;
            // 後綴與第 4 段只能擇一，否則含意不明
            if (suffixRevision >= 0 && parts.Length > 3) return false;

            int[] nums = new int[4];
            for (int i = 0; i < parts.Length; i++)
            {
                int v;
                if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out v))
                    return false;
                nums[i] = v;
            }
            if (suffixRevision >= 0) nums[3] = suffixRevision;

            result = new UpdateVersion(nums[0], nums[1], nums[2], nums[3]);
            return true;
        }

        /// <summary>把 <see cref="Version"/>（程序集版本）转成版本号；第 4 段即繁中修訂號。</summary>
        public static UpdateVersion FromVersion(Version v)
        {
            if (v == null) return null;
            return new UpdateVersion(
                v.Major >= 0 ? v.Major : 0,
                v.Minor >= 0 ? v.Minor : 0,
                v.Build >= 0 ? v.Build : 0,
                v.Revision >= 0 ? v.Revision : 0);
        }

        /// <summary>主 &gt; 次 &gt; 补 &gt; 繁中修訂號，逐段比较数值大小。</summary>
        public int CompareTo(UpdateVersion other)
        {
            if (other == null) return 1;
            if (Major != other.Major) return Major > other.Major ? 1 : -1;
            if (Minor != other.Minor) return Minor > other.Minor ? 1 : -1;
            if (Patch != other.Patch) return Patch > other.Patch ? 1 : -1;
            if (Revision != other.Revision) return Revision > other.Revision ? 1 : -1;
            return 0;
        }

        public bool Equals(UpdateVersion other)
        {
            if (other == null) return false;
            return Major == other.Major && Minor == other.Minor
                && Patch == other.Patch && Revision == other.Revision;
        }

        public override bool Equals(object obj)
        {
            return Equals(obj as UpdateVersion);
        }

        public override int GetHashCode()
        {
            return (Major * 1000003) ^ (Minor * 10007) ^ (Patch * 101) ^ Revision;
        }

        /// <summary>修訂號为 0 时输出三段，否则输出四段（可被 <see cref="TryParse"/> 原样读回）。</summary>
        public override string ToString()
        {
            if (Revision == 0)
                return string.Format(CultureInfo.InvariantCulture, "{0}.{1}.{2}", Major, Minor, Patch);
            return string.Format(CultureInfo.InvariantCulture, "{0}.{1}.{2}.{3}",
                Major, Minor, Patch, Revision);
        }

        /// <summary>供介面顯示的版本字串（含 <c>-zh-Hant.N</c> 後綴，與 Release tag 一致）。</summary>
        public string ToDisplayString()
        {
            if (Revision <= 0)
                return string.Format(CultureInfo.InvariantCulture, "{0}.{1}.{2}", Major, Minor, Patch);
            return string.Format(CultureInfo.InvariantCulture, "{0}.{1}.{2}-zh-Hant.{3}",
                Major, Minor, Patch, Revision);
        }
    }
}
