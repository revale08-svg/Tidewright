// THE NEAR WATER, FINE WHERE YOU ARE (0.8.3). Game-free (test/NearCheck).
//
// The owner's coast (2026-10-18 log): a region of 520,384 wet columns was drawn at ONE stride for the whole
// region, the coarsest there is (8 columns = 16 m triangles), and the 12,000-triangle budget still ran out every
// frame (7,199 hits) -- the loop went row by row from one corner, so ~40% of the region was simply not drawn, and
// which 40% depended on nothing but where the region's corner was. The far sea is not drawn inside the region,
// so those rows were holes.
//
// Now: nested square windows around the camera (a clipmap), each level twice as coarse as the one inside it:
//
//   level 0: stride 1 (one column), a window HalfCells cells each way of the camera
//   level L: stride 2^L, a window HalfCells * 2^L columns each way, drawing only the ring outside level L-1
//   the last level: the whole region
//
// A cell is about 1/HalfCells of its distance across wherever it is drawn (Detail ~ 1/16), the same rule the far
// sea refines by. Windows are aligned to the next level's cells, so a ring's cells never half-cover the window
// inside it. Triangles come out nearest level first: if the budget is ever hit, what is dropped is the farthest.
//
// No cracks: a corner's height is the same at every stride (the four columns around it), so where a fine and a
// coarse corner coincide they agree. On a fine window's outer edge, every other corner is the midpoint of a coarse
// edge: it is set to the mean of its two neighbours along that edge, which is the coarse edge's height there.
using System;
using System.Collections.Generic;

namespace HopelessHydro
{
    internal sealed class NearLod
    {
        internal const int Levels = 6;           // strides 1 .. 32 (CHOSEN: 32 columns of 2 m = 64 m cells at a region's far side)
        internal const int HalfCells = 16;       // cells each way of the camera in each level's window (CHOSEN; 2026-11-10 32 tried: a wholly wet region then hit the 12,000 budget, NearCheck N1/N3)

        public readonly SurfaceMesh[] Mesh = new SurfaceMesh[Levels];
        public readonly int[] Wi0 = new int[Levels], Wj0 = new int[Levels], Wi1 = new int[Levels], Wj1 = new int[Levels];
        public readonly int[] LevelTris = new int[Levels];
        public int DrawnColumns, Tris, Snapped, Dropped;
        /// <summary>2026-10-26: per block of ShoreOwn.Block columns, 1 where this frame's budget dropped a triangle.</summary>
        public byte[] DroppedBlocks; public int DroppedNB; int _n;
        public bool BudgetHit;
        Basin _b;
        /// <summary>2026-11-10 probe: coarse cells left out because their water would hang over lower DRY ground (a slab in the air).</summary>
        public int Slabs;
        internal const double SlabTol = 0.25;   // m: a dry column this far under a coarse cell's lowest water corner makes it a slab (CHOSEN)
        internal const int SlabFromLevel = 1;   // levels 1 on (4 m cells and wider) are tested
        internal static bool SlabOff;           // test switch only (NearCheck N10's control)
        /// <summary>This frame's triangles: level, then three corner indices into that level's mesh, nearest level first.</summary>
        public int[] T = new int[0];

        public NearLod() { for (int l = 0; l < Levels; l++) Mesh[l] = new SurfaceMesh(); }

        /// <summary>The window of level l around column (cx, cy) in a region of n columns: aligned to 2 * stride,
        /// clamped inside the region; the last level is the whole region.</summary>
        internal static void Window(int l, double cx, double cy, int n, out int i0, out int j0, out int i1, out int j1)
        {
            int s = 1 << l;
            if (l == Levels - 1) { i0 = j0 = 0; i1 = j1 = n; return; }
            Axis(cx, s, n, out i0, out i1); Axis(cy, s, n, out j0, out j1);
        }

        static void Axis(double c, int s, int n, out int a0, out int a1)
        {
            int a = 2 * s, span = 2 * HalfCells * s;
            if (span >= n) { a0 = 0; a1 = n; return; }
            a0 = (int)Math.Floor((c - HalfCells * s) / a) * a;
            if (a0 < 0) a0 = 0;
            a1 = a0 + span;
            if (a1 > n) { a1 = n; a0 = n - span; a0 -= a0 % a; if (a0 < 0) a0 = 0; }
        }

