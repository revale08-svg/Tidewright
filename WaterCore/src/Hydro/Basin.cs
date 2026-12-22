// THE WATER CORE: water that is a quantity, not a picture. Game-free (tested offline in test/CoreCheck).
//
// A square of N x N columns, each Dx metres across, over the ground. Every column holds an amount of
// water, counted in whole TICKS of 2^-30 m (about a nanometre) of depth, and water only ever moves from one column to its
// neighbour as a whole number of ticks taken from one and given to the other. So the total is exact:
// Poured - Drained == Held, to the tick, on every step (LedgerError), and nothing is made or lost.
//
// HOW IT MOVES -- the shallow-water equations on a staggered grid, in the momentum-conservative form of
// Stelling & Duinmeijer (2003), "A staggered conservative scheme for every Froude number in rapidly
// varied shallow water flows" (as restated by Erwina et al., Fluids 2020): depth at column centres,
// velocity on the faces between them.
//   MOMENTUM, per face:
//     du/dt = - g (eta_b - eta_a)/Dx            the surface slope (eta = bed + depth)
//             - (advection)                      upwind, momentum-conservative: q_centre/h_face * du/dx
//                                                and the cross term the same way, so a hydraulic jump
//                                                loses the energy a real one loses
//             - g n^2 u|u| / h^(4/3)             BED FRICTION, Manning (SI), applied implicitly so it can
//                                                never reverse the flow; n = 0.030, "natural streams,
//                                                clean, straight, full stage" (Chow 1959, normal value,
//                                                Oregon State FX3 Manning's n tables, read 2026-10-16)
//   MASS: each face carries u * h_face, where h_face is the water above the HIGHER of the two beds on
//     the upwind side (hydrostatic reconstruction): a lake at rest stays at rest over any bed, and a dry
//     column cannot push. A face is only moved when it is wet; otherwise its velocity is zero.
//   No column gives more than it holds (outflows scaled to what is there). X faces move first, row by
//   row on their own threads, then Z faces, column by column. What a face cannot move this substep as a
//   whole tick (a nanometre) is OWED to it (a per-face remainder) and moved when it adds up: no random numbers, the
//   same answer on any number of threads, and flows far below a tick a step still move exactly.
// The step is split so no wave crosses more than half a column per substep (CFL).
//
// Only BLOCKS of 16 x 16 columns that hold water, and their neighbours, are worked on (Cities: Skylines 1
// skips dry blocks the same way -- read from its code 2026-10-16, technique only).
// Heights are metres relative to a reference radius chosen by the caller (the game layer measures each
// column's bed along that column's own radial direction, so the planet's curvature is in the bed).
using System;
using System.Collections.Generic;

namespace HopelessHydro
{
    internal sealed partial class Basin
    {
        internal const double Tick = 1.0 / 1073741824.0;    // metres of depth per tick (2^-30 m)
        internal const double ManningDefault = 0.030;       // Chow (1959), natural stream, clean, straight
        internal const int B = 16;                          // block size, columns
        internal const long DryTicks = 2147484;             // under 2 mm: drawn as dry
        internal const double WetFace = 1e-4;               // m: a face carries water above this

        public readonly int N;
        public readonly double Dx, Area;
        public readonly double[] Bed;       // metres (relative to the reference radius)
        public readonly long[] D;           // depth, ticks
        public readonly bool[] Known;       // the ground under the column has been read; unknown columns take no part
        public bool[] NoDraw;               // 2026-11-09: a mouth zone's columns -- Water draws its body there; Hydro's surface stops at them (null: none)
        // 2026-11-11 THE STREAMS (Stream1D): the level drawn over a stream's columns (NaN: none), its depth and velocity, and the box they span
        public float[] DrawLevel, DrawDepth, DrawUx, DrawUz;
        public int StreamI0 = int.MaxValue, StreamJ0 = int.MaxValue, StreamI1 = -1, StreamJ1 = -1, StreamDrawn;
        public volatile int FineI0, FineJ0, FineI1 = -1, FineJ1;   // 2026-11-11 the GPU stream window's columns (GpuStream draws the stream there; FineI1 < 0: none)
        public float[] BodyLevel;           // 2026-11-10: Water's sea or lake over the column (its level on the reference; NaN none): under it, outside a mouth zone, a wall
        public bool[] Wall;                 // 2026-11-09 (river meets sea): Water's sea or lake outside a mouth's holding zone -- no flow either way (null: none)
        public float[] U, V;                // face velocities, m/s: U between (i,j)-(i+1,j), V between (i,j)-(i,j+1)
        public double G = 9.81;             // m/s^2, set by the game from the planet
        public double Manning = ManningDefault;
        public bool Parallel = true;
        public bool Advection = true;       // the momentum-conservative advection term (on in the game)

        // The ledger (ticks x columns).
        public long Poured, Drained;
        public long Held { get { long s = 0; for (int i = 0; i < D.Length; i++) s += D[i]; return s; } }

        // Readouts.
        public long Steps, Substeps;
        public int ActiveBlocks, WetColumns, SubstepsLast;
        public double MaxSpeed, MaxDepth, LastMs;
        public int Fastest = -1; public bool FastestX;  // the face of the fastest water: between column Fastest and the next one along x (or z)
        public int CflCapped;
        public int Deepest = -1;            // the column holding the deepest water

