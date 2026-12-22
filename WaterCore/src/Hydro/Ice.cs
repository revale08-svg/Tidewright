// ICE (Hopeless Worlds, 2026-10-21). Owner: "Hydro needs the ability to draw frozen water as the temperature changes";
// freezing from each place's climate (the planet model's, carried in the manifest) swung by the game's live temperature
// (night, weather), growing and melting gradually; solid once thick enough to hold players and vehicles, and breaking.
//
// THE SCIENCE (sources in the vault note "methane seas, ice and rivers"):
//   growth   Ashton's form of Stefan's law: dh/dt = k (Tf - Ta) / (rho_i L (h + k/H)), k 2.24 W/m K, rho_i 916.8 kg/m3,
//            L 3.34e5 J/kg, H 20 W/m2 K (the air-ice transfer Ashton found fits) -- 2.5 cm in a -10 C night, 26 cm in ten
//   melt     about 1 cm a day for every degree above freezing (Bilello 1980, the decay coefficient)
//   rivers   no cover forms where the current is over 0.6 m/s (river-ice practice: a cover advances below 0.5-0.65 m/s)
//   freezing fresh water 0 C; the sea, salt, -1.92 C (UNESCO 1983, S = 35)
//   floating ice floats with 1 - 916.8/1000 of it above the water (8 %; more on salt water)
//   strength Gold (1971): a load P = A h^2 (kg, h in cm) is safe at A = 3.5 (Minnesota DNR's 50 psi): 10 cm holds 350 kg,
//            the guidelines' "on foot"; 25 cm a car (2.2 t); 38 cm a truck (5 t). Heavier: it breaks.
//   methane  its solid is denser than its liquid and sinks (JPL): no floating ice on a methane sea.
// GAMEPLAY: one sun cycle of the game counts as one day (SE's default is two hours), so ice forms in an evening's play.
using System;
using System.Collections.Generic;
using Sandbox.ModAPI;
using VRage.Game.Entity;
using VRage.Game.ModAPI;
using VRage.ModAPI;
using VRageMath;
using HopelessWorlds;

namespace HopelessHydro
{
    internal sealed class IceField
    {
        public readonly int N; public readonly float[] H;
        public float[] Freeze;                          // per column (null: all fresh, 0 C)
        public bool[] Started;                          // per column: its starting cover has been laid (or it was not wet early)
        public double MeanC, DayRangeC, Lapse, ClimElev, K = 1, MR, Lat; public bool Climate;
        public bool[] Late; public float[] Target;      // Target: the season's ice per column, refreshed a thirtieth a second (Grow)                             // 2026-10-29: water poured after the region began: it freezes from nothing, up to the season's
        public double Rot; public int Stage;            // 2026-10-29: the season's (IceSeason): how far the ice has candled, its stage
        public double Born;                             // game time the region was begun
        public double Snow;                             // 0..1, snow lying on the ice (it snows: up; it thaws: down)
        public int Iced; public double MaxH;
        public IceField(int n) { N = n; H = new float[n * n]; }
    }

    internal static class IceDriver
    {
        internal static bool Off = !IceModel.Enabled;          // 2026-10-26: ice given up for now (IceModel.Enabled)
        internal static IceField Field;
        internal static Region For;
        internal static double LastAirC = double.NaN, LastWeatherC, LastDayC;
        internal static bool UsingVol;                   // 2026-10-29: always false -- the seasons are our own (IceSeason), not Volumetrics' (owner)
        internal static double LastSeasonC, Today = double.NaN; static int _tick; static readonly System.Diagnostics.Stopwatch _fill = new System.Diagnostics.Stopwatch();
        static double _next, _nextSlab;
        internal static string Status = "no region";
        internal static float[] Pending;                 // the saved ice for the next region begun (Persist)

        /// <summary>Game thread, every update: the ice grows or melts once a game second.</summary>
        internal static void Update(Region R, double time)
        {
            if (Off || R == null) return;
            try
            {
                if (!ReferenceEquals(R, For)) Begin(R);
                if (time >= _next || time < _next - 5) { _next = time + 1; Grow(R, 1.0); }
                if (time >= _nextSlab || time < _nextSlab - 5) { _nextSlab = time + 0.25; IceSolid.Tick(R, Field); }
            }
            catch (Exception ex) { Off = true; Log.Line("the ice threw (turned off): " + ex); IceSolid.Clear(); }
        }

