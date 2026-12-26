// SURFACE LAKES: water at the scale of the planet's own lakes.
//
// Measured 2026-10-14 from EarthLike's maps: its "Lake areas" (material group value 82, Ice_03 20 m deep,
// slope 0-5 deg) are 84 regions, median ~2.1 km across, the largest ~5.1 km. A 1 m voxel field over
// kilometres is impossible, and 0.1.0's 64 m scan could never contain one -- that is why /water fill
// answered "nothing to fill" on flat ground. So a lake at this scale is solved on the SURFACE:
//
//   1. A tangent-plane grid around the lake. Each cell's ground is the planet shape's own surface
//      (MyPlanetShapeProvider, the function the game's terrain is built from), sampled by the caller.
//   2. The spill level: a minimax path (Dijkstra, key = highest ground crossed) from the lake's lowest
//      cell to the grid's edge, 8-connected so a diagonal gap counts as a way out.
//   3. The water: every cell connected to the start whose ground is below the level, plus a RING of the
//      dry cells around it. The sheet is drawn over both at exactly the level; where ground stands above
//      the level the opaque terrain hides it, so the TERRAIN draws the shoreline, at its own resolution.
//   4. A self-check the caller runs with fine samples: walk the ring's outer edge at 1 m. Any point
//      where the ground is below the level is a place the sheet's edge would show in the air. The level
//      is lowered until there are none.
//
// Pure: no game types. test/WaterCheck exercises all of it against terrain with known answers.
using System;
using System.Collections.Generic;
using VRageMath;

namespace HopelessWater
{
    /// <summary>A square grid on the plane tangent to the planet at a centre direction.</summary>
    public sealed class TangentGrid
    {
        public readonly Vector3D Up, E1, E2;   // unit vectors, planet frame
        public readonly double R0;             // reference radius for the plane
        public readonly double Cell;           // metres
        public readonly int N;                 // cells per side
        public TangentGrid(Vector3D centreDir, double r0, double cell, int n)
        {
            Up = Vector3D.Normalize(centreDir);
            var e1 = Vector3D.Cross(Up, Vector3D.Up);
            if (e1.LengthSquared() < 1e-8) e1 = Vector3D.Cross(Up, Vector3D.Right);
            E1 = Vector3D.Normalize(e1);
            E2 = Vector3D.Cross(Up, E1);
            R0 = r0; Cell = cell; N = n;
        }
        /// <summary>Direction (unit, planet frame) through grid point (u, v) in cell units; (0,0) is a corner.</summary>
        public Vector3D Dir(double u, double v)
        {
            double h = N * 0.5;
            return Vector3D.Normalize(Up * R0 + E1 * ((u - h) * Cell) + E2 * ((v - h) * Cell));
        }
        /// <summary>Grid coordinates of a planet-frame direction (inverse of Dir; gnomonic).</summary>
        public Vector2D UV(Vector3D dir)
        {
            dir = Vector3D.Normalize(dir);
            double t = R0 / Vector3D.Dot(dir, Up);
            var p = dir * t;
            double h = N * 0.5;
            return new Vector2D(Vector3D.Dot(p, E1) / Cell + h, Vector3D.Dot(p, E2) / Cell + h);
        }
    }

    public sealed class SheetLake
    {
        public TangentGrid Grid;
        public float[] Ground;      // per cell, surface radius - Grid.R0
        public int Start;
        public float Spill;         // relative to R0; +inf if the grid never lets it out
        public string Note;         // 2026-10-28 ClosedBasin: why the level was lowered, or why there is no lake
        public float Level;         // relative to R0
        public bool[] Wet, Ring;
        public int WetCells, RingCells;
        public bool RimAtEdge;      // the lip was found on the grid edge: the basin may continue past it
        public int Lowered;         // times the self-check lowered the level
        public double ExposedMetres;// ring edge length still below the level after the self-check
        public float MaxDepth;
        public string Error;
        public volatile int TerrainVersion;
        // THE SHORE BAND, at fine resolution: ring cells and the wet cells touching them, each split into
        // Sub x Sub sub-cells. Keys are fine-grid indices (fx + fn * fy, fn = N * Sub).
        public int Sub = 1;
        public bool[] Band;
        /// <summary>Dry shore cells whose fine samples cross the water level. The GPU draws these so the
        /// depth test can cut the beach. A dry cell that is entirely under the level is an inland hollow
        /// and is not set. Null: the GPU still treats every band cell as wet (lakes).</summary>
        public bool[] Cross;
        public HashSet<long> FineWet = new HashSet<long>(), FineRing = new HashSet<long>();
        /// <summary>Render-only shoreline voxel-skin tuck (+1.5 m above level), read solely by GpuWater.Tile() — never by physics/WaterBody.Covered.</summary>
        public HashSet<long> FineTuck;
        /// <summary>Render-only fine-cell dilation in GpuWater.Tile() (1 for lakes/fills, 2 for planetary oceans).</summary>
        public int ShorePad = 1;
        /// <summary>2026-12-13 THE FINE SHORE ATLAS (BuildBodyTile; render only, physics never reads it): per band cell a Sub x Sub block of the 2 m
        /// samples' ground over the drawn level (m, clamped +-64, half floats). FineBlock: per cell 0, or block + 1. FineAtlas: GpuData.FineRow
        /// blocks a row, row-major. Null: this tile has none (the coarse tile and the wet bits draw the shore).</summary>
        public int[] FineBlock;
        public ushort[] FineAtlas;
        public int FineBlocks;
        public int Bisections, FineSamples;
        public float CoarseSpill;
        // stage 3: the cover a manifest body's climate keeps, per cell (m; SeaIce), and how many cells carry it
        public float[] Ice; public int IceCells;
        public int IceVersion;           // 2026-10-26: bumped when the live ice (SeaIce.Live) changes the cover, so the GPU tile is uploaded again
        public double IceLive = double.NaN;   // the thickness SeaIce.Live last laid (m), NaN: the climate's static cover
        // 2026-10-29 our own seasons (IceSeason): the day the cover was laid for (NaN: the climate's static cover), the season at the tile's
        // middle (its stage, how far it has candled), and what SeaIce.Live needs to lay it again as the days pass
        public double IceDay = double.NaN, IceRot, IceFrozenDays; public int IceStage = 2; public bool IceBusy;   // (IceStage 2: winter, the default)
        public byte IceKind; public bool IceSalt; public System.Func<VRageMath.Vector3D, double> MeanAt;

