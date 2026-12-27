// SHEET LAKES: the planet's own lakes, and /water fill on open ground, at kilometre scale.
//
// ICE LAKES, automatically. Near the player, the planet's material map is scanned (16 km square, 32 m
// cells) for the generator's "lake" groups -- on EarthLike "Lake areas" = 82, Keen's frozen lakes.
// Each region found is solved on the planet's own surface (SurfaceLake.cs): lowest map cell, spill
// level, a 2 m shore band that catches outlets the grid misses, filled 0.3 m below where it would
// spill. Lakes that are not basins (21 of EarthLike's 84 at map resolution) are reported and left dry.
//
// One worker at a time, nothing parallel inside it. Everything measured goes to the log: sizes, levels,
// timings, the shore self-check, and the voxel control at each lake's lowest point.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Sandbox.Game.Entities;
using Sandbox.ModAPI;
using VRageMath;

namespace HopelessWater
{
    internal sealed class Site
    {
        public int Id;
        public string Kind;            // "ice lake" or "fill"
        public LakeSpec Spec;          // fills only
        public Vector3D Dir;           // planet frame, unit
        public double Extent;          // metres, from the map (ice lakes)
        public int MapCells;
        public string State = "found";
        public SheetLake Lake;
        public List<SheetMesher.Tile> Tiles;
        public readonly List<uint> Ids = new List<uint>();
        public double Exposed = double.NaN, Control = double.NaN, ShapeAtStart = double.NaN;
        public string ControlNote, Note;
        public long Ms; public int Triangles, Attempts;
        public float IceFloor = float.NaN; public int IceCells, IceWet;
        public bool IceMode; public float ExposedLowest = float.NaN, BowlSpill = float.NaN, Contained = float.NaN;
        public int OutsideWet;
        public Site CoveredBy;
        public float Requested = float.NaN;          // an ice lake a fill has replaced
        public double Distance;
        public string Material;         // its own water material (WaterSurfaces), once built
        // stage 3 (2026-10-21): a body of the planet's water manifest ("sea", "lake"), drawn by Hopeless Water
        public int Body = -2;           // -1 the sea, >= 0 the manifest's lake index; -2 not a manifest body
        public byte Liquid;             // HopelessWorlds.Liquids kind
        public bool Salt;               // the sea where the manifest says it is salt (it freezes at -1.92 C, floats ice higher)
        public double U10 = double.NaN, Fetch = double.NaN;   // the wind's waves on it (NaN: Water's own rule)
        public bool Clipped;            // its tile stops at the window's edge (rebuilt as the player moves)
        public Vector3D Window;         // where the window was centred when it was built
        public bool PreviewAttempted;
    }

    internal static partial class SheetLakes
    {
        internal static bool Auto = true;
        const double WindowCell = 32, Recentre = 4000, Forget = 30000;
        const int WindowN = 500;
        // The owner's plan (2026-10-14): fill the depression a lake sits in to a few feet under the fill
        // point -- where he stands for /water fill -- so the planet's ice stays on the bottom for players to
        // swim down to and harvest. 0.9 m = 3 ft. The same margin holds every lake under its way out.
        internal const float Margin = 0.9f;

        static readonly List<Site> _sites = new List<Site>();
        static readonly ConcurrentQueue<Action> _results = new ConcurrentQueue<Action>();
        static readonly ConcurrentQueue<BoundingBoxI> _voxelEdits = new ConcurrentQueue<BoundingBoxI>();
        static long _lastVoxelEdit;
        static int _voxelPatchBusy;
        static readonly Queue<KeyValuePair<Site, int>> _toShow = new Queue<KeyValuePair<Site, int>>();
        static readonly Queue<Site> _fills = new Queue<Site>();
        static PlanetSurface _surf;
        /// <summary>The planet whose heightmap the sheets are built from (GpuWakeDepth reads its ground from it).</summary>
        internal static PlanetSurface Surf { get { return _surf; } }
        static Vector3D _windowDir; static bool _window;
        static int _busy, _nextId = 1, _gen;
        static readonly Stopwatch _clock = Stopwatch.StartNew();
        static long _lastTick;
        static bool _toldNoLakes;
        static bool _toldOceanNeedsMoving;
        internal static string LastDiscovery = "not run yet";

        internal static List<Site>.Enumerator Sites() => _sites.GetEnumerator();
        internal static IEnumerable<Site> All { get { return _sites; } }
        /// <summary>2026-10-29 (Torch): every player's position, set each update by Plugin on a dedicated server.</summary>
        internal static readonly List<Vector3D> Players = new List<Vector3D>();
        static readonly List<Vector3D> _pdirs = new List<Vector3D>();

        // --------------------------------------------------------------- game thread

