// RingWater.cs (2026-11-10): A RINGWORLD'S WATER, asked from Hopeless Ring (the Overlord: "Fix all the water problems next" -> "Teach Waters
// rings"). The ring's segments are game planets with no manifest; the ring says itself where its sea, lakes and rivers are, over AppDomain
// data "HopelessWorlds.RingWater/1" (Func<Vector3D, double[]>; the layout is in Hopeless Ring's RingWaterBridge.cs; members are only added):
//   [0] kind (1 sea, 2 lake, 4 river), [1] the still surface's distance from the axis, [2..4] the axis point nearest p, [5..7] up (to the
//   axis), [8] depth at p (positive under the surface), [9] the bed's distance from the axis; (2026-11-10, when there) [10] the floating
//   ice's thickness, [11] its top's distance from the axis -- solid voxel ice in the ring, IceModel.Initial at the place's mean (Frozen at
//   IceModel.Walkable, as Waters' own lakes). null: no ring water in p's column.
// What this gives now (stage 1): every WaterBody.At / PlanetWater.At answer -- so swimming, ships floating (GridBuoyancy), the breath check,
// the underwater look and sound and WaterQuery (Biosphere) -- on the ring. NOT YET (stage 2): the ring's water DRAWN (its surface mesh
// and waves), ice on it, Hydro's flowing water on it.
// Any thread. Probes: asks, hits, the bridge's state (Status).
using System;
using VRageMath;

namespace HopelessWater
{
    internal static class RingWater
    {
        internal const string Key = "HopelessWorlds.RingWater/1";
        static Func<Vector3D, double[]> _f; static double _lookedAt = double.NegativeInfinity; static bool _broken;
        static readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
        internal static long Asks, Hits, Frozen; internal static string Note = "no Hopeless Ring seen";

        static Func<Vector3D, double[]> Bridge()
        {
            var f = _f; if (f != null || _broken) return f;
            double now = _clock.Elapsed.TotalSeconds; if (now - _lookedAt < 5) return null;   // looked for again every 5 s until the ring offers it
            _lookedAt = now;
            try { f = AppDomain.CurrentDomain.GetData(Key) as Func<Vector3D, double[]>; } catch (Exception) { f = null; }
            if (f != null) { _f = f; Note = "Hopeless Ring's water bridge found (" + Key + ")"; Log.Line("ring water: " + Note); }
            return f;
        }

        /// <summary>The ring's still water at p as a WaterSample (Ring = true), or false.</summary>
        internal static bool At(Vector3D p, out WaterSample s)
        {
            s = new WaterSample(); var f = Bridge(); if (f == null) return false;
            System.Threading.Interlocked.Increment(ref Asks);
            double[] v;
            try { v = f(p); } catch (Exception e) { _broken = true; _f = null; Note = "the ring's bridge broke: " + e.Message; Log.Line("ring water: " + Note); return false; }
            if (v == null || v.Length < 10) return false;
            System.Threading.Interlocked.Increment(ref Hits);
            s.Hit = true; s.Ring = true; s.SurfaceRadius = v[1]; s.Centre = new Vector3D(v[2], v[3], v[4]); s.Up = new Vector3D(v[5], v[6], v[7]);
            s.Depth = v[8]; s.Wave = 0; s.Lake = v[0] == 1 ? "ring sea" : v[0] == 2 ? "ring lake" : "ring river";
            if (v.Length >= 12 && v[10] > 0) { s.Ice = v[10]; s.IceTop = v[11]; s.Frozen = v[10] >= HopelessWorlds.IceModel.Walkable; if (s.Frozen) System.Threading.Interlocked.Increment(ref Frozen); }
            return true;
        }
        internal static string Status() { return Note + "; asks " + Asks + ", in ring water " + Hits + " (under ice " + Frozen + ")"; }
    }
}
