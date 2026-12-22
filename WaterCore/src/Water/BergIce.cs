// 2026-11-07 OUR OWN ICEBERG ICE TEXTURES (owner: "I would like custom textures like we made for ice before, but more suitible ones for
// icebergs. I liked the reflections that showed up on the ones you made before"; "as highly detailed and high quality"; "use the browser to
// study what real glacier ice looks like"). Made by the plugin's code as LakeIce makes the lake ice (procedural, seamless, BC7, 12 mips, the
// game's voxel texture shape -- LakeIce.Dds), for the iceberg generator's palette (worlds/Iceberg.cs).
//
// WHAT THE PHOTOGRAPHS SHOW (Wikimedia Commons, studied 2026-11-07 in the browser; colours sampled from them, see each variant):
//   [P1] Detalle_iceberg_1.jpg        weathered white ice beside bubbly bright ice: blotchy blue patches, sparkling bubble specks, blue veins
//   [P2] Detalle_iceberg_7.jpg        a melted face: scallops 0.2-0.5 m drawn out sideways, sharp crests, long dark-blue hairline cracks,
//                                      fine parallel layer lines
//   [P3] Detalle_iceberg_8.jpg        big asymmetric scallops, overlapping cusps all facing one way, glossy wet ridges, thin blue layers
//   [P4] Detalle_iceberg_11.jpg       vertical runnels down a wall; a honeycomb of small dimples on the top
//   [P5] A_look_inside_an_iceberg_(2), Liefdefjord, Svalbard.jpg   the waterline: milky blue-grey, smooth, wet, cloudy bubble wisps,
//                                      faint brown debris streaks, small pits
//   [P6] Iceberg_01.jpg               weathered white surface: granular, crumbly, chips, thin dark-blue cracks, matte
//   [P7] Glacier_BlueCrystals.JPG     clear blue (teal) ice: translucent, faint layer stripes, white fractured faces
//   [P8] Buiobuione_-_Greenland_-_Iceberg_detail.jpg   smooth rounded washed faces with parallel blue veins
//   [P9] Mendenhall_Iceberg_with_Moraine_22.jpg        debris on and in the ice: dark grey-brown layers, stones
//   [P10] Blocks_of_ice_in_Jokulsarlon.jpg            debris bands: wavy dark brown-grey to black layers in clear black ice; washed
//                                      faces hammered with small scallops (2-5 cm), a glint on each
//   [P11] Clacial_ice_on_black_beach (Jokulsarlon)     glassy clear blue ice, facets
//   [P12] Black_ice_growler_upernavik_2007-07-07.jpg  a clear (black) growler covered in a honeycomb of 5-10 cm scallops, a bright
//                                      specular glint in every cup -- the reflections the owner liked
// Sampled means (sRGB, the photo's whole lit region, so light is in them -- used for HUE and for ORDER of brightness only):
//   white P1 154 195 220, P6 129 175 206; washed P3 134 163 187, P2 105 141 183; clear blue P11 168 205 219, P7 120 152 156;
//   black growler P12 85 101 91; debris band P10 150 136 102; waterline wall P5 116 145 164.
// Research for the forms: scallop length goes inversely with the flow's speed (Curl 1974, the caves note; ice: Bushuk, Holland, Stanton,
// Stern &amp; Gray 2019, J. Fluid Mech. 873, 942: ice scallops in flowing water, a few cm at lab speeds); bubbles make glacier ice white and
// clear ice blue (Warren 2019, "Optical properties of ice and snow", Phil. Trans. R. Soc. A 377, 20180161); debris bands are the basal ice
// layer, stratified, from the glacier's bed (Knight 1997, Quat. Sci. Rev. 16, 975).
// GAME CHOICE: the albedo levels (photos carry their light): white 0.47 (inside clean ice's 0.34-0.51, Cuffey & Paterson 2010 table 5.2), washed 0.42, blue 0.30, black clear ice 0.10 (linear), from the
// order the photos give and the game's own Ice (IceEuropa, 150 178 192); TileM 16 m (128 pixels a metre, 7.8 mm a pixel).
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;

