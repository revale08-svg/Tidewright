// THE WATER AS A BODY THE GAME CAN ASK ABOUT. "Is this point in water, how deep, where is the surface?"
// One answer for everything that needs it -- the swimmer's buoyancy and drag, whether a head can
// breathe, the /water here readout -- so what floats you, what drowns you and what is drawn are the
// same water.
//
// Two kinds of lake are asked:
//   SHEET lakes (SheetLakes: the planet's ice lakes and /water fill on open ground) -- a column test on
//     the lake's own grid. A point is in the lake's column where the lake is DRAWN: an interior wet cell,
//     or, in the shore band, a fine sub-cell that is wet or ring (exactly the cells SheetMesher puts a
//     quad on). Depth is the still level's radius minus the point's distance from the planet centre.
//   POCKET lakes (Lakes: /water fill underground) -- the solved water voxels. A point above the level
//     counts as in the pocket's column if the voxel just under the level below it is water.
//
// The answer is read from a SNAPSHOT that the game thread rebuilds when the lakes change: the lake data
// it points at is never written after a lake is built, so the snapshot can be read from any thread (the
// oxygen code may not run on the game thread).
using System;
using System.Collections.Generic;
using System.Threading;
using VRageMath;
using HopelessWorlds;

namespace HopelessWater
{
    internal struct WaterSample
    {
        public bool Hit;              // the point is in a lake's column (in the water, or above it)
        public double Depth;          // metres under the MOVING surface (negative: above it)
        public double SurfaceRadius;  // the still level, distance from Centre
        public double Wave;           // the moving surface above the still level here, m (waves + ripples)
        public Vector3D Centre;       // the planet centre the level is measured from
        public Vector3D Up;           // unit, away from Centre through the point
        public string Lake;           // "ice lake 3", "fill 5", "pocket 2"
        public WaterLake Owner;
        // 2026-10-28 (owner: "the ice layer on top of the water to be the in game ice with water beneath it, so players can dig through the
        // voxel ice layer to get into the frozen water"): ice at least IceModel.Walkable thick over this column. The water is still there
        // under it (Hit stays true: a lake does not freeze solid -- fresh water is densest at 4 C, the ice floats and insulates it), but
        // its surface is still (Wave 0: no wind on it) and nothing moves on top: no wakes, ripples, splashes or rain rings. The crust itself
        // is voxel ice in the planet (VoxelIce).
        public bool Frozen;           // the column is under a walkable crust
        public double Ice;            // the crust's thickness, m (0 open water)
        public double IceTop;         // the crust's top, distance from Centre (the level plus the freeboard)
        // 2026-11-10 RING WATER (Hopeless Ring; the Overlord: "Teach Waters rings"): on a ringworld the water deepens AWAY from its axis.
        // Centre is then the axis point nearest the sample (so |p - Centre| is p's distance from the axis), SurfaceRadius the still
        // surface's distance from the axis, Up points TO the axis, and a higher surface (Wave > 0) is a SMALLER distance. Depth and Up are
        // set as everywhere else; only code that works from SurfaceRadius and |p - Centre| itself must read Ring (DepthOf does).
        public bool Ring;

        /// <summary>Depth of another point near this one (the eyes over the feet) under the same surface.</summary>
        public double DepthOf(Vector3D p) { return Ring ? (p - Centre).Length() - (SurfaceRadius - Wave) : SurfaceRadius + Wave - (p - Centre).Length(); }
    }

    /// <summary>One lake as a body: what it is built from, and (sheet lakes) its moving surface.</summary>
    internal sealed class WaterLake
    {
        public string Name;
        public SheetLake Sheet; public Vector3D Centre;     // sheet lake
        public LakeResult Pocket;                            // pocket lake
        public object Key;                                   // what it was built from (for change detection)
        public byte Liquid;                                  // stage 3: the manifest body's liquid (HopelessWorlds.Liquids: 0 water, 1 methane, 2 bloom)
        public double U10 = double.NaN, FetchM = double.NaN; // stage 3: a manifest body's wind and fetch (NaN: the lake's own)
        public int Body = -2;                                // stage 3: -1 the manifest's sea, >= 0 its lake; -2 none
        public long PlanetId;                                // 0 until the sheet's planet is known; sea FFT reuse refuses a different id
        public bool Salt;                                    // stage 3: the salt sea
        // The moving surface (sheet lakes): waves from the wind, crossfaded when the weather changes,
        // and ripples near the player.
        public WaveSet Waves, OldWaves;
        public ShoreWaveField Shore;
        public double BlendStart = double.NegativeInfinity, WindAngle, Gravity = 9.81, WeatherWind = 1;
        /// <summary>2026-10-25: the simulated wind (m/s) this lake's waves were built for, NaN when Hopeless
        /// Volumetrics was not driving. Separate from WeatherWind because the two are different quantities -
        /// that one is the game's dimensionless multiplier - and because NaN here is what says "the game's
        /// weather built these waves", so a world played with and without Volumetrics rebuilds correctly either
        /// way round rather than keeping waves built under the other rule.</summary>
        public double VolWind = double.NaN;
        public Ripples Ripples;
        // v0.2.4: smooth distant→near reveal for approaching manifest lakes
        internal double RevealStart = double.NegativeInfinity;
        internal const double RevealSeconds = 1.5;
        internal const double BlendSeconds = 20;

