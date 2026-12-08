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
using System.Windows;

namespace GeZi
{
    /// <summary>
    /// 界面上的「需要人来点一下」的接缝（seam）。
    ///
    /// <para>
    /// 🚨 2026-12-05（T57 UI 宿主）：无窗口测试宿主能构造 <c>MainWindow</c>、也能跑
    /// Dispatcher，但<strong>不能</strong>弹模态框 —— 一弹就卡在没人点的对话框上。
    /// 而删除任务的处理里是无条件 <c>AppDialog.Show(...)</c>，所以宿主跑「删除」场景必挂。
    /// </para>
    ///
    /// <para>
    /// 这里只放**确实需要人回答**的接缝，默认实现就是真弹框（行为与改造前一致）：
    /// 宿主在启动时把它替换成恒 <c>true</c>/<c>false</c> 即可。不要往这里堆别的钩子 ——
    /// 接缝越多，真实界面与测试跑的就是两套逻辑。
    /// </para>
    /// </summary>
    public static class UiSeams
    {
        /// <summary>
        /// 删除本地文件前的确认。参数：owner 窗口、正文。返回 true = 用户点了「是」。
        /// </summary>
        public static Func<Window, string, bool> ConfirmDeleteLocalFiles = DefaultConfirmDelete;

        private static bool DefaultConfirmDelete(Window owner, string text)
        {
            var ans = AppDialog.Show(owner, text, UiText.Get("String.Code.UiSeams.64a72c90cc"),
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            return ans == MessageBoxResult.Yes;
        }
    }
}
