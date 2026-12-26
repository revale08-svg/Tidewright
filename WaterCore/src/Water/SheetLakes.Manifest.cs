// THE MANIFEST'S BODIES (stage 3, 2026-10-21). Owner: Hopeless Water draws the oceans and the bigger bodies, Hydro the flowing
// water and the smaller lakes; GaianProphesy's manifest (v4) says who owns each body, and its liquid.
//
// Where a planet has a manifest (its own mod's, or GaianProphesy's planet model's: HopelessWorlds.ManifestSource):
//   - the SEA (owner 1) is drawn at the manifest's sea radius, in a 16 km tile round the player (32 m cells, a 2 m shore band),
//     rebuilt when the player has moved 2 km, the old tile kept until the new one is ready. Wet: the ground under the level,
//     inside the ocean mask or next to it, and joined to a cell the mask calls sea (a hollow inland below sea level is not sea).
//   - each LAKE Water owns is drawn at its own level, on a tile round its outline (cut at the 16 km window for the largest):
//     wet where the ground is under the level, inside the lake's outline or next to it, joined to the outline.
//   - each body is drawn in its own liquid (water, methane, the bloom), swum in its own density, its waves Hydro's rule.
//   - Water's own search for the planet's painted ice lakes is off there: the manifest is the planet's water, and two plugins
//     filling the same hollow draw two surfaces. /water fill still works.
//   - Hydro is told through AppDomain data "HopelessWater.Draws/1" (Func<string subtype, bool>) that Water draws that planet's
//     bodies, and through "HopelessWater.Near/1" (Func<string subtype, int body, double x, double y, double z, double reach, bool>)
//     where it does: Hydro's far layer and simulated region draw Water's bodies everywhere else.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VRageMath;
using HopelessWorlds;
using Revale.Tidewright;

namespace HopelessWater
{
    internal static partial class SheetLakes
    {
        internal const string DrawsKey = "HopelessWater.Draws/1", NearKey = "HopelessWater.Near/1", FarKey = "HopelessWater.Far/1", FarAllKey = "HopelessWater.FarAll/1";
        /// <summary>CHOSEN: the window the bodies are built in (as the planet-water tile: 512 cells of 32 m), and how far the
        /// player moves before it is built again round them.</summary>
        internal const double BodyCell = 32, BodyRecentre = 1200; internal const int BodyN = 512;
        /// <summary>CHOSEN: the lake scan's step over the window (m); a lake Water owns is over 1 km^2, so 125 m finds it.</summary>
        internal const double ScanStep = 125;
        /// <summary>CHOSEN: Hydro's rule for a manifest body's waves (Weather.cs: BaseWind, SeaFetch).</summary>
        internal const double BodyWind = 5.0, SeaFetch = 100000;
        /// <summary>v0.2.4: cap the number of lake bodies in the scan window to prevent DXGI_ERROR_DEVICE_HUNG on dense-lake planets (Paradise: 19625 lakes).</summary>
        internal const int MaxWindowLakes = 24;
        /// <summary>CHOSEN: a body's tile is drawn by Hydro instead only past this share of the moving surface's reach.</summary>
        internal const double NearShare = 0.95;

        internal static bool ManifestOn = true;               // /water manifest off|on (this session)
        static Manifest _man; static MyPlanetRef _manFor; static double _manK = 1; static double _manAsked = -1e9;
        static Vector3D _bodyWindow = new Vector3D(double.NaN, 0, 0);
        static bool _scanning;
        static volatile string _drawsSub;                       // the subtype whose bodies Water draws now (null: none)
        static volatile Site[] _bodySnap = new Site[0];         // built bodies, for Near (any thread)
        static Vector3D _eye; static Vector3D _eyeCentre;       // the camera, for Near (written by the drawing)
        internal static string ManifestNote = "no manifest";
        internal static int Scans, Builds;
        static volatile WaterLake[] _dryManifest = Array.Empty<WaterLake>();
        internal static WaterLake[] DryManifestTiles => _dryManifest;
        static readonly ManifestTileWorker<BodyTileResult> _manifestTiles = new ManifestTileWorker<BodyTileResult>();

        sealed class BodyTileResult
        {
            public readonly Site Site;
            public readonly SheetLake Lake;
            public readonly PlanetSurface Surface;
            public readonly bool Preview;
            public readonly long Ms;
            public readonly string Error;

            public BodyTileResult(Site site, PlanetSurface surface, SheetLake lake, bool preview, long ms, string error)
            {
                Site = site; Surface = surface; Lake = lake; Preview = preview; Ms = ms; Error = error;
            }
        }

        sealed class MyPlanetRef { public object Planet; public string Sub; }

        /// <summary>Plugin init: the two answers Hydro asks for (no assembly reference either way).</summary>
        internal static void PublishBridge()
        {
            AppDomain.CurrentDomain.SetData(DrawsKey, (Func<string, bool>)(sub => sub != null && sub == _drawsSub));
            AppDomain.CurrentDomain.SetData(NearKey, (Func<string, int, double, double, double, double, bool>)Near);
            // stage 3 step 3: Water draws its bodies from orbit down too (FarBodies): Hydro's far layer leaves them all to it
            AppDomain.CurrentDomain.SetData(FarKey, (Func<string, bool>)(sub => sub != null && sub == _drawsSub && (FarBodies.On || GpuWater.DrawsFar)));   // 0.10.0: or the GPU water draws them
            // 0.10.0 (2026-10-23): the GPU water draws EVERY body of the planet, Hydro's lakes, sea and rivers too (Hydro 0.18.0
            // asks; its far layer then draws none of them)
            AppDomain.CurrentDomain.SetData(FarAllKey, (Func<string, bool>)(sub => sub != null && sub == _drawsSub && GpuWater.DrawsFarAll));
        }

        /// <summary>Whether Water draws body 'body' of planet 'sub' at planet-frame direction (x, y, z) out to 'reach' m round it:
        /// a built tile of that body holds the place, and all of it is within the moving surface's reach of the eye.</summary>
        internal static bool Near(string sub, int body, double x, double y, double z, double reach)
        {
            if (sub == null || sub != _drawsSub) return false;
            return NearIn(_bodySnap, body, new Vector3D(x, y, z), reach, _eye, _eyeCentre, MovingSurface.MaxRange);
        }

        /// <summary>Game-free: Near against a set of built bodies, an eye and the planet's centre.</summary>
        internal static bool NearIn(Site[] snap, int body, Vector3D d, double reach, Vector3D eye, Vector3D centre, double maxRange)
        {
            foreach (var s in snap)
            {
                if (s.Body != body || s.Lake == null) continue;
                var g = s.Lake.Grid;
                if (Vector3D.Dot(d, g.Up) < 0.5) continue;
                var uv = g.UV(d);
                double m = reach / g.Cell;
                if (uv.X - m < 0 || uv.Y - m < 0 || uv.X + m > g.N || uv.Y + m > g.N) continue;
                Vector3D p = centre + Vector3D.Normalize(d) * (g.R0 + s.Lake.Level);
                if ((p - eye).Length() + reach <= NearShare * maxRange) return true;
            }
            return false;
        }
        /// <summary>Clear and SessionEnding: the bodies go with the sites.</summary>
        static void ForgetBodies(bool planetToo)
        {
            _manifestTiles.Clear();
            _dryManifest = Array.Empty<WaterLake>();
            _bodyWindow = new Vector3D(double.NaN, 0, 0); _bodyWindows.Clear(); _bodySnap = new Site[0]; _drawsSub = null; _scanning = false;
            if (planetToo) { _man = null; _manFor = null; _manK = 1; ManifestNote = "no manifest"; }
        }
        // stage 3 step 3: what the far layer (FarBodies) draws from
        internal static Manifest Man { get { return _man; } }
        internal static double ManK { get { return _manK; } }
        /// <summary>True when an active lake-only manifest (no sea) owns the current planet, so a saved /water ocean ratio cannot produce a sea tile.</summary>
        internal static bool ManifestSuppressesSavedOcean { get { return ManifestOn && _man != null && double.IsNaN(_man.SeaRadius); } }

        /// <summary>Game-free: true when an active /water ocean ratio shifts a sea-manifest planet away from its baked
        /// manifest sea radius, so the baked OceanNear/Ocean mask no longer matches the real shoreline.</summary>
        internal static bool HasCustomSeaLevel(Manifest m, double datumShift)
        {
            return m != null && !double.IsNaN(m.SeaRadius) && !double.IsNaN(datumShift) && Math.Abs(datumShift) > 1.0;
        }

        /// <summary>Game-free: active sea surface radius (world m) on a manifest planet when a sea is active
        /// (either owned by Water or shifted via /water ocean), else NaN.</summary>
        internal static double ActiveSeaLevel(Manifest m, double k, double datumShift)
        {
            if (m == null || double.IsNaN(m.SeaRadius)) return double.NaN;
            if (m.SeaOwner == 1 || HasCustomSeaLevel(m, datumShift)) return m.SeaRadius * k + datumShift;
            return double.NaN;
        }

        /// <summary>Game-free: true when a lake surface sits at or below the active sea level
        /// (drowned beneath the ocean, so it must not exist or draw topside sky reflections underwater).</summary>
        internal static bool IsLakeSubmergedUnderSea(double lakeRadius, double activeSeaRadius)
        {
            return !double.IsNaN(activeSeaRadius) && !double.IsNaN(lakeRadius) && lakeRadius <= activeSeaRadius + 0.25;
        }

        /// <summary>Game-free: true when loading-screen PrimeSavedOcean must not spawn a provisional 256 m ocean square
        /// (the manifest either has no sea at all or has no ocean mask near the player).</summary>
        internal static bool ShouldSkipPrimeSavedOcean(bool manifestOn, Manifest m, Vector3D dir)
        {
            if (!manifestOn || m == null || m.LakeOwner == null) return false;
            if (double.IsNaN(m.SeaRadius)) return true;
            return !m.OceanNear(dir);
        }

