// HOPELESS WORLDS SHARED SOURCE (Hydro 0.18.0 / Water 0.10.0, 2026-10-23): compiled into BOTH Hopeless Hydro and Hopeless Water,
// kept byte-identical (Hydro's src/worlds is the master). Moved here from Hydro's src/ProphesyRivers.cs, unchanged but for ForSave
// (Hydration.Prophesied's file step), so Water's GPU rivers run in the very channels GaianProphesy cut, as Hydro's far rivers do
// (the owner, 2026-10-23: "Hopeless Gaian was our river solution remember. We built it for making riverbeds.").
//
// 0.12.0: THE RIVERS GAIANPROPHESY CUT, AS HYDRO'S RIVER GRAPH.
//
// GaianProphesy 0.3.0 cuts every river and stream of the planet into its ground (a channel, its valley, its banks)
// and fixes what it made in the world's save: <save>/GaianProphesy/<planet>.rivers. Its channels run on the low way
// between the manifest's nodes (a point every 8 m) and its water stands in them at Manning's depth, lower than the
// manifest's surface wherever the river cut down. Drawn from the manifest, the water would hang over the new channels.
// So where a world has its prophesied rivers, Hydro takes its river graph from them: the courses (simplified to within
// 0.5 m, sideways and in height, of the 8 m points; never longer than 16 of them), their water surface, width and
// discharge; the topology the courses carry (a course ends at the sea, a lake, a pool, or a point of its trunk). The
// lakes, the sea and the ocean mask stay the manifest's.
//
// 0.12.1: GaianProphesy 0.3.1 cuts them as Hopeless Deep cut its rivers, creeks and gullies; its file is GPRS v3, and the
// water stands where Deep's stood (a river at its level, a creek a metre under it, a gully half a metre under it).
// GPRS v3 (GaianProphesy Channels.cs): "GPRS" int32 3; then deflated: int32 res, double radius, int32 courses; per course:
// int32 id, byte kind, int32 first, int32 count, int32 n + name, byte ends (0 sea 1 lake 2 course 3 pool), int32 into
// (course index / lake index), int32 intoPoint (global point index), float base; int32 points; per point 17 floats
// (dir x y z, bed, level, water depth, half-width, bank width, incision, floodplain edge, water, terrace, V, fade, Q, size,
// fill bound), int32 node, byte on. (v2, 0.3.0's grooves, never reached a world: 0.3.0 failed before writing one.)
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using VRageMath;
using HopelessWorlds;

namespace HopelessWorlds
{
    internal static class ProphesyRivers
    {
        internal const double TolM = 0.5;     // CHOSEN: the simplified course stays within this of the 8 m points
        internal const int MaxSpan = 16;      // ... and keeps at least every 16th (128 m)

        internal sealed class Courses
        {
            public double Radius;
            public int[] First, Count, Into, IntoPoint; public byte[] Ends;
            public float[] X, Y, Z, Water, Half, Q; public int[] Node;
        }

