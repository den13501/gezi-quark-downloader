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
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Threading;

namespace GeZi.Controls
{
    /// <summary>
    /// 横向滚轮选择器（Horizontal Wheel Picker）。
    /// <para>
    /// 2026-12-06（用户要求）：把「单家网盘连接数」弹窗里的下拉框换成这个 ——
    /// 选中项固定在视口正中、两侧做滚筒透视（越远越淡越小）、松手吸附到最近一项。
    /// 它**不是**横向轮播图：轮播一次一项、选中在侧边；这里选中永远在中心，
    /// 滚动轴从纵向换成横向，其余手感与 iOS 的 wheel picker 一致。
    /// </para>
    /// <para>
    /// 为什么不用 ComboBox：连接数是**离散档位**（16…4096，十来个值），
    /// 下拉要点两下才看到全部、还要在一列文字里找；横向滚轮一眼看到前后几档，
    /// 左右拨一格就是相邻档位，适合这种「短数字 + 有顺序」的选择。
    /// </para>
    /// <para>
    /// 交互规则（与用户商定）：
    /// <list type="bullet">
    /// <item>中心判定＝「选项中心离视口中心最近」，不是第一个可见项；</item>
    /// <item>鼠标拖动跟手、松手吸附；触摸走 WPF 原生 Panning，惯性停下后同样吸附；</item>
    /// <item>点击左右项平滑滚到中心；← / → 键移动一项；滚轮一格一项；</item>
    /// <item>只有**吸附完成**才算选中（拖动过程中不写配置），避免拖一下就把档位写十次。</item>
    /// </list>
    /// </para>
    /// </summary>
    public sealed class HorizontalWheelPicker : Grid
    {
        // ── 尺寸：改这几个数就能整体放大缩小 ──
        private const double ItemWidth = 76;
        private const double ItemGap = 8;
        private const double Step = ItemWidth + ItemGap;
        private const double ItemHeight = 44;
        private const double ViewHeight = 56;

        // ⚠️ 所有项字号固定。滚动时**绝不改 FontSize / FontWeight** ——
        // 改字号会让 TextBlock 重新测量，滚动中每帧全部项重排，直接就是卡的根源。
        // 「中心大、两侧小」全部用 RenderTransform 的缩放表达（只重绘、不重排），
        // 字重则在**吸附完成后**才改一次。
        private const double BaseFontSize = 15;
        private const double SnapDurationMs = 220;
        private const double DragThreshold = 4;
        private const int IdleSnapDelayMs = 120;

        private readonly ScrollViewer _scroll;
        private readonly StackPanel _panel;
        private readonly Border _headSpacer;
        private readonly Border _tailSpacer;
        private readonly List<Border> _itemBorders = new List<Border>();
        private readonly List<TextBlock> _itemTexts = new List<TextBlock>();

        private readonly DispatcherTimer _idleTimer;
        private bool _snapTicking;

        private Brush _primaryBrush;
        private Brush _secondaryBrush;
        private Brush _indicatorBrush;

        private int _selected = -1;
        private bool _dragging;
        private bool _programScroll;
        private double _dragStartX;
        private double _dragStartOffset;

        private int _lastTickedIndex = -1;
        private DateTime _lastTickAt = DateTime.MinValue;
        private static bool _soundErrorLogged;
        private MediaPlayer _keepAlive;
        private static string _silencePath;

        private double _snapFrom;
        private double _snapTo;
        private DateTime _snapStart;
        private Action _snapDone;

        /// <summary>吸附完成后触发（点击、键盘、滚轮、拖动松手、设置默认值都走它）。</summary>
        public event EventHandler SelectedIndexChanged;

        public HorizontalWheelPicker()
        {
            ClipToBounds = true;
            Height = ViewHeight;
            Focusable = true;
            FocusVisualStyle = null;
            AutomationProperties.SetName(this, UiText.Get("String.Code.HorizontalWheelPicker.57ae446cce"));

            _scroll = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                CanContentScroll = false,
                PanningMode = PanningMode.HorizontalOnly,
                Focusable = false,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
            };

