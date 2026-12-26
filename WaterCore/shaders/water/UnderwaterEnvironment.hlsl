// RevaleTidewright — Camera-relative HDR volumetric underwater optical environment.
// Standalone ps_5_0 / vs_5_0 pass on RevRenderBus AfterTransparent (order 18), zero Keen includes.
// Delivers: physically continuous Beer-Lambert spectral absorption & deep sapphire-navy ocean volume
// (zero waterline/horizon seam), 3-strata 3D volumetric turbidity, dual-lobe Mie solar aureole,
// SE-HDR-calibrated 15-20 step raymarched crepuscular god rays with macro swell shafts + live 512x512
// FFT Jacobian lensing + PUL-77 Hi-Z obstacle shadow cones, wave-warped chromatic RGB Voronoi caustics,
// world-anchored 3D marine snow & deep bioluminescence, depth-guarded current shimmer,
// Snell's window & DryRoom immunity, and triangular-PDF HDR anti-banding dither.
// v5 (sole mode): 8-shell unjittered analytical marineMotes with plankton bokeh +
// micro-bubble rings, 1.22 caustic gain with boosted Voronoi ridges (edge*3.85 pow 3.0, disp 0.048/-0.032),
// chromatic golden-cyan→emerald Snell-ring sheen, horizontal sapphire/teal depth strata,
// and character breath/event bubbles drawn after T_eff so they stay visible outside Snell's window.

cbuffer UnderwaterEnvCB : register(b13)
{
    float4 CamRight;       // xyz, 1 / projection M11
    float4 CamUp;          // xyz, 1 / projection M22
    float4 CamFwd;         // xyz, projection M31 / M11
    float4 ProjParams;     // M32 / M22, M33, M43, time (wrapped 0..4096 s)
    float4 ViewProjRow0, ViewProjRow1, ViewProjRow2, ViewProjRow3;
    float4 ScreenRes;      // width, height, 1/width, 1/height
    float4 WaterUpDepth;   // planetary water up xyz, eye depth in metres
    float4 Sun;            // direction TOWARD sun xyz, cloud cover 0..1
    float4 SunColor;       // un-dimmed linear HDR sun RGB, fogClass (0 blue, 1 green, 2 brown)
    float4 Moon;           // direction toward moon xyz, moon illumination 0..1
    float4 Extinction;     // Jerlov RGB spectral extinction (m^-1), Kd (m^-1)
    float4 WaterHue;       // underwater linear RGB hue (max 1), WaterOptics.FrameLight linear HDR
    float4 PhaseAnchor;    // camera relative to 4096 m snapped double anchor xyz, valid w
    float4 Controls;       // godrays, caustics, snow, shimmer scales
    float4 Flags;          // x=FFT live, y=HiZ live, z=cloud shadow cascade live, w=high quality
    float4 RoomMin;        // xyz box bounds in room-local frame; w=1 DryRoom window mode
    float4 RoomMax;        // w=exact air-cell exit mask available
    float4 RoomRight, RoomUp, RoomFwd;
    float4 Fft0, Fft1, Fft2; // per cascade: camPlaneXY, span L (m), min wavelength (m)
    float4 FftMix;         // x=older/newer blend, y=window wave height scale (0 if not the eye's body), w=cell0
    float4 FftE1, FftE2;   // tangent basis shared with the ocean FFT
    float4 CascadeNear, CascadeFar, CascadeSun, CascadeE1, CascadeE2, CascadePlanet;
    float4 BodyBurst;      // xyz originCamRel, w = since or -1 inactive
    float4 EventPos[3];    // xyz originCamRel, w = since + 100*kind or -1 inactive
    float4 EventMeta[3];   // x=strength, y=settle, z=type, w unused
};

Texture2D<float4> SceneTex : register(t3);
Texture2D<float> DepthTex : register(t1);
Texture2D<float4> FftTex : register(t46);
Texture2D<float2> HiZTex : register(t101);
Texture2DArray<float> CloudShadowTex : register(t102);
SamplerState ClampLinear : register(s12);
#include "GridWaterMask.hlsli"

static const float UE_PI = 3.14159265;
static const int UE_FFT_N = 128;

struct VOut
{
    float4 pos : SV_Position;
    float2 uv  : TEXCOORD0;
};

VOut vs_main(uint id : SV_VertexID)
{
    VOut v;
    v.uv = float2((id << 1) & 2, id & 2);
    v.pos = float4(v.uv * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);
    return v;
}

float hash31(float3 p)
{
    p = frac(p * 0.1031);
    p += dot(p, p.yzx + 33.33);
    return frac((p.x + p.y) * p.z);
}

float3 hash33(float3 p)
{
    p = frac(p * float3(0.1031, 0.1030, 0.0973));
    p += dot(p, p.yxz + 33.33);
    return frac((p.xxy + p.yxx) * p.zyx);
}

float noise3(float3 p)
{
    float3 i = floor(p), f = frac(p);
    f = f * f * (3.0 - 2.0 * f);
    float a = lerp(hash31(i), hash31(i + float3(1, 0, 0)), f.x);
    float b = lerp(hash31(i + float3(0, 1, 0)), hash31(i + float3(1, 1, 0)), f.x);
    float c = lerp(hash31(i + float3(0, 0, 1)), hash31(i + float3(1, 0, 1)), f.x);
    float d = lerp(hash31(i + float3(0, 1, 1)), hash31(i + float3(1, 1, 1)), f.x);
    return lerp(lerp(a, b, f.y), lerp(c, d, f.y), f.z);
}

float ign(float2 pixel)
{
    return frac(52.9829189 * frac(dot(pixel, float2(0.06711056, 0.00583715))));
}

float3 screenRay(float2 uv)
{
    float3 v = float3(
        CamFwd.w + lerp(-CamRight.w, CamRight.w, uv.x),
        ProjParams.x - lerp(-CamUp.w, CamUp.w, uv.y),
        -1.0);
    return CamRight.xyz * v.x + CamUp.xyz * v.y + CamFwd.xyz;
}

float viewDepth(float raw)
{
    return clamp(ProjParams.z / max(max(raw, 1e-36) + ProjParams.y, 1e-36), 0.05, 10000.0);
}

float rawDepthAtUv(float2 uv)
{
    int2 xy = clamp(int2(uv * ScreenRes.xy), int2(0, 0), int2(ScreenRes.xy) - 1);
    return DepthTex.Load(int3(xy, 0));
}

float depthDistance(float2 uv)
{
    float d = rawDepthAtUv(uv);
    if (d <= 1e-7 || d >= 1.0 - 1e-7) return 10000.0;
    return viewDepth(d) * length(screenRay(uv));
}

float2 projectUv(float3 p)
{
    float4 h = float4(
        dot(ViewProjRow0, float4(p, 1.0)),
        dot(ViewProjRow1, float4(p, 1.0)),
        dot(ViewProjRow2, float4(p, 1.0)),
        dot(ViewProjRow3, float4(p, 1.0)));
    return h.w > 0.001 ? float2(0.5 + 0.5 * h.x / h.w, 0.5 - 0.5 * h.y / h.w) : float2(-1.0, -1.0);
}

float roomExit(float3 rd)
{
    float3 d = float3(dot(rd, RoomRight.xyz), dot(rd, RoomUp.xyz), dot(rd, RoomFwd.xyz));
    float3 safe = float3(d.x >= 0.0 ? 1.0 : -1.0, d.y >= 0.0 ? 1.0 : -1.0, d.z >= 0.0 ? 1.0 : -1.0) * max(abs(d), 1e-6);
    float3 a = RoomMin.xyz / safe, b = RoomMax.xyz / safe;
    return max(0.0, min(min(max(a.x, b.x), max(a.y, b.y)), max(a.z, b.z)));
}

float hg(float mu, float g)
{
    float gg = g * g;
    float denom = max(1.0 + gg - 2.0 * g * mu, 0.025);
    return (1.0 - gg) / (4.0 * UE_PI * denom * sqrt(denom));
}

