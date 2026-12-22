// HYDRATION (0.7.0): a planet that ships its water gets it from Hydro by itself -- no command typed.
//
// Owner, 2026-10-17: "The bodies of water on the planet need to be able to call upon the different functions
// within hopeless hydro to provide water in the needed locations. You will need to automate the commands into a
// hydration system for the planet that allows basins and springs to fill dynamically and provide water for lakes
// and oceans and flowing rivers and streams" -- and: "Hopeless hydro already exists."
//
// So nothing here moves water. This file only DECIDES, from a manifest the planet's own mod ships, which of
// Hydro's existing functions to call and where, then calls them as the player moves:
//   ocean            Sea.AtLevel at the sea radius            (what "/hydro sea radius" does)
//   lake             Sea.AtLevel at that lake's level         (its seed is the lake's deepest point)
//   ocean/closed lake  a "level" Source holding the level both ways while rivers pour in (Sources.cs)
//   spring           a Source with no target at a river head, at the head's discharge
//   river arriving   the same, at the first node inside the region, at the discharge arriving from upstream
//   flow gained      the same, at the node where the gain along a reach has added up (side streams too small
//                    to draw, and the ground's own runoff)
//   river leaving    a draining Source at the last node inside (the region's edge is a wall)
// The region follows the player: an empty region already moves itself (RegionAt); a hydrated one is cleared
// and hydrated again where the player now is, since its water is a function of the manifest, not of history.
//
// THE MANIFEST (little-endian, written by the planet's bake; <mod>/Data/Hydro/<planet subtype>.hydro):
//   "HHYD" int32 version(1)
//   int32 n + n bytes: the planet's own mark -- its UTF-8 text, every byte XOR 0x5A. The text up to the first '/'
//        is the planet subtype this manifest belongs to; Hydro reads it and uses the manifest only on that planet
//   double R (m), double min radius (R(1 + HillMin): the planet definition's lowest surface, which the game
//        reports as MyPlanet.MinimumRadius -- so a planet spawned at another size scales every radius, width
//        and discharge here by its own size), double sea radius (m from the centre; NaN = no ocean)
//   int32 W, int32 H, then W*H/8 bytes: ocean mask, a bit per lat/lon cell, rows from the north pole, columns
//        from longitude -pi; bit (j*W+i) is byte >> 3, bit & 7. (lat = asin(y), lon = atan2(x, -z): the same
//        lat/lon the planet's own maps use.)
//   int32 nLakes, then per lake: float dx, dy, dz (deepest point), double level radius, float area m^2 (0: a dry
//        basin -- a playa; rivers reaching it are drained there, nothing is filled),
//        byte endorheic (1: no outlet -- it keeps its level by evaporation, so its level is held),
//        int32 outlet (the node where the river leaving it starts; -1 none)
//   int32 nNodes, then per node: float dx, dy, dz, double water-surface radius, float Q m^3/s, float width m,
//        int32 down (>= 0 the next node; -1 the ocean; <= -2 lake (-2 - down)), byte stage
//        (0 spring, 1 stream, 2 beck, 3 river, 4 rapids, 5 basin -- the Star Citizen river stages)
using System;
using System.Linq;
using System.Collections.Generic;
using System.IO;
using VRageMath;
using HopelessWorlds;

namespace HopelessHydro
{
    /// <summary>What to call, and where, to water one region from a manifest. Game-free (offline checks).</summary>
    internal sealed class HydrationPlan
    {
        internal static bool HoldInflow;   // 2026-11-11 test switch only: the old way (an inflow holds a level, CS1). Default: it gives its flow Q.
        internal struct Job { public string Kind; public int Seed; public double Level; public int Lake; }

        public readonly List<int> SeaSeeds = new List<int>();         // ocean columns, likeliest-deep first
        public readonly List<Job> Lakes = new List<Job>();
        public readonly List<Source> Sources = new List<Source>();
        public double SeaLevel = double.NaN;                          // on the region's reference
        public double SeaInflow;                                      // rivers reaching the ocean inside the region
        public double LakeFedQ;                                       // rivers leaving lakes filled in the region
        public int NodesInside, Heads, Entries, Gains, Exits, LakeFed;
        public int Mouths, MouthColumns;                              // 2026-11-09: mouth zones (river meets Water's sea or lake at its level)
        public readonly List<int> Walls = new List<int>();            // 2026-11-09: the body's columns round each zone (Basin.Wall)
        public int SeaEdgeColumns;                                    // 2026-11-10: columns added to BodyLevel by Water's sea-edge rule
        public float[] BodyLevel;                                     // 2026-11-10: Water's sea/lake level over each column (NaN none): Basin.Blocked
        public readonly HashSet<int> MouthHeld = new HashSet<int>();  // 2026-11-09: the zones' columns (Water draws them; Hydro fades out over them)
        public int LakesSpilling, ChannelOverflows, ChannelPonds;
        public readonly List<string> PathEnds = new List<string>();   // how each prefill path ended (probe: "sea at 512,700 after 594 steps")
        public int ChannelReaches, ChannelColumns, ChannelSteps; public double ChannelM3;
        public bool RiversSkipped;   // 2026-11-07: Rivers was off when this plan was made
        public readonly List<string> ExitsTo = new List<string>();   // 2026-10-26: the body each river leaving the square flows on into          // 0.9.2: the prefill (m^3 an upper bound: columns already wet take less)
        // 0.7.1 PLACEMENT CHECK: the manifest against the planet's own ground, before anything is filled.
        public bool PlacementChecked, OceanRefused;
        public int OceanCellsChecked, OceanCellsHigh, SeedsOnHighGround, LakesRefused;

        /// <summary>CHOSEN: ground this far above the sea still counts as under it (the mask's cells are ~92 m; a
        /// core cell can hold a rock or a sand bar). Same tolerance for a lake's seed against its level.</summary>
        internal const double PlacementTol = 30;
        /// <summary>CHOSEN: below this share of ocean cells on ground under the sea, the manifest does not describe
        /// this ground (wrong planet, wrong frame, edited world) and the ocean is refused: water in the wrong place is
        /// worse than none.</summary>
        internal const double MinPlacement = 0.9;

        /// <summary>The height gate. 'above' is the player's height over the surface they would see: the sea where
        /// the manifest says ocean (and the ground is under it), otherwise the ground -- so a land basin below sea
        /// level is measured from its floor, and a sea is measured from its surface, never from its bed.</summary>
        internal static bool Reach(double playerR, double groundR, double seaR, bool ocean, double maxHeight, out double above)
        {
            double seen = ocean && !double.IsNaN(seaR) ? Math.Max(groundR, seaR) : groundR;
            above = playerR - seen;
            return above <= maxHeight;
        }

        internal enum Next { Wait, Adopt, Keep, Remake }

        /// <summary>What hydration does with the region there is (0.7.3, game-free). manual: it has a command's
        /// source; ours: it has a hydration source; held: it holds water; isFor: it is the region hydration made or
        /// adopted; near: the player is within Follow of its centre.
        ///   a command's water, or water without a hydration source      -> Wait (never thrown away)
        ///   a region that came back with the save and HOLDS water         -> Adopt (kept as it is)
        ///   a region that came back with the save EMPTY                   -> Remake (0.7.0's empty region in the
        ///                                                                    owner's save sat there forever)
        ///   hydration's own region, player near, sources or water in it   -> Keep
        ///   hydration's own region emptied by "/hydro clear"              -> Remake ("clear hands it back to the
        ///                                                                    planet's own water", as the log says)
        ///   anything else (player moved off, no region of ours)           -> Remake</summary>
        internal static Next Decide(bool manual, bool ours, bool held, bool isFor, bool near)
        {
            if (manual || (!ours && held)) return Next.Wait;
            if (!isFor && ours) return held ? Next.Adopt : Next.Remake;
            if (isFor && near && (ours || held)) return Next.Keep;
            return Next.Remake;
        }

        /// <summary>Whether a fill may start at column c: 0 wait (its ground is not read yet -- starting now fails
        /// with "ground not found" and burns a try, which is what happened on Gaian), 1 ready, 2 read and still
        /// unknown (roofed or bottomless: skip it, it is not a try).</summary>
        internal static int SeedState(Region R, int c)
        {
            if (R.Basin.Known[c]) return 1;
            return R.TileRead(c % R.N, c / R.N) ? 2 : 0;
        }

        /// <summary>0.9.2: Manning's normal depth of a wide channel (hydraulic radius ~ depth): Q = (1/n) W h^(5/3) S^(1/2),
        /// so h = (Q n / (W sqrt S))^(3/5). Metres; Q m^3/s, W m, S m/m.</summary>
        internal static double NormalDepth(double Q, double W, double S, double n)
        {
            if (!(Q > 0) || !(W > 0) || !(S > 0)) return 0;
            return Math.Pow(Q * n / (W * Math.Sqrt(S)), 0.6);
        }

        /// <summary>2026-10-26 CHOSEN: how far a source is moved to the riverbed (the lowest ground) -- one planet-model cell (about 184 m on a
        /// 60 km planet at 4 texels a cell): a node is its cell's centre, and a straight reach between two can cross the region's edge that far off
        /// the valley (MEASURED on EarthLike, PlaceCheck: an edge spawner 129 m above its valley 120 m away at half a cell).</summary>
        internal const double SnapM = 190;

        static Vector3D DirAt(Region R, double x, double y) { return Vector3D.Normalize(R.PlanePoint(x, y) - R.Centre); }

