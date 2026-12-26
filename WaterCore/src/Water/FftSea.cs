// THE FOURIER SEA (2026-10-23). Game-free.
//
// Owner, 2026-10-23: "There has to be some public resource out there that can teach you how to make waves correctly within
// D3d11" -- then: "I didn't have you look up the resource for no reason use it". These are what they teach, applied:
//
//   - Tessendorf, "Simulating Ocean Water" (SIGGRAPH course notes 1999-2004) and NVIDIA's Direct3D 11 OceanCS sample (512^2 FFT):
//     a sea is not a dozen sines but every wave of a regular wave-vector grid, summed by an inverse FFT --
//         h(x,t) = sum_k h~(k,t) e^{i k.x},   h~(k,t) = h~0(k) e^{i w t} + conj(h~0(-k)) e^{-i w t}
//     with the horizontal ("choppy") displacement D~ = i k^ h~ and the slopes i k h~ further transforms of the same spectrum.
//     The water at rest point x0 is drawn at x0 + D(x0): crests sharp, troughs broad (Gerstner's trochoid, wave by wave).
//   - Several grids ("cascades") of different sizes share the spectrum, each owning its own band of wave numbers, so long and
//     short waves both exist and the tiling of one grid is broken by the others (Arc Blanc 2025 sec. 3.3; GodotOceanWaves;
//     Atlas, GDC 2019). Here three, 128^2 each, lengths in the ratio 4.4 (not a whole number: no two tiles repeat together).
//   - Horvath, "Empirical directional wave spectra for computer graphics" (DigiPro 2015): the JONSWAP spectrum (Hasselmann et al.
//     1973, the same as WaveSpectrum's: alpha and the peak from the wind and the fetch), the TMA depth factor (Kitaigorodskii /
//     Bouws), and the Donelan-Banner directional spreading
//         D(w, th) = 1/2 beta sech^2(beta th) / tanh(beta pi),  beta = 2.61 r^1.3 (r < 0.95), 2.28 r^-1.3 (r < 1.6),
//         10^(-0.4 + 0.8393 exp(-0.567 ln r^2)) beyond;  r = w / w_peak
//     converted to the wave-vector spectrum by S(k) = S(w) D(w, th) |dw/dk| / k.
//   - Tessendorf's foam: where the displacement's Jacobian J = det(I + dD/dx0) falls low the surface is squeezed to a crest
//     about to break (J < 0: it has folded). Here the threshold is not a look: it is set, per spectrum, so that the share of the
//     sea breaking at once is Monahan & O'Muircheartaigh's active whitecap fraction (StormSea: 30 % of W = 3.84e-6 U^3.41).
//
// The amplitude: E|h~0(k)|^2 = S(k) dk^2 / 2, so the field's variance is the spectrum's integral over the cascades' bands (the
// sum over k and -k) -- checked against WaveSpectrum's own m0 (SurfaceCheck). Dispersion w^2 = g k tanh(k depth).
// The two art-directed swells (WaveSet bands 12, 13) are not in here: they stay analytic on top.
using System;
using System.Diagnostics;

namespace HopelessWater
{
    /// <summary>One finished Fourier sea: the fields at time Time, laid out as the GPU's texture.</summary>
    internal sealed class FftField
    {
        internal const int N = 128, Cascades = 3;
        internal const int TexW = 4 * N, TexH = 2 * N;      // blocks (c, 0) = A_c, (c, 1) = B_c for c = 0..2; (3, 0) = Break, (3, 1) = BreakAt
        // A_c: (Dx, Dy, h, Jxy); B_c: (Sx, Sy, Jxx, Jyy) -- all at rest points on the cascade's grid (point i at x = i L / N)
        // Break (cascade 0's grid): (age since the last breaking episode began, age since it ended, the crest's height then, foam)
        // BreakAt: (Dx, Dy) of the crest then
        internal readonly float[] Tex = new float[TexW * TexH * 4];
        internal readonly ushort[] Half = new ushort[TexW * TexH * 4];   // what the GPU gets (R16G16B16A16_FLOAT) and the CPU samples
        internal readonly ushort[] LeanHalf = new ushort[N * N * 6 * 4]; // 6 precomputed LEAN slope-moment slices built on the worker thread
        internal bool HasLean;
        internal readonly float[] L = new float[Cascades], LambdaMin = new float[Cascades];
        internal object Owner;
        internal int Serial;
        internal long Stamp;
        internal double Time;
        internal float Choppy, BreakJ, Rms, MinJ, BreakShare;
        internal double Milliseconds;
        internal double WindAngle;
        internal float PeakLambda;              // 2026-10-25 the spectrum's peak wavelength (m): the shore's shoaling reads it (FftSea.ShoreScale)

        internal int Index(int block, int row, int i, int j) { return 4 * ((row * N + j) * TexW + block * N + i); }
    }

    internal static class FftSea
    {
        const double TwoPi = 2 * Math.PI;
        internal const double Ratio = 4.4;      // the cascades' length ratio
        internal const int Cut = 5;             // a cascade hands over to the next at 5 of the next grid's wave-number steps
        internal const double TauWhitecap = 3.0; // s, e-folding. The same choice as GpuWake.TauWhitecap.
        internal const double TauGrow = 0.5;     // s: an active crest rises over this, so one frame is not full white
        // Callaghan, Deane, Stokes and Ward 2012 (JGR Oceans, 10.1029/2012JC008147): 552 whitecaps, each patch
        // 0.2–10.4 s. Within one observation period a larger patch lasts up to 4× a small one. The area-weighted
        // mean of a whole period sits between 1.4 and 4.8 s; 3 s is the middle the wake's whitecap channel uses.
        // A lone speck uses half of that, a solid patch twice it. The wake's 60 s channel is a ship's bubble wake
        // (Nylund et al. 2021), not open-sea whitecaps.
        internal const double FoamDrift = 0.03;  // of U10: the surface current StormSea already uses (its 3 %, CHOSEN). A slow shear. The streak is the crest leaving the foam behind.
        internal const double EpisodeGap = 0.25; // s: a crest that stops breaking for less than this is still the same episode

        /// <summary>The cascades' lengths for a spectrum peaking at wavelength peakLambda: about six peaks across the first (CHOSEN, so
        /// the peak sits on the grid with room on both sides), a power of two times 24 m (so a change of wind seldom changes the
        /// grid: when it does, the field is a new draw and the old one is not faded out of), 24 m to 3 km.</summary>
        internal static void Lengths(double peakLambda, double[] L)
        {
            double want = Math.Max(192.0, Math.Min(3072.0, 6 * peakLambda));   // 2026-12-26: 24 m in a light wind was a visible repeat; the finest cascade still carries 0.16 m
            L[0] = 24.0 * Math.Pow(2, Math.Round(Math.Log(want / 24.0, 2)));
            for (int c = 1; c < FftField.Cascades; c++) L[c] = L[c - 1] / Ratio;
        }

