using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using BrinkPad.Input;
using BrinkPad.Models;
using Microsoft.Win32;

namespace BrinkPad.UI
{
    public partial class EdgeOverlayWindow : Window
    {
        private readonly DispatcherTimer _fadeTimer;
        private ThemeSettings _theme = new ThemeSettings();
        private Color _resolvedAccent = Color.FromRgb(56, 189, 248);
        private double _resolvedOpacity = 0.85;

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

            LeftGlowEffect.Color = _resolvedAccent;
            RightGlowEffect.Color = _resolvedAccent;
            TopGlowEffect.Color = _resolvedAccent;
            BottomGlowEffect.Color = _resolvedAccent;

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
            Dispatcher.BeginInvoke(new Action(delegate
            {
                if (!IsVisible) Show();
                EnsurePositionedOnPointerMonitor();

                HideAllEdgeRails();
                double op = _theme.ShowEdgeGlow ? _resolvedOpacity : 0.0;
                double clamped = Math.Max(0.0, Math.Min(1.0, normalizedLevel));

                if (_theme.ShowEdgeGlow)
                {
                    if (edge == PadEdge.Left)
                    {
                        LeftRail.Opacity = op;
                        double railH = Math.Max(40.0, ActualHeight - 48.0);
                        LeftFill.Height = Math.Max(8.0, railH * clamped);
                    }
                    else if (edge == PadEdge.Right)
                    {
                        RightRail.Opacity = op;
                        double railH = Math.Max(40.0, ActualHeight - 48.0);
                        RightFill.Height = Math.Max(8.0, railH * clamped);
                    }
                    else if (edge == PadEdge.Top)
                    {
                        TopRail.Opacity = op;
                        double railW = Math.Max(40.0, ActualWidth - 48.0);
                        TopFill.Width = Math.Max(8.0, railW * clamped);
                    }
                    else if (edge == PadEdge.Bottom)
                    {
                        BottomRail.Opacity = op;
                        double railW = Math.Max(40.0, ActualWidth - 48.0);
                        BottomFill.Width = Math.Max(8.0, railW * clamped);
                    }
                }

                if (showHud)
                {
                    HudTagText.Text = tag ?? "CTRL";
                    HudTitleText.Text = title ?? string.Empty;
                    if (!string.IsNullOrWhiteSpace(subtitle))
                    {
                        HudSubtitleText.Text = subtitle;
                        HudSubtitleText.Visibility = Visibility.Visible;
                    }
                    else
                    {
                        HudSubtitleText.Visibility = Visibility.Collapsed;
                    }

                    HudValueText.Text = valueText ?? string.Empty;
                    HudValueText.Visibility = showPercentText && !string.IsNullOrEmpty(valueText)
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
            }));
        }

        public void ShowCornerFeedback(PadCorner corner, string title, string subtitle)
        {
            Dispatcher.BeginInvoke(new Action(delegate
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
            Width = (mi.rcWork.Right - mi.rcWork.Left) * scaleX;
            Height = (mi.rcWork.Bottom - mi.rcWork.Top) * scaleY;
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