        /// <summary>Move (x, y) to the lowest ground within r columns (inside the region): every column within the reach is read (once per
        /// source: at most ~7,900 reads for 100 m at 2 m). Returns that ground on the region's reference.</summary>
        internal static double SnapLow(Region R, Func<Vector3D, double> ground, ref double x, ref double y, double r)
        {
            int N = R.N; double bx = x, by = y, bh = double.PositiveInfinity;
            int cx0 = (int)Math.Floor(x), cy0 = (int)Math.Floor(y), ri = (int)Math.Ceiling(r);
            for (int dy = -ri; dy <= ri; dy++)
                for (int dx = -ri; dx <= ri; dx++)
                {
                    if (dx * dx + dy * dy > r * r + 1e-9) continue;
                    int i = cx0 + dx, j = cy0 + dy; if (i < 0 || j < 0 || i >= N || j >= N) continue;
                    double h = ground(DirAt(R, i + 0.5, j + 0.5)) - R.R0;
                    if (!double.IsNaN(h) && h < bh) { bh = h; bx = i + 0.5; by = j + 0.5; }
                }
            if (!double.IsInfinity(bh)) { x = bx; y = by; }
            return bh;
        }

        internal const int HollowMax = 20000;   // columns: a hollow larger than this is a pond the path ends in (CHOSEN: 8 hectares)

        /// <summary>From hollow column c, flood lowest-first until the water would run on down: returns the first column below the flood's
        /// level reached over its lowest rim (the path goes on from there), or -1 if the hollow is larger than HollowMax. The flooded columns
        /// are added to 'seen' (the path does not come back into them).</summary>
        internal static int Overflow(int N, Func<int, double> bedAt, int c, HashSet<int> seen, Func<int, int, double> offAt)
        {
            var heap = new SortedSet<KeyValuePair<double, int>>(Comparer<KeyValuePair<double, int>>.Create((a, b) => a.Key != b.Key ? a.Key.CompareTo(b.Key) : a.Value.CompareTo(b.Value)));
            var vis = new HashSet<int> { c }; heap.Add(new KeyValuePair<double, int>(bedAt(c), c)); double level = double.NegativeInfinity;
            while (heap.Count > 0 && vis.Count < HollowMax)
            {
                var top = heap.Min; heap.Remove(top);
                if (top.Key < level - 1e-6 && !seen.Contains(top.Value)) return top.Value;   // over the rim and going down again
                int i = top.Value % N, j = top.Value / N;
                level = Math.Max(level, top.Key);
                if ((i == 0 || j == 0 || i == N - 1 || j == N - 1) && !seen.Contains(top.Value))
                {   // on the square's border: it spills out only where the ground just past it is below the flood's level
                    for (int dj = -1; dj <= 1; dj++) for (int di = -1; di <= 1; di++)
                    {
                        int ii = i + di, jj = j + dj; if (ii >= 0 && jj >= 0 && ii < N && jj < N) continue;
                        if (offAt(ii, jj) < level - 1e-6) return top.Value;
                    }
                }
                seen.Add(top.Value);
                for (int dj = -1; dj <= 1; dj++) for (int di = -1; di <= 1; di++)
                {
                    if (di == 0 && dj == 0) continue; int ii = i + di, jj = j + dj; if (ii < 0 || jj < 0 || ii >= N || jj >= N) continue;
                    int cc = ii + N * jj; if (vis.Add(cc)) heap.Add(new KeyValuePair<double, int>(bedAt(cc), cc));
                }
            }
            return -1;
        }

        /// <summary>2026-10-26: the body a river flows on into, down its course from node d (the manifest's graph): "the sea", "lake L", "a dry
        /// basin", or "nowhere" (the graph ends without a mouth).</summary>
        internal static string MouthOf(Manifest m, int d)
        {
            int guard = 0;
            while (d >= 0 && guard++ < m.Nodes.Length) d = m.Nodes[d].Down;
            if (d == -1) return "the sea";
            if (d <= -2) { int L = -2 - d; return L < m.Lakes.Length && m.Lakes[L].Area > 0 ? "lake " + L : "a dry basin"; }
            return "nowhere";
        }

        /// <summary>Move an edge point along its edge to the lowest ground within r columns (the riverbed where it meets the edge), onto the
        /// edge's own column. Returns that ground.</summary>
        internal static double SnapEdge(Region R, Func<Vector3D, double> ground, ref double x, ref double y, double r)
        {
            int N = R.N;
            bool vertical = Math.Min(x, N - x) <= Math.Min(y, N - y);         // on the x = 0 or x = N edge
            double ex = vertical ? (x < N * 0.5 ? 0.5 : N - 0.5) : x, ey = vertical ? y : (y < N * 0.5 ? 0.5 : N - 0.5);
            double best = double.PositiveInfinity, bx = ex, by = ey;
            for (int s = -(int)Math.Ceiling(r); s <= (int)Math.Ceiling(r); s++)
            {
                double px = vertical ? ex : Math.Floor(ex + s) + 0.5, py = vertical ? Math.Floor(ey + s) + 0.5 : ey;
                if (px < 0 || py < 0 || px >= N || py >= N) continue;
                double h = ground(DirAt(R, px, py)) - R.R0;
                if (!double.IsNaN(h) && h < best) { best = h; bx = px; by = py; }
            }
            if (double.IsInfinity(best)) { x = ex; y = ey; return double.NaN; }
            // the window can end on the valley's side: walk on down along the edge to the riverbed's lowest point (MEASURED, PlaceCheck: an
            // edge spawner 7.5 m above the bed 3 columns past its window)
            for (int guard = 0; guard < 4 * (int)Math.Ceiling(r) + 8; guard++)
            {
                double nb = best, nx = bx, ny = by;
                // up to 4 columns each way: Keen's surface detail (up to 5 m on slopes) puts one-column bumps in a valley's side
                // (MEASURED on EarthLike's final surface: an edge spawner 5 m up, held by a bump one column from lower ground)
                // along every edge the point is on (at a corner: both)
                bool onX = bx < 1 || bx > N - 1, onY = by < 1 || by > N - 1;   // where the point IS now
                for (int st = -4; st <= 4; st++)
                {
                    if (st == 0) continue;
                    for (int e = 0; e < 2; e++)
                    {
                        if (e == 0 ? !onX : !onY) continue;
                        double px = e == 0 ? bx : bx + st, py = e == 0 ? by + st : by;
                        if (px < 0 || py < 0 || px >= N || py >= N) continue;
                        double h = ground(DirAt(R, px, py)) - R.R0;
                        if (!double.IsNaN(h) && h < nb) { nb = h; nx = px; ny = py; }
                    }
                }
                if (nb >= best) break;
                best = nb; bx = nx; by = ny;
            }
            x = bx; y = by; return best;
        }

        /// <summary>Liang-Barsky: the part [t0, t1] of the segment (ax, ay)-(bx, by) inside the square [0, N); false when none.</summary>
        internal static bool Clip(double ax, double ay, double bx, double by, int N, out double t0, out double t1)
        {
            t0 = 0; t1 = 1; double dx = bx - ax, dy = by - ay; double hi = N - 1e-6;
            double[] pp = { -dx, dx, -dy, dy }, qq = { ax, hi - ax, ay, hi - ay };
            for (int i = 0; i < 4; i++)
            {
                if (pp[i] == 0) { if (qq[i] < 0) return false; continue; }
                double t = qq[i] / pp[i];
                if (pp[i] < 0) { if (t > t1) return false; if (t > t0) t0 = t; }
                else { if (t < t0) return false; if (t < t1) t1 = t; }
            }
            return t1 > t0;
        }

        /// <summary>Rivers thinner than this are not given water of their own (they are inside the side-stream gain).</summary>
        internal const double MinQ = 0.01;
        /// <summary>A reach's gain is put in once it reaches this share of the river's flow (or at an exit/mouth).</summary>
        internal const double GainShare = 0.25;
        /// <summary>CHOSEN (0.9.2): the prefill's limits -- no channel deeper than MaxPrefill (m), none shallower than
        /// MinPrefill (it would be under the 2 mm drawn as dry anyway, and still run), slopes no flatter than this.</summary>
        internal const double MaxPrefill = 3.0, MinPrefill = 0.005, MinPrefillSlope = 1e-4;

        static bool Column(Region R, Vector3D dir, out double x, out double y)
        {
            double h;
            if (!R.ToGrid(R.Centre + dir * R.R0, out x, out y, out h)) return false;
            return x >= 0 && y >= 0 && x < R.N && y < R.N;
        }

        /// <summary>k: the planet's size against the manifest's (1 at the size it was baked for). Radii and widths
        /// scale by k, discharge by k^2 (the same rain on catchments k^2 larger).</summary>
        /// <summary>ground (0.7.1, optional): the planet's own ground RADIUS along a direction (the game's heightmap
        /// surface). With it the plan is checked against the ground before anything is filled (the placement check):
        /// ocean seeds on ground above the sea are dropped, the whole ocean is refused when under MinPlacement of its
        /// cells are under the sea, and a lake whose seed is above its own level is refused.</summary>
        /// <summary>2026-10-26 THE SPLIT (owner: "hydro only does river and stream operations water handles the rest"): the plan waters
        /// only the rivers and streams -- no ocean seeds or holder, no lake fills or holders (the sea and every lake are Hopeless Water's).
        /// A river's water leaves where its path meets the body that takes it ("hyd exit", named for it: Water's lake or sea); a lake's
        /// outlet river starts at its own spring (no lake of Hydro's spills into it). False: the old plan (sea and lakes too), kept for
        /// the checks of that code.</summary>
        internal static bool RiversOnly = true;
        /// <summary>2026-11-09: rivers meet Water's sea and lakes at their level in a mouth zone (see the plan); false: the old drain at the mouth.</summary>
        internal static bool MouthZones = true;
        internal const double MouthZoneW = 21, MouthZoneMinM = 16, MouthZoneMaxM = 256, MouthZoneMaxDepth = NearLod.SeaFull;   // depth: past 6 m the water is Water's alone (the stage B hand-over, NearLod.SeaFull) -- MEASURED 2026-11-09: deep held water (50 m+) made the solver's steps tiny (wave speed sqrt(g h)) and a Lab scene and PlaceCheck ran past their limits; max: GAME CHOICE, the cost (an eighth of a 2 km region's side); the GPU's plume (GpuMouths) goes on past it
        /// <summary>2026-11-07 RIVERS AND STREAMS OFF (owner: "I keep seeing what looks like sheet streams or rivers running around the world when
        /// I thought those where turned off"; 2026-11-05: "we will not mess with rivers or streams for now"). MEASURED in his log 2026-11-07 01:44:
        /// Hydro's hydration still placed the manifest's river springs and prefilled their channels ("source 8 (hyd channel) finished: ...
        /// 324 channel columns filled to Manning depth") -- those are the streams he saw. False: the plan places no river spring, inflow,
        /// exit or channel prefill; the region is still made, so poured water, springs and drains made by command keep working, and the
        /// sea and lakes (Hopeless Water's) are not touched. True: the rivers as before. Live: /hydro rivers on|off.</summary>
        internal static bool Rivers = false;

