// HopelessHydro 0.11.0 -- THE SURF. Owner, 2026-10-19, with a recording of a real beach: "this is how our ocean should
// look as water hits the shore". Up to 0.10.1 the swell was faded to nothing over half a wavelength from dry ground
// (SwellField's shore taper), so the sea met the beach flat: the opposite of a beach.
//
// Processes, not shapes: the waves come in from the open sea and the seabed does the rest.
//   1. Refraction: each swell component's phase is the eikonal |grad phi| = k(h), k from the linear dispersion
//      relation w^2 = g k tanh(k h), solved by fast marching from the open sea (first arrival). Crests turn to face
//      the shore and wrap round headlands because the seabed slows them, not because they are told to.
//   2. Shoaling and refraction of height: the wave energy flux E cg along the rays is conserved (first-order upwind
//      finite volume in the fast-marching order), so H grows as cg falls and spreads where rays diverge.
//   3. Breaking: a component's height is capped at DepthLimit x h (Thornton & Guza 1983: Hrms/h = 0.42, Hs = 0.6 h);
//      the energy over the cap is gone (it went into the surf). Individual waves break where their own height passes
//      the McCowan limit 0.78 h, so the bigger waves of a group break further out -- the surf zone's several lines.
//   4. The wave's shape: Ruessink, Ramaekers & van Rijn (2012, Coastal Eng. 65:56-63) give the nonlinearity B and
//      phase psi from the Ursell number, fed to Abreu et al.'s (2010, Coastal Eng. 57:656-667) analytic wave: a
//      sinusoid offshore, crest-peaked (skewed) as it shoals, saw-toothed (asymmetric, a bore) in the surf.
//   5. Run-up: Stockdon et al. (2006, Coastal Eng. 53:573-588) R2 from the deep-water height and wavelength and the
//      beach-face slope; each bore's own run-up from its own height; the swash front ballistic (Shen & Meyer 1963).
// Everything here is game-free (tests run it offline); the game feeds it a snapshot of the basin.
using System;
using System.Collections.Generic;

namespace HopelessHydro
{
    internal static class SurfMath
    {
        internal const double GammaB = 0.78;          // McCowan (1894): a solitary wave breaks at H = 0.78 h
        internal const double SettledBore = 0.6;      // a broken wave settles to about 0.6 h (inner surf, Hs/h; TG83 x sqrt2)
        internal const double Q2 = 1.97788;           // sqrt(ln 50): the Rayleigh 2 % height over Hrms (Stockdon's R2 is a 2 % value)

        /// <summary>Wavenumber (rad/m) for angular frequency om in water h deep: om^2 = g k tanh(k h) (Newton, from
        /// Eckart's guess). h at least 1 cm.</summary>
        internal static double K(double om, double h, double g)
        {
            h = Math.Max(0.01, h);
            double k0 = om * om / g;
            double k = k0 / Math.Sqrt(Math.Tanh(k0 * h));               // Eckart (1952): within 5 %
            for (int it = 0; it < 6; it++)
            {
                double t = Math.Tanh(k * h), f = g * k * t - om * om;
                double df = g * t + g * k * h * (1 - t * t);
                double dk = f / df; k -= dk;
                if (Math.Abs(dk) < 1e-10 * k) break;
            }
            return k;
        }

        /// <summary>Group velocity, m/s.</summary>
        internal static double Cg(double om, double k, double h)
        {
            double kh = Math.Min(k * Math.Max(h, 0.01), 40);
            return om / k * 0.5 * (1 + 2 * kh / Math.Sinh(2 * kh));
        }

        /// <summary>Ruessink et al. (2012) eq. 9-11: total nonlinearity B and its phase psi (rad, -pi/2 .. 0) from
        /// the Ursell number Ur = (3/8) Hs k / (k h)^3. Constants p1..p6 from their fit (Table 1).</summary>
        internal static void Ruessink(double hs, double k, double h, out double B, out double psi)
        {
            const double p1 = 0, p2 = 0.857, p3 = -0.471, p4 = 0.297, p5 = 0.815, p6 = 0.672;
            double kh = k * Math.Max(h, 0.01);
            double ur = 0.375 * hs * k / (kh * kh * kh);
            if (!(ur > 1e-9)) { B = 0; psi = -Math.PI / 2; return; }
            B = p1 + (p2 - p1) / (1 + Math.Exp((p3 - Math.Log10(ur)) / p4));
            psi = (-90 + 90 * Math.Tanh(p5 / Math.Pow(ur, p6))) * Math.PI / 180;
        }

        /// <summary>Abreu's r and phi from Ruessink's B and psi (Ruessink et al. 2012 eq. 12-14):
        /// b = B sqrt2 / sqrt(9 + 2 B^2), r = 2 b / (1 + b^2), phi = -psi - pi/2. r held under 0.6 (Abreu's range).</summary>
        internal static void AbreuParams(double B, double psi, out double r, out double phi)
        {
            double b = B * Math.Sqrt(2) / Math.Sqrt(9 + 2 * B * B);
            r = Math.Min(0.6, 2 * b / (1 + b * b));
            phi = -psi - Math.PI / 2;
        }

