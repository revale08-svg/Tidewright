// RingFarSea.cs (2026-11-10): WHICH TILES OF A RINGWORLD'S WATER TO DRAW, from the camera (game-free: VRageMath only; checked offline by
// Hopeless Ring's test/RingFarCheck.cs). The Overlord: "Fix all the water problems next" -> "Teach Waters rings" (stage 2: the ring's water
// drawn). The ring hands over its plan (Hopeless Ring's RingWaterBridge: "HopelessWorlds.RingPlan/1", "HopelessWorlds.RingFrame/1").
//
// THE SAME CHUNKED LOD AS THE FAR SEA (FarWater.cs, after Ulrich 2002), on the ring's band instead of a cube sphere: a quadtree over the
// plan's cells (roots of 256 x 256 cells round the ring; the band is 160 cells across). A node:
//   - holds no sea: nothing;
//   - holds ground under sea level that is NOT the sea's (a dry basin or a lake under 0 m, not next to the sea): split while the node is
//     bigger than MIXSPLIT x its distance (or a cell); where it stops, drawn only if such ground is under a fifth of its sea (measured
//     2026-11-10: 75,000 such cells on the ring -- splitting all of them to the cell drew 28,000 quads from anywhere);
//   - else, while its size is over SPLIT x its distance from the camera: split; else drawn whole at sea level. Land above sea level in it
//     hides the water through the depth buffer (that is what makes the coast, as on the planets).
//   - a single cell: drawn if it is sea.
// LAKES: each lake is cut once into rectangles of its own cells (rows of the lake merged downward where they match), each drawn at the lake's
// one level -- exact: no water outside a lake. Measured 2026-11-10: drawn cell by cell near the camera only they ended 15 km out; in a
// quadtree, far nodes held several lakes of different levels and 65-83 % of the lake water was left out. A rectangle is drawn when it is
// bigger than LAKE_SEEN x its distance; over LakeBudget, the biggest as seen are kept.
// RIVERS (2026-11-10, plan members 9 and 10: Q and Down): a ribbon along each river cell's segment to the cell it drains to -- the same
// straight segments Hopeless Ring cuts its channels along -- at the plan's water level at each end (the sea's 0 at a mouth), the channel's
// bankfull width W = 7.2 Q^0.5 (Moody & Troutman 2002, as the ring). The far rivers' pixel rule (FarRivers: under MinPx of a pixel not
// drawn, under a pixel drawn a pixel wide); the biggest as seen first, RiverBudget ribbons. The current for the look: Manning's normal
// depth and speed (FarRivers.NormalDepth, n 0.035) from the segment's fall.
// CURVATURE: the band curves round the axis (R 1,000 km): a tile is drawn as strips along the ring no longer than sqrt(SAG x 8 R x dist),
// so a chord never sits more than SAG x dist inside the true surface (0.05 %: a coast cannot move much).
// BUDGET: at most Budget quads; over it, SPLIT is raised by half and the selection made again (Relaxed counts it).
using System;
using System.Collections.Generic;
using VRageMath;

