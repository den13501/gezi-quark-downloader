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
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using GeZi.Core.Api;

namespace GeZi.Providers.Shared
{
    /// <summary>
    /// 登录态的统一结论。四家网盘各有一套校验入口，返回值形态也各不相同
    /// （bool / 抛异常 / 业务错误码 / LastError 文本），上层过去只能拿到一个
    /// "true/false"，于是**任何失败都被当成"登录失效，请重新扫码"** ——
    /// 网络抖动、5xx、风控 412 都会让用户白扫一次码。这是历史上
    /// 「没换账号却报未登录」的根源。
    /// <para>
    /// 这里把结论收敛成四档，并强制一条判据：
    /// <b>只有服务端明确说"凭据无效"（HTTP 401 / 明确的业务码 / 明确的失效文案）
    /// 才是 <see cref="PanLoginStatus.Expired"/>。</b>
    /// 超时、连不上、5xx、429、验证码/风控一律落到
    /// <see cref="PanLoginStatus.NetworkUnreachable"/> 或 <see cref="PanLoginStatus.Unknown"/>，
    /// 绝不报成"登录已失效"。
    /// </para>
    /// </summary>
    public enum PanLoginStatus
    {
        /// <summary>服务端确认凭据有效。</summary>
        Ok = 0,

        /// <summary>服务端明确拒绝了这个凭据（401 / 明确业务码）—— 只能重新登录。</summary>
        Expired = 1,

        /// <summary>网络层没打通（超时、DNS、连接被重置、TLS 失败）—— 等会儿重试即可。</summary>
        NetworkUnreachable = 2,

        /// <summary>能连上，但结论不明确（5xx、429、风控 412、验证码、未知业务码）。</summary>
        Unknown = 3,
    }

    /// <summary>
    /// 一次登录态校验的结果。<see cref="Reason"/> 永远是一句能给人看的说明，
    /// 不会再出现"false 但不知道为什么"的情况。
    /// </summary>
    public sealed class PanLoginState
    {
        private PanLoginState(PanLoginStatus status, string reason, string nick)
        {
            Status = status;
            Reason = reason ?? "";
            Nick = nick ?? "";
        }

        public PanLoginStatus Status { get; private set; }

        /// <summary>结论的人话说明（Ok 时为空串）。</summary>
        public string Reason { get; private set; }

        /// <summary>校验通过时拿到的昵称（可能为空串）。</summary>
        public string Nick { get; private set; }

        public bool IsOk
        {
            get { return Status == PanLoginStatus.Ok; }
        }

        /// <summary>true = 只能重新登录；只有这一档才该弹"请重新扫码"。</summary>
        public bool NeedsRelogin
        {
            get { return Status == PanLoginStatus.Expired; }
        }

        /// <summary>true = 结论不明确，保留凭证稍后重试即可，不该清账号、不该要求重登。</summary>
        public bool MayRetryLater
        {
            get
            {
                return Status == PanLoginStatus.NetworkUnreachable
                    || Status == PanLoginStatus.Unknown;
            }
        }

        public static PanLoginState Ok(string nick)
        {
            return new PanLoginState(PanLoginStatus.Ok, "", nick);
        }

        public static PanLoginState Expired(string reason)
        {
            return new PanLoginState(PanLoginStatus.Expired, reason, "");
        }

        public static PanLoginState NetworkUnreachable(string reason)
        {
            return new PanLoginState(PanLoginStatus.NetworkUnreachable, reason, "");
        }

        public static PanLoginState Unknown(string reason)
        {
            return new PanLoginState(PanLoginStatus.Unknown, reason, "");
        }

        public override string ToString()
        {
            return string.IsNullOrEmpty(Reason) ? Status.ToString() : Status + "：" + Reason;
        }
    }

    /// <summary>
    /// 把一次失败整理成分类器能看懂的结构。
    /// <para>
    /// 之所以不直接拿字符串做判据：历史上"凡是失败就报登录失效"的误判，
    /// 正是因为上层只有一句 message 可看。这里优先用**结构化证据**
    /// （HTTP 状态码、业务码、异常类型），文本匹配只作为最后一道、
    /// 且只认"服务端明确说凭据无效"的几种固定说法。
    /// </para>
    /// </summary>
    public sealed class PanLoginFailure
    {
        /// <summary>HTTP 状态码（能拿到就填）。</summary>
        public int? HttpStatus { get; set; }