        /// <summary>A new region: its climate from the manifest (the climate grid's cell over the region's centre: its mean
        /// at that cell's ground, the day's range, the lapse rate); each column's own height is applied as it is read.</summary>
        static void Begin(Region R)
        {
            IceSolid.Clear();
            For = R; var f = new IceField(R.N); Field = f; f.Started = new bool[R.N * R.N]; f.Late = new bool[R.N * R.N]; f.Target = new float[R.N * R.N]; for (int c = 0; c < f.Target.Length; c++) f.Target[c] = float.NaN; f.Born = HydroSession.Time;
            if (Pending != null && Pending.Length == f.H.Length)
            {
                Array.Copy(Pending, f.H, f.H.Length); for (int c = 0; c < f.H.Length; c++) { f.Started[c] = true; f.Late[c] = true; }   // 2026-10-29 late: a hole saved open refreezes from where it was (Grow)   // a saved world keeps its ice
                f.Born = double.NegativeInfinity; Log.Line("ice: the saved ice laid back");
            }
            Pending = null;
            var m = R.Water;
            if (m == null || m.ClimMean == null) { f.Climate = false; Status = "no climate for this planet (no v3 manifest): no ice"; Log.Line("ice: " + Status); return; }
            f.K = m.MinRadius > 0 && R.Planet != null && R.Planet.MinimumRadius > 0 ? R.Planet.MinimumRadius / m.MinRadius : 1.0; f.MR = m.R;
            double lat = Math.Asin(Math.Max(-1, Math.Min(1, R.Up.Y))), lon = Math.Atan2(R.Up.X, -R.Up.Z);
            int cj = Math.Max(0, Math.Min(m.ClimH - 1, (int)((0.5 - lat / Math.PI) * m.ClimH))), ci = Math.Max(0, Math.Min(m.ClimW - 1, (int)((lon + Math.PI) / (2 * Math.PI) * m.ClimW)));
            int q = cj * m.ClimW + ci;
            f.Lat = lat; f.MeanC = m.ClimMean[q]; f.DayRangeC = m.ClimDay[q]; f.ClimElev = m.ClimElev[q]; f.Lapse = m.Lapse; f.Climate = true;
            var b = R.Basin;
            if (m.SeaSalt != 0 && !double.IsNaN(m.SeaRadius))
            {
                f.Freeze = new float[R.N * R.N];
                for (int j = 0; j < R.N; j++) for (int i = 0; i < R.N; i++) f.Freeze[b.Index(i, j)] = m.Ocean(R.CellDir(i, j)) ? (float)IceModel.SeaFreeze : (float)IceModel.FreshFreeze;
            }
            Status = "climate " + f.MeanC.ToString("0.0") + " C mean at " + f.ClimElev.ToString("0") + " m, day range " + f.DayRangeC.ToString("0") + " C";
            Log.Line("ice: region " + R.N + " x " + R.N + ": " + Status);
        }

        /// <summary>The air's offset at a column from the climate cell's: the lapse rate over its water's height difference.</summary>
        static double Lapsed(Region R, IceField f, int c) { return -f.Lapse * ((R.R0 + R.Basin.Surface(c)) / f.K - f.MR - f.ClimElev); }

