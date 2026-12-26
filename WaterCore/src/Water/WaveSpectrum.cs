// THE WAVES ON A LAKE, FROM THE WIND THAT MAKES THEM. Game-free.
//
// A lake's waves are not a table of numbers chosen to look nice: they are what the wind raises over
// the distance it blows across the water (the FETCH). The JONSWAP spectrum (Hasselmann et al. 1973),
// as written on WikiWaves "Ocean-Wave Spectra" (read 2026-10-15):
//     S(w) = alpha g^2 / w^5 * exp(-5/4 (wp/w)^4) * gamma^r,   r = exp(-(w - wp)^2 / (2 sigma^2 wp^2))
//     alpha = 0.076 (U10^2 / (F g))^0.22,   wp = 22 (g^2 / (U10 F))^(1/3),   gamma = 3.3,
//     sigma = 0.07 below the peak, 0.09 above.
// A long enough fetch is fully developed: Pierson-Moskowitz, wp = 0.877 g / U19.5, alpha = 8.1e-3 (same
// page). U19.5 is taken as 1.06 U10 (a log wind profile with roughness 0.2 mm -- CHOSEN, not measured).
//
// The spectrum is cut into Bins frequency bands; each band is one travelling wave of amplitude
// sqrt(2 S dw) (so the waves carry the spectrum's energy), deep-water dispersion w^2 = g k, a
// direction drawn from a cos^2 spread about the wind (a common engineering spread -- CHOSEN), and a
// fixed random phase per lake. The steepness no single band resolves -- capillary ripples, which a
// mesh cannot carry -- is the Cox & Munk (1954) clean-surface mean square slope, 0.003 + 5.12e-3 W,
// less what the bands already carry; it sets how wide the sun's glitter spreads.
//
// The wind itself: Space Engineers has no meteorological wind speed (the planets' MaxWindSpeed, 80 on
// EarthLike, drives wind turbines, not air). The base is the observed mean 10 m wind over land,
// 3.28 m/s (Archer & Jacobson 2005, Stanford "Evaluation of global wind power", year-2000 stations),
// scaled by the game's own weather wind multiplier at the lake (High Winds 1.45, Low Winds 0.3, ...).
using System;

namespace HopelessWater
{
    internal sealed class WaveSet
    {
        // The two art-directed swells use GPU Gems' offset-sine powers: sharp
        // crests, broad troughs and a zero mean. Deep water blends to a still
        // narrower crown; the wind-spectrum bands remain unchanged.
        internal const double ShallowSwellMean = 0.176197052001953125; // mean ((1+sin p)/2)^10
        internal const double DeepSwellMean = 0.149445980787277222;    // mean ((1+sin p)/2)^14
        internal const double ShallowSwellScale = 1.18 / (1.0 - ShallowSwellMean);
        internal const double DeepSwellScale = 1.18 / (1.0 - DeepSwellMean);
        internal const double BroadSwellScale = 1.18 / (1.0 - 0.375); // mean u^2 = 3/8
        public int N;
        public int RandomSeed;
        public double[] Kx, Ky, K, Omega, Amp, Phase, Lambda;
        public double U10, Fetch, Gravity, WindAngle, Hs, WindHs, SwellHs, Tp, PeakLambda, Alpha, OmegaP;
        public bool FullyDeveloped;
        public ShoreWaveField Shore;

        /// <summary>Spectrum parameters of <paramref name="src"/> with this tile's shore, not the shore the open-sea cache was built with.</summary>
        internal static WaveSet Carry(WaveSet src, ShoreWaveField shore)
        {
            if (src == null) return null;
            var copy = (WaveSet)src.MemberwiseClone();
            copy.Shore = shore;
            return copy;
        }
        public double SlopeVarAll;      // mean square slope the bands carry
        public double CoxMunk;          // Cox & Munk total for this wind
        public double Choppy = 1;       // 2026-10-23 the wind bands' horizontal (trochoidal) motion over their height (ChoppyFor)

