// SEA ICE ON WATER'S BODIES (stage 3, 2026-10-21). Owner: "seas and oceans at polar regions can also have those features";
// the Earth-accurate spec: "Sea ice: frozen ocean surface". CHOSEN, as proposed in the vault ("start with a static seasonal
// sea-ice cover; drifting floes and leads as a later step"):
//   - each cell of a manifest body's tile carries the cover its place's climate keeps: the manifest's mean temperature there
//     (moved by the lapse rate to the water's height) below the liquid's freezing point gives Ashton's winter of ice
//     (IceModel.Initial, HopelessWorlds.IceLook.Cover) -- the far sea's rule in Hydro, so the cover is the same out to the
//     horizon. The sea freezes at -1.92 C where it is salt; methane keeps no floating ice (its solid sinks).
//   - drawn over the water by the shared shader's ice branch (IceLook.Tri), raised by its freeboard on the body's own density.
//   - walkable: invisible static boxes of 4 m under the player (and grids near) where it is at least 10 cm thick, broken
//     where a load passes Gold's safe load -- Hydro's IceSolid, on Water's tiles.
// 2026-10-29: the cover follows OUR seasons (worlds/IceSeason; SeaIce.Live), not Hopeless Volumetrics' air (owner).
// Not yet: floes and leads.
using System;
using System.Collections.Generic;
using Sandbox.ModAPI;
using VRage.Game.Entity;
using VRage.Game.ModAPI;
using VRage.ModAPI;
using VRageMath;
using HopelessWorlds;

namespace HopelessWater
{
    internal static class SeaIce
    {
        internal static bool Off = !IceModel.Enabled;          // 2026-10-26: ice given up for now (IceModel.Enabled)

        /// <summary>Game-free: a built tile's cover per cell (m; 0 where dry or too warm), from its body's climate.
        /// meanAt(dir) is the climate's mean temperature (C) at the water's height there, or NaN where the manifest has none.
        /// 2026-10-29: on day (the day of the year, IceSeason; NaN: no date -- the climate's winter cover, IceLook.Cover) the season's ice
        /// there (IceSeason: Ashton and Bilello through the year at the cell's mean, latitude and depth).</summary>
        internal static float[] Cover(SheetLake L, byte kind, bool salt, Func<Vector3D, double> meanAt, out int iced) { return Cover(L, kind, salt, meanAt, double.NaN, out iced); }
        internal static float[] Cover(SheetLake L, byte kind, bool salt, Func<Vector3D, double> meanAt, double day, out int iced)
        {
            iced = 0;
            if (Off) return null;                                  // no ice: no cover array at all
            int n = L.Grid.N; var ice = new float[n * n];
            L.IceKind = kind; L.IceSalt = salt; L.MeanAt = meanAt; L.IceDay = day;
            if (!Liquids.Of(kind).FloatingIce) return ice;
            if (!double.IsNaN(day))
            {   // the season at the tile's middle: its stage and how far it has candled (VoxelIce's materials and loads)
                var up = L.Grid.Up; var c = IceSeason.Cover(kind, salt, meanAt(up), IceSeason.Lat(up.Y), day, Math.Max(0.1, L.MaxDepth));
                L.IceStage = c.Stage; L.IceRot = c.Rot; L.IceFrozenDays = c.DaysFrozen;
            }
            for (int y = 0; y < n; y++) for (int x = 0; x < n; x++)
            {
                int i = x + n * y; if (!L.Wet[i]) continue;
                var d = L.Grid.Dir(x + .5, y + .5);
                double mean = meanAt(d);
                if (double.IsNaN(mean)) continue;
                double dep = L.Level - L.Ground[i];
                double h = double.IsNaN(day) ? IceLook.Cover(kind, salt, mean, dep) : IceSeason.Cover(kind, salt, mean, IceSeason.Lat(d.Y), day, dep).H;
                if (h >= IceModel.MinShow) { ice[i] = (float)h; iced++; }
            }
            return ice;
        }

