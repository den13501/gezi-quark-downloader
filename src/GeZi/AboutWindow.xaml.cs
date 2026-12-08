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
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GeZi.Providers;
using GeZi.Providers.Quark;
using GeZi.Providers.Uc;
using GeZi.Providers.Aliyun;
using GeZi.Providers.Xunlei;
using GeZi.Providers.Shared;
using GeZi.Providers.Qr;

using GeZi.Services;
namespace GeZi
{
    /// <summary>
    /// 「关于」窗口：软件介绍 + 赞赏码（可点击放大）。
    /// 用户要求「和 Python Flet 版那个差不多」——Flet 版有个 `_show_about()`
    /// 带品牌行、B 站链接、应用简介、功能特性、赞赏支持。这里按当前 C# 版的实际情况
    /// **重写了介绍内容**（Flet 版那套功能描述已经对不上了）。
    /// ⚠️ 赞赏码用的是 Flet 版里那份 `APP_REWARD_LG_B64`（360×360）解出来的
    /// `Resources/reward-qr.png` —— 同一张码，没有重画。
    /// </summary>
    public partial class AboutWindow : Window
    {
        /// <summary>作者 B 站主页（沿用 Flet 版那个短链）。</summary>
        private const string BiliUrl = "https://b23.tv/gIoEfQM";

        /// <summary>
        /// 项目开源地址（GitHub）。
        /// 这类工具的用户最怕"来路不明的 exe"（见过太多捆绑木马的），
        /// 源码公开是他们判断可信度的第一依据 —— 比任何"本软件无毒"的声明都有用。
        /// </summary>
        private const string RepoUrl = "https://github.com/den13501/gezi-quark-downloader";

        /// <summary>功能特性（面向普通用户，一条一句话）。</summary>
        /// <remarks>
        /// 用户提醒「怎么没在简介里写免转存功能，这不是很大的一个特点吗」——
        /// 确实漏了。补上后顺带把「多账号」也加了（也是别人常问的）。
        /// 写法要求：**说清"对你有什么好处"**，别只写功能名。
        /// </remarks>
        /// <remarks>
        /// 改成 **两列小卡**（标题 + 一句说明），
        /// 所以这里从"一行长文字"拆成两项。写法仍是"说清对你有什么好处"。
        /// </remarks>
        private static readonly string[,] Features =
        {
            { UiText.Get("String.Code.AboutWindow.xaml.079bf86784"), UiText.Get("String.Code.AboutWindow.xaml.e62061b57b") },
            { UiText.Get("String.Code.AboutWindow.xaml.fbb34193ee"), UiText.Get("String.Code.AboutWindow.xaml.04b94c4be8") },
            { UiText.Get("String.Code.AboutWindow.xaml.aca8bee886"), UiText.Get("String.Code.AboutWindow.xaml.ef50636722") },
            { UiText.Get("String.Code.AboutWindow.xaml.c59437e36d"), UiText.Get("String.Code.AboutWindow.xaml.dd0658a10e") },
            { UiText.Get("String.Code.AboutWindow.xaml.c3e078ebae"), UiText.Get("String.Code.AboutWindow.xaml.b73355e673") },
            { UiText.Get("String.Code.AboutWindow.xaml.fb014fb110"), UiText.Get("String.Code.AboutWindow.xaml.27b030ca22") },
            { UiText.Get("String.Code.AboutWindow.xaml.7506b0438b"), UiText.Get("String.Code.AboutWindow.xaml.0fcbc8b1d4") },
            { UiText.Get("String.Code.AboutWindow.xaml.621cd04fdc"), UiText.Get("String.Code.AboutWindow.xaml.bb9fd1958c") },
            { UiText.Get("String.Code.AboutWindow.xaml.739fba4d05"), UiText.Get("String.Code.AboutWindow.xaml.8f21a8b2ac") },
        };