        /// <summary>The air over the region's water now: its climate, the day (warmest in the afternoon, coldest before
        /// dawn: half the day's range, by the sun's height) and the weather.</summary>
        internal static double AirNow(Region R, IceField f)
        {
            // 2026-10-29 (owner: "We won't be using hopeless volumetrics for the seasons. This needs to be part of the water and hydro
            // plugins themselves"): the manifest's annual mean, OUR season (IceSeason: the world's date, the latitude), the day, the weather
            UsingVol = false;
            Today = IceSeason.Today(); LastSeasonC = double.IsNaN(Today) ? 0 : IceSeason.Offset(f.Lat, Today);
            Vector3D sun = (Vector3D)Sandbox.Game.World.MySector.DirectionToSunNormalized;
            double sunUp = Vector3D.Dot(sun, R.Up);
            LastDayC = 0.5 * f.DayRangeC * Math.Max(-1, Math.Min(1, sunUp * 1.4));
            LastWeatherC = 0;
            try
            {
                string w = HydroWeather.Name;
                if (!string.IsNullOrEmpty(w) && w != "none read" && w != "Clear")
                {
                    var def = Sandbox.Definitions.MyDefinitionManager.Static.GetWeatherEffect(w);
                    if (def != null) LastWeatherC = IceModel.WeatherC(def.TemperatureModifier) * Math.Max(0.2, Math.Min(1, HydroWeather.Intensity));
                }
            }
            catch (Exception) { }
            LastAirC = f.MeanC + LastSeasonC + LastDayC + LastWeatherC;          // at the climate cell's ground; each column adds its lapse
            return LastAirC;
        }

        /// <summary>One game second of growth or melt over the region's water.</summary>
        static void Grow(Region R, double seconds)
        {
            var f = Field; if (f == null || !f.Climate) return;
            double air = AirNow(R, f);
            double dtDays = seconds / IceSeason.DaySeconds;   // 2026-10-29 a season day (96 h a year, owner): late water freezes at the seasons' pace
            // snow lying on the ice: falling snow covers it in about an hour of game time, a thaw clears it in half that
            {
                bool snowing = HydroWeather.Name != null && (HydroWeather.Name.IndexOf("Snow", StringComparison.OrdinalIgnoreCase) >= 0 || HydroWeather.Name.IndexOf("Blizzard", StringComparison.OrdinalIgnoreCase) >= 0);
                if (snowing && air < 0) f.Snow = Math.Min(1, f.Snow + seconds / 3600); else if (air > 0) f.Snow = Math.Max(0, f.Snow - seconds / 1800);
            }
            var b = R.Basin; int iced = 0; double maxH = 0; _tick++; _fill.Restart();
            for (int j = 0; j < R.N; j++)
                for (int i = 0; i < R.N; i++)
                {
                    int c = b.Index(i, j);
                    float h0 = f.H[c];
                    if (!b.Known[c]) continue;
                    double depth = b.Depth(c);
                    if (depth < 0.05) { if (h0 != 0) f.H[c] = 0; continue; }
                    if (R.LiquidAt(c) == Liquids.MethaneKind) { if (h0 != 0) f.H[c] = 0; continue; }
                    double tf = f.Freeze != null ? f.Freeze[c] : 0;
                    byte kind = R.LiquidAt(c); if (kind != Liquids.WaterKind) tf = Math.Min(tf, Liquids.Of(kind).FreezeC);   // the bloom's salt (2026-10-21)
                    double lapse = Lapsed(R, f, c), ta = air + lapse;
                    // 2026-10-29 THE SEASON'S ICE (IceSeason: the year of Ashton and Bilello at this column's mean air, latitude, freezing
                    // point and depth on today's date) -- the same function Water's lakes use, so the two plugins' ice agrees where they
                    // meet, on every machine, after any time away. Fast water carries no cover (IceModel.Step's rule).
                    double ux, uz; b.Velocity(i, j, out ux, out uz); double cur = Math.Sqrt(ux * ux + uz * uz);
                    // (the season moves a day in a game day: each column's is asked again a thirtieth of the columns a second -- MEASURED cost
                    // of asking all 65,536 of a 256 region: test/SeasonCheck's timing)
                    double target = 0;
                    if (!double.IsNaN(Today) && cur <= IceModel.MaxCurrent)
                    {
                        if (float.IsNaN(f.Target[c]) && _fill.Elapsed.TotalMilliseconds > 2) continue;   // a new region's first asks: 2 ms a second (SeasonCheck S11: 88 ms for all of a 256 region at once)
                        if (float.IsNaN(f.Target[c]) || (c + _tick) % 30 == 0) { var ss = IceSeason.At(f.MeanC + lapse, f.Lat, Today, tf, depth); f.Target[c] = (float)ss.H; if (ss.H > 0) { f.Rot = ss.Rot; f.Stage = ss.Stage; } }
                        target = f.Target[c];
                    }
                    if (!f.Started[c])
                    {   // a lake there when the region began (hydration fills it in its first minutes) has the season's ice; water poured
                        // later freezes from nothing (stepped on the air now) up to the season's
                        f.Started[c] = true; if (!(HydroSession.Time - f.Born < 180 && h0 == 0)) f.Late[c] = true;   // (180 s: the first asks reach every column in about 45)
                    }
                    double h;
                    if (f.Late[c]) { h = Math.Min(target, IceModel.Step(h0, ta, tf, dtDays, cur, depth)); if (h >= target - 0.001) f.Late[c] = false; }
                    else h = target;
                    if (h0 == 0 && h == 0) continue;
                    f.H[c] = (float)h;
                    if (h > IceModel.MinShow) { iced++; if (h > maxH) maxH = h; }
                }
            f.Iced = iced; f.MaxH = maxH;
        }