namespace HopelessWater
{
    internal static class BergIce
    {
        internal const int Size = 2048, Version = 1;
        /// <summary>World metres one texture covers at the near distance (the textures are made for it: 128 pixels a metre).</summary>
        internal const double TileM = 16;
        internal const int White = 0, Blue = 1, Dirty = 2, Washed = 3, Variants = 4;
        internal static readonly string[] Names = { "HopelessBergWhite", "HopelessBergBlue", "HopelessBergDirty", "HopelessBergWashed" };
        internal static readonly System.Collections.Concurrent.ConcurrentDictionary<string, double> Laps = new System.Collections.Concurrent.ConcurrentDictionary<string, double>();

        static double Smooth(double a, double b, double x) { return LakeIce.Smooth(a, b, x); }
        static byte B8(double v) { return LakeIce.B8(v); }
        static double Frac(double v) { return v - Math.Floor(v); }
        static uint Hash(int x, int y, int s) { uint h = (uint)(x * 73856093 ^ y * 19349663 ^ s * 83492791); h ^= h >> 13; h *= 0x5bd1e995; h ^= h >> 15; return h; }
        static double H01(int x, int y, int s) { return (Hash(x, y, s) & 0xFFFFFF) / 16777215.0; }

        /// <summary>Seamless cells (jittered lattice, cx across, cy down: cx != cy draws them out): per pixel F1, F2 (pixels) and the nearest
        /// site's id and its offset (dx, dy) from the pixel. stretch: the x distance is multiplied by it on the -x side (asymmetric cups,
        /// [P3]: the steep side faces the flow).</summary>
        static void Cells(int n, int cx, int cy, int seed, float[] wx, float[] wy, double warp, double asym, out float[] f1, out float[] f2, out int[] id, out float[] ox)
        {
            var rnd = new Random(seed); int N = cx * cy; var sx = new double[N]; var sy = new double[N];
            double csx = (double)n / cx, csy = (double)n / cy;
            for (int j = 0; j < cy; j++) for (int i = 0; i < cx; i++) { sx[j * cx + i] = (i + 0.08 + 0.84 * rnd.NextDouble()) * csx; sy[j * cx + i] = (j + 0.08 + 0.84 * rnd.NextDouble()) * csy; }
            var a1 = new float[n * n]; var a2 = new float[n * n]; var ai = new int[n * n]; var ax = new float[n * n];
            Parallel.For(0, n, y =>
            {
                for (int x = 0; x < n; x++)
                {
                    int p = y * n + x;
                    double X = x + (wx == null ? 0 : (wx[p] - 0.5) * 2 * warp), Y = y + (wy == null ? 0 : (wy[p] - 0.5) * 2 * warp);
                    int ci = (int)Math.Floor(X / csx), cj = (int)Math.Floor(Y / csy);
                    double d1 = 1e30, d2 = 1e30, bx = 0; int bid = 0;
                    for (int dj = -2; dj <= 2; dj++) for (int di = -2; di <= 2; di++)
                    {
                        int ii = ci + di, jj = cj + dj, wi = ((ii % cx) + cx) % cx, wj = ((jj % cy) + cy) % cy, k = wj * cx + wi;
                        double qx = sx[k] + (ii - wi) * csx - X, qy = sy[k] + (jj - wj) * csy - Y;
                        double ex = qx > 0 ? qx * asym : qx;                                 // the site to the +x: the cup's far wall is steeper
                        double d = Math.Sqrt(ex * ex + qy * qy);
                        if (d < d1) { d2 = d1; d1 = d; bid = k; bx = qx; } else if (d < d2) d2 = d;
                    }
                    a1[p] = (float)d1; a2[p] = (float)d2; ai[p] = bid; ax[p] = (float)bx;
                }
            });
            f1 = a1; f2 = a2; id = ai; ox = ax;
        }

