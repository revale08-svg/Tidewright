// 2026-10-28 OUR OWN LAKE ICE MATERIAL (owner, with seven photographs of frozen lakes: "ice works great. now we need to work on making it look
// correct"; then "do 1": our own voxel material). The game's "Ice" is Europa's -- a hexagon pattern. Real lake ice in the photographs:
//   - clear "black" ice: the dark water seen through it, a glossy top the sky reflects in;
//   - networks of white cracks: polygons a metre or two across, a few long straight cracks, a faint frosted halo along each;
//   - grey-white patches (white ice, frost) and trapped bubbles.
// The plugin makes the textures itself (no mod, nothing to switch on): procedural and seamless, written as the game's own voxel textures are
// MEASURED to be (Content\Textures\Voxels\*_cm.dds and *_ng.dds, read 2026-10-28: 2048 x 2048, BC7 -- 99 sRGB colour+metal, 98 normal+gloss --
// 12 mip levels, a DX10 header; flags 0xA1007, caps 0x401008), and adds the material to the game's voxel materials the way the game loads its
// own (MyDefinitionManager.LoadVoxelMaterials from an .sbc) just before it numbers them (InitVoxelMaterials). It mines to Ice.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;

namespace HopelessWater
{
    internal static class LakeIce
    {
        internal const string Name = "HopelessLakeIce";
        internal const int Size = 2048, Version = 5;
        internal static string Dir, Note = "not started";
        static Task _tex;

        // ------------------------------------------------------------------ the textures (game-free)

        /// <summary>The world size one texture covers at the near distance, m (StandardTiling InitialScale x the shader's TILING_MULTIPLIER 2).
        /// 2026-10-28: 32 m (owner: "less tiling"; the game's Ice: 4 m). The textures are made for it: 64 pixels a metre.</summary>
        internal const double TileM = 32;

        /// <summary>2026-10-28 v4 (owner: "I want all of it except for the season changes"): four materials, painted by VoxelIce in patches
        /// tens of metres across (so no feature repeats every TileM, and the rare ones -- lake stars -- are rare):
        ///   Black, Black2: clear "black" ice (two seeds): faint refrozen cracks, small white-ice patches, methane bubble stacks, hoarfrost;
        ///   Snow: snow ice -- white and grey-white (snow wetted by water up through the cracks, frozen: MN DNR "white ice"), wind drifts,
        ///         swept windows of black ice, the cracks as grey flood lines;
        ///   Star: snow ice with lake stars (Tsai &amp; Wettlaufer 2007: water up through a hole spreads through the snow and melts dark
        ///         branching fingers; they form only where snow lies on the ice).</summary>
        ///   Thin (2026-10-29, v5): thin wet ice over springs and round gas holes (IceShape.Share): very clear and dark (the water close
        ///         under it), only faint refrozen hairlines, no bubbles, no white ice, no frost (it is wet), very glossy.
        ///   Candled (2026-10-29, v5; owner: the seasons in the plugins themselves): spring ice rotting along its crystals' boundaries into
        ///         vertical candles (MN DNR; CRREL "Ice Engineering"): grey and granular, dull, meltwater standing in dark glossy pools, the
        ///         old cracks darker lines; no snow (it melted first), no frost.
        internal const int Black = 0, Black2 = 1, Snow = 2, Star = 3, Thin = 4, Candled = 5, Variants = 6;
        internal static readonly string[] Names = { Name, Name + "2", Name + "Snow", Name + "Star", Name + "Thin", Name + "Candled" };
        internal static bool IsSnow(int v) { return v == Snow || v == Star; }

        internal static void Make(int n, out byte[] cm, out byte[] ng) { Make(n, Black, out cm, out ng); }
        internal static readonly System.Collections.Concurrent.ConcurrentDictionary<string, double> Laps = new System.Collections.Concurrent.ConcurrentDictionary<string, double>();   // seconds by stage (LakeIceCheck)