        /// <summary>2026-10-23 THE PEAKED CRESTS (owner: "Figure out how to peak the crests"). A deep-water wave moves each bit of
        /// its surface round a circle as high as the wave (first-order Lagrangian theory: Gerstner's trochoid, 1802, the sea's
        /// textbook crest -- sharp tops, broad troughs). A pure sine (the bands' height alone) is the Eulerian picture and rounds
        /// every crest. So the wind bands carry a horizontal displacement: each band moves the surface by Choppy x its amplitude
        /// along its travel, in quadrature with its height. Choppy 1 is that theory exactly.
        /// A storm's crests are steeper than linear theory gives: the bands stop at 4 x the peak frequency, so the short steep
        /// waves that sharpen real crests are not drawn, and breaking crests approach Stokes' 120-degree corner. CHOSEN: Choppy
        /// rises from 1 at Beaufort 5 (8 m/s) to 2.5 at Beaufort 10 (24.5 m/s). Measured on the 100 km sea at 25 m/s
        /// (seed 1234, 200000 points): the steepest 0.1 % of the surface then comes within 0.12 of a cusp (the Jacobian of the
        /// motion, 1 flat, 0 a cusp) and 0.009 % folds; at Choppy 3 it would be 0.14 % folded.</summary>
        internal static double ChoppyFor(double u10)
        {
            double f = Math.Max(0, Math.Min(1, (u10 - 8.0) / (24.5 - 8.0)));
            return 1 + 1.5 * f * f * (3 - 2 * f);
        }

        /// <summary>v0.2.4: low-gravity choppiness guard. At Earth g=9.81, gScale=1 (bit-identical to ChoppyFor(u10)).
        /// At Paradise g=3.73, damps choppiness to prevent mesh-folding spikes.</summary>
        internal static double ChoppyFor(double u10, double g)
        {
            double gScale = Math.Max(0.35, Math.Min(1.0, Math.Sqrt(Math.Max(0.5, g) / 9.81)));
            return 1.0 + (ChoppyFor(u10) - 1.0) * gScale;
        }

        /// <summary>The wind bands' horizontal (trochoidal) displacement of lake-plane REST point (x, y) at t, added into
        /// (dx, dy), its Jacobian's derivative terms added into (jxx, jxy, jyy) (start them at 1, 0, 1), and the wind bands'
        /// own height added into windH. The same bands and fades as Height; the swells (already peaked shapes) do not move.
        /// The GPU's HW_WindWaves, number for number.</summary>
        public void Displace(double x, double y, double t, double cell, double scale,
            ref double dx, ref double dy, ref double jxx, ref double jxy, ref double jyy, ref double windH)
        {
            if (Choppy <= 0) return;
            double shoreD = 0, shoreX = 0, shoreY = 0;
            bool shoreValid = Shore != null && Shore.Sample(x, y, out shoreD, out shoreX, out shoreY);
            for (int i = 0; i < N && i < WaveSpectrum.WindBins; i++)
            {
                double w = cell > 0 ? Fade(Lambda[i] / cell) : 1.0;
                if (w <= 0) continue;
                double a = Amp[i] * w * scale;
                if (a == 0) continue;
                double spatial = Kx[i] * x + Ky[i] * y, spatialX = Kx[i], spatialY = Ky[i];
                if (shoreValid)
                {
                    spatial = -K[i] * shoreD + .25 * spatial;
                    spatialX = -K[i] * shoreX + .25 * spatialX;
                    spatialY = -K[i] * shoreY + .25 * spatialY;
                }
                double ph = spatial - Omega[i] * t + Phase[i];
                double s = Math.Sin(ph), c = Math.Cos(ph);
                // h = a sin(ph): the crest at ph = pi/2. Gerstner: x = x0 + k^ a cos(ph) carries the water on both sides toward it.
                double m = Choppy * a / K[i];
                dx += m * spatialX * c; dy += m * spatialY * c;
                jxx -= m * spatialX * spatialX * s; jxy -= m * spatialX * spatialY * s; jyy -= m * spatialY * spatialY * s;
                windH += a * s;
            }
        }

        /// <summary>Height above the still level at lake-plane point (x, y) metres, time t seconds, and its
        /// gradient. Wind bands fade below 3-6 cells per wavelength; the sharply
        /// peaked swells need 6-10. A coarse mesh never shows waves it cannot
        /// carry; cell = 0 keeps every band and sharp crown for physics.</summary>
        public double Height(double x, double y, double t, double cell, double scale, out double gx, out double gy)
        {
            return Height(x, y, t, cell, scale, 0, 0, 0, out gx, out gy);
        }

