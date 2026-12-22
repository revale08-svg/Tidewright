// THE WATER CORE, EXTENDED (2026-11-08): THE NON-HYDROSTATIC PRESSURE. The Overlord: "the fix is to extend the core".
//
// Why: the core (Basin.cs) solves the shallow-water equations, where the pressure is hydrostatic (the weight of the water above). Then
// every wave travels at sqrt(g h) whatever its length: measured in the Lab's wave tank, 6 s waves in 3 m of water ran at 5.41 m/s where
// real ones run at 5.12 (Airy); in deep water a wind wave would run tens of times too fast. Real water also pushes UP when it accelerates
// up and down -- the non-hydrostatic pressure -- and that is what slows short waves (dispersion) and lets a wave steepen and break.
//
// How (the depth-integrated non-hydrostatic model of Yamazaki, Kowalik & Cheung 2009, "Depth-integrated, non-hydrostatic model for wave
// breaking and run-up", Int. J. Numer. Meth. Fluids 61, 473-497; the same pressure-correction family as SWASH, Zijlema, Stelling & Smit
// 2011, Coastal Eng. 58, 992-1012, which is built on the same staggered scheme as this core, Stelling & Duinmeijer 2003):
//   q   the non-hydrostatic pressure at the bed (per unit density), at the column centres; the depth-averaged one is q / 2
//   ws  the vertical velocity at the surface; at the bed wb = u . grad(bed) (the bed is followed)
//   momentum, per face:   u = u* - dt [ (1/2) dq/dx + (q / (2 D)) d(eta + bed)/dx ]          (u* the hydrostatic step's velocity)
//   vertical, per column: ws = ws_old + dt 2 q / D
//   continuity, per column (it closes the system):  du/dx + dv/dy + (ws - wb) / D = 0
// Putting the first two into the third gives one linear equation per wet column in q (a five-point Poisson-type system), solved by
// red-black Gauss-Seidel with over-relaxation, warm-started from the last substep's q. Then the corrected u, v move the water exactly as
// before (the ticks, the ledger: unchanged), so mass stays exact.
// BREAKING (Smit, Zijlema & Stelling 2013, "Depth-induced wave breaking in a non-hydrostatic, near-shore wave model", Coastal Eng. 76,
// 1-16; the hydrostatic front approximation): where the surface rises faster than ALPHA sqrt(g D) (ALPHA 0.6) the column breaks: its q is
// held at 0, so the front is a hydrostatic bore, which the core's momentum-conservative scheme already treats as a moving hydraulic jump
// that loses energy as a real broken wave does; it stays broken while the surface rises faster than BETA sqrt(g D) (BETA 0.3) and the front
// moves on with the wave. Breaking[c] tells the look where a wave is breaking now (foam, spray: from breaking only).
using System;

namespace HopelessHydro
{
    internal sealed partial class Basin
    {
        /// <summary>The non-hydrostatic pressure (dispersion and breaking). ON: the Lab's tank showed the hydrostatic core can neither carry
        /// short waves at their speed nor break them (2026-11-08).</summary>
        public bool NonHydrostatic = Environment.GetEnvironmentVariable("HYDRO_NH") != "0";   // ON (2026-11-08: the full test/hydro set passes with it); HYDRO_NH=0 brings back the hydrostatic core for a comparison
        // ONSET (measured in the Lab's wave tank, 6 s waves 1 m high on a 1:15 beach, Iribarren 0.5: Battjes 1974's breaker index
        // H/h = 1.062 xi^0.17 = 0.94): Smit's 0.6 alone broke at H/h 1.20 (late: one layer steepens less than SWASH's several);
        // Kazolea et al. 2014's lower rise bound 0.35 with Schaffer, Madsen & Deigaard 1993's breaking angle 20 deg: H/h 0.94
        public double BreakAlpha = 0.35, BreakBeta = 0.3;            // the rise's onset and (Smit et al. 2013) persistence
        public double BreakSlope = Math.Tan(20 * Math.PI / 180);     // a front steeper than 20 deg breaks (Schaffer et al. 1993)
        public double BreakFrontRise = double.Parse(Environment.GetEnvironmentVariable("HYDRO_FRONTRISE") ?? "0.1", System.Globalization.CultureInfo.InvariantCulture);   // ... while rising faster than this x sqrt(gD). Lab tank 2026-11-08 (6 s waves, 1:15 beach, Battjes 1974 H/h 0.94): 0.0001 -> 0.93, 0.02 -> 0.88, 0.05 -> 0.86, 0.1 -> 0.94, 0.3 -> 1.10; 0 broke still water on rounding noise (FillCheck 8)
        public int NhIterations = 400;                               // red-black SOR sweeps a substep at most (warm-started)
        /// <summary>The solve stops when no column's pressure changed by more than this in a sweep (m^2/s^2: 1e-6 m of head).
        /// 2026-11-08 FillCheck: with a fixed 40 sweeps the answer was not converged, so it depended on the warm start: a lake that had
        /// slept (its pressure cleared) and one that never slept ended 63 mm apart after a hole was dug under both. Converged, the warm
        /// start only saves sweeps.</summary>
        public double NhTol = 1e-5;
        public int NhSweeps;                                         // probe: sweeps the last substep took
        public double NhOmega = 1.6;                                 // over-relaxation
        public double NhMinDepth = 0.05;                             // m: shallower columns stay hydrostatic (the swash's thin edge)
        public float[] Qnh, Ws;                                      // the non-hydrostatic pressure (m^2/s^2) and the surface's vertical speed (m/s)
        public byte[] Breaking;                                      // 1: this column is breaking now (the look's foam and spray source)
        public int BreakingNow; public double NhResidual;            // probes: columns breaking, the solve's last relative residual
        double[] _etaPrev, _aP, _aE, _aW, _aN, _aS, _rhs;
        float[] _uStar, _vStar; double[] _blkMax;
        /// <summary>Water put in or taken out from outside (Change) since the last step, per column, in ticks; and that step's length.
        /// 2026-11-08 FillCheck 7b (a sink drawing 2 cm a step from one column of a lake for 10 s): the continuity had no source term, so the
        /// water running in to replace what the sink took was read as the surface RISING; the surface's vertical speed climbed to 0.86 m/s and,
        /// 50 s after the sink stopped, a negative pressure still held the sink's column 11 cm ABOVE the lake. With the source (Yamazaki et
        /// al. 2009 eq. 4 with a volume source per unit area, s): du/dx + dv/dy + (ws - wb - s) / D = 0.</summary>
        long[] _src; bool _anySrc; double _stepDt = 1.0 / 60;
        /// <summary>A change faster than this x sqrt(gD) is a one-off placement (a fill, the sponge levelling), not a flow: that column restarts
        /// at rest (no pressure, no vertical speed) instead of carrying it as a source.</summary>
        public double NhSourceMax = 0.5;

