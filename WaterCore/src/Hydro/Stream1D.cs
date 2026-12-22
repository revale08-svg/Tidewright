// THE STREAMS: water in channels narrower than the 2 m columns can hold. Game-free (test/StreamCheck).
//
// 2026-11-11 (Overlord: "the streams ive been walking through in game sometimes taper to smaller then 1m so it will never work at that
// size grid"; "hydro needs to run more like a fluid simulation"). Streams narrower than the grid are solved as a 1D channel NETWORK joined to
// the 2D columns, the method flood models use for channels finer than their grid (HEC-RAS 1D/2D, US Army Corps of Engineers, Hydraulic
// Reference Manual 6.x ch. 2 and "lateral structures"; MIKE FLOOD; 3Di, Casulli & Stelling 2011 "Semi-implicit subgrid modelling of
// three-dimensional free-surface flows", IJNMF 67).
//   NODES every ~0.5-1 m along each stream's own line (given by the planet: Hopeless Cosmos' channel lines). At each node a CROSS-SECTION of the
//   real ground, sampled across the stream at 1 cm - 10 cm (W/40), from the ground function the planet answers (no voxels): from it a table
//   per 1 cm of level -- flow area A, wetted perimeter P, top width T. The banks are the real ground: the water stays between them.
//   MOMENTUM per link (node -> its downstream node), the local inertial form of the shallow-water equations with semi-implicit friction
//   (Bates, Horritt & Fewtrell 2010, J. Hydrology 387, eq. 11; de Almeida et al. 2012, Water Resour. Res. 48, for the stability):
//     Q' = (Q - g A dt d(eta)/dx) / (1 + g dt n^2 |Q| / (A R^(4/3))),  R = A / P,  n = Basin.Manning (0.030, Chow 1959)
//   MASS per node: its volume changes by what its links carry in and out (never more out than it holds). Exact in m3, booked.
//   OVER THE BANK: where the level stands over a bank top the excess spills to the 2D column beyond that bank by the broad-crested weir
//   Q = C L H^1.5, C = 1.705 m^0.5/s (SI broad-crested weir, Chow 1959 sec. 14; HEC-RAS lateral weir coefficients 1.1-2.0 SI) -- a real flood,
//   not a leak; and 2D water standing over the bank flows back the same way. 2D water that runs into a column the stream owns joins the stream.
//   INFLOW: at each line's first node, its share of the planet's flow Q (x the rain's runoff); at a line's end it goes on into the next line,
//   or into the 2D column there (a wide river, a lake, the sea), or leaves at the region's edge.
//   DRAWN by Hydro's own surface mesh: the columns over the stream get the stream's level (Basin.DrawLevel) and the depth test against the
//   game's ground cuts the waterline exactly where ground meets water (SurfaceMesh). The near cm window (GPU) takes over close to the player.
using System;
using System.Collections.Generic;

namespace HopelessHydro
{
    internal sealed class Stream1D
    {
        public const int Stride = 7;               // the packed line: I, J, planned level, width, Q, line id, the line it flows into (-1 none)
        public const double Dz = 0.01;            // m: the tables' level step (1 cm)
        public const double WeirC = 1.705;        // m^0.5/s (SI broad-crested weir, Chow 1959)
        public const double TableUp = 1.5;
        public const double FrMax = 0.8;          // Coulthard et al. 2013 (CAESAR-Lisflood's Froude limit)
        public long FroudeCut;        // m: the tables reach this far over the higher bank top
        internal static bool Off;                 // test switch only (the old way: the 2D columns alone)

        public int Nodes;
        public double[] X, Y;                     // grid position (columns, fractional)
        public double[] Nx, Ny;                   // unit normal across the stream (grid axes)
        public double[] Len;                      // m of stream this node stands for
        public double[] Zmin, BankL, BankR;       // the section's lowest ground and its bank tops (m on the basin's reference)
        public int[] Dn;                          // the downstream node (-1: the line ends)
        public double[] DxDn;                     // m to it
        public int[] EndCol;                      // a line's last node: the 2D column it gives into (-1: out over the region's edge)
        public int[] ColL, ColR;                  // the 2D columns beyond each bank (-1 none)
        public double[] Inflow;                   // m3/s put in at this node (a line's head)
        float[][] _A, _P, _T;                     // per node, per Dz of level over Zmin
        public double[] Vol, Q, Eta;              // state: m3 per node, m3/s per link (node -> Dn), level
        public List<int>[] Owned;                 // the 2D columns inside each node's banks
        public long Delivered, SpilledOut, CameBack, Absorbed, EdgeOut, GaveOn;   // ticks, for the ledger probe
        public double InM3, OutM3;                // m3 put in at the heads, m3 left the network (into 2D / over the edge)
        public string Note = "";
        double _tickCarry;

