// HOPELESS WORLDS SHARED SOURCE (Hydro 0.18.0 / Water 0.10.0, 2026-10-23): compiled into BOTH Hopeless Hydro and Hopeless Water,
// kept byte-identical (Hydro's src/worlds is the master).
//
// THE WIND OVER THE OPEN SEA, BY LATITUDE. Owner, 2026-10-23, with a GIF of a storm sea (white breaking crests, spray torn off them,
// foam streaks): "I want it to look like [the gif] but only at sea. You can look up where this would actually occur." Asked how
// often, he chose: the storm belts ALWAYS rough there.
//
// WHERE (looked up 2026-10-23):
//   - Beaufort 8-10 (gale to storm, 17-28 m/s: "edges of crests begin to break into spindrift", "dense streaks of foam", "very high
//     waves with long overhanging crests") is the sea of the extratropical storm tracks. Young 1999 (Int. J. Climatology, the
//     Geosat/Topex climatology): the Southern Ocean between South Africa and Australia is the roughest water on Earth (winter wind
//     about 15 m/s, Hs peaking at 5.4 m), the North Atlantic and North Pacific about as rough in winter (15.1 m/s, Hs 5.2 m) and
//     far calmer in summer (7.9 m/s, 2.5 m); the strongest westerlies blow at 50-60 S all year (Australian Antarctic Division).
//     Even there gales are not constant on Earth (Yuan 2004, QuikSCAT: winds over 15 m/s about 5 % of the time, over 20 m/s about 1 %);
//     the owner chose the storm belts permanently at gale-to-storm strength.
//   - The trade winds (about 10-25 deg) are a steady breeze; the doldrums at the equator and the subtropical highs near 30 deg are
//     light; the polar easterlies moderate (Young 1999: wind and wave height fall steadily from high to low latitudes; equatorial
//     waters calm with little seasonal change). Tropical cyclones are the only storm seas of the tropics (not modelled here: the
//     game's own weather still raises the wind anywhere).
//
// THE PROFILE (m/s at 10 m, |latitude| in degrees; CHOSEN from the above -- a smooth curve through these, the south's belt the
// stronger one as on Earth):
// 2026-12-26 (owner: the sea to match the reference footage): the low latitudes raised by about 2.5 m/s -- a living sea with caps.
//      0  doldrums           6.5        Beaufort 4
//     15  trade winds        9.0        Beaufort 5
//     30  subtropical high   7.5        Beaufort 4
//     47-58 STORM BELT       south 25 (Beaufort 10, storm), north 21 (Beaufort 9, strong gale)  -- the owner's "always rough"
//     72+ polar easterlies   8.0        Beaufort 5
// Latitude is the manifest's (Manifest.Ocean: asin of the planet-frame direction's Y).
// The game's weather may raise the wind but never lowers the sea's own: U10 = max(climate, the weather's wind).
//
// 2026-12-17: CalmWind.cs added for natural still-lake calm/breeze cycle (15 min + 1430 s harmonics + spatial phase from dir for varied regional still spells, flat trough at 0.0 with ~35-40% time <0.25). LakeWind and OceanWind replace the hardcoded 5 m/s and BodyWind. Non-manifest /water ocean (Body==-2 name "ocean*") now gets OceanWind for calm low-lat swells while preserving storm belts and exact SeaWind.* numerical outputs (Wave15Check/OpticsCheck 100% green). /water wind command wires OverrideU10 + OverrideGen for instant rebuilds. HydroWeather wires override snap too.

using System;
using VRageMath;

namespace HopelessWorlds
{
    internal static class SeaWind
    {
        // |latitude| (deg) and U10 (m/s): the curve's nodes, south and north (CHOSEN, see the header)
        static readonly double[] Lat = { 0, 5, 15, 25, 30, 36, 47, 58, 66, 72, 90 };
        static readonly double[] South = { 6.5, 7.0, 9.0, 9.0, 7.5, 8.5, 25.0, 25.0, 12.0, 8.0, 8.0 };
        static readonly double[] North = { 6.5, 7.0, 9.0, 9.0, 7.5, 8.5, 21.0, 21.0, 11.0, 8.0, 8.0 };

        /// <summary>The climate's wind at 10 m over the open sea at latitude latDeg (signed, south negative).</summary>
        internal static double AtLatitude(double latDeg)
        {
            var v = latDeg < 0 ? South : North;
            double a = Math.Min(90, Math.Abs(latDeg));
            for (int i = 0; i + 1 < Lat.Length; i++)
            {
                if (a > Lat[i + 1]) continue;
                double t = (a - Lat[i]) / (Lat[i + 1] - Lat[i]);
                t = t * t * (3 - 2 * t);                       // flat at every node: no kink in the curve
                return v[i] + (v[i + 1] - v[i]) * t;
            }
            return v[v.Length - 1];
        }

        /// <summary>At a planet-frame direction (unit, the manifest's frame).</summary>
        internal static double At(Vector3D dir)
        {
            double y = Math.Max(-1, Math.Min(1, dir.Y / Math.Max(1e-12, dir.Length())));
            return AtLatitude(Math.Asin(y) * 180 / Math.PI);
        }

        /// <summary>The sea's wind with the game's weather on it: the weather may raise it, never lower it.</summary>
        internal static double WithWeather(Vector3D dir, double weatherU10)
        {
            double c = At(dir);
            return double.IsNaN(weatherU10) ? c : Math.Max(c, weatherU10);
        }

        /// <summary>The Beaufort number of a wind (WMO's upper bounds, m/s).</summary>
        internal static int Beaufort(double u10)
        {
            double[] top = { 0.5, 1.5, 3.3, 5.5, 7.9, 10.7, 13.8, 17.1, 20.7, 24.4, 28.4, 32.6 };
            for (int b = 0; b < top.Length; b++) if (u10 < top[b]) return b;
            return 12;
        }
    }
}