        /// <summary>The moving surface above the still level at lake-plane (x, y) m, with its gradient.
        /// cell > 0 drops waves a mesh of that size cannot carry (drawing); cell = 0 keeps all (physics).</summary>
        public double Surface(double x, double y, double t, double cell, out double gx, out double gy)
        {
            if (Sheet == null) return Surface(x, y, t, cell, -1, 0, 0, out gx, out gy);   // 2026-10-25 -1: the depth is not known (FftSea.ShoreScale: the open sea)
            double groundX, groundY;
            var g = Sheet.Grid;
            double bed = Math.Max(0, Sheet.Level - SurfaceFrame.Ground(Sheet, x / g.Cell, y / g.Cell, out groundX, out groundY));
            if (!InGrid(x, y)) { bed = -1; groundX = groundY = 0; }   // 2026-10-25 past the tile the bed is not known (the GPU's HW_InTile)
            return Surface(x, y, t, cell, bed, bed > 0 ? -groundX : 0, bed > 0 ? -groundY : 0, out gx, out gy);
        }

        /// <summary>2026-10-23 Surface(x, y, ...) for a mesh vertex at REST point (x, y): its height and the motion (mx, my) to add to its place.</summary>
        internal double SurfaceRest(double x, double y, double t, double cell, out double gx, out double gy, out double mx, out double my)
        {
            double bed = 0, bx = 0, by = 0;
            if (Sheet != null)
            {
                double groundX, groundY; var g = Sheet.Grid;
                bed = Math.Max(0, Sheet.Level - SurfaceFrame.Ground(Sheet, x / g.Cell, y / g.Cell, out groundX, out groundY));
                if (bed > 0) { bx = -groundX; by = -groundY; }
                if (!InGrid(x, y)) { bed = -1; bx = by = 0; }
            }
            return Surface(x, y, t, cell, bed, bx, by, true, out gx, out gy, out mx, out my);
        }

        internal double Surface(double x, double y, double t, double cell,
            double waterDepth, double depthX, double depthY, out double gx, out double gy)
        {
            double mx, my;
            return Surface(x, y, t, cell, waterDepth, depthX, depthY, false, out gx, out gy, out mx, out my);
        }

