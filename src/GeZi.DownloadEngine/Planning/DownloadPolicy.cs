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

using System;
using GeZi.Core.Api;
using GeZi.Core.Support;

namespace GeZi.DownloadEngine.Planning
{
    /// <summary>
    /// 一次下载批次用到的**配置快照**（不可变）。
    ///
    /// <para>
    /// 🚨 为什么要有它：这几个判据（每网盘并发、档位天花板、全局限速、慢连接下限）
    /// 原来都直接读 <c>MainWindow._settings</c> —— 那是一个**可变**对象，18 个文件读、
    /// 10 个文件就地改。后果有两类，都已发生过：
    /// </para>
    /// <list type="bullet">
    /// <item>后台线程在 <c>ConfigureAwait(false)</c> 之后读它，可能读到「新并发 + 旧分片目录」
    /// 这种半更新组合；</item>
    /// <item>一批任务跑到一半用户改了设置，同一批里前后两条任务用两套值。</item>
    /// </list>
    ///
    /// <para>
    /// 快照只装**配置类**字段（只有设置页会改、下载中已被设置锁锁死）。
    /// 凭证/身份/冷却计数（<c>Cookie</c>/<c>Who</c>/<c>XunleiRefreshFailStreak</c> …）
    /// **绝对不能进快照**：它们在运行期被续期与切换轮换，快照会让请求 401、
    /// 让界面显示旧账号。这条边界写在这里，是为了后来人别顺手加字段。
    /// </para>
    ///
    /// <para>
    /// ⚠️ <see cref="PartsDirsKnown"/> 构造时**深拷贝**成数组：源字段是 <c>List&lt;string&gt;</c>，
    /// 直接存引用等于没做快照。
    /// </para>
    /// </summary>
    public sealed class DownloadPolicy
    {
        public readonly int Revision;
        public readonly int ConcurrentTasks;
        public readonly int SpeedTier;
        public readonly int ThreadsQuark;
        public readonly int ThreadsUc;
        public readonly int ThreadsAliyun;
        public readonly int ThreadsXunlei;
        public readonly int HddMaxConcurrency;
        public readonly int MaxTotalSpeedKb;
        public readonly int AltLinks;
        public readonly bool StrictVerify;
        public readonly bool AutoClean;
        public readonly string OutDir;
        public readonly string PartsRoot;
        private readonly string[] _partsDirsKnown;

        public DownloadPolicy(int revision, int concurrentTasks, int speedTier,
            int threadsQuark, int threadsUc, int threadsAliyun, int threadsXunlei,
            int hddMaxConcurrency, int maxTotalSpeedKb, int altLinks,
            bool strictVerify, bool autoClean, string outDir, string partsRoot,
            System.Collections.Generic.IEnumerable<string> partsDirsKnown)
        {
            Revision = revision;
            ConcurrentTasks = concurrentTasks;
            SpeedTier = speedTier;
            ThreadsQuark = threadsQuark;
            ThreadsUc = threadsUc;
            ThreadsAliyun = threadsAliyun;
            ThreadsXunlei = threadsXunlei;
            HddMaxConcurrency = hddMaxConcurrency;
            MaxTotalSpeedKb = maxTotalSpeedKb;
            AltLinks = altLinks;
            StrictVerify = strictVerify;
            AutoClean = autoClean;
            OutDir = outDir;
            PartsRoot = partsRoot;

            if (partsDirsKnown == null)
            {
                _partsDirsKnown = new string[0];
            }
            else
            {
                var list = new System.Collections.Generic.List<string>();
                foreach (string s in partsDirsKnown)
                {
                    if (!string.IsNullOrEmpty(s)) list.Add(s);
                }
                _partsDirsKnown = list.ToArray();
            }
        }

        /// <summary>历史分片目录（防御性拷成数组，调用方拿不到可变集合）。</summary>
        public string[] PartsDirsKnown
        {
            get { return _partsDirsKnown; }
        }

        /// <summary>这一批允许的并发天花板：档位上限与服务端硬上限取小。</summary>
        public int MaxParallelFor()
        {
            int tierCap = SpeedTier_Ceiling();
            int hard = ChunkSplitter.MaxRealConcurrency;
            return tierCap < hard ? tierCap : hard;
        }

        private int SpeedTier_Ceiling()
        {
            return GeZi.Core.Support.SpeedTier.Ceiling(SpeedTier);
        }

        /// <summary>某网盘的 per-pan 覆盖值；0 = 无覆盖（回落默认基准）。</summary>
        public int ThreadsOverrideFor(PanKind kind)
        {
            switch (kind)
            {
                case PanKind.Uc: return ThreadsUc;
                case PanKind.Aliyun: return ThreadsAliyun;
                case PanKind.Xunlei: return ThreadsXunlei;
                default: return ThreadsQuark;
            }
        }

        /// <summary>
        /// 某网盘的**默认**并发（不看 per-pan 覆盖）：夸克 512 / UC 256 / 阿里 64 / 迅雷 16。
        /// <para>
        /// 依据是各家服务端实测拐点：夸克按连接限速、加连接线性有效；UC 单 IP 7~8 MB/s，
        /// 超 256 掉速；阿里单 IP 约 2.5~2.7 MB/s；迅雷单 IP 封 16 条，再多 503。
        /// 最后仍叠加档位天花板 <see cref="MaxParallelFor"/>。
        /// </para>
        /// </summary>
        public int DefaultThreadsFor(PanKind kind)
        {
            int want;
            switch (kind)
            {
                case PanKind.Uc: want = 256; break;
                case PanKind.Aliyun: want = 64; break;
                case PanKind.Xunlei: want = 16; break;
                default: want = 512; break; // 夸克
            }
            int cap = MaxParallelFor();
            if (cap > 0 && want > cap) return cap;
            return want;
        }

        /// <summary>某网盘**实际**可用的并发：覆盖值优先，否则走默认，都叠加上限。</summary>
        public int ThreadsFor(PanKind kind)
        {
            int want = ThreadsOverrideFor(kind);
            if (want <= 0) return DefaultThreadsFor(kind);

            int cap = MaxParallelFor();
            if (cap > 0 && want > cap) return cap;
            return want;
        }

        /// <summary>全场总速上限（字节/秒）。0 = 不限速（引擎把 &lt;=0 当无上限）。</summary>
        public long TotalSpeedCapBytes
        {
            get { return MaxTotalSpeedKb > 0 ? (long)MaxTotalSpeedKb * 1024L : 0L; }
        }

        /// <summary>
        /// 每网盘的「慢连接」绝对下限（字节/秒）。
        /// <para>
        /// 夸克 16 KB/s（按连接限速，单连接 40~80 KB/s）；UC 与阿里 8 KB/s
        /// （UC 单 IP 总带宽 7~8 MB/s、阿里 2.5~2.7 MB/s，16 KB/s 会把全部连接判成慢，
        /// 触发重连风暴）；迅雷 16 KB/s（并发封 16，单连接 60~800 KB/s）。
        /// 真正生效的阈值 = max(本值, 平均单连接速度 × 0.5)。
        /// </para>
        /// </summary>
        public static long SlowFloorFor(PanKind kind)
        {
            switch (kind)
            {
                case PanKind.Uc:
                    return 8L * 1024;
                case PanKind.Aliyun:
                    return 8L * 1024;
                case PanKind.Xunlei:
                    return 16L * 1024;
                default:
                    return 16L * 1024;   // 夸克
            }
        }
    }
}
