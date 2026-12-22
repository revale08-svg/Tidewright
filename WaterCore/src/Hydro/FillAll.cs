// FILLING EVERY HOLLOW AT ONCE, AND A SEA (0.6.0). The owner: "There has to be a way of making this more
// automatic" and "the goal is to eventually be able to fill oceans". 0.4.0's /hydro fill needs the aim on a
// hollow's floor; in game (2026-10-17) four fills were aimed at flat ground and filled nothing.
//
// FILL ALL: the whole region is flooded inward from its edge, lowest ground first (Priority-Flood, Barnes,
// Lehman & Mulla 2014, the original form: every edge column seeds the queue). Each column's SPILL LEVEL is the
// lowest height water standing on it could drain away at: the highest ground on the lowest path out to the
// edge. Where the spill level stands above the ground, the column is in a hollow; it gets water to the spill
// level less the margin. Every hollow in the region, of any shape and nested any way, comes out of one pass,
// to the tick, flat, at rest. The edge is taken as an outlet: a hollow open to the edge may be bigger than the
// region and is left. A lake smaller than MinLakeM2 is left too (a puddle in a footprint) -- CHOSEN, 25 m^2.
//
// SEA: everything below a level, joined to where you aim, is water up to that level -- the Star Citizen way
// (one sea level for a planet), here for a region. The region's edge holds it (the basin's edge is a wall).
// The owner, 2026-10-17: "none of the planets heightmap contain oceans. we will be filling terrain to a point
// to make oceans" -- so a sea is also given as a radius from the planet's centre (Sea.AtLevel), the same level
// wherever it is put, and every sea reports its radius so the next region can use the same one.
//
// Ground not read yet is read first (fill all needs the whole region: about a thousand tiles, a few seconds),
// and ground that never finds a surface is a wall. Game-free (test/FillAllCheck).
using System;
using System.Collections.Generic;

namespace HopelessHydro
{
    internal sealed class FillAll
    {
        internal const double MinLakeM2 = 25;          // CHOSEN: smaller lakes are left as dry ground
        internal enum State { NeedGround, Flooding, Lakes, Done }

        readonly Basin _b; readonly Func<int, bool> _read; readonly int _n;
        public readonly double Margin;
        public State Now = State.NeedGround;
        public int Unread, Lakes, Filled, SkippedSmall, Walls, SleptAtOnce;
        public long TicksAdded;
        public double Deepest, BiggestM2;
        readonly double[] _w;                          // spill level per column (NaN: not reached)
        readonly bool[] _seen;
        readonly int[] _from;                          // the column the flood reached each one from (-1: an edge seed)
        double[] _hk = new double[4096]; int[] _hv = new int[4096]; int _hn;
        int _scan;                                     // the unread search resumes here

        public FillAll(Basin b, double margin, Func<int, bool> read)
        {
            _b = b; _n = b.N; Margin = margin; _read = read;
            _w = new double[_n * _n]; _seen = new bool[_n * _n]; _from = new int[_n * _n];
            for (int c = 0; c < _w.Length; c++) { _w[c] = double.NaN; _from[c] = -1; }
        }

        /// <summary>Columns not read yet, one per tile is enough to ask for it (the caller asks for their tiles).</summary>
        public IEnumerable<int> Wanted(int tile)
        {
            for (int tj = 0; tj < _n; tj += tile)
                for (int ti = 0; ti < _n; ti += tile)
                {
                    int c = ti + _n * tj;
                    if (!_read(c)) yield return c;
                }
        }

        public double SpillLevel(int c) { return _w[c]; }