        /// <summary>2026-10-23 the peaked crests (WaveSet.ChoppyFor). rest = false: the water AT (x, y) -- the rest point that the wind
        /// bands' trochoidal motion carries there is found (Newton), for the swimmer and every point query. rest = true: (x, y) IS a
        /// rest point, as a mesh vertex is (the GPU's, SurfaceFrame's, NearGrid's): its height, and the motion (mx, my) to add to its
        /// place -- a third of the cost, no search. Either way the slope is the moved surface's.</summary>
        internal double Surface(double x, double y, double t, double cell,
            double waterDepth, double depthX, double depthY, bool rest, out double gx, out double gy, out double mx, out double my)
        {
            gx = 0; gy = 0; mx = 0; my = 0; double h = 0;
            double fh = 0, fx = 0, fy = 0;
            // 2026-10-25 THE SEA THAT IS DRAWN FIRST (Revale's note of 10-25, confirmed): the GPU water draws the Fourier sea (FftSea) of
            // the nearest body, but this asked the older field (FftDrive, built for every lake in range) first, so a swimmer and a
            // floating grid rode a different sea from the one on screen. The older field now answers only where FftSea does not.
            bool fft = (Waves == null || FftSeaDrive.For(this) == null) && FftDrive.TrySample(this, x, y, cell, out fh, out fx, out fy);
            if (fft)
            {
                double shoal = waterDepth <= 0 ? 1.0 : Math.Min(1.0, waterDepth / 8.0);
                h = fh * shoal; gx = fx * shoal; gy = fy * shoal;
            }
            var w = Waves;
            var sea = w != null && !fft ? FftSeaDrive.For(this) : null;
            if (sea != null)
            {
                // 2026-10-23 THE FOURIER SEA (FftSea): the wind's waves are its cascades (weighted by what a mesh of this cell carries;
                // 0: all), the two swells stay the wave set's; the same rest-point search as below on its displacement
                double f = Math.Max(0, Math.Min(1, (t - BlendStart) / BlendSeconds));
                var o = OldWaves;
                var Fc = sea.Cur;
                double w0 = FftSea.Weight(Fc, 0, cell), w1 = FftSea.Weight(Fc, 1, cell), w2 = FftSea.Weight(Fc, 2, cell);
                // 2026-10-25 the shore: the open sea scaled by the water's depth here (FftSea.ShoreScale; the GPU's HW_FftShoreScale)
                double sa = FftSea.ShoreScale(Fc, waterDepth);
                w0 *= sa; w1 *= sa; w2 *= sa;
                double x0 = x, y0 = y, jxx = 0, jxy = 0, jyy = 0, dx = 0, dy = 0, sh = 0, sx = 0, sy = 0;
                for (int it = 0; it < 12; it++)          // (Newton with the spectral Jacobian on a bilinear field: linear at worst, 12 steps)
                {
                    if (sa <= 0) break;
                    FftSea.Sample(sea, t, x0, y0, w0, w1, w2, out sh, out dx, out dy, out sx, out sy, out jxx, out jxy, out jyy);
                    if (rest) break;
                    double rx = x0 + dx - x, ry = y0 + dy - y;
                    if (rx * rx + ry * ry < 1e-10) break;
                    double det = Math.Max(0.05, (1 + jxx) * (1 + jyy) - jxy * jxy);
                    x0 -= ((1 + jyy) * rx - jxy * ry) / det; y0 -= (-jxy * rx + (1 + jxx) * ry) / det;
                }
                mx = dx; my = dy;
                double ax, ay;
                h = sh + w.Height(x0, y0, t, cell, f, waterDepth, depthX, depthY, out gx, out gy, true);
                if (o != null && f < 1) { h += o.Height(x0, y0, t, cell, 1 - f, waterDepth, depthX, depthY, out ax, out ay, true); gx += ax; gy += ay; }
                gx += sx; gy += sy;
                double dj = Math.Max(0.05, (1 + jxx) * (1 + jyy) - jxy * jxy);
                double ex = ((1 + jyy) * gx - jxy * gy) / dj, ey = (-jxy * gx + (1 + jxx) * gy) / dj;
                gx = ex; gy = ey;
            }
            else if (w != null && !fft)
            {
                double f = Math.Max(0, Math.Min(1, (t - BlendStart) / BlendSeconds));
                double ax, ay;
                var o = OldWaves;
                // the drawn surface is each rest point x0 carried to x0 + D(x0) (both wave sets' motion together: the GPU moves each
                // vertex by their sum). The water at (x, y) is the rest point that lands there: Newton on x0 + D(x0) = (x, y).
                double x0 = x, y0 = y, jxx = 1, jxy = 0, jyy = 1, dx = 0, dy = 0;
                for (int it = 0; it < 6; it++)
                {
                    double wh = 0; dx = 0; dy = 0; jxx = 1; jxy = 0; jyy = 1;
                    w.Displace(x0, y0, t, cell, f, ref dx, ref dy, ref jxx, ref jxy, ref jyy, ref wh);
                    if (o != null && f < 1) o.Displace(x0, y0, t, cell, 1 - f, ref dx, ref dy, ref jxx, ref jxy, ref jyy, ref wh);
                    if (rest) break;
                    double rx = x0 + dx - x, ry = y0 + dy - y;
                    if (rx * rx + ry * ry < 1e-10) break;
                    double det = Math.Max(0.05, jxx * jyy - jxy * jxy);
                    x0 -= (jyy * rx - jxy * ry) / det; y0 -= (-jxy * rx + jxx * ry) / det;
                }
                mx = dx; my = dy;
                h = w.Height(x0, y0, t, cell, f, waterDepth, depthX, depthY, out gx, out gy);
                if (o != null && f < 1) { h += o.Height(x0, y0, t, cell, 1 - f, waterDepth, depthX, depthY, out ax, out ay); gx += ax; gy += ay; }
                // the slope over the moved surface: grad h(x) = J^-T grad H(x0) (J is symmetric)
                double dj = Math.Max(0.05, jxx * jyy - jxy * jxy);
                double ex = (jyy * gx - jxy * gy) / dj, ey = (-jxy * gx + jxx * gy) / dj;
                gx = ex; gy = ey;
            }
            var r = Ripples;
            if (r != null) { double rx, ry; h += r.Height(x, y, out rx, out ry); gx += rx; gy += ry; }
            // stage 3: a cover of ice damps the water under it -- still under 5 cm of ice or more, so the waves neither show
            // through the ice nor lift a swimmer under it (SeaIce)
            if (Sheet != null && Sheet.Ice != null && Sheet.IceCells > 0)
            {
                double open = 1 - IceAt(x, y) / IceCalm;
                if (open < 1) { if (open < 0) open = 0; h *= open; gx *= open; gy *= open; mx *= open; my *= open; }
            }
            return h;
        }

