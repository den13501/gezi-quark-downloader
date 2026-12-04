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

namespace GeZi.Core.Support
{
    /// <summary>
    /// 「失败的任务要不要自动再试一次」的判据（纯函数，供界面与自检共用）。
    ///
    /// <para>
    /// 🚨 用户的硬要求：「任何文件都不可以轻易说失败，必须有其他路径继续下载」。
    /// 机制上的兜底已经齐全（引擎 3 次快速重试、失败保留续传、右键「重试下载」、
    /// 重启后待续记录还在），但那些都要求**用户自己动手**。
    /// 用户说「我出去一趟回来发现全红」时，手动重试等于什么都没做。
    /// </para>
    ///
    /// <para>
    /// 所以加一层**慢速自动重试**：失败满 <see cref="DelaySeconds"/> 后自动重来一轮，
    /// 最多 <see cref="MaxRounds"/> 轮。三条边界必须守住：
    /// </para>
    /// <list type="number">
    /// <item><b>只重试「值得重试」的失败</b>（<see cref="RetryPolicy.IsRetryableFailure"/>）——
    ///       文件在网盘上已被删、磁盘满、哈希不符，自动重试纯属浪费流量与时间。</item>
    /// <item><b>轮数必须有上限</b>——否则断网一整天会变成无限循环的重试风暴，
    ///       每次都要重新取链，反而可能被网盘限流。</item>
    /// <item><b>间隔要长</b>——3 分钟。真正的网络抖动/限流是分钟级的，
    ///       3 分钟后重试的命中率远高于 10 秒后再撞一次。</item>
    /// </list>
    /// </summary>
    public static class AutoRetryPolicy
    {
        /// <summary>失败后等多久才自动重试（秒）。</summary>
        public const int DelaySeconds = 180;

        /// <summary>最多自动重试几轮（之后只保留手动入口）。</summary>
        public const int MaxRounds = 2;

        /// <summary>
        /// 现在该不该自动重试这条失败任务。
        /// </summary>
        /// <param name="retryable">失败原因是否属于「换条连接/等一会儿就可能好」。</param>
        /// <param name="roundsDone">已经自动重试过几轮。</param>
        /// <param name="sinceFailure">距上次失败过了多久。</param>
        public static bool ShouldRetry(bool retryable, int roundsDone, TimeSpan sinceFailure)
        {
            if (!retryable) return false;
            if (roundsDone < 0) roundsDone = 0;
            if (roundsDone >= MaxRounds) return false;
            if (sinceFailure < TimeSpan.Zero) return false;
            return sinceFailure.TotalSeconds >= DelaySeconds;
        }

        /// <summary>给界面/日志用的一句话（说明为什么这次不自动重试）。</summary>
        public static string DescribeSkip(bool retryable, int roundsDone)
        {
            if (!retryable) return "这类失败重试也没用（文件已删/磁盘满/内容不符），保留断点等手动重试";
            if (roundsDone >= MaxRounds) return "已自动重试 " + MaxRounds + " 轮，改为等用户手动重试";
            return "还没到等待间隔";
        }
    }
}
