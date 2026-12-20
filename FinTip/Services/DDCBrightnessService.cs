using System;
using System.Collections.Generic;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading;
using FinTip.Input;

namespace FinTip.Services
{
    public sealed class BrightnessUpdateResult
    {
        public double NormalizedLevel { get; set; }
        public string DisplayLabel { get; set; }
        public string BackendName { get; set; }
        public bool Supported { get; set; }
    }

    /// <summary>
    /// Controls display brightness seamlessly across:
    /// 1) Built-in laptop panels via WMI (WmiMonitorBrightness / WmiMonitorBrightnessMethods)
    /// 2) External monitors via DDC/CI (dxva2.dll VCP code 0x10 Luminance)
    /// Uses an async coalescing worker thread so slow DDC/I2C calls never stall touchpad input.
    /// </summary>
    public sealed class DDCBrightnessService : IDisposable
    {
        private const byte VcpCodeBrightness = 0x10;
        private const uint McCapsBrightness = 0x00000002;

        private sealed class MonitorTargetCache
        {
            public IntPtr HMonitor;
            public string DeviceName;
            public bool IsDdcSupported;
            public uint DdcMax;
            public double LastLevel;
            public bool IsInitialized;
        }

        private readonly object _sync = new object();
        private readonly Dictionary<IntPtr, MonitorTargetCache> _monitorCache = new Dictionary<IntPtr, MonitorTargetCache>();
        private readonly AutoResetEvent _wakeWorker = new AutoResetEvent(false);
        private readonly Thread _ddcWorkerThread;

        private volatile bool _disposed;
        private bool _hasPendingWrite;
        private IntPtr _pendingHMonitor;
        private double _pendingNormalizedLevel;
        private double _internalFallbackLevel = 0.7;
        private double _liveSlideLevel = 0.7;
        private IntPtr _liveSlideMonitor;
        private long _lastSlideAdjustTicks;
        private bool _wmiAvailable;

        public bool InternalBrightnessAvailable
        {
            get { return _wmiAvailable; }
        }

        public DDCBrightnessService()
        {
            _ddcWorkerThread = new Thread(DdcWorkerLoop)
            {
                IsBackground = true,
                Name = "FinTip-BrightnessWorker"
            };
            _ddcWorkerThread.Start();
        }

        public int ProbeExternalDdcMonitorCount()
        {
            int count = 0;
            try
            {
                var screens = System.Windows.Forms.Screen.AllScreens;
                for (int i = 0; i < screens.Length; i++)
                {
                    var b = screens[i].Bounds;
                    var pt = new NativeMethods.POINT { X = b.Left + b.Width / 2, Y = b.Top + b.Height / 2 };
                    IntPtr hMon = NativeMethods.MonitorFromPoint(pt, NativeMethods.MONITOR_DEFAULTTONEAREST);
                    var cache = GetOrProbeMonitor(hMon);
                    if (cache != null && cache.IsDdcSupported) count++;
                }
            }
            catch { }
            return count;
        }

        public BrightnessUpdateResult GetActiveDisplayInfo(bool followPointerMonitor)
        {
            IntPtr hMon = ResolveTargetMonitor(followPointerMonitor);
            var target = GetOrProbeMonitor(hMon);

            if (target != null && target.IsDdcSupported)
            {
                return new BrightnessUpdateResult
                {
                    NormalizedLevel = target.LastLevel,
                    DisplayLabel = target.DeviceName,
                    BackendName = "DDC/CI (VCP 0x10)",
                    Supported = true
                };
            }

            double wmiVal;
            if (TryReadWmiBrightness(out wmiVal))
            {
                _wmiAvailable = true;
                _internalFallbackLevel = wmiVal;
                return new BrightnessUpdateResult
                {
                    NormalizedLevel = wmiVal,
                    DisplayLabel = target != null ? target.DeviceName : "Built-in Display",
                    BackendName = "WMI Internal Panel",
                    Supported = true
                };
            }

            return new BrightnessUpdateResult
            {
                NormalizedLevel = _internalFallbackLevel,
                DisplayLabel = target != null ? target.DeviceName : "Display",
                BackendName = "Unavailable",
                Supported = false
            };
        }

        public BrightnessUpdateResult AdjustBrightnessByDelta(double deltaNormalized, bool followPointerMonitor, bool snapToFivePercent)
        {
            return AdjustBrightnessByDelta(deltaNormalized, followPointerMonitor, snapToFivePercent, false);
        }

