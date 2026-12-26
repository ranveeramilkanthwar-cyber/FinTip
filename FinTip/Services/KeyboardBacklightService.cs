using System;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading;
using FinTip.Input;
using Microsoft.Win32.SafeHandles;
using Windows.Devices.Enumeration;
using Windows.Devices.Lights;
using Windows.Foundation;

namespace FinTip.Services
{
    /// <summary>
    /// Controls keyboard backlight brightness via:
    /// 1) Lenovo / ITE Spectrum HID Feature Report (VID_048D, UP=0xFF89, U=0x0007, 960B) - works in user-mode
    /// 2) Windows 11 Dynamic Lighting (Windows.Devices.Lights.LampArray) when IsAvailable == true
    /// 3) Lenovo WMI (LENOVO_LIGHTING_METHOD) when accessible
    /// 4) Graceful virtual HUD fallback when hardware backlight is not exposed
    /// Uses a background coalescing worker thread so hardware writes never stall touchpad input.
    /// </summary>
    public sealed class KeyboardBacklightService : IDisposable
    {
        private enum BacklightBackend
        {
            Virtual = 0,
            IteSpectrumHid = 1,
            LampArray = 2,
            LenovoLightingWmi = 3
        }

        private const ushort VendorIte = 0x048D;
        private const ushort SpectrumUsagePage = 0xFF89;
        private const ushort SpectrumUsage = 0x0007;
        private const int SpectrumReportSize = 960;
        private const byte SpectrumReportId = 0x07;
        private const byte SpectrumGetBrightness = 0xCD;
        private const byte SpectrumSetBrightness = 0xCE;
        private const int SpectrumMaxStep = 9;

