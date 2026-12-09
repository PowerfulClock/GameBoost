using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace GameBoost
{
    // I2C on the graphics card's own bus through the NVIDIA driver (how every GPU lighting tool reaches the card's RGB chip)
    class NvGpuI2c
    {
        [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)] static extern IntPtr QI(uint id);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int D_Init();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int D_Enum([Out] IntPtr[] h, out int n);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int D_Pci(IntPtr gpu, out uint dev, out uint sub, out uint rev, out uint ext);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int D_I2c(IntPtr gpu, IntPtr info, out uint unknown);
        static D_I2c wr, rd; static readonly object lk = new object();
        public static volatile bool Failed; public IntPtr Gpu; public ushort Ven, Dev, SubVen, SubDev;

        public static List<NvGpuI2c> All()
        {
            var list = new List<NvGpuI2c>();
            try
            {
                var init = (D_Init)Marshal.GetDelegateForFunctionPointer(QI(0x0150E828), typeof(D_Init));
                var en = (D_Enum)Marshal.GetDelegateForFunctionPointer(QI(0xE5AC921F), typeof(D_Enum));
                var pci = (D_Pci)Marshal.GetDelegateForFunctionPointer(QI(0x2DDFB66E), typeof(D_Pci));
                IntPtr w = QI(0x283AC65A), r = QI(0x4D7B0709); if (w == IntPtr.Zero || r == IntPtr.Zero) return list;
                wr = (D_I2c)Marshal.GetDelegateForFunctionPointer(w, typeof(D_I2c)); rd = (D_I2c)Marshal.GetDelegateForFunctionPointer(r, typeof(D_I2c));
                if (init() != 0) return list;
                var hs = new IntPtr[64]; int n; if (en(hs, out n) != 0) return list;
                for (int i = 0; i < n; i++)
                {
                    uint dev, sub, rev, ext; if (pci(hs[i], out dev, out sub, out rev, out ext) != 0) continue;
                    list.Add(new NvGpuI2c { Gpu = hs[i], Ven = (ushort)(dev & 0xFFFF), Dev = (ushort)(dev >> 16), SubVen = (ushort)(sub & 0xFFFF), SubDev = (ushort)(sub >> 16) });
                }
            }
            catch { }
            return list;
        }
        // NV_I2C_INFO_V3: 64 bytes; data pointer at 32, size at 40, device address at 9, port at 52/56
        [System.Runtime.ExceptionServices.HandleProcessCorruptedStateExceptions, System.Security.SecurityCritical]
        bool X(bool write, byte addr, byte[] data, int len, out int got)
        {
            got = 0;
            lock (lk)
            {
                IntPtr info = Marshal.AllocHGlobal(64), buf = Marshal.AllocHGlobal(64);
                try
                {
                    for (int i = 0; i < 64; i++) { Marshal.WriteByte(info, i, 0); Marshal.WriteByte(buf, i, 0); }
                    if (write) Marshal.Copy(data, 0, buf, len);
                    Marshal.WriteInt32(info, 0, 64 | (3 << 16));
                    Marshal.WriteByte(info, 9, (byte)(addr << 1));
                    Marshal.WriteIntPtr(info, 32, buf); Marshal.WriteInt32(info, 40, len);
                    Marshal.WriteInt32(info, 44, 0xFFFF); Marshal.WriteInt32(info, 48, 0);
                    Marshal.WriteByte(info, 52, 1); Marshal.WriteInt32(info, 56, 1);
                    uint u; int r;
                    try { r = write ? wr(Gpu, info, out u) : rd(Gpu, info, out u); } catch { Failed = true; return false; }
                    if (r != 0) return false;
                    if (!write) { got = Math.Min(len, Marshal.ReadInt32(info, 40)); Marshal.Copy(buf, data, 0, Math.Max(0, got)); }
                    return true;
                }
                finally { Marshal.FreeHGlobal(info); Marshal.FreeHGlobal(buf); }
            }
        }
        public bool Write(byte addr, params byte[] data) { int g; return X(true, addr, data, data.Length, out g); }
        public byte[] Read(byte addr, int n) { var b = new byte[n]; int g; return X(false, addr, b, n, out g) ? b : null; }
    }

    // Graphics card lookup: which lighting chip a card uses and at which address (from OpenRGB's community list)
    static class GpuIds
    {
        static Dictionary<string, string[]> map;
        public static string[] Find(NvGpuI2c g)
        {
            if (map == null)
            {
                map = new Dictionary<string, string[]>();
                try
                {
                    using (var s = typeof(GpuIds).Assembly.GetManifestResourceStream("rgb_ids.gz")) using (var gz = new GZipStream(s, CompressionMode.Decompress)) using (var r = new StreamReader(gz))
                    { string l; while ((l = r.ReadLine()) != null) if (l.StartsWith("P")) { var p = l.Split('|'); if (p.Length >= 4) map[p[0]] = p.Skip(1).ToArray(); } }
                }
                catch { }
            }
            string[] v; return map.TryGetValue("P" + g.Ven.ToString("X4") + g.Dev.ToString("X4") + g.SubVen.ToString("X4") + g.SubDev.ToString("X4"), out v) ? v : null;
        }
        public static string Brand(ushort subVen)
        {
            switch (subVen) { case 0x1458: return "Gigabyte"; case 0x1043: return "ASUS"; case 0x1462: return "MSI"; case 0x3842: return "EVGA"; case 0x19DA: return "Zotac"; case 0x1569: return "Palit"; case 0x10B0: return "Gainward"; case 0x196E: return "PNY"; case 0x7377: return "Colorful"; case 0x1B4C: return "Galax / KFA2"; case 0x10DE: return "NVIDIA (Founders Edition)"; case 0x1849: return "ASRock"; case 0x148C: return "PowerColor"; case 0x1DA2: return "Sapphire"; case 0x1682: return "XFX"; default: return "brand 0x" + subVen.ToString("X4"); }
        }
    }

    // Gigabyte RGB Fusion 2 graphics cards (RTX 20 / 30 / 40 GAMING OC, EAGLE, VISION, AORUS ...)
    class GbFusion2Gpu : IRgbDriver
    {
        readonly NvGpuI2c bus; readonly byte addr; public RgbDevice Device { get; private set; } public int Writes, Fails; string lastDirect;
        readonly uint[] zoneColor = new uint[5];
        public static bool Test(NvGpuI2c b, byte a)
        {
            if (!b.Write(a, 0xAB, 0, 0, 0, 0, 0, 0, 0)) return false;
            var r = b.Read(a, 4); return r != null && r[0] == 0xAB && !(r[1] == 0xAB && r[2] == 0xAB && r[3] == 0xAB);
        }
        public GbFusion2Gpu(NvGpuI2c b, byte a, string name)
        {
            bus = b; addr = a;
            var d = new RgbDevice { Type = 2, Name = name, Vendor = "Gigabyte", Desc = "RGB Fusion 2 GPU", Location = "GPU I2C 0x" + a.ToString("X2") };
            const uint SPEED = 1, BRIGHT = 16, PERLED = 32, MODECOL = 64, SAVE = 256;
            Func<string, int, uint, RgbMode> M = (n, v, f) => new RgbMode { Name = n, Value = v, Flags = f | SAVE, SpeedMin = 0, SpeedMax = 5, Speed = 2, BrMin = 0, BrMax = 0x63, Brightness = 0x63, ColorMode = (f & PERLED) != 0 ? 1u : 0u };
            d.Modes.Add(M("Static", 1, BRIGHT | PERLED));
            d.Modes.Add(M("Breathing", 2, SPEED | PERLED));
            d.Modes.Add(M("Flashing", 4, SPEED | BRIGHT | PERLED));
            d.Modes.Add(M("Double Flash", 8, SPEED | BRIGHT | PERLED));
            d.Modes.Add(M("Color Cycle", 3, SPEED | BRIGHT));
            d.Modes.Add(M("Gradient", 5, SPEED | BRIGHT | PERLED));
            d.Modes.Add(M("Wave", 7, SPEED | BRIGHT | PERLED));
            var shift = M("Color Shift", 6, SPEED | BRIGHT | MODECOL); shift.ColMin = 1; shift.ColMax = 8; shift.ColorMode = 2; shift.Colors = new List<uint> { 0x0000FF, 0x00FF00, 0xFF0000 }; d.Modes.Add(shift);
            d.Modes.Add(new RgbMode { Name = "Custom (each LED)", Value = 0xFFFF, Flags = PERLED, ColorMode = 1 });
            d.Modes.Add(new RgbMode { Name = "Off", Value = 0, Flags = 0 });
            for (int z = 0; z < 5; z++) d.Zones.Add(new RgbZone { Name = "GPU zone " + (z + 1), Min = 1, Max = 1, Count = 1 });
            d.LedCount = 5; d.Colors = Enumerable.Repeat(0x0000FFu, 5).ToArray(); d.ActiveMode = 0; Device = d;
        }
        void W(params byte[] p) { Writes++; bool ok = false; try { ok = bus.Write(addr, p); } catch { } if (!ok) Fails++; Thread.Sleep(2); }
        void Write()
        {
            var d = Device; var m = d.Mode ?? d.Modes[0];
            bool off = m.Value == 0; bool direct = m.Value == 0xFFFF; int mode = off || direct ? 1 : m.Value; byte bri = (byte)(off ? 0 : direct ? 0x63 : m.Brightness), spd = (byte)m.Speed;
            if (direct) { var key = string.Join(",", d.Colors); if (key == lastDirect) return; lastDirect = key; } else lastDirect = null;
            if (mode == 2) bri = 0x63;
            for (int z = 0; z < 5; z++)
            {
                uint c = off ? 0 : z < d.Colors.Length ? d.Colors[z] : 0; zoneColor[z] = c;
                Func<uint, byte> R = x => (byte)(x & 0xFF), G = x => (byte)((x >> 8) & 0xFF), B = x => (byte)((x >> 16) & 0xFF);
                if (mode == 6)
                {
                    var cs = m.Colors.Count > 0 ? m.Colors : new List<uint> { 0xFF }; byte n = (byte)Math.Min(8, cs.Count);
                    W(0x88, 6, spd, bri, n, (byte)(z + 1), 0, 0);
                    byte bank = (byte)(0xB0 + z * 4); Func<int, uint> C = i => i < cs.Count ? cs[i] : 0;
                    for (int k = 0; k < 4; k++) W((byte)(bank + k), 6, R(C(k * 2)), G(C(k * 2)), B(C(k * 2)), R(C(k * 2 + 1)), G(C(k * 2 + 1)), B(C(k * 2 + 1)));
                    continue;
                }
                byte flag = (byte)(mode == 5 ? 0x08 : 0);
                W(0x88, (byte)mode, spd, bri, flag, (byte)(z + 1), 0, 0);
                if (mode == 3) continue;
                if (z <= 1) W(0xB0, (byte)mode, R(zoneColor[0]), G(zoneColor[0]), B(zoneColor[0]), R(zoneColor[1]), G(zoneColor[1]), B(zoneColor[1]));
                else if (z == 2) W(0xB1, (byte)mode, R(zoneColor[2]), G(zoneColor[2]), B(zoneColor[2]), 0, 0, 0);
                else W(0x40, R(c), G(c), B(c), (byte)(z + 1), 0, 0, 0);
            }
        }
        public void UpdateMode(int idx, RgbMode m, bool save) { var d = Device; if (idx < 0 || idx >= d.Modes.Count) return; d.Modes[idx] = m.Clone(); d.ActiveMode = idx; Write(); if (save) W(0xAA, 0, 0, 0, 0, 0, 0, 0); }
        public void UpdateLeds(uint[] colors) { Device.Colors = colors; Write(); }
        public void ResizeZone(int zone, int size) { }
        public string Diagnostics { get { return "Gigabyte RGB Fusion 2 GPU at I2C 0x" + addr.ToString("X2") + " · writes " + Writes + ", failed " + Fails; } }
        public void Close() { }
    }

    // Older Gigabyte RGB Fusion graphics cards (GTX 10 / some RTX 20)
    class GbFusionGpu : IRgbDriver
    {
        readonly NvGpuI2c bus; readonly byte addr; public RgbDevice Device { get; private set; } public int Writes, Fails;
        public GbFusionGpu(NvGpuI2c b, byte a, string name)
        {
            bus = b; addr = a;
            var d = new RgbDevice { Type = 2, Name = name, Vendor = "Gigabyte", Desc = "RGB Fusion GPU", Location = "GPU I2C 0x" + a.ToString("X2") };
            const uint SPEED = 1, BRIGHT = 16, PERLED = 32, SAVE = 256;
            Func<string, int, uint, RgbMode> M = (n, v, f) => new RgbMode { Name = n, Value = v, Flags = f | SAVE, SpeedMin = 0, SpeedMax = 9, Speed = 5, BrMin = 0, BrMax = 0x63, Brightness = 0x63, ColorMode = (f & PERLED) != 0 ? 1u : 0u };
            d.Modes.Add(M("Static", 1, BRIGHT | PERLED)); d.Modes.Add(M("Breathing", 2, SPEED | BRIGHT | PERLED)); d.Modes.Add(M("Flashing", 4, SPEED | BRIGHT | PERLED));
            d.Modes.Add(M("Double Flash", 8, SPEED | BRIGHT | PERLED)); d.Modes.Add(M("Color Cycle", 0x10, SPEED | BRIGHT)); d.Modes.Add(M("Spectrum Cycle", 0x11, SPEED | BRIGHT));
            d.Modes.Add(new RgbMode { Name = "Off", Value = 0, Flags = 0 });
            d.Zones.Add(new RgbZone { Name = "GPU", Min = 1, Max = 1, Count = 1 }); d.LedCount = 1; d.Colors = new[] { 0x0000FFu }; Device = d;
        }
        void Bytes(params byte[] seq) { foreach (var x in seq) { Writes++; bool ok = false; try { ok = bus.Write(addr, x); } catch { } if (!ok) Fails++; } if (addr == 0x62) foreach (var x in new byte[4]) bus.Write(addr, x); Thread.Sleep(2); }
        void Write()
        {
            var d = Device; var m = d.Mode ?? d.Modes[0]; bool off = m.Value == 0; uint c = off ? 0 : d.Colors.Length > 0 ? d.Colors[0] : 0;
            Bytes(0x40, (byte)(c & 0xFF), (byte)((c >> 8) & 0xFF), (byte)((c >> 16) & 0xFF));
            Bytes(0x88, (byte)(off ? 1 : m.Value), (byte)m.Speed, (byte)(off ? 0 : m.Brightness));
        }
        public void UpdateMode(int idx, RgbMode m, bool save) { var d = Device; if (idx < 0 || idx >= d.Modes.Count) return; d.Modes[idx] = m.Clone(); d.ActiveMode = idx; Write(); if (save) Bytes(0xAA, 0, 0, 0); }
        public void UpdateLeds(uint[] colors) { Device.Colors = colors; Write(); }
        public void ResizeZone(int zone, int size) { }
        public string Diagnostics { get { return "Gigabyte RGB Fusion GPU at I2C 0x" + addr.ToString("X2") + " · writes " + Writes + ", failed " + Fails; } }
        public void Close() { }
    }

    static class GpuRgb
    {
        public static List<IRgbDriver> FindAll(StringBuilder log)
        {
            var list = new List<IRgbDriver>();
            foreach (var g in NvGpuI2c.All())
            {
                string brand = GpuIds.Brand(g.SubVen), gpuName = "";
                try { var q = Nv.Query("name"); if (q != null) gpuName = q["name"]; } catch { }
                var id = GpuIds.Find(g);
                log.AppendLine("• Graphics card: " + (id != null ? id[0] : gpuName) + " made by " + brand + " (PCI " + g.Ven.ToString("X4") + ":" + g.Dev.ToString("X4") + " " + g.SubVen.ToString("X4") + ":" + g.SubDev.ToString("X4") + ")");
                string kind = id != null && id.Length > 1 ? id[1] : ""; byte a = id != null && id.Length > 2 ? Convert.ToByte(id[2], 16) : (byte)0;
                if (kind == "GigabyteRGBFusion2GPU" || (id == null && g.SubVen == 0x1458))
                {
                    foreach (var tryA in (a != 0 ? new[] { a } : new byte[] { 0x71 }) /* unknown cards: only the standard address, never EEPROM-range ones */)
                        if (GbFusion2Gpu.Test(g, tryA)) { list.Add(new GbFusion2Gpu(g, tryA, (id != null ? id[0] : gpuName) + " RGB")); log.AppendLine("• Its RGB Fusion 2 lighting chip answered at 0x" + tryA.ToString("X2")); break; }
                    if (list.Count == 0 && kind == "GigabyteRGBFusion2GPU") log.AppendLine("• Its lighting chip didn't answer at 0x" + a.ToString("X2"));
                }
                else if (kind == "GigabyteRGBFusionGPU")
                {
                    if (g.Read(a, 1) != null || g.Write(a, 0x00)) { list.Add(new GbFusionGpu(g, a, id[0] + " RGB")); log.AppendLine("• Its RGB Fusion lighting chip answered at 0x" + a.ToString("X2")); }
                }
                else if (kind == "ZotacV2GPU" || (id == null && g.SubVen == 0x19DA && g.Dev >= 0x2200))
                {
                    byte za = a != 0 ? a : (byte)0x49; string ver = ZotacV2Gpu.ReadVersion(g, za); var cfg = ZotacV2Gpu.Config(ver);
                    if (ver == null) log.AppendLine("• Its ZOTAC lighting chip didn't answer at 0x" + za.ToString("X2"));
                    else if (cfg == null) log.AppendLine("• Its ZOTAC lighting chip (version " + ver + ") isn't in the list of known layouts yet");
                    else { list.Add(new ZotacV2Gpu(g, za, (id != null ? id[0] : gpuName) + " RGB", ver, cfg)); log.AppendLine("• Its ZOTAC Spectra lighting chip answered (" + ver + ")"); }
                }
                else if (kind.Length > 0) log.AppendLine("• This card's lighting chip (" + kind.Replace("GPU", "") + ") isn't supported by GameBoost's engine yet");
                else log.AppendLine("• This card isn't in the list of graphics cards with controllable RGB");
            }
            return list;
        }
    }
}

