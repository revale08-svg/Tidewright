// 2026-10-24 SPLASHES AND SPRAY BY THE PHYSICS (Hopeless Worlds, shared: Hopeless Water's interaction, and Hydro's). Owner: "can we
// add propagating waves and foam from player and grid interaction plus splashes and water displacement from both".
//
// A WATER ENTRY by a body of radius R at U (Aristoff, Truscott, Techet & Bush 2010, 'The water entry of decelerating spheres';
// Duclaux et al. 2007; Gekle & Gordillo 2010 for the jet), in the Froude number F = U^2 / (g R):
//   - the CROWN: a sheet thrown up round the hole, at 0.5 - 1 U and 60 - 75 degrees (GUESS within their films: no clean law
//     was published for its height), as drops round a ring of the body's size;
//   - the CAVITY behind it (F over 4: no air cavity below that) pinches off at t = 2.2 sqrt(R / g) after the entry, whatever U,
//     and its collapse throws the WORTHINGTON JET straight up -- 3x the cavity's collapse speed (Gekle & Gordillo); here 1.5 U,
//     at most 30 m/s (GUESS: their collapse speed is not U), in a cone of 5 degrees, and its drops fall back;
//   - MIST over it, the size of the hole and growing.
// SPRAY from wind over the water: spume tears off from 8-11 m/s (Andreas, Jones & Fairall 2010) -- a thruster's outwash over
// that throws drops out along the surface, at half its speed, 10-30 degrees up, from the ring where its jet spreads; mist past
// 11 m/s. Drops go to the GPU particles when that path is on. The old CPU card named Textures\Particles\circle_white.dds,
// which is not in the game, so those billboards are not drawn. Mist stays the game's own smoke. A drop falling back into the
// water is gone. Nothing here touches physics.
using System;
using System.Collections.Generic;
using VRage.Game;
using VRage.Utils;
using VRageMath;
using VRageRender;

namespace HopelessWorlds
{
    internal static class Splashes
    {
        struct P { public Vector3D Pos, Vel, Up; public float Age, Life, Size, Grow, Alpha; public byte Kind; }
        struct Later { public Vector3D At, Up; public double Speed, R, When; }
        internal const int Max = 2048;
        static readonly P[] _p = new P[Max];
        static int _n;
        static readonly List<Later> _later = new List<Later>();
        static readonly Random _rnd = new Random(11);
        internal static int Entries, Jets, Sprays;
        static double _now;
        // 2026-11-11 (the Overlord: "use the new particles"): when set, the drops go to the GPU's diffuse particles (Hopeless Waters'
        // GpuDiffuseFx: classified spray / foam / bubbles where they are, drawn as streaks and lace) instead of round CPU billboards.
        // GpuPlane(at, up, reach): the water's record at the splash's point, or -1 (then the drops stay here as before). The mist stays here:
        // it is a cloud that grows, not drops.
        internal static Func<Vector3D, Vector3D, double, int> GpuPlane; internal static Action<int, Vector3D, Vector3D> GpuDrop;
        internal static long ToGpu;
        static int _gs = -1;
        static int Gpu(Vector3D at, Vector3D up, double reach) { var f = GpuPlane; if (f == null || GpuDrop == null) return -1; try { return f(at, up, reach); } catch (Exception) { return -1; } }
        static MyStringId _mist; static bool _ids;

        static Vector3D T1(Vector3D up) { return Vector3D.Normalize(Vector3D.Cross(up, Math.Abs(up.Z) < 0.9 ? Vector3D.UnitZ : Vector3D.UnitX)); }

        /// <summary>A body of radius r (m) came into the water at 'at' (up: the surface's) at u m/s, into it.</summary>
        internal static void Entry(Vector3D at, Vector3D up, double u, double r, double g)
        {
            if (u < 1 || r <= 0) return;
            Entries++;
            r = Math.Min(r, 20);
            var t1 = T1(up); var t2 = Vector3D.Cross(up, t1);
            double F = u * u / (g * r);
            _gs = Gpu(at, up, Math.Pow(Math.Min(30, 1.5 * u), 2) / (2 * g) + r);   // the reach: the jet's height
            double k = Math.Min(1, u / 10) * Math.Min(3, Math.Sqrt(r / 0.25));   // how much: the speed, and the body's size (0.25 m: a person)
            // the crown: drops round the hole
            int nc = (int)Math.Min(160, Math.Ceiling(24 * k));
            // Lift drops above the GpuDiffuse kernel ball (hc = 0.10 m) so D_FStepE classifies them
            // as ballistic airborne spray (cls = 1) on frame 1 instead of zeroing their velocity as flat foam.
            const double LaunchLift = 0.14;
            for (int i = 0; i < nc; i++)
            {
                double a = 2 * Math.PI * (i + _rnd.NextDouble() * 0.5) / nc;
                double el = (60 + 15 * _rnd.NextDouble()) * Math.PI / 180, v = u * (0.5 + 0.5 * _rnd.NextDouble());
                var dir = (t1 * Math.Cos(a) + t2 * Math.Sin(a));
                Add(new P { Pos = at + up * LaunchLift + dir * r, Vel = dir * (v * Math.Cos(el)) + up * (v * Math.Sin(el)), Up = up, Life = 3f, Size = (float)(0.04 + 0.03 * r), Alpha = 0.8f, Kind = 0 });
            }
            // the mist over the hole
            double mistUp = Math.Min(3.5, 0.3 + 0.12 * u);
            float mistAlpha = (float)Math.Min(0.36, 0.20 + 0.006 * u);
            for (int i = 0; i < 3; i++)
                Add(new P { Pos = at + up * (LaunchLift + 0.3 * r) + (t1 * (_rnd.NextDouble() - 0.5) + t2 * (_rnd.NextDouble() - 0.5)) * r, Vel = up * mistUp, Up = up, Life = 2.5f, Size = (float)(0.6 * r + 0.2), Grow = (float)(0.5 * r * Math.Min(1, u / 10)), Alpha = mistAlpha, Kind = 1 });
            // the cavity's jet, later
            if (F > 4) _later.Add(new Later { At = at, Up = up, Speed = Math.Min(30, 1.5 * u), R = r, When = _now + 2.2 * Math.Sqrt(r / g) });
            _gs = -1;
        }

