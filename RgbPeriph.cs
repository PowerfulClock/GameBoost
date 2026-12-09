using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;

namespace GameBoost
{
    // Keyboards and mice. Every one is driven per LED ("direct"); GameBoost's own patterns animate them.
    abstract class Periph : IRgbDriver
    {
        protected Hid hid; public Hid HidDev { get { return hid; } } public RgbDevice Device { get; protected set; } protected uint[] last = new uint[0]; protected Timer keep; protected int keepMs;
        protected void Build(int type, string name, string vendor, string desc, int leds, string zone)
        {
            const uint PERLED = 32;
            var d = new RgbDevice { Type = type, Name = name, Vendor = vendor, Desc = desc, Location = "USB " + hid.Vid.ToString("X4") + ":" + hid.Pid.ToString("X4") };
            d.Modes.Add(new RgbMode { Name = "Static", Value = 1, Flags = PERLED, ColorMode = 1 });
            d.Modes.Add(new RgbMode { Name = "Custom (each LED)", Value = 0xFFFF, Flags = PERLED, ColorMode = 1 });
            d.Modes.Add(new RgbMode { Name = "Off", Value = 0, Flags = 0 });
            d.Zones.Add(new RgbZone { Name = zone, Min = (uint)leds, Max = (uint)leds, Count = (uint)leds });
            d.LedCount = leds; d.Colors = Enumerable.Repeat(0xFF0000u, leds).ToArray(); d.ActiveMode = 0; Device = d;
        }
        protected abstract void Send(uint[] c);
        public virtual void Start() { }
        public virtual void Release() { }
        void Apply()
        {
            var d = Device; var m = d.Mode; uint[] c;
            if (m == null || m.Value == 0) c = new uint[d.LedCount];
            else if (m.Value == 1) { uint v = d.Colors.Length > 0 ? d.Colors[0] : 0; c = Enumerable.Repeat(v, d.LedCount).ToArray(); }
            else { c = new uint[d.LedCount]; for (int i = 0; i < c.Length; i++) c[i] = i < d.Colors.Length ? d.Colors[i] : 0; }
            last = c; try { Send(c); } catch { }
            if (keepMs > 0) { if (keep == null) keep = new Timer(_ => { try { Send(last); } catch { } }, null, keepMs, keepMs); else keep.Change(keepMs, keepMs); }
        }
        public void UpdateMode(int idx, RgbMode m, bool save) { var d = Device; if (idx < 0 || idx >= d.Modes.Count) return; d.Modes[idx] = m.Clone(); d.ActiveMode = idx; Apply(); }
        public void UpdateLeds(uint[] colors) { Device.Colors = colors; Apply(); }
        public void ResizeZone(int zone, int size) { }
        public string Diagnostics { get { return Device.Desc + " · " + hid.Path.Split('#').Skip(1).FirstOrDefault() + " · writes " + hid.Writes + ", failed " + hid.Fails + (hid.Fails > 0 ? " (error " + hid.LastError + ")" : ""); } }
        public void Close() { try { if (keep != null) keep.Dispose(); } catch { } try { Release(); } catch { } hid.Dispose(); }
        protected static byte R(uint c) { return (byte)(c & 0xFF); }
        protected static byte G(uint c) { return (byte)((c >> 8) & 0xFF); }
        protected static byte B(uint c) { return (byte)((c >> 16) & 0xFF); }

