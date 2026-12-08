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

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using GeZi.Core.Api;
using GeZi.Providers.Shared;

namespace GeZi
{
    /// <summary>
    /// 「为取直链而转存」的临时文件清理。
    /// <para>
    /// 阿里 / 迅雷分享**必须转存**才能拿到直链（不像夸克 / UC 可以免转存），
    /// 于是每下一个文件都会在用户自己网盘里留一份副本。这份副本：
    /// </para>
    /// <list type="bullet">
    /// <item>下载**过程中绝不能删** —— CDN 回源时文件没了会 503 洪泛，速度直接崩；</item>
    /// <item>下载**结束后必须删** —— 否则用户网盘里全是垃圾（用户已经明确抱怨过）。</item>
    /// </list>
    /// <para>
    /// 🚨 所以清理点只有一个：任务进入终态（完成 / 失败 / 取消）。
    /// 崩溃或强退来不及清理的，靠启动时扫 <c>GeZi.cleanup.txt</c> 兜底。
    /// </para>
    /// </summary>
    public partial class MainWindow
    {
        /// <summary>转存清理（2026-12-05 收口到 StoredCleanupService；字段与实现都在那边）。</summary>
        private readonly StoredCleanupService _cleanupService;

        private void TrackItemForDest(string dest, DownloadItem item)
            => _cleanupService.TrackItemForDest(dest, item);

        private void NoteStored(DownloadItem item, PanKind kind, string storedId)
            => _cleanupService.NoteStored(item, kind, storedId);

        private Task CleanupStoredForDestAsync(string dest)
            => _cleanupService.CleanupStoredForDestAsync(dest);

        private Task SweepStaleStoredAsync()
            => _cleanupService.SweepStaleStoredAsync();

        // —— IStoredCleanupHost：只交出服务真正需要的四样，别的一概不暴露 ——
        IPanProvider IStoredCleanupHost.ResolveProvider(PanKind kind) => ResolveProviderForCleanup(kind);

        bool IStoredCleanupHost.IsLoggedInAny => IsLoggedInAny;

        // 老代码判的是「拿不到设置就当开着」；这条语义必须原样保留（设置读失败时用户没关过开关）。
        bool IStoredCleanupHost.AutoClean => _settings == null || _settings.AutoClean;

        void IStoredCleanupHost.LogDetail(string msg) => LogDetail(msg);

        /// <summary>按网盘分组取一个可用的客户端（优先当前实例 / 缓存实例，最后临时新建）。</summary>
        private IPanProvider ResolveProviderForCleanup(PanKind kind)
        {
            if (_panAccount.OwnProvider != null && _panAccount.ActiveKind == kind) return _panAccount.OwnProvider;

            IPanProvider cached;
            if (_panAccount.ProviderCache != null && _panAccount.ProviderCache.TryGetValue(kind, out cached) && cached != null)
                return cached;

            try { return CreateProviderFor(kind); }
            catch { return null; }
        }
    }
}
