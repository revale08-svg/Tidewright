// HOPELESS WORLDS SHARED SOURCE (0.18.0 / Water 0.10.0, 2026-10-23): compiled into BOTH Hopeless Hydro and Hopeless Water, kept
// byte-identical (Hydro's src/worlds is the master). Moved here from Hydro's FarInland.cs so Water's GPU water draws the rivers from
// the very same ribbons Hydro's far layer chose (the owner: "apply it everywhere").
// 0.9.2: THE LAKES AND RIVERS FROM AFAR. Owner, 2026-10-18: "rivers and streams need the same treatment as we gave
// the sea. so do lakes as well." The sea has been drawn from orbit down since 0.8.0 (FarWater.cs); lakes and rivers
// existed only inside the 2 km simulated region. Game-free here (checked offline in test/InlandCheck.cs).
//
//   LAKES   the manifest's v2 lake mask (gaian/lake_mask.py: lake index + 1 per lat/lon cell, the ocean mask's
//           grid) grown by one cell and stacked in a pyramid, as the ocean mask is. FarSea's own quadtree chooses
//           the cells; each cell is the lake the pyramid names in it and is drawn flat at THAT lake's level. Where a
//           coarse cell holds more than one lake it takes the LOWEST one: a higher lake drawn at a lower level is
//           still water where water is (and its own ground hides most of it); a lower lake drawn at a higher level
//           would be a sheet of water hanging over the land between them.
//   RIVERS  ribbons along the manifest's river graph, node to downstream node, at each node's own water-surface
//           radius and the river's own width. A river narrower than MinPx of a pixel is not drawn; one wider than
//           that but under a pixel is drawn one pixel wide (so it does not shimmer in and out), and the banks
//           hide whatever of that falls on them. Each node's sides are mitred (the ribbon has no gaps at bends);
//           a tributary keeps its own direction into the confluence.
//   Both step aside inside the simulated region where its own water is in (HydrationDriver.LakeIn / RiversIn).
using System;
using System.Collections.Generic;
using VRageMath;
using HopelessWorlds;

namespace HopelessWorlds
{
    /// <summary>The river graph as ribbons, chosen for a camera.</summary>
    internal sealed class FarRivers
    {
        /// <summary>CHOSEN: one pixel's angle (rad) -- 1080 lines over a 60 degree view.</summary>
        internal const double Px = 0.00097;
        /// <summary>CHOSEN: a river narrower than this share of a pixel is not drawn at all.</summary>
        internal const double MinPx = 0.35;
        /// <summary>CHOSEN: triangles the far rivers may submit a frame (of Hydro's 26,000).</summary>
        internal const int BudgetDefault = 2000;
        /// <summary>CHOSEN: Manning's n for the depth and speed the shader is told (a natural clean channel, Chow 1959).</summary>
        internal const double ManningN = 0.035;
        /// <summary>CHOSEN: the lat/lon buckets the segments are filed in (about 5.9 x 5.9 km on Gaian).</summary>
        internal const int BW = 64, BH = 32;

        public readonly int Segments;                   // node -> downstream node, both rivers
        readonly int[] _from, _to;
        readonly Vector3D[] _dir;                       // per node, unit
        readonly double[] _r, _w, _q;                   // per node: surface radius, width, discharge (scaled by k)
        readonly Vector3D[] _side;                      // per node, unit, tangent to the sphere
        readonly Vector3D[] _segSide;                   // per segment: the side at its downstream end (a tributary keeps its own)
        readonly double[] _depth, _speed;               // per segment: Manning normal depth (m) and speed (m/s)
        readonly double[] _wTo;                         // per segment: the width at its downstream end (the next reach's
                                                        // own on a main stem, so the ribbon meets it edge to edge; a
                                                        // tributary keeps its own width into the confluence)
        readonly List<int>[] _bucket = new List<int>[BW * BH];
        readonly Vector3D[] _bc; readonly double[] _brad, _bmaxW;   // bucket centre, angular radius, widest river
        readonly double _occR;                          // the sphere that hides things (the sea, else the lowest ground)
        double _maxR;

        public int Budget = BudgetDefault;
        public Func<Vector3D, bool> Skip;               // segment midpoints making this true are not drawn

        // Output of Build: per chosen segment, its index and drawn half-widths.
        public readonly List<int> Chosen = new List<int>(512);
        public readonly List<double> HalfA = new List<double>(512), HalfB = new List<double>(512);
        public int Considered, TooThin, Behind, Skipped, Widened, Dropped, BucketsSeen;

