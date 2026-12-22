// WHERE THE WATER IS SIMULATED: a square of columns laid on the planet, and the ground under each.
//
// The square is a tangent plane at the anchor, N x N columns of Dx metres. Column (i, j) is the ray
// from the planet's centre through the plane point at its centre; heights along it are measured as
// radius minus the reference radius R0, so equal heights are equal distances from the centre -- the
// planet's curvature (0.14 m over 128 m on a 60 km planet) is in the numbers, and water levels out
// along the real equipotential, not along the flat plane.
//
// THE GROUND IS READ WHERE THE WATER NEEDS IT (0.2.0). 0.1.x read the whole square at once over a height
// range taken from the planet's surface function: 15 s on the first run, and on the second 68.6 s with
// 2256 columns "bottomless" -- the owner's terrain is not where the generator's function says (it is
// shaped after generation), and a bottomless column was given the bottom of the read as its bed: a false
// pit. Now:
//   - the square is cut into tiles of 32 x 32 columns; a tile is read when water or a source is in it or
//     in a tile next to it, nearest first, one at a time on a worker thread;
//   - until its tile is read a column is UNKNOWN to the water (Basin.Known): nothing flows into or out of
//     it, so water waits at the edge of what has been read instead of meeting a wall that is not there;
//   - each column is searched from a guess (the beds already read around it, or the anchor) in windows of
//     48 m: if the top of a window is already rock the ground is higher, so the next window goes up; if a
//     window has no rock at all the ground is lower, so the next goes down -- up to 6 windows either way
//     (288 m). A column that never finds its surface is marked (Roofed / Bottomless) and kept unknown: no
//     invented bed.
// When the game changes the voxels (digging, filling, anything), the storage's RangeChanged event names
// the box; the read columns under it are searched again from their current bed and updated.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using Sandbox.Engine.Voxels;
using Sandbox.Game.Entities;
using VRage.Voxels;
using VRageMath;
using HopelessWorlds;

namespace HopelessHydro
{
    internal sealed class Region
    {
        internal const int Tile = 32;
        internal const double Window = 48, Overlap = 2;
        internal const int MaxWindows = 6;

        // 2026-11-10 RING MODE (the Overlord: "Can't you just add another mode to Hydro for it to work with the ring?"): on a ringworld
        // the water's "up" points TO the ring's axis and its levels are distances from the axis. Each column is then the ray from the axis
        // through its plane point, read from the outside in: its ORIGIN is the axis point under it pushed out to 2 R0 (the mirror of the
        // axis), its direction points in, so origin + dir (R0 + h) = axis point + out (R0 - h) -- every "origin + dir (R0 + h)" stays
        // true, height h is up toward the axis. A planet's region has one origin for all its columns (its centre: CornerO null) and is
        // exactly as before. In ring mode Centre is the anchor column's origin, so an "up = mid - Centre" is within 0.1 deg of the
        // column's own over a 4 km region; positions go through CornerPoint / ColumnAt / CellOrigin (exact).
        public readonly bool Ring;
        public readonly Vector3D RingC, RingAxis;              // ring mode: the ring's centre and axis (unit)
        public Vector3D[] CornerO;                             // ring mode: each corner's origin (null: the planet's centre for all)
        public Vector3D AxisPoint(Vector3D p) { return RingC + RingAxis * Vector3D.Dot(p - RingC, RingAxis); }
        public Vector3D CornerOrigin(int k) { return CornerO == null ? Centre : CornerO[k]; }
        /// <summary>World position of a height along corner k's ray (k = i + (N + 1) j).</summary>
        public Vector3D CornerPoint(int k, double h) { return CornerOrigin(k) + CornerDir[k] * (R0 + h); }
        /// <summary>The column through plane position (x, y) in columns: its origin and its up direction.</summary>
        public void Column(double x, double y, out Vector3D origin, out Vector3D dir)
        {
            var P = PlanePoint(x, y);
            if (!Ring) { origin = Centre; dir = Vector3D.Normalize(P - Centre); return; }
            var A = AxisPoint(P); var o = Vector3D.Normalize(P - A); dir = -o; origin = A + o * (2 * R0);
        }
        public Vector3D ColumnAt(double x, double y, double h) { Vector3D o, d; Column(x, y, out o, out d); return o + d * (R0 + h); }
        public Vector3D CellOrigin(int i, int j) { if (!Ring) return Centre; Vector3D o, d; Column(i + 0.5, j + 0.5, out o, out d); return o; }
        public Vector3D CellPoint(int i, int j, double h) { Vector3D o, d; Column(i + 0.5, j + 0.5, out o, out d); return o + d * (R0 + h); }
        /// <summary>Up at a world point (away from the planet's centre; to the ring's axis).</summary>
        public Vector3D UpAt(Vector3D p) { if (!Ring) return Vector3D.Normalize(p - Centre); var v = AxisPoint(p) - p; double l = v.Length(); return l > 1e-9 ? v / l : Up; }
        /// <summary>For a WaterSample at p: the centre its SurfaceRadius is measured from, and that radius for a height h.</summary>
        public Vector3D SampleCentre(Vector3D p) { return Ring ? AxisPoint(p) : Centre; }
        public double SampleRadius(double h) { return Ring ? R0 - h : R0 + h; }
        /// <summary>Ring mode: each column's ground straight from the ring's shape (plane x, y in columns; metres over R0), for the
        /// search's start and the shape-first read (the planets' Surface and Bed take a direction, which does not name a ring column).</summary>
        public Func<double, double, double> ColumnSurface, ColumnBed;