float2 surfaceUv(float3 p)
{
    float3 q = PhaseAnchor.xyz + p;
    float3 axis = abs(WaterUpDepth.x) < 0.85 ? float3(1.0, 0.0, 0.0) : float3(0.0, 0.0, 1.0);
    float3 e1 = normalize(cross(WaterUpDepth.xyz, axis));
    return float2(dot(q, e1), dot(q, cross(WaterUpDepth.xyz, e1)));
}

// Hardware-bilinear Jacobian fetch from GpuShader.cs HW_FftTex (4*128 wide x 4*128 tall:
// cascade c=0 occupies x in [0, 0.25); older pair y in [0, 0.5), newer pair y in [0.5, 1.0), blended by FftMix.x).
float fftJacobianFast(float4 fftInfo, float2 planeRel)
{
    float L = fftInfo.z;
    if (L <= 1.0) return 1.0;
    float2 f = frac((fftInfo.xy + planeRel) / L) * (127.0 / 128.0) + (0.5 / 128.0);
    float uX = f.x * 0.25;
    float mixT = saturate(FftMix.x);
    float4 A0 = FftTex.SampleLevel(ClampLinear, float2(uX, (f.y + 0.0) * 0.25), 0);
    float4 B0 = FftTex.SampleLevel(ClampLinear, float2(uX, (f.y + 1.0) * 0.25), 0);
    float4 A1 = FftTex.SampleLevel(ClampLinear, float2(uX, (f.y + 2.0) * 0.25), 0);
    float4 B1 = FftTex.SampleLevel(ClampLinear, float2(uX, (f.y + 3.0) * 0.25), 0);
    float4 A = lerp(A0, A1, mixT);
    float4 B = lerp(B0, B1, mixT);
    float J = (1.0 + B.z) * (1.0 + B.w) - A.w * A.w;
    return clamp(1.0 / max(0.32, abs(J)), 0.45, 2.35);
}

// The A band is (Dx, Dy, height, Jxy). Hardware bilinear within each band;
// explicitly wrap taps at its periodic seam, where the adjacent atlas band is not water height.
float fftHeightAt(float4 info, float2 rel, int cascade, int pair)
{
    float2 f = frac((info.xy + rel) / info.z) * UE_FFT_N;
    int2 root = int2(cascade * UE_FFT_N, pair * 2 * UE_FFT_N);
    float h = 0.0;
    [branch] if (all(f < UE_FFT_N - 1))
    {
        h = FftTex.SampleLevel(ClampLinear, (float2(root) + f + 0.5) / (4.0 * UE_FFT_N), 0).z;
    }
    else
    {
        int2 i = (int2)f & (UE_FFT_N - 1);
        int2 j = (i + 1) & (UE_FFT_N - 1);
        float2 t = frac(f);
        float a = FftTex.Load(int3(root + i, 0)).z;
        float b = FftTex.Load(int3(root + int2(j.x, i.y), 0)).z;
        float c = FftTex.Load(int3(root + int2(i.x, j.y), 0)).z;
        float d = FftTex.Load(int3(root + j, 0)).z;
        h = lerp(lerp(a, b, t.x), lerp(c, d, t.x), t.y);
    }
    return h;
}

float fftCascadeDelta(float4 info, float2 rel, int cascade)
{
    float older = fftHeightAt(info, rel, cascade, 0) - fftHeightAt(info, 0.0, cascade, 0);
    float newer = fftHeightAt(info, rel, cascade, 1) - fftHeightAt(info, 0.0, cascade, 1);
    return lerp(older, newer, saturate(FftMix.x));
}

float fftWaveDelta(float3 p)
{
    if (Flags.x <= 0.5 || Fft0.z <= 1.0 || FftMix.y <= 0.0) return 0.0;
    float2 rel = float2(dot(p, FftE1.xyz), dot(p, FftE2.xyz));
    float delta = fftCascadeDelta(Fft0, rel, 0);
    if (Fft1.z > 1.0) delta += fftCascadeDelta(Fft1, rel, 1);
    return delta * FftMix.y;
}

// Two-scale coherent wave-lens curtain:
// - Broad swell windows (~16-28 m wavelength) carve unmistakable diagonal shafts separated by dark ocean gaps.
// - Finer shimmering capillary ribbons (~4-8 m) animate live light dancing inside each pillar.
float waveLensCore(float3 surfPos)
{
    float t = ProjParams.w;
    float2 s = surfaceUv(surfPos);
    // Broad coherent light shafts (stay distinct across 15-35 m horizontal integration!)
    float2 m1 = s * 0.095 + float2(t * 0.065, -t * 0.042);
    float2 m2 = float2(s.x * 0.80 - s.y * 0.60, s.x * 0.60 + s.y * 0.80) * 0.135 + float2(-t * 0.055, t * 0.072);
    float swellA = 0.5 + 0.5 * sin(m1.x * 2.5 + sin(m1.y * 1.7 + t * 0.18) * 1.15);
    float swellB = 0.5 + 0.5 * cos(m2.x * 2.9 + sin(m2.y * 2.1 - t * 0.15) * 0.95);
    // Sharp sparse shaft windows (zero in wide troughs, bright concentrated columns)
    float macroShaft = pow(saturate(swellA * swellB * 1.55 - 0.18), 2.35);

    // Finer undulating sub-ribbons inside each shaft
    float2 f1 = s * 0.34 + float2(t * 0.21, -t * 0.14);
    float fineWave = sin(f1.x * 2.8 + sin(f1.y * 2.3 + t * 0.28) * 0.85);
    float ribbon = pow(saturate(1.0 - abs(fineWave) * 1.45), 2.2);

    return saturate(macroShaft * (0.65 + 1.15 * ribbon) + ribbon * swellA * 0.18);
}

float rayCurtain(float3 surfPos)
{
    float waveLens = waveLensCore(surfPos);
    float fftGain = 1.0;
    if (Flags.x > 0.5 && Fft0.z > 1.0)
    {
        float2 planeRel = float2(dot(surfPos, FftE1.xyz), dot(surfPos, FftE2.xyz));
        fftGain = fftJacobianFast(Fft0, planeRel);
    }
    return saturate(waveLens * fftGain);
}

// World-space multi-octave capillary & gravity wave facet carrier at the surface intersection point (rd * surface):
// because Snell's window radius scales physically with depth as R(d) = d * tan(48.61 deg) ~= 1.135 * d,
// world-meter waves (~1.1 m, ~2.6 m, ~6.0 m) naturally form sweeping lobes at shallow dives (2-4 m)
// and dense shimmering concentric ripples framing the circular rim at deeper dives (12-30 m).
float snellWaveFacet(float3 surfPos)
{
    float t = ProjParams.w;
    float2 s = surfaceUv(surfPos);
    float2 a = s * 0.92 + float2(t * 0.42, -t * 0.28);
    float2 b = float2(s.x * 0.78 - s.y * 0.62, s.x * 0.62 + s.y * 0.78) * 1.95 + float2(-t * 0.55, t * 0.36);
    float2 c = float2(s.x * 0.52 + s.y * 0.85, -s.x * 0.85 + s.y * 0.52) * 0.44 + float2(t * 0.22, t * 0.19);
    float w1 = 0.5 + 0.5 * sin(a.x * 2.4 + sin(a.y * 1.8 + t * 0.45) * 1.15);
    float w2 = 0.5 + 0.5 * cos(b.x * 2.7 + sin(b.y * 2.2 - t * 0.58) * 0.95);
    float w3 = 0.5 + 0.5 * sin(c.x * 2.1 + cos(c.y * 1.9 + t * 0.28) * 1.10);
    float facet = saturate(w1 * 0.42 + w2 * 0.36 + w3 * 0.22);
    if (Flags.x > 0.5 && Fft0.z > 1.0)
    {
        float2 planeRel = float2(dot(surfPos, FftE1.xyz), dot(surfPos, FftE2.xyz));
        facet = saturate(facet * (0.65 + 0.45 * fftJacobianFast(Fft0, planeRel)));
    }
    return facet;
}

