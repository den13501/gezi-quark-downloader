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
using System.Collections.Generic;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using GeZi.Core.Support;
using GeZi.Providers;
using GeZi.Providers.Quark;
using GeZi.Providers.Uc;
using GeZi.Providers.Aliyun;
using GeZi.Providers.Xunlei;
using GeZi.Providers.Shared;
using GeZi.Providers.Qr;
using GeZi.Services;
using WpfImage = System.Windows.Controls.Image;   // 避免与 System.Drawing.Image 撞名

namespace GeZi
{
    /// <summary>
    /// 「识别二维码」对话框（2026-10-04 新增）。
    /// 夸克分享有时只给一张二维码图片、不给文本链接（用户原话：
    /// 「有些时候夸克的分享链接不是一点点形式而是二维码」）。原来只能手动
    /// 把图存下来、再找第三方工具扫，很断。这里做进软件里。
    /// 按"顺手程度"排：
    ///   1. Ctrl+V 直接粘贴剪贴板里的截图 ← 默认，最快（截图后不用存盘）
    ///   2. 「选择图片…」从磁盘挑
    ///   3. 直接把图片文件拖到窗口上
    /// 三条路统一走 <see cref="QrDecoder"/> 解码，成功后把文本回传给主窗。
    /// </summary>
    internal sealed class ScanQrWindow : Window
    {
        private readonly Action<string> _onDecoded;   // 解出的文本（保证非空）
        private readonly Action<string> _log;

        private byte[] _pendingBytes;                  // 待解码的原始字节
        private string _pendingPath;                   // 或文件路径

        // ⚠️ 这里的 Image 是 WPF 的 System.Windows.Controls.Image（下方 using 了别名 WpfImage），
        //    不能直接写 Image —— 会跟 System.Drawing.Image 撞名（CS0104）。
        private WpfImage _imgPreviewBox;
        private StackPanel _emptyPanel;   // 空态（图标+提示），出图后隐藏
        private Grid _emptyFrame;         // 空态那圈虚线投放区（出图后隐藏）
        private System.Windows.Shapes.Rectangle _dashed;   // 虚线框本身（拖拽经过时高亮成主色）
        private TextBlock _statusText;
        private Button _decodeBtn;

        /// <summary>
        /// 打开扫码窗口。<paramref name="onDecoded"/> 在解码成功后被调用（文本非空）。
        /// </summary>
        public ScanQrWindow(Action<string> onDecoded, Action<string> log)
        {
            _onDecoded = onDecoded;
            _log = log;

            Title = UiText.Get("String.Code.ScanQrWindow.7931357c9d");
            ResizeMode = ResizeMode.NoResize;
            // 520×560 → 440×440：
            //   原来预览卡是 Star 行拉伸占满整个窗口（白框巨大），
            //   现在预览卡固定 220 高、居中，窗口跟着收小。
            // 🚨 2026-11-08（用户：「扫描二维码界面长方形应该正方形」）：
            //   460×620 是竖长方形，预览卡 300×300 正方形浮在中间，上下留了 200px 死白，
            //   视觉重心（二维码）被冲淡。改成 460×470 近正方形：
            //   内容 = 上边距 20 + 预览 300 + 按钮区约 48 + 下边距 18 ≈ 386，470 留够状态行展开。
            // 2026-12-06（用户：「这个窗口太大了」）：520×520 → **420×470**。
            // 这是一个只做一件事的小弹窗：宽度够放一张预览图，高度够放虚线投放区 + 两个按钮，
            // 不需要方形大窗。
            DialogChrome.StyleWindow(this, 420, 440);
            // 圆角与标题栏深浅在 OnSourceInitialized 里设 —— 构造函数里窗口句柄还是
            // IntPtr.Zero，那里调是静默无效的（曾经因为这一行以为"圆角已经加过了"）。
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            DialogChrome.ApplyRoundedCorners(this);
        }

        protected override void OnContentRendered(EventArgs e)
        {
            base.OnContentRendered(e);
            // 开窗即尝试读取剪贴板：绝大多数场景就是"刚截完图过来"，直接命中
            TryPasteFromClipboard(silentIfEmpty: true);
        }

        // ---------------- 界面 ----------------

        protected override void OnInitialized(EventArgs e)
        {
            base.OnInitialized(e);
            BuildUi();
        }