        /// <summary>Build the network from the packed lines (ground: height on the basin's reference at a grid point, NaN unknown).</summary>
        public static Stream1D Build(Basin b, double[] line, Func<double, double, double> ground, double dx)
        {
            var s = new Stream1D(); int np = line.Length / Stride; if (np < 2 || ground == null) { s.Note = "no stream lines"; return s; }
            int N = b.N;
            // nodes: the points as given (Cosmos gives them every PREFILL_STEP = 1 m along each channel's line)
            s.Nodes = np; s.X = new double[np]; s.Y = new double[np]; s.Nx = new double[np]; s.Ny = new double[np]; s.Len = new double[np];
            s.Zmin = new double[np]; s.BankL = new double[np]; s.BankR = new double[np]; s.Dn = new int[np]; s.DxDn = new double[np]; s.EndCol = new int[np];
            s.ColL = new int[np]; s.ColR = new int[np]; s.Inflow = new double[np]; s._A = new float[np][]; s._P = new float[np][]; s._T = new float[np][];
            s.Vol = new double[np]; s.Q = new double[np]; s.Eta = new double[np]; s.Owned = new List<int>[np];
            var first = new Dictionary<int, int>(); var last = new Dictionary<int, int>(); var lineQ = new Dictionary<int, double>(); var into = new Dictionary<int, int>();
            for (int k = 0; k < np; k++)
            {
                s.X[k] = line[k * Stride]; s.Y[k] = line[k * Stride + 1];
                int id = (int)line[k * Stride + 5]; if (!first.ContainsKey(id)) { first[id] = k; lineQ[id] = line[k * Stride + 4]; into[id] = (int)line[k * Stride + 6]; } last[id] = k;
            }
            // links within each line, and from a line's end to the line it flows into (its nearest node to our end)
            for (int k = 0; k < np; k++) { s.Dn[k] = -1; s.EndCol[k] = -1; }
            foreach (var kv in first)
            {
                int a = kv.Value, z = last[kv.Key];
                for (int k = a; k < z; k++) s.Dn[k] = k + 1;
                int to = into[kv.Key];
                if (to >= 0 && first.ContainsKey(to))
                {
                    int best = -1; double bd = double.MaxValue;
                    for (int k = first[to]; k <= last[to]; k++) { double d2 = (s.X[k] - s.X[z]) * (s.X[k] - s.X[z]) + (s.Y[k] - s.Y[z]) * (s.Y[k] - s.Y[z]); if (d2 < bd) { bd = d2; best = k; } }
                    if (best >= 0 && Math.Sqrt(bd) * dx < 6) s.Dn[z] = best;
                }
                if (s.Dn[z] < 0)
                {
                    int ci = (int)Math.Floor(s.X[z]), cj = (int)Math.Floor(s.Y[z]);
                    s.EndCol[z] = ci >= 1 && cj >= 1 && ci < N - 1 && cj < N - 1 ? ci + N * cj : -1;   // -1: over the region's edge
                }
            }
            // the heads' flow: a line's Q less what the lines flowing into it bring (the planet's Q includes its tributaries)
            foreach (var kv in first)
            {
                double q = lineQ[kv.Key]; foreach (var t in into) if (t.Value == kv.Key && first.ContainsKey(t.Key)) q -= lineQ[t.Key];
                s.Inflow[kv.Value] = Math.Max(0, q);
            }
            // geometry along, and the cross-sections from the real ground
            int sections = 0, unknown = 0; double wSum = 0;
            for (int k = 0; k < np; k++)
            {
                int a = k > 0 && s.Dn[k - 1] == k ? k - 1 : k, z = s.Dn[k] >= 0 ? s.Dn[k] : k;
                double tx = s.X[z] - s.X[a], ty = s.Y[z] - s.Y[a], tl = Math.Sqrt(tx * tx + ty * ty); if (tl < 1e-6) { tx = 1; ty = 0; tl = 1; }
                tx /= tl; ty /= tl; s.Nx[k] = -ty; s.Ny[k] = tx;
                s.DxDn[k] = s.Dn[k] >= 0 ? Math.Max(0.1, Math.Sqrt((s.X[s.Dn[k]] - s.X[k]) * (s.X[s.Dn[k]] - s.X[k]) + (s.Y[s.Dn[k]] - s.Y[k]) * (s.Y[s.Dn[k]] - s.Y[k])) * dx) : 0;
                double w = Math.Max(0.1, line[k * Stride + 3]); wSum += w;
                if (!s.Section(k, w, ground, dx)) unknown++; else sections++;
            }
            for (int k = 0; k < np; k++) s.Len[k] = Math.Max(0.1, s.Dn[k] >= 0 ? s.DxDn[k] : (k > 0 && s.Dn[k - 1] == k ? s.DxDn[k - 1] : 1));
            // the 2D columns beyond each bank, and the columns the stream owns
            for (int k = 0; k < np; k++)
            {
                double half = s.HalfTop(k);
                s.ColL[k] = s.Col(b, s.X[k] - s.Nx[k] * (half + 0.5 * dx) / dx, s.Y[k] - s.Ny[k] * (half + 0.5 * dx) / dx);
                s.ColR[k] = s.Col(b, s.X[k] + s.Nx[k] * (half + 0.5 * dx) / dx, s.Y[k] + s.Ny[k] * (half + 0.5 * dx) / dx);
                if (s.Dn[k] < 0 && s.EndCol[k] >= 0)
                {   // a line's end gives into the column one further on along its way (not one it takes 2D water back from)
                    double tx = s.Ny[k], ty = -s.Nx[k]; int ce = s.Col(b, s.X[k] + tx, s.Y[k] + ty); if (ce >= 0) s.EndCol[k] = ce;
                }
            }
            var given = new HashSet<int>(); for (int k = 0; k < np; k++) { if (s.ColL[k] >= 0) given.Add(s.ColL[k]); if (s.ColR[k] >= 0) given.Add(s.ColR[k]); if (s.EndCol[k] >= 0) given.Add(s.EndCol[k]); }
            for (int k = 0; k < np; k++)
            {   // the stream's own columns (2D water that runs into them joins the stream) -- never one it gives into: that would go round and round
                var own = new List<int>(); int c0 = s.Col(b, s.X[k], s.Y[k]); if (c0 >= 0 && !given.Contains(c0)) own.Add(c0);
                s.Owned[k] = own;
            }
            // the start: each node at the planet's planned level where its bed is under it (the river is there when the player arrives)
            int filled = 0;
            for (int k = 0; k < np; k++)
            {
                double lv = Math.Min(line[k * Stride + 2], Math.Min(s.BankL[k], s.BankR[k]));
                if (lv > s.Zmin[k] + Dz) { s.Vol[k] = s.Area(k, lv) * s.Len[k]; filled++; }
                s.Eta[k] = s.Level(k);
            }
            s.Note = np + " nodes on " + first.Count + " line(s), " + sections + " cross-sections from the ground (" + unknown + " unknown), mean width "
                + (wSum / np).ToString("0.00") + " m, " + filled + " nodes started at the planet's level";
            return s;
        }

