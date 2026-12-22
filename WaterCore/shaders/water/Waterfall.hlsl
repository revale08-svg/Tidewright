// HOPELESS WATERS -- THE WATERFALL SHADER (2026-11-10, task #107). Overlord: "You will have to create a new shader for it."
//
// Its own vertex and pixel shader (drawn by GpuWater after the rivers, in the same target with the same premultiplied blend; the depth
// test is its own, soft: see the pixel shader). One instance a lip (HW_Falls[iid], GpuFalls), 6 vertices a piece of its path.
//
// THE SHAPE (vertex): the nappe's centre line is Hydro's (Partner.FallsOf: off the lip at Rouse's brink speed V_b, a free fall, run
// down the rock face where the ground is in its way). The sheet widens as it falls by the jet's lateral spread, Castillo et al.
// (IAHR journal, falling nappes and plunge pools; upct.es/~minaeees/journal_iahr_n6.pdf, eq. 12): xi = 2 phi sqrt(h0) (sqrt(z + h0) - sqrt(h0)), z the fall so far, h0 the
// head (2 h), phi = 1.07 Tu (eq. 16), Tu from eq. 8-9 -- computed per lip in GpuFalls.
//
// THE LOOK (pixel):
//   speed      V(z) = sqrt(V_b^2 + 2 g z) (no loss in the fall); the water's age on the sheet tau = (V - V_b) / g, so a pattern laid on
//              (across, tau - t) moves down at exactly the local speed and stretches as the water speeds up.
//   air        a jet carries air in from its surface from the lip and has no solid core left past the break-up length L_b = 6 q^0.32
//              (Horeni 1956; Castillo eq. 4). The air fraction rises from the lip's surface disturbance (AIR0, CHOSEN) to 1 at L_b.
//              On the rock face (the path pushed out by the ground) the water is white throughout (a cascade).
//   clear      the solid part is clear water: Fresnel reflection of the ambient light (Schlick, n = 1.33: F0 0.02) over what is
//              behind it, tinted by the sheet's own thickness B = q / V (Beer-Lambert, pure water's absorption: Pope & Fry 1997,
//              0.34 / 0.057 / 0.015 per m at 650 / 550 / 450 nm, times WATER_K = 1).
//   white      aerated water scatters: albedo 0.8 (CHOSEN: the water shader's own foam, BillboardWater.hlsli foamAlb), lit by the
//              sun on both faces (a thin sheet passes light through) and the ambient; streaked along the fall.
//   breaking   past L_b the sheet is drops and threads, not a sheet: holes open in the white (coverage falls), and the edges fray into
//              fingers as the air rises.
// MEASURED on Overlord's reference waterfalls (2026-11-10, 4 animations; suite refmeasure.py): streaks 2-17 x longer than wide; the
// brightness across the width varies by std/mean 0.19-0.25 (the first shader's 0.07 drew a flat white block); the mist at the foot
// stands 0.3-0.4 of the fall's height; the white foam on the pool spreads 0.3-1 of the height. The foot (vertices past the sheet's 48):
//   mist       MIST puffs a lip, facing the camera, rising to 0.35 H over their life (LIFE s), growing and fading; denser with q.
//   foam       FOAM flat discs on the water round the foot, drifting out to 0.5 H and fading.
#include <Math/Color.hlsli>
#include <Common.hlsli>
// Csm declares ShadowmapSampler using this macro. Only the pixel entry samples it.
#undef SHADOW_SAMPLER_SLOT
#define SHADOW_SAMPLER_SLOT 14
#include <Shadows/Csm.hlsli>
#include <Lighting/EnvAmbient.hlsli>
#include <Frame.hlsli>

#define FALL_PTS 9
#define SHEET_V 48          // 6 x (FALL_PTS - 1)
#define MIST 8
#define FOAM 8
#define LIFE 4.0            // s, a puff's life (CHOSEN)
struct HW_Fall
{
    float4 pts[FALL_PTS];   // the centre line from the planet's centre (m); w: the fall so far (m) at the point
    float4 side;            // across the lip (unit); w: the lip's half-width (m)
    float4 outw;            // out over the edge (unit); w: q (m^2/s)
    float4 up;              // the lip's up (unit); w: V_b (m/s)
    float4 prm;             // L_b (m), the drop H (m), 2 phi sqrt(h0) (m^0.5), h0 (m)
    float4 rock;            // x: the fall at which the path left the free fall for the rock (m; 1e9 never); y: g; zw: spare
};