// Sharp cellular Voronoi edge distance + analytic gradient for gradient-derived RGB chromatic caustics
// (2 Voronoi searches instead of 6: saves ~1,000 ALU per underwater pixel while sharpening filaments).
float causticEdge(float2 p, float t, out float2 grad)
{
    float2 cell = floor(p), f = frac(p);
    float d1 = 4.0, d2 = 4.0;
    float2 r1 = float2(1.0, 0.0), r2 = float2(0.0, 1.0);
    [loop] for (int y = -1; y <= 1; y++)
    {
        [loop] for (int x = -1; x <= 1; x++)
        {
            float2 o = float2(x, y);
            float2 a = cell + o;
            float3 h = hash33(float3(a, 1.7));
            float2 r = o + 0.5 + 0.33 * sin(h.xy * 6.283185 + t * (0.45 + 0.35 * h.z)) - f;
            float dist = dot(r, r);
            if (dist < d1) { d2 = d1; r2 = r1; d1 = dist; r1 = r; }
            else if (dist < d2) { d2 = dist; r2 = r; }
        }
    }
    float l1 = sqrt(d1), l2 = sqrt(d2);
    grad = r1 / max(l1, 1e-4) - r2 / max(l2, 1e-4);
    return l2 - l1;
}

float causticNet(float2 p, float t)
{
    float2 g;
    return pow(saturate(1.0 - causticEdge(p, t, g) * 3.85), 3.6);
}

// Exact match to BillboardWater.hlsli HW_CloudShadowT: projects along CascadeSun.xyz to cloud base CascadeSun.w.
float cloudShadowAt(float3 posCamRel)
{
    if (Flags.z < 0.5 || CascadeE1.w < 0.5 || CascadeE2.w <= 1e-4) return 1.0;
    uint cw, ch, ce;
    CloudShadowTex.GetDimensions(cw, ch, ce);
    if (cw == 0 || ce < 2) return 1.0;
    float3 radial = posCamRel - CascadePlanet.xyz;
    float radius = sqrt(max(dot(radial, radial), 1.0));
    float sunCos = max(dot(CascadeSun.xyz, radial / radius), 0.14);
    float3 pHit = posCamRel + CascadeSun.xyz * max(0.0, (CascadeSun.w - radius) / sunCos);
    float2 uvMeters = float2(dot(pHit, CascadeE1.xyz), dot(pHit, CascadeE2.xyz));
    float2 nearPos = (uvMeters - CascadeNear.xy) / max(CascadeNear.z, 1.0);
    float2 farPos = (uvMeters - CascadeFar.xy) / max(CascadeFar.z, 1.0);
    float nearEdge = max(abs(nearPos.x), abs(nearPos.y));
    float farEdge = max(abs(farPos.x), abs(farPos.y));
    float farMix = smoothstep(0.72, 0.92, nearEdge);
    float nearT = 1.0, farT = 1.0;
    if (farMix < 1.0)
        nearT = CloudShadowTex.SampleLevel(ClampLinear, float3(nearPos * 0.5 + 0.5, 0.0), 0.0);
    if (farMix > 0.0 && farEdge < 1.0)
    {
        farT = CloudShadowTex.SampleLevel(ClampLinear, float3(farPos * 0.5 + 0.5, 1.0), 0.0);
        farT = lerp(farT, 1.0, smoothstep(0.88, 1.0, farEdge));
    }
    float m = lerp(nearT, farT, farMix);
    return (m >= 0.0 && m <= 2.0) ? saturate(m) : 1.0;
}

// 2-tap screen-space volumetric shadow march along refracted sunlight (fast & soft penumbras).
// Samples Hi-Z mip 1 via PUL-77 integer .Load (never bilinear SampleLevel, which blurs 65000 m sky into hulls),
// carving real dark shadow cones behind the astronaut, hulls, rocks, and reefs.
float volumetricShadow(float3 p, float3 sunRay, bool useHiz, uint hw, uint hh)
{
    static const float kSteps[2] = { 1.4, 4.6 };
    float lit = 1.0;
    [unroll] for (int k = 0; k < 2; k++)
    {
        float3 q = p + sunRay * kSteps[k];
        float qViewZ = dot(q, CamFwd.xyz);
        if (qViewZ <= 0.15) continue;
        float2 u = projectUv(q);
        if (all(u > float2(0.01, 0.01)) && all(u < float2(0.99, 0.99)))
        {
            float occZ = 10000.0;
            if (useHiz)
            {
                uint2 hiCoord = min(uint2(u * ScreenRes.xy) >> 1, uint2(hw - 1, hh - 1));
                float hz = HiZTex.Load(int3(hiCoord, 1)).g;
                if (hz > 0.05 && hz < 59000.0) occZ = hz;
            }
            if (occZ >= 9999.0)
            {
                float raw = rawDepthAtUv(u);
                if (raw > 1e-7 && raw < 1.0 - 1e-7) occZ = viewDepth(raw);
            }
            float delta = qViewZ - occZ;
            if (delta > 0.18 && delta < 18.0)
                lit *= lerp(0.16, 0.65, smoothstep(7.0, 18.0, delta));
        }
    }
    return lit;
}

// 8-shell unjittered analytical 3D ray-to-mote photographic micro-plankton & specular micro-bubbles.
// Fixed logarithmic depth shells, one world-anchored cell lookup per shell, true perpendicular ray distance.
// ~82% organic sunlit micro-plankton specks, ~18% buoyant refractive micro-bubble spheres.
// v0.2.4: cellFade eliminates half-cut motes at cube boundaries with zero extra lookups.
// Returns un-scaled HDR (caller applies snowLum / Controls.z / sub).
float3 marineMotes(float3 rd, float start, float endT, float3 sr, float upDotSr, float bioFactor,
                   float3 nearTint, float3 midTint, float3 farTint, float waterPlane)
{
    static const float kShellT[8] = { 1.10, 1.75, 2.80, 4.45, 7.00, 10.9, 16.8, 25.0 };
    static const float kShellCell[8] = { 0.30, 0.44, 0.64, 0.92, 1.32, 1.88, 2.65, 3.65 };
    float3 accum = 0.0;
    float time = ProjParams.w;
    float3 up = WaterUpDepth.xyz;
    float3 axis = abs(up.x) < 0.85 ? float3(1.0, 0.0, 0.0) : float3(0.0, 0.0, 1.0);
    float3 hx = normalize(cross(up, axis));
    float3 hz = cross(up, hx);
    float sunGlint = pow(saturate(dot(rd, sr)), 6.0);
    [loop] for (int i = 0; i < 8; i++)
    {
        float tShell = kShellT[i];
        if (tShell <= start + 0.15 || tShell >= endT) continue;
        float cell = kShellCell[i];
        float fi = (float)i;
        // Gentle horizontal sinusoidal ocean current + subtle upward drift (world-anchored through PhaseAnchor).
        float3 drift = hx * (sin(time * 0.21 + fi * 1.7) * 0.35 + time * 0.045)
                     + hz * (cos(time * 0.18 + fi * 2.3) * 0.35 - time * 0.032)
                     + up * (time * 0.032);
        float3 id = floor((PhaseAnchor.xyz + rd * tShell + drift) / cell);
        float3 hid = id + fi * 19.7;
        if (hash31(hid + 11.0) < 0.46) continue; // ~54% raw occupancy before cellFade
        float3 rnd = hash33(hid);
        float popRnd = hash31(hid + 5.3);
        bool bubble = popRnd < 0.18;
        float3 centre = 0.28 + 0.44 * rnd + 0.04 * sin(time * (bubble ? 1.6 : 0.7 + rnd.z * 0.6) + rnd * 6.283185);
        float3 motePos = (id + centre) * cell - PhaseAnchor.xyz - drift;
        float tHit = dot(motePos, rd);
        if (tHit <= start + 0.15 || tHit >= endT - 0.05) continue;
        float dPerp = length(motePos - rd * tHit);
        float baseR, rad, outer;
        if (bubble)
        {
            baseR = 0.0018 + 0.0032 * rnd.x;
            rad = clamp(max(baseR, tHit * 0.00068), 0.0016, tHit * 0.0034);
            outer = rad * 1.35;
        }
        else
        {
            baseR = 0.0024 + 0.0040 * rnd.x;
            rad = clamp(max(baseR, tHit * 0.00080), 0.0020, tHit * 0.0042);
            outer = rad * 1.70;
        }
        // Project motePos back onto the shell sphere to compute cellFade — eliminates half-cut motes at cube boundaries
        float moteDist = max(length(motePos), 1e-4);
        float3 projWorld = PhaseAnchor.xyz + drift + motePos * (tShell / moteDist);
        float3 qFrac = projWorld / cell - id;
        float wallDist = min(min(min(qFrac.x, 1.0 - qFrac.x), min(qFrac.y, 1.0 - qFrac.y)), min(qFrac.z, 1.0 - qFrac.z)) * cell;
        float cellFade = smoothstep(outer * 1.15, outer * 2.40 + 0.025 * cell, wallDist);
        float disc = 0.0;
        if (bubble)
        {
            // Realistic tiny refractive sphere: top-sun pinpoint highlight + soft subtle Fresnel rim
            float x = dPerp / max(rad, 1e-5);
            float sphereMask = 1.0 - smoothstep(0.75, 1.15, x);
            float edgeFresnel = smoothstep(0.42, 0.92, x) * sphereMask * 0.52;
            float3 perpVec = motePos - rd * tHit;
            float glintAlign = saturate(dot(perpVec / max(dPerp, 1e-5), sr) * 0.5 + 0.5);
            float specGlint = exp(-x * x * 5.2) * (0.50 + 0.95 * glintAlign);
            disc = (specGlint + edgeFresnel + sphereMask * 0.14) * cellFade;
        }
        else
        {
            // Crisp organic micro-plankton speck: smooth bright sunlit core + delicate micro-halo
            float core = exp(-dPerp * dPerp / max(rad * rad * 0.36, 1e-7));
            float halo = exp(-dPerp * dPerp / max(outer * outer * 0.52, 1e-7)) * 0.26;
            disc = (core + halo) * cellFade;
        }
        if (disc > 0.005)
        {
            float zM = max(0.0, waterPlane - dot(motePos, up));
            float3 surf = motePos + sr * (zM / upDotSr);
            float lens = waveLensCore(surf);
            float spark = bubble ? (0.25 + 2.0 * lens + 1.4 * sunGlint) : (0.32 + 0.96 * lens);
            float3 tint = lerp(lerp(nearTint, midTint, smoothstep(2.0, 6.0, tHit)), farTint, smoothstep(8.0, 20.0, tHit));
            float weight = lerp(0.80, 0.30, smoothstep(2.0, 25.0, tHit));
            float fade = smoothstep(start + 0.15, start + 0.65, tHit) * (1.0 - smoothstep(endT - 0.55, endT - 0.05, tHit));
            float3 atten = exp(-Extinction.rgb * (zM * 0.24 + tHit * 0.14));
            float3 lit = tint * (spark * (bubble ? 0.85 : 1.0));
            if (!bubble)
                lit += float3(0.14, 0.78, 1.25) * (bioFactor * smoothstep(16.0, 22.0, tHit) * 0.30);
            accum += lit * (disc * weight * fade) * atten;
        }
    }
    return accum;
}