        /// <summary>Game-free: the colour (sRGB, metal 0) and normal+gloss of one variant, n x n, seamless, for a TileM-metre tile. RGBA
        /// bytes, rows from the top. Every feature is sized in metres (m) and turned into pixels here.</summary>
        internal static void Make(int n, int variant, out byte[] cmOut, out byte[] ngOut)
        {
            var cm = new byte[n * n * 4]; var ng = new byte[n * n * 4];
            var height = new float[n * n]; var gloss = new float[n * n];
            var lap = System.Diagnostics.Stopwatch.StartNew(); Action<string> Lap = k => { Laps[k] = (Laps.ContainsKey(k) ? Laps[k] : 0) + lap.Elapsed.TotalSeconds; lap.Restart(); };
            double m = n / TileM;                                              // pixels a metre
            bool snow = IsSnow(variant), thin = variant == Thin, candled = variant == Candled; int sd = variant == Black2 ? 1000 : snow ? 2000 : thin ? 3000 : candled ? 4000 : 0;
            var wx = Fbm(n, 6, 4, 11 + sd); var wy = Fbm(n, 6, 4, 12 + sd);
            // three crack networks: the main polygons (4.6 m), the finer ones (1.9 m), the hairline ones (0.8 m), each edge its own strength
            float[] pA, pB, pC;
            var crackA = Voronoi(n, 7, 21 + sd, wx, wy, 0.45 * m, 0.30, 0.025 * m, 0.14 * m, out pA);
            var crackB = Voronoi(n, 17, 31 + sd, wx, wy, 0.25 * m, 0.55, 0.018 * m, 0.10 * m, out pB);
            var crackC = Voronoi(n, 41, 41 + sd, wx, wy, 0.12 * m, 0.70, 0.012 * m, 0.03 * m, out pC);
            Lap("warp + 3 crack networks");
            // long cracks: wandering lines 8-22 m long, ends tapered (none crosses the whole tile, so they do not line up when it repeats)
            float[] longPlate; var longs = Wandering(n, 9, 505 + sd, 8 * m, 22 * m, 0.016 * m, 0.25 * m, out longPlate);
            Lap("long cracks");
            // the ice's depth: the dark water seen through it, at three scales; white ice and frost in patches drawn out by the wind
            var tone = Fbm(n, 2, 5, 202 + sd); var mottle = Fbm(n, 9, 4, 252 + sd); var fine = Fbm(n, 64, 2, 262 + sd);
            var patch = Fbm(n, 3, 6, 101 + sd); var streak = Fbm(n, 2, 5, 151 + sd);
            Lap("tone fields");
            float[] bubbles = snow || thin || candled ? null : Bubbles(n, m, variant == Black2 ? 5 : 7, 606 + sd);
            Lap("bubbles");
            float[] specks, spikes; Frost(n, m, snow ? 0.55 : 0.0, 707 + sd, pA, longPlate, out specks, out spikes);
            float[] frostPatch = Fbm(n, 4, 4, 717 + sd);
            float[] starCore = null; float[] star = variant == Star ? Stars(n, m, 6, 909, out starCore) : null;
            float[] grain = candled ? Fbm(n, 256, 2, 4101) : null, pool = candled ? Fbm(n, 5, 4, 4111) : null;   // candles' grain (about 12 cm), meltwater pools
            float[] drift = snow ? FbmXY(n, 3, 24, 4, 808) : null, sweep = snow ? FbmXY(n, 2, 6, 5, 818) : null;   // the swept windows drawn out along the wind, as the drifts
            Lap("frost, stars, drifts");
            Parallel.For(0, n, y =>
            {
                for (int x = 0; x < n; x++)
                {
                    int i = y * n + x;
                    double t = tone[i], mo = mottle[i], f = fine[i];
                    // clear black ice: blue-black, deeper and lighter in broad patches, a fine grain of frozen-in texture
                    double depth = 0.55 * t + 0.3 * mo + 0.15 * f;
                    double r0 = 11 + 22 * depth, g0 = 21 + 28 * depth, b0 = 30 + 34 * depth;
                    // hoarfrost: on cold calm nights, in patches and along the cracks (the vapour comes up through them)
                    double fz = Smooth(0.55, 0.75, frostPatch[i]);
                    double R, G, B, gl, h;
                    if (candled)
                    {   // rotten spring ice: grey granular candles, dull; meltwater in pools (dark, wet, glossy); the old cracks darker
                        double gr = grain[i], wet = Smooth(0.58, 0.68, pool[i] + 0.06 * (mo - 0.5));
                        double c = Math.Min(1, 0.5 * crackA[i] * crackA[i] + 0.4 * longs[i] + 0.12 * crackB[i]);
                        double v = 118 + 30 * (gr - 0.5) + 16 * (mo - 0.5) + 8 * (t - 0.5);
                        R = v - 4; G = v + 2; B = v + 8;
                        R += (r0 + 30 - R) * 0.35 * c; G += (g0 + 30 - G) * 0.35 * c; B += (b0 + 30 - B) * 0.35 * c;
                        R += (r0 + 20 - R) * wet; G += (g0 + 24 - G) * wet; B += (b0 + 28 - B) * wet;
                        gl = 0.28 + 0.08 * gr + (0.90 - 0.28) * wet;
                        h = 0.12 * (gr - 0.5) - 0.15 * wet - 0.08 * c;
                        fz = 0;
                    }
                    else if (!snow)
                    {
                        // a fresh crack is an air gap and its faces reflect (white); most cracks fill with water within hours and refreeze (MN DNR;
                        // Nordic Skaters "black ice") -- then only a faint grey line. Only the strong edges (fresh) are seen; the fine ones faint.
                        double core = Math.Max(Math.Max(0.55 * crackA[i] * crackA[i], 0.5 * longs[i]), Math.Max(0.22 * crackB[i], 0.12 * crackC[i]));
                        double plate = Math.Max(Math.Max(pA[i] * 0.10, longPlate[i] * 0.10), Math.Max(pB[i] * 0.03, pC[i] * 0.015));
                        double white = Smooth(0.60, 0.80, 0.6 * patch[i] + 0.4 * streak[i]) * (0.45 + 0.4 * mo);
                        if (thin)
                        {   // thin and wet: the water right under it (darker), every crack refrozen (faint), no white ice, no frost
                            r0 = 7 + 12 * depth; g0 = 14 + 16 * depth; b0 = 21 + 20 * depth;
                            core = 0.25 * Math.Max(0.4 * crackA[i], 0.15 * crackB[i]); plate = 0; white = 0; fz = 0;
                        }
                        double w = Math.Min(1, white);
                        R = r0 + (186 - r0) * w; G = g0 + (204 - g0) * w; B = b0 + (216 - b0) * w;
                        // methane: flat white discs in the ice (inside it: no relief)
                        double bb = bubbles == null ? 0 : bubbles[i]; R += (214 - R) * bb; G += (228 - G) * bb; B += (238 - B) * bb;
                        double c = Math.Min(1, core + plate);
                        R += (118 - R) * c; G += (136 - G) * c; B += (150 - B) * c;
                        h = -0.2 * core + 0.06 * t + 0.25 * white * mo + 0.03 * f;
                        gl = (thin ? 0.98 : 0.95) - 0.45 * white - 0.25 * core - 0.05 * plate - 0.03 * f;
                    }
                    else
                    {
                        // snow ice: grey-white white ice and brighter snow on it, drifts drawn out by the wind (low relief)
                        double sv = Smooth(0.40, 0.65, 0.5 * patch[i] + 0.5 * mo), dr = drift[i];
                        R = 150 + 40 * sv + 14 * (f - 0.5) + 10 * (dr - 0.5); G = 161 + 37 * sv + 14 * (f - 0.5) + 10 * (dr - 0.5); B = 174 + 32 * sv + 12 * (f - 0.5) + 9 * (dr - 0.5);
                        gl = 0.30 + 0.06 * f;
                        h = 0.35 * dr + 0.06 * f;
                        // the cracks: water came up through them and soaked the snow -- grey flood lines
                        double c = Math.Min(1, 0.5 * crackA[i] * crackA[i] + 0.4 * longs[i] + 0.15 * crackB[i] + 0.25 * pA[i]);
                        R += (128 - R) * 0.8 * c; G += (142 - G) * 0.8 * c; B += (155 - B) * 0.8 * c; gl += 0.25 * c; h -= 0.1 * c;
                        // windows the wind swept clear: the black ice under the snow
                        double win = Smooth(variant == Star ? 0.84 : 0.72, variant == Star ? 0.88 : 0.79, sweep[i] + 0.08 * (f - 0.5));
                        R += (r0 - R) * win; G += (g0 - G) * win; B += (b0 - B) * win; gl += (0.95 - gl) * win; h *= 1 - win;
                        if (star != null)
                        {   // lake stars: dark refrozen fingers, a black hole at the middle
                            double s = star[i], k = starCore[i];
                            R += (78 - R) * s; G += (92 - G) * s; B += (104 - B) * s;
                            R += (30 - R) * k; G += (40 - G) * k; B += (50 - B) * k;
                            gl += (0.85 - gl) * Math.Max(s, k); h -= 0.3 * s + 0.2 * k;
                        }
                        fz = Math.Max(fz, 0.5);
                    }
                    // hoarfrost crystals: white specks, sharp facets (glints), a dull haze round them
                    double sp = specks[i] * fz;
                    R += (240 - R) * sp; G += (246 - G) * sp; B += (250 - B) * sp;
                    R += 10 * fz * 0.3; G += 10 * fz * 0.3; B += 10 * fz * 0.3;
                    gl = gl * (1 - 0.15 * fz) + (0.92 - gl) * sp;
                    h += spikes[i] * fz;
                    cm[4 * i] = B8(R); cm[4 * i + 1] = B8(G); cm[4 * i + 2] = B8(B); cm[4 * i + 3] = 0;
                    height[i] = (float)h; gloss[i] = (float)gl;
                }
            });
            Parallel.For(0, n, y =>
            {
                for (int x = 0; x < n; x++)
                {
                    int i = y * n + x;
                    double hx = height[y * n + (x + 1) % n] - height[y * n + (x + n - 1) % n], hy = height[((y + 1) % n) * n + x] - height[((y + n - 1) % n) * n + x];
                    double sx = -hx * 0.5, sy = -hy * 0.5, l = Math.Sqrt(sx * sx + sy * sy + 1);
                    ng[4 * i] = B8(128 + 127 * sx / l); ng[4 * i + 1] = B8(128 + 127 * sy / l); ng[4 * i + 2] = B8(128 + 127 / l);
                    ng[4 * i + 3] = B8(255 * Math.Max(0.25, Math.Min(1, gloss[i])));
                }
            });
            Lap("compose + normals");
            cmOut = cm; ngOut = ng;
        }

