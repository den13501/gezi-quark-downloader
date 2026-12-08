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
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GeZi.Core.Models;
using GeZi.Core.Support;

namespace GeZi.Providers.Quark
{
    /// <summary>分享取链的结果（<see cref="QuarkClient.ResolveShareLinkAsync"/>）。</summary>
    public sealed class ShareLinkResolution
    {
        /// <summary>直链；null = 没取到（调用方按原逻辑提示「需重新解析分享」）。</summary>
        public string Url { get; set; }

        /// <summary>本次实际使用的分享凭证（重解析成功时是新的那个）。</summary>
        public string Stoken { get; set; }

        /// <summary>本次实际使用的 share_fid_token（重解析成功时是新的那个）。</summary>
        public string Token { get; set; }

        /// <summary>是否发生过「凭证过期 → 自动重解析」。第二次取链成败看 <see cref="Url"/>。</summary>
        public bool ReResolved { get; set; }
    }

    /// <summary>
    /// 分享取链的**编排**（2026-12-05 从 <c>MainWindow</c> 下沉到这里）。
    ///
    /// <para>
    /// 为什么搬：「先试一次 → 失败就重解析（换 stoken + 新 token）→ 再用新凭据试一次」是
    /// <b>夸克协议专有</b>的流程，写在 UI 里意味着任何非 UI 调用方（探针、将来的重试层）
    /// 都得自己抄一遍；抄漏「按 fid 找新 token」这一步就会表现成「分享明明还能打开，程序却说已失效」。
    /// </para>
    ///
    /// <para>
    /// 🚨 行为必须与搬移前**逐字一致**：网络请求的次数/顺序/参数、失败返回 null 的语义、
    /// 日志文案与出现顺序（通过 <c>note</c> 在原位置打出）都不变；这里**不新增**重试、
    /// 不把 ct 传进单页/单请求（取消时延与搬移前相同），也不使用
    /// <c>QuarkSession.DiagSink</c>（否则日志前缀会从「[详细]」变成「[网络] 夸克 …」）。
    /// </para>
    /// </summary>
    public partial class QuarkClient
    {
        /// <summary>
        /// 取一个分享内文件的直链，凭证过期时自动重解析一次。
        /// </summary>
        /// <param name="fid">分享内文件 fid（分享内稳定不变，重解析后仍用它定位）。</param>
        /// <param name="token">share_fid_token。</param>
        /// <param name="pwdId">分享 ID。</param>
        /// <param name="stoken">分享凭证。</param>
        /// <param name="passcode">提取码；无码分享为空串/null。</param>
        /// <param name="startFid">分享进入目录 fid（普通分享为 "0"）。</param>
        /// <param name="shareRelDir">文件在分享内的完整相对目录（相对 startFid；"" = 进入目录本身）。</param>
        /// <param name="onReResolved">重解析成功、第二次取链**之前**回调（新 stoken, 新 token）。</param>
        /// <param name="note">诊断输出；文案与搬移前逐字一致。</param>
        public async Task<ShareLinkResolution> ResolveShareLinkAsync(
            string fid, string token, string pwdId, string stoken, string passcode,
            string startFid, string shareRelDir,
            Action<string, string> onReResolved, Action<string> note, CancellationToken ct = default(CancellationToken))
        {
            var result = new ShareLinkResolution { Stoken = stoken, Token = token };
            if (string.IsNullOrEmpty(fid) || string.IsNullOrEmpty(pwdId))
                return result;

            // ① 先用现有凭据试一次 —— 绝大多数情况这一步就成，不值得惊动重解析
            string url = await TryShareDownloadAsync(fid, token, pwdId, stoken, note).ConfigureAwait(false);
            if (url != null)
            {
                result.Url = url;
                return result;
            }

            ct.ThrowIfCancellationRequested();

            // ② 自动重解析：换新 stoken + 新 share_fid_token
            var fresh = await TryReResolveShareTokenAsync(
                pwdId, passcode, startFid, shareRelDir, fid, ct, note).ConfigureAwait(false);
            if (fresh == null)
            {
                // 「彻底失败」那句由调用方打（它还要决定提示方式），这里只返回没取到
                return result;
            }

            result.Stoken = fresh.Item1;
            result.Token = fresh.Item2;
            result.ReResolved = true;
            if (onReResolved != null)
                onReResolved(fresh.Item1, fresh.Item2);

            // ③ 用新凭据再取一次
            result.Url = await TryShareDownloadAsync(fid, fresh.Item2, pwdId, fresh.Item1, note)
                .ConfigureAwait(false);
            return result;
        }

