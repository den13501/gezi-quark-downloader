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

// ---- 本文件是 MainWindow 的 partial 之一（代码规范化拆分，2026-10-24） ----
// 成员按功能归组，全部成员声明在同一 partial 类里，作用域与拆分前完全一致。
// 职责：其它零散成员

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;   // ToggleButton（续传列表的真复选框）
using System.Windows.Data;                  // Binding（同上）
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;   // RenderTargetBitmap（主题切换的双快照）
using System.Windows.Threading;
using GeZi.Core.Api;
using GeZi.DownloadEngine;
using GeZi.Core.Models;
using GeZi.Core.Support;
using GeZi.Services;
using System.Text.RegularExpressions;
using Button = System.Windows.Controls.Button;
using Orientation = System.Windows.Controls.Orientation;
using SelectionMode = System.Windows.Controls.SelectionMode;
using MessageBox = System.Windows.MessageBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Run = System.Windows.Documents.Run;
using TextTrimming = System.Windows.TextTrimming;
using DiagClock = System.Diagnostics.Stopwatch;
using GeZi.Providers;
using GeZi.Providers.Quark;
using GeZi.Providers.Uc;
using GeZi.Providers.Aliyun;
using GeZi.Providers.Xunlei;
using GeZi.Providers.Shared;
using GeZi.Providers.Qr;
using ShapePath = System.Windows.Shapes.Path;   // 避免与 System.IO.Path 撞名

namespace GeZi
{
    public partial class MainWindow : Window
    {

        /// <summary>当前账号的容量（总 / 已用）。取不到时返回 (0,0)，界面回退"未知"。</summary>
        private async Task<(long total, long used)> OwnCapacityAsync()
        {
            if (OwnIsQuarkLike)
                return await _panAccount.Client.GetCapacityAsync().ConfigureAwait(true);

            if (_panAccount.OwnProvider == null)
                return (0, 0);
            var space = await _panAccount.OwnProvider.GetSpaceAsync().ConfigureAwait(true);
            PersistProviderToken();      // 取容量会换 access_token，可能轮换 refresh_token
            return space == null ? (0, 0) : (space.Total, space.Used);
        }