        /// <summary>Bubbles in the ice, a 0..1 whiteness: single ones; strings of beads; and methane stacks -- gas from the lake bed rising in
        /// steps as the ice grows down, frozen as columns of flat white discs (Abraham Lake), seen from above as discs over discs, the deeper
        /// ones dimmer and drifted a little; in clusters over the seeps (clusters of them, 1-3 m across).</summary>
        static float[] Bubbles(int n, double m, int clusters, int seed)
        {
            var o = new float[n * n]; var rnd = new Random(seed); var field = Fbm(n, 5, 3, seed + 1);
            Action<double, double, double, double, double, bool> disc = (bx, by, r, val, alpha, over) =>
            {
                int ir = (int)Math.Ceiling(r) + 1, cx = (int)bx, cy = (int)by;
                for (int dy = -ir; dy <= ir; dy++) for (int dx = -ir; dx <= ir; dx++)
                {
                    double d = Math.Sqrt((cx + dx - bx) * (cx + dx - bx) + (cy + dy - by) * (cy + dy - by)); if (d > r + 0.5) continue;
                    int x = ((cx + dx) % n + n) % n, y = ((cy + dy) % n + n) % n, i = y * n + x;
                    double edge = Math.Max(0, Math.Min(1, r + 0.5 - d)), u = d / Math.Max(r, 0.5);
                    if (over) { double prof = 0.78 + 0.22 * Smooth(0.7, 1.0, u), a = alpha * edge; o[i] = (float)(o[i] * (1 - a) + val * prof * a); }
                    else { float v = (float)((1 - u * u) * val * edge); if (v > o[i]) o[i] = v; }
                }
            };
            for (int k = 0; k < n * n / 2400; k++)
            {
                double cx = rnd.NextDouble() * n, cy = rnd.NextDouble() * n; if (field[(int)cy * n + (int)cx] < 0.58) continue;
                disc(cx, cy, (0.004 + 0.02 * rnd.NextDouble() * rnd.NextDouble()) * m, 0.6, 1, false);
            }
            for (int k = 0; k < 140; k++)
            {
                double cx = rnd.NextDouble() * n, cy = rnd.NextDouble() * n, ang = rnd.NextDouble() * Math.PI * 2; int beads = 6 + rnd.Next(24);
                double step = (0.03 + 0.04 * rnd.NextDouble()) * m, r = (0.006 + 0.01 * rnd.NextDouble()) * m;
                for (int b = 0; b < beads; b++) { disc(cx, cy, r * (0.6 + 0.4 * rnd.NextDouble()), 0.45, 1, false); ang += (rnd.NextDouble() - 0.5) * 0.3; cx += Math.Cos(ang) * step; cy += Math.Sin(ang) * step; }
            }
            for (int c = 0; c < clusters; c++)
            {
                double ccx = rnd.NextDouble() * n, ccy = rnd.NextDouble() * n, rc = (0.8 + 2.2 * rnd.NextDouble()) * m; int stacks = 20 + rnd.Next(50);
                for (int s = 0; s < stacks; s++)
                {
                    double a = rnd.NextDouble() * Math.PI * 2, rr = rc * Math.Sqrt(rnd.NextDouble());
                    double sx = ccx + Math.Cos(a) * rr, sy = ccy + Math.Sin(a) * rr;
                    double u = rnd.NextDouble(), r0 = (u < 0.05 ? 0.15 + 0.12 * rnd.NextDouble() : 0.02 + 0.12 * u * u) * m;
                    int layers = 3 + rnd.Next(7); double da = rnd.NextDouble() * Math.PI * 2;
                    var px = new double[layers]; var py = new double[layers]; var pr = new double[layers];
                    double x = sx, y = sy;
                    for (int l = 0; l < layers; l++) { px[l] = x; py[l] = y; pr[l] = r0 * (0.6 + 0.6 * rnd.NextDouble()); da += (rnd.NextDouble() - 0.5) * 0.8; x += Math.Cos(da) * 0.15 * r0; y += Math.Sin(da) * 0.15 * r0; }
                    for (int l = layers - 1; l >= 0; l--) disc(px[l], py[l], pr[l], Math.Pow(0.75, l), 0.95, true);   // the deepest first, the top one over them
                }
            }
            return o;
        }

