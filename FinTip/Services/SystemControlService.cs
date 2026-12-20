using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using FinTip.Input;
using FinTip.Models;

namespace FinTip.Services
{
    public interface IMediaControlService
    {
        void PlayPause();
        void NextTrack();
        void PreviousTrack();
    }

    /// <summary>
    /// Controls Windows Master Volume / Mute via Core Audio WASAPI COM interfaces
    /// (auto-tracking default playback device changes such as headphones/Bluetooth/HDMI,
    /// maintaining smooth sub-percent slide precision, and falling back to VK_VOLUME_*),
    /// and executes all corner actions across Windows 10 and Windows 11.
    /// </summary>
    public sealed class SystemControlService : IDisposable
    {
        [ComImport]
        [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class MMDeviceEnumeratorCom { }

        [ComImport]
        [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
            int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
        }

        [ComImport]
        [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object interfacePtr);
            int OpenPropertyStore(int stgmAccess, out IntPtr properties);
            int GetId([MarshalAs(UnmanagedType.LPWStr)] out string deviceId);
            int GetState(out int state);
        }

        [ComImport]
        [Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioEndpointVolume
        {
            int RegisterControlChangeNotify(IntPtr notify);
            int UnregisterControlChangeNotify(IntPtr notify);
            int GetChannelCount(out uint channelCount);
            int SetMasterVolumeLevel(float levelDB, ref Guid eventContext);
            int SetMasterVolumeLevelScalar(float level, ref Guid eventContext);
            int GetMasterVolumeLevel(out float levelDB);
            int GetMasterVolumeLevelScalar(out float level);
            int SetChannelVolumeLevel(uint channel, float levelDB, ref Guid eventContext);
            int SetChannelVolumeLevelScalar(uint channel, float level, ref Guid eventContext);
            int GetChannelVolumeLevel(uint channel, out float levelDB);
            int GetChannelVolumeLevelScalar(uint channel, out float level);
            int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid eventContext);
            int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
        }

        private static readonly Guid IID_IAudioEndpointVolume = new Guid("5CDF2C82-841E-4546-9722-0CF74078229A");
        private static readonly Guid EmptyContext = Guid.Empty;

        private readonly object _audioLock = new object();
        private IAudioEndpointVolume _endpointVolume;
        private string _activeEndpointId = string.Empty;
        private long _lastEndpointVerifyTicks;
        private double _cachedVolume = 0.5;
        private double _liveSlideVolume = 0.5;
        private long _lastSlideAdjustTicks;
        private double _fallbackKeyAccumulator;
        private double _scrollWheelAccumulator;
        private long _lastScrollTicks;
        private bool _disposed;

        public bool VolumeEndpointAvailable
        {
            get { return EnsureVolumeEndpoint(false) != null; }
        }

        public double GetVolume()
        {
            lock (_audioLock)
            {
                var ep = EnsureVolumeEndpoint(false);
                if (ep != null)
                {
                    float level;
                    if (ep.GetMasterVolumeLevelScalar(out level) == 0)
                    {
                        _cachedVolume = Clamp01(level);
                        return _cachedVolume;
                    }
                    // Endpoint might have gone stale; force refresh once
                    ep = EnsureVolumeEndpoint(true);
                    if (ep != null && ep.GetMasterVolumeLevelScalar(out level) == 0)
                    {
                        _cachedVolume = Clamp01(level);
                        return _cachedVolume;
                    }
                }
                return _cachedVolume;
            }
        }

        public double SetVolume(double normalizedLevel, bool snapToFivePercent)
        {
            double target = Clamp01(normalizedLevel);
            if (snapToFivePercent)
            {
                target = QuantizeFivePercent(target);
            }

            lock (_audioLock)
            {
                _cachedVolume = target;
                var ep = EnsureVolumeEndpoint(false);
                if (ep != null)
                {
                    Guid ctx = EmptyContext;
                    if (ep.SetMasterVolumeLevelScalar((float)target, ref ctx) != 0)
                    {
                        ep = EnsureVolumeEndpoint(true);
                        if (ep != null)
                        {
                            ep.SetMasterVolumeLevelScalar((float)target, ref ctx);
                        }
                    }
                }
                return target;
            }
        }

