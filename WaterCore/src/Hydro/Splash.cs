// SPLASHES (0.5.0), after Star Citizen's impact splash (vault: "Star Citizen water part 3"; technique only):
// four layers, all scaled by how hard the water was hit -- a tall narrow jet, droplets thrown out in a wider
// cone, a crown ringing the hole, and mist. Their numbers are not ours to copy as they stand (a 35 m/s jet is
// a missile's splash; their gravity is 3.5 times real): here every speed is a share of the impact speed and
// gravity is the planet's own. The shares, counts, sizes and lives are CHOSEN; the shape is theirs.
//   jet      12 drops at 1.2 x impact, within 5 degrees of up
//   drops    20 drops at 0.8 x impact, within 20 degrees
//   crown    16 drops in a ring, 0.3 x impact out and 0.4 x up
//   mist      3 puffs that grow to 1.5 m over 2 s and fade
// A drop that falls back to the water is gone. Billboards only: nothing here touches physics.
using System;
using VRage.Game;
using VRage.Utils;
using VRageMath;
using VRageRender;

namespace HopelessHydro
{
    internal static class Splash
    {
        struct P { public Vector3D Pos, Vel, Up; public float Age, Life, Size, Grow; public byte Kind; }
        const int Max = 512;
        static readonly P[] _p = new P[Max];
        static int _n;
        internal static int Splashes, Drops;
        static MyStringId _mist;
        static bool _ids;
        // This seed controls only the decorative splash crown and mist placement.
        static readonly Random _rnd = new Random(HopelessWaters.Credit.CosmeticSeed);

        /// <summary>The water at 'at' was hit at 'impact' m/s (into it, along -up).</summary>
        internal static void At(Vector3D at, Vector3D up, double impact)
        {
            if (impact < 1.0) return;
            Splashes++;
            Vector3D t1 = Vector3D.Normalize(Vector3D.Cross(up, Math.Abs(up.Z) < 0.9 ? Vector3D.UnitZ : Vector3D.UnitX)), t2 = Vector3D.Cross(up, t1);
            float k = (float)Math.Min(1.0, impact / 10.0);
            Layer(at, up, t1, t2, (int)Math.Ceiling(12 * k), 1.2 * impact, 5, 0.08f, 1.5f, 0);
            Layer(at, up, t1, t2, (int)Math.Ceiling(20 * k), 0.8 * impact, 20, 0.04f, 2.5f, 0);
            for (int i = 0, n = (int)Math.Ceiling(16 * k); i < n; i++)
            {
                double a = 2 * Math.PI * i / n + _rnd.NextDouble() * 0.2;
                var dir = t1 * Math.Cos(a) + t2 * Math.Sin(a);
                Add(new P { Pos = at + dir * 0.3, Vel = dir * (0.3 * impact) + up * (0.4 * impact), Up = up, Life = 2f, Size = 0.12f, Kind = 0 });
            }
            for (int i = 0; i < 3; i++)
                Add(new P { Pos = at + up * 0.3 + t1 * (_rnd.NextDouble() - 0.5) * 0.6 + t2 * (_rnd.NextDouble() - 0.5) * 0.6, Vel = up * 0.3, Up = up, Life = 2f, Size = 0.3f, Grow = 0.6f * k, Kind = 1 });
        }

        static void Layer(Vector3D at, Vector3D up, Vector3D t1, Vector3D t2, int n, double speed, double coneDeg, float size, float life, byte kind)
        {
            for (int i = 0; i < n; i++)
            {
                double a = _rnd.NextDouble() * 2 * Math.PI, c = Math.Cos(coneDeg * Math.PI / 180 * Math.Sqrt(_rnd.NextDouble()));
                double sn = Math.Sqrt(Math.Max(0, 1 - c * c));
                var dir = up * c + (t1 * Math.Cos(a) + t2 * Math.Sin(a)) * sn;
                Add(new P { Pos = at, Vel = dir * speed * (0.7 + 0.3 * _rnd.NextDouble()), Up = up, Life = life, Size = size * (0.7f + 0.6f * (float)_rnd.NextDouble()), Kind = kind });
            }
        }

        static void Add(P p) { if (_n < Max) { _p[_n++] = p; Drops++; } }

        static readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
        static double _last = -1;

        /// <summary>Each frame: move them by the real time since the last frame, then draw what is left.</summary>
        internal static void Draw(double g)
        {
            double now = _clock.Elapsed.TotalSeconds, dt = _last < 0 ? 1 / 60.0 : now - _last;
            _last = now;
            if (_n == 0) return;
            if (dt <= 0 || dt > 0.1) dt = 1 / 60.0;   // a hitch or a pause does not throw them across the sky
            Step(dt, g, p => { var w = HydroSession.WaterAt(p); return w.Hit && w.Depth > 0; });
            if (!_ids) { _mist = MyStringId.GetOrCompute("Smoke_lit"); _ids = true; }
            for (int i = 0; i < _n; i++)
            {
                var p = _p[i];
                if (p.Kind == 0) continue;
                float fade = 1 - p.Age / p.Life;
                MyTransparentGeometry.AddPointBillboard(_mist, new Vector4(0.9f, 0.93f, 0.95f, 1f) * (0.18f * fade), p.Pos, p.Size, 0f, -1, MyBillboard.BlendTypeEnum.Standard);
            }
        }

        /// <summary>Game-free (test/SplashCheck): drops fall under g along their own up, mist rises and grows;
        /// a drop on its way down that is in the water is gone, and anything past its life is gone.</summary>
        internal static void Step(double dt, double g, Func<Vector3D, bool> inWater)
        {
            for (int i = 0; i < _n; i++)
            {
                var p = _p[i];
                p.Age += (float)dt;
                if (p.Kind == 0) { p.Vel -= p.Up * (g * dt); p.Pos += p.Vel * dt; }
                else { p.Pos += p.Vel * dt; p.Size += p.Grow * (float)dt; }
                bool gone = p.Age >= p.Life;
                if (!gone && p.Kind == 0 && Vector3D.Dot(p.Vel, p.Up) < 0 && inWater(p.Pos)) gone = true;   // fell back in
                if (gone) { _p[i] = _p[--_n]; i--; continue; }
                _p[i] = p;
            }
        }

        internal static int Count { get { return _n; } }
        internal static int CountKind(byte kind) { int c = 0; for (int i = 0; i < _n; i++) if (_p[i].Kind == kind) c++; return c; }
        internal static double Highest(Vector3D at, Vector3D up) { double h = double.NegativeInfinity; for (int i = 0; i < _n; i++) if (_p[i].Kind == 0) h = Math.Max(h, Vector3D.Dot(_p[i].Pos - at, up)); return h; }
        internal static double Widest(Vector3D at, Vector3D up) { double w = 0; for (int i = 0; i < _n; i++) { var d = _p[i].Pos - at; d -= up * Vector3D.Dot(d, up); w = Math.Max(w, d.Length()); } return w; }

        internal static void Clear() { _n = 0; }
    }
}
