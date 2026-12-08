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
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using GeZi.Core.Api;
using GeZi.Core.Models;
using GeZi.Providers.Shared;

namespace GeZi
{
    /// <summary>
    /// 转存清理要用到的宿主能力（只有这四样，接口故意开得很小）。
    /// </summary>
    internal interface IStoredCleanupHost
    {
        /// <summary>按网盘取一个可用客户端（当前实例 / 缓存 / 临时新建）；拿不到返回 null。</summary>
        IPanProvider ResolveProvider(PanKind kind);

        /// <summary>至少一家网盘已登录 —— 启动兜底清扫的前提。</summary>
        bool IsLoggedInAny { get; }

        /// <summary>用户是否开着「下载完成后自动清理转存文件」。</summary>
        bool AutoClean { get; }

        /// <summary>写 <c>[详细]</c> 日志（清理是收尾工作，失败只能记日志，不能抛）。</summary>
        void LogDetail(string msg);
    }

    /// <summary>
    /// 「为了取链而转存」的临时副本清理（2026-12-05 从 MainWindow.Cleanup.cs 收口出来）。
    ///
    /// <para>
    /// 为什么必须留痕：这些副本是**用户网盘里的真实文件**，漏删占配额且用户看不见；
    /// 记错网盘会去错客户端删（删不掉还留残留）。所以记账（<c>GeZi.cleanup.txt</c>）必须
    /// 先于网络删除，且在崩溃/强杀后还能被启动兜底扫出来。
    /// </para>
    ///
    /// <para>
    /// 🚨 两条不能改的顺序：
    /// ① <c>item.StoredIds.Clear()</c> 与落盘**必须在** <c>AutoClean</c> 判断之前 ——
    ///    关掉开关只跳过网络删除，记账照清（否则下次终态重复处理）；
    /// ② 读失败过的记录**一律不写回**（空集合会把崩溃恢复记录永久抹掉）。
    /// </para>
    /// </summary>
    internal sealed class StoredCleanupService
    {
        private readonly IStoredCleanupHost _host;

        public StoredCleanupService(IStoredCleanupHost host)
        {
            _host = host;
        }

        /// <summary>待清理记录，形如 <c>"2|fileId"</c>（前段是 PanKind 的整数值）。</summary>
        private readonly HashSet<string> _storedJournal =
            new HashSet<string>(StringComparer.Ordinal);

        private bool _storedJournalLoaded;

        /// <summary>「GeZi.cleanup.txt 读失败」标志：为 true 时**一律不写回**，避免空集合抹掉崩溃恢复记录。</summary>
        private bool _storedJournalLoadFailed;
        private bool _storedSweepStarted;

        /// <summary>
        /// 目标路径 → 下载条目。任务终态时靠它找回 <see cref="DownloadItem.StoredIds"/>。
        /// <para>
        /// 为什么不用 dest 直接存 id 列表：直链过期重取链时 <c>RefreshLinkAsync</c> 会往
        /// **同一个 DownloadItem 实例**里追加新 id，共享实例才能自动累积。
        /// </para>
        /// </summary>
        private readonly Dictionary<string, DownloadItem> _itemByDest =
            new Dictionary<string, DownloadItem>(StringComparer.OrdinalIgnoreCase);

        /// <summary>登记「这个目标路径对应哪个下载条目」，供终态清理反查。</summary>
        public void TrackItemForDest(string dest, DownloadItem item)
        {
            if (string.IsNullOrEmpty(dest) || item == null) return;
            _itemByDest[dest] = item;
        }

        private static string StoredJournalPath
        {
            get
            {
                string dir = null;
                try { dir = Path.GetDirectoryName(typeof(StoredCleanupService).Assembly.Location); }
                catch
                {
                    // 单文件发布或影子复制时 Assembly.Location 可能为空或抛异常，下一行立刻退回 AppDomain.CurrentDomain.BaseDirectory，日志路径始终有值。
                }
                if (string.IsNullOrEmpty(dir)) dir = AppDomain.CurrentDomain.BaseDirectory;
                return Path.Combine(dir ?? ".", "GeZi.cleanup.txt");
            }
        }

        private static string StoredRecord(PanKind kind, string id)
        {
            return ((int)kind).ToString() + "|" + id;
        }