        int Col(Basin b, double x, double y) { int i = (int)Math.Floor(x), j = (int)Math.Floor(y); return i >= 0 && j >= 0 && i < b.N && j < b.N ? i + b.N * j : -1; }

        /// <summary>Sample the ground across the stream at node k and build its tables. False: the ground is not known there.</summary>
        bool Section(int k, double w, Func<double, double, double> ground, double dx)
        {
            double ds = Math.Max(0.01, Math.Min(0.10, w / 40)), half = w / 2 + Math.Max(1.0, w * 0.5);
            int n = (int)Math.Ceiling(2 * half / ds) + 1; var z = new double[n]; double zmin = double.MaxValue;
            for (int t = 0; t < n; t++)
            {
                double o = -half + t * ds; z[t] = ground(X[k] + Nx[k] * o / dx, Y[k] + Ny[k] * o / dx);
                if (double.IsNaN(z[t])) { Zmin[k] = double.NaN; _A[k] = _P[k] = _T[k] = new float[1]; BankL[k] = BankR[k] = double.NaN; return false; }
                if (z[t] < zmin) zmin = z[t];
            }
            // the bank tops: from the lowest point outward, the highest ground on each side
            int lo = 0; for (int t = 1; t < n; t++) if (z[t] < z[lo]) lo = t;
            double bl = zmin, br = zmin; for (int t = 0; t < lo; t++) bl = Math.Max(bl, z[t]); for (int t = lo; t < n; t++) br = Math.Max(br, z[t]);
            Zmin[k] = zmin; BankL[k] = bl; BankR[k] = br;
            int m = (int)Math.Ceiling((Math.Max(bl, br) + TableUp - zmin) / Dz) + 1; var A = new float[m]; var P = new float[m]; var T = new float[m];
            for (int q = 0; q < m; q++)
            {
                double lv = zmin + q * Dz, a = 0, p = 0, tw = 0;
                // only the water connected to the lowest point (a pool beside the stream behind a ridge is not in the section)
                int t0 = lo, t1 = lo; while (t0 > 0 && z[t0 - 1] < lv) t0--; while (t1 < n - 1 && z[t1 + 1] < lv) t1++;
                for (int t = t0; t < t1; t++)
                {
                    double d0 = Math.Max(0, lv - z[t]), d1 = Math.Max(0, lv - z[t + 1]);
                    if (d0 <= 0 && d1 <= 0) continue;
                    double f = d0 > 0 && d1 > 0 ? 1 : (d0 > 0 ? d0 / (d0 - (lv - z[t + 1])) : d1 / (d1 - (lv - z[t])));   // the wet part of this step
                    a += 0.5 * (d0 + d1) * ds * f; tw += ds * f; p += Math.Sqrt(ds * f * ds * f + (z[t + 1] - z[t]) * (z[t + 1] - z[t]) * f * f);
                }
                if (t0 == 0) p += Math.Max(0, lv - z[0]); if (t1 == n - 1) p += Math.Max(0, lv - z[n - 1]);   // the section's ends as walls
                A[q] = (float)a; P[q] = (float)Math.Max(p, 1e-4); T[q] = (float)Math.Max(tw, 1e-4);
            }
            _A[k] = A; _P[k] = P; _T[k] = T; return true;
        }

