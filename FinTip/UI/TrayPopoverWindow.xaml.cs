using System;
using System.Windows;
using System.Windows.Controls;
using FinTip.Models;
using FinTip.Services;

namespace FinTip.UI
{
    public partial class TrayPopoverWindow : Window
    {
        private readonly ProfileStore _store;
        private readonly SystemControlService _systemControl;
        private readonly DDCBrightnessService _brightness;
        private readonly KeyboardBacklightService _backlight;
        private readonly Action<PauseMode, int> _setPauseAction;
        private readonly Action<int> _openSettingsTabAction;
        private readonly Action _onProfileChangedAction;
        private readonly Action _quitAction;

        private bool _isSyncing = true;

        public TrayPopoverWindow(
            ProfileStore store,
            SystemControlService systemControl,
            DDCBrightnessService brightness,
            KeyboardBacklightService backlight,
            Action<PauseMode, int> setPauseAction,
            Action<int> openSettingsTabAction,
            Action onProfileChangedAction,
            Action quitAction)
        {
            _isSyncing = true;
            InitializeComponent();
            _store = store;
            _systemControl = systemControl;
            _brightness = brightness;
            _backlight = backlight;
            _setPauseAction = setPauseAction;
            _openSettingsTabAction = openSettingsTabAction;
            _onProfileChangedAction = onProfileChangedAction;
            _quitAction = quitAction;
            _isSyncing = false;
        }

        public void ShowNearTray(string statusSummary)
        {
            RefreshValues(statusSummary);

            var workArea = SystemParameters.WorkArea;
            Left = workArea.Right - Width - 12;
            UpdateLayout();
            Top = workArea.Bottom - ActualHeight - 12;

            Show();
            Activate();
        }

        public void RefreshValues(string statusSummary)
        {
            _isSyncing = true;
            try
            {
                StatusText.Text = statusSummary ?? "Active";

                ProfileCombo.Items.Clear();
                int selectedIdx = 0;
                for (int i = 0; i < _store.Config.Profiles.Count; i++)
                {
                    var p = _store.Config.Profiles[i];
                    var item = new ComboBoxItem { Content = p.Name, Tag = p.Id };
                    ProfileCombo.Items.Add(item);
                    if (string.Equals(p.Id, _store.Config.ActiveManualProfileId, StringComparison.OrdinalIgnoreCase))
                    {
                        selectedIdx = i;
                    }
                }
                if (ProfileCombo.Items.Count > 0) ProfileCombo.SelectedIndex = selectedIdx;

                int volPct = (int)Math.Round(_systemControl.GetVolume() * 100.0);
                VolumeSlider.Value = volPct;
                VolumeValText.Text = volPct + "%";
                MuteBtn.Content = _systemControl.GetMuted() ? "Unmute" : "Mute";

                var bri = _brightness.GetActiveDisplayInfo(true);
                int briPct = (int)Math.Round(bri.NormalizedLevel * 100.0);
                BrightnessSlider.Value = briPct;
                BrightnessValText.Text = briPct + "%";
                BrightnessLabel.Text = "Brightness (" + bri.BackendName + ")";

                int kbdPct = (int)Math.Round(_backlight.GetLevel() * 100.0);
                BacklightSlider.Value = kbdPct;
                BacklightValText.Text = kbdPct + "%";
                BacklightLabel.Text = _backlight.IsHardwareSupported ? "Keyboard Backlight" : "Keyboard Backlight (Virtual HUD)";
            }
            finally
            {
                _isSyncing = false;
            }
        }

        private void OnWindowDeactivated(object sender, EventArgs e)
        {
            if (IsVisible) Hide();
        }

        private void OnResumeClick(object sender, RoutedEventArgs e)
        {
            if (_setPauseAction != null) _setPauseAction(PauseMode.Active, 0);
            StatusText.Text = "Active";
        }

        private void OnPause15Click(object sender, RoutedEventArgs e)
        {
            if (_setPauseAction != null) _setPauseAction(PauseMode.Timed, 15);
            StatusText.Text = "Paused for 15 minutes";
        }

        private void OnPause60Click(object sender, RoutedEventArgs e)
        {
            if (_setPauseAction != null) _setPauseAction(PauseMode.Timed, 60);
            StatusText.Text = "Paused for 1 hour";
        }

        private void OnPauseWakeClick(object sender, RoutedEventArgs e)
        {
            if (_setPauseAction != null) _setPauseAction(PauseMode.UntilWake, 0);
            StatusText.Text = "Paused until next wake";
        }

        private void OnPauseIndefClick(object sender, RoutedEventArgs e)
        {
            if (_setPauseAction != null) _setPauseAction(PauseMode.Indefinite, 0);
            StatusText.Text = "Paused manually";
        }

        private void OnProfileSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isSyncing) return;
            var item = ProfileCombo.SelectedItem as ComboBoxItem;
            if (item != null && item.Tag is string)
            {
                _store.Config.ActiveManualProfileId = (string)item.Tag;
                _store.Save();
                if (_onProfileChangedAction != null) _onProfileChangedAction();
            }
        }

        private void OnVolumeSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_isSyncing) return;
            double v = e.NewValue / 100.0;
            _systemControl.SetVolume(v, false);
            VolumeValText.Text = (int)Math.Round(e.NewValue) + "%";
        }

        private void OnMuteClick(object sender, RoutedEventArgs e)
        {
            bool muted = _systemControl.ToggleMute();
            MuteBtn.Content = muted ? "Unmute" : "Mute";
        }

        private void OnBrightnessSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_isSyncing) return;
            _brightness.SetBrightness(e.NewValue / 100.0, true);
            BrightnessValText.Text = (int)Math.Round(e.NewValue) + "%";
        }

        private void OnBacklightSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_isSyncing) return;
            _backlight.SetLevel(e.NewValue / 100.0, false);
            BacklightValText.Text = (int)Math.Round(e.NewValue) + "%";
        }

        private void OnOpenSettingsClick(object sender, RoutedEventArgs e)
        {
            Hide();
            if (_openSettingsTabAction != null) _openSettingsTabAction(0);
        }

        private void OnOpenSimulatorClick(object sender, RoutedEventArgs e)
        {
            Hide();
            if (_openSettingsTabAction != null) _openSettingsTabAction(3);
        }

        private void OnQuitClick(object sender, RoutedEventArgs e)
        {
            Hide();
            if (_quitAction != null) _quitAction();
        }
    }
}
