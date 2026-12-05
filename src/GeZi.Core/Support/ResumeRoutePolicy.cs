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
    /// <summary>续传时这条任务该走哪条取链路径。</summary>
    public enum ResumeRoute
    {
        /// <summary>阿里/迅雷分享：provider 内部自己转存再取链。</summary>
        ProviderShare = 0,

        /// <summary>阿里/迅雷自有网盘：provider 的自有网盘取链。</summary>
        ProviderOwn = 1,

        /// <summary>夸克/UC 分享：<c>ShareClient</c> + 重解析分享换凭证。</summary>
        QuarkShare = 2,

        /// <summary>夸克/UC 自有网盘：优先复用全局活客户端。</summary>
        QuarkOwn = 3,
    }

    /// <summary>
    /// 「这条续传任务该怎么取链」的**唯一判据**（纯函数）。
    ///
    /// <para>
    /// 🚨 为什么值得单独抽：这段分派原来写成三层嵌套 <c>if/else if</c> 埋在
    /// 602 行的 <c>ResumePendingBatchAsync</c> 里，而它的四个分支各自对应
    /// 一次真机事故：
    /// </para>
    /// <list type="bullet">
    /// <item>阿里/迅雷分享被送进「需要分享凭证」的路径 → 「分享 ID 为空」（2026-11-02）；</item>
    /// <item>UC 自有网盘被送进 provider → 取到的链请求 CDN 必然 403（2026-11-01/02 两次）；</item>
    /// <item>自有网盘任务被送进「分享专用」实现 → 阿里报「分享 ID 为空」。</item>
    /// </list>
    ///
    /// <para>
    /// ⚠️ 判据只看**来源**，只有 <see cref="PendingSource.OwnDrive"/> 才需要看网盘类型：
    /// 记录里的 <c>Source</c> 一旦写成了 <c>ShareProvider</c>，它就是 provider 分享，
    /// 与网盘类型无关（那是写入端的事实）。反过来，<c>ShareNoSave</c>/<c>ShareSaved</c>
    /// 只可能是夸克/UC（阿里/迅雷没有免转存与转存后取链），所以直接走夸克那套。
    /// </para>
    /// </summary>
    public static class ResumeRoutePolicy
    {
        public static ResumeRoute Decide(PendingSource source, PanKind kind)
        {
            switch (source)
            {
                case PendingSource.ShareProvider:
                    return ResumeRoute.ProviderShare;

                case PendingSource.ShareNoSave:
                case PendingSource.ShareSaved:
                    return ResumeRoute.QuarkShare;

                default:
                    // OwnDrive：夸克系走全局活客户端，阿里/迅雷走 provider。
                    return LinkRoutePolicy.IsProviderKind(kind)
                        ? ResumeRoute.ProviderOwn
                        : ResumeRoute.QuarkOwn;
            }
        }

        /// <summary>同上，网盘类型是记录里存的 int。</summary>
        public static ResumeRoute Decide(PendingSource source, int panKindValue)
        {
            return Decide(source, (PanKind)panKindValue);
        }
    }
}