        public static Courses Read(Stream s)
        {
            var r0 = new BinaryReader(s);
            var m = r0.ReadBytes(4);
            if (m.Length < 4 || m[0] != 'G' || m[1] != 'P' || m[2] != 'R' || m[3] != 'S') throw new InvalidDataException("not a GaianProphesy rivers file");
            int v = r0.ReadInt32(); if (v != 3) throw new InvalidDataException("rivers file version " + v + " (this Hydro reads 3)");
            var c = new Courses();
            using (var z = new DeflateStream(s, CompressionMode.Decompress, true))
            {
                var r = new BinaryReader(new BufferedStream(z, 1 << 16));
                r.ReadInt32(); c.Radius = r.ReadDouble();
                int nc = r.ReadInt32(); if (nc < 0 || nc > 10000000) throw new InvalidDataException("courses " + nc);
                c.First = new int[nc]; c.Count = new int[nc]; c.Into = new int[nc]; c.IntoPoint = new int[nc]; c.Ends = new byte[nc];
                for (int k = 0; k < nc; k++)
                {
                    r.ReadInt32(); r.ReadByte(); c.First[k] = r.ReadInt32(); c.Count[k] = r.ReadInt32(); r.ReadBytes(r.ReadInt32());
                    c.Ends[k] = r.ReadByte(); c.Into[k] = r.ReadInt32(); c.IntoPoint[k] = r.ReadInt32(); r.ReadSingle();
                }
                int np = r.ReadInt32(); if (np < 0 || np > 100000000) throw new InvalidDataException("points " + np);
                c.X = new float[np]; c.Y = new float[np]; c.Z = new float[np]; c.Water = new float[np]; c.Half = new float[np]; c.Q = new float[np]; c.Node = new int[np];
                for (int i = 0; i < np; i++)
                {
                    c.X[i] = r.ReadSingle(); c.Y[i] = r.ReadSingle(); c.Z[i] = r.ReadSingle();
                    r.ReadSingle(); r.ReadSingle(); r.ReadSingle();                    // bed, level, water depth
                    c.Half[i] = r.ReadSingle();
                    r.ReadSingle(); r.ReadSingle(); r.ReadSingle();                    // bank width, incision, floodplain edge
                    c.Water[i] = r.ReadSingle();
                    r.ReadSingle(); r.ReadSingle(); r.ReadSingle();                    // terrace, V, fade
                    c.Q[i] = r.ReadSingle();
                    r.ReadSingle(); r.ReadSingle();                                    // size, fill bound
                    c.Node[i] = r.ReadInt32(); r.ReadByte();
                }
                for (int k = 0; k < nc; k++)
                {
                    if (c.First[k] < 0 || c.Count[k] < 1 || c.First[k] + c.Count[k] > np) throw new InvalidDataException("course " + k + " runs past the points");
                    if (c.Ends[k] == 2 && (c.IntoPoint[k] < 0 || c.IntoPoint[k] >= np)) throw new InvalidDataException("course " + k + " joins a point past the end");
                }
            }
            return c;
        }

