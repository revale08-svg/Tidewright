// ONE FRAME OF THE MOVING SURFACE, COMPUTED. Game-free, so the offline checks and the benchmark run the
// code the game runs. For each grid point on the water: where the moving surface is (waves + ripples),
// whether the lake is there, how deep it is to the bed, and how that point of water looks from the eye
// (WaterLook). A triangle is then drawn in the mean of its three corners' colours -- smoother than one
// sample per triangle, and half the shading work.
//
// The rows are computed in parallel: the work reads only lake data that is not written while a frame
// is drawn (the wave bands, the ripple field, the sky table, the lake grid). No voxel is read here.
using System;
using System.Threading.Tasks;
using VRageMath;

namespace HopelessWater
{
    internal sealed class SurfaceFrame
    {
        public readonly Vector3D[] Pos;
        public readonly Vector3[] Normal;
        public readonly Vector4[] Colour;
        public readonly bool[] Covered;
        public readonly double[] Bed, Cell;   // metres of water to the bed; the drawn cell's size (m)
        public int Shaded, Placed;
        public SurfaceFrame(int n) { Pos = new Vector3D[n]; Normal = new Vector3[n]; Colour = new Vector4[n]; Covered = new bool[n]; Bed = new double[n]; Cell = new double[n]; }

        public void Compute(ProjectedGrid grid, WaterLake lake, Vector3D eye, Vector3D sun, double t, WaterLook.SkyTable sky, Vector3D body, bool parallel, bool shade = true)
        {
            var L = lake.Sheet; var g = L.Grid; int C = grid.Cols + 1, R = grid.Rows + 1;
            Func<Vector3D, Vector3D> skyAt = sky.At;      // one delegate for the frame, not one per point
            // Pass 1a: whether the lake is there (cheap: a grid lookup).
            Action<int> cover = j =>
            {
                for (int i = 0; i < C; i++)
                {
                    int v = i + C * j;
                    Covered[v] = false;
                    if (!grid.Hit[v]) continue;
                    var uv = g.UV(grid.P[v] - lake.Centre);
                    Covered[v] = WaterBody.CoveredRender(L, uv.X, uv.Y);
                }
            };
            // Pass 1b: where the surface is -- only at points a drawn triangle can use (on the lake, or next
            // to a point that is). Elsewhere the waves are not worked out at all: working out the waves at
            // every grid point is the frame's cost (measured for 0.6.1), and much of the grid can be dry land.
            int placed = 0;
            Action<int> place = j =>
            {
                int k = 0;
                for (int i = 0; i < C; i++)
                {
                    int v = i + C * j;
                    if (!grid.Hit[v]) continue;
                    var p = grid.P[v];
                    double cell = grid.CellSize[v];
                    Cell[v] = cell;
                    if (!Near(Covered, C, R, i, j)) { Pos[v] = p; Normal[v] = (Vector3)Vector3D.Normalize(p - lake.Centre); Bed[v] = 0; continue; }
                    var uv = g.UV(p - lake.Centre);
                    double groundX, groundY;
                    double ground = Ground(L, uv.X, uv.Y, out groundX, out groundY);
                    Bed[v] = Math.Max(0, L.Level - ground);
                    double bedX = Bed[v] > 0 ? -groundX : 0, bedY = Bed[v] > 0 ? -groundY : 0;
                    double gx, gy, mx, my;
                    // 2026-10-23 the vertex is a rest point, carried by the waves' trochoidal motion as the GPU's are (the peaked crests)
                    double h = lake.Surface(uv.X * g.Cell, uv.Y * g.Cell, t, cell, Bed[v], bedX, bedY, true, out gx, out gy, out mx, out my);
                    Vector3D up = Vector3D.Normalize(p - lake.Centre);
                    Vector3D move = g.E1 * mx + g.E2 * my; move -= up * Vector3D.Dot(move, up);
                    Pos[v] = p + up * h + move;
                    Normal[v] = (Vector3)Vector3D.Normalize(up - g.E1 * gx - g.E2 * gy);
                    k++;
                }
                System.Threading.Interlocked.Add(ref placed, k);
            };
            // Pass 2: how it looks -- only where a drawn triangle can use it (the lake, and one point beyond).
            int shaded = 0;
            Action<int> shadeRow = j =>
            {
                int k = 0;
                for (int i = 0; i < C; i++)
                {
                    int v = i + C * j;
                    if (!grid.Hit[v]) continue;
                    if (!Near(Covered, C, R, i, j)) continue;
                    Vector3D q = Pos[v], up = Vector3D.Normalize(q - lake.Centre);
                    double slope = lake.Waves.UnresolvedSlopeVar(Cell[v], 1.0);
                    Colour[v] = WaterLook.Shade((Vector3D)Normal[v], Vector3D.Normalize(eye - q), up, sun, Bed[v], slope, skyAt, body);
                    k++;
                }
                System.Threading.Interlocked.Add(ref shaded, k);
            };
            // When the GPU draws the water (BillboardShader), the CPU colour is not needed at all.
            if (parallel) { Parallel.For(0, R, cover); Parallel.For(0, R, place); if (shade) Parallel.For(0, R, shadeRow); }
            else { for (int j = 0; j < R; j++) cover(j); for (int j = 0; j < R; j++) place(j); if (shade) for (int j = 0; j < R; j++) shadeRow(j); }
            Shaded = shaded; Placed = placed;
        }

        /// <summary>A point is used by a drawn triangle when it or a neighbour (diagonals too) is on the lake.</summary>
        static bool Near(bool[] covered, int C, int R, int i, int j)
        {
            for (int dj = -1; dj <= 1; dj++)
                for (int di = -1; di <= 1; di++)
                {
                    int ii = i + di, jj = j + dj;
                    if (ii >= 0 && jj >= 0 && ii < C && jj < R && covered[ii + C * jj]) return true;
                }
            return false;
        }

        /// <summary>The lake's ground under grid point (u, v) cells, bilinear between cell centres.</summary>
        internal static double Ground(SheetLake L, double u, double v)
        {
            double dx, dy;
            return Ground(L, u, v, out dx, out dy);
        }

        /// <summary>Bed elevation and its slope per metre in the lake plane.</summary>
        internal static double Ground(SheetLake L, double u, double v, out double dx, out double dy)
        {
            int n = L.Grid.N;
            double fu = u - 0.5, fv = v - 0.5;
            int x0 = (int)Math.Floor(fu), y0 = (int)Math.Floor(fv);
            double tx = fu - x0, ty = fv - y0;
            int xa = Math.Max(0, Math.Min(n - 1, x0)), xb = Math.Max(0, Math.Min(n - 1, x0 + 1));
            int ya = Math.Max(0, Math.Min(n - 1, y0)), yb = Math.Max(0, Math.Min(n - 1, y0 + 1));
            var G = L.Ground;
            double a = G[xa + n * ya], b = G[xb + n * ya], c = G[xa + n * yb], d = G[xb + n * yb];
            dx = ((b - a) * (1 - ty) + (d - c) * ty) / L.Grid.Cell;
            dy = ((c - a) * (1 - tx) + (d - b) * tx) / L.Grid.Cell;
            return (a * (1 - tx) + b * tx) * (1 - ty) + (c * (1 - tx) + d * tx) * ty;
        }
    }
}