        // ---- v0.2.4 prepacked GPU data (built off game thread in PrepareGpuAndShore) ----
        internal byte[] GpuGroundBytes, GpuWetBytes, GpuFineIdxBytes, GpuFineAtlasBytes, GpuShoreBytes;
        internal int GpuFineW, GpuFineRows;
        internal int GpuGroundIceVersion = int.MinValue;
        internal ShoreWaveField PrebuiltShore;

        /// <summary>v0.2.4: pack Ground + current Ice into GpuGroundBytes and record GpuGroundIceVersion (called on initial build and whenever SeaIce.Live bumps IceVersion).</summary>
        internal void PackGpuGround()
        {
            if (Grid == null || Ground == null) return;
            int n = Grid.N;
            int iceVer = IceVersion;
            var ice = Ice;
            var ground = new float[n * n * 2];
            for (int i = 0; i < n * n; i++)
            {
                ground[2 * i] = Ground[i];
                ground[2 * i + 1] = ice != null && i < ice.Length ? ice[i] : 0f;
            }
            var gb = new byte[ground.Length * 4];
            System.Buffer.BlockCopy(ground, 0, gb, 0, gb.Length);
            GpuGroundBytes = gb;
            GpuGroundIceVersion = iceVer;
        }

        /// <summary>v0.2.4: pre-build GPU tile bytes and ShoreWaveField off the game thread.
        /// Thread-safe, game-free, idempotent. Called on worker thread right after Ice is assigned.</summary>
        internal void PrepareGpuAndShore()
        {
            if (PrebuiltShore == null && Grid != null && Ground != null && Wet != null)
                PrebuiltShore = new ShoreWaveField(this);
            RepackGpuAll();
        }