        // ---------- detection ----------
        static readonly Dictionary<ushort, string> CorsairV1 = new Dictionary<ushort, string> {
            { 0x1B34, "Glaive RGB" }, { 0x1B74, "Glaive RGB PRO" }, { 0x1B3C, "Harpoon RGB" }, { 0x1B75, "Harpoon RGB PRO" }, { 0x1B5D, "Ironclaw RGB" },
            { 0x1B12, "M65" }, { 0x1B2E, "M65 PRO" }, { 0x1B5A, "M65 RGB Elite" }, { 0x1B5C, "Nightsword" }, { 0x1B1E, "Scimitar RGB" }, { 0x1B3E, "Scimitar PRO RGB" },
            { 0x1B8B, "Scimitar Elite RGB" }, { 0x1B2F, "Sabre RGB" }, { 0x1B32, "Sabre RGB Optical" } };
        static readonly Dictionary<ushort, Tuple<string, int>> CorsairV2 = new Dictionary<ushort, Tuple<string, int>> {
            { 0x1B4B, Tuple.Create("Dark Core RGB SE", 12) }, { 0x1B7E, Tuple.Create("Dark Core RGB Pro SE", 12) }, { 0x1B5E, Tuple.Create("Harpoon Wireless", 2) },
            { 0x1B4C, Tuple.Create("Ironclaw Wireless", 6) }, { 0x2B32, Tuple.Create("Ironclaw Wireless SE", 6) }, { 0x1B93, Tuple.Create("Katar Pro", 2) },
            { 0x1BBA, Tuple.Create("Katar Pro V2", 2) }, { 0x1BAC, Tuple.Create("Katar Pro XT", 2) }, { 0x1B70, Tuple.Create("M55 RGB PRO", 2) },
            { 0x1B9E, Tuple.Create("M65 RGB Ultra", 3) }, { 0x1BB5, Tuple.Create("M65 RGB Ultra Wireless", 2) }, { 0x1BF0, Tuple.Create("M75", 2) },
            { 0x1BF1, Tuple.Create("M75 Wireless", 2) }, { 0x1BE3, Tuple.Create("Scimitar Elite RGB", 5) } };
        static readonly Dictionary<ushort, string> ApexPerKey = new Dictionary<ushort, string> {
            { 0x161C, "Apex 5" }, { 0x1612, "Apex 7" }, { 0x1618, "Apex 7 TKL" }, { 0x1610, "Apex Pro" }, { 0x1614, "Apex Pro TKL" } };

        public static string MouseSkipped;
        public static List<IRgbDriver> FindAll(StringBuilder log)
        {
            MouseSkipped = null;
            var list = new List<IRgbDriver>();
            var hids = Hid.Enumerate((v, p) => v == 0x1B1C || v == 0x1038);
            var used = new HashSet<Hid>();
            Func<Func<Hid, bool>, Hid> pick = f => { var h = hids.FirstOrDefault(x => !used.Contains(x) && f(x)); if (h != null) used.Add(h); return h; };
            foreach (var pid in hids.Select(h => h.Pid).Distinct().ToList())
            {
                try
                {
                    string n; Tuple<string, int> t; Periph p = null; Hid h;
                    if (CorsairV1.TryGetValue(pid, out n) && (h = pick(x => x.Vid == 0x1B1C && x.Pid == pid && x.UsagePage == 0xFFC2 && x.OutputLen > 0)) != null) p = new CorsairMouseV1(h, "Corsair " + n);
                    else if (CorsairV2.TryGetValue(pid, out t) && (h = pick(x => x.Vid == 0x1B1C && x.Pid == pid && x.UsagePage == 0xFF42 && x.OutputLen > 0)) != null) p = new CorsairMouseV2(h, "Corsair " + t.Item1, t.Item2);
                    else if (pid == 0x161A && (h = pick(x => x.Vid == 0x1038 && x.Pid == pid && x.Interface == 3 && x.OutputLen > 0)) != null) p = new ApexZones(h, "SteelSeries Apex 3", 10);
                    else if (pid == 0x1622 && (h = pick(x => x.Vid == 0x1038 && x.Pid == pid && x.UsagePage == 0xFFC0 && x.OutputLen > 0)) != null) p = new ApexZones(h, "SteelSeries Apex 3 TKL", 8);
                    else if (ApexPerKey.TryGetValue(pid, out n) && (h = pick(x => x.Vid == 0x1038 && x.Pid == pid && x.Interface == 1 && x.FeatureLen >= 500)) != null) p = new ApexPerKeyKb(h, "SteelSeries " + n);
                    // Corsair mice only take lighting in "software mode", and in that mode the mouse hands its DPI buttons to
                    // software (iCUE) instead of handling them itself. So mouse lighting is opt-in; when off, the mouse is put
                    // back in its normal mode so the DPI buttons work.
                    if (p != null && p.Device.Type == 6 && Settings.GetInt("rgbMouseCtl", 0) != 1)
                    {
                        try { p.Release(); } catch { }
                        log.AppendLine("• " + p.Device.Name + ": lighting control is off so its DPI buttons keep working (turn on \"Control mouse lighting\" to change it)");
                        MouseSkipped = p.Device.Name; p.HidDev.Dispose(); p = null;
                    }
                    if (p != null) { p.Start(); list.Add(p); log.AppendLine("• " + p.Device.Name + " found"); }
                }
                catch (Exception ex) { log.AppendLine("• USB device " + pid.ToString("X4") + " failed: " + ex.Message); }
            }
            foreach (var h in hids) if (!used.Contains(h)) h.Dispose();
            string other = string.Join(", ", hids.Where(h => !used.Any(u => u.Pid == h.Pid)).Select(h => (h.Vid == 0x1B1C ? "Corsair" : "SteelSeries") + " " + h.Pid.ToString("X4")).Distinct());
            if (other.Length > 0) log.AppendLine("• Other Corsair / SteelSeries USB devices (lighting not supported yet): " + other);
            return list;
        }
    }

