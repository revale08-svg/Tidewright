// THE PLANET'S OWN SURFACE ALONG A COLUMN, WITHOUT BUILDING VOXELS (0.12.2)
//
// The voxels the game holds for a planet are written from MyPlanetShapeProvider.SignedDistanceLocal (Sandbox.Game IL, read
// 2026-10-20): sd = (r - radius - h) x normal.Z, h = GetValueForPositionInternal (the heightmap, every plugin's postfix on
// it -- GaianProphesy's shores, seams, rivers and sea floors) plus the surface detail. Along one column (a ray from the
// centre) h and the normal do not change, so the surface is where sd = 0: GetValueForPositionCacheless gives h at the
// column's texel, SignedDistanceLocal there gives what the detail adds. Two calls a column, where reading the column from
// the storage built every 32^3 voxel block around it (4-8 s a tile of 1024 columns with GaianProphesy's layers on).
using System;
using System.Reflection;
using HarmonyLib;
using Sandbox.Engine.Voxels;
using Sandbox.Engine.Voxels.Planet;
using Sandbox.Game.Entities;
using VRageMath;

namespace HopelessHydro
{
    internal static class ShapeSurface
    {
        delegate float CachelessFn(MyPlanetShapeProvider s, int face, ref Vector2 tc, out Vector3 n);
        delegate float SdFn(MyPlanetShapeProvider s, Vector3 p, float lod);
        delegate void TexFn(ref Vector3 p, out int face, out Vector2 tc);
        static CachelessFn s_cl; static SdFn s_sd; static TexFn s_tex; static MethodInfo s_prepare;
        public static string Why;

        /// <summary>A function: direction from the planet's centre -> the surface's radius less r0 (NaN: not known); null
        /// when the shape cannot be reached (Why says).</summary>
        public static Func<Vector3D, double> For(MyPlanet planet, double r0)
        {
            try
            {
                var st = planet.Storage as MyStorageBase;
                var prov = st == null ? null : st.DataProvider as MyPlanetStorageProvider;
                var shape = prov == null ? null : (MyPlanetShapeProvider)AccessTools.Property(typeof(MyPlanetStorageProvider), "Shape").GetValue(prov, null);
                if (shape == null) { Why = "the planet's storage has no shape provider"; return null; }
                if (s_cl == null)
                {
                    s_cl = (CachelessFn)Delegate.CreateDelegate(typeof(CachelessFn), AccessTools.Method(typeof(MyPlanetShapeProvider), "GetValueForPositionCacheless"));
                    s_sd = (SdFn)Delegate.CreateDelegate(typeof(SdFn), AccessTools.Method(typeof(MyPlanetShapeProvider), "SignedDistanceLocal", new[] { typeof(Vector3), typeof(float) }));
                    s_tex = (TexFn)Delegate.CreateDelegate(typeof(TexFn), AccessTools.Method(typeof(MyCubemapHelpers), "CalculateSampleTexcoord"));
                    s_prepare = AccessTools.Method(typeof(MyPlanetShapeProvider), "PrepareCache");
                }
                double radius = shape.Radius;
                return d =>
                {
                    s_prepare.Invoke(shape, null);                           // Keen's height cache is per thread
                    var p = new Vector3((float)(d.X * radius), (float)(d.Y * radius), (float)(d.Z * radius));
                    int face; Vector2 tc; s_tex(ref p, out face, out tc);
                    Vector3 n; float h = s_cl(shape, face, ref tc, out n);
                    if (float.IsNaN(h) || float.IsInfinity(h)) return double.NaN;
                    double rs = radius + h;
                    var q = new Vector3((float)(d.X * rs), (float)(d.Y * rs), (float)(d.Z * rs));
                    float sd = s_sd(shape, q, 1f);
                    if (!float.IsNaN(sd) && !float.IsInfinity(sd) && n.Z > 0.05f && Math.Abs(sd) < 8) rs -= sd / n.Z;
                    return rs - r0;
                };
            }
            catch (Exception ex) { Why = ex.GetType().Name + ": " + ex.Message; return null; }
        }
    }
}
