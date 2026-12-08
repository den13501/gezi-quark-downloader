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

using System.Collections.Generic;
using GeZi.Core.Api;

namespace GeZi
{
    /// <summary>取直链后的下载条目（名字/大小/直链/相对目录），与分享原 fid 解耦。</summary>
    internal class DownloadItem
    {
        /// <summary>
        /// 为取这条直链而转存到自己网盘的文件 id（阿里/迅雷才会填，夸克/UC 免转存恒为空）。
        /// <para>
        /// 🚨 是**累计**列表而不是单值：下载中途直链过期会重新取链，每次都再转存一份，
        /// 全部都要在任务终态时清理，漏一个就在用户网盘里留一份垃圾。
        /// </para>
        /// </summary>
        public readonly List<string> StoredIds = new List<string>();

        /// <summary>上面这些转存 id 属于哪家网盘 —— 清理时必须用对客户端。</summary>
        public PanKind StoredKind;

        /// <summary>记一次转存（自动去重）。直链过期重取链时会被反复调用。</summary>
        public void AddStored(string id)
        {
            if (string.IsNullOrEmpty(id)) return;
            if (!StoredIds.Contains(id)) StoredIds.Add(id);
        }

        public string Name;
        public long Size;
        public string Url;
        public string RelDir;

        /// <summary>取链接口返回的内容哈希；为空表示服务端没给（完成时显示“未校验”）。</summary>
        public string Md5;
        public string Sha1;
        public string Sha256;

        /// <summary>文件在网盘/分享里的 fid。直链过期时需要它去重新取链。</summary>
        public string Fid;

        /// <summary>分享内下载用的 share_fid_token（免转存路径需要）。</summary>
        public string Token;

        /// <summary>true = 走「分享免转存」取链（需要 pwd_id + stoken + token），false = 走我的网盘取链。</summary>
        public bool FromShare;

        /// <summary>分享提取码。重解析分享（换新 stoken）时要带上。</summary>
        public string Passcode;

        /// <summary>分享进入目录 fid（普通分享为 "0"）。重解析分享的起点。</summary>
        public string StartFid;

        /// <summary>
        /// 文件在分享内的完整相对目录（相对 <see cref="StartFid"/>）。
        /// 仅供重解析分享时逐级定位文件；本地路径仍看 <see cref="RelDir"/>。
        /// </summary>
        public string ShareRelDir;

        /// <summary>
        /// 原始分享链接（完整 URL）。
        /// <para>
        /// 🚨 2026-11-03：续传记录的「百分百兜底」—— PwdId / stoken 都会过期或丢失，
        /// 但只要还有原始链接，就能重新解析分享拿全套新凭证。
        /// 以前从来没存过，所以 PwdId 一丢这条任务就永久废了。
        /// </para>
        /// </summary>
        public string ShareUrl;

        /// <summary>
        /// 转存后的文件 fid（走「转存→取直链」时文件已在自己网盘，取链要用这个）。
        /// </summary>
        public string SavedFid;

        /// <summary>
        /// 这条任务所属的**分享 id**（夸克/UC 的 pwd_id，阿里/迅雷的 share_id）。
        /// <para>
        /// 🚨 2026-11-22：换链必须用**任务自己的**分享上下文。
        /// 原来 `RefreshLinkAsync` 读的是 MainWindow 上的全局 `_share.PwdId` / `_share.Stoken` ——
        /// 用户在任务运行期间又解析了另一个分享，全局值就被覆盖，
        /// 这条任务换链时会拿别的分享的 pwd_id 去取自己的 fid → 取不到 → 任务失败。
        /// </para>
        /// </summary>
        public string PwdId;

        /// <summary>取链用的分享 stoken（会过期；重解析后写回这里，不回写全局）。</summary>
        public string Stoken;

        /// <summary>
        /// 任务所属网盘。**不要用全局 <c>_share.Kind</c>/<c>_panAccount.ActiveKind</c> 代替** ——
        /// 那两个表示"界面现在停在哪"，跟已经在跑的任务没有关系。
        /// </summary>
        public PanKind PanKind;

        /// <summary>
        /// 创建任务时「这家网盘、当前这个账号」的**稳定指纹**（`ComputeAccountTag`：
        /// 夸克/UC 用 <c>__pus</c>，阿里/迅雷用设备号）。
        /// 换链前拿它跟「现在的账号」比：不一致说明用户切了账号，
        /// 这时**明确拒绝换链**，而不是拿新账号的凭证去撞（会取到别人的同名文件）。
        /// <para>空串 = 老任务/拿不到指纹 → 一律不校验（不能因此把历史任务判死）。</para>
        /// </summary>
        public string AccountKey;
    }
}