        internal double Area(int k, double lv) { var A = _A[k]; if (A.Length < 2 || double.IsNaN(Zmin[k])) return 0; double q = (lv - Zmin[k]) / Dz; if (q <= 0) return 0; int i = (int)q; if (i >= A.Length - 1) return A[A.Length - 1] + (q - (A.Length - 1)) * Dz * _T[k][A.Length - 1]; double f = q - i; return A[i] + f * (A[i + 1] - A[i]); }
        double Tab(float[] t, int k, double lv) { if (t.Length < 2) return 1e-4; double q = (lv - Zmin[k]) / Dz; if (q <= 0) return t[0]; int i = (int)q; if (i >= t.Length - 1) return t[t.Length - 1]; return t[i] + (q - i) * (t[i + 1] - t[i]); }
        internal double HalfTop(int k) { return _T[k].Length < 2 ? 0.5 : 0.5 * Tab(_T[k], k, Math.Min(BankL[k], BankR[k])); }
        /// <summary>The level for node k's volume (inverting the area table).</summary>
        internal double Level(int k)
        {
            var A = _A[k]; if (A.Length < 2 || double.IsNaN(Zmin[k])) return double.NaN;
            double a = Vol[k] / Len[k]; if (a <= 0) return Zmin[k];
            int lo = 0, hi = A.Length - 1; if (a >= A[hi]) return Zmin[k] + hi * Dz + (a - A[hi]) / Math.Max(1e-4, _T[k][hi]);
            while (hi - lo > 1) { int mid = (lo + hi) / 2; if (A[mid] <= a) lo = mid; else hi = mid; }
            return Zmin[k] + (lo + (a - A[lo]) / Math.Max(1e-9, A[hi] - A[lo])) * Dz;
        }
        public double Depth(int k) { return double.IsNaN(Zmin[k]) ? 0 : Math.Max(0, Eta[k] - Zmin[k]); }
        public double Speed(int k) { double a = Vol[k] / Len[k]; return a > 1e-4 ? Q[k] / a : 0; }