        internal void RepackGpuAll()
        {
            if (Grid == null || Ground == null || Wet == null) return;
            // 1. PrebuiltShore + prepacked R16G16B16A16_Float shore distance/direction map (0 per-frame cost)
            if (PrebuiltShore == null) PrebuiltShore = new ShoreWaveField(this);
            GpuShoreBytes = PrebuiltShore.HasShore ? PrebuiltShore.PackGpuShoreBytes() : null;

            int n = Grid.N;
            int S = Sub;
            long fn = (long)n * S;
            bool hasFine = S > 1 && Band != null && (FineWet.Count > 0 || FineRing.Count > 0 || (FineTuck != null && FineTuck.Count > 0));

            // 2. GpuGroundBytes: n*n*2 floats (Ground[i], Ice[i])
            PackGpuGround();

            // 3. GpuWetBytes: O(|Fine|) wet bitmask -- mathematically equivalent to GpuWater.Tile lines 2316-2380
            var wet = new uint[n * n * 2];
            if (hasFine)
            {
                // O(|Fine|) approach: for each fine point or adjacent non-band wet cell, mark the exact (cell, sub-bit)
                // whose [fx0..fx1] x [fy0..fy1] dilation window overlaps it. Bit-for-bit identical to the nested-loop formula.
                var mask = new ulong[n * n];
                int pad = System.Math.Max(1, ShorePad);
                int cellReach = System.Math.Max(1, (pad + S - 1) / S);

                // Precompute per-subcell fine coordinate windows [fx0..fx1] (same along X and Y).
                var subLo = new int[8];
                var subHi = new int[8];
                for (int b = 0; b < 8; b++)
                {
                    subLo[b] = (b * S) / 8 - pad;
                    subHi[b] = System.Math.Max((b * S) / 8, ((b + 1) * S - 1) / 8) + pad;
                }

                // Precompute exact 64-bit overlap mask for any non-band wet cell at relative offset (dx, dy) in [-cellReach..+cellReach].
                int span = 2 * cellReach + 1;
                var borderMask = new ulong[span * span];
                for (int dy2 = -cellReach; dy2 <= cellReach; dy2++)
                {
                    int ry0 = -dy2 * S, ry1 = ry0 + S - 1;
                    for (int dx2 = -cellReach; dx2 <= cellReach; dx2++)
                    {
                        if (dx2 == 0 && dy2 == 0) continue;
                        int rx0 = -dx2 * S, rx1 = rx0 + S - 1;
                        ulong m = 0UL;
                        for (int by = 0; by < 8; by++)
                        {
                            if (subHi[by] < ry0 || subLo[by] > ry1) continue;
                            for (int bx = 0; bx < 8; bx++)
                            {
                                if (subHi[bx] < rx0 || subLo[bx] > rx1) continue;
                                m |= 1UL << ((by << 3) | bx);
                            }
                        }
                        borderMask[(dy2 + cellReach) * span + (dx2 + cellReach)] = m;
                    }
                }

                // Step 1: non-band wet cells are solid wet and stamp their exact pad overlap onto neighboring band cells.
                for (int i = 0; i < n * n; i++)
                {
                    if (Band[i]) continue;
                    bool w = Wet[i] || (Ring != null && Ring[i]);
                    if (!w) continue;
                    mask[i] = ulong.MaxValue;
                    int cx = i % n, cy = i / n;
                    for (int dy2 = -cellReach; dy2 <= cellReach; dy2++)
                    {
                        int ny2 = cy + dy2;
                        if (ny2 < 0 || ny2 >= n) continue;
                        int rowOff = (dy2 + cellReach) * span;
                        for (int dx2 = -cellReach; dx2 <= cellReach; dx2++)
                        {
                            if (dy2 == 0 && dx2 == 0) continue;
                            ulong bm = borderMask[rowOff + (dx2 + cellReach)];
                            if (bm == 0UL) continue;
                            int nx2 = cx + dx2;
                            if (nx2 < 0 || nx2 >= n) continue;
                            int ni = nx2 + n * ny2;
                            if (Band[ni]) mask[ni] |= bm;
                        }
                    }
                }

                // Step 2: iterate fine points and stamp exact overlap bits on every reachable band cell.
                System.Action<System.Collections.Generic.HashSet<long>> markFine = (fset) =>
                {
                    foreach (long fk in fset)
                    {
                        long gfx = fk % fn, gfy = fk / fn;
                        int fCx = (int)(gfx / S), fCy = (int)(gfy / S);
                        if (fCx < 0 || fCy < 0 || fCx >= n || fCy >= n) continue;
                        int fCi = fCx + n * fCy;
                        if (!Band[fCi] || (!Wet[fCi] && Cross != null && !Cross[fCi])) continue;
                        for (int tdy = -cellReach; tdy <= cellReach; tdy++)
                        {
                            int ty = fCy + tdy;
                            if (ty < 0 || ty >= n) continue;
                            int ly = (int)(gfy - (long)ty * S);
                            uint yBits = 0u;
                            for (int by = 0; by < 8; by++)
                                if (ly >= subLo[by] && ly <= subHi[by]) yBits |= 1u << by;
                            if (yBits == 0u) continue;
                            for (int tdx = -cellReach; tdx <= cellReach; tdx++)
                            {
                                int tx = fCx + tdx;
                                if (tx < 0 || tx >= n) continue;
                                int ti = tx + n * ty;
                                if (!Band[ti] || (!Wet[ti] && Cross != null && !Cross[ti])) continue;
                                if (mask[ti] == ulong.MaxValue) continue;
                                int lx = (int)(gfx - (long)tx * S);
                                ulong xRow = 0UL;
                                for (int bx = 0; bx < 8; bx++)
                                    if (lx >= subLo[bx] && lx <= subHi[bx]) xRow |= 1UL << bx;
                                if (xRow == 0UL) continue;
                                for (int by = 0; by < 8; by++)
                                    if ((yBits & (1u << by)) != 0u) mask[ti] |= xRow << (by << 3);
                            }
                        }
                    }
                };
                markFine(FineWet);
                markFine(FineRing);
                if (FineTuck != null) markFine(FineTuck);

                // Step 3: handle band cells that have !Wet && Cross != null && !Cross: force 0
                for (int i = 0; i < n * n; i++)
                {
                    ulong bits;
                    if (Band == null || !Band[i])
                    {
                        bool w = Wet[i] || (Ring != null && Ring[i]);
                        bits = w ? ulong.MaxValue : 0UL;
                    }
                    else if (!Wet[i] && Cross != null && !Cross[i])
                    {
                        bits = 0UL;
                    }
                    else
                    {
                        bits = mask[i];
                    }
                    wet[2 * i] = (uint)(bits & 0xFFFFFFFFUL);
                    wet[2 * i + 1] = (uint)(bits >> 32);
                }
            }
            else
            {
                for (int i = 0; i < n * n; i++)
                {
                    ulong bits;
                    if (Band == null || !Band[i])
                    {
                        bool w = Wet[i] || (Ring != null && Ring[i]);
                        bits = w ? ulong.MaxValue : 0UL;
                    }
                    else if (!Wet[i] && Cross != null && !Cross[i])
                    {
                        bits = 0UL;
                    }
                    else
                    {
                        bool w = Wet[i] || (Ring != null && Ring[i]) || (Cross != null ? Cross[i] : true);
                        bits = w ? ulong.MaxValue : 0UL;
                    }
                    wet[2 * i] = (uint)(bits & 0xFFFFFFFFUL);
                    wet[2 * i + 1] = (uint)(bits >> 32);
                }
            }
            var wb = new byte[wet.Length * 4];
            System.Buffer.BlockCopy(wet, 0, wb, 0, wb.Length);
            GpuWetBytes = wb;

            // 4. Fine idx + atlas bytes
            if (S >= 2 && S <= GpuData.MaxFineSub && FineBlocks > 0 && FineBlock != null && FineAtlas != null)
            {
                int fW = GpuData.FineRow * S;
                int fRows = ((FineBlocks + GpuData.FineRow - 1) / GpuData.FineRow) * S;
                var ib = new byte[n * n * 4];
                System.Buffer.BlockCopy(FineBlock, 0, ib, 0, ib.Length);
                var ab = new byte[fW * fRows * 2];
                System.Buffer.BlockCopy(FineAtlas, 0, ab, 0, ab.Length);
                GpuFineIdxBytes = ib;
                GpuFineAtlasBytes = ab;
                GpuFineW = fW;
                GpuFineRows = fRows;
            }
        }
    }