StructuredBuffer<HW_Fall> HW_Falls : register(t53);
Texture2D<float> Depth : register(t1);   // the scene's depth (GpuWater.Bind), for the soft test below

cbuffer HW_FallCb : register(b11)
{
    float4 HW_FPlanet;      // the planet's centre from the camera (m); w: the time (s)
    float4 HW_FLook;        // x: AIR0, y: WATER_K (1/m), z: the debug view (0 off, 1 the air), w: the depth tolerance (m)
};

struct FallOut
{
    float4 position : SV_Position;
    float3 wpos : TEXCOORD0;        // from the camera
    float3 nrm : TEXCOORD1;
    float4 st : TEXCOORD2;          // x: across (-1..1), y: the fall z (m), z: tau (s), w: the half-width here (m)
    nointerpolation float4 lip : TEXCOORD3;   // q, V_b, L_b, the rock's fall
    nointerpolation float4 more : TEXCOORD4;  // g, H, iid, 0
};

float HW_FH1(float x) { return frac(sin(x * 12.9898) * 43758.5453); }

// THE FOOT: mist puffs (camera-facing) and foam discs (flat on the water), MIST + FOAM quads a lip
FallOut HW_FootVertex(HW_Fall F, uint vid, uint iid)
{
    uint p = vid / 6, c = vid % 6;
    float2 corner = float2((c == 1 || c == 2 || c == 4) ? 1 : -1, (c == 2 || c == 4 || c == 5) ? 1 : -1);
    float t = HW_FPlanet.w, H = F.prm.y, q = F.outw.w;
    float h1 = HW_FH1(iid * 31.7 + p * 7.13), h2 = HW_FH1(iid * 11.3 + p * 3.71 + 1.7), h3 = HW_FH1(iid * 5.9 + p * 13.1 + 4.2);
    float life = frac(t / LIFE + h1);
    float3 foot = F.pts[FALL_PTS - 1].xyz, up = F.up.xyz, ow = F.outw.xyz, sd = F.side.xyz;
    float3 camRel = HW_FPlanet.xyz + foot;                     // the foot from the camera
    float3 world; float size; float mode;
    if (p < MIST)
    {
        // rising to 0.35 H, drifting out from the fall, growing; across the lip's width and a little more
        float3 off = ow * (0.1 + 0.25 * life) * H + sd * (h2 - 0.5) * (2 * F.side.w + 0.3 * H) + up * (0.35 * H * life);
        float3 centre = HW_FPlanet.xyz + foot + off;
        size = (0.12 + 0.25 * life) * H + 0.5;
        float3 toCam = normalize(-centre);
        float3 r = normalize(cross(up, toCam)); float3 u = normalize(cross(toCam, r));
        world = centre + (r * corner.x + u * corner.y) * size;
        mode = 1;
    }
    else
    {
        // flat on the water (0.05 m up), drifting out to 0.5 H
        float ang = h2 * 6.2831853, rad = (0.05 + 0.45 * life) * H * (0.4 + 0.6 * h3);
        float3 centre = HW_FPlanet.xyz + foot + up * 0.05 + (ow * cos(ang) * 0.8 + ow * 0.2 + sd * sin(ang)) * rad;
        size = (0.1 + 0.15 * life) * H + 0.5;
        world = centre + (ow * corner.x + sd * corner.y) * size;
        mode = 2;
    }
    FallOut o;
    o.wpos = world;
    o.position = mul(float4(world, 1), frame_.Environment.view_projection_matrix);
    o.nrm = mode > 1.5 ? up : normalize(-world);
    o.st = float4(corner, life, h3);
    o.lip = float4(q, F.up.w, F.prm.x, 1e9);
    o.more = float4(F.rock.y, H, iid, mode);
    return o;
}