        public BrightnessUpdateResult AdjustBrightnessByDelta(double deltaNormalized, bool followPointerMonitor, bool snapToFivePercent, bool isInitialFrame)
        {
            IntPtr hMon = ResolveTargetMonitor(followPointerMonitor);
            var target = TryGetCachedMonitor(hMon);

            long now = Environment.TickCount;
            bool stale = unchecked((uint)now - (uint)_lastSlideAdjustTicks) > 450;
            if (isInitialFrame || stale || hMon != _liveSlideMonitor)
            {
                _liveSlideMonitor = hMon;
                if (target != null && target.IsDdcSupported)
                {
                    _liveSlideLevel = target.LastLevel;
                }
                else
                {
                    _liveSlideLevel = _internalFallbackLevel;
                }
            }
            _lastSlideAdjustTicks = now;

            _liveSlideLevel = SystemControlService.Clamp01(_liveSlideLevel + deltaNormalized);
            double next = snapToFivePercent ? SystemControlService.QuantizeFivePercent(_liveSlideLevel) : _liveSlideLevel;
            return SetBrightnessFast(hMon, target, next);
        }

        public BrightnessUpdateResult SetBrightness(double normalizedLevel, bool followPointerMonitor)
        {
            double targetVal = SystemControlService.Clamp01(normalizedLevel);
            IntPtr hMon = ResolveTargetMonitor(followPointerMonitor);
            var target = GetOrProbeMonitor(hMon);
            return SetBrightnessFast(hMon, target, targetVal);
        }

        private BrightnessUpdateResult SetBrightnessFast(IntPtr hMon, MonitorTargetCache target, double targetVal)
        {
            if (target != null)
            {
                target.LastLevel = targetVal;
            }
            if (target == null || !target.IsDdcSupported)
            {
                _internalFallbackLevel = targetVal;
            }

            lock (_sync)
            {
                _pendingHMonitor = hMon;
                _pendingNormalizedLevel = targetVal;
                _hasPendingWrite = true;
            }
            _wakeWorker.Set();

            bool ddc = target != null && target.IsDdcSupported;
            return new BrightnessUpdateResult
            {
                NormalizedLevel = targetVal,
                DisplayLabel = target != null ? target.DeviceName : "Built-in Display",
                BackendName = ddc ? "DDC/CI (External)" : (_wmiAvailable ? "WMI (Internal)" : "Display HUD"),
                Supported = ddc || _wmiAvailable
            };
        }

        private MonitorTargetCache TryGetCachedMonitor(IntPtr hMon)
        {
            if (hMon == IntPtr.Zero) return null;
            lock (_sync)
            {
                MonitorTargetCache cached;
                if (_monitorCache.TryGetValue(hMon, out cached) && cached.IsInitialized)
                {
                    return cached;
                }
            }
            return null;
        }

        private IntPtr ResolveTargetMonitor(bool followPointerMonitor)
        {
            if (followPointerMonitor)
            {
                NativeMethods.POINT pt;
                if (NativeMethods.GetCursorPos(out pt))
                {
                    return NativeMethods.MonitorFromPoint(pt, NativeMethods.MONITOR_DEFAULTTONEAREST);
                }
            }
            var primary = System.Windows.Forms.Screen.PrimaryScreen;
            var center = new NativeMethods.POINT
            {
                X = primary.Bounds.Left + primary.Bounds.Width / 2,
                Y = primary.Bounds.Top + primary.Bounds.Height / 2
            };
            return NativeMethods.MonitorFromPoint(center, NativeMethods.MONITOR_DEFAULTTONEAREST);
        }