        /// <summary>Seconds in one sun cycle (the session's), the game's day; a world without the sun's rotation: a real day.</summary>
        internal static double DayLengthSeconds()
        {
            try
            {
                var s = MyAPIGateway.Session != null ? MyAPIGateway.Session.SessionSettings : null;
                if (s != null && s.EnableSunRotation && s.SunRotationIntervalMinutes > 0.1f) return s.SunRotationIntervalMinutes * 60.0;
            }
            catch (Exception) { }
            return 86400;
        }

        /// <summary>Ice at a column, m (0 none).</summary>
        internal static double At(Region R, int c) { var f = Field; return f != null && ReferenceEquals(R, For) && c >= 0 && c < f.H.Length ? f.H[c] : 0; }

        internal static string Describe()
        {
            var f = Field;
            if (Off) return IceModel.Enabled ? "ice: OFF (it threw)" : "ice: OFF (given up for now, 2026-10-26: liquid water only)";
            if (f == null) return "ice: " + Status;
            return "ice: our own seasons -- " + (double.IsNaN(Today) ? "no date" : IceSeason.Date(Today) + ", " + IceSeason.StageNames[f.Stage] + (f.Rot > 0 ? " (candled " + (f.Rot * 100).ToString("0") + " %)" : "")) + "; " + Status + "; air now " + (double.IsNaN(LastAirC) ? "?" : LastAirC.ToString("0.0")) + " C (season " + LastSeasonC.ToString("+0.0;-0.0") + ", day " + LastDayC.ToString("+0.0;-0.0") + ", weather " + LastWeatherC.ToString("+0.0;-0.0") + "); "
                 + f.Iced + " columns iced, thickest " + (f.MaxH * 100).ToString("0") + " cm; snow on it " + (f.Snow * 100).ToString("0") + " %; " + IceSolid.Describe();
        }

        // ------------------------------------------------------------------ drawing
        internal const float Marker = IceLook.Marker;  // the shader's ice branch (between the wash, -7, and the caustics, < -8)

        /// <summary>An ice triangle over a water triangle (stage 3: IceLook, shared with Hopeless Water).</summary>
        internal static void Tri(Vector3D eye, Vector3D pa, Vector3D pb, Vector3D pc, Vector3 ua, Vector3 ub, Vector3 uc, double ha, double hb, double hc, VRage.Utils.MyStringId mat)
        {
            if ((ha + hb + hc) / 3 < IceModel.MinShow) return;
            var f = Field;
            IceLook.Tri(eye, pa, pb, pc, ua, ub, uc, ha, hb, hc, f != null ? f.Snow : 0, f != null && f.Stage == IceSeason.Spring ? f.Rot : 0, mat, 1000);
            Drawn++;
        }
        internal static int Drawn;
    }

