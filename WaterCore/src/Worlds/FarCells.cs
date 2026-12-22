// HOPELESS WORLDS SHARED SOURCE: compiled into BOTH Hopeless Hydro and Hopeless Water, and kept byte-identical in both trees
// (Hydro's src/worlds is the master; Water's build refuses to compile a copy that differs). Owner, 2026-10-21: Water gets every
// liquid kind Hydro has. Namespace HopelessWorlds; it logs through WLog, which each plugin points at its own log.
// THE FAR WATER'S CELLS (stage 3 step 3, 2026-10-21: moved here from Hydro's FarWater.cs and FarInland.cs, so Hopeless Water
// draws its own sea and lakes from orbit down with the same code; game-free, checked in Hydro's FarCheck and InlandCheck).
// 0.8.0: THE SEA FROM ORBIT. Owner, 2026-10-18: "the water could technicaly spawn when im orbiting the planet at a
// much lower resolution to allow screenshots from space and then increase in detail as i approach the area.
// resolution scaling at distance should allow for the surface to render and still be visible and then we increase
// to max detail in steps as the player comes closer".
//
// A planet-wide sea layer, game-free here (checked offline in test/FarCheck.cs), drawn by HydroSession:
//   - a quadtree on each of the six cube faces (the face convention Gaian is built in); only LEAVES draw, each a
//     G x G grid of flat cells at the sea radius. That is the chunked LOD Jakaria's mod uses (technique only, read
//     2026-10-03) and every terrain engine since Ulrich's chunked LOD (2002).
//   - a node splits while its cells would be too coarse SEEN FROM THE CAMERA: the chord sag of a cell over its
//     distance above Eps (about a pixel), or a cell's angular size above Detail. Each level down is one of the
//     "steps" -- from kilometre cells in orbit to MaxLevel's ~45 m cells under the player.
//   - only what can be seen is built: nodes wholly behind the horizon are dropped, and only cells the manifest's
//     ocean mask (dilated by one cell, so a coast is never short) calls ocean are drawn; terrain above the sea hides
//     the rest of the water through the depth buffer, which is what makes the coastline.
//   - a hard budget: if the cells exceed it, Detail is relaxed and the selection is made again. The engine draws at
//     most 32,768 billboards a frame for the whole game and drops the rest without a word (measured 2026-10-03).
//   - near the player the simulated water takes over: cells for which Skip(dir) is true are not drawn.
using System;
using System.Collections.Generic;
using VRageMath;

namespace HopelessWorlds
{
    internal sealed class FarSea
    {
        /// <summary>CHOSEN: a cell's chord sag over its distance may not exceed this (rad; ~1 pixel at 1080p, 60 deg).</summary>
        internal const double Eps = 0.001;
        /// <summary>CHOSEN: a cell may span at most this angle seen from the camera (rad, ~4.6 deg) before its node splits.</summary>
        internal const double DetailDefault = 0.08;
        /// <summary>CHOSEN: cells per leaf side.</summary>
        internal const int G = 8;
        /// <summary>CHOSEN: the finest level. A face spans pi/2; level 8 leaves hold cells of ~45 m on Gaian (R 60 km).</summary>
        internal const int MaxLevel = 8;
        internal const double MinEye = 2.0;      // m: the lowest eye the horizon is taken from (CHOSEN; the near water covers closer)
        /// <summary>CHOSEN: triangles the far sea may submit a frame (of the engine's 32,768 for everything).</summary>
        internal const int BudgetDefault = 6000;
        /// <summary>CHOSEN: sea this far (rad) past the geometric horizon is still built, so its edge does not pop
        /// between rebuilds (0.005 rad = 300 m on Gaian).</summary>
        internal const double HorizonMargin = 0.005;

        /// <summary>A cell (centre direction, side angle) can be seen: some of it is inside the horizon (+ the margin).
        /// Its farthest reach from its centre is its half-diagonal, ~0.75 x its side.</summary>
        internal static bool Visible(Vector3D foot, Vector3D centre, double sideAng, double horizon)
        {
            return Angle(foot, centre) - 0.75 * sideAng <= horizon + HorizonMargin;
        }