    public static class SheetSolver
    {
        static readonly int[] DX = { 1, -1, 0, 0, 1, 1, -1, -1 };
        static readonly int[] DY = { 0, 0, 1, -1, 1, -1, 1, -1 };

        /// <summary>Walk downhill (8-connected) from a cell to a local low point.</summary>
        public static int Descend(int n, float[] g, int start)
        {
            int cur = start;
            for (int step = 0; step < 4 * n; step++)
            {
                int x = cur % n, y = cur / n, best = cur; float bh = g[cur];
                for (int k = 0; k < 8; k++)
                {
                    int nx = x + DX[k], ny = y + DY[k];
                    if (nx < 0 || ny < 0 || nx >= n || ny >= n) continue;
                    int j = nx + n * ny;
                    if (g[j] < bh - 1e-4f) { bh = g[j]; best = j; }
                }
                if (best == cur) return cur;
                cur = best;
            }
            return cur;
        }

        /// <summary>Minimax height from start to any edge cell. rim = the cell where that height is crossed.</summary>
        public static float Spill(int n, float[] g, int start, out int rim)
        {
            rim = -1;
            var best = new float[n * n];
            var arg = new int[n * n];
            var done = new bool[n * n];
            for (int i = 0; i < best.Length; i++) best[i] = float.PositiveInfinity;
            var heap = new LakeSolver.MinHeap(1024);
            best[start] = g[start]; arg[start] = start; heap.Push(g[start], start);
            while (heap.Count > 0)
            {
                float key; int i; heap.Pop(out key, out i);
                if (done[i] || key > best[i]) continue;
                done[i] = true;
                int x = i % n, y = i / n;
                if (x == 0 || y == 0 || x == n - 1 || y == n - 1) { rim = arg[i]; return key; }
                for (int k = 0; k < 8; k++)
                {
                    int nx = x + DX[k], ny = y + DY[k];
                    int j = nx + n * ny;
                    if (done[j]) continue;
                    float h = g[j], nk = h > key ? h : key;
                    if (nk < best[j]) { best[j] = nk; arg[j] = h > key ? j : arg[i]; heap.Push(nk, j); }
                }
            }
            return float.PositiveInfinity;
        }

        /// <summary>Wet = 8-connected to start with ground below level. Ring = dry 8-neighbours of wet.</summary>
        public static void Flood(SheetLake L)
        {
            int n = L.Grid.N; var g = L.Ground;
            var wet = new bool[n * n]; var ring = new bool[n * n];
            int wc = 0, rc = 0; float maxDepth = 0;
            var q = new Queue<int>();
            if (g[L.Start] < L.Level) { wet[L.Start] = true; q.Enqueue(L.Start); wc = 1; }
            while (q.Count > 0)
            {
                int i = q.Dequeue(); int x = i % n, y = i / n;
                maxDepth = Math.Max(maxDepth, L.Level - g[i]);
                for (int k = 0; k < 8; k++)
                {
                    int nx = x + DX[k], ny = y + DY[k];
                    if (nx < 0 || ny < 0 || nx >= n || ny >= n) continue;
                    int j = nx + n * ny;
                    if (wet[j]) continue;
                    if (g[j] < L.Level) { wet[j] = true; wc++; q.Enqueue(j); }
                }
            }
            for (int i = 0; i < wet.Length; i++)
            {
                if (!wet[i]) continue;
                int x = i % n, y = i / n;
                for (int k = 0; k < 8; k++)
                {
                    int nx = x + DX[k], ny = y + DY[k];
                    if (nx < 0 || ny < 0 || nx >= n || ny >= n) continue;
                    int j = nx + n * ny;
                    if (!wet[j] && !ring[j]) { ring[j] = true; rc++; }
                }
            }
            L.Wet = wet; L.Ring = ring; L.WetCells = wc; L.RingCells = rc; L.MaxDepth = maxDepth;
        }

