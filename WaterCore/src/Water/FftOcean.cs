// Tessendorf ocean on three regular grids. Game-free.
//
// A Gerstner sea with thousands of waves is an inverse discrete Fourier transform when the sample
// points and the wave-vectors sit on regular grids (Tessendorf, "Simulating Ocean Water").
// Dispersion of gravity waves: ω² = g k tanh(k h). The frequency-domain height is
//     h(k,t) = h0(k) exp(iωt) + conj(h0(-k)) exp(-iωt)
// with h0 = (ξr + i ξi) / sqrt(2) * sqrt(P). Horizontal displacement is -i (k/|k|) h, and a
// slope is i kx h, so both are further transforms rather than finite differences.
//
// Three cascades split the spectrum so a wavenumber is owned by one grid. The long cascade
// and, near the camera, the middle one are written into the mesh and the swimmer. The shortest
// is a shading slope and whitecap, sampled per pixel. Lengths 96, 32 and 6 keep the tiles
// from landing on the same crest. The long band is 16–80 m so the peak sits on the mesh.
//
// The spectrum is JONSWAP, not Phillips. Phillips spreads energy across every wavelength, which
// reads as a flat shimmer. JONSWAP piles it on one wind-sea peak (Raphael Basso, sample 158,
// the Vulkan video; Hasselmann's peak frequency). Height is still scaled to a target afterwards,
// so the formula chooses the shape and the target chooses how tall the sea is.
using System;

namespace HopelessWater
{
    internal sealed class FftSnapshot
    {
        internal object Owner;
        internal int Serial;
        internal int N0, N1;
        internal float L0, L1, L2;
        internal float[] Height, Height1, Dx, Dy, Sx, Sy;
        internal float[] HeightS, DxS, DyS, SxS, SyS;
        internal float[] Slope1, Slope2;
        internal float Rms0, Rms1, Rms2, MinJ;
        internal double Milliseconds;
    }

    internal static class FftOcean
    {
        internal const int N0 = 64;
        internal const int N1 = 256;
        internal const float L0 = 96f;
        internal const float L1 = 32f;
        internal const float L2 = 6f;
        const float Chop = 1.35f;
        const float TwoPi = 6.28318530718f;