        internal static void Tick(Vector3D? player)
        {
            Action a;
            if (_results.TryDequeue(out a)) { try { a(); } catch (Exception ex) { Log.Line("sheet lakes: result handler threw: " + ex); } }
            if (player.HasValue) InstallManifestTile();
            if (!_manifestTiles.Busy) DrainVoxelEdits();

            for (int n = 0; n < 4 && _toShow.Count > 0; n++)
            {
                var job = _toShow.Dequeue();
                var s = job.Key;
                if (!_sites.Contains(s) || s.Tiles == null || _surf == null) continue;
                // The moving surface draws sheet lakes every frame; the still sheet is only its fallback.
                if (MovingSurface.Active || HopelessWorlds.Net.Dedicated) continue;   // (a server draws nothing)
                var t = s.Tiles[job.Value];
                var world = t.Frame; world.Translation = world.Translation + _surf.Centre;
                string name = Brand.ModelPrefix + "sheet" + s.Id + "/g" + _gen + "/t" + job.Value + "/" + Guid.NewGuid().ToString("N").Substring(0, 6);
                uint id = RenderBridge.Show(name, t.Mesh, s.Material ?? Brand.WaterMaterial, world);
                if (id != uint.MaxValue) s.Ids.Add(id);
            }

            if (!player.HasValue || !(RenderBridge.Ready || HopelessWorlds.Net.Dedicated)) return;
            if (_clock.ElapsedMilliseconds - _lastTick < 1000)
            {
                if (_drawsSub != null && ManifestOn) StartNextBody();
                return;
            }
            _lastTick = _clock.ElapsedMilliseconds;
            var planet = MyGamePruningStructure.GetClosestPlanet(player.Value);
            if (planet == null || !planet.InScene || planet.Closed || planet.MarkedForClose) return;
            OceanConfig.AdoptWorkshopRadii();
            // The same planet OBJECT, not the same id: reloading a save gives the planet the same EntityId
            // but a new provider, and the old one's material map is gone. Multiplayer MyVoxelReplicable.OnLoad
            // also swaps planet.Storage / Provider.Shape on the same MyPlanet instance.
            if (_surf == null || !_surf.Matches(planet))
            {
                Clear("moved to another planet");
                _surf = PlanetSurface.For(planet);
                if (_surf == null) return;
                _surf.SubscribeRangeChanged(OnStorageRangeChanged);
                ShoreEditStore.Load(_surf.PlanetId);
                Log.Line("sheet lakes: planet " + _surf.Name + " radius " + _surf.Radius.ToString("0") + " m; lake groups in its generator: " + _surf.LakeGroups + "; material map " + (_surf.HasMap ? "loaded" : "MISSING"));
                _toldNoLakes = false;
            }
            Vector3D pdir = Vector3D.Normalize(player.Value - _surf.Centre);
            // 2026-10-29 (Torch): a server works round every player on this planet (Players, set by Plugin), a player's plugin round himself
            _pdirs.Clear(); _pdirs.Add(pdir);
            if (HopelessWorlds.Net.Dedicated) foreach (var p in Players) { var d = p - _surf.Centre; if (d.Length() < _surf.Radius * 1.5) { var u = Vector3D.Normalize(d); if (Vector3D.Dot(u, pdir) < 0.9999999) _pdirs.Add(u); } }
            foreach (var s in _sites) { double best = double.MaxValue; foreach (var u in _pdirs) best = Math.Min(best, Math.Acos(Math.Min(1, Vector3D.Dot(s.Dir, u))) * _surf.Radius); s.Distance = best; }

            // 2026-10-26: the bodies' ice on Hopeless Volumetrics' air (SeaIce.Live), once a second
            try { SeaIce.Live(_sites, player.Value); } catch (Exception ex) { Log.Line("sea ice: the live step threw -- " + ex.Message); }
            // stage 3: a planet with a water manifest gets the manifest's bodies (SheetLakes.Manifest.cs), not the painted-ice search
            if (ManifestTick(pdir)) return;

            double oceanRatio;
            if (OceanConfig.Ratios.TryGetValue(_surf.PlanetId, out oceanRatio))
            {
                if (!MovingSurface.Tiles)
                {
                    if (!_toldOceanNeedsMoving) { _toldOceanNeedsMoving = true; Log.Line("planet water: waiting for moving surface renderer"); }
                    return;
                }
                _toldOceanNeedsMoving = false;
                // A single bounded tile represents the current part of a planet-wide water level.
                // Keep the previous tile until the replacement is ready, then swap atomically.
                var current = _sites.FirstOrDefault(x => x.Kind == "ocean" && x.State == "built" && x.Note != "provisional");
                double oceanMoved = current == null ? double.MaxValue : Math.Acos(Math.Min(1, Vector3D.Dot(current.Dir, pdir))) * _surf.Radius;
                if (!_manifestTiles.Busy && _busy == 0 && oceanMoved > 2000) StartOcean(pdir, oceanRatio);
                return;
            }

            // Far lakes off screen.
            foreach (var s in _sites.Where(x => x.Distance > Forget && x.Ids.Count > 0).ToList()) { Hide(s); _sites.Remove(s); }

            if (_busy != 0) return;
            if (_fills.Count > 0) { StartSolve(_fills.Dequeue()); return; }
            if (!Auto) return;
            if (_surf.LakeValues.Length == 0 || !_surf.HasMap)
            {
                if (!_toldNoLakes) { _toldNoLakes = true; Log.Line("sheet lakes: " + _surf.Name + " defines no lake areas -- no automatic lakes here"); }
                return;
            }
            double moved = _window ? Math.Acos(Math.Min(1, Vector3D.Dot(_windowDir, pdir))) * _surf.Radius : double.MaxValue;
            if (moved > Recentre) { StartDiscovery(pdir); return; }
            var next = _sites.Where(s => s.State == "found" && s.Kind == "ice lake").OrderBy(s => s.Distance).FirstOrDefault();
            if (next != null) StartSolve(next);
        }

        internal static string RequestFill(LakeSpec spec, bool remember)
        {
            var planet = MyGamePruningStructure.GetClosestPlanet(spec.Seed);
            if (planet == null || planet.EntityId != spec.PlanetId) return "that planet is not here";
            if (OceanConfig.Ratios.ContainsKey(spec.PlanetId)) return "planetary water is active here; use /water ocean off before filling a separate surface basin";
            if (_surf == null || !_surf.Matches(planet))
            {
                Clear("fill on another planet");
                _surf = PlanetSurface.For(planet);
                if (_surf != null)
                {
                    _surf.SubscribeRangeChanged(OnStorageRangeChanged);
                    ShoreEditStore.Load(_surf.PlanetId);
                }
            }
            if (_surf == null) return "the planet's surface is not available";
            var s = new Site { Id = _nextId++, Kind = "fill", Spec = spec, Dir = Vector3D.Normalize(spec.Seed - _surf.Centre) };
            _sites.Add(s);
            _fills.Enqueue(s);
            if (remember) Lakes.Remember(spec);
            return null;
        }