        /// <summary>Game-free: overload aware of an explicit /water ocean datum shift; when the player raised/shifted
        /// sea level away from the baked manifest radius, inland terrain can now be underwater so priming must run.</summary>
        internal static bool ShouldSkipPrimeSavedOcean(bool manifestOn, Manifest m, Vector3D dir, double datumShift)
        {
            if (HasCustomSeaLevel(m, datumShift)) return false;
            return ShouldSkipPrimeSavedOcean(manifestOn, m, dir);
        }

        /// <summary>Game-free: true when a provisional Kind=="ocean" swimmer tile must stand down after manifest load or body scan.</summary>
        internal static bool ShouldDropProvisionalOcean(bool manifestOn, Manifest m, bool scanHasSea)
        {
            if (!manifestOn || m == null) return false;
            return double.IsNaN(m.SeaRadius) || !scanHasSea;
        }

        /// <summary>Saved ocean radius minus the model's sea, in metres. Lakes keep their height above the
        /// model's sea and move with the ocean the player stands in. 0 when this world has no saved ratio.</summary>
        internal static double DatumShift()
        {
            var surf = _surf; var m = _man;
            if (surf == null || surf.Planet == null || m == null || double.IsNaN(m.SeaRadius)) return 0;
            double ratio;
            if (!OceanConfig.Ratios.TryGetValue(surf.PlanetId, out ratio) || !OceanConfig.Valid(ratio)) return 0;
            return surf.Planet.MinimumRadius * ratio - m.SeaRadius * _manK;
        }

        /// <summary>The still level where no tile is built. Waves are 0. A ship the camera has left still floats.</summary>
        internal static bool Still(Vector3D p, out WaterSample s, bool allowSea = true, bool allowCoarseLakes = false)
        {
            s = new WaterSample { Body = -2 };
            var surf = _surf; var m = _man;
            if (surf == null || m == null) return false;
            Vector3D rel = p - surf.Centre;
            double r = rel.Length();
            if (r < 1) return false;
            Vector3D dir = rel / r;
            double shift = DatumShift();
            bool customSea = HasCustomSeaLevel(m, shift);
            double activeSea = ActiveSeaLevel(m, _manK, shift);
            double level = double.NaN;
            string name = null;
            int bodyIdx = -2;
            byte liq = 0;
            if (allowSea && !double.IsNaN(m.SeaRadius) && (m.SeaOwner == 1 || customSea) && (m.Ocean(dir) || customSea))
            {
                double candidate = m.SeaRadius * _manK + shift;
                if (!customSea || m.Ocean(dir) || r < candidate) { level = candidate; name = "sea"; bodyIdx = -1; liq = m.SeaKind; }
            }
            else if (allowCoarseLakes && m.Lakes != null)
            {
                int L = m.LakeAt(dir);
                if (L >= 0 && L < m.Lakes.Length)
                {
                    if (m.LakeOwner != null && (L >= m.LakeOwner.Length || m.LakeOwner[L] != 1)) return false;
                    if (!(m.Lakes[L].Area > 0)) return false;
                    level = m.Lakes[L].Level * _manK + shift; name = "lake"; bodyIdx = L;
                    liq = BodyLiquid(m, L);
                    if (!BasinLevel(L, ref level)) return false;
                    if (IsLakeSubmergedUnderSea(level, activeSea)) return false;
                }
            }
            if (double.IsNaN(level)) return false;
            double minR = surf.Planet != null && surf.Planet.MinimumRadius > 0 ? surf.Planet.MinimumRadius : (m.MinRadius > 0 ? m.MinRadius * _manK : 0.0);
            if (PlanetWater.BelowBedrock(r, minR, level)) return false;
            s.Hit = true; s.Centre = surf.Centre; s.Up = dir; s.SurfaceRadius = level; s.Wave = 0;
            s.Depth = level - r; s.Lake = name; s.Body = bodyIdx; s.PlanetId = surf.PlanetId; s.Liquid = liq;
            return true;
        }
        internal static string DrawsSub { get { return _drawsSub; } }
        /// <summary>The subtype of the planet whose manifest is read (null: none).</summary>
        internal static string ManSub { get { var f = _manFor; return f != null ? f.Sub : null; } }
        internal static Site[] BodySnap { get { return _bodySnap; } }
        internal static void SetEye(Vector3D eye) { _eye = eye; if (_surf != null) _eyeCentre = _surf.Centre; }

        /// <summary>Game thread, from Tick, once the planet is known: true while the manifest's bodies are this planet's water
        /// (the caller then skips the painted-ice-lake search).</summary>
        static bool ManifestTick(Vector3D pdir)
        {
            var planet = _surf.Planet;
            if (_manFor == null || !ReferenceEquals(_manFor.Planet, planet))
            {
                double now = _clock.Elapsed.TotalSeconds;
                if (now - _manAsked < 5 && _manFor != null) return false;
                _manAsked = now;
                bool building; Manifest m = null;
                try { m = ManifestSource.Read(planet, out building); }
                catch (Exception ex) { building = false; Log.Line("manifest bodies: reading the manifest threw: " + ex.Message); }
                if (building) { ManifestNote = "GaianProphesy is still making this planet's manifest"; return false; }
                _manFor = new MyPlanetRef { Planet = planet, Sub = planet.Generator != null ? planet.Generator.Id.SubtypeName : null };
                // 2026-10-26: every body is Water's (ManifestSource.Split, the split: Hydro has the rivers and streams only)
                _man = m != null && m.LakeOwner != null ? m : null;
                _manK = _man != null ? ManifestSource.Scale(_man, planet.MinimumRadius) : 1;
                _bodyWindow = new Vector3D(double.NaN, 0, 0); _bodyWindows.Clear();
                ManifestNote = m == null ? "this planet has no water manifest -- Water's own lakes" : _man == null ? "the manifest is version " + m.Version + " (no owners before v4) -- Hydro draws every body"
                             : "the manifest's bodies: " + ManifestSource.Describe(_man);
                Log.Line("manifest bodies: " + _surf.Name + ": " + ManifestNote);
                double shift = DatumShift();
                if (shift != 0) Log.Line("datum: saved ocean is " + (m != null && !double.IsNaN(m.SeaRadius) ? (m.SeaRadius * _manK + shift).ToString("0.0") : "?")
                    + " m, model sea " + (m != null && !double.IsNaN(m.SeaRadius) ? (m.SeaRadius * _manK).ToString("0.0") : "?")
                    + " m; lakes are drawn " + (-shift).ToString("0") + " m down with the saved ocean");
            }
            // A saved ocean ratio moves the sea to that radius. The lakes in the window stay Water's.
            if (_man == null || !ManifestOn) { _drawsSub = null; return false; }
            // A lake-only manifest has no sea (SeaRadius is NaN), so no Body -1 sea tile will ever replace a provisional
            // 256 m swimmer tile primed from a saved /water ocean ratio during load. Drop it before it lingers airborne.
            if (double.IsNaN(_man.SeaRadius)) DropOceanBesideSea("this planet's manifest has no sea");
            // the manifest is this planet's water, but nothing can be drawn yet: Hydro keeps drawing every body meanwhile
            if (!MovingSurface.Tiles) { _drawsSub = null; return true; }
            // The subtype is the handshake Hydro reads (Draws, Far, FarAll). Clearing it makes Hydro
            // draw every far lake on the game thread (PUL-31, 19.7 ms).
            _drawsSub = _manFor.Sub;

            // bodies past the window are forgotten; the scan runs again when the player has moved BodyRecentre
            // 2026-10-29 (Torch): every player's window -- a scan again when any player is BodyRecentre from every window scanned
            double moved = 0;
            foreach (var u in _pdirs)
            {
                double near = double.MaxValue;
                foreach (var w in _bodyWindows) near = Math.Min(near, Math.Acos(Math.Min(1, Vector3D.Dot(w, u))) * _surf.Radius);
                moved = Math.Max(moved, near);
            }
            if (_bodyWindows.Count == 0) moved = double.MaxValue;
            if (_busy != 0 || _scanning || _manifestTiles.Busy) return true;
            // A saved ratio used to skip the sea tile. The GPU disc is also skipped while that ratio
            // exists, so the surface never came back after /water ocean. Build the sea at the saved level.
            if (moved > BodyRecentre) { StartBodyScan(new List<Vector3D>(_pdirs), false, HasCustomSeaLevel(_man, DatumShift())); return true; }
            StartNextBody();
            return true;
        }

        static void StartNextBody()
        {
            if (_busy != 0 || _scanning || _manifestTiles.Busy) return;
            Site next = null;
            foreach (var site in _sites)
            {
                if (site.Body < -1 || site.State != "found") continue;
                if (site.Body == -1) { next = site; break; }
                if (next == null || site.Distance < next.Distance) next = site;
            }
            if (next != null) StartBodyBuild(next);
        }

        internal sealed class BodyWant { public int Body; public Vector3D Centre; public double Cell; public int N; public bool Clipped; public double Extent; }