        readonly int _nb;                    // blocks per side
        readonly bool[] _active, _wet, _was, _dirty, _bedDirty;
        // SLEEP (0.4.0): a wet block whose water has been still for SleepAfter steps is no longer stepped, and
        // costs nothing, until something reaches it (water poured in, its ground changed, water moved into it,
        // or a neighbour's surface standing more than WakeEta off its own across a wet face).
        public bool Sleep = true;
        internal const int SleepAfter = 30;          // steps (half a second)
        internal const float StillSpeed = 1e-3f;     // m/s: slower than this on every face is still
        // A block sleeps only when its water is FLAT to SleepEta on every face that could carry water, inside it and
        // on its edge (0.4.0, measured: a rule on speed alone let a slowly levelling lake fall asleep tilted, and
        // freeze the tilt). 1 um a face is 1 mm a kilometre at most. A sleeper wakes when an awake neighbour's
        // surface stands WakeEta off its own across such a face, or when water moves into it.
        internal const double WakeEta = 1e-5;        // m
        internal const double SleepEta = 1e-6;       // m
        readonly bool[] _asleep, _wake;
        // 2026-11-08: the water moved into (+) or out of (-) each sleeping block since it fell asleep, in ticks. It wakes when the net passes
        // WakeEta over one column (10 um), the same bar as an awake neighbour standing off. Before, ONE tick (a nanometre) woke it: with the
        // non-hydrostatic pressure short waves live as long as real ones (a 4 m ripple runs at 2.5 m/s, not sqrt(g h) = 20 m/s), and their
        // in-and-out at the edge of a levelled sea woke it 1728 times in SpongeCheck's 6 s (hydrostatic: 43). A stream or a sink still wakes it
        // at once (its net grows every step); a ripple's in-and-out cancels.
        long[] _netIn;
        readonly int[] _quiet, _sWet, _sDeep;
        readonly long[] _qSum;                       // the block's water when its quiet spell began (it must not change through it)
        readonly double[] _sMax;
        readonly int[] _sDrawn; long _sDrawnMin = -1;   // per sleeping block: columns holding the drawing's minimum (cached; -1 not yet)
        int[] _sleepList = new int[0]; int _nSleep;
        public int SleepingBlocks { get { return _nSleep; } }
        public long Wakes, Sleeps;
        public long WakesDirty, WakesMoved, WakesDisturbed;   // probe (2026-11-08): why sleepers wake -- ground/pour, water moved in, an awake neighbour standing off
        int[] _list = new int[0];            // the active blocks this step, ascending
        int[][] _rowBlocks, _colBlocks;      // per block row: its active block columns ascending; per block column: rows
        int _nList;
        bool _rescan = true, _anyDirty;                 // the next Activate looks at every column (after D was written wholesale)
        float[] _u2, _v2;                    // velocities being written this substep
        readonly float[] _qx, _qz;           // last substep's face flux, m^2/s (u * h_face)
        readonly float[] _hx, _hz;           // last substep's face depth, m
        readonly double[] _fx, _fz;          // this substep's face flow, ticks (+ from low index to high)
        readonly double[] _owe;              // owed flow per face, ticks (X faces 0..n^2-1, Z faces n^2..)
        readonly double[] _k;                // outflow scale per column

        public Basin(int n, double dx)
        {
            N = n; Dx = dx; Area = dx * dx;
            int c = n * n;
            Bed = new double[c]; D = new long[c]; Known = new bool[c];
            for (int k = 0; k < c; k++) Known[k] = true;
            U = new float[c]; V = new float[c]; _u2 = new float[c]; _v2 = new float[c];
            _qx = new float[c]; _qz = new float[c]; _hx = new float[c]; _hz = new float[c];
            _fx = new double[c]; _fz = new double[c]; _k = new double[c]; _owe = new double[2 * c];
            _nb = (n + B - 1) / B;
            _active = new bool[_nb * _nb]; _wet = new bool[_nb * _nb]; _was = new bool[_nb * _nb]; _dirty = new bool[_nb * _nb]; _bedDirty = new bool[_nb * _nb];
            _qSum = new long[_nb * _nb];
            _asleep = new bool[_nb * _nb]; _wake = new bool[_nb * _nb]; _netIn = new long[_nb * _nb]; _quiet = new int[_nb * _nb]; _sWet = new int[_nb * _nb]; _sDeep = new int[_nb * _nb]; _sMax = new double[_nb * _nb];
            _sleepList = new int[_nb * _nb]; _sDrawn = new int[_nb * _nb];
            for (int q = 0; q < _sDrawn.Length; q++) _sDrawn[q] = -1;
            _list = new int[_nb * _nb]; _rowBlocks = new int[_nb][]; _colBlocks = new int[_nb][];
            for (int k = 0; k < _nb; k++) { _rowBlocks[k] = new int[0]; _colBlocks[k] = new int[0]; }
            for (int k = 0; k < c; k++) _k[k] = 1;
        }

        public int Index(int i, int j) { return i + N * j; }
        public double Depth(int c) { return D[c] * Tick; }
        public double Surface(int c) { return Bed[c] + D[c] * Tick; }
        public double VolumeM3 { get { return Held * Tick * Area; } }

        /// <summary>The ledger must balance exactly. Returns null when it does.</summary>
        public string LedgerError()
        {
            long held = Held;
            return Poured - Drained == held ? null : ("ledger off by " + (Poured - Drained - held) + " ticks (poured " + Poured + ", drained " + Drained + ", held " + held + ")");
        }

        /// <summary>Energy above the flat surface of the same volume would be hard to define over a rough
        /// bed, so this is the plain total: potential (rho g h (bed + h/2)) + kinetic (rho h u^2 / 2), in
        /// joules per kg/m^3 of density times area. Used by the checks to see energy only ever go down.</summary>
        public double Energy()
        {
            double e = 0;
            for (int c = 0; c < D.Length; c++)
            {
                if (D[c] == 0) continue;
                double h = D[c] * Tick;
                e += G * h * (Bed[c] + 0.5 * h) * Area;
                e += 0.5 * (_hx[c] * U[c] * U[c] + _hz[c] * V[c] * V[c]) * Area;
            }
            return e;
        }

        // ------------------------------------------------------------------ putting water in, taking it out