        public static HydrationPlan Make(Region R, Manifest m, double k = 1.0, Func<Vector3D, double> ground = null)
        {
            var p = new HydrationPlan();
            double k2 = k * k;
            int N = R.N;
            p.PlacementChecked = ground != null;
            // ---- the ocean: seeds where the mask says ocean all around, the most ocean nearby first
            if (!double.IsNaN(m.SeaRadius)) p.SeaLevel = m.SeaRadius * k - R.R0;   // the rivers' mouths need it, rivers only or not
            if (RiversOnly && MouthZones)
            {   // 2026-11-10: Water's bodies are Water's: their level over each column (Basin.Blocked keeps Hydro's water out from under them)
                var bl = new float[N * N]; bool any = false;
                for (int j = 0; j < N; j++) for (int i = 0; i < N; i++)
                {
                    var d = R.CellDir(i, j); float v = float.NaN;
                    if (!double.IsNaN(m.SeaRadius) && m.Ocean(d)) v = (float)p.SeaLevel;
                    else { int L = m.LakeAt(d); if (L >= 0 && L < m.Lakes.Length && m.Lakes[L].Area > 0) v = (float)(m.Lakes[L].Level * k - R.R0); }
                    bl[i + N * j] = v; if (!float.IsNaN(v)) any = true;
                }
                // 2026-11-10 Water's own sea rule (SheetLakes.BuildBodyTile): ground under the sea's level that touches the mask (OceanNear)
                // and joins a mask column through such ground is sea too. Measured (PlaceCheck C3 probe): 1099 of the 1333 wet columns outside
                // the channel lay there -- under Water's sea, but open to Hydro, which filled them from the mouth zone.
                if (ground != null && !double.IsNaN(m.SeaRadius))
                {
                    var cand = new bool[N * N]; var sq = new Queue<int>(); int added = 0;
                    for (int j = 0; j < N; j++) for (int i = 0; i < N; i++)
                    {
                        int c = i + N * j; var d = R.CellDir(i, j);
                        if (!float.IsNaN(bl[c])) { if (bl[c] == (float)p.SeaLevel) sq.Enqueue(c); continue; }
                        if (m.OceanNear(d) && ground(d) - R.R0 < p.SeaLevel) cand[c] = true;
                    }
                    while (sq.Count > 0)
                    {
                        int c = sq.Dequeue(), x = c % N, y = c / N;
                        for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++)
                        {
                            int xx = x + dx, yy = y + dy; if (xx < 0 || yy < 0 || xx >= N || yy >= N) continue;
                            int c2 = xx + N * yy; if (cand[c2]) { cand[c2] = false; bl[c2] = (float)p.SeaLevel; any = true; added++; sq.Enqueue(c2); }
                        }
                    }
                    p.SeaEdgeColumns = added;
                }
                if (any) p.BodyLevel = bl;
            }
            if (!double.IsNaN(m.SeaRadius) && !RiversOnly)
            {
                int st = Math.Max(8, N / 64);
                int g = (N + st - 1) / st;
                var oc = new bool[g * g];
                for (int b = 0; b < g; b++) for (int a = 0; a < g; a++) oc[a + g * b] = m.Ocean(R.CellDir(Math.Min(N - 1, a * st), Math.Min(N - 1, b * st)));
                var cand = new List<KeyValuePair<int, int>>();
                for (int b = 0; b < g; b++)
                    for (int a = 0; a < g; a++)
                    {
                        if (!oc[a + g * b]) continue;
                        int score = 0; bool core = true;
                        for (int db = -4; db <= 4; db++)
                            for (int da = -4; da <= 4; da++)
                            {
                                int aa = a + da, bb = b + db;
                                bool o = aa < 0 || bb < 0 || aa >= g || bb >= g ? true : oc[aa + g * bb];   // beyond the region: unknown, not land
                                if (o) score++;
                                else if (Math.Abs(da) <= 1 && Math.Abs(db) <= 1) core = false;
                            }
                        if (core) cand.Add(new KeyValuePair<int, int>(Math.Min(N - 1, a * st) + N * Math.Min(N - 1, b * st), score));
                    }
                cand.Sort((u, w) => w.Value.CompareTo(u.Value));
                double seaR = m.SeaRadius * k;
                foreach (var c in cand)
                {
                    if (ground != null)
                    {
                        double gr = ground(R.CellDir(c.Key % N, c.Key / N));
                        p.OceanCellsChecked++;
                        if (double.IsNaN(gr) || gr > seaR + PlacementTol) { p.OceanCellsHigh++; p.SeedsOnHighGround++; continue; }
                    }
                    p.SeaSeeds.Add(c.Key);
                }
                if (ground != null && p.OceanCellsChecked > 0 && p.OceanCellsChecked - p.OceanCellsHigh < MinPlacement * p.OceanCellsChecked)
                {
                    p.OceanRefused = true;
                    p.SeaSeeds.Clear();
                }
            }
            // ---- lakes whose deepest point is in the region (not with RiversOnly: every lake is Hopeless Water's)
            for (int L = 0; L < m.Lakes.Length && !RiversOnly; L++)
            {
                double x, y;
                if (m.Lakes[L].Area <= 0) continue;                  // a dry basin (playa): its rivers end there
                if (!Column(R, m.Lakes[L].Dir, out x, out y)) continue;
                if (ground != null)
                {
                    // 2026-10-26 the Cities: Skylines way: a lake's spawner sits in its hollow -- the lowest ground within SnapM of the model's point
                    double gb = SnapLow(R, ground, ref x, ref y, SnapM / R.Dx);
                    if (double.IsNaN(gb) || gb + R.R0 > m.Lakes[L].Level * k + PlacementTol) { p.LakesRefused++; continue; }
                }
                int seed = (int)x + N * (int)y;
                p.Lakes.Add(new Job { Kind = "lake", Seed = seed, Level = m.Lakes[L].Level * k - R.R0, Lake = L });
                // a closed lake is held at its level (evaporation takes its inflow); an open lake spills into its own outlet river and needs no holder
                // -- unless that outlet is outside the square: then its holder takes the inflow where the lake would pass it on (2026-10-26, no
                // water stood against the square's border)
                int ol = m.Lakes[L].Outlet;
                bool outletHere = false;
                if (!m.Lakes[L].Endorheic && ol >= 0 && ol < m.Nodes.Length)
                {
                    double ox, oy, oh;
                    outletHere = R.ToGrid(R.Centre + m.Nodes[ol].Dir * R.R0, out ox, out oy, out oh) && ox >= 0 && oy >= 0 && ox < N && oy < N;
                }
                if (m.Lakes[L].Endorheic || !outletHere)
                    p.Sources.Add(new Source { Kind = "hyd lake", I = x, J = y, Radius = 3 * R.Dx, Target = m.Lakes[L].Level * k - R.R0, Rate = Math.Max(0.2, 1.5 * m.LakeInflow[L] * k2), To = m.Lakes[L].Endorheic ? null : "outlet outside" });
                else p.LakesSpilling++;
            }
            // ---- a lake filled here overflows into its own outlet: that river head needs no spring of its own
            var fedByLake = new HashSet<int>();
            foreach (var lj in p.Lakes) { int o = m.Lakes[lj.Lake].Outlet; if (o >= 0 && !m.Lakes[lj.Lake].Endorheic) fedByLake.Add(o); }
            if (!Rivers) { p.RiversSkipped = true; goto noRivers; }   // 2026-11-07: rivers and streams off (see Rivers)
            // ---- rivers, 2026-10-26 THE CITIES: SKYLINES WAY (owner: "look into how water sources are placed within cities skylines. that is
            // where our column water comes from, so you need to follow that method instead of inventing a new one"). Cities: Skylines 1 (dev diary 6,
            // map editor): "Rivers are best done by digging a river bed to the edge of the map and then placing a water spawner there"; a spawner has
            // a height and a capacity -- it makes water while the water there is under its height and drains what stands above it (Source with a
            // Target: "Hold the target both ways"); the map's edge drains. Cities: Skylines II adds the constant-rate stream "for the start of rivers
            // or streams that start inside the playable area". So:
            //   - a river coming down INTO the square: its upstream water arrives along its course -- a spawner in its riverbed where the course comes
            //     in (the lowest ground there within SnapM), height = that bed + the river's Manning depth, capacity = its flow ("hyd inflow");
            //   - a river reaching a lake or the sea inside the square: that body's level holder takes its water in (a spawner drains what stands
            //     above its height);
            //   - a river crossing OUT: on a globe there is no map edge (owner, 2026-10-26: "the edge mechanic does not apply on a globe. you need to
            //     drain the rivers into the larger bodies of water") -- its water goes on down its own course to the lake or the sea it flows into (the
            //     manifest's: its mouth). With the planet's ground the water's own path decides (below): down the ground, over the rims of
            //     hollows, until a lake or the sea held here takes it, or it reaches a body held elsewhere, or the ground leads on past the square --
            //     there a drain stands for that body ("hyd exit", named for it). Nothing else leaves along the square's border;
            //   - a river that starts inside: a constant-rate stream at its head, on the lowest ground within SnapM ("hyd spring");
            //   - a river into a dry basin: drained where it ends ("hyd exit"); into a lake or the sea: they take it;
            //   - nothing added or taken along a river in between (no gains, no node drains: Cities: Skylines has none).
            // Without the planet's ground (the offline checks that give none) nothing is moved: the nodes are used as they are.
            int nn = m.Nodes.Length;
            var inside = new bool[nn]; var cx = new double[nn]; var cy = new double[nn]; var onPlane = new bool[nn];
            var q = new double[nn];
            for (int i = 0; i < nn; i++) q[i] = m.Nodes[i].Q * k2;
            for (int i = 0; i < nn; i++)
            {
                double hh; onPlane[i] = R.ToGrid(R.Centre + m.Nodes[i].Dir * R.R0, out cx[i], out cy[i], out hh);
                if (q[i] >= MinQ && onPlane[i] && cx[i] >= 0 && cy[i] >= 0 && cx[i] < N && cy[i] < N) { inside[i] = true; p.NodesInside++; }
            }
            var heads = new List<int>(); var reachStarts = new List<KeyValuePair<int, Source>>();
            for (int v = 0; v < nn; v++)
            {
                if (q[v] < MinQ || !onPlane[v]) continue;
                var nd = m.Nodes[v]; double W = Math.Max(nd.Width * k, R.Dx), rad = Math.Max(W * 0.5, 1.5 * R.Dx), Q = q[v];
                bool anyUp = false; foreach (int u in m.Up[v]) if (q[u] >= MinQ) { anyUp = true; break; }
                if (inside[v] && !anyUp)
                {
                    if (fedByLake.Contains(v)) { p.LakeFed++; p.LakeFedQ += Q; }
                    else
                    {
                        double sx = cx[v], sy = cy[v]; if (ground != null) SnapLow(R, ground, ref sx, ref sy, SnapM / R.Dx);
                        var src = new Source { Kind = "hyd spring", I = sx, J = sy, Radius = rad, Rate = Q }; p.Sources.Add(src); p.Heads++;
                        reachStarts.Add(new KeyValuePair<int, Source>(v, src));
                    }
                }
                int d = nd.Down;
                if (inside[v] && d == -1) p.SeaInflow += Q;
                if (inside[v] && d < 0 && ground == null)
                {   // its mouth (without the ground; with it the water's own path ends it, below): the sea's or its lake's holder here takes it in; a dry basin soaks it away where it ends; a body held elsewhere
                    // (its deepest point outside the square) takes it at the mouth
                    string to = null;
                    if (d == -1) { if (p.SeaSeeds.Count == 0) to = "the sea"; }
                    else
                    {
                        int L = -2 - d;
                        if (m.Lakes[L].Area <= 0) to = "a dry basin";
                        else if (!p.Lakes.Exists(lj => lj.Lake == L)) to = "lake " + L;
                    }
                    if (to != null)
                    {
                        double sx = cx[v], sy = cy[v]; if (ground != null) SnapLow(R, ground, ref sx, ref sy, SnapM / R.Dx);
                        p.Sources.Add(new Source { Kind = "hyd exit", I = sx, J = sy, Radius = Math.Max(rad, 3 * R.Dx), Rate = -1.5 * Q, To = to }); p.Exits++;
                        p.ExitsTo.Add(to);
                    }
                }
                if (d < 0 || !onPlane[d] || q[d] < MinQ) continue;
                // the reach v -> d against the region's square: where it comes in, where it goes out
                double t0, t1;
                if (!Clip(cx[v], cy[v], cx[d], cy[d], N, out t0, out t1)) continue;
                double lenM = Math.Max(R.Dx, Math.Sqrt((cx[d] - cx[v]) * (cx[d] - cx[v]) + (cy[d] - cy[v]) * (cy[d] - cy[v])) * R.Dx);
                double S = Math.Max(MinPrefillSlope, (nd.Surface - m.Nodes[d].Surface) * k / lenM), depth = Math.Min(MaxPrefill, NormalDepth(Q, W, S, Basin.ManningDefault));
                if (t0 > 0)
                {
                    double ex = cx[v] + (cx[d] - cx[v]) * t0, ey = cy[v] + (cy[d] - cy[v]) * t0;
                    double bed = double.NaN; if (ground != null) bed = SnapEdge(R, ground, ref ex, ref ey, SnapM / R.Dx);
                    var src = new Source { Kind = "hyd inflow", I = ex, J = ey, Radius = rad, Rate = Q, Target = !HoldInflow || double.IsNaN(bed) ? double.NaN : bed + Math.Max(depth, MinPrefill) };   // 2026-11-11 a flow, not a held level (fluid)
                    p.Sources.Add(src); p.Entries++;
                    reachStarts.Add(new KeyValuePair<int, Source>(v, src));
                }
                if (t1 < 1 && ground == null)
                {
                    double ex = cx[v] + (cx[d] - cx[v]) * t1, ey = cy[v] + (cy[d] - cy[v]) * t1;
                    if (ground != null) SnapEdge(R, ground, ref ex, ref ey, SnapM / R.Dx);
                    string to = MouthOf(m, d);
                    p.Sources.Add(new Source { Kind = "hyd exit", I = ex, J = ey, Radius = Math.Max(rad, 3 * R.Dx), Rate = -1.5 * Q, To = to }); p.Exits++;
                    p.ExitsTo.Add(to);
                }
            }
            // ---- 0.9.2 RIVER PREFILL (owner, 2026-10-18: "rivers and streams need the same treatment as we gave the sea"): the river is there when
            // the player arrives. 2026-10-26: along the way the water itself goes -- down the planet's own ground, steepest neighbour by neighbour,
            // from each spawner (as the simulation will carry it: a Cities: Skylines map is saved after its water has run) -- to a lake, the sea, the
            // region's edge or a hollow; filled to Manning's depth for its flow and the slope there. (Before: a straight corridor from node to node,
            // over whatever lay between: the owner's 2026-10-26 video, a stream spread down a hillside.) Without the ground: the old corridor.
            var fill = new Dictionary<int, double>();
            if (ground != null)
            {
                var bedCache = new Dictionary<int, double>();
                Func<int, double> bedAt = c => { double v0; if (!bedCache.TryGetValue(c, out v0)) { v0 = ground(R.CellDir(c % N, c / N)) - R.R0; bedCache[c] = v0; } return v0; };
                var lakeLevel = new List<KeyValuePair<int, double>>(); foreach (var lj in p.Lakes) lakeLevel.Add(new KeyValuePair<int, double>(lj.Seed, lj.Level));
                foreach (var kv in reachStarts)
                {
                    var nd = m.Nodes[kv.Key]; var src = kv.Value; double Q = q[kv.Key], W = Math.Max(nd.Width * k, R.Dx);
                    int i = Math.Max(0, Math.Min(N - 1, (int)Math.Floor(src.I))), j = Math.Max(0, Math.Min(N - 1, (int)Math.Floor(src.J)));
                    int c = i + N * j, steps = 0, half = Math.Max(0, (int)Math.Round(0.5 * W / R.Dx - 0.5));
                    var seen = new HashSet<int>(); string end = null; int endCell = -1;
                    while (steps++ < 4 * N && seen.Add(c))
                    {
                        double h0 = bedAt(c); var dirc = R.CellDir(c % N, c / N);
                        if (!double.IsNaN(p.SeaLevel) && h0 < p.SeaLevel && m.Ocean(dirc)) { end = p.SeaSeeds.Count > 0 ? "held" : "the sea"; endCell = c; break; }   // the sea takes it
                        int Lh = m.LakeAt(dirc);
                        if (Lh >= 0 && Lh < m.Lakes.Length && m.Lakes[Lh].Area > 0 && h0 <= m.Lakes[Lh].Level * k - R.R0 + 0.5)
                        { end = p.Lakes.Exists(lj => lj.Lake == Lh) ? "held" : "lake " + Lh; endCell = c; break; }                              // its lake takes it
                        int best = -1; double bh = h0, bdist = 1; bool outward = false;
                        for (int dj = -1; dj <= 1; dj++)
                            for (int di = -1; di <= 1; di++)
                            {
                                if (di == 0 && dj == 0) continue;
                                int ii = c % N + di, jj = c / N + dj; bool off = ii < 0 || jj < 0 || ii >= N || jj >= N;
                                double dist = (di != 0 && dj != 0) ? 1.41421356 : 1.0, hb = off ? ground(R.CellDir(ii, jj)) - R.R0 : bedAt(ii + N * jj);
                                if (double.IsNaN(hb)) continue;
                                if ((h0 - hb) / dist > (h0 - bh) / bdist + 1e-9) { best = off ? -1 : ii + N * jj; outward = off; bh = hb; bdist = dist; }
                            }
                        if (outward) { end = "border"; endCell = c; best = -2; }      // the ground just past the square is the way down: its course goes on there
                        double slope = best != -1 ? Math.Max(MinPrefillSlope, (h0 - bh) / (bdist * R.Dx)) : MinPrefillSlope;
                        double hfill = Math.Min(MaxPrefill, NormalDepth(Q, W, slope, Basin.ManningDefault));
                        if (hfill >= MinPrefill)
                            for (int dj = -half; dj <= half; dj++)
                                for (int di = -half; di <= half; di++)
                                {
                                    int ii = c % N + di, jj = c / N + dj; if (ii < 0 || jj < 0 || ii >= N || jj >= N) continue;
                                    int cc = ii + N * jj; double was;
                                    if (!fill.TryGetValue(cc, out was) || hfill > was) fill[cc] = hfill;
                                }
                        if (end == "border") break;                                                    // its course goes on past the square
                        if (best < 0)
                        {   // a hollow: the water fills it and runs on over its lowest rim (Cities: Skylines' water does the same) -- found by flooding
                            // lowest-first from here; a hollow larger than HollowMax columns is a pond of its own: the path ends there
                            int over = Overflow(N, bedAt, c, seen, (ii, jj) => { double g = ground(R.CellDir(ii, jj)) - R.R0; return double.IsNaN(g) ? double.PositiveInfinity : g; });
                            if (over < 0) { end = "hollow"; endCell = c; p.ChannelPonds++; break; }
                            p.ChannelOverflows++; c = over; continue;
                        }
                        c = best;
                    }
                    if (end == null) { end = "hollow"; endCell = c; }
                    p.PathEnds.Add(end + " at " + (endCell % N) + "," + (endCell / N) + " after " + steps + " steps");
                    // where the water's own path ends, the body down its course takes it (on a globe: no edge drains -- owner, 2026-10-26)
                    if ((end == "the sea" || end.StartsWith("lake ")) && endCell >= 0 && MouthZones)
                    {   // 2026-11-09 THE MOUTH ZONE (Overlord: "where hydro water meets water water it doesnt mix ... they break eachother on contact";
                        // MEASURED in the Lab, seed 1 mouth 0: Hydro's river ran on down the drowned channel under Water's sea, its surface 1.43 m under the
                        // sea's (median, 1.0 ha drawn twice)). A river's mouth is the sea's (or lake's) level -- its base level -- so the river meets the
                        // body AT that level: the body's columns within MouthZoneW river widths of the mouth are held at its level both ways (filled at
                        // once, as the channel prefill), and the body's columns round that zone are walls (Basin.Wall) so Hydro's water stays in it.
                        // SIZE: a river mouth is a plane jet (Rowland, Stacey & Dietrich 2009, J. Fluid Mech. 627: past ~9 widths it decays as a plane
                        // jet); a plane jet's centre speed u/u0 = 2.28 (b0/x)^0.5 (Albertson et al. 1950) is half the river's at x = 20.8 b0: the zone
                        // where the river's water still leads (MouthZoneW = 21; at least MouthZoneMinM).
                        int Lb = end == "the sea" ? -1 : int.Parse(end.Substring(5));
                        double level = Lb < 0 ? p.SeaLevel : m.Lakes[Lb].Level * k - R.R0, W0 = Math.Max(m.Nodes[kv.Key].Width * k, R.Dx);
                        double rz = Math.Min(MouthZoneMaxM, Math.Max(MouthZoneMinM, MouthZoneW * W0)) / R.Dx; int ri = (int)Math.Ceiling(rz) + 1, ei = endCell % N, ej = endCell / N;
                        var hold = new List<int>(); var body = new Func<int, bool>(cc => { var dd = R.CellDir(cc % N, cc / N); return (Lb < 0 ? m.Ocean(dd) : m.LakeAt(dd) == Lb) && bedAt(cc) < level; });
                        for (int dj = -ri; dj <= ri; dj++) for (int di = -ri; di <= ri; di++)
                        {
                            int ii = ei + di, jj = ej + dj; if (ii < 0 || jj < 0 || ii >= N || jj >= N) continue; int cc = ii + N * jj;
                            double r2 = di * di + dj * dj; if (!body(cc)) continue;
                            if (r2 <= rz * rz && level - bedAt(cc) <= MouthZoneMaxDepth) hold.Add(cc);   // filled by its own source at once (Sources: "hyd mouth"), not the channel's prefill
                            else if (r2 <= (rz + 1.5) * (rz + 1.5) || level - bedAt(cc) > MouthZoneMaxDepth) p.Walls.Add(cc);
                        }
                        if (hold.Count > 0)
                        {
                            p.Sources.Add(new Source { Kind = "hyd mouth", I = ei + 0.5, J = ej + 0.5, Radius = rz * R.Dx, Cols = hold.ToArray(), Target = level, Rate = Math.Max(1.0, 3 * Q), To = end });
                            p.Mouths++; p.MouthColumns += hold.Count; p.Exits++; p.ExitsTo.Add(end);
                            foreach (int cc in hold) p.MouthHeld.Add(cc);
                            p.PathEnds[p.PathEnds.Count - 1] += " (mouth zone " + hold.Count + " columns, r " + (rz * R.Dx).ToString("0") + " m, held at " + level.ToString("0.00") + ")";
                            p.ChannelReaches++; p.ChannelSteps += steps; continue;
                        }
                    }
                    if (end != "held" && endCell >= 0)
                    {
                        string to = end == "border" || end == "hollow" ? MouthOf(m, kv.Key) : end;
                        bool drain = end != "hollow" || to == "a dry basin";      // an ordinary hollow fills and spills in the simulation; a dry basin soaks it
                        if (drain)
                        {
                            p.Sources.Add(new Source { Kind = "hyd exit", I = endCell % N + 0.5, J = endCell / N + 0.5, Radius = Math.Max(src.Radius, 3 * R.Dx), Rate = -1.5 * Q, To = to });
                            p.Exits++; p.ExitsTo.Add(to);
                        }
                    }
                    p.ChannelReaches++; p.ChannelSteps += steps;
                }
            }
            else
            {
                for (int v = 0; v < nn; v++)
                {
                    if (!inside[v]) continue;
                    var nd = m.Nodes[v]; int d = nd.Down;
                    if (d < 0) continue;
                    double bx, by, bh;
                    if (!R.ToGrid(R.Centre + m.Nodes[d].Dir * R.R0, out bx, out by, out bh)) continue;
                    double ax = cx[v], ay = cy[v];
                    double lenM = Math.Max(R.Dx, Math.Sqrt((bx - ax) * (bx - ax) + (by - ay) * (by - ay)) * R.Dx);
                    double W = Math.Max(nd.Width * k, R.Dx);
                    double S = Math.Max(MinPrefillSlope, (nd.Surface - m.Nodes[d].Surface) * k / lenM);
                    double h = Math.Min(MaxPrefill, NormalDepth(q[v], W, S, Basin.ManningDefault));
                    if (h < MinPrefill) continue;
                    double half = Math.Max(0.5, 0.5 * W / R.Dx);
                    int steps = (int)Math.Ceiling(lenM / R.Dx * 2) + 1;
                    for (int st = 0; st <= steps; st++)
                    {
                        double t = (double)st / steps, x = ax + (bx - ax) * t, y = ay + (by - ay) * t;
                        int i0 = (int)Math.Floor(x - half), i1 = (int)Math.Floor(x + half), j0 = (int)Math.Floor(y - half), j1 = (int)Math.Floor(y + half);
                        for (int j = Math.Max(0, j0); j <= Math.Min(N - 1, j1); j++)
                            for (int i = Math.Max(0, i0); i <= Math.Min(N - 1, i1); i++)
                            {
                                double dx = i + 0.5 - x, dy = j + 0.5 - y;
                                if (dx * dx + dy * dy > half * half && !(i == (int)Math.Floor(x) && j == (int)Math.Floor(y))) continue;
                                int c = i + N * j; double was;
                                if (!fill.TryGetValue(c, out was) || h > was) fill[c] = h;
                            }
                    }
                    p.ChannelReaches++;
                }
            }
            if (fill.Count > 0)
            {
                var cols = new int[fill.Count]; var dep = new float[fill.Count]; int n = 0;
                foreach (var kv in fill) { cols[n] = kv.Key; dep[n] = (float)kv.Value; p.ChannelM3 += kv.Value * R.Dx * R.Dx; n++; }
                p.ChannelColumns = n;
                p.Sources.Add(new Source { Kind = "hyd channel", I = cols[0] % N + 0.5, J = cols[0] / N + 0.5, Radius = R.Dx, Rate = 1, Cols = cols, Fill = dep });
            }
            noRivers:
            // ---- the ocean's level holder: it takes back what the rivers bring (the region's edge holds the sea)
            if (p.SeaSeeds.Count > 0)
            {
                int s0 = p.SeaSeeds[0];
                p.Sources.Add(new Source { Kind = "hyd sea", I = s0 % N + 0.5, J = s0 / N + 0.5, Radius = 6 * R.Dx, Target = p.SeaLevel, Rate = Math.Max(1.0, 1.5 * p.SeaInflow) });
            }
            if (p.Sources.Count == 0) p.Sources.Add(new Source { Kind = "hyd mark", I = N * 0.5, J = N * 0.5, Rate = 0 });   // "hydrated: nothing here"
            return p;
        }

