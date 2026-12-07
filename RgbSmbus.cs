using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using LibreHardwareMonitor.PawnIo;

namespace GameBoost
{
    // SMBus access through the PawnIO driver (AMD: PIIX4/FCH, Intel: I801). Shares the standard SMBus mutex with
    // other hardware tools so transfers never collide.
    class Smbus : IDisposable
    {
        PawnIo io; public string Kind = ""; public string Error = "";
        static Mutex mtx;
        const long QUICK = 0, WORD = 3, BLOCK = 5, WRITE = 0;

        public static Smbus Open()
        {
            foreach (var name in new[] { "SmbusPIIX4.bin", "SmbusI801.bin" })
            {
                try
                {
                    var p = PawnIo.LoadModuleFromResource(typeof(Smbus).Assembly, name);
                    if (p != null && p.IsLoaded) return new Smbus { io = p, Kind = name.Replace("Smbus", "").Replace(".bin", "") };
                }
                catch { }
            }
            return null;
        }
        bool Lock() { try { if (mtx == null) mtx = new Mutex(false, "Global\\Access_SMBUS.HTP.Method"); return mtx.WaitOne(300); } catch (AbandonedMutexException) { return true; } catch { return true; } }
        void Unlock() { try { mtx.ReleaseMutex(); } catch { } }
        // Many transfers in a row (a whole RAM frame): take the bus lock and select the port once instead of per byte
        int batch;
        public void Begin() { if (batch++ == 0) { if (!Lock()) { batch = 0; return; } if (Kind == "PIIX4") { long[] o = new long[1]; uint r; io.ExecuteHr("ioctl_piix4_port_sel", new long[] { 0 }, 1, o, 1, out r); } } }
        public void End() { if (batch > 0 && --batch == 0) Unlock(); }
        bool X(long[] args)
        {
            bool own = batch == 0; if (own && !Lock()) return false;
            try
            {
                if (own && Kind == "PIIX4") { long[] o = new long[1]; uint r; io.ExecuteHr("ioctl_piix4_port_sel", new long[] { 0 }, 1, o, 1, out r); }
                long[] outB = new long[1]; uint rs;
                return io.ExecuteHr("ioctl_smbus_xfer", args, (uint)args.Length, outB, 1, out rs) == 0;
            }
            finally { if (own) Unlock(); }
        }
        public bool Quick(byte addr) { return X(new long[] { addr, WRITE, 0, QUICK }); }
        long[] last = new long[1];
        bool XR(long[] args, out long v)
        {
            v = -1; bool own = batch == 0; if (own && !Lock()) return false;
            try
            {
                if (own && Kind == "PIIX4") { long[] o = new long[1]; uint r; io.ExecuteHr("ioctl_piix4_port_sel", new long[] { 0 }, 1, o, 1, out r); }
                long[] outB = new long[1]; uint rs;
                bool ok = io.ExecuteHr("ioctl_smbus_xfer", args, (uint)args.Length, outB, 1, out rs) == 0; v = outB[0]; return ok;
            }
            finally { if (own) Unlock(); }
        }
        public int ReadByte(byte addr) { long v; return XR(new long[] { addr, 1, 0, 1 }, out v) ? (int)(v & 0xFF) : -1; }
        public int ReadByteData(byte addr, byte reg) { long v; return XR(new long[] { addr, 1, reg, 2 }, out v) ? (int)(v & 0xFF) : -1; }
        public bool WriteByteData(byte addr, byte reg, byte val) { return X(new long[] { addr, WRITE, reg, 2, val }); }
        public bool WriteWord(byte addr, byte reg, ushort v) { return X(new long[] { addr, WRITE, reg, WORD, v }); }
        public bool WriteBlock(byte addr, byte reg, byte[] data)
        {
            var blob = new byte[data.Length + 1]; blob[0] = (byte)data.Length; Array.Copy(data, 0, blob, 1, data.Length);
            int cells = (blob.Length + 7) / 8; var a = new long[4 + cells]; a[0] = addr; a[1] = WRITE; a[2] = reg; a[3] = BLOCK;
            for (int c = 0; c < cells; c++) { long v = 0; for (int i = 0; i < 8 && c * 8 + i < blob.Length; i++) v |= (long)blob[c * 8 + i] << (i * 8); a[4 + c] = v; }
            return X(a);
        }
        public void Dispose() { try { io.Close(); } catch { } }
    }

