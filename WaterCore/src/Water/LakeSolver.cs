// THE WATER FIELD, FROM THE TERRAIN THE GAME ACTUALLY BUILT.
//
// Input: one block of voxel content read back out of the planet's storage (LOD 0, 1 m), and the
// planet centre. Nothing here touches the game, so the whole solver runs offline against real or
// synthetic blocks (test/SolverCheck).
//
// A lake is: every OPEN voxel below a level L that is connected (6-neighbour) to a start voxel.
// Open means content <= 127, the renderer's own iso threshold (VOXEL_ISO_LEVEL 0x7F), not zero.
// Height is the distance from the planet centre -- water is level on a sphere, not in a box.
//
// The level is not guessed. SpillLevel is the lowest level at which water from the start voxel
// could escape the block: a minimax path search (Dijkstra with key = the highest point crossed so
// far). Below that level the water is contained by terrain the block can see; at or above it, it
// would run out of the block, and the solver says so instead of drawing water hanging in the air.
using System;
using System.Collections.Generic;
using VRageMath;

namespace HopelessWater
{
    /// <summary>A block of voxel content and, per voxel, its height above a reference radius.</summary>
    public sealed class VoxelBlock
    {
        public readonly int NX, NY, NZ;
        public readonly byte[] Content;
        /// <summary>Distance from the planet centre minus R0, per voxel, metres.</summary>
        public readonly float[] H;
        public readonly double R0;

        /// <param name="relOrigin">Voxel (0,0,0)'s position minus the planet centre, metres. Voxel
        /// (x,y,z) is at relOrigin + (x,y,z): storage voxels sit on whole metres with no half-voxel
        /// offset (VoxelCoordToLocalPosition is coord * 1).</param>
        public VoxelBlock(int nx, int ny, int nz, byte[] content, Vector3D relOrigin)
        {
            if (content == null || content.Length != nx * ny * nz) throw new ArgumentException("content is not nx*ny*nz");
            NX = nx; NY = ny; NZ = nz; Content = content;
            R0 = (relOrigin + new Vector3D(nx, ny, nz) * 0.5).Length();
            H = new float[content.Length];
            for (int z = 0; z < nz; z++)
            for (int y = 0; y < ny; y++)
            {
                double dy = relOrigin.Y + y, dz = relOrigin.Z + z;
                double yz = dy * dy + dz * dz;
                int row = nx * (y + ny * z);
                for (int x = 0; x < nx; x++)
                {
                    double dx = relOrigin.X + x;
                    H[row + x] = (float)(Math.Sqrt(dx * dx + yz) - R0);
                }
            }
        }

        public int Index(int x, int y, int z) { return x + NX * (y + NY * z); }
        public void Coords(int i, out int x, out int y, out int z) { x = i % NX; int t = i / NX; y = t % NY; z = t / NY; }
        public bool Open(int i) { return Content[i] <= LakeSolver.OpenMax; }
        public bool OnBoundary(int i)
        {
            int x, y, z; Coords(i, out x, out y, out z);
            return x == 0 || y == 0 || z == 0 || x == NX - 1 || y == NY - 1 || z == NZ - 1;
        }
    }

    public static class LakeSolver
    {
        /// <summary>The renderer's iso level. Content at or below this is open space.</summary>
        public const byte OpenMax = 127;

        static readonly int[] DX = { 1, -1, 0, 0, 0, 0 };
        static readonly int[] DY = { 0, 0, 1, -1, 0, 0 };
        static readonly int[] DZ = { 0, 0, 0, 0, 1, -1 };

        /// <summary>
        /// From an open voxel, walk downhill through open voxels to a local low point. A player stands
        /// in the air above the bottom of a basin; the flood must start at the bottom, or a level
        /// below the player's boots would find no water to fill. Returns -1 if start is not open.
        /// </summary>
        public static int Descend(VoxelBlock b, int start, int maxSteps)
        {
            if (start < 0 || start >= b.Content.Length || !b.Open(start)) return -1;
            int cur = start;
            for (int step = 0; step < maxSteps; step++)
            {
                int x, y, z; b.Coords(cur, out x, out y, out z);
                int best = cur; float bh = b.H[cur];
                for (int k = 0; k < 6; k++)
                {
                    int nx = x + DX[k], ny = y + DY[k], nz = z + DZ[k];
                    if (nx < 0 || ny < 0 || nz < 0 || nx >= b.NX || ny >= b.NY || nz >= b.NZ) continue;
                    int n = b.Index(nx, ny, nz);
                    if (b.Open(n) && b.H[n] < bh - 1e-4f) { bh = b.H[n]; best = n; }
                }
                if (best == cur) return cur;
                cur = best;
            }
            return cur;
        }

