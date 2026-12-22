// DRAWING THE RIPPLES (0.6.0). Hydro's surface is drawn at its columns (1 m, or 4 m in a big region, and coarser
// still when there is a lot of water: SurfaceMesh's stride), far too coarse for a ring a body makes. Hopeless
// Water drew them because its own surface was fine near the camera. Here the coarse cells that lie in the
// ripple field (32 m around the player) are not drawn coarse; this patch draws them instead, split into fine
// cells (Fine = 0.5 m, CHOSEN; coarser if the triangle budget needs it), each corner at the coarse surface
// there (bilinear in the cell) plus the ripple height, and tilted by the coarse slope plus the ripple slope.
//
// No cracks: along a coarse cell's edge bilinear is linear, as the coarse triangles are, and on any edge the
// patch shares with a cell drawn coarse (or with the shore) the ripples are faded to nothing -- so both sides
// stand at the same height there. Only cells the coarse drawing would draw whole (all four corners carry the
// surface) are taken; shore cells stay coarse. Game-free (test/RippleCheck).
using System;

namespace HopelessHydro
{
    internal sealed class RipplePatch
    {
        internal const double Fine = 0.5;            // m, CHOSEN: four rings' worth across a 2 m wave of the field
        internal const int MaxTriangles = 8192;

        public bool[] Skip = new bool[0];            // per coarse cell (mesh corner index of its low corner): drawn here
        public int Cells, K, Tris;                   // patch cells, fine cells per side, triangles
        public float[] X = new float[0], Y = new float[0], H = new float[0], Gx = new float[0], Gy = new float[0], Dep = new float[0], Ux = new float[0], Uz = new float[0], W = new float[0];
        public int[] T = new int[0];                 // 3 vertex indices a triangle
        public int Verts;

        /// <summary>Build this frame's patch from the coarse mesh and the ripples (null or flat: no patch).
        /// dx: metres a column. Column coordinates are the region's (corner of column i at i).</summary>
        /// <summary>2026-10-24: Hopeless Water's interaction field at region column coordinates (x, y): {h (m), its slope along E1, E2},
        /// or null (HydroSession sets it from Partner.WakeAt each frame; null: none).</summary>
        internal Func<double, double, double[]> Field;