        /// <summary>A ring's region (geometry only; the ring's driver gives it a Reader).</summary>
        internal Region(Vector3D ringC, Vector3D ringAxis, Vector3D anchorWorld, int n, double dx)
        {
            N = n; Dx = dx; Ring = true; RingC = ringC; RingAxis = Vector3D.Normalize(ringAxis);
            var A = AxisPoint(anchorWorld); var o = Vector3D.Normalize(anchorWorld - A);
            R0 = (anchorWorld - A).Length();
            Up = -o; Centre = A + o * (2 * R0);
            E1 = Vector3D.Normalize(Vector3D.Cross(Up, RingAxis)); E2 = Vector3D.Cross(Up, E1);   // E1 round the ring, E2 along the axis
            Origin = anchorWorld;
            Basin = new Basin(n, dx);
            for (int c = 0; c < Basin.Known.Length; c++) Basin.Known[c] = false;
            CornerDir = new Vector3D[(n + 1) * (n + 1)]; CornerO = new Vector3D[(n + 1) * (n + 1)];
            for (int j = 0; j <= n; j++)
                for (int i = 0; i <= n; i++) { Vector3D oo, dd; Column(i, j, out oo, out dd); CornerDir[i + (n + 1) * j] = dd; CornerO[i + (n + 1) * j] = oo; }
            _nt = (n + Tile - 1) / Tile;
            _tile = new byte[_nt * _nt];
            _guess = new double[_nt * _nt];
        }

        // Geometry (game-free once built).
        public readonly int N;
        public readonly double Dx;
        public readonly Vector3D Centre, Up, E1, E2, Origin;   // Origin = the plane point under the anchor
        public readonly double R0;
        public readonly Basin Basin;
        public readonly Vector3D[] CornerDir;                  // (N+1)^2 unit directions of the column corners