        /// <summary>Why column c holds the water it does (0.6.1 probe; the owner: "the fill all command created a
        /// sheet around the valley ... and did not fill the valley"). The flood reached c from the region's edge
        /// along the lowest way in; walking it back out gives where water standing at c would leave: the highest
        /// ground on that way (the spill) and the edge column it ends at.</summary>
        public string Why(int c, double dx)
        {
            if (Now != State.Done) return "the fill all has not finished";
            int n = _n, i = c % n, j = c / n;
            if (!_b.Known[c]) return "column " + i + "," + j + ": its ground was never found -- a wall to the water";
            if (double.IsNaN(_w[c])) return "column " + i + "," + j + ": the flood never reached it -- walled off by ground that was never found";
            double bed = _b.Bed[c], w = _w[c], depth = w - Margin - bed;
            int spill = c, edge = c, steps = 0; double hi = bed;
            for (int k = c; k >= 0 && steps < n * n; k = _from[k], steps++) { if (_b.Bed[k] > hi) { hi = _b.Bed[k]; spill = k; } edge = k; }      // the nearest point at the highest ground
            double dist = Math.Sqrt((spill % n - i) * (spill % n - i) + (spill / n - j) * (spill / n - j)) * dx;
            string way = "water standing here would run out over column " + (spill % n) + "," + (spill / n) + " (ground " + _b.Bed[spill].ToString("0.00") + " m, " + dist.ToString("0") + " m away) and leave the region at its edge, column " + (edge % n) + "," + (edge / n) + " (ground " + _b.Bed[edge].ToString("0.00") + " m)";
            if (w - bed < 0.01) return "column " + i + "," + j + ": ground " + bed.ToString("0.00") + " m -- NOT a hollow as the region sees it: " + way + ". Ground that drains out past the region's edge is left; a sea (" + Brand.Command + " sea) fills it to a level instead";
            if (depth <= 0) return "column " + i + "," + j + ": ground " + bed.ToString("0.00") + " m, in a hollow that spills at " + w.ToString("0.00") + " m, only " + (w - bed).ToString("0.00") + " m deep here -- less than the " + Margin.ToString("0.##") + " m left under the spill; " + way;
            return "column " + i + "," + j + ": ground " + bed.ToString("0.00") + " m, in a hollow that spills at " + w.ToString("0.00") + " m, so " + depth.ToString("0.00") + " m of water here (unless its whole lake is under " + MinLakeM2 + " m^2, which is left dry); " + way;
        }

        /// <summary>Work for about 'ms' milliseconds, in small slices (0.6.1: a fixed count of columns took 10-20 ms
        /// on a busy 2-core machine once the flood's queue grew, so the budget is time, not columns).</summary>
        public State AdvanceFor(double ms)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            do { Blocked = false; Advance(Slice); } while (Now != State.Done && !Blocked && sw.Elapsed.TotalMilliseconds < ms);
            return Now;
        }
        internal const int Slice = 2000;
        public bool Blocked;                           // the last Advance stopped at ground not read yet

        public State Advance(int budget)
        {
            if (Now == State.Done) return Now;
            if (Now == State.NeedGround)
            {
                // Every column must be read before a spill level anywhere is known.
                while (_scan < _n * _n && budget-- > 0) { if (!_read(_scan)) { Unread = _n * _n - _scan; Blocked = true; return Now; } _scan++; }
                if (_scan < _n * _n) return Now;
                Unread = 0;
                for (int c = 0; c < _n * _n; c++)
                {
                    int i = c % _n, j = c / _n;
                    if (i != 0 && j != 0 && i != _n - 1 && j != _n - 1) continue;
                    _seen[c] = true;
                    if (_b.Known[c]) Push(_b.Bed[c], c); else Walls++;
                }
                Now = State.Flooding;
            }
            if (Now == State.Lakes) { Collect(budget); return Now; }
            while (budget-- > 0)
            {
                if (_hn == 0) { Now = State.Lakes; _done = new bool[_n * _n]; break; }
                int c = _hv[0]; double lvl = _hk[0]; Pop();
                _w[c] = lvl;
                int i = c % _n, j = c / _n;
                for (int d = 0; d < 4; d++)
                {
                    int x = i + (d == 0 ? 1 : d == 1 ? -1 : 0), y = j + (d == 2 ? 1 : d == 3 ? -1 : 0);
                    if (x < 0 || y < 0 || x >= _n || y >= _n) continue;
                    int q = x + _n * y;
                    if (_seen[q]) continue;
                    _seen[q] = true;
                    if (!_b.Known[q]) { Walls++; continue; }
                    _from[q] = c;
                    Push(Math.Max(_b.Bed[q], lvl), q);
                }
            }
            return Now;
        }

        // Lakes, a slice at a time: joined columns whose water would stand at least a tick deep are gathered
        // (a flood from the next one found), then the whole lake goes in at once if it is big enough, and sleeps.
        bool[] _done; int _s; bool _inLake;
        readonly List<int> _lake = new List<int>(); readonly Stack<int> _stack = new Stack<int>();

        readonly List<int> _toSleep = new List<int>(); int _sleptUpTo;
        /// <summary>Put the next batch of filled blocks to sleep; true while some are still waiting.</summary>
        bool SleepPending()
        {
            int k = Math.Min(Sea.SleepBatch, _toSleep.Count - _sleptUpTo);
            if (k > 0) { SleptAtOnce += _b.SleepIfLevel(_toSleep.GetRange(_sleptUpTo, k)); _sleptUpTo += k; }
            return _sleptUpTo < _toSleep.Count;
        }

