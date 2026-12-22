// HOPELESS WORLDS SHARED SOURCE (Hydro 0.18.0 / Water 0.10.0, 2026-10-23): compiled into BOTH Hopeless Hydro and Hopeless Water,
// kept byte-identical (Hydro's src/worlds is the master).
//
// THE STORM SEA'S WHITECAPS AND FOAM (the shader half is BillboardWater.hlsli: HW_StormScores / HW_StormFoamCover / HW_StormCrestLight).
// Owner, 2026-10-23, with a GIF of a storm sea: "I want it to look like [the gif] but only at sea." Driven by the sea's wind
// (SeaWind), drawn by Hopeless Water's GPU sea only (HW_StormIn is never set for a billboard, a lake or a river).
//
// HOW MUCH IS WHITE (looked up 2026-10-23):
//   - Monahan & O'Muircheartaigh (1980, J. Phys. Oceanogr. 10): the whitecap fraction W = 3.84e-6 U10^3.41 -- 0.4 % at 7 m/s,
//     2.7 % at 12, 10 % at 20, 22 % at 25. Of it, the active caps (a crest breaking now) are the smaller part: CHOSEN 30 %, the
//     residual foam they leave 70 % (Monahan & Woolf's stage A / stage B split: A is a fraction of B and short-lived).
//   - The Beaufort scale (WMO): force 3-4 "crests begin to break ... scattered white horses"; 7 "white foam from breaking waves
//     begins to be blown in streaks along the direction of the wind"; 8 "edges of crests begin to break into spindrift";
//     9 "dense streaks of foam"; 10 "the whole surface of the sea takes on a white appearance". The residual foam therefore stays
//     in patches below force 7 and is drawn out into streaks along the wind from 7 (13.9 m/s), fully by 9 (20.8 m/s).
//   - The foam drifts with the wind's surface current, about 3 % of U10 (the classic Ekman-layer surface drift, CHOSEN).
// WHERE: the active caps sit high on the drawn wave (the crest's height over the still water, in its standard deviation) and in
// breaking groups; which pixel is white is a score made of world-anchored value noise and that height. The thresholds that make
// the white AREA come out at Monahan's fraction are found here, from the scores' own distribution (the shader's very noise,
// sampled; the wave height Gaussian with the body's sigma), so the coverage is what the papers measured -- checked on the GPU by
// GpuCheck S.
using System;
using System.Collections.Generic;

namespace HopelessWorlds
{
    internal static class StormSea
    {
        internal const double ActiveShare = 0.30;     // CHOSEN: of the whitecap fraction, the active caps
        internal const double StreakFrom = 13.9, StreakFull = 20.8;   // Beaufort 7 and 9 (m/s)

        /// <summary>Monahan &amp; O'Muircheartaigh 1980: the whitecap fraction at a 10 m wind (0..1).</summary>
        internal static double Whitecap(double u10) { return Math.Max(0, Math.Min(1, 3.84e-6 * Math.Pow(Math.Max(0, u10), 3.41))); }

        // ---- the shader's noise, the same arithmetic (BillboardWater.hlsli HW_Hash / HW_Noise)
        internal static double Hash(int x, int y)
        {
            uint h = unchecked((uint)x * 1597334677u ^ (uint)y * 3812015801u);
            h ^= h >> 16; h = unchecked(h * 2246822519u); h ^= h >> 13;
            return (h & 0x00ffffffu) / 16777215.0;
        }
        internal static double Noise(double px, double py)
        {
            int cx = (int)Math.Floor(px), cy = (int)Math.Floor(py);
            double fx = px - cx, fy = py - cy;
            double ux = fx * fx * fx * (fx * (fx * 6 - 15) + 10), uy = fy * fy * fy * (fy * (fy * 6 - 15) + 10);
            double a = Hash(cx, cy) + (Hash(cx + 1, cy) - Hash(cx, cy)) * ux;
            double b = Hash(cx, cy + 1) + (Hash(cx + 1, cy + 1) - Hash(cx, cy + 1)) * ux;
            return a + (b - a) * uy;
        }
        internal static double High(double h, double sigma) { return sigma > 1e-3 ? Math.Max(0, Math.Min(1, (h / sigma - 0.6) / 1.4)) : 0.5; }
        static double Smooth(double e0, double e1, double x) { double t = Math.Max(0, Math.Min(1, (x - e0) / (e1 - e0))); return t * t * (3 - 2 * t); }