        /// <summary>2026-11-09: set the mouth zones' walls on the basin (and clear any old ones).</summary>
        internal void ApplyWalls(Basin b)
        {
            b.BodyLevel = BodyLevel;
            if (MouthHeld.Count == 0) b.NoDraw = null; else { var nd = new bool[b.N * b.N]; foreach (int c in MouthHeld) if (c >= 0 && c < nd.Length) nd[c] = true; b.NoDraw = nd; }
            if (Walls.Count == 0) { b.Wall = null; return; }
            var w = new bool[b.N * b.N]; foreach (int c in Walls) if (c >= 0 && c < w.Length && !MouthHeld.Contains(c)) w[c] = true; b.Wall = w;
        }

        public string Describe()
        {
            return (double.IsNaN(SeaLevel) ? "no ocean" : SeaSeeds.Count + " ocean seed(s)") + ", " + (Mouths > 0 ? Mouths + " mouth zone(s) (" + MouthColumns + " columns held at the body's level, " + Walls.Count + " wall columns, " + SeaEdgeColumns + " sea-edge columns by Water's rule), " : "") + Lakes.Count + " lake(s), " + NodesInside + " river node(s): "
                 + Heads + " stream(s) starting here, " + LakeFed + " fed by a lake, " + Entries + " river(s) arriving at the edge, " + Exits + " flowing on" + (ExitsTo.Count > 0 ? " (into " + string.Join(", ", System.Linq.Enumerable.Select(System.Linq.Enumerable.GroupBy(ExitsTo, x => x), g => g.Key + (g.Count() > 1 ? " x" + g.Count() : ""))) + ")" : "") + " or ending in a dry basin; the Cities: Skylines way"
                 + (ChannelColumns > 0 ? "; channels prefilled: " + ChannelReaches + " reaches (" + ChannelSteps + " steps down the ground" + (ChannelOverflows > 0 ? ", " + ChannelOverflows + " hollows filled and spilled over" : "") + (ChannelPonds > 0 ? ", " + ChannelPonds + " ending in ponds" : "") + "), " + ChannelColumns + " columns, up to " + ChannelM3.ToString("#,0") + " m^3" : "")
                 + (PlacementChecked ? "; placement check: " + (OceanCellsChecked - OceanCellsHigh) + " of " + OceanCellsChecked + " ocean cells on ground under the sea"
                    + (OceanRefused ? " -- OCEAN REFUSED (the manifest does not describe this ground)" : "") + (LakesRefused > 0 ? ", " + LakesRefused + " lake(s) refused (seed above its level)" : "") : "; placement not checked");
        }
    }
}

