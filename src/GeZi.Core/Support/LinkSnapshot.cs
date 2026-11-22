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
using System.Text;

namespace GeZi.Core.Support
{
    /// <summary>
    /// 「上次下载用的那条直链 + 它需要的请求头」的快照，整体加密后随任务落盘。
    /// <para>
    /// 为什么要有它：续传时我们一律**重新取链**，可取链需要网盘接口可用 ——
    /// 断网、网盘维护、分享失效、账号被切换，任何一条都会让「已下 90% 的任务」
    /// 彻底动不了，明明直链和请求头当时就在手上。
    /// 存下来之后这些情况都能先用存量链把剩下的下完；链过期了引擎会如实报 403，
    /// 与「直接放弃」相比只是多一次机会（红线 14：永远不判死）。
    /// </para>
    /// <para>
    /// 🚨 存的是**请求头里的凭证**（Cookie 等），必须加密，绝不能明文落在 state.json 里。
    /// 这里直接用 <see cref="SecretProtector"/>（Windows 上是当前用户的 DPAPI）：
    /// 换用户/换机器解不开，解不开就当没有 —— 不影响正常取链那条路。
    /// </para>
    /// </summary>
    public static class LinkSnapshot
    {
        private const char Sep = '\n';

        /// <summary>打包并加密。URL 为空时返回空串（没有直链就没有快照的意义）。</summary>
        public static string Pack(string url, string cookie, string referer,
            string userAgent, string origin)
        {
            if (string.IsNullOrEmpty(url))
                return "";
            try
            {
                // 逐段 base64：段内不会出现分隔符，Cookie 里有分号换行都不怕。
                string plain = string.Join(Sep.ToString(), new[]
                {
                    Encode(url), Encode(cookie), Encode(referer), Encode(userAgent), Encode(origin),
                });
                return SecretProtector.Protect(plain) ?? "";
            }
            catch
            {
                // 打包失败绝不影响下载 —— 只是这一条没有兜底快照。
                return "";
            }
        }

        /// <summary>解密并解包。任何异常都返回 false（调用方当作「没有快照」）。</summary>
        public static bool TryUnpack(string stored, out string url, out string cookie,
            out string referer, out string userAgent, out string origin)
        {
            url = cookie = referer = userAgent = origin = "";
            if (string.IsNullOrEmpty(stored))
                return false;
            try
            {
                string plain = SecretProtector.Unprotect(stored);
                if (string.IsNullOrEmpty(plain))
                    return false;
                string[] parts = plain.Split(Sep);
                if (parts.Length < 5)
                    return false;
                url = Decode(parts[0]);
                cookie = Decode(parts[1]);
                referer = Decode(parts[2]);
                userAgent = Decode(parts[3]);
                origin = Decode(parts[4]);
                return !string.IsNullOrEmpty(url);
            }
            catch
            {
                return false;
            }
        }

        private static string Encode(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(s));
        }

        private static string Decode(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            try
            {
                return Encoding.UTF8.GetString(Convert.FromBase64String(s));
            }
            catch
            {
                return "";
            }
        }
    }
}