        public AboutWindow()
        {
            InitializeComponent();

            // 版本号从程序集读，别再手写一份（写死了迟早对不上）
            try
            {
                var ver = Assembly.GetExecutingAssembly().GetName().Version;
                VersionPillText.Text = ver == null ? "v2.4.5"
                    : ver.Revision > 0 ? "v" + ver.ToString(3) + "-zh-Hant." + ver.Revision
                    : "v" + ver.ToString(3);
            }
            catch
            {
                // 读不到程序集版本时保留 XAML 里的 v? 默认文案，窗口照常显示
            }

            BuildFeatureList();
            RefreshUpdateDot();

            Loaded += (s, e) =>
            {
                DialogChrome.ApplyRoundedCorners(this);
                // 再刷一次：启动检查是异步的，可能刚好在构造之后才完成。
                RefreshUpdateDot();
            };
        }

        // ---------------- 检查更新（2026-10-11 新增） ----------------

        private bool _checkingUpdate;

        /// <summary>按 <see cref="UpdateService.HasUpdate"/> 决定右上角红点显示与否。</summary>
        private void RefreshUpdateDot()
        {
            try
            {
                UpdateDot.Visibility = UpdateService.HasUpdate
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }
            catch
            {
                // UpdateDot 由 XAML 实例化，这里只防测试宿主没走 InitializeComponent，红点不显示不影响其它内容
            }
        }