    // Corsair mice, older protocol (Harpoon RGB / PRO, M65, Ironclaw, Glaive, Scimitar, Sabre, Nightsword)
    class CorsairMouseV1 : Periph
    {
        public CorsairMouseV1(Hid h, string name) { hid = h; Build(6, name, "Corsair", "Corsair mouse", name.Contains("Harpoon") ? 2 : name.Contains("Scimitar") ? 4 : 3, "Mouse"); }
        public override void Start()
        {
            var b = new byte[65]; b[1] = 0x07; b[2] = 0x05; b[3] = 0x02; b[5] = 0x01; hid.Write(b); // software lighting control
        }
        protected override void Send(uint[] c)
        {
            var b = new byte[65]; b[1] = 0x07; b[2] = 0x22; b[3] = (byte)c.Length;
            for (int i = 0; i < c.Length; i++) { b[i * 4 + 5] = (byte)i; b[i * 4 + 6] = R(c[i]); b[i * 4 + 7] = G(c[i]); b[i * 4 + 8] = B(c[i]); }
            hid.Write(b);
        }
        public override void Release()
        {   // hand both the buttons (special functions, incl. DPI) and the lighting back to the mouse itself
            var a = new byte[65]; a[1] = 0x07; a[2] = 0x04; a[3] = 0x01; hid.Write(a); System.Threading.Thread.Sleep(20);
            var b = new byte[65]; b[1] = 0x07; b[2] = 0x05; b[3] = 0x01; b[5] = 0x01; hid.Write(b);
        }
    }

    // Corsair mice, newer protocol (Katar Pro, M55, M65 Ultra, M75, Harpoon / Ironclaw Wireless, Dark Core, Scimitar Elite)
    class CorsairMouseV2 : Periph
    {
        public CorsairMouseV2(Hid h, string name, int leds) { hid = h; keepMs = 20000; Build(6, name, "Corsair", "Corsair mouse (v2)", leds, "Mouse"); }
        void Cmd(params byte[] p) { var b = new byte[65]; b[1] = 0x08; Array.Copy(p, 0, b, 2, p.Length); hid.Write(b); }
        public override void Start() { Cmd(0x01, 0x03, 0x00, 0x02); } // software render mode
        protected override void Send(uint[] c)
        {
            int n = c.Length, len = n * 3; var data = new byte[len];
            for (int i = 0; i < n; i++) { data[i] = R(c[i]); data[n + i] = G(c[i]); data[2 * n + i] = B(c[i]); }
            Cmd(0x0D, 0x01, 0x01);                                          // start transaction
            var b = new byte[65]; b[1] = 0x08; b[2] = 0x06; b[3] = 1; b[4] = (byte)(len & 0xFF); b[5] = (byte)(len >> 8);
            int first = Math.Min(len, 65 - 8); Array.Copy(data, 0, b, 8, first); hid.Write(b);
            int off = first;
            while (off < len) { var b2 = new byte[65]; b2[1] = 0x08; b2[2] = 0x07; b2[3] = 1; int k = Math.Min(len - off, 65 - 4); Array.Copy(data, off, b2, 4, k); hid.Write(b2); off += k; Thread.Sleep(2); }
            Cmd(0x05, 0x01, 0x00);                                          // stop transaction
        }
        public override void Release() { Cmd(0x01, 0x03, 0x00, 0x01); }
    }

    // SteelSeries Apex 3 (10 zones) and Apex 3 TKL (8 zones)
    class ApexZones : Periph
    {
        readonly bool tkl;
        public ApexZones(Hid h, string name, int zones) { hid = h; tkl = zones == 8; Build(5, name, "SteelSeries", "SteelSeries " + zones + "-zone keyboard", zones, "Keyboard zones"); }
        protected override void Send(uint[] c)
        {
            if (tkl)
            {
                var b = new byte[65]; b[1] = 0x21; b[2] = 0xFF;
                for (int i = 0; i < c.Length && i < 8; i++) { b[i * 3 + 3] = R(c[i]); b[i * 3 + 4] = G(c[i]); b[i * 3 + 5] = B(c[i]); }
                hid.Write(b);
                if (!briSet) { briSet = true; var br = new byte[65]; br[1] = 0x23; br[2] = 0x10; hid.Write(br); }
            }
            else
            {
                var br = new byte[33]; br[1] = 0x0A; br[3] = 0x64; if (!briSet) { briSet = true; hid.Write(br); }
                var b = new byte[33]; b[1] = 0x0B;
                for (int i = 0; i < c.Length && i < 10; i++) { b[i * 3 + 3] = R(c[i]); b[i * 3 + 4] = G(c[i]); b[i * 3 + 5] = B(c[i]); }
                hid.Write(b);
            }
        }
        bool briSet;
    }

