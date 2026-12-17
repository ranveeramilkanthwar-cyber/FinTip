using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using BrinkPad.Models;

namespace BrinkPad.Input
{
    public interface IModifierStateProvider
    {
        bool IsModifierSatisfied(RequiredModifierMode mode);
    }

    public sealed class ForegroundAppInfo
    {
        public string ProcessName { get; set; }
        public string WindowClass { get; set; }
        public bool IsFullscreen { get; set; }
        public IntPtr WindowHandle { get; set; }
    }

    public sealed class ModifierAndAppMonitor : IModifierStateProvider, IDisposable
    {
        private readonly NativeMethods.WinEventDelegate _winEventDelegate;
        private IntPtr _winEventHook;
        private bool _disposed;

        public event EventHandler<ForegroundAppInfo> ForegroundAppChanged;

        public ModifierAndAppMonitor()
        {
            _winEventDelegate = OnWinEvent;
        }

        public void Start()
        {
            if (_disposed || _winEventHook != IntPtr.Zero) return;
            _winEventHook = NativeMethods.SetWinEventHook(
                NativeMethods.EVENT_SYSTEM_FOREGROUND,
                NativeMethods.EVENT_SYSTEM_FOREGROUND,
                IntPtr.Zero,
                _winEventDelegate,
                0,
                0,
                NativeMethods.WINEVENT_OUTOFCONTEXT);
        }

        public bool IsModifierSatisfied(RequiredModifierMode mode)
        {
            if (mode == RequiredModifierMode.None) return true;

            bool ctrl = (NativeMethods.GetAsyncKeyState(NativeMethods.VK_CONTROL) & 0x8000) != 0;
            bool alt = (NativeMethods.GetAsyncKeyState(NativeMethods.VK_MENU) & 0x8000) != 0;
            bool shift = (NativeMethods.GetAsyncKeyState(NativeMethods.VK_SHIFT) & 0x8000) != 0;
            bool win = ((NativeMethods.GetAsyncKeyState(NativeMethods.VK_LWIN) & 0x8000) != 0) ||
                       ((NativeMethods.GetAsyncKeyState(NativeMethods.VK_RWIN) & 0x8000) != 0);

            switch (mode)
            {
                case RequiredModifierMode.CtrlOrAlt: return ctrl || alt;
                case RequiredModifierMode.CtrlOnly: return ctrl;
                case RequiredModifierMode.AltOnly: return alt;
                case RequiredModifierMode.ShiftOnly: return shift;
                case RequiredModifierMode.WinOnly: return win;
                default: return true;
            }
        }

        public static ForegroundAppInfo GetCurrentForegroundApp()
        {
            var info = new ForegroundAppInfo
            {
                ProcessName = string.Empty,
                WindowClass = string.Empty,
                IsFullscreen = false,
                WindowHandle = IntPtr.Zero
            };

            IntPtr hwnd = NativeMethods.GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return info;

            info.WindowHandle = hwnd;
            var cls = new StringBuilder(128);
            NativeMethods.GetClassName(hwnd, cls, cls.Capacity);
            info.WindowClass = cls.ToString();

            uint pid;
            NativeMethods.GetWindowThreadProcessId(hwnd, out pid);
            if (pid != 0)
            {
                IntPtr hProc = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                if (hProc != IntPtr.Zero)
                {
                    try
                    {
                        var pathBuf = new StringBuilder(512);
                        uint size = (uint)pathBuf.Capacity;
                        if (NativeMethods.QueryFullProcessImageName(hProc, 0, pathBuf, ref size))
                        {
                            info.ProcessName = Path.GetFileNameWithoutExtension(pathBuf.ToString()).ToLowerInvariant();
                        }
                    }
                    finally
                    {
                        NativeMethods.CloseHandle(hProc);
                    }
                }
            }

            info.IsFullscreen = DetectFullscreen(hwnd, info.WindowClass);
            return info;
        }

        public static bool IsCurrentProcessElevated()
        {
            try
            {
                using (var id = WindowsIdentity.GetCurrent())
                {
                    var principal = new WindowsPrincipal(id);
                    return principal.IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch
            {
                return false;
            }
        }

        private static bool DetectFullscreen(IntPtr hwnd, string windowClass)
        {
            // Never treat desktop shell as fullscreen app
            if (string.Equals(windowClass, "Progman", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(windowClass, "WorkerW", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(windowClass, "Shell_TrayWnd", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            NativeMethods.QUERY_USER_NOTIFICATION_STATE quns;
            if (NativeMethods.SHQueryUserNotificationState(out quns) == 0)
            {
                if (quns == NativeMethods.QUERY_USER_NOTIFICATION_STATE.QUNS_RUNNING_D3D_FULL_SCREEN ||
                    quns == NativeMethods.QUERY_USER_NOTIFICATION_STATE.QUNS_PRESENTATION_MODE)
                {
                    return true;
                }
            }

            NativeMethods.RECT rect;
            if (!NativeMethods.GetWindowRect(hwnd, out rect)) return false;

            var pt = new NativeMethods.POINT
            {
                X = (rect.Left + rect.Right) / 2,
                Y = (rect.Top + rect.Bottom) / 2
            };
            IntPtr hMon = NativeMethods.MonitorFromPoint(pt, NativeMethods.MONITOR_DEFAULTTONEAREST);
            if (hMon == IntPtr.Zero) return false;

            var mi = new NativeMethods.MONITORINFOEX { cbSize = Marshal.SizeOf(typeof(NativeMethods.MONITORINFOEX)) };
            if (!NativeMethods.GetMonitorInfo(hMon, ref mi)) return false;

            return rect.Left <= mi.rcMonitor.Left &&
                   rect.Top <= mi.rcMonitor.Top &&
                   rect.Right >= mi.rcMonitor.Right &&
                   rect.Bottom >= mi.rcMonitor.Bottom;
        }

        private void OnWinEvent(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
        {
            var handler = ForegroundAppChanged;
            if (handler != null)
            {
                handler(this, GetCurrentForegroundApp());
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_winEventHook != IntPtr.Zero)
            {
                NativeMethods.UnhookWinEvent(_winEventHook);
                _winEventHook = IntPtr.Zero;
            }
        }
    }
}