        /// <summary>A brief fan outside the hull where the buoyancy solver found wave re-entry.</summary>
        internal static void HullEntry(Vector3D at, Vector3D up, Vector3D outward, double speed, double radius, double gravity)
        {
            if (speed < 1 || gravity <= 0 || radius <= 0) return;
            Entries++;
            outward -= up * Vector3D.Dot(outward, up);
            if (outward.LengthSquared() < 1e-6) return;
            outward.Normalize();
            var side = Vector3D.Cross(up, outward);
            double width = Math.Min(radius, 0.65);
            _gs = Gpu(at, up, width + speed * speed / (2 * gravity));
            int count = Math.Min(22, 6 + (int)(speed * 2));
            const double LaunchLift = 0.14;
            for (int i = 0; i < count; i++)
            {
                double spread = 2 * (i + _rnd.NextDouble()) / count - 1;
                var dir = Vector3D.Normalize(outward + side * spread);
                double kick = speed * (0.32 + 0.34 * _rnd.NextDouble());
                Add(new P {
                    Pos = at + up * LaunchLift + dir * (0.04 + width * 0.35),
                    Vel = (dir * 0.78 + up * 0.62) * kick, Up = up,
                    Life = 0.85f, Size = (float)(0.022 + 0.017 * width), Alpha = 0.68f, Kind = 0
                });
            }
            Add(new P { Pos = at + outward * (0.08 + 0.15 * width) + up * 0.09, Vel = outward * (0.06 * speed) + up * 0.22,
                Up = up, Life = 0.42f, Size = (float)(0.10 + width * 0.30), Grow = 0.26f, Alpha = 0.075f, Kind = 1 });
            _gs = -1;
        }

        /// <summary>A jet of air over the water at 'at': its outwash u (m/s) at the surface, spread to s (m); this frame's dt.</summary>
        internal static void Spray(Vector3D at, Vector3D up, double u, double s, double dt, Vector3D hdir = default(Vector3D), double cosBeta = 0)
        {
            if (u < 8) return;
            Sprays++;
            var t1 = T1(up); var t2 = Vector3D.Cross(up, t1);
            hdir -= up * Vector3D.Dot(hdir, up);
            bool biased = cosBeta > 1e-3 && hdir.LengthSquared() > 1e-6;
            if (biased) hdir.Normalize();
            double bias = biased ? Math.Min(0.85, cosBeta * 0.9) : 0;
            _gs = Gpu(at, up, u * u / 9.81 + 2 * s);
            double rate = Math.Min(400, 6 * (u - 8) * Math.Max(1, s));      // drops a second (CHOSEN)
            int n = (int)(rate * dt + _rnd.NextDouble());
            // Lift thruster spray drops above the GpuDiffuse kernel ball (hc = 0.10 m) so D_FStepE classifies them
            // as ballistic airborne spray (cls = 1) on frame 1 instead of freezing them as motionless flat foam rings.
            const double LaunchLift = 0.16;
            for (int i = 0; i < n; i++)
            {
                double a = _rnd.NextDouble() * 2 * Math.PI, rr = s * (0.65 + 1.45 * _rnd.NextDouble());
                var radial = t1 * Math.Cos(a) + t2 * Math.Sin(a);
                var dir = biased ? Vector3D.Normalize(radial + hdir * bias) : radial;
                double el = (15 + 23 * _rnd.NextDouble()) * Math.PI / 180, v = 0.5 * u * (0.6 + 0.4 * _rnd.NextDouble());
                if (biased) v *= 0.7 + 0.5 * Math.Max(0, Vector3D.Dot(dir, hdir));
                Add(new P { Pos = at + up * LaunchLift + dir * rr, Vel = dir * (v * Math.Cos(el)) + up * (v * Math.Sin(el)), Up = up, Life = 2.5f, Size = 0.06f, Alpha = 0.7f, Kind = 0 });
            }
            if (u > 11 && _rnd.NextDouble() < dt * 2.2)
            {
                double a = _rnd.NextDouble() * 2 * Math.PI;
                var radial = t1 * Math.Cos(a) + t2 * Math.Sin(a);
                var dir = biased ? Vector3D.Normalize(radial + hdir * bias) : radial;
                double mistSpeed = 0.35 * u;
                if (biased) mistSpeed *= 0.7 + 0.5 * Math.Max(0, Vector3D.Dot(dir, hdir));
                Add(new P { Pos = at + dir * (s * 1.35) + up * 0.55, Vel = dir * mistSpeed + up * 0.85, Up = up, Life = 1.35f, Size = (float)Math.Max(0.75, 0.55 * s), Grow = (float)(0.45 * s), Alpha = 0.055f, Kind = 1 });
            }
            _gs = -1;
        }

