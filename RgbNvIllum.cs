using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace GameBoost
{
    // NVIDIA's own GPU lighting interface (NVAPI "client illumination zones"): the GeForce logo / light bar on
    // Founders Edition cards and partner cards that use NVIDIA's lighting control. Built into the NVIDIA driver.
    class NvIllum : IRgbDriver
    {
        [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)] static extern IntPtr QI(uint id);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int D_Init();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int D_Enum([Out] IntPtr[] h, out int n);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int D_Ctl(IntPtr gpu, IntPtr data);
        const int SIZE = 6476, ZONES = 76, ZSZ = 200, TYPE_RGB = 1, TYPE_FIXED = 2, TYPE_RGBW = 3, TYPE_SINGLE = 4;
        static D_Ctl getC, setC;
        readonly IntPtr gpu; readonly int[] types; public RgbDevice Device { get; private set; } public int Writes, Fails;

        public static List<IRgbDriver> FindAll(StringBuilder log)
        {
            var list = new List<IRgbDriver>();
            try
            {
                var init = (D_Init)Marshal.GetDelegateForFunctionPointer(QI(0x0150E828), typeof(D_Init));
                var en = (D_Enum)Marshal.GetDelegateForFunctionPointer(QI(0xE5AC921F), typeof(D_Enum));
                IntPtr g = QI(0x3DBF5764), s = QI(0x197D065E);
                if (g == IntPtr.Zero || s == IntPtr.Zero) { log.AppendLine("• This NVIDIA driver has no GPU lighting interface"); return list; }
                getC = (D_Ctl)Marshal.GetDelegateForFunctionPointer(g, typeof(D_Ctl)); setC = (D_Ctl)Marshal.GetDelegateForFunctionPointer(s, typeof(D_Ctl));
                if (init() != 0) return list;
                var hs = new IntPtr[64]; int n; if (en(hs, out n) != 0) return list;
                string name = ""; try { var q = Nv.Query("name"); if (q != null) name = q["name"]; } catch { }
                for (int i = 0; i < n; i++)
                {
                    var b = Get(hs[i]); if (b == null) continue;
                    int zones = BitConverter.ToInt32(b, 8);
                    if (zones <= 0 || zones > 32) { log.AppendLine("• Graphics card: its lighting isn't run through NVIDIA's lighting interface (the card maker uses its own lighting chip)"); continue; }
                    var t = new int[zones]; for (int z = 0; z < zones; z++) t[z] = BitConverter.ToInt32(b, ZONES + z * ZSZ);
                    list.Add(new NvIllum(hs[i], t, name.Length > 0 ? name : "NVIDIA graphics card"));
                    log.AppendLine("• Graphics card lighting found (" + zones + " zone" + (zones == 1 ? "" : "s") + ")");
                }
            }
            catch (DllNotFoundException) { }
            catch (Exception ex) { log.AppendLine("• Graphics card lighting check failed: " + ex.Message); }
            return list;
        }

        static byte[] Get(IntPtr gpu)
        {
            IntPtr p = Marshal.AllocHGlobal(SIZE);
            try
            {
                for (int i = 0; i < SIZE; i++) Marshal.WriteByte(p, i, 0);
                Marshal.WriteInt32(p, 0, SIZE | (1 << 16));
                int r = getC(gpu, p); Thread.Sleep(30); // the driver ignores calls that come too quickly
                if (r != 0) return null;
                var b = new byte[SIZE]; Marshal.Copy(p, b, 0, SIZE); return b;
            }
            finally { Marshal.FreeHGlobal(p); }
        }

        NvIllum(IntPtr g, int[] t, string name)
        {
            gpu = g; types = t;
            var d = new RgbDevice { Type = 2, Name = name + " lighting", Vendor = "NVIDIA", Desc = "NVIDIA GPU lighting", Location = "NVAPI GPU" };
            d.Modes.Add(new RgbMode { Name = "Static", Value = 1, Flags = 32 | 16, BrMin = 0, BrMax = 100, Brightness = 100, ColorMode = 1 });
            d.Modes.Add(new RgbMode { Name = "Off", Value = 0, Flags = 0 });
            for (int z = 0; z < t.Length; z++)
                d.Zones.Add(new RgbZone { Name = t.Length == 1 ? "Logo" : "Zone " + (z + 1) + (t[z] == TYPE_FIXED || t[z] == TYPE_SINGLE ? " (single color)" : ""), Type = 0, Min = 1, Max = 1, Count = 1 });
            d.LedCount = t.Length; d.Colors = Enumerable.Repeat(0xFFFFFFu, t.Length).ToArray(); d.ActiveMode = 0;
            Device = d;
        }

        void Write()
        {
            var d = Device; var m = d.Mode; bool off = m == null || m.Value == 0; int bri = off ? 0 : (int)(m.HasBrightness ? m.Brightness : 100);
            var b = Get(gpu); if (b == null) { Fails++; return; }
            for (int z = 0; z < types.Length; z++)
            {
                int o = ZONES + z * ZSZ; uint c = z < d.Colors.Length ? d.Colors[z] : 0;
                byte r = (byte)(c & 0xFF), g = (byte)((c >> 8) & 0xFF), bl = (byte)((c >> 16) & 0xFF);
                BitConverter.GetBytes(0).CopyTo(b, o + 4); // manual control
                bool black = r == 0 && g == 0 && bl == 0;
                switch (types[z])
                {
                    case TYPE_RGB: b[o + 8] = r; b[o + 9] = g; b[o + 10] = bl; b[o + 11] = (byte)bri; break;
                    case TYPE_RGBW:
                        {
                            byte w = 0; int mn = Math.Min(r, Math.Min(g, bl)), mx = Math.Max(r, Math.Max(g, bl));
                            if (mx - mn <= 10) { w = (byte)((mx + mn) / 2); r = g = bl = 0; } // greys/white use the white LED
                            b[o + 8] = r; b[o + 9] = g; b[o + 10] = bl; b[o + 11] = w; b[o + 12] = (byte)bri; break;
                        }
                    default: b[o + 8] = (byte)(black ? 0 : bri); break; // single-color / fixed-color zones: brightness only
                }
            }
            IntPtr p = Marshal.AllocHGlobal(SIZE);
            try { Marshal.Copy(b, 0, p, SIZE); Writes++; if (setC(gpu, p) != 0) Fails++; Thread.Sleep(30); }
            finally { Marshal.FreeHGlobal(p); }
        }
        public void UpdateMode(int idx, RgbMode m, bool save) { var d = Device; if (idx < 0 || idx >= d.Modes.Count) return; d.Modes[idx] = m.Clone(); d.ActiveMode = idx; Write(); }
        public void UpdateLeds(uint[] colors) { Device.Colors = colors; Write(); }
        public void ResizeZone(int zone, int size) { }
        public string Diagnostics { get { return "NVIDIA GPU lighting · " + types.Length + " zone(s) · writes " + Writes + ", failed " + Fails; } }
        public void Close() { }
    }
}