        /// <summary>2026-12-13 THE DISPLAYED SURFACE (DisplayedSea): the moving surface above the still level at lake-plane (x, y) m as the
        /// GPU DRAWS it -- the leased display pair blended at the presentation clock's place (frac), the Fourier amplitude scale of a shared
        /// pair, the horizontal chop undone by Newton (x0 + D(x0) = (x, y): a vertex moves with its water), the shore's cap -- and not the
        /// latest published pair at the sim clock (Surface, for buoyancy and physics, is untouched). bed &lt; 0: the depth is not known.</summary>
        internal double SurfaceDisplayed(double x, double y, double t, FftSea.Pair pair, double frac, double fftScale, double bed)
        {
            if (pair == null || pair.Cur == null) { double gx0, gy0; return Surface(x, y, t, 0, out gx0, out gy0); }
            if (!(fftScale > 0)) fftScale = 1;
            double sa = FftSea.ShoreScale(pair.Cur, bed);
            double x0 = x, y0 = y, sh = 0, dx, dy, sx, sy, jxx, jxy, jyy;
            for (int it = 0; it < 12; it++)
            {
                if (sa <= 0) { sh = 0; break; }
                FftSea.SampleFrac(pair, frac, x0, y0, sa, sa, sa, out sh, out dx, out dy, out sx, out sy, out jxx, out jxy, out jyy);
                sh *= fftScale; dx *= fftScale; dy *= fftScale; jxx *= fftScale; jxy *= fftScale; jyy *= fftScale;
                double rx = x0 + dx - x, ry = y0 + dy - y;
                if (rx * rx + ry * ry < 1e-10) break;
                double det = Math.Max(0.05, (1 + jxx) * (1 + jyy) - jxy * jxy);
                x0 -= ((1 + jyy) * rx - jxy * ry) / det; y0 -= (-jxy * rx + (1 + jxx) * ry) / det;
            }
            double h = sh;
            var w = Waves;
            if (w != null)
            {
                double f = Math.Max(0, Math.Min(1, (t - BlendStart) / BlendSeconds)), ax, ay;
                h += w.Height(x0, y0, t, 0, f, bed, 0, 0, out ax, out ay, true);
                var o = OldWaves;
                if (o != null && f < 1) h += o.Height(x0, y0, t, 0, 1 - f, bed, 0, 0, out ax, out ay, true);
            }
            if (bed >= 0)
            {
                double capH = 0.78 * bed, mag = Math.Max(Math.Abs(h), 1e-3), keep = Math.Max(0, Math.Min(1, capH / mag));
                h *= keep * keep * (3 - 2 * keep);
            }
            var r = Ripples;
            if (r != null) { double rx, ry; h += r.Height(x, y, out rx, out ry); }
            if (Sheet != null && Sheet.Ice != null && Sheet.IceCells > 0)
            {
                double open = 1 - IceAt(x, y) / IceCalm;
                if (open < 1) h *= Math.Max(0, open);
            }
            return h;
        }

        /// <summary>CHOSEN: the ice (m) under which the water is still.</summary>
        internal const double IceCalm = 0.05;
        /// <summary>The ice over lake-plane (x, y) m (0 off the tile or open).</summary>
        public double IceAt(double x, double y)
        {
            var L = Sheet; if (L == null || L.Ice == null) return 0;
            int n = L.Grid.N, cx = (int)Math.Floor(x / L.Grid.Cell), cy = (int)Math.Floor(y / L.Grid.Cell);
            return cx < 0 || cy < 0 || cx >= n || cy >= n ? 0 : L.Ice[cx + n * cy];
        }

        /// <summary>2026-10-25 lake-plane point (x, y) m lies on the sheet's grid (its bed is known there).</summary>
        internal bool InGrid(double x, double y)
        {
            if (Sheet == null) return false;
            var g = Sheet.Grid; double u = x / g.Cell, v = y / g.Cell;
            return u >= 0 && v >= 0 && u < g.N && v < g.N;
        }

        /// <summary>Lake-plane coordinates (metres, along the grid's E1 and E2) of a world point.</summary>
        public Vector2D Plane(Vector3D world)
        {
            var uv = Sheet.Grid.UV(world - Centre);
            return new Vector2D(uv.X * Sheet.Grid.Cell, uv.Y * Sheet.Grid.Cell);
        }
    }