        /// <summary>Hoarfrost: crystal specks (0..1, a pixel or two, 1.6 cm a pixel) and their facets as random height spikes (the glints),
        /// denser in patches and along the strong cracks; base: the density where there is no crack (snow sparkles everywhere).</summary>
        static void Frost(int n, double m, double baseDensity, int seed, float[] plateA, float[] plateLong, out float[] specks, out float[] spikes)
        {
            var s = new float[n * n]; var h = new float[n * n]; var rnd = new Random(seed); var dens = Fbm(n, 6, 3, seed + 1);
            int count = n * n / 30;
            for (int k = 0; k < count; k++)
            {
                int x = rnd.Next(n), y = rnd.Next(n), i = y * n + x;
                double p = Math.Max(baseDensity, Smooth(0.45, 0.75, dens[i])) * 0.6 + 0.9 * Math.Max(plateA[i], plateLong[i]);
                if (rnd.NextDouble() > p) continue;
                float v = (float)(0.5 + 0.5 * rnd.NextDouble()), sp = (float)((rnd.NextDouble() - 0.5) * 1.2);
                s[i] = Math.Max(s[i], v); h[i] += sp;
                if (rnd.NextDouble() < 0.35) { int j = y * n + (x + 1) % n; s[j] = Math.Max(s[j], v * 0.7f); h[j] += sp * 0.5f; }
            }
            specks = s; spikes = h;
        }

        /// <summary>Lake stars: count stars, each a dark refrozen hole (5-12 cm) with a wet halo, and 8-18 fingers (0.4-1.4 m) branching out,
        /// tapering from 4.5 cm to 8 mm. Returns the fingers (0..1); the hole in core.</summary>
        static float[] Stars(int n, double m, int count, int seed, out float[] core)
        {
            var o = new float[n * n]; var k = new float[n * n]; var rnd = new Random(seed);
            var at = new List<double[]>();
            Action<float[], double, double, double, double> stamp = (a, bx, by, r, val) =>
            {
                int ir = (int)Math.Ceiling(r) + 1, cx = (int)bx, cy = (int)by;
                for (int dy = -ir; dy <= ir; dy++) for (int dx = -ir; dx <= ir; dx++)
                {
                    double d = Math.Sqrt((cx + dx - bx) * (cx + dx - bx) + (cy + dy - by) * (cy + dy - by));
                    double v = val * Math.Max(0, Math.Min(1, r + 0.5 - d)); if (v <= 0) continue;
                    int x = ((cx + dx) % n + n) % n, y = ((cy + dy) % n + n) % n, i = y * n + x; if (v > a[i]) a[i] = (float)v;
                }
            };
            for (int s = 0; s < count; s++)
            {
                double sx = 0, sy = 0;
                for (int tries = 0; tries < 50; tries++)
                {
                    sx = rnd.NextDouble() * n; sy = rnd.NextDouble() * n; bool ok = true;
                    foreach (var p in at) { double dx = Math.Abs(p[0] - sx), dy = Math.Abs(p[1] - sy); dx = Math.Min(dx, n - dx); dy = Math.Min(dy, n - dy); if (dx * dx + dy * dy < 36 * m * m) ok = false; }
                    if (ok) break;
                }
                at.Add(new[] { sx, sy });
                double rh = (0.05 + 0.07 * rnd.NextDouble()) * m, rw = (0.25 + 0.25 * rnd.NextDouble()) * m;
                stamp(k, sx, sy, rh, 1.0);
                for (double r = rh; r < rw; r += 0.5) stamp(o, sx, sy, r, 0.55 * (1 - (r - rh) / (rw - rh)));
                int fingers = 8 + rnd.Next(11); double a0 = rnd.NextDouble() * Math.PI * 2;
                var todo = new Stack<double[]>();      // x, y, heading, length left, width, depth
                for (int f = 0; f < fingers; f++) { double a = a0 + f * 2 * Math.PI / fingers + (rnd.NextDouble() - 0.5) * 0.5; todo.Push(new[] { sx + Math.Cos(a) * rh, sy + Math.Sin(a) * rh, a, (0.4 + rnd.NextDouble()) * m, 0.045 * m, 0 }); }
                while (todo.Count > 0)
                {
                    var b = todo.Pop(); double x = b[0], y = b[1], a = b[2], len = b[3], w0 = b[4]; int depth = (int)b[5]; double step = 0.01 * m;
                    for (double l = 0; l < len; l += step)
                    {
                        double w = w0 + (0.008 * m - w0) * (l / len);
                        stamp(o, x, y, Math.Max(0.5, w), 0.8 + 0.2 * (1 - l / len));
                        a += (rnd.NextDouble() - 0.5) * 0.3; x += Math.Cos(a) * step; y += Math.Sin(a) * step;
                        if (depth < 3 && rnd.NextDouble() < 0.025) todo.Push(new[] { x, y, a + (rnd.NextDouble() < 0.5 ? -1 : 1) * (0.5 + 0.4 * rnd.NextDouble()), (len - l) * 0.7, w * 0.7, depth + 1 });
                    }
                }
            }
            core = k; return o;
        }

