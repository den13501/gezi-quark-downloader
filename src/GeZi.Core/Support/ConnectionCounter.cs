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
// along with this program.  If not, see <https://www.gnu.org/licenses/>.

using System;
using System.Threading;

namespace GeZi.Core.Support
{
    /// <summary>
    /// 连接计数器（2026-11-21 新增，**只读诊断**，不参与任何调度决策）。
    ///
    /// <para>
    /// 用户报「开高线程时全家网络都卡」时，诊断包原来只有「工作集 / 托管内存」，
    /// 看不出到底是<b>连接开得太多</b>、还是<b>连接在疯狂重建</b>。
    /// 这两件事对网络的影响完全不同：
    /// </para>
    /// <list type="bullet">
    /// <item><b>活跃连接数</b>高 = 同时在飞的 TCP 连接多，路由器的 NAT 表 / 带宽被占满 ——
    /// 这是「全家卡」的直接原因。</item>
    /// <item><b>每秒新建连接数</b>高 = 连接在反复重建（握手风暴），
    /// 即使活跃数不高也会把路由器打爆 —— 这是「慢但还活着」和「越换越慢」的分界。</item>
    /// </list>
    ///
    /// <para>
    /// ⚠️ 这里刻意不做任何限流或告警：计数只用于诊断包，行为完全不变。
    /// 所有计数都用 <see cref="Interlocked"/>，读写都是无锁的，开销可忽略。
    /// </para>
    /// </summary>
    public static class ConnectionCounter
    {
        private static int _active;
        private static long _totalOpened;
        private static long _windowStartTicks;
        private static int _windowOpened;

        /// <summary>当前活跃连接数（已打开、尚未释放）。</summary>
        public static int Active
        {
            get { return Volatile.Read(ref _active); }
        }

        /// <summary>进程启动以来累计打开的连接数。</summary>
        public static long TotalOpened
        {
            get { return Interlocked.Read(ref _totalOpened); }
        }

        /// <summary>最近一个滑动窗口内新建连接数（用于算每秒速率）。</summary>
        public static int WindowOpened
        {
            get { return Volatile.Read(ref _windowOpened); }
        }

        /// <summary>滑动窗口起点（UTC ticks）。</summary>
        public static long WindowStartTicks
        {
            get { return Interlocked.Read(ref _windowStartTicks); }
        }

        /// <summary>一条连接被打开时调用。</summary>
        public static void OnOpened()
        {
            Interlocked.Increment(ref _active);
            Interlocked.Increment(ref _totalOpened);
            Interlocked.Increment(ref _windowOpened);
            if (Interlocked.Read(ref _windowStartTicks) == 0)
            {
                Interlocked.CompareExchange(ref _windowStartTicks, DateTime.UtcNow.Ticks, 0);
            }
        }

        /// <summary>一条连接被释放时调用。重复调用不会把活跃数打成负数。</summary>
        public static void OnClosed()
        {
            int after = Interlocked.Decrement(ref _active);
            if (after < 0)
            {
                // 防御：配对失误（比如 Dispose 被调两次）不能把活跃数打成负数，
                // 否则诊断包会显示「-3 条连接」这种没法解释的数字。
                Interlocked.Exchange(ref _active, 0);
            }
        }

        /// <summary>
        /// 取最近一个窗口的「每秒新建连接数」。窗口满 1 秒就重置，避免除零。
        /// </summary>
        public static double ConnectionsPerSecond()
        {
            long start = Interlocked.Read(ref _windowStartTicks);
            if (start == 0)
                return 0;

            long elapsedTicks = DateTime.UtcNow.Ticks - start;
            long elapsedMs = elapsedTicks / TimeSpan.TicksPerMillisecond;
            if (elapsedMs <= 0)
                return 0;

            int opened = Volatile.Read(ref _windowOpened);

            // 满 1 秒就开新窗口：把计数清零，起点前移。
            // 用 CAS 保证只有一个线程重置成功，其他线程按新窗口读数。
            if (elapsedMs >= 1000)
            {
                long newStart = DateTime.UtcNow.Ticks;
                if (Interlocked.CompareExchange(ref _windowStartTicks, newStart, start) == start)
                {
                    Interlocked.Exchange(ref _windowOpened, 0);
                }
                return opened * 1000.0 / elapsedMs;
            }

            return opened * 1000.0 / elapsedMs;
        }

        /// <summary>测试用：清零所有计数。</summary>
        public static void Reset()
        {
            Interlocked.Exchange(ref _active, 0);
            Interlocked.Exchange(ref _totalOpened, 0);
            Interlocked.Exchange(ref _windowOpened, 0);
            Interlocked.Exchange(ref _windowStartTicks, 0);
        }
    }
}
