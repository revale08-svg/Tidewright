// The playtest sea draws through RevRenderBus instead of its own Harmony prefixes.
// The bus is the one patch on the atmosphere pass and the billboard pass. Water reserves the
// registers it binds, so a later plugin cannot take them and water cannot clear a register it does not own.
using System;
using RevRenderBus;

namespace HopelessWater
{
    static class WaterRenderBus
    {
        internal const string Owner = "Waters";
        internal static bool On;

        internal static bool TryAttach(Action<string> log)
        {
            if (!RenderBus.Init(Owner, log)) return false;
            Reserve();
            RenderBus.RegisterPass(
                "Waters.Sea", Owner, RenderStage.BeforeAtmosphere, 100,
                PassNeeds.NonMsaa | PassNeeds.WriteDepth | PassNeeds.WriteLBuffer
                    | PassNeeds.ReadSceneCopy | PassNeeds.ReadDepthCopy | PassNeeds.RestoreCascadeCbOld,
                GpuWater.BusBeforeAtmosphere);
            RenderBus.RegisterPass(
                "Waters.BillboardFallback", Owner, RenderStage.AfterBillboards, 100,
                PassNeeds.None,
                GpuWater.BusAfterBillboards);
#if !TIDEWRIGHT_HEADLESS
            RenderBus.RegisterPass(
                "Waters.UnderwaterEnv", Owner, RenderStage.AfterTransparent, 18,
                PassNeeds.NonMsaa | PassNeeds.ReadSceneCopy | PassNeeds.ReadDepthCopy | PassNeeds.WriteLBuffer,
                UnderwaterEnvironmentPass.Draw, 3);
            UnderwaterEnvironmentPass.StartPrecompile();
            try
            {
                RenderBus.RegisterLifetime(Owner,
                    (w, h) => { GpuWater.ResolutionChanged(w, h); UnderwaterEnvironmentPass.ResolutionChanged(w, h); },
                    () => { GpuWater.DeviceEnding(); UnderwaterEnvironmentPass.DeviceEnding(); });
            }
            catch (Exception ex) { log?.Invoke("gpu water: optional lifetime callbacks unavailable: " + ex.Message); }
            // v0.2.4: composable shader patches so Waters.Fog runs AFTER RevRenderEngine's patches
            try
            {
                RenderBus.RegisterShaderPatch("Waters.FogPerChannel", Owner, 55,
                    ShaderStageFilter.Pixel, "Lighting/Fog.hlsli",
                    (rel, src) => HopelessWorlds.FogShader.PatchFogInclude(src));
                RenderBus.RegisterShaderPatch("Waters.LightDirFogWater", Owner, 60,
                    ShaderStageFilter.Pixel, "Lighting/LightDir.hlsl",
                    (rel, src) => HopelessWorlds.FogShader.PatchLightDir(src));
                RenderBus.RegisterShaderPatch("Waters.AtmosphereUnderwaterGate", Owner, 60,
                    ShaderStageFilter.Pixel, "Transparent/Atmosphere/AtmosphereGBuffer.hlsl",
                    (rel, src) => HopelessWorlds.FogShader.PatchAtmosphereGBuffer(src));
                RenderBus.RegisterShaderPatch("Waters.HideDistantVoxelSingle", Owner, 60,
                    ShaderStageFilter.Pixel, "Geometry/Materials/TriplanarSingle/Pixel.hlsl",
                    (rel, src) => HopelessWorlds.FogShader.PatchHideDistantVoxel(src));
                RenderBus.RegisterShaderPatch("Waters.HideDistantVoxelMulti", Owner, 60,
                    ShaderStageFilter.Pixel, "Geometry/Materials/TriplanarMulti/Pixel.hlsl",
                    (rel, src) => HopelessWorlds.FogShader.PatchHideDistantVoxel(src));
                HopelessWorlds.FogShader.BusOwned = true;
                if (log != null) log("gpu water: fog shader patches registered on RevRenderBus (FogShader.BusOwned=true)");
            }
            catch (Exception ex)
            {
                if (log != null) log("gpu water: fog shader patch registration failed (standalone fallback): " + ex.Message);
            }
#endif
            On = true;
            if (log != null) log("gpu water: the sea is on RevRenderBus (atmosphere order 100, billboard fallback order 100, underwater env order 18)");
            return true;
        }