        /// <summary>One step of dt seconds (scale: the rain's runoff on the heads). Moves water to and from the 2D basin through Change.</summary>
        public void Step(Basin b, double dt, double scale)
        {
            if (Nodes == 0) return;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            _area = b.Area; double g = b.G, n2 = b.Manning * b.Manning, tick = Basin.Tick, area = b.Area;
            // CFL substeps (the local inertial scheme: dt <= 0.7 dx / sqrt(g h), Bates 2010 eq. 12)
            double cmax = 0, dxmin = double.MaxValue;
            for (int k = 0; k < Nodes; k++) { if (Dn[k] >= 0) dxmin = Math.Min(dxmin, DxDn[k]); double h = Depth(k); if (h > 0) cmax = Math.Max(cmax, Math.Sqrt(g * h) + Math.Abs(Speed(k))); }
            int sub = cmax > 0 && dxmin < double.MaxValue ? Math.Min(64, Math.Max(1, (int)Math.Ceiling(dt * cmax / (0.7 * dxmin)))) : 1; double h0 = dt / sub;
            for (int s = 0; s < sub; s++)
            {
                for (int k = 0; k < Nodes; k++) Eta[k] = Level(k);
                // links
                for (int k = 0; k < Nodes; k++)
                {
                    int d = Dn[k]; if (d < 0 || double.IsNaN(Eta[k]) || double.IsNaN(Eta[d])) { Q[k] = 0; continue; }
                    double up = Q[k] >= 0 ? Eta[k] : Eta[d]; int uk = Q[k] >= 0 ? k : d;
                    if (Eta[k] > Eta[d]) uk = k; else if (Eta[d] > Eta[k]) uk = d;
                    double top = Math.Max(Zmin[k], Zmin[d]), lvf = Math.Max(Eta[k], Eta[d]);   // the water over the higher bed (hydrostatic reconstruction)
                    if (lvf <= top + 1e-4) { Q[k] = 0; continue; }
                    double A = Math.Min(Area(uk, lvf), Area(uk, Eta[uk])); if (A <= 1e-6) { Q[k] = 0; continue; }
                    double P = Tab(_P[uk], uk, Eta[uk]), R = A / P;
                    Q[k] = (Q[k] - g * A * h0 * (Eta[d] - Eta[k]) / DxDn[k]) / (1 + g * h0 * n2 * Math.Abs(Q[k]) / (A * Math.Pow(R, 4.0 / 3.0)));
                    // the FROUDE LIMIT: the local inertial form is unstable in fast, steep (supercritical) flow (de Almeida & Bates 2013, "Applicability
                    // of the local inertial approximation of the shallow water equations to flood modeling", Water Resour. Res. 49); CAESAR-Lisflood
                    // limits the flow to a Froude number of 0.8 (Coulthard et al. 2013, Earth Surf. Process. Landforms 38). Game log 2026-11-11 09:19:
                    // without it 1437 m/s and 21 m deep on a mountain stream.
                    double hy = A / Math.Max(1e-4, Tab(_T[uk], uk, Eta[uk])), qf = FrMax * A * Math.Sqrt(g * Math.Max(0, hy));
                    // 2026-11-11 (game log 10:30: the Froude limit alone backed the mountain streams up to 7 m deep, 127 nodes over a bank): never
                    // under the friction-balanced flow at this link's own surface slope -- Manning's steady flow, the diffusive-wave limit the local
                    // inertial form tends to (Bates et al. 2010 sec. 2); the limit only stops the inertial overshoot past it
                    qf = Math.Max(qf, A * Math.Pow(R, 2.0 / 3.0) * Math.Sqrt(Math.Abs(Eta[d] - Eta[k]) / DxDn[k]) / b.Manning);
                    if (Q[k] > qf) { Q[k] = qf; FroudeCut++; } else if (Q[k] < -qf) { Q[k] = -qf; FroudeCut++; }
                }
                // no node gives more than it holds
                for (int k = 0; k < Nodes; k++)
                {
                    double outV = Q[k] > 0 ? Q[k] * h0 : 0;
                    if (outV > Vol[k] && outV > 0) Q[k] *= Vol[k] / outV;
                }
                for (int k = 0; k < Nodes; k++)
                {
                    int d = Dn[k]; if (d < 0 || Q[k] >= 0) continue; double outV = -Q[k] * h0; if (outV > Vol[d]) Q[k] *= Vol[d] / outV;
                }
                // mass
                for (int k = 0; k < Nodes; k++)
                {
                    int d = Dn[k]; if (d < 0) continue; double v = Q[k] * h0; Vol[k] -= v; Vol[d] += v;
                }
                for (int k = 0; k < Nodes; k++) if (Inflow[k] > 0) { double v = Inflow[k] * scale * h0; Vol[k] += v; InM3 += v; }
                for (int k = 0; k < Nodes; k++) if (Vol[k] < 0) Vol[k] = 0;
            }
            // the ends (once a step): a line's last node gives on what stands over its bed, at the rate its own flow would carry it
            double carry = _tickCarry;
            for (int k = 0; k < Nodes; k++)
            {
                if (Dn[k] >= 0 || Vol[k] <= 0) continue;
                Eta[k] = Level(k); double h = Depth(k); if (h <= 0) continue;
                double A = Vol[k] / Len[k], P = Tab(_P[k], k, Eta[k]), R = A / P; int up = k > 0 && Dn[k - 1] == k ? k - 1 : k;
                double slope = up != k ? Math.Max(1e-4, (Zmin[up] - Zmin[k]) / Math.Max(0.1, DxDn[up])) : 1e-3;
                double qout = Math.Min(Vol[k] / dt, A * Math.Pow(R, 2.0 / 3.0) * Math.Sqrt(slope) / b.Manning);   // Manning normal flow out
                double v = qout * dt; Vol[k] -= v; OutM3 += v;
                int c = EndCol[k];
                if (c >= 0 && b.Known[c]) { double t = v / area / tick + carry; long tk = (long)t; carry = t - tk; GaveOn += b.Change(c, tk); }
                else EdgeOut += (long)(v / area / tick);
            }
            // over the banks, both ways (the weir), and 2D water that has run into the stream's own columns
            for (int k = 0; k < Nodes; k++)
            {
                if (double.IsNaN(Zmin[k])) continue;
                Eta[k] = Level(k);
                for (int side = 0; side < 2; side++)
                {
                    int c = side == 0 ? ColL[k] : ColR[k]; double bank = side == 0 ? BankL[k] : BankR[k];
                    if (c < 0 || !b.Known[c]) continue;
                    double s2 = b.Surface(c), hi = Math.Max(Eta[k], s2), H = hi - Math.Max(bank, Math.Min(Eta[k], s2)); if (H <= 0.001 || hi <= bank) continue;
                    double v = WeirC * Len[k] * Math.Pow(H, 1.5) * dt;
                    if (Eta[k] > s2)
                    {   // out over the bank onto the field
                        double over = Math.Max(0, Vol[k] - Area(k, bank) * Len[k]); v = Math.Min(v, over); if (v <= 0) continue;
                        double t = v / area / tick + carry; long tk = (long)t; carry = t - tk; long got = b.Change(c, tk); Vol[k] -= got * tick * area; SpilledOut += got; OutM3 += got * tick * area;
                    }
                    else
                    {   // back in from the field
                        double over = Math.Max(0, (s2 - Math.Max(bank, b.Bed[c])) * area); v = Math.Min(v, over); if (v <= 0) continue;
                        long got = -b.Change(c, -(long)(v / area / tick)); Vol[k] += got * tick * area; CameBack += got; InM3 += got * tick * area;
                    }
                }
                foreach (int c in Owned[k]) { long d = b.D[c]; if (d > 0) { long got = -b.Change(c, -d); Vol[k] += got * tick * area; Absorbed += got; InM3 += got * tick * area; } }
            }
            _tickCarry = carry;
            for (int k = 0; k < Nodes; k++) Eta[k] = Level(k);
            Publish(b);
            LastMs = sw.Elapsed.TotalMilliseconds; MaxMs = Math.Max(MaxMs, LastMs); Steps++; SumMs += LastMs; LastSub = sub;
        }
        public double LastMs, MaxMs, SumMs, BuildMs; public long Steps; public int LastSub;

