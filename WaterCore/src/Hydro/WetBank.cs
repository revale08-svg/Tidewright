// WET BANKS (0.5.0), after Star Citizen's wet shore band (vault: "Star Citizen water part 2"; technique only):
// they darken the terrain in a band above the water so the shore reads as wet. Here the band is not a fixed
// width: it is the ground the water has actually LEFT -- a lake that drops, a wave that ran up, a river that
// fell -- and it dries back to the ground's own colour. Wet soil is darker than dry soil (its reflectance falls
// with water content), so a dark wash over the ground is the right sign.
//   Colour   (0.032, 0.023, 0.019): Star Citizen's wet-edge colour (their number).
//   Darkest  0.45 alpha at the moment the water leaves -- CHOSEN, by eye; not measured.
//   Drying   linear to nothing over DryS = 300 s -- CHOSEN. Real soil takes hours to days; five minutes is so
//            a player sees it change, and is the first number to revisit.
//   Never    a column that was never wet is never darkened; a column under water is drawn as water, not bank.
// Game-free bookkeeping (test/WetBankCheck); the drawing is HydroSession.DrawBanks.
using System;
using System.Collections.Generic;
using HopelessWorlds;

namespace HopelessHydro
{
    internal sealed class WetBank
    {
        internal const double DryS = 300, Darkest = 0.45;
        internal const int MaxBank = 60000;             // columns held as wet bank at once (oldest dropped first)
        readonly double[] _left;                        // when the water left the column (NaN: it has not)
        readonly bool[] _wet, _listed;
        readonly List<int> _bank = new List<int>();
        internal int N { get; private set; }
        internal int Dropped;

        internal WetBank(int n)
        {
            N = n; _left = new double[n * n]; _wet = new bool[n * n]; _listed = new bool[n * n];
            for (int c = 0; c < _left.Length; c++) _left[c] = double.NaN;
        }

        int[] _wetIn;               // per block: how many of its columns this bank holds as wet

        /// <summary>After a step: every column that could have changed is looked at once -- those of the blocks
        /// awake now, and of any block still held wet here that is neither awake nor asleep (its water went all
        /// at once, so the basin no longer steps it). A sleeping block's water is held as it was. One that was
        /// wet and is now dry starts drying from 'now'; one wet again stops.</summary>
        internal void Update(Basin b, double now, double wetFrom)
        {
            long min = (long)(wetFrom / Basin.Tick);
            int nb = b.BlocksAcross, B = Basin.B, n = b.N;
            if (_wetIn == null || _wetIn.Length != nb * nb) Recount(nb, B, n);
            for (int q = 0; q < b.AwakeCount; q++) Look(b, b.AwakeBlock(q), nb, B, n, min, now);
            for (int blk = 0; blk < _wetIn.Length; blk++) if (_wetIn[blk] > 0 && !b.Asleep(blk)) Look(b, blk, nb, B, n, min, now);
            // Drop what has dried or is wet again; oldest first if over the cap.
            int k = 0;
            for (int q = 0; q < _bank.Count; q++)
            {
                int c = _bank[q];
                // Water back over it counts even in a block that went straight to sleep (a fill does that).
                if (!_wet[c] && b.Known[c] && b.D[c] >= min) { _wet[c] = true; _wetIn[(c % n) / B + nb * ((c / n) / B)]++; }
                if (_wet[c] || !(now - _left[c] < DryS)) { _listed[c] = false; continue; }
                _bank[k++] = c;
            }
            _bank.RemoveRange(k, _bank.Count - k);
            if (_bank.Count > MaxBank)
            {
                _bank.Sort((x, y) => _left[y].CompareTo(_left[x]));     // newest first
                for (int q = MaxBank; q < _bank.Count; q++) _listed[_bank[q]] = false;
                Dropped += _bank.Count - MaxBank;
                _bank.RemoveRange(MaxBank, _bank.Count - MaxBank);
            }
        }

        /// <summary>Mark every column wet that holds water now (a restored save, a fill): water that was there
        /// when we started looking leaves a bank when it goes, like any other.</summary>
        internal void Seed(Basin b, double wetFrom)
        {
            long min = (long)(wetFrom / Basin.Tick);
            for (int c = 0; c < _wet.Length; c++) _wet[c] = b.Known[c] && b.D[c] >= min;
            Recount(b.BlocksAcross, Basin.B, b.N);
        }

        void Recount(int nb, int B, int n)
        {
            _wetIn = new int[nb * nb];
            for (int c = 0; c < _wet.Length; c++) if (_wet[c]) _wetIn[(c % n) / B + nb * ((c / n) / B)]++;
        }

        void Look(Basin b, int blk, int nb, int B, int n, long min, double now)
        {
            int i0 = (blk % nb) * B, j0 = (blk / nb) * B, i1 = Math.Min(n, i0 + B), j1 = Math.Min(n, j0 + B);
            for (int j = j0; j < j1; j++)
                for (int i = i0; i < i1; i++)
                {
                    int c = i + n * j;
                    bool w = b.Known[c] && b.D[c] >= min;
                    if (w) { if (!_wet[c]) { _wet[c] = true; _wetIn[blk]++; } continue; }
                    if (!_wet[c]) continue;
                    _wet[c] = false; _wetIn[blk]--; _left[c] = now;
                    if (!_listed[c]) { _listed[c] = true; _bank.Add(c); }
                }
        }

        internal int Count { get { return _bank.Count; } }
        internal int Column(int q) { return _bank[q]; }
        /// <summary>How dark the column is now: Darkest as the water leaves, nothing after DryS.</summary>
        internal double Wetness(int c, double now)
        {
            if (_wet[c] || double.IsNaN(_left[c])) return 0;
            double t = now - _left[c];
            return t < 0 ? Darkest : t >= DryS ? 0 : Darkest * (1 - t / DryS);
        }
    }
}
