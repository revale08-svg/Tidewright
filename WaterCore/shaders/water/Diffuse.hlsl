// HOPELESS WATERS -- THE DIFFUSE PARTICLES' DRAW (2026-11-10): spray, foam and air bubbles (GpuDiffuse, Ihmsen et al. 2012), drawn by
// GpuWater after the waterfalls, in the same target with the same premultiplied blend. 6 vertices a slot of the pool (HW_Diff, t55);
// dead slots are put outside the view. World space (the window's plane mapped onto the sphere as GpuSurfDrive.Build maps its columns):
// the same in third person as in first.
// 2026-11-11 THE LOOK (the Overlord: "you will need a better texture for all of these particles ... that isn't how water is supposed to
// look"), built to the reference photos (breaking-wave foam, swash foam, waterfall feet; Bing images in the built-in browser): no discs.
//   spray    torn streaks along the motion: the quad is stretched along the velocity seen from the eye over one frame (1/60 s, the eye's
//            motion blur), a few thin threads across it and small drops along them, ragged ends; white, brighter toward the sun (water
//            drops scatter forward: Hansen & Travis 1974, asymmetry g ~ 0.85 for cloud drops) and lit from both sides
//   foam     LACE on the water: a flat splat 2.5 x the sprite (neighbours overlap) carrying ONE cell pattern fixed to the planet (the
//            bubble walls: a Voronoi F2 - F1 web, cells of 8 cm, CHOSEN from the photos' lace), so splats side by side make one sheet,
//            not dots; fresh foam (much life left) fills the cells white, ageing foam keeps only the walls (threads), then the holes win;
//            a 0.35 m / 0.11 m patch noise opens the dark holes and the marbling the photos show. Albedo 0.8 (the water shader's foam), lit as a rough surface
//   bubbles  a soft cloud (3 x the sprite, faint): many small bubbles read as a turquoise-white glow under the water, through it by
//            Beer-Lambert over their depth (pure water, Pope & Fry 1997: 0.34 / 0.057 / 0.015 per m at 650 / 550 / 450 nm)
#include <Math/Color.hlsli>
#include <Common.hlsli>
// Csm declares ShadowmapSampler using this macro. Only the pixel entry samples it.
#undef SHADOW_SAMPLER_SLOT
#define SHADOW_SAMPLER_SLOT 14
#include <Shadows/Csm.hlsli>
#include <Lighting/EnvAmbient.hlsli>
#include <Frame.hlsli>
#include "GridWaterMask.hlsli"

struct HW_DPart { float3 x; float life; float3 v; uint meta; };
StructuredBuffer<HW_DPart> HW_Diff : register(t55);
Texture2D<float> Depth : register(t1);

cbuffer HW_DiffCb : register(b11)
{
    float4 HW_DCentre;      // the planet's centre from the camera (m); w: the sea level's radius (m)
    float4 HW_DUp;          // the tile's up; w: its R0 (m)
    float4 HW_DE1;          // its E1; w: half its width (N x Cell / 2, m)
    float4 HW_DE2;          // its E2; w: the sprite's radius (m)
    float4 HW_DWin;         // xy: the window's corner in the tile's plane (m); z: 1 the surf's pool (window metres), 2 the falls' pool (the planet's own metres); w: the debug view (1: classes in colour)
};

struct DiffOut
{
    float4 position : SV_Position;
    float3 wpos : TEXCOORD0;
    float3 nrm : TEXCOORD1;
    float2 corner : TEXCOORD2;
    nointerpolation float4 kind : TEXCOORD3;   // the class, the bubble's depth (m) or the foam's life left (s), a seed, the streak's length / width
    float3 ppos : TEXCOORD4;                   // the planet's own metres (the foam's pattern is fixed to the planet)
    nointerpolation float3 up : TEXCOORD5;
};

float3 HW_DWorld(float3 x)   // window metres (x, y in the plane from the corner; z over the sea level) -> from the camera
{
    float2 pl = HW_DWin.xy + x.xy - HW_DE1.w;
    float3 d = normalize(HW_DUp.xyz * HW_DUp.w + HW_DE1.xyz * pl.x + HW_DE2.xyz * pl.y);
    return HW_DCentre.xyz + d * (HW_DCentre.w + x.z);
}

