// WHERE WATER COMES FROM AND GOES: springs, pours, level holders and drains. Game-free.
//
// One structure covers them all, the way Cities: Skylines 1's WaterSource does (read from its code
// 2026-10-16; technique only): a place, a radius, a rate, and optionally a TARGET LEVEL.
//   - no target: the rate is spread evenly over the columns inside the radius (a spring or a pour);
//   - with a target: water goes only where the surface is below the target, shared by how far below,
//     and never past it -- a source that fills a basin to a level and keeps it there;
//   - negative rate: a drain, taking from the columns inside the radius in proportion to their water.
// A finite Remaining volume makes a pour stop by itself. Fractions of a tick are carried to the next
// step, so a slow spring still delivers exactly its rate.
using System;
using System.Collections.Generic;

namespace HopelessHydro
{
    internal sealed class Source
    {
        public int Id;
        public string Kind;                 // "pour", "spring", "level", "drain"
        public double I, J;                 // centre, in columns (fractional)
        public double Radius = 2;           // metres
        public double Rate;                 // m^3/s; negative drains
        public double Target = double.NaN;  // surface level, metres (same reference as the basin's beds)
        public double Remaining = double.PositiveInfinity;  // m^3 still to deliver (pours)
        public double Delivered;            // m^3 so far (+ in, - out)
        public double Scale = 1;            // 0.9.2: the rain's runoff on the planet's river sources (x Rate; set each step)
        public string To;                   // 2026-10-26: a river leaving the square ("hyd exit"): the body down its course that takes its water
        double _carry;                      // fraction of a tick owed
        bool _mouthFilled;                  // 2026-11-09: a mouth zone filled to its level once
        // 0.9.2 CHANNEL PREFILL ("hyd channel"): columns and the depth each is brought up to, ONCE, as soon as its
        // ground is read -- the river is there when the player arrives, not minutes later as a spring's trickle
        // runs down an empty bed. Booked in the ledger like any source. Not saved: a channel source restored from
        // a save has no columns and simply finishes (the water it put in was saved with the basin).
        public int[] Cols;
        public float[] Fill;
        // 2026-11-11 THE STREAMS ("hyd streams", Stream1D): the packed lines (Stream1D.Stride per point) and the ground at a grid point
        public double[] Line;
        internal Func<double, double, double> Ground;
        internal Stream1D Net;
        internal double[] SavedVol;   // the streams' water as saved (put back on the first step)
        bool[] _filled; int _left = -1;
        public int ColumnsFilled, ColumnsAlreadyWet;
        public int ColumnsUnderBody;            // 2026-11-10: channel columns left dry because Water's body is there (Basin.Blocked)

        public bool Done { get { return Remaining <= 0; } }

        /// <summary>0.9.2: the planet's own river sources, which the rain's runoff scales (CHOSEN). A command's pour,
        /// spring or drain is the player's and keeps its rate; the level holders take what comes, so they scale too.</summary>
        internal static bool RunsOff(string kind) { return kind == "hyd streams" || kind == "hyd spring" || kind == "hyd inflow" || kind == "hyd gain" || kind == "hyd exit" || kind == "hyd sea" || kind == "hyd lake"; }

