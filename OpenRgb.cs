using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace GameBoost
{
    // ---------------- Device model (mirrors OpenRGB's RGBController) ----------------
    class RgbMode
    {
        public string Name; public int Value; public uint Flags, SpeedMin, SpeedMax, BrMin, BrMax, ColMin, ColMax, Speed, Brightness, Direction, ColorMode;
        public List<uint> Colors = new List<uint>();
        public bool HasSpeed { get { return (Flags & 1) != 0; } }
        public bool HasDirLR { get { return (Flags & 2) != 0; } }
        public bool HasDirUD { get { return (Flags & 4) != 0; } }
        public bool HasDirHV { get { return (Flags & 8) != 0; } }
        public bool HasDirection { get { return (Flags & 14) != 0; } }
        public bool HasBrightness { get { return (Flags & 16) != 0; } }
        public bool PerLed { get { return (Flags & 32) != 0; } }
        public bool ModeColors { get { return (Flags & 64) != 0; } }
        public bool RandomColor { get { return (Flags & 128) != 0; } }
        public bool CanSave { get { return (Flags & 256) != 0; } }
        public RgbMode Clone() { var m = (RgbMode)MemberwiseClone(); m.Colors = new List<uint>(Colors); return m; }
    }
    class RgbZone { public string Name; public int Type; public uint Min, Max, Count; public bool Resizable { get { return Max > Min; } } }
    class RgbDevice
    {
        public uint Id; public int Type; public string Name = "", Vendor = "", Desc = "", Version = "", Serial = "", Location = "";
        public int ActiveMode; public List<RgbMode> Modes = new List<RgbMode>(); public List<RgbZone> Zones = new List<RgbZone>();
        public int LedCount; public uint[] Colors = new uint[0];
        public string Key { get { return (Name + "|" + Location).Replace("\r", "").Replace("\n", ""); } }
        public RgbMode Mode { get { return ActiveMode >= 0 && ActiveMode < Modes.Count ? Modes[ActiveMode] : null; } }
        // While GameBoost drives a pattern / fade it briefly flips ActiveMode to the per-LED mode; Hold keeps what you chose,
        // so saving / profiles / the UI never record that internal "Custom" state
        public volatile int Hold = -1;
        public RgbMode UserMode { get { int h = Hold; return h >= 0 && h < Modes.Count ? Modes[h] : Mode; } }
        public int UserIdx { get { int h = Hold; return h >= 0 && h < Modes.Count ? h : ActiveMode; } }
        public int FindMode(params string[] names)
        {
            foreach (var n in names) for (int i = 0; i < Modes.Count; i++) if (Modes[i].Name.Equals(n, StringComparison.OrdinalIgnoreCase)) return i;
            foreach (var n in names) for (int i = 0; i < Modes.Count; i++) if (Modes[i].Name.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0) return i;
            return -1;
        }
        public static readonly string[] TypeNames = { "Motherboard", "Memory (RAM)", "Graphics card", "CPU cooler / AIO", "LED strip", "Keyboard", "Mouse", "Mousepad", "Headset", "Headset stand", "Controller", "Light", "Speaker", "Virtual", "Storage", "Case / fans", "Microphone", "Accessory", "Keypad", "Laptop", "Monitor", "Other" };
        public string TypeName { get { return Type >= 0 && Type < TypeNames.Length ? TypeNames[Type] : "Other"; } }
    }

    static class Rgb
    {
        public static uint Pack(System.Drawing.Color c) { return (uint)(c.R | (c.G << 8) | (c.B << 16)); }
        public static System.Drawing.Color Unpack(uint v) { return System.Drawing.Color.FromArgb((int)(v & 255), (int)((v >> 8) & 255), (int)((v >> 16) & 255)); }
        public static string Hex(uint v) { var c = Unpack(v); return c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2"); }
        public static uint FromHex(string h) { try { int r = Convert.ToInt32(h.Substring(0, 2), 16), g = Convert.ToInt32(h.Substring(2, 2), 16), b = Convert.ToInt32(h.Substring(4, 2), 16); return (uint)(r | (g << 8) | (b << 16)); } catch { return 0; } }
        public static uint Scale(uint v, int pct) { var c = Unpack(v); pct = Math.Max(0, Math.Min(100, pct)); return (uint)(c.R * pct / 100 | (c.G * pct / 100) << 8 | (c.B * pct / 100) << 16); }
    }

    // ---------------- OpenRGB SDK client (protocol 4; any OpenRGB 0.9+ server negotiates down to it) ----------------
    class OpenRgbClient : IDisposable
    {
        public const uint ProtoWanted = 4;
        TcpClient tcp; NetworkStream ns; readonly object lk = new object();
        public uint Proto; public volatile bool ListChanged; public bool Connected { get { try { return tcp != null && tcp.Connected; } catch { return false; } } }

        public static bool PortOpen(int port = 6742)
        {
            try { using (var t = new TcpClient()) { var ar = t.BeginConnect("127.0.0.1", port, null, null); bool ok = ar.AsyncWaitHandle.WaitOne(400) && t.Connected; try { t.EndConnect(ar); } catch { ok = false; } return ok; } }
            catch { return false; }
        }

        public bool Connect(int port = 6742)
        {
            try
            {
                tcp = new TcpClient { NoDelay = true, ReceiveTimeout = 8000, SendTimeout = 5000 };
                var ar = tcp.BeginConnect("127.0.0.1", port, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(1500)) { tcp.Close(); tcp = null; return false; }
                tcp.EndConnect(ar); ns = tcp.GetStream();
                lock (lk)
                {
                    Send(0, 40, BitConverter.GetBytes(ProtoWanted));
                    byte[] r; try { r = Expect(40, 3000); } catch { r = null; }
                    uint server = r != null && r.Length >= 4 ? BitConverter.ToUInt32(r, 0) : 0;
                    Proto = Math.Min(ProtoWanted, server);
                    Send(0, 50, Encoding.ASCII.GetBytes("GameBoost\0"));
                }
                return true;
            }
            catch { Dispose(); return false; }
        }

        void Send(uint dev, uint id, byte[] data)
        {
            data = data ?? new byte[0];
            var b = new byte[16 + data.Length];
            Encoding.ASCII.GetBytes("ORGB").CopyTo(b, 0);
            BitConverter.GetBytes(dev).CopyTo(b, 4); BitConverter.GetBytes(id).CopyTo(b, 8); BitConverter.GetBytes((uint)data.Length).CopyTo(b, 12);
            data.CopyTo(b, 16); ns.Write(b, 0, b.Length);
        }
        void ReadFull(byte[] b, int n)
        {
            int got = 0; while (got < n) { int k = ns.Read(b, got, n - got); if (k <= 0) throw new IOException("OpenRGB closed the connection"); got += k; }
        }
        // Reads packets until one with the wanted id arrives; notifications in between are noted
        byte[] Expect(uint id, int timeoutMs = 15000)
        {
            tcp.ReceiveTimeout = timeoutMs; var h = new byte[16];
            while (true)
            {
                ReadFull(h, 16);
                if (h[0] != 'O' || h[1] != 'R' || h[2] != 'G' || h[3] != 'B') throw new IOException("Bad packet from OpenRGB");
                uint pid = BitConverter.ToUInt32(h, 8), size = BitConverter.ToUInt32(h, 12);
                if (size > 64 * 1024 * 1024) throw new IOException("Packet too large");
                var d = new byte[size]; ReadFull(d, (int)size);
                if (pid == id) return d;
                if (pid == 100) ListChanged = true;
            }
        }
        // Drain notifications without blocking
        public void Poll()
        {
            lock (lk)
            {
                try { while (ns != null && ns.DataAvailable) { var h = new byte[16]; ReadFull(h, 16); var d = new byte[BitConverter.ToUInt32(h, 12)]; ReadFull(d, d.Length); if (BitConverter.ToUInt32(h, 8) == 100) ListChanged = true; } }
                catch { }
            }
        }

        public List<RgbDevice> Devices()
        {
            lock (lk)
            {
                ListChanged = false;
                Send(0, 0, null); var c = Expect(0); uint n = BitConverter.ToUInt32(c, 0);
                var list = new List<RgbDevice>();
                for (uint i = 0; i < n && i < 256; i++)
                {
                    Send(i, 1, Proto >= 1 ? BitConverter.GetBytes(Proto) : null);
                    var d = Expect(1, 20000);
                    try { var dev = Parse(d, Proto); dev.Id = i; list.Add(dev); } catch { }
                }
                return list;
            }
        }

        public RgbDevice Refresh(RgbDevice old)
        {
            lock (lk) { Send(old.Id, 1, Proto >= 1 ? BitConverter.GetBytes(Proto) : null); var d = Expect(1, 20000); var dev = Parse(d, Proto); dev.Id = old.Id; return dev; }
        }

        // ---- parsing ----
        class R
        {
            public byte[] b; public int p;
            public uint U() { uint v = BitConverter.ToUInt32(b, p); p += 4; return v; }
            public int I() { int v = BitConverter.ToInt32(b, p); p += 4; return v; }
            public ushort S() { ushort v = BitConverter.ToUInt16(b, p); p += 2; return v; }
            public string Str() { int n = S(); string s = n > 0 ? Encoding.UTF8.GetString(b, p, n).TrimEnd('\0') : ""; p += n; return s; }
            public void Skip(int n) { p += n; }
        }
        static RgbMode ParseMode(R r, uint proto)
        {
            var m = new RgbMode { Name = r.Str() };
            if (proto < 6) m.Value = r.I();
            m.Flags = r.U(); m.SpeedMin = r.U(); m.SpeedMax = r.U();
            if (proto >= 3) { m.BrMin = r.U(); m.BrMax = r.U(); }
            m.ColMin = r.U(); m.ColMax = r.U(); m.Speed = r.U();
            if (proto >= 3) m.Brightness = r.U();
            m.Direction = r.U(); m.ColorMode = r.U();
            int nc = r.S(); for (int i = 0; i < nc; i++) m.Colors.Add(r.U());
            return m;
        }
        public static RgbDevice Parse(byte[] d, uint proto)
        {
            var r = new R { b = d, p = 4 }; // skip data_size
            var dev = new RgbDevice { Type = r.I(), Name = r.Str() };
            if (proto >= 1) dev.Vendor = r.Str();
            dev.Desc = r.Str(); dev.Version = r.Str(); dev.Serial = r.Str(); dev.Location = r.Str();
            int nm = r.S(); dev.ActiveMode = r.I();
            for (int i = 0; i < nm; i++) dev.Modes.Add(ParseMode(r, proto));
            int nz = r.S();
            for (int i = 0; i < nz; i++)
            {
                var z = new RgbZone { Name = r.Str(), Type = r.I(), Min = r.U(), Max = r.U(), Count = r.U() };
                r.Skip(r.S()); // matrix map
                if (proto >= 4) { int ns = r.S(); for (int s = 0; s < ns; s++) { r.Str(); r.I(); r.U(); r.U(); } }
                if (proto >= 5) r.U();
                dev.Zones.Add(z);
            }
            dev.LedCount = r.S();
            for (int i = 0; i < dev.LedCount; i++) { r.Str(); if (proto < 6) r.U(); }
            int ncol = r.S(); dev.Colors = new uint[ncol]; for (int i = 0; i < ncol; i++) dev.Colors[i] = r.U();
            return dev;
        }

        // ---- commands ----
        static byte[] ModeBytes(RgbMode m, uint proto)
        {
            var ms = new MemoryStream(); var w = new BinaryWriter(ms);
            var nb = Encoding.UTF8.GetBytes(m.Name + "\0"); w.Write((ushort)nb.Length); w.Write(nb);
            if (proto < 6) w.Write(m.Value);
            w.Write(m.Flags); w.Write(m.SpeedMin); w.Write(m.SpeedMax);
            if (proto >= 3) { w.Write(m.BrMin); w.Write(m.BrMax); }
            w.Write(m.ColMin); w.Write(m.ColMax); w.Write(m.Speed);
            if (proto >= 3) w.Write(m.Brightness);
            w.Write(m.Direction); w.Write(m.ColorMode);
            w.Write((ushort)m.Colors.Count); foreach (var c in m.Colors) w.Write(c);
            return ms.ToArray();
        }
        static byte[] WithSize(byte[] body) { var b = new byte[body.Length + 4]; BitConverter.GetBytes((uint)b.Length).CopyTo(b, 0); body.CopyTo(b, 4); return b; }

        public void UpdateMode(RgbDevice dev, int idx, RgbMode m, bool save = false)
        {
            var mb = ModeBytes(m, Proto); var body = new byte[4 + mb.Length]; BitConverter.GetBytes(idx).CopyTo(body, 0); mb.CopyTo(body, 4);
            lock (lk) Send(dev.Id, save ? 1102u : 1101u, WithSize(body));
            dev.Modes[idx] = m.Clone(); dev.ActiveMode = idx;
        }
        public void SetCustomMode(RgbDevice dev) { lock (lk) Send(dev.Id, 1100, null); }
        public void UpdateLeds(RgbDevice dev, uint[] colors)
        {
            var body = new byte[2 + colors.Length * 4]; BitConverter.GetBytes((ushort)colors.Length).CopyTo(body, 0);
            for (int i = 0; i < colors.Length; i++) BitConverter.GetBytes(colors[i]).CopyTo(body, 2 + i * 4);
            lock (lk) Send(dev.Id, 1050, WithSize(body));
            dev.Colors = (uint[])colors.Clone();
        }
        public void ResizeZone(RgbDevice dev, int zone, int size)
        {
            var b = new byte[8]; BitConverter.GetBytes(zone).CopyTo(b, 0); BitConverter.GetBytes(size).CopyTo(b, 4);
            lock (lk) Send(dev.Id, 1000, b);
        }
        public void Rescan() { lock (lk) if (Proto >= 5) Send(0, 140, null); }

        public void Dispose() { try { if (ns != null) ns.Close(); } catch { } try { if (tcp != null) tcp.Close(); } catch { } ns = null; tcp = null; }
    }

    // ---------------- RGB engine: OpenRGB (open source), downloaded on request and run hidden ----------------
    static class RgbEngine
    {
        public const string Version = "1.1";
        public const string Url = "https://codeberg.org/OpenRGB/OpenRGB/releases/download/release_1.1/OpenRGB_1.1_Windows_64_8e16de2.zip";
        public const int Port = 6742;
        public static string Dir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GameBoost", "OpenRGB"); } }
        static Process proc; public static string Error = "";
        public static bool UsingExternal;

        static string FindExe(string root)
        {
            try { return Directory.Exists(root) ? Directory.GetFiles(root, "OpenRGB.exe", SearchOption.AllDirectories).FirstOrDefault() : null; } catch { return null; }
        }
        public static string Exe { get { return FindExe(Dir); } }
        public static bool Installed { get { return Exe != null; } }
        // A copy of OpenRGB the user installed themselves
        public static string UserExe
        {
            get
            {
                foreach (var p in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) })
                { var e = Path.Combine(p ?? "", "OpenRGB", "OpenRGB.exe"); if (File.Exists(e)) return e; }
                return null;
            }
        }

        public static string Install(Action<int, string> progress)
        {
            string zip = Path.Combine(Path.GetTempPath(), "GameBoost_OpenRGB.zip"), tmp = Dir + ".new";
            try
            {
                ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;
                using (var w = new WebClient())
                {
                    w.Headers[HttpRequestHeader.UserAgent] = "GameBoost/" + Updater.Current;
                    var done = new ManualResetEvent(false); Exception err = null;
                    w.DownloadProgressChanged += (s, e) => progress(e.ProgressPercentage * 85 / 100, "Downloading OpenRGB " + Version + "...  " + (e.BytesReceived / 1048576.0).ToString("0.0") + " MB" + (e.TotalBytesToReceive > 0 ? " of " + (e.TotalBytesToReceive / 1048576.0).ToString("0.0") + " MB" : ""));
                    w.DownloadFileCompleted += (s, e) => { err = e.Error; done.Set(); };
                    w.DownloadFileAsync(new Uri(Url), zip); done.WaitOne();
                    if (err != null) throw err;
                }
                if (new FileInfo(zip).Length < 1000000) throw new Exception("the download was incomplete");
                progress(90, "Unpacking...");
                if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
                System.IO.Compression.ZipFile.ExtractToDirectory(zip, tmp);
                if (FindExe(tmp) == null) throw new Exception("OpenRGB.exe wasn't in the download");
                Stop();
                if (Directory.Exists(Dir)) Directory.Delete(Dir, true);
                Directory.Move(tmp, Dir);
                progress(100, "Installed");
                return null;
            }
            catch (Exception ex) { try { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); } catch { } return ex.Message; }
            finally { try { File.Delete(zip); } catch { } }
        }

        // Starts our hidden OpenRGB server (local only) unless an OpenRGB server is already running
        public static bool Start()
        {
            Error = "";
            string exe = Exe;
            if (OpenRgbClient.PortOpen(Port))
            {
                // Our own copy left running (e.g. after a crash)? Adopt it so it's managed like normal
                if ((proc == null || proc.HasExited) && exe != null)
                    foreach (var p in Process.GetProcessesByName("OpenRGB")) { try { if (string.Equals(p.MainModule.FileName, exe, StringComparison.OrdinalIgnoreCase)) proc = p; } catch { } }
                UsingExternal = proc == null || proc.HasExited; return true;
            }
            if (exe == null) { Error = "OpenRGB isn't installed"; return false; }
            try
            {
                foreach (var p in Process.GetProcessesByName("OpenRGB")) { try { if (string.Equals(p.MainModule.FileName, exe, StringComparison.OrdinalIgnoreCase)) p.Kill(); } catch { } }
                proc = Process.Start(new ProcessStartInfo(exe, "--server --server-host 127.0.0.1 --server-port " + Port + " --localconfig --noautoconnect")
                { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden, WorkingDirectory = Path.GetDirectoryName(exe) });
                UsingExternal = false;
                for (int i = 0; i < 120; i++) // detection can take a while on the first run
                {
                    if (proc.HasExited) { Error = "OpenRGB stopped while starting (exit code " + proc.ExitCode + ")"; return false; }
                    if (OpenRgbClient.PortOpen(Port)) return true;
                    Thread.Sleep(500);
                }
                Error = "OpenRGB didn't start its server within 60 seconds"; return false;
            }
            catch (Exception ex) { Error = ex.Message; return false; }
        }

        public static void Stop()
        {
            try { if (proc != null && !proc.HasExited) { proc.Kill(); proc.WaitForExit(3000); } } catch { }
            proc = null;
        }

        public static void Uninstall() { Stop(); try { if (Directory.Exists(Dir)) Directory.Delete(Dir, true); } catch { } }
    }
}
