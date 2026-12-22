// The near water, at half a metre, over the water in front of the camera. Rows are placed on
// the thread pool. The draw thread submits the triangles one billboard at a time, which is the
// cost that scales with the count. The horizon sheet is unchanged.
using System;
using System.Threading.Tasks;
using VRageMath;

namespace HopelessWater
{
    internal sealed class NearGrid
    {
        // 216 covered 108 m and submitted ~93k billboards. Placement was 3 ms.
        // Handing them to the renderer was 23 ms, and billboard gather then walked
        // that list. 80 keeps the 0.5 m spacing over the water at your feet.
        internal const int N = 80;
        internal const double Step = 0.5;
        internal const double Half = N * Step * 0.5;

        public readonly Vector3D[] Pos;
        public readonly Vector3[] Normal;
        public readonly bool[] Wet;
        public Vector3D Centre;
        public Vector3D E1, E2;
        public bool Active;

        public NearGrid()
        {
            int n = (N + 1) * (N + 1);
            Pos = new Vector3D[n];
            Normal = new Vector3[n];
            Wet = new bool[n];
        }

        /// <summary>Still-water square under the eye, biased along the view so most of it is in front.</summary>
        public void Build(WaterLake lake, Vector3D eye, Vector3D forward, double t)
        {
            Active = false;
            if (lake == null || lake.Sheet == null || lake.Waves == null) return;
            var g = lake.Sheet.Grid;
            double radius = g.R0 + lake.Sheet.Level;
            Vector3D from = eye - lake.Centre;
            double len = from.Length();
            if (len < 1) return;
            Vector3D radial = from / len;
            Vector3D flat = forward - radial * Vector3D.Dot(forward, radial);
            Vector3D still = lake.Centre + radial * radius;
            if (flat.LengthSquared() > 1e-4)
            {
                flat.Normalize();
                still = still + flat * (Half * 0.45);
                Vector3D shifted = still - lake.Centre;
                double sl = shifted.Length();
                if (sl < 1) return;
                radial = shifted / sl;
                still = lake.Centre + radial * radius;
            }
            Vector3D e1 = g.E1 - radial * Vector3D.Dot(g.E1, radial);
            if (e1.LengthSquared() < 1e-8) return;
            e1.Normalize();
            Vector3D e2 = Vector3D.Cross(radial, e1);
            if (e2.LengthSquared() < 1e-8) return;
            e2.Normalize();
            Centre = still;
            E1 = e1;
            E2 = e2;
            int stride = N + 1;
            Parallel.For(0, stride, j =>
            {
                for (int i = 0; i < stride; i++)
                {
                    double x = (i - N * 0.5) * Step;
                    double y = (j - N * 0.5) * Step;
                    Vector3D approx = still + e1 * x + e2 * y;
                    Vector3D dir = approx - lake.Centre;
                    double dl = dir.Length();
                    int v = i + stride * j;
                    if (dl < 1) { Wet[v] = false; Pos[v] = still; Normal[v] = (Vector3)radial; continue; }
                    dir /= dl;
                    Vector3D q = lake.Centre + dir * radius;
                    var uv = g.UV(dir);
                    bool wet = WaterBody.CoveredRender(lake.Sheet, uv.X, uv.Y);
                    Wet[v] = wet;
                    if (!wet) { Pos[v] = q; Normal[v] = (Vector3)dir; continue; }
                    var plane = lake.Plane(q);
                    double edge = Math.Max(Math.Abs(x), Math.Abs(y)) / Half;
                    double cell = Step;
                    if (edge > 0.82)
                    {
                        double u = (edge - 0.82) / 0.18;
                        if (u > 1) u = 1;
                        cell = Step + u * 2.0;
                    }
                    double gx, gy, mx, my;
                    // 2026-10-23 the vertex is a rest point, carried by the waves' trochoidal motion as the GPU's are (the peaked crests)
                    double h = lake.SurfaceRest(plane.X, plane.Y, t, cell, out gx, out gy, out mx, out my);
                    Vector3D move = g.E1 * mx + g.E2 * my; move -= dir * Vector3D.Dot(move, dir);
                    Pos[v] = q + dir * h + move;
                    Normal[v] = (Vector3)Vector3D.Normalize(dir - g.E1 * gx - g.E2 * gy);
                }
            });
            Active = true;
        }

        public bool Covers(Vector3D world)
        {
            if (!Active) return false;
            Vector3D d = world - Centre;
            double x = Math.Abs(Vector3D.Dot(d, E1));
            double y = Math.Abs(Vector3D.Dot(d, E2));
            return x <= Half && y <= Half;
        }

        public double CellAngle(Vector3D eye)
        {
            double range = Vector3D.Distance(eye, Centre);
            if (range < 1) range = 1;
            return Step / range;
        }
    }
}