        public FarRivers(Manifest m, double k)
        {
            int n = m.Nodes.Length;
            _dir = new Vector3D[n]; _r = new double[n]; _w = new double[n]; _q = new double[n]; _side = new Vector3D[n];
            for (int i = 0; i < n; i++) { _dir[i] = m.Nodes[i].Dir; _r[i] = m.Nodes[i].Surface * k; _w[i] = m.Nodes[i].Width * k; _q[i] = m.Nodes[i].Q * k * k; _maxR = Math.Max(_maxR, _r[i]); }
            _occR = !double.IsNaN(m.SeaRadius) ? m.SeaRadius * k : m.MinRadius * k;
            // main upstream: the largest flow arriving
            var main = new int[n];
            for (int i = 0; i < n; i++)
            {
                main[i] = -1; double best = -1;
                foreach (int u in m.Up[i]) if (_q[u] > best) { best = _q[u]; main[i] = u; }
            }
            for (int i = 0; i < n; i++)
            {
                int d = m.Nodes[i].Down;
                Vector3D ahead = d >= 0 ? _dir[d] : _dir[i], behind = main[i] >= 0 ? _dir[main[i]] : _dir[i];
                Vector3D t = ahead - behind;
                t -= _dir[i] * Vector3D.Dot(t, _dir[i]);
                if (t.LengthSquared() < 1e-20) t = Vector3D.CalculatePerpendicularVector(_dir[i]);
                _side[i] = Vector3D.Normalize(Vector3D.Cross(_dir[i], t));
            }
            var from = new List<int>(); var to = new List<int>();
            for (int i = 0; i < n; i++) if (m.Nodes[i].Down >= 0) { from.Add(i); to.Add(m.Nodes[i].Down); }
            Segments = from.Count; _from = from.ToArray(); _to = to.ToArray();
            _segSide = new Vector3D[Segments]; _depth = new double[Segments]; _speed = new double[Segments]; _wTo = new double[Segments];
            for (int s = 0; s < Segments; s++)
            {
                int a = _from[s], b = _to[s];
                _wTo[s] = main[b] == a ? _w[b] : _w[a];
                if (main[b] == a) _segSide[s] = _side[b];
                else
                {   // a tributary: its own side, turned into b's tangent plane
                    Vector3D sd = _side[a] - _dir[b] * Vector3D.Dot(_side[a], _dir[b]);
                    _segSide[s] = sd.LengthSquared() > 1e-20 ? Vector3D.Normalize(sd) : _side[b];
                }
                double len = Math.Max(1.0, Angle(_dir[a], _dir[b]) * 0.5 * (_r[a] + _r[b]));
                double slope = Math.Max(1e-4, (_r[a] - _r[b]) / len);
                _depth[s] = NormalDepth(_q[a], Math.Max(0.3, _w[a]), slope, ManningN);
                _speed[s] = _q[a] / (Math.Max(0.3, _w[a]) * Math.Max(0.05, _depth[s]));
            }
            // buckets
            _bc = new Vector3D[BW * BH]; _brad = new double[BW * BH]; _bmaxW = new double[BW * BH];
            for (int i = 0; i < _bucket.Length; i++) _bucket[i] = new List<int>();
            var sum = new Vector3D[BW * BH];
            for (int s = 0; s < Segments; s++)
            {
                int bk = BucketOf(Vector3D.Normalize(_dir[_from[s]] + _dir[_to[s]]));
                _bucket[bk].Add(s); sum[bk] += _dir[_from[s]] + _dir[_to[s]];
                _bmaxW[bk] = Math.Max(_bmaxW[bk], Math.Max(_w[_from[s]], _w[_to[s]]));
            }
            for (int bk = 0; bk < _bucket.Length; bk++)
            {
                if (_bucket[bk].Count == 0) continue;
                _bc[bk] = Vector3D.Normalize(sum[bk]);
                double rad = 0;
                foreach (int s in _bucket[bk]) rad = Math.Max(rad, Math.Max(Angle(_bc[bk], _dir[_from[s]]), Angle(_bc[bk], _dir[_to[s]])));
                _brad[bk] = rad;
            }
        }

        /// <summary>Manning's normal depth of a wide rectangular channel: (Q n / (W sqrt S))^0.6 (Hydro's HydrationPlan.NormalDepth).</summary>
        internal static double NormalDepth(double Q, double W, double S, double n)
        {
            if (!(Q > 0) || !(W > 0) || !(S > 0)) return 0;
            return Math.Pow(Q * n / (W * Math.Sqrt(S)), 0.6);
        }

        static double Angle(Vector3D a, Vector3D b) { return Math.Acos(Math.Max(-1.0, Math.Min(1.0, Vector3D.Dot(a, b)))); }

