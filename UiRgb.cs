using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace GameBoost
{
    class ColorSwatch : AnimControl
    {
        public Color Col = Color.Red; public bool Plus;
        public ColorSwatch() { Size = new Size(32, 32); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.Clear(Parent != null ? Parent.BackColor : Theme.Card); Theme.Hq(g);
            float lift = hover * 2 - press * 1.5f, shrink = press * 1.5f; var r = new RectangleF(3 + shrink, 3 - lift + shrink, Width - 7 - shrink * 2, Height - 7 - shrink * 2);
            using (var p = Theme.RR(r, 8))
            {
                if (Plus) { using (var pen = new Pen(Theme.Dim, 1.5f) { DashStyle = DashStyle.Dash }) g.DrawPath(pen, p); using (var f = Theme.F(12f, true)) using (var b = new SolidBrush(Theme.Dim)) g.DrawString("+", f, b, r, new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center }); return; }
                using (var b = new SolidBrush(Col)) g.FillPath(b, p);
                using (var pen = new Pen(Theme.Mix(Color.FromArgb(70, 255, 255, 255), Theme.Fg, sel), 1f + 1.5f * sel)) g.DrawPath(pen, p);
            }
        }
    }

    partial class MainForm
    {
                int rgbAllSeq, rgbAllSpeed = Math.Max(0, Math.Min(100, Settings.GetInt("rgbAllSpeed", 50))); bool rgbGpuTold, rgbBoxOpen; RgbIo rgbCli; List<RgbDevice> rgbDevs = new List<RgbDevice>();
        BlockingCollection<Action> rgbQ; Thread rgbThread; volatile int rgbState; // 0 off, 1 installing, 2 starting, 3 connected, 4 failed
        System.Windows.Forms.Timer rgbTimer; bool rgbScanned; uint rgbAllColor = 0xFF0050 /* blue-ish placeholder, replaced below */; int rgbAllBright = 100; string rgbLastAll = "";
        bool rgbTempOn; int rgbTempSrc; uint rgbTempLast = 0xFFFFFFFF; HashSet<uint> rgbTempReady = new HashSet<uint>();
        public double lastGpuT = double.NaN; public DateTime lastGpuTAt;
        Dictionary<string, System.Windows.Forms.Timer> debounce = new Dictionary<string, System.Windows.Forms.Timer>();

        static readonly Color[] Palette = { Color.FromArgb(255, 0, 0), Color.FromArgb(255, 90, 0), Color.FromArgb(255, 200, 0), Color.FromArgb(118, 214, 40), Color.FromArgb(0, 255, 60), Color.FromArgb(0, 230, 255),
                                            Color.FromArgb(0, 80, 255), Color.FromArgb(138, 43, 226), Color.FromArgb(255, 0, 200), Color.FromArgb(255, 255, 255), Color.FromArgb(255, 170, 100), Color.FromArgb(160, 215, 255) };


        // ---------------- worker ----------------
        DateTime rgbJobStart = DateTime.MaxValue, rgbLastProblem = DateTime.MinValue;
        void RgbRun(Action a)
        {
            // A lighting chip that stops answering can block its write forever; if a job hangs, start a fresh worker
            if (rgbQ != null && (DateTime.Now - rgbJobStart).TotalSeconds > 4)
            {
                rgbQ.CompleteAdding(); rgbQ = null; rgbJobStart = DateTime.MaxValue; rgbFxBusy = false;
                RgbProblem("A lighting controller stopped responding for a moment; GameBoost carried on without waiting for it.");
            }
            if (rgbQ == null)
            {
                var q = rgbQ = new BlockingCollection<Action>();
                rgbThread = new Thread(() =>
                {
                    CpuGuard.Name("RGB device writes");
                    foreach (var job in q.GetConsumingEnumerable())
                    {
                        rgbJobStart = DateTime.Now;
                        try { job(); var prob = rgbCli != null ? rgbCli.TakeProblem() : null; if (prob != null) RgbProblem(prob); }
                        catch (Exception ex) { RgbProblem("RGB: " + ex.Message); }
                        finally { rgbJobStart = DateTime.MaxValue; }
                    }
                }) { IsBackground = true, Name = "RGB", Priority = ThreadPriority.Normal };
                rgbThread.Start();
            }
            if (rgbQ.Count < 50) rgbQ.Add(a);
        }
        // At most one message every 15 s, and never a rebuild of the page (that made dropdowns unusable)
        // One notice at a time, never the same one twice within 10 minutes; while RGB Fusion is running (and you chose to
        // keep it) device hiccups are expected, so they go to the log only
        readonly Dictionary<string, DateTime> rgbSeen = new Dictionary<string, DateTime>();
        void RgbProblem(string msg)
        {
            lock (rgbSeen)
            {
                DateTime at; if (rgbSeen.TryGetValue(msg, out at) && (DateTime.Now - at).TotalMinutes < 10) return;
                rgbSeen[msg] = DateTime.Now;
            }
            if (Settings.GetInt("rgbCloseFusion", 0) != 1 && RgbDetect.FusionRunning()) { Log(msg); RgbFusionNote(); return; }
            if ((DateTime.Now - rgbLastProblem).TotalSeconds < 60) { Log(msg); return; } rgbLastProblem = DateTime.Now;
            Ui(() => Notify(msg, Theme.Warn));
        }
        DateTime rgbFusionNoted;
        void RgbFusionNote()
        {
            if ((DateTime.Now - rgbFusionNoted).TotalMinutes < 30) return; rgbFusionNoted = DateTime.Now;
            Ui(() => Notify("Gigabyte RGB Fusion is running and is also controlling your lights, so some changes may not stick. Close it, or turn on \"Close RGB Fusion automatically\" on the RGB page.", Theme.Warn));
        }
        void Ui(Action a) { try { if (!IsDisposed) BeginInvoke(a); } catch { } }

        // Streams GameBoost's own lighting patterns to the LEDs (~25 fps), only while a device is using one
        Thread rgbFxThread; volatile bool rgbFxBusy; readonly System.Diagnostics.Stopwatch rgbFxClock = System.Diagnostics.Stopwatch.StartNew();
        readonly Dictionary<string, double> fxCost = new Dictionary<string, double>(); readonly Dictionary<string, DateTime> fxNext = new Dictionary<string, DateTime>(); readonly Dictionary<string, double> fxGroupAt = new Dictionary<string, double>();
        void StartSoftFx()
        {
            if (rgbFxThread != null) return;
            rgbFxThread = new Thread(() =>
            {
                CpuGuard.Name("RGB patterns");
                while (!IsDisposed)
                {
                    var devs = rgbState == 3 && !rgbTempOn && rgbCli != null ? rgbDevs.Where(d => SoftFx.Is(d.Mode)).ToList() : null;
                    bool fading = rgbState == 3 && rgbCli != null && rgbCli.Fading;
                    if ((devs == null || devs.Count == 0) && !fading) { Thread.Sleep(rgbState == 3 ? 30 : 500); continue; }
                    if (devs == null) devs = new List<RgbDevice>();
                    Thread.Sleep(fading ? 25 : CpuGuard.Throttle ? 200 : 40);
                    if (rgbFxBusy && (DateTime.Now - rgbJobStart).TotalSeconds > 4) RgbRun(() => { });
                    if (rgbFxBusy || (rgbQ != null && rgbQ.Count > 0)) continue; // your clicks always go first
                    rgbFxBusy = true;
                    double t = rgbFxClock.Elapsed.TotalSeconds;
                    RgbRun(() => { try { var io = rgbCli; if (io == null) return; if (io.Fading) io.FadeTick(t); foreach (var d in devs)
                    {
                        var m = d.Mode; if (!SoftFx.Is(m) || io.IsFading(d) || io.IsHw(d)) continue;
                        // Slow buses (RAM over SMBus: the chip is polled in a tight loop for every byte) get fewer frames, so a
                        // pattern never costs more than ~15% of one core per device
                        // RAM sticks share one schedule (and one moment in the pattern), so both sticks always match
                        string gk = d.Type == 1 ? "ram" : d.Name; var now = DateTime.Now;
                        double avg; fxCost.TryGetValue(gk, out avg); DateTime due; fxNext.TryGetValue(gk, out due);
                        if (now < due && !(d.Type == 1 && fxGroupAt.ContainsKey(gk) && fxGroupAt[gk] == t)) continue;
                        fxGroupAt[gk] = t;
                        var sw = System.Diagnostics.Stopwatch.StartNew();
                        io.UpdateLeds(d, SoftFx.Frame(m, d.LedCount, t));
                        double ms = sw.Elapsed.TotalMilliseconds; avg = avg <= 0 ? ms : avg * 0.8 + ms * 0.2; fxCost[gk] = avg;
                        fxNext[gk] = now.AddMilliseconds(d.Type == 1 ? Math.Min(150, Math.Max(60, avg * 2)) : Math.Min(200, Math.Max(0, avg * 3 - 40)));
                    } } finally { rgbFxBusy = false; } });
                }
            }) { IsBackground = true, Name = "RGB patterns", Priority = ThreadPriority.BelowNormal };
            rgbFxThread.Start();
        }
        void Debounce(string key, int ms, Action a)
        {
            System.Windows.Forms.Timer t;
            if (!debounce.TryGetValue(key, out t)) { t = new System.Windows.Forms.Timer(); debounce[key] = t; }
            t.Stop(); t.Interval = ms; t.Tag = a;
            t.Tick -= DebounceTick; t.Tick += DebounceTick; t.Start();
        }
        void DebounceTick(object s, EventArgs e) { var t = (System.Windows.Forms.Timer)s; t.Stop(); var a = t.Tag as Action; if (a != null) a(); }

        // ---------------- page shown ----------------


        // ---------------- engine status / buttons ----------------


        // Starts the engine, connects and loads devices. restore = re-apply saved lighting afterwards.
        void RgbConnect(bool restart, bool rescan, bool restoreSaved = false)
        {
            if (rgbState == 1) return;
            if (rescan) Settings.Set("gpuI2cBad", 0);
            if (Settings.GetInt("rgbCloseFusion", 0) == 0 && RgbDetect.FusionRunning() && Visible && WindowState != FormWindowState.Minimized)
            {
                if (MessageBox.Show(this, "Gigabyte RGB Fusion is running in the background (GvLedServices). It keeps rewriting your lights, so anything GameBoost sets gets undone straight away.\n\nClose it now, and automatically whenever GameBoost controls RGB?\n(RGB Fusion stays installed.)", "GameBoost RGB", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
                    Settings.Set("rgbCloseFusion", 1);
                else Settings.Set("rgbCloseFusion", 2); // asked once; your answer is kept
            }
            rgbState = 2; rgbAllResync = true; Ui(() => { RgbUpdateTop(); rgbTimer.Stop(); });
            RgbRun(() =>
            {
                if (rgbCli != null) { rgbCli.Dispose(); rgbCli = null; }
                if (Settings.GetInt("rgbCloseFusion", 0) == 1 && RgbDetect.FusionRunning()) { RgbDetect.CloseFusion(); Thread.Sleep(500); }
                var cli = new RgbIo(); cli.Connect(); rgbCli = cli;
                List<RgbDevice> devs = cli.Devices();
                if (devs.Count == 0)
                {
                    RgbEngine.Error = "GameBoost's built-in RGB engine didn't find a controller it supports yet. Right now it supports Gigabyte / AORUS motherboards with RGB Fusion 2, both the USB chip (newer boards) and the SMBus chip (B450 / X470 / Z370 era): onboard lights, 12V RGB headers and the D_LED headers for fans and strips. More brands are being added: send the \"Found on this PC\" list so yours is next." + (RgbIo.LastLog.Length > 0 ? "\n\n" + RgbIo.LastLog.Trim() : "");
                    rgbState = 4;
                    Ui(() =>
                    {
                        RgbUpdateTop(); RgbRefreshEditor();
                        string steps = RgbIo.LastLog.Trim();
                        if (!restart && !rescan && restoreSaved && rgbBootTries > 0 && rgbBootTries < 4) return; // boot retry will try again
                        if (!restart && !rescan && restoreSaved) { Notify("RGB: no lighting controller answered at startup. Open the RGB page and press Try again.", Theme.Warn); return; }
                        if (rgbBoxOpen) return; rgbBoxOpen = true;
                        try {
                        if (Fusion2Smbus.NeedPawnIo)
                        {
                            if (MessageBox.Show(this, "Scan result:\n\n" + steps + "\n\nInstall PawnIO now and scan again?", "GameBoost RGB scan", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                                new Thread(() => { var e = CpuTemp.Install(); Ui(() => { if (e != null) Notify("PawnIO wasn't installed: " + e, Theme.Warn); else { rgbState = 0; RgbConnect(false, false, true); } }); }) { IsBackground = true }.Start();
                        }
                        else MessageBox.Show(this, "Scan result:\n\n" + steps, "GameBoost RGB scan", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        } finally { rgbBoxOpen = false; }
                    });
                    return;
                }
                rgbDevs = devs.OrderBy(d => TypeOrder(d.Type)).ThenBy(d => d.Name).ToList(); rgbTempReady.Clear(); rgbTempLast = 0xFFFFFFFF;
                rgbState = 3;
                if (restoreSaved) foreach (var d in rgbDevs) { try { RgbRestoreDevice(d); } catch { } }
                Ui(() => { RgbUpdateTop(); RgbBuildDevices(); FillScan(new List<RgbFind>()); rgbTimer.Start(); Notify("Scan finished: " + rgbDevs.Count + " RGB device" + (rgbDevs.Count == 1 ? "" : "s") + " found (" + string.Join(", ", rgbDevs.Select(x => x.Name)) + ")", Theme.Accent); if (!rgbDevs.Any(x => x.Type == 2)) { var gl = string.Join(" ", RgbIo.LastLog.Split('\n').Where(l => l.Contains("Graphics card") || l.Contains("This card") || l.Contains("Its ")).Select(l => l.Trim().TrimStart('•', ' '))); if (gl.Length == 0) gl = null; if (gl != null && !rgbGpuTold) { rgbGpuTold = true; Anim.Delay(3500, () => Notify(gl.Length > 220 ? gl.Substring(0, 220) + "…" : gl, Theme.Blue)); } } });
            });
        }
        static int TypeOrder(int t) { var o = new[] { 0, 1, 2, 3, 15, 4, 11, 5, 6, 7, 8 }; int i = Array.IndexOf(o, t); return i < 0 ? 99 : i; }

        void RgbStopAll()
        {
            rgbTimer.Stop(); Settings.Set("rgbOn", 0);
            RgbRun(() => { if (rgbCli != null) { rgbCli.Dispose(); rgbCli = null; } rgbState = 0; Ui(() => { rgbDevs.Clear(); RgbBuildDevices(); RgbUpdateTop("Stopped. Your lights keep their current colors until the PC restarts (or until you save a lighting mode to the device)."); }); });
        }

        void RgbPoll()
        {
            if (rgbCli == null) return;
            if (!rgbCli.Connected) throw new Exception("disconnected");
            if (Settings.GetInt("rgbCloseFusion", 0) == 1 && RgbDetect.FusionRunning()) { RgbDetect.CloseFusion(); foreach (var d in rgbDevs.ToList()) { try { RgbRestoreDevice(d); } catch { } } }
            rgbCli.Poll();
            if (rgbCli.ListChanged)
            {
                var devs = rgbCli.Devices().OrderBy(d => TypeOrder(d.Type)).ThenBy(d => d.Name).ToList();
                rgbDevs = devs; rgbTempReady.Clear();
                Ui(() => { RgbUpdateTop(); RgbBuildDevices(); FillScan(new List<RgbFind>()); });
            }
            if (rgbTempOn) RgbTempTick();
        }

        // Called at startup when RGB control was on: restart the engine quietly and put the saved lighting back
        int rgbBootTries;
        // Shutting down: turn every light off before Windows goes (motherboard RGB headers keep standby power, so otherwise the
        // fans / strips keep glowing after the PC is off). Not saved: your lighting comes back at the next start.
        bool rgbShutDone;
        void RgbShutdownOff()
        {
            if (rgbShutDone || rgbState != 3 || rgbCli == null || Settings.GetInt("rgbOffAtShutdown", 1) != 1) return; rgbShutDone = true;
            RgbIo.Smooth = false; var io = rgbCli; var devs = rgbDevs.ToList();
            var done = new System.Threading.ManualResetEventSlim();
            RgbRun(() =>
            {
                foreach (var d in devs)
                {
                    try
                    {
                        int idx = d.FindMode("Off");
                        if (idx >= 0) io.UpdateMode(d, idx, d.Modes[idx].Clone(), false);
                        else { int di = d.FindMode("Direct", "Custom", "Static"); if (di >= 0) { var m = d.Modes[di].Clone(); if (m.ModeColors && m.Colors.Count > 0) { m.Colors = m.Colors.Select(x => 0u).ToList(); m.ColorMode = 2; } if (m.HasBrightness) m.Brightness = m.BrMin; d.Colors = new uint[d.LedCount]; io.UpdateMode(d, di, m, false); if (m.PerLed && d.LedCount > 0) io.UpdateLeds(d, new uint[d.LedCount]); } }
                    }
                    catch { }
                }
                done.Set();
            });
            done.Wait(4000);
        }
        void RgbAutoStart()
        {
            if (Settings.GetInt("rgbOn", 0) != 1) return;
            rgbBootTries++; RgbConnect(false, false, true);
            Anim.Delay(25000, () =>
            {
                if (Settings.GetInt("rgbOn", 0) != 1) return;
                if (rgbState == 3 && rgbDevs.Count > 0) { if (rgbBootTries == 1) { rgbBootTries = 9; RgbRun(() => { foreach (var d in rgbDevs.ToList()) { try { RgbRestoreDevice(d); } catch { } } }); } }
                else if (rgbBootTries < 4 && rgbState != 1 && rgbState != 2) RgbAutoStart();
            });
        }

        // ---------------- "All devices" card ----------------

        Color? PickColor(Color start)
        {
            using (var cd = new ColorDialog { FullOpen = true, AnyColor = true, Color = start, CustomColors = Palette.Select(p => p.R | (p.G << 8) | (p.B << 16)).Concat(new[] { 0, 0, 0, 0 }).ToArray() })
                return cd.ShowDialog(this) == DialogResult.OK ? cd.Color : (Color?)null;
        }

        // Applies a quick effect to every device
        void RgbAll(string what)
        {
            if (rgbState != 3) return;
            rgbLastAll = what; uint col = rgbAllColor; int br = rgbAllBright; if (rgbTempOn && what != "off") { rgbTempOn = false; Settings.Set("rgbTemp", 0); Notify("Temperature colors turned off so your choice shows", Theme.Blue); RgbBuildAllCard(); }
            int seq = ++rgbAllSeq; var queued = DateTime.Now;
            if (rgbCli != null) { var sn = rgbCli.StuckNames(); if (sn.Length > 0) Log("RGB: giving these another try: " + sn); rgbCli.Unstick(); }
            Log("RGB All devices: " + what + " " + Rgb.Hex(col) + " requested (#" + seq + ", " + (rgbQ == null ? 0 : rgbQ.Count) + " job(s) waiting" + (rgbFxBusy ? ", pattern frame running" : "") + ")");
            RgbRun(() =>
            {
                int skipped = 0; var res = new List<string>(); var t0 = DateTime.Now;
                foreach (var d in rgbDevs.ToList())
                {
                    var dt = DateTime.Now; string c0 = rgbCli != null ? rgbCli.Counts(d) : "";
                    bool ok = what.StartsWith("fx:") ? RgbFx(d, what.Substring(3), AllFxColor(what.Substring(3), 0), br, rgbAllSpeed) : what == "static" ? RgbSolid(d, col, br, true) : what == "off" ? RgbOff(d) : what == "breathing" ? RgbEffect(d, col, br, "Breathing", "Breath", "Pulse", "Pulsing") : RgbEffect(d, col, br, "Rainbow Wave", "Spectrum Cycle", "Rainbow", "Color Cycle", "Colour Cycle", "Spectrum", "Cycle", "Wave");
                    if (!ok) skipped++;
                    res.Add(d.Name + (ok ? "" : " (skipped)") + " " + (int)(DateTime.Now - dt).TotalMilliseconds + "ms [" + (d.Mode != null ? d.Mode.Name : "?") + " " + c0 + "→" + (rgbCli != null ? rgbCli.Counts(d) : "") + "]");
                    Ui(() => RgbSaveDevice(d));
                }
                var slow = rgbCli != null ? rgbCli.TakeSlow() : new List<string>(); var sn2 = rgbCli != null ? rgbCli.StuckNames() : "";
                if (slow.Count > 0 || sn2.Length > 0) Log("RGB All devices #" + seq + ": slow " + string.Join("; ", slow) + (sn2.Length > 0 ? " · not responding: " + sn2 : ""));
                var riv = RgbDetect.FusionProcs.Concat(new[] { "SteelSeriesGG", "iCUE", "Corsair.Service" }).Where(n => System.Diagnostics.Process.GetProcessesByName(n).Length > 0).ToList();
                if (riv.Count > 0) Log("RGB: other lighting apps running: " + string.Join(", ", riv));
                Log("RGB All devices #" + seq + " done after " + (int)(t0 - queued).TotalMilliseconds + "ms wait: " + string.Join(", ", res));
                Ui(() => { RgbBuildChipsDots(); if (rgbModel != null) rgbModel.Invalidate(); if (skipped > 0) Notify(skipped + " device" + (skipped == 1 ? " doesn't" : "s don't") + " have that effect and kept their lighting", Theme.Blue); });
            });
        }

        // ---- device operations (worker thread) ----
        static void FillModeColors(RgbMode m, uint col)
        {
            int n = (int)Math.Max(1, Math.Min(m.ColMax, Math.Max(m.ColMin, (uint)m.Colors.Count)));
            m.Colors = Enumerable.Repeat(col, n).ToList(); m.ColorMode = 2;
        }
        static void SetBright(RgbMode m, int pct)
        {
            if (!m.HasBrightness) return;
            long lo = m.BrMin, hi = m.BrMax; m.Brightness = (uint)(lo + (hi - lo) * pct / 100);
        }
        bool RgbSolid(RgbDevice d, uint col, int br, bool direct)
        {
            int idx = direct ? d.FindMode("Direct", "Custom", "Static") : d.FindMode("Static", "Direct", "Custom");
            if (idx < 0) idx = d.Modes.FindIndex(m => m.PerLed || m.ModeColors);
            if (idx < 0) return false;
            var m = d.Modes[idx].Clone(); SetBright(m, br); uint c = m.HasBrightness ? col : Rgb.Scale(col, br);
            if (m.ModeColors && m.ColMax > 0 && !(m.PerLed && direct)) FillModeColors(m, c); else if (m.PerLed) m.ColorMode = 1;
            if (m.PerLed && d.LedCount > 0) d.Colors = Enumerable.Repeat(c, d.LedCount).ToArray(); // the mode switch already sends the new colors, never the old ones
            rgbCli.UpdateMode(d, idx, m);
            if (m.PerLed && d.LedCount > 0) rgbCli.UpdateLeds(d, Enumerable.Repeat(c, d.LedCount).ToArray());
            return true;
        }
        bool RgbOff(RgbDevice d)
        {
            int idx = d.FindMode("Off");
            if (idx >= 0 && d.Modes[idx].Name.Equals("Off", StringComparison.OrdinalIgnoreCase)) { rgbCli.UpdateMode(d, idx, d.Modes[idx].Clone()); return true; }
            return RgbSolid(d, 0, 100, true);
        }
        // A GameBoost lighting pattern on one device. Devices that can't be driven per LED (some graphics cards) get their
        // closest built-in effect instead, so "All devices" always shows something sensible everywhere.
        // Pattern colors chosen on "All devices", remembered per pattern (default: the pattern's own colors)
        static uint AllFxColor(string fx, int k)
        {
            string v = Settings.Get("rgbAllFx_" + fx + "_" + k, null); if (!string.IsNullOrEmpty(v)) return Rgb.FromHex(v);
            int i = Array.FindIndex(SoftFx.All, x => x.Name == fx); if (i < 0) return 0xFFFFFF;
            var m = SoftFx.Mode(i); return k < m.Colors.Count ? m.Colors[k] : 0;
        }
        bool RgbFx(RgbDevice d, string name, uint col, int br, int speed)
        {
            int idx = d.Modes.FindIndex(x => x.Name == name && SoftFx.Is(x));
            if (idx >= 0)
            {
                var m = d.Modes[idx].Clone(); SetBright(m, br); if (m.HasSpeed) m.Speed = (uint)(m.SpeedMin + (m.SpeedMax - m.SpeedMin) * speed / 100);
                if (m.ModeColors && m.Colors.Count > 0) { m.Colors = m.Colors.ToList(); for (int k = 0; k < m.Colors.Count; k++) m.Colors[k] = AllFxColor(name, k); }
                rgbCli.UpdateMode(d, idx, m); return true;
            }
            string n = name.ToLowerInvariant();
            if (n.Contains("rainbow") || n == "aurora") return RgbEffect(d, col, br, "Rainbow Wave", "Spectrum Cycle", "Rainbow", "Color Cycle", "Colour Cycle", "Spectrum", "Cycle", "Wave") || RgbSolid(d, col, br, true);
            if (n == "heartbeat") return RgbEffect(d, col, br, "Breathing", "Breath", "Pulse", "Pulsing") || RgbSolid(d, col, br, true);
            if (n == "police" || n == "color strobe" || n == "twinkle") return RgbEffect(d, col, br, "Flashing", "Double Flash", "Flash", "Strobe", "Wink") || RgbSolid(d, col, br, true);
            if (n == "comet" || n == "meteor rain" || n == "theater chase" || n == "color wave") return RgbEffect(d, col, br, "Marquee", "Slide", "Drip", "Wave", "Rainbow Wave") || RgbSolid(d, col, br, true);
            if (n == "fire") return RgbSolid(d, 0x0028FF, br, true);   // orange-red (packed R | G<<8 | B<<16)
            if (n == "ocean") return RgbSolid(d, 0xFF6000, br, true);  // deep blue
            return RgbSolid(d, col, br, true);
        }
        bool RgbEffect(RgbDevice d, uint col, int br, params string[] names)
        {
            int idx = d.FindMode(names); if (idx < 0) return false;
            var m = d.Modes[idx].Clone(); SetBright(m, br);
            if (m.ModeColors && m.ColMax > 0 && names[0] == "Breathing") FillModeColors(m, m.HasBrightness ? col : Rgb.Scale(col, br));
            rgbCli.UpdateMode(d, idx, m);
            if (m.PerLed && d.LedCount > 0 && names[0] == "Breathing") rgbCli.UpdateLeds(d, Enumerable.Repeat(m.HasBrightness ? col : Rgb.Scale(col, br), d.LedCount).ToArray());
            return true;
        }

        // ---- temperature colors ----
        static uint TempColor(double t, bool cpu)
        {
            if (cpu) t -= 10;
            double[][] stops = { new double[] { 45, 0, 80, 255 }, new double[] { 60, 0, 255, 90 }, new double[] { 70, 255, 210, 0 }, new double[] { 80, 255, 0, 0 } };
            if (double.IsNaN(t)) t = 45;
            if (t <= stops[0][0]) return (uint)((int)stops[0][1] | (int)stops[0][2] << 8 | (int)stops[0][3] << 16);
            for (int i = 1; i < stops.Length; i++)
                if (t <= stops[i][0])
                {
                    double k = (t - stops[i - 1][0]) / (stops[i][0] - stops[i - 1][0]);
                    int r = (int)(stops[i - 1][1] + (stops[i][1] - stops[i - 1][1]) * k), g = (int)(stops[i - 1][2] + (stops[i][2] - stops[i - 1][2]) * k), b = (int)(stops[i - 1][3] + (stops[i][3] - stops[i - 1][3]) * k);
                    return (uint)(r | g << 8 | b << 16);
                }
            return 255;
        }
        void RgbTempTick()
        {
            if (rgbCli == null || rgbState != 3) return;
            double t;
            if (rgbTempSrc == 1) t = ThermalZone.CpuC();
            else if (!double.IsNaN(lastGpuT) && (DateTime.Now - lastGpuTAt).TotalSeconds < 6) t = lastGpuT;
            else { var q = Nv.Available ? Nv.Query("temperature.gpu") : null; t = Nv.Num(q, "temperature.gpu"); if (!double.IsNaN(t)) { lastGpuT = t; lastGpuTAt = DateTime.Now; } }
            if (double.IsNaN(t)) return;
            uint col = Rgb.Scale(TempColor(t, rgbTempSrc == 1), rgbAllBright);
            if (rgbTempLast != 0xFFFFFFFF)
            {
                var a = Rgb.Unpack(col); var b = Rgb.Unpack(rgbTempLast);
                if (Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B) < 12) return; // no visible change, no hardware writes
            }
            rgbTempLast = col;
            foreach (var d in rgbDevs.ToList())
            {
                try
                {
                    var m = d.Mode;
                    if (!rgbTempReady.Contains(d.Id) || m == null) { RgbSolid(d, col, 100, true); rgbTempReady.Add(d.Id); continue; }
                    if (m.PerLed && d.LedCount > 0) rgbCli.UpdateLeds(d, Enumerable.Repeat(col, d.LedCount).ToArray());
                    else if (m.ModeColors) { var mm = m.Clone(); FillModeColors(mm, col); rgbCli.UpdateMode(d, d.ActiveMode, mm); }
                }
                catch { if (!rgbCli.Connected) throw; }
            }
        }

        // ---------------- saving / restoring each device ----------------
        // RAM sticks get new bus addresses (and can be found in a different order) on each boot, so their saved settings are
        // keyed by name only; everything else by name + location
        static string KeyOf(RgbDevice d) { string k = d.Type == 1 ? d.Name.Split(new[] { "  (" }, StringSplitOptions.None)[0].Trim() + "|ram" : d.Key; uint h = 2166136261; foreach (char ch in k) { h ^= ch; h *= 16777619; } return "rgbdev_" + h.ToString("X8"); }
        void RgbSaveDevice(RgbDevice d)
        {
            var m = d.UserMode; if (m == null) return;
            string leds = d.Colors.Length > 0 && d.Colors.All(x => x == d.Colors[0]) ? "*" + Rgb.Hex(d.Colors[0]) : string.Join(",", d.Colors.Select(Rgb.Hex));
            string v = string.Join("|", new[] { m.Name.Replace("|", "/"), m.Speed.ToString(), m.Brightness.ToString(), m.Direction.ToString(), m.ColorMode.ToString(), string.Join(",", m.Colors.Select(Rgb.Hex)), leds, string.Join(",", d.Zones.Select(z => z.Count.ToString())) });
            Settings.Set(KeyOf(d), v);
        }
        void RgbRestoreDevice(RgbDevice d) { RgbRestoreDevice(d, true); }
        void RgbRestoreDevice(RgbDevice d, bool sizes0)
        {
            string v = Settings.Get(KeyOf(d), null); if (string.IsNullOrEmpty(v)) return;
            var p = v.Split('|'); if (p.Length < 8) return;
            // zone sizes (ARGB headers) first, since they change the LED count
            var sizes = p[7].Split(',').Select(x => { uint n; return uint.TryParse(x, out n) ? n : 0u; }).ToArray(); bool resized = false;
            // only LED counts you set yourself are restored (older versions saved the 32-LED guess, which cut long chains in half)
            if (sizes0 && Settings.GetInt("gbled_user", 0) == 1)
            for (int i = 0; i < d.Zones.Count && i < sizes.Length; i++)
                if (d.Zones[i].Resizable && sizes[i] != d.Zones[i].Count && sizes[i] >= d.Zones[i].Min && sizes[i] <= d.Zones[i].Max) { rgbCli.ResizeZone(d, i, (int)sizes[i]); resized = true; }
            if (resized) { Thread.Sleep(300); var nd = rgbCli.Refresh(d); CopyDev(nd, d); }
            int idx = d.Modes.FindIndex(x => x.Name.Replace("|", "/") == p[0]); if (idx < 0) return;
            var m = d.Modes[idx].Clone(); uint u;
            if (uint.TryParse(p[1], out u) && m.HasSpeed) m.Speed = u;
            if (uint.TryParse(p[2], out u) && m.HasBrightness) m.Brightness = u;
            if (uint.TryParse(p[3], out u) && m.HasDirection) m.Direction = u;
            if (uint.TryParse(p[4], out u)) m.ColorMode = u;
            if (p[5].Length > 0 && m.ColMax > 0) { var cs = p[5].Split(',').Select(Rgb.FromHex).ToList(); if (cs.Count >= m.ColMin && cs.Count <= m.ColMax) m.Colors = cs; }
            rgbCli.UpdateMode(d, idx, m);
            if (m.PerLed && d.LedCount > 0)
            {
                uint[] cols = p[6].StartsWith("*") ? Enumerable.Repeat(Rgb.FromHex(p[6].Substring(1)), d.LedCount).ToArray() : p[6].Split(',').Where(x => x.Length == 6).Select(Rgb.FromHex).ToArray();
                if (cols.Length == d.LedCount) rgbCli.UpdateLeds(d, cols);
            }
        }
        static void CopyDev(RgbDevice from, RgbDevice to) { to.Modes = from.Modes; to.Zones = from.Zones; to.LedCount = from.LedCount; to.Colors = from.Colors; to.ActiveMode = from.ActiveMode; }

        // ---------------- per-device cards ----------------



        // Sends the device's (edited) active mode, then the LED colors if the mode uses them; saves afterwards

    }
}
