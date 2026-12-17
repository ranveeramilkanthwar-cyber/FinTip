using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace BrinkPad.Input
{
    /// <summary>
    /// Freezes cursor movement (and optionally hides the system cursor) while an edge slide
    /// is active using a low-level WH_MOUSE_LL hook with automatic timeout/Escape failsafe.
    /// </summary>
    public sealed class PointerHoldController : IDisposable
    {
        private const long SafetyTimeoutMs = 450;

        private readonly NativeMethods.LowLevelMouseProc _hookProc;
        private IntPtr _hookHandle;
        private volatile bool _isHolding;
        private volatile bool _cursorVisuallyHidden;
        private long _lastHeartbeatTicks;
        private bool _disposed;

        public bool IsHolding
        {
            get { return _isHolding; }
        }

        public PointerHoldController()
        {
            _hookProc = HookCallback;
        }

        public void InstallHook()
        {
            if (_disposed || _hookHandle != IntPtr.Zero) return;
            using (var curProcess = Process.GetCurrentProcess())
            using (var curModule = curProcess.MainModule)
            {
                IntPtr hMod = NativeMethods.GetModuleHandle(curModule != null ? curModule.ModuleName : null);
                _hookHandle = NativeMethods.SetWindowsHookEx(NativeMethods.WH_MOUSE_LL, _hookProc, hMod, 0);
            }
        }

        public void BeginHold(bool visuallyHideCursor)
        {
            if (_disposed) return;
            if (_hookHandle == IntPtr.Zero) InstallHook();

            _lastHeartbeatTicks = Environment.TickCount;
            _isHolding = true;

            if (visuallyHideCursor && !_cursorVisuallyHidden)
            {
                ApplyBlankSystemCursors();
            }
        }

        public void Heartbeat()
        {
            if (_isHolding)
            {
                _lastHeartbeatTicks = Environment.TickCount;
            }
        }

        public void ReleaseHold()
        {
            _isHolding = false;
            if (_cursorVisuallyHidden)
            {
                RestoreSystemCursors();
            }
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && _isHolding)
            {
                // Failsafe 1: Escape key immediately releases pointer hold
                if ((NativeMethods.GetAsyncKeyState(NativeMethods.VK_ESCAPE) & 0x8000) != 0)
                {
                    _isHolding = false;
                    if (_cursorVisuallyHidden) RestoreSystemCursors();
                    return NativeMethods.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
                }

                // Failsafe 2: Auto-release if touchpad heartbeat stops (sleep, focus loss, driver glitch)
                long elapsed = unchecked((uint)Environment.TickCount - (uint)_lastHeartbeatTicks);
                if (elapsed > SafetyTimeoutMs)
                {
                    _isHolding = false;
                    if (_cursorVisuallyHidden) RestoreSystemCursors();
                    return NativeMethods.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
                }

                int msg = wParam.ToInt32();
                if (msg == NativeMethods.WM_MOUSEMOVE)
                {
                    var hookStruct = (NativeMethods.MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(NativeMethods.MSLLHOOKSTRUCT));
                    if ((hookStruct.flags & NativeMethods.LLMHF_INJECTED) == 0)
                    {
                        return (IntPtr)1;
                    }
                }
            }
            return NativeMethods.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        private void ApplyBlankSystemCursors()
        {
            try
            {
                var andMask = new byte[128];
                for (int i = 0; i < andMask.Length; i++) andMask[i] = 0xFF;
                var xorMask = new byte[128];

                uint[] ids = { NativeMethods.OCR_NORMAL, NativeMethods.OCR_IBEAM, NativeMethods.OCR_HAND };
                for (int i = 0; i < ids.Length; i++)
                {
                    IntPtr blank = NativeMethods.CreateCursor(IntPtr.Zero, 0, 0, 32, 32, andMask, xorMask);
                    if (blank != IntPtr.Zero)
                    {
                        NativeMethods.SetSystemCursor(blank, ids[i]);
                    }
                }
                _cursorVisuallyHidden = true;
            }
            catch
            {
                _cursorVisuallyHidden = false;
            }
        }

        public void RestoreSystemCursors()
        {
            _cursorVisuallyHidden = false;
            try
            {
                NativeMethods.SystemParametersInfo(NativeMethods.SPI_SETCURSORS, 0, IntPtr.Zero, 0);
            }
            catch { }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            ReleaseHold();

            if (_hookHandle != IntPtr.Zero)
            {
                NativeMethods.UnhookWindowsHookEx(_hookHandle);
                _hookHandle = IntPtr.Zero;
            }
        }
    }
}