        void NhAlloc()
        {
            int c = N * N;
            Qnh = new float[c]; Ws = new float[c]; Breaking = new byte[c]; _etaPrev = new double[c];
            _aP = new double[c]; _aE = new double[c]; _aW = new double[c]; _aN = new double[c]; _aS = new double[c]; _rhs = new double[c];
            _uStar = new float[c]; _vStar = new float[c]; _nhOn = new byte[c]; _blkMax = new double[_nb * _nb];
            for (int k = 0; k < c; k++) _etaPrev[k] = double.NaN;
        }

        bool NhWet(int c) { return Known[c] && D[c] * Tick > NhMinDepth; }
        /// <summary>The depth-integrated pressure is a MILD-SLOPE model (Yamazaki et al. 2009 sec. 2: the bed varies slowly over a wave);
        /// across a step steeper than NhMaxBedSlope the face stays hydrostatic (2026-11-08 CoreCheck: a 3 m hole dug under a lake did not
        /// fill -- the bed-slope term across the vertical step held the water back).</summary>
        public double NhMaxBedSlope = 1.0;
        bool NhFace(int a, int b) { return _nhOn[b] != 0 && Math.Abs(Bed[b] - Bed[a]) <= NhMaxBedSlope * Dx; }
        /// <summary>1: this column takes part in the non-hydrostatic solve this substep (wet, not breaking, and no step steeper than
        /// NhMaxBedSlope to a wet neighbour). 2026-11-08 Lab probe (a 3 m hole dug under a lake, breaking off): with only the FACE across
        /// the step left hydrostatic, the hole's columns took the water falling in over the lip as flow over their whole depth, the
        /// continuity turned it into a rising surface speed, and the hole's water jetted 3.5 m up and the energy ROSE 7 % in 60 s
        /// (hydrostatic core: fell 6 %). A column at a step is outside the mild-slope model (Yamazaki et al. 2009 sec. 2) as a whole.</summary>
        byte[] _nhOn;
        bool NhOk(int a, int b) { return NhWet(b) && Math.Abs(Bed[b] - Bed[a]) <= NhMaxBedSlope * Dx; }   // (2026-11-09: was a closure made per column -- garbage every step)
        bool NhStep(int a, int b) { return NhWet(b) && Math.Abs(Bed[b] - Bed[a]) > NhMaxBedSlope * Dx; }