        /// <summary>The manifest with its river graph taken from the prophesied courses (lakes, sea and mask its own).</summary>
        public static Manifest Graph(Manifest m, Courses c, out string what)
        {
            int np = c.X.Length, nc = c.First.Length;
            var keep = new bool[np];
            // points other things join or flow out of are kept
            for (int k = 0; k < nc; k++) { keep[c.First[k]] = true; keep[c.First[k] + c.Count[k] - 1] = true; if (c.Ends[k] == 2) keep[c.IntoPoint[k]] = true; }
            var outletPoint = new int[m.Lakes.Length];
            var firstOfNode = new Dictionary<int, int>();
            for (int i = 0; i < np; i++) if (!firstOfNode.ContainsKey(c.Node[i])) firstOfNode[c.Node[i]] = i;
            for (int l = 0; l < m.Lakes.Length; l++)
            {
                int o = m.Lakes[l].Outlet, p;
                outletPoint[l] = o >= 0 && firstOfNode.TryGetValue(o, out p) ? p : -1;
                if (o >= 0 && o < m.Nodes.Length && outletPoint[l] < 0)
                {
                    // a node no reach starts from (a course's last, at the sea or a lake): the point nearest it (50 m at most)
                    double best = Math.Cos(50.0 / c.Radius); var od = m.Nodes[o].Dir;
                    for (int i = 0; i < np; i++) { double dd = Vector3D.Dot(P(c, i), od); if (dd > best) { best = dd; outletPoint[l] = i; } }
                }
                if (outletPoint[l] >= 0) keep[outletPoint[l]] = true;
            }
            // Douglas-Peucker on each course: position (m) and water surface together
            var stack = new Stack<long>();
            for (int k = 0; k < nc; k++)
            {
                int a = c.First[k], b = a + c.Count[k] - 1;
                stack.Push(((long)a << 32) | (uint)b);
                while (stack.Count > 0)
                {
                    long ab = stack.Pop(); int i0 = (int)(ab >> 32), i1 = (int)(ab & 0xFFFFFFFF);
                    if (i1 <= i0 + 1) continue;
                    int kept = -1;
                    for (int i = i0 + 1; i < i1; i++) if (keep[i]) { kept = i; break; }
                    int split = kept;
                    if (split < 0)
                    {
                        Vector3D A = P(c, i0) * c.Radius, B = P(c, i1) * c.Radius; double wa = c.Water[i0], wb = c.Water[i1];
                        Vector3D AB = B - A; double L2 = AB.LengthSquared();
                        double worst = 0; int wi = -1;
                        for (int i = i0 + 1; i < i1; i++)
                        {
                            Vector3D X = P(c, i) * c.Radius;
                            double t = L2 > 1e-9 ? Math.Max(0, Math.Min(1, Vector3D.Dot(X - A, AB) / L2)) : 0;
                            double side = (X - (A + AB * t)).Length(), dz = Math.Abs(c.Water[i] - (wa + (wb - wa) * t));
                            double d = Math.Max(side, dz);
                            if (d > worst) { worst = d; wi = i; }
                        }
                        if (worst > TolM || i1 - i0 > MaxSpan) split = worst > TolM ? wi : (i0 + i1) / 2;
                    }
                    if (split < 0) continue;
                    keep[split] = true;
                    stack.Push(((long)i0 << 32) | (uint)split); stack.Push(((long)split << 32) | (uint)i1);
                }
            }
            var idx = new int[np]; int n = 0;
            for (int i = 0; i < np; i++) idx[i] = keep[i] ? n++ : -1;
            var nodes = new Manifest.Node[n];
            for (int k = 0; k < nc; k++)
            {
                int a = c.First[k], b = a + c.Count[k] - 1, prev = -1;
                for (int i = a; i <= b; i++)
                {
                    if (!keep[i]) continue;
                    int j = idx[i];
                    byte stage = c.Node[i] >= 0 && c.Node[i] < m.Nodes.Length ? m.Nodes[c.Node[i]].Stage : (byte)1;
                    nodes[j] = new Manifest.Node { Dir = P(c, i), Surface = c.Radius + c.Water[i], Q = c.Q[i], Width = 2 * c.Half[i], Down = -1, Stage = stage };
                    if (prev >= 0) nodes[prev].Down = j;
                    prev = j;
                }
                int last = idx[b];
                switch (c.Ends[k])
                {
                    case 0: nodes[last].Down = -1; break;
                    case 2: nodes[last].Down = idx[c.IntoPoint[k]]; break;
                    default: nodes[last].Down = c.Into[k] >= 0 && c.Into[k] < m.Lakes.Length ? -2 - c.Into[k] : -1; break;
                }
            }
            // (a course's end and the trunk point it joins are one place: the end's reach to it is a few centimetres)
            var lakes = (Manifest.Lake[])m.Lakes.Clone();
            for (int l = 0; l < lakes.Length; l++) lakes[l].Outlet = outletPoint[l] >= 0 ? idx[outletPoint[l]] : -1;
            var g = new Manifest
            {
                Planet = m.Planet, Mark = m.Mark, R = m.R, MinRadius = m.MinRadius, SeaRadius = m.SeaRadius, MaskW = m.MaskW, MaskH = m.MaskH, Mask = m.Mask,
                Lakes = lakes, Nodes = nodes, Version = m.Version, LakeW = m.LakeW, LakeH = m.LakeH, LakeIds = m.LakeIds, Prophesied = true
            };
            g.Link();
            what = string.Format("{0:N0} courses, {1:N0} points of 8 m kept as {2:N0} river nodes (the manifest's own: {3:N0})", nc, np, n, m.Nodes.Length);
            return g;
        }

        static Vector3D P(Courses c, int i) { return Vector3D.Normalize(new Vector3D(c.X[i], c.Y[i], c.Z[i])); }

        /// <summary>The file GaianProphesy fixed this world's rivers in: &lt;save&gt;/GaianProphesy/&lt;planet&gt;.rivers (its World.cs).</summary>
        public static string FileFor(string save, string sub) { return string.IsNullOrEmpty(save) || sub == null ? null : Path.Combine(Path.Combine(save, "GaianProphesy"), sub + ".rivers"); }

        /// <summary>The manifest with its river graph taken from the world's prophesied rivers when the save has them, else m
        /// itself. state: 0 no file (yet), 1 read, 2 could not be read (note says why).</summary>
        public static Manifest ForSave(Manifest m, string save, string sub, out int state, out string note)
        {
            state = 0; note = null;
            string f = FileFor(save, sub);
            if (f == null || m == null) { note = "no save"; return m; }
            if (!File.Exists(f)) { note = f; return m; }
            try
            {
                Courses c;
                using (var s = File.OpenRead(f)) c = Read(s);
                string what; var g = Graph(m, c, out what);
                state = 1; note = f + "): " + what;
                return g;
            }
            catch (Exception ex) { state = 2; note = f + "): " + ex.Message; return m; }
        }
    }
}
