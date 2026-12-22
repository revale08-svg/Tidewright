// HOPELESS WORLDS SHARED SOURCE: compiled into BOTH Hopeless Hydro and Hopeless Water, and kept byte-identical in both trees
// (Hydro's src/worlds is the master; Water's build refuses to compile a copy that differs). Owner, 2026-10-21: Water gets every
// liquid kind Hydro has. Namespace HopelessWorlds; it logs through WLog, which each plugin points at its own log.
// UNDER A LIQUID THAT IS NOT WATER (2026-10-21; moved here from Hydro's HydroSession.Fog in stage 3, so a swimmer in Water's
// methane sea or bloom lake sees what one in Hydro's does). Under water both plugins use the patched per-channel fog
// (FogShader); under methane and the bloom the engine's own fog, untagged (the per-channel fog decodes the water's hue and
// must not fire there):
//   methane  the shader's HW_K_CH4 0.15 /m (GAMEPLAY: Titan amber, the owner's choice), HW_BODY_CH4's tea-amber hue 1 : 0.47 : 0.12
//   bloom    the shader's HW_K_BLOOM 1.0 /m (GAMEPLAY: a dense bloom, the bed gone within a metre or two), its green-brown
//            hue (HW_BODY_BLOOM 0.020 : 0.034 : 0.012, taken 0.59 : 1 : 0.35)
// both 0.10 bright at noon, darker with depth at a third of the liquid's rate (CHOSEN); the sun dimmed by the same cloud
// (UnderwaterModel.SunLeft with the liquid's K and a floor of 0.30).
using System;
using VRageMath;

namespace HopelessWorlds
{
    internal static class LiquidFog
    {
        internal const double MethaneK = 0.15;
        internal const double BloomK = 1.0;
        internal const double SunFloor = 0.30;

        /// <summary>The engine fog under methane or the bloom (false for water, whose fog is FogShader's): its colour and density,
        /// and the extinction the sun is dimmed by. day: 0.05 (night) to 1; immersion: how much of the view is in it (0..1);
        /// submerged: 1 - exp(-depth / 2).</summary>
        internal static bool Plain(byte kind, double depth, double day, double immersion, double submerged, out Vector3 colour, out float density, out double sunK)
        {
            colour = Vector3.Zero; density = 0; sunK = 0;
            double k; float r, g, b;
            if (kind == Liquids.BloomKind) { k = BloomK; r = 0.59f; g = 1.0f; b = 0.35f; }
            else if (kind == Liquids.MethaneKind) { k = MethaneK; r = 1.0f; g = 0.47f; b = 0.12f; }
            else return false;
            double mb = 0.10 * day * Math.Exp(-Math.Max(0, depth) * k / 3 * immersion);
            colour = new Vector3((float)(mb * r), (float)(mb * g), (float)(mb * b));
            density = (float)(Math.Round((k + .006 * submerged * immersion) * 1000) / 1000);
            sunK = k;
            return true;
        }
    }
}