        /// <summary>
        /// THE ICE'S OWN BANKS, for a lake the planet marks on its map (EarthLike's "Lake areas", its ice
        /// lakes) when nobody has filled it: the highest level at which the flood from the lake's lowest cell
        /// stays inside the marked lake area -- flooded cells outside it no more than
        /// <paramref name="tolerance"/> of the area -- by bisection (the flood only grows with the level).
        /// Never above <paramref name="ceiling"/>. Why not the overflow: measured 2026-10-14 on the owner's
        /// ice lake, it sits in a closed highland basin whose overflow climbs as the search widens (R+1247 in
        /// 3 km, 1259 in 4, 1436 in 8, 1789 in 12) -- there is no one overflow to fill to. The banks are a
        /// property of the lake itself: R+1126.3 there, 10 m over the ice. /water fill raises it from there.
        /// </summary>
        public static float ContainedLevel(TangentGrid grid, float[] ground, int start, bool[] area, float tolerance, float ceiling, out int areaWet, out int outsideWet)
        {
            int areaCells = 0;
            for (int i = 0; i < area.Length; i++) if (area[i]) areaCells++;
            float allowed = Math.Max(0f, tolerance * areaCells);
            int aw = 0, ow = 0;
            Func<float, bool> ok = lv =>
            {
                var T = new SheetLake { Grid = grid, Ground = ground, Start = start, Level = lv };
                Flood(T);
                aw = 0; ow = 0;
                for (int i = 0; i < T.Wet.Length; i++) if (T.Wet[i]) { if (area[i]) aw++; else ow++; }
                return ow <= allowed;
            };
            float lo = ground[start], hi = ceiling;
            if (ok(hi)) { areaWet = aw; outsideWet = ow; return hi; }
            for (int it = 0; it < 30 && hi - lo > 0.01f; it++)
            {
                float mid = 0.5f * (lo + hi);
                if (ok(mid)) lo = mid; else hi = mid;
            }
            ok(lo);
            areaWet = aw; outsideWet = ow;
            return lo;
        }

        /// <summary>The 8-connected region of <paramref name="mask"/> containing <paramref name="seed"/>.</summary>
        public static bool[] Region(int n, bool[] mask, int seed)
        {
            var r = new bool[mask.Length];
            if (seed < 0 || !mask[seed]) return r;
            var q = new Queue<int>(); r[seed] = true; q.Enqueue(seed);
            while (q.Count > 0)
            {
                int i = q.Dequeue(), x = i % n, y = i / n;
                for (int k = 0; k < 8; k++)
                {
                    int nx = x + DX[k], ny = y + DY[k];
                    if (nx < 0 || ny < 0 || nx >= n || ny >= n) continue;
                    int j = nx + n * ny;
                    if (mask[j] && !r[j]) { r[j] = true; q.Enqueue(j); }
                }
            }
            return r;
        }

        /// <summary>
        /// Solve one lake. Coarse first: descend from the seed, find the spill on the grid. Then THE SHORE
        /// BAND decides the level: at a trial level, the band (ring cells and the wet cells touching them)
        /// is sampled at Sub x Sub per cell with <paramref name="fine"/>, and water is flooded through it;
        /// if it reaches a coarse cell that is neither wet nor ring, the grid missed a way out (a channel
        /// narrower than a cell) and that level ESCAPES. Escape is monotone in the level (a lower level
        /// floods a subset), so the highest level that holds is found by bisection, and the lake is
        /// filled <paramref name="margin"/> below it. With fine == null the coarse answer stands (tests).
        /// </summary>
        public static SheetLake Solve(TangentGrid grid, float[] ground, int seed, float margin, float requestedLevel,
                                      Func<double, double, float> fine, int sub)
        {
            var L = new SheetLake { Grid = grid, Ground = ground, Sub = fine == null ? 1 : Math.Max(1, sub) };
            int n = grid.N;
            L.Start = Descend(n, ground, seed);
            int rim;
            L.Spill = L.CoarseSpill = Spill(n, ground, L.Start, out rim);
            if (float.IsPositiveInfinity(L.Spill)) { L.Error = "no way out of the grid at all"; return L; }
            int rx = rim % n, ry = rim / n;
            // On flat ground the way out is level with the start, so the highest point crossed is the start
            // itself and the lip never moves to the edge -- but water there runs off across the flat, and the
            // honest answer is that the basin, if any, is bigger than the search (0.2.1: /water fill on a flat
            // ice plateau stopped at 1 km instead of looking further).
            L.RimAtEdge = rx == 0 || ry == 0 || rx == n - 1 || ry == n - 1 || L.Spill - ground[L.Start] < 0.05f;
            float floor = ground[L.Start] + 0.05f;
            float hi = L.Spill;
            if (!float.IsNaN(requestedLevel) && requestedLevel + margin < hi) hi = requestedLevel + margin;
            Func<string> nothing = () => "nothing to fill: the lowest way out is " + (L.Spill - ground[L.Start]).ToString("0.00") + " m above the lowest ground"
                        + (L.RimAtEdge ? " and it is at the edge of the search -- the basin, if there is one, is bigger than the search" : "");
            if (!(hi - margin > floor)) { L.Error = nothing(); return L; }
            if (fine == null)
            {
                L.Level = hi - margin; Flood(L); return L;
            }
            var memo = new Dictionary<long, float>();
            // Does water at this level stay inside wet + ring?
            Func<float, bool> holds = lv => { L.Level = lv; Flood(L); return !FineFlood(L, fine, memo); };
            float best;
            if (holds(hi - 0.001f)) best = hi;
            else
            {
                float lo = floor;
                if (!holds(lo)) { L.Error = "water escapes the basin at every level (a way out finer than the grid)"; return L; }
                for (int it = 0; it < 16 && hi - lo > 0.02f; it++)
                {
                    float mid = 0.5f * (lo + hi);
                    L.Bisections++;
                    if (holds(mid)) lo = mid; else hi = mid;
                }
                best = lo;
                L.Spill = best;
            }
            float level = best - margin;
            if (!(level > floor)) { L.Error = nothing(); return L; }
            if (!holds(level)) { L.Error = "internal: the level below the bisected spill escapes"; return L; }
            L.FineSamples = memo.Count;
            return L;
        }

