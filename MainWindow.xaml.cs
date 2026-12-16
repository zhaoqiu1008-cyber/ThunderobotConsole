using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using ThunderobotConsole.Hardware;
using ThunderobotConsole.Models;

namespace ThunderobotConsole
{
    public partial class MainWindow : Window
    {
        private readonly App _app;
        private readonly QuantaWmiClient _wmi;
        private readonly NvmlService _nvml;
        private readonly SystemTelemetryService _sys;
        private readonly AppSettings _settings;

        private readonly DispatcherTimer _pollTimer;
        private readonly DispatcherTimer _toastTimer;

        private readonly Queue<int> _cpuHistory = new Queue<int>();
        private readonly Queue<int> _gpuHistory = new Queue<int>();

        private bool _realExitRequested;
        private bool _isInitializingUi = true;
        private bool _editingGpuFan;
        private int _draggingIndex = -1;
        private int _lastAppliedCpuDuty = -1;
        private int _lastAppliedGpuDuty = -1;
        private bool _pollBusy;

        public PerformanceMode CurrentMode { get; private set; }

        public MainWindow(App app)
        {
            InitializeComponent();
            _app = app;

            _settings = AppSettings.Load();
            _wmi = new QuantaWmiClient();
            _nvml = new NvmlService();
            _sys = new SystemTelemetryService();

            CurrentMode = PowerPlanService.GetCurrentMode();

            KbBrightnessSlider.Value = Math.Max(0, Math.Min(4, _settings.KeyboardBrightnessLevel));
            KbBrightnessText.Text = (_settings.KeyboardBrightnessLevel * 25) + "%";
            _isInitializingUi = false;

            RenderModeButtons();
            RenderFanStateBadge();
            RenderFanTabButtons();

            // Re-enable saved custom fan curve on startup if user had it active
            if (_settings.CustomFanEnabled && _wmi.IsAvailable)
            {
                _wmi.SetCustomFanEnabled(true);
            }

            _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.6) };
            _toastTimer.Tick += (s, e) =>
            {
                ToastBar.Visibility = Visibility.Collapsed;
                _toastTimer.Stop();
            };

            _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            _pollTimer.Tick += async (s, e) => await PollHardwareAsync();
            _pollTimer.Start();

