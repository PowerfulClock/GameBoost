using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Text.RegularExpressions;
using System.Threading;

namespace GameBoost
{
    class Stick { public string Slot, Maker, Part; public long Size; public int Rated, Running, Type; }
    class MemTimings { public int CL, RCDRD, RCDWR, RP, RAS, RC, CWL, RFC, RRDS, RRDL, FAW, WR, RTP; public bool Cmd2T, GDM; }

    class RamPreset { public string Name, Risk, Gain; public int Level; public List<string[]> Values = new List<string[]>(); public List<string> Notes = new List<string>(); }

    static class Memory
    {
        public static List<Stick> Sticks()
        {
            var l = new List<Stick>();
            try
            {
                using (var s = new ManagementObjectSearcher("SELECT DeviceLocator,Manufacturer,PartNumber,Capacity,Speed,ConfiguredClockSpeed,SMBIOSMemoryType FROM Win32_PhysicalMemory"))
                    foreach (var o in s.Get())
                    {
                        Func<string, string> S = k => { try { return Convert.ToString(o[k]).Trim(); } catch { return ""; } };
                        Func<string, long> N = k => { long v; return long.TryParse(S(k), out v) ? v : 0; };
                        l.Add(new Stick { Slot = S("DeviceLocator"), Maker = S("Manufacturer"), Part = S("PartNumber"), Size = N("Capacity"), Rated = (int)N("Speed"), Running = (int)N("ConfiguredClockSpeed"), Type = (int)N("SMBIOSMemoryType") });
                    }
            }
            catch { }
            return l;
        }

        // Live primary/secondary timings on AMD Zen through PawnIO (same registers ZenTimings reads)
        public static MemTimings ReadTimings(bool ddr5)
        {
            if (!CpuTemp.Enabled) return null;
            uint step = ddr5 ? 2u : 1u;
            for (uint i = 0; i < 16; i += step)
            {
                uint off = i << 20, a, d1, d2;
                if (!CpuTemp.ReadSmn(off | 0x50DF0, out a)) return null;
                if (((a >> 19) & 1) != 0) continue;
                CpuTemp.ReadSmn(off | 0x50000, out d1); CpuTemp.ReadSmn(off | 0x50008, out d2);
                if ((d1 & 1) == 0 && (d2 & 1) == 0) continue;
                Func<uint, uint> R = r => { uint v; return CpuTemp.ReadSmn(off | r, out v) ? v : 0; };
                Func<uint, int, int, int> B = (v, hi, lo) => (int)((v >> lo) & ((1u << (hi - lo + 1)) - 1));
                uint r200 = R(0x50200), r204 = R(0x50204), r208 = R(0x50208), r20C = R(0x5020C), r210 = R(0x50210), r214 = R(0x50214), r218 = R(0x50218);
                var t = new MemTimings
                {
                    CL = B(r204, 5, 0), RAS = B(r204, 14, 8), RCDRD = B(r204, 21, 16), RCDWR = B(r204, 29, 24),
                    RC = B(r208, 7, 0), RP = B(r208, 21, 16), RRDS = B(r20C, 4, 0), RRDL = B(r20C, 12, 8), RTP = B(r20C, 28, 24),
                    FAW = ddr5 ? B(r210, 7, 0) : B(r210, 6, 0), CWL = B(r214, 5, 0), WR = ddr5 ? B(r218, 7, 0) : B(r218, 6, 0),
                    Cmd2T = ddr5 ? B(r200, 17, 17) == 1 : B(r200, 10, 10) == 1, GDM = ddr5 ? B(r200, 18, 18) == 1 : B(r200, 11, 11) == 1
                };
                if (ddr5) { foreach (var r in new uint[] { 0x50260, 0x50264, 0x50268, 0x5026C }) { uint v = R(r); if (v > 0 && v != 0x00C00138) { t.RFC = (int)(v & 0xFFFF); break; } } }
                else t.RFC = B(R(0x50260), 10, 0);
                if (t.CL < 8 || t.CL > 80) return null; // sanity
                return t;
            }
            return null;
        }

