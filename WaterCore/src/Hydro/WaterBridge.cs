// 2026-10-26 THE WATER UNDER THE WEATHER: Hopeless Volumetrics' other half of the bridge (owner: "all of this needs tuned together").
//
// Volumetrics 0.40.0 (plugin/WeatherBridge.cs, WaterLookup) looks for a public static class "HopelessHydro.WaterBridge" with
// Version == 1 and Sample(double x, double y, double z, double[] into): planet-frame metres in; into[0] 1 over open water, into[1] the
// depth (m), into[2] the water's surface temperature (C); false = no answer (it keeps its own dew point). With it, its evaporation comes
// from the water and the cycle runs water -> evaporation -> humidity -> cloud -> rain -> water. Hydro had no such class: Volumetrics'
// log said "Hydro not loaded" while Hydro was loaded. Its Weather.Build asks for (0, 0, 0), meaning "under the camera" (the point is the
// planet's centre otherwise, where nothing is): answered as the camera's place.
//
// THE WATER'S TEMPERATURE (WaterTemp): a mixed surface layer warmed and cooled by the air toward the air's temperature -- Edinger, Duttweiler
// & Geyer (1968), the equilibrium-temperature model: dTw/dt = K (Ta - Tw) / (rho c h), K the bulk surface exchange coefficient (they found
// 20-50 W/m2 K; 30 used, CHOSEN in that range), h the mixed layer (a lake's epilimnion, 5-10 m: the water's depth up to 10 m; the sea's
// mixed layer, 20-100 m: 50 m, CHOSEN in that range). Ta is Volumetrics' air at the water's height (VolWeather.AirAt) -- the same air the
// ice uses. Under ice the water at the surface is at its freezing point. One game sun cycle counts as a day, as for the ice (Ice.cs).
// Its start: the air now, not below freezing (no history exists; it follows the air from there). Without Volumetrics: no answer.
//
// RE-ENTRANCY: Volumetrics calls Sample from INSIDE its own sample, so Sample never calls Volumetrics: it reads the temperatures the game
// thread keeps (Tick, once a second), and a place asked for the first time answers false until Tick has its air (the next second).
using System;
using System.Collections.Generic;
using Sandbox.ModAPI;
using VRageMath;
using HopelessWorlds;

namespace HopelessHydro
{
    /// <summary>What Hopeless Volumetrics asks Hydro: the water under a point. Its contract (WaterLookup, v1); public by necessity.</summary>
    public static class WaterBridge
    {
        public const int Version = 1;
        const int IsWater = 0, DepthM = 1, TempC = 2, Fields = 3;
        internal static long Asked, Answered, Unknown;

        /// <summary>Planet-frame metres (0, 0, 0: under the camera). False: no answer yet, or Volumetrics' air is not known here.</summary>
        public static bool Sample(double x, double y, double z, double[] into)
        {
            try
            {
                System.Threading.Interlocked.Increment(ref Asked);
                if (into == null || into.Length < Fields) return false;
                Vector3D p = new Vector3D(x, y, z);
                if (p.LengthSquared() < 1) { if (!WaterTemp.HaveCamera) return false; p = WaterTemp.Camera; }
                bool water; double depth, t;
                if (!WaterTemp.Read(p, out water, out depth, out t)) { System.Threading.Interlocked.Increment(ref Unknown); return false; }
                into[IsWater] = water ? 1 : 0; into[DepthM] = depth; into[TempC] = t;
                System.Threading.Interlocked.Increment(ref Answered);
                return true;
            }
            catch (Exception) { return false; }
        }
    }

    internal static class WaterTemp
    {
        internal const double K = 30, RhoC = 1000 * 4186.0, LakeMix = 10, SeaMix = 50;
        sealed class Cell { public bool Water; public double Depth, T = double.NaN, Tf, Level; public double Last, Asked; }
        static readonly object _lock = new object();
        static readonly Dictionary<long, Cell> _cells = new Dictionary<long, Cell>();
        static readonly Dictionary<long, Vector3D> _wanted = new Dictionary<long, Vector3D>();
        internal static Vector3D Camera; internal static bool HaveCamera;
        internal static string Note = "not run";

