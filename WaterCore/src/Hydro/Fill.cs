// FILLING A DEPRESSION, AUTOMATICALLY AND EXACTLY (0.4.0). The owner, 2026-10-17: "we need a better way of
// filling depressions. this is too slow and too inaccurate"; his plan from 2026-10-14: fill a depression to a
// few feet under the point where it would spill.
//
// From the aimed point, down to the lowest ground of its hollow (steepest descent over read ground), then the
// hollow is flooded from that bottom up, lowest ground first (a priority flood -- the method of Barnes,
// Lehman & Mulla 2014, "Priority-Flood", run from one seed): the water level is the highest ground taken in so
// far; the first ground taken in that lies BELOW that level is beyond the rim, so the level then is the
// spill height, and everything taken in up to it is the hollow. The water is put in at once, to the tick,
// a margin under the spill (CHOSEN: 1 m, the owner's "a few feet"), flat -- a lake at rest, which the
// simulation then keeps. Nothing is poured, nothing flows: no time, no overshoot, no guess.
//
// Ground not read yet is read on the way, nearest the frontier first: the flood waits for its tile. Ground
// that never finds a surface (roofed or bottomless) is a wall. The region's edge is where water would leave
// it: reaching it stops the flood there and says so (the hollow is bigger than the region). Game-free.
using System;
using System.Collections.Generic;

namespace HopelessHydro
{
    internal sealed class Fill
    {
        internal const double DefaultMargin = 1.0;   // metres under the spill (CHOSEN: "a few feet")
        internal enum State { Descending, Flooding, NeedGround, Done, Failed }

        readonly Basin _b; readonly Func<int, bool> _read; readonly int _n;
        public readonly double Margin;
        public State Now = State.Descending;
        public int Seed, Bottom = -1, Wanted = -1, Rim = -1;
        public double Level = double.NegativeInfinity, Spill = double.NaN;
        public string Reason, Error;
        public int Taken, Walls, Filled, Steps;
        public long TicksAdded;
        public bool AtEdge;

        // A binary heap of (bed, column), lowest first.
        double[] _hk = new double[1024]; int[] _hv = new int[1024]; int _hn;
        readonly bool[] _seen;
        readonly List<int> _lake = new List<int>();

        /// <param name="read">true when the ground under column c has been read (its tile done).</param>
        public Fill(Basin b, int seed, double margin, Func<int, bool> read)
        {
            _b = b; _n = b.N; Seed = seed; Margin = margin; _read = read;
            _seen = new bool[_n * _n];
        }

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

        bool _descending = true;
        readonly HashSet<int> _stale = new HashSet<int>();   // pushed before their ground was read

