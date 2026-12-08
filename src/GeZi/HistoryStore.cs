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
using System.Text;
using GeZi.Core.Api;
using GeZi.Core.Support;
using GeZi.Providers;
using GeZi.Providers.Quark;
using GeZi.Providers.Uc;
using GeZi.Providers.Aliyun;
using GeZi.Providers.Xunlei;
using GeZi.Providers.Shared;
using GeZi.Providers.Qr;

using GeZi.Services;
namespace GeZi
{
    /// <summary>一条下载历史记录。字段与 Python 版 records 对齐。</summary>
    [DataContract]
    public class HistoryRecord
    {
        [DataMember(Order = 1)] public string Name { get; set; }
        [DataMember(Order = 2)] public string Size { get; set; }     // 显示用文本（"1.23 GB"），与 Python 一致
        [DataMember(Order = 3)] public string Path { get; set; }     // 本地完整路径，供"打开/定位"
        [DataMember(Order = 4)] public string Status { get; set; }   // 完成 / 失败 / 已取消 ...
        [DataMember(Order = 5)] public string Time { get; set; }     // "yyyy-MM-dd HH:mm:ss"
    }

    /// <summary>
    /// 一条「解析过的分享」记录（按 <c>h</c> 唤出的历史面板用）。
    /// 那条是**下载**历史（记的是本地文件路径与大小），
    /// 这条记的是**分享**（pwd_id / 提取码），两者字段没有交集，混在一起两边都要判空。
    /// </summary>
    [DataContract]
    public class ShareHistoryEntry
    {
        [DataMember(Order = 1)] public string PwdId { get; set; }

        /// <summary>提取码；无码时为空串。</summary>
        [DataMember(Order = 2)] public string Passcode { get; set; }

        /// <summary>解析时进入的目录（带 fid 的分享链接才有意义，普通分享是 "0"）。</summary>
        [DataMember(Order = 3)] public string StartFid { get; set; }

        /// <summary>
        /// 面板里显示的名字：解析后根目录里的**第一个文件夹名**。
        /// 没有文件夹（分享根目录只有散文件）时退化成「（根目录）· N 个文件」。
        /// </summary>
        [DataMember(Order = 4)] public string Name { get; set; }

        /// <summary>上面那个名字是不是文件夹 —— 决定面板里用文件夹图标还是文件图标。</summary>
        [DataMember(Order = 5)] public bool IsFolder { get; set; }

        /// <summary>解析时刻。"yyyy-MM-dd HH:mm:ss"，与下载历史同一个格式。</summary>
        [DataMember(Order = 6)] public string Time { get; set; }

        /// <summary>
        /// 用户手动「置顶」的标记：置顶的始终排在最前，**不受后续解析的影响**。
        /// 那样只是把它挪到最前面一次，而且显示的时间
        /// 会变成谎话（明明是上周解析的，却写着"今天"）。
        /// </summary>
        [DataMember(Order = 7)] public bool Pinned { get; set; }

        /// <summary>
        /// 这条分享属于哪家网盘（<c>GeZi.Core.Api.PanKind</c> 的整数值，默认 0 = 夸克）。
        /// 历史面板要用它决定「失效校验」走哪套接口 —— 拿夸克客户端去探阿里分享
        /// 会一律抛异常，把好链接标成「已失效」。旧文件没有这个字段时反序列化为 0（夸克），
        /// 与加入这个字段之前的实际行为一致。
        /// </summary>
        [DataMember(Order = 8)] public int PanKind { get; set; }

        /// <summary>
        /// 上次校验出来的**有效性**结论，落盘保存：<c>0</c> = 还不知道，<c>1</c> = 有效，<c>2</c> = 已失效。
        /// <para>
        /// 🚨 2026-10-26 用户反馈「为什么只显示一次哪个链接失效了，后面再打开就不显示了」。
        /// 根因：原来结论只存在内存里（<c>_historyProbedAt</c> 只记时刻、不记结论），
        /// 面板一重建就是一批全新的行，标签默认 Collapsed；而 10 分钟缓存又让校验被跳过，
        /// 于是「第一次探测标红 → 关掉再开 → 什么都不显示」。
        /// 结论落盘之后，重开面板（甚至重启软件）都能立刻看到上次的判定。
        /// </para>
        /// 旧 state.json 没有这两个字段 → 反序列化成 0 / null，等价于「还没探过」，行为不变。
        /// </summary>
        [DataMember(Order = 9)] public int Validity { get; set; }

        /// <summary>上面那次结论的时刻（"yyyy-MM-dd HH:mm:ss"），用来做跨会话的缓存有效期。</summary>
        [DataMember(Order = 10)] public string ValidityAt { get; set; }

        /// <summary>
        /// 解析时用户粘的**原始链接**。
        /// <para>
        /// 2026-12-05：这是分享记录的唯一事实源。原来只存 PwdId + PanKind，
        /// 打开时靠 BuildShareUrl 重新拼 —— 一旦 ID 被污染或 kind 存错，
        /// 拼出来的就是「看着对、打不开」的链接。现在优先用它。
        /// </para>
        /// </summary>
        [DataMember(Order = 11)] public string Url { get; set; }
    }