        /// <summary>2026-10-29 the day of the year now (IceSeason.Today), set once a second on the game thread (Live) for every reader.</summary>
        internal static double Today = double.NaN;
        /// <summary>2026-10-29 (owner): grids frozen into the ice -- Water's voxel crust (VoxelIce) or its solid slabs (SeaIceSolid) -- are
        /// static while the ice holds them (worlds/FrozenGrids; the world's file HopelessWater.frozengrids).</summary>
        internal static readonly FrozenGrids FrozenIn = new FrozenGrids("Hopeless Water");
        /// <summary>2026-10-29 how far spring has candled a tile's ice (0 outside spring): the drawn ice turns grey (IceLook.Tri).</summary>
        internal static double Rot(SheetLake L) { return L != null && L.IceStage == IceSeason.Spring && !double.IsNaN(L.IceDay) ? L.IceRot : 0; }
        internal static int SeasonEpoch;                            // bumped when a tile's ice changes its look (VoxelIce lays its windows again)
        internal static string LiveNote = "not run"; static int _liveTicks;
        static readonly System.Collections.Concurrent.ConcurrentQueue<Action> _laid = new System.Collections.Concurrent.ConcurrentQueue<Action>();
        internal const double RelayDays = 0.05;                     // a tile's cover is laid again when the season has moved this far (an hour of a day)

        /// <summary>2026-10-29 (owner: "We won't be using hopeless volumetrics for the seasons. This needs to be part of the water and hydro
        /// plugins themselves"): OUR seasons. Once a second on the game thread: today's date; each body tile whose cover is RelayDays old is
        /// laid again for today on a worker (Cover: the same function, the same answer on every machine), then swapped in here.</summary>
        internal static void Live(List<Site> sites, Vector3D player)
        {
            try { var ses0 = MyAPIGateway.Session; if (ses0 != null) FrozenIn.Tick(ses0.CurrentPath, ses0.ElapsedPlayTime.TotalSeconds); } catch (Exception) { }
            if (Off) return;
            Today = IceSeason.Today(); double today = Today;
            Action a; int swapped = 0; while (_laid.TryDequeue(out a)) { a(); swapped++; }
            if (double.IsNaN(today)) { LiveNote = "no date (no session)"; return; }
            int tiles = 0, queued = 0; double thick = 0; string stage = null;
            foreach (var s in sites)
            {
                var L = s.Lake; if (L == null || s.Body < -1 || L.Wet == null || L.MeanAt == null || !Liquids.Of(s.Liquid).FloatingIce) continue;
                tiles++;
                if (L.IceCells > 0 && L.Ice != null) { thick = Math.Max(thick, L.IceLive); if (stage == null) stage = IceSeason.StageNames[L.IceStage]; }
                if (L.IceBusy) continue;
                double dayL = SeasonDemo.DayFor(L, today);   // 2026-11-02 the season demo warps one tile's date; every other tile: today
                double age = double.IsNaN(L.IceDay) ? double.PositiveInfinity : Math.Abs(dayL - L.IceDay); if (age > IceSeason.YearDays / 2) age = IceSeason.YearDays - age;
                if (age < RelayDays) continue;
                L.IceBusy = true; queued++;
                var LL = L; byte kind = L.IceKind; bool salt = L.IceSalt; var meanAt = L.MeanAt; double layDay = dayL;
                System.Threading.Tasks.Task.Run(() =>
                {
                    float[] ice = null; int iced = 0; Exception err = null;
                    var probe = new SheetLake { Grid = LL.Grid, Wet = LL.Wet, Ground = LL.Ground, Level = LL.Level, MaxDepth = LL.MaxDepth };
                    try { ice = Cover(probe, kind, salt, meanAt, layDay, out iced); } catch (Exception ex) { err = ex; }
                    _laid.Enqueue(() =>
                    {
                        LL.IceBusy = false;
                        if (err != null) { Log.Line("sea ice: a tile's season could not be laid -- " + err.Message); LL.IceDay = layDay; return; }
                        // the surface's look follows the season in steps (VoxelIce lays its windows again when SeasonEpoch moves): the stage, the
                        // snow's coming in tenths, the candling in tenths, the ice going or coming
                        bool look = LL.IceStage != probe.IceStage || (LL.IceCells > 0) != (iced > 0) || (int)(Math.Min(1, LL.IceFrozenDays / IceSeason.NewDays) * 10) != (int)(Math.Min(1, probe.IceFrozenDays / IceSeason.NewDays) * 10) || (int)(LL.IceRot * 10) != (int)(probe.IceRot * 10);
                        LL.Ice = ice; LL.IceCells = iced; LL.IceDay = layDay; LL.IceStage = probe.IceStage; LL.IceRot = probe.IceRot; LL.IceFrozenDays = probe.IceFrozenDays;
                        if (look) SeasonEpoch++;
                        double mx = 0; if (ice != null) foreach (var v in ice) if (v > mx) mx = v; LL.IceLive = mx; LL.IceVersion++;
                    });
                });
            }
            if (++_liveTicks % 60 == 0) Log.Line("PROBE (our own seasons for the ice): " + LiveNote);
            LiveNote = "our own seasons: " + IceSeason.Date(today) + (stage != null ? ", " + stage : "") + "; " + tiles + " body tile(s), thickest " + (thick * 100).ToString("0.0") + " cm; "
                     + queued + " laid again this second, " + swapped + " swapped in; " + IceSeason.Cached + " years kept";
        }

