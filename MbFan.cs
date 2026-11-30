using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;
using LibreHardwareMonitor.Hardware.Motherboard;
using LibreHardwareMonitor.Hardware.Motherboard.Lpc;

namespace GameBoost
{
    class MbChannel { public int Chip, Index; public string Name; public float? Percent, Rpm; }

    // Motherboard (Super I/O) fan control via LibreHardwareMonitor's chip drivers + PawnIO
    static class MbFan
    {
        static ISuperIO[] chips; static bool tried; static readonly object lk = new object(); public static string Error = "", ChipNames = "";
        static readonly HashSet<string> touched = new HashSet<string>();

        public static void Reset() { lock (lk) { RestoreAll(); if (chips != null) foreach (var c in chips) try { c.Close(); } catch { } chips = null; tried = false; } }

        public static bool Init()
        {
            lock (lk)
            {
                if (tried) return chips != null && chips.Length > 0; tried = true;
                if (!CpuTemp.Enabled || !CpuTemp.Installed) { Error = "Needs the PawnIO driver (turn on Accurate CPU temperature first)"; return false; }
                try
                {
                    string maker = "", board = "", cpu = "";
                    try { using (var s = new ManagementObjectSearcher("SELECT Manufacturer,Product FROM Win32_BaseBoard")) foreach (var o in s.Get()) { maker = Convert.ToString(o["Manufacturer"]); board = Convert.ToString(o["Product"]); } } catch { }
                    try { using (var s = new ManagementObjectSearcher("SELECT Manufacturer FROM Win32_Processor")) foreach (var o in s.Get()) cpu = Convert.ToString(o["Manufacturer"]); } catch { }
                    var lpc = new LpcIO(new Motherboard(maker, board, cpu));
                    chips = lpc.SuperIO.Where(c => c.Controls.Length > 0).ToArray();
                    ChipNames = string.Join(", ", chips.Select(c => c.Chip.ToString()));
                    if (chips.Length == 0) Error = "No supported fan controller chip found on this motherboard (" + board + ")";
                    AppDomain.CurrentDomain.ProcessExit += (a, b) => RestoreAll();
                    AppDomain.CurrentDomain.UnhandledException += (a, b) => RestoreAll();
                    return chips.Length > 0;
                }
                catch (Exception ex) { Error = ex.Message; chips = null; return false; }
            }
        }

        public static List<MbChannel> Read()
        {
            var list = new List<MbChannel>();
            lock (lk)
            {
                if (chips == null) return list;
                for (int c = 0; c < chips.Length; c++)
                {
                    try { chips[c].Update(); } catch { continue; }
                    for (int i = 0; i < chips[c].Controls.Length; i++)
                    {
                        float? rpm = i < chips[c].Fans.Length ? chips[c].Fans[i] : null;
                        if (chips[c].Controls[i] == null && rpm == null) continue;
                        list.Add(new MbChannel { Chip = c, Index = i, Name = "Fan header " + (list.Count + 1) + (chips.Length > 1 ? " (" + chips[c].Chip + ")" : ""), Percent = chips[c].Controls[i], Rpm = rpm });
                    }
                }
            }
            return list;
        }

        // percent < 0 = hand back to BIOS/automatic
        public static void Set(MbChannel ch, int percent)
        {
            lock (lk)
            {
                if (chips == null) return;
                string key = ch.Chip + ":" + ch.Index;
                try
                {
                    if (percent < 0) { if (touched.Remove(key)) chips[ch.Chip].SetControl(ch.Index, null); }
                    else { touched.Add(key); chips[ch.Chip].SetControl(ch.Index, (byte)Math.Round(Math.Max(0, Math.Min(100, percent)) * 2.55)); }
                }
                catch { }
            }
        }

        public static void RestoreAll()
        {
            lock (lk)
            {
                if (chips == null) return;
                foreach (var k in touched.ToList()) { var p = k.Split(':'); try { chips[int.Parse(p[0])].SetControl(int.Parse(p[1]), null); } catch { } }
                touched.Clear();
            }
        }
    }
}
