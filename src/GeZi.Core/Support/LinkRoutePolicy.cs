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
    /// <summary>文件属于哪一条取链通道。</summary>
    public enum LinkChannel
    {
        /// <summary>夸克 / UC —— 同一套 ucpro 后端，走 <c>QuarkClient</c>。</summary>
        QuarkLike = 0,
        /// <summary>阿里 / 迅雷 —— 协议完全不同，走 <c>IPanProvider</c>。</summary>
        Provider = 1,
    }

    /// <summary>一次取链请求该走哪条路。</summary>
    public enum LinkFetchRoute
    {
        /// <summary>转存到中转目录后的取链：文件属于**分享那一家**的账号。</summary>
        Transit = 0,
        /// <summary>阿里/迅雷分享，免转存取直链。</summary>
        PanProviderShare = 1,
        /// <summary>夸克/UC 分享，走 <c>ShareClient</c>。</summary>
        QuarkShare = 2,
        /// <summary>阿里/迅雷自有网盘。</summary>
        ProviderOwn = 3,
        /// <summary>夸克/UC 自有网盘，走全局活客户端。</summary>
        QuarkOwn = 4,
    }

    /// <summary>续传时给某个文件换链该走哪条路。</summary>
    public enum LinkRefreshRoute
    {
        /// <summary>阿里/迅雷自有网盘——按网盘类型重建 provider。</summary>
        ProviderOwn = 0,
        /// <summary>阿里/迅雷分享——按网盘类型重建 provider 取分享链。</summary>
        PanProviderShare = 1,
        /// <summary>夸克/UC 分享——<c>GetShareLinkWithReResolveAsync</c>（会自动换 stoken）。</summary>
        QuarkShare = 2,
        /// <summary>夸克/UC 自有网盘——优先复用全局活客户端。</summary>
        QuarkOwn = 3,
    }

    /// <summary>
    /// 「这条文件该用哪个客户端取链」的**唯一判据**。
    ///
    /// <para>
    /// 🚨 为什么值得单独抽出来：这个判据在四份取链实现里各写了一遍
    /// （<c>OwnLinksAsync</c> / <c>FetchBatchAsync</c> / 续传循环 /
    /// <c>RefreshLinkAsyncForPending</c>），而且写成过两种互相矛盾的形态 ——
    /// <c>PanKind != 0</c> 和 <c>PanKind == Aliyun || PanKind == Xunlei</c>。
    /// </para>
    /// <para>
    /// 两者对 **UC（PanKind=1）** 的结论相反：UC 在数据层与夸克同源，
    /// 必须走 <c>QuarkClient</c>；按 <c>!= 0</c> 判就会被送去 <c>UcDriveClient</c>，
    /// 取到的直链请求 CDN 必然 403（日志：「直链HTTP 403 签名过期/防盗链」）。
    /// 2026-11-02 修过一次，就是因为只有一份实现改对了、另一份还留着旧判据。
    /// </para>
    /// <para>
    /// 所以现在只认一个事实：**「其他网盘」= 阿里 + 迅雷，UC 不算**。
    /// 判据只此一处，四份实现都调它 —— 谁再写 <c>PanKind != 0</c> 就是回归。
    /// </para>
    /// </summary>
    public static class LinkRoutePolicy
    {
        /// <summary>这条网盘是不是「其他网盘」（协议独立、要走 provider）。UC 不算。</summary>
        public static bool IsProviderKind(PanKind kind)
        {
            return kind == PanKind.Aliyun || kind == PanKind.Xunlei;
        }

        /// <summary>同上，入参是任务里存的整数形态（<c>PendingTask.PanKind</c>）。</summary>
        public static bool IsProviderKind(int panKindValue)
        {
            return IsProviderKind((PanKind)panKindValue);
        }

        /// <summary>
        /// 这条网盘支不支持「免转存直链」（游客额度那条路）。
        /// <para>
        /// ⚠️ 与 <see cref="IsProviderKind"/> 今天恰好是同一个集合，但这是**另一个事实**：
        /// 哪天阿里/迅雷开放了免转存直链，只该改这里，不该顺手把通道判据一起改掉 ——
        /// 两件事耦合在一起，就是又一个「改一处、漏一处」的源头。
        /// </para>
        /// </summary>
        public static bool SupportsNoSaveDirectLink(PanKind kind)
        {
            return kind == PanKind.Quark || kind == PanKind.Uc;
        }

        /// <summary>这条网盘属于哪条通道。</summary>
        public static LinkChannel ChannelOf(PanKind kind)
        {
            return IsProviderKind(kind) ? LinkChannel.Provider : LinkChannel.QuarkLike;
        }

        /// <summary>同上，整数形态。</summary>
        public static LinkChannel ChannelOf(int panKindValue)
        {
            return ChannelOf((PanKind)panKindValue);
        }

        /// <summary>
        /// 一次取链该走哪条路。
        /// <para>
        /// <paramref name="shareMode"/> 是界面上「分享 / 我的网盘」的模式开关：
        /// 它和 <paramref name="fromShare"/> 不是同一个东西 —— 解析完分享再切回
        /// 「我的网盘」，<paramref name="fromShare"/> 仍是 true（指这批文件当初从分享来的），
        /// 但此时不该再走分享取链。只有两者同时成立才是「分享免转存」。
        /// </para>
        /// </summary>
        public static LinkFetchRoute Decide(bool transit, bool fromShare, bool shareMode,
            PanKind shareKind, PanKind ownKind)
        {
            // 转存到中转目录的文件属于**分享那一家**的账号：哪怕当前登录的是别家，
            // 也必须用 TransitClient，否则拿错客户端的 Cookie 去请求 CDN 会是 401/403。
            if (transit) return LinkFetchRoute.Transit;

            if (fromShare && shareMode && IsProviderKind(shareKind))
                return LinkFetchRoute.PanProviderShare;
            if (fromShare)
                return LinkFetchRoute.QuarkShare;

            return IsProviderKind(ownKind) ? LinkFetchRoute.ProviderOwn : LinkFetchRoute.QuarkOwn;
        }

        /// <summary>
        /// 续传/下载中换链该走哪条路。与 <see cref="Decide"/> 的区别只有一处：
        /// 这里没有「界面模式」输入，只认任务自己记的 <paramref name="jobKind"/>
        /// 与 <paramref name="fromShare"/> —— 任务落盘时就只有这两条信息。
        /// </summary>
        public static LinkRefreshRoute DecideRefresh(bool fromShare, PanKind jobKind)
        {
            if (!fromShare)
                return IsProviderKind(jobKind) ? LinkRefreshRoute.ProviderOwn : LinkRefreshRoute.QuarkOwn;

            return IsProviderKind(jobKind)
                ? LinkRefreshRoute.PanProviderShare
                : LinkRefreshRoute.QuarkShare;
        }

        /// <summary>同上，整数形态（<c>PendingTask.PanKind</c> 就是 int）。</summary>
        public static LinkRefreshRoute DecideRefresh(bool fromShare, int jobKindValue)
        {
            return DecideRefresh(fromShare, (PanKind)jobKindValue);
        }
    }
}