        /// <summary>
        /// Flood the shore band at fine resolution. Sets Band, FineWet, FineRing. Returns true if the water
        /// ESCAPES -- reaches a sub-cell next to a coarse cell that is neither wet nor ring.
        /// </summary>
        public static bool FineFlood(SheetLake L, Func<double, double, float> fine, Dictionary<long, float> memo)
        {
            int n = L.Grid.N, S = L.Sub; long fn = (long)n * S;
            var band = new bool[n * n];
            for (int i = 0; i < band.Length; i++)
            {
                if (L.Ring[i]) { band[i] = true; continue; }
                if (!L.Wet[i]) continue;
                int x = i % n, y = i / n;
                for (int k = 0; k < 8 && !band[i]; k++)
                {
                    int nx = x + DX[k], ny = y + DY[k];
                    if (nx < 0 || ny < 0 || nx >= n || ny >= n || L.Ring[nx + n * ny]) band[i] = true;
                }
            }
            L.Band = band;
            Func<long, float> g = f =>
            {
                float h;
                if (memo.TryGetValue(f, out h)) return h;
                long fx = f % fn, fy = f / fn;
                h = fine((fx + 0.5) / S, (fy + 0.5) / S);
                memo[f] = h; return h;
            };
            var wet = new HashSet<long>(); var q = new Queue<long>();
            // Seeds: band sub-cells below the level that touch a wet coarse cell's interior (non-band wet),
            // or, for a lake with no interior, the start cell's sub-cells below the level.
            bool anyInterior = false;
            for (int i = 0; i < band.Length; i++) if (L.Wet[i] && !band[i]) { anyInterior = true; break; }
            for (int i = 0; i < band.Length; i++)
            {
                if (!band[i]) continue;
                int x = i % n, y = i / n;
                bool seedCell = !anyInterior ? i == L.Start : false;
                if (anyInterior)
                    for (int k = 0; k < 8 && !seedCell; k++)
                    {
                        int nx = x + DX[k], ny = y + DY[k];
                        if (nx >= 0 && ny >= 0 && nx < n && ny < n && L.Wet[nx + n * ny] && !band[nx + n * ny]) seedCell = true;
                    }
                if (!seedCell) continue;
                for (int sy = 0; sy < S; sy++) for (int sx = 0; sx < S; sx++)
                {
                    long f = (long)(x * S + sx) + fn * (y * S + sy);
                    if (g(f) < L.Level && wet.Add(f)) q.Enqueue(f);
                }
            }
            bool escaped = false;
            var ring = new HashSet<long>();
            // Water that leaves the band has NOT necessarily left the basin. 0.2.2, measured on the owner's
            // ice lake: at 1.5 m under the overflow the fine flood stepped 8 mm into a dip one cell past the
            // ring, 760 m from the real way out, and the old rule ("past the ring = escaped") refused the
            // level -- while 3 m under the same overflow passed (that cell was ring by then). Escape is not
            // monotone under that rule, so the bisection could not trust it. Now the shore follows the
            // water: a dry cell it reaches joins the band; a cell under the level joins the lake with
            // everything coarse-connected to it. Water has escaped only when it reaches the grid's edge.
            Action<int> grow = null;
            Action<int> joinBand = ci =>
            {
                if (band[ci]) return;
                band[ci] = true;
                int x = ci % n, y = ci / n;
                // Its sub-cells under the level that touch water already found are reached by the flood
                // itself; sub-cells beside an interior (non-band) wet cell are seeded here.
                bool besideInterior = false;
                for (int k = 0; k < 8 && !besideInterior; k++)
                {
                    int nx = x + DX[k], ny = y + DY[k];
                    if (nx >= 0 && ny >= 0 && nx < n && ny < n && L.Wet[nx + n * ny] && !band[nx + n * ny]) besideInterior = true;
                }
                if (!besideInterior) return;
                for (int sy = 0; sy < S; sy++) for (int sx = 0; sx < S; sx++)
                {
                    long f = (long)(x * S + sx) + fn * (y * S + sy);
                    if (g(f) < L.Level && wet.Add(f)) q.Enqueue(f);
                }
            };
            grow = c0 =>
            {
                // A coarse-low region the grid did not connect to the lake: flood it at coarse resolution,
                // make its edge cells band, and its dry neighbours ring + band. A cell on the grid's edge
                // is band too, so the fine flood walks to the edge -- that is the escape, as everywhere.
                var cq = new Queue<int>(); var added = new List<int>();
                L.Wet[c0] = true; L.WetCells++; cq.Enqueue(c0); added.Add(c0);
                if (L.Ring[c0]) { L.Ring[c0] = false; L.RingCells--; }
                while (cq.Count > 0)
                {
                    int i = cq.Dequeue(), x = i % n, y = i / n;
                    L.MaxDepth = Math.Max(L.MaxDepth, L.Level - L.Ground[i]);
                    for (int k = 0; k < 8; k++)
                    {
                        int nx = x + DX[k], ny = y + DY[k];
                        if (nx < 0 || ny < 0 || nx >= n || ny >= n) continue;
                        int j = nx + n * ny;
                        if (L.Wet[j] || !(L.Ground[j] < L.Level)) continue;
                        L.Wet[j] = true; L.WetCells++; cq.Enqueue(j); added.Add(j);
                        if (L.Ring[j]) { L.Ring[j] = false; L.RingCells--; }
                    }
                }
                foreach (int i in added)
                {
                    int x = i % n, y = i / n;
                    for (int k = 0; k < 8; k++)
                    {
                        int nx = x + DX[k], ny = y + DY[k];
                        if (nx < 0 || ny < 0 || nx >= n || ny >= n) { band[i] = true; continue; }
                        int j = nx + n * ny;
                        if (L.Wet[j]) continue;
                        if (!L.Ring[j]) { L.Ring[j] = true; L.RingCells++; }
                        band[i] = true;
                    }
                }
                foreach (int i in added) if (band[i]) { band[i] = false; joinBand(i); band[i] = true; }
                foreach (int i in added)
                {
                    int x = i % n, y = i / n;
                    for (int k = 0; k < 8; k++)
                    {
                        int nx = x + DX[k], ny = y + DY[k];
                        if (nx >= 0 && ny >= 0 && nx < n && ny < n && L.Ring[nx + n * ny]) joinBand(nx + n * ny);
                    }
                }
            };
            while (q.Count > 0 && !escaped)
            {
                long f = q.Dequeue(); long fx = f % fn, fy = f / fn;
                for (int k = 0; k < 8; k++)
                {
                    long nx = fx + DX[k], ny = fy + DY[k];
                    if (nx < 0 || ny < 0 || nx >= fn || ny >= fn) { escaped = true; continue; }
                    int cx = (int)(nx / S), cy = (int)(ny / S), ci = cx + n * cy;
                    long nf = nx + fn * ny;
                    if (!band[ci])
                    {
                        if (L.Wet[ci]) continue;                   // interior wet: already water
                        // The water touches a cell past the shore band: the shore is wider than the grid
                        // saw. (A dry sub-cell there still joins, so the sheet's edge is buried in it.)
                        if (L.Ground[ci] < L.Level && g(nf) < L.Level) { grow(ci); if (!band[ci]) continue; }
                        else joinBand(ci);
                    }
                    if (wet.Contains(nf)) continue;
                    if (g(nf) < L.Level) { wet.Add(nf); q.Enqueue(nf); }
                    else ring.Add(nf);
                }
            }
            L.FineWet = wet; L.FineRing = ring;
            return escaped;
        }