        public readonly double SeaR;
        readonly Func<Vector3D, Vector3D, Vector3D, Vector3D, bool> _any;     // is any of this cell ocean (a superset)

        public double Detail = DetailDefault;
        public int Budget = BudgetDefault;
        /// <summary>Cells whose centre direction makes this true are not drawn (the simulated water is there).</summary>
        public Func<Vector3D, bool> Skip;
        /// <summary>0.9.2 (lakes): cells whose centre direction and tag make this true are not drawn.</summary>
        public Func<Vector3D, int, bool> SkipTag;
        /// <summary>0.9.2 (lakes): the surface stands up to this far above SeaR, so it is seen this much (rad) past the
        /// horizon of a sphere of SeaR: acos(SeaR / (SeaR + rise)). 0 for the sea itself.</summary>
        public double HorizonExtra;
        /// <summary>0.9.2 (lakes): the surfaces lie between these radii (NaN: all at SeaR). A node's distance is then
        /// taken to the nearest radius in the range, so a lake 5 km above the sea is not judged 5 km away from a
        /// camera standing on its shore.</summary>
        public double RMin = double.NaN, RMax = double.NaN;
        /// <summary>0.9.2 (lakes): the radius of a tag's surface. A cell is then seen as far round as ITS surface can be
        /// (nodes still use HorizonExtra, the highest), not as far as the highest lake's.</summary>
        public Func<int, double> TagRadius;
        /// <summary>0.9.2 (lakes): when the budget is still not met after RelaxEpsAfter coarsenings, the sag limit is
        /// coarsened too (x2 a try). A lake of 240 km^2 seen from 300 m is sag-bound, not detail-bound, and the
        /// fallback (nearest cells only) leaves its far shore a hole.</summary>
        public bool RelaxEps;
        /// <summary>0.9.2: start from the last build's coarsening, less one (the game's layers; the checks build cold).</summary>
        public bool WarmStart;
        internal const int RelaxEpsAfter = 3;
        double _eps = Eps;
        readonly Func<Vector3D, Vector3D, Vector3D, Vector3D, int> _pick;
        double _bare;                                                       // the horizon over a sphere of SeaR   // 0.9.2: which body a cell belongs to (0: none)

        // Output of Build: two triangles per cell, as corner directions (unit, planet-local) and the cell's angle.
        public readonly List<Vector3D> Corners = new List<Vector3D>(4096);   // PUL-126: preallocate to avoid LOH resize churn
        public readonly List<double> CellAngle = new List<double>(1024);
        public readonly List<int> CellTag = new List<int>(1024);
        public int Leaves, Nodes, Culled, Empty, Cells, Relaxed;
        public double FinestCellM, CoarsestCellM, WorstSagOverDist;

        /// <summary>The real thing: the manifest's mask with its "any ocean in this box" pyramid.</summary>
        public FarSea(double seaR, OceanMask mask) { SeaR = seaR; _any = mask.Any; }

        /// <summary>0.9.2: bodies told apart (the lakes): pick returns the body in the cell, 0 for none. 'r' is the
        /// radius distances and sag are measured at.</summary>
        public FarSea(double r, Func<Vector3D, Vector3D, Vector3D, Vector3D, int> pick) { SeaR = r; _pick = pick; }

        /// <summary>A point test only (synthetic planets in the checks): a cell counts as ocean if any of 9 points of it
        /// (corners, edge middles, centre) is.</summary>
        public FarSea(double seaR, Func<Vector3D, bool> ocean)
        {
            SeaR = seaR;
            _any = (a, b, c, d) => ocean(a) || ocean(b) || ocean(c) || ocean(d) || ocean(Vector3D.Normalize(a + b + c + d))
                || ocean(Vector3D.Normalize(a + b)) || ocean(Vector3D.Normalize(b + c)) || ocean(Vector3D.Normalize(c + d)) || ocean(Vector3D.Normalize(d + a));
        }

        public int Triangles { get { return 2 * Cells; } }