        /// <summary>取分享直链；吞掉一切接口异常，失败只返回 null（提示文案由上层决定）。</summary>
        private async Task<string> TryShareDownloadAsync(
            string fid, string token, string pwdId, string stoken, Action<string> note)
        {
            try
            {
                var links = await GetShareDownloadAsync(
                    new List<string> { fid },
                    new List<string> { token ?? "" },
                    pwdId, stoken).ConfigureAwait(false);
                return links == null
                    ? null
                    : links.FirstOrDefault(l => !string.IsNullOrEmpty(l.DownloadUrl)).DownloadUrl;
            }
            catch (Exception ex)
            {
                if (note != null) note("获取分享直链失败: " + ex.Message);
                return null;
            }
        }

        /// <summary>
        /// 重新解析分享：申请新 stoken → 从 startFid 起沿 shareRelDir 逐级进目录 →
        /// 在最终目录里**按 fid** 找到目标文件的**新** share_fid_token。
        /// 按 fid 匹配而不是按名字：fid 在分享内不变，比文件名可靠。
        /// </summary>
        /// <returns>null = 失败；否则 Item1 = 新 stoken，Item2 = 新 share_fid_token。</returns>
        private async Task<Tuple<string, string>> TryReResolveShareTokenAsync(
            string pwdId, string passcode, string startFid, string shareRelDir,
            string fid, CancellationToken ct, Action<string> note)
        {
            try
            {
                // ① 重新申请分享凭证（分享取消/改密码都会在这一步失败）
                string stoken = await GetStokenAsync(pwdId, passcode ?? "").ConfigureAwait(false);
                if (string.IsNullOrEmpty(stoken))
                    return null;

                // ② 从进入目录开始，沿完整相对路径逐级下钻。
                //    名字匹配做两手准备：_pathList 里存的是目录原名，而 RelDir 系列
                //    字段是 SanitizeFileName 规范化过的，原名带非法字符时两者不同。
                string pdirFid = string.IsNullOrEmpty(startFid) ? "0" : startFid;
                foreach (string seg in ShareRelPath.Segments(shareRelDir))
                {
                    ct.ThrowIfCancellationRequested();
                    var dir = await FindShareEntryAsync(pwdId, stoken, pdirFid,
                        e => e.IsDir
                             && (e.Name == seg || PathUtil.SanitizeFileName(e.Name) == seg),
                        ct).ConfigureAwait(false);
                    if (dir == null)
                        return null;   // 目录被改名/移动/删除 → 按路径找不到了
                    pdirFid = dir.Fid;
                }

                // ③ 最终目录里按 fid 定位文件，拿它的新 share_fid_token
                var file = await FindShareEntryAsync(pwdId, stoken, pdirFid,
                    e => !e.IsDir && e.Fid == fid, ct).ConfigureAwait(false);
                if (file == null || string.IsNullOrEmpty(file.Token))
                    return null;

                return Tuple.Create(stoken, file.Token);
            }
            catch (Exception ex)
            {
                if (note != null) note("自动重新解析分享失败: " + ex.Message);
                return null;
            }
        }

        /// <summary>
        /// 在分享的一个目录里**逐页**找第一个满足条件的条目，找到即停。
        /// 用一页一页的 <see cref="ShareDetailPageAsync"/> 而不是整目录拉完的
        /// <see cref="ShareDetailAsync"/>：目标文件常在靠前的页，逐页找能少拉几十页
        /// （几千项的分享整目录拉完要十几秒）。
        /// </summary>
        private async Task<QuarkFileEntry> FindShareEntryAsync(
            string pwdId, string stoken, string pdirFid,
            Func<QuarkFileEntry, bool> pred, CancellationToken ct)
        {
            for (int page = 1; page <= 200; page++)   // 200 页兜底，与 ShareDetailAsync 一致
            {
                ct.ThrowIfCancellationRequested();
                var dir = await ShareDetailPageAsync(pwdId, stoken, pdirFid, page).ConfigureAwait(false);
                if (dir == null || dir.Items == null)
                    return null;
                foreach (var e in dir.Items)
                    if (pred(e))
                        return e;
                if (!dir.HasMore)
                    break;
            }
            return null;
        }
    }
}