        static readonly List<Vector3D> _bodyWindows = new List<Vector3D>();
        static void StartBodyScan(List<Vector3D> pdirs, bool skipSea, bool customSea = false)
        {
            Vector3D pdir = pdirs[0];
            var surf = _surf; var m = _man; double k = _manK; double shift = DatumShift(); double activeSea = skipSea ? double.NaN : ActiveSeaLevel(m, k, shift); int gen = _gen;
            _scanning = true; Interlocked.Exchange(ref _busy, 1);
            Task.Run(() =>
            {
                List<BodyWant> want = null; string err = null; var sw = Stopwatch.StartNew();
                // every player's window; a body in two windows once, its tile round the player nearest it (a clipped body's)
                var wins = new Dictionary<int, Vector3D>();
                try
                {
                    want = new List<BodyWant>(); var at = new Dictionary<int, int>();
                    foreach (var u in pdirs)
                        foreach (var w in ScanBodies(m, u, surf.Radius, skipSea, customSea, activeSea, k, shift))
                        {
                            int i;
                            if (!at.TryGetValue(w.Body, out i)) { at[w.Body] = want.Count; want.Add(w); wins[w.Body] = u; continue; }
                            if (w.Clipped && Vector3D.Dot(u, Vector3D.Normalize(w.Centre)) > Vector3D.Dot(wins[w.Body], Vector3D.Normalize(want[i].Centre))) { want[i] = w; wins[w.Body] = u; }
                        }
                }
                catch (Exception ex) { err = ex.ToString(); }
                _results.Enqueue(() =>
                {
                    Interlocked.Exchange(ref _busy, 0); _scanning = false;
                    if (gen != _gen || !ReferenceEquals(surf, _surf)) return;
                    if (err != null) { Log.Line("manifest bodies: the scan failed -- " + err); return; }
                    _bodyWindow = pdir; _bodyWindows.Clear(); _bodyWindows.AddRange(pdirs); Scans++;
                    int added = 0;
                    foreach (var w in want)
                    {
                        var have = _sites.Where(s => s.Body == w.Body).ToList();
                        // a body wholly in its tile keeps it; a clipped one (the sea, the largest lakes) is built again round the
                        // player, the old tile shown until the new one is ready
                        if (have.Any(s => !s.Clipped && (s.State == "built" || s.State == "dry" || s.State == "found" || s.State == "solving"))) continue;
                        Vector3D wp; if (!wins.TryGetValue(w.Body, out wp)) wp = pdir;
                        if (have.Any(s => s.State == "found")) { foreach (var s in have.Where(x => x.State == "found")) { s.Dir = w.Centre; s.Window = wp; s.Clipped = w.Clipped; s.Extent = w.Extent; s.MapCells = w.N; s.Requested = (float)w.Cell; } continue; }
                        var site = new Site { Id = _nextId++, Kind = w.Body == -1 ? "sea" : "lake", Body = w.Body, Dir = w.Centre, Window = wp, Clipped = w.Clipped, Extent = w.Extent, MapCells = w.N, Requested = (float)w.Cell };
                        site.Liquid = BodyLiquid(m, w.Body); site.U10 = w.Body == -1 && site.Liquid == Liquids.WaterKind ? SeaWind.At(w.Centre) : BodyWind;   // 2026-10-23: the sea's wind by latitude (SeaWind)
                        site.Fetch = BodyFetch(m, w.Body, k); site.Salt = w.Body == -1 && m.SeaSalt != 0;
                        site.Distance = Math.Acos(Math.Min(1, Vector3D.Dot(site.Dir, pdir))) * surf.Radius;
                        _sites.Add(site); added++;
                    }
                    // bodies no longer in the window go (their tiles and their swimmers' water)
                    var keepBodies = new HashSet<int>(want.Select(w => w.Body));
                    foreach (var s in _sites.Where(x => x.Body >= -1 && !keepBodies.Contains(x.Body)).ToList()) { Hide(s); _sites.Remove(s); }
                    if (ShouldDropProvisionalOcean(ManifestOn, m, keepBodies.Contains(-1)))
                        DropOceanBesideSea(double.IsNaN(m.SeaRadius) ? "this planet's manifest has no sea" : "no manifest sea in the local window");
                    PublishBodies();
                    LastDiscovery = want.Count + " manifest bod" + (want.Count == 1 ? "y" : "ies") + " in the 16 km round you (" + added + " to build), scanned in " + sw.ElapsedMilliseconds + " ms";
                    Log.Line("manifest bodies: " + LastDiscovery + (want.Count > 0 ? " -- " + string.Join(", ", want.Select(w => (w.Body == -1 ? "the sea" : "lake " + w.Body) + (w.Clipped ? " (cut at the window)" : ""))) : ""));
                });
            });
        }

        /// <summary>Game-free: the bodies Water owns in the window round pdir, and the tile each is built on.</summary>
        internal static List<BodyWant> ScanBodies(Manifest m, Vector3D pdir, double radius, bool skipSea = false, bool customSea = false, double activeSeaLevel = double.NaN, double k = 1.0, double shift = 0.0)
        {
            var list = new List<BodyWant>();
            int sn = (int)Math.Round(BodyN * BodyCell / ScanStep);
            var win = new TangentGrid(pdir, radius, ScanStep, sn);
            bool sea = customSea && !double.IsNaN(m.SeaRadius); var box = new Dictionary<int, int[]>();
            for (int y = 0; y < sn; y++) for (int x = 0; x < sn; x++)
            {
                var d = win.Dir(x + 0.5, y + 0.5);
                if (!sea && m.SeaOwner == 1 && !double.IsNaN(m.SeaRadius) && m.OceanNear(d)) sea = true;
                int L = m.LakeAt(d);
                if (L < 0 || L >= m.LakeOwner.Length || m.LakeOwner[L] != 1 || !(m.Lakes[L].Area > 0)) continue;
                if (!double.IsNaN(activeSeaLevel) && IsLakeSubmergedUnderSea(m.Lakes[L].Level * k + shift, activeSeaLevel)) continue;
                int[] b; if (!box.TryGetValue(L, out b)) box[L] = b = new[] { x, y, x, y };
                b[0] = Math.Min(b[0], x); b[1] = Math.Min(b[1], y); b[2] = Math.Max(b[2], x); b[3] = Math.Max(b[3], y);
            }
            if (sea && !skipSea) list.Add(new BodyWant { Body = -1, Centre = pdir, Cell = BodyCell, N = BodyN, Clipped = true, Extent = BodyN * BodyCell });
            foreach (var kv in box.OrderBy(kv => kv.Key))
            {
                var b = kv.Value;
                int x0 = Math.Max(0, b[0] - 2), y0 = Math.Max(0, b[1] - 2), x1 = Math.Min(sn - 1, b[2] + 2), y1 = Math.Min(sn - 1, b[3] + 2);
                bool clipped = b[0] - 2 < 0 || b[1] - 2 < 0 || b[2] + 2 > sn - 1 || b[3] + 2 > sn - 1;
                double size = Math.Max(x1 - x0 + 1, y1 - y0 + 1) * ScanStep;
                double cell = Math.Max(4, Math.Min(BodyCell, Math.Round(size / 400)));
                int n = (int)Math.Ceiling(size / cell);
                list.Add(new BodyWant { Body = kv.Key, Centre = win.Dir((x0 + x1 + 1) * 0.5, (y0 + y1 + 1) * 0.5), Cell = cell, N = n, Clipped = clipped, Extent = size });
            }
            // v0.2.4: if more than MaxWindowLakes, rank by score = arcDist - 1.5 * size (nearest & largest first), keep top N
            if (list.Count > (sea && !skipSea ? MaxWindowLakes + 1 : MaxWindowLakes))
            {
                var lakes = list.Where(w => w.Body >= 0).ToList();
                if (lakes.Count > MaxWindowLakes)
                {
                    lakes.Sort((a, b2) =>
                    {
                        double da = Math.Acos(Math.Min(1, Vector3D.Dot(a.Centre, pdir))) * radius - 1.5 * a.Extent;
                        double db = Math.Acos(Math.Min(1, Vector3D.Dot(b2.Centre, pdir))) * radius - 1.5 * b2.Extent;
                        int c = da.CompareTo(db);
                        return c != 0 ? c : a.Body.CompareTo(b2.Body);
                    });
                    var keep = new HashSet<int>(lakes.Take(MaxWindowLakes).Select(w => w.Body));
                    list.RemoveAll(w => w.Body >= 0 && !keep.Contains(w.Body));
                }
            }
            return list;
        }