        internal static FftSnapshot Build(object owner, int serial, float u10, float gravity, float windX, float windY, float depth, int seed, double time, FftSnapshot reuse = null)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            float wind = (float)Math.Sqrt(windX * windX + windY * windY);
            if (wind < 1e-4f) { windX = 1f; windY = 0f; wind = 1f; }
            windX /= wind; windY /= wind;
            if (u10 < 0.3f) u10 = 0.3f;
            if (gravity < 0.5f) gravity = 9.81f;
            if (depth < 2f) depth = 20f;
            // The reference sea is a developed wind sea, about 7.5 m/s. A lighter game wind still
            // uses that shape, or the peak collapses to a few metres and the screen looks empty.
            // Stronger wind is allowed to grow past it. Height is kept near a metre, not scaled
            // into hills: the demo reads as many crests, and a tall swell looks slow.
            float sea = u10 < 7.5f ? 7.5f : u10;
            // The game's heavy thunderstorm is only 3.28 * 1.75 ≈ 6 m/s. The 7.5 floor
            // then drew every weather as the same 0.32 m sea. Shape stays developed.
            // Height follows the weather multiplier. The offline sea (u10 >= 6.5) stays
            // the reference. A storm puts the extra height in the 16–40 m band, which
            // the near grid can sample, not in a slower 80 m hill.
            float gust = u10 / 3.28f;
            if (gust < 0.35f) gust = 0.35f;
            bool reference = u10 >= 6.5f;
            float longMul = reference ? 1f : (float)Math.Sqrt(gust);
            float shortMul = reference ? 1f : gust * gust;
            var snap = reuse != null && reuse.Height != null && reuse.Height.Length == N0 * N0 && reuse.Slope1 != null && reuse.Slope1.Length == N1 * N1 * 4 ? reuse : new FftSnapshot();
            snap.Owner = owner;
            snap.Serial = serial;
            snap.N0 = N0; snap.N1 = N1;
            snap.L0 = L0; snap.L1 = L1; snap.L2 = L2;
            if (snap.Height == null) snap.Height = new float[N0 * N0];
            if (snap.Dx == null) snap.Dx = new float[N0 * N0];
            if (snap.Dy == null) snap.Dy = new float[N0 * N0];
            if (snap.Sx == null) snap.Sx = new float[N0 * N0];
            if (snap.Sy == null) snap.Sy = new float[N0 * N0];
            if (snap.Height1 == null) snap.Height1 = new float[N1 * N1];
            if (snap.Slope1 == null) snap.Slope1 = new float[N1 * N1 * 4];
            if (snap.Slope2 == null) snap.Slope2 = new float[N1 * N1 * 4];
            int nLong = N0 * N0;
            if (snap.HeightS == null || snap.HeightS.Length != nLong) snap.HeightS = new float[nLong];
            if (snap.DxS == null || snap.DxS.Length != nLong) snap.DxS = new float[nLong];
            if (snap.DyS == null || snap.DyS.Length != nLong) snap.DyS = new float[nLong];
            if (snap.SxS == null || snap.SxS.Length != nLong) snap.SxS = new float[nLong];
            if (snap.SyS == null || snap.SyS.Length != nLong) snap.SyS = new float[nLong];
            // Two mesh bands of one spectrum. A cell can carry a wave only while the
            // wavelength is longer than the cell (Bruneton, Nmin 1, Nmax 2.5). The
            // 16–40 m band is what turned a coarse row into a terrace.
            CascadeHeight(snap.Height, snap.Dx, snap.Dy, snap.Sx, snap.Sy, N0, L0, 40f, 80f, sea, gravity, depth, windX, windY, seed, time, 4f, 0);
            CascadeHeight(snap.HeightS, snap.DxS, snap.DyS, snap.SxS, snap.SyS, N0, L0, 16f, 40f, sea, gravity, depth, windX, windY, seed ^ 0x5a1, time, 4f, 3);
            float rmsL = Rms(snap.Height);
            float rmsS = Rms(snap.HeightS);
            float gainL = rmsL > 1e-8f ? 0.20f * longMul / rmsL : 0f;
            float gainS = rmsS > 1e-8f ? 0.24f * shortMul / rmsS : 0f;
            Scale(snap.Height, gainL); Scale(snap.Dx, gainL); Scale(snap.Dy, gainL); Scale(snap.Sx, gainL); Scale(snap.Sy, gainL);
            Scale(snap.HeightS, gainS); Scale(snap.DxS, gainS); Scale(snap.DyS, gainS); Scale(snap.SxS, gainS); Scale(snap.SyS, gainS);
            snap.Rms0 = RmsSum(snap.Height, snap.HeightS);
            float slopeMul = reference ? 1f : Math.Min(gust, 1.5f);
            snap.Rms1 = CascadeSlope(snap.Slope1, snap.Height1, N1, L1, 2.5f, 12f, sea, gravity, depth, windX, windY, seed ^ 0x51f, time, 6f, 0.20f * slopeMul);
            snap.Rms2 = CascadeSlope(snap.Slope2, null, N1, L2, 0.25f, 2.5f, sea, gravity, depth, windX, windY, seed ^ 0x9c1, time, 12f, 0.10f * slopeMul);
            snap.MinJ = MinJacobian(snap, Chop);
            snap.Milliseconds = clock.Elapsed.TotalMilliseconds;
            return snap;
        }