        /// <summary>业务错误码（quark 的 code / 阿里的 OAuth code / 迅雷的 error）。</summary>
        public object Code { get; set; }

        /// <summary>业务状态（quark 返回体里的 status 字段）。</summary>
        public object BusinessStatus { get; set; }

        public string Message { get; set; } = "";

        /// <summary>请求超时（不是调用方主动取消）。</summary>
        public bool IsTimeout { get; set; }

        /// <summary>连接层失败（DNS / 拒绝连接 / 连接被重置 / TLS）。</summary>
        public bool IsNetwork { get; set; }

        /// <summary>验证码 / 风控拦截。</summary>
        public bool IsCaptcha { get; set; }

        /// <summary>限流。</summary>
        public bool IsRateLimited { get; set; }

        /// <summary>从业务异常构造。QuarkApiException 带 HTTP 状态与业务码，优先取它。</summary>
        public static PanLoginFailure FromException(Exception ex)
        {
            var f = new PanLoginFailure();
            if (ex == null)
                return f;

            f.Message = ex.Message ?? "";

            var api = ex as QuarkApiException;
            if (api != null)
            {
                f.HttpStatus = api.HttpStatus;
                f.Code = api.Code;
                f.BusinessStatus = api.Status;
            }

            if (ex is OperationCanceledException)
            {
                // 到这里说明不是调用方主动取消（各 provider 会先单独 catch 主动取消）。
                // .NET Framework 的 HttpClient 超时就是抛 TaskCanceledException。
                f.IsTimeout = true;
            }
            else if (ex is WebException || ex is HttpRequestException
                     || ex is SocketException || ex is System.IO.IOException)
            {
                f.IsNetwork = true;
            }

            PanLoginText.FillFlags(f);
            return f;
        }

        /// <summary>只有一句话（如 provider 的 LastError）时使用。</summary>
        public static PanLoginFailure FromMessage(string message)
        {
            var f = new PanLoginFailure { Message = message ?? "" };
            PanLoginText.FillFlags(f);
            return f;
        }
    }

    /// <summary>
    /// 四家网盘的适配函数：把各自的原始失败证据翻译成统一结论。
    /// <para>
    /// 四家的差异只在"哪些码算凭据无效"：
    /// 夸克/UC 走 ucpro 业务码（status/code 401）；阿里走 OAuth 错误码
    /// （invalid_grant 等）；迅雷只看 HTTP 401。网络/超时/风控的判据四家一致。
    /// </para>
    /// </summary>
    public static class PanLoginClassifier
    {
        // 阿里 OAuth 明确表示 refresh_token / access_token 作废的错误码。
        // 这些是服务端明确拒签，不是网络问题。
        private static readonly string[] AliyunExpiredCodes =
        {
            "invalid_grant",
            "InvalidParameter.RefreshToken",
            "AccessTokenInvalid",
            "InvalidAccessToken",
            "TokenExpired",
            "InvalidToken",
        };

        public static PanLoginState FromQuarkException(Exception ex)
        {
            return Quark(PanLoginFailure.FromException(ex));
        }

        public static PanLoginState FromUcException(Exception ex)
        {
            return Uc(PanLoginFailure.FromException(ex));
        }

        public static PanLoginState FromAliyunException(Exception ex)
        {
            return Aliyun(PanLoginFailure.FromException(ex));
        }

        public static PanLoginState FromXunleiException(Exception ex)
        {
            return Xunlei(PanLoginFailure.FromException(ex));
        }

        /// <summary>夸克：ucpro 协议，401 / 业务 401 = 明确失效；412 = 风控，不算失效。</summary>
        public static PanLoginState Quark(PanLoginFailure failure)
        {
            return Classify(failure, "夸克网盘", null);
        }

