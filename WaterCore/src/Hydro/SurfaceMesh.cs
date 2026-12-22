// THE SURFACE TO DRAW, from the columns. Game-free (test/LookCheck).
//
// Corners of the column grid, every 'stride' columns. A corner's height is the mean water surface of the
// DRAWN columns touching it: a column is drawn when it holds at least DrawMin of water. Thinner than that
// is a wet film on the ground (the run of 2026-10-16 left 3-8 cm films over whole hillsides), drawn as
// nothing -- 2 cm is CHOSEN, not measured.
//
// THE SHORE, as Cities: Skylines 1 draws it (technique only, read from its IL): the surface is carried one
// corner past the last water, into the bank, at the water's own level but never above the ground there
// (the ground less Sink), so the bank cuts it and the line where water meets ground is drawn by the depth
// test, exactly where it is, with the shader's soft edge on it. An extended corner has no slope of its
// own (a corner sunk into the bank would tilt the water's normal at the shore).
//
// 0.3.2: only the corners over the simulation's active blocks are built (C0..C1 in each direction, one corner
// of margin for the shore); a large region costs what its water covers. Everything outside is None.
//
// Slopes: per real corner, from its real neighbours (central where both exist, one-sided otherwise), in
// the region's axes (E1, E2) per metre. The GPU interpolates them across each triangle, so the light on
// the water is smooth where the triangles are not.
using System;

namespace HopelessHydro
{
    internal sealed class SurfaceMesh
    {
        internal const double DrawMin = 0.02, Sink = 0.10;
        // 2026-11-10 THE DRAWN SURFACE IS 20/64 m UNDER THE SIMULATED ONE, as Cities: Skylines 1 draws it (WaterSimulation.FillHeightMap:
        // every texel, wet or dry, is written as clamp(surface - 20, ...) in 1/64 m; read from its decompiled code, Ledger
        // CitiesSkylines/STREAMS-2026-11-10). Water thinner than ~0.31 m is then under the ground and the depth test hides it: a thin sheet
        // on a slope (0.12-0.17 m in the Overlord's 2026-11-10 game, steps of 1.5 m over 2 m) no longer crosses the voxel ground in squares.
        internal const double DrawDrop = 20.0 / 64.0;
        internal static bool DropOff = true;   // 2026-11-11 the drop is OFF (Overlord: "the water is now below the ground"); false = the CS1 drop, test only
        // 2026-11-11 ON THE GROUND (Overlord: "it is a field so i dont understand why it cant just read the ground and stay within the stream"): a
        // corner whose wet columns' mean surface stands under the ground at the corner (the mean of the four columns' beds: on 2 m columns of a
        // slope the downhill column's surface is under the uphill corner) is drawn at that ground plus the corner's mean depth (dry columns 0),
        // so thin water lies on the slope it runs down instead of under it; deep, level water is unchanged. OnGroundOff: the old way, test only.
        internal static bool OnGroundOff;
        internal const double OnGroundSpeed = 0.05;   // m/s: running water (the speed the shader's flow code starts at, Look.FlowCode); CHOSEN
        internal const double CoarseSink = 0.05;     // m a column of stride: how much deeper a coarse level's bank corner goes (0.9.1, CHOSEN)
        internal const byte None = 0, Real = 1, Extended = 2;

        public int M, Stride;
        public float[] H, Depth, Speed, Gx, Gy, Ux, Uz;   // Ux, Uz: the water's mean velocity at the corner, m/s along E1, E2
        public byte[] Kind;
        public float[] H0, Gx0, Gy0;                    // 0.9.2: the heights and slopes as built (before the swell and the stitching)
        public float[] Mx, My;                          // 2026-10-25 the corner's horizontal motion (m along E1, E2): Hopeless Water's sea moves its
                                                        // water toward the crests (NearLod.Animate); null or 0: where it was built
        public int[] SeaStamp, SeaIdx;                  // 2026-10-25 this frame's answer from Water's sea for the corner (NearLod)
        public int RealCorners, ExtendedCorners, DrawnColumns;
        public int Ci0, Cj0, Ci1 = -1, Cj1 = -1;     // the corner box built this frame (inclusive)

        /// <summary>The columns a drawing needs: how many hold DrawMin of water (picks the stride). Only the active
        /// blocks are looked at.</summary>
        internal static int CountDrawn(Basin b)
        {
            int i0, j0, i1, j1;
            return b.ActiveBox((long)(DrawMin / Basin.Tick), out i0, out j0, out i1, out j1);
        }

        internal void Build(Basin b, int stride)
        {
            int bi0, bj0, bi1, bj1;
            int drawn = b.ActiveBox((long)(DrawMin / Basin.Tick), out bi0, out bj0, out bi1, out bj1);
            Build(b, stride, bi0, bj0, bi1, bj1, drawn, 0, 0, b.N, b.N);
        }