        /// <summary>Long cracks: count wandering lines (a random walk of the heading), each lengthMin..lengthMax pixels, on the torus; the
        /// line (core width) and its plate (plate width), strongest in the middle, tapered at the ends. Returns the core; the plate in plateOut.</summary>
        internal static float[] Wandering(int n, int count, int seed, double lengthMin, double lengthMax, double core, double plate, out float[] plateOut)
        {
            // 2026-10-28 performance pass (MEASURED: 7 s a variant, one thread): each crack's walk is drawn into its own buffers on its own
            // thread (its random numbers drawn first, in the same order as before), then merged by max -- max does not care about order, so
            // the result is the one the single loop gave (LakeIceCheck: the DDS files byte for byte). The core is not worked out past 7 core
            // widths (exp(-49): no byte of the texture changes).
            var rnd = new Random(seed); int R = (int)Math.Ceiling(plate * 2.5) + 2;
            var starts = new double[count][]; var turns = new List<double>[count];
            for (int c = 0; c < count; c++)
            {
                double x = rnd.NextDouble() * n, y = rnd.NextDouble() * n, ang = rnd.NextDouble() * Math.PI * 2, len = lengthMin + (lengthMax - lengthMin) * rnd.NextDouble();
                double strength = 0.35 + 0.45 * rnd.NextDouble();
                starts[c] = new[] { x, y, ang, len, strength }; turns[c] = new List<double>();
                for (double s = 0; s < len; s += 0.5) turns[c].Add(rnd.NextDouble());
            }
            var oc = new float[count][]; var pc = new float[count][];
            System.Threading.Tasks.Parallel.For(0, count, c =>
            {
                var o = new float[n * n]; var pl = new float[n * n];
                double x = starts[c][0], y = starts[c][1], ang = starts[c][2], len = starts[c][3], strength = starts[c][4], step = 0.5, coreMax = 7 * core; int t = 0;
                for (double s = 0; s < len; s += step)
                {
                    double taper = Math.Min(1, Math.Min(s, len - s) / (0.15 * len)), st = strength * taper;
                    int cx = (int)x, cy = (int)y;
                    for (int dy = -R; dy <= R; dy++) for (int dx = -R; dx <= R; dx++)
                    {
                        double d = Math.Sqrt((cx + dx - x) * (cx + dx - x) + (cy + dy - y) * (cy + dy - y));
                        int xx = ((cx + dx) % n + n) % n, yy = ((cy + dy) % n + n) % n, i = yy * n + xx;
                        if (d < coreMax) { float vc = (float)(st * Line(d, core)); if (vc > o[i]) o[i] = vc; }
                        float vp = (float)(st * st * Line(d, plate)); if (vp > pl[i]) pl[i] = vp;
                    }
                    ang += (turns[c][t++] - 0.5) * 0.08; x += Math.Cos(ang) * step; y += Math.Sin(ang) * step;
                }
                oc[c] = o; pc[c] = pl;
            });
            var outO = new float[n * n]; var outP = new float[n * n];
            System.Threading.Tasks.Parallel.For(0, n, yy =>
            {
                for (int i = yy * n; i < yy * n + n; i++)
                    for (int c = 0; c < count; c++) { if (oc[c][i] > outO[i]) outO[i] = oc[c][i]; if (pc[c][i] > outP[i]) outP[i] = pc[c][i]; }
            });
            plateOut = outP; return outO;
        }

        internal static byte B8(double v) { return (byte)Math.Max(0, Math.Min(255, Math.Round(v))); }
        internal static double Line(double d, double w) { return Math.Exp(-(d * d) / (w * w)); }
        internal static double Smooth(double a, double b, double x) { double t = Math.Max(0, Math.Min(1, (x - a) / (b - a))); return t * t * (3 - 2 * t); }

        /// <summary>Seamless Voronoi on a warped plane: per pixel, the line of the nearest cell edges -- of the nearest site with the second
        /// and with the third (so the lines meet cleanly at the corners) -- as max over them of strength x exp(-(d/width)^2), for a core of
        /// width core and a plate of width plate (returned in plateOut). Each edge has its own strength: 0 for a share "gone", else 0.15..1,
        /// most faint. Cells jittered on a cells x cells lattice.</summary>
        internal static float[] Voronoi(int n, int cells, int seed, float[] wx, float[] wy, double warp, double gone, double core, double plate, out float[] plateOut)
        {
            var rnd = new Random(seed); int N = cells * cells; var fx = new double[N]; var fy = new double[N];
            for (int j = 0; j < cells; j++) for (int i = 0; i < cells; i++) { fx[j * cells + i] = (i + 0.1 + 0.8 * rnd.NextDouble()) * n / cells; fy[j * cells + i] = (j + 0.1 + 0.8 * rnd.NextDouble()) * n / cells; }
            var o = new float[n * n]; plateOut = new float[n * n]; double cs = (double)n / cells;
            var po = plateOut;
            Parallel.For(0, n, y =>
            {
            var dd = new double[4]; var sxv = new double[4]; var syv = new double[4]; var ids = new int[4];
            for (int x = 0; x < n; x++)
            {
                double X = x + (wx[y * n + x] - 0.5) * 2 * warp, Y = y + (wy[y * n + x] - 0.5) * 2 * warp;
                int ci = (int)Math.Floor(X / cs), cj = (int)Math.Floor(Y / cs);
                for (int k = 0; k < 4; k++) dd[k] = 1e30;
                for (int dj = -2; dj <= 2; dj++) for (int di = -2; di <= 2; di++)
                {
                    int ii = ci + di, jj = cj + dj; int wi = ((ii % cells) + cells) % cells, wj = ((jj % cells) + cells) % cells;
                    double sx = fx[wj * cells + wi] + (ii - wi) * cs, sy = fy[wj * cells + wi] + (jj - wj) * cs;
                    double d = (sx - X) * (sx - X) + (sy - Y) * (sy - Y); int id = wj * cells + wi;
                    for (int k = 0; k < 4; k++) if (d < dd[k]) { for (int m = 3; m > k; m--) { dd[m] = dd[m - 1]; sxv[m] = sxv[m - 1]; syv[m] = syv[m - 1]; ids[m] = ids[m - 1]; } dd[k] = d; sxv[k] = sx; syv[k] = sy; ids[k] = id; break; }
                }
                double best = 0, bestP = 0;
                for (int k = 1; k < 4; k++)
                {
                    double mx = (sxv[0] + sxv[k]) / 2, my = (syv[0] + syv[k]) / 2, ex = sxv[k] - sxv[0], ey = syv[k] - syv[0], el = Math.Sqrt(ex * ex + ey * ey);
                    double dist = Math.Abs(((X - mx) * ex + (Y - my) * ey) / Math.Max(1e-9, el));
                    int lo = Math.Min(ids[0], ids[k]), hi = Math.Max(ids[0], ids[k]); uint h = (uint)(lo * 73856093 ^ hi * 19349663 ^ seed * 83492791); h ^= h >> 13; h *= 0x5bd1e995; h ^= h >> 15;
                    double u = (h & 0xFFFF) / 65535.0;
                    double st = u < gone ? 0 : 0.15 + 0.85 * Math.Pow((u - gone) / (1 - gone), 2.2);
                    best = Math.Max(best, st * Line(dist, core * (0.8 + 0.8 * st)));
                    bestP = Math.Max(bestP, st * st * Line(dist, plate * (0.4 + 0.6 * st)));
                }
                o[y * n + x] = (float)best; po[y * n + x] = (float)bestP;
            }
            });
            return o;
        }