        static void StartOcean(Vector3D dir, double ratio)
        {
            Site pending = null;
            bool hasOcean = false;
            for (int i = _sites.Count - 1; i >= 0; i--)
            {
                var site = _sites[i];
                if (site.Kind != "ocean") continue;
                if (site.State == "solving") return;
                if (site.State == "built") hasOcean = true;
                else if (site.State == "found") pending = site;
                else if (site.State == "failed") _sites.RemoveAt(i);
            }
            if (pending == null)
            {
                pending = new Site { Id = _nextId++, Kind = "ocean", Clipped = true, PreviewAttempted = hasOcean };
                _sites.Add(pending);
            }
            pending.Dir = pending.Window = dir;
            StartBodyBuild(pending, _surf.Planet.MinimumRadius * ratio);
        }

        // Queue the swimmer preview during BeforeStartComponents so it can bake during loading.
        internal static void PrimeSavedOcean(Vector3D player)
        {
            var planet=MyGamePruningStructure.GetClosestPlanet(player);
            if(planet==null)return;
            double ratio;
            if(!OceanConfig.Ratios.TryGetValue(planet.EntityId,out ratio))return;
            if(_surf==null || !_surf.Matches(planet))
            {
                Clear("loading saved planet water");
                _surf=PlanetSurface.For(planet);
                if (_surf != null)
                {
                    _surf.SubscribeRangeChanged(OnStorageRangeChanged);
                    ShoreEditStore.Load(_surf.PlanetId);
                }
            }
            if(_surf==null)return;
            var dir=Vector3D.Normalize(player-_surf.Centre);
            if (ManifestOn)
            {
                bool building;
                HopelessWorlds.Manifest m = null;
                try { m = HopelessWorlds.ManifestSource.Read(planet, out building); }
                catch { }
                double shift = m != null && !double.IsNaN(m.SeaRadius)
                    ? planet.MinimumRadius * ratio - m.SeaRadius * HopelessWorlds.ManifestSource.Scale(m, planet.MinimumRadius)
                    : 0.0;
                if (ShouldSkipPrimeSavedOcean(ManifestOn, m, dir, shift))
                {
                    Log.Line("planet water: " + _surf.Name + " manifest has no sea here; skipping saved ocean ratio priming");
                    return;
                }
                // Its provisional manifest tile is built with the saved-voxel overlay on the worker.
                if (m != null && m.LakeOwner != null) return;
            }
            if (!_manifestTiles.Busy && _busy == 0) StartOcean(dir, ratio);
        }


        // Pure fixed-level sea builder; the caller supplies procedural or voxel-corrected heights.
        // When openSeaSeed is provided (manifest custom /water ocean), KeepOpenCustomSea drops landlocked inland hollows
        // that the open sea cannot reach (e.g. deep highland lake craters dipping below a raised sea level).
        internal static SheetLake BuildOceanTile(TangentGrid g, Func<Vector3D, double> originalHeight, double levelRadius,
            Func<int, int, bool> edited = null, Func<bool> current = null,
            Func<Vector3D, bool> openSeaSeed = null, Func<Vector3D, bool> borderExclude = null)
        {
            int n = g.N;
            int sub = Math.Max(1, (int)Math.Round(g.Cell / 2));
            var L = new SheetLake { Grid = g, Level = (float)(levelRadius - g.R0),
                Ground = new float[n * n], Wet = new bool[n * n], Ring = new bool[n * n],
                Band = new bool[n * n], Cross = new bool[n * n], FineTuck = new HashSet<long>(), ShorePad = 2, Sub = sub };
            float[] fineH = sub >= 2 && sub <= GpuData.MaxFineSub ? new float[sub * sub] : null;
            for (int y = 0; y < n; y++) for (int x = 0; x < n; x++)
            {
                if (x == 0) CheckBuild(current);
                int i = x + n * y;
                double radius = originalHeight(g.Dir(x + .5, y + .5));
                float ground = (float)(radius - g.R0);
                L.Ground[i] = ground;
                if (radius < levelRadius) { L.Wet[i] = true; L.WetCells++; L.MaxDepth = Math.Max(L.MaxDepth, L.Level - ground); }
            }
            bool[] droppedInland = openSeaSeed != null && L.WetCells > 0
                ? KeepOpenCustomSea(L, openSeaSeed, borderExclude, originalHeight, levelRadius, edited, current)
                : null;
            foreach (int candidate in FineCandidates(L, false, edited))
            {
                CheckBuild(current);
                int i = candidate >> 2, cls = candidate & 3;
                if (droppedInland != null && droppedInland[i]) continue;
                if (cls == 3 && L.FineBlocks >= GpuData.MaxFineBlocks) break;
                int x = i % n, y = i / n;
                bool editedCell = edited != null && edited(x, y);
                bool boundary = cls == 1 || (L.Wet[i] && editedCell);
                bool anyHit = false, under = false, over = false, tuckHit = false;
                for (int fy = 0; fy < sub; fy++) for (int fx = 0; fx < sub; fx++)
                {
                    double u = x + (fx + .5) / sub, v = y + (fy + .5) / sub;
                    double h = originalHeight(g.Dir(u, v));
                    if (fineH != null) fineH[fx + sub * fy] = (float)(h - levelRadius);
                    if (h < levelRadius)
                    {
                        long fk = (long)(x * sub + fx) + (long)n * sub * (y * sub + fy);
                        L.FineWet.Add(fk);
                        anyHit = true; under = true;
                    }
                    else
                    {
                        over = true;
                        if (h < levelRadius + 1.5)
                        {
                            long fk = (long)(x * sub + fx) + (long)n * sub * (y * sub + fy);
                            L.FineTuck.Add(fk);
                            anyHit = true; tuckHit = true;
                        }
                    }
                }
                if (boundary || anyHit)
                    L.Band[i] = true;
                bool cross = !L.Wet[i] && ((under || tuckHit) && over
                    || (editedCell && under && KeepSubmergedFine(L, x, y, cls)));
                if (cross) L.Cross[i] = true;
                bool emitFine = L.Wet[i] || cross || (!under && over);
                if (fineH != null && (boundary || anyHit) && emitFine) AddFineBlock(L, i, fineH);
            }
            return L;
        }