        /// <summary>Depth and its planar gradient alter only the two long swells.
        /// Passing depth zero gives the shallower open-water shape for direct callers.</summary>
        public double Height(double x, double y, double t, double cell, double scale,
            double waterDepth, double depthX, double depthY, out double gx, out double gy, bool swellsOnly = false)
        {
            double h = 0; gx = 0; gy = 0;
            double depth01 = Math.Max(0, Math.Min(1, (waterDepth - 2.0) / 18.0));
            double deep = depth01 * depth01 * (3 - 2 * depth01);
            double deepGradient = depth01 > 0 && depth01 < 1 ? 6 * depth01 * (1 - depth01) / 18.0 : 0;
            double deepX = deepGradient * depthX, deepY = deepGradient * depthY;
            double shoreD=0, shoreX=0, shoreY=0;
            bool shoreValid=Shore != null && Shore.Sample(x,y,out shoreD,out shoreX,out shoreY);
            for (int i = swellsOnly ? WaveSpectrum.WindBins : 0; i < N; i++)      // swellsOnly: the Fourier sea has the wind's waves (FftSea)
            {
                double w = cell > 0 ? (i >= WaveSpectrum.WindBins ? SwellFade(Lambda[i] / cell) : Fade(Lambda[i] / cell)) : 1.0;
                if (w <= 0) continue;
                double a = Amp[i] * w * scale;
                if (a == 0) continue;
                double spatial = Kx[i] * x + Ky[i] * y;
                double spatialX = Kx[i], spatialY = Ky[i];
                if (shoreValid)
                {
                    // Retain only a quarter of each wind band's alongshore
                    // variation; even an offshore wind cannot reverse the
                    // incoming phase at this bank. Swells fully follow shore.
                    double variation = i < WaveSpectrum.WindBins ? .25 : 0;
                    spatial = -K[i] * shoreD + variation * spatial;
                    spatialX = -K[i] * shoreX + variation * spatialX;
                    spatialY = -K[i] * shoreY + variation * spatialY;
                }
                if (i >= WaveSpectrum.WindBins)
                {
                    // Follow a continuous distance-to-real-shore phase. A crest at
                    // phase -k*d travels toward decreasing d on every bank.
                    // A slow, non-repeating wave-packet field varies BOTH phase
                    // and strength along/across each crest. The field drifts at
                    // deep-water group speed; it is never a stationary foam mask.
                    double invK = 1.0 / K[i];
                    double forwardX = Kx[i] * invK, forwardY = Ky[i] * invK;
                    double invAlong = 1.0 / (i == WaveSpectrum.WindBins ? 43.0 : 31.0);
                    // Shorter coherence across each crest breaks the long,
                    // nearly parallel white columns seen in visual25. The
                    // continuous packet still travels with the wave.
                    double invAcross = 1.0 / (i == WaveSpectrum.WindBins ? 8.0 : 7.0);
                    double along = (forwardX * x + forwardY * y - Omega[i] * invK * 0.5 * t) * invAlong;
                    double across = (-forwardY * x + forwardX * y) * invAcross;
                    double nu, nv;
                    double packet = PacketNoise(along, across, RandomSeed ^ (i * 1789), out nu, out nv);
                    double packetX = nu * forwardX * invAlong - nv * forwardY * invAcross;
                    double packetY = nu * forwardY * invAlong + nv * forwardX * invAcross;
                    double ph = spatial - Omega[i] * t + Phase[i] + 0.85 * packet;
                    double sn = Math.Sin(ph), cs = Math.Cos(ph);
                    double u = 0.5 * (1 + sn), u2 = u * u, u4 = u2 * u2, u8 = u4 * u4;
                    double u9 = u8 * u, u10 = u8 * u2, u13 = u8 * u4 * u, u14 = u8 * u4 * u2;
                    double lowShape = ShallowSwellScale * (u10 - ShallowSwellMean);
                    double highShape = DeepSwellScale * (u14 - DeepSwellMean);
                    // The base 18 m wavelength can span nine mesh cells while
                    // its u^14 crown spans only about one. A sliding projected
                    // grid then catches or misses the crown on successive frames.
                    // Broaden only the rendered swell when its crown cannot be
                    // sampled; physics (cell=0) keeps the authored sharp shape.
                    double peakVis = cell > 0 ? SwellPeakVisibility(Lambda[i] / cell) : 1.0;
                    double peakedShape = lowShape + (highShape - lowShape) * deep;
                    double peakedPhase = cs * (5 * ShallowSwellScale * u9 * (1 - deep) + 7 * DeepSwellScale * u13 * deep);
                    double broadShape = BroadSwellScale * (u2 - 0.375);
                    double shape = broadShape + (peakedShape - broadShape) * peakVis;
                    double shapePhase = cs * BroadSwellScale * u * (1 - peakVis) + peakedPhase * peakVis;
                    // The packet is a group. 0.4 + 1.55 p^2 swung one crest from 0.40 to 1.95 inside a 7 m noise cell, so a mound appeared and vanished in place.
                    double packet01 = 0.5 + 0.5 * packet;
                    double envelope = 0.82 + 0.36 * packet01 * packet01;
                    double envelopeX = 0.36 * packet01 * packetX;
                    double envelopeY = 0.36 * packet01 * packetY;
                    double depthGain = 1 + 0.65 * deep;
                    double amplitude = a * envelope * depthGain;
                    h += amplitude * shape;
                    gx += amplitude * (shapePhase * (spatialX + 0.85 * packetX) + (highShape - lowShape) * deepX)
                        + a * shape * (envelopeX * depthGain + 0.65 * envelope * deepX);
                    gy += amplitude * (shapePhase * (spatialY + 0.85 * packetY) + (highShape - lowShape) * deepY)
                        + a * shape * (envelopeY * depthGain + 0.65 * envelope * deepY);
                }
                else
                {
                    double ph = spatial - Omega[i] * t + Phase[i];
                    double s = Math.Sin(ph), c = Math.Cos(ph);
                    h += a * s;
                    gx += a * spatialX * c; gy += a * spatialY * c;
                }
            }
            return h;
        }

