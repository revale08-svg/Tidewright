// WHAT A WATER TRIANGLE CARRIES TO THE GPU (BillboardWater.hlsli reads it back). Game-free, and each
// encode has its decode here so the offline checks hold the two sides together.
//
//   normal       the lake's up, x (1 + the projected grid's angle per cell): the drawn cell is range x angle
//                per pixel, so the roughness is smooth across the lake (0.6.1; 0.6.0 sent one value per triangle)
//   texcoord     per corner: the mesh's slope there, in the frame Frame(up) -- interpolated by the GPU,
//                so the normal is smooth across the triangle instead of one per triangle
//   Color        rgb: log10 of the slope variance a mesh cannot show at cells of 0.5, 3, 18 m (the same for every
//                triangle of a lake); a: camera-relative still-water tangent plane for mesh-height crest foam
//   AlphaCutout  -1 - (the wind's direction in Frame(up), as a fraction of a turn): the marker that
//                sends the triangle down the water branch, and the direction its fine waves run
using System;
using VRageMath;

namespace HopelessWater
{
    internal static class SurfaceGpu
    {
        internal static readonly double[] SampleCells = { 0.5, 3.0, 18.0 };
        // Render diagnostic mask. Bits 0..4 respectively hide
        // crest foam, direct glints, the environment probe, scene refraction,
        // and pixel-only normal detail. Packed in Color.r away from its log
        // variance range so no renderer layout or shader variant changes.
        internal static int DebugMask;

        /// <summary>HW_Frame in BillboardWater.hlsli: a tangent frame made from 'up' alone.</summary>
        internal static void Frame(Vector3 up, out Vector3 t1, out Vector3 t2)
        {
            Vector3 a = Math.Abs(up.Z) < 0.9f ? new Vector3(0, 0, 1) : new Vector3(1, 0, 0);
            t1 = Vector3.Normalize(Vector3.Cross(up, a));
            t2 = Vector3.Cross(up, t1);
        }

        /// <summary>The slope (dh/dt1, dh/dt2) of a surface with normal n, about 'up'.</summary>
        internal static Vector2 Slope(Vector3 n, Vector3 up, Vector3 t1, Vector3 t2)
        {
            float nu = Math.Max(1e-3f, Vector3.Dot(n, up));
            return new Vector2(-Vector3.Dot(n, t1) / nu, -Vector3.Dot(n, t2) / nu);
        }

        /// <summary>The normal the shader rebuilds from a slope: normalize(up - t1 gx - t2 gy).</summary>
        internal static Vector3 Normal(Vector2 g, Vector3 up, Vector3 t1, Vector3 t2)
        {
            return Vector3.Normalize(up - t1 * g.X - t2 * g.Y);
        }

        internal static Vector3 NormalCode(Vector3 up, double cellAngle) { return up * (float)(1 + Math.Max(1e-5, cellAngle)); }
        internal static double DecodeCellAngle(Vector3 code) { return Math.Max(1e-5, code.Length() - 1); }

        /// <summary>Camera-relative still-water plane along the triangle's up vector. The pixel shader
        /// subtracts this from its interpolated mesh position to recover the actual raised height.</summary>
        internal static float StillPlane(Vector3D centre, double radius, Vector3D eye, Vector3 up)
        {
            Vector3D axis = (Vector3D)up;
            return (float)Vector3D.Dot(centre + axis * radius - eye, axis);
        }

        /// <summary>The lake's roughness for the GPU: log10 of the unresolved slope variance at 0.5, 3 and 18 m cells.</summary>
        internal static Vector3 VarSamples(WaveSet w)
        {
            return new Vector3((float)Math.Log10(w.UnresolvedSlopeVar(SampleCells[0], 1.0)), (float)Math.Log10(w.UnresolvedSlopeVar(SampleCells[1], 1.0)), (float)Math.Log10(w.UnresolvedSlopeVar(SampleCells[2], 1.0)));
        }

        /// <summary>HW_MeshVar in BillboardWater.hlsli, the same arithmetic.</summary>
        internal static double MeshVar(Vector3 lv, double cell)
        {
            double x = Math.Min(2, Math.Max(0, Math.Log(Math.Max(cell, 1e-3) / 0.5) / Math.Log(6.0)));
            double l = x < 1 ? lv.X + (lv.Y - lv.X) * x : lv.Y + (lv.Z - lv.Y) * (x - 1);
            return Math.Max(0.002, Math.Pow(10, l));
        }

        /// <summary>The wind (a world direction along the water) as the AlphaCutout marker.</summary>
        internal static float WindCode(Vector3 windWorld, Vector3 up)
        {
            Vector3 t1, t2; Frame(up, out t1, out t2);
            double a = Math.Atan2(Vector3.Dot(windWorld, t2), Vector3.Dot(windWorld, t1));
            double frac = a / (2 * Math.PI); frac -= Math.Floor(frac);
            return (float)(-1 - frac * 0.999);
        }

        /// <summary>The wind direction the shader reads back, as an angle in Frame(up).</summary>
        internal static double DecodeWind(float code) { return (-code - 1) * 2 * Math.PI; }
    }
}