    // ---------------- Gigabyte RGB Fusion 2 over SMBus (IT8295 chip at address 0x68) ----------------
    // Used on Gigabyte boards from the B450 / X470 / Z370 generation. 10 lighting "slots": onboard areas,
    // the 12V RGB header and the two addressable D_LED headers your case fans and strips plug into.
    class Fusion2Smbus : IRgbDriver
    {
        const byte ADDR = 0x68;
        readonly Smbus bus; readonly byte[][] slot = new byte[10][]; public RgbDevice Device { get; private set; }
        readonly List<KeyValuePair<int, string>> zones = new List<KeyValuePair<int, string>>();
        public int Writes, Fails;

        public static bool NeedPawnIo; public static Smbus Shared;
        public static IRgbDriver Find(StringBuilder log)
        {
            string mf = "", board = "";
            try { using (var s = new System.Management.ManagementObjectSearcher("SELECT Manufacturer, Product FROM Win32_BaseBoard")) foreach (System.Management.ManagementObject o in s.Get()) { mf = ((o["Manufacturer"] as string) ?? "").Trim(); board = ((o["Product"] as string) ?? "").Trim(); } } catch { }
            log.AppendLine("• Motherboard: " + (mf.Length > 0 ? mf + " " + board : "couldn't read it"));
            if (mf.IndexOf("Gigabyte", StringComparison.OrdinalIgnoreCase) < 0) { log.AppendLine("• Not a Gigabyte board, so no RGB Fusion chip to look for."); return null; }
            if (!CpuTemp.Installed) { NeedPawnIo = true; log.AppendLine("Your Gigabyte board's lighting chip sits on the SMBus, which needs the PawnIO driver (the same one GameBoost uses for CPU temperature). Turn on accurate CPU temperature on the Cooling page to install it, then scan again."); return null; }
            var bus = Shared ?? (Shared = Smbus.Open()); if (bus == null) { log.AppendLine("• Couldn't open the SMBus through PawnIO (neither the AMD nor the Intel SMBus module loaded)."); return null; }
            log.AppendLine("• SMBus opened (" + bus.Kind + ")");
            bool found = false; for (int i = 0; i < 3 && !found; i++) { found = bus.Quick(ADDR); if (!found) Thread.Sleep(50); }
            if (!found) { log.AppendLine("• No RGB Fusion 2 chip answered at SMBus address 0x68."); return null; }
            log.AppendLine("• RGB Fusion 2 chip found at 0x68");
            return new Fusion2Smbus(bus, board);
        }

        Fusion2Smbus(Smbus b, string board)
        {
            bus = b;
            for (int i = 0; i < 10; i++) { slot[i] = new byte[16]; slot[i][1] = 4; slot[i][2] = 0x64; }
            // Areas RGB Fusion shows on these boards: CPU, two onboard areas, PCIe, the 12V header and the two digital headers
            zones.Add(new KeyValuePair<int, string>(0, "LED_CPU (CPU area)"));
            zones.Add(new KeyValuePair<int, string>(1, "Onboard: RAM area"));
            zones.Add(new KeyValuePair<int, string>(2, "Onboard: accent / logo"));
            zones.Add(new KeyValuePair<int, string>(3, "Onboard: PCIe / rear"));
            zones.Add(new KeyValuePair<int, string>(4, "LED_C 12V RGB header"));
            zones.Add(new KeyValuePair<int, string>(7, "D_LED1 (fans / ARGB)"));
            zones.Add(new KeyValuePair<int, string>(8, "D_LED2 (fans / ARGB)"));
            var d = new RgbDevice { Type = 0, Name = (board.Length > 0 ? board : "Gigabyte motherboard") + " RGB Fusion", Vendor = "Gigabyte", Desc = "RGB Fusion 2 SMBus (IT8295)", Location = "SMBus " + b.Kind + " 0x68" };
            const uint SPEED = 1, BRIGHT = 16, PERLED = 32;
            Func<string, int, uint, uint, uint, uint, RgbMode> M = (n, v, f, smin, smax, sp) => new RgbMode { Name = n, Value = v, Flags = f | PERLED, SpeedMin = smin, SpeedMax = smax, Speed = sp, BrMin = 0x0F, BrMax = 0x64, Brightness = 0x64, ColorMode = 1 };
            d.Modes.Add(M("Static", 4, BRIGHT, 0, 0, 0));
            d.Modes.Add(M("Breathing", 1, SPEED, 4, 1, 2));
            d.Modes.Add(M("Flashing", 5, SPEED, 1, 4, 2));
            d.Modes.Add(M("Color Cycle", 3, SPEED | BRIGHT, 4, 1, 2));
            d.Modes.Add(M("Digital Wave", 0x0A, SPEED | BRIGHT, 0xFF, 0x49, 0xC1));
            d.Modes.Add(M("Star Slide", 0x0B, SPEED, 0xE6, 0x32, 0x91));
            d.Modes.Add(M("Meteor", 0x0C, SPEED, 0xF0, 0x3C, 0xA0));
            d.Modes.Add(M("Shaking", 0x0D, SPEED, 0xE6, 0x32, 0x91));
            d.Modes.Add(M("Recover", 0x0F, SPEED | BRIGHT, 0xE6, 0x32, 0x91));
            d.Modes.Add(M("Double Meteor", 0x10, SPEED, 0x96, 0x32, 0x6E));
            d.Modes.Add(M("Color Stack", 0x11, SPEED | BRIGHT, 0xE6, 0x32, 0x91));
            d.Modes.Add(M("Color Rain", 0x12, SPEED | BRIGHT, 0x8C, 0x46, 0x6E));
            d.Modes.Add(new RgbMode { Name = "Off", Value = 0, Flags = 0 });
            d.Zones = zones.Select(z => new RgbZone { Name = z.Value, Type = 0, Min = 1, Max = 1, Count = 1 }).ToList();
            d.LedCount = zones.Count; d.Colors = Enumerable.Repeat(0x0000FFu, zones.Count).ToArray(); d.ActiveMode = 0;
            Device = d;
        }

