using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace GameBoost
{
    // Fan curve graph: temperature (x) vs fan speed (y) with draggable points
    class CurveEditor : Control
    {
        public int[][] Points = { new[] { 40, 30 }, new[] { 55, 45 }, new[] { 65, 60 }, new[] { 75, 80 }, new[] { 85, 100 } };
        public int StopBelow = 0, MinPct = 30, TMin = 20, TMax = 100, Limit = 90; public Color Col = Theme.Accent;
        public double LiveTemp = double.NaN; public int LiveLevel = -1; public string TempLabel = "GPU temperature";
        public event EventHandler CurveChanged; public bool ReadOnly; public string Message;
        int drag = -1, hot = -1;
        const int PL = 46, PR = 16, PT = 14, PB = 34;

        public CurveEditor() { SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true); Height = 230; Cursor = Cursors.Cross; }

        public static string Serialize(int[][] p) { return string.Join(",", p.Select(x => x[0] + ":" + x[1])); }
        public static int[][] Parse(string s, int[][] def)
        {
            try { var p = s.Split(',').Select(x => x.Split(':').Select(int.Parse).ToArray()).ToArray(); return p.Length >= 2 && p.All(x => x.Length == 2) ? p : def; } catch { return def; }
        }
        public void SetPoints(int[][] p) { Points = p.Select(x => new[] { x[0], x[1] }).ToArray(); Invalidate(); }

        RectangleF Plot { get { return new RectangleF(PL, PT, Width - PL - PR, Height - PT - PB); } }
        PointF ToScreen(double t, double p) { var r = Plot; return new PointF((float)(r.X + (t - TMin) / (TMax - TMin) * r.Width), (float)(r.Bottom - p / 100.0 * r.Height)); }
        void FromScreen(Point s, out int t, out int p) { var r = Plot; t = (int)Math.Round(TMin + (s.X - r.X) / r.Width * (TMax - TMin)); p = (int)Math.Round((r.Bottom - s.Y) / r.Height * 100); }

        int Hit(Point m) { for (int i = 0; i < Points.Length; i++) { var s = ToScreen(Points[i][0], Math.Max(MinPct, Points[i][1])); if (Math.Abs(s.X - m.X) <= 10 && Math.Abs(s.Y - m.Y) <= 10) return i; } return -1; }

        protected override void OnMouseDown(MouseEventArgs e) { if (ReadOnly || Message != null) return; drag = Hit(e.Location); if (drag >= 0) Capture = true; base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { if (drag >= 0 && CurveChanged != null) CurveChanged(this, EventArgs.Empty); drag = -1; Capture = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnMouseLeave(EventArgs e) { hot = -1; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (drag >= 0)
            {
                int t, p; FromScreen(e.Location, out t, out p);
                int lo = drag > 0 ? Points[drag - 1][0] + 2 : TMin, hi = drag < Points.Length - 1 ? Points[drag + 1][0] - 2 : TMax;
                int plo = drag > 0 ? Points[drag - 1][1] : MinPct, phi = drag < Points.Length - 1 ? Points[drag + 1][1] : 100;
                Points[drag][0] = Math.Max(lo, Math.Min(hi, t)); Points[drag][1] = Math.Max(Math.Max(MinPct, plo), Math.Min(phi, p));
                Invalidate();
            }
            else if (!ReadOnly && Message == null) { int h = Hit(e.Location); if (h != hot) { hot = h; Cursor = h >= 0 ? Cursors.Hand : Cursors.Cross; Invalidate(); } }
            base.OnMouseMove(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.Clear(Parent != null ? Parent.BackColor : Theme.Card); Theme.Hq(g); var r = Plot;
            using (var b = new SolidBrush(Theme.Bg)) g.FillRectangle(b, r);
            // unsafe zones
            var minY = ToScreen(0, MinPct).Y; using (var b = new SolidBrush(Color.FromArgb(28, 255, 95, 95))) g.FillRectangle(b, r.X, minY, r.Width, r.Bottom - minY);
            if (StopBelow > TMin) { var sx = ToScreen(StopBelow, 0).X; using (var b = new SolidBrush(Color.FromArgb(40, 120, 160, 255))) g.FillRectangle(b, r.X, r.Y, sx - r.X, r.Height); using (var f = Theme.F(7.5f, true)) using (var b = new SolidBrush(Theme.Dim)) g.DrawString("fans may stop", f, b, r.X + 6, r.Bottom - 18); }
            var limX = ToScreen(Limit, 0).X; if (limX < r.Right) using (var b = new SolidBrush(Color.FromArgb(32, Theme.Warn))) g.FillRectangle(b, limX, r.Y, r.Right - limX, r.Height);
            // grid notches
            using (var pen = new Pen(Theme.Line) { DashStyle = DashStyle.Dot }) using (var f = Theme.F(7.5f)) using (var b = new SolidBrush(Theme.Dim))
            {
                for (int p = 0; p <= 100; p += 10) { var y = ToScreen(0, p).Y; g.DrawLine(pen, r.X, y, r.Right, y); if (p % 20 == 0) g.DrawString(p + "%", f, b, 4, y - 7); }
                for (int t = TMin; t <= TMax; t += 10) { var x = ToScreen(t, 0).X; g.DrawLine(pen, x, r.Y, x, r.Bottom); g.DrawString(t + "°", f, b, x - 8, r.Bottom + 4); }
                g.DrawString(TempLabel + " (°C)  →", f, b, r.X + r.Width / 2 - 60, r.Bottom + 18);
            }
            if (Message != null)
            {
                using (var b = new SolidBrush(Color.FromArgb(150, Theme.Bg))) g.FillRectangle(b, r);
                using (var f = Theme.F(10f, true)) using (var b = new SolidBrush(Theme.Dim)) g.DrawString(Message, f, b, r, new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center });
                return;
            }
            var col0 = Col; if (ReadOnly) Col = Theme.Mix(Col, Theme.Dim, .35f);
            // curve
            var pts = new List<PointF> { ToScreen(TMin, Math.Max(MinPct, Points[0][1])) }; pts.AddRange(Points.Select(p => ToScreen(p[0], Math.Max(MinPct, p[1])))); pts.Add(ToScreen(TMax, 100));
            var fill = pts.Concat(new[] { new PointF(r.Right, r.Bottom), new PointF(r.X, r.Bottom) }).ToArray();
            using (var b = new LinearGradientBrush(r, Color.FromArgb(70, Col), Color.FromArgb(5, Col), 90f)) g.FillPolygon(b, fill);
            using (var pen = new Pen(Col, 2.2f)) g.DrawLines(pen, pts.ToArray());
            // live marker
            if (!double.IsNaN(LiveTemp) && LiveTemp >= TMin && LiveTemp <= TMax)
            {
                var x = ToScreen(LiveTemp, 0).X; using (var pen = new Pen(Color.FromArgb(160, Color.White)) { DashStyle = DashStyle.Dash }) g.DrawLine(pen, x, r.Y, x, r.Bottom);
                if (LiveLevel >= 0) { var lp = ToScreen(LiveTemp, LiveLevel); using (var b = new SolidBrush(Color.White)) g.FillEllipse(b, lp.X - 5, lp.Y - 5, 10, 10); }
                using (var f = Theme.F(8f, true)) using (var b = new SolidBrush(Color.White)) g.DrawString("now " + LiveTemp.ToString("0") + "°" + (LiveLevel >= 0 ? " → " + LiveLevel + "%" : ""), f, b, Math.Min(x + 4, r.Right - 90), r.Y + 2);
            }
            if (ReadOnly)
            {
                using (var f = Theme.F(8f, true)) using (var b = new SolidBrush(Theme.Dim)) g.DrawString("PREVIEW  ·  switch to Custom to edit", f, b, r.X + 6, r.Y + 4);
                foreach (var pt in Points) { var s0 = ToScreen(pt[0], pt[1]); using (var b = new SolidBrush(Col)) g.FillEllipse(b, s0.X - 3, s0.Y - 3, 6, 6); }
                Col = col0; return;
            }
            // points
            for (int i = 0; i < Points.Length; i++)
            {
                var s = ToScreen(Points[i][0], Math.Max(MinPct, Points[i][1])); float rad = i == drag ? 9 : i == hot ? 8 : 6;
                using (var b = new SolidBrush(Color.FromArgb(60, Col))) g.FillEllipse(b, s.X - rad - 4, s.Y - rad - 4, (rad + 4) * 2, (rad + 4) * 2);
                using (var b = new SolidBrush(Color.White)) g.FillEllipse(b, s.X - rad, s.Y - rad, rad * 2, rad * 2);
                using (var pen = new Pen(Col, 2)) g.DrawEllipse(pen, s.X - rad, s.Y - rad, rad * 2, rad * 2);
                if (i == drag || i == hot)
                {
                    string lbl = Points[i][0] + "°C → " + Math.Max(MinPct, Points[i][1]) + "%";
                    using (var f = Theme.F(8.5f, true)) { var sz = g.MeasureString(lbl, f); float lx = Math.Max(r.X, Math.Min(r.Right - sz.Width - 8, s.X - sz.Width / 2)); float ly = s.Y - 34 < r.Y ? s.Y + 14 : s.Y - 32;
                        using (var p = Theme.RR(new RectangleF(lx, ly, sz.Width + 8, 20), 6)) using (var b = new SolidBrush(Theme.Card2)) g.FillPath(b, p);
                        using (var b = new SolidBrush(Theme.Fg)) g.DrawString(lbl, f, b, lx + 4, ly + 2); }
                }
            }
        }
    }
}