        internal static void Trace(string stage, string label)
        {
#if !TIDEWRIGHT_HEADLESS
            try { RenderBus.RecordBreadcrumb(Owner, stage, label); }
            catch (Exception) { } // Diagnostics must never interrupt drawing or cleanup.
#endif
        }

        internal static void Detach()
        {
            if (!On) return;
            On = false;
            HopelessWorlds.FogShader.BusOwned = false;
            UnderwaterEnvironmentPass.DeviceEnding();
            RenderBus.UnregisterOwner(Owner);
        }

        static void Reserve()
        {
            int[] srv = new[]
            {
                GpuShader.OceanSlot, GpuShader.LakeSlot, GpuShader.TileGroundSlot, GpuShader.TileWetSlot,
                GpuShader.PatchSlot, GpuShader.FftSlot, GpuShader.LeanSlot, GpuShader.WakeSlot,
                GpuShader.OwnSlot, GpuShader.SurfSlot, GpuShader.RiverSlot, 53, 54, 55, GpuShader.WakeHullSlot,
                GpuShader.FineIdxSlot, GpuShader.FineAtlasSlot, GpuShader.ShoreFieldSlot
            };
            for (int i = 0; i < srv.Length; i++)
            {
                RenderBus.ReserveSlot(Owner, SlotStage.Vertex, SlotKind.Srv, srv[i], "water");
                RenderBus.ReserveSlot(Owner, SlotStage.Pixel, SlotKind.Srv, srv[i], "water");
            }
            RenderBus.ReserveSlot(Owner, SlotStage.Pixel, SlotKind.Srv, GpuShader.CoastSlot, "water coast field");
            RenderBus.ReserveSlot(Owner, SlotStage.Pixel, SlotKind.Srv, GpuShader.FoamTexSlot, "water cellular foam");
            RenderBus.ReserveSlot(Owner, SlotStage.Pixel, SlotKind.Srv, GridWaterMask.Slot, "dry hull mask");
            RenderBus.ReserveSlot(Owner, SlotStage.Compute, SlotKind.Srv, GpuShader.FftSlot, "water fft");
            RenderBus.ReserveSlot(Owner, SlotStage.Vertex, SlotKind.Cb, GpuShader.CbSlot, "water constants");
            RenderBus.ReserveSlot(Owner, SlotStage.Pixel, SlotKind.Cb, GpuShader.CbSlot, "water constants");
            RenderBus.ReserveSlot(Owner, SlotStage.Vertex, SlotKind.Cb, GpuShader.WakeCbSlot, "wake constants");
            RenderBus.ReserveSlot(Owner, SlotStage.Pixel, SlotKind.Cb, GpuShader.WakeCbSlot, "wake constants");
            RenderBus.ReserveSlot(Owner, SlotStage.Pixel, SlotKind.Sampler, GpuShader.LeanSampler, "lean sampler");
            RenderBus.ReserveSlot(Owner, SlotStage.Pixel, SlotKind.Sampler, HopelessWorlds.Pixels.ShadowSamplerSlot, "water shadow comparison");
            // The engine's scene copy. Water binds it for one pass and clears only its own claim.
            RenderBus.ReserveSlot(Owner, SlotStage.Pixel, SlotKind.Srv, 3, "lit scene copy", true);
            RenderBus.ReserveSlot(Owner, SlotStage.Pixel, SlotKind.Srv, 1, "depth copy", true);
        }
    }
}
