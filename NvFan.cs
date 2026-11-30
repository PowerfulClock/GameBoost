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

        // level < 0 = back to automatic (driver/VBIOS curve)
        public static bool Set(int level)
        {
            if (!ok) return false;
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