        /// <summary>One substep's non-hydrostatic correction of U, V (already the hydrostatic step's velocities).</summary>
        void NonHydro(double dt)
        {
            if (Qnh == null) NhAlloc();
            double g = G, dx = Dx, cap = 0.5 * Dx / dt;   // the momentum step's own speed cap (Basin.Substep), kept after the correction
            Array.Copy(U, _uStar, U.Length); Array.Copy(V, _vStar, V.Length);
            int brk = 0;
            NhLap(0);
            // 1. breaking (Smit et al. 2013): from the surface's rise since the last substep
            ForActive((i, j) =>
            {
                int a = i + N * j; double eta = Eta(a), d = H(a);
                double prev = _etaPrev[a]; _etaPrev[a] = eta;
                if (!NhWet(a) || double.IsNaN(prev)) { Breaking[a] = 0; return; }
                double rise = (eta - prev) / dt, cw = Math.Sqrt(g * d);
                // onset: the surface rising faster than BreakAlpha sqrt(g D), or the face steeper than BreakSlope (Kazolea, Delis &
                // Synolakis 2014, J. Comput. Phys. 271, 281-305: the two hybrid criteria, gamma 0.35-0.65 and phi_c 30 deg)
                double sl = 0;
                if (i + 1 < N && NhWet(a + 1)) sl = Math.Max(sl, Math.Abs(Eta(a + 1) - eta) / dx);
                if (i > 0 && NhWet(a - 1)) sl = Math.Max(sl, Math.Abs(eta - Eta(a - 1)) / dx);
                if (j + 1 < N && NhWet(a + N)) sl = Math.Max(sl, Math.Abs(Eta(a + N) - eta) / dx);
                if (j > 0 && NhWet(a - N)) sl = Math.Max(sl, Math.Abs(eta - Eta(a - N)) / dx);
                if (Breaking[a] == 0) { if (rise > BreakAlpha * cw || (rise > BreakFrontRise * cw && sl > BreakSlope)) Breaking[a] = 1; }   // the steep front must be RISING (BreakFrontRise)
                else if (rise < BreakBeta * cw) Breaking[a] = 0;
            });
            NhLap(1);
            // 1b. which columns take part (see _nhOn); a column leaving the solve leaves it at rest (no stale pressure or vertical speed)
            ForActive((i, j) =>
            {
                int a = i + N * j;
                bool on = NhWet(a) && Breaking[a] == 0
                    && !(i + 1 < N && NhStep(a, a + 1)) && !(i > 0 && NhStep(a, a - 1)) && !(j + 1 < N && NhStep(a, a + N)) && !(j > 0 && NhStep(a, a - N));
                _nhOn[a] = (byte)(on ? 1 : 0);
                if (!on) { Qnh[a] = 0; Ws[a] = 0; }
            });
            NhLap(2);
            // 2. the system's coefficients, column by column (faces to a dry or breaking neighbour: no coupling)
            ForActive((i, j) =>
            {
                int a = i + N * j;
                if (_nhOn[a] == 0) { _aP[a] = 0; return; }
                double DP = H(a), c = dt / dx, aP = 2 * dt / (DP * DP), div = 0;
                double aE = 0, aW = 0, aN = 0, aS = 0;
                // east face (a, a+1): u_e = u*_e - dt [ (qE - qP) / (2 dx) + (qE + qP) s / (4 De) ]
                if (i + 1 < N && NhFace(a, a + 1))
                {
                    double De = 0.5 * (DP + H(a + 1)), s = ((Eta(a + 1) + Bed[a + 1]) - (Eta(a) + Bed[a])) / dx;
                    aE = -c * (0.5 / dx + s / (4 * De)); aP += -c * (-0.5 / dx + s / (4 * De));
                }
                if (i > 0 && NhFace(a, a - 1))
                {
                    double Dw = 0.5 * (DP + H(a - 1)), s = ((Eta(a) + Bed[a]) - (Eta(a - 1) + Bed[a - 1])) / dx;
                    aW = -c * (0.5 / dx - s / (4 * Dw)); aP += c * (0.5 / dx + s / (4 * Dw));
                }
                if (j + 1 < N && NhFace(a, a + N))
                {
                    double Dn = 0.5 * (DP + H(a + N)), s = ((Eta(a + N) + Bed[a + N]) - (Eta(a) + Bed[a])) / dx;
                    aN = -c * (0.5 / dx + s / (4 * Dn)); aP += -c * (-0.5 / dx + s / (4 * Dn));
                }
                if (j > 0 && NhFace(a, a - N))
                {
                    double Ds = 0.5 * (DP + H(a - N)), s = ((Eta(a) + Bed[a]) - (Eta(a - N) + Bed[a - N])) / dx;
                    aS = -c * (0.5 / dx - s / (4 * Ds)); aP += c * (0.5 / dx + s / (4 * Ds));
                }
                // the divergence of the hydrostatic velocities, and the vertical speeds
                double ue = i + 1 < N ? U[a] : 0, uw = i > 0 ? U[a - 1] : 0, vn = j + 1 < N ? V[a] : 0, vs = j > 0 ? V[a - N] : 0;
                div = (ue - uw + vn - vs) / dx;
                // the bed's slope from WET neighbours only (2026-11-08: across a wall the 'slope' was 15 and the bed's vertical speed
                // blew the edge column up -- the Lab's standing-wave tank)
                bool wE = i + 1 < N && NhOk(a, a + 1), wW = i > 0 && NhOk(a, a - 1), wN = j + 1 < N && NhOk(a, a + N), wS = j > 0 && NhOk(a, a - N);
                double bx = wE && wW ? (Bed[a + 1] - Bed[a - 1]) / (2 * dx) : wE ? (Bed[a + 1] - Bed[a]) / dx : wW ? (Bed[a] - Bed[a - 1]) / dx : 0;
                double by = wN && wS ? (Bed[a + N] - Bed[a - N]) / (2 * dx) : wN ? (Bed[a + N] - Bed[a]) / dx : wS ? (Bed[a] - Bed[a - N]) / dx : 0;
                double wb = 0.5 * (ue + uw) * bx + 0.5 * (vn + vs) * by;
                double src = 0;
                if (_anySrc && _src[a] != 0)
                {
                    src = _src[a] * Tick / _stepDt;
                    if (Math.Abs(src) > NhSourceMax * Math.Sqrt(g * DP)) { src = 0; Ws[a] = 0; Qnh[a] = 0; }
                }
                _rhs[a] = -(div + (Ws[a] - wb - src) / DP);
                _aP[a] = aP; _aE[a] = aE; _aW[a] = aW; _aN[a] = aN; _aS[a] = aS;
            });
            NhLap(3);
            // 3. the pressure solve, warm-started
            // (2026-11-09 Hard probe: a warm-started 10 m sea converges by SOR in ~15 sweeps, cheaper than the V-cycles (13 vs 25 ms a
            // step); 40 m deep needs 109 sweeps, multigrid 8.5 cycles (95 vs 38 ms). So: SOR first; when it is still moving after
            // NhSorFirst sweeps the solve goes on by multigrid, and the next substeps start by multigrid; every 16 substeps SOR is tried
            // first again.)
            NhCycles = 0;
            if (!NhMultigrid) NhSolveSOR(NhIterations);
            else
            {
                if (_mgMode && ++_mgRun >= 16) _mgMode = false;
                int sw = 0; bool mg = _mgMode;
                if (!mg && !NhSolveSOR(NhSorFirst)) { sw = NhSweeps; mg = true; _mgMode = true; _mgRun = 0; }
                if (mg)
                {
                    // a V-cycle that makes the residual grow (a violent surge: steep fronts make the system far from symmetric, and
                    // the Galerkin coarse levels can then push the wrong way -- 2026-11-09 SeaCalmCheck's control went to NaN) is undone,
                    // and this substep is solved by the plain SOR
                    Array.Copy(Qnh, _qSave ?? (_qSave = new float[Qnh.Length]), Qnh.Length);
                    if (NhSolveMG()) NhSweeps += sw;
                    else
                    {
                        Array.Copy(_qSave, Qnh, Qnh.Length); NhMgFallbacks++; _mgMode = false;
                        int c = NhCycles; NhSolveSOR(2 * NhSorFirst);   // bounded: a system the V-cycle runs away on is a surge already far outside the model (400 sweeps here cost the SeaCalm control 50 min) NhSweeps += sw + c * (NhPre + NhPost); NhCycles = c;
                    }
                }
            }
            NhLap(4);
            // 4. the corrections: faces between two coupled columns; the surface's vertical speed
            ForActive((i, j) =>
            {
                int a = i + N * j;
                if (_aP[a] == 0) { Ws[a] = 0; return; }
                double DP = H(a);
                if (i + 1 < N && _aE[a] != 0)
                {
                    double De = 0.5 * (DP + H(a + 1)), s = ((Eta(a + 1) + Bed[a + 1]) - (Eta(a) + Bed[a])) / dx;
                    U[a] = (float)Math.Max(-cap, Math.Min(cap, _uStar[a] - dt * ((Qnh[a + 1] - Qnh[a]) / (2 * dx) + (Qnh[a + 1] + Qnh[a]) * s / (4 * De))));
                }
                if (j + 1 < N && _aN[a] != 0)
                {
                    double Dn = 0.5 * (DP + H(a + N)), s = ((Eta(a + N) + Bed[a + N]) - (Eta(a) + Bed[a])) / dx;
                    V[a] = (float)Math.Max(-cap, Math.Min(cap, _vStar[a] - dt * ((Qnh[a + N] - Qnh[a]) / (2 * dx) + (Qnh[a + N] + Qnh[a]) * s / (4 * Dn))));
                }
                Ws[a] = (float)(Ws[a] + dt * 2 * Qnh[a] / DP);
            });
            NhLap(5);
            // probes
            int nb2 = 0; for (int q = 0; q < _nList; q++) { int b = _list[q], i0 = (b % _nb) * B, j0 = (b / _nb) * B, i1 = Math.Min(N, i0 + B), j1 = Math.Min(N, j0 + B); for (int j = j0; j < j1; j++) for (int i = i0; i < i1; i++) if (Breaking[i + N * j] != 0) nb2++; }
            BreakingNow = nb2;
        }