    /// <summary>Solid ice: invisible static boxes (the game's own box physics, on its static collision layer) under
    /// the player and under the vehicles near, where the ice is walkable; broken where a load passes Gold's.</summary>
    internal static class IceSolid
    {
        const int TileCols = 2;                          // a slab covers 2 x 2 columns (4 m on hydration's 2 m columns)
        const double Reach = 24, GridReach = 120;        // m around the player for its slabs; grids this near are carried too
        const int MaxSlabs = 400;
        sealed class Slab { public MyEntity E; public int Tile; public double H; public double Seen; }
        static readonly Dictionary<int, Slab> _slabs = new Dictionary<int, Slab>();
        static readonly List<int> _drop = new List<int>();
        static readonly HashSet<int> _want = new HashSet<int>();
        internal static int Breaks, Made, Failed; static string _fault;

        internal static void Clear()
        {
            foreach (var s in _slabs.Values) Remove(s);
            _slabs.Clear();
        }

        internal static string Describe() { return "solid: " + _slabs.Count + " slabs, " + Made + " made, " + Breaks + " breaks" + (_fault != null ? " (FAULT: " + _fault + ")" : "") + "; " + FrozenIn.Describe(); }

        internal static void Tick(Region R, IceField f)
        {
            try { var ses0 = MyAPIGateway.Session; if (ses0 != null) FrozenIn.Tick(ses0.CurrentPath, ses0.ElapsedPlayTime.TotalSeconds); } catch (Exception) { }
            if (f == null || f.Iced == 0 || _fault != null)
            {
                if (_slabs.Count > 0) Clear();
                if (FrozenIn.Count > 0) ThawAll("no ice in the region");                // all our grids let go: the ice is gone
                return;
            }
            double now = HydroSession.Time;
            _want.Clear();
            var ses = MyAPIGateway.Session; if (ses == null) return;
            // 2026-10-29 (Torch): the local player, or on a dedicated server every player (their characters are loads too)
            _ents.Clear();
            if (Net.Dedicated)
            {
                _players.Clear(); try { MyAPIGateway.Players.GetPlayers(_players); } catch (Exception) { }
                foreach (var pl in _players) { if (pl == null || pl.IsBot) continue; IMyEntity e0 = pl.Controller != null && pl.Controller.ControlledEntity != null ? pl.Controller.ControlledEntity.Entity : (IMyEntity)pl.Character; if (e0 != null) _ents.Add(e0); }
            }
            else
            {
                var ctl = ses.ControlledObject != null ? ses.ControlledObject.Entity : null;
                var me = ses.Player != null && ses.Player.Character != null ? (IMyEntity)ses.Player.Character : ctl;
                if (me != null) _ents.Add(me);
            }
            if (_ents.Count == 0) return;
            _seenGrids.Clear();
            foreach (var player in _ents)
            {
            Vector3D at = player.GetPosition();
            // the player's own ground
            Want(R, f, at, Reach);
            // loads: the player (its own mass with what it carries) and every grid near
            Load(R, f, player, player.Physics != null ? (double)player.Physics.Mass : 100);
            var sphere = new BoundingSphereD(at, GridReach);
            var near = MyAPIGateway.Entities.GetEntitiesInSphere(ref sphere);
            foreach (var e in near)
            {
                var g = e as IMyCubeGrid; if (g == null || g.Physics == null || g.MarkedForClose || !_seenGrids.Add(g.EntityId)) continue;
                // 2026-10-29 (owner): a grid frozen into the ice is static while it holds it (FrozenGrids) -- else the slabs push it ("clang")
                if (FrozenIn.Ours(g.EntityId))
                {
                    if (!g.IsStatic) { FrozenIn.Release(g); continue; }                     // the player made it a ship himself
                    if (IceUnder(R, f, g.WorldAABB.Center) < IceModel.Walkable) FrozenIn.Thaw(g, "the ice round it has melted or broken");
                    continue;
                }
                if (g.IsStatic) continue;
                var box = g.WorldAABB; Want(R, f, box.Center, box.HalfExtents.Length() + 4);
                double hU = IceUnder(R, f, box.Center);
                if (hU < IceModel.Walkable) { FrozenIn.Unrelease(g.EntityId); Load(R, f, g, g.Physics.Mass); continue; }
                double top, lo, hi, sp; IceTop(R, f, box.Center, hU, out top); FrozenGrids.Extent(g, R.Centre, out lo, out hi, out sp);
                if (!FrozenIn.WasReleased(g.EntityId) && FrozenGrids.InIce(lo, hi, top, top - Math.Max(0.1, hU), sp))
                {
                    FrozenIn.Freeze(g, (hU * 100).ToString("0") + " cm of Hydro's ice round its hull, " + (top - lo).ToString("0.0") + " m of it under the ice's top");
                    continue;
                }
                Load(R, f, g, g.Physics.Mass);
            }
            }
            // make what is wanted, keep it a few seconds, drop the rest
            foreach (int t in _want)
            {
                Slab s;
                double h = TileIce(R, f, t);
                if (h < IceModel.Walkable) { continue; }
                if (_slabs.TryGetValue(t, out s)) { s.Seen = now; if (Math.Abs(s.H - h) > 0.02) { Remove(s); _slabs.Remove(t); s = null; } }
                if (s == null && _slabs.Count < MaxSlabs) { s = Make(R, f, t, h); if (s != null) { s.Seen = now; _slabs[t] = s; } }
            }
            _drop.Clear();
            foreach (var kv in _slabs) if (now - kv.Value.Seen > 3 || TileIce(R, f, kv.Key) < IceModel.Walkable) _drop.Add(kv.Key);
            foreach (int t in _drop) { Remove(_slabs[t]); _slabs.Remove(t); }
        }

