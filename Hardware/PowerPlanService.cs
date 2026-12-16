using System;
using System.Runtime.InteropServices;

namespace ThunderobotConsole.Hardware
{
    /// <summary>
    /// Synchronizes Windows Power Plans with the exact GUIDs installed on this Thunderobot system.
    /// </summary>
    public static class PowerPlanService
    {
        public static readonly Guid TurboGuid  = new Guid("a9932169-f1fb-4dff-9034-fe1c4ca1886e"); // 原厂高性能 / 狂暴
        public static readonly Guid GamingGuid = new Guid("653fbb7f-248b-41d0-aa49-03fabbfd5e8e"); // 原厂游戏
        public static readonly Guid OfficeGuid = new Guid("5da85d85-eb0c-4710-a805-6da8bbcf1f02"); // 原厂办公

        // Standard Windows fallback power plans for other compatible Quanta/Thunderobot models
        private static readonly Guid WinHighPerfGuid  = new Guid("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
        private static readonly Guid WinBalancedGuid  = new Guid("381b4222-f694-41f0-9685-ff5bb260df2e");
        private static readonly Guid WinPowerSaveGuid = new Guid("a1841308-3541-4fab-bc81-f71556f20b4a");

        [DllImport("powrprof.dll", SetLastError = true)]
        private static extern uint PowerGetActiveScheme(IntPtr UserRootPowerKey, out IntPtr ActivePolicyGuid);

        [DllImport("powrprof.dll", SetLastError = true)]
        private static extern uint PowerSetActiveScheme(IntPtr UserRootPowerKey, ref Guid SchemeGuid);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr hMem);

        public static PerformanceMode GetCurrentMode()
        {
            try
            {
                if (PowerGetActiveScheme(IntPtr.Zero, out IntPtr ptr) == 0 && ptr != IntPtr.Zero)
                {
                    try
                    {
                        Guid active = (Guid)Marshal.PtrToStructure(ptr, typeof(Guid));
                        if (active == OfficeGuid || active == WinPowerSaveGuid) return PerformanceMode.Office;
                        if (active == GamingGuid || active == WinBalancedGuid) return PerformanceMode.Gaming;
                        return PerformanceMode.Turbo;
                    }
                    finally
                    {
                        LocalFree(ptr);
                    }
                }
            }
            catch { }
            return PerformanceMode.Turbo;
        }

        public static bool SetPowerPlan(PerformanceMode mode)
        {
            try
            {
                Guid primary = TurboGuid;
                Guid fallback = WinHighPerfGuid;
                if (mode == PerformanceMode.Office) { primary = OfficeGuid; fallback = WinPowerSaveGuid; }
                else if (mode == PerformanceMode.Gaming) { primary = GamingGuid; fallback = WinBalancedGuid; }

                if (PowerSetActiveScheme(IntPtr.Zero, ref primary) == 0)
                    return true;
                return PowerSetActiveScheme(IntPtr.Zero, ref fallback) == 0;
            }
            catch
            {
                return false;
            }
        }
    }
}