    internal static class WaterBody
    {
        static volatile WaterLake[] _snap = new WaterLake[0];
        static readonly Dictionary<object, WaterLake> _keep = new Dictionary<object, WaterLake>();
        static readonly List<WaterLake> _want = new List<WaterLake>();
        internal static int Lakes { get { return _snap.Length; } }
        internal static WaterLake[] All { get { return _snap; } }
        /// <summary>Game time in seconds (the surface's clock; stops when the game pauses).</summary>
        internal static double Time;     // written by the game thread only; an aligned double reads whole on x64
        internal static long Queries, Hits, FrozenHits;   // FrozenHits: of the hits, those under a walkable crust (2026-10-28)

        /// <summary>Game thread, every update: rebuild the snapshot if the set of built lakes changed.
        /// Compares in place first, so an unchanged frame allocates nothing.</summary>
        internal static void Refresh()
        {
            var cur = _snap;
            int k = 0; bool same = true;
            var surf = SheetLakes.Surface;
            bool seaUp = SeaIsUp();
            if (surf != null)
            {
                var sites = SheetLakes.Sites();
                while (sites.MoveNext())
                {
                    var s = sites.Current;
                    if (Drawn(s, seaUp)) { if (k >= cur.Length || !ReferenceEquals(cur[k].Key, s.Lake)) same = false; k++; }
                }
            }
            var pockets = HopelessWater.Lakes.Instances();
            while (pockets.MoveNext())
            {
                var l = pockets.Current;
                if (Usable(l)) { if (k >= cur.Length || !ReferenceEquals(cur[k].Key, l.Result)) same = false; k++; }
            }
            if (same && k == cur.Length) return;

            // A lake already in the snapshot keeps its object (its waves and ripples go on).
            var keep = _keep;
            var want = _want;
            keep.Clear();
            want.Clear();
            foreach (var e in cur) keep[e.Key] = e;
            WaterLake was;
            if (surf != null)
                foreach (var s in SheetLakes.All)
                    if (Drawn(s, seaUp))
                    {
                        bool reused = keep.TryGetValue(s.Lake, out was);
                        var lake = reused ? was : new WaterLake { Name = s.Kind + " " + s.Id, Sheet = s.Lake, Centre = surf.Centre, Key = s.Lake, Liquid = s.Liquid, U10 = s.U10, FetchM = s.Fetch, Body = s.Body, Salt = s.Salt };
                        lake.PlanetId = surf.PlanetId;
                        // v0.2.4: smooth reveal for newly appearing manifest lakes > 400 m away
                        if (!reused && lake.Body >= 0 && s.Distance > 400)
                            lake.RevealStart = Time;
                        want.Add(lake);
                    }
            foreach (var l in HopelessWater.Lakes.All)
                if (Usable(l)) want.Add(keep.TryGetValue(l.Result, out was) ? was : new WaterLake { Name = "pocket " + l.Id, Pocket = l.Result, Key = l.Result });
            _snap = want.ToArray();
            Log.Line("water body: " + want.Count + " lake(s) can now be swum in" + (want.Count > 0 ? " -- " + string.Join(", ", want.ConvertAll(e => e.Name)) : ""));
            keep.Clear();
            want.Clear();
        }

        static bool Usable(Site s) { return s.State == "built" && s.Lake != null && s.Lake.Error == null && s.Lake.Wet != null; }
        static bool SeaIsUp()
        {
            var sites = SheetLakes.Sites();
            while (sites.MoveNext())
            {
                var s = sites.Current;
                if (s.Kind == "sea" && s.Body == -1 && s.State == "built" && s.Lake != null) return true;
            }
            return false;
        }
        // The 256 m saved-ratio tile is a second gravity grid on the sea, and an orphaned airborne square on a lake-only manifest.
        static bool Drawn(Site s, bool seaUp) { return Drawn(s, seaUp, SheetLakes.ManifestSuppressesSavedOcean); }
        internal static bool Drawn(Site s, bool seaUp, bool manifestNoSea) { return Usable(s) && !((seaUp || manifestNoSea) && s.Kind == "ocean"); }
        static bool Usable(Lake l) { return l.Result != null && l.Result.Block != null && l.Result.Water != null; }

        internal static void Clear() { _snap = new WaterLake[0]; }