FallOut __vertex_shader(uint vid : SV_VertexID, uint iid : SV_InstanceID)
{
    HW_Fall F = HW_Falls[iid];
    if (vid >= SHEET_V) return HW_FootVertex(F, vid - SHEET_V, iid);
    uint k = min(vid / 6, FALL_PTS - 2), c = vid % 6;
    // two triangles a0 a1 b1 / a0 b1 b0 (no culling: both faces are seen)
    bool atB = c == 2 || c == 4 || c == 5;
    float sgn = (c == 1 || c == 2 || c == 4) ? 1 : -1;
    float4 P = atB ? F.pts[k + 1] : F.pts[k];
    float z = P.w;
    float g = F.rock.y;
    float hw = F.side.w + F.prm.z * (sqrt(z + F.prm.w) - sqrt(F.prm.w));          // Castillo eq. 12
    float3 world = P.xyz + F.side.xyz * (sgn * hw);
    // the sheet's normal: across x along
    float3 along = normalize(F.pts[k + 1].xyz - F.pts[k].xyz);
    float3 n = normalize(cross(along, F.side.xyz));
    if (dot(n, F.outw.xyz) < 0) n = -n;
    FallOut o;
    o.wpos = HW_FPlanet.xyz + world;
    o.position = mul(float4(o.wpos, 1), frame_.Environment.view_projection_matrix);
    o.nrm = n;
    float V = sqrt(F.up.w * F.up.w + 2 * g * z);
    o.st = float4(sgn, z, (V - F.up.w) / g, hw);
    o.lip = float4(F.outw.w, F.up.w, F.prm.x, F.rock.x);
    o.more = float4(g, F.prm.y, iid, 0);
    return o;
}

float HW_FHash(float2 p) { return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453); }
float HW_FNoise(float2 p)
{
    float2 i = floor(p), f = frac(p); f = f * f * (3 - 2 * f);
    return lerp(lerp(HW_FHash(i), HW_FHash(i + float2(1, 0)), f.x), lerp(HW_FHash(i + float2(0, 1)), HW_FHash(i + float2(1, 1)), f.x), f.y);
}