        // Local linear carrier for the receiver-caustic pass. Its phase and
        // direction come from the same dominant swell as the CPU mesh/swimmer.
        // Packet warping varies slowly and is evaluated at this reference point.
        internal bool CausticCarrier(double x, double y, double t,
            out double phase, out double kx, out double ky, out double k, out double amplitude)
        {
            phase = kx = ky = k = amplitude = 0;
            if (N <= 0) return false;
            int best = 0;
            for (int i = 1; i < N; i++) if (Amp[i] > Amp[best]) best = i;
            if (Amp[best] <= 0) return false;
            k = K[best]; amplitude = Amp[best];
            kx = Kx[best]; ky = Ky[best];
            double spatial = kx * x + ky * y;
            double d, dx, dy;
            if (Shore != null && Shore.Sample(x, y, out d, out dx, out dy))
            {
                double variation = best < WaveSpectrum.WindBins ? .25 : 0;
                spatial = -k * d + variation * spatial;
                kx = -k * dx + variation * kx;
                ky = -k * dy + variation * ky;
                double len = Math.Sqrt(kx * kx + ky * ky);
                if (len > 1e-8) { kx *= k / len; ky *= k / len; }
            }
            if (best >= WaveSpectrum.WindBins)
            {
                double invK = 1.0 / k, fx = Kx[best] * invK, fy = Ky[best] * invK;
                double along = (fx * x + fy * y - Omega[best] * invK * 0.5 * t) / (best == WaveSpectrum.WindBins ? 43.0 : 31.0);
                double across = (-fy * x + fx * y) / (best == WaveSpectrum.WindBins ? 8.0 : 7.0);
                double du, dv;
                spatial += .85 * PacketNoise(along, across, RandomSeed ^ (best * 1789), out du, out dv);
            }
            phase = spatial - Omega[best] * t + Phase[best];
            phase = Math.Atan2(Math.Sin(phase), Math.Cos(phase));
            return true;
        }

