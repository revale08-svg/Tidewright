// Wave 4D: RevRenderBus v0.3.2 consumers for t100 / t101 / t102 + NightSkyState.
// Packed into existing PS b12 (HW_Gpu tail). No new CB slot. Headless Torch compiles this file
// without calling v0.3.2-only RenderBus APIs (HopelessWater RevRenderBus has no shared-resource wire).
//
// Binding order is acquire -> validate (same device, live SRV, matching camera generation) -> bind, so a bag from another device
// or a cascade whose camera cannot be reconstructed never reaches the pixel stage. Unbind is one independent statement a slot.
using System;
using System.Runtime.InteropServices;
#if !TIDEWRIGHT_HEADLESS
using SharpDX.Direct3D11;
using RevRenderBus;
#endif
using VRageMath;

namespace HopelessWater
{
    internal static class GpuWave4
    {
        internal const int Float4Count = 11;
        internal const int FloatCount = Float4Count * 4;
        internal static volatile bool SsrEnabled = true;
        /// <summary>/water quality high: 12 godray steps instead of 8 (HW_Night4.y).</summary>
        internal static volatile bool HighQuality;

        /// <summary>The Wave 4D tail of HW_Gpu as the shader declares it (BillboardWater.hlsli HW_W4*; GpuShader.Gpu).</summary>
        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        internal struct CbTail
        {
            public Vector4 CSNear;     // originRelXY, halfSpan, texel
            public Vector4 CSFar;
            public Vector4 CSSun;      // sunDir.xyz, rBase
            public Vector4 CSE1;       // e1.xyz, enable
            public Vector4 CSE2;       // e2.xyz, horizonFade
            public Vector4 CSPlanet;   // planetCenterCamRel.xyz, camAltAboveBase
            public Vector4 HiZ;        // fullW, fullH, invW, invH
            public Vector4 Flags;      // x ssr, y octa t100, z hiz t101, w cloud t102
            public Vector4 Moon;       // moonDir.xyz, moonIllum
            public Vector4 Night;      // x sunElevRad, y godray steps, z ShoreCoat 0..1, w 1: NightSkyState was read
            public Vector4 PhaseAnchor; // camera minus a 4096 m-snapped double anchor (xyz, |.| <= 8192 m), w=1 valid
        }

