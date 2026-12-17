using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace BrinkPad.UI
{
    public sealed class TrayIconManager : IDisposable
    {
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        private readonly NotifyIcon _notifyIcon;
        private readonly Icon _trayIcon;
        private readonly Action _onPrimaryClick;
        private readonly Action _onOpenSettings;
        private readonly Action _onTogglePause;
        private readonly Action _onQuit;

        private ToolStripMenuItem _pauseMenuItem;
        private bool _disposed;

        public TrayIconManager(Action onPrimaryClick, Action onOpenSettings, Action onTogglePause, Action onQuit)
        {
            _onPrimaryClick = onPrimaryClick;
            _onOpenSettings = onOpenSettings;
            _onTogglePause = onTogglePause;
            _onQuit = onQuit;

            _trayIcon = CreatePadGlyphIcon();

            var menu = new ContextMenuStrip();
            menu.Items.Add("Quick Controls", null, delegate { if (_onPrimaryClick != null) _onPrimaryClick(); });
            menu.Items.Add("Open Settings...", null, delegate { if (_onOpenSettings != null) _onOpenSettings(); });
            _pauseMenuItem = new ToolStripMenuItem("Pause Gestures", null, delegate { if (_onTogglePause != null) _onTogglePause(); });
            menu.Items.Add(_pauseMenuItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Quit BrinkPad", null, delegate { if (_onQuit != null) _onQuit(); });

            _notifyIcon = new NotifyIcon
            {
                Icon = _trayIcon,
                Text = "BrinkPad — Precision Touchpad Edge Controls",
                Visible = true,
                ContextMenuStrip = menu
            };

            _notifyIcon.MouseClick += delegate(object s, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left && _onPrimaryClick != null)
                {
                    _onPrimaryClick();
                }
            };
        }

        public void UpdateStatus(bool paused, string tooltipSuffix)
        {
            if (_disposed) return;
            _pauseMenuItem.Text = paused ? "Resume Gestures" : "Pause Gestures";
            string text = "BrinkPad — " + (string.IsNullOrEmpty(tooltipSuffix) ? "Active" : tooltipSuffix);
            _notifyIcon.Text = text.Length > 63 ? text.Substring(0, 63) : text;
        }

        private static Icon CreatePadGlyphIcon()
        {
            using (var bmp = new Bitmap(32, 32))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                using (var bgBrush = new SolidBrush(Color.FromArgb(255, 17, 24, 39)))
                using (var borderPen = new Pen(Color.FromArgb(255, 56, 189, 248), 2.5f))
                using (var glowPen = new Pen(Color.FromArgb(255, 14, 165, 233), 3.0f))
                {
                    g.FillRectangle(bgBrush, 3, 5, 26, 22);
                    g.DrawRectangle(borderPen, 3, 5, 26, 22);
                    // Glowing edge bars inside icon
                    g.DrawLine(glowPen, 25, 9, 25, 23);
                    g.DrawLine(glowPen, 7, 9, 7, 19);
                    g.DrawLine(glowPen, 10, 23, 22, 23);
                }

                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    return (Icon)Icon.FromHandle(hIcon).Clone();
                }
                finally
                {
                    DestroyIcon(hIcon);
                }
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            if (_trayIcon != null) _trayIcon.Dispose();
        }
    }
}
