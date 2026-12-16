using System;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;

namespace ThunderobotConsole.Hardware
{
    public struct SystemMetrics
    {
        public string CpuShortName;
        public int CoreCount;
        public int CpuLoadPct;
        public double CpuFreqGhz;
        public double RamUsedGb;
        public double RamTotalGb;
        public int RamSpeedMhz;
        public double CDriveFreeGb;
    }

    public sealed class SystemTelemetryService : IDisposable
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private class MEMORYSTATUSEX
        {
            public uint dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX lpBuffer);

        private PerformanceCounter _cpuLoadCounter;
        private PerformanceCounter _cpuPerfCounter;
        private double _baseClockGhz = 2.2;
        private string _cpuShortName = "CPU";
        private int _coreCount = Environment.ProcessorCount;
        private int _ramSpeedMhz = 0;

        public SystemTelemetryService()
        {
            try
            {
                using (var searcher = new ManagementObjectSearcher("SELECT ConfiguredClockSpeed, Speed FROM Win32_PhysicalMemory"))
                {
                    foreach (ManagementObject obj in searcher.Get())
                    {
                        object spd = obj["ConfiguredClockSpeed"] ?? obj["Speed"];
                        if (spd != null)
                        {
                            int mhz = Convert.ToInt32(spd);
                            if (mhz > 0) { _ramSpeedMhz = mhz; break; }
                        }
                    }
                }
            }
            catch { }
            try
            {
                using (var searcher = new ManagementObjectSearcher("SELECT Name, MaxClockSpeed, NumberOfCores FROM Win32_Processor"))
                {
                    foreach (ManagementObject obj in searcher.Get())
                    {
                        string name = (obj["Name"] ?? "").ToString();
                        int idx = name.IndexOf("i9-", StringComparison.OrdinalIgnoreCase);
                        if (idx < 0) idx = name.IndexOf("i7-", StringComparison.OrdinalIgnoreCase);
                        if (idx >= 0) _cpuShortName = name.Substring(idx).Trim();
                        else if (!string.IsNullOrWhiteSpace(name)) _cpuShortName = name.Trim();

                        if (obj["MaxClockSpeed"] != null)
                        {
                            double mhz = Convert.ToDouble(obj["MaxClockSpeed"]);
                            if (mhz > 500) _baseClockGhz = mhz / 1000.0;
                        }
                        if (obj["NumberOfCores"] != null)
                            _coreCount = Convert.ToInt32(obj["NumberOfCores"]);
                        break;
                    }
                }
            }
            catch { }

            try
            {
                _cpuLoadCounter = new PerformanceCounter("Processor Information", "% Processor Utility", "_Total", true);
                _cpuLoadCounter.NextValue();
            }
            catch
            {
                try
                {
                    _cpuLoadCounter = new PerformanceCounter("Processor", "% Processor Time", "_Total", true);
                    _cpuLoadCounter.NextValue();
                }
                catch { }
            }

            try
            {
                _cpuPerfCounter = new PerformanceCounter("Processor Information", "% Processor Performance", "_Total", true);
                _cpuPerfCounter.NextValue();
            }
            catch { }
        }

        public SystemMetrics Read()
        {
            var m = new SystemMetrics
            {
                CpuShortName = _cpuShortName,
                CoreCount = _coreCount,
                CpuFreqGhz = _baseClockGhz,
                RamSpeedMhz = _ramSpeedMhz
            };

            try
            {
                if (_cpuLoadCounter != null)
                {
                    float v = _cpuLoadCounter.NextValue();
                    m.CpuLoadPct = Math.Max(0, Math.Min(100, (int)Math.Round(v)));
                }
            }
            catch { }

            try
            {
                if (_cpuPerfCounter != null)
                {
                    float perfPct = _cpuPerfCounter.NextValue();
                    if (perfPct > 1f)
                        m.CpuFreqGhz = _baseClockGhz * (perfPct / 100.0);
                }
            }
            catch { }

            try
            {
                var mem = new MEMORYSTATUSEX();
                if (GlobalMemoryStatusEx(mem))
                {
                    m.RamTotalGb = mem.ullTotalPhys / (1024.0 * 1024.0 * 1024.0);
                    m.RamUsedGb = (mem.ullTotalPhys - mem.ullAvailPhys) / (1024.0 * 1024.0 * 1024.0);
                }
            }
            catch { }

            try
            {
                var di = new DriveInfo("C");
                if (di.IsReady)
                    m.CDriveFreeGb = di.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0);
            }
            catch { }

            return m;
        }

        public void Dispose()
        {
            if (_cpuLoadCounter != null) _cpuLoadCounter.Dispose();
            if (_cpuPerfCounter != null) _cpuPerfCounter.Dispose();
        }
    }
}
