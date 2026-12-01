using System;
using System.Runtime.InteropServices;

namespace GameBoost
{
    // NVIDIA GPU fan control through NVAPI client fan-cooler calls (RTX 20 and newer), same path Afterburner/LibreHardwareMonitor use.
    static class NvFan
    {
        [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)] static extern IntPtr QI(uint id);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int D_Init();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int D_Enum([Out] IntPtr[] h, out int n);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int D_Ctl(IntPtr gpu, IntPtr data);
        const int ENTRY = 44, SIZE = 44 + 32 * ENTRY; // version,reserved,count,reserved[8] + 32 entries
        static D_Ctl getC, setC; static IntPtr gpu; static bool tried, ok; public static string Error = ""; public static int Fans;

        public static bool Init()
        {
            if (tried) return ok; tried = true;
            try
            {
                var init = (D_Init)Marshal.GetDelegateForFunctionPointer(QI(0x0150E828), typeof(D_Init));
                var en = (D_Enum)Marshal.GetDelegateForFunctionPointer(QI(0xE5AC921F), typeof(D_Enum));
                IntPtr g = QI(0x814B209F), s = QI(0xA58971A5);
                if (g == IntPtr.Zero || s == IntPtr.Zero) { Error = "This driver/GPU doesn't support fan control (needs RTX 20 series or newer)"; return false; }
                getC = (D_Ctl)Marshal.GetDelegateForFunctionPointer(g, typeof(D_Ctl)); setC = (D_Ctl)Marshal.GetDelegateForFunctionPointer(s, typeof(D_Ctl));
                if (init() != 0) { Error = "NVAPI init failed"; return false; }
                var hs = new IntPtr[64]; int n; if (en(hs, out n) != 0 || n < 1) { Error = "No NVIDIA GPU found"; return false; }
                gpu = hs[0];
                IntPtr b = Read(); if (b == IntPtr.Zero) { Error = "This GPU doesn't allow software fan control"; return false; }
                Fans = Marshal.ReadInt32(b, 8); Marshal.FreeHGlobal(b);
                ok = Fans > 0 && Fans <= 32; if (!ok) Error = "No controllable fans reported";
                return ok;
            }
            catch (DllNotFoundException) { Error = "NVIDIA driver not found"; return false; }
            catch (Exception ex) { Error = ex.Message; return false; }
        }

        static IntPtr Read()
        {
            IntPtr b = Marshal.AllocHGlobal(SIZE); for (int i = 0; i < SIZE; i++) Marshal.WriteByte(b, i, 0);
            Marshal.WriteInt32(b, 0, SIZE | (1 << 16));
            if (getC(gpu, b) != 0) { Marshal.FreeHGlobal(b); return IntPtr.Zero; }
            return b;
        }