        // 2026-10-21 (Hopeless Worlds): the liquid in each column (0 water, 1 liquid methane; null: all water) and the planet's
        // manifest the region was hydrated from (its climate drives the ice, Ice.cs)
        public byte[] Liquid;
        public Manifest Water;
        public byte LiquidAt(int c) { var l = Liquid; return l == null || c < 0 || c >= l.Length ? (byte)0 : l[c]; }
        /// <summary>2026-10-21: who draws each column's body (1 Hopeless Water, 0 Hydro), from the manifest (v4); null: Hydro.</summary>
        public byte[] Owner;
        public byte OwnerAt(int c) { var o = Owner; return o == null || c < 0 || c >= o.Length ? (byte)0 : o[c]; }
        /// <summary>Stage 3: the manifest body at a direction (-1 the sea, >= 0 a lake, -2 none or no manifest), as OwnerAt reads it.</summary>
        public int BodyAt(Vector3D dir) { var m = Water; return m == null ? -2 : m.Ocean(dir) ? -1 : m.LakeAt(dir) >= 0 ? m.LakeAt(dir) : -2; }
        /// <summary>The planet's subtype (from its generator; the checks set it for a region made without a planet).</summary>
        public string Subtype;
        /// <summary>Each column's liquid from the planet's manifest (the lake or sea its direction falls in). Skipped when
        /// the planet has nothing but water (2026-10-21: methane, and the bloom, are not water).</summary>
        public void SetLiquid(Manifest m)
        {
            Water = m; Liquid = null; Owner = null;
            if (m == null) return;
            bool needOwner = m.LakeOwner != null;
            bool needLiquid = m.SeaKind != Liquids.WaterKind;
            if (!needLiquid && m.LakeKind != null)
            {
                foreach (var k in m.LakeKind) if (k != Liquids.WaterKind) { needLiquid = true; break; }
            }
            if (!needOwner && !needLiquid) return;
            var o = needOwner ? new byte[N * N] : null;
            var l = needLiquid ? new byte[N * N] : null;
            bool anyW = false;
            if (Ring)
            {
                for (int j = 0; j < N; j++)
                    for (int i = 0; i < N; i++)
                    {
                        var dir = CellDir(i, j);
                        int idx = Basin.Index(i, j);
                        if (o != null) { byte w = m.OwnerAt(dir); o[idx] = w; if (w != 0) anyW = true; }
                        if (l != null) l[idx] = m.LiquidAt(dir);
                    }
            }
            else
            {
                // Incremental tangent-plane stepping avoids 1M+ PlanePoint vector multiplies on 1024x1024 regions.
                Vector3D originRel = Origin - Centre;
                Vector3D stepX = E1 * Dx, stepY = E2 * Dx;
                Vector3D rowStart = originRel + E1 * ((0.5 - N * 0.5) * Dx) + E2 * ((0.5 - N * 0.5) * Dx);
                for (int j = 0; j < N; j++, rowStart += stepY)
                {
                    Vector3D p = rowStart;
                    int rowBase = j * N;
                    for (int i = 0; i < N; i++, p += stepX)
                    {
                        double invLen = 1.0 / Math.Sqrt(p.X * p.X + p.Y * p.Y + p.Z * p.Z);
                        var dir = new Vector3D(p.X * invLen, p.Y * invLen, p.Z * invLen);
                        int idx = rowBase + i;
                        if (o != null) { byte w = m.OwnerAt(dir); o[idx] = w; if (w != 0) anyW = true; }
                        if (l != null) l[idx] = m.LiquidAt(dir);
                    }
                }
            }
            if (anyW) Owner = o;
            if (l != null) Liquid = l;
        }

        // The planet.
        public MyPlanet Planet;
        public long PlanetId;
        MyStorageBase _storage;
        Vector3D _corner;
        /// <summary>Reads the voxel content of a world box (the game's storage, or a test field).</summary>
        public Func<BoundingBoxD, VoxelBlock> Reader;
        /// <summary>0.7.1: the planet's own surface height along a direction, metres relative to R0 (NaN: not known).
        /// In the game it is the heightmap surface (MyPlanet.GetClosestSurfacePointGlobal: the shape provider, no
        /// voxels read). When set, every tile's search starts from it. Without it a region whose reference was far
        /// from the ground (Gaian, 2026-10-17: the player flying 1.5 km over a seabed 2.5 km down) searched +-312 m
        /// around the wrong height and found no ground anywhere.</summary>
        public Func<Vector3D, double> Surface;
        /// <summary>0.12.2: the ground the planet's shape makes along a direction (metres relative to R0; NaN: not known):
        /// in the game Keen's height with every postfix on it (GaianProphesy's layers) and his surface detail, the very
        /// surface his voxels are written from -- asked per column, no voxels built. A tile's beds come from it when one
        /// column of the tile, read from the voxels the game holds, agrees within VerifyM (an edit or a cave there: the
        /// whole tile is read from the voxels as before).</summary>
        public Func<Vector3D, double> Bed;
        internal const double VerifyM = 0.75;
        public int TilesByShape, ShapeMisses;

        // Reading.
        public volatile bool Ready = true;                     // the geometry is always ready; the ground comes by tiles
        public volatile string ReadError;
        public int Roofed, Bottomless, Outside, ExtraWindows, TilesRead, ColumnsRead;
        public double ReadMs, ReadMsMax;
        public long BedUpdates, ChangeEvents;
        public bool LastWasReread;
        public double LastBedChangeMax;
        readonly int _nt;                                      // tiles per side
        readonly byte[] _tile;                                 // 0 unread, 1 queued, 2 read
        readonly Queue<Job> _jobs = new Queue<Job>();
        readonly ConcurrentQueue<Result> _done = new ConcurrentQueue<Result>();
        readonly ConcurrentQueue<BoundingBoxI> _changed = new ConcurrentQueue<BoundingBoxI>();
        int _running;                            // reads in progress (0.4.0: up to Readers at once)
        internal const int Readers = 3;
        readonly Queue<Job> _urgent = new Queue<Job>();   // tiles a fill is waiting for: read before the rest
        readonly HashSet<int> _reread = new HashSet<int>();
        readonly Stopwatch _applySw = new Stopwatch();
        internal const double ServiceApplyBudgetMs = 2.0;