        /// <summary>Tessendorf's lambda (the displacement over linear theory's): 1 is first-order Lagrangian theory exactly (each wave
        /// its own trochoid). CHOSEN: it rises to 2 from Beaufort 5 (8 m/s) to 10 (24.5 m/s) -- breaking crests are sharper than
        /// linear theory (Stokes' limiting crest is a 120-degree corner). Measured on the 100 km sea at 25 m/s (one draw, 40000
        /// points): the steepest 0.1 % of the sea comes within J 0.12 of a cusp and 0.015 % folds; at 2.5 it would be 0.2 % folded.</summary>
        internal static double ChoppyFor(double u10)
        {
            double f = Math.Max(0, Math.Min(1, (u10 - 8.0) / (24.5 - 8.0)));
            return 1 + f * f * (3 - 2 * f);
        }

        /// <summary>v0.2.4: low-gravity choppiness guard. At Earth g=9.81, gScale=1 (bit-identical to ChoppyFor(u10)).
        /// At Paradise g=3.73, damps choppiness to prevent mesh-folding spikes.</summary>
        internal static double ChoppyFor(double u10, double g)
        {
            double gScale = Math.Max(0.35, Math.Min(1.0, Math.Sqrt(Math.Max(0.5, g) / 9.81)));
            return 1.0 + (ChoppyFor(u10) - 1.0) * gScale;
        }

        /// <summary>Cascade c's band of wave numbers [lo, hi).</summary>
        internal static void Band(double[] L, int c, out double lo, out double hi)
        {
            lo = c == 0 ? TwoPi / L[0] * 0.999 : Cut * TwoPi / L[c];
            hi = c + 1 < FftField.Cascades ? Cut * TwoPi / L[c + 1] : 0.95 * Math.PI * FftField.N / L[c];
        }

        // ------------------------------------------------------------------ the spectrum (Horvath 2015)
        internal static double Jonswap(double w, double alpha, double wp, double g) { return WaveSpectrum.S(w, alpha, wp, g); }

        /// <summary>TMA's depth factor (Horvath eq. 21-22): w_h = w sqrt(depth / g).</summary>
        internal static double Tma(double w, double depth, double g)
        {
            if (depth <= 0) return 1;
            double wh = w * Math.Sqrt(depth / g);
            if (wh <= 1) return 0.5 * wh * wh;
            if (wh < 2) return 1 - 0.5 * (2 - wh) * (2 - wh);
            return 1;
        }

        /// <summary>Donelan-Banner's spreading (normalised over -pi..pi).</summary>
        internal static double Spread(double r, double th)
        {
            double beta;
            if (r < 0.95) beta = 2.61 * Math.Pow(r, 1.3);
            else if (r < 1.6) beta = 2.28 * Math.Pow(r, -1.3);
            else beta = Math.Pow(10, -0.4 + 0.8393 * Math.Exp(-0.567 * Math.Log(r * r)));
            double ch = Math.Cosh(beta * th);
            return 0.5 * beta / (ch * ch) / Math.Tanh(beta * Math.PI);
        }

        /// <summary>Track 3 (Horvath 2015): fetch-driven open-ocean swell fraction (0 on sheltered inland lakes &lt; 5 km,
        /// smoothly rising to 0.35 on large open oceans &gt;= 80 km fetch) without changing SpectrumKey or RNG determinism.</summary>
        internal static double SwellFractionFor(double u10, double fetch)
        {
            if (double.IsNaN(fetch) || fetch <= 5000.0 || u10 <= 0.5) return 0.0;
            double f01 = Math.Max(0.0, Math.Min(1.0, (Math.Log(fetch) - Math.Log(5000.0)) / (Math.Log(80000.0) - Math.Log(5000.0))));
            return 0.35 * f01 * f01 * (3.0 - 2.0 * f01);
        }

        /// <summary>Track 3 (Horvath 2015): 2-spectrum wind + swell directional spreading (exact analytical normalization over -pi..pi).
        /// Blends Donelan-Banner local wind sea with a tighter swell-narrowed sech^2 lobe so long ocean swells align naturally.</summary>
        internal static double HorvathSwellSpread(double r, double th, double swellFraction)
        {
            double baseSpread = Spread(r, th);
            if (swellFraction <= 1e-4) return baseSpread;
            double s = Math.Max(0.0, Math.Min(1.0, swellFraction));
            double beta;
            if (r < 0.95) beta = 2.61 * Math.Pow(r, 1.3);
            else if (r < 1.6) beta = 2.28 * Math.Pow(r, -1.3);
            else beta = Math.Pow(10, -0.4 + 0.8393 * Math.Exp(-0.567 * Math.Log(r * r)));
            // Narrow directional spread strongly near peak swell frequencies (r ~ 1) while preserving short-wave spread
            double peakW = Math.Exp(-1.6 * (r - 1.0) * (r - 1.0));
            double betaSwell = beta * (1.0 + 2.4 * s * (0.35 + 0.65 * peakW));
            double ch = Math.Cosh(betaSwell * th);
            double swellSpread = 0.5 * betaSwell / (ch * ch) / Math.Tanh(betaSwell * Math.PI);
            return baseSpread * (1.0 - s) + swellSpread * s;
        }

        internal static double Omega(double k, double g, double depth) { return Math.Sqrt(g * k * (depth > 0 ? Math.Tanh(k * depth) : 1)); }
        internal static double DOmegaDk(double k, double g, double depth)
        {
            double w = Omega(k, g, depth);
            if (depth <= 0 || k * depth > 20) return g / (2 * w);
            double th = Math.Tanh(k * depth), sech2 = 1 - th * th;
            return g * (th + k * depth * sech2) / (2 * w);
        }

        /// <summary>The wave-vector spectrum S(k) (m^4) at (kx, ky) for a wind blowing at windAngle.</summary>
        internal static double SpectrumK(double kx, double ky, double u10, double fetch, double g, double depth, double windAngle)
        {
            double k = Math.Sqrt(kx * kx + ky * ky);
            if (k <= 0) return 0;
            double alpha, wp; bool full;
            WaveSpectrum.Parameters(u10, fetch, g, out alpha, out wp, out full);
            double w = Omega(k, g, depth);
            double th = Math.Atan2(ky, kx) - windAngle;
            th = Math.Atan2(Math.Sin(th), Math.Cos(th));
            double swellFrac = SwellFractionFor(u10, fetch);
            return Jonswap(w, alpha, wp, g) * Tma(w, depth, g) * HorvathSwellSpread(w / wp, th, swellFrac) * DOmegaDk(k, g, depth) / k;
        }

