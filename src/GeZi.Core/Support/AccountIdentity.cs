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

namespace GeZi.Core.Support
{
    /// <summary>
    /// 从**凭证串**里解析「这个账号是谁」。
    /// <para>
    /// 为什么放在 Core：这条判据同时被账号档案（`AccountStore`）和续传校验
    /// （`ComputeAccountTag`）使用，两处必须**同一份实现** —— 这个项目里最贵的事故
    /// 几乎都是同一件事写了两份判据、只改了一份（见 docs/handoff/REDLINES.md 第 32 条）。
    /// 放在 Core 也让自检能直接覆盖。
    /// </para>
    /// <para>
    /// 🚨 2026-11-22 的现场教训：迅雷网页登录把凭证打包成 <c>xlrec:at|rt|sub|dev|cap</c>，
    /// 而当时的解析只认 <c>xlrec:{json}</c> 形态（账号登录那条路）——
    /// 于是网页登录的凭证解析出**空**设备号，指纹退回「整串凭证」，
    /// 里面含两小时轮换一次的 access_token。
    /// 结果：同一个账号每次续期、每次重登都被算成「新账号」，
    /// 账号列表里堆出好几个自己，续传也会被判成「换了账号」。
    /// 而真正的稳定标识（sub = 账号 id）就躺在第 3 段里，一直没人读。
    /// </para>
    /// </summary>
    public static class AccountIdentity
    {
        private const string XunleiRecordPrefix = "xlrec:";

        /// <summary>
        /// 这个凭证串里的**账号 id**（真正的账号身份，换设备、换登录方式都不变）。
        /// <para>迅雷：<c>xlrec:</c> 记录里的 <c>sub</c>（OAuth subject = 账号 id）。</para>
        /// <para>其它家：key=value 形态里的 <c>user_id</c> / <c>domain_id</c>。</para>
        /// 取不到返回 null（不代表没登录）。
        /// </summary>
        public static string AccountIdFrom(string credential)
        {
            if (string.IsNullOrEmpty(credential))
                return null;
            try
            {
                if (credential.StartsWith(XunleiRecordPrefix, StringComparison.Ordinal))
                {
                    string body = credential.Substring(XunleiRecordPrefix.Length);
                    // 两种形态：{json}（账号登录）与 at|rt|sub|dev|cap（网页登录）
                    string fromJson = JsonField(body, "user_id") ?? JsonField(body, "sub");
                    if (!string.IsNullOrEmpty(fromJson))
                        return fromJson;
                    string[] parts = body.Split('|');
                    if (parts.Length > 2 && !string.IsNullOrEmpty(parts[2]))
                        return parts[2].Trim();
                    return null;
                }

                foreach (var seg in credential.Split(';'))
                {
                    var s = seg.Trim();
                    int eq = s.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = s.Substring(0, eq).Trim();
                    string v = s.Substring(eq + 1).Trim();
                    if (string.IsNullOrEmpty(v)) continue;
                    if (k.Equals("user_id", StringComparison.OrdinalIgnoreCase)
                        || k.Equals("userId", StringComparison.OrdinalIgnoreCase)
                        || k.Equals("domain_id", StringComparison.OrdinalIgnoreCase))
                        return v;
                }
            }
            catch
            {
                // 解析绝不能抛 —— 抛了会让整个存档流程失败。
            }
            return null;
        }

        /// <summary>
        /// 这个凭证串里的**设备号**。
        /// <para>
        /// ⚠️ 设备号是**登录方式级**的（账号登录与网页登录各一套，网页登录每登一次还可能换新的），
        /// **不能**拿它判断「是不是同一个账号」。它只配做兜底指纹和请求参数。
        /// </para>
        /// </summary>
        public static string DeviceIdFrom(string credential)
        {
            if (string.IsNullOrEmpty(credential))
                return null;
            try
            {
                if (credential.StartsWith(XunleiRecordPrefix, StringComparison.Ordinal))
                {
                    string body = credential.Substring(XunleiRecordPrefix.Length);
                    string fromJson = JsonField(body, "device_id");
                    if (!string.IsNullOrEmpty(fromJson))
                        return fromJson;
                    // 🚨 网页登录形态：at|rt|sub|dev|cap —— 第 4 段才是设备号。
                    string[] parts = body.Split('|');
                    if (parts.Length > 3 && !string.IsNullOrEmpty(parts[3]))
                        return parts[3].Trim();
                    return null;
                }

                foreach (var seg in credential.Split(';'))
                {
                    var s = seg.Trim();
                    int eq = s.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = s.Substring(0, eq).Trim();
                    string v = s.Substring(eq + 1).Trim();
                    if (string.IsNullOrEmpty(v)) continue;
                    if (k.Equals("device_id", StringComparison.OrdinalIgnoreCase)
                        || k.Equals("deviceId", StringComparison.OrdinalIgnoreCase)
                        || k.Equals("aliyun_device_id", StringComparison.OrdinalIgnoreCase))
                        return v;
                }
            }
            catch
            {
                // 纯字符串解析：取不到设备号就返回 null 让指纹走兜底，
                // 抛出去会连累整个存档流程。
            }
            return null;
        }

