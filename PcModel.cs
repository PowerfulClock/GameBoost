using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace GameBoost
{
    // A typical tempered-glass gaming PC drawn in real 3D (perspective projection, depth-sorted faces),
    // lit live by the RGB settings. Drag to rotate, click a part to edit the device that lights it.
    class PcModel : Control
    {
        public float Yaw = 0.55f, Pitch = 0.30f;
        // part, element index, position along the element (0..1), time (s) -> color, or null when nothing lights that part
        public Func<string, int, float, double, Color?> Light;
        public Func<string, string> PartLabel;
        public event Action<string> PartClicked;
        public string Selected; public bool Animating = true; public string Banner;
        string hover; readonly Stopwatch clock = Stopwatch.StartNew(); readonly Timer timer;
        readonly List<KeyValuePair<string, GraphicsPath>> hits = new List<KeyValuePair<string, GraphicsPath>>();
        Point dragFrom; bool dragging, dragged; float yaw0, pitch0;

        public PcModel()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Bg; Cursor = Cursors.Hand;
            timer = new Timer { Interval = 33 }; // ~30 fps, and only while the model is actually on screen
            timer.Tick += (s, e) => { if (!OnScreen()) { Sync(); return; } if (Animating || dragging) Invalidate(); };
        }
        Form hooked;
        bool OnScreen() { var f = FindForm(); return Visible && IsHandleCreated && f != null && f.Visible && f.WindowState != FormWindowState.Minimized; }
        // Start/stop the animation timer whenever the page, window or tray state changes; nothing runs while hidden
        void Sync()
        {
            var f = FindForm();
            if (f != hooked) { if (hooked != null) { hooked.Resize -= FormChanged; hooked.VisibleChanged -= FormChanged; hooked.FormClosing -= FormClosingStop; } hooked = f; if (f != null) { f.Resize += FormChanged; f.VisibleChanged += FormChanged; f.FormClosing += FormClosingStop; } }
            bool on = OnScreen();
            if (on && !timer.Enabled) { clock.Start(); timer.Start(); Invalidate(); }
            else if (!on && timer.Enabled) { timer.Stop(); clock.Stop(); foreach (var h in hits) h.Value.Dispose(); hits.Clear(); items = null; glows = null; lit = null; }
        }
        void FormChanged(object s, EventArgs e) { Sync(); }
        void FormClosingStop(object s, FormClosingEventArgs e) { timer.Stop(); clock.Stop(); Anim.Delay(50, Sync); }
        protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); Sync(); }
        protected override void OnParentChanged(EventArgs e) { base.OnParentChanged(e); Sync(); }
        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Sync(); }
        void Unused()
        {
        }
        protected override void Dispose(bool d) { if (d) { timer.Dispose(); foreach (var h in hits) h.Value.Dispose(); } base.Dispose(d); }

        // ---------- 3D ----------
        struct V { public float X, Y, Z; public V(float x, float y, float z) { X = x; Y = y; Z = z; } public static V operator +(V a, V b) { return new V(a.X + b.X, a.Y + b.Y, a.Z + b.Z); } public static V operator *(V a, float k) { return new V(a.X * k, a.Y * k, a.Z * k); } }
        const float CX = 22.5f, CY = 22f, CZ = 11f;
        float cy_, sy_, cp_, sp_, scale = 8, ox, oy;
        V View(V p)
        {
            float x = p.X - CX, y = p.Y - CY, z = p.Z - CZ;
            float rx = x * cy_ + z * sy_, rz = -x * sy_ + z * cy_;
            float ry = y * cp_ - rz * sp_, rz2 = y * sp_ + rz * cp_;
            return new V(rx, ry, rz2);
        }
        PointF Scr(V v) { const float D = 140; float s = D / (D - v.Z); return new PointF(ox + v.X * s * scale, oy - v.Y * s * scale); }
        PointF P(V p) { return Scr(View(p)); }
        float Depth(V p) { return View(p).Z; }
        bool Facing(V n) { var a = View(new V(CX, CY, CZ)); var b = View(new V(CX + n.X, CY + n.Y, CZ + n.Z)); return b.Z - a.Z > 0.02f; }

        class Item { public float Depth; public Action<Graphics> Draw; }
        List<Item> items; List<Tuple<PointF, float, Color>> glows; List<Color> lit;
        void Add(float depth, Action<Graphics> a) { items.Add(new Item { Depth = depth, Draw = a }); }
        void Hit(string part, PointF[] poly) { if (part == null || poly.Length < 3) return; var gp = new GraphicsPath(); gp.AddPolygon(poly); hits.Add(new KeyValuePair<string, GraphicsPath>(part, gp)); }

        Color? L(string part, int i, float t, double time) { try { return Light != null ? Light(part, i, t, time) : null; } catch { return null; } }
        void Glow(PointF at, float r, Color c) { if (Math.Max(c.R, Math.Max(c.G, c.B)) < 45) return; glows.Add(Tuple.Create(at, r, c)); lit.Add(c); }

        static Color Shade(Color c, float k) { k = Math.Max(0, k); return Color.FromArgb(c.A, Math.Min(255, (int)(c.R * k)), Math.Min(255, (int)(c.G * k)), Math.Min(255, (int)(c.B * k))); }

        // Flat quad with outward normal n
        void Quad(V a, V b, V c, V d, V n, Color fill, string part = null, Color? edge = null, bool cull = true, int alpha = 255)
        {
            if (cull && !Facing(n)) return;
            var pts = new[] { P(a), P(b), P(c), P(d) }; float dep = (Depth(a) + Depth(b) + Depth(c) + Depth(d)) / 4;
            // simple lighting: faces turned to the camera are brighter
            var vn = View(new V(CX + n.X, CY + n.Y, CZ + n.Z)); var v0 = View(new V(CX, CY, CZ)); float lum = 0.75f + 0.35f * Math.Max(0, Math.Min(1, (vn.Z - v0.Z) + (vn.Y - v0.Y) * 0.3f));
            Color f = Color.FromArgb(alpha, Shade(fill, lum));
            Add(dep, g => { using (var b = new SolidBrush(f)) g.FillPolygon(b, pts); if (edge != null) using (var pen = new Pen(edge.Value, 1f)) g.DrawPolygon(pen, pts); });
            Hit(part, pts);
        }
        // Axis-aligned box
        void Box(V lo, V hi, Color c, string part = null, Color? edge = null)
        {
            V a = lo, b = hi;
            Quad(new V(a.X, b.Y, a.Z), new V(b.X, b.Y, a.Z), new V(b.X, b.Y, b.Z), new V(a.X, b.Y, b.Z), new V(0, 1, 0), c, part, edge);   // top
            Quad(new V(a.X, a.Y, b.Z), new V(b.X, a.Y, b.Z), new V(b.X, b.Y, b.Z), new V(a.X, b.Y, b.Z), new V(0, 0, 1), c, part, edge);   // +z
            Quad(new V(a.X, a.Y, a.Z), new V(a.X, a.Y, b.Z), new V(a.X, b.Y, b.Z), new V(a.X, b.Y, a.Z), new V(-1, 0, 0), c, part, edge);  // -x
            Quad(new V(b.X, a.Y, a.Z), new V(b.X, b.Y, a.Z), new V(b.X, b.Y, b.Z), new V(b.X, a.Y, b.Z), new V(1, 0, 0), c, part, edge);   // +x
            Quad(new V(a.X, a.Y, a.Z), new V(b.X, a.Y, a.Z), new V(b.X, b.Y, a.Z), new V(a.X, b.Y, a.Z), new V(0, 0, -1), c, part, edge);  // -z
        }

        // RGB fan in a plane (u, v span the plane, n faces outward toward where it blows / is seen from)
        void Fan(string part, int idx, V c, V u, V v, V n, float r, double time)
        {
            bool vis = Facing(n);
            float dep = Depth(c) + (vis ? 0.05f : -0.05f);
            var frame = new[] { P(c + u * -r + v * -r), P(c + u * r + v * -r), P(c + u * r + v * r), P(c + u * -r + v * r) };
            const int N = 18; var ring = new PointF[N]; var cols = new Color[N]; bool any = false;
            for (int i = 0; i < N; i++)
            {
                double a = i * Math.PI * 2 / N; ring[i] = P(c + u * (float)(Math.Cos(a) * r * 0.86) + v * (float)(Math.Sin(a) * r * 0.86));
                var col = L(part, idx, i / (float)N, time); if (col != null) any = true; cols[i] = col ?? Color.FromArgb(40, 44, 52);
            }
            var hub = new PointF[12]; for (int i = 0; i < 12; i++) { double a = i * Math.PI / 6; hub[i] = P(c + u * (float)(Math.Cos(a) * r * 0.28) + v * (float)(Math.Sin(a) * r * 0.28)); }
            float spin = (float)(time * (any ? 5.5 : 1.5));
            var blades = new List<PointF[]>();
            for (int b = 0; b < 7; b++)
            {
                double a0 = spin + b * Math.PI * 2 / 7;
                var bl = new List<PointF>();
                for (int k = 0; k <= 4; k++) { double a = a0 + k * 0.13, rr = r * (0.28 + 0.52 * k / 4); bl.Add(P(c + u * (float)(Math.Cos(a) * rr) + v * (float)(Math.Sin(a) * rr))); }
                for (int k = 4; k >= 0; k--) { double a = a0 + 0.42 + k * 0.1, rr = r * (0.28 + 0.52 * k / 4); bl.Add(P(c + u * (float)(Math.Cos(a) * rr) + v * (float)(Math.Sin(a) * rr))); }
                blades.Add(bl.ToArray());
            }
            Color avg = any ? Avg(cols) : Color.Empty;
            Add(dep, g =>
            {
                using (var b = new SolidBrush(Color.FromArgb(235, 22, 24, 29))) g.FillPolygon(b, frame);
                using (var pen = new Pen(Color.FromArgb(60, 66, 78), 1f)) g.DrawPolygon(pen, frame);
                // light ring: thick colored segments plus a soft inner wash
                float w = Math.Max(2f, Dist(ring[0], ring[N / 2]) * 0.09f);
                if (any) using (var gp = new GraphicsPath()) { gp.AddPolygon(ring); using (var b = new SolidBrush(Color.FromArgb(60, avg))) g.FillPath(b, gp); }
                for (int i = 0; i < N; i++) using (var pen = new Pen(cols[i], w) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawLine(pen, ring[i], ring[(i + 1) % N]);
                foreach (var bl in blades) using (var b = new SolidBrush(Color.FromArgb(any ? 150 : 210, 30, 33, 40))) g.FillPolygon(b, bl);
                using (var b = new SolidBrush(any ? Color.FromArgb(255, Mix(avg, Color.White, 0.25f)) : Color.FromArgb(48, 52, 60))) g.FillPolygon(b, hub);
            });
            Hit(part, frame);
            if (any) Glow(P(c), r * scale * 1.5f, avg);
        }
        static float Dist(PointF a, PointF b) { return (float)Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y)); }
        static Color Avg(IEnumerable<Color> cs) { int r = 0, g = 0, b = 0, n = 0; foreach (var c in cs) { r += c.R; g += c.G; b += c.B; n++; } return n == 0 ? Color.Black : Color.FromArgb(r / n, g / n, b / n); }
        static Color Mix(Color a, Color b, float t) { return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t)); }

        // Lit strip along a line, split into segments so effects can travel along it
        void Strip(string part, int idx, V a, V b, V across, int segs, double time, float glowR)
        {
            for (int s = 0; s < segs; s++)
            {
                float t0 = s / (float)segs, t1 = (s + 1) / (float)segs;
                V p0 = a + (b + a * -1) * t0, p1 = a + (b + a * -1) * t1;
                var col = L(part, idx, (t0 + t1) / 2, time);
                var pts = new[] { P(p0), P(p1), P(p1 + across), P(p0 + across) };
                Color cc = col ?? Color.FromArgb(46, 50, 58); float dep = Depth(p0 + (p1 + p0 * -1) * 0.5f) + 0.02f;
                Add(dep, g => { using (var br = new SolidBrush(cc)) g.FillPolygon(br, pts); });
                Hit(part, pts);
                if (col != null && s % 2 == 0) Glow(P(p0 + (p1 + p0 * -1) * 0.5f), glowR, col.Value);
            }
        }

        // ---------- scene ----------
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.Clear(BackColor);
            if (!OnScreen()) return;
            g.SmoothingMode = SmoothingMode.AntiAlias; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            foreach (var h in hits) h.Value.Dispose(); hits.Clear();
            items = new List<Item>(); glows = new List<Tuple<PointF, float, Color>>(); lit = new List<Color>();
            cy_ = (float)Math.Cos(Yaw); sy_ = (float)Math.Sin(Yaw); cp_ = (float)Math.Cos(Pitch); sp_ = (float)Math.Sin(Pitch);
            Fit();
            double t = clock.Elapsed.TotalSeconds;

            Color shell = Color.FromArgb(30, 33, 40), inner = Color.FromArgb(19, 21, 26), frameEdge = Color.FromArgb(70, 76, 90);
            // floor shadow and light pool
            var floor = new[] { P(new V(-30, 0, -8)), P(new V(52, 0, -8)), P(new V(52, 0, 46)), P(new V(-30, 0, 46)) };

            // interior: motherboard tray, rear wall, PSU shroud
            Quad(new V(0, 0, 0.3f), new V(45, 0, 0.3f), new V(45, 48, 0.3f), new V(0, 48, 0.3f), new V(0, 0, 1), inner, null, null, false);
            Quad(new V(44.6f, 0, 0), new V(44.6f, 48, 0), new V(44.6f, 48, 22), new V(44.6f, 0, 22), new V(-1, 0, 0), inner, null, null, false);
            Box(new V(0.2f, 0, 0.3f), new V(44.6f, 9, 21.8f), Color.FromArgb(28, 31, 37));
            Strip("strip", 1, new V(1.5f, 9.05f, 21.4f), new V(43.5f, 9.05f, 21.4f), new V(0, 0, -0.7f), 14, t, 22);
            // motherboard
            Quad(new V(13, 14, 0.6f), new V(41, 14, 0.6f), new V(41, 46, 0.6f), new V(13, 46, 0.6f), new V(0, 0, 1), Color.FromArgb(34, 38, 46), "mb", Color.FromArgb(55, 60, 72));
            Box(new V(14, 38, 0.6f), new V(22, 44, 2.6f), Color.FromArgb(48, 52, 62), "mb");   // VRM heatsink
            Box(new V(36.5f, 30, 0.6f), new V(40.5f, 45, 3.2f), Color.FromArgb(44, 48, 58), "mb"); // I/O shroud
            Strip("mb", 0, new V(36.4f, 31, 3.25f), new V(36.4f, 44, 3.25f), new V(0.9f, 0, 0), 8, t, 18);
            Box(new V(29, 16, 0.6f), new V(37, 21, 1.8f), Color.FromArgb(44, 48, 58), "mb");     // chipset
            Strip("mb", 1, new V(29.5f, 18.5f, 1.85f), new V(36.5f, 18.5f, 1.85f), new V(0, -1f, 0), 6, t, 16);
            // RAM (4 sticks)
            for (int i = 0; i < 4; i++)
            {
                float x = 29.5f + i * 1.55f;
                Box(new V(x, 26, 0.6f), new V(x + 0.75f, 41, 4.0f), Color.FromArgb(38, 42, 50), "ram");
                Strip("ram", i, new V(x, 26.3f, 4.05f), new V(x, 40.7f, 4.05f), new V(0.75f, 0, 0), 8, t, 10);
                Strip("ram", i, new V(x - 0.01f, 26.3f, 3.2f), new V(x - 0.01f, 40.7f, 3.2f), new V(0, 0, 0.8f), 8, t, 0);
            }
            // CPU AIO pump
            Box(new V(20.5f, 31.5f, 0.6f), new V(27.5f, 38.5f, 3.4f), Color.FromArgb(36, 40, 48), "cooler");
            {
                V c = new V(24, 35, 3.45f); var ring = new PointF[20]; var cols = new Color[20]; bool any = false;
                for (int i = 0; i < 20; i++) { double a = i * Math.PI / 10; ring[i] = P(c + new V((float)Math.Cos(a) * 2.9f, (float)Math.Sin(a) * 2.9f, 0)); var col = L("cooler", 0, i / 20f, t); any |= col != null; cols[i] = col ?? Color.FromArgb(48, 52, 60); }
                var disc = Enumerable.Range(0, 20).Select(i => P(c + new V((float)Math.Cos(i * Math.PI / 10) * 2.2f, (float)Math.Sin(i * Math.PI / 10) * 2.2f, 0.01f))).ToArray();
                Color avg = any ? Avg(cols) : Color.Empty;
                Add(Depth(c) + 0.1f, gg =>
                {
                    using (var b = new SolidBrush(Color.FromArgb(24, 26, 32))) gg.FillPolygon(b, ring);
                    float w = Math.Max(2, Dist(ring[0], ring[10]) * 0.1f);
                    for (int i = 0; i < 20; i++) using (var pen = new Pen(cols[i], w) { StartCap = LineCap.Round, EndCap = LineCap.Round }) gg.DrawLine(pen, ring[i], ring[(i + 1) % 20]);
                    using (var b = new SolidBrush(any ? Color.FromArgb(90, avg) : Color.FromArgb(34, 37, 44))) gg.FillPolygon(b, disc);
                });
                Hit("cooler", ring); if (any) Glow(P(c), 7 * scale, avg);
                // tubes to the radiator
                foreach (float dx in new[] { -1.2f, 1.2f })
                {
                    var tube = new[] { P(new V(24 + dx, 38.5f, 2.4f)), P(new V(24 + dx * 2, 42, 3.6f)), P(new V(26 + dx * 2, 44.2f, 7)) };
                    Add(Depth(new V(25, 41, 3)), gg => { using (var pen = new Pen(Color.FromArgb(20, 22, 27), Math.Max(2, scale * 0.9f)) { LineJoin = LineJoin.Round }) gg.DrawCurve(pen, tube); });
                }
            }
            // top radiator + fans
            Box(new V(8, 44.2f, 3.5f), new V(38, 46.2f, 18.5f), Color.FromArgb(32, 35, 42), "fans");
            Fan("fans", 3, new V(15.5f, 46.4f, 11), new V(1, 0, 0), new V(0, 0, 1), new V(0, 1, 0), 6.2f, t);
            Fan("fans", 4, new V(29.5f, 46.4f, 11), new V(1, 0, 0), new V(0, 0, 1), new V(0, 1, 0), 6.2f, t);
            // rear exhaust fan
            Fan("fans", 5, new V(44.2f, 37, 11.5f), new V(0, 0, 1), new V(0, 1, 0), new V(-1, 0, 0), 5.6f, t);
            // graphics card
            Box(new V(8, 19, 0.6f), new V(38.5f, 23.2f, 13.5f), Color.FromArgb(40, 44, 53), "gpu", Color.FromArgb(62, 68, 82));
            Strip("gpu", 0, new V(11, 21.1f, 13.55f), new V(33, 21.1f, 13.55f), new V(0, 1.1f, 0), 12, t, 16);
            Strip("gpu", 1, new V(8.6f, 23.25f, 12.8f), new V(37.9f, 23.25f, 12.8f), new V(0, 0, -0.6f), 10, t, 0);
            // front intake fans (behind the front mesh)
            for (int i = 0; i < 3; i++) Fan("fans", i, new V(1.2f, 15 + i * 12.2f, 11), new V(0, 0, 1), new V(0, 1, 0), new V(-1, 0, 0), 5.8f, t);
            // top inner LED strip along the glass
            Strip("strip", 0, new V(2, 47.4f, 21.2f), new V(43, 47.4f, 21.2f), new V(0, -0.6f, 0), 16, t, 22);

            // ---- shell ----
            // front mesh (see-through)
            Quad(new V(0, 0, 0), new V(0, 0, 22), new V(0, 48, 22), new V(0, 48, 0), new V(-1, 0, 0), Color.FromArgb(26, 28, 34), null, frameEdge, true, 115);
            // top (vented)
            Quad(new V(0, 48, 0), new V(45, 48, 0), new V(45, 48, 22), new V(0, 48, 22), new V(0, 1, 0), Color.FromArgb(28, 31, 38), null, frameEdge, true, 170);
            // back panel, outside (only when turned around)
            Quad(new V(45, 0, 0), new V(45, 48, 0), new V(45, 48, 22), new V(45, 0, 22), new V(1, 0, 0), shell, null, frameEdge);
            Quad(new V(0, 0, 0), new V(0, 48, 0), new V(45, 48, 0), new V(45, 0, 0), new V(0, 0, -1), shell, null, frameEdge);
            // glass side panel
            var glass = new[] { new V(0, 0, 22), new V(45, 0, 22), new V(45, 48, 22), new V(0, 48, 22) };
            bool glassVis = Facing(new V(0, 0, 1));
            // feet
            foreach (var fx in new[] { 3f, 40f }) foreach (var fz in new[] { 2f, 19f }) Box(new V(fx, -1.2f, fz), new V(fx + 3, 0, fz + 1.5f), Color.FromArgb(20, 22, 26));

            // keyboard and mouse in front
            Box(new V(-22, 0, -2), new V(-9, 1.4f, 30), Color.FromArgb(30, 33, 40), "keyboard", Color.FromArgb(55, 60, 72));
            for (int row = 0; row < 5; row++)
                for (int k = 0; k < 15; k++)
                {
                    float x0 = -21 + row * 2.4f, z0 = -1 + k * 2.0f; var col = L("keyboard", 0, k / 14f, t);
                    var cap = new[] { P(new V(x0, 1.45f, z0)), P(new V(x0 + 2.0f, 1.45f, z0)), P(new V(x0 + 2.0f, 1.45f, z0 + 1.7f)), P(new V(x0, 1.45f, z0 + 1.7f)) };
                    Color cc = col ?? Color.FromArgb(44, 48, 56); Color top = col != null ? Mix(Color.FromArgb(30, 33, 40), cc, 0.55f) : cc;
                    Add(Depth(new V(x0, 1.5f, z0)) + 0.01f, gg => { using (var b = new SolidBrush(top)) gg.FillPolygon(b, cap); if (col != null) using (var pen = new Pen(cc, 1f)) gg.DrawPolygon(pen, cap); });
                    if (col != null && row == 2 && k % 3 == 0) Glow(P(new V(x0, 1.5f, z0)), 3 * scale, cc);
                }
            Box(new V(-17, 0, 34), new V(-11, 1.6f, 37.5f), Color.FromArgb(30, 33, 40), "mouse", Color.FromArgb(55, 60, 72));
            Strip("mouse", 0, new V(-11.05f, 0.5f, 34.5f), new V(-11.05f, 0.5f, 37f), new V(0, 0.5f, 0), 3, t, 10);

            // ---- draw ----
            Color amb = lit.Count > 0 ? Avg(lit) : Color.Black; float ambK = lit.Count > 0 ? 1 : 0;
            using (var gp = new GraphicsPath()) { gp.AddPolygon(floor); using (var pb = new PathGradientBrush(gp) { CenterColor = Color.FromArgb((int)(55 * ambK), amb), SurroundColors = new[] { Color.FromArgb(0, amb) } }) g.FillPath(pb, gp); }
            using (var sh = new GraphicsPath()) { sh.AddPolygon(new[] { P(new V(-2, 0, -3)), P(new V(48, 0, -3)), P(new V(48, 0, 26)), P(new V(-2, 0, 26)) }); using (var b = new SolidBrush(Color.FromArgb(90, 0, 0, 0))) g.FillPath(b, sh); }
            // ambient light spilling onto the motherboard tray, drawn right after the tray so parts stay crisp
            if (lit.Count > 0)
            {
                var back = new[] { P(new V(0, 9, 0.3f)), P(new V(44.6f, 9, 0.3f)), P(new V(44.6f, 48, 0.3f)), P(new V(0, 48, 0.3f)) };
                float trayDepth = Depth(new V(22, 28, 0.3f)) + 0.01f;
                Add(trayDepth, gg => { using (var gp = new GraphicsPath()) { gp.AddPolygon(back); using (var pb = new PathGradientBrush(gp) { CenterColor = Color.FromArgb(46, amb), SurroundColors = new[] { Color.FromArgb(10, amb) } }) gg.FillPath(pb, gp); } });
            }
            foreach (var it in items.OrderBy(x => x.Depth)) it.Draw(g);
            // glows
            foreach (var gl in glows)
            {
                float r = Math.Max(6, gl.Item2); var rect = new RectangleF(gl.Item1.X - r, gl.Item1.Y - r, r * 2, r * 2);
                using (var gp = new GraphicsPath()) { gp.AddEllipse(rect); using (var pb = new PathGradientBrush(gp) { CenterColor = Color.FromArgb(70, gl.Item3), SurroundColors = new[] { Color.FromArgb(0, gl.Item3) } }) g.FillPath(pb, gp); }
            }
            // glass with reflections
            if (glassVis)
            {
                var gpts = glass.Select(P).ToArray();
                using (var b = new SolidBrush(Color.FromArgb(9, 170, 190, 220))) g.FillPolygon(b, gpts);
                var a = gpts[3]; var b2 = gpts[2]; var c2 = gpts[1]; var d2 = gpts[0];
                Func<float, float, PointF> on = (u, v) => new PointF(d2.X + (c2.X - d2.X) * u + (a.X - d2.X) * v + ((b2.X - a.X) - (c2.X - d2.X)) * u * v, d2.Y + (c2.Y - d2.Y) * u + (a.Y - d2.Y) * v + ((b2.Y - a.Y) - (c2.Y - d2.Y)) * u * v);
                using (var b = new SolidBrush(Color.FromArgb(9, 255, 255, 255))) g.FillPolygon(b, new[] { on(0.10f, 1), on(0.22f, 1), on(0.02f, 0), on(-0.10f, 0) });
                using (var b = new SolidBrush(Color.FromArgb(6, 255, 255, 255))) g.FillPolygon(b, new[] { on(0.27f, 1), on(0.30f, 1), on(0.10f, 0), on(0.07f, 0) });
                using (var pen = new Pen(Color.FromArgb(90, 120, 130, 150), 1.5f)) g.DrawPolygon(pen, gpts);
            }
            // case frame edges
            DrawEdges(g, frameEdge);

            // selection / hover outline
            foreach (var part in new[] { hover, Selected }.Where(x => x != null).Distinct())
                foreach (var h in hits.Where(x => x.Key == part))
                    using (var pen = new Pen(Color.FromArgb(part == Selected ? 110 : 70, Theme.Accent), 1f)) g.DrawPath(pen, h.Value);
            // hover label
            if (hover != null && PartLabel != null)
            {
                string s = PartLabel(hover); if (!string.IsNullOrEmpty(s))
                {
                    var m = PointToClient(MousePosition); using (var f = Theme.F(9f, true)) { var sz = g.MeasureString(s, f); var r = new RectangleF(m.X + 14, m.Y + 8, sz.Width + 14, sz.Height + 8); if (r.Right > Width - 4) r.X = Width - 4 - r.Width;
                        using (var p = Theme.RR(r, 6)) { using (var b = new SolidBrush(Color.FromArgb(235, 20, 22, 27))) g.FillPath(b, p); using (var pen = new Pen(Theme.Line)) g.DrawPath(pen, p); }
                        using (var b = new SolidBrush(Theme.Fg)) g.DrawString(s, f, b, r.X + 7, r.Y + 4); }
                }
            }
            if (!string.IsNullOrEmpty(Banner))
                using (var f = Theme.F(9f)) using (var b = new SolidBrush(Theme.Dim)) { var sz = g.MeasureString(Banner, f); g.DrawString(Banner, f, b, (Width - sz.Width) / 2, Height - sz.Height - 8); }
            using (var f = Theme.F(8f)) using (var b = new SolidBrush(Color.FromArgb(90, Theme.Dim))) g.DrawString("Drag to rotate  ·  click a part to edit it", f, b, 8, 6);
        }

        void DrawEdges(Graphics g, Color c)
        {
            var corners = new[] { new V(0, 0, 0), new V(45, 0, 0), new V(45, 48, 0), new V(0, 48, 0), new V(0, 0, 22), new V(45, 0, 22), new V(45, 48, 22), new V(0, 48, 22) };
            int[][] e = { new[] { 0, 1 }, new[] { 1, 2 }, new[] { 2, 3 }, new[] { 3, 0 }, new[] { 4, 5 }, new[] { 5, 6 }, new[] { 6, 7 }, new[] { 7, 4 }, new[] { 0, 4 }, new[] { 1, 5 }, new[] { 2, 6 }, new[] { 3, 7 } };
            float far = corners.Min(Depth);
            using (var pen = new Pen(c, 1.6f))
                foreach (var x in e)
                {
                    if (Math.Abs(Depth(corners[x[0]]) - far) < 0.01f || Math.Abs(Depth(corners[x[1]]) - far) < 0.01f) continue; // hidden back edges
                    g.DrawLine(pen, P(corners[x[0]]), P(corners[x[1]]));
                }
        }

        // Fit the whole scene in the control
        void Fit()
        {
            scale = 1; ox = 0; oy = 0;
            var pts = new[] { new V(-22, 0, -3), new V(45, 0, -3), new V(45, 49, 0), new V(0, 49, 22), new V(-22, 0, 38), new V(45, 0, 22), new V(0, 49, 0), new V(45, 49, 22), new V(-22, 2, 38) }.Select(P).ToArray();
            float minX = pts.Min(p => p.X), maxX = pts.Max(p => p.X), minY = pts.Min(p => p.Y), maxY = pts.Max(p => p.Y);
            float s = Math.Min((Width - 40) / Math.Max(1, maxX - minX), (Height - 60) / Math.Max(1, maxY - minY));
            scale = Math.Max(1, s);
            ox = Width / 2f - (minX + maxX) / 2 * scale; oy = Height / 2f - (minY + maxY) / 2 * scale + 6;
        }

        string PartAt(Point p) { for (int i = hits.Count - 1; i >= 0; i--) if (hits[i].Value.IsVisible(p)) return hits[i].Key; return null; }
        protected override void OnMouseDown(MouseEventArgs e) { dragging = true; dragged = false; dragFrom = e.Location; yaw0 = Yaw; pitch0 = Pitch; base.OnMouseDown(e); }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (dragging)
            {
                int dx = e.X - dragFrom.X, dy = e.Y - dragFrom.Y; if (Math.Abs(dx) + Math.Abs(dy) > 4) dragged = true;
                if (dragged) { Yaw = Math.Max(-1.3f, Math.Min(1.45f, yaw0 + dx * 0.008f)); Pitch = Math.Max(0.02f, Math.Min(0.75f, pitch0 + dy * 0.005f)); Cursor = Cursors.SizeAll; Invalidate(); }
            }
            else { var h = PartAt(e.Location); if (h != hover) { hover = h; Invalidate(); } }
            base.OnMouseMove(e);
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            dragging = false; Cursor = Cursors.Hand;
            if (!dragged) { var p = PartAt(e.Location); if (p != null && PartClicked != null) PartClicked(p); }
            base.OnMouseUp(e);
        }
        protected override void OnMouseLeave(EventArgs e) { hover = null; Invalidate(); base.OnMouseLeave(e); }
    }
}
