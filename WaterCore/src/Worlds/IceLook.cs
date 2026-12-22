// HOPELESS WORLDS SHARED SOURCE: compiled into BOTH Hopeless Hydro and Hopeless Water, and kept byte-identical in both trees
// (Hydro's src/worlds is the master; Water's build refuses to compile a copy that differs). Owner, 2026-10-21: Water gets every
// liquid kind Hydro has. Namespace HopelessWorlds; it logs through WLog, which each plugin points at its own log.
// THE ICE AS DRAWN (2026-10-21; moved here from Hydro's Ice.cs in stage 3 so Water's sea ice is the same sheet): a triangle over a
// water triangle, its corners raised to the ice's top (the freeboard: IceModel), the thickness and the snow on it to the shader's
// ice branch (marker -7.75, between the wash at -7 and the caustics below -8).
using System;
using VRageMath;

namespace HopelessWorlds
{
    internal static class IceLook
    {
        internal const float Marker = -7.75f;
        /// <summary>The thickness from which the shader draws the ice opaque (HW_IcePixel: alpha 0.30 + 0.70 h / 0.12): over it the
        /// water under the ice is not drawn (it cannot be seen, and the engine draws 32,768 billboards a frame for everything).</summary>
        internal const double Opaque = 0.12;
        internal static long Drawn;

        /// <summary>An ice triangle over a water triangle: corners pa..pc with their ups ua..uc and ice ha..hc (m), on water of
        /// waterDensity kg/m^3 (fresh 1000, the sea 1025); snow 0..1 lying on it; mat the liquid's material.</summary>
        internal static void Tri(Vector3D eye, Vector3D pa, Vector3D pb, Vector3D pc, Vector3 ua, Vector3 ub, Vector3 uc, double ha, double hb, double hc, double snow, VRage.Utils.MyStringId mat, double waterDensity)
        {
            Tri(eye, pa, pb, pc, ua, ub, uc, ha, hb, hc, snow, 0, mat, waterDensity);
        }
        /// <summary>2026-10-29 rot 0..1: how far spring has candled the ice (IceSeason, our own seasons): the shader turns it grey, dull and
        /// wet (Color.g) and the snow on it goes.</summary>
        internal static void Tri(Vector3D eye, Vector3D pa, Vector3D pb, Vector3D pc, Vector3 ua, Vector3 ub, Vector3 uc, double ha, double hb, double hc, double snow, double rot, VRage.Utils.MyStringId mat, double waterDensity)
        {
            double h = (ha + hb + hc) / 3; if (h < IceModel.MinShow) return;
            pa += (Vector3D)ua * IceModel.Freeboard(ha, waterDensity); pb += (Vector3D)ub * IceModel.Freeboard(hb, waterDensity); pc += (Vector3D)uc * IceModel.Freeboard(hc, waterDensity);
            Vector3D mid = (pa + pb + pc) / 3.0;
            VRageRender.MyTriangleBillboard bb;
            VRageRender.MyRenderProxy.TriangleBillboardsPoolWrite.AllocateOrCreate(out bb);
            bb.Position0 = pa; bb.Position1 = pb; bb.Position2 = pc; bb.Position3 = pa;
            bb.UV0 = bb.UV1 = bb.UV2 = Vector2.Zero;
            bb.Normal0 = Vector3.Normalize(ua + ub + uc);
            bb.Color = new Vector4((float)snow, (float)Math.Max(0, Math.Min(1, rot)), 0, (float)h);
            bb.AlphaCutout = Marker;
            bb.Reflectivity = 0f; bb.SoftParticleDistanceScale = 1f;
            bb.BlendType = VRageRender.MyBillboard.BlendTypeEnum.Standard;
            bb.Material = mat; bb.ColorIntensity = 1f;
            bb.CustomViewProjection = -1; bb.ParentID = uint.MaxValue;
            bb.LocalType = VRageRender.MyBillboard.LocalTypeEnum.Custom;
            bb.DistanceSquared = (float)Vector3D.DistanceSquared(eye, mid) * 0.999f;
            VRageRender.MyRenderProxy.AddBillboard(bb);
            Drawn++;
        }

        /// <summary>The cover a body keeps where its climate's mean is below its freezing point (IceModel.Initial; the far sea's
        /// rule, FarWater.FarIce): none on a liquid whose solid sinks (methane). tf: the sea's -1.92 C where it is salt, else the
        /// liquid's own.</summary>
        internal static double Cover(byte kind, bool salt, double meanC, double depth)
        {
            if (!IceModel.Enabled) return 0;                       // ice given up for now (IceModel.Enabled)
            var L = Liquids.Of(kind);
            if (!L.FloatingIce) return 0;
            double tf = salt ? IceModel.SeaFreeze : L.FreezeC;
            return IceModel.Initial(meanC, tf, Math.Max(0.1, depth));
        }
    }
}