        /// <summary>The level to draw over the stream's columns (Basin.DrawLevel): every column whose square the wet top width reaches.</summary>
        void Publish(Basin b)
        {
            int N = b.N; if (b.DrawLevel == null) { b.DrawLevel = new float[N * N]; b.DrawDepth = new float[N * N]; b.DrawUx = new float[N * N]; b.DrawUz = new float[N * N]; for (int c = 0; c < N * N; c++) b.DrawLevel[c] = float.NaN; }
            if (_drawn != null) foreach (int c in _drawn) b.DrawLevel[c] = float.NaN;
            int fi0 = b.FineI0, fj0 = b.FineJ0, fi1 = b.FineI1, fj1 = b.FineJ1;
            _drawn = _drawn ?? new List<int>(); _drawn.Clear(); int i0 = int.MaxValue, j0 = int.MaxValue, i1 = -1, j1 = -1;
            for (int k = 0; k < Nodes; k++)
            {
                double h = Depth(k); if (h < SurfaceMesh.DrawMin) continue;
                double half = 0.5 * Tab(_T[k], k, Eta[k]), u = Speed(k), tx = Ny[k], ty = -Nx[k];
                int r = (int)Math.Ceiling(half / b.Dx) + 1;
                for (int dj = -r; dj <= r; dj++) for (int di = -r; di <= r; di++)
                {
                    int ci = (int)Math.Floor(X[k]) + di, cj = (int)Math.Floor(Y[k]) + dj; if (ci < 0 || cj < 0 || ci >= N || cj >= N) continue;
                    double ox = (ci + 0.5 - X[k]) * b.Dx, oy = (cj + 0.5 - Y[k]) * b.Dx, across = Math.Abs(ox * Nx[k] + oy * Ny[k]), along = Math.Abs(ox * tx + oy * ty);
                    if (across > half + b.Dx * 0.71 || along > Len[k] * 0.5 + b.Dx * 0.71) continue;
                    int c = ci + N * cj; if (!b.Known[c]) continue;
                    if (fi1 >= 0 && ci >= fi0 && ci <= fi1 && cj >= fj0 && cj <= fj1) continue;   // the GPU window draws the stream here
                    if (float.IsNaN(b.DrawLevel[c]) || Eta[k] > b.DrawLevel[c]) { b.DrawLevel[c] = (float)Eta[k]; b.DrawDepth[c] = (float)h; b.DrawUx[c] = (float)(u * tx); b.DrawUz[c] = (float)(u * ty); }
                    _drawn.Add(c); if (ci < i0) i0 = ci; if (cj < j0) j0 = cj; if (ci > i1) i1 = ci; if (cj > j1) j1 = cj;
                }
            }
            b.StreamI0 = i0; b.StreamJ0 = j0; b.StreamI1 = i1; b.StreamJ1 = j1; b.StreamDrawn = _drawn.Count;
        }
        List<int> _drawn; double _area = 4;