        internal sealed class Job { public int Tile = -1; public int[] Cols; public double Guess; public bool Reread; }
        internal sealed class Result { public Job Job; public double[] Beds; public byte[] Kind; public double Ms; public int Windows; public string Error; public bool ByShape, ShapeMissed; }

        public Region(MyPlanet planet, Vector3D anchorWorld, int n, double dx) : this(planet.PositionComp.GetPosition(), anchorWorld, n, dx)
        {
            Attach(planet);
        }

        /// <summary>2026-11-02: the planet's half of the constructor, on the game thread. The other half (the arrays and the corner
        /// directions: measured 73-111 ms and 113 MB for 1024 x 1024 columns) is pure arithmetic and may be built on a worker
        /// (Hydration.Hydrate); this then joins it to the planet.</summary>
        internal void Attach(MyPlanet planet)
        {
            Planet = planet; PlanetId = planet.EntityId;
            Subtype = planet.Generator != null ? planet.Generator.Id.SubtypeName : null;
            _storage = planet.Storage as MyStorageBase;
            _corner = planet.PositionLeftBottomCorner;
            if (_storage == null) ReadError = "the planet's storage is not a MyStorageBase";
            Reader = ReadStorage;
            // 0.7.2 (owner, 2026-10-18: "the player has access to a jetpack and the player location will not always
            // be at ground level"): EVERY region on a planet -- hydration, a command's, one restored from a save --
            // searches its ground from the planet's own surface, never from where the region was anchored.
            Vector3D c0 = Centre;
            Surface = d => (planet.GetClosestSurfacePointGlobal(c0 + d * R0) - c0).Length() - R0;
            if (Bed == null) Bed = ShapeSurface.For(planet, R0);
        }

        /// <summary>Geometry only (the offline checks build regions this way and give it a Reader).</summary>
        internal Region(Vector3D centre, Vector3D anchorWorld, int n, double dx)
        {
            N = n; Dx = dx;
            Centre = centre;
            Up = Vector3D.Normalize(anchorWorld - Centre);
            R0 = (anchorWorld - Centre).Length();
            Vector3D a = Math.Abs(Up.Y) < 0.9 ? Vector3D.Up : Vector3D.Right;
            E1 = Vector3D.Normalize(Vector3D.Cross(Up, a));
            E2 = Vector3D.Cross(Up, E1);
            Origin = Centre + Up * R0;
            Basin = new Basin(n, dx);
            for (int c = 0; c < Basin.Known.Length; c++) Basin.Known[c] = false;
            CornerDir = new Vector3D[(n + 1) * (n + 1)];
            for (int j = 0; j <= n; j++)
                for (int i = 0; i <= n; i++)
                    CornerDir[i + (n + 1) * j] = Vector3D.Normalize(PlanePoint(i, j) - Centre);
            _nt = (n + Tile - 1) / Tile;
            _tile = new byte[_nt * _nt];
            _guess = new double[_nt * _nt];
        }

        // ------------------------------------------------------------------ geometry

        /// <summary>The plane point at grid position (x, y) in columns (corner (0,0) at x = y = 0).</summary>
        public Vector3D PlanePoint(double x, double y) { return Origin + E1 * ((x - N * 0.5) * Dx) + E2 * ((y - N * 0.5) * Dx); }

        public Vector3D CellDir(int i, int j) { if (Ring) { Vector3D o, d; Column(i + 0.5, j + 0.5, out o, out d); return d; } return Vector3D.Normalize(PlanePoint(i + 0.5, j + 0.5) - Centre); }

        /// <summary>World point to grid position (columns, fractional) and height (radius - R0). False when
        /// it is behind the plane (the other side of the planet).</summary>
        public bool ToGrid(Vector3D w, out double x, out double y, out double h)
        {
            if (Ring)
            {   // the column through w is the ray from the axis through w: where it meets the plane, and w's height up it
                var A = AxisPoint(w); var ov = w - A; double rr = ov.Length(); x = y = 0; h = R0 - rr; if (rr < 1) return false;
                var o = ov / rr; double cosR = -Vector3D.Dot(o, Up); if (cosR < 0.5) return false;
                double t = Vector3D.Dot(Origin - A, Up) / Vector3D.Dot(o, Up);
                var pp = A + o * t - Origin;
                x = Vector3D.Dot(pp, E1) / Dx + N * 0.5; y = Vector3D.Dot(pp, E2) / Dx + N * 0.5;
                return true;
            }
            Vector3D d = w - Centre;
            double r = d.Length();
            h = r - R0; x = y = 0;
            if (r < 1) return false;
            Vector3D dir = d / r;
            double cos = Vector3D.Dot(dir, Up);
            if (cos < 0.5) return false;
            Vector3D p = Centre + dir * (R0 / cos) - Origin;
            x = Vector3D.Dot(p, E1) / Dx + N * 0.5;
            y = Vector3D.Dot(p, E2) / Dx + N * 0.5;
            return true;
        }