        static void StartBodyBuild(Site site, double savedLevel = double.NaN)
        {
            var surf = _surf; var m = _man;
            int body = site.Body;
            double k = _manK, shift = body == -2 ? 0 : DatumShift(), today = SeaIce.Today;
            double activeSea = ActiveSeaLevel(m, k, shift);
            bool customSea = HasCustomSeaLevel(m, shift);
            bool sea = body < 0;
            bool preview = sea && !site.PreviewAttempted;
            if (preview)
                foreach (var s in _sites)
                    if (s.Body == body && s.Kind == site.Kind && s.State == "built") { preview = false; break; }
            var g = preview ? new TangentGrid(site.Window, surf.Radius, BodyCell, 8)
                : new TangentGrid(site.Dir, surf.Radius, sea ? BodyCell : site.Requested, sea ? BodyN : site.MapCells);
            byte liquid = site.Liquid;
            bool salt = site.Salt;
            double modelLv = body == -2 ? savedLevel : body == -1 ? m.SeaRadius * k : m.Lakes[body].Level * k;
            if (!_manifestTiles.TryQueue(current =>
            {
                long start = Stopwatch.GetTimestamp();
                SheetLake lake = null;
                string error = null;
                try
                {
                    using (var pin = surf.Pin())
                    {
                        if (!pin.Valid) throw new InvalidOperationException("planet storage closed before tile build");
                        CheckBuild(current);
                        Func<Vector3D, bool> near = null, core = null, borderExclude = null;
                        if (body >= 0) { near = d => m.LakeNear(d, body); core = d => m.LakeAt(d) == body; }
                        else if (body == -1 && !customSea) { near = m.OceanNear; core = m.Ocean; }
                        else if (body == -1 && customSea && m != null)
                        {
                            core = m.Ocean;
                            borderExclude = d =>
                            {
                                int lid = m.LakeAt(d);
                                return lid >= 0 && m.Lakes != null && lid < m.Lakes.Length
                                    && !IsLakeSubmergedUnderSea(m.Lakes[lid].Level * k + shift, activeSea);
                            };
                        }
                        lake = BuildManifestTerrain(g, surf.Height, modelLv + shift, near, core, body >= 0,
                            surf.EditedTerrain(current), current, borderExclude);
                        if (body >= 0 && lake.WetCells > 0 && IsLakeSubmergedUnderSea(g.R0 + lake.Level, activeSea))
                        {
                            Array.Clear(lake.Wet, 0, lake.Wet.Length);
                            lake.WetCells = 0;
                            lake.FineWet.Clear();
                            lake.FineTuck.Clear();
                            lake.Note = "submerged under the active sea (" + (g.R0 + lake.Level).ToString("0.0") + " m)";
                        }
                        CheckBuild(current);
                        if (body >= -1 && lake.WetCells > 0)
                        {
                            int iced;
                            lake.Ice = SeaIce.Cover(lake, liquid, salt, BodyClimate(m, modelLv / k), today, out iced);
                            lake.IceCells = iced;
                            CheckBuild(current);
                        }
                        if (!HopelessWorlds.Net.Dedicated && (sea || lake.WetCells > 0)) lake.PrepareGpuAndShore();
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { error = ex.ToString(); }
                long ms = (long)((Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency);
                return new BodyTileResult(site, surf, lake, preview, ms, error);
            })) return;
            site.State = "solving";
        }

        static void InstallManifestTile()
        {
            var r = _manifestTiles.Take();
            if (r == null || !ReferenceEquals(r.Surface, _surf) || !_sites.Contains(r.Site)) return;
            var s = r.Site;
            var surf = r.Surface;
            var planet = surf.Planet;
            if (planet == null || !planet.InScene || planet.Closed || planet.MarkedForClose || !surf.Matches(planet)) return;
            if (r.Preview) { s.PreviewAttempted = true; s.State = "found"; }
            if (r.Error != null)
            {
                if (!r.Preview) { s.State = "failed"; s.Note = r.Error; }
                Log.Line("manifest bodies: " + Name(s) + " FAILED -- " + r.Error);
                return;
            }
            var lake = r.Lake;
            if (r.Preview)
            {
                if (lake == null || lake.WetCells == 0) return;
                var prov = new Site { Id = _nextId++, Kind = s.Kind, Body = s.Body, Liquid = s.Liquid, Salt = s.Salt,
                    U10 = s.U10, Fetch = s.Fetch, Dir = s.Window, State = "built", Note = "provisional", Lake = lake, Clipped = true };
                _sites.Add(prov);
                if (s.Body == -1) DropOceanBesideSea();
                if (s.Body >= -1) PublishBodies();
                Log.Line("manifest bodies: " + Name(prov) + " preview built at " + (lake.Grid.R0 + lake.Level).ToString("0.0")
                    + " m, " + lake.WetCells + " wet cells, worker " + r.Ms + " ms");
                return;
            }
            s.Ms = r.Ms;
            s.Lake = lake;
            s.State = lake.WetCells == 0 && s.Body >= -1 ? "dry" : "built";
            Builds++;
            if (s.Body >= 0 && !s.Clipped)
            {
                var levels = new Dictionary<long, double>(_basinLevel);
                levels[(surf.PlanetId << 16) ^ s.Body] = lake.WetCells == 0 ? double.NaN : lake.Grid.R0 + lake.Level;
                _basinLevel = levels;
            }
            // Replace even with a dry tile, so receding water cannot leave the previous sheet alive.
            for (int i = _sites.Count - 1; i >= 0; i--)
            {
                var old = _sites[i];
                if (old == s || old.Body != s.Body || old.Kind != s.Kind) continue;
                Hide(old);
                _sites.RemoveAt(i);
            }
            if (s.Body == -1) DropOceanBesideSea();
            if (s.Body >= -1) PublishBodies();
            Log.Line("manifest bodies: " + Name(s) + " " + s.State + " at " + (lake.Grid.R0 + lake.Level).ToString("0.0")
                + " m, " + lake.WetCells + " wet cells, worker " + r.Ms + " ms" + (lake.Note == null ? "" : "; " + lake.Note));
        }

        // Pure tile assembly shared by the worker and the synchronous reference checks.
        internal static SheetLake BuildManifestTerrain(TangentGrid grid, Func<Vector3D, double> procedural, double level,
            Func<Vector3D, bool> near, Func<Vector3D, bool> core, bool basin, SavedVoxelTerrain terrain, Func<bool> current,
            Func<Vector3D, bool> borderExclude = null)
        {
            Func<Vector3D, double> height = procedural;
            Func<Vector3D, double, double> fineHeightAtLevel = null;
            Func<int, int, bool> edited = null;
            if (terrain != null && (terrain.AffectsForMode(grid, 0, 0, grid.N, grid.N, level, basin)
                || terrain.HasCollapsedRegion(grid, 0, 0, grid.N, grid.N, procedural, level, basin)))
            {
                const int block = 8;
                int side = (grid.N + block - 1) / block;
                var cells = new byte[grid.N * grid.N];
                var modified = new byte[side * side];
                edited = (x, y) =>
                {
                    int bx = x / block, by = y / block, i = bx + side * by;
                    if (modified[i] == 0)
                    {
                        int x0 = Math.Max(0, bx * block - 2), y0 = Math.Max(0, by * block - 2);
                        int x1 = Math.Min(grid.N, (bx + 1) * block + 2), y1 = Math.Min(grid.N, (by + 1) * block + 2);
                        modified[i] = terrain.AffectsForMode(grid, x0, y0, x1 - x0, y1 - y0, level, basin)
                            || terrain.HasCollapsedRegion(grid, bx * block, by * block, block, block, procedural, level, basin) ? (byte)2 : (byte)1;
                    }
                    if (modified[i] != 2) return false;
                    int cell = x + y * grid.N;
                    if (cells[cell] == 0)
                        cells[cell] = terrain.AffectsCell(grid, x, y, procedural, level, basin)
                            ? (byte)2 : (byte)1;
                    return cells[cell] == 2;
                };
                Func<Vector3D, double, bool> touchesEdited = (d, h) =>
                {
                    var uv = grid.UV(d);
                    int x = Math.Max(0, Math.Min(grid.N - 1, (int)uv.X)), y = Math.Max(0, Math.Min(grid.N - 1, (int)uv.Y));
                    return edited(x, y)
                        || (x > 0 && uv.X - x < 0.5 / grid.Cell && edited(x - 1, y))
                        || (y > 0 && uv.Y - y < 0.5 / grid.Cell && edited(x, y - 1));
                };
                height = d =>
                {
                    double h = procedural(d);
                    if (!touchesEdited(d, h)) return h;
                    return basin ? terrain.Height(d, h) : terrain.HeightAtLevel(d, h, level);
                };
                if (basin)
                {
                    // Once ClosedBasin solves the exact lake level, classify fine shoreline voxels directly at that
                    // water plane just like the main ocean (immune to rock overhangs and steep carved banks).
                    fineHeightAtLevel = (d, lv) =>
                    {
                        double h = procedural(d);
                        return touchesEdited(d, h) ? terrain.HeightAtLevel(d, h, lv) : h;
                    };
                }
            }
            return near == null ? BuildOceanTile(grid, height, level, edited, current, core, borderExclude)
                : BuildBodyTile(grid, height, level, near, core, basin, edited, current, fineHeightAtLevel);
        }

        static void CheckBuild(Func<bool> current)
        {
            if (current != null && !current()) throw new OperationCanceledException();
        }

        /// <summary>Game-free: a body's liquid (the sea's or the lake's; water before v3).</summary>
        internal static byte BodyLiquid(Manifest m, int body)
        {
            if (body == -1) return m.SeaKind;
            return m.LakeKind != null && body >= 0 && body < m.LakeKind.Length ? m.LakeKind[body] : Liquids.WaterKind;
        }
        /// <summary>Game-free: a body's fetch for the wind's waves, Hydro's rule (the sea 100 km, a lake the root of its area).</summary>
        internal static double BodyFetch(Manifest m, int body, double k)
        {
            return body == -1 ? SeaFetch : Math.Max(10, Math.Sqrt(Math.Max(0, m.Lakes[body].Area)) * k);
        }

        /// <summary>Game-free: the climate's mean temperature at a place for water standing at levelM (m from the centre, in the
        /// manifest's own units), NaN where the manifest has no climate (before v3).</summary>
        internal static Func<Vector3D, double> BodyClimate(Manifest m, double levelM)
        {
            return d => { double mean, day; return m.ClimateAt(d, levelM - m.R, out mean, out day) ? mean : double.NaN; };
        }

        internal static string ManifestStatus()
        {
            var b = _bodySnap;
            return "manifest bodies" + (ManifestOn ? "" : " OFF (/water manifest on)") + ": " + ManifestNote + (_drawsSub != null ? "; drawn here: " + (b.Length == 0 ? "none yet" : string.Join(", ", b.Select(x => (x.Body == -1 ? "the sea" : "lake " + x.Body) + " (" + LiquidName(x.Liquid) + (x.Lake.IceCells > 0 ? ", ice" : "") + ")"))) : "") + "; " + Scans + " scans, " + Builds + " tiles built";
        }

        static string Name(Site s) { return s.Body < 0 ? "the " + s.Kind + " (" + s.Id + ")" : "lake " + s.Body + " (" + s.Id + ")"; }
        static string LiquidName(byte kind) { return Liquids.Of(kind).Name; }

        static void PublishBodies()
        {
            int count = 0, dry = 0;
            foreach (var s in _sites)
            {
                if (s.Body < -1 || s.Lake == null) continue;
                if (s.State == "built") count++;
                else if (s.State == "dry") { count++; dry++; }
            }
            var near = count > 0 ? new Site[count] : Array.Empty<Site>();
            var empty = dry > 0 ? new WaterLake[dry] : Array.Empty<WaterLake>();
            int i = 0, j = 0;
            foreach (var s in _sites)
            {
                if (s.Body < -1 || s.Lake == null || (s.State != "built" && s.State != "dry")) continue;
                // Dry tiles own their extent too; far billboards must not refill a drained basin.
                near[i++] = s;
                if (s.State == "dry") empty[j++] = new WaterLake { Body = s.Body, Sheet = s.Lake, Centre = _surf.Centre,
                    PlanetId = _surf.PlanetId, Liquid = s.Liquid, Name = s.Kind };
            }
            _bodySnap = near;
            _dryManifest = empty;
        }

        /// <summary>The 256 m tile primed from the saved ratio is only for the moment before a sea tile exists.
        /// Once the sea is built -- or the planet's manifest has no sea in this window -- it must stand down or it lingers as an airborne square.</summary>
        static void DropOceanBesideSea(string reason = null)
        {
            bool any = false;
            for (int i = 0; i < _sites.Count; i++)
                if (_sites[i].Kind == "ocean") { any = true; break; }
            if (!any) return;
            var gone = _sites.Where(x => x.Kind == "ocean").ToList();
            foreach (var o in gone) { Hide(o); _sites.Remove(o); }
            WaterBody.Refresh();
            Log.Line("manifest bodies: the saved-radius swimmer tile stands down (" + (reason ?? "the sea tile is the only sea") + ")");
        }

        /// <summary>Game-free: a body's tile at a fixed level. Wet: the ground under the level where near(dir) holds (the body's
        /// mask and its neighbours), joined (8-connected) to a cell where core(dir) holds (the mask itself). The cells on the
        /// shore are sampled again at about 2 m (the fine band), wet where the ground there is under the level and near holds.
        /// A lake also drops any of that water that can reach outside its mask without climbing back to the level: the coarse
        /// mask cell is hundreds of metres wide, and the flood was painting the slope beside the basin.</summary>
        internal static SheetLake BuildBodyTile(TangentGrid g, Func<Vector3D, double> height, double levelRadius,
            Func<Vector3D, bool> near, Func<Vector3D, bool> core, bool basin = false, Func<int, int, bool> edited = null,
            Func<bool> current = null, Func<Vector3D, double, double> fineHeightAtLevel = null)
        {
            int n = g.N;
            int sub = Math.Max(1, (int)Math.Round(g.Cell / 2));
            var L = new SheetLake { Grid = g, Level = (float)(levelRadius - g.R0), Ground = new float[n * n], Wet = new bool[n * n], Ring = new bool[n * n], Band = new bool[n * n], Sub = sub, Spill = float.PositiveInfinity, CoarseSpill = float.PositiveInfinity };
            bool seedMaskFlood = !basin || OldBasin;
            var cand = seedMaskFlood ? new bool[n * n] : null;
            var onMask = new bool[n * n];
            var q = seedMaskFlood ? new Queue<int>() : null;
            for (int y = 0; y < n; y++) for (int x = 0; x < n; x++)
            {
                if (x == 0) CheckBuild(current);
                int i = x + n * y; var d = g.Dir(x + .5, y + .5);
                double radius = height(d);
                float ground = (float)(radius - g.R0); L.Ground[i] = ground;
                if (core(d)) onMask[i] = true;
                if (seedMaskFlood && (basin ? ground < L.Level : radius < levelRadius)
                    && (near(d) || (!basin && edited != null && edited(x, y))))
                {
                    cand[i] = true;
                    if (onMask[i]) { L.Wet[i] = true; q.Enqueue(i); }
                }
            }
            while (q != null && q.Count > 0)
            {
                int i = q.Dequeue(), x = i % n, y = i / n;
                for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++)
                {
                    int xx = x + dx, yy = y + dy; if (xx < 0 || yy < 0 || xx >= n || yy >= n) continue;
                    int j = xx + n * yy; if (cand[j] && !L.Wet[j]) { L.Wet[j] = true; q.Enqueue(j); }
                }
            }
            float[] spill = null;
            if (basin) { if (OldBasin) KeepBasin(L, onMask); else ClosedBasin(L, onMask, current, out spill); L.Cross = new bool[n * n]; L.ShorePad = 1; L.FineTuck = new HashSet<long>(); }
            else { KeepOpenSea(L, onMask, height, levelRadius, current); L.Cross = new bool[n * n]; L.ShorePad = 2; L.FineTuck = new HashSet<long>(); }
            double fineLevel = basin ? g.R0 + L.Level : levelRadius;
            float low = float.PositiveInfinity;
            float[] fineH = sub >= 2 && sub <= GpuData.MaxFineSub ? new float[sub * sub] : null;
            byte[] fineReach = basin && edited != null ? new byte[sub * sub] : null;
            int[] fineQueue = basin && edited != null ? new int[sub * sub] : null;
            for (int i = 0; i < n * n; i++) if (L.Wet[i]) { L.WetCells++; L.MaxDepth = Math.Max(L.MaxDepth, L.Level - L.Ground[i]); if (L.Ground[i] < low) { low = L.Ground[i]; L.Start = i; } }
            foreach (int candidate in FineCandidates(L, basin, edited))
            {
                CheckBuild(current);
                int i = candidate >> 2, cls = candidate & 3;
                if (cls == 3 && L.FineBlocks >= GpuData.MaxFineBlocks) break;
                int x = i % n, y = i / n;
                bool editedCell = edited != null && edited(x, y);
                bool editedDryBasin = basin && editedCell && !L.Wet[i];
                bool refusedSpill = false;
                if (basin && !L.Wet[i] && spill != null)
                {
                    if (spill[i] < L.Level - 0.02f) refusedSpill = true;
                    else if (editedDryBasin && L.Ground[i] <= L.Level + 0.05f && spill[i] <= L.Level + 0.05f)
                        refusedSpill = ReachesOpenSpillway(L, spill, x, y);
                }
                if (refusedSpill) continue;
                if (editedDryBasin) Array.Clear(fineReach, 0, fineReach.Length);
                bool boundary = cls == 1 || (editedCell && L.Wet[i]);
                bool under = false, over = false, tuckHit = false;
                for (int fy = 0; fy < sub; fy++) for (int fx = 0; fx < sub; fx++)
                {
                    double u = x + (fx + .5) / sub, v = y + (fy + .5) / sub; var d = g.Dir(u, v);
                    L.FineSamples++;
                    double h = fineHeightAtLevel != null ? fineHeightAtLevel(d, fineLevel) : height(d);
                    if (fineH != null) fineH[fx + sub * fy] = (float)(h - fineLevel);
                    bool inNear = near(d) || editedCell || (basin && cls == 1);
                    if (editedDryBasin)
                    {
                        fineReach[fx + sub * fy] = inNear && h < fineLevel + 1.5
                            ? (byte)(h < fineLevel ? 2 : 1) : (byte)0;
                        if (h >= fineLevel || !inNear) over = true;
                        continue;
                    }
                    if (h < fineLevel && inNear)
                    {
                        under = true;
                        L.FineWet.Add((long)(x * sub + fx) + (long)n * sub * (y * sub + fy));
                    }
                    else
                    {
                        over = true;
                        if (L.FineTuck != null && h < fineLevel + 1.5 && inNear)
                        {
                            tuckHit = true;
                            L.FineTuck.Add((long)(x * sub + fx) + (long)n * sub * (y * sub + fy));
                        }
                    }
                }
                if (editedDryBasin)
                {
                    int head = 0, tail = 0;
                    for (int fy = 0; fy < sub; fy++) for (int fx = 0; fx < sub; fx++)
                    {
                        int at = fx + sub * fy;
                        if (fineReach[at] == 0 || (fineReach[at] & 4) != 0
                            || (fx != 0 && fx != sub - 1 && fy != 0 && fy != sub - 1)) continue;
                        bool touchesWet = false;
                        for (int dy = -1; dy <= 1 && !touchesWet; dy++)
                            for (int dx = -1; dx <= 1; dx++)
                            {
                                if ((dx == 0 && dy == 0) || (dx < 0 && fx != 0) || (dx > 0 && fx != sub - 1)
                                    || (dy < 0 && fy != 0) || (dy > 0 && fy != sub - 1)) continue;
                                int nx = x + dx, ny = y + dy;
                                if (nx < 0 || ny < 0 || nx >= n || ny >= n) continue;
                                if (L.Wet[nx + n * ny]) { touchesWet = true; break; }
                                // v0.2.25: cls==1 runs before cls==2 in FineCandidates; allow multi-cell carved basin coves
                                // to seed across shared cardinal edges (dx==0||dy==0) from an adjacent cls==1 FineWet sample.
                                if (dx == 0 || dy == 0)
                                {
                                    long nfk = (long)(x * sub + fx + dx) + (long)n * sub * (y * sub + fy + dy);
                                    if (L.FineWet.Contains(nfk)) { touchesWet = true; break; }
                                }
                            }
                        if (touchesWet) { fineReach[at] |= 4; fineQueue[tail++] = at; }
                    }
                    while (head < tail)
                    {
                        int at = fineQueue[head++], fx = at % sub, fy = at / sub;
                        byte state = (byte)(fineReach[at] & 3);
                        long key = (long)(x * sub + fx) + (long)n * sub * (y * sub + fy);
                        if (state == 2) { under = true; L.FineWet.Add(key); }
                        else { tuckHit = true; L.FineTuck.Add(key); }
                        int left = fx > 0 ? at - 1 : -1, right = fx + 1 < sub ? at + 1 : -1;
                        int down = fy > 0 ? at - sub : -1, up = fy + 1 < sub ? at + sub : -1;
                        if (left >= 0 && fineReach[left] != 0 && (fineReach[left] & 4) == 0) { fineReach[left] |= 4; fineQueue[tail++] = left; }
                        if (right >= 0 && fineReach[right] != 0 && (fineReach[right] & 4) == 0) { fineReach[right] |= 4; fineQueue[tail++] = right; }
                        if (down >= 0 && fineReach[down] != 0 && (fineReach[down] & 4) == 0) { fineReach[down] |= 4; fineQueue[tail++] = down; }
                        if (up >= 0 && fineReach[up] != 0 && (fineReach[up] & 4) == 0) { fineReach[up] |= 4; fineQueue[tail++] = up; }
                    }
                }
                // v0.2.25: steep rocky ridge/cliff-toe edge tuck on dry boundary cells (cls == 1). On 4 m lake cells
                // (or larger multi-subcell lakes), probe wet-facing sub-cell edges & corners inset 0.02 cell and emit
                // render-only FineTuck up to +2.5 m (covering steep slopes and voxel/heightmap offsets while keeping
                // tall >=3.5 m vertical dry walls 0UL and leaving physics FineWet untouched).
                if (!L.Wet[i] && cls == 1 && L.FineTuck != null)
                {
                    for (int fy = 0; fy < sub; fy++) for (int fx = 0; fx < sub; fx++)
                    {
                        if (fx != 0 && fx != sub - 1 && fy != 0 && fy != sub - 1) continue;
                        long fkey = (long)(x * sub + fx) + (long)n * sub * (y * sub + fy);
                        if (L.FineWet.Contains(fkey) || L.FineTuck.Contains(fkey)) continue;
                        bool edgeWet = false;
                        for (int dy = -1; dy <= 1 && !edgeWet; dy++)
                            for (int dx = -1; dx <= 1 && !edgeWet; dx++)
                            {
                                if ((dx == 0 && dy == 0) || (dx < 0 && fx != 0) || (dx > 0 && fx != sub - 1)
                                    || (dy < 0 && fy != 0) || (dy > 0 && fy != sub - 1)) continue;
                                int nx = x + dx, ny = y + dy;
                                if (nx < 0 || ny < 0 || nx >= n || ny >= n || !L.Wet[nx + n * ny]) continue;
                                double euBase = dx < 0 ? x + 0.02 : (dx > 0 ? x + 0.98 : x + (fx + .5) / sub);
                                double evBase = dy < 0 ? y + 0.02 : (dy > 0 ? y + 0.98 : y + (fy + .5) / sub);
                                int probes = (dx == 0 || dy == 0) ? 3 : 1;
                                for (int pr = 0; pr < probes; pr++)
                                {
                                    double eu = euBase, ev = evBase;
                                    if (pr == 1)
                                    {
                                        if (dx != 0) ev = y + Math.Max(0.02, (double)fy / sub);
                                        else eu = x + Math.Max(0.02, (double)fx / sub);
                                    }
                                    else if (pr == 2)
                                    {
                                        if (dx != 0) ev = y + Math.Min(0.98, (double)(fy + 1) / sub);
                                        else eu = x + Math.Min(0.98, (double)(fx + 1) / sub);
                                    }
                                    var ed = g.Dir(eu, ev);
                                    if (!(near(ed) || editedCell || basin)) continue;
                                    double eh = fineHeightAtLevel != null ? fineHeightAtLevel(ed, fineLevel) : height(ed);
                                    if (eh < fineLevel + 2.5) { edgeWet = true; break; }
                                }
                            }
                        if (edgeWet)
                        {
                            tuckHit = true;
                            L.FineTuck.Add(fkey);
                        }
                    }
                }
                bool cross = !L.Wet[i] && ((under || tuckHit) && over
                    || (under && (basin ? (cls == 1 || editedDryBasin) : (editedCell && KeepSubmergedFine(L, x, y, cls)))));
                if (cross && L.Cross != null) L.Cross[i] = true;
                if (boundary || under || tuckHit)
                {
                    L.Band[i] = true;
                    // Skip only refused completely-submerged hollows (!Wet && under && !over) so dry inland bowls stay dry;
                    // dry boundary cliffs/beaches (!under && over) keep their 2 m heights so bilinear interpolation across the cell seam is seamless.
                    bool emitFine = L.Wet[i] || L.Cross == null || cross || (!under && over);
                    if (fineH != null && emitFine) AddFineBlock(L, i, fineH);
                }
            }
            return L;
        }

        // v0.2.25: exact drainage check for an edited rim-height dry cell on a rim-lowered basin.
        // Walks over non-wet low cells (Ground <= Level+0.05, spill <= Level+0.05) to distinguish a true
        // open spillway (reaches tile border or spill < Level-0.02) from sealed flat shoreline cells inside the rim.
        static bool ReachesOpenSpillway(SheetLake L, float[] spill, int sx, int sy)
        {
            int n = L.Grid.N;
            if (sx == 0 || sy == 0 || sx == n - 1 || sy == n - 1) return true;
            float hi = L.Level + 0.05f, lo = L.Level - 0.02f;
            var seen = new HashSet<int>();
            var q = new Queue<int>();
            int start = sx + n * sy;
            seen.Add(start);
            q.Enqueue(start);
            while (q.Count > 0)
            {
                int cur = q.Dequeue(), cx = cur % n, cy = cur / n;
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        if (dx == 0 && dy == 0) continue;
                        int nx = cx + dx, ny = cy + dy;
                        if (nx < 0 || ny < 0 || nx >= n || ny >= n) continue;
                        int j = nx + n * ny;
                        if (L.Wet[j] || !seen.Add(j)) continue;
                        if (spill[j] < lo) return true;
                        if (L.Ground[j] <= hi && spill[j] <= hi)
                        {
                            if (nx == 0 || ny == 0 || nx == n - 1 || ny == n - 1) return true;
                            q.Enqueue(j);
                        }
                    }
            }
            return false;
        }

        // Both ocean builders use 512² tiles. Share the immutable radial order; other sizes
        // are built on demand. Counting sort is linear and breaks equal distances in raster order.
        static class OceanFineOrder
        {
            internal static readonly int[] Cells = RadialFineOrder(BodyN);
        }

        static int[] RadialFineOrder(int n)
        {
            int mid = n / 2;
            var bins = new int[2 * mid * mid + 1];
            for (int y = -mid; y < n - mid; y++)
                for (int x = -mid; x < n - mid; x++)
                    bins[x * x + y * y]++;
            for (int d = 0, at = 0; d < bins.Length; d++)
            {
                int count = bins[d];
                bins[d] = at;
                at += count;
            }
            var order = new int[n * n];
            for (int y = -mid, i = 0; y < n - mid; y++)
                for (int x = -mid; x < n - mid; x++, i++)
                    order[bins[x * x + y * y]++] = i;
            return order;
        }

        static IEnumerable<int> FineCandidates(SheetLake lake, bool basin, Func<int, int, bool> edited = null)
        {
            int n = lake.Grid.N;
            var order = n == BodyN ? OceanFineOrder.Cells : RadialFineOrder(n);
            List<int> halo = null, shelf = null;
            foreach (int i in order)
            {
                int x = i % n, y = i / n;
                int cls = FineClass(lake, x, y, basin);
                // For a dry cell, class 1 means an 8-adjacent wet cell, regardless of cliff height.
                if (cls == 1) yield return (i << 2) | 1;
                else
                {
                    bool editedCell = edited != null && edited(x, y);
                    if (cls == 0 && !lake.Wet[i] && editedCell && (basin || lake.Ground[i] - lake.Level >= 16f))
                        cls = FineClass(lake, x, y, basin, true);
                    if (cls == 2 || (lake.Wet[i] && editedCell))
                        (halo ?? (halo = new List<int>())).Add((i << 2) | 2);
                    else if (cls == 3 && lake.FineBlocks < GpuData.MaxFineBlocks)
                        (shelf ?? (shelf = new List<int>())).Add((i << 2) | 3);
                }
            }
            // Keep boundary and halo coverage bits even if the height atlas fills up.
            if (halo != null) foreach (int i in halo) yield return i;
            if (shelf != null && lake.FineBlocks < GpuData.MaxFineBlocks)
                foreach (int i in shelf) yield return i;
        }

        // A dry centre can miss a whole connected fine patch. For an isolated, fully submerged
        // edited halo, remove the samples as well: CPU coverage reads FineWet without checking Cross.
        static bool KeepSubmergedFine(SheetLake lake, int x, int y, int fineClass)
        {
            if (fineClass == 1) return true;
            int sub = lake.Sub;
            long stride = (long)lake.Grid.N * sub;
            long row = x * sub + stride * (y * sub);
            for (int fy = 0; fy < sub; fy++, row += stride)
                for (int fx = 0; fx < sub; fx++) lake.FineWet.Remove(row + fx);
            return false;
        }

        /// <summary>Which cells of a tile get the 2 m fine sample: 1 a wet/dry boundary cell, 2 a dry cell within two cells of
        /// water and under 16 m above the level (a cove the 32 m cells hide), 3 a shallow wet cell (under 8 m) within two cells
        /// of dry ground (a gentle beach or bar that would otherwise drop off the fine band onto coarse steps), 0 none.</summary>
        internal static int FineClass(SheetLake L, int x, int y, bool basin, bool editedCell = false)
        {
            int n = L.Grid.N, i = x + n * y;
            for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++)
            {
                int xx = x + dx, yy = y + dy;
                if (xx < 0 || yy < 0 || xx >= n || yy >= n) continue;
                if (L.Wet[xx + n * yy] != L.Wet[i]) return 1;
            }
            bool wet = L.Wet[i];
            if (!wet && ((basin && !editedCell) || (!editedCell && L.Ground[i] - L.Level >= 16f))) return 0;
            if (wet && L.Level - L.Ground[i] >= 8f) return 0;
            for (int dy = -2; dy <= 2; dy++) for (int dx = -2; dx <= 2; dx++)
            {
                int xx = x + dx, yy = y + dy;
                if (xx < 0 || yy < 0 || xx >= n || yy >= n) continue;
                if (L.Wet[xx + n * yy] != wet) return wet ? 3 : 2;
            }
            return 0;
        }

