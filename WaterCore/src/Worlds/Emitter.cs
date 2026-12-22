// HOPELESS WORLDS SHARED SOURCE: compiled into BOTH Hopeless Hydro and Hopeless Water, and kept byte-identical in both trees
// (Hydro's src/worlds is the master; Water's build refuses to compile a copy that differs). Owner, 2026-10-21: Water gets every
// liquid kind Hydro has. Namespace HopelessWorlds; it logs through WLog, which each plugin points at its own log.
// THE WATER TRIANGLE (2026-10-21): what one triangle of water sends the water shader (BillboardWater.hlsli), in one place, so
// Hopeless Hydro (rivers, small lakes) and Hopeless Water (the sea, big lakes) draw with the same bytes. Moved verbatim out of
// Hydro's HydroSession.Emit (0.9.0-0.13.0):
//   UV0..2        the corners' surface slopes in the triangle's tangent frame (Look.Slope)
//   Normal0       the local up and the mesh's cell size in metres (Look.CellCode)
//   Color         encoding 2 (2026-10-21, Revale's visual22-43): r the wave variance this water's own sea has (Look.VarCode),
//                 g the still-water plane for crest foam (Look.StillPlane; Look.NoCrest), b the debug mask, a its depth
//   AlphaCutout   the wind, in the shared phase frame (Look.WindCode)
//   Reflectivity  the current through the triangle and the rain (Look.FlowCode, Look.WithRain)
//   SoftParticleDistanceScale  the shared wave phase (Look.PhaseCode)
//   Material      one per liquid (water, methane, bloom); its AlphaSaturation carries the moon code and the liquid
using System;
using VRage.Utils;
using VRageMath;
using VRageRender;

namespace HopelessWorlds
{
    internal static class Emitter
    {
        static MyStringId _water, _methane, _bloom; static string _for;
        /// <summary>The surface material for a liquid. Names carry the host's prefix, so they are made on first use (after
        /// the host set it), not when the type loads.</summary>
        internal static MyStringId Material(byte kind)
        {
            if (_for != WLog.Prefix)
            {
                _water = MyStringId.GetOrCompute(Look.MaterialName); _methane = MyStringId.GetOrCompute(Look.MethaneMaterialName);
                _bloom = MyStringId.GetOrCompute(Look.BloomMaterialName); _for = WLog.Prefix;
            }
            return kind == Liquids.MethaneKind ? _methane : kind == Liquids.BloomKind ? _bloom : _water;
        }

        /// <summary>Normal0 for a cell: metres (Hydro, cell >= 0) or minus a projected grid's angle per cell (Water).</summary>
        internal static Vector3 CellNormal(Vector3 up, double cell) { return cell >= 0 ? Look.CellCode(up, cell) : Look.AngleCode(up, -cell); }

        /// <summary>A liquid whose material the renderer has not defined yet is drawn as water meanwhile.</summary>
        internal static byte Drawable(byte kind)
        {
            return kind != Liquids.WaterKind && !RenderHook.TransparentReady(Look.MaterialNameFor(kind)) ? Liquids.WaterKind : kind;
        }

        /// <summary>One water triangle: corners and their surface normals, the local up, the wave variance, depth (m), the
        /// current (world m/s), the mesh's cell (m; negative: minus a projected grid's angle per cell), the wind and phase
        /// frame, the rain level and the liquid. 'still' is the still-water plane (Look.StillPlane) or Look.NoCrest.</summary>
        /// <summary>0.14.0: when a water triangle was last sent by EITHER plugin (SceneRefraction, in whichever owns the shader, copies
        /// the scene only while water is drawn). One int in the AppDomain, shared by both assemblies' copies of this code.</summary>
        const string DrawnKey = "HopelessWorlds.Drawn/1";
        static int[] _drawn;
        static int[] DrawnBox
        {
            get
            {
                if (_drawn != null) return _drawn;
                var box = AppDomain.CurrentDomain.GetData(DrawnKey) as int[];
                if (box == null) { box = new[] { int.MinValue }; AppDomain.CurrentDomain.SetData(DrawnKey, box); box = AppDomain.CurrentDomain.GetData(DrawnKey) as int[] ?? box; }
                return _drawn = box;
            }
        }
        internal static bool DrawnRecently { get { int t = DrawnBox[0]; return t != int.MinValue && unchecked(Environment.TickCount - t) < 1000; } }

