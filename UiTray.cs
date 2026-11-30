using System;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;

namespace GameBoost
{
    partial class MainForm
    {
        NotifyIcon tray; bool reallyExit, trayTipShown; ToolStripMenuItem trayOverlay, trayGaming;

        void InitTray()
        {
            var menu = new ContextMenuStrip { Renderer = new ToolStripProfessionalRenderer(new DarkColors()), ForeColor = Theme.Fg, Font = Theme.F(9.5f), ShowImageMargin = false };
            menu.Items.Add("Open GameBoost", null, (s, e) => ShowFromTray());
            trayOverlay = new ToolStripMenuItem("Performance overlay", null, (s, e) => { tOverlay.Checked = !tOverlay.Checked; ToggleOverlay(); if (lowPower) { lowPower = false; SetLowPower(true); } });
            trayGaming = new ToolStripMenuItem("Gaming Mode", null, (s, e) => ToggleGaming());
            menu.Items.Add(trayOverlay); menu.Items.Add(trayGaming); menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Exit GameBoost", null, (s, e) =>
            {
                if (MessageBox.Show("Exit GameBoost completely?\n\nYour GPU overclock and fan curves will hand back to the hardware's defaults until GameBoost runs again (it starts with Windows).", "GameBoost", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                reallyExit = true; Close(); Application.Exit();
            });
            foreach (ToolStripItem i in menu.Items) i.ForeColor = Theme.Fg;
            menu.Opening += (s, e) => { trayOverlay.Checked = overlay != null; trayGaming.Checked = GamingMode.Active; };
            tray = new NotifyIcon { Text = "GameBoost (running)", ContextMenuStrip = menu, Visible = true };
            try { tray.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { tray.Icon = SystemIcons.Application; }
            tray.DoubleClick += (s, e) => ShowFromTray();
            tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) ShowFromTray(); };

            // Another launch of GameBoost.exe asks this copy to show itself
            var ev = new EventWaitHandle(false, EventResetMode.AutoReset, "GameBoost_Show");
            new Thread(() => { while (true) { ev.WaitOne(); try { BeginInvoke((Action)ShowFromTray); } catch { } } }) { IsBackground = true }.Start();
        }

        void HideToTray()
        {
            Hide(); ShowInTaskbar = false; SetLowPower(true);
            if (!trayTipShown && !StartHidden && Settings.GetInt("trayTip", 0) == 0)
            {
                trayTipShown = true; Settings.Set("trayTip", 1);
                try { tray.ShowBalloonTip(4000, "GameBoost is still running", "Your overclock, fan curves and overlay stay active. Click the tray icon to open it, or right-click > Exit.", ToolTipIcon.Info); } catch { }
            }
        }

        void ShowFromTray()
        {
            ShowInTaskbar = true; Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            SetLowPower(false); quiet = false; if (!deferredDone) DeferredInit();
            Activate(); BringToFront();
        }
    }
}