float ueU(float3 p) { return hash31(p); }

void addSolidBubble(inout float3 acc, float3 p, float3 rd, float3 sr, float3 sigmaPath, float start, float endT,
                    float r, float pixAng, float3 litCol)
{
    float tc = dot(p, rd);
    float nearMin = max(start, 0.16);
    if (tc < nearMin || tc >= endT) return;
    float nearFade = smoothstep(nearMin, nearMin + 0.18, tc);
    float rEff = max(r, tc * pixAng * 0.7);
    float3 perp = p - rd * tc;
    float rho = length(perp) / max(rEff, 1e-5);
    if (rho > 1.3) return;
    float x = rho;
    float sphereMask = 1.0 - smoothstep(0.75, 1.15, x);
    float edgeFresnel = smoothstep(0.42, 0.92, x) * sphereMask * 0.55;
    float glintAlign = saturate(dot(perp / max(length(perp), 1e-5), sr) * 0.5 + 0.5);
    float specGlint = exp(-x * x * 5.2) * (0.50 + 0.95 * glintAlign);
    float mask = saturate(specGlint + edgeFresnel + sphereMask * 0.16) * (r / rEff) * (r / rEff) * nearFade;
    if (mask < 0.004) return;
    acc += litCol * mask * exp(-sigmaPath * tc);
}

