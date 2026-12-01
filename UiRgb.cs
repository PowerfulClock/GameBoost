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
        public Color Col = Color.Red; public bool Sel; public bool Plus;
        public ColorSwatch() { Size = new Size(32, 32); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.Clear(Parent != null ? Parent.BackColor : Theme.Card); Theme.Hq(g);
            float lift = hover * 2; var r = new RectangleF(3, 3 - lift, Width - 7, Height - 7);
            using (var p = Theme.RR(r, 8))
            {
                if (Plus) { using (var pen = new Pen(Theme.Dim, 1.5f) { DashStyle = DashStyle.Dash }) g.DrawPath(pen, p); using (var f = Theme.F(12f, true)) using (var b = new SolidBrush(Theme.Dim)) g.DrawString("+", f, b, r, new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center }); return; }
                using (var b = new SolidBrush(Col)) g.FillPath(b, p);
                using (var pen = new Pen(Sel ? Theme.Fg : Color.FromArgb(70, 255, 255, 255), Sel ? 2.5f : 1f)) g.DrawPath(pen, p);
            }
        }
    }

    partial class MainForm
    {
        FlowLayoutPanel rgbFlow; StackCard rgbTop, rgbScanCard, rgbAllCard; Label rgbStatus, rgbProgTxt, rgbRivals; ProgressLine rgbBar; FlowLayoutPanel rgbBtns;
        OpenRgbClient rgbCli; List<RgbDevice> rgbDevs = new List<RgbDevice>(); List<StackCard> rgbCards = new List<StackCard>();
        BlockingCollection<Action> rgbQ; Thread rgbThread; volatile int rgbState; // 0 off, 1 installing, 2 starting, 3 connected, 4 failed
        System.Windows.Forms.Timer rgbTimer; bool rgbScanned; uint rgbAllColor = 0xFF0050 /* blue-ish placeholder, replaced below */; int rgbAllBright = 100; string rgbLastAll = "";
        bool rgbTempOn; int rgbTempSrc; uint rgbTempLast = 0xFFFFFFFF; HashSet<uint> rgbTempReady = new HashSet<uint>();
        public double lastGpuT = double.NaN; public DateTime lastGpuTAt;
        Dictionary<string, System.Windows.Forms.Timer> debounce = new Dictionary<string, System.Windows.Forms.Timer>();

        static readonly Color[] Palette = { Color.FromArgb(255, 0, 0), Color.FromArgb(255, 90, 0), Color.FromArgb(255, 200, 0), Color.FromArgb(118, 214, 40), Color.FromArgb(0, 255, 60), Color.FromArgb(0, 230, 255),
                                            Color.FromArgb(0, 80, 255), Color.FromArgb(138, 43, 226), Color.FromArgb(255, 0, 200), Color.FromArgb(255, 255, 255), Color.FromArgb(255, 170, 100), Color.FromArgb(160, 215, 255) };

        Panel BuildRgb()
        {
            rgbAllColor = Rgb.FromHex(Settings.Get("rgbAllColor", "0050FF")); rgbAllBright = Math.Max(5, Math.Min(100, Settings.GetInt("rgbAllBright", 100)));
            rgbTempOn = Settings.GetInt("rgbTemp", 0) == 1; rgbTempSrc = Settings.GetInt("rgbTempSrc", 0) == 1 ? 1 : 0;
            var page = NewPage(); rgbFlow = VFlow(); page.Controls.Add(rgbFlow);

            // ---- engine / status ----
            rgbTop = new StackCard { Glow = Theme.Pink, Margin = new Padding(0, 0, 0, 12) };
            rgbTop.AddRow(Wrap("RGB CONTROL", 8f, Theme.Dim, true), 0);
            rgbStatus = Wrap("", 15f, Theme.Fg, true); rgbTop.AddRow(rgbStatus, 4);
            rgbTop.AddRow(Wrap("GameBoost controls RGB through OpenRGB " + RgbEngine.Version + ", the free open-source lighting engine that supports thousands of devices from every major brand: RGB memory, motherboards and their ARGB fan/strip headers, graphics cards, AIO coolers, fan hubs, keyboards, mice and more. " +
                "It's downloaded once from OpenRGB's official site, runs hidden in the background, and only accepts connections from this PC.", 9f, Theme.Dim), 8);
            rgbBar = new ProgressLine { Height = 8, Visible = false }; rgbTop.AddRow(rgbBar, 10); rgbTop.Resize += (o, e) => { rgbBar.Left = 22; rgbBar.Width = rgbTop.Width - 44; };
            rgbProgTxt = Wrap("", 9f, Theme.Blue); rgbTop.AddRow(rgbProgTxt, 4);
            rgbRivals = Wrap("", 9f, Theme.Warn); rgbTop.AddRow(rgbRivals, 6);
            rgbBtns = new FlowLayoutPanel { Height = 46, BackColor = Theme.Card }; rgbTop.AddRow(rgbBtns, 10);
            rgbFlow.Controls.Add(rgbTop);

            // ---- quick scan ----
            rgbScanCard = new StackCard { Glow = Theme.Blue, Margin = new Padding(0, 0, 0, 12) };
            rgbScanCard.AddRow(Wrap("RGB FOUND ON THIS PC", 8f, Theme.Dim, true), 0);
            rgbScanCard.AddRow(Wrap("Scanning...", 10f, Theme.Dim), 6);
            rgbFlow.Controls.Add(rgbScanCard);

            rgbAllCard = AllDevicesCard(); rgbAllCard.Visible = false; rgbFlow.Controls.Add(rgbAllCard);

            rgbTimer = new System.Windows.Forms.Timer { Interval = 3000 };
            rgbTimer.Tick += (s, e) => { if (rgbState == 3) RgbRun(RgbPoll); };
            RgbUpdateTop();
            return page;
        }

        // ---------------- worker ----------------
        void RgbRun(Action a)
        {
            if (rgbQ == null)
            {
                rgbQ = new BlockingCollection<Action>();
                rgbThread = new Thread(() =>
                {
                    foreach (var job in rgbQ.GetConsumingEnumerable())
                    {
                        try { job(); }
                        catch (Exception ex)
                        {
                            if (rgbCli != null && !rgbCli.Connected && rgbState == 3)
                            { rgbState = 4; try { BeginInvoke((Action)(() => { RgbUpdateTop("Lost connection to the RGB engine: " + ex.Message); })); } catch { } }
                        }
                    }
                }) { IsBackground = true, Name = "RGB" };
                rgbThread.Start();
            }
            if (rgbQ.Count < 50) rgbQ.Add(a);
        }
        void Ui(Action a) { try { if (!IsDisposed) BeginInvoke(a); } catch { } }
        void Debounce(string key, int ms, Action a)
        {
            System.Windows.Forms.Timer t;
            if (!debounce.TryGetValue(key, out t)) { t = new System.Windows.Forms.Timer(); debounce[key] = t; }
            t.Stop(); t.Interval = ms; t.Tag = a;
            t.Tick -= DebounceTick; t.Tick += DebounceTick; t.Start();
        }
        void DebounceTick(object s, EventArgs e) { var t = (System.Windows.Forms.Timer)s; t.Stop(); var a = t.Tag as Action; if (a != null) a(); }

        // ---------------- page shown ----------------
        void RgbShown()
        {
            var riv = RgbDetect.RunningRivals();
            rgbRivals.Text = riv.Count == 0 ? "" : "⚠  " + string.Join(", ", riv) + (riv.Count == 1 ? " is" : " are") + " running. These also control RGB and will fight GameBoost for the same lights. Close " + (riv.Count == 1 ? "it" : "them") + " (or turn off their lighting control) for reliable results.";
            rgbTop.Relayout();
            if (rgbScanned) return; rgbScanned = true;
            new Thread(() =>
            {
                var found = RgbDetect.Scan();
                Ui(() => FillScan(found));
            }) { IsBackground = true }.Start();
        }

        void FillScan(List<RgbFind> found)
        {
            foreach (var c in rgbScanCard.Rows.Skip(1).ToList()) { rgbScanCard.Controls.Remove(c); rgbScanCard.Rows.Remove(c); c.Dispose(); }
            if (rgbState == 3 && rgbDevs.Count > 0)
            {
                rgbScanCard.AddRow(Wrap("✔ The full scan found " + rgbDevs.Count + " RGB device" + (rgbDevs.Count == 1 ? "" : "s") + ". Configure them below.", 11f, Theme.Accent, true), 6);
                foreach (var g in rgbDevs.GroupBy(d => d.TypeName))
                    rgbScanCard.AddRow(Wrap(g.Key + ":   " + string.Join(",   ", g.Select(d => d.Name)), 9.5f, Theme.Fg), 6);
            }
            else if (found.Count == 0)
            {
                rgbScanCard.AddRow(Wrap("The quick scan didn't recognise any RGB hardware by name. That doesn't mean there isn't any: RGB on memory and many motherboards can only be seen by the full scan. Set up RGB control above to run it.", 9.5f, Theme.Fg), 6);
            }
            else
            {
                rgbScanCard.AddRow(Wrap("✔ " + found.Count + " RGB device" + (found.Count == 1 ? "" : "s") + " found by the quick scan", 11f, Theme.Accent, true), 6);
                foreach (var f in found.OrderBy(x => CatOrder(x.Category)))
                {
                    rgbScanCard.AddRow(Wrap(f.Category + ":   " + f.Name, 10f, Theme.Fg, true), 8);
                    rgbScanCard.AddRow(Wrap(f.Detail + (f.Confirmed ? "  ·  supported" : ""), 8.5f, f.Confirmed ? Theme.Accent : Theme.Dim, false, 0), 1);
                }
                if (rgbState != 3) rgbScanCard.AddRow(Wrap("Set up RGB control above to run the full scan and control everything, including fans and strips on your motherboard's ARGB headers.", 9f, Theme.Dim), 10);
            }
            rgbScanCard.Relayout();
        }
        static int CatOrder(string c) { var o = new[] { "Motherboard", "Memory (RAM)", "Graphics card", "CPU cooler / AIO", "Fans / lighting hub", "LED strip", "Keyboard", "Mouse", "Mousepad", "Headset" }; int i = Array.IndexOf(o, c); return i < 0 ? 99 : i; }

        // ---------------- engine status / buttons ----------------
        void RgbUpdateTop(string note = null)
        {
            if (rgbStatus == null) return;
            rgbBtns.Controls.Clear();
            Func<string, int, bool, Action, ModernButton> B = (t, w, p, a) => { var b = new ModernButton(t, w, p, "") { Margin = new Padding(0, 4, 10, 0) }; b.Click += (o, e) => a(); rgbBtns.Controls.Add(b); return b; };
            switch (rgbState)
            {
                case 1: rgbStatus.Text = "Installing the RGB engine..."; rgbStatus.ForeColor = Theme.Blue; break;
                case 2: rgbStatus.Text = "Starting the RGB engine and scanning your hardware..."; rgbStatus.ForeColor = Theme.Blue; break;
                case 3:
                    rgbStatus.Text = "✔ " + rgbDevs.Count + " RGB device" + (rgbDevs.Count == 1 ? "" : "s") + " under control"; rgbStatus.ForeColor = Theme.Accent;
                    B("Rescan hardware", 170, false, () => RgbConnect(true, true, true));
                    if (!RgbEngine.UsingExternal) B("Stop RGB control", 170, false, RgbStopAll);
                    break;
                case 4:
                    rgbStatus.Text = "RGB engine problem"; rgbStatus.ForeColor = Theme.Warn;
                    B("Try again", 140, true, () => RgbConnect(false, false));
                    if (RgbEngine.Installed) B("Reinstall engine", 170, false, () => RgbSetup(true));
                    break;
                default:
                    bool inst = RgbEngine.Installed;
                    rgbStatus.Text = inst ? "RGB control is off" : "RGB control isn't set up yet"; rgbStatus.ForeColor = Theme.Fg;
                    B(inst ? "Turn on RGB control" : "Set up RGB control", 210, true, () => RgbSetup(false));
                    if (inst) B("Remove RGB engine", 180, false, () =>
                    {
                        if (MessageBox.Show(this, "Remove the RGB engine (OpenRGB) from GameBoost's folder? Your lights stay as they are until the PC restarts.", "GameBoost", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
                        RgbEngine.Uninstall(); Settings.Set("rgbOn", 0); RgbUpdateTop("Removed.");
                    });
                    break;
            }
            rgbProgTxt.Text = note ?? (rgbState == 4 ? RgbEngine.Error : rgbState == 3 && RgbEngine.UsingExternal ? "Using the OpenRGB that's already running on this PC." : "");
            rgbProgTxt.ForeColor = rgbState == 4 ? Theme.Warn : Theme.Blue;
            rgbBar.Visible = rgbState == 1 || rgbState == 2; rgbBar.Busy = rgbState == 2;
            rgbTop.Relayout();
        }

        void RgbSetup(bool reinstall)
        {
            if (rgbState == 1 || rgbState == 2) return;
            bool needPawn = !CpuTemp.Installed;
            if (needPawn && MessageBox.Show(this, "RGB memory and many motherboards are reached through the PawnIO driver, the same signed open-source driver GameBoost uses for CPU temperature and fan control.\n\n" +
                "Note: FACEIT anti-cheat refuses to run while PawnIO is installed. If you play FACEIT games, choose No (your other RGB devices still work).\n\nInstall PawnIO now?", "GameBoost RGB", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) needPawn = false;
            rgbState = 1; RgbUpdateTop("Preparing..."); rgbBar.Set(0);
            new Thread(() =>
            {
                string err = null;
                if (reinstall || !RgbEngine.Installed)
                    err = RgbEngine.Install((p, t) => Ui(() => { rgbBar.Set(p / 100f); rgbProgTxt.Text = t; rgbTop.Relayout(); }));
                if (err == null && needPawn) { Ui(() => { rgbProgTxt.Text = "Installing PawnIO (approve the installer if it asks)..."; rgbTop.Relayout(); }); var pe = CpuTemp.Install(); if (pe != null) Ui(() => Notify("PawnIO wasn't installed: " + pe + ". RAM and some motherboard RGB won't show up.", Theme.Warn)); }
                Ui(() =>
                {
                    if (err != null) { rgbState = 4; RgbEngine.Error = "Couldn't download the RGB engine: " + err; RgbUpdateTop(); return; }
                    Settings.Set("rgbOn", 1); rgbState = 0; RgbConnect(false, false);
                });
            }) { IsBackground = true }.Start();
        }

        // Starts the engine, connects and loads devices. restore = re-apply saved lighting afterwards.
        void RgbConnect(bool restart, bool rescan, bool restoreSaved = false)
        {
            if (rgbState == 1) return;
            rgbState = 2; Ui(() => { RgbUpdateTop(); rgbTimer.Stop(); });
            RgbRun(() =>
            {
                if (rgbCli != null) { rgbCli.Dispose(); rgbCli = null; }
                if (restart && !RgbEngine.UsingExternal) RgbEngine.Stop();
                if (!RgbEngine.Start()) { rgbState = 4; Ui(() => RgbUpdateTop()); return; }
                var cli = new OpenRgbClient(); bool ok = false;
                for (int i = 0; i < 20 && !(ok = cli.Connect(RgbEngine.Port)); i++) Thread.Sleep(500);
                if (!ok) { RgbEngine.Error = "Couldn't connect to the RGB engine"; rgbState = 4; Ui(() => RgbUpdateTop()); return; }
                rgbCli = cli;
                // The first scan can take a while (SMBus probing); wait until the device list settles
                List<RgbDevice> devs = cli.Devices(); var t0 = DateTime.Now; int stable = 0;
                while ((DateTime.Now - t0).TotalSeconds < 40 && stable < 3)
                {
                    Thread.Sleep(2000); cli.Poll();
                    var again = cli.ListChanged || devs.Count == 0 ? cli.Devices() : devs;
                    stable = again.Count == devs.Count && again.Count > 0 ? stable + 1 : 0; devs = again;
                    if (devs.Count > 0 && !cli.ListChanged && (DateTime.Now - t0).TotalSeconds > 8) break;
                }
                rgbDevs = devs.OrderBy(d => TypeOrder(d.Type)).ThenBy(d => d.Name).ToList(); rgbTempReady.Clear(); rgbTempLast = 0xFFFFFFFF;
                rgbState = 3;
                if (restoreSaved) foreach (var d in rgbDevs) { try { RgbRestoreDevice(d); } catch { } }
                Ui(() => { RgbUpdateTop(); RgbBuildDevices(); FillScan(new List<RgbFind>()); rgbTimer.Start(); });
            });
        }
        static int TypeOrder(int t) { var o = new[] { 0, 1, 2, 3, 15, 4, 11, 5, 6, 7, 8 }; int i = Array.IndexOf(o, t); return i < 0 ? 99 : i; }

        void RgbStopAll()
        {
            rgbTimer.Stop(); Settings.Set("rgbOn", 0);
            RgbRun(() => { if (rgbCli != null) { rgbCli.Dispose(); rgbCli = null; } RgbEngine.Stop(); rgbState = 0; Ui(() => { rgbDevs.Clear(); RgbBuildDevices(); RgbUpdateTop("Stopped. Your lights keep their current colors until the PC restarts (or until you save a lighting mode to the device)."); }); });
        }

        void RgbPoll()
        {
            if (rgbCli == null) return;
            if (!rgbCli.Connected) throw new Exception("disconnected");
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
        void RgbAutoStart()
        {
            if (Settings.GetInt("rgbOn", 0) != 1 || !RgbEngine.Installed) return;
            RgbConnect(false, false, true);
        }

        // ---------------- "All devices" card ----------------
        StackCard AllDevicesCard()
        {
            var c = new StackCard { Glow = Theme.Accent, Margin = new Padding(0, 0, 0, 12) };
            c.AddRow(Wrap("ALL DEVICES", 8f, Theme.Dim, true), 0);
            c.AddRow(Wrap("Pick a color and an effect to apply to everything at once. Devices that don't have an effect keep their current lighting.", 9f, Theme.Dim), 4);
            var sw = new FlowLayoutPanel { Height = 40, BackColor = Theme.Card };
            var swatches = new List<ColorSwatch>();
            Action mark = () => { foreach (var s in swatches) { s.Sel = Rgb.Pack(s.Col) == rgbAllColor; s.Invalidate(); } };
            foreach (var col in Palette)
            {
                var s = new ColorSwatch { Col = col, Margin = new Padding(0, 0, 4, 0) }; swatches.Add(s);
                s.Click += (o, e) => { rgbAllColor = Rgb.Pack(s.Col); Settings.Set("rgbAllColor", Rgb.Hex(rgbAllColor)); mark(); RgbAll(rgbLastAll == "" || rgbLastAll == "off" || rgbLastAll == "rainbow" ? "static" : rgbLastAll); };
                sw.Controls.Add(s);
            }
            var custom = new ColorSwatch { Plus = true, Margin = new Padding(6, 0, 0, 0) }; sw.Controls.Add(custom);
            custom.Click += (o, e) => { var p = PickColor(Rgb.Unpack(rgbAllColor)); if (p == null) return; rgbAllColor = Rgb.Pack(p.Value); Settings.Set("rgbAllColor", Rgb.Hex(rgbAllColor)); mark(); RgbAll(rgbLastAll == "" || rgbLastAll == "off" || rgbLastAll == "rainbow" ? "static" : rgbLastAll); };
            mark(); c.AddRow(sw, 10);

            var fx = new FlowLayoutPanel { Height = 46, BackColor = Theme.Card };
            foreach (var x in new[] { new[] { "Static", "static" }, new[] { "Breathing", "breathing" }, new[] { "Rainbow", "rainbow" }, new[] { "All off", "off" } })
            { var b = new ModernButton(x[0], 120, x[1] == "static", "") { Margin = new Padding(0, 4, 10, 0) }; string k = x[1]; b.Click += (o, e) => RgbAll(k); fx.Controls.Add(b); }
            c.AddRow(fx, 8);

            c.AddRow(Wrap("BRIGHTNESS", 8f, Theme.Dim, true), 12);
            var br = new ModernSlider { Min = 5, Max = 100, Step = 5, Unit = "%", Signed = false }; br.SetInstant(rgbAllBright);
            br.ValueChanged += (o, e) => { rgbAllBright = br.Value; Settings.Set("rgbAllBright", rgbAllBright); Debounce("allbr", 250, () => { if (rgbLastAll != "" && rgbLastAll != "off") RgbAll(rgbLastAll); }); };
            c.AddRow(br, 4); c.Resize += (o, e) => { br.Left = 22; br.Width = c.Width - 44; };

            // Temperature colors
            var trow = new Panel { Height = 34, BackColor = Theme.Card };
            var tsw = new ToggleSwitch { Checked = rgbTempOn };
            var tl = new Label { Text = "Temperature colors: lights shift blue → green → yellow → red as your", Font = Theme.F(10f, true), ForeColor = Theme.Fg, AutoSize = true, Location = new Point(0, 7), BackColor = Theme.Card };
            var tsrc = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, BackColor = Theme.Card2, ForeColor = Theme.Fg, Font = Theme.F(9.5f), Width = 120 };
            tsrc.Items.AddRange(new object[] { "GPU heats up", "CPU heats up" }); tsrc.SelectedIndex = rgbTempSrc;
            trow.Controls.AddRange(new Control[] { tl, tsrc, tsw });
            trow.Resize += (o, e) => { tsrc.Location = new Point(tl.Right + 6, 3); tsw.Location = new Point(trow.Width - 56, 2); };
            tsrc.SelectedIndexChanged += (o, e) => { rgbTempSrc = tsrc.SelectedIndex; Settings.Set("rgbTempSrc", rgbTempSrc); rgbTempLast = 0xFFFFFFFF; };
            tsw.Toggled += (o, e) =>
            {
                rgbTempOn = tsw.Checked; Settings.Set("rgbTemp", rgbTempOn ? 1 : 0); rgbTempLast = 0xFFFFFFFF; rgbTempReady.Clear();
                if (!rgbTempOn) RgbRun(() => { foreach (var d in rgbDevs.ToList()) { try { RgbRestoreDevice(d); } catch { } } Ui(RgbBuildDevices); });
                else RgbRun(RgbTempTick);
            };
            c.AddRow(trow, 14); c.Resize += (o, e) => { trow.Left = 22; trow.Width = c.Width - 44; };
            c.AddRow(Wrap("Updates every 3 seconds with almost no CPU use. Below ~45 °C blue, ~60 °C green, ~70 °C yellow, 80 °C+ red (CPU runs ~10 °C hotter, so its scale is shifted).", 8.5f, Theme.Dim), 2);
            return c;
        }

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
            RgbRun(() =>
            {
                int skipped = 0;
                foreach (var d in rgbDevs.ToList())
                {
                    bool ok = what == "static" ? RgbSolid(d, col, br, false) : what == "off" ? RgbOff(d) : what == "breathing" ? RgbEffect(d, col, br, "Breathing", "Breath", "Pulse", "Pulsing") : RgbEffect(d, col, br, "Rainbow Wave", "Spectrum Cycle", "Rainbow", "Color Cycle", "Colour Cycle", "Spectrum", "Cycle", "Wave");
                    if (!ok) skipped++;
                    Ui(() => RgbSaveDevice(d));
                }
                Ui(() => { RgbBuildDevices(); if (skipped > 0) Notify(skipped + " device" + (skipped == 1 ? " doesn't" : "s don't") + " have that effect and kept their lighting", Theme.Blue); });
            });
        }
        void RgbBuildAllCard() { int i = rgbFlow.Controls.IndexOf(rgbAllCard); var n = AllDevicesCard(); n.Visible = rgbAllCard.Visible; rgbFlow.Controls.Add(n); rgbFlow.Controls.SetChildIndex(n, i); rgbFlow.Controls.Remove(rgbAllCard); rgbAllCard.Dispose(); rgbAllCard = n; n.Width = rgbFlow.ClientSize.Width - 22; n.Relayout(); }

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
        static string KeyOf(RgbDevice d) { uint h = 2166136261; foreach (char ch in d.Key) { h ^= ch; h *= 16777619; } return "rgbdev_" + h.ToString("X8"); }
        void RgbSaveDevice(RgbDevice d)
        {
            var m = d.Mode; if (m == null) return;
            string leds = d.Colors.Length > 0 && d.Colors.All(x => x == d.Colors[0]) ? "*" + Rgb.Hex(d.Colors[0]) : string.Join(",", d.Colors.Select(Rgb.Hex));
            string v = string.Join("|", new[] { m.Name.Replace("|", "/"), m.Speed.ToString(), m.Brightness.ToString(), m.Direction.ToString(), m.ColorMode.ToString(), string.Join(",", m.Colors.Select(Rgb.Hex)), leds, string.Join(",", d.Zones.Select(z => z.Count.ToString())) });
            Settings.Set(KeyOf(d), v);
        }
        void RgbRestoreDevice(RgbDevice d)
        {
            string v = Settings.Get(KeyOf(d), null); if (string.IsNullOrEmpty(v)) return;
            var p = v.Split('|'); if (p.Length < 8) return;
            // zone sizes (ARGB headers) first, since they change the LED count
            var sizes = p[7].Split(',').Select(x => { uint n; return uint.TryParse(x, out n) ? n : 0u; }).ToArray(); bool resized = false;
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
        void RgbBuildDevices()
        {
            foreach (var c in rgbCards) { rgbFlow.Controls.Remove(c); c.Dispose(); }
            rgbCards.Clear();
            rgbAllCard.Visible = rgbState == 3 && rgbDevs.Count > 0;
            if (rgbState != 3) return;
            if (rgbDevs.Count == 0)
            {
                var c = new StackCard { Glow = Theme.Warn, Margin = new Padding(0, 0, 0, 12) };
                c.AddRow(Wrap("No RGB devices were found", 12f, Theme.Warn, true), 0);
                c.AddRow(Wrap("• Close other RGB apps (Armoury Crate, iCUE, Mystic Light, RGB Fusion, SignalRGB) and press Rescan hardware.\n• RAM and many motherboards need the PawnIO driver (installed during setup).\n• Fans and strips plugged into the motherboard's ARGB headers appear as zones of the motherboard once it's found.\n• Very new hardware may not be supported by OpenRGB yet.", 9.5f, Theme.Fg), 8);
                rgbFlow.Controls.Add(c); c.Width = rgbFlow.ClientSize.Width - 22; c.Relayout(); rgbCards.Add(c); return;
            }
            foreach (var d in rgbDevs) { var c = DevCard(d); rgbFlow.Controls.Add(c); c.Width = rgbFlow.ClientSize.Width - 22; c.Relayout(); rgbCards.Add(c); }
        }

        void RgbRebuildCard(RgbDevice d)
        {
            int i = rgbDevs.IndexOf(d); if (i < 0 || i >= rgbCards.Count) { RgbBuildDevices(); return; }
            var old = rgbCards[i]; int at = rgbFlow.Controls.IndexOf(old); var n = DevCard(d);
            rgbFlow.Controls.Add(n); rgbFlow.Controls.SetChildIndex(n, at); rgbFlow.Controls.Remove(old); old.Dispose(); rgbCards[i] = n;
            n.Width = rgbFlow.ClientSize.Width - 22; n.Relayout();
        }

        static Color TypeColor(int t) { return t == 1 ? Theme.Blue : t == 2 ? Theme.Accent : t == 0 ? Theme.Pink : t == 3 || t == 15 ? Color.FromArgb(0, 200, 220) : Theme.Warn; }
        ComboBox Combo(int w) { return new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, BackColor = Theme.Card2, ForeColor = Theme.Fg, Font = Theme.F(9.5f), Width = w, Margin = new Padding(0, 6, 14, 0) }; }
        Label FL(string t) { return new Label { Text = t, Font = Theme.F(9f, true), ForeColor = Theme.Dim, AutoSize = true, BackColor = Theme.Card, Margin = new Padding(0, 10, 6, 0) }; }

        // Sends the device's (edited) active mode, then the LED colors if the mode uses them; saves afterwards
        void PushMode(RgbDevice d, RgbMode m, bool rebuild)
        {
            int idx = d.ActiveMode; var mm = m.Clone(); uint[] leds = (uint[])d.Colors.Clone();
            RgbRun(() => { rgbCli.UpdateMode(d, idx, mm); if (mm.PerLed && leds.Length > 0) rgbCli.UpdateLeds(d, leds); Ui(() => { RgbSaveDevice(d); if (rebuild) RgbRebuildCard(d); }); });
        }

        StackCard DevCard(RgbDevice d)
        {
            var c = new StackCard { Glow = TypeColor(d.Type), Margin = new Padding(0, 0, 0, 12) };
            c.AddRow(Wrap(d.Name, 12.5f, Theme.Fg, true), 0);
            c.AddRow(Wrap(d.TypeName + (d.Vendor.Length > 0 && d.Name.IndexOf(d.Vendor, StringComparison.OrdinalIgnoreCase) < 0 ? "  ·  " + d.Vendor : "") + "  ·  " + d.LedCount + " LED" + (d.LedCount == 1 ? "" : "s") + (d.Zones.Count > 1 ? " in " + d.Zones.Count + " zones" : ""), 9f, Theme.Dim), 2);
            var m = d.Mode != null ? d.Mode.Clone() : null;
            if (m == null || d.Modes.Count == 0) { c.AddRow(Wrap("This device reports no lighting modes.", 9.5f, Theme.Dim), 8); return c; }

            // effect + direction
            var row = new FlowLayoutPanel { Height = 40, BackColor = Theme.Card, WrapContents = false };
            row.Controls.Add(FL("EFFECT"));
            var cm = Combo(200); foreach (var x in d.Modes) cm.Items.Add(x.Name); cm.SelectedIndex = Math.Max(0, Math.Min(d.Modes.Count - 1, d.ActiveMode)); row.Controls.Add(cm);
            cm.SelectedIndexChanged += (o, e) =>
            {
                int idx = cm.SelectedIndex; if (idx == d.ActiveMode) return;
                var nm = d.Modes[idx].Clone();
                if (nm.ModeColors && nm.ColMax > 0 && (nm.Colors.Count == 0 || nm.Colors.All(x => x == 0))) FillModeColors(nm, rgbAllColor);
                uint[] leds = d.Colors.Length > 0 && d.Colors.All(x => x == 0) ? Enumerable.Repeat(rgbAllColor, d.LedCount).ToArray() : (uint[])d.Colors.Clone();
                if (rgbTempOn) { rgbTempOn = false; Settings.Set("rgbTemp", 0); RgbBuildAllCard(); }
                RgbRun(() => { rgbCli.UpdateMode(d, idx, nm); if (nm.PerLed && leds.Length > 0) rgbCli.UpdateLeds(d, leds); Ui(() => { RgbSaveDevice(d); RgbRebuildCard(d); }); });
            };
            if (m.HasDirection)
            {
                var opts = new List<KeyValuePair<uint, string>>();
                if (m.HasDirLR) { opts.Add(new KeyValuePair<uint, string>(0, "Left")); opts.Add(new KeyValuePair<uint, string>(1, "Right")); }
                if (m.HasDirUD) { opts.Add(new KeyValuePair<uint, string>(2, "Up")); opts.Add(new KeyValuePair<uint, string>(3, "Down")); }
                if (m.HasDirHV) { opts.Add(new KeyValuePair<uint, string>(4, "Horizontal")); opts.Add(new KeyValuePair<uint, string>(5, "Vertical")); }
                row.Controls.Add(FL("DIRECTION")); var cd = Combo(130); foreach (var kv in opts) cd.Items.Add(kv.Value);
                int sel = opts.FindIndex(kv => kv.Key == m.Direction); cd.SelectedIndex = sel >= 0 ? sel : 0; row.Controls.Add(cd);
                cd.SelectedIndexChanged += (o, e) => { m.Direction = opts[cd.SelectedIndex].Key; PushMode(d, m, false); };
            }
            c.AddRow(row, 10);

            // speed / brightness
            Action<string, uint, uint, uint, Action<uint>> slider = (title, lo, hi, cur, set) =>
            {
                c.AddRow(Wrap(title, 8f, Theme.Dim, true), 10);
                var s = new ModernSlider { Min = 0, Max = 100, Step = 5, Unit = "%", Signed = false };
                long span = (long)hi - lo; s.SetInstant(span == 0 ? 100 : (int)Math.Round(((long)cur - lo) * 100.0 / span));
                s.ValueChanged += (o, e) => { set((uint)(lo + span * s.Value / 100)); Debounce("s" + d.Id + title, 200, () => PushMode(d, m, false)); };
                c.AddRow(s, 2); c.Resize += (o, e) => { s.Left = 22; s.Width = c.Width - 44; };
            };
            if (m.HasSpeed && m.SpeedMin != m.SpeedMax) slider("SPEED", m.SpeedMin, m.SpeedMax, m.Speed, v => m.Speed = v);
            if (m.HasBrightness && m.BrMin != m.BrMax) slider("BRIGHTNESS", m.BrMin, m.BrMax, m.Brightness, v => m.Brightness = v);

            // colors
            if (m.ModeColors && m.ColMax > 0 && m.ColorMode != 1)
            {
                c.AddRow(Wrap(m.ColMax > 1 ? "EFFECT COLORS" : "COLOR", 8f, Theme.Dim, true), 12);
                var cr = new FlowLayoutPanel { Height = 40, BackColor = Theme.Card };
                int n = (int)Math.Max(1, Math.Max(m.ColMin, (uint)m.Colors.Count)); while (m.Colors.Count < n) m.Colors.Add(rgbAllColor);
                bool random = m.ColorMode == 3;
                for (int i = 0; i < m.Colors.Count && !random; i++)
                {
                    int k = i; var s = new ColorSwatch { Col = Rgb.Unpack(m.Colors[i]), Margin = new Padding(0, 0, 6, 0) };
                    s.Click += (o, e) => { var p = PickColor(s.Col); if (p == null) return; s.Col = p.Value; s.Invalidate(); m.Colors[k] = Rgb.Pack(p.Value); m.ColorMode = 2; PushMode(d, m, false); };
                    cr.Controls.Add(s);
                }
                if (!random && m.Colors.Count < m.ColMax) { var add = new ColorSwatch { Plus = true }; add.Click += (o, e) => { m.Colors.Add(rgbAllColor); m.ColorMode = 2; PushMode(d, m, true); }; cr.Controls.Add(add); }
                if (!random && m.Colors.Count > Math.Max(1, m.ColMin)) { var rm = new ModernButton("Remove last", 120, false, "") { Height = 30, Margin = new Padding(10, 1, 0, 0) }; rm.Click += (o, e) => { m.Colors.RemoveAt(m.Colors.Count - 1); PushMode(d, m, true); }; cr.Controls.Add(rm); }
                if (m.RandomColor) { var rb = new ModernButton(random ? "Use my colors" : "Random colors", 140, false, "") { Height = 30, Margin = new Padding(10, 1, 0, 0) }; rb.Click += (o, e) => { m.ColorMode = random ? 2u : 3u; PushMode(d, m, true); }; cr.Controls.Add(rb); }
                c.AddRow(cr, 4);
            }
            else if (m.RandomColor && m.ColorMode == 3) c.AddRow(Wrap("Colors: random", 9f, Theme.Dim), 10);
            if (m.PerLed && d.LedCount > 0)
            {
                c.AddRow(Wrap("COLORS  (whole device, or each zone)", 8f, Theme.Dim, true), 12);
                var cr = new FlowLayoutPanel { Height = 40, BackColor = Theme.Card };
                var all = new ColorSwatch { Col = Rgb.Unpack(d.Colors.Length > 0 ? d.Colors[0] : rgbAllColor), Margin = new Padding(0, 0, 4, 0) }; cr.Controls.Add(all); cr.Controls.Add(FL("All LEDs"));
                all.Click += (o, e) => { var p = PickColor(all.Col); if (p == null) return; uint v = Rgb.Pack(p.Value); d.Colors = Enumerable.Repeat(v, d.LedCount).ToArray(); m.ColorMode = 1; PushMode(d, m, true); };
                c.AddRow(cr, 4);
                if (d.Zones.Count > 1)
                {
                    var zr = new FlowLayoutPanel { Height = 40, BackColor = Theme.Card, WrapContents = true, AutoSize = false };
                    int start = 0;
                    foreach (var z in d.Zones)
                    {
                        int st = start, cnt = (int)z.Count; start += cnt; if (cnt == 0) continue;
                        var s = new ColorSwatch { Col = Rgb.Unpack(st < d.Colors.Length ? d.Colors[st] : 0), Margin = new Padding(0, 0, 4, 0) };
                        s.Click += (o, e) => { var p = PickColor(s.Col); if (p == null) return; s.Col = p.Value; s.Invalidate(); uint v = Rgb.Pack(p.Value); var cols = (uint[])d.Colors.Clone(); for (int i = st; i < st + cnt && i < cols.Length; i++) cols[i] = v; d.Colors = cols; m.ColorMode = 1; PushMode(d, m, false); };
                        zr.Controls.Add(s); zr.Controls.Add(new Label { Text = z.Name, Font = Theme.F(9f), ForeColor = Theme.Fg, AutoSize = true, BackColor = Theme.Card, Margin = new Padding(0, 9, 14, 0) });
                    }
                    zr.Layout += (o, e) => { int h = zr.Controls.Count == 0 ? 40 : zr.Controls.Cast<Control>().Max(x => x.Bottom) + 6; if (zr.Height != h) { zr.Height = h; c.Relayout(); } };
                    c.AddRow(zr, 2);
                }
            }

            // ARGB headers: how many LEDs are connected
            var rz = d.Zones.Select((z, i) => new { z, i }).Where(x => x.z.Resizable).ToList();
            if (rz.Count > 0)
            {
                c.AddRow(Wrap("ARGB HEADERS  (how many LEDs are plugged into each; e.g. 3 fans × 8 LEDs = 24)", 8f, Theme.Dim, true), 14);
                foreach (var x in rz)
                {
                    var r = new FlowLayoutPanel { Height = 38, BackColor = Theme.Card, WrapContents = false };
                    r.Controls.Add(new Label { Text = x.z.Name, Font = Theme.F(9.5f, true), ForeColor = Theme.Fg, AutoSize = true, BackColor = Theme.Card, Margin = new Padding(0, 9, 10, 0), MinimumSize = new Size(170, 0) });
                    var nu = new NumericUpDown { Minimum = x.z.Min, Maximum = Math.Min(x.z.Max, 2000), Value = Math.Max(x.z.Min, Math.Min(Math.Min(x.z.Max, 2000), x.z.Count)), Width = 80, BackColor = Theme.Card2, ForeColor = Theme.Fg, BorderStyle = BorderStyle.FixedSingle, Font = Theme.F(10f), Margin = new Padding(0, 6, 10, 0) };
                    var ap = new ModernButton("Apply", 90, false, "") { Height = 30, Margin = new Padding(0, 3, 10, 0) };
                    var hint = new Label { Text = x.z.Count == 0 ? "Not set: lights on this header stay dark until you enter a number" : x.z.Count + " LEDs", Font = Theme.F(8.5f), ForeColor = x.z.Count == 0 ? Theme.Warn : Theme.Dim, AutoSize = true, BackColor = Theme.Card, Margin = new Padding(0, 10, 0, 0) };
                    int zi = x.i;
                    ap.Click += (o, e) =>
                    {
                        int size = (int)nu.Value;
                        RgbRun(() =>
                        {
                            rgbCli.ResizeZone(d, zi, size); Thread.Sleep(300); var nd = rgbCli.Refresh(d); CopyDev(nd, d);
                            var mm = d.Mode; if (mm != null && mm.PerLed && d.LedCount > 0) rgbCli.UpdateLeds(d, Enumerable.Repeat(rgbAllColor, d.LedCount).ToArray());
                            Ui(() => { RgbSaveDevice(d); RgbRebuildCard(d); Notify(d.Zones[zi].Name + " set to " + size + " LEDs", Theme.Accent); });
                        });
                    };
                    r.Controls.AddRange(new Control[] { nu, ap, hint }); c.AddRow(r, 4);
                }
            }

            // actions
            var act = new FlowLayoutPanel { Height = 44, BackColor = Theme.Card };
            if (m.CanSave)
            {
                var sv = new ModernButton("Save to device", 160, false, "") { Margin = new Padding(0, 4, 10, 0) };
                sv.Click += (o, e) => { int idx = d.ActiveMode; var mm = m.Clone(); RgbRun(() => { rgbCli.UpdateMode(d, idx, mm, true); Ui(() => Notify("Saved to " + d.Name + ": it keeps this lighting even without GameBoost", Theme.Accent)); }); };
                act.Controls.Add(sv);
            }
            var off = new ModernButton("Turn off", 120, false, "") { Margin = new Padding(0, 4, 10, 0) };
            off.Click += (o, e) => RgbRun(() => { RgbOff(d); Ui(() => { RgbSaveDevice(d); RgbRebuildCard(d); }); });
            act.Controls.Add(off);
            c.AddRow(act, 12);
            if (m.CanSave) c.AddRow(Wrap("Save to device stores the effect in the device's own memory, so it shows even when GameBoost isn't running. GameBoost also re-applies your lighting every time it starts.", 8.5f, Theme.Dim), 2);
            return c;
        }
    }
}
