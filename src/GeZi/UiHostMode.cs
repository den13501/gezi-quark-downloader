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
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace GeZi
{
    /// <summary>
    /// 隐藏的 UI 宿主：给「不靠人双击」的界面冒烟用。
    ///
    /// <para>
    /// 动机：这个程序的行为几乎全在 <see cref="MainWindow"/> 里，而 MainWindow 的
    /// 启动路径（构造 → Loaded → 各面板重建 → 异步初始化）**只有真的跑一次才知道有没有炸**。
    /// 之前所有验证都靠人双击，改完界面代码等于没验证。
    /// </para>
    ///
    /// <para>
    /// 用法：<c>GeZi-download.exe --uihost</c> —— 建一个 MainWindow 但**永不 Show()**，
    /// 用 <see cref="Dispatcher.PushFrame"/> 手动泵几轮消息（启动期的 async 初始化都在这里跑），
    /// 然后 Close + 按结果退出：0 = 窗口构造成功且 Content 非空；1 = 泵消息时抛异常；2 = 构造失败。
    /// </para>
    ///
    /// <para>
    /// 🚨 2026-12-05：第一次跑这个宿主就暴露了两件事：
    /// ① 宿主自身把 <c>BeginInvoke(delegate, priority)</c> 的重载写反了（优先级被当成委托参数，
    /// 执行时 <c>TargetParameterCountException</c>，宿主永远超时）；
    /// ② 用 <c>DispatcherPriority.Background</c> 的回调去结束 <see cref="DispatcherFrame"/> 会被
    /// 更高优先级的渲染/输入任务饿死，帧永不退出 —— 现在改成 <see cref="DispatcherTimer"/> 定时结束。
    /// </para>
    /// </summary>
    internal static class UiHostMode
    {
        private const string Switch = "--uihost";

        /// <summary>阶段日志：宿主卡住时靠它定位（默认写 %TEMP%\gezi-uihost.log）。</summary>
        private static readonly string LogPath =
            Path.Combine(Path.GetTempPath(), "gezi-uihost.log");

        private static void Stage(string msg)
        {
            try
            {
                File.AppendAllText(LogPath,
                    DateTime.Now.ToString("HH:mm:ss.fff") + "  " + msg + Environment.NewLine,
                    Encoding.UTF8);
            }
            catch
            {
                // 阶段日志写不进就放弃：它只用于排查宿主自己（写到 %TEMP%，正常不会失败）。
            }
            Console.Error.WriteLine("uihost: " + msg);
            Console.Error.Flush();
        }

        private static bool Requested(string[] args)
        {
            if (args == null) return false;
            foreach (string a in args)
                if (string.Equals(a, Switch, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        /// <summary>
        /// 跑冒烟场景。返回 false = 调用方应继续正常启动（本方法已处理完）。
        /// </summary>
        public static bool TryRun(Application app, string[] args)
        {
            if (!Requested(args)) return false;

            // 没有窗口时默认 ShutdownMode 会让进程立刻退出，必须显式控制。
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            // ⚠️ App.xaml **故意没有 StartupUri**（单实例判重要在 OnStartup 里做），
            //    所以这里不需要、也不能去清它（赋 null 会抛 ArgumentNullException）。

            // ⚠️ 重载顺序：BeginInvoke(priority, delegate)。写成 BeginInvoke(delegate, priority)
            //    会命中 BeginInvoke(delegate, params object[])，把优先级当成**委托参数**传进去，
            //    执行时抛 TargetParameterCountException —— 本方法自身踩过这个坑（第一次跑 --uihost
            //    就是这个异常，宿主一直超时）。
            Stage("已请求，排队到 ApplicationIdle");
            app.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                int code = 1;
                MainWindow win = null;
                Stage("回调开始");
                try
                {
                    win = new MainWindow();
                    Stage("MainWindow 构造完成");
                }
                catch (Exception ex)
                {
                    Stage("构造 MainWindow 失败: " + ex);
                    code = 2;
                }

                if (win != null)
                {
                    if (win.Content != null) code = 0;
                    Stage("Content=" + (win.Content != null ? "ok" : "null"));

                    // 2026-12-06：播放器卡的机械盘遮罩是纯显示层判断，
                    // 真机上很难反复把下载目录换来换去去验证；
                    // 这里把它的实际状态打出来，配合 --force-hdd 就能确认遮罩真的生效。
                    try
                    {
                        string veil = win.PlayerHddVeil == null
                            ? "missing"
                            : (win.PlayerHddVeil.Visibility == Visibility.Visible ? "visible" : "hidden");
                        string blur = win.PlayerCardContent != null && win.PlayerCardContent.Effect != null
                            ? "on" : "off";
                        string text = win.PlayerHddHint == null
                            ? "missing"
                            : (win.PlayerHddHint.Visibility == Visibility.Visible ? "visible" : "hidden");
                        Stage("PlayerHddMask=" + veil + " hint=" + text + " blur=" + blur);

                        // 速度档位滑块的底色：2026-12-06 起它绑的是主题资源
                        // SpeedStandardThumbBrush，不再是代码里写死的白。
                        // 打出实际颜色就能确认链路没断（none = 绑定失败）。
                        var thumbBrush = win.SpeedThumb != null ? win.SpeedThumb.Background as SolidColorBrush : null;
                        Stage("SpeedThumb=" + (thumbBrush != null ? thumbBrush.Color.ToString() : "none"));
                    }
                    catch (Exception ex)
                    {
                        Stage("PlayerHddMask 检查失败: " + ex.GetType().Name);
                    }

                    try
                    {
                        // 泵几轮：启动期那些 async 初始化（策略快照、面板重建、日志定时器）都在这跑。
                        for (int i = 0; i < 3; i++)
                        {
                            PumpFor(400);
                            Stage("泵第 " + (i + 1) + " 轮完成");
                        }
                    }
                    catch (Exception ex)
                    {
                        Stage("泵消息循环失败: " + ex);
                        if (code == 0) code = 1;
                    }

                    // 2026-12-06：横向滚轮选择器是弹窗里动态创建的，不在主窗口树里。
                    // 这里单独建一个并 SetItems，确认构造 / 布局 / 定位不会抛异常。
                    try
                    {
                        var wp = new GeZi.Controls.HorizontalWheelPicker();
                        wp.SetItems(new[] { "16", "32", "64", "128", "256", "512", "1024", "2048", "3000", "4096" }, 5);
                        wp.Measure(new Size(380, 56));
                        wp.Arrange(new Rect(0, 0, 380, 56));
                        wp.UpdateLayout();
                        Stage("WheelPicker=建好 selected=" + wp.SelectedIndex);

                        // 选择音效是合成的 WAV：确认 RIFF/WAVE 头正确、
                        // 并且 SoundPlayer 能真正 Load 它（Load 失败就意味着没声音）。
                        try
                        {
                            var mi = typeof(GeZi.Controls.HorizontalWheelPicker).GetMethod(
                                "BuildTickWav",
                                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
                            var wav = mi != null ? mi.Invoke(null, null) as Stream : null;
                            if (wav == null)
                            {
                                Stage("TickWav=生成失败");
                            }
                            else
                            {
                                var hdr = new byte[12];
                                wav.Read(hdr, 0, 12);
                                string tag = System.Text.Encoding.ASCII.GetString(hdr, 0, 4)
                                    + "/" + System.Text.Encoding.ASCII.GetString(hdr, 8, 4);
                                bool loadOk = true;
                                try { using (var sp = new System.Media.SoundPlayer(wav)) { sp.Load(); } }
                                catch { loadOk = false; }
                                Stage("TickWav=" + tag + " bytes=" + wav.Length + " load=" + (loadOk ? "ok" : "fail"));
                            }
                        }
                        catch (Exception ex)
                        {
                            Stage("TickWav=检查失败 " + ex.GetType().Name);
                        }
                    }
                    catch (Exception ex)
                    {
                        Stage("WheelPicker=失败 " + ex.GetType().Name + " " + ex.Message);
                    }

                    // ⚠️ 这里**不调 win.Close()**：实测在「从未 Show 过」的窗口上 Close() 会卡死
                    //    （宿主进程带着 159MB 常驻、日志停在「泵第 3 轮完成」之后），
                    //    大概率是托盘/WebView2 之类的销毁等待在没人 Show 的窗口上没有完成条件。
                    //    冒烟的目的是「构造 + 启动期初始化能不能跑通」，不是验证关闭路径
                    //    （关闭路径有真机双击覆盖），所以直接交给 Application.Shutdown 收尾。
                    Stage("跳过 Close（未 Show 过的窗口上会卡死）");
                }

                Stage(code == 0 ? "UIHOST_OK" : "UIHOST_FAILED exit=" + code);
                Console.WriteLine(code == 0 ? "UIHOST_OK" : "UIHOST_FAILED exit=" + code);
                Console.Out.Flush();
                app.Shutdown(code);
            }));

            return true;
        }

        /// <summary>
        /// 泵 <paramref name="ms"/> 毫秒的消息。
        /// 🚨 不能用「Background 优先级的 BeginInvoke 去结束帧」：界面在启动期持续产生
        /// Render/Input/Loaded 优先级更高的任务，Background 回调会被一直往后排，帧永不退出
        /// （第一次实现的宿主就是这么挂死的）。DispatcherTimer 走 Send 优先级，必定能结束帧。
        /// </summary>
        private static void PumpFor(int ms)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(DispatcherPriority.Send)
            {
                Interval = TimeSpan.FromMilliseconds(ms),
            };
            timer.Tick += (s, e) =>
            {
                try { timer.Stop(); } catch { /* 计时器已停，停不掉不影响结束帧 */ }
                frame.Continue = false;
            };
            timer.Start();
            Dispatcher.PushFrame(frame);
        }
    }
}