        internal static void Tri(Vector3D eye, Vector3D pa, Vector3D pb, Vector3D pc, Vector3 na, Vector3 nb, Vector3 nc, Vector3 up,
                                 Vector3 var, float still, float depth, Vector3 flow, double cell, Vector3 wind, Vector3 phaseUp, float phase, int rain, byte kind,
                                 float optic = -2f)   // 2026-11-03 (0.10.2): optic >= 0 -- a room sheet's water type (1000 + code in Color.b)
        {
            Vector3D mid = (pa + pb + pc) / 3.0;
            Vector3 t1, t2; Look.Frame(up, out t1, out t2);
            MyTriangleBillboard bb;
            MyRenderProxy.TriangleBillboardsPoolWrite.AllocateOrCreate(out bb);
            bb.UV0 = Look.Slope(na, up, t1, t2);
            bb.UV1 = Look.Slope(nb, up, t1, t2);
            bb.UV2 = Look.Slope(nc, up, t1, t2);
            // 0.9.1: metres, the same for every triangle of a level (Hydro); 2026-10-21: a negative cell is a projected grid's
            // angle per cell (Hopeless Water), the shader multiplying it by each pixel's range (Look.AngleCode)
            bb.Normal0 = CellNormal(up, cell);
            bb.Color = new Vector4(Look.VarCode(var), still, optic >= -0.5f ? 1000f + optic : Look.MaskCode, depth);   // encoding 2
            bb.AlphaCutout = Look.WindCode(wind, phaseUp);        // 0.9.0: in the region's one phase frame
            bb.BlendType = MyBillboard.BlendTypeEnum.Standard;
            bb.Position0 = pa; bb.Position1 = pb; bb.Position2 = pc; bb.Position3 = pa;
            bb.DistanceSquared = (float)Vector3D.DistanceSquared(eye, mid);
            bb.Material = Material(kind);                         // 2026-10-21: each liquid its own material
            bb.ColorIntensity = 1f;
            bb.CustomViewProjection = -1;
            // The current through this triangle (Star Citizen draws a river as its sea with the flow through it).
            bb.Reflectivity = Look.WithRain(Look.FlowCode(flow, phaseUp), rain);   // 0.9.2: + the rain
            bb.SoftParticleDistanceScale = phase;                 // the shared phase frame (Revale's visual1; Look.PhaseCode)
            bb.ParentID = uint.MaxValue;
            bb.LocalType = MyBillboard.LocalTypeEnum.Custom;
            MyRenderProxy.AddBillboard(bb);
            DrawnBox[0] = Environment.TickCount;
        }

        /// <summary>2026-11-10 (task #109): the same triangle for Hydro's own GPU program (HopelessWater.GpuHydro), with the current at each
        /// corner (fa, fb, fc) instead of one for the triangle. The codes are Tri's, field for field (GpuShader's HW_GpuBd reads them back
        /// as the billboard's): Color, (custom projection -1, Reflectivity, the liquid's AlphaSaturation, AlphaCutout), (Normal0, the phase).</summary>
        internal static void TriGpu(Vector3D pa, Vector3D pb, Vector3D pc, Vector3 na, Vector3 nb, Vector3 nc, Vector3 up,
                                    Vector3 var, float still, float depth, Vector3 flow, Vector3 fa, Vector3 fb, Vector3 fc, double cell, Vector3 wind, Vector3 phaseUp, float phase, int rain, byte kind)
        {
            Vector3 t1, t2; Look.Frame(up, out t1, out t2);
            var bd0 = new Vector4(Look.VarCode(var), still, Look.MaskCode, depth);
            var bd1 = new Vector4(-1f, Look.WithRain(Look.FlowCode(flow, phaseUp), rain), HopelessWater.GpuData.LiquidCode(kind, MoonLight.Code), Look.WindCode(wind, phaseUp));
            var bd2 = new Vector4(CellNormal(up, cell), phase);
            HopelessWater.GpuHydro.Add(pa, pb, pc, Look.Slope(na, up, t1, t2), Look.Slope(nb, up, t1, t2), Look.Slope(nc, up, t1, t2), fa, fb, fc, bd0, bd1, bd2);
            DrawnBox[0] = Environment.TickCount;
        }
    }
}
