using System;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace GameBoost
{
    // Per-PC thermal limits used to build fan curves that reach full speed before throttling.
    static class ThermalLimits
    {
        static bool loaded;
        public static int GpuTarget = 83, GpuSlowdown = 90, CpuLimit = 95; public static string GpuSource = "typical NVIDIA default", CpuName = "", CpuSource = "";

        public static void Load(HwInfo hw = null)
        {
            if (loaded && hw == null && !(CpuTemp.TjMaxRead && CpuSource != "read from your CPU" && !CpuName.Contains("Ryzen"))) return; loaded = true;
            // GPU: read the card's own targets from the driver
            try
            {
                string exe = Environment.ExpandEnvironmentVariables(@"%SystemRoot%\System32\nvidia-smi.exe");
                if (!System.IO.File.Exists(exe)) exe = @"C:\Program Files\NVIDIA Corporation\NVSMI\nvidia-smi.exe";
                if (System.IO.File.Exists(exe))
                {
                    var psi = new ProcessStartInfo(exe, "-q -d TEMPERATURE") { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
                    string o; using (var p = Process.Start(psi)) { o = p.StandardOutput.ReadToEnd(); p.WaitForExit(4000); }
                    Func<string, int> get = k => { var m = Regex.Match(o, k + @"\s*:\s*(\d+)\s*C"); return m.Success ? int.Parse(m.Groups[1].Value) : 0; };
                    int tgt = get("GPU Target Temperature"), maxop = get("GPU Max Operating Temp"), slow = get("GPU Slowdown Temp");
                    if (tgt >= 60 && tgt <= 95) { GpuTarget = tgt; GpuSource = "reported by your card"; }
                    int lim = maxop >= 70 && maxop <= 100 ? maxop : slow >= 70 && slow <= 105 ? slow : 0;
                    if (lim > 0) GpuSlowdown = lim;
                }
            }
            catch { }
            if (hw != null) GpuSlowdown = Math.Min(GpuSlowdown, hw.GpuTempLimit + 2);
            if (GpuTarget > GpuSlowdown - 3) GpuTarget = GpuSlowdown - 3;
            // CPU
            try { using (var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0")) CpuName = Convert.ToString(k.GetValue("ProcessorNameString")).Trim(); } catch { }
            string n = CpuName;
            if (n.Contains("X3D")) { CpuLimit = Regex.IsMatch(n, @"\b5\d{3}X3D") ? 90 : 89; CpuSource = "X3D chips run cooler limits"; }
            else if (Regex.IsMatch(n, @"Ryzen.*\b[79]\d{3}")) { CpuLimit = 95; CpuSource = "Ryzen 7000/9000 limit (95 °C by design)"; }
            else if (Regex.IsMatch(n, @"Ryzen.*\b5\d{3}")) { CpuLimit = Regex.IsMatch(n, @"\b5600X\b") ? 95 : 90; CpuSource = "AMD's rated limit for Ryzen 5000"; }
            else if (n.Contains("Ryzen")) { CpuLimit = 95; CpuSource = "AMD's rated limit for this Ryzen"; }
            else if (Regex.IsMatch(n, @"Ultra\s*\d\s*2\d\d(?!V)", RegexOptions.IgnoreCase)) { CpuLimit = 105; CpuSource = "Intel Core Ultra 200S rated limit"; }
            else if (n.IndexOf("Ultra", StringComparison.OrdinalIgnoreCase) >= 0) { CpuLimit = 100; CpuSource = "Intel Core Ultra (conservative)"; }
            else { CpuLimit = 100; CpuSource = "Intel TjMax"; }
            // Intel: the real limit is stored in the CPU itself; use it whenever GameBoost could read it
            if (CpuTemp.TjMaxRead && CpuTemp.TjMax > 70 && CpuTemp.TjMax <= 115 && !n.Contains("Ryzen")) { CpuLimit = (int)CpuTemp.TjMax; CpuSource = "read from your CPU"; }
        }

        // Temperature at which each preset hits 100% fan
        public static int FullAt(int mode, bool gpu)
        {
            Load();
            if (gpu) return GpuTarget - (mode == 1 ? 0 : mode == 2 ? 2 : 6);    // full speed by the GPU's thermal target (where real throttling starts)
            return CpuLimit - (mode == 1 ? 8 : mode == 2 ? 14 : 20);            // well before the CPU's limit
        }
        // Any profile is forced to 100% at or above this
        public static int Emergency(bool gpu) { Load(); return gpu ? GpuTarget : CpuLimit - 8; }

        public static int[][] Curve(int mode, bool gpu)
        {
            int f = FullAt(mode, gpu), span = mode == 3 ? 40 : 45, s = f - span;
            double[] xs = { 0, .4, .65, .85, 1 };
            int[] ys = mode == 1 ? new[] { 30, 35, 50, 70, 100 } : mode == 2 ? new[] { 35, 45, 60, 78, 100 } : new[] { 45, 60, 75, 90, 100 };
            return xs.Select((x, i) => new[] { (int)Math.Round(s + x * span), ys[i] }).ToArray();
        }
    }
}
