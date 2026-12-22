// 2026-10-26 STAGE B PART 2 OF THE HYBRID SHORE: OWNERSHIP BY DEPTH. Game-free (test/SurfCheck S16).
//
// Owner (2026-10-25, the hybrid design): "use hopeless hydro for the shoreline and in areas which have water shallow enough ... and
// blend it into hopeless water based on depth", then (2026-10-26) "Stage B part 2".
//
// Before this, on a body Hopeless Water draws (manifest owner 1, Partner.Near), Hydro left Water every triangle whose corners were all
// Water's, so the seam was the one-cell shore strip and the surf (Surf.cs) showed only there. Now:
//   - The region is cut in BLOCKS of 32 x 32 columns (Block = the coarsest stride, 1 << (NearLod.Levels - 1)). Every level's cells
//     are aligned to their stride, so every quad Hydro draws, at every level, lies in exactly one block: who owns a block is the same
//     answer whatever the camera's level of detail.
//   - A block is HYDRO'S when (a) a column of Water's body that Hydro holds wet, shallower than OwnDepth (NearLod.SeaFull, 6 m), is in
//     it or within one column of it; (b) it has at least one wet column of Water's body; (c) it has no hole -- no column whose ground
//     was not read, and no dry column below that body's water there (Hydro would draw nothing where Water drew water).
//   - Rule (a)'s one-column reach means the columns on each side of an owned / not-owned boundary are all 6 m deep or more, so the
//     mesh corners there (each the mean of the four columns round it) have SeaWeight 1: Hydro's surface on its side is Water's sea
//     exactly (stage B), and the two plugins' surfaces meet with no step.
//   - Hydro draws every quad of an owned block (and swims it); Hopeless Water discards its own water there (the mask, published as
//     "HopelessHydro.Own/1", read by Water's GPU shader per block) and its swimmer steps aside there. Everywhere else, as before.
//   - Only while stage B is live (Water's sea laid on this region's corners last frame): without it Hydro's deep corners would not be
//     Water's surface, and the block edges would show a step. Off then: nothing is owned (the old split).
//   - A block a triangle was dropped from by the budget (NearLod.List) is not claimed that frame: Water draws it.
using System;

namespace HopelessHydro
{
    internal sealed class ShoreOwnMask
    {
        public int N, NB, Version;
        public double Dx;
        public byte[] Own;                       // NB x NB, 1: Hydro draws and swims this block
        public int Owned, Shallow, Holed, Dropped;
        public double Ms;
        /// <summary>Does Hydro own the block holding column (i, j)?</summary>
        public bool Column(int i, int j)
        {
            if (Own == null || i < 0 || j < 0 || i >= N || j >= N) return false;
            return Own[i / ShoreOwn.Block + NB * (j / ShoreOwn.Block)] != 0;
        }
    }

    internal static class ShoreOwn
    {
        internal const int Block = 1 << (NearLod.Levels - 1);    // 32: the coarsest stride (every quad lies in one block)
        internal const double OwnDepth = NearLod.SeaFull;        // 6 m: past it Water's sea alone (stage B)
        internal const double HoleTol = 0.1;                     // m: a dry column this far under the body's water is a hole (CHOSEN)
        internal static bool On = false;                         // 2026-10-26 the split: off (Hydro has rivers only; no body of Water's is Hydro's to draw). /hydro own on: diagnosis

        static int _version;

