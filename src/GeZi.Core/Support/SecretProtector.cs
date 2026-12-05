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
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace GeZi.Core.Support
{
    /// <summary>
    /// 用 Windows DPAPI 加密/解密本地敏感字符串（Cookie 登录态等）。
    ///
    /// 设计要点：
    /// - 作用域 CurrentUser：密文只能被同一台机器的同一个 Windows 用户解开，
    ///   换个用户或把配置文件拷到别的机器都无法读取（这正是我们要的）。
    /// - 额外熵来自独立的 <c>%LOCALAPPDATA%\GeZi\secret.key</c>（32 字节随机数，
    ///   文件 ACL 收紧到当前用户），“密钥”与“状态文件”分离；无法创建时回退到
    ///   内置熵，保证老密文仍能解开。
    /// - 密文以 "enc:v1:" 前缀标记，用于识别与平滑迁移：
    ///   读到没有前缀的字符串 → 视为旧版明文，直接返回原文，下次保存时自动加密。
    /// - 加密失败必须 fail-closed：宁可这次不保存，也不能把明文 Cookie 写进配置。
    ///   解密失败返回空串，让调用方按“未登录”处理。
    /// </summary>
    public static class SecretProtector
    {
        /// <summary>DPAPI 不可用/加密失败。调用方应拒绝保存并提示用户，而不是落明文。</summary>
        public sealed class SecretProtectionException : Exception
        {
            public SecretProtectionException(string message, Exception inner)
                : base(message, inner) { }
        }
        private const string Prefix = "enc:v1:";

        /// <summary>历史内置熵。只在独立密钥文件不可用时使用，且解密时会回退尝试它。</summary>
        private static readonly byte[] LegacyEntropy = Encoding.UTF8.GetBytes("GeZi.Downloader.Cookie.v1");

        private static readonly object EntropyLock = new object();
        private static byte[] _entropy;
        private static string _entropyPath;

        /// <summary>独立密钥文件路径（%LOCALAPPDATA%\GeZi\secret.key）。</summary>
        public static string EntropyFilePath
        {
            get
            {
                if (_entropyPath != null)
                    return _entropyPath;
                string dir;
                try
                {
                    dir = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GeZi");
                }
                catch
                {
                    dir = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GeZi");
                }
                _entropyPath = Path.Combine(dir, "secret.key");
                return _entropyPath;
            }
        }

        /// <summary>是否已加密（带我们的前缀标记）。</summary>
        public static bool IsProtected(string value)
            => !string.IsNullOrEmpty(value) && value.StartsWith(Prefix, StringComparison.Ordinal);

        /// <summary>字段级加密：空值原样返回；已是密文原样返回；失败时抛 <see cref="SecretProtectionException"/>。</summary>
        public static string ProtectField(string plain)
        {
            if (string.IsNullOrEmpty(plain)) return plain;
            if (IsProtected(plain)) return plain;

            string hit;
            if (TryMemo(MemoPlainToCipher, plain, out hit))
                return hit;

            string cipher = Protect(plain);
            PutMemo(MemoPlainToCipher, plain, cipher);
            return cipher;
        }

        /// <summary>字段级解密：无前缀视为旧明文原样返回；解不开返回空串（绝不返回乱码）。</summary>
        public static string UnprotectField(string stored)
        {
            if (string.IsNullOrEmpty(stored)) return stored;

            string hit;
            if (TryMemo(MemoCipherToPlain, stored, out hit))
                return hit;

            string plain = Unprotect(stored);
            // 解不开（空串）不入缓存：那通常是换机器/换用户，不该被缓存固定下来。
            if (!string.IsNullOrEmpty(plain))
                PutMemo(MemoCipherToPlain, stored, plain);
            return plain;
        }

        /// <summary>
        /// 字段级加解密的记忆化缓存（2026-12-04）。
        /// <para>
        /// 🚨 为什么需要：<c>GeZi.state.json</c> 是「Load 整份 → 改一块 → Save 整份」的模型，
        /// 每次保存都要对 N 个未完成任务的 4 个敏感字段各做一次 DPAPI 往返
        /// （2000 个任务 = 8000 次加密 + 8000 次解密）。单次 CryptProtectData 是几十微秒，
        /// 一次保存就是几百毫秒，而且全压在 UI 线程上 ——
        /// 「取完一批直链就卡死」里，签名去重只能减少调用**次数**，减不掉单次成本。
        /// </para>
        /// <para>
        /// 同一明文的密文可以复用（DPAPI blob 只要求「当前用户能解开」），
        /// 同一密文的明文更是确定的，所以两个方向都能缓存。上限 4096 条，满了整体清空 ——
        /// 缓存只负责加速，清空的代价只是下一次保存慢回去。内存里本来就有明文
        /// （任务对象的字段），这里不引入新的暴露面。
        /// </para>
        /// </summary>
        private const int MaxMemoEntries = 4096;

        private static readonly object MemoLock = new object();
        private static readonly Dictionary<string, string> MemoPlainToCipher =
            new Dictionary<string, string>(StringComparer.Ordinal);
        private static readonly Dictionary<string, string> MemoCipherToPlain =
            new Dictionary<string, string>(StringComparer.Ordinal);

        private static bool TryMemo(Dictionary<string, string> memo, string key, out string value)
        {
            lock (MemoLock)
            {
                return memo.TryGetValue(key, out value);
            }
        }

        private static void PutMemo(Dictionary<string, string> memo, string key, string value)
        {
            lock (MemoLock)
            {
                if (memo.Count >= MaxMemoEntries)
                    memo.Clear();
                memo[key] = value;
            }
        }

        /// <summary>清空记忆化缓存（自检用）。</summary>
        public static void ClearFieldCache()
        {
            lock (MemoLock)
            {
                MemoPlainToCipher.Clear();
                MemoCipherToPlain.Clear();
            }
        }

        /// <summary>当前额外熵：优先独立密钥文件，退路是内置熵。</summary>
        private static byte[] GetEntropy()
        {
            if (_entropy != null)
                return _entropy;
            lock (EntropyLock)
            {
                if (_entropy != null)
                    return _entropy;
                _entropy = LoadOrCreateEntropy();
                return _entropy;
            }
        }

        /// <summary>
        /// 诊断出口：Core 层没有日志设施，这里只留一个回调，由 <c>App</c> 启动时接到 GeZi.log。
        /// <para>用它报的是「用户必须知道」的事（例如密钥文件读不出来），不是过程细节。</para>
        /// </summary>
        public static Action<string> DiagSink { get; set; }

        private static byte[] LoadOrCreateEntropy()
        {
            string path = EntropyFilePath;

            // 🚨 2026-12-05（审计发现的静默数据损坏）：原来这里「读失败 → 直接生成新密钥覆盖」——
            // 文件被 AV 锁住、ACL 变了、被截断成 <32 字节，都会走到那条路。
            // 覆盖之后所有既有密文都用新熵解不开（回退内置熵也解不开，因为它们是旧随机密钥加密的），
            // 表现是「所有账号一夜之间全部掉线」，而日志里零线索。
            // 现在：文件**存在**就绝不覆盖 —— 读不出来就退回内置熵（老密文还能试一次，
            // 密钥文件也留着人工恢复的机会）；只有首次运行（文件不存在）才生成。
            bool exists;
            try { exists = File.Exists(path); }
            catch { exists = true; }   // 查不到就当它存在，宁可退回内置熵也不覆盖

            if (exists)
            {
                try
                {
                    byte[] existing = File.ReadAllBytes(path);
                    if (existing != null && existing.Length >= 32)
                        return existing;
                }
                catch { /* 读不出来：下面统一按「密钥不可用」处理，不覆盖 */ }

                try
                {
                    DiagSink?.Invoke("[密钥] 独立密钥文件读不出来或长度不对，已退回内置熵；"
                        + "既有密文仍会尝试用内置熵解密，文件保留未删（" + path + "）");
                }
                catch { /* 诊断回调自己抛了也不能影响解密 */ }

                return LegacyEntropy;
            }

            try
            {
                byte[] fresh = new byte[32];
                using (var rng = RandomNumberGenerator.Create())
                    rng.GetBytes(fresh);
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);
                File.WriteAllBytes(path, fresh);
                HardenAcl(path);
                return fresh;
            }
            catch
            {
                // 无法创建/读取独立密钥：退回内置熵，保证与历史密文兼容。
                return LegacyEntropy;
            }
        }

        /// <summary>把密钥文件 ACL 收紧到当前用户（断开继承）。失败不影响功能。</summary>
        private static void HardenAcl(string path)
        {
            try
            {
                var fi = new FileInfo(path);
                FileSecurity sec = fi.GetAccessControl();
                sec.SetAccessRuleProtection(true, false);
                WindowsIdentity me = WindowsIdentity.GetCurrent();
                if (me != null && me.User != null)
                {
                    sec.AddAccessRule(new FileSystemAccessRule(
                        me.User, FileSystemRights.FullControl, AccessControlType.Allow));
                }
                fi.SetAccessControl(sec);
            }
            catch
            {
                // 某些文件系统（FAT/网络盘）不支持 ACL；密钥仍可用，只是权限依赖目录本身。
            }
        }

        /// <summary>
        /// 加密明文。已是密文则原样返回；空字符串返回空字符串。
        /// </summary>
        public static string Protect(string plain)
        {
            if (string.IsNullOrEmpty(plain))
                return "";
            if (IsProtected(plain))
                return plain;

            try
            {
                byte[] raw = Encoding.UTF8.GetBytes(plain);
                byte[] enc = ProtectedData.Protect(raw, GetEntropy(), DataProtectionScope.CurrentUser);
                return Prefix + Convert.ToBase64String(enc);
            }
            catch (Exception ex)
            {
                // 加密不可用（极罕见：用户配置文件损坏等）→ 拒绝保存。
                // 绝不能 return plain：那会把“加密存储”变成事实上的明文存储。
                throw new SecretProtectionException("DPAPI 加密失败，已拒绝保存明文", ex);
            }
        }

        /// <summary>
        /// 解密。无前缀视为旧版明文直接原样返回；解不开（换了机器/换了用户/数据损坏）
        /// 则返回空串 —— 让调用方按“未登录”处理，而不是拿到一堆乱码去请求接口。
        /// </summary>
        public static string Unprotect(string stored)
        {
            if (string.IsNullOrEmpty(stored))
                return "";
            if (!IsProtected(stored))
                return stored;   // 旧版明文，向后兼容

            byte[] enc;
            try
            {
                enc = Convert.FromBase64String(stored.Substring(Prefix.Length));
            }
            catch
            {
                return "";
            }

            byte[] current = GetEntropy();
            byte[] raw;
            if (TryUnprotect(enc, current, out raw))
                return Encoding.UTF8.GetString(raw);

            // 独立密钥文件可能是后生成的：老密文用内置熵，回退再试一次。
            if (!ReferenceEquals(current, LegacyEntropy) && TryUnprotect(enc, LegacyEntropy, out raw))
                return Encoding.UTF8.GetString(raw);

            // 解密失败：多半是配置文件被复制到了别的机器/用户
            return "";
        }

        private static bool TryUnprotect(byte[] enc, byte[] entropy, out byte[] raw)
        {
            try
            {
                raw = ProtectedData.Unprotect(enc, entropy, DataProtectionScope.CurrentUser);
                return true;
            }
            catch
            {
                raw = null;
                return false;
            }
        }
    }
}