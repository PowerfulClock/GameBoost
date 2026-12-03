using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;

namespace GameBoost
{
    // Lighting patterns GameBoost animates itself (like RGB Fusion does for its digital effects): colors are computed
    // on the PC and streamed to the LEDs ~25 times a second. Costs a fraction of a percent of one CPU core.
    static class SoftFx
    {
        public const int Base = 0x1000;
        public class Fx { public string Name; public int Colors; public uint[] Defaults; }
        public static readonly Fx[] All =
        {
            new Fx { Name = "Rainbow Wave", Colors = 0 },
            new Fx { Name = "Rainbow Cycle", Colors = 0 },
            new Fx { Name = "Color Wave", Colors = 2, Defaults = new uint[] { 0xFF4000, 0x0000FF } },
            new Fx { Name = "Comet", Colors = 1, Defaults = new uint[] { 0xFFC800 } },
            new Fx { Name = "Meteor Rain", Colors = 1, Defaults = new uint[] { 0xFFFFFF } },
            new Fx { Name = "Theater Chase", Colors = 2, Defaults = new uint[] { 0x00FF00, 0x000000 } },
            new Fx { Name = "Breathing Rainbow", Colors = 0 },
            new Fx { Name = "Heartbeat", Colors = 1, Defaults = new uint[] { 0x0000FF } },
            new Fx { Name = "Twinkle", Colors = 2, Defaults = new uint[] { 0xFFFFFF, 0x401000 } },
            new Fx { Name = "Fire", Colors = 2, Defaults = new uint[] { 0xFFAA14, 0x780A00 } },
            new Fx { Name = "Ocean", Colors = 2, Defaults = new uint[] { 0x00C8FF, 0x001478 } },
            new Fx { Name = "Aurora", Colors = 2, Defaults = new uint[] { 0x00FF78, 0xAA00FF } },
            new Fx { Name = "Police", Colors = 2, Defaults = new uint[] { 0xFF0000, 0x0000FF } },
            new Fx { Name = "Color Strobe", Colors = 1, Defaults = new uint[] { 0xFFFFFF } },
        };

        public static RgbMode Mode(int i)
        {
            var f = All[i];
            return new RgbMode { Name = f.Name, Value = Base + i, Flags = 1 | 16 | (f.Colors > 0 ? 64u : 0u), SpeedMin = 0, SpeedMax = 100, Speed = 50, BrMin = 0, BrMax = 100, Brightness = 100,
                ColMin = (uint)f.Colors, ColMax = (uint)f.Colors, ColorMode = f.Colors > 0 ? 2u : 0u, Colors = f.Defaults != null ? f.Defaults.Select(c => (uint)((c >> 16) & 0xFF | (c & 0xFF00) | (c & 0xFF) << 16)).ToList() : new List<uint>() };
        }
        public static bool Is(RgbMode m) { return m != null && m.Value >= Base && m.Value < Base + All.Length; }

        static Color Hue(double h, double v = 1)
        {
            h = (h % 1 + 1) % 1 * 6; int i = (int)h; double f = h - i, q = v * (1 - f), t = v * f;
            double r, g, b; switch (i) { case 0: r = v; g = t; b = 0; break; case 1: r = q; g = v; b = 0; break; case 2: r = 0; g = v; b = t; break; case 3: r = 0; g = q; b = v; break; case 4: r = t; g = 0; b = v; break; default: r = v; g = 0; b = q; break; }
            return Color.FromArgb((int)(r * 255), (int)(g * 255), (int)(b * 255));
        }
        static Color Mix(Color a, Color b, double k) { k = Math.Max(0, Math.Min(1, k)); return Color.FromArgb((int)(a.R + (b.R - a.R) * k), (int)(a.G + (b.G - a.G) * k), (int)(a.B + (b.B - a.B) * k)); }
        static Color Dim(Color c, double k) { k = Math.Max(0, Math.Min(1, k)); return Color.FromArgb((int)(c.R * k), (int)(c.G * k), (int)(c.B * k)); }
        static double Hash(double x) { double s = Math.Sin(x * 12.9898) * 43758.5453; return s - Math.Floor(s); }
        static double Noise(double x) { double i = Math.Floor(x), f = x - i; double u = f * f * (3 - 2 * f); return Hash(i) * (1 - u) + Hash(i + 1) * u; }

        // i = LED index, n = LED count, t = time in seconds
        public static Color At(RgbMode m, int i, int n, double t)
        {
            // Long chains (several fans + a strip on one header, or a generous LED count) repeat the pattern every 24 LEDs,
            // about one fan ring, so every fan shows the full pattern instead of one slice of a huge stretched one.
            const int Span = 24; if (n > 40) { i %= Span; n = Span; }
            int k = m.Value - Base; double pos = n > 1 ? i / (double)n : 0, sp = 0.15 + (m.Speed / 100.0) * 2.4;
            Color c1 = m.Colors.Count > 0 ? Rgb.Unpack(m.Colors[0]) : Color.Red, c2 = m.Colors.Count > 1 ? Rgb.Unpack(m.Colors[1]) : Color.Black;
            Color c;
            switch (k)
            {
                case 0: c = Hue(pos - t * sp * 0.35); break;
                case 1: c = Hue(t * sp * 0.12); break;
                case 2: c = Mix(c1, c2, 0.5 + 0.5 * Math.Sin((pos * 2 - t * sp * 0.6) * Math.PI * 2)); break;
                case 3: { double head = (t * sp * 0.45) % 1, d = (head - pos + 1) % 1; c = Dim(c1, d < 0.35 ? Math.Pow(1 - d / 0.35, 2.2) : 0); break; }
                case 4: { double head = (t * sp * 0.4) % 1.3, d = head - pos; c = d >= 0 && d < 0.5 ? Dim(c1, (1 - d / 0.5) * (Hash(i * 7 + Math.Floor(t * 6)) > 0.25 ? 1 : 0.35)) : Color.Black; break; }
                case 5: c = ((i + (int)(t * sp * 6)) % 3 == 0) ? c1 : c2; break;
                case 6: c = Dim(Hue(t * sp * 0.08 + pos * 0.15), 0.1 + 0.9 * (0.5 - 0.5 * Math.Cos(t * sp * 2))); break;
                case 7: { double ph = (t * sp * 0.7) % 1; double b = Math.Exp(-Math.Pow((ph - 0.1) / 0.05, 2)) + 0.7 * Math.Exp(-Math.Pow((ph - 0.28) / 0.06, 2)); c = Dim(c1, 0.06 + 0.94 * Math.Min(1, b)); break; }
                case 8: { double s = Hash(i * 3.1 + Math.Floor(t * sp * 1.5 + Hash(i) * 10)); double tw = s > 0.82 ? 0.5 - 0.5 * Math.Cos(((t * sp * 1.5 + Hash(i) * 10) % 1) * Math.PI * 2) : 0; c = Mix(c2, c1, tw); break; }
                case 9: { double f = Noise(i * 0.9 + t * sp * 3) * 0.6 + Noise(i * 2.3 - t * sp * 5) * 0.4; c = Mix(c2, c1, Math.Min(1, f * f * 1.3)); break; }
                case 10: c = Mix(c2, c1, 0.5 + 0.5 * Math.Sin((pos * 3 - t * sp * 0.5) * Math.PI) * Noise(pos * 4 + t * sp * 0.3)); break;
                case 11: { double a = Noise(pos * 2.5 + t * sp * 0.25); { var mid = Mix(Mix(c1, c2, 0.5), Color.FromArgb(0, 120, 255), 0.35); c = a < 0.5 ? Mix(c1, mid, a * 2) : Mix(mid, c2, (a - 0.5) * 2); } break; }
                case 12: { bool left = pos < 0.5; double ph = (t * sp * 1.6) % 2; bool flash = Math.Sin(t * sp * 40) > 0; c = (ph < 1) == left ? (flash ? (left ? c1 : c2) : Color.Black) : Color.Black; break; }
                case 13: c = Math.Sin(t * sp * 18) > 0.6 ? c1 : Color.Black; break;
                default: c = c1; break;
            }
            return m.HasBrightness ? Dim(c, m.Brightness / 100.0) : c;
        }
        public static uint[] Frame(RgbMode m, int n, double t)
        {
            var o = new uint[n]; for (int i = 0; i < n; i++) o[i] = Rgb.Pack(At(m, i, n, t)); return o;
        }
    }
}