namespace HopelessHydro
{
    using Sandbox.Game.Entities;
    using Sandbox.ModAPI;

    /// <summary>The game side: finds the manifest the planet's mod ships, keeps a hydrated region under the player,
    /// and runs the plan's jobs one at a time through Hydro's own sea call (a command's own job always goes first).
    /// On by default; "/hydro auto off" is the escape, not a switch to remember.</summary>
    internal static class HydrationDriver
    {
        internal static bool Off;
        /// <summary>The hydrated region's side (CHOSEN: 2 km, 1024 columns of 2 m -- the river scale at Gaian's 11.5 m texels).</summary>
        internal const double Side = 2048;
        /// <summary>The region moves when the player is this share of its side from its centre.</summary>
        internal const double Follow = 0.30;
        /// <summary>No region is made for a player more than this far above the surface they see -- the sea over ocean,
        /// the ground elsewhere (flying over, not on, the planet). CHOSEN 1500 m. Since 0.7.1 it is independent of the
        /// ground search's reach: the region sits on the ground and every search starts from the planet's surface.</summary>
        internal const double MaxHeight = 1500;
        /// <summary>Ocean seeds tried per region before giving up (the mask is 92 m; a seed can land on a rock).</summary>
        internal const int MaxSeaTries = 12;
        /// <summary>CHOSEN (0.9.2): a seed whose water stands this close to the fill's level is already filled.</summary>
        internal const double AtLevelTol = 0.05;