        /// <summary>Scallop height (pixels, negative down) from cells: a cup, deepest near its site, a sharp crest where two cups meet
        /// ([P2] [P3] [P12]). depth in pixels. Returns also the crest (0..1, 1 on the crest line).</summary>
        static void Scallops(float[] f1, float[] f2, int[] id, int seed, double depth, double vary, double rc, float[] h, float[] crest, double weight)
        {
            Parallel.For(0, h.Length, p =>
            {
                double d1 = f1[p], d2 = f2[p], t = d1 / Math.Max(1e-6, 0.5 * (d1 + d2));       // 0 at the site, 1 on the crest
                double dep = depth * (1 - vary + vary * 2 * ((Hash(id[p], 7, seed) & 0xFFFF) / 65535.0));
                double q = d1 / rc, cup = Math.Max(0, 1 - q * q);                              // a round bowl (a paraboloid); bowls meet in sharp crests
                h[p] += (float)(-dep * cup * weight);
                double c = Smooth(0.9, 1.0, t) * 0.7; if (c * weight > crest[p]) crest[p] = (float)(c * weight);
            });
        }

        /// <summary>Game-free: the colour (sRGB, metal 0) and normal + gloss of one variant, n x n, seamless, for a TileM-metre tile. RGBA bytes,
        /// rows from the top. Every feature is sized in metres and turned into pixels here.</summary>
        internal static void Make(int n, int variant, out byte[] cmOut, out byte[] ngOut)
        {
            var cm = new byte[n * n * 4]; var ng = new byte[n * n * 4];
            var height = new float[n * n]; var gloss = new float[n * n]; var crest = new float[n * n];
            var lap = System.Diagnostics.Stopwatch.StartNew(); Action<string> Lap = k => { Laps[k] = (Laps.ContainsKey(k) ? Laps[k] : 0) + lap.Elapsed.TotalSeconds; lap.Restart(); };
            double m = n / TileM;                                                             // pixels a metre
            int sd = 5000 + 1000 * variant;
            var wx = LakeIce.Fbm(n, 8, 4, 11 + sd); var wy = LakeIce.Fbm(n, 8, 4, 12 + sd);
            // tone at three scales (bubble clouds, the ice's depth), and the layers: thin parallel lines drawn out along x ([P2] [P7] [P8])
            var micro = LakeIce.Fbm(n, 512, 2, 27 + sd);   // 3 cm grain: the finest relief a 4x4 BC7 block keeps (per-pixel noise lost 5-8 dB of the normals, measured)
            var tone = LakeIce.Fbm(n, 2, 5, 21 + sd); var mottle = LakeIce.Fbm(n, 8, 5, 22 + sd); var fine = LakeIce.Fbm(n, 64, 3, 23 + sd);
            var layer = LakeIce.FbmXY(n, 2, 4, 4, 24 + sd); var layerW = LakeIce.Fbm(n, 3, 3, 25 + sd); var blotF = LakeIce.FbmXY(n, 3, 10, 5, 26 + sd);
            Lap("tone + layers");
            // long hairline cracks, dark blue ([P2] [P6]); a few, 3-12 m, thin
            float[] crackPlate; var cracks = LakeIce.Wandering(n, variant == Washed ? 7 : 5, 31 + sd, 3 * m, 12 * m, 0.006 * m, 0.05 * m, out crackPlate);
            Lap("cracks");
            // grains of the ice (old glacier ice: crystals of a few cm), seen as a faint mosaic where the surface melts along their boundaries
            float[] gPlate; var grains = LakeIce.Voronoi(n, (int)(TileM / 0.06), 41 + sd, wx, wy, 0.01 * m, 0.35, 0.0035 * m, 0.012 * m, out gPlate);
            Lap("grains");
            // scallops, two scales (the big melt cups and the small wave-hammered ones)
            float[] s1a, s1b, s2a, s2b, ox1, ox2; int[] i1, i2;
            bool washed = variant == Washed, blue = variant == Blue, dirty = variant == Dirty, white = variant == White;
            double bigM = washed ? 0.38 : blue ? 0.55 : 0.6, smallM = washed ? 0.07 : 0.05;
            Cells(n, (int)Math.Round(TileM / bigM), (int)Math.Round(TileM / (bigM * 0.62)), 51 + sd, wx, wy, 0.08 * m, washed ? 1.9 : 1.4, out s1a, out s1b, out i1, out ox1);
            Cells(n, (int)Math.Round(TileM / smallM), (int)Math.Round(TileM / (smallM * 0.8)), 52 + sd, null, null, 0, 1.3, out s2a, out s2b, out i2, out ox2);
            var where = LakeIce.Fbm(n, 4, 4, 53 + sd);                                           // which parts carry which scallops
            Lap("scallop cells");
            // the bubbles: specks in bubbly ice (sparkle in the sun: a glint and a tiny bump), none in clear ice
            // the debris (dirty): wavy stratified bands, grit, a few stones
            var bandWarp = LakeIce.FbmXY(n, 2, 6, 4, 61 + sd);
            Lap("debris fields");

            // ---- the relief first (pixels), so the colour can follow it
            double rc1 = 0.75 * n / Math.Round(TileM / bigM), rc2 = 0.75 * n / Math.Round(TileM / smallM);
            if (washed) { Scallops(s1a, s1b, i1, 71, 0.07 * m, 0.4, rc1, height, crest, 1.0); }
            for (int p = 0; p < n * n; p++)
            {
                double wv = where[p];
                double wBig = washed ? 0 : blue ? 0.6 * Smooth(0.45, 0.65, wv) : white ? 0.35 * Smooth(0.55, 0.75, wv) : 0.3 * Smooth(0.5, 0.7, wv);
                double wSmall = washed ? 0.6 + 0.4 * Smooth(0.3, 0.7, wv) : blue ? 0.8 * Smooth(0.3, 0.6, 1 - wv) : dirty ? 0.6 : 0.15;
                double t1 = s1a[p] / Math.Max(1e-6, 0.5 * (s1a[p] + s1b[p])), t2 = s2a[p] / Math.Max(1e-6, 0.5 * (s2a[p] + s2b[p]));
                double dep1 = 0.06 * m * (0.6 + 0.8 * ((Hash(i1[p], 3, 71 + sd) & 0xFFFF) / 65535.0));
                double dep2 = 0.012 * m * (0.6 + 0.8 * ((Hash(i2[p], 5, 72 + sd) & 0xFFFF) / 65535.0));
                double q1 = s1a[p] / rc1, q2 = s2a[p] / rc2;
                height[p] += (float)(-dep1 * Math.Max(0, 1 - q1 * q1) * wBig - dep2 * Math.Max(0, 1 - q2 * q2) * wSmall);
                double c2 = Smooth(0.85, 1.0, t2) * wSmall, c1 = Smooth(0.82, 1.0, t1) * wBig; double c = Math.Max(Math.Max(c1, 0.25 * c2), crest[p]); crest[p] = (float)c;      // the small cups barely show in the colour
            }
            Lap("relief");

            Parallel.For(0, n, y =>
            {
                for (int x = 0; x < n; x++)
                {
                    int p = y * n + x;
                    double t = tone[p], mo = mottle[p], f = fine[p], cr = crest[p];
                    // layer lines ([P2] [P7] [P8]): thin lines where the drawn-out field crosses a level; some blue, some white
                    double lv = (y / m + (layer[p] - 0.5) * 1.6) / 0.11; double lf = Frac(lv), lw = 0.05 + 0.08 * layerW[p], ln = Math.Exp(-Math.Pow(Math.Min(lf, 1 - lf) / lw, 2)) * (H01((int)Math.Floor(lv), 3, sd) < 0.22 ? 1 : 0.08);
                    int band = (int)Math.Floor(lv); bool blueLayer = H01(band, 1, sd) < 0.35;
                    double crk = Math.Max(cracks[p], 0.0), crP = crackPlate[p], gr = grains[p];
                    double R, G, B, gl, h = height[p];
                    uint hh = Hash(x, y, 99 + sd); double u = (hh & 0xFFFF) / 65535.0, u2 = ((hh >> 16) & 0xFFFF) / 65535.0;
                    if (white)
                    {   // weathered bubbly ice ([P1] [P6]): blue-white, a granular crust, blotchy blue where bubble-poor, sparkling specks
                        double blot = 0.75 * Smooth(0.5, 0.8, 0.55 * blotF[p] + 0.3 * mo + 0.15 * t);                       // bubble-poor patches show blue
                        double crust = 0.5 + 0.5 * f;
                        R = 158 + 18 * (crust - 0.5) - 62 * blot; G = 188 + 14 * (crust - 0.5) - 34 * blot; B = 206 + 10 * (crust - 0.5) - 10 * blot;   // linear luminance about 0.47: clean glacier ice 0.34-0.51 (Cuffey & Paterson 2010, The Physics of Glaciers, table 5.2)
                        double v = 1 - 0.06 * cr; R *= v; G *= v; B *= v;
                        gl = 0.30 + 0.10 * blot - 0.08 * f;                                        // matte crust ([P6]); glazed where bluer
                        h += (float)(0.0035 * m * (f - 0.5) + 0.0025 * m * (micro[p] - 0.5) + 0.0006 * m * gPlate[p]);     // granular, mm-scale
                        if (u2 > 0.985) { double s = (u2 - 0.985) / 0.015; R += (250 - R) * s; G += (252 - G) * s; B += (255 - B) * s; gl = Math.Max(gl, 0.92); }   // bubble glints
                        R += (150 - R) * 0.07 * gr; G += (182 - G) * 0.07 * gr; B += (206 - B) * 0.07 * gr;          // grain boundaries, faint
                        if (blueLayer) { R += (96 - R) * 0.5 * ln; G += (150 - G) * 0.5 * ln; B += (196 - B) * 0.5 * ln; } else { R += 10 * ln; G += 8 * ln; B += 5 * ln; }
                    }
                    else if (blue)
                    {   // clear blue ice ([P7] [P11] [P8]): translucent blue-teal, deeper and lighter in clouds, milky wisps of bubbles, glassy
                        double deep = 0.55 * t + 0.3 * mo + 0.15 * f;
                        R = 64 + 46 * deep; G = 128 + 44 * deep; B = 162 + 34 * deep;
                        double wisp = Smooth(0.55, 0.9, 0.6 * blotF[p] + 0.3 * mo + 0.1 * f) * 0.30;   // 2026-11-07: bubble-rich layers, soft and drawn out along the layering ([P7]), not puffs
                        R += (190 - R) * wisp; G += (215 - G) * wisp; B += (228 - B) * wisp;
                        gl = 0.93 - 0.25 * wisp - 0.05 * cr;
                        if (blueLayer) { R += (40 - R) * 0.35 * ln; G += (100 - G) * 0.35 * ln; B += (150 - B) * 0.35 * ln; } else { R += (200 - R) * 0.4 * ln; G += (222 - G) * 0.4 * ln; B += (232 - B) * 0.4 * ln; }
                        R += (170 - R) * 0.05 * gr; G += (205 - G) * 0.05 * gr; B += (222 - B) * 0.05 * gr;
                        h += (float)(0.0008 * m * (f - 0.5));
                    }
                    else if (washed)
                    {   // wave- and melt-scalloped ([P2] [P3] [P5] [P10] [P12]): blue-grey cups, wet and glossy, the crests whiter and duller
                        double deep = 0.6 * t + 0.4 * mo;
                        R = 132 + 26 * deep; G = 164 + 22 * deep; B = 186 + 18 * deep;
                        double cupIn = 1 - cr;                                                     // inside a cup: smoother, a touch bluer
                        R -= 14 * cupIn * (1 - deep); G -= 6 * cupIn * (1 - deep);
                        R += (186 - R) * 0.22 * cr; G += (208 - G) * 0.22 * cr; B += (222 - B) * 0.22 * cr;
                        double wisp = Smooth(0.6, 0.8, mo) * 0.35; R += (184 - R) * wisp; G += (206 - G) * wisp; B += (218 - B) * wisp;
                        gl = 0.88 - 0.22 * cr - 0.04 * f;                                         // the glint in every cup ([P12])
                        if (blueLayer) { R += (88 - R) * 0.45 * ln; G += (140 - G) * 0.45 * ln; B += (182 - B) * 0.45 * ln; }
                        double brown = Smooth(0.86, 0.95, layerW[p] + 0.1 * (t - 0.5)) * ln;      // faint debris streaks ([P5])
                        R += (138 - R) * 0.4 * brown; G += (128 - G) * 0.4 * brown; B += (112 - B) * 0.4 * brown;
                        h += (float)(0.002 * m * cr * (micro[p] - 0.5));
                    }
                    else
                    {   // debris bands ([P9] [P10]): clear dark ice between wavy stratified sediment layers, grit, stones
                        double deep = 0.6 * t + 0.4 * mo;
                        R = 70 + 50 * deep; G = 92 + 50 * deep; B = 104 + 46 * deep;               // clear ice: dark, the depth through it
                        double bv = (y + (bandWarp[p] - 0.5) * 2.4 * m + (layer[p] - 0.5) * 0.8 * m) / m;   // metres down the tile, folded at two scales
                        double sed = 0;
                        for (int k = 0; k < 3; k++)
                        {
                            double sp = k == 0 ? 0.9 : k == 1 ? 0.37 : 0.13, th = k == 0 ? 0.22 : k == 1 ? 0.06 : 0.015;
                            double q = bv / sp; int bi = (int)Math.Floor(q); double fq = q - bi;
                            double keep = H01(bi, k, 61 + sd); if (keep < 0.45) continue;
                            double w = th / sp * (0.3 + keep) * (0.4 + 1.2 * layerW[p]), e = Smooth(0, 0.3 * w, fq) * (1 - Smooth(w, w * 2.2, fq));
                            sed = Math.Max(sed, e * (k == 0 ? 1.0 : k == 1 ? 0.8 : 0.55) * (0.6 + 0.4 * mo));
                        }
                        double grit = u2 > 0.93 - 0.25 * sed ? 1 : 0;
                        double dark = 0.4 + 0.6 * H01((int)Math.Floor(bv / 0.37), 9, sd);
                        double sR = 108 - 40 * dark, sG = 96 - 38 * dark, sB = 78 - 30 * dark;     // grey-brown to near black ([P10])
                        R += (sR - R) * sed; G += (sG - G) * sed; B += (sB - B) * sed;
                        R += (46 - R) * 0.6 * grit * (0.3 + sed); G += (42 - G) * 0.6 * grit * (0.3 + sed); B += (38 - B) * 0.6 * grit * (0.3 + sed);
                        R += (190 - R) * 0.35 * cr; G += (206 - G) * 0.35 * cr; B += (214 - B) * 0.35 * cr;
                        gl = 0.80 - 0.45 * sed - 0.3 * cr - 0.2 * grit;
                        h += (float)(0.004 * m * sed * (f - 0.3) + 0.004 * m * sed * (micro[p] - 0.5) + 0.0015 * m * grit);
                    }
                    // the long cracks: a dark blue line with a faint white rim (a fresh face) and a groove
                    R += (52 - R) * 0.75 * crk; G += (104 - G) * 0.75 * crk; B += (160 - B) * 0.75 * crk;
                    R += 12 * crP; G += 10 * crP; B += 6 * crP; h -= (float)(0.004 * m * crk);
                    gl = Math.Max(0.12, Math.Min(0.98, gl + 0.1 * crk));
                    cm[4 * p] = B8(R); cm[4 * p + 1] = B8(G); cm[4 * p + 2] = B8(B); cm[4 * p + 3] = 0;
                    height[p] = (float)h; gloss[p] = (float)gl;
                }
            });
            Lap("colour");
            // normals from the height (pixels): the slope per pixel, exactly (central difference / 2), as LakeIce
            Parallel.For(0, n, y =>
            {
                for (int x = 0; x < n; x++)
                {
                    int i = y * n + x;
                    double hx = height[y * n + (x + 1) % n] - height[y * n + (x + n - 1) % n], hy = height[((y + 1) % n) * n + x] - height[((y + n - 1) % n) * n + x];
                    double sx = -hx * 0.5, sy = -hy * 0.5, l = Math.Sqrt(sx * sx + sy * sy + 1);
                    ng[4 * i] = B8(128 + 127 * sx / l); ng[4 * i + 1] = B8(128 + 127 * sy / l); ng[4 * i + 2] = B8(128 + 127 / l);
                    ng[4 * i + 3] = B8(255 * gloss[i]);
                }
            });
            Lap("normals");
            cmOut = cm; ngOut = ng;
        }
            // ------------------------------------------------------------------ the game (2026-11-07: the four materials in the game, as LakeIce)