        /// <summary>Seamless value-noise fBm in 0..1: base lattice cells, octaves.</summary>
        internal static float[] Fbm(int n, int baseCells, int octaves, int seed) { return FbmXY(n, baseCells, baseCells, octaves, seed); }

        /// <summary>Seamless value-noise fBm in 0..1, cx cells across and cy down at the base octave (cx != cy: drawn out along one axis).</summary>
        internal static float[] FbmXY(int n, int cx0, int cy0, int octaves, int seed)
        {
            var o = new float[n * n]; double amp = 1, tot = 0;
            for (int k = 0; k < octaves; k++)
            {
                int cx = cx0 << k, cy = cy0 << k; var rnd = new Random(seed * 31 + k); var g = new double[cx * cy];
                for (int i = 0; i < g.Length; i++) g[i] = rnd.NextDouble();
                double sx = (double)n / cx, sy = (double)n / cy, a0 = amp;
                Parallel.For(0, n, y =>
                {
                    double v = y / sy; int j0 = (int)v; double fv = v - j0; fv = fv * fv * (3 - 2 * fv); int j1 = (j0 + 1) % cy; j0 %= cy;
                    for (int x = 0; x < n; x++)
                    {
                        double u = x / sx; int i0 = (int)u; double fu = u - i0;
                        fu = fu * fu * (3 - 2 * fu);
                        int i1 = (i0 + 1) % cx; i0 %= cx;
                        double a = g[j0 * cx + i0] * (1 - fu) + g[j0 * cx + i1] * fu, b = g[j1 * cx + i0] * (1 - fu) + g[j1 * cx + i1] * fu;
                        o[y * n + x] += (float)(a0 * (a * (1 - fv) + b * fv));
                    }
                });
                tot += amp; amp *= 0.5;
            }
            for (int i = 0; i < o.Length; i++) o[i] /= (float)tot;
            return o;
        }

        // ------------------------------------------------------------------ BC7 (mode 6) and the DDS container (game-free)

        static readonly int[] W4 = { 0, 4, 9, 13, 17, 21, 26, 30, 34, 38, 43, 47, 51, 55, 60, 64 };

        /// <summary>Game-free: one 4x4 RGBA block (64 bytes) as BC7 mode 6 (16 bytes).</summary>
        internal static void Bc7Block(byte[] px, byte[] outBuf, int at)
        {
            // the principal axis of the 16 colours (RGBA), by a few power iterations
            double[] mean = new double[4];
            for (int p = 0; p < 16; p++) for (int c = 0; c < 4; c++) mean[c] += px[4 * p + c] / 16.0;
            var cov = new double[4, 4];
            for (int p = 0; p < 16; p++) for (int a = 0; a < 4; a++) for (int b = 0; b < 4; b++) cov[a, b] += (px[4 * p + a] - mean[a]) * (px[4 * p + b] - mean[b]);
            double[] ax = { 1, 1, 1, 1 };
            for (int it = 0; it < 8; it++)
            {
                var nx = new double[4]; for (int a = 0; a < 4; a++) for (int b = 0; b < 4; b++) nx[a] += cov[a, b] * ax[b];
                double l = Math.Sqrt(nx[0] * nx[0] + nx[1] * nx[1] + nx[2] * nx[2] + nx[3] * nx[3]); if (l < 1e-9) break;
                for (int a = 0; a < 4; a++) ax[a] = nx[a] / l;
            }
            double tmin = 1e9, tmax = -1e9;
            for (int p = 0; p < 16; p++) { double t = 0; for (int c = 0; c < 4; c++) t += (px[4 * p + c] - mean[c]) * ax[c]; tmin = Math.Min(tmin, t); tmax = Math.Max(tmax, t); }
            var e0 = new int[4]; var e1 = new int[4]; var bestE0 = new int[4]; var bestE1 = new int[4]; var idx = new int[16]; var bestIdx = new int[16];
            long best = long.MaxValue; int bp0 = 0, bp1 = 0;
            for (int p0 = 0; p0 < 2; p0++) for (int p1 = 0; p1 < 2; p1++)
            {
                for (int c = 0; c < 4; c++)
                {
                    e0[c] = Q7(mean[c] + ax[c] * tmin, p0); e1[c] = Q7(mean[c] + ax[c] * tmax, p1);
                }
                long err = 0;
                for (int p = 0; p < 16; p++)
                {
                    long be = long.MaxValue; int bi = 0;
                    for (int k = 0; k < 16; k++)
                    {
                        long e = 0;
                        for (int c = 0; c < 4; c++) { int v = ((64 - W4[k]) * e0[c] + W4[k] * e1[c] + 32) >> 6; int d = v - px[4 * p + c]; e += d * d; }
                        if (e < be) { be = e; bi = k; }
                    }
                    idx[p] = bi; err += be;
                }
                if (err < best) { best = err; bp0 = p0; bp1 = p1; Array.Copy(e0, bestE0, 4); Array.Copy(e1, bestE1, 4); Array.Copy(idx, bestIdx, 16); }
            }
            // the anchor (pixel 0) must have its top index bit clear: swap the endpoints
            if (bestIdx[0] >= 8) { var t = bestE0; bestE0 = bestE1; bestE1 = t; int tp = bp0; bp0 = bp1; bp1 = tp; for (int p = 0; p < 16; p++) bestIdx[p] = 15 - bestIdx[p]; }
            ulong lo = 0, hi = 0; int bit = 0;
            Action<ulong, int> put = (v, nb) => { for (int b = 0; b < nb; b++) { ulong one = (v >> b) & 1; if (bit < 64) lo |= one << bit; else hi |= one << (bit - 64); bit++; } };
            put(1UL << 6, 7);                                                              // mode 6
            for (int c = 0; c < 4; c++) { put((ulong)(bestE0[c] >> 1), 7); put((ulong)(bestE1[c] >> 1), 7); }
            put((ulong)bp0, 1); put((ulong)bp1, 1);
            put((ulong)bestIdx[0], 3); for (int p = 1; p < 16; p++) put((ulong)bestIdx[p], 4);
            for (int b = 0; b < 8; b++) { outBuf[at + b] = (byte)(lo >> (8 * b)); outBuf[at + 8 + b] = (byte)(hi >> (8 * b)); }
        }
        static int Q7(double v, int p) { int q = (int)Math.Round((Math.Max(0, Math.Min(255, v)) - p) / 2.0); q = Math.Max(0, Math.Min(127, q)); return (q << 1) | p; }