        /// <summary>Build every level's mesh around column (cx, cy).</summary>
        internal void Build(Basin b, double cx, double cy)
        {
            int n = b.N, bi0, bj0, bi1, bj1;
            _n = n; _b = b;
            DrawnColumns = b.ActiveBox((long)(SurfaceMesh.DrawMin / Basin.Tick), out bi0, out bj0, out bi1, out bj1);
            Snapped = 0;
            for (int l = 0; l < Levels; l++)
            {
                Window(l, cx, cy, n, out Wi0[l], out Wj0[l], out Wi1[l], out Wj1[l]);
                Mesh[l].Build(b, 1 << l, bi0, bj0, bi1, bj1, DrawnColumns, Wi0[l], Wj0[l], Wi1[l], Wj1[l]);
                if (Mesh[l].Mx != null) { Array.Clear(Mesh[l].Mx, 0, Mesh[l].Mx.Length); Array.Clear(Mesh[l].My, 0, Mesh[l].My.Length); }   // 2026-10-25 as built: unmoved
                Animated = false;
                if (l < Levels - 1) Snap(l, n);
            }
        }

        /// <summary>0.9.2 THE SWELL, every frame: each level's real corners are their built height plus the swell there
        /// (hs: each column's wave height, m; the swell's shape per unit height), slopes likewise; then the levels are
        /// stitched again, so the swell has no crack where two levels meet (a corner both levels have is the same
        /// point, so the same swell; the coarse edge's middles are snapped as before). Shore corners stay where they
        /// were built (under the bank). sw null or off: the built surface, stitched.</summary>
        internal void Animate(Swell sw, float[] hs, int n, double dx, double t, double camX, double camY, bool flow = false, SurfView surf = null)
        {
            bool swell = sw != null && sw.On && hs != null && hs.Length == n * n;
            // 0.11.0 the surf: the sea's corners take the solved surf (refracted, shoaled, breaking) instead of the swell
            if (surf != null && (surf.Cur == null || surf.Cur.N != n)) surf = null;
            var wake = Wake;
            bool on = swell || flow || surf != null || wake != null;
            SurfCorners = 0; WakeCorners = 0;
            if (!on && !Animated) return;
            AnimatedCorners = 0; MaxEta = 0; FlowCorners = 0;
            // 2026-10-25 STAGE B OF THE HYBRID SHORE: Hopeless Water's sea on this region's sea corners (Partner.SeaAt), asked once for all
            // of them (Water spreads the batch over the cores)
            bool seaOn = surf != null && Sea != null && CornerAt != null && GatherSea(surf, n, dx, camX, camY);
            for (int l = 0; l < Levels; l++)
            {
                var m = Mesh[l]; int s = m.Stride, M = m.M;
                if (m.Ci1 < m.Ci0 || m.H0 == null) continue;
                for (int cj = m.Cj0; cj <= m.Cj1; cj++)
                    for (int ci = m.Ci0; ci <= m.Ci1; ci++)
                    {
                        int v = ci + M * cj;
                        m.H[v] = m.H0[v]; m.Gx[v] = m.Gx0[v]; m.Gy[v] = m.Gy0[v];
                        if (m.Mx != null) { m.Mx[v] = 0; m.My[v] = 0; }
                        if (!on || m.Kind[v] != SurfaceMesh.Real) continue;
                        int I = ci * s, J = cj * s;
                        if (flow)
                        {
                            double fd = Math.Sqrt((I - camX) * (I - camX) + (J - camY) * (J - camY)) * dx, fgx, fgy;
                            if (FlowLook.Slope(I * dx, J * dx, m.Ux[v], m.Uz[v], t, fd, dx, out fgx, out fgy)) { m.Gx[v] += (float)fgx; m.Gy[v] += (float)fgy; FlowCorners++; }
                        }
                        if (surf != null)
                        {
                            double sd = Math.Sqrt((I - camX) * (I - camX) + (J - camY) * (J - camY)) * dx, se, sgx, sgy;
                            if (surf.Eta(I, J, dx, sd, t, out se, out sgx, out sgy))
                            {
                                // 2026-10-25 Water's sea over the surf by depth: the surf alone up to SeaFrom, Water's sea alone past SeaFull
                                int sk = seaOn && m.SeaStamp[v] == _seaStamp ? m.SeaIdx[v] : -1;
                                if (sk >= 0 && !double.IsNaN(_so[7 * sk]))
                                {
                                    double w = SeaWeight(m.Depth[v]), o1 = _so[7 * sk + 1], o2 = _so[7 * sk + 2], o3 = _so[7 * sk + 3], o4 = _so[7 * sk + 4], o5 = _so[7 * sk + 5], o6 = _so[7 * sk + 6];
                                    double wx = o1 * E1.X + o2 * E1.Y + o3 * E1.Z, wy = o1 * E2.X + o2 * E2.Y + o3 * E2.Z;
                                    double wgx = o4 * E1.X + o5 * E1.Y + o6 * E1.Z, wgy = o4 * E2.X + o5 * E2.Y + o6 * E2.Z;
                                    se = (1 - w) * se + w * _so[7 * sk]; sgx = (1 - w) * sgx + w * wgx; sgy = (1 - w) * sgy + w * wgy;
                                    m.Mx[v] = (float)(w * wx); m.My[v] = (float)(w * wy);
                                    SeaCorners++; if (w >= 1) SeaFullCorners++;
                                }
                                m.H[v] = (float)(m.H0[v] + se); m.Gx[v] += (float)sgx; m.Gy[v] += (float)sgy;
                                AnimatedCorners++; SurfCorners++; if (Math.Abs(se) > MaxEta) MaxEta = Math.Abs(se);
                                continue;
                            }
                        }
                        if (!swell) continue;
                        double h = 0; int k = 0;
                        for (int dj = -1; dj <= 0; dj++)
                            for (int di = -1; di <= 0; di++)
                            {
                                int i = I + di, j = J + dj;
                                if (i < 0 || j < 0 || i >= n || j >= n) continue;
                                h += hs[i + n * j]; k++;
                            }
                        if (k == 0) continue;
                        h /= k;
                        if (h <= 0) continue;
                        double x = I * dx, y = J * dx, d = Math.Sqrt((I - camX) * (I - camX) + (J - camY) * (J - camY)) * dx;
                        double gx, gy, e = sw.Eta(x, y, t, d, dx, out gx, out gy);
                        m.H[v] = (float)(m.H0[v] + h * e); m.Gx[v] = (float)(m.Gx0[v] + h * gx); m.Gy[v] = (float)(m.Gy0[v] + h * gy);
                        AnimatedCorners++; if (Math.Abs(h * e) > MaxEta) MaxEta = Math.Abs(h * e);
                    }
            }
            // 2026-10-25 HOPELESS WATER'S INTERACTION FIELD on every real corner within its reach (wakes, displacement, downwash, splash
            // rings: Partner.WakeAt, h and its slope in this region's plane), over whatever the swell or the surf made; stitched below
            if (wake != null)
                for (int l = 0; l < Levels; l++)
                {
                    var m = Mesh[l]; int s = m.Stride, M = m.M;
                    if (m.Ci1 < m.Ci0 || m.H0 == null) continue;
                    for (int cj = m.Cj0; cj <= m.Cj1; cj++)
                        for (int ci = m.Ci0; ci <= m.Ci1; ci++)
                        {
                            int v = ci + M * cj;
                            if (m.Kind[v] != SurfaceMesh.Real) continue;
                            int I = ci * s, J = cj * s;
                            if (((I - camX) * (I - camX) + (J - camY) * (J - camY)) * dx * dx > WakeReach * WakeReach) continue;
                            var wv = wake(I, J);
                            if (wv == null) continue;
                            m.H[v] += (float)wv[0]; m.Gx[v] += (float)wv[1]; m.Gy[v] += (float)wv[2];
                            WakeCorners++;
                        }
                }
            Snapped = 0;
            for (int l = 0; l < Levels - 1; l++) Snap(l, n);
            Animated = on;
        }
        public bool Animated; public int AnimatedCorners, FlowCorners, SurfCorners, WakeCorners; public double MaxEta;