        /// <summary>
        /// 账号指纹：用来判断「这两份凭证是不是同一个账号」。
        /// <para>
        /// 取值顺序（越靠前越可靠）：
        /// <list type="number">
        /// <item><c>aid:</c> —— 账号 id（迅雷 sub / user_id）。换登录方式也不变，**首选**。</item>
        /// <item><c>pus:</c> / <c>uid:</c> / <c>ctk:</c> —— 夸克系的 Cookie 字段（长期不变）。</item>
        /// <item><c>dev:</c> —— 设备号。同一账号换个登录方式就会变，只配兜底。</item>
        /// <item><c>raw:</c> —— 整串凭证。**含会轮换的 token**，等于"每次续期都换个人"，
        ///       历史上就是它把账号列表堆满了同一个自己。只在前三条都拿不到时使用。</item>
        /// </list>
        /// </para>
        /// 空串输入返回空串（= 认不出，调用方不要据此判死）。
        /// </summary>
        /// <param name="credential">凭证串（Cookie / xlrec 记录 / token）。</param>
        /// <param name="accountId">
        /// 调用方**已经从接口拿到**的账号 id（例如阿里 <c>/v2/user/get</c> 的 <c>user_id</c>）——
        /// 这种 id 不在凭证串里，但比任何解析都可靠，优先使用。
        /// </param>
        public static string Fingerprint(string credential, string accountId = null)
        {
            if (!string.IsNullOrEmpty(accountId))
                return "aid:" + accountId;
            if (string.IsNullOrEmpty(credential))
                return "";

            string parsed = AccountIdFrom(credential);
            if (!string.IsNullOrEmpty(parsed))
                return "aid:" + parsed;

            string pus = null, uid = null, ctoken = null;
            foreach (var seg in credential.Split(';'))
            {
                var s = seg.Trim();
                int eq = s.IndexOf('=');
                if (eq <= 0) continue;
                string k = s.Substring(0, eq).Trim();
                string v = s.Substring(eq + 1).Trim();
                if (k == "__pus") pus = v;
                else if (k == "__uid") uid = v;
                else if (k == "ctoken") ctoken = v;
            }
            // 🚨 2026-12-06：**__uid 优先于 __pus**。
            //    __uid 是账号 id —— 换设备、重新扫码都不变；__pus 是登录态，重新登录会换。
            //    拿 __pus 当身份，同一个账号只要重登一次就被算成「换了账号」：
            //    续传被判成「另一个账号」、账号档案也会多出一份。
            //    两个值都有的 Cookie 里一定先取 __uid；没有 __uid 时才退回 __pus（老数据兼容）。
            if (!string.IsNullOrEmpty(uid)) return "uid:" + uid;
            if (!string.IsNullOrEmpty(pus)) return "pus:" + pus;
            if (!string.IsNullOrEmpty(ctoken)) return "ctk:" + ctoken;

            string deviceId = DeviceIdFrom(credential);
            if (!string.IsNullOrEmpty(deviceId))
                return "dev:" + deviceId;

            return "raw:" + credential;
        }

        /// <summary>
        /// 两枚指纹**够不够格互相比较**（不比内容，只看它们是不是同一类可靠身份）。
        /// <para>
        /// 🚨 2026-11-22 为什么要这个：账号指纹的来源会随时间变化 ——
        /// 老记录里阿里/迅雷存的是 <c>dev:xxx</c>（设备号），现在算出来的是
        /// <c>aid:xxx</c>（账号 id）。两者格式不同、天然不相等，
        /// 直接比就会把所有历史任务都标成「换过账号」—— 正是这一整轮在修的那种误报。
        /// </para>
        /// <para>
        /// 规则：前缀相同、且属于**稳定类**（<c>aid:</c> / <c>pus:</c> / <c>uid:</c> / <c>ctk:</c>）才可比。
        /// <c>dev:</c>（登录方式级）与 <c>raw:</c>（含轮换 token）一律不可比 —— 宁可不说，也不许误判。
        /// </para>
        /// </summary>
        public static bool Comparable(string a, string b)
        {
            string pa = PrefixOf(a);
            string pb = PrefixOf(b);
            if (string.IsNullOrEmpty(pa) || !string.Equals(pa, pb, StringComparison.Ordinal))
                return false;
            return pa == "aid:" || pa == "pus:" || pa == "uid:" || pa == "ctk:";
        }

        /// <summary>指纹的前缀（含冒号）；没有前缀返回空串。</summary>
        private static string PrefixOf(string tag)
        {
            if (string.IsNullOrEmpty(tag)) return "";
            int colon = tag.IndexOf(':');
            if (colon <= 0) return "";
            return tag.Substring(0, colon + 1);
        }

        /// <summary>在 JSON 文本里取一个字符串字段（不引入序列化依赖）。</summary>
        private static string JsonField(string json, string field)
        {
            if (string.IsNullOrEmpty(json) || string.IsNullOrEmpty(field))
                return null;
            string needle = "\"" + field + "\"";
            int i = json.IndexOf(needle, StringComparison.OrdinalIgnoreCase);
            if (i < 0) return null;
            int colon = json.IndexOf(':', i + needle.Length);
            if (colon < 0) return null;
            int q1 = json.IndexOf('"', colon + 1);
            if (q1 < 0) return null;
            int q2 = json.IndexOf('"', q1 + 1);
            if (q2 <= q1) return null;
            string val = json.Substring(q1 + 1, q2 - q1 - 1);
            return string.IsNullOrEmpty(val) ? null : val;
        }
    }
}