        internal void Build(SurfaceMesh m, Ripples rp, double dx)
        {
            Cells = 0; Tris = 0; Verts = 0; K = 0;
            int M = m.M, s = m.Stride;
            if (Skip.Length < M * M) Skip = new bool[M * M]; else Array.Clear(Skip, 0, Skip.Length);
            if (rp == null || m.Ci1 < m.Ci0) return;
            double cellM = s * dx;
            // The field's interior, in metres of the region's plane (Height reads 0 outside it).
            double fx0 = rp.X0 + Ripples.Cell, fx1 = rp.X0 + (Ripples.Size - 2) * Ripples.Cell;
            double fy0 = rp.Y0 + Ripples.Cell, fy1 = rp.Y0 + (Ripples.Size - 2) * Ripples.Cell;
            int ci0 = Math.Max(m.Ci0, (int)Math.Floor(fx0 / cellM)), ci1 = Math.Min(m.Ci1 - 1, (int)Math.Floor(fx1 / cellM));
            int cj0 = Math.Max(m.Cj0, (int)Math.Floor(fy0 / cellM)), cj1 = Math.Min(m.Cj1 - 1, (int)Math.Floor(fy1 / cellM));
            for (int cj = cj0; cj <= cj1; cj++)
                for (int ci = ci0; ci <= ci1; ci++)
                {
                    int v00 = ci + M * cj, v10 = v00 + 1, v01 = v00 + M, v11 = v01 + 1;
                    if (m.Kind[v00] == SurfaceMesh.None || m.Kind[v10] == SurfaceMesh.None || m.Kind[v01] == SurfaceMesh.None || m.Kind[v11] == SurfaceMesh.None) continue;
                    if (!m.Drawable(v00, v10, v11) && !m.Drawable(v00, v11, v01)) continue;
                    Skip[v00] = true; Cells++;
                }
            if (Cells == 0) return;
            K = Math.Max(1, (int)Math.Round(cellM / Fine));
            int most = Math.Max(1, (int)Math.Floor(Math.Sqrt(MaxTriangles / (2.0 * Cells))));
            if (K > most) K = most;
            int vpc = (K + 1) * (K + 1);
            Grow(Cells * vpc, Cells * K * K * 2);
            for (int cj = cj0; cj <= cj1; cj++)
                for (int ci = ci0; ci <= ci1; ci++)
                {
                    int v00 = ci + M * cj; if (!Skip[v00]) continue;
                    int v10 = v00 + 1, v01 = v00 + M, v11 = v01 + 1, first = Verts;
                    for (int b = 0; b <= K; b++)
                        for (int a = 0; a <= K; a++)
                        {
                            double tx = (double)a / K, ty = (double)b / K;
                            int q = Verts++;
                            X[q] = (float)((ci + tx) * s); Y[q] = (float)((cj + ty) * s);
                            if (m.Mx != null) { X[q] += (float)(Lerp(m.Mx, v00, v10, v01, v11, tx, ty) / dx); Y[q] += (float)(Lerp(m.My, v00, v10, v01, v11, tx, ty) / dx); }   // 2026-10-25 Water's sea moves the corners
                            H[q] = Lerp(m.H, v00, v10, v01, v11, tx, ty); Gx[q] = Lerp(m.Gx, v00, v10, v01, v11, tx, ty); Gy[q] = Lerp(m.Gy, v00, v10, v01, v11, tx, ty);
                            Dep[q] = Lerp(m.Depth, v00, v10, v01, v11, tx, ty); Ux[q] = Lerp(m.Ux, v00, v10, v01, v11, tx, ty); Uz[q] = Lerp(m.Uz, v00, v10, v01, v11, tx, ty);
                            // Faded to nothing on an edge shared with a cell not in the patch.
                            bool keep = true;
                            if (a == 0 && !In(ci - 1, cj, M)) keep = false;
                            if (a == K && !In(ci + 1, cj, M)) keep = false;
                            if (b == 0 && !In(ci, cj - 1, M)) keep = false;
                            if (b == K && !In(ci, cj + 1, M)) keep = false;
                            if (a == 0 && b == 0 && !In(ci - 1, cj - 1, M)) keep = false;
                            if (a == K && b == 0 && !In(ci + 1, cj - 1, M)) keep = false;
                            if (a == 0 && b == K && !In(ci - 1, cj + 1, M)) keep = false;
                            if (a == K && b == K && !In(ci + 1, cj + 1, M)) keep = false;
                            W[q] = keep ? 1f : 0f;
                            if (keep)
                            {
                                double gx, gy, rh = rp.Height(X[q] * dx, Y[q] * dx, out gx, out gy);
                                H[q] += (float)rh; Gx[q] += (float)gx; Gy[q] += (float)gy;
                                var wf = Field != null ? Field(X[q], Y[q]) : null;
                                if (wf != null) { H[q] += (float)wf[0]; Gx[q] += (float)wf[1]; Gy[q] += (float)wf[2]; }
                            }
                        }
                    for (int b = 0; b < K; b++)
                        for (int a = 0; a < K; a++)
                        {
                            int p00 = first + a + (K + 1) * b, p10 = p00 + 1, p01 = p00 + K + 1, p11 = p01 + 1;
                            T[3 * Tris] = p00; T[3 * Tris + 1] = p10; T[3 * Tris + 2] = p11; Tris++;
                            T[3 * Tris] = p00; T[3 * Tris + 1] = p11; T[3 * Tris + 2] = p01; Tris++;
                        }
                }
        }

        bool In(int ci, int cj, int M) { return ci >= 0 && cj >= 0 && ci < M && cj < M && Skip[ci + M * cj]; }

        static float Lerp(float[] f, int v00, int v10, int v01, int v11, double tx, double ty)
        {
            return (float)((f[v00] * (1 - tx) + f[v10] * tx) * (1 - ty) + (f[v01] * (1 - tx) + f[v11] * tx) * ty);
        }

        void Grow(int verts, int tris)
        {
            if (X.Length < verts) { X = new float[verts]; Y = new float[verts]; H = new float[verts]; Gx = new float[verts]; Gy = new float[verts]; Dep = new float[verts]; Ux = new float[verts]; Uz = new float[verts]; W = new float[verts]; }
            if (T.Length < 3 * tris) T = new int[3 * tris];
        }

        /// <summary>The fine cell's size in metres (for the shader's sense of how much the mesh resolves).</summary>
        internal double FineMetres(int stride, double dx) { return K > 0 ? stride * dx / K : 0; }
    }
}