        /// <summary>Add (ticks > 0) or remove (ticks < 0, never more than is there) water in one column;
        /// returns what actually moved. Every change of water from outside goes through here.</summary>
        public long Change(int c, long ticks)
        {
            if (ticks < 0) ticks = Math.Max(ticks, -D[c]);
            D[c] += ticks;
            if (NonHydrostatic && ticks != 0 && !_noSrc) { if (_src == null) _src = new long[N * N]; _src[c] += ticks; _anySrc = true; }   // the NH continuity's source (BasinNH)
            // Either way the block must be looked at again: water taken out of a sleeping lake (a sink, a
            // clear) has to wake it, or the hole is held as it was (0.4.0 woke only on water poured in).
            if (ticks != 0) { _dirty[(c % N) / B + _nb * ((c / N) / B)] = true; _anyDirty = true; }
            if (ticks > 0) Poured += ticks; else Drained -= ticks;
            return ticks;
        }

        /// <summary>The ground under a column moved (dug or filled). The water in it stays: raising the bed
        /// lifts it, lowering the bed lets it settle.</summary>
        public void SetBed(int c, double bed) { Bed[c] = bed; int q = (c % N) / B + _nb * ((c / N) / B); _dirty[q] = true; _bedDirty[q] = true; _anyDirty = true; }

        /// <summary>D (or U, V) was written wholesale, not through Change (a saved world put back): the next step
        /// looks at every column to find the water.</summary>
        public void Rescan() { _rescan = true; for (int q = 0; q < _asleep.Length; q++) if (_asleep[q]) { _asleep[q] = false; _quiet[q] = 0; _sDrawn[q] = -1; Wakes++; } }

        /// <summary>A block holds water (as of the last step).</summary>
        public bool BlockWet(int bi, int bj) { return bi >= 0 && bj >= 0 && bi < _nb && bj < _nb && _wet[bi + _nb * bj]; }
        public int Blocks { get { return _nb; } }

        /// <summary>The columns the active blocks span, as a box (empty: i1 &lt; i0), and how many columns in them
        /// hold at least 'min' ticks with their ground read.</summary>
        public int ActiveBox(long min, out int i0, out int j0, out int i1, out int j1)
        {
            if (_rescan || _anyDirty) Activate();           // water put in since the last step (or never stepped)
            i0 = j0 = int.MaxValue; i1 = j1 = -1; int n = 0;
            for (int q = 0; q < _nList + _nSleep; q++)
            {
                int b = q < _nList ? _list[q] : _sleepList[q - _nList], a0 = (b % _nb) * B, b0 = (b / _nb) * B, a1 = Math.Min(N, a0 + B) - 1, b1 = Math.Min(N, b0 + B) - 1;
                if (a0 < i0) i0 = a0; if (b0 < j0) j0 = b0; if (a1 > i1) i1 = a1; if (b1 > j1) j1 = b1;
                bool sleeping = q >= _nList && _asleep[b];
                if (sleeping && _sDrawnMin == min && _sDrawn[b] >= 0) { n += _sDrawn[b]; continue; }
                int cnt = 0;
                for (int j = b0; j <= b1; j++) for (int k = a0 + N * j, e = a1 + 1 + N * j; k < e; k++) if (D[k] >= min && Known[k]) cnt++;
                n += cnt;
                if (sleeping) { if (_sDrawnMin != min) { for (int z = 0; z < _sDrawn.Length; z++) _sDrawn[z] = -1; _sDrawnMin = min; } _sDrawn[b] = cnt; }
            }
            if (StreamDrawn > 0 && StreamI1 >= StreamI0)   // 2026-11-11 the streams' columns are drawn too
            { n += StreamDrawn; i0 = Math.Min(i0, StreamI0); j0 = Math.Min(j0, StreamJ0); i1 = Math.Max(i1, StreamI1); j1 = Math.Max(j1, StreamJ1); }
            return n;
        }

        // ------------------------------------------------------------------ the step

        /// <summary>Advance by dt seconds (split into substeps for stability, at most maxSub).</summary>
        public void Step(double dt, int maxSub = 8)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Activate();
            double c = 0, umax = 0;
            for (int q = 0; q < _nList; q++)
            {
                int blk = _list[q], i0 = (blk % _nb) * B, j0 = (blk / _nb) * B, i1 = Math.Min(N, i0 + B), j1 = Math.Min(N, j0 + B);
                for (int j = j0; j < j1; j++)
                    for (int k = i0 + N * j, e = i1 + N * j; k < e; k++)
                    {
                        if (D[k] > 0) { double sp = Math.Sqrt(G * D[k] * Tick); if (sp > c) c = sp; }
                        double a = Math.Abs(U[k]); if (a > umax) umax = a;
                        a = Math.Abs(V[k]); if (a > umax) umax = a;
                    }
            }
            double speed = c + umax;
            int n = speed > 0 ? (int)Math.Ceiling(dt * speed / (0.5 * Dx)) : 1;
            if (n < 1) n = 1;
            if (n > maxSub) { n = maxSub; CflCapped++; }
            double h = dt / n;
            _stepDt = dt;
            for (int s = 0; s < n; s++) { Substep(h); Substeps++; }
            if (_anySrc) { Array.Clear(_src, 0, _src.Length); _anySrc = false; }
            Outfall(dt);   // 2026-11-10 (Falls.cs): water over Water's body's level spills over its lip
            SubstepsLast = n;
            Steps++;
            Measure();
            Settle();
            LastMs = sw.Elapsed.TotalMilliseconds;
        }

