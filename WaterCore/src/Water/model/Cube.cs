// THE CUBE-SPHERE GRID, IN KEEN'S OWN CONVENTION (the same table as Gaian's gaian/grid.py, measured on Keen's maps
// and MyCubemapHelpers). A face of Res texels is CORNER-ALIGNED: texel (x = column, y = row) sits at
//     s = -1 + 2 x / (Res - 1),  t = -1 + 2 y / (Res - 1)
// and the face's cube point is
//     face   index  point          (Y is the polar axis: up = +Y = north)
//     front    0    (-s, -t, -1)
//     back     1    ( s, -t,  1)
//     left     2    ( 1, -t, -s)
//     right    3    (-1, -t,  s)
//     up       4    (-s,  1, -t)
//     down     5    ( s, -1, -t)
// Keen's texcoord is (x, y) / (Res - 1): GetValueForPositionInternal multiplies it by m_mapResolutionMinusOne.
using System;
using VRageMath;

namespace HopelessWater.Model
{
    internal static class Cube
    {
        public static readonly string[] Faces = { "front", "back", "left", "right", "up", "down" };

        /// <summary>Unit direction of face f at (s, t) in -1..1.</summary>
        public static Vector3D Dir(int f, double s, double t)
        {
            Vector3D p;
            switch (f)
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

        /// <summary>The face a direction lies on, and its (s, t) there (Gaian's grid.to_face_st).</summary>
        public static int ToFace(Vector3D d, out double s, out double t)
        {
            double ax = Math.Abs(d.X), ay = Math.Abs(d.Y), az = Math.Abs(d.Z);
            if (ax >= ay && ax >= az)
            {
                if (d.X > 0) { s = -d.Z / ax; t = -d.Y / ax; return 2; }
                s = d.Z / ax; t = -d.Y / ax; return 3;
            }
            if (ay >= az)
            {
                if (d.Y > 0) { s = -d.X / ay; t = -d.Z / ay; return 4; }
                s = d.X / ay; t = -d.Z / ay; return 5;
            }
            if (d.Z < 0) { s = -d.X / az; t = -d.Y / az; return 0; }
            s = d.X / az; t = -d.Y / az; return 1;
        }

        /// <summary>A direction's texel on face f's PLANE (the face forced; off the face it runs past 0..res-1).</summary>
        public static void OnFace(int f, Vector3D d, int res, out double x, out double y)
        {
            double s, t, a;
            switch (f)
            {
                case 0: a = -d.Z; s = -d.X / a; t = -d.Y / a; break;
                case 1: a = d.Z; s = d.X / a; t = -d.Y / a; break;
                case 2: a = d.X; s = -d.Z / a; t = -d.Y / a; break;
                case 3: a = -d.X; s = d.Z / a; t = -d.Y / a; break;
                case 4: a = d.Y; s = -d.X / a; t = -d.Z / a; break;
                default: a = -d.Y; s = d.X / a; t = -d.Z / a; break;
            }
            x = (s + 1) * (res - 1) * 0.5; y = (t + 1) * (res - 1) * 0.5;
        }

        public static Vector3D TexelDir(int f, double x, double y, int res)
        {
            return Dir(f, -1 + 2 * x / (res - 1), -1 + 2 * y / (res - 1));
        }

        /// <summary>The texel (fractional) a direction falls on.</summary>
        public static int ToTexel(Vector3D d, int res, out double x, out double y)
        {
            double s, t; int f = ToFace(d, out s, out t);
            x = (s + 1) * (res - 1) * 0.5; y = (t + 1) * (res - 1) * 0.5;
            return f;
        }

        /// <summary>Texel (f, x, y) possibly off the face (x or y outside 0..res-1, by a few texels): the texel it
        /// really is, by extending the face's plane and projecting onto the face that holds that direction.</summary>
        public static void Wrap(ref int f, ref int x, ref int y, int res)
        {
            if (x >= 0 && y >= 0 && x < res && y < res) return;
            Vector3D d = TexelDir(f, x, y, res);
            double fx, fy;
            f = ToTexel(d, res, out fx, out fy);
            x = Math.Max(0, Math.Min(res - 1, (int)Math.Round(fx)));
            y = Math.Max(0, Math.Min(res - 1, (int)Math.Round(fy)));
        }

        /// <summary>Ground length of one texel step along a row (hx) and a column (hy) at (x, y), metres, for a sphere of
        /// radius r: the gnomonic plane's own scale.</summary>
        public static void TexelSize(double x, double y, int res, double r, out double hx, out double hy)
        {
            double s = -1 + 2 * x / (res - 1), t = -1 + 2 * y / (res - 1);
            double q = 1 + s * s + t * t, k = r * (2.0 / (res - 1)) / q;
            hx = k * Math.Sqrt(1 + t * t); hy = k * Math.Sqrt(1 + s * s);
        }
    }
}