        void SetSlot(int s, int mode, uint bright, uint speed, uint rgb)
        {
            var L = slot[s]; Array.Clear(L, 0, 16);
            L[1] = (byte)mode; L[2] = (byte)(bright == 0 ? 0x64 : bright);
            L[6] = (byte)(rgb & 0xFF); L[5] = (byte)((rgb >> 8) & 0xFF); L[4] = (byte)((rgb >> 16) & 0xFF);
            switch (mode)
            {
                case 1: L[8] = (byte)(0x20 * speed); L[9] = (byte)(0x03 * speed); L[10] = (byte)(0x20 * speed); L[11] = (byte)(0x03 * speed); break;
                case 0x0A: L[8] = (byte)speed; break;
                case 0x0B: L[8] = (byte)speed; L[14] = 1; break;
                case 0x0C: L[8] = (byte)speed; L[14] = (byte)(5 - speed / 60); break;
                case 0x0D: case 0x0F: case 0x11: case 0x12: L[8] = (byte)speed; L[14] = 4; break;
                case 0x10: L[8] = (byte)speed; L[14] = (byte)(5 - speed / 50); break;
                case 3: L[8] = 0; L[9] = (byte)(3 * speed); L[14] = 7; L[15] = 0; break;
                case 5: L[8] = 0x64; L[10] = 0xC8; L[12] = 0xD0; L[13] = 0x07; L[14] = (byte)speed; break;
            }
        }
        void Flush()
        {
            for (int pair = 0; pair < 5; pair++)
            {
                var data = new byte[32]; Array.Copy(slot[pair * 2], 0, data, 0, 16); Array.Copy(slot[pair * 2 + 1], 0, data, 16, 16);
                Writes++; if (!bus.WriteBlock(ADDR, (byte)(0x20 + pair * 2), data)) Fails++;
            }
            Writes++; if (!bus.WriteWord(ADDR, 0x17, 0x01FF)) Fails++;
        }
        void Write()
        {
            var d = Device; var m = d.Mode ?? d.Modes[0];
            for (int i = 0; i < zones.Count; i++)
            {
                uint c = i < d.Colors.Length ? d.Colors[i] : 0;
                if (m.Value == 0) SetSlot(zones[i].Key, 4, 0x64, 0, 0);
                else SetSlot(zones[i].Key, m.Value, m.HasBrightness ? m.Brightness : 0x64, m.Speed, c);
            }
            Flush();
        }
        public void UpdateMode(int idx, RgbMode m, bool save) { var d = Device; if (idx < 0 || idx >= d.Modes.Count) return; d.Modes[idx] = m.Clone(); d.ActiveMode = idx; Write(); }
        public void UpdateLeds(uint[] colors) { Device.Colors = colors; Write(); }
        public void ResizeZone(int zone, int size) { }
        public string Diagnostics { get { return "RGB Fusion 2 SMBus chip (IT8295) at 0x68 on " + bus.Kind + " · writes " + Writes + ", failed " + Fails; } }
        public void Close() { }
    }
}