        // ACTIVE BLOCKS (0.3.2: the work is over the water, not the region). A block is active when it or a
        // neighbour holds water. Water can only be in a block that was active last step (the CFL cap keeps it
        // under 4 columns a step, and a dry neighbour block is 16 wide) or one Change has poured into since; so
        // only those are looked at, and the whole region only after D was written wholesale (Rescan). A block
        // that falls dry and out of reach has its velocities and fluxes cleared once, so nothing stale is read.
        void Activate()
        {
            int nb = _nb;
            Array.Copy(_active, _was, _active.Length);
            // Wake: water poured in or ground changed (dirty), water moved in (Move set _wake), or an awake
            // neighbour's surface stands off this block's across a face that could carry water.
            for (int q = 0; q < nb * nb; q++)
            {
                if (!_asleep[q]) continue;
                bool w = _dirty[q] || _wake[q] || !Sleep;
                if (w) { if (_dirty[q]) WakesDirty++; else if (_wake[q]) WakesMoved++; }
                if (!w && NonHydrostatic)
                {
                    // 2026-11-08: the non-hydrostatic pressure reaches across a block edge AT ONCE (it is solved over all the coupled water
                    // each substep, not passed column by column), so the blocks beside ground that changed wake with it. FillCheck 8: the
                    // block beside a hole dug under a sleeping lake woke one step late and its column ended 2 mm off a lake that never slept,
                    // which the breaking that followed grew to 0.58 m.
                    int bi = q % nb, bj = q / nb;
                    w = (bi > 0 && _bedDirty[q - 1]) || (bi + 1 < nb && _bedDirty[q + 1]) || (bj > 0 && _bedDirty[q - nb]) || (bj + 1 < nb && _bedDirty[q + nb]);
                    if (w) WakesDirty++;
                }
                if (!w) { w = Disturbed(q); if (w) WakesDisturbed++; }
                if (w) { _asleep[q] = false; _quiet[q] = 0; _sDrawn[q] = -1; Wakes++; }
            }
            Array.Clear(_wake, 0, _wake.Length);
            if (_rescan)
            {
                Array.Clear(_wet, 0, _wet.Length);
                for (int j = 0; j < N; j++)
                    for (int i = 0; i < N; i++)
                        if (D[i + N * j] > 0) _wet[i / B + nb * (j / B)] = true;
                _rescan = false;
            }
            else
            {
                for (int q = 0; q < _nb * _nb; q++)
                {
                    if (_asleep[q]) { _wet[q] = true; continue; }
                    if (!_was[q] && !_dirty[q]) { _wet[q] = false; continue; }
                    int i0 = (q % nb) * B, j0 = (q / nb) * B, i1 = Math.Min(N, i0 + B), j1 = Math.Min(N, j0 + B);
                    bool w = false;
                    for (int j = j0; j < j1 && !w; j++)
                        for (int k = i0 + N * j, e = i1 + N * j; k < e; k++) if (D[k] > 0) { w = true; break; }
                    _wet[q] = w;
                }
            }
            Array.Clear(_dirty, 0, _dirty.Length); Array.Clear(_bedDirty, 0, _bedDirty.Length); _anyDirty = false;
            int act = 0, sl = 0;
            for (int bj = 0; bj < nb; bj++)
                for (int bi = 0; bi < nb; bi++)
                {
                    int q = bi + nb * bj;
                    if (_asleep[q]) { _active[q] = false; _sleepList[sl++] = q; if (_was[q]) ClearBlock(q); continue; }
                    bool a = false;
                    for (int dj = -1; dj <= 1 && !a; dj++)
                        for (int di = -1; di <= 1 && !a; di++)
                        {
                            int x = bi + di, y = bj + dj;
                            if (x >= 0 && y >= 0 && x < nb && y < nb && _wet[x + nb * y] && !_asleep[x + nb * y]) a = true;
                        }
                    _active[q] = a;
                    if (a) _list[act++] = q;
                    else if (_was[q]) ClearBlock(q);
                }
            _nList = act; ActiveBlocks = act; _nSleep = sl;
            // Per block row and per block column, the active blocks in ascending order (the moves walk them so).
            var rc = new int[nb]; var cc = new int[nb];
            for (int q = 0; q < act; q++) { rc[_list[q] / nb]++; cc[_list[q] % nb]++; }
            for (int k = 0; k < nb; k++) { if (_rowBlocks[k].Length != rc[k]) _rowBlocks[k] = new int[rc[k]]; if (_colBlocks[k].Length != cc[k]) _colBlocks[k] = new int[cc[k]]; rc[k] = 0; cc[k] = 0; }
            for (int q = 0; q < act; q++) { int bi = _list[q] % nb, bj = _list[q] / nb; _rowBlocks[bj][rc[bj]++] = bi; _colBlocks[bi][cc[bi]++] = bj; }
        }

        /// <summary>A sleeping block whose edge meets an awake block's water at a different surface, across a face
        /// that could carry water.</summary>
        bool Disturbed(int q) { return Uneven(q, WakeEta, true); }

        /// <summary>Every face inside the block that could carry water has its two surfaces within tol.</summary>
        bool FlatInside(int q, double tol)
        {
            int i0 = (q % _nb) * B, j0 = (q / _nb) * B, i1 = Math.Min(N, i0 + B), j1 = Math.Min(N, j0 + B);
            for (int j = j0; j < j1; j++)
                for (int i = i0; i < i1; i++)
                {
                    int a = i + N * j;
                    if (!Known[a]) continue;
                    if (i + 1 < i1 && Known[a + 1] && !Level(a, a + 1, tol)) return false;
                    if (j + 1 < j1 && Known[a + N] && !Level(a, a + N, tol)) return false;
                }
            return true;
        }

        bool Level(int a, int b, double tol)
        {
            double ea = Eta(a), eb = Eta(b), top = Math.Max(Bed[a], Bed[b]);
            return Math.Max(ea, eb) - top <= WetFace || Math.Abs(ea - eb) <= tol;
        }

