// 2026-11-09 RIVER MEETS SEA ON THE GPU (Overlord: "normaly freshwater mixes with sea water when it comes in contact from river to ocean.
// you will need to figure out how to fade them into eachother instead of having them clash"). The manifest's river mouths (a node whose
// next step is the sea or a lake) nearest the eye go to the GPU water (GpuShader: HW_Mouth, HW_MouthAx, HW_RiverShare). There the
// river's jet leads the body's water: a river mouth is a plane jet (Rowland, Stacey & Dietrich 2009, J. Fluid Mech. 627: past ~9
// widths it decays and spreads as one), its centre speed u/u0 = 2.28 (b0/x)^0.5 past the core of 5.2 b0, its half-velocity half-width
// growing 0.1 x (Albertson, Dai, Jensen & Rouse 1950, Trans. ASCE 115). The body's waves are scaled by (1 - that share), so at the
// mouth the sea is as calm as the river it meets and offshore it is the sea's own (GAME CHOICE: the waves follow the jet's share).
using System; using System.Collections.Generic; using VRageMath; using HopelessWorlds;

namespace HopelessWater
{
    internal static class GpuMouths
    {
        internal const int Max = 8;                      // GpuShader.MaxMouths
        static Manifest _m; static int[] _mouth; static Vector3D[] _head;
        static readonly double[] _d2 = new double[Max]; static readonly int[] _pick = new int[Max];
        internal static int Count; internal static string Note = "none yet";
        internal static bool On = true;                  // the Lab's before/after only (never a setting)

        /// <summary>The Max mouths nearest the eye (eye: from the planet's centre): xyz the mouth's direction from the centre, w the
        /// river's width (m); ax: xyz the river's heading at the mouth (a unit vector, tangent there), w 1.</summary>
        internal static void Near(Manifest m, double k, Vector3D eye, out Vector4[] mouths, out Vector4[] ax)
        {
            if (!On) { mouths = new Vector4[0]; ax = new Vector4[0]; Count = 0; return; }
            if (!ReferenceEquals(m, _m)) Index(m);
            var e = Vector3D.Normalize(eye); int n = 0;
            for (int q = 0; q < _mouth.Length; q++)
            {
                double d2 = (m.Nodes[_mouth[q]].Dir - e).LengthSquared();
                if (n < Max) { _d2[n] = d2; _pick[n] = q; n++; continue; }
                int worst = 0; for (int i = 1; i < Max; i++) if (_d2[i] > _d2[worst]) worst = i;
                if (d2 < _d2[worst]) { _d2[worst] = d2; _pick[worst] = q; }
            }
            mouths = new Vector4[n]; ax = new Vector4[n];
            for (int i = 0; i < n; i++)
            {
                var nd = m.Nodes[_mouth[_pick[i]]]; var h = _head[_pick[i]];
                mouths[i] = new Vector4((float)nd.Dir.X, (float)nd.Dir.Y, (float)nd.Dir.Z, (float)Math.Max(1, nd.Width * k));
                ax[i] = new Vector4((float)h.X, (float)h.Y, (float)h.Z, 1);
            }
            Count = n;
        }

        /// <summary>Every mouth and its heading.</summary>
        static void Index(Manifest m)
        {
            _m = m; var mouth = new List<int>(); var heads = new List<Vector3D>(); var best = new Dictionary<int, int>();
            for (int i = 0; i < m.Nodes.Length; i++)
            {
                int d = m.Nodes[i].Down; if (d < 0) continue; int b;
                if (!best.TryGetValue(d, out b) || m.Nodes[i].Q > m.Nodes[b].Q) best[d] = i;
            }
            int sea = 0, lake = 0;
            for (int i = 0; i < m.Nodes.Length; i++)
            {
                int d = m.Nodes[i].Down; if (d >= 0) continue; int u; var nd = m.Nodes[i].Dir; Vector3D h;
                // the heading: from the node upstream; a river of one node (a short coastal stream): toward the body round it (16 points 300 m out)
                if (best.TryGetValue(i, out u)) h = nd - m.Nodes[u].Dir;
                else
                {
                    var a = Vector3D.CalculatePerpendicularVector(nd); var b = Vector3D.Cross(nd, a); h = Vector3D.Zero;
                    for (int q = 0; q < 16; q++) { double t = q * Math.PI / 8; var o = a * Math.Cos(t) + b * Math.Sin(t); var p = Vector3D.Normalize(nd + o * (300 / (m.R > 1000 ? m.R : !double.IsNaN(m.SeaRadius) && m.SeaRadius > 1000 ? m.SeaRadius : 60000.0))); if (d == -1 ? m.Ocean(p) : m.LakeAt(p) == -2 - d) h += o; }
                }
                h -= nd * Vector3D.Dot(h, nd); if (h.LengthSquared() < 1e-18) continue; h.Normalize();
                if (d == -1) sea++; else lake++;
                mouth.Add(i); heads.Add(h);
            }
            _mouth = mouth.ToArray(); _head = heads.ToArray();
            Note = _mouth.Length + " river mouths (" + sea + " into the sea, " + lake + " into lakes)";
        }
    }
}
