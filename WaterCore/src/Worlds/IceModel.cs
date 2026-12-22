// HOPELESS WORLDS SHARED SOURCE: compiled into BOTH Hopeless Hydro and Hopeless Water, and kept byte-identical in both trees
// (Hydro's src/worlds is the master; Water's build refuses to compile a copy that differs). Owner, 2026-10-21: Water gets every
// liquid kind Hydro has. Namespace HopelessWorlds; it logs through WLog, which each plugin points at its own log.
// THE ICE'S PHYSICS (Hopeless Worlds, 2026-10-21; from Hydro's Ice.cs): Ashton's growth, Bilello's melt, Gold's load, the
// freeboard, the starting cover a climate keeps, the weather's pull on the air. Game-free (IceCheck).
using System;

namespace HopelessWorlds
{
    /// <summary>The ice's physics, game-free (IceCheck).</summary>
    internal static class IceModel
    {
        /// <summary>When true, seasonal sea/lake ice formation runs. Default false so oceans and lakes stay liquid.</summary>
        internal static bool Enabled = false;
        public const double K = 2.24, Rho = 916.8, L = 3.34e5, Hs = 20, MeltPerDegreeDay = 0.01;
        public const double MaxCurrent = 0.6, GoldA = 3.5, Walkable = 0.10, MinShow = 0.002, MaxThick = 3.0;
        public const double FreshFreeze = 0.0, SeaFreeze = -1.92;

        /// <summary>The ice after dtDays at air temperature ta over water freezing at tf (m).</summary>
        public static double Step(double h, double ta, double tf, double dtDays, double current, double depth)
        {
            if (depth < 0.05) return 0;
            if (ta < tf)
            {
                if (current > MaxCurrent) return Math.Max(0, h - 0.5 * dtDays);   // no cover where it flows fast: broken and carried off
                double dt = dtDays * 86400;
                // Ashton: (h + k/H)^2 grows by 2 k dT t / (rho L)
                double a = h + K / Hs;
                double grown = Math.Sqrt(a * a + 2 * K * (tf - ta) * dt / (Rho * L)) - K / Hs;
                return Math.Min(Math.Min(MaxThick, depth), grown);
            }
            return Math.Max(0, h - MeltPerDegreeDay * (ta - tf) * dtDays);
        }
        /// <summary>A winter's ice where the place's mean is below freezing: Ashton over 30 days (GAMEPLAY: the cover a
        /// region starts with, so a cold world is frozen on arrival rather than freezing while you watch).</summary>
        public static double Initial(double meanC, double tf, double depth)
        {
            if (meanC >= tf || depth < 0.05) return 0;
            double dt = 30 * 86400, a = K / Hs;
            return Math.Min(Math.Min(MaxThick, depth), Math.Sqrt(a * a + 2 * K * (tf - meanC) * dt / (Rho * L)) - a);
        }
        /// <summary>Gold: the load (kg) ice h m thick holds safely.</summary>
        public static double Capacity(double h) { double cm = h * 100; return GoldA * cm * cm; }
        /// <summary>How much of the ice stands above the water (fresh 1000, salt 1025 kg/m3).</summary>
        public static double Freeboard(double h, double waterDensity) { return h * (1 - Rho / waterDensity); }
        /// <summary>GAMEPLAY: a weather's pull on the air temperature, C, from its TemperatureModifier (Keen's numbers are
        /// multipliers of an abstract level: 1 is none; a cold front 0.3 is -7 C, light snow 0.25 -7.5, a blizzard -2 -20
        /// (the floor), a heat wave 1.55 +5.5, extreme heat 2 +10, the ceiling +15).</summary>
        public static double WeatherC(double modifier) { return Math.Max(-20, Math.Min(15, (modifier - 1) * 10)); }
    }

    /// <summary>2026-10-26 THE ICE ON HOPELESS VOLUMETRICS' AIR, for water that has no column of its own (Water's lake tiles, Hydro's far
    /// water): one thickness per place (the air's cells, ~1 degree), grown and melted with Ashton and Bilello (IceModel.Step) from the air
    /// Volumetrics gives there (VolWeather.AirAt). Owner: "all of this needs tuned together". Its start: open water, unless the air there
    /// is freezing now and Volumetrics holds snow at the camera (its snowpack is spun up through a whole year, so snow lying means the season
    /// is winter) -- then the winter's cover (IceModel.Initial). Game-free given the air (IceCheck).</summary>
    internal static class IceClock
    {
        sealed class Cell { public double H, T; }
        static readonly System.Collections.Generic.Dictionary<long, Cell> _cells = new System.Collections.Generic.Dictionary<long, Cell>();
        internal static int Cells { get { return _cells.Count; } }
        internal static void Clear() { _cells.Clear(); }
        static long Key(double x, double y, double z) { return VolWeather.FarKey(new VRageMath.Vector3D(x, y, z)); }   // the air's own cells

        /// <summary>The ice (m) at a place: dir (unit, from the planet's centre), air ta (C, NaN: none -- returns NaN, the caller keeps its
        /// own rule), freezing point tf, water depth, game time now (s), the game's day (s), winter: Volumetrics holds snow (the season).</summary>
        internal static double At(double dx, double dy, double dz, double ta, double tf, double depth, double now, double dayLen, bool winter)
        {
            if (double.IsNaN(ta)) return double.NaN;
            if (!IceModel.Enabled) return 0;                       // ice given up for now (IceModel.Enabled)
            long k = Key(dx, dy, dz); Cell c;
            if (!_cells.TryGetValue(k, out c))
            {
                if (_cells.Count > 20000) _cells.Clear();
                c = new Cell { H = winter && ta < tf ? Initial(ta, tf, depth) : 0, T = now }; _cells[k] = c;
                return c.H;
            }
            double dt = now - c.T;
            if (dt >= 1 || dt < 0)
            {
                if (dt > 0) c.H = IceModel.Step(c.H, ta, tf, dt / Math.Max(60, dayLen), 0, depth);
                c.T = now;
            }
            return c.H;
        }
        static double Initial(double ta, double tf, double depth) { return IceModel.Initial(ta, tf, depth); }
    }

    /// <summary>The ice of one region: thickness per column.</summary>
}