        // Quintic value noise is continuous across packet cells, with an
        // analytic derivative so the mesh normal matches its displaced height.
        static double PacketNoise(double u, double v, int seed, out double du, out double dv)
        {
            int ix = (int)Math.Floor(u), iy = (int)Math.Floor(v);
            double x = u - ix, y = v - iy;
            double sx = x * x * x * (x * (x * 6 - 15) + 10);
            double sy = y * y * y * (y * (y * 6 - 15) + 10);
            double dsx = 30 * x * x * (x - 1) * (x - 1);
            double dsy = 30 * y * y * (y - 1) * (y - 1);
            double a = PacketHash(ix, iy, seed), b = PacketHash(ix + 1, iy, seed);
            double c = PacketHash(ix, iy + 1, seed), d = PacketHash(ix + 1, iy + 1, seed);
            double ab = a + (b - a) * sx, cd = c + (d - c) * sx;
            du = ((b - a) * (1 - sy) + (d - c) * sy) * dsx;
            dv = (cd - ab) * dsy;
            return ab + (cd - ab) * sy;
        }

        static double PacketHash(int x, int y, int seed)
        {
            unchecked
            {
                uint h = (uint)x * 1597334677u ^ (uint)y * 3812015801u ^ (uint)seed;
                h ^= h >> 16; h *= 2246822519u; h ^= h >> 13; h *= 3266489917u; h ^= h >> 16;
                return (h & 0x00ffffffu) / 8388607.5 - 1.0;
            }
        }

        /// <summary>0 for a wave under 3 cells long, 1 over 6, smooth between.
        /// A moving peaked swell needs more than Nyquist's two vertices per
        /// period or interpolated normals flash as the projected grid moves.</summary>
        internal static double Fade(double cellsPerWave)
        {
            double f = (cellsPerWave - 3.0) / 3.0;
            if (f <= 0) return 0; if (f >= 1) return 1;
            return f * f * (3 - 2 * f);
        }

        /// <summary>Only use the narrow u^10/u^14 crest when its actual crown,
        /// roughly 0.14 of the wavelength, spans several projected mesh cells.</summary>
        internal static double SwellPeakVisibility(double cellsPerWave)
        {
            double f = (cellsPerWave - 12.0) / 16.0;
            if (f <= 0) return 0; if (f >= 1) return 1;
            return f * f * (3 - 2 * f);
        }

        // The broad fallback still needs enough vertices to move coherently.
        // Below six cells per wavelength, its 2-3-cell crown is unresolved.
        internal static double SwellFade(double cellsPerWave)
        {
            double f = (cellsPerWave - 6.0) / 4.0;
            if (f <= 0) return 0; if (f >= 1) return 1;
            return f * f * (3 - 2 * f);
        }

        /// <summary>Mean square slope the bands that a mesh of this cell size can NOT show would carry,
        /// plus Cox & Munk's capillary remainder: the roughness of a drawn triangle.</summary>
        public double UnresolvedSlopeVar(double cell, double scale)
        {
            double shown = 0;
            for (int i = 0; i < N; i++) { double w = cell > 0 ? (i >= WaveSpectrum.WindBins ? SwellFade(Lambda[i] / cell) : Fade(Lambda[i] / cell)) : 1.0; double ak = Amp[i] * K[i] * scale; shown += 0.5 * ak * ak * w * w; }
            double total = Math.Max(CoxMunk * scale * scale, SlopeVarAll * scale * scale);
            return Math.Max(0.002, total - shown);
        }
    }

    internal static class WaveSpectrum
    {
        internal const double LandWind = 3.28;      // m/s at 10 m, mean over land (Archer & Jacobson 2005)
        internal const double SeaFetchMin = 200;    // m: a dry or boot tile below this must not replace the open-sea spectrum
        internal const double Gamma = 3.3, U195 = 1.06;
        internal const int WindBins = 12, SwellBins = 2, Bins = WindBins + SwellBins;