DiffOut __vertex_shader(uint vid : SV_VertexID)
{
    uint id = vid / 6, c = vid % 6;
    HW_DPart p = HW_Diff[id];
    uint cls = p.meta & 3;
    DiffOut o;
    o.wpos = 0; o.nrm = float3(0, 0, 1); o.corner = 0; o.kind = 0; o.ppos = 0; o.up = float3(0, 0, 1);
    o.position = float4(0, 0, -2, 1);                  // dead: outside the view
    if (cls == 0 || HW_DWin.z < 0.5) return o;
    float2 corner = float2((c == 1 || c == 2 || c == 4) ? 1 : -1, (c == 2 || c == 4 || c == 5) ? 1 : -1);
    bool falls = HW_DWin.z > 1.5;
    float3 centre = falls ? HW_DCentre.xyz + p.x : HW_DWorld(p.x), up = normalize(centre - HW_DCentre.xyz), r, u;
    float3 vel = falls ? p.v : HW_DE1.xyz * p.v.x + HW_DE2.xyz * p.v.y + up * p.v.z;   // the window's axes -> the world's
    float s = HW_DE2.w, hl = s, hw = s;
    float3 toCam = normalize(-centre);
    bool foamLine = false;
    bool ribbon = false;
    // The planet-space pool stores the emitter number in these bits.
    // Reading it as a hit flag draws arbitrary spray particles as flat rings.
    bool hit = !falls && (p.meta & 32u) != 0;
    if (cls == 1 && !falls) return o;   // spray and splash rings over the sea. They read as cheap drops. Falls keep theirs.
    if (cls == 2)
    {   // foam flat on the water. The chip stamp stayed on the shore foam; this lace is the foam.
        r = normalize(cross(up, abs(up.y) < 0.9 ? float3(0, 1, 0) : float3(1, 0, 0))); u = cross(up, r); centre += up * 0.02; o.nrm = up; hl = hw = 2.5 * s;
    }
    else if (cls == 1 && hit)
    {   // the drop has landed: a ring lying on the water, growing as it fades
        r = normalize(cross(up, abs(up.y) < 0.9 ? float3(0, 1, 0) : float3(1, 0, 0))); u = cross(up, r);
        o.nrm = up; centre += up * 0.03;
        float grow = saturate(1.0 - p.life / 0.70);
        hl = hw = lerp(1.0, 4.0, grow);
    }
    else if (cls == 1)
    {   // spray: along the velocity as the eye sees it over a frame. A crest toss is a drop, not a yard stick.
        float3 vp = vel - toCam * dot(vel, toCam); float lv = length(vp);
        u = lv > 1e-3 ? vp / lv : normalize(up - toCam * dot(up, toCam)); r = normalize(cross(toCam, u)); o.nrm = toCam;
        foamLine = !falls && (p.meta & 16u) != 0;
        hl = foamLine ? 0.16 : s + 0.5 * lv / 60.0;
        hw = foamLine ? 0.16 : 0.7 * s;
    }
    else { r = normalize(cross(up, toCam)); u = normalize(cross(toCam, r)); o.nrm = toCam; hl = hw = 3 * s; }   // bubbles: a soft cloud
    o.wpos = centre + r * corner.x * hw + u * corner.y * hl;
    o.position = mul(float4(o.wpos, 1), frame_.Environment.view_projection_matrix);
    o.corner = corner; o.ppos = o.wpos - HW_DCentre.xyz; o.up = up;
    float drawn = ribbon ? 1.0 : (cls + (hit ? 0.05 : (foamLine ? 0.4 : 0)));
    o.kind = float4(drawn, cls == 3 ? (p.meta >> (falls ? 13 : 8)) * 0.01 : p.life, frac(id * 0.6180339887), hl / hw);
    return o;
}

float HW_DH(float2 p) { return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453); }
float2 HW_DH2(float2 p) { return frac(sin(float2(dot(p, float2(127.1, 311.7)), dot(p, float2(269.5, 183.3)))) * 43758.5453); }
float HW_DNoise(float2 p) { float2 i = floor(p), f = frac(p); f = f * f * (3 - 2 * f); return lerp(lerp(HW_DH(i), HW_DH(i + float2(1, 0)), f.x), lerp(HW_DH(i + float2(0, 1)), HW_DH(i + 1), f.x), f.y); }
// Voronoi: the distance to the nearest cell point and the second nearest (the bubble walls lie where they are equal)
float2 HW_DVoronoi(float2 p)
{
    float2 i = floor(p), f = frac(p); float d1 = 8, d2 = 8;
    [unroll] for (int y = -1; y <= 1; y++) [unroll] for (int x = -1; x <= 1; x++)
    {
        float2 g = float2(x, y), o = HW_DH2(i + g); float d = length(g + o - f);
        if (d < d1) { d2 = d1; d1 = d; } else if (d < d2) d2 = d;
    }
    return float2(d1, d2);
}

