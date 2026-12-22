// An approximate distance-to-real-shore phase field for the dominant wave trains.
// Cell-boundary edges of an ocean tile are not shore: only wet/dry neighbours seed it.
using System;

namespace HopelessWater
{
    internal sealed class ShoreWaveField
    {
        readonly int n;
        readonly double cell;
        readonly float[] distance;
        internal bool HasShore { get; private set; }

        internal ShoreWaveField(SheetLake lake)
        {
            n = lake.Grid.N; cell = lake.Grid.Cell;
            distance = new float[n * n];
            var wet = lake.Wet;
            for (int i = 0; i < distance.Length; i++) distance[i] = float.PositiveInfinity;
            if (wet == null || wet.Length != distance.Length) return;
            for (int y = 1; y < n - 1; y++) for (int x = 1; x < n - 1; x++)
            {
                int i = x + n * y;
                if (!wet[i]) continue;
                if (wet[i - 1] && wet[i + 1] && wet[i - n] && wet[i + n]) continue;
                distance[i] = 0; HasShore = true;
            }
            if (!HasShore) return;
            // Eight-neighbour chamfer distance, two linear passes. This is built once
            // per lake, not per frame or per surface vertex.
            const float diagonal = 1.41421356f;
            for (int y = 0; y < n; y++) for (int x = 0; x < n; x++)
            {
                int i = x + n * y;
                if (!wet[i]) continue;
                if (x > 0) Take(i, i - 1, 1);
                if (y > 0) { Take(i, i - n, 1); if (x > 0) Take(i, i - n - 1, diagonal); if (x + 1 < n) Take(i, i - n + 1, diagonal); }
            }
            for (int y = n - 1; y >= 0; y--) for (int x = n - 1; x >= 0; x--)
            {
                int i = x + n * y;
                if (!wet[i]) continue;
                if (x + 1 < n) Take(i, i + 1, 1);
                if (y + 1 < n) { Take(i, i + n, 1); if (x > 0) Take(i, i + n - 1, diagonal); if (x + 1 < n) Take(i, i + n + 1, diagonal); }
            }
            for (int i = 0; i < distance.Length; i++) if (!float.IsInfinity(distance[i])) distance[i] *= (float)cell;
            // The cubic interpolant needs two dry samples at a bank. Keep dry
            // terrain at one negative cell so a wet crest never reads infinity.
            for (int i = 0; i < distance.Length; i++) if (!wet[i]) distance[i] = -(float)cell;
        }

        void Take(int target, int from, float step)
        {
            float d = distance[from] + step;
            if (d < distance[target]) distance[target] = d;
        }

        // x/y are lake-plane metres measured from the grid corner. The gradient
        // points offshore; its negative is the direction in which a crest approaches.
        internal bool Sample(double x, double y, out double d, out double dx, out double dy)
        {
            d = dx = dy = 0;
            if (!HasShore) return false;
            double u = x / cell - .5, v = y / cell - .5;
            int ix = (int)Math.Floor(u), iy = (int)Math.Floor(v);
            if (ix < 0 || iy < 0 || ix >= n - 1 || iy >= n - 1) return false;
            double fx = u - ix, fy = v - iy;
            double r0, r1, r2, r3, x0, x1, x2, x3;
            if (!CubicRow(ix, iy - 1, fx, out r0, out x0)
                || !CubicRow(ix, iy, fx, out r1, out x1)
                || !CubicRow(ix, iy + 1, fx, out r2, out x2)
                || !CubicRow(ix, iy + 2, fx, out r3, out x3)) return false;
            double rowDy;
            Cubic(r0, r1, r2, r3, fy, out d, out rowDy);
            double unused;
            Cubic(x0, x1, x2, x3, fy, out dx, out unused);
            dx /= cell; dy = rowDy / cell;
            return dx * dx + dy * dy > .01;
        }

        bool CubicRow(int ix, int iy, double t, out double value, out double derivative)
        {
            int sy = Math.Max(0, Math.Min(n - 1, iy)) * n;
            double p0 = distance[sy + Math.Max(0, ix - 1)];
            double p1 = distance[sy + ix];
            double p2 = distance[sy + ix + 1];
            double p3 = distance[sy + Math.Min(n - 1, ix + 2)];
            value = derivative = 0;
            if (double.IsInfinity(p0) || double.IsInfinity(p1) || double.IsInfinity(p2) || double.IsInfinity(p3)) return false;
            Cubic(p0, p1, p2, p3, t, out value, out derivative);
            return true;
        }

        // C1 interpolation removes cell-edge jumps in the analytic normals.
        // Bilinear height was continuous, but its slope changed at each 32 m
        // shore-field cell and exposed the water triangles as facets.
        static void Cubic(double p0, double p1, double p2, double p3, double t,
            out double value, out double derivative)
        {
            double a = p2 - p0;
            double b = 2 * p0 - 5 * p1 + 4 * p2 - p3;
            double c = 3 * (p1 - p2) + p3 - p0;
            value = p1 + .5 * t * (a + t * (b + t * c));
            derivative = .5 * (a + 2 * t * b + 3 * t * t * c);
        }
    }
}
