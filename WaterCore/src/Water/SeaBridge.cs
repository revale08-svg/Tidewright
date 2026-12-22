// 2026-10-25 STAGE B OF THE HYBRID SHORE: HOPELESS WATER'S SEA FOR HOPELESS HYDRO'S COLUMNS. Owner: "We have used a layered fft on top of
// column water in our current minecraft implementation of this. could that be applied to space engineers?" -- then "continue".
// As Hopeless Tides 0.9.0 does it (FftCorner): the column simulation gives the water's level and flow; the sea's waves are a layer laid
// on it, scaled by the water's depth there (FftSea.ShoreScale). Here the layer is Water's own sea -- its Fourier sea and its swells,
// exactly the surface Water draws (WaterLake.Surface) -- so where Hydro's simulated sea meets Water's drawn sea the two are one surface.
//   "HopelessWater.SeaAt/1"  Func<double[] q, int n, bool rest, double[] o, int>: for n points q[5k..5k+4] = world (x, y, z), the mesh's
//                            cell (m; 0: every wave), the water's depth there (m; under 0: Water's own bed), writes o[7k..7k+6] = the
//                            sea's height over the still level (m), its horizontal motion (world, 3: a mesh vertex at REST point q moves
//                            by it; rest false: the water AT q, motion 0) and its slope (world gradient, 3); o[7k] NaN where it does not
//                            answer (no sea of Water's there, or the point is off its level by more than Reach). Returns the answers.
// Thread-safe (the samplers keep their scratch per thread); a batch is split over the cores.
using System;
using System.Threading.Tasks;
using VRageMath;

namespace HopelessWater
{
    internal static class SeaBridge
    {
        internal const string Key = "HopelessWater.SeaAt/1";
        internal const double Reach = 3.0;            // m: a point this far off the sea's still level is other water (a lake, a river)
        internal static long Asked, Answered; internal static double LastMs; internal static int LastBatch;
        /// <summary>Tests: the body to answer for (null: the Fourier sea's, FftSeaDrive.Lake) and the clock (NaN: WaterBody.Time).</summary>
        internal static WaterLake TestLake; internal static double TestTime = double.NaN;

        internal static void Publish() { AppDomain.CurrentDomain.SetData(Key, (Func<double[], int, bool, double[], int>)At); }

        internal static int At(double[] q, int n, bool rest, double[] o)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var lake = TestLake ?? FftSeaDrive.Lake;
            if (q == null || o == null || n <= 0 || q.Length < 5 * n || o.Length < 7 * n) return 0;
            if (lake == null || lake.Sheet == null) { for (int k = 0; k < n; k++) o[7 * k] = double.NaN; return 0; }
            double t = double.IsNaN(TestTime) ? WaterBody.Time : TestTime;
            int got = 0;
            if (n < 256) { for (int k = 0; k < n; k++) if (One(lake, q, k, rest, t, o)) got++; }
            else
            {
                int chunks = Math.Min(Environment.ProcessorCount, (n + 127) / 128); var cnt = new int[chunks];
                Parallel.For(0, chunks, c => { int a = c * n / chunks, b = (c + 1) * n / chunks, g = 0; for (int k = a; k < b; k++) if (One(lake, q, k, rest, t, o)) g++; cnt[c] = g; });
                foreach (var g in cnt) got += g;
            }
            Asked += n; Answered += got; LastBatch = n; LastMs = sw.Elapsed.TotalMilliseconds;
            return got;
        }

        static bool One(WaterLake lake, double[] q, int k, bool rest, double t, double[] o)
        {
            var g = lake.Sheet.Grid;
            var p = new Vector3D(q[5 * k], q[5 * k + 1], q[5 * k + 2]);
            var rel = p - lake.Centre; double r = rel.Length();
            o[7 * k] = double.NaN;
            if (r < 1) return false;
            var dir = rel / r;
            if (Vector3D.Dot(dir, g.Up) < 0.5) return false;
            if (Math.Abs(r - (g.R0 + lake.Sheet.Level)) > Reach) return false;
            var uv = g.UV(dir); double x = uv.X * g.Cell, y = uv.Y * g.Cell;
            double depth = q[5 * k + 4], bx = 0, by = 0;
            if (depth < 0 && lake.InGrid(x, y))
            {
                double gx0, gy0; depth = Math.Max(0, lake.Sheet.Level - SurfaceFrame.Ground(lake.Sheet, uv.X, uv.Y, out gx0, out gy0));
                if (depth > 0) { bx = -gx0; by = -gy0; }
            }
            double gx, gy, mx, my;
            double h = lake.Surface(x, y, t, q[5 * k + 3], depth, bx, by, rest, out gx, out gy, out mx, out my);
            if (double.IsNaN(h) || double.IsInfinity(h)) return false;
            var M = g.E1 * mx + g.E2 * my; var G = g.E1 * gx + g.E2 * gy;
            o[7 * k] = h; o[7 * k + 1] = M.X; o[7 * k + 2] = M.Y; o[7 * k + 3] = M.Z; o[7 * k + 4] = G.X; o[7 * k + 5] = G.Y; o[7 * k + 6] = G.Z;
            return true;
        }

        internal static string Status() { return "sea for Hydro: " + Answered + " of " + Asked + " points answered" + (LastBatch > 0 ? ", last batch " + LastBatch + " in " + LastMs.ToString("0.00") + " ms" : ""); }
    }
}