        /// <summary>0.8.3: built only inside a window of columns [wi0, wi1] x [wj0, wj1] (corner indices wi0/s ..
        /// wi1/s), with the active box (bi0..bi1, bj0..bj1) already found -- NearLod builds several of these a
        /// frame and finds the box once. A corner's height is the same at every stride (the four columns
        /// around it), so two meshes agree wherever their corners coincide.</summary>
        internal void Build(Basin b, int stride, int bi0, int bj0, int bi1, int bj1, int drawn, int wi0, int wj0, int wi1, int wj1)
        {
            int N = b.N, s = stride, m = N / s + 1;
            Stride = s; M = m;
            if (H == null || H.Length < m * m) { H = new float[m * m]; Depth = new float[m * m]; Speed = new float[m * m]; Gx = new float[m * m]; Gy = new float[m * m]; Kind = new byte[m * m]; Ux = new float[m * m]; Uz = new float[m * m]; }
            long min = (long)(DrawMin / Basin.Tick);
            RealCorners = ExtendedCorners = 0;
            DrawnColumns = drawn;
            if (bi1 < bi0) { Ci0 = Cj0 = 0; Ci1 = Cj1 = -1; return; }
            Ci0 = Math.Max(Math.Max(0, bi0 / s - 1), wi0 / s); Cj0 = Math.Max(Math.Max(0, bj0 / s - 1), wj0 / s);
            Ci1 = Math.Min(Math.Min(m - 1, (bi1 + 1) / s + 2), wi1 / s); Cj1 = Math.Min(Math.Min(m - 1, (bj1 + 1) / s + 2), wj1 / s);
            if (Ci1 < Ci0 || Cj1 < Cj0) { Ci0 = Cj0 = 0; Ci1 = Cj1 = -1; return; }
            for (int cj = Cj0; cj <= Cj1; cj++)
                for (int ci = Ci0; ci <= Ci1; ci++)
                {
                    int I = ci * s, J = cj * s, v = ci + m * cj;
                    double sum = 0, dep = 0, spd = 0, sux = 0, suz = 0; int k = 0, ks = 0;
                    double lo = double.PositiveInfinity, hi = double.NegativeInfinity;
                    for (int dj = -1; dj <= 0; dj++)
                        for (int di = -1; di <= 0; di++)
                        {
                            int i = I + di, j = J + dj;
                            if (i < 0 || j < 0 || i >= N || j >= N) continue;
                            int c = i + N * j;
                            if (!b.Known[c] || (b.NoDraw != null && b.NoDraw[c])) continue;
                            bool st = b.DrawLevel != null && !float.IsNaN(b.DrawLevel[c]) && b.D[c] < min;   // 2026-11-11 a stream's column (Stream1D)
                            if (b.D[c] < min && !st) continue;
                            double ux, uz;
                            double sf;
                            if (st) { sf = b.DrawLevel[c]; sum += sf; dep += b.DrawDepth[c]; ux = b.DrawUx[c]; uz = b.DrawUz[c]; ks++; }
                            else { sf = b.Surface(c); sum += sf; dep += b.Depth(c); b.Velocity(i, j, out ux, out uz); }
                            if (sf < lo) lo = sf; if (sf > hi) hi = sf;
                            spd += Math.Sqrt(ux * ux + uz * uz); sux += ux; suz += uz;
                            k++;
                        }
                    Gx[v] = Gy[v] = 0;
                    if (k == 0) { Kind[v] = None; H[v] = float.NaN; continue; }
                    Kind[v] = Real; RealCorners++;
                    double hs = sum / k;
                    if (!OnGroundOff && ks == 0)   // a stream's level is its own (its cross-section is the real ground): never lifted
                    {
                        double gs = 0, da = 0; int kg = 0;
                        for (int dj = -1; dj <= 0; dj++)
                            for (int di = -1; di <= 0; di++)
                            {
                                int i = I + di, j = J + dj;
                                if (i < 0 || j < 0 || i >= N || j >= N) continue;
                                int c = i + N * j; if (!b.Known[c]) continue;
                                gs += b.Bed[c]; kg++; if (b.D[c] >= min) da += b.Depth(c);
                            }
                        double depthHere = da / kg;
                        if (kg > 0 && spd / k >= OnGroundSpeed) { double gc = gs / kg; double rise = gc - hs; if (rise > 0 && rise <= depthHere + 0.15) hs = gc + depthHere; }   // running water only, and only onto ground the sheet can actually stand on
                    }
                    double depth = dep / k, climb = Math.Max(depth, DrawMin);
                    if (ks == 0 && hi > lo && hi - lo > climb * 2) hs = lo + climb;   // a film does not climb a stair or a cliff taller than itself
                    H[v] = (float)(hs - (DropOff ? 0 : DrawDrop)); Depth[v] = (float)depth; Speed[v] = (float)(spd / k); Ux[v] = (float)(sux / k); Uz[v] = (float)(suz / k);
                }
            // The shore: one corner into the bank.
            for (int cj = Cj0; cj <= Cj1; cj++)
                for (int ci = Ci0; ci <= Ci1; ci++)
                {
                    int v = ci + m * cj;
                    if (Kind[v] != None) continue;
                    double sum = 0; int k = 0;
                    for (int d = 0; d < 4; d++)
                    {
                        int x = ci + (d == 0 ? 1 : d == 1 ? -1 : 0), y = cj + (d == 2 ? 1 : d == 3 ? -1 : 0);
                        if (x < Ci0 || y < Cj0 || x > Ci1 || y > Cj1) continue;
                        int u = x + m * y;
                        if (Kind[u] != Real) continue;
                        sum += H[u]; k++;
                    }
                    if (k == 0) continue;
                    // The ground at this corner: the highest known bed touching it (the bank).
                    int I = ci * s, J = cj * s; double ground = double.NegativeInfinity;
                    for (int dj = -1; dj <= 0; dj++)
                        for (int di = -1; di <= 0; di++)
                        {
                            int i = I + di, j = J + dj;
                            if (i < 0 || j < 0 || i >= N || j >= N) continue;
                            int c = i + N * j;
                            if (b.Known[c]) ground = Math.Max(ground, b.Bed[c]);
                        }
                    if (double.IsNegativeInfinity(ground)) continue;
                    double top = ground - Sink - (DropOff ? 0 : DrawDrop);   // CS1: min(the wet neighbours' surface, the ground) - 20/64 m
                    if (s > 1)
                    {
                        // 0.9.1, coarse levels (NearLod): a coarse triangle spans 4-64 m, and a plane from the water's
                        // corner to one level with the bank at THIS corner can stand above the beach in between, or above
                        // the game's coarser far-off terrain -- the owner's 0.9.0 video: a grid of pale tiles (shore
                        // foam on water a few cm deep) far up the beach. So it goes under the LOWEST dry ground around
                        // the corner, by a margin that grows with the cell (the terrain's own far-off error grows too).
                        double lowDry = double.PositiveInfinity; int st = Math.Max(1, s / 4);
                        for (int jj = Math.Max(0, J - s); jj < Math.Min(N, J + s); jj += st)
                            for (int ii = Math.Max(0, I - s); ii < Math.Min(N, I + s); ii += st)
                            {
                                int c = ii + N * jj;
                                if (b.Known[c] && b.D[c] < min && (b.DrawLevel == null || float.IsNaN(b.DrawLevel[c])) && b.Bed[c] < lowDry) lowDry = b.Bed[c];
                            }
                        if (!double.IsPositiveInfinity(lowDry)) top = Math.Min(top, lowDry - Sink - (DropOff ? 0 : DrawDrop) - CoarseSink * s);
                    }
                    Kind[v] = Extended; ExtendedCorners++;
                    H[v] = (float)Math.Min(sum / k, top); Depth[v] = 0; Speed[v] = 0; Ux[v] = 0; Uz[v] = 0;
                }
            // Slopes at the real corners, from real neighbours only.
            double step = s * b.Dx;
            for (int cj = Cj0; cj <= Cj1; cj++)
                for (int ci = Ci0; ci <= Ci1; ci++)
                {
                    int v = ci + m * cj;
                    if (Kind[v] != Real) continue;
                    Gx[v] = (float)Diff(ci - 1 >= Ci0 ? v - 1 : -1, v, ci + 1 <= Ci1 ? v + 1 : -1, step);
                    Gy[v] = (float)Diff(cj - 1 >= Cj0 ? v - m : -1, v, cj + 1 <= Cj1 ? v + m : -1, step);
                }
            SaveBase();
        }