    /// <summary>
    /// 下载历史 + 未完成任务记录 + 解析历史的持久化。
    /// 移植自 Python Flet 版的 `records`（历史，上限 200）与 `flet_pending`（未完成任务）。
    /// 两者原先都存在 core 的 state 里（同一个 state.json），这里合并成一个文件，
    /// 放在与配置同目录（`SettingsStore.FilePath` 的同级 `GeZi.state.json`），
    /// 保证便携（跟 exe 走）与可写回退（%LOCALAPPDATA%）行为一致。
    /// JSON 用 `DataContractJsonSerializer`（.NET Framework 自带，零 NuGet）。
    /// ⚠️ 不能用 `JavaScriptSerializer`：它所在的 System.Web.Extensions 依赖 System.Web，
    /// 而 **WPF 项目引用 System.Web 会导致 XAML 编译器找不到程序集**（实测 MC1000）。
    /// </summary>
    internal static class HistoryStore
    {
        private const int MaxRecords = 200;   // 与 Python Flet 版一致

        /// <summary>
        /// 解析历史的上限。比下载历史小得多：它是"最近打开过什么"，翻久了没意义，
        /// 而且每条都要在面板里画出来。
        /// </summary>
        private const int MaxShareHistory = 50;

        /// <summary>
        /// 整个 state.json 的读改写互斥锁。
        /// <para>
        /// 🚨 2026-10-28 补：这是项目里**唯一**没有锁的持久化点
        /// （<c>SettingsStore.IoLock</c>、<c>AccountStore.Locker</c>、<c>LogStore.Gate</c> 都有）。
        /// </para>
        /// <para>
        /// 竞态双方是真实存在的：
        /// ① <c>MainWindow.Pending.SyncPending</c> 在 UI 线程调 <c>SetPending</c>；
        /// ② <c>MainWindow.History</c> 里分享有效性校验跑在
        ///   <c>await Task.WhenAll(...).ConfigureAwait(false)</c> 之后的**线程池线程**上，
        ///   调 <c>SetShareValidity</c>。
        /// </para>
        /// <para>
        /// 每个方法都是「Load 整份 → 改一块 → Save 整份」，两份整表没有锁就会
        /// 后写者用**陈旧快照**覆盖前者 —— 表现就是「刚保存的未完成任务凭空消失」。
        /// </para>
        /// <para>
        /// 只锁**改**操作，不锁纯读（<c>GetHistory</c>/<c>GetPending</c> 等）：
        /// 读路径每次 Load 都从磁盘新建一个 State 对象，不存在共享可变对象；
        /// 而 Save 用 GUID 临时文件 + File.Replace 原子替换，读到的要么是旧版要么是新版。
        /// </para>
        /// </summary>
        private static readonly object Gate = new object();

        /// <summary>
        /// 可选的日志出口（由 <c>MainWindow</c> 启动时挂上）。
        /// 历史记录读坏属于「用户该知道」的事，但这个类本身不依赖任何 UI，
        /// 所以用可空回调，没挂就当哑巴。
        /// </summary>
        public static Action<string> LogSink { get; set; }

        [DataContract]
        private sealed class State
        {
            [DataMember(Order = 1)] public List<HistoryRecord> Records { get; set; }
            [DataMember(Order = 2)] public List<PendingTask> Pending { get; set; }
            /// <summary>解析历史。⚠️ 老 state.json 里没有这个字段 → 反序列化为 null，Load 里补空表。</summary>
            [DataMember(Order = 3)] public List<ShareHistoryEntry> Shares { get; set; }
        }