namespace GameBoost
{
    // ---------------- RGB memory with an ENE lighting controller ----------------
    // G.Skill Trident Z RGB / Trident Z Neo / Royal and many other RGB DIMMs. Each stick's controller starts at SMBus
    // address 0x77; on scan they're moved to their own address one by one (the standard method), then driven directly.
    class EneDram : IRgbDriver
    {
        readonly Smbus bus; readonly byte addr; int directReg = 0x8000, effectReg = 0x8010; int leds; public string Version = "";
        public RgbDevice Device { get; private set; } public int Writes, Fails;
        static readonly byte[] Addresses = { 0x70, 0x71, 0x72, 0x73, 0x74, 0x75, 0x76, 0x77, 0x4F, 0x66, 0x67, 0x39, 0x3A, 0x3B, 0x3C, 0x3D };

        static int Read(Smbus b, byte a, int reg) { if (!b.WriteWord(a, 0x00, (ushort)(((reg << 8) & 0xFF00) | ((reg >> 8) & 0xFF)))) return -1; return b.ReadByteData(a, 0x81); }
        static bool Write(Smbus b, byte a, int reg, byte v) { return b.WriteWord(a, 0x00, (ushort)(((reg << 8) & 0xFF00) | ((reg >> 8) & 0xFF))) && b.WriteByteData(a, 0x01, v); }
        bool W(int reg, byte v) { Writes++; bool ok = Write(bus, addr, reg, v); if (!ok) Fails++; return ok; }
        void WBlock(int reg, byte[] d, int off, int n)
        {
            Writes++;
            var chunk = new byte[n]; Array.Copy(d, off, chunk, 0, n);
            bool ok = bus.WriteWord(addr, 0x00, (ushort)(((reg << 8) & 0xFF00) | ((reg >> 8) & 0xFF))) && bus.WriteBlock(addr, 0x03, chunk);
            if (!ok) { for (int i = 0; i < n; i++) if (!Write(bus, addr, reg + i, chunk[i])) { Fails++; break; } }
        }

        static bool IsEne(Smbus b, byte a)
        {
            if (b.ReadByte(a) < 0 && b.ReadByteData(a, 0x00) < 0) return false;
            for (int i = 0xA0; i < 0xB0; i++) if (b.ReadByteData(a, (byte)i) != i - 0xA0) return false;
            var sb = new StringBuilder(); for (int i = 0; i < 16; i++) { int c = Read(b, a, 0x1030 + i); if (c <= 0) break; sb.Append((char)c); }
            return sb.ToString() != "Micron";
        }

        public static List<IRgbDriver> FindAll(Smbus b, StringBuilder log)
        {
            var list = new List<IRgbDriver>();
            // move every stick still sitting at 0x77 to a free address
            int ai = -1;
            for (int slot = 0; slot < 8; slot++)
            {
                if (b.ReadByte(0x77) < 0) break;
                int r;
                do { ai++; r = ai < Addresses.Length ? b.ReadByte(Addresses[ai]) : -1; } while (ai < Addresses.Length && r >= 0);
                if (ai >= Addresses.Length) break;
                Write(b, 0x77, 0x80F8, (byte)slot); Write(b, 0x77, 0x80F9, (byte)(Addresses[ai] << 1));
            }
            string part = "";
            try { using (var s = new System.Management.ManagementObjectSearcher("SELECT Manufacturer, PartNumber FROM Win32_PhysicalMemory")) foreach (System.Management.ManagementObject o in s.Get()) { part = ((o["Manufacturer"] as string ?? "").Trim() + " " + (o["PartNumber"] as string ?? "").Trim()).Trim(); break; } } catch { }
            int n = 0;
            foreach (var a in Addresses)
            {
                if (!IsEne(b, a)) continue;
                var d = new EneDram(b, a, part, ++n);
                if (d.leds > 0) { list.Add(d); log.AppendLine("• RGB memory controller found at 0x" + a.ToString("X2") + " (" + d.Version + ", " + d.leds + " LEDs)"); }
                else { n--; log.AppendLine("• Memory controller at 0x" + a.ToString("X2") + " has an unknown version \"" + d.Version + "\""); }
            }
            if (list.Count == 0) log.AppendLine("• No RGB memory controller answered on the SMBus");
            return list;
        }