        private void BuildUi()
        {
            // 2026-12-06（用户：「还是太丑了」「窗口太大了」「我要的是重构」）：
            //   上一版只是把卡片去掉了，骨架还是「一个巨大的空框 + 满屏留白」——
            //   大厂做这种"导入一张图"的弹窗时，尺寸和层级是这样的：
            //   · 窗口窄小（一次只做一件事），400~440 宽足够；
            //   · 空态是一个**虚线投放区**（而不是 1px 实线大框），里面只有图标 + 两行字；
            //   · 有图时图片直接占满预览高度，下面一行小字写"尺寸 · 来源"；
            //   · 说明只出现**一次**（上一版顶部说明和框内文案重复了）；
            //   · 底部只留「选择图片…」和主按钮「识别」，取消交给标题栏的 ✕。
            var root = new Grid { Margin = new Thickness(20, 14, 20, 16) };
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // 预览 / 投放区
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // 尺寸/状态
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // 按钮

            // ---- 空态：虚线投放区 ----
            var qrIcon = new System.Windows.Shapes.Path
            {
                Data = TryFindResource("IconQr") as System.Windows.Media.Geometry,
                Stretch = System.Windows.Media.Stretch.Uniform,
                Width = 38,
                Height = 38,
                StrokeThickness = 1.4,
                StrokeStartLineCap = System.Windows.Media.PenLineCap.Round,
                StrokeEndLineCap = System.Windows.Media.PenLineCap.Round,
                HorizontalAlignment = HorizontalAlignment.Center,
                Stroke = (TryFindResource("TextTertiaryBrush") as System.Windows.Media.Brush)
                         ?? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x99, 0x99, 0x99)),
            };