        /// <summary>
        /// 点「检查更新」：立刻查一次（**不节流**），然后把结果明确告诉用户。
        /// 需求要求启动时**不打断用户** ——
        /// 启动只做后台检查 → 红点 + 气泡，用户不点就当没发生过。
        /// 这里是用户**主动点了**，所以有结果就该说清楚（失败也要给原因和手动地址），
        /// 与"静默"的启动检查是两回事。
        /// </summary>
        private async void OnCheckUpdateClick(object sender, RoutedEventArgs e)
        {
            if (_checkingUpdate) return;
            _checkingUpdate = true;
            CheckUpdateBtn.IsEnabled = false;
            try
            {
                var m = await UpdateService.CheckNowAsync();

                // Settings 由主窗口 Attach；正常路径一定有，防御一下免得测试宿主崩
                if (UpdateService.Settings != null)
                    UpdateService.Apply(UpdateService.Settings, m, null);
                RefreshUpdateDot();

                // ① 有新版本、但之前被忽略了 → 先问要不要恢复提醒
                //    （不能装作没有，也不能说"再点一次就好"—— 那样点了还是被忽略）
                if (m != null && UpdateService.CurrentVersion != null
                    && m.Version.CompareTo(UpdateService.CurrentVersion) > 0
                    && UpdateService.IsIgnored(m.Version))
                {
                    var resume = AppDialog.Show(this,
                        UiText.Get("String.Code.AboutWindow.xaml.e577ea38cd") + m.Version.ToDisplayString() + UiText.Get("String.Code.AboutWindow.xaml.6a6b1f0deb"),
                        UiText.Get("String.Code.AboutWindow.xaml.69a389e735"), MessageBoxButton.YesNo, MessageBoxImage.Information);
                    if (resume != MessageBoxResult.Yes) return;

                    if (UpdateService.Settings != null)
                    {
                        UpdateService.ClearIgnore(UpdateService.Settings);
                        SettingsStore.Save(UpdateService.Settings);
                    }
                    RefreshUpdateDot();
                }

                // ② 有更新（且未被忽略）→ **直接**展示详情，不再多问一层「是否查看更新详情？」
                //    「忽略此版本」的入口已挪进详情窗左下角 —— 原来它挂在那个确认框的「否」上，
                //    用户只想"不展开详情"却会**永久屏蔽该版本**，手滑代价太大。
                if (UpdateService.HasUpdate && m != null)
                {
                    OpenUpdatePrompt(m);
                    RefreshUpdateDot();
                }
                else if (UpdateService.Latest != null
                         && UpdateService.Latest.Version.CompareTo(UpdateService.CurrentVersion) > 0)
                {
                    // 有新版本但被用户忽略了 —— 不能谎称"已是最新"，要说清楚是被忽略的
                    AppDialog.Show(this,
                        UiText.Get("String.Code.AboutWindow.xaml.a5801bcd42") + UpdateService.Latest.Version.ToDisplayString() + UiText.Get("String.Code.AboutWindow.xaml.d87ed42e02")
                        + UiText.Get("String.Code.AboutWindow.xaml.fc0e32b4cd") + (UpdateService.CurrentVersion != null ? UpdateService.CurrentVersion.ToDisplayString() : "?") + "。\n\n"
                        + UiText.Get("String.Code.AboutWindow.xaml.b365952ca7"),
                        UiText.Get("String.Code.AboutWindow.xaml.69a389e735"));
                }
                else
                {
                    AppDialog.Show(this,
                        UiText.Get("String.Code.AboutWindow.xaml.7d3b749897") + (UpdateService.CurrentVersion != null ? UpdateService.CurrentVersion.ToDisplayString() : "?") + "）。",
                        UiText.Get("String.Code.AboutWindow.xaml.69a389e735"));
                }
            }
            catch (Exception ex)
            {
                AppDialog.Show(this,
                    UiText.Get("String.Code.AboutWindow.xaml.60562a2f24") + ErrorText.Describe(ex)
                    + UiText.Get("String.Code.AboutWindow.xaml.434702d0a8") + UpdateService.ReleasesPageUrl,
                    UiText.Get("String.Code.AboutWindow.xaml.69a389e735"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                _checkingUpdate = false;
                CheckUpdateBtn.IsEnabled = true;
            }
        }

        /// <summary>
        /// 把 <see cref="Features"/> 填成两列小卡（<c>FeatureList</c> 是 UniformGrid，Columns=2）。
        /// 每格 = 标题（半粗）+ 一句说明（小一号、淡色）。
        /// </summary>
        /// <summary>
        /// 打开「更新详情」窗口。
        /// 抽出来是因为有两个入口：「检查更新」按钮，以及启动气泡跳过来的场景。
        /// </summary>
        private void OpenUpdatePrompt(GeZi.Services.GitHubRelease m)
        {
            if (m == null) return;

            var prompt = new UpdatePromptWindow(m)
            {
                Owner = this,
            };
            prompt.ShowDialog();

            // 用户在详情窗里**明确**点了「忽略此版本」才落盘
            if (prompt.IgnoredByUser && UpdateService.Settings != null)
            {
                UpdateService.IgnoreCurrent(UpdateService.Settings);
                SettingsStore.Save(UpdateService.Settings);
            }
        }

        private void BuildFeatureList()
        {
            var title = (Brush)FindResource("TextPrimaryBrush");
            var desc = (Brush)FindResource("TextTertiaryBrush");
            var cardBg = (Brush)FindResource("SurfaceAltBrush");
            var cardBorder = (Brush)FindResource("BorderBrushSoft");

            int rows = Features.GetLength(0);
            for (int i = 0; i < rows; i++)
            {
                bool leftCol = (i % 2) == 0;

                var stack = new StackPanel();
                stack.Children.Add(new TextBlock
                {
                    Text = Features[i, 0],
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = title,
                });
                stack.Children.Add(new TextBlock
                {
                    Text = Features[i, 1],
                    FontSize = 10.5,
                    LineHeight = 15,
                    Margin = new Thickness(0, 3, 0, 0),
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = desc,
                });

                var cell = new Border
                {
                    Child = stack,
                    Background = cardBg,
                    BorderBrush = cardBorder,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(9),
                    Padding = new Thickness(11, 9, 11, 9),
                    Margin = new Thickness(leftCol ? 0 : 4, i < 2 ? 0 : 8, leftCol ? 4 : 0, 0),
                    SnapsToDevicePixels = true,
                };

                FeatureList.Children.Add(cell);
            }
        }

        private void OnCloseClick(object sender, RoutedEventArgs e)
        {
            try { Close(); } catch { /* 关闭按钮：窗口已关闭或正在关闭时再调 Close 无害 */ }
        }

        private void OnBiliClick(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!ShellLaunch.OpenUrl(BiliUrl))
                    AppDialog.Show(this, UiText.Get("String.Code.AboutWindow.xaml.18109627c4") + BiliUrl, UiText.Get("String.Code.AboutWindow.xaml.d948bd90f2"));
            }
            catch
            {
                // ShellLaunch.OpenUrl 内部已捕获并返回 false（下一行就是失败提示），这里只防提示框自身创建失败
            }
        }