        /// <summary>Height and slope of the long cascade at lake-plane metres, after three steps back along the horizontal displacement.</summary>
        internal static void Sample(FftSnapshot snap, double x, double y, double cell, out double h, out double gx, out double gy)
        {
            h = 0; gx = 0; gy = 0;
            if (snap == null) return;
            // cell <= 0 is the swimmer: both bands, full height. A drawn cell keeps a
            // band only while its shortest wave is longer than the cell.
            double wLong = BandWeight(40.0, cell);
            double wShort = BandWeight(16.0, cell);
            // Two samples per wave is a pyramid. The 16–40 m band stays on the
            // vertex only while the edge is a few metres (the water by the suit).
            // Past that the pixel shader shades it. The 40–80 m band is flat by 10 m.
            if (cell > 2.5)
            {
                double layS = (5.0 - cell) / 2.5;
                if (layS < 0) layS = 0;
                if (layS > 1) layS = 1;
                layS = layS * layS * (3.0 - 2.0 * layS);
                if (layS < wShort) wShort = layS;
            }
            if (cell > 4.0)
            {
                double lay = (10.0 - cell) / 6.0;
                if (lay < 0) lay = 0;
                if (lay > 1) lay = 1;
                lay = lay * lay * (3.0 - 2.0 * lay);
                if (lay < wLong) wLong = lay;
            }
            double px = x, py = y;
            for (int i = 0; i < 3; i++)
            {
                double dx = wLong * Bilinear(snap.Dx, snap.N0, px, py, snap.L0);
                double dy = wLong * Bilinear(snap.Dy, snap.N0, px, py, snap.L0);
                if (snap.DxS != null)
                {
                    dx += wShort * Bilinear(snap.DxS, snap.N0, px, py, snap.L0);
                    dy += wShort * Bilinear(snap.DyS, snap.N0, px, py, snap.L0);
                }
                px = x - dx * Chop;
                py = y - dy * Chop;
            }
            h = wLong * Bilinear(snap.Height, snap.N0, px, py, snap.L0);
            gx = wLong * Bilinear(snap.Sx, snap.N0, px, py, snap.L0);
            gy = wLong * Bilinear(snap.Sy, snap.N0, px, py, snap.L0);
            if (snap.HeightS != null)
            {
                h += wShort * Bilinear(snap.HeightS, snap.N0, px, py, snap.L0);
                gx += wShort * Bilinear(snap.SxS, snap.N0, px, py, snap.L0);
                gy += wShort * Bilinear(snap.SyS, snap.N0, px, py, snap.L0);
            }
            // The middle band is chop of a few metres. A 2 m edge is one triangle
            // per wave. A 0.5 m edge (the near grid) can carry it. Physics (cell = 0)
            // keeps the whole band. The rim of the near grid passes a larger cell
            // so the chop is gone before the coarse sheet.
            if (snap.Height1 != null)
            {
                double wMid = 1;
                if (cell > 0)
                {
                    wMid = BandWeight(2.5, cell);
                    if (cell > 0.55)
                    {
                        double lay = (1.15 - cell) / 0.60;
                        if (lay < 0) lay = 0;
                        if (lay > 1) lay = 1;
                        lay = lay * lay * (3.0 - 2.0 * lay);
                        if (lay < wMid) wMid = lay;
                    }
                }
                if (wMid > 1e-4)
                {
                    h += wMid * Bilinear(snap.Height1, snap.N1, x, y, snap.L1);
                    gx += wMid * BilinearChannel(snap.Slope1, snap.N1, 0, x, y, snap.L1);
                    gy += wMid * BilinearChannel(snap.Slope1, snap.N1, 1, x, y, snap.L1);
                }
            }
        }

        /// <summary>Bruneton's hermite: 0 when λ is shorter than the cell, 1 when λ is at least 2.5 cells.</summary>
        static double BandWeight(double lambdaMin, double cell)
        {
            if (cell <= 0) return 1;
            double x = lambdaMin / cell;
            double t = (x - 1.0) / 1.5;
            if (t <= 0) return 0;
            if (t >= 1) return 1;
            return t * t * (3.0 - 2.0 * t);
        }

        static float CascadeHeight(float[] height, float[] dx, float[] dy, float[] sx, float[] sy, int n, float length, float lambdaMin, float lambdaMax, float u10, float gravity, float depth, float windX, float windY, int seed, double time, float spreadPower, int slot)
        {
            var spec = SpectrumFor(slot, n, length, lambdaMin, lambdaMax, u10, gravity, depth, windX, windY, seed, spreadPower);
            spec.Evolve(time);
            IfftTo(spec.Hre, spec.Him, n, height, null);
            IfftTo(spec.DxRe, spec.DxIm, n, dx, null);
            IfftTo(spec.DyRe, spec.DyIm, n, dy, null);
            IfftTo(spec.SxRe, spec.SxIm, n, sx, null);
            IfftTo(spec.SyRe, spec.SyIm, n, sy, null);
            return 1f;
        }