        /// <summary>Abreu et al. (2010) eq. 7 with Uw = 1: the wave's shape against its phase in time, wt (rad).
        /// Zero mean, (max - min) / 2 = 1. Its derivative d/d(wt) in dS.</summary>
        internal static double Shape(double wt, double r, double phi, out double dS)
        {
            double f = Math.Sqrt(1 - r * r);
            double off = r * Math.Sin(phi) / (1 + f);
            double s = Math.Sin(wt), c = Math.Cos(wt);
            double den = 1 - r * Math.Cos(wt + phi);
            double num = s + off;
            dS = f * (c * den - num * r * Math.Sin(wt + phi)) / (den * den);
            return f * num / den;
        }

        /// <summary>Shape with Abreu's constants worked out (f, offset, cos phi, sin phi): two trigonometric calls, not four.</summary>
        internal static double ShapeFast(double wt, double r, double f, double off, double cp, double sp, out double dS)
        {
            double s = Math.Sin(wt), c = Math.Cos(wt);
            double cwp = c * cp - s * sp, swp = s * cp + c * sp;
            double den = 1 - r * cwp, num = s + off;
            dS = f * (c * den - num * r * swp) / (den * den);
            return f * num / den;
        }

        /// <summary>Stockdon et al. (2006) eq. 19 (eq. 18 for dissipative beaches, xi0 under 0.3): the 2 % run-up
        /// above the still water (m) from the deep-water height H0, wavelength L0 and the foreshore slope.</summary>
        internal static double R2(double h0, double l0, double beta)
        {
            if (!(h0 > 0) || !(l0 > 0)) return 0;
            double hl = Math.Sqrt(h0 * l0);
            double xi = beta / Math.Sqrt(h0 / l0);
            if (xi < 0.3) return 0.043 * hl;
            return 1.1 * (0.35 * beta * hl + Math.Sqrt(h0 * l0 * (0.563 * beta * beta + 0.004)) / 2);
        }

        // ---- One wave's own height: the same numbers on the CPU (the mesh) and the GPU (the foam), so the bore the
        // mesh lifts is the one the shader whitens. HW_Hash / HW_Noise of BillboardWater.hlsli, ported bit for bit
        // (32-bit unsigned arithmetic).
        internal static double Hash(int x, int y)
        {
            uint h = unchecked((uint)x * 1597334677u ^ (uint)y * 3812015801u);
            h ^= h >> 16; h = unchecked(h * 2246822519u); h ^= h >> 13;
            return (h & 0x00ffffffu) / 16777215.0;
        }

        internal static double Noise(double px, double py)
        {
            int ix = (int)Math.Floor(px), iy = (int)Math.Floor(py);
            double fx = px - ix, fy = py - iy;
            double ux = fx * fx * fx * (fx * (fx * 6 - 15) + 10), uy = fy * fy * fy * (fy * (fy * 6 - 15) + 10);
            double a = Hash(ix, iy) + (Hash(ix + 1, iy) - Hash(ix, iy)) * ux;
            double b = Hash(ix, iy + 1) + (Hash(ix + 1, iy + 1) - Hash(ix, iy + 1)) * ux;
            return a + (b - a) * uy;
        }

        internal const double GroupWaves = 6.5;        // waves a group, CHOSEN (sets of 5-8 are typical of a wind sea's beat)
        internal const double CrestMetres = 45;         // m over which one crest's height wanders along it, CHOSEN

        /// <summary>Wave n's height over the rms at plane point (x, y) m: Rayleigh-distributed (the sea's heights,
        /// Longuet-Higgins 1952), in groups, and wandering along the crest. Mean square close to 1.</summary>
        internal static double WaveQ(int n, double x, double y)
        {
            double along = 0.78 + 0.44 * Noise(x / CrestMetres + n * 0.37, y / CrestMetres + n * 0.61);
            return WaveBase(n) * along;
        }

        // wave n's own part (its Rayleigh height in its group): the same for every point, so kept (game thread)
        static readonly int[] _qn = new int[1024]; static readonly double[] _qv = new double[1024]; static readonly bool[] _qh = new bool[1024];
        internal static double WaveBase(int n)
        {
            int k = n & 1023;
            if (_qh[k] && _qn[k] == n) return _qv[k];
            double u = Math.Max(0.002, Hash(n, 7919));
            double v = Math.Sqrt(-Math.Log(u)) * (0.72 + 0.56 * Noise(n / GroupWaves, 3.5));
            _qn[k] = n; _qv[k] = v; _qh[k] = true;
            return v;
        }

        /// <summary>A bore's height (m) from its unbroken height qh: unchanged until it passes 0.78 h, then settling
        /// towards 0.6 h as it runs on (CHOSEN blend over half as much again).</summary>
        internal static double BoreHeight(double qh, double h)
        {
            double hb = GammaB * h;
            if (qh <= hb) return qh;
            double over = Math.Min(1, (qh / hb - 1) / 0.5);
            over = over * over * (3 - 2 * over);
            return hb + (SettledBore * h - hb) * over;
        }
    }

    /// <summary>What the surf model reads: a copy of the basin, the sea, the swell, the anchor the phases are matched at.</summary>
    internal sealed class SurfInput
    {
        public int N; public double Dx, G = 9.81;
        public double[] Bed; public long[] D; public bool[] Known;
        public double Sea = double.NaN;                   // the sea's level (NaN: no sea here)
        public double Hs0, Tp, Heading;                   // the deep-water sea: Hs (m), peak period (s), heading (rad, E1/E2)
        public double[] Om = new double[Swell.K], Dir = new double[Swell.K], Phase0 = new double[Swell.K];
        public int AnchorC = -1;                          // a column whose phases are matched to 'Match' (the previous field), or -1
        public SurfField Match;
    }