namespace GameBoost
{
    // ZOTAC GAMING RTX 30 / 40 series (Spectra lighting, the same chip FireStorm talks to)
    class ZotacV2Gpu : IRgbDriver
    {
        static readonly Dictionary<string, int[]> Cfg = new Dictionary<string, int[]> {
            { "N653E-1013", new[] { 2, 0 } }, { "N653A-1013", new[] { 1, 0 } }, { "N612E-1011", new[] { 2, 0 } }, { "N612A-1012", new[] { 2, 0 } },
            { "N617E-1011", new[] { 3, 0 } }, { "N618E-1013", new[] { 4, 1 } }, { "N618A-1015", new[] { 4, 1 } }, { "N696E-1040", new[] { 1, 0 } },
            { "N675E-1019", new[] { 1, 1 } }, { "N675E-1062", new[] { 1, 1 } }, { "N675A-1019", new[] { 5, 1 } }, { "N675A-1062", new[] { 5, 1 } } };
        readonly NvGpuI2c bus; readonly byte addr; readonly int syncZone; uint lastDirect = 0xFFFFFFFF; public string Version; public RgbDevice Device { get; private set; } public int Writes, Fails;

        public static string ReadVersion(NvGpuI2c b, byte a)
        {
            if (!b.Write(a, 0xA0, 0xF1, 0, 0, 0, 0, 0, 0)) return null; Thread.Sleep(5);
            var r = b.Read(a, 32); if (r == null) return null;
            int n = Array.IndexOf(r, (byte)0); if (n < 0) n = r.Length;
            return Encoding.ASCII.GetString(r, 0, Math.Min(n, 16)).Trim();
        }
        public static int[] Config(string ver) { int[] c; return ver != null && Cfg.TryGetValue(ver, out c) ? c : null; }

