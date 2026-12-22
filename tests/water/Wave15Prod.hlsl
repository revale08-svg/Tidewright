#define SOFT_PARTICLE
struct VsOut
{
    float4 position : SV_Position;
    float2 texcoord : TEXCOORD0;
    uint index : TEXCOORD1;
    float3 wposition : TEXCOORD2;
    float3 light : TEXCOORD3;
    float4 hw_shore : TEXCOORD4;
};
struct BillboardData
{
    float4 Color;
    int custom_projection_id;
    float reflective;
    float AlphaSaturation;
    float AlphaCutout;
    float3 normal;
    float SoftParticleDistanceScale;
};
StructuredBuffer<BillboardData> BillboardBuffer : register(t30);
Texture2D<float4> TextureAtlas : register(t0);
Texture2D<float> Depth : register(t1);
SamplerState LinearSampler : register(s0);
TextureCube SkyboxIBLCloseTex;
struct HwLight { float3 directionalLightVec; float3 directionalLightColor; float directionalLightDiffuseFactor; float directionalLightSpecularFactor; float ambientDiffuseFactor; float ambientSpecularFactor; float SkipIBLevels; };
struct HwFog { float3 color; float sky; float density; float mult; float atmo; };
struct HwEnv { float4x4 projection_matrix; float4x4 view_matrix; float4x4 view_projection_matrix; float3 world_offset; };
struct HwScreen { float2 resolution; };
struct HwFrame { float frameTime; HwLight Light; HwFog Fog; HwEnv Environment; HwScreen Screen; };
static HwFrame frame_;
// Legacy fixtures use unitless depth; underside_refraction uses Keen's complementary projection.
float linearize_depth(float depth, float4x4 proj)
{
    return proj._43 > 0 ? -proj._43 / (max(depth, 1e-36) + proj._33) : -max(depth, 1e-4);
}
float3 AmbientDiffuse(float3 N, float farFactor) { return 0.1; }
float3 AmbientDiffuse(float3 albedo, float3 normal, float farFactor) { return albedo * 0.1; }
float3 SampleIBL(float3 dir, float level, float farFactor) { return 0.02; }
float CalcSoftParticle(float scale, float sceneZ, float particleZ) { return 1; }
float3 view_to_world(float3 v) { return v; }
#include "BillboardWater.hlsli"
#include "TidewrightFineBedFixture.hlsli"