    // SteelSeries Apex 5 / 7 / Pro (per-key)
    class ApexPerKeyKb : Periph
    {
        static readonly byte[] Keys = {
            0x04,0x05,0x06,0x07,0x08,0x09,0x0A,0x0B,0x0C,0x0D,0x0E,0x0F,0x10,0x11,0x12,0x13,0x14,0x15,0x16,0x17,0x18,0x19,0x1A,0x1B,0x1C,0x1D,
            0x1E,0x1F,0x20,0x21,0x22,0x23,0x24,0x25,0x26,0x27,0x28,0x29,0x2A,0x2B,0x2C,0x2D,0x2E,0x2F,0x30,0x32,0x33,0x34,0x35,0x36,0x37,0x38,
            0x39,0x3A,0x3B,0x3C,0x3D,0x3E,0x3F,0x40,0x41,0x42,0x43,0x44,0x45,0x46,0x47,0x48,0x49,0x4A,0x4B,0x4C,0x4D,0x4E,0x4F,0x50,0x51,0x52,
            0x64,0xE0,0xE1,0xE2,0xE3,0xE4,0xE5,0xE6,0xE7,0xF0,0x31,0x87,0x88,0x89,0x8A,0x8B,0x53,0x54,0x55,0x56,0x57,0x58,0x59,0x5A,0x5B,0x5C,
            0x5D,0x5E,0x5F,0x60,0x61,0x62,0x63,0xFB };
        public ApexPerKeyKb(Hid h, string name) { hid = h; Build(5, name, "SteelSeries", "SteelSeries per-key keyboard", Keys.Length, "Keys"); }
        protected override void Send(uint[] c)
        {
            int n = Math.Min(Math.Min(c.Length, Keys.Length), (hid.FeatureLen - 3) / 4);
            var b = new byte[hid.FeatureLen]; b[1] = 0x3A; b[2] = (byte)n;
            for (int i = 0; i < n; i++) { b[i * 4 + 3] = Keys[i]; b[i * 4 + 4] = R(c[i]); b[i * 4 + 5] = G(c[i]); b[i * 4 + 6] = B(c[i]); }
            hid.SetFeature(b);
        }
        public override void Release() { var b = new byte[65]; b[1] = 0x3B; hid.SetFeature(b); }
    }
}

