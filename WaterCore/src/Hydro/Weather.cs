// 0.9.2: WEATHER ON THE WATER. Owner, 2026-10-18: "we also havent implemented weather effects on water. rain droplets
// causing ripples and wind causing waves" -- "The waves mainly applies to large bodies of water. rivers and streams are
// more influenced by flow" -- and of rain adding real water to the simulation: "i do want it in the next pass".
//
// What the game gives (IMyWeatherEffects, read 2026-10-18 from VRage.Game / Sandbox.Game): the weather's name at a
// point (RainLight, ThunderstormHeavy, HighWinds, ...), its intensity there (0..1 as it moves in and out), and its
// wind multiplier (the definition's WindOutputModifier: LowWinds 0.3, RainHeavy 1.45, ThunderstormHeavy 1.75 ...).
// It has no wind direction and no rain rate. So, all CHOSEN and labelled:
//   wind     U10 = BaseWind x the multiplier (5 m/s with no weather; HighWinds 7.3, ThunderstormHeavy 8.8)
//   heading  drifting slowly: two slow sines about a fixed heading (periods 28 and 10 minutes)
//   rain     mm/h by weather (RainLight 2.5, RainHeavy 10, ThunderstormLight 5, ThunderstormHeavy 30) x intensity
//
// THE WIND'S WAVES, by size:
//   - everything the mesh cannot show (every body of water, rivers too): the shader's own fine waves and the sun's
//     glitter, driven by the Cox & Munk variance at U10 (Look.VarSamples(U10)) and the wind's heading. One value per
//     region, so the waves' strength never changes at a triangle's edge.
//   - the long waves the mesh CAN show (sea swell): Swell, on the CPU, added to the mesh's corners each frame before
//     the levels are stitched (so no crack), and to the water the swimmer floats in. Heights from the fetch-limited
//     JONSWAP relations (Hasselmann et al. 1973, as in the Shore Protection Manual 1984), capped at the fully
//     developed sea (Pierson & Moskowitz 1964): gHs/U^2 = 0.0016 (gF/U^2)^1/2 <= 0.2433, gTp/U = 0.2857 (gF/U^2)^1/3
//     <= 8.134. Fetch by body: the sea SeaFetch, a lake the square root of its area, a river none -- rivers are moved
//     by their flow, not the wind (and their fine waves calm where the current is fast). Limited by the depth
//     (Hs <= 0.6 h), tapered to nothing at the shore and at the region's edge (the far sea is flat), and faded where
//     the water runs. Each wave shows only where the mesh is fine enough for it (4 cells a wavelength).
using System;
using System.Collections.Generic;
using HopelessWorlds;

namespace HopelessHydro
{
    internal static class WeatherModel
    {
        internal const double BaseWind = 5.0;          // m/s, CHOSEN: U10 with no weather
        internal const double MaxWind = 25.0;          // m/s, CHOSEN cap
        internal const double SeaFetch = 100000;       // m, CHOSEN: the open sea's fetch
        internal const double RiverFetch = 0;          // a river is moved by its flow
        internal const double DepthLimit = 0.6;        // Hs / depth at most: breaking (Thornton & Guza 1983, Hrms/h = 0.42, Hs = sqrt2 Hrms)
        internal const double RiverFetchPerHalfWidth = 2;  // 0.10.1: on a river the wind's fetch is its width, 2 x the distance to the bank, CHOSEN
        internal const double FlowCalm = 0.3;          // m/s: the wind's waves halve on water this fast, CHOSEN
        internal const double Tau = 20;                // s: how fast the wind and the rain follow the weather, CHOSEN
        internal const double RunoffTau = 120;         // s: how fast the rivers follow the rain (catchment lag), CHOSEN
        internal const double RunoffPer10mm = 1.0;     // river sources x (1 + this x mm/h / 10), CHOSEN

        internal static double U10(double windMultiplier)
        {
            if (double.IsNaN(windMultiplier) || windMultiplier < 0) windMultiplier = 1;
            return Math.Max(0.3, Math.Min(MaxWind, BaseWind * windMultiplier));
        }

