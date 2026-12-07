using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;

namespace GameBoost
{
    partial class MainForm
    {
        public bool StartHidden;

        // Startup runs one step at a time: each step starts only when the previous one has finished AND the PC's CPU has
        // calmed down, instead of everything (fan chip, sensors, RGB scan, overlay, overclock) hitting the CPU at once.
        [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
        long stIdle, stTotal;
        double SystemCpu()
        {
            long i, k, u; try { if (!GetSystemTimes(out i, out k, out u)) return 0; } catch { return 0; }
            long tot = k + u, di = i - stIdle, dt = tot - stTotal; stIdle = i; stTotal = tot;
            return dt > 0 ? Math.Max(0, Math.Min(100, 100.0 * (dt - di) / dt)) : 0;
        }
        public string StartupStage = "";
        void RestoreSettings()
        {
            CpuGuard.Log = s => Log(s); CpuGuard.Name("UI"); CpuGuard.Start();
            var steps = new List<Tuple<string, Func<Func<bool>>>>
            {
                Tuple.Create<string, Func<Func<bool>>>("startup settings", () => { StartupTask(); return () => true; }),
                Tuple.Create<string, Func<Func<bool>>>("GPU overclock", () => { RestoreOc(); return () => true; }),
                Tuple.Create<string, Func<Func<bool>>>("CPU & case fan control", () => { if (!mbReady && CpuTemp.Enabled) { try { RebuildMbCard(); if (mbReady) { Log("CPU & case fan control started"); FanTick(); } } catch (Exception ex) { Log("Fan control not ready yet: " + ex.Message); } } return () => true; }),
                Tuple.Create<string, Func<Func<bool>>>("FPS overlay", () => { if (Settings.GetInt("overlay", 0) == 1 && overlay == null) { tOverlay.SetInstant(true); ToggleOverlay(); } return () => true; }),
                Tuple.Create<string, Func<Func<bool>>>("RGB lighting", () => { var t0 = DateTime.Now; RgbAutoStart(); return () => Settings.GetInt("rgbOn", 0) != 1 || (rgbState != 1 && rgbState != 2 && (DateTime.Now - t0).TotalSeconds > 3) || (DateTime.Now - t0).TotalSeconds > 90; }),
                Tuple.Create<string, Func<Func<bool>>>("fan control retry", () => { for (int i = 1; i <= 3; i++) Anim.Delay(20000 * i, () => { if (!mbReady && CpuTemp.Enabled) { try { RebuildMbCard(); if (mbReady) { Log("CPU & case fan control started"); FanTick(); } } catch { } } }); return () => true; }),
            };
            int idx = -1; Func<bool> done = () => true; var since = DateTime.Now; DateTime calmSince = DateTime.MinValue; SystemCpu();
            var tm = new Timer { Interval = 500 };
            tm.Tick += (o, e) =>
            {
                if (idx >= 0 && !done() && (DateTime.Now - since).TotalSeconds < 120) return;   // current step still working
                double cpu = SystemCpu();
                if (cpu > 60 && (DateTime.Now - since).TotalSeconds < 25) { calmSince = DateTime.MinValue; return; } // let the PC settle (max 25 s per step)
                if (calmSince == DateTime.MinValue) { calmSince = DateTime.Now; return; }
                if ((DateTime.Now - calmSince).TotalMilliseconds < 1200) return;                    // short breather between steps
                calmSince = DateTime.MinValue; idx++;
                if (idx >= steps.Count()) { tm.Stop(); tm.Dispose(); StartupStage = ""; Log("Startup finished: everything loaded one step at a time."); return; }
                StartupStage = steps[idx].Item1; since = DateTime.Now;
                try { done = steps[idx].Item2(); } catch (Exception ex) { Log("Startup step " + steps[idx].Item1 + " failed: " + ex.Message); done = () => true; }
            };
            tm.Start();
        }
        void RestoreOc()
        {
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
        }
        void StartupTask()
        {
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