        /// <summary>The whole buffer as the CPU uploads it: GpuData.HeadFloats of everything else, then the tail.</summary>
        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        internal struct CbImage
        {
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = GpuData.HeadFloats)] public float[] Head;
            public CbTail Tail;
        }

        /// <summary>Float index of HW_W4CSNear in the uploaded buffer, from the C# image's own layout.</summary>
        internal static readonly int Offset = (int)Marshal.OffsetOf(typeof(CbImage), "Tail") / 4;

        internal const string ShoreCoatStateKey = "RevaleWeather/ShoreCoatState";
        const int OceanMetaPrefixFloats = 7;
        internal const int OceanMetaFloats = 11; // 0..8 legacy prefix+swashPhase01/omega; 9=swashHighWaterM, 10=swashWetness01
        internal static bool OceanShorePublished;
        internal const float SwashDryTauSeconds = 8.0f; // 6-10 s receding wet-sand/rock gloss decay
        static double _swashLastTime = double.NaN;
        static float _swashHighWaterM;
        static float _swashWetness01;
        internal static float SwashHighWaterM { get { return _swashHighWaterM; } }
        internal static float SwashWetness01 { get { return _swashWetness01; } }

        /// <summary>Game-free: update asymmetric swash high-water envelope with instantaneous runup rise and ~8 s
        /// exponential drying decay so receding waves leave darkened, glossy wet sand/rock/hull bases.</summary>
        internal static void StepSwashEnvelope(double time, float swashPhase01, float seaState01, float ampProxyM,
            ref double lastTime, ref float highWaterM, ref float wetness01)
        {
            if (double.IsNaN(time) || double.IsInfinity(time)) return;
            float amp = Math.Max(0.05f, Math.Min(2.0f, ampProxyM));
            float sea = Math.Max(0f, Math.Min(1f, seaState01));
            float phi = swashPhase01 * (float)(2.0 * Math.PI);
            // Fluid Flux asymmetric runup pulse modulated by 3-5 wave-set envelope
            float phiSkew = phi + 0.42f * (float)Math.Sin(phi);
            float runupPulse = 0.5f + 0.5f * (float)Math.Cos(phiSkew);
            float setMod = 0.62f + 0.38f * (0.5f + 0.5f * (float)Math.Sin((float)(time * 0.23009711)));
            float reachNow = amp * (0.28f + 0.72f * runupPulse * runupPulse) * (0.55f + 0.45f * sea) * setMod;
            float dt = double.IsNaN(lastTime) ? 0f : (float)(time - lastTime);
            lastTime = time;
            if (dt < 0f || dt > 10f) { highWaterM = reachNow; }
            else if (reachNow >= highWaterM) { highWaterM = reachNow; }
            else
            {
                float decay = (float)Math.Exp(-dt / SwashDryTauSeconds);
                highWaterM = reachNow + (highWaterM - reachNow) * decay;
            }
            float maxReach = Math.Max(0.10f, amp * (0.55f + 0.45f * sea));
            wetness01 = Math.Max(0f, Math.Min(1f, highWaterM / maxReach));
        }

        internal static void PackDisabled(float[] cb)
        {
            if (cb == null || cb.Length < GpuData.CbFloats) return;
            int o = Offset;
            for (int i = 0; i < FloatCount; i++) cb[o + i] = 0f;
            Put(cb, o + 0, 0f, 0f, 2400f, 37.5f);
            Put(cb, o + 4, 0f, 0f, 24000f, 375f);
            Put(cb, o + 8, 0f, 1f, 0f, 1f);
            Put(cb, o + 12, 1f, 0f, 0f, 0f);
            Put(cb, o + 16, 0f, 0f, 1f, 0f);
            Put(cb, o + 20, 0f, 0f, 0f, 0f);
            Put(cb, o + 24, 0f, 0f, 0f, 0f);
            Put(cb, o + 28, SsrEnabled ? 1f : 0f, 0f, 0f, 0f);
            PutNightFallback(cb, o + 32);
            cb[o + 37] = HighQuality ? 12f : 8f;
            cb[o + 38] = 0f;
        }

        internal const double PhaseAnchorSnapM = 4096.0;
        internal const double PhaseAnchorRebaseM = 8192.0;
        static readonly object _phaseLock = new object();
        static bool _hasPhaseAnchor;
        static Vector3D _phaseAnchor;

        internal static void ResetPhaseAnchor()
        {
            lock (_phaseLock) { _hasPhaseAnchor = false; _phaseAnchor = Vector3D.Zero; }
        }

        /// <summary>Camera minus a stable snapped anchor, computed in double so deep-space worlds (tens of thousands of km from the
        /// origin, where a float32 world position has metre-scale ULP) still get sub-millimetre wave phase. w = 1 valid.</summary>
        internal static Vector4 ComputePhaseAnchorOffset(Vector3D cam)
        {
            if (double.IsNaN(cam.X) || double.IsNaN(cam.Y) || double.IsNaN(cam.Z)
                || double.IsInfinity(cam.X) || double.IsInfinity(cam.Y) || double.IsInfinity(cam.Z))
                return Vector4.Zero;
            Vector3D rel;
            lock (_phaseLock)
            {
                if (!_hasPhaseAnchor || (cam - _phaseAnchor).LengthSquared() > PhaseAnchorRebaseM * PhaseAnchorRebaseM)
                {
                    _phaseAnchor = new Vector3D(
                        Math.Round(cam.X / PhaseAnchorSnapM) * PhaseAnchorSnapM,
                        Math.Round(cam.Y / PhaseAnchorSnapM) * PhaseAnchorSnapM,
                        Math.Round(cam.Z / PhaseAnchorSnapM) * PhaseAnchorSnapM);
                    _hasPhaseAnchor = true;
                }
                rel = cam - _phaseAnchor;
            }
            return new Vector4((float)rel.X, (float)rel.Y, (float)rel.Z, 1f);
        }

        internal static void PackPhaseAnchor(float[] cb, Vector3D cam)
        {
            if (cb == null || cb.Length < GpuData.CbFloats) return;
            Vector4 a = ComputePhaseAnchorOffset(cam);
            Put(cb, Offset + 40, a.X, a.Y, a.Z, a.W);
        }

        internal static void EncodePlanetId(long planetId, float[] meta)
        {
            if (meta == null || meta.Length < OceanMetaPrefixFloats) return;
            ulong u = unchecked((ulong)planetId);
            meta[0] = (float)(u & 0x3FFFFFUL);
            meta[1] = (float)((u >> 22) & 0x3FFFFFUL);
            meta[6] = (float)((u >> 44) & 0xFFFFFUL);
        }

        static bool IsChunk(float v, float limit)
        {
            return !float.IsNaN(v) && !float.IsInfinity(v) && v >= 0f && v < limit && v == (float)Math.Floor(v);
        }

        internal static long DecodePlanetId(float[] meta)
        {
            if (meta == null || meta.Length < OceanMetaPrefixFloats) return 0L;
            if (!IsChunk(meta[0], 4194304f) || !IsChunk(meta[1], 4194304f) || !IsChunk(meta[6], 1048576f)) return 0L;
            ulong u = ((ulong)(uint)meta[0] & 0x3FFFFFUL)
                | (((ulong)(uint)meta[1] & 0x3FFFFFUL) << 22)
                | (((ulong)(uint)meta[6] & 0xFFFFFUL) << 44);
            return unchecked((long)u);
        }

        internal static bool OceanEligible(int body, long planetId, float stillSeaRadiusM)
        {
            return OceanEligible(body, null, planetId, stillSeaRadiusM);
        }

        internal static bool OceanEligible(int body, string name, long planetId, float stillSeaRadiusM)
        {
            if (planetId == 0L) return false;
            if (float.IsNaN(stillSeaRadiusM) || float.IsInfinity(stillSeaRadiusM) || stillSeaRadiusM <= 100f) return false;
            if (body == -1) return true;
            if (body == -2)
            {
                if (name == null) return false;
                return name.StartsWith("ocean", StringComparison.Ordinal);
            }
            return false;
        }

        internal static void FillOceanMeta(float[] meta, long planetId, float stillSeaRadiusM, float ampProxyM, float seaState01)
        {
            FillOceanMeta(meta, planetId, stillSeaRadiusM, ampProxyM, seaState01, 0f, SwashOmega(seaState01));
        }

        internal static void FillOceanMeta(float[] meta, long planetId, float stillSeaRadiusM, float ampProxyM, float seaState01,
            float swashPhase01, float swashOmega, float swashHighWaterM = 0f, float swashWetness01 = 0f)
        {
            if (meta == null || meta.Length < OceanMetaPrefixFloats) return;
            EncodePlanetId(planetId, meta);
            meta[2] = stillSeaRadiusM;
            if (ampProxyM < 0.05f) ampProxyM = 0.05f;
            else if (ampProxyM > 2.0f) ampProxyM = 2.0f;
            meta[3] = ampProxyM;
            if (seaState01 < 0f) seaState01 = 0f;
            else if (seaState01 > 1f) seaState01 = 1f;
            meta[4] = seaState01;
            meta[5] = 1.0f;
            if (meta.Length >= 9)
            {
                meta[7] = swashPhase01;
                meta[8] = swashOmega;
            }
            if (meta.Length >= OceanMetaFloats)
            {
                meta[9] = Math.Max(0f, Math.Min(4.0f, swashHighWaterM));
                meta[10] = Math.Max(0f, Math.Min(1f, swashWetness01));
            }
        }

        internal static float OceanSeaState(WaterLake lake)
        {
            return lake.Waves == null ? 0.2f : (float)(lake.Waves.U10 / 18.0);
        }

        /// <summary>Constant angular frequency (587 cycles / 4096 s) so wind speed changes at high session times
        /// never jump the wrapped swash phase (M7).</summary>
        internal const float SwashOmegaConst = 0.90045f;

        internal static float SwashOmega(float seaState01)
        {
            return SwashOmegaConst;
        }

        internal static float SwashPhase01(double time, float omega)
        {
            double cycles = omega * time / (2 * Math.PI);
            float phase = (float)(cycles - Math.Floor(cycles));
            return phase < 1f ? phase : 0f;
        }

        /// <summary>The shore waves' clock: 800 waves in 4096 s, one every 5.12 s (whole waves, so the wrap of the shaders' time is silent).
        /// GpuShader HW_SHORE_W is the same number. 2026-12-26: 3.5 s, the reference's own, read as too many waves on the owner's flat beaches.</summary>
        internal const float ShoreWaveOmega = 1.2271846f;

        internal static float ShoreCoatStrength(float[] meta)
        {
            if (meta == null || meta.Length < 2) return 0f;
            float flag = meta[0], strength = meta[1];
            if (float.IsNaN(flag) || float.IsInfinity(flag) || flag <= 0.5f) return 0f;
            if (float.IsNaN(strength) || float.IsInfinity(strength)) return 0f;
            if (strength < 0f) return 0f;
            if (strength > 1f) return 1f;
            return strength;
        }

        internal static void ApplyShoreCoat(float[] cb, float[] meta)
        {
            if (cb == null || cb.Length < GpuData.CbFloats) return;
            cb[Offset + 38] = ShoreCoatStrength(meta);
        }

        /// <summary>No NightSkyState: no moon direction (the shader takes the opposite of the sun), the legacy quarter-lit moon, and
        /// valid = 0 so the shader derives the sun's elevation from its own light vector instead of reading cb.Night.x.</summary>
        static void PutNightFallback(float[] cb, int o)
        {
            Put(cb, o, 0f, 0f, 0f, 0.22f);
            cb[o + 4] = 0f;
            cb[o + 7] = 0f;
        }

