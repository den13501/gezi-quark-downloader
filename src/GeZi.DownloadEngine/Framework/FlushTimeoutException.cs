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
using System.IO;

namespace GeZi.DownloadEngine.Framework
{
    /// <summary>
    /// 写盘流「故障类别」（T05，2026-12-04）。
    ///
    /// <para>
    /// 原来写线程一旦异常，上层只能看到一条笼统的 <see cref="AggregateException"/>，
    /// 分不清是「盘掉了」「写失败」还是「刷盘超时」。失败文案统一写「写入磁盘失败」，
    /// 用户和排查都拿不到方向。这里把类别单列出来，随状态机一起上报。
    /// </para>
    /// </summary>
    public enum StreamFaultKind
    {
        /// <summary>还没有故障。</summary>
        None = 0,

        /// <summary>写盘（Watcher 落盘）抛出的 I/O 错误：磁盘满、掉盘、文件被删。</summary>
        Write = 1,

        /// <summary>收尾刷盘等待超时：队列在 30 秒内没有排空。</summary>
        FlushTimeout = 2,

        /// <summary>其它未归类的故障。</summary>
        Unknown = 3,
    }

    /// <summary>
    /// 收尾刷盘超时（T07，2026-12-04）。
    ///
    /// <para>
    /// 语义：写线程没能在 <c>FlushTimeoutMs</c> 内把队列排空。以前这种情况只是
    /// 记一条警告、强制放行，然后**当作刷盘成功**继续往下走 ——
    /// 用户看到的是「100% + 文件坏」或「停在正在写入磁盘」。
    /// 现在它是一条真实的失败：调用方必须把它当下载失败处理，
    /// 续传点会保留，用户点重试能接着下。
    /// </para>
    /// </summary>
    public class FlushTimeoutException : IOException
    {
        public FlushTimeoutException(string message) : base(message)
        {
        }

        public FlushTimeoutException(string message, Exception innerException)
            : base(message, innerException)
        {
        }
    }
}