        // ---- Hidden GPU sensors: hot spot and VRAM (memory junction), same NVAPI call LibreHardwareMonitor/HWiNFO use ----
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int D_Th(IntPtr gpu, IntPtr data);
        static D_Th getTh; static IntPtr tGpu; static uint tMask; static bool tTried; static string gpuName = "";
        const int TH_SIZE = 4 + 4 + 8 * 4 + 32 * 4;
        static bool ThInit()
        {
            if (tTried) return getTh != null && tMask > 0; tTried = true;
            try
            {
                var init = (D_Init)Marshal.GetDelegateForFunctionPointer(QI(0x0150E828), typeof(D_Init));
                var en = (D_Enum)Marshal.GetDelegateForFunctionPointer(QI(0xE5AC921F), typeof(D_Enum));
                IntPtr f = QI(0x65FE3AAD); if (f == IntPtr.Zero || init() != 0) return false;
                getTh = (D_Th)Marshal.GetDelegateForFunctionPointer(f, typeof(D_Th));
                var hs = new IntPtr[64]; int n; if (en(hs, out n) != 0 || n < 1) return false; tGpu = hs[0];
                for (int bit = 0; bit < 32; bit++) { uint m = 1u << bit; int[] t; if (ThRead(m, out t)) { tMask = (m << 1) - 1; continue; } break; }
                var d = Nv.Query("name"); if (d != null) gpuName = d["name"];
                return tMask > 0;
            }
            catch { return false; }
        }
        static bool ThRead(uint mask, out int[] temps)
        {
            temps = null; IntPtr b = Marshal.AllocHGlobal(TH_SIZE);
            try
            {
                for (int i = 0; i < TH_SIZE; i++) Marshal.WriteByte(b, i, 0);
                Marshal.WriteInt32(b, 0, TH_SIZE | (2 << 16)); Marshal.WriteInt32(b, 4, (int)mask);
                if (getTh(tGpu, b) != 0) return false;
                temps = new int[32]; for (int i = 0; i < 32; i++) temps[i] = Marshal.ReadInt32(b, 40 + i * 4);
                return true;
            }
            catch { return false; }
            finally { Marshal.FreeHGlobal(b); }
        }
        // Returns {hotSpot, memoryJunction} in °C (NaN if unavailable)
        static readonly object thLock = new object();
        public static string Raw = ""; public static double Hottest = double.NaN; // hottest internal sensor (memory junction / hot spot)
        // core = GPU core °C. Readings that don't make physical sense next to the core are dropped:
        // hot spot must be within core-2 .. core+30, VRAM within core-15 .. core+40.
        public static double[] Hidden(double core = double.NaN)
        {
            double[] r; lock (thLock) r = HiddenCore();
            if (!double.IsNaN(core))
            {
                if (r[0] < core - 2 || r[0] > core + 45) r[0] = double.NaN;
                if (r[1] < core - 15 || r[1] > core + 40) r[1] = double.NaN;
            }
            return r;
        }
        static double[] HiddenCore()
        {
            var r = new[] { double.NaN, double.NaN };
            try
            {
                if (!ThInit()) return r; int[] t; if (!ThRead(tMask, out t)) return r;
                var sb = new System.Text.StringBuilder(gpuName + " mask 0x" + tMask.ToString("X") + ":"); for (int i = 0; i < 32; i++) if (((tMask >> i) & 1) != 0) sb.Append(" [" + i + "]" + (t[i] / 256.0).ToString("0.#")); Raw = sb.ToString();
                Func<int, double> C = i => { double v = t[i] / 256.0; return v > 5 && v < 130 ? v : double.NaN; };
                double hi = double.NaN; for (int i = 0; i < 32; i++) if (((tMask >> i) & 1) != 0) { double v = C(i); if (!double.IsNaN(v) && (double.IsNaN(hi) || v > hi)) hi = v; } Hottest = hi;
                if (gpuName.IndexOf("RTX 50", StringComparison.OrdinalIgnoreCase) >= 0 || gpuName.IndexOf("Blackwell", StringComparison.OrdinalIgnoreCase) >= 0) { r[1] = C(2); }
                else if (gpuName.IndexOf("RTX 40", StringComparison.OrdinalIgnoreCase) >= 0) { r[0] = C(1); r[1] = C(7); }
                else { r[0] = C(1); r[1] = C(9); }
            }
            catch { }
            return r;
        }

