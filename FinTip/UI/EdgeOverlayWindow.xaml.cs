using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using FinTip.Input;
using FinTip.Models;
using Microsoft.Win32;

namespace FinTip.UI
{
    public partial class EdgeOverlayWindow : Window
    {
        private readonly DispatcherTimer _fadeTimer;
        private ThemeSettings _theme = new ThemeSettings();
        private Color _resolvedAccent = Color.FromRgb(56, 189, 248);
        private double _resolvedOpacity = 0.85;
        private double _overlayWidth = 1280.0;
        private double _overlayHeight = 720.0;
        private double _smoothedLevel;
        private bool _hasSmoothedLevel;
        private PadEdge _lastRenderEdge = PadEdge.None;
        private long _lastUiDispatchMs;
        private bool _pendingFlushScheduled;
        private int _renderEpoch;

        private PadEdge _pendingEdge;
        private string _pendingTag;
        private string _pendingTitle;
        private string _pendingSubtitle;
        private double _pendingLevel;
        private string _pendingValueText;
        private bool _pendingShowHud;
        private bool _pendingShowPercent;

        public EdgeOverlayWindow()
        {
            InitializeComponent();
            _fadeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(950) };
            _fadeTimer.Tick += OnFadeTimerTick;
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            var hwnd = new WindowInteropHelper(this).Handle;
            int exStyle = NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE);
            exStyle |= NativeMethods.WS_EX_TRANSPARENT | NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE;
            NativeMethods.SetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE, exStyle);
        }

        public void ApplyTheme(ThemeSettings theme)
        {
            _theme = theme ?? new ThemeSettings();
            _resolvedAccent = ResolveAccentColor(_theme);
            _resolvedOpacity = ResolveOpacity(_theme);

            var brush = new SolidColorBrush(_resolvedAccent);
            LeftFill.Background = brush;
            RightFill.Background = brush;
            TopFill.Background = brush;
            BottomFill.Background = brush;
            HudProgressFill.Background = brush;
            HudTagText.Foreground = brush;
            HudBadge.Background = new SolidColorBrush(Color.FromArgb(42, _resolvedAccent.R, _resolvedAccent.G, _resolvedAccent.B));

            var haloBrush = new SolidColorBrush(Color.FromArgb(140, _resolvedAccent.R, _resolvedAccent.G, _resolvedAccent.B));
            LeftFill.BorderBrush = haloBrush;
            RightFill.BorderBrush = haloBrush;
            TopFill.BorderBrush = haloBrush;
            BottomFill.BorderBrush = haloBrush;
            HudPill.BorderBrush = new SolidColorBrush(Color.FromArgb(95, _resolvedAccent.R, _resolvedAccent.G, _resolvedAccent.B));

            TopLeftRipple.Stroke = brush;
            TopRightRipple.Stroke = brush;
            BottomLeftRipple.Stroke = brush;
            BottomRightRipple.Stroke = brush;

            double thick = Math.Max(3.0, Math.Min(18.0, _theme.GlowThicknessPx));
            LeftRail.Width = thick;
            RightRail.Width = thick;
            TopRail.Height = thick;
            BottomRail.Height = thick;
        }

        public void ShowEdgeFeedback(
            PadEdge edge,
            string tag,
            string title,
            string subtitle,
            double normalizedLevel,
            string valueText,
            bool showHud,
            bool showPercentText)
        {
            _pendingEdge = edge;
            _pendingTag = tag;
            _pendingTitle = title;
            _pendingSubtitle = subtitle;
            _pendingLevel = Math.Max(0.0, Math.Min(1.0, normalizedLevel));
            _pendingValueText = valueText;
            _pendingShowHud = showHud;
            _pendingShowPercent = showPercentText;

            long now = NativeMethods.GetMonotonicMs();
            if (_pendingFlushScheduled && (now - _lastUiDispatchMs) < 16)
            {
                return;
            }
            _pendingFlushScheduled = true;
            _lastUiDispatchMs = now;
            int epoch = _renderEpoch;

            Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(delegate { RenderPendingEdgeFeedback(epoch); }));
        }

        private void RenderPendingEdgeFeedback(int epoch)
        {
            _pendingFlushScheduled = false;
            if (epoch != _renderEpoch) return;

            PadEdge edge = _pendingEdge;
            double target = _pendingLevel;
            if (!_hasSmoothedLevel || _lastRenderEdge != edge || !IsVisible)
            {
                _smoothedLevel = target;
                _hasSmoothedLevel = true;
            }
            else
            {
                _smoothedLevel += (target - _smoothedLevel) * 0.65;
                if (Math.Abs(target - _smoothedLevel) < 0.004) _smoothedLevel = target;
            }
            _lastRenderEdge = edge;

            if (!IsVisible) Show();
            EnsurePositionedOnPointerMonitor();

            HideAllEdgeRails();
            HideAllCornerRipples();
            double op = _theme.ShowEdgeGlow ? _resolvedOpacity : 0.0;
            double clamped = Math.Max(0.0, Math.Min(1.0, _smoothedLevel));
            double curW = _overlayWidth > 40.0 ? _overlayWidth : ActualWidth;
            double curH = _overlayHeight > 40.0 ? _overlayHeight : ActualHeight;

            if (_theme.ShowEdgeGlow)
            {
                if (edge == PadEdge.Left)
                {
                    LeftRail.Opacity = op;
                    double railH = Math.Max(40.0, curH - 48.0);
                    LeftFill.Height = Math.Max(8.0, railH * clamped);
                }
                else if (edge == PadEdge.Right)
                {
                    RightRail.Opacity = op;
                    double railH = Math.Max(40.0, curH - 48.0);
                    RightFill.Height = Math.Max(8.0, railH * clamped);
                }
                else if (edge == PadEdge.Top)
                {
                    TopRail.Opacity = op;
                    double railW = Math.Max(40.0, curW - 48.0);
                    TopFill.Width = Math.Max(8.0, railW * clamped);
                }
                else if (edge == PadEdge.Bottom)
                {
                    BottomRail.Opacity = op;
                    double railW = Math.Max(40.0, curW - 48.0);
                    BottomFill.Width = Math.Max(8.0, railW * clamped);
                }
            }

            if (_pendingShowHud)
            {
                HudTagText.Text = _pendingTag ?? "CTRL";
                HudTitleText.Text = _pendingTitle ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(_pendingSubtitle))
                {
                    HudSubtitleText.Text = _pendingSubtitle;
                    HudSubtitleText.Visibility = Visibility.Visible;
                }
                else
                {
                    HudSubtitleText.Visibility = Visibility.Collapsed;
                }

                HudValueText.Text = _pendingValueText ?? string.Empty;
                HudValueText.Visibility = _pendingShowPercent && !string.IsNullOrEmpty(_pendingValueText)
                    ? Visibility.Visible
                    : Visibility.Collapsed;

                HudBarContainer.Visibility = Visibility.Visible;
                HudProgressFill.Width = 220.0 * clamped;
                HudPill.Opacity = 1.0;
            }
            else
            {
                HudPill.Opacity = 0.0;
            }

            RestartFadeTimer();
        }

        public void ShowCornerFeedback(PadCorner corner, string title, string subtitle)
        {
            _renderEpoch++;
            _pendingFlushScheduled = false;
            Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(delegate
            {
                if (!IsVisible) Show();
                EnsurePositionedOnPointerMonitor();

                HideAllEdgeRails();
                HideAllCornerRipples();

                if (_theme.ShowCornerRipples)
                {
                    Ellipse target = null;
                    if (corner == PadCorner.TopLeft) target = TopLeftRipple;
                    else if (corner == PadCorner.TopRight) target = TopRightRipple;
                    else if (corner == PadCorner.BottomLeft) target = BottomLeftRipple;
                    else if (corner == PadCorner.BottomRight) target = BottomRightRipple;
                    if (target != null) target.Opacity = _resolvedOpacity;
                }

                HudTagText.Text = "CORNER";
                HudTitleText.Text = title ?? "Action Triggered";
                if (!string.IsNullOrWhiteSpace(subtitle))
                {
                    HudSubtitleText.Text = subtitle;
                    HudSubtitleText.Visibility = Visibility.Visible;
                }
                else
                {
                    HudSubtitleText.Visibility = Visibility.Collapsed;
                }
                HudValueText.Visibility = Visibility.Collapsed;
                HudBarContainer.Visibility = Visibility.Collapsed;
                HudPill.Opacity = 1.0;

                RestartFadeTimer();
            }));
        }

        private void EnsurePositionedOnPointerMonitor()
        {
            NativeMethods.POINT pt;
            if (!NativeMethods.GetCursorPos(out pt)) return;
            IntPtr hMon = NativeMethods.MonitorFromPoint(pt, NativeMethods.MONITOR_DEFAULTTONEAREST);
            if (hMon == IntPtr.Zero) return;

            var mi = new NativeMethods.MONITORINFOEX { cbSize = Marshal.SizeOf(typeof(NativeMethods.MONITORINFOEX)) };
            if (!NativeMethods.GetMonitorInfo(hMon, ref mi)) return;

            double scaleX = 1.0;
            double scaleY = 1.0;
            var source = PresentationSource.FromVisual(this);
            if (source != null && source.CompositionTarget != null)
            {
                var m = source.CompositionTarget.TransformFromDevice;
                scaleX = m.M11;
                scaleY = m.M22;
            }

            Left = mi.rcWork.Left * scaleX;
            Top = mi.rcWork.Top * scaleY;
            _overlayWidth = (mi.rcWork.Right - mi.rcWork.Left) * scaleX;
            _overlayHeight = (mi.rcWork.Bottom - mi.rcWork.Top) * scaleY;
            Width = _overlayWidth;
            Height = _overlayHeight;
        }

        private void HideAllEdgeRails()
        {
            LeftRail.Opacity = 0.0;
            RightRail.Opacity = 0.0;
            TopRail.Opacity = 0.0;
            BottomRail.Opacity = 0.0;
        }

        private void HideAllCornerRipples()
        {
            TopLeftRipple.Opacity = 0.0;
            TopRightRipple.Opacity = 0.0;
            BottomLeftRipple.Opacity = 0.0;
            BottomRightRipple.Opacity = 0.0;
        }

        private void RestartFadeTimer()
        {
            _fadeTimer.Stop();
            _fadeTimer.Start();
        }

        private void OnFadeTimerTick(object sender, EventArgs e)
        {
            _fadeTimer.Stop();
            _hasSmoothedLevel = false;
            HideAllEdgeRails();
            HideAllCornerRipples();
            HudPill.Opacity = 0.0;
            Hide();
        }

        private static Color ResolveAccentColor(ThemeSettings theme)
        {
            if (theme.AutoMatchWindowsAccent)
            {
                try
                {
                    using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM", false))
                    {
                        if (key != null)
                        {
                            object raw = key.GetValue("AccentColor");
                            if (raw is int)
                            {
                                uint abgr = unchecked((uint)(int)raw);
                                byte r = (byte)(abgr & 0xFF);
                                byte g = (byte)((abgr >> 8) & 0xFF);
                                byte b = (byte)((abgr >> 16) & 0xFF);
                                return Color.FromRgb(r, g, b);
                            }
                        }
                    }
                }
                catch { }
            }

            try
            {
                var parsed = ColorConverter.ConvertFromString(theme.AccentHex);
                if (parsed is Color) return (Color)parsed;
            }
            catch { }

            return Color.FromRgb(56, 189, 248);
        }

        private static double ResolveOpacity(ThemeSettings theme)
        {
            double op = Math.Max(0.15, Math.Min(1.0, theme.GlowOpacity));
            if (theme.AutoDimInDarkMode)
            {
                try
                {
                    using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", false))
                    {
                        if (key != null)
                        {
                            object val = key.GetValue("AppsUseLightTheme");
                            if (val is int && (int)val == 0)
                            {
                                op *= 0.78;
                            }
                        }
                    }
                }
                catch { }
            }
            return op;
        }
    }
}