        /// <summary>The plain red-black SOR solve (HYDRO_NHMG=0: the solve before 2026-11-09, kept for the comparison).</summary>
        bool NhSolveSOR(int maxSweeps)
        {
            double om = NhOmega; int it; bool done = false;
            for (it = 0; it < maxSweeps; it++)
            {
                for (int q = 0; q < _nList; q++) _blkMax[_list[q]] = 0;
                NhSweep0(0, om); NhSweep0(1, om);
                double mx = 0; for (int q = 0; q < _nList; q++) mx = Math.Max(mx, _blkMax[_list[q]]);
                if (mx < NhTol) { it++; done = true; break; }
            }
            NhSweeps = it;
            if (_mgDbg) Console.WriteLine("SOR {0} sweeps: residual {1:E3}", it, MgRes0());
            return done;
        }

        // ---- the multigrid solve (2026-11-09) ----
        // Aggregation multigrid on the same coefficients: 2x2 children make one coarse cell; the coarse 5-point coefficients are the fine
        // ones summed over the children (Galerkin, piecewise-constant transfer), so walls, dry columns and steps carry down unchanged. A
        // V-cycle: red-black Gauss-Seidel before and after; the coarse correction's length set each time by MgAlpha. Levels 1-4 live
        // inside the awake blocks (16 -> 8 -> 4 -> 2 -> 1 cell a block); from level 5 the whole (small) grid. A cell takes part in this
        // solve when its stamp is this solve's number (a sleeping block's cells keep an old stamp, so they drop out without a clear).
        /// <summary>ON: the pressure is solved by multigrid V-cycles. HYDRO_NHMG=0 brings back the plain SOR (a comparison only).</summary>
        public bool NhMultigrid = Environment.GetEnvironmentVariable("HYDRO_NHMG") != "0";
        public int NhPre = MgEnv("HYDRO_MGPRE", 1), NhPost = MgEnv("HYDRO_MGPOST", 1), NhCoarseSweeps = 30, NhMaxCycles = 60, NhSorFirst = MgEnv("HYDRO_SORFIRST", 20);
        public double NhMgOmega = double.Parse(Environment.GetEnvironmentVariable("HYDRO_MGOM") ?? "1.2", System.Globalization.CultureInfo.InvariantCulture), NhMgScale = 1.0;
        public int NhCycles;                                         // probe: V-cycles the last substep took
        bool _mgMode; int _mgRun; float[] _qSave;
        public long NhMgFallbacks;                                   // probe: substeps where multigrid diverged and SOR took over
        static int MgEnv(string k, int d) { var e = Environment.GetEnvironmentVariable(k); return e == null ? d : int.Parse(e); }
        double[][] _mP, _mE, _mW, _mN, _mS, _mR, _mX; int[][] _mT; int[] _mn; int _mL, _mId; double[] _resMax;
        const int LB = 4;                                            // 2^LB = B: from level LB a block is one cell
        public static readonly double[] MgMs = new double[5];        // probe: smoothing, restriction, coarse levels, prolongation (level 0), build