        private MonitorTargetCache GetOrProbeMonitor(IntPtr hMon)
        {
            if (hMon == IntPtr.Zero) return null;

            lock (_sync)
            {
                MonitorTargetCache cached;
                if (_monitorCache.TryGetValue(hMon, out cached) && cached.IsInitialized)
                {
                    return cached;
                }
            }

            var info = new NativeMethods.MONITORINFOEX { cbSize = Marshal.SizeOf(typeof(NativeMethods.MONITORINFOEX)) };
            string devName = "Display";
            if (NativeMethods.GetMonitorInfo(hMon, ref info) && !string.IsNullOrEmpty(info.szDevice))
            {
                devName = info.szDevice.Replace(@"\\.\", string.Empty);
            }

            var probed = new MonitorTargetCache
            {
                HMonitor = hMon,
                DeviceName = devName,
                IsInitialized = true,
                LastLevel = _internalFallbackLevel
            };

            uint count;
            if (NativeMethods.GetNumberOfPhysicalMonitorsFromHMONITOR(hMon, out count) && count > 0)
            {
                var physicals = new NativeMethods.PHYSICAL_MONITOR[count];
                if (NativeMethods.GetPhysicalMonitorsFromHMONITOR(hMon, count, physicals))
                {
                    try
                    {
                        for (int i = 0; i < physicals.Length; i++)
                        {
                            uint caps;
                            uint temps;
                            NativeMethods.GetMonitorCapabilities(physicals[i].hPhysicalMonitor, out caps, out temps);

                            uint vct;
                            uint cur;
                            uint max;
                            if (((caps & McCapsBrightness) != 0 || caps == 0) &&
                                NativeMethods.GetVCPFeatureAndVCPFeatureReply(physicals[i].hPhysicalMonitor, VcpCodeBrightness, out vct, out cur, out max) &&
                                max > 0)
                            {
                                probed.IsDdcSupported = true;
                                probed.DdcMax = max;
                                probed.LastLevel = SystemControlService.Clamp01((double)cur / (double)max);
                                if (!string.IsNullOrWhiteSpace(physicals[i].szPhysicalMonitorDescription))
                                {
                                    probed.DeviceName = physicals[i].szPhysicalMonitorDescription.Trim();
                                }
                                break;
                            }
                        }
                    }
                    finally
                    {
                        NativeMethods.DestroyPhysicalMonitors(count, physicals);
                    }
                }
            }

            lock (_sync)
            {
                _monitorCache[hMon] = probed;
            }
            return probed;
        }

        private void DdcWorkerLoop()
        {
            // Pre-warm WMI and primary monitor DDC probe off the UI thread
            try
            {
                double wmiVal;
                if (TryReadWmiBrightness(out wmiVal))
                {
                    _wmiAvailable = true;
                    _internalFallbackLevel = wmiVal;
                }
                IntPtr primaryMon = ResolveTargetMonitor(false);
                if (primaryMon != IntPtr.Zero)
                {
                    GetOrProbeMonitor(primaryMon);
                }
            }
            catch { }

            long lastWmiPollTicks = Environment.TickCount;

            while (!_disposed)
            {
                _wakeWorker.WaitOne(200);
                if (_disposed) break;

                IntPtr hMon;
                double level;
                bool hasWrite;
                lock (_sync)
                {
                    hasWrite = _hasPendingWrite;
                    hMon = _pendingHMonitor;
                    level = _pendingNormalizedLevel;
                    _hasPendingWrite = false;
                }

                if (!hasWrite)
                {
                    // Refresh WMI brightness gently while idle so external hotkeys stay in sync
                    long now = Environment.TickCount;
                    if (_wmiAvailable &&
                        unchecked((uint)now - (uint)lastWmiPollTicks) > 2500 &&
                        unchecked((uint)now - (uint)_lastSlideAdjustTicks) > 1200)
                    {
                        lastWmiPollTicks = now;
                        double wmiVal;
                        if (TryReadWmiBrightness(out wmiVal))
                        {
                            _internalFallbackLevel = wmiVal;
                        }
                    }
                    continue;
                }

                var target = GetOrProbeMonitor(hMon);
                if (target != null && target.IsDdcSupported)
                {
                    ApplyDdcBrightness(hMon, level, target.DdcMax);
                    // Pace I2C DDC writes cleanly to ~20 Hz so monitor firmware doesn't queue lag
                    Thread.Sleep(45);
                }
                else
                {
                    ApplyWmiBrightness(level);
                    Thread.Sleep(15);
                }
            }
        }

        private static void ApplyDdcBrightness(IntPtr hMon, double normalized, uint maxHint)
        {
            uint count;
            if (!NativeMethods.GetNumberOfPhysicalMonitorsFromHMONITOR(hMon, out count) || count == 0) return;
            var physicals = new NativeMethods.PHYSICAL_MONITOR[count];
            if (!NativeMethods.GetPhysicalMonitorsFromHMONITOR(hMon, count, physicals)) return;

            try
            {
                uint max = maxHint > 0 ? maxHint : 100;
                uint vcpVal = (uint)Math.Round(SystemControlService.Clamp01(normalized) * max);
                for (int i = 0; i < physicals.Length; i++)
                {
                    NativeMethods.SetVCPFeature(physicals[i].hPhysicalMonitor, VcpCodeBrightness, vcpVal);
                }
            }
            finally
            {
                NativeMethods.DestroyPhysicalMonitors(count, physicals);
            }
        }

        private static bool TryReadWmiBrightness(out double normalized)
        {
            normalized = 0.7;
            try
            {
                var scope = new ManagementScope(@"root\wmi");
                using (var searcher = new ManagementObjectSearcher(scope, new SelectQuery("WmiMonitorBrightness")))
                using (var results = searcher.Get())
                {
                    foreach (ManagementObject obj in results)
                    {
                        byte cur = Convert.ToByte(obj["CurrentBrightness"]);
                        normalized = SystemControlService.Clamp01(cur / 100.0);
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        private bool ApplyWmiBrightness(double normalized)
        {
            try
            {
                byte pct = (byte)Math.Round(SystemControlService.Clamp01(normalized) * 100.0);
                var scope = new ManagementScope(@"root\wmi");
                using (var searcher = new ManagementObjectSearcher(scope, new SelectQuery("WmiMonitorBrightnessMethods")))
                using (var results = searcher.Get())
                {
                    foreach (ManagementObject obj in results)
                    {
                        obj.InvokeMethod("WmiSetBrightness", new object[] { (uint)0, pct });
                        _wmiAvailable = true;
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _wakeWorker.Set();
            try { _ddcWorkerThread.Join(300); } catch { }
            _wakeWorker.Dispose();
        }
    }
}
