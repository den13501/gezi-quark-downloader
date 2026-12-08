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

using GeZi.Core.Api;

namespace GeZi.Core.Support
{
    /// <summary>
    /// 「这条续传记录来自哪儿」的唯一判据（2026-12-05 从两份实现合一）。
    ///
    /// <para>
    /// 原来有两份：<c>MainWindow.ResolvePendingSource</c>（写记录时算）与
    /// <c>PendingTask.ResolveSource</c>（读记录时算）。两边注释都写着「必须用同一套规则」，
    /// 但一份用 `kind == 2 || kind == 3` 的魔数、另一份用 <see cref="LinkRoutePolicy.IsProviderKind"/>，
    /// 判反了的表现是：游客免转存任务被拿去要 stoken（「续传凭空失败」），
    /// 或者本来能续传的被判成不可续传。
    /// </para>
    ///
    /// <para>
    /// 🚨 不含 `Source &gt; 0` 的快速路径：那是「新记录里已明确写过来源」的读侧优化，
    /// 属于记录的解析细节，不属于判据本身。
    /// </para>
    /// </summary>
    public static class PendingSourceRules
    {
        /// <summary>按「是否来自分享 / 网盘类型 / 转存后的 fid」推导来源。</summary>
        public static PendingSource From(bool fromShare, int panKindValue, string savedFid)
        {
            if (!fromShare)
                return PendingSource.OwnDrive;

            if (LinkRoutePolicy.IsProviderKind(panKindValue))
                return PendingSource.ShareProvider;

            return string.IsNullOrEmpty(savedFid)
                ? PendingSource.ShareNoSave
                : PendingSource.ShareSaved;
        }
    }
}
