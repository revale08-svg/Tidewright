// 2026-10-28 SHIPS FLOAT ANYWHERE ON A PLANET'S WATER (owner: "it seems i may not yet of solved the ships falling to the ground in
// lakes, looks like its only conserving ships within 16km range. We will have to address that").
//
// GridBuoyancy found grids only in a 16 km sphere round the camera, and a grid it had found was kept afloat after the camera left.
// A ship that was never near the camera this session (loaded with the save far away, or on another planet) was never found, so it
// fell through the water to the lake bed. SheetLakes.Still (Revale) already gives the still water anywhere on the CAMERA's planet,
// from the manifest's masks and levels; this gives the same on ANY planet that has a manifest -- each planet's manifest read once and
// kept -- so GridBuoyancy can find and float a grid wherever it is.
using System;
using System.Collections.Generic;
using Sandbox.Game.Entities;
using VRageMath;
using HopelessWorlds;

namespace HopelessWater
{
    internal static class PlanetWater
    {
        sealed class Entry { public MyPlanet Planet; public Manifest M; public double K = 1; public double Asked = double.NegativeInfinity; public string Note; }
        static readonly Dictionary<long, Entry> _by = new Dictionary<long, Entry>();
        static readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
        internal static int Reads; internal static string Last = "no planet asked";
        /// <summary>CHOSEN: a planet whose manifest is not there yet (its model is still being made) is asked again after this long.</summary>
        internal const double AskAgain = 10;

        /// <summary>Game thread: the still water at p on the planet nearest it (the manifest's sea or lake, its level; no waves).</summary>
        internal static bool At(Vector3D p, out WaterSample s)
        {
            s = new WaterSample();
            if (RingWater.At(p, out s)) return true;                    // 2026-11-10 a ringworld's water (Hopeless Ring): its segments are planets with no manifest
            var planet = MyGamePruningStructure.GetClosestPlanet(p);
            if (planet == null) return false;
            Entry e = Get(planet);
            if (e == null || e.M == null) return false;
            if (!StillForPlanet(e.M, e.K, planet.PositionComp.GetPosition(), Shift(planet, e), planet.EntityId, planet.MinimumRadius, p, out s)) return false;
            LiveIce(planet, e.M, e.K, ref s);
            return true;
        }

        /// <summary>2026-10-28: the ice on a still sample that SheetLakes.Still gave (the camera's planet, no tile built there): the
        /// manifest's climate (StillOn's rule), or Hopeless Volumetrics' air where it is live. Any thread: a planet whose manifest is not
        /// read yet gets no ice (it is read on the game thread).</summary>
        internal static void Freeze(ref WaterSample s)
        {
            if (!s.Hit || SeaIce.Off) return;
            var planet = MyGamePruningStructure.GetClosestPlanet(s.Centre + s.Up * s.SurfaceRadius);
            if (planet == null) return;
            Entry e;
            lock (_by) { _by.TryGetValue(planet.EntityId, out e); }
            if ((e == null || e.M == null) && OnGameThread) e = Get(planet);
            if (e == null || e.M == null) return;
            double h = ClimateIce(e.M, s.Up, IsSea(e.M, s.Up));
            Mark(ref s, h, Rho(e.M, s.Up));
            LiveIce(planet, e.M, e.K, ref s);
        }

        /// <summary>The game thread's id (GridBuoyancy.Tick sets it): Volumetrics' ice clock and the manifest reads run only there.</summary>
        internal static int GameThread = -1;
        static bool OnGameThread { get { return System.Threading.Thread.CurrentThread.ManagedThreadId == GameThread; } }

        /// <summary>2026-10-29 OUR seasons (IceSeason, SeaIce.Today), not Hopeless Volumetrics' air (owner): the season's ice at the place.</summary>
        static void LiveIce(MyPlanet planet, Manifest m, double k, ref WaterSample s)
        {
            if (!s.Hit || SeaIce.Off || double.IsNaN(SeaIce.Today) || m.ClimMean == null) return;
            bool sea = IsSea(m, s.Up); byte kind = sea ? m.SeaKind : LakeKind(m, s.Up); bool salt = sea && m.SeaSalt != 0;
            int Lk = sea ? -1 : m.LakeAt(s.Up);
            double level = sea ? m.SeaRadius : (Lk >= 0 && Lk < m.Lakes.Length ? m.Lakes[Lk].Level : double.NaN); if (double.IsNaN(level)) return;
            double mean, day; if (!m.ClimateAt(s.Up, level - m.R, out mean, out day)) return;
            var c = IceSeason.Cover(kind, salt, mean, IceSeason.Lat(s.Up.Y), SeaIce.Today, IceModel.MaxThick);
            Mark(ref s, c.H, Rho(m, s.Up));
        }

        static bool IsSea(Manifest m, Vector3D dir) { return !double.IsNaN(m.SeaRadius) && m.Ocean(dir); }
        static byte LakeKind(Manifest m, Vector3D dir) { int L = m.LakeAt(dir); return m.LakeKind != null && L >= 0 && L < m.LakeKind.Length ? m.LakeKind[L] : Liquids.WaterKind; }
        static double Rho(Manifest m, Vector3D dir) { bool sea = IsSea(m, dir); return sea && m.SeaSalt != 0 ? 1025 : Liquids.Of(sea ? m.SeaKind : LakeKind(m, dir)).Density; }