        /// <summary>JONSWAP spectral density at w (rad/s).</summary>
        internal static double S(double w, double alpha, double wp, double g)
        {
            if (w <= 0) return 0;
            double sigma = w <= wp ? 0.07 : 0.09;
            double r = Math.Exp(-(w - wp) * (w - wp) / (2 * sigma * sigma * wp * wp));
            return alpha * g * g / Math.Pow(w, 5) * Math.Exp(-1.25 * Math.Pow(wp / w, 4)) * Math.Pow(Gamma, r);
        }

        internal static void Parameters(double u10, double fetch, double g, out double alpha, out double wp, out bool full)
        {
            u10 = Math.Max(0.3, u10); fetch = Math.Max(10, fetch);
            alpha = 0.076 * Math.Pow(u10 * u10 / (fetch * g), 0.22);
            wp = 22 * Math.Pow(g * g / (u10 * fetch), 1.0 / 3.0);
            double wpPM = 0.877 * g / (U195 * u10);
            full = wp <= wpPM;
            if (full) { wp = wpPM; alpha = 8.1e-3; }
        }

        internal static WaveSet Build(double u10, double fetch, double g, double windAngle, int seed)
        {
            double alpha, wp; bool full;
            Parameters(u10, fetch, g, out alpha, out wp, out full);
            var s = new WaveSet { N = Bins, RandomSeed = seed, U10 = u10, Fetch = fetch, Gravity = g, WindAngle = windAngle, Alpha = alpha, OmegaP = wp, FullyDeveloped = full };
            s.Kx = new double[Bins]; s.Ky = new double[Bins]; s.K = new double[Bins]; s.Omega = new double[Bins];
            s.Amp = new double[Bins]; s.Phase = new double[Bins]; s.Lambda = new double[Bins];
            // The 12 local wind bands remain the measured JONSWAP spectrum. Two
            // slower, longer swell bands add an art-directed open-water motion;
            // they are part of the SAME height query used by the mesh and swimmer.
            // On a small pond the swell gate closes, so its surface stays calm.
            // Wind bands from 0.7 wp to 4 wp, evenly in log w.
            double lo = Math.Log(0.7 * wp), hi = Math.Log(4.0 * wp), m0 = 0, slope = 0;
            var rnd = new Random(seed);
            var order = new int[WindBins];
            for (int i = 0; i < WindBins; i++) order[i] = i;
            for (int i = WindBins - 1; i > 0; i--) { int j = rnd.Next(i + 1); int tmp = order[i]; order[i] = order[j]; order[j] = tmp; }
            for (int i = 0; i < WindBins; i++)
            {
                double l0 = lo + (hi - lo) * i / WindBins, l1 = lo + (hi - lo) * (i + 1) / WindBins;
                double w0 = Math.Exp(l0), w1 = Math.Exp(l1), w = Math.Exp(0.5 * (l0 + l1));
                // The band's energy by Simpson's rule over the band, not one sample: the peak is sharp.
                double e = (w1 - w0) / 6.0 * (S(w0, alpha, wp, g) + 4 * S(w, alpha, wp, g) + S(w1, alpha, wp, g));
                double a = Math.Sqrt(2 * e);
                double k = w * w / g;
                // cos^2 spread: stratified over the bands in shuffled order, inverse of its CDF.
                double u = (order[i] + 0.5) / WindBins;
                double th = SpreadInverse(u);
                double ang = windAngle + th;
                s.Omega[i] = w; s.K[i] = k; s.Amp[i] = a; s.Lambda[i] = 2 * Math.PI / k;
                s.Kx[i] = k * Math.Cos(ang); s.Ky[i] = k * Math.Sin(ang);
                s.Phase[i] = rnd.NextDouble() * 2 * Math.PI;
                m0 += e; slope += 0.5 * (a * k) * (a * k);
            }
            s.WindHs = 4 * Math.Sqrt(m0);
            double fetch01 = Math.Max(0, Math.Min(1, (fetch - 350.0) / 1850.0));
            double swellGate = fetch01 * fetch01 * (3 - 2 * fetch01);
            double swellWind = Math.Min(1.5, Math.Sqrt(u10 / LandWind));
            double swellM0 = 0;
            // 2026-12-26 THE OPEN SEA'S TWO SWELLS (over 20 to 60 km of fetch) are held to a hint. Each is one wavelength with a sharp crest, and
            // crossing at 58 degrees they ruled the ocean into diamonds that repeated to the horizon. The Fourier sea carries these lengths
            // itself, in every direction; lakes and bays, which it leaves flat at this scale, keep theirs.
            double open = Math.Max(0, Math.Min(1, (fetch - 20000.0) / 40000.0)); open = open * open * (3 - 2 * open);
            for (int j = 0; j < SwellBins; j++)
            {
                int i = WindBins + j;
                double lambda = j == 0 ? 18.0 : 10.5;
                double a = (j == 0 ? 0.20 - 0.125 * open : 0.10 - 0.082 * open) * swellGate * swellWind;
                double k = 2 * Math.PI / lambda, w = Math.Sqrt(g * k);
                // A distant swell and an oblique secondary train cross the
                // locally wind-raised sea instead of forming parallel rows.
                double angle = windAngle + (j == 0 ? -0.24 : 0.78 - 0.36 * open);
                s.Omega[i] = w; s.K[i] = k; s.Amp[i] = a; s.Lambda[i] = lambda;
                s.Kx[i] = k * Math.Cos(angle); s.Ky[i] = k * Math.Sin(angle);
                s.Phase[i] = rnd.NextDouble() * 2 * Math.PI;
                swellM0 += 0.5 * a * a;
                slope += 0.5 * (a * k) * (a * k);
            }
            s.SwellHs = 4 * Math.Sqrt(swellM0);
            s.Hs = 4 * Math.Sqrt(m0 + swellM0);
            s.Tp = 2 * Math.PI / wp;
            s.PeakLambda = 2 * Math.PI * g / (wp * wp);
            s.SlopeVarAll = slope;
            s.CoxMunk = 0.003 + 5.12e-3 * u10;
            s.Choppy = WaveSet.ChoppyFor(u10, g);
            return s;
        }