        public static List<RamPreset> Presets(HwInfo h, List<Stick> st)
        {
            var list = new List<RamPreset>(); string cpu = h.CpuName; bool ddr5 = h.RamType.Contains("DDR5");
            int rated = st.Count > 0 ? st.Max(s => s.Rated) : h.RamRated; bool am5 = h.IsRyzen && ddr5;
            bool zen3 = Regex.IsMatch(cpu, @"Ryzen.*\b5\d{3}"); string profile = h.IsRyzen ? "EXPO (or DOCP / A-XMP)" : "XMP";
            Func<string, int, string, string, RamPreset> P = (n, lvl, risk, gain) => { var p = new RamPreset { Name = n, Level = lvl, Risk = risk, Gain = gain }; list.Add(p); return p; };

            var p1 = P("Rated profile", 0, "SAFE", h.XmpLikelyOff ? "Biggest single win: up to ~10-15% in CPU-heavy games" : "Already active");
            p1.Values.Add(new[] { "Memory profile", profile + " Profile 1" }); p1.Values.Add(new[] { "Everything else", "Auto" });
            p1.Notes.Add("Runs the kit at the speed and timings printed on the box (" + (rated > 0 ? h.RamType + "-" + rated : "its rated speed") + ").");

            if (am5)
            {
                var p2 = P("AM5 sweet spot", 1, "LOW RISK", "Lowest latency AMD recommends for Ryzen 7000/9000");
                p2.Values.Add(new[] { "Memory profile", "EXPO Profile 1" });
                p2.Values.Add(new[] { "Memory frequency", rated >= 6000 ? "DDR5-6000" : "DDR5-" + rated + " (kit max; 6000 if it trains)" });
                p2.Values.Add(new[] { "UCLK DIV1 MODE", "UCLK = MEMCLK (1:1)" }); p2.Values.Add(new[] { "FCLK", "2000 MHz (try 2100 later)" });
                p2.Values.Add(new[] { "SoC voltage", "Auto, check it's 1.30 V or less" });
                p2.Notes.Add("Kits above 6000 (6400-8000): set 6000 manually; above 6000 the BIOS switches to 2:1, which adds latency.");
                var p3 = P("AM5 tight timings", 2, "ADVANCED", "~3-6% more in CPU-bound games over EXPO");
                foreach (var kv in new[] { new[] { "Frequency / mode", "DDR5-6000, UCLK=MEMCLK 1:1, FCLK 2000" }, new[] { "tCL-tRCD-tRP-tRAS", "30-36-36-30" }, new[] { "tRC", "66" }, new[] { "tRFC", "500" }, new[] { "tWR / tRTP", "48 / 12" }, new[] { "tRRDS / tRRDL / tFAW", "8 / 12 / 32" }, new[] { "DRAM VDD / VDDQ", "1.40 V / 1.40 V" }, new[] { "SoC voltage", "1.25-1.30 V max" } }) p3.Values.Add(kv);
                p3.Notes.Add("Only for SK Hynix A-die / M-die kits (most DDR5-6000 CL30 and 6400+ kits). Other kits: stay on the sweet spot preset.");
                p3.Notes.Add("DDR5 runs hot at 1.40 V; good case airflow over the RAM helps stability.");
            }
            else if (h.IsRyzen)
            {
                var p2 = P("AM4 sweet spot", 1, "LOW RISK", "Best latency for Ryzen 3000/5000");
                p2.Values.Add(new[] { "Memory profile", "DOCP / A-XMP Profile 1" });
                p2.Values.Add(new[] { "Memory frequency", "DDR4-3600" }); p2.Values.Add(new[] { "FCLK", "1800 MHz (1:1 with memory)" });
                p2.Values.Add(new[] { "Timings", "Kit's profile (or 16-19-19-39)" }); p2.Values.Add(new[] { "DRAM voltage", "1.35-1.40 V" });
                if (zen3) p2.Notes.Add("Ryzen 5000 can often do DDR4-3800 with FCLK 1900. Try it after 3600 passes the test.");
                var p3 = P("AM4 tight timings", 2, "ADVANCED", "~3-7% in CPU-bound games");
                foreach (var kv in new[] { new[] { "Frequency / FCLK", "DDR4-3600 / 1800 MHz" }, new[] { "tCL-tRCD-tRP-tRAS", "14-15-15-30" }, new[] { "tRC", "45" }, new[] { "tRFC", "260" }, new[] { "DRAM voltage", "1.45 V" } }) p3.Values.Add(kv);
                p3.Notes.Add("Only for Samsung B-die kits (usually 3200 CL14 or 3600 CL14-16 at 1.35 V+). Other kits: use the sweet spot preset.");
            }
            else if (ddr5)
            {
                var p2 = P("Intel DDR5 step-up", 1, "LOW RISK", "~2-5% in CPU-bound games");
                p2.Values.Add(new[] { "Memory profile", "XMP Profile 1" }); p2.Values.Add(new[] { "Gear", "Gear 2 (Auto)" });
                p2.Values.Add(new[] { "Memory frequency", "XMP + 200 to 400 MT/s (e.g. 6000 → 6400)" }); p2.Values.Add(new[] { "Timings", "Same as XMP" });
                p2.Values.Add(new[] { "DRAM VDD / VDDQ", "XMP voltage, max 1.40 V" });
                p2.Notes.Add("Raise one step at a time and run the stability test after each.");
                var mm = Regex.Match(cpu, @"i[3579]-1[34]\d{3}");
                if (mm.Success) p2.Notes.Add("13th/14th Gen: keep Intel Default Settings and don't raise System Agent or IMC voltages; these chips are sensitive to extra voltage.");
            }
            else
            {
                var p2 = P("Intel DDR4 step-up", 1, "LOW RISK", "~2-5% in CPU-bound games");
                p2.Values.Add(new[] { "Memory profile", "XMP Profile 1" }); p2.Values.Add(new[] { "Memory frequency", "DDR4-3600" }); p2.Values.Add(new[] { "Gear", "Gear 1 (11th Gen and newer)" });
                p2.Values.Add(new[] { "DRAM voltage", "1.35-1.40 V" });
            }
            return list;
        }