        static long Key(Vector3D d) { d = Vector3D.Normalize(d); return ((long)Math.Round((d.X + 1) * 200) << 32) | ((long)Math.Round((d.Y + 1) * 200) << 16) | (long)Math.Round((d.Z + 1) * 200); }

        /// <summary>Any thread: what the game thread knows of the water at planet-frame p.</summary>
        internal static bool Read(Vector3D p, out bool water, out double depth, out double t)
        {
            water = false; depth = 0; t = double.NaN;
            long k = Key(p);
            lock (_lock)
            {
                Cell c;
                if (!_cells.TryGetValue(k, out c) || (c.Water && double.IsNaN(c.T))) { _wanted[k] = p; return false; }
                c.Asked = c.Last;
                water = c.Water; depth = c.Depth; t = c.Water ? c.T : double.NaN;
                if (!water) { t = 0; }      // land: Volumetrics reads only IsWater there
                return true;
            }
        }

        /// <summary>Game thread, once a second (HydroSession.Draw): the camera's place, the places asked for, and each kept place's water.</summary>
        internal static void Tick(Vector3D cameraWorld, double now)
        {
            var planet = Sandbox.Game.Entities.MyGamePruningStructure.GetClosestPlanet(cameraWorld);
            if (planet == null) { HaveCamera = false; return; }
            Vector3D centre = planet.PositionComp.GetPosition();
            Camera = cameraWorld - centre; HaveCamera = true;
            var R = HydroSession.Region; var m = R != null && R.Planet == planet ? R.Water : null;
            if (m == null) { Note = "no region with a manifest here"; return; }
            double dayLen = IceDriver.DayLengthSeconds();
            bool winter = VolWeather.Live && VolWeather.At(VolWeather.SnowSweMm) > 0;
            List<KeyValuePair<long, Vector3D>> want;
            lock (_lock) { want = new List<KeyValuePair<long, Vector3D>>(_wanted); _wanted.Clear(); if (!_cells.ContainsKey(Key(Camera))) want.Add(new KeyValuePair<long, Vector3D>(Key(Camera), Camera)); }
            // new places: water or land, from the region's columns or the manifest's masks
            foreach (var kv in want)
            {
                var c = Describe(R, m, centre, kv.Value);
                lock (_lock) { if (_cells.Count > 20000) _cells.Clear(); _cells[kv.Key] = c; }
            }
            // every kept place: its water's temperature on Volumetrics' air (outside the lock: AirAt calls Volumetrics)
            List<KeyValuePair<long, Cell>> all; lock (_lock) all = new List<KeyValuePair<long, Cell>>(_cells);
            int warm = 0, iced = 0; double tCam = double.NaN;
            foreach (var kv in all)
            {
                var c = kv.Value; if (!c.Water) continue;
                Vector3D dir = KeyDir(kv.Key);
                double ta = VolWeather.Live ? VolWeather.AirAt(dir, c.Level) : double.NaN;
                if (double.IsNaN(ta)) continue;
                double ice = IceClock.At(dir.X, dir.Y, dir.Z, ta, c.Tf, Math.Max(0.1, c.Depth), now, dayLen, winter);
                double t = Next(c.T, ta, c.Tf, c.Depth, c.Depth >= SeaMix ? SeaMix : LakeMix, now - c.Last, dayLen, ice);
                lock (_lock) { c.T = t; c.Last = now; }
                if (ice >= IceModel.MinShow) iced++; else warm++;
                if (kv.Key == Key(Camera)) tCam = t;
            }
            Note = "the water under Volumetrics' weather: " + all.Count + " places (" + warm + " open, " + iced + " under ice)" + (double.IsNaN(tCam) ? "" : "; under the camera " + tCam.ToString("0.0") + " C")
                 + "; asked " + WaterBridge.Asked + ", answered " + WaterBridge.Answered + ", not known yet " + WaterBridge.Unknown;
        }