        public bool Cell(Vector3D w, out int i, out int j, out double h)
        {
            double x, y;
            i = j = -1;
            if (!ToGrid(w, out x, out y, out h)) return false;
            i = (int)Math.Floor(x); j = (int)Math.Floor(y);
            return i >= 0 && j >= 0 && i < N && j < N;
        }

        /// <summary>World position of a height along a corner's ray.</summary>
        public Vector3D CornerWorld(int i, int j, double h) { return CornerPoint(i + (N + 1) * j, h); }

        double[] _guess;
        /// <summary>The height the search of this column's tile started from (for tests and the log).</summary>
        public double GuessUsed(int i, int j) { return _guess[i / Tile + _nt * (j / Tile)]; }

        public int TilesTotal { get { return _nt * _nt; } }
        public bool TileRead(int i, int j) { return _tile[i / Tile + _nt * (j / Tile)] == 2; }

        // ------------------------------------------------------------------ which tiles to read

        /// <summary>Ask for the tiles within 'rad' tiles of column (i, j), nearest first.</summary>
        public void RequestAround(int i, int j, int rad)
        {
            int ti = i / Tile, tj = j / Tile;
            for (int r = 0; r <= rad; r++)
                for (int dj = -r; dj <= r; dj++)
                    for (int di = -r; di <= r; di++)
                    {
                        if (Math.Max(Math.Abs(di), Math.Abs(dj)) != r) continue;
                        RequestTile(ti + di, tj + dj);
                    }
        }

        void RequestTile(int ti, int tj) { RequestTile(ti, tj, false); }

        /// <summary>Read the tile under column (i, j) before anything else waiting (a fill is waiting for it).</summary>
        public void RequestTileFirst(int i, int j) { RequestTile(i / Tile, j / Tile, true); }

        void RequestTile(int ti, int tj, bool first)
        {
            if (ti < 0 || tj < 0 || ti >= _nt || tj >= _nt) return;
            int t = ti + _nt * tj;
            if (_tile[t] != 0) return;
            _tile[t] = 1;
            int i0 = ti * Tile, j0 = tj * Tile, i1 = Math.Min(N, i0 + Tile), j1 = Math.Min(N, j0 + Tile);
            var cols = new int[(i1 - i0) * (j1 - j0)]; int k = 0;
            for (int j = j0; j < j1; j++) for (int i = i0; i < i1; i++) cols[k++] = i + N * j;
            var job = new Job { Tile = t, Cols = cols, Guess = GuessFor(ti, tj) };
            if (first) _urgent.Enqueue(job); else _jobs.Enqueue(job);
        }

        double GuessFor(int ti, int tj)
        {
            if (ColumnSurface != null)
            {
                double s = ColumnSurface(Math.Min(N - 1, ti * Tile + Tile / 2) + 0.5, Math.Min(N - 1, tj * Tile + Tile / 2) + 0.5);
                if (!double.IsNaN(s) && !double.IsInfinity(s)) return s;
            }
            if (Surface != null)
            {
                double s = Surface(CellDir(Math.Min(N - 1, ti * Tile + Tile / 2), Math.Min(N - 1, tj * Tile + Tile / 2)));
                if (!double.IsNaN(s) && !double.IsInfinity(s)) return s;
            }
            double sum = 0; int k = 0;
            for (int dj = -1; dj <= 1; dj++)
                for (int di = -1; di <= 1; di++)
                {
                    int x = ti + di, y = tj + dj;
                    if (x < 0 || y < 0 || x >= _nt || y >= _nt || _tile[x + _nt * y] != 2) continue;
                    for (int j = y * Tile; j < Math.Min(N, y * Tile + Tile); j += 4)
                        for (int i = x * Tile; i < Math.Min(N, x * Tile + Tile); i += 4)
                        {
                            int c = i + N * j;
                            if (Basin.Known[c]) { sum += Basin.Bed[c]; k++; }
                        }
                }
            return k > 0 ? sum / k : 0;
        }