        internal static string Dir, Note = "not started";
        static Task _tex; static bool _server;
        internal static string ColourPath(int v) { return Path.Combine(Dir, Names[v] + "_cm.dds"); }
        internal static string GlossPath(int v) { return Path.Combine(Dir, Names[v] + "_ng.dds"); }
        static string StampPath { get { return Path.Combine(Dir, Names[0] + ".v" + Version); } }
        static bool AllMade() { for (int v = 0; v < Variants; v++) if (!File.Exists(ColourPath(v)) || !File.Exists(GlossPath(v))) return false; return true; }
        /// <summary>The seconds the game's material load waits for the textures on the first start (they are kept on disk after it).
        /// Measured: the four take about 6 min on 2 cores here (BergIceCheck); a player's PC has more cores.</summary>
        internal const int WaitS = 900;

        /// <summary>A dedicated server: no textures, but the SAME materials in the same order as the players' (else the voxel material
        /// numbers differ between the server and the players).</summary>
        internal static void StartServer(string folder)
        {
            Dir = Path.Combine(folder, "Textures", "Voxels"); _server = true;
            try { Directory.CreateDirectory(Dir); } catch (Exception) { }
            _tex = Task.FromResult(0); Note = "a server: the materials without textures";
            Log.Line("berg ice: " + Note);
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
                        File.WriteAllBytes(ColourPath(v), LakeIce.Dds(Size, cm, true, false, true));
                        File.WriteAllBytes(GlossPath(v), LakeIce.Dds(Size, ng, false, true, true));
                    });
                    File.WriteAllText(StampPath, "Hopeless Waters iceberg ice textures, version " + Version);
                    Note = Variants + " materials' textures made in " + sw.Elapsed.TotalSeconds.ToString("0.0") + " s (" + Dir + ")";
                }
                catch (Exception ex) { Note = "textures FAILED: " + ex.Message; Log.Line("berg ice: " + ex); }
                Log.Line("berg ice: " + Note);
            });
        }

        /// <summary>Harmony prefix on MyDefinitionManager.InitVoxelMaterials (after LakeIce's): the four join the game's materials before they
        /// are numbered, loaded by the game's own LoadVoxelMaterials from an .sbc we write.</summary>
        internal static void BeforeInitVoxelMaterials(object __instance)
        {
            try
            {
                if (_tex == null) return;
                if (!_tex.IsCompleted) Log.Line("berg ice: the game waits for the textures (first start only)");
                if (!_tex.Wait(TimeSpan.FromSeconds(WaitS))) { Note = "textures not ready in " + WaitS + " s: not added"; Log.Line("berg ice: " + Note); return; }
                if (!_server && !AllMade()) { Note = "textures missing: not added"; Log.Line("berg ice: " + Note); return; }
                var t = __instance.GetType(); const BindingFlags F = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                var set = t.GetProperty("m_definitions", F).GetValue(__instance);
                var byName = (System.Collections.IDictionary)set.GetType().GetField("m_voxelMaterialsByName", F).GetValue(set);
                if (byName.Contains(Names[0])) return;
                string sbc = Path.Combine(Dir, "HopelessBergIce.sbc");
                File.WriteAllText(sbc, Sbc());
                var listType = typeof(List<>).MakeGenericType(typeof(VRage.Game.MyVoxelMaterialDefinition));
                var list = (System.Collections.IList)Activator.CreateInstance(listType);
                t.GetMethod("LoadVoxelMaterials", F).Invoke(__instance, new object[] { sbc, VRage.Game.MyModContext.BaseGame, list });
                foreach (VRage.Game.MyVoxelMaterialDefinition d in list) byName[d.Id.SubtypeName] = d;
                Note = "added to the game's voxel materials (" + list.Count + ")";
                Log.Line("berg ice: " + Note);
            }
            catch (Exception ex) { Note = "not added: " + ex.Message; Log.Line("berg ice: could not add the materials -- " + ex); }
        }

        // Far3Color (the colour seen from far away): each texture's MEASURED linear mean (the 2048 px colour maps, 2026-11-07).
        static readonly string[] Far = { "0.343 0.509 0.629", "0.112 0.329 0.474", "0.099 0.131 0.145", "0.267 0.424 0.554" };
        // GAME CHOICE: the white top is weathered, granular ice (friction 0.3, as the lake's snow ice); the others are wet glassy ice (0.1).
        static readonly string[] Friction = { "0.3", "0.1", "0.2", "0.1" }, Restitution = { "0.3", "0.9", "0.5", "0.9" };   // restitution as LakeIce (snow 0.3, clear 0.9)
        static readonly string[] Keys = { "#9BB4C4", "#3E6E8A", "#2E3436", "#7E9AB0" };

        static string Sbc()
        {
            var sb = new System.Text.StringBuilder();
            sb.Append("<?xml version=\"1.0\"?>\n<Definitions xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xmlns:xsd=\"http://www.w3.org/2001/XMLSchema\">\n  <VoxelMaterials>\n");
            for (int v = 0; v < Variants; v++) sb.Append(SbcMaterial(v));
            sb.Append("  </VoxelMaterials>\n</Definitions>");
            return sb.ToString();
        }

        /// <summary>One material, as LakeIce's: mines to Ice; the near tile is TileM (StandardTiling InitialScale x the shader's
        /// TILING_MULTIPLIER 2, LakeIce's note), so InitialScale = TileM / 2.</summary>
        static string SbcMaterial(int v)
        {
            string cm = ColourPath(v), ng = GlossPath(v), add = @"Textures\Voxels\IceEuropa_add.dds"; var f = Far[v].Split(' ');
            string near = (TileM / 2).ToString(System.Globalization.CultureInfo.InvariantCulture), simple = TileM.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return @"    <VoxelMaterial xsi:type=""MyObjectBuilder_Dx11VoxelMaterialDefinition"">
      <Id><TypeId>VoxelMaterialDefinition</TypeId><SubtypeId>" + Names[v] + @"</SubtypeId></Id>
      <SpawnsInAsteroids>false</SpawnsInAsteroids>
      <MaterialTypeName>Ice</MaterialTypeName>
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
        <InitialScale>" + simple + @"</InitialScale>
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
      <InitialScale>" + near + @"</InitialScale>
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
      <Far3Color><X>" + f[0] + "</X><Y>" + f[1] + "</Y><Z>" + f[2] + @"</Z><W>1.0</W></Far3Color>
      <Friction>" + Friction[v] + @"</Friction>
      <Restitution>" + Restitution[v] + @"</Restitution>
      <ColorKey Hex=""" + Keys[v] + @"""/>
    </VoxelMaterial>
";
        }
    }
}
