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
using System.Collections.Generic;

namespace GeZi.Core.Support
{
    /// <summary>
    /// 带冷却的直链轮换池（2026-11-22）。
    ///
    /// <para>
    /// 🚨 为什么要把原来「单向消费」的池改掉（用户实测假设）：
    /// 夸克给每条直链的配额看起来是**阶段性**的 —— 新签名/新连接一进来就快
    /// （日志实测：新任务 11 秒到 28.10 MB/s；第 6 次全断重连后 11 秒冲到 16.11 MB/s），
    /// 几秒到十几秒被你抽干之后被压到 9 KB/s 附近。而原来的池只会一路往前消费，
    /// 用过的链永远不再回头看 —— 等于把三条可轮换的资源当成三次一次性消耗。
    /// </para>
    /// <para>
    /// 现在的规则：
    /// · 换链时优先挑「已过冷却期、且距上次使用最久」的那条；
    /// · 三条都在冷却里才去取新链（池上限 6 条，超出淘汰最久没用的）；
    /// · 每条链用完并观察一段时间后结算平均速度：能回到掉速线以上的冷却期复原，
    ///   还是慢的翻倍（上限 3 分钟）—— 让池子自己学会哪条已经缓过来了。
    /// </para>
    /// <para>
    /// 这里只放纯逻辑（不碰网络、不读时钟），时间全部由调用方传进来，
    /// 所以自检能直接构造各种时序。
    /// </para>
    /// </summary>
    public sealed class LinkRotationPool
    {
        /// <summary>池里的一条直链及其使用记录。</summary>
        public sealed class Entry
        {
            public string Url { get; internal set; }

            /// <summary>最后一次被选中的时刻（调用方的 TickCount）。</summary>
            public long LastUsedTicks { get; internal set; }

            /// <summary>冷却截止时刻：早于它就不再选这条。</summary>
            public long CooldownUntilTicks { get; internal set; }

            /// <summary>当前冷却长度（毫秒），随「用完快不快」自适应。</summary>
            public int CooldownMs { get; internal set; }

            /// <summary>上一次使用结束时的平均速度（字节/秒）；0 = 还没结算过。</summary>
            public double LastAvgBps { get; internal set; }

            /// <summary>被选中过多少次。</summary>
            public int UseCount { get; internal set; }
        }

        private readonly List<Entry> _entries = new List<Entry>();
        private readonly object _gate = new object();

        /// <summary>池容量上限。超出后淘汰「最久没用」的那条。</summary>
        public int Capacity { get; set; } = 6;

        /// <summary>基础冷却时长（毫秒）。三次换链的间隔大致就是它。</summary>
        public int BaseCooldownMs { get; set; } = 30000;

        /// <summary>冷却上限（毫秒）。连续判「还是慢」时不会无限翻倍。</summary>
        public int MaxCooldownMs { get; set; } = 180000;

        public int Count
        {
            get { lock (_gate) return _entries.Count; }
        }

        /// <summary>放进一条链（已存在则忽略）。超出容量时淘汰最久没用的。</summary>
        public void Add(string url, long nowTicks)
        {
            if (string.IsNullOrEmpty(url)) return;
            lock (_gate)
            {
                foreach (Entry e in _entries)
                {
                    if (string.Equals(e.Url, url, StringComparison.Ordinal)) return;
                }

                _entries.Add(new Entry
                {
                    Url = url,
                    LastUsedTicks = 0,
                    CooldownUntilTicks = 0,
                    CooldownMs = BaseCooldownMs,
                    LastAvgBps = 0,
                });

                if (_entries.Count > Capacity && Capacity > 0)
                {
                    int victim = 0;
                    for (int i = 1; i < _entries.Count; i++)
                    {
                        if (_entries[i].LastUsedTicks < _entries[victim].LastUsedTicks) victim = i;
                    }
                    _entries.RemoveAt(victim);
                }
            }
        }

        /// <summary>
        /// 挑下一条：排除 <paramref name="excludeUrl"/>（当前正在用的那条），
        /// 在**已过冷却**的候选里取「最久没用」的。
        /// <para>三条都在冷却里时返回 null —— 调用方据此决定「取新链」还是「等一等」。</para>
        /// </summary>
        public Entry SelectNext(string excludeUrl, long nowTicks)
        {
            lock (_gate)
            {
                Entry best = null;
                foreach (Entry e in _entries)
                {
                    if (string.IsNullOrEmpty(e.Url)) continue;
                    if (!string.IsNullOrEmpty(excludeUrl)
                        && string.Equals(e.Url, excludeUrl, StringComparison.Ordinal)) continue;
                    if (nowTicks < e.CooldownUntilTicks) continue;
                    if (best == null || e.LastUsedTicks < best.LastUsedTicks) best = e;
                }
                return best;
            }
        }

        /// <summary>把某条链标记为「刚用过」，并开始它的冷却计时。</summary>
        public void MarkUsed(string url, long nowTicks)
        {
            if (string.IsNullOrEmpty(url)) return;
            lock (_gate)
            {
                foreach (Entry e in _entries)
                {
                    if (!string.Equals(e.Url, url, StringComparison.Ordinal)) continue;
                    e.LastUsedTicks = nowTicks;
                    e.CooldownUntilTicks = nowTicks + e.CooldownMs;
                    e.UseCount++;
                    return;
                }
            }
        }

        /// <summary>
        /// 结算某条链「用完这一轮」的成绩。
        /// <para>
        /// 平均速度达到 <paramref name="floorBps"/> → 说明它已缓过来，冷却期复原到基础值；
        /// 没达到 → 这条链路确实不行，冷却期翻倍（封顶 <see cref="MaxCooldownMs"/>）。
        /// 用**平均**而不是峰值：全断重连后新连接的初始速率必然冲高，峰值会永远判「有效」。
        /// </para>
        /// </summary>
        public void ReportResult(string url, double avgBps, double floorBps)
        {
            if (string.IsNullOrEmpty(url)) return;
            lock (_gate)
            {
                foreach (Entry e in _entries)
                {
                    if (!string.Equals(e.Url, url, StringComparison.Ordinal)) continue;
                    e.LastAvgBps = avgBps;
                    if (avgBps >= floorBps)
                    {
                        e.CooldownMs = BaseCooldownMs;
                    }
                    else
                    {
                        int next = e.CooldownMs * 2;
                        if (next > MaxCooldownMs) next = MaxCooldownMs;
                        e.CooldownMs = next;
                    }
                    return;
                }
            }
        }

        /// <summary>当前池内容的快照（日志用；返回的是拷贝，调用方随便读）。</summary>
        public List<Entry> Snapshot()
        {
            lock (_gate)
            {
                var copy = new List<Entry>(_entries.Count);
                foreach (Entry e in _entries)
                {
                    copy.Add(new Entry
                    {
                        Url = e.Url,
                        LastUsedTicks = e.LastUsedTicks,
                        CooldownUntilTicks = e.CooldownUntilTicks,
                        CooldownMs = e.CooldownMs,
                        LastAvgBps = e.LastAvgBps,
                        UseCount = e.UseCount,
                    });
                }
                return copy;
            }
        }
    }
}