        /// <summary>One cascade's fixed part: its wave vectors, frequencies and random amplitudes.</summary>
        internal sealed class Spectrum
        {
            internal readonly double[] Re = new double[FftField.N * FftField.N], Im = new double[FftField.N * FftField.N];
            internal readonly double[] W = new double[FftField.N * FftField.N], Kx = new double[FftField.N * FftField.N], Ky = new double[FftField.N * FftField.N];
            internal double M0;     // the variance it carries (sum of S dk^2 over its band)

            internal Spectrum() { }
            internal Spectrum(int c, double[] L, double u10, double fetch, double g, double depth, double windAngle, int seed)
            {
                Recompute(c, L, u10, fetch, g, depth, windAngle, seed);
            }

            /// <summary>Refills this spectrum in place (no allocation of the five 128 KB arrays).</summary>
            internal void Recompute(int c, double[] L, double u10, double fetch, double g, double depth, double windAngle, int seed)
            {
                int N = FftField.N;
                Array.Clear(Re, 0, Re.Length); Array.Clear(Im, 0, Im.Length); M0 = 0;
                double lo, hi; Band(L, c, out lo, out hi);
                double dk = TwoPi / L[c];
                var rnd = new Random(seed * 7919 + c * 104729 + 1);
                for (int j = 0; j < N; j++)
                    for (int i = 0; i < N; i++)
                    {
                        int id = i + N * j;
                        int n = i <= N / 2 ? i : i - N, m = j <= N / 2 ? j : j - N;
                        double kx = n * dk, ky = m * dk, k = Math.Sqrt(kx * kx + ky * ky);
                        // the random draw is made for every cell, used or not, so a cell's wave never depends on the band edges
                        double u1 = 1 - rnd.NextDouble(), u2 = rnd.NextDouble();
                        double rr = Math.Sqrt(-2 * Math.Log(u1)), xr = rr * Math.Cos(TwoPi * u2), xi = rr * Math.Sin(TwoPi * u2);
                        Kx[id] = kx; Ky[id] = ky; W[id] = Omega(k, g, depth);
                        if (k < lo || k >= hi || i == N / 2 || j == N / 2) continue;      // (the Nyquist row and column have no partner)
                        double s = SpectrumK(kx, ky, u10, fetch, g, depth, windAngle) * dk * dk;
                        double a = Math.Sqrt(s / 2) / Math.Sqrt(2);                     // E|h0|^2 = s / 2 (xr, xi each unit variance)
                        Re[id] = xr * a; Im[id] = xi * a;
                        M0 += s;
                    }
            }
        }

        /// <summary>What makes two wave sets the same spectrum for the cache: the inputs quantized (wind to 0.25 m/s and ~1.5 deg, fetch 1 %,
        /// depth 0.5 m, gravity 0.05) so a drifting wind re-uses a slot instead of rebuilding five 128 KB arrays x 3 cascades.</summary>
        internal struct SpectrumKey : IEquatable<SpectrumKey>
        {
            internal long U10, Angle, Fetch, Depth, G, L0, Seed;

            static long Q(double v, double step) { double r = Math.Round(v / step); return double.IsNaN(r) || double.IsInfinity(r) ? long.MinValue : (long)r; }

            internal static SpectrumKey Make(WaveSet w, double depth, double L0)
            {
                double a = w.WindAngle;
                if (double.IsNaN(a) || double.IsInfinity(a)) a = 0;
                a -= TwoPi * Math.Floor((a + Math.PI) / TwoPi);      // [-pi, pi)
                SpectrumKey k;
                k.U10 = Q(w.U10, 0.25);
                k.Angle = Q(a, 0.026);
                double lf = Math.Round(Math.Log(Math.Max(1.0, w.Fetch)) * 100.0);
                k.Fetch = double.IsNaN(lf) || double.IsInfinity(lf) ? long.MaxValue : (long)lf;
                k.Depth = depth <= 0 ? 0 : (long)Math.Round(depth * 2.0);
                k.G = Q(w.Gravity, 0.05);
                k.L0 = (long)Math.Round(L0);
                k.Seed = w.RandomSeed;
                return k;
            }

            public bool Equals(SpectrumKey o) { return U10 == o.U10 && Angle == o.Angle && Fetch == o.Fetch && Depth == o.Depth && G == o.G && L0 == o.L0 && Seed == o.Seed; }
            public override bool Equals(object o) { return o is SpectrumKey && Equals((SpectrumKey)o); }
            public override int GetHashCode()
            {
                unchecked
                {
                    long h = U10; h = h * 31 + Angle; h = h * 31 + Fetch; h = h * 31 + Depth; h = h * 31 + G; h = h * 31 + L0; h = h * 31 + Seed;
                    return (int)(h ^ (h >> 32));
                }
            }
        }

        /// <summary>One cached spectrum for all the cascades.</summary>
        sealed class SpecSlot
        {
            internal readonly Spectrum[] S = new Spectrum[FftField.Cascades];
            internal SpectrumKey Key; internal bool Valid; internal long Used;
        }

        // ------------------------------------------------------------------ the builder's state (one builder at a time)
        internal sealed class Builder
        {
            const int Slots = 6;
            readonly SpecSlot[] _slots = new SpecSlot[Slots];
            SpecSlot _curSlot, _prevSlot; long _tick;
            readonly double[] _vars = new double[FftField.Cascades];
            FftField _bF; SpecSlot _bNew, _bOld; double _bf, _bt;
            readonly Action<int> _cascadeJob;
            sealed class Buf { internal readonly double[] HRe = new double[FftField.N * FftField.N], HIm = new double[FftField.N * FftField.N]; internal readonly double[][] Re = new double[4][], Im = new double[4][]; internal Buf() { for (int q = 0; q < 4; q++) { Re[q] = new double[FftField.N * FftField.N]; Im[q] = new double[FftField.N * FftField.N]; } } }
            readonly Buf[] _buf = { new Buf(), new Buf(), new Buf() };
            readonly double[] _tStart = new double[FftField.N * FftField.N], _tEnd = new double[FftField.N * FftField.N];
            readonly float[] _hb = new float[FftField.N * FftField.N], _dxb = new float[FftField.N * FftField.N], _dyb = new float[FftField.N * FftField.N], _foam = new float[FftField.N * FftField.N], _foamOld = new float[FftField.N * FftField.N], _foamScratch = new float[FftField.N * FftField.N];
            readonly double[] _j = new double[FftField.N * FftField.N], _sorted = new double[FftField.N * FftField.N];
            double _lastTime = double.NaN; object _lastOwner; SpectrumKey _jbKey; bool _jbSet; double _jb = -1;
            internal readonly double[] L = new double[FftField.Cascades];
            internal double Choppy = 1;
            internal int SlotsBuilt;      // spectra recomputed (a cache miss), for tests

            internal Builder()
            {
                for (int i = 0; i < _tEnd.Length; i++) { _tStart[i] = _tEnd[i] = double.NegativeInfinity; }
                _cascadeJob = CascadeJob;
            }