        /// <summary>Unit direction of face point (s, t) in [-1, 1]^2 -- Gaian's cube convention (gaian/grid.py).</summary>
        internal static Vector3D Dir(int face, double s, double t)
        {
            Vector3D p;
            switch (face)
            {
                case 0: p = new Vector3D(-s, -t, -1); break;
                case 1: p = new Vector3D(s, -t, 1); break;
                case 2: p = new Vector3D(1, -t, -s); break;
                case 3: p = new Vector3D(-1, -t, s); break;
                case 4: p = new Vector3D(-s, 1, -t); break;
                default: p = new Vector3D(s, -1, -t); break;
            }
            return Vector3D.Normalize(p);
        }

        static double Angle(Vector3D a, Vector3D b) { return Math.Acos(Math.Max(-1.0, Math.Min(1.0, Vector3D.Dot(a, b)))); }

        /// <summary>Choose and build the cells for a camera at 'cam' (planet-local, metres from the centre).</summary>
        public void Build(Vector3D cam)
        {
            double detail = Detail; _eps = Eps;
            // 0.9.2: WARM START -- begin one coarsening short of where the last build ended (a rebuild is one camera
            // step from the last, so its answer is the same or a neighbour; from scratch a big lake took 4 selections,
            // 56 ms). It can still step back finer by one level a rebuild.
            int first = WarmStart ? Math.Max(0, Math.Min(7, Relaxed) - 1) : 0;
            for (int a0 = 0; a0 < first; a0++) { detail *= 1.5; if (RelaxEps && a0 + 1 > RelaxEpsAfter) _eps *= 2; }
            for (int attempt = first; attempt < 8; attempt++)
            {
                if (RelaxEps && attempt > RelaxEpsAfter && attempt > first) _eps *= 2;
                Select(cam, detail);
                if (Triangles <= Budget) { Relaxed = attempt; return; }
                detail *= 1.5;                                   // coarser everywhere, and try again
            }
            // Still over: keep the nearest cells only, never more than the budget.
            Relaxed = 8;
            int keep = Budget / 2;
            if (Cells > keep)
            {
                var order = new List<int>(Cells); for (int i = 0; i < Cells; i++) order.Add(i);
                var d = new double[Cells];
                for (int i = 0; i < Cells; i++) d[i] = (Centre(i) * SeaR - cam).LengthSquared();
                order.Sort((x, y) => d[x].CompareTo(d[y]));
                var c2 = new List<Vector3D>(4 * keep); var a2 = new List<double>(keep); var t2 = new List<int>(keep);
                for (int k = 0; k < keep; k++) { int i = order[k]; for (int q = 0; q < 4; q++) c2.Add(Corners[4 * i + q]); a2.Add(CellAngle[i]); t2.Add(CellTag[i]); }
                Corners.Clear(); Corners.AddRange(c2); CellAngle.Clear(); CellAngle.AddRange(a2); CellTag.Clear(); CellTag.AddRange(t2); Cells = keep;
            }
        }

        internal Vector3D Centre(int cell)
        {
            return Vector3D.Normalize(Corners[4 * cell] + Corners[4 * cell + 1] + Corners[4 * cell + 2] + Corners[4 * cell + 3]);
        }

        void Select(Vector3D cam, double detail)
        {
            Corners.Clear(); CellAngle.Clear(); CellTag.Clear();
            Leaves = Nodes = Culled = Empty = Cells = 0; FinestCellM = double.MaxValue; CoarsestCellM = 0; WorstSagOverDist = 0;
            double camR = cam.Length();
            // The horizon: a point of the sea is visible if its angle from the camera's foot is under this.
            // 0.8.3: a camera at or below the sea (swimming, or on land under sea level) still has a horizon -- the
            // one from MinEye over the sea. Before, it had none: the whole planet's ocean was a candidate, the build
            // relaxed 8 times and fell back to sorting (99 ms in the 0.8.2 log, every 2 m moved).
            double eyeR = Math.Max(camR, SeaR + MinEye);
            _bare = Math.Acos(SeaR / eyeR);
            double horizon = _bare + HorizonExtra;
            Vector3D foot = camR > 1 ? cam / camR : Vector3D.Up;
            for (int f = 0; f < 6; f++) Visit(f, 0, -1, -1, 2, cam, foot, horizon, camR, detail);
        }