        /// <summary>2026-12-13 keep a band cell's 2 m ground (over the drawn level, m) as its block of the fine shore atlas.</summary>
        internal static void AddFineBlock(SheetLake L, int cell, float[] h)
        {
            int sub = L.Sub, b = L.FineBlocks;
            if (b >= GpuData.MaxFineBlocks) return;
            if (L.FineBlock == null) L.FineBlock = new int[L.Grid.N * L.Grid.N];
            int w = GpuData.FineRow * sub, need = (b / GpuData.FineRow + 1) * sub;
            int rows = L.FineAtlas == null ? 8 * sub : L.FineAtlas.Length / w;
            if (L.FineAtlas == null || rows < need)
            {
                while (rows < need) rows *= 2;
                rows = Math.Min(rows, GpuData.MaxFineBlocks / GpuData.FineRow * sub);
                var grown = new ushort[rows * w];
                if (L.FineAtlas != null) Array.Copy(L.FineAtlas, grown, L.FineAtlas.Length);
                L.FineAtlas = grown;
            }
            int bx = (b % GpuData.FineRow) * sub, by = (b / GpuData.FineRow) * sub;
            for (int fy = 0; fy < sub; fy++)
                for (int fx = 0; fx < sub; fx++)
                    L.FineAtlas[(by + fy) * w + bx + fx] = FftSea.ToHalf(Math.Max(-64f, Math.Min(64f, h[fx + sub * fy])));
            L.FineBlock[cell] = b + 1;
            L.FineBlocks = b + 1;
        }