float4 main(float4 pos : SV_Position) : SV_Target
{
    frame_.Environment.projection_matrix = float4x4(1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1);
    frame_.Environment.view_matrix = frame_.Environment.projection_matrix;
    frame_.Environment.view_projection_matrix = frame_.Environment.projection_matrix;
    frame_.Screen.resolution = float2(16, 1);
    frame_.Light.directionalLightVec = float3(0, -1, 0);
    HW_WakeFillIn = 1;
    if (pos.x < 1)
    {
        HW_SetLiquid(0);
        HW_ApplyOptics(101, 0.5);
        return float4(HW_Locean, 0);
    }
    if (pos.x < 2)
    {
        HW_SetLiquid(0);
        HW_ApplyOptics(101, 15.0);
        return float4(HW_Locean, 0);
    }
    if (pos.x < 3)
    {
        HW_SetLiquid(-1);
        float3 ch4 = HW_Locean;
        HW_ApplyOptics(101, 0.5);
        return float4(ch4, HW_Methane && all(HW_Locean == ch4) ? 1 : 0);
    }
    if (pos.x < 4)
        return float4(HW_SceneBed(0.5, float2(0.5, 0.5)), 1);
    if (pos.x < 5)
        return float4(HW_SceneBed(25.0, float2(0.5, 0.5)), 0);
    if (pos.x < 6)
        return float4(HW_DrySurface(float3(0, 0, 0)) ? 1 : 0, 0, 0, 1);
    if (pos.x < 7)
    {
        float kelvin = HW_WakeRibbon(float2(0.2, 0.2), 0.15, HW_WakeCellular(float2(0.2, 0.2), 0, 0, 0.15, HW_HasFoamTex()));
        return float4(HW_DrySurface(float3(10, 0, 0)) ? 1 : 0, kelvin, 0, 1);
    }
    if (pos.x < 8)
    {
        HW_CrestFoamIn = 0.55;
        return float4(
            HW_FoamBreakup(float2(0.20, 0.20), 0.0, 0.72, 0.10),
            HW_FoamBreakup(float2(0.20, 0.20), 0.0, 0.72, 0.22),
            HW_FoamBreakup(float2(0.20, 0.20), 0.0, 0.72, 0.50),
            HW_FoamBreakup(float2(0.20, 0.20), 0.0, 0.72, 2.00));
    }
    if (pos.x < 9)
    {
        float3 Vn = float3(0, -1, 0), Nr = float3(0, 1, 0);
        float3 Vg = normalize(float3(0.9, -0.436, 0));
        return float4(HW_WindowTransmit(Vn, Nr), HW_WindowTransmit(Vg, Nr), HW_TirTransmit(0.66), HW_TirTransmit(0.72));
    }
    frame_.Light.directionalLightColor = float3(1.0, 0.96, 0.88);
    frame_.Light.directionalLightDiffuseFactor = 1.0;
    frame_.Light.directionalLightSpecularFactor = 1.0;
    frame_.Light.ambientSpecularFactor = 1.0;
    frame_.Light.SkipIBLevels = 0;
    frame_.frameTime = 12.0;
    float3 upS = float3(0, 1, 0), TrS = float3(0, 1, 0), TsS = float3(0, 1, 0);
    if (pos.x < 10)
    {
        frame_.Light.directionalLightVec = float3(0, -1, 0);
        HW_CloudCovIn = 0.22; HW_AtmoIn = 1.0;
        return float4(HW_SnellWindowSky(TrS, TsS, -frame_.Light.directionalLightVec, upS), 1);
    }
    if (pos.x < 11)
    {
        frame_.Light.directionalLightVec = float3(0, -1, 0);
        HW_CloudCovIn = 1.0; HW_AtmoIn = 1.0;
        return float4(HW_SnellWindowSky(TrS, TsS, -frame_.Light.directionalLightVec, upS), 1);
    }
    if (pos.x < 12)
    {
        frame_.Light.directionalLightVec = float3(0, -1, 0);
        HW_CloudCovIn = 0.22; HW_AtmoIn = 0.0;
        return float4(HW_SnellWindowSky(TrS, TsS, -frame_.Light.directionalLightVec, upS), 0);
    }
    if (pos.x < 13)
    {
        frame_.Light.directionalLightVec = float3(0, 1, 0);
        HW_CloudCovIn = 0.22; HW_AtmoIn = 1.0;
        return float4(HW_SnellWindowSky(TrS, TsS, -frame_.Light.directionalLightVec, upS), 0);
    }
    if (pos.x < 14)
        return float4(HW_MoteZenith(1.0), HW_FogGradient(1.0), HW_P_BRIGHT, HW_P_SIZE);
    frame_.Light.directionalLightVec = float3(0, -1, 0);
    frame_.Light.directionalLightColor = float3(14.0, 13.4, 12.2);
    frame_.Light.directionalLightDiffuseFactor = 1.0;
    HW_CloudCovIn = 0.22; HW_AtmoIn = 1.0;
    if (pos.x < 16)
    {
        float3 TrP = pos.x < 15 ? normalize(float3(0.01, 1.0, 0)) : normalize(float3(-0.01, 1.0, 0));
        return float4(HW_SnellWindowSky(TrP, TrP, -frame_.Light.directionalLightVec, upS), 1);
    }
    VsOut vSprite;
    vSprite.position = pos;
    vSprite.texcoord = float2(0.5, 0.5);
    vSprite.wposition = float3(0.0, 0.05, 1.0);
    vSprite.light = 0;
    vSprite.index = 0;
    vSprite.hw_shore = 0;
    frame_.Fog.color = float3(0.012, 0.10, 0.13);
    frame_.Fog.mult = 1.0;
    frame_.Fog.sky = 0;
    frame_.Fog.atmo = 0;
    if (pos.x < 21)
    {
        frame_.Fog.density = 0.0000371;
        vSprite.index = (uint)pos.x - 16;
        return HW_VisualSprite(vSprite, false);
    }
    if (pos.x < 22)
    {
        frame_.Fog.density = 0.0;
        vSprite.index = 4;
        return HW_VisualSprite(vSprite, false);
    }
    float3 upE = float3(0, 1, 0);
    float3 Vcrest = normalize(float3(0.05, -0.35, 1.0));
    if (pos.x < 23)
    {
        HW_EyeDepthIn = -0.10;
        float under = HW_EyeUnder(Vcrest, upE) ? 1.0 : 0.0;
        float legacy = dot(Vcrest, upE) < 0 ? 1.0 : 0.0;
        float nv = max(dot(upE, normalize(float3(0.0, 0.2, 1.0))), 0.02);
        return float4(under, legacy, nv, 1);
    }
    if (pos.x < 24)
    {
        HW_EyeDepthIn = -1e6;
        float under = HW_EyeUnder(Vcrest, upE) ? 1.0 : 0.0;
        return float4(under, 0, 0, 1);
    }
    frame_.Fog.mult = 1.0 + 4.0 * 1e-5;
    frame_.Fog.density = 0.0000371;
    HW_CloudCovIn = 0.0;
    float3 Lcol = normalize(float3(0.85, 0.35, 0.0));
    frame_.Light.directionalLightVec = -Lcol;
    frame_.Light.directionalLightColor = float3(1, 1, 1);
    frame_.Light.directionalLightDiffuseFactor = 1.0;
    float3 gToward = HW_WaterColumnExtra(Lcol, upE);
    float3 gSide = HW_WaterColumnExtra(normalize(float3(-0.15, 0.35, 0.92)), upE);
    float3 gAway = HW_WaterColumnExtra(normalize(float3(-0.85, 0.35, 0.0)), upE);
    float lumT = dot(gToward, float3(0.2126, 0.7152, 0.0722));
    float lumS = dot(gSide, float3(0.2126, 0.7152, 0.0722));
    float lumA = dot(gAway, float3(0.2126, 0.7152, 0.0722));
    if (pos.x < 25)
        return float4(lumT, lumS, lumA, 1);
    if (pos.x < 26)
        return float4(lumT - lumS, lumS - lumA, lumA, 1);

    // Wave 4D (px 26..34): driven by REAL PS b12 (HW_Gpu) + t100 + t101 + t102 + t46.
    // Right-handed perspective looking along -Z (90 deg FOV): clip = (x, y, 0.1, -z), so zView = -z > 0.
    frame_.Environment.view_projection_matrix = float4x4(
        1, 0, 0,  0,
        0, 1, 0,  0,
        0, 0, 0, -1,
        0, 0, 0.1, 0);
    frame_.Screen.resolution = float2(16, 16);
    HW_LoadWave4();
    float3 rdRight = normalize(float3(0.35, -0.05, -1.0));
    float3 upG = float3(0, 1, 0);
    float3 fogG = float3(0.05, 0.12, 0.10);
    if (pos.x < 27)
    {
        HW_EyeDepthIn = -0.20;
        float3 g = HW_UnderGodrays(rdRight, upG, 0.0, float3(0, 0, 0), 20.0, 0.26, fogG, 1.0, 1.0, float2(3, 5), 0.0);
        return float4(g, 0);
    }
    if (pos.x < 28)
    {
        HW_EyeDepthIn = 4.0;
        frame_.Light.directionalLightVec = float3(0, -1, 0);
        frame_.Light.directionalLightColor = float3(1, 1, 1);
        frame_.Light.directionalLightDiffuseFactor = 1.0;
        float3 g = HW_UnderGodrays(rdRight, upG, 4.0, float3(0, 0, 0), 20.0, 0.26, fogG, 1.0, 1.0, float2(3, 5), 0.0);
        return float4(g, dot(g, float3(0.2126, 0.7152, 0.0722)));
    }
    if (pos.x < 29)
    {
        HW_CloudCovIn = 1.0;
        float surfNear = HW_SampleCloudShadowDual(float3(0, 0, 0));
        float underNear = HW_SampleCloudShadowUnder(float3(0, 0, 0));
        float surfFar = HW_SampleCloudShadowDual(float3(5000, 0, 0));
        return float4(surfNear, underNear, surfFar, 1);
    }
    if (pos.x < 30)
    {
        HW_EyeDepthIn = 4.0;
        frame_.Light.directionalLightVec = float3(0, 1, 0);
        float3 g = HW_UnderGodrays(rdRight, upG, 4.0, float3(0, 0, 0), 20.0, 0.26, fogG, 1.0, 1.0, float2(3, 5), 0.0);
        return float4(g, g.b - g.r);
    }
    if (pos.x < 31)
    {
        float3 cZenith = HW_SampleOctaEnv(float3(0, 1, 0));
        float3 cSide = HW_SampleOctaEnv(normalize(float3(0.6, 0.8, 0.0)));
        return float4(cZenith.r, cZenith.g, cSide.r, cSide.b);
    }
    if (pos.x < 32)
    {
        float occHit = HW_SunRayOcclude(float3(-2.0, -2.0, -5.0), float3(0, 1, 0));
        float occSky = HW_SunRayOcclude(float3(2.0, -2.0, -5.0), float3(0, 1, 0));
        return float4(occHit, occSky, HW_HiZMinZ(float2(0.25, 0.5), 0u), HW_HiZMinZ(float2(0.75, 0.5), 0u));
    }
    if (pos.x < 33)
    {
        float3 crest = float3(12, 0, 8);
        float3 off = float3(2, 0, 8);
        float3 mirrored = float3(12, 0, -8);
        return float4(HW_CrestFocus(crest, crest, upG, 1.0, 0.26),
                      HW_CrestFocus(off, off, upG, 1.0, 0.26),
                      HW_CrestFocus(mirrored, mirrored, upG, 1.0, 0.26), 1);
    }
    if (pos.x < 34)
    {
        HW_EyeDepthIn = -1.0;
        VsOut vHit = vSprite;
        vHit.wposition = float3(-0.8, -0.3, -1.5);
        vHit.index = 0;
        VsOut vMiss = vSprite;
        vMiss.wposition = float3(0.8, -0.3, -1.5);
        vMiss.index = 0;
        float3 rw = normalize(float3(0.0, 0.1, -1.0));
        float4 ssrHit = HW_WaterHiZSSR(vHit, rw, 0.5, 0.01, 0.1);
        float4 ssrMiss = HW_WaterHiZSSR(vMiss, rw, 0.5, 0.01, 0.1);
        return float4(ssrHit.r, ssrHit.b, ssrHit.a, ssrMiss.a);
    }
    if (pos.x >= 35 && pos.x < 36)
    {
        frame_.Light.directionalLightColor = float3(3, 2, 1);
        frame_.Light.directionalLightDiffuseFactor = 1.0;
        frame_.Light.ambientSpecularFactor = 0.5;
        float3 expected = HW_SampleOctaEnv(upG) * 0.5;
        float3 actual = HW_SnellWindowSky(upG, upG, upG, upG);
        return float4(dot(abs(actual - expected), float3(1, 1, 1)), actual);
    }
    if (pos.x >= 36 && pos.x < 40)
    {
        HW_EyeDepthIn = -1.0;
        VsOut hit = vSprite;
        hit.wposition = float3(-0.8, -0.3, -1.5);
        hit.index = 0;
        float3 rw = normalize(float3(0.0, 0.1, -1.0));
        float Feff = pos.x < 37 ? 0.22 : 0.5;
        float pixelVar = pos.x >= 37 && pos.x < 38 ? 0.0475 : 0.01;
        float footprint = pos.x >= 38 ? 0.365 : 0.1;
        return HW_WaterHiZSSR(hit, rw, Feff, pixelVar, footprint);
    }
    // Wave 4E / W4-G6 (px 40..43). Pixel 34 must keep falling through to downward godrays (W4-G5).
    if (pos.x >= 40 && pos.x < 41)
    {
        uint copyW, copyH;
        HW_SceneCopy.GetDimensions(copyW, copyH);
        int2 copyDim = int2(copyW, copyH);
        int2 magPx = clamp(int2(float2(0.375, 0.875) * float2(copyDim)), int2(0, 0), copyDim - 1);
        int2 bedPx = clamp(int2(float2(0.125, 0.875) * float2(copyDim)), int2(0, 0), copyDim - 1);
        int2 skyPx = clamp(int2(float2(0.875, 0.875) * float2(copyDim)), int2(0, 0), copyDim - 1);
        float3 magRgb, bedRgb, skyRgb, refracted, refractedDeep;
        float wRefr, wRefrDeep, usedLin, deepLin;
        bool magTap = HW_RefractTapOk(magPx, -0.50, magRgb);
        bool bedTap = HW_RefractTapOk(bedPx, -0.50, bedRgb);
        bool skyTap = HW_RefractTapOk(skyPx, -0.50, skyRgb);
        bool any = HW_TexelValidatedRefract(float2(0.125, 0.875), float2(0.375, 0.875), -0.50, float2(0, 0), 2.0, 0.80, -0.80, refracted, wRefr, usedLin);
        bool anyDeep = HW_TexelValidatedRefract(float2(0.125, 0.875), float2(0.375, 0.875), -0.50, float2(0, 0), 3.0, 0.80, -0.80, refractedDeep, wRefrDeep, deepLin);
        float leak = (magTap ? magRgb.r * magRgb.b : 0.0)
            + (any ? refracted.r * refracted.b * (refracted.g < 0.05 ? 1.0 : 0.0) : 0.0)
            + (anyDeep ? refractedDeep.r * refractedDeep.b * (refractedDeep.g < 0.05 ? 1.0 : 0.0) : 0.0);
        return float4(leak, bedTap && bedRgb.b > 0.5 && bedRgb.r < 0.1 && any && anyDeep && abs(usedLin + 0.8) < 1e-4 && abs(deepLin + 0.8) < 1e-4 ? 1 : 0, skyTap ? 1 : 0, (isnan(leak) || isinf(leak) || isnan(refracted.r) || isnan(refractedDeep.r)) ? 1 : 0);
    }
    if (pos.x >= 41 && pos.x < 42)
    {
        float lace;
        float cliff = HW_CellularShore(0.22, float2(3.1, 8.2), 2.5, 1.0, 1.0, 1.0, 0.06, true, lace);
        float beach = HW_CellularShore(0.22, float2(3.1, 8.2), 2.5, 0.1, 0.0, 0.0, 0.06, true, lace);
        vSprite.hw_shore = float4(1.0, 0.0, 0.0, 0.0);
        float knownBedW = saturate(vSprite.hw_shore.x) * saturate(vSprite.hw_shore.y);
        float specC = HW_CliffSpecBoost(1.0, 1.0, 1.0);
        float specB = HW_CliffSpecBoost(0.0, 1.0, 1.0);
        return float4(cliff, beach, knownBedW, specC - specB);
    }
    if (pos.x >= 42 && pos.x < 43)
    {
        float lace;
        float core = HW_CellularShore(0.16, float2(4.0, 9.0), 4.9, 0.08, 0.0, 0.0, 0.06, true, lace);
        float gone = HW_CellularShore(4.0, float2(4.0, 9.0), 4.9, 0.08, 0.0, 0.0, 0.06, true, lace);
        float dry = HW_CellularShore(0.0, float2(4.0, 9.0), 4.9, 0.08, 0.0, 0.0, 0.06, true, lace);
        return float4(core, gone, dry, 1);
    }
    if (pos.x >= 43 && pos.x < 44)
    {
        HW_Night4.z = 0.0;
        float wet0 = HW_SwashWetDial(0.50);
        HW_Night4.z = 1.0;
        float wet1 = HW_SwashWetDial(0.50);
        float recede = HW_SwashRecedeLace(0.7, 1.0, 0.12, 0.40, float4(0, 0, 0.8, 0.9), float4(0, 0.85, 0, 0));
        return float4(wet0, wet1, recede, 1);
    }
    if (pos.x >= 44 && pos.x < 45)
    {
        int2 centerPx = int2(0, 0);
        int2 bentPx = int2(1, 0);
        float wLin;
        bool linOk = HW_WaterLinAtTap(-0.50, float2(0.50, 0.0), bentPx, centerPx, wLin);
        float3 refr;
        float cw, usedLin;
        bool refrOk = HW_TexelValidatedRefract(float2(0.125, 0.875), float2(0.375, 0.875), -0.50, float2(0.50, 0.0), 0.20, 0.80, -0.80, refr, cw, usedLin);
        return float4(linOk ? 1 : 0, (refrOk && refr.b > 0.5 && refr.r < 0.1) ? 1 : 0, cw, !linOk ? 1 : 0);
    }
    if (pos.x >= 45 && pos.x < 46)
    {
        float zM = 0.04;
        float3 dst = float3(0.42, 0.42, 0.42);
        float F = 0.02;
        float3 env = float3(0.01, 0.01, 0.01);
        float3 bedTint = float3(0.08, 0.10, 0.12);
        float3 cover = float3(0.02, 0.02, 0.02);
        float3 rgb = env + (1.0 - F) * cover * bedTint;
        float alpha = saturate(F + (1.0 - F) * 0.02);
        float copyWeight = smoothstep(0.01, 0.14, zM);
        float copyFade = 1.0 - smoothstep(20.0, 24.0, zM);
        HW_CompositeRefract(rgb, alpha, env, float3(0, 0, 0), F, dst, bedTint, cover, copyWeight, copyFade);
        float3 finalRgb = rgb + (1.0 - alpha) * dst;
        float ratio = finalRgb.r / dst.r;
        bool ok = ratio >= 0.90 && ratio <= 1.15;
        return float4(finalRgb, ok ? 1 : 0);
    }
    // Deep-space float32 world_offset (px 46..50): Silona, 58,464 km from the world origin, where world_offset's ULP is 4 m.
    // px 46/47 topside at a grazing angle, 0.7 m apart; px 48/49 under the surface, 15.4 m deep, 0.10 m apart across the exact
    // 4 m ULP step of wposition.x + world_offset.x (the sum rounds to 39283360 below x = 2.0 and 39283364 above it);
    // px 50 reads HW_LocalWorldPos itself across that same step. With HW_W4PhaseAnchor.w = 1 the sum is small and continuous.
    if (pos.x >= 46 && pos.x < 51)
    {
        frame_.Environment.world_offset = float3(39283358.0, 2965609.0, 43197619.0);
        frame_.Environment.projection_matrix._22 = 2000.0;   // ~0.003 m per pixel here: only the coordinate ULP can coarsen the footprint
        frame_.Screen.resolution = float2(16, 16);
        if (pos.x >= 50)
        {
            float3 wA = float3(1.95, 15.4, 3.0), wB = float3(2.05, 15.4, 3.0);
            float3 aA = HW_LocalWorldPos(wA), aB = HW_LocalWorldPos(wB);
            float3 lA = wA + frame_.Environment.world_offset.xyz, lB = wB + frame_.Environment.world_offset.xyz;
            return float4(aB.x - aA.x, lB.x - lA.x, aB.y - aA.y, aB.z - aA.z);
        }
        // BillboardBuffer[5]: real 6 m/s wind spectrum water entry (hwDebug & 32 skips unbound TextureAtlas normal map)
        VsOut vSil = vSprite;
        vSil.texcoord = float2(0, 0);
        vSil.index = 5;
        float silLin = -40.0;
        if (pos.x < 48)
        {
            HW_EyeDepthIn = -2.0;
            vSil.wposition = float3(30.0 + 0.7 * (floor(pos.x) - 46.0), -2.0, -40.0);
        }
        else
        {
            HW_EyeDepthIn = 15.4;
            vSil.wposition = float3(1.975 + 0.05 * (floor(pos.x) - 48.0), 15.4, 3.0);
            silLin = -15.9;
        }
        return HW_WaterPixel(vSil, silLin, 0.003);
    }
    if (pos.x >= 86 && pos.x < 87)
    {
        // Regression guard against real production HW_WaterPixel: sunlit specular shallow shore must produce strictly non-negative premultiplied HW_ShoreFoamDelta.
        HW_EyeDepthIn = -1.6;
        HW_WakeFillIn = 0.0;
        HW_SetLiquid(0);
        frame_.frameTime = 5.0;
        frame_.Environment.projection_matrix._22 = 2000.0;
        frame_.Screen.resolution = float2(16, 16);
        frame_.Light.directionalLightVec = normalize(float3(0.0, -0.8, 0.6));
        frame_.Light.directionalLightColor = float3(12, 12, 12);
        frame_.Light.directionalLightDiffuseFactor = 1.0;
        frame_.Light.directionalLightSpecularFactor = 2.0;
        frame_.Light.ambientDiffuseFactor = 1.0;
        frame_.Light.ambientSpecularFactor = 1.0;
        VsOut vShore = vSprite;
        vShore.position = float4(0.5, 0.5, 0.0, 1.0);
        vShore.texcoord = float2(0.0, 0.0);
        vShore.index = 5;
        vShore.wposition = float3(4.0, -1.6, -1.2);
        vShore.hw_shore = float4(1.0, 1.0, 1.0, 0.0);
        float4 c = HW_WaterPixel(vShore, -0.72, 0.003);
        float4 lip = c * 0.0 + HW_ShoreFoamDelta * 0.8;
        return lip;
    }
    HW_EyeDepthIn = -1e6;
    frame_.Light.directionalLightVec = float3(0, -1, 0);
    frame_.Light.directionalLightColor = float3(1, 1, 1);
    frame_.Light.directionalLightDiffuseFactor = 1.0;
    float3 rdDown = normalize(float3(0.35, -0.55, -0.75));
    float3 gDown = HW_UnderGodrays(rdDown, upG, 4.0, float3(0, 0, 0), 20.0, 0.26, fogG, 1.0, 1.0, float2(3, 5), 0.0);
    return float4(gDown, dot(gDown, float3(0.2126, 0.7152, 0.0722)));
}