        /// <summary>0.9.2: keep the built heights and slopes, so the swell can be laid on them afresh every frame.</summary>
        internal void SaveBase()
        {
            if (H0 == null || H0.Length < H.Length) { H0 = new float[H.Length]; Gx0 = new float[H.Length]; Gy0 = new float[H.Length]; }
            for (int cj = Cj0; cj <= Cj1; cj++)
            {
                int a = Ci0 + M * cj, n = Ci1 - Ci0 + 1;
                if (n <= 0) continue;
                Array.Copy(H, a, H0, a, n); Array.Copy(Gx, a, Gx0, a, n); Array.Copy(Gy, a, Gy0, a, n);
            }
        }

        double Diff(int lo, int mid, int hi, double step)
        {
            bool l = lo >= 0 && Kind[lo] == Real, h = hi >= 0 && Kind[hi] == Real;
            if (l && h) return (H[hi] - H[lo]) / (2 * step);
            if (h) return (H[hi] - H[mid]) / step;
            if (l) return (H[mid] - H[lo]) / step;
            return 0;
        }

        /// <summary>A triangle is drawn when all three corners have a height and at least one is water.</summary>
        /// <summary>A corner inside this frame's box (outside it is None).</summary>
        internal bool InBox(int v) { int ci = v % M, cj = v / M; return ci >= Ci0 && ci <= Ci1 && cj >= Cj0 && cj <= Cj1; }

        internal bool Drawable(int a, int b, int c)
        {
            if (!InBox(a) || !InBox(b) || !InBox(c)) return false;
            if (Kind[a] == None || Kind[b] == None || Kind[c] == None) return false;
            return Kind[a] == Real || Kind[b] == Real || Kind[c] == Real;
        }
    }
}