            void CascadeJob(int c) { _vars[c] = Cascade(_bF, c, _bNew.S[c], _bOld != null ? _bOld.S[c] : null, _bf, _bt, _buf[c]); }

            /// <summary>The spectrum for w: a quantized-key hit, else the least recently used slot that is not pinned, rewritten in place.</summary>
            SpecSlot Get(WaveSet w, double depth, SpecSlot pinA, SpecSlot pinB)
            {
                var key = SpectrumKey.Make(w, depth, L[0]);
                int vi = -1; long vu = long.MaxValue;
                for (int i = 0; i < Slots; i++)
                {
                    var s = _slots[i];
                    if (s != null && s.Valid && s.Key.Equals(key)) { s.Used = ++_tick; return s; }
                    if (s != null && (ReferenceEquals(s, pinA) || ReferenceEquals(s, pinB))) continue;
                    long u = s == null || !s.Valid ? -1 : s.Used;
                    if (u < vu) { vu = u; vi = i; }
                }
                if (vi < 0) throw new InvalidOperationException("no free spectrum slot");
                var victim = _slots[vi];
                if (victim == null) { victim = new SpecSlot(); for (int c = 0; c < FftField.Cascades; c++) victim.S[c] = new Spectrum(); _slots[vi] = victim; }
                victim.Valid = false;
                for (int c = 0; c < FftField.Cascades; c++) victim.S[c].Recompute(c, L, w.U10, w.Fetch, w.Gravity, depth, w.WindAngle, w.RandomSeed);
                victim.Key = key; victim.Valid = true; victim.Used = ++_tick; SlotsBuilt++;
                return victim;
            }

            /// <summary>The sea of wave set 'now' (fading in from 'old' by f: its amplitudes blended over the same random draw), at time t.
            /// depth 0: deep water.</summary>
            internal FftField Build(object owner, WaveSet now, WaveSet old, double f, double depth, double t, FftField into)
            {
                long clock = Stopwatch.GetTimestamp();
                int N = FftField.N;
                if (!ReferenceEquals(owner, _lastOwner)) { for (int i = 0; i < _tEnd.Length; i++) { _tStart[i] = _tEnd[i] = double.NegativeInfinity; _foam[i] = 0; } _lastTime = double.NaN; _lastOwner = owner; }
                Lengths(now.PeakLambda, L);
                // the outgoing set is looked up first (a hit refreshes its recency), the incoming one then never evicts it
                SpecSlot _old = old != null && f < 1 ? Get(old, depth, _curSlot, _prevSlot) : null;
                var _new = Get(now, depth, _old, _curSlot);
                _prevSlot = _old; _curSlot = _new;
                if (old == null || f >= 1) f = 1;
                Choppy = f * ChoppyFor(now.U10, now.Gravity) + (1 - f) * (old != null ? ChoppyFor(old.U10, old.Gravity) : 1);
                var F = into ?? new FftField();
                F.Owner = owner; F.Time = t; F.Choppy = (float)Choppy; F.WindAngle = now.WindAngle; F.PeakLambda = (float)now.PeakLambda;
                // the cascades are independent: one thread each (state in fields: a Builder is one worker's, never re-entered)
                _bF = F; _bNew = _new; _bOld = _old; _bf = f; _bt = t;
                try { System.Threading.Tasks.Parallel.For(0, FftField.Cascades, _cascadeJob); }
                finally { _bF = null; _bNew = null; _bOld = null; }
                var vars = _vars;
                F.Rms = (float)Math.Sqrt(vars[0] + vars[1] + vars[2]);
                for (int i = 0; i < F.Tex.Length; i++) F.Half[i] = ToHalf(F.Tex[i]);     // the cascades (Breaking reads them as the GPU will)
                _breakF = f;
                Breaking(F, now, t);
                for (int j = 0; j < 2 * FftField.N; j++)                                 // and the breaking block it wrote
                    for (int i = 3 * FftField.N; i < 4 * FftField.N; i++)
                        for (int q = 0; q < 4; q++) { int id = 4 * (j * FftField.TexW + i) + q; F.Half[id] = ToHalf(F.Tex[id]); }
                FillLean(F);                                                             // precompute LEAN slope moments off the render thread
                F.Milliseconds = (Stopwatch.GetTimestamp() - clock) * 1000.0 / Stopwatch.Frequency;
                return F;
            }

            /// <summary>One cascade at time t into F's texture; returns the variance of its height.</summary>
            double Cascade(FftField F, int c, Spectrum S, Spectrum O, double f, double t, Buf B)
            {
                int N = FftField.N;
                F.L[c] = (float)L[c];
                double lo, hi; Band(L, c, out lo, out hi); F.LambdaMin[c] = (float)(TwoPi / hi);
                double lam = Choppy;
                double[] hRe = B.HRe, hIm = B.HIm;
                // h~(k, t) = h0(k) e^{iwt} + conj(h0(-k)) e^{-iwt}  (cells outside the band: none)
                for (int j = 0; j < N; j++)
                {
                    int jm = j == 0 ? 0 : N - j;
                    for (int i = 0; i < N; i++)
                    {
                        int id = i + N * j, im = (i == 0 ? 0 : N - i) + N * jm;
                        double aR = S.Re[id], aI = S.Im[id], bR = S.Re[im], bI = S.Im[im];
                        if (O != null && f < 1) { aR = f * aR + (1 - f) * O.Re[id]; aI = f * aI + (1 - f) * O.Im[id]; bR = f * bR + (1 - f) * O.Re[im]; bI = f * bI + (1 - f) * O.Im[im]; }
                        if (aR == 0 && aI == 0 && bR == 0 && bI == 0) { hRe[id] = 0; hIm[id] = 0; continue; }
                        // H1: Ifft2 sums e^{+ik.x}, so e^{-iwt} yields cos(k.x - wt), propagating downwind (+k // WindAngle).
                        double ph = -S.W[id] * t, cs = Math.Cos(ph), sn = Math.Sin(ph);
                        hRe[id] = aR * cs - aI * sn + bR * cs - bI * sn;
                        hIm[id] = aR * sn + aI * cs - (bR * sn + bI * cs);
                    }
                }
                // the eight real fields in four complex transforms (each field's spectrum is Hermitian: A + iB comes back as a + ib)
                double[] r0 = B.Re[0], i0 = B.Im[0], r1 = B.Re[1], i1 = B.Im[1], r2 = B.Re[2], i2 = B.Im[2], r3 = B.Re[3], i3 = B.Im[3];
                for (int id = 0; id < N * N; id++)
                {
                    double hr = hRe[id], hi2 = hIm[id];
                    if (hr == 0 && hi2 == 0) { r0[id] = i0[id] = r1[id] = i1[id] = r2[id] = i2[id] = r3[id] = i3[id] = 0; continue; }
                    double kx = S.Kx[id], ky = S.Ky[id], k = Math.Sqrt(kx * kx + ky * ky);
                    double ux = kx / k, uy = ky / k;
                    // D~ = i lam k^ h~ ; S~ = i k h~ ; J~xx = d Dx/dx = i kx D~x = -lam kx^2/k h~ ...
                    double dxR = -lam * ux * hi2, dxI = lam * ux * hr, dyR = -lam * uy * hi2, dyI = lam * uy * hr;
                    double sxR = -kx * hi2, sxI = kx * hr, syR = -ky * hi2, syI = ky * hr;
                    double cxx = -lam * kx * ux, cyy = -lam * ky * uy, cxy = -lam * kx * uy;
                    double jxxR = cxx * hr, jxxI = cxx * hi2, jyyR = cyy * hr, jyyI = cyy * hi2, jxyR = cxy * hr, jxyI = cxy * hi2;
                    // pair 0: h + i Dx ; 1: Dy + i Jxy ; 2: Sx + i Sy ; 3: Jxx + i Jyy   (A + iB: re = Ar - Bi, im = Ai + Br)
                    r0[id] = hr - dxI; i0[id] = hi2 + dxR;
                    r1[id] = dyR - jxyI; i1[id] = dyI + jxyR;
                    r2[id] = sxR - syI; i2[id] = sxI + syR;
                    r3[id] = jxxR - jyyI; i3[id] = jxxI + jyyR;
                }
                for (int q = 0; q < 4; q++) Ifft2(B.Re[q], B.Im[q], N);
                double var = 0;
                for (int j = 0; j < N; j++)
                    for (int i = 0; i < N; i++)
                    {
                        int id = i + N * j;
                        int a = F.Index(c, 0, i, j), b = F.Index(c, 1, i, j);
                        F.Tex[a] = (float)i0[id]; F.Tex[a + 1] = (float)r1[id]; F.Tex[a + 2] = (float)r0[id]; F.Tex[a + 3] = (float)i1[id];
                        F.Tex[b] = (float)r2[id]; F.Tex[b + 1] = (float)i2[id]; F.Tex[b + 2] = (float)r3[id]; F.Tex[b + 3] = (float)i3[id];
                        var += r0[id] * r0[id];
                    }
                return var / (N * N);
            }