    /// <summary>One solved surf: per column phases and heights per swell component, the breaking index, the wave's
    /// shape, and on the dry beach beside the sea the swash's reach and timing. Immutable once made.</summary>
    internal sealed class SurfField
    {
        internal const int K = Swell.K, Dom = 1;           // the peak component (Swell.PerMul 1.0) carries the bores
        internal const double DeepFactor = 0.5;           // h over L at which the sea is deep (tanh(pi) = 0.996)
        internal const double SwashReach = 1.6;           // the swash band is drawn out to this x R2 / slope, CHOSEN
        internal const double MinSlope = 0.008, MaxSlope = 0.35;    // beach-face slopes taken; steeper is a cliff (no swash)

        public int N; public double Dx, G, Hs0, Tp, Heading, Sea;
        public readonly double[] Om = new double[K], Phase0 = new double[K];
        public float[][] Phi = new float[K][], Hc = new float[K][];     // rad; Hs-equivalent m (capped at breaking)
        public float[] Rho;              // per sea column: rms unbroken height over 0.78 h (a wave of q > 1/rho breaks here)
        public float[] HrmsNb;           // per sea column: the unbroken rms height (m) shoaled and refracted
        public float[] ShR, ShP;         // per sea column: Abreu r and phi of the wave's shape
        public bool[] SeaCol;
        // the swash, per dry column within reach of the sea: distance to the still-water line (m), the peak component's
        // phase where the bores reach that line (rad), the beach-face slope, the 2 % run-up (m); NaN elsewhere
        public float[] ShoreX, ShoreTheta, Beta, Run2;
        public int SeaColumns, ShallowColumns, SeedColumns, SwashColumns, BreakingColumns, ShadowColumns;
        public double MaxHs, MeanR2, MeanBeta, Ms;
        public bool Any { get { return SeaColumns > 0; } }

        /// <summary>The swell component i's phase in time at column c and time t (rad): Theta = phi - w t + phase0.</summary>
        public double Theta(int i, int c, double t) { return Phi[i][c] - Clock(Om[i], t) + Phase0[i]; }

        /// <summary>w t, wrapped every 4096 waves: what the GPU is sent must stay inside a float's precision, and the
        /// CPU wraps it the same way so both count the same wave n (one jump of the waves' numbering every ~6 h).</summary>
        internal const double Wrap = 2 * Math.PI * 4096;
        internal static double Clock(double om, double t) { double a = om * t; return a - Wrap * Math.Floor(a / Wrap); }

        // ------------------------------------------------------------------------------------------------ solve
        internal static SurfField Compute(SurfInput s)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var f = new SurfField();
            int N = s.N, n2 = N * N; double dx = s.Dx, g = s.G;
            f.N = N; f.Dx = dx; f.G = g; f.Hs0 = s.Hs0; f.Tp = s.Tp; f.Heading = s.Heading; f.Sea = s.Sea;
            for (int i = 0; i < K; i++) { f.Om[i] = s.Om[i]; f.Phase0[i] = s.Phase0[i]; }
            var h = new double[n2];
            var sea = new bool[n2];
            f.SeaCol = sea;
            long min = (long)(SurfaceMesh.DrawMin / Basin.Tick);
            if (!double.IsNaN(s.Sea))
                for (int c = 0; c < n2; c++)
                {
                    if (!s.Known[c] || s.D[c] < min) continue;
                    double surf = s.Bed[c] + s.D[c] * Basin.Tick;
                    if (Math.Abs(surf - s.Sea) >= SwellField.Tol) continue;
                    sea[c] = true; h[c] = s.D[c] * Basin.Tick; f.SeaColumns++;
                }
            for (int i = 0; i < K; i++) { f.Phi[i] = new float[n2]; f.Hc[i] = new float[n2]; }
            f.Rho = new float[n2]; f.HrmsNb = new float[n2]; f.ShR = new float[n2]; f.ShP = new float[n2];
            f.ShoreX = new float[n2]; f.ShoreTheta = new float[n2]; f.Beta = new float[n2]; f.Run2 = new float[n2];
            for (int c = 0; c < n2; c++) { f.ShoreX[c] = float.NaN; f.ShoreTheta[c] = float.NaN; f.Beta[c] = float.NaN; f.Run2[c] = float.NaN; }
            if (f.SeaColumns == 0 || !(s.Hs0 > 0) || !(s.Tp > 0)) { f.Ms = sw.Elapsed.TotalMilliseconds; return f; }

            // The open sea's direction of travel for each component, and which sea columns it reaches in a straight
            // line from the region's upwind edge (the lee of land is in shadow: waves get there only by bending).
            var hnb2 = new double[n2];             // sum of the components' unbroken H^2
            var lit = Lit(sea, N, s.Heading);
            for (int c = 0; c < n2; c++) if (sea[c] && !lit[c]) f.ShadowColumns++;

