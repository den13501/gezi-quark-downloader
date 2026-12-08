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

using System.Text.RegularExpressions;
using GeZi.Core.Api;
using GeZi.Core.Models;
using GeZi.Core.Support;

namespace GeZi.Providers.Shared
{
    public sealed class ShareUrlInfo
    {
        public string PwdId { get; set; }
        public string Passcode { get; set; } = "";
        public string StartFid { get; set; } = "0";

        /// <summary>
        /// 当整段输入是**夸克口令**（形如 <c>/~469d3M9zTu~:/</c>）而不是链接时，
        /// 这里存口令里的那串码。夸克没有公开的「口令 → 分享链接」接口，
        /// 所以只能识别出来并给出可操作的提示，不能真的解析（见 IsKouling）。
        /// </summary>
        public string Kouling { get; set; } = "";

        /// <summary>是纯口令（没有可用链接）—— 调用方应提示用户改用分享链接。</summary>
        public bool IsKouling
        {
            get { return !string.IsNullOrEmpty(Kouling) && string.IsNullOrEmpty(PwdId); }
        }
    }

    /// <summary>
    /// 解析分享链接 / 分享文案，等价于核心里的 parse_share_url，并额外支持：
    ///   ① 直接粘贴**整段分享文案**（「链接：… 提取码：abcd」）—— 提取码也能认出来；
    ///   ② 识别**夸克口令**（<c>/~xxxx~:/</c>）并标记出来，便于上层给出准确提示。
    /// </summary>
    public static class ShareUrlParser
    {
        // /s/xxxxx —— 分享 ID（兜底：认不出 host 时用它）
        private static readonly Regex ShareId =
            new Regex(@"/s/([A-Za-z0-9]{8,40})", RegexOptions.Compiled);

        // 2026-12-05：四家的分享 ID 长度差很多（夸克/UC 12 位小写十六进制、
        // 阿里 11 位 base62、迅雷 26 位）。一条正则通吃四种格式就会互相污染，
        // 所以先按 host 分派，再用各自的长度边界。
        private static readonly Regex QuarkUcId =
            new Regex(@"/s/([A-Za-z0-9]{8,24})", RegexOptions.Compiled);
        private static readonly Regex AliyunId =
            new Regex(@"/s/([A-Za-z0-9]{8,16})", RegexOptions.Compiled);
        private static readonly Regex XunleiId =
            new Regex(@"/s/([A-Za-z0-9]{16,40})", RegexOptions.Compiled);

        // ?pwd=xxxx / &pwd=xxxx
        private static readonly Regex Passcode =
            new Regex(@"pwd=([A-Za-z0-9]+)", RegexOptions.Compiled);

        // 中文文案里的提取码：提取码：abcd / 提取码 abcd / 密码:abcd / 访问码：abcd / pwd=abcd
        // ⚠️ 前面加负向后顾 `(?<![/A-Za-z0-9])`：分享 ID 本身可能就叫 pwd1234
        //    （https://pan.quark.cn/s/pwd1234），不加的话会把 "pwd1234" 当提取码解析成 "1234"。
        private static readonly Regex PasscodeCn = new Regex(
            @"(?<![/A-Za-z0-9])(?:提取码|提取碼|密码|密碼|访问码|訪問碼|口令|pwd|PWD|Pwd)\s*[=:：]?\s*([A-Za-z0-9]{1,12})",
            RegexOptions.Compiled);

        // 夸克 PC 客户端口令： /~469d3M9zTu~:/
        private static readonly Regex Kouling =
            new Regex(@"/~([A-Za-z0-9]{4,32})~:?/?", RegexOptions.Compiled);

        private static readonly Regex Fid32 =
            new Regex(@"/([A-Za-z0-9]{32})(?:-[^/?#]*)?", RegexOptions.Compiled);

        public static ShareUrlInfo Parse(string url)
        {
            var info = new ShareUrlInfo();
            if (string.IsNullOrEmpty(url))
                return info;

            // 2026-12-05：连着粘多条链接时，先截断到第一条完整链接 ——
            // 否则后一条的 "https" 会被 ID 正则当成 id 的尾巴吞掉（用户收藏里出现过
            // aqzecRA1FGBhttps，导致同一链接收藏两次变两条）。
            int secondHttp = url.IndexOf("http", 1);   // URL 里一律小写
            if (secondHttp > 0) url = url.Substring(0, secondHttp);

            // 按 host 选对应的 ID 正则；认不出来用兜底的通用正则
            string hostLower = url.ToLowerInvariant();
            Regex idRegex = ShareId;
            if (hostLower.Contains("quark.cn") || hostLower.Contains("drive.uc.cn"))
                idRegex = QuarkUcId;
            else if (hostLower.Contains("aliyundrive.com") || hostLower.Contains("alipan.com"))
                idRegex = AliyunId;
            else if (hostLower.Contains("xunlei.com"))
                idRegex = XunleiId;

            var m = idRegex.Match(url);
            if (m.Success)
            {
                // 2026-12-05 修：连着粘两条链接（或链接后面直接跟另一段文本）时，
                // 正则的字符类包含字母，会把后一条的 "https" 吞进 id 里
                // —— 用户的收藏里就出现了「aqzecRA1FGBhttps」这种 id，
                // 导致同一个链接收藏两次变成两条（判重按 ShareId 比）。
                string id = m.Groups[1].Value;
                int cut = id.IndexOf("http");   // URL 里一律小写，不需要大小写不敏感比较
                if (cut > 0) id = id.Substring(0, cut);
                info.PwdId = id;
            }

            m = Passcode.Match(url);
            if (m.Success)
                info.Passcode = m.Groups[1].Value;

            if (string.IsNullOrEmpty(info.Passcode))
            {
                // 整段分享文案里的「提取码：abcd」
                m = PasscodeCn.Match(url);
                if (m.Success)
                    info.Passcode = m.Groups[1].Value;
            }

            m = Kouling.Match(url);
            if (m.Success)
                info.Kouling = m.Groups[1].Value;

            foreach (Match fm in Fid32.Matches(url))
            {
                string fid = fm.Groups[1].Value;
                if (fid != info.PwdId) // 排除恰好 32 位的分享 ID
                    info.StartFid = fid;
            }
            return info;
        }
    }
}
