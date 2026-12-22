// 2026-10-28 VOXEL ICE ON FROZEN WATER. Owner: "what my intention was, was for the ice layer on top of the water to be the in game ice
// with water beneath it, so players can dig through the voxel ice layer to get into the frozen water. This would also turn our lakes into
// a resource for ice in gameplay whenever they are frozen."
//
// Real lake ice (researched 2026-10-28): a lake does not freeze solid -- fresh water is densest at 4 C, the coldest water stays on top and
// freezes, the ice floats and insulates the liquid under it. So: where the water is frozen over (WaterSample.Frozen: a walkable crust,
// IceModel.Walkable), the planet gets real voxels of the vanilla "Ice" material (it mines to Ice ore), from the crust's top (the still
// level plus the freeboard) down by the ice's thickness; the water stays under it (WaterBody: Hit, still, no waves). Drill through it and
// you are in the water.
//   - ONE VOXEL IS 1 m, and the marching cubes draw nothing thinner, so the voxel crust is never thinner than MinThick (1 m). The load it
//     holds is the REAL ice's (Gold's, on IceModel's thickness), not the voxels'.
//   - Only voxels that were AIR are made ice: never a voxel of ground (the planet's own surface, PlanetSurface.Height, is under it by half a
//     voxel), never one with any content now (a bank, a player's build). So a shore is never turned to ice.
//   - Never inside a grid or a character (their boxes, a voxel round): a ship frozen in sits in its own pocket in the ice, in the water,
//     held where it is -- a ship "beset".
//   - Melting takes away only ice voxels over air (the planet's own surface below them by half a voxel), and only where the water there is
//     no longer frozen.
//   - Placed in windows of Win^3 voxels near the player (NearRadius) and round every grid on frozen water anywhere (the planet's storage
//     is the whole planet). A window is iced once a session: holes drilled or broken in it stay open until it melts (or the next load).
//   - A load breaks the ice (its voxels under it go) when its mass passes Gold's safe load of the real ice, P = A h^2 (IceModel.Capacity,
//     A 3.5 kg/cm^2 -- the Minnesota DNR table's 50 psi), doubled after it has stood there two hours (US Army CRREL: ice creeps under a
//     parked load).
//   - SINGLE PLAYER ONLY: the writes are this game's, not synced. In multiplayer Revale's invisible slabs (SeaIceSolid) stay.
using System;
using System.Collections.Generic;
using Sandbox.Game.Entities;
using Sandbox.ModAPI;
using VRage.Game.ModAPI;
using VRage.ModAPI;
using VRage.Voxels;
using VRageMath;
using HopelessWorlds;

namespace HopelessWater
{
    internal static class VoxelIce
    {
        internal static bool Off;                                  // defaults on
        internal const int Win = 16;                               // a window's edge, voxels (m)
        internal const double NearRadius = 160, MinThick = 3.0, Falloff = 2.0, Margin = 0.75, CharMargin = 1.5, BudgetMs = 3, ParkSeconds = 7200;
        internal const string MaterialName = "Ice";

        // ------------------------------------------------------------------ game-free (test/InteractionCheck)

        /// <summary>Game-free: a voxel's content (0..255) at radius r in a crust from bottom to top: the iso-surface (half full) at both,
        /// falling off linearly over Falloff m. MEASURED (InteractionCheck, every tilt of the planet's up to the voxel axes): with a 1 m
        /// crust and a 1-voxel falloff -- the game's own shapes' -- the surfaces were up to 0.48 m out and some crusts were not drawn at all;
        /// with 1.5 m and 1.5 the error is under 4.5 cm; with 2 and 2 none.
        /// 2026-10-28 (owner's video: the ice a field of sawtooth triangles): the game meshes voxels by dual contouring (VRage.Native's
        /// MyDualContouringMesher), which places each vertex from the content's gradient. MEASURED on a dual-contouring stand-in
        /// (scratch dc.py: edge crossings, gradient by central differences, least-squares vertex): a 1.5 m crust with a 1.5 m falloff has its
        /// crest within a voxel of the top, the gradient there points every way -- normals 85 degrees out, vertices 0.8 m off: the teeth.
        /// A 3 m crust with a 2 m falloff: normals 0.6 degrees, vertices 6 mm. CHOSEN 3 and 2.</summary>
        internal static byte Content(double r, double top, double bottom)
        {
            double d = Math.Min(top - r, r - bottom) / Falloff + 0.5;
            if (d <= 0) return 0;
            if (d >= 1) return 255;
            return (byte)Math.Round(d * 255);
        }

        /// <summary>Game-free: the voxel crust for real ice h m thick whose top is at top: down by h, never thinner than MinThick (thinner is
        /// not drawn true by the voxels' marching cubes).</summary>
        internal static double Bottom(double top, double h) { return top - Math.Max(h, MinThick); }

        /// <summary>Game-free: does a load of mass kg break ice h m thick? Gold's safe load; doubled after it has stood ParkSeconds.</summary>
        internal static bool Breaks(double mass, double h, double parkedSeconds) { return Breaks(mass, h, parkedSeconds, 0); }
        /// <summary>2026-10-29 rot: how far spring has candled the ice (IceSeason.Capacity: 40 % of Gold's when rotted through).</summary>
        internal static bool Breaks(double mass, double h, double parkedSeconds, double rot)
        {
            double load = parkedSeconds >= ParkSeconds ? 2 * mass : mass;
            return load > HopelessWorlds.IceSeason.Capacity(h, rot);
        }

        internal static long Key(Vector3I w) { return ((long)(w.X & 0x1FFFFF) << 42) | ((long)(w.Y & 0x1FFFFF) << 21) | (long)(w.Z & 0x1FFFFF); }
        internal static Vector3I Unkey(long k)
        {
            Func<long, int> s = v => (int)(v >= 0x100000 ? v - 0x200000 : v);
            return new Vector3I(s((k >> 42) & 0x1FFFFF), s((k >> 21) & 0x1FFFFF), s(k & 0x1FFFFF));
        }

        // ------------------------------------------------------------------ the game

        /// <summary>2026-10-28: the game behind IIceHost (VoxelIceHost.cs) -- GameHost in the game, test/IceSim's host offline.</summary>
        internal static IIceHost Host = new GameHost();
        /// <summary>TEST ONLY (test/IceSim's "before" run): the behaviour before the performance pass -- a window done in one go
        /// (NoSlice), every column by HydroLink.At (NoFastPath), every scan point asked again (NoScanCache). Defaults: the new way.</summary>
        internal static bool NoSlice, NoFastPath, NoScanCache;

        sealed class PlanetState { public IcePlanet Planet; public int Epoch; public readonly HashSet<long> Iced = new HashSet<long>(), Checked = new HashSet<long>(), Done = new HashSet<long>(); }
        static readonly Dictionary<long, PlanetState> _planets = new Dictionary<long, PlanetState>();
        static readonly Dictionary<long, double> _parked = new Dictionary<long, double>();      // grid -> seconds standing on ice
        static readonly List<KeyValuePair<PlanetState, long>> _todo = new List<KeyValuePair<PlanetState, long>>();
        static readonly HashSet<long> _todoKeys = new HashSet<long>();
        static readonly HashSet<IMyEntity> _ents = new HashSet<IMyEntity>();
        static MyStorageData _data;
        static double _nextScan;
        static int _iceIdx = -1, _oldIdx = -1;
        static readonly byte[] _mat = new byte[LakeIce.Variants];          // 2026-10-28 v4: LakeIce's variants (the first where the game lacks one)
        static readonly bool[] _ours = new bool[256];                       // our materials (not the game's Ice a player may place)
        internal static readonly long[] Kinds = new long[IceShape.KindNames.Length];   // columns of each kind iced this session (the status line)
        internal static int Version;                               // bumped when a window is iced or melted (GpuWater re-uploads its tile ice)
        internal static long Placed, Melted, Broken, WindowsIced, WindowsMelted; internal static string Fault, Note = "not run";
        internal static double LastMs;

        /// <summary>Is the voxel ice running here (single player, the Ice material found, no fault)?</summary>
        internal static bool Active
        {
            get
            {
                if (Off || Fault != null || SeaIce.Off || !Host.InSession) return false;
                // 2026-10-29 (owner, the Torch test: "synced voxel ice"): on in multiplayer too -- the server and every player lay the same ice
                // from the same rules; the server's decisions (breaks, holes, the clock) come by message (WaterNet)
                return true;
            }
        }

        internal static void Clear() { _job = null; _jobs.Clear(); _msPerVoxel = FirstMsPerVoxel; _slabMs = 1; _beginMs = 0.5; IceShape.ClearSlabs(); _seen.Clear(); _planets.Clear(); var gh = Host as GameHost; if (gh != null) gh.Clear(); _iceIdx = -1; _parked.Clear(); _todo.Clear(); _todoKeys.Clear(); _dist.Clear(); _relay.Clear(); Change ch; while (_changes.TryDequeue(out ch)) { } _holesRead = false; Version++; Note = "cleared"; }

        static PlanetState StateOf(IcePlanet planet)
        {
            PlanetState st;
            if (!_planets.TryGetValue(planet.Id, out st) || !ReferenceEquals(st.Planet, planet)) { st = new PlanetState { Planet = planet, Epoch = SeaIce.SeasonEpoch }; _planets[planet.Id] = st; planet.Changed = OnChanged; }
            // 2026-10-29 the season moved a step (SeaIce.SeasonEpoch: a stage, the snow coming, the candling, the ice going): every window is
            // laid again as the scans reach it -- the new look, or melted (a window no longer frozen is not in Iced: Queue sends it to melt)
            if (st.Epoch != SeaIce.SeasonEpoch) { st.Epoch = SeaIce.SeasonEpoch; st.Iced.Clear(); st.Checked.Clear(); SeasonRelays++; }
            return st;
        }

        static Vector3I WindowOf(IcePlanet planet, Vector3D world)
        {
            Vector3D v = world - planet.Corner;
            return new Vector3I((int)Math.Floor(v.X / Win), (int)Math.Floor(v.Y / Win), (int)Math.Floor(v.Z / Win));
        }

        /// <summary>Drawing: is the ice at this world point voxel ice (a window iced there)? Then the drawn ice is not drawn over it.</summary>
        internal static bool Covers(Vector3D p)
        {
            if (!Active) return false;
            foreach (var st in _planets.Values)
            {
                if (st.Iced.Count == 0) continue;
                if (st.Iced.Contains(Key(WindowOf(st.Planet, p)))) return true;
            }
            return false;
        }