        private void LoadStoredJournal()
        {
            if (_storedJournalLoaded) return;
            _storedJournalLoaded = true;
            try
            {
                if (!File.Exists(StoredJournalPath)) return;
                foreach (string line in File.ReadAllLines(StoredJournalPath, Encoding.UTF8))
                {
                    string s = (line ?? "").Trim();
                    if (s.Length > 2 && s.IndexOf('|') > 0)
                        _storedJournal.Add(s);
                }
            }
            catch (Exception ex)
            {
                // 读失败绝不能当成「没有记录」：置标志后 SaveStoredJournal 直接返回，
                // 否则下一次 NoteStored 会用空集合重写文件，把历史崩溃恢复记录永久抹掉。
                _storedJournalLoadFailed = true;
                _host.LogDetail(UiText.Get("String.Code.StoredCleanupService.8732bbbda7")
                    + ex.GetType().Name + " " + ex.Message);
            }
        }

        private void SaveStoredJournal()
        {
            // 读失败过就别写：手上的 _storedJournal 不完整，写回等于删记录（见 LoadStoredJournal）。
            if (_storedJournalLoadFailed) return;
            try
            {
                if (_storedJournal.Count == 0)
                {
                    if (File.Exists(StoredJournalPath)) File.Delete(StoredJournalPath);
                    return;
                }
                var sb = new StringBuilder();
                foreach (string rec in _storedJournal) sb.AppendLine(rec);
                WriteJournalShared(StoredJournalPath, sb.ToString());
            }
            catch (Exception ex)
            {
                // 写失败时这次转存只留在内存：崩溃/强杀后启动清扫找不到它，云端会留下无主文件。
                // 不能因此让转存流程失败，但必须在日志里留下「哪次没落盘」。
                _host.LogDetail(UiText.Get("String.Code.StoredCleanupService.5cad40ba5e")
                    + ex.GetType().Name + " " + ex.Message);
            }
        }

