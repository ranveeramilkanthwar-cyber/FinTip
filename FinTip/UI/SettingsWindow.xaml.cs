using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FinTip.Input;
using FinTip.Models;
using FinTip.Services;
using Microsoft.Win32;

namespace FinTip.UI
{
    public partial class SettingsWindow : Window
    {
        private readonly ProfileStore _store;
        private readonly ITouchpadInputSource _touchpad;
        private readonly SystemControlService _systemControl;
        private readonly DDCBrightnessService _brightness;
        private readonly KeyboardBacklightService _backlight;
        private readonly HapticFeedbackService _haptics;
        private readonly Action _onConfigMutated;

        private bool _isSyncing = true;
        private bool _simDragging;

        public SettingsWindow(
            ProfileStore store,
            ITouchpadInputSource touchpad,
            SystemControlService systemControl,
            DDCBrightnessService brightness,
            KeyboardBacklightService backlight,
            HapticFeedbackService haptics,
            Action onConfigMutated)
        {
            _isSyncing = true;
            InitializeComponent();
            _store = store;
            _touchpad = touchpad;
            _systemControl = systemControl;
            _brightness = brightness;
            _backlight = backlight;
            _haptics = haptics;
            _onConfigMutated = onConfigMutated;

            PopulateStaticCombos();
            LoadUiFromConfig();
            RefreshDiagnostics();
        }

        public void SelectTab(int index)
        {
            if (index >= 0 && index < MainTabs.Items.Count)
            {
                MainTabs.SelectedIndex = index;
            }
        }

        public void UpdateLiveTouchVisualizer(TouchStateSnapshot snap)
        {
            if (!IsVisible || snap == null) return;
            Dispatcher.BeginInvoke(new Action(delegate
            {
                DrawPadZones();
                if (snap.HasActiveTouch)
                {
                    double x = Math.Max(0.0, Math.Min(1.0, snap.X)) * PadVisualizerCanvas.Width - (SimFingerDot.Width / 2.0);
                    double y = Math.Max(0.0, Math.Min(1.0, snap.Y)) * PadVisualizerCanvas.Height - (SimFingerDot.Height / 2.0);
                    Canvas.SetLeft(SimFingerDot, x);
                    Canvas.SetTop(SimFingerDot, y);
                    SimFingerDot.Visibility = Visibility.Visible;
                    SimStatusText.Text = string.Format("Status: {0} | ({1:F2}, {2:F2}) | Held={3}",
                        snap.StatusText, snap.X, snap.Y, snap.PointerHeld);
                }
                else
                {
                    SimFingerDot.Visibility = Visibility.Collapsed;
                    SimStatusText.Text = "Status: " + (snap.StatusText ?? "Idle");
                }
            }));
        }

        private AppProfile GetEditedProfile()
        {
            var item = EditingProfileCombo.SelectedItem as ComboBoxItem;
            if (item != null && item.Tag is string)
            {
                string id = (string)item.Tag;
                for (int i = 0; i < _store.Config.Profiles.Count; i++)
                {
                    if (string.Equals(_store.Config.Profiles[i].Id, id, StringComparison.OrdinalIgnoreCase))
                    {
                        return _store.Config.Profiles[i];
                    }
                }
            }
            return _store.Config.Profiles[0];
        }

        private void PopulateStaticCombos()
        {
            PopulateEnumCombo(RightEdgeCombo, typeof(EdgeAction));
            PopulateEnumCombo(LeftEdgeCombo, typeof(EdgeAction));
            PopulateEnumCombo(TopEdgeCombo, typeof(EdgeAction));
            PopulateEnumCombo(BottomEdgeCombo, typeof(EdgeAction));
            PopulateEnumCombo(ActiveAreaCombo, typeof(ActiveAreaMode));
            PopulateEnumCombo(ModifierCombo, typeof(RequiredModifierMode));
            PopulateEnumCombo(CornerSelectCombo, typeof(PadCorner), true);
            PopulateEnumCombo(DoubleTapActionCombo, typeof(ShortcutActionType));
            PopulateEnumCombo(SingleTapActionCombo, typeof(ShortcutActionType));
            PopulateEnumCombo(LongPressActionCombo, typeof(ShortcutActionType));
            PopulateEnumCombo(HapticDetentCombo, typeof(HapticDetentMode));
        }