            var phi = new double[n2]; var P = new double[n2]; var Pnb = new double[n2];
            var kx = new float[n2]; var ky = new float[n2]; var kk = new double[n2]; var cg = new double[n2];
            var state = new byte[n2]; var order = new int[n2]; var done = new bool[n2];
            for (int i = 0; i < K; i++)
            {
                double om = s.Om[i], k0 = om * om / g, dir = s.Dir[i], ca = Math.Cos(dir), sa = Math.Sin(dir);
                double L0 = 2 * Math.PI / k0, cg0 = g / (2 * om);
                int nOrder = 0, seeds = 0;
                var heap = new Heap(4096);
                for (int c = 0; c < n2; c++)
                {
                    state[c] = 0; P[c] = 0; Pnb[c] = 0; phi[c] = double.PositiveInfinity; done[c] = false;
                    if (!sea[c]) continue;
                    kk[c] = SurfMath.K(om, h[c], g); cg[c] = SurfMath.Cg(om, kk[c], h[c]);
                    int ci = c % N, cj = c / N;
                    bool deep = h[c] >= DeepFactor * L0;
                    bool edge = ci == 0 || cj == 0 || ci == N - 1 || cj == N - 1;
                    bool inward = (ci == 0 && ca > 0.05) || (ci == N - 1 && ca < -0.05) || (cj == 0 && sa > 0.05) || (cj == N - 1 && sa < -0.05);
                    if (!lit[c] || !(deep || (edge && inward))) continue;
                    // the open sea: a plane wave, k0 along its heading (the eikonal is exact for it on this stencil)
                    phi[c] = k0 * (ci * dx * ca + cj * dx * sa);
                    state[c] = 2; order[nOrder++] = c; seeds++;
                    // a seed on the region's edge in shallower water carries the open sea's height shoaled to its depth
                    double H0 = s.Hs0 * (deep ? 1 : Math.Sqrt(cg0 / cg[c])), Hb = WeatherModel.DepthLimit * h[c];
                    P[c] = Math.Min(H0, Hb) * Math.Min(H0, Hb) * cg[c]; Pnb[c] = H0 * H0 * cg[c];
                    kx[c] = (float)ca; ky[c] = (float)sa;
                }
                if (i == Dom) f.SeedColumns = seeds;
                // fast marching outward from the open sea (Sethian 1996)
                for (int q = 0; q < nOrder; q++) Push(order[q], N, sea, state, phi, kk, dx, heap);
                while (heap.Count > 0)
                {
                    double key; int c = heap.Pop(out key);
                    if (state[c] == 2 || key > phi[c] + 1e-9) continue;
                    state[c] = 2; order[nOrder++] = c;
                    Push(c, N, sea, state, phi, kk, dx, heap);
                }
                // energy flux along the rays, in the order the front reached each column (upwind first)
                for (int q = 0; q < nOrder; q++) done[order[q]] = P[order[q]] > 0 || Pnb[order[q]] > 0;
                for (int q = 0; q < nOrder; q++)
                {
                    int c = order[q];
                    if (done[c]) continue;                           // a seed
                    int ci = c % N, cj = c / N;
                    double pl = ci > 0 && state[c - 1] == 2 ? phi[c - 1] : double.PositiveInfinity;
                    double pr = ci < N - 1 && state[c + 1] == 2 ? phi[c + 1] : double.PositiveInfinity;
                    double pd = cj > 0 && state[c - N] == 2 ? phi[c - N] : double.PositiveInfinity;
                    double pu = cj < N - 1 && state[c + N] == 2 ? phi[c + N] : double.PositiveInfinity;
                    // the gradient from the upwind (smaller) neighbour along each axis
                    double gx = 0, gy = 0;
                    if (pl < phi[c] || pr < phi[c]) gx = pl <= pr ? (phi[c] - pl) / dx : -(phi[c] - pr) / dx;
                    if (pd < phi[c] || pu < phi[c]) gy = pd <= pu ? (phi[c] - pd) / dx : -(phi[c] - pu) / dx;
                    double gl = Math.Sqrt(gx * gx + gy * gy);
                    if (gl <= 0) continue;
                    kx[c] = (float)(gx / gl); ky[c] = (float)(gy / gl);
                    double inC = 0, inN = 0;
                    if (ci > 0 && done[c - 1] && kx[c - 1] > 0) { inC += kx[c - 1] * P[c - 1]; inN += kx[c - 1] * Pnb[c - 1]; }
                    if (ci < N - 1 && done[c + 1] && kx[c + 1] < 0) { inC -= kx[c + 1] * P[c + 1]; inN -= kx[c + 1] * Pnb[c + 1]; }
                    if (cj > 0 && done[c - N] && ky[c - N] > 0) { inC += ky[c - N] * P[c - N]; inN += ky[c - N] * Pnb[c - N]; }
                    if (cj < N - 1 && done[c + N] && ky[c + N] < 0) { inC -= ky[c + N] * P[c + N]; inN -= ky[c + N] * Pnb[c + N]; }
                    double outw = Math.Abs(kx[c]) + Math.Abs(ky[c]);
                    // Diffraction, approximately: energy leaks sideways across the rays from the columns beside this one
                    // already reached (the parabolic approximation spreads a crest's energy over sqrt(x / k) after x m;
                    // per column that is a share ~ 1 / (2 k dx)). Uniform energy is left as it is. CHOSEN weight 0.5.
                    double kap = 0.5 * Math.Min(1, 1 / (2 * kk[c] * dx)), tx = -ky[c], ty = kx[c], sC = 0, sN = 0, wS = 0;
                    if (ci > 0 && done[c - 1]) { double w = Math.Abs(tx); sC += w * P[c - 1]; sN += w * Pnb[c - 1]; wS += w; }
                    if (ci < N - 1 && done[c + 1]) { double w = Math.Abs(tx); sC += w * P[c + 1]; sN += w * Pnb[c + 1]; wS += w; }
                    if (cj > 0 && done[c - N]) { double w = Math.Abs(ty); sC += w * P[c - N]; sN += w * Pnb[c - N]; wS += w; }
                    if (cj < N - 1 && done[c + N]) { double w = Math.Abs(ty); sC += w * P[c + N]; sN += w * Pnb[c + N]; wS += w; }
                    double pc = (inC + kap * sC) / (outw + kap * wS), pn = (inN + kap * sN) / (outw + kap * wS);
                    double Hcap = WeatherModel.DepthLimit * h[c];
                    if (pc > Hcap * Hcap * cg[c]) pc = Hcap * Hcap * cg[c];   // breaking: the rest went into the surf
                    P[c] = pc; Pnb[c] = pn; done[c] = true;
                }
                // the phases matched to the previous field at the anchor (so a new solve does not jump the crests there)
                double shift = 0;
                if (s.Match != null && s.AnchorC >= 0 && s.AnchorC < n2 && sea[s.AnchorC] && state[s.AnchorC] == 2
                    && s.Match.N == N && s.Match.SeaCol[s.AnchorC])
                    shift = s.Match.Phi[i][s.AnchorC] - phi[s.AnchorC];
                for (int c = 0; c < n2; c++)
                {
                    if (!sea[c] || state[c] != 2) continue;
                    f.Phi[i][c] = (float)(phi[c] + shift);
                    double Hc = Math.Sqrt(Math.Max(0, P[c]) / cg[c]), Hn = Math.Sqrt(Math.Max(0, Pnb[c]) / cg[c]);
                    f.Hc[i][c] = (float)Hc;
                    hnb2[c] += Hn * Hn;
                    if (i == Dom) { f.ShR[c] = (float)kk[c]; }        // the peak's local k, kept a moment for the shape
                }
                // the peak component: where its bores reach the still-water line (for the swash)
                if (i == Dom) f.PhiDomRaw = phi;
            }
            // per column: the breaking index, the shape
            for (int c = 0; c < n2; c++)
            {
                if (!sea[c]) continue;
                double hs = 0; for (int i = 0; i < K; i++) hs += f.Hc[i][c] * (double)f.Hc[i][c];
                hs = Math.Sqrt(hs / K);
                if (hs > f.MaxHs) f.MaxHs = hs;
                double hrms = Math.Sqrt(hnb2[c] / K) / Math.Sqrt(2);
                f.HrmsNb[c] = (float)hrms;
                f.Rho[c] = (float)(hrms / (SurfMath.GammaB * Math.Max(h[c], 0.01)));
                if (f.Rho[c] > 0.5) f.BreakingColumns++;
                if (h[c] < DeepFactor * 2 * Math.PI / (s.Om[Dom] * s.Om[Dom] / g)) f.ShallowColumns++;
                double B, psi, r, ph;
                SurfMath.Ruessink(hs, f.ShR[c], h[c], out B, out psi);
                SurfMath.AbreuParams(B, psi, out r, out ph);
                f.ShR[c] = (float)r; f.ShP[c] = (float)ph;
            }
            Swash(f, s, h, sea);
            f.PhiDomRaw = null;
            f.Ms = sw.Elapsed.TotalMilliseconds;
            return f;
        }