        /// <summary>Game-free: the cover the manifest's climate keeps on its sea or lake at dir (IceLook.Cover, as Water's far layer draws
        /// it; the depth is not known here, so the ice is not held to it -- Ashton's winter is under the 3 m cap anyway).</summary>
        internal static double ClimateIce(Manifest m, Vector3D dir, bool sea)
        {
            if (SeaIce.Off || m.ClimMean == null) return 0;
            int L = sea ? -1 : m.LakeAt(dir);
            double level = sea ? m.SeaRadius : (L >= 0 && L < m.Lakes.Length ? m.Lakes[L].Level : double.NaN);
            if (double.IsNaN(level)) return 0;
            double mean, day; if (!m.ClimateAt(dir, level - m.R, out mean, out day)) return 0;
            byte kind = sea ? m.SeaKind : LakeKind(m, dir);
            return IceLook.Cover(kind, sea && m.SeaSalt != 0, mean, IceModel.MaxThick);
        }

        /// <summary>Game-free: a still sample under ice h m thick on liquid of density rho -- frozen when the crust is walkable.</summary>
        internal static void Mark(ref WaterSample s, double h, double rho)
        {
            s.Ice = h; s.Frozen = h >= IceModel.Walkable;
            s.IceTop = s.SurfaceRadius + IceModel.Freeboard(h, rho);
            if (s.Frozen) { s.Wave = 0; }
        }

        // Value snapshot: a dry grid near water no longer allocates a closure per update.
        internal struct StillSampler
        {
            readonly Manifest _manifest;
            readonly Vector3D _centre;
            readonly double _scale, _shift, _minRadius;
            readonly long _planet;

            internal StillSampler(Manifest manifest, Vector3D centre, double scale, double shift, long planet, double minRadius = 0)
            {
                _manifest = manifest; _centre = centre; _scale = scale; _shift = shift; _planet = planet; _minRadius = minRadius;
            }

            internal bool Valid => _manifest != null;
            internal WaterSample At(Vector3D p)
            {
                WaterSample sample;
                StillForPlanet(_manifest, _scale, _centre, _shift, _planet, _minRadius, p, out sample);
                return sample;
            }
        }

        internal static StillSampler For(Vector3D p)
        {
            var planet = MyGamePruningStructure.GetClosestPlanet(p);
            if (planet == null) return default(StillSampler);
            Entry e = Get(planet);
            return e == null || e.M == null ? default(StillSampler)
                : new StillSampler(e.M, planet.PositionComp.GetPosition(), e.K, Shift(planet, e), planet.EntityId, planet.MinimumRadius);
        }

        static bool StillForPlanet(Manifest m, double k, Vector3D centre, double shift, long planet, double minRadius, Vector3D p, out WaterSample s)
        {
            bool inLake, inSea;
            WaterBody.InTiles(p, out inLake, out inSea, planet);
            if (inLake) { s = default(WaterSample); return false; }
            return StillOn(m, k, centre, shift, p, out s, !inSea, planet, minRadius);
        }

        static double Shift(MyPlanet planet, Entry e)
        {
            double ratio;
            if (double.IsNaN(e.M.SeaRadius) || !OceanConfig.Ratios.TryGetValue(planet.EntityId, out ratio) || !OceanConfig.Valid(ratio)) return 0;
            return planet.MinimumRadius * ratio - e.M.SeaRadius * e.K;      // as SheetLakes.DatumShift: the saved ocean the player stands in
        }

        static Entry Get(MyPlanet planet)
        {
            Entry e;
            lock (_by)
            {
                if (!_by.TryGetValue(planet.EntityId, out e)) { e = new Entry { Planet = planet }; _by[planet.EntityId] = e; }
                if (e.M != null) return e;
                double now = _clock.Elapsed.TotalSeconds;
                if (now - e.Asked < AskAgain) return e;
                e.Asked = now;
            }
            var sw = System.Diagnostics.Stopwatch.StartNew();
            bool building; Manifest m = null; string note = null;
            try { m = ManifestSource.Read(planet, out building); } catch (Exception ex) { building = false; note = ex.Message; }
            Reads++;
            string sub = planet.Generator != null ? planet.Generator.Id.SubtypeName : "?";
            lock (_by)
            {
                Entry cur;
                if (!_by.TryGetValue(planet.EntityId, out cur)) return new Entry { Planet = planet };
                if (m != null)
                {
                    cur.M = m; cur.K = ManifestSource.Scale(m, planet.MinimumRadius); cur.Note = null;
                    Last = "planet water: " + sub + "'s manifest read for grids anywhere on it (" + m.Lakes.Length + " lakes" + (double.IsNaN(m.SeaRadius) ? ", no sea" : ", a sea") + ", " + sw.ElapsedMilliseconds + " ms)";
                    Log.Line(Last);
                }
                else
                {
                    cur.Note = note;
                    if (!building) Last = "planet water: " + sub + " has no manifest" + (cur.Note != null ? " (" + cur.Note + ")" : "") + "; asked again in " + AskAgain + " s";
                }
                return cur;
            }
        }