        internal static double DayLengthSeconds()
        {
            try { var st = MyAPIGateway.Session != null ? MyAPIGateway.Session.SessionSettings : null; if (st != null && st.EnableSunRotation && st.SunRotationIntervalMinutes > 0.1f) return st.SunRotationIntervalMinutes * 60.0; }
            catch (Exception) { }
            return 86400;
        }

        /// <summary>2026-10-28: is this body tile frozen over (at least half its water under a walkable crust)? Then it has no waves of
        /// its own -- no wind reaches water under ice -- and its waves are not built or summed (MovingSurface, GpuWater, the FFTs).
        /// Cached per ice version.</summary>
        internal static bool Frozen(SheetLake L)
        {
            if (Off || L == null || L.Ice == null || L.IceCells == 0 || L.WetCells <= 0) return false;
            FrozenMemo f;
            if (_frozen.TryGetValue(L, out f) && f.Version == L.IceVersion && f.Cells == L.IceCells) return f.Is;
            int n = 0; var ice = L.Ice; for (int i = 0; i < ice.Length; i++) if (ice[i] >= IceModel.Walkable) n++;
            f = new FrozenMemo { Version = L.IceVersion, Cells = L.IceCells, Is = FrozenOver(n, L.WetCells) };
            _frozen.Remove(L); _frozen.Add(L, f);
            return f.Is;
        }
        /// <summary>Game-free: n walkable cells of wet: frozen over at half (CHOSEN).</summary>
        internal static bool FrozenOver(int walkable, int wet) { return wet > 0 && walkable * 2 >= wet; }
        sealed class FrozenMemo { public int Version, Cells; public bool Is; }
        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SheetLake, FrozenMemo> _frozen = new System.Runtime.CompilerServices.ConditionalWeakTable<SheetLake, FrozenMemo>();

        /// <summary>The ice under a lake-relative world offset (grid lookup; 0 off the tile or open).</summary>
        internal static double At(SheetLake L, Vector3D rel)
        {
            var ice = L.Ice; if (ice == null || L.IceCells == 0) return 0;
            var uv = L.Grid.UV(rel); int n = L.Grid.N, x = (int)Math.Floor(uv.X), y = (int)Math.Floor(uv.Y);
            if (x < 0 || y < 0 || x >= n || y >= n) return 0;
            return ice[x + n * y];
        }

        /// <summary>Game-free: ice this thick at a triangle's corners hides the water under it (the shader draws it opaque).</summary>
        internal static bool HidesWater(double h0, double h1, double h2) { return Math.Min(h0, Math.Min(h1, h2)) >= IceLook.Opaque; }

        /// <summary>The density the ice floats on: the salt sea's 1025, else the liquid's own.</summary>
        internal static double Density(WaterLake lake) { return lake.Salt ? 1025 : Liquids.Of(lake.Liquid).Density; }

        /// <summary>The ice at the three corners, without drawing. False when the triangle has none.
        /// The worker calls this. The game thread is the only caller of Tri.</summary>
        internal static bool Sample(WaterLake lake, Vector3D p0, Vector3D p1, Vector3D p2, out Vector3D a, out Vector3D b, out Vector3D c, out Vector3 u0, out Vector3 u1, out Vector3 u2, out double h0, out double h1, out double h2)
        {
            a = p0; b = p1; c = p2; u0 = Vector3.Up; u1 = Vector3.Up; u2 = Vector3.Up; h0 = h1 = h2 = 0;
            var L = lake.Sheet; if (Off || L == null || L.Ice == null || L.IceCells == 0) return false;
            Vector3D r0 = p0 - lake.Centre, r1 = p1 - lake.Centre, r2 = p2 - lake.Centre;
            h0 = At(L, r0); h1 = At(L, r1); h2 = At(L, r2);
            if (h0 + h1 + h2 < 3 * IceModel.MinShow) return false;
            double lv = L.Grid.R0 + L.Level;
            u0 = (Vector3)Vector3D.Normalize(r0); u1 = (Vector3)Vector3D.Normalize(r1); u2 = (Vector3)Vector3D.Normalize(r2);
            a = lake.Centre + (Vector3D)u0 * lv; b = lake.Centre + (Vector3D)u1 * lv; c = lake.Centre + (Vector3D)u2 * lv;
            return true;
        }

