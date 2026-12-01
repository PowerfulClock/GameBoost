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
        bool X(long[] args)
        {
            if (!Lock()) return false;
            try
            {
                if (Kind == "PIIX4") { long[] o = new long[1]; uint r; io.ExecuteHr("ioctl_piix4_port_sel", new long[] { 0 }, 1, o, 1, out r); }
                long[] outB = new long[1]; uint rs;
                return io.ExecuteHr("ioctl_smbus_xfer", args, (uint)args.Length, outB, 1, out rs) == 0;
            }
            finally { Unlock(); }
        }
        public bool Quick(byte addr) { return X(new long[] { addr, WRITE, 0, QUICK }); }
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

        public static bool NeedPawnIo;
        public static IRgbDriver Find(StringBuilder log)
        {
            string mf = "", board = "";
            try { using (var s = new System.Management.ManagementObjectSearcher("SELECT Manufacturer, Product FROM Win32_BaseBoard")) foreach (System.Management.ManagementObject o in s.Get()) { mf = ((o["Manufacturer"] as string) ?? "").Trim(); board = ((o["Product"] as string) ?? "").Trim(); } } catch { }
            log.AppendLine("• Motherboard: " + (mf.Length > 0 ? mf + " " + board : "couldn't read it"));
            if (mf.IndexOf("Gigabyte", StringComparison.OrdinalIgnoreCase) < 0) { log.AppendLine("• Not a Gigabyte board, so no RGB Fusion chip to look for."); return null; }
            if (!CpuTemp.Installed) { NeedPawnIo = true; log.AppendLine("Your Gigabyte board's lighting chip sits on the SMBus, which needs the PawnIO driver (the same one GameBoost uses for CPU temperature). Turn on accurate CPU temperature on the Cooling page to install it, then scan again."); return null; }
            var bus = Smbus.Open(); if (bus == null) { log.AppendLine("• Couldn't open the SMBus through PawnIO (neither the AMD nor the Intel SMBus module loaded)."); return null; }
            log.AppendLine("• SMBus opened (" + bus.Kind + ")");
            bool found = false; for (int i = 0; i < 3 && !found; i++) { found = bus.Quick(ADDR); if (!found) Thread.Sleep(50); }
            if (!found) { log.AppendLine("• No RGB Fusion 2 chip answered at SMBus address 0x68."); bus.Dispose(); return null; }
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
        public void Close() { bus.Dispose(); }
    }
}
