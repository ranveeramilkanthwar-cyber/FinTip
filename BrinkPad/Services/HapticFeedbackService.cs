using System;
using System.IO;
using System.Media;
using System.Runtime.InteropServices;
using BrinkPad.Input;
using BrinkPad.Models;

namespace BrinkPad.Services
{
    /// <summary>
    /// Detects Windows Simple Haptics HID touchpads (UsagePage 0x0E / Usage 0x01)
    /// and computes haptic detent crossings (0/25/50/75/100% or every 5% snap).
    /// On non-haptic mechanical clickpads, degrades cleanly with optional ultra-subtle click audio.
    /// </summary>
    public sealed class HapticFeedbackService
    {
        private readonly byte[] _tickWavBytes;
        private int _lastDetentBucket = -1;

        public bool HardwareHapticsSupported { get; private set; }
        public string BackendDescription { get; private set; }

        public HapticFeedbackService()
        {
            _tickWavBytes = BuildSubtleClickWav();
            ProbeHardware();
        }

        public void ProbeHardware()
        {
            HardwareHapticsSupported = false;
            BackendDescription = "Mechanical clickpad (Visual/Audio detent fallback)";

            try
            {
                uint count = 0;
                uint itemSize = (uint)Marshal.SizeOf(typeof(NativeMethods.RAWINPUTDEVICELIST));
                NativeMethods.GetRawInputDeviceList(null, ref count, itemSize);
                if (count == 0) return;

                var list = new NativeMethods.RAWINPUTDEVICELIST[count];
                if (NativeMethods.GetRawInputDeviceList(list, ref count, itemSize) == unchecked((uint)-1))
                {
                    return;
                }

                uint infoSize = (uint)Marshal.SizeOf(typeof(NativeMethods.RID_DEVICE_INFO));
                for (int i = 0; i < list.Length; i++)
                {
                    if (list[i].dwType != NativeMethods.RIM_TYPEHID) continue;
                    IntPtr ptr = Marshal.AllocHGlobal((int)infoSize);
                    try
                    {
                        var info = new NativeMethods.RID_DEVICE_INFO { cbSize = infoSize };
                        Marshal.StructureToPtr(info, ptr, false);
                        uint queried = infoSize;
                        if (NativeMethods.GetRawInputDeviceInfo(list[i].hDevice, NativeMethods.RIDI_DEVICEINFO, ptr, ref queried) != unchecked((uint)-1))
                        {
                            info = (NativeMethods.RID_DEVICE_INFO)Marshal.PtrToStructure(ptr, typeof(NativeMethods.RID_DEVICE_INFO));
                            if (info.hid.usUsagePage == NativeMethods.HID_USAGE_PAGE_HAPTICS &&
                                info.hid.usUsage == NativeMethods.HID_USAGE_HAPTICS_SIMPLE)
                            {
                                HardwareHapticsSupported = true;
                                BackendDescription = string.Format("HID Simple Haptics (VID_{0:X4} PID_{1:X4})", info.hid.dwVendorId, info.hid.dwProductId);
                                return;
                            }
                        }
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(ptr);
                    }
                }
            }
            catch { }
        }

        public void ResetDetentTracking()
        {
            _lastDetentBucket = -1;
        }

        /// <summary>
        /// Evaluates whether normalizedLevel crossed a detent milestone; returns true if
        /// a detent fired (and triggers optional audio tick when enabled).
        /// </summary>
        public bool EvaluateDetent(double normalizedLevel, HapticDetentMode mode, bool enableAudioTickFallback)
        {
            if (mode == HapticDetentMode.Off) return false;

            int pct = (int)Math.Round(SystemControlService.Clamp01(normalizedLevel) * 100.0);
            int bucket;
            if (mode == HapticDetentMode.QuartersAndEnds)
            {
                if (pct <= 1) bucket = 0;
                else if (pct >= 99) bucket = 100;
                else if (Math.Abs(pct - 25) <= 2) bucket = 25;
                else if (Math.Abs(pct - 50) <= 2) bucket = 50;
                else if (Math.Abs(pct - 75) <= 2) bucket = 75;
                else return false;
            }
            else
            {
                bucket = (int)Math.Round(pct / 5.0) * 5;
            }

            if (bucket == _lastDetentBucket) return false;
            _lastDetentBucket = bucket;

            if (enableAudioTickFallback)
            {
                PlaySubtleTick();
            }
            return true;
        }

        private void PlaySubtleTick()
        {
            try
            {
                using (var ms = new MemoryStream(_tickWavBytes, false))
                using (var player = new SoundPlayer(ms))
                {
                    player.Play();
                }
            }
            catch { }
        }

        private static byte[] BuildSubtleClickWav()
        {
            // Synthesize a 12ms soft tactile 900Hz click in PCM 16-bit 22050Hz mono
            const int sampleRate = 22050;
            const int sampleCount = 260;
            int dataBytes = sampleCount * 2;

            using (var ms = new MemoryStream(44 + dataBytes))
            using (var bw = new BinaryWriter(ms))
            {
                bw.Write(new[] { 'R', 'I', 'F', 'F' });
                bw.Write(36 + dataBytes);
                bw.Write(new[] { 'W', 'A', 'V', 'E' });
                bw.Write(new[] { 'f', 'm', 't', ' ' });
                bw.Write(16);
                bw.Write((short)1);
                bw.Write((short)1);
                bw.Write(sampleRate);
                bw.Write(sampleRate * 2);
                bw.Write((short)2);
                bw.Write((short)16);
                bw.Write(new[] { 'd', 'a', 't', 'a' });
                bw.Write(dataBytes);

                for (int i = 0; i < sampleCount; i++)
                {
                    double env = Math.Exp(-i / 45.0);
                    double val = Math.Sin(2.0 * Math.PI * 900.0 * i / sampleRate) * env * 2800.0;
                    bw.Write((short)val);
                }
                return ms.ToArray();
            }
        }
    }
}