        /// <summary>Any face on the block's edge that could carry water with the surfaces either side more than 'tol'
        /// apart (awakeOnly: only against awake neighbours).</summary>
        bool Uneven(int q, double tol, bool awakeOnly)
        {
            int bi = q % _nb, bj = q / _nb, i0 = bi * B, j0 = bj * B, i1 = Math.Min(N, i0 + B) - 1, j1 = Math.Min(N, j0 + B) - 1;
            for (int side = 0; side < 4; side++)
            {
                int nbi = bi + (side == 0 ? -1 : side == 1 ? 1 : 0), nbj = bj + (side == 2 ? -1 : side == 3 ? 1 : 0);
                if (nbi < 0 || nbj < 0 || nbi >= _nb || nbj >= _nb) continue;
                int nq = nbi + _nb * nbj;
                if (awakeOnly && (_asleep[nq] || !_active[nq])) continue;   // only an awake neighbour can disturb a sleeper
                int len = side < 2 ? j1 - j0 + 1 : i1 - i0 + 1;
                for (int t = 0; t < len; t++)
                {
                    int a, b;
                    if (side == 0) { a = i0 + N * (j0 + t); b = a - 1; }
                    else if (side == 1) { a = i1 + N * (j0 + t); b = a + 1; }
                    else if (side == 2) { a = (i0 + t) + N * j0; b = a - N; }
                    else { a = (i0 + t) + N * j1; b = a + N; }
                    if (!Known[a] || !Known[b]) continue;
                    double ea = Eta(a), eb = Eta(b), top = Math.Max(Bed[a], Bed[b]);
                    if (Math.Max(ea, eb) - top > WetFace && Math.Abs(ea - eb) > tol) return true;
                }
            }
            return false;
        }

        /// <summary>Blocks just filled level and still (a fill): asleep at once, rather than stepped for SleepAfter
        /// steps first -- 2556 blocks of a 1 km lake cost 160 ms a step on 2 cores while they settled (FillCheck).
        /// Only a block that is still on every face and level with every neighbour across a wet face.</summary>
        /// <summary>0.10.1: stop the water on every face of these columns (a sea or lake just put in at its level).
        /// Returns how many faces were moving.</summary>
        internal long Still(List<int> cols)
        {
            long moving = 0;
            foreach (int c in cols)
            {
                int i = c % N, j = c / N;
                if (U[c] != 0) { moving++; U[c] = 0; }
                if (V[c] != 0) { moving++; V[c] = 0; }
                if (i > 0 && U[c - 1] != 0) { moving++; U[c - 1] = 0; }
                if (j > 0 && V[c - N] != 0) { moving++; V[c - N] = 0; }
            }
            return moving;
        }

        internal int SleepIfLevel(IEnumerable<int> blocks)
        {
            if (!Sleep) return 0;
            int n = 0;
            foreach (int b in blocks)
            {
                if (_asleep[b]) continue;
                int i0 = (b % _nb) * B, j0 = (b / _nb) * B, i1 = Math.Min(N, i0 + B), j1 = Math.Min(N, j0 + B);
                bool still = true; int wet = 0, deep = -1; double dmax = 0; bool any = false;
                for (int j = j0; j < j1 && still; j++)
                    for (int k = i0 + N * j, e = i1 + N * j; k < e; k++)
                    {
                        if (Math.Abs(U[k]) >= StillSpeed || Math.Abs(V[k]) >= StillSpeed) { still = false; break; }
                        if (D[k] > 0) any = true;
                        if (D[k] >= DryTicks) wet++;
                        double d = D[k] * Tick; if (d > dmax) { dmax = d; deep = k; }
                    }
                if (!still || !any || !FlatInside(b, SleepEta) || Uneven(b, SleepEta, false)) continue;
                _asleep[b] = true; _netIn[b] = 0; _wet[b] = true; _dirty[b] = false; _bedDirty[b] = false; _sWet[b] = wet; _sMax[b] = dmax; _sDeep[b] = deep; n++; Sleeps++;
            }
            _anyDirty = false; for (int q = 0; q < _dirty.Length; q++) if (_dirty[q]) { _anyDirty = true; break; }
            return n;
        }

        /// <summary>THE SPONGE (0.9.1). A block of open sea -- every known column at least minDepth under 'level',
        /// its surface within tol of it and every face slower than maxSpeed -- farther than keep columns from the
        /// player's column (pi, pj; -1 for none) is put back exactly level: each column's water set to level - bed
        /// through Change (so the ledger books it, as any source), its velocities zeroed. Then those blocks are put to
        /// sleep where they are level with their neighbours. Returns the blocks levelled. The still ocean then costs
        /// nothing to step, and waves running out to sea are taken up where it starts (an absorbing layer).</summary>
        internal int Sponge(double level, double minDepth, double tol, double maxSpeed, int pi, int pj, int keep)
        {
            var done = new List<int>();
            long keep2 = (long)keep * keep;
            for (int q = 0; q < _nList; q++)
            {
                int b = _list[q];
                if (_asleep[b]) continue;
                int i0 = (b % _nb) * B, j0 = (b / _nb) * B, i1 = Math.Min(N, i0 + B), j1 = Math.Min(N, j0 + B);
                if (pi >= 0)
                {
                    long dx = Math.Max(0, Math.Max(i0 - pi, pi - (i1 - 1))), dy = Math.Max(0, Math.Max(j0 - pj, pj - (j1 - 1)));
                    if (dx * dx + dy * dy < keep2) continue;
                }
                bool ok = true; int known = 0;
                for (int j = j0; j < j1 && ok; j++)
                    for (int k = i0 + N * j, e = i1 + N * j; k < e; k++)
                    {
                        if (!Known[k]) continue;
                        known++;
                        if (Bed[k] > level - minDepth || Math.Abs(Bed[k] + D[k] * Tick - level) > tol
                            || Math.Abs(U[k]) > maxSpeed || Math.Abs(V[k]) > maxSpeed) { ok = false; break; }
                    }
                if (!ok || known == 0) continue;
                for (int j = j0; j < j1; j++)
                    for (int k = i0 + N * j, e = i1 + N * j; k < e; k++)
                    {
                        if (!Known[k]) continue;
                        long want = (long)Math.Round((level - Bed[k]) / Tick);
                        if (want != D[k]) { _noSrc = true; Change(k, want - D[k]); _noSrc = false; }   // a reset, not a flow: no NH source
                    }
                ClearBlock(b);
                done.Add(b);
            }
            if (done.Count > 0) { SpongeLevelled += done.Count; SpongeSlept += SleepIfLevel(done); }
            return done.Count;
        }
        public long SpongeLevelled, SpongeSlept;
        bool _noSrc;   // set while the sponge resets a block: its Change is not a flow, so it is no source in the NH continuity

