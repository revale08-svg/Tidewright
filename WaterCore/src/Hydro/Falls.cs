// WATERFALLS (2026-11-10, task #107). Overlord: "There can be a waterfall there if you can work the physics out and have it displayed
// correctly. I've wanted those in the game".
//
// MEASURED first (Lab, open-coast mouth:0, after Basin.Blocked): Hydro's river stood against the wall of Water's sea at the top of
// a coast cliff -- a contact line of 31 columns whose surface was a median 8.5 m over the sea. The wall held the water back like a
// dam; real water goes over the edge. This file lets it go, and records each lip so the GPU can draw the falling sheet.
//
// THE OUTFALL: a wet column beside a column of Water's body (Basin.Blocked with a body level) whose surface stands over that level
// spills over its edge as a FREE OVERFALL. The flow per metre of lip passes critical depth at the lip: a broad-crested weir,
// q = C h^1.5 with C = 1.705 m^0.5/s (SI; = (2/3)^1.5 g^0.5, Henderson 1966, Open Channel Flow, 6.3), h the head over the lip (the
// column's surface less the higher of its bed and the body's level). The water leaves Hydro there: Water's body takes it.
//
// THE LIP for the GPU (GpuFalls): the brink depth y_b = 0.715 y_c, y_c = (q^2/g)^(1/3) (Rouse 1936, "Discharge characteristics of the
// free overfall", Civil Engineering 6(4)), so the speed off the lip V_b = q / y_b; the drop H = surface - the body's level.
using System;
using System.Collections.Generic;

namespace HopelessHydro
{
    internal struct FallLip
    {
        public int C, Dir;          // the column and the face (0 +i, 1 -i, 2 +j, 3 -j)
        public float Q;             // m^2/s over the lip
        public float Top, Bottom;   // the column's surface and the body's level (m on the reference)
    }

    internal sealed partial class Basin
    {
        internal const double WeirC = 1.705;          // m^0.5/s, broad-crested weir (Henderson 1966)
        internal const double FallMinDrop = 0.05;     // m: a surface this much over the body's level spills
        internal static bool Outfalls = true;         // test switch only (old way: the wall holds the water back)
        internal static bool ContactOld;              // test switch only: 2026-11-10 morning's rule (weir head over the body's level, out only)
        public double OutfallM3, OutfallM3Last;       // probe: the volume gone over the lips, in all and the last step
        public int OutfallLips;                        // probe: lips spilling the last step
        public double InflowM3; public long FreeFaces, SubmergedFaces, InflowFaces;   // probe: the body's water back in; faces by flow kind (since start)
        readonly List<FallLip> _lips = new List<FallLip>();
        FallLip[] _lipsOut = new FallLip[0];
        readonly object _lipLock = new object();

        /// <summary>The lips spilling the last step (a copy; any thread).</summary>
        public FallLip[] Lips { get { lock (_lipLock) return _lipsOut; } }

