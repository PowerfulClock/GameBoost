using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace GameBoost
{
    // RgbPill button used for device chips and effect choices
    class RgbPill : AnimControl
    {
        public Color Dot = Color.Empty; public Color Tint = Theme.Accent;
        public RgbPill(string text) { Text = text; Font = Theme.F(9.5f, true); Height = 34; Fit(); }
        public void Fit() { Width = TextRenderer.MeasureText(Text, Font).Width + 30 + (Dot.IsEmpty ? 0 : 16); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.Clear(ParentBg); Theme.Hq(g);
            var r = new RectangleF(1, 1, Width - 3, Height - 3);
            using (var p = Theme.RR(r, (Height - 3) / 2f))
            {
                var idle = Theme.Mix(Theme.Card2, Color.White, hover * .05f * (1 - sel) + press * .04f);
                using (var b = new SolidBrush(Theme.Mix(idle, Theme.Mix(Theme.Card2, Tint, .22f), sel))) g.FillPath(b, p);
                using (var pen = new Pen(Theme.Mix(Theme.Mix(Theme.Line, Tint, hover * .5f), Tint, sel), 1f + .6f * sel)) g.DrawPath(pen, p);
            }
            float x = 15;
            if (!Dot.IsEmpty) { using (var b = new SolidBrush(Dot)) g.FillEllipse(b, x - 2, Height / 2f - 6, 11, 11); using (var pen = new Pen(Color.FromArgb(80, 255, 255, 255))) g.DrawEllipse(pen, x - 2, Height / 2f - 6, 11, 11); x += 15; }
            TextRenderer.DrawText(g, Text, Font, new Rectangle((int)x, 0, Width - (int)x - 8, Height - 1), Theme.Mix(Theme.Mix(Theme.Dim, Theme.Fg, .5f + hover * .5f), Theme.Fg, sel), TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }

    partial class MainForm
    {
        Panel rgbPage, rgbSide; PcModel rgbModel; FlowLayoutPanel rgbChips, rgbEd, rgbBar2; Label rgbStatus, rgbProgTxt; ProgressLine rgbBar;
        string rgbSel = "all"; HashSet<string> rgbAdvanced = new HashSet<string>(); List<RgbFind> rgbFound = new List<RgbFind>(); const int SideW = 420;

        Panel BuildRgb()
        {
            rgbAllColor = Rgb.FromHex(Settings.Get("rgbAllColor", "0050FF")); rgbAllBright = Math.Max(5, Math.Min(100, Settings.GetInt("rgbAllBright", 100)));
            rgbTempOn = Settings.GetInt("rgbTemp", 0) == 1; rgbTempSrc = Settings.GetInt("rgbTempSrc", 0) == 1 ? 1 : 0; rgbLastAll = Settings.Get("rgbLastAll", "static");
            rgbPage = NewPage();
            rgbChips = new FlowLayoutPanel { BackColor = Theme.Bg, WrapContents = true, AutoSize = false, Padding = Padding.Empty };
            rgbModel = new PcModel { BackColor = Color.FromArgb(12, 13, 17) };
            rgbModel.Light = ModelLight; rgbModel.PartLabel = PartLabel; rgbModel.PartClicked += p => { var d = DeviceForPart(p, 0); RgbSelect(d != null ? d.Key : "all"); if (d == null) Notify(PartLabel(p), Theme.Blue); };
            rgbBar2 = new FlowLayoutPanel { BackColor = Theme.Bg, WrapContents = false, Height = 44 };
            rgbStatus = new Label { Font = Theme.F(10f, true), ForeColor = Theme.Fg, AutoSize = true, BackColor = Theme.Bg, Margin = new Padding(0, 12, 14, 0) };
            rgbSide = new Panel { BackColor = Theme.Card, AutoScroll = true };
            rgbEd = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Theme.Card, Location = new Point(20, 18), Padding = new Padding(0, 0, 0, 20) };
            rgbSide.Controls.Add(rgbEd);
            rgbSide.Paint += (o, e) => { using (var pen = new Pen(Theme.Line)) e.Graphics.DrawRectangle(pen, 0, 0, rgbSide.Width - 1, rgbSide.Height - 1); };
            rgbBar = new ProgressLine { Height = 8 }; rgbProgTxt = new Label { Font = Theme.F(9f), ForeColor = Theme.Blue, AutoSize = true, BackColor = Theme.Card };
            rgbPage.Controls.AddRange(new Control[] { rgbChips, rgbModel, rgbBar2, rgbSide });
            rgbPage.Resize += (o, e) => RgbLayout();
            rgbTimer = new System.Windows.Forms.Timer { Interval = 3000 };
            rgbTimer.Tick += (s, e) => { if (rgbState == 3 && (rgbTempOn || Settings.GetInt("rgbCloseFusion", 0) == 1)) RgbRun(RgbPoll); };
            RgbBuildChips(); RgbUpdateTop(); RgbRefreshEditor(); StartSoftFx();
            return rgbPage;
        }

        void RgbLayout()
        {
            if (rgbPage == null) return;
            int W = rgbPage.ClientSize.Width, H = rgbPage.ClientSize.Height - 16, left = W - SideW - 16;
            rgbSide.Bounds = new Rectangle(W - SideW, 0, SideW, H);
            rgbEd.MaximumSize = new Size(SideW - 46, 0); rgbEd.MinimumSize = new Size(SideW - 46, 0);
            rgbChips.Bounds = new Rectangle(0, 0, left, rgbChips.Height);
            int ch = rgbChips.Controls.Count == 0 ? 40 : rgbChips.Controls.Cast<Control>().Max(c => c.Bottom) + 6; rgbChips.Height = ch;
            rgbBar2.Bounds = new Rectangle(0, H - 44, left, 44);
            rgbModel.Bounds = new Rectangle(0, ch + 4, left, H - ch - 52);
        }

        // ---------------- selection chips ----------------
        void RgbBuildChips()
        {
            rgbChips.SuspendLayout(); foreach (Control c in rgbChips.Controls.Cast<Control>().ToList()) c.Dispose(); rgbChips.Controls.Clear();
            Action<string, string, Color> add = (key, text, dot) =>
            {
                var p = new RgbPill(text) { Sel = rgbSel == key, Dot = dot, Margin = new Padding(0, 0, 8, 6) }; p.Fit();
                p.Click += (o, e) => RgbSelect(key); rgbChips.Controls.Add(p);
            };
            add("all", rgbState == 3 ? "All devices" : "Preview", Rgb.Unpack(rgbAllColor));
            if (rgbState == 3) foreach (var d in rgbDevs) add(d.Key, ShortName(d), DevDot(d));
            rgbChips.ResumeLayout(); RgbLayout();
        }
        static string ShortName(RgbDevice d) { string n = d.Name.Length > 26 ? d.Name.Substring(0, 25) + "…" : d.Name; return n; }
        Color DevDot(RgbDevice d)
        {
            var m = d.Mode; if (m == null) return Theme.Dim;
            if (m.Name.Equals("Off", StringComparison.OrdinalIgnoreCase)) return Color.FromArgb(40, 40, 40);
            if (m.ModeColors && m.Colors.Count > 0 && m.ColorMode != 1) return Rgb.Unpack(m.Colors[0]);
            return d.Colors.Length > 0 ? Rgb.Unpack(d.Colors[0]) : Theme.Dim;
        }
        void RgbSelect(string key)
        {
            if (key != "all" && !rgbDevs.Any(d => d.Key == key)) key = "all";
            rgbSel = key; foreach (RgbPill p in rgbChips.Controls.OfType<RgbPill>()) { p.Sel = false; p.Invalidate(); }
            int i = key == "all" ? 0 : rgbDevs.FindIndex(d => d.Key == key) + 1;
            if (i >= 0 && i < rgbChips.Controls.Count) { var p = (RgbPill)rgbChips.Controls[i]; p.Sel = true; p.Invalidate(); }
            rgbModel.Selected = key == "all" ? null : PartOf(rgbDevs.First(d => d.Key == key)); rgbModel.Invalidate();
            RgbRefreshEditor();
        }

        // ---------------- status bar (under the model) ----------------
        void RgbUpdateTop(string note = null)
        {
            if (rgbBar2 == null) return;
            foreach (Control c in rgbBar2.Controls.Cast<Control>().ToList()) if (c != rgbStatus) c.Dispose();
            rgbBar2.Controls.Clear(); rgbBar2.Controls.Add(rgbStatus);
            Func<string, int, Action, ModernButton> B = (t, w, a) => { var b = new ModernButton(t, w, false, "") { Height = 34, Margin = new Padding(0, 4, 8, 0) }; b.Click += (o, e) => a(); rgbBar2.Controls.Add(b); return b; };
            switch (rgbState)
            {
                case 1: rgbStatus.Text = "●  Preparing..."; rgbStatus.ForeColor = Theme.Blue; break;
                case 2: rgbStatus.Text = "●  Scanning your hardware..."; rgbStatus.ForeColor = Theme.Blue; break;
                case 3:
                    rgbStatus.Text = "●  " + rgbDevs.Count + " device" + (rgbDevs.Count == 1 ? "" : "s") + " connected"; rgbStatus.ForeColor = Theme.Accent;
                    B("Rescan", 100, () => RgbConnect(true, true, true));
                    B("Stop", 80, RgbStopAll);
                    break;
                case 4: rgbStatus.Text = "●  RGB problem"; rgbStatus.ForeColor = Theme.Warn; B("Try again", 110, () => RgbConnect(false, false)); break;
                default: rgbStatus.Text = "●  Preview: not controlling your PC yet"; rgbStatus.ForeColor = Theme.Dim; break;
            }
            var riv = RgbDetect.RunningRivals();
            if (riv.Contains("RGB Fusion background service") && rgbState == 3) { rgbStatus.Text = "●  RGB Fusion is overwriting your colors: close GvLedServices"; rgbStatus.ForeColor = Theme.Warn; }
            if (riv.Count > 0) rgbBar2.Controls.Add(new Label { Text = "⚠ " + string.Join(", ", riv) + " also controls RGB: close it", Font = Theme.F(9f), ForeColor = Theme.Warn, AutoSize = true, BackColor = Theme.Bg, Margin = new Padding(6, 13, 0, 0) });
            if (note != null) rgbProgTxt.Text = note;
            rgbModel.Banner = rgbState == 3 ? null : "Preview of a typical gaming PC" + (rgbState == 0 ? ". Set up RGB control to light up your own." : "");
            if (rgbSel != "all" || rgbState != 3) RgbRefreshEditor();
        }

        void RgbShown()
        {
            RgbUpdateTop(); RgbLayout();
            if (rgbScanned) return; rgbScanned = true;
            new Thread(() => { var found = RgbDetect.Scan(); Ui(() => FillScan(found)); }) { IsBackground = true }.Start();
        }
        void FillScan(List<RgbFind> found) { if (found != null && found.Count > 0) rgbFound = found; if (rgbState != 3) RgbRefreshEditor(); }

        // Used by the old code paths: rebuild what's on screen
        void RgbBuildDevices() { RgbBuildChips(); if (rgbSel != "all" && !rgbDevs.Any(d => d.Key == rgbSel)) rgbSel = "all"; RgbSelect(rgbSel); }
        void RgbRebuildCard(RgbDevice d) { RgbBuildChipsDots(); if (rgbSel == d.Key) RgbRefreshEditor(); }
        void RgbBuildAllCard() { RgbBuildChipsDots(); if (rgbSel == "all") RgbRefreshEditor(); }
        void RgbBuildChipsDots()
        {
            var pills = rgbChips.Controls.OfType<RgbPill>().ToList(); if (pills.Count == 0) return;
            pills[0].Dot = Rgb.Unpack(rgbAllColor); pills[0].Invalidate();
            for (int i = 0; i < rgbDevs.Count && i + 1 < pills.Count; i++) { pills[i + 1].Dot = DevDot(rgbDevs[i]); pills[i + 1].Invalidate(); }
        }

        // ---------------- setup ----------------
        void RgbSetup(bool reinstall)
        {
            if (rgbState == 1 || rgbState == 2) return;
            // Old OpenRGB engine files from v9.5-9.8 aren't used any more
            if (RgbEngine.Installed) { try { RgbEngine.Uninstall(); } catch { } }
            if (RgbDetect.FusionRunning() && Settings.GetInt("rgbCloseFusion", 0) != 1)
            {
                if (MessageBox.Show(this, "Gigabyte RGB Fusion is still running in the background (GvLedServices). Even with its window closed it keeps rewriting your lights, so GameBoost's colors get overwritten.\n\nClose it now, and automatically whenever GameBoost takes over RGB?\n(RGB Fusion itself stays installed; you can still open it any time.)", "GameBoost RGB", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                    Settings.Set("rgbCloseFusion", 1);
            }
            Settings.Set("rgbOn", 1); rgbState = 0; RgbConnect(false, false, true);
        }

        // ---------------- editor (right panel) ----------------
        int EdW { get { return SideW - 46; } }
        Label EdCaps(string t, int top = 16) { var l = new Label { Text = t, Font = Theme.F(8f, true), ForeColor = Theme.Dim, AutoSize = true, BackColor = Theme.Card, Margin = new Padding(0, top, 0, 6) }; rgbEd.Controls.Add(l); return l; }
        Label EdText(string t, Color c, float size = 9.5f, bool bold = false, int top = 2) { var l = new Label { Text = t, Font = Theme.F(size, bold), ForeColor = c, AutoSize = true, MaximumSize = new Size(EdW, 0), BackColor = Theme.Card, Margin = new Padding(0, top, 0, 0), UseMnemonic = false }; rgbEd.Controls.Add(l); return l; }
        FlowLayoutPanel EdFlow(int top = 0) { var f = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, MaximumSize = new Size(EdW + 6, 0), BackColor = Theme.Card, Margin = new Padding(0, top, 0, 0) }; rgbEd.Controls.Add(f); return f; }
        ModernSlider EdSlider(int min, int max, int step, int val, string unit) { var s = new ModernSlider { Min = min, Max = max, Step = step, Unit = unit, Signed = false, Width = EdW, Margin = new Padding(0) }; s.SetInstant(val); rgbEd.Controls.Add(s); return s; }
        ComboBox EdCombo() { var c = new ComboBox { Width = EdW, Font = Theme.F(10f), BackColor = Theme.Card2, Margin = new Padding(0) }; rgbEd.Controls.Add(c); return c; }

        void RgbRefreshEditor() { if (rgbEd == null) return; Xfade.Run(this, rgbSide, RgbRefreshEditorNow); }
        void RgbRefreshEditorNow()
        {
            if (rgbEd == null) return;
            int scroll = rgbSide.VerticalScroll.Value;
            rgbEd.SuspendLayout();
            foreach (Control c in rgbEd.Controls.Cast<Control>().ToList()) { if (c == rgbBar || c == rgbProgTxt) rgbEd.Controls.Remove(c); else c.Dispose(); }
            rgbEd.Controls.Clear();
            var dev = rgbSel == "all" ? null : rgbDevs.FirstOrDefault(d => d.Key == rgbSel);
            if (rgbState != 3) SetupSection();
            if (dev == null) AllEditor(); else DeviceEditor(dev);
            rgbEd.ResumeLayout(true);
            try { rgbSide.AutoScrollPosition = new Point(0, scroll); } catch { }
            rgbModel.Invalidate();
        }

        void SetupSection()
        {
            EdText(rgbState == 2 ? "Scanning your hardware..." : rgbState == 4 ? "Something went wrong" : Settings.GetInt("rgbOn", 0) == 1 ? "RGB control is off" : "Turn on RGB control", rgbState == 4 ? Theme.Warn : Theme.Fg, 15f, true, 0);
            EdText(rgbState == 4 ? RgbEngine.Error : "GameBoost talks to your RGB controllers directly with its own built-in engine. Nothing else gets installed.", rgbState == 4 ? Theme.Warn : Theme.Dim, 9.5f, false, 6);
            if (rgbState == 1 || rgbState == 2)
            {
                rgbBar.Width = EdW; rgbBar.Margin = new Padding(0, 14, 0, 0); rgbBar.Busy = rgbState == 2; rgbEd.Controls.Add(rgbBar);
                rgbProgTxt.MaximumSize = new Size(EdW, 0); rgbProgTxt.Margin = new Padding(0, 6, 0, 0); rgbEd.Controls.Add(rgbProgTxt);
            }
            else
            {
                var f = EdFlow(14);
                var b = new ModernButton(rgbState == 4 ? "Try again" : "Scan and control my RGB", 240, true, "") { Margin = new Padding(0, 0, 8, 0) };
                b.Click += (o, e) => RgbSetup(false); f.Controls.Add(b);
                if (rgbState == 4 || rgbFound.Any(x => !x.Native))
                {
                    var rep = new ModernButton("Create RGB report", 190, false, "") { Margin = new Padding(0) };
                    rep.Click += (o, e) =>
                    {
                        rep.Enabled = false;
                        System.Threading.ThreadPool.QueueUserWorkItem(_ =>
                        {
                            string p = null, err = null; try { p = RgbReport.Save(); } catch (Exception ex) { err = ex.Message; }
                            Ui(() =>
                            {
                                rep.Enabled = true;
                                if (p != null) { try { Clipboard.SetText(System.IO.File.ReadAllText(p)); } catch { } Notify("RGB report saved to your Desktop (\"GameBoost RGB report.txt\") and copied. Send it so support for your lighting can be added.", Theme.Accent); try { System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + p + "\""); } catch { } }
                                else Notify("Couldn't create the report: " + err, Theme.Warn);
                            });
                        });
                    };
                    f.Controls.Add(rep);
                }
            }
            EdCaps("FOUND ON THIS PC", 22);
            if (rgbFound.Count == 0) EdText(rgbScanned ? "Nothing recognised by name yet. RAM and motherboard lighting only show up in the full scan." : "Scanning...", Theme.Dim);
            foreach (var g in rgbFound.GroupBy(x => x.Category))
            {
                EdText(g.Key, Theme.Fg, 9.5f, true, 6);
                foreach (var x in g) EdText(x.Name + (x.Native ? "   ✔ supported" : "   · not supported yet"), x.Native ? Theme.Accent : Theme.Dim, 9f, false, 1);
            }
            var line = new Panel { Height = 1, Width = EdW, BackColor = Theme.Line, Margin = new Padding(0, 22, 0, 4) }; rgbEd.Controls.Add(line);
            EdText("Try it on the preview", Theme.Fg, 12f, true, 10);
        }

        // ---- "All devices" ----
        // "All devices" always shows what the devices are really running (after a profile load, a restart or single-device
        // edits), so adjusting brightness / speed / color continues that effect instead of re-applying an older one.
        bool rgbAllResync = true;
        void SyncAllFromDevices()
        {
            var ds = rgbDevs.Where(d => d.UserMode != null && d.Modes.Any(SoftFx.Is)).ToList(); if (ds.Count == 0) return;
            Func<RgbDevice, string> key = d => { var m = d.UserMode; return SoftFx.Is(m) ? "fx:" + m.Name : m.Name == "Off" ? "off" : m.Name == "Breathing" ? "breathing" : m.Name == "Static" || m.Value == 0xFFFF || m.Name == "Direct" ? "static" : null; };
            // the effect most devices run (a device that couldn't take it, e.g. added after the profile was saved, doesn't block it)
            var top = ds.GroupBy(key).Where(g => g.Key != null).OrderByDescending(g => g.Count()).FirstOrDefault();
            if (top == null || top.Count() * 2 < ds.Count) return;
            string k = top.Key; var m0 = top.First().UserMode; ds = top.ToList();
            if (k != rgbLastAll) { rgbLastAll = k; Settings.Set("rgbLastAll", k); }
            if (k.StartsWith("fx:"))
            {
                if (m0.HasSpeed && m0.SpeedMax > m0.SpeedMin) { rgbAllSpeed = (int)Math.Round((m0.Speed - (double)m0.SpeedMin) * 100 / (m0.SpeedMax - m0.SpeedMin)); Settings.Set("rgbAllSpeed", rgbAllSpeed); }
                for (int c = 0; c < m0.Colors.Count; c++) Settings.Set("rgbAllFx_" + m0.Name + "_" + c, Rgb.Hex(m0.Colors[c]));
                if (m0.Colors.Count > 0) rgbAllColor = m0.Colors[0];
            }
            else if (k == "static")
            {
                uint c = m0.ModeColors && m0.ColorMode == 2 && m0.Colors.Count > 0 ? m0.Colors[0] : ds[0].Colors.Length > 0 ? ds[0].Colors[0] : rgbAllColor;
                if (ds.All(d => d.Colors.Length > 0 && d.Colors.All(x => x == c)) || (m0.ModeColors && m0.ColorMode == 2)) rgbAllColor = c;
            }
            if (m0.HasBrightness && m0.BrMax > m0.BrMin) rgbAllBright = Math.Max(5, (int)Math.Round((m0.Brightness - (double)m0.BrMin) * 100 / (m0.BrMax - m0.BrMin)));
            Settings.Set("rgbAllColor", Rgb.Hex(rgbAllColor)); Settings.Set("rgbAllBright", rgbAllBright);
        }
        // Brightness / speed on "All devices" adjust what each device is running now; they never re-apply an older effect
        void RgbAdjustAll(int brightPct, int speedPct)
        {
            RgbRun(() =>
            {
                foreach (var d in rgbDevs.ToList())
                {
                    try
                    {
                        var cur = d.Mode; if (cur == null || cur.Name == "Off") continue; int idx = d.ActiveMode; var m = cur.Clone(); bool ch = false;
                        if (speedPct >= 0 && m.HasSpeed && m.SpeedMax != m.SpeedMin) { m.Speed = (uint)(m.SpeedMin + (m.SpeedMax - m.SpeedMin) * speedPct / 100.0); ch = true; }
                        if (brightPct >= 0 && m.HasBrightness && m.BrMax != m.BrMin) { m.Brightness = (uint)(m.BrMin + (m.BrMax - m.BrMin) * brightPct / 100.0); ch = true; }
                        else if (brightPct >= 0 && rgbLastAll == "static" && (m.Value == 0xFFFF || m.Name == "Static")) { RgbSolid(d, rgbAllColor, brightPct, true); Ui(() => RgbSaveDevice(d)); continue; }
                        if (!ch) continue;
                        rgbCli.UpdateMode(d, idx, m); Ui(() => RgbSaveDevice(d));
                    }
                    catch { }
                }
                Ui(() => { RgbBuildChipsDots(); if (rgbModel != null) rgbModel.Invalidate(); });
            });
        }
        void AllEditor()
        {
            // re-read the devices only when they may have changed behind this panel (startup, profile load, single-device edits);
            // never right after you pick something here, when the devices haven't caught up yet
            if (rgbState == 3 && rgbAllResync) { rgbAllResync = false; try { SyncAllFromDevices(); } catch { } }
            if (rgbState == 3) { EdText("All devices", Theme.Fg, 15f, true, 0); EdText("Changes every device at once. Pick one at the top (or click it on the PC) to fine-tune it.", Theme.Dim, 9.5f, false, 4); ProfilesSection(); MouseSection(); FusionSection(); }
            EdCaps("EFFECT", 18);
            var fx = EdFlow();
            var fxList = new List<string[]> { new[] { "Static", "static" }, new[] { "Breathing", "breathing" } };
            foreach (var f in SoftFx.All) fxList.Add(new[] { f.Name, "fx:" + f.Name });
            fxList.Add(new[] { "Off", "off" });
            if (rgbLastAll == "rainbow") rgbLastAll = "fx:Rainbow Wave";
            foreach (var x in fxList)
            {
                string k = x[1]; var p = new RgbPill(x[0]) { Sel = rgbLastAll == k, Margin = new Padding(0, 0, 8, 8) }; p.Fit();
                p.Click += (o, e) => { RgbAllPreview(k); };
                fx.Controls.Add(p);
            }
            if (rgbLastAll.StartsWith("fx:"))
            {
                string fxn = rgbLastAll.Substring(3); var def = SoftFx.All.FirstOrDefault(x => x.Name == fxn); int nc = def != null ? def.Colors : 0;
                if (nc == 0) { EdCaps("COLOR", 12); EdText("This pattern runs through every color, so there's no color to pick. Choose Static or another pattern to use your own colors.", Theme.Dim, 8.5f, false, 2); }
                for (int k = 0; k < nc; k++)
                {
                    int kk = k; EdCaps(nc == 1 ? "COLOR" : k == 0 ? "MAIN COLOR" : "SECOND COLOR", 12);
                    PaletteRow(AllFxColor(fxn, k), c => { Settings.Set("rgbAllFx_" + fxn + "_" + kk, Rgb.Hex(c)); if (kk == 0) { rgbAllColor = c; Settings.Set("rgbAllColor", Rgb.Hex(c)); } RgbAllPreview(rgbLastAll); });
                }
            }
            else if (rgbLastAll != "off")
            {
                EdCaps("COLOR", 12);
                PaletteRow(rgbAllColor, c => { rgbAllColor = c; Settings.Set("rgbAllColor", Rgb.Hex(c)); RgbAllPreview(rgbLastAll == "rainbow" ? "static" : rgbLastAll); });
            }
            if (rgbLastAll.StartsWith("fx:"))
            {
                EdCaps("SPEED", 14);
                var sp = EdSlider(0, 100, 5, rgbAllSpeed, "%");
                sp.ValueChanged += (o, e) => { rgbAllSpeed = sp.Value; Settings.Set("rgbAllSpeed", rgbAllSpeed); Debounce("allsp", 250, () => { if (rgbState == 3) RgbAdjustAll(-1, rgbAllSpeed); }); };
            }
            EdCaps("BRIGHTNESS", 14);
            var br = EdSlider(5, 100, 5, rgbAllBright, "%");
            br.ValueChanged += (o, e) => { rgbAllBright = br.Value; Settings.Set("rgbAllBright", rgbAllBright); rgbModel.Invalidate(); Debounce("allbr", 250, () => { if (rgbState == 3) RgbAdjustAll(rgbAllBright, -1); }); };
            // temperature colors
            EdCaps("TEMPERATURE COLORS", 18);
            var row = new Panel { Width = EdW, Height = 32, BackColor = Theme.Card, Margin = new Padding(0) };
            var tl = new Label { Text = "Color follows temperature", Font = Theme.F(10f, true), ForeColor = Theme.Fg, AutoSize = true, BackColor = Theme.Card, Location = new Point(0, 6) };
            var tsw = new ToggleSwitch { Checked = rgbTempOn, Location = new Point(EdW - 54, 2) };
            row.Controls.Add(tl); row.Controls.Add(tsw); rgbEd.Controls.Add(row);
            var src = EdCombo(); src.Items.AddRange(new object[] { "Follow the GPU temperature", "Follow the CPU temperature" }); src.SelectedIndex = rgbTempSrc; src.Margin = new Padding(0, 8, 0, 0);
            src.SelectedIndexChanged += (o, e) => { rgbTempSrc = src.SelectedIndex; Settings.Set("rgbTempSrc", rgbTempSrc); rgbTempLast = 0xFFFFFFFF; };
            EdText("Blue when cool, then green, yellow and red as it heats up (80 °C+). Updates every 3 seconds, practically no CPU cost.", Theme.Dim, 8.5f, false, 6);
            tsw.Toggled += (o, e) =>
            {
                rgbTempOn = tsw.Checked; Settings.Set("rgbTemp", rgbTempOn ? 1 : 0); rgbTempLast = 0xFFFFFFFF; rgbTempReady.Clear(); rgbModel.Invalidate();
                if (rgbState != 3) return;
                if (!rgbTempOn) RgbRun(() => { foreach (var d in rgbDevs.ToList()) { try { RgbRestoreDevice(d); } catch { } } Ui(RgbBuildDevices); });
                else RgbRun(RgbTempTick);
            };
        }
        static bool FxHasColor(string name) { var f = SoftFx.All.FirstOrDefault(x => x.Name == name); return f != null && f.Colors > 0; }
        void FusionSection()
        {
            bool on = Settings.GetInt("rgbCloseFusion", 0) == 1;
            EdCaps("GIGABYTE RGB FUSION", 18);
            EdText(on ? "GameBoost closes RGB Fusion whenever it's controlling your lights, so the two never fight." : "RGB Fusion is allowed to keep running. It also controls your motherboard lights, so some changes from GameBoost may be undone.", Theme.Dim, 8.5f, false, 2);
            var b = new RgbPill(on ? "Close RGB Fusion automatically: On" : "Close RGB Fusion automatically: Off") { Sel = on, Margin = new Padding(0, 6, 0, 0) };
            b.Click += (o, e) => { Settings.Set("rgbCloseFusion", on ? 2 : 1); if (!on && RgbDetect.FusionRunning()) RgbRun(() => { RgbDetect.CloseFusion(); Thread.Sleep(500); foreach (var d in rgbDevs.ToList()) { try { RgbRestoreDevice(d); } catch { } } }); RgbRefreshEditor(); };
            rgbEd.Controls.Add(b);
        }
        void MouseSection()
        {
            bool on = Settings.GetInt("rgbMouseCtl", 0) == 1;
            if (!on && Periph.MouseSkipped == null) return;
            EdCaps("MOUSE", 18);
            EdText(on ? "GameBoost is controlling your mouse lighting. While it does, the mouse's DPI buttons don't work (Corsair mice hand them to software in this mode)." : Periph.MouseSkipped + " was found. Its lighting is left alone so the DPI buttons keep working.", Theme.Dim, 8.5f, false, 2);
            var b = new RgbPill(on ? "Stop controlling mouse lighting (DPI buttons work again)" : "Control mouse lighting (DPI buttons stop working)") { Margin = new Padding(0, 6, 0, 0) };
            b.Click += (o, e) => { Settings.Set("rgbMouseCtl", on ? 0 : 1); RgbConnect(true, false, true); };
            rgbEd.Controls.Add(b);
        }
        void RgbAllPreview(string k)
        {
            string prevAll = rgbLastAll; rgbLastAll = k; Settings.Set("rgbLastAll", k);
            if (rgbTempOn && k != "off") { rgbTempOn = false; Settings.Set("rgbTemp", 0); }
            if (rgbState == 3) RgbAll(k); else RgbRefreshEditor();
            if (k != prevAll) RgbRefreshEditor(); // the color rows and speed slider depend on the effect
            rgbModel.Invalidate(); RgbBuildChipsDots();
        }

        // 12 quick colors + custom; onPick gets the packed color
        void PaletteRow(uint current, Action<uint> onPick)
        {
            var f = EdFlow(); var sw = new List<ColorSwatch>();
            Action mark = () => { foreach (var s in sw) { s.Sel = Rgb.Pack(s.Col) == current; s.Invalidate(); } };
            foreach (var col in Palette)
            {
                var s = new ColorSwatch { Col = col, Size = new Size(36, 36), Margin = new Padding(0, 0, 2, 2) }; sw.Add(s);
                s.Click += (o, e) => { current = Rgb.Pack(s.Col); mark(); onPick(current); }; f.Controls.Add(s);
            }
            var cu = new ColorSwatch { Plus = true, Size = new Size(36, 36), Margin = new Padding(0, 0, 2, 2) };
            cu.Click += (o, e) => { var p = PickColor(Rgb.Unpack(current)); if (p == null) return; current = Rgb.Pack(p.Value); mark(); onPick(current); };
            f.Controls.Add(cu); mark();
        }

        // ---- one device ----
        void DeviceEditor(RgbDevice d)
        {
            EdText(d.Name, Theme.Fg, 14f, true, 0);
            EdText(d.TypeName + (d.Vendor.Length > 0 && d.Name.IndexOf(d.Vendor, StringComparison.OrdinalIgnoreCase) < 0 ? "  ·  " + d.Vendor : "") + "  ·  " + d.LedCount + " LED" + (d.LedCount == 1 ? "" : "s") + (d.Zones.Count > 1 ? " in " + d.Zones.Count + " zones" : ""), Theme.Dim, 9f, false, 4);
            var m = d.Mode != null ? d.Mode.Clone() : null;
            if (m == null || d.Modes.Count == 0) { EdText("This device reports no lighting modes.", Theme.Dim, 9.5f, false, 14); return; }

            EdCaps("EFFECT", 18);
            var cm = EdCombo(); foreach (var x in d.Modes) cm.Items.Add(x.Name); cm.SelectedIndex = Math.Max(0, Math.Min(d.Modes.Count - 1, d.ActiveMode));
            cm.SelectedIndexChanged += (o, e) =>
            {
                int idx = cm.SelectedIndex; if (idx == d.ActiveMode) return;
                var nm = d.Modes[idx].Clone();
                if (nm.ModeColors && nm.ColMax > 0 && (nm.Colors.Count == 0 || nm.Colors.All(x => x == 0))) FillModeColors(nm, rgbAllColor);
                uint[] leds = d.Colors.Length > 0 && d.Colors.All(x => x == 0) ? Enumerable.Repeat(rgbAllColor, d.LedCount).ToArray() : (uint[])d.Colors.Clone();
                if (rgbTempOn) { rgbTempOn = false; Settings.Set("rgbTemp", 0); }
                RgbRun(() => { rgbCli.UpdateMode(d, idx, nm); if (nm.PerLed && leds.Length > 0) rgbCli.UpdateLeds(d, leds); Ui(() => { RgbSaveDevice(d); RgbRebuildCard(d); }); });
            };
            if (m.HasDirection)
            {
                var opts = new List<KeyValuePair<uint, string>>();
                if (m.HasDirLR) { opts.Add(new KeyValuePair<uint, string>(0, "Left")); opts.Add(new KeyValuePair<uint, string>(1, "Right")); }
                if (m.HasDirUD) { opts.Add(new KeyValuePair<uint, string>(2, "Up")); opts.Add(new KeyValuePair<uint, string>(3, "Down")); }
                if (m.HasDirHV) { opts.Add(new KeyValuePair<uint, string>(4, "Horizontal")); opts.Add(new KeyValuePair<uint, string>(5, "Vertical")); }
                EdCaps("DIRECTION", 14); var cd = EdCombo(); foreach (var kv in opts) cd.Items.Add(kv.Value);
                int sel = opts.FindIndex(kv => kv.Key == m.Direction); cd.SelectedIndex = sel >= 0 ? sel : 0;
                cd.SelectedIndexChanged += (o, e) => { m.Direction = opts[cd.SelectedIndex].Key; DevPush(d, m, false); };
            }
            Action<string, uint, uint, uint, Action<uint>> slider = (title, lo, hi, cur, set) =>
            {
                EdCaps(title, 14); long span = (long)hi - lo;
                var s = EdSlider(0, 100, 5, span == 0 ? 100 : (int)Math.Round(((long)cur - lo) * 100.0 / span), "%");
                s.ValueChanged += (o, e) => { set((uint)(lo + span * s.Value / 100)); rgbModel.Invalidate(); Debounce("s" + d.Id + title, 200, () => DevPush(d, m, false)); };
            };
            if (m.HasSpeed && m.SpeedMin != m.SpeedMax) slider("SPEED", m.SpeedMin, m.SpeedMax, m.Speed, v => { m.Speed = v; d.Modes[d.ActiveMode].Speed = v; });
            if (m.HasBrightness && m.BrMin != m.BrMax) slider("BRIGHTNESS", m.BrMin, m.BrMax, m.Brightness, v => { m.Brightness = v; d.Modes[d.ActiveMode].Brightness = v; });

            // colors
            if (m.ModeColors && m.ColMax > 0 && m.ColorMode != 1)
            {
                bool random = m.ColorMode == 3;
                EdCaps(m.ColMax > 1 ? "EFFECT COLORS" : "COLOR", 16);
                int n = (int)Math.Max(1, Math.Max(m.ColMin, (uint)m.Colors.Count)); while (m.Colors.Count < n) m.Colors.Add(rgbAllColor);
                if (!random)
                {
                    PaletteRow(m.Colors[0], c => { m.Colors[0] = c; m.ColorMode = 2; DevPush(d, m, true); });
                    if (m.ColMax > 1)
                    {
                        var f = EdFlow(8);
                        for (int i = 0; i < m.Colors.Count; i++)
                        {
                            int k = i; var s = new ColorSwatch { Col = Rgb.Unpack(m.Colors[i]), Size = new Size(36, 36), Margin = new Padding(0, 0, 4, 0) };
                            s.Click += (o, e) => { var p = PickColor(s.Col); if (p == null) return; m.Colors[k] = Rgb.Pack(p.Value); m.ColorMode = 2; DevPush(d, m, true); };
                            f.Controls.Add(s);
                        }
                        if (m.Colors.Count < m.ColMax) { var add = new ColorSwatch { Plus = true, Size = new Size(36, 36) }; add.Click += (o, e) => { m.Colors.Add(rgbAllColor); DevPush(d, m, true); }; f.Controls.Add(add); }
                        if (m.Colors.Count > Math.Max(1, m.ColMin)) { var rm = new ModernButton("Remove last", 120, false, "") { Height = 32, Margin = new Padding(8, 2, 0, 0) }; rm.Click += (o, e) => { m.Colors.RemoveAt(m.Colors.Count - 1); DevPush(d, m, true); }; f.Controls.Add(rm); }
                    }
                }
                else EdText("Random colors", Theme.Dim);
                if (m.RandomColor) { var f2 = EdFlow(8); var rb = new ModernButton(random ? "Use my colors" : "Random colors", 150, false, "") { Height = 32, Margin = new Padding(0) }; rb.Click += (o, e) => { m.ColorMode = random ? 2u : 3u; DevPush(d, m, true); }; f2.Controls.Add(rb); }
            }
            if (m.PerLed && d.LedCount > 0)
            {
                EdCaps("COLOR  (whole device)", 16);
                PaletteRow(d.Colors.Length > 0 ? d.Colors[0] : rgbAllColor, c => { d.Colors = Enumerable.Repeat(c, d.LedCount).ToArray(); m.ColorMode = 1; DevPush(d, m, true); });
                var zones = d.Zones.Where(z => z.Count > 0).ToList();
                if (zones.Count > 1)
                {
                    EdCaps("EACH ZONE", 16); int start = 0;
                    foreach (var z in d.Zones)
                    {
                        int st = start, cnt = (int)z.Count; start += cnt; if (cnt == 0) continue;
                        var f = EdFlow(2);
                        var s = new ColorSwatch { Col = Rgb.Unpack(st < d.Colors.Length ? d.Colors[st] : 0), Size = new Size(34, 34), Margin = new Padding(0, 0, 8, 0) };
                        s.Click += (o, e) => { var p = PickColor(s.Col); if (p == null) return; uint v = Rgb.Pack(p.Value); var cols = (uint[])d.Colors.Clone(); for (int i = st; i < st + cnt && i < cols.Length; i++) cols[i] = v; d.Colors = cols; m.ColorMode = 1; DevPush(d, m, true); };
                        f.Controls.Add(s); f.Controls.Add(new Label { Text = z.Name + "  (" + cnt + ")", Font = Theme.F(9.5f), ForeColor = Theme.Fg, AutoSize = true, BackColor = Theme.Card, Margin = new Padding(0, 9, 0, 0) });
                    }
                }
            }

            // ARGB headers
            var rz = d.Zones.Select((z, i) => new { z, i }).Where(x => x.z.Resizable).ToList();
            bool adv = rgbAdvanced.Contains(d.Key);
            if (rz.Count > 0)
            {
                var af = EdFlow(20); var ab = new ModernButton(adv ? "Hide advanced" : "Advanced: LED count", 190, false, "") { Height = 30, Margin = new Padding(0) };
                ab.Click += (o, e) => { if (!rgbAdvanced.Remove(d.Key)) rgbAdvanced.Add(d.Key); RgbRefreshEditor(); }; af.Controls.Add(ab);
            }
            if (rz.Count > 0 && adv)
            {
                EdText("Only needed for per-LED effects. Count the LEDs plugged into this header (about 8 per fan). Static, breathing and the other effects work without it.", Theme.Dim, 8.5f, false, 6);
                foreach (var x in rz)
                {
                    EdText(x.z.Name, Theme.Fg, 9.5f, true, 10);
                    var f = EdFlow(4);
                    var nu = new NumericUpDown { Minimum = x.z.Min, Maximum = Math.Min(x.z.Max, 2000), Value = Math.Max(x.z.Min, Math.Min(Math.Min(x.z.Max, 2000), x.z.Count)), Width = 90, BackColor = Theme.Card2, ForeColor = Theme.Fg, BorderStyle = BorderStyle.FixedSingle, Font = Theme.F(11f), Margin = new Padding(0, 3, 8, 0) };
                    var ap = new ModernButton("Apply", 90, x.z.Count == 0, "") { Height = 32, Margin = new Padding(0) };
                    int zi = x.i;
                    ap.Click += (o, e) =>
                    {
                        int size = (int)nu.Value;
                        RgbRun(() =>
                        {
                            Settings.Set("gbled_user", 1); rgbCli.ResizeZone(d, zi, size); Thread.Sleep(300); var nd = rgbCli.Refresh(d); CopyDev(nd, d);
                            var mm = d.Mode; if (mm != null && mm.PerLed && d.LedCount > 0) rgbCli.UpdateLeds(d, Enumerable.Repeat(rgbAllColor, d.LedCount).ToArray());
                            Ui(() => { RgbSaveDevice(d); RgbRebuildCard(d); Notify(d.Zones[zi].Name + " set to " + size + " LEDs", Theme.Accent); });
                        });
                    };
                    f.Controls.Add(nu); f.Controls.Add(ap);
                    if (x.z.Count == 0) f.Controls.Add(new Label { Text = "not set", Font = Theme.F(8.5f), ForeColor = Theme.Warn, AutoSize = true, BackColor = Theme.Card, Margin = new Padding(8, 9, 0, 0) });
                }
            }

            // actions
            var act = EdFlow(22);
            if (m.CanSave)
            {
                var sv = new ModernButton("Save to device", 160, false, "") { Margin = new Padding(0, 0, 8, 0) };
                sv.Click += (o, e) => { int idx = d.ActiveMode; var mm = m.Clone(); RgbRun(() => { rgbCli.UpdateMode(d, idx, mm, true); Ui(() => Notify("Saved to " + d.Name + ": it keeps this lighting even without GameBoost", Theme.Accent)); }); };
                act.Controls.Add(sv);
            }
            var off = new ModernButton("Turn off", 110, false, "") { Margin = new Padding(0) };
            off.Click += (o, e) => RgbRun(() => { RgbOff(d); Ui(() => { RgbSaveDevice(d); RgbRebuildCard(d); }); });
            act.Controls.Add(off);
            if (m.CanSave) EdText("Save to device stores it in the device's own memory, so it shows even when GameBoost isn't running.", Theme.Dim, 8.5f, false, 8);
            string diag = rgbCli != null ? rgbCli.Diag(d) : "";
            if (diag.Length > 0)
            {
                EdCaps("DETAILS", 20);
                EdText("Zones: " + string.Join(", ", d.Zones.Select(z => z.Name + (z.Resizable ? " (" + z.Count + " LEDs)" : ""))), Theme.Dim, 8.5f);
                EdText(diag, diag.Contains("failed 0") ? Theme.Dim : Theme.Warn, 8.5f, false, 4);
                var cp = EdFlow(8); var cb = new ModernButton("Copy details", 140, false, "") { Height = 32, Margin = new Padding(0) };
                cb.Click += (o, e) => { try { Clipboard.SetText(d.Name + "\r\n" + string.Join(", ", d.Zones.Select(z => z.Name + ":" + z.Count)) + "\r\n" + rgbCli.Diag(d)); Notify("Copied", Theme.Accent); } catch { } };
                cp.Controls.Add(cb);
            }
        }

        void DevPush(RgbDevice d, RgbMode m, bool rebuild)
        {
            rgbAllResync = true;
            int idx = d.ActiveMode; var mm = m.Clone(); uint[] leds = (uint[])d.Colors.Clone();
            d.Modes[idx] = mm.Clone(); rgbModel.Invalidate();
            // RAM sticks are one kit: a change to one stick goes to its matching sticks too, so they never drift apart
            if (d.Type == 1 && Settings.GetInt("rgbRamLinked", 1) == 1)
                foreach (var o in rgbDevs.Where(x => x != d && x.Type == 1 && x.Vendor == d.Vendor).ToList())
                {
                    int oi = o.Modes.FindIndex(x => x.Name == mm.Name); if (oi < 0) continue;
                    var om = mm.Clone(); var ol = o.LedCount == leds.Length ? (uint[])leds.Clone() : Enumerable.Repeat(leds.Length > 0 ? leds[0] : 0u, o.LedCount).ToArray();
                    o.Colors = ol; o.Modes[oi] = om.Clone(); o.ActiveMode = oi; var oo = o;
                    RgbRun(() => { rgbCli.UpdateMode(oo, oi, om); if (om.PerLed && ol.Length > 0) rgbCli.UpdateLeds(oo, ol); Ui(() => RgbSaveDevice(oo)); });
                }
            RgbRun(() => { string c0 = rgbCli.Counts(d); rgbCli.UpdateMode(d, idx, mm); if (mm.PerLed && leds.Length > 0) rgbCli.UpdateLeds(d, leds); Log("RGB " + d.Name + ": " + mm.Name + " " + (mm.ModeColors && mm.Colors.Count > 0 ? Rgb.Hex(mm.Colors[0]) : leds.Length > 0 ? Rgb.Hex(leds[0]) : "") + " [" + c0 + "→" + rgbCli.Counts(d) + "]"); Ui(() => { RgbSaveDevice(d); if (rebuild) RgbRebuildCard(d); else RgbBuildChipsDots(); }); });
        }

        // ---------------- 3D model lighting ----------------
        string PartOf(RgbDevice d)
        {
            switch (d.Type) { case 0: return d.Zones.Any(z => (z.Resizable || z.Name.Contains("D_LED")) && z.Count > 0) ? "fans" : "mb"; case 1: return "ram"; case 2: return "gpu"; case 3: return "cooler"; case 4: return "strip"; case 5: return "keyboard"; case 6: return "mouse"; case 15: return "fans"; default: return null; }
        }
        static readonly Dictionary<string, string> PartNames = new Dictionary<string, string> { { "ram", "Memory (RAM)" }, { "gpu", "Graphics card" }, { "mb", "Motherboard" }, { "cooler", "CPU cooler" }, { "fans", "Case fans" }, { "strip", "LED strip" }, { "keyboard", "Keyboard" }, { "mouse", "Mouse" } };
        string PartLabel(string part)
        {
            string n; PartNames.TryGetValue(part, out n); n = n ?? part;
            if (rgbState != 3) return n + " (preview)";
            var d = DeviceForPart(part, 0);
            if (d != null) return n + ": " + d.Name;
            if (part == "fans" && rgbDevs.Any(x => x.Type == 0 && x.Zones.Any(z => z.Resizable && z.Count == 0))) return "Case fans: set the LED count of your motherboard's ARGB headers";
            return n + ": no RGB found for this part";
        }

        // Which device (and which LED range) lights a part of the model
        RgbDevice DeviceForPart(string part, int idx) { int s, c; return MapPart(part, idx, out s, out c); }
        RgbDevice MapPart(string part, int idx, out int start, out int count)
        {
            start = 0; count = 0; RgbDevice d = null;
            Func<int, RgbDevice> byType = t => rgbDevs.FirstOrDefault(x => x.Type == t);
            Func<RgbDevice, int, bool> zoneRange = (dv, zi) => { int s = 0; for (int i = 0; i < zi && i < dv.Zones.Count; i++) s += (int)dv.Zones[i].Count; if (zi >= dv.Zones.Count) return false; return SetRange(dv, s, (int)dv.Zones[zi].Count, ref d); };
            switch (part)
            {
                case "ram": { var rams = rgbDevs.Where(x => x.Type == 1).ToList(); if (rams.Count > 0) d = rams[idx % rams.Count]; break; }
                case "gpu": d = byType(2); break;
                case "cooler":
                    {
                        d = byType(3); if (d != null) break;
                        var mb = byType(0); if (mb == null) break; int s = 0;
                        for (int i = 0; i < mb.Zones.Count; i++) { var z = mb.Zones[i]; if (!z.Resizable && z.Count > 0 && z.Name.IndexOf("CPU", StringComparison.OrdinalIgnoreCase) >= 0) { start = s; count = (int)z.Count; return mb; } s += (int)z.Count; }
                        break;
                    }
                case "keyboard": d = byType(5); break;
                case "mouse": d = byType(6); break;
                case "mb":
                    {
                        var mb = byType(0); if (mb == null) break;
                        var fixedZ = mb.Zones.Select((z, i) => new { z, i }).Where(x => !x.z.Resizable && x.z.Count > 0 && x.z.Name.IndexOf("CPU", StringComparison.OrdinalIgnoreCase) < 0 && !x.z.Name.StartsWith("LED_C")).ToList();
                        if (fixedZ.Count == 0) { d = mb; break; }
                        var pick = fixedZ[Math.Min(idx, fixedZ.Count - 1)]; int s = 0; for (int i = 0; i < pick.i; i++) s += (int)mb.Zones[i].Count;
                        start = s; count = (int)pick.z.Count; return mb;
                    }
                case "fans":
                case "strip":
                    {
                        var hubs = rgbDevs.Where(x => x.Type == 15).ToList();
                        var hub = part == "fans" && hubs.Count > 0 ? hubs[hubs.Count > 1 && idx >= 3 ? 1 : 0] : (part == "strip" ? byType(4) : null);
                        if (hub != null) { d = hub; break; }
                        var mb = byType(0); if (mb == null) break;
                        var hz = mb.Zones.Select((z, i) => new { z, i }).Where(x => x.z.Resizable && x.z.Count > 0).ToList();
                        if (hz.Count == 0 && part == "fans")
                        {   // boards whose fan headers take one color per header (no per-LED control)
                            var dz = mb.Zones.Select((z, i) => new { z, i }).Where(x => x.z.Name.Contains("D_LED") && x.z.Count > 0).ToList();
                            if (dz.Count == 0) break;
                            var pick = dz[dz.Count >= 2 && idx >= 3 ? 1 : 0]; int s2 = 0; for (int i = 0; i < pick.i; i++) s2 += (int)mb.Zones[i].Count;
                            start = s2; count = (int)pick.z.Count; return mb;
                        }
                        if (hz.Count == 0) break;
                        if (part == "strip")
                        {
                            int s1 = 0; for (int i = 0; i < mb.Zones.Count; i++) { var z = mb.Zones[i]; if (!z.Resizable && z.Count > 0 && z.Name.StartsWith("LED_C") && z.Name.IndexOf("CPU", StringComparison.OrdinalIgnoreCase) < 0) { start = s1; count = (int)z.Count; return mb; } s1 += (int)z.Count; }
                        }
                        if (part == "strip") { if (hz.Count < 3) break; var zz = hz[2]; int s0 = 0; for (int i = 0; i < zz.i; i++) s0 += (int)mb.Zones[i].Count; start = s0; count = (int)zz.z.Count; return mb; }
                        // fans 0-2 front, 3-5 top/rear: header 1 drives the front, header 2 (if any) the rest
                        var zone = hz.Count >= 2 && idx >= 3 ? hz[1] : hz[0]; int group = hz.Count >= 2 && idx >= 3 ? idx - 3 : (hz.Count >= 2 ? idx : idx % 6);
                        int per = hz.Count >= 2 ? 3 : 6; int zs = 0; for (int i = 0; i < zone.i; i++) zs += (int)mb.Zones[i].Count;
                        int zc = (int)zone.z.Count, chunk = Math.Max(1, zc / per);
                        start = zs + Math.Min(zc - 1, group * chunk); count = Math.Max(1, Math.Min(chunk, zc - group * chunk)); if (zc < per) { start = zs; count = zc; }
                        return mb;
                    }
            }
            if (d != null) { start = 0; count = d.LedCount; }
            return d;
        }
        static bool SetRange(RgbDevice dv, int s, int c, ref RgbDevice d) { d = dv; return true; }

        static Color Hue(double h, float s = 1, float v = 1)
        {
            h = (h % 1 + 1) % 1 * 6; int i = (int)h; double f = h - i, p = v * (1 - s), q = v * (1 - s * f), t = v * (1 - s * (1 - f));
            double r, g, b; switch (i) { case 0: r = v; g = t; b = p; break; case 1: r = q; g = v; b = p; break; case 2: r = p; g = v; b = t; break; case 3: r = p; g = q; b = v; break; case 4: r = t; g = p; b = v; break; default: r = v; g = p; b = q; break; }
            return Color.FromArgb((int)(r * 255), (int)(g * 255), (int)(b * 255));
        }
        static Color Dim(Color c, double k) { k = Math.Max(0, Math.Min(1, k)); return Color.FromArgb((int)(c.R * k), (int)(c.G * k), (int)(c.B * k)); }
        static readonly Color OffColor = Color.FromArgb(26, 28, 33);

        // Simulates an effect by name, so the model moves like the real lights
        static Color Simulate(string name, Color baseCol, List<Color> palette, float t, double time, double speed01, bool perPos)
        {
            string n = name.ToLowerInvariant(); double rate = 0.25 + speed01 * 1.6;
            if (n == "off") return OffColor;
            if (n.Contains("rainbow") || n.Contains("spectrum") || n.Contains("cycle") || n.Contains("wave") || n.Contains("colour") || n.Contains("color shift") || n.Contains("prism"))
                return Hue(time * rate * 0.18 + (n.Contains("wave") || n.Contains("rainbow") ? t : 0));
            Color b = palette != null && palette.Count > 1 ? palette[(int)(time * rate * 0.5) % palette.Count] : baseCol;
            if (n.Contains("breath") || n.Contains("pulse") || n.Contains("fade")) return Dim(b, 0.08 + 0.92 * (0.5 - 0.5 * Math.Cos(time * rate * 2.2)));
            if (n.Contains("flash") || n.Contains("strobe") || n.Contains("blink")) return Math.Sin(time * rate * 9) > 0.5 ? b : OffColor;
            if (n.Contains("comet") || n.Contains("chase") || n.Contains("marquee") || n.Contains("running") || n.Contains("meteor") || n.Contains("scan"))
            { double ph = (time * rate * 0.45) % 1; double dd = Math.Abs(ph - t); dd = Math.Min(dd, 1 - dd); return Dim(b, Math.Max(0.06, 1 - dd * 6)); }
            if (n.Contains("star") || n.Contains("twinkle") || n.Contains("sparkle")) { double k = Math.Sin(t * 91 + time * rate * 3) * Math.Sin(t * 37 - time * rate * 2); return Dim(b, k > 0.55 ? 1 : 0.18); }
            return b;
        }

        Color? ModelLight(string part, int idx, float t, double time)
        {
            if (rgbState != 3)
            {   // preview: show the "All devices" choice
                if (rgbTempOn) return Rgb.Unpack(Rgb.Scale(TempColor(double.IsNaN(lastGpuT) ? 45 + 25 * (0.5 + 0.5 * Math.Sin(time * 0.4)) : lastGpuT, false), rgbAllBright));
                string fx = rgbLastAll == "breathing" ? "Breathing" : rgbLastAll == "rainbow" ? "Rainbow Wave" : rgbLastAll == "off" ? "Off" : "Static";
                return Dim(Simulate(fx, Rgb.Unpack(rgbAllColor), null, t, time, 0.5, true), rgbAllBright / 100.0);
            }
            int start, count; var d = MapPart(part, idx, out start, out count);
            if (d == null) return null;
            if (rgbTempOn && rgbTempLast != 0xFFFFFFFF) return Rgb.Unpack(rgbTempLast);
            var m = d.Mode; if (m == null) return OffColor;
            int led = count > 0 ? start + Math.Min(count - 1, (int)(t * count)) : -1;
            if (SoftFx.Is(m)) { var sc = SoftFx.At(m, Math.Max(0, led), Math.Max(1, d.LedCount), rgbFxClock.Elapsed.TotalSeconds); return sc.R + sc.G + sc.B < 12 ? OffColor : sc; }
            Color ledCol = led >= 0 && led < d.Colors.Length ? Rgb.Unpack(d.Colors[led]) : Rgb.Unpack(rgbAllColor);
            bool useLeds = m.ColorMode == 1 || (m.PerLed && !m.ModeColors);
            var pal = !useLeds && m.Colors.Count > 0 ? m.Colors.Select(Rgb.Unpack).ToList() : null;
            Color baseCol = useLeds ? ledCol : pal != null ? pal[0] : ledCol;
            if (m.ColorMode == 3) baseCol = Hue(t * 0.7 + time * 0.05);
            double sp = m.HasSpeed && m.SpeedMax != m.SpeedMin ? ((double)m.Speed - m.SpeedMin) / ((double)m.SpeedMax - m.SpeedMin) : 0.5;
            var c = Simulate(m.Name, baseCol, pal, t, time, Math.Max(0, Math.Min(1, sp)), true);
            if (m.HasBrightness && m.BrMax != m.BrMin) c = Dim(c, 0.15 + 0.85 * ((double)m.Brightness - m.BrMin) / ((double)m.BrMax - m.BrMin));
            if (c.R + c.G + c.B < 12) return OffColor;
            return c;
        }
    }
}