        void Visit(int f, int level, double s0, double t0, double size, Vector3D cam, Vector3D foot, double horizon, double camR, double detail)
        {
            Nodes++;
            Vector3D c00 = Dir(f, s0, t0), c11 = Dir(f, s0 + size, t0 + size), c10 = Dir(f, s0 + size, t0), c01 = Dir(f, s0, t0 + size);
            Vector3D mid = Dir(f, s0 + size / 2, t0 + size / 2);
            double rad = Math.Max(Math.Max(Angle(mid, c00), Angle(mid, c11)), Math.Max(Angle(mid, c10), Angle(mid, c01)));   // bounding cap
            // Behind the horizon: every point of the node is further round than the horizon (a small margin: the
            // terrain stands above the sea, and the sea's own edge should not pop).
            if (Angle(foot, mid) - rad > horizon + HorizonMargin) { Culled++; return; }
            if (_pick != null && _pick(c00, c10, c11, c01) == 0) { Empty++; return; }   // 0.9.2: no lake anywhere in the node
            double nodeAng = Math.Max(Angle(c00, c10), Angle(c00, c01));
            double cellAng = nodeAng / G;
            double rr = double.IsNaN(RMin) ? SeaR : Math.Max(RMin, Math.Min(RMax, Vector3D.Dot(cam, mid)));
            double dist = Math.Max(1.0, (mid * rr - cam).Length() - rad * rr);
            double sag = SeaR * (1 - Math.Cos(cellAng / 2));
            bool coarse = sag / dist > _eps || cellAng * SeaR / dist > detail;
            if (coarse && level < MaxLevel)
            {
                double h = size / 2;
                Visit(f, level + 1, s0, t0, h, cam, foot, horizon, camR, detail);
                Visit(f, level + 1, s0 + h, t0, h, cam, foot, horizon, camR, detail);
                Visit(f, level + 1, s0, t0 + h, h, cam, foot, horizon, camR, detail);
                Visit(f, level + 1, s0 + h, t0 + h, h, cam, foot, horizon, camR, detail);
                return;
            }
            Leaves++;
            double cs = size / G;
            for (int j = 0; j < G; j++)
                for (int i = 0; i < G; i++)
                {
                    double s = s0 + i * cs, t = t0 + j * cs;
                    Vector3D a = Dir(f, s, t), b = Dir(f, s + cs, t), c = Dir(f, s + cs, t + cs), d = Dir(f, s, t + cs);
                    Vector3D cc = Vector3D.Normalize(a + b + c + d);     // the same centre Centre(i) gives, everywhere
                    int tag = 1;
                    if (_pick != null) { tag = _pick(a, b, c, d); if (tag == 0) continue; }   // 0.9.2: the lakes
                    else if (!_any(a, b, c, d)) continue;              // 0.8.1: ANY ocean in the cell, not its centre (coast holes from orbit)
                    if (Skip != null && Skip(cc)) continue;
                    if (SkipTag != null && SkipTag(cc, tag)) continue;
                    double ang = Math.Max(Angle(a, b), Angle(a, d));
                    double hz = TagRadius == null ? horizon : _bare + Math.Acos(SeaR / Math.Max(SeaR, TagRadius(tag)));
                    if (!Visible(foot, cc, ang, hz)) continue;   // wholly round the edge
                    Corners.Add(a); Corners.Add(b); Corners.Add(c); Corners.Add(d);
                    CellAngle.Add(ang); CellTag.Add(tag);
                    Cells++;
                    double m = ang * SeaR;
                    if (m < FinestCellM) FinestCellM = m;
                    if (m > CoarsestCellM) CoarsestCellM = m;
                    double dc = Math.Max(1.0, (cc * SeaR - cam).Length());
                    double so = SeaR * (1 - Math.Cos(ang / 2)) / dc;
                    if (so > WorstSagOverDist) WorstSagOverDist = so;
                }
        }

