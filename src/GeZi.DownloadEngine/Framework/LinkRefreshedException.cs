// GeZi —— 多网盘下载器 (Multi-cloud downloader)
// Copyright (C) 2026  Yi Yuan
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

namespace GeZi.DownloadEngine.Framework
{
    /// <summary>
    /// 「这条分片的直链签名过期了，已经换上新链」—— 走零退避原地重试。
    /// <para>
    /// 🚨 2026-11-22 用户诉求：「换链的时候不要改变当前速度与线程使用量，在无形中就已经换好链」。
    /// 原来的做法是整轮失败 → 外层 <c>FusionDownloader</c> 重建 <c>DownloadService</c> → 再下：
    /// 速度曲线被打回 0、连接车道全灭、还要重扫一遍续传表（几百毫秒空窗）。
    /// 现在改成**分片级换链**：某个分片撞到 401/403/412，就地换地址、立刻重试，
    /// 服务实例、连接数、速度统计、进度全部不动 —— 用户看不出换过链。
    /// </para>
    /// <para>
    /// 与 <see cref="SlowReconnectException"/> 的差别：那个是「这条连接太慢，换一条」，
    /// 这个是「这条链的签名过期了，换一条**链**」。两者都零退避、都不吃 FailoverCount，
    /// 因为都不是真正的失败。
    /// </para>
    /// </summary>
    internal sealed class LinkRefreshedException : Exception
    {
        /// <summary>触发换链的 HTTP 状态码（401 / 403 / 412），仅供日志与诊断。</summary>
        public int StatusCode { get; }

        public LinkRefreshedException(string message, int statusCode) : base(message)
        {
            StatusCode = statusCode;
        }
    }
}