        /// <summary>The mask for a basin. owner: the region's per-column owner (1: Water's body), null: none. waterDraws: Water draws
        /// this planet's bodies (Partner.Draws). seaLive: stage B laid Water's sea on this region's corners. dropped: per block, 1
        /// where the budget dropped a triangle (or null). drawMin: the depth a column is drawn from (SurfaceMesh.DrawMin).</summary>
        internal static ShoreOwnMask Build(Basin b, byte[] owner, bool waterDraws, bool seaLive, byte[] dropped, double drawMin)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            int n = b.N, nb = (n + Block - 1) / Block;
            var m = new ShoreOwnMask { N = n, NB = nb, Dx = b.Dx, Own = new byte[nb * nb] };
            if (On && waterDraws && seaLive && owner != null && owner.Length == n * n)
            {
                var near = new bool[nb * nb]; var anyWet = new bool[nb * nb]; var smax = new double[nb * nb]; var hole = new bool[nb * nb];
                for (int q = 0; q < smax.Length; q++) smax[q] = double.NegativeInfinity;
                long minTicks = (long)Math.Ceiling(drawMin / Basin.Tick);
                // pass 1: shallow columns mark their block and the blocks within one column; the body's highest water per block
                for (int j = 0; j < n; j++)
                {
                    int bj = j / Block;
                    for (int i = 0; i < n; i++)
                    {
                        int c = i + n * j;
                        if (owner[c] != 1 || !b.Known[c] || b.D[c] < minTicks) continue;
                        int k = i / Block + nb * bj;
                        anyWet[k] = true;
                        double s = b.Bed[c] + b.D[c] * Basin.Tick;
                        if (s > smax[k]) smax[k] = s;
                        if (b.D[c] * Basin.Tick >= OwnDepth) continue;
                        m.Shallow++;
                        int i0 = Math.Max(0, i - 1) / Block, i1 = Math.Min(n - 1, i + 1) / Block, j0 = Math.Max(0, j - 1) / Block, j1 = Math.Min(n - 1, j + 1) / Block;
                        for (int y = j0; y <= j1; y++) for (int x = i0; x <= i1; x++) near[x + nb * y] = true;
                    }
                }
                // pass 2: holes in the blocks that would be owned
                for (int j = 0; j < n; j++)
                {
                    int bj = j / Block;
                    for (int i = 0; i < n; i++)
                    {
                        int k = i / Block + nb * bj;
                        if (!near[k] || !anyWet[k] || hole[k]) continue;
                        int c = i + n * j;
                        if (!b.Known[c]) { hole[k] = true; continue; }
                        if (b.D[c] < minTicks && b.Bed[c] < smax[k] - HoleTol) hole[k] = true;
                    }
                }
                for (int k = 0; k < nb * nb; k++)
                {
                    if (!near[k] || !anyWet[k]) continue;
                    if (hole[k]) { m.Holed++; continue; }
                    if (dropped != null && k < dropped.Length && dropped[k] != 0) { m.Dropped++; continue; }
                    m.Own[k] = 1; m.Owned++;
                }
            }
            m.Version = System.Threading.Interlocked.Increment(ref _version);
            m.Ms = sw.Elapsed.TotalMilliseconds;
            return m;
        }

        /// <summary>Is the quad whose low corner is region corner (x0, y0) in a block Hydro owns? (Every quad of a level of stride
        /// s &lt;= Block starts at a multiple of s and ends within the same block.)</summary>
        internal static bool Quad(ShoreOwnMask m, int x0, int y0)
        {
            if (m == null || m.Own == null || x0 < 0 || y0 < 0 || x0 >= m.N || y0 >= m.N) return false;
            return m.Own[x0 / Block + m.NB * (y0 / Block)] != 0;
        }

        /// <summary>The quad of a triangle of mesh 'mesh' (corner indices a, b, c of one cell): its low corner in region columns.</summary>
        internal static void QuadOf(SurfaceMesh mesh, int a, int b, int c, out int x0, out int y0)
        {
            int M = mesh.M, s = mesh.Stride;
            int ci = Math.Min(a % M, Math.Min(b % M, c % M)), cj = Math.Min(a / M, Math.Min(b / M, c / M));
            x0 = ci * s; y0 = cj * s;
        }

        /// <summary>Two masks claim the same blocks.</summary>
        internal static bool Same(ShoreOwnMask a, ShoreOwnMask b)
        {
            if (a == null || b == null || a.N != b.N || a.NB != b.NB) return false;
            for (int k = 0; k < a.Own.Length; k++) if (a.Own[k] != b.Own[k]) return false;
            return true;
        }

        internal static string Describe(ShoreOwnMask m)
        {
            if (!On) return "ownership by depth: OFF (/hydro own on)";
            if (m == null) return "ownership by depth: not built yet";
            return "ownership by depth: " + m.Owned + " of " + (m.NB * m.NB) + " blocks of " + Block + " columns are Hydro's (" + m.Shallow + " shallow columns of Water's body"
                + (m.Holed > 0 ? ", " + m.Holed + " blocks left to Water for holes" : "") + (m.Dropped > 0 ? ", " + m.Dropped + " for the budget" : "") + "), built in " + m.Ms.ToString("0.0") + " ms";
        }
    }
}
