using System;
using System.Linq;
using System.Windows.Forms;

namespace GameBoost
{
    partial class MainForm
    {
        public bool StartHidden;

        void RestoreSettings()
        {
            CpuGuard.Log = s => Log(s); CpuGuard.Name("UI"); CpuGuard.Start();
            // RGB: restart the engine quietly and put the saved lighting back (after startup settles)
            Anim.Delay(6000, RgbAutoStart);
            // CPU & case fan curves: the fan chip driver can still be loading right after sign-in
            for (int i = 1; i <= 4; i++) Anim.Delay(20000 * i, () => { if (!mbReady && CpuTemp.Enabled) { try { RebuildMbCard(); if (mbReady) { Log("CPU & case fan control started"); FanTick(); } } catch (Exception ex) { Log("Fan control not ready yet: " + ex.Message); } } });
            // Overlay
            if (Settings.GetInt("overlay", 0) == 1 && overlay == null) { tOverlay.SetInstant(true); ToggleOverlay(); }
            // GPU overclock (skipped if the last restore never finished, e.g. it crashed the driver)
            int oc = Settings.GetInt("ocCore", 0), om = Settings.GetInt("ocMem", 0), op = Settings.GetInt("ocPower", 0);
            if ((oc != 0 || om != 0 || op != 0) && hwIsNvidiaGuess())
            {
                if (Settings.GetInt("ocRestoring", 0) == 1)
                {
                    Settings.Set("ocCore", 0); Settings.Set("ocMem", 0); Settings.Set("ocRestoring", 0);
                    Notify("Saved GPU overclock wasn't re-applied: last time it didn't finish safely. Set it again on the Overclocking page.", Theme.Warn);
                }
                else if (NvOc.Init())
                {
                    Settings.Set("ocRestoring", 1);
                    bool ok = NvOc.SetDelta(NvOc.DOM_CORE, oc * 1000) && NvOc.SetDelta(NvOc.DOM_MEM, om * 1000);
                    if (op > 0) { if (NvOc.SetPower(op) == null) { powerChanged = true; var pl = NvOc.PowerLimits(); powerDefault = pl != null ? pl[1] : op; } }
                    int rc = NvOc.Read(NvOc.DOM_CORE).DeltaKHz / 1000;
                    if (ok && Math.Abs(rc - oc) <= 1)
                    {
                        gCore = oc; gMem = om; stableCore = 0; stableMem = 0; gAppliedAt = DateTime.Now; StartCrashWatch();
                        Notify("Saved GPU overclock applied: core +" + oc + ", memory +" + om + " MHz", Theme.Accent);
                    }
                    else { NvOc.SetDelta(NvOc.DOM_CORE, 0); NvOc.SetDelta(NvOc.DOM_MEM, 0); Notify("Couldn't re-apply the saved GPU overclock", Theme.Warn); }
                    Anim.Delay(30000, () => Settings.Set("ocRestoring", 0));
                }
            }
            // Keep the startup task pointing at this exe if it moved, and ask once on first run
            // Start with Windows is ON by default; only stays off if the user turned it off with the switch
            if (Settings.GetInt("autostartUserOff", 0) != 1) System.Threading.ThreadPool.QueueUserWorkItem(_ => AutoStart.LocalExe()); // keep the sign-in copy current
            if (Settings.GetInt("autostartUserOff", 0) != 1 && Settings.GetInt("taskV", 0) < 3 && AutoStart.Exists()) { var e2 = AutoStart.Enable(); if (e2 != null) Log("Couldn't update the startup task: " + e2); }
            if (Settings.GetInt("autostartUserOff", 0) != 1 && !AutoStart.IsOn())
            {
                var err = AutoStart.Enable();
                if (err == null) { Settings.Set("autostart", 1); if (!StartHidden) Notify("GameBoost will now start automatically with Windows (turn off on the Performance page)", Theme.Accent); }
                else Log("Couldn't set up start with Windows: " + err);
            }
            if (Settings.Get("autostartAsked") == null && !StartHidden)
            {
                Settings.Set("autostartAsked", 1);

            }
        }
        bool hwIsNvidiaGuess() { return System.IO.File.Exists(Environment.ExpandEnvironmentVariables(@"%SystemRoot%\System32\nvapi64.dll")); }
    }
}