        static float CascadeSlope(float[] rgba, float[] height, int n, float length, float lambdaMin, float lambdaMax, float u10, float gravity, float depth, float windX, float windY, int seed, double time, float spreadPower, float targetRms)
        {
            var spec = SpectrumFor(height != null ? 1 : 2, n, length, lambdaMin, lambdaMax, u10, gravity, depth, windX, windY, seed, spreadPower);
            spec.Evolve(time);
            var sx = ScratchPair(n, 0);
            var sy = ScratchPair(n, 1);
            IfftTo(spec.SxRe, spec.SxIm, n, sx, null);
            IfftTo(spec.SyRe, spec.SyIm, n, sy, null);
            if (height != null) IfftTo(spec.Hre, spec.Him, n, height, null);
            float[] jxx = null, jyy = null, jxy = null;
            if (height != null)
            {
                jxx = ScratchPair(n, 2); jyy = ScratchPair(n, 3); jxy = ScratchPair(n, 4);
                IfftTo(spec.JxxRe, spec.JxxIm, n, jxx, null);
                IfftTo(spec.JyyRe, spec.JyyIm, n, jyy, null);
                IfftTo(spec.JxyRe, spec.JxyIm, n, jxy, null);
            }
            float rms = 0f;
            for (int i = 0; i < sx.Length; i++) rms += sx[i] * sx[i] + sy[i] * sy[i];
            rms = (float)Math.Sqrt(rms / Math.Max(1, sx.Length));
            float gain = rms > 1e-8f ? targetRms / rms : 0f;
            if (height != null) Scale(height, gain);
            for (int i = 0; i < sx.Length; i++)
            {
                float steep = (float)Math.Sqrt(sx[i] * sx[i] + sy[i] * sy[i]) * gain;
                float foam;
                if (jxx != null)
                {
                    // Fold foam. A flat sea has Jacobian 1. Chop pushes crests under the bias
                    // and the scale matches Basso's (bias 0.38, scale 4), eased so a calm texel stays dark.
                    float j = (1f + Chop * jxx[i] * gain) * (1f + Chop * jyy[i] * gain) - Chop * Chop * jxy[i] * jxy[i] * gain * gain;
                    float raw = (0.38f - j) * 4f;
                    if (raw < 0f) raw = 0f;
                    if (raw > 1f) raw = 1f;
                    foam = raw * raw * (3f - 2f * raw);
                    // A metre-scale sea barely folds under that bias. The crests in the
                    // reference are thin sparkle, so steepness fills what the Jacobian misses.
                    float spark = steep > 0.42f ? (steep - 0.42f) / 0.22f : 0f;
                    if (spark > foam) foam = spark;
                }
                else
                    foam = steep > 0.22f ? (steep - 0.22f) / 0.10f : 0f;
                if (foam > 1f) foam = 1f;
                rgba[i * 4] = sx[i] * gain;
                rgba[i * 4 + 1] = sy[i] * gain;
                rgba[i * 4 + 2] = foam;
                rgba[i * 4 + 3] = 0f;
            }
            return targetRms;
        }

        static float MinJacobian(FftSnapshot snap, float chop)
        {
            float min = 1f;
            for (int i = 0; i < snap.Sx.Length; i++)
            {
                float s = (float)Math.Sqrt(snap.Sx[i] * snap.Sx[i] + snap.Sy[i] * snap.Sy[i]);
                float j = 1f - chop * s;
                if (j < min) min = j;
            }
            return min;
        }

        static float Rms(float[] v)
        {
            double s = 0;
            for (int i = 0; i < v.Length; i++) s += (double)v[i] * v[i];
            return (float)Math.Sqrt(s / Math.Max(1, v.Length));
        }

        static float RmsSum(float[] a, float[] b)
        {
            double s = 0;
            int n = a.Length < b.Length ? a.Length : b.Length;
            for (int i = 0; i < n; i++) { double v = (double)a[i] + b[i]; s += v * v; }
            return (float)Math.Sqrt(s / Math.Max(1, n));
        }

        static void Scale(float[] v, float g) { for (int i = 0; i < v.Length; i++) v[i] *= g; }

        static double BilinearChannel(float[] rgba, int n, int channel, double x, double y, float length)
        {
            double u = x / length; u -= Math.Floor(u);
            double v = y / length; v -= Math.Floor(v);
            double fx = u * n, fy = v * n;
            int ix = (int)Math.Floor(fx); int iy = (int)Math.Floor(fy);
            double tx = fx - ix, ty = fy - iy;
            if (ix >= n) ix = 0; if (ix < 0) ix += n;
            if (iy >= n) iy = 0; if (iy < 0) iy += n;
            int ix1 = ix + 1; if (ix1 >= n) ix1 = 0;
            int iy1 = iy + 1; if (iy1 >= n) iy1 = 0;
            double a = rgba[(ix + n * iy) * 4 + channel];
            double b = rgba[(ix1 + n * iy) * 4 + channel];
            double c = rgba[(ix + n * iy1) * 4 + channel];
            double d = rgba[(ix1 + n * iy1) * 4 + channel];
            return (a * (1 - tx) + b * tx) * (1 - ty) + (c * (1 - tx) + d * tx) * ty;
        }

