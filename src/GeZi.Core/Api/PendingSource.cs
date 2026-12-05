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

namespace GeZi.Core.Api
{
    /// <summary>
    /// 一条未完成任务的**来源类型** —— 决定续传时该怎么重新取直链。
    /// <para>
    /// 🚨 2026-11-03 新增：原来只有 FromShare 一个 bool，却要表达三种语义，
    /// 结果阿里/迅雷分享被当成「需要分享凭证」，续传必然失败（用户实测）。
    /// 拆成枚举后，每个分支的取链方式一目了然。
    /// </para>
    /// <para>
    /// 2026-12-05：从 <c>GeZi.HistoryStore</c> 搬到 <c>GeZi.Core.Api</c> ——
    /// 续传路由的判据（<c>ResumeRoutePolicy</c>）要写成纯函数并加断言，
    /// 而自检工程引用不到 WPF 程序集。<c>PendingTask.Source</c> 存的是 int，
    /// 搬枚举不影响 DataContract 序列化。
    /// </para>
    /// </summary>
    public enum PendingSource
    {
        /// <summary>我的网盘里的自有文件：按 Fid 走 OwnDownloadLinks，不需要任何分享凭证。</summary>
        OwnDrive = 0,

        /// <summary>
        /// 分享免转存（不写入网盘，直接从分享取链）。
        /// <para>夸克/UC 需要 pwd_id + stoken + share_fid_token 三件套。</para>
        /// </summary>
        ShareNoSave = 1,

        /// <summary>
        /// 分享已转存到自己网盘（夸克/UC 的「转存→取直链」）。
        /// <para>文件在网盘里，取链用 SavedFid（没有则退回 Fid），不需要 stoken。</para>
        /// </summary>
        ShareSaved = 2,

        /// <summary>
        /// 阿里/迅雷分享：provider 内部自己完成「转存→取直链」。
        /// <para>
        /// 🚨 这一类的记录里 PwdId/Stoken **天然为空**，
        /// 所以判据**绝不能**要求它们 —— 这是 2026-11-02 那批续传失败的根因。
        /// </para>
        /// </summary>
        ShareProvider = 3,
    }
}