        /// <summary>RAIN (0.9.2): 'metres' of rain onto every wet column of the awake blocks, through Change (so the
        /// ledger books it, as any source). The still sea asleep is left as it is (its level holder and sponge would
        /// only take it back). Fractions of a tick are carried to the next call. Returns ticks poured.</summary>
        internal long Rain(double metres)
        {
            if (!(metres > 0)) return 0;
            _rainCarry += metres / Tick;
            long t = (long)Math.Floor(_rainCarry);
            if (t <= 0) return 0;
            _rainCarry -= t;
            long got = 0;
            for (int q = 0; q < _nList; q++)
            {
                int blk = _list[q];
                if (_asleep[blk]) continue;
                int i0 = (blk % _nb) * B, j0 = (blk / _nb) * B, i1 = Math.Min(N, i0 + B), j1 = Math.Min(N, j0 + B);
                for (int j = j0; j < j1; j++)
                    for (int k = i0 + N * j, e = i1 + N * j; k < e; k++)
                        if (Known[k] && D[k] > 0) { got += Change(k, t); RainColumns++; }
            }
            RainPoured += got;
            return got;
        }
        double _rainCarry;
        public long RainPoured, RainColumns;

        /// <summary>After a step: blocks whose water has been still long enough go to sleep, keeping their counts.</summary>
        void Settle()
        {
            if (!Sleep) return;
            for (int q = 0; q < _nList; q++)
            {
                int b = _list[q];
                if (!_wet[b]) { _quiet[b] = 0; continue; }
                int i0 = (b % _nb) * B, j0 = (b / _nb) * B, i1 = Math.Min(N, i0 + B), j1 = Math.Min(N, j0 + B);
                bool still = true; int wet = 0, deep = -1; double dmax = 0; long sum = 0;
                for (int j = j0; j < j1 && still; j++)
                    for (int k = i0 + N * j, e = i1 + N * j; k < e; k++)
                    {
                        if (Math.Abs(U[k]) >= StillSpeed || Math.Abs(V[k]) >= StillSpeed) { still = false; break; }
                        if (D[k] >= DryTicks) wet++;
                        sum += D[k];
                        double d = D[k] * Tick; if (d > dmax) { dmax = d; deep = k; }
                    }
                if (!still || _dirty[b] || !FlatInside(b, SleepEta) || Uneven(b, SleepEta, false)) { _quiet[b] = 0; continue; }
                // The water held must not rise or fall through the quiet spell either (a standing wave's crest is
                // flat and slow, but it goes up and down): within SleepEta over the block.
                if (_quiet[b] == 0) _qSum[b] = sum;
                else if (Math.Abs(sum - _qSum[b]) > (long)(SleepEta * (i1 - i0) * (j1 - j0) / Tick)) { _quiet[b] = 0; continue; }
                if (++_quiet[b] >= SleepAfter) { _asleep[b] = true; _netIn[b] = 0; _sWet[b] = wet; _sMax[b] = dmax; _sDeep[b] = deep; Sleeps++; }
            }
        }

        void ClearBlock(int q)
        {
            int i0 = (q % _nb) * B, j0 = (q / _nb) * B, i1 = Math.Min(N, i0 + B), j1 = Math.Min(N, j0 + B);
            for (int j = j0; j < j1; j++)
                for (int k = i0 + N * j, e = i1 + N * j; k < e; k++)
                {
                    U[k] = V[k] = _u2[k] = _v2[k] = 0; _qx[k] = _qz[k] = _hx[k] = _hz[k] = 0; _fx[k] = _fz[k] = 0; _k[k] = 1;
                    if (Qnh != null) { Qnh[k] = 0; Ws[k] = 0; Breaking[k] = 0; _nhOn[k] = 0; _etaPrev[k] = Bed[k] + D[k] * Tick; }   // the surface it sleeps at: on waking, its rise is measured from there, as in a block that never slept   // 2026-11-08 the non-hydrostatic state too (a levelled block kept its old vertical speed)
                }
        }

        /// <summary>Run body(i, j) for every column of every active block, the blocks in parallel.</summary>
        void ForActive(Action<int, int> body)
        {
            Action<int> blk = q =>
            {
                int b = _list[q], i0 = (b % _nb) * B, j0 = (b / _nb) * B, i1 = Math.Min(N, i0 + B), j1 = Math.Min(N, j0 + B);
                for (int j = j0; j < j1; j++) for (int i = i0; i < i1; i++) body(i, j);
            };
            if (Parallel) System.Threading.Tasks.Parallel.For(0, _nList, blk);
            else for (int q = 0; q < _nList; q++) blk(q);
        }

        /// <summary>The awake blocks this step (block index = bi + blocks-across * bj): the only blocks whose
        /// water can have changed in it (a sleeping block's water is held as it was).</summary>
        internal int AwakeCount { get { return _nList; } }
        internal int AwakeBlock(int q) { return _list[q]; }
        internal int BlocksAcross { get { return _nb; } }
        internal bool Asleep(int blk) { return _asleep[blk]; }