        /// <summary>Drawing, from MovingSurface.EmitTri: the ice over one water triangle. Returns 0 none, 1 ice the water shows
        /// through (draw the water too), 2 opaque ice (IceLook.Opaque at every corner: the water under it is not drawn).</summary>
        internal static int Tri(WaterLake lake, Vector3D eye, Vector3D p0, Vector3D p1, Vector3D p2)
        {
            var L = lake.Sheet; if (Off || L == null || L.Ice == null || L.IceCells == 0) return 0;
            if (VoxelIce.Covers(p0)) return 0;                     // 2026-10-28: voxel ice there draws itself; the water under it is drawn
            Vector3D r0 = p0 - lake.Centre, r1 = p1 - lake.Centre, r2 = p2 - lake.Centre;
            double h0 = At(L, r0), h1 = At(L, r1), h2 = At(L, r2);
            if (h0 + h1 + h2 < 3 * IceModel.MinShow) return 0;
            // the ice's still top: on the still level, not the waves (a cover damps them), up each corner's own radial
            double lv = L.Grid.R0 + L.Level;
            Vector3 u0 = (Vector3)Vector3D.Normalize(r0), u1 = (Vector3)Vector3D.Normalize(r1), u2 = (Vector3)Vector3D.Normalize(r2);
            long tq = FrameProbe.Now();
            IceLook.Tri(eye, lake.Centre + (Vector3D)u0 * lv, lake.Centre + (Vector3D)u1 * lv, lake.Centre + (Vector3D)u2 * lv, u0, u1, u2, h0, h1, h2, 0, Rot(L), Emitter.Material(Liquids.WaterKind), Density(lake));
            FrameProbe.Add("surface: ice triangles (IceLook.Tri)", tq);
            return HidesWater(h0, h1, h2) ? 2 : 1;
        }
    }

    /// <summary>Walkable sea ice: Hydro's IceSolid on Water's tiles -- 4 m static boxes under the player and grids near, where
    /// the cover is walkable; broken (opened 1 m round the load) where a load passes Gold's.</summary>
    internal static class SeaIceSolid
    {
        const double Tile = 4, Reach = 24, GridReach = 120; const int MaxSlabs = 400;
        sealed class Slab { public MyEntity E; public double H, Seen; }
        static readonly Dictionary<long, Slab> _slabs = new Dictionary<long, Slab>();
        static readonly HashSet<long> _want = new HashSet<long>(); static readonly List<long> _drop = new List<long>();
        static WaterLake _for; static double _next;
        internal static int Made, Breaks, Failed; static string _fault;

        internal static string Describe() { return "sea ice: " + _slabs.Count + " slabs, " + Made + " made, " + Breaks + " breaks" + (_fault != null ? " (FAULT: " + _fault + ")" : "") + "; " + IceLook.Drawn + " ice triangles drawn"; }

        internal static void Clear() { foreach (var s in _slabs.Values) Remove(s); _slabs.Clear(); _for = null; }