        /// <summary>
        /// 主窗消息钩子，处理两条消息：
        ///   · <see cref="App.WmActivateMain"/>：另一个实例请我把窗口拉起来；
        ///   · <see cref="NativeMethods.WM_CLIPBOARDUPDATE"/>：剪贴板内容变了
        ///     （只在设置里开着「剪贴板自动解析」时才注册，见 <see cref="ApplyClipboardListener"/>）。
        /// 为什么让**收到消息的旧进程**自己激活，而不是让新进程去 SetForegroundWindow：
        /// Windows 的前台锁定不允许后台进程抢焦点，新进程调用往往只让任务栏闪一下。
        /// 旧进程是被"用户操作"触发的，激活才有效。
        /// </summary>
        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == App.WmActivateMain)
            {
                RestoreFromTray();
                handled = true;
            }
            else if (msg == NativeMethods.WM_CLIPBOARDUPDATE)
            {
                // ⚠️ 不置 handled：这是系统的广播性质通知，本程序只是订阅者之一，
                //    没有理由把它吃掉（也避免将来其它组件想接同一条消息时被拦）。
                OnClipboardChanged();
            }
            return IntPtr.Zero;
        }


        protected override void OnClosed(EventArgs e)
        {
            try { _logFlushTimer?.Stop(); } catch { /* 退出路径停日志刷新定时器；停不掉最多多跑一次空回调，进程随即结束。 */ }
            // 小贴士的 45 秒轮换定时器：主窗生命周期等于进程，这里停掉只是让退出更干净
            // （托盘常驻路径下窗口不关，不受影响）。
            try { _tipTimer?.Stop(); } catch { /* 退出路径停小贴士轮换；停不掉只会多跑一次空回调 */ }
            try { _sleepGuardTimer?.Stop(); } catch { /* 退出路径停睡眠守护定时器；后面 SleepGuard.Release() 是独立的，仍会把「阻止睡眠」交还系统。 */ }
            // 释放保活。其实进程退出时线程级状态会自动释放，这里显式写更清楚，
            // 也避免"关窗后进程还活着"的路径（如托盘常驻）把保活留着。
            try { SleepGuard.Release(); } catch { }
            try { _panAccount.Client?.StopKeepAlive(); } catch { /* StopKeepAlive 失败只让后台保活线程晚一点结束；进程退出时线程与连接由系统一并回收。 */ }
            // 多网盘客户端：不释放会留下未关闭的 HttpClient 与连接池
            try { _share.Provider?.Dispose(); _share.Provider = null; } catch { }
            // ⚠️ 托盘图标必须释放：不释放的话进程退出后图标会留在通知区，
            //    鼠标划过去才消失（最经典的托盘 bug）。
            try { _tray?.Dispose(); _tray = null; } catch { }
            try { _mini?.Shutdown(); } catch { /* 小窗 Shutdown 只停它自己的定时器与集合事件，失败不影响主窗关闭与 Application.Shutdown。 */ }
            // 摘掉剪贴板监听：进程退出时系统也会回收这条注册，但显式摘掉更干净，
            // 且与 SourceInitialized 里的注册成对出现（窗口在托盘常驻期间一直持有它）。
            try
            {
                if (_clipboardHookHwnd != IntPtr.Zero)
                {
                    NativeMethods.RemoveClipboardFormatListener(_clipboardHookHwnd);
                    _clipboardHookHwnd = IntPtr.Zero;
                }
            }
            catch
            {
                // 进程退出时系统会回收 WM_CLIPBOARDUPDATE 注册；这里显式摘是为了与 SourceInitialized 的注册成对出现，失败无残留。
            }
            base.OnClosed(e);
        }


        // ---------------- 解析历史面板（2026-10-09） ----------------
        // 数据在 HistoryStore（GeZi.state.json 里的 Shares），这里只管画与开关。
        // 布局照选定稿：整窗压暗 + **居中**卡片，列表按 今天 / 昨天 / 更早 分组，
        // 一行 = 文件夹图标 + 名称 + 「时间 · 分享 ID · 提取码」，悬停整行高亮。

        /// <summary>
        /// 窗口级按键。**目前只处理 Esc**（关闭浮层面板）。
        /// 🚨 第三方分支那一整套快捷键（1/2/3 切页、h 开历史、a/d/x/g 等）
        /// 我们**不采纳**，所以这里刻意不做任何单键分发 —— 只保留
        /// 「面板开着时 Esc 关闭」这一条**必要**行为：面板自己的文案就写着
        /// 「按 Esc、或点面板外的空白处关闭」，不实现就是骗用户。
        /// </summary>
        private void OnMainKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape) return;
            // 🚨 2026-11-15 就地改名（解析历史 / 收藏夹里名字原地变输入框）：
            //   正在改名字时，Esc 是「取消改名」，**不是**「关掉面板」。
            //   ⚠️ 这里用的是 PreviewKeyDown（隧道事件，由外往里），
            //      窗口比输入框**先**收到 Esc —— 所以必须在这里拦下来，
            //      否则按 Esc 取消改名的同时，整个面板也被关掉了。
            if (InlineNameEditor.AnyEditing)
            {
                e.Handled = true;
                return;
            }
            // 🚨 2026-11-15 收藏夹也写了「按 Esc 关闭」，所以两个面板都要认 Esc。
            //   先判收藏夹：它叠在解析历史上层开着的话，先关最上面那个。
            if (FavoriteOpen)
            {
                HideFavoritePanel();
                e.Handled = true;
                return;
            }
            if (!HistoryOpen) return;
            HideHistoryPanel();
            e.Handled = true;
        }


        /// <summary>
        /// 文件列表的左键点击策略（在 PreviewMouseLeftButtonDown / 隧道阶段统一裁决）：
        ///   · **Shift+点击 = 离散多选**（只切换点中的这一项），**不做连选**；
        ///   · **Ctrl+点击 = 只选中这一个**；
        ///   · 单击 = WPF 默认行为（选中）；**进目录请双击**（见 <see cref="OnFileListDoubleClick"/>）。
        /// WPF 的 `SelectionMode="Extended"` 里：
        ///   · Ctrl+点击  = 切换单项（离散多选）
        ///   · **Shift+点击 = 连选**：把"锚点项"到当前项**整段**都选上
        /// 用户要的是「可以使用 shift 多选，但**不是连选**」——
        /// 也就是 Shift 只作用于**点中的那一个**，不拉区间。
        /// 所以在隧道阶段把它拦下来自己处理，并 `e.Handled = true` 阻止 WPF 的连选。
        /// ⚠️ 不拦的话会怎样：选中第 1 个、Shift+点第 5 个 → 1~5 全被选上（连选）。
        /// </summary>
        private void OnListPreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            var mods = Keyboard.Modifiers;
            var item = FindListBoxItem(e.OriginalSource as DependencyObject);
            if (item == null)
                return;   // 点在空白处：交给默认处理（清空选择）

            // ① Shift+点击 = 离散多选（只切换点中的这一项）
            if ((mods & ModifierKeys.Shift) != 0)
            {
                e.Handled = true;                    // 关键：阻止 WPF 的"连选"
                item.IsSelected = !item.IsSelected;
                try { item.Focus(); } catch { /* 选中态已在上一行改好，Focus 只是把键盘操作接到这一行；聚焦失败不影响选择结果。 */ }
                return;
            }

            // ② Ctrl+点击 = **按用户要求关掉**（原来它是"切换单项"）。
            //    现在让它表现为"只选中这一个"，且**不进目录** ——
            //    这是单击变"进入"之后，选中文件夹的主要入口之一。
            if ((mods & ModifierKeys.Control) != 0)
            {
                e.Handled = true;
                var lb = sender as ListBox;
                if (lb != null) lb.SelectedItems.Clear();
                item.IsSelected = true;
                try { item.Focus(); } catch { /* 同一段逻辑：SelectedItems 已清空并选中本行，Focus 失败只影响键盘焦点。 */ }
                return;
            }

            // ③ 不按修饰键、点是文件 = WPF 默认行为（选中）。
            // 🚨 原版（第三方分支 v2.4）这里是「单击文件夹 = 直接进入」，
            //    我们**不要**这个行为 —— 用户明确要求保留「双击进入」，单击只做选中。
            //    所以这里直接落到 ④，不做任何拦截。
            // ④ 单击 / 其它情况：完全走 WPF 默认行为（选中）
        }


        /// <summary>从鼠标命中的可视元素往上找 ListBoxItem。</summary>
        private static ListBoxItem FindListBoxItem(DependencyObject d)
        {
            while (d != null)
            {
                if (d is ListBoxItem it) return it;
                d = System.Windows.Media.VisualTreeHelper.GetParent(d);
            }
            return null;
        }


        /// <summary>工具栏按钮的「图标 + 文字」内容（与 XAML 里手写的结构一致）。</summary>
        private UIElement BuildToolIconText(string iconKey, string text, double strokeThickness)
        {
            var geo = TryFindResource(iconKey) as System.Windows.Media.Geometry;
            var path = new ShapePath
            {
                Data = geo,
                Stretch = Stretch.Uniform,
                Width = 12,
                Height = 12,
                VerticalAlignment = VerticalAlignment.Center,
                StrokeThickness = strokeThickness,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
            };
            var brush = TryFindResource("TextSecondaryBrush") as Brush;
            if (brush != null) path.Stroke = brush;

            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(path);
            sp.Children.Add(new TextBlock
            {
                Text = text,
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            });
            return sp;
        }


        private void OnClearDone(object sender, RoutedEventArgs e)
        {
            for (int i = _tasks.Count - 1; i >= 0; i--)
            {
                var s = _tasks[i].State;
                // 含 Cancelling：用户点了取消就说明不想要它了，
                // 不该逼他等下载器慢慢退出之后才能清掉。
                if (s == JobState.Completed || s == JobState.Failed
                    || s == JobState.Cancelled || s == JobState.Cancelling
                    || s == JobState.Skipped)
                    RemoveTaskRowAt(i);
            }
            SyncPending();
            UpdatePauseAllButton(force: true);
        }


        /// <summary>
        /// 从右键菜单的动作里取出**要操作的全部任务**。
        /// 原来只取 `SelectedItem`（一个）—— 于是"Shift 离散多选之后
        /// 右键暂停/删除"只会作用于其中一个（用户反馈）。现在把选中的全取出来；
        /// 没选中任何行时回退到菜单项自己的 Tag（行内按钮那条路径）。
        /// </summary>
        private List<TaskItem> TasksFromMenu(object sender)
        {
            var list = TaskList.SelectedItems.OfType<TaskItem>().ToList();
            if (list.Count > 0) return list;
            var one = (sender as System.Windows.Controls.MenuItem)?.Tag as TaskItem;
            return one != null ? new List<TaskItem> { one } : new List<TaskItem>();
        }


        /// <summary>从右键菜单的动作里取出目标任务：优先用选中的，回退按钮 Tag。</summary>
        private TaskItem TaskFromMenu(object sender)
        {
            return (TaskList.SelectedItem as TaskItem)
                   ?? ((sender as System.Windows.Controls.MenuItem)?.Tag as TaskItem);
        }


        // ⚠️ 2026-11-01（用户要求）：RemoveTaskRecord(TaskItem) 已删除。
        //    它的唯一调用者是右键菜单的「仅移除记录」，该入口已按用户要求整项移除。
        //    「删除并移除」（OnTaskDeleteLocal）走的是 CancelJob + DeleteRound 那条完整路径，
        //    不经过这里，功能不受影响。


        /// <summary>删除本地文件的一轮尝试（删分片路径 + 目标文件 + 占用兜底）。</summary>
        private void DeleteRound(string dest, out int deleted, out int delayed, List<string> failed)
        {
            deleted = 0;
            delayed = 0;

            // 分片目录 + 续传元数据的清理。
            // 这里原来写死 `dest + ".qparts"` / `dest + ".qmeta"`，
            // **完全没有考虑「默认分片位置」设置** —— 一旦用户在设置页把分片根目录
            // 指到别处（或事后改过），分片实际落在 `{root}\{slug}_{fnv8}\parts`，
            // 而删除逻辑还在删目标旁边的 `.qparts`，于是"分片根本没删掉"。
            // 现在改为复用下载器**同一份**路径推导（PartsPaths.ResolvePaths），
            // 并把「当前 + 历史用过的」全部根目录都覆盖到 —— 用户反复改过设置时，
            // 散落在多个旧根目录下的残片也能一次清干净。
            // 融合引擎的续传记录（.geziresume）不在 EnumeratePartialPaths 的覆盖范围内，
            // 那个方法只认老引擎的 .qparts / .qmeta。所以「删除并移除文件」之后
            // 目标文件没了、.geziresume 还留在旁边（用户实测：删完还剩一个 3 KB 的文件）。
            // 这里单独清一次。
            // 2026-11-22：顺序写的新落盘实现（分片独立落盘 + 流式合并）会在目标文件旁边
            // 留一个 `.geziparts` 临时目录。它不在 PartsPaths 的覆盖范围里，
            // 不单独清就会留下几百 MB 的残片（用户看到的「删了还占空间」）。
            try
            {
                string fragDir = dest + GeZi.DownloadEngine.Storage.FragmentMergeStorage.PartsDirSuffix;
                if (Directory.Exists(fragDir))
                {
                    Directory.Delete(fragDir, true);
                    deleted++;
                }
            }
            catch (Exception ex)
            {
                failed.Add(dest + UiText.Get("String.Code.MainWindow.Misc.e3047bc30b") + ex.Message);
            }

            try
            {
                string resumeFile = dest + ".geziresume";
                if (File.Exists(resumeFile))
                {
                    File.Delete(resumeFile);
                    deleted++;
                }
            }
            catch (Exception ex)
            {
                // 🚨 2026-11-06：原来这里 catch{} 静默吞掉，
                //    「删不掉」根本不会进 failed，删除线程会误判「已删净」而提前退出。
                //    必须登记失败，让 DeleteLocalFiles 继续重试。
                failed.Add(dest + ".geziresume — " + ex.Message);
            }

            foreach (string p in PartsPaths.EnumeratePartialPaths(dest, AllPartsRoots()))
            {
                try
                {
                    if (Directory.Exists(p))
                    {
                        Directory.Delete(p, true);
                        deleted++;
                    }
                    else if (File.Exists(p))
                    {
                        File.Delete(p);
                        deleted++;
                    }
                }
                catch (Exception ex) { failed.Add(p + " — " + ex.Message); }
            }

            // 目标文件本身
            try
            {
                if (File.Exists(dest))
                {
                    File.Delete(dest);
                    deleted++;
                }
            }
            catch (IOException)
            {
                // 被占用（播放器/预览）：登记重启后删除，比直接失败体验好得多。
                if (NativeMethods.MoveFileEx(dest, null, NativeMethods.MOVEFILE_DELAY_UNTIL_REBOOT))
                    delayed++;
                else
                    failed.Add(dest + UiText.Get("String.Code.MainWindow.Misc.f811de90cd"));
            }
            catch (Exception ex) { failed.Add(dest + " — " + ex.Message); }
        }


        /// <summary>
        /// 「重新检测」—— 探测播放器。
        /// </summary>
        /// <remarks>
        /// ⚠️ 必须异步：<see cref="PlayerLocator.Find"/> 除了读注册表、查几个固定路径，
        /// 还会**遍历整个 PATH** 逐个 <c>File.Exists</c>。PATH 里只要有一个网络路径，
        /// 这一步就会卡好几秒 —— 原来是同步调用，等于把整个窗口冻住（点哪都没反应）。
        /// 现在把探测丢到后台线程，按钮就地显示「检测中」+ 转圈。
        /// </remarks>
        private async void OnRecheckPlayer(object sender, RoutedEventArgs e)
        {
            long t0 = BusyClock();
            if (!BeginBusy(RecheckPlayerBtn, UiText.Get("String.Code.MainWindow.Misc.416b034177"))) return;
            try
            {
                PlayerLocator.Player p;
                try
                {
                    p = await Task.Run(() => PlayerLocator.Find());
                }
                catch (Exception ex)
                {
                    // 🚨 2026-11-04：播放器卡拆成「结论 + 路径 + 圆点」三个控件后，
                    //   失败分支不能再只写 PlayerStatusText（那样圆点还停在旧颜色）。
                    //   统一交给 ApplyPlayerStatus 的 catch 分支处理。
                    ApplyPlayerStatus(null);
                    if (PlayerPathText != null)
                    {
                        PlayerPathText.Text = UiText.Get("String.Code.MainWindow.Misc.cb423440d1") + ex.Message;
                        PlayerPathText.ToolTip = PlayerPathText.Text;
                    }
                    return;
                }
                ApplyPlayerStatus(p);
            }
            finally
            {
                await EndBusyAsync(RecheckPlayerBtn, t0);
            }
        }


        private void OnGetVlc(object sender, RoutedEventArgs e)
        {
            const string url = "https://www.videolan.org/vlc/";
            // 这个按钮只负责打开官方页面，不会偷偷下载或安装播放器。
            // ShellLaunch 与 Python webbrowser.open 对齐，激活已有默认浏览器实例。
            // 都失败就**弹窗**给用户，并把网址原文显示出来供复制 —— Log 里
            // 可能被大量日志淹没，弹窗不会。
            if (!ShellLaunch.OpenUrl(url))
            {
                Log(UiText.Get("String.Code.MainWindow.Misc.07e2d77a75") + url);
                AppDialog.Show(this,
                    UiText.Get("String.Code.MainWindow.Misc.1ad104658a") + url,
                    UiText.Get("String.Code.MainWindow.Misc.7c81a46ea2"),
                    System.Windows.MessageBoxButton.OK,
                    System.Windows.MessageBoxImage.Information);
            }
        }


        static MainWindow()
        {
            // 防止"改了核心常量却忘了改 UI 档位"这类不一致再次发生。
            // 这种 bug 很隐蔽：界面看起来正常，实际选的值被悄悄夹掉，
            // 用户会觉得程序在骗他。宁可启动就炸，也不要静默失配。
            int last = ThreadPresets[ThreadPresets.Length - 1];
            if (last != ConcurrencyCap)
            {
                throw new InvalidOperationException(
                    UiText.Get("String.Code.MainWindow.Misc.36b2e83d42") + last +
                    UiText.Get("String.Code.MainWindow.Misc.739d4aacba") + ConcurrencyCap +
                    UiText.Get("String.Code.MainWindow.Misc.f34386dea3"));
            }
        }


        private static int PresetToIndex(int threads)
        {
            int best = 1, bestDiff = int.MaxValue;
            for (int i = 0; i < ThreadPresets.Length; i++)
            {
                int diff = Math.Abs(ThreadPresets[i] - threads);
                if (diff < bestDiff) { bestDiff = diff; best = i; }
            }
            return best;
        }


        /// <summary>
        /// 应用设置变更。
        /// 曾经的实现是无条件 Dispose + new。但保存设置（改并发/连接预算）时
        /// 下载往往正在跑：Dispose 会把内部 SemaphoreSlim 一起释放，
        /// 而此刻 RunOneAsync 正持有它 —— 接下来的 sem.Release() 就抛
        /// ObjectDisposedException("已释放该信号量")，任务被中断且提示莫名其妙。
        /// 更隐蔽的后果：RunJobs 读的是字段 _scheduler，旧对象被 Dispose 后
        /// 新对象上位，于是"正在跑的那批"用旧限流、"新点的"用新限流 ——
        /// 两个 scheduler 并存，ConcurrentTasks 限流直接失效。
        /// 现在的策略：
        ///   - 空闲时：正常重建（新并发数立即生效）
        ///   - 下载中：只更新 SettingsStore，并提示"并发数将在下次下载生效"。
        ///            绝不 Dispose 正在用的对象。
        /// </summary>
        /// <summary>
        /// 实际生效的「同时下载任务数」。
        ///
        /// <para>2026-12-05 用户拍板的两条硬约束：</para>
        /// <list type="bullet">
        /// <item><b>机械盘 → 1</b>。同时跑多个任务时，磁头要在几个文件的落盘位置之间来回寻道，
        /// 总吞吐被寻道吃掉，并发越高反而越慢。判不出盘型（USB 桥、网络盘）也按机械盘处理
        /// （<c>DiskMedia.TreatsAsHdd</c> 的保守约定）。</item>
        /// <item><b>固态盘 → 最多 3</b>（原来放到 6）。3 条以上时连接会在服务端排队、互相争抢，
        /// 总速不会再涨，反而把单任务的速度摊薄了。</item>
        /// </list>
        /// <para>返回值同时用于调度器构造、线程分配与诊断日志 —— 日志里看到的必须是
        /// 真正生效的数字，而不是设置里那个被夹过的名义值。</para>
        /// </summary>
        private int EffectiveConcurrentTasks()
        {
            int user = _settings != null ? _settings.ConcurrentTasks : 3;
            if (user < 1) user = 1;
            if (user > 3) user = 3;

            string dir = _settings != null ? _settings.OutDir : null;
            try
            {
                if (!string.IsNullOrEmpty(dir)
                    && GeZi.DownloadEngine.Storage.DiskMedia.TreatsAsHdd(dir))
                    return 1;
            }
            catch
            {
                // 盘型探测抛异常（罕见）：宁可按机械盘压到 1，也不并发灌一块来路不明的盘
                return 1;
            }
            return user;
        }


        private void RecreateScheduler()
        {
            // 连接上限现在由下载引擎 / QuarkSession 各自显式设定，
            // 不再暴露"全局连接预算"给用户（原来的设置项实际不起作用）。
            // NetworkConfig.Apply 仍在调度器构造里以固定值调用一次，兜底全局 DefaultConnectionLimit。
            if (_batchRunning)
            {
                // 正在下载：绝不触碰现有 scheduler，避免上面描述的两种事故。
                Log(UiText.Get("String.Code.MainWindow.Misc.eabc3e3db2"));
                return;
            }

            // 空闲：安全地重建
            try { _scheduler?.Dispose(); } catch { }
            _scheduler = new DownloadScheduler(EffectiveConcurrentTasks());
            _scheduler.Log = LogFromWorker;
            _scheduler.Diagnostics = OnDiagnostics;
            ApplyFusionSettingsToScheduler();
        }


        /// <summary>
        /// 把「落盘方式」等融合引擎相关设置推给调度器。
        /// 老引擎不看这两项（它固定「独立分片 + 边合并」），所以只在融合引擎分支里生效。
        /// </summary>
        private void ApplyFusionSettingsToScheduler()
        {
            if (_scheduler == null) return;
            // 🚨🚨 2026-11-03：恢复「让用户选落盘方式」（用户明确要求）。
            //
            //   2026-10-24 曾经统一成「共写 + 16 MB 写合并」，把选择权收走了 ——
            //   理由是固态盘和机械盘走同一套更简单。但机械盘用户确实需要顺序写
            //   （全程顺序 I/O，磁头不来回跳）。所以现在两套都保留，由设置页决定：
            //     · 0 = Sequential（顺序写，机械盘推荐）
            //     · 1 = Shared（共写，默认，固态盘推荐）
            //
            //   ⚠️ 默认值仍然是 Shared —— 那是被大量实测验证过的那条路径。
            //      顺序写从未启用过，第一次开放给用户时必须自己实测续传 + MD5。
            // 🚨🚨 2026-11-07：用户明确「不要顺序写了」。
            //   严格连续前缀模型有队头阻塞（速度 1.67MB/s 但进度只涨 0.27MB/10s）、
            //   进度与磁盘背离、无法边下边看三个缺陷，且机械盘友好能力**共写本来就具备**
            //   （hdd 时 512/64MB 写合并批次 + HddMaxConcurrency 降并发）。
            //   ⇒ 落盘方式恒定共写；枚举与 SequentialFileStorage 实现保留作兼容兜底，不删除
            //   （老 GeZi.config.xml 存过 0/Sequential，删了会让反序列化炸掉、登录态全丢）。
            // 2026-11-19：这一行原来是硬编码 Shared —— 它比「归一化」更狠，
            // 不管设置里写什么，调度器永远被告知走共写，于是顺序写根本不可能生效。
            //
            // 2026-11-22：顺序写已下架（用户拍板），落盘方式恒为共写。
            //   这里保持 null（不指定），实际值由 DiskMedia.StorageModeForPath 决定（当前恒 Shared）。
            //   以后要恢复顺序写：把 StorageModeForPath 改回 AutoModeForPath，再决定是否恢复
            //   设置页的单选与这段 0/1/2 的映射。
            _scheduler.FusionStorageMode = null;
            // 0 = 用 SequentialFileStorage 的默认窗口（32 MB）。
            _scheduler.FusionSequentialWindowBytes = 0;
            // 机械盘连接上限：用户可以自己调（设置页「机械盘连接上限」）。
            // 调度器只在 DiskMedia 判定为 HDD 时才用它，固态盘不受影响。
            _scheduler.HddMaxConcurrency = _settings.HddMaxConcurrency;
        }


        /// <summary>把轮询结果翻译成给用户看的过期/失败说明（未识别的码原样展示，不吞信息）。</summary>
        private static string DescribeExpired(QrPollResult r)
        {
            if (r.Status == -1)
                return UiText.Get("String.Code.MainWindow.Misc.bed971fe1e");
            if (!string.IsNullOrEmpty(r.Message))
                return UiText.Get("String.Code.MainWindow.Misc.f9302ac63f") + r.Message + "）。";
            return UiText.Get("String.Code.MainWindow.Misc.7cf78a917a");
        }


        /// <summary>
        /// 取**真实**的账号昵称与头像（登录时、手动刷新时共用这一份）。
        /// `ValidateAsync` 里的昵称**永远**是兜底的"已登录用户" ——
        /// account/info 挂在 `pan.quark.cn`，.NET 的 SChannel 必然被 WAF RST（见上面长注释）。
        /// 真名和头像只能借 OpenSSL 桥（OpenSSL 3.5.7 能过）。
        /// ⚠️ **踩过的坑**：手动刷新那一版只调了 `ValidateAsync`、没走 OpenSSL 桥，
        /// 于是把好名字覆盖成了"已登录用户"（用户实测：「点了右上角刷新之后我的名字没了」）。
        /// 所以刷新与登录**必须走同一个方法**。
        /// </summary>
        private async Task<(bool valid, string nick, string avatar)> ResolveAccountInfoAsync(
            QuarkClient client, string cookie,
            bool? knownValid = null, string knownNick = null, bool forceRefresh = false)
        {
            // 外层（ApplyLoginAsync）刚刚已经调过一次 ValidateAsync，这里再调一次等于
            // 白多一次网络往返（实测每次 0.5~1.5 秒，夸克 account/info 还要走 WAF 兜底）。
            bool valid;
            string nick;
            if (knownValid.HasValue)
            {
                valid = knownValid.Value;
                nick = knownNick;
            }
            else
            {
                var r = await client.ValidateAsync();
                valid = r.Item1;
                nick = r.Item2;
            }
            if (!valid) return (false, null, null);

            // 启动自动登录时，「同一个账号 + 上次已拿到真名/头像」直接吃缓存，
            // 不再启动 OpenSSL 桥（那是打开软件 5~6 秒的主要来源：进程启动 + TLS 握手）。
            // 手动刷新（forceRefresh=true）必须真去拿，否则用户改了昵称/头像看不到变化。
            //
            // ⚠️ 判据必须按**账号 uid** 比，不能按整串 Cookie：
            //    __puus 约 3 小时刷新一次，刷新后整串都变 → 缓存永远对不上 →
            //    每次切到夸克都要走一次 OpenSSL 桥（5~6 秒），就是「切夸克特别慢」。
            //    client.AccountSig 是夸克返回的稳定 uid，同一账号永远相同。
            string sig = client.AccountSig ?? "";
            bool sameAccount = !string.IsNullOrEmpty(sig)
                ? string.Equals(_settings.WhoAccountKey ?? "", sig, StringComparison.Ordinal)
                : (!string.IsNullOrEmpty(_settings.Cookie)
                   && string.Equals(_settings.Cookie, cookie, StringComparison.Ordinal));
            if (!forceRefresh
                && sameAccount
                && !string.IsNullOrEmpty(_settings.AvatarUrl)
                && !string.IsNullOrEmpty(_settings.Who)
                && _settings.Who != FallbackNick)
            {
                client.SetAvatarUrl(_settings.AvatarUrl);
                LogDetail(UiText.Get("String.Code.MainWindow.Misc.ba1e87067a"));
                return (true, _settings.Who, _settings.AvatarUrl);
            }

            // 昵称是兜底值、或还没有头像 → 借 OpenSSL 桥补真实信息
            // ⚠️ 只有夸克需要这条：account/info 挂在 pan.quark.cn 上，.NET 连不上
            // （WAF 按 TLS 指纹 RST）。UC 的 account/info 在 drive.uc.cn，.NET 直接可达，
            // ValidateAsync 已经拿到真名了 —— 再走 OpenSSL 桥只会白跑一次握手。
            if (client.Kind != PanKind.Uc
                && (nick == FallbackNick || string.IsNullOrEmpty(client.AvatarUrl)))
            {
                try
                {
                    var info = await Task.Run(() => PanAccountBridge.FetchAccountInfo(cookie));
                    if (info.HasValue && info.Value.Ok)
                    {
                        if (!string.IsNullOrEmpty(info.Value.Nickname))
                            nick = info.Value.Nickname;
                        if (!string.IsNullOrEmpty(info.Value.Avatar))
                            client.SetAvatarUrl(info.Value.Avatar);
                    }
                    else if (info.HasValue && !string.IsNullOrEmpty(info.Value.Error))
                    {
                        LogDetail(UiText.Get("String.Code.MainWindow.Misc.f9979b6e5b") + info.Value.Error);
                    }
                }
                catch (Exception ex)
                {
                    // 拿不到就用兜底值，绝不让它影响登录
                    LogDetail(UiText.Get("String.Code.MainWindow.Misc.5e9642a388") + ex.Message);
                }
            }
            // 记下"这份昵称/头像属于哪个账号"，供下次按 uid 命中缓存（见上面的判据）。
            // 只写内存即可：ApplyLoginAsync 紧接着会 SettingsStore.Save。
            if (!string.IsNullOrEmpty(sig))
                _settings.WhoAccountKey = sig;
            return (true, nick, client.AvatarUrl);
        }


        /// <summary>点账号卡直接去「登录」页 —— 侧栏底部那块地方小，放不了按钮。</summary>
        /// <summary>侧栏品牌区那个「?」按钮：打开「关于」窗口（软件介绍 + 赞赏码）。</summary>
        // ==================== 关于页（2026-11-02，右侧内容区） ====================
        // 用户要求：不弹新窗口，在右侧内容区显示，和设置/登录一致。
        // 旧的 AboutWindow 弹窗已废弃，但它里面的「赞赏码 / 检查更新 / 链接」功能必须保留。

        private const string AboutRepoUrl = "https://github.com/den13501/gezi-quark-downloader";
        private const string AboutUpstreamRepoUrl = "https://github.com/huaotem-bot/GeZi-downloader";
        private const string AboutBiliUrl = "https://b23.tv/gIoEfQM";

        /// <summary>把版本号填进关于页（页面加载时调用一次）。</summary>
        private void RefreshAboutPage()
        {
            try
            {
                var ver = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
                string v = ver == null ? "v?"
                    : ver.Revision > 0 ? "v" + ver.ToString(3) + "-zh-Hant." + ver.Revision
                    : "v" + ver.ToString(3);
                // 2026-11-02（第三次重做）：关于页现在有两个版本号显示位 ——
                // ① 品牌区的**徽章**（AboutVersionBadge，紧跟在「鸽子下载」右边）；
                // ② 数据条里的**版本格子**（AboutVersionText）。
                // 两处必须同时填，否则会有一处一直显示占位符 "v?"。
                if (AboutVersionText != null) AboutVersionText.Text = v;
                if (AboutVersionBadge != null) AboutVersionBadge.Text = v;
            }
            catch
            {
                // 版本号取自本程序集，取不到时两个文本控件保持 XAML 里的占位符，关于页其余内容照常显示。
            }
        }

        /// <summary>关于页「检查更新」：复用现有的更新服务。</summary>
        private void OnAboutCheckUpdate(object sender, RoutedEventArgs e)
        {
            // 🚨🚨 2026-11-02 修「检查更新点击后没有任何效果」：
            //   根因是**反馈只写进了日志区**，而日志区在「任务」页 ——
            //   用户站在「关于」页点按钮，屏幕上什么都不会变，看起来就是「没反应」。
            //   而且「已是最新版本」这种结果也只写日志，连切过去都看不到。
            //   ⇒ 必须在**关于页内**直接给出可见反馈：按钮变「检查中…」+ 下方状态文字。
            var btn = sender as Button;
            if (btn != null && !btn.IsEnabled)
                return;   // 防重复点击
            try
            {
                if (btn != null)
                {
                    btn.IsEnabled = false;
                    btn.Content = UiText.Get("String.Code.MainWindow.Misc.6b84dd7b41");
                }
                SetAboutUpdateStatus(UiText.Get("String.Code.MainWindow.Misc.c41f5cc780"), false);
                Log(UiText.Get("String.Code.MainWindow.Misc.c41f5cc780"));
                _ = CheckUpdateFromAboutAsync(btn);
            }
            catch (Exception ex)
            {
                if (btn != null) { btn.IsEnabled = true; btn.Content = UiText.Get("String.Code.MainWindow.Misc.69a389e735"); }
                SetAboutUpdateStatus(UiText.Get("String.Code.MainWindow.Misc.60562a2f24") + ex.Message, true);
                Log(UiText.Get("String.Code.MainWindow.Misc.60562a2f24") + ex.Message);
            }
        }


        /// <summary>把检查更新的结果写到关于页上的状态文字（用户能直接看到）。</summary>
        private void SetAboutUpdateStatus(string text, bool isError)
        {
            try
            {
                if (AboutUpdateStatusText == null)
                    return;
                AboutUpdateStatusText.Text = text ?? "";
                AboutUpdateStatusText.Visibility = string.IsNullOrEmpty(text)
                    ? Visibility.Collapsed : Visibility.Visible;
                AboutUpdateStatusText.SetResourceReference(
                    TextBlock.ForegroundProperty,
                    isError ? "DangerBrush" : "TextTertiaryBrush");
            }
            catch
            {
                // 状态文字只是可见反馈；检查更新的结果已经在调用点同时写进日志，这里失败不改变结论。
            }
        }

        /// <summary>关于页的检查更新（独立成方法，避免 async void 吞异常）。</summary>
        private async Task CheckUpdateFromAboutAsync(Button btn)
        {
            try
            {
                var m = await UpdateService.CheckNowAsync();
                if (m == null)
                {
                    SetAboutUpdateStatus(UiText.Get("String.Code.MainWindow.Misc.28722af4a2"), true);
                    Log(UiText.Get("String.Code.MainWindow.Misc.1372d32e07"));
                    return;
                }
                if (UpdateService.Settings != null)
                    UpdateService.Apply(UpdateService.Settings, m, null);

                // 🚨🚨 2026-11-15 修「点了检查更新不弹窗」（用户原话：「当有新版本的时候
                //   我点击检查更新会出现更新弹窗让我能够下载」）：
                //   原来这里只改了一行状态文字（还写着「已弹出更新提示」，其实什么都没弹），
                //   真正的更新窗口 UpdatePromptWindow 只在**已废弃的旧关于窗**里被调用过 ⇒
                //   用户永远看不到更新弹窗，也就没法下载新版本。
                //   ⇒ 现在真的把更新窗口弹出来。
                bool newer = m.Version != null && UpdateService.CurrentVersion != null
                             && m.Version.CompareTo(UpdateService.CurrentVersion) > 0;

                if (newer)
                {
                    // 🚨 2026-11-15：被忽略过的版本**照样弹窗** ——
                    //   用户既然主动点了「检查更新」，就是想看更新说明、想下载。
                    //   以前这里只写一行「你已忽略」，用户还是拿不到下载入口，等于死路。
                    ShowUpdatePrompt(m);

                    if (UpdateService.HasUpdate)
                        SetAboutUpdateStatus(UiText.Get("String.Code.MainWindow.Misc.e6477f66a9") + m.Version.ToDisplayString() + "。", false);
                    else
                        SetAboutUpdateStatus(UiText.Get("String.Code.MainWindow.Misc.8ed53811f6") + m.Version.ToDisplayString()
                            + UiText.Get("String.Code.MainWindow.Misc.e73cb2a6e1"), false);
                    return;
                }

                SetAboutUpdateStatus(UiText.Get("String.Code.MainWindow.Misc.1096a2b265"), false);
                Log(UiText.Get("String.Code.MainWindow.Misc.1096a2b265"));
            }
            catch (Exception ex)
            {
                SetAboutUpdateStatus(UiText.Get("String.Code.MainWindow.Misc.174603f832") + ex.Message, true);
                Log(UiText.Get("String.Code.MainWindow.Misc.174603f832") + ex.Message);
            }
            finally
            {
                // 无论成败都要恢复按钮，否则用户永远只能看到「检查中…」。
                try
                {
                    if (btn != null) { btn.IsEnabled = true; btn.Content = UiText.Get("String.Code.MainWindow.Misc.69a389e735"); }
                }
                catch
                {
                    // btn 是 XAML 里的常驻按钮，正常路径不会抛；真抛只可能是窗口已销毁，那时按钮状态已无意义。
                }
            }
        }

        /// <summary>
        /// 弹出「更新可用」窗口（版本对比 + 更新说明 + 直接下载 / 前往下载）。
        /// 用户在窗口里点了「忽略此版本」才落盘（其它地方不写）。
        /// </summary>
        private void ShowUpdatePrompt(GitHubRelease m)
        {
            if (m == null) return;
            try
            {
                var prompt = new UpdatePromptWindow(m)
                {
                    Owner = this,
                };
                prompt.ShowDialog();

                if (prompt.IgnoredByUser && UpdateService.Settings != null)
                {
                    UpdateService.IgnoreCurrent(UpdateService.Settings);
                    SettingsStore.Save(UpdateService.Settings);
                    SetAboutUpdateStatus(UiText.Get("String.Code.MainWindow.Misc.25b65e2bbd") + m.Version.ToDisplayString() + UiText.Get("String.Code.MainWindow.Misc.7cb7bb252a"), false);
                }
            }
            catch (Exception ex)
            {
                Log(UiText.Get("String.Code.MainWindow.Misc.83b0f9cc15") + ex.Message);
            }
        }


        /// <summary>关于页「赞赏支持」：**只弹赞赏码**，不打开整个关于窗口。</summary>
        private void OnAboutReward(object sender, RoutedEventArgs e)
        {
            // 🚨🚨 2026-11-03 修「点赞赏支持弹出了旧版关于界面」：
            //   原来这里写的是 `new AboutWindow().ShowDialog()` ——
            //   把整个关于窗口（品牌区 + 开源地址 + 8 个功能特性格子 + 赞赏码）都弹出来了。
            //   用户只是要点赞赏码，不该看到一整页软件介绍。
            //   ⇒ 改调 AboutWindow 里那个**静态的**只弹赞赏码的方法。
            try
            {
                AboutWindow.ShowReward(this);
            }
            catch (Exception ex)
            {
                Log(UiText.Get("String.Code.MainWindow.Misc.b0e9e98317") + ex.Message);
            }
        }

        /// <summary>关于页「繁中版仓库」（2026-11-03 按用户要求把「GitHub 开源地址」精简，2026-12-03 分流繁中版與上游原專案）。</summary>
        private void OnAboutGithub(object sender, RoutedEventArgs e)
        {
            if (!ShellLaunch.OpenUrl(AboutRepoUrl))
            {
                Log(UiText.Get("String.Code.MainWindow.Misc.07e2d77a75") + AboutRepoUrl);
                AppDialog.Show(this,
                    UiText.Get("String.Code.MainWindow.Misc.1ad104658a") + AboutRepoUrl,
                    UiText.Get("String.Code.MainWindow.Misc.7c81a46ea2"), MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        /// <summary>关于页「上游原项目」：开启原作者 Yi Yuan 的上游仓库。</summary>
        private void OnAboutUpstreamGithub(object sender, RoutedEventArgs e)
        {
            if (!ShellLaunch.OpenUrl(AboutUpstreamRepoUrl))
            {
                Log(UiText.Get("String.Code.MainWindow.Misc.07e2d77a75") + AboutUpstreamRepoUrl);
                AppDialog.Show(this,
                    UiText.Get("String.Code.MainWindow.Misc.1ad104658a") + AboutUpstreamRepoUrl,
                    UiText.Get("String.Code.MainWindow.Misc.7c81a46ea2"), MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        /// <summary>关于页「作者 B 站」。</summary>
        private void OnAboutBilibili(object sender, RoutedEventArgs e)
        {
            if (!ShellLaunch.OpenUrl(AboutBiliUrl))
            {
                Log(UiText.Get("String.Code.MainWindow.Misc.07e2d77a75") + AboutBiliUrl);
                AppDialog.Show(this,
                    UiText.Get("String.Code.MainWindow.Misc.1ad104658a") + AboutBiliUrl,
                    UiText.Get("String.Code.MainWindow.Misc.7c81a46ea2"), MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }


        private void OnAboutClick(object sender, RoutedEventArgs e)
        {
            try
            {
                var w = new AboutWindow { Owner = this };
                w.ShowDialog();
            }
            catch (Exception ex)
            {
                LogDetail(UiText.Get("String.Code.MainWindow.Misc.3d04e0b9ef") + ex.Message);
            }
        }
    }
}