        /// <summary>
        /// Length of the sheet's outer edge (the ring's outside boundary) where the fine ground is BELOW the
        /// level -- where the edge of the water would hang in the air. lowest = the lowest such ground.
        /// </summary>
        public static double Exposed(SheetLake L, Func<double, double, float> fine, double step, out float lowest)
        {
            // The sheet's outer edge: sides of drawn fine sub-cells (FineWet or FineRing) that border an
            // undrawn sub-cell. Interior wet coarse cells are drawn whole and never border the outside.
            int n = L.Grid.N, S = L.Sub; long fn = (long)n * S;
            lowest = float.PositiveInfinity; double len = 0, sc = L.Grid.Cell / S;
            Func<long, long, bool> drawn = (fx, fy) =>
            {
                if (fx < 0 || fy < 0 || fx >= fn || fy >= fn) return false;
                int ci = (int)(fx / S) + n * (int)(fy / S);
                if (L.Wet[ci] && (L.Band == null || !L.Band[ci])) return true;
                long f = fx + fn * fy;
                return L.FineWet.Contains(f) || L.FineRing.Contains(f);
            };
            int samples = Math.Max(1, (int)Math.Ceiling(sc / step));
            foreach (var f in L.FineRing)
            {
                long x = f % fn, y = f / fn;
                for (int side = 0; side < 4; side++)
                {
                    if (drawn(x + DX[side], y + DY[side])) continue;
                    double ax, ay, bx, by;
                    if (side == 0) { ax = x + 1; ay = y; bx = x + 1; by = y + 1; }
                    else if (side == 1) { ax = x; ay = y; bx = x; by = y + 1; }
                    else if (side == 2) { ax = x; ay = y + 1; bx = x + 1; by = y + 1; }
                    else { ax = x; ay = y; bx = x + 1; by = y; }
                    for (int s2 = 0; s2 <= samples; s2++)
                    {
                        double t = (double)s2 / samples;
                        float h = fine((ax + (bx - ax) * t) / S, (ay + (by - ay) * t) / S);
                        if (h < L.Level) { len += sc / samples; if (h < lowest) lowest = h; }
                    }
                }
            }
            return len;
        }
    }

