using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using ThunderobotConsole.Hardware;
using Forms = System.Windows.Forms;

namespace ThunderobotConsole
{
    public partial class App : Application
    {
        private const string MutexName = "Local\\ThunderobotPrecisionConsole_SingleInstance";
        private const string WakeEventName = "Local\\ThunderobotPrecisionConsole_Wake";

        private Mutex _mutex;
        private EventWaitHandle _wakeEvent;
        private Thread _wakeListenerThread;
        private volatile bool _exiting;

        private Forms.NotifyIcon _trayIcon;
        private Icon _currentIconHandle;
        private MainWindow _mainWindow;

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool DestroyIcon(IntPtr handle);

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            bool createdNew;
            _mutex = new Mutex(true, MutexName, out createdNew);
            if (!createdNew)
            {
                // Wake already-running instance and exit cleanly
                try
                {
                    using (var ev = EventWaitHandle.OpenExisting(WakeEventName))
                    {
                        ev.Set();
                    }
                }
                catch { }
                Shutdown(0);
                return;
            }

            _wakeEvent = new EventWaitHandle(false, EventResetMode.AutoReset, WakeEventName);
            _wakeListenerThread = new Thread(WakeLoop) { IsBackground = true };
            _wakeListenerThread.Start();

            bool startInTray = e.Args.Any(a =>
                a.Equals("/tray", StringComparison.OrdinalIgnoreCase) ||
                a.Equals("--tray", StringComparison.OrdinalIgnoreCase) ||
                a.Equals("/minimized", StringComparison.OrdinalIgnoreCase));

            _mainWindow = new MainWindow(this);
            SetupTrayIcon();
            UpdateTrayModeVisual(_mainWindow.CurrentMode);

            if (!startInTray)
            {
                ShowAndPositionWindow();
            }
        }

        private void WakeLoop()
        {
            while (!_exiting)
            {
                if (_wakeEvent.WaitOne(500) && !_exiting)
                {
                    Dispatcher.BeginInvoke(new Action(ShowAndPositionWindow));
                }
            }
        }

        private void SetupTrayIcon()
        {
            var menu = new Forms.ContextMenuStrip();
            menu.ShowImageMargin = false;

            var showItem = new Forms.ToolStripMenuItem("显示控制台");
            showItem.Font = new Font(showItem.Font, System.Drawing.FontStyle.Bold);
            showItem.Click += (s, a) => ShowAndPositionWindow();

            var officeItem = new Forms.ToolStripMenuItem("切换：办公模式");
            officeItem.Click += (s, a) => _mainWindow.ApplyPerformanceMode(PerformanceMode.Office);

            var gamingItem = new Forms.ToolStripMenuItem("切换：游戏模式");
            gamingItem.Click += (s, a) => _mainWindow.ApplyPerformanceMode(PerformanceMode.Gaming);

            var turboItem = new Forms.ToolStripMenuItem("切换：狂暴模式");
            turboItem.Click += (s, a) => _mainWindow.ApplyPerformanceMode(PerformanceMode.Turbo);

            var exitItem = new Forms.ToolStripMenuItem("离开");
            exitItem.Click += (s, a) => ExitApplication();

            menu.Items.Add(showItem);
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add(officeItem);
            menu.Items.Add(gamingItem);
            menu.Items.Add(turboItem);
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add(exitItem);

            _trayIcon = new Forms.NotifyIcon
            {
                Text = "Thunderobot Precision Console",
                ContextMenuStrip = menu,
                Visible = true
            };

            _trayIcon.MouseClick += (s, a) =>
            {
                if (a.Button == Forms.MouseButtons.Left)
                {
                    if (_mainWindow.IsVisible && _mainWindow.IsActive)
                        _mainWindow.Hide();
                    else
                        ShowAndPositionWindow();
                }
            };
        }

        public void UpdateTrayModeVisual(PerformanceMode mode)
        {
            if (_trayIcon == null) return;

            Color accent;
            string label;
            switch (mode)
            {
                case PerformanceMode.Office:
                    accent = Color.FromArgb(56, 189, 248);  // Sky
                    label = "办公";
                    break;
                case PerformanceMode.Gaming:
                    accent = Color.FromArgb(129, 140, 248); // Indigo
                    label = "游戏";
                    break;
                default:
                    accent = Color.FromArgb(245, 158, 11);  // Amber
                    label = "狂暴";
                    break;
            }

            var newIcon = CreateTrayIcon(accent);
            var oldIcon = _currentIconHandle;
            _currentIconHandle = newIcon;
            _trayIcon.Icon = newIcon;
            _trayIcon.Text = "Thunderobot Precision · " + label + "模式";

            if (oldIcon != null)
            {
                try { DestroyIcon(oldIcon.Handle); oldIcon.Dispose(); } catch { }
            }
        }

        private static Icon CreateTrayIcon(Color accent)
        {
            using (var bmp = new Bitmap(32, 32))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                using (var bgBrush = new SolidBrush(Color.FromArgb(20, 23, 29)))
                    g.FillEllipse(bgBrush, 2, 2, 28, 28);

                using (var ringPen = new Pen(accent, 3.2f))
                    g.DrawEllipse(ringPen, 4, 4, 24, 24);

                using (var coreBrush = new SolidBrush(accent))
                    g.FillEllipse(coreBrush, 12, 12, 8, 8);

                IntPtr hIcon = bmp.GetHicon();
                return Icon.FromHandle(hIcon);
            }
        }

        public void ShowAndPositionWindow()
        {
            if (_mainWindow == null) return;

            _mainWindow.PositionNearTray();
            _mainWindow.Show();
            _mainWindow.WindowState = WindowState.Normal;
            _mainWindow.Activate();
            _mainWindow.Topmost = true;
            _mainWindow.Topmost = false;
        }

        public void ExitApplication()
        {
            _exiting = true;
            try { _mainWindow?.PrepareForRealExit(); } catch { }
            try
            {
                if (_trayIcon != null)
                {
                    _trayIcon.Visible = false;
                    _trayIcon.Dispose();
                    _trayIcon = null;
                }
                if (_currentIconHandle != null)
                {
                    DestroyIcon(_currentIconHandle.Handle);
                    _currentIconHandle.Dispose();
                    _currentIconHandle = null;
                }
            }
            catch { }
            try { _wakeEvent?.Set(); _wakeEvent?.Dispose(); } catch { }
            try { _mutex?.ReleaseMutex(); _mutex?.Dispose(); } catch { }
            Shutdown(0);
        }
    }
}