        static void ThawAll(string why)
        {
            var all = new HashSet<VRage.ModAPI.IMyEntity>(); MyAPIGateway.Entities.GetEntities(all, x => x is IMyCubeGrid && FrozenIn.Ours(x.EntityId));
            foreach (var e in all) FrozenIn.Thaw((IMyCubeGrid)e, why);
        }

        static int TilesPerRow(Region R) { return (R.N + TileCols - 1) / TileCols; }

        /// <summary>2026-10-29 grids frozen in, made static while the ice holds them (worlds/FrozenGrids; the world's file).</summary>
        internal static readonly FrozenGrids FrozenIn = new FrozenGrids("Hopeless Hydro");

        /// <summary>The ice at a point's column (0: none, not known, or outside the region).</summary>
        static double IceUnder(Region R, IceField f, Vector3D p)
        {
            double gx, gy, gh; if (!R.ToGrid(p, out gx, out gy, out gh)) return 0;
            int i = (int)gx, j = (int)gy; if (i < 0 || j < 0 || i >= R.N || j >= R.N) return 0;
            var b = R.Basin; int c = b.Index(i, j); if (!b.Known[c] || b.Depth(c) < 0.05) return 0;
            return f.H[c];
        }
        /// <summary>The ice's top (radius) at a point's column: the water's surface plus the freeboard, as the slabs are made.</summary>
        static void IceTop(Region R, IceField f, Vector3D p, double h, out double top)
        {
            double gx, gy, gh; R.ToGrid(p, out gx, out gy, out gh);
            int c = R.Basin.Index(Math.Max(0, Math.Min(R.N - 1, (int)gx)), Math.Max(0, Math.Min(R.N - 1, (int)gy)));
            top = R.R0 + R.Basin.Surface(c) + IceModel.Freeboard(h, 1000);
        }

        static void Want(Region R, IceField f, Vector3D p, double radius)
        {
            double gx, gy, gh; if (!R.ToGrid(p, out gx, out gy, out gh)) return;
            int tr = TilesPerRow(R), rr = (int)Math.Ceiling(radius / (R.Dx * TileCols));
            int ti = (int)(gx / TileCols), tj = (int)(gy / TileCols);
            for (int j = tj - rr; j <= tj + rr; j++) for (int i = ti - rr; i <= ti + rr; i++)
                {
                    if (i < 0 || j < 0 || i >= tr || j >= tr) continue;
                    _want.Add(i + tr * j);
                }
        }