void __pixel_shader(DiffOut v, out float4 accumTarget : SV_TARGET0)
{
    if (HW_DrySurface(v.wpos)) discard;
    uint cls = (uint)(v.kind.x + 0.5);
    float a;
    if (cls == 2)
    {   // the lace, fixed to the planet: the tangent plane's coordinates of the point
        float r = length(v.corner); if (r > 1) discard;
        float3 t1 = normalize(cross(v.up, abs(v.up.y) < 0.9 ? float3(0, 1, 0) : float3(1, 0, 0))), t2 = cross(v.up, t1);
        float2 q = float2(dot(v.ppos, t1), dot(v.ppos, t2));
        float2 vo = HW_DVoronoi(q / 0.22);
        float wall = 1 - smoothstep(0.02, 0.14, vo.y - vo.x);                         // the bubble walls (threads)
        float fresh = saturate(v.kind.y / 2.0);                                         // life left: fresh foam is thick, old foam is threads
        float patchN = HW_DNoise(q / 0.55) * 0.6 + HW_DNoise(q / 0.18) * 0.4;           // the holes (marbling)
        float fill = smoothstep(0.47 - 0.12 * fresh, 0.57 - 0.12 * fresh, patchN) * (0.6 + 0.4 * (1 - vo.x));
        float lace = wall * smoothstep(0.22, 0.38, patchN) * (0.45 + 0.45 * fresh);
        a = saturate(max(lace, fill * 0.25)) * smoothstep(1.0, 0.55, r) * smoothstep(0.0, 0.35, v.kind.y) * 0.9;
        // Cards still alive from before this frame. Gone once the camera is high enough that they carpet the sea.
        a *= saturate((70.0 - (-dot(v.wpos, v.up))) / 24.0);
    }
    else if (cls == 1)
    {
        if (v.kind.x > 1.2)
        {   // the detached splash: a soft drop. Tang 2025: the fragments fall back, they are not a streak painted on the water.
            float r2 = dot(v.corner, v.corner); if (r2 > 1) discard;
            a = (1 - r2) * (1 - r2) * 0.55 * saturate(v.kind.y);
            a *= saturate((length(v.wpos) - 6.0) / 16.0);
        }
        else if (v.kind.x > 1.02)
        {   // re-entry: a ring on the water, bright in the middle while it is new
            float r = length(v.corner); if (r > 1) discard;
            float band = smoothstep(0.55, 0.75, r) * (1 - smoothstep(0.82, 1.0, r));
            float core = (1 - smoothstep(0.0, 0.45, r)) * saturate(v.kind.y / 0.18);
            a = (band * 0.9 + core * 0.45) * saturate(v.kind.y / 0.70);
            a *= saturate((length(v.wpos) - 6.0) / 16.0);
        }
        else
        {   // one short stroke along the drift. The three threads read as scattered foam and did not show the stroke travelling.
            float2 c = v.corner;
            float across = abs(c.x), along = abs(c.y);
            float brk = HW_DNoise(c * float2(1.5, 7.0));
            if (v.kind.w < 1.3)
            {
                float r = length(c); if (r > 1) discard;
                // A soft hole left pale cotton. A hard cut is fully on or fully gone, so the water stays dark in the gaps.
                float patch = HW_DNoise(c * float2(4.0, 6.0) + v.kind.z * 9.0);
                a = (1.0 - smoothstep(0.78, 0.98, r)) * step(0.74, patch);   // a smaller fragment. The 0.62 cut was a chunky dash.
            }
            else a = (1.0 - smoothstep(0.25, 0.68, across)) * (1.0 - smoothstep(0.20, 0.70, along)) * (0.32 + 0.68 * smoothstep(0.28, 0.72, brk));
            a *= saturate((length(v.wpos) - 2.0) / 10.0);
            // Full at the held 21 m look. Gone once the camera is high enough that the cards would carpet the sea.
            float camH = -dot(v.wpos, v.up);
            a *= saturate((70.0 - camH) / 24.0);
            a *= saturate((420.0 - length(v.wpos)) / 180.0);
        }
    }
    else
    {   // the bubble cloud: soft, faint
        float r2 = dot(v.corner, v.corner); if (r2 > 1) discard;
        a = (1 - r2) * (1 - r2) * 0.18 * (0.6 + 0.4 * HW_DNoise(v.corner * 3 + v.kind.z * 50));
    }
    float rawE = Depth.Load(int3(v.position.xy, 0)).r;
    if (rawE > 0) a *= saturate((compute_depth(rawE) - compute_depth(v.position.z)) / 0.3);   // soft against the scene
    float3 alb = float3(0.80, 0.82, 0.83);
    if (cls == 1) alb = v.kind.x > 1.2 ? float3(0.42, 0.66, 0.52) : float3(0.92, 0.90, 0.82);
    if (cls == 3) { float d = v.kind.y; float3 T = exp(-float3(0.34, 0.057, 0.015) * 2 * d); alb *= T * float3(0.85, 1.0, 1.0); a *= saturate(dot(T, 0.333)); }
    if (a < 0.003) discard;
    float3 L0 = -frame_.Light.directionalLightVec;
    float sh = CalculateShadowFast(v.wpos);
    float lam;
    if (cls == 2) lam = max(0.05, dot(v.nrm, L0));
    else { float fw = saturate(dot(normalize(v.wpos), L0)); lam = 0.5 + 1.5 * pow(fw, 8); }   // drops: lit from both sides, brighter looking toward the sun (forward scattering)
    float3 lit = alb / 3.14159265 * frame_.Light.directionalLightColor * frame_.Light.directionalLightDiffuseFactor * sh * lam
               + AmbientDiffuse(alb, v.nrm, -1) * frame_.Light.ambientDiffuseFactor;
    if (cls == 1 && v.kind.x <= 1.2) lit = max(lit, alb * 0.72);   // the crest mark stays cream. The lit term alone was a gray coin.
    if (HW_DWin.w > 0.5) lit = cls == 1 ? float3(1, 0, 0) : (cls == 2 ? float3(1, 1, 0) : float3(0, 0, 1));
    accumTarget = float4(lit * a, a);
}