        private static string StatePath
        {
            get
            {
                try
                {
                    string dir = Path.GetDirectoryName(SettingsStore.FilePath);
                    return Path.Combine(dir, "GeZi.state.json");
                }
                catch
                {
                    return Path.Combine(Util.GetLocalAppDataDir(), "GeZi.state.json");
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
                if (s.Records == null) s.Records = new List<HistoryRecord>();
                if (s.Pending == null) s.Pending = new List<PendingTask>();
                if (s.Shares == null) s.Shares = new List<ShareHistoryEntry>();
                // 2026-12-05：清洗旧版分享 ID 解析 bug 留下的脏数据
                // （如 `aqzecRA1FGBhttps`），并把能推断的 PanKind 修正过来。
                SanitizeShares(s.Shares);
                // 状态文件里存的 Url/Token/Stoken/Passcode 是 DPAPI 密文；
                // 内存中恢复成明文，UI 与续传逻辑无需感知加密细节。
                DecryptSecrets(s);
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
                // 主檔讀取失敗時先嘗試從 .bak 復原，並將損毀的主檔留檔，避免覆蓋救回的資料。
                QuarantineBrokenState(ex);
                try
                {
                    var backup = TryReadState(AtomicFile.BackupPath(StatePath));
                    if (backup != null)
                        return backup;
                }
                catch
                {
                    // 備份檔同樣無法讀取時降級為空記錄，損毀主檔已留檔
                }
            }
            return new State
            {
                Records = new List<HistoryRecord>(),
                Pending = new List<PendingTask>(),
                Shares = new List<ShareHistoryEntry>(),
            };
        }

        /// <summary>
        /// 清洗解析历史里的脏数据。
        /// <para>
        /// 2026-12-05：旧版 <c>ShareUrlParser</c> 在连着粘两条链接时，会把后一条的
        /// <c>https</c> 吞进分享 ID（用户收藏里就有 `aqzecRA1FGBhttps`）。
        /// 这种 ID 拼出来的链接必定解析不了，而且对应的 PanKind 也可能是错的（阿里分享被当成夸克）。
        /// 这里把尾巴切掉，并按 ID 形状推断真正的网盘。
        /// </para>
        /// </summary>
        private static void SanitizeShares(List<ShareHistoryEntry> shares)
        {
            if (shares == null) return;
            foreach (var it in shares)
            {
                if (it == null || string.IsNullOrEmpty(it.PwdId)) continue;

                int cut = it.PwdId.IndexOf("http", StringComparison.OrdinalIgnoreCase);
                if (cut > 0) it.PwdId = it.PwdId.Substring(0, cut);

                // 只有当录入值不合法（默认 0 = 夸克）且 ID 形状指向其它一家时才推断，
                // 正常写入的 PanKind 不动。
                if (it.PanKind <= 0)
                {
                    int guessed = GuessPanKind(it.PwdId);
                    if (guessed != 0) it.PanKind = guessed;
                }
            }
        }

        /// <summary>
        /// 按分享 ID 的形状推断它属于哪家（仅用于修复老脏数据）：
        /// · 阿里：11 位 base62，含大写字母（aqzecRA1FGB）
        /// · 迅雷：纯数字
        /// · 夸克/UC：12 位小写十六进制 —— 与默认 0 一致，不用改
        /// </summary>
        private static int GuessPanKind(string shareId)
        {
            if (string.IsNullOrEmpty(shareId)) return 0;
            bool hasUpper = false, allDigit = true;
            foreach (char c in shareId)
            {
                if (char.IsUpper(c)) hasUpper = true;
                if (!char.IsDigit(c)) allDigit = false;
            }
            if (allDigit) return (int)PanKind.Xunlei;
            if (hasUpper && shareId.Length == 11) return (int)PanKind.Aliyun;
            return 0;
        }


        /// <summary>
        /// 把读不动的 <c>GeZi.state.json</c> 改名留档（<c>.broken-yyyyMMddHHmmss</c>）。
        /// 绝不覆盖已有的留档，失败就静默放弃 —— 这里本身已经在异常路径上，
        /// 再抛一次只会把问题放大成「连界面都打不开」。
        /// </summary>
        private static void QuarantineBrokenState(Exception cause)
        {
            try
            {
                string path = StatePath;
                if (!File.Exists(path)) return;

                string stamp = DateTime.Now.ToString("yyyyMMddHHmmss");
                string target = path + ".broken-" + stamp;
                int n = 1;
                while (File.Exists(target))
                {
                    target = path + ".broken-" + stamp + "-" + n;
                    n++;
                }
                File.Move(path, target);

                // 留档成功 → 之后写的都是新文件，不会覆盖用户原有记录。
                // 原始异常文本不写进日志（可能含路径），只记一句人话。
                LogSink?.Invoke("历史记录文件读不动（" + cause.GetType().Name +
                                "），已留档为 " + Path.GetFileName(target) + "，本次以空记录启动。");
            }
            catch
            {
                // 留档失败（文件被占用/无权限）：仍然降级成空状态，
                // 至少保证程序能启动；用户原文件没被删。
            }
        }

        /// <summary>
        /// 保存状态。返回 false = 没写进磁盘（已记日志）。
        /// <para>
        /// 🚨 2026-12-04（T27）：原来这里是裸 catch，写盘失败完全静默 ——
        /// 用户关掉软件再打开，任务列表和续传记录就凭空消失，日志里一个字都没有。
        /// 现在失败必须留痕，并把结果返回给调用方。
        /// </para>
        /// </summary>
        private static bool Save(State s)
        {
            string tmp = null;
            Action restore = null;
            try
            {
                string path = StatePath;
                // 唯一临时文件 + Flush(true) + 一次 Replace：
                // 旧实现“删原文件再 Move”，删除与移动之间断电会同时丢掉旧记录和新记录。
                tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                // 落盘前把敏感字段临时换成密文；finally 里立刻恢复内存明文。
                restore = EncryptSecrets(s);
                using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    var ser = new DataContractJsonSerializer(typeof(State));
                    ser.WriteObject(fs, s);
                    fs.Flush(true);
                }
                if (File.Exists(path))
                    File.Replace(tmp, path, AtomicFile.BackupPath(path), true);
                else
                    File.Move(tmp, path);
            }
            catch (Exception ex)
            {
                try { if (!string.IsNullOrEmpty(tmp)) File.Delete(tmp); } catch { /* 删不掉临时文件只会留下一个 .tmp 残片；state.json 未被覆盖（Replace/Move 之前失败才会进这里） */ }
                try { FileLog.Write(LogLevel.Detail, "[state] 保存失败: " + ex.GetType().Name + " " + ex.Message); } catch { /* 保存失败已返回 false 交给调用方，连日志都写不进时无处可写，不能反过来抛 */ }
                return false;
            }
            finally
            {
                if (restore != null)
                {
                    try { restore(); } catch { /* finally 里把临时密文字段还原成明文；还原失败时 ProtectField 对已加密值原样返回，下次 Save 不会二次加密 */ }
                }
            }
            return true;
        }