        /// <summary>UC：与夸克同协议、同判据。</summary>
        public static PanLoginState Uc(PanLoginFailure failure)
        {
            return Classify(failure, "UC网盘", null);
        }

        /// <summary>阿里：额外认 OAuth 的 invalid_grant 一类错误码。</summary>
        public static PanLoginState Aliyun(PanLoginFailure failure)
        {
            return Classify(failure, "阿里云盘", AliyunExpiredCodes);
        }

        /// <summary>迅雷：只看 401；验证码/风控一律不判失效。</summary>
        public static PanLoginState Xunlei(PanLoginFailure failure)
        {
            return Classify(failure, "迅雷云盘", null);
        }

        private static PanLoginState Classify(PanLoginFailure f, string panName, string[] expiredCodes)
        {
            if (f == null)
                return PanLoginState.Unknown(panName + "：没有拿到失败原因");

            string msg = f.Message ?? "";

            // ① 先把"显然不是凭据问题"的挡掉，顺序不能反 ——
            //    风控文案里经常同时出现"登录"和"验证码"，先判失效就会误报。
            if (f.IsCaptcha || PanLoginText.HasAny(msg, PanLoginText.CaptchaMarkers))
                return PanLoginState.Unknown(panName + "要求验证码/风控校验，暂时无法判定登录态");

            if (f.IsTimeout || PanLoginText.HasAny(msg, PanLoginText.TimeoutMarkers))
                return PanLoginState.NetworkUnreachable(panName + "校验超时，网络慢或连不上服务端");

            if (f.IsNetwork)
                return PanLoginState.NetworkUnreachable(panName + "网络异常，连不上服务端");

            if (f.IsRateLimited || PanLoginText.HasAny(msg, PanLoginText.RateLimitMarkers))
                return PanLoginState.Unknown(panName + "请求过于频繁（限流），稍后重试");

            // ② 结构化证据：HTTP 状态码
            int? http = f.HttpStatus;
            if (http.HasValue)
            {
                if (http.Value == 401)
                    return PanLoginState.Expired(panName + "返回 401：凭据已被服务端拒绝");

                if (http.Value == 412)
                    return PanLoginState.Unknown(panName + "返回 412（风控拦截），不能据此判定登录失效");

                if (http.Value == 403)
                {
                    // 403 可能是权限不足、CSRF、风控，也可能是令牌被拒 ——
                    // 只有错误码里明确带 token 才当失效（阿里的 tokenRejected 分支）。
                    if (expiredCodes != null && PanLoginText.HasAnyCode(f.Code, expiredCodes))
                        return PanLoginState.Expired(panName + "返回 403 且错误码指明令牌无效");
                    return PanLoginState.Unknown(panName + "返回 403（权限/风控），不能据此判定登录失效");
                }

                if (http.Value == 429 || http.Value >= 500)
                    return PanLoginState.Unknown(panName + "服务端限流或临时故障（HTTP " + http.Value + "）");
            }

            // ③ 结构化证据：ucpro 业务状态码（HTTP 200 + status/code 401 很常见）
            int? business = PanLoginText.AsInt(f.BusinessStatus);
            if (business.HasValue)
            {
                if (business.Value == 401)
                    return PanLoginState.Expired(panName + "业务码 401：凭据已被服务端拒绝");
                if (business.Value == 412)
                    return PanLoginState.Unknown(panName + "业务码 412（风控拦截），不能据此判定登录失效");
            }

            // ④ 结构化证据：明确的作废错误码
            if (expiredCodes != null && PanLoginText.HasAnyCode(f.Code, expiredCodes))
                return PanLoginState.Expired(panName + "错误码 " + f.Code + "：凭据已作废");

            // ⑤ 最后才看文本，而且只认"服务端明确说凭据无效"的固定说法。
            if (PanLoginText.HasAny(msg, PanLoginText.ExpiredMarkers))
                return PanLoginState.Expired(msg);

            return PanLoginState.Unknown(string.IsNullOrEmpty(msg)
                ? panName + "校验失败，原因未知"
                : panName + "校验未通过：" + msg);
        }
    }