        /// <summary>The lake whose column holds p, deepest-first if two overlap. Any thread.</summary>
        /// <summary>2026-10-29 (the Torch test; Revale's multiplayer note of 10-29, point 5): THE WATER A FORCE FEELS IN MULTIPLAYER IS THE
        /// CALM LEVEL. A grid the player flies is simulated on his machine (MyCubeGrid.IsClientPredicted) and on the server, and both
        /// must feel the same water, or the player sees his ship sink and pop back. The waves are not yet the same on two machines:
        /// a body's tile is centred on each machine's own player (SheetLakes.ScanBodies: Centre = pdir), and the waves' seed and
        /// phase come from that tile, so the server and a player compute different crests at the same place. The still level is the
        /// same everywhere (the manifest, the saved ratio). So in multiplayer, ships and swimmers (and the breath check, the
        /// server's) take the still level; the waves are still DRAWN on each player's screen. Single player: unchanged. Hydro's
        /// rivers (not a WaterLake) are left as they are. Undo when the waves are anchored to the planet, not to a tile.</summary>
        internal static WaterSample ForForce(WaterSample s)
        {
            if (s.Hit && s.Owner != null && s.Wave != 0 && HopelessWorlds.Net.Multiplayer) { s.Depth -= s.Wave; s.Wave = 0; ForceCalmed++; }
            return s;
        }
        internal static long ForceCalmed;
        /// <summary>2026-10-29 (the efficiency check, test/BuoyBench): the water a force feels at p (HydroLink.At, then ForForce). In
        /// multiplayer the waves are not summed at all -- the calm level is all a force takes there, and the wave sum was 96 % of a
        /// ship's force cost (0.35 ms a tick for a 2,880-block barge on a 2.3 m sea; 0.012 ms calm). Single player: HydroLink.At.</summary>
        internal static WaterSample ForceAt(Vector3D p)
        {
            if (!HopelessWorlds.Net.Multiplayer) return HydroLink.At(p);
            _calm = true;
            try { return ForForce(HydroLink.At(p)); } finally { _calm = false; }
        }
        /// <summary>The same for Water's own bodies only (WaterBody.At): the swimmer and his breath.</summary>
        internal static WaterSample ForceAtBody(Vector3D p)
        {
            if (!HopelessWorlds.Net.Multiplayer) return At(p);
            _calm = true;
            try { return ForForce(At(p)); } finally { _calm = false; }
        }
        [ThreadStatic] static bool _calm;

        internal static WaterSample At(Vector3D p)
        {
            Interlocked.Increment(ref Queries);
            var best = new WaterSample { Depth = double.NaN };
            // 2026-10-26 stage B part 2: over a block of Hydro's region that Hydro owns by depth (the shallows), the manifest's bodies are
            // Hydro's to swim (HydroLink.At then asks Hydro's SurfaceAt, which answers there): one swimmer, as one surface is drawn
            var own = HydroLink.Own; bool aside = own != null && own.At(p);
            foreach (var e in _snap)
            {
                WaterSample s;
                if (aside && e.Sheet != null && e.Body >= -1) { Interlocked.Increment(ref HydroLink.OwnSteppedAside); continue; }
                if (!(e.Sheet != null ? Sheet(e, p, out s) : Pocket(e, p, out s))) continue;
                if (!best.Hit || s.Depth > best.Depth) best = s;
            }
            WaterSample ringS;
            if (best.Hit) { Interlocked.Increment(ref Hits); if (best.Frozen) Interlocked.Increment(ref FrozenHits); }
            else if (RingWater.At(p, out ringS)) { Interlocked.Increment(ref Hits); return ringS; }   // 2026-11-10 a ringworld's water (Hopeless Ring)
            else
            {
                bool inLakeTile, inSeaTile;
                InTiles(p, out inLakeTile, out inSeaTile);
                if (!inLakeTile)                                          // 2026-10-28: a built lake tile owns its basin; a built sea tile owns the sea (no coarse ocean mask leak onto dry hills)
                {
                    WaterSample still;
                    if (SheetLakes.Still(p, out still, !inSeaTile))
                    {
                        PlanetWater.Freeze(ref still);                       // the manifest's ice where no tile is built (2026-10-28)
                        Interlocked.Increment(ref Hits); if (still.Frozen) Interlocked.Increment(ref FrozenHits);
                        return still;
                    }
                }
            }
            return best;
        }

        /// <summary>2026-10-28 performance pass (VoxelIce): the sheet lakes whose tile square holds any of the points (a window's middle and
        /// corners), into the list.</summary>
        internal static void TilesAt(IList<Vector3D> pts, List<WaterLake> into)
        {
            into.Clear();
            foreach (var e in _snap)
            {
                if (e.Sheet == null) continue;
                var g = e.Sheet.Grid;
                foreach (var p in pts)
                {
                    Vector3D rel = p - e.Centre; double r = rel.Length(); if (r < 1 || Vector3D.Dot(rel / r, g.Up) < 0.5) continue;
                    var uv = g.UV(rel); if (uv.X >= 0 && uv.Y >= 0 && uv.X < g.N && uv.Y < g.N) { into.Add(e); break; }
                }
            }
        }

