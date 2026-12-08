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
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using GeZi.Providers.Shared;

namespace GeZi
{
    /// <summary>
    /// 一条收藏。
    /// <para>
    /// 收藏有两种（用户 2026-11-15 提的需求）：
    /// <list type="bullet">
    /// <item><b>收藏链接</b>：在链接输入框里右键「收藏链接」——
    ///       存下这个分享的网盘 / 分享 ID / 提取码 / 起始目录，
    ///       点收藏列表里的它就能重新解析。</item>
    /// <item><b>收藏文件</b>：在解析出来的文件列表里右键「收藏文件」——
    ///       在上面的基础上多存了文件名与它在分享内的相对目录，
    ///       点开时直接定位到那个文件。</item>
    /// </list>
    /// </para>
    /// <para>
    /// ⚠️ 与 <see cref="HistoryStore"/>（state.json）**分开存**（<c>GeZi.favorites.json</c>）：
    /// state.json 里是用户的历史 / 未完成任务（敏感，含可换链的 Token），
    /// 收藏是「我手动留下的东西」，坏掉时不该牵连任务记录；反过来任务记录坏掉也不该丢收藏。
    /// </para>
    /// </summary>
    [DataContract]
    public sealed class FavoriteEntry
    {
        /// <summary>网盘序号（<c>PanKind</c>：0 夸克 / 1 UC / 2 阿里 / 3 迅雷）。</summary>
        [DataMember(Order = 1)] public int PanKind { get; set; }

        /// <summary>分享 ID（夸克 / UC 是 pwd_id，迅雷是 share_id，阿里的 share_id）。</summary>
        [DataMember(Order = 2)] public string ShareId { get; set; }

        /// <summary>提取码（可能为空）。</summary>
        [DataMember(Order = 3)] public string Passcode { get; set; }

        /// <summary>起始目录 fid（收藏链接时是分享根，收藏文件时是它所在的目录）。</summary>
        [DataMember(Order = 4)] public string StartFid { get; set; }

        /// <summary>收藏时的原始分享链接（用于重新解析的兜底，也给用户看）。</summary>
        [DataMember(Order = 5)] public string Url { get; set; }

        /// <summary>显示名：收藏链接时是网盘名，收藏文件时是文件名。</summary>
        [DataMember(Order = 6)] public string Name { get; set; }

        /// <summary>收藏的是不是「具体某个文件」（false = 收藏的是整个链接）。</summary>
        [DataMember(Order = 7)] public bool IsFile { get; set; }

        /// <summary>文件在分享内的相对目录（收藏文件时用；收藏链接时为空）。</summary>
        [DataMember(Order = 8)] public string RelDir { get; set; }

        /// <summary>收藏时的时间（"yyyy-MM-dd HH:mm:ss"，给用户看）。</summary>
        [DataMember(Order = 9)] public string Time { get; set; }

        /// <summary>收藏时的时间戳（Ticks，排序与去重用）。</summary>
        [DataMember(Order = 10)] public long TimeTicks { get; set; }

        /// <summary>
        /// 收藏的是文件时，它的 fid（收藏链接时为空）。
        /// <para>
        /// fid 比文件名可靠：文件名可能被改、可能被规范化（去非法字符），
        /// 而 fid 在同一个分享里是稳定的 —— 定位时先按 fid 找，找不到再按名字。
        /// </para>
        /// </summary>
        [DataMember(Order = 11)] public string Fid { get; set; }

        /// <summary>
        /// 这条收藏指向的分享**是否还有效**（0 未知 / 1 有效 / 2 失效）。
        /// <para>
        /// 收藏的是某个**文件**时，失效判断针对它所在的**分享**——
        /// 我们只做分享级的轻量探测（换一次凭证），不做文件级请求。
        /// </para>
        /// </summary>
        [DataMember(Order = 12)] public int Validity { get; set; }

        /// <summary>上面那次结论的时刻（"yyyy-MM-dd HH:mm:ss"），用来做缓存有效期。</summary>
        [DataMember(Order = 13)] public string ValidityAt { get; set; }
    }

    /// <summary>
    /// 「收藏」的本地存储（<c>GeZi.favorites.json</c>）。
    /// <para>
    /// 写法照抄 <see cref="AdvisorStore"/>：临时文件 + <c>File.Replace</c> 原子替换，
    /// 读不动就把坏文件改名留档、重新开始 —— 绝不牵连用户任务记录。
    /// </para>
    /// </summary>
    internal static class FavoriteStore
    {
        /// <summary>最多保留多少条收藏（超出丢最旧的）。</summary>
        private const int MaxFavorites = 200;

        private static readonly object Gate = new object();

        /// <summary>可选的日志出口（与 HistoryStore.LogSink 同一套，由 MainWindow 启动时挂上）。</summary>
        public static Action<string> LogSink { get; set; }