        // ---------------- 敏感字段加解密 ----------------
        //
        // 状态文件里 Url/Token/Stoken/Passcode 是可以直接换链的凭证，等价于密码；
        // 用与 Cookie 相同的 DPAPI（CurrentUser）加密。内存中保持明文，
        // 只在序列化那一刻临时替换，序列化结束立即还原。

        /// <summary>把密文字段解回明文。旧版明文（无 enc: 前缀）原样保留。</summary>
        private static void DecryptSecrets(State s)
        {
            if (s == null) return;
            if (s.Pending != null)
            {
                foreach (var p in s.Pending)
                {
                    if (p == null) continue;
                    p.Url = SecretProtector.UnprotectField(p.Url);
                    p.Token = SecretProtector.UnprotectField(p.Token);
                    p.Stoken = SecretProtector.UnprotectField(p.Stoken);
                    p.Passcode = SecretProtector.UnprotectField(p.Passcode);
                }
            }
            if (s.Shares != null)
            {
                foreach (var h in s.Shares)
                {
                    if (h == null) continue;
                    h.Passcode = SecretProtector.UnprotectField(h.Passcode);
                }
            }
        }

        /// <summary>
        /// 把敏感字段临时加密，返回“还原内存明文”的动作。
        /// 加密失败时字段置空 —— fail-closed：宁可不保存这条记录，也不落明文。
        /// </summary>
        private static Action EncryptSecrets(State s)
        {
            var restore = new List<Action>();
            if (s == null)
                return () => { };

            if (s.Pending != null)
            {
                foreach (var p in s.Pending)
                {
                    if (p == null) continue;
                    var item = p;
                    string url = item.Url, token = item.Token, stoken = item.Stoken, passcode = item.Passcode;
                    restore.Add(() =>
                    {
                        item.Url = url;
                        item.Token = token;
                        item.Stoken = stoken;
                        item.Passcode = passcode;
                    });
                    item.Url = SecureField(url);
                    item.Token = SecureField(token);
                    item.Stoken = SecureField(stoken);
                    item.Passcode = SecureField(passcode);
                }
            }

            if (s.Shares != null)
            {
                foreach (var h in s.Shares)
                {
                    if (h == null) continue;
                    var item = h;
                    string passcode = item.Passcode;
                    restore.Add(() => { item.Passcode = passcode; });
                    item.Passcode = SecureField(passcode);
                }
            }

            return () =>
            {
                foreach (var r in restore)
                {
                    try { r(); } catch { /* 每个字段的还原互相独立，某个失败不影响其它字段；未还原的那个保持密文，重新加密时原样返回 */ }
                }
            };
        }

        private static string SecureField(string plain)
        {
            if (string.IsNullOrEmpty(plain)) return plain;
            try { return SecretProtector.ProtectField(plain); }
            catch { return ""; }   // DPAPI 不可用 → 不写明文
        }

        // ---------------- 历史记录 ----------------

        public static List<HistoryRecord> GetHistory()
        {
            var s = Load();
            var list = new List<HistoryRecord>(s.Records);
            list.Reverse();   // 新的在前
            return list;
        }

        /// <summary>追加一条历史。超出上限时丢最旧的。</summary>
        public static void AddHistory(string name, string size, string path, string status)
        {
            lock (Gate)
            {
                var s = Load();
                s.Records.Add(new HistoryRecord
                {
                    Name = name,
                    Size = size,
                    Path = path,
                    Status = status,
                    Time = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                });
                if (s.Records.Count > MaxRecords)
                    s.Records.RemoveRange(0, s.Records.Count - MaxRecords);
                Save(s);
            }
        }

        public static void ClearHistory()
        {
            lock (Gate)
            {
                var s = Load();
                s.Records.Clear();
                Save(s);
            }
        }

        // ---------------- 解析历史（按 h 唤出的面板用） ----------------