        public string Describe()
        {
            return Cells + " cells (" + Triangles + " triangles of a " + Budget + " budget" + (Relaxed > 0 ? ", detail relaxed " + Relaxed + "x" : "") + ") in " + Leaves + " leaves, "
                 + Culled + " nodes behind the horizon; cells " + (Cells > 0 ? FinestCellM.ToString("0") + " to " + CoarsestCellM.ToString("0") + " m" : "none");
        }
    }

    /// <summary>The manifest's ocean mask grown by one cell each way (a coast is never drawn short: water under land
    /// is hidden by the ground, water missing is a hole), with an OR pyramid over it so "is there ocean anywhere in
    /// this box" costs a few texels at any size (0.8.1: big cells from orbit were tested at their centre only, and
    /// the coasts of kilometre cells were holes -- FarCheck F9).</summary>
    internal sealed class OceanMask
    {
        readonly List<bool[]> _lv = new List<bool[]>(); readonly List<int> _w = new List<int>(), _h = new List<int>();

        public OceanMask(Manifest m)
        {
            int W = m.MaskW, H = m.MaskH;
            if (m.Mask == null || W <= 0 || H <= 0) { W = 2; H = 1; _lv.Add(new bool[2]); _w.Add(W); _h.Add(H); return; }
            var src = new bool[W * H];
            for (long bit = 0; bit < (long)W * H; bit++) src[bit] = (m.Mask[bit >> 3] >> (int)(bit & 7) & 1) != 0;
            var dil = new bool[W * H];
            for (int j = 0; j < H; j++)
                for (int i = 0; i < W; i++)
                {
                    bool o = false;
                    for (int dj = -1; dj <= 1 && !o; dj++)
                    {
                        int jj = j + dj; if (jj < 0 || jj >= H) continue;
                        for (int di = -1; di <= 1 && !o; di++) { int ii = (i + di + W) % W; o = src[jj * W + ii]; }
                    }
                    dil[j * W + i] = o;
                }
            _lv.Add(dil); _w.Add(W); _h.Add(H);
            while (W >= 4 && H >= 2)
            {
                int w2 = W / 2, h2 = H / 2; var prev = _lv[_lv.Count - 1]; var nx = new bool[w2 * h2];
                for (int j = 0; j < h2; j++)
                    for (int i = 0; i < w2; i++)
                        nx[j * w2 + i] = prev[(2 * j) * W + 2 * i] || prev[(2 * j) * W + 2 * i + 1] || prev[(2 * j + 1) * W + 2 * i] || prev[(2 * j + 1) * W + 2 * i + 1];
                _lv.Add(nx); _w.Add(w2); _h.Add(h2); W = w2; H = h2;
            }
        }

        static void LatLon(Vector3D d, out double lat, out double lon) { lat = Math.Asin(Math.Max(-1, Math.Min(1, d.Y))); lon = Math.Atan2(d.X, -d.Z); }

        bool Texel(int k, int i, int j)
        {
            int W = _w[k], H = _h[k];
            if (j < 0) j = 0; if (j >= H) j = H - 1;
            i %= W; if (i < 0) i += W;
            return _lv[k][j * W + i];
        }

        /// <summary>The grown mask at a direction (level 0).</summary>
        public bool At(Vector3D d)
        {
            double lat, lon; LatLon(d, out lat, out lon);
            int W = _w[0], H = _h[0];
            int j = (int)((0.5 - lat / Math.PI) * H), i = (int)((lon + Math.PI) / (2 * Math.PI) * W);
            return Texel(0, Math.Max(0, Math.Min(W - 1, i)), j);
        }

        /// <summary>Is there ocean anywhere in the cell with these corners (a superset: never misses ocean).</summary>
        public bool Any(Vector3D a, Vector3D b, Vector3D c, Vector3D d)
        {
            int k, j0, j1, i0, i1; bool fullLon;
            LatLonBox.Cover(a, b, c, d, _w, _h, out k, out j0, out j1, out i0, out i1, out fullLon);
            for (int j = j0; j <= j1; j++) for (int i = i0; i <= i1; i++) if (Texel(k, i, j)) return true;
            return false;
        }
    }