        public double AdjustVolumeByDelta(double deltaNormalized, bool snapToFivePercent)
        {
            return AdjustVolumeByDelta(deltaNormalized, snapToFivePercent, false);
        }

        /// <summary>
        /// Adjusts master volume smoothly from the active endpoint's current level, preserving
        /// sub-percent fractional deltas across frames so quantized drivers never stall in Precise mode.
        /// </summary>
        public double AdjustVolumeByDelta(double deltaNormalized, bool snapToFivePercent, bool isInitialFrame)
        {
            lock (_audioLock)
            {
                long now = Environment.TickCount;
                bool staleSlide = unchecked((uint)now - (uint)_lastSlideAdjustTicks) > 450;
                if (isInitialFrame || staleSlide)
                {
                    _liveSlideVolume = GetVolume();
                    _fallbackKeyAccumulator = 0.0;
                }
                _lastSlideAdjustTicks = now;

                _liveSlideVolume = Clamp01(_liveSlideVolume + deltaNormalized);
                double appliedTarget = snapToFivePercent ? QuantizeFivePercent(_liveSlideVolume) : _liveSlideVolume;
                _cachedVolume = appliedTarget;

                var ep = EnsureVolumeEndpoint(false);
                if (ep != null)
                {
                    Guid ctx = EmptyContext;
                    // Unmute automatically when raising volume (matches Windows taskbar volume slider)
                    if (deltaNormalized > 0.001)
                    {
                        bool muted;
                        if (ep.GetMute(out muted) == 0 && muted)
                        {
                            ep.SetMute(false, ref ctx);
                        }
                    }

                    if (ep.SetMasterVolumeLevelScalar((float)appliedTarget, ref ctx) != 0)
                    {
                        ep = EnsureVolumeEndpoint(true);
                        if (ep != null)
                        {
                            ep.SetMasterVolumeLevelScalar((float)appliedTarget, ref ctx);
                        }
                    }
                    return appliedTarget;
                }

                // Fallback when WASAPI endpoint is temporarily unavailable
                _fallbackKeyAccumulator += deltaNormalized;
                while (_fallbackKeyAccumulator >= 0.02)
                {
                    _fallbackKeyAccumulator -= 0.02;
                    SendSingleKey(NativeMethods.VK_VOLUME_UP, true);
                }
                while (_fallbackKeyAccumulator <= -0.02)
                {
                    _fallbackKeyAccumulator += 0.02;
                    SendSingleKey(NativeMethods.VK_VOLUME_DOWN, true);
                }
                return appliedTarget;
            }
        }

        /// <summary>
        /// Converts smooth normalized edge delta into high-resolution mouse wheel scroll steps
        /// (1200 wheel units per full edge traversal) so Vertical Scroll glides smoothly.
        /// </summary>
        public int ScrollVerticalByDelta(double deltaNormalized, bool isInitialFrame)
        {
            long now = Environment.TickCount;
            bool stale = unchecked((uint)now - (uint)_lastScrollTicks) > 450;
            if (isInitialFrame || stale)
            {
                _scrollWheelAccumulator = 0.0;
            }
            _lastScrollTicks = now;

            // Full edge height (~1.0) = 1200 wheel units (10 standard notches)
            _scrollWheelAccumulator += deltaNormalized * 1200.0;
            int wheelDelta = (int)Math.Truncate(_scrollWheelAccumulator);
            if (Math.Abs(wheelDelta) >= 12)
            {
                _scrollWheelAccumulator -= wheelDelta;
                SendMouseWheel(wheelDelta);
                return wheelDelta;
            }
            return 0;
        }

        private static void SendMouseWheel(int wheelDelta)
        {
            var inputs = new NativeMethods.INPUT[1];
            inputs[0].type = NativeMethods.INPUT_MOUSE;
            inputs[0].U.mi.dwFlags = NativeMethods.MOUSEEVENTF_WHEEL;
            inputs[0].U.mi.mouseData = unchecked((uint)wheelDelta);
            NativeMethods.SendInput(1, inputs, Marshal.SizeOf(typeof(NativeMethods.INPUT)));
        }