        /// <summary>The probe: one line for the log.</summary>
        public string Describe()
        {
            double vol = 0, hMax = 0, uMax = 0; int wet = 0, over = 0; for (int k = 0; k < Nodes; k++) { vol += Vol[k]; double h = Depth(k); if (h > 0.005) wet++; hMax = Math.Max(hMax, h); uMax = Math.Max(uMax, Math.Abs(Speed(k))); if (Eta[k] > Math.Min(BankL[k], BankR[k]) + 0.001) over++; }
            return "STREAMS (1D, 2026-11-11): " + Note + " (built in " + BuildMs.ToString("0") + " ms); step " + (Steps > 0 ? SumMs / Steps : 0).ToString("0.00") + " ms mean, " + MaxMs.ToString("0.00") + " ms worst, " + LastSub + " substeps (worker thread); now " + wet + " of " + Nodes + " nodes wet, " + vol.ToString("0.0") + " m3 held, deepest " + hMax.ToString("0.00") + " m, fastest " + uMax.ToString("0.00")
                + " m/s, " + over + " nodes over a bank, " + FroudeCut + " link-steps held to Froude " + FrMax + "; in " + InM3.ToString("0.0") + " m3 (heads + back from the field), out " + OutM3.ToString("0.0") + " m3 (on, over the edge, onto the field), onto the field "
                + (SpilledOut * Basin.Tick * _area).ToString("0.00") + " m3, back " + (CameBack * Basin.Tick * _area).ToString("0.00") + " m3, 2D water taken in " + (Absorbed * Basin.Tick * _area).ToString("0.00") + " m3";
        }
    }
}