        /// <summary>Game thread, every update.</summary>
        internal static void Update(double now)
        {
            if (SeaIce.Off || _fault != null) { if (_slabs.Count > 0) Clear(); return; }
            if (now < _next && now > _next - 5) return; _next = now + 0.25;
            var ses = MyAPIGateway.Session; if (ses == null) return;
            var player = ses.Player != null && ses.Player.Character != null ? (IMyEntity)ses.Player.Character : ses.ControlledObject != null ? ses.ControlledObject.Entity : null;
            if (player == null) { if (_slabs.Count > 0) Clear(); return; }
            Vector3D at = player.GetPosition();
            // the body under the player that carries ice (its column, or within the reach of one)
            WaterLake lake = null;
            foreach (var l in WaterBody.All)
                if (l.Sheet != null && l.Sheet.Ice != null && l.Sheet.IceCells > 0 && SeaIce.At(l.Sheet, at - l.Centre) > 0) { lake = l; break; }
            if (!ReferenceEquals(lake, _for)) { Clear(); _for = lake; }
            if (lake == null) return;
            _want.Clear();
            Want(lake, at, Reach);
            Load(lake, player, player.Physics != null ? (double)player.Physics.Mass : 100);
            var sphere = new BoundingSphereD(at, GridReach);
            foreach (var e in MyAPIGateway.Entities.GetEntitiesInSphere(ref sphere))
            {
                var g = e as IMyCubeGrid; if (g == null || g.Physics == null || g.MarkedForClose) continue;
                // 2026-10-29 (owner): frozen into the slabs: static while they hold it (FrozenGrids), else they push it ("clang")
                var box = g.WorldAABB; var fz = SeaIce.FrozenIn;
                double hU = SeaIce.At(lake.Sheet, box.Center - lake.Centre);
                if (fz.Ours(g.EntityId))
                {
                    if (!g.IsStatic) fz.Release(g);
                    else if (hU < IceModel.Walkable) fz.Thaw(g, "the slab ice round it has melted or broken");
                    continue;
                }
                if (g.IsStatic) continue;
                Want(lake, box.Center, box.HalfExtents.Length() + 4);
                if (hU >= IceModel.Walkable && !fz.WasReleased(g.EntityId))
                {
                    double top = lake.Sheet.Grid.R0 + lake.Sheet.Level + IceModel.Freeboard(hU, SeaIce.Density(lake)), lo, hi, sp;
                    FrozenGrids.Extent(g, lake.Centre, out lo, out hi, out sp);
                    if (FrozenGrids.InIce(lo, hi, top, top - Math.Max(0.1, hU), sp)) { fz.Freeze(g, (hU * 100).ToString("0") + " cm of slab ice round its hull"); continue; }
                }
                else if (hU < IceModel.Walkable) fz.Unrelease(g.EntityId);
                Load(lake, g, g.Physics.Mass);
            }
            foreach (long t in _want)
            {
                double h = TileIce(lake, t); if (h < IceModel.Walkable) continue;
                Slab s;
                if (_slabs.TryGetValue(t, out s)) { s.Seen = now; if (Math.Abs(s.H - h) > 0.02) { Remove(s); _slabs.Remove(t); s = null; } }
                if (s == null && _slabs.Count < MaxSlabs) { s = Make(lake, t, h); if (s != null) { s.Seen = now; _slabs[t] = s; } }
            }
            _drop.Clear();
            foreach (var kv in _slabs) if (now - kv.Value.Seen > 3 || TileIce(lake, kv.Key) < IceModel.Walkable) _drop.Add(kv.Key);
            foreach (long t in _drop) { Remove(_slabs[t]); _slabs.Remove(t); }
        }

        // tiles are Tile m squares on the body's grid plane: (tx, ty) packed in a long
        static long Key(int tx, int ty) { return ((long)tx << 32) ^ (uint)ty; }
        static void Unkey(long k, out int tx, out int ty) { tx = (int)(k >> 32); ty = (int)(uint)k; }
        static Vector2D Plane(WaterLake lake, Vector3D p) { var g = lake.Sheet.Grid; var uv = g.UV(p - lake.Centre); return new Vector2D(uv.X * g.Cell, uv.Y * g.Cell); }

        static void Want(WaterLake lake, Vector3D p, double radius)
        {
            var q = Plane(lake, p); int r = (int)Math.Ceiling(radius / Tile), tx = (int)Math.Floor(q.X / Tile), ty = (int)Math.Floor(q.Y / Tile);
            for (int j = ty - r; j <= ty + r; j++) for (int i = tx - r; i <= tx + r; i++) _want.Add(Key(i, j));
        }

        /// <summary>The thinnest ice under a tile's four corners (0 where any is open or dry).</summary>
        static double TileIce(WaterLake lake, long k)
        {
            int tx, ty; Unkey(k, out tx, out ty); var L = lake.Sheet; var g = L.Grid; double h = double.MaxValue;
            for (int c = 0; c < 4; c++)
            {
                double u = (tx + (c & 1) * 0.999) * Tile / g.Cell, v = (ty + (c >> 1) * 0.999) * Tile / g.Cell;
                int x = (int)Math.Floor(u), y = (int)Math.Floor(v), n = g.N;
                if (x < 0 || y < 0 || x >= n || y >= n || !WaterBody.Covered(L, u, v)) return 0;
                h = Math.Min(h, L.Ice[x + n * y]);
            }
            return h == double.MaxValue ? 0 : h;
        }