namespace HopelessWorlds
{
    internal sealed class RingFarSea
    {
        internal const double SPLIT = 0.12, MIXSPLIT = 0.03, SAG = 0.0005, LAKE_SEEN = 0.002;
        readonly List<int> _rect = new List<int>();   // lake rectangles: u0, u1, v0, v1 (cells, end exclusive), the lake's first cell (for its level)
        internal int LakeRects { get { return _rect.Count / 5; } }
        internal int Budget = 3000, LakeBudget = 1500, RiverBudget = 1000;
        readonly float[] Q, IceH; readonly int[] Down;
        internal readonly List<float> IceOf = new List<float>();   // the floating ice over each quad (its middle cell's; 0 open)
        readonly List<int> _riv = new List<int>();   // the river cells (each a segment to Down)
        internal readonly List<Vector3> Flow = new List<Vector3>();
        internal int RiverQuads, RiverOver;   // quads: 9,000 triangles in all, the far sea's own pool (FarWaterLayer.WaterPool)
        readonly int NU, NV, Levels; readonly double CellU, CellV, R, HalfW; readonly float[] H, Fill; readonly byte[] Kind;
        readonly byte[][] _flags;            // per level: bit 1 any sea, bit 2 any ground under 0 that is not the sea's, bit 4 all sea
        readonly int[][] _seaN, _lowN;       // per level: how many sea cells, how many of those other low cells
        readonly float[][] _lkMin, _lkMax, _dryMin;   // per level: the lowest and highest lake level in it (NaN none), the lowest ground that is not lake
        int[][] _lkN, _lkLow;                // per level: lake cells, and other cells whose ground is under the node's lake level
        readonly int[] _lw;                  // per level: nodes along the ring
        Vector3D _c, _ax, _a0, _a1;
        // the result: quads (4 corners each), the water's depth under each (for the look), its cell size, its up
        internal readonly List<Vector3D> Corners = new List<Vector3D>();
        internal readonly List<float> Depth = new List<float>();
        internal readonly List<double> CellM = new List<double>();
        internal readonly List<Vector3> Up = new List<Vector3>();
        internal readonly List<byte> KindOf = new List<byte>();
        internal int Quads { get { return Depth.Count; } }
        internal int SeaQuads, SeaNodes, LakeQuads, LakeDrawn, Nodes, Relaxed, LowSkipped, LakeOver; internal double LastSplit;

