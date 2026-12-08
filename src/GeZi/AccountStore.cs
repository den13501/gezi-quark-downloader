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
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Serialization;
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
    /// <summary>
    /// 一个「本机保存的账号」档案。
    ///
    /// 移植自 Python Flet 版的账号档案机制：登录成功后把 cookie / 昵称 / 最近使用时间
    /// 各存一份到 accounts/ 目录，之后就能在列表里一键切换，不用重新扫码。
    /// </summary>
    public class AccountProfile
    {
        /// <summary>账号稳定标识（夸克接口返回的 uid/account_id）。同一账号固定，用于去重与文件名。</summary>
        public string Key { get; set; } = "";

        /// <summary>显示昵称。取不到时回退到账号标识。</summary>
        public string Nick { get; set; } = "";

        /// <summary>登录 Cookie（明文，落盘前由 Store 用 DPAPI 加密）。</summary>
        public string Cookie { get; set; } = "";

        /// <summary>最近使用时间（UTC）。用于按「最近使用」倒序排列。</summary>
        public DateTime LastUsedUtc { get; set; }

        /// <summary>
        /// 这个档案属于哪个网盘（<c>PanKind</c> 的整数值：Quark=0 / Uc=1 / Aliyun=2 / Xunlei=3）。
        ///
        /// <para>
        /// 老档案没有这个节点，反序列化后就是 0（= Quark）—— 加这个字段之前的版本
        /// 只存过夸克/UC 账号，默认成 Quark 正好符合当时的实际情况，不会误判。
        /// </para>
        /// </summary>
        public int PanKind { get; set; }

        /// <summary>
        /// 是否是**这家网盘**当前在用的账号（同一家只有一个为 true）。
        /// <para>
        /// 老档案没有这个节点 → 反序列化后是 false；启动时由
        /// <see cref="AccountStore.EnsurePrimaryFlags"/> 给每家补一个，
        /// 所以界面上不会出现「有账号但没有主账号」的中间态。
        /// </para>
        /// </summary>
        public bool IsPrimary { get; set; }

        /// <summary>用户自己起的备注名（留空则显示昵称）。同一家网盘两个账号昵称相同时靠它区分。</summary>
        public string Remark { get; set; } = "";

        /// <summary>
        /// 账号头像 URL（登录时接口给的；取不到为空）。账号列表用它显示头像，空则回退网盘缩写块。
        /// </summary>
        public string AvatarUrl { get; set; } = "";

        /// <summary>
        /// 接口给的**真实账号 id**（阿里 <c>user_id</c> / 迅雷 <c>sub</c>）。
        /// <para>
        /// 🚨 2026-12-06 修「同一个阿里账号冒出两份档案」：查重原来只比
        /// <see cref="StableCookieFingerprint(string, string)"/>，而新档案的指纹是
        /// 「调用方传入的 accountId → <c>aid:xxx</c>」，扫旧档案时却没传 accountId，
        /// 阿里的 <c>rt:</c>/<c>at:</c> 凭证串里也没有 id ⇒ 旧档案只能算出 <c>raw:xxx</c>。
        /// 两个指纹永远不相等 → 查重落空 → 「同名不同号」分支给 Key 加后缀 → 新建一份。
        /// 现在把这个 id 一起落盘，查重时先比它，再比指纹。
        /// </para>
        /// </summary>
        public string AccountId { get; set; } = "";

        [XmlIgnore]
        public string DisplayName => string.IsNullOrEmpty(Nick) ? Key : Nick;

        /// <summary>
        /// 档案里有加密凭据，但本机解不开（换了电脑 / 换了 Windows 用户 / 系统重装）。
        /// <para>
        /// 🚨 DPAPI 是**跟用户账户 + 机器绑定**的：换机后密文还在，但
        /// <c>SecretProtector.Unprotect</c> 只会返回空串、不抛异常。
        /// 老代码只判「Cookie 和 Key 都空才跳过」，于是这类档案照样列在账号列表里，
        /// 用户点进去才发现每个操作都失败，却看不出是「凭据废了」还是「网盘抽风」。
        /// 这个标记让界面能直接写「凭据已失效，请重新登录」。
        /// </para>
        /// </summary>
        [XmlIgnore]
        public bool CredentialUnreadable { get; set; }

        /// <summary>界面上实际显示的名字：有备注用备注，否则用昵称。</summary>
        [XmlIgnore]
        public string Caption => string.IsNullOrEmpty(Remark) ? DisplayName : Remark;
    }

    /// <summary>
    /// 多账号档案的读写。设计上刻意「失败不抛」——账号档案属于锦上添花的功能，
    /// 任何一个文件读坏了都不应该影响主流程（登录、下载）。
    ///
    /// 存储布局（与 Flet 版保持一致，方便两边互认）：
    /// <code>
    ///   {数据目录}/accounts/{key}.xml      每个账号一份档案
    ///   {数据目录}/GeZi.config.xml         默认指针 = 当前账号（SettingsStore 负责）
    /// </code>
    /// 档案放子目录避免把数据目录糊满一堆文件。
    /// </summary>
    public static class AccountStore
    {
        private static readonly XmlSerializer Ser = new XmlSerializer(typeof(AccountProfile));
        private static readonly object Locker = new object();

        /// <summary>账号档案目录。与 SettingsStore 同根，保证便携/回退策略一致。</summary>
        public static string AccountsDir
        {
            get
            {
                string root = Path.GetDirectoryName(SettingsStore.FilePath) ?? AppDomain.CurrentDomain.BaseDirectory;
                return Path.Combine(root, "accounts");
            }
        }

        /// <summary>把账号标识转成安全的文件名片段（去掉非法字符并限长），对应 Flet 的 _account_safe。</summary>
        public static string SafeKey(string key)
        {
            if (string.IsNullOrEmpty(key))
                return "account";
            var sb = new StringBuilder(key.Length);
            foreach (char c in key)
            {
                if (c < 0x20 || c == '\\' || c == '/' || c == ':' || c == '*' ||
                    c == '?' || c == '"' || c == '<' || c == '>' || c == '|')
                    continue;
                sb.Append(c);
            }
            var s = sb.ToString().Trim().Trim('.', ' ');
            if (s.Length > 40)
                s = s.Substring(0, 40);
            return s.Length == 0 ? "account" : s;
        }

        /// <summary>
        /// 档案文件路径（**带网盘前缀**）。
        /// <para>
        /// 2026-10-25 改：原来是裸 <c>{key}.xml</c>，结果是不同网盘的账号挤在同一个
        /// 命名空间里 —— 实测踩过：<c>阿里云盘.xml</c> 与 <c>dove.xml</c> 都存着
        /// <c>PanKind=0</c>（夸克），在夸克账号列表里显示成两个来路不明的账号，
        /// 而且切换时可能把阿里的 Cookie 交给夸克客户端。
        /// </para>
        /// <para>
        /// 现在文件名带上 <c>PanKind</c> 整数前缀，四家的档案互不干扰；
        /// 旧的无前缀文件由 <see cref="MigrateLegacyFiles"/> 在启动时自动迁移。
        /// </para>
        /// </summary>
        /// <summary>
        /// 网盘子目录名。
        /// <para>
        /// 🚨 用户 2026-10-25 指定：<c>accounts/</c> 下按网盘建子目录，名字用
        /// <c>quark</c> / <c>uc</c> / <c>aliyun</c> / <c>xunlei</c>。
        /// </para>
        /// <para>
        /// 🚨🚨 <b>目录名就是归属的唯一权威</b>。账号文件放在哪家目录里就属于哪家，
        /// 读取时一律用目录覆盖档案内部的 <c>PanKind</c> 字段 —— 这样即使字段写错、
        /// 老档案迁移出错、昵称撞车（同一个昵称在夸克和 UC 各有一个账号），也
        /// <b>物理上不可能</b>把 A 家的 Cookie 列进 B 家的账号列表。
        /// </para>
        /// </summary>
        public static string KindDir(int panKind)
        {
            switch (panKind)
            {
                case 1: return "uc";
                case 2: return "aliyun";
                case 3: return "xunlei";
                default: return "quark";
            }
        }

        /// <summary>某家网盘的账号目录。</summary>
        public static string KindDirPath(int panKind)
            => Path.Combine(AccountsDir, KindDir(panKind));

        private static string ProfilePath(int panKind, string key)
            => Path.Combine(KindDirPath(panKind), SafeKey(key) + ".xml");

        /// <summary>旧版（根目录 + 数字前缀 <c>{kind}-{key}.xml</c>）的档案路径，只用于迁移。</summary>
        private static string LegacyPrefixedPath(int panKind, string key)
            => Path.Combine(AccountsDir, panKind + "-" + SafeKey(key) + ".xml");

        /// <summary>旧版（根目录 + 无前缀 <c>{key}.xml</c>）的档案路径，只用于读取与迁移。</summary>
        private static string LegacyProfilePath(string key)
            => Path.Combine(AccountsDir, SafeKey(key) + ".xml");

        /// <summary>判断一个文件名是不是旧版无前缀档案（新版是 <c>{数字}-{key}.xml</c>）。</summary>
        private static bool IsLegacyFileName(string fileName)
        {
            string bare = Path.GetFileNameWithoutExtension(fileName);
            int dash = bare.IndexOf('-');
            if (dash <= 0)
                return true;
            for (int i = 0; i < dash; i++)
                if (bare[i] < '0' || bare[i] > '9')
                    return true;
            return false;
        }

        /// <summary>
        /// 保存/更新一个账号档案。close 时把同一标识的旧档案覆盖（不递增），
        /// 不同账号标识不同 → 各自独立，同名也不冲突。
        /// </summary>
        /// <summary>
        /// 阿里/迅雷：把本家目录里「同一个账号」的历史重复档案收敛成一份。
        /// <para>
        /// 🚨 2026-12-06（用户实测：阿里只有 1 个账号，account 列表里却排了三个、
        /// 目录里实际堆了 6 份）：这两家的凭证**每次续期都会变**，而阿里凭证串里
        /// 没有账号 id（迅雷有 sub，但网页登录早期版本也没解析出来），
        /// 于是「指纹」只能退回整串凭证 → 每续期一次就被当成新账号 → 每次登录都
        /// 走「同名不同号」分支加后缀、再建一份。删也删不干净：删完下一次心跳续期又长出来。
        /// </para>
        /// <para>
        /// 清理规则（保守）：
        /// <list type="bullet">
        /// <item>AccountId 相同、key 不同 → 同一账号的重复，删；</item>
        /// <item>AccountId 为空的**历史档案**、昵称与这次登录相同 → 视为同一账号的残留，删；</item>
        /// <item>带用户备注的档案**不删**（备注是用户手输的唯一数据，宁可留一份重复）；</item>
        /// <item>保留 <paramref name="keepKey"/> 那一份。</item>
        /// </list>
        /// </para>
        /// </summary>
        /// <returns>删掉的份数（0 = 没有重复）。</returns>
        /// <summary>
        /// 启动时收敛阿里/迅雷的历史重复档案（同一昵称只留一份）。
        /// <para>
        /// 🚨 2026-12-06（用户：「我的阿里云盘里为什么会有三个账号，明明我只登录了一个」）：
        /// 旧版每次续期都会把同一个账号建成新档案（阿里凭证串里没有账号 id，
        /// 指纹退回整串凭证 → 每次续期算出一个新账号）。<see cref="Save(string, string, string, int, string)"/>
        /// 那边已经改成同昵称归并、不再新增，但**已经存在的重复不会自己消失** ——
        /// 这里在启动时收敛一次，保留优先级：有备注 &gt; 有 AccountId &gt; 主账号 &gt; 最近使用。
        /// </para>
        /// <para>
        /// 只动阿里/迅雷：夸克/UC 的 `__uid`/`__pus` 是稳定身份，重复只可能是真·两个账号。
        /// </para>
        /// </summary>
        /// <returns>收敛掉的份数（0 = 没有重复）。</returns>
        public static int DedupeAllProviderAccounts()
        {
            int removed = 0;
            foreach (var kind in new[] { (int)PanKind.Aliyun, (int)PanKind.Xunlei })
            {
                lock (Locker)
                {
                    try
                    {
                        string dir = KindDirPath(kind);
                        if (!Directory.Exists(dir))
                            continue;

                        var list = new List<AccountProfile>();
                        foreach (var f in Directory.GetFiles(dir, "*.xml"))
                        {
                            var o = LoadRaw(f);
                            if (o != null && !string.IsNullOrEmpty(o.Key))
                                list.Add(o);
                        }

                        var groups = new Dictionary<string, List<AccountProfile>>(StringComparer.Ordinal);
                        foreach (var a in list)
                        {
                            // 昵称为空的档案不参与归并 —— 没有判断依据时宁可不动。
                            if (string.IsNullOrEmpty(a.Nick))
                                continue;
                            List<AccountProfile> g;
                            if (!groups.TryGetValue(a.Nick, out g))
                            {
                                g = new List<AccountProfile>();
                                groups[a.Nick] = g;
                            }
                            g.Add(a);
                        }

                        foreach (var g in groups.Values)
                        {
                            if (g.Count <= 1)
                                continue;

                            g.Sort((x, y) =>
                            {
                                int c = (!string.IsNullOrEmpty(y.Remark)).CompareTo(!string.IsNullOrEmpty(x.Remark));
                                if (c != 0) return c;
                                c = (string.IsNullOrEmpty(y.AccountId) ? 0 : 1)
                                    .CompareTo(string.IsNullOrEmpty(x.AccountId) ? 0 : 1);
                                if (c != 0) return c;
                                c = y.IsPrimary.CompareTo(x.IsPrimary);
                                if (c != 0) return c;
                                return y.LastUsedUtc.CompareTo(x.LastUsedUtc);
                            });

                            for (int i = 1; i < g.Count; i++)
                            {
                                try
                                {
                                    var dupPath = ProfilePath(kind, g[i].Key);
                                    File.Delete(dupPath);
                                    try { string bak = AtomicFile.BackupPath(dupPath); if (File.Exists(bak)) File.Delete(bak); } catch { /* 清理重複檔案的備份失敗只會殘留 .bak，不影響主檔移除 */ }
                                    removed++;
                                }
                                catch { /* 删除失败的那一份会留到下个启动再试；不影响保留下来的那一份 */ }
                            }
                        }
                    }
                    catch
                    {
                        // 收敛失败只是多留几份历史档案，不影响登录与列表展示
                    }
                }
            }
            return removed;
        }

        public static int DedupeSameAccount(int panKind, string keepKey, string stableId, string nick)
        {
            if (string.IsNullOrEmpty(keepKey))
                return 0;
            int removed = 0;
            lock (Locker)
            {
                try
                {
                    string dir = KindDirPath(panKind);
                    if (!Directory.Exists(dir))
                        return 0;
                    string keepPath = ProfilePath(panKind, keepKey);
                    foreach (var f in Directory.GetFiles(dir, "*.xml"))
                    {
                        if (string.Equals(Path.GetFullPath(f), Path.GetFullPath(keepPath), StringComparison.OrdinalIgnoreCase))
                            continue;
                        var o = LoadRaw(f);
                        if (o == null || string.IsNullOrEmpty(o.Key))
                            continue;
                        // 用户手动改过备注的档案不自动删 —— 先留给人自己判断。
                        if (!string.IsNullOrEmpty(o.Remark))
                            continue;

                        bool sameId = !string.IsNullOrEmpty(stableId)
                            && !string.IsNullOrEmpty(o.AccountId)
                            && string.Equals(o.AccountId, stableId, StringComparison.Ordinal);
                        bool legacySame = string.IsNullOrEmpty(o.AccountId)
                            && !string.IsNullOrEmpty(nick)
                            && !string.IsNullOrEmpty(o.Nick)
                            && string.Equals(o.Nick, nick, StringComparison.Ordinal);
                        if (!sameId && !legacySame)
                            continue;

                        File.Delete(f);
                        try { string bak = AtomicFile.BackupPath(f); if (File.Exists(bak)) File.Delete(bak); } catch { /* 清理重複檔案的備份失敗只會殘留 .bak，不影響主檔移除 */ }
                        removed++;
                    }
                }
                catch (Exception ex)
                {
                    WriteAccountErrorLog(panKind, keepKey, "清理重复档案", ex);
                }
            }
            return removed;
        }

        /// <summary>
        /// 更新已有档案的头像 URL（登录时顺手写；找不到档案就忽略）。
        /// <para>
        /// 单独一个方法而不是给 <c>Save</c> 加参数：头像可能来自登录之后的第二次接口
        /// （夸克要过 OpenSSL 桥、PRovider 要等 <c>/v2/user/get</c>），
        /// 不想为了一个展示字段把 4 个调用点的签名全改一遍。
        /// </para>
        /// </summary>
        public static void UpdateAvatar(int panKind, string key, string avatarUrl)
        {
            if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(avatarUrl))
                return;
            lock (Locker)
            {
                try
                {
                    string path = ProfilePath(panKind, key);
                    if (!File.Exists(path))
                        return;
                    var p = LoadRaw(path);
                    if (p == null || string.Equals(p.AvatarUrl, avatarUrl, StringComparison.Ordinal))
                        return;
                    p.AvatarUrl = avatarUrl;

                    string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        Ser.Serialize(fs, p);
                        fs.Flush(true);
                    }
                    File.Replace(tmp, path, AtomicFile.BackupPath(path), true);
                }
                catch (Exception ex) { WriteAccountErrorLog(panKind, key, "更新头像", ex); }
            }
        }

        public static void Save(string key, string nick, string cookie)
        {
            Save(key, nick, cookie, 0);
        }

        /// <summary>
        /// 保存/更新一个账号档案，并记下它属于哪个网盘。
        ///
        /// <para>
        /// <paramref name="panKind"/> 用 <c>PanKind</c> 的整数值。必须存 ——
        /// 否则「切换账号」时无从知道这个 Cookie 该交给哪家的客户端
        /// （夸克 Cookie 交给迅雷客户端 = 必然登录失败）。
        /// </para>
        /// </summary>
        public static void Save(string key, string nick, string cookie, int panKind)
        {
            Save(key, nick, cookie, panKind, null);
        }

        /// <summary>
        /// 同上，并带上**账号 id**（阿里 <c>user_id</c> / 迅雷 <c>sub</c>）。
        /// <para>
        /// 有了它，同一个账号无论换设备还是换登录方式，指纹都不变 ——
        /// 档案查重才真的能认出「这是同一个人」。没给时退回凭证串解析。
        /// </para>
        /// </summary>
        public static void Save(string key, string nick, string cookie, int panKind, string accountId)
        {
            if (string.IsNullOrEmpty(key))
                return;
            lock (Locker)
            {
                try
                {
                    Directory.CreateDirectory(AccountsDir);

                    // 🚨 同一账号不要重复建档：先按「稳定指纹」找有没有已存在的档案，
                    //    有就沿用它的 Key 覆盖写。否则每次登录（昵称/AccountSig 拿不到时
                    //    会回退成别的字符串）都会新建一份，账号列表里就会冒出好几个
                    //    「名字不同的同一个自己」—— 实测踩过三条。
                    string fp = StableCookieFingerprint(cookie, accountId);
                    // 真实账号 id（有就直接用；没有就从凭证串里解析，和指纹用的是同一份判据）
                    string stableId = !string.IsNullOrEmpty(accountId)
                        ? accountId
                        : AccountIdOf(cookie ?? "");
                    if (!string.IsNullOrEmpty(fp))
                    {
                        try
                        {
                            // 🚨 只在**本家目录**里查重：跨网盘比对毫无意义，
                            //    夸克和 UC 的 Cookie 结构一模一样（都是 __pus/__puus），
                            //    跨目录比对会把两家账号误判成同一个。
                            string kindDir = KindDirPath(panKind);
                            if (Directory.Exists(kindDir))
                            {
                                foreach (var f in Directory.GetFiles(kindDir, "*.xml"))
                                {
                                    var old = LoadRaw(f);
                                    if (old == null || string.IsNullOrEmpty(old.Key))
                                        continue;
                                    // ① 先比真实账号 id —— 阿里/迅雷的凭证串里没有 id，
                                    //    只有这条能把「同一个账号」认出来（见 AccountProfile.AccountId 的注释）。
                                    if (!string.IsNullOrEmpty(stableId)
                                        && !string.IsNullOrEmpty(old.AccountId)
                                        && string.Equals(old.AccountId, stableId, StringComparison.Ordinal))
                                    {
                                        key = old.Key;
                                        break;
                                    }
                                    string oldPlain = SecretProtector.Unprotect(old.Cookie);
                                    if (StableCookieFingerprint(oldPlain) != fp)
                                        continue;
                                    key = old.Key;      // 沿用旧档案的 Key，覆盖同一份文件
                                    break;
                                }
                            }
                        }
                        // 2026-12-04（T40）：原来这里是裸 catch，查重失败会静默退化成
                        // 「同名不同号」——正是历史上冒出重复账号的根因之一。必须留日志。
                        catch (Exception ex) { WriteAccountErrorLog(panKind, key, "查重(指纹)", ex); }
                    }

                    Directory.CreateDirectory(KindDirPath(panKind));
                    string profilePath = ProfilePath(panKind, key);
                    // 🚨🚨 2026-12-06：阿里/迅雷**永远不要**靠凭证指纹区分账号。
                    //   这两家的凭证每次续期都会变；阿里凭证串里没有账号 id，
                    //   指纹只能退回整串凭证 ⇒ 每续期一次就算出一个新账号 ⇒
                    //   下面「同名不同号」分支给它加后缀、再建一份（用户实测目录里堆了 6 份同一个阿里账号）。
                    //   所以：本家已有**同名**档案时直接复用它，不新增。
                    //   有 AccountId 且相同的优先（迅雷能精确区分时仍然精确）。
                    if ((panKind == (int)PanKind.Aliyun || panKind == (int)PanKind.Xunlei)
                        && !string.IsNullOrEmpty(nick))
                    {
                        try
                        {
                            string mergeDir = KindDirPath(panKind);
                            if (Directory.Exists(mergeDir))
                            {
                                string bestKey = null;
                                bool bestIdMatch = false;
                                foreach (var mf in Directory.GetFiles(mergeDir, "*.xml"))
                                {
                                    var mo = LoadRaw(mf);
                                    if (mo == null || string.IsNullOrEmpty(mo.Key)) continue;
                                    if (!string.IsNullOrEmpty(mo.Nick)
                                        && !string.Equals(mo.Nick, nick, StringComparison.Ordinal))
                                        continue;

                                    bool idMatch = !string.IsNullOrEmpty(stableId)
                                        && !string.IsNullOrEmpty(mo.AccountId)
                                        && string.Equals(mo.AccountId, stableId, StringComparison.Ordinal);
                                    if (idMatch) { bestKey = mo.Key; bestIdMatch = true; break; }
                                    if (bestKey == null || (mo.IsPrimary && !bestIdMatch))
                                        bestKey = mo.Key;
                                }
                                if (!string.IsNullOrEmpty(bestKey))
                                {
                                    key = bestKey;
                                    profilePath = ProfilePath(panKind, key);
                                }
                            }
                        }
                        catch (Exception ex) { WriteAccountErrorLog(panKind, key, "同昵称归并", ex); }
                    }

                    // 🚨 2026-10-28：同名不同号 —— 必须在这里挡住，否则直接销毁一个账号。
                    //   夸克/UC 的 Key 来自 client.AccountSig（每号唯一），但阿里/迅雷的
                    //   Key 来自**昵称**，而迅雷网页登录拿不到真实昵称，恒为「迅雷用户」。
                    //   于是第二个迅雷账号算出来的 Key 与第一个完全相同 → 写到同一个
                    //   accounts/xunlei/迅雷用户.xml → 前一个账号被物理覆盖，用户列表里
                    //   只剩一个。这里在「该路径已存在、但指纹不同」时给 Key 加稳定短后缀。
                    try
                    {
                        if (!string.IsNullOrEmpty(fp) && File.Exists(profilePath))
                        {
                            var exist = LoadRaw(profilePath);
                            if (exist != null)
                            {
                                string existFp = StableCookieFingerprint(
                                    SecretProtector.Unprotect(exist.Cookie));
                                bool sameAccountId = !string.IsNullOrEmpty(stableId)
                                    && !string.IsNullOrEmpty(exist.AccountId)
                                    && string.Equals(exist.AccountId, stableId, StringComparison.Ordinal);
                                if (!sameAccountId && !string.IsNullOrEmpty(existFp) && existFp != fp)
                                {
                                    string suffix = ShortFingerprint(fp);
                                    string candidate = key + "-" + suffix;
                                    int n = 2;
                                    while (File.Exists(ProfilePath(panKind, candidate)))
                                    {
                                        var c = LoadRaw(ProfilePath(panKind, candidate));
                                        // 撞到的是同一个账号（同一份凭证）→ 就用它，不要新建
                                        if (c != null && StableCookieFingerprint(
                                                SecretProtector.Unprotect(c.Cookie)) == fp)
                                            break;
                                        candidate = key + "-" + suffix + "-" + n;
                                        n++;
                                    }
                                    key = candidate;
                                    profilePath = ProfilePath(panKind, key);
                                }
                            }
                        }
                    }
                    catch (Exception ex) { WriteAccountErrorLog(panKind, key, "查重(设备号)", ex); }

                    // 🚨🚨 2026-11-07 修「阿里/迅雷冒出好多个相同账号」的第二条根因：
                    //   StableCookieFingerprint 在老凭证里提取不到设备号时会退回
                    //   "raw:" + 整串凭证；而阿里的 access_token 两小时过期、
                    //   迅雷的 refresh_token 单次有效 —— 同一个账号每续期一次
                    //   就算出一个新指纹，上面的查重全部落空，接着「同名不同号」
                    //   分支给 Key 加短后缀，于是 accounts/aliyun/ 堆 2 份、
                    //   accounts/xunlei/ 堆 3 份（用户实测截图）。
                    //
                    //   正解：当指纹是 "raw:" 兜底（= 没拿到稳定设备号）时，
                    //   **不再按凭证内容区分账号**，改为按「本家已有档案」归并：
                    //   优先复用本家主账号的 Key，其次复用本家任意一份同名档案的 Key。
                    //   ⚠️ 绝不删除任何已有档案（用户数据不动）；只是停止继续新增。
                    //   ⚠️ 只对阿里/迅雷这类「凭证会轮换」的网盘生效；
                    //      夸克/UC 的 __pus/__uid 指纹是稳定的，走原来的精确查重。
                    if (fp.StartsWith("raw:", StringComparison.Ordinal)
                        && (panKind == (int)PanKind.Aliyun || panKind == (int)PanKind.Xunlei))
                    {
                        try
                        {
                            string kindDir2 = KindDirPath(panKind);
                            if (Directory.Exists(kindDir2))
                            {
                                string bestKey = null;
                                bool bestPrimary = false;
                                foreach (var f2 in Directory.GetFiles(kindDir2, "*.xml"))
                                {
                                    var o = LoadRaw(f2);
                                    if (o == null || string.IsNullOrEmpty(o.Key)) continue;
                                    // 同名（Nick 相同）才归并，避免把两个真不同的账号并成一份。
                                    if (!string.IsNullOrEmpty(nick) && !string.IsNullOrEmpty(o.Nick)
                                        && !string.Equals(o.Nick, nick, StringComparison.Ordinal))
                                        continue;
                                    if (bestKey == null || (o.IsPrimary && !bestPrimary))
                                    {
                                        bestKey = o.Key;
                                        bestPrimary = o.IsPrimary;
                                    }
                                }
                                if (!string.IsNullOrEmpty(bestKey))
                                {
                                    key = bestKey;
                                    profilePath = ProfilePath(panKind, key);
                                }
                            }
                        }
                        catch
                        {
                            // 归并扫描失败就按指纹算出的 key 继续建新档案，代价只是可能多一份档案，不会丢账号
                        }
                    }

                    var p = LoadRaw(profilePath) ?? new AccountProfile { Key = key };
                    p.Key = key;
                    if (!string.IsNullOrEmpty(nick))
                        p.Nick = nick;
                    p.Cookie = SecretProtector.Protect(cookie ?? "");
                    p.PanKind = panKind;
                    if (!string.IsNullOrEmpty(stableId))
                        p.AccountId = stableId;
                    p.LastUsedUtc = DateTime.UtcNow;

                    // 主账号标记：老档案沿用原值；新档案在「本家还没有主账号」时自动补位。
                    // 这样第一次登录某家网盘就自然有主账号，不会出现空窗。
                    if (!p.IsPrimary && !HasPrimaryFlag(panKind))
                        p.IsPrimary = true;

                    string tmp = profilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        Ser.Serialize(fs, p);
                        fs.Flush(true);
                    }
                    if (File.Exists(profilePath))
                        File.Replace(tmp, profilePath, AtomicFile.BackupPath(profilePath), true);
                    else
                        File.Move(tmp, profilePath);

                    // 落盘后收敛同账号的重复档案（阿里/迅雷凭证轮换产生的历史残留）。
                    // 必须在写完之后做：keepKey 就是刚写的那份，删别的不会动到它。
                    if (panKind == (int)PanKind.Aliyun || panKind == (int)PanKind.Xunlei)
                    {
                        int dup = DedupeSameAccount(panKind, key, stableId, nick);
                        if (dup > 0)
                            WriteAccountErrorLog(panKind, key, "重复档案已收敛",
                                new InvalidOperationException("删掉了 " + dup + " 份同一账号的历史档案"));
                    }

                    // 迁移：同一个 key 的旧版档案（根目录下带前缀 / 无前缀）已经没用了，删掉避免重复。
                    try
                    {
                        foreach (var legacy in new[] { LegacyPrefixedPath(panKind, key), LegacyProfilePath(key) })
                        {
                            if (!File.Exists(legacy))
                                continue;
                            var old = LoadRaw(legacy);
                            if (old == null)
                                File.Delete(legacy);
                            else if (old.PanKind == panKind ||
                                     string.Equals(Path.GetFileName(legacy), panKind + "-" + SafeKey(key) + ".xml",
                                                   StringComparison.OrdinalIgnoreCase))
                                File.Delete(legacy);
                        }
                    }
                    catch
                    {
                        // 旧档案清理是迁移收尾；删不掉只会在根目录留一份过期文件，新档案已原子替换落盘
                    }
                }
                catch (Exception ex)
                {
                    // 档案写失败不影响本次登录，但**必须留痕** ——
                    // 原来这里是裸 catch 全吞，于是「登录成功但档案没写进去」彻底无据可查，
                    // 下次启动账号列表里没有这家，用户以为登丢了、只能重登。
                    LogSaveFailure(panKind, key, ex);
                }
            }
        }

        /// <summary>
        /// 从 Cookie 里取「账号稳定指纹」。
        /// <para>
        /// 🚨 2026-10-25 实测：同一个夸克账号被存了三份档案（dove / 雨过晴 / 阿里云盘），
        /// 三份 Cookie 的整串哈希都不一样 —— 因为 <c>__puus</c> 是约 3 小时轮换一次的短效令牌，
        /// 每次保存都不相同。但 <c>__pus</c> / <c>__uid</c> / <c>ctoken</c> 是**长效且稳定**的。
        /// </para>
        /// <para>
        /// 所以判断「是不是同一个账号」只能看稳定字段，不能看整串 Cookie，
        /// 否则同一账号每保存一次就多一份档案，账号列表里就会冒出好几个名字不同的自己。
        /// </para>
        /// </summary>
        public static string StableCookieFingerprint(string cookie)
        {
            return StableCookieFingerprint(cookie, null);
        }

        /// <summary>
        /// 同上，但允许调用方**直接给出账号 id**（例如阿里的 <c>user_id</c> ——
        /// 它不在凭证串里，只能从接口响应拿）。给了就用它，比任何解析都可靠。
        /// </summary>
        public static string StableCookieFingerprint(string cookie, string accountId)
        {
            // 🚨 2026-11-22：判据只剩**一份**实现，在 GeZi.Core.Support.AccountIdentity。
            //
            //   这里原来自己写了一套（账号 id / Cookie 字段 / 设备号 / 整串凭证），
            //   而续传校验那边的 ComputeAccountTag 是另一套 —— 两份判据各改各的，
            //   11-03「迅雷每次续期就多一个账号」与 11-14「同账号续传被误判成换账号」
            //   都是只改了其中一份造成的。而且旧版只认 `xlrec:{json}` 形态，
            //   网页登录的 `xlrec:at|rt|sub|dev|cap` 一概解析不出来 →
            //   指纹退回「整串凭证」（含两小时轮换的 access_token）→ 每次续期都换一个人。
            //   现在统一走 AccountIdentity，账号 id（sub）优先，设备号只做兜底。
            return GeZi.Core.Support.AccountIdentity.Fingerprint(cookie, accountId);
        }

        /// <summary>这个凭证串属于哪个账号（稳定 id）；取不到返回空串。</summary>
        public static string AccountIdOf(string credential)
        {
            string id = GeZi.Core.Support.AccountIdentity.AccountIdFrom(credential);
            return id ?? "";
        }

        /// <summary>
        /// 从阿里/迅雷的凭证串里提取**稳定的设备标识**（账号指纹用）。
        /// <para>
        /// 为什么要单独抽：这两家的凭证是 token 串（不是 Cookie），
        /// 而 token 每次续期都变；设备标识却固定不变，是唯一可靠的「同一账号」判据。
        /// </para>
        /// <para>
        /// 支持的格式（都是本项目自己写入的，见 ApplyProviderLoginAsync）：
        /// <list type="bullet">
        /// <item><c>xlrec:{json}</c> —— 迅雷网页登录的整套凭证，json 里有 device_id</item>
        /// <item><c>rt:...</c> / <c>at:...</c> —— 阿里的令牌（不含设备号，返回空）</item>
        /// <item>形如 <c>key=value; key=value</c> —— 兼容按 Cookie 风格存的老数据</item>
        /// </list>
        /// </para>
        /// </summary>
        /// <summary>
        /// 供界面层用的设备号提取（用于生成稳定的账号 Key）。
        /// <para>
        /// 🚨 2026-11-03：阿里/迅雷的账号名拿不到，必须靠设备号区分不同账号，
        /// 否则四个迅雷账号会算出同一个 Key。
        /// </para>
        /// </summary>
        public static string ExtractDeviceIdForDisplay(string credential)
            => ExtractDeviceId(credential);

        private static string ExtractDeviceId(string credential)
        {
            // 见 AccountIdentity.DeviceIdFrom 的注释：网页登录的凭证是
            // `xlrec:at|rt|sub|dev|cap` 形态，原来这里只认 JSON，于是恒解析出空设备号。
            return GeZi.Core.Support.AccountIdentity.DeviceIdFrom(credential);
        }

        /// <summary>从一段 JSON 文本里抠出某个字符串字段（不引序列化器，容错优先）。</summary>

        /// <summary>
        /// 把稳定指纹压成 8 位十六进制短码，用于「同名不同号」时区分档案文件名。
        /// <para>
        /// 用 FNV-1a 而不是 SHA：这里只要**稳定且够散**，不承担任何安全职责
        /// （指纹本身已经是明文凭证的派生值，短码只用来避免文件名相撞）。
        /// </para>
        /// </summary>
        private static string ShortFingerprint(string fingerprint)
        {
            if (string.IsNullOrEmpty(fingerprint))
                return "0";
            unchecked
            {
                uint h = 2166136261u;
                foreach (char ch in fingerprint)
                {
                    h ^= ch;
                    h *= 16777619u;
                }
                return h.ToString("x8");
            }
        }

        /// <summary>
        /// 用「接口返回的真实昵称」修正档案里存的昵称。
        /// <para>
        /// 🚨 2026-10-25 实测发现的历史脏数据：<c>accounts/uc/101051704151.xml</c> 里
        /// <c>Nick</c> 写的是「雨过晴」（那是夸克账号的昵称），而 UC 接口实测返回的是
        /// <c>dove</c>；夸克那份 <c>百云.xml</c> 反而被写成了 <c>dove</c>。原因是早期
        /// 「当前登录昵称」只有一个全局槽位，四家轮流登录时互相覆盖，脏值又被 Save 固化。
        /// </para>
        /// <para>
        /// 目录改造只保证「A 家的 Cookie 不会列进 B 家」，管不了昵称写错。所以每次
        /// 登录态实测通过（<c>ValidatePanSessionsAsync</c>）都拿真实昵称回写一次，
        /// 脏数据会自愈，用户不用手动点「切换」。
        /// </para>
        /// </summary>
        /// <param name="panKind">网盘（只看这一家的子目录，绝不跨家比对）。</param>
        /// <param name="cookie">刚刚验证通过的那份凭证。</param>
        /// <param name="nick">接口返回的真实昵称；空值不覆盖（接口偶尔不给昵称）。</param>
        public static void UpdateNickByCookie(int panKind, string cookie, string nick)
        {
            if (string.IsNullOrEmpty(cookie) || string.IsNullOrEmpty(nick))
                return;
            string fp = StableCookieFingerprint(cookie);
            if (string.IsNullOrEmpty(fp))
                return;
            lock (Locker)
            {
                try
                {
                    string kindDir = KindDirPath(panKind);
                    if (!Directory.Exists(kindDir))
                        return;
                    foreach (var f in Directory.GetFiles(kindDir, "*.xml"))
                    {
                        var p = LoadRaw(f);
                        if (p == null || string.IsNullOrEmpty(p.Key))
                            continue;
                        string plain = SecretProtector.Unprotect(p.Cookie);
                        if (StableCookieFingerprint(plain) != fp)
                            continue;
                        if (string.Equals(p.Nick, nick, StringComparison.Ordinal))
                            return;   // 已经是对的，不重写文件
                        p.Nick = nick;
                        p.PanKind = panKind;
                        string tmp = f + "." + Guid.NewGuid().ToString("N") + ".tmp";
                        using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        {
                            Ser.Serialize(fs, p);
                            fs.Flush(true);
                        }
                        File.Replace(tmp, f, AtomicFile.BackupPath(f), true);
                        return;
                    }
                }
                catch
                {
                    // 昵称修正失败不影响登录
                }
            }
        }

        /// <summary>读取全部账号档案（四家全读），按「最近使用」倒序（最近用的在前）。</summary>
        public static List<AccountProfile> LoadAll()
        {
            return LoadAll(null);
        }

        /// <summary>
        /// 读取账号档案，按「最近使用」倒序。
        /// <para>
        /// 🚨🚨 <paramref name="only"/> 有值时<b>只读那一家网盘的子目录</b>
        /// （<c>accounts/quark/</c>、<c>accounts/uc/</c> …），这是「账号绝不串」的
        /// 根本保证：另一家的文件连打开都不会打开，谈不上误判。
        /// </para>
        /// <para>
        /// 读到的每一条都用<b>目录名覆盖</b> <see cref="AccountProfile.PanKind"/>，
        /// 档案内部那个字段只作参考 —— 老档案缺这个节点时默认是 0（夸克），
        /// 若拿它当真就会把 UC / 阿里的账号显示进夸克列表。
        /// </para>
        /// </summary>
        public static List<AccountProfile> LoadAll(PanKind? only)
        {
            var list = new List<AccountProfile>();
            lock (Locker)
            {
                try
                {
                    // 先把根目录下遗留的旧版档案搬进各自子目录，再统一按目录读。
                    MigrateLegacyFiles();

                    var kinds = new List<int>();
                    if (only.HasValue)
                        kinds.Add((int)only.Value);
                    else
                    {
                        kinds.Add((int)PanKind.Quark);
                        kinds.Add((int)PanKind.Uc);
                        kinds.Add((int)PanKind.Aliyun);
                        kinds.Add((int)PanKind.Xunlei);
                    }

                    foreach (int k in kinds)
                    {
                        string dir = KindDirPath(k);
                        if (!Directory.Exists(dir))
                            continue;
                        foreach (var f in Directory.GetFiles(dir, "*.xml"))
                        {
                            var p = LoadRaw(f);
                            if (p == null)
                                continue;
                            // 密文存在但解不开 = DPAPI 换了机器/用户。先记下来，别当成「本来就没凭据」。
                            bool hadBlob = !string.IsNullOrEmpty(p.Cookie);
                            p.Cookie = SecretProtector.Unprotect(p.Cookie);
                            if (hadBlob && string.IsNullOrEmpty(p.Cookie))
                                p.CredentialUnreadable = true;
                            if (string.IsNullOrEmpty(p.Cookie) && string.IsNullOrEmpty(p.Key))
                                continue;
                            p.PanKind = k;   // 目录即权威
                            list.Add(p);
                        }
                    }
                }
                catch
                {
                    // 目录读不到就返回已收集的
                }
            }
            // 去重：同一个 (网盘, key) 只留最近使用的那份（迁移过程中可能出现两份）。
            // 再按**账号稳定指纹**去重：同一账号被存成多个不同 key 的档案是历史遗留
            // （实测「dove / 雨过晴 / 阿里云盘」三条其实是同一个夸克账号，
            // 只有 __puus 不同 —— 那是约 3 小时轮换一次的短效令牌）。
            var dedup = new List<AccountProfile>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seenCred = new HashSet<string>(StringComparer.Ordinal);
            foreach (var p in list.OrderByDescending(x => x.LastUsedUtc))
            {
                string id = p.PanKind + "\u0001" + (p.Key ?? "");
                if (!seen.Add(id))
                    continue;
                string credFp = p.PanKind + "\u0001" + StableCookieFingerprint(p.Cookie);
                if (!string.IsNullOrEmpty(p.Cookie) && !seenCred.Add(credFp))
                    continue;
                dedup.Add(p);
            }
            dedup.Sort((a, b) => b.LastUsedUtc.CompareTo(a.LastUsedUtc));

            // 🚨🚨 2026-11-03 修「主账号标记停在很久以前那个账号上」：
            //   用户实测：迅雷 4 个档案里，标着「主账号」的是 2026-10-30 那份，
            //   而他实际在用的是 2026-11-02 那份 —— 界面上看起来像「没标主账号」。
            //
            //   根因：SetPrimary 只在**登录成功**时调用（MainWindow.Account.cs），
            //   而阿里/迅雷的续期是自动的，续期后不会调 SetPrimary →
            //   标记永远停在第一次登录的那份档案上。
            //
            //   修法：这里做**兜底纠正** —— 如果标记的那份不是最近使用的，
            //   就把标记转移到最近使用的那份。
            //   ⚠️ 只在这一家**只有一份**档案时无害；多份时「最近使用的就是主账号」
            //      也符合直觉（主账号 = 我上次用的那个）。
            if (dedup.Count > 1)
            {
                var primary = dedup.FirstOrDefault(x => x.IsPrimary);
                // dedup 已按 LastUsedUtc 降序，第一份就是最近使用的
                if (primary != null && !ReferenceEquals(primary, dedup[0]))
                {
                    // 内存里先改对（界面立刻正确），落盘交给 SetPrimary
                    primary.IsPrimary = false;
                    dedup[0].IsPrimary = true;
                    try { SetPrimary((int)dedup[0].PanKind, dedup[0].Key); } catch { /* 内存里的主账号标记已改对（界面立即正确）；落盘失败时下次 LoadAll 会按最近使用再纠正一次 */ }
                }
                else if (primary == null)
                {
                    dedup[0].IsPrimary = true;
                    try { SetPrimary((int)dedup[0].PanKind, dedup[0].Key); } catch { /* 本家原本没有主账号：内存已补上标记；落盘失败时下次 LoadAll 仍会按最近使用补，界面这次已正确 */ }
                }
            }
            return dedup;
        }

        /// <summary>
        /// 把根目录下遗留的旧版档案搬进各自网盘子目录。
        /// <para>
        /// 两种旧形态：
        /// <list type="bullet">
        /// <item><c>{kind}-{key}.xml</c> —— 数字前缀就是当时的归属，直接采信；</item>
        /// <item><c>{key}.xml</c> —— 没有前缀，只能读档案里的 <c>PanKind</c>（老档案缺省 0）。</item>
        /// </list>
        /// 只在目标不存在时改名；失败一律忽略（档案是锦上添花，下次启动再试）。
        /// 调用时持有 <see cref="Locker"/>。
        /// </para>
        /// </summary>
        private static void MigrateLegacyFiles()
        {
            string root = AccountsDir;
            if (!Directory.Exists(root))
                return;
            string[] files;
            try { files = Directory.GetFiles(root, "*.xml"); }
            catch { return; }

            foreach (var f in files)
            {
                var p = LoadRaw(f);
                if (p == null)
                    continue;

                string bare = Path.GetFileNameWithoutExtension(f);
                int kind = p.PanKind;
                string key = p.Key ?? "";

                if (!IsLegacyFileName(f))
                {
                    // {kind}-{key}.xml：前缀就是权威归属
                    int dash = bare.IndexOf('-');
                    int parsed;
                    if (int.TryParse(bare.Substring(0, dash), out parsed) &&
                        parsed >= (int)PanKind.Quark && parsed <= (int)PanKind.Xunlei)
                        kind = parsed;
                    if (string.IsNullOrEmpty(key))
                        key = bare.Substring(dash + 1);
                }
                else if (string.IsNullOrEmpty(key))
                {
                    key = bare;
                }

                if (string.IsNullOrEmpty(key))
                    continue;

                try
                {
                    string target = ProfilePath(kind, key);
                    if (string.Equals(target, f, StringComparison.OrdinalIgnoreCase))
                        continue;
                    Directory.CreateDirectory(KindDirPath(kind));
                    if (File.Exists(target))
                        File.Delete(f);            // 新档案已存在 → 旧的是重复的，直接清掉
                    else
                        File.Move(f, target);      // 旧档案搬进子目录
                }
                catch
                {
                    // 迁移失败不影响使用，下次启动再试
                }
            }
        }

        /// <summary>
        /// 按 Cookie 的稳定指纹，在本家网盘的档案目录里反查它属于哪个账号。找不到返回空串。
        ///
        /// <para>
        /// 🚨 2026-11-22：Cookie 续期落盘时用这个方法确定归属。
        /// 不能拿全局的 <c>CurrentAccountKey</c> 去猜 —— 那是「登录身份」，
        /// 而此刻在续期的可能是另一个正在浏览的账号（方案 A 允许两者不一致），
        /// 猜错就会把 A 的 Cookie 写进 B 的档案里，账号列表直接串掉。
        /// </para>
        /// </summary>
        public static string FindKeyByCookie(int panKind, string cookie)
        {
            string fp = StableCookieFingerprint(cookie);
            if (string.IsNullOrEmpty(fp)) return "";

            try
            {
                string dir = KindDirPath(panKind);
                if (!Directory.Exists(dir)) return "";

                foreach (var f in Directory.GetFiles(dir, "*.xml"))
                {
                    var p = LoadRaw(f);
                    if (p == null || string.IsNullOrEmpty(p.Key)) continue;
                    if (StableCookieFingerprint(SecretProtector.Unprotect(p.Cookie)) == fp)
                        return p.Key;
                }
            }
            catch
            {
                // 认不出来就当没找到 —— 调用方会退回到"不写档案"
            }

            return "";
        }

        /// <summary>按（网盘, 标识）取一个档案（含已解密的 cookie）。找不到返回 null。</summary>
        public static AccountProfile Get(int panKind, string key)
        {
            if (string.IsNullOrEmpty(key))
                return null;
            lock (Locker)
            {
                var p = LoadRaw(ProfilePath(panKind, key));
                if (p == null)
                    return null;
                p.Cookie = SecretProtector.Unprotect(p.Cookie);
                return p;
            }
        }

        /// <summary>
        /// 删除某个账号档案。手动操作专用 —— 程序不会自己删档案。
        /// </summary>
        /// <param name="error">
        /// 删除失败的具体原因（给界面显示用）；删除成功或本来就没有该档案时为 <c>null</c>。
        /// <para>
        /// 🚨 2026-11-14：这里原来是一个裸的 <c>catch { }</c>（把异常全吞掉），
        /// 界面只能拿到 <c>false</c>，于是写死了一句「账号文件正被占用」——
        /// 那句提示**没有任何依据**，权限不足/路径非法/磁盘错误全都被它冒充成"被占用"，
        /// 用户照着提示关掉其他窗口也没用（这就是「无法删除账号」的真实成因）。
        /// 现在把真实原因带出去。
        /// </para>
        /// </param>
        public static bool Remove(int panKind, string key, out string error)
        {
            error = null;
            if (string.IsNullOrEmpty(key))
            {
                error = "账号标识为空，无法定位要删除的档案。";
                return false;
            }
            lock (Locker)
            {
                bool any = false;
                bool wasPrimary = false;
                try
                {
                    var p = ProfilePath(panKind, key);
                    if (File.Exists(p))
                    {
                        // 删之前先看它是不是主账号：删掉主账号必须立刻补位，
                        // 否则会留下「还有账号、但一条都不是主账号」的不可预期状态
                        // （云析 AccountDirectory.kt:86 同款做法）。
                        var old = LoadRaw(p);
                        wasPrimary = old != null && old.IsPrimary;
                        File.Delete(p);
                        try { string bak = AtomicFile.BackupPath(p); if (File.Exists(bak)) File.Delete(bak); } catch { /* 刪除備份失敗只會留下一份殘餘 .bak，不影響主檔案已刪除的結果 */ }
                        any = true;
                    }
                    // 顺带清掉根目录下同名的旧版档案，避免下次启动又被迁移回来。
                    foreach (var legacy in new[] { LegacyPrefixedPath(panKind, key), LegacyProfilePath(key) })
                    {
                        if (!File.Exists(legacy))
                            continue;
                        var old = LoadRaw(legacy);
                        if (old == null || old.PanKind == panKind)
                        {
                            File.Delete(legacy);
                            any = true;
                        }
                    }
                }
                catch (Exception ex)
                {
                    // 把真实原因带出去（权限 / 占用 / 路径 / 磁盘），不要吞。
                    error = DescribeRemoveError(ex);
                    LogRemoveFailure(panKind, key, ex);
                }
                if (any && wasPrimary)
                {
                    try { EnsurePrimaryForKind(panKind); }
                    catch (Exception ex)
                    {
                        LogRemoveFailure(panKind, key, ex);
                        if (string.IsNullOrEmpty(error))
                            error = "账号已删除，但没能自动指定新的主账号：" + ex.Message;
                    }
                }
                return any;
            }
        }

        /// <summary>把删除档案时抓到的异常翻译成一句人话（界面直接显示）。</summary>
        private static string DescribeRemoveError(Exception ex)
        {
            if (ex is UnauthorizedAccessException)
                return "没有权限删除这个文件（可能被系统安全软件保护，或文件是只读的）。";
            if (ex is System.IO.DirectoryNotFoundException)
                return "账号档案所在的文件夹已经不存在了。";
            if (ex is System.IO.PathTooLongException)
                return "账号档案的路径太长，Windows 无法处理。";
            if (ex is IOException)
                return "文件正被占用或磁盘出问题：" + ex.Message;
            return ex.Message;
        }

        /// <summary>删除档案失败时留一条日志（写不进日志也不影响主流程）。</summary>
        private static void LogRemoveFailure(int panKind, string key, Exception ex)
        {
            WriteAccountErrorLog(panKind, key, "删除", ex);
        }

        /// <summary>保存档案失败时留一条日志（写不进日志也不影响主流程）。</summary>
        private static void LogSaveFailure(int panKind, string key, Exception ex)
        {
            WriteAccountErrorLog(panKind, key, "保存", ex);
        }

        /// <summary>把账号档案的增删失败统一写进 account-errors.log（与 LogRemoveFailure 共用）。</summary>
        private static void WriteAccountErrorLog(int panKind, string key, string action, Exception ex)
        {
            try
            {
                string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
                    + "  " + action + "账号档案失败 kind=" + panKind + " key=" + key
                    + " : " + ex.GetType().Name + " - " + ex.Message + Environment.NewLine;
                var dir = System.IO.Path.GetDirectoryName(ProfilePath(panKind, key));
                if (!string.IsNullOrEmpty(dir))
                {
                    System.IO.Directory.CreateDirectory(dir);
                    File.AppendAllText(System.IO.Path.Combine(dir, "account-errors.log"), line,
                        System.Text.Encoding.UTF8);
                }
            }
            catch
            {
                // 这是账号档案错误日志自身的最后兜底，再写失败已无处可写，档案操作结果不受影响
            }
        }

        /// <summary>把某个档案设为本家网盘的**主账号**（同家其余档案一律取消标记）。</summary>
        public static void SetPrimary(int panKind, string key)
        {
            if (string.IsNullOrEmpty(key))
                return;
            lock (Locker)
            {
                try
                {
                    string kindDir = KindDirPath(panKind);
                    if (!Directory.Exists(kindDir))
                        return;
                    foreach (var f in Directory.GetFiles(kindDir, "*.xml"))
                    {
                        var o = LoadRaw(f);
                        if (o == null || string.IsNullOrEmpty(o.Key))
                            continue;
                        bool want = string.Equals(o.Key, key, StringComparison.OrdinalIgnoreCase);
                        if (o.IsPrimary == want)
                            continue;
                        o.IsPrimary = want;
                        WriteRaw(f, o);
                    }
                }
                catch (Exception ex)
                {
                    // GetPrimary 会退回「最近使用」那份，行为有兜底；但标记为何没更新必须可查。
                    WriteAccountErrorLog(panKind, key, "设主账号", ex);
                }
            }
        }


        /// <summary>
        /// 取本家网盘的**主账号**。老档案全都没标记时回退「最近使用」的那一个，
        /// 保证调用方永远拿到一个可用的账号（不会因为升级后没标记而变成"没有账号"）。
        /// </summary>
        public static AccountProfile GetPrimary(int panKind)
        {
            List<AccountProfile> all;
            try { all = LoadAll((PanKind)panKind); }
            catch { return null; }
            if (all == null || all.Count == 0)
                return null;
            foreach (var p in all)
            {
                if (p.IsPrimary)
                    return p;
            }
            return all[0];
        }


        /// <summary>给某个账号设置备注名（传空串 = 恢复显示昵称）。返回 false = 没能落盘。</summary>
        public static bool SetRemark(int panKind, string key, string remark)
        {
            if (string.IsNullOrEmpty(key))
                return false;
            lock (Locker)
            {
                try
                {
                    string path = ProfilePath(panKind, key);
                    var p = LoadRaw(path);
                    if (p == null)
                        return false;
                    p.Remark = (remark ?? "").Trim();
                    WriteRaw(path, p);
                    return true;
                }
                catch (Exception ex)
                {
                    // 写盘失败后 rebuild 会从磁盘读回旧值：必须返回 false，让调用方别再报「已改为」。
                    WriteAccountErrorLog(panKind, key, "改备注", ex);
                    return false;
                }
            }
        }


        /// <summary>
        /// 启动时补一次主账号标记：每家网盘只要有账号却没有主账号，
        /// 就把「最近使用」的那一个补成主账号。老配置文件升级上来必须有这一步，
        /// 否则界面会出现「有账号但没一个是在用的」。
        /// </summary>
        public static void EnsurePrimaryFlags()
        {
            foreach (PanKind k in new[] { PanKind.Quark, PanKind.Uc, PanKind.Aliyun, PanKind.Xunlei })
            {
                try { EnsurePrimaryForKind((int)k); }
                catch
                {
                    // 单家网盘补标记失败不影响其余三家继续；界面读 GetPrimary 时仍会按最近使用兜底
                }
            }
        }


        /// <summary>本家网盘是否已经有主账号（读盘扫描，调用时持有 <see cref="Locker"/>）。</summary>
        private static bool HasPrimaryFlag(int panKind)
        {
            try
            {
                string kindDir = KindDirPath(panKind);
                if (!Directory.Exists(kindDir))
                    return false;
                foreach (var f in Directory.GetFiles(kindDir, "*.xml"))
                {
                    var o = LoadRaw(f);
                    if (o != null && o.IsPrimary)
                        return true;
                }
            }
            catch
            {
                // 读盘失败按没有主账号处理，调用方会补一个；下次启动 EnsurePrimaryFlags 还会再校一次
            }
            return false;
        }


        /// <summary>某家网盘没有主账号时补一个（调用时持有 <see cref="Locker"/>，可重入）。</summary>
        private static void EnsurePrimaryForKind(int panKind)
        {
            List<AccountProfile> all;
            try { all = LoadAll((PanKind)panKind); }
            catch { return; }
            if (all == null || all.Count == 0)
                return;
            foreach (var p in all)
            {
                if (p.IsPrimary)
                    return;
            }
            // LoadAll 已按最近使用倒序 → 第一个就是最该当主账号的
            SetPrimary(panKind, all[0].Key);
        }


        /// <summary>把档案原样写回（Cookie 仍是加密态，不经过加解密）。</summary>
        private static bool WriteRaw(string path, AccountProfile p)
        {
            try
            {
                string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    Ser.Serialize(fs, p);
                    fs.Flush(true);
                }
                if (File.Exists(path))
                    File.Replace(tmp, path, AtomicFile.BackupPath(path), true);
                else
                    File.Move(tmp, path);
                return true;
            }
            catch { return false; }
        }


        private static AccountProfile LoadRaw(string path)
        {
            try
            {
                if (!File.Exists(path))
                    return null;
                try
                {
                    using (var fs = File.OpenRead(path))
                        return Ser.Deserialize(fs) as AccountProfile;
                }
                catch
                {
                    string backup = AtomicFile.BackupPath(path);
                    if (!File.Exists(backup)) throw;
                    using (var fs = File.OpenRead(backup))
                        return Ser.Deserialize(fs) as AccountProfile;
                }
            }
            catch
            {
                return null;
            }
        }
    }
}
