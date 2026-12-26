using System;
using System.Diagnostics;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using FinTip.Input;
using FinTip.Models;
using FinTip.Services;
using FinTip.UI;
using Microsoft.Win32;

namespace FinTip
{
    public partial class App : Application
    {
        private Mutex _instanceMutex;
        private EventWaitHandle _showSettingsEvent;
        private RegisteredWaitHandle _showSettingsWaitHandle;
        private ProfileStore _store;
        private PrecisionTouchpadReader _touchpad;
        private PointerHoldController _pointerHold;
        private ModifierAndAppMonitor _appMonitor;
        private GestureEngine _engine;
        private SystemControlService _systemControl;
        private DDCBrightnessService _brightness;
        private KeyboardBacklightService _backlight;
        private MediaControlService _media;
        private HapticFeedbackService _haptics;

        private EdgeOverlayWindow _overlay;
        private TrayPopoverWindow _popover;
        private SettingsWindow _settingsWindow;
        private TrayIconManager _tray;

        private DispatcherTimer _tickTimer;
        private ForegroundAppInfo _currentApp = new ForegroundAppInfo { ProcessName = string.Empty };
        private PauseMode _pauseMode = PauseMode.Active;
        private DateTime _pauseUntilUtc = DateTime.MinValue;
        private long _lastTouchFrameElapsedMs;
        private bool _touchActive;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            bool createdNew;
            _instanceMutex = new Mutex(true, @"Local\FinTip_SingleInstance", out createdNew);
            if (!createdNew)
            {
                try
                {
                    using (var ev = EventWaitHandle.OpenExisting(@"Local\FinTip_ShowSettingsEvent"))
                    {
                        ev.Set();
                    }
                }
                catch
                {
                    MessageBox.Show("FinTip is already running in the Windows system tray.", "FinTip", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                Shutdown();
                return;
            }

            _showSettingsEvent = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\FinTip_ShowSettingsEvent");
            _showSettingsWaitHandle = ThreadPool.RegisterWaitForSingleObject(
                _showSettingsEvent,
                delegate
                {
                    Dispatcher.BeginInvoke(new Action(delegate { OpenSettingsWindow(0); }));
                },
                null,
                -1,
                false);

            AppDomain.CurrentDomain.UnhandledException += delegate
            {
                SafeRestoreInput();
            };
            DispatcherUnhandledException += delegate(object s, DispatcherUnhandledExceptionEventArgs args)
            {
                SafeRestoreInput();
                args.Handled = false;
            };

            _store = new ProfileStore();
            _store.Load();
            try
            {
                string exePath = Process.GetCurrentProcess().MainModule.FileName;
                ProfileStore.RefreshMovedStartupPathIfRegistered(exePath);
            }
            catch { }

            _systemControl = new SystemControlService();
            _brightness = new DDCBrightnessService();
            _backlight = new KeyboardBacklightService();
            _media = new MediaControlService();
            _haptics = new HapticFeedbackService();

            _pointerHold = new PointerHoldController();
            _pointerHold.InstallHook();

            _appMonitor = new ModifierAndAppMonitor();
            _appMonitor.ForegroundAppChanged += OnForegroundAppChanged;
            _appMonitor.Start();
            _currentApp = ModifierAndAppMonitor.GetCurrentForegroundApp();

            _engine = new GestureEngine(_appMonitor);
            _engine.EdgeSlideDelta += OnEdgeSlideDelta;
            _engine.EdgeSlideEnded += OnEdgeSlideEnded;
            _engine.CornerTriggered += OnCornerTriggered;
            _engine.PointerHoldRequested += OnPointerHoldRequested;
            _engine.StateChanged += OnGestureStateChanged;

            _touchpad = new PrecisionTouchpadReader();
            _touchpad.FrameReceived += OnTouchFrameReceived;
            _touchpad.StartListening();

            _overlay = new EdgeOverlayWindow();
            _overlay.ApplyTheme(_store.Config.Theme);

            _popover = new TrayPopoverWindow(
                _store,
                _systemControl,
                _brightness,
                _backlight,
                SetPauseMode,
                OpenSettingsWindow,
                ApplyEffectiveConfiguration,
                ExitApplication);

            _tray = new TrayIconManager(
                TogglePopover,
                delegate { OpenSettingsWindow(0); },
                ToggleQuickPause,
                ExitApplication);

            SystemEvents.PowerModeChanged += OnPowerModeChanged;

            _tickTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) };
            _tickTimer.Tick += OnTickTimer;
            _tickTimer.Start();

