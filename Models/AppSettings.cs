using System;
using System.IO;
using System.Xml.Serialization;

namespace ThunderobotConsole.Models
{
    public class FanPoint
    {
        public int TempC { get; set; }
        public int DutyPct { get; set; }

        public FanPoint() { }
        public FanPoint(int tempC, int dutyPct)
        {
            TempC = tempC;
            DutyPct = dutyPct;
        }
    }

    public class AppSettings
    {
        public bool CustomFanEnabled { get; set; } = false;
        public int KeyboardBrightnessLevel { get; set; } = 2; // 0..4
        public uint KeyboardColorRgb { get; set; } = 0xE6F0FF; // Cool white
        public FanPoint[] CpuCurve { get; set; } = DefaultCpuCurve();
        public FanPoint[] GpuCurve { get; set; } = DefaultGpuCurve();

        public static FanPoint[] DefaultCpuCurve() => new[]
        {
            new FanPoint(40, 28),
            new FanPoint(55, 42),
            new FanPoint(70, 62),
            new FanPoint(82, 82),
            new FanPoint(92, 100)
        };

        public static FanPoint[] DefaultGpuCurve() => new[]
        {
            new FanPoint(40, 24),
            new FanPoint(55, 40),
            new FanPoint(68, 58),
            new FanPoint(78, 78),
            new FanPoint(86, 98)
        };

        public static int EvaluateDuty(int tempC, FanPoint[] curve)
        {
            if (curve == null || curve.Length == 0) return 50;
            if (tempC <= curve[0].TempC) return curve[0].DutyPct;
            if (tempC >= curve[curve.Length - 1].TempC) return curve[curve.Length - 1].DutyPct;

            for (int i = 0; i < curve.Length - 1; i++)
            {
                var a = curve[i];
                var b = curve[i + 1];
                if (tempC >= a.TempC && tempC <= b.TempC)
                {
                    if (b.TempC == a.TempC) return b.DutyPct;
                    double ratio = (double)(tempC - a.TempC) / (b.TempC - a.TempC);
                    return (int)Math.Round(a.DutyPct + ratio * (b.DutyPct - a.DutyPct));
                }
            }
            return curve[curve.Length - 1].DutyPct;
        }

        private static string SettingsPath
        {
            get
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "ThunderobotConsole");
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                return Path.Combine(dir, "settings.xml");
            }
        }

        public static AppSettings Load()
        {
            try
            {
                if (File.Exists(SettingsPath))
                {
                    var ser = new XmlSerializer(typeof(AppSettings));
                    using (var fs = File.OpenRead(SettingsPath))
                    {
                        var loaded = ser.Deserialize(fs) as AppSettings;
                        if (loaded != null && loaded.CpuCurve != null && loaded.CpuCurve.Length == 5
                            && loaded.GpuCurve != null && loaded.GpuCurve.Length == 5)
                            return loaded;
                    }
                }
            }
            catch { }
            return new AppSettings();
        }

        public void Save()
        {
            try
            {
                var ser = new XmlSerializer(typeof(AppSettings));
                using (var fs = File.Create(SettingsPath))
                {
                    ser.Serialize(fs, this);
                }
            }
            catch { }
        }
    }
}