        private static void PopulateEnumCombo(ComboBox box, Type enumType, bool skipZero = false)
        {
            box.Items.Clear();
            Array vals = Enum.GetValues(enumType);
            for (int i = 0; i < vals.Length; i++)
            {
                int raw = Convert.ToInt32(vals.GetValue(i));
                if (skipZero && raw == 0) continue;
                box.Items.Add(new ComboBoxItem { Content = vals.GetValue(i).ToString(), Tag = vals.GetValue(i) });
            }
        }

        private void LoadUiFromConfig()
        {
            _isSyncing = true;
            try
            {
                EditingProfileCombo.Items.Clear();
                for (int i = 0; i < _store.Config.Profiles.Count; i++)
                {
                    var p = _store.Config.Profiles[i];
                    EditingProfileCombo.Items.Add(new ComboBoxItem { Content = p.Name, Tag = p.Id });
                }
                if (EditingProfileCombo.Items.Count > 0) EditingProfileCombo.SelectedIndex = 0;
                if (CornerSelectCombo.Items.Count > 0) CornerSelectCombo.SelectedIndex = 0;

                AutoSwitchCheck.IsChecked = _store.Config.AutoSwitchAppProfiles;
                DisableFullscreenCheck.IsChecked = _store.Config.DisableInFullscreenApps;
                SelectEnumItem(HapticDetentCombo, _store.Config.HapticDetents);
                AudioTickFallbackCheck.IsChecked = _store.Config.EnableSubtleAudioTickFallback;
                LaunchAtStartupCheck.IsChecked = ProfileStore.IsLaunchAtStartupEnabled();

                EdgeWidthSlider.Value = Math.Round(_store.Config.DeadZones.EdgeWidthRatio * 100.0, 1);
                CornerSizeSlider.Value = Math.Round(_store.Config.DeadZones.CornerZoneRatio * 100.0);
                InsetMarginSlider.Value = Math.Round(_store.Config.DeadZones.InsetMarginRatio * 100.0);
                DwellSlider.Value = _store.Config.DeadZones.DwellThresholdMs;
                UpdateDeadZoneLabels();

                AccentHexBox.Text = _store.Config.Theme.AccentHex;
                AutoAccentCheck.IsChecked = _store.Config.Theme.AutoMatchWindowsAccent;
                AutoDimDarkCheck.IsChecked = _store.Config.Theme.AutoDimInDarkMode;
                ShowGlowCheck.IsChecked = _store.Config.Theme.ShowEdgeGlow;
                ShowRipplesCheck.IsChecked = _store.Config.Theme.ShowCornerRipples;
                GlowOpacitySlider.Value = Math.Round(_store.Config.Theme.GlowOpacity * 100.0);
                GlowOpacityLabel.Text = "Glow Opacity: " + (int)GlowOpacitySlider.Value + "%";

                SyncProfileFieldsToUi(GetEditedProfile());
                DrawPadZones();
            }
            finally
            {
                _isSyncing = false;
            }
        }