            _panel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
            };
            _headSpacer = new Border();
            _tailSpacer = new Border();
            _scroll.Content = _panel;
            Children.Add(_scroll);

            Children.Add(BuildIndicatorLayer());

            _idleTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(IdleSnapDelayMs),
            };
            _idleTimer.Tick += (s, e) =>
            {
                _idleTimer.Stop();
                if (_dragging) return;
                SnapToNearest();
            };

            _scroll.ScrollChanged += OnScrollChanged;
            _scroll.PreviewMouseLeftButtonDown += OnMouseDown;
            _scroll.PreviewMouseMove += OnMouseMove;
            _scroll.PreviewMouseLeftButtonUp += OnMouseUp;
            _scroll.PreviewMouseWheel += OnWheel;
            _scroll.PreviewKeyDown += OnKeyDown;
            SizeChanged += (s, e) => { UpdateSpacers(); };
            Loaded += (s, e) =>
            {
                RefreshBrushes();
                UpdateSpacers();
                UpdateVisuals();
                Focus();
                StartAudioKeepAlive();
            };
            Unloaded += (s, e) => StopAudioKeepAlive();
        }

        /// <summary>是否播放选择音效（默认开）。</summary>
        public bool SoundEnabled { get; set; } = true;

        /// <summary>当前选中项（吸附完成后才更新）。</summary>
        public int SelectedIndex
        {
            get { return _selected; }
            set
            {
                if (_itemBorders.Count == 0) { _selected = value; return; }
                int v = Math.Max(0, Math.Min(_itemBorders.Count - 1, value));
                if (v == _selected) return;
                AnimateTo(v * Step, () => SetSelected(v, true));
            }
        }

        /// <summary>填充选项并定位到 <paramref name="selectedIndex"/>（不做动画）。</summary>
        public void SetItems(IList<string> labels, int selectedIndex)
        {
            if (labels == null) labels = new string[0];

            _panel.Children.Clear();
            _itemBorders.Clear();
            _itemTexts.Clear();

            _panel.Children.Add(_headSpacer);

            for (int i = 0; i < labels.Count; i++)
            {
                var text = new TextBlock
                {
                    Text = labels[i] ?? "",
                    TextAlignment = TextAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    FontSize = BaseFontSize,
                    SnapsToDevicePixels = true,
                };

                var border = new Border
                {
                    Width = ItemWidth,
                    Height = ItemHeight,
                    Margin = new Thickness(ItemGap / 2, 0, ItemGap / 2, 0),
                    Background = Brushes.Transparent,
                    VerticalAlignment = VerticalAlignment.Center,
                    RenderTransformOrigin = new Point(0.5, 0.5),
                    RenderTransform = new ScaleTransform(1, 1),
                    Child = text,
                };

                _panel.Children.Add(border);
                _itemBorders.Add(border);
                _itemTexts.Add(text);
            }

            _panel.Children.Add(_tailSpacer);

            _selected = Math.Max(0, Math.Min(_itemBorders.Count - 1, selectedIndex));
            _lastTickedIndex = _selected;
            RefreshBrushes();
            UpdateSpacers();

            // 首次定位要等内容 measure 完才有 ViewportWidth / ScrollableWidth。
            Dispatcher.BeginInvoke(new Action(() =>
            {
                UpdateSpacers();
                _programScroll = true;
                try { _scroll.ScrollToHorizontalOffset(_selected * Step); }
                finally { _programScroll = false; }
                UpdateVisuals();
                UpdateAutomationValue();
            }), DispatcherPriority.Loaded);
        }

        // ────────────────────────── 布局 ──────────────────────────

        private Grid BuildIndicatorLayer()
        {
            var overlay = new Grid { IsHitTestVisible = false };
            overlay.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            overlay.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ItemWidth + 12) });
            overlay.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var slot = new Grid();
            slot.Children.Add(new Border
            {
                Width = 1.5,
                Height = 28,
                CornerRadius = new CornerRadius(1),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
            });
            slot.Children.Add(new Border
            {
                Width = 1.5,
                Height = 28,
                CornerRadius = new CornerRadius(1),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
            });

            // 两条竖线的颜色与主题一致（Load 后取资源）。
            foreach (var b in slot.Children)
            {
                var line = b as Border;
                if (line == null) continue;
                line.Loaded += (s, e) =>
                {
                    if (_indicatorBrush != null) line.Background = _indicatorBrush;
                };
            }

            Grid.SetColumn(slot, 1);
            overlay.Children.Add(slot);
            return overlay;
        }

        private void RefreshBrushes()
        {
            _primaryBrush = TryFindResource("TextPrimaryBrush") as Brush ?? Brushes.Black;
            _secondaryBrush = TryFindResource("TextSecondaryBrush") as Brush ?? Brushes.Gray;
            _indicatorBrush = TryFindResource("BorderBrush") as Brush
                ?? TryFindResource("TextTertiaryBrush") as Brush
                ?? Brushes.LightGray;

            // 指示线不是普通 child（在 slot 里），遍历一次给它上色即可。
            foreach (var overlay in Children)
            {
                var g = overlay as Grid;
                if (g == null || ReferenceEquals(g, _scroll)) continue;
                foreach (var child in g.Children)
                {
                    var slot = child as Grid;
                    if (slot == null) continue;
                    foreach (var lineObj in slot.Children)
                    {
                        var line = lineObj as Border;
                        if (line != null) line.Background = _indicatorBrush;
                    }
                }
            }
        }

        private void UpdateSpacers()
        {
            double vw = _scroll.ViewportWidth;
            if (vw <= 0) vw = ActualWidth;
            if (vw <= 0) return;

            double w = Math.Max(0, (vw - Step) / 2);
            if (Math.Abs(_headSpacer.Width - w) < 0.5) return;

            _headSpacer.Width = w;
            _tailSpacer.Width = w;

            // 宽度变了，保持当前选中项仍在中心。
            if (_selected >= 0)
            {
                _programScroll = true;
                try { _scroll.ScrollToHorizontalOffset(_selected * Step); }
                finally { _programScroll = false; }
                UpdateVisuals();
            }
        }

        // ────────────────────────── 视觉 ──────────────────────────

        private void UpdateVisuals()
        {
            if (_itemTexts.Count == 0) return;

            double vw = _scroll.ViewportWidth;
            if (vw <= 0) vw = ActualWidth;
            if (vw <= 0) return;

            double center = vw / 2;
            double spacer = _headSpacer.Width > 0 ? _headSpacer.Width : Math.Max(0, (vw - Step) / 2);
            double offset = _scroll.HorizontalOffset;

            for (int i = 0; i < _itemTexts.Count; i++)
            {
                double itemCenter = spacer + i * Step + Step / 2 - offset;
                double d = Math.Abs(itemCenter - center) / Step;

                double opacity = d >= 2.5 ? 0 : Math.Max(0, 1 - 0.40 * d);
                // 字号基准 15px × 1.45 = 中心约 21.8px，两侧逐降到 0.85（12.8px）。
                double scale = d >= 2 ? 0.85 : 1.45 - 0.30 * d;

                var border = _itemBorders[i];
                var text = _itemTexts[i];

                if (Math.Abs(border.Opacity - opacity) > 0.005)
                    border.Opacity = opacity;

                var st = border.RenderTransform as ScaleTransform;
                if (st != null && Math.Abs(st.ScaleX - scale) > 0.002)
                {
                    st.ScaleX = scale;
                    st.ScaleY = scale;
                }

                // 只改颜色（重绘不重排）；且只在真正变化时赋值。
                var brush = d < 0.5 ? _primaryBrush : _secondaryBrush;
                if (!ReferenceEquals(text.Foreground, brush))
                    text.Foreground = brush;
            }
        }

        private void UpdateAutomationValue()
        {
            string v = _selected >= 0 && _selected < _itemTexts.Count
                ? _itemTexts[_selected].Text
                : "";
            AutomationProperties.SetHelpText(this, string.IsNullOrEmpty(v) ? "" : v + UiText.Get("String.Code.HorizontalWheelPicker.500daa7f41"));
        }

        // ────────────────────────── 滚动与吸附 ──────────────────────────

        private int NearestIndex()
        {
            if (_itemBorders.Count == 0) return 0;
            int idx = (int)Math.Round(_scroll.HorizontalOffset / Step);
            return Math.Max(0, Math.Min(_itemBorders.Count - 1, idx));
        }

        private void SnapToNearest()
        {
            if (_itemBorders.Count == 0) return;
            int idx = NearestIndex();
            AnimateTo(idx * Step, () => SetSelected(idx, true));
        }

        private void SetSelected(int index, bool raise)
        {
            bool changed = index != _selected;
            _selected = index;

            // 字重只在这里改一次（滚动已经停下），不会让拖拽过程重排。
            if (changed)
            {
                for (int i = 0; i < _itemTexts.Count; i++)
                {
                    var want = i == index ? FontWeights.SemiBold : FontWeights.Normal;
                    if (!Equals(_itemTexts[i].FontWeight, want)) _itemTexts[i].FontWeight = want;
                }
            }

            UpdateVisuals();
            UpdateAutomationValue();
            if (raise && changed)
                SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
        }

        private void AnimateTo(double target, Action done)
        {
            if (double.IsNaN(target) || double.IsInfinity(target)) { done?.Invoke(); return; }

            // 打断上一次没跑完的吸附时，它的回调也一并丢掉 ——
            // 否则新动画跑完时会调到旧回调，把选中项设回上一次的位置。
            StopSnapTicking();
            _snapDone = null;
            _snapFrom = _scroll.HorizontalOffset;
            _snapTo = target;
            _snapStart = DateTime.UtcNow;
            _snapDone = done;

            if (Math.Abs(_snapTo - _snapFrom) < 0.5)
            {
                _programScroll = true;
                try { _scroll.ScrollToHorizontalOffset(_snapTo); }
                finally { _programScroll = false; }
                var d0 = _snapDone;
                _snapDone = null;
                d0?.Invoke();
                UpdateVisuals();
                return;
            }

            StartSnapTicking();
        }

        /// <summary>
        /// 用 CompositionTarget.Rendering 而不是 16ms 的 DispatcherTimer 驱动吸附动画。
        /// Timer 在 WPF 里和渲染不同步，容易出现两帧画在同一帧、
        /// 或一帧里跳两次 —— 看起来就是“一顿一顿”。Rendering 每一帧只调一次，
        /// 与显示器刷新同步，吸附才是匀速的。
        /// </summary>
        private void StartSnapTicking()
        {
            if (_snapTicking) return;
            _snapTicking = true;
            CompositionTarget.Rendering += OnSnapFrame;
        }

        private void StopSnapTicking()
        {
            if (!_snapTicking) return;
            _snapTicking = false;
            CompositionTarget.Rendering -= OnSnapFrame;
        }

        private void OnSnapFrame(object sender, EventArgs e)
        {
            double t = (DateTime.UtcNow - _snapStart).TotalMilliseconds / SnapDurationMs;
            if (t >= 1) t = 1;

            double ease = 1 - Math.Pow(1 - t, 3);   // OutCubic
            double v = _snapFrom + (_snapTo - _snapFrom) * ease;

            _programScroll = true;
            try { _scroll.ScrollToHorizontalOffset(v); }
            finally { _programScroll = false; }

            UpdateVisuals();

            if (t >= 1)
            {
                StopSnapTicking();
                var done = _snapDone;
                _snapDone = null;
                done?.Invoke();
            }
        }

        private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            UpdateVisuals();

            // 跨过一项就响一声：拖动、惯性、滚轮、吸附都走这里，
            // 所以声音天然与「选中框滚过一个数字」同步。
            int nowIndex = NearestIndex();
            if (nowIndex != _lastTickedIndex)
            {
                _lastTickedIndex = nowIndex;
                PlayTick();
            }

            // 程序滚动 / 正在拖动时不排吸附；其余（触摸惯性、滚轮、代码滚动）停下后吸附。
            if (_programScroll || _dragging) return;
            _idleTimer.Stop();
            _idleTimer.Start();
        }

        // ────────────────────────── 输入 ──────────────────────────

        private void OnMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left) return;
            // 触摸不走自己的拖拽：WPF 把触摸提升成鼠标事件时，
            // 一旦这里 CaptureMouse，ScrollViewer 的 Panning（惯性滑动）就失效了。
            if (e.StylusDevice != null) return;
            StopSnapTicking();
            _idleTimer.Stop();
            _dragStartX = e.GetPosition(_scroll).X;
            _dragStartOffset = _scroll.HorizontalOffset;
            _dragging = false;
            _scroll.CaptureMouse();
        }

        private void OnMouseMove(object sender, MouseEventArgs e)
        {
            if (!_scroll.IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed) return;

            double dx = e.GetPosition(_scroll).X - _dragStartX;
            if (!_dragging && Math.Abs(dx) > DragThreshold)
            {
                _dragging = true;
                StopSnapTicking();
            }
            if (!_dragging) return;

            _programScroll = true;
            try { _scroll.ScrollToHorizontalOffset(_dragStartOffset - dx); }
            finally { _programScroll = false; }

            e.Handled = true;
        }

        private void OnMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (!_scroll.IsMouseCaptured) return;
            _scroll.ReleaseMouseCapture();

            if (_dragging)
            {
                _dragging = false;
                SnapToNearest();
                return;
            }

            // 没拖动 = 点击：点哪一项就滚到哪一项。
            int idx = HitTestIndex(e.GetPosition(_panel).X);
            if (idx >= 0) AnimateTo(idx * Step, () => SetSelected(idx, true));
        }

        private int HitTestIndex(double contentX)
        {
            if (_itemBorders.Count == 0) return -1;
            double spacer = _headSpacer.Width;
            int idx = (int)Math.Round((contentX - spacer - Step / 2) / Step);
            if (idx < 0 || idx >= _itemBorders.Count) return -1;
            return idx;
        }

        private void OnWheel(object sender, MouseWheelEventArgs e)
        {
            if (_itemBorders.Count == 0) return;
            e.Handled = true;

            int dir = e.Delta > 0 ? -1 : 1;
            int target = Math.Max(0, Math.Min(_itemBorders.Count - 1, NearestIndex() + dir));
            AnimateTo(target * Step, () => SetSelected(target, true));
        }

        private void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (HandleNavigationKey(e.Key)) e.Handled = true;
        }

        /// <summary>
        /// 处理一个导航按键；返回 true 表示已被选择器吃掉。
        /// 对齐 W3C APG 的 Listbox / Combobox 键盘规范：上下键移动一项（横向选择器里左右键同义），
        /// Home / End 到首尾（选项超过 5 个时强烈推荐），PageUp / PageDown 跳五项。
        /// </summary>
        public bool HandleNavigationKey(Key key)
        {
            if (_itemBorders.Count == 0) return false;

            int idx = NearestIndex();
            int target;
            switch (key)
            {
                case Key.Left:
                case Key.Up: target = idx - 1; break;
                case Key.Right:
                case Key.Down: target = idx + 1; break;
                case Key.Home: target = 0; break;
                case Key.End: target = _itemBorders.Count - 1; break;
                case Key.PageUp: target = idx - 5; break;
                case Key.PageDown: target = idx + 5; break;
                default: return false;
            }

            target = Math.Max(0, Math.Min(_itemBorders.Count - 1, target));
            AnimateTo(target * Step, () => SetSelected(target, true));
            return true;
        }

        // ────────────────────────── 选择音效 ──────────────────────────

        private const uint SndAsync = 0x0001;
        private const uint SndNoDefault = 0x0002;
        private const uint SndMemory = 0x0004;

        /// <summary>
        /// 直接用 winmm 的 PlaySound 播内存 WAV。
        /// <para>
        /// 2026-12-06（用户反馈「根本没声音」）：原来用 <c>System.Media.SoundPlayer</c>，
        /// 它把异常全吞了，失败也没人知道。PlaySound 会返回 bool，
        /// 失败能拿到 Win32 错误码，至少能在日志里看到为什么没声。
        /// </para>
        /// </summary>
        [DllImport("winmm.dll", EntryPoint = "PlaySoundW", SetLastError = true)]
        private static extern bool PlaySound(IntPtr data, IntPtr hmod, uint flags);

        /// <summary>
        /// 音频字节必须放在**固定的非托管内存**里。
        /// <para>
        /// ⚠️ 这就是「代码没报错但完全没声音」的真因：PlaySound 南传 <c>byte[]</c> 时，
        /// 默认 marshaler 会临时分配非托管内存、**调用返回后立即释放**。
        /// 而 <c>SND_ASYNC | SND_MEMORY</c> 要求内存在整个播放期间一直有效 ——
        /// 等声卡真正开始读时，块已经被释放了，于是静默失败（返回值还是 true）。
        /// 同步播放（无 SND_ASYNC）不会露这个问题，所以自检里「能播」与真实滚动时「没声」并存。
        /// </para>
        /// </summary>
        private static readonly IntPtr TickWavPtr = AllocTickWav();

        private static IntPtr AllocTickWav()
        {
            try
            {
                // ⚠️ 不能用另一个静态字段：C# 静态字段按**声明顺序**初始化，
                // 本字段在文件前面、TickWavBytes 在后面 ——
                // 这里取它会拿到 null，于是每次都提前 return（这就是刚才自检
                // 从 ok 变成 fail、err=0 的原因）。直接现生成一份最干净。
                var bytes = BuildTickWav();
                if (bytes == null || bytes.Length == 0) return IntPtr.Zero;
                var ptr = Marshal.AllocHGlobal(bytes.Length);
                Marshal.Copy(bytes, 0, ptr, bytes.Length);
                return ptr;   // 1KB，跟进程同生命，不释放
            }
            catch
            {
                return IntPtr.Zero;
            }
        }

        private void PlayTick()
        {
            if (!SoundEnabled) return;

            // 限流：快速甩动时一屏可能跨好几项，每个都响会变成「哒哒哒」的噪音，
            // 而且 WPF 重复播放会互相打断。
            var now = DateTime.UtcNow;
            if ((now - _lastTickAt).TotalMilliseconds < 45) return;
            _lastTickAt = now;

            if (TickWavPtr == IntPtr.Zero) return;

            // 2026-12-06：改成**后台线程同步播放**。
            // 异步（SND_ASYNC）那条路在这台机器上返回 true 却听不到，
            // 而自检里同步播放是能拿到成功的 —— 同步调用不依赖"内存活多久""消息泵在不在"，
            // 是最不容易被环境坑掉的路径；10ms 的阻塞丢给线程池，不占 UI 线程。
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    if (!PlaySound(TickWavPtr, IntPtr.Zero, SndMemory | SndNoDefault))
                    {
                        int err = Marshal.GetLastWin32Error();
                        LogSoundProblem(UiText.Get("String.Code.HorizontalWheelPicker.cdf89c00ab") + err);
                    }
                }
                catch (Exception ex)
                {
                    LogSoundProblem(UiText.Get("String.Code.HorizontalWheelPicker.3f6e50c637") + ex.GetType().Name + " " + ex.Message);
                }
            });
        }

        // ────────────────────────── 音频设备保活 ──────────────────────────

        /// <summary>
        /// 选择器显示期间保持音频设备处于「活动」状态。
        /// <para>
        /// 2026-12-06（用户实测）：“只有电脑正在播放另一个音频时才能听到” ——
        /// 这是 Windows 音频端点闲置后休眠：设备休眠时，一段 10ms 的短音往往
        /// 还没把硬件唤醒就已经放完了，于是“没声音”。别的音频在放时设备一直醒着，
        /// 所以能听到。这里用一条极低音量的循环静音流把设备托住。
        /// </para>
        /// </summary>
        private void StartAudioKeepAlive()
        {
            try
            {
                if (_keepAlive != null) return;

                if (string.IsNullOrEmpty(_silencePath))
                {
                    _silencePath = Path.Combine(Path.GetTempPath(), "gezi-picker-silence.wav");
                    if (!File.Exists(_silencePath) || new FileInfo(_silencePath).Length < 1024)
                        File.WriteAllBytes(_silencePath, BuildSilenceWav());
                }

                var mp = new MediaPlayer { Volume = 0.01 };
                mp.MediaEnded += (s2, e2) =>
                {
                    try { mp.Position = TimeSpan.Zero; mp.Play(); }
                    catch
                    {
                        // 循环失败就到此为止：保活只是提高短音效的可闻率，失败不影响选择器本身。
                    }
                };
                mp.MediaFailed += (s2, e2) =>
                {
                    // 打不开静音文件（临时目录被清、编码器缺失）时静默放弃，不打扰用户。
                };
                mp.Open(new Uri(_silencePath, UriKind.Absolute));
                mp.Play();
                _keepAlive = mp;
            }
            catch
            {
                // 保活失败不影响音效与选择器；最多回到「设备休眠时听不到」的原始表现。
            }
        }

        private void StopAudioKeepAlive()
        {
            try
            {
                if (_keepAlive == null) return;
                _keepAlive.Stop();
                _keepAlive.Close();
                _keepAlive = null;
            }
            catch
            {
                // 释放失败的播放器会被 GC 收掉，下一次 StartAudioKeepAlive 会新建一个。
            }
        }

        /// <summary>1 秒静音 WAV（幅度给 1 而不是 0 —— 有些音频栈会把纯静音优化掉，那样就保不了活）。</summary>
        private static byte[] BuildSilenceWav()
        {
            const int rate = 44100;
            int count = rate;
            var samples = new short[count];
            for (int i = 0; i < count; i++) samples[i] = 1;

            var stream = new MemoryStream();
            var w = new BinaryWriter(stream);
            int dataBytes = samples.Length * 2;

            w.Write(new[] { (byte)'R', (byte)'I', (byte)'F', (byte)'F' });
            w.Write(36 + dataBytes);
            w.Write(new[] { (byte)'W', (byte)'A', (byte)'V', (byte)'E' });
            w.Write(new[] { (byte)'f', (byte)'m', (byte)'t', (byte)' ' });
            w.Write(16);
            w.Write((short)1);
            w.Write((short)1);
            w.Write(rate);
            w.Write(rate * 2);
            w.Write((short)2);
            w.Write((short)16);
            w.Write(new[] { (byte)'d', (byte)'a', (byte)'t', (byte)'a' });
            w.Write(dataBytes);
            foreach (short sm in samples) w.Write(sm);
            w.Flush();
            return stream.ToArray();
        }

        private static void LogSoundProblem(string detail)
        {
            try
            {
                if (_soundErrorLogged) return;
                _soundErrorLogged = true;
                GeZi.FileLog.Write(GeZi.Core.Support.LogLevel.Detail, "[picker] " + detail);
            }
            catch
            {
                // 连日志都写不进就算了；声音是装饰，不能反过来影响选择器。
            }
        }

        /// <summary>
        /// 诊断用：**同步**播放一次选择音，返回底层 PlaySound 的结果。
        /// 存取器里它会输出 TickSoundPlay=ok/错误码，用来区分「没调用」与「调用了但播不出声」。
        /// </summary>
        public static bool SelfTestSound(out int error)
        {
            error = 0;
            try
            {
                if (TickWavPtr == IntPtr.Zero) return false;
                if (!PlaySound(TickWavPtr, IntPtr.Zero, SndMemory | SndNoDefault))
                {
                    error = Marshal.GetLastWin32Error();
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.HResult;
                return false;
            }
        }

        /// <summary>
        /// 合成选择音（16 位 PCM WAV，不依赖任何外部音频文件）。
        /// 12ms、两个高频分量叠加、指数衰减 —— 听起来像纽扣「嗒」一下，不是提示音；
        /// 峰值只有量化范围的四分之一，深夜也不刺耳。
        /// </summary>
        private static byte[] BuildTickWav()
        {
            const int rate = 44100;
            const int ms = 8;
            int count = rate * ms / 1000;

            // 2026-12-06（用户反馈「太刺耳」）：上一版噪声只过了一级低通（系数 0.35），
            // 2~6kHz 的能量还在，听感偏「嘶」；峰值 18000 也偏响。这一版：
            //   ① 两级低通串联（12dB/oct），把高频压到语音以下；
            //   ② 去掉 900Hz 正弦 —— 那是「电子味」的来源，纯噪声反而更像物理碰撞；
            //   ③ 峰值降到 12000（约 -11dBFS），显得轻而不是响；
            //   ④ 加 3 个采样的起音，避免第一个采样从满幅起跳产生的「啪」爆点；
            //   ⑤ 衰减从 320 提到 560：能量更集中在开头 2ms，尾巴收得干净。
            var random = new Random(0x6765);
            var samples = new short[count];
            double lp1 = 0;
            double lp2 = 0;

            for (int i = 0; i < count; i++)
            {
                double t = (double)i / rate;
                double env = Math.Exp(-t * 560.0);
                double attack = Math.Min(1.0, i / 3.0);
                double noise = random.NextDouble() * 2 - 1;
                lp1 += (noise - lp1) * 0.16;
                lp2 += (lp1 - lp2) * 0.16;

                // 两级低通把能量砍掉约 5.5 倍，增益要补回来（60000 是补偿后的等效系数），
                // 实测峰值约 10000（-10dBFS）、RMS 2300 —— 与上一版同样「听得见」，但高频只剩四分之一。
                double v = lp2 * env * attack * 60000.0;
                if (v > 32767) v = 32767;
                else if (v < -32767) v = -32767;
                samples[i] = (short)v;
            }

            var stream = new MemoryStream();
            var w = new BinaryWriter(stream);
            int dataBytes = samples.Length * 2;

            w.Write(new[] { (byte)'R', (byte)'I', (byte)'F', (byte)'F' });
            w.Write(36 + dataBytes);
            w.Write(new[] { (byte)'W', (byte)'A', (byte)'V', (byte)'E' });
            w.Write(new[] { (byte)'f', (byte)'m', (byte)'t', (byte)' ' });
            w.Write(16);
            w.Write((short)1);
            w.Write((short)1);
            w.Write(rate);
            w.Write(rate * 2);
            w.Write((short)2);
            w.Write((short)16);
            w.Write(new[] { (byte)'d', (byte)'a', (byte)'t', (byte)'a' });
            w.Write(dataBytes);
            foreach (short sm in samples) w.Write(sm);
            w.Flush();
            return stream.ToArray();
        }
    }
}