        /// <summary>Game thread, every update.</summary>
        internal static void Update(double now)
        {
            if (!Active) { Note = Off ? "off" : Fault != null ? "FAULT: " + Fault : "no ice"; return; }
            var sw = System.Diagnostics.Stopwatch.StartNew(); _now = now;
            try
            {
                if (_iceIdx < 0)
                {
                    // 2026-10-28: our own lake ice (LakeIce) when the game took it, else the game's Ice; the game's Ice we placed before is ours
                    // too (repainted as it is reshaped)
                    string ore, oreV; int own = Host.Material(LakeIce.Name, out ore), vanilla = Host.Material(MaterialName, out oreV);
                    string defName = own >= 0 ? LakeIce.Name : MaterialName; if (own < 0) { own = vanilla; ore = oreV; }
                    if (own < 0) { Fault = "no voxel material '" + MaterialName + "'"; Log.Line("voxel ice: OFF -- " + Fault); return; }
                    _iceIdx = own; _oldIdx = vanilla >= 0 ? vanilla : own;
                    string got = "";
                    for (int v = 0; v < LakeIce.Variants; v++)
                    {
                        string o2; int iv = Host.Material(LakeIce.Names[v], out o2);
                        _mat[v] = (byte)(iv >= 0 ? iv : _iceIdx); _ours[_mat[v]] = true; got += (got.Length > 0 ? ", " : "") + LakeIce.Names[v] + (iv >= 0 ? " " + iv : " MISSING (" + defName + " instead)");
                    }
                    _ours[_iceIdx] = true;
                    Log.Line("voxel ice: on -- frozen water gets voxels of '" + defName + "' (index " + _iceIdx + ", mines to " + ore + "); the variants: " + got);
                }
                // 2026-10-29 IceHoles: the world's holes read once a world, written a few seconds after a change; the changes others made
                string hf = IceHoles.FileIn(Host.WorldFolder);
                if (!_holesRead || hf != _holesFile) { _holesFile = hf; _holesRead = true; IceHoles.Load(hf); }
                IceHoles.Tick(_holesFile, now); Changes(now);
                if (now >= _nextScan || now < _nextScan - 10) { _nextScan = now + ScanEvery; Scan(ScanEvery); }
                if (NoSlice)
                {   // TEST ONLY: as before the pass -- a window in one go on this thread, the budget looked at between windows
                    while (_todo.Count > 0 && sw.Elapsed.TotalMilliseconds < BudgetMs)
                    {
                        var job = _todo[_todo.Count - 1]; _todo.RemoveAt(_todo.Count - 1);
                        var j = Begin(job.Key, job.Value, true); if (j == null) { _todoKeys.Remove(job.Value ^ job.Key.Planet.Id); continue; }
                        _job = j; Columns(j, false); Voxels(j); PlanCommit(j); if (j.Next <= j.Hi) CommitSlab(j); Finish(j);
                    }
                }
                else
                {
                    JobStep(sw);
                    // a new window when no window is being worked out (one worker) and its read, at the cost measured, fits what is left of the
                    // budget (Revale: a read and a whole-window commit in one update were the 7-11 ms hitch; a slab is far less). Its key stays
                    // taken until it is finished (test/IceSim: queued again meanwhile it was done twice).
                    while (_jobs.Count < 2 && !Working() && _todo.Count > 0 && (sw.Elapsed.TotalMilliseconds < 0.25 || sw.Elapsed.TotalMilliseconds + _beginMs < BudgetMs))
                    {
                        var job = _todo[_todo.Count - 1]; _todo.RemoveAt(_todo.Count - 1);
                        var j = Begin(job.Key, job.Value, false);
                        if (j == null) { _todoKeys.Remove(job.Value ^ job.Key.Planet.Id); continue; }
                        _beginMs = Math.Max(j.BeginMs, _beginMs * 0.9);
                        _jobs.Add(j); Start(j); break;
                    }
                }
            }
            catch (Exception ex) { Fault = ex.Message; Log.Line("voxel ice threw (voxel ice OFF this session; Revale's slabs instead): " + ex); }
            LastMs = sw.Elapsed.TotalMilliseconds;
        }

        /// <summary>CHOSEN 2026-10-28 (owner: "the generation is slow"): the windows are looked for four times a second, round where the
        /// player will be in LookAhead s, and the nearest is done first.</summary>
        internal const double ScanEvery = 0.25, LookAhead = 2, NearPart = 48;
        static int _scans;
        static Vector3D _at;

        /// <summary>The windows to look at -- a disk round the player, and round every grid on frozen water -- and the loads on the ice.</summary>
        static void Scan(double dt)
        {
            // 2026-10-29 (Torch): the local player, or on a dedicated server every player (Net.Positions; their ships' motion not looked ahead)
            Host.Players(_scanAt, LookAhead);
            if (_scanAt.Count == 0) return;
            Vector3D at = _scanAt[0];
            _at = at;
            int asked = 0;
            // the whole disk once a second, the near 48 m every scan (CHOSEN: ~1,250 water samples a second, not 5,000)
            int per = (int)Math.Round(1 / ScanEvery); bool full = ++_scans % per == 0;
            // 2026-10-29 (the efficiency check, IceSim SERVER_PLAYERS=8): ONE budget for the whole scan (ScanBudgetMs was each Around's:
            // two a player, so eight players took 8-25 ms a scan tick), and each scan starts at the next player, so none waits always
            _scanT0 = System.Diagnostics.Stopwatch.GetTimestamp();
            for (int pi = 0; pi < _scanAt.Count; pi++)
            {
                var pa = _scanAt[(pi + _scans) % _scanAt.Count];
                if (NoScanCache) Around(pa, full ? NearRadius : NearPart, ref asked, 0, 1);
                else
                {   // 2026-10-28 (test/IceSim: flying into new ground, the whole 160 m disc -- ~1,250 new samples -- in one tick was its worst
                    // tick): the near part every scan, and a quarter of the disc's rows each scan, so the whole disc is still asked once a second
                    Around(pa, NearPart, ref asked, 0, 1);
                    Around(pa, NearRadius, ref asked, _scans % per, per);
                }
            }
            if (!full) { SortTodo(); return; }
            int onIce = 0;
            if (Host.HasGrids) onIce = GridPass(at, ref asked);
            // nearest last: the list is taken from its end
            SortTodo();
            Note = "voxel ice: " + Iced() + " windows iced, " + _todo.Count + " waiting; " + Placed + " voxels made ice, " + Melted + " taken away (melted, or where no lake tile holds frozen water), " + Broken + " broken under loads; "
                 + onIce + " grid(s) on frozen water; " + asked + " water samples a scan; windows " + Windows + " done, " + WindowMs.ToString("0.00") + " ms each on average, worst " + WorstWindowMs.ToString("0.0") + " ms; " + LastMs.ToString("0.0") + " ms last update" + Features()
                 + "; PERF (game thread): scan " + MsScan.ToString("0") + " ms (" + ScanAsked + " water samples asked, " + ScanCached + " kept, " + ScanDeferred + " left to a later scan), window reads " + MsIo.ToString("0") + " ms, columns resolved here " + MsResolve.ToString("0") + " ms (" + PendingCols + "), commits " + MsCommit.ToString("0") + " ms in " + Slabs + " slabs (the longest " + WorstSlabMs.ToString("0.0") + " ms), " + RemeshVoxels + " voxels remeshed (whole windows: " + RemeshFull + ")"
                 + "; (worker) " + MsWorker.ToString("0") + " ms -- asking " + MsAsk.ToString("0") + " (" + FastCols + " columns by their tile, " + SlowCols + " by HydroLink, " + ShoreAsks + " beach checks), the features " + MsPlan.ToString("0") + ", voxels " + MsVoxel.ToString("0") + (Conflicts > 0 ? "; " + Conflicts + " voxels left (changed while a window ran)" : "");
        }

        /// <summary>The game's grids on frozen water: the windows round them, and their loads on the ice (once a second).</summary>
        static int GridPass(Vector3D at, ref int asked)
        {
            _scanT0 = System.Diagnostics.Stopwatch.GetTimestamp();         // 2026-10-29 the grids' samples have their own scan budget
            _ents.Clear();
            MyAPIGateway.Entities.GetEntities(_ents, x => x is IMyCubeGrid);
            int onIce = 0;
            var fz = SeaIce.FrozenIn;
            foreach (var e in _ents)
            {
                var g = e as IMyCubeGrid;
                if (g == null || g.MarkedForClose || g.Physics == null) continue;
                var box = g.WorldAABB; var s = HydroLink.At(box.Center);
                // 2026-10-29 (owner: "grids that are frozen in when water becomes frozen need to be switched to static status to avoid a clang
                // issue"): one we made static is let go when its crust has melted (the window there no longer iced), or released if the
                // player made it a ship himself
                if (fz.Ours(g.EntityId))
                {
                    if (!g.IsStatic) { fz.Release(g); continue; }
                    bool held = IceWater(s) && Covers(s.Centre + Vector3D.Normalize(box.Center - s.Centre) * (s.IceTop - 0.5));
                    if (!held && s.Hit) fz.Thaw(g, "the ice round it has melted");
                    continue;
                }
                if (g.IsStatic || g.Physics.IsStatic) continue;
                if (!IceWater(s)) { _parked.Remove(g.EntityId); fz.Unrelease(g.EntityId); continue; }
                double rc = (box.Center - s.Centre).Length(), half = box.HalfExtents.Length();
                if (Math.Abs(rc - s.IceTop) > half + 5) { _parked.Remove(g.EntityId); continue; }   // well above it (flying) or deep under it
                onIce++;
                double nearest = double.MaxValue; foreach (var pa in _scanAt) nearest = Math.Min(nearest, Vector3D.DistanceSquared(box.Center, pa));
                if (nearest > NearRadius * NearRadius) Around(box.Center, half + 24, ref asked);
                if (!HopelessWorlds.Net.Authority) continue;                 // 2026-10-29: a player's plugin lays the ice round grids; the server decides loads and freezing
                // frozen in: part of its hull in the crust (3 m of voxels at least), still, and the crust laid there
                double lo, hi, sp; HopelessWorlds.FrozenGrids.Extent(g, s.Centre, out lo, out hi, out sp);
                if (!fz.WasReleased(g.EntityId) && HopelessWorlds.FrozenGrids.InIce(lo, hi, s.IceTop, Bottom(s.IceTop, s.Ice), sp)
                    && Covers(s.Centre + Vector3D.Normalize(box.Center - s.Centre) * (s.IceTop - 0.5)))
                {
                    fz.Freeze(g, "the voxel crust round its hull, " + (s.IceTop - lo).ToString("0.0") + " m of it under the ice's top");
                    continue;
                }
                Load(g, s, 1.0);                                         // full scans: once a second
            }
            return onIce;
        }