        public bool GetMuted()
        {
            lock (_audioLock)
            {
                var ep = EnsureVolumeEndpoint(false);
                if (ep != null)
                {
                    bool muted;
                    if (ep.GetMute(out muted) == 0)
                    {
                        return muted;
                    }
                }
                return false;
            }
        }

        public bool ToggleMute()
        {
            lock (_audioLock)
            {
                var ep = EnsureVolumeEndpoint(true);
                if (ep != null)
                {
                    bool muted;
                    if (ep.GetMute(out muted) == 0)
                    {
                        Guid ctx = EmptyContext;
                        ep.SetMute(!muted, ref ctx);
                        return !muted;
                    }
                }
                SendSingleKey(NativeMethods.VK_VOLUME_MUTE, true);
                return false;
            }
        }

        public string ExecuteCornerAction(CornerActionBinding binding, IMediaControlService mediaService)
        {
            if (binding == null) return string.Empty;

            switch (binding.ActionType)
            {
                case ShortcutActionType.MuteToggle:
                    bool nowMuted = ToggleMute();
                    return nowMuted ? "Audio Muted" : "Audio Unmuted";

                case ShortcutActionType.MediaPlayPause:
                    if (mediaService != null) mediaService.PlayPause();
                    return "Media Play / Pause";

                case ShortcutActionType.MediaNextTrack:
                    if (mediaService != null) mediaService.NextTrack();
                    return "Next Track";

                case ShortcutActionType.MediaPrevTrack:
                    if (mediaService != null) mediaService.PreviousTrack();
                    return "Previous Track";

                case ShortcutActionType.LockScreen:
                    NativeMethods.LockWorkStation();
                    return "Locking Workstation";

                case ShortcutActionType.ToggleDoNotDisturb:
                {
                    // Win+N on Windows 11 (Build >= 22000) opens Notification Center / Focus; Win+A on Windows 10
                    bool isWin11 = Environment.OSVersion.Version.Major >= 10 && Environment.OSVersion.Version.Build >= 22000;
                    SendKeyChord(new ushort[] { (ushort)NativeMethods.VK_LWIN, (ushort)(isWin11 ? 'N' : 'A') });
                    return "Notification / Focus Panel";
                }

                case ShortcutActionType.LaunchApp:
                    if (!string.IsNullOrWhiteSpace(binding.Argument))
                    {
                        string file;
                        string args;
                        SplitCommandAndArgs(binding.Argument, out file, out args);
                        LaunchProcessSafe(file, args, false);
                        return "Launched " + System.IO.Path.GetFileName(file);
                    }
                    return "No app configured";

                case ShortcutActionType.RunShellCommand:
                    if (!string.IsNullOrWhiteSpace(binding.Argument))
                    {
                        LaunchProcessSafe("powershell.exe", "-NoProfile -WindowStyle Hidden -Command \"" + binding.Argument.Replace("\"", "\\\"") + "\"", true);
                        return "Ran command";
                    }
                    return "No command configured";

                case ShortcutActionType.OpenUrlScheme:
                    if (!string.IsNullOrWhiteSpace(binding.Argument))
                    {
                        LaunchProcessSafe(binding.Argument.Trim(), string.Empty, false);
                        return "Opened URL";
                    }
                    return "No URL configured";

                case ShortcutActionType.SendKeyCombo:
                    if (!string.IsNullOrWhiteSpace(binding.Argument))
                    {
                        SendKeyComboString(binding.Argument);
                        return "Keys: " + binding.Argument;
                    }
                    return "No key combo configured";

                default:
                    return string.Empty;
            }
        }