        static readonly Dictionary<string, Manifest> _manifests = new Dictionary<string, Manifest>();
        static Region _for; static HydrationPlan _plan; static Manifest _m;
        static int _seaNext, _seaTries, _lakeNext, _oceans, _lakes, _failed;
        static Sea _job; static string _jobWhat; static int _jobSeed, _jobLake = -1;
        static readonly HashSet<int> _lakesIn = new HashSet<int>();     // 0.9.2: lakes whose fill is in (the far lakes step aside)
        static Source _seaHold;
        static long _tick; static bool _manualNoted;
        static readonly System.Diagnostics.Stopwatch _clock = new System.Diagnostics.Stopwatch();

        internal static void Forget()
        {
            _building = null;   // 2026-11-02 a region still building on a worker is dropped with the session
            _manifests.Clear(); _lookedAt.Clear(); _looks.Clear(); _for = null; _plan = null; _m = null; _job = null; _seaHold = null; _tick = 0; _manualNoted = false; _waitSeed = -1; _unreadSeeds = 0; _highNoted = false;
        }

        /// <summary>0.8.0: the hydrated region whose ocean is in (the far sea steps aside over it), else null.</summary>
        /// <summary>The ocean's level on R's reference, if hydration put the sea into R (else NaN). 0.9.1: the sponge.</summary>
        internal static double SeaLevelFor(Region R) { var s = SeaIn; return s != null && ReferenceEquals(s, R) && _plan != null ? _plan.SeaLevel : double.NaN; }
        internal static Region SeaIn { get { return _for != null && ReferenceEquals(_for, HydroSession.Region) && (_oceans > 0 || (_plan == null && _for.Basin.Held > 0)) ? _for : null; } }
        /// <summary>0.8.0: the placement check refused this manifest's ocean on the current region.</summary>
        /// <summary>0.9.2: the region hydration made (or adopted) and still current, else null.</summary>
        internal static Region HydratedRegion { get { return _for != null && ReferenceEquals(_for, HydroSession.Region) ? _for : null; } }
        /// <summary>0.9.2: lake L's own water is in the hydrated region (its fill finished there; a region that came back
        /// with the save holding water counts every lake as in).</summary>
        internal static bool LakeIn(int L) { return HydratedRegion != null && (_plan == null ? _for.Basin.Held > 0 : _lakesIn.Contains(L)); }
        /// <summary>0.9.2: the levels (on R's reference) of the lakes whose fill is in R -- the sponge levels them as it
        /// does the sea. Empty when there are none.</summary>
        internal static double[] LakeLevelsFor(Region R) { double[] f; return LakeLevelsFor(R, out f); }
        /// <summary>... and each one's fetch for the wind's waves (m: the square root of its area, at the planet's size).</summary>
        internal static double[] LakeLevelsFor(Region R, out double[] fetch)
        {
            fetch = NoLevels;
            if (_plan == null || !ReferenceEquals(R, HydratedRegion) || _lakesIn.Count == 0) return NoLevels;
            var L = new List<double>(); var F = new List<double>();
            foreach (var j in _plan.Lakes)
                if (_lakesIn.Contains(j.Lake)) { L.Add(j.Level); F.Add(_m != null && j.Lake < _m.Lakes.Length ? Math.Sqrt(Math.Max(0, _m.Lakes[j.Lake].Area)) * _kHyd : 0); }
            fetch = F.ToArray();
            return L.ToArray();
        }
        static double _kHyd = 1;
        static readonly double[] NoLevels = new double[0];

        /// <summary>0.9.2: LakeIn as of now, for a thread that must not read the live set (the far water's selection).</summary>
        internal static Func<int, bool> LakesInSnapshot()
        {
            if (HydratedRegion == null) return L => false;
            if (_plan == null) { bool held = _for.Basin.Held > 0; return L => held; }
            var copy = new HashSet<int>(_lakesIn);
            return L => copy.Contains(L);
        }
        internal static bool OceanRefusedFor(Manifest m) { return _plan != null && ReferenceEquals(_m, m) && _plan.OceanRefused; }

        internal static Manifest For(MyPlanet planet)
        {
            var gen = planet.Generator; if (gen == null) return null;
            string sub = gen.Id.SubtypeName;
            Manifest m;
            if (_manifests.TryGetValue(sub, out m)) return m;
            // stage 3 (2026-10-21): where the manifest comes from is shared with Hopeless Water (ManifestSource): the planet's
            // own mod, else GaianProphesy's planet model (null while it is still being made: asked again on the next follow)
            bool building; m = ManifestSource.Read(planet, out building);
            if (building) return null;
            if (m != null) m = Prophesied(m, sub);
            _manifests[sub] = m;
            return m;
        }

        internal const string ModelKey = ManifestSource.ModelKey;

        // 0.12.0: a world whose rivers GaianProphesy cut has them in its save; until that file is there (a first load can
        // make it a little after this asks) it is looked for again every 10 s for 10 minutes
        static readonly Dictionary<string, long> _lookedAt = new Dictionary<string, long>();
        static readonly Dictionary<string, int> _looks = new Dictionary<string, int>();
        static Manifest Prophesied(Manifest m, string sub)
        {
            var ses = Sandbox.Game.World.MySession.Static;
            string save = ses != null ? ses.CurrentPath : null;
            if (string.IsNullOrEmpty(save)) return m;
            string f = ProphesyRivers.FileFor(save, sub);
            _lookedAt[sub] = System.Diagnostics.Stopwatch.GetTimestamp();
            int looks; _looks.TryGetValue(sub, out looks); _looks[sub] = looks + 1;
            // 0.18.0: the file step is shared with Hopeless Water's GPU rivers (worlds/ProphesyRivers.ForSave), unchanged
            int state; string note; var g = ProphesyRivers.ForSave(m, save, sub, out state, out note);
            if (state == 0) { if (looks == 0) Log.Line("hydration: " + sub + " has no prophesied rivers in this world's save (" + f + ") -- its rivers are the manifest's"); return m; }
            if (state == 1) { Log.Line("hydration: " + sub + "'s rivers are the ones GaianProphesy cut in this world (" + note); return g; }
            Log.Line("hydration: the prophesied rivers of " + sub + " could not be read (" + note + " -- its rivers are the manifest's"); return m;
        }

        /// <summary>0.12.0: a cached manifest without the world's prophesied rivers looks for them again (every 10 s, for
        /// 10 minutes); when they appear, every user of the manifest takes the new one (the far water rebuilds; the
        /// hydrated region keeps its sources until the player's next region).</summary>
        static void LookAgain(MyPlanet planet)
        {
            var gen = planet.Generator; if (gen == null) return;
            string sub = gen.Id.SubtypeName;
            Manifest m; if (!_manifests.TryGetValue(sub, out m) || m == null || m.Prophesied) return;
            long t; int looks;
            if (!_lookedAt.TryGetValue(sub, out t) || !_looks.TryGetValue(sub, out looks) || looks > 60) return;
            if (System.Diagnostics.Stopwatch.GetTimestamp() - t < 10 * System.Diagnostics.Stopwatch.Frequency) return;
            var g = Prophesied(m, sub);
            if (!ReferenceEquals(g, m)) _manifests[sub] = g;
        }

        static bool Ours(Source s) { return s.Kind != null && s.Kind.StartsWith("hyd "); }

        internal static void Update()
        {
            _tick++;
            if (_tick % 30 == 0) Follow_();
            Step();
        }