        /// <summary>2026-10-28 performance pass (VoxelIce, a column a call): p's water from these lakes alone -- their tiles' own test, the
        /// deepest -- which is what At gives inside a built tile (there the manifest's still water is not asked, InTile). False: At must answer
        /// (p in none of their squares, or a block of Hydro's own shallows, where the sheets step aside). NOT asked here: Hydro's own surface
        /// (HydroLink.At asks it where no tile water is); VoxelIce asks At itself for the columns where that matters (a beach by the level).</summary>
        internal static bool AtTiles(List<WaterLake> lakes, Vector3D p, out WaterSample best)
        {
            best = new WaterSample { Depth = double.NaN };
            var own = HydroLink.Own; if (own != null && own.At(p)) return false;
            bool inside = false;
            for (int i = 0; i < lakes.Count; i++)
            {
                var e = lakes[i]; var g = e.Sheet.Grid; Vector3D rel = p - e.Centre; double r = rel.Length();
                if (r < 1 || Vector3D.Dot(rel / r, g.Up) < 0.5) continue;
                var uv = g.UV(rel); if (!(uv.X >= 0 && uv.Y >= 0 && uv.X < g.N && uv.Y < g.N)) continue;
                inside = true;
                WaterSample s;
                if (Sheet(e, p, out s) && (!best.Hit || s.Depth > best.Depth)) best = s;
            }
            if (!inside) return false;
            Interlocked.Increment(ref Queries);
            if (best.Hit) { Interlocked.Increment(ref Hits); if (best.Frozen) Interlocked.Increment(ref FrozenHits); }
            return true;
        }

        /// <summary>Is p over a built lake tile or built sea tile (in its square)? There the tile's closed basin / shore is the water;
        /// the manifest's coarse mask is not allowed to override dry ground inside that tile.</summary>
        internal static void InTiles(Vector3D p, out bool inLake, out bool inSea, long planetId = 0)
        {
            inLake = false; inSea = false;
            foreach (var e in _snap)
            {
                if (e.Sheet == null || e.Body < -1 || (planetId != 0 && e.PlanetId != planetId)) continue;
                if (!InTile(e, p - e.Centre)) continue;
                if (e.Body >= 0) inLake = true;
                else inSea = true;
            }
            if (inLake && inSea) return;
            foreach (var e in SheetLakes.DryManifestTiles)
            {
                if ((planetId != 0 && e.PlanetId != planetId) || !InTile(e, p - e.Centre)) continue;
                if (e.Body >= 0) inLake = true;
                else inSea = true;
            }
        }

        internal static bool InTile(WaterLake e, Vector3D relative)
        {
            var g = e.Sheet.Grid;
            double r = relative.Length();
            if (r < 1 || Vector3D.Dot(relative / r, g.Up) < 0.5) return false;
            var uv = g.UV(relative);
            return uv.X >= 0 && uv.Y >= 0 && uv.X < g.N && uv.Y < g.N;
        }

        static bool Sheet(WaterLake e, Vector3D p, out WaterSample s)
        {
            s = default(WaterSample);
            var L = e.Sheet; var g = L.Grid;
            Vector3D rel = p - e.Centre;
            double r = rel.Length();
            if (r < 1) return false;
            Vector3D dir = rel / r;
            if (Vector3D.Dot(dir, g.Up) < 0.5) return false;          // the other side of the planet
            var uv = g.UV(dir);
            int x = (int)Math.Floor(uv.X), y = (int)Math.Floor(uv.Y), n = g.N;
            if (x < 0 || y < 0 || x >= n || y >= n) return false;
            if (!Covered(L, uv.X, uv.Y)) return false;
            double surfaceR = g.R0 + L.Level;
            double bedFloor = L.Ground != null ? Math.Min(surfaceR, g.R0 + L.Ground[x + n * y]) : 0.0;
            if (PlanetWater.BelowBedrock(r, bedFloor, surfaceR)) return false;
            if (Crust(e, L, rel, r, dir, ref s)) return true;
            s.Hit = true; s.Centre = e.Centre; s.Up = dir; s.Lake = e.Name; s.Owner = e;
            s.SurfaceRadius = surfaceR;
            double gx, gy;
            s.Wave = !_calm && (e.Waves != null || e.Ripples != null) ? e.Surface(uv.X * g.Cell, uv.Y * g.Cell, Time, 0, out gx, out gy) : 0;   // _calm: ForceAt
            s.Depth = s.SurfaceRadius + s.Wave - r;
            return true;
        }

