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
        FlowLayoutPanel memFlow; bool memBuilt; MemTest memTest;

        Panel BuildMemory()
        {
            var page = NewPage(); memFlow = VFlow(); page.Controls.Add(memFlow);
            var wait = new Card { Height = 70 }; var wl = L("Reading your memory...", 11f, Theme.Fg, true); wl.Location = new Point(22, 22); wait.Controls.Add(wl); memFlow.Controls.Add(wait);
            return page;
        }

        void FillMemory()
        {
            if (hw == null || memFlow == null) return;
            if (memTest != null) return; // don't rebuild during a test
            memFlow.SuspendLayout();
            foreach (Control c in memFlow.Controls.Cast<Control>().ToList()) { memFlow.Controls.Remove(c); c.Dispose(); }
            var st = Memory.Sticks(); bool ddr5 = hw.RamType.Contains("DDR5");

            // ---- Kit ----
            var kit = new StackCard { Glow = Theme.Pink, Margin = new Padding(0, 0, 0, 12) };
            kit.AddRow(Wrap("YOUR MEMORY", 8f, Theme.Dim, true), 0);
            kit.AddRow(Wrap((hw.RamBytes / 1073741824.0).ToString("0") + " GB " + hw.RamType + "  ·  running at " + (hw.RamCfg > 0 ? hw.RamCfg + " MT/s" : "unknown speed") + (hw.RamRated > hw.RamCfg + 100 ? "  (rated " + hw.RamRated + ")" : ""), 16f, Theme.Fg, true), 4);
            string state = hw.RamCfg == 0 ? "Windows didn't report the running speed. Check Task Manager > Performance > Memory > Speed." : hw.IsLaptop ? "Laptop memory runs at a fixed speed set by the manufacturer." : hw.XmpLikelyOff ? "⚠  Your RAM is running at its slow default speed: its " + (hw.IsRyzen ? "EXPO" : "XMP") + " profile looks OFF. Turning it on is the easiest free FPS gain." : "✔  Running at a performance speed (" + (hw.IsRyzen ? "EXPO" : "XMP") + " looks on).";
            kit.AddRow(Wrap(state, 10f, hw.RamCfg == 0 ? Theme.Dim : hw.XmpLikelyOff && !hw.IsLaptop ? Theme.Warn : Theme.Accent), 8);
            if (st.Count == 1 && !hw.IsLaptop) kit.AddRow(Wrap("⚠  Single stick = single channel, half the bandwidth. A matching second stick helps more than any tuning.", 9.5f, Theme.Warn), 6);
            kit.AddRow(Wrap("STICKS", 8f, Theme.Dim, true), 14);
            foreach (var s in st) kit.AddRow(Wrap(s.Slot + "   ·   " + (s.Size / 1073741824.0).ToString("0") + " GB   ·   " + s.Maker + " " + s.Part + "   ·   rated " + s.Rated + " / running " + s.Running + " MT/s", 9.5f, Theme.Fg, false, 4), 6);
            memFlow.Controls.Add(kit);

            // ---- Live timings ----
            var tc = new StackCard { Glow = Theme.Blue, Margin = new Padding(0, 0, 0, 12) };
            tc.AddRow(Wrap("Live timings", 12.5f, Theme.Fg, true), 0);
            MemTimings t = hw.IsRyzen ? Memory.ReadTimings(ddr5) : null;
            if (t != null)
            {
                tc.AddRow(Wrap("Read directly from your CPU's memory controller (the same registers ZenTimings reads).", 9f, Theme.Dim), 6);
                var grid = new FlowLayoutPanel { BackColor = Theme.Card, Height = 140, WrapContents = true };
                Action<string, string, string> cell = (n, v, d) =>
                {
                    var p = new Panel { Size = new Size(150, 62), BackColor = Theme.Card2, Margin = new Padding(0, 0, 8, 8) };
                    p.Controls.Add(new Label { Text = n, Font = Theme.F(8f, true), ForeColor = Theme.Dim, AutoSize = true, Location = new Point(10, 8), BackColor = Theme.Card2 });
                    p.Controls.Add(new Label { Text = v, Font = Theme.F(15f, true), ForeColor = Theme.Fg, AutoSize = true, Location = new Point(8, 26), BackColor = Theme.Card2 });
                    new ToolTip().SetToolTip(p, d); grid.Controls.Add(p);
                };
                cell("tCL", t.CL.ToString(), "CAS latency"); cell("tRCD", t.RCDRD + (t.RCDWR != t.RCDRD ? "/" + t.RCDWR : ""), "RAS to CAS delay (read/write)"); cell("tRP", t.RP.ToString(), "Row precharge"); cell("tRAS", t.RAS.ToString(), "Row active time");
                cell("tRC", t.RC.ToString(), "Row cycle"); cell("tRFC", t.RFC.ToString(), "Refresh cycle"); cell("tRRDS / L", t.RRDS + " / " + t.RRDL, "Row-to-row delay short/long"); cell("tFAW", t.FAW.ToString(), "Four activate window");
                cell("tWR / tRTP", t.WR + " / " + t.RTP, "Write recovery / read to precharge"); cell("tCWL", t.CWL.ToString(), "CAS write latency"); cell("Command rate", t.Cmd2T ? "2T" : "1T", "Command rate"); cell("GearDown", t.GDM ? "On" : "Off", "Gear down mode");
                double ns = hw.RamCfg > 0 ? t.CL * 2000.0 / hw.RamCfg : 0;
                grid.Resize += (o, e) => grid.Height = (int)Math.Ceiling(grid.Controls.Count / (double)Math.Max(1, grid.Width / 158)) * 70;
                tc.AddRow(grid, 10);
                if (ns > 0) tc.AddRow(Wrap("First-word latency: " + ns.ToString("0.0") + " ns   (CL × 2000 ÷ speed; lower is snappier. Under ~10 ns is excellent for DDR5, ~9 ns for DDR4)", 9.5f, Theme.Accent), 6);
            }
            else if (hw.IsRyzen) tc.AddRow(Wrap(CpuTemp.Enabled ? "Couldn't read timings from this CPU's memory controller." : "Live timings use the same PawnIO driver as Accurate CPU temperature. Turn that on (Cooling page) to see your exact timings here.", 9.5f, Theme.Dim), 8);
            else tc.AddRow(Wrap("Live timing readout is available on AMD Ryzen. On Intel, XTU shows real-time timings (button below).", 9.5f, Theme.Dim), 8);
            memFlow.Controls.Add(tc);

            // ---- Presets ----
            if (!hw.IsLaptop)
            {
                var pc = new StackCard { Glow = Theme.Accent, Margin = new Padding(0, 0, 0, 12) };
                pc.AddRow(Wrap("Tuning presets for your system", 12.5f, Theme.Fg, true), 0);
                pc.AddRow(Wrap("Built for " + hw.CpuName + " with " + hw.RamType + ". Pick one, press 'Restart into BIOS', and enter the values shown. Then run the stability test below. If the PC doesn't boot, most boards revert after 3 tries; otherwise clear CMOS.", 9.5f, Theme.Dim), 6);
                foreach (var p in Memory.Presets(hw, st))
                {
                    Color col = p.Level == 0 ? Theme.Accent : p.Level == 1 ? Theme.Blue : Theme.Warn;
                    var box = new StackCard { BackColor = Theme.Card2, Glow = col, Pad = 16, Radius = 10 };
                    var nm = Wrap(p.Name + "   ·   " + p.Risk, 11f, col, true); box.AddRow(nm, 0);
                    box.AddRow(Wrap("Gain: " + p.Gain, 9.5f, Theme.Fg), 4);
                    foreach (var v in p.Values) box.AddRow(Wrap(v[0] + ":   " + v[1], 10f, Theme.Fg, false, 4), 5);
                    foreach (var n in p.Notes) box.AddRow(Wrap("• " + n, 9f, Theme.Dim, false, 4), 5);
                    foreach (Control x in box.Controls) x.BackColor = Theme.Card2;
                    pc.AddRow(box, 12);
                }
                pc.AddRow(Wrap("⚠  Daily voltage limits: DDR5 VDD/VDDQ 1.40 V (1.45 V max), DDR4 1.45 V, AM5 SoC 1.30 V. Unstable RAM can corrupt files silently, so always run the test below after a change.", 9f, Theme.Warn), 12);
                var row = new FlowLayoutPanel { Height = 44, BackColor = Theme.Card, WrapContents = false };
                var bBios = new ModernButton("Restart into BIOS", 200, true, "") { Margin = new Padding(0, 4, 10, 0) };
                bBios.Click += (o, e) =>
                {
                    if (MessageBox.Show(this, "Restart now and open the BIOS/UEFI setup?\n\nSave your work first. Tip: take a photo of the preset values on this page.", "GameBoost", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                    var err = Memory.RestartToBios(); if (err != null) Notify("Couldn't restart into BIOS: " + err + " (press Del/F2 during boot instead)", Theme.Warn);
                };
                row.Controls.Add(bBios);
                string tool = hw.IsRyzen ? Memory.RyzenMaster() : Memory.Xtu();
                var bTool = new ModernButton(tool != null ? (hw.IsRyzen ? "Open Ryzen Master" : "Open Intel XTU") : (hw.IsRyzen ? "Get Ryzen Master" : "Get Intel XTU"), 200, false, "") { Margin = new Padding(0, 4, 10, 0) };
                bTool.Click += (o, e) =>
                {
                    try { Process.Start(tool ?? (hw.IsRyzen ? "https://www.amd.com/en/products/software/ryzen-master.html" : "https://www.intel.com/content/www/us/en/download/17881/intel-extreme-tuning-utility-intel-xtu.html")); } catch { }
                };
                row.Controls.Add(bTool);
                pc.AddRow(row, 12);
                pc.AddRow(Wrap(hw.IsRyzen ? "Ryzen Master can apply memory profiles and timings from Windows (some changes need a restart). Enter the same preset values there." : "XTU can change memory settings from Windows on supported Z/B-series boards.", 8.5f, Theme.Dim), 4);
                pc.Resize += (o, e) => { foreach (var b in pc.Rows.OfType<StackCard>()) { b.Left = 22; b.Width = pc.Width - 44; b.Relayout(); } };
                memFlow.Controls.Add(pc);
            }

            // ---- Stability test ----
            var tst = new StackCard { Glow = Theme.Warn, Margin = new Padding(0, 0, 0, 12) };
            tst.AddRow(Wrap("Memory stability test", 12.5f, Theme.Fg, true), 0);
            tst.AddRow(Wrap("Fills most of your free RAM with test patterns on every CPU thread and checks every bit. Any error means the memory settings are unstable. Close games first.", 9.5f, Theme.Dim), 6);
            var trow = new FlowLayoutPanel { Height = 44, BackColor = Theme.Card, WrapContents = false };
            var bQuick = new ModernButton("Quick test (5 min)", 190, true, "") { Margin = new Padding(0, 4, 10, 0) };
            var bLong = new ModernButton("Thorough (30 min)", 190, false, "") { Margin = new Padding(0, 4, 10, 0) };
            var bStop = new ModernButton("Stop", 100) { Margin = new Padding(0, 4, 10, 0), Visible = false };
            trow.Controls.AddRange(new Control[] { bQuick, bLong, bStop }); tst.AddRow(trow, 12);
            var bar = new ProgressLine { Height = 10 }; var stl = Wrap("", 9.5f, Theme.Fg); tst.AddRow(bar, 10); tst.AddRow(stl, 6);
            tst.Resize += (o, e) => { bar.Left = 22; bar.Width = tst.Width - 44; };
            Action<int> start = secs =>
            {
                if (memTest != null) return;
                memTest = new MemTest(); var mt = memTest; bQuick.Enabled = bLong.Enabled = false; bStop.Visible = true; bar.Busy = true; bar.Set(0);
                stl.Text = "Allocating memory..."; stl.ForeColor = Theme.Fg; tst.Relayout();
                mt.Progress += (f, s) => { try { BeginInvoke((Action)(() => { bar.Set(f); stl.Text = s; stl.ForeColor = mt.Errors > 0 ? Color.FromArgb(255, 95, 95) : Theme.Fg; })); } catch { } };
                new Thread(() =>
                {
                    try { mt.Run(secs); } catch (Exception ex) { mt.Note = ex.Message; }
                    try
                    {
                        BeginInvoke((Action)(() =>
                        {
                            bar.Busy = false; bar.Set(1); bStop.Visible = false; bQuick.Enabled = bLong.Enabled = true;
                            string gb = (mt.BytesChecked / 1073741824.0).ToString("N0");
                            if (mt.Errors > 0) { stl.Text = "✖  UNSTABLE: " + mt.Errors + " errors after checking " + gb + " GB. Loosen timings, lower the speed, or go back to the rated profile."; stl.ForeColor = Color.FromArgb(255, 95, 95); Notify("Memory test found errors: settings are unstable", Color.FromArgb(255, 95, 95)); }
                            else if (mt.Stop) { stl.Text = "Stopped after " + gb + " GB checked with no errors (run longer to be sure)."; stl.ForeColor = Theme.Dim; }
                            else { stl.Text = "✔  PASSED: " + mt.Passes + " passes, " + gb + " GB checked, 0 errors" + (secs < 1000 ? ". For daily use, also run the 30-minute test." : "."); stl.ForeColor = Theme.Accent; Notify("Memory test passed", Theme.Accent); }
                            if (mt.Note.Length > 0) stl.Text += "  " + mt.Note;
                            memTest = null; tst.Relayout();
                        }));
                    }
                    catch { memTest = null; }
                }) { IsBackground = true }.Start();
            };
            bQuick.Click += (o, e) => start(300); bLong.Click += (o, e) => start(1800); bStop.Click += (o, e) => { if (memTest != null) memTest.Stop = true; };
            memFlow.Controls.Add(tst);

            memFlow.ResumeLayout();
            foreach (Control c in memFlow.Controls) { c.Width = memFlow.ClientSize.Width - 22; if (c is StackCard) ((StackCard)c).Relayout(); }
            memBuilt = true;
        }
    }
}
