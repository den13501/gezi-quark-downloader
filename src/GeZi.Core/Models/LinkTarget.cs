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

namespace GeZi.Core.Models
{
    /// <summary>
    /// 取链目标：一个待取直链的文件。
    ///
    /// <para>
    /// 2026-12-05 从 <c>MainWindow</c> 的私有嵌套类挪出来：取链管线
    /// （<c>GeZi.Providers.Shared.LinkFetchPipeline</c>）要按它工作，留在 UI 里就等于
    /// 「机制在 Providers、数据类型在 UI」—— 下一个调用方还得再定义一份。
    /// </para>
    /// </summary>
    public sealed class LinkTarget
    {
        public string Fid;

        /// <summary>仅「分享免转存」路径需要（share_fid_token）。</summary>
        public string Token;

        /// <summary>仅用于日志（用户看得懂的名字）。</summary>
        public string Name;
    }
}