        internal RingFarSea(object[] plan)
        {
            // (2026-11-10) measured: a lake's outlet runs down out of it, so nearly every node over a lake held ground under its level --
            // 1,300 far lake nodes left out. Now such ground may be up to a fifth of the node's lake, as the sea's low ground.
            if (plan.Length > 10) { Q = (float[])plan[9]; Down = (int[])plan[10]; }
            if (plan.Length > 11) IceH = (float[])plan[11];
            NU = (int)plan[0]; NV = (int)plan[1]; CellU = (double)plan[2]; CellV = (double)plan[3]; H = (float[])plan[4]; Kind = (byte[])plan[5]; Fill = (float[])plan[6]; R = (double)plan[7]; HalfW = (double)plan[8];
            Levels = 9;                                                   // 2^8 = 256 cells a root
            _flags = new byte[Levels][]; _lw = new int[Levels]; _seaN = new int[Levels][]; _lowN = new int[Levels][];
            for (int L = 0; L < Levels; L++) { int s = 1 << L; _lw[L] = (NU + s - 1) / s; int n = _lw[L] * ((NV + s - 1) / s); _flags[L] = new byte[n]; _seaN[L] = new int[n]; _lowN[L] = new int[n]; }
            for (int v = 0; v < NV; v++) for (int u = 0; u < NU; u++)
            {
                int c = v * NU + u; byte f = 0;
                if (SeaCell(u, v)) f = 1 | 4; else if (H[c] < 0) f = 2;
                _flags[0][v * _lw[0] + u] = f; _seaN[0][v * _lw[0] + u] = (f & 1); _lowN[0][v * _lw[0] + u] = (f & 2) >> 1;
            }
            _lkMin = new float[Levels][]; _lkMax = new float[Levels][]; _dryMin = new float[Levels][];
            for (int L = 0; L < Levels; L++) { int n = _flags[L].Length; _lkMin[L] = new float[n]; _lkMax[L] = new float[n]; _dryMin[L] = new float[n]; for (int k = 0; k < n; k++) { _lkMin[L][k] = float.NaN; _lkMax[L][k] = float.NaN; _dryMin[L][k] = float.MaxValue; } }
            for (int v = 0; v < NV; v++) for (int u = 0; u < NU; u++) { int c = v * NU + u, k = v * _lw[0] + u; if (Kind[c] == 2) { _lkMin[0][k] = _lkMax[0][k] = Fill[c]; } else _dryMin[0][k] = H[c]; }
            _countAfter = true;
            for (int L = 1; L < Levels; L++)
            {
                int s = 1 << L, w = _lw[L], hgt = (NV + s - 1) / s, wp = _lw[L - 1], hp = (NV + s / 2 - 1) / (s / 2);
                for (int j = 0; j < hgt; j++) for (int i = 0; i < w; i++)
                {
                    byte any = 0, all = 4; int kids = 0;
                    for (int dj = 0; dj < 2; dj++) for (int di = 0; di < 2; di++)
                    {
                        int ci = 2 * i + di, cj = 2 * j + dj; if (ci >= wp || cj >= hp) continue;
                        byte f = _flags[L - 1][cj * wp + ci]; any |= (byte)(f & 3); if ((f & 4) == 0) all = 0; kids++;
                        _seaN[L][j * w + i] += _seaN[L - 1][cj * wp + ci]; _lowN[L][j * w + i] += _lowN[L - 1][cj * wp + ci];
                        float a1 = _lkMin[L - 1][cj * wp + ci], a2 = _lkMax[L - 1][cj * wp + ci]; int me = j * w + i;
                        if (!float.IsNaN(a1)) { _lkMin[L][me] = float.IsNaN(_lkMin[L][me]) ? a1 : Math.Min(_lkMin[L][me], a1); _lkMax[L][me] = float.IsNaN(_lkMax[L][me]) ? a2 : Math.Max(_lkMax[L][me], a2); }
                        _dryMin[L][me] = Math.Min(_dryMin[L][me], _dryMin[L - 1][cj * wp + ci]);
                    }
                    _flags[L][j * w + i] = (byte)(any | (kids > 0 ? all : 0));
                }
            }
        }
        void CountLakes()
        {
            _lkN = new int[Levels][]; _lkLow = new int[Levels][];
            for (int L = 0; L < Levels; L++)
            {
                _lkN[L] = new int[_flags[L].Length]; _lkLow[L] = new int[_flags[L].Length]; var mx = _lkMax[L]; int w = _lw[L];
                for (int v = 0; v < NV; v++) for (int u = 0; u < NU; u++)
                {
                    int k = (v >> L) * w + (u >> L); float hi = mx[k]; if (float.IsNaN(hi)) continue; int c = v * NU + u;
                    if (Kind[c] == 2) _lkN[L][k]++; else if (H[c] < hi) _lkLow[L][k]++;
                }
            }
        }
        /// <summary>The sea's own cells: the plan's sea, and ground under sea level next to it (the ring's WaterAt says the same).</summary>
        internal bool SeaCell(int u, int v)
        {
            int c = v * NU + u; if (Kind[c] == 1) return true; if (H[c] >= 0) return false;
            for (int dv = -1; dv <= 1; dv++) for (int du = -1; du <= 1; du++) { int vv = v + dv; if (vv < 0 || vv >= NV) continue; if (Kind[vv * NU + ((u + du) % NU + NU) % NU] == 1) return true; }
            return false;
        }
        bool _countAfter;
        internal void SetFrame(double[] f) { _c = new Vector3D(f[0], f[1], f[2]); _ax = new Vector3D(f[3], f[4], f[5]); _a0 = new Vector3D(f[6], f[7], f[8]); _a1 = Vector3D.Cross(_ax, _a0); }
        /// <summary>A point of the band: angle th, across y, height over sea level h (toward the axis).</summary>
        internal Vector3D Point(double th, double y, double h) { return _c + (_a0 * Math.Cos(th) + _a1 * Math.Sin(th)) * (R - h) + _ax * y; }
        double ThOf(double u) { return u / NU * 2 * Math.PI; }
        double YOf(double v) { return -HalfW + v * CellV; }
        /// <summary>The camera's angle and across position on the ring, its height over sea level.</summary>
        internal void Place(Vector3D eye, out double th, out double y, out double h)
        {
            var q = eye - _c; y = Vector3D.Dot(q, _ax); double a = Vector3D.Dot(q, _a0), b = Vector3D.Dot(q, _a1);
            th = Math.Atan2(b, a); if (th < 0) th += 2 * Math.PI; h = R - Math.Sqrt(a * a + b * b);
        }