        /// <summary>
        /// THE LEVEL AT WHICH WATER FROM <paramref name="start"/> WOULD LEAVE THE BLOCK. The minimax
        /// path height from start to any boundary voxel, through open voxels. +infinity if no open path
        /// reaches the boundary (a sealed pocket). NaN if the search hit maxVisits first -- an answer
        /// that was not computed is not reported as one.
        /// </summary>
        /// <param name="rim">The voxel where that highest point is crossed -- the lip the water would
        /// pour over. -1 when there is none.</param>
        /// <param name="height">The height each open voxel counts as on a path: b.H (voxel centres) or
        /// GroundBelow(b) (the ground under each voxel, to a fraction of a voxel).</param>
        public static float SpillLevel(VoxelBlock b, int start, int maxVisits, float[] height, out int visited, out int rim)
        {
            visited = 0; rim = -1;
            if (start < 0 || !b.Open(start)) return float.NaN;
            int n0 = b.Content.Length;
            var done = new bool[n0];
            var best = new float[n0];
            var arg = new int[n0];
            for (int k = 0; k < n0; k++) best[k] = float.PositiveInfinity;
            var heap = new MinHeap(1024);
            best[start] = height[start]; arg[start] = start;
            heap.Push(height[start], start);
            while (heap.Count > 0)
            {
                float key; int i;
                heap.Pop(out key, out i);
                if (done[i] || key > best[i]) continue;
                done[i] = true;
                if (++visited > maxVisits) return float.NaN;
                if (b.OnBoundary(i)) { rim = arg[i]; return key; }
                int x, y, z; b.Coords(i, out x, out y, out z);
                for (int k = 0; k < 6; k++)
                {
                    int nx = x + DX[k], ny = y + DY[k], nz = z + DZ[k];
                    if (nx < 0 || ny < 0 || nz < 0 || nx >= b.NX || ny >= b.NY || nz >= b.NZ) continue;
                    int n = b.Index(nx, ny, nz);
                    if (done[n] || !b.Open(n)) continue;
                    float h = height[n];
                    float nk = h > key ? h : key;
                    if (nk < best[n]) { best[n] = nk; arg[n] = h > key ? n : arg[i]; heap.Push(nk, n); }
                }
            }
            return float.PositiveInfinity;
        }

        /// <summary>
        /// THE GROUND UNDER EACH OPEN VOXEL, TO A FRACTION OF A VOXEL. Searching on voxel centres answers
        /// in whole voxels: the first OPEN voxel over a lip can be most of a metre above the ground the
        /// water actually pours over, and filling to that stands the water proud of the lip (WaterCheck
        /// caught exactly that: 0.11 m above a lip at 1.644). So each open voxel also gets the iso
        /// crossing (content 127.5) between it and the lowest solid neighbour beneath it -- the same linear
        /// ramp the renderer contours. An open voxel with nothing solid beneath counts as one voxel lower
        /// than itself: water passing it would pass through the open voxel below, whose own floor is lower
        /// still. Solid voxels are NaN.
        /// </summary>
        public static float[] GroundBelow(VoxelBlock b)
        {
            var gb = new float[b.Content.Length];
            for (int z = 0; z < b.NZ; z++)
            for (int y = 0; y < b.NY; y++)
            for (int x = 0; x < b.NX; x++)
            {
                int i = b.Index(x, y, z);
                if (!b.Open(i)) { gb[i] = float.NaN; continue; }
                int below = -1; float bh = b.H[i];
                for (int k = 0; k < 6; k++)
                {
                    int nx = x + DX[k], ny = y + DY[k], nz = z + DZ[k];
                    if (nx < 0 || ny < 0 || nz < 0 || nx >= b.NX || ny >= b.NY || nz >= b.NZ) continue;
                    int n = b.Index(nx, ny, nz);
                    if (b.H[n] < bh) { bh = b.H[n]; below = n; }
                }
                if (below < 0) { gb[i] = b.H[i]; continue; }          // the lowest voxel around: no floor known
                if (b.Open(below)) { gb[i] = b.H[i] - 1f; continue; } // open beneath: the floor is further down
                float cLow = b.Content[below], cHigh = b.Content[i];
                float t = (cLow - 127.5f) / (cLow - cHigh);
                if (t < 0f) t = 0f; else if (t > 1f) t = 1f;
                gb[i] = b.H[below] + t * (b.H[i] - b.H[below]);
            }
            return gb;
        }

