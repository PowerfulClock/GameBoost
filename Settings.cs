using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace GameBoost
{
    // Simple key=value settings in %LocalAppData%\GameBoost\settings.ini
    static class Settings
    {
        static string FilePath { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GameBoost", "settings.ini"); } }
        static Dictionary<string, string> d; static readonly object lk = new object();
        static void Load()
        {
            if (d != null) return; d = new Dictionary<string, string>();
            try { foreach (var l in File.ReadAllLines(FilePath)) { int i = l.IndexOf('='); if (i > 0) d[l.Substring(0, i)] = l.Substring(i + 1); } } catch { }
        }
        public static string Get(string k, string def = null) { lock (lk) { Load(); string v; return d.TryGetValue(k, out v) ? v : def; } }
        public static int GetInt(string k, int def) { int v; return int.TryParse(Get(k), out v) ? v : def; }
        public static void Set(string k, object v)
        {
            lock (lk)
            {
                Load(); d[k] = Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture);
                try { Directory.CreateDirectory(Path.GetDirectoryName(FilePath)); File.WriteAllLines(FilePath, d.Select(x => x.Key + "=" + x.Value).ToArray()); } catch { }
            }
        }
    }

    // Starts GameBoost at sign-in with admin rights (no UAC prompt) via Task Scheduler
    static class AutoStart
    {
        const string Task = "GameBoost";
        static int Run(string args, out string output)
        {
            output = "";
            try
            {
                var psi = new ProcessStartInfo("schtasks.exe", args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                using (var p = Process.Start(psi)) { output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd(); p.WaitForExit(10000); return p.ExitCode; }
            }
            catch (Exception ex) { output = ex.Message; return -1; }
        }
        public static bool IsOn() { string o; return Run("/Query /TN " + Task + " /V /FO LIST", out o) == 0 && o.IndexOf("GameBoost\\app\\GameBoost.exe", StringComparison.OrdinalIgnoreCase) >= 0; }
        public static bool Exists() { string o; return Run("/Query /TN " + Task, out o) == 0; }
        // The copy Windows starts at sign-in lives in %LocalAppData%\GameBoost\app: a Desktop / Downloads / OneDrive copy
        // may still be offline or locked by OneDrive's sync right after sign-in, which made startup hit-and-miss.
        public static string LocalExe()
        {
            string dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GameBoost", "app"), dst = System.IO.Path.Combine(dir, "GameBoost.exe");
            try
            {
                string me = Application.ExecutablePath;
                if (string.Equals(System.IO.Path.GetFullPath(me), System.IO.Path.GetFullPath(dst), StringComparison.OrdinalIgnoreCase)) return dst;
                System.IO.Directory.CreateDirectory(dir);
                var a = new System.IO.FileInfo(me); var b = new System.IO.FileInfo(dst);
                if (!b.Exists || b.Length != a.Length || b.LastWriteTimeUtc < a.LastWriteTimeUtc) System.IO.File.Copy(me, dst, true);
                return dst;
            }
            catch { return System.IO.File.Exists(dst) ? dst : Application.ExecutablePath; }
        }
        public static string Enable()
        {
            string exePath = LocalExe();
            string o; int c;
            try
            {
                string user = System.Security.Principal.WindowsIdentity.GetCurrent().Name;
                string xml = "<?xml version=\"1.0\" encoding=\"UTF-16\"?><Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">"
                    + "<Triggers><LogonTrigger><Enabled>true</Enabled><UserId>" + System.Security.SecurityElement.Escape(user) + "</UserId><Delay>PT20S</Delay></LogonTrigger></Triggers>"
                    + "<Principals><Principal id=\"Author\"><UserId>" + System.Security.SecurityElement.Escape(user) + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>"
                    + "<Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>"
                    + "<ExecutionTimeLimit>PT0S</ExecutionTimeLimit><Priority>6</Priority><StartWhenAvailable>true</StartWhenAvailable><RestartOnFailure><Interval>PT1M</Interval><Count>3</Count></RestartOnFailure>"
                    + "<IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd></IdleSettings><Enabled>true</Enabled></Settings>"
                    + "<Actions Context=\"Author\"><Exec><Command>\"" + System.Security.SecurityElement.Escape(exePath) + "\"</Command><Arguments>--startup</Arguments></Exec></Actions></Task>";
                string tmp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "GameBoostTask.xml");
                System.IO.File.WriteAllText(tmp, xml, System.Text.Encoding.Unicode);
                c = Run("/Create /F /TN " + Task + " /XML \"" + tmp + "\"", out o);
                try { System.IO.File.Delete(tmp); } catch { }
                if (c == 0) { Settings.Set("taskV", 3); return null; }
            }
            catch { }
            c = Run("/Create /F /TN " + Task + " /SC ONLOGON /RL HIGHEST /DELAY 0000:20 /TR \"\\\"" + exePath + "\\\" --startup\"", out o);
            return c == 0 ? null : o.Trim();
        }
        public static void Disable() { string o; Run("/Delete /F /TN " + Task, out o); }
    }

    class StartupTweak : Tweak
    {
        public StartupTweak() { Name = "Start GameBoost with Windows"; Description = "On by default. Opens GameBoost minimized (in low-power mode) when you sign in, so your saved overlay, fan profile and GPU overclock are applied automatically. No admin prompt at login."; }
        public override bool IsOn() { return AutoStart.IsOn(); }
        public override void Set(bool on) { if (on) { var e = AutoStart.Enable(); if (e != null) throw new Exception(e); } else AutoStart.Disable(); Settings.Set("autostart", on ? 1 : 0); Settings.Set("autostartUserOff", on ? 0 : 1); }
    }
}