        /// <summary>mm/h of rain for a weather at an intensity (0..1). Snow, hail, fog, dust: none (CHOSEN).</summary>
        internal static double RainRate(string weather, double intensity)
        {
            if (string.IsNullOrEmpty(weather)) return 0;
            double full;
            switch (weather)
            {
                case "RainLight": full = 2.5; break;
                case "RainHeavy": full = 10; break;
                case "ThunderstormLight": full = 5; break;
                case "ThunderstormHeavy": full = 30; break;
                default: full = weather.IndexOf("Rain", StringComparison.OrdinalIgnoreCase) >= 0 ? 5 : 0; break;   // a modded rain
            }
            return full * Math.Max(0, Math.Min(1, double.IsNaN(intensity) ? 0 : intensity));
        }

        /// <summary>The rain level the shader is sent, 0..15 (sqrt: light rain still shows).</summary>
        internal static int RainLevel(double mmPerHour) { return (int)Math.Round(15 * Math.Sqrt(Math.Max(0, Math.Min(1, mmPerHour / 30.0)))); }

        /// <summary>The river sources' multiplier for this rain (runoff).</summary>
        internal static double Runoff(double mmPerHour) { return 1 + RunoffPer10mm * Math.Max(0, mmPerHour) / 10.0; }

        /// <summary>The wind's heading (rad, in the phase frame's Frame(up)) at time t: a fixed heading drifting.</summary>
        internal static double Heading(double t, double baseHeading)
        {
            return baseHeading + 0.8 * Math.Sin(2 * Math.PI * t / 1700.0) + 0.35 * Math.Sin(2 * Math.PI * t / 610.0 + 1.3);
        }

        /// <summary>Fetch-limited JONSWAP, capped at Pierson-Moskowitz. U m/s, F m -> Hs m, Tp s.</summary>
        internal static void Jonswap(double U, double F, double g, out double hs, out double tp)
        {
            hs = 0; tp = 0;
            if (!(U > 0) || !(F > 0)) return;
            double x = g * F / (U * U);
            hs = Math.Min(0.0016 * Math.Sqrt(x), 0.2433) * U * U / g;
            tp = Math.Min(0.2857 * Math.Pow(x, 1.0 / 3.0), 8.134) * U / g;
        }

        // 0.10.1 THE WIND'S WAVES IN WATER OF A DEPTH (the owner: "there are real calculations that should cover this.
        // documented wind wave depth relationships"). 0.9.2 grew every wind sea as if over deep water (JONSWAP) and only
        // capped it at 0.6 x the depth -- a 0.6 m sea in 1 m of water at 5 m/s, three times what water that shallow can
        // grow. Young & Verhagen (1996), Coastal Engineering 29:47-78, eq. 25, fitted to Lake George:
        //   eps = 3.64e-3 { tanh A1 . tanh(B1 / tanh A1) }^1.74,  A1 = 0.493 delta^0.75,  B1 = 3.13e-3 chi^0.57
        // (the exponents are forced by their own asymptotes: 0.75 x 1.74 = 1.3 and 0.493^1.74 x 3.64e-3 = 1.06e-3 for
        // eq. 17; 0.57 x 1.74 = 0.99 and (3.13e-3)^1.74 x 3.64e-3 = 1.57e-7 for JONSWAP -- WaveDepthCheck holds both)
        //   eps = g^2 E / U^4, chi = g F / U^2, delta = g d / U^2, Hs = 4 sqrt(E)
        // Deep and short: eps -> 1.6e-7 chi (JONSWAP); deep and long: Hs -> 0.241 U^2/g (Pierson-Moskowitz); long and
        // shallow: eps -> 1.06e-3 delta^1.3 (their eq. 17). d is the water's depth where the waves are (they define it as
        // the mean over the fetch; the local depth is smaller near a shore, so the sea comes out smaller there -- the
        // breaking limit, DepthLimit, would take it anyway). Then breaking caps it at 0.6 d.
        internal static double HsFiniteDepth(double U, double F, double d, double g)
        {
            if (!(U > 0) || !(F > 0) || !(d > 0)) return 0;
            double U2 = U * U, chi = g * F / U2, delta = g * d / U2;
            double tA = Math.Tanh(0.493 * Math.Pow(delta, 0.75));
            double B = 3.13e-3 * Math.Pow(chi, 0.57);
            double eps = 3.64e-3 * Math.Pow(tA * Math.Tanh(B / tA), 1.74);
            return Math.Min(4 * Math.Sqrt(eps) * U2 / g, DepthLimit * d);
        }
        /// <summary>Young &amp; Verhagen's deep, fully developed height at U: 4 sqrt(3.64e-3) U^2/g = 0.241 U^2/g.</summary>
        internal static double HsDeep(double U, double g) { return 4 * Math.Sqrt(3.64e-3) * U * U / g; }