        void Collect(int budget)
        {
            if (SleepPending()) return;
            int nb = (_n + Basin.B - 1) / Basin.B;
            double minCols = MinLakeM2 / _b.Area;
            int scan = budget * 8;                     // looking for the next lake is cheap: 8 columns a unit
            while (budget > 0)
            {
                if (!_inLake)
                {
                    while (_s < _n * _n && (_done[_s] || !Wet(_s)) && scan-- > 0) _s++;
                    if (_s >= _n * _n) { if (!SleepPending()) Now = State.Done; return; }
                    if (scan <= 0) return;
                    _lake.Clear(); _stack.Push(_s); _done[_s] = true; _inLake = true;
                }
                while (_stack.Count > 0 && budget-- > 0)
                {
                    int c = _stack.Pop(); _lake.Add(c);
                    int i = c % _n, j = c / _n;
                    for (int d = 0; d < 4; d++)
                    {
                        int x = i + (d == 0 ? 1 : d == 1 ? -1 : 0), y = j + (d == 2 ? 1 : d == 3 ? -1 : 0);
                        if (x < 0 || y < 0 || x >= _n || y >= _n) continue;
                        int q = x + _n * y;
                        if (_done[q] || !Wet(q)) continue;
                        _done[q] = true; _stack.Push(q);
                    }
                }
                if (_stack.Count > 0) return;
                _inLake = false;
                if (_lake.Count < minCols) { SkippedSmall++; continue; }
                Lakes++;
                BiggestM2 = Math.Max(BiggestM2, _lake.Count * _b.Area);
                var blocks = new HashSet<int>();
                foreach (int c in _lake)
                {
                    double depth = _w[c] - Margin - _b.Bed[c];
                    long want = (long)Math.Round(depth / Basin.Tick);
                    if (want > _b.D[c]) { TicksAdded += _b.Change(c, want - _b.D[c]); Filled++; }
                    if (depth > Deepest) Deepest = depth;
                    blocks.Add((c % _n) / Basin.B + nb * ((c / _n) / Basin.B));
                }
                budget -= _lake.Count / 4;              // putting it in costs too
                _toSleep.AddRange(blocks);
                if (SleepPending()) return;
            }
        }

        bool Wet(int c) { return Wet(c, 1); }

        bool Wet(int c, long ticks) { return _b.Known[c] && !double.IsNaN(_w[c]) && (_w[c] - Margin - _b.Bed[c]) / Basin.Tick >= ticks; }

        public double VolumeM3 { get { return TicksAdded * Basin.Tick * _b.Area; } }

        void Push(double k, int v)
        {
            if (_hn == _hk.Length) { Array.Resize(ref _hk, _hn * 2); Array.Resize(ref _hv, _hn * 2); }
            int i = _hn++;
            while (i > 0) { int p = (i - 1) >> 1; if (_hk[p] < k || (_hk[p] == k && _hv[p] < v)) break; _hk[i] = _hk[p]; _hv[i] = _hv[p]; i = p; }
            _hk[i] = k; _hv[i] = v;
        }

