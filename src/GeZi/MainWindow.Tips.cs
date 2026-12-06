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
    /// 低频（45 秒）、一行、可关闭并记住、hover 时暂停轮换、不用弹窗不抢焦点。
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
            "按住 Shift 可多选文件",
            "文件上点右键可免转存下载（夸克 / UC）",
            "「获取直链」可导出 aria2c / curl 命令，交给别的下载器",
            "设置页「播放器」检测到 VLC 后，就能边下边看",
            "机械盘上下载时，并发会自动降到推荐值",
            "开启「链接池」可对大文件预取多条直链、分摊连接",
            "收藏的链接下次点一下就能重新解析",
            "下载历史里右键可删除任务，并顺手清理云盘转存副本",
            "「最小化到托盘」后下载不会中断",
            "四家网盘的并发数可以分别设置",
            "开启严格校验后，下载完成会做全量哈希比对",
            "直链失效时会自动换链，不用手动重试",
        };

        private DispatcherTimer _tipTimer;
        private int _tipIndex = -1;

        /// <summary>初始化左下角小贴士（在窗口构造、配置加载之后调用）。</summary>
        private void InitTips()
        {
            if (TipHost == null || TipText == null) return;

            if (_settings != null && _settings.TipsHidden)
            {
                TipHost.Visibility = Visibility.Collapsed;
                return;
            }

            if (TipDots != null)
            {
                // 进度点：12 条提示在轮换，当前那条用主色，其余淡下去。
                // 没有它的话，人只看到一句话就关掉了，永远不知道后面还有内容。
                TipDots.Children.Clear();
                for (int i = 0; i < Tips.Length; i++)
                {
                    TipDots.Children.Add(new System.Windows.Shapes.Ellipse
                    {
                        Width = 4,
                        Height = 4,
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

            if (TipCloseBtn != null)
            {
                TipCloseBtn.Click += (s, e) =>
                {
                    try
                    {
                        if (_settings != null)
                        {
                            _settings.TipsHidden = true;
                            SettingsStore.Save(_settings);
                        }
                    }
                    catch
                    {
                        // 存不进配置就只是下次启动又出现一次，不影响本次关闭。
                    }
                    TipHost.Visibility = Visibility.Collapsed;
                };
            }

            // 用户正在读的时候不要换走：鼠标在上面就暂停轮换。
            TipHost.MouseEnter += (s, e) => { if (_tipTimer != null) _tipTimer.Stop(); };
            TipHost.MouseLeave += (s, e) => { if (_tipTimer != null) _tipTimer.Start(); };

            _tipTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(45) };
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

        /// <summary>刷新进度点：当前条用主色实心，其余三级色半透明。</summary>
        private void UpdateTipDots()
        {
            if (TipDots == null) return;

            for (int i = 0; i < TipDots.Children.Count; i++)
            {
                if (!(TipDots.Children[i] is System.Windows.Shapes.Ellipse dot)) continue;

                dot.Opacity = 1.0;
                if (i == _tipIndex)
                {
                    dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "PrimaryBrush");
                }
                else
                {
                    dot.Opacity = 0.45;
                    dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "TextTertiaryBrush");
                }
            }
        }
    }
}