            /// <summary>Which of cascade 0's rest points are on a breaking crest now (the combined Jacobian of cascades 0 and 1 under
            /// the threshold that makes the breaking share Monahan's active whitecap fraction), their episodes and their foam.</summary>
            double _breakF = 1; bool _jbBlend;

            void Breaking(FftField F, WaveSet now, double t)
            {
                int N = FftField.N; double s0 = L[0] / N;
                double minJ = double.MaxValue;
                for (int j = 0; j < N; j++)
                    for (int i = 0; i < N; i++)
                    {
                        double jxx, jxy, jyy, dx, dy, h, sx, sy;
                        Sample(F, i * s0, j * s0, 1, 1, 0, out h, out dx, out dy, out sx, out sy, out jxx, out jxy, out jyy);
                        double J = (1 + jxx) * (1 + jyy) - jxy * jxy;
                        _j[i + N * j] = J; if (J < minJ) minJ = J;
                    }
                F.MinJ = (float)minJ;
                double share = HopelessWorlds.StormSea.ActiveShare * HopelessWorlds.StormSea.Whitecap(now.U10);
                // the threshold: the J quantile at that share, found once a spectrum (its distribution does not change with time)
                var key = _curSlot.Key;
                // 2026-12-26: while the wind changes the sea is a blend of two spectra. Found once at the blend's first frame, the limit was
                // the OLD sea's: a rising wind then broke on nearly every crest and the whole surface went white. Found again until it settles.
                bool blending = _breakF < 1;
                if (!_jbSet || blending || _jbBlend || !_jbKey.Equals(key))
                {
                    var sorted = _sorted; Array.Copy(_j, sorted, _j.Length); Array.Sort(sorted);
                    int q = (int)Math.Floor(share * sorted.Length);
                    // under one cell's worth, the sharpest crest of the tile is not a breaker: put the limit past it by the share that is missing
                    double cells = share * sorted.Length;
                    _jb = share <= 0 ? double.NegativeInfinity : cells >= 1 ? sorted[Math.Max(0, Math.Min(sorted.Length - 1, q))] : sorted[0] - 0.10 * (1 - cells);
                    _jbBlend = blending;
                    _jbKey = key; _jbSet = true;
                }
                F.BreakJ = (float)(double.IsNegativeInfinity(_jb) ? -1e9 : _jb);
                double dt = double.IsNaN(_lastTime) ? 0 : Math.Max(0, t - _lastTime);
                // the crest moves through these rest points and leaves the foam behind it. That trail is the streak.
                // the 3 % drift is only the surface current, the same shear StormSea puts on its noise.
                double metres = FoamDrift * now.U10 * dt;
                double ox = Math.Cos(now.WindAngle) * metres / s0, oy = Math.Sin(now.WindAngle) * metres / s0;
                System.Array.Copy(_foam, _foamOld, _foam.Length);
                int breaking = 0;
                for (int j = 0; j < N; j++)
                    for (int i = 0; i < N; i++)
                    {
                        int id = i + N * j;
                        double ramp = BreakAmount(_j[id], _jb);
                        double cover = FoamPatch(_foamOld, N, i, j);
                        double tau = TauWhitecap * (0.5 + 1.5 * cover);
                        double foam = FoamAt(_foamOld, N, i - ox, j - oy) * Math.Exp(-dt / tau);
                        if (ramp > 0)
                        {
                            if (ramp > 0.5) breaking++;
                            if (t - _tEnd[id] > EpisodeGap) _tStart[id] = t;
                            _tEnd[id] = t;
                            int a = F.Index(0, 0, i, j);
                            _dxb[id] = F.Tex[a]; _dyb[id] = F.Tex[a + 1]; _hb[id] = F.Tex[a + 2];
                            foam = foam + (1 - foam) * ramp * (1 - Math.Exp(-dt / TauGrow));
                        }
                        _foam[id] = (float)foam;
                    }
                Crest(_foam, _foamOld, _dxb, _dyb, _j, _jb, N);
                SmoothFoam3(_foam, _foamScratch, N);
                for (int j = 0; j < N; j++)
                    for (int i = 0; i < N; i++)
                    {
                        int id = i + N * j;
                        float foam = _foam[id];
                        int p = F.Index(3, 0, i, j), d = F.Index(3, 1, i, j);
                        F.Tex[p] = (float)Math.Min(1e4, t - _tStart[id]); F.Tex[p + 1] = (float)Math.Min(1e4, t - _tEnd[id]); F.Tex[p + 2] = _hb[id]; F.Tex[p + 3] = (float)foam;
                        F.Tex[d] = _dxb[id]; F.Tex[d + 1] = _dyb[id]; F.Tex[d + 2] = 0; F.Tex[d + 3] = 0;
                    }
                F.BreakShare = breaking / (float)(N * N);
                _lastTime = t;
            }