        /// <summary>Work for at most 'budget' columns. Returns the state; NeedGround means column Wanted must be read first.</summary>
        public State Advance(int budget)
        {
            if (Now == State.Done || Now == State.Failed) return Now;
            if (_descending)
            {
                // Steepest descent over read ground, to the bottom of the hollow.
                int c = Bottom >= 0 ? Bottom : Seed;
                while (budget-- > 0)
                {
                    if (!_read(c)) { Bottom = c; Wanted = c; return Now = State.NeedGround; }
                    if (!_b.Known[c]) { Error = "the ground there was not found (roofed or bottomless)"; return Now = State.Failed; }
                    int i = c % _n, j = c / _n, best = c; double lo = _b.Bed[c];
                    for (int d = 0; d < 4; d++)
                    {
                        int x = i + (d == 0 ? 1 : d == 1 ? -1 : 0), y = j + (d == 2 ? 1 : d == 3 ? -1 : 0);
                        if (x < 0 || y < 0 || x >= _n || y >= _n) continue;
                        int q = x + _n * y;
                        if (!_read(q)) { Bottom = c; Wanted = q; return Now = State.NeedGround; }
                        if (_b.Known[q] && _b.Bed[q] < lo) { lo = _b.Bed[q]; best = q; }
                    }
                    if (best == c)
                    {
                        Bottom = c; Level = _b.Bed[c]; _seen[c] = true; Push(Level, c);
                        _descending = false; break;
                    }
                    c = best; Steps++;
                }
                if (_descending) { Bottom = c; return Now = State.Descending; }
            }
            // The flood: lowest ground first. Ground not read yet goes to the front (it must be read to know where
            // it stands), and is put back at its real height once read.
            Now = State.Flooding;
            while (budget-- > 0)
            {
                if (_hn == 0) { Finish("it is closed in on every side by ground that was never found (overhangs or shafts)"); return Now; }
                int c = _hv[0];
                if (!_read(c)) { Wanted = c; return Now = State.NeedGround; }
                double b = _hk[0];
                Pop();
                if (_stale.Remove(c)) { if (_b.Known[c]) Push(_b.Bed[c], c); else Walls++; continue; }
                if (!_b.Known[c]) { Walls++; continue; }
                if (b < Level - 1e-9) { Rim = c; Finish("it spills over its rim"); return Now; }
                if (b > Level) Level = b;
                _lake.Add(c); Taken++;
                int i = c % _n, j = c / _n;
                if (i == 0 || j == 0 || i == _n - 1 || j == _n - 1) { AtEdge = true; Rim = c; Finish("it reaches the edge of the region before it closes -- the hollow is bigger than the region"); return Now; }
                for (int d = 0; d < 4; d++)
                {
                    int x = i + (d == 0 ? 1 : d == 1 ? -1 : 0), y = j + (d == 2 ? 1 : d == 3 ? -1 : 0);
                    int q = x + _n * y;
                    if (_seen[q]) continue;
                    _seen[q] = true;
                    if (_read(q)) { if (_b.Known[q]) Push(_b.Bed[q], q); else Walls++; }
                    else { _stale.Add(q); Push(double.NegativeInfinity, q); }
                }
            }
            return Now;
        }

        void Finish(string why)
        {
            Reason = why; Spill = Level;
            double w = Spill - Margin;
            foreach (int c in _lake)
            {
                double depth = w - _b.Bed[c];
                if (depth <= 0) continue;
                long want = (long)Math.Round(depth / Basin.Tick);
                if (want > _b.D[c]) { TicksAdded += _b.Change(c, want - _b.D[c]); Filled++; }
            }
            // The lake is level and still: its blocks sleep at once (Basin.SleepIfLevel), not after half a second of steps.
            var blocks = new HashSet<int>(); int nb = (_n + Basin.B - 1) / Basin.B;
            foreach (int c in _lake) blocks.Add((c % _n) / Basin.B + nb * ((c / _n) / Basin.B));
            SleptAtOnce = _b.SleepIfLevel(blocks);
            Now = State.Done;
        }

        public int SleptAtOnce;

        /// <summary>Why nothing went in, in words, when nothing did (null when the fill put water in). 0.4.0 in game
        /// (2026-10-17): four fills on flat ground each said only "filled: 0 m^3 into 0 columns".</summary>
        public string Nothing()
        {
            if (Now != State.Done || Filled > 0) return null;
            double deep = Bottom >= 0 ? Spill - _b.Bed[Bottom] : 0;
            if (deep < 0.05)
                return "nothing to fill: this is not a hollow -- the ground runs flat or downhill from here (lowest point " + (Bottom >= 0 ? _b.Bed[Bottom].ToString("0.00") : "?") + " m, and the water would spill at " + Spill.ToString("0.00") + " m). Aim into a dip whose sides rise all round";
            return "nothing to fill: the hollow here is only " + deep.ToString("0.00") + " m deep (bottom " + _b.Bed[Bottom].ToString("0.00") + " m, spills at " + Spill.ToString("0.00") + " m), less than the " + Margin.ToString("0.##") + " m to leave under the spill. Fill it with a smaller number: " + Brand.Command + " fill 0 fills it to the brim";
        }

        public double VolumeM3 { get { return TicksAdded * Basin.Tick * _b.Area; } }

        /// <summary>Columns pushed before their ground was read: their tiles are wanted now.</summary>
        public IEnumerable<int> Waiting { get { return _stale; } }
    }
}