        /// <summary>The thinnest ice of a tile's columns (0 where any of them is open water).</summary>
        static double TileIce(Region R, IceField f, int t)
        {
            int tr = TilesPerRow(R), ti = t % tr, tj = t / tr; double h = double.MaxValue; var b = R.Basin;
            for (int dj = 0; dj < TileCols; dj++) for (int di = 0; di < TileCols; di++)
                {
                    int i = ti * TileCols + di, j = tj * TileCols + dj; if (i >= R.N || j >= R.N) continue;
                    int c = b.Index(i, j); if (!b.Known[c] || b.Depth(c) < 0.05) continue;
                    h = Math.Min(h, f.H[c]);
                }
            return h == double.MaxValue ? 0 : h;
        }

        static Slab Make(Region R, IceField f, int t, double h)
        {
            try
            {
                int tr = TilesPerRow(R), ti = t % tr, tj = t / tr;
                double ci = ti * TileCols + TileCols * 0.5, cj = tj * TileCols + TileCols * 0.5;
                int i0 = Math.Min(R.N - 1, ti * TileCols), j0 = Math.Min(R.N - 1, tj * TileCols);
                var b = R.Basin; int c = b.Index(i0, j0);
                Vector3D co, up; R.Column(ci, cj, out co, out up);   // 2026-11-10 ring mode: the column's own origin
                double top = R.R0 + b.Surface(c) + IceModel.Freeboard(h, 1000);
                double thick = Math.Max(0.1, h);
                Vector3D centre = co + up * (top - thick * 0.5);
                Vector3D fwd = Vector3D.Normalize(Vector3D.Reject(R.E2, up));
                var wm = MatrixD.CreateWorld(centre, fwd, up);
                var e = new MyEntity();
                e.Init(null, null, null, null, null);
                e.Save = false; e.SyncFlag = false; e.Render.Visible = false;
                e.Flags |= VRage.ModAPI.EntityFlags.IsNotGamePrunningStructureObject;
                e.PositionComp.SetWorldMatrix(ref wm);
                Sandbox.Game.Entities.MyEntities.Add(e);
                var half = new Vector3((float)(TileCols * R.Dx * 0.5), (float)(thick * 0.5), (float)(TileCols * R.Dx * 0.5));
                var settings = MyAPIGateway.Physics.CreateSettingsForPhysics(e, wm, Vector3.Zero, 0f, 0f, 13, VRage.Game.Components.RigidBodyFlag.RBF_STATIC, false, null);
                MyAPIGateway.Physics.CreateBoxPhysics(settings, half, 0f);
                Made++;
                return new Slab { E = e, Tile = t, H = h };
            }
            catch (Exception ex) { Failed++; _fault = ex.Message; Log.Line("ice: a solid slab could not be made (solid ice OFF): " + ex); return null; }
        }

        static void Remove(Slab s) { try { if (s != null && s.E != null && !s.E.Closed) s.E.Close(); } catch (Exception) { } }

        /// <summary>A load on the ice: when it rests on it (its lowest point at the ice's top) and outweighs Gold's safe load
        /// of the thinnest ice under it, the ice breaks there -- the slabs go and the water opens.</summary>
        static readonly List<IMyPlayer> _players = new List<IMyPlayer>();
        static readonly List<IMyEntity> _ents = new List<IMyEntity>();
        static readonly HashSet<long> _seenGrids = new HashSet<long>();

        /// <summary>2026-10-29 a player's plugin: the server broke the ice round at (world) out to radius m -- the same columns open here and
        /// refreeze from nothing (HydroNet BREAK). 2026-10-31: h is the ice to lay in the hole (a late joiner's: the server's ice there now,
        /// HydroNet HISTORY); false when this machine has no ice yet or the place is outside its region (HydroNet keeps it for later).</summary>
        internal static bool ApplyBreak(Vector3D at, double radius, float h)
        {
            var R = HydroSession.Region; var f = IceDriver.Field; if (R == null || f == null || !ReferenceEquals(IceDriver.For, R)) return false;
            double gx, gy, gh; if (!R.ToGrid(at, out gx, out gy, out gh)) return false;
            if (gx < -radius / R.Dx || gy < -radius / R.Dx || gx >= R.N + radius / R.Dx || gy >= R.N + radius / R.Dx) return false;
            Open(f, gx, gy, (int)Math.Ceiling(radius / R.Dx), h);
            Breaks++;
            _drop.Clear(); foreach (var kv in _slabs) if (TileIce(R, f, kv.Key) < IceModel.Walkable) _drop.Add(kv.Key);
            foreach (int t in _drop) { Remove(_slabs[t]); _slabs.Remove(t); }
            return true;
        }