    /// <summary>0.9.2: the box a cell covers on a lat/lon pyramid (OceanMask.Any's arithmetic since 0.8.1, shared with
    /// the lakes' mask): the level whose texels are about the box's size, and the texel range there. A cell around a
    /// pole or wider than half the planet covers every longitude (i0 = 0, i1 = W - 1 of that level).</summary>
    internal static class LatLonBox
    {
        internal static void LatLon(Vector3D d, out double lat, out double lon) { lat = Math.Asin(Math.Max(-1, Math.Min(1, d.Y))); lon = Math.Atan2(d.X, -d.Z); }

        internal static void Cover(Vector3D a, Vector3D b, Vector3D c, Vector3D d, List<int> w, List<int> h,
                                   out int k, out int j0, out int j1, out int i0, out int i1, out bool fullLon)
        {
            Vector3D cc = Vector3D.Normalize(a + b + c + d);
            double clat, clon; LatLon(cc, out clat, out clon);
            double size = Math.Max(Math.Acos(Math.Max(-1, Math.Min(1, Vector3D.Dot(a, c)))), Math.Acos(Math.Max(-1, Math.Min(1, Vector3D.Dot(b, d)))));
            double latMin = clat, latMax = clat, lonMin = 0, lonMax = 0;
            var pts = new[] { a, b, c, d, Vector3D.Normalize(a + b), Vector3D.Normalize(b + c), Vector3D.Normalize(c + d), Vector3D.Normalize(d + a) };
            foreach (var p in pts)
            {
                double la, lo; LatLon(p, out la, out lo);
                double dl = lo - clon; while (dl > Math.PI) dl -= 2 * Math.PI; while (dl < -Math.PI) dl += 2 * Math.PI;
                latMin = Math.Min(latMin, la); latMax = Math.Max(latMax, la); lonMin = Math.Min(lonMin, dl); lonMax = Math.Max(lonMax, dl);
            }
            double margin = 0.1 * size;                                  // a great circle bulges past its ends
            latMin -= margin; latMax += margin;
            fullLon = latMax > 1.55 || latMin < -1.55 || lonMax - lonMin > Math.PI;
            double coslat = Math.Max(0.05, Math.Cos(Math.Max(Math.Abs(latMin), Math.Abs(latMax))));
            lonMin -= margin / coslat; lonMax += margin / coslat;
            // the level whose texels are about the box's size: it covers the box in at most 3 x 3 of them
            k = 0;
            while (k + 1 < w.Count)
            {
                double dLat = Math.PI / h[k], dLon = 2 * Math.PI / w[k];
                if ((latMax - latMin) <= 2 * dLat && (fullLon || (lonMax - lonMin) <= 2 * dLon)) break;
                k++;
            }
            int Wk = w[k], Hk = h[k];
            j0 = (int)Math.Floor((0.5 - latMax / Math.PI) * Hk); j1 = (int)Math.Floor((0.5 - latMin / Math.PI) * Hk);
            if (fullLon) { i0 = 0; i1 = Wk - 1; return; }
            i0 = (int)Math.Floor((clon + lonMin + Math.PI) / (2 * Math.PI) * Wk); i1 = (int)Math.Floor((clon + lonMax + Math.PI) / (2 * Math.PI) * Wk);
        }
    }

    /// <summary>The lakes' outlines: lake index + 1 per lat/lon cell, grown one cell, with a "lowest lake in this box"
    /// pyramid.</summary>
    internal sealed class LakeMask
    {
        readonly List<ushort[]> _lv = new List<ushort[]>(); readonly List<int> _w = new List<int>(), _h = new List<int>();
        ushort[] _own; int _ownW, _ownH;                // 0.11.1: the outlines as baked (before growing)
        readonly double[] _level;                       // by id (index + 1); [0] unused
        public readonly int Named;                      // cells naming a lake before growing