        /// <summary>解析历史：**置顶的在最前**，其余按时间倒序（新的在前）。</summary>
        public static List<ShareHistoryEntry> GetShareHistory()
        {
            var s = Load();
            var list = new List<ShareHistoryEntry>(s.Shares);
            list.Reverse();   // 存储是"旧的在前"，给 UI 时翻成"新的在前"
            if (list.TrueForAll(x => !x.Pinned))
                return list;

            // 置顶的提到最前；两段内部都保持"新的在前"
            var result = list.FindAll(x => x.Pinned);
            result.AddRange(list.FindAll(x => !x.Pinned));
            return result;
        }

        /// <summary>
        /// 记一条解析历史。
        /// pwd_id 相同就把旧的删掉再插到**末尾**（= 最新）——
        /// 再解析一次同一条链接，只是让它回到列表最前面并更新名字/提取码/时间，
        /// 而不是堆出好几条一模一样的记录。
        /// ⚠️ 旧那条若被置顶过，要**把置顶状态带过来** —— 置顶是用户的显式选择，
        ///    不能因为他又点了一次这条链接就悄悄取消。
        /// </summary>
        public static void AddShareHistory(string pwdId, string passcode, string startFid,
            string name, bool isFolder, int panKind = 0, string url = null)
        {
            if (string.IsNullOrEmpty(pwdId)) return;
            try
            {
                lock (Gate)
                {
                var s = Load();
                bool wasPinned = false;
                for (int i = s.Shares.Count - 1; i >= 0; i--)
                {
                    if (string.Equals(s.Shares[i].PwdId, pwdId, StringComparison.Ordinal))
                    {
                        wasPinned = wasPinned || s.Shares[i].Pinned;
                        s.Shares.RemoveAt(i);
                    }
                }
                s.Shares.Add(new ShareHistoryEntry
                {
                    PwdId = pwdId,
                    Passcode = passcode ?? "",
                    StartFid = string.IsNullOrEmpty(startFid) ? "0" : startFid,
                    Name = name ?? "",
                    IsFolder = isFolder,
                    Pinned = wasPinned,
                    PanKind = panKind,
                    Url = url ?? "",
                    Time = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                });
                if (s.Shares.Count > MaxShareHistory)
                    s.Shares.RemoveRange(0, s.Shares.Count - MaxShareHistory);
                Save(s);
                }
            }
            catch
            {
                // Load 读坏会先留档成空状态、Save 失败自己记 Detail，这里没有需要再处理的异常
            }
        }

        /// <summary>置顶 / 取消置顶某条解析历史。</summary>
        public static void SetSharePinned(string pwdId, bool pinned)
        {
            if (string.IsNullOrEmpty(pwdId)) return;
            try
            {
                lock (Gate)
                {
                    var s = Load();
                    foreach (var e in s.Shares)
                    {
                        if (string.Equals(e.PwdId, pwdId, StringComparison.Ordinal))
                            e.Pinned = pinned;
                    }
                    Save(s);
                }
            }
            catch
            {
                // 置顶只改内存加一次 Save；Save 失败已在内部记 Detail，最坏是这次置顶重启后回退
            }
        }

        /// <summary>
        /// 把一批「分享是否有效」的校验结论落盘（0 未知 / 1 有效 / 2 失效）。
        /// <para>
        /// 一次探测可能同时得出好几条结论，这里**只写一次盘** —— 逐条 Save 会让
        /// state.json 在一个面板打开期间被反复重写（每条一次全量序列化）。
        /// </para>
        /// 找不到对应 pwd_id 的（面板期间被删了）直接忽略。
        /// </summary>
        public static void SetShareValidity(IDictionary<string, int> results)
        {
            if (results == null || results.Count == 0) return;
            try
            {
                lock (Gate)
                {
                var s = Load();
                string now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                bool changed = false;
                foreach (var e in s.Shares)
                {
                    int v;
                    if (e == null || e.PwdId == null) continue;
                    if (!results.TryGetValue(e.PwdId, out v)) continue;
                    if (e.Validity == v && !string.IsNullOrEmpty(e.ValidityAt)) continue;
                    e.Validity = v;
                    e.ValidityAt = now;
                    changed = true;
                }
                if (changed) Save(s);
                }
            }
            catch
            {
                // 批量结论一次写盘，Save 失败已在内部记 Detail；下次打开面板会重新校验
            }
        }

        /// <summary>删掉某条解析历史（按 pwd_id）。</summary>
        public static void RemoveShareHistory(string pwdId)
        {
            if (string.IsNullOrEmpty(pwdId)) return;
            try
            {
                lock (Gate)
                {
                    var s = Load();
                    for (int i = s.Shares.Count - 1; i >= 0; i--)
                    {
                        if (string.Equals(s.Shares[i].PwdId, pwdId, StringComparison.Ordinal))
                            s.Shares.RemoveAt(i);
                    }
                    Save(s);
                }
            }
            catch
            {
                // 删除同样走 Load 改 Save；Save 失败已在内部记 Detail，最坏是这条记录下次还在
            }
        }