        static Slab Make(WaterLake lake, long k, double h)
        {
            try
            {
                int tx, ty; Unkey(k, out tx, out ty); var L = lake.Sheet; var g = L.Grid;
                Vector3D up = g.Dir((tx + 0.5) * Tile / g.Cell, (ty + 0.5) * Tile / g.Cell);
                double top = g.R0 + L.Level + IceModel.Freeboard(h, SeaIce.Density(lake)), thick = Math.Max(0.1, h);
                Vector3D centre = lake.Centre + up * (top - thick * 0.5);
                Vector3D fwd = Vector3D.Normalize(Vector3D.Reject(g.E2, up));
                var wm = MatrixD.CreateWorld(centre, fwd, up);
                var e = new MyEntity();
                e.Init(null, null, null, null, null);
                e.Save = false; e.SyncFlag = false; e.Render.Visible = false;
                e.Flags |= VRage.ModAPI.EntityFlags.IsNotGamePrunningStructureObject;
                e.PositionComp.SetWorldMatrix(ref wm);
                Sandbox.Game.Entities.MyEntities.Add(e);
                var half = new Vector3((float)(Tile * 0.5), (float)(thick * 0.5), (float)(Tile * 0.5));
                var settings = MyAPIGateway.Physics.CreateSettingsForPhysics(e, wm, Vector3.Zero, 0f, 0f, 13, VRage.Game.Components.RigidBodyFlag.RBF_STATIC, false, null);
                MyAPIGateway.Physics.CreateBoxPhysics(settings, half, 0f);
                Made++;
                return new Slab { E = e, H = h };
            }
            catch (Exception ex) { Failed++; _fault = ex.Message; Log.Line("sea ice: a solid slab could not be made (solid sea ice OFF): " + ex); return null; }
        }

        static void Remove(Slab s) { try { if (s != null && s.E != null && !s.E.Closed) s.E.Close(); } catch (Exception) { } }

        /// <summary>A load resting on the ice that outweighs Gold's safe load of the thinnest ice under it breaks it: the cover
        /// opens under it and a metre round (its cells, for this tile's life), the slabs there go.</summary>
        static void Load(WaterLake lake, IMyEntity e, double mass)
        {
            if (e == null || mass <= 0) return;
            var L = lake.Sheet; var g = L.Grid; var box = e.WorldAABB;
            var q = Plane(lake, box.Center); double ext = Math.Max(box.HalfExtents.X, Math.Max(box.HalfExtents.Y, box.HalfExtents.Z));
            int n = g.N, r = (int)Math.Ceiling(ext / g.Cell), x0 = (int)Math.Floor(q.X / g.Cell), y0 = (int)Math.Floor(q.Y / g.Cell);
            double thin = double.MaxValue, top = double.NegativeInfinity;
            for (int y = Math.Max(0, y0 - r); y <= Math.Min(n - 1, y0 + r); y++) for (int x = Math.Max(0, x0 - r); x <= Math.Min(n - 1, x0 + r); x++)
            {
                float h = L.Ice[x + n * y]; if (h < IceModel.Walkable) continue;
                thin = Math.Min(thin, h); top = Math.Max(top, g.R0 + L.Level + IceModel.Freeboard(h, SeaIce.Density(lake)));
            }
            if (thin == double.MaxValue) return;
            Vector3D upAt = Vector3D.Normalize(box.Center - lake.Centre);
            double lowest = (box.Center - lake.Centre).Length() - Math.Abs(Vector3D.Dot(box.HalfExtents, new Vector3D(Math.Abs(upAt.X), Math.Abs(upAt.Y), Math.Abs(upAt.Z))));
            if (lowest - top > 0.6 || mass <= IceModel.Capacity(thin)) return;
            // it breaks: the cells under the load (32 m cells hold a hole of the load's size and a metre round, at least one cell)
            int rr = (int)Math.Ceiling((ext + 1) / g.Cell);
            for (int y = Math.Max(0, y0 - rr + 1); y <= Math.Min(n - 1, y0 + rr - 1); y++) for (int x = Math.Max(0, x0 - rr + 1); x <= Math.Min(n - 1, x0 + rr - 1); x++)
                if (L.Ice[x + n * y] > 0) { L.Ice[x + n * y] = 0; }
            Breaks++;
            Log.Line("sea ice: BROKE under " + mass.ToString("0") + " kg (" + (thin * 100).ToString("0") + " cm holds " + IceModel.Capacity(thin).ToString("0") + " kg, Gold)");
            _drop.Clear(); foreach (var kv in _slabs) if (TileIce(lake, kv.Key) < IceModel.Walkable) _drop.Add(kv.Key);
            foreach (long t in _drop) { Remove(_slabs[t]); _slabs.Remove(t); }
        }
    }
}
