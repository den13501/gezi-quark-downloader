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
using System.Net;
using System.Net.Sockets;

namespace GeZi
{
    /// <summary>
    /// 把技术异常翻译成用户能看懂的中文。
    ///
    /// 为什么需要这一层（2026-10-26 用户要求）：
    /// 原来很多弹窗直接把 <c>ex.Message</c> 贴出去，用户看到的是
    /// 「远程服务器返回错误: (400) 错误的请求。」「已取消一个任务。」
    /// 「无法加载 DLL 'WebView2Loader.dll'。」—— 既不知道发生了什么，也不知道该做什么。
    /// 这里按异常类型/内层 Win32 码归因，只输出「发生了什么 + 下一步怎么办」。
    ///
    /// ⚠️ 绝不吞掉原始信息：调用方仍应把 <c>ex.Message</c> 写进日志（<c>Log</c>/<c>LogDetail</c>），
    /// 本类只负责**界面**那一句。这样排查时日志里仍有原始错误。
    /// </summary>
    internal static class ErrorText
    {
        /// <summary>
        /// 通用异常归因：返回一句中文说明（不含异常原文）。
        /// </summary>
        public static string Describe(Exception ex)
        {
            if (ex == null) return "未知錯誤";

            // 🚨 .NET Framework 里 TaskCanceledException 不只代表"用户取消"，
            //    HttpClient 超时也抛它 —— 用户看到「已取消一个任务。」完全没法行动。
            if (ex is OperationCanceledException || ex is TimeoutException)
                return "等待回應逾時，可能是網路較慢或被攔截。請稍後再試";

            var we = ex as WebException ?? FindInner<WebException>(ex);
            if (we != null)
            {
                var resp = we.Response as HttpWebResponse;
                if (resp != null)
                {
                    int code = (int)resp.StatusCode;
                    string http = DescribeHttp(code);
                    if (http != null) return http;
                }
                switch (we.Status)
                {
                    case WebExceptionStatus.NameResolutionFailure:
                    case WebExceptionStatus.ProxyNameResolutionFailure:
                        return "網域名稱解析失敗，請檢查網路或代理設定";
                    case WebExceptionStatus.ConnectFailure:
                        return "無法連線到伺服器，請檢查網路或代理設定";
                    case WebExceptionStatus.Timeout:
                        return "連線逾時，請檢查網路或代理設定";
                    case WebExceptionStatus.TrustFailure:
                        return "伺服器憑證驗證失敗，請檢查系統時間或代理是否攔截了連線";
                    case WebExceptionStatus.SecureChannelFailure:
                        return "加密連線握手失敗，請檢查網路環境";
                }
                return "網路請求失敗，請稍後再試";
            }

            var se = ex as SocketException ?? FindInner<SocketException>(ex);
            if (se != null)
            {
                switch (se.SocketErrorCode)
                {
                    case SocketError.HostNotFound:
                        return "網域名稱解析失敗，請檢查網路或代理設定";
                    case SocketError.ConnectionRefused:
                        return "伺服器拒絕連線，請稍後再試";
                    case SocketError.TimedOut:
                        return "連線逾時，請檢查網路或代理設定";
                    case SocketError.NetworkUnreachable:
                    case SocketError.HostUnreachable:
                        return "網路不通，請檢查網路或代理設定";
                }
                return "網路連線失敗，請稍後再試";
            }

            var ioe = ex as System.IO.IOException ?? FindInner<System.IO.IOException>(ex);
            if (ioe != null)
                return DescribeIo(ioe);

            var ua = ex as UnauthorizedAccessException ?? FindInner<UnauthorizedAccessException>(ex);
            if (ua != null)
                return "沒有權限操作這個檔案或資料夾，請換一個位置或檢查檔案屬性";

            var dll = ex as DllNotFoundException ?? FindInner<DllNotFoundException>(ex);
            if (dll != null)
                return "缺少執行階段檔案，請重新解壓縮完整安裝包後再試";

            var io = ex as InvalidOperationException ?? FindInner<InvalidOperationException>(ex);
            if (io != null && ex.GetType().Name == "InvalidOperationException")
                return "目前狀態不允許這個操作，請重試";

            return "操作失敗，詳細資訊已寫入記錄";
        }

        /// <summary>
        /// HTTP 状态码 → 中文原因 + 该做什么。返回 null 表示没有更具体的说法。
        /// </summary>
        public static string DescribeHttp(int code)
        {
            switch (code)
            {
                case 400:
                    return "伺服器拒絕了這次請求（請求參數不被接受）。"
                         + "常見於登入狀態失效或直鏈已過期，請重新登入後再試";
                case 401:
                    return "登入已失效，請重新登入";
                case 403:
                    return "伺服器拒絕了存取（沒有權限或直鏈已過期），請重新登入後再試";
                case 404:
                    return "檔案在伺服器上找不到了（可能已被刪除或移動）";
                case 405:
                case 406:
                    return "伺服器不接受這種請求方式，可能是直鏈已失效";
                case 408:
                    return "伺服器回應逾時，請稍後再試";
                case 412:
                    return "直鏈簽章已過期，正在嘗試自動換取新連結";
                case 413:
                    return "檔案太大，伺服器拒絕了這次請求";
                case 429:
                    return "請求太頻繁被伺服器限流，請稍等一會兒再試";
                case 500:
                case 502:
                case 503:
                case 504:
                    return "伺服器暫時無法使用（伺服器端故障或限流），請稍後再試";
                default:
                    return null;
            }
        }