        /// <summary>
        /// 给某条解析历史改个显示名（用户在右键菜单里「重命名」用）。
        /// <para>
        /// 只改 <c>Name</c> 这个**显示用的名字**，不动 pwd_id / 提取码 / 起始 fid ——
        /// 那几个是这条记录的「身份」，改了这条记录就再也点不开了。
        /// </para>
        /// </summary>
        /// <returns>真的改到并写盘了才返回 true。</returns>
        public static bool RenameShareHistory(string pwdId, string newName)
        {
            if (string.IsNullOrEmpty(pwdId)) return false;
            string name = (newName ?? "").Trim();
            if (name.Length == 0) return false;
            try
            {
                lock (Gate)
                {
                    var s = Load();
                    bool changed = false;
                    foreach (var e in s.Shares)
                    {
                        if (string.Equals(e.PwdId, pwdId, StringComparison.Ordinal))
                        {
                            e.Name = name;
                            changed = true;
                        }
                    }
                    if (changed) Save(s);
                    return changed;
                }
            }
            catch { return false; }
        }
        public static void ClearShareHistory()
        {
            lock (Gate)
            {
                var s = Load();
                s.Shares.Clear();
                Save(s);
            }
        }

        // ---------------- 未完成任务 ----------------

        public static List<PendingTask> GetPending()
        {
            return Load().Pending;
        }

        /// <summary>整体覆盖未完成任务列表（由 UI 在任务状态变化时调用）。</summary>
        public static void SetPending(List<PendingTask> pending)
        {
            lock (Gate)
            {
                var s = Load();
                s.Pending = pending ?? new List<PendingTask>();
                Save(s);
            }
        }

        public static void ClearPending()
        {
            lock (Gate)
            {
                var s = Load();
                s.Pending.Clear();
                Save(s);
            }
        }
    }

    /// <summary>
    /// 未完成任务的跨重启记录。
    /// 与 Python 的 flet_pending 对齐。字段经过一次扩充：早期版本只记 9 个字段，
    /// 不足以**重新取链**（续传必须重新申请直链，因为直链带时效签名）。
    /// 现在补齐了 <see cref="FromShare"/> / <see cref="Fid"/> / <see cref="Token"/> /
    /// <see cref="PwdId"/> / <see cref="Stoken"/> / <see cref="Passcode"/>，
    /// 使启动时可以**不依赖原界面上下文**地重走"取链 → 续传"。
    /// 新增字段一律用 <c>Order &gt; 9</c>，且旧文件没有这些字段时反序列化为默认值
    /// （DataContractJsonSerializer 允许缺字段），保证向后兼容。
    /// </summary>
    [DataContract]
    public class PendingTask
    {
        [DataMember(Order = 1)] public string Name { get; set; }
        [DataMember(Order = 2)] public string Dest { get; set; }
        [DataMember(Order = 3)] public string Url { get; set; }
        [DataMember(Order = 4)] public string Fid { get; set; }
        [DataMember(Order = 5)] public string Token { get; set; }
        [DataMember(Order = 6)] public bool FromShare { get; set; }
        [DataMember(Order = 7)] public long Size { get; set; }
        [DataMember(Order = 8)] public bool StreamPlay { get; set; }
        [DataMember(Order = 9)] public string Status { get; set; }

        // ---- 以下为续传所需（Order ≥ 10），旧记录里缺省 = 默认值 ----

        /// <summary>分享链接的 pwd_id —— 分享模式下重取链要用。</summary>
        [DataMember(Order = 10)] public string PwdId { get; set; }

        /// <summary>分享的 stoken（取链凭证）—— 分享模式下重取链要用。</summary>
        [DataMember(Order = 11)] public string Stoken { get; set; }

        /// <summary>分享提取码；无码时为空串。</summary>
        [DataMember(Order = 12)] public string Passcode { get; set; }

        /// <summary>该任务的相对目录（用于重建目标路径，保持目录结构）。</summary>
        [DataMember(Order = 13)] public string RelDir { get; set; }

        /// <summary>
        /// 分享链接的进入目录 fid（带 fid 的分享链接才有意义，普通分享是 "0"）。
        /// 自动重解析分享时的**起点**：从它开始逐级展开找目标文件。
        /// </summary>
        [DataMember(Order = 15)] public string StartFid { get; set; }

        /// <summary>
        /// 文件在分享内的**完整相对目录**（相对 <see cref="StartFid"/>，不是相对浏览目录）。
        /// 仅供重解析分享时逐级定位文件用。
        /// ⚠️ 与 <see cref="RelDir"/> 的分工：RelDir 相对"下载时浏览的目录"，决定本地
        /// Dest 路径（保持既有语义不变）；ShareRelDir 相对"分享进入点"，只服务重解析。
        /// </summary>
        [DataMember(Order = 16)] public string ShareRelDir { get; set; }

        /// <summary>内容哈希；重启后续传仍用同一组期望值校验。</summary>
        [DataMember(Order = 17)] public string Md5 { get; set; }
        [DataMember(Order = 18)] public string Sha1 { get; set; }
        [DataMember(Order = 19)] public string Sha256 { get; set; }