namespace GameBoost
{
    // Lenovo Legion desktops (Legion Tower 5 / 7, T5 / T7): lighting chip on USB 17EF:C955 with two zones. Shown as two
    // devices, "CPU cooler" and "Rear fan", like the cooler / case fans on other PCs, each fully configurable.
    class LenovoTower
    {
        readonly Hid hid; public int Writes { get { return hid.Writes; } } public int Fails { get { return hid.Fails; } } public int Err { get { return hid.LastError; } }
        public bool UseOutput;
        public static List<IRgbDriver> FindAll(StringBuilder log)
        {
            var list = new List<IRgbDriver>();
            var hs = Hid.Enumerate((v, p) => v == 0x17EF && p == 0xC955);
            var h = hs.FirstOrDefault(x => x.UsagePage == 0xFF89 && x.FeatureLen >= 64) ?? hs.FirstOrDefault(x => x.FeatureLen >= 64) ?? hs.FirstOrDefault(x => x.OutputLen >= 64);
            foreach (var o in hs) if (o != h) o.Dispose();
            if (h == null) { if (hs.Count > 0) log.AppendLine("• Lenovo lighting chip seen, but none of its interfaces takes lighting commands (" + string.Join("; ", hs.Select(x => "page " + x.UsagePage.ToString("X4") + " feature " + x.FeatureLen + " out " + x.OutputLen)) + ")"); return list; }
            var t = new LenovoTower(h) { UseOutput = h.FeatureLen < 64 };
            list.Add(new LenovoZone(t, 0x12, 3, "CPU cooler"));
            list.Add(new LenovoZone(t, 0x11, 15, "Rear fan"));
            log.AppendLine("• Lenovo Legion lighting found (page " + h.UsagePage.ToString("X4") + ", feature " + h.FeatureLen + " / output " + h.OutputLen + " bytes): CPU cooler + rear fan");
            return list;
        }
        LenovoTower(Hid h) { hid = h; }
        public void Set(byte zone, int mode, int speed, int bright, uint c)
        {
            byte r = (byte)(c & 0xFF), g = (byte)((c >> 8) & 0xFF), b = (byte)((c >> 16) & 0xFF);
            int n = Math.Max(64, UseOutput ? hid.OutputLen : hid.FeatureLen);
            var a = new byte[n]; a[0] = 0xCC; a[1] = zone; a[2] = (byte)mode; a[3] = (byte)speed; a[4] = (byte)bright; a[5] = r; a[6] = g; a[7] = b;
            var s = new byte[n]; s[0] = 0xCC; s[1] = 0x28; s[2] = 0x06; s[33] = zone; s[34] = (byte)mode; s[35] = (byte)speed; s[36] = (byte)bright; s[37] = r; s[38] = g; s[39] = b;
            foreach (var p in new[] { a, s })
            {
                bool ok = UseOutput ? hid.Write(p) : hid.SetFeature(p);
                if (!ok && !UseOutput && hid.OutputLen >= 64) { UseOutput = true; hid.Write(p); } // some revisions only take output reports
            }
        }
        public void Close() { hid.Dispose(); }
    }
    class LenovoZone : IRgbDriver
    {
        readonly LenovoTower t; readonly byte zone; string last; public RgbDevice Device { get; private set; }
        public LenovoZone(LenovoTower tower, byte z, int type, string name)
        {
            t = tower; zone = z; const uint SPEED = 1, BRIGHT = 16, PERLED = 32;
            var d = new RgbDevice { Type = type, Name = name, Vendor = "Lenovo", Desc = "Lenovo Legion " + name.ToLower(), Location = "USB 17EF:C955 zone " + z.ToString("X2") };
            Func<string, int, uint, RgbMode> M = (n, v, f) => new RgbMode { Name = n, Value = v, Flags = f, SpeedMin = 1, SpeedMax = 4, Speed = 2, BrMin = 1, BrMax = 4, Brightness = 4, ColorMode = (f & PERLED) != 0 ? 1u : 0u };
            d.Modes.Add(M("Static", 1, BRIGHT | PERLED));
            d.Modes.Add(M("Breathing", 3, SPEED | BRIGHT | PERLED));
            d.Modes.Add(M("Sparkle", 2, SPEED | BRIGHT | PERLED));
            d.Modes.Add(M("Wave", 4, SPEED | BRIGHT | PERLED));
            d.Modes.Add(M("Spectrum (built-in)", 6, SPEED | BRIGHT));
            d.Modes.Add(M("Rainbow (built-in)", 9, SPEED | BRIGHT));
            d.Modes.Add(M("Random", 0x0A, SPEED | BRIGHT));
            d.Modes.Add(new RgbMode { Name = "Custom (each LED)", Value = 0xFFFF, Flags = PERLED, ColorMode = 1 });
            d.Modes.Add(new RgbMode { Name = "Off", Value = 0, Flags = 0 });
            d.Zones.Add(new RgbZone { Name = name, Min = 1, Max = 1, Count = 1 });
            d.LedCount = 1; d.Colors = new[] { 0xFF0000u }; d.ActiveMode = 0; Device = d;
        }
        void Write()
        {
            var d = Device; var m = d.Mode ?? d.Modes[0];
            bool off = m.Value == 0, direct = m.Value == 0xFFFF; int mode = off || direct ? 1 : m.Value, bright = off ? 1 : direct ? 4 : (int)m.Brightness, spd = (int)Math.Max(1, m.Speed);
            uint c = off ? 0 : d.Colors.Length > 0 ? d.Colors[0] : 0;
            string key = mode + "/" + spd + "/" + bright + "/" + c; if (key == last) return; last = key;
            t.Set(zone, mode, spd, bright, c);
        }
        public void UpdateMode(int idx, RgbMode m, bool save) { var d = Device; if (idx < 0 || idx >= d.Modes.Count) return; d.Modes[idx] = m.Clone(); d.ActiveMode = idx; Write(); }
        public void UpdateLeds(uint[] colors) { Device.Colors = colors; Write(); }
        public void ResizeZone(int zone, int size) { }
        public string Diagnostics { get { return "Lenovo Legion RGB (" + (t.UseOutput ? "output" : "feature") + " reports) · writes " + t.Writes + ", failed " + t.Fails + (t.Fails > 0 ? " (error " + t.Err + ")" : ""); } }
        public void Close() { if (zone == 0x12) t.Close(); }
    }
}