        internal void Build(Vector3D eye)
        {
            double split = SPLIT;
            for (int attempt = 0; attempt < 8; attempt++)
            {
                Select(eye, split);
                if (SeaQuads <= Budget) break;
                split *= 1.5; Relaxed++;
            }
            LastSplit = split;
        }

        void Select(Vector3D eye, double split)
        {
            Corners.Clear(); Depth.Clear(); CellM.Clear(); Up.Clear(); KindOf.Clear(); Flow.Clear(); IceOf.Clear(); RiverQuads = RiverOver = 0; SeaQuads = SeaNodes = LakeQuads = LakeDrawn = Nodes = LowSkipped = LakeOver = 0;
            int top = Levels - 1, s = 1 << top;
            for (int i = 0; i < _lw[top]; i++) Node(eye, top, i, 0, split);
            LakesByRect(eye);
            Rivers(eye);
        }

        void Node(Vector3D eye, int L, int i, int j, double split)
        {
            int s = 1 << L, u0 = i * s, v0 = j * s; if (v0 >= NV || u0 >= NU) return;
            Nodes++;
            byte f = _flags[L][j * _lw[L] + i]; if ((f & 1) == 0) return;
            int u1 = Math.Min(NU, u0 + s), v1 = Math.Min(NV, v0 + s);
            double size = Math.Max((u1 - u0) * CellU, (v1 - v0) * CellV);
            double dist = DistTo(eye, u0, u1, v0, v1);
            bool low = (f & 2) != 0, mustSplit = low && size > MIXSPLIT * dist, wantSplit = size > split * dist;
            if (L > 0 && (mustSplit || wantSplit))
            {
                for (int dj = 0; dj < 2; dj++) for (int di = 0; di < 2; di++) Node(eye, L - 1, 2 * i + di, 2 * j + dj, split);
                return;
            }
            if (L == 0 && (f & 1) == 0) return;
            if (low && _lowN[L][j * _lw[L] + i] * 5 >= _seaN[L][j * _lw[L] + i]) { LowSkipped++; return; }
            // depth for the look: the plan's ground at the node's middle cell
            int mc = ((v0 + v1) / 2) * NU + (u0 + u1) / 2; float depth = (float)Math.Max(0.5, -H[mc]);
            SeaQuads += Quad(eye, u0, u1, v0, v1, 0, depth, dist, 1); SeaNodes++;
        }