        // ---- 2026-10-25 STAGE B OF THE HYBRID SHORE (owner: Hopeless Tides' "layered fft on top of column water ... could that be applied
        // to space engineers?"). The columns give the water's level (H0); Hopeless Water's sea is the wave layer on it, already scaled by
        // the depth there (Water's FftSea.ShoreScale: shoaling under the breaking cap). Near the beach the surf (Surf.cs: refraction,
        // shoaling, breaking, run-up) stays, and Water's sea takes over by depth: the surf alone under SeaFrom, Water's alone past SeaFull
        // (CHOSEN, the hybrid design's 3-6 m), so where this region's sea meets the sea Water draws, both draw the same surface.
        internal const double SeaFrom = 3, SeaFull = 6;
        internal static double SeaWeight(double d) { double x = (d - SeaFrom) / (SeaFull - SeaFrom); if (x <= 0) return 0; if (x >= 1) return 1; return x * x * (3 - 2 * x); }
        /// <summary>Water's sea for a batch (Partner.SeaAt).</summary>
        internal Func<double[], int, bool, double[], int> Sea;
        /// <summary>The world point of region corner (I, J) at height h over R0.</summary>
        internal Func<int, int, double, VRageMath.Vector3D> CornerAt;
        internal VRageMath.Vector3D E1, E2;               // the region's axes (Water's world vectors onto them)
        public int SeaCorners, SeaFullCorners, SeaAsked; public double SeaMs;
        double[] _sq = new double[0], _so = new double[0]; int _seaStamp;