        static int BucketOf(Vector3D d)
        {
            double lat, lon; LatLonBox.LatLon(d, out lat, out lon);
            int j = Math.Max(0, Math.Min(BH - 1, (int)((0.5 - lat / Math.PI) * BH))), i = Math.Max(0, Math.Min(BW - 1, (int)((lon + Math.PI) / (2 * Math.PI) * BW)));
            return j * BW + i;
        }

        /// <summary>How far round (rad) a surface at radius r can be seen from an eye at eyeR: over the hiding sphere.</summary>
        double Horizon(double eyeR, double r)
        {
            double e = Math.Max(eyeR, _occR + FarSea.MinEye);
            return Math.Acos(Math.Min(1, _occR / e)) + Math.Acos(Math.Min(1, _occR / Math.Max(r, _occR)));
        }

        public int Triangles { get { return 2 * Chosen.Count; } }

        public Vector3D From(int s) { return _dir[_from[s]] * _r[_from[s]]; }
        public Vector3D To(int s) { return _dir[_to[s]] * _r[_to[s]]; }
        public Vector3D SideFrom(int s) { return _side[_from[s]]; }
        public Vector3D SideTo(int s) { return _segSide[s]; }
        public Vector3D Up(int s) { return Vector3D.Normalize(_dir[_from[s]] + _dir[_to[s]]); }
        public double Depth(int s) { return _depth[s]; }
        public double Speed(int s) { return _speed[s]; }
        public double Width(int s) { return _w[_from[s]]; }
        public double WidthTo(int s) { return _wTo[s]; }
        public int FromNode(int s) { return _from[s]; }
        public int ToNode(int s) { return _to[s]; }
        public double Q(int s) { return _q[_from[s]]; }
        public double Length(int s) { return (To(s) - From(s)).Length(); }

        /// <summary>Choose the segments for a camera at 'cam' (planet-local metres).</summary>
        public void Build(Vector3D cam)
        {
            Chosen.Clear(); HalfA.Clear(); HalfB.Clear();
            Considered = TooThin = Behind = Skipped = Widened = Dropped = BucketsSeen = 0;
            double camR = cam.Length();
            Vector3D foot = camR > 1 ? cam / camR : Vector3D.Up;
            double hMax = Horizon(camR, _maxR);
            var pick = new List<KeyValuePair<double, int>>();
            for (int bk = 0; bk < _bucket.Length; bk++)
            {
                var list = _bucket[bk]; if (list.Count == 0) continue;
                if (Angle(foot, _bc[bk]) - _brad[bk] > hMax) continue;
                // the bucket's nearest possible point, and whether its widest river can show from there
                double near = Math.Max(1.0, (_bc[bk] * _occR - cam).Length() - _brad[bk] * _maxR - (_maxR - _occR));
                if (_bmaxW[bk] < MinPx * Px * near) { TooThin += list.Count; continue; }
                BucketsSeen++;
                foreach (int s in list)
                {
                    Considered++;
                    Vector3D a = From(s), b = To(s), mid = 0.5 * (a + b);
                    double r = mid.Length();
                    if (Angle(foot, mid / r) > Horizon(camR, r)) { Behind++; continue; }
                    double dist = Math.Max(1.0, (mid - cam).Length());
                    double w = Width(s);
                    if (w < MinPx * Px * dist) { TooThin++; continue; }
                    if (Skip != null && Skip(mid / r)) { Skipped++; continue; }
                    pick.Add(new KeyValuePair<double, int>(w / dist, s));
                }
            }
            int keep = Budget / 2;
            if (pick.Count > keep) { pick.Sort((x, y) => y.Key.CompareTo(x.Key)); Dropped = pick.Count - keep; pick.RemoveRange(keep, pick.Count - keep); }
            foreach (var kv in pick)
            {
                int s = kv.Value;
                double da = Math.Max(1.0, (From(s) - cam).Length()), db = Math.Max(1.0, (To(s) - cam).Length());
                double w = Width(s), wb = _wTo[s];
                double ha = 0.5 * Math.Max(w, Px * da), hb = 0.5 * Math.Max(wb, Px * db);
                if (ha > 0.5 * w || hb > 0.5 * wb) Widened++;
                Chosen.Add(s); HalfA.Add(ha); HalfB.Add(hb);
            }
        }

        public string Describe()
        {
            return Chosen.Count + " river segments (" + Triangles + " triangles of a " + Budget + " budget" + (Dropped > 0 ? ", " + Dropped + " thinnest-looking dropped" : "") + ", " + Widened + " widened to a pixel) of "
                 + Segments + "; " + TooThin + " too thin to see, " + Behind + " behind the horizon, " + Skipped + " in the simulated region";
        }
    }
}