        // 2026-11-10 ("Continue"): a lake seen small (under LAKE_WHOLE x its distance) is ONE quad over its bounding box at its level when the
        // ground in that box under its level, not the lake, is at most a twentieth of the lake (the ground above it hides the rest) --
        // measured: cut into exact rectangles only, 50 % of the lake water was drawn under the budget. Near or large: its rectangles.
        internal const double LAKE_WHOLE = 0.08;
        sealed class Lake { public int U0, U1, V0, V1, Cells, LowOut, First; public bool Wraps; public readonly List<int> Rects = new List<int>(); }
        readonly List<Lake> _lakes = new List<Lake>();
        internal int LakesWhole;
        void MakeLakeRects()
        {
            // the lakes: connected lake cells of one level (4 neighbours, round the ring)
            var id = new int[NU * NV]; for (int k = 0; k < id.Length; k++) id[k] = -1;
            var st = new Stack<int>();
            for (int c0 = 0; c0 < id.Length; c0++)
            {
                if (Kind[c0] != 2 || id[c0] >= 0) continue;
                var L = new Lake { First = c0, U0 = int.MaxValue, U1 = int.MinValue, V0 = int.MaxValue, V1 = int.MinValue }; int me = _lakes.Count; _lakes.Add(L);
                float lv = Fill[c0]; id[c0] = me; st.Push(c0);
                while (st.Count > 0)
                {
                    int c = st.Pop(), u = c % NU, v = c / NU; L.Cells++;
                    L.U0 = Math.Min(L.U0, u); L.U1 = Math.Max(L.U1, u + 1); L.V0 = Math.Min(L.V0, v); L.V1 = Math.Max(L.V1, v + 1);
                    if (u == 0 || u == NU - 1) L.Wraps = true;
                    for (int k = 0; k < 4; k++)
                    {
                        int uu = k == 0 ? u - 1 : k == 1 ? u + 1 : u, vv = k == 2 ? v - 1 : k == 3 ? v + 1 : v; if (vv < 0 || vv >= NV) continue;
                        int m = vv * NU + ((uu % NU) + NU) % NU; if (id[m] < 0 && Kind[m] == 2 && Fill[m] == lv) { id[m] = me; st.Push(m); }
                    }
                }
            }
            foreach (var L in _lakes)
            {
                if (L.Wraps) continue; float lv = Fill[L.First]; int me = id[L.First];
                for (int v = L.V0; v < L.V1; v++) for (int u = L.U0; u < L.U1; u++) { int c = v * NU + u; if (id[c] != me && H[c] < lv) L.LowOut++; }
            }
            // runs of lake cells along each row, the same lake; a run equal to one open in the row above extends it
            var open = new Dictionary<long, int>();
            for (int v = 0; v < NV; v++)
            {
                var next = new Dictionary<long, int>();
                for (int u = 0; u < NU; )
                {
                    int c = v * NU + u; if (Kind[c] != 2) { u++; continue; }
                    int lk = id[c]; int u0 = u; while (u < NU && id[v * NU + u] == lk) u++;
                    long key = ((long)u0 << 40) ^ ((long)u << 20) ^ lk;
                    int r; if (open.TryGetValue(key, out r) && _rect[5 * r + 3] == v) { _rect[5 * r + 3] = v + 1; next[key] = r; }
                    else { r = _rect.Count / 5; _rect.Add(u0); _rect.Add(u); _rect.Add(v); _rect.Add(v + 1); _rect.Add(c); next[key] = r; _lakes[lk].Rects.Add(r); }
                }
                open = next;
            }
        }
        readonly List<KeyValuePair<double, int>> _seen = new List<KeyValuePair<double, int>>();
        void LakesByRect(Vector3D eye)
        {
            if (_rect.Count == 0) MakeLakeRects();
            _seen.Clear(); LakesWhole = 0;
            for (int l = 0; l < _lakes.Count; l++)
            {
                var L = _lakes[l];
                double size = Math.Max((L.U1 - L.U0) * CellU, (L.V1 - L.V0) * CellV), dist = DistTo(eye, L.U0, L.U1, L.V0, L.V1);
                if (size < LAKE_SEEN * dist) continue;                                     // too small to see
                if (!L.Wraps && size < LAKE_WHOLE * dist && L.LowOut * 20 <= L.Cells) { _seen.Add(new KeyValuePair<double, int>(size / dist, -1 - l)); continue; }   // whole
                foreach (int r in L.Rects)
                {
                    int u0 = _rect[5 * r], u1 = _rect[5 * r + 1], v0 = _rect[5 * r + 2], v1 = _rect[5 * r + 3];
                    double rs = Math.Max((u1 - u0) * CellU, (v1 - v0) * CellV), rd = DistTo(eye, u0, u1, v0, v1);
                    if (rs >= LAKE_SEEN * rd) _seen.Add(new KeyValuePair<double, int>(rs / rd, r));
                }
            }
            _seen.Sort((x, y) => y.Key.CompareTo(x.Key));   // the biggest as seen first: the budget keeps them
            for (int k = 0; k < _seen.Count; k++)
            {
                if (LakeQuads >= LakeBudget) { LakeOver = _seen.Count - k; break; }
                int r = _seen[k].Value, u0, u1, v0, v1, c;
                if (r < 0) { var L = _lakes[-1 - r]; u0 = L.U0; u1 = L.U1; v0 = L.V0; v1 = L.V1; c = L.First; LakesWhole++; }
                else { u0 = _rect[5 * r]; u1 = _rect[5 * r + 1]; v0 = _rect[5 * r + 2]; v1 = _rect[5 * r + 3]; c = _rect[5 * r + 4]; }
                int mc = ((v0 + v1) / 2) * NU + (u0 + u1) / 2;
                LakeQuads += Quad(eye, u0, u1, v0, v1, Fill[c], (float)Math.Max(0.5, Fill[c] - H[mc]), DistTo(eye, u0, u1, v0, v1), 2); LakeDrawn++;
            }
        }