        bool GatherSea(SurfView surf, int n, double dx, double camX, double camY)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            SeaCorners = 0; SeaFullCorners = 0; SeaAsked = 0;
            if (++_seaStamp == int.MaxValue) _seaStamp = 1;
            var f = surf.Cur; int count = 0;
            for (int l = 0; l < Levels; l++)
            {
                var m = Mesh[l]; int s = m.Stride, M = m.M;
                if (m.Ci1 < m.Ci0 || m.H0 == null) continue;
                if (m.Mx == null || m.Mx.Length < m.H.Length) { m.Mx = new float[m.H.Length]; m.My = new float[m.H.Length]; }
                if (m.SeaStamp == null || m.SeaStamp.Length < m.H.Length) { m.SeaStamp = new int[m.H.Length]; m.SeaIdx = new int[m.H.Length]; }
                for (int cj = m.Cj0; cj <= m.Cj1; cj++)
                    for (int ci = m.Ci0; ci <= m.Ci1; ci++)
                    {
                        int v = ci + M * cj;
                        if (m.Kind[v] != SurfaceMesh.Real) continue;
                        int I = ci * s, J = cj * s;
                        if (f.AtCached(I, J) == null) continue;          // no sea column touches it (a river, a lake): the surf's own test
                        if (_sq.Length < 5 * (count + 1)) Array.Resize(ref _sq, Math.Max(5 * 1024, 2 * _sq.Length));
                        var p = CornerAt(I, J, m.H0[v]);
                        int o = 5 * count;
                        // the mesh cell Water's sea is asked for: by the distance, not the level, so a corner two levels share is one
                        // point with one answer (no crack); dist / 8 is the coarsest stride drawn there (a level's window reaches 16 strides)
                        double dist = Math.Sqrt((I - camX) * (I - camX) + (J - camY) * (J - camY)) * dx;
                        _sq[o] = p.X; _sq[o + 1] = p.Y; _sq[o + 2] = p.Z; _sq[o + 3] = Math.Max(dx, dist / 8); _sq[o + 4] = m.Depth[v];
                        m.SeaStamp[v] = _seaStamp; m.SeaIdx[v] = count++;
                    }
            }
            SeaAsked = count;
            if (count == 0) { SeaMs = sw.Elapsed.TotalMilliseconds; return false; }
            if (_so.Length < 7 * count) _so = new double[Math.Max(7 * 1024, 7 * count * 3 / 2)];
            int got = Sea(_sq, count, true, _so);
            SeaMs = sw.Elapsed.TotalMilliseconds;
            return got > 0;
        }
        /// <summary>2026-10-25 Hopeless Water's interaction field at region grid point (cx, cy): {h, slope along E1, along E2}, or null.</summary>
        internal Func<double, double, double[]> Wake;
        internal const double WakeReach = 600;             // m round the camera (CHOSEN: past the field's 2 m window, 512 m, a wake is too fine
                                                           // for the corners there; and each corner is a lookup a frame)