        /// <summary>The sea the player stands in is one body. The manifest mask was drawn for the model's
        /// sea, hundreds of metres higher, so after the saved radius lowers the water that mask still
        /// covers the beach. A cell under the level on that mask was being seeded, and the sand behind a
        /// ridge filled. Seeds are the deep mask cells. Water spreads only where the shared edge stays
        /// under the level, so a ridge the 32 m centres miss still stops it. A shallow tile with no deep
        /// cell keeps the mask flood.</summary>
        static void KeepOpenSea(SheetLake L, bool[] onMask, Func<Vector3D, double> height, double levelRadius, Func<bool> current)
        {
            const float Deep = 8f;
            int n = L.Grid.N, count = n * n;
            var keep = new bool[count];
            var q = new Queue<int>();
            bool any = false;
            for (int i = 0; i < count; i++)
            {
                if (!L.Wet[i] || !onMask[i]) continue;
                if (L.Level - L.Ground[i] < Deep) continue;
                keep[i] = true; q.Enqueue(i); any = true;
            }
            if (!any) return;
            while (q.Count > 0)
            {
                CheckBuild(current);
                int i = q.Dequeue(), x = i % n, y = i / n;
                if (x + 1 < n) SeaStep(L, height, levelRadius, keep, q, x, y, x + 1, y);
                if (x - 1 >= 0) SeaStep(L, height, levelRadius, keep, q, x, y, x - 1, y);
                if (y + 1 < n) SeaStep(L, height, levelRadius, keep, q, x, y, x, y + 1);
                if (y - 1 >= 0) SeaStep(L, height, levelRadius, keep, q, x, y, x, y - 1);
            }
            int dropped = 0;
            for (int i = 0; i < count; i++) if (L.Wet[i] && !keep[i]) { L.Wet[i] = false; dropped++; }
            if (dropped > 0) L.Note = "dropped " + dropped + " inland cells the open sea cannot reach";
        }