        /// <summary>Apply dt seconds of this source. Returns ticks moved (+ in, - out).</summary>
        public long Apply(Basin b, double dt)
        {
            if (Kind == "hyd channel") return ApplyChannel(b);
            if (Kind == "hyd streams")
            {
                if (Ground == null) Ground = HydroSession.StreamGround(HydroSession.Region);   // restored from a save
                if (Stream1D.Off || Line == null || Ground == null) return 0;
                if (Net == null) { var bw = System.Diagnostics.Stopwatch.StartNew(); Net = Stream1D.Build(b, Line, Ground, b.Dx); Net.BuildMs = bw.Elapsed.TotalMilliseconds; if (SavedVol != null && SavedVol.Length == Net.Nodes) { Array.Copy(SavedVol, Net.Vol, Net.Nodes); SavedVol = null; } HydroSession.LogLine(Net.Describe()); }
                long before0 = b.Poured - b.Drained; Net.Step(b, dt, Scale); long net = (b.Poured - b.Drained) - before0;
                Delivered += net * Basin.Tick * b.Area; return net;
            }
            if (Done || Rate == 0) return 0;
            if (Kind == "hyd mouth" && !_mouthFilled && Cols != null && !double.IsNaN(Target))
            {   // 2026-11-09: the mouth zone is the body's water: filled to its level at once (as the channel prefill), then held both ways below
                long put = 0; bool all = true;
                foreach (int c in Cols) { if (c < 0 || c >= b.Known.Length) continue; if (!b.Known[c]) { all = false; continue; } double d = (Target - b.Surface(c)) / Basin.Tick; if (d >= 1) put += b.Change(c, (long)d); }
                if (all) _mouthFilled = true; Delivered += put * b.Area * Basin.Tick; return put;
            }
            double vol = Math.Abs(Rate) * Scale * dt;
            if (Rate > 0 && vol > Remaining) vol = Remaining;
            double want = vol / (b.Area * Basin.Tick) + _carry;
            long budget = (long)Math.Floor(want);
            _carry = want - budget;
            if (budget <= 0) return 0;

            var cells = Cells(b);
            if (cells.Count == 0) { _carry = 0; return 0; }
            long moved = 0;
            if (Rate < 0)
            {
                long have = 0; foreach (int c in cells) have += b.D[c];
                if (have == 0) { _carry = 0; return 0; }
                long take = Math.Min(budget, have);
                long left = take;
                for (int k = 0; k < cells.Count && left > 0; k++)
                {
                    int c = cells[k];
                    long share = k == cells.Count - 1 ? left : (long)Math.Floor((double)take * b.D[c] / have);
                    share = Math.Min(Math.Min(share, b.D[c]), left);
                    moved += b.Change(c, -share);
                    left -= share;
                }
                // Anything still owed comes from whichever columns have it.
                for (int k = 0; k < cells.Count && left > 0; k++)
                {
                    long got = -b.Change(cells[k], -Math.Min(left, b.D[cells[k]]));
                    moved -= got; left -= got;
                }
                if (left > 0) _carry = 0;
            }
            else if (double.IsNaN(Target))
            {
                long each = budget / cells.Count, rest = budget % cells.Count;
                for (int k = 0; k < cells.Count; k++)
                {
                    long t = each + (k < rest ? 1 : 0);
                    if (t > 0) moved += b.Change(cells[k], t);
                }
            }
            else
            {
                // Hold the target both ways (as Cities: Skylines 1's natural sources do): first take back
                // what stands above it, then fill what is below it, shared by deficit, never past it.
                // Like CS1, it closes at most half the gap in a step, so it eases onto the level.
                long deficit = 0, surplus = 0;
                var need = new long[cells.Count];
                for (int k = 0; k < cells.Count; k++)
                {
                    double d = (Target - b.Surface(cells[k])) / Basin.Tick;
                    need[k] = d >= 1 ? (long)d : d <= -1 ? -(long)Math.Min(-d, b.D[cells[k]]) : 0;
                    if (need[k] > 0) deficit += need[k]; else surplus -= need[k];
                }
                long left = Math.Min(budget, (surplus + 1) / 2);
                for (int k = 0; k < cells.Count && left > 0; k++)
                    if (need[k] < 0)
                    {
                        long t = Math.Min(-need[k], left);
                        long got = -b.Change(cells[k], -t);
                        moved -= got; left -= got;
                    }
                left = budget - (-moved);
                if (deficit > 0 && left > 0)
                {
                    long give = Math.Min(left, (deficit + 1) / 2), rem = give;
                    for (int k = 0; k < cells.Count && rem > 0; k++)
                    {
                        if (need[k] <= 0) continue;
                        long t = (long)Math.Floor((double)give * need[k] / deficit);
                        t = Math.Min(Math.Min(t, need[k]), rem);
                        if (t > 0) { moved += b.Change(cells[k], t); rem -= t; }
                    }
                    for (int k = 0; k < cells.Count && rem > 0; k++)
                    {
                        // Rounding in the first pass may have left room below the target.
                        long t = Math.Min(rem, Math.Max(0, (long)((Target - b.Surface(cells[k])) / Basin.Tick)));
                        if (t > 0) { moved += b.Change(cells[k], t); rem -= t; }
                    }
                    left -= give - rem;
                }
                _carry = 0;   // a level source never banks unused rate
            }
            double m3 = moved * b.Area * Basin.Tick;
            Delivered += m3;
            if (Rate > 0 && !double.IsPositiveInfinity(Remaining) && m3 > 0) Remaining = Math.Max(0, Remaining - m3);
            return moved;
        }

