using System.Linq;
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace GameBoost
{
    partial class MainForm
    {
        [StructLayout(LayoutKind.Sequential)] struct PPTS { public uint Version, ControlMask, StateMask; }
        [DllImport("kernel32.dll")] static extern bool SetProcessInformation(IntPtr h, int cls, ref PPTS info, int size);
        [DllImport("psapi.dll")] static extern bool EmptyWorkingSet(IntPtr h);
        bool lowPower;

        // While minimized: stop UI refresh, lower GameBoost's own priority, use Windows Efficiency mode,
        // and release memory. Gaming Mode, overlay, GPU overclock watchdog, scans and update checks keep running.
        void SetLowPower(bool on)
        {
            if (on == lowPower) return; lowPower = on;
            var me = Process.GetCurrentProcess();
            Card.Paused = on;
            if (on)
            {
                timer.Stop(); if (tempTimer != null) tempTimer.Stop();
                // RGB patterns are animated by GameBoost itself: idle priority + efficiency mode starve that thread and the
                // lights stutter, so keep normal scheduling (still below normal priority) while a pattern is running
                bool rgbLive = rgbState == 3 && rgbDevs.Any(d => SoftFx.Is(d.Mode));
                bool keepUp = overlay != null || rgbLive;
                try { me.PriorityClass = keepUp ? ProcessPriorityClass.BelowNormal : ProcessPriorityClass.Idle; } catch { }
                if (!keepUp) SetEco(me, true);
                GC.Collect(); GC.WaitForPendingFinalizers(); try { EmptyWorkingSet(me.Handle); } catch { }
                Log("Minimized: GameBoost switched to low-power mode.");
            }
            else
            {
                SetEco(me, false);
                try { me.PriorityClass = ProcessPriorityClass.Normal; } catch { }
                if (deferredDone) { timer.Start(); if (tempTimer != null) tempTimer.Start(); RefreshData(); PollTemps(); }
            }
        }

        static void SetEco(Process p, bool on)
        {
            try { var s = new PPTS { Version = 1, ControlMask = 1, StateMask = on ? 1u : 0u }; SetProcessInformation(p.Handle, 4, ref s, Marshal.SizeOf(typeof(PPTS))); } catch { }
        }
    }
}