        EneDram(Smbus b, byte a, string part, int index)
        {
            bus = b; addr = a;
            var sb = new StringBuilder(); for (int i = 0; i < 16; i++) { int c = Read(b, a, 0x1000 + i); if (c <= 0) break; sb.Append((char)c); }
            Version = sb.ToString().Trim();
            var cfg = new int[64]; for (int i = 0; i < 64; i++) cfg[i] = Read(b, a, 0x1C00 + i);
            leds = cfg[2];
            string v = Version;
            bool v2 = v.StartsWith("AUDA0-E6K5") || (v.StartsWith("AUMA0-E6K5"));
            if (v2) { directReg = 0x8100; effectReg = 0x8160; }
            if (v == "AUMA0-E6K5-0107" || v == "AUMA0-E6K5-1110" || v == "AUMA0-E6K5-1111" || v == "AUMA0-E6K5-1107" || v == "AUMA0-E6K5-0008" || v == "AUMA0-E6K5-1113" || v == "AUMA0-E6K5-1114") leds = cfg[3];
            bool known = v == "LED-0116" || v.StartsWith("DIMM_LED-010") || v.StartsWith("AUDA0-") || v.StartsWith("AUMA0-");
            if (!known || leds < 0 || leds > 30) leds = 0;
            if (leds == 0) return;

            string name = (part.Length > 0 ? part : "RGB memory") + "  (stick " + index + ")";
            var d = new RgbDevice { Type = 1, Name = name, Vendor = part.Split(' ')[0], Desc = "ENE " + Version, Location = "SMBus 0x" + a.ToString("X2") };
            const uint SPEED = 1, DIRLR = 2, PERLED = 32, SAVE = 256;
            Func<string, int, uint, RgbMode> M = (n, val, f) => new RgbMode { Name = n, Value = val, Flags = f | SAVE, SpeedMin = 4, SpeedMax = 0, Speed = (f & SPEED) != 0 ? 2u : 0u, ColorMode = (f & PERLED) != 0 ? 1u : 0u };
            d.Modes.Add(new RgbMode { Name = "Direct", Value = 0xFFFF, Flags = PERLED, ColorMode = 1 });
            d.Modes.Add(M("Static", 1, PERLED));
            d.Modes.Add(M("Breathing", 2, SPEED | PERLED));
            d.Modes.Add(M("Flashing", 3, SPEED | PERLED));
            d.Modes.Add(M("Spectrum Cycle", 4, SPEED));
            d.Modes.Add(M("Rainbow Wave", 5, SPEED | DIRLR));
            d.Modes.Add(M("Spectrum Cycle Breathing", 6, SPEED));
            d.Modes.Add(M("Chase Fade", 7, SPEED | DIRLR | PERLED));
            d.Modes.Add(M("Spectrum Cycle Chase Fade", 8, SPEED | DIRLR));
            d.Modes.Add(M("Chase", 9, SPEED | DIRLR | PERLED));
            d.Modes.Add(M("Spectrum Cycle Chase", 10, SPEED | DIRLR));
            d.Modes.Add(M("Spectrum Cycle Wave", 11, SPEED | DIRLR));
            d.Modes.Add(M("Chase Rainbow Pulse", 12, SPEED | DIRLR));
            d.Modes.Add(M("Random Flicker", 13, SPEED));
            d.Modes.Add(new RgbMode { Name = "Off", Value = 0, Flags = SAVE });
            d.Zones.Add(new RgbZone { Name = "DRAM", Type = 1, Min = (uint)leds, Max = (uint)leds, Count = (uint)leds });
            d.LedCount = leds; d.Colors = Enumerable.Repeat(0x0000FFu, leds).ToArray(); d.ActiveMode = 0;
            Device = d;
        }