            static void Crest(float[] foam, float[] src, float[] dx, float[] dy, double[] jac, double jb, int n)
            {
                System.Array.Copy(foam, src, foam.Length);
                for (int j = 0; j < n; j++)
                    for (int i = 0; i < n; i++)
                    {
                        int id = i + n * j;
                        if (jac[id] >= jb) continue;
                        double vx = dx[id], vy = dy[id], len = Math.Sqrt(vx * vx + vy * vy);
                        if (len < 1e-3) continue;
                        double tx = -vy / len, ty = vx / len;
                        float side = Math.Max(FoamAt(src, n, i + tx, j + ty), FoamAt(src, n, i - tx, j - ty));
                        if (side > foam[id]) foam[id] = side * 0.65f;
                    }
            }

            static float FoamPatch(float[] src, int n, int i, int j)
            {
                float s = 0;
                for (int dj = -2; dj <= 2; dj++)
                    for (int di = -2; di <= 2; di++)
                    {
                        int ii = i + di; if (ii < 0) ii += n; else if (ii >= n) ii -= n;
                        int jj = j + dj; if (jj < 0) jj += n; else if (jj >= n) jj -= n;
                        s += src[ii + n * jj];
                    }
                return s * (1f / 25f);
            }

            static float FoamAt(float[] src, int n, double x, double y)
            {
                x = x % n; if (x < 0) x += n;
                y = y % n; if (y < 0) y += n;
                int i0 = (int)x, j0 = (int)y;
                double tx = x - i0, ty = y - j0;
                int i1 = (i0 + 1) % n, j1 = (j0 + 1) % n;
                float a = src[i0 + n * j0], b = src[i1 + n * j0], c = src[i0 + n * j1], d = src[i1 + n * j1];
                return (float)((a * (1 - tx) + b * tx) * (1 - ty) + (c * (1 - tx) + d * tx) * ty);
            }
        }

        /// <summary>Smooth 0..1 ramp across the breaking Jacobian threshold (no isolated 1-texel spikes).</summary>
        internal static double BreakAmount(double J, double jb)
        {
            double lo = jb - 0.06;
            if (double.IsNegativeInfinity(jb) || J >= jb) return 0;
            if (J <= lo) return 1;
            double t = (jb - J) / 0.06;
            return t * t * (3 - 2 * t);
        }

        /// <summary>Separable 3-tap [0.25, 0.5, 0.25] wrap blur. scratch is caller-owned; 0 allocs.</summary>
        internal static void SmoothFoam3(float[] foam, float[] scratch, int n)
        {
            if (foam == null || scratch == null || n <= 0) return;
            for (int j = 0; j < n; j++)
                for (int i = 0; i < n; i++)
                {
                    int im = i == 0 ? n - 1 : i - 1, ip = i + 1 == n ? 0 : i + 1;
                    scratch[i + n * j] = 0.25f * foam[im + n * j] + 0.5f * foam[i + n * j] + 0.25f * foam[ip + n * j];
                }
            for (int j = 0; j < n; j++)
                for (int i = 0; i < n; i++)
                {
                    int jm = j == 0 ? n - 1 : j - 1, jp = j + 1 == n ? 0 : j + 1;
                    foam[i + n * j] = 0.25f * scratch[i + n * jm] + 0.5f * scratch[i + n * j] + 0.25f * scratch[i + n * jp];
                }
        }

        // ------------------------------------------------------------------ sampling (the shader's HW_FftAt, number for number)
        /// <summary>Cascade c's 8 fields at rest point (x, y) m of the lake plane, bilinear on its periodic grid, from the half floats
        /// the GPU has.</summary>
        internal static void Fetch(FftField F, int c, double x, double y, double[] o8)
        {
            int N = FftField.N; double Lc = F.L[c];
            double u = x / Lc; u -= Math.Floor(u); double v = y / Lc; v -= Math.Floor(v);
            double fx = u * N, fy = v * N;
            int ix = (int)Math.Floor(fx), iy = (int)Math.Floor(fy);
            double tx = fx - ix, ty = fy - iy;
            if (ix >= N) ix -= N; if (iy >= N) iy -= N;
            int ix1 = ix + 1 == N ? 0 : ix + 1, iy1 = iy + 1 == N ? 0 : iy + 1;
            var H = F.Half; var T = HalfTable;
            for (int r = 0; r < 2; r++)
            {
                int a = F.Index(c, r, ix, iy), b = F.Index(c, r, ix1, iy), cc = F.Index(c, r, ix, iy1), d = F.Index(c, r, ix1, iy1);
                for (int q = 0; q < 4; q++)
                    o8[4 * r + q] = (T[H[a + q]] * (1 - tx) + T[H[b + q]] * tx) * (1 - ty) + (T[H[cc + q]] * (1 - tx) + T[H[d + q]] * tx) * ty;
            }
        }

        // ---- 2026-10-23 THE LEVEL OF DETAIL's slope moments (GpuShader HW_FftLean; Bruneton, Neyret & Holzschuch 2010): for the pair's
        // fields s (0 older, 1 newer) and cascades c, slice (s * 3 + c) * 2 + k, N x N, R16G16B16A16_FLOAT, one slice under the other
        // (rows slice * N .. slice * N + N - 1): k 0 (sx, sy, sx^2, sy^2), k 1 (sx sy, cascade 0's foam, the crest score, 0): the score is how hard
        // the surface is pinched together here, -(Jxx + Jyy) over the whole sea's standard deviation of it, so the cascades' scores add to one
        // unit-variance field and a fixed level of it is a fixed share of the sea, at every wind. From the halves the GPU
        // gets (the field as drawn); the squares made before the box filter that the mips are, so a mip's E[s^2] - E[s]^2 is the
        // variance under it.
        internal const int LeanSlices = 12;

        /// <summary>The crest score's weight on each cascade: the shortest waves are the steepest and would scatter the caps into specks. CHOSEN.</summary>
        internal static readonly float[] CrestWeight = { 0.50f, 1.0f, 0.0f };
        /// <summary>1 / the standard deviation of the weighted Jxx + Jyy over the three cascades (independent, so their variances add); 0 for a flat sea.</summary>
        internal static float CrestInv(FftField F)
        {
            int N = FftField.N; var T = HalfTable; var H = F.Half; double v = 0;
            for (int c = 0; c < FftField.Cascades; c++)
            {
                double s = 0, s2 = 0;
                for (int j = 0; j < N; j++)
                    for (int i = 0; i < N; i++) { int b = F.Index(c, 1, i, j); double d = T[H[b + 2]] + T[H[b + 3]]; s += d; s2 += d * d; }
                s /= N * N; v += CrestWeight[c] * CrestWeight[c] * Math.Max(0, s2 / (N * N) - s * s);
            }
            return v > 1e-10 ? (float)(1.0 / Math.Sqrt(v)) : 0f;
        }