        /// <summary>The offline check's way in: a place as the game thread would have described it.</summary>
        internal static void Put(Vector3D p, bool water, double depth, double t)
        {
            lock (_lock) _cells[Key(p)] = new Cell { Water = water, Depth = depth, T = t, Tf = 0 };
        }
        internal static void Clear() { lock (_lock) { _cells.Clear(); _wanted.Clear(); } HaveCamera = false; }
        internal static int Wanted { get { lock (_lock) return _wanted.Count; } }

        static Vector3D KeyDir(long k) { return Vector3D.Normalize(new Vector3D(((k >> 32) & 0xFFFF) / 200.0 - 1, ((k >> 16) & 0xFFFF) / 200.0 - 1, (k & 0xFFFF) / 200.0 - 1)); }

        /// <summary>Game-free: the surface water's temperature after dtSeconds of game time (a sun cycle of dayLen counts as a day).
        /// Under ice the freezing point; a start (NaN) is the air, not below freezing.</summary>
        internal static double Next(double tw, double ta, double tf, double depth, double mixMax, double dtSeconds, double dayLen, double ice)
        {
            if (ice >= IceModel.MinShow) return tf;
            if (double.IsNaN(tw)) return Math.Max(tf, ta);
            if (!(dtSeconds > 0)) return tw;
            double h = Math.Max(0.5, Math.Min(depth, mixMax));
            double tau = RhoC * h / K;                                  // s (physical)
            double dt = dtSeconds / Math.Max(60, dayLen) * 86400;       // the game's day as a day
            return Math.Max(tf, tw + (ta - tw) * (1 - Math.Exp(-dt / tau)));
        }

        static Cell Describe(Region R, Manifest m, Vector3D centre, Vector3D p)
        {
            var c = new Cell { Tf = IceModel.FreshFreeze };
            Vector3D dir = Vector3D.Normalize(p);
            // in the region: its own columns
            int i, j; double h;
            if (R.Cell(centre + p, out i, out j, out h))
            {
                int col = R.Basin.Index(i, j);
                if (R.Basin.Known[col] && R.Basin.Depth(col) >= 0.05)
                {
                    c.Water = true; c.Depth = R.Basin.Depth(col); c.Level = R.SampleRadius(R.Basin.Surface(col));   // 2026-11-10 ring mode
                    if (m.Ocean(dir) && m.SeaSalt != 0) c.Tf = IceModel.SeaFreeze;
                    return c;
                }
                if (R.Basin.Known[col]) return c;            // read ground, dry
            }
            // elsewhere: the manifest's bodies; the depth to the climate cell's mean ground
            double k = m.MinRadius > 0 && R.Planet != null && R.Planet.MinimumRadius > 0 ? R.Planet.MinimumRadius / m.MinRadius : 1.0;
            int body = R.BodyAt(dir);
            if (body == -1 || (body >= 0 && body < m.Lakes.Length))
            {
                double levelM = body == -1 ? m.SeaRadius : m.Lakes[body].Level;
                double mean, day, ground = double.NaN;
                if (m.ClimElev != null && m.ClimateAt(dir, levelM - m.R, out mean, out day))
                {
                    double lat = Math.Asin(Math.Max(-1, Math.Min(1, dir.Y))), lon = Math.Atan2(dir.X, -dir.Z);
                    int cj = Math.Max(0, Math.Min(m.ClimH - 1, (int)((0.5 - lat / Math.PI) * m.ClimH))), ci = Math.Max(0, Math.Min(m.ClimW - 1, (int)((lon + Math.PI) / (2 * Math.PI) * m.ClimW)));
                    ground = m.R + m.ClimElev[cj * m.ClimW + ci];
                }
                c.Water = true; c.Level = levelM * k;
                c.Depth = double.IsNaN(ground) ? (body == -1 ? SeaMix : LakeMix) : Math.Max(0.5, (levelM - ground) * k);
                if (body == -1 && m.SeaSalt != 0) c.Tf = IceModel.SeaFreeze;
            }
            return c;
        }
    }
}