        /// <summary>写入模式是否为"边下边播"（独立分片+边合并）。</summary>
        [DataMember(Order = 14)] public bool StreamPlayMode { get; set; }

        /// <summary>
        /// 该任务来自哪个网盘。旧记录没有这个字段 → 反序列化得到 0 = 夸克，
        /// 正好是历史数据的真实来源，所以天然向后兼容。
        /// <para>续传时据此决定用哪个客户端重取直链，避免拿夸克客户端去请求 UC/阿里/迅雷。</para>
        /// </summary>
        [DataMember(Order = 20)] public int PanKindValue { get; set; }

        // ==================== 2026-11-03：续传信息补全（Order > 20） ====================
        // 🚨 为什么必须加这几项：原来只有 FromShare 一个 bool，却要表达**三种**语义 ——
        //    ① 夸克/UC 免转存分享（要 pwd_id + stoken + share_fid_token）；
        //    ② 夸克/UC 转存后取链（按新 fid 取，不需要 stoken）；
        //    ③ 阿里/迅雷分享（provider 内部自己转存，**不需要 share_id**）。
        //    一个 bool 分不清，续传就会判错分支 → 必然失败。
        //    而且**原始分享链接从来没存过**，PwdId 一丢就永远找不回来。
        // ⚠️ 全部 Order > 20 且旧文件缺这些字段时反序列化为默认值，向后兼容。
        // ⚠️ FromShare 必须**继续正确赋值**：它同时是「旧代码读新记录」的兼容桥梁。

        /// <summary>
        /// 这条任务的**来源类型**（见 <see cref="PendingSource"/>）。
        /// <para>
        /// 旧记录没有这个字段 → 反序列化得 0（OwnDrive）。
        /// 所以读取时**必须**走 <see cref="ResolveSource"/>，它会结合 FromShare/PanKindValue 推导，
        /// 不能直接用这个字段。
        /// </para>
        /// </summary>
        [DataMember(Order = 21)] public int Source { get; set; }

        /// <summary>
        /// 原始分享链接（完整 URL，含提取码若有）。
        /// <para>
        /// 🚨 这是「百分百能续传」的关键兜底：PwdId / stoken 都会过期或丢失，
        /// 但只要还有**原始链接**，就能重新解析分享、重新拿全套凭证。
        /// 旧记录里没有 → 空串，此时只能靠 PwdId。
        /// </para>
        /// </summary>
        [DataMember(Order = 22)] public string ShareUrl { get; set; }

        /// <summary>
        /// 转存后的文件 fid（分享已转存到自己网盘时才有值）。
        /// <para>
        /// 夸克/UC 走「转存→取直链」时，真正的文件在用户网盘里，
        /// 取链要用**这个** fid 而不是分享里的原 fid。
        /// </para>
        /// </summary>
        [DataMember(Order = 23)] public string SavedFid { get; set; }

        /// <summary>
        /// 上一次续传失败的真实原因（人话，直接显示在界面上）。
        /// <para>
        /// 原来失败原因只在日志里闪一下，用户重开软件后什么都看不到，
        /// 只知道「这条不能续传」却不知道为什么。落盘后界面能直接告诉他。
        /// </para>
        /// </summary>
        [DataMember(Order = 24)] public string ResumeHint { get; set; }

        /// <summary>
        /// 任务创建时刻（本地时间 ticks，UTC 基准的 DateTime.Ticks + 本地偏移已折算）。
        ///
        /// <para>
        /// 2026-11-05 新增：续传界面按「今天 / 昨天 / 更早」分组用。
        /// 记的是**任务入队时刻**，不是「最后一次保存快照的时刻」——
        /// 后者在 .geziresume 的 <c>saved</c> 行里，一个下了三天的任务它永远显示今天。
        /// </para>
        /// <para>
        /// 用 <c>long</c> 而不是 <c>DateTime</c>：DataContractJsonSerializer 对
        /// DateTime 的序列化格式在不同运行时下不稳定，ticks 是纯数字最可靠。
        /// 旧记录缺这个字段 → 反序列化得 0，界面归到「更早」，不会误判成今天。
        /// </para>
        /// </summary>
        [DataMember(Order = 25)] public long CreatedAtTicks { get; set; }

        /// <summary>
        /// 这条任务属于**哪个账号**（同一家网盘可能有多个账号）。
        /// <para>
        /// 🚨🚨 2026-11-14 修「换账号之后续传串号」：
        /// 原来 25 个字段里只有 <see cref="PanKindValue"/> 记「哪家网盘」，
        /// **没有任何字段记「哪个账号」**。而续传时取链用的是
        /// 「当前这一家的当前账号」（<c>PendingDownloadCookie</c>）——
        /// 于是你换成同网盘的另一个账号去续传旧任务，软件会拿**新账号的凭证**
        /// 去取旧账号的文件 → 必然取不到，或者更糟：取到了另一个账号里的同名文件。
        /// </para>
        /// <para>
        /// 值是 <c>AccountStore.StableCookieFingerprint(那家网盘的凭证)</c> ——
        /// 夸克/UC 是 <c>pus:xxx</c>，阿里/迅雷是 <c>dev:xxx</c>（设备号，续期不变）。
        /// 旧记录缺这个字段 → 空串，此时不校验（保持旧行为，不能把老任务判死）。
        /// </para>
        /// </summary>
        [DataMember(Order = 26)] public string AccountTag { get; set; }