            var emptyTitle = new TextBlock
            {
                Text = UiText.Get("String.Code.ScanQrWindow.c2eb0bd965"),
                FontSize = 13,
                Margin = new Thickness(0, 14, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                Foreground = (TryFindResource("TextSecondaryBrush") as System.Windows.Media.Brush)
                             ?? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x55, 0x55, 0x55)),
            };
            var emptySub = new TextBlock
            {
                Text = UiText.Get("String.Code.ScanQrWindow.9a95e87356"),
                FontSize = 11,
                Margin = new Thickness(0, 6, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                Foreground = (TryFindResource("TextTertiaryBrush") as System.Windows.Media.Brush)
                             ?? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x99, 0x99, 0x99)),
            };

            _emptyPanel = new StackPanel
            {
                Orientation = Orientation.Vertical,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            _emptyPanel.Children.Add(qrIcon);
            _emptyPanel.Children.Add(emptyTitle);
            _emptyPanel.Children.Add(emptySub);

            // 虚线投放区：WPF 的 Border 画不了虚线，用 Rectangle + StrokeDashArray。
            // 只做描边、不铺底色 —— 上一版那个巨大实线空框正是"丑"的来源。
            var dashed = new System.Windows.Shapes.Rectangle
            {
                RadiusX = 12,
                RadiusY = 12,
                StrokeThickness = 1.4,
                StrokeDashArray = new System.Windows.Media.DoubleCollection { 4, 3 },
                Stroke = (TryFindResource("BorderBrushStrong") as System.Windows.Media.Brush)
                         ?? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xDD, 0xDD, 0xE0)),
                Fill = System.Windows.Media.Brushes.Transparent,
            };

            _dashed = dashed;
            _emptyFrame = new Grid();
            _emptyFrame.Children.Add(dashed);
            _emptyFrame.Children.Add(_emptyPanel);

            // ---- 有图：图片直接浮在底色上，不要卡片 ----
            var preview = new WpfImage
            {
                Stretch = System.Windows.Media.Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                MaxHeight = 300,
            };
            System.Windows.Media.RenderOptions.SetBitmapScalingMode(
                preview, System.Windows.Media.BitmapScalingMode.HighQuality);
            _imgPreviewBox = preview;

            var previewArea = new Grid();
            previewArea.Children.Add(_emptyFrame);
            previewArea.Children.Add(preview);
            Grid.SetRow(previewArea, 0);
            root.Children.Add(previewArea);

            // ---- 状态行：尺寸 / 来源 / 错误，一行小字 ----
            _statusText = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                FontSize = 11.5,
                Margin = new Thickness(2, 12, 2, 0),
                Visibility = Visibility.Collapsed,
                Foreground = (TryFindResource("TextTertiaryBrush") as System.Windows.Media.Brush)
                             ?? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x88, 0x88, 0x88)),
            };
            Grid.SetRow(_statusText, 1);
            root.Children.Add(_statusText);

            // ---- 底部：选择图片（文字）+ 识别（主按钮）----
            var pickBtn = DialogChrome.SecondaryButton(UiText.Get("String.Code.ScanQrWindow.09122219e2"), (s, a) => PickFile());
            _decodeBtn = DialogChrome.PrimaryButton(UiText.Get("String.Code.ScanQrWindow.0b9c28d13d"), (s, a) => DecodeNow());
            _decodeBtn.IsEnabled = false;
            _decodeBtn.MinWidth = 88;
            _decodeBtn.FontWeight = FontWeights.SemiBold;

            var btns = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 16, 0, 0),
            };
            pickBtn.Margin = new Thickness(0, 0, 8, 0);
            btns.Children.Add(pickBtn);
            btns.Children.Add(_decodeBtn);
            Grid.SetRow(btns, 2);
            root.Children.Add(btns);

            Content = root;

            // ---- 交互：Ctrl+V 粘贴、拖放、回车识别、Esc 关闭 ----
            AllowDrop = true;
            PreviewKeyDown += (s, a) =>
            {
                if (a.Key == Key.V && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
                {
                    TryPasteFromClipboard(silentIfEmpty: false);
                    a.Handled = true;
                }
                else if (a.Key == Key.Escape)
                {
                    Close();
                }
                else if (a.Key == Key.Enter && _decodeBtn.IsEnabled)
                {
                    DecodeNow();
                    a.Handled = true;
                }
            };

            Drop += OnDrop;
            // 拖拽经过时把虚线框点亮成主色 —— 大厂的投放区都会"回应"鼠标，
            // 否则用户拖到窗口上方时完全不知道这里能不能放。
            DragOver += (s, a) =>
            {
                bool ok = a.Data.GetDataPresent(DataFormats.FileDrop);
                a.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
                if (_dashed != null)
                    _dashed.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty,
                        ok ? "PrimaryBrush" : "BorderBrushStrong");
                a.Handled = true;
            };
            DragLeave += (s, a) =>
            {
                if (_dashed != null)
                    _dashed.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "BorderBrushStrong");
            };
            Drop += (s, a) =>
            {
                if (_dashed != null)
                    _dashed.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "BorderBrushStrong");
            };
        }

        // ---------------- 取图 ----------------

        private void PickFile()
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = UiText.Get("String.Code.ScanQrWindow.53fb6745c6"),
                Filter = UiText.Get("String.Code.ScanQrWindow.c8c13ae866"),
                CheckFileExists = true,
            };
            if (dlg.ShowDialog(this) == true)
                LoadFromFile(dlg.FileName);
        }

        private void OnDrop(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files == null || files.Length == 0) return;

            // 只认第一张能读出来的图片（拖多张时按顺序试）
            foreach (var f in files)
            {
                if (LoadFromFile(f)) return;
            }
            SetStatus(UiText.Get("String.Code.ScanQrWindow.8a6e6b61e9"), error: true);
        }

        private void TryPasteFromClipboard(bool silentIfEmpty)
        {
            try
            {
                if (!Clipboard.ContainsImage())
                {
                    if (!silentIfEmpty) SetStatus(UiText.Get("String.Code.ScanQrWindow.8c100c3a8c"), error: true);
                    return;
                }

                var src = Clipboard.GetImage();
                if (src == null)
                {
                    if (!silentIfEmpty) SetStatus(UiText.Get("String.Code.ScanQrWindow.c547986a14"), error: true);
                    return;
                }

                // 转成 PNG 字节交给解码器（走 DecodeBytes 这条统一入口）
                byte[] png;
                using (var ms = new MemoryStream())
                {
                    var enc = new PngBitmapEncoder();
                    enc.Frames.Add(BitmapFrame.Create(src));
                    enc.Save(ms);
                    png = ms.ToArray();
                }

                SetPending(png, null);
                SetStatus(UiText.Get("String.Code.ScanQrWindow.a12b7acad0") + src.PixelWidth + "×" + src.PixelHeight + UiText.Get("String.Code.ScanQrWindow.6f1bbc38d0"), error: false);
            }
            catch (Exception ex)
            {
                if (!silentIfEmpty) SetStatus(UiText.Get("String.Code.ScanQrWindow.59270802c0") + ex.Message, error: true);
            }
        }

        private bool LoadFromFile(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
            try
            {
                byte[] bytes = File.ReadAllBytes(path);
                using (var ms = new MemoryStream(bytes))
                {
                    // ⚠️ 完整限定 System.Drawing.Bitmap：本文件已用别名绑走 WPF 的 Image，
                    //    不 using System.Drawing（否则 Image 又会撞名）。
                    var bmp = new System.Drawing.Bitmap(ms);   // 先探一下能不能解码
                    int w = bmp.Width, h = bmp.Height;
                    bmp.Dispose();
                    SetPending(bytes, path);
                    SetStatus(UiText.Get("String.Code.ScanQrWindow.9905a21d8b") + Path.GetFileName(path) + "（" + w + "×" + h + UiText.Get("String.Code.ScanQrWindow.6f1bbc38d0"), error: false);
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        private void SetPending(byte[] bytes, string path)
        {
            _pendingBytes = bytes;
            _pendingPath = path;
            _decodeBtn.IsEnabled = true;
            ShowPreview(bytes, path);
        }

        private void ShowPreview(byte[] bytes, string path)
        {
            try
            {
                BitmapImage bi;
                if (bytes != null)
                {
                    bi = new BitmapImage();
                    bi.BeginInit();
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.StreamSource = new MemoryStream(bytes);
                    bi.EndInit();
                    bi.Freeze();
                }
                else
                {
                    bi = new BitmapImage();
                    bi.BeginInit();
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.UriSource = new Uri(path);
                    bi.EndInit();
                    bi.Freeze();
                }
                _imgPreviewBox.Source = bi;
                // 图出来了 → 收起空态提示（图标+文字），只留图片
                if (_emptyPanel != null) _emptyPanel.Visibility = Visibility.Collapsed;
                if (_emptyFrame != null) _emptyFrame.Visibility = Visibility.Collapsed;
            }
            catch
            {
                // 预览失败不影响解码；图没出来 → 空态提示保持可见
                if (_emptyPanel != null) _emptyPanel.Visibility = Visibility.Visible;
                if (_emptyFrame != null) _emptyFrame.Visibility = Visibility.Visible;
            }
        }

        // ---------------- 解码 ----------------

        private void DecodeNow()
        {
            if (_pendingBytes == null)
            {
                SetStatus(UiText.Get("String.Code.ScanQrWindow.9b8a0f88c9"), error: true);
                return;
            }

            _decodeBtn.IsEnabled = false;
            SetStatus(UiText.Get("String.Code.ScanQrWindow.664b567189"), error: false);

            byte[] bytes = _pendingBytes;
            string path = _pendingPath;

            // 解码要跑多轮图像变换（可能上百毫秒），放到线程池，别卡住窗口
            Task.Run(() =>
            {
                QrDecoder.Result r = path != null
                    ? QrDecoder.DecodeFile(path)
                    : QrDecoder.DecodeBytes(bytes);
                return r;
            }).ContinueWith(t =>
            {
                if (t.IsFaulted)
                {
                    SetStatus(UiText.Get("String.Code.ScanQrWindow.141b77c4ee") + (t.Exception?.GetBaseException().Message ?? UiText.Get("String.Code.ScanQrWindow.4d32705c27")), error: true);
                    _decodeBtn.IsEnabled = true;
                    return;
                }

                var r = t.Result;
                if (r == null)
                {
                    SetStatus(UiText.Get("String.Code.ScanQrWindow.68336c053e"), error: true);
                    _decodeBtn.IsEnabled = true;
                    return;
                }

                if (!r.Ok)
                {
                    SetStatus(r.Error ?? UiText.Get("String.Code.ScanQrWindow.0ac14df705"), error: true);
                    _decodeBtn.IsEnabled = true;
                    return;
                }

                // 成功
                _log?.Invoke(UiText.Get("String.Code.ScanQrWindow.c67faa5ac7") + r.Format + "，" + r.Attempt + "）：" + r.Text);
                var cb = _onDecoded;
                Close();
                // 先关窗再回调，避免回调里弹的对话框被本窗口挡在后面
                cb?.Invoke(r.Text);
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        private void SetStatus(string text, bool error)
        {
            _statusText.Text = text;
            _statusText.Visibility = Visibility.Visible;
            // SetResourceReference：跟着主题走（深色下 DangerBrush 是亮红 #EF4444，
            // 硬编码 Firebrick 在深底上几乎看不见）。
            _statusText.SetResourceReference(
                System.Windows.Controls.TextBlock.ForegroundProperty,
                error ? "DangerBrush" : "TextSecondaryBrush");
        }
    }
}