float3 characterBubbles(float3 rd, float start, float endT, float3 sr, float3 sigmaPath, float3 litCol)
{
    float3 acc = 0.0;
    float3 up = WaterUpDepth.xyz;
    float time = ProjParams.w;
    float pixAng = 2.0 / max((1.0 / max(CamUp.w, 1e-5)) * ScreenRes.y, 1.0);
    float3 hint = abs(up.z) < 0.9 ? float3(0.0, 0.0, 1.0) : float3(1.0, 0.0, 0.0);
    float3 sx = normalize(cross(up, hint));
    float3 sz = cross(sx, up);
    float eyeDepthS = WaterUpDepth.w;

    [branch] if (BodyBurst.w >= 0.0)
    {
        float since = BodyBurst.w >= 1000.0 ? BodyBurst.w - 1000.0 : BodyBurst.w;
        int count = BodyBurst.w >= 1000.0 ? 7 : 12;
        float originDepth = eyeDepthS - dot(BodyBurst.xyz, up);
        [loop] for (int b = 0; b < 12; b++)
        {
            if (b >= count) break;
            float3 hp = float3((float)b, 7.0, 3.0);
            float t = since - 0.06 * (float)b;
            float u = ueU(hp);
            float r = 0.0005 + 0.0245 * u * u * u;
            float vr = r < 0.005 ? 0.20 + 0.15 * ueU(hp + 1.7) : 0.711 * sqrt(9.81 * 2.0 * r);
            float life = originDepth / max(vr, 1e-4);
            float maxT = min(8.0, life);
            if (t <= 0.0 || t >= maxT) continue;
            float lifeFade = saturate((maxT - t) * 4.0);
            float an = ueU(hp + 2.3) * 6.2831853;
            float3 around = sx * cos(an) + sz * sin(an);
            float w = ueU(hp + 4.1) * 6.28 + t * (4.0 + 5.0 * ueU(hp + 5.9));
            float3 p = BodyBurst.xyz + up * (vr * t) + around * (0.02 + 0.05 * t * ueU(hp + 8.2)) + (sx * cos(w) + sz * sin(w)) * 0.01;
            addSolidBubble(acc, p, rd, sr, sigmaPath, start, endT, r, pixAng, litCol * lifeFade);
        }
    }

    // EventPos[0] = dive entry burst (UnderParticles slot 0, kind 1)
    [branch] if (EventPos[0].w >= 0.0)
    {
        float4 ev = EventPos[0];
        float since = ev.w - floor(ev.w / 100.0) * 100.0;
        float U = EventMeta[0].x;
        float F = U * U / (9.81 * 0.25);
        int count = (int)clamp(6.0 + 36.0 * saturate((F - 1.0) / 12.0), 6.0, 20.0);
        float originDepth = eyeDepthS - dot(ev.xyz, up);
        float pinch = 2.2 * sqrt(0.25 / 9.81);
        [loop] for (int b = 0; b < 20; b++)
        {
            if (b >= count) break;
            float3 hp = float3((float)b, 13.0, 5.0);
            float t = since - ueU(hp) * pinch * 1.5;
            float u = ueU(hp + 1.1);
            float r = 0.0005 + 0.0245 * u * u * u;
            float vr = r < 0.005 ? 0.20 + 0.15 * ueU(hp + 2.2) : 0.711 * sqrt(9.81 * 2.0 * r);
            float an = ueU(hp + 3.3) * 6.2831853, rad = 0.05 + 0.3 * sqrt(ueU(hp + 4.4));
            float down0 = -min(U * pinch, 1.5) * ueU(hp + 5.5);
            float3 startP = ev.xyz + (sx * cos(an) + sz * sin(an)) * rad + up * down0;
            float life = (originDepth - down0) / max(vr, 1e-4);
            float maxT = min(8.0, life);
            if (t <= 0.0 || t >= maxT) continue;
            float lifeFade = saturate((maxT - t) * 4.0);
            float w = ueU(hp + 6.6) * 6.28 + t * (4.0 + 5.0 * ueU(hp + 7.7));
            float3 p = startP + up * (vr * t) + (sx * cos(w) + sz * sin(w)) * 0.012;
            addSolidBubble(acc, p, rd, sr, sigmaPath, start, endT, r, pixAng, litCol * lifeFade);
        }
    }

    // EventPos[1] = jetpack bubble stream (UnderParticles slot 5, kind 3)
    [branch] if (EventPos[1].w >= 0.0)
    {
        float4 ev = EventPos[1];
        float off = ev.w - floor(ev.w / 100.0) * 100.0;
        float n0 = floor((time - off) * 24.0);
        float3 vB = EventMeta[1].xyz;
        [loop] for (int k = 0; k < 24; k++)
        {
            float n = n0 - (float)k;
            float3 hp = float3(n, 32.0, 7.0);
            float s = time - (n + ueU(hp)) / 24.0;
            if (s <= 0.0) continue;
            if (s > 8.0) break;
            float u = ueU(hp + 1.4);
            float r = 0.0005 + 0.0245 * u * u * u;
            float vr = r < 0.005 ? 0.20 + 0.15 * ueU(hp + 2.5) : 0.711 * sqrt(9.81 * 2.0 * r);
            float an = ueU(hp + 3.6) * 6.2831853;
            float3 kick = (sx * cos(an) + sz * sin(an)) * (0.25 * (0.4 + 0.6 * ueU(hp + 4.7)));
            float3 startP = ev.xyz - vB * max(s - off, 0.0) + kick * saturate(s / 0.25);
            float life = (eyeDepthS - dot(startP, up)) / max(vr, 1e-4);
            float maxS = min(8.0, life);
            if (life <= 0.0 || s >= maxS) continue;
            float lifeFade = saturate((maxS - s) * 4.0);
            float w = ueU(hp + 5.8) * 6.28 + s * (4.0 + 5.0 * ueU(hp + 6.9));
            float3 p = startP + up * (vr * s) + (sx * cos(w) + sz * sin(w)) * 0.012;
            addSolidBubble(acc, p, rd, sr, sigmaPath, start, endT, r, pixAng, litCol * lifeFade);
        }
    }

    // EventPos[2] = hand tool bubbles (welder) or settling dust (grinder / drill, UnderParticles slot 6, kind 4)
    [branch] if (EventPos[2].w >= 0.0)
    {
        float4 ev = EventPos[2];
        float off = ev.w - floor(ev.w / 100.0) * 100.0;
        float3 P = EventMeta[2].xyz;
        float tool = P.x;
        bool isWeld = tool < 1.5;
        float rate = isWeld ? 16.0 : 12.0;
        float n0 = floor((time - off) * rate);
        float3 partCol = isWeld ? litCol : litCol * (tool > 2.5 ? float3(0.62, 0.58, 0.52) : float3(0.34, 0.34, 0.36));
        float settle = max(P.y, 0.002);
        [loop] for (int k = 0; k < 20; k++)
        {
            float n = n0 - (float)k;
            float3 hp = float3(n, 55.0, 11.0);
            float s2 = time - (n + 0.3 * ueU(hp)) / rate;
            if (s2 <= 0.0) continue;
            if (s2 > 6.0) break;
            float u = ueU(hp + 2.3);
            float r = (ueU(hp + 1.2) < 0.6) ? (0.005 + 0.0075 * u) : (0.0005 + 0.004 * u * u);
            float vr = r < 0.005 ? 0.20 + 0.15 * ueU(hp + 3.4) : 0.711 * sqrt(9.81 * 2.0 * r);
            float an = ueU(hp + 4.5) * 6.2831853;
            float3 startP = ev.xyz + (sx * cos(an) + sz * sin(an)) * 0.04;
            float depth0 = eyeDepthS - dot(startP, up);
            float life = isWeld ? (depth0 / max(vr, 1e-4)) : (depth0 > 0.0 ? 6.0 : 0.0);
            float maxS2 = min(6.0, life);
            if (life <= 0.0 || s2 >= maxS2) continue;
            float lifeFade = saturate((maxS2 - s2) * 4.0);
            float vertDisp = isWeld ? (vr * s2) : -(settle * s2);
            float w = ueU(hp + 5.6) * 6.28 + s2 * (isWeld ? (4.0 + 5.0 * ueU(hp + 6.7)) : (2.5 + 3.0 * ueU(hp + 6.7)));
            float sway = isWeld ? 0.01 : (0.015 + 0.04 * s2);
            float3 p = startP + up * vertDisp + (sx * cos(w) + sz * sin(w)) * sway;
            addSolidBubble(acc, p, rd, sr, sigmaPath, start, endT, r, pixAng, partCol * lifeFade);
        }
    }
    return acc;
}


