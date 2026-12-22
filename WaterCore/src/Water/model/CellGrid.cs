// THE PLANET MODEL'S GRID (Hopeless Worlds, stage 3): the cube cut into cells of 16 x 16 heightmap texels -- 128 x 128 a
// face on Keen's 2048-texel maps, 98,304 cells a planet -- with each cell's centre direction, area, mean ground height and
// its neighbours ACROSS the cube's edges (a cell at a face's edge is next to cells of the other face, found by direction).
// Built from any planet's own heightmap (IGround) and nothing else. Game-free.
using System;
using System.Collections.Generic;
using VRageMath;

namespace HopelessWater.Model
{
    internal sealed class CellGrid
    {
        public readonly int Res, Step, N, Count;            // texels a face; texels a cell; cells a face edge; cells
        public readonly double Radius;
        public readonly Vector3D[] Dir;                      // unit direction of each cell's centre
        public readonly float[] Elev;                        // mean ground height (m over the radius)
        public readonly float[] Low;                         // lowest sampled ground height in the cell (m)
        public readonly float[] Area;                        // m^2
        public readonly int[] Nb;                            // 8 per cell, -1 none (a cube corner has 7)

        public int Cell(int f, int i, int j) { return (f * N + j) * N + i; }

        public CellGrid(IGround g, int step)
        {
            Res = g.Res; Step = step; N = Res / step; Count = 6 * N * N; Radius = g.Radius;
            Dir = new Vector3D[Count]; Elev = new float[Count]; Low = new float[Count]; Area = new float[Count]; Nb = new int[Count * 8];
            int sub = Math.Max(1, step / 4);
            for (int f = 0; f < 6; f++)
                for (int j = 0; j < N; j++)
                    for (int i = 0; i < N; i++)
                    {
                        int c = Cell(f, i, j);
                        double cx = i * step + step * 0.5 - 0.5, cy = j * step + step * 0.5 - 0.5;
                        Dir[c] = Cube.TexelDir(f, cx, cy, Res);
                        double s = 0, lo = double.MaxValue; int n = 0;
                        for (int y = j * step + sub / 2; y < (j + 1) * step; y += sub)
                            for (int x = i * step + sub / 2; x < (i + 1) * step; x += sub) { double h = g.H(f, x, y); s += h; n++; if (h < lo) lo = h; }
                        Elev[c] = (float)(s / n); Low[c] = (float)lo;
                        double hx, hy; Cube.TexelSize(cx, cy, Res, Radius, out hx, out hy);
                        Area[c] = (float)(hx * hy * step * step);
                    }
            // neighbours: step one cell in face coordinates; off the face, by direction onto the face that holds it
            var tmp = new List<int>(8);
            for (int f = 0; f < 6; f++)
                for (int j = 0; j < N; j++)
                    for (int i = 0; i < N; i++)
                    {
                        int c = Cell(f, i, j); tmp.Clear();
                        for (int dj = -1; dj <= 1; dj++)
                            for (int di = -1; di <= 1; di++)
                            {
                                if (di == 0 && dj == 0) continue;
                                int a = i + di, b = j + dj, k;
                                if (a >= 0 && b >= 0 && a < N && b < N) k = Cell(f, a, b);
                                else
                                {
                                    double cx = a * step + step * 0.5 - 0.5, cy = b * step + step * 0.5 - 0.5;
                                    var d = Cube.TexelDir(f, cx, cy, Res); double x, y; int g2 = Cube.ToTexel(d, Res, out x, out y);
                                    int ia = Math.Max(0, Math.Min(N - 1, (int)Math.Floor(x / step))), jb = Math.Max(0, Math.Min(N - 1, (int)Math.Floor(y / step)));
                                    k = Cell(g2, ia, jb);
                                }
                                if (k != c && !tmp.Contains(k)) tmp.Add(k);
                            }
                        for (int q = 0; q < 8; q++) Nb[c * 8 + q] = q < tmp.Count ? tmp[q] : -1;
                    }
        }

        /// <summary>The cell holding a direction.</summary>
        public int CellOf(Vector3D d)
        {
            double x, y; int f = Cube.ToTexel(d, Res, out x, out y);
            return Cell(f, Math.Max(0, Math.Min(N - 1, (int)(x / Step))), Math.Max(0, Math.Min(N - 1, (int)(y / Step))));
        }
    }
}