        public static string RyzenMaster()
        {
            foreach (var p in new[] { @"%ProgramFiles%\AMD\RyzenMaster\bin\AMD Ryzen Master.exe", @"%ProgramFiles%\AMD\RyzenMaster\bin\AMDRyzenMaster.exe" })
            { var x = Environment.ExpandEnvironmentVariables(p); if (File.Exists(x)) return x; }
            return null;
        }
        public static string Xtu()
        {
            foreach (var p in new[] { @"%ProgramFiles%\Intel\Intel(R) Extreme Tuning Utility\Client\XtuUiLauncher.exe", @"%ProgramFiles(x86)%\Intel\Intel(R) Extreme Tuning Utility\Client\XtuUiLauncher.exe" })
            { var x = Environment.ExpandEnvironmentVariables(p); if (File.Exists(x)) return x; }
            return null;
        }
        public static string RestartToBios()
        {
            try
            {
                var psi = new ProcessStartInfo("shutdown.exe", "/r /fw /t 5 /c \"GameBoost: restarting into BIOS/UEFI setup\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
                using (var p = Process.Start(psi)) { string e = p.StandardError.ReadToEnd() + p.StandardOutput.ReadToEnd(); p.WaitForExit(5000); return p.ExitCode == 0 ? null : e.Trim(); }
            }
            catch (Exception ex) { return ex.Message; }
        }
    }