        /// <summary>The surface's features iced this session (column samples: a column in two windows counts twice).</summary>
        static string Features()
        {
            string f = "";
            for (int k = 1; k < Kinds.Length; k++) if (Kinds[k] > 0) f += (f.Length > 0 ? ", " : "") + IceShape.KindNames[k] + " " + Kinds[k];
            return (f.Length > 0 ? "; features (columns): " + f : "") + "; holes refreezing " + IceHoles.Count + " (" + HolesFound + " found from " + ChangesSeen + " changes by others, " + IceHoles.Opened + " opened, " + IceHoles.Forgotten + " caught up; " + IceHoles.Note + "); season relays " + SeasonRelays + "; " + SeaIce.FrozenIn.Describe();
        }

        static readonly List<Vector3D> _scanAt = new List<Vector3D>();
        /// <summary>The squared distance from a window to the nearest player scanned round.</summary>
        /// <summary>The windows waiting, nearest any player LAST (the list is taken from its end). 2026-10-29 (the efficiency check,
        /// test/IceSim SERVER_PLAYERS=8): the sort asked Nearest in its comparison -- twice a compare, every player each time, n log n
        /// compares, four times a second: with eight players flying, thousands of windows waited and that sort alone took 100-140 ms a
        /// scan tick (outside the measured scan). Now each window's distance is found once and the keys are sorted: the same order.</summary>
        static void SortTodo()
        {
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            int n = _todo.Count;
            if (n > 1)
            {
                if (_sortKeys.Length < n) { _sortKeys = new double[n * 2]; _sortItems = new KeyValuePair<PlanetState, long>[n * 2]; }
                for (int i = 0; i < n; i++) { var it = _todo[i]; _sortItems[i] = it; _sortKeys[i] = -Nearest(it); }   // farthest first
                Array.Sort(_sortKeys, _sortItems, 0, n);
                _todo.Clear(); for (int i = 0; i < n; i++) _todo.Add(_sortItems[i]);
                Array.Clear(_sortItems, 0, n);
            }
            MsScan += (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * TickMs;
        }
        static double[] _sortKeys = new double[0];
        static KeyValuePair<PlanetState, long>[] _sortItems = new KeyValuePair<PlanetState, long>[0];

        static double Nearest(KeyValuePair<PlanetState, long> job)
        {
            double best = double.MaxValue; foreach (var p in _scanAt) best = Math.Min(best, DistanceTo(job, p));
            return best;
        }
        static double DistanceTo(KeyValuePair<PlanetState, long> job, Vector3D at)
        {
            var w = Unkey(job.Value); Vector3D c = job.Key.Planet.Corner + (Vector3D)(w * Win) + Win * 0.5;
            return Vector3D.DistanceSquared(c, at);
        }

        static int Iced() { int n = 0; foreach (var st in _planets.Values) n += st.Iced.Count; return n; }

        /// <summary>2026-10-28 (owner's video: ice shelves standing out of the gorge's walls, a sheet hanging over the gorge's exit): voxel ice
        /// only on a LAKE TILE's frozen water -- a tile's wet cells are flooded from the lake, so they are its basin. Not on the manifest's still
        /// water where no tile is built (SheetLakes.Still: its lake mask is coarse, and at a lake's level beside a cliff it is air).</summary>
        internal static bool IceWater(WaterSample s) { return s.Hit && s.Frozen && s.Owner != null && s.Owner.Sheet != null; }

        /// <summary>Game-free: is a column with ground at radius ground under ice water whose level is level, in a tile no deeper than maxDepth,
        /// in its basin? Deeper than the tile's deepest water and a metre: the ground there falls away under the tile's edge cell (a lip, a
        /// fall) -- no lake holds water there, so no ice.</summary>
        internal static bool InBasin(double level, double ground, double maxDepth) { return level - ground <= maxDepth + 1; }

        /// <summary>The windows in a disk round p: those over a tile's frozen water, to ice; any other water there (a tile's open water, the
        /// manifest's still water), checked once a session for ice that should not be there.</summary>
        static void Around(Vector3D p, double radius, ref int asked) { Around(p, radius, ref asked, 0, 1); }

        /// <summary>As Around, the rows j with j mod phases = phase only.</summary>
        static void Around(Vector3D p, double radius, ref int asked, int phase, int phases)
        {
            var planet = Host.PlanetAt(p);
            if (planet == null || planet.Gone) return;
            var st = StateOf(planet);
            Vector3D c = planet.Centre, up = Vector3D.Normalize(p - c);
            Vector3D e1 = Vector3D.Normalize(Vector3D.CalculatePerpendicularVector(up)), e2 = Vector3D.Cross(up, e1);
            double step = Win * 0.5; int n = (int)Math.Ceiling(radius / step);
            double now = _now; long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            for (int j = -n; j <= n; j++) for (int i = -n; i <= n; i++)
            {
                if (i * i + j * j > n * n || ((j % phases) + phases) % phases != phase) continue;
                // 2026-10-28 performance pass: the samples on a lattice fixed to the planet (Win/2 apart), each kept SeenTtl s -- the disc moves
                // with the player but most of its points were asked a moment ago (MEASURED in the owner's log: 0.43-0.63 ms a tick with no window
                // to do, about 1,600 samples a second)
                Vector3D q0 = p + e1 * (i * step) - c + e2 * (j * step);
                long kx = (long)Math.Round(q0.X / step), ky = (long)Math.Round(q0.Y / step), kz = (long)Math.Round(q0.Z / step);
                long key = ((kx & 0x1FFFFF) << 42 | (ky & 0x1FFFFF) << 21 | (kz & 0x1FFFFF)) ^ planet.Id;
                Seen sn;
                if (!NoScanCache && _seen.TryGetValue(key, out sn) && now - sn.T < SeenTtl) { if (sn.T == now) continue; ScanCached++; }
                else if (!NoScanCache && (System.Diagnostics.Stopwatch.GetTimestamp() - _scanT0) * TickMs > ScanBudgetMs) { ScanDeferred++; continue; }   // asked on a later scan
                else
                {
                    Vector3D q = c + new Vector3D(kx, ky, kz) * step;
                    var s = HydroLink.At(q); asked++; ScanAsked++;
                    sn = new Seen { T = now, Hit = s.Hit };
                    if (s.Hit)
                    {
                        sn.Dir = Vector3D.Normalize(q - s.Centre); sn.Centre = s.Centre; sn.Ice = IceWater(s); sn.Level = s.SurfaceRadius;
                        sn.Top = sn.Ice ? s.IceTop : s.SurfaceRadius + 1; sn.Bottom = sn.Ice ? Bottom(sn.Top, s.Ice) : s.SurfaceRadius - IceModel.MaxThick - 1;
                        sn.Shore = s.SurfaceRadius - planet.Height(sn.Dir) < 3;
                    }
                    if (_seen.Count > 40000) { var gone = new List<long>(); foreach (var kv in _seen) if (now - kv.Value.T >= SeenTtl) gone.Add(kv.Key); foreach (var g in gone) _seen.Remove(g); if (_seen.Count > 40000) _seen.Clear(); }
                    _seen[key] = sn;
                }
                if (!sn.Hit) continue;
                for (double r = sn.Bottom - 1; r <= sn.Top + 1.01; r += Win * 0.5) Queue(st, WindowOf(planet, sn.Centre + sn.Dir * r), sn.Ice);
                // 2026-10-28 by the shore: the windows beside it too (the ice shove piled up the beach, IceShape.Land; melted when it thaws)
                if (sn.Shore)
                    for (int k = 0; k < 4; k++)
                    {
                        Vector3D side = (k == 0 ? e1 : k == 1 ? -e1 : k == 2 ? e2 : -e2) * Win;
                        for (double r = sn.Level - 2; r <= sn.Level + IceShape.ShoveMaxRise + IceShape.ShoveMax + 1.01; r += Win * 0.5) Queue(st, WindowOf(planet, sn.Centre + sn.Dir * r + side), sn.Ice);
                    }
            }
            MsScan += (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * TickMs;
        }

        struct Seen { public double T, Level, Top, Bottom; public bool Hit, Ice, Shore; public Vector3D Centre, Dir; }
        static readonly Dictionary<long, Seen> _seen = new Dictionary<long, Seen>();
        static double _now;                                                 // the game's clock, as Update is given it (the samples' age)
        internal const double SeenTtl = 4;
        internal static long ScanAsked, ScanCached, ScanDeferred; internal static double MsScan;
        /// <summary>2026-10-29 (test/IceSim: walking into new ground, a scan asked ~300 new points outside the tiles -- HydroLink.At's full ask,
        /// the manifest's still water -- 22 ms in one update): new points asked in an update for at most this long; the rest on a later scan.</summary>
        internal const double ScanBudgetMs = 2.0;   // 2026-10-29: the whole scan's (was 1.0 for each of its two Around calls: the same 2 ms alone)
        static long _scanT0;

        static void Queue(PlanetState st, Vector3I w, bool frozen)
        {
            long k = Key(w);
            if (frozen ? (st.Iced.Contains(k) || st.Done.Contains(k)) : (!st.Iced.Contains(k) && st.Checked.Contains(k))) return;
            if (!_todoKeys.Add(k ^ st.Planet.Id)) return;
            _todo.Add(new KeyValuePair<PlanetState, long>(st, k));
        }

        /// <summary>One column of a window (1 m across, the planet's up): its water and its ground, asked once for all its voxels.</summary>
        struct Column { public bool Water, Ice, Land, Near; public double Level, Top, Bottom, Ground, Freeboard; public int Mat, Kind; public IceShape.Plan Plan;
            public long HoleKey; public byte Hole; public double Mean, Lat, Tf; public Vector3D HolePoint; }   // 2026-10-29 IceHoles: 0 none, 1 open (its new ice not walkable yet), 2 refrozen (thin new ice)
        internal static long SeasonRelays;                                // 2026-10-29 times the season made every window be laid again
        internal static long Windows, ColumnsAsked, Reshaped, Conflicts, FastCols, SlowCols, ShoreAsks, Slices, Slabs, PendingCols; internal static double WindowMs, WorstWindowMs, WorstSliceMs, WorstSlabMs;
        internal static double MsAsk, MsPlan, MsVoxel, MsIo, MsWorker, MsResolve, MsCommit;   // the windows' time by phase, this session (the status line)
        internal static long RemeshVoxels, RemeshFull;                    // the boxes written and remeshed, and what whole windows would have been

        /// <summary>2026-10-29 THE WINDOW JOB, after Revale's performance pass (his drop 2026-10-29, FOR-HOPELESS.md; owner: "Take a look at his
        /// performance fixes" -- "Yes"). MEASURED by Revale in the game on our 28b build: voxel ice's worst tick 130-444 ms. The spike is the
        /// REMESH after the write (MyVoxelGenerator.NotifyVoxelChanged), and it follows the box written, not the voxels changed. So:
        ///   BEGIN (game thread): the window and a SKIRT of 2 voxels round it (the shared faces: Revale -- without it the sheet had slots on the
        ///     16 m lines) read once, copied to arrays; the grids and characters round it; the lake tiles over it; the lake beside it.
        ///   WORK (one worker, Task.Run; Revale's): every column and every voxel, into the arrays. A column the tiles cannot decide (no tile, Hydro's
        ///     shallows, a beach near the level where Hydro's own water must not get shove) is PENDING: HydroLink.At reaches PlanetWater and the
        ///     game's planet lookup, which are the game thread's.
        ///   RESOLVE (game thread, in the budget): the pending columns by HydroLink.At; then the worker does the voxels.
        ///   COMMIT (game thread, ONE SLAB an update, no Begin in that update -- Revale's): only the box of the voxels that changed (Revale
        ///     wrote every slab: "3 voxels ... 47.1 ms"), cut in slabs of Slice voxels across the window's MOST LEVEL axis (Revale cut along Z:
        ///     where the planet's up is near Z the whole crust is one slab), each slab overlapping the one before by a voxel (the face between
        ///     them meshed with both sides set: Revale), each its own buffer (WriteRange reads from (0,0,0) as the box's min: Revale), each read
        ///     again first and only the voxels nobody changed since Begin written (a hole drilled meanwhile stays: Conflicts).</summary>
        internal const int Skirt = 2, Slice = 4;
        /// <summary>2026-10-29 (test/IceSim with the game's remesh modelled from Revale's in-game sums, 4 us a voxel written: slabs of 4 planes
        /// across a tilted sheet were boxes of up to 2,000 voxels -- 8 ms): a slab is grown plane by plane, each plane only as wide as its own
        /// changed voxels (a voxel round them), until the next plane would take it past SlabVoxels.</summary>
        internal const double SlabTargetMs = 4;                              // a slab's write and remesh, aimed at
        const double FirstMsPerVoxel = 0.008;                               // the first guess, cautious (small first slabs) until measured
        static double _msPerVoxel = FirstMsPerVoxel;                        // MEASURED as the slabs go (the game's remesh)
        /// <summary>The slab size: SlabTargetMs at the cost per voxel measured (test/IceSim, remesh modelled at 4 us: 600 voxels -- 2.0 ms a tick,
        /// worst 7.9, 326 windows a minute; 1,200 -- 2.8, 9.2, 608; 2,400 -- 3.9, 19.9, 908): it follows the player's own machine.</summary>
        static int SlabVoxels { get { return (int)Math.Max(300, Math.Min(6000, SlabTargetMs / Math.Max(1e-5, _msPerVoxel))); } }

        sealed class Job
        {
            public PlanetState St; public long Key; public Vector3I W, Min, Max, Sz; public int Count;
            public Vector3D Corner, Centre, Mid, E1, E2, Up; public byte[] C0, M0, C, M;
            public MyOrientedBoundingBoxD[] Keep; public Vector3D[] Chars;
            public readonly Dictionary<long, Column> Cols = new Dictionary<long, Column>(); public readonly List<WaterLake> Lakes = new List<WaterLake>();
            public readonly List<long> Pending = new List<long>(); public int PendingNext;
            public int Made, Melted, WantCols, Reshaped, Conflicts, Slabs; public bool LakeFrozen, AnyWater, Legacy, VoxelsDone; public double LakeLevel = double.NaN, LakeFree;
            public int Stage;                                   // 0 the worker's, 1 resolve, 2 the worker's (voxels), 3 commit
            public volatile bool Running; public Exception Error;
            public int Axis, Lo, Hi, Next; public Vector3I BMin, BMax;     // the commit: the changed box (job coordinates), slabs along Axis
            public int[] PU0, PU1, PV0, PV1;                                // per plane along Axis: its changed voxels' bounds in the other two axes (U0 > U1: none)
            public double PrepMs, ResolveMs, CommitMs, WorstSlab, BeginMs; public long Remesh;
            public Func<Vector3D, double> GroundAt;
            public double Now, DayLen; public Dist[] Dist;                   // 2026-10-29 IceHoles: the world's clock, the changes others made here
            public readonly Dictionary<long, long> Holed = new Dictionary<long, long>();   // column -> its hole key (found this job)
            public readonly Dictionary<long, Column> HoleCols = new Dictionary<long, Column>(); public readonly List<long> Forget = new List<long>(); public double HoledAt;
            public Vector3I Core0, Core1;                                   // the window's own voxels (job coordinates); the rest: the skirt
            public bool InCore(int x, int y, int z) { return x >= Core0.X && y >= Core0.Y && z >= Core0.Z && x <= Core1.X && y <= Core1.Y && z <= Core1.Z; }
            public int N(int x, int y, int z) { return x + Sz.X * (y + Sz.Y * z); }
        }
        static Job _job;                                                    // legacy (NoSlice) only
        /// <summary>2026-10-29 (test/IceSim: Revale's one window at a time -- a read, the worker, a slab an update, no read in an update that
        /// commits -- did 578 windows in a minute where the old way did 2,370; the ice far round the player came minutes late): two windows in
        /// hand, one committing while the next is on the worker (still ONE worker), and more slabs in an update while the slabs measured so far
        /// fit the budget (in the game, where Revale saw a slab's remesh take 5-10 ms, that stays one an update).</summary>
        static readonly List<Job> _jobs = new List<Job>();
        static double _slabMs = 1;                                          // a slab's cost, measured (the most of the recent ones, decaying)
        static double _beginMs = 0.5;
        static readonly double TickMs = 1000.0 / System.Diagnostics.Stopwatch.Frequency;

        /// <summary>Game thread: a window's job (legacy: no skirt, as before the pass -- test/IceSim's BEFORE run).</summary>
        static Job Begin(PlanetState st, long key, bool legacy)
        {
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            var planet = st.Planet; if (planet.Gone) return null;
            var j = new Job { St = st, Key = key, W = Unkey(key), Legacy = legacy };
            int sk = legacy ? 0 : Skirt;
            Vector3I core0 = j.W * Win, core1 = core0 + new Vector3I(Win - 1);
            var size = planet.Size;
            j.Min = Vector3I.Max(core0 - sk, Vector3I.Zero); j.Max = Vector3I.Min(core1 + sk, size - 1);
            core0 = Vector3I.Max(core0, Vector3I.Zero); core1 = Vector3I.Min(core1, size - 1);
            if (core0.X > core1.X || core0.Y > core1.Y || core0.Z > core1.Z) { st.Checked.Add(key); return null; }
            j.Corner = planet.Corner; j.Centre = planet.Centre;
            j.Mid = j.Corner + (Vector3D)(core0 + core1) * 0.5;                  // the columns' frame: the window's own middle
            j.Up = Vector3D.Normalize(j.Mid - j.Centre); j.E1 = Vector3D.Normalize(Vector3D.CalculatePerpendicularVector(j.Up)); j.E2 = Vector3D.Cross(j.Up, j.E1);
            // what must not be frozen into: grids and characters in or near the window (copied: the worker reads only these)
            var wbox = new BoundingBoxD(j.Corner + (Vector3D)j.Min - 2, j.Corner + (Vector3D)j.Max + 3);
            var keep = new List<MyOrientedBoundingBoxD>(); var chars = new List<Vector3D>(); Host.Near(wbox, Margin, keep, chars);
            j.Keep = keep.ToArray(); j.Chars = chars.ToArray();
            var data = new MyStorageData(); data.Resize(j.Min, j.Max); planet.Read(data, j.Min, j.Max);
            j.Sz = j.Max - j.Min + 1; j.Count = j.Sz.X * j.Sz.Y * j.Sz.Z; j.Core0 = core0 - j.Min; j.Core1 = core1 - j.Min;
            j.C0 = new byte[j.Count]; j.M0 = new byte[j.Count];
            // the data's own arrays by its steps (MEASURED offline: x StepX + y StepY + z StepZ is ComputeLinear's for every voxel)
            var DC = data[MyStorageDataTypeEnum.Content]; var DM = data[MyStorageDataTypeEnum.Material]; int sx = data.StepX, sy = data.StepY, sz = data.StepZ;
            for (int z = 0; z < j.Sz.Z; z++) for (int y = 0; y < j.Sz.Y; y++) for (int x = 0; x < j.Sz.X; x++) { int li = x * sx + y * sy + z * sz, n = j.N(x, y, z); j.C0[n] = DC[li]; j.M0[n] = DM[li]; }
            j.C = (byte[])j.C0.Clone(); j.M = (byte[])j.M0.Clone();
            // the lake tiles over the window (its middle and its corners a window across): their own test answers its columns (AtTiles)
            double h = Win * 0.75;
            WaterBody.TilesAt(new[] { j.Mid, j.Mid + j.E1 * h + j.E2 * h, j.Mid + j.E1 * h - j.E2 * h, j.Mid - j.E1 * h + j.E2 * h, j.Mid - j.E1 * h - j.E2 * h }, j.Lakes);
            j.GroundAt = planet.Height;
            j.Now = Host.WorldSeconds; j.DayLen = Host.DayLength;
            List<Dist> dl; long dk = key ^ planet.Id; if (_dist.TryGetValue(dk, out dl)) { j.Dist = dl.ToArray(); _dist.Remove(dk); }
            j.LakeFrozen = WindowLake(j, out j.LakeLevel, out j.LakeFree);      // the lake beside it (shove on its dry columns), here: HydroLink is the game thread's
            j.BeginMs = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * TickMs; MsIo += j.BeginMs;
            return j;
        }

        /// <summary>A dry column on a beach near a lake tile's level (Hydro's own water there must not get shove: HydroLink.At decides).</summary>
        static bool Beach(Job j, double ground)
        {
            foreach (var e in j.Lakes) { double lv = e.Sheet.Grid.R0 + e.Sheet.Level; if (ground >= lv - 0.5 && ground <= lv + IceShape.ShoveMaxRise + 0.5) return true; }
            return false;
        }

        /// <summary>A column. worker: only the tiles' own test (WaterBody.AtTiles -- MEASURED offline 0.69 us against HydroLink.At's 2.0 with 6
        /// tiles, the same answer at 100,000 points); a column it cannot decide returns pending. Game thread: HydroLink.At where it must.</summary>
        static Column MakeColumn(Job j, int ci, int cj, bool worker, out bool pending)
        {
            pending = false;
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            Column col = default(Column);
            Vector3D q = j.Mid + j.E1 * ci + j.E2 * cj; Vector3D qd = Vector3D.Normalize(q - j.Centre);
            col.Ground = j.GroundAt(qd);
            WaterSample s = default(WaterSample);
            bool fast = !NoFastPath && j.Lakes.Count > 0 && WaterBody.AtTiles(j.Lakes, q, out s);
            if (fast && (s.Hit || !Beach(j, col.Ground))) FastCols++;
            else if (worker) { pending = true; MsAsk += (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * TickMs; return col; }
            else { if (fast) ShoreAsks++; else SlowCols++; s = HydroLink.At(q); }
            ColumnsAsked++;
            long t1 = System.Diagnostics.Stopwatch.GetTimestamp(); MsAsk += (t1 - t0) * TickMs;
            col.Water = s.Hit; col.Level = s.SurfaceRadius; if (s.Hit) j.AnyWater = true;
            col.Ice = IceWater(s) && InBasin(s.SurfaceRadius, col.Ground, s.Owner.Sheet.MaxDepth);
            if (col.Ice)
            {   // 2026-10-28 the surface's features (IceShape): ridges, folds, leads, gas holes, the shore crack, the material
                Vector3D cu = qd, c1 = Vector3D.Normalize(Vector3D.CalculatePerpendicularVector(cu)), c2 = Vector3D.Cross(cu, c1);
                double slope = col.Level - col.Ground < 6 ? Slope(j.St.Planet, q, j.Centre, c1, c2) : double.NaN;
                var sh = s.Owner != null ? s.Owner.Sheet : null;               // 2026-10-29 the season on its tile (SeaIce: our own)
                var season = sh != null && !double.IsNaN(sh.IceDay) ? IceShape.SeasonOf(sh.IceStage, sh.IceFrozenDays, sh.IceRot) : IceShape.Winter;
                var plan = IceShape.Water(qd * s.SurfaceRadius, cu, c1, c2,   /* on the water sphere: the same in windows over and under */ s.SurfaceRadius, s.IceTop, s.Ice, col.Ground, slope, season);
                col.Top = plan.Ice ? plan.Top : double.NaN; col.Bottom = plan.Bottom; col.Mat = plan.Mat; col.Kind = plan.Kind; j.WantCols++; Kinds[plan.Kind]++;
                col.Plan = plan; col.Near = plan.Near; col.Freeboard = s.IceTop - s.SurfaceRadius;
                // 2026-10-29 a hole here refreezing (IceHoles): open until its new ice is walkable, then thin new ice; forgotten when caught up
                col.HoleKey = IceHoles.Key(j.St.Planet.Id, q - j.Centre, s.SurfaceRadius); col.HolePoint = qd * s.SurfaceRadius;
                if (sh != null && sh.MeanAt != null) { col.Mean = sh.MeanAt(qd); col.Lat = HopelessWorlds.IceSeason.Lat(qd.Y); col.Tf = sh.IceSalt ? IceModel.SeaFreeze : Liquids.Of(sh.IceKind).FreezeC; }
                else { col.Mean = double.NaN; }
                if (IceHoles.Count > 0 && plan.Ice)
                {
                    double nh = IceHoles.NewIce(col.HoleKey, j.Now, j.DayLen);
                    if (!double.IsNaN(nh)) { if (nh < IceModel.Walkable) col.Hole = 1; else if (nh < plan.H) col.Hole = 2; else j.Forget.Add(col.HoleKey); }
                }
            }
            else if (!s.Hit)
            {   // dry: by a frozen lake (the window's), maybe ice shoved up the beach
                if (j.LakeFrozen && col.Ground >= j.LakeLevel && col.Ground - j.LakeLevel < IceShape.ShoveMaxRise + 0.5)
                {
                    Vector3D c1 = Vector3D.Normalize(Vector3D.CalculatePerpendicularVector(qd)), c2 = Vector3D.Cross(qd, c1);
                    var plan = IceShape.Land(qd * j.LakeLevel, j.LakeLevel, col.Ground, Slope(j.St.Planet, q, j.Centre, c1, c2));
                    col.Land = true; col.Level = j.LakeLevel; j.WantCols++;
                    col.Plan = plan; col.Near = plan.Near; col.Freeboard = j.LakeFree; col.Mat = plan.Mat;
                    if (plan.Ice) { col.Ice = true; col.Top = plan.Top; col.Bottom = plan.Bottom; col.Kind = plan.Kind; Kinds[plan.Kind]++; }
                }
                else if (!j.LakeFrozen && !double.IsNaN(j.LakeLevel)) { col.Land = true; col.Level = j.LakeLevel; }
            }
            MsPlan += (System.Diagnostics.Stopwatch.GetTimestamp() - t1) * TickMs;
            return col;
        }

        static long ColKey(Job j, Vector3D p, out int ci, out int cj)
        {
            Vector3D rel = p - j.Mid;
            ci = (int)Math.Floor(Vector3D.Dot(rel, j.E1) + 0.5); cj = (int)Math.Floor(Vector3D.Dot(rel, j.E2) + 0.5);
            return ((long)ci << 32) ^ (uint)cj;
        }

        /// <summary>Every column the window's open voxels need (worker: the undecided ones listed as pending).</summary>
        static void Columns(Job j, bool worker)
        {
            byte old = (byte)_oldIdx;
            for (int z = 0; z < j.Sz.Z; z++) for (int y = 0; y < j.Sz.Y; y++) for (int x = 0; x < j.Sz.X; x++)
            {
                if (!j.InCore(x, y, z)) continue;                                   // the skirt: read for the commit's box, never changed (below)
                int n = j.N(x, y, z); byte c0 = j.C0[n], mat0 = j.M0[n];
                if (c0 > 0 && !(_ours[mat0] || mat0 == old)) continue;              // ground, or something built: never touched
                Vector3D p = j.Corner + (Vector3D)(j.Min + new Vector3I(x, y, z)); int ci, cj; long ck = ColKey(j, p, out ci, out cj);
                if (j.Cols.ContainsKey(ck)) continue;
                bool pend; var col = MakeColumn(j, ci, cj, worker, out pend);
                if (pend) { if (!j.Pending.Contains(ck)) { j.Pending.Add(ck); PendingCols++; } continue; }
                j.Cols[ck] = col;
            }
        }

        /// <summary>Every voxel, into j.C / j.M (no storage: the arrays Begin made).</summary>
        /// <summary>2026-10-29 IceHoles: the voxels others changed in this window (j.Dist, the game's RangeChanged): a column whose crust's DEEP
        /// voxels (HoleContent: a quarter metre inside the ice at least -- MEASURED, test/IceSim HOLE_TEST: some columns have no voxel at 255,
        /// the crust's middle falls between voxels) are gone there is a hole -- opened at the change's time. Deep voxels only: the surface's
        /// part-full voxels move with the freeboard as the ice grows; grids' pockets are skipped (Keep, Chars), as the laying skips them.</summary>
        internal const int HoleContent = 192;
        static void FindHoles(Job j)
        {
            foreach (var d in j.Dist)
            {
                Vector3I a = Vector3I.Max(d.Min - j.Min, j.Core0), b = Vector3I.Min(d.Max - j.Min, j.Core1);
                for (int z = a.Z; z <= b.Z; z++) for (int y = a.Y; y <= b.Y; y++) for (int x = a.X; x <= b.X; x++)
                {
                    int n = j.N(x, y, z); if (j.C0[n] > 0) continue;
                    Vector3D p = j.Corner + (Vector3D)(j.Min + new Vector3I(x, y, z)); int ci, cj; long ck = ColKey(j, p, out ci, out cj);
                    Column col; if (!j.Cols.TryGetValue(ck, out col) || !col.Ice || !col.Plan.Ice || col.Hole != 0 || j.Holed.ContainsKey(ck)) continue;
                    double r = (p - j.Centre).Length(); if (r < col.Ground + 0.5) continue;
                    if (IceShape.VoxelContent(col.Plan, p - j.Centre, r, col.Level, col.Freeboard, j.GroundAt) < HoleContent) continue;
                    bool inside = false;
                    for (int i = 0; i < j.Keep.Length && !inside; i++) inside = j.Keep[i].Contains(ref p);
                    for (int i = 0; i < j.Chars.Length && !inside; i++) inside = Vector3D.DistanceSquared(j.Chars[i], p) < CharMargin * CharMargin;
                    if (inside) continue;
                    j.Holed[ck] = col.HoleKey; j.HoleCols[ck] = col; j.HoledAt = j.HoledAt > 0 ? Math.Min(j.HoledAt, d.T) : d.T; HolesFound++;
                }
            }
        }

        // ------------------------------------------------------------------ 2026-10-29 the changes others make (IceHoles)
        internal struct Dist { public Vector3I Min, Max; public double T; }
        struct Change { public IcePlanet Planet; public Vector3I Min, Max; public double T; }
        static readonly System.Collections.Concurrent.ConcurrentQueue<Change> _changes = new System.Collections.Concurrent.ConcurrentQueue<Change>();
        static readonly Dictionary<long, List<Dist>> _dist = new Dictionary<long, List<Dist>>();       // window key ^ planet id -> the changes in it
        static readonly Dictionary<long, KeyValuePair<double, KeyValuePair<PlanetState, long>>> _relay = new Dictionary<long, KeyValuePair<double, KeyValuePair<PlanetState, long>>>();
        internal static long HolesFound, ChangesSeen; internal const double RelayAfter = 3;   // s: a drill's work done before its window is looked at again
        static string _holesFile; static bool _holesRead;

        internal static void TestChanges(double now) { Changes(now); }

        /// <summary>2026-10-29 the hole key of the column a world point's voxel belongs to, exactly as its window's job makes it (MakeColumn:
        /// the window's own frame, the column's centre rounded in it, put on the water's sphere). MEASURED (test/IceSim SERVER_TEST T3): a
        /// key from the voxel's own position put the hole in the next metre's column half the time -- the job then filled it again.</summary>
        internal static long ColumnKeyAt(IcePlanet planet, Vector3D world, double level)
        {
            var w = WindowOf(planet, world); var size = planet.Size;
            Vector3I core0 = w * Win, core1 = core0 + new Vector3I(Win - 1);
            core0 = Vector3I.Max(core0, Vector3I.Zero); core1 = Vector3I.Min(core1, size - 1);
            Vector3D corner = planet.Corner, centre = planet.Centre;
            Vector3D mid = corner + (Vector3D)(core0 + core1) * 0.5;
            Vector3D up = Vector3D.Normalize(mid - centre), e1 = Vector3D.Normalize(Vector3D.CalculatePerpendicularVector(up)), e2 = Vector3D.Cross(up, e1);
            var vox = corner + (Vector3D)Vector3I.Floor(world - corner + new Vector3D(1e-6));   // the voxel's own point, as the job loops over them
            Vector3D rel = vox - mid;
            int ci = (int)Math.Floor(Vector3D.Dot(rel, e1) + 0.5), cj = (int)Math.Floor(Vector3D.Dot(rel, e2) + 0.5);
            Vector3D q = mid + e1 * ci + e2 * cj;
            return IceHoles.Key(planet.Id, q - centre, level);
        }

        /// <summary>2026-10-29 a player's plugin: the server broke the ice under a load -- the same voxels go here (ours only). Returns how many.</summary>
        internal static int ApplyBreak(Vector3D at, Vector3I min, Vector3I max, bool[] cut)
        {
            if (_iceIdx < 0) return 0;
            var planet = Host.PlanetAt(at); if (planet == null || planet.Gone) return 0;
            min = Vector3I.Max(min, Vector3I.Zero); var sz = max - min + 1; if (sz.X * sz.Y * sz.Z != cut.Length) return 0;
            var d = new MyStorageData(); d.Resize(min, max); planet.Read(d, min, max);
            int n = 0;
            for (int z = 0; z < sz.Z; z++) for (int y = 0; y < sz.Y; y++) for (int x = 0; x < sz.X; x++)
            {
                if (!cut[x + sz.X * (y + sz.Y * z)]) continue;
                var v = new Vector3I(x, y, z); byte m = d.Material(ref v);
                if (d.Content(ref v) == 0 || !(_ours[m] || m == (byte)_oldIdx)) continue;
                d.Content(ref v, 0); n++;
            }
            if (n > 0) { planet.Write(d, min, max); Broken += n; }
            return n;
        }

        /// <summary>2026-10-29 a player's plugin: the server's holes changed -- the windows iced so far are laid again (a hole kept open,
        /// a refrozen one in thin ice), as the scans reach them.</summary>
        internal static void HolesChanged(List<Vector3D> points)
        {
            foreach (var st in _planets.Values)
                foreach (var p in points)
                {
                    if (double.IsNaN(p.X)) { st.Iced.Clear(); st.Checked.Clear(); break; }      // (a hole with no point: all of them)
                    for (double r = -4; r <= 4.01; r += 4) for (double a = -2; a <= 2.01; a += 2) for (double b2 = -2; b2 <= 2.01; b2 += 2)
                    {
                        var u = Vector3D.Normalize(p); var e1 = Vector3D.Normalize(Vector3D.CalculatePerpendicularVector(u)); var e2 = Vector3D.Cross(u, e1);
                        long k = Key(WindowOf(st.Planet, st.Planet.Centre + p + u * r + e1 * a + e2 * b2)); st.Iced.Remove(k); st.Checked.Remove(k);
                    }
                }
        }        // test only (IceSim HOLE_TEST)
        static void OnChanged(IcePlanet planet, Vector3I min, Vector3I max) { _changes.Enqueue(new Change { Planet = planet, Min = min, Max = max, T = Host.WorldSeconds }); }

        /// <summary>Game thread: the changes others made, onto the windows of ours they touch; those windows laid again RelayAfter later.</summary>
        static void Changes(double now)
        {
            Change c;
            if (!HopelessWorlds.Net.Authority) { while (_changes.TryDequeue(out c)) { } return; }   // 2026-10-29: a player's plugin takes the server's holes (WaterNet)
            while (_changes.TryDequeue(out c))
            {
                ChangesSeen++;
                PlanetState st; if (!_planets.TryGetValue(c.Planet.Id, out st) || st.Iced.Count == 0) continue;
                Vector3I w0 = new Vector3I(c.Min.X / Win, c.Min.Y / Win, c.Min.Z / Win), w1 = new Vector3I(c.Max.X / Win, c.Max.Y / Win, c.Max.Z / Win);
                var span = w1 - w0 + 1; if (span.X * span.Y * span.Z > 64) continue;          // a great edit (a terrain tool): not a hole
                for (int z = w0.Z; z <= w1.Z; z++) for (int y = w0.Y; y <= w1.Y; y++) for (int x = w0.X; x <= w1.X; x++)
                {
                    long k = Key(new Vector3I(x, y, z)); if (!st.Iced.Contains(k)) continue;
                    long dk = k ^ st.Planet.Id; List<Dist> l; if (!_dist.TryGetValue(dk, out l)) _dist[dk] = l = new List<Dist>();
                    if (l.Count < 64) l.Add(new Dist { Min = c.Min, Max = c.Max, T = c.T });
                    _relay[dk] = new KeyValuePair<double, KeyValuePair<PlanetState, long>>(now + RelayAfter, new KeyValuePair<PlanetState, long>(st, k));
                }
            }
            if (_relay.Count == 0) return;
            List<long> due = null;
            foreach (var kv in _relay) if (now >= kv.Value.Key || now < kv.Value.Key - 60) (due ?? (due = new List<long>())).Add(kv.Key);
            if (due == null) return;
            foreach (var dk in due)
            {
                var v = _relay[dk].Value; _relay.Remove(dk);
                v.Key.Iced.Remove(v.Value); v.Key.Checked.Remove(v.Value); Queue(v.Key, Unkey(v.Value), true);
            }
        }

        static void Voxels(Job j)
        {
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp(); double ask0 = MsAsk + MsPlan;
            byte old = (byte)_oldIdx;
            if (j.Dist != null) FindHoles(j);
            for (int z = 0; z < j.Sz.Z; z++) for (int y = 0; y < j.Sz.Y; y++) for (int x = 0; x < j.Sz.X; x++)
            {
                // 2026-10-29 (test/IceSim thickness map: the gas holes were gone): a window changes ITS OWN voxels only. Revale's skirt was
                // written too -- a neighbour's skirt, its columns 0.5 m off (its own frame), filled a hole its own window had left. The skirt
                // still widens the box written and remeshed (the commit's voxel round the changes reaches into it): the face between two
                // windows is remeshed with both sides set, which is what removed his slots.
                if (!j.InCore(x, y, z)) continue;
                int n = j.N(x, y, z); byte c0 = j.C0[n], mat0 = j.M0[n];
                bool isIce = c0 > 0 && (_ours[mat0] || mat0 == old);
                if (c0 > 0 && !isIce) continue;
                Vector3D p = j.Corner + (Vector3D)(j.Min + new Vector3I(x, y, z)); int ci, cj; long ck = ColKey(j, p, out ci, out cj);
                Column col; if (!j.Cols.TryGetValue(ck, out col)) continue;          // (a column that could not be had: left as it is)
                if (!col.Water && !col.Land) continue;
                double r = (p - j.Centre).Length();
                if (r < col.Ground + 0.5) continue;                               // the planet's own ground here: never ours
                if (col.Hole == 1 || (j.Holed.Count > 0 && j.Holed.ContainsKey(ck))) continue;            // 2026-10-29 an open hole: nothing filled, what is left of the ice stays
                if (col.Ice || col.Near)
                {
                    byte ice = _mat[col.Hole == 2 ? LakeIce.Thin : col.Mat];          // (refrozen: thin new ice)
                    // the crust (a hole, a lead: none), and the slabs of ridges and shove that reach here (IceShape.VoxelContent)
                    byte c = IceShape.VoxelContent(col.Plan, p - j.Centre, r, col.Level, col.Freeboard, j.GroundAt);
                    if (isIce) { if (c != c0 || mat0 != ice) { j.C[n] = c; j.M[n] = ice; j.Reshaped++; } continue; }
                    if (c0 > 0 || c == 0) continue;
                    bool inside = false;
                    for (int i = 0; i < j.Keep.Length && !inside; i++) inside = j.Keep[i].Contains(ref p);
                    for (int i = 0; i < j.Chars.Length && !inside; i++) inside = Vector3D.DistanceSquared(j.Chars[i], p) < CharMargin * CharMargin;
                    if (inside) continue;
                    j.C[n] = c; j.M[n] = ice; j.Made++;
                }
                else if (isIce && col.Water && r > col.Level - IceModel.MaxThick - 3 && r < col.Level + 3) { j.C[n] = 0; j.Melted++; }   // no frozen tile water here: ours goes
                else if (isIce && col.Land && _ours[mat0] && r < col.Level + IceModel.MaxThick + IceShape.ShoveMaxRise + IceShape.ShoveMax + 2) { j.C[n] = 0; j.Melted++; }   // shove gone: ours only
            }
            MsVoxel += (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * TickMs - (MsAsk + MsPlan - ask0);
            j.VoxelsDone = true;
        }

        /// <summary>The worker: the columns (if not yet), and the voxels if no column waits for the game thread.</summary>
        static void Work(Job j)
        {
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                if (j.Stage == 0) Columns(j, true);
                if (j.Pending.Count == 0 || j.Stage == 2) Voxels(j);
            }
            catch (Exception ex) { j.Error = ex; }
            double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * TickMs; j.PrepMs += ms; MsWorker += ms;
            j.Running = false;
        }

        static void Start(Job j)
        {
            j.Running = true;
            try { System.Threading.Tasks.Task.Run(() => Work(j)); }
            catch (Exception ex) { j.Error = ex; j.Running = false; }
        }

        /// <summary>Game thread, every update: the jobs' next steps. True when this update committed a slab.</summary>
        static bool JobStep(System.Diagnostics.Stopwatch sw)
        {
            bool committed = false;
            // the measured costs fade every update (test/IceSim: one slow read, kept as the cost, stopped every read after it -- a deadlock)
            _slabMs = Math.Max(0.05, _slabMs * 0.95); _beginMs = Math.Max(0.05, _beginMs * 0.95);
            for (int k = 0; k < _jobs.Count; k++)
            {
                var j = _jobs[k]; if (j.Running) continue;
                if (j.Error != null || j.St.Planet.Gone)
                {
                    Log.Line("voxel ice: window " + j.W + " not done" + (j.Error != null ? " -- the worker threw: " + j.Error : " (its planet went)"));
                    if (j.Error != null) j.St.Checked.Add(j.Key);
                    Drop(j); k--; continue;
                }
                if (!j.VoxelsDone)
                {   // the pending columns, on this thread, in the budget; then the voxels on the worker
                    if (j.Stage == 2) continue;                                     // (on its way to the worker)
                    long t0 = System.Diagnostics.Stopwatch.GetTimestamp(); j.Stage = 1;
                    while (j.PendingNext < j.Pending.Count && sw.Elapsed.TotalMilliseconds < BudgetMs)
                    {
                        long ck = j.Pending[j.PendingNext++]; int ci = (int)(ck >> 32), cj = (int)(uint)ck;
                        bool pend; j.Cols[ck] = MakeColumn(j, ci, cj, false, out pend);
                    }
                    double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * TickMs; j.ResolveMs += ms; MsResolve += ms;
                    if (j.PendingNext >= j.Pending.Count) { j.Stage = 2; Start(j); }
                    continue;
                }
                if (j.Stage != 3) PlanCommit(j);
                // slabs while the next one, at the cost measured so far, fits the budget; always one if none was committed this update
                while (j.Next <= j.Hi && (!committed || sw.Elapsed.TotalMilliseconds + _slabMs < BudgetMs))
                {
                    double m0 = j.CommitMs; CommitSlab(j); double c = j.CommitMs - m0;
                    if (c > 0.0001) { committed = true; _slabMs = Math.Max(c, _slabMs * 0.9); }
                }
                if (j.Next > j.Hi) { Finish(j); k--; }
                if (committed) break;
            }
            return committed;
        }

        static bool Working() { foreach (var j in _jobs) if (!j.VoxelsDone) return true; return false; }

        /// <summary>TEST ONLY (test/IceSim): one window through the old path (legacy) or the new one (the worker's steps on this thread, the
        /// pending columns, every slab), on Host's planet. Returns the slabs written.</summary>
        internal static int TestWindow(IcePlanet planet, Vector3I w, bool legacy)
        {
            if (_iceIdx < 0) { _now = 0; Update(0); }                          // the materials
            var st = StateOf(planet); var j = Begin(st, Key(w), legacy); if (j == null) return -1;
            Columns(j, !legacy);
            for (int k = 0; k < j.Pending.Count; k++) { long ck = j.Pending[k]; bool pend; j.Cols[ck] = MakeColumn(j, (int)(ck >> 32), (int)(uint)ck, false, out pend); }
            Voxels(j); PlanCommit(j);
            while (j.Next <= j.Hi) CommitSlab(j);
            int slabs = j.Slabs; _jobs.Add(j); Finish(j); return slabs;
        }

        static void Drop(Job j) { _todoKeys.Remove(j.Key ^ j.St.Planet.Id); if (ReferenceEquals(_job, j)) _job = null; _jobs.Remove(j); }

        /// <summary>The commit's plan: the box of the voxels that changed, the slab axis (the window's most level one).</summary>
        static void PlanCommit(Job j)
        {
            j.Stage = 3;
            int x0 = int.MaxValue, y0 = int.MaxValue, z0 = int.MaxValue, x1 = -1, y1 = -1, z1 = -1;
            for (int z = 0; z < j.Sz.Z; z++) for (int y = 0; y < j.Sz.Y; y++) for (int x = 0; x < j.Sz.X; x++)
            {
                int n = j.N(x, y, z); if (j.C[n] == j.C0[n] && j.M[n] == j.M0[n]) continue;
                if (x < x0) x0 = x; if (y < y0) y0 = y; if (z < z0) z0 = z; if (x > x1) x1 = x; if (y > y1) y1 = y; if (z > z1) z1 = z;
            }
            if (x1 < 0) { j.Lo = 1; j.Hi = 0; j.Next = 1; return; }                 // nothing changed: nothing written
            j.BMin = new Vector3I(Math.Max(0, x0 - 1), Math.Max(0, y0 - 1), Math.Max(0, z0 - 1));
            j.BMax = new Vector3I(Math.Min(j.Sz.X - 1, x1 + 1), Math.Min(j.Sz.Y - 1, y1 + 1), Math.Min(j.Sz.Z - 1, z1 + 1));
            double ax = Math.Abs(j.Up.X), ay = Math.Abs(j.Up.Y), az = Math.Abs(j.Up.Z);
            j.Axis = j.Legacy ? 2 : ax <= ay && ax <= az ? 0 : ay <= az ? 1 : 2;   // across the sheet: each slab holds a share of it
            j.Lo = A(j.BMin, j.Axis); j.Hi = A(j.BMax, j.Axis); j.Next = j.Lo;
            // each plane's own changed bounds (the other two axes)
            int na = A(j.Sz, j.Axis); j.PU0 = new int[na]; j.PU1 = new int[na]; j.PV0 = new int[na]; j.PV1 = new int[na];
            for (int a = 0; a < na; a++) { j.PU0[a] = int.MaxValue; j.PU1[a] = -1; j.PV0[a] = int.MaxValue; j.PV1[a] = -1; }
            for (int z = 0; z < j.Sz.Z; z++) for (int y = 0; y < j.Sz.Y; y++) for (int x = 0; x < j.Sz.X; x++)
            {
                int n = j.N(x, y, z); if (j.C[n] == j.C0[n] && j.M[n] == j.M0[n]) continue;
                int a = j.Axis == 0 ? x : j.Axis == 1 ? y : z, u = j.Axis == 0 ? y : x, v = j.Axis == 2 ? y : z;
                if (u < j.PU0[a]) j.PU0[a] = u; if (u > j.PU1[a]) j.PU1[a] = u; if (v < j.PV0[a]) j.PV0[a] = v; if (v > j.PV1[a]) j.PV1[a] = v;
            }
        }

        static int A(Vector3I v, int axis) { return axis == 0 ? v.X : axis == 1 ? v.Y : v.Z; }
        static Vector3I SetA(Vector3I v, int axis, int value) { if (axis == 0) v.X = value; else if (axis == 1) v.Y = value; else v.Z = value; return v; }

        /// <summary>One slab: read again, our changes where nobody else changed the voxel, written from its own buffer, remeshed. Legacy: the
        /// whole window in one write, as before the pass.</summary>
        static void CommitSlab(Job j)
        {
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            Vector3I lo, hi;
            if (j.Legacy) { lo = Vector3I.Zero; hi = j.Sz - 1; j.Next = j.Hi + 1; }
            else
            {
                // planes with no change are skipped; a slab overlaps the one before by a plane (Revale: the face between them meshed with both
                // set); it grows while its box (each plane as wide as its changed voxels and one round) stays under SlabVoxels
                while (j.Next <= j.Hi && j.PU1[j.Next] < 0) j.Next++;
                if (j.Next > j.Hi) return;
                int a0 = j.Next, aw = a0 > j.Lo ? a0 - 1 : a0, a1 = a0;
                int u0 = int.MaxValue, u1 = -1, v0 = int.MaxValue, v1 = -1;
                Action<int> take = a => { if (j.PU1[a] < 0) return; u0 = Math.Min(u0, j.PU0[a]); u1 = Math.Max(u1, j.PU1[a]); v0 = Math.Min(v0, j.PV0[a]); v1 = Math.Max(v1, j.PV1[a]); };
                take(aw); take(a0);
                while (a1 + 1 <= j.Hi)
                {
                    int su0 = u0, su1 = u1, sv0 = v0, sv1 = v1; take(a1 + 1);
                    long svol = (long)(a1 + 1 - aw + 1) * (Math.Min(u1 + 1, MaxU(j)) - Math.Max(u0 - 1, 0) + 1) * (Math.Min(v1 + 1, MaxV(j)) - Math.Max(v0 - 1, 0) + 1);
                    if (svol > SlabVoxels) { u0 = su0; u1 = su1; v0 = sv0; v1 = sv1; break; }
                    a1++;
                }
                u0 = Math.Max(u0 - 1, 0); u1 = Math.Min(u1 + 1, MaxU(j)); v0 = Math.Max(v0 - 1, 0); v1 = Math.Min(v1 + 1, MaxV(j));
                lo = Abc(j.Axis, aw, u0, v0); hi = Abc(j.Axis, a1, u1, v1); j.Next = a1 + 1;
            }
            var planet = j.St.Planet; Vector3I wmin = j.Min + lo, wmax = j.Min + hi;
            var buf = new MyStorageData(); buf.Resize(wmin, wmax); planet.Read(buf, wmin, wmax);
            var BC = buf[MyStorageDataTypeEnum.Content]; var BM = buf[MyStorageDataTypeEnum.Material]; int bx = buf.StepX, by = buf.StepY, bz = buf.StepZ;
            int changed = 0;
            for (int z = lo.Z; z <= hi.Z; z++) for (int y = lo.Y; y <= hi.Y; y++) for (int x = lo.X; x <= hi.X; x++)
            {
                int n = j.N(x, y, z); byte c = j.C[n], m = j.M[n];
                if (c == j.C0[n] && m == j.M0[n]) continue;                          // not ours to change
                int lb = (x - lo.X) * bx + (y - lo.Y) * by + (z - lo.Z) * bz;
                if (BC[lb] == c && BM[lb] == m) continue;                            // so already (the overlap: the slab before wrote it)
                if (BC[lb] != j.C0[n] || BM[lb] != j.M0[n]) { j.Conflicts++; continue; }   // changed since Begin: left as it is
                BC[lb] = c; BM[lb] = m; changed++;
            }
            if (changed == 0) { double m0 = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * TickMs; j.CommitMs += m0; MsCommit += m0; return; }   // nothing left to change here: no write, no remesh
            planet.Write(buf, wmin, wmax);
            var bs = hi - lo + 1; long vol = (long)bs.X * bs.Y * bs.Z; j.Remesh += vol; RemeshVoxels += vol;
            double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * TickMs;
            if (vol > 0 && !j.Legacy) _msPerVoxel = 0.8 * _msPerVoxel + 0.2 * (ms / vol);
            j.CommitMs += ms; MsCommit += ms; j.Slabs++; Slabs++; j.WorstSlab = Math.Max(j.WorstSlab, ms); WorstSlabMs = Math.Max(WorstSlabMs, ms);
        }

        static int MaxU(Job j) { return (j.Axis == 0 ? j.Sz.Y : j.Sz.X) - 1; }
        static int MaxV(Job j) { return (j.Axis == 2 ? j.Sz.Y : j.Sz.Z) - 1; }
        /// <summary>The job coordinates of (axis value a, u, v): u is x (or y when the axis is x), v is z (or y when the axis is z).</summary>
        static Vector3I Abc(int axis, int a, int u, int v) { return axis == 0 ? new Vector3I(a, u, v) : axis == 1 ? new Vector3I(u, a, v) : new Vector3I(u, v, a); }

        static bool SlabChanged(Job j, int a0, int a1)
        {
            for (int z = j.BMin.Z; z <= j.BMax.Z; z++) for (int y = j.BMin.Y; y <= j.BMax.Y; y++) for (int x = j.BMin.X; x <= j.BMax.X; x++)
            {
                int a = j.Axis == 0 ? x : j.Axis == 1 ? y : z; if (a < a0 || a > a1) continue;
                int n = j.N(x, y, z); if (j.C[n] != j.C0[n] || j.M[n] != j.M0[n]) return true;
            }
            return false;
        }

        /// <summary>A job done: the window's bookkeeping and its log line.</summary>
        static void Finish(Job j)
        {
            var st = j.St;
            foreach (var kv in j.Holed) { Column c; if (j.HoleCols.TryGetValue(kv.Key, out c) && !double.IsNaN(c.Mean)) IceHoles.Open(kv.Value, j.HoledAt, c.Mean, c.Lat, c.Tf, c.HolePoint); }
            foreach (var k in j.Forget) IceHoles.Forget(k);
            Conflicts += j.Conflicts; Reshaped += j.Reshaped; Placed += j.Made; Melted += j.Melted; RemeshFull += (long)Win * Win * Win;
            if (j.WantCols > 0) { if (st.Iced.Add(j.Key)) { WindowsIced++; Version++; } }
            else { if (st.Iced.Remove(j.Key)) { WindowsMelted++; Version++; } st.Checked.Add(j.Key); if (!j.AnyWater && !j.LakeFrozen) st.Done.Add(j.Key); }
            double total = j.BeginMs + j.ResolveMs + j.CommitMs;
            Windows++; WindowMs += (total - WindowMs) / Math.Min(Windows, 100); WorstWindowMs = Math.Max(WorstWindowMs, total);
            if (j.Made > 0 || j.Melted > 0 || j.Reshaped > 0)
                Log.Line("voxel ice: window " + j.W + " on " + st.Planet.Name + " -- " + j.Made + " voxels made ice, " + j.Melted + " taken away, " + j.Reshaped + " reshaped" + (j.Conflicts > 0 ? ", " + j.Conflicts + " left (changed while it ran)" : "") + "; "
                       + j.Cols.Count + " columns asked (" + j.Pending.Count + " on the game thread), " + j.WantCols + " under ice; " + j.PrepMs.ToString("0.0") + " ms off the game thread, read " + j.BeginMs.ToString("0.0") + " ms, "
                       + j.CommitMs.ToString("0.0") + " ms committed in " + j.Slabs + " slab(s) (the sum, over updates; the longest " + j.WorstSlab.ToString("0.0") + " ms), " + j.Remesh + " voxels remeshed");
            Drop(j);
        }

        /// <summary>The ground's slope at q (m/m), by the planet's surface 1 m each way.</summary>
        static double Slope(IcePlanet surf, Vector3D q, Vector3D centre, Vector3D e1, Vector3D e2)
        {
            Vector3D b = q - centre;                                            // (no closure: the worker's garbage, test/IceSim's GC pauses)
            double gx = (surf.Height(Vector3D.Normalize(b + e1)) - surf.Height(Vector3D.Normalize(b - e1))) * 0.5, gy = (surf.Height(Vector3D.Normalize(b + e2)) - surf.Height(Vector3D.Normalize(b - e2))) * 0.5;
            return Math.Sqrt(gx * gx + gy * gy);
        }

        /// <summary>The lake beside a window (for its dry columns): the nearest of 9 samples 10 m apart round its middle that is water --
        /// frozen tile water (true), or open (false, its level kept so shove there melts); none: level NaN.</summary>
        static bool WindowLake(Job jb, out double level, out double freeboard)
        {
            level = double.NaN; freeboard = 0; bool frozen = false; double best = double.MaxValue;
            for (int j = -1; j <= 1; j++) for (int i = -1; i <= 1; i++)
            {
                var q = jb.Mid + jb.E1 * (10 * i) + jb.E2 * (10 * j); WaterSample s;
                if (!(!NoFastPath && jb.Lakes.Count > 0 && WaterBody.AtTiles(jb.Lakes, q, out s))) s = HydroLink.At(q);
                ColumnsAsked++;
                if (!s.Hit) continue;
                double d = i * i + j * j; if (d >= best) continue;
                best = d; level = s.SurfaceRadius; frozen = IceWater(s); freeboard = frozen ? s.IceTop - s.SurfaceRadius : 0;
            }
            return frozen;
        }

        /// <summary>A grid on frozen water: resting on the crust (its lowest point within a metre over the top), its mass against Gold's
        /// load of the real ice; past it, the ice under it goes (its voxels in its box and a metre round).</summary>
        static void Load(IMyCubeGrid g, WaterSample s, double dt)
        {
            var box = g.WorldAABB; Vector3D up = s.Up;
            double ext = Math.Abs(box.HalfExtents.X * up.X) + Math.Abs(box.HalfExtents.Y * up.Y) + Math.Abs(box.HalfExtents.Z * up.Z);
            double lowest = (box.Center - s.Centre).Length() - ext;
            if (lowest - s.IceTop > 1.0 || lowest < s.IceTop - 1.5) { _parked.Remove(g.EntityId); return; }
            double parked; _parked.TryGetValue(g.EntityId, out parked);
            parked = g.Physics.LinearVelocity.LengthSquared() < 0.04 ? parked + dt : 0; _parked[g.EntityId] = parked;
            double mass = g.Physics.Mass;
            var planet = Host.PlanetAt(box.Center); if (planet == null || planet.Gone) return;
            // 2026-10-29 the ice under it, here (IceShape.Thickness: thinner over springs and round gas holes, +-10% in patches)
            Vector3D dir = Vector3D.Normalize(box.Center - s.Centre);
            double hHere = IceShape.Thickness(dir * s.SurfaceRadius, dir, s.SurfaceRadius - planet.Height(dir), s.Ice);
            double hNew = IceHoles.Count > 0 ? IceHoles.NewIce(ColumnKeyAt(planet, s.Centre + dir * (s.IceTop - 1), s.SurfaceRadius), Host.WorldSeconds, Host.DayLength) : double.NaN;
            if (!double.IsNaN(hNew)) hHere = Math.Min(hHere, hNew);          // an old hole: only its new ice holds
            var shL = s.Owner != null ? s.Owner.Sheet : null; double rot = shL != null && shL.IceStage == HopelessWorlds.IceSeason.Spring ? shL.IceRot : 0;
            if (!Breaks(mass, hHere, parked, rot)) return;
            var lb = g.PositionComp.LocalAABB; lb.Inflate(1f);
            var obb = new MyOrientedBoundingBoxD((BoundingBoxD)lb, g.WorldMatrix);
            var wb = obb.GetAABB(); wb.Inflate(MinThick + IceModel.MaxThick);    // the crust under it, all of it
            Vector3D corner = planet.Corner;
            Vector3I min = Vector3I.Floor(wb.Min - corner), max = Vector3I.Ceiling(wb.Max - corner);
            min = Vector3I.Max(min, Vector3I.Zero); max = Vector3I.Min(max, planet.Size - 1);
            if (_data == null) _data = new MyStorageData();
            _data.Resize(min, max);
            planet.Read(_data, min, max);
            int cut = 0; byte ice = (byte)_iceIdx; var sz = max - min + 1; var st = StateOf(planet);
            var mask = new bool[sz.X * sz.Y * sz.Z];                           // 2026-10-29: which went, for the players (WaterNet BREAK)
            for (int z = 0; z < sz.Z; z++) for (int y = 0; y < sz.Y; y++) for (int x = 0; x < sz.X; x++)
            {
                var v = new Vector3I(x, y, z); Vector3D p = corner + (Vector3D)(min + v);
                if (_data.Content(ref v) == 0 || (!_ours[_data.Material(ref v)] && _data.Material(ref v) != (byte)_oldIdx)) continue;
                // the column under the grid, its box and a metre round: the voxel, or a point straight over it within the crust's depth, in the box
                bool under = false;
                for (double t = 0; t <= MinThick + IceModel.MaxThick + 0.01 && !under; t += 0.5) { var q = p + s.Up * t; under = obb.Contains(ref q); }
                if (!under) continue;
                Vector3D rel = p - s.Centre; double r = rel.Length();
                if (r < planet.Height(rel / r) + 0.5) continue;
                _data.Content(ref v, 0); cut++; mask[x + sz.X * (y + sz.Y * z)] = true;
                // 2026-10-29 the broken ice refreezes from nothing (IceHoles), from now
                var shB = s.Owner != null ? s.Owner.Sheet : null;
                if (shB != null && shB.MeanAt != null) { var ud = rel / r; IceHoles.Open(ColumnKeyAt(planet, p, s.SurfaceRadius), Host.WorldSeconds, shB.MeanAt(ud), HopelessWorlds.IceSeason.Lat(ud.Y), shB.IceSalt ? IceModel.SeaFreeze : Liquids.Of(shB.IceKind).FreezeC, ud * s.SurfaceRadius); }
            }
            if (cut == 0) return;
            planet.Write(_data, min, max);
            WaterNet.SendBreak(box.Center, min, max, mask);
            Broken += cut; _parked.Remove(g.EntityId);
            Log.Line("voxel ice: BROKE under '" + g.DisplayName + "' -- " + mass.ToString("0") + " kg" + (parked >= ParkSeconds ? " parked " + (parked / 3600).ToString("0.0") + " h (counts double)" : "") + " on " + (hHere * 100).ToString("0") + " cm of ice here (the lake's " + (s.Ice * 100).ToString("0") + " cm" + (rot > 0 ? ", candled " + (rot * 100).ToString("0") + " %" : "") + "), which holds " + HopelessWorlds.IceSeason.Capacity(hHere, rot).ToString("0") + " kg (Gold); " + cut + " voxels gone");
        }
    }
}