void __pixel_shader(FallOut v, bool front : SV_IsFrontFace, out float4 accumTarget : SV_TARGET0)
{
    float t = HW_FPlanet.w;
    float rawE = Depth.Load(int3(v.position.xy, 0)).r;
    if (v.more.w > 0.5)
    {
        // the foot: a soft round puff (mist) or a broken disc (foam), white, fading over its life
        float r2 = dot(v.st.xy, v.st.xy); if (r2 > 1) discard;
        float life = v.st.z, dense = saturate(v.lip.x / 0.5);   // denser with q (CHOSEN: full at 0.5 m^2/s)
        float n = HW_FNoise(v.st.xy * 3.0 + v.st.w * 40 + t * 0.3);
        float a;
        if (v.more.w < 1.5) a = exp(-4.0 * r2) * (1 - r2) * (1 - life) * smoothstep(0, 0.15, life) * (0.08 + 0.14 * dense) * (0.5 + 1.0 * n);   // no edge left at r = 1
        else a = smoothstep(1.0, 0.6, sqrt(r2)) * (1 - life) * (0.35 + 0.45 * dense) * smoothstep(0.35, 0.6, n);
        // soft particles: fade where the scene is just behind (no hard line where a puff meets the rock or the water)
        if (rawE > 0) a *= saturate((compute_depth(rawE) - compute_depth(v.position.z)) / 1.0);
        if (a < 0.003) discard;
        float3 L0 = -frame_.Light.directionalLightVec;
        float sh = CalculateShadowFast(v.wpos);
        float3 albF = float3(0.80, 0.82, 0.83);
        float3 lit = albF / 3.14159265 * frame_.Light.directionalLightColor * frame_.Light.directionalLightDiffuseFactor * sh * (v.more.w < 1.5 ? 0.6 : max(0.05, dot(v.nrm, L0)))
                   + AmbientDiffuse(albF, v.nrm, -1) * frame_.Light.ambientDiffuseFactor;
        if (HW_FLook.z > 0.5) lit = v.more.w < 1.5 ? float3(0, 0, 1) : float3(1, 1, 0);
        accumTarget = float4(lit * a, a);
        return;
    }
    float q = v.lip.x, Vb = v.lip.y, Lb = max(0.1, v.lip.z), zRock = v.lip.w, g = v.more.x;
    float z = v.st.y, tau = v.st.z, hw = max(0.05, v.st.w);
    float V = sqrt(Vb * Vb + 2 * g * z);
    float acrossM = v.st.x * hw;                                   // metres from the centre line
    float seed = v.more.z * 17.31;
    // the streaks: laid on (across in metres, the water's age less the time), so they fall at the water's own speed
    float2 sp = float2(acrossM / 0.18 + seed, (tau - t) * 6.0);
    float streak = 0.55 * HW_FNoise(sp) + 0.3 * HW_FNoise(sp * float2(2.1, 2.7) + 5.2) + 0.15 * HW_FNoise(sp * float2(4.3, 5.9) + 9.1);
    // the air: from the lip's surface disturbance to all air at L_b; all white on the rock face
    float air = saturate(HW_FLook.x + (1 - HW_FLook.x) * z / Lb);
    if (z > zRock) air = 1;
    air = saturate(air + (streak - 0.5) * 0.35 * (1 - air) * 2);
    // breaking: past L_b holes open (drops and threads), and the edges fray as the air rises
    float past = saturate((z - Lb) / Lb);
    float holes = smoothstep(0.25 + 0.45 * past, 0.55 + 0.45 * past, streak + 0.35 * (1 - past));
    float edge = 1 - smoothstep(0.45 - 0.2 * air, 1.0, abs(v.st.x) + (streak - 0.5) * 0.6);   // soft, ragged edges (the references')
    float cover = edge * lerp(1, 0.45 + 0.55 * holes, past);   // past L_b drops and threads, still white to the foot (the references: no gap above the pool)
    if (cover < 0.003) discard;
    // THE SOFT DEPTH TEST (drawn with the hardware's test off): the sheet runs down the rock at Hydro's 2 m columns, and the rock as drawn
    // (the game's mesh, the Lab's grid) can stand up to a cell out from them -- the hardware test hid the sheet in its own cliff (Lab,
    // 2026-11-10: the sheets whole with the test off, gone with it on). A pixel is hidden only by a scene more than HW_FLook.w nearer.
    if (rawE > 0 && compute_depth(v.position.z) > compute_depth(rawE) + HW_FLook.w) discard;
    float3 N = normalize(front ? v.nrm : -v.nrm);
    float3 Vw = normalize(-v.wpos);
    float3 L = -frame_.Light.directionalLightVec;
    float shadow = CalculateShadowFast(v.wpos);
    float3 sun = frame_.Light.directionalLightColor * frame_.Light.directionalLightDiffuseFactor * shadow;
    // the clear sheet: Fresnel (Schlick, F0 0.02) of the ambient, over a thin film's tint
    float cosV = saturate(abs(dot(N, Vw)));
    float F = 0.02 + 0.98 * pow(1 - cosV, 5);
    float B = q / max(0.5, V);                                     // the sheet's thickness (m)
    float3 tint = exp(-HW_FLook.y * B / max(0.2, cosV) * float3(0.34, 0.057, 0.015));   // Pope & Fry (1997), per metre
    float3 reflAmb = AmbientDiffuse(float3(1, 1, 1), reflect(-Vw, N), -1) * frame_.Light.ambientDiffuseFactor;
    float clearA = saturate(F + (1 - tint.g) * 0.6);
    float3 clearRgb = reflAmb * F + (1 - F) * reflAmb * 0.15 * tint;
    // the white water: albedo 0.8, lit through (both faces) and by the ambient
    // across the width: broad bands (about a metre) under the streaks -- the references' brightness varies by std/mean 0.19-0.25
    float band = HW_FNoise(float2(acrossM / 0.9 + seed * 3.1, (tau - t) * 0.8));
    float3 alb = float3(0.80, 0.82, 0.83) * (0.40 + 0.60 * (0.6 * streak + 0.4 * band));
    float nl = abs(dot(N, L));
    float3 white = alb / 3.14159265 * sun * (0.35 + 0.65 * nl) + AmbientDiffuse(alb, N, -1) * frame_.Light.ambientDiffuseFactor;
    float a = lerp(clearA, 1, air) * cover;
    float3 rgb = lerp(clearRgb / max(clearA, 1e-3), white, air);
    if (HW_FLook.z > 0.5) { rgb = float3(air, 1 - air, past); a = cover; }
    accumTarget = float4(rgb * a, a);
}
