using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace GameBoost
{
    // Up to 6 saved lighting setups. A profile holds every device's effect, colors and speed plus the "All devices" and
    // temperature-color choices. Stored in GameBoost's settings file.
    partial class MainForm
    {
        const int RgbProfiles = 6;
        static readonly string[] ProfGlobals = new[] { "rgbLastAll", "rgbAllColor", "rgbAllBright", "rgbAllSpeed", "rgbTemp", "rgbTempSrc" }.Concat(SoftFx.All.SelectMany(f => new[] { "rgbAllFx_" + f.Name + "_0", "rgbAllFx_" + f.Name + "_1" })).ToArray();

        static string ProfName(int i) { return Settings.Get("rgbprof" + i + "_name", null); }

        void RgbProfileSave(int i)
        {
            if (rgbDevs.Count == 0) { Notify("Scan your RGB first, then save a profile.", Theme.Warn); return; }
            string old = ProfName(i);
            string name = Microsoft.VisualBasic.Interaction.InputBox("Name this lighting profile:", "GameBoost: save RGB profile", old ?? ("Profile " + (i + 1))).Trim();
            if (name.Length == 0) return;
            if (name.Length > 24) name = name.Substring(0, 24);
            var sb = new StringBuilder();
            foreach (var d in rgbDevs.ToList()) { RgbSaveDevice(d); string v = Settings.Get(KeyOf(d), null); if (v != null) sb.Append(KeyOf(d)).Append('\t').Append(v).Append('\n'); }
            // write every "All devices" choice explicitly (from what's on screen now), so loading always restores the selection too
            Settings.Set("rgbLastAll", rgbLastAll); Settings.Set("rgbAllSpeed", rgbAllSpeed); Settings.Set("rgbAllBright", rgbAllBright); Settings.Set("rgbAllColor", Rgb.Hex(rgbAllColor));
            Settings.Set("rgbTemp", rgbTempOn ? 1 : 0); Settings.Set("rgbTempSrc", rgbTempSrc);
            foreach (var f in SoftFx.All) for (int c = 0; c < f.Colors; c++) Settings.Set("rgbAllFx_" + f.Name + "_" + c, Rgb.Hex(AllFxColor(f.Name, c)));
            foreach (var k in ProfGlobals) { string v = Settings.Get(k, null); if (v != null) sb.Append(k).Append('\t').Append(v).Append('\n'); }
            Settings.Set("rgbprof" + i, Convert.ToBase64String(Encoding.UTF8.GetBytes(sb.ToString())));
            Settings.Set("rgbprof" + i + "_name", name.Replace("\r", "").Replace("\n", ""));
            Settings.Set("rgbprofActive", i);
            Notify("Saved lighting profile \"" + name + "\".", Theme.Accent);
            RgbRefreshEditor();
        }

        void RgbProfileLoad(int i)
        {
            string data = Settings.Get("rgbprof" + i, null), name = ProfName(i);
            if (string.IsNullOrEmpty(data)) { RgbProfileSave(i); return; }
            Dictionary<string, string> kv;
            try { kv = Encoding.UTF8.GetString(Convert.FromBase64String(data)).Split('\n').Where(l => l.Contains('\t')).ToDictionary(l => l.Substring(0, l.IndexOf('\t')), l => l.Substring(l.IndexOf('\t') + 1)); }
            catch { Notify("That profile couldn't be read.", Theme.Warn); return; }
            foreach (var p in kv)
            {
                string v = p.Value;
                if (p.Key.StartsWith("rgbdev_")) { var cur = Settings.Get(p.Key, null); var a = v.Split('|'); var b = cur != null ? cur.Split('|') : null; if (a.Length >= 8 && b != null && b.Length >= 8) { a[7] = b[7]; v = string.Join("|", a); } } // keep today's LED counts
                Settings.Set(p.Key, v);
            }
            if (!kv.ContainsKey("rgbLastAll"))
            {   // older profile: work out the shared effect from the devices' saved modes
                var names = rgbDevs.Select(d => { var v = Settings.Get(KeyOf(d), ""); int a = v.IndexOf('|'); return a > 0 ? v.Substring(0, a) : ""; }).Where(x => x.Length > 0).Distinct().ToList();
                if (names.Count == 1) Settings.Set("rgbLastAll", SoftFx.All.Any(x => x.Name == names[0]) ? "fx:" + names[0] : names[0] == "Off" ? "off" : names[0] == "Breathing" ? "breathing" : "static");
            }
            rgbAllColor = Rgb.FromHex(Settings.Get("rgbAllColor", "0050FF")); rgbAllBright = Math.Max(5, Math.Min(100, Settings.GetInt("rgbAllBright", 100)));
            rgbTempOn = Settings.GetInt("rgbTemp", 0) == 1; rgbTempSrc = Settings.GetInt("rgbTempSrc", 0) == 1 ? 1 : 0; rgbLastAll = Settings.Get("rgbLastAll", "static");
            rgbTempLast = 0xFFFFFFFF; rgbTempReady.Clear(); rgbAllSpeed = Math.Max(0, Math.Min(100, Settings.GetInt("rgbAllSpeed", 50)));
            Settings.Set("rgbprofActive", i); rgbAllResync = true;
            if (rgbState == 3)
                RgbRun(() =>
                {
                    foreach (var d in rgbDevs.ToList())
                    {
                        try
                        {
                            string saved; kv.TryGetValue(KeyOf(d), out saved); string allFx = Settings.Get("rgbLastAll", "");
                            // older saves could catch a running pattern mid-frame as "Custom": use the profile's pattern for those
                            bool stale = saved != null && (saved.StartsWith("Custom") || saved.StartsWith("Direct")) && allFx.StartsWith("fx:") && d.Modes.Any(x => x.Name == allFx.Substring(3));
                            if (saved != null && !stale) RgbRestoreDevice(d, false); /* LED counts belong to the hardware, not the profile */
                            else
                            {   // device not in this profile (e.g. saved before it was detected): give it the profile's All devices effect
                                string all = Settings.Get("rgbLastAll", "static"); int br = rgbAllBright;
                                if (all.StartsWith("fx:")) RgbFx(d, all.Substring(3), AllFxColor(all.Substring(3), 0), br, rgbAllSpeed);
                                else if (all == "off") RgbOff(d); else if (all == "breathing") RgbEffect(d, rgbAllColor, br, "Breathing", "Breath", "Pulse"); else RgbSolid(d, rgbAllColor, br, true);
                                Ui(() => RgbSaveDevice(d));
                            }
                        }
                        catch { }
                    }
                    if (rgbTempOn) RgbTempTick();
                    Ui(() => { RgbBuildDevices(); RgbRefreshEditor(); if (rgbModel != null) rgbModel.Invalidate(); });
                });
            else RgbRefreshEditor();
            Notify("Loaded lighting profile \"" + name + "\".", Theme.Accent);
        }

        void RgbProfileDelete(int i)
        {
            string name = ProfName(i); if (name == null) return;
            if (MessageBox.Show(this, "Delete the lighting profile \"" + name + "\"?", "GameBoost RGB", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            Settings.Set("rgbprof" + i, ""); Settings.Set("rgbprof" + i + "_name", "");
            if (Settings.GetInt("rgbprofActive", -1) == i) Settings.Set("rgbprofActive", -1);
            RgbRefreshEditor();
        }

        void ProfilesSection()
        {
            EdCaps("PROFILES", 18);
            EdText("Click a profile to load it. Use Save to store your current lighting in that slot (right-click a profile to delete it).", Theme.Dim, 8.5f, false, 2);
            var grid = EdFlow(8); int active = Settings.GetInt("rgbprofActive", -1); int w = (EdW - 10) / 2;
            for (int i = 0; i < RgbProfiles; i++)
            {
                int slot = i; string name = ProfName(i); if (string.IsNullOrEmpty(name)) name = null;
                var tile = new Panel { Width = w, Height = 64, BackColor = Theme.Card, Margin = new Padding(0, 0, i % 2 == 0 ? 8 : 0, 8), Cursor = Cursors.Hand };
                bool on = name != null && active == i;
                tile.Paint += (o, e) =>
                {
                    var g = e.Graphics; g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    var r = new Rectangle(0, 0, tile.Width - 1, tile.Height - 1);
                    using (var path = Theme.RR(r, 10)) using (var b = new SolidBrush(on ? Color.FromArgb(40, Theme.Accent) : Theme.Card2)) using (var p = new Pen(on ? Theme.Accent : Theme.Line)) { g.FillPath(b, path); g.DrawPath(p, path); }
                };
                var nl = new Label { Text = name ?? ("Empty slot " + (i + 1)), Font = Theme.F(10f, true), ForeColor = name != null ? Theme.Fg : Theme.Dim, AutoSize = false, Size = new Size(w - 20, 20), Location = new Point(10, 7), BackColor = Color.Transparent, UseMnemonic = false, AutoEllipsis = true };
                var sl = new Label { Text = name == null ? "Not saved yet" : on ? "In use" : "Click to load", Font = Theme.F(8.5f), ForeColor = on ? Theme.Accent : Theme.Dim, AutoSize = true, Location = new Point(10, 38), BackColor = Color.Transparent };
                var save = new RgbPill("Save") { Height = 26, Location = new Point(w - 72, 32) }; save.Fit(); save.Left = w - save.Width - 8;
                save.Click += (o, e) => RgbProfileSave(slot);
                tile.Controls.Add(nl); tile.Controls.Add(sl); tile.Controls.Add(save);
                EventHandler load = (o, e) => { if (name != null) RgbProfileLoad(slot); else RgbProfileSave(slot); };
                MouseEventHandler right = (o, e) => { if (e.Button == MouseButtons.Right) RgbProfileDelete(slot); };
                foreach (Control c in new Control[] { tile, nl, sl }) { c.Click += load; c.MouseUp += right; }
                grid.Controls.Add(tile);
            }
        }
    }
}