        /// <summary>Precomputes the 6 LEAN slope-moment slices for one FftField on the worker thread (reuses sx, sy, foam halves directly).</summary>
        internal static void FillLean(FftField F)
        {
            int N = FftField.N; var T = HalfTable; var H = F.Half; var dst = F.LeanHalf;
            float inv = CrestInv(F);
            System.Threading.Tasks.Parallel.For(0, FftField.Cascades, c =>
            {
                int k0 = c * 2;
                for (int j = 0; j < N; j++)
                    for (int i = 0; i < N; i++)
                    {
                        int b = F.Index(c, 1, i, j);
                        ushort hsx = H[b], hsy = H[b + 1];
                        float sx = T[hsx], sy = T[hsy];
                        ushort hfoam = c == 0 ? H[F.Index(3, 0, i, j) + 3] : (ushort)0;
                        int o0 = 4 * ((k0 * N + j) * N + i), o1 = 4 * (((k0 + 1) * N + j) * N + i);
                        dst[o0] = hsx; dst[o0 + 1] = hsy; dst[o0 + 2] = ToHalf(sx * sx); dst[o0 + 3] = ToHalf(sy * sy);
                        dst[o1] = ToHalf(sx * sy); dst[o1 + 1] = hfoam; dst[o1 + 2] = ToHalf(-inv * CrestWeight[c] * (T[H[b + 2]] + T[H[b + 3]])); dst[o1 + 3] = 0;
                    }
            });
            F.HasLean = true;
        }

        internal static void Lean(FftField older, FftField cur, ushort[] dst)
        {
            var f0 = older ?? cur;
            if (f0.HasLean && cur.HasLean)
            {
                int bytes = f0.LeanHalf.Length * 2;
                Buffer.BlockCopy(f0.LeanHalf, 0, dst, 0, bytes);
                Buffer.BlockCopy(cur.LeanHalf, 0, dst, bytes, bytes);
                return;
            }
            int N = FftField.N; var T = HalfTable;
            for (int s = 0; s < 2; s++)
            {
                var F = s == 0 ? f0 : cur;
                var H = F.Half; float inv = CrestInv(F);
                for (int c = 0; c < FftField.Cascades; c++)
                {
                    int k0 = (s * 3 + c) * 2;
                    for (int j = 0; j < N; j++)
                        for (int i = 0; i < N; i++)
                        {
                            int b = F.Index(c, 1, i, j);
                            ushort hsx = H[b], hsy = H[b + 1];
                            float sx = T[hsx], sy = T[hsy];
                            ushort hfoam = c == 0 ? H[F.Index(3, 0, i, j) + 3] : (ushort)0;
                            int o0 = 4 * ((k0 * N + j) * N + i), o1 = 4 * (((k0 + 1) * N + j) * N + i);
                            dst[o0] = hsx; dst[o0 + 1] = hsy; dst[o0 + 2] = ToHalf(sx * sx); dst[o0 + 3] = ToHalf(sy * sy);
                            dst[o1] = ToHalf(sx * sy); dst[o1 + 1] = hfoam; dst[o1 + 2] = ToHalf(-inv * CrestWeight[c] * (T[H[b + 2]] + T[H[b + 3]])); dst[o1 + 3] = 0;
                        }
                }
            }
        }

        // ---- half floats (IEEE 754 binary16, round to nearest even), as the GPU reads R16G16B16A16_FLOAT
        internal static readonly float[] HalfTable = MakeHalfTable();
        static float[] MakeHalfTable()
        {
            var t = new float[65536];
            for (int h = 0; h < 65536; h++)
            {
                int sgn = (h >> 15) & 1, e = (h >> 10) & 31, m = h & 1023;
                double v = e == 0 ? m * Math.Pow(2, -24) : e == 31 ? (m == 0 ? double.PositiveInfinity : double.NaN) : (1 + m / 1024.0) * Math.Pow(2, e - 15);
                t[h] = (float)(sgn != 0 ? -v : v);
            }
            return t;
        }
        internal static ushort ToHalf(float f)
        {
            var bits = new FloatBits { F = f }; uint x = bits.U;
            uint sign = (x >> 16) & 0x8000u; int e = (int)((x >> 23) & 0xff) - 127 + 15; uint m = x & 0x7fffffu;
            if (e >= 31) return (ushort)(sign | 0x7bffu);                  // clamp to the largest finite half
            if (e <= 0)
            {
                if (e < -10) return (ushort)sign;
                m |= 0x800000u; int shift = 14 - e;
                uint hm = m >> shift, rem = m & ((1u << shift) - 1), halfway = 1u << (shift - 1);
                if (rem > halfway || (rem == halfway && (hm & 1) != 0)) hm++;
                return (ushort)(sign | hm);
            }
            uint h = sign | ((uint)e << 10) | (m >> 13);
            uint r = m & 0x1fffu;
            if (r > 0x1000u || (r == 0x1000u && (h & 1) != 0)) h++;     // (a carry into the exponent is still right)
            return (ushort)h;
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Explicit)]
        struct FloatBits { [System.Runtime.InteropServices.FieldOffset(0)] internal float F; [System.Runtime.InteropServices.FieldOffset(0)] internal uint U; }

        /// <summary>The two latest seas: the water at time t is the one between them (or a little past the newer).</summary>
        internal sealed class Pair
        {
            internal FftField Prev, Cur;
            internal long StampA, StampB;
            internal double Frac(double t)
            {
                if (Prev == null || Cur.Time <= Prev.Time) return 1;
                return Math.Max(0, Math.Min(2, (t - Prev.Time) / (Cur.Time - Prev.Time)));
            }
        }

        [ThreadStatic] static double[] _p8;
        /// <summary>Sample at time t: the pair blended (the GPU's HW_FftAt).</summary>
        internal static void Sample(Pair P, double t, double x, double y, double w0, double w1, double w2,
            out double h, out double dx, out double dy, out double sx, out double sy, out double jxx, out double jxy, out double jyy)
        {
            SampleFrac(P, P.Frac(t), x, y, w0, w1, w2, out h, out dx, out dy, out sx, out sy, out jxx, out jxy, out jyy);
        }

        /// <summary>Sample at an explicit place a between the pair's fields (0 older, 1 newer): what the GPU's presentation clock draws (GpuData.FracFor).</summary>
        internal static void SampleFrac(Pair P, double a, double x, double y, double w0, double w1, double w2,
            out double h, out double dx, out double dy, out double sx, out double sy, out double jxx, out double jxy, out double jyy)
        {
            if (_p8 == null) _p8 = new double[8];
            if (_o8 == null) _o8 = new double[8];
            h = dx = dy = sx = sy = jxx = jxy = jyy = 0;
            for (int c = 0; c < FftField.Cascades; c++)
            {
                double w = c == 0 ? w0 : c == 1 ? w1 : w2;
                if (w <= 0) continue;
                Fetch(P.Cur, c, x, y, _o8);
                if (P.Prev != null && a != 1) { Fetch(P.Prev, c, x, y, _p8); for (int q = 0; q < 8; q++) _o8[q] = _p8[q] + (_o8[q] - _p8[q]) * a; }
                dx += w * _o8[0]; dy += w * _o8[1]; h += w * _o8[2]; jxy += w * _o8[3];
                sx += w * _o8[4]; sy += w * _o8[5]; jxx += w * _o8[6]; jyy += w * _o8[7];
            }
        }