        /// <summary>List the triangles, nearest level first, at most budget of them. skip0: level-0 cells (by the
        /// mesh index of their low corner) drawn by someone else (the ripple patch), or null.</summary>
        internal void List(int budget, bool[] skip0)
        {
            Tris = 0; Dropped = 0; BudgetHit = false; Slabs = 0;
            if (T.Length < 4 * budget) T = new int[4 * budget];
            // 2026-10-26 ownership by depth (ShoreOwn): the blocks a triangle is dropped from are not claimed from Water
            int nb = (_n + ShoreOwn.Block - 1) / ShoreOwn.Block;
            if (DroppedBlocks == null || DroppedBlocks.Length != nb * nb) DroppedBlocks = new byte[nb * nb]; else Array.Clear(DroppedBlocks, 0, DroppedBlocks.Length);
            DroppedNB = nb;
            for (int l = 0; l < Levels; l++)
            {
                int before = Tris;
                var m = Mesh[l]; int s = m.Stride, M = m.M;
                bool inner = l > 0;
                int ii0 = inner ? Wi0[l - 1] : 0, ij0 = inner ? Wj0[l - 1] : 0, ii1 = inner ? Wi1[l - 1] : 0, ij1 = inner ? Wj1[l - 1] : 0;
                for (int cj = m.Cj0; cj + 1 <= m.Cj1; cj++)
                    for (int ci = m.Ci0; ci + 1 <= m.Ci1; ci++)
                    {
                        int x0 = ci * s, y0 = cj * s;
                        if (inner && x0 >= ii0 && x0 + s <= ii1 && y0 >= ij0 && y0 + s <= ij1) continue;   // drawn finer inside
                        int v00 = ci + M * cj, v10 = v00 + 1, v01 = v00 + M, v11 = v01 + 1;
                        if (l == 0 && skip0 != null && v00 < skip0.Length && skip0[v00]) continue;
                        // 2026-11-10 THE SLAB RULE (the Overlord's stream video: flat sheets in the air beside a stream): a coarse cell whose
                        // water would hang over lower DRY ground is left out, as the far water's cells are (0.11.1). Ground standing OVER the
                        // water is no slab: the shore corners are sunk into it and the ground hides the water there (a beach, NearCheck N9).
                        if (l >= SlabFromLevel && _b != null && !SlabOff && Slab(m, s, x0, y0, v00, v10, v01, v11)) { Slabs++; continue; }
                        if (m.Drawable(v00, v10, v11)) Add(l, v00, v10, v11, budget, x0, y0);
                        if (m.Drawable(v00, v11, v01)) Add(l, v00, v11, v01, budget, x0, y0);
                        else if (m.Kind[v11] == SurfaceMesh.None && m.Drawable(v00, v10, v01)) Add(l, v00, v10, v01, budget, x0, y0);
                        if (m.Kind[v00] == SurfaceMesh.None && m.Drawable(v10, v11, v01)) Add(l, v10, v11, v01, budget, x0, y0);
                    }
                LevelTris[l] = Tris - before;
            }
        }

