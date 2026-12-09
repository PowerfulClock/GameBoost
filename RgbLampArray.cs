using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace GameBoost
{
    // HID LampArray: the open lighting standard behind Windows 11 Dynamic Lighting (usage page 0x59). Newer devices from
    // Lenovo (Legion / LOQ, 2024+), ASUS, Acer, Razer, Logitech and others speak it. The report layout is read from the
    // device's own HID descriptor (HidP_SetUsageValue), so no device-specific byte offsets are assumed.
    class LampArray : IRgbDriver
    {
        [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr p);
        [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr p);
        [DllImport("hid.dll")] static extern int HidP_GetValueCaps(int type, [Out] byte[] caps, ref ushort len, IntPtr p);
        [DllImport("hid.dll")] static extern int HidP_InitializeReportForID(int type, byte id, IntPtr p, byte[] report, uint len);
        [DllImport("hid.dll")] static extern int HidP_SetUsageValue(int type, ushort page, ushort link, ushort usage, uint value, IntPtr p, byte[] report, uint len);
        [DllImport("hid.dll")] static extern int HidP_GetUsageValue(int type, ushort page, ushort link, ushort usage, out uint value, IntPtr p, byte[] report, uint len);
        [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_SetFeature(SafeFileHandle h, byte[] b, int len);
        [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_GetFeature(SafeFileHandle h, byte[] b, int len);
        [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_SetOutputReport(SafeFileHandle h, byte[] b, int len);
        [StructLayout(LayoutKind.Sequential)] struct HIDP_CAPS { public ushort Usage, UsagePage, InputLen, OutputLen, FeatureLen; [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved; public ushort a, b, c, d, e, f, g, h2, i, j, k; }
        [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr p, ref HIDP_CAPS c);
        const int OK = 0x00110000, INPUT = 0, OUTPUT = 1, FEATURE = 2; const ushort PAGE = 0x59;

        class Field { public int Type; public byte Report; public ushort Link; }
        readonly Hid hid; readonly IntPtr pre; readonly Dictionary<ushort, Field> f = new Dictionary<ushort, Field>(); readonly List<KeyValuePair<ushort, Field>> all = new List<KeyValuePair<ushort, Field>>(); int inLen, outLen, featLen;
        public RgbDevice Device { get; private set; } public int Writes, Fails; public string Error = "";
        uint[] last; bool controlled;

        public static List<IRgbDriver> FindAll(StringBuilder log)
        {
            var list = new List<IRgbDriver>();
            foreach (var h in Hid.Enumerate((v, p) => true))
            {
                if (h.UsagePage != PAGE || h.Usage != 0x01) { h.Dispose(); continue; }
                try { var la = new LampArray(h); if (la.Device != null) { list.Add(la); log.AppendLine("• Dynamic Lighting device: " + la.Device.Name + " (" + la.Device.LedCount + " lights, USB " + h.Vid.ToString("X4") + ":" + h.Pid.ToString("X4") + ")"); } else { log.AppendLine("• Dynamic Lighting device " + h.Vid.ToString("X4") + ":" + h.Pid.ToString("X4") + " couldn't be read: " + la.Error); h.Dispose(); } }
                catch (Exception ex) { log.AppendLine("• Dynamic Lighting device failed: " + ex.Message); h.Dispose(); }
            }
            return list;
        }

        LampArray(Hid h)
        {
            hid = h; if (!HidD_GetPreparsedData(h.Handle, out pre)) { Error = "no descriptor"; return; }
            var caps = new HIDP_CAPS { Reserved = new ushort[17] }; HidP_GetCaps(pre, ref caps); inLen = caps.InputLen; outLen = caps.OutputLen; featLen = caps.FeatureLen;
            foreach (int t in new[] { FEATURE, OUTPUT, INPUT })
            {
                ushort n = 512; var buf = new byte[72 * n];
                if (HidP_GetValueCaps(t, buf, ref n, pre) != OK) continue;
                for (int i = 0; i < n; i++)
                {
                    int o = i * 72; ushort page = BitConverter.ToUInt16(buf, o); if (page != PAGE) continue;
                    bool range = buf[o + 12] != 0; ushort u0 = BitConverter.ToUInt16(buf, o + 56), u1 = range ? BitConverter.ToUInt16(buf, o + 58) : u0;
                    for (int u = u0; u <= u1; u++) { var fld = new Field { Type = t, Report = buf[o + 2], Link = BitConverter.ToUInt16(buf, o + 6) }; all.Add(new KeyValuePair<ushort, Field>((ushort)u, fld)); if (!f.ContainsKey((ushort)u)) f[(ushort)u] = fld; }
                }
            }
            // 0x61 LampIdStart (range update), 0x71 AutonomousMode, 0x03 LampCount (attributes report)
            if (!f.ContainsKey(0x61) || !f.ContainsKey(0x51)) { Error = "no range-update report"; return; }
            int lamps = 0; uint kind = 0;
            Field fc = all.Where(kv => kv.Key == 0x07).Select(kv => kv.Value).FirstOrDefault() ?? all.Where(kv => kv.Key == 0x03 && !all.Any(o => o.Key == 0x51 && o.Value.Report == kv.Value.Report)).Select(kv => kv.Value).FirstOrDefault();
            if (fc != null)
            {
                var r = NewReport(fc.Type == INPUT ? FEATURE : fc.Type, fc.Report);
                if (r != null && HidD_GetFeature(h.Handle, r, r.Length))
                {
                    uint v; var lc = all.FirstOrDefault(kv => kv.Key == 0x03 && kv.Value.Report == fc.Report).Value ?? fc;
                    if (HidP_GetUsageValue(FEATURE, PAGE, lc.Link, 0x03, out v, pre, r, (uint)r.Length) == OK) lamps = (int)v;
                    if (HidP_GetUsageValue(FEATURE, PAGE, fc.Link, 0x07, out v, pre, r, (uint)r.Length) == OK) kind = v;
                }
            }
            if (lamps <= 0 || lamps > 2000) { Error = "lamp count " + lamps; return; }
            // discovery handshake: some controllers (Lenovo ITE) ignore host control until each lamp's attributes were requested
            Field rq, rs;
            if (f.TryGetValue(0x21, out rq) && f.TryGetValue(0x22, out rs) || f.TryGetValue(0x21, out rq))
            {
                var busy = new HashSet<byte>(all.Where(kv => kv.Key == 0x23 || kv.Key == 0x51 || kv.Key == 0x61).Select(kv => kv.Value.Report));
                var reqF = all.Where(kv => kv.Key == 0x21 && !busy.Contains(kv.Value.Report)).Select(kv => kv.Value).FirstOrDefault() ?? rq;
                var respRep = all.Where(kv => kv.Key == 0x23).Select(kv => kv.Value).FirstOrDefault();
                for (int i = 0; i < Math.Min(lamps, 256); i++)
                {
                    var r = NewReport(reqF.Type, reqF.Report); if (r == null) break;
                    if (Set(r, reqF.Type, 0x21, (uint)i)) Send(reqF.Type, r);
                    if (respRep != null) { var g = NewReport(FEATURE, respRep.Report); if (g != null) lock (hid.Sync) HidD_GetFeature(hid.Handle, g, g.Length); }
                }
                Writes = 0; Fails = 0; Error = "";
            }
            string kindName = kind == 1 ? "Keyboard" : kind == 2 ? "Mouse" : kind == 7 ? "Case lighting" : kind == 5 ? "Scene lighting" : "Lighting";
            int type = kind == 1 ? 5 : kind == 2 ? 6 : kind == 7 ? 4 : 4;
            string brand = h.Vid == 0x17EF || h.Vid == 0x048D ? "Lenovo" : h.Vid == 0x0B05 ? "ASUS" : h.Vid == 0x1532 ? "Razer" : h.Vid == 0x046D ? "Logitech" : "";
            var d = new RgbDevice { Type = type, Name = (brand.Length > 0 ? brand + " " : "") + kindName.ToLower(), Vendor = brand.Length > 0 ? brand : "Dynamic Lighting", Desc = "HID LampArray (" + lamps + " lights)", Location = "USB " + h.Vid.ToString("X4") + ":" + h.Pid.ToString("X4") };
            d.Name = char.ToUpper(d.Name[0]) + d.Name.Substring(1);
            d.Modes.Add(new RgbMode { Name = "Static", Value = 1, Flags = 32, ColorMode = 1 });
            d.Modes.Add(new RgbMode { Name = "Custom (each LED)", Value = 0xFFFF, Flags = 32, ColorMode = 1 });
            d.Modes.Add(new RgbMode { Name = "Device's own lighting", Value = 2, Flags = 0 });
            d.Modes.Add(new RgbMode { Name = "Off", Value = 0, Flags = 0 });
            d.Zones.Add(new RgbZone { Name = kindName, Min = (uint)lamps, Max = (uint)lamps, Count = (uint)lamps });
            d.LedCount = lamps; d.Colors = Enumerable.Repeat(0x0000FFu, lamps).ToArray(); Device = d;
        }
        byte[] NewReport(int type, byte id)
        {
            int len = type == FEATURE ? featLen : type == OUTPUT ? outLen : inLen; if (len <= 0) return null;
            var r = new byte[len]; if (HidP_InitializeReportForID(type, id, pre, r, (uint)len) != OK) r[0] = id; return r;
        }
        bool Send(int type, byte[] r)
        {
            bool ok; lock (hid.Sync) ok = type == FEATURE ? HidD_SetFeature(hid.Handle, r, r.Length) : HidD_SetOutputReport(hid.Handle, r, r.Length);
            Writes++; if (!ok) { Fails++; Error = "Windows error " + Marshal.GetLastWin32Error(); } return ok;
        }
        // the field for a usage inside one particular report (the same usage, e.g. Red, sits in several reports)
        bool Set(byte[] r, int type, ushort usage, uint v)
        {
            var x = all.FirstOrDefault(kv => kv.Key == usage && kv.Value.Report == r[0] && kv.Value.Type == type).Value ?? (f.ContainsKey(usage) ? f[usage] : null);
            return x != null && HidP_SetUsageValue(type, PAGE, x.Link, usage, v, pre, r, (uint)r.Length) == OK;
        }
        void Autonomous(bool on)
        {
            Field c; if (!f.TryGetValue(0x71, out c)) return;
            var r = NewReport(c.Type, c.Report); if (r == null) return; Set(r, c.Type, 0x71, on ? 1u : 0u); Send(c.Type, r); controlled = !on;
        }
        void Range(int a, int b, uint col)
        {
            var fr = f[0x61]; var r = NewReport(fr.Type, fr.Report); if (r == null) return;
            Set(r, fr.Type, 0x55, 1); Set(r, fr.Type, 0x61, (uint)a); Set(r, fr.Type, 0x62, (uint)b);
            Set(r, fr.Type, 0x51, col & 0xFF); Set(r, fr.Type, 0x52, (col >> 8) & 0xFF); Set(r, fr.Type, 0x53, (col >> 16) & 0xFF); Set(r, fr.Type, 0x54, 0xFF);
            Send(fr.Type, r);
        }
        void Write()
        {
            var d = Device; var m = d.Mode ?? d.Modes[0];
            if (m.Value == 2) { Autonomous(true); last = null; return; }
            if (!controlled) Autonomous(false);
            var cols = new uint[d.LedCount];
            for (int i = 0; i < cols.Length; i++) cols[i] = m.Value == 0 ? 0 : m.Value == 1 ? (d.Colors.Length > 0 ? d.Colors[0] : 0) : (i < d.Colors.Length ? d.Colors[i] : 0);
            if (cols.All(c => c == cols[0])) { if (last == null || !last.All(c => c == cols[0])) Range(0, cols.Length - 1, cols[0]); }
            else
            {   // runs of equal colors go out as one range each; only lights that changed are sent
                int i = 0;
                while (i < cols.Length)
                {
                    int j = i; while (j + 1 < cols.Length && cols[j + 1] == cols[i]) j++;
                    bool same = last != null && last.Length == cols.Length; for (int k = i; k <= j && same; k++) same = last[k] == cols[i];
                    if (!same) Range(i, j, cols[i]);
                    i = j + 1;
                }
            }
            last = cols;
        }
        public void UpdateMode(int idx, RgbMode m, bool save) { var d = Device; if (idx < 0 || idx >= d.Modes.Count) return; d.Modes[idx] = m.Clone(); d.ActiveMode = idx; Write(); }
        public void UpdateLeds(uint[] colors) { Device.Colors = colors; Write(); }
        public void ResizeZone(int zone, int size) { }
        public string Diagnostics { get { return "HID LampArray " + hid.Vid.ToString("X4") + ":" + hid.Pid.ToString("X4") + " · range report " + f[0x61].Report + (f[0x61].Type == FEATURE ? " (feature)" : " (output)") + " · writes " + Writes + ", failed " + Fails + (Error.Length > 0 ? " · " + Error : ""); } }
        public void Close() { try { Autonomous(true); } catch { } try { HidD_FreePreparsedData(pre); } catch { } hid.Dispose(); }
    }
}