        void MgAlloc()
        {
            var ns = new System.Collections.Generic.List<int> { N };
            while (ns[ns.Count - 1] > 2) ns.Add((ns[ns.Count - 1] + 1) / 2);
            _mL = ns.Count; _mn = ns.ToArray(); _resMax = new double[_nb * _nb];
            _mP = new double[_mL][]; _mE = new double[_mL][]; _mW = new double[_mL][]; _mN = new double[_mL][]; _mS = new double[_mL][];
            _mR = new double[_mL][]; _mX = new double[_mL][]; _mT = new int[_mL][];
            _mP[0] = _aP; _mE[0] = _aE; _mW[0] = _aW; _mN[0] = _aN; _mS[0] = _aS; _mR[0] = _rhs; _mT[0] = new int[N * N];
            for (int l = 1; l < _mL; l++)
            {
                int c = _mn[l] * _mn[l];
                _mP[l] = new double[c]; _mE[l] = new double[c]; _mW[l] = new double[c]; _mN[l] = new double[c]; _mS[l] = new double[c];
                _mR[l] = new double[c]; _mX[l] = new double[c]; _mT[l] = new int[c];
            }
        }

        /// <summary>Level l's cells that can take part, as ranges: levels up to LB one range per awake block (b = the block), above it
        /// the whole grid as one range (b = -1). In parallel only where a range is big enough to pay for it.</summary>
        void MgRange(int l, Action<int, int, int, int, int> f)
        {
            int n = _mn[l];
            if (l > LB) { f(-1, 0, 0, n, n); return; }
            int bs = B >> l;
            Action<int> blk = q =>
            {
                int b = _list[q], i0 = (b % _nb) * bs, j0 = (b / _nb) * bs;
                f(b, i0, j0, Math.Min(n, i0 + bs), Math.Min(n, j0 + bs));
            };
            if (Parallel && l <= 1) System.Threading.Tasks.Parallel.For(0, _nList, blk);
            else for (int q = 0; q < _nList; q++) blk(q);
        }

