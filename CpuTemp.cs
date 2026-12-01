using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace GameBoost
{
    // Accurate CPU temperature through the signed PawnIO driver and its official signed modules
    // (same method as LibreHardwareMonitor / FanControl). Read-only: it never writes to hardware.
    static class CpuTemp
    {
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern SafeFileHandle CreateFile(string n, uint acc, uint share, IntPtr sec, uint disp, uint flags, IntPtr t);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] inB, uint inS, byte[] outB, uint outS, out uint ret, IntPtr ov);
        const uint DEV = 41394u << 16, LOAD = DEV | (0x821u << 2), EXEC = DEV | (0x841u << 2);

        static SafeFileHandle h; static bool tried, isAmd; static float tjMax = 100, offset; public static float TjMax { get { return tjMax; } } public static bool TjMaxRead; static object lk = new object();
        public static string Error = "";

        public static bool Enabled { get { return Settings.GetInt("cpuDriver", 0) == 1; } }

        public static bool Installed
        {
            get
            {
                foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                    try { using (var b = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view)) using (var k = b.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO")) if (k != null && k.GetValue("DisplayVersion") != null) return true; } catch { }
                return false;
            }
        }

        static byte[] Res(string name) { using (var s = typeof(CpuTemp).Assembly.GetManifestResourceStream(name)) { if (s == null) return null; var m = new MemoryStream(); s.CopyTo(m); return m.ToArray(); } }

        static bool Open(string cpuName)
        {
            if (tried) return h != null && !h.IsInvalid; tried = true;
            isAmd = cpuName.IndexOf("AMD", StringComparison.OrdinalIgnoreCase) >= 0 || cpuName.IndexOf("Ryzen", StringComparison.OrdinalIgnoreCase) >= 0;
            if (isAmd && !(cpuName.Contains("Ryzen") || cpuName.Contains("Threadripper") || cpuName.Contains("EPYC"))) { Error = "Only Ryzen/Threadripper (Zen) AMD CPUs are supported"; return false; }
            h = CreateFile(@"\\?\GLOBALROOT\Device\PawnIO", 0xC0000000, 3, IntPtr.Zero, 3, 0x80, IntPtr.Zero);
            if (h.IsInvalid) { Error = "PawnIO driver isn't running (restart may be needed after install)"; h = null; return false; }
            var mod = Res(isAmd ? "AMDFamily17.bin" : "IntelMSR.bin"); uint r;
            if (mod == null || !DeviceIoControl(h, LOAD, mod, (uint)mod.Length, null, 0, out r, IntPtr.Zero)) { Error = "Couldn't load the CPU module (code " + Marshal.GetLastWin32Error() + ")"; h.Close(); h = null; return false; }
            if (isAmd)
            {
                if (cpuName.Contains("1600X") || cpuName.Contains("1700X") || cpuName.Contains("1800X")) offset = -20;
                else if (cpuName.Contains("2700X")) offset = -10;
                else if (cpuName.Contains("Threadripper 19") || cpuName.Contains("Threadripper 29")) offset = -27;
            }
            else { long v; if (Exec("ioctl_read_msr", 0x1A2, out v)) { float t = (v >> 16) & 0xFF; if (t >= 70 && t <= 125) { tjMax = t; TjMaxRead = true; } } }
            return true;
        }

        static bool Exec(string fn, long arg, out long result)
        {
            result = 0; var inB = new byte[32 + 8]; var nm = System.Text.Encoding.ASCII.GetBytes(fn); Buffer.BlockCopy(nm, 0, inB, 0, Math.Min(31, nm.Length));
            Buffer.BlockCopy(BitConverter.GetBytes(arg), 0, inB, 32, 8);
            var outB = new byte[8]; uint r;
            if (!DeviceIoControl(h, EXEC, inB, (uint)inB.Length, outB, 8, out r, IntPtr.Zero) || r < 8) return false;
            result = BitConverter.ToInt64(outB, 0); return true;
        }

        // Returns °C or NaN
        public static double Read()
        {
            if (!Enabled || !Installed) return double.NaN;
            lock (lk)
            {
                try
                {
                    string name = ""; try { using (var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0")) name = Convert.ToString(k.GetValue("ProcessorNameString")); } catch { }
                    if (!Open(name)) return double.NaN;
                    long v;
                    if (isAmd)
                    {
                        Mutex m = null; bool got = false;
                        try { m = new Mutex(false, @"Global\Access_PCI"); got = m.WaitOne(20); } catch { }
                        try { if (!Exec("ioctl_read_smn", 0x59800, out v)) return double.NaN; }
                        finally { if (got) m.ReleaseMutex(); if (m != null) m.Dispose(); }
                        uint raw = (uint)v; bool neg49 = (raw & 0x80000) != 0 || (raw & 0x30000) == 0x30000;
                        double t = ((raw >> 21) * 125) * 0.001 + (neg49 ? -49 : 0) + offset;
                        return t > 0 && t < 125 ? t : double.NaN;
                    }
                    else
                    {
                        if (!Exec("ioctl_read_msr", 0x1B1, out v)) return double.NaN; // IA32_PACKAGE_THERM_STATUS
                        uint eax = (uint)v; if ((eax & 0x80000000) == 0) return double.NaN;
                        double t = tjMax - ((eax & 0x007F0000) >> 16);
                        return t > 0 && t < 125 ? t : double.NaN;
                    }
                }
                catch (Exception ex) { Error = ex.Message; return double.NaN; }
            }
        }

        // Read a 32-bit SMN register (AMD Zen) through the signed AMDFamily17 module. Read-only.
        public static bool ReadSmn(uint addr, out uint value)
        {
            value = 0;
            if (!Enabled || !Installed) return false;
            lock (lk)
            {
                string name = ""; try { using (var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0")) name = Convert.ToString(k.GetValue("ProcessorNameString")); } catch { }
                if (!Open(name) || !isAmd) return false;
                Mutex m = null; bool got = false;
                try { m = new Mutex(false, @"Global\Access_PCI"); got = m.WaitOne(20); } catch { }
                try { long v; if (!Exec("ioctl_read_smn", addr, out v)) return false; value = (uint)v; return true; }
                finally { if (got) m.ReleaseMutex(); if (m != null) m.Dispose(); }
            }
        }
        public static bool IsAmd { get { return isAmd; } }

        public static void Reset() { lock (lk) { try { if (h != null) h.Close(); } catch { } h = null; tried = false; } }

        // Extracts the bundled official PawnIO installer and runs it (shows its own setup window)
        public static string Install()
        {
            try
            {
                string p = Path.Combine(Path.GetTempPath(), "PawnIO_setup.exe");
                File.WriteAllBytes(p, Res("PawnIO_setup.exe"));
                using (var pr = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(p, "-install") { UseShellExecute = true })) pr.WaitForExit();
                try { File.Delete(p); } catch { }
                Reset();
                return Installed ? null : "Setup was closed before PawnIO finished installing";
            }
            catch (Exception ex) { return ex.Message; }
        }
    }
}
