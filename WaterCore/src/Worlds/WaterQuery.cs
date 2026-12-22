// 2026-11-05 THE ONE PUBLIC WATER QUERY OF HOPELESS WATERS (owner: "go" on "give Biosphere a fixed, named interface for water level and
// ownership, so a test can check that fish stay inside drawn water"). 2026-11-04: Biosphere set its fish height from Water's level alone
// while Hydro had taken the area over -- the fish swam in the air. This answers for the water that is DRAWN at a point, whichever part
// draws it:
//   Hydro's region first (HydroSession.WaterAt: a column at least SurfaceMesh.DrawMin deep; it already steps aside where Water draws),
//   then Water's bodies (WaterBody.At: its lakes and seas).
// Stable: public, versioned (Version), plain arguments only -- a consumer may bind it by name ("HopelessWaters.WaterQuery", "At") or
// reference the DLL. Members are added, never changed; a change of meaning raises Version.
using System;
using VRageMath;

namespace HopelessWaters
{
    public static class WaterQuery
    {
        /// <summary>The contract's version: 1 = At as below.</summary>
        public const int Version = 1;
        /// <summary>Who draws the water At found: 0 none, 1 Hopeless Water's body (lake, sea, river), 2 Hydro's region.</summary>
        public const int OwnerNone = 0, OwnerWater = 1, OwnerHydro = 2;

        /// <summary>The drawn water at a world point. True when the point is in a drawn water column (under or above its surface):
        /// depth = metres under the drawn surface (negative: above it), surfaceRadius = that surface's distance from the planet's
        /// centre (centre given), up = away from the centre through the point, owner = who draws it. False: no drawn water here.</summary>
        public static bool At(Vector3D world, out double depth, out double surfaceRadius, out Vector3D centre, out Vector3D up, out int owner)
        {
            depth = double.NaN; surfaceRadius = double.NaN; centre = Vector3D.Zero; up = Vector3D.Zero; owner = OwnerNone;
            try
            {
                var h = HopelessHydro.HydroSession.WaterAt(world);
                if (h.Hit)
                {
                    depth = h.Depth; surfaceRadius = h.SurfaceRadius; centre = h.Centre; up = h.Up; owner = OwnerHydro;
                    Asked++; HydroAnswers++; return true;
                }
                var w = HopelessWater.WaterBody.At(world);
                if (w.Hit)
                {
                    depth = w.Depth; surfaceRadius = w.SurfaceRadius + w.Wave; centre = w.Centre; up = w.Up; owner = OwnerWater;
                    Asked++; WaterAnswers++; return true;
                }
            }
            catch (Exception ex) { Faults++; LastFault = ex.GetType().Name + ": " + ex.Message; }
            Asked++; return false;
        }

        /// <summary>Probe counts (logged by the coordinator's status line).</summary>
        public static long Asked, HydroAnswers, WaterAnswers, Faults;
        public static string LastFault;
        public static string Describe()
        {
            return "water query v" + Version + ": asked " + Asked + " (Hydro answered " + HydroAnswers + ", Water " + WaterAnswers + ", none " + (Asked - HydroAnswers - WaterAnswers)
                + (Faults > 0 ? ", " + Faults + " faults, last " + LastFault : "") + ")";
        }
    }
}