        /// <summary>Level l's coefficients from level l-1's (Galerkin with the 2x2 aggregates); a coupling to a cell outside the solve
        /// is dropped (its correction is 0).</summary>
        void MgBuild(int l)
        {
            int nf = _mn[l - 1], nc = _mn[l], id = _mId;
            double[] fP = _mP[l - 1], fE = _mE[l - 1], fW = _mW[l - 1], fN = _mN[l - 1], fS = _mS[l - 1]; int[] fT = _mT[l - 1];
            double[] cP = _mP[l], cE = _mE[l], cW = _mW[l], cN = _mN[l], cS = _mS[l]; int[] cT = _mT[l];
            MgRange(l, (b, I0, J0, I1, J1) =>
            {
                for (int J = J0; J < J1; J++)
                    for (int I = I0; I < I1; I++)
                    {
                        double P = 0, E = 0, W = 0, No = 0, S = 0; bool any = false;
                        for (int dj = 0; dj < 2; dj++)
                        {
                            int j = 2 * J + dj; if (j >= nf) break;
                            for (int di = 0; di < 2; di++)
                            {
                                int i = 2 * I + di; if (i >= nf) break;
                                int k = i + nf * j; if (fT[k] != id) continue;
                                any = true; P += fP[k];
                                if (fE[k] != 0 && i + 1 < nf && fT[k + 1] == id) { if (di == 0) P += fE[k]; else E += fE[k]; }
                                if (fW[k] != 0 && i > 0 && fT[k - 1] == id) { if (di == 1) P += fW[k]; else W += fW[k]; }
                                if (fN[k] != 0 && j + 1 < nf && fT[k + nf] == id) { if (dj == 0) P += fN[k]; else No += fN[k]; }
                                if (fS[k] != 0 && j > 0 && fT[k - nf] == id) { if (dj == 1) P += fS[k]; else S += fS[k]; }
                            }
                        }
                        int c = I + nc * J;
                        if (!any || P == 0) { cP[c] = 0; cE[c] = cW[c] = cN[c] = cS[c] = 0; continue; }
                        cP[c] = P; cE[c] = E; cW[c] = W; cN[c] = No; cS[c] = S; cT[c] = id;
                    }
            });
        }

        void MgSmooth0(int sweeps, double om)
        {
            for (int s = 0; s < sweeps; s++) { NhSweep0(0, om); NhSweep0(1, om); }
        }

        /// <summary>One colour of a red-black SOR sweep on the pressure, block by block (one thread a block); the largest change per block
        /// goes to _blkMax. (2026-11-09: one call per column through ForActive cost 1.35 ms a sweep on 56k columns.)</summary>
        void NhSweep0(int cl, double om)
        {
            Action<int> blk = q =>
            {
                int b = _list[q], i0 = (b % _nb) * B, j0 = (b / _nb) * B, i1 = Math.Min(N, i0 + B), j1 = Math.Min(N, j0 + B);
                double mx = _blkMax[b];
                for (int j = j0; j < j1; j++)
                    for (int i = i0 + ((i0 + j + cl) & 1), a = i + N * j; i < i1; i += 2, a += 2)
                    {
                        double aP = _aP[a]; if (aP == 0) continue;
                        double r = _rhs[a];
                        double e = _aE[a], w = _aW[a], n = _aN[a], so = _aS[a];
                        if (e != 0) r -= e * Qnh[a + 1];
                        if (w != 0) r -= w * Qnh[a - 1];
                        if (n != 0) r -= n * Qnh[a + N];
                        if (so != 0) r -= so * Qnh[a - N];
                        float old = Qnh[a], qn = (float)((1 - om) * old + om * r / aP);
                        Qnh[a] = qn; double dq = Math.Abs(qn - old); if (dq > mx) mx = dq;
                    }
                _blkMax[b] = mx;
            };
            if (Parallel) System.Threading.Tasks.Parallel.For(0, _nList, blk);
            else for (int q = 0; q < _nList; q++) blk(q);
        }

        /// <summary>Red-black Gauss-Seidel on level l's correction.</summary>
        void MgSmooth(int l, int sweeps, double om)
        {
            int n = _mn[l]; double[] P = _mP[l], E = _mE[l], W = _mW[l], No = _mN[l], S = _mS[l], R = _mR[l], X = _mX[l];
            for (int s = 0; s < sweeps; s++)
                for (int colour = 0; colour < 2; colour++)
                {
                    int cl = colour;
                    MgRange(l, (b, i0, j0, i1, j1) =>
                    {
                        for (int j = j0; j < j1; j++)
                            for (int i = i0 + ((i0 + j + cl) & 1), a = i + n * j; i < i1; i += 2, a += 2)
                            {
                                double p = P[a]; if (p == 0) continue;
                                double r = R[a];
                                if (E[a] != 0) r -= E[a] * X[a + 1];
                                if (W[a] != 0) r -= W[a] * X[a - 1];
                                if (No[a] != 0) r -= No[a] * X[a + n];
                                if (S[a] != 0) r -= S[a] * X[a - n];
                                X[a] = (1 - om) * X[a] + om * r / p;
                            }
                    });
                }
        }