#if !TIDEWRIGHT_HEADLESS
        // The camera of each recent render frame, by generation. The cascade's constants are relative to the camera of the frame that
        // published it (its bag's frame generation), which is not always last frame's: a skipped callback, or two sea draws in
        // one frame, would make a single "previous camera" wrong.
        const int RingSize = 4;
        static readonly long[] _ringGen = new long[RingSize];
        static readonly double[] _ringX = new double[RingSize], _ringY = new double[RingSize], _ringZ = new double[RingSize];
        internal static void ClearCameraHistory() { Array.Clear(_ringGen, 0, _ringGen.Length); }
        static readonly float[] _cascadeScratch = new float[24];
        static readonly float[] _nightScratch = new float[5];
        static readonly float[] _oceanMeta = new float[OceanMetaFloats];
        static readonly object[] _oceanBag = SharedResourceBag.Create(
            WaterRenderBus.Owner, SharedResourceKind.ScalarDataOnly,
            IntPtr.Zero, IntPtr.Zero, null, 0, 0, 0, 0, 0, 0, 0, 0, _oceanMeta);

        internal static void RecordCamera(long gen, Vector3D cam)
        {
            int i = (int)(gen & (RingSize - 1));
            _ringGen[i] = gen; _ringX[i] = cam.X; _ringY[i] = cam.Y; _ringZ[i] = cam.Z;
        }

        internal static bool CameraAt(long gen, out Vector3D cam)
        {
            int i = (int)(gen & (RingSize - 1));
            if (gen > 0L && _ringGen[i] == gen) { cam = new Vector3D(_ringX[i], _ringY[i], _ringZ[i]); return true; }
            cam = default(Vector3D);
            return false;
        }

        internal static void BindSea(DeviceContext ctx, IntPtr devicePtr, Vector3D cam, float[] cb)
        {
            PackDisabled(cb);
            PackPhaseAnchor(cb, cam);
            if (ctx == null || devicePtr == IntPtr.Zero || !RenderBus.SupportsSharedResources) return;
            long gen = RenderBus.CurrentFrameGen;
            long prev = gen > 0L ? gen - 1L : 0L;
            RecordCamera(gen, cam);
            object[] octa, hiz = null, cascade;
            bool octaOk = TryBind(ctx, SharedResourceKeys.SlotSkyCloudOcta, SharedResourceKeys.SkyCloudOcta, prev, devicePtr, default(Vector3D), null, out octa);
            bool ssr = SsrEnabled && TryBind(ctx, SharedResourceKeys.SlotOpaqueDepthPyramid, SharedResourceKeys.OpaqueDepthPyramid, prev, devicePtr, default(Vector3D), null, out hiz);
            bool cascOk = TryBind(ctx, SharedResourceKeys.SlotCloudShadowCascade, SharedResourceKeys.CloudShadowCascade, prev, devicePtr, cam, _cascadeScratch, out cascade);
            PackFromBags(cb, ssr ? hiz : null, octaOk, ssr, cascOk);
        }

        internal static void PublishOceanShore(GpuFrame frame)
        {
            GpuBody ocean = null;
            if (frame != null && frame.Bodies != null)
            {
                for (int i = 0; i < frame.Bodies.Count; i++)
                {
                    GpuBody b = frame.Bodies[i];
                    if (b == null || b.Lake == null) continue;
                    float still = (float)b.Level;
                    if (!OceanEligible(b.Lake.Body, b.Lake.Name, b.Lake.PlanetId, still)) continue;
                    ocean = b;
                    break;
                }
            }
            long planetId;
            float radius, amp, sea;
            if (ocean != null)
            {
                planetId = ocean.Lake.PlanetId;
                radius = (float)ocean.Level;
                amp = ocean.Lake.Waves == null ? 0.4f : (float)(ocean.Lake.Waves.Hs * 0.5);
                sea = OceanSeaState(ocean.Lake);
            }
            else
            {
                if (frame == null || !frame.HydroOnly || frame.PlanetId == 0L || frame.WakeLake == null)
                { RevokeOceanShore(); return; }
                var region = HopelessHydro.HydroSession.Region;
                double level = region != null && region.PlanetId == frame.PlanetId
                    ? HopelessHydro.HydrationDriver.SeaLevelFor(region) : double.NaN;
                double activeRadius = region != null ? region.R0 + level : double.NaN;
                if (double.IsNaN(activeRadius) || double.IsInfinity(activeRadius) || activeRadius <= 100.0)
                { RevokeOceanShore(); return; }
                planetId = frame.PlanetId;
                radius = (float)activeRadius;
                amp = 0.4f;
                sea = 0.25f;
            }
            if (!RenderBus.SupportsSharedResources) { RevokeOceanShore(); return; }
            float omega = ShoreWaveOmega;
            float phase01 = SwashPhase01(frame.Time, omega);
            StepSwashEnvelope(frame.Time, phase01, sea, amp, ref _swashLastTime, ref _swashHighWaterM, ref _swashWetness01);
            FillOceanMeta(_oceanMeta, planetId, radius, amp, sea, phase01, omega, _swashHighWaterM, _swashWetness01);
            System.Threading.Thread.MemoryBarrier();
            if (!AllFinite(_oceanMeta)) { RevokeOceanShore(); return; }
            SharedResourceBag.UpdateInPlace(
                _oceanBag, WaterRenderBus.Owner, SharedResourceKind.ScalarDataOnly,
                IntPtr.Zero, IntPtr.Zero, null, 0, 0, 0, 0, 0, 0, 0, 0, _oceanMeta);
            OceanShorePublished = RenderBus.PublishSharedResource(WaterRenderBus.Owner, SharedResourceKeys.OceanShoreState, _oceanBag);
            if (!OceanShorePublished) RevokeOceanShore();
        }

        internal static void RevokeOceanShore()
        {
            try
            {
                if (RenderBus.SupportsSharedResources)
                    RenderBus.RevokeSharedResource(WaterRenderBus.Owner, SharedResourceKeys.OceanShoreState);
            }
            catch (Exception) { }
            OceanShorePublished = false;
            _swashLastTime = double.NaN;
            _swashHighWaterM = 0f;
            _swashWetness01 = 0f;
        }

        internal static void BindBillboards(DeviceContext ctx, IntPtr devicePtr, Vector3D cam, float[] cb)
        {
            PackDisabled(cb);
            PackPhaseAnchor(cb, cam);
            if (ctx == null || devicePtr == IntPtr.Zero || !RenderBus.SupportsSharedResources) return;
            long gen = RenderBus.CurrentFrameGen;
            long prev = gen > 0L ? gen - 1L : 0L;
            RecordCamera(gen, cam);
            object[] octa, hiz, cascade;
            bool octaOk = TryBind(ctx, SharedResourceKeys.SlotSkyCloudOcta, SharedResourceKeys.SkyCloudOcta, prev, devicePtr, default(Vector3D), null, out octa);
            bool hizOk = TryBind(ctx, SharedResourceKeys.SlotOpaqueDepthPyramid, SharedResourceKeys.OpaqueDepthPyramid, prev, devicePtr, default(Vector3D), null, out hiz);
            bool cascOk = TryBind(ctx, SharedResourceKeys.SlotCloudShadowCascade, SharedResourceKeys.CloudShadowCascade, prev, devicePtr, cam, _cascadeScratch, out cascade);
            PackFromBags(cb, hizOk ? hiz : null, octaOk, hizOk, cascOk);
        }

        /// <summary>Each slot on its own: a throw unbinding one (device lost mid-draw) must not leave the others on the stage.</summary>
        internal static void Unbind(DeviceContext ctx)
        {
            if (ctx == null) return;
            try { RenderBus.UnbindPixelSrv(ctx, SharedResourceKeys.SlotSkyCloudOcta); } catch (Exception) { }
            try { RenderBus.UnbindPixelSrv(ctx, SharedResourceKeys.SlotOpaqueDepthPyramid); } catch (Exception) { }
            try { RenderBus.UnbindPixelSrv(ctx, SharedResourceKeys.SlotCloudShadowCascade); } catch (Exception) { }
        }

        /// <summary>Acquire, validate, then bind. The device is compared before anything reaches the stage. A non-null
        /// <paramref name="cascadeMeta"/> makes this the cloud-shadow cascade: its 24 floats are copied there and rebased from the camera
        /// of the frame that published the bag (the bag's own generation) to <paramref name="cam"/>-the current one; with no record of
        /// that frame's camera the bag is refused, never bound at a wrong offset.</summary>
        static bool TryBind(DeviceContext ctx, int slot, string key, long minFrameGen, IntPtr devicePtr, Vector3D cam, float[] cascadeMeta, out object[] bag)
        {
            bag = RenderBus.TryAcquireSharedResource(key, minFrameGen);
            if (bag == null) return false;
            object devObj = bag[SharedResourceBag.IdxDevicePtr];
            var srv = bag[SharedResourceBag.IdxSrvObject] as ShaderResourceView;
            bool ok = devObj is IntPtr && (IntPtr)devObj == devicePtr && srv != null && !srv.IsDisposed && srv.NativePointer != IntPtr.Zero;
            if (ok && cascadeMeta != null)
            {
                var meta = bag[SharedResourceBag.IdxMetadata] as float[];
                ok = meta != null && meta.Length >= 24;
                Vector3D camAt = default(Vector3D);
                if (ok)
                {
                    object genObj = bag[SharedResourceBag.IdxFrameGen];
                    ok = genObj is long && CameraAt((long)genObj, out camAt);   // no record of that frame's camera: refuse, never bind at a wrong offset
                }
                if (ok)
                {
                    Array.Copy(meta, cascadeMeta, 24);
                    RebaseCascade(cascadeMeta, cam, camAt);
                    ok = AllFinite(cascadeMeta);
                }
            }
            if (!ok) { bag = null; RenderBus.UnbindPixelSrv(ctx, slot); return false; }
            ctx.PixelShader.SetShaderResource(slot, srv);
            return true;
        }

        static void PackFromBags(float[] cb, object[] hiz, bool octaOk, bool hizOk, bool cascOk)
        {
            int o = Offset;
            if (cascOk)
                for (int i = 0; i < 24; i++) cb[o + i] = _cascadeScratch[i];   // already rebased to this frame's camera by TryBind
            if (hizOk && hiz != null)
            {
                var hm = hiz[SharedResourceBag.IdxMetadata] as float[];
                float w = hm != null && hm.Length > 0 ? hm[0] : BoxInt(hiz[SharedResourceBag.IdxWidth]);
                float h = hm != null && hm.Length > 1 ? hm[1] : BoxInt(hiz[SharedResourceBag.IdxHeight]);
                float invW = hm != null && hm.Length > 2 ? hm[2] : (w > 0.5f ? 1f / w : 0f);
                float invH = hm != null && hm.Length > 3 ? hm[3] : (h > 0.5f ? 1f / h : 0f);
                Put(cb, o + 24, w, h, invW, invH);
            }
            cb[o + 28] = SsrEnabled ? 1f : 0f;
            cb[o + 29] = octaOk ? 1f : 0f;
            cb[o + 30] = hizOk ? 1f : 0f;
            cb[o + 31] = cascOk ? 1f : 0f;
            PackNight(cb, o + 32);
            cb[o + 37] = HighQuality ? 12f : 8f;
            PackShoreCoat(cb, o + 38);
        }

        static void PackShoreCoat(float[] cb, int zAt)
        {
            cb[zAt] = 0f;
            if (!RenderBus.SupportsSharedResources) return;
            long gen = RenderBus.CurrentFrameGen;
            object[] bag = RenderBus.TryAcquireSharedResource(ShoreCoatStateKey, gen > 0L ? gen - 1L : 0L);
            if (bag == null) return;
            var meta = bag[SharedResourceBag.IdxMetadata] as float[];
            cb[zAt] = ShoreCoatStrength(meta);
        }

        static void PackNight(float[] cb, int o)
        {
            float[] meta = null;
            long gen = RenderBus.CurrentFrameGen;
            object[] bag = RenderBus.TryAcquireSharedResource(SharedResourceKeys.NightSkyState, gen > 0L ? gen - 1L : 0L);
            if (bag != null) meta = bag[SharedResourceBag.IdxMetadata] as float[];
            if (meta != null && meta.Length >= _nightScratch.Length)
            {
                Array.Copy(meta, _nightScratch, _nightScratch.Length);
                if (AllFinite(_nightScratch))
                {
                    // NightSkyStateCore: moonDir.xyz, moonIllum, sunElevRad
                    Put(cb, o, _nightScratch[0], _nightScratch[1], _nightScratch[2], _nightScratch[3]);
                    cb[o + 4] = _nightScratch[4];
                    cb[o + 7] = 1f;
                    return;
                }
            }
            PutNightFallback(cb, o);
        }

        static bool AllFinite(float[] values)
        {
            for (int i = 0; i < values.Length; i++)
                if (float.IsNaN(values[i]) || float.IsInfinity(values[i])) return false;
            return true;
        }