            ApplyEffectiveConfiguration();

            // Show Settings on first run if no config existed or if "--settings" passed
            if (e.Args != null && e.Args.Length > 0 && string.Equals(e.Args[0], "--settings", StringComparison.OrdinalIgnoreCase))
            {
                OpenSettingsWindow(0);
            }
        }

        private void OnTouchFrameReceived(object sender, TouchFrame frame)
        {
            long now = NativeMethods.GetMonotonicMs();
            _lastTouchFrameElapsedMs = now;
            _touchActive = frame != null && frame.Contacts != null && frame.Contacts.Count > 0;
            if (frame != null && frame.TimestampMs <= 0)
            {
                frame.TimestampMs = now;
            }
            _engine.ProcessFrame(frame);
        }

        private void OnTickTimer(object sender, EventArgs e)
        {
            long now = NativeMethods.GetMonotonicMs();

            // Watchdog: only flush lift-off if touchpad stopped reporting for >1800ms (driver reset/sleep),
            // so stationary 460ms corner long-presses and mid-slide pauses are never cut off.
            if (_touchActive && (now - _lastTouchFrameElapsedMs) > 1800)
            {
                _touchActive = false;
                _engine.ProcessFrame(new TouchFrame { TimestampMs = now, ReportedContactCount = 0 });
            }

            if (_touchActive && _engine.IsSlideActive && _engine.IsPointerHeld)
            {
                _pointerHold.Heartbeat();
            }

            if (_pauseMode == PauseMode.Timed && DateTime.UtcNow >= _pauseUntilUtc)
            {
                SetPauseMode(PauseMode.Active, 0);
            }

            _engine.Tick(now);
        }

        private void OnForegroundAppChanged(object sender, ForegroundAppInfo info)
        {
            Dispatcher.BeginInvoke(new Action(delegate
            {
                _currentApp = info ?? new ForegroundAppInfo { ProcessName = string.Empty };
                ApplyEffectiveConfiguration();
            }));
        }