            Loaded += async (s, e) =>
            {
                await PollHardwareAsync();
                DrawFanCurve();
            };
        }

        public void PositionNearTray()
        {
            UpdateLayout();
            var wa = SystemParameters.WorkArea;
            double w = ActualWidth > 0 ? ActualWidth : Width;
            double h = ActualHeight > 0 ? ActualHeight : 380;
            Left = Math.Max(wa.Left + 8, wa.Right - w - 8);
            Top = Math.Max(wa.Top + 8, wa.Bottom - h - 8);
        }

        private async Task PollHardwareAsync()
        {
            if (_pollBusy) return;
            _pollBusy = true;

            try
            {
                var result = await Task.Run(() =>
                {
                    var ec = _wmi.ReadTelemetry();
                    var gpu = _nvml.Read();
                    var sys = _sys.Read();
                    var modeNow = PowerPlanService.GetCurrentMode();
                    return Tuple.Create(ec, gpu, sys, modeNow);
                });

                var ecData = result.Item1;
                var gpuData = result.Item2;
                var sysData = result.Item3;
                var activeMode = result.Item4;

                if (activeMode != CurrentMode)
                {
                    CurrentMode = activeMode;
                    RenderModeButtons();
                    _app.UpdateTrayModeVisual(CurrentMode);
                }

                int cpuTemp = ecData.Valid ? ecData.CpuTempC : 0;
                int gpuTemp = gpuData.Valid && gpuData.TempC > 0 ? gpuData.TempC : (ecData.Valid ? ecData.GpuTempC : 0);

                // Custom fan curve background regulation (runs even while window is hidden in tray!)
                if (_settings.CustomFanEnabled && ecData.Valid)
                {
                    int targetCpu = AppSettings.EvaluateDuty(cpuTemp, _settings.CpuCurve);
                    int targetGpu = AppSettings.EvaluateDuty(gpuTemp, _settings.GpuCurve);

                    if (Math.Abs(targetCpu - _lastAppliedCpuDuty) >= 2 || Math.Abs(targetGpu - _lastAppliedGpuDuty) >= 2)
                    {
                        _lastAppliedCpuDuty = targetCpu;
                        _lastAppliedGpuDuty = targetGpu;
                        await Task.Run(() => _wmi.SetCustomFanDuty(targetCpu, targetGpu));
                    }
                }

                // Update UI telemetry
                CpuTopologyText.Text = string.Format("{0} ({1}C)", sysData.CpuShortName, sysData.CoreCount);
                CpuClockText.Text = string.Format(CultureInfo.InvariantCulture, "{0:0.00} GHz", sysData.CpuFreqGhz);
                CpuTempText.Text = cpuTemp > 0 ? (cpuTemp + "°C") : "--°C";
                CpuTempText.Foreground = cpuTemp >= 85 ? BrushFromHex("#F87171") : BrushFromHex("#E8ECF2");
                CpuLoadText.Text = "LOAD " + sysData.CpuLoadPct + "%";
                CpuFanRpmText.Text = ecData.Valid ? string.Format("{0:N0} RPM", ecData.CpuFanRpm) : "WMI N/A";

                if (!string.IsNullOrEmpty(gpuData.Name))
                    GpuNameText.Text = gpuData.Name;
                GpuClockText.Text = gpuData.Valid ? string.Format(CultureInfo.InvariantCulture, "{0:0.00} GHz", gpuData.CoreClockGhz) : "-- GHz";
                GpuTempText.Text = gpuTemp > 0 ? (gpuTemp + "°C") : "--°C";
                GpuTempText.Foreground = gpuTemp >= 82 ? BrushFromHex("#F87171") : BrushFromHex("#E8ECF2");
                GpuLoadPowerText.Text = gpuData.Valid
                    ? string.Format(CultureInfo.InvariantCulture, "{0}% · {1:0}W", gpuData.LoadPct, gpuData.PowerWatts)
                    : "--";
                GpuFanRpmText.Text = ecData.Valid ? string.Format("{0:N0} RPM", ecData.GpuFanRpm) : "WMI N/A";

                FooterRamText.Text = sysData.RamSpeedMhz > 0
                    ? string.Format(CultureInfo.InvariantCulture, "RAM {0:0.0}/{1:0.0} GB ({2} MT/s)", sysData.RamUsedGb, sysData.RamTotalGb, sysData.RamSpeedMhz)
                    : string.Format(CultureInfo.InvariantCulture, "RAM {0:0.0}/{1:0.0} GB", sysData.RamUsedGb, sysData.RamTotalGb);
                FooterDiskText.Text = string.Format(CultureInfo.InvariantCulture, "C: {0:0.1} GB FREE", sysData.CDriveFreeGb);

                if (cpuTemp > 0) PushHistory(_cpuHistory, cpuTemp);
                if (gpuTemp > 0) PushHistory(_gpuHistory, gpuTemp);

                if (IsVisible)
                {
                    DrawSparkline(CpuSparkCanvas, _cpuHistory, ColorFromHex("#60A5FA"));
                    DrawSparkline(GpuSparkCanvas, _gpuHistory, ColorFromHex("#34D399"));
                }
            }
            catch { }
            finally
            {
                _pollBusy = false;
            }
        }

        private static void PushHistory(Queue<int> q, int val)
        {
            q.Enqueue(val);
            while (q.Count > 22) q.Dequeue();
        }

        private static void DrawSparkline(Canvas canvas, Queue<int> history, Color strokeColor)
        {
            canvas.Children.Clear();
            double w = canvas.ActualWidth > 10 ? canvas.ActualWidth : 196;
            double h = canvas.ActualHeight > 10 ? canvas.ActualHeight : 34;
            if (history.Count < 2) return;

            var vals = history.ToArray();
            double min = 35, max = 92;
            double step = w / (vals.Length - 1);

            var poly = new Polyline
            {
                Stroke = new SolidColorBrush(strokeColor),
                StrokeThickness = 1.6,
                StrokeLineJoin = PenLineJoin.Round
            };
            var fillPoly = new Polygon
            {
                Fill = new SolidColorBrush(Color.FromArgb(30, strokeColor.R, strokeColor.G, strokeColor.B))
            };

            fillPoly.Points.Add(new Point(0, h));
            for (int i = 0; i < vals.Length; i++)
            {
                double clamped = Math.Max(min, Math.Min(max, vals[i]));
                double x = i * step;
                double y = h - 3 - ((clamped - min) / (max - min)) * (h - 6);
                var pt = new Point(x, y);
                poly.Points.Add(pt);
                fillPoly.Points.Add(pt);
            }
            fillPoly.Points.Add(new Point(w, h));

            canvas.Children.Add(fillPoly);
            canvas.Children.Add(poly);
        }

        public void ApplyPerformanceMode(PerformanceMode mode)
        {
            CurrentMode = mode;
            RenderModeButtons();
            _app.UpdateTrayModeVisual(mode);

            Task.Run(() =>
            {
                PowerPlanService.SetPowerPlan(mode);
                _wmi.SetPowerMode(mode);
            });

            string label = mode == PerformanceMode.Office ? "办公" : (mode == PerformanceMode.Gaming ? "游戏" : "狂暴");
            ShowToast("POWER_MODE -> " + label + "模式已生效");
        }

        private void RenderModeButtons()
        {
            SetSegStyle(BtnModeOffice, CurrentMode == PerformanceMode.Office, "#38BDF8");
            SetSegStyle(BtnModeGaming, CurrentMode == PerformanceMode.Gaming, "#818CF8");
            SetSegStyle(BtnModeTurbo,  CurrentMode == PerformanceMode.Turbo,  "#F59E0B");

            string dotHex = CurrentMode == PerformanceMode.Office ? "#38BDF8"
                          : (CurrentMode == PerformanceMode.Gaming ? "#818CF8" : "#F59E0B");
            LiveDot.Fill = BrushFromHex(dotHex);
        }

        private static void SetSegStyle(Button btn, bool active, string activeHex)
        {
            btn.Background = active ? BrushFromHex("#202530") : Brushes.Transparent;
            btn.Foreground = active ? BrushFromHex(activeHex) : BrushFromHex("#7C8696");
        }

        private void BtnModeOffice_Click(object sender, RoutedEventArgs e) => ApplyPerformanceMode(PerformanceMode.Office);
        private void BtnModeGaming_Click(object sender, RoutedEventArgs e) => ApplyPerformanceMode(PerformanceMode.Gaming);
        private void BtnModeTurbo_Click(object sender, RoutedEventArgs e)  => ApplyPerformanceMode(PerformanceMode.Turbo);

        private void KbBrightnessSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_isInitializingUi) return;
            int lvl = (int)Math.Round(KbBrightnessSlider.Value);
            _settings.KeyboardBrightnessLevel = lvl;
            KbBrightnessText.Text = (lvl * 25) + "%";
            _settings.Save();

            uint rgb = _settings.KeyboardColorRgb;
            Task.Run(() => _wmi.SetKeyboardBrightness(lvl, rgb));
        }

        private void KbColor_Click(object sender, RoutedEventArgs e)
        {
            var btn = sender as Button;
            if (btn == null || btn.Tag == null) return;
            if (uint.TryParse(btn.Tag.ToString(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint rgb))
            {
                _settings.KeyboardColorRgb = rgb;
                if (_settings.KeyboardBrightnessLevel == 0)
                {
                    _settings.KeyboardBrightnessLevel = 2;
                    _isInitializingUi = true;
                    KbBrightnessSlider.Value = 2;
                    KbBrightnessText.Text = "50%";
                    _isInitializingUi = false;
                }
                _settings.Save();
                int lvl = _settings.KeyboardBrightnessLevel;
                Task.Run(() => _wmi.SetKeyboardBrightness(lvl, rgb));
                ShowToast("KEYBOARD_LED -> #" + btn.Tag.ToString());
            }
        }

        private void ToggleFanDrawer_Click(object sender, RoutedEventArgs e)
        {
            bool open = FanCurveDrawer.Visibility != Visibility.Visible;
            FanCurveDrawer.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            FanChevText.Text = open ? "▾" : "▸";
            if (open)
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    DrawFanCurve();
                    PositionNearTray();
                }), DispatcherPriority.Loaded);
            }
            else
            {
                Dispatcher.BeginInvoke(new Action(PositionNearTray), DispatcherPriority.Loaded);
            }
        }

        private void BtnToggleCustomFan_Click(object sender, RoutedEventArgs e)
        {
            _settings.CustomFanEnabled = !_settings.CustomFanEnabled;
            _settings.Save();
            _lastAppliedCpuDuty = -1;
            _lastAppliedGpuDuty = -1;

            bool enable = _settings.CustomFanEnabled;
            Task.Run(() => _wmi.SetCustomFanEnabled(enable));
            RenderFanStateBadge();
            ShowToast(enable ? "FAN_CTRL -> 自定义曲线已启用" : "FAN_CTRL -> 已交还主板 EC 自动控温");
        }

        private void RenderFanStateBadge()
        {
            FanStateBadge.Text = _settings.CustomFanEnabled ? "CUSTOM" : "AUTO";
            FanStateBadge.Foreground = BrushFromHex(_settings.CustomFanEnabled ? "#38BDF8" : "#8B95A5");
            BtnToggleCustomFan.Content = _settings.CustomFanEnabled ? "切回自动" : "切换自定义";
        }

        private void BtnTabCpuFan_Click(object sender, RoutedEventArgs e)
        {
            _editingGpuFan = false;
            RenderFanTabButtons();
            DrawFanCurve();
        }

        private void BtnTabGpuFan_Click(object sender, RoutedEventArgs e)
        {
            _editingGpuFan = true;
            RenderFanTabButtons();
            DrawFanCurve();
        }

        private void RenderFanTabButtons()
        {
            SetSegStyle(BtnTabCpuFan, !_editingGpuFan, "#38BDF8");
            SetSegStyle(BtnTabGpuFan, _editingGpuFan, "#34D399");
        }

        private FanPoint[] ActiveCurve => _editingGpuFan ? _settings.GpuCurve : _settings.CpuCurve;

        private void DrawFanCurve()
        {
            if (FanCurveDrawer.Visibility != Visibility.Visible) return;
            FanCurveCanvas.Children.Clear();

            double w = FanCurveCanvas.ActualWidth > 40 ? FanCurveCanvas.ActualWidth : 408;
            double h = FanCurveCanvas.ActualHeight > 40 ? FanCurveCanvas.ActualHeight : 124;
            double padL = 30, padR = 14, padT = 12, padB = 22;
            double pw = w - padL - padR;
            double ph = h - padT - padB;

            Color accent = ColorFromHex(_editingGpuFan ? "#34D399" : "#38BDF8");

            // Grid lines (20%, 60%, 100%)
            foreach (int pct in new[] { 20, 60, 100 })
            {
                double y = padT + (1.0 - pct / 100.0) * ph;
                var line = new Line
                {
                    X1 = padL, X2 = w - padR, Y1 = y, Y2 = y,
                    Stroke = BrushFromHex("#222732"),
                    StrokeThickness = 1,
                    StrokeDashArray = new DoubleCollection { 2, 3 }
                };
                FanCurveCanvas.Children.Add(line);

                var lbl = new TextBlock
                {
                    Text = pct.ToString(),
                    FontFamily = (FontFamily)FindResource("UiMono"),
                    FontSize = 11,
                    Foreground = BrushFromHex("#64748B")
                };
                Canvas.SetLeft(lbl, 2);
                Canvas.SetTop(lbl, y - 7);
                FanCurveCanvas.Children.Add(lbl);
            }

            var pts = ActiveCurve;
            var poly = new Polyline
            {
                Stroke = new SolidColorBrush(accent),
                StrokeThickness = 2,
                StrokeLineJoin = PenLineJoin.Round
            };
            var area = new Polygon
            {
                Fill = new SolidColorBrush(Color.FromArgb(30, accent.R, accent.G, accent.B))
            };

            double firstX = TempToX(pts[0].TempC, padL, pw);
            double lastX = TempToX(pts[pts.Length - 1].TempC, padL, pw);
            double baseY = padT + ph;
            area.Points.Add(new Point(firstX, baseY));

            for (int i = 0; i < pts.Length; i++)
            {
                double cx = TempToX(pts[i].TempC, padL, pw);
                double cy = DutyToY(pts[i].DutyPct, padT, ph);
                var pt = new Point(cx, cy);
                poly.Points.Add(pt);
                area.Points.Add(pt);
            }
            area.Points.Add(new Point(lastX, baseY));

            FanCurveCanvas.Children.Add(area);
            FanCurveCanvas.Children.Add(poly);

            for (int i = 0; i < pts.Length; i++)
            {
                int idx = i;
                double cx = TempToX(pts[i].TempC, padL, pw);
                double cy = DutyToY(pts[i].DutyPct, padT, ph);

                var tLbl = new TextBlock
                {
                    Text = pts[i].TempC + "°",
                    FontFamily = (FontFamily)FindResource("UiMono"),
                    FontSize = 11,
                    Foreground = BrushFromHex("#7C8696")
                };
                Canvas.SetLeft(tLbl, cx - 10);
                Canvas.SetTop(tLbl, h - 18);
                FanCurveCanvas.Children.Add(tLbl);

                var handle = new Ellipse
                {
                    Width = 12,
                    Height = 12,
                    Fill = new SolidColorBrush(accent),
                    Stroke = BrushFromHex("#111317"),
                    StrokeThickness = 2,
                    Cursor = Cursors.SizeNS,
                    Tag = idx
                };
                handle.MouseLeftButtonDown += (s, ev) =>
                {
                    _draggingIndex = idx;
                    FanCurveCanvas.CaptureMouse();
                    CurveReadoutText.Text = string.Format("{0}°C → {1}%", pts[idx].TempC, pts[idx].DutyPct);
                    ev.Handled = true;
                };
                Canvas.SetLeft(handle, cx - 6);
                Canvas.SetTop(handle, cy - 6);
                FanCurveCanvas.Children.Add(handle);
            }
        }

        private void FanCurveCanvas_MouseMove(object sender, MouseEventArgs e)
        {
            if (_draggingIndex < 0 || e.LeftButton != MouseButtonState.Pressed) return;
            double h = FanCurveCanvas.ActualHeight > 40 ? FanCurveCanvas.ActualHeight : 124;
            double padT = 12, padB = 22;
            double ph = h - padT - padB;
            double y = e.GetPosition(FanCurveCanvas).Y;
            int duty = (int)Math.Round((1.0 - (y - padT) / ph) * 100.0);
            duty = Math.Max(20, Math.Min(100, duty));

            ActiveCurve[_draggingIndex].DutyPct = duty;
            CurveReadoutText.Text = string.Format("{0}°C → {1}%", ActiveCurve[_draggingIndex].TempC, duty);
            DrawFanCurve();
        }

        private void FanCurveCanvas_MouseLeftButtonUp(object sender, MouseEventArgs e)
        {
            if (_draggingIndex >= 0)
            {
                _draggingIndex = -1;
                FanCurveCanvas.ReleaseMouseCapture();
            }
        }

        private void BtnResetCurve_Click(object sender, RoutedEventArgs e)
        {
            _settings.CpuCurve = AppSettings.DefaultCpuCurve();
            _settings.GpuCurve = AppSettings.DefaultGpuCurve();
            _settings.Save();
            _lastAppliedCpuDuty = -1;
            _lastAppliedGpuDuty = -1;
            DrawFanCurve();
            ShowToast("FAN_CURVE -> 已恢复默认阶梯曲线");
        }

        private void BtnApplyCurve_Click(object sender, RoutedEventArgs e)
        {
            _settings.CustomFanEnabled = true;
            _settings.Save();
            _lastAppliedCpuDuty = -1;
            _lastAppliedGpuDuty = -1;
            Task.Run(() => _wmi.SetCustomFanEnabled(true));
            RenderFanStateBadge();
            ShowToast("FAN_CURVE -> 已保存并启用实时 EC 温控");
        }

        private static double TempToX(int tempC, double padL, double pw) => padL + ((tempC - 30.0) / 70.0) * pw;
        private static double DutyToY(int dutyPct, double padT, double ph) => padT + (1.0 - dutyPct / 100.0) * ph;

        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left)
                DragMove();
        }

        private void HideToTrayBtn_Click(object sender, RoutedEventArgs e)
        {
            Hide();
        }

        private void Window_Closing(object sender, CancelEventArgs e)
        {
            if (!_realExitRequested)
            {
                // Pressing Alt+F4 or X always minimizes to tray instead of killing the process
                e.Cancel = true;
                Hide();
            }
        }

        public void PrepareForRealExit()
        {
            _realExitRequested = true;
            _pollTimer.Stop();
            _toastTimer.Stop();

            // Safety guarantee: hand fan control cleanly back to EC auto curve on exit
            if (_settings.CustomFanEnabled && _wmi.IsAvailable)
            {
                _wmi.SetCustomFanEnabled(false);
            }

            _nvml.Dispose();
            _sys.Dispose();
            Close();
        }

        private void ShowToast(string msg)
        {
            ToastText.Text = msg;
            ToastBar.Visibility = Visibility.Visible;
            _toastTimer.Stop();
            _toastTimer.Start();
        }

        private static Color ColorFromHex(string hex) => (Color)ColorConverter.ConvertFromString(hex);
        private static SolidColorBrush BrushFromHex(string hex) => new SolidColorBrush(ColorFromHex(hex));
    }
}