        private const uint DIGCF_PRESENT = 0x00000002;
        private const uint DIGCF_DEVICEINTERFACE = 0x00000010;
        private const uint GENERIC_READ = 0x80000000;
        private const uint GENERIC_WRITE = 0x40000000;
        private const uint FILE_SHARE_READ = 0x00000001;
        private const uint FILE_SHARE_WRITE = 0x00000002;
        private const uint OPEN_EXISTING = 3;

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVICE_INTERFACE_DATA
        {
            public uint cbSize;
            public Guid InterfaceClassGuid;
            public uint Flags;
            public IntPtr Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct HIDD_ATTRIBUTES
        {
            public int Size;
            public ushort VendorID;
            public ushort ProductID;
            public ushort VersionNumber;
        }

        [DllImport("hid.dll", SetLastError = true)]
        private static extern void HidD_GetHidGuid(out Guid hidGuid);

        [DllImport("hid.dll", SetLastError = true)]
        private static extern bool HidD_GetAttributes(SafeFileHandle hidDeviceObject, ref HIDD_ATTRIBUTES attributes);

        [DllImport("hid.dll", SetLastError = true)]
        private static extern bool HidD_GetPreparsedData(SafeFileHandle hidDeviceObject, out IntPtr preparsedData);

        [DllImport("hid.dll", SetLastError = true)]
        private static extern bool HidD_FreePreparsedData(IntPtr preparsedData);

        [DllImport("hid.dll", SetLastError = true)]
        private static extern int HidP_GetCaps(IntPtr preparsedData, out NativeMethods.HIDP_CAPS capabilities);

        [DllImport("hid.dll", SetLastError = true)]
        private static extern bool HidD_SetFeature(SafeFileHandle hidDeviceObject, byte[] reportBuffer, int reportBufferLength);

        [DllImport("hid.dll", SetLastError = true)]
        private static extern bool HidD_GetFeature(SafeFileHandle hidDeviceObject, byte[] reportBuffer, int reportBufferLength);

        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, uint flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInterfaces(IntPtr deviceInfoSet, IntPtr deviceInfoData, ref Guid interfaceClassGuid, uint memberIndex, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);

        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr deviceInfoSet, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData, IntPtr deviceInterfaceDetailData, uint deviceInterfaceDetailDataSize, out uint requiredSize, IntPtr deviceInfoData);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern SafeFileHandle CreateFile(string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

        private readonly object _sync = new object();
        private readonly AutoResetEvent _wakeWorker = new AutoResetEvent(false);
        private readonly Thread _workerThread;

        private volatile bool _disposed;
        private BacklightBackend _backend = BacklightBackend.Virtual;
        private string _spectrumDevicePath;
        private int _lastSentSpectrumStep = -1;
        private LampArray _lampArray;
        private double _level = 0.5;
        private double _pendingLevel = 0.5;
        private bool _hasPendingWrite;
        private bool _probeRequested = true;
        private long _lastWriteTicks;

        public bool IsHardwareSupported { get; private set; }
        public string BackendDescription { get; private set; }

        public KeyboardBacklightService()
        {
            IsHardwareSupported = false;
            BackendDescription = "Probing keyboard backlight...";

            _workerThread = new Thread(WorkerLoop)
            {
                IsBackground = true,
                Name = "FinTip-BacklightWorker"
            };
            _workerThread.Start();
            _wakeWorker.Set();
        }

        public void ProbeHardware()
        {
            lock (_sync)
            {
                _probeRequested = true;
            }
            _wakeWorker.Set();
        }

        public double GetLevel()
        {
            lock (_sync)
            {
                if (!_hasPendingWrite && (Environment.TickCount - _lastWriteTicks) > 250)
                {
                    if (_backend == BacklightBackend.IteSpectrumHid && !string.IsNullOrEmpty(_spectrumDevicePath))
                    {
                        double hw;
                        if (TryReadSpectrumLevel(_spectrumDevicePath, out hw))
                        {
                            _level = hw;
                        }
                    }
                    else if (_backend == BacklightBackend.LampArray && _lampArray != null)
                    {
                        try
                        {
                            _level = SystemControlService.Clamp01(_lampArray.BrightnessLevel);
                        }
                        catch { }
                    }
                }
                return _level;
            }
        }

        public double AdjustByDelta(double deltaNormalized, bool snapToFivePercent)
        {
            return AdjustByDelta(deltaNormalized, snapToFivePercent, false);
        }

        public double AdjustByDelta(double deltaNormalized, bool snapToFivePercent, bool isInitialFrame)
        {
            lock (_sync)
            {
                if (isInitialFrame && !_hasPendingWrite && (Environment.TickCount - _lastWriteTicks) > 250)
                {
                    if (_backend == BacklightBackend.IteSpectrumHid && !string.IsNullOrEmpty(_spectrumDevicePath))
                    {
                        double hw;
                        if (TryReadSpectrumLevel(_spectrumDevicePath, out hw))
                        {
                            _level = hw;
                        }
                    }
                    else if (_backend == BacklightBackend.LampArray && _lampArray != null)
                    {
                        try
                        {
                            _level = SystemControlService.Clamp01(_lampArray.BrightnessLevel);
                        }
                        catch { }
                    }
                }

                double next = SystemControlService.Clamp01(_level + deltaNormalized);
                if (snapToFivePercent)
                {
                    next = SystemControlService.QuantizeFivePercent(next);
                }
                _level = next;
                _pendingLevel = next;
                _hasPendingWrite = true;
            }
            _wakeWorker.Set();
            return _level;
        }

        public double SetLevel(double normalized, bool snapToFivePercent)
        {
            lock (_sync)
            {
                double next = SystemControlService.Clamp01(normalized);
                if (snapToFivePercent)
                {
                    next = SystemControlService.QuantizeFivePercent(next);
                }
                _level = next;
                _pendingLevel = next;
                _hasPendingWrite = true;
                _lastSentSpectrumStep = -1;
            }
            _wakeWorker.Set();
            return _level;
        }

        private void WorkerLoop()
        {
            while (!_disposed)
            {
                _wakeWorker.WaitOne(2000);
                if (_disposed) break;

                bool doProbe;
                bool doWrite;
                double targetLevel;

                lock (_sync)
                {
                    doProbe = _probeRequested;
                    _probeRequested = false;
                    doWrite = _hasPendingWrite;
                    targetLevel = _pendingLevel;
                    _hasPendingWrite = false;
                }

                if (doProbe)
                {
                    RunHardwareProbe();
                }

                if (doWrite)
                {
                    ApplyHardwareLevel(targetLevel);
                }
            }
        }

        private void RunHardwareProbe()
        {
            // 1. Lenovo / ITE Spectrum HID Feature Report (works in standard user mode even when Dynamic Lighting holds LampArray)
            string spectrumPath;
            ushort spectrumPid;
            double spectrumLevel;
            if (TryFindSpectrumHidDevice(out spectrumPath, out spectrumPid, out spectrumLevel))
            {
                lock (_sync)
                {
                    _spectrumDevicePath = spectrumPath;
                    _backend = BacklightBackend.IteSpectrumHid;
                    _lastSentSpectrumStep = (int)Math.Round(spectrumLevel * SpectrumMaxStep);
                    if (!_hasPendingWrite)
                    {
                        _level = spectrumLevel;
                    }
                }
                IsHardwareSupported = true;
                BackendDescription = string.Format("ITE Spectrum HID (VID_{0:X4} PID_{1:X4})", VendorIte, spectrumPid);
                return;
            }

            // 2. Windows 11 Dynamic Lighting (LampArray) - only when available for control
            try
            {
                string selector = LampArray.GetDeviceSelector();
                var devices = WaitWinRt(DeviceInformation.FindAllAsync(selector), 1500);
                if (devices != null && devices.Count > 0)
                {
                    LampArray chosen = null;
                    string chosenName = string.Empty;

                    for (int i = 0; i < devices.Count; i++)
                    {
                        var info = devices[i];
                        var la = WaitWinRt(LampArray.FromIdAsync(info.Id), 1500);
                        if (la == null || !la.IsConnected || !la.IsAvailable) continue;

                        if (chosen == null)
                        {
                            chosen = la;
                            chosenName = info.Name;
                        }
                        if (la.LampArrayKind == LampArrayKind.Keyboard)
                        {
                            chosen = la;
                            chosenName = info.Name;
                            break;
                        }
                    }

                    if (chosen != null)
                    {
                        double current = SystemControlService.Clamp01(chosen.BrightnessLevel);
                        lock (_sync)
                        {
                            _lampArray = chosen;
                            _backend = BacklightBackend.LampArray;
                            if (!_hasPendingWrite)
                            {
                                _level = current;
                            }
                        }
                        IsHardwareSupported = true;
                        BackendDescription = string.IsNullOrWhiteSpace(chosenName)
                            ? "Windows Dynamic Lighting (LampArray)"
                            : string.Format("Dynamic Lighting ({0})", chosenName);
                        return;
                    }
                }
            }
            catch { }

            // 3. Lenovo WMI Lighting Method (available when permitted / elevated)
            try
            {
                using (var searcher = new ManagementObjectSearcher("root\\wmi", "SELECT * FROM LENOVO_LIGHTING_METHOD"))
                {
                    foreach (ManagementObject obj in searcher.Get())
                    {
                        using (obj)
                        {
                            var inParams = obj.GetMethodParameters("Get_Lighting_Current_Status");
                            inParams["Lighting_ID"] = 0;
                            var outParams = obj.InvokeMethod("Get_Lighting_Current_Status", inParams, null);
                            if (outParams != null)
                            {
                                lock (_sync)
                                {
                                    _backend = BacklightBackend.LenovoLightingWmi;
                                }
                                IsHardwareSupported = true;
                                BackendDescription = "Lenovo WMI Keyboard Lighting";
                                return;
                            }
                        }
                    }
                }
            }
            catch { }

            lock (_sync)
            {
                _spectrumDevicePath = null;
                _lampArray = null;
                _backend = BacklightBackend.Virtual;
            }
            IsHardwareSupported = false;
            BackendDescription = "Unsupported (OEM EC/ACPI proprietary on this laptop)";
        }

        private static bool TryFindSpectrumHidDevice(out string foundPath, out ushort foundPid, out double currentLevel)
        {
            foundPath = null;
            foundPid = 0;
            currentLevel = 0.5;

            Guid hidGuid;
            HidD_GetHidGuid(out hidGuid);
            IntPtr infoSet = SetupDiGetClassDevs(ref hidGuid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
            if (infoSet == IntPtr.Zero || infoSet == new IntPtr(-1))
            {
                return false;
            }

            try
            {
                var ifData = new SP_DEVICE_INTERFACE_DATA();
                ifData.cbSize = (uint)Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DATA));

                for (uint idx = 0; SetupDiEnumDeviceInterfaces(infoSet, IntPtr.Zero, ref hidGuid, idx, ref ifData); idx++)
                {
                    uint requiredSize = 0;
                    SetupDiGetDeviceInterfaceDetail(infoSet, ref ifData, IntPtr.Zero, 0, out requiredSize, IntPtr.Zero);
                    if (requiredSize < 8) continue;

                    IntPtr detailBuf = Marshal.AllocHGlobal((int)requiredSize);
                    try
                    {
                        Marshal.WriteInt32(detailBuf, IntPtr.Size == 8 ? 8 : 6);
                        uint dummy;
                        if (!SetupDiGetDeviceInterfaceDetail(infoSet, ref ifData, detailBuf, requiredSize, out dummy, IntPtr.Zero))
                        {
                            continue;
                        }

                        string path = Marshal.PtrToStringUni(new IntPtr(detailBuf.ToInt64() + 4));
                        if (string.IsNullOrEmpty(path)) continue;

                        using (var handle = CreateFile(path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero))
                        {
                            if (handle == null || handle.IsInvalid) continue;

                            var attrs = new HIDD_ATTRIBUTES { Size = Marshal.SizeOf(typeof(HIDD_ATTRIBUTES)) };
                            if (!HidD_GetAttributes(handle, ref attrs) || attrs.VendorID != VendorIte)
                            {
                                continue;
                            }

                            IntPtr ppData;
                            if (!HidD_GetPreparsedData(handle, out ppData)) continue;
                            try
                            {
                                NativeMethods.HIDP_CAPS caps;
                                if (HidP_GetCaps(ppData, out caps) != NativeMethods.HIDP_STATUS_SUCCESS) continue;

                                if (caps.UsagePage == SpectrumUsagePage &&
                                    caps.Usage == SpectrumUsage &&
                                    caps.FeatureReportByteLength == SpectrumReportSize)
                                {
                                    double lvl;
                                    if (TryReadSpectrumLevelFromHandle(handle, out lvl))
                                    {
                                        foundPath = path;
                                        foundPid = attrs.ProductID;
                                        currentLevel = lvl;
                                        return true;
                                    }
                                }
                            }
                            finally
                            {
                                HidD_FreePreparsedData(ppData);
                            }
                        }
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(detailBuf);
                    }
                }
            }
            catch { }
            finally
            {
                SetupDiDestroyDeviceInfoList(infoSet);
            }

            return false;
        }