        static void SeaStep(SheetLake L, Func<Vector3D, double> height, double levelRadius, bool[] keep, Queue<int> q, int x, int y, int xx, int yy)
        {
            int n = L.Grid.N, j = xx + n * yy;
            if (!L.Wet[j] || keep[j]) return;
            var g = L.Grid;
            for (int s = 0; s < 3; s++)
            {
                double t = 0.25 + 0.25 * s, u, v;
                if (xx != x) { u = Math.Max(x, xx); v = y + t; }
                else { u = x + t; v = Math.Max(y, yy); }
                if (height(g.Dir(u, v)) >= levelRadius) return;
            }
            keep[j] = true; q.Enqueue(j);
        }

        /// <summary>v0.2.23: open-sea connectivity filter for custom /water ocean tiles on manifest planets.
        /// Seeds from manifest ocean cells (openSeaSeed) plus open tile-border wet cells outside highland lakes (borderExclude),
        /// then floods 4-connected across wet cells whose shared edge stays below sea level. Drops landlocked inland craters
        /// (such as deep highland lakes whose floor dips below a raised sea level) so sea 3 never draws a lower phantom lake
        /// beneath a higher inland lake.</summary>
        static bool[] KeepOpenCustomSea(SheetLake L, Func<Vector3D, bool> openSeaSeed, Func<Vector3D, bool> borderExclude,
            Func<Vector3D, double> height, double levelRadius, Func<int, int, bool> edited, Func<bool> current)
        {
            var g = L.Grid;
            int n = g.N, count = n * n;
            var keep = new bool[count];
            var q = new Queue<int>();
            for (int y = 0; y < n; y++)
            {
                CheckBuild(current);
                bool yEdge = y == 0 || y == n - 1;
                for (int x = 0; x < n; x++)
                {
                    int i = x + n * y;
                    if (!L.Wet[i]) continue;
                    bool onBorder = yEdge || x == 0 || x == n - 1;
                    var dir = g.Dir(x + .5, y + .5);
                    bool seed = openSeaSeed(dir) || (onBorder && (borderExclude == null || !borderExclude(dir)));
                    if (!seed) continue;
                    keep[i] = true; q.Enqueue(i);
                }
            }
            while (q.Count > 0)
            {
                CheckBuild(current);
                int i = q.Dequeue(), x = i % n, y = i / n;
                if (x + 1 < n) CustomSeaStep(L, height, levelRadius, edited, keep, q, x, y, x + 1, y);
                if (x - 1 >= 0) CustomSeaStep(L, height, levelRadius, edited, keep, q, x, y, x - 1, y);
                if (y + 1 < n) CustomSeaStep(L, height, levelRadius, edited, keep, q, x, y, x, y + 1);
                if (y - 1 >= 0) CustomSeaStep(L, height, levelRadius, edited, keep, q, x, y, x, y - 1);
            }
            bool[] droppedMask = null;
            int dropped = 0, wetCells = 0;
            float maxDepth = 0f;
            for (int i = 0; i < count; i++)
            {
                if (!L.Wet[i]) continue;
                if (!keep[i])
                {
                    L.Wet[i] = false;
                    if (droppedMask == null) droppedMask = new bool[count];
                    droppedMask[i] = true;
                    dropped++;
                }
                else { wetCells++; maxDepth = Math.Max(maxDepth, L.Level - L.Ground[i]); }
            }
            L.WetCells = wetCells;
            L.MaxDepth = maxDepth;
            if (dropped > 0) L.Note = "dropped " + dropped + " inland cells the open sea cannot reach";
            return droppedMask;
        }

        static void CustomSeaStep(SheetLake L, Func<Vector3D, double> height, double levelRadius, Func<int, int, bool> edited,
            bool[] keep, Queue<int> q, int x, int y, int xx, int yy)
        {
            int n = L.Grid.N, j = xx + n * yy;
            if (!L.Wet[j] || keep[j]) return;
            var g = L.Grid;
            bool editedEdge = edited != null && (edited(x, y) || edited(xx, yy));
            bool anyWet = false;
            for (int s = 0; s < 3; s++)
            {
                double t = 0.25 + 0.25 * s, u, v;
                if (xx != x) { u = Math.Max(x, xx); v = y + t; }
                else { u = x + t; v = Math.Max(y, yy); }
                bool under = height(g.Dir(u, v)) < levelRadius;
                if (editedEdge) { if (under) { anyWet = true; break; } }
                else if (!under) return;
            }
            if (editedEdge && !anyWet) return;
            keep[j] = true; q.Enqueue(j);
        }