        /// <summary>0.10.1 the wind the water's SURFACE shows (the shader's roughness, whitecaps and detail waves are built
        /// for an open, deep, fully developed sea at U10): the wind whose open deep sea would be as high as this water's
        /// own sea -- U x sqrt(Hs here / Hs deep). Open sea: U; a lake of 300 m fetch or 1 m of water: much less; a river
        /// (fetch its width): a breath. CHOSEN mapping (height-equivalent), documented heights.</summary>
        internal static double EquivalentWind(double U, double F, double d, double g)
        {
            if (!(U > 0)) return 0;
            double deep = HsDeep(U, g);
            return deep > 0 ? U * Math.Sqrt(Math.Max(0, HsFiniteDepth(U, F, d, g)) / deep) : 0;
        }

        /// <summary>Exponential approach of 'now' to 'target' over dt with time constant tau.</summary>
        internal static double Follow(double now, double target, double dt, double tau) { return now + (target - now) * (1 - Math.Exp(-Math.Max(0, dt) / tau)); }
    }

    /// <summary>The long waves on the CPU: a few components shaped from the dominant body's spectrum, scaled per column
    /// by that column's own wave height.</summary>
    internal sealed class Swell
    {
        internal const int K = 4;
        internal static readonly double[] DirOff = { -0.44, -0.14, 0.17, 0.47 };      // rad about the wind, CHOSEN
        internal static readonly double[] PerMul = { 1.25, 1.0, 0.85, 0.7 };          // x Tp, CHOSEN
        internal static readonly double[] Phase0 = { 0.0, 2.1, 4.4, 1.3 };            // rad, CHOSEN
        internal static readonly double Unit = 1.0 / (4 * Math.Sqrt(K / 2.0));   // per component, for Hs = 1 (Hs = 4 sigma)
        /// <summary>CHOSEN: a wave shows only where the mesh has this many cells a wavelength (and fades over one more wavelength).</summary>
        internal const double CellsPerWave = 4;
        /// <summary>CHOSEN: columns from the region's edge where the swell has faded to nothing (the far sea is flat), and over how many it grows.</summary>
        internal const int EdgeGap = 16, EdgeRamp = 64;

        public double Hs, Tp, U, Heading, Fetch, G = 9.81;
        public readonly double[] Kx = new double[K], Ky = new double[K], Om = new double[K], Lambda = new double[K];
        public bool On;

        /// <summary>Shape the components: the dominant body's fetch at wind U along heading (rad, in the region's E1/E2).</summary>
        public void Configure(double u, double heading, double fetch, double g)
        {
            U = u; Heading = heading; Fetch = fetch; G = g;
            WeatherModel.Jonswap(u, fetch, g, out Hs, out Tp);
            On = Hs > 0 && Tp > 0;
            for (int i = 0; i < K; i++)
            {
                double T = Math.Max(0.1, Tp * PerMul[i]);
                double om = 2 * Math.PI / T, k = om * om / g;           // deep water
                double a = heading + DirOff[i];
                Kx[i] = k * Math.Cos(a); Ky[i] = k * Math.Sin(a); Om[i] = om; Lambda[i] = 2 * Math.PI / k;
            }
        }