        long ApplyChannel(Basin b)
        {
            if (Done) return 0;
            if (Cols == null || Fill == null || Cols.Length != Fill.Length) { Remaining = 0; return 0; }
            if (_left < 0) { _filled = new bool[Cols.Length]; _left = Cols.Length; }
            long moved = 0;
            for (int k = 0; k < Cols.Length; k++)
            {
                if (_filled[k]) continue;
                int c = Cols[k];
                if (c < 0 || c >= b.D.Length) { _filled[k] = true; _left--; continue; }
                if (!b.Known[c]) continue;                                   // its ground is not read yet
                _filled[k] = true; _left--;
                if (b.Blocked(c)) { ColumnsUnderBody++; continue; }   // 2026-11-10: Water's sea or lake is there (Lab probe: 424 walled columns were wet -- this prefill put the water in)
                long want = (long)Math.Floor(Fill[k] / Basin.Tick) - b.D[c];
                if (want > 0) { moved += b.Change(c, want); ColumnsFilled++; }
                else ColumnsAlreadyWet++;
            }
            double m3 = moved * b.Area * Basin.Tick;
            Delivered += m3;
            if (_left == 0) Remaining = 0;
            return moved;
        }

        List<int> Cells(Basin b)
        {
            var list = new List<int>();
            if (Cols != null && Kind != "hyd channel") { foreach (int c in Cols) if (c >= 0 && c < b.Known.Length && b.Known[c]) list.Add(c); return list; }   // 2026-11-09: a mouth's zone
            double r = Math.Max(Radius / b.Dx, 0.5);
            int i0 = Math.Max(0, (int)Math.Floor(I - r)), i1 = Math.Min(b.N - 1, (int)Math.Ceiling(I + r));
            int j0 = Math.Max(0, (int)Math.Floor(J - r)), j1 = Math.Min(b.N - 1, (int)Math.Ceiling(J + r));
            for (int j = j0; j <= j1; j++)
                for (int i = i0; i <= i1; i++)
                {
                    double dx = i + 0.5 - I, dz = j + 0.5 - J;
                    if (dx * dx + dz * dz <= r * r && b.Known[b.Index(i, j)] && (Rate < 0 || !b.Blocked(b.Index(i, j)))) list.Add(b.Index(i, j));   // 2026-11-10: a source pours nothing under Water's sea or lakes (Lab: 63 walled columns wet)
                }
            if (list.Count == 0)
            {
                int ci = Math.Min(b.N - 1, Math.Max(0, (int)Math.Floor(I))), cj = Math.Min(b.N - 1, Math.Max(0, (int)Math.Floor(J)));
                if (b.Known[b.Index(ci, cj)] && (Rate < 0 || !b.Blocked(b.Index(ci, cj)))) list.Add(b.Index(ci, cj));   // unknown ground: the source waits
            }
            return list;
        }

        /// <summary>Take every drop inside a radius at once. Returns ticks removed.</summary>
        public static long DrainAll(Basin b, double I, double J, double radius)
        {
            var s = new Source { I = I, J = J, Radius = radius };
            long got = 0;
            foreach (int c in s.Cells(b)) got += -b.Change(c, -b.D[c]);
            return got;
        }
    }
}
