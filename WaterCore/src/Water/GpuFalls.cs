// WATERFALLS ON THE GPU (2026-11-10, task #107). Hydro (Falls.cs) lets its water spill over a lip into Water's body and publishes each
// lip with the nappe's path ("HopelessHydro.Falls/1", Partner.FallsOf). This packs one HW_Fall a lip for the waterfall's own shader
// (shaders/water/Waterfall.hlsl, Overlord 2026-11-10: "You will have to create a new shader for it"), drawn by GpuWater after the
// rivers. World space: the same in third person as in first.
//
// PER LIP: the path's 9 points and the fall so far at each; the brink speed V_b = q / y_b, y_b = 0.715 (q^2/g)^(1/3) (Rouse 1936);
// the break-up length L_b = 6 q^0.32 (Horeni 1956); the lateral spread's 2 phi sqrt(h0) (Castillo et al., IAHR, eq. 8, 9, 12, 16:
// Tu = q^0.43 / IC, IC = 14.95 g^0.5 / (K^1.22 Cd^0.19), K = 0.6 (the middle of the 0.40-0.80 they give for nappes), Cd = 2.1,
// h0 = 2 h, h the head over the lip from q (the weir Hydro spills by: q = 1.705 h^1.5), phi = 1.07 Tu); where the path left the free
// fall for the rock face (the cascade).
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using VRageMath;

namespace HopelessWater
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct GpuFall
    {
        internal Vector4 P0, P1, P2, P3, P4, P5, P6, P7, P8;   // the centre line from the planet's centre; w: the fall so far (m)
        internal Vector4 Side, Outw, Up, Prm, Rock;            // Waterfall.hlsl's HW_Fall, field for field
    }

    internal static class GpuFalls
    {
        internal const string Key = "HopelessHydro.Falls/1";
        internal const int Points = 9, Mist = 8, Foam = 8, VertsPerLip = 6 * (Points - 1) + 6 * (Mist + Foam), MaxLips = 256;   // Waterfall.hlsl: SHEET_V, MIST, FOAM
        internal const double K = 0.6, Cd = 2.1, Air0 = 0.2;   // Castillo's nappe K and C_d; the lip's own air (CHOSEN)
        internal static bool On = true;                         // Lab before/after switch only
        internal static Func<double[]> TestLips;                // the Lab: its own region's lips (Partner.FallsOf)
        internal static string Note = "none";
        internal static int Lips, OnRock; internal static double MaxDrop, MaxQ, MaxBreakUp, MaxSpread;
        static Func<double[]> _get; static int _age = 1000;

        static double[] Get()
        {
            if (TestLips != null) return TestLips();
            if (++_age >= 120) { _age = 0; try { _get = AppDomain.CurrentDomain.GetData(Key) as Func<double[]>; } catch (Exception) { _get = null; } }
            return _get != null ? _get() : null;
        }

        internal static GpuFall[] Frame()
        {
            Lips = 0; OnRock = 0; MaxDrop = 0; MaxQ = 0; MaxBreakUp = 0; MaxSpread = 0;
            if (!On) { Note = "off"; return new GpuFall[0]; }
            double[] v;
            try { v = Get(); } catch (Exception ex) { Note = "Hydro's lips failed: " + ex.Message; return new GpuFall[0]; }
            if (v == null || v.Length < 4) { Note = "no lips"; return new GpuFall[0]; }
            double dx = v[0], g = v[1] > 0.1 ? v[1] : 9.81; int S = (int)v[2];
            if (S + 1 != Points) { Note = "Hydro's path has " + (S + 1) + " points, the shader " + Points; return new GpuFall[0]; }
            int per = 9 + 3 * Points, n = Math.Min(MaxLips, (v.Length - 3) / per);   // 2026-11-10 + the pool's depth at the foot
            var list = new List<GpuFall>(n);
            double ic = 14.95 * Math.Sqrt(g) / (Math.Pow(K, 1.22) * Math.Pow(Cd, 0.19));
            var pts = new Vector4[Points];
            for (int L = 0; L < n; L++)
            {
                int k = 3 + per * L;
                var ow = new Vector3D(v[k], v[k + 1], v[k + 2]); var up = new Vector3D(v[k + 3], v[k + 4], v[k + 5]);
                double q = v[k + 6], H = v[k + 7], pool = v[k + 8];
                if (H <= 0.05 || q <= 0) continue;
                double yb = 0.715 * Math.Pow(q * q / g, 1.0 / 3.0), vb = q / Math.Max(1e-4, yb);
                double Lb = 6 * Math.Pow(q, 0.32);
                double h = Math.Pow(q / 1.705, 2.0 / 3.0), h0 = 2 * h, tu = Math.Pow(q, 0.43) / ic, phi = 1.07 * tu, spread = 2 * phi * Math.Sqrt(h0);
                var p0 = new Vector3D(v[k + 9], v[k + 10], v[k + 11]);
                double zRock = 1e9;
                for (int s = 0; s < Points; s++)
                {
                    var p = new Vector3D(v[k + 9 + 3 * s], v[k + 10 + 3 * s], v[k + 11 + 3 * s]);
                    double z = Math.Max(0, Vector3D.Dot(p0 - p, up)), x = Vector3D.Dot(p - p0, ow), xFree = vb * Math.Sqrt(2 * z / g);
                    if (zRock > 1e8 && x > xFree + 0.1) zRock = z;
                    pts[s] = new Vector4((float)p.X, (float)p.Y, (float)p.Z, (float)z);
                }
                var side = Vector3D.Normalize(Vector3D.Cross(up, ow));
                Lips++; if (zRock < 1e8) OnRock++;
                MaxDrop = Math.Max(MaxDrop, H); MaxQ = Math.Max(MaxQ, q); MaxBreakUp = Math.Max(MaxBreakUp, Lb); MaxSpread = Math.Max(MaxSpread, spread * (Math.Sqrt(H + h0) - Math.Sqrt(h0)));
                list.Add(new GpuFall
                {
                    P0 = pts[0], P1 = pts[1], P2 = pts[2], P3 = pts[3], P4 = pts[4], P5 = pts[5], P6 = pts[6], P7 = pts[7], P8 = pts[8],
                    Side = new Vector4((Vector3)side, (float)(dx * 0.5 + 0.02)),
                    Outw = new Vector4((Vector3)ow, (float)q),
                    Up = new Vector4((Vector3)up, (float)vb),
                    Prm = new Vector4((float)Lb, (float)H, (float)spread, (float)h0),
                    Rock = new Vector4((float)zRock, (float)g, (float)pool, 0),   // z: the plunge pool's depth at the foot (GpuDiffuse's falls)
                });
            }
            Note = Lips + " lips (" + OnRock + " down the rock face), drop up to " + MaxDrop.ToString("0.0") + " m, q up to " + MaxQ.ToString("0.000") + " m2/s, break-up length up to "
                 + MaxBreakUp.ToString("0.0") + " m, spread up to " + MaxSpread.ToString("0.00") + " m a side";
            return list.ToArray();
        }
    }
}