        static void StartDiscovery(Vector3D pdir)
        {
            var surf = _surf; int gen = _gen;
            var pin = surf.Pin();
            if (!pin.Valid) return;
            Interlocked.Exchange(ref _busy, 1);
            _window = true; _windowDir = pdir;
            Task.Run(() =>
            {
                var sw = Stopwatch.StartNew();
                List<Site> found = null; string err = null;
                try { using (pin) found = Discover(surf, pdir); }
                catch (Exception ex) { err = ex.ToString(); }
                long ms = sw.ElapsedMilliseconds;
                _results.Enqueue(() =>
                {
                    Interlocked.Exchange(ref _busy, 0);
                    if (gen != _gen) return;
                    if (err != null) { LastDiscovery = "FAILED: " + err; Log.Line("sheet lakes: discovery failed -- " + err); return; }
                    int added = 0;
                    foreach (var c in found)
                    {
                        bool known = _sites.Any(s => s.Kind == "ice lake" && Math.Acos(Math.Min(1, Vector3D.Dot(s.Dir, c.Dir))) * surf.Radius < Math.Max(300, 0.25 * c.Extent));
                        if (known) continue;
                        c.Id = _nextId++; _sites.Add(c); added++;
                        Log.Line("sheet lakes: ice lake " + c.Id + " found -- " + c.MapCells + " map cells, about " + (c.Extent / 1000).ToString("0.00") + " km across");
                    }
                    LastDiscovery = found.Count + " lake area(s) in the 16 km around you (" + added + " new), scanned in " + ms + " ms";
                    Log.Line("sheet lakes: " + LastDiscovery);
                    if (added > 0) Log.Line("found " + added + " ice lake(s) nearby -- filling them");
                });
            });
        }

        /// <summary>Worker: lake-valued map cells in a 16 km square around the player, as connected regions.
        /// Regions touching the square's edge are left for when the player is nearer.</summary>
        static List<Site> Discover(PlanetSurface surf, Vector3D pdir)
        {
            var grid = new TangentGrid(pdir, surf.Radius, WindowCell, WindowN);
            int n = WindowN;
            var lake = new bool[n * n];
            for (int y = 0; y < n; y++) for (int x = 0; x < n; x++) lake[x + n * y] = surf.IsLake(surf.MapValue(grid.Dir(x + 0.5, y + 0.5)));
            var seen = new bool[n * n]; var list = new List<Site>(); var q = new Queue<int>();
            for (int i = 0; i < lake.Length; i++)
            {
                if (!lake[i] || seen[i]) continue;
                seen[i] = true; q.Enqueue(i);
                int count = 0, x0 = n, y0 = n, x1 = 0, y1 = 0; bool edge = false; Vector3D sum = Vector3D.Zero;
                while (q.Count > 0)
                {
                    int j = q.Dequeue(); int x = j % n, y = j / n; count++;
                    sum += grid.Dir(x + 0.5, y + 0.5);
                    x0 = Math.Min(x0, x); y0 = Math.Min(y0, y); x1 = Math.Max(x1, x); y1 = Math.Max(y1, y);
                    if (x == 0 || y == 0 || x == n - 1 || y == n - 1) edge = true;
                    for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++)
                    {
                        int nx = x + dx, ny = y + dy;
                        if (nx < 0 || ny < 0 || nx >= n || ny >= n) continue;
                        int k = nx + n * ny;
                        if (lake[k] && !seen[k]) { seen[k] = true; q.Enqueue(k); }
                    }
                }
                if (edge || count < 2) continue;
                list.Add(new Site { Kind = "ice lake", Dir = Vector3D.Normalize(sum), MapCells = count, Extent = (Math.Max(x1 - x0, y1 - y0) + 1) * WindowCell });
            }
            return list;
        }

