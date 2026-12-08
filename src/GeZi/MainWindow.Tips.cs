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
using System.Windows.Controls;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace GeZi
{
    /// <summary>
    /// 左下角「小贴士」：一行短提示，定时轮换，可一次性关闭。
    /// <para>
    /// 2026-12-06（用户要求）：原来那里固定两行「键帽 + 说明」（Shift 多选 / 右键免转存），
    /// 永远只讲这两件事。改成小贴士后每次换一条，能覆盖更多功能。
    /// </para>
    /// <para>
    /// 做法参照各家成熟产品的「Did you know / Tip」模式：
    /// 低频（12 秒）、一行、可关闭并记住、hover 时暂停轮换、不用弹窗不抢焦点。
    /// 关掉之后写进配置，重启也不再出现 —— 提示只应帮到人，不该成为噪音。
    /// </para>
    /// </summary>
    public partial class MainWindow
    {
        /// <summary>
        /// 提示内容。每条都必须是**本软件真实支持**的操作，不能写没有的功能。
        /// 新增时保持「一句话、能直接照着做」。
        /// </summary>
        private static readonly string[] Tips =
        {
            UiText.Get("String.Code.MainWindow.Tips.4a9accc1d7"),
            UiText.Get("String.Code.MainWindow.Tips.854a554e25"),
            UiText.Get("String.Code.MainWindow.Tips.a1a98f4b19"),
            UiText.Get("String.Code.MainWindow.Tips.80b9cad758"),
            UiText.Get("String.Code.MainWindow.Tips.cd1db2979f"),
            UiText.Get("String.Code.MainWindow.Tips.366d43add7"),
            UiText.Get("String.Code.MainWindow.Tips.3fe7eec7b5"),
            UiText.Get("String.Code.MainWindow.Tips.10db8577a9"),
            UiText.Get("String.Code.MainWindow.Tips.5cf129394b"),
            UiText.Get("String.Code.MainWindow.Tips.d6eb5ab257"),
            UiText.Get("String.Code.MainWindow.Tips.b3724dfa27"),
            UiText.Get("String.Code.MainWindow.Tips.bbfc6f4287"),
            UiText.Get("String.Code.MainWindow.Tips.841a4c6add"),
        };

        private DispatcherTimer _tipTimer;
        private int _tipIndex = -1;

        /// <summary>初始化左下角小贴士（在窗口构造、配置加载之后调用）。</summary>
        private void InitTips()
        {
            if (TipHost == null || TipText == null) return;

            if (TipDots != null)
            {
                // 进度点：12 条提示在轮换，当前那条用主色，其余淡下去。
                // 没有它的话，人只看到一句话就关掉了，永远不知道后面还有内容。
                TipDots.Children.Clear();
                for (int i = 0; i < Tips.Length; i++)
                {
                    TipDots.Children.Add(new Border
                    {
                        Width = 4,
                        Height = 4,
                        CornerRadius = new CornerRadius(2),
                        Margin = new Thickness(0, 0, 4, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                    });
                }
            }

            if (Tips.Length > 0)
            {
                _tipIndex = new Random().Next(Tips.Length);
                TipText.Text = Tips[_tipIndex];
                UpdateTipDots();
            }

            // 右下角箭头：立刻换下一条，并把 45 秒的自动轮换重新起算
            // （否则刚点完就又被定时器抢着换一次）。
            if (TipNextBtn != null)
            {
                TipNextBtn.Click += (s, e) =>
                {
                    ShowNextTip();
                    if (_tipTimer != null)
                    {
                        _tipTimer.Stop();
                        _tipTimer.Start();
                    }
                };
            }

            // 用户正在读的时候不要换走：鼠标在上面就暂停轮换。
            TipHost.MouseEnter += (s, e) => { if (_tipTimer != null) _tipTimer.Stop(); };
            TipHost.MouseLeave += (s, e) => { if (_tipTimer != null) _tipTimer.Start(); };

            // 2026-12-06（用户要求）：轮换间隔 45 秒 → 12 秒。
            // 12 条内容 × 12 秒 = 两分半走完一轮，既能读到，也不至于等太久。
            _tipTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(12) };
            _tipTimer.Tick += (s, e) => ShowNextTip();
            _tipTimer.Start();
        }

        /// <summary>换下一条，带 220ms 淡入（避免文字硬切造成的跳动感）。</summary>
        private void ShowNextTip()
        {
            if (TipText == null || Tips.Length == 0) return;

            _tipIndex = (_tipIndex + 1) % Tips.Length;
            TipText.Text = Tips[_tipIndex];
            TipText.BeginAnimation(OpacityProperty, null);
            TipText.BeginAnimation(OpacityProperty,
                new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
            UpdateTipDots();
        }

        /// <summary>刷新进度点：当前条拉成一段主色胶囊，其余是半透明小圆点。</summary>
        private void UpdateTipDots()
        {
            if (TipDots == null) return;

            for (int i = 0; i < TipDots.Children.Count; i++)
            {
                if (!(TipDots.Children[i] is Border dot)) continue;

                if (i == _tipIndex)
                {
                    // 一段 14×4 的胶囊，比「一串同样大小的圆点里有一个变蓝」克制得多，
                    // 也让人一眼看出进度在一格格走。
                    dot.Width = 14;
                    dot.Opacity = 1.0;
                    dot.SetResourceReference(Border.BackgroundProperty, "PrimaryBrush");
                }
                else
                {
                    dot.Width = 4;
                    dot.Opacity = 0.45;
                    dot.SetResourceReference(Border.BackgroundProperty, "TextTertiaryBrush");
                }
            }
        }
    }
}
