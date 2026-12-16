using System;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;

namespace ThunderobotConsole.Hardware
{
    public struct GpuTelemetry
    {
        public bool Valid;
        public string Name;
        public int TempC;
        public int LoadPct;
        public double CoreClockGhz;
        public double PowerWatts;
        public int VramUsedMb;
        public int VramTotalMb;
    }

    /// <summary>
    /// Crash-proof NVML wrapper using [HandleProcessCorruptedStateExceptions] + automatic handle recovery.
    /// Completely immune to the 0xc0000005 nvml.dll crashes that plagued the stock ControlCenter.
    /// </summary>
    public sealed class NvmlService : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct NvmlUtilization
        {
            public uint gpu;
            public uint memory;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NvmlMemory
        {
            public ulong total;
            public ulong free;
            public ulong used;
        }

        private const int NVML_SUCCESS = 0;
        private const int NVML_TEMPERATURE_GPU = 0;
        private const int NVML_CLOCK_GRAPHICS = 0;

        [DllImport("nvml.dll", EntryPoint = "nvmlInit_v2", CallingConvention = CallingConvention.Cdecl)]
        private static extern int nvmlInit_v2();

        [DllImport("nvml.dll", EntryPoint = "nvmlShutdown", CallingConvention = CallingConvention.Cdecl)]
        private static extern int nvmlShutdown();

        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetHandleByIndex_v2", CallingConvention = CallingConvention.Cdecl)]
        private static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);

        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetName", CallingConvention = CallingConvention.Cdecl)]
        private static extern int nvmlDeviceGetName(IntPtr device, byte[] name, uint length);

        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetTemperature", CallingConvention = CallingConvention.Cdecl)]
        private static extern int nvmlDeviceGetTemperature(IntPtr device, int sensorType, out uint temp);

        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetUtilizationRates", CallingConvention = CallingConvention.Cdecl)]
        private static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out NvmlUtilization util);

        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetClockInfo", CallingConvention = CallingConvention.Cdecl)]
        private static extern int nvmlDeviceGetClockInfo(IntPtr device, int clockType, out uint clockMHz);

        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetPowerUsage", CallingConvention = CallingConvention.Cdecl)]
        private static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint powerMilliWatts);

        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetMemoryInfo", CallingConvention = CallingConvention.Cdecl)]
        private static extern int nvmlDeviceGetMemoryInfo(IntPtr device, out NvmlMemory memory);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibrary(string lpFileName);

        private bool _initialized;
        private IntPtr _device = IntPtr.Zero;
        private string _gpuName = "RTX 5070 Ti";
        private DateTime _lastInitAttempt = DateTime.MinValue;

        public NvmlService()
        {
            TryPreloadNvml();
            EnsureInitialized();
        }

        private void TryPreloadNvml()
        {
            try
            {
                string sysPath = Path.Combine(Environment.SystemDirectory, "nvml.dll");
                if (File.Exists(sysPath))
                {
                    LoadLibrary(sysPath);
                    return;
                }
                string nvPath = @"C:\Program Files\NVIDIA Corporation\NVSMI\nvml.dll";
                if (File.Exists(nvPath))
                    LoadLibrary(nvPath);
            }
            catch { }
        }

        [HandleProcessCorruptedStateExceptions]
        private bool EnsureInitialized()
        {
            if (_initialized && _device != IntPtr.Zero)
                return true;

            if ((DateTime.UtcNow - _lastInitAttempt).TotalSeconds < 5)
                return false;
            _lastInitAttempt = DateTime.UtcNow;

            try
            {
                if (nvmlInit_v2() == NVML_SUCCESS && nvmlDeviceGetHandleByIndex_v2(0, out _device) == NVML_SUCCESS && _device != IntPtr.Zero)
                {
                    _initialized = true;
                    byte[] buf = new byte[96];
                    if (nvmlDeviceGetName(_device, buf, (uint)buf.Length) == NVML_SUCCESS)
                    {
                        string raw = System.Text.Encoding.ASCII.GetString(buf).TrimEnd('\0').Trim();
                        if (!string.IsNullOrEmpty(raw))
                            _gpuName = raw.Replace("NVIDIA GeForce ", "").Replace(" Laptop GPU", "");
                    }
                    return true;
                }
            }
            catch
            {
                ResetHandle();
            }
            return false;
        }

        private void ResetHandle()
        {
            _initialized = false;
            _device = IntPtr.Zero;
        }

        [HandleProcessCorruptedStateExceptions]
        public GpuTelemetry Read()
        {
            if (!EnsureInitialized())
                return new GpuTelemetry { Valid = false, Name = _gpuName };

            try
            {
                var t = new GpuTelemetry { Valid = true, Name = _gpuName };

                if (nvmlDeviceGetTemperature(_device, NVML_TEMPERATURE_GPU, out uint temp) == NVML_SUCCESS)
                    t.TempC = (int)temp;

                if (nvmlDeviceGetUtilizationRates(_device, out NvmlUtilization util) == NVML_SUCCESS)
                    t.LoadPct = (int)util.gpu;

                if (nvmlDeviceGetClockInfo(_device, NVML_CLOCK_GRAPHICS, out uint mhz) == NVML_SUCCESS)
                    t.CoreClockGhz = mhz / 1000.0;

                if (nvmlDeviceGetPowerUsage(_device, out uint mw) == NVML_SUCCESS)
                    t.PowerWatts = mw / 1000.0;

                if (nvmlDeviceGetMemoryInfo(_device, out NvmlMemory mem) == NVML_SUCCESS)
                {
                    t.VramUsedMb = (int)(mem.used / (1024UL * 1024UL));
                    t.VramTotalMb = (int)(mem.total / (1024UL * 1024UL));
                }

                return t;
            }
            catch
            {
                // Driver reset / TDR occurred -> invalidate handle and recover cleanly on next tick
                ResetHandle();
                return new GpuTelemetry { Valid = false, Name = _gpuName };
            }
        }

        [HandleProcessCorruptedStateExceptions]
        public void Dispose()
        {
            if (_initialized)
            {
                try { nvmlShutdown(); } catch { }
                ResetHandle();
            }
        }
    }
}
