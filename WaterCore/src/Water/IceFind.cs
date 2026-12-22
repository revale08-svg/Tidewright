// 2026-10-28 "/water frozen [n]" -- owner: "could you build in a way for me to use a chat command to go to a frozen lake? Im having trouble
// finding one now". Takes the player to the n-th nearest frozen lake of the planet's manifest (1 = the nearest), over its deepest water
// found (the closed basin's seed is its deepest water: SheetLakes.ClosedBasin), LiftM over the water. Frozen as the voxel ice reads it:
// PlanetWater's sample there (Hopeless Volumetrics' air where it is live, else the manifest's climate), ice at least IceModel.Walkable.
// Only the player on foot or with a jetpack is moved (not a ship: leave the seat first).
using System;
using System.Collections.Generic;
using Sandbox.ModAPI;
using VRage.Game.ModAPI;
using VRage.ModAPI;
using VRageMath;
using HopelessWorlds;

namespace HopelessWater
{
    internal static class IceFind
    {
        internal const double LiftM = 40, Step = 25, MinDepth = 3; internal const int MaxLook = 400;

        /// <summary>Game-free: the manifest's lakes in order of distance from dir (angle), those with an outline (area).</summary>
        internal static List<int> ByDistance(Manifest m, Vector3D dir)
        {
            var list = new List<int>(); var dist = new List<double>();
            for (int L = 0; L < m.Lakes.Length; L++) { if (!(m.Lakes[L].Area > 0)) continue; list.Add(L); dist.Add(-Vector3D.Dot(m.Lakes[L].Dir, dir)); }
            var keys = dist.ToArray(); var vals = list.ToArray(); Array.Sort(keys, vals);
            return new List<int>(vals);
        }

        /// <summary>Game-free: lake L's tile built exactly as the game builds it (SheetLakes.ScanBodies, BuildBodyTile, ClosedBasin), and its
        /// deepest wet cell: the direction, the depth, the tile's level (world radius). False: the tile holds no water. MEASURED (BasinCheck
        /// B4): the deepest point of the manifest's outline alone was not in the basin for lake 2385 -- it drains -- so the tile decides.</summary>
        internal static bool Spot(Manifest m, int L, double radius, double level, Func<Vector3D, double> ground, out Vector3D dir, out double depth, out double tileLevel)
        {
            dir = m.Lakes[L].Dir; depth = 0; tileLevel = double.NaN;
            SheetLakes.BodyWant bw = null;
            foreach (var w in SheetLakes.ScanBodies(m, m.Lakes[L].Dir, radius, true)) if (w.Body == L) { bw = w; break; }
            if (bw == null) return false;
            var g = new TangentGrid(bw.Centre, radius, bw.Cell, bw.N);
            var T = SheetLakes.BuildBodyTile(g, ground, level, d => m.LakeNear(d, L), d => m.LakeAt(d) == L, true);
            if (T.WetCells == 0) return false;
            int best = -1; float bd = 0; int n = g.N;
            for (int i = 0; i < n * n; i++) if (T.Wet[i] && T.Level - T.Ground[i] > bd) { bd = T.Level - T.Ground[i]; best = i; }
            if (best < 0 || bd < MinDepth) return false;
            dir = g.Dir(best % n + .5, best / n + .5); depth = bd; tileLevel = g.R0 + T.Level;
            return true;
        }

        internal static string Go(string[] a)
        {
            int want = 1; if (a.Length > 1 && !int.TryParse(a[1], out want)) return "use: " + Brand.Command + " frozen [n] -- n = 1 the nearest frozen lake, 2 the next, ...";
            want = Math.Max(1, want);
            var ses = MyAPIGateway.Session; var ch = ses != null && ses.Player != null ? ses.Player.Character : null;
            if (ch == null || ch.IsDead) return "no character to move";
            if (ch.Parent != null) return "leave your seat first (a ship is not moved)";
            var planet = Sandbox.Game.Entities.MyGamePruningStructure.GetClosestPlanet(ch.GetPosition());
            var m = SheetLakes.Man; var surf = SheetLakes.Surf;
            if (planet == null || m == null || surf == null || !ReferenceEquals(surf.Planet, planet)) return "no water manifest for this planet yet";
            if (SeaIce.Off) return "ice is off (IceModel.Enabled)";
            Vector3D centre = planet.PositionComp.GetPosition(), here = Vector3D.Normalize(ch.GetPosition() - centre);
            double k = ManifestSource.Scale(m, planet.MinimumRadius), shift = SheetLakes.DatumShift();
            int found = 0, looked = 0, dry = 0, open = 0;
            foreach (int L in ByDistance(m, here))
            {
                if (++looked > MaxLook) break;
                double level = m.Lakes[L].Level * k + shift;
                if (!SheetLakes.BasinLevel(L, ref level)) { dry++; continue; }
                WaterSample s;
                if (!PlanetWater.At(centre + m.Lakes[L].Dir * level, out s) || !s.Frozen) { open++; continue; }
                Vector3D d; double depth, tl;
                if (!Spot(m, L, surf.Radius, level, dd => surf.Height(dd), out d, out depth, out tl)) { dry++; continue; }
                if (++found < want) continue;
                level = tl;
                var to = centre + d * (level + LiftM);
                ch.SetPosition(to);
                if (ch.Physics != null) { ch.Physics.LinearVelocity = Vector3.Zero; ch.Physics.AngularVelocity = Vector3.Zero; }
                double km = Math.Acos(Math.Max(-1, Math.Min(1, Vector3D.Dot(here, d)))) * level / 1000;
                string msg = "frozen lake " + found + ": lake " + L + ", " + km.ToString("0.0") + " km from where you were; ice " + (s.Ice * 100).ToString("0") + " cm"
                           + (VolWeather.Live ? " (Hopeless Volumetrics' air)" : " (the manifest's climate)") + ", water about " + depth.ToString("0") + " m deep under you; you are " + LiftM.ToString("0")
                           + " m over it -- use the jetpack; the voxel ice forms round you in a few seconds (" + looked + " lakes looked at, " + open + " open, " + dry + " with no basin)";
                Log.Line("ice find: " + msg + " -- at " + to);
                return msg;
            }
            return "no frozen lake found in the " + Math.Min(looked, MaxLook) + " nearest (" + open + " open water, " + dry + " with no basin)" + (found > 0 ? "; only " + found + " frozen" : "");
        }
    }
}