float4 surface_0212(float4 pos : SV_Position) : SV_Target
{
    HW_LoadWave4();
    float3 upG = float3(0, 1, 0);
    if (pos.x >= 51 && pos.x < 67)
    {
        HW_SetLiquid(0);
        float3 p = float3((pos.x - 51.0) * 0.16, -3.0, -7.0);
        float3 V = normalize(-p), L = normalize(float3(0.2, 1.0, 0.15));
        float3 x = float3(1, 0, 0), z = float3(0, 0, 1);
        float caust = HW_SurfaceCaustic(2.0, 0.13, p, V, L, upG, x, z, -7.0, -11.667, 2.1, 1.0);
        float deep = HW_SurfaceCaustic(30.0, 0.13, p, V, L, upG, x, z, -7.0, -77.0, 2.1, 1.0);
        return float4(HW_RoughFresnel(0.05, 0.03), caust, deep, HW_RoughFresnel(1.0, 0.03));
    }
    if (pos.x >= 67 && pos.x < 83)
    {
        bool textured = HW_HasFoamTex();
        float2 p = float2((pos.x - 67.0) * 0.19, 2.37);
        float4 still = HW_WakeCellular(p, 0, 0.8, 0.02, textured);
        float4 advected = HW_WakeCellular(p, float2(2.8, -0.7), 0.8, 0.02, textured);
        float4 a = HW_FoamTap(float2(-0.001, p.x), 0.0, textured);
        float4 b = HW_FoamTap(float2(0.999, p.x), 0.0, textured);
        float lace;
        float front = HW_CellularShore(1.2, p, 5.20, 0.06, 0, 0, 0.04, textured, lace);
        float back = HW_CellularShore(1.2, p, 2.06, 0.06, 0, 0, 0.04, textured, lace);
        return float4(length(still - advected), length(a - b), abs(front - back), textured ? 1 : 0);
    }
    if (pos.x >= 83 && pos.x < 86)
    {
        HW_EyeDepthIn = -1.0;
        float s = HW_W4S.x;
        frame_.Environment.view_projection_matrix = float4x4(s,0,0,0, 0,s,0,0, 0,0,0,-s, 0,0,0.1 * s,0);
        VsOut hit = (VsOut)0;
        hit.wposition = float3(-0.8, -0.3, pos.x < 84.0 ? -12.0 : pos.x < 85.0 ? -3.0 : -0.5);
        return HW_WaterHiZSSR(hit, float3(0, 0, -1), 0.5, 0.01, 0.1);
    }
    return 0;
}