        private static bool TryReadSpectrumLevel(string devicePath, out double normalized)
        {
            normalized = 0.5;
            try
            {
                using (var handle = CreateFile(devicePath, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero))
                {
                    if (handle == null || handle.IsInvalid) return false;
                    return TryReadSpectrumLevelFromHandle(handle, out normalized);
                }
            }
            catch
            {
                return false;
            }
        }

        private static bool TryReadSpectrumLevelFromHandle(SafeFileHandle handle, out double normalized)
        {
            normalized = 0.5;
            byte[] req = new byte[SpectrumReportSize];
            req[0] = SpectrumReportId;
            req[1] = SpectrumGetBrightness;
            req[2] = 0x04;
            req[3] = 0x03;
            if (!HidD_SetFeature(handle, req, SpectrumReportSize)) return false;

            byte[] resp = new byte[SpectrumReportSize];
            resp[0] = SpectrumReportId;
            if (!HidD_GetFeature(handle, resp, SpectrumReportSize)) return false;
            if (resp[0] != SpectrumReportId || resp[1] != SpectrumGetBrightness) return false;

            int step = resp[4];
            if (step < 0) step = 0;
            if (step > SpectrumMaxStep) step = SpectrumMaxStep;
            normalized = step / (double)SpectrumMaxStep;
            return true;
        }

