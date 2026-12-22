// RingHydration.cs (2026-11-10): HYDRO ON A RINGWORLD (the Overlord: "Can't you just add another mode to Hydro for it to work with the ring?";
// "Conflicts we can work through"). Region.cs's ring mode gives the columns (up to the axis); this gives the region its ground and its
// rivers from Hopeless Ring, the way HydrationPlan does from a planet's manifest:
//   GROUND   Hopeless Ring's "HopelessWorlds.RingGround/1" (the ground's height over sea level at a world point, its voxels' own surface):
//            each tile's search starts from it and a tile whose one voxel-read column agrees within Region.VerifyM is taken from it
//            (Region.ColumnSurface / ColumnBed). Voxel edits are read from the voxels as on a planet (Region.Watch).
//   RIVERS   Hopeless Ring's plan ("HopelessWorlds.RingPlan/1": H, Kind, Fill, Q, Down): each river cell's segment to the cell it
//            drains to -- the line the ring cut its channel along. As HydrationPlan does on a planet: a river that starts inside the
//            square is a spring at its head ("hyd spring", its flow); one that comes in across the edge an inflow there ("hyd inflow",
//            its flow, its channel filled to Manning's normal depth); one that leaves across the edge, or ends in the sea or a lake
//            (Hopeless Water's bodies, drawn by RingFarLayer), a drain ("hyd exit", 1.5 x its flow). Rivers under MinQ: none.
//   THE SEA AND THE LAKES are Hopeless Water's (RiversOnly, as on a planet): Hydro does not fill them.
// Game-free (Plan): checked offline by Hopeless Ring's test/RingHydroCheck.cs with the real Region on the ring's real plan and ground.
using System;
using System.Collections.Generic;
using VRageMath;

namespace HopelessHydro
{
    internal static class RingHydration
    {
        internal const string PlanKey = "HopelessWorlds.RingPlan/1", FrameKey = "HopelessWorlds.RingFrame/1", GroundKey = "HopelessWorlds.RingGround/1";
        internal static Func<object[]> PlanFn; internal static Func<double[]> FrameFn; internal static Func<Vector3D, double> GroundFn;
        static double _looked = double.NegativeInfinity; static readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
        internal static string Note = "no Hopeless Ring seen";

        /// <summary>The ring's three bridges (looked for every 5 s until all are there).</summary>
        internal static bool Present()
        {
            if (PlanFn != null && FrameFn != null && GroundFn != null) return true;
            double now = _clock.Elapsed.TotalSeconds; if (now - _looked < 5) return false; _looked = now;
            try
            {
                PlanFn = AppDomain.CurrentDomain.GetData(PlanKey) as Func<object[]>; FrameFn = AppDomain.CurrentDomain.GetData(FrameKey) as Func<double[]>;
                GroundFn = AppDomain.CurrentDomain.GetData(GroundKey) as Func<Vector3D, double>;
            }
            catch (Exception) { }
            bool ok = PlanFn != null && FrameFn != null && GroundFn != null;
            if (ok) { Note = "Hopeless Ring's plan, frame and ground found"; Log.Line("ring hydro: " + Note + " -- Hydro's ring mode can make regions on the ring"); }
            return ok;
        }

        /// <summary>The ring's frame: centre, axis (unit), angle 0's direction; sea level's distance from the axis.</summary>
        internal static bool Frame(out Vector3D c, out Vector3D axis, out Vector3D a0, out double ringR)
        {
            c = axis = a0 = Vector3D.Zero; ringR = 0;
            var f = FrameFn != null ? FrameFn() : null; var p = PlanFn != null ? PlanFn() : null; if (f == null || p == null) return false;
            c = new Vector3D(f[0], f[1], f[2]); axis = new Vector3D(f[3], f[4], f[5]); a0 = new Vector3D(f[6], f[7], f[8]); ringR = (double)p[7]; return true;
        }

        /// <summary>Gives a ring region its ground from the ring's shape (heights over R0: up toward the axis).</summary>
        internal static void SetGround(Region R, Func<Vector3D, double> ground, double ringR)
        {
            R.Surface = null; R.Bed = null;
            Func<double, double, double> col = (x, y) => { var w = R.ColumnAt(x, y, 0); double g = ground(w); return double.IsNaN(g) ? double.NaN : (R.R0 - ringR) + g; };
            R.ColumnSurface = col; R.ColumnBed = col;
        }