        public LakeMask(Manifest m) : this(m, null) { }

        /// <summary>Stage 3: only the lakes keep(index) holds (Hydro's or Hopeless Water's, by the manifest's owners); the rest
        /// are as if not on the mask (null: every lake).</summary>
        public LakeMask(Manifest m, Func<int, bool> keep)
        {
            int nl = m.Lakes != null ? m.Lakes.Length : 0;
            _level = new double[nl + 1];
            for (int i = 0; i < nl; i++) _level[i + 1] = m.Lakes[i].Level;
            int W = m.LakeW, H = m.LakeH;
            if (m.LakeIds == null || W <= 0 || H <= 0) { _lv.Add(new ushort[2]); _w.Add(2); _h.Add(1); return; }
            var src = m.LakeIds;
            if (keep != null)
            {
                var f = new ushort[src.Length];
                for (int q = 0; q < src.Length; q++) { int id = src[q]; f[q] = id > 0 && keep(id - 1) ? (ushort)id : (ushort)0; }
                src = f;
            }
            _own = src; _ownW = W; _ownH = H;
            var dil = new ushort[W * H];
            for (int j = 0; j < H; j++)
                for (int i = 0; i < W; i++)
                {
                    ushort own = src[j * W + i];
                    if (own != 0) { dil[j * W + i] = own; Named++; continue; }
                    ushort best = 0;
                    for (int dj = -1; dj <= 1; dj++)
                    {
                        int jj = j + dj; if (jj < 0 || jj >= H) continue;
                        for (int di = -1; di <= 1; di++) { int ii = (i + di + W) % W; best = Lower(best, src[jj * W + ii]); }
                    }
                    dil[j * W + i] = best;
                }
            _lv.Add(dil); _w.Add(W); _h.Add(H);
            while (W >= 4 && H >= 2)
            {
                int w2 = W / 2, h2 = H / 2; var prev = _lv[_lv.Count - 1]; var nx = new ushort[w2 * h2];
                for (int j = 0; j < h2; j++)
                    for (int i = 0; i < w2; i++)
                        nx[j * w2 + i] = Lower(Lower(prev[(2 * j) * W + 2 * i], prev[(2 * j) * W + 2 * i + 1]), Lower(prev[(2 * j + 1) * W + 2 * i], prev[(2 * j + 1) * W + 2 * i + 1]));
                _lv.Add(nx); _w.Add(w2); _h.Add(h2); W = w2; H = h2;
            }
        }

        /// <summary>Of two ids (0: none), the lake with the lower level.</summary>
        ushort Lower(ushort a, ushort b)
        {
            if (a == 0) return b; if (b == 0) return a;
            return _level[b] < _level[a] ? b : a;
        }

        public double Level(int id) { return id > 0 && id < _level.Length ? _level[id] : double.NaN; }

        ushort Texel(int k, int i, int j)
        {
            int W = _w[k], H = _h[k];
            if (j < 0) j = 0; if (j >= H) j = H - 1;
            i %= W; if (i < 0) i += W;
            return _lv[k][j * W + i];
        }

        /// <summary>0.11.1: the lake the bake's own outline puts at a direction (not grown), 0 none.</summary>
        public int OwnAt(Vector3D d)
        {
            if (_own == null) return 0;
            double lat, lon; LatLonBox.LatLon(d, out lat, out lon);
            int j = (int)((0.5 - lat / Math.PI) * _ownH), i = (int)((lon + Math.PI) / (2 * Math.PI) * _ownW);
            j = Math.Max(0, Math.Min(_ownH - 1, j)); i = Math.Max(0, Math.Min(_ownW - 1, i));
            return _own[j * _ownW + i];
        }

        /// <summary>The grown mask at a direction (level 0): lake id, 0 none.</summary>
        public int At(Vector3D d)
        {
            double lat, lon; LatLonBox.LatLon(d, out lat, out lon);
            int W = _w[0], H = _h[0];
            int j = (int)((0.5 - lat / Math.PI) * H), i = (int)((lon + Math.PI) / (2 * Math.PI) * W);
            return Texel(0, Math.Max(0, Math.Min(W - 1, i)), j);
        }

