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
using GeZi.Providers.Quark;

namespace GeZi
{
    /// <summary>
    /// 当前这个分享会话的状态（2026-12-05 从宿主收口出来）：解析出来的是谁、
    /// 拿什么凭证、进哪个子目录、转存到哪个中转目录。
    ///
    /// <para>
    /// 🚨 这里只装**数据**，不装行为，也不引用宿主、账号侧客户端、当前登录账号。
    /// 「分享路径该用哪个客户端」要跨到账号侧（当前账号是夸克时分享直接复用账号客户端），
    /// 那个合成留在宿主的 ShareClient / TransitClient 属性里 ——
    /// 一旦搬进来，分享类和账号类就得互相持有，正是这个文件要避免的结构。
    /// </para>
    ///
    /// <para>
    /// 写点目前只在 Browse 分部（解析/进入目录）+ 登录切换时清空；
    /// 导航（ApplyNav）绝不能再写 <see cref="PwdId"/> / <see cref="Stoken"/>，
    /// 否则分享状态会有两个写者。
    /// </para>
    /// </summary>
    internal sealed class ShareSession
    {

        /// <summary>
        /// **解析/浏览分享**专用的夸克系客户端，与「当前登录账号」的客户端分开。
        /// <para>
        /// 为什么要分开：账号客户端是"我的账号"（账号卡片、我的网盘、容量都看它）。
        /// 早先解析夸克分享时直接把账号客户端 Dispose 掉再换成新客户端，
        /// 等于把当前账号的客户端换掉 —— 登录着 UC / 阿里 / 迅雷 时一解析夸克分享，
        /// 账号就被挤成夸克了。所以分享用独立客户端，绝不碰账号客户端。
        /// </para>
        /// <para>
        /// 当前账号本来就是夸克时它是 null，宿主的 ShareClient 直接回落给账号客户端，
        /// 行为和以前一模一样（不多建一个客户端、不多一份 Cookie）。
        /// </para>
        /// </summary>
        public QuarkClient Client { get; set; }

        public string PwdId { get; set; }

        public string Stoken { get; set; }


        /// <summary>
        /// 当前解析的**原始分享链接**（完整 URL，含提取码若有）。
        /// <para>
        /// 🚨 2026-11-03：续传的「百分百兜底」。
        /// PwdId 只有 12 位短码，丢了就再也找不回这个分享；
        /// 而完整链接可以随时重新解析，重新拿到 stoken + share_fid_token。
        /// 所以每次解析成功都要记下来，并随任务一起落盘。
        /// </para>
        /// </summary>
        public string ShareUrl { get; set; }


        /// <summary>
        /// 当前解析的分享属于哪个网盘。默认夸克 —— 也就是说，
        /// 只要不碰多网盘，所有既有逻辑走的都是原来的路径，行为完全不变。
        /// </summary>
        public PanKind Kind { get; set; } = PanKind.Quark;


        /// <summary>非夸克网盘的客户端。夸克走账号客户端，这里为 null。</summary>
        public IPanProvider Provider { get; set; }


        /// <summary>非夸克网盘的分享引用（夸克用 <see cref="_pwdId"/> + <see cref="_stoken"/>）。</summary>
        public PanShareRef ShareRef { get; set; }


        /// <summary>当前分享的进入目录 fid（普通分享 "0"，带 fid 的链接指向子目录）。
        /// 自动重解析分享时从这里开始逐级展开。</summary>
        public string StartFid { get; set; } = "0";


        /// <summary>当前分享的提取码。下载器回调跑在线程池线程，
        /// 不能读 PassBox.Text，重解析分享（换 stoken）只能从字段拿。</summary>
        public string Passcode { get; set; } = "";


        /// <summary>中转文件夹 fid 缓存（一次运行内路径不变）。</summary>
        public string TransitFolderFid { get; set; }


        /// <summary>缓存归属的账号凭据；换账号后必须作废，否则会把文件转存到上一个账号的目录。</summary>
        public string TransitFolderOwner { get; set; }
    }
}