        /// <summary>Game-free (test/TorchCheck): open the columns within r of grid point (gx, gy) to ice h, refreezing from there (Late), and
        /// marked as begun (Started) so the season's first cover does not close the hole at once.</summary>
        internal static void Open(IceField f, double gx, double gy, int r, float h)
        {
            int N = f.N, i0 = (int)gx, j0 = (int)gy;
            for (int j = Math.Max(0, j0 - r); j <= Math.Min(N - 1, j0 + r); j++)
                for (int i = Math.Max(0, i0 - r); i <= Math.Min(N - 1, i0 + r); i++)
                {
                    int c = i + N * j; f.H[c] = h;
                    if (f.Late != null) f.Late[c] = true;
                    if (f.Started != null) f.Started[c] = true;
                }
        }

        static void Load(Region R, IceField f, IMyEntity e, double mass)
        {
            if (e == null || mass <= 0 || !Net.Authority) return;           // 2026-10-29: only the server breaks the ice; the players take its breaks
            var box = e.WorldAABB;
            double gx, gy, gh; if (!R.ToGrid(box.Center, out gx, out gy, out gh)) return;
            var b = R.Basin;
            int r = (int)Math.Ceiling(Math.Max(box.HalfExtents.X, Math.Max(box.HalfExtents.Y, box.HalfExtents.Z)) / R.Dx);
            int i0 = (int)gx, j0 = (int)gy; double thin = double.MaxValue, top = double.NegativeInfinity; int cols = 0;
            for (int j = Math.Max(0, j0 - r); j <= Math.Min(R.N - 1, j0 + r); j++)
                for (int i = Math.Max(0, i0 - r); i <= Math.Min(R.N - 1, i0 + r); i++)
                {
                    int c = b.Index(i, j); if (!b.Known[c] || b.Depth(c) < 0.05 || f.H[c] < IceModel.Walkable) continue;
                    thin = Math.Min(thin, f.H[c]); top = Math.Max(top, R.R0 + b.Surface(c) + IceModel.Freeboard(f.H[c], 1000)); cols++;
                }
            if (cols == 0) return;
            // resting on it: the body's lowest point within 0.6 m of the ice's top (its radius from the planet's centre)
            Vector3D upAt = Vector3D.Normalize(box.Center - R.Centre);
            double lowest = (box.Center - R.Centre).Length() - Math.Abs(Vector3D.Dot(box.HalfExtents, new Vector3D(Math.Abs(upAt.X), Math.Abs(upAt.Y), Math.Abs(upAt.Z))));
            if (lowest - top > 0.6) return;
            if (mass <= IceSeason.Capacity(thin, f.Rot)) return;          // 2026-10-29 candled spring ice holds less
            // it breaks: the ice under the load and a metre round it opens
            int rr = r + 1;
            Open(f, gx, gy, rr, 0f);   // 2026-10-29 it refreezes from nothing (Grow), not back to the season's at once (2026-10-31: the same Open the players use)
            Breaks++;
            HydroNet.SendBreak(box.Center, (rr + 0.5) * R.Dx);             // 2026-10-29: the players open the same ice
            Log.Line("ice: BROKE under " + mass.ToString("0") + " kg (" + (thin * 100).ToString("0") + " cm holds " + IceSeason.Capacity(thin, f.Rot).ToString("0") + " kg, Gold" + (f.Rot > 0 ? ", candled " + (f.Rot * 100).ToString("0") + " %" : "") + ")");
            try { Splash.At(box.Center - upAt * (box.Center - R.Centre).Length() + upAt * top, (Vector3)upAt, 3f); } catch (Exception) { }
            _drop.Clear(); foreach (var kv in _slabs) if (TileIce(R, f, kv.Key) < IceModel.Walkable) _drop.Add(kv.Key);
            foreach (int t in _drop) { Remove(_slabs[t]); _slabs.Remove(t); }
        }
    }
}