        /// <summary>2026-10-28 A LAKE IS A CLOSED BASIN (owner: "you still keep treating areas that are hillsides as basins. they are not. a
        /// basin is an area that is closed on all sides to some degree"). On the tile's own ground (Keen's surface at the tile's cells):
        ///   - spill[c]: the lowest level at which water at c gets out of the tile -- the least, over every way out (8-connected, to the
        ///     tile's edge), of the highest ground on the way (a priority flood from the edge). Water at c stands only below spill[c]: every
        ///     way out climbs over it. A hillside has a way out downhill, so its spill is its own ground: it holds no water.
        ///   - the lake is the deepest such water on the manifest's mask: its level is the manifest's, or the rim (spill) if that is lower --
        ///     a level over the rim would run out; less than MinDepth deep: no basin there, no lake (the manifest's coarse model put a lake
        ///     on a slope).
        ///   - its water: the cells joined to it (8-connected) under that level. Each is closed in by ground at least as high on every side.
        /// Every edge cell of the tile is a way out: MEASURED (BasinCheck, the owner's gorge), keeping the mask's edge cells shut flooded a
        /// whole open valley 900 m deep (lake 328) -- the valley runs on downhill past the tile.
        /// Replaces Revale's KeepBasin, which let the mask's own edge drain, kept slopes up to 4 m under the level, and kept cells within a
        /// metre of the rim -- the strips of water on hillsides.</summary>
        internal const float MinDepth = 0.5f;
        /// <summary>2026-10-28: each built lake's level on Keen's own ground (ClosedBasin): the rim where the manifest's level would run out,
        /// NaN where its tile found no closed basin. The far layer and the still water elsewhere use it, not the manifest's coarse level --
        /// or a lake lowered to its rim is still drawn and swum at the old level from further off. Game thread.</summary>
        static volatile Dictionary<long, double> _basinLevel = new Dictionary<long, double>();
        /// <summary>Immutable copy-on-write snapshot reference of built basin levels for worker-thread WaterSurfaceMap baking.</summary>
        internal static Dictionary<long, double> BasinLevelSnapshot { get { return _basinLevel; } }
        /// <summary>The level to use for manifest lake body (world radius): its basin's, once its tile is built; false: no lake there.</summary>
        internal static bool BasinLevel(int body, ref double level)
        {
            var surf = _surf;
            return surf == null || BasinLevelFor(surf.PlanetId, body, ref level);
        }

        internal static bool BasinLevelFor(long planetId, int body, ref double level)
        {
            double v; if (body < 0 || !_basinLevel.TryGetValue((planetId << 16) ^ body, out v)) return true;
            if (double.IsNaN(v)) return false;
            level = Math.Min(level, v); return true;
        }
        internal static bool OldBasin;                                       // BasinCheck only: Revale's KeepBasin, to compare
        internal static void ClosedBasin(SheetLake L, bool[] onMask, Func<bool> current = null)
        {
            float[] spill;
            ClosedBasin(L, onMask, current, out spill);
        }

        static void ClosedBasin(SheetLake L, bool[] onMask, Func<bool> current, out float[] spill)
        {
            int n = L.Grid.N, count = n * n;
            spill = new float[count];
            for (int i = 0; i < count; i++) spill[i] = float.PositiveInfinity;
            var heapI = new List<int>(); var heapS = new List<float>();
            for (int y = 0; y < n; y++) for (int x = 0; x < n; x++)
            {
                if (x != 0 && y != 0 && x != n - 1 && y != n - 1) continue;
                int i = x + n * y;
                spill[i] = L.Ground[i]; BasinPush(heapI, heapS, i, spill[i]);
            }
            int steps = 0;
            while (heapI.Count > 0)
            {
                if ((steps++ & 255) == 0) CheckBuild(current);
                int i; float s; BasinPop(heapI, heapS, out i, out s);
                if (s > spill[i]) continue;
                int x = i % n, y = i / n;
                for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++)
                {
                    if (dx == 0 && dy == 0) continue;
                    int xx = x + dx, yy = y + dy; if (xx < 0 || yy < 0 || xx >= n || yy >= n) continue;
                    int j = xx + n * yy;
                    float next = L.Ground[j] > s ? L.Ground[j] : s;
                    if (next < spill[j]) { spill[j] = next; BasinPush(heapI, heapS, j, next); }
                }
            }
            // the deepest standing water on the mask
            int seed = -1; float best = 0;
            for (int i = 0; i < count; i++)
            {
                if (!onMask[i]) continue;
                float w = Math.Min(L.Level, spill[i]), d = w - L.Ground[i];
                if (d > best) { best = d; seed = i; }
            }
            for (int i = 0; i < count; i++) L.Wet[i] = false;
            L.Spill = seed >= 0 ? spill[seed] : float.NaN;
            if (seed < 0 || best < MinDepth) { L.Note = "no closed basin under the manifest's level on this ground (deepest standing water " + best.ToString("0.00") + " m)"; return; }
            float level = Math.Min(L.Level, spill[seed]);
            if (level < L.Level) L.Note = "level lowered " + (L.Level - level).ToString("0.0") + " m to its rim (the manifest's level would run out)";
            L.Level = level;
            var q = new Queue<int>(); L.Wet[seed] = true; q.Enqueue(seed);
            while (q.Count > 0)
            {
                int i = q.Dequeue(), x = i % n, y = i / n;
                for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++)
                {
                    int xx = x + dx, yy = y + dy; if (xx < 0 || yy < 0 || xx >= n || yy >= n) continue;
                    int j = xx + n * yy; if (!L.Wet[j] && L.Ground[j] < level - 0.02f && spill[j] >= level - 0.02f) { L.Wet[j] = true; q.Enqueue(j); }
                }
            }
        }

        /// <summary>Game-free (BasinCheck): the cells of a tile whose water can run out without climbing to the level (spill under it) --
        /// water standing on a slope. Zero for a closed basin.</summary>
        internal static int OpenCells(SheetLake L)
        {
            int n = L.Grid.N, count = n * n, open = 0;
            var spill = new float[count]; for (int i = 0; i < count; i++) spill[i] = float.PositiveInfinity;
            var heapI = new List<int>(); var heapS = new List<float>();
            for (int y = 0; y < n; y++) for (int x = 0; x < n; x++)
            {
                if (x != 0 && y != 0 && x != n - 1 && y != n - 1) continue;
                int i = x + n * y; if (L.Wet[i]) continue;                    // wet at the edge: the lake goes on past it
                spill[i] = L.Ground[i]; BasinPush(heapI, heapS, i, spill[i]);
            }
            while (heapI.Count > 0)
            {
                int i; float s; BasinPop(heapI, heapS, out i, out s);
                if (s > spill[i]) continue;
                int x = i % n, y = i / n;
                for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++)
                {
                    if (dx == 0 && dy == 0) continue;
                    int xx = x + dx, yy = y + dy; if (xx < 0 || yy < 0 || xx >= n || yy >= n) continue;
                    int j = xx + n * yy; float next = L.Ground[j] > s ? L.Ground[j] : s;
                    if (next < spill[j]) { spill[j] = next; BasinPush(heapI, heapS, j, next); }
                }
            }
            for (int i = 0; i < count; i++) if (L.Wet[i] && spill[i] < L.Level - 0.05f) open++;
            return open;
        }

        // The bowl is the cells that leave over the same rim as the deepest cell. The manifest level
        // on a high lake sits above that rim, and the old test kept the slope near that level (the
        // edge past the lake) and deleted the bowl. If the rim is only the tile border, the lake
        // runs off the tile and the manifest level stays.
        static void KeepBasin(SheetLake L, bool[] onMask)
        {
            int n = L.Grid.N, count = n * n;
            var spill = new float[count];
            for (int i = 0; i < count; i++) spill[i] = float.PositiveInfinity;
            var heapI = new List<int>(); var heapS = new List<float>();
            for (int i = 0; i < count; i++)
                if (!onMask[i]) { spill[i] = L.Ground[i]; BasinPush(heapI, heapS, i, spill[i]); }
            while (heapI.Count > 0)
            {
                int i; float s; BasinPop(heapI, heapS, out i, out s);
                if (s > spill[i] + 0.05f) continue;
                int x = i % n, y = i / n;
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        if (dx == 0 && dy == 0) continue;
                        int xx = x + dx, yy = y + dy;
                        if (xx < 0 || yy < 0 || xx >= n || yy >= n) continue;
                        int j = xx + n * yy;
                        float next = L.Ground[j] > spill[i] ? L.Ground[j] : spill[i];
                        if (next < spill[j]) { spill[j] = next; BasinPush(heapI, heapS, j, next); }
                    }
            }
            float borderMin = float.PositiveInfinity;
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    if (x != 0 && y != 0 && x != n - 1 && y != n - 1) continue;
                    float gnd = L.Ground[x + n * y];
                    if (gnd < borderMin) borderMin = gnd;
                }
            int deep = -1;
            float deepG = float.PositiveInfinity;
            for (int k = 0; k < count; k++)
                if (L.Wet[k] && L.Ground[k] < deepG) { deep = k; deepG = L.Ground[k]; }
            if (deep < 0) return;
            float rim = spill[deep];
            if (float.IsPositiveInfinity(rim) || rim <= borderMin + 2f)
            {
                for (int k = 0; k < count; k++)
                    if (L.Wet[k] && spill[k] < L.Level - 4f) L.Wet[k] = false;
                return;
            }
            float line = rim < L.Level ? rim : L.Level;
            L.Level = line;
            for (int k = 0; k < count; k++)
                if (L.Wet[k] && (spill[k] < rim - 1f || spill[k] > rim + 1f || L.Ground[k] >= line + 0.3f))
                    L.Wet[k] = false;
        }

        static void BasinPush(List<int> idx, List<float> key, int i, float s)
        {
            int k = idx.Count;
            idx.Add(i); key.Add(s);
            while (k > 0)
            {
                int p = (k - 1) / 2;
                if (key[p] <= key[k]) break;
                int ti = idx[p]; idx[p] = idx[k]; idx[k] = ti;
                float ts = key[p]; key[p] = key[k]; key[k] = ts;
                k = p;
            }
        }

        static void BasinPop(List<int> idx, List<float> key, out int i, out float s)
        {
            i = idx[0]; s = key[0];
            int last = idx.Count - 1;
            idx[0] = idx[last]; key[0] = key[last];
            idx.RemoveAt(last); key.RemoveAt(last);
            int k = 0, n = idx.Count;
            while (true)
            {
                int left = k * 2 + 1, right = left + 1, best = k;
                if (left < n && key[left] < key[best]) best = left;
                if (right < n && key[right] < key[best]) best = right;
                if (best == k) break;
                int ti = idx[best]; idx[best] = idx[k]; idx[k] = ti;
                float ts = key[best]; key[best] = key[k]; key[k] = ts;
                k = best;
            }
        }
    }
}
