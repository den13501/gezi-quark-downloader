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
using System.Collections.Generic;
using GeZi.Core.Api;
using GeZi.Providers.Quark;

namespace GeZi
{
    /// <summary>
    /// 「当前登录的是谁」这一簇状态（2026-12-05 从宿主收口出来）：当前客户端、
    /// 四家的缓存实例、当前账号属于哪家、登录是否过期、每家的实测结果与容量显示态。
    ///
    /// <para>
    /// 🚨 这里只装**数据**，不装登录编排，也不引用宿主 / 分享会话。
    /// <c>ApplyLoginAsync</c> / <c>ApplyProviderLoginAsync</c>（登录 + UI + 四家协议分支，
    /// 共约 570 行）仍留在宿主，它们是 UI 编排，不是状态。
    /// </para>
    ///
    /// <para>
    /// 三条不变量（搬字段时原样保住，谁改谁负责）：
    /// ① <c>ParkCurrentPan</c> 必须先用**旧** ActiveKind 决定缓存键，再改 ActiveKind；
    /// ② 身份四项（ActivePanKind/Who/AvatarUrl/CurrentAccountKey）只由登录动作写，
    ///    浏览动作只写 LastBrowsePanKind；
    /// ③ 换账号必须 <c>InvalidateAccountCaches()</c>，它会清 _driveNav 但**刻意不清** _shareNav。
    /// </para>
    /// </summary>
    internal sealed class PanAccount
    {
        public QuarkClient Client { get; set; }


        /// <summary>
        /// 四家网盘**已经登录过**的客户端实例，按网盘存放 —— 切走时不销毁，切回来直接复用。
        /// <para>
        /// 🚨 为什么要有它（2026-10-25 用户反馈「我在我的网盘中切换网盘，在我的账号中又会重新登录，
        /// 这也太浪费性能了」）：原来 <see cref="SwitchToPanAsync"/> 每次都走完整登录流程
        /// （新建客户端 → <c>ValidateAsync</c> 网络往返 → <c>ResolveAccountInfoAsync</c>，
        /// 夸克那条还要起 OpenSSL 桥，实测 5~6 秒）。但这家网盘其实**早就验过、还活着**，
        /// 账号没变、凭证没变，没有任何理由重新登录一遍。
        /// </para>
        /// <para>
        /// 现在四家的实例都留着：切走只 <c>StopKeepAlive()</c> 停心跳（避免多份心跳同时跑），
        /// 切回来 <c>StartKeepAlive()</c> 继续用。切换因此变成**零网络、零重建**。
        /// 只有登出、凭证变更、校验失败时才 <c>Dispose()</c> 并移出字典。
        /// </para>
        /// </summary>
        public Dictionary<PanKind, QuarkClient> QuarkCache { get; } = new Dictionary<PanKind, QuarkClient>();


        /// <summary>阿里 / 迅雷的已登录实例缓存（理由同 <see cref="_quarkCache"/>）。</summary>
        public Dictionary<PanKind, IPanProvider> ProviderCache { get; } = new Dictionary<PanKind, IPanProvider>();


        /// <summary>
        /// 启动时那次自动登录的任务（可能是 null：没有保存的 Cookie 时不会启动）。
        /// 续传要用它来「等登录态就绪」——见 <see cref="EnsureClientForResumeAsync"/>。
        /// </summary>
        public System.Threading.Tasks.Task StartupLoginTask { get; set; }


        /// <summary>
        /// **当前登录的账号属于哪个网盘**（账号卡片、「我的网盘」都跟着它走）。
        /// <para>
        /// 与 <c>_share.Kind</c> 是两件事：那个是"正在解析的分享属于谁"，
        /// 这个是"我自己的账号是谁"。两者可以不同 —— 比如登录着 UC，
        /// 却在解析一个夸克分享。
        /// </para>
        /// <para>
        /// 夸克与 UC 共用 <see cref="QuarkClient"/>（同一套 ucpro 后端，靠 Kind 切
        /// 域名/pr/请求头）；阿里云盘与迅雷云盘协议完全不同，走
        /// <see cref="_ownProvider"/>（<see cref="IPanProvider"/>）。
        /// 四条路都收敛到下面那几个 Own* 助手方法，调用方不必关心区别。
        /// </para>
        /// </summary>
        public PanKind ActiveKind { get; set; } = PanKind.Quark;


        /// <summary>
        /// 阿里 / 迅雷的**自有网盘**客户端（当前账号那一家）。
        /// 夸克 / UC 时恒为 null —— 那两家用账号客户端。
        /// </summary>
        public IPanProvider OwnProvider { get; set; }


        /// <summary>登录是否已被判定为失效（失效后停止刷容量/心跳，等用户重新登录）。</summary>
        public bool LoginExpired { get; set; }


        /// <summary>
        /// 上次把续期后的 Cookie 落盘的时刻（UTC）。
        /// 用于给 <see cref="_cachedCookieChangedHandler"/> 做 60 秒节流：
        /// 401 风暴时每个请求都会触发一次续期，不能每次都全量写配置。
        /// </summary>
        public DateTime LastCookiePersistUtc { get; set; } = DateTime.MinValue;


        /// <summary>四家网盘「各自都能用」的实测结果（只记成功，见 ValidatePanSessionsAsync）。</summary>
        public Dictionary<PanKind, bool> PanLive { get; } = new Dictionary<PanKind, bool>();


        /// <summary>实测通过时拿到的昵称（四家各一份）。</summary>
        public Dictionary<PanKind, string> PanNick { get; } = new Dictionary<PanKind, string>();


        /// <summary>
        /// 四家各自网盘的容量（已用 / 总量）。
        /// <para>
        /// 🚨 为什么不复用 <c>_loginUsed</c> / <c>_loginTotal</c>：那两个是**全局单值**，
        /// 只属于当前激活的那一家账号。用户问过「为什么不是所有网盘都显示容量」——
        /// 因为原来 <see cref="BuildPanStateRow"/> 里写的是 <c>if (active &amp;&amp; _loginTotal &gt; 0)</c>，
        /// 非当前的那三家从来没查过容量，自然没得显示。这里给每家存一份。
        /// </para>
        /// </summary>
        public Dictionary<PanKind, long> PanUsed { get; } = new Dictionary<PanKind, long>();

        public Dictionary<PanKind, long> PanTotal { get; } = new Dictionary<PanKind, long>();

        /// <summary>
        /// 这家网盘的凭证**过期了、但可以自动续**（阿里/迅雷）。
        /// <para>
        /// 2026-12-06（用户要求）：启动验证失败不再偷偷开 WebView2 续期，
        /// 改成在「当前状态」里标「需续期」+ 右侧给一个「续期」按钮，由用户点。
        /// 这里就是那个标记；验证成功、或手动续期成功后清掉。
        /// </para>
        /// </summary>
        public HashSet<PanKind> PanNeedRenew { get; } = new HashSet<PanKind>();
        public bool PanLiveValidating { get; set; }

        public bool PanLiveDone { get; set; }
    }
}