        /// <summary>Tiles holding water or a source, and the tiles next to them, are wanted.</summary>
        void WantWet(List<Source> sources)
        {
            // From the simulation's own wet blocks (0.3.2): no column is looked at, so a large region costs
            // nothing here where it is dry. A tile is 2 x 2 blocks.
            var b = Basin; int per = Tile / Basin.B;
            for (int tj = 0; tj < _nt; tj++)
                for (int ti = 0; ti < _nt; ti++)
                {
                    bool wet = false;
                    for (int dj = 0; dj < per && !wet; dj++) for (int di = 0; di < per && !wet; di++) wet = b.BlockWet(ti * per + di, tj * per + dj);
                    if (wet) RequestAround(ti * Tile, tj * Tile, 1);
                }
            if (sources != null)
                foreach (var s in sources)
                {
                    int i = (int)Math.Floor(s.I), j = (int)Math.Floor(s.J);
                    if (i >= 0 && j >= 0 && i < N && j < N) RequestAround(i, j, 1);
                }
        }

        // ------------------------------------------------------------------ the search (worker thread)

        /// <summary>Search each column for its surface, from the guess, window by window. Game-free.</summary>
        internal Result Search(Job job)
        {
            var sw = Stopwatch.StartNew();
            int n = job.Cols.Length;
            var res = new Result { Job = job, Beds = new double[n], Kind = new byte[n] };
            for (int k = 0; k < n; k++) res.Beds[k] = double.NaN;
            if ((Bed != null || ColumnBed != null) && !job.Reread && TryShape(job, res)) { res.Ms = sw.Elapsed.TotalMilliseconds; return res; }
            // Pending columns and the window offset each needs next (0 first; then +1, +2.. up or -1, -2.. down).
            var pending = new List<int>(n); var next = new int[n];
            for (int k = 0; k < n; k++) pending.Add(k);
            int windows = 0;
            while (pending.Count > 0)
            {
                // Group by the window each pending column needs.
                var groups = new Dictionary<int, List<int>>();
                foreach (int k in pending) { List<int> l; if (!groups.TryGetValue(next[k], out l)) groups[next[k]] = l = new List<int>(); l.Add(k); }
                pending = new List<int>();
                foreach (var g in groups)
                {
                    int w = g.Key;
                    double lo = job.Guess + w * Window - Window * 0.5 - Overlap, hi = job.Guess + w * Window + Window * 0.5 + Overlap;
                    var blk = ReadFor(job, g.Value, lo, hi);
                    windows++;
                    foreach (int k in g.Value)
                    {
                        int c = job.Cols[k], i = c % N, j = c / N;
                        Ground.Kind kind;
                        double r = Ground.March(blk, CellOrigin(i, j), CellDir(i, j), R0 + hi - 0.25, R0 + lo + 0.25, out kind);
                        if (kind == Ground.Kind.Ground) { res.Beds[k] = r - R0; res.Kind[k] = 0; continue; }
                        // Roofed: rock at the top of this window, so the surface is above it. Bottomless: no
                        // rock in it, so the surface is below. Outside: the read missed it (should not happen).
                        int dir = kind == Ground.Kind.Roofed ? 1 : kind == Ground.Kind.Bottomless ? -1 : 0;
                        bool reversed = (w > 0 && dir < 0) || (w < 0 && dir > 0);   // e.g. went up and found air: a gap -- take this window's floor
                        if (dir == 0 || Math.Abs(w + dir) > MaxWindows || reversed)
                        {
                            res.Kind[k] = (byte)(kind == Ground.Kind.Roofed ? 1 : kind == Ground.Kind.Bottomless ? 2 : 3);
                            continue;
                        }
                        next[k] = w + dir; pending.Add(k);
                    }
                }
            }
            res.Windows = windows;
            res.Ms = sw.Elapsed.TotalMilliseconds;
            return res;
        }