        bool Slab(SurfaceMesh m, int s, int x0, int y0, int v00, int v10, int v01, int v11)
        {
            float lo = float.PositiveInfinity;
            // the water's own corners (Real) set the level: the shore corners (Extended) are sunk under the bank, so a cell at a drop
            // would slope down to them -- the slanted sheet over the lower ground (NearCheck N10)
            foreach (int v in new[] { v00, v10, v01, v11 }) if (m.Kind[v] == SurfaceMesh.Real && !float.IsNaN(m.H[v]) && m.H[v] < lo) lo = m.H[v];
            if (float.IsPositiveInfinity(lo)) return false;
            int n = _b.N; double lim = lo - SlabTol;
            for (int y = y0; y < y0 + s && y < n; y++)
                for (int x = x0; x < x0 + s && x < n; x++) { int c = x + n * y; if (_b.Known[c] && _b.D[c] <= Basin.DryTicks && (_b.DrawLevel == null || float.IsNaN(_b.DrawLevel[c])) && _b.Bed[c] < lim) return true; }   // 2026-11-11 a stream's column (Stream1D) is water, not dry ground
            return false;
        }

        void Add(int l, int a, int b, int c, int budget, int x0, int y0)
        {
            if (Tris >= budget)
            {
                BudgetHit = true; Dropped++;
                int bx = x0 / ShoreOwn.Block, by = y0 / ShoreOwn.Block;
                if (bx >= 0 && by >= 0 && bx < DroppedNB && by < DroppedNB) DroppedBlocks[bx + DroppedNB * by] = 1;
                return;
            }
            int k = 4 * Tris; T[k] = l; T[k + 1] = a; T[k + 2] = b; T[k + 3] = c; Tris++;
        }

        /// <summary>On level l's window edge (where level l+1 takes over), every other corner is the middle of a
        /// coarse edge: give it the mean of its neighbours along the edge, so the two levels meet without a crack.</summary>
        void Snap(int l, int n)
        {
            var m = Mesh[l]; int s = m.Stride, M = m.M;
            if (m.Ci1 < m.Ci0) return;
            int ci0 = Wi0[l] / s, ci1 = Wi1[l] / s, cj0 = Wj0[l] / s, cj1 = Wj1[l] / s;
            // The four edges, unless the edge is the region's own (nothing coarser lies beyond it).
            if (Wj0[l] > 0) for (int ci = ci0 + 1; ci < ci1; ci += 2) Mid(m, ci + M * cj0, ci - 1 + M * cj0, ci + 1 + M * cj0);
            if (Wj1[l] < n) for (int ci = ci0 + 1; ci < ci1; ci += 2) Mid(m, ci + M * cj1, ci - 1 + M * cj1, ci + 1 + M * cj1);
            if (Wi0[l] > 0) for (int cj = cj0 + 1; cj < cj1; cj += 2) Mid(m, ci0 + M * cj, ci0 + M * (cj - 1), ci0 + M * (cj + 1));
            if (Wi1[l] < n) for (int cj = cj0 + 1; cj < cj1; cj += 2) Mid(m, ci1 + M * cj, ci1 + M * (cj - 1), ci1 + M * (cj + 1));
        }

        void Mid(SurfaceMesh m, int v, int a, int b)
        {
            if (!m.InBox(v) || !m.InBox(a) || !m.InBox(b)) return;
            if (m.Kind[v] == SurfaceMesh.None || m.Kind[a] == SurfaceMesh.None || m.Kind[b] == SurfaceMesh.None) return;
            m.H[v] = 0.5f * (m.H[a] + m.H[b]);
            if (m.Mx != null) { m.Mx[v] = 0.5f * (m.Mx[a] + m.Mx[b]); m.My[v] = 0.5f * (m.My[a] + m.My[b]); }   // 2026-10-25 and its motion
            Snapped++;
        }

        public string Describe()
        {
            var sb = new System.Text.StringBuilder();
            sb.Append(Tris).Append(" triangles nearest first (");
            for (int l = 0; l < Levels; l++) { if (l > 0) sb.Append(", "); sb.Append(LevelTris[l]).Append(" at ").Append(1 << l); }
            sb.Append(" columns)");
            if (BudgetHit) sb.Append(", budget hit: ").Append(Dropped).Append(" farthest dropped");
            if (Slabs > 0) sb.Append(", ").Append(Slabs).Append(" coarse cells left out as slabs over a bank");
            return sb.ToString();
        }
    }
}