        /// <summary>Angle for cumulative share u of a cos^2 spread on [-pi/2, pi/2] (CDF (th + sin th cos th)/pi + 1/2).</summary>
        internal static double SpreadInverse(double u)
        {
            double a = -Math.PI / 2, b = Math.PI / 2;
            for (int it = 0; it < 60; it++)
            {
                double m = 0.5 * (a + b);
                double c = (m + Math.Sin(m) * Math.Cos(m)) / Math.PI + 0.5;
                if (c < u) a = m; else b = m;
            }
            return 0.5 * (a + b);
        }
        /// <summary>A sea tile this dry or this short must not replace the open-sea spectrum.</summary>
        internal static bool RejectSeaFetch(int body, int wetCells, double fetch)
        {
            return (body == -1 || body == -2) && (wetCells <= 0 || fetch < SeaFetchMin);
        }

        /// <summary>Manifest or previous open-sea fetch while the tile is dry or under SeaFetchMin.</summary>
        internal static double HoldSeaFetch(int body, int wetCells, double fetch, double manifestFetch, double previousFetch)
        {
            if (!RejectSeaFetch(body, wetCells, fetch)) return fetch;
            if (previousFetch >= SeaFetchMin) return previousFetch;
            if (manifestFetch >= SeaFetchMin) return manifestFetch;
            return SheetLakes.SeaFetch;
        }

        /// <summary>The distance the wind blows across a lake: its wet area over its width across the
        /// wind (the mean chord along the wind). Grid cells of 'cell' metres, wind at 'angle' from E1.</summary>
        internal static double Fetch(SheetLake L, double angle)
        {
            int n = L.Grid.N; double cell = L.Grid.Cell;
            double cx = Math.Cos(angle), cy = Math.Sin(angle);
            double lo = double.MaxValue, hi = double.MinValue; int wet = 0;
            for (int i = 0; i < L.Wet.Length; i++)
            {
                if (!L.Wet[i]) continue;
                wet++;
                double x = (i % n + 0.5) * cell, y = (i / n + 0.5) * cell;
                double across = -x * cy + y * cx;
                lo = Math.Min(lo, across); hi = Math.Max(hi, across);
            }
            if (wet == 0) return 10;
            double width = Math.Max(cell, hi - lo + cell);
            return Math.Max(10, wet * cell * cell / width);
        }
    }
}