        void Pop()
        {
            double k = _hk[--_hn]; int v = _hv[_hn]; int i = 0;
            while (true)
            {
                int l = 2 * i + 1; if (l >= _hn) break;
                int r = l + 1, m = r < _hn && (_hk[r] < _hk[l] || (_hk[r] == _hk[l] && _hv[r] < _hv[l])) ? r : l;
                if (_hk[m] < k || (_hk[m] == k && _hv[m] < v)) { _hk[i] = _hk[m]; _hv[i] = _hv[m]; i = m; } else break;
            }
            _hk[i] = k; _hv[i] = v;
        }
    }

    /// <summary>A sea: every column joined to the seed whose ground is below Level gets water up to Level.</summary>
    internal sealed class Sea
    {
        internal enum State { Flooding, NeedGround, Filling, Done, Failed }
        readonly Basin _b; readonly Func<int, bool> _read; readonly int _n;
        public double Level = double.NaN;               // set from the seed's ground once it is read
        bool _byLevel;
        public readonly double Above;
        public State Now = State.Flooding;
        public int Seed, Wanted = -1, Taken, Filled, Walls, SleptAtOnce;
        public long TicksAdded;
        public bool AtEdge;
        public string Error;
        readonly bool[] _seen;
        readonly Queue<int> _q = new Queue<int>();
        readonly List<int> _sea = new List<int>();

        /// <summary>The sea stands 'above' metres deep over the ground you aim at (more than 0), and everything below
        /// that level joined to it, out to the region's edge, is under it.</summary>
        public Sea(Basin b, int seed, double above, Func<int, bool> read)
        {
            _b = b; _n = b.N; Seed = seed; Above = above; _read = read; _seen = new bool[_n * _n];
            _seen[seed] = true; _q.Enqueue(seed);
        }

        /// <summary>A sea at a set level (metres on the basin's own reference -- for an ocean, one radius from the
        /// planet's centre, the same in every region): every column joined to the seed below it goes under.</summary>
        public static Sea AtLevel(Basin b, int seed, double level, Func<int, bool> read)
        {
            var s = new Sea(b, seed, 0, read); s.Level = level; s._byLevel = true; return s;
        }

        /// <summary>Work for about 'ms' milliseconds, in small slices.</summary>
        public State AdvanceFor(double ms)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            do { Advance(FillAll.Slice); } while (Now != State.Done && Now != State.Failed && Now != State.NeedGround && sw.Elapsed.TotalMilliseconds < ms);
            return Now;
        }

        public State Advance(int budget)
        {
            if (Now == State.Done || Now == State.Failed) return Now;
            if (double.IsNaN(Level))
            {
                if (!_read(Seed)) { Wanted = Seed; return Now = State.NeedGround; }
                if (!_b.Known[Seed]) { Error = "the ground there was not found (roofed or bottomless)"; return Now = State.Failed; }
                Level = _b.Bed[Seed] + Above;
            }
            if (Now == State.Filling) { Put(budget); return Now; }
            Now = State.Flooding;
            while (budget-- > 0)
            {
                if (_q.Count == 0) { Now = State.Filling; return Now; }
                int c = _q.Peek();
                if (!_read(c)) { Wanted = c; return Now = State.NeedGround; }
                _q.Dequeue();
                if (!_b.Known[c]) { Walls++; if (c == Seed) { Error = "the ground there was not found (roofed or bottomless)"; return Now = State.Failed; } continue; }
                if (_b.Bed[c] >= Level) { if (c == Seed) { Error = _byLevel ? "that sea level is below the ground you aim at -- aim at lower ground, or give a bigger radius" : "the sea must stand above the ground you aim at -- give its depth there in metres, e.g. " + Brand.Command + " sea 10"; return Now = State.Failed; } continue; }
                _sea.Add(c); Taken++;
                int i = c % _n, j = c / _n;
                if (i == 0 || j == 0 || i == _n - 1 || j == _n - 1) AtEdge = true;
                for (int d = 0; d < 4; d++)
                {
                    int x = i + (d == 0 ? 1 : d == 1 ? -1 : 0), y = j + (d == 2 ? 1 : d == 3 ? -1 : 0);
                    if (x < 0 || y < 0 || x >= _n || y >= _n) continue;
                    int q = x + _n * y;
                    if (_seen[q]) continue;
                    _seen[q] = true; _q.Enqueue(q);
                }
            }
            return Now;
        }

        /// <summary>Columns queued and not read yet (their tiles are wanted).</summary>
        public IEnumerable<int> Waiting { get { foreach (int c in _q) if (!_read(c)) yield return c; } }

        // The water goes in a slice at a time (a sea can be the whole region); each block sleeps when all of its
        // columns are in.
        int _put, _slept; readonly HashSet<int> _blocks = new HashSet<int>(); List<int> _sleep;
        internal const int SleepBatch = 128;
        void Put(int budget)
        {
            int nb = (_n + Basin.B - 1) / Basin.B;
            while (_put < _sea.Count && budget-- > 0)
            {
                int c = _sea[_put++];
                long want = (long)Math.Round((Level - _b.Bed[c]) / Basin.Tick);
                if (want > _b.D[c]) { TicksAdded += _b.Change(c, want - _b.D[c]); Filled++; }
                _blocks.Add((c % _n) / Basin.B + nb * ((c / _n) / Basin.B));
            }
            if (_put < _sea.Count) return;
            if (_sleep == null)
            {
                // 0.10.1: the sea goes in STILL -- every face of every column it filled is stopped (whatever moved there
                // before, a river's mouth or a held step, is at the sea's level now and has nowhere to go).
                Stilled = _b.Still(_sea);
                _sleep = new List<int>(_blocks); return;
            }
            // Then its blocks are put to sleep, SleepBatch a slice (a check of each block's level).
            int k = Math.Min(SleepBatch, _sleep.Count - _slept);
            SleptAtOnce += _b.SleepIfLevel(_sleep.GetRange(_slept, k)); _slept += k;
            if (_slept >= _sleep.Count) Now = State.Done;
        }

        public double VolumeM3 { get { return TicksAdded * Basin.Tick * _b.Area; } }

        /// <summary>0.10.1: while the water is going in (and its blocks being put to sleep) the region must not step.
        /// A sea goes in a slice at a time; stepped in between, every filled column stood beside an empty one up to the
        /// whole sea deep (Gaian's ocean: 950 m at 2 km from the shore) -- a dam break at every slice. The owner's
        /// 0.10.0 video and both logs (2026-10-19 05:08 and 0.9.2's 01:07): 15-30 m/s for minutes after an ocean went in,
        /// the water standing up to 110 m over the sea at the region's edge and running 25 m up the shore.</summary>
        public bool HoldsTheWater { get { return Now == State.Filling; } }
        public long Stilled;

    }
}