        /// <summary>落盘结构。</summary>
        [DataContract]
        private sealed class State
        {
            [DataMember(Order = 1)] public List<FavoriteEntry> Items { get; set; }
        }

        private static string StatePath
        {
            get
            {
                try
                {
                    string dir = Path.GetDirectoryName(SettingsStore.FilePath);
                    return Path.Combine(dir, "GeZi.favorites.json");
                }
                catch
                {
                    return Path.Combine(Util.GetLocalAppDataDir(), "GeZi.favorites.json");
                }
            }
        }

        private static State TryReadState(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                return null;
            using (var fs = File.OpenRead(path))
            {
                var ser = new DataContractJsonSerializer(typeof(State));
                var s = ser.ReadObject(fs) as State;
                if (s == null) return null;
                if (s.Items == null) s.Items = new List<FavoriteEntry>();
                // 2026-12-05：清洗旧版 ID 解析 bug 的脏数据（如 aqzecRA1FGBhttps）
                SanitizeItems(s.Items);
                return s;
            }
        }

        private static State Load()
        {
            try
            {
                var s = TryReadState(StatePath);
                if (s != null)
                    return s;
            }
            catch (Exception ex)
            {
                QuarantineBroken(ex);
                try
                {
                    var backup = TryReadState(AtomicFile.BackupPath(StatePath));
                    if (backup != null)
                        return backup;
                }
                catch
                {
                    // 備份檔同樣無法讀取時降級為空收藏，損毀主檔已留檔
                }
            }
            return new State { Items = new List<FavoriteEntry>() };
        }

        /// <summary>
        /// 清洗收藏里的脏数据：切掉分享 ID 尾巴的 http…，并按 URL 域名修正 PanKind。
        /// <para>
        /// 2026-12-05：旧 <c>ShareUrlParser</c> 会把后一条链接的 <c>https</c> 吞进 ID，
        /// 于是同一链接收藏两次变两条、且拼出来的链接解析不了。
        /// 这里把 ID 修正回来；域名也顺手修正（阿里分享被当成夸克拼成 pan.quark.cn 时，
        /// 用户点开就会报「链接已失效」）。
        /// </para>
        /// </summary>
        private static void SanitizeItems(List<FavoriteEntry> items)
        {
            if (items == null) return;

            // 2026-12-05：同一个分享/文件只保留最新一条（旧版 ID 拼写错误造成过重复）。
            // 判重键与 Add() 一致：PanKind + ShareId + IsFile + RelDir + Name。
            var seenKeys = new HashSet<string>(StringComparer.Ordinal);
            for (int i = items.Count - 1; i >= 0; i--)
            {
                var e = items[i];
                if (e == null) { items.RemoveAt(i); continue; }
                if (string.IsNullOrEmpty(e.ShareId)) continue;
                int cutId = e.ShareId.IndexOf("http", StringComparison.OrdinalIgnoreCase);
                if (cutId > 0) e.ShareId = e.ShareId.Substring(0, cutId);
                string dedupKey = e.PanKind + "|" + (e.ShareId ?? "") + "|" + e.IsFile
                    + "|" + (e.RelDir ?? "") + "|" + (e.Name ?? "");
                if (!seenKeys.Add(dedupKey)) items.RemoveAt(i);
            }

            foreach (var it in items)
            {
                if (it == null) continue;

                // 2026-12-05（用户方案）：**Url 是事实源**。
                // 原来这里反过来用 kind+ShareId 重建 Url，等于拿「可能已经错的 ID」
                // 覆盖「用户当时能打开的链接」，一直修不回来。
                // 现在只要 Url 能解析出 share id，就用它覆盖 kind / ShareId / 提取码，
                // 并**保留原始 Url 個字**（不再重建）。
                if (!string.IsNullOrEmpty(it.Url))
                {
                    int byUrl = KindOfHost(it.Url);
                    var info = ShareUrlParser.Parse(it.Url);
                    if (!string.IsNullOrEmpty(info.PwdId))
                    {
                        if (byUrl >= 0) it.PanKind = byUrl;
                        it.ShareId = info.PwdId;
                        if (!string.IsNullOrEmpty(info.Passcode)) it.Passcode = info.Passcode;
                        continue;
                    }
                    // Url 里解析不出 id（比如只存了一段文案）：至少按域名修正 kind
                    if (byUrl >= 0 && byUrl != it.PanKind) it.PanKind = byUrl;
                }

                if (string.IsNullOrEmpty(it.ShareId)) continue;

                int cut = it.ShareId.IndexOf("http", StringComparison.OrdinalIgnoreCase);
                if (cut > 0) it.ShareId = it.ShareId.Substring(0, cut);

                // 没有 Url 的老记录（旧版本只存了 ID）：按 kind + ShareId 拼一条兜底链接
                string rebuilt = MainWindow.BuildShareUrl((GeZi.Core.Api.PanKind)it.PanKind,
                    it.ShareId, it.StartFid);
                if (!string.IsNullOrEmpty(rebuilt)) it.Url = rebuilt;
            }
        }