        internal static double Bilinear(float[] field, int n, double x, double y, float length)
        {
            double u = x / length; u -= Math.Floor(u);
            double v = y / length; v -= Math.Floor(v);
            double fx = u * n, fy = v * n;
            int ix = (int)Math.Floor(fx); int iy = (int)Math.Floor(fy);
            double tx = fx - ix, ty = fy - iy;
            if (ix >= n) ix = 0; if (ix < 0) ix += n;
            if (iy >= n) iy = 0; if (iy < 0) iy += n;
            int ix1 = ix + 1; if (ix1 >= n) ix1 = 0;
            int iy1 = iy + 1; if (iy1 >= n) iy1 = 0;
            double a = field[ix + n * iy], b = field[ix1 + n * iy];
            double c = field[ix + n * iy1], d = field[ix1 + n * iy1];
            return (a * (1 - tx) + b * tx) * (1 - ty) + (c * (1 - tx) + d * tx) * ty;
        }

        /// <summary>One frequency grid. The spatial value is the unnormalized inverse sum, then scaled to a target.</summary>
        sealed class Spectrum
        {
            internal readonly int N;
            internal readonly float[] Hre, Him, DxRe, DxIm, DyRe, DyIm, SxRe, SxIm, SyRe, SyIm, JxxRe, JxxIm, JyyRe, JyyIm, JxyRe, JxyIm;
            readonly float[] _h0Re, _h0Im, _omega, _kx, _ky, _klen;

            internal Spectrum(int n, float length, float lambdaMin, float lambdaMax, float u10, float gravity, float depth, float windX, float windY, int seed, float spreadPower)
            {
                N = n;
                int m = n * n;
                Hre = new float[m]; Him = new float[m];
                DxRe = new float[m]; DxIm = new float[m];
                DyRe = new float[m]; DyIm = new float[m];
                SxRe = new float[m]; SxIm = new float[m];
                SyRe = new float[m]; SyIm = new float[m];
                JxxRe = new float[m]; JxxIm = new float[m];
                JyyRe = new float[m]; JyyIm = new float[m];
                JxyRe = new float[m]; JxyIm = new float[m];
                _h0Re = new float[m]; _h0Im = new float[m];
                _omega = new float[m]; _kx = new float[m]; _ky = new float[m]; _klen = new float[m];
                uint state = (uint)(seed == 0 ? 1 : seed);
                float cell = TwoPi / length;
                float largest = TwoPi / Math.Max(lambdaMax, 1f);
                float smallest = TwoPi / Math.Max(lambdaMin, 0.05f);
                for (int iy = 0; iy < n; iy++)
                {
                    int ny = iy <= n / 2 ? iy : iy - n;
                    for (int ix = 0; ix < n; ix++)
                    {
                        int nx = ix <= n / 2 ? ix : ix - n;
                        int id = ix + n * iy;
                        if ((nx == 0 && ny == 0) || ix == n / 2 || iy == n / 2) continue;
                        float kx = nx * cell, ky = ny * cell;
                        float k = (float)Math.Sqrt(kx * kx + ky * ky);
                        if (k < largest || k > smallest) continue;
                        float align = (kx * windX + ky * windY) / k;
                        // cos² spreading, windward only. The 2/π factor is the usual normalisation;
                        // the later RMS scale absorbs it, and spreadPower is kept so a caller can
                        // still tighten a cascade.
                        float directional = align > 0f ? align * align : 0f;
                        if (spreadPower > 2f) directional = (float)Math.Pow(directional, spreadPower * 0.5f);
                        float fetch = 50000f;
                        float peakW = 22f * (float)Math.Pow(gravity * gravity / Math.Max(u10 * fetch, 1f), 1.0 / 3.0);
                        float alpha = 0.076f * (float)Math.Pow(u10 * u10 / Math.Max(fetch * gravity, 1f), 0.22);
                        float omegaShape = (float)Math.Sqrt(Math.Max(gravity * k, 1e-4f));
                        float sigma = omegaShape <= peakW ? 0.07f : 0.09f;
                        float peakOffset = (omegaShape - peakW) / (sigma * peakW);
                        float spectrumW = alpha * gravity * gravity / (float)Math.Pow(omegaShape, 5.0)
                            * (float)Math.Exp(-1.25 * Math.Pow(peakW / Math.Max(omegaShape, 1e-3f), 4.0))
                            * (float)Math.Pow(1.3, Math.Exp(-0.5 * peakOffset * peakOffset));
                        float spectrumK = spectrumW * directional * (gravity / (2f * omegaShape)) / k;
                        float er, ei; Gauss(ref state, out er, out ei);
                        float amp = er * (float)Math.Sqrt(Math.Max(0f, spectrumK) * 0.5f) * cell;
                        float ampI = ei * (float)Math.Sqrt(Math.Max(0f, spectrumK) * 0.5f) * cell;
                        _h0Re[id] = amp; _h0Im[id] = ampI;
                        _kx[id] = kx; _ky[id] = ky; _klen[id] = k;
                        float th = (float)Math.Tanh(k * depth);
                        _omega[id] = (float)Math.Sqrt(Math.Max(0f, gravity * k * th));
                    }
                }
            }

