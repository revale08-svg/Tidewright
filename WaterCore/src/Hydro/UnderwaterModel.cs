// 0.10.0: Revale's UnderwaterModel (Hopeless Water visual9, 2026-10-18), ported unchanged but for the namespace.
// WaterLook.K there is HydroSession.FogK here (the same 0.12 /m green extinction).
//
// UNDERWATER LOOK POLICY, game-free (LookPassCheck runs it against the built plugin).
//
// Suspended particulates ("marine snow"): the strongest cheap depth cue under water is small matter
// that stays where it is while you move through it. Visual8 rejected bubbles rebuilt around the camera
// because they followed you. Here every mote belongs to a fixed WORLD cell (Cell metres on a side): its
// place inside the cell comes from a hash of the cell's integer index alone, so the same cell always
// yields the same mote, wherever the eye is. Only cells within Radius are visited, so motes appear and
// vanish at the edge of that sphere (faded) instead of travelling with the camera. Each mote wanders
// a few centimetres on slow sines; there is no net drift, so it never leaves its cell.
//
// Sunlight left at a depth: Beer-Lambert along the refracted sun path, green extinction (WaterLook.K),
// the same scalar loss Crest's example "out-scattering" applies to environment lighting under water.
// Used to scale the engine's sun intensity while the camera is submerged; 1 at the surface, so there
// is no step when the camera crosses it.
using System;
using VRageMath;

namespace HopelessHydro
{
    internal static class UnderwaterModel
    {
        internal const double Cell = 1.5, Radius = 7.0, Wander = .12;
        internal const int MaxMotes = 384;      // expected ~180 in front of the eye; the cap is a bound, not a target

        internal struct Mote
        {
            internal Vector3D Pos;
            internal double Depth, Distance;
            internal float Size, Alpha;
        }

        static ulong Mix(ulong z)
        {
            z += 0x9E3779B97F4A7C15UL;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }
        static double Unit(ref ulong h) { h = Mix(h); return (h >> 11) * (1.0 / 9007199254740992.0); }
        static double Smooth(double a, double b, double x) { double t = Math.Max(0, Math.Min(1, (x - a) / (b - a))); return t * t * (3 - 2 * t); }

        /// <summary>The cell a world point belongs to (exposed for the anchoring test).</summary>
        internal static long CellIndex(double coordinate) { return (long)Math.Floor(coordinate / Cell); }

        /// <summary>Motes in front of the eye and below the surface. eyeDepth is the camera's depth under
        /// a locally flat surface whose up is 'up'. Returns how many were written to output.</summary>
        internal static int Collect(Vector3D eye, Vector3D forward, Vector3D up, double eyeDepth, double time, Mote[] output)
        {
            int n = 0, reach = (int)Math.Ceiling(Radius / Cell);
            long cx = CellIndex(eye.X), cy = CellIndex(eye.Y), cz = CellIndex(eye.Z);
            for (int dz = -reach; dz <= reach; dz++)
            for (int dy = -reach; dy <= reach; dy++)
            for (int dx = -reach; dx <= reach; dx++)
            {
                long ix = cx + dx, iy = cy + dy, iz = cz + dz;
                ulong h = Mix(unchecked((ulong)ix) ^ Mix(unchecked((ulong)iy) ^ Mix(unchecked((ulong)iz) ^ 0x5EA5A17EUL)));
                var p = new Vector3D((ix + Unit(ref h)) * Cell, (iy + Unit(ref h)) * Cell, (iz + Unit(ref h)) * Cell);
                // Cheap reject before the sines: out of range or behind, even after the largest wander.
                Vector3D r0 = p - eye;
                double reachSq = Radius + Wander * 1.75;
                if (Vector3D.Dot(r0, r0) > reachSq * reachSq || Vector3D.Dot(r0, forward) < .1 - Wander * 1.75) continue;
                double phase = Unit(ref h) * 6.2831853, rate = .45 + .45 * Unit(ref h);   // 7-14 s periods
                p += new Vector3D(Math.Sin(time * rate + phase), Math.Sin(time * rate * .8 + phase * 1.7),
                                  Math.Sin(time * rate * 1.2 + phase * 2.3)) * Wander;
                float size = .02f + .02f * (float)Unit(ref h);                           // 4-8 cm across
                if (Unit(ref h) < .12) size *= 2.2f;                                     // a few larger flecks
                Vector3D rel = p - eye;
                double dist = rel.Length();
                if (dist > Radius || dist < .2 || Vector3D.Dot(rel, forward) < .1) continue;
                double depth = eyeDepth - Vector3D.Dot(rel, up);
                if (depth < .15) continue;                                               // never above the water
                double alpha = Smooth(.25, .8, dist) * (1 - Smooth(Radius * .7, Radius, dist)) * Smooth(.15, .5, depth);
                // Never smaller than ~2 px (1080p, 60 deg): enlarge and dim instead, so far motes do not sparkle.
                float floorSize = (float)(dist * .0064);
                if (size < floorSize) { alpha *= (size / floorSize) * (size / floorSize); size = floorSize; }
                if (alpha < .01) continue;
                output[n++] = new Mote { Pos = p, Depth = depth, Distance = dist, Size = size, Alpha = (float)alpha };
                if (n == output.Length) return n;
            }
            return n;
        }

        /// <summary>Fraction of the sun's light left at 'depth' metres, for a sun whose elevation above the
        /// surface has cosine-to-up 'sunUp' (dot of sun direction and up). Refracted path, extinction k per
        /// metre, never below 'floor'.</summary>
        /// <summary>Direction toward the sun as seen from under a surface with normal 'up' (Snell, n = 1.333).
        /// 'toSun' points from the water toward the sun in air.</summary>
        internal static Vector3D ApparentSun(Vector3D toSun, Vector3D up)
        {
            double c = Math.Max(0, Vector3D.Dot(toSun, up));
            Vector3D along = toSun - up * Vector3D.Dot(toSun, up);
            double len = along.Length();
            double sinW = Math.Sqrt(Math.Max(0, 1 - c * c)) / 1.333, cosW = Math.Sqrt(1 - sinW * sinW);
            return len < 1e-9 ? up : up * cosW + along * (sinW / len);
        }

        internal static double SunLeft(double depth, double sunUp, double k, double floor)
        {
            if (!(depth > 0)) return 1;
            double c = Math.Max(0, Math.Min(1, sunUp));
            double sinWater = Math.Sqrt(1 - c * c) / 1.333;                              // Snell, n = 1.333
            double cosWater = Math.Sqrt(Math.Max(.05, 1 - sinWater * sinWater));
            return Math.Max(floor, Math.Exp(-k * depth / cosWater));
        }
    }
}