        /// <summary>Level l+1's right-hand side: level l's residual summed over each aggregate; level l+1's correction starts at 0. On level 0
        /// it also keeps the largest scaled residual |r / aP| per block (the stop's measure).</summary>
        void MgRestrict(int l)
        {
            int nf = _mn[l], nc = _mn[l + 1], id = _mId;
            double[] R = _mR[l + 1], X = _mX[l + 1];
            double[] fP = _mP[l], fE = _mE[l], fW = _mW[l], fN = _mN[l], fS = _mS[l], fR = _mR[l], fX = _mX[l]; int[] fT = _mT[l];
            MgRange(l + 1, (b, I0, J0, I1, J1) =>
            {
                double rm = 0;
                for (int J = J0; J < J1; J++)
                    for (int I = I0; I < I1; I++)
                    {
                        double sum = 0;
                        for (int dj = 0; dj < 2; dj++)
                        {
                            int j = 2 * J + dj; if (j >= nf) break;
                            for (int di = 0; di < 2; di++)
                            {
                                int i = 2 * I + di; if (i >= nf) break;
                                int k = i + nf * j; if (fT[k] != id) continue;
                                double r = fR[k];
                                if (l == 0)
                                {
                                    r -= fP[k] * Qnh[k];
                                    if (fE[k] != 0) r -= fE[k] * Qnh[k + 1];
                                    if (fW[k] != 0) r -= fW[k] * Qnh[k - 1];
                                    if (fN[k] != 0) r -= fN[k] * Qnh[k + nf];
                                    if (fS[k] != 0) r -= fS[k] * Qnh[k - nf];
                                    double rs = Math.Abs(r / fP[k]); if (rs > rm) rm = rs;
                                }
                                else
                                {
                                    r -= fP[k] * fX[k];
                                    if (fE[k] != 0) r -= fE[k] * fX[k + 1];
                                    if (fW[k] != 0) r -= fW[k] * fX[k - 1];
                                    if (fN[k] != 0) r -= fN[k] * fX[k + nf];
                                    if (fS[k] != 0) r -= fS[k] * fX[k - nf];
                                }
                                sum += r;
                            }
                        }
                        int c = I + nc * J; R[c] = sum; X[c] = 0;
                    }
                if (l == 0 && b >= 0) _resMax[b] = rm;
            });
        }

        /// <summary>Level l += scale x level l+1's correction of its aggregate.</summary>
        void MgProlong(int l, double scale)
        {
            int nf = _mn[l], nc = _mn[l + 1], id = _mId; double[] X = _mX[l + 1], fX = _mX[l]; int[] fT = _mT[l];
            MgRange(l, (b, i0, j0, i1, j1) =>
            {
                for (int j = j0; j < j1; j++)
                    for (int i = i0, a = i0 + nf * j; i < i1; i++, a++)
                    {
                        if (fT[a] != id) continue;
                        double d = scale * X[(i >> 1) + nc * (j >> 1)];
                        if (l == 0) Qnh[a] = (float)(Qnh[a] + d); else fX[a] += d;
                    }
            });
        }

        /// <summary>The coarse correction's best length: the alpha that minimises the error's energy along P e,
        /// (r . P e) / (P e . A P e) = (R_c . e) / (e . A_c e), both on the coarse level because A_c = P^T A P (Galerkin). A fixed
        /// over-correction fails both ways here: the pressure's own term (2 dt / D^2) makes shallow water need none (1.6 diverged at
        /// 10 m) while deep water is nearly a pure Laplacian and needs about 2 (2026-11-09, the Hard probe).</summary>
        double MgAlpha(int l)
        {
            int n = _mn[l]; double[] P = _mP[l], E = _mE[l], W = _mW[l], No = _mN[l], S = _mS[l], R = _mR[l], X = _mX[l];
            double num = 0, den = 0;
            int bs = l <= LB ? B >> l : n, cnt = l <= LB ? _nList : 1;
            for (int q = 0; q < cnt; q++)
            {
                int i0 = 0, j0 = 0;
                if (l <= LB) { int b = _list[q]; i0 = (b % _nb) * bs; j0 = (b / _nb) * bs; }
                int i1 = Math.Min(n, i0 + bs), j1 = Math.Min(n, j0 + bs);
                for (int j = j0; j < j1; j++)
                    for (int a = i0 + n * j, e = i1 + n * j; a < e; a++)
                    {
                        if (P[a] == 0) continue;
                        double x = X[a], ax = P[a] * x;
                        if (E[a] != 0) ax += E[a] * X[a + 1];
                        if (W[a] != 0) ax += W[a] * X[a - 1];
                        if (No[a] != 0) ax += No[a] * X[a + n];
                        if (S[a] != 0) ax += S[a] * X[a - n];
                        num += R[a] * x; den += x * ax;
                    }
            }
            if (!(den > 0)) return 1;
            return Math.Max(0.3, Math.Min(2.5, num / den));
        }

