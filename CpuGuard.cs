using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace GameBoost
{
    // Watches GameBoost's own CPU use. If it stays high, the log names which part of GameBoost is busy and the RGB
    // pattern engine is slowed down, so GameBoost can never sit at high CPU and heat the PC up unnoticed.
    static class CpuGuard
    {
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        static readonly ConcurrentDictionary<int, string> names = new ConcurrentDictionary<int, string>();
        public static void Name(string n) { try { names[(int)GetCurrentThreadId()] = n; } catch { } }
        public static volatile bool Throttle; public static double Last;
        static Timer timer; static TimeSpan lastTotal; static Dictionary<int, TimeSpan> lastThreads = new Dictionary<int, TimeSpan>(); static DateTime lastAt; static int high, calm; static DateTime lastReport;
        public static Action<string> Log;
        public static void Start()
        {
            if (timer != null) return;
            timer = new Timer(_ => Tick(), null, 5000, 5000);
        }
        static void Tick()
        {
            try
            {
                var p = Process.GetCurrentProcess(); var now = DateTime.UtcNow; var tot = p.TotalProcessorTime;
                var th = new Dictionary<int, TimeSpan>(); foreach (ProcessThread t in p.Threads) { try { th[t.Id] = t.TotalProcessorTime; } catch { } }
                if (lastAt != default(DateTime))
                {
                    double wall = (now - lastAt).TotalMilliseconds; if (wall <= 0) return;
                    double pct = (tot - lastTotal).TotalMilliseconds / wall / Environment.ProcessorCount * 100; Last = pct;
                    if (pct > 15) { high++; calm = 0; } else { calm++; if (calm >= 6) high = 0; }
                    if (high >= 3 && (DateTime.Now - lastReport).TotalMinutes > 5)
                    {
                        lastReport = DateTime.Now;
                        var top = th.Select(kv => new { kv.Key, ms = (kv.Value - (lastThreads.ContainsKey(kv.Key) ? lastThreads[kv.Key] : kv.Value)).TotalMilliseconds })
                            .OrderByDescending(x => x.ms).Take(4).Select(x => { string n; return (names.TryGetValue(x.Key, out n) ? n : "thread " + x.Key) + " " + (x.ms / wall * 100).ToString("0") + "% of a core"; });
                        if (!Throttle) { Throttle = true; if (Log != null) Log("GameBoost was using " + pct.ToString("0") + "% CPU for 15 s, so RGB patterns are slowed down. Busiest: " + string.Join(", ", top)); }
                        else if (Log != null) Log("GameBoost CPU still " + pct.ToString("0") + "%. Busiest: " + string.Join(", ", top));
                    }
                    if (Throttle && calm >= 24) { Throttle = false; if (Log != null) Log("GameBoost CPU back to normal; RGB patterns at full speed again."); }
                }
                lastAt = now; lastTotal = tot; lastThreads = th;
            }
            catch { }
        }
    }
}
