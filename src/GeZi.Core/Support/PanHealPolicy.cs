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

using GeZi.Core.Api;

namespace GeZi.Core.Support
{
    /// <summary>
    /// 降速时该做什么动作（2026-11-22，用户原话「不同的网盘有不同策略」）。
    /// </summary>
    public enum SlowHealAction
    {
        /// <summary>
        /// 不换链：本网盘的限速来自**单台 CDN 主机**或**单 IP 总带宽**，
        /// 换一条链只是换签名，服务端配额一分不多 —— 换了纯属空转。
        /// </summary>
        None = 0,

        /// <summary>
        /// 热切换直链 + 让活跃分片重连：本网盘的多条直链可能落在**不同节点**，
        /// 换一条确实有机会换到给得多的那台。
        /// </summary>
        HotSwitchLink = 1,
    }

    /// <summary>
    /// 各网盘的「降速自愈」策略表。
    ///
    /// <para>
    /// 🚨 2026-11-22 为什么必须按网盘分开（用户实测 + 日志实证）：
    /// 原来四家共用一套「平滑速度跌破 5 MB/s 就换链」，结果对谁都不对 ——
    /// </para>
    /// <list type="bullet">
    /// <item><b>夸克</b>：一次取三条直链，日志里明写「分布在 1 个主机」——
    /// 换链只是换同一台 CDN 上的签名，服务端按主机限速，换哪条都一样。
    /// 实测 30 MB/s 掉到 4.4 MB/s 后换链，速度一动不动（14:38:30 那轮）。</item>
    /// <item><b>UC</b>：单 IP 总带宽 7~8 MB/s，换链换不掉 IP。</item>
    /// <item><b>阿里</b>：单 IP 约 2.5 MB/s 硬限速，同上。</item>
    /// <item><b>迅雷</b>：并发封 16，限流表现为 503；它的多链有机会换到别的节点，
    /// 换链是四家里唯一有意义的一家。</item>
    /// </list>
    ///
    /// <para>
    /// 与之配套的是阈值也要分开（<see cref="FloorBpsFor"/>）：迅雷峰值实测只有
    /// 0.6~1.5 MB/s，拿 5 MB/s 当「掉速线」它永远触发不了；阿里上限 2.5 MB/s 同理。
    /// </para>
    /// </summary>
    public static class PanHealPolicy
    {
        /// <summary>
        /// 这个网盘掉速时该做什么。
        /// </summary>
        public static SlowHealAction ActionFor(int panKind)
        {
            // 3 = Xunlei（见 GeZi.Core.Api.PanKind）
            return panKind == (int)PanKind.Xunlei ? SlowHealAction.HotSwitchLink : SlowHealAction.None;
        }

        /// <summary>
        /// 这个网盘「真的掉速了」的绝对下限（字节/秒）。
        ///
        /// <para>
        /// 依据是各家实测上限，不是拍脑袋：夸克能到 30 MB/s、UC 单 IP 7~8、
        /// 阿里 2.5 硬限、迅雷 16 路 0.6~1.5。阈值必须落在各家自己的量级里，
        /// 否则要么永远触发不了（迅雷用 5 MB/s 就是），要么正常波动就被判掉速。
        /// </para>
        /// </summary>
        public static double FloorBpsFor(int panKind)
        {
            switch (panKind)
            {
                case (int)PanKind.Xunlei: return 512 * 1024;      // 0.5 MB/s
                case (int)PanKind.Aliyun: return 1024 * 1024;     // 1 MB/s
                case (int)PanKind.Uc: return 2 * 1024 * 1024;     // 2 MB/s
                default: return 5 * 1024 * 1024;                  // 夸克 5 MB/s
            }
        }

        /// <summary>日志用：为什么这家不做换链（说明给用户看，避免以为程序卡了）。</summary>
        public static string ReasonFor(int panKind)
        {
            switch (panKind)
            {
                case (int)PanKind.Uc:
                    return "UC 是按 IP 总带宽限速的，换链换不掉 IP";
                case (int)PanKind.Aliyun:
                    return "阿里是按 IP 硬限速的，换链换不掉 IP";
                case (int)PanKind.Xunlei:
                    return "迅雷的多条直链可能落在不同节点";
                default:
                    return "夸克的多条直链都在同一台 CDN 主机上，换链只是换签名";
            }
        }
    }
}