        /// <summary>The dominant wavelength (m), 0 if off.</summary>
        public double PeakLambda { get { return On ? G * Tp * Tp / (2 * Math.PI) : 0; } }

        /// <summary>How much of a wave of length L shows at distance d (m) from the camera: full while the mesh there has
        /// CellsPerWave cells a wavelength, fading to none at MinCells. NearLod's level l has cells c = 2^(l+1) m out to
        /// 16 c from the camera, so at distance d the finest mesh there has cells of at most max(cell0, d / 8): a wave
        /// of L is full out to d = 2 L and gone by 3 L, and never drawn on the finest mesh under 4 of its cells.</summary>
        public static double Show(double lambda, double d, double cell0)
        {
            double c = Math.Max(cell0, d / 8.0), cpw = lambda / c;
            return Math.Max(0, Math.Min(1, (cpw - MinCells) / (CellsPerWave - MinCells)));
        }
        /// <summary>CHOSEN: under this many cells a wavelength a wave is not drawn at all.</summary>
        internal const double MinCells = 8.0 / 3.0;

        /// <summary>Elevation (per unit Hs) and its gradient at plane point (x, y) m, time t, distance d from the camera.</summary>
        public double Eta(double x, double y, double t, double d, double cell0, out double gx, out double gy)
        {
            double e = 0; gx = 0; gy = 0;
            if (!On) return 0;
            for (int i = 0; i < K; i++)
            {
                double w = Show(Lambda[i], d, cell0); if (w <= 0) continue;
                double ph = Kx[i] * x + Ky[i] * y - Om[i] * t + Phase0[i];
                double a = Unit * w, c = Math.Cos(ph), s = Math.Sin(ph);
                e += a * c; gx -= a * Kx[i] * s; gy -= a * Ky[i] * s;
            }
            return e;
        }

        /// <summary>The region's edge taper for column (i, j) of an n x n region.</summary>
        public static double EdgeTaper(int i, int j, int n)
        {
            int e = Math.Min(Math.Min(i, j), Math.Min(n - 1 - i, n - 1 - j));
            return Math.Max(0, Math.Min(1, (e - EdgeGap) / (double)EdgeRamp));
        }
    }

    /// <summary>0.9.2 THE RIVER'S LOOK. Owner: "rivers and streams are more influenced by flow". The shader may not turn
    /// its waves with the current (it is sent per triangle: a seam at every edge, 0.9.1), so the current moves the
    /// surface here instead, per CORNER, where the GPU blends it smoothly: a world-anchored pattern of slopes carried
    /// downstream at the water's own speed, two copies half a cycle apart crossfaded (the flow-map technique), stronger
    /// as the water runs faster. Slopes only: the heights, and so the stitching and the swimmer, are untouched.
    /// Every number CHOSEN.</summary>
    internal static class FlowLook
    {
        internal const double Cycle = 2.0;                 // s (the shader's HW_FLOW_CYCLE)
        internal const double MaxSlope = 0.05;             // at FullSpeed and over
        internal const double FullSpeed = 1.0, MinSpeed = 0.05;   // m/s
        static readonly double[] L = { 8.0, 11.3, 15.7 };  // m, each at least four 2 m cells
        static readonly double[] A = { 0.3, 1.9, 4.1 };    // rad, directions
        static readonly double[] P = { 0.0, 1.7, 3.9 };

