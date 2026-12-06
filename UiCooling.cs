using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace GameBoost
{
    partial class MainForm
    {
        // fan mode: 0 auto, 1 quiet, 2 balanced, 3 performance, 4 fixed
        CurveEditor gpuCurve; int[][] gpuCustom; List<CurveEditor> mbCurves = new List<CurveEditor>(); List<int[][]> mbCustom = new List<int[][]>();
        static bool ClearIdleTakeover() { Settings.Set("cardNoIdleStop", 0); return true; }
        DateTime thermalUntil = DateTime.MinValue; int thrStreak, readFails, overrideStreak, zeroStreak, gpuFanMin = 30; DateTime fanSetAt = DateTime.MinValue; bool idleTakeoverCleared = ClearIdleTakeover(); bool fanStopWarned, cardMinLogged, idleStop, cardKeepsSpinning = Settings.GetInt("cardNoIdleStop", 0) == 1; DateTime idleSpinSince = DateTime.MinValue; bool fanStopOn = Settings.GetInt("gpuFanStop", 1) == 1; const int STOP_BELOW = 50, RESUME_AT = 55; int lastRpm = -1, rpmFlips; DateTime rpmFlipWin = DateTime.Now; int lastWant = -1;
        bool rawLogged; double lastHot = double.NaN, lastVram = double.NaN;
        // Extra fan demand from the hidden sensors, roughly matching what card firmware protects
        static int HiddenLevel(double hot, double vram)
        {
            int l = 0;
            if (!double.IsNaN(vram)) l = Math.Max(l, vram <= 84 ? 0 : vram >= 100 ? 100 : (int)(40 + (vram - 84) * 60 / 16.0));
            if (!double.IsNaN(hot)) l = Math.Max(l, hot <= 88 ? 0 : hot >= 100 ? 100 : (int)(50 + (hot - 88) * 50 / 12.0));
            return l;
        }
        int fanMode; int fanFixed = 60; int fanApplied = -2; System.Windows.Forms.Timer fanTimer; bool fanBusy;
        FlowLayoutPanel coolFlow; StatCard cGpuT, cFanNow, cCpuT, cDiskT; Label fanStatus; List<PresetTile> fanTiles = new List<PresetTile>(); ModernSlider fanSlider;
        static readonly int[][][] Curves = {
            null,
            new[] { new[] { 40, 30 }, new[] { 60, 35 }, new[] { 70, 50 }, new[] { 80, 70 }, new[] { 85, 100 } },   // quiet
            new[] { new[] { 40, 35 }, new[] { 55, 45 }, new[] { 65, 60 }, new[] { 75, 75 }, new[] { 82, 100 } },   // balanced
            new[] { new[] { 40, 45 }, new[] { 50, 60 }, new[] { 60, 75 }, new[] { 70, 90 }, new[] { 78, 100 } } }; // performance

        static int CurveLevel(int[][] c, double t)
        {
            if (t <= c[0][0]) return c[0][1];
            for (int i = 1; i < c.Length; i++) if (t <= c[i][0]) { double k = (t - c[i - 1][0]) / (c[i][0] - c[i - 1][0]); return (int)Math.Round(c[i - 1][1] + k * (c[i][1] - c[i - 1][1])); }
            return 100;
        }

        Panel BuildCooling()
        {
            var page = NewPage(); coolFlow = VFlow(); page.Controls.Add(coolFlow);
            // live temps row
            var row = new Panel { Height = 124, BackColor = Theme.Bg, Margin = new Padding(0, 0, 0, 12) };
            cGpuT = new StatCard("GPU core", Theme.Accent) { suffix = " °C", Override = "--" }; cFanNow = new StatCard("GPU fan", Theme.Blue) { Override = "--" };
            cCpuT = new StatCard("CPU", Theme.Blue) { suffix = " °C", Override = "--" }; cDiskT = new StatCard("Hottest drive", Theme.Pink) { suffix = " °C", Override = "--" };
            var cards = new[] { cGpuT, cFanNow, cCpuT, cDiskT }; row.Controls.AddRange(cards);
            row.Resize += (s, e) => { int gap = 14, w = (row.Width - gap * 3) / 4; for (int i = 0; i < 4; i++) cards[i].Bounds = new Rectangle(i * (w + gap), 0, w, 120); };
            coolFlow.Controls.Add(row);
            coolFlow.Controls.Add(CpuSensorCard());
            coolFlow.Controls.Add(GpuFanCard());
            coolFlow.Controls.Add(MbFanCard());
            fanTimer = new System.Windows.Forms.Timer { Interval = 2000 }; fanTimer.Tick += (s, e) => FanTick(); fanTimer.Start(); // keeps running when minimized
            return page;
        }

        StackCard GpuFanCard()
        {
            var c = new StackCard { Glow = Theme.Blue, Margin = new Padding(0, 0, 0, 12) };
            c.AddRow(Wrap("Graphics card fans", 12.5f, Theme.Fg, true), 0);
            if (!NvFan.Init()) { c.AddRow(Wrap("Fan control isn't available: " + NvFan.Error + ". Temperatures above still update.", 9.5f, Theme.Warn), 10); return c; }
            c.AddRow(Wrap("GameBoost adjusts the fan speed every 2 seconds from your GPU temperature. " + NvFan.Fans + " fan" + (NvFan.Fans == 1 ? "" : "s") + " detected. Curves only run while GameBoost is open (minimized is fine); closing the app hands control back to the card's automatic mode.", 9.5f, Theme.Dim), 8);
            c.AddRow(Wrap("FAN PROFILE", 8f, Theme.Dim, true), 14);
            var prow = new FlowLayoutPanel { Height = 122, BackColor = Theme.Card, WrapContents = false };
            var defs = new[] {
                new { N = "Auto", O = "Card's default curve", G = "Default", R = "STOCK", C = Theme.Dim },
                new { N = "Quiet", O = "Low noise, warmer", G = "~70-80 °C", R = "QUIET", C = Theme.Blue },
                new { N = "Balanced", O = "Noise vs temps", G = "~65-75 °C", R = "BALANCED", C = Theme.Accent },
                new { N = "Performance", O = "Max cooling, louder", G = "~60-70 °C", R = "COOLEST", C = Theme.Warn },
                new { N = "Fixed", O = "Constant speed below", G = fanFixed + "%", R = "MANUAL", C = Color.FromArgb(240, 205, 70) },
                new { N = "Custom", O = "Your own curve", G = "Graph", R = "MANUAL", C = Theme.Pink } };
            fanTiles.Clear();
            for (int i = 0; i < defs.Length; i++)
            {
                var d = defs[i]; var t = new PresetTile { Title = d.N, Offsets = d.O, Gain = d.G, Risk = d.R, Col = d.C, Foot = "", Margin = new Padding(0, 0, 8, 0) };
                int k = i; t.Click += (o, e) => SetFanMode(k); fanTiles.Add(t); prow.Controls.Add(t);
            }
            prow.Resize += (o, e) => { int w = (prow.Width - 48) / 6; foreach (var t in fanTiles) t.Width = w; };
            c.AddRow(prow, 6);
            {
                var fsw = new ToggleSwitch { Checked = fanStopOn };
                var frow = new Panel { Height = 34, BackColor = Theme.Card };
                var flbl = new Label { Text = "Let the fans stop when the GPU is cool (below " + STOP_BELOW + " °C, back on at " + RESUME_AT + " °C). Less wear, silent at idle", Font = Theme.F(10f, true), ForeColor = Theme.Fg, AutoSize = true, Location = new Point(0, 7), BackColor = Theme.Card };
                frow.Controls.Add(flbl); frow.Controls.Add(fsw); frow.Resize += (o, e) => fsw.Location = new Point(frow.Width - 56, 2);
                fsw.Toggled += (o, e) => { fanStopOn = fsw.Checked; cardKeepsSpinning = false; Settings.Set("cardNoIdleStop", 0); Settings.Set("gpuFanStop", fanStopOn ? 1 : 0); idleStop = false; fanApplied = -2; GpuPreview(); FanTick(); };
                c.AddRow(frow, 12); c.Resize += (o, e) => { frow.Left = 22; frow.Width = c.Width - 44; };
            }
            c.AddRow(Wrap("FIXED SPEED  (always spins at this speed; fan stop doesn't apply)", 8f, Theme.Dim, true), 12);
            fanSlider = new ModernSlider { Min = 30, Max = 100, Step = 5, Unit = "%", Signed = false }; fanFixed = Math.Max(30, Math.Min(100, Settings.GetInt("fanFixed", 60))); fanSlider.SetInstant(fanFixed); fanTiles[4].Gain = fanFixed + "%";
            fanSlider.ValueChanged += (o, e) => { fanFixed = fanSlider.Value; Settings.Set("fanFixed", fanFixed); GpuPreview(); fanTiles[4].Gain = fanFixed + "%"; fanTiles[4].Invalidate(); if (fanMode == 4) { fanApplied = -2; FanTick(); } };
            c.AddRow(fanSlider, 4);
            c.AddRow(Wrap(TuneText(true), 9f, Theme.Accent), 10);
            c.AddRow(Wrap("FAN CURVE  (shows the active profile; pick Custom to drag the points. Red = below your card's minimum fan speed, orange = emergency 100% zone)", 8f, Theme.Dim, true), 14);
            gpuCurve = new CurveEditor { Col = Theme.Blue, Limit = ThermalLimits.Emergency(true) };
            gpuCustom = CurveEditor.Parse(Settings.Get("gpuCurve", ""), ThermalLimits.Curve(2, true));
            gpuCurve.CurveChanged += (o, e) => { gpuCustom = gpuCurve.Points.Select(x => new[] { x[0], x[1] }).ToArray(); Settings.Set("gpuCurve", CurveEditor.Serialize(gpuCustom)); fanApplied = -2; FanTick(); };
            c.AddRow(gpuCurve, 6); c.Resize += (o, e) => { gpuCurve.Left = 22; gpuCurve.Width = c.Width - 44; };
            fanStatus = Wrap("Auto: the card controls its own fans.", 9.5f, Theme.Dim); c.AddRow(fanStatus, 12);
            c.AddRow(Wrap("Safety: if the GPU gets within 5 °C of its limit, fans go to 100% whatever the profile. If GameBoost can't read the temperature, it hands control back to Auto.", 8.5f, Theme.Dim), 8);
            int saved = Settings.GetInt("fanMode", 0); SetFanMode(saved >= 0 && saved <= 5 ? saved : 0, true);
            return c;
        }

        StackCard CpuSensorCard()
        {
            var c = new StackCard { Glow = Theme.Blue, Margin = new Padding(0, 0, 0, 12) };
            var title = Wrap("Accurate CPU temperature", 12.5f, Theme.Fg, true); c.AddRow(title, 0);
            c.AddRow(Wrap("Windows doesn't give apps the real CPU temperature. GameBoost can read it straight from the CPU's own sensor using PawnIO, the signed driver also used by LibreHardwareMonitor and FanControl. It's read-only: GameBoost only reads the temperature register, nothing is changed on your hardware.", 9.5f, Theme.Dim), 8);
            var st = Wrap("", 9.5f, Theme.Fg, true); c.AddRow(st, 10);
            var sw = new ToggleSwitch();
            var row = new Panel { Height = 34, BackColor = Theme.Card };
            var lbl = new Label { Text = "Use PawnIO for CPU temperature", Font = Theme.F(10.5f, true), ForeColor = Theme.Fg, AutoSize = true, Location = new Point(0, 6), BackColor = Theme.Card };
            row.Controls.Add(lbl); row.Controls.Add(sw); row.Resize += (o, e) => sw.Location = new Point(row.Width - 56, 2);
            c.AddRow(row, 10);
            c.Resize += (o, e) => { row.Left = 22; row.Width = c.Width - 44; };
            c.AddRow(Wrap("\u26A0  Some anti-cheat systems, notably FACEIT, block the PawnIO driver while it's installed. If you play FACEIT games, leave this off. To remove it later: Settings > Apps > Installed apps > PawnIO > Uninstall.", 9f, Theme.Warn), 10);
            Action upd = () =>
            {
                bool inst = CpuTemp.Installed, en = CpuTemp.Enabled; sw.SetInstant(en && inst);
                double t = en && inst ? CpuTemp.Read() : double.NaN;
                st.Text = !inst ? "PawnIO is not installed." : !en ? "PawnIO is installed but GameBoost isn't using it." : double.IsNaN(t) ? "Not reading yet: " + CpuTemp.Error : "\u2714 Reading your CPU sensor: " + t.ToString("0.0") + " °C";
                st.ForeColor = en && inst && !double.IsNaN(t) ? Theme.Accent : Theme.Dim; c.Relayout();
            };
            sw.Toggled += (o, e) =>
            {
                if (!sw.Checked) { Settings.Set("cpuDriver", 0); mbReady = false; MbFan.Reset(); CpuTemp.Reset(); upd(); RebuildMbCard(); Notify("Accurate CPU temperature off", Theme.Dim); return; }
                if (!CpuTemp.Installed)
                {
                    var r = MessageBox.Show(this, "This installs PawnIO, a signed kernel driver, so GameBoost can read your CPU's temperature sensor.\n\n\u2022 Read-only: GameBoost only reads the temperature\n\u2022 Some anti-cheat (notably FACEIT) blocks games while PawnIO is installed\n\u2022 You can uninstall it anytime from Settings > Apps\n\nPawnIO's own installer will open next. Continue?", "GameBoost: install PawnIO", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                    if (r != DialogResult.Yes) { sw.SetInstant(false); return; }
                    Cursor = Cursors.WaitCursor; string err = CpuTemp.Install(); Cursor = Cursors.Default;
                    if (err != null) { sw.SetInstant(false); Notify("PawnIO wasn't installed: " + err, Theme.Warn); upd(); return; }
                }
                Settings.Set("cpuDriver", 1); CpuTemp.Reset(); upd(); RebuildMbCard();
                if (!double.IsNaN(CpuTemp.Read())) Notify("Accurate CPU temperature on", Theme.Accent);
                else Notify("PawnIO installed, but the reading failed: " + CpuTemp.Error, Theme.Warn);
            };
            upd();
            return c;
        }

        // ---- Motherboard (CPU / case) fans ----
        List<MbChannel> mbCh = new List<MbChannel>(); int[] mbMode = new int[0], mbFix = new int[0], mbSrc = new int[0];
        List<Label> mbLive = new List<Label>(); StackCard mbCard; bool mbReady;
        bool MbActive { get { return mbReady && mbMode.Any(m => m != 0); } }

        StackCard MbFanCard()
        {
            var c = new StackCard { Glow = Theme.Pink, Margin = new Padding(0, 0, 0, 12) }; mbCard = c;
            c.AddRow(Wrap("CPU & case fans", 12.5f, Theme.Fg, true), 0);
            { var lq = LiquidCooler(); if (lq != null) c.AddRow(Wrap("💧 Liquid cooler detected: " + lq + ". Its pump is protected: any header running a pump stays at 70% or more and never stops.", 9.5f, Theme.Blue), 0); }
            if (!MbFan.Init())
            {
                c.AddRow(Wrap(CpuTemp.Enabled && CpuTemp.Installed ? "Fan control isn't available: " + MbFan.Error + ". Set fan curves in your BIOS instead (Q-Fan / Smart Fan)." : "Uses the same PawnIO driver as Accurate CPU temperature. Turn that on above and your motherboard's fans appear here.", 9.5f, Theme.Dim), 8);
                return c;
            }
            mbCh = MbFan.Read(); int n = mbCh.Count; mbMode = new int[n]; mbFix = new int[n]; mbSrc = new int[n]; mbLive.Clear();
            c.AddRow(Wrap("Controller: " + MbFan.ChipNames + "   ·   " + n + " fan headers. Header numbers follow the chip, not the labels on your board; use Identify (spins that fan to 100% for 5 s) to find which is which. Profiles run while GameBoost is open; closing it hands every fan back to the BIOS.", 9.5f, Theme.Dim), 8);
            c.AddRow(Wrap("Safety: under GameBoost's control fans never go below 30%. If the CPU or GPU gets within 3 °C of its limit, every fan goes to 100%. If a temperature can't be read, that fan goes back to BIOS control.", 8.5f, Theme.Dim), 6);
            c.AddRow(Wrap(TuneText(false), 9f, Theme.Accent), 8);
            string[] modes = { "Auto (BIOS)", "Quiet", "Balanced", "Performance", "Fixed speed", "Custom curve" }; mbCurves.Clear(); mbCustom.Clear();
            for (int i = 0; i < n; i++)
            {
                int k = i;
                mbMode[i] = Math.Max(0, Math.Min(5, Settings.GetInt("mb" + i + "mode", 0))); mbFix[i] = Math.Max(30, Math.Min(100, Settings.GetInt("mb" + i + "fix", 60))); mbSrc[i] = Settings.GetInt("mb" + i + "src", 0) == 1 ? 1 : 0;
                var row = new Panel { Height = 96, BackColor = Theme.Card2 };
                string saved = Settings.Get("mb" + i + "name", "");
                var name = new Label { Text = (saved.Length > 0 ? saved + "  (" + mbCh[i].Name + ")" : mbCh[i].Name + (i == 0 ? "  · usually the CPU fan" : "")) + "   ✎", Font = Theme.F(10.5f, true), ForeColor = Theme.Fg, AutoSize = true, Location = new Point(14, 10), BackColor = Theme.Card2, Cursor = Cursors.Hand };
                new ToolTip().SetToolTip(name, "Click to name this header, e.g. CPU fan, Front intake, Rear exhaust");
                {
                    int kk = i; var tag = new Label { Font = Theme.F(8.5f, true), AutoSize = true, BackColor = Theme.Card2, Cursor = Cursors.Hand, Location = new Point(14, 74) };
                    Action paintTag = () =>
                    {
                        bool p = IsPump(kk); int set = Settings.GetInt("mb" + kk + "pump", 0); float? rpm = kk < mbCh.Count ? mbCh[kk].Rpm : null;
                        string how = set != 0 ? "set by you" : rpm.HasValue && rpm.Value > 0 ? "detected at " + rpm.Value.ToString("N0") + " RPM" : "nothing spinning on this header";
                        tag.Text = (p ? "💧 Liquid cooling pump (" + how + "), protected at 70%+" : rpm.HasValue && rpm.Value > 0 || set != 0 ? "Fan (" + how + ")" : "Empty header (" + how + ")") + "   · change";
                        tag.ForeColor = p ? Theme.Blue : Theme.Dim;
                    };
                    new ToolTip().SetToolTip(tag, "GameBoost works this out from the speed: pumps spin 2,200 RPM or faster, fans almost never do. Only click if it got it wrong.");
                    paintTag(); tag.Click += (o, e) => { bool p = IsPump(kk); Settings.Set("mb" + kk + "pump", p ? 2 : 1); if (p) pumpSeen.Remove(kk); paintTag(); FanTick(); };
                    row.Controls.Add(tag);
                }
                name.Click += (o, e) =>
                {
                    var tb = new TextBox { Text = Settings.Get("mb" + k + "name", ""), Font = Theme.F(10f), BackColor = Theme.Card, ForeColor = Theme.Fg, BorderStyle = BorderStyle.FixedSingle, Width = 220, Location = name.Location };
                    Action done = () => { if (tb.IsDisposed) return; string v = tb.Text.Trim(); Settings.Set("mb" + k + "name", v); name.Text = (v.Length > 0 ? v + "  (" + mbCh[k].Name + ")" : mbCh[k].Name + (k == 0 ? "  · usually the CPU fan" : "")) + "   ✎"; name.Visible = true; row.Controls.Remove(tb); tb.Dispose(); };
                    tb.KeyDown += (o2, e2) => { if (e2.KeyCode == Keys.Enter || e2.KeyCode == Keys.Escape) { e2.SuppressKeyPress = true; done(); } };
                    tb.LostFocus += (o2, e2) => done();
                    name.Visible = false; row.Controls.Add(tb); tb.BringToFront(); tb.Focus(); tb.SelectAll();
                };
                var live = new Label { Text = "", Font = Theme.F(9.5f), ForeColor = Theme.Dim, AutoSize = true, Location = new Point(14, 36), BackColor = Theme.Card2 }; mbLive.Add(live);
                var cm = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, BackColor = Theme.Card, ForeColor = Theme.Fg, Font = Theme.F(9.5f), Width = 140 };
                cm.Items.AddRange(modes); cm.SelectedIndex = mbMode[i];
                var cs = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, BackColor = Theme.Card, ForeColor = Theme.Fg, Font = Theme.F(9.5f), Width = 130 };
                cs.Items.AddRange(new object[] { "Follow CPU temp", "Follow GPU temp" }); cs.SelectedIndex = mbSrc[i];
                var sl = new ModernSlider { Min = 30, Max = 100, Step = 5, Unit = "%", Signed = false, Width = 200 }; sl.SetInstant(mbFix[i]);
                var id = new ModernButton("Identify", 100) { Height = 32 };
                var ce = new CurveEditor { Col = Theme.Pink, Location = new Point(10, 92), Height = 210, TempLabel = mbSrc[i] == 1 ? "GPU temperature" : "CPU temperature", Limit = ThermalLimits.Emergency(mbSrc[i] == 1) };
                var cust = CurveEditor.Parse(Settings.Get("mb" + i + "curve", ""), new[] { new[] { 45, 30 }, new[] { 60, 40 }, new[] { 70, 55 }, new[] { 80, 75 }, new[] { 88, 100 } });
                mbCustom.Add(cust); ce.SetPoints(cust); mbCurves.Add(ce);
                ce.CurveChanged += (o, e) => { mbCustom[k] = ce.Points.Select(x => new[] { x[0], x[1] }).ToArray(); Settings.Set("mb" + k + "curve", CurveEditor.Serialize(mbCustom[k])); FanTick(); };
                row.Controls.AddRange(new Control[] { name, live, cm, cs, sl, id, ce });
                Action vis = () =>
                {
                    cs.Visible = mbMode[k] >= 1 && mbMode[k] <= 3 || mbMode[k] == 5; sl.Visible = mbMode[k] == 4;
                    int m = mbMode[k]; ce.ReadOnly = m != 5; ce.Message = m == 0 ? "Auto: your BIOS is controlling this fan with its own curve" : null;
                    if (m == 5) ce.SetPoints(mbCustom[k]); else if (m >= 1 && m <= 3) ce.SetPoints(ThermalLimits.Curve(m, mbSrc[k] == 1)); else if (m == 4) ce.SetPoints(new[] { new[] { 20, mbFix[k] }, new[] { 100, mbFix[k] } }); else ce.Invalidate();
                    row.Height = 310; if (mbCard != null) mbCard.Relayout();
                };
                row.Resize += (o, e) => { ce.Width = row.Width - 20; id.Location = new Point(row.Width - 112, 10); cm.Location = new Point(row.Width - 262, 14); cs.Location = new Point(row.Width - 262, 52); sl.Location = new Point(row.Width - 322, 48); };
                cm.SelectedIndexChanged += (o, e) => { mbMode[k] = cm.SelectedIndex; Settings.Set("mb" + k + "mode", mbMode[k]); vis(); if (mbMode[k] == 0) MbFan.Set(mbCh[k], -1); FanTick(); };
                cs.SelectedIndexChanged += (o, e) => { mbSrc[k] = cs.SelectedIndex; Settings.Set("mb" + k + "src", mbSrc[k]); vis(); ce.TempLabel = mbSrc[k] == 1 ? "GPU temperature" : "CPU temperature"; ce.Limit = ThermalLimits.Emergency(mbSrc[k] == 1); ce.Invalidate(); FanTick(); };
                sl.ValueChanged += (o, e) => { mbFix[k] = sl.Value; Settings.Set("mb" + k + "fix", mbFix[k]); vis(); FanTick(); };
                id.Click += (o, e) =>
                {
                    int prev = mbMode[k]; int prevFix = mbFix[k]; mbMode[k] = 4; mbFix[k] = 100; FanTick(); Notify(mbCh[k].Name + " spinning to 100% for 5 seconds. Look inside the case: whichever fan speeds up is this header. Click its name to label it.", Theme.Pink);
                    Anim.Delay(5000, () => { mbMode[k] = prev; mbFix[k] = prevFix; if (prev == 0) MbFan.Set(mbCh[k], -1); FanTick(); });
                };
                vis(); c.AddRow(row, 8);
            }
            c.Resize += (o, e) => { foreach (var r in c.Rows.OfType<Panel>()) { r.Left = 22; r.Width = c.Width - 44; } };
            mbReady = true;
            return c;
        }

        void RebuildMbCard()
        {
            if (mbCard == null) return; int idx = coolFlow.Controls.IndexOf(mbCard); mbReady = false; MbFan.Reset();
            var old = mbCard; var nc = MbFanCard(); coolFlow.Controls.Add(nc); coolFlow.Controls.SetChildIndex(nc, idx); coolFlow.Controls.Remove(old); old.Dispose();
            nc.Width = coolFlow.ClientSize.Width - 22; nc.Relayout();
        }

        static string TuneText(bool gpu)
        {
            ThermalLimits.Load();
            if (gpu) return "Tuned for your GPU: GPU Boost starts cutting clocks near " + ThermalLimits.GpuTarget + " °C (" + ThermalLimits.GpuSource + "), so fans hit 100% at " + ThermalLimits.FullAt(1, true) + " °C on Quiet, " + ThermalLimits.FullAt(2, true) + " °C on Balanced, " + ThermalLimits.FullAt(3, true) + " °C on Performance. Any setting goes to 100% at " + ThermalLimits.Emergency(true) + " °C or if the card reports heat throttling.";
            return "Tuned for your CPU (" + (ThermalLimits.CpuName.Length > 0 ? ThermalLimits.CpuName : "CPU") + ", limit " + ThermalLimits.CpuLimit + " °C: " + ThermalLimits.CpuSource + "): CPU-following fans hit 100% at " + ThermalLimits.FullAt(1, false) + " / " + ThermalLimits.FullAt(2, false) + " / " + ThermalLimits.FullAt(3, false) + " °C (Quiet / Balanced / Performance); every fan goes to 100% at " + ThermalLimits.Emergency(false) + " °C CPU or " + ThermalLimits.Emergency(true) + " °C GPU.";
        }

        // Liquid cooling: a pump on a motherboard header must never be slowed like a fan (it's what moves heat off the CPU).
        // Detected from its speed (pumps spin 2,200-4,800 RPM; fans rarely pass 2,000) or set by you on the header.
        readonly HashSet<int> pumpSeen = new HashSet<int>();
        bool IsPump(int i)
        {
            int set = Settings.GetInt("mb" + i + "pump", 0); if (set == 1) return true; if (set == 2) return false;
            if (pumpSeen.Contains(i)) return true;
            if (i < mbCh.Count && mbCh[i].Rpm.HasValue && mbCh[i].Rpm.Value >= 2200 && mbCh[i].Rpm.Value < 6000) { pumpSeen.Add(i); Log((Settings.Get("mb" + i + "name", "") is string sn && sn.Length > 0 ? sn : mbCh[i].Name) + " spins at " + mbCh[i].Rpm.Value.ToString("0") + " RPM: treating it as a liquid-cooling pump (kept at 70%+, never stopped)."); return true; }
            return false;
        }
        static string liquidName; static bool liquidChecked;
        static string LiquidCooler()
        {
            if (liquidChecked) return liquidName; liquidChecked = true;
            try
            {
                var rx = new System.Text.RegularExpressions.Regex(@"kraken|aio|liquid|h1[0-5]0i|h60i|capellix|hydro|galahad|frozen|castle|pg\d|elite lcd|ryujin|ryuo|coreliquid|lc240|lc360|waterforce|aorus liquid|ls[0-9]{3}|asetek|hydroshift|icue link h|titan", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                var f = RgbDetect.Scan().FirstOrDefault(x => rx.IsMatch(x.Name)); if (f != null) liquidName = f.Name;
            }
            catch { }
            return liquidName;
        }
        int MbLevel(int i, double cpuT, double gpuT, int cpuLim, int gpuLim)
        {
            int lv = MbLevelRaw(i, cpuT, gpuT, cpuLim, gpuLim);
            if (lv >= 0 && IsPump(i)) lv = Math.Max(70, lv);
            return lv;
        }
        int MbLevelRaw(int i, double cpuT, double gpuT, int cpuLim, int gpuLim)
        {
            int m = mbMode[i]; if (m == 0) return -1;
            if ((!double.IsNaN(cpuT) && cpuT >= ThermalLimits.Emergency(false)) || (!double.IsNaN(gpuT) && gpuT >= ThermalLimits.Emergency(true)) || DateTime.Now < thermalUntil) return 100;
            if (m == 4) return Math.Max(30, mbFix[i]);
            double t = mbSrc[i] == 1 ? gpuT : cpuT; if (double.IsNaN(t)) return -1;
            if (m == 5) return Math.Max(30, CurveLevel(mbCustom[i], t));
            return Math.Max(30, CurveLevel(ThermalLimits.Curve(m, mbSrc[i] == 1), t));
        }

        StackCard CaseFanCard()
        {
            var c = new StackCard { Glow = Theme.Dim, Margin = new Padding(0, 0, 0, 12) };
            c.AddRow(Wrap("CPU & case fans", 12.5f, Theme.Fg, true), 0);
            c.AddRow(Wrap("These are run by a controller chip on your motherboard. Windows only lets apps reach it through a low-level kernel driver, the kind Windows' vulnerable-driver blocklist and anti-cheat (Vanguard, EAC, BattlEye) flag, so GameBoost doesn't control them. Safe ways to tune them:", 9.5f, Theme.Dim), 8);
            var tips = new[] {
                "BIOS (best): restart, press Del/F2, open Q-Fan / Smart Fan / Fan Xpert. Set CPU_FAN to a curve based on CPU temperature, case fans to 'Standard' or a custom curve.",
                "Your motherboard's app: ASUS Armoury Crate, MSI Center, Gigabyte Control Center, ASRock Motherboard Utility.",
                "FanControl by Rem0o: free, open-source, can link case fans to GPU temperature for gaming.",
                "Good rule: front fans pull air in, rear/top fans push it out, and slightly more intake than exhaust keeps dust down." };
            for (int i = 0; i < tips.Length; i++) c.AddRow(Wrap((i + 1) + ".   " + tips[i], 9.5f, Theme.Fg, false, 4), 6);
            var row = new FlowLayoutPanel { Height = 44, BackColor = Theme.Card, WrapContents = false };
            var b = new ModernButton("FanControl (open-source)", 230, false, "") { Margin = new Padding(0, 4, 10, 0) };
            b.Click += (o, e) => { try { Process.Start("https://getfancontrol.com/"); } catch { } };
            row.Controls.Add(b); c.AddRow(row, 14);
            return c;
        }

        void GpuPreview()
        {
            if (gpuCurve == null) return; int m = fanMode;
            gpuCurve.MinPct = gpuFanMin; gpuCurve.StopBelow = fanStopOn && m != 4 ? STOP_BELOW : 0; gpuCurve.ReadOnly = m != 5; gpuCurve.Message = m == 0 ? "Auto: the graphics card is using its own built-in fan curve" : null;
            if (m == 5) gpuCurve.SetPoints(gpuCustom); else if (m >= 1 && m <= 3) gpuCurve.SetPoints(ThermalLimits.Curve(m, true)); else if (m == 4) gpuCurve.SetPoints(new[] { new[] { 20, fanFixed }, new[] { 100, fanFixed } }); else gpuCurve.Invalidate();
        }

        static int[][] Shift(int[][] c, int dt) { return c.Select(x => new[] { x[0] + dt, x[1] }).ToArray(); }

        void SetFanMode(int m, bool silent = false)
        {
            if (m != 0 && !NvFan.Init()) return;
            fanMode = m; fanApplied = -2; Settings.Set("fanMode", m);
            for (int i = 0; i < fanTiles.Count; i++) fanTiles[i].Select(i == m);
            GpuPreview();
            if (m == 0) { NvFan.Set(-1); fanApplied = -1; if (fanStatus != null) { fanStatus.Text = "Auto: the card controls its own fans."; fanStatus.ForeColor = Theme.Dim; } }
            if (!silent) Notify("Fan profile: " + new[] { "Auto", "Quiet", "Balanced", "Performance", "Fixed " + fanFixed + "%", "Custom curve" }[m], Theme.Blue);
            FanTick();
        }

        void FanTick()
        {
            if (fanBusy && (DateTime.Now - fanStarted).TotalSeconds > 15) fanBusy = false; // watchdog: a stuck check can't freeze fan control
            if (fanBusy || (fanMode == 0 && !MbActive && (lowPower || !deferredDone))) return; fanBusy = true; fanStarted = DateTime.Now;
            new Thread(() => { CpuGuard.Name("Fan control"); try { FanWork(); } catch (Exception ex) { fanBusy = false; Log("Fan check error (recovered): " + ex.Message); } }) { IsBackground = true }.Start();
        }
        DateTime fanStarted, lastGuardLog, lastKick, lastFanWrite; int kicks; int driverResets;

        void FanWork()
        {
            {
                var d = Nv.Available ? Nv.Query("temperature.gpu,fan.speed") : null;
                double gt = Nv.Num(d, "temperature.gpu"), fs = Nv.Num(d, "fan.speed"); string msg = null; Color mc = Theme.Dim;
                if (!double.IsNaN(gt)) { lastGpuT = gt; lastGpuTAt = DateTime.Now; }
                var fst = fanMode != 0 ? NvFan.Status() : null; int rpm = fst != null ? fst.Rpm : -1;
                if (fst != null && fst.MinLevel >= 20 && fst.MinLevel > gpuFanMin && fst.MinLevel <= 60)
                { gpuFanMin = fst.MinLevel; if (!cardMinLogged) { cardMinLogged = true; Log("The card reports its minimum fan speed is " + fst.MinLevel + "%. GameBoost won't go below that."); } }
                // Track real stop/start so on-off cycling shows up in Activity
                if (rpm >= 0 && lastRpm >= 0 && (rpm == 0) != (lastRpm == 0))
                {
                    if ((DateTime.Now - rpmFlipWin).TotalMinutes > 5) { rpmFlipWin = DateTime.Now; rpmFlips = 0; }
                    if (!idleStop && ++rpmFlips <= 6) Log("GPU fans " + (rpm == 0 ? "STOPPED (0 RPM)" : "started (" + rpm + " RPM)") + " at " + gt.ToString("0") + " °C, GameBoost level " + fanApplied + "%, driver level " + (fst != null ? fst.Level : -1) + "%");
                }
                if (rpm >= 0) lastRpm = rpm;
                var hid = Nv.Available ? NvFan.Hidden(gt) : new[] { double.NaN, double.NaN }; double hot = hid[0], vram = hid[1]; lastHot = hot; lastVram = vram; if (!rawLogged && NvFan.Raw.Length > 0) { rawLogged = true; Log("GPU sensors: " + NvFan.Raw); }
                bool anyCtl = fanMode != 0 || MbActive;
                // Only treat it as real throttling if the GPU is actually at its thermal target, busy, and has lost clocks, 3 checks in a row
                if (anyCtl && Nv.Available && !double.IsNaN(gt) && gt >= ThermalLimits.GpuTarget - 2)
                {
                    var th = Nv.Throttle(); var dd = Nv.Query("utilization.gpu,clocks.sm,clocks.max.sm");
                    bool flag = th != null && th.Any(kv => kv.Key.Contains("thermal") && kv.Value.StartsWith("Active"));
                    bool lost = Nv.Num(dd, "utilization.gpu") >= 50 && Nv.Num(dd, "clocks.sm") < Nv.Num(dd, "clocks.max.sm") * 0.92;
                    thrStreak = flag && lost ? thrStreak + 1 : 0;
                    if (thrStreak >= 3 && DateTime.Now >= thermalUntil) { thermalUntil = DateTime.Now.AddSeconds(30); Log("Fans to 100%: GPU confirmed thermal throttling at " + gt + " °C"); }
                }
                else thrStreak = 0;
                bool thermalHit = DateTime.Now < thermalUntil;
                if (fanMode != 0)
                {
                    int lim = hw != null ? hw.GpuTempLimit : 88; int want;
                    if (double.IsNaN(gt)) { readFails++; if (readFails < 3 && fanApplied >= 0) { want = fanApplied; msg = "Temperature read skipped, holding " + fanApplied + "%."; } else { want = -1; msg = "Couldn't read GPU temperature, so control went back to Auto for safety."; mc = Theme.Warn; } }
                    else if (gt >= Math.Min(lim - 5, ThermalLimits.Emergency(true)) || thermalHit) { readFails = 0; want = 100; if (lastWant != 100) Log("Fans to 100%: " + (thermalHit ? "confirmed GPU throttling" : "GPU at " + gt + " °C (guard " + ThermalLimits.Emergency(true) + " °C)")); msg = thermalHit ? "GPU reported heat throttling, so fans are at 100% to stop it." : "Safety: " + gt + " °C reached the " + ThermalLimits.Emergency(true) + " °C guard, fans at 100%."; mc = Color.FromArgb(255, 95, 95); }
                    else if (fanMode != 4 && (idleStop ? gt < RESUME_AT : gt <= STOP_BELOW))
                    {
                        // GPU is cool. Fan stop ON: fans stop. Fan stop OFF: the card's own default idle speed.
                        readFails = 0;
                        if (!idleStop) { idleStop = true; idleSpinSince = DateTime.MinValue; Log("GPU at " + gt.ToString("0") + " °C: " + (fanStopOn ? "letting the fans stop" : "fans handed to the card's own idle setting") + " until " + RESUME_AT + " °C."); }
                        bool spinning = rpm >= 0 ? rpm > 0 : !double.IsNaN(fs) && fs >= 1;
                        if (!fanStopOn) { want = -1; msg = "GPU is cool (" + gt.ToString("0") + " °C): the card's own idle setting is running the fans" + (double.IsNaN(fs) ? "" : " at " + fs + "%") + ". Your curve takes over at " + RESUME_AT + " °C."; }
                        else
                        {
                            // Some cards (ZOTAC seen) never stop on their own idle setting but do stop at their lowest manual speed
                            bool low = Settings.GetInt("gpuIdleLow", 0) == 1;
                            if (!low)
                            {
                                if (!spinning) idleSpinSince = DateTime.MinValue; else if (idleSpinSince == DateTime.MinValue) idleSpinSince = DateTime.Now;
                                if (idleSpinSince != DateTime.MinValue && (DateTime.Now - idleSpinSince).TotalSeconds > 30) { low = true; Settings.Set("gpuIdleLow", 1); Log("The card's own idle setting kept the fans spinning, so GameBoost now uses the card's lowest speed at idle, which lets them stop."); }
                            }
                            want = low ? 30 : -1;
                            msg = spinning ? "Fan stop: GPU is cool (" + gt.ToString("0") + " °C), letting the fans wind down." : "Fan stop: GPU is cool (" + gt.ToString("0") + " °C), fans are stopped. Your curve takes over at " + RESUME_AT + " °C.";
                        }
                    }
                    else { readFails = 0; if (idleStop) { idleStop = false; fanSetAt = DateTime.Now; Log("GPU at " + gt.ToString("0") + " °C: GameBoost fan curve active again."); } want = Math.Max(gpuFanMin, fanMode == 4 ? fanFixed : CurveLevel(fanMode == 5 ? gpuCustom : ThermalLimits.Curve(fanMode, true), gt)); }
                    // Some cards (ZOTAC RTX 30 Trinity / AMP among them) blast their fans to 100% in firmware once the core reaches a set
                    // temperature, whatever software asks. Once that point is known, ramp up just before it so the card never gets there.
                    // The card's firmware blasts the fans to 100% when its hottest internal sensor (GDDR6X memory / hot spot) passes ~103 °C,
                    // even with the core at 70 °C. Ramp up smoothly from 94 °C on that sensor so it never gets there.
                    double hottest = NvFan.Hottest;
                    if (!double.IsNaN(hottest) && hottest > (double.IsNaN(gt) ? 0 : gt) + 8 && want >= 0 && !idleStop && fanMode != 4 && hottest >= 94)
                    {
                        int g2 = (int)Math.Min(95, 60 + (hottest - 94) * 4);
                        if (g2 > want) { if (lastGuardLog.AddMinutes(5) < DateTime.Now) { lastGuardLog = DateTime.Now; Log("GPU memory / hot spot at " + hottest.ToString("0") + " °C (core " + gt.ToString("0") + " °C): fans raised to " + g2 + "% so the card doesn't force 100% at about 103 °C."); } want = g2; }
                    }
                    int fwT = 0; // learning turned off: the blasts aren't tied to one temperature
                    if (fwT >= 55 && want >= 0 && !idleStop && fanMode != 4 && gt >= fwT - 6)
                    {
                        int guard = (int)Math.Min(92, 55 + (gt - (fwT - 6)) * 7);
                        if (guard > want) { if (want < guard - 10 && lastGuardLog.AddMinutes(10) < DateTime.Now) { lastGuardLog = DateTime.Now; Log("GPU at " + gt.ToString("0") + " °C: fans raised to " + guard + "% to stay under " + fwT + " °C, where the card's firmware forces 100%."); } want = guard; }
                    }
                    // Smooth: rise right away, but come down at most 4% per check so fans don't pulse up and down
                    if (want >= 0 && fanApplied >= 0 && want < fanApplied && want != -1) want = Math.Max(want, fanApplied - 4);
                    if (want >= 0 && lastWant >= 0 && want - lastWant >= 25) Log("GPU fan " + lastWant + "% → " + want + "% at " + gt + " °C (" + new[] { "Auto", "Quiet", "Balanced", "Performance", "Fixed", "Custom" }[fanMode] + " curve)");
                    lastWant = want;
                    // Fans reporting 0% while GameBoost has them on manual: re-apply, then hand back to the card if it refuses
                    bool stopped = rpm >= 0 ? rpm == 0 : !double.IsNaN(fs) && fs < 1;
                    if (stopped && !idleStop && fanApplied >= 30 && (DateTime.Now - fanSetAt).TotalSeconds > 8) zeroStreak++; else zeroStreak = 0;
                    // Fans much faster than GameBoost asked for? Something else is overriding them.
                    if (!double.IsNaN(fs) && fanApplied >= 0 && fs >= fanApplied + 30) overrideStreak++; else overrideStreak = 0;
                    // The card's firmware has taken the fans although the driver still says "manual": shake it loose by handing the fans
                    // to the card for a moment and taking them back (what resetting the fan in Afterburner does). Tries again every 20 s.
                    if (false)
                    {
                        lastKick = DateTime.Now; kicks++;
                        NvFan.Set(-1); Thread.Sleep(400); NvFan.Set(fanApplied); Thread.Sleep(1500);
                        var after = Nv.Query("fan.speed"); double fs2 = Nv.Num(after, "fan.speed");
                        bool fixedIt = !double.IsNaN(fs2) && fs2 < fanApplied + 20;
                        if (kicks <= 5 || kicks % 20 == 0) Log("GPU fans jumped to " + fs + "% (asked " + fanApplied + "%) at " + gt.ToString("0") + " °C: took fan control back from the card" + (fixedIt ? ", fans back to " + fs2 + "%." : (double.IsNaN(fs2) ? "." : ", but the card kept them at " + fs2 + "% (its firmware is holding them).")));
                        if (fixedIt) { overrideStreak = 0; fanSetAt = DateTime.Now; }
                    }
                    if (overrideStreak == 3)
                    {
                        if (false) { int prevT = Settings.GetInt("gpuFwTakeover", 0); int nt = prevT == 0 ? (int)gt : Math.Min(prevT, (int)gt); if (nt != prevT) { Settings.Set("gpuFwTakeover", nt); Log("Learned: this card's firmware forces its fans to 100% at about " + nt + " °C. GameBoost will now ramp the fans a little before that point so it doesn't happen."); } }
                        string[] rivals = { "MSIAfterburner", "NVIDIA App", "nvcontainer_tuning", "GPUTweakIII", "ArmouryCrate", "FanControl", "EVGAPrecisionX1", "SignalRgb", "iCUE", "CAM", "ThrottleStop", "FireStorm", "Firestorm" };
                        var running = System.Diagnostics.Process.GetProcesses().Select(p => { try { return p.ProcessName; } catch { return ""; } }).Where(n => rivals.Any(r => n.IndexOf(r, StringComparison.OrdinalIgnoreCase) >= 0)).Distinct().ToList();
                        string why = !double.IsNaN(vram) && vram >= 90 ? ". The card's firmware is protecting its VRAM (memory) at " + vram.ToString("0") + " °C, which is normal for GDDR6X under load" : !double.IsNaN(hot) && hot >= 95 ? ". The card's firmware is protecting its hot spot at " + hot.ToString("0") + " °C" : "";
                        if (NvFan.Raw.Length > 0) Log("GPU sensors when the fans jumped: " + NvFan.Raw + "  (hot spot " + (double.IsNaN(hot) ? "n/a" : hot.ToString("0")) + ", VRAM " + (double.IsNaN(vram) ? "n/a" : vram.ToString("0")) + " °C)");
                        Log("GPU fans at " + fs + "% but GameBoost asked for " + fanApplied + "% at " + gt.ToString("0") + " °C" + why + (why.Length > 0 ? "." : running.Count > 0 ? ". Another fan tool is running: " + string.Join(", ", running) + ". Close it or set its fan control to default." : ". The card's firmware or another app is overriding fan control."));
                        msg = "Fans at " + fs + "% but GameBoost asked for " + fanApplied + "%" + (running.Count > 0 ? ": " + string.Join(", ", running) + " is also controlling fans." : why.Length > 0 ? why.Replace(". The", ": the") : ": something else is overriding them (see Activity)."); mc = Theme.Warn;
                    }
                    if (want >= 0 && want == fanApplied)
                    {
                        int mode, lvl; if (NvFan.Readback(out mode, out lvl) && (mode != 1 || Math.Abs(lvl - Math.Max(30, want)) > 2))
                        {
                            driverResets++; NvFan.Set(want); fanSetAt = DateTime.Now;
                            if (driverResets <= 3 || driverResets % 20 == 0) Log("The driver had switched GPU fans to " + (mode != 1 ? "Auto" : lvl + "%") + " instead of " + want + "%. Re-applied" + (driverResets > 3 ? " (" + driverResets + " times so far)" : "") + ".");
                        }
                    }
                    // Fewer writes: some cards (ZOTAC RTX 30 seen) briefly blast the fans each time the speed is changed. Only change when the
                    // target moved by 3% or more, and at most every 8 s, unless the fans need to go up fast or to 100% / back to the card.
                    if (want >= 30 && fanApplied >= 30 && want != 100)
                    {
                        int diff = want - fanApplied; double since = (DateTime.Now - lastFanWrite).TotalSeconds;
                        if (Math.Abs(diff) < 3 || (since < 8 && diff < 8)) want = fanApplied;
                    }
                    if (want != fanApplied)
                    {
                        lastFanWrite = DateTime.Now;
                        bool ok = NvFan.Set(want);
                        if (ok) { if (fanApplied < 30) fanSetAt = DateTime.Now; fanApplied = want; } else { msg = "The driver rejected the fan change. Some cards lock fan control; back on Auto."; mc = Theme.Warn; NvFan.Set(-1); fanApplied = -1; fanMode = 0; }
                    }
                    if (msg == null) { msg = "Target " + fanApplied + "% at " + gt.ToString("0") + " °C" + (gpuFanMin > 30 && fanApplied == gpuFanMin ? " (your card's minimum spin speed)" : "") + (rpm >= 0 ? "   ·   " + (rpm == 0 ? "fans STOPPED (0 RPM)" : rpm + " RPM") : "") + (double.IsNaN(fs) ? "" : "   ·   fans reporting " + fs + "%" + (Math.Abs(fs - fanApplied) > 15 ? " (spinning up)" : "  ✔")); mc = Theme.Accent; }
                }
                double cpu = ThermalZone.CpuC();
                List<MbChannel> mbNow = null; var mbTxt = new List<string>();
                if (mbReady)
                {
                    int cl = hw != null ? hw.CpuTempLimit : 95, gl = hw != null ? hw.GpuTempLimit : 88;
                    for (int i = 0; i < mbCh.Count && i < mbMode.Length; i++) { int lv = MbLevel(i, cpu, gt, cl, gl); MbFan.Set(mbCh[i], lv); }
                    if (!lowPower) { mbNow = MbFan.Read(); foreach (var ch in mbNow) mbTxt.Add((ch.Rpm.HasValue ? ch.Rpm.Value.ToString("0") + " RPM" : "no RPM sensor") + "   ·   " + (ch.Percent.HasValue ? ch.Percent.Value.ToString("0") + "%" : "-")); }
                }
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        fanBusy = false;
                        if (lowPower || cGpuT == null) { if (fanMode == 0) for (int i = 0; i < fanTiles.Count; i++) fanTiles[i].Select(i == 0); return; }
                        int glim = hw != null ? hw.GpuTempLimit : 90;
                        if (double.IsNaN(gt)) { cGpuT.Override = "N/A"; cGpuT.Set(0, "Not reported"); } else { cGpuT.Override = null; cGpuT.Col = TempCol(gt, glim - 10, glim - 3); cGpuT.Set((float)gt, (double.IsNaN(hot) ? "" : "Hot spot " + hot.ToString("0") + "°  ") + (double.IsNaN(vram) ? "Limit " + glim + " °C" : "VRAM " + vram.ToString("0") + "°")); if (!double.IsNaN(vram) && vram >= 95) cGpuT.Col = Theme.Warn; }
                        if (double.IsNaN(fs)) { cFanNow.Override = "N/A"; cFanNow.Set(0, "Not reported"); } else { cFanNow.Override = null; cFanNow.Set((float)fs, fanMode == 0 ? "Auto" : idleStop ? "Card's own idle mode" : "GameBoost profile"); }
                        if (double.IsNaN(cpu)) { cCpuT.Override = "N/A"; cCpuT.Set(0, CpuTemp.Enabled ? CpuTemp.Error : "Turn on accurate CPU temp below"); } else { cCpuT.Override = null; cCpuT.Col = TempCol(cpu, (hw != null ? hw.CpuTempLimit : 95) - 12, (hw != null ? hw.CpuTempLimit : 95) - 3); cCpuT.Set((float)cpu, ThermalZone.FromDriver ? "CPU sensor (exact)" : "Board sensor"); }
                        if (diskTemps.Count == 0) { cDiskT.Override = "N/A"; cDiskT.Set(0, "Not reported"); } else { double t = diskTemps.Max(x => x[0]); cDiskT.Override = null; cDiskT.Col = TempCol(t, 60, 70); cDiskT.Set((float)t, t >= 70 ? "Hot" : "Normal"); }
                        if (msg != null && fanStatus != null) { fanStatus.Text = msg; fanStatus.ForeColor = mc; }
                        if (gpuCurve != null) { gpuCurve.MinPct = gpuFanMin; gpuCurve.LiveTemp = gt; gpuCurve.LiveLevel = fanMode == 0 ? -1 : fanApplied; gpuCurve.Invalidate(); }
                        for (int i = 0; i < mbCurves.Count && i < mbMode.Length; i++) { var ce = mbCurves[i]; if (ce == null) continue; ce.LiveTemp = mbSrc[i] == 1 ? gt : cpu; ce.LiveLevel = mbMode[i] == 0 ? -1 : MbLevel(i, cpu, gt, hw != null ? hw.CpuTempLimit : 95, hw != null ? hw.GpuTempLimit : 88); ce.Invalidate(); }
                        if (fanMode == 0) for (int i = 0; i < fanTiles.Count; i++) fanTiles[i].Select(i == 0);
                        for (int i = 0; i < mbTxt.Count && i < mbLive.Count; i++) { mbLive[i].Text = mbTxt[i] + (mbMode[i] == 0 ? "   ·   BIOS control" : "   ·   GameBoost " + new[] { "", "Quiet", "Balanced", "Performance", "Fixed", "Custom curve" }[mbMode[i]]); mbLive[i].ForeColor = mbMode[i] == 0 ? Theme.Dim : Theme.Accent; }
                    }));
                }
                catch { fanBusy = false; }
            }
        }
    }
}