        static void StartSolve(Site s)
        {
            var surf = _surf; int gen = _gen;
            var pin = surf.Pin();
            if (!pin.Valid) return;
            s.State = "solving";
            Interlocked.Exchange(ref _busy, 1);
            Task.Run(() =>
            {
                var sw = Stopwatch.StartNew();
                string err = null;
                try { using (pin) { Solve(s, surf); if (s.Lake != null && s.Lake.Error == null) s.Lake.PrepareGpuAndShore(); } }
                catch (Exception ex) { err = ex.ToString(); }
                s.Ms = sw.ElapsedMilliseconds;
                _results.Enqueue(() =>
                {
                    Interlocked.Exchange(ref _busy, 0);
                    if (gen != _gen || !_sites.Contains(s)) return;
                    if (err != null) { s.State = "failed"; s.Note = err; Report(s.Kind + " " + s.Id + ": FAILED -- " + err); return; }
                    if (s.Lake == null || s.Lake.Error != null)
                    {
                        s.State = s.Kind == "ice lake" ? "not a basin" : "failed";
                        Report(s.Kind + " " + s.Id + ": left dry -- " + (s.Lake != null ? s.Lake.Error : s.Note) + Where(s) + " (" + s.Ms + " ms)");
                        return;
                    }
                    s.State = "built";
                    ShoreEditStore.Replay(_surf.PlanetId, _voxelEdits);
                    Report(Describe(s));
                    // One basin, one surface: a fill replaces the ice lake it shares a basin with (the
                    // player's level is the one asked for), and an ice lake solved after a fill stays hidden.
                    if (s.Kind == "fill")
                        foreach (var o in _sites.Where(x => x.Kind == "ice lake" && x.State == "built" && SameBasin(s, x)).ToList()) Cover(o, s);
                    else
                    {
                        var f = _sites.FirstOrDefault(x => x.Kind == "fill" && x.State == "built" && SameBasin(x, s));
                        if (f != null) { Cover(s, f); return; }
                    }
                    RegisterSurface(s);
                    for (int i = 0; i < s.Tiles.Count; i++) _toShow.Enqueue(new KeyValuePair<Site, int>(s, i));
                });
            });
        }

        static string Where(Site s)
        {
            return "; at " + (s.Distance / 1000).ToString("0.0") + " km" + (s.Lake != null ? (", lowest ground R" + Signed(s.Lake.Ground[s.Lake.Start]) + ", way out at R" + Signed(s.Lake.CoarseSpill)) : "");
        }

        static string Signed(double v) { return v.ToString("+0.00;-0.00"); }

        /// <summary>Worker: solve one site on the surface, mesh it, measure it.</summary>
        static void Solve(Site s, PlanetSurface surf)
        {
            SolveOn(s, surf.Radius, d => surf.Height(d), d => surf.IsLake(surf.MapValue(d)));
            if (s.Lake == null || s.Lake.Error != null) return;
            var lake = s.Lake;
            // The control: real voxels at the lake's lowest point against the surface function.
            try
            {
                int sx = lake.Start % lake.Grid.N, sy = lake.Start / lake.Grid.N;
                var d0 = lake.Grid.Dir(sx + 0.5, sy + 0.5);
                s.ShapeAtStart = surf.Height(d0);
                string note;
                s.Control = surf.VoxelGround(d0, out note) - s.ShapeAtStart;
                s.ControlNote = note;
            }
            catch (Exception ex) { s.ControlNote = "voxel read failed: " + ex.Message; }
        }