        /// <summary>Slope (along E1, E2) added at plane point (x, y) m by water moving (u, w) m/s at time t; false when
        /// still or too far for the mesh to show it.</summary>
        internal static bool Slope(double x, double y, double u, double w, double t, double d, double cell0, out double gx, out double gy)
        {
            gx = gy = 0;
            double v = Math.Sqrt(u * u + w * w);
            if (v < MinSpeed) return false;
            double amp = MaxSlope * Math.Min(1, v / FullSpeed);
            double ph = t / Cycle - Math.Floor(t / Cycle);
            bool any = false;
            for (int layer = 0; layer < 2; layer++)
            {
                double f = layer == 0 ? ph : (ph + 0.5) - Math.Floor(ph + 0.5);
                double wgt = 1 - Math.Abs(2 * f - 1);                // 0 at the jump, 1 half a cycle from it
                double ox = x - u * f * Cycle, oy = y - w * f * Cycle;   // the pattern carried f of a cycle downstream
                for (int i = 0; i < L.Length; i++)
                {
                    double show = Swell.Show(L[i], d, cell0); if (show <= 0) continue;
                    double k = 2 * Math.PI / L[i], kx = k * Math.Cos(A[i]), ky = k * Math.Sin(A[i]);
                    double c = Math.Cos(kx * ox + ky * oy + P[i] + 2.1 * layer) * amp * wgt * show / L.Length;
                    gx += c * Math.Cos(A[i]); gy += c * Math.Sin(A[i]);
                    any = true;
                }
            }
            return any;
        }
    }

    /// <summary>Each column's own wave height (m) for the swell: worked out on the water's worker every so often.</summary>
    internal sealed class SwellField
    {
        public volatile float[] Hs;             // per column, m; replaced whole with release/acquire semantics so readers see one or the other
        public volatile float[] Ue;             // 0.10.1 per column: the wind its surface shows (WeatherModel.EquivalentWind), m/s
        public double MeanUeSea = double.NaN, MeanUeRiver = double.NaN;
        public int Wet, Sea, Lake, River, DepthLimited;
        public double MaxHs;
        float[] _dist;                          // scratch: distance to dry ground, columns
        float[] _hsA, _hsB, _ueA, _ueB;         // ping-pong: always fills the pair NOT currently published in Ue/Hs, then publishes whole
        internal int Publishes;                 // computes published (tests)

        /// <summary>sea: the sea's level on the region's reference (NaN none); lakes: (level, fetch m) of the lakes whose
        /// water is in. Columns within Tol of a level are that body's.</summary>
        internal const double Tol = 0.3;