        byte[] lastDirect;
        void Colors(int reg, uint[] cols)
        {
            var buf = new byte[leds * 3];
            for (int i = 0; i < leds; i++) { uint c = i < cols.Length ? cols[i] : 0; buf[i * 3] = (byte)(c & 0xFF); buf[i * 3 + 1] = (byte)((c >> 16) & 0xFF); buf[i * 3 + 2] = (byte)((c >> 8) & 0xFF); }
            bool direct = reg == directReg; var prev = direct ? lastDirect : null;
            bus.Begin();
            try
            {
                for (int off = 0; off < buf.Length; off += 3)
                {
                    if (prev != null && prev.Length == buf.Length && prev[off] == buf[off] && prev[off + 1] == buf[off + 1] && prev[off + 2] == buf[off + 2]) continue; // this LED didn't change
                    WBlock(reg + off, buf, off, Math.Min(3, buf.Length - off));
                }
            }
            finally { bus.End(); }
            lastDirect = direct ? buf : null;
        }
        public void UpdateMode(int idx, RgbMode m, bool save)
        {
            var d = Device; if (idx < 0 || idx >= d.Modes.Count) return; d.Modes[idx] = m.Clone(); d.ActiveMode = idx; lastDirect = null;
            if (m.Value == 0xFFFF) { W(0x8020, 1); W(0x80A0, 1); Colors(directReg, d.Colors); }
            else
            {
                W(0x8020, 0); W(0x8021, (byte)m.Value); W(0x8022, (byte)m.Speed); W(0x8023, (byte)(m.Direction == 1 ? 1 : 0)); W(0x80A0, 1);
                Colors(effectReg, d.Colors); W(0x80A0, 1);
            }
            if (save) W(0x80A0, 0xAA);
        }
        public void UpdateLeds(uint[] colors)
        {
            Device.Colors = colors; var m = Device.Mode;
            if (m == null || m.Value == 0xFFFF) Colors(directReg, colors); else { Colors(effectReg, colors); W(0x80A0, 1); }
        }
        public void ResizeZone(int zone, int size) { }
        public string Diagnostics { get { return "ENE memory controller " + Version + " at SMBus 0x" + addr.ToString("X2") + " · " + leds + " LEDs · writes " + Writes + ", failed " + Fails; } }
        public void Close() { }
    }
}

namespace GameBoost
{
    // All matching RAM sticks as ONE device: every command goes to every stick with exactly the same settings and colors,
    // so the sticks can never end up different.
    class RamKit : IRgbDriver
    {
        readonly List<IRgbDriver> sticks; public RgbDevice Device { get; private set; }
        public RamKit(List<IRgbDriver> s)
        {
            sticks = s; var f = s[0].Device;
            Device = new RgbDevice { Type = 1, Name = f.Name.Split(new[] { "  (stick" }, StringSplitOptions.None)[0].Trim() + "  (" + s.Count + " sticks)", Vendor = f.Vendor, Desc = f.Desc + " ×" + s.Count, Location = string.Join(", ", s.Select(x => x.Device.Location)) };
            Device.Modes = f.Modes.Select(m => m.Clone()).ToList(); Device.Zones = f.Zones.ToList(); Device.LedCount = f.LedCount; Device.Colors = (uint[])f.Colors.Clone(); Device.ActiveMode = f.ActiveMode;
        }
        public int Writes { get { return sticks.OfType<EneDram>().Sum(x => x.Writes); } }
        public int Fails { get { return sticks.OfType<EneDram>().Sum(x => x.Fails); } }
        public string Diagnostics { get { return string.Join(" | ", sticks.OfType<EneDram>().Select(x => x.Diagnostics)); } }
        // the kit's mode list has GameBoost's patterns added, so modes are matched to each stick by name, never by position
        static int StickIdx(RgbDevice sd, RgbMode m) { int i = sd.Modes.FindIndex(x => x.Name == m.Name); return i >= 0 ? i : sd.Modes.FindIndex(x => x.Value == m.Value); }
        static uint[] Fit(uint[] c, int n) { return c.Length == n ? (uint[])c.Clone() : Enumerable.Range(0, n).Select(i => c.Length > 0 ? c[Math.Min(i, c.Length - 1)] : 0u).ToArray(); }
        public void UpdateMode(int idx, RgbMode m, bool save)
        {
            Device.Modes[idx] = m.Clone(); Device.ActiveMode = idx;
            foreach (var s in sticks) { int si = StickIdx(s.Device, m); if (si < 0) continue; s.Device.Colors = Fit(Device.Colors, s.Device.LedCount); s.UpdateMode(si, m.Clone(), save); }
        }
        public void UpdateLeds(uint[] colors)
        {
            Device.Colors = (uint[])colors.Clone(); var m = Device.Mode;
            foreach (var s in sticks)
            {
                if (m != null) { int si = StickIdx(s.Device, m); if (si >= 0) { s.Device.Modes[si] = m.Clone(); s.Device.ActiveMode = si; } }
                s.UpdateLeds(Fit(colors, s.Device.LedCount));
            }
        }
        public void ResizeZone(int zone, int size) { }
        public void Close() { foreach (var s in sticks) s.Close(); }
    }
}
