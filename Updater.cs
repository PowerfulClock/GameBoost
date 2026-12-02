using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace GameBoost
{
    class UpdateInfo { public Version Ver; public string Tag, Notes, Url, Sha256; public long Size; public DateTime Published; }

    static class Updater
    {
        public const string Current = "13.2";
        const string Api = "https://api.github.com/repos/PowerfulClock/GameBoost/contents/version.json";
        const string RawApi = "https://raw.githubusercontent.com/PowerfulClock/GameBoost/main/version.json";
        static string Dir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GameBoost", "update"); } }

        static WebClient Client()
        {
            ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; // TLS 1.2
            var w = new WebClient(); w.Headers[HttpRequestHeader.UserAgent] = "GameBoost/" + Current; return w;
        }
        static string J(string json, string key)
        {
            var m = Regex.Match(json, "\"" + key + "\"\\s*:\\s*\"((?:\\\\.|[^\"\\\\])*)\"");
            return m.Success ? Regex.Unescape(m.Groups[1].Value) : null;
        }

        // Returns null when up to date or offline
        public static string CheckError = "";
        public static UpdateInfo Check()
        {
            CheckError = "";
            try
            {
                string json; try { using (var w = Client()) { w.Headers[HttpRequestHeader.Accept] = "application/vnd.github.raw"; json = w.DownloadString(Api); } } catch { using (var w = Client()) json = w.DownloadString(RawApi); }
                var u = new UpdateInfo { Tag = J(json, "version") ?? "", Notes = J(json, "notes") ?? "", Url = J(json, "url"), Sha256 = (J(json, "sha256") ?? "").ToLower() };
                Version v; if (!Version.TryParse(u.Tag.TrimStart('v', 'V'), out v) || u.Url == null) return null; u.Ver = v;
                if (v <= Version.Parse(Current)) return null;
                if (u.Sha256.Length != 64) u.Sha256 = null;
                var sz = System.Text.RegularExpressions.Regex.Match(json, "\"size\"\\s*:\\s*(\\d+)"); if (sz.Success) u.Size = long.Parse(sz.Groups[1].Value);
                DateTime pd; if (DateTime.TryParse(J(json, "date"), out pd)) u.Published = pd;
                return u;
            }
            catch (Exception ex) { CheckError = ex.Message; return null; }
        }

        // Downloads and verifies; returns path of the new exe, or throws
        public static string Download(UpdateInfo u, Action<float, long> progress)
        {
            Directory.CreateDirectory(Dir);
            string tmp = Path.Combine(Dir, "GameBoost.new.exe"); try { File.Delete(tmp); } catch { }
            using (var w = Client())
            using (var src = w.OpenRead(u.Url))
            using (var dst = File.Create(tmp))
            {
                var buf = new byte[65536]; long got = 0; int n;
                while ((n = src.Read(buf, 0, buf.Length)) > 0) { dst.Write(buf, 0, n); got += n; progress(u.Size > 0 ? Math.Min(1f, got / (float)u.Size) : 0, got); }
            }
            var fi = new FileInfo(tmp);
            if (u.Size > 0 && fi.Length != u.Size) throw new Exception("Download was incomplete. Try again.");
            using (var f = File.OpenRead(tmp)) { var b = new byte[2]; f.Read(b, 0, 2); if (b[0] != 'M' || b[1] != 'Z') throw new Exception("Downloaded file isn't a valid program."); }
            if (u.Sha256 != null)
            {
                string h; using (var sha = SHA256.Create()) using (var f = File.OpenRead(tmp)) h = BitConverter.ToString(sha.ComputeHash(f)).Replace("-", "").ToLower();
                if (h != u.Sha256) { File.Delete(tmp); throw new Exception("Security check failed: the file doesn't match the published checksum."); }
            }
            return tmp;
        }

        // Swaps the exe after this process exits, then relaunches
        // Loop guard: never try to install the same version more than twice within 30 minutes
        public static bool Allowed(UpdateInfo u)
        {
            var p = (Settings.Get("updAttempt", "") ?? "").Split('|');
            if (p.Length == 3 && p[0] == u.Ver.ToString())
            {
                long t; int n; long.TryParse(p[1], out t); int.TryParse(p[2], out n);
                if ((DateTime.UtcNow - new DateTime(t, DateTimeKind.Utc)).TotalMinutes < 30 && n >= 2) return false;
            }
            return true;
        }
        static void Record(UpdateInfo u)
        {
            var p = (Settings.Get("updAttempt", "") ?? "").Split('|'); int n = 0;
            if (p.Length == 3 && p[0] == u.Ver.ToString()) { long t; long.TryParse(p[1], out t); if ((DateTime.UtcNow - new DateTime(t, DateTimeKind.Utc)).TotalMinutes < 30) int.TryParse(p[2], out n); }
            Settings.Set("updAttempt", u.Ver + "|" + DateTime.UtcNow.Ticks + "|" + (n + 1));
        }
        public static string LastError { get { try { var f = Path.Combine(Dir, "update.log"); return File.Exists(f) ? File.ReadAllText(f).Trim() : ""; } catch { return ""; } } }

        // Swaps the exe after this process exits (retrying while Windows/antivirus holds the file), then relaunches
        public static void InstallAndRestart(string newExe, UpdateInfo u = null)
        {
            if (u != null) Record(u);
            string exe = Process.GetCurrentProcess().MainModule.FileName; int pid = Process.GetCurrentProcess().Id;
            // Any other running GameBoost (e.g. the tray copy) locks the exe, so close them first
            foreach (var p in Process.GetProcessesByName(Process.GetCurrentProcess().ProcessName))
                if (p.Id != pid) { try { p.Kill(); p.WaitForExit(5000); } catch { } }
            string bat = Path.Combine(Dir, "apply_update.cmd"), log = Path.Combine(Dir, "update.log");
            try { File.Delete(log); } catch { }
            File.WriteAllText(bat,
                "@echo off\r\nset n=0\r\n" +
                "taskkill /F /IM \"" + Path.GetFileName(exe) + "\" /FI \"PID ne " + pid + "\" >nul 2>&1\r\n" +
                ":wait\r\ntasklist /fi \"PID eq " + pid + "\" | find \"" + pid + "\" >nul || goto swap\r\nset /a n+=1\r\nif %n% geq 20 (taskkill /PID " + pid + " /F >nul & timeout /t 2 /nobreak >nul & goto swap)\r\ntimeout /t 1 /nobreak >nul\r\ngoto wait\r\n" +
                ":swap\r\nset m=0\r\n:tryswap\r\n" +
                "copy /y \"" + newExe + "\" \"" + exe + "\" >nul 2>&1 && goto ok\r\n" +
                "set /a m+=1\r\nif %m% geq 15 goto fail\r\ntimeout /t 2 /nobreak >nul\r\ngoto tryswap\r\n" +
                ":fail\r\necho Could not replace GameBoost.exe (file in use or blocked by antivirus). > \"" + log + "\"\r\n" +
                "start \"\" \"" + exe + "\" --update-failed\r\ngoto end\r\n" +
                ":ok\r\ndel \"" + newExe + "\" >nul 2>&1\r\nstart \"\" \"" + exe + "\" --updated\r\n" +
                ":end\r\ndel \"%~f0\"\r\n");
            Process.Start(new ProcessStartInfo("cmd.exe", "/c \"" + bat + "\"") { CreateNoWindow = true, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden });
        }

        public static void CleanupOld()
        {
            try { var old = Process.GetCurrentProcess().MainModule.FileName + ".old"; if (File.Exists(old)) File.Delete(old); } catch { }
        }
    }
}
