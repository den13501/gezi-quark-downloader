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

namespace GeZi.Core.Api
{
    /// <summary>夸克接口的业务错误，携带原始 status/code 以便上层分级处理。</summary>
    public class QuarkApiException : Exception
    {
        public object Code { get; }
        public object Status { get; }
        /// <summary>原始 HTTP 状态码（如 401/412/429），与 JSON 中的 status 区分。</summary>
        public int? HttpStatus { get; set; }

        public QuarkApiException(string message, object code = null, object status = null, int? httpStatus = null)
            : base(message)
        {
            Code = code;
            Status = status;
            HttpStatus = httpStatus;
        }
    }

    /// <summary>
    /// 分享需要提取码（夸克 <c>code=41008</c>）。
    /// <para>
    /// 这是**正常业务分支**，不是故障：用户粘了一个需要提取码的分享链接、
    /// 但提取码框是空的，服务端就会这么回。上层应当提示用户填提取码并重试，
    /// 而不是把它记成「解析失败」让人以为链接坏了。
    /// </para>
    /// <para>
    /// 继承 <see cref="QuarkApiException"/> 是为了让所有已有的 catch 分支继续工作；
    /// 需要专门处理的调用方在前面加一个 <c>catch (PasscodeRequiredException)</c> 即可。
    /// </para>
    /// </summary>
    public class PasscodeRequiredException : QuarkApiException
    {
        /// <summary>服务端在 <c>data</c> 里顺带返回的分享标题（可能为空）。</summary>
        public string ShareTitle { get; }

        public PasscodeRequiredException(string message, string shareTitle = null,
            object code = null, object status = null)
            : base(message, code, status)
        {
            ShareTitle = shareTitle;
        }
    }
}
