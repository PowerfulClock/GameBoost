using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace GameBoost
{
    // ================= GameBoost's own RGB engine =================
    // Talks to lighting controllers directly (no OpenRGB, nothing extra to install).

    interface IRgbDriver
    {
        RgbDevice Device { get; }
        void UpdateMode(int idx, RgbMode m, bool save);
        void UpdateLeds(uint[] colors);
        void ResizeZone(int zone, int size);
        void Close();
    }

    // Same calls the UI already uses, routed to the native drivers
    class RgbIo : IDisposable
    {
        readonly List<IRgbDriver> drivers = new List<IRgbDriver>();
        public bool ListChanged; public uint Proto = 6; public bool Connected { get { return true; } }
        public static string LastLog = "";

        public bool Connect(int port = 0)
        {
            var log = new StringBuilder();
            Fusion2Smbus.NeedPawnIo = false;
            try { drivers.AddRange(Fusion2Usb.FindAll(log)); } catch (Exception ex) { log.AppendLine("• Gigabyte USB scan failed: " + ex.Message); }
            log.AppendLine(drivers.Count > 0 ? "• Gigabyte USB lighting chip found (" + drivers.Count + " lighting groups)" : "• No Gigabyte USB lighting chip (normal for older boards)");
            // Older Gigabyte boards (B450 / X470 / Z370 era) have the lighting chip on the SMBus instead of USB
            if (!drivers.Any(d => d is FusionGroup)) { try { var s = Fusion2Smbus.Find(log); if (s != null) drivers.Add(s); } catch (Exception ex) { log.AppendLine("Gigabyte SMBus scan failed: " + ex.Message); } }
            // Graphics card lighting through NVIDIA's own lighting interface (no extra driver needed)
            try { drivers.AddRange(NvIllum.FindAll(log)); } catch (Exception ex) { log.AppendLine("• Graphics card scan failed: " + ex.Message); }
            if (Settings.GetInt("gpuI2cBusy", 0) == 1) { Settings.Set("gpuI2cBad", 1); Settings.Set("gpuI2cBusy", 0); } // last GPU scan never finished: don't try it again
            if (!drivers.Any(d => d.Device.Type == 2) && Settings.GetInt("gpuI2cBad", 0) == 0)
            {
                List<IRgbDriver> found = null; var gl = new StringBuilder();
                var th = new Thread(() => { try { found = GpuRgb.FindAll(gl); } catch (Exception ex) { gl.AppendLine("• Graphics card I2C scan failed: " + ex.Message); } }) { IsBackground = true, Name = "GPU RGB scan" };
                Settings.Set("gpuI2cBusy", 1); th.Start();
                if (!th.Join(3000)) { log.AppendLine("• Graphics card: its lighting chip didn't respond in time, so GameBoost skipped it"); Settings.Set("gpuI2cBad", 1); }
                else { Settings.Set("gpuI2cBusy", 0); lock (gl) log.Append(gl); if (found != null) drivers.AddRange(found); }
            }
            // Keyboards and mice (Corsair, SteelSeries)
            int lamps0 = drivers.Count;
            try { drivers.AddRange(LampArray.FindAll(log)); } catch (Exception ex) { log.AppendLine("• Dynamic Lighting scan failed: " + ex.Message); }
            bool lenovoLamp = drivers.Skip(lamps0).Any(x => x.Device.Vendor == "Lenovo");
            if (!lenovoLamp) { try { drivers.AddRange(LenovoTower.FindAll(log)); } catch (Exception ex) { log.AppendLine("• Lenovo lighting scan failed: " + ex.Message); } }
            try { drivers.AddRange(Periph.FindAll(log)); } catch (Exception ex) { log.AppendLine("• Keyboard / mouse scan failed: " + ex.Message); }
            // RGB memory (ENE controllers: G.Skill Trident Z / Neo / Royal and others) on the same SMBus
            if (CpuTemp.Installed)
            {
                try { if (Fusion2Smbus.Shared == null) Fusion2Smbus.Shared = Smbus.Open(); if (Fusion2Smbus.Shared != null) { var ram = EneDram.FindAll(Fusion2Smbus.Shared, log).OfType<EneDram>().ToList();
                    foreach (var kit in ram.GroupBy(x => x.Device.Name.Split(new[] { "  (stick" }, StringSplitOptions.None)[0] + "|" + x.Device.LedCount))
                    {
                        var l = kit.ToList(); drivers.AddRange(l);
                        if (l.Count > 1)
                        {
                            mirrors[l[0].Device] = l.Skip(1).Select(x => x.Device).ToList();
                            l[0].Device.Name = l[0].Device.Name.Split(new[] { "  (stick" }, StringSplitOptions.None)[0].Trim() + "  (" + l.Count + " sticks)";
                            log.AppendLine("• " + l.Count + " matching RAM sticks linked: every change goes to all of them");
                        }
                    } } }
                catch (Exception ex) { log.AppendLine("• Memory scan failed: " + ex.Message); }
            }
            LastLog = log.ToString();
            return true;
        }
        public List<RgbDevice> Devices()
        {
            ListChanged = false;
            for (int i = 0; i < drivers.Count; i++)
            {
                var d = drivers[i].Device; d.Id = (uint)i;
                if ((d.LedCount >= 4 || d.Type == 2 || d.Type == 5 || d.Type == 6 || d.Vendor == "Lenovo") && d.Modes.Any(x => x.Value == 0xFFFF) && !d.Modes.Any(SoftFx.Is))
                {
                    int off = d.Modes.FindIndex(x => x.Name == "Off"); if (off < 0) off = d.Modes.Count;
                    for (int k = 0; k < SoftFx.All.Length; k++) { if (d.Modes.Any(x => x.Name == SoftFx.All[k].Name)) continue; d.Modes.Insert(off++, SoftFx.Mode(k)); }
                }
            }
            var hidden = new HashSet<RgbDevice>(mirrors.Values.SelectMany(x => x));
            return drivers.Select(d => d.Device).Where(d => !hidden.Contains(d)).ToList();
        }
        IRgbDriver Of(RgbDevice d) { var r = d.Id < drivers.Count ? drivers[(int)d.Id] : null; return r != null && stuck.Contains(r) ? null : r; }
        // A device whose write never returns (asleep wireless receiver, busy chip) must not hold up every other device:
        // each call gets 1.5 s; after that the device is skipped until the next scan.
        readonly HashSet<IRgbDriver> stuck = new HashSet<IRgbDriver>(); string stuckMsg;
        public readonly System.Collections.Concurrent.ConcurrentQueue<string> SlowQ = new System.Collections.Concurrent.ConcurrentQueue<string>();
        List<string> SlowLog { get { return slowProxy ?? (slowProxy = new List<string>()); } } List<string> slowProxy;
        public List<string> TakeSlow() { var l = slowProxy; slowProxy = null; return l ?? new List<string>(); }
        // write / fail counters of the chip behind a device, for the log
        public string Counts(RgbDevice d)
        {
            var r = d.Id < drivers.Count ? drivers[(int)d.Id] : null; Hid h = null;
            if (r is FusionGroup) h = ((FusionGroup)r).Controller.HidDev; else if (r is Periph) h = ((Periph)r).HidDev;
            if (h != null) return h.Writes + "w/" + h.Fails + "f" + (h.Fails > 0 ? " err " + h.LastError : "");
            if (r is EneDram) return ((EneDram)r).Writes + "w/" + ((EneDram)r).Fails + "f";
            if (r is LenovoZone) { var z = (LenovoZone)r; return z.Diagnostics.Split('·').Last().Trim(); }
            if (r is RamKit) return ((RamKit)r).Writes + "w/" + ((RamKit)r).Fails + "f";
            if (r is ZotacV2Gpu) return ((ZotacV2Gpu)r).Writes + "w/" + ((ZotacV2Gpu)r).Fails + "f";
            return "";
        }
        public void Unstick() { lock (stuck) stuck.Clear(); }
        public string StuckNames() { lock (stuck) return string.Join(", ", stuck.Select(x => x.Device.Name)); }
        void Guard(IRgbDriver r, Action a)
        {
            var t = System.Threading.Tasks.Task.Run(a);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            bool done; try { done = t.Wait(4000); } catch (AggregateException ex) { throw ex.InnerException ?? ex; }
            if (sw.ElapsedMilliseconds > 700) SlowLog.Add(r.Device.Name + " took " + sw.ElapsedMilliseconds + " ms");
            if (!done) { lock (stuck) stuck.Add(r); stuckMsg = r.Device.Name + " stopped responding, so GameBoost skips it for now (it gets another try on your next change)."; }
        }
        public RgbDevice Refresh(RgbDevice d) { var r = Of(d); return r != null ? r.Device : d; }
        // ---------- smooth transitions ----------
        // Changing a color or pattern doesn't jump: for ~0.45 s GameBoost drives the device per LED and blends from what it
        // was showing to the new look, then hands over to the final mode. Devices without per-LED control just switch.
        public static bool Smooth = true; public const int FadeMs = 450;
        class Fade { public uint[] From, Target; public System.Diagnostics.Stopwatch Clock; public int Idx; public RgbMode Mode; public bool Save; }
        readonly Dictionary<RgbDevice, Fade> fades = new Dictionary<RgbDevice, Fade>();
        readonly Dictionary<RgbDevice, uint[]> shown = new Dictionary<RgbDevice, uint[]>();
        public bool Fading { get { return fades.Count > 0; } }
        public bool IsFading(RgbDevice d) { return fades.ContainsKey(d); }
        static int DirectIdx(RgbDevice d) { return d.Modes.FindIndex(x => x.Value == 0xFFFF); }
        static uint[] StaticLook(RgbDevice d, RgbMode m, uint[] leds)
        {
            int n = Math.Max(1, d.LedCount); var a = new uint[n];
            if (m.Name == "Off" || (m.Value == 0 && m.Flags == 0)) return a;
            if (m.ModeColors && m.ColorMode == 2 && m.Colors.Count > 0) { uint c = m.Colors[0]; if (m.HasBrightness && m.BrMax > m.BrMin) c = Rgb.Scale(c, (int)((m.Brightness - m.BrMin) * 100 / (m.BrMax - m.BrMin))); for (int i = 0; i < n; i++) a[i] = c; return a; }
            for (int i = 0; i < n; i++) a[i] = leds != null && leds.Length > 0 ? leds[Math.Min(i, leds.Length - 1)] : 0;
            return a;
        }
        static bool Renderable(RgbMode m) { return SoftFx.Is(m) || m.Value == 0xFFFF || m.Name == "Off" || m.Name == "Static" || m.Name == "Direct"; }
        void Remember(RgbDevice d, uint[] c) { if (c != null && c.Length > 0) shown[d] = (uint[])c.Clone(); }
        bool StartFade(RgbDevice d, IRgbDriver r, int idx, RgbMode m, bool save)
        {
            if (!Smooth || d.LedCount <= 0 || !Renderable(m)) return false;
            int di = DirectIdx(d); if (di < 0) return false;
            uint[] from; Fade cur;
            if (fades.TryGetValue(d, out cur)) from = (uint[])d.Colors.Clone(); // already mid-fade: continue from the colors on screen now
            else if (!shown.TryGetValue(d, out from)) return false;
            if (from.Length != d.LedCount) return false;
            bool wasDirect = cur != null || SoftFx.Is(d.Mode) || (d.Mode != null && d.Mode.Value == 0xFFFF);
            var target = SoftFx.Is(m) ? null : StaticLook(d, m, d.Colors);
            if (!wasDirect)
            {   // put the hardware in per-LED mode showing exactly what it shows now, so the switch itself is invisible
                d.Modes[idx] = m.Clone(); d.Colors = (uint[])from.Clone(); d.Hold = idx; d.ActiveMode = di; var dm = d.Modes[di].Clone();
                try { Guard(r, () => r.UpdateMode(di, dm, false)); } finally { d.ActiveMode = idx; d.Hold = -1; }
            }
            d.Modes[idx] = m.Clone(); d.ActiveMode = idx;
            fades[d] = new Fade { From = from, Target = target, Clock = System.Diagnostics.Stopwatch.StartNew(), Idx = idx, Mode = m.Clone(), Save = save };
            return true;
        }
        // called ~25x a second from the pattern thread (on the RGB worker)
        public void FadeTick(double t)
        {
            foreach (var kv in fades.ToList())
            {
                var d = kv.Key; var f = kv.Value; var r = Of(d); if (r == null) { fades.Remove(d); continue; }
                double k = Math.Min(1, f.Clock.ElapsedMilliseconds / (double)FadeMs), e = k * k * (3 - 2 * k);
                var to = f.Target ?? SoftFx.Frame(d.Mode, d.LedCount, t);
                var frame = new uint[d.LedCount];
                for (int i = 0; i < frame.Length; i++) frame[i] = Blend(i < f.From.Length ? f.From[i] : 0, i < to.Length ? to[i] : 0, e);
                int keep = d.ActiveMode, di = DirectIdx(d); d.Colors = frame;
                d.Hold = keep; d.ActiveMode = di; try { var cs = frame; Guard(r, () => r.UpdateLeds(cs)); } finally { d.ActiveMode = keep; d.Hold = -1; }
                if (k >= 1)
                {
                    fades.Remove(d); Remember(d, to);
                    if (f.Target != null)
                    {
                        if (f.Mode.Value == 0xFFFF) { d.Colors = (uint[])f.Target.Clone(); }
                        else { var fm = f.Mode.Clone(); int fi = f.Idx; d.Colors = (uint[])f.Target.Clone(); Guard(r, () => r.UpdateMode(fi, fm, f.Save)); }
                        if (f.Mode.PerLed) d.Colors = (uint[])f.Target.Clone();
                    }
                }
            }
        }
        static uint Blend(uint a, uint b, double k)
        {
            Func<int, uint> ch = s => (uint)Math.Round(((a >> s) & 0xFF) + ((((b >> s) & 0xFF) - (double)((a >> s) & 0xFF)) * k)) & 0xFF;
            return ch(0) | ch(8) << 8 | ch(16) << 16;
        }

        // RAM lighting sits on the slow SMBus: streaming a pattern frame by frame is choppy and costs CPU. RAM sticks run the
        // matching effect built into their own chip instead (smooth, zero CPU); the app still shows the pattern you picked.
        readonly HashSet<RgbDevice> hwMapped = new HashSet<RgbDevice>();
        public bool IsHw(RgbDevice d) { return hwMapped.Contains(d); }
        bool RamHardware(RgbDevice d, IRgbDriver r, int idx, RgbMode m)
        {
            hwMapped.Remove(d); if (d != null) return false; // RAM runs the same software patterns as the fans (15.8's built-in effects looked different)
            if (!(r is EneDram) || !SoftFx.Is(m)) { hwMapped.Remove(d); return false; }
            uint c1 = m.Colors.Count > 0 ? m.Colors[0] : 0x0000FF, c2 = m.Colors.Count > 1 ? m.Colors[1] : 0;
            string hw; Func<int, uint> led;
            switch (m.Name)
            {
                case "Rainbow Wave": hw = "Rainbow Wave"; led = i => 0; break;
                case "Rainbow Cycle": hw = "Spectrum Cycle"; led = i => 0; break;
                case "Breathing Rainbow": hw = "Spectrum Cycle Breathing"; led = i => 0; break;
                case "Aurora": hw = "Spectrum Cycle Wave"; led = i => 0; break;
                case "Color Wave": case "Ocean": hw = "Chase Fade"; led = i => i % 2 == 0 ? c1 : c2; break;
                case "Comet": case "Meteor Rain": hw = "Chase Fade"; led = i => c1; break;
                case "Theater Chase": hw = "Chase"; led = i => i % 3 == 0 ? c1 : c2; break;
                case "Heartbeat": case "Fire": hw = "Breathing"; led = i => c1; break;
                case "Twinkle": hw = "Random Flicker"; led = i => c1; break;
                case "Police": hw = "Flashing"; led = i => i < d.LedCount / 2 ? c1 : c2; break;
                case "Color Strobe": hw = "Flashing"; led = i => c1; break;
                default: hw = "Spectrum Cycle"; led = i => c1; break;
            }
            int hi = d.Modes.FindIndex(x => x.Name == hw); if (hi < 0) { hwMapped.Remove(d); return false; }
            var hm = d.Modes[hi].Clone();
            if (hm.HasSpeed) hm.Speed = (uint)Math.Round(4 - 4 * Math.Max(0, Math.Min(100, m.Speed)) / 100.0); // ENE: 4 = slow ... 0 = fast
            var cols = new uint[d.LedCount]; for (int i = 0; i < cols.Length; i++) { uint c = led(i); cols[i] = m.HasBrightness ? Rgb.Scale(c, (int)m.Brightness) : c; }
            fades.Remove(d);
            var keepCols = d.Colors; d.Colors = cols; d.ActiveMode = hi;
            Guard(r, () => r.UpdateMode(hi, hm, false));
            d.Colors = cols; d.Modes[idx] = m.Clone(); d.ActiveMode = idx; hwMapped.Add(d); shown.Remove(d);
            return true;
        }
        // Linked RAM sticks: the app shows one, and every command to it is repeated on the others with the same settings
        readonly Dictionary<RgbDevice, List<RgbDevice>> mirrors = new Dictionary<RgbDevice, List<RgbDevice>>();
        void Mirror(RgbDevice d, Action<RgbDevice> a) { List<RgbDevice> l; if (mirrors.TryGetValue(d, out l)) foreach (var s in l) { try { a(s); } catch { } } }
        public void UpdateMode(RgbDevice d, int idx, RgbMode m, bool save = false)
        {
            UpdateModeOne(d, idx, m, save);
            Mirror(d, s => { int si = s.Modes.FindIndex(x => x.Name == m.Name); if (si < 0) return; s.Colors = d.Colors.Length == s.LedCount ? (uint[])d.Colors.Clone() : s.Colors; UpdateModeOne(s, si, m.Clone(), save); });
        }
        void UpdateModeOne(RgbDevice d, int idx, RgbMode m, bool save)
        {
            var r = Of(d); if (r == null) return;
            if (RamHardware(d, r, idx, m)) return;
            if (StartFade(d, r, idx, m, save)) return;
            fades.Remove(d);
            if (SoftFx.Is(m))
            {   // switch the hardware to per-LED control; GameBoost animates the pattern
                int di = d.Modes.FindIndex(x => x.Value == 0xFFFF); if (di < 0) return;
                d.Hold = idx; d.ActiveMode = di; var dm = d.Modes[di].Clone(); try { Guard(r, () => r.UpdateMode(di, dm, false)); } finally { d.Modes[idx] = m.Clone(); d.ActiveMode = idx; d.Hold = -1; } return;
            }
            var mc = m.Clone(); Guard(r, () => r.UpdateMode(idx, mc, save)); d.Modes[idx] = m.Clone(); d.ActiveMode = idx;
            if (Renderable(m) && d.LedCount > 0) Remember(d, StaticLook(d, m, d.Colors)); else shown.Remove(d);
        }
        public void UpdateLeds(RgbDevice d, uint[] colors)
        {
            UpdateLedsOne(d, colors);
            Mirror(d, s => { if (s.LedCount == colors.Length) UpdateLedsOne(s, colors); });
        }
        void UpdateLedsOne(RgbDevice d, uint[] colors)
{
            var r = Of(d); if (r == null) return;
            if (hwMapped.Contains(d) && SoftFx.Is(d.Mode)) return; // the stick's own chip is animating it
            Fade f; if (fades.TryGetValue(d, out f)) { if (f.Target != null && !SoftFx.Is(d.Mode)) f.Target = StaticLook(d, d.Mode, colors); return; } // the fade draws it
            d.Colors = (uint[])colors.Clone(); Remember(d, d.Colors);
            if (SoftFx.Is(d.Mode)) { int keep = d.ActiveMode, di = d.Modes.FindIndex(x => x.Value == 0xFFFF); if (di < 0) return; d.Hold = keep; d.ActiveMode = di; try { var cs = d.Colors; Guard(r, () => r.UpdateLeds(cs)); } finally { d.ActiveMode = keep; d.Hold = -1; } }
            else { var cs = d.Colors; Guard(r, () => r.UpdateLeds(cs)); }
        }
        public void ResizeZone(RgbDevice d, int zone, int size) { var r = Of(d); if (r != null) r.ResizeZone(zone, size); }
        public void SetCustomMode(RgbDevice d) { }
        public string Diag(RgbDevice d) { var r = Of(d); return r is FusionGroup ? ((FusionGroup)r).Controller.Diagnostics : r is Fusion2Smbus ? ((Fusion2Smbus)r).Diagnostics : r is RamKit ? ((RamKit)r).Diagnostics : r is EneDram ? ((EneDram)r).Diagnostics : r is NvIllum ? ((NvIllum)r).Diagnostics : r is Periph ? ((Periph)r).Diagnostics : r is GbFusion2Gpu ? ((GbFusion2Gpu)r).Diagnostics : r is GbFusionGpu ? ((GbFusionGpu)r).Diagnostics : r is LenovoZone ? ((LenovoZone)r).Diagnostics : r is LampArray ? ((LampArray)r).Diagnostics : r is ZotacV2Gpu ? ((ZotacV2Gpu)r).Diagnostics : ""; }
        // Returns a problem description if any lighting command was refused since the last check
        int smbSeen;
        public string TakeProblem()
        {
            if (stuckMsg != null) { var s = stuckMsg; stuckMsg = null; return s; }
            foreach (var d in drivers.OfType<FusionGroup>().Select(g => g.Controller).Distinct()) { var p = d.TakeProblem(); if (p != null) return p; }
            foreach (var d in drivers.OfType<Fusion2Smbus>()) if (d.Fails != smbSeen) { smbSeen = d.Fails; return "The motherboard's lighting chip didn't accept " + d.Fails + " SMBus write" + (d.Fails == 1 ? "" : "s") + "."; }
            return null;
        }
        public void Poll() { }
        public void Dispose() { foreach (var d in drivers) { try { d.Close(); } catch { } } drivers.Clear(); }
    }

    // ---------------- raw HID feature reports ----------------
    class Hid : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)] struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }
        [StructLayout(LayoutKind.Sequential)] struct HIDD_ATTRIBUTES { public int Size; public ushort VendorID, ProductID, VersionNumber; }
        [StructLayout(LayoutKind.Sequential)] struct HIDP_CAPS { public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength; [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved; public ushort a, b, c, d, e, f, g, h, i, j; }
        [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid g);
        [DllImport("hid.dll")] static extern bool HidD_GetAttributes(SafeFileHandle h, ref HIDD_ATTRIBUTES a);
        [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr p);
        [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr p);
        [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr p, ref HIDP_CAPS c);
        [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_SetFeature(SafeFileHandle h, byte[] b, int len);
        [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_GetFeature(SafeFileHandle h, byte[] b, int len);
        [DllImport("setupapi.dll", SetLastError = true)] static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr e, IntPtr w, int flags);
        [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiEnumDeviceInterfaces(IntPtr h, IntPtr d, ref Guid g, int i, ref SP_DEVICE_INTERFACE_DATA data);
        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr h, ref SP_DEVICE_INTERFACE_DATA data, IntPtr detail, int size, out int req, IntPtr info);
        [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern SafeFileHandle CreateFile(string n, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr t);

        public string Path; public ushort Vid, Pid, UsagePage, Usage; public int FeatureLen, OutputLen, Interface = -1; SafeFileHandle h; readonly object lk = new object(); public SafeFileHandle Handle { get { return h; } } public object Sync { get { return lk; } }
        public int Writes, Fails, LastError;

        public static List<Hid> Enumerate(Func<ushort, ushort, bool> wanted)
        {
            var list = new List<Hid>(); Guid g; HidD_GetHidGuid(out g);
            IntPtr set = SetupDiGetClassDevs(ref g, IntPtr.Zero, IntPtr.Zero, 0x12); if (set == new IntPtr(-1)) return list;
            try
            {
                for (int i = 0; ; i++)
                {
                    var d = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DATA)) };
                    if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref g, i, ref d)) break;
                    int req; SetupDiGetDeviceInterfaceDetail(set, ref d, IntPtr.Zero, 0, out req, IntPtr.Zero);
                    IntPtr buf = Marshal.AllocHGlobal(req + 8);
                    try
                    {
                        Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                        if (!SetupDiGetDeviceInterfaceDetail(set, ref d, buf, req, out req, IntPtr.Zero)) continue;
                        string path = Marshal.PtrToStringUni(buf + 4);
                        var m = System.Text.RegularExpressions.Regex.Match(path ?? "", "vid_([0-9a-f]{4})&pid_([0-9a-f]{4})", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                        if (!m.Success) continue;
                        ushort vid = Convert.ToUInt16(m.Groups[1].Value, 16), pid = Convert.ToUInt16(m.Groups[2].Value, 16);
                        if (!wanted(vid, pid)) continue;
                        var hd = new Hid { Path = path, Vid = vid, Pid = pid };
                        var mi = System.Text.RegularExpressions.Regex.Match(path, "mi_([0-9a-f]{2})", System.Text.RegularExpressions.RegexOptions.IgnoreCase); if (mi.Success) hd.Interface = Convert.ToInt32(mi.Groups[1].Value, 16);
                        if (hd.Open()) list.Add(hd);
                    }
                    finally { Marshal.FreeHGlobal(buf); }
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
            return list;
        }

        bool Open()
        {
            h = CreateFile(Path, 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (h.IsInvalid) return false;
            IntPtr pp;
            if (HidD_GetPreparsedData(h, out pp))
            {
                var caps = new HIDP_CAPS { Reserved = new ushort[17] };
                if (HidP_GetCaps(pp, ref caps) == 0x00110000) { UsagePage = caps.UsagePage; Usage = caps.Usage; FeatureLen = caps.FeatureReportByteLength; OutputLen = caps.OutputReportByteLength; }
                HidD_FreePreparsedData(pp);
            }
            return true;
        }
        // buf[0] is the report ID
        public virtual bool SetFeature(byte[] data)
        {
            lock (lk)
            {
                var b = new byte[FeatureLen > 0 ? FeatureLen : data.Length]; Array.Copy(data, b, Math.Min(data.Length, b.Length));
                bool ok = HidD_SetFeature(h, b, b.Length); Writes++;
                if (!ok) { Fails++; LastError = Marshal.GetLastWin32Error(); }
                return ok;
            }
        }
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool WriteFile(SafeFileHandle h, byte[] b, int n, out int written, IntPtr ov);
        // Output report (hid_write); buf[0] is the report ID, padded to the device's output report size
        public virtual bool Write(byte[] data)
        {
            lock (lk)
            {
                var b = new byte[OutputLen > 0 ? OutputLen : data.Length]; Array.Copy(data, b, Math.Min(data.Length, b.Length));
                int w; bool ok = WriteFile(h, b, b.Length, out w, IntPtr.Zero); Writes++;
                if (!ok) { Fails++; LastError = Marshal.GetLastWin32Error(); }
                return ok;
            }
        }
        public virtual byte[] GetFeature(byte reportId)
        {
            lock (lk)
            {
                var b = new byte[FeatureLen > 0 ? FeatureLen : 64]; b[0] = reportId;
                if (HidD_GetFeature(h, b, b.Length)) return b.Length >= 64 ? b : b.Concat(new byte[64 - b.Length]).ToArray();
                LastError = Marshal.GetLastWin32Error(); return null;
            }
        }
        public void Dispose() { try { if (h != null) h.Dispose(); } catch { } }
    }

    class FusionGroup : IRgbDriver
    {
        readonly Fusion2Usb ctl; public readonly List<Fusion2Usb.Z> Zones; public RgbDevice Device { get; private set; }
        public FusionGroup(Fusion2Usb c, List<Fusion2Usb.Z> zs, string name, int type) { ctl = c; Zones = zs; Device = c.NewDevice(name, type, zs); c.SyncZones(this); }
        public void UpdateMode(int idx, RgbMode m, bool save) { if (idx < 0 || idx >= Device.Modes.Count) return; Device.Modes[idx] = m.Clone(); Device.ActiveMode = idx; ctl.ApplyMode(this, m, save); }
        public void UpdateLeds(uint[] colors) { Device.Colors = colors; ctl.ApplyLeds(this); }
        public void ResizeZone(int zone, int size) { ctl.Resize(this, zone, size); }
        public void Close() { ctl.Close(); }
        public Fusion2Usb Controller { get { return ctl; } }
    }

    // ---------------- Gigabyte RGB Fusion 2 (USB controller on Gigabyte/AORUS motherboards) ----------------
    // Drives the board's onboard lighting, the 12V RGB headers (LED_C / LED_CPU) and the addressable D_LED / ARGB headers
    // where case fans, coolers and strips plug in. Board zone layouts come from OpenRGB's community-collected list.
    class Fusion2Usb : IRgbDriver
    {
        public Hid HidDev { get { return hid; } }
        // The IT5702 / IT8297 is busy for a moment after an apply (0x28): packets sent right then are acknowledged by Windows
        // but dropped by the chip. Single changes never hit this; "All devices" did (several groups back to back), so the
        // lights kept their old colors. Every packet now waits until the chip has had time to finish the last apply.
        readonly System.Diagnostics.Stopwatch sinceApply = System.Diagnostics.Stopwatch.StartNew(); bool applyPending;
        bool Send(byte[] b)
        {
            if (applyPending) { long w = 60 - sinceApply.ElapsedMilliseconds; if (w > 0) Thread.Sleep((int)w); applyPending = false; }
            bool ok = hid.SetFeature(b);
            if (b.Length > 1 && b[1] == 0x28) { applyPending = true; sinceApply.Restart(); }
            return ok;
        }
        const byte RID = 0xCC;
        readonly Hid hid; readonly ushort pid; byte deviceNum, cmdFlags, stripDetect; uint calStrip0, calStrip1, calStrip2, calStrip3, calMain, effMask; int effectDisabled = -1;
        readonly int[] argbCount = new int[6]; public RgbDevice Device { get; private set; }
        public class Z { public string Name; public int Idx; public bool Argb; public int Count; }
        string layoutName = "", fw = "", product = "";
        int seenFails;
        public string TakeProblem()
        {
            if (hid.Fails == seenFails) return null; seenFails = hid.Fails;
            return "Windows refused " + hid.Fails + " lighting command" + (hid.Fails == 1 ? "" : "s") + " to the Gigabyte controller (error " + hid.LastError + (hid.LastError == 5 ? ": access denied, another program has it locked" : hid.LastError == 31 || hid.LastError == 1 ? ": the controller rejected the command format" : "") + ").";
        }
        public string Diagnostics { get { return "Controller 048D:" + pid.ToString("X4") + " #" + deviceNum + " · " + product + " · firmware " + fw + " · layout: " + layoutName + " · flags " + cmdFlags.ToString("X2") + "/" + stripDetect + " · report " + hid.FeatureLen + " bytes · writes " + hid.Writes + ", failed " + hid.Fails + (hid.Fails > 0 ? " (Windows error " + hid.LastError + ")" : ""); } }
        readonly List<Z> zones = new List<Z>();
        static readonly ushort[] Pids = { 0x8297, 0x8950, 0x5702, 0x5711 };

        public static List<IRgbDriver> FindAll(StringBuilder log)
        {
            var list = new List<IRgbDriver>();
            foreach (var h in Hid.Enumerate((v, p) => v == 0x048D && Pids.Contains(p)))
            {
                if (h.UsagePage != 0xFF89 || h.Usage != 0xCC) { h.Dispose(); continue; }
                try { var d = new Fusion2Usb(h, h.Pid); if (d.Groups.Count > 0) list.AddRange(d.Groups); else h.Dispose(); }
                catch (Exception ex) { log.AppendLine("Gigabyte controller init failed: " + ex.Message); h.Dispose(); }
            }
            return list;
        }

        Fusion2Usb(Hid h, ushort pid)
        {
            hid = h; this.pid = pid;
            if (!ReadInfo()) return;
            if ((cmdFlags & 0x02) != 0) Cc(0x48, 0);   // take the controller over from Windows Dynamic Lighting
            for (byte r = 0x20; r <= 0x27; r++) Cc(r, 0, 0);
            if (pid == 0x5711) for (byte r = 0x90; r <= 0x92; r++) Cc(r, 0, 0);
            ApplyFast(); Cc(0x31, 0);                    // no music "beat" mode
            BuildDevice();
        }

        bool Cc(byte a, byte b = 0, byte c = 0) { var buf = new byte[64]; buf[0] = RID; buf[1] = a; buf[2] = b; buf[3] = c; return Send(buf); }

        bool ReadInfo()
        {
            Cc(0x60, 0); var r = hid.GetFeature(RID); if (r == null || r.Length < 64) return false;
            deviceNum = r[2]; stripDetect = r[3]; cmdFlags = r[11];
            fw = r[4] + "." + r[5] + "." + r[6] + "." + r[7]; product = Encoding.ASCII.GetString(r, 12, 28).Split('\0')[0].Trim();
            argbCount[0] = r[8] & 15; argbCount[1] = r[8] >> 4; argbCount[2] = r[9] & 15; argbCount[3] = r[9] >> 4; argbCount[4] = r[10] & 15; argbCount[5] = r[10] >> 4;
            calStrip0 = BitConverter.ToUInt32(r, 44); calStrip1 = BitConverter.ToUInt32(r, 48); calMain = BitConverter.ToUInt32(r, 52);
            if (pid == 0x5711) { Cc(0x61, 0); var c = hid.GetFeature(RID); if (c != null && c.Length >= 20) { calStrip2 = BitConverter.ToUInt32(c, 4); calStrip3 = BitConverter.ToUInt32(c, 8); } }
            return true;
        }

        // Board-specific zone names (I/O Cover, LED_CPU, LED_C1, D_LED1 ...) by motherboard model
        static List<string> layouts;
        static string BoardName()
        {
            try { using (var s = new System.Management.ManagementObjectSearcher("SELECT Product FROM Win32_BaseBoard")) foreach (System.Management.ManagementObject o in s.Get()) return ((o["Product"] as string) ?? "").Trim(); } catch { }
            return "";
        }
        void BuildDevice()
        {
            if (layouts == null)
            {
                layouts = new List<string>();
                try { using (var s = typeof(Fusion2Usb).Assembly.GetManifestResourceStream("gb_layouts.gz")) using (var gz = new GZipStream(s, CompressionMode.Decompress)) using (var rd = new StreamReader(gz)) { string l; while ((l = rd.ReadLine()) != null) layouts.Add(l); } } catch { }
            }
            string board = BoardName();
            Func<string, string[]> find = n => layouts.Select(l => l.Split('|')).FirstOrDefault(p => p.Length == 4 && p[0].Equals(n, StringComparison.OrdinalIgnoreCase) && p[1] == deviceNum.ToString());
            var lay = find(board) ?? layouts.Select(l => l.Split('|')).FirstOrDefault(p => p.Length == 4 && p[0].Equals(board, StringComparison.OrdinalIgnoreCase));
            if (lay == null && pid != 0x5711 && pid != 0x8950)
            {
                // Board not in the list: use the layout these controllers almost always have (what RGB Fusion shows as
                // 5 single areas plus two digital D_LED headers), with the names most Gigabyte boards use for each slot
                lay = new[] { "Standard Gigabyte layout", "0", "5F", "0,1,1,I/O Cover;1,1,1,LED_C1 (12V RGB header, often the CPU cooler);2,1,1,LED_CPU / Chipset;3,1,1,PCI-E Accent;4,1,1,LED_C2 (12V RGB header);5,0,1024,D_LED1 (case fans / ARGB);6,0,1024,D_LED2 (case fans / ARGB)" };
            }
            if (lay == null)
            {
                string generic = pid == 0x5711 ? (deviceNum == 1 ? "GENERIC IT5711 MCU1 LAYOUT" : "GENERIC IT5711 LAYOUT") : pid == 0x8950 ? "GENERIC IT82950 LAYOUT" : deviceNum == 1 ? "GENERIC IT8297/IT5702 MCU1 LAYOUT" : "GENERIC IT8297/IT5702 LAYOUT";
                lay = layouts.Select(l => l.Split('|')).FirstOrDefault(p => p.Length == 4 && p[0] == generic) ?? new[] { generic, "0", "5F", "5,0,1024,D_LED1;6,0,1024,D_LED2;0,1,1,LED 1;1,1,1,LED 2;2,1,1,LED 3;3,1,1,LED 4;4,1,1,LED 5" };
            }
            effMask = Convert.ToUInt32(lay[2], 16); layoutName = lay[0] + (board.Length > 0 && !lay[0].Equals(board, StringComparison.OrdinalIgnoreCase) ? " (board \"" + board + "\" not in list)" : "");
            foreach (var z in lay[3].Split(';'))
            {
                var p = z.Split(new[] { ',' }, 4); if (p.Length < 4) continue;
                int idx = int.Parse(p[0]), max = int.Parse(p[2]); string name = p[3].StartsWith("Name for") ? "Onboard " + p[3].Substring(9) : p[3];
                bool argb = max > 1;
                int saved = Settings.GetInt("gbled_" + deviceNum + "_" + idx, -1);
                zones.Add(new Z { Name = name, Idx = idx, Argb = argb, Count = argb ? (saved > 0 && (saved != 32 || Settings.GetInt("gbled_user", 0) == 1) ? Math.Min(saved, max) : Math.Min(120, max)) : 1 }); // unknown length: 120 covers fans + a case strip chained on one header (32 left the end of longer chains unlit)
            }
            // Gen2 ARGB headers can count their own LEDs (fans and strips identify themselves)
            if (deviceNum == 0 && (pid == 0x5702 || pid == 0x5711 || pid == 0x8950) && (cmdFlags & 1) != 0 && stripDetect == 1) AutoCountLeds(); else if (zones.Any(x => x.Argb)) SetLedCount();

            BuildGroups(board);
        }

        // One device per thing you'd want to color separately: each fan header, each 12V/CPU header, and the board's own lights
        public readonly List<FusionGroup> Groups = new List<FusionGroup>();
        void BuildGroups(string board)
        {
            var onboard = zones.Where(z => !z.Argb && !(z.Name.StartsWith("LED_C") || z.Name.IndexOf("CPU", StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
            foreach (var z in zones.Where(z => z.Argb)) Groups.Add(new FusionGroup(this, new List<Z> { z }, "Case fans · " + z.Name.Split(' ')[0], 15));
            foreach (var z in zones.Where(z => !z.Argb && (z.Name.StartsWith("LED_C") || z.Name.IndexOf("CPU", StringComparison.OrdinalIgnoreCase) >= 0)))
                Groups.Add(new FusionGroup(this, new List<Z> { z }, (z.Name.StartsWith("LED_C1") ? "CPU cooler header · " : z.Name.IndexOf("CPU", StringComparison.OrdinalIgnoreCase) >= 0 ? "CPU area · " : "RGB header · ") + z.Name.Split(' ')[0], z.Name.IndexOf("CPU", StringComparison.OrdinalIgnoreCase) >= 0 || z.Name.StartsWith("LED_C1") ? 3 : 4));
            if (onboard.Count > 0) Groups.Add(new FusionGroup(this, onboard, (board.Length > 0 ? board : "Gigabyte motherboard") + " lights", 0));
            Device = Groups.Count > 0 ? Groups[0].Device : null;
        }
        internal RgbDevice NewDevice(string name, int type, List<Z> zs)
        {
            var dev = new RgbDevice { Type = type, Name = name, Vendor = "Gigabyte", Desc = "RGB Fusion 2 USB", Location = "USB 048D:" + pid.ToString("X4") + " #" + deviceNum + " " + string.Join(",", zs.Select(z => z.Idx)) };
            Func<string, uint, uint, uint, uint, uint, uint, uint, RgbMode> M = (n, val, flags, smin, smax, bmax, cmin, cmax) => new RgbMode { Name = n, Value = (int)val, Flags = flags, SpeedMin = smin, SpeedMax = smax, Speed = smin == smax ? 0u : 4u, BrMin = 0, BrMax = bmax, Brightness = bmax, ColMin = cmin, ColMax = cmax, ColorMode = cmax > 0 ? 2u : 0u, Colors = cmax > 0 ? new List<uint> { 0xFF0000 } : new List<uint>() };
            const uint SPEED = 1, BRIGHT = 16, PERLED = 32, MODECOL = 64, RANDOM = 128, SAVE = 256;
            dev.Modes.Add(M("Static", 1, MODECOL | BRIGHT | SAVE, 0, 0, 255, 1, 1));
            if ((effMask & 0x001) != 0) dev.Modes.Add(M("Breathing", 2, SPEED | MODECOL | BRIGHT | RANDOM | SAVE, 9, 0, 100, 1, 1));
            if ((effMask & 0x008) != 0) dev.Modes.Add(M("Flashing", 3, SPEED | MODECOL | BRIGHT | RANDOM | SAVE, 9, 0, 255, 1, 1));
            if ((effMask & 0x040) != 0) dev.Modes.Add(M("Double Flash", 15, SPEED | MODECOL | BRIGHT | RANDOM | SAVE, 9, 0, 255, 1, 1));
            if ((effMask & 0x004) != 0) dev.Modes.Add(M("Color Cycle", 4, SPEED | BRIGHT | SAVE, 9, 0, 255, 0, 0));
            if ((effMask & 0x020) != 0 && zs.Any(z => z.Argb)) dev.Modes.Add(M("Wave (hardware)", 6, SPEED | BRIGHT | SAVE, 9, 0, 255, 0, 0));
            if ((effMask & 0x010) != 0) dev.Modes.Add(M("Random", 8, BRIGHT | SAVE, 0, 0, 255, 0, 0));
            dev.Modes.Add(new RgbMode { Name = zs.Any(z => z.Argb) ? "Custom (each LED)" : "Custom", Value = 0xFFFF, Flags = PERLED, ColorMode = 1 });
            dev.Modes.Add(new RgbMode { Name = "Off", Value = 0, Flags = 0 });
            dev.ActiveMode = 0;
            return dev;
        }
        internal void SyncZones(FusionGroup g)
        {
            var d = g.Device; d.Zones = g.Zones.Select(z => new RgbZone { Name = z.Name, Type = z.Argb ? 1 : 0, Min = z.Argb ? 1u : 1u, Max = z.Argb ? (pid == 0x5711 || pid == 0x8950 ? 256u : 1024u) : 1u, Count = (uint)z.Count }).ToList();
            int n = g.Zones.Sum(z => z.Count); var old = d.Colors ?? new uint[0]; d.Colors = new uint[n];
            for (int i = 0; i < n; i++) d.Colors[i] = i < old.Length ? old[i] : 0x0000FF;
            d.LedCount = n;
        }

        void AutoCountLeds()
        {
            int slots = pid == 0x5711 ? 4 : 2; byte[] delta = { 4, 5, 0, 1 };
            for (int s = 0; s < slots; s++)
            {
                var z = zones.FirstOrDefault(x => x.Argb && x.Idx == 5 + s); if (z == null || Settings.GetInt("gbled_" + deviceNum + "_" + z.Idx, -1) > 0) continue;
                byte scan = (byte)(0x38 + delta[s]);
                if (!Cc(scan, 0, 0)) continue; Thread.Sleep(700);
                if (!Cc((byte)(scan + 2), 0, 0)) continue;
                var r = hid.GetFeature(RID); if (r == null) continue;
                int segs = Math.Min(15, (int)r[1]), total = 0;
                for (int k = 0; k < segs; k++) total += r[2 + k * 2] | (r[3 + k * 2] << 8);
                if (total > 0 && total <= 1024) z.Count = total;
            }
            if (zones.Any(x => x.Argb)) { SetLedCount(); Cc(0x47, 0); }
        }

        static int CountEnum(int c) { return c <= 32 ? 0 : c <= 64 ? 1 : c <= 256 ? 2 : c <= 512 ? 3 : 4; }
        void SetLedCount()
        {
            var c = new int[6]; foreach (var z in zones.Where(x => x.Argb)) { int slot = z.Idx - 5; if (slot >= 0 && slot < 6) c[slot] = CountEnum(z.Count); }
            var b = new byte[64]; b[0] = RID; b[1] = 0x34; b[2] = (byte)((c[1] << 4) | c[0]); b[3] = (byte)((c[3] << 4) | c[2]); b[4] = (byte)((c[5] << 4) | c[4]);
            Send(b);
        }

        static int Bit(int hdr) { return hdr == 6 ? 0x02 : hdr == 7 ? 0x08 : hdr == 8 ? 0x10 : hdr == 9 ? 0x20 : hdr == 10 ? 0x40 : 0x01; }
        void BuiltinEffects(int hdr, bool enable)
        {
            int baseMask = effectDisabled < 0 ? 0 : effectDisabled, n = enable ? baseMask & ~Bit(hdr) : baseMask | Bit(hdr);
            if (effectDisabled >= 0 && n == effectDisabled) return;
            effectDisabled = n; Cc(0x32, (byte)n); Thread.Sleep(50);
        }

        uint zoneMask;
        void Effect(int led, int mode, uint speed, uint bright, bool random, uint rgb)
        {
            var b = new byte[64]; b[0] = RID;
            uint z0; byte header;
            if (led < 8) { z0 = 1u << led; header = (byte)(0x20 + led); } else { z0 = 1u << led; header = (byte)(0x90 + led - 8); }
            zoneMask |= z0;
            b[1] = header; BitConverter.GetBytes(z0).CopyTo(b, 2);
            b[11] = (byte)mode; b[12] = (byte)Math.Min(255, bright); b[13] = 0;
            uint bgr = ((rgb & 0xFF) << 16) | (rgb & 0xFF00) | ((rgb >> 16) & 0xFF); // packed R|G<<8|B<<16  ->  0x00RRGGBB
            BitConverter.GetBytes(bgr).CopyTo(b, 14);
            ushort p0 = 0, p1 = 0, p2 = 0, p3 = 0; byte a0 = (byte)(random ? 7 : 0), a1 = 0, a2 = 0;
            switch (mode)
            {
                case 2: p0 = (ushort)(speed <= 6 ? 400 + speed * 100 : 1000 + (speed - 6) * 200); p1 = p0; p2 = 200; break;
                case 15: b[11] = 3; a1 = 1; a2 = 2; p0 = 100; p1 = 100; p2 = (ushort)(speed * 200 + 700); break;
                case 3: p0 = 100; p1 = 100; p2 = (ushort)(speed * 200 + 700); break;
                case 4: p0 = (ushort)(speed * 100 + 300 + (speed > 8 ? 1300 * (speed - 8) : 0)); p1 = (ushort)(p0 - 200); a0 = 7; break;
                case 6: p0 = (ushort)(((speed + 1) * (speed + 1) + (speed + 1) + 10) * 5 / 2); a0 = 7; a1 = 1; break;
                case 8: p0 = 100; a0 = 1; a1 = 5; break;
            }
            BitConverter.GetBytes(p0).CopyTo(b, 22); BitConverter.GetBytes(p1).CopyTo(b, 24); BitConverter.GetBytes(p2).CopyTo(b, 26); BitConverter.GetBytes(p3).CopyTo(b, 28);
            b[30] = a0; b[31] = a1; b[32] = a2;
            Send(b);
        }
        void Apply() { if (zoneMask == 0) return; /* an apply with no zones selected blanks the lights */ var b = new byte[64]; b[0] = RID; b[1] = 0x28; BitConverter.GetBytes(zoneMask).CopyTo(b, 2); zoneMask = 0; Send(b); }
        void ApplyFast() { Cc(0x28, 0xFF, (byte)(pid == 0x5711 ? 0x07 : 0x00)); }

        void StripColors(int hdr, uint[] colors, int start, int count)
        {
            byte header = hdr == 6 ? (byte)0x59 : hdr == 7 ? (byte)0x62 : hdr == 8 ? (byte)0x63 : (byte)0x58;
            uint cal = hdr == 6 ? calStrip1 : hdr == 7 ? calStrip2 : hdr == 8 ? calStrip3 : calStrip0;
            int bo_r = (int)(cal >> 16) & 0xFF, bo_g = (int)(cal >> 8) & 0xFF, bo_b = (int)cal & 0xFF;
            if (bo_r > 2 || bo_g > 2 || bo_b > 2 || bo_r == bo_g || bo_r == bo_b || bo_g == bo_b) { bo_r = 0; bo_g = 1; bo_b = 2; }
            int sent = 0, k = 0;
            while (k < count)
            {
                int n = Math.Min(19, count - k); var b = new byte[64]; b[0] = RID; b[1] = header;
                BitConverter.GetBytes((ushort)sent).CopyTo(b, 2); b[4] = (byte)(n * 3);
                for (int i = 0; i < n; i++)
                {
                    uint c = colors[start + k + i]; int off = 5 + i * 3;
                    b[off + bo_r] = (byte)(c & 0xFF); b[off + bo_g] = (byte)((c >> 8) & 0xFF); b[off + bo_b] = (byte)((c >> 16) & 0xFF);
                }
                Send(b); sent += n * 3; k += n;
            }
        }

        internal void ApplyMode(FusionGroup g, RgbMode m, bool save)
        {
            var d = g.Device;
            if (m.Value == 0xFFFF) ApplyLeds(g);
            else
            {
                bool off = m.Value == 0; uint col = m.Colors.Count > 0 ? m.Colors[0] : 0; bool random = m.ColorMode == 3;
                foreach (var z in g.Zones)
                {
                    if (z.Argb) { BuiltinEffects(z.Idx, true); Effect(z.Idx, off ? 1 : m.Value, m.Speed, off ? 0 : m.Brightness, random, off ? 0 : col); Apply(); }
                    else Effect(z.Idx, off ? 1 : m.Value, m.Speed, off ? 0 : m.Brightness, random, off ? 0 : col);
                }
                Apply();
            }
            if (save) Cc(0x5E, 0); // keep it in the controller's memory (survives restarts without GameBoost)
        }
        internal void ApplyLeds(FusionGroup g)
        {
            var d = g.Device; var m = d.Mode; if (m != null && m.Value != 0xFFFF) return;
            var colors = d.Colors; int start = 0;
            foreach (var z in g.Zones)
            {
                int st = start; start += z.Count; if (z.Count == 0) continue;
                if (z.Argb) { BuiltinEffects(z.Idx, false); if (st + z.Count <= colors.Length) StripColors(z.Idx, colors, st, z.Count); }
                else if (st < colors.Length) Effect(z.Idx, 1, 0, 255, false, colors[st]);
            }
            Apply();
        }
        internal void Resize(FusionGroup g, int zone, int size)
        {
            if (zone < 0 || zone >= g.Zones.Count || !g.Zones[zone].Argb) return;
            var z = g.Zones[zone]; z.Count = Math.Max(1, Math.Min(pid == 0x5711 || pid == 0x8950 ? 256 : 1024, size));
            Settings.Set("gbled_" + deviceNum + "_" + z.Idx, z.Count);
            SetLedCount(); SyncZones(g);
        }
        // IRgbDriver (only used for the first group's device)
        public void UpdateMode(int idx, RgbMode m, bool save) { }
        public void UpdateLeds(uint[] colors) { }
        public void ResizeZone(int zone, int size) { }
        bool closed; public void Close() { if (!closed) { closed = true; hid.Dispose(); } }
    }
}