    /// <summary>分类用的文本判据。集中放在一处，免得四家各写一套慢慢跑偏。</summary>
    internal static class PanLoginText
    {
        /// <summary>明确表示"凭据无效/需要重新登录"的说法。</summary>
        internal static readonly string[] ExpiredMarkers =
        {
            "登录态已失效", "登录已失效", "登录态无效", "登录已过期",
            "账号登录已失效", "登录凭证无效", "请重新登录", "未登录",
            "缺少 pan_token", "缺少 refresh_token", "refresh_token 可能已过期",
            "invalid_grant", "invalid token", "InvalidToken",
            "token 无效", "令牌无效", "令牌已失效", "HTTP 401",
        };

        /// <summary>风控/验证码：绝不能据此判登录失效。</summary>
        internal static readonly string[] CaptchaMarkers =
        {
            "验证码", "captcha", "CAPTCHA", "风控", "滑块", "人机验证",
        };

        /// <summary>超时。</summary>
        internal static readonly string[] TimeoutMarkers =
        {
            "超时", "timed out", "timeout", "Timeout",
        };

        /// <summary>连接层失败的常见说法（HttpClient 在各 provider 里会被包成不同文案）。</summary>
        internal static readonly string[] NetworkMarkers =
        {
            "网络请求失败", "网络异常", "无法连接", "连不上", "发送请求时出错",
            "远程服务器", "could not resolve", "No such host", "connection refused",
            "connection was closed", "The remote server returned an error",
        };

        /// <summary>限流。</summary>
        internal static readonly string[] RateLimitMarkers =
        {
            "限流", "429", "请求过于频繁", "BlockException", "请求被拦截",
        };

        internal static void FillFlags(PanLoginFailure f)
        {
            if (f == null)
                return;
            string msg = f.Message ?? "";
            if (!f.IsCaptcha && HasAny(msg, CaptchaMarkers))
                f.IsCaptcha = true;
            if (!f.IsTimeout && HasAny(msg, TimeoutMarkers))
                f.IsTimeout = true;
            if (!f.IsNetwork && HasAny(msg, NetworkMarkers))
                f.IsNetwork = true;
            if (!f.IsRateLimited && HasAny(msg, RateLimitMarkers))
                f.IsRateLimited = true;
        }

        internal static bool HasAny(string s, string[] markers)
        {
            if (string.IsNullOrEmpty(s) || markers == null)
                return false;
            foreach (string m in markers)
            {
                if (!string.IsNullOrEmpty(m)
                    && s.IndexOf(m, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        internal static bool HasAnyCode(object code, string[] markers)
        {
            if (code == null || markers == null)
                return false;
            string s = code as string;
            if (s == null)
                s = code.ToString();
            return HasAny(s, markers);
        }

        internal static int? AsInt(object value)
        {
            if (value == null)
                return null;
            if (value is int)
                return (int)value;
            if (value is long)
                return (int)(long)value;
            int n;
            if (int.TryParse(Convert.ToString(value), out n))
                return n;
            return null;
        }
    }

    /// <summary>
    /// 转存 / 列目录 / 删除这类**必须有登录态**的操作，先在这里挡一下。
    /// <para>
    /// 目的不是"多一层校验"，而是把"发一个注定 401 的请求"换成一句明确的话：
    /// 游客实例（公开分享取链）没有登录态，调用方误走转存路径时能立刻看到
    /// "需要先登录"，而不是收到一条难懂的服务端错误。
    /// 分享取链路径**不调用**这里。
    /// </para>
    /// </summary>
    public static class PanLoginGuard
    {
        public static void RequireLogin(PanKind kind, bool hasCredential, string operation)
        {
            if (hasCredential)
                return;

            string panName = PanUrlParser.DisplayNameOf(kind);
            string what = string.IsNullOrEmpty(operation) ? "该操作" : operation;
            throw new QuarkApiException(
                panName + "未登录：" + what + "需要登录态。"
                + "请先在「登录」页登录后再试。");
        }
    }

    /// <summary>各 provider 暴露"最近一次校验结论"的统一接口，供 UI 分辨要不要让用户重登。</summary>
    public interface IPanLoginStateSource
    {
        PanLoginState LoginState { get; }
    }
}