            internal void Evolve(double time)
            {
                int n = N;
                for (int iy = 0; iy < n; iy++)
                {
                    int jy = iy == 0 ? 0 : n - iy;
                    for (int ix = 0; ix < n; ix++)
                    {
                        int id = ix + n * iy;
                        float k = _klen[id];
                        if (k <= 0f) continue;
                        int jx = ix == 0 ? 0 : n - ix;
                        int jd = jx + n * jy;
                        float w = _omega[id] * (float)time;
                        float wr = (float)Math.Cos(w), wi = (float)Math.Sin(w);
                        float aRe = _h0Re[id], aIm = _h0Im[id];
                        float cRe = _h0Re[jd], cIm = -_h0Im[jd];
                        float re = (aRe * wr - aIm * wi) + (cRe * wr + cIm * wi);
                        float im = (aRe * wi + aIm * wr) + (cIm * wr - cRe * wi);
                        Hre[id] = re; Him[id] = im;
                        float inv = 1f / k;
                        float khx = _kx[id] * inv, khy = _ky[id] * inv;
                        DxRe[id] = khx * im; DxIm[id] = -khx * re;
                        DyRe[id] = khy * im; DyIm[id] = -khy * re;
                        SxRe[id] = -_kx[id] * im; SxIm[id] = _kx[id] * re;
                        SyRe[id] = -_ky[id] * im; SyIm[id] = _ky[id] * re;
                        // Derivatives of horizontal displacement, for the Jacobian.
                        // dDx/dx hat = i kx Dx, dDy/dy hat = i ky Dy, dDx/dy hat = i ky Dx.
                        JxxRe[id] = -_kx[id] * DxIm[id]; JxxIm[id] = _kx[id] * DxRe[id];
                        JyyRe[id] = -_ky[id] * DyIm[id]; JyyIm[id] = _ky[id] * DyRe[id];
                        JxyRe[id] = -_ky[id] * DxIm[id]; JxyIm[id] = _ky[id] * DxRe[id];
                    }
                }
            }
        }

        static void Gauss(ref uint state, out float a, out float b)
        {
            float u = 0f, v = 0f;
            while (u < 1e-6f)
            {
                state = state * 1664525u + 1013904223u;
                u = (state & 0xFFFFFF) / 16777216f;
            }
            state = state * 1664525u + 1013904223u;
            v = (state & 0xFFFFFF) / 16777216f;
            float r = (float)Math.Sqrt(-2.0 * Math.Log(u));
            float th = TwoPi * v;
            a = r * (float)Math.Cos(th);
            b = r * (float)Math.Sin(th);
        }

        // One Fourier thread calls Build. These stay on that thread so a rebuild does not
        // allocate the cascades again. A published snapshot is never one of these buffers.
        static Spectrum _spec0, _spec1, _spec2, _spec3;
        static string _specKey0, _specKey1, _specKey2, _specKey3;
        static float[][] _pairs;
        static float[] _fftRe, _fftIm, _fftRowRe, _fftRowIm;