        public ZotacV2Gpu(NvGpuI2c b, byte a, string name, string ver, int[] cfg)
        {
            bus = b; addr = a; Version = ver; syncZone = cfg[0] - 1 + cfg[1] + 1;
            var d = new RgbDevice { Type = 2, Name = name, Vendor = "ZOTAC", Desc = "ZOTAC Spectra " + ver + " (" + cfg[0] + " zone" + (cfg[0] == 1 ? "" : "s") + ")", Location = "GPU I2C 0x" + a.ToString("X2") };
            const uint SPEED = 1, DIR = 2, BRIGHT = 16, MODECOL = 64, SAVE = 256;
            Func<string, int, uint, int, RgbMode> M = (n, v, f, cols) =>
            {
                var m = new RgbMode { Name = n, Value = v, Flags = f | SAVE, SpeedMin = 0, SpeedMax = 100, Speed = 40, BrMin = 0, BrMax = 100, Brightness = 100 };
                if (cols > 0) { m.Flags |= MODECOL; m.ColorMode = 2; m.ColMin = (uint)cols; m.ColMax = (uint)cols; m.Colors = cols == 1 ? new List<uint> { 0xFF0000 } : new List<uint> { 0xA7CF32, 0xC23493 }; }
                return m;
            };
            d.Modes.Add(M("Static", 0x00, BRIGHT, 1));
            d.Modes.Add(M("Breathing", 0x01, SPEED | BRIGHT, 1));
            d.Modes.Add(M("Color Fade", 0x02, SPEED, 0));
            d.Modes.Add(M("Flashing", 0x03, SPEED | BRIGHT, 1));
            if (cfg[0] > 1) d.Modes.Add(M("Multi Flash", 0x04, SPEED, 0));
            d.Modes.Add(M("Random", 0x06, SPEED | BRIGHT, 1));
            d.Modes.Add(M("Slide", 0x07, SPEED | BRIGHT | DIR, 1));
            d.Modes.Add(M("Rainbow Wave", 0x08, SPEED | DIR, 0));
            d.Modes.Add(M("Rainbow Wave (circuit)", 0x08, SPEED | DIR, 0));
            d.Modes.Add(M("Marquee", 0x09, SPEED | BRIGHT | DIR, 1));
            d.Modes.Add(M("Drip", 0x0A, SPEED | BRIGHT | DIR, 1));
            d.Modes.Add(M("Duet (two colors)", 0x17, SPEED | BRIGHT | DIR, 2));
            d.Modes.Add(new RgbMode { Name = "Custom (each LED)", Value = 0xFFFF, Flags = 32, ColorMode = 1 }); // lets GameBoost's patterns drive the card
            d.Modes.Add(new RgbMode { Name = "Off", Value = -1, Flags = 0 });
            d.Zones.Add(new RgbZone { Name = "Graphics card", Min = 1, Max = 1, Count = 1 });
            d.LedCount = 1; d.Colors = new[] { 0x0000FFu }; d.ActiveMode = 0; Device = d;
        }
        void Send(bool on, int zone, int idle, int sync, int mode, uint c1, uint c2, int speed, int bright, int dir, int circuit, int preset)
        {
            Func<uint, int, byte> ch = (c, s) => (byte)((c >> s) & 0xFF);
            var p = new byte[] { 0xA0, (byte)(on ? 1 : 0), 0, 0, 0, (byte)idle, (byte)zone, (byte)mode, ch(c1, 0), ch(c1, 8), ch(c1, 16), (byte)speed, (byte)bright, (byte)dir, 0, (byte)sync, (byte)circuit, ch(c2, 0), ch(c2, 8), ch(c2, 16), (byte)preset };
            Writes++; bool ok = false; try { ok = bus.Write(addr, p); } catch { } if (!ok) Fails++; Thread.Sleep(5);
        }
        void Write()
        {
            var d = Device; var m = d.Mode ?? d.Modes[0];
            if (m.Value < 0) { Send(false, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0); lastDirect = 0xFFFFFFFF; return; }
            if (m.Value == 0xFFFF)
            {   // pattern frames: one static color for the card, only sent when it changes (keeps the I2C bus quiet)
                uint c = d.Colors.Length > 0 ? d.Colors[0] : 0; if (c == lastDirect) return;
                if (lastDirect == 0xFFFFFFFF) Send(true, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
                lastDirect = c; Send(true, syncZone, 0, 1, 0, c, 0, 0, 100, 0, 0, 0); return;
            }
            lastDirect = 0xFFFFFFFF;
            uint c1 = m.Colors.Count > 0 ? m.Colors[0] : d.Colors.Length > 0 ? d.Colors[0] : 0xFF, c2 = m.Colors.Count > 1 ? m.Colors[1] : 0;
            bool circ = m.Value == 0x08 || m.Value == 0x09 || m.Value == 0x0A || m.Value == 0x17;
            int circuit = circ ? (m.Name.Contains("circuit") ? 0 : 1) : 0, preset = m.Value == 0x17 ? 4 : 0;
            int bright = m.HasBrightness ? (int)m.Brightness : 100, dir = (int)m.Direction == 1 ? 1 : 0;
            Send(true, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
            for (int idle = 0; idle <= 1; idle++) Send(true, syncZone, idle, 1, m.Value, c1, c2, (int)m.Speed, bright, dir, circuit, preset);
        }
        public void UpdateMode(int idx, RgbMode m, bool save) { var d = Device; if (idx < 0 || idx >= d.Modes.Count) return; d.Modes[idx] = m.Clone(); d.ActiveMode = idx; Write(); }
        public void UpdateLeds(uint[] colors)
        {
            Device.Colors = colors; var m = Device.Mode;
            if (m != null && m.Colors.Count > 0 && colors.Length > 0) m.Colors[0] = colors[0];
            Write();
        }
        public void ResizeZone(int zone, int size) { }
        public string Diagnostics { get { return "ZOTAC Spectra " + Version + " at I2C 0x" + addr.ToString("X2") + " · writes " + Writes + ", failed " + Fails; } }
        public void Close() { }
    }
}