        /// <summary>
        /// 下载引擎报回来的错误串 → 中文说明。
        /// 引擎给的是 <c>"HTTP 400"</c> / <c>"HTTP 400: Bad Request"</c> 这类技术串，
        /// 直接显示用户看不懂；这里解析出状态码再翻译，识别不了就原样返回。
        /// </summary>
        public static string DescribeDownloadError(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "下載失敗，原因未知";

            // 引擎的格式是 "HTTP <code>" 或 "HTTP <code>: <reason>"
            int code = 0;
            if (raw.StartsWith("HTTP ", StringComparison.OrdinalIgnoreCase))
            {
                int i = 5;
                while (i < raw.Length && raw[i] >= '0' && raw[i] <= '9') i++;
                int.TryParse(raw.Substring(5, i - 5), out code);
            }

            if (code > 0)
            {
                string friendly = DescribeHttp(code);
                if (!string.IsNullOrEmpty(friendly))
                    return friendly + "（HTTP " + code + "）";
            }

            // 2026-12-04（T33）：网盘接口的业务错误码。23018 来自迅雷/网盘的直链接口，
            // 语义在两家之间不一致（直链大小限制 vs 容量不足，T49 待抓包确认），
            // 所以这里只如实报码 + 两种可能，不武断下结论。
            if (raw.IndexOf("23018", StringComparison.Ordinal) >= 0)
                return "網盤介面回傳 23018（直鏈大小受限或網盤容量不足，具體含義待確認），詳見記錄";

            // 🚨 不是 HTTP 错误时也要兜一层：引擎可能把 .NET 的英文原始异常串带上来
            // （典型：「未能解析此远程名称: 'dl-pc-sz-cf.pds.uc.cn'」）。
            // 界面上不应该出现这种英文原文。
            string friendlyNet = DescribeNetworkRaw(raw);
            if (!string.IsNullOrEmpty(friendlyNet))
                return friendlyNet;

            // 可能是"磁盘空间不足""哈希不符"这类引擎自己写好的中文，
            // 那种已经是人话了，原样用。
            return raw;
        }

        /// <summary>
        /// 把 .NET 网络层的英文原始异常串翻译成中文。识别不了返回 <c>null</c>。
        /// </summary>
        private static string DescribeNetworkRaw(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return null;

            // 代理本身解析失败要排在普通 DNS 前面（两者文案不同）。
            if (Contains(raw, "ProxyNameResolutionFailure"))
                return "代理伺服器無法解析，請檢查代理設定";

            // 域名解析
            if (Contains(raw, "未能解析此远程名称")
                || Contains(raw, "remote name could not be resolved")
                || Contains(raw, "NameResolutionFailure")
                || Contains(raw, "HostNotFound")
                || Contains(raw, "不知道这样的主机"))
            {
                return "網域名稱解析失敗，請檢查網路或代理設定";
            }

            // 连不上 / 被拒
            if (Contains(raw, "无法连接到远程服务器")
                || Contains(raw, "Unable to connect to the remote server")
                || Contains(raw, "积极拒绝")
                || Contains(raw, "actively refused")
                || Contains(raw, "ConnectFailure"))
            {
                return "無法連線下載伺服器，請檢查網路或代理設定";
            }

            // 超时
            if (Contains(raw, "操作超时")
                || Contains(raw, "operation has timed out")
                || Contains(raw, "请求超时")
                || Contains(raw, "没有正确答复")
                || Contains(raw, "did not properly respond"))
            {
                return "連線下載伺服器逾時，請稍後再試";
            }

            // TLS / 证书
            if (Contains(raw, "基础连接已经关闭")
                || Contains(raw, "underlying connection was closed")
                || Contains(raw, "SecureChannelFailure")
                || Contains(raw, "TrustFailure"))
            {
                return "與下載伺服器的加密連線被中斷，請檢查網路或代理設定";
            }

            // 被中止 / 取消
            if (Contains(raw, "请求被中止")
                || Contains(raw, "request was aborted"))
            {
                return "下載已中斷";
            }

            return null;
        }

        private static bool Contains(string raw, string needle)
        {
            return raw.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static string DescribeIo(System.IO.IOException ioe)
        {
            // 磁盘满 / 路径非法 / 文件被占用 是下载器最常见三种 I/O 失败
            string m = ioe.Message ?? "";
            if (m.IndexOf("磁盘空间不足", StringComparison.Ordinal) >= 0
                || m.IndexOf("磁碟空間不足", StringComparison.Ordinal) >= 0
                || m.IndexOf("disk space", StringComparison.OrdinalIgnoreCase) >= 0)
                return "磁碟空間不足，請清理後再試";
            if (m.IndexOf("正由另一进程使用", StringComparison.Ordinal) >= 0
                || m.IndexOf("正由另一處理序使用", StringComparison.Ordinal) >= 0
                || m.IndexOf("being used by another process", StringComparison.OrdinalIgnoreCase) >= 0)
                return "檔案正被其他程式佔用，請關閉佔用它的程式後重試";
            if (m.IndexOf("文件名", StringComparison.Ordinal) >= 0
                || m.IndexOf("檔案名稱", StringComparison.Ordinal) >= 0
                || m.IndexOf("路径", StringComparison.Ordinal) >= 0
                || m.IndexOf("路徑", StringComparison.Ordinal) >= 0)
                return "檔案路徑不合法或太長，請換一個較短的下載資料夾";
            return "讀寫檔案失敗，請檢查下載資料夾是否可寫入、磁碟是否已滿";
        }

        /// <summary>沿 InnerException 链找指定类型（异常的真正原因常被包一层）。</summary>
        private static T FindInner<T>(Exception ex) where T : Exception
        {
            var cur = ex;
            int guard = 0;
            while (cur != null && guard++ < 8)
            {
                var t = cur as T;
                if (t != null) return t;
                cur = cur.InnerException;
            }
            return null;
        }
    }
}