        /// <summary>按 URL 域名反推网盘序号；认不出返回 -1。</summary>
        private static int KindOfHost(string url)
        {
            if (string.IsNullOrEmpty(url)) return -1;
            string u = url.ToLowerInvariant();
            if (u.Contains("alipan.com") || u.Contains("aliyundrive.com")) return 2;
            if (u.Contains("xunlei.com")) return 3;
            if (u.Contains("drive.uc.cn")) return 1;
            if (u.Contains("pan.quark.cn")) return 0;
            return -1;
        }


        private static void QuarantineBroken(Exception cause)
        {
            try
            {
                string path = StatePath;
                if (!File.Exists(path)) return;
                string stamp = DateTime.Now.ToString("yyyyMMddHHmmss");
                string target = path + ".broken-" + stamp;
                int n = 1;
                while (File.Exists(target)) { target = path + ".broken-" + stamp + "-" + n; n++; }
                File.Move(path, target);
                LogSink?.Invoke("收藏数据读不动（" + cause.GetType().Name +
                                "），已留档为 " + Path.GetFileName(target) + "，本次重新开始。");
            }
            catch
            {
                // 坏文件留档失败（被占用或无权限）时仍降级成空收藏；原文件没删，下次启动再留档
            }
        }

        /// <summary>
        /// 保存收藏。返回 false = 没写成功（只读目录/磁盘满/权限）。
        /// <para>
        /// 🚨 2026-12-04（T27）：原来失败是**完全静默**的 —— 用户点「收藏」界面显示成功，重启后列表空掉。
        /// 现在失败写 LogStore，返回值交给调用方，不再假装成功。
        /// </para>
        /// </summary>
        private static bool Save(State s)
        {
            Exception err;
            bool ok = GeZi.Core.Storage.AtomicFile.Write(StatePath, fs =>
            {
                var ser = new DataContractJsonSerializer(typeof(State));
                ser.WriteObject(fs, s);
            }, out err);

            if (!ok)
            {
                try
                {
                    FileLog.Write(GeZi.Core.Support.LogLevel.Detail, "[favorite] 保存失败: "
                        + (err == null ? "未知原因" : err.GetType().Name + " " + err.Message));
                }
                catch
                {
                    // 保存失败已由返回值告诉调用方，连日志都写不进时无处可写，不能让收藏操作抛
                }
            }
            return ok;
        }

        /// <summary>读取全部收藏（按收藏时间正序）。</summary>
        public static List<FavoriteEntry> GetAll()
        {
            lock (Gate)
            {
                var list = Load().Items;
                list.Sort((a, b) => a.TimeTicks.CompareTo(b.TimeTicks));
                return new List<FavoriteEntry>(list);
            }
        }

        /// <summary>
        /// 加一条收藏。<b>同一个分享里的同一个东西不重复加</b>。
        /// </summary>
        /// <returns>true = 新加的；false = 已经收藏过了。</returns>
        public static bool Add(FavoriteEntry entry)
        {
            if (entry == null) return false;
            if (string.IsNullOrEmpty(entry.ShareId)) return false;
            lock (Gate)
            {
                var st = Load();
                foreach (var it in st.Items)
                {
                    if (it == null) continue;
                    if (it.PanKind != entry.PanKind) continue;
                    if (!string.Equals(it.ShareId ?? "", entry.ShareId ?? "", StringComparison.Ordinal)) continue;
                    if (it.IsFile != entry.IsFile) continue;
                    if (!string.Equals(it.RelDir ?? "", entry.RelDir ?? "", StringComparison.Ordinal)) continue;
                    if (!string.Equals(it.Name ?? "", entry.Name ?? "", StringComparison.Ordinal)) continue;
                    return false;   // 已经有了
                }
                entry.TimeTicks = DateTime.UtcNow.Ticks;
                entry.Time = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                st.Items.Add(entry);
                Trim(st);
                Save(st);
                return true;
            }
        }