        static readonly System.Collections.Generic.List<Vector3D> _positions = new System.Collections.Generic.List<Vector3D>();
        /// <summary>2026-10-29 (Torch): where the region follows -- the local player, or on a dedicated server the first player (ONE region:
        /// the rivers round the other players are not simulated on the server; see the server test notes). NaN: none.</summary>
        internal static void AnchorPosition(out Vector3D p)
        {
            p = new Vector3D(double.NaN, 0, 0);
            if (HopelessWorlds.Net.Dedicated) { HopelessWorlds.Net.Positions(_positions); if (_positions.Count > 0) p = _positions[0]; return; }
            var ses = MyAPIGateway.Session; var ctl = ses != null ? ses.ControlledObject : null;
            if (ctl != null && ctl.Entity != null) p = ctl.Entity.GetPosition();
        }

        static void Follow_()
        {
            Vector3D p; AnchorPosition(out p);
            if (double.IsNaN(p.X)) return;
            var planet = MyGamePruningStructure.GetClosestPlanet(p);
            if (planet == null) return;
            LookAgain(planet);
            var m = For(planet);
            if (m == null) { RingFollow(p, planet); return; }   // 2026-11-10: a ringworld's segment has no manifest -- Hydro's ring mode
            var R = HydroSession.Region;
            if (R != null)
            {
                bool manual = false, ours = false;
                foreach (var s in HydroSession.Sources) { if (Ours(s)) ours = true; else manual = true; }
                bool near = false;
                if (ReferenceEquals(R, _for) && ReferenceEquals(R.Planet, planet))
                {
                    double x, y, h;
                    if (R.ToGrid(p, out x, out y, out h))
                    {
                        double dx = (x - R.N * 0.5) * R.Dx, dy = (y - R.N * 0.5) * R.Dx;
                        near = Math.Sqrt(dx * dx + dy * dy) < Follow * R.N * R.Dx;
                    }
                }
                var next = HydrationPlan.Decide(manual, ours, R.Basin.Held > 0, ReferenceEquals(R, _for), near);
                // 2026-10-26 the split: a region saved with Hydro's old sea or lake water (its holders among the sources) is planned again
                // as rivers only -- the sea and the lakes are Hopeless Water's now
                if (HydrationPlan.RiversOnly && !manual && (next == HydrationPlan.Next.Adopt || next == HydrationPlan.Next.Keep))
                {
                    bool bodies = false; foreach (var s in HydroSession.Sources) if (s.Kind == "hyd sea" || s.Kind == "hyd lake") { bodies = true; break; }
                    if (bodies) { Log.Line("hydration: this region holds Hydro's old sea or lake water -- planned again as rivers and streams only (the sea and every lake are Hopeless Water's)"); next = HydrationPlan.Next.Remake; }
                }
                if (next == HydrationPlan.Next.Wait)
                {
                    if (!_manualNoted) { _manualNoted = true; Log.Line("hydration: waiting -- the region holds water placed by a command; " + Brand.Command + " clear hands it back to the planet's own water"); }
                    return;
                }
                _manualNoted = false;
                if (next == HydrationPlan.Next.Adopt) { Adopt(R, m); return; }   // came back with the save, WITH water
                if (next == HydrationPlan.Next.Keep) return;
                if (!_remakeNoted && !ReferenceEquals(R, _for)) { _remakeNoted = true; Log.Line("hydration: the region there holds no water -- the planet's water is planned again"); }
            }
            _remakeNoted = false;
            double ks = m.MinRadius > 0 && planet.MinimumRadius > 0 ? planet.MinimumRadius / m.MinRadius : 1.0;
            // 0.7.1: measured from the surface the player would see (the sea over ocean, else the ground), and the
            // region is anchored ON the ground under the player, never at the player (0.7.0 anchored a region 1.5 km
            // up over a seabed 2.5 km down, and its ground search never reached the ground).
            Vector3D centre = planet.PositionComp.GetPosition();
            Vector3D groundPt = planet.GetClosestSurfacePointGlobal(p);
            double playerR = (p - centre).Length(), groundR = (groundPt - centre).Length();
            if (!(groundR > 1)) return;                                       // the shape provider is not there yet
            double above;
            bool oceanHere = m.Ocean(Vector3D.Normalize(p - centre));
            if (!HydrationPlan.Reach(playerR, groundR, ks * m.SeaRadius, oceanHere, MaxHeight, out above))
            {
                if (!_highNoted) { _highNoted = true; Log.Line("hydration: waiting -- the player is " + above.ToString("0") + " m above the " + (oceanHere ? "sea" : "ground") + " (a region is made within " + MaxHeight.ToString("0") + " m)"); }
                return;
            }
            _highNoted = false;
            Hydrate(planet, m, groundPt);
        }
        static bool _highNoted, _remakeNoted;

        // ------------------------------------------------------------------ 2026-11-10 RING MODE (RingHydration.cs, Region's ring frame)
        static System.Threading.Tasks.Task<Region> _ringBuilding; static Vector3D _ringBuildAt; static bool _ringHighNoted;
        internal static string RingLast = "no ring region yet";
        static void RingFollow(Vector3D p, MyPlanet planet)
        {
            if (planet.Generator == null || planet.Generator.Id.SubtypeName != "HopelessRing" || !RingHydration.Present()) return;
            Vector3D rc, axis, a0; double ringR; if (!RingHydration.Frame(out rc, out axis, out a0, out ringR)) return;
            var R = HydroSession.Region;
            if (R != null)
            {
                foreach (var s in HydroSession.Sources) if (!Ours(s)) return;          // a command's water: kept, as on a planet
                if (ReferenceEquals(R, _for) && R.Ring && ReferenceEquals(R.Planet, planet))
                {
                    double x, y, h;
                    if (R.ToGrid(p, out x, out y, out h)) { double dx = (x - R.N * 0.5) * R.Dx, dy = (y - R.N * 0.5) * R.Dx; if (Math.Sqrt(dx * dx + dy * dy) < Follow * R.N * R.Dx) return; }
                }
            }
            // anchored ON the ground under the player (the ring's own surface), within MaxHeight of it
            var A = rc + axis * Vector3D.Dot(p - rc, axis); var ov = p - A; double r = ov.Length(); if (r < 1) return; var o = ov / r;
            double g = RingHydration.GroundFn(p); if (double.IsNaN(g)) return;
            double above = (ringR - r) - Math.Max(g, 0);   // over the ground, or over the sea where the ground is under it
            if (above > MaxHeight) { if (!_ringHighNoted) { _ringHighNoted = true; Log.Line("ring hydro: waiting -- the player is " + above.ToString("0") + " m over the ring's ground (a region is made within " + MaxHeight.ToString("0") + " m)"); } return; }
            _ringHighNoted = false;
            var at = A + o * (ringR - g);
            int n; double cell; HydroSession.Pick(Side, out n, out cell);
            if (_ringBuilding != null && Vector3D.Distance(at, _ringBuildAt) > 0.25 * n * cell) _ringBuilding = null;
            if (_ringBuilding == null)
            {
                _ringBuildAt = at; Vector3D rc2 = rc, ax2 = axis;
                _ringBuilding = System.Threading.Tasks.Task.Run(() => new Region(rc2, ax2, at, n, cell));
                return;
            }
            if (!_ringBuilding.IsCompleted) return;
            var task = _ringBuilding; _ringBuilding = null;
            if (task.IsFaulted || task.IsCanceled) { Log.Line("ring hydro: building the region failed -- " + (task.Exception != null ? task.Exception.GetBaseException().Message : "cancelled")); return; }
            var sw = System.Diagnostics.Stopwatch.StartNew();
            HydroSession.Clear("hydration: the ring's water follows the player");
            var NR = task.Result; NR.Attach(planet);
            RingHydration.SetGround(NR, RingHydration.GroundFn, ringR);
            HydroSession.Region = NR; NR.Watch();
            if (!HydrationPlan.Rivers) { HydrationPlan.Rivers = true; Log.Line("ring hydro: rivers and streams ON on the ring (its rivers are cut in its ground)"); }
            int[] counts; var plan = RingHydration.Plan(NR, RingHydration.PlanFn(), rc, axis, a0, NR.ColumnBed, out counts);
            foreach (var s in plan.Sources) HydroSession.Add(s);
            _for = NR; _plan = plan; _m = null; _seaHold = null; _lakesIn.Clear(); _seaNext = 0; _seaTries = 0; _lakeNext = 0; _oceans = 0; _lakes = 0; _failed = 0; _job = null;
            RingLast = "region of " + n + " x " + n + " columns of " + cell + " m on the ring (reference " + NR.R0.ToString("0.0") + " m from the axis, ground " + g.ToString("0.0") + " m over sea level): " + counts[0] + " springs, " + counts[1] + " inflows, " + counts[2] + " exits along rivers, " + counts[3] + " mouths into the sea or lakes, of " + counts[4] + " river segments near; " + sw.ElapsedMilliseconds + " ms on the game thread";
            Log.Line("ring hydro: " + RingLast);
        }

        static void Adopt(Region R, Manifest m)
        {
            _for = R; _m = m; _plan = null; _job = null; _seaHold = null; _lakesIn.Clear();
            Log.Line("hydration: the saved region came back with its water and " + HydroSession.Sources.Count + " source(s); it is kept as it is");
        }

        // 2026-11-02 THE NEW REGION IS BUILT ON A WORKER. ANAL Probe's hitch log: HydroSession.UpdateBeforeSimulation took 158-239 ms in
        // the frames where the region followed the player (22:47:19, "water region removed ... hydration: region of 1024 x 1024 columns").
        // Measured off the game, the region's arrays alone are 73-111 ms and 113 MB (two gen-2 collections). They are pure arithmetic, so
        // they are built beside the game while the old region keeps running; the swap (clear, attach, sources) stays here.
        // 2026-11-13 the plan moved onto that same worker. It asks the planet's shape once per column (ShapeSurface, per-thread cache).
        // On the game thread that was 4693 ms and 7079 ms at the cold coast, and the plan found no rivers. The swap logged it as
        // "attach + plan + sources".
        sealed class Built
        {
            public Region Region;
            public HydrationPlan Plan;
            public double K, BuildMs, PlanMs;
            public bool FinalSurface;
            public string Why;
        }
        static System.Threading.Tasks.Task<Built> _building;
        static MyPlanet _buildPlanet; static Vector3D _buildAt; static int _buildN; static double _buildCell;
        /// <summary>Probe: the last swap, its parts in ms (the worker's build is not game-thread time).</summary>
        internal static string LastHydrate = "none yet";