        static void Add(P p)
        {
            if (_gs >= 0 && p.Kind == 0) { ToGpu++; GpuDrop(_gs, p.Pos, p.Vel); return; }
            if (_n < Max) _p[_n++] = p;
        }

        /// <summary>Game-free (a check can run it): the jets whose time has come, then every drop moved by dt under g.</summary>
        internal static void Step(double dt, double g, Func<Vector3D, bool> inWater)
        {
            _now += dt;
            for (int i = 0; i < _later.Count; i++)
            {
                var L = _later[i]; if (L.When > _now) continue;
                Jets++;
                var t1 = T1(L.Up); var t2 = Vector3D.Cross(L.Up, t1);
                _gs = Gpu(L.At, L.Up, L.Speed * L.Speed / (2 * g) + L.R);
                int n = (int)Math.Min(60, 10 + 10 * L.R);
                for (int k = 0; k < n; k++)
                {
                    double a = _rnd.NextDouble() * 2 * Math.PI, c = Math.Cos(5 * Math.PI / 180 * Math.Sqrt(_rnd.NextDouble())), sn = Math.Sqrt(1 - c * c);
                    var dir = L.Up * c + (t1 * Math.Cos(a) + t2 * Math.Sin(a)) * sn;
                    Add(new P { Pos = L.At + L.Up * 0.14, Vel = dir * (L.Speed * (0.6 + 0.4 * _rnd.NextDouble())), Up = L.Up, Life = 4f, Size = (float)(0.05 + 0.04 * L.R), Alpha = 0.85f, Kind = 0 });
                }
                _later.RemoveAt(i--); _gs = -1;
            }
            for (int i = 0; i < _n; i++)
            {
                var p = _p[i];
                p.Age += (float)dt;
                if (p.Kind == 0) { p.Vel -= p.Up * (g * dt); p.Pos += p.Vel * dt; }
                else { p.Pos += p.Vel * dt; p.Size += p.Grow * (float)dt; }
                bool gone = p.Age >= p.Life;
                if (!gone && p.Kind == 0 && Vector3D.Dot(p.Vel, p.Up) < 0 && inWater != null && inWater(p.Pos)) gone = true;
                if (gone) { _p[i] = _p[--_n]; i--; continue; }
                _p[i] = p;
            }
        }

        static readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
        static double _last = -1;

        /// <summary>The game thread, each frame: step by the real time since the last frame, draw what is left.</summary>
        internal static void Draw(double g, Func<Vector3D, bool> inWater)
        {
            double t = _clock.Elapsed.TotalSeconds, dt = _last < 0 ? 1 / 60.0 : t - _last; _last = t;
            if (dt <= 0 || dt > 0.1) dt = 1 / 60.0;
            if (_n == 0 && _later.Count == 0) { _now += dt; return; }
            Step(dt, g, inWater);
            if (!_ids) { _mist = MyStringId.GetOrCompute("Smoke_lit"); _ids = true; }
            for (int i = 0; i < _n; i++)
            {
                var p = _p[i]; if (p.Kind == 0) continue;
                float fade = 1 - p.Age / p.Life;
                MyTransparentGeometry.AddPointBillboard(_mist, new Vector4(0.9f, 0.93f, 0.95f, 1f) * (p.Alpha * fade), p.Pos, p.Size, 0f, -1, MyBillboard.BlendTypeEnum.Standard);
            }
        }

        internal static int Count { get { return _n; } }
        internal static int Pending { get { return _later.Count; } }
        internal static double Highest(Vector3D at, Vector3D up) { double h = double.NegativeInfinity; for (int i = 0; i < _n; i++) if (_p[i].Kind == 0) h = Math.Max(h, Vector3D.Dot(_p[i].Pos - at, up)); return h; }
        internal static void Clear() { _n = 0; _later.Clear(); }
    }
}