        /// <summary>The solve itself, on any surface: height(dir) = surface radius, isLake(dir) = the
        /// planet marks a lake there. Game-free, so the offline lab runs THIS code on EarthLike's maps.</summary>
        internal static void SolveOn(Site s, double radius, Func<Vector3D, double> height, Func<Vector3D, bool> isLake)
        {
            // Search sizes. Ice lakes: the map extent plus a margin for the rim; fills: growing squares.
            // A lake the planet marks (or a fill started on one) starts from the lowest ice in that marked
            // area; anywhere else, from the fill point. A fill rises to the level it asks for (0.9 m under
            // the filler's feet by default); an ice lake nobody filled rises to the ice's own banks. Neither
            // goes above Margin under the way out.
            s.IceMode = s.Kind == "ice lake" || isLake(s.Dir);
            var sizes = new List<double>();
            if (s.Kind == "ice lake") { double m = Math.Max(400, 0.5 * s.Extent); sizes.Add(s.Extent + 2 * m); sizes.Add(s.Extent + 4 * m); }
            else if (s.IceMode) { sizes.Add(4096); sizes.Add(12000); }
            else { sizes.Add(1024); sizes.Add(4096); sizes.Add(12000); }
            Vector3D centre = s.Dir;
            foreach (double size in sizes)
            {
                s.Attempts++;
                double cell = Math.Max(4, Math.Round(size / 400));
                int n = (int)Math.Ceiling(size / cell);
                var grid = new TangentGrid(centre, radius, cell, n);
                var ground = new float[n * n];
                var marked = new bool[n * n];
                for (int y = 0; y < n; y++) for (int x = 0; x < n; x++)
                {
                    var d = grid.Dir(x + 0.5, y + 0.5);
                    ground[x + n * y] = (float)(height(d) - radius);
                    marked[x + n * y] = isLake(d);
                }
                var uv = grid.UV(s.Dir);
                int here = Math.Max(0, Math.Min(n - 1, (int)uv.X)) + n * Math.Max(0, Math.Min(n - 1, (int)uv.Y));
                int seed = here;
                bool[] area = null;
                if (s.IceMode)
                {
                    // The marked region this lake is: the one at the site (the nearest marked cell to it).
                    int best = -1; double bd = double.MaxValue;
                    for (int i = 0; i < marked.Length; i++) if (marked[i]) { double dx = i % n - uv.X, dy = i / n - uv.Y, dd = dx * dx + dy * dy; if (dd < bd) { bd = dd; best = i; } }
                    area = SheetSolver.Region(n, marked, best);
                    float lowH = float.PositiveInfinity;
                    for (int i = 0; i < area.Length; i++) if (area[i] && ground[i] < lowH) { lowH = ground[i]; seed = i; }
                    s.IceFloor = lowH;
                }
                float requested = float.NaN;
                if (s.Spec != null && !float.IsNaN(s.Spec.Rise))
                    requested = (float)(height(s.Dir) - radius) + s.Spec.Rise;
                s.Requested = requested;
                int sub = Math.Max(1, Math.Min(10, (int)Math.Round(cell / 2)));
                Func<double, double, float> fine = (u, v) => (float)(height(grid.Dir(u, v)) - radius);
                if (s.Kind == "ice lake" && area != null)
                {
                    var bowl = SheetSolver.Solve(grid, ground, seed, Margin, float.NaN, null, 1);
                    s.BowlSpill = bowl.CoarseSpill;
                    float ceiling = float.IsPositiveInfinity(bowl.CoarseSpill) ? float.NaN : bowl.CoarseSpill - Margin;
                    int start = SheetSolver.Descend(n, ground, seed);
                    if (!float.IsNaN(ceiling))
                    {
                        int aw, ow;
                        s.Contained = SheetSolver.ContainedLevel(grid, ground, start, area, 0.005f, ceiling, out aw, out ow);
                        requested = s.Contained;
                    }
                }
                var L = SheetSolver.Solve(grid, ground, seed, Margin, requested, fine, sub);
                s.Lake = L;
                s.IceCells = 0; s.IceWet = 0; s.OutsideWet = 0;
                // Ice under water: the lake's own marked area, or (a fill off the ice) any marked cell.
                var ice = area ?? marked;
                if (L.Wet != null) for (int i = 0; i < L.Wet.Length; i++) if (L.Wet[i]) { if (ice[i]) s.IceWet++; else s.OutsideWet++; }
                for (int i = 0; i < ice.Length; i++) if (ice[i]) s.IceCells++;
                bool regionCut = false;
                if (area != null) for (int i = 0; i < n && !regionCut; i++) regionCut = area[i] || area[i + n * (n - 1)] || area[n * i] || area[n * i + n - 1];
                // A fill that did not reach the level it asked for -- held under it, or left dry -- may only
                // have met the edge of this search (the way out of a 1 km square is not the way out of the
                // basin; measured: on a valley side the 1 km square drained "0.51 m above the lowest ground"
                // straight downhill to its own edge): look wider before accepting it.
                bool heldShort = !float.IsNaN(requested) && (L.Error != null || L.Level < requested - 0.01f);
                if ((L.Error == null || !L.RimAtEdge) && !regionCut && !heldShort) break;
            }
            var lake = s.Lake;
            if (lake.Error != null) return;
            float lowest;
            // Fill and painted-ice lakes use the same bounded 2 m shore atlas as manifest bodies.
            lake.Sub = Math.Max(2, Math.Min(GpuData.MaxFineSub, lake.Sub));
            int nFine = lake.Grid.N, subFine = lake.Sub;
            var samples = new float[subFine * subFine];
            foreach (int candidate in FineCandidates(lake, false))
            {
                int i = candidate >> 2;
                if (lake.FineBlocks >= GpuData.MaxFineBlocks) break;
                int x = i % nFine, y = i / nFine;
                for (int fy = 0; fy < subFine; fy++)
                    for (int fx = 0; fx < subFine; fx++)
                        samples[fx + subFine * fy] = (float)(height(lake.Grid.Dir(x + (fx + .5) / subFine, y + (fy + .5) / subFine)) - lake.Grid.R0 - lake.Level);
                AddFineBlock(lake, i, samples);
            }
            s.Exposed = SheetSolver.Exposed(lake, (u, v) => (float)(height(lake.Grid.Dir(u, v)) - radius), 1.0, out lowest);
            s.ExposedLowest = float.IsPositiveInfinity(lowest) ? float.NaN : lake.Level - lowest;
            int tileCells = Math.Max(1, 240 / lake.Sub);
            s.Tiles = SheetMesher.Build(lake, tileCells, 16.0);
            s.Triangles = s.Tiles.Sum(t => t.Mesh.Indices.Count / 3);
        }

        internal static string Describe(Site s)
        {
            var L = s.Lake;
            double area = (L.WetCells) * L.Grid.Cell * L.Grid.Cell;
            return s.Kind + " " + s.Id + ": filled -- level R" + Signed(L.Level) + ", " + L.MaxDepth.ToString("0.0") + " m deep at most"
                 + (!s.IceMode && s.IceCells > 0 ? " (" + s.IceWet + " of the " + s.IceCells + " ice cells in the search under water)" : "")
                 + (s.IceMode ? " (ice: lowest R" + Signed(s.IceFloor) + ", " + (L.Level - s.IceFloor).ToString("0.0") + " m under the surface; " + s.IceWet + " of " + s.IceCells + " ice cells under water, " + s.OutsideWet + " cells beyond the ice"
                     + (s.Kind == "ice lake" ? "; filled to the ice's banks -- /water fill on the rim raises it" : "") + ")" : "")
                 + (s.Kind == "fill" && s.Spec != null ? " (asked for R" + Signed(s.Requested) + (L.Level < s.Requested - 0.01f ? ", held lower by the way out" : "") + ")" : "") + ", about "
                 + (area / 1e6).ToString("0.000") + " km2; held below the way out at R" + Signed(L.Spill)
                 + (L.Bisections > 0 ? " (the grid's answer R" + Signed(L.CoarseSpill) + " leaked at 2 m detail; " + L.Bisections + " bisections)" : "")
                 + "; " + (L.Spill - L.Level).ToString("0.00") + " m under the way out"
                 + "; shore check: " + s.Exposed.ToString("0") + " m of edge over lower ground" + (double.IsNaN(s.ExposedLowest) ? "" : " (at most " + s.ExposedLowest.ToString("0.000") + " m under the water)")
                 + "; voxel control at the lowest point: " + (double.IsNaN(s.Control) ? (s.ControlNote ?? "n/a") : (Signed(s.Control) + " m (voxels minus surface function)"))
                 + "; grid " + L.Grid.N + " x " + L.Grid.Cell.ToString("0") + " m, shore at " + (L.Grid.Cell / L.Sub).ToString("0.0") + " m, " + L.FineSamples + " fine samples"
                 + "; " + s.Tiles.Count + " tiles, " + s.Triangles + " triangles; " + s.Ms + " ms" + Where(s);
        }

