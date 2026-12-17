using System;
using System.Runtime.InteropServices;
using BrinkPad.Input;

namespace BrinkPad.Services
{
    /// <summary>
    /// Probes standard Windows HID LampArray (UsagePage 0x59 / Usage 0x01) for keyboard
    /// backlight hardware. Note: most Windows laptop keyboard backlights are controlled via
    /// proprietary OEM ACPI/EC drivers (Lenovo/Dell/HP/ASUS) with no universal user-mode OS API.
    /// When unavailable, BrinkPad degrades gracefully and keeps a smooth virtual/HUD level
    /// or allows remapping Top Edge to Volume/Brightness/Scroll/Media.
    /// </summary>
    public sealed class KeyboardBacklightService
    {
        private double _level = 0.5;

        public bool IsHardwareSupported { get; private set; }
        public string BackendDescription { get; private set; }

        public KeyboardBacklightService()
        {
            ProbeHardware();
        }

        public void ProbeHardware()
        {
            IsHardwareSupported = false;
            BackendDescription = "Unsupported (OEM EC/ACPI proprietary on this laptop)";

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
                            if (info.hid.usUsagePage == NativeMethods.HID_USAGE_PAGE_LIGHTING &&
                                info.hid.usUsage == NativeMethods.HID_USAGE_LIGHTING_LAMP_ARRAY)
                            {
                                IsHardwareSupported = true;
                                BackendDescription = string.Format("HID LampArray (VID_{0:X4} PID_{1:X4})", info.hid.dwVendorId, info.hid.dwProductId);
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

        public double GetLevel()
        {
            return _level;
        }

        public double AdjustByDelta(double deltaNormalized, bool snapToFivePercent)
        {
            double next = SystemControlService.Clamp01(_level + deltaNormalized);
            if (snapToFivePercent)
            {
                next = SystemControlService.QuantizeFivePercent(next);
            }
            _level = next;
            return _level;
        }

        public double SetLevel(double normalized, bool snapToFivePercent)
        {
            double next = SystemControlService.Clamp01(normalized);
            if (snapToFivePercent)
            {
                next = SystemControlService.QuantizeFivePercent(next);
            }
            _level = next;
            return _level;
        }
    }
}