    // Multi-threaded RAM stability test: fills large blocks with patterns and verifies them
    class MemTest
    {
        public volatile bool Stop; public long Errors, BytesChecked; public int Passes; public double SizeGB; public string Note = "";
        public event Action<float, string> Progress;

        public void Run(int seconds)
        {
            var mi = new Microsoft.VisualBasic.Devices.ComputerInfo();
            long avail = (long)mi.AvailablePhysicalMemory, total = (long)mi.TotalPhysicalMemory;
            long use = Math.Min((long)(avail * 0.75), (long)(total * 0.6)); const int chunk = 128 << 20;
            int n = (int)Math.Max(1, use / chunk); SizeGB = n * (double)chunk / 1073741824.0;
            var blocks = new List<ulong[]>();
            try { for (int i = 0; i < n && !Stop; i++) blocks.Add(new ulong[chunk / 8]); }
            catch (OutOfMemoryException) { Note = "Tested " + (blocks.Count * 128 / 1024.0).ToString("0.0") + " GB (Windows didn't free more)."; }
            SizeGB = blocks.Count * 128 / 1024.0;
            var sw = Stopwatch.StartNew(); int threads = Math.Max(1, Environment.ProcessorCount - 1);
            int pass = 0;
            while (!Stop && sw.Elapsed.TotalSeconds < seconds)
            {
                int pattern = pass % 4; int next = 0;
                var ts = Enumerable.Range(0, threads).Select(_ => new Thread(() =>
                {
                    while (!Stop)
                    {
                        int b = Interlocked.Increment(ref next) - 1; if (b >= blocks.Count) break;
                        var a = blocks[b]; ulong seed = unchecked((ulong)b * 0x9E3779B97F4A7C15UL) ^ (ulong)pass;
                        // write
                        ulong x = seed | 1;
                        for (int i = 0; i < a.Length; i++)
                        {
                            switch (pattern)
                            {
                                case 0: x ^= x << 13; x ^= x >> 7; x ^= x << 17; a[i] = x; break;      // random
                                case 1: a[i] = (ulong)(i & 1) == 0 ? 0x5555555555555555UL : 0xAAAAAAAAAAAAAAAAUL; break; // checkerboard
                                case 2: a[i] = (ulong)i * 0x0101010101010101UL ^ (ulong)b; break;      // address
                                default: a[i] = 1UL << (i & 63); break;                                 // walking ones
                            }
                        }
                        // verify
                        x = seed | 1; long err = 0;
                        for (int i = 0; i < a.Length; i++)
                        {
                            ulong want;
                            switch (pattern)
                            {
                                case 0: x ^= x << 13; x ^= x >> 7; x ^= x << 17; want = x; break;
                                case 1: want = (i & 1) == 0 ? 0x5555555555555555UL : 0xAAAAAAAAAAAAAAAAUL; break;
                                case 2: want = (ulong)i * 0x0101010101010101UL ^ (ulong)b; break;
                                default: want = 1UL << (i & 63); break;
                            }
                            if (a[i] != want) err++;
                        }
                        if (err > 0) Interlocked.Add(ref Errors, err);
                        Interlocked.Add(ref BytesChecked, (long)a.Length * 8);
                    }
                }) { IsBackground = true, Priority = ThreadPriority.BelowNormal }).ToList();
                ts.ForEach(t => t.Start());
                while (ts.Any(t => t.IsAlive)) { Thread.Sleep(250); if (Progress != null) Progress((float)Math.Min(1, sw.Elapsed.TotalSeconds / seconds), "Pass " + (pass + 1) + " · " + new[] { "random data", "checkerboard", "address pattern", "walking ones" }[pattern] + " · " + SizeGB.ToString("0.0") + " GB · " + Errors + " errors"); }
                pass++; Passes = pass;
            }
            blocks.Clear(); GC.Collect();
        }
    }
}