#else
        internal static void BindSea(object ctx, IntPtr devicePtr, Vector3D cam, float[] cb) { PackDisabled(cb); PackPhaseAnchor(cb, cam); }
        internal static void BindBillboards(object ctx, IntPtr devicePtr, Vector3D cam, float[] cb) { PackDisabled(cb); PackPhaseAnchor(cb, cam); }
        internal static void Unbind(object ctx) { }
        internal static void PublishOceanShore(GpuFrame frame) { OceanShorePublished = false; }
        internal static void RevokeOceanShore() { OceanShorePublished = false; }
        internal static void ClearCameraHistory() { }
#endif

        /// <summary>The cascade was produced against camera <paramref name="camPrev"/>; rebase CSPlanetCtr and CSNear/CSFar.xy to <paramref name="camNow"/> by the double delta.</summary>
        internal static void RebaseCascade(float[] meta24, Vector3D camNow, Vector3D camPrev)
        {
            if (meta24 == null || meta24.Length < 24) return;
            Vector3D dc = camNow - camPrev;
            Vector3 e1 = new Vector3(meta24[12], meta24[13], meta24[14]);
            Vector3 e2 = new Vector3(meta24[16], meta24[17], meta24[18]);
            double du = dc.X * e1.X + dc.Y * e1.Y + dc.Z * e1.Z;
            double dv = dc.X * e2.X + dc.Y * e2.Y + dc.Z * e2.Z;
            meta24[0] = (float)(meta24[0] - du);
            meta24[1] = (float)(meta24[1] - dv);
            meta24[4] = (float)(meta24[4] - du);
            meta24[5] = (float)(meta24[5] - dv);
            meta24[20] = (float)(meta24[20] - dc.X);
            meta24[21] = (float)(meta24[21] - dc.Y);
            meta24[22] = (float)(meta24[22] - dc.Z);
        }

        static float BoxInt(object o)
        {
            return o is int ? (int)o : 0f;
        }

        static void Put(float[] cb, int o, float x, float y, float z, float w)
        {
            cb[o] = x; cb[o + 1] = y; cb[o + 2] = z; cb[o + 3] = w;
        }
    }
}