        void MgCycle(int l)
        {
            if (l == _mL - 1) { MgSmooth(l, NhCoarseSweeps, 1.0); return; }
            double t0 = _nhSw.Elapsed.TotalMilliseconds;
            if (l == 0) MgSmooth0(NhPre, NhMgOmega); else MgSmooth(l, NhPre, NhMgOmega);
            double t1 = _nhSw.Elapsed.TotalMilliseconds;
            MgRestrict(l);
            double t2 = _nhSw.Elapsed.TotalMilliseconds;
            MgCycle(l + 1);
            double t3 = _nhSw.Elapsed.TotalMilliseconds;
            MgProlong(l, NhMgScale * MgAlpha(l + 1));
            double t4 = _nhSw.Elapsed.TotalMilliseconds;
            if (l == 0) MgSmooth0(NhPost, NhMgOmega); else MgSmooth(l, NhPost, NhMgOmega);
            double t5 = _nhSw.Elapsed.TotalMilliseconds;
            if (l == 0) { MgMs[0] += t1 - t0 + t5 - t4; MgMs[1] += t2 - t1; MgMs[2] += t3 - t2; MgMs[3] += t4 - t3; }
        }

        public static readonly double[] NhPhaseMs = new double[6]; static readonly System.Diagnostics.Stopwatch _nhSw = System.Diagnostics.Stopwatch.StartNew(); static double _nhT;
        static void NhLap(int k) { double t = _nhSw.Elapsed.TotalMilliseconds; if (k > 0) NhPhaseMs[k - 1] += t - _nhT; _nhT = t; }
        static readonly bool _mgDbg = Environment.GetEnvironmentVariable("HYDRO_MGDBG") == "1";
        /// <summary>Debug only: the largest scaled residual |r / aP| on level 0, in a pass of its own.</summary>
        double MgRes0()
        {
            double mx = 0;
            for (int q = 0; q < _nList; q++)
            {
                int b = _list[q], i0 = (b % _nb) * B, j0 = (b / _nb) * B, i1 = Math.Min(N, i0 + B), j1 = Math.Min(N, j0 + B);
                for (int j = j0; j < j1; j++) for (int i = i0; i < i1; i++)
                {
                    int a = i + N * j; if (_aP[a] == 0) continue;
                    double r = _rhs[a] - _aP[a] * Qnh[a];
                    if (_aE[a] != 0) r -= _aE[a] * Qnh[a + 1];
                    if (_aW[a] != 0) r -= _aW[a] * Qnh[a - 1];
                    if (_aN[a] != 0) r -= _aN[a] * Qnh[a + N];
                    if (_aS[a] != 0) r -= _aS[a] * Qnh[a - N];
                    mx = Math.Max(mx, Math.Abs(r / _aP[a]));
                }
            }
            return mx;
        }

        bool NhSolveMG()
        {
            if (_mn == null || _mn[0] != N || _mP[0] != _aP) MgAlloc();
            double tb = _nhSw.Elapsed.TotalMilliseconds;
            int id = ++_mId; int[] t0 = _mT[0];
            for (int q = 0; q < _nList; q++)
            {
                int b = _list[q], i0 = (b % _nb) * B, j0 = (b / _nb) * B, i1 = Math.Min(N, i0 + B), j1 = Math.Min(N, j0 + B);
                for (int j = j0; j < j1; j++) for (int a = i0 + N * j, e = i1 + N * j; a < e; a++) if (_aP[a] != 0) t0[a] = id;
            }
            for (int l = 1; l < _mL; l++) MgBuild(l);
            MgMs[4] += _nhSw.Elapsed.TotalMilliseconds - tb;
            // the stop: the scaled residual |r / aP| (the change a Gauss-Seidel sweep would still make) under NhTol / NhOmega -- the
            // accuracy the SOR's stop reached (2026-11-09 Hard probe, 40 m deep: SOR stopped at 5.8e-6 to 6.4e-6). Read in the first
            // restriction of each cycle, so it costs no extra pass; the cycle that finds it under the line still runs to its end.
            double tol = NhTol / NhOmega, prev = double.MaxValue; int it;
            for (it = 0; it < NhMaxCycles; it++)
            {
                for (int q = 0; q < _nList; q++) _resMax[_list[q]] = 0;
                double r0 = _mgDbg ? MgRes0() : 0;
                MgCycle(0);
                if (_mgDbg) Console.WriteLine("MG cycle {0}: residual {1:E3} -> {2:E3}", it, r0, MgRes0());
                double mx = 0; bool bad = false;
                for (int q = 0; q < _nList; q++) { double r = _resMax[_list[q]]; if (double.IsNaN(r) || double.IsInfinity(r)) bad = true; else if (r > mx) mx = r; }
                if (bad || (it > 0 && mx > 1.5 * prev)) { NhCycles = it + 1; return false; }
                prev = mx;
                if (mx < tol) { it++; break; }
            }
            NhCycles = it; NhSweeps = it * (NhPre + NhPost);   // (the caller adds the SOR sweeps before)
            return true;
        }
    }
}