        /// <summary>Every column's bed from the shape; true when the tile's middle column, read from the voxels in a window
        /// of +-4 m around it, agrees within VerifyM.</summary>
        bool TryShape(Job job, Result res)
        {
            int n = job.Cols.Length;
            for (int k = 0; k < n; k++)
            {
                int c = job.Cols[k]; double b;
                try { b = ColumnBed != null ? ColumnBed(c % N + 0.5, c / N + 0.5) : Bed(CellDir(c % N, c / N)); } catch { b = double.NaN; }
                if (double.IsNaN(b) || double.IsInfinity(b)) { for (int q = 0; q < n; q++) res.Beds[q] = double.NaN; return false; }
                res.Beds[k] = b;
            }
            int k0 = n / 2 + (int)Math.Sqrt(n) / 2; if (k0 >= n) k0 = n / 2;
            int c0 = job.Cols[k0]; double b0 = res.Beds[k0];
            var blk = ReadFor(job, new List<int> { k0 }, b0 - 4, b0 + 4);
            Ground.Kind kind;
            double r = Ground.March(blk, CellOrigin(c0 % N, c0 / N), CellDir(c0 % N, c0 / N), R0 + b0 + 4 - 0.25, R0 + b0 - 4 + 0.25, out kind);
            if (kind != Ground.Kind.Ground || Math.Abs(r - R0 - b0) > VerifyM)
            {
                res.ShapeMissed = true;
                for (int q = 0; q < n; q++) res.Beds[q] = double.NaN;
                return false;
            }
            for (int k = 0; k < n; k++) res.Kind[k] = 0;
            res.Windows = 1; res.ByShape = true;
            return true;
        }

        VoxelBlock ReadFor(Job job, List<int> ks, double lo, double hi)
        {
            var bb = BoundingBoxD.CreateInvalid();
            foreach (int k in ks)
            {
                int c = job.Cols[k];
                Vector3D d = CellDir(c % N, c / N), co = CellOrigin(c % N, c / N);
                bb.Include(co + d * (R0 + lo)); bb.Include(co + d * (R0 + hi));
            }
            return Reader(bb);
        }

        /// <summary>The game's storage over a world box (LOD 0 content), with a voxel of margin.</summary>
        VoxelBlock ReadStorage(BoundingBoxD bb)
        {
            Vector3I size = _storage.Size;
            var min = Vector3I.Max(new Vector3I(bb.Min - _corner) - 2, Vector3I.Zero);
            var max = Vector3I.Min(new Vector3I(bb.Max - _corner) + 2, size - Vector3I.One);
            var dim = max - min + Vector3I.One;
            var data = new MyStorageData();
            data.Resize(dim);
            _storage.ReadRange(data, MyStorageDataTypeFlags.Content, 0, min, max);
            var content = new byte[dim.X * dim.Y * dim.Z];
            var p = new Vector3I(); int n = 0;
            for (p.Z = 0; p.Z < dim.Z; p.Z++)
                for (p.Y = 0; p.Y < dim.Y; p.Y++)
                    for (p.X = 0; p.X < dim.X; p.X++)
                        content[n++] = data.Content(ref p);
            return new VoxelBlock(dim.X, dim.Y, dim.Z, content, _corner + new Vector3D(min));
        }

        // ------------------------------------------------------------------ the ground changes

        public void Watch() { if (_storage != null) _storage.RangeChanged += OnRangeChanged; }
        public void Unwatch() { if (_storage != null) _storage.RangeChanged -= OnRangeChanged; }

        void OnRangeChanged(Vector3I min, Vector3I max, MyStorageDataTypeFlags what)
        {
            if ((what & MyStorageDataTypeFlags.Content) == 0) return;
            ChangeEvents++;
            _changed.Enqueue(new BoundingBoxI(min, max));
        }

        // ------------------------------------------------------------------ game thread

