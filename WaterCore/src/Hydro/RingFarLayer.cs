// RingFarLayer.cs (2026-11-10): A RINGWORLD'S WATER DRAWN (the Overlord: "Fix all the water problems next" -> "Teach Waters rings", stage 2).
// Hopeless Ring hands over its plan and frame (RingFarSea.cs says what); the tiles are chosen off the game thread (RingFarSea, the far sea's
// chunked LOD on the ring's band) when the camera has moved, and drawn every frame with the far sea's own triangles (FarWaterLayer.RingTri:
// the same water look, waves and weather), up toward the ring's axis. Lakes at their own level; rivers as ribbons carrying their current.
// Not on a ring: one AppDomain look every 5 s, nothing drawn. Probes: the selection, its time, the quads drawn -- the log every 60 s.
using System;
using VRageMath;
using HopelessWorlds;

namespace HopelessHydro
{
    internal static class RingFarLayer
    {
        internal static bool Off; internal static int LastTriangles, IceTriangles; internal static double LastMs, SelectMs; internal static string Describe = "no ring";
        static Func<object[]> _plan; static Func<double[]> _frame; static double _looked = double.NegativeInfinity;
        static RingFarSea _a, _b; static System.Threading.Tasks.Task _rebuild, _make; static Vector3D _built = new Vector3D(double.NaN, 0, 0); static int _frames; static double _logNext;
        static readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();

        internal static void Draw(Vector3D eye, bool gpu)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew(); LastTriangles = 0; IceTriangles = 0;
            try { Inner(eye, gpu); } finally { LastMs = sw.Elapsed.TotalMilliseconds; }
        }

        static void Inner(Vector3D eye, bool gpu)
        {
            if (Off) return;
            double now = _clock.Elapsed.TotalSeconds;
            if (_plan == null || _frame == null)
            {
                if (now - _looked < 5) return; _looked = now;
                _plan = AppDomain.CurrentDomain.GetData("HopelessWorlds.RingPlan/1") as Func<object[]>;
                _frame = AppDomain.CurrentDomain.GetData("HopelessWorlds.RingFrame/1") as Func<double[]>;
                if (_plan == null || _frame == null) return;
                Log.Line("ring water: Hopeless Ring's plan and frame found -- its sea and lakes are drawn with the far sea's look");
            }
            var frame = _frame(); if (frame == null) return;
            if (_a == null)
            {   // the tile pyramid over the ring's plan: once, on a worker
                if (_make == null) { var plan = _plan(); if (plan == null) return; _make = System.Threading.Tasks.Task.Run(() => { var sw = System.Diagnostics.Stopwatch.StartNew(); var x1 = new RingFarSea(plan); var x2 = new RingFarSea(plan); _b = x2; _a = x1; Log.Line("ring water: the plan's tile pyramid made in " + sw.ElapsedMilliseconds + " ms"); }); }
                if (!_make.IsCompleted) return;
                if (_make.IsFaulted) { Off = true; Log.Line("ring water: making the pyramid FAILED (turned off): " + _make.Exception.GetBaseException()); return; }
            }
            _a.SetFrame(frame);
            double th, y, h; _a.Place(eye, out th, out y, out h);
            if (Math.Abs(y) > 400e3 || Math.Abs(h) > 3000e3) return;   // far off the ring: nothing to draw
            if (_rebuild != null && _rebuild.IsCompleted)
            {
                if (_rebuild.IsFaulted) { Off = true; Log.Line("ring water: the selection FAILED (turned off): " + _rebuild.Exception.GetBaseException()); return; }
                var t = _a; _a = _b; _b = t; _rebuild = null; Describe = _a.Describe();
            }
            _frames++;
            double above = Math.Max(2.0, Math.Abs(h));
            if (_rebuild == null && (double.IsNaN(_built.X) || (eye - _built).Length() > Math.Max(2.0, 0.004 * above) || _frames >= 120))
            {
                _frames = 0; _built = eye; var b = _b; b.SetFrame(frame); var at = eye;
                _rebuild = System.Threading.Tasks.Task.Run(() => { var sw = System.Diagnostics.Stopwatch.StartNew(); b.Build(at); SelectMs = sw.Elapsed.TotalMilliseconds; });
            }
            var sea = _a; int n = sea.Quads; if (n == 0) return;
            Vector3 var = Look.VarSamples(HydroWeather.Off ? Look.LandWind : HydroWeather.U10);
            var foot = (Vector3)(-(new Vector3D(frame[6], frame[7], frame[8]) * Math.Cos(th) + Vector3D.Cross(new Vector3D(frame[3], frame[4], frame[5]), new Vector3D(frame[6], frame[7], frame[8])) * Math.Sin(th)));
            float phase = FarWaterLayer.SnappedPhase(foot); Vector3 phaseUp = Look.PhaseUp(phase);
            for (int i = 0; i < n; i++)
            {
                Vector3D a = sea.Corners[4 * i], b = sea.Corners[4 * i + 1], c = sea.Corners[4 * i + 2], d = sea.Corners[4 * i + 3];
                FarWaterLayer.RingTri(eye, gpu, var, a, b, c, sea.Up[i], sea.Depth[i], sea.CellM[i], phase, phaseUp, sea.Flow[i]);
                FarWaterLayer.RingTri(eye, gpu, var, a, c, d, sea.Up[i], sea.Depth[i], sea.CellM[i], phase, phaseUp, sea.Flow[i]);
                LastTriangles += 2;
                // 2026-11-10 the ring's ice (its voxels near; from afar their LODs are too coarse for a 3 m sheet): the far sea's own ice
                // cover on the water, as FarIce draws it on a planet's frozen far water
                float ice = sea.IceOf[i];
                if (gpu && ice >= IceModel.MinShow && !IceDriver.Off)
                {
                    var up = sea.Up[i]; var mat = Emitter.Material(Liquids.WaterKind);
                    IceDriver.Tri(eye, a, b, c, up, up, up, ice, ice, ice, mat); IceDriver.Tri(eye, a, c, d, up, up, up, ice, ice, ice, mat); IceTriangles += 2;
                }
            }
            if (now >= _logNext) { _logNext = now + 60; Log.Line("PROBE ring water: " + Describe + "; select " + SelectMs.ToString("0.0") + " ms, draw " + LastMs.ToString("0.00") + " ms, " + LastTriangles + " triangles (+" + IceTriangles + " of ice); camera " + (h / 1000).ToString("0.0") + " km over sea level"); }
        }
    }
}