float4 fine_bed(float4 pos : SV_Position) : SV_Target
{
    HW_SetLiquid(0);
    int i = (int)pos.x;
    float x = i == 0 ? 16.0 : i == 1 ? 31.999 : i == 2 ? 32.001 : 48.0;
    float2 q = float2(x, 16.0);
    float g, dx, dy, ice; float2 grad;
    float coarse = HW_TileGroundAt(q, dx, dy, ice);
    bool shore = HW_FineGroundAt(q, coarse, g, grad);
    float bed = HW_TileBed(q, coarse, shore, g);
    HW_FineBedIn = i == 4 ? -1.0 : bed;
    HW_ApplyBedOptics(101, 15.0, i == 5, 0.0);
    return float4(HW_Locean, bed);
}

float4 underside_refraction(float4 pos : SV_Position) : SV_Target
{
    frame_.Environment.projection_matrix._43 = 0.1;
    frame_.Environment.view_matrix = float4x4(1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1);
    frame_.Environment.view_projection_matrix = frame_.Environment.view_matrix;
    frame_.Screen.resolution = float2(128, 16);
    frame_.Light.directionalLightVec = float3(0,-1,0);
    float2 pixel = float2(64.5, 8.5);
    if (pos.x < 3)
    {
        float3 up = float3(0, 1, 0);
        // With -viewWaveN.x, slope > 0 shifts left (< 65) and slope < 0 shifts right (> 65).
        float slope = pos.x < 1 ? 0.32 : pos.x < 2 ? -0.32 : -0.30;
        float3 Nr = normalize(float3(slope, 1, 0));
        float trans = HW_WindowTransmit(float3(0,-1,0), Nr);
        float3 rgb;
        float geomW;
        bool copied = HW_UndersideRefract(pixel, -5.0, Nr, up, trans, rgb, geomW);
        return float4(rgb, copied ? geomW : -1.0);
    }
    if (pos.x >= 5 && pos.x < 6)
    {
        // Sky-silhouette check: bending from mountain onto pre-atmosphere sky must return geomWeight=0 (analytic sky), never dark skybox copy.
        float3 up = float3(0, 1, 0);
        float3 Nr = normalize(float3(-0.32, 1, 0));
        float trans = HW_WindowTransmit(float3(0,-1,0), Nr);
        float3 rgb;
        float geomW;
        bool copied = HW_UndersideRefract(pixel, -5.0, Nr, up, trans, rgb, geomW);
        return float4(rgb, copied ? geomW : -1.0);
    }
    if (pos.x >= 6 && pos.x < 7)
    {
        // Mixed 2x2 sky/terrain silhouette footprint: tiny rightward bend lands between x=64 (terrain) and x=65 (sky).
        float3 up = float3(0, 1, 0);
        float3 Nr = normalize(float3(-0.045, 1, 0));
        float trans = HW_WindowTransmit(float3(0,-1,0), Nr);
        float3 rgb;
        float geomW;
        bool copied = HW_UndersideRefract(pixel, -5.0, Nr, up, trans, rgb, geomW);
        return float4(rgb, copied ? geomW : -1.0);
    }
    if (pos.x >= 7 && pos.x < 8)
    {
        // X+Y Snell-ray sign parity & isotropy check against refract(-V, -Nr, HW_Ln) in right-handed view space (-Z forward).
        float3 up = float3(0, 0, -1);
        float3 V = float3(0, 0, 1);
        float3 Nr = normalize(float3(-0.28, 0.28, -1.0));
        float3 Tr = refract(-V, -Nr, HW_Ln);
        float trans = HW_WindowTransmit(V, Nr);
        float3 rgb;
        float geomW;
        HW_UndersideRefract(pixel, -5.0, Nr, up, trans, rgb, geomW);
        // Pack sampled UV (rgb.rg) alongside Snell ray UV-projection sign parity (Tr.x vs -Tr.y).
        return float4(rgb.r, rgb.g, Tr.x, -Tr.y);
    }
    // Run the actual shared water pixel for the TIR and inside-Snell (both bound copied=true and MSAA unbound) paths with geometry behind it.
    VsOut v;
    v.position = float4(pixel, 0.02, 1);
    v.texcoord = 0;
    v.index = 5;
    v.wposition = pos.x < 4 ? float3(7, 1, -5) : float3(0, 10, -5);
    v.light = 1;
    v.hw_shore = 0;
    HW_EyeDepthIn = 1.0;
    return HW_WaterPixel(v, -5.0, 0.01);
}