        /// <summary>Game thread, every step: apply what the worker found, ask for the tiles the water needs,
        /// and start the next read. Returns the number of columns whose bed was set.</summary>
        public int Service(List<Source> sources)
        {
            int applied = 0;
            Result r;
            _applySw.Restart();
            while (_done.TryDequeue(out r))
            {
                applied += Apply(r);
                if (_applySw.Elapsed.TotalMilliseconds >= ServiceApplyBudgetMs) break;
            }
            if (ReadError != null) return applied;

            // Changed ground under read columns: search those again from their current bed.
            BoundingBoxI box;
            _reread.Clear();
            while (_changed.TryDequeue(out box))
            {
                double x0 = double.MaxValue, x1 = double.MinValue, y0 = double.MaxValue, y1 = double.MinValue;
                for (int k = 0; k < 8; k++)
                {
                    Vector3D w = _corner + new Vector3D((k & 1) != 0 ? box.Max.X + 1 : box.Min.X, (k & 2) != 0 ? box.Max.Y + 1 : box.Min.Y, (k & 4) != 0 ? box.Max.Z + 1 : box.Min.Z);
                    double x, y, h;
                    if (!ToGrid(w, out x, out y, out h)) continue;
                    x0 = Math.Min(x0, x); x1 = Math.Max(x1, x); y0 = Math.Min(y0, y); y1 = Math.Max(y1, y);
                }
                int i0 = Math.Max(0, (int)Math.Floor(x0) - 1), i1 = Math.Min(N - 1, (int)Math.Ceiling(x1) + 1);
                int j0 = Math.Max(0, (int)Math.Floor(y0) - 1), j1 = Math.Min(N - 1, (int)Math.Ceiling(y1) + 1);
                for (int j = j0; j <= j1; j++) for (int i = i0; i <= i1; i++) if (TileRead(i, j)) _reread.Add(i + N * j);
            }
            if (_reread.Count > 0)
            {
                var cols = new int[_reread.Count]; _reread.CopyTo(cols);
                double g = 0; foreach (int c in cols) g += Basin.Bed[c]; g /= cols.Length;
                _jobs.Enqueue(new Job { Cols = cols, Guess = g, Reread = true });
            }

            WantWet(sources);
            while (System.Threading.Volatile.Read(ref _running) < Readers && (_urgent.Count > 0 || _jobs.Count > 0))
            {
                var job = _urgent.Count > 0 ? _urgent.Dequeue() : _jobs.Dequeue();
                System.Threading.Interlocked.Increment(ref _running);
                Task.Run(() =>
                {
                    try { _done.Enqueue(Search(job)); }
                    catch (Exception ex) { _done.Enqueue(new Result { Job = job, Error = ex.ToString() }); }
                    finally { System.Threading.Interlocked.Decrement(ref _running); }
                });
            }
            return applied;
        }

        /// <summary>Put a search's results into the water (game thread). Public for the offline checks.</summary>
        internal int Apply(Result r)
        {
            if (r.Error != null) { ReadError = r.Error; return 0; }
            int applied = 0; double worst = 0;
            for (int k = 0; k < r.Job.Cols.Length; k++)
            {
                int c = r.Job.Cols[k];
                if (r.Kind[k] != 0)
                {
                    if (!r.Job.Reread) { if (r.Kind[k] == 1) Roofed++; else if (r.Kind[k] == 2) Bottomless++; else Outside++; }
                    continue;   // never an invented bed: the column stays unknown (or keeps its old bed)
                }
                double nb = r.Beds[k];
                if (r.Job.Reread && Basin.Known[c]) worst = Math.Max(worst, Math.Abs(nb - Basin.Bed[c]));
                Basin.SetBed(c, nb);
                Basin.Known[c] = true;
                applied++;
            }
            LastWasReread = r.Job.Reread;
            if (r.ByShape) TilesByShape++;
            if (r.ShapeMissed) ShapeMisses++;
            if (r.Job.Reread) { BedUpdates += applied; LastBedChangeMax = worst; }
            else
            {
                if (r.Job.Tile >= 0) { _tile[r.Job.Tile] = 2; _guess[r.Job.Tile] = r.Job.Guess; }
                TilesRead++; ColumnsRead += applied;
                ReadMs += r.Ms; ReadMsMax = Math.Max(ReadMsMax, r.Ms);
                ExtraWindows += Math.Max(0, r.Windows - 1);
            }
            return applied;
        }

        /// <summary>Offline checks: read a tile now, on this thread.</summary>
        internal void ReadTileNow(int ti, int tj)
        {
            RequestTile(ti, tj);
            while (_urgent.Count > 0) Apply(Search(_urgent.Dequeue()));
            while (_jobs.Count > 0) Apply(Search(_jobs.Dequeue()));
        }

        public string Describe()
        {
            int running = System.Threading.Volatile.Read(ref _running);
            return N + " x " + N + " columns of " + Dx.ToString("0.##") + " m (" + (N * Dx).ToString("0") + " m square), reference radius " + R0.ToString("0.00") + " m; ground read in "
                 + TilesRead + " of " + TilesTotal + " tiles (" + ColumnsRead + " columns, " + (TilesRead > 0 ? (ReadMs / TilesRead).ToString("0") : "0") + " ms a tile, slowest " + ReadMsMax.ToString("0") + " ms, "
                 + ExtraWindows + " extra windows searched; " + (Bed != null ? TilesByShape + " tiles from the planet's shape (" + ShapeMisses + " read from the voxels after it missed); " : "") + Roofed + " columns roofed and " + Bottomless + " bottomless left unknown" + (Outside > 0 ? ", " + Outside + " outside the read" : "") + ")"
                 + (_jobs.Count + _urgent.Count + running > 0 ? ", " + (_jobs.Count + _urgent.Count + running) + " read(s) waiting" : "") + (ReadError != null ? "; READ FAILED" : "");
        }
    }
}