        /// <summary>Game-free: a DDS of the game's voxel shape (DX10, BC7, full mips) from an RGBA top level. srgb: the colour (99), else 98.
        /// Mips: the colour averaged in linear light, the normals averaged and made unit again, gloss averaged.</summary>
        internal static byte[] Dds(int n, byte[] rgba, bool srgb, bool normals, bool hq = false)
        {
            var levels = new List<byte[]>(); var sizes = new List<int>();
            var cur = rgba; int s = n;
            while (true) { levels.Add(cur); sizes.Add(s); if (s == 1) break; cur = Down(cur, s, srgb, normals); s /= 2; }
            var ms = new MemoryStream(); var bw = new BinaryWriter(ms);
            bw.Write(0x20534444u); bw.Write(124u); bw.Write(0xA1007u); bw.Write((uint)n); bw.Write((uint)n); bw.Write((uint)(Math.Max(1, n / 4) * Math.Max(1, n / 4) * 16));
            bw.Write(1u); bw.Write((uint)levels.Count); for (int i = 0; i < 11; i++) bw.Write(0u);
            bw.Write(32u); bw.Write(4u); bw.Write(0x30315844u); for (int i = 0; i < 5; i++) bw.Write(0u);       // "DX10"
            bw.Write(0x401008u); for (int i = 0; i < 4; i++) bw.Write(0u);
            bw.Write(srgb ? 99u : 98u); bw.Write(3u); bw.Write(0u); bw.Write(1u); bw.Write(0u);
            for (int l = 0; l < levels.Count; l++)
            {
                int w = sizes[l]; var src = levels[l]; int nb = Math.Max(1, w / 4); var lv = new byte[nb * nb * 16];
                Parallel.For(0, nb, by =>
                {
                    var blk = new byte[64];
                    for (int bx = 0; bx < nb; bx++)
                    {
                        for (int j = 0; j < 4; j++) for (int i = 0; i < 4; i++)
                        {
                            int x = Math.Min(w - 1, bx * 4 + i), y = Math.Min(w - 1, by * 4 + j);
                            for (int c = 0; c < 4; c++) blk[(j * 4 + i) * 4 + c] = src[(y * w + x) * 4 + c];
                        }
                        if (hq) Bc7Hq.Block(blk, lv, (by * nb + bx) * 16); else Bc7Block(blk, lv, (by * nb + bx) * 16);
                    }
                });
                bw.Write(lv);
            }
            bw.Flush(); return ms.ToArray();
        }

        static byte[] Down(byte[] a, int s, bool srgb, bool normals)
        {
            int h = s / 2; var o = new byte[h * h * 4];
            Parallel.For(0, h * h, q =>
            {
                int y = q / h, x = q % h;
                double[] acc = new double[4];
                for (int j = 0; j < 2; j++) for (int i = 0; i < 2; i++)
                {
                    int k = ((2 * y + j) * s + 2 * x + i) * 4;
                    for (int c = 0; c < 4; c++) { double v = a[k + c] / 255.0; if (srgb && c < 3) v = Math.Pow(v, 2.2); if (normals && c < 3) v = v * 2 - 1; acc[c] += v / 4; }
                }
                if (normals) { double l = Math.Sqrt(acc[0] * acc[0] + acc[1] * acc[1] + acc[2] * acc[2]); if (l > 1e-6) for (int c = 0; c < 3; c++) acc[c] = (acc[c] / l + 1) / 2; else { acc[0] = acc[1] = 0.5; acc[2] = 1; } }
                for (int c = 0; c < 4; c++) { double v = acc[c]; if (srgb && c < 3) v = Math.Pow(v, 1 / 2.2); o[(y * h + x) * 4 + c] = B8(v * 255); }
            });
            return o;
        }

        // ------------------------------------------------------------------ the game

        internal static string ColourPath(int v) { return Path.Combine(Dir, Names[v] + "_cm.dds"); }
        internal static string GlossPath(int v) { return Path.Combine(Dir, Names[v] + "_ng.dds"); }
        static string StampPath { get { return Path.Combine(Dir, Name + ".v" + Version); } }
        static bool AllMade() { for (int v = 0; v < Variants; v++) if (!File.Exists(ColourPath(v)) || !File.Exists(GlossPath(v))) return false; return true; }

        static bool _server;
        /// <summary>2026-10-29 (Torch): a dedicated server draws nothing, so it makes no textures, but it must add the SAME materials in the same
        /// order as the players' plugins, or the voxel material numbers differ between the server and the players (their ice would be
        /// another material, or none).</summary>
        internal static void StartServer(string folder)
        {
            Dir = Path.Combine(folder, "Textures", "Voxels"); _server = true;
            try { Directory.CreateDirectory(Dir); } catch (Exception) { }
            _tex = Task.FromResult(0); Note = "a server: the materials without textures";
            Log.Line("lake ice: " + Note);
        }

        /// <summary>Plugin init: the textures are made on a worker (once: kept on disk while Version stays), the variants side by side.</summary>
        internal static void Start(string folder)
        {
            Dir = Path.Combine(folder, "Textures", "Voxels");
            _tex = Task.Run(() =>
            {
                try
                {
                    Directory.CreateDirectory(Dir);
                    if (File.Exists(StampPath) && AllMade()) { Note = "textures made before (" + Dir + ")"; return; }
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    Parallel.For(0, Variants, v =>
                    {
                        byte[] cm, ng; Make(Size, v, out cm, out ng);
                        File.WriteAllBytes(ColourPath(v), Dds(Size, cm, true, false));
                        File.WriteAllBytes(GlossPath(v), Dds(Size, ng, false, true));
                    });
                    File.WriteAllText(StampPath, "Hopeless Water lake ice textures, version " + Version);
                    Note = Variants + " materials' textures made in " + sw.Elapsed.TotalSeconds.ToString("0.0") + " s (" + Dir + ")";
                }
                catch (Exception ex) { Note = "textures FAILED: " + ex.Message; Log.Line("lake ice: " + ex); }
                Log.Line("lake ice: " + Note);
            });
        }