        bool Active(int i, int j) { return _active[i / B + _nb * (j / B)]; }

        double H(int c) { return D[c] * Tick; }
        double Eta(int c) { return Bed[c] + D[c] * Tick; }

        void Substep(double dt)
        {
            double g = G, n2 = Manning * Manning, cap = 0.5 * Dx / dt;
            // 1. Momentum: new velocities from the old ones (written to the second buffer). Inactive blocks hold
            //    zero in both buffers (ClearBlock), so the swap leaves them zero.
            ForActive((i, j) =>
            {
                int a = i + N * j;
                _u2[a] = i + 1 < N ? Momentum(a, a + 1, true, i, j, g, n2, dt, cap) : 0f;
                _v2[a] = j + 1 < N ? Momentum(a, a + N, false, i, j, g, n2, dt, cap) : 0f;
            });
            var t = U; U = _u2; _u2 = t; t = V; V = _v2; _v2 = t;

            // 1b. 2026-11-08 THE NON-HYDROSTATIC PRESSURE (BasinNH.cs): waves of every length at their own speed, and breaking
            if (NonHydrostatic) NonHydro(dt);

            // 2. Face depth, flux and the flow this substep (ticks of the column it leaves).
            double toTicks = Dx * dt / (Area * Tick);
            ForActive((i, j) =>
            {
                int a = i + N * j;
                double hf = i + 1 < N ? FaceDepth(a, a + 1, U[a]) : 0;
                if (hf <= 0) U[a] = 0;
                _hx[a] = (float)hf; _qx[a] = (float)(U[a] * hf); _fx[a] = U[a] * hf * toTicks;
                hf = j + 1 < N ? FaceDepth(a, a + N, V[a]) : 0;
                if (hf <= 0) V[a] = 0;
                _hz[a] = (float)hf; _qz[a] = (float)(V[a] * hf); _fz[a] = V[a] * hf * toTicks;
            });

            // 3. No column gives more than it holds.
            ForActive((i, j) =>
            {
                int a = i + N * j;
                double outT = 0;
                if (_fx[a] > 0) outT += _fx[a];
                if (_fz[a] > 0) outT += _fz[a];
                if (i > 0 && _fx[a - 1] < 0) outT -= _fx[a - 1];
                if (j > 0 && _fz[a - N] < 0) outT -= _fz[a - N];
                _k[a] = outT > D[a] ? D[a] / outT : 1.0;
            });

            // 4. Move whole ticks: X faces row by row, then Z faces column by column, each in ascending order
            //    over the active blocks only (a face outside them carries nothing: Move of 0 is a no-op).
            int nn = N * N;
            For(N, j =>
            {
                var row = _rowBlocks[j / B];
                for (int r = 0; r < row.Length; r++)
                {
                    int i0 = row[r] * B, i1 = Math.Min(N - 1, i0 + B);
                    for (int i = i0; i < i1; i++)
                    {
                        int a = i + N * j;
                        double f = _fx[a];
                        if (f > 0) f *= _k[a]; else if (f < 0) f *= _k[a + 1];
                        Move(a, a + 1, f, a);
                    }
                }
            });
            For(N, i =>
            {
                var col = _colBlocks[i / B];
                for (int r = 0; r < col.Length; r++)
                {
                    int j0 = col[r] * B, j1 = Math.Min(N - 1, j0 + B);
                    for (int j = j0; j < j1; j++)
                    {
                        int a = i + N * j;
                        double f = _fz[a];
                        if (f > 0) f *= _k[a]; else if (f < 0) f *= _k[a + N];
                        Move(a, a + N, f, nn + a);
                    }
                }
            });
        }

        /// <summary>2026-11-10: Hopeless Water's body is no place for Hydro's water: a column under Water's sea or lake (its ground under
        /// the body's level, read as the ground is read) takes no part, unless it is in a mouth zone (NoDraw: held at the body's level),
        /// and the mouth zones' own walls. MEASURED 2026-11-09 (Lab, open-coast mouth): without it a river's water ran on down the
        /// sea floor beside its mouth zone, 39,904 columns ~48 m under Water's sea.</summary>
        internal bool Blocked(int c)
        {
            if (Wall != null && Wall[c]) return true;
            var L = BodyLevel; if (L == null) return false; float l = L[c];
            return !float.IsNaN(l) && Bed[c] < l - 0.05 && (NoDraw == null || !NoDraw[c]);
        }

        /// <summary>Water above the higher bed, on the side the face flows from (0 when dry).</summary>
        double FaceDepth(int a, int b, double u)
        {
            if (!Known[a] || !Known[b]) return 0;
            if (Blocked(a) || Blocked(b)) return 0;
            double top = Math.Max(Bed[a], Bed[b]);
            double hf = u > 0 ? Eta(a) - top : u < 0 ? Eta(b) - top : Math.Max(Eta(a), Eta(b)) - top;
            return hf > WetFace ? hf : 0;
        }