        private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Resume)
            {
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (_pauseMode == PauseMode.UntilWake)
                    {
                        SetPauseMode(PauseMode.Active, 0);
                    }
                    _pointerHold.ReleaseHold();
                    _touchpad.RefreshDeviceProbe();
                }));
            }
        }

        private void ApplyEffectiveConfiguration()
        {
            var profile = _store.ResolveEffectiveProfile(_currentApp != null ? _currentApp.ProcessName : string.Empty);
            bool paused = _pauseMode != PauseMode.Active;
            bool fullscreenSuppressed = (_store.Config.DisableInFullscreenApps || profile.DisableWhenFullscreen) &&
                                      _currentApp != null && _currentApp.IsFullscreen;

            _engine.Configure(
                profile,
                _store.Config.DeadZones,
                _store.Config.NormalSensitivity,
                _store.Config.PreciseSensitivity,
                paused,
                fullscreenSuppressed);

            _overlay.ApplyTheme(_store.Config.Theme);

            string status = BuildStatusSummary(profile, fullscreenSuppressed);
            _tray.UpdateStatus(paused || fullscreenSuppressed || profile.DisableAllGestures, status);
        }

        private string BuildStatusSummary(AppProfile profile, bool fullscreenSuppressed)
        {
            if (_pauseMode == PauseMode.Timed)
            {
                int minsLeft = Math.Max(1, (int)Math.Ceiling((_pauseUntilUtc - DateTime.UtcNow).TotalMinutes));
                return string.Format("Paused ({0}m left)", minsLeft);
            }
            if (_pauseMode == PauseMode.UntilWake) return "Paused until wake";
            if (_pauseMode == PauseMode.Indefinite) return "Paused";
            if (fullscreenSuppressed) return "Auto-Paused (Fullscreen)";
            if (profile.DisableAllGestures) return "Disabled in " + (_currentApp != null ? _currentApp.ProcessName : profile.Name);
            return "Active • " + profile.Name;
        }

        private void SetPauseMode(PauseMode mode, int durationMinutes)
        {
            _pauseMode = mode;
            if (mode == PauseMode.Timed)
            {
                _pauseUntilUtc = DateTime.UtcNow.AddMinutes(Math.Max(1, durationMinutes));
            }
            else
            {
                _pauseUntilUtc = DateTime.MinValue;
            }
            ApplyEffectiveConfiguration();
        }

        private void ToggleQuickPause()
        {
            if (_pauseMode == PauseMode.Active) SetPauseMode(PauseMode.Indefinite, 0);
            else SetPauseMode(PauseMode.Active, 0);
        }

        private void OnPointerHoldRequested(object sender, bool hold)
        {
            if (hold)
            {
                var profile = _store.ResolveEffectiveProfile(_currentApp != null ? _currentApp.ProcessName : string.Empty);
                _pointerHold.BeginHold(profile.VisuallyHidePointerWhileHolding);
            }
            else
            {
                _pointerHold.ReleaseHold();
            }
        }

        private void OnEdgeSlideDelta(object sender, EdgeSlideDeltaEventArgs e)
        {
            if (e.IsInitialFrame)
            {
                _haptics.ResetDetentTracking();
            }

            var profile = _store.ResolveEffectiveProfile(_currentApp != null ? _currentApp.ProcessName : string.Empty);
            bool showPct = profile.ShowPercentageHud;

            switch (e.Action)
            {
                case EdgeAction.Volume:
                {
                    double level = _systemControl.AdjustVolumeByDelta(e.DeltaNormalized, e.SnapToFivePercent, e.IsInitialFrame);
                    _haptics.EvaluateDetent(level, _store.Config.HapticDetents, _store.Config.EnableSubtleAudioTickFallback);
                    int pct = (int)Math.Round(level * 100.0);
                    _overlay.ShowEdgeFeedback(e.Edge, "VOL", "Master Volume", string.Empty, level, pct + "%", true, showPct);
                    break;
                }
                case EdgeAction.Brightness:
                {
                    var res = _brightness.AdjustBrightnessByDelta(e.DeltaNormalized, profile.MonitorBrightnessFollowsPointer, e.SnapToFivePercent, e.IsInitialFrame);
                    _haptics.EvaluateDetent(res.NormalizedLevel, _store.Config.HapticDetents, _store.Config.EnableSubtleAudioTickFallback);
                    int pct = (int)Math.Round(res.NormalizedLevel * 100.0);
                    _overlay.ShowEdgeFeedback(e.Edge, "BRI", "Brightness", res.DisplayLabel + " • " + res.BackendName, res.NormalizedLevel, pct + "%", true, showPct);
                    break;
                }
                case EdgeAction.KeyboardBacklight:
                {
                    double level = _backlight.AdjustByDelta(e.DeltaNormalized, e.SnapToFivePercent, e.IsInitialFrame);
                    _haptics.EvaluateDetent(level, _store.Config.HapticDetents, _store.Config.EnableSubtleAudioTickFallback);
                    int pct = (int)Math.Round(level * 100.0);
                    string sub = _backlight.IsHardwareSupported ? _backlight.BackendDescription : "Virtual HUD (OEM backlight not exposed)";
                    _overlay.ShowEdgeFeedback(e.Edge, "KBD", "Keyboard Lighting", sub, level, pct + "%", true, showPct);
                    break;
                }
                case EdgeAction.MediaStrip:
                {
                    var mediaStatus = _media.ScrubByDelta(e.DeltaNormalized, e.ReverseMediaDirection, profile.BottomEdgeSlideToSeek, e.IsInitialFrame);
                    string timeLabel = mediaStatus.HasSession && mediaStatus.Duration > TimeSpan.Zero
                        ? string.Format("{0:mm\\:ss} / {1:mm\\:ss}", mediaStatus.Position, mediaStatus.Duration)
                        : (profile.BottomEdgeSlideToSeek ? mediaStatus.ActionHint : "Swipe");
                    string sub = !string.IsNullOrEmpty(mediaStatus.ActionHint) ? mediaStatus.ActionHint : (mediaStatus.SeekSupported ? "10s Seek" : "Media Strip");
                    _overlay.ShowEdgeFeedback(e.Edge, "MEDIA", mediaStatus.Title, sub, mediaStatus.ProgressNormalized, timeLabel, true, showPct);
                    break;
                }
                case EdgeAction.ScrollVertical:
                {
                    _systemControl.ScrollVerticalByDelta(e.DeltaNormalized, e.IsInitialFrame);
                    string dirText = e.DeltaNormalized >= 0 ? "Scroll Up" : "Scroll Down";
                    _overlay.ShowEdgeFeedback(e.Edge, "SCR", "Vertical Scroll", dirText, e.NormalizedEdgePosition, string.Empty, true, false);
                    break;
                }
            }
        }

        private void OnEdgeSlideEnded(object sender, EdgeSlideEndedEventArgs e)
        {
            if (e.Action == EdgeAction.MediaStrip)
            {
                var profile = _store.ResolveEffectiveProfile(_currentApp != null ? _currentApp.ProcessName : string.Empty);
                _media.CompleteBottomMediaGesture(e.WasQuickSwipe, e.NetDisplacement, e.ReverseMediaDirection, profile.BottomEdgeSlideToSeek);
                if (e.WasQuickSwipe)
                {
                    bool forward = e.ReverseMediaDirection ? e.NetDisplacement < 0 : e.NetDisplacement >= 0;
                    _overlay.ShowEdgeFeedback(e.Edge, "MEDIA", forward ? "Next Track" : "Previous Track", "Media Strip", forward ? 1.0 : 0.0, string.Empty, true, false);
                }
            }
        }

        private void OnCornerTriggered(object sender, CornerTriggeredEventArgs e)
        {
            string summary = _systemControl.ExecuteCornerAction(e.Binding, _media);
            string cornerLabel = string.Format("{0} • {1}", e.Corner, e.GestureType);
            _overlay.ShowCornerFeedback(e.Corner, summary, cornerLabel);
        }

        private void OnGestureStateChanged(object sender, TouchStateSnapshot snap)
        {
            if (_settingsWindow != null)
            {
                _settingsWindow.UpdateLiveTouchVisualizer(snap);
            }
        }

        private void TogglePopover()
        {
            if (_popover.IsVisible)
            {
                _popover.Hide();
            }
            else
            {
                var profile = _store.ResolveEffectiveProfile(_currentApp != null ? _currentApp.ProcessName : string.Empty);
                bool fs = (_store.Config.DisableInFullscreenApps || profile.DisableWhenFullscreen) && _currentApp != null && _currentApp.IsFullscreen;
                _popover.ShowNearTray(BuildStatusSummary(profile, fs));
            }
        }

        private void OpenSettingsWindow(int tabIndex)
        {
            if (_settingsWindow == null)
            {
                _settingsWindow = new SettingsWindow(
                    _store,
                    _touchpad,
                    _systemControl,
                    _brightness,
                    _backlight,
                    _haptics,
                    ApplyEffectiveConfiguration);
            }
            _settingsWindow.SelectTab(tabIndex);
            _settingsWindow.Show();
            _settingsWindow.Activate();
        }

        private void SafeRestoreInput()
        {
            try
            {
                if (_pointerHold != null) _pointerHold.Dispose();
            }
            catch { }
        }

        private void ExitApplication()
        {
            SafeRestoreInput();
            if (_tickTimer != null) _tickTimer.Stop();
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;

            if (_appMonitor != null) _appMonitor.Dispose();
            if (_touchpad != null) _touchpad.Dispose();
            if (_brightness != null) _brightness.Dispose();
            if (_backlight != null) _backlight.Dispose();
            if (_systemControl != null) _systemControl.Dispose();
            if (_tray != null) _tray.Dispose();
            if (_showSettingsWaitHandle != null)
            {
                try { _showSettingsWaitHandle.Unregister(null); } catch { }
                _showSettingsWaitHandle = null;
            }
            if (_showSettingsEvent != null)
            {
                _showSettingsEvent.Dispose();
                _showSettingsEvent = null;
            }
            if (_instanceMutex != null)
            {
                try { _instanceMutex.ReleaseMutex(); } catch { }
                _instanceMutex.Dispose();
            }
            Shutdown();
        }
    }
}