        private void ApplyHardwareLevel(double level)
        {
            double clamped = SystemControlService.Clamp01(level);
            BacklightBackend backend;
            string spectrumPath;
            int lastStep;
            LampArray la;

            lock (_sync)
            {
                backend = _backend;
                spectrumPath = _spectrumDevicePath;
                lastStep = _lastSentSpectrumStep;
                la = _lampArray;
            }

            if (backend == BacklightBackend.IteSpectrumHid && !string.IsNullOrEmpty(spectrumPath))
            {
                int step = (int)Math.Round(clamped * SpectrumMaxStep);
                if (step < 0) step = 0;
                if (step > SpectrumMaxStep) step = SpectrumMaxStep;

                if (step == lastStep) return;

                try
                {
                    using (var handle = CreateFile(spectrumPath, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero))
                    {
                        if (handle != null && !handle.IsInvalid)
                        {
                            byte[] req = new byte[SpectrumReportSize];
                            req[0] = SpectrumReportId;
                            req[1] = SpectrumSetBrightness;
                            req[2] = 0x05;
                            req[3] = 0x03;
                            req[4] = (byte)step;
                            if (HidD_SetFeature(handle, req, SpectrumReportSize))
                            {
                                lock (_sync)
                                {
                                    _lastSentSpectrumStep = step;
                                }
                                _lastWriteTicks = Environment.TickCount;
                                return;
                            }
                        }
                    }
                }
                catch { }

                lock (_sync)
                {
                    _probeRequested = true;
                }
            }
            else if (backend == BacklightBackend.LampArray && la != null)
            {
                try
                {
                    if (clamped > 0.001 && !la.IsEnabled)
                    {
                        la.IsEnabled = true;
                    }
                    la.BrightnessLevel = clamped;
                    _lastWriteTicks = Environment.TickCount;
                    return;
                }
                catch
                {
                    lock (_sync)
                    {
                        _lampArray = null;
                        _probeRequested = true;
                    }
                }
            }
            else if (backend == BacklightBackend.LenovoLightingWmi)
            {
                try
                {
                    using (var searcher = new ManagementObjectSearcher("root\\wmi", "SELECT * FROM LENOVO_LIGHTING_METHOD"))
                    {
                        foreach (ManagementObject obj in searcher.Get())
                        {
                            using (obj)
                            {
                                var inParams = obj.GetMethodParameters("Set_Lighting_Current_Status");
                                inParams["Lighting_ID"] = 0;
                                inParams["Current_State_Type"] = clamped > 0.01 ? 1 : 0;
                                inParams["Current_Brightness_Level"] = (int)Math.Round(clamped * 100.0);
                                obj.InvokeMethod("Set_Lighting_Current_Status", inParams, null);
                                _lastWriteTicks = Environment.TickCount;
                                break;
                            }
                        }
                    }
                }
                catch { }
            }
        }

        private static T WaitWinRt<T>(IAsyncOperation<T> op, int timeoutMs)
        {
            if (op == null) return default(T);
            using (var ev = new ManualResetEventSlim(false))
            {
                op.Completed = delegate { ev.Set(); };
                if (op.Status == AsyncStatus.Started)
                {
                    ev.Wait(timeoutMs);
                }
                return op.Status == AsyncStatus.Completed ? op.GetResults() : default(T);
            }
        }

        public void Dispose()
        {
            _disposed = true;
            _wakeWorker.Set();
            if (_workerThread != null && _workerThread.IsAlive)
            {
                _workerThread.Join(500);
            }
            _wakeWorker.Dispose();
        }
    }
}
