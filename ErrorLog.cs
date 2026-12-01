using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace GameBoost
{
    // Any unexpected error is written to %LocalAppData%\GameBoost\errors.txt instead of popping up dialogs
    static class ErrorLog
    {
        static DateTime last = DateTime.MinValue; static int count;
        public static string FilePath { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GameBoost", "errors.txt"); } }
        public static void Report(Exception ex)
        {
            if (ex == null) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                var fi = new FileInfo(FilePath); if (fi.Exists && fi.Length > 512 * 1024) fi.Delete();
                if (count++ < 200) File.AppendAllText(FilePath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " v" + Updater.Current + "\r\n" + ex + "\r\n\r\n");
            }
            catch { }
            try
            {
                if ((DateTime.Now - last).TotalSeconds < 20) return; last = DateTime.Now;
                var f = Application.OpenForms.Count > 0 ? Application.OpenForms[0] as MainForm : null;
                if (f != null && !f.IsDisposed) f.BeginInvoke((Action)(() => f.ShowError(ex)));
            }
            catch { }
        }
    }
}
