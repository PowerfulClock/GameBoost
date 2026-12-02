using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace GameBoost
{
    // Cross-fade: a picture of the area as it looks now floats on top (a layered window, so Windows does the blending),
    // the area is rebuilt underneath without drawing in between, then the picture fades away. Rebuilt panels never flash.
    static class Xfade
    {
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        const int WM_SETREDRAW = 0x000B;
        class Shot : Form
        {
            public Shot() { FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual; BackgroundImageLayout = ImageLayout.None; }
            protected override bool ShowWithoutActivation { get { return true; } }
            protected override CreateParams CreateParams { get { var cp = base.CreateParams; cp.ExStyle |= 0x08000000 | 0x80 | 0x20; return cp; } } // no-activate, tool window, click-through
        }
        public static void Run(Form owner, Control area, Action rebuild, int ms = 180)
        {
            bool can = owner != null && area != null && area.IsHandleCreated && area.Visible && owner.Visible && owner.WindowState != FormWindowState.Minimized && area.Width > 4 && area.Height > 4;
            Shot s = null; Bitmap bmp = null;
            if (can)
            {
                try
                {
                    var r = area.RectangleToScreen(area.ClientRectangle);
                    r.Intersect(owner.RectangleToScreen(owner.ClientRectangle));
                    if (r.Width > 4 && r.Height > 4)
                    {
                        bmp = new Bitmap(r.Width, r.Height);
                        using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(r.Location, Point.Empty, r.Size);
                        s = new Shot { Bounds = r, BackgroundImage = bmp, BackColor = Theme.Bg, Opacity = 0 };
                        s.Show(owner); s.Bounds = r; s.Refresh(); s.Opacity = 1; // painted before it becomes visible: no white flash
                    }
                }
                catch { if (s != null) s.Dispose(); s = null; }
            }
            bool redraw = s != null;
            if (redraw) SendMessage(area.Handle, WM_SETREDRAW, IntPtr.Zero, IntPtr.Zero);
            try { rebuild(); }
            finally
            {
                if (redraw) { SendMessage(area.Handle, WM_SETREDRAW, (IntPtr)1, IntPtr.Zero); area.Invalidate(true); area.Update(); }
            }
            if (s == null) { if (bmp != null) bmp.Dispose(); return; }
            var shot = s; var pic = bmp;
            Anim.Tween(1, 0, ms, v => { try { if (!shot.IsDisposed) shot.Opacity = v; } catch { } }, () => { try { shot.Close(); shot.Dispose(); pic.Dispose(); } catch { } });
        }
    }
}
