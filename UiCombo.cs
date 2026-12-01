using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace GameBoost
{
    // GameBoost's own dropdown. Named ComboBox so it replaces the Windows one everywhere in the app.
    // Opens a smooth animated list in a ToolStripDropDown (closes cleanly on any outside click, never steals focus from games),
    // and doesn't change its value when you scroll the page over it.
    class ComboBox : AnimControl
    {
        public List<object> Items = new List<object>();
        public event EventHandler SelectedIndexChanged, DropDown;
        public event ListControlConvertEventHandler Format;
        public ComboBoxStyle DropDownStyle { get; set; }
        public FlatStyle FlatStyle { get; set; }
        int sel = -1; float openK; bool open; ToolStripDropDown dd; ComboList list;

        public ComboBox() { Size = new Size(160, 30); BackColor = Theme.Card2; TabStop = true; }

        public int SelectedIndex
        {
            get { return sel < Items.Count ? sel : -1; }
            set { if (value < -1 || value >= Items.Count) value = -1; if (sel == value && sel < Items.Count) return; sel = value; Invalidate(); var h = SelectedIndexChanged; if (h != null) h(this, EventArgs.Empty); }
        }
        public object SelectedItem { get { return sel >= 0 && sel < Items.Count ? Items[sel] : null; } }
        public override string Text { get { return sel >= 0 && sel < Items.Count ? TextOf(Items[sel]) : ""; } set { } }
        public string TextOf(object o)
        {
            if (Format != null) { var e = new ListControlConvertEventArgs(Convert.ToString(o), typeof(string), o); Format(this, e); return Convert.ToString(e.Value); }
            return Convert.ToString(o);
        }

        protected override void SetBoundsCore(int x, int y, int width, int height, BoundsSpecified specified) { base.SetBoundsCore(x, y, width, Math.Max(height, 30), specified); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.Clear(ParentBg); Theme.Hq(g);
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (var p = Theme.RR(r, 8))
            {
                using (var b = new SolidBrush(Theme.Mix(BackColor, Color.White, hover * .05f))) g.FillPath(b, p);
                using (var pen = new Pen(Theme.Mix(Theme.Line, Theme.Accent, Math.Max(openK, Focused ? .6f : hover * .45f)), 1f + openK * .5f)) g.DrawPath(pen, p);
            }
            var tr = new Rectangle(10, 0, Width - 34, Height);
            TextRenderer.DrawText(g, Text, Font, tr, Enabled ? ForeColor : Theme.Dim, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            // chevron, flips when open
            float cx = Width - 17, cy = Height / 2f, s = 4.2f, f = 1 - 2 * openK;
            using (var pen = new Pen(Theme.Mix(Theme.Dim, Theme.Accent, openK), 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                g.DrawLines(pen, new[] { new PointF(cx - s, cy - s * .5f * f), new PointF(cx, cy + s * .5f * f), new PointF(cx + s, cy - s * .5f * f) });
        }

        void AnimOpen(bool to)
        {
            open = to; float from = openK;
            Anim.Tween(from, to ? 1 : 0, 180, v => { openK = v; if (!IsDisposed) Invalidate(); });
        }

        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left) { Focus(); if (open) CloseList(); else OpenList(); } }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override bool IsInputKey(Keys k) { return k == Keys.Up || k == Keys.Down || base.IsInputKey(k); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Down && e.Alt || e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space || e.KeyCode == Keys.F4) { OpenList(); e.Handled = true; }
            else if (e.KeyCode == Keys.Down) { if (sel < Items.Count - 1) SelectedIndex = sel + 1; e.Handled = true; }
            else if (e.KeyCode == Keys.Up) { if (sel > 0) SelectedIndex = sel - 1; e.Handled = true; }
            base.OnKeyDown(e);
        }
        // Scrolling over a closed dropdown scrolls the page instead of silently changing the value
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            var p = Parent; while (p != null && !(p is ScrollableControl && ((ScrollableControl)p).AutoScroll)) p = p.Parent;
            if (p != null) { var sc = (ScrollableControl)p; int y = -sc.AutoScrollPosition.Y - e.Delta; sc.AutoScrollPosition = new Point(-sc.AutoScrollPosition.X, Math.Max(0, y)); }
        }

        public void OpenList()
        {
            if (open || !Enabled) return;
            var h = DropDown; if (h != null) h(this, EventArgs.Empty);
            if (Items.Count == 0) return;
            const int row = 32, pad = 6; int visible = Math.Min(Items.Count, 9), height = visible * row + pad * 2, width = Math.Max(Width, 140);
            list = new ComboList(this, row, pad) { Size = new Size(width, height) };
            var host = new ToolStripControlHost(list) { Margin = Padding.Empty, Padding = Padding.Empty, AutoSize = false, Size = list.Size };
            dd = new ToolStripDropDown { Padding = Padding.Empty, Margin = Padding.Empty, AutoSize = false, Size = list.Size, DropShadowEnabled = true, Renderer = new FlatRenderer(), BackColor = Theme.Card2 };
            dd.Items.Add(host);
            using (var path = Theme.RR(new RectangleF(0, 0, width, height), 10)) dd.Region = new Region(path);
            dd.Closed += (o, e) => { AnimOpen(false); var d = dd; dd = null; try { if (!IsDisposed && IsHandleCreated) BeginInvoke((Action)(() => { try { d.Dispose(); } catch { } })); else d.Dispose(); } catch { } if (!IsDisposed) Invalidate(); };
            // Open below, or above when there's no room
            var scr = Screen.FromControl(this).WorkingArea; var below = PointToScreen(new Point(0, Height + 4));
            bool up = below.Y + height > scr.Bottom && PointToScreen(Point.Empty).Y - height - 4 > scr.Top;
            list.FromTop = !up;
            dd.Opacity = 0;
            dd.Show(this, up ? new Point(0, -height - 4) : new Point(0, Height + 4));
            list.Focus();
            AnimOpen(true);
            Anim.Tween(0, 1, 160, v => { if (dd != null && !dd.IsDisposed) { dd.Opacity = v; list.Reveal = v; list.Invalidate(); } });
        }
        public void CloseList() { if (dd != null) dd.Close(); }
        internal void Pick(int i) { CloseList(); if (IsDisposed) return; SelectedIndex = i; if (!IsDisposed && CanFocus) Focus(); }

        class FlatRenderer : ToolStripRenderer
        {
            protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e) { }
            protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) { using (var b = new SolidBrush(Theme.Card2)) e.Graphics.FillRectangle(b, e.AffectedBounds); }
        }
    }

    class ComboList : Control
    {
        readonly ComboBox owner; readonly int row, pad; int hot = -1, top; public float Reveal = 1; public bool FromTop = true;
        public ComboList(ComboBox o, int row, int pad)
        {
            owner = o; this.row = row; this.pad = pad; hot = o.SelectedIndex;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            Font = o.Font; Cursor = Cursors.Hand; BackColor = Theme.Card2;
            int vis = (Height - pad * 2) / row; if (o.SelectedIndex >= 0) top = Math.Max(0, Math.Min(o.SelectedIndex - 3, o.Items.Count - 9));
        }
        int Visible { get { return Math.Max(1, (Height - pad * 2) / row); } }
        int MaxTop { get { return Math.Max(0, owner.Items.Count - Visible); } }
        protected override void OnResize(EventArgs e) { base.OnResize(e); top = Math.Min(top, MaxTop); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.Clear(Theme.Card2); Theme.Hq(g);
            using (var p = Theme.RR(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 10)) using (var pen = new Pen(Theme.Line)) g.DrawPath(pen, p);
            float slide = (1 - Reveal) * 8 * (FromTop ? -1 : 1);
            for (int i = top; i < owner.Items.Count && i < top + Visible; i++)
            {
                var r = new RectangleF(pad, pad + (i - top) * row + slide, Width - pad * 2 - (owner.Items.Count > Visible ? 6 : 0), row - 2);
                bool sel = i == owner.SelectedIndex, h = i == hot;
                if (h || sel)
                    using (var p = Theme.RR(r, 7)) using (var b = new SolidBrush(h ? Theme.Mix(Theme.Card2, Theme.Accent, sel ? .28f : .16f) : Theme.Mix(Theme.Card2, Theme.Accent, .12f))) g.FillPath(b, p);
                if (sel) using (var b = new SolidBrush(Theme.Accent)) g.FillRectangle(b, r.X + 3, r.Y + 8, 3, r.Height - 16);
                TextRenderer.DrawText(g, owner.TextOf(owner.Items[i]), Font, Rectangle.Round(new RectangleF(r.X + 12, r.Y, r.Width - 16, r.Height)), sel ? Theme.Fg : Theme.Mix(Theme.Dim, Theme.Fg, .6f), TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }
            if (owner.Items.Count > Visible) // thin scrollbar
            {
                float trackH = Height - pad * 2, h = Math.Max(24, trackH * Visible / owner.Items.Count), y = pad + (trackH - h) * top / Math.Max(1, MaxTop);
                using (var p = Theme.RR(new RectangleF(Width - pad - 4, y, 4, h), 2)) using (var b = new SolidBrush(Theme.Line)) g.FillPath(b, p);
            }
        }
        int IndexAt(Point p) { int i = top + (p.Y - pad) / row; return p.Y >= pad && i >= 0 && i < owner.Items.Count && i < top + Visible ? i : -1; }
        protected override void OnMouseMove(MouseEventArgs e) { int i = IndexAt(e.Location); if (i != hot) { hot = i; Invalidate(); } base.OnMouseMove(e); }
        protected override void OnMouseLeave(EventArgs e) { hot = -1; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseUp(MouseEventArgs e) { int i = IndexAt(e.Location); if (e.Button == MouseButtons.Left && i >= 0) owner.Pick(i); base.OnMouseUp(e); }
        protected override void OnMouseWheel(MouseEventArgs e) { int t = Math.Max(0, Math.Min(MaxTop, top - Math.Sign(e.Delta) * 2)); if (t != top) { top = t; hot = IndexAt(PointToClient(MousePosition)); Invalidate(); } }
        protected override bool IsInputKey(Keys k) { return k == Keys.Up || k == Keys.Down || k == Keys.Enter || k == Keys.Escape || base.IsInputKey(k); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Down || e.KeyCode == Keys.Up)
            {
                hot = Math.Max(0, Math.Min(owner.Items.Count - 1, (hot < 0 ? owner.SelectedIndex : hot) + (e.KeyCode == Keys.Down ? 1 : -1)));
                if (hot < top) top = hot; if (hot >= top + Visible) top = hot - Visible + 1; Invalidate(); e.Handled = true;
            }
            else if (e.KeyCode == Keys.Enter && hot >= 0) { owner.Pick(hot); e.Handled = true; }
            else if (e.KeyCode == Keys.Escape) { owner.CloseList(); e.Handled = true; }
            base.OnKeyDown(e);
        }
    }
}