        public void Compute(Basin b, double U, Swell sw, double sea, double[] lakeLevels, double[] lakeFetch, double uSea = double.NaN)
        {
            if (double.IsNaN(uSea)) uSea = U;              // 0.18.0: the open sea's own wind (SeaWind), the lakes' and rivers' the weather's
            int N = b.N, n2 = N * N;
            if (_hsA == null || _hsA.Length != n2) { _hsA = new float[n2]; _hsB = new float[n2]; _ueA = new float[n2]; _ueB = new float[n2]; }
            // Choose the pair not currently exposed in Ue/Hs so an exception mid-Compute can never corrupt a live buffer on retry.
            bool useA = !ReferenceEquals(Ue, _ueA) && !ReferenceEquals(Hs, _hsA);
            var hs = useA ? _hsA : _hsB;
            var ue = useA ? _ueA : _ueB;
            Array.Clear(hs, 0, n2); Array.Clear(ue, 0, n2);
            if (_dist == null || _dist.Length != n2) _dist = new float[n2];
            long min = (long)(SurfaceMesh.DrawMin / Basin.Tick);
            // distance to dry ground (chamfer 1, sqrt2), wet columns only; the region's edge is not dry
            const float BIG = 1e6f, D1 = 1f, D2 = 1.41421356f;
            bool anyWet = false;
            for (int c = 0; c < n2; c++) { bool w = b.Known[c] && b.D[c] >= min; _dist[c] = w ? BIG : 0f; if (w) anyWet = true; }
            if (!anyWet)
            {
                // nothing wet: every column's height and wind is 0, so the two chamfer passes and the column pass have nothing to do
                Wet = Sea = Lake = River = DepthLimited = 0; MaxHs = 0;
                Hs = sw.On ? hs : null; Ue = ue; MeanUeSea = double.NaN; MeanUeRiver = double.NaN; Publishes++;
                return;
            }
            for (int j = 0; j < N; j++)
                for (int i = 0; i < N; i++)
                {
                    int c = i + N * j; float v = _dist[c]; if (v == 0) continue;
                    if (i > 0) v = Math.Min(v, _dist[c - 1] + D1);
                    if (j > 0) { v = Math.Min(v, _dist[c - N] + D1); if (i > 0) v = Math.Min(v, _dist[c - N - 1] + D2); if (i < N - 1) v = Math.Min(v, _dist[c - N + 1] + D2); }
                    _dist[c] = v;
                }
            for (int j = N - 1; j >= 0; j--)
                for (int i = N - 1; i >= 0; i--)
                {
                    int c = i + N * j; float v = _dist[c]; if (v == 0) continue;
                    if (i < N - 1) v = Math.Min(v, _dist[c + 1] + D1);
                    if (j < N - 1) { v = Math.Min(v, _dist[c + N] + D1); if (i < N - 1) v = Math.Min(v, _dist[c + N + 1] + D2); if (i > 0) v = Math.Min(v, _dist[c + N - 1] + D2); }
                    _dist[c] = v;
                }
            Wet = Sea = Lake = River = DepthLimited = 0; MaxHs = 0;
            double ueSea = 0, ueRiv = 0; int nSea = 0, nRiv = 0;
            double lp = sw.PeakLambda;
            for (int j = 0; j < N; j++)
                for (int i = 0; i < N; i++)
                {
                    int c = i + N * j;
                    if (!b.Known[c] || b.D[c] < min) continue;
                    Wet++;
                    double surf = b.Surface(c), F = WeatherModel.RiverFetch, Uc = U;
                    if (!double.IsNaN(sea) && Math.Abs(surf - sea) < Tol) { F = WeatherModel.SeaFetch; Sea++; Uc = uSea; }
                    else
                    {
                        bool found = false;
                        if (lakeLevels != null) for (int q = 0; q < lakeLevels.Length; q++) if (Math.Abs(surf - lakeLevels[q]) < Tol) { F = lakeFetch[q]; found = true; break; }
                        if (found) Lake++; else River++;
                    }
                    double depth = b.Depth(c);
                    // 0.10.1: the surface's wind for the shader, every wet column (a river's fetch is its width)
                    double Fs = F > 0 ? F : WeatherModel.RiverFetchPerHalfWidth * Math.Max(1, _dist[c]) * b.Dx;
                    ue[c] = (float)WeatherModel.EquivalentWind(Uc, Fs, depth, b.G);
                    if (F > 0) { ueSea += ue[c]; nSea++; } else { ueRiv += ue[c]; nRiv++; }
                    if (F <= 0 || !sw.On) continue;
                    // 0.10.1: fetch AND depth limited (Young & Verhagen 1996), breaking at 0.6 d
                    double h = WeatherModel.HsFiniteDepth(Uc, F, depth, b.G);
                    if (h >= WeatherModel.DepthLimit * depth - 1e-9) DepthLimited++;
                    double ux, uz; b.Velocity(i, j, out ux, out uz);
                    double v2 = (ux * ux + uz * uz) / (WeatherModel.FlowCalm * WeatherModel.FlowCalm);
                    h /= 1 + v2;
                    double shore = lp > 0 ? Math.Min(1, _dist[c] * b.Dx / (0.5 * lp)) : 0;
                    h *= shore * Swell.EdgeTaper(i, j, N);
                    hs[c] = (float)h;
                    if (h > MaxHs) MaxHs = h;
                }
            Hs = sw.On ? hs : null;
            Ue = ue; MeanUeSea = nSea > 0 ? ueSea / nSea : double.NaN; MeanUeRiver = nRiv > 0 ? ueRiv / nRiv : double.NaN; Publishes++;
        }

        /// <summary>0.10.1: the wind a column's surface shows; the open sea's U where the field has none.</summary>
        public double WindAt(int c, double U) { var u = Ue; return u != null && c >= 0 && c < u.Length ? u[c] : U; }

        /// <summary>Distance to dry ground at a column, m (from the last Compute).</summary>
        public double DistToDry(Basin b, int c) { return _dist != null ? _dist[c] * b.Dx : 0; }
    }
}

namespace HopelessHydro
{
    using Sandbox.ModAPI;
    using VRageMath;

