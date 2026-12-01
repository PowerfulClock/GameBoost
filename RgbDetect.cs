using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Management;
using System.Text.RegularExpressions;

namespace GameBoost
{
    // Quick RGB scan that works before the RGB engine is installed.
    // USB/HID and graphics-card matches use OpenRGB's own list of supported device IDs (built from its source),
    // so a match here means OpenRGB has a driver for that exact device. RAM and motherboard are best guesses
    // (their lighting sits on the SMBus, which only a full scan can confirm).
    class RgbFind { public string Category, Name, Detail; public bool Confirmed, Native; }

    static class RgbDetect
    {
        static Dictionary<string, string> ids;
        static void Load()
        {
            if (ids != null) return; ids = new Dictionary<string, string>();
            try
            {
                using (var s = typeof(RgbDetect).Assembly.GetManifestResourceStream("rgb_ids.gz"))
                using (var gz = new GZipStream(s, CompressionMode.Decompress)) using (var r = new StreamReader(gz))
                {
                    string l; while ((l = r.ReadLine()) != null) { int i = l.IndexOf('|'); if (i > 0 && !ids.ContainsKey(l.Substring(0, i))) ids[l.Substring(0, i)] = l.Substring(i + 1); }
                }
            }
            catch { }
        }

        // Vendor lighting apps that fight over the same LEDs
        public static readonly string[][] RivalApps =
        {
            new[] { "ArmouryCrate", "ASUS Armoury Crate" }, new[] { "LightingService", "ASUS Aura" }, new[] { "AuraService", "ASUS Aura" },
            new[] { "iCUE", "Corsair iCUE" }, new[] { "MSI.CentralServer", "MSI Center" }, new[] { "MysticLight", "MSI Mystic Light" }, new[] { "LEDKeeper2", "MSI Mystic Light" },
            new[] { "RGBFusion", "Gigabyte RGB Fusion" }, new[] { "GvLedServices", "RGB Fusion background service" }, new[] { "RunLed", "RGB Fusion" }, new[] { "GCC", "Gigabyte Control Center" }, new[] { "Polychrome", "ASRock Polychrome" },
            new[] { "SignalRgb", "SignalRGB" }, new[] { "SignalRgbLauncher", "SignalRGB" }, new[] { "NZXT CAM", "NZXT CAM" }, new[] { "L-Connect 3", "Lian Li L-Connect" }, new[] { "LConnect3", "Lian Li L-Connect" },
            new[] { "RazerAppEngine", "Razer Synapse" }, new[] { "Razer Synapse", "Razer Synapse" }, new[] { "lghub", "Logitech G HUB" }, new[] { "SteelSeriesGG", "SteelSeries GG" },
            new[] { "TTRGBPLUS", "Thermaltake TT RGB Plus" }, new[] { "MasterPlus", "Cooler Master MasterPlus" }, new[] { "HyperX NGENUITY", "HyperX NGENUITY" }, new[] { "OpenRGB", "OpenRGB" },
        };
        // Gigabyte RGB Fusion keeps a background helper running that rewrites the lights even after its window is closed
        public static readonly string[] FusionProcs = { "GvLedServices", "RGBFusion", "RunLed", "SelLed", "SelLedV2" };
        public static bool FusionRunning() { return FusionProcs.Any(n => System.Diagnostics.Process.GetProcessesByName(n).Length > 0); }
        public static void CloseFusion() { foreach (var n in FusionProcs) foreach (var p in System.Diagnostics.Process.GetProcessesByName(n)) { try { p.Kill(); p.WaitForExit(2000); } catch { } } }
        public static List<string> RunningRivals()
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in System.Diagnostics.Process.GetProcesses()) { try { names.Add(p.ProcessName); } catch { } }
            string ours = null; try { ours = RgbEngine.Exe; } catch { }
            var found = new List<string>();
            foreach (var r in RivalApps)
            {
                if (!names.Contains(r[0]) || found.Contains(r[1])) continue;
                if (r[0] == "OpenRGB" && ours != null) { bool mine = false; foreach (var p in System.Diagnostics.Process.GetProcessesByName("OpenRGB")) { try { if (string.Equals(p.MainModule.FileName, ours, StringComparison.OrdinalIgnoreCase)) mine = true; } catch { } } if (mine) continue; }
                found.Add(r[1]);
            }
            return found;
        }

        static readonly Regex[] RgbRam =
        {
            new Regex(@"^CM[WHGTPR]\d", RegexOptions.IgnoreCase),                 // Corsair Vengeance RGB / RGB Pro / RT / RS, Dominator Platinum/Titanium RGB
            new Regex(@"(GTZR|GTZRX|GTZN?R|GTR[SG]|TZ5N?R|TZ5RS|TZ5RK|GTZKW?R)", RegexOptions.IgnoreCase), // G.Skill Trident Z RGB / Neo / Royal / Z5 RGB
            new Regex(@"^KF\d+C\d+[A-Z]*A(K\d)?([-/]|$)", RegexOptions.IgnoreCase), // Kingston FURY Beast / Renegade RGB (A suffix)
            new Regex(@"^(TF\d*D|FF\d*D|TF\d+X?A)", RegexOptions.IgnoreCase),     // TeamGroup T-Force Delta / Xtreem ARGB
            new Regex(@"^PV(R|SR|VR|XR)", RegexOptions.IgnoreCase),               // Patriot Viper RGB / Steel RGB / Venom RGB
            new Regex(@"^BL.*U4[BWR]L", RegexOptions.IgnoreCase),                 // Crucial Ballistix RGB
            new Regex(@"^AX[45]U.*(RGB|-[A-Z]{2}\d{2}$)", RegexOptions.IgnoreCase), // XPG Spectrix
            new Regex(@"RGB", RegexOptions.IgnoreCase),
        };

        public static List<RgbFind> Scan()
        {
            Load(); var list = new List<RgbFind>();
            // USB / HID devices and the graphics card, matched against OpenRGB's supported IDs
            var seen = new HashSet<string>();
            try
            {
                using (var s = new ManagementObjectSearcher("SELECT Name, DeviceID FROM Win32_PnPEntity WHERE DeviceID LIKE 'USB%' OR DeviceID LIKE 'HID%' OR DeviceID LIKE 'PCI%'"))
                    foreach (ManagementObject o in s.Get())
                    {
                        string id = (o["DeviceID"] as string ?? "").ToUpperInvariant();
                        var m = Regex.Match(id, @"VID_([0-9A-F]{4})&PID_([0-9A-F]{4})");
                        if (m.Success)
                        {
                            string k = "H" + m.Groups[1].Value + m.Groups[2].Value; string n;
                            if (ids.TryGetValue(k, out n) && seen.Add(k)) list.Add(new RgbFind { Category = Cat(n), Name = n, Detail = "USB  " + m.Groups[1].Value + ":" + m.Groups[2].Value, Confirmed = true, Native = m.Groups[1].Value == "048D" && new[] { "8297", "8950", "5702", "5711" }.Contains(m.Groups[2].Value) });
                            continue;
                        }
                        var p = Regex.Match(id, @"^PCI\\VEN_([0-9A-F]{4})&DEV_([0-9A-F]{4})&SUBSYS_([0-9A-F]{4})([0-9A-F]{4})");
                        if (p.Success)
                        {
                            string k = "P" + p.Groups[1].Value + p.Groups[2].Value + p.Groups[4].Value + p.Groups[3].Value; string n;
                            if (ids.TryGetValue(k, out n) && seen.Add(k)) list.Add(new RgbFind { Category = "Graphics card", Name = n, Detail = "RGB on this exact card model is supported", Confirmed = true });
                        }
                    }
            }
            catch { }
            // RAM: RGB product lines by part number
            try
            {
                var parts = new List<string>();
                using (var s = new ManagementObjectSearcher("SELECT Manufacturer, PartNumber FROM Win32_PhysicalMemory"))
                    foreach (ManagementObject o in s.Get()) parts.Add(((o["Manufacturer"] as string ?? "").Trim() + " " + (o["PartNumber"] as string ?? "").Trim()).Trim());
                foreach (var g in parts.GroupBy(x => x))
                {
                    string pn = g.Key.Split(' ').Last();
                    if (RgbRam.Any(r => r.IsMatch(pn)))
                        list.Add(new RgbFind { Category = "Memory (RAM)", Name = g.Key + (g.Count() > 1 ? "  ×" + g.Count() : ""), Detail = "RGB memory by part number (confirmed by the full scan)" });
                }
            }
            catch { }
            // Motherboard: gaming lines almost always have onboard RGB and ARGB fan/strip headers
            try
            {
                using (var s = new ManagementObjectSearcher("SELECT Manufacturer, Product FROM Win32_BaseBoard"))
                    foreach (ManagementObject o in s.Get())
                    {
                        string mf = (o["Manufacturer"] as string ?? "").Trim(), pr = (o["Product"] as string ?? "").Trim(), all = mf + " " + pr;
                        bool rgb = Regex.IsMatch(all, @"ROG|STRIX|TUF|PRIME [ABXZ]\d|PROART|MAG |MPG |MEG |MPOWER|TOMAHAWK|AORUS|GAMING|ELITE|STEEL LEGEND|PHANTOM|TAICHI|NOVA|LIGHTNING|RIPTIDE|PRO RS|CARBON|EDGE", RegexOptions.IgnoreCase)
                                   || list.Any(f => f.Category == "Motherboard");
                        if (rgb && !list.Any(f => f.Category == "Motherboard"))
                            list.Add(new RgbFind { Category = "Motherboard", Name = all, Detail = "Gaming boards like this have RGB and ARGB headers for fans and strips (confirmed by the full scan)" });
                    }
            }
            catch { }
            return list;
        }

        static string Cat(string n)
        {
            string s = n.ToLowerInvariant();
            if (Regex.IsMatch(s, @"aura|mystic|fusion|polychrome|motherboard|mainboard|led controller")) return "Motherboard";
            if (Regex.IsMatch(s, @"keyboard|keypad|\bkb\b")) return "Keyboard";
            if (Regex.IsMatch(s, @"mouse(?!pad| mat)")) return "Mouse";
            if (Regex.IsMatch(s, @"mousepad|mouse mat|\bmat\b")) return "Mousepad";
            if (Regex.IsMatch(s, @"headset|headphone")) return "Headset";
            if (Regex.IsMatch(s, @"kraken|aio|cooler|liquid|pump|capellix|elite cap|h1\d\di|waterforce|ryujin|galahad")) return "CPU cooler / AIO";
            if (Regex.IsMatch(s, @"fan|hub|commander|lighting node|uni ?fan|smart device|rgb & fan|controller")) return "Fans / lighting hub";
            if (Regex.IsMatch(s, @"strip|led")) return "LED strip";
            return "Peripheral";
        }
    }
}