        static Spectrum SpectrumFor(int slot, int n, float length, float lambdaMin, float lambdaMax, float u10, float gravity, float depth, float windX, float windY, int seed, float spreadPower)
        {
            string key = n + "|" + length.ToString("0.###") + "|" + lambdaMin.ToString("0.###") + "|" + lambdaMax.ToString("0.###") + "|"
                + u10.ToString("0.###") + "|" + gravity.ToString("0.###") + "|" + depth.ToString("0.###") + "|"
                + windX.ToString("0.###") + "|" + windY.ToString("0.###") + "|" + seed + "|" + spreadPower.ToString("0.###");
            Spectrum cur = slot == 0 ? _spec0 : slot == 1 ? _spec1 : slot == 2 ? _spec2 : _spec3;
            string have = slot == 0 ? _specKey0 : slot == 1 ? _specKey1 : slot == 2 ? _specKey2 : _specKey3;
            if (cur == null || have != key)
            {
                cur = new Spectrum(n, length, lambdaMin, lambdaMax, u10, gravity, depth, windX, windY, seed, spreadPower);
                if (slot == 0) { _spec0 = cur; _specKey0 = key; }
                else if (slot == 1) { _spec1 = cur; _specKey1 = key; }
                else if (slot == 2) { _spec2 = cur; _specKey2 = key; }
                else { _spec3 = cur; _specKey3 = key; }
            }
            return cur;
        }

        static float[] ScratchPair(int n, int which)
        {
            if (_pairs == null) _pairs = new float[5][];
            int m = n * n;
            if (_pairs[which] == null || _pairs[which].Length != m) _pairs[which] = new float[m];
            return _pairs[which];
        }

        internal static void IfftTo(float[] reSrc, float[] imSrc, int n, float[] real, float[] imag)
        {
            int m = n * n;
            if (_fftRe == null || _fftRe.Length < m) { _fftRe = new float[m]; _fftIm = new float[m]; }
            if (_fftRowRe == null || _fftRowRe.Length < n) { _fftRowRe = new float[n]; _fftRowIm = new float[n]; }
            Array.Copy(reSrc, _fftRe, m);
            Array.Copy(imSrc, _fftIm, m);
            for (int y = 0; y < n; y++)
            {
                int o = y * n;
                for (int x = 0; x < n; x++) { _fftRowRe[x] = _fftRe[o + x]; _fftRowIm[x] = _fftIm[o + x]; }
                Fft(_fftRowRe, _fftRowIm, n, true);
                for (int x = 0; x < n; x++) { _fftRe[o + x] = _fftRowRe[x]; _fftIm[o + x] = _fftRowIm[x]; }
            }
            for (int x = 0; x < n; x++)
            {
                for (int y = 0; y < n; y++) { _fftRowRe[y] = _fftRe[y * n + x]; _fftRowIm[y] = _fftIm[y * n + x]; }
                Fft(_fftRowRe, _fftRowIm, n, true);
                for (int y = 0; y < n; y++) { _fftRe[y * n + x] = _fftRowRe[y]; _fftIm[y * n + x] = _fftRowIm[y]; }
            }
            for (int i = 0; i < m; i++)
            {
                real[i] = _fftRe[i];
                if (imag != null) imag[i] = _fftIm[i];
            }
        }

        /// <summary>Radix-2 FFT. Inverse uses the opposite twiddle and does not divide by N.</summary>
        internal static void Fft(float[] re, float[] im, int n, bool inverse)
        {
            int j = 0;
            for (int i = 1; i < n; i++)
            {
                int bit = n >> 1;
                for (; (j & bit) != 0; bit >>= 1) j ^= bit;
                j ^= bit;
                if (i < j)
                {
                    float tr = re[i]; re[i] = re[j]; re[j] = tr;
                    float ti = im[i]; im[i] = im[j]; im[j] = ti;
                }
            }
            for (int len = 2; len <= n; len <<= 1)
            {
                double ang = TwoPi / len * (inverse ? 1.0 : -1.0);
                float wlenRe = (float)Math.Cos(ang);
                float wlenIm = (float)Math.Sin(ang);
                int half = len >> 1;
                for (int i = 0; i < n; i += len)
                {
                    float wRe = 1f, wIm = 0f;
                    for (int k = 0; k < half; k++)
                    {
                        int a = i + k, b = a + half;
                        float uRe = re[b] * wRe - im[b] * wIm;
                        float uIm = re[b] * wIm + im[b] * wRe;
                        re[b] = re[a] - uRe;
                        im[b] = im[a] - uIm;
                        re[a] += uRe;
                        im[a] += uIm;
                        float nRe = wRe * wlenRe - wIm * wlenIm;
                        wIm = wRe * wlenIm + wIm * wlenRe;
                        wRe = nRe;
                    }
                }
            }
        }
    }
}