        /// <summary>
        /// 写转存记录文件，允许别的实例同时读，并在被写占用时短暂重试。
        /// <para>
        /// 2026-12-05：用户日志里出现过
        /// <c>[转存] 恢复日志写入失败: IOException ... GeZi.cleanup.txt 正由另一进程使用</c>。
        /// 原因是同一目录里跑了两份程序（部署区 + 测试目录），
        /// <c>File.WriteAllText</c> 默认不允许别人同时持有句柄。
        /// </para>
        /// <para>
        /// 丢一行就是一个永远没人删的云端转存文件，所以这里值得多试几次。
        /// </para>
        /// </summary>
        private static void WriteJournalShared(string path, string text)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write,
                        FileShare.ReadWrite, 4096, FileOptions.None))
                    {
                        fs.Write(bytes, 0, bytes.Length);
                    }
                    return;
                }
                catch (IOException) when (attempt < 5)
                {
                    // 另一个实例正在写同一个文件；60ms 后再试，5 次都失败才交给外层记录
                    System.Threading.Thread.Sleep(60);
                }
            }
        }


        /// <summary>
        /// 把一次转存记进 item，并落盘到日志（防崩溃漏清理）。
        /// 取链成功时调用；直链过期重取链时会再调一次。
        /// </summary>
        public void NoteStored(DownloadItem item, PanKind kind, string storedId)
        {
            if (item == null || string.IsNullOrEmpty(storedId)) return;
            item.StoredKind = kind;
            item.AddStored(storedId);

            LoadStoredJournal();
            if (_storedJournal.Add(StoredRecord(kind, storedId)))
                SaveStoredJournal();
        }

        /// <summary>
        /// 任务终态清理入口：按目标路径找到对应条目并清理它的临时转存。
        /// 用后即摘，避免字典常驻。
        /// </summary>
        public async Task CleanupStoredForDestAsync(string dest)
        {
            if (string.IsNullOrEmpty(dest)) return;
            DownloadItem item;
            if (!_itemByDest.TryGetValue(dest, out item)) return;
            _itemByDest.Remove(dest);
            await CleanupStoredForItemAsync(item).ConfigureAwait(true);
        }

        /// <summary>
        /// 任务终态清理：删掉这个任务为取链而转存的所有副本。
        /// 失败只记日志 —— 清理是收尾工作，绝不能因此把已完成的任务标成失败。
        /// </summary>
        private async Task CleanupStoredForItemAsync(DownloadItem item)
        {
            if (item == null || item.StoredIds.Count == 0) return;

            // 🚨🚨 2026-11-02 修「设置里的『下载完成后自动清理转存文件』对阿里/迅雷无效」。
            //
            //   根因：转存清理有**两条独立路径** ——
            //     ① CleanupTransferredAsync（夸克/UC 那条，看 _settings.AutoClean）；
            //     ② 本方法（阿里/迅雷那条，走 provider.CleanupStoredAsync）——
            //        **完全没检查 AutoClean**，无条件删。
            //   用户关掉这个开关后，阿里/迅雷的转存副本照样被删，设置形同虚设。
            //
            //   ⚠️ 但要注意：**关掉开关不等于不清理内存记账**。
            //     上面那两行 Clear / 落盘必须照常执行 —— 否则 item.StoredIds 会一直挂着，
            //     下次任务终态又会被重复处理，日志里刷一堆无意义的记录。
            //     所以判据放在**取完 ids、清完记账之后**，只跳过真正的网络删除。
            var ids = item.StoredIds.ToList();
            item.StoredIds.Clear();

            LoadStoredJournal();
            foreach (string id in ids) _storedJournal.Remove(StoredRecord(item.StoredKind, id));
            SaveStoredJournal();

            // 记账已清完（见方法开头），这里才决定要不要真的去网盘删。
            if (!_host.AutoClean)
            {
                _host.LogDetail(UiText.Get("String.Code.StoredCleanupService.57dbb2ba2c") + ids.Count + UiText.Get("String.Code.StoredCleanupService.ceef047b90")
                    + PanUrlParser.DisplayNameOf(item.StoredKind) + UiText.Get("String.Code.StoredCleanupService.df7292f1f4"));
                return;
            }

            IPanProvider provider = _host.ResolveProvider(item.StoredKind);
            if (provider == null)
            {
                _host.LogDetail(UiText.Get("String.Code.StoredCleanupService.ceffd36c51") + PanUrlParser.DisplayNameOf(item.StoredKind) + UiText.Get("String.Code.StoredCleanupService.6525c89504"));
                return;
            }

            try
            {
                await provider.CleanupStoredAsync(ids).ConfigureAwait(true);
                _host.LogDetail(UiText.Get("String.Code.StoredCleanupService.952315865f") + ids.Count + UiText.Get("String.Code.StoredCleanupService.0155d683c9") + PanUrlParser.DisplayNameOf(item.StoredKind) + "）");
            }
            catch (Exception ex)
            {
                _host.LogDetail(UiText.Get("String.Code.StoredCleanupService.a023dbb1e0") + PanUrlParser.DisplayNameOf(item.StoredKind) + "）: " + ex.Message);
            }
        }

        /// <summary>
        /// 启动兜底：上一次运行崩溃 / 被强杀时来不及清理的转存，在登录态就绪后扫一遍删掉。
        /// 只跑一次；必须在**至少一家网盘登录成功后**才调，否则客户端没凭证删不掉。
        /// </summary>
        public async Task SweepStaleStoredAsync()
        {
            if (_storedSweepStarted) return;
            if (!_host.IsLoggedInAny) return;

            LoadStoredJournal();
            if (_storedJournal.Count == 0) return;

            _storedSweepStarted = true;

            // 先按 kind 分组，避免为每家网盘反复建客户端。
            var byKind = new Dictionary<PanKind, List<string>>();
            foreach (string rec in _storedJournal.ToList())
            {
                int sep = rec.IndexOf('|');
                if (sep <= 0) continue;
                int k;
                if (!int.TryParse(rec.Substring(0, sep), out k)) continue;
                PanKind kind = (PanKind)k;
                List<string> list;
                if (!byKind.TryGetValue(kind, out list))
                {
                    list = new List<string>();
                    byKind[kind] = list;
                }
                list.Add(rec.Substring(sep + 1));
            }

            foreach (var kv in byKind)
            {
                IPanProvider provider = _host.ResolveProvider(kv.Key);
                if (provider == null) continue;   // 这家还没登录，留着下次再清
                try
                {
                    await provider.CleanupStoredAsync(kv.Value).ConfigureAwait(true);
                    foreach (string id in kv.Value)
                        _storedJournal.Remove(StoredRecord(kv.Key, id));
                    _host.LogDetail(UiText.Get("String.Code.StoredCleanupService.f131395b77") + kv.Value.Count + UiText.Get("String.Code.StoredCleanupService.0155d683c9")
                        + PanUrlParser.DisplayNameOf(kv.Key) + "）");
                }
                catch (Exception ex)
                {
                    _host.LogDetail(UiText.Get("String.Code.StoredCleanupService.6cdc200283") + PanUrlParser.DisplayNameOf(kv.Key) + "）: " + ex.Message);
                }
            }

            SaveStoredJournal();
        }
    }
}