        readonly List<KeyValuePair<double, int>> _rseen = new List<KeyValuePair<double, int>>();
        void Rivers(Vector3D eye)
        {
            if (Q == null || Down == null) return;
            if (_riv.Count == 0) for (int c = 0; c < Kind.Length; c++) if (Kind[c] == 4 && Down[c] >= 0) _riv.Add(c);
            _rseen.Clear();
            foreach (int c in _riv)
            {
                double w = 7.2 * Math.Sqrt(Q[c]); var a = CellPoint(c, 0); double dist = Math.Max(1, (a - eye).Length() - 0.6 * CellU);
                if (w / dist < FarRivers.MinPx * FarRivers.Px) continue;
                _rseen.Add(new KeyValuePair<double, int>(w / dist, c));
            }
            _rseen.Sort((x, y) => y.Key.CompareTo(x.Key));
            foreach (var kv in _rseen)
            {
                if (RiverQuads >= RiverBudget) { RiverOver = _rseen.Count - RiverQuads; break; }
                int c = kv.Value, d = Down[c];
                double la = Fill[c], lb = Kind[d] == 1 ? 0 : Fill[d];             // the water surface at each end (the sea's 0 at a mouth)
                double ua = c % NU + 0.5, va = c / NU + 0.5, ub = d % NU + 0.5, vb = d / NU + 0.5; if (ub - ua > NU / 2) ub -= NU; if (ua - ub > NU / 2) ub += NU;
                double sx = (ub - ua) * CellU, sy = (vb - va) * CellV, len = Math.Sqrt(sx * sx + sy * sy); if (len < 1) continue;
                double w = 7.2 * Math.Sqrt(Q[c]), dist = Math.Max(1, (CellPoint(c, la) - eye).Length());
                double half = 0.5 * Math.Max(w, FarRivers.Px * dist);            // at least a pixel wide
                double nx = -sy / len * half, ny = sx / len * half;              // across the segment, metres (around, across)
                Vector3D a0 = PointAt(ua, va, -nx, -ny, la), a1 = PointAt(ua, va, nx, ny, la), b1 = PointAt(ub, vb, nx, ny, lb), b0 = PointAt(ub, vb, -nx, -ny, lb);
                Corners.Add(a0); Corners.Add(b0); Corners.Add(b1); Corners.Add(a1);
                double slope = Math.Max(1e-5, (la - lb) / len), depth = FarRivers.NormalDepth(Q[c], Math.Max(0.3, w), slope, FarRivers.ManningN), speed = Q[c] / Math.Max(0.01, Math.Max(0.3, w) * depth);
                double tm = (ua + ub) / 2 / NU * 2 * Math.PI; var up = -(_a0 * Math.Cos(tm) + _a1 * Math.Sin(tm));
                Depth.Add((float)Math.Max(0.3, depth)); CellM.Add(Math.Max(1, w)); KindOf.Add(4); Up.Add((Vector3)up);
                var along = Vector3D.Normalize((b0 + b1) / 2 - (a0 + a1) / 2); Flow.Add((Vector3)(along * speed)); IceOf.Add(IceH == null ? 0f : IceH[c]);
                RiverQuads++;
            }
        }
        Vector3D CellPoint(int c, double level) { return Point((c % NU + 0.5) / NU * 2 * Math.PI, -HalfW + (c / NU + 0.5) * CellV, level); }
        Vector3D PointAt(double u, double v, double ox, double oy, double level) { return Point((u + ox / CellU) / NU * 2 * Math.PI, -HalfW + (v + oy / CellV) * CellV, level); }

