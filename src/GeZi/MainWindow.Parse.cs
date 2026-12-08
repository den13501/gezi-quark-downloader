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
using System.Threading.Tasks;
using GeZi.Core.Api;
using GeZi.Providers.Shared;

namespace GeZi
{
    /// <summary>
    /// 「解析」入口的补充逻辑：分享口令解析 + 解析过程的灵动岛提示。
    /// <para>
    /// 拆出来单独放一个 partial，是因为这块跟目录浏览、网盘切换都无关，
    /// 混在 <c>MainWindow.Browse.cs</c> 里会越来越难找。
    /// </para>
    /// </summary>
    public partial class MainWindow
    {
        /// <summary>
        /// 解析过程的轻提示（灵动岛）。
        /// <para>
        /// ⚠️ 用轻提示而不是弹窗：解析是高频操作，弹窗会挡住界面、还要点一下才能关，
        /// 连续解析几个分享时非常烦人。真正需要用户决策的场合才用 <c>AppDialog</c>。
        /// </para>
        /// </summary>
        private void NoticeParse(string message)
        {
            if (string.IsNullOrEmpty(message))
                return;
            RunOnUi(() =>
            {
                try
                {
                    ShowIslandNotice(message);
                }
                // 岛内提示只是可选反馈，ShowIslandNotice 抛异常不能影响解析结果与剪贴板流程
                catch { }
            });
        }

        /// <summary>
        /// 解析分享口令。
        /// <para>
        /// 触发场景：用户粘进来的东西既不是四家网盘的链接，也不是 <c>/s/xxx</c> 形态的
        /// 分享 ID —— 但看起来像一句口令（中文口令、含「提取码/口令/pan.」等关键词、
        /// 或 6~40 位的纯字母数字短码）。
        /// </para>
        /// <para>
        /// 流程：先判断像不像口令 → 不像就提示「请输入链接和口令」；
        /// 像就去问口令解析服务（迅雷官方 / 星海）→ 成功就把链接填回输入框再走正常解析，
        /// 失败就把原因用灵动岛报出来。
        /// </para>
        /// </summary>
        private async Task ParseShareCommandAsync(string text)
        {
            if (!ShareCommandResolver.LooksLikeCommand(text))
            {
                Log(UiText.Get("String.Code.MainWindow.Parse.30c7586c34"));
                NoticeParse(UiText.Get("String.Code.MainWindow.Parse.f0a7524cda"));
                return;
            }

            long t0 = BusyClock();
            if (!BeginBusy(ParseBtn, UiText.Get("String.Code.MainWindow.Parse.16da0cd5ac")))
                return;
            SetBusy(true);
            try
            {
                var r = await ShareCommandResolver.ResolveAsync(text).ConfigureAwait(true);
                if (r == null || !r.Success || string.IsNullOrEmpty(r.Url))
                {
                    string reason = (r != null && !string.IsNullOrEmpty(r.Reason))
                        ? r.Reason
                        : UiText.Get("String.Code.MainWindow.Parse.41640df00d");
                    Log(UiText.Get("String.Code.MainWindow.Parse.ade76d95b1") + reason + UiText.Get("String.Code.MainWindow.Parse.6e4a4341de") + (text ?? "").Trim().Length + UiText.Get("String.Code.MainWindow.Parse.3cac0b798f"));
                    NoticeParse(reason);
                    return;
                }

                // 解析成功：把链接填回输入框，让用户看得见"变成了什么"，
                // 然后走正常的分享解析流程。
                Log(UiText.Get("String.Code.MainWindow.Parse.22184e0cd8") + PanUrlParser.DisplayNameOf(r.Kind ?? PanKind.Quark) + UiText.Get("String.Code.MainWindow.Parse.c2581f316d"));
                if (LinkBox != null)
                {
                    LinkBox.Text = r.Url;
                    LinkBox.CaretIndex = LinkBox.Text.Length;
                }
                if (!string.IsNullOrEmpty(r.Passcode) && PassBox != null)
                    PassBox.Text = r.Passcode;

                NoticeParse(UiText.Get("String.Code.MainWindow.Parse.446bd12f15"));
                // alreadyBusy=true：这个按钮的忙态是本方法开的，别让 ParseShareCoreAsync
                // 再 BeginBusy 一次（它见到按钮已在忙会直接 return，等于口令解析白跑）。
                await ParseShareCoreAsync(true).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                Log(UiText.Get("String.Code.MainWindow.Parse.2aa96669ae") + ex.Message);
                NoticeParse(UiText.Get("String.Code.MainWindow.Parse.160b37ae28"));
            }
            finally
            {
                SetBusy(false);
                await EndBusyAsync(ParseBtn, t0);
            }
        }
    }
}