        internal static void Forget() { lock (_by) _by.Clear(); }

        /// <summary>True when this planet has a saved ocean ratio, manifest sea/lakes, or any WaterBody within range.</summary>
        internal static bool HasWater(MyPlanet planet)
        {
            if (planet == null) return false;
            if (OceanConfig.Ratios.ContainsKey(planet.EntityId)) return true;
            Entry e;
            lock (_by) { _by.TryGetValue(planet.EntityId, out e); }
            if (e != null && e.M != null)
            {
                if (!double.IsNaN(e.M.SeaRadius) || (e.M.Lakes != null && e.M.Lakes.Length > 0)) return true;
            }
            if (OnGameThread)
            {
                e = Get(planet);
                if (e != null && e.M != null && (!double.IsNaN(e.M.SeaRadius) || (e.M.Lakes != null && e.M.Lakes.Length > 0))) return true;
            }
            return false;
        }

        internal static bool TryGetSeaRadius(MyPlanet planet, out double seaRadius)
        {
            seaRadius = 0;
            if (planet == null) return false;
            double ratio;
            if (OceanConfig.Ratios.TryGetValue(planet.EntityId, out ratio) && OceanConfig.Valid(ratio))
            {
                seaRadius = planet.MinimumRadius * ratio;
                return true;
            }
            Entry e;
            lock (_by) { _by.TryGetValue(planet.EntityId, out e); }
            if ((e == null || e.M == null) && OnGameThread) e = Get(planet);
            if (e != null && e.M != null)
            {
                if (!double.IsNaN(e.M.SeaRadius))
                {
                    seaRadius = e.M.SeaRadius * e.K + Shift(planet, e);
                    return true;
                }
                if (e.M.Lakes != null && e.M.Lakes.Length > 0)
                {
                    seaRadius = e.M.Lakes[0].Level * e.K;
                    return true;
                }
            }
            return false;
        }

        /// <summary>v0.2.23: maximum depth (m) below planet MinimumRadius (or procedural tile seabed) still treated as
        /// reachable water (allows deep player-dug submarine caves while rejecting grids trapped inside the planet's solid core/mantle).</summary>
        internal const double BedrockMargin = 500.0;

        /// <summary>Game-free: true when radial distance r lies deep inside the planet's solid core/mantle below bedrock.</summary>
        internal static bool BelowBedrock(double r, double minRadius, double level)
        {
            if (r < 1.0) return true;
            if (minRadius > 0.0 && r < Math.Max(1.0, minRadius - BedrockMargin)) return true;
            if (minRadius <= 0.0 && level > 2000.0 && r < level * 0.25) return true;
            return false;
        }

        /// <summary>Game-free (test/InteractionCheck): the still water of a manifest at p -- its sea where the ocean mask says sea, else
        /// the lake whose outline holds p -- at its level (times k, plus shift), as SheetLakes.Still reads it.</summary>
        internal static bool StillOn(Manifest m, double k, Vector3D centre, double shift, Vector3D p, out WaterSample s,
            bool allowSea = true, long planet = 0, double minRadius = 0)
        {
            s = new WaterSample();
            Vector3D rel = p - centre; double r = rel.Length();
            if (r < 1) return false;
            Vector3D dir = rel / r;
            bool customSea = SheetLakes.HasCustomSeaLevel(m, shift);
            double activeSea = SheetLakes.ActiveSeaLevel(m, k, shift);
            double level = double.NaN; string name = null;
            bool seaHere = allowSea && !double.IsNaN(m.SeaRadius)
                && (m.Ocean(dir) || (customSea && r < m.SeaRadius * k + shift));
            if (seaHere)
            {
                level = m.SeaRadius * k + shift;
                name = "sea";
            }
            else if (m.Lakes != null)
            {
                int L = m.LakeAt(dir);
                if (L >= 0 && L < m.Lakes.Length)
                {
                    if (m.LakeOwner != null && (L >= m.LakeOwner.Length || m.LakeOwner[L] != 1)) return false;
                    level = m.Lakes[L].Level * k + shift;
                    if (planet != 0 && !SheetLakes.BasinLevelFor(planet, L, ref level)) return false;
                    if (SheetLakes.IsLakeSubmergedUnderSea(level, activeSea)) return false;
                    name = "lake";
                }
            }
            if (double.IsNaN(level)) return false;
            double effectiveMinR = minRadius > 0.0 ? minRadius : (m.MinRadius > 0.0 ? m.MinRadius * k : 0.0);
            if (BelowBedrock(r, effectiveMinR, level)) return false;
            s.Hit = true; s.Centre = centre; s.Up = dir; s.SurfaceRadius = level; s.Wave = 0; s.Depth = level - r; s.Lake = name;
            bool sea = name == "sea";
            Mark(ref s, ClimateIce(m, dir, sea), Rho(m, dir));          // 2026-10-28: the climate's ice (water still under it)
            return true;
        }
    }
}
