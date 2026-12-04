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
using GeZi.Core.Api;

namespace GeZi.Core.Support
{
    /// <summary>
    /// 把「探测分享还活不活着」时抛出的异常，翻译成三态结论。
    ///
    /// <para>
    /// 🚨 2026-12-04 修的真问题（四网盘审计发现，三家都一样）：
    /// 夸克 / UC / 阿里 的 <c>ProbeShareAsync</c> 都是
    /// <c>catch (QuarkApiException ex) → Status = Invalid</c> —— 而 <c>QuarkApiException</c>
    /// 同时携带**限流(429)、服务端故障(5xx)、请求超时、登录态失效(401)** 这些临时错误。
    /// 于是一次限流就把用户好好的分享写成「已失效」，存进 <c>state.json</c>，
    /// 重启后照样显示「已失效」，用户只能重找一遍链接。
    /// </para>
    ///
    /// <para>
    /// 判据只认两件事：**HTTP 状态码**（<see cref="QuarkApiException.HttpStatus"/>）与
    /// 消息里指向「分享本身」的明确措辞。分不清就返回
    /// <see cref="ShareProbeStatus.Unknown"/> —— 界面上「暂时判断不了」远好于
    /// 「已失效」这种误导性的确定性。
    /// </para>
    ///
    /// <para>
    /// ⚠️ 措辞判据有个坑：账号层面的错误文案本身也带「失效」两个字
    /// （「登录态已失效(401)，请重新登录」）。若只按关键词判「链接已失效」，
    /// 用户改个密码就会看到所有任务一起变成「已失效」。所以先用
    /// <see cref="LooksLikeAccountIssue"/> 把「说的是账号」的句子挑出去，
    /// 剩下的才算分享本身的问题。
    /// </para>
    /// </summary>
    public static class ShareProbeClassifier
    {
        /// <summary>这句是不是「临时性的、过会儿再来可能就好了」。</summary>
        public static bool IsTransientException(QuarkApiException ex)
        {
            if (ex == null) return false;

            int status = ex.HttpStatus ?? 0;
            // 限流 / 服务端故障 / 请求超时：明确的重试类
            if (status == 408 || status == 429 || (status >= 500 && status < 600))
                return true;
            // 401/403：账号或凭据层面（登录态被作废、风控），**不能**代表分享本身被删。
            // 注意：提取码错的 403 会带「密码/提取码」字样，由措辞判据先命中。
            if (status == 401 || status == 403)
                return !LooksInvalidByWording(ex.Message);

            string msg = ex.Message ?? "";
            if (msg.Length == 0) return true;   // 没有任何信息 → 不敢断言失效
            if (LooksLikeAccountIssue(msg)) return true;
            if (msg.IndexOf("超时", StringComparison.Ordinal) >= 0) return true;
            if (msg.IndexOf("timeout", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (msg.IndexOf("网络", StringComparison.Ordinal) >= 0) return true;
            if (msg.IndexOf("限流", StringComparison.Ordinal) >= 0) return true;
            if (msg.IndexOf("请求过于频繁", StringComparison.Ordinal) >= 0) return true;
            if (msg.IndexOf("稍后", StringComparison.Ordinal) >= 0) return true;

            return false;
        }

        /// <summary>
        /// 这句说的是不是**账号/登录态**，而不是分享本身。
        /// <para>
        /// 判的是「主语」：命中就绝不当成「分享已失效」——换个账号、重新登录、
        /// 等风控过去都可能好。这是启发式，宁可多认成账号问题。
        /// </para>
        /// </summary>
        public static bool LooksLikeAccountIssue(string message)
        {
            if (string.IsNullOrEmpty(message)) return false;

            string[] markers =
            {
                "登录", "账号", "账户", "未登录", "重新登录",
                "凭证", "授权", "session", "unauthorized",
            };

            foreach (string m in markers)
            {
                if (message.IndexOf(m, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }

            // token 单独判：中文文案里常写成「token 过期」，与「access_token」都算。
            return message.IndexOf("token", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>
        /// 消息里有没有「确定失效」的措辞（分享被取消、不存在）。
        /// <para>账号层面的句子一律先排除，见类型注释里那个「登录态已失效」的坑。</para>
        /// <para>
        /// ⚠️ 「提取码」**不能**单独算失效：服务端说「需要提取码」「请输入提取码」时，
        /// 我们手上根本没有码，这时候是<b>判断不了</b>而不是链接坏了。只有
        /// 「提到了提取码 + 明确说错误」才算（见 <see cref="LooksPasscodeError"/>）。
        /// </para>
        /// </summary>
        public static bool LooksInvalidByWording(string message)
        {
            if (string.IsNullOrEmpty(message)) return false;
            if (LooksLikeAccountIssue(message)) return false;
            if (LooksPasscodeError(message)) return true;

            string[] markers =
            {
                "已失效", "失效", "已取消", "取消分享", "不存在", "已删除",
                "invalid", "not found", "not exist", "deleted",
            };

            foreach (string m in markers)
            {
                if (message.IndexOf(m, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// 是不是「提取码给错了」——提到提取码 <b>且</b> 明确说错误。
        /// <para>
        /// 只提到提取码（「需要提取码」「请输入提取码」）返回 false：
        /// 那是还没给码，不是码错了。
        /// </para>
        /// </summary>
        public static bool LooksPasscodeError(string message)
        {
            if (string.IsNullOrEmpty(message)) return false;

            string[] mentions = { "提取码", "passcode", "pass_code", "密码", "password" };
            bool mentioned = false;
            foreach (string m in mentions)
            {
                if (message.IndexOf(m, StringComparison.OrdinalIgnoreCase) >= 0) { mentioned = true; break; }
            }
            if (!mentioned) return false;

            // 「还没给」的几种说法 —— 这些都不是错误，只是需要用户填
            string[] missing =
            {
                "需要", "请输入", "未填", "为空", "缺少",
                "required", "missing", "empty", "need", "please input", "please enter",
            };
            foreach (string m in missing)
            {
                if (message.IndexOf(m, StringComparison.OrdinalIgnoreCase) >= 0) return false;
            }

            string[] negative =
            {
                "错误", "不对", "无效", "不正确", "有误",
                "incorrect", "invalid", "wrong", "mismatch", "error",
            };
            foreach (string m in negative)
            {
                if (message.IndexOf(m, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }

        /// <summary>
        /// 把异常翻成探测结论。<paramref name="panName"/> 只用于原因文案（「夸克云盘」等）。
        /// </summary>
        public static ShareProbeResult FromApiException(QuarkApiException ex, string panName)
        {
            string who = string.IsNullOrEmpty(panName) ? "服务端" : panName;

            if (IsTransientException(ex))
            {
                if (LooksLikeAccountIssue(ex?.Message))
                {
                    return new ShareProbeResult
                    {
                        Status = ShareProbeStatus.Unknown,
                        Reason = who + "暂时判断不了（登录态或账号权限问题），请重新登录后再试",
                    };
                }

                int status = ex?.HttpStatus ?? 0;
                string why = status == 429 || status == 408 ? "被限流或超时"
                    : (status >= 500 ? "服务端临时故障" : "网络没通");
                return new ShareProbeResult
                {
                    Status = ShareProbeStatus.Unknown,
                    Reason = who + "暂时判断不了（" + why + "），过会儿再试",
                };
            }

            if (LooksInvalidByWording(ex?.Message))
            {
                return new ShareProbeResult
                {
                    Status = ShareProbeStatus.Invalid,
                    Reason = "链接已失效，或提取码不对",
                };
            }

            // 分不清就先不否定：错标「已失效」比「暂时判断不了」代价大得多。
            return new ShareProbeResult
            {
                Status = ShareProbeStatus.Unknown,
                Reason = who + "给了个说不清的错误，暂时判断不了",
            };
        }
    }
}