    /// <summary>
    /// THE SHEET: wet + ring cells, at exactly the level, cut into tiles. Each tile is a runtime model in
    /// its OWN rotated frame -- local Y along the planet's up at the tile centre -- because runtime models
    /// store positions as half floats (11-bit mantissa). Horizontal coordinates reach hundreds of metres
    /// and lose centimetres, which does not matter on a flat sheet; the vertical coordinate stays within
    /// the sphere's sag (a few metres) and keeps millimetres. In a world-aligned frame the up direction
    /// mixes all three axes and the large horizontal error would become vertical error.
    /// </summary>
    public static class SheetMesher
    {
        public sealed class Tile { public MatrixD Frame; public MeshData Mesh; public int Cells; }

        /// <summary>Tiles of tileCells x tileCells grid cells. Frames are in the planet frame (origin = planet centre).
        /// Interior wet cells are one quad each; shore-band cells are drawn as their fine wet and ring
        /// sub-cells. Vertices are keyed on the fine grid, so coarse and fine quads share their corners.</summary>
        public static List<Tile> Build(SheetLake L, int tileCells, double uvMetres)
        {
            var g = L.Grid; int n = g.N, S = L.Sub; long fn = (long)n * S;
            var tiles = new List<Tile>();
            double R = g.R0 + L.Level;
            Func<int, bool> interior = i => L.Wet[i] && (L.Band == null || !L.Band[i]);
            for (int ty = 0; ty < n; ty += tileCells)
            for (int tx = 0; tx < n; tx += tileCells)
            {
                int y1 = Math.Min(n, ty + tileCells), x1 = Math.Min(n, tx + tileCells);
                bool any = false;
                for (int y = ty; y < y1 && !any; y++) for (int x = tx; x < x1 && !any; x++)
                {
                    int i = x + n * y;
                    if (interior(i) || (L.Band != null && L.Band[i]) || (L.Band == null && L.Ring[i])) any = true;
                }
                if (!any) continue;
                Vector3D cdir = g.Dir(tx + tileCells * 0.5, ty + tileCells * 0.5);
                Vector3D origin = cdir * R;
                Vector3D fwd = Vector3D.Normalize(g.E2 - cdir * Vector3D.Dot(g.E2, cdir));
                MatrixD frame = MatrixD.CreateWorld(origin, fwd, cdir);
                MatrixD inv = MatrixD.Invert(frame);
                var m = new MeshData();
                var vid = new Dictionary<long, int>();
                Vector3 tan = Vector3.Normalize((Vector3)Vector3D.TransformNormal(g.E1, inv));
                Func<long, long, int> vert = (fx, fy) =>
                {
                    long key = fy * (fn + 1) + fx;
                    int id;
                    if (vid.TryGetValue(key, out id)) return id;
                    Vector3D d = g.Dir((double)fx / S, (double)fy / S);
                    Vector3D p = Vector3D.Transform(d * R, inv);
                    id = m.Positions.Count;
                    m.Positions.Add((Vector3)p);
                    m.Normals.Add(Vector3.Normalize((Vector3)Vector3D.TransformNormal(d, inv)));
                    m.Tangents.Add(tan);
                    m.UV.Add(new Vector2((float)(fx * g.Cell / S / uvMetres), (float)(fy * g.Cell / S / uvMetres)));
                    m.Box.Include((Vector3)p);
                    vid[key] = id;
                    return id;
                };
                Action<long, long, long> quad = (fx, fy, size) =>
                {
                    int a = vert(fx, fy), b = vert(fx + size, fy), c = vert(fx + size, fy + size), d = vert(fx, fy + size);
                    // BOTH SIDES. The transparent model pass (MyTransparentModelPass, VRage.Render11 IL) never
                    // sets a rasterizer state, so its deferred context runs D3D11's default -- back faces
                    // culled -- and no rasterizer state is set from RenderFlags.NoBackFaceCulling in that
                    // pass. In game 2026-10-14 (0.2.4): one winding showed from below and not from above.
                    // So every quad is drawn twice, once per winding, on the same vertices; the normal stays
                    // up (the Glass shader lights with it as given -- that is the look already seen from below).
                    m.Indices.Add(a); m.Indices.Add(b); m.Indices.Add(c);
                    m.Indices.Add(a); m.Indices.Add(c); m.Indices.Add(d);
                    m.Indices.Add(a); m.Indices.Add(c); m.Indices.Add(b);
                    m.Indices.Add(a); m.Indices.Add(d); m.Indices.Add(c);
                    m.Quads++;
                };
                int cells = 0;
                for (int y = ty; y < y1; y++)
                    for (int x = tx; x < x1; x++)
                    {
                        int i = x + n * y;
                        if (interior(i)) { quad((long)x * S, (long)y * S, S); cells++; continue; }
                        if (L.Band == null) { if (L.Ring[i]) { quad(x, y, 1); cells++; } continue; }
                        if (!L.Band[i]) continue;
                        for (int sy = 0; sy < S; sy++) for (int sx = 0; sx < S; sx++)
                        {
                            long f = (long)(x * S + sx) + fn * (y * S + sy);
                            if (L.FineWet.Contains(f) || L.FineRing.Contains(f)) { quad((long)x * S + sx, (long)y * S + sy, 1); cells++; }
                        }
                    }
                if (m.Quads > 0) tiles.Add(new Tile { Frame = frame, Mesh = m, Cells = cells });
            }
            return tiles;
        }
    }
}