        // Live fan status straight from the card (same call LibreHardwareMonitor uses): real RPM and the card's own minimum level
        const int ST_ITEM = 13 * 4, ST_SIZE = 40 + 32 * ST_ITEM; static D_Ctl getS; static bool sTried;
        public class FanStatus { public int Rpm = -1, MinLevel = -1, Level = -1, Count; }
        public static FanStatus Status()
        {
            if (!ok) return null;
            if (!sTried) { sTried = true; try { IntPtr f = QI(0x35AED5E8); if (f != IntPtr.Zero) getS = (D_Ctl)Marshal.GetDelegateForFunctionPointer(f, typeof(D_Ctl)); } catch { } }
            if (getS == null) return null;
            IntPtr b = Marshal.AllocHGlobal(ST_SIZE);
            try
            {
                for (int i = 0; i < ST_SIZE; i++) Marshal.WriteByte(b, i, 0);
                Marshal.WriteInt32(b, 0, ST_SIZE | (1 << 16));
                if (getS(gpu, b) != 0) return null;
                int n = Marshal.ReadInt32(b, 4); if (n < 1 || n > 32) return null;
                var s = new FanStatus { Count = n, Rpm = 0 };
                for (int i = 0; i < n; i++)
                {
                    int e = 40 + i * ST_ITEM;
                    s.Rpm = Math.Max(s.Rpm, Marshal.ReadInt32(b, e + 4));          // fastest fan: 0 only when every fan has stopped
                    s.MinLevel = Math.Max(s.MinLevel, Marshal.ReadInt32(b, e + 8)); // highest minimum across fans
                    s.Level = Math.Max(s.Level, Marshal.ReadInt32(b, e + 16));
                }
                if (s.MinLevel < 0 || s.MinLevel > 90) s.MinLevel = -1;
                return s;
            }
            catch { return null; }
            finally { Marshal.FreeHGlobal(b); }
        }

        // What the driver currently has set for the first fan: mode 0 auto / 1 manual, and level %
        public static bool Readback(out int mode, out int level)
        {
            mode = -1; level = -1; if (!ok) return false;
            IntPtr b = Read(); if (b == IntPtr.Zero) return false;
            try { level = Marshal.ReadInt32(b, 44 + 4); mode = Marshal.ReadInt32(b, 44 + 8); return true; }
            catch { return false; }
            finally { Marshal.FreeHGlobal(b); }
        }

        // level < 0 = back to automatic (driver/VBIOS curve)
        // Legacy "cooler levels" call with the Auto policy: hands the fans back the way the driver itself does, which restores the
        // card's full stock behaviour including idle fan-stop (LibreHardwareMonitor tries this first too)
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int D_Lvl(IntPtr gpu, int cooler, IntPtr data);
        static D_Lvl setL; static bool lTried;
        static void LegacyAuto(int coolers)
        {
            try
            {
                if (!lTried) { lTried = true; IntPtr f = QI(0x891FA0AE); if (f != IntPtr.Zero) setL = (D_Lvl)Marshal.GetDelegateForFunctionPointer(f, typeof(D_Lvl)); }
                if (setL == null) return;
                const int LSIZE = 4 + 20 * 8; IntPtr b = Marshal.AllocHGlobal(LSIZE);
                try
                {
                    for (int c = 0; c < Math.Max(1, coolers); c++)
                    {
                        for (int i = 0; i < LSIZE; i++) Marshal.WriteByte(b, i, 0);
                        Marshal.WriteInt32(b, 0, LSIZE | (1 << 16)); Marshal.WriteInt32(b, 4 + 4, 32); // Levels[0] = { Level 0, Policy Auto }
                        setL(gpu, c, b);
                    }
                }
                finally { Marshal.FreeHGlobal(b); }
            }
            catch { }
        }

        public static bool Set(int level)
        {
            if (!ok) return false;
            if (level < 0) LegacyAuto(Fans);
            IntPtr b = Read(); if (b == IntPtr.Zero) return false;
            try
            {
                int n = Marshal.ReadInt32(b, 8);
                for (int i = 0; i < n; i++)
                {
                    int e = 44 + i * ENTRY;
                    Marshal.WriteInt32(b, e + 4, level < 0 ? 0 : Math.Max(30, Math.Min(100, level))); // manual control never below 30%
                    Marshal.WriteInt32(b, e + 8, level < 0 ? 0 : 1); // 0 auto, 1 manual
                }
                return setC(gpu, b) == 0;
            }
            catch { return false; }
            finally { Marshal.FreeHGlobal(b); }
        }
    }
}