        /// <summary>2026-10-28: the tile's ice at p -- under a walkable crust the water is still (Frozen; the still level, no waves: the
        /// moving surface is not asked for, so a frozen lake costs no wave sum).</summary>
        static bool Crust(WaterLake e, SheetLake L, Vector3D rel, double r, Vector3D dir, ref WaterSample s)
        {
            if (SeaIce.Off || L.Ice == null || L.IceCells == 0) return false;
            double h = SeaIce.At(L, rel);
            if (h < IceModel.Walkable) return false;
            s.Hit = true; s.Frozen = true; s.Ice = h; s.Centre = e.Centre; s.Up = dir; s.Lake = e.Name; s.Owner = e;
            s.SurfaceRadius = L.Grid.R0 + L.Level; s.Wave = 0; s.Depth = s.SurfaceRadius - r;
            s.IceTop = s.SurfaceRadius + IceModel.Freeboard(h, SeaIce.Density(e));
            return true;
        }

        /// <summary>True where SheetMesher draws water: grid coordinates (u, v) in cells. Game-free.</summary>
        internal static bool Covered(SheetLake L, double u, double v)
        {
            int n = L.Grid.N, x = (int)Math.Floor(u), y = (int)Math.Floor(v);
            if (x < 0 || y < 0 || x >= n || y >= n) return false;
            int i = x + n * y;
            if (L.Wet[i] && (L.Band == null || !L.Band[i])) return true;
            if (L.Band == null) return L.Ring != null && L.Ring[i];
            if (!L.Band[i]) return false;
            int S = L.Sub; long fn = (long)n * S;
            long fx = Math.Min((long)x * S + S - 1, Math.Max((long)x * S, (long)Math.Floor(u * S)));
            long fy = Math.Min((long)y * S + S - 1, Math.Max((long)y * S, (long)Math.Floor(v * S)));
            long f = fx + fn * fy;
            return L.FineWet.Contains(f) || L.FineRing.Contains(f);
        }

        // Rendering-only contour through the centres of the fine shoreline cells.
        // Physics and the lake solver continue to use Covered's exact wet cells.
        // Bilinear interpolation rounds the square corners of the 1.9 m cells
        // without a second mesh, terrain query, or per-pixel shoreline texture.
        internal static bool CoveredRender(SheetLake L, double u, double v)
        {
            if (L.Band == null) return Covered(L, u, v);
            int n = L.Grid.N, x = (int)Math.Floor(u), y = (int)Math.Floor(v);
            if (x < 0 || y < 0 || x >= n || y >= n) return false;
            if (!L.Band[x + n * y]) return L.Wet[x + n * y];
            int S = L.Sub;
            double px = u * S - .5, py = v * S - .5;
            int fx = (int)Math.Floor(px), fy = (int)Math.Floor(py);
            double tx = px - fx, ty = py - fy;
            double a = FineRenderCell(L, fx, fy), b = FineRenderCell(L, fx + 1, fy);
            double c = FineRenderCell(L, fx, fy + 1), d = FineRenderCell(L, fx + 1, fy + 1);
            return ((a + (b - a) * tx) * (1 - ty) + (c + (d - c) * tx) * ty) >= .45;
        }

        static int FineRenderCell(SheetLake L, int fx, int fy)
        {
            int S = L.Sub, fn = L.Grid.N * S;
            if (fx < 0 || fy < 0 || fx >= fn || fy >= fn) return 0;
            int cx = fx / S, cy = fy / S, ci = cx + L.Grid.N * cy;
            if (!L.Band[ci]) return L.Wet[ci] ? 1 : 0;
            long f = (long)fx + (long)fn * fy;
            return L.FineWet.Contains(f) || L.FineRing.Contains(f) ? 1 : 0;
        }

        static bool Pocket(WaterLake e, Vector3D p, out WaterSample s)
        {
            s = default(WaterSample);
            var R = e.Pocket;
            Vector3D rel = p - R.Centre;
            double r = rel.Length();
            if (r < 1) return false;
            Vector3D up = rel / r;
            Vector3D q = p;
            // Above the level: look at the voxel just under the surface straight below.
            if (r > R.LevelRadius) q = p - up * (r - R.LevelRadius + 0.5);
            if (!PocketWater(R, q)) return false;
            s.Hit = true; s.Centre = R.Centre; s.Up = up; s.Lake = e.Name; s.Owner = e;
            s.SurfaceRadius = R.LevelRadius;
            s.Depth = R.LevelRadius - r;
            return true;
        }

        static bool PocketWater(LakeResult R, Vector3D w)
        {
            Vector3D v = w - R.BlockOrigin;
            int x = (int)Math.Round(v.X), y = (int)Math.Round(v.Y), z = (int)Math.Round(v.Z);
            var b = R.Block;
            if (x < 0 || y < 0 || z < 0 || x >= b.NX || y >= b.NY || z >= b.NZ) return false;
            return R.Water[b.Index(x, y, z)];
        }
    }
}