        /// <summary>True if either lake's lowest point lies under the other's water.</summary>
        static bool SameBasin(Site a, Site b)
        {
            return Under(a.Lake, b.Lake) || Under(b.Lake, a.Lake);
        }

        static bool Under(SheetLake low, SheetLake water)
        {
            if (low == null || water == null || water.Wet == null) return false;
            int s0 = low.Start;
            var d = low.Grid.Dir(s0 % low.Grid.N + 0.5, s0 / low.Grid.N + 0.5);
            var uv = water.Grid.UV(d * water.Grid.R0);
            int x = (int)Math.Floor(uv.X), y = (int)Math.Floor(uv.Y);
            return x >= 0 && y >= 0 && x < water.Grid.N && y < water.Grid.N && water.Wet[x + water.Grid.N * y];
        }

        static void Cover(Site ice, Site fill)
        {
            Hide(ice); ice.State = "under fill " + fill.Id; ice.CoveredBy = fill;
            Log.Line("sheet lakes: ice lake " + ice.Id + " (R" + Signed(ice.Lake.Level) + ") replaced by fill " + fill.Id + " (R" + Signed(fill.Lake.Level) + ") -- same basin");
        }

        static void Report(string line) { Log.Line("sheet lakes: " + line); Plugin.Say(line.Length > 240 ? line.Substring(0, 240) + "... (full line in the log)" : line); }

        static void Hide(Site s) { foreach (var id in s.Ids) RenderBridge.Hide(id); s.Ids.Clear(); WaterSurfaces.Forget(s.Id.ToString()); }

        // The calm of a lake: amplitude scale for the wave table (WaveModel / Waves.hlsli). At 0.35 the
        // longest wave (23 m) stands 6 cm high and the shortest ripples (1 m) 3 mm -- a lake on a light
        // breeze, not a sea.
        internal const double LakeAmplitude = 0.35;

        /// <summary>Give a built lake its water-shader frame: origin on the still level at the grid's centre,
        /// the grid's own up and east, the planet's gravity there, and a wind direction of its own.</summary>
        static void RegisterSurface(Site s)
        {
            if (_surf == null || s.Lake == null) return;
            // The water shader is parked (0.4.0): without it the lake keeps Brand.WaterMaterial, the glass
            // look. A per-lake material holds the SHADER's numbers, which the glass shader would misread.
            if (!ShaderBridge.InUse) return;
            var g = s.Lake.Grid;
            Vector3D origin = _surf.Centre + g.Up * (g.R0 + s.Lake.Level);
            double gravity = 9.81;
            try { gravity = Sandbox.Game.GameSystems.MyGravityProviderSystem.CalculateNaturalGravityInPoint(origin).Length(); } catch { }
            if (!(gravity > 0.1)) gravity = 9.81;
            // The wind where the lake is: a smooth field, so the same lake keeps its wind (WaveModel.WindFor).
            double wind = WaveModel.WindFor(g.Up, _surf.Radius);
            var surface = WaterSurfaces.Register(s.Id.ToString(), origin, g.Up, g.E1, LakeAmplitude, gravity, wind);
            s.Material = surface.Material;
            Log.Line("sheet lakes: " + s.Kind + " " + s.Id + " drawn with the water shader as '" + s.Material + "' -- centre " + origin.X.ToString("0.0") + ", " + origin.Y.ToString("0.0") + ", " + origin.Z.ToString("0.0") + "; gravity " + gravity.ToString("0.00")
                     + " m/s2, wind " + (wind * 180 / Math.PI).ToString("0") + " deg, swell up to " + WaveModel.MaxSwell(LakeAmplitude).ToString("0.000") + " m");
        }

        static void OnStorageRangeChanged(Vector3I min, Vector3I max, VRage.Voxels.MyStorageDataTypeFlags what)
        {
            if ((what & VRage.Voxels.MyStorageDataTypeFlags.Content) == 0 || GamePlanet.AnyWriting) return;
            // The storage callback can arrive on a worker. Only enqueue coordinates here.
            for (int z = min.Z; z <= max.Z; z += 32)
                for (int y = min.Y; y <= max.Y; y += 32)
                    for (int x = min.X; x <= max.X; x += 32)
                        _voxelEdits.Enqueue(new BoundingBoxI(new Vector3I(x, y, z),
                            new Vector3I(Math.Min(x + 31, max.X), Math.Min(y + 31, max.Y), Math.Min(z + 31, max.Z))));
            Interlocked.Exchange(ref _lastVoxelEdit, _clock.ElapsedMilliseconds);
        }