        /// <summary>Every open voxel below <paramref name="level"/> connected to start. Counts what it took.</summary>
        public static bool[] Flood(VoxelBlock b, int start, float level, out int count, out bool touchedBoundary)
        {
            count = 0; touchedBoundary = false;
            var water = new bool[b.Content.Length];
            if (start < 0 || !b.Open(start) || !(b.H[start] < level)) return water;
            var q = new Queue<int>();
            water[start] = true; q.Enqueue(start); count = 1;
            while (q.Count > 0)
            {
                int i = q.Dequeue();
                if (b.OnBoundary(i)) touchedBoundary = true;
                int x, y, z; b.Coords(i, out x, out y, out z);
                for (int k = 0; k < 6; k++)
                {
                    int nx = x + DX[k], ny = y + DY[k], nz = z + DZ[k];
                    if (nx < 0 || ny < 0 || nz < 0 || nx >= b.NX || ny >= b.NY || nz >= b.NZ) continue;
                    int n = b.Index(nx, ny, nz);
                    if (water[n] || !b.Open(n) || !(b.H[n] < level)) continue;
                    water[n] = true; count++; q.Enqueue(n);
                }
            }
            return water;
        }

        /// <summary>
        /// THE FIELD THE MESHER CONTOURS. Positive is water. Inside the water mask it is the signed height
        /// below the level, so the top surface lands exactly on the level sphere. The mask is the flood
        /// grown <paramref name="dilate"/> voxels into rock and into the air above the level (never into
        /// unconnected open space below it), so where the water meets rock the
        /// contour is pushed INTO the rock and the opaque terrain hides it; the only face left showing is
        /// the one at the level. Outside the mask the field is -Clamp.
        /// </summary>
        public static float[] Field(VoxelBlock b, bool[] water, float level, int dilate, float clamp)
        {
            var mask = (bool[])water.Clone();
            for (int pass = 0; pass < dilate; pass++)
            {
                var next = (bool[])mask.Clone();
                for (int z = 0; z < b.NZ; z++)
                for (int y = 0; y < b.NY; y++)
                for (int x = 0; x < b.NX; x++)
                {
                    int i = b.Index(x, y, z);
                    if (!mask[i]) continue;
                    for (int k = 0; k < 6; k++)
                    {
                        int nx = x + DX[k], ny = y + DY[k], nz = z + DZ[k];
                        if (nx < 0 || ny < 0 || nz < 0 || nx >= b.NX || ny >= b.NY || nz >= b.NZ) continue;
                        int n = b.Index(nx, ny, nz);
                        // Grow into ROCK (to bury the wall in it) and into the AIR ABOVE THE LEVEL (so
                        // the top surface interpolates to exactly the level). Never into open space
                        // below the level that the flood did not reach: that is a different basin
                        // behind a thin wall, and water must not show through into it.
                        if (!b.Open(n) || b.H[n] >= level) next[n] = true;
                    }
                }
                mask = next;
            }
            var g = new float[b.Content.Length];
            for (int i = 0; i < g.Length; i++)
            {
                if (!mask[i]) { g[i] = -clamp; continue; }
                float v = level - b.H[i];
                g[i] = v > clamp ? clamp : (v < -clamp ? -clamp : v);
            }
            return g;
        }

        /// <summary>A binary min-heap of (key, index). Ties are broken by nothing; the search does not need them to be.</summary>
        public sealed class MinHeap
        {
            float[] _k; int[] _v; int _n;
            public MinHeap(int cap) { _k = new float[cap]; _v = new int[cap]; }
            public int Count { get { return _n; } }
            public void Push(float key, int v)
            {
                if (_n == _k.Length) { Array.Resize(ref _k, _n * 2); Array.Resize(ref _v, _n * 2); }
                int i = _n++;
                while (i > 0)
                {
                    int p = (i - 1) >> 1;
                    if (_k[p] <= key) break;
                    _k[i] = _k[p]; _v[i] = _v[p]; i = p;
                }
                _k[i] = key; _v[i] = v;
            }
            public void Pop(out float key, out int v)
            {
                key = _k[0]; v = _v[0];
                float lk = _k[--_n]; int lv = _v[_n];
                int i = 0;
                while (true)
                {
                    int c = 2 * i + 1;
                    if (c >= _n) break;
                    if (c + 1 < _n && _k[c + 1] < _k[c]) c++;
                    if (_k[c] >= lk) break;
                    _k[i] = _k[c]; _v[i] = _v[c]; i = c;
                }
                if (_n > 0) { _k[i] = lk; _v[i] = lv; }
            }
        }
    }
}