        double[] PhiDomRaw;

        /// <summary>Sea columns a straight ray from the upwind edge of the region reaches over water only.</summary>
        static bool[] Lit(bool[] sea, int N, double heading)
        {
            var lit = new float[N * N];
            double ca = Math.Cos(heading), sa = Math.Sin(heading);
            // visit columns in order of distance along the heading, upwind first; each takes its upwind point's light
            var idx = new int[N * N]; var key = new double[N * N];
            for (int c = 0; c < N * N; c++) { idx[c] = c; key[c] = (c % N) * ca + (c / N) * sa; }
            Array.Sort(key, idx);
            for (int q = 0; q < idx.Length; q++)
            {
                int c = idx[q]; if (!sea[c]) continue;
                double x = c % N - ca, y = c / N - sa;
                if (x < 0 || y < 0 || x > N - 1 || y > N - 1) { lit[c] = 1; continue; }
                int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y); double fx = x - x0, fy = y - y0;
                int x1 = Math.Min(N - 1, x0 + 1), y1 = Math.Min(N - 1, y0 + 1);
                double v = (lit[x0 + N * y0] * (1 - fx) + lit[x1 + N * y0] * fx) * (1 - fy) + (lit[x0 + N * y1] * (1 - fx) + lit[x1 + N * y1] * fx) * fy;
                lit[c] = v > 0.5 ? 1 : 0;
            }
            var b = new bool[N * N]; for (int c = 0; c < b.Length; c++) b[c] = lit[c] > 0.5f;
            return b;
        }

        static void Push(int c, int N, bool[] sea, byte[] state, double[] phi, double[] kk, double dx, Heap heap)
        {
            int ci = c % N, cj = c / N;
            for (int d = 0; d < 4; d++)
            {
                int x = ci + (d == 0 ? 1 : d == 1 ? -1 : 0), y = cj + (d == 2 ? 1 : d == 3 ? -1 : 0);
                if (x < 0 || y < 0 || x >= N || y >= N) continue;
                int u = x + N * y;
                if (!sea[u] || state[u] == 2) continue;
                double v = Update(u, N, state, phi, kk[u] * dx);
                if (v < phi[u]) { phi[u] = v; state[u] = 1; heap.Push(v, u); }
            }
        }

        /// <summary>The first-order upwind eikonal update: (phi - a)^2 + (phi - b)^2 = (k dx)^2 from the smaller
        /// accepted neighbour on each axis, or one axis alone.</summary>
        static double Update(int c, int N, byte[] state, double[] phi, double kd)
        {
            int ci = c % N, cj = c / N; double inf = double.PositiveInfinity;
            double a = Math.Min(ci > 0 && state[c - 1] == 2 ? phi[c - 1] : inf, ci < N - 1 && state[c + 1] == 2 ? phi[c + 1] : inf);
            double b = Math.Min(cj > 0 && state[c - N] == 2 ? phi[c - N] : inf, cj < N - 1 && state[c + N] == 2 ? phi[c + N] : inf);
            if (double.IsInfinity(a) && double.IsInfinity(b)) return inf;
            if (double.IsInfinity(a) || double.IsInfinity(b) || Math.Abs(a - b) >= kd) return Math.Min(a, b) + kd;
            return 0.5 * (a + b + Math.Sqrt(2 * kd * kd - (a - b) * (a - b)));
        }

        /// <summary>The swash: every dry column within reach of a sea column gets the distance to the nearest still-
        /// water line, that line's peak-component phase, the beach-face slope there and the 2 % run-up.</summary>
        static void Swash(SurfField f, SurfInput s, double[] h, bool[] sea)
        {
            int N = f.N, n2 = N * N; double dx = f.Dx, g = f.G;
            double om = s.Om[Dom], L0 = g * s.Tp * s.Tp / (2 * Math.PI);
            double k0 = om * om / g, cg0 = g / (2 * om);
            var phiD = f.PhiDomRaw;
            // shore columns: sea columns next to known dry ground
            long min = (long)(SurfaceMesh.DrawMin / Basin.Tick);
            var src = new int[n2]; var dist = new float[n2];
            const float BIG = 1e9f, D1 = 1f, D2 = 1.41421356f;
            for (int c = 0; c < n2; c++) { src[c] = -1; dist[c] = BIG; }
            var shoreBeta = new Dictionary<int, double>(); var shoreR2 = new Dictionary<int, double>();
            double sumR = 0, sumB = 0; int nShore = 0;
            for (int c = 0; c < n2; c++)
            {
                if (!sea[c] || float.IsInfinity((float)phiD[c])) continue;
                int ci = c % N, cj = c / N; bool shore = false;
                for (int d = 0; d < 4 && !shore; d++)
                {
                    int x = ci + (d == 0 ? 1 : d == 1 ? -1 : 0), y = cj + (d == 2 ? 1 : d == 3 ? -1 : 0);
                    if (x < 0 || y < 0 || x >= N || y >= N) continue;
                    int u = x + N * y;
                    if (s.Known[u] && s.D[u] < min) shore = true;
                }
                if (!shore) continue;
                // the beach face: the ground's mean slope over the dry columns within 6 m upslope, and this column's
                double sl = 0; int ns = 0;
                for (int dj = -3; dj <= 3; dj++)
                    for (int di = -3; di <= 3; di++)
                    {
                        int x = ci + di, y = cj + dj;
                        if (x < 1 || y < 1 || x >= N - 1 || y >= N - 1) continue;
                        int u = x + N * y; if (!s.Known[u] || !s.Known[u + 1] || !s.Known[u - 1] || !s.Known[u + N] || !s.Known[u - N]) continue;
                        double gx = (s.Bed[u + 1] - s.Bed[u - 1]) / (2 * dx), gy = (s.Bed[u + N] - s.Bed[u - N]) / (2 * dx);
                        sl += Math.Sqrt(gx * gx + gy * gy); ns++;
                    }
                if (ns == 0) continue;
                double beta = sl / ns;
                // Stockdon's H0 is the deep-water height; a sheltered or diverging stretch gets less: the unbroken
                // height here over a straight-in wave's at this depth (shoaling alone) is that share
                double hnb = f.HrmsNb[c] * Math.Sqrt(2), ks = Math.Sqrt(cg0 / SurfMath.Cg(om, SurfMath.K(om, h[c], g), h[c]));
                double share = Math.Max(0, Math.Min(1, hnb / Math.Max(1e-6, s.Hs0 * ks)));
                double r2 = beta >= MinSlope && beta <= MaxSlope ? SurfMath.R2(s.Hs0 * share * share, L0, beta) : 0;
                src[c] = c; dist[c] = 0; shoreBeta[c] = beta; shoreR2[c] = r2;
                if (r2 > 0) { sumR += r2; sumB += beta; nShore++; }
            }
            f.MeanR2 = nShore > 0 ? sumR / nShore : 0; f.MeanBeta = nShore > 0 ? sumB / nShore : 0;
            // nearest shore column for every dry column (two-pass chamfer carrying the source), over known dry ground
            for (int pass = 0; pass < 2; pass++)
            {
                int start = pass == 0 ? 0 : n2 - 1, step = pass == 0 ? 1 : -1;
                for (int c = start; c >= 0 && c < n2; c += step)
                {
                    if (sea[c] || !s.Known[c]) continue;
                    int ci = c % N, cj = c / N;
                    for (int d = 0; d < 4; d++)
                    {
                        int x, y;
                        if (d == 0) { x = ci - step; y = cj; }
                        else if (d == 1) { x = ci; y = cj - step; }
                        else if (d == 2) { x = ci + step; y = cj - step; }
                        else { x = ci - step; y = cj - step; }
                        if (x < 0 || y < 0 || x >= N || y >= N) continue;
                        int u = x + N * y; if (src[u] < 0) continue;
                        float nd = dist[u] + (d < 2 ? D1 : D2);
                        if (nd < dist[c]) { dist[c] = nd; src[c] = src[u]; }
                    }
                }
            }
            for (int c = 0; c < n2; c++)
            {
                if (sea[c] || src[c] < 0) continue;
                int o = src[c]; double r2 = shoreR2[o], beta = shoreBeta[o];
                if (!(r2 > 0)) continue;
                double x = dist[c] * dx - 0.5 * dx;           // from the still-water line (half a column landward of the shore column's centre)
                if (x > SwashReach * r2 / beta + dx) continue;
                f.ShoreX[c] = (float)Math.Max(0, x); f.ShoreTheta[c] = f.Phi[Dom][o] - f.ShP[o];      // the fronts' phase (FrontTheta)
                f.Beta[c] = (float)beta; f.Run2[c] = (float)r2; f.SwashColumns++;
            }
        }

        /// <summary>A binary min-heap of (key, column) with lazy deletion.</summary>
        sealed class Heap
        {
            double[] _k; int[] _v; public int Count;
            public Heap(int cap) { _k = new double[cap]; _v = new int[cap]; }
            public void Push(double k, int v)
            {
                if (Count == _k.Length) { Array.Resize(ref _k, Count * 2); Array.Resize(ref _v, Count * 2); }
                int i = Count++;
                while (i > 0) { int p = (i - 1) >> 1; if (_k[p] <= k) break; _k[i] = _k[p]; _v[i] = _v[p]; i = p; }
                _k[i] = k; _v[i] = v;
            }
            public int Pop(out double key)
            {
                key = _k[0]; int top = _v[0];
                double k = _k[--Count]; int v = _v[Count];
                int i = 0;
                while (true)
                {
                    int l = 2 * i + 1; if (l >= Count) break;
                    int m = l + 1 < Count && _k[l + 1] < _k[l] ? l + 1 : l;
                    if (_k[m] >= k) break;
                    _k[i] = _k[m]; _v[i] = _v[m]; i = m;
                }
                _k[i] = k; _v[i] = v;
                return top;
            }
        }

        // ------------------------------------------------------------------------------------------------ the surface
        /// <summary>The field at a point of the mesh: a column corner (I, J), the mean of the sea columns touching it
        /// (corners are where the mesh's vertices are). Filled by At; reused (one per caller thread).</summary>
        internal sealed class Point
        {
            public bool Sea; public double R, Ph, Rho, Hrms;
            public double Sf, Soff, Scp, Ssp;          // Abreu's constants for (R, Ph): f, the offset, cos phi, sin phi
            public readonly double[] Phi = new double[K], Hc = new double[K], Gx = new double[K], Gy = new double[K];
        }

        // the corners already worked out (a field is fixed once solved): index + 1 into _pts, 0 not yet, -1 no sea
        int[] _at; readonly List<Point> _pts = new List<Point>();
        /// <summary>Corner (I, J)'s point, worked out once (do not change it); null when no sea column touches it. One thread.</summary>
        public Point AtCached(int I, int J)
        {
            if (I < 0 || J < 0 || I > N || J > N) return null;
            if (_at == null) _at = new int[(N + 1) * (N + 1)];
            int k = I + (N + 1) * J, v = _at[k];
            if (v > 0) return _pts[v - 1];
            if (v < 0) return null;
            var p = new Point();
            if (!At(I, J, p)) { _at[k] = -1; return null; }
            _pts.Add(p); _at[k] = _pts.Count;
            return p;
        }

        /// <summary>Fill p for corner (I, J) (0..N). False when no sea column touches it.</summary>
        public bool At(int I, int J, Point p)
        {
            p.Sea = false;
            int k = 0; double r = 0, ph = 0, rho = 0, hr = 0;
            for (int i = 0; i < K; i++) { p.Phi[i] = 0; p.Hc[i] = 0; p.Gx[i] = 0; p.Gy[i] = 0; }
            for (int dj = -1; dj <= 0; dj++)
                for (int di = -1; di <= 0; di++)
                {
                    int ci = I + di, cj = J + dj;
                    if (ci < 0 || cj < 0 || ci >= N || cj >= N) continue;
                    int c = ci + N * cj; if (!SeaCol[c]) continue;
                    k++; r += ShR[c]; ph += ShP[c]; rho += Rho[c]; hr += HrmsNb[c];
                    for (int i = 0; i < K; i++)
                    {
                        p.Phi[i] += Phi[i][c]; p.Hc[i] += Hc[i][c];
                        double gx, gy; Grad(i, ci, cj, out gx, out gy); p.Gx[i] += gx; p.Gy[i] += gy;
                    }
                }
            if (k == 0) return false;
            double w = 1.0 / k;
            p.Sea = true; p.R = r * w; p.Ph = ph * w; p.Rho = rho * w; p.Hrms = hr * w;
            p.Sf = Math.Sqrt(1 - p.R * p.R); p.Soff = p.R * Math.Sin(p.Ph) / (1 + p.Sf); p.Scp = Math.Cos(p.Ph); p.Ssp = Math.Sin(p.Ph);
            for (int i = 0; i < K; i++) { p.Phi[i] *= w; p.Hc[i] *= w; p.Gx[i] *= w; p.Gy[i] *= w; }
            return true;
        }

        /// <summary>The peak component's phase in time at a point (rad, wrapped as the GPU is sent it).</summary>
        public double ThetaDom(Point p, double t) { return p.Phi[Dom] - Clock(Om[Dom], t) + Phase0[Dom]; }

        /// <summary>The fronts' phase: -FrontTheta = 2 pi n where wave n's front is (its steepest rise: Abreu's wave
        /// rises fastest where 1 - r cos(w t + phi) is least, w t = -phi). What the GPU is sent per vertex.</summary>
        public double FrontTheta(Point p, double t) { return ThetaDom(p, t) - p.Ph; }

        /// <summary>The sea surface's elevation (m above the still water) and slope (along E1, E2) at point p and time
        /// t: the four components shoaled, refracted and shaped; in the surf, a train of bores of the peak's period,
        /// each its own height. (nx, ny): the point in the shader's world frame (the waves' heights wander along
        /// the crests there). show: how much of each component the mesh shows here (Swell.Show); show0 the peak's.</summary>
        public double Eta(Point p, double t, double nx, double ny, double[] show, out double gx, out double gy)
        {
            gx = gy = 0;
            if (!p.Sea) return 0;
            double r = p.R, ph = p.Ph, w = Blend(p.Rho), e = 0;
            // the sea as it comes in: every component, its own height, shaped
            if (w < 1)
                for (int i = 0; i < K; i++)
                {
                    double a = Swell.Unit * p.Hc[i] * show[i] * (1 - w); if (a <= 0) continue;
                    double th = p.Phi[i] - Clock(Om[i], t) + Phase0[i], dS;
                    double S = SurfMath.ShapeFast(-th, r, p.Sf, p.Soff, p.Scp, p.Ssp, out dS);
                    e += a * S; gx -= a * dS * p.Gx[i]; gy -= a * dS * p.Gy[i];
                }
            // the surf: a train of bores (the peak's phase), wave by wave
            double show0 = show[Dom];
            if (w > 0 && show0 > 0)
            {
                double wt = -ThetaDom(p, t), cyc = -FrontTheta(p, t) / (2 * Math.PI);
                int n = (int)Math.Floor(cyc); double fr = cyc - n;
                double hr = p.Hrms, hh = hr / Math.Max(1e-6, SurfMath.GammaB * p.Rho);     // the depth back from rho
                double q1 = SurfMath.WaveQ(n, nx, ny), q = q1;
                if (fr < 0.25) { double q0 = SurfMath.WaveQ(n - 1, nx, ny); q = q0 + (q1 - q0) * Smooth(fr / 0.25); }   // the height changes over the front (C1)
                double H = SurfMath.BoreHeight(hr * q, hh);
                double a = 0.5 * H * w * show0, dS;
                double S = SurfMath.ShapeFast(wt, r, p.Sf, p.Soff, p.Scp, p.Ssp, out dS);
                e += a * S; gx -= a * dS * p.Gx[Dom]; gy -= a * dS * p.Gy[Dom];
            }
            return e;
        }

        static double Smooth(double u) { u = Math.Max(0, Math.Min(1, u)); return u * u * (3 - 2 * u); }
        /// <summary>CHOSEN: the sea gives way to the bore train as rho goes from 0.35 to 0.8 (breaking begins at 1 for an rms wave).</summary>
        internal static double Blend(double rho) { return Smooth((rho - 0.35) / 0.45); }

        /// <summary>Component i's phase gradient (rad/m, along E1 and E2) at column (ci, cj): central differences over sea neighbours.</summary>
        public void Grad(int i, int ci, int cj, out double px, out double py)
        {
            int c = ci + N * cj; var p = Phi[i];
            bool l = ci > 0 && SeaCol[c - 1], rr = ci < N - 1 && SeaCol[c + 1], d = cj > 0 && SeaCol[c - N], u = cj < N - 1 && SeaCol[c + N];
            px = l && rr ? (p[c + 1] - p[c - 1]) / (2 * Dx) : rr ? (p[c + 1] - p[c]) / Dx : l ? (p[c] - p[c - 1]) / Dx : 0;
            py = d && u ? (p[c + N] - p[c - N]) / (2 * Dx) : u ? (p[c + N] - p[c]) / Dx : d ? (p[c] - p[c - N]) / Dx : 0;
        }

        public string Describe()
        {
            return SeaColumns + " sea columns (" + ShallowColumns + " shoaling, " + BreakingColumns + " in the surf, " + ShadowColumns + " in the lee of land), " + SeedColumns + " open-sea seeds; highest Hs " + MaxHs.ToString("0.00") + " m; swash on " + SwashColumns + " beach columns, mean R2 " + MeanR2.ToString("0.00") + " m on a mean face slope " + MeanBeta.ToString("0.000") + "; solved in " + Ms.ToString("0") + " ms";
        }
    }
}