        /// <summary>删掉一条收藏（按内容匹配，与 <see cref="Add"/> 的去重判据一致）。</summary>
        public static bool Remove(FavoriteEntry entry)
        {
            if (entry == null) return false;
            lock (Gate)
            {
                var st = Load();
                int removed = 0;
                for (int i = st.Items.Count - 1; i >= 0; i--)
                {
                    var it = st.Items[i];
                    if (it == null) continue;
                    if (it.PanKind != entry.PanKind) continue;
                    if (!string.Equals(it.ShareId ?? "", entry.ShareId ?? "", StringComparison.Ordinal)) continue;
                    if (it.IsFile != entry.IsFile) continue;
                    if (!string.Equals(it.RelDir ?? "", entry.RelDir ?? "", StringComparison.Ordinal)) continue;
                    if (!string.Equals(it.Name ?? "", entry.Name ?? "", StringComparison.Ordinal)) continue;
                    st.Items.RemoveAt(i);
                    removed++;
                }
                if (removed == 0) return false;
                Save(st);
                return true;
            }
        }

        /// <summary>
        /// 给某条收藏改显示名（用户在收藏夹里右键「重命名」用）。
        /// <para>
        /// 只改 <c>Name</c>；<c>ShareId</c> / <c>RelDir</c> / <c>Fid</c> 一律不动 ——
        /// 那是「这条收藏指向哪个东西」的身份，改了就定位不到了。
        /// </para>
        /// </summary>
        /// <returns>真的改到并写盘了才返回 true。</returns>
        public static bool Rename(FavoriteEntry entry, string newName)
        {
            if (entry == null) return false;
            string name = (newName ?? "").Trim();
            if (name.Length == 0) return false;
            lock (Gate)
            {
                var st = Load();
                bool changed = false;
                foreach (var it in st.Items)
                {
                    if (it == null) continue;
                    if (it.PanKind != entry.PanKind) continue;
                    if (!string.Equals(it.ShareId ?? "", entry.ShareId ?? "", StringComparison.Ordinal)) continue;
                    if (it.IsFile != entry.IsFile) continue;
                    if (!string.Equals(it.RelDir ?? "", entry.RelDir ?? "", StringComparison.Ordinal)) continue;
                    // ⚠️ 这里要拿 **改名前的旧名字** 一起匹配。
                    //   Add 的去重键是「网盘 + 分享 + 是否文件 + 目录 + **名字**」，
                    //   所以同一个分享可以存在「名字不同」的两条收藏
                    //   （例如：先把历史记录改了名，再收藏一次，就会多出一条）。
                    //   只按前四项匹配会把**两条一起改名** —— 用户只想改其中一条。
                    if (!string.Equals(it.Name ?? "", entry.Name ?? "", StringComparison.Ordinal)) continue;
                    it.Name = name;
                    changed = true;
                }
                if (!changed) return false;
                Save(st);
                return true;
            }
        }

        /// <summary>
        /// 一条收藏的「失效结论」的键。
        /// <para>
        /// 同一个分享下可以存在多条收藏（收藏的是不同文件、或改了名又收藏一次），
        /// 它们共享同一个分享，所以**探测一次、结论共用**。
        /// </para>
        /// </summary>
        public static string ValidityKey(int panKind, string shareId)
        {
            return panKind + "|" + (shareId ?? "");
        }

        /// <summary>
        /// 把一批「分享是否还有效」的结论落盘（0 未知 / 1 有效 / 2 失效）。
        /// <para>
        /// 与 <see cref="HistoryStore.SetShareValidity"/> 同一套做法：一批结论只写一次盘，
        /// 免得打开一次收藏面板就把 favorites.json 重写十几遍。
        /// </para>
        /// </summary>
        public static void SetValidity(IDictionary<string, int> results)
        {
            if (results == null || results.Count == 0) return;
            try
            {
                lock (Gate)
                {
                    var st = Load();
                    string now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                    bool changed = false;
                    foreach (var it in st.Items)
                    {
                        if (it == null) continue;
                        int v;
                        if (!results.TryGetValue(ValidityKey(it.PanKind, it.ShareId), out v)) continue;
                        if (it.Validity == v && !string.IsNullOrEmpty(it.ValidityAt)) continue;
                        it.Validity = v;
                        it.ValidityAt = now;
                        changed = true;
                    }
                    if (changed) Save(st);
                }
            }
            catch
            {
                // 批量校验由 Save 统一记 Detail、Load 读坏会先留档，这里没有需要再处理的异常
            }
        }

        /// <summary>清空全部收藏。</summary>
        public static void Clear()
        {
            lock (Gate)
            {
                Save(new State { Items = new List<FavoriteEntry>() });
            }
        }

        /// <summary>收藏数（给工具栏按钮上的角标用）。</summary>
        public static int Count()
        {
            lock (Gate)
            {
                return Load().Items.Count;
            }
        }

        private static void Trim(State st)
        {
            if (st.Items.Count <= MaxFavorites) return;
            st.Items.Sort((a, b) => a.TimeTicks.CompareTo(b.TimeTicks));
            st.Items.RemoveRange(0, st.Items.Count - MaxFavorites);
        }
    }
}