        /// <summary>The new velocity on the face a-b (X face when x, else Z face).</summary>
        float Momentum(int a, int b, bool x, int i, int j, double g, double n2, double dt, double cap)
        {
            if (D[a] == 0 && D[b] == 0) return 0f;
            if (!Known[a] || !Known[b]) return 0f;          // the ground there is not read yet: no flow either way
            if (Blocked(a) || Blocked(b)) return 0f;   // 2026-11-09: Water's body past a mouth's zone
            float[] W = x ? U : V;                 // this face's family
            float[] Q = x ? _qx : _qz, Qo = x ? _qz : _qx;
            double u = W[a];
            double ea = Eta(a), eb = Eta(b);
            double top = Math.Max(Bed[a], Bed[b]);
            // The face is wet if water stands above the higher bed on either side.
            if (Math.Max(ea, eb) - top <= WetFace) return 0f;
            double v = u - g * dt * (eb - ea) / Dx;
            if (Advection)
            {
                double hm = 0.5 * (H(a) + H(b));
                if (hm > WetFace)
                {
                    // Along the face's own direction: the flux at the centres either side.
                    int s = x ? 1 : N;
                    bool hasBack = x ? i > 0 : j > 0, hasFwd = x ? i + 2 < N : j + 2 < N;
                    double qa = 0.5 * (Q[a] + (hasBack ? Q[a - s] : 0));
                    double qb = 0.5 * (Q[a] + (hasFwd ? Q[a + s] : 0));
                    double adv = 0;
                    if (qa > 0 && hasBack) adv += qa * (u - W[a - s]);
                    if (qb < 0 && hasFwd) adv += qb * (W[a + s] - u);
                    // Across it: the other family's flux on the two sides.
                    int p = x ? N : 1;                      // step across
                    bool hasLo = x ? j > 0 : i > 0, hasHi = x ? j + 1 < N : i + 1 < N;
                    if (hasLo)
                    {
                        double ql = 0.5 * (Qo[a - p] + Qo[b - p]);
                        if (ql > 0) adv += ql * (u - W[a - p]);
                    }
                    if (hasHi)
                    {
                        double qh = 0.5 * (Qo[a] + Qo[b]);
                        if (qh < 0) adv += qh * (W[a + p] - u);
                    }
                    v -= dt * adv / (hm * Dx);
                }
            }
            double hf = FaceDepth(a, b, v);
            if (hf <= 0) return 0f;
            v /= 1.0 + dt * g * n2 * Math.Abs(v) / Math.Pow(hf, 4.0 / 3.0);
            if (v > cap) v = cap; else if (v < -cap) v = -cap;
            return (float)v;
        }

        void Move(int from0, int to0, double ticks, int face)
        {
            double owed = _owe[face] + ticks;
            long whole = (long)Math.Round(owed);           // nearest whole tick
            int from = from0, to = to0; long w = whole;
            if (w < 0) { from = to0; to = from0; w = -w; }
            if (w > D[from]) w = D[from];
            if (w > 0)
            {
                D[from] -= w; D[to] += w;
                int qt = (to % N) / B + _nb * ((to / N) / B), qf = (from % N) / B + _nb * ((from / N) / B);
                if (qt != qf)
                {
                    long bar = (long)(WakeEta / Tick);
                    if (_asleep[qt] && Math.Abs(System.Threading.Interlocked.Add(ref _netIn[qt], w)) > bar) _wake[qt] = true;
                    if (_asleep[qf] && Math.Abs(System.Threading.Interlocked.Add(ref _netIn[qf], -w)) > bar) _wake[qf] = true;
                }
                else if (_asleep[qt]) _wake[qt] = true;
            }
            double moved = whole < 0 ? -w : w;
            owed -= moved;
            // What could not be paid because the column ran dry is forgiven, not carried.
            if (owed > 0.5) owed = 0.5; else if (owed < -0.5) owed = -0.5;
            _owe[face] = owed;
        }

        void For(int n, Action<int> body)
        {
            if (Parallel) System.Threading.Tasks.Parallel.For(0, n, body);
            else for (int k = 0; k < n; k++) body(k);
        }

        void Measure()
        {
            double vmax = 0, dmax = 0; int wet = 0, deep = -1, fast = -1; bool fastX = true;
            for (int q = 0; q < _nList; q++)
            {
                int b = _list[q], i0 = (b % _nb) * B, j0 = (b / _nb) * B, i1 = Math.Min(N, i0 + B), j1 = Math.Min(N, j0 + B);
                for (int j = j0; j < j1; j++)
                    for (int k = i0 + N * j, e = i1 + N * j; k < e; k++)
                    {
                        if (D[k] >= DryTicks) wet++;
                        double d = D[k] * Tick; if (d > dmax || (d == dmax && d > 0 && k < deep)) { dmax = d; deep = k; }
                        double a = Math.Abs(U[k]); if (a > vmax) { vmax = a; fast = k; fastX = true; }
                        a = Math.Abs(V[k]); if (a > vmax) { vmax = a; fast = k; fastX = false; }
                    }
            }
            for (int q = 0; q < _nSleep; q++)
            {
                int b = _sleepList[q];
                if (!_asleep[b]) continue;
                wet += _sWet[b];
                if (_sMax[b] > dmax || (_sMax[b] == dmax && dmax > 0 && _sDeep[b] < deep)) { dmax = _sMax[b]; deep = _sDeep[b]; }
            }
            MaxSpeed = vmax; MaxDepth = dmax; WetColumns = wet; Deepest = deep; Fastest = fast; FastestX = fastX;
        }

        /// <summary>The active blocks as found by the sparse search equal those a full scan of every column finds
        /// (for the checks: the sparse search must never miss water).</summary>
        internal string CheckActive()
        {
            var wet = new bool[_nb * _nb];
            for (int j = 0; j < N; j++) for (int i = 0; i < N; i++) if (D[i + N * j] > 0) wet[i / B + _nb * (j / B)] = true;
            for (int q = 0; q < wet.Length; q++) if (wet[q] && !_active[q] && !_asleep[q]) return "block " + (q % _nb) + "," + (q / _nb) + " holds water but is neither active nor asleep";
            return null;
        }

        /// <summary>Flow velocity at a column (m/s, along i and j), averaged from its faces.</summary>
        public void Velocity(int i, int j, out double ux, out double uz)
        {
            int a = Index(i, j);
            ux = 0.5 * (U[a] + (i > 0 ? U[a - 1] : 0));
            uz = 0.5 * (V[a] + (j > 0 ? V[a - N] : 0));
        }
    }
}