        /// <summary>Harmony prefix on MyDefinitionManager.InitVoxelMaterials: our material joins the game's before they are numbered and sent
        /// to the renderer -- loaded by the game's own LoadVoxelMaterials from an .sbc we write.</summary>
        internal static void BeforeInitVoxelMaterials(object __instance)
        {
            try
            {
                if (_tex == null) return;
                if (!_tex.Wait(TimeSpan.FromSeconds(300))) { Note = "textures not ready in 300 s: not added"; Log.Line("lake ice: " + Note); return; }
                if (!_server && !AllMade()) return;
                var t = __instance.GetType(); const BindingFlags F = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                var set = t.GetProperty("m_definitions", F).GetValue(__instance);
                var byName = (System.Collections.IDictionary)set.GetType().GetField("m_voxelMaterialsByName", F).GetValue(set);
                if (byName.Contains(Name)) return;
                string sbc = Path.Combine(Dir, Name + ".sbc");
                File.WriteAllText(sbc, Sbc());
                var listType = typeof(List<>).MakeGenericType(typeof(VRage.Game.MyVoxelMaterialDefinition));
                var list = (System.Collections.IList)Activator.CreateInstance(listType);
                t.GetMethod("LoadVoxelMaterials", F).Invoke(__instance, new object[] { sbc, VRage.Game.MyModContext.BaseGame, list });
                foreach (VRage.Game.MyVoxelMaterialDefinition d in list) byName[d.Id.SubtypeName] = d;
                Note = "added to the game's voxel materials (" + list.Count + ")";
                Log.Line("lake ice: " + Note);
            }
            catch (Exception ex) { Note = "not added: " + ex.Message; Log.Line("lake ice: could not add the material -- " + ex); }
        }

        static string Sbc()
        {
            var sb = new System.Text.StringBuilder();
            sb.Append(@"<?xml version=""1.0""?>
<Definitions xmlns:xsi=""http://www.w3.org/2001/XMLSchema-instance"" xmlns:xsd=""http://www.w3.org/2001/XMLSchema"">
  <VoxelMaterials>
");
            string[] keys = { "#18222C", "#1A242E", "#B4BEC8", "#AEB8C2", "#0E161E", "#727A82" };
            for (int v = 0; v < Variants; v++) sb.Append(SbcMaterial(Names[v], ColourPath(v), GlossPath(v), IsSnow(v), keys[v]));
            sb.Append(@"  </VoxelMaterials>
</Definitions>");
            return sb.ToString();
        }

        /// <summary>One material. Snow ice: footsteps and particles of snow (MaterialTypeName Snow), grippier (friction 0.3, clear ice 0.1);
        /// all mine to Ice.</summary>
        static string SbcMaterial(string name, string cm, string ng, bool snow, string key)
        {
            string add = @"Textures\Voxels\IceEuropa_add.dds";
            return @"    <VoxelMaterial xsi:type=""MyObjectBuilder_Dx11VoxelMaterialDefinition"">
      <Id><TypeId>VoxelMaterialDefinition</TypeId><SubtypeId>" + name + @"</SubtypeId></Id>
      <SpawnsInAsteroids>false</SpawnsInAsteroids>
      <MaterialTypeName>" + (snow ? "Snow" : "Ice") + @"</MaterialTypeName>
      <MinedOre>Ice</MinedOre>
      <MinedOreRatio>5</MinedOreRatio>
      <CanBeHarvested>true</CanBeHarvested>
      <IsRare>false</IsRare>
      <VoxelHandPreview>Textures\Voxels\IceEuropa_Thumbnail.dds</VoxelHandPreview>
      <ColorMetalXZnY>" + cm + @"</ColorMetalXZnY>
      <NormalGlossXZnY>" + ng + @"</NormalGlossXZnY>
      <ExtXZnY>" + add + @"</ExtXZnY>
      <ColorMetalXZnYFar1>" + cm + @"</ColorMetalXZnYFar1>
      <NormalGlossXZnYFar1>" + ng + @"</NormalGlossXZnYFar1>
      <ExtXZnYFar1>" + add + @"</ExtXZnYFar1>
      <ColorMetalXZnYFar2>" + cm + @"</ColorMetalXZnYFar2>
      <NormalGlossXZnYFar2>" + ng + @"</NormalGlossXZnYFar2>
      <ExtXZnYFar2>" + add + @"</ExtXZnYFar2>
      <SimpleTilingSetup>
        <InitialScale>32</InitialScale>
        <ScaleMultiplier>4</ScaleMultiplier>
        <InitialDistance>400</InitialDistance>
        <DistanceMultiplier>4</DistanceMultiplier>
        <TilingScale>0</TilingScale>
        <ExtDetailScale>0.005</ExtDetailScale>
        <Far1Distance>500</Far1Distance>
        <Far2Distance>500</Far2Distance>
        <Far1Scale>300</Far1Scale>
        <Far2Scale>3000</Far2Scale>
        <Far3Distance>50000</Far3Distance>
      </SimpleTilingSetup>
      <InitialScale>16</InitialScale>
      <ScaleMultiplier>2</ScaleMultiplier>
      <InitialDistance>200</InitialDistance>
      <DistanceMultiplier>2</DistanceMultiplier>
      <TilingScale>0</TilingScale>
      <ExtDetailScale>0.005</ExtDetailScale>
      <Far1Distance>500</Far1Distance>
      <Far2Distance>1500</Far2Distance>
      <Far1Scale>1000</Far1Scale>
      <Far2Scale>4000</Far2Scale>
      <Far3Distance>50000</Far3Distance>
      <Far3Color><X>" + (snow ? "0.62" : "0.09") + "</X><Y>" + (snow ? "0.66" : "0.13") + "</Y><Z>" + (snow ? "0.70" : "0.17") + @"</Z><W>1.0</W></Far3Color>
      <Friction>" + (snow ? "0.3" : "0.1") + @"</Friction>
      <Restitution>" + (snow ? "0.3" : "0.9") + @"</Restitution>
      <ColorKey Hex=""" + key + @"""/>
    </VoxelMaterial>
";
        }
    }
}