        [ThreadStatic] static double[] _o8;

        /// <summary>The sea at rest point (x, y): height, displacement, slope (over the rest plane) and the displacement's derivatives,
        /// cascades weighted w0, w1, w2.</summary>
        internal static void Sample(FftField F, double x, double y, double w0, double w1, double w2,
            out double h, out double dx, out double dy, out double sx, out double sy, out double jxx, out double jxy, out double jyy)
        {
            if (_o8 == null) _o8 = new double[8];
            h = dx = dy = sx = sy = jxx = jxy = jyy = 0;
            for (int c = 0; c < FftField.Cascades; c++)
            {
                double w = c == 0 ? w0 : c == 1 ? w1 : w2;
                if (w <= 0) continue;
                Fetch(F, c, x, y, _o8);
                dx += w * _o8[0]; dy += w * _o8[1]; h += w * _o8[2]; jxy += w * _o8[3];
                sx += w * _o8[4]; sy += w * _o8[5]; jxx += w * _o8[6]; jyy += w * _o8[7];
            }
        }

        // 2026-10-25 THE SHORE ON THE FOURIER SEA (Hopeless Tides 0.9.0, FftCorner.scale; owner: "We have used a layered fft on top of column
        // water in our current minecraft implementation of this. could that be applied to space engineers?"). The field is the open sea;
        // at a water depth d it is scaled by
        //   - the shoaling at its peak: Ks = (tanh kh (1 + 2 kh / sinh 2 kh))^-1/2 (energy flux conserved: Ks^2 = cg0 / cg), kh from the
        //     deep-water k0 h by Eckart's kh = k0h / sqrt(tanh k0h), at most 1.8 (Tides' cap), and
        //   - the depth-limited breaking cap a Hs <= Gamma d (Thornton & Guza 1983, Hs = 0.6 h; Hopeless Hydro's Surf uses the same),
        // so the sea grows a little over the shelf and dies at the waterline instead of running full height into the last metre.
        // The GPU's HW_FftShoreScale is this, number for number. d 0: nothing (the waterline, dry); d under 0: not known (the open sea's).
        internal const double ShoreGamma = 0.6, ShoreKsMax = 1.8;
        internal static double ShoreScale(double d, double hs, double peakLambda)
        {
            if (peakLambda <= 0 || d < 0) return 1;
            if (d == 0) return 0;
            double k0h = 2 * Math.PI / peakLambda * d, ks = 1;
            if (k0h < 6)
            {
                double kh = k0h / Math.Sqrt(Math.Tanh(k0h));
                double n2 = Math.Tanh(kh) * (1 + 2 * kh / Math.Sinh(2 * kh));
                ks = Math.Min(ShoreKsMax, 1 / Math.Sqrt(n2));
            }
            return Math.Min(ks, ShoreGamma * d / Math.Max(hs, 1e-3));
        }
        internal static double ShoreScale(FftField F, double d) { return F == null ? 1 : ShoreScale(d, 4 * F.Rms, F.PeakLambda); }

        /// <summary>The weight a mesh of this cell gives cascade c (WaveSet.Fade on its shortest wave; cell 0: every one).</summary>
        internal static double Weight(FftField F, int c, double cell) { return cell > 0 ? WaveSet.Fade(F.LambdaMin[c] / cell) : 1.0; }

        // ------------------------------------------------------------------ the transform
        [ThreadStatic] static double[] _cr, _ci, _tr, _ti, _twR, _twI; [ThreadStatic] static int[] _rev;

        /// <summary>In-place 2D inverse DFT (no 1/N): out[x] = sum_k in[k] e^{+2 pi i k x / N}. Rows, a transpose, rows, a transpose
        /// (every pass runs along memory).</summary>
        internal static void Ifft2(double[] re, double[] im, int N)
        {
            Prepare(N);
            for (int r = 0; r < N; r++) Fft1(re, im, r * N, N);
            Transpose(re, im, N);
            for (int r = 0; r < N; r++) Fft1(re, im, r * N, N);
            Transpose(re, im, N);
        }

        static void Transpose(double[] re, double[] im, int N)
        {
            for (int j = 0; j < N; j++)
                for (int i = j + 1; i < N; i++)
                {
                    int a = i + N * j, b = j + N * i;
                    double t = re[a]; re[a] = re[b]; re[b] = t;
                    t = im[a]; im[a] = im[b]; im[b] = t;
                }
        }

        static void Prepare(int N)
        {
            if (_rev != null && _rev.Length == N) return;
            _rev = new int[N]; _cr = new double[N]; _ci = new double[N];
            int bits = 0; while ((1 << bits) < N) bits++;
            for (int i = 0; i < N; i++) { int r = 0; for (int b = 0; b < bits; b++) if ((i & (1 << b)) != 0) r |= 1 << (bits - 1 - b); _rev[i] = r; }
            // every stage's twiddles one after another (stage len: len/2 of them), so the inner loop reads them in order
            _twR = new double[N]; _twI = new double[N];
            int o = 0;
            for (int len = 2; len <= N; len <<= 1)
                for (int k = 0; k < len / 2; k++) { _twR[o] = Math.Cos(TwoPi * k / len); _twI[o] = Math.Sin(TwoPi * k / len); o++; }
        }

        static void Fft1(double[] re, double[] im, int start, int N)
        {
            double[] cr = _cr, ci = _ci, twR = _twR, twI = _twI; int[] rev = _rev;
            for (int i = 0; i < N; i++) { int s = start + rev[i]; cr[i] = re[s]; ci[i] = im[s]; }
            int o = 0;
            for (int len = 2; len <= N; len <<= 1)
            {
                int half = len >> 1;
                for (int i = 0; i < N; i += len)
                    for (int k = 0; k < half; k++)
                    {
                        double wr = twR[o + k], wi = twI[o + k];
                        int a = i + k, b = a + half;
                        double br = cr[b], bi = ci[b];
                        double ur = br * wr - bi * wi, ui = br * wi + bi * wr;
                        double ar = cr[a], ai = ci[a];
                        cr[b] = ar - ur; ci[b] = ai - ui;
                        cr[a] = ar + ur; ci[a] = ai + ui;
                    }
                o += half;
            }
            Array.Copy(cr, 0, re, start, N); Array.Copy(ci, 0, im, start, N);
        }
    }
}