        static void Hydrate(MyPlanet planet, Manifest m, Vector3D at)
        {
            int n; double cell; HydroSession.Pick(Side, out n, out cell);
            if (_building != null && (!ReferenceEquals(planet, _buildPlanet) || n != _buildN || cell != _buildCell
                                      || Vector3D.Distance(at, _buildAt) > 0.25 * n * cell))
                _building = null;                                  // moved on, or another planet: that build is dropped
            if (_building == null)
            {
                _buildPlanet = planet; _buildAt = at; _buildN = n; _buildCell = cell;
                Vector3D centreW = planet.PositionComp.GetPosition();
                double k = m.MinRadius > 0 && planet.MinimumRadius > 0 ? planet.MinimumRadius / m.MinRadius : 1.0;
                _building = System.Threading.Tasks.Task.Run(() =>
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    var built = new Built();
                    built.Region = new Region(centreW, at, n, cell);
                    built.Region.SetLiquid(m);
                    built.K = k;
                    built.BuildMs = sw.Elapsed.TotalMilliseconds;
                    var groundR = ShapeSurface.For(planet, 0);
                    double r0 = built.Region.R0;
                    built.Region.Bed = groundR != null ? (Func<Vector3D, double>)(d => groundR(d) - r0) : null;
                    built.FinalSurface = groundR != null;
                    built.Why = ShapeSurface.Why;
                    if (groundR != null)
                    {
                        var swP = System.Diagnostics.Stopwatch.StartNew();
                        built.Plan = HydrationPlan.Make(built.Region, m, k, groundR);
                        built.PlanMs = swP.Elapsed.TotalMilliseconds;
                    }
                    return built;
                });
                return;
            }
            if (!_building.IsCompleted) return;
            var task = _building; _building = null;
            if (task.IsFaulted || task.IsCanceled)
            {
                Log.Line("hydration: building the region on a worker failed -- " + (task.Exception != null ? task.Exception.GetBaseException().Message : "cancelled") + " (tried again)");
                return;
            }
            var swT = System.Diagnostics.Stopwatch.StartNew();
            HydroSession.Clear("hydration: the planet's water follows the player");
            double clearMs = swT.Elapsed.TotalMilliseconds;
            var got = task.Result;
            var R = got.Region;
            R.Attach(planet);
            at = _buildAt;
            HydrationPlan plan = got.Plan;
            double planGameMs = 0;
            if (plan != null)
                Log.Line("hydration: the sources and river paths are placed on the planet's final surface (height and surface detail)");
            else
            {
                // The shape could not be read beside the game. This path still asks the planet on the game thread.
                Vector3D c0 = R.Centre;
                Log.Line("hydration: the planet's final surface cannot be read (" + got.Why + ") -- the sources are placed on its heightmap surface");
                Func<Vector3D, double> groundR = d => (planet.GetClosestSurfacePointGlobal(c0 + d * R.R0) - c0).Length();
                var swP = System.Diagnostics.Stopwatch.StartNew();
                plan = HydrationPlan.Make(R, m, got.K, groundR);
                planGameMs = swP.Elapsed.TotalMilliseconds;
            }
            if (!HydrationPlan.Rivers) Log.Line("hydration: RIVERS AND STREAMS OFF -- no river spring, inflow, exit or channel prefill is placed (/hydro rivers on to bring them back)");
            // (every planet region already searches from the planet's surface: Region's constructor, 0.7.2)
            HydroSession.Region = R;
            R.Watch();
            _clock.Restart();
            // R.SetLiquid(m); moved to worker (see Task.Run above) + SetLiquid now uses precomputed CellDirs in Region.cs
            _kHyd = got.K;
            _seaHold = null;
            foreach (var s in plan.Sources) { HydroSession.Add(s); if (s.Kind == "hyd sea") _seaHold = s; }
            plan.ApplyWalls(R.Basin);   // 2026-11-09: the mouth zones' walls
            _lakesIn.Clear();
            _for = R; _plan = plan; _m = m; _seaNext = 0; _seaTries = 0; _lakeNext = 0; _oceans = 0; _lakes = 0; _failed = 0; _job = null;
            Log.Line("hydration: " + m.Planet + " (" + (got.K == 1.0 ? "the size it was baked for" : "spawned at " + got.K.ToString("0.###") + " x the size it was baked for") + ") region of " + n + " x " + n + " columns of " + cell + " m on the ground under the player (reference radius " + R.R0.ToString("0.0") + " m): " + plan.Describe() + " (" + plan.Sources.Count + " source(s))");
            LastHydrate = "built on a worker in " + got.BuildMs.ToString("0") + " ms, plan " + got.PlanMs.ToString("0") + " ms"
                + (planGameMs > 0 ? ", plan on the game thread " + planGameMs.ToString("0") + " ms" : "")
                + "; on the game thread: clear " + clearMs.ToString("0.0") + " ms, attach + sources " + (swT.Elapsed.TotalMilliseconds - clearMs).ToString("0.0") + " ms";
            Log.Line("hydration: region swap -- " + LastHydrate);
            _waitSeed = -1; _unreadSeeds = 0;
        }

        static int _waitSeed = -1, _unreadSeeds; static double _waitStart;
        /// <summary>CHOSEN: a fill waits this long for its seed's ground before that seed is passed over (not a try).</summary>
        internal const double SeedWait = 60;

        /// <summary>0 wait, 1 go, 2 skip. Asks for the seed's tile first while waiting.</summary>
        static int Ready(Region R, int s)
        {
            int st = HydrationPlan.SeedState(R, s);
            if (st == 1) { _waitSeed = -1; return 1; }
            if (st == 2) { _waitSeed = -1; _unreadSeeds++; return 2; }
            if (_waitSeed != s) { _waitSeed = s; _waitStart = _clock.Elapsed.TotalSeconds; R.RequestTileFirst(s % R.N, s / R.N); }
            if (_clock.Elapsed.TotalSeconds - _waitStart > SeedWait) { _waitSeed = -1; _unreadSeeds++; return 2; }
            return 0;
        }

        static void Step()
        {
            var R = _for;
            if (R == null || _plan == null || !ReferenceEquals(R, HydroSession.Region)) return;
            if (_job != null)
            {
                if (_job.Now == Sea.State.Done)
                {
                    if (_jobWhat == "ocean")
                    {
                        _oceans++;
                        if (_oceans == 1 && _seaHold != null) { _seaHold.I = _jobSeed % R.N + 0.5; _seaHold.J = _jobSeed / R.N + 0.5; }
                    }
                    else { _lakes++; if (_jobLake >= 0) _lakesIn.Add(_jobLake); }
                    Log.Line("hydration: " + _jobWhat + " in, " + _job.VolumeM3.ToString("#,0") + " m^3 over " + (_job.Taken * R.Basin.Area / 1e6).ToString("0.000") + " km^2 (" + _clock.Elapsed.TotalSeconds.ToString("0.0") + " s since the region was made)");
                    _job = null;
                }
                else if (_job.Now == Sea.State.Failed) { _failed++; _job = null; }
                else if (!ReferenceEquals(HydroSession.Seaing, _job)) { _job = null; }   // a command took it over
                else return;
            }
            string busy;
            if (HydroSession.Busy(out busy)) return;
            var b = R.Basin;
            while (_seaNext < _plan.SeaSeeds.Count && _seaTries < MaxSeaTries)
            {
                int s = _plan.SeaSeeds[_seaNext];
                if (b.Known[s] && b.D[s] > 0 && b.Surface(s) >= _plan.SeaLevel - AtLevelTol) { _seaNext++; continue; }   // already under the ocean another seed put in
                int ready = Ready(R, s);
                if (ready == 0) return;                                  // its ground is being read: wait, not a try
                _seaNext++;
                if (ready == 2) continue;                                // read and still unknown: not a try
                _seaTries++;
                _job = HydroSession.StartSeaQuiet(R, s, _plan.SeaLevel, "ocean"); _jobWhat = "ocean"; _jobSeed = s; _jobLake = -1;
                return;
            }
            while (_lakeNext < _plan.Lakes.Count)
            {
                var L = _plan.Lakes[_lakeNext];
                // 0.9.2: "already in" means at the lake's level, not merely wet: a river (or rain) reaching the deepest
                // point before the lake's turn left the lake unfilled for good (the old test was D > 0).
                if (b.Known[L.Seed] && b.D[L.Seed] > 0 && b.Surface(L.Seed) >= L.Level - AtLevelTol) { _lakesIn.Add(L.Lake); _lakeNext++; continue; }
                int ready = Ready(R, L.Seed);
                if (ready == 0) return;
                _lakeNext++;
                if (ready == 2) continue;
                _job = HydroSession.StartSeaQuiet(R, L.Seed, L.Level, "lake " + L.Lake); _jobWhat = "lake " + L.Lake; _jobSeed = L.Seed; _jobLake = L.Lake;
                return;
            }
        }

        internal static string Status()
        {
            if (Off) return "planet hydration off (" + Brand.Command + " auto on)";
            if (_for == null) return "planet hydration: no planet here ships its water";
            if (_plan == null) return "planet hydration: the saved region is kept as it came back";
            return "planet hydration (" + (_m != null ? _m.Planet : "?") + "): " + _plan.Describe() + "; " + _oceans + " ocean and " + _lakes + " lake fill(s) in, " + _failed + " fill(s) failed, " + _unreadSeeds + " seed(s) passed over (ground unread)"
                 + (_job != null ? "; " + _jobWhat + " going in" : "") + (_waitSeed >= 0 ? "; waiting for the ground under a seed" : "");
        }
    }
}