        private void SyncProfileFieldsToUi(AppProfile p)
        {
            if (p == null) return;
            _isSyncing = true;
            try
            {
                SelectEnumItem(RightEdgeCombo, p.RightEdgeAction);
                SelectEnumItem(LeftEdgeCombo, p.LeftEdgeAction);
                SelectEnumItem(TopEdgeCombo, p.TopEdgeAction);
                SelectEnumItem(BottomEdgeCombo, p.BottomEdgeAction);
                SwapSidesCheck.IsChecked = p.SwapLeftRightSides;
                SelectEnumItem(ActiveAreaCombo, p.ActiveArea);
                SelectEnumItem(ModifierCombo, p.RequiredModifier);

                HoldPointerCheck.IsChecked = p.HoldPointerWhileSliding;
                HidePointerCheck.IsChecked = p.VisuallyHidePointerWhileHolding;
                Snap5Check.IsChecked = p.SnapToFivePercent;
                PreciseSlideCheck.IsChecked = p.PreciseSliding;
                ShowPercentCheck.IsChecked = p.ShowPercentageHud;
                MonitorBrightnessCheck.IsChecked = p.MonitorBrightnessFollowsPointer;
                SlideToSeekCheck.IsChecked = p.BottomEdgeSlideToSeek;
                ReverseMediaCheck.IsChecked = p.BottomEdgeReverseDirection;

                DisableProfileGesturesCheck.IsChecked = p.DisableAllGestures;
                ProfilePatternsBox.Text = p.ProcessPatterns ?? string.Empty;

                SyncCornerFieldsToUi(p);
            }
            finally
            {
                _isSyncing = false;
            }
        }

        private void SyncCornerFieldsToUi(AppProfile p)
        {
            var cornerItem = CornerSelectCombo.SelectedItem as ComboBoxItem;
            if (p == null || cornerItem == null) return;
            var corner = (PadCorner)cornerItem.Tag;
            var map = p.GetCornerMap(corner);
            if (map == null) return;

            SelectEnumItem(DoubleTapActionCombo, map.DoubleTap.ActionType);
            DoubleTapArgBox.Text = map.DoubleTap.Argument ?? string.Empty;
            SelectEnumItem(SingleTapActionCombo, map.SingleTap.ActionType);
            SingleTapArgBox.Text = map.SingleTap.Argument ?? string.Empty;
            SelectEnumItem(LongPressActionCombo, map.LongPress.ActionType);
            LongPressArgBox.Text = map.LongPress.Argument ?? string.Empty;
        }

        private static void SelectEnumItem(ComboBox box, object enumVal)
        {
            for (int i = 0; i < box.Items.Count; i++)
            {
                var item = box.Items[i] as ComboBoxItem;
                if (item != null && Equals(item.Tag, enumVal))
                {
                    box.SelectedIndex = i;
                    return;
                }
            }
        }

        private static T GetSelectedEnum<T>(ComboBox box, T fallback)
        {
            var item = box.SelectedItem as ComboBoxItem;
            if (item != null && item.Tag is T) return (T)item.Tag;
            return fallback;
        }

        private void NotifyMutated()
        {
            _store.Save();
            DrawPadZones();
            if (_onConfigMutated != null) _onConfigMutated();
        }

