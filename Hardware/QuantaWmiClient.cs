using System;
using System.Management;
using System.Runtime.InteropServices;

namespace ThunderobotConsole.Hardware
{
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct SmiStruct
    {
        public ushort a0;
        public ushort a1;
        public uint a2;
        public uint a3;
        public uint a4;
        public uint a5;
        public uint a6;
        public uint rev0;
        public uint rev1;
    }

    public struct EcTelemetry
    {
        public bool Valid;
        public int CpuTempC;
        public int GpuTempC;
        public int CpuFanRpm;
        public int GpuFanRpm;
    }

    public enum PerformanceMode : uint
    {
        Turbo = 0,   // HighPerformance / 狂暴
        Gaming = 1,  // Gaming / 游戏
        Office = 2   // Office / 办公
    }

    /// <summary>
    /// Talks directly to Quanta/Leishen Gaming WMI (root\wmi -> RW_GMWMI) using the exact 32-byte SMI protocol.
    /// Thread-safe via exclusive lock so concurrent polling and UI writes never interleave.
    /// </summary>
    public sealed class QuantaWmiClient
    {
        private readonly object _sync = new object();
        public bool IsAvailable { get; private set; }
        public string LastError { get; private set; }

        public QuantaWmiClient()
        {
            var probe = ReadTelemetry();
            IsAvailable = probe.Valid;
        }

        private bool PerformSmi(ref SmiStruct data)
        {
            lock (_sync)
            {
                IntPtr ptr = IntPtr.Zero;
                try
                {
                    byte[] sendBuf = new byte[32];
                    ptr = Marshal.AllocHGlobal(32);
                    Marshal.StructureToPtr(data, ptr, false);
                    Marshal.Copy(ptr, sendBuf, 0, 32);

                    bool wrote = false;
                    using (var searcher = new ManagementObjectSearcher(@"root\wmi", "SELECT * FROM RW_GMWMI"))
                    {
                        foreach (ManagementObject obj in searcher.Get())
                        {
                            obj.SetPropertyValue("BufferBytes", sendBuf);
                            obj.Put();
                            wrote = true;
                            break;
                        }
                    }

                    if (!wrote)
                    {
                        LastError = "RW_GMWMI 未找到";
                        return false;
                    }

                    using (var searcher = new ManagementObjectSearcher(@"root\wmi", "SELECT * FROM RW_GMWMI"))
                    {
                        foreach (ManagementObject obj in searcher.Get())
                        {
                            byte[] recvBuf = obj["BufferBytes"] as byte[];
                            if (recvBuf != null && recvBuf.Length >= 32)
                            {
                                Marshal.Copy(recvBuf, 0, ptr, 32);
                                data = (SmiStruct)Marshal.PtrToStructure(ptr, typeof(SmiStruct));
                                LastError = null;
                                return true;
                            }
                            break;
                        }
                    }

                    LastError = "RW_GMWMI 读取缓冲为空";
                    return false;
                }
                catch (Exception ex)
                {
                    LastError = ex.Message;
                    return false;
                }
                finally
                {
                    if (ptr != IntPtr.Zero)
                        Marshal.FreeHGlobal(ptr);
                }
            }
        }

        public EcTelemetry ReadTelemetry()
        {
            var s = new SmiStruct { a0 = 0xFA00, a1 = 0x200 };
            if (!PerformSmi(ref s))
                return new EcTelemetry { Valid = false };

            return new EcTelemetry
            {
                Valid = true,
                CpuTempC = (int)(s.a2 & 0xFF),
                GpuTempC = (int)(s.a3 & 0xFF),
                CpuFanRpm = (int)(s.a4 & 0xFFFF),
                GpuFanRpm = (int)(s.a5 & 0xFFFF)
            };
        }

        public bool SetPowerMode(PerformanceMode mode)
        {
            var s = new SmiStruct
            {
                a0 = 0xFB00,
                a1 = 0x300,
                a2 = (uint)mode
            };
            return PerformSmi(ref s);
        }

        public bool SetCustomFanEnabled(bool enabled)
        {
            var s = new SmiStruct
            {
                a0 = 0xFB00,
                a1 = 0x206,
                a2 = enabled ? 1u : 0u
            };
            bool ok = PerformSmi(ref s);
            if (!enabled)
            {
                // Always hand fan control back to EC auto curve via 0xFF sentinel
                RestoreAutoFan();
            }
            return ok;
        }

        public bool SetCustomFanDuty(int cpuPercent, int gpuPercent)
        {
            uint cpu = (uint)Math.Max(20, Math.Min(100, cpuPercent));
            uint gpu = (uint)Math.Max(20, Math.Min(100, gpuPercent));
            var s = new SmiStruct
            {
                a0 = 0xFB00,
                a1 = 0x205,
                a2 = cpu,
                a3 = gpu,
                a4 = 0xFF
            };
            return PerformSmi(ref s);
        }

        public bool RestoreAutoFan()
        {
            var s = new SmiStruct
            {
                a0 = 0xFB00,
                a1 = 0x205,
                a2 = 0xFF,
                a3 = 0xFF,
                a4 = 0xFF
            };
            return PerformSmi(ref s);
        }

        /// <summary>
        /// Sets keyboard backlight brightness (level 0..4) with steady white/custom RGB (mode 1 = static).
        /// Matches Quanta MY_DATA_LED bit layout: bits 28..31 = mode (1), bits 24..27 = brightness (0..4), bits 0..23 = RGB.
        /// </summary>
        public bool SetKeyboardBrightness(int level0To4, uint rgbHex = 0xE6F0FF)
        {
            uint lvl = (uint)Math.Max(0, Math.Min(4, level0To4));
            uint rgb = (lvl == 0) ? 0x101010u : (rgbHex & 0xFFFFFFu);
            uint packed = (1u << 28) | ((lvl & 0xFu) << 24) | rgb;

            var s = new SmiStruct
            {
                a0 = 0xFB00,
                a1 = 0x100,
                a2 = 6u,
                a3 = packed
            };
            return PerformSmi(ref s);
        }
    }
}