        double DistTo(Vector3D eye, int u0, int u1, int v0, int v1)
        {
            // the nearest of the node's middle and corners, less half its diagonal (a conservative distance)
            double best = double.MaxValue;
            double tm = ThOf((u0 + u1) * 0.5), ym = YOf((v0 + v1) * 0.5);
            best = Math.Min(best, (Point(tm, ym, 0) - eye).Length());
            for (int k = 0; k < 4; k++) best = Math.Min(best, (Point(ThOf((k & 1) == 0 ? u0 : u1), YOf((k & 2) == 0 ? v0 : v1), 0) - eye).Length());
            double half = 0.5 * Math.Sqrt(Math.Pow((u1 - u0) * CellU, 2) + Math.Pow((v1 - v0) * CellV, 2));
            return Math.Max(1, best - half);
        }

        int Quad(Vector3D eye, int u0, int u1, int v0, int v1, double level, float depth, double dist, byte kind)
        {
            // strips along the ring, each no longer than its OWN distance allows (a strip near the camera short, far ones long)
            double t0 = ThOf(u0), t1 = ThOf(u1), y0 = YOf(v0), y1 = YOf(Math.Min(v1, NV)), across = (v1 - v0) * CellV; int n = 0;
            double ta = t0;
            while (ta < t1 - 1e-12)
            {
                double ym = (y0 + y1) / 2, d = Math.Max(50, (Point(ta, ym, level) - eye).Length() - across / 2);
                double maxT = Math.Sqrt(SAG * 8 * R * d) / (R - level);
                for (int it = 0; it < 4; it++)
                {   // a strip running toward the camera: its far end decides less than its near end -- shrink to the nearer end's allowance
                    double de = Math.Max(50, (Point(Math.Min(t1, ta + maxT), ym, level) - eye).Length() - across / 2), me = Math.Sqrt(SAG * 8 * R * de) / (R - level);
                    if (me >= maxT) break; maxT = me;
                }
                double tb = Math.Min(t1, ta + Math.Max(maxT, (t1 - t0) / 4096));
                if (t1 - tb < 0.25 * (tb - ta)) tb = t1;   // no sliver at the end
                double tm = (ta + tb) / 2;
                Corners.Add(Point(ta, y0, level)); Corners.Add(Point(tb, y0, level)); Corners.Add(Point(tb, y1, level)); Corners.Add(Point(ta, y1, level));
                Depth.Add(depth); CellM.Add(Math.Min((tb - ta) * R, across)); KindOf.Add(kind); Flow.Add(Vector3.Zero);
                IceOf.Add(IceH == null ? 0f : IceH[Math.Min(NV - 1, (v0 + v1) / 2) * NU + (int)(((ta + tb) / 2) / (2 * Math.PI) * NU) % NU]);
                Up.Add((Vector3)(-(_a0 * Math.Cos(tm) + _a1 * Math.Sin(tm))));
                n++; ta = tb;
            }
            return n;
        }
        internal string Describe() { return Quads + " quads (sea " + SeaQuads + " from " + SeaNodes + " nodes; lakes " + LakeQuads + " from " + LakeDrawn + " (" + LakesWhole + " whole lakes; " + _lakes.Count + " lakes, " + LakeRects + " rectangles)" + (LakeOver > 0 ? ", " + LakeOver + " smaller ones over the budget" : "") + "; rivers " + RiverQuads + (RiverOver > 0 ? " (" + RiverOver + " more seen, over the budget)" : "") + "), " + Nodes + " nodes visited, " + LowSkipped + " far nodes left out unresolved (low dry ground, lakes of two levels), split " + LastSplit.ToString("0.00") + (Relaxed > 0 ? ", relaxed " + Relaxed + "x in all" : ""); }
    }
}