        public static void SplitCommandAndArgs(string raw, out string fileName, out string arguments)
        {
            fileName = string.Empty;
            arguments = string.Empty;
            if (string.IsNullOrWhiteSpace(raw)) return;

            string trimmed = raw.Trim();
            if (trimmed.StartsWith("\""))
            {
                int close = trimmed.IndexOf('"', 1);
                if (close > 1)
                {
                    fileName = trimmed.Substring(1, close - 1).Trim();
                    arguments = close + 1 < trimmed.Length ? trimmed.Substring(close + 1).Trim() : string.Empty;
                    return;
                }
            }

            // Unquoted executable + optional args (e.g. "notepad.exe readme.txt")
            int exeIdx = trimmed.IndexOf(".exe ", StringComparison.OrdinalIgnoreCase);
            if (exeIdx >= 0)
            {
                fileName = trimmed.Substring(0, exeIdx + 4).Trim();
                arguments = trimmed.Substring(exeIdx + 5).Trim();
                return;
            }

            fileName = trimmed;
        }

        public static void SendSingleKey(ushort vk, bool extended)
        {
            var inputs = new NativeMethods.INPUT[2];
            uint extFlag = extended ? NativeMethods.KEYEVENTF_EXTENDEDKEY : 0;

            inputs[0].type = NativeMethods.INPUT_KEYBOARD;
            inputs[0].U.ki.wVk = vk;
            inputs[0].U.ki.dwFlags = extFlag;

            inputs[1].type = NativeMethods.INPUT_KEYBOARD;
            inputs[1].U.ki.wVk = vk;
            inputs[1].U.ki.dwFlags = extFlag | NativeMethods.KEYEVENTF_KEYUP;

            NativeMethods.SendInput(2, inputs, Marshal.SizeOf(typeof(NativeMethods.INPUT)));
        }

        public static void SendKeyComboString(string combo)
        {
            if (string.IsNullOrWhiteSpace(combo)) return;

            var parts = combo.Split(new[] { '+' }, StringSplitOptions.RemoveEmptyEntries);
            var keys = new List<ushort>();
            for (int i = 0; i < parts.Length; i++)
            {
                ushort vk = ParseVirtualKey(parts[i].Trim());
                if (vk != 0) keys.Add(vk);
            }
            if (keys.Count > 0)
            {
                SendKeyChord(keys.ToArray());
            }
        }