        /// <summary>点「开源地址」→ 用默认浏览器打开 GitHub 仓库。</summary>
        private void OnRepoClick(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!ShellLaunch.OpenUrl(RepoUrl))
                    AppDialog.Show(this, UiText.Get("String.Code.AboutWindow.xaml.18109627c4") + RepoUrl, UiText.Get("String.Code.AboutWindow.xaml.d948bd90f2"));
            }
            catch
            {
                // 同上：OpenUrl 的失败已经由返回值分支处理，外层只兜提示框异常
            }
        }

        /// <summary>点赞赏码 → 弹一个放大的窗口（和 Flet 版的「赞赏支持」弹窗同一个意思）。</summary>
        private void OnQrClick(object sender, RoutedEventArgs e)
        {
            try { ShowReward(this); } catch { /* 赞赏窗只是展示，资源缺失或创建失败时最多不弹窗，不影响主流程 */ }
        }

        /// <summary>
        /// 只弹「赞赏码」小窗（**不打开整个关于窗口**）。
        /// <para>
        /// 🚨 2026-11-03 用户实测：「点赞赏支持为什么弹出旧版关于界面？」
        /// 根因是主窗口的 <c>OnAboutReward</c> 直接 <c>new AboutWindow().ShowDialog()</c> ——
        /// 把整个关于窗口（品牌区 + 功能特性 + 赞赏码）都弹出来了。
        /// 赞赏入口只该给赞赏码，所以把这段逻辑抽成**静态方法**，主窗口直接调用。
        /// </para>
        /// </summary>
        public static void ShowReward(Window owner)
        {
            var win = new Window
            {
                Owner = owner,
                Title = UiText.Get("String.Code.AboutWindow.xaml.c43224900a"),
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                SizeToContent = SizeToContent.WidthAndHeight,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                // ⚠️ 静态方法里没有实例 FindResource，统一走 Application.Current。
                Background = (Brush)Application.Current.FindResource("SurfaceBrush"),
                FontFamily = (FontFamily)Application.Current.FindResource("AppFontFamily"),
                SnapsToDevicePixels = true,
                UseLayoutRounding = true,
            };
            TextOptions.SetTextFormattingMode(win, TextFormattingMode.Display);

            // 跟小窗/关于窗一样：WindowChrome（非分层窗口，文字才清晰）+ DWM 圆角
            System.Windows.Shell.WindowChrome.SetWindowChrome(win,
                new System.Windows.Shell.WindowChrome
                {
                    CaptionHeight = 40,
                    ResizeBorderThickness = new Thickness(0),
                    CornerRadius = new CornerRadius(0),
                    GlassFrameThickness = new Thickness(0),
                    UseAeroCaptionButtons = false,
                });

            var img = new Image
            {
                Source = new BitmapImage(new Uri("pack://application:,,,/Resources/reward-qr.png")),
                Width = 340,
                Height = 340,
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);

            var close = new Button
            {
                Content = UiText.Get("String.Code.AboutWindow.xaml.09614cef6c"),
                MinWidth = 96,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 14, 0, 0),
                Style = Application.Current.FindResource("PrimaryButton") as Style,
            };
            close.Click += (s2, e2) => { try { win.Close(); } catch { /* 赞赏窗关闭按钮：窗口已关闭时再 Close 无害 */ } };

            var panel = new StackPanel { Margin = new Thickness(16) };
            panel.Children.Add(new TextBlock
            {
                Text = UiText.Get("String.Code.AboutWindow.xaml.9a6465f23b"),
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                Foreground = (Brush)Application.Current.FindResource("TextPrimaryBrush"),
            });
            panel.Children.Add(new TextBlock
            {
                Text = UiText.Get("String.Code.AboutWindow.xaml.c8a128a55c"),
                FontSize = 11,
                Margin = new Thickness(0, 4, 0, 10),
                HorizontalAlignment = HorizontalAlignment.Center,
                Foreground = (Brush)Application.Current.FindResource("TextTertiaryBrush"),
            });
            panel.Children.Add(img);
            panel.Children.Add(close);

            win.Content = new Border
            {
                BorderBrush = (Brush)Application.Current.FindResource("BorderBrushSoft"),
                BorderThickness = new Thickness(1),
                Child = panel,
            };

            win.Loaded += (s2, e2) => DialogChrome.ApplyRoundedCorners(win);
            win.ShowDialog();
        }
    }
}
