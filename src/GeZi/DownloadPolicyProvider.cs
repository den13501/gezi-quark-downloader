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
using System.Threading;
using GeZi.DownloadEngine.Planning;

namespace GeZi
{
    /// <summary>
    /// 「当前配置快照」的唯一持有者（2026-12-05 从 MainWindow.Policy.cs 收口出来）。
    ///
    /// <para>
    /// 拆 MainWindow 之前必须先让状态有主人：这个类持有 <see cref="DownloadPolicy"/> 与版本号，
    /// MainWindow 只剩两行转发（<c>UiPolicy</c> / <c>RebuildPolicy</c>），调用点一个都不动。
    /// 这样以后任何代码想读快照都必须经过这里，而不是摸 MainWindow 的私有字段。
    /// </para>
    ///
    /// <para>
    /// 🚨 只允许 UI 线程写（<see cref="Rebuild"/>），读走 <see cref="Current"/>（内部 Volatile.Read）。
    /// 后台线程**不要**直接读它：请在方法入口取一次局部变量再进后台，这样一批任务用的是同一版策略。
    /// </para>
    /// </summary>
    internal sealed class DownloadPolicyProvider
    {
        private DownloadPolicy _policy;
        private int _policyRevision;

        /// <summary>
        /// 取当前快照；没建过就现建一次（启动早期某些路径会先于捕获点调用）。
        /// </summary>
        /// <param name="capture">按版本号生成快照的工厂（由 MainWindow 提供，它才知道 _settings）。</param>
        public DownloadPolicy Current(Func<int, DownloadPolicy> capture)
        {
            var p = Volatile.Read(ref _policy);
            if (p != null) return p;

            Rebuild(capture);
            return Volatile.Read(ref _policy);
        }

        /// <summary>重建并发布快照，返回新建的那一份（调用方拿它打日志）。</summary>
        public DownloadPolicy Rebuild(Func<int, DownloadPolicy> capture)
        {
            int revision = Interlocked.Increment(ref _policyRevision);
            var p = capture(revision);
            Volatile.Write(ref _policy, p);
            return p;
        }
    }
}