        /// <summary>
        /// 上次下载用的直链 + 请求头的**加密快照**（见 <c>LinkSnapshot</c>）。
        /// <para>
        /// 续传时一律重新取链，可取链要网盘接口可用 —— 断网、维护、分享失效、账号被切，
        /// 任何一条都会让已下 90% 的任务彻底动不了，而直链和头当时就在手上。
        /// 存下来之后这些情况能先用存量链把剩下的下完；链过期会如实 403，不判死。
        /// </para>
        /// <para>
        /// 存的是凭证（Cookie），所以**必须**是 <see cref="GeZi.Core.Support.SecretProtector"/>
        /// 的密文；解不开（换机器/换用户）就当没有，不影响正常取链。
        /// 旧记录缺这个字段 → 空串，行为与以前一致。
        /// </para>
        /// </summary>
        [DataMember(Order = 27)] public string LinkSnapshot { get; set; }

        /// <summary>按本地日期返回分组标签。判据只在 Core 的 PendingDateGroup 里有一份。</summary>
        public string DateGroupLabel()
        {
            return GeZi.Core.Support.PendingDateGroup.Label(CreatedAtTicks);
        }

        /// <summary>分组排序键。判据只在 Core 的 PendingDateGroup 里有一份。</summary>
        public int DateGroupOrder()
        {
            return GeZi.Core.Support.PendingDateGroup.Order(CreatedAtTicks);
        }

        /// <summary>
        /// 解析出**真正**的来源类型（兼容旧记录）。
        /// <para>
        /// 旧记录 <see cref="Source"/> 恒为 0，必须从 FromShare + PanKindValue 推导：
        /// <list type="bullet">
        /// <item>FromShare=false → 我的网盘（自有文件）；</item>
        /// <item>FromShare=true + 阿里/迅雷 → provider 自己转存；</item>
        /// <item>FromShare=true + 夸克/UC + 有 SavedFid → 已转存；</item>
        /// <item>FromShare=true + 夸克/UC + 无 SavedFid → 免转存。</item>
        /// </list>
        /// </para>
        /// </summary>
        public PendingSource ResolveSource()
        {
            // 新记录直接采信（>0 说明是明确写过的）
            if (Source > 0)
                return (PendingSource)Source;

            // 2026-12-05：判据合一到 PendingSourceRules（写侧 MainWindow.ResolvePendingSource
            // 与读侧这里原来是两份实现，注释都写着「必须一致」，但一份用魔数 2/3、
            // 一份用 LinkRoutePolicy —— 同一个事实的两份拷贝，迟早分叉）。
            return PendingSourceRules.From(FromShare, PanKindValue, SavedFid);
        }

        /// <summary>
        /// 是否具备"可自动重取链"的完整信息。
        /// 免转存（游客直链）任务缺 stoken/token，重启后无法重取 → 不可续传。
        /// </summary>
        public bool CanResume
        {
            get
            {
                // 判据已抽到 GeZi.Core 的 ResumePolicy（纯函数，自检可直接覆盖）。
                // 🚨 2026-11-02 撤销 2026-11-01 的 Size<=0 禁选 —— 那两个理由都是错的：
                //   ① 「AllocateThreads 按大小分配，Size=0 分不到合理值」：
                //      错。ThreadAllocator 对未知大小会退回平分，n==1 时直接给满。
                //   ② 「续传时 TotalBytes 与 0 对不上」：
                //      错。那个 totalBytes 来自引擎自己 GetFileSize() 探测，与本字段无关。
                //   ⇒ 禁选纯属自伤：用户「刚点下载、还没写盘就重启」时 Size 必然是 0，
                //      于是被挡住、标「需重新解析」，用户以为续传坏了，实际是被我拦了。
                // 必须把 PanKindValue 一起传进去：阿里/迅雷的分享任务不需要 stoken
                //（取链在 provider 内部完成），用统一判据会把它们误判成不可续传。
                return Check().Can;
            }
        }

        /// <summary>
        /// 续传可行性**完整检查**（能不能 + 为什么 + 怎么办）。
        /// <para>界面直接用它拿到「原因」和「下一步」，不用再自己拼文案。</para>
        /// </summary>
        public GeZi.Core.Models.ResumePolicy.ResumeCheckResult Check()
        {
            return GeZi.Core.Models.ResumePolicy.Check(
                Dest, Fid, FromShare, Token, PwdId, Stoken, PanKindValue, ShareUrl);
        }
    }
}