        /// <summary>After a step: every wet column beside Water's body, its surface over the body's level, spills over its lip.</summary>
        void Outfall(double dt)
        {
            OutfallM3Last = 0; _lips.Clear();
            if (!Outfalls || BodyLevel == null) { Publish(); return; }
            for (int q = 0; q < _nList; q++)
            {
                int blk = _list[q], i0 = (blk % _nb) * B, j0 = (blk / _nb) * B, i1 = Math.Min(N, i0 + B), j1 = Math.Min(N, j0 + B);
                for (int j = j0; j < j1; j++)
                    for (int i = i0; i < i1; i++)
                    {
                        int c = i + N * j;
                        if (D[c] <= DryTicks || !Known[c] || Blocked(c)) continue;
                        for (int dir = 0; dir < 4; dir++)
                        {
                            int ii = i + (dir == 0 ? 1 : dir == 1 ? -1 : 0), jj = j + (dir == 2 ? 1 : dir == 3 ? -1 : 0);
                            if (ii < 0 || jj < 0 || ii >= N || jj >= N) continue;
                            int n = ii + N * jj;
                            if (!Known[n] || !Blocked(n)) continue;
                            float lv = BodyLevel[n]; if (float.IsNaN(lv)) continue;
                            // 2026-11-10 THE CONTACT IS A WEIR WITH A TAILWATER, BOTH WAYS (Overlord: "hydro currently piles on top of water like
                            // its a solid ... they should just blend seamlessly"). The crest is the face's higher bed; Water's body is a reservoir
                            // at its level. Free flow (the lower side under the crest: a real drop, a waterfall) is the broad-crested weir; a
                            // submerged contact (both sides over the crest: a river mouth, a shore) passes q_free (1 - (H2/H1)^1.5)^0.385
                            // (Villemonte 1947, submerged weirs), which goes to 0 as the two levels meet -- so the river's surface meets the
                            // body's level instead of standing over it, and water comes back in when the body stands higher (tide, swell).
                            // Before: the head was taken over the body's LEVEL, so a river held up to q = 1.705 h^1.5 over it (1.5 m at 3 m2/s).
                            if (ContactOld)
                            {   // the old rule (test switch only): a free weir with its head over the body's LEVEL, out only
                                double e0 = Eta(c), l0 = Math.Max(Bed[c], lv), h0 = e0 - l0;
                                if (e0 < lv + FallMinDrop || h0 <= WetFace) continue;
                                double q0 = WeirC * h0 * Math.Sqrt(h0); long w0 = (long)(q0 * Dx * dt / Area / Tick), c0 = D[c] / 2; if (w0 > c0) w0 = c0; if (w0 <= 0) continue;
                                Change(c, -w0); double v0 = w0 * Tick * Area; OutfallM3 += v0; OutfallM3Last += v0; FreeFaces++;
                                _lips.Add(new FallLip { C = c, Dir = dir, Q = (float)q0, Top = (float)e0, Bottom = lv });
                                continue;
                            }
                            double eta = Eta(c), crest = Math.Max(Bed[c], Bed[n]);
                            double hi = Math.Max(eta, lv), lo = Math.Min(eta, lv), H1 = hi - crest, H2 = lo - crest;
                            if (H1 <= WetFace || Math.Abs(eta - lv) < 1e-4) continue;
                            bool free = H2 <= 0;
                            double qw = WeirC * H1 * Math.Sqrt(H1) * (free ? 1.0 : Math.Pow(1 - Math.Pow(H2 / H1, 1.5), 0.385));   // m^2/s
                            long want = (long)(qw * Dx * dt / Area / Tick);
                            // never past the levels meeting (half the difference a step) and never more than half the column
                            long meet = (long)((eta > lv ? eta - Math.Max(lv, crest) : lv - eta) * 0.5 / Tick);
                            if (want > meet) want = meet;
                            if (eta > lv) { long cap = D[c] / 2; if (want > cap) want = cap; }
                            if (want <= 0) continue;
                            double m3 = want * Tick * Area;
                            if (eta < lv) { Change(c, want); InflowM3 += m3; InflowFaces++; continue; }
                            Change(c, -want); OutfallM3 += m3; OutfallM3Last += m3; if (free) FreeFaces++; else SubmergedFaces++;
                            if (free && eta - lv >= FallMinDrop) _lips.Add(new FallLip { C = c, Dir = dir, Q = (float)qw, Top = (float)eta, Bottom = lv });
                        }
                    }
            }
            Publish();
        }

        void Publish() { var a = _lips.ToArray(); lock (_lipLock) { _lipsOut = a; } OutfallLips = a.Length; }

        /// <summary>Rouse (1936): the brink depth and the speed off the lip for q m^2/s.</summary>
        internal static void Brink(double q, double g, out double yb, out double vb)
        {
            double yc = Math.Pow(q * q / g, 1.0 / 3.0);
            yb = 0.715 * yc; vb = yb > 1e-6 ? q / yb : 0;
        }
    }
}