        /// <summary>The lowest lake anywhere in the cell with these corners (a superset: never misses a lake), 0 none.</summary>
        public int Pick(Vector3D a, Vector3D b, Vector3D c, Vector3D d)
        {
            int k, j0, j1, i0, i1; bool fullLon;
            LatLonBox.Cover(a, b, c, d, _w, _h, out k, out j0, out j1, out i0, out i1, out fullLon);
            ushort best = 0;
            for (int j = j0; j <= j1; j++) for (int i = i0; i <= i1; i++) best = Lower(best, Texel(k, i, j));
            return best;
        }
    }

    /// <summary>0.11.1 NO HANGING LAKES. Owner's video, 2026-10-19: grey sheets of water standing in the air over
    /// mountain slopes. A far lake cell is drawn flat at its lake's level; where the cell (one mask texel grown, or a
    /// coarse cell holding a lake somewhere in it) reaches over ground LOWER than that level outside the lake's own
    /// outline, nothing holds the water there: it hung. Now a cell is drawn only where it does not hang: sampled at its
    /// centre and four points near its corners (the planet's own ground), it is drawn whole if no sample hangs, else
    /// split in four (up to MaxSplit times) and each part judged again; a part still hanging at the finest split is left
    /// out. Ground above the level hides the water by itself, as before.</summary>
    internal static class LakeClip
    {
        internal const int MaxSplit = 3;              // a cell may be cut into up to 64 parts, CHOSEN
        internal const double HangM = 0.5;            // ground this far under the level outside the outline: hanging, CHOSEN
        internal const double Inset = 0.8;            // corner samples this far from the centre toward each corner

        /// <summary>Adds to quads (4 directions each) the parts of cell a-b-c-d (unit directions) at level radius r of
        /// lake 'tag' that do not hang. ground(d): the ground's radius under direction d (NaN: unknown, not judged);
        /// own(d): the lake the bake's outline puts there. Returns how many parts were left out.</summary>
        internal static int Emit(Vector3D a, Vector3D b, Vector3D c, Vector3D d, double r, int tag, Func<Vector3D, double> ground, Func<Vector3D, int> own, List<Vector3D> quads, int depth = 0)
        {
            Vector3D m = Vector3D.Normalize(a + b + c + d);
            bool mh = Hangs(m, r, tag, ground, own);
            bool any = mh;
            if (!any) any = Hangs(Vector3D.Normalize(m + (a - m) * Inset), r, tag, ground, own);
            if (!any) any = Hangs(Vector3D.Normalize(m + (b - m) * Inset), r, tag, ground, own);
            if (!any) any = Hangs(Vector3D.Normalize(m + (c - m) * Inset), r, tag, ground, own);
            if (!any) any = Hangs(Vector3D.Normalize(m + (d - m) * Inset), r, tag, ground, own);
            if (!any) { quads.Add(a); quads.Add(b); quads.Add(c); quads.Add(d); return 0; }
            if (depth >= MaxSplit)
            {
                if (mh) return 1;
                quads.Add(a); quads.Add(b); quads.Add(c); quads.Add(d); return 0;
            }
            Vector3D ab = Vector3D.Normalize(a + b), bc = Vector3D.Normalize(b + c), cd = Vector3D.Normalize(c + d), da = Vector3D.Normalize(d + a);
            return Emit(a, ab, m, da, r, tag, ground, own, quads, depth + 1) + Emit(ab, b, bc, m, r, tag, ground, own, quads, depth + 1)
                 + Emit(m, bc, c, cd, r, tag, ground, own, quads, depth + 1) + Emit(da, m, cd, d, r, tag, ground, own, quads, depth + 1);
        }

        static bool Hangs(Vector3D d, double r, int tag, Func<Vector3D, double> ground, Func<Vector3D, int> own)
        {
            if (own(d) == tag) return false;
            double g = ground(d);
            return !double.IsNaN(g) && g < r - HangM;
        }
    }
}