        static object _upFor; static byte[] _upRiver;
        /// <summary>The rivers' sources for a ring region (see the header). counts: [heads, entries, exits, mouths, segments looked at].</summary>
        internal static HydrationPlan Plan(Region R, object[] plan, Vector3D ringC, Vector3D axis, Vector3D a0, Func<double, double, double> bedAt, out int[] counts)
        {
            var p = new HydrationPlan(); counts = new int[5];
            int NU = (int)plan[0], NV = (int)plan[1]; double cellV = (double)plan[3], ringR = (double)plan[7], halfW = (double)plan[8];
            var H = (float[])plan[4]; var K = (byte[])plan[5]; var Fill = (float[])plan[6];
            if (plan.Length <= 10) return p;
            var Q = (float[])plan[9]; var Down = (int[])plan[10]; int N = R.N;
            var a1 = Vector3D.Cross(axis, a0);
            Func<int, double, Vector3D> world = (c, h) => { double th = (c % NU + 0.5) / NU * 2 * Math.PI, y = -halfW + (c / NU + 0.5) * cellV; return ringC + (a0 * Math.Cos(th) + a1 * Math.Sin(th)) * (ringR - h) + axis * y; };
            // upstream: a river cell with a river cell above it is not a head (built once per plan)
            if (!ReferenceEquals(_upFor, plan)) { _upRiver = new byte[K.Length]; for (int c = 0; c < K.Length; c++) if (K[c] == 4 && Q[c] >= HydrationPlan.MinQ && Down[c] >= 0) _upRiver[Down[c]] = 1; _upFor = plan; }
            // only the river cells near the square: within (N Dx) of the region's anchor, round the ring and across
            double reach = N * R.Dx; var anc = R.Origin;
            for (int c = 0; c < K.Length; c++)
            {
                if (K[c] != 4 || Q[c] < HydrationPlan.MinQ || Down[c] < 0) continue;
                var wc = world(c, Fill[c]); if (Vector3D.DistanceSquared(wc, anc) > 4 * reach * reach) continue;
                counts[4]++;
                int d = Down[c]; var wd = world(d, K[d] == 1 ? 0 : Fill[d]);
                double xa, ya, ha, xb, yb, hb; if (!R.ToGrid(wc, out xa, out ya, out ha) || !R.ToGrid(wd, out xb, out yb, out hb)) continue;
                double q = Q[c], W = Math.Max(7.2 * Math.Sqrt(q), R.Dx), rad = Math.Max(W * 0.5, 1.5 * R.Dx);
                bool inA = xa >= 0 && ya >= 0 && xa < N && ya < N, inB = xb >= 0 && yb >= 0 && xb < N && yb < N;
                if (inA && _upRiver[c] == 0) { p.Sources.Add(new Source { Kind = "hyd spring", I = xa, J = ya, Radius = rad, Rate = q }); p.Heads++; counts[0]++; }
                if (inB && K[d] != 4) { string to = K[d] == 1 ? "the sea" : K[d] == 2 ? "a lake" : "a dry basin"; p.Sources.Add(new Source { Kind = "hyd exit", I = xb, J = yb, Radius = Math.Max(rad, 3 * R.Dx), Rate = -1.5 * q, To = to }); p.Exits++; p.ExitsTo.Add(to); counts[3]++; }
                double t0, t1; if (!HydrationPlan.Clip(xa, ya, xb, yb, N, out t0, out t1)) continue;
                double lenM = Math.Max(R.Dx, Math.Sqrt((xb - xa) * (xb - xa) + (yb - ya) * (yb - ya)) * R.Dx);
                double S = Math.Max(HydrationPlan.MinPrefillSlope, (Fill[c] - (K[d] == 1 ? 0 : Fill[d])) / lenM), depth = Math.Min(HydrationPlan.MaxPrefill, HydrationPlan.NormalDepth(q, W, S, Basin.ManningDefault));
                if (t0 > 0)
                {
                    double ex = xa + (xb - xa) * t0, ey = ya + (yb - ya) * t0; double bed = bedAt != null ? bedAt(ex, ey) : double.NaN;
                    p.Sources.Add(new Source { Kind = "hyd inflow", I = ex, J = ey, Radius = rad, Rate = q, Target = double.IsNaN(bed) ? double.NaN : bed + Math.Max(depth, HydrationPlan.MinPrefill) }); p.Entries++; counts[1]++;
                }
                if (t1 < 1 && K[d] == 4)
                {
                    double ex = xa + (xb - xa) * t1, ey = ya + (yb - ya) * t1;
                    p.Sources.Add(new Source { Kind = "hyd exit", I = ex, J = ey, Radius = Math.Max(rad, 3 * R.Dx), Rate = -1.5 * q, To = "the river" }); p.Exits++; p.ExitsTo.Add("the river"); counts[2]++;
                }
            }
            return p;
        }
    }
}