        private void OnEditingProfileChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isSyncing) return;
            SyncProfileFieldsToUi(GetEditedProfile());
        }

        private void OnEdgeSettingChanged(object sender, RoutedEventArgs e)
        {
            if (_isSyncing) return;
            var p = GetEditedProfile();
            p.RightEdgeAction = GetSelectedEnum(RightEdgeCombo, p.RightEdgeAction);
            p.LeftEdgeAction = GetSelectedEnum(LeftEdgeCombo, p.LeftEdgeAction);
            p.TopEdgeAction = GetSelectedEnum(TopEdgeCombo, p.TopEdgeAction);
            p.BottomEdgeAction = GetSelectedEnum(BottomEdgeCombo, p.BottomEdgeAction);
            p.SwapLeftRightSides = SwapSidesCheck.IsChecked == true;
            p.ActiveArea = GetSelectedEnum(ActiveAreaCombo, p.ActiveArea);
            p.RequiredModifier = GetSelectedEnum(ModifierCombo, p.RequiredModifier);
            p.HoldPointerWhileSliding = HoldPointerCheck.IsChecked == true;
            p.VisuallyHidePointerWhileHolding = HidePointerCheck.IsChecked == true;
            p.SnapToFivePercent = Snap5Check.IsChecked == true;
            p.PreciseSliding = PreciseSlideCheck.IsChecked == true;
            p.ShowPercentageHud = ShowPercentCheck.IsChecked == true;
            p.MonitorBrightnessFollowsPointer = MonitorBrightnessCheck.IsChecked == true;
            p.BottomEdgeSlideToSeek = SlideToSeekCheck.IsChecked == true;
            p.BottomEdgeReverseDirection = ReverseMediaCheck.IsChecked == true;
            p.DisableAllGestures = DisableProfileGesturesCheck.IsChecked == true;
            p.ProcessPatterns = ProfilePatternsBox.Text ?? string.Empty;
            NotifyMutated();
        }

        private void OnCornerSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isSyncing) return;
            _isSyncing = true;
            try { SyncCornerFieldsToUi(GetEditedProfile()); }
            finally { _isSyncing = false; }
        }

        private void OnCornerBindingChanged(object sender, RoutedEventArgs e)
        {
            if (_isSyncing) return;
            var p = GetEditedProfile();
            var cornerItem = CornerSelectCombo.SelectedItem as ComboBoxItem;
            if (p == null || cornerItem == null) return;
            var map = p.GetCornerMap((PadCorner)cornerItem.Tag);
            if (map == null) return;

            map.DoubleTap = new CornerActionBinding(GetSelectedEnum(DoubleTapActionCombo, ShortcutActionType.None), DoubleTapArgBox.Text, string.Empty);
            map.SingleTap = new CornerActionBinding(GetSelectedEnum(SingleTapActionCombo, ShortcutActionType.None), SingleTapArgBox.Text, string.Empty);
            map.LongPress = new CornerActionBinding(GetSelectedEnum(LongPressActionCombo, ShortcutActionType.None), LongPressArgBox.Text, string.Empty);
            NotifyMutated();
        }

        private void OnGlobalChanged(object sender, RoutedEventArgs e)
        {
            if (_isSyncing) return;
            _store.Config.AutoSwitchAppProfiles = AutoSwitchCheck.IsChecked == true;
            _store.Config.DisableInFullscreenApps = DisableFullscreenCheck.IsChecked == true;
            _store.Config.HapticDetents = GetSelectedEnum(HapticDetentCombo, HapticDetentMode.QuartersAndEnds);
            _store.Config.EnableSubtleAudioTickFallback = AudioTickFallbackCheck.IsChecked == true;
            NotifyMutated();
        }

        private void OnStartupToggleChanged(object sender, RoutedEventArgs e)
        {
            if (_isSyncing) return;
            bool enable = LaunchAtStartupCheck.IsChecked == true;
            string exePath = Process.GetCurrentProcess().MainModule.FileName;
            ProfileStore.SetLaunchAtStartup(enable, exePath);
            _store.Config.LaunchAtStartup = enable;
            NotifyMutated();
        }

        private void OnDeadZoneChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_isSyncing) return;
            _store.Config.DeadZones.EdgeWidthRatio = EdgeWidthSlider.Value / 100.0;
            _store.Config.DeadZones.CornerZoneRatio = CornerSizeSlider.Value / 100.0;
            _store.Config.DeadZones.InsetMarginRatio = InsetMarginSlider.Value / 100.0;
            _store.Config.DeadZones.DwellThresholdMs = (int)Math.Round(DwellSlider.Value);
            UpdateDeadZoneLabels();
            NotifyMutated();
        }

        private void UpdateDeadZoneLabels()
        {
            EdgeWidthLabel.Text = string.Format("Edge Zone Width: {0:0.#}%", EdgeWidthSlider.Value);
            CornerSizeLabel.Text = "Corner Zone Size: " + (int)Math.Round(CornerSizeSlider.Value) + "%";
            InsetMarginLabel.Text = "Inset End Margin: " + (int)Math.Round(InsetMarginSlider.Value) + "%";
            DwellLabel.Text = "Activation Dwell: " + (int)Math.Round(DwellSlider.Value) + " ms";
        }

        private void OnThemeChanged(object sender, RoutedEventArgs e)
        {
            if (_isSyncing) return;
            _store.Config.Theme.AccentHex = AccentHexBox.Text;
            _store.Config.Theme.AutoMatchWindowsAccent = AutoAccentCheck.IsChecked == true;
            _store.Config.Theme.AutoDimInDarkMode = AutoDimDarkCheck.IsChecked == true;
            _store.Config.Theme.ShowEdgeGlow = ShowGlowCheck.IsChecked == true;
            _store.Config.Theme.ShowCornerRipples = ShowRipplesCheck.IsChecked == true;
            _store.Config.Theme.GlowOpacity = GlowOpacitySlider.Value / 100.0;
            GlowOpacityLabel.Text = "Glow Opacity: " + (int)Math.Round(GlowOpacitySlider.Value) + "%";
            NotifyMutated();
        }

        private void OnAddProfileClick(object sender, RoutedEventArgs e)
        {
            var p = AppProfile.CreateDefault();
            p.Name = "Custom Profile " + (_store.Config.Profiles.Count + 1);
            p.ProcessPatterns = "notepad";
            _store.Config.Profiles.Add(p);
            _store.Save();
            LoadUiFromConfig();
            EditingProfileCombo.SelectedIndex = _store.Config.Profiles.Count - 1;
            NotifyMutated();
        }

        private void OnDeleteProfileClick(object sender, RoutedEventArgs e)
        {
            if (_store.Config.Profiles.Count <= 1) return;
            var p = GetEditedProfile();
            if (string.Equals(p.Id, "default", StringComparison.OrdinalIgnoreCase)) return;
            _store.Config.Profiles.Remove(p);
            _store.Save();
            LoadUiFromConfig();
            NotifyMutated();
        }

        private void OnExportConfigClick(object sender, RoutedEventArgs e)
        {
            var dlg = new SaveFileDialog
            {
                Filter = "FinTip Encrypted Config (*.fintipenc)|*.fintipenc|FinTip JSON Config (*.json)|*.json",
                FileName = "fintip-config.fintipenc"
            };
            if (dlg.ShowDialog() == true)
            {
                if (dlg.FileName.EndsWith(".fintipenc", StringComparison.OrdinalIgnoreCase))
                {
                    string pass = PromptPassphrase("Encrypt Exported Config", "Enter a passphrase to protect the AES-256 encrypted export:");
                    if (!string.IsNullOrEmpty(pass))
                    {
                        _store.ExportEncryptedToFile(dlg.FileName, pass);
                    }
                }
                else
                {
                    _store.ExportToFile(dlg.FileName);
                }
            }
        }

        private void OnImportConfigClick(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Filter = "FinTip Config (*.fintipenc;*.json)|*.fintipenc;*.json|Encrypted (*.fintipenc)|*.fintipenc|JSON (*.json)|*.json"
            };
            if (dlg.ShowDialog() == true)
            {
                try
                {
                    if (dlg.FileName.EndsWith(".fintipenc", StringComparison.OrdinalIgnoreCase))
                    {
                        string pass = PromptPassphrase("Decrypt Config", "Enter the passphrase for this encrypted FinTip config:");
                        if (string.IsNullOrEmpty(pass)) return;
                        _store.ImportEncryptedFromFile(dlg.FileName, pass);
                    }
                    else
                    {
                        _store.ImportFromFile(dlg.FileName);
                    }
                    LoadUiFromConfig();
                    NotifyMutated();
                }
                catch (Exception ex)
                {
                    MessageBox.Show("Import failed: " + ex.Message, "FinTip", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
        }

        private string PromptPassphrase(string title, string prompt)
        {
            var win = new Window
            {
                Title = title,
                Width = 380,
                Height = 165,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.NoResize,
                Background = new SolidColorBrush(Color.FromRgb(15, 23, 42)),
                Foreground = new SolidColorBrush(Color.FromRgb(248, 250, 252))
            };

            var root = new StackPanel { Margin = new Thickness(16) };
            root.Children.Add(new TextBlock { Text = prompt, Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap });
            var box = new PasswordBox { Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(0, 0, 0, 12) };
            root.Children.Add(box);

            var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var ok = new Button { Content = "OK", Width = 78, IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
            var cancel = new Button { Content = "Cancel", Width = 78, IsCancel = true };
            ok.Click += delegate { win.DialogResult = true; };
            btns.Children.Add(ok);
            btns.Children.Add(cancel);
            root.Children.Add(btns);

            win.Content = root;
            return win.ShowDialog() == true ? box.Password : string.Empty;
        }

        private void OnRefreshDiagnosticsClick(object sender, RoutedEventArgs e)
        {
            RefreshDiagnostics();
        }

        private void RefreshDiagnostics()
        {
            var sb = new StringBuilder();
            var briInfo = _brightness.GetActiveDisplayInfo(true);
            int ddcMonitors = _brightness.ProbeExternalDdcMonitorCount();
            bool elevated = ModifierAndAppMonitor.IsCurrentProcessElevated();

            sb.AppendLine("=== PRECISION TOUCHPAD HID (0x0D / 0x05) ===");
            sb.AppendLine("Attached:         " + _touchpad.IsAttached);
            sb.AppendLine("Device:           " + _touchpad.DeviceName);
            sb.AppendLine("Max Contacts:     " + _touchpad.MaxContacts);
            sb.AppendLine("Logical Range:    X=[0.." + _touchpad.LogicalMaxX + "] Y=[0.." + _touchpad.LogicalMaxY + "]");
            sb.AppendLine("Confidence Flag:  " + _touchpad.HasConfidenceFlag);
            sb.AppendLine("Contact Width/Ht: " + _touchpad.HasWidthHeight);
            sb.AppendLine();
            sb.AppendLine("=== SYSTEM & DISPLAY HARDWARE ===");
            sb.AppendLine("WASAPI Audio:     " + _systemControl.VolumeEndpointAvailable);
            sb.AppendLine("Active Monitor:   " + briInfo.DisplayLabel + " [" + briInfo.BackendName + "]");
            sb.AppendLine("External DDC/CI:  " + ddcMonitors + " monitor(s) exposing VCP 0x10");
            sb.AppendLine("WMI Laptop Panel: " + _brightness.InternalBrightnessAvailable);
            sb.AppendLine("Keyboard Light:   " + _backlight.BackendDescription);
            sb.AppendLine("Haptics Backend:  " + _haptics.BackendDescription);
            sb.AppendLine();
            sb.AppendLine("=== PRIVILEGES & WINDOWS UIPI ===");
            sb.AppendLine("Elevated Admin:   " + elevated);
            sb.AppendLine("Config Path:      " + _store.ConfigPath);
            sb.AppendLine("Note: Raw Input HID works at standard privilege (asInvoker).");
            sb.AppendLine("If an elevated Administrator window has focus, Windows UIPI blocks");
            sb.AppendLine("WH_MOUSE_LL pointer hold & SendInput key injection unless FinTip");
            sb.AppendLine("is run elevated or signed with uiAccess=true.");
            DiagnosticsBox.Text = sb.ToString();
        }

        private void DrawPadZones()
        {
            double w = PadVisualizerCanvas.Width;
            double h = PadVisualizerCanvas.Height;
            var profile = GetEditedProfile();
            double edgeW = _store.Config.DeadZones.EdgeWidthRatio;
            double vertEdgeH = Math.Max(edgeW, Math.Min(0.068, edgeW * 1.45));
            double cornerR = _store.Config.DeadZones.CornerZoneRatio;
            double inset = (profile != null && profile.ActiveArea == ActiveAreaMode.InsetZone)
                ? _store.Config.DeadZones.InsetMarginRatio
                : 0.0;

            SimLeftZone.Width = w * edgeW;
            SimLeftZone.Height = h * (1.0 - 2.0 * inset);
            Canvas.SetLeft(SimLeftZone, 0);
            Canvas.SetTop(SimLeftZone, h * inset);

            SimRightZone.Width = w * edgeW;
            SimRightZone.Height = h * (1.0 - 2.0 * inset);
            Canvas.SetLeft(SimRightZone, w - SimRightZone.Width);
            Canvas.SetTop(SimRightZone, h * inset);

            SimTopZone.Width = w * (1.0 - 2.0 * inset);
            SimTopZone.Height = h * vertEdgeH;
            Canvas.SetLeft(SimTopZone, w * inset);
            Canvas.SetTop(SimTopZone, 0);

            SimBottomZone.Width = w * (1.0 - 2.0 * inset);
            SimBottomZone.Height = h * vertEdgeH;
            Canvas.SetLeft(SimBottomZone, w * inset);
            Canvas.SetTop(SimBottomZone, h - SimBottomZone.Height);

            double cw = w * cornerR;
            double ch = h * cornerR;
            SimTLCorner.Width = cw; SimTLCorner.Height = ch;
            Canvas.SetLeft(SimTLCorner, 0); Canvas.SetTop(SimTLCorner, 0);

            SimTRCorner.Width = cw; SimTRCorner.Height = ch;
            Canvas.SetLeft(SimTRCorner, w - cw); Canvas.SetTop(SimTRCorner, 0);

            SimBLCorner.Width = cw; SimBLCorner.Height = ch;
            Canvas.SetLeft(SimBLCorner, 0); Canvas.SetTop(SimBLCorner, h - ch);

            SimBRCorner.Width = cw; SimBRCorner.Height = ch;
            Canvas.SetLeft(SimBRCorner, w - cw); Canvas.SetTop(SimBRCorner, h - ch);
        }

        private void OnSimMouseDown(object sender, MouseButtonEventArgs e)
        {
            _simDragging = true;
            PadVisualizerCanvas.CaptureMouse();
            EmitSimulatedFrame(e.GetPosition(PadVisualizerCanvas), true);
        }

        private void OnSimMouseMove(object sender, MouseEventArgs e)
        {
            if (!_simDragging) return;
            EmitSimulatedFrame(e.GetPosition(PadVisualizerCanvas), true);
        }

        private void OnSimMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (!_simDragging) return;
            _simDragging = false;
            PadVisualizerCanvas.ReleaseMouseCapture();
            EmitSimulatedFrame(e.GetPosition(PadVisualizerCanvas), false);
        }

        private void EmitSimulatedFrame(Point pt, bool tipDown)
        {
            double nx = Math.Max(0.0, Math.Min(1.0, pt.X / PadVisualizerCanvas.Width));
            double ny = Math.Max(0.0, Math.Min(1.0, pt.Y / PadVisualizerCanvas.Height));
            var frame = new TouchFrame
            {
                TimestampMs = NativeMethods.GetMonotonicMs(),
                ReportedContactCount = tipDown ? 1 : 0,
                IsSimulated = true
            };
            if (tipDown)
            {
                frame.Contacts.Add(new TouchContact
                {
                    ContactId = 1,
                    TipDown = true,
                    Confidence = true,
                    X = nx,
                    Y = ny
                });
            }
            _touchpad.InjectSimulatedFrame(frame);
        }

        private void OnCloseToTrayClick(object sender, RoutedEventArgs e)
        {
            Hide();
        }

        private void OnWindowClosing(object sender, CancelEventArgs e)
        {
            // Keep running cleanly in system tray when user closes Settings window
            e.Cancel = true;
            Hide();
        }
    }
}
