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
using System.Globalization;

namespace GeZi.Core.Support
{
    /// <summary>
    /// 直链质量评估。
    /// 同一个文件从不同官方入口取回的直链，CDN 节点、签名有效期、限速策略都可能不同，
    /// 质量差的表现为：下载中途容易 403/断流、单连接速度低。
    /// 这里用一个纯本地的启发式打分来排序候选项：
    /// 分数越高越优先使用。判据全部来自 URL 本身，不发额外请求、不触碰任何风控边界。
    /// <para>
    /// 2026-12-04（T70）：补上「剩余有效期」判据。
    /// 之前只看 URL 里**有没有** Expires 参数（+15），不看**还剩多久**——
    /// 一条还剩 30 秒的链和一条还剩 6 小时的链同分，于是长任务经常下载到一半 403。
    /// Expires 是明文 Unix 时间戳，本地就能算剩余量，这是最该用的判据。
    /// 同时新增 <see cref="HasAdequateLifetime"/>，给「入口 1 达标就收工」的快速路径加闸：
    /// 只要有一条链快过期，就不许提前收工，必须再问其余入口拿更耐用的链。
    /// </para>
    /// </summary>
    public static class LinkQuality
    {
        /// <summary>
        /// 低于这个剩余有效期（秒）的直链，长任务必然中途过期。
        /// 600 秒是「还能撑过一轮换链/重连」的下限，不是凭空的整数。
        /// </summary>
        public const int ShortLifetimeSeconds = 600;

        /// <summary>Expires 的合理区间：2000-01-01 ~ 2200-01-01，超出说明解析错了。</summary>
        private const long MinExpiresUnix = 946684800L;
        private const long MaxExpiresUnix = 7258118400L;

        /// <summary>过期时间的参数名，按命中优先级排列（OSS 风格在前）。</summary>
        private static readonly string[] ExpireKeys = { "Expires=", "expire=", "x-oss-expires=" };

        /// <summary>对一条直链打分。返回负值表示“不可用”。</summary>
        public static int Score(string url)
        {
            if (string.IsNullOrEmpty(url) || url.Length <= 20)
                return -1;

            int score = 0;

            // 1) 必须是 https：http 直链在多数网络下会被劫持或降速
            if (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                score += 100;

            // 2) 签名参数完整度：官方直链通常带 auth_key / 时间戳等，缺了就容易过期
            if (url.IndexOf("auth_key=", StringComparison.OrdinalIgnoreCase) >= 0) score += 30;
            if (url.IndexOf("Expires=", StringComparison.OrdinalIgnoreCase) >= 0) score += 15;
            if (url.IndexOf("Signature=", StringComparison.OrdinalIgnoreCase) >= 0) score += 15;

            // 3) 域名倾向：直连 CDN 域名通常比走跳转域名少一跳
            if (Contains(url, ".quark.cn")) score += 10;
            if (Contains(url, ".uc.cn")) score += 6;
            if (Contains(url, "cdn")) score += 5;

            // 4) 剩余有效期：这是「下载中途 403/断流」的直接原因
            long? rem = RemainingSeconds(url);
            if (rem.HasValue)
            {
                long r = rem.Value;
                if (r <= 0) score -= 300;                                  // 已过期：直接判负
                else if (r < ShortLifetimeSeconds) score -= 60;            // 快过期：只剩换链窗口
                else if (r < 3600) { }                                     // 1 小时内：不加不减
                else if (r < 21600) score += 15;                           // 1~6 小时
                else score += 25;                                          // 6 小时以上
            }

            // 5) 明显是占位/错误页的，直接判负
            if (Contains(url, "error") || Contains(url, "denied") || Contains(url, "forbidden"))
                score -= 200;

            // 6) 极短 URL 多半是跳转壳而非真实直链
            if (url.Length < 60) score -= 20;

            return score;
        }

        /// <summary>
        /// 解析直链里的过期时间（Unix 秒）。没有该参数或解析不出返回 null。
        /// 支持十进制（OSS V1 风格）、16 进制 8 位（部分 CDN）、毫秒时间戳。
        /// </summary>
        public static long? ExpiresUnix(string url)
        {
            if (string.IsNullOrEmpty(url))
                return null;

            foreach (var key in ExpireKeys)
            {
                int i = url.IndexOf(key, StringComparison.OrdinalIgnoreCase);
                if (i < 0)
                    continue;

                int start = i + key.Length;
                int end = start;
                while (end < url.Length && url[end] != '&' && url[end] != '#')
                    end++;
                if (end - start < 6)
                    continue;

                string raw = url.Substring(start, end - start);
                long v;
                bool ok = long.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out v);
                if (ok)
                {
                    if (v > 100000000000L)   // 13 位毫秒
                        v /= 1000;
                    ok = v >= MinExpiresUnix && v <= MaxExpiresUnix;
                }
                if (!ok)
                {
                    ok = long.TryParse(raw, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v)
                        && v >= MinExpiresUnix && v <= MaxExpiresUnix;
                }
                if (!ok)
                    continue;

                return v;
            }
            return null;
        }

        /// <summary>剩余有效秒数；URL 里没有过期时间返回 null（未知，按原逻辑处理）。</summary>
        public static long? RemainingSeconds(string url)
        {
            long? exp = ExpiresUnix(url);
            if (!exp.HasValue)
                return null;
            return exp.Value - DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        }

        /// <summary>
        /// 有效期是否够用：没有声明过期时间视为够用（保持原行为，不因为服务端没给参数就弃链）；
        /// 声明了但剩余不足 <see cref="ShortLifetimeSeconds"/> 则不够用。
        /// </summary>
        public static bool HasAdequateLifetime(string url)
        {
            long? rem = RemainingSeconds(url);
            return !rem.HasValue || rem.Value >= ShortLifetimeSeconds;
        }

        private static bool Contains(string haystack, string needle)
        {
            return haystack.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}