float4 ps_main(VOut input) : SV_Target
{
    int2 pixel = clamp(int2(input.pos.xy), int2(0, 0), int2(ScreenRes.xy) - 1);
    float4 base = SceneTex.Load(int3(pixel, 0));
    if (WaterUpDepth.w <= 0.002 && RoomMin.w < 0.5) return base;

    float2 uv = (float2(pixel) + 0.5) * ScreenRes.zw;
    float3 wr = screenRay(uv);
    float rdLen = length(wr);
    float3 rd = wr / max(rdLen, 1e-6);

    float raw = DepthTex.Load(int3(pixel, 0));
    bool sky = raw <= 1e-7 || raw >= 1.0 - 1e-7;
    float sceneDist = sky ? 10000.0 : viewDepth(raw) * rdLen;

    // A dry eye and a submerged exit can coexist. Integrate only beyond that exit.
    float start = 0.0;
    float elev = dot(rd, WaterUpDepth.xyz);
    float baseWaterPlane = WaterUpDepth.w;
    float waterPlane = baseWaterPlane;
    float refDepth = baseWaterPlane;
    float exitWave = 0.0;
    float sub = smoothstep(0.002, 0.25, baseWaterPlane);
    if (RoomMin.w > 0.5)
    {
        start = RoomMax.w > 0.5 ? HW_ExactRoomExit(rd) : -1.0;
        if (start < 0.0) start = roomExit(rd);
        if (sceneDist <= start + 0.05) return base;
        float3 exitPoint = rd * start;
        exitWave = fftWaveDelta(exitPoint);
        waterPlane = baseWaterPlane + exitWave;
        float exitDepth = waterPlane - dot(exitPoint, WaterUpDepth.xyz);
        if (exitDepth <= -0.02) return base;
        refDepth = max(0.0, exitDepth);
        sub = smoothstep(-0.02, 0.06, exitDepth);
    }
    if (sub <= 0.0001) return base;
    float startH = dot(rd * start, WaterUpDepth.xyz);
    float flatSurface = elev > 0.002 ? min(start + refDepth / elev, start + 260.0) : start + 260.0;
    float surfWaveRaw = (elev > 0.002 && flatSurface < 250.0) ? clamp(fftWaveDelta(rd * flatSurface), -2.5, 2.5) : 0.0;
    // Damp distant trough shift near the horizon and floor localRefDepth so a far wave trough never collapses surface -> 0.
    float surfWave = surfWaveRaw * smoothstep(0.02, 0.25, elev);
    float localWaterPlane = baseWaterPlane + surfWave;
    float localRefDepth = max(refDepth > 0.0 ? refDepth * 0.25 : 0.0, localWaterPlane - startH);
    float surface = elev > 0.002 ? min(start + localRefDepth / elev, start + 260.0) : start + 260.0;
    bool liveFftWave = Flags.x > 0.5 && FftMix.y > 0.0;
    // Evaluate wave height at the actual hit point for geometry classification (reused in caustics below),
    // so a distant wave trough behind a nearby submerged rock/hull never misclassifies it as isUnderside.
    float hitWave = (!sky && sceneDist < 250.0) ? clamp(fftWaveDelta(rd * sceneDist), -2.5, 2.5) : 0.0;
    float hitWaterPlane = baseWaterPlane + hitWave;
    float hitRefDepth = max(0.0, hitWaterPlane - startH);
    float heightTol = liveFftWave
        ? (0.14 + 0.006 * min(hitRefDepth, 25.0))
        : (0.35 + 0.010 * min(hitRefDepth, 25.0));
    float hitH = elev * sceneDist;
    bool isUnderside = elev > 0.002 && (sky || (hitH >= hitWaterPlane - heightTol));
    bool geometry = !sky && !isUnderside;
    float endT = isUnderside ? (sky ? surface : min(sceneDist, max(surface, 0.05))) : min(sceneDist, start + 260.0);
    float path = max(0.0, endT - start);
    if (path <= 0.001) return base;

    // Snell's window: physical critical angle 48.61 deg from zenith => cos(48.61 deg) = 0.6612,
    // modulated by world-space capillary/gravity wave facets (Lynch 2015) so the circular edge ripples
    // naturally and scales physically in wave density with player depth R(d) = d * tan(48.61 deg).
    float snellSurfRipple = (isUnderside && surface < 240.0) ? snellWaveFacet(rd * surface) : 0.5;
    float elevSnell = elev + (snellSurfRipple - 0.5) * 0.095;
    float snellEdge = smoothstep(0.605, 0.680, elevSnell) * (isUnderside ? 1.0 : 0.0);
    float snellCore = smoothstep(0.655, 0.735, elevSnell) * (isUnderside ? 1.0 : 0.0);

    // Refracted sunlight direction pointing UPWARD toward the surface light source.
    float sunLenSq = dot(Sun.xyz, Sun.xyz);
    float3 sunDir = sunLenSq > 1e-6 ? Sun.xyz * rsqrt(sunLenSq) : WaterUpDepth.xyz;
    float3 downRefr = refract(-sunDir, WaterUpDepth.xyz, 1.0 / 1.333);
    float3 sr = length(downRefr) > 1e-4 ? normalize(-downRefr) : normalize(sunDir + WaterUpDepth.xyz * 0.45);
    if (dot(sr, WaterUpDepth.xyz) < 0.14) sr = normalize(sunDir + WaterUpDepth.xyz * 0.45);

    float solar = saturate(dot(sunDir, WaterUpDepth.xyz) * 6.5);
    float moonLenSq = dot(Moon.xyz, Moon.xyz);
    float3 mDir = moonLenSq > 1e-6 ? Moon.xyz * rsqrt(moonLenSq) : -sunDir;
    float lunar = moonLenSq > 1e-6 ? saturate(dot(mDir, WaterUpDepth.xyz) * 6.5) * saturate(Moon.w) * (1.0 - solar) : 0.0;
    if (lunar > solar)
    {
        float3 mRefr = refract(-mDir, WaterUpDepth.xyz, 1.0 / 1.333);
        sr = length(mRefr) > 1e-4 ? normalize(-mRefr) : normalize(mDir + WaterUpDepth.xyz * 0.25);
        if (dot(sr, WaterUpDepth.xyz) < 0.14) sr = normalize(mDir + WaterUpDepth.xyz * 0.25);
    }
    float upDotSr = max(dot(sr, WaterUpDepth.xyz), 0.14);
    float mu = dot(rd, sr);

    float3 color = base.rgb;

    // 1. Depth-guarded underwater refraction shimmer on mid/far submerged geometry only (never blurs astronaut/HUD).
    if (Controls.w > 0.0 && geometry && path > 2.5 && RoomMin.w < 0.5)
    {
        float3 shimP = (PhaseAnchor.xyz + rd * min(path, 16.0)) * 0.38;
        float2 delta = float2(
            noise3(shimP + float3(ProjParams.w * 0.16, 0.0, 0.0)) - 0.5,
            noise3(shimP * 1.15 - float3(0.0, ProjParams.w * 0.13, 19.0)) - 0.5) * 2.0;
        float2 du = delta * min(1.35, Controls.w * 1.25) * smoothstep(2.5, 11.0, path) * ScreenRes.zw;
        float2 tap = uv + du;
        if (all(tap > ScreenRes.zw) && all(tap < 1.0 - ScreenRes.zw))
        {
            float tapped = depthDistance(tap);
            if (abs(tapped - sceneDist) < max(1.4, 0.20 * sceneDist) && tapped >= 3.0)
                color = SceneTex.SampleLevel(ClampLinear, tap, 0).rgb;
        }
    }

    // 2. Physically continuous Beer-Lambert spectral absorption + deep cinematic pelagic volume.
    // Identical optical path law for submerged geometry AND overhead water underside eliminates
    // hard waterline bands, horizon laser lines, and distant ocean-tile cutouts!
    float frameLight = max(WaterHue.w, 0.015);
    float hdrScale = max(frameLight * 2.6, 0.04);
    float hueLum = max(dot(WaterHue.rgb, float3(0.2126, 0.7152, 0.0722)), 0.05);
    float depthDarken = max(0.18, exp(-refDepth * 0.022));
    float dayScale = solar + lunar * 0.22;
    float3 levelCol = WaterHue.rgb * (hdrScale * (0.12 + 0.16 * dayScale) * depthDarken / hueLum);

    float isGreen = (SunColor.w > 0.5 && SunColor.w < 1.5) ? 1.0 : 0.0;
    float upPow = lerp(10.0, 5.5, isGreen);
    float downPow = lerp(7.5, 3.8, isGreen);
    float tyler = elev >= 0.0
        ? pow(upPow, min(elev, 0.65) * 0.68)
        : pow(downPow, max(elev, -1.0) * 0.92);

    // 3-strata 3D world-space volumetric turbidity & pelagic silt curtains (true 3D camera parallax).
    float tCur = ProjParams.w;
    float3 s1 = (PhaseAnchor.xyz + rd * min(path, 16.0) + float3(tCur * 0.20, 0.0, -tCur * 0.12)) * 0.085;
    float3 s2 = (PhaseAnchor.xyz + rd * min(path, 42.0) + float3(-tCur * 0.14, tCur * 0.06, tCur * 0.16)) * 0.036;
    float3 s3 = (PhaseAnchor.xyz + rd * min(path, 92.0)) * 0.015;
    float turb1 = noise3(s1) - 0.5;
    float turb2 = noise3(s2 + 13.7) - 0.5;
    float turb3 = noise3(s3 + 29.3) - 0.5;
    float turbidity = clamp(1.0 + turb1 * 0.34 + turb2 * 0.44 + turb3 * 0.34, 0.45, 1.65);

    float depthMid = max(0.0, waterPlane - dot(rd * (start + min(path, 70.0) * 0.45), WaterUpDepth.xyz));
    float3 spectralDepth = exp(-Extinction.rgb * (depthMid * 0.28));
    float3 spectralTint = spectralDepth / max(max(spectralDepth.g, spectralDepth.b), 0.10);
    float3 verticalShift = lerp(float3(0.42, 0.70, 1.15), float3(0.74, 1.28, 0.98), smoothstep(-0.35, 0.45, elev));
    // Horizontal sapphire/teal depth strata: strongest looking level, fades smoothly with elevation (no horizon seam).
    float strataHoriz = 1.0 - smoothstep(0.0, 0.40, abs(elev));
    float strata = sin(depthMid * 0.16 + turb2 * 3.2 + elev * 2.0) * strataHoriz;
    verticalShift *= float3(1.0 - 0.07 * strata, 1.0 + 0.05 * strata, 1.0 + 0.09 * strata) * (1.0 + 0.07 * strata * turb1);

    float cloudMid = cloudShadowAt(rd * (start + min(path * 0.5, 35.0)));
    float cloudFactor = (1.0 - 0.38 * Sun.w) * cloudMid;
    float daylight = dayScale * cloudFactor;

    // Dual-lobe Henyey-Greenstein Mie forward-scattering solar/lunar aureole
    float miePhase = 0.74 * hg(mu, 0.85) + 0.26 * hg(mu, 0.38);
    float3 sunScatterCol = lerp(float3(0.24, 0.84, 1.0), float3(0.45, 0.94, 0.78), isGreen) * SunColor.rgb;
    float3 mieGlow = sunScatterCol * (hdrScale * depthDarken * daylight * min(miePhase, 4.5) * 0.26)
                   * exp(-Extinction.rgb * (refDepth * 0.20));

    // Keep the TIR surround deep dark sapphire/indigo (matching real underwater Snell photography:
    // rays hitting the surface outside 48.61 deg totally internally reflect the dark depths below,
    // NOT the bright overhead sky). Zero change at horizon/downward (elev <= 0.06) so pelagic scatter stays seamless.
    float tirDark = smoothstep(0.06, 0.34, elev) * (1.0 - snellEdge) * (isUnderside ? 1.0 : 0.0);
    float tirBand = smoothstep(0.18, 0.38, elev) * (1.0 - smoothstep(0.52, 0.64, elevSnell)) * (isUnderside ? 1.0 : 0.0);
    float3 tirShimmer = 0.0;
    if (tirBand > 0.005 && surface < 240.0)
    {
        float crest = pow(saturate(snellSurfRipple * 1.12), 2.3);
        float3 tirTint = lerp(float3(0.03, 0.18, 0.42), float3(0.14, 0.58, 0.84), crest);
        float distDamp = exp(-surface * 0.026);
        tirShimmer = tirTint * (hdrScale * depthDarken * tirBand * (0.28 * crest) * (0.22 + 0.78 * daylight))
                   * exp(-Extinction.rgb * (surface * 0.14)) * distDamp;
    }

    float3 tirOceanScale = lerp(float3(1.0, 1.0, 1.0), float3(0.14, 0.25, 0.46), tirDark);
    float3 ocean = levelCol * tyler * spectralTint * verticalShift * turbidity * tirOceanScale
                 + mieGlow * (1.0 - 0.55 * tirDark)
                 + tirShimmer;

    // Softly tame over-hot dry-air specular reflections on submerged ice/metal before spectral Beer-Lambert.
    if (geometry)
    {
        float specSuppress = (1.0 - exp(-refDepth * 0.16)) * sub;
        color = color / (1.0 + max(color - 0.75, 0.0) * (0.65 * specSuppress));
    }

    // Continuous per-channel Beer-Lambert transmittance + distance fog (identical across geometry & water underside).
    // Close objects (2-5 m astronaut) stay crisp; mid-range (10-35 m) gets natural aqua spectral depth;
    // distant cliffs & far ocean-tile underside edges (>65 m) dissolve seamlessly into deep pelagic blue!
    float3 sigmaPath = max(Extinction.rgb * float3(0.42, 0.36, 0.32), float3(0.068, 0.026, 0.017));
    float3 T_spec = exp(-sigmaPath * path);
    float fogRate = max(0.020, Extinction.w * 0.36);
    float T_vis = exp(-path * fogRate);
    // Inside Snell's window looking up at the bright sky, let Waters.Sea's Beer-Lambert transmitted sky/clouds
    // pass cleanly without double-fogging; outside Snell's window keep full deep pelagic extinction.
    float farExt = 1.0 - smoothstep(100.0, 210.0, path);
    float3 T_nonSnell = T_spec * (0.35 + 0.65 * T_vis) * farExt;
    float3 T_eff = lerp(T_nonSnell, lerp(T_spec, float3(1.0, 1.0, 1.0), 0.97), snellEdge);
    float3 underwaterCol = color * T_eff + ocean * (1.0 - T_eff);
    color = sub >= 0.9999 ? underwaterCol : lerp(color, underwaterCol, sub);

    // v0.2.5: wave-crest-broken Horvath & Varju (1995) prismatic dispersion right at cos(48.61 deg) = 0.6612:
    // outer warm golden-amber band (red critical angle 48.71 deg) separated cleanly from inner electric
    // turquoise-cyan band (blue critical angle 48.27 deg), modulated STRICTLY by glittering wave crests
    // (zero flat floor, so dark navy troughs cut naturally through the rim like real underwater photography).
    if (isUnderside && surface < 240.0 && elev > 0.52 && elev < 0.78)
    {
        float elevWarp = elevSnell;
        float facetCrest = pow(saturate(snellSurfRipple * 1.18), 1.9);
        float outerWarm = smoothstep(0.585, 0.635, elevWarp) * (1.0 - smoothstep(0.642, 0.672, elevWarp));
        float innerCool = smoothstep(0.650, 0.682, elevWarp) * (1.0 - smoothstep(0.692, 0.735, elevWarp));
        float sunAz = saturate(dot(rd, sr) * 0.5 + 0.5);
        float3 warmEdge = float3(1.35, 0.76, 0.16) * (outerWarm * (0.45 + 1.15 * sunAz));
        float3 coolEdge = float3(0.05, 0.78, 1.05) * (innerCool * 0.92);
        float3 prismCol = warmEdge + coolEdge;
        color += prismCol * (hdrScale * depthDarken * (0.68 * facetCrest) * (0.18 + 0.82 * daylight)
               * exp(-Extinction.rgb * (surface * 0.08)) * exp(-surface * 0.015) * sub);
    }

    // 3. Hero SE-HDR volumetric crepuscular god rays (15-20 steps, single cloud sample, 2-tap PUL-77 Hi-Z shadows).
    float jitter = ign(pixel);
    if (Controls.x > 0.0 && (solar > 0.01 || lunar > 0.01))
    {
        int steps = Flags.w > 0.5 ? 20 : 15;
        float reach = min(endT, 48.0);
        float interval = max(0.0, reach - start);
        if (interval > 0.25)
        {
            uint hw = 0, hh = 0, hLevels = 0;
            bool useHiz = Flags.y > 0.5;
            if (useHiz)
            {
                HiZTex.GetDimensions(1, hw, hh, hLevels);
                if (hw == 0 || hh == 0 || hLevels < 2) useHiz = false;
            }
            float3 beamAccum = 0.0;
            float3 lightTint = solar >= lunar
                ? lerp(float3(0.46, 0.96, 1.0), float3(0.70, 0.98, 0.78), isGreen) * SunColor.rgb
                : WaterHue.rgb * float3(0.48, 0.74, 1.15);
            float phaseGain = 0.62 + 1.25 * min(hg(mu, 0.58), 2.8);

            [loop] for (int i = 0; i < steps; i++)
            {
                float u = (i + jitter) / steps;
                float t = start + interval * (u * u);
                float ds = interval * (2.0 * u + 1.0 / steps) / steps;
                float3 p = rd * t;
                float z = max(0.0, waterPlane - dot(p, WaterUpDepth.xyz));
                float3 surf = p + sr * (z / upDotSr);
                float curtain = rayCurtain(surf);
                float shaftProfile = pow(curtain, 1.42);
                float shade = volumetricShadow(p, sr, useHiz, hw, hh);
                float nearWeight = exp(-t * 0.045);
                float3 trans = exp(-Extinction.rgb * (z * 0.18 + t * 0.10));
                float plume = 0.76 + 0.48 * noise3((PhaseAnchor.xyz + p) * 0.070 + float3(tCur * 0.11, 0.0, 0.0));
                beamAccum += trans * (shade * shaftProfile * plume * nearWeight * ds * 0.078);
            }
            // Calibrated to real SE 1.211 linear HDR LBuffer while keeping night/lunar restrained.
            float shaftEnergy = (solar * (0.34 + frameLight * 2.8) + lunar * (0.04 + frameLight * 0.45))
                              * (1.0 - 0.35 * Sun.w) * cloudMid;
            float snellDamp = lerp(1.0, 0.12, snellCore);
            color += lightTint * beamAccum * (shaftEnergy * phaseGain * Controls.x * sub * snellDamp * 1.65);
        }
    }

    // 4. Track 2 (Ben Cloward Ep. 41 & 42): Dual counter-scrolling ripple-warped chromatic RGB caustics
    // using hardware ddx/ddy geometric face normals (eliminates rough voxel-cliff normal flicker & saves 4 depth taps)
    // plus subtle seabed sunlight bounce lift underwater.
    float3 pGeo = rd * min(sceneDist, 256.0);
    float3 dpx = ddx(pGeo);
    float3 dpy = ddy(pGeo);
    if (Controls.y > 0.0 && geometry && sceneDist < 68.0 && solar > 0.01)
    {
        float3 p = pGeo;
        float z = hitWaterPlane - dot(p, WaterUpDepth.xyz);
        if (z > 0.01 && z < 48.0)
        {
            float edgeLimit = max(0.38, sceneDist * 0.12);
            float3 cCross = cross(dpx, dpy);
            float cLen2 = dot(cCross, cCross);
            if (length(dpx) < edgeLimit && length(dpy) < edgeLimit && cLen2 > 1e-10)
            {
                float3 normal = cCross * rsqrt(cLen2);
                if (dot(normal, rd) > 0.0) normal = -normal;
                float facing = saturate(dot(normal, sr) * 0.90 + 0.10);
                // Project along refracted sun ray onto the water surface, with subtle vertical face-normal offset on steep cliffs/hulls
                float3 surf = p + sr * (z / upDotSr);
                float steepWall = 1.0 - abs(dot(normal, WaterUpDepth.xyz));
                float2 baseUv = surfaceUv(surf) + float2(dot(p, WaterUpDepth.xyz) * 0.18, 0.0) * steepWall;
                // Low-frequency scrolling ripple offset pre-warps BOTH counter-scrolling caustic layers (Ep. 41)
                float2 rCoord = baseUv * 0.42 + float2(0.0, tCur * 0.28);
                float2 rippleWarp = float2(
                    sin(rCoord.y * 1.65 + tCur * 0.55) + 0.45 * cos(rCoord.x * 1.05 - tCur * 0.42),
                    cos(rCoord.x * 1.55 - tCur * 0.48) + 0.45 * sin(rCoord.y * 0.95 + tCur * 0.46)) * 0.22;
                float2 sWarp = baseUv * 0.64 + rippleWarp;
                // Dual counter-scrolling layers (Layer A forward, Layer B rotated 42 deg & counter-scrolling)
                float2 sA = sWarp + float2(tCur * 0.20, -tCur * 0.14);
                float2 sB = float2(sWarp.x * 0.74 - sWarp.y * 0.67, sWarp.x * 0.67 + sWarp.y * 0.74) * 1.38
                          + float2(-tCur * 0.17, tCur * 0.15);
                // 3-channel RGB chromatic dispersion split (+delta R, 0 G, -delta B) aligned to refracted sun tangent
                float2 sunTanUv = surfaceUv(sr);
                float stL2 = dot(sunTanUv, sunTanUv);
                sunTanUv = stL2 > 1e-4 ? sunTanUv * rsqrt(stL2) : float2(0.83, -0.55);
                float2 dispA = sunTanUv * lerp(0.044, 0.072, saturate(z / 14.0));
                float2 dispB = float2(dispA.x * 0.74 - dispA.y * 0.67, dispA.x * 0.67 + dispA.y * 0.74) * 1.15;

                float2 gA;
                float eA = causticEdge(sA, tCur, gA);
                float3 eA3 = eA + dot(gA, dispA) * float3(1.0, 0.0, -1.0);
                float3 netA = pow(saturate(1.0 - eA3 * 3.85), 3.6);

                float2 gB;
                float eB = causticEdge(sB, tCur * 1.15, gB);
                float3 eB3 = eB + dot(gB, dispB) * float3(1.0, 0.0, -1.0);
                float3 netB = pow(saturate(1.0 - eB3 * 3.85), 3.6);
                float3 causticRgb = 0.62 * max(netA, netB * 0.85) + 0.38 * (netA * netB * 1.45 + 0.55 * netB);

                float fftMod = 1.0;
                if (Flags.x > 0.5 && Fft0.z > 1.0)
                {
                    float2 planeRel = float2(dot(surf, FftE1.xyz), dot(surf, FftE2.xyz));
                    fftMod = lerp(0.70, 1.45, saturate((fftJacobianFast(Fft0, planeRel) - 0.5) * 0.65));
                }
                // Tight shadow-aware guard: keeps dark caves/overhangs & cast shadows dark while sunlit seabed & hulls sparkle!
                float sceneLum = dot(base.rgb, float3(0.2126, 0.7152, 0.0722));
                float shadowGuard = 0.03 + 0.97 * smoothstep(0.015, 0.11, sceneLum);
                float depthRamp = smoothstep(0.01, 0.35, z) * exp(-z * 0.042);
                float distFade = 1.0 - smoothstep(38.0, 66.0, sceneDist);
                float3 extAtten = exp(-Extinction.rgb * (z * 0.30));
                float3 causticCol = causticRgb * SunColor.rgb * extAtten;
                float causticGain = (0.28 + frameLight * 2.4) * (1.0 - 0.42 * Sun.w) * cloudMid
                                  * facing * shadowGuard * depthRamp * distFade * fftMod * solar * Controls.y * sub * 1.22;
                color += causticCol * causticGain;

                // Subtle seabed sunlight bounce lift underwater (indirect turquoise-sand scatter on sunlit lower faces)
                float bounceSide = saturate(0.35 + 0.65 * (1.0 - abs(dot(normal, WaterUpDepth.xyz)) * 0.45));
                float3 bounceTint = lerp(float3(0.06, 0.18, 0.20), float3(0.08, 0.21, 0.14), isGreen);
                float3 seabedBounce = bounceTint * SunColor.rgb * exp(-Extinction.rgb * (z * 0.42))
                                    * (0.20 + frameLight * 1.2) * (1.0 - 0.45 * Sun.w) * cloudMid
                                    * bounceSide * shadowGuard * depthRamp * distFade * solar * Controls.y * sub * 0.16;
                color += seabedBounce;
            }
        }
    }

    // 5. Unjittered analytical 3D ray-to-mote bokeh plankton, micro-bubbles & deep bioluminescence.
    if (Controls.z > 0.0)
    {
        float snowLum = (0.14 + frameLight * 2.2) * (0.22 + 0.78 * (solar + lunar * 0.45));
        float3 nearTint = lerp(float3(0.68, 0.96, 1.00), float3(0.76, 0.96, 0.80), isGreen);
        float3 midTint  = lerp(float3(0.42, 0.84, 0.98), float3(0.56, 0.90, 0.76), isGreen);
        float3 farTint  = lerp(float3(0.24, 0.68, 0.98), float3(0.36, 0.78, 0.72), isGreen);
        float bioFactor = saturate(smoothstep(18.0, 38.0, refDepth) + (1.0 - solar) * 0.65);

        float snowClear = lerp(1.0, 0.18, snellCore);
        float3 motes = marineMotes(rd, start, endT, sr, upDotSr, bioFactor, nearTint, midTint, farTint, waterPlane);
        color += motes * (snowLum * Controls.z * sub * snowClear);
    }

    [branch] if (BodyBurst.w >= 0.0 || EventPos[0].w >= 0.0 || EventPos[1].w >= 0.0 || EventPos[2].w >= 0.0)
    {
        float3 bubbleLit = float3(0.85, 0.95, 1.08) * (hdrScale * (0.55 + 1.35 * daylight) * depthDarken);
        color += characterBubbles(rd, start, endT, sr, sigmaPath, bubbleLit) * sub;
    }

    // 6. Gentle dive-mask optical vignette when deeply submerged (never inside DryRoom).
    if (RoomMin.w < 0.5 && sub > 0.01)
    {
        float2 centered = uv * 2.0 - 1.0;
        float vig = 1.0 - dot(centered, centered) * 0.085 * sub;
        color *= max(0.80, vig);
    }

    // 7. Triangular-PDF anti-banding dither in linear HDR (completely eliminates gradient stripes).
    float3 safeCol = (all(color >= -1e4) && all(color < 1e4)) ? color : base.rgb;
    float outLum = dot(max(safeCol, 0.0), float3(0.2126, 0.7152, 0.0722));
    float ditherAmp = max(0.00055, outLum * 0.0035);
    float d = (ign(pixel) - ign(pixel + float2(37.0, 91.0))) * ditherAmp;
    return float4(min(max(safeCol + float3(d, d, d) * (RoomMin.w > 0.5 ? sub : 1.0), 0.0), 64.0), 1.0);
}