    /// <summary>The game side: the weather where the camera is, read once a second and followed smoothly; the swell
    /// shaped from it; the rain and its runoff handed to the water's worker.</summary>
    internal static class HydroWeather
    {
        internal static bool Off;
        internal static string Name = "none read"; internal static double Intensity, WindMul = 1;
        internal static double U10 = WeatherModel.BaseWind, RainMmH, Runoff = 1, HeadingRad;
        /// <summary>From the snowpack, when Volumetrics is driving: what is
        /// LEAVING the pack (mm/h), how much water it holds, and how deep that
        /// stands. The first feeds the rivers; the other two are for anything
        /// that wants to draw or report snow. All zero on Hydro's own table,
        /// which has no snow at all.</summary>
        internal static double SnowMmH, SnowSweMm, SnowDepthMm;
        static bool _wasLive;
        internal static int RainLvl;
        internal static double BaseHeading = 0.7;                     // rad, CHOSEN
        internal static readonly Swell Swell = new Swell();
        internal static SwellField Field = new SwellField();
        internal static long Reads, ReadFaults; internal static string Fault;
        static double _last = double.NaN, _lastRead = double.NegativeInfinity;
        static string _lastName; static int Changes;
        internal const double ReadEvery = 1.0;                        // s, CHOSEN
        internal const int FieldEvery = 60;                           // water steps between wave-height fields, CHOSEN

        internal static double Now
        {
            get { var s = MyAPIGateway.Session; return s != null ? s.ElapsedPlayTime.TotalSeconds : 0; }
        }

        /// <summary>Game thread, every frame: read the weather at 'at' once a second, follow it.</summary>
        internal static void Tick(Vector3D at)
        {
            if (Off) return;
            double t = Now;
            double dt = double.IsNaN(_last) ? 0 : Math.Max(0, Math.Min(1, t - _last)); _last = t;
            if (t - _lastRead >= ReadEvery || t < _lastRead)
            {
                _lastRead = t;
                var we = MyAPIGateway.Session != null ? MyAPIGateway.Session.WeatherEffects : null;
                if (we != null)
                {
                    try
                    {
                        Name = we.GetWeather(at) ?? ""; Intensity = we.GetWeatherIntensity(at); WindMul = we.GetWindMultiplier(at);
                        Reads++;
                        if (Reads <= 3 || (Name != _lastName && Changes++ < 20)) Log.Line("weather PROBE: at the camera '" + Name + "', intensity " + Intensity.ToString("0.000") + ", wind multiplier " + WindMul.ToString("0.000") + " (read " + Reads + ") -> wind " + WeatherModel.U10(WindMul).ToString("0.0") + " m/s, rain " + WeatherModel.RainRate(Name, Intensity).ToString("0.0") + " mm/h");
                        _lastName = Name;
                    }
                    catch (Exception ex) { ReadFaults++; Fault = ex.Message; Name = "unread"; Intensity = 0; WindMul = 1; }
                }
            }
            double targetU = WeatherModel.U10(WindMul);
            double targetRain = WeatherModel.RainRate(Name, Intensity);
            double targetRunoff = WeatherModel.Runoff(targetRain);
            double targetHeading = WeatherModel.Heading(t, BaseHeading);
            double volUForCalm = double.NaN;
            if (VolWeather.Read(at))
            {
                targetU = VolWeather.At(VolWeather.WindSpeed);
                targetHeading = VolWeather.At(VolWeather.WindHeading);
                targetRain = VolWeather.At(VolWeather.RainMmPerHour);
                targetRunoff = VolWeather.At(VolWeather.RunoffMultiplier);
                SnowMmH = VolWeather.At(VolWeather.SnowOutflowMmPerHour);
                SnowSweMm = VolWeather.At(VolWeather.SnowSweMm);
                SnowDepthMm = VolWeather.At(VolWeather.SnowDepthMm);
                volUForCalm = targetU;
                if (!_wasLive)
                    Log.Line("weather PROBE: Hopeless Volumetrics is driving"
                             + " this - " + VolWeather.Status());
                _wasLive = true;
            }
            else if (_wasLive)
            {
                _wasLive = false;
                SnowMmH = SnowSweMm = SnowDepthMm = 0;
                Log.Line("weather PROBE: Volumetrics stopped answering;"
                         + " Hydro's own table again");
            }

            // 2026-12-17 C2: wire CalmWind.LakeWind for targetU (natural cycle, no 5 m/s floor, respects volU10 and override). Override snaps U10 with fast Tau so /water wind also calms Hydro water. (OceanWind used for uSea in unedited HydroSession.cs)
            targetU = HopelessWorlds.CalmWind.LakeWind(at, Now, WindMul, volUForCalm);
            if (!double.IsNaN(HopelessWorlds.CalmWind.OverrideU10))
                targetU = HopelessWorlds.CalmWind.OverrideU10;

            if (double.IsNaN(_lastRead) || Reads <= 1) { U10 = targetU; RainMmH = targetRain; Runoff = targetRunoff; }
            double thisTau = !double.IsNaN(HopelessWorlds.CalmWind.OverrideU10) ? 3.0 : WeatherModel.Tau; // fast for override
            U10 = WeatherModel.Follow(U10, targetU, dt, thisTau);
            RainMmH = WeatherModel.Follow(RainMmH, targetRain, dt, WeatherModel.Tau);
            Runoff = WeatherModel.Follow(Runoff, targetRunoff, dt, WeatherModel.RunoffTau);
            RainLvl = WeatherModel.RainLevel(RainMmH);
            HeadingRad = targetHeading;
        }