        static void DrainVoxelEdits()
        {
            if (_surf == null || _voxelEdits.IsEmpty || _voxelPatchBusy != 0
                || _clock.ElapsedMilliseconds - Interlocked.Read(ref _lastVoxelEdit) < 200) return;
            var surf = _surf;
            var pin = surf.Pin();
            if (!pin.Valid) return;
            BoundingBoxI box;
            if (!_voxelEdits.TryDequeue(out box)) { pin.Dispose(); return; }
            var targets = _sites.Where(s => s.State == "built" && s.Lake != null).ToArray();
            int gen = _gen;
            Interlocked.Exchange(ref _voxelPatchBusy, 1);
            Vector3D corner = surf.Planet.PositionLeftBottomCorner;
            Task.Run(() =>
            {
                var patches = new List<KeyValuePair<Site, VoxelShorePatch.PatchResult>>();
                string error = null;
                try
                {
                    using (pin)
                    {
                        byte[] voxels; Vector3I origin, size;
                        var expanded = new BoundingBoxI(box.Min - new Vector3I(13), box.Max + new Vector3I(13));
                        if (surf.ReadVoxelBox(expanded, out voxels, out origin, out size))
                        {
                            Vector3D low = corner + (Vector3D)box.Min, high = corner + (Vector3D)box.Max;
                            foreach (var site in targets)
                            {
                                var lake = site.Lake;
                                var grid = lake.Grid;
                                int x0 = grid.N, y0 = grid.N, x1 = -1, y1 = -1;
                                for (int z = 0; z < 2; z++) for (int y = 0; y < 2; y++) for (int x = 0; x < 2; x++)
                                {
                                    var p = new Vector3D(x == 0 ? low.X : high.X, y == 0 ? low.Y : high.Y, z == 0 ? low.Z : high.Z);
                                    var uv = grid.UV(p - surf.Centre);
                                    x0 = Math.Min(x0, (int)Math.Floor(uv.X) - 1);
                                    x1 = Math.Max(x1, (int)Math.Floor(uv.X) + 1);
                                    y0 = Math.Min(y0, (int)Math.Floor(uv.Y) - 1);
                                    y1 = Math.Max(y1, (int)Math.Floor(uv.Y) + 1);
                                }
                                if (x1 < 0 || y1 < 0 || x0 >= grid.N || y0 >= grid.N) continue;
                                int sub = Math.Max(1, lake.Sub);
                                VoxelShorePatch.PatchResult patch;
                                if (VoxelShorePatch.ApplyVoxelHeights(lake, x0, x1, y0, y1, (fx, fy) =>
                                {
                                    var dir = grid.Dir((fx + .5) / sub, (fy + .5) / sub);
                                    double radius;
                                    return VoxelShorePatch.SampleColumnNearLevel(origin, size, corner, voxels,
                                        surf.Centre, dir, grid.R0 + lake.Level, out radius)
                                        ? (float)(radius - grid.R0 - lake.Level) : float.NaN;
                                }, out patch))
                                    patches.Add(new KeyValuePair<Site, VoxelShorePatch.PatchResult>(site, patch));
                            }
                        }
                    }
                }
                catch (Exception ex) { error = ex.ToString(); }
                _results.Enqueue(() =>
                {
                    Interlocked.Exchange(ref _voxelPatchBusy, 0);
                    if (gen != _gen || !ReferenceEquals(surf, _surf)) return;
                    if (error != null) { Log.Line("shore patch: " + error); return; }
                    int changed = 0;
                    foreach (var entry in patches)
                    {
                        if (!_sites.Contains(entry.Key) || !ReferenceEquals(entry.Key.Lake, entry.Value.Source)) continue;
                        VoxelShorePatch.ApplyResultOnGameThread(entry.Key.Lake, entry.Value);
                        changed += entry.Value.ChangedCount;
                    }
                    if (changed > 0) { ShoreEditStore.Record(surf.PlanetId, box); WaterBody.Refresh(); }
                });
            });
        }

        internal static void Clear(string why)
        {
            if (_surf != null) _surf.UnsubscribeRangeChanged(OnStorageRangeChanged);
            _surf = null;
            _basinLevel = new Dictionary<long, double>();
            BoundingBoxI discarded;
            while (_voxelEdits.TryDequeue(out discarded)) { }
            if (_sites.Count > 0) Log.Line("sheet lakes: cleared (" + why + ")");
            foreach (var s in _sites) Hide(s);
            _sites.Clear(); _toShow.Clear(); _fills.Clear();
            _window = false; _gen++;
            ForgetBodies(false);
            // _busy is NOT reset here: a worker may still be running, and its result handler clears the
            // flag (and drops the result, because the generation moved on). Two workers at once is what
            // this flag exists to prevent.
        }

        /// <summary>The world is going away: forget the planet too, so the next world reads its own.</summary>
        internal static void SessionEnding()
        {
            Clear("session unloading");
            if (!_manifestTiles.Stop()) Log.Line("manifest tile worker: waiting for pinned storage read to unwind after unload");
            ManifestOn = true;
            _toldNoLakes = false; _toldOceanNeedsMoving = false;
            ForgetBodies(true);
        }

        internal static bool RemoveLastFill()
        {
            var s = _sites.LastOrDefault(x => x.Kind == "fill");
            if (s == null) return false;
            Hide(s); _sites.Remove(s); if (s.Spec != null) Lakes.ForgetSpec(s.Spec);
            // The ice lakes it replaced come back at their own banks.
            foreach (var o in _sites.Where(x => x.CoveredBy == s)) { o.CoveredBy = null; o.State = "found"; o.Lake = null; }
            return true;
        }

        /// <summary>Depth below a sheet lake's surface at a world point, NaN if not over a wet cell.</summary>
        internal static double DepthAt(Vector3D w, out Site at)
        {
            at = null;
            if (_surf == null) return double.NaN;
            Vector3D rel = w - _surf.Centre;
            foreach (var s in _sites)
            {
                if (s.State != "built") continue;
                var L = s.Lake; var uv = L.Grid.UV(rel);
                int x = (int)Math.Floor(uv.X), y = (int)Math.Floor(uv.Y);
                if (x < 0 || y < 0 || x >= L.Grid.N || y >= L.Grid.N) continue;
                if (!L.Wet[x + L.Grid.N * y]) continue;
                at = s;
                return L.Grid.R0 + L.Level - rel.Length();
            }
            return double.NaN;
        }

        internal static PlanetSurface Surface { get { return _surf; } }
    }
}