        /// <summary>HW_StormScores, the same arithmetic: the active and residual scores at wind-frame point (px downwind, py).</summary>
        internal static void Scores(double px, double py, double h, double t, double u10, double sigma, out double sA, out double sR)
        {
            double qx = px - 0.03 * u10 * t, qy = py;
            double grp = Noise(qx * 0.010 + t * 0.05, qy * 0.022 + 3.7);
            double ax = qx * 0.35 + 11.3, ay = qy * 0.50 - t * 0.2;
            double torn = (4 * Noise(ax, ay) + 2 * Noise(ax * 2.03 + 5.7, ay * 2.03 + 5.7) + Noise(ax * 4.11 - 3.1, ay * 4.11 - 3.1)) / 7;
            sA = 0.45 * grp + 0.30 * High(h, sigma) + 0.25 * torn;
            double streaky = Smooth(StreakFrom, StreakFull, u10);
            double sx = qx * (0.05 + (0.010 - 0.05) * streaky) - 5.1, sy = qy * (0.08 + (0.35 - 0.08) * streaky) + 2.3;
            double str = (2 * Noise(sx, sy) + Noise(sx * 2.03 + 1.9, sy * 2.03 + 1.9)) / 3;
            double lace = 1 - Math.Abs(2 * str - 1);
            double fx = qx * 0.30 + 2.9, fy = qy * 0.80 + 8.1;
            double fine2 = (2 * Noise(fx, fy) + Noise(fx * 2.07 - 4.3, fy * 2.07 - 4.3)) / 3;
            double brk = Noise(qx * 0.08 + 7.7, qy * 0.20 - 1.3);
            sR = 0.55 * lace + 0.25 * brk + 0.20 * fine2;
        }

        // the scores' distributions, sampled once (the noise is stationary: its distribution does not depend on where or when)
        static double[] _active0, _activeWave, _resid;
        static readonly object _lock = new object();
        const int Samples = 200000;

        static void Sample()
        {
            lock (_lock)
            {
                if (_resid != null) return;
                var rnd = new Random(20261023);
                var a0 = new double[Samples]; var aw = new double[Samples]; var r = new double[Samples];
                for (int i = 0; i < Samples; i++)
                {
                    double px = rnd.NextDouble() * 50000 - 25000, py = rnd.NextDouble() * 50000 - 25000;
                    // a Gaussian wave height of sigma 1 (Box-Muller)
                    double g = Math.Sqrt(-2 * Math.Log(1 - rnd.NextDouble())) * Math.Cos(2 * Math.PI * rnd.NextDouble());
                    double sA, sR;
                    Scores(px, py, g, 0, 20, 1, out sA, out sR); aw[i] = sA;
                    Scores(px, py, 0, 0, 20, 0, out sA, out sR); a0[i] = sA;
                    Scores(px, py, 0, 0, 5, 0, out sA, out sR); r[i] = sR;          // (its distribution is the same at any wind)
                }
                Array.Sort(a0); Array.Sort(aw); Array.Sort(r);
                _active0 = a0; _activeWave = aw; _resid = r;
            }
        }

        static double Quantile(double[] sorted, double above)
        {
            // the score with this share of the samples above it
            if (above <= 0) return 2.0;                   // nothing reaches it
            if (above >= 1) return -1.0;
            int k = (int)Math.Round((1 - above) * (sorted.Length - 1));
            return sorted[Math.Max(0, Math.Min(sorted.Length - 1, k))];
        }

        /// <summary>The shader's HW_StormIn for a sea at this wind, with sigma the drawn wave height's standard deviation (0 none).</summary>
        internal static void ShaderIn(double u10, double sigma, out float x, out float y, out float z, out float w)
        {
            Sample();
            double W = Whitecap(u10);
            x = (float)u10; y = (float)Math.Max(0, sigma);
            z = (float)Quantile(sigma > 1e-3 ? _activeWave : _active0, ActiveShare * W);
            w = (float)Quantile(_resid, (1 - ActiveShare) * W);
        }
    }
}