        private static void SendKeyChord(ushort[] keys)
        {
            if (keys == null || keys.Length == 0) return;
            var inputs = new NativeMethods.INPUT[keys.Length * 2];
            int idx = 0;

            for (int i = 0; i < keys.Length; i++)
            {
                inputs[idx].type = NativeMethods.INPUT_KEYBOARD;
                inputs[idx].U.ki.wVk = keys[i];
                inputs[idx].U.ki.dwFlags = IsExtendedVirtualKey(keys[i]) ? NativeMethods.KEYEVENTF_EXTENDEDKEY : 0;
                idx++;
            }
            for (int i = keys.Length - 1; i >= 0; i--)
            {
                uint ext = IsExtendedVirtualKey(keys[i]) ? NativeMethods.KEYEVENTF_EXTENDEDKEY : 0;
                inputs[idx].type = NativeMethods.INPUT_KEYBOARD;
                inputs[idx].U.ki.wVk = keys[i];
                inputs[idx].U.ki.dwFlags = ext | NativeMethods.KEYEVENTF_KEYUP;
                idx++;
            }

            NativeMethods.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(NativeMethods.INPUT)));
        }

        private static bool IsExtendedVirtualKey(ushort vk)
        {
            return vk == NativeMethods.VK_LWIN ||
                   vk == NativeMethods.VK_RWIN ||
                   vk == 0x25 || vk == 0x26 || vk == 0x27 || vk == 0x28 || // Arrows
                   vk == 0x2D || vk == 0x2E || // Insert / Delete
                   vk == 0x21 || vk == 0x22 || vk == 0x23 || vk == 0x24;   // PgUp/PgDn/End/Home
        }

        private static ushort ParseVirtualKey(string token)
        {
            string t = token.ToUpperInvariant();
            if (t == "CTRL" || t == "CONTROL") return (ushort)NativeMethods.VK_CONTROL;
            if (t == "ALT") return (ushort)NativeMethods.VK_MENU;
            if (t == "SHIFT") return (ushort)NativeMethods.VK_SHIFT;
            if (t == "WIN" || t == "LWIN") return (ushort)NativeMethods.VK_LWIN;
            if (t == "TAB") return 0x09;
            if (t == "ESC" || t == "ESCAPE") return 0x1B;
            if (t == "SPACE") return 0x20;
            if (t == "ENTER" || t == "RETURN") return 0x0D;
            if (t == "LEFT") return 0x25;
            if (t == "UP") return 0x26;
            if (t == "RIGHT") return 0x27;
            if (t == "DOWN") return 0x28;
            if (t == "HOME") return 0x24;
            if (t == "END") return 0x23;
            if (t == "PGUP" || t == "PAGEUP") return 0x21;
            if (t == "PGDN" || t == "PAGEDOWN") return 0x22;
            if (t == "INS" || t == "INSERT") return 0x2D;
            if (t == "DEL" || t == "DELETE") return 0x2E;
            if (t.StartsWith("F") && t.Length <= 3)
            {
                int fn;
                if (int.TryParse(t.Substring(1), out fn) && fn >= 1 && fn <= 24)
                {
                    return (ushort)(0x6F + fn);
                }
            }
            if (t.Length == 1)
            {
                char ch = t[0];
                if ((ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9'))
                {
                    return (ushort)ch;
                }
            }
            return 0;
        }

        private static void LaunchProcessSafe(string fileName, string arguments, bool hidden)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = fileName,
                    Arguments = arguments ?? string.Empty,
                    UseShellExecute = !hidden,
                    CreateNoWindow = hidden,
                    WindowStyle = hidden ? ProcessWindowStyle.Hidden : ProcessWindowStyle.Normal
                };
                Process.Start(psi);
            }
            catch { }
        }

        private IAudioEndpointVolume EnsureVolumeEndpoint(bool forceRefresh)
        {
            if (_disposed) return null;

            long now = Environment.TickCount;
            if (!forceRefresh && _endpointVolume != null && unchecked((uint)now - (uint)_lastEndpointVerifyTicks) < 650)
            {
                return _endpointVolume;
            }
            _lastEndpointVerifyTicks = now;

            try
            {
                var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
                try
                {
                    IMMDevice device;
                    // Query eConsole (0) first (Windows taskbar master volume device), fallback to eMultimedia (1)
                    if (enumerator.GetDefaultAudioEndpoint(0, 0, out device) != 0 || device == null)
                    {
                        enumerator.GetDefaultAudioEndpoint(0, 1, out device);
                    }

                    if (device != null)
                    {
                        try
                        {
                            string devId;
                            if (device.GetId(out devId) == 0 &&
                                _endpointVolume != null &&
                                !forceRefresh &&
                                string.Equals(devId, _activeEndpointId, StringComparison.OrdinalIgnoreCase))
                            {
                                return _endpointVolume;
                            }

                            if (_endpointVolume != null)
                            {
                                try { Marshal.ReleaseComObject(_endpointVolume); } catch { }
                                _endpointVolume = null;
                            }

                            Guid iid = IID_IAudioEndpointVolume;
                            object obj;
                            if (device.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out obj) == 0)
                            {
                                _endpointVolume = obj as IAudioEndpointVolume;
                                _activeEndpointId = devId ?? string.Empty;
                            }
                        }
                        finally
                        {
                            Marshal.ReleaseComObject(device);
                        }
                    }
                    else if (_endpointVolume != null)
                    {
                        try { Marshal.ReleaseComObject(_endpointVolume); } catch { }
                        _endpointVolume = null;
                        _activeEndpointId = string.Empty;
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(enumerator);
                }
            }
            catch
            {
                _endpointVolume = null;
                _activeEndpointId = string.Empty;
            }

            return _endpointVolume;
        }

        public static double QuantizeFivePercent(double value)
        {
            double clamped = Clamp01(value);
            return Math.Round(clamped * 20.0, MidpointRounding.AwayFromZero) / 20.0;
        }

        public static double Clamp01(double value)
        {
            if (value < 0.0) return 0.0;
            if (value > 1.0) return 1.0;
            return value;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            lock (_audioLock)
            {
                if (_endpointVolume != null)
                {
                    try { Marshal.ReleaseComObject(_endpointVolume); } catch { }
                    _endpointVolume = null;
                }
            }
        }
    }
}