        /// <summary>The wind, world, in the frame of 'up' (the phase frame: near and far agree).</summary>
        internal static Vector3 Wind(Vector3 up)
        {
            Vector3 t1, t2; Look.Frame(up, out t1, out t2);
            return t1 * (float)Math.Cos(HeadingRad) + t2 * (float)Math.Sin(HeadingRad);
        }

        internal static string Status()
        {
            if (Off) return "weather off";
            return "weather [" + (VolWeather.Live ? "SIMULATED by Hopeless Volumetrics" : "Hydro's own table, CHOSEN") + "] "
                 + (VolWeather.Live ? "snowpack " + SnowSweMm.ToString("0") + " mm water " + SnowDepthMm.ToString("0") + " mm deep, melting " + SnowMmH.ToString("0.00") + " mm/h; " : "")
                 + "weather " + (string.IsNullOrEmpty(Name) ? "clear" : Name) + " (intensity " + Intensity.ToString("0.00") + ", wind x" + WindMul.ToString("0.00") + "): U10 " + U10.ToString("0.0") + " m/s heading " + (HeadingRad * 180 / Math.PI).ToString("0") + " deg, rain " + RainMmH.ToString("0.0") + " mm/h (shader level " + RainLvl + "), rivers x" + Runoff.ToString("0.00")
                 + "; swell " + (Swell.On ? "Hs " + Swell.Hs.ToString("0.00") + " m (fetch " + (Swell.Fetch / 1000).ToString("0.#") + " km), Tp " + Swell.Tp.ToString("0.0") + " s, " + Swell.PeakLambda.ToString("0") + " m" : "none")
                 + "; wave field " + Field.Wet + " wet columns (" + Field.Sea + " sea, " + Field.Lake + " lake, " + Field.River + " river/other), highest " + Field.MaxHs.ToString("0.00") + " m, " + Field.DepthLimited + " breaking-limited (Young & Verhagen growth); the surface's wind: sea/lakes " + (double.IsNaN(Field.MeanUeSea) ? "-" : Field.MeanUeSea.ToString("0.0")) + ", rivers/other " + (double.IsNaN(Field.MeanUeRiver) ? "-" : Field.MeanUeRiver.ToString("0.0")) + " m/s (mean) of the weather's " + U10.ToString("0.0")
                 + (ReadFaults > 0 ? "; " + ReadFaults + " weather reads failed: " + Fault : "");
        }
    }
}
