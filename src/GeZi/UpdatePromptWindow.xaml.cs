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
using System.Windows;
using System.Windows.Media;
using GeZi.Services;
using GeZi.Providers;
using GeZi.Providers.Quark;
using GeZi.Providers.Uc;
using GeZi.Providers.Aliyun;
using GeZi.Providers.Xunlei;
using GeZi.Providers.Shared;
using GeZi.Providers.Qr;

namespace GeZi
{
    /// <summary>
    /// 「更新详情」窗口（2026-10-18 新一代）。
    /// 展示"发现新版本"的关键信息（版本号 / 发布时间 / GitHub 更新说明），
    /// 「前往下载」把用户送到 Release 页（浏览器下载）。本窗口**不碰任何网络**，
    /// 保持职责单一。
    /// 旧实现把更新包托管在夸克网盘分享里，找包、转存、下载、
    /// 到期清理整套绑在夸克接口上；新版只读 GitHub Releases，安装包交给浏览器，
    /// 没有中转文件、没有覆盖安装、也没有"自我更新"的误报面。
    /// </summary>
    public partial class UpdatePromptWindow : Window
    {
        private readonly GitHubRelease _release;

        /// <summary>
        /// 用户在详情窗里点了「忽略此版本」。
        /// 由调用方（关于页）负责把它落到配置里 —— 本窗口不碰持久化。
        /// </summary>
        public bool IgnoredByUser { get; private set; }

        public UpdatePromptWindow(GitHubRelease release)
        {
            if (release == null) throw new ArgumentNullException("release");
            _release = release;

            InitializeComponent();

            NewVersionText.Text = UiText.Get("String.Code.UpdatePromptWindow.xaml.534ed33bb7") + _release.Version.ToDisplayString();
            CurrentVersionText.Text = UiText.Get("String.Code.UpdatePromptWindow.xaml.9cada11098") + (UpdateService.CurrentVersion != null
                ? UpdateService.CurrentVersion.ToDisplayString() : "?");

            // 徽章：有发布时间就显示日期，否则显示安装包大小，都没有显示版本标签
            if (_release.PublishedAt.HasValue)
                SizeText.Text = _release.PublishedAt.Value.ToLocalTime().ToString("yyyy-MM-dd") + UiText.Get("String.Code.UpdatePromptWindow.xaml.a2fb9bcc52");
            else if (_release.AssetSize > 0)
                // 🚨 2026-11-04：统一走 Util.FormatSize（1024 进制），不再手写 /1048576.0。
                SizeText.Text = Util.FormatSize(_release.AssetSize);
            else
                SizeText.Text = "v" + _release.TagName;

            // 🚨 2026-12-06：原来把 Markdown 原文塞进 TextBox，界面里全是 ## 与 **。
            //   现在按发布说明实际会用到的语法渲染成富文本（标题/列表/引用/代码块/粗体）。
            //   渲染失败不能让窗口打不开 —— 退回整段纯文本，宁可少排版也不丢内容。
            string body = string.IsNullOrWhiteSpace(_release.Body)
                ? UiText.Get("String.Code.UpdatePromptWindow.xaml.a3f82ad660")
                : _release.Body.Trim();
            try
            {
                BodyBox.Document = ReleaseNotes.Render(
                    body, 12, BrushOf("TextSecondaryBrush", Brushes.Gray),
                    BrushOf("TextTertiaryBrush", Brushes.Gray),
                    BrushOf("BorderBrushStrong", Brushes.Gainsboro));
            }
            catch
            {
                BodyBox.Document = new System.Windows.Documents.FlowDocument(
                    new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run(body)));
            }



            // 🚨 2026-11-15：Release 里没挂附件（或附件名没匹配上）时，
            // 「直接下载」没有直链可用 ⇒ 隐藏该按钮，只留「前往下载」。
            // 否则用户点了只会得到一句「打开失败」，比没有更糟。
            bool hasAsset = !string.IsNullOrEmpty(_release.AssetUrl);
            if (DownloadBtn != null)
                DownloadBtn.Visibility = hasAsset ? Visibility.Visible : Visibility.Collapsed;

            Loaded += (s, e) =>
            {
                DialogChrome.ApplyRoundedCorners(this);
            };
        }

        /// <summary>
        /// 「直接下载」：打开安装包直链（GitHub 附件 URL）。
        /// 没有直链就退回复 Release 页（而不是丢给用户一句失败）。
        /// </summary>
        private void OnDownloadClick(object sender, RoutedEventArgs e)
        {
            string url = _release.AssetUrl;
            if (string.IsNullOrEmpty(url))
            {
                OnOpenPageClick(sender, e);
                return;
            }
            OpenUrl(url);
            try { Close(); } catch { /* 地址已交给浏览器；关提示窗失败只留一个空窗，用户可自己关 */ }
        }

        /// <summary>「前往下载」：打开 Release 详情页（浏览器下载安装包）。</summary>
        private void OnOpenPageClick(object sender, RoutedEventArgs e)
        {
            string url = _release.HtmlUrl;
            if (string.IsNullOrEmpty(url))
                url = UpdateService.ReleasesPageUrl;
            OpenUrl(url);
            try { Close(); } catch { /* 同上：链接已打开，关闭失败不影响更新提示的其它入口 */ }
        }

        /// <summary>用默认浏览器打开一个地址；失败就把地址摆出来让用户手动复制。</summary>
        private void OpenUrl(string url)
        {
            try
            {
                if (!ShellLaunch.OpenUrl(url))
                    AppDialog.Show(this, UiText.Get("String.Code.UpdatePromptWindow.xaml.18109627c4") + url, UiText.Get("String.Code.UpdatePromptWindow.xaml.f4a45efaf1"));
            }
            catch (Exception)
            {
                // 两种失败（ShellLaunch 返回 false / 抛异常）给同一句可操作的话：
                // 直接把网址摆出来让用户手动复制，不再贴异常原文。
                AppDialog.Show(this, UiText.Get("String.Code.UpdatePromptWindow.xaml.18109627c4") + url, UiText.Get("String.Code.UpdatePromptWindow.xaml.f4a45efaf1"));
            }
        }

        /// <summary>
        /// 「忽略此版本」：记下标记，由调用方落盘（之后不再提示这个版本）。
        /// 与「暂不」的区别：「暂不」只是这次不看，下次还会提醒。
        /// </summary>
        private void OnIgnoreClick(object sender, RoutedEventArgs e)
        {
            IgnoredByUser = true;
            try { Close(); } catch { /* 忽略标记已记在内存，关窗失败不影响下次启动的判断 */ }
        }

        /// <summary>取主题画笔；资源缺失（设计期 / 无主题宿主）时用给定兜底色。</summary>
        private Brush BrushOf(string key, Brush fallback)
        {
            try
            {
                var b = FindResource(key) as Brush;
                if (b != null) return b;
            }
            catch
            {
                // 资源字典没加载（设计期、测试宿主）→ 用兜底色，渲染不能因此中断
            }
            return fallback;
        }

        private void OnCloseClick(object sender, RoutedEventArgs e)
        {
            try { Close(); } catch { /* 关闭提示窗，失败时窗口已不存在 */ }
        }
    }
}
