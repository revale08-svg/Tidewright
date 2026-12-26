// THE GPU WATER'S SHADER (0.10.0, 2026-10-22). Owner: "I need you to apply it everywhere" -- the GPU surface, not billboards,
// for every body of water -- and "the code is useless if it doesn't draw, do not work under false assumptions".
//
// WHAT IT IS. The game's own Transparent/Billboards.hlsl with the shared Hopeless Worlds water added (Pixels.Patch: the
// owner-accepted look -- Revale's visual43 and ours, every liquid, the moon, lightning, ice, the probe, the shadow, the
// lit scene behind the water), then changed in three places so a mesh the GPU builds itself is shaded by exactly that code:
//   1. VsOut carries the billboard's data per vertex (hw_bd0..2, nointerpolation: one value a triangle, as a billboard has),
//      and every BillboardBuffer[x.index] read becomes HW_GpuBd(x). Nothing else in the water's pixel code changes.
//   2. The game's vertex shader is renamed (unused); __vertex_shader is ours: it pulls its vertices from SV_VertexID (no
//      vertex buffer) and places them either as a screen grid projected onto the sea's sphere (mode 0) or as a lat/long
//      patch over a lake's outline at the lake's level (mode 1), and moves them by the body's own waves -- WaveSet.Height
//      (WaveSpectrum.cs), number for number, with the bed depth and the ice of the body's tile where it has one.
//   3. The game's pixel shader is renamed HW_BillboardPixel; __pixel_shader is ours: it drops a pixel that is not water by
//      the body's mask (its tile's wet cells near the player, else the manifest's ocean mask or lake outline, each with its
//      eight neighbours as Manifest.OceanNear/LakeNear), then calls HW_BillboardPixel unchanged.
// The shoreline itself is the depth test against the real terrain (the game's depth buffer), so it is where the ground
// crosses the water's level, to the pixel.
//
// MEASURED FROM THE GAME (VRage.Render11 IL, build b4a6502f; Content/Shaders): the camera is at the origin of the frame
// constants' matrices (Frame.hlsli get_camera_position() is 0); the projection is CreatePerspectiveFovRhInfiniteComplementary
// (depth 1 near, 0 at infinity), so a ray is the direction to an unprojected point at depth 0.5 -- never to depth 0, which
// is infinitely far (Revale's visual73 grid unprojected depth 0 and every ray was NaN: 0 of 441 rays reached the sea, checked
// with VRageMath's own projection). The engine compiles entry points named __vertex_shader / __pixel_shader.
using System;
using System.Text;

namespace HopelessWater
{
    internal static class GpuShader
    {
        internal const string Marker = "HW_GPU_WATER";
        internal const int CbSlot = 12, OceanSlot = 40, LakeSlot = 41, TileGroundSlot = 42, TileWetSlot = 43, PatchSlot = 44, RiverSlot = 52, FftSlot = 46, LeanSlot = 47, LeanSampler = 12, WakeSlot = 48, WakeCbSlot = 13, WakeHullSlot = 57, OwnSlot = 49, SurfSlot = 50;
        internal const int FoamTexSlot = 51;
        // 2026-12-13 (0.1.3): t53 (the falls), t54 (Hydro's mesh) and t55 (the diffuse particles) are the water's already, so the new reads
        // sit above every other band (Biosphere t45/t56-59, Cosmos t60-64, Weather t65-72, the engine t99-108): the global coast-height
        // field (CoastField), the fine shore atlas's cell index and its blocks (SheetLake.FineBlock / FineAtlas). All under 128.
        internal const int CoastSlot = 110, FineIdxSlot = 111, FineAtlasSlot = 112, ShoreFieldSlot = 113;
        internal const int MaxWaves = 14;     // WaveSpectrum.Bins
        internal const int WaveSets = 2;      // the body's waves and the ones it is fading out of (WaterLake.OldWaves)

        /// <summary>The GPU variant of the patched billboard shader, or null with the reason.</summary>
        internal static string Make(string patched, out string why)
        {
            why = null;
            if (patched == null) { why = "no patched shader"; return null; }
            string s = patched.Replace("\r\n", "\n");
            if (s.Contains(Marker)) { why = "already made"; return null; }
            // 1. VsOut carries the billboard's data
            int vs = s.IndexOf("struct VsOut", StringComparison.Ordinal);
            if (vs < 0) { why = "no struct VsOut"; return null; }
            int close = s.IndexOf("};", vs, StringComparison.Ordinal);
            if (close < 0) { why = "no end of VsOut"; return null; }
            // 2026-10-23 conservative depth (__pixel_shader's SV_DepthLessEqual): D3D11 wants the pixel stage's SV_Position
            // linear_noperspective_centroid then (X8000 otherwise). Without MSAA (the only case the GPU water draws) centroid is
            // the pixel's centre, so nothing read from it moves.
            const string pos = "float4 position : SV_Position;";
            int pAt = s.IndexOf(pos, vs, StringComparison.Ordinal);
            if (pAt < 0 || pAt > close) { why = "no SV_Position in VsOut"; return null; }
            s = s.Substring(0, pAt) + "noperspective centroid " + s.Substring(pAt);
            close += "noperspective centroid ".Length;
            s = s.Substring(0, close)
              + "    nointerpolation float4 hw_bd0 : TEXCOORD8;\n"
              + "    nointerpolation float4 hw_bd1 : TEXCOORD9;\n"
              + "    nointerpolation float4 hw_bd2 : TEXCOORD10;\n"
              + "    float4 hw_shore : TEXCOORD4;\n"           // Wave 4E: cliffWeight, knownBedWeight, surgeCue, 0
              + "    nointerpolation float4 hw_body : TEXCOORD11;\n"
              + "    float2 hw_sm : TEXCOORD14;\n"             // 2026-12-26 the shore waves' phase in space (HW_ShorePhase), -1: none here
              + "    float4 hw_brk : TEXCOORD13;\n"            // 2026-12-26 the shore's breaker: (sb, Hb, P, B) of HW_BreakerState
              + "    float4 hw_rest : TEXCOORD12;\n"           // 2026-10-23 the Fourier sea: the rest point (plane, from the camera's) and the mesh cell
              + s.Substring(close);
            // HW_GpuBd after the buffer's declaration (before anything reads it)
            const string buf = "StructuredBuffer<BillboardData> BillboardBuffer";
            int b = s.IndexOf(buf, StringComparison.Ordinal);
            if (b < 0) { why = "no BillboardBuffer"; return null; }
            int eol = s.IndexOf('\n', b);
            s = s.Substring(0, eol + 1) + BdFunction + s.Substring(eol + 1);
            int reads = 0;
            foreach (var v in new[] { "vertex", "input" })
            {
                string from = "BillboardBuffer[" + v + ".index]";
                int n = Count(s, from);
                reads += n;
                s = s.Replace(from, "HW_GpuBd(" + v + ")");
            }
            if (reads < 3) { why = "found only " + reads + " reads of the billboard's data"; return null; }
            // 2 and 3. rename the game's entry points
            const string gameVs = "VsOut __vertex_shader(";
            if (Count(s, gameVs) != 1) { why = "the game's vertex shader is not where it was"; return null; }
            s = s.Replace(gameVs, "VsOut HW_GameVertexShader(");
            int ps = Count(s, "void __pixel_shader(");
            if (ps < 1 || ps > 2) { why = "the game's pixel shader is not where it was (" + ps + ")"; return null; }
            s = s.Replace("void __pixel_shader(", "void HW_BillboardPixel(");
            var sb = new StringBuilder();
            sb.Append("// ").Append(Marker).Append(": generated at run time (GpuShader.cs) -- do not edit\n");
            sb.Append("#define HW_GPU_SURFACE\n").Append(s).Append('\n').Append(GpuWake.Read).Append(GpuSurf.Read).Append(Gpu);
            return sb.ToString();
        }

        /// <summary>2026-11-10 (task #109) HYDRO'S OWN PROGRAM: the GPU variant made by Make, with HW_FLOWMAP (the shared code's flow-map
        /// surface: the detail carried down the current) and mode 5 (Hydro's mesh from GpuHydro's buffer, t54, the current at each corner
        /// interpolated in hw_rest). Its own compile; Water's sea program is Make's output unchanged.</summary>
        internal static string MakeHydro(string gpu, out string why)
        {
            why = null;
            if (gpu == null || !gpu.Contains(Marker)) { why = "no GPU variant"; return null; }
            string s = "#define HW_FLOWMAP\n" + gpu;
            const string decl = "StructuredBuffer<HW_River> HW_Rivers : register(t52);";
            if (Count(s, decl) != 1) { why = "no river buffer to put Hydro's beside"; return null; }
            s = s.Replace(decl, decl + "\n" + HydroDecl);
            const string spray = "    else if (HW_Draw.x > 3.5)\n    {\n        // 2026-10-23 (rev. b) THE SPINDRIFT";
            if (Count(s, spray) != 1) { why = "the spray's vertex branch is not where it was"; return null; }
            s = s.Replace(spray, HydroVertex + spray);
            const string sprayPx = "    if (HW_Draw.x > 3.5)\n    {\n        float4 sp = HW_SprayPixel(vertex);";
            if (Count(s, sprayPx) != 1) { why = "the spray's pixel branch is not where it was"; return null; }
            s = s.Replace(sprayPx, "    if (HW_Draw.x > 3.5 && HW_Draw.x < 4.5)\n    {\n        float4 sp = HW_SprayPixel(vertex);");
            const string optic = "    HW_WaterTypeIn = HW_Optic.x - 1;";
            if (Count(s, optic) != 1) { why = "no place to set the current"; return null; }
            s = s.Replace(optic, "    HW_FlowWorldIn = HW_Draw.x > 4.5 ? vertex.hw_rest.xyz : 0;   // 2026-11-10 Hydro's current at this pixel (HW_FLOWMAP)\n" + optic);
            return s;
        }

        const string HydroDecl = @"
// 2026-11-10 Hydro's mesh (GpuHydro): three corners a triangle, the current at each
struct HW_HVert { float4 pos; float4 flow; float4 bd0; float4 bd1; float4 bd2; };
StructuredBuffer<HW_HVert> HW_HVerts : register(t54);
";

        const string HydroVertex = @"    else if (HW_Draw.x > 4.5)
    {
        // 2026-11-10 HYDRO'S WATER (mode 5, GpuHydro): its level-of-detail mesh as Hydro built it, one vertex a corner; the slope in
        // texcoord (interpolated, as the billboards' UVs were), the current in hw_rest (interpolated: smooth across the triangle)
        HW_HVert hv = HW_HVerts[(uint)HW_Draw.w + vid];
        float3 q = hv.pos.xyz;
        o.position = mul(float4((c + q) * (1 - HW_DEPTH_BIAS), 1), frame_.Environment.view_projection_matrix);
        o.texcoord = float2(hv.pos.w, hv.flow.w);
        o.index = 0;
        o.wposition = c + q;
#ifdef LIT_PARTICLE
        float3 Vr = normalize(get_camera_position() - o.wposition);
        o.light = CalculateShadowFast(o.wposition) + AmbientDiffuse(Vr, -1.0f) * frame_.Light.ambientDiffuseFactor;
#endif
        o.hw_bd0 = hv.bd0;
        o.hw_bd1 = hv.bd1;
        o.hw_bd2 = hv.bd2;
        o.hw_body = float4(-2, length(q), 0, 0);
        o.hw_rest = float4(hv.flow.xyz, 0);
        o.hw_shore = 0;
        return o;
    }
";

        static int Count(string s, string what)
        {
            int n = 0, i = 0;
            while ((i = s.IndexOf(what, i, StringComparison.Ordinal)) >= 0) { n++; i += what.Length; }
            return n;
        }

        const string BdFunction = @"
// HW_GPU_WATER: the billboard's data comes with the vertex (GpuShader.cs)
BillboardData HW_GpuBd(VsOut v)
{
    BillboardData d;
    d.Color = v.hw_bd0;
    d.custom_projection_id = (int)v.hw_bd1.x;
    d.reflective = v.hw_bd1.y;
    d.AlphaSaturation = v.hw_bd1.z;
    d.AlphaCutout = v.hw_bd1.w;
    d.normal = v.hw_bd2.xyz;
    d.SoftParticleDistanceScale = v.hw_bd2.w;
    return d;
}
";

        // The constant buffer's layout is GpuData.Cb (offsets in floats there).
        internal const string Gpu = @"
// ---------------------------------------------------------------- HW_GPU_WATER (GpuShader.cs / GpuWater.cs)
cbuffer HW_Gpu : register(b12)
{
    float4 HW_PlanetRel;   // xyz: the planet's centre - the camera (m); w: the body's level (m from the centre)
    float4 HW_Draw;        // x: mode (0 sea grid, 1 patches, 2 river segments, 3 near disc); y: grid columns / patch cells / disc rings; z: grid rows / disc sectors; w: first patch or segment, or the near disc's radius (modes 0, 3)
    float4 HW_Up;          // the body's tile: xyz up, w R0 (m)
    float4 HW_E1;          // xyz E1, w cell (m)
    float4 HW_E2;          // xyz E2, w cells a side (0: no tile)
    float4 HW_Cam;         // x, y: the camera in the tile's plane (m); z: depth past the tile (m); w: 1 = waves
    float4 HW_Mask;        // x MaskW, y MaskH, z LakeW, w LakeH
    float4 HW_Bd0;         // the billboard's Color: VarCode, (still: per vertex), MaskCode, depth
    float4 HW_Bd1;         // -1, reflective (flow + rain), AlphaSaturation (liquid, moon, lightning), AlphaCutout (wind)
    float4 HW_Bd2;         // x: SoftParticleDistanceScale (the phase frame); y: angle per grid cell; z: lake id + 1 (0 sea); w: time
    float4 HW_WaveA[28];   // per wave: Kx, Ky, amplitude x the set's scale, phase at the camera (rad, mod 2 pi)
    float4 HW_WaveB[28];   // per wave: K, omega (2026-10-23; was the wavelength, 2 pi / K), 1 = swell (0 wind band), the noise seed (int bits: asint)
    float4 HW_WaveC[28];   // per swell: along and across at the camera, 1/along, 1/across; per wind band: its Choppy
    float4 HW_WaveN;       // x: waves in the list
    float4 HW_RegUp;       // Hydro's simulated region (Partner.PublishRegion): xyz up, w R0 (0: no region)
    float4 HW_RegE1;       // xyz E1, w its side (N x Dx, m)
    float4 HW_RegE2;       // xyz E2, w 1: Hydro's own ocean is in there (the sea steps aside too)
    float4 HW_Storm;       // the storm sea (worlds/StormSea.ShaderIn): U10, the drawn waves' sigma, the active and residual thresholds; 0 not a sea
    float4 HW_Fft[3];      // 2026-10-23 the Fourier sea, per cascade: the camera's plane point modulo its length (m), its length, its shortest wave
    float4 HW_FftT;        // x 1: this body is the Fourier sea; y the time's place between the pair's fields; z the frame's time past the newer's (s); w cascade 0's cell (m)
    float4 HW_Pass;        // 2026-10-23 x 1: drawn before the atmosphere, writing depth (GpuWater.BeforeAtmosphere); y the near range it writes short of (m); z, w the gravity grid's window: its first sector, all its sectors (0: draw them all)
    float4 HW_FftShore;    // 2026-10-25 the shore on the Fourier sea (FftSea.ShoreScale): x Hs (m), y the peak's deep-water wavenumber (rad/m), z Gamma, w 1: on
    float4 HW_RegOwn;      // x/z: Hydro's ownership grid; w: ocean swash phase in radians + 1 (0 when unavailable)
    float4 HW_Optic;       // 2026-10-31 type+1, y signed wave-aware eye depth m, z cloud 0..1 (SkyState), w atmoStrength 0/1
    float4 HW_MouthN;      // 2026-11-09 x: river mouths in the list (GpuMouths); y: shared FFT amplitude scale (1 default)
    float4 HW_Mouth[8];    // xyz the mouth's direction from the planet's centre, w the river's width (m)
    float4 HW_MouthAx[8];  // xyz the river's heading there (unit, tangent)
    float4 HW_W4CSNear;    // Wave 4D dual-cascade: originRelXY, halfSpan, texel (packed into existing b12)
    float4 HW_W4CSFar;
    float4 HW_W4CSSun;     // sunDir.xyz, rBase
    float4 HW_W4CSE1;      // e1.xyz, enable
    float4 HW_W4CSE2;      // e2.xyz, horizonFade
    float4 HW_W4CSPlanet;  // planetCenterCamRel.xyz, camAltAboveBase
    float4 HW_W4HiZ;       // fullW, fullH, invW, invH
    float4 HW_W4Flags;     // x ssr, y octa t100, z hiz t101, w cloud t102
    float4 HW_W4Moon;      // moonDir.xyz, moonIllum
    float4 HW_W4Night;     // sunElevRad, godraySteps, shoreCoat 0..1, valid
    float4 HW_W4PhaseAnchor; // camera - 4096 m double-precision anchor (xyz), w=1 valid
};
Texture2D<float> HW_HydroOwn : register(t49);     // 2026-10-26 1: Hydro draws and swims this block of its region (the shallows, ShoreOwn)
Texture2D<float4> HW_FftTex : register(t46);      // FftField x 2 (the pair: older rows 0..2N-1, newer 2N..4N-1)
// 2026-10-23 the Fourier sea's slope moments for its level of detail (GpuWater.FftLeanUpload): slice (s * 3 + c) * 2 + k for the
// pair's field s (0 older, 1 newer) and cascade c; k 0: (sx, sy, sx^2, sy^2), k 1: (sx sy, the foam (cascade 0), 0, 0); mipped
// (GenerateMips: box), read through an anisotropic, wrapping sampler of Water's own (s12)
Texture2DArray<float4> HW_FftLean : register(t47);
Texture2D<float> HW_OceanMask : register(t40);     // 1: the sea or next to it (Manifest.OceanNear)
Texture2D<uint> HW_LakeIds : register(t41);        // the manifest's lake ids (0: none)
Texture2D<float2> HW_TileGround : register(t42);   // the tile's ground over R0 (m), its ice (m)
Texture2D<uint2> HW_TileWet : register(t43);       // 8x8 fine wet bitmask per tile cell (bit = sy * 8 + sx)
// 2026-12-13 (0.1.3) THE GLOBAL COAST FIELD: R16_Float 2048 x 1024 equirectangular (lon -pi..pi, lat pi/2..-pi/2): the planet's ground over the
// DRAWN sea (m, - under it), clamped to +-128 (CoastField.cs). Read bilinear by Load: outside the tile it replaces the nearest-sampled ocean mask.
Texture2D<float> HW_CoastH : register(t110);
// THE FINE SHORE ATLAS (SheetLake.FineBlock / FineAtlas): a tile cell's block of sub x sub 2 m samples of the ground over the body's level
// (m, clamped +-64), the band cells only. HW_FineIdx: per cell 0 or block + 1; HW_FineAtlas: 64 blocks a row, blocks sub x sub texels.
Texture2D<uint> HW_FineIdx : register(t111);
Texture2D<float> HW_FineAtlas : register(t112);
// Track 1 (Fluid Flux 2.0 + EasyWaterscape CoastMaker): 2-pass tight-bay smoothed shore distance & shore-inward unit direction
// uploaded once per tile swap (R=smoothDistM, G=inwardX, B=inwardY, A=signed distance to the waterline + 64, 0: none). Disjoint RevRenderBus slot t113.
Texture2D<float4> HW_ShoreField : register(t113);
struct HW_Patch { float4 box; float4 lvl; float4 bd0; float4 bd1; float4 bd2; };
StructuredBuffer<HW_Patch> HW_Patches : register(t44);
// a river's segment (the shared FarRivers' ribbon, node to downstream node, GpuRivers.cs): a, b its two ends from the planet's
// centre (w: the drawn half-widths there); sa, sb the sides there (sb.w: the cell, m = the segment's length); up (w: the phase
// frame); bd0, bd1 the billboard's Color and (custom projection, reflective, AlphaSaturation, AlphaCutout), as Hydro's far layer
struct HW_River { float4 a; float4 b; float4 sa; float4 sb; float4 up; float4 bd0; float4 bd1; };
StructuredBuffer<HW_River> HW_Rivers : register(t52);   // 2026-11-09: was t45 -- Biosphere's VAT (FishShader.VatSlot) is t45, and the water's unbind after its pass cleared it: the city people drew as floating heads

static const float HW_PI = 3.14159265358979;

float HW_SphereHit(float3 o, float3 d, float3 c, float r)
{
    float3 oc = o - c;
    float b = dot(oc, d);
    float q = dot(oc, oc) - r * r;
    float disc = b * b - q;
    if (disc < 0) return -1;
    float s = sqrt(disc);
    float t = q > 0 ? -b - s : -b + s;
    return t > 0 ? t : -1;
}

// The cell of Manifest.Cell: latitude asin(y), longitude atan2(x, -z); row 0 at the north pole, column 0 at -180 degrees.
int2 HW_Cell(float3 d, float w, float h)
{
    // the latitude by atan2, not asin: the compiled asin is off by up to 6.8e-5 rad (4 m on a 60 km planet), atan2 by 1.2e-5
    // (GpuCheck T, measured on the game's compiler)
    float lat = atan2(d.y, length(d.xz));
    float lon = atan2(d.x, -d.z);
    int j = clamp((int)((0.5 - lat / HW_PI) * h), 0, (int)h - 1);
    int i = clamp((int)((lon + HW_PI) / (2 * HW_PI) * w), 0, (int)w - 1);
    return int2(i, j);
}

// WaveSet.Fade / SwellFade / SwellPeakVisibility
float HW_Smooth01(float f) { f = saturate(f); return f * f * (3 - 2 * f); }
float HW_Fade(float c) { return HW_Smooth01((c - 3.0) / 3.0); }
float HW_SwellFade(float c) { return HW_Smooth01((c - 6.0) / 4.0); }
float HW_PeakVis(float c) { return HW_Smooth01((c - 12.0) / 16.0); }

// WaveSet.PacketHash / PacketNoise
float HW_PacketHash(int x, int y, int seed)
{
    uint h = (uint)x * 1597334677u ^ (uint)y * 3812015801u ^ (uint)seed;
    h ^= h >> 16; h *= 2246822519u; h ^= h >> 13; h *= 3266489917u; h ^= h >> 16;
    return (h & 0x00ffffffu) / 8388607.5 - 1.0;
}
float HW_PacketNoise(float u, float v, int seed, out float du, out float dv)
{
    int ix = (int)floor(u), iy = (int)floor(v);
    float x = u - ix, y = v - iy;
    float sx = x * x * x * (x * (x * 6 - 15) + 10);
    float sy = y * y * y * (y * (y * 6 - 15) + 10);
    float dsx = 30 * x * x * (x - 1) * (x - 1);
    float dsy = 30 * y * y * (y - 1) * (y - 1);
    float a = HW_PacketHash(ix, iy, seed), b = HW_PacketHash(ix + 1, iy, seed);
    float c = HW_PacketHash(ix, iy + 1, seed), d = HW_PacketHash(ix + 1, iy + 1, seed);
    float ab = a + (b - a) * sx, cd = c + (d - c) * sx;
    du = ((b - a) * (1 - sy) + (d - c) * sy) * dsx;
    dv = (cd - ab) * dsy;
    return ab + (cd - ab) * sy;
}

// WaveSet.Height, number for number (its constants), at plane offset (dx, dy) m from the camera's plane point.
// The shore field (ShoreWaveField) is not on the GPU: away from a shore it is the same; along a shore the CPU's phase follows
// the distance to it and this does not.
// 2026-10-23: at dt seconds from the frame's time (B.y is each band's omega; the spray asks for its crests' past).
float HW_WavesAt(float dx, float dy, float dt, float cell, float waterDepth, float depthX, float depthY, out float gx, out float gy)
{
    const float ShallowMean = 0.176197052001953125, DeepMean = 0.149445980787277222;
    const float ShallowScale = 1.18 / (1.0 - 0.176197052001953125), DeepScale = 1.18 / (1.0 - 0.149445980787277222);
    const float BroadScale = 1.18 / (1.0 - 0.375);
    float h = 0; gx = 0; gy = 0;
    float depth01 = saturate((waterDepth - 2.0) / 18.0);
    float deep = depth01 * depth01 * (3 - 2 * depth01);
    float deepGradient = depth01 > 0 && depth01 < 1 ? 6 * depth01 * (1 - depth01) / 18.0 : 0;
    float deepX = deepGradient * depthX, deepY = deepGradient * depthY;
    int n = (int)HW_WaveN.x;
    [loop] for (int i = 0; i < n; i++)
    {
        float4 A = HW_WaveA[i], B = HW_WaveB[i];
        bool swell = B.z > 0.5;
        if (!swell && HW_FftT.x > 0.5) continue;        // 2026-10-23 the Fourier sea has the wind's waves (FftSea)
        float lambda = 6.2831853 / B.x;              // (WaveSet.Lambda: 2 pi / k for every band)
        float w = cell > 0 ? (swell ? HW_SwellFade(lambda / cell) : HW_Fade(lambda / cell)) : 1.0;
        float a = A.z * w;
        if (a == 0) continue;
        float spatial = A.x * dx + A.y * dy - B.y * dt;      // + the camera's part and the frame's time, inside A.w
        if (swell)
        {
            float4 C = HW_WaveC[i];
            float invK = 1.0 / B.x, fx = A.x * invK, fy = A.y * invK;
            float along = C.x + (fx * dx + fy * dy - B.y * invK * 0.5 * dt) * C.z;
            float across = C.y + (-fy * dx + fx * dy) * C.w;
            float nu, nv;
            float packet = HW_PacketNoise(along, across, asint(B.w), nu, nv);
            float packetX = nu * fx * C.z - nv * fy * C.w;
            float packetY = nu * fy * C.z + nv * fx * C.w;
            float ph = spatial + A.w + 0.85 * packet;
            float sn, cs; sincos(ph, sn, cs);
            float u = 0.5 * (1 + sn), u2 = u * u, u4 = u2 * u2, u8 = u4 * u4;
            float u9 = u8 * u, u10 = u8 * u2, u13 = u8 * u4 * u, u14 = u8 * u4 * u2;
            float lowShape = ShallowScale * (u10 - ShallowMean);
            float highShape = DeepScale * (u14 - DeepMean);
            float peakVis = cell > 0 ? HW_PeakVis(lambda / cell) : 1.0;
            float peakedShape = lowShape + (highShape - lowShape) * deep;
            float peakedPhase = cs * (5 * ShallowScale * u9 * (1 - deep) + 7 * DeepScale * u13 * deep);
            float broadShape = BroadScale * (u2 - 0.375);
            float shape = broadShape + (peakedShape - broadShape) * peakVis;
            float shapePhase = cs * BroadScale * u * (1 - peakVis) + peakedPhase * peakVis;
            float packet01 = 0.5 + 0.5 * packet;
            // 0.4 + 1.55 p^2 is a 5x swing inside one 7 m noise cell: the crest pops. A group is 0.82 to 1.18, and the crest still travels.
            float envelope = 0.82 + 0.36 * packet01 * packet01;
            float envelopeX = 0.36 * packet01 * packetX;
            float envelopeY = 0.36 * packet01 * packetY;
            float depthGain = 1 + 0.65 * deep;
            float amplitude = a * envelope * depthGain;
            h += amplitude * shape;
            gx += amplitude * (shapePhase * (A.x + 0.85 * packetX) + (highShape - lowShape) * deepX)
                + a * shape * (envelopeX * depthGain + 0.65 * envelope * deepX);
            gy += amplitude * (shapePhase * (A.y + 0.85 * packetY) + (highShape - lowShape) * deepY)
                + a * shape * (envelopeY * depthGain + 0.65 * envelope * deepY);
        }
        else
        {
            float s, c; sincos(spatial + A.w, s, c);
            h += a * s;
            gx += a * A.x * c; gy += a * A.y * c;
        }
    }
    return h;
}
float HW_Waves(float dx, float dy, float cell, float waterDepth, float depthX, float depthY, out float gx, out float gy)
{
    return HW_WavesAt(dx, dy, 0, cell, waterDepth, depthX, depthY, gx, gy);
}

// 2026-10-23 THE PEAKED CRESTS: WaveSet.Displace, number for number. The wind bands' horizontal (trochoidal) motion D of the rest
// point at plane offset (dx, dy) from the camera's, its Jacobian's terms J = (jxx, jxy, jyy), and the wind bands' own height, all at
// dt seconds from the frame's time (0 for the water; the spray asks for its crests' past). Gerstner: the water on both sides of a
// crest is carried toward it (a sharp top), the trough is spread (a broad one).
float HW_WindWaves(float dx, float dy, float dt, float cell, out float2 D, out float3 J)
{
    D = 0; J = float3(1, 0, 1);
    float h = 0;
    int n = (int)HW_WaveN.x;
    [loop] for (int i = 0; i < n; i++)
    {
        float4 A = HW_WaveA[i], B = HW_WaveB[i], C = HW_WaveC[i];
        if (B.z > 0.5) continue;                       // a swell: already a peaked shape, it does not move
        float w = cell > 0 ? HW_Fade(6.2831853 / B.x / cell) : 1.0;
        float a = A.z * w;
        if (a == 0) continue;
        float s, c; sincos(A.x * dx + A.y * dy + A.w - B.y * dt, s, c);
        float m = C.x * a / B.x;
        D += m * A.xy * c;
        J -= m * s * float3(A.x * A.x, A.x * A.y, A.y * A.y);
        h += a * s;
    }
    return h;
}

// 2026-10-23 THE FOURIER SEA (FftSea.cs; Tessendorf, NVIDIA OceanCS, Horvath 2015): FftSea.Fetch / Sample, number for number.
static const int HW_FFT_N = 128;
// cascade c at plane offset rel from the camera: A (Dx, Dy, h, Jxy), B (Sx, Sy, Jxx, Jyy) -- bilinear on its periodic grid, in
// each of the pair's fields, then between them
void HW_FftFetch(int c, float2 rel, out float4 A, out float4 B)
{
    const int N = HW_FFT_N;
    float L = HW_Fft[c].z;
    float2 u = (HW_Fft[c].xy + rel) / L;
    u = (u - floor(u)) * N;
    int2 i0 = (int2)floor(u); float2 t = u - i0;
    if (i0.x >= N) i0.x -= N; if (i0.y >= N) i0.y -= N;
    int2 i1 = int2(i0.x + 1 == N ? 0 : i0.x + 1, i0.y + 1 == N ? 0 : i0.y + 1);
    float4 Ap[2], Bp[2];
    [unroll] for (int s = 0; s < 2; s++)
    {
        int ya = s * 2 * N, yb = ya + N, x0 = c * N + i0.x, x1 = c * N + i1.x;
        float4 a00 = HW_FftTex.Load(int3(x0, ya + i0.y, 0)), a10 = HW_FftTex.Load(int3(x1, ya + i0.y, 0));
        float4 a01 = HW_FftTex.Load(int3(x0, ya + i1.y, 0)), a11 = HW_FftTex.Load(int3(x1, ya + i1.y, 0));
        float4 b00 = HW_FftTex.Load(int3(x0, yb + i0.y, 0)), b10 = HW_FftTex.Load(int3(x1, yb + i0.y, 0));
        float4 b01 = HW_FftTex.Load(int3(x0, yb + i1.y, 0)), b11 = HW_FftTex.Load(int3(x1, yb + i1.y, 0));
        Ap[s] = (a00 * (1 - t.x) + a10 * t.x) * (1 - t.y) + (a01 * (1 - t.x) + a11 * t.x) * t.y;
        Bp[s] = (b00 * (1 - t.x) + b10 * t.x) * (1 - t.y) + (b01 * (1 - t.x) + b11 * t.x) * t.y;
    }
    A = Ap[0] + (Ap[1] - Ap[0]) * HW_FftT.y;
    B = Bp[0] + (Bp[1] - Bp[0]) * HW_FftT.y;
}

// The cascade weights a mesh of this cell can carry (FftSea.Weight: WaveSet.Fade on each cascade's shortest wave; cell 0 all)
float3 HW_FftWeights(float cell)
{
    return cell > 0 ? float3(HW_Fade(HW_Fft[0].w / cell), HW_Fade(HW_Fft[1].w / cell), HW_Fade(HW_Fft[2].w / cell)) : float3(1, 1, 1);
}

// 2026-10-25 THE SHORE ON THE FOURIER SEA, number for number FftSea.ShoreScale (Hopeless Tides 0.9.0 FftCorner): the open sea's scale at
// water depth d -- the shoaling at the peak (Ks, Eckart's kh, at most 1.8) under the breaking cap a Hs <= Gamma d; 0 at the waterline.
// 2026-11-09 RIVER MEETS SEA (GpuMouths.cs): the share of the river's jet at a point of a body (dir: from the planet's centre, unit;
// rad: the body's level from the centre). Plane jet (Albertson et al. 1950; a river mouth is one past ~9 widths, Rowland et al. 2009):
// the centre's share min(1, 2.28 (b0/x)^0.5), the half-width b0/2 + 0.1 x, Gaussian across (half at the half-width); behind the
// mouth (x < 0) it falls within a width. The most of the mouths in the list.
float HW_RiverShare(float3 dir, float rad)
{
    float share = 0;
    int n = (int)(HW_MouthN.x + 0.5);
    [loop] for (int i = 0; i < n; i++)
    {
        float3 dm = (dir - HW_Mouth[i].xyz) * rad;
        float b0 = HW_Mouth[i].w;
        if (dot(dm, dm) > 900.0 * b0 * b0) continue;      // past 30 widths: under 0.42 of the river's speed at the centre, falling
        float x = dot(dm, HW_MouthAx[i].xyz);
        float y = length(dm - x * HW_MouthAx[i].xyz - dot(dm, dir) * dir);
        float uc = x > 0 ? min(1.0, 2.28 * sqrt(b0 / max(x, 1e-3))) : exp(-(x / b0) * (x / b0));
        float bh = 0.5 * b0 + 0.1 * max(x, 0);
        share = max(share, uc * exp(-0.6931 * (y / bh) * (y / bh)));
    }
    return saturate(share);
}

float HW_FftShoreScale(float d)
{
    if (HW_FftShore.w < 0.5 || d < 0) return 1;      // d under 0: not known (past the tile: the open sea's)
    if (d <= 0) return 0;
    float k0h = HW_FftShore.y * d, ks = 1;
    if (k0h < 6)
    {
        float kh = k0h / sqrt(tanh(k0h));
        float n2 = tanh(kh) * (1 + 2 * kh / sinh(2 * kh));
        ks = min(1.8, rsqrt(n2));
    }
    return min(ks, HW_FftShore.z * d / max(HW_FftShore.x, 1e-3));
}

// The breaking cap above (Hs <= Gamma * depth) flattened a shallow shelf: from altitude that shelf is
// most of the view, and it read as a pale tiled sheet beside the near-shore window's sea. The crest
// height is still held under the water on the vertex. Only the last metre at the waterline goes quiet.
float HW_FftShelf(float d)
{
    if (d < 0) return 1;
    return smoothstep(0.15, 1.2, d);
}

// The sea at rest offset rel, cascades weighted w: its height (returned), displacement D, slope S over the rest plane, and the
// motion's Jacobian matrix J = I + dD/dx0 (xx, xy, yy)
float HW_FftAt(float2 rel, float3 w, out float2 D, out float2 S, out float3 J)
{
    D = 0; S = 0; J = float3(1, 0, 1);
    float h = 0;
    [unroll] for (int c = 0; c < 3; c++)
    {
        if (w[c] <= 0) continue;
        float4 A, B; HW_FftFetch(c, rel, A, B);
        D += w[c] * A.xy; h += w[c] * A.z; J.y += w[c] * A.w;
        S += w[c] * B.xy; J.x += w[c] * B.z; J.z += w[c] * B.w;
    }
    return h;
}
void HW_ShaftBasis(out float3 e1, out float3 e2)
{
    e1 = HW_E1.xyz;
    e2 = HW_E2.xyz;
}

bool HW_ShaftJacobian(float2 rel, out float3 J)
{
    J = float3(1, 0, 1);
    if (HW_FftT.x < 0.5) return false;
    float2 D, S;
    HW_FftAt(rel, float3(1, 1, 1), D, S, J);
    float fftScale = HW_MouthN.y > 0.0 ? HW_MouthN.y : 1.0;
    J = float3(1, 0, 1) + (J - float3(1, 0, 1)) * fftScale;
    return true;
}

// Cascade 0's breaking state at rest offset rel (the newer field): x the age of its last breaking episode's start, y of its end
// (s, at the frame's time), z the crest's height then, w its foam; bilinear (Load: exact at a texel)
float4 HW_FftBreak(float2 rel)
{
    const int N = HW_FFT_N;
    float2 u = (HW_Fft[0].xy + rel) / HW_Fft[0].z;
    u = (u - floor(u)) * N;
    int2 i0 = (int2)floor(u); float2 t = u - i0;
    if (i0.x >= N) i0.x -= N; if (i0.y >= N) i0.y -= N;
    int2 i1 = int2(i0.x + 1 == N ? 0 : i0.x + 1, i0.y + 1 == N ? 0 : i0.y + 1);
    int y0 = 2 * N, x0 = 3 * N;
    float4 a = HW_FftTex.Load(int3(x0 + i0.x, y0 + i0.y, 0)), b = HW_FftTex.Load(int3(x0 + i1.x, y0 + i0.y, 0));
    float4 c = HW_FftTex.Load(int3(x0 + i0.x, y0 + i1.y, 0)), d = HW_FftTex.Load(int3(x0 + i1.x, y0 + i1.y, 0));
    float4 r = (a * (1 - t.x) + b * t.x) * (1 - t.y) + (c * (1 - t.x) + d * t.x) * t.y;
    r.xy += HW_FftT.z;
    return r;
}

// 2026-10-23 THE LEVEL OF DETAIL (Bruneton, Neyret & Holzschuch 2010): cascade c over the footprint whose plane extent is the
// rest point's screen derivatives (dx, dy, m): the mean slope m, the slope variance v under it (E[s^2] - E[s]^2, both axes) and
// the mean foam f (cascade 0's), blended between the pair's fields. At a footprint under a texel this is the bilinear field.
static float HW_ReadsNow = 0, HW_ReadsWas = 0;   // HW_PROF_COUNT (the render kit only): filtered reads a pixel, now and before the cut
void HW_FftLeanAt(int c, float2 rel, float2 dx, float2 dy, bool wantFoam, out float2 m, out float v, out float2 f)
{
    // 2026-10-23: explicit levels, not SampleGrad: the test device's gradient sampling did not give the trilinear result for an
    // isotropic footprint (GpuCheck L, mode -3), SampleLevel did (mode -2). The footprint's anisotropy up to 2:1 is two taps along
    // its long axis at the level of half of it; past that the long axis sets the level (blurred, never aliased).
    const float N = HW_FFT_N;
    float L = HW_Fft[c].z;
    float2 uv = (HW_Fft[c].xy + rel) / L + (0.5 / N), gx = dx / L, gy = dy / L;
    float lx = length(gx) * N, ly = length(gy) * N;
    float2 ax = lx >= ly ? gx : gy; float major = max(lx, ly), minor = min(lx, ly);
    bool two = major > 1.5 * minor;
    float lod = max(0, log2(max(two ? max(0.5 * major, minor) : major, 1e-6)));
    float2 o = two ? 0.25 * ax : 0;
    float4 a = 0, b = 0;
    [unroll] for (int k = 0; k < 2; k++)
    {
        if (k == 1 && !two) break;
        float2 q = uv + (k == 0 ? o : -o);
        float4 a0 = HW_FftLean.SampleLevel(HW_LeanSampler, float3(q, c * 2), lod);
        float4 a1 = HW_FftLean.SampleLevel(HW_LeanSampler, float3(q, 6 + c * 2), lod);
        HW_ReadsNow += wantFoam ? 4 : 2;
        a += a0 + (a1 - a0) * HW_FftT.y;
        if (wantFoam)
        {
            float4 b0 = HW_FftLean.SampleLevel(HW_LeanSampler, float3(q, c * 2 + 1), lod);
            float4 b1 = HW_FftLean.SampleLevel(HW_LeanSampler, float3(q, 6 + c * 2 + 1), lod);
            b += b0 + (b1 - b0) * HW_FftT.y;
        }
    }
    float n = two ? 0.5 : 1; a *= n; b *= n;
    m = a.xy;
    v = max(a.z - a.x * a.x, 0) + max(a.w - a.y * a.y, 0);
    f = b.yz;                                                     // the foam left behind (cascade 0), the crest score
}

// 2026-10-23 NO TILE REPEATS (owner: 'the tiling is horrible' / 'dont hide them. fix them'). A cascade is one N x N tile; read far
// out, the same tile side by side is a lattice. So the pixel's read is HEX-TILED (Heitz & Neyret 2018, 'High-performance by-example
// noise using a histogram-preserving blending operator'; Mikkelsen 2022, 'Practical real-time hex-tiling'): the plane is cut into
// a triangle grid fixed to the sea (the tile plane, not the camera), each grid vertex reads the tile at its own random offset,
// and the three reads round a point are blended by its barycentric weights. The slope field is near Gaussian, so the blend of
// the means is variance-preserving (sum w m / sqrt(sum w^2)); the variance under the footprint and the foam blend linearly.
// The waves keep every scale and their motion (only offsets, no rotation: they still travel downwind); nothing repeats.
// Only the cascades the vertex does not carry are read this way: the swimmer's and the mesh's water stay the simulated one.
static const float HW_HEX = 2.0;           // CHOSEN: grid triangles per tile length / 2 sqrt 3 (about 0.29 of a tile across)
void HW_TriGrid(float2 q, out float3 w, out int2 v1, out int2 v2, out int2 v3)
{
    q *= 3.4641016;                                                   // 2 sqrt 3
    float2 sk = float2(q.x - 0.57735027 * q.y, 1.15470054 * q.y);   // to the skewed (triangle) lattice
    int2 base = (int2)floor(sk);
    float3 t = float3(frac(sk), 0); t.z = 1 - t.x - t.y;
    float s = t.z < 0 ? 1 : 0, s2 = 2 * s - 1;
    w = float3(-t.z * s2, s - t.y * s2, s - t.x * s2);
    v1 = base + int2(s, s); v2 = base + int2(s, 1 - s); v3 = base + int2(1 - s, s);
}
float2 HW_HexOffset(int2 v, int c)
{
    uint h = (uint)v.x * 1597334677u ^ (uint)v.y * 3812015801u ^ (uint)(c + 1) * 2654435761u;
    h ^= h >> 16; h *= 2246822519u; h ^= h >> 13;
    return float2(h & 0xffffu, h >> 16) / 65536.0;                   // a fraction of the tile, each way
}
// 2026-10-23 THE COST (the render kit's per-part timer: from 4 km up the hex-tiled reads were two thirds of the sea's pixel
// time -- up to 56 filtered reads a pixel). Two cuts, neither visible:
//   - at the tile's top level (the footprint covers the whole tile) every offset reads the same texel: the tile's mean. One read.
//   - a grid vertex whose weight is small is not read: the weights lose a floor (HW_HEX_CUT) and are renormalised, so a read
//     fades to nothing before it is skipped -- no edge where it stops. Most of the plane is then one or two reads, not three.
static const float HW_HEX_CUT = 0.04;      // CHOSEN: a sharpened weight under 4 % adds no visible slope
float HW_LeanLod(int c, float2 dx, float2 dy)
{
    // HW_FftLeanAt's level, the same rule (the longer axis halved where it takes two taps)
    float L = HW_Fft[c].z, lx = length(dx) / L * HW_FFT_N, ly = length(dy) / L * HW_FFT_N;
    float major = max(lx, ly), minor = min(lx, ly);
    return log2(max(major > 1.5 * minor ? max(0.5 * major, minor) : major, 1e-6));
}
void HW_FftLeanHex(int c, float2 abs, float2 rel, float2 dx, float2 dy, out float2 m, out float v, out float2 f)
{
    m = 0; v = 0; f = 0;
    {
        float Lc = HW_Fft[c].z, lx = length(dx) / Lc * HW_FFT_N, ly = length(dy) / Lc * HW_FFT_N;
        HW_ReadsWas += 3 * (max(lx, ly) > 1.5 * min(lx, ly) ? 2 : 1) * (c == 0 ? 4 : 2);
    }
#ifndef HW_PROF_NOCUT
    [branch] if (HW_LeanLod(c, dx, dy) >= log2(HW_FFT_N))
    {
        HW_FftLeanAt(c, rel, dx, dy, c < 2, m, v, f);              // the tile's mean: any offset gives it
        return;
    }
#endif
    float L = HW_Fft[c].z;
    float3 w; int2 v1, v2, v3;
    HW_TriGrid(abs / (L / HW_HEX), w, v1, v2, v3);
    // sharpened a little (Mikkelsen): less of the blend's softening between cells, the same partition; then the floor off
    w = w * w * w; w /= max(w.x + w.y + w.z, 1e-6);
#ifndef HW_PROF_NOCUT
    w = max(w - HW_HEX_CUT, 0); w /= max(w.x + w.y + w.z, 1e-6);
#endif
    float2 mi, fi; float ai;
    [branch] if (w.x > 0) { HW_FftLeanAt(c, rel + HW_HexOffset(v1, c) * L, dx, dy, c < 2, mi, ai, fi); m += w.x * mi; v += w.x * ai; f += w.x * fi; }
    [branch] if (w.y > 0) { HW_FftLeanAt(c, rel + HW_HexOffset(v2, c) * L, dx, dy, c < 2, mi, ai, fi); m += w.y * mi; v += w.y * ai; f += w.y * fi; }
    [branch] if (w.z > 0) { HW_FftLeanAt(c, rel + HW_HexOffset(v3, c) * L, dx, dy, c < 2, mi, ai, fi); m += w.z * mi; v += w.z * ai; f += w.z * fi; }
    float hexN = 1.0 / sqrt(max(dot(w, w), 1e-6));
    f.y *= hexN;
    m *= hexN;                                 // variance-preserving: the slope field is near Gaussian
}

// The tile's plane point (gnomonic, TangentGrid.UV x Cell) of a planet direction, and the camera's
float2 HW_TilePlane(float3 dir)
{
    float t = HW_Up.w / max(dot(dir, HW_Up.xyz), 1e-4);
    float half = HW_E2.w * 0.5 * HW_E1.w;
    return float2(dot(dir * t, HW_E1.xyz) + half, dot(dir * t, HW_E2.xyz) + half);
}

// SurfaceFrame.Ground: the tile's ground (over R0) and its slope per metre, bilinear on cell centres; and its ice
float HW_TileGroundAt(float2 q, out float dx, out float dy, out float ice)
{
    int n = (int)HW_E2.w;
    float cell = HW_E1.w;
    float fu = q.x / cell - 0.5, fv = q.y / cell - 0.5;
    int x0 = (int)floor(fu), y0 = (int)floor(fv);
    float tx = fu - x0, ty = fv - y0;
    int xa = clamp(x0, 0, n - 1), xb = clamp(x0 + 1, 0, n - 1), ya = clamp(y0, 0, n - 1), yb = clamp(y0 + 1, 0, n - 1);
    float2 A = HW_TileGround.Load(int3(xa, ya, 0)), B = HW_TileGround.Load(int3(xb, ya, 0));
    float2 C = HW_TileGround.Load(int3(xa, yb, 0)), D = HW_TileGround.Load(int3(xb, yb, 0));
    dx = ((B.x - A.x) * (1 - ty) + (D.x - C.x) * ty) / cell;
    dy = ((C.x - A.x) * (1 - tx) + (D.x - B.x) * tx) / cell;
    int cx = (int)floor(q.x / cell), cy = (int)floor(q.y / cell);
    ice = cx < 0 || cy < 0 || cx >= n || cy >= n ? 0 : HW_TileGround.Load(int3(cx, cy, 0)).y;
    return (A.x * (1 - tx) + B.x * tx) * (1 - ty) + (C.x * (1 - tx) + D.x * tx) * ty;
}

bool HW_InTile(float2 q) { float e = HW_E2.w * HW_E1.w; return HW_E2.w > 0 && q.x >= 0 && q.y >= 0 && q.x < e && q.y < e; }
bool HW_TileWetBitAt(float2 q)
{
    if (HW_E2.w <= 0) return true;
    float e = HW_E2.w * HW_E1.w;
    if (q.x < 0 || q.y < 0 || q.x >= e || q.y >= e) return true;
    int n = (int)HW_E2.w;
    float cell = HW_E1.w;
    float fx = q.x / cell, fy = q.y / cell;
    int cx = (int)floor(fx), cy = (int)floor(fy);
    if (cx < 0 || cy < 0 || cx >= n || cy >= n) return true;
    uint2 m = HW_TileWet.Load(int3(cx, cy, 0));
    if ((m.x | m.y) == 0u) return false;
    uint sx = min(7u, (uint)max(0, (int)floor((fx - cx) * 8.0)));
    uint sy = min(7u, (uint)max(0, (int)floor((fy - cy) * 8.0)));
    uint bit = (sy << 3) | sx;
    uint word = bit < 32u ? m.x : m.y;
    return ((word >> (bit & 31u)) & 1u) != 0u;
}

// ---------------------------------------------------------------- 2026-12-13 (0.1.3) the continuous coast and shore
static const uint HW_FINE_ROW = 64u;            // atlas blocks a row (GpuData.FineRow)

// the coast field at direction d (unit, from the planet's centre): the ground over the drawn sea, bilinear on texel centres, lon wraps, lat clamps
float HW_CoastAt(float3 d)
{
    float lat = atan2(d.y, length(d.xz));
    float lon = atan2(d.x, -d.z);
    float fu = (lon + HW_PI) / (2 * HW_PI) * 2048.0 - 0.5;
    float fv = (0.5 - lat / HW_PI) * 1024.0 - 0.5;
    int i0 = (int)floor(fu), j0 = (int)floor(fv);
    float tx = fu - i0, ty = fv - j0;
    int ia = i0 & 2047, ib = (i0 + 1) & 2047;
    int ja = clamp(j0, 0, 1023), jb = clamp(j0 + 1, 0, 1023);
    float A = HW_CoastH.Load(int3(ia, ja, 0)), B = HW_CoastH.Load(int3(ib, ja, 0));
    float C = HW_CoastH.Load(int3(ia, jb, 0)), D = HW_CoastH.Load(int3(ib, jb, 0));
    return lerp(lerp(A, B, tx), lerp(C, D, tx), ty);
}

// one 2 m texel of the fine atlas (f: the global fine index in the tile). Where its cell has no block (or is off the tile) the texel is the
// COARSE tile's ground at that texel's own place, taken relative to the centre point (gc: the coarse ground there, fallbackRel: the same over the
// level) -- not the centre cell's height, which jumped a whole 32 m cell's slope at a band's edge.
float HW_FineTexel(int2 f, int sub, float tex, float fallbackRel, float gc)
{
    int n = (int)HW_E2.w;
    uint blk = 0u;
    int2 c = int2(0, 0);
    if (f.x >= 0 && f.y >= 0)
    {
        c = (int2)((uint2)f / (uint)sub);
        if (c.x < n && c.y < n) blk = HW_FineIdx.Load(int3(c, 0));
    }
    float res;
    if (blk == 0u)
    {
        float gdx, gdy, gice;
        res = fallbackRel + HW_TileGroundAt(float2(f.x + 0.5, f.y + 0.5) * tex, gdx, gdy, gice) - gc;
    }
    else
    {
        blk -= 1u;
        int2 o = int2((int)(blk % HW_FINE_ROW), (int)(blk / HW_FINE_ROW)) * sub + (f - c * sub);
        res = HW_FineAtlas.Load(int3(o, 0));
    }
    return res;
}

// The ground (m over the body's level) at tile-plane point q on the 2 m samples (C1 cubic Hermite weights, so the contour bends round a
// beach instead of keeping the bilinear's diamond corners), and its slope per metre (the bilinear's: steady across a texel), plus the 2x2
// fine stencil's min/max corners so steep cliff edges can tuck coverage cleanly into the Z-depth-tested rock face without affecting gentle beaches.
bool HW_FineGroundAtEx(float2 q, float coarseRel, out float g, out float2 grad, out float minCorner, out float maxCorner)
{
    g = coarseRel; grad = float2(0, 0); minCorner = coarseRel; maxCorner = coarseRel;
    int sub = (int)(HW_MouthN.w + 0.5);
    if (sub < 2 || HW_E2.w <= 0) return false;
    int n = (int)HW_E2.w;
    float cell = HW_E1.w;
    int cx = (int)floor(q.x / cell), cy = (int)floor(q.y / cell);
    if (cx < 0 || cy < 0 || cx >= n || cy >= n) return false;
    if (HW_FineIdx.Load(int3(cx, cy, 0)) == 0u) return false;
    float tex = cell / sub;
    float fu = q.x / tex - 0.5, fv = q.y / tex - 0.5;
    int2 f0 = int2((int)floor(fu), (int)floor(fv));
    float tx = fu - f0.x, ty = fv - f0.y;
    float gcx, gcy, gci;
    float gc = HW_TileGroundAt(q, gcx, gcy, gci);
    float A = HW_FineTexel(f0, sub, tex, coarseRel, gc), B = HW_FineTexel(f0 + int2(1, 0), sub, tex, coarseRel, gc);
    float C = HW_FineTexel(f0 + int2(0, 1), sub, tex, coarseRel, gc), D = HW_FineTexel(f0 + int2(1, 1), sub, tex, coarseRel, gc);
    float sx = tx * tx * (3.0 - 2.0 * tx), sy = ty * ty * (3.0 - 2.0 * ty);
    g = lerp(lerp(A, B, sx), lerp(C, D, sx), sy);
    grad = float2(lerp(B - A, D - C, ty), lerp(C - A, D - B, tx)) / tex;
    minCorner = min(min(A, B), min(C, D));
    maxCorner = max(max(A, B), max(C, D));
    return true;
}

bool HW_FineGroundAt(float2 q, float coarseRel, out float g, out float2 grad)
{
    float minC, maxC;
    return HW_FineGroundAtEx(q, coarseRel, g, grad, minC, maxC);
}

// Fade only the optical bed to the continuous coarse field at a missing atlas block.
// At a corner both adjacent faces and the diagonal agree on the same four-block stencil.
bool HW_HasFineBlock(int2 c)
{
    int n = (int)HW_E2.w;
    if (any(c < 0) || any(c >= n)) return false;
    return HW_FineIdx.Load(int3(c, 0)) != 0u;
}

float HW_TileBed(float2 q, float coarseRel, bool shoreOn, float shoreG)
{
    float w = 0.0;
    if (shoreOn)
    {
        float2 qu = q / HW_E1.w;
        float2 f = frac(qu) - 0.5;
        float2 edge = smoothstep(0.0, 1.0, (0.5 - abs(f)) * HW_MouthN.w);
        int2 c = (int2)floor(qu);
        int2 d = int2(f.x < 0 ? -1 : 1, f.y < 0 ? -1 : 1);
        w = 1.0;
        if (edge.x < 1.0 && !HW_HasFineBlock(c + int2(d.x, 0))) w = min(w, edge.x);
        if (edge.y < 1.0 && !HW_HasFineBlock(c + int2(0, d.y))) w = min(w, edge.y);
        float corner = max(edge.x, edge.y);
        if (corner < 1.0 && !HW_HasFineBlock(c + d)) w = min(w, corner);
    }
    return max(0.0, -lerp(coarseRel, shoreG, w));
}

// Bilinear Load of the tile-baked smoothed shore distance/inward-direction map (t113, zero extra samplers).
float4 HW_ShoreFieldAt(float2 q)
{
    uint sw, sh;
    HW_ShoreField.GetDimensions(sw, sh);
    if (sw < 2u || sh < 2u || HW_E1.w <= 0.0) return float4(-1.0, 0.0, 0.0, 0.0);
    float2 uv = q / HW_E1.w - 0.5;
    int2 c0 = int2((int)floor(uv.x), (int)floor(uv.y));
    float2 f = saturate(uv - float2(c0));
    int2 maxC = int2((int)sw - 1, (int)sh - 1);
    int2 p00 = clamp(c0, int2(0, 0), maxC);
    int2 p10 = clamp(c0 + int2(1, 0), int2(0, 0), maxC);
    int2 p01 = clamp(c0 + int2(0, 1), int2(0, 0), maxC);
    int2 p11 = clamp(c0 + int2(1, 1), int2(0, 0), maxC);
    float4 a = HW_ShoreField.Load(int3(p00, 0));
    float4 b = HW_ShoreField.Load(int3(p10, 0));
    float4 c = HW_ShoreField.Load(int3(p01, 0));
    float4 d = HW_ShoreField.Load(int3(p11, 0));
    float4 r = lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
    if (!all(isfinite(r)) || min(min(a.w, b.w), min(c.w, d.w)) < 0.25) return float4(-1.0, 0.0, 0.0, 0.0);
    return r;
}

// The shore's calm depth (m) in the fine band: the bed under the point and the least bed within 6 m all round (8 directions), averaged --
// isotropic, so the calm no longer jumps along the tile's axes (the 8 / 12 m diamond of the wet bits), and 0 where the bed reaches the level.
float HW_FineShoreD(float2 q, float coarseRel, float bedHere)
{
    float lo = bedHere;
    float gcx, gcy, gci;
    float gc = HW_TileGroundAt(q, gcx, gcy, gci);
    [unroll] for (int k = 0; k < 8; k++)
    {
        float a = k * 0.78539816;
        float2 qp = q + float2(cos(a), sin(a)) * 6.0;
        float pdx, pdy, pic;
        float cqp = coarseRel + HW_TileGroundAt(qp, pdx, pdy, pic) - gc;
        float gk; float2 gr;
        bool inBand = HW_FineGroundAt(qp, cqp, gk, gr);
        // outside a block the probe's own coarse ground (relative to this point), so the calm depth does not jump across a band's edge
        if (!inBand) gk = cqp;
        lo = min(lo, max(0.0, -gk));
    }
    return 0.5 * (bedHere + lo);
}

// 2026-12-26 THE SEABED THE SHORE WAVES FEEL: its mean over a wave's own footprint (m over the level, below it negative). The bed under one point is
// a 2 m grid beside 32 m cells; a breaker's height and its breaking followed every facet of it.
float HW_ShoreSmooth(float2 q, float coarseRel, float here)
{
    float gcx, gcy, gci;
    float gc = HW_TileGroundAt(q, gcx, gcy, gci), sum = 0.16 * here;
    [unroll] for (int k = 0; k < 6; k++)
    {
        float a = k * 1.04719755;
        float2 qp = q + float2(cos(a), sin(a)) * 5.0;
        float px, py, pi2, gk; float2 gg;
        float cqp = coarseRel + HW_TileGroundAt(qp, px, py, pi2) - gc;
        if (!HW_FineGroundAt(qp, cqp, gk, gg)) gk = cqp;
        sum += 0.14 * gk;
    }
    return sum;
}

static const float HW_GRID_MARGIN = 1.2;
static const uint HW_SPRAY_P = 40;             // 2026-10-23 drops per spindrift emitter in the air at once (CHOSEN)
static const float HW_SPRAY_LIFE = 1.6;        // s: a drop's flight before it is gone (CHOSEN)
// 2026-11-08 THE SPINDRIFT'S RINGS (the Overlord, with a recording: 'it will need its render distance improved'; the one lattice of
// 72 x 72 emitters 6 m apart ended about 216 m from the eye and cost 6.25 ms of GPU a frame -- the GPU water then switched itself off).
// Now HW_SPRAY_RINGS lattices of n x n round the eye (one draw each), each with twice the spacing of the one inside it and a hole where that one lies:
// the far sea throws spray too, with fewer, bigger puffs (each ring: half the drops an emitter, puffs twice as wide). Reach: n/2 x
// spacing x 2^(rings-1). An emitter in a ring's hole costs only the ring arithmetic.
static const uint HW_SPRAY_RINGS = 4;
// The instances are ring-major and, inside a ring, part-major (all emitters' first drop, then their second ...): GpuWater draws ring
// r from instance r n^2 HW_SPRAY_P with only its own n^2 x HW_SprayParts(r) instances, so the drops a far ring leaves out are never run.
uint HW_SprayParts(uint r) { return max(HW_SPRAY_P >> r, 6u); }
void HW_SprayRing(uint inst, uint n, out uint cand, out uint part, out int2 ij, out float st, out bool skip)
{
    uint nn = n * n, r = min(inst / (nn * HW_SPRAY_P), HW_SPRAY_RINGS - 1), loc = inst - r * nn * HW_SPRAY_P, idx = loc % nn;
    part = loc / nn; cand = r * nn + idx;
    ij = int2((int)(idx % n), (int)(idx / n)) - int2((int)(n / 2), (int)(n / 2));
    st = (float)(1u << r);
    int q = (int)(n / 4);
    bool hole = r > 0 && ij.x >= -q && ij.x < q && ij.y >= -q && ij.y < q;
    skip = hole || part >= HW_SprayParts(r);
}
static const uint HW_FINE_SECTORS = 512u;       // GpuData.FineSectors: the sea's denser mesh
static const float HW_DISC_R0 = 0.3;           // m: the near disc's first ring (its centre is the camera's foot)
static const float HW_DISC_OVER = 1.3;         // the disc's rings reach 1.3 x the radius the grid leaves to it, and it is drawn after the
                                               // grid: at a grazing view a few cm between the two meshes' heights moves where a ray meets
                                               // them by metres, so they must overlap, not abut (the kit showed a dotted seam at 1.0)

// How far along the sphere a point (camera-relative) lies from the camera's foot.
float HW_FootDist(float3 p)
{
    float3 c = HW_PlanetRel.xyz;
    return HW_PlanetRel.w * acos(clamp(dot(normalize(p - c), normalize(-c)), -1, 1));
}

// 2026-10-23 THE SPINDRIFT OF THE FOURIER SEA. Emitters are cascade 0's rest points round the camera (HW_Draw.y a side), each a
// parcel of water the sea carries; FftSea records when each last broke (its Jacobian under the breaking threshold) and where its crest
// was then. A drop of age tau exists only if its parcel was breaking at the moment it left (the episode's start and end ages
// bracket tau), and leaves from that crest; then it flies as the band sea's drops do (thrown up, dragged to the wind, falling).
VsOut HW_SprayFft(uint vid, float3 c, float level)
{
    VsOut o = (VsOut)0;
    uint n = (uint)HW_Draw.y;
    float t = HW_Bd2.w, U = HW_Storm.x, cp = HW_Draw.w;
    uint inst = vid / 6, cand, part;
    const int N = HW_FFT_N;
    float s0 = HW_FftT.w;
    int2 ij; float st; bool skip; HW_SprayRing(inst, n, cand, part, ij, st, skip);
    o.position = float4(0, 0, -1, 1); o.hw_bd0 = float4(0, -3, 0, 0); o.hw_body = float4(-3, level, 0, 0);   // (-3: skipped by its ring)
    [branch] if (!skip)
    {
    // the emitter: cascade 0's texel n/2 back to n/2 on from the camera's, every st-th texel in ring st (world-anchored: the grid is
    // the sea's own; the field is periodic, so a far ring reads it wrapped)
    int sti = (int)st;
    int2 camT = (int2)floor(HW_Fft[0].xy / (s0 * st));
    int2 e = (camT + ij) * sti;
    float2 rel = float2(e) * s0 - HW_Fft[0].xy;                       // its rest point from the camera's, in the plane (m)
    int2 ew = e & (N - 1); // HW_FFT_N is a power of two, including for negative ring coordinates
    float4 br = HW_FftTex.Load(int3(3 * N + ew.x, 2 * N + ew.y, 0)); // (episode start age, end age, crest height, foam) at the newer field
    float4 bp = HW_FftTex.Load(int3(3 * N + ew.x, 3 * N + ew.y, 0)); // (the crest's Dx, Dy then)
    float aS = br.x + HW_FftT.z, aE = br.y + HW_FftT.z;
    int2 pk = e * 31 + int2(part * 7 + 3, part * 13 + 5);
    float r0 = HW_Hash(pk), r1 = HW_Hash(pk + int2(11, 2)), r2 = HW_Hash(pk + int2(4, 19)), r3 = HW_Hash(pk + int2(23, 8));
    float tau = frac(t / HW_SPRAY_LIFE + r0) * HW_SPRAY_LIFE;
    // it left while its parcel was breaking (softened by 0.05 s at both ends of the episode), only from Beaufort 8
    float on = smoothstep(aE - 0.05, aE + 0.05, tau) * (1 - smoothstep(aS - 0.05, aS + 0.05, tau)) * smoothstep(17.2, 24.5, U);
    // the wind (as the water's pixel shader reads it)
    float3 pUp = HW_UnpackUp(HW_Bd2.x);
    float3 T1, T2; HW_Frame(pUp, T1, T2);
    float wa = (-HW_Bd1.w - 1) * 6.2831853;
    float3 windS = T1 * cos(wa) + T2 * sin(wa);
    float3 sideS = cross(pUp, windS);
    // the crest it left: the parcel's rest point carried by its displacement then, at its height then
    float3 foot = normalize(-c);
    float3 footW = c + foot * level;
    float3 dirE = normalize(footW + HW_E1.xyz * (rel.x + bp.x) + HW_E2.xyz * (rel.y + bp.y) - c);
    float3 E = c + dirE * (level + br.z);
    bool away = mul(float4(E, 1), frame_.Environment.view_projection_matrix).w < -45 || dot(E - c, E) > 0;
    // 2026-10-23: no early return. The game's compiler (d3dcompiler_47, vs_5_0) refuses the function with one (X4580, 'potentially
    // uninitialized data' and SV_Position 'must be written in every execution path') -- and with it the whole GPU water, silently
    // off in the game since rev. b (HopelessWater.log 14:30:04: 'a frame failed', then never drawn). The drop is computed and
    // then dropped at the one return below.
    bool quiet = on <= 0.001 || away;
    // the flight: as the band sea's drops (the same CHOSEN numbers)
    float kS = saturate((U - 17.2) / 15.5);
    const float Td = 0.4, g = 9.81;
    float u0 = 0.5 * cp, ex = exp(-tau / Td);
    float xAlong = U * tau + (u0 - U) * Td * (1 - ex);
    float vAlong = U + (u0 - U) * ex;
    float v0 = lerp(2.0, 7.0, kS) * (0.5 + r2);
    float zUp = v0 * tau - 0.5 * g * tau * tau, vUp = v0 - g * tau;
    float vSide = (r3 - 0.5) * 3.0;
    float3 q0 = E + windS * xAlong + dirE * zUp + sideS * (vSide * tau);
    float3 vel = windS * vAlong + dirE * vUp + sideS * vSide;
    float life01 = tau / HW_SPRAY_LIFE;
    float rad = lerp(0.25, 0.6, kS) * (0.7 + 0.6 * r1) * (1 + 2.5 * life01) * st;   // the ring's puffs: st times as wide
    float3 toCam = normalize(-q0);
    float3 vs = vel - dot(vel, toCam) * toCam;
    float vl = length(vs);
    float3 ax = vl > 1e-3 ? vs / vl : normalize(cross(toCam, dirE));
    float3 ay = normalize(cross(toCam, ax));
    float lenA = rad + 0.5 * vl * 0.1;
    uint k = vid % 6;
    float2 uv = k == 0 || k == 3 ? float2(0, 0) : k == 1 || k == 5 ? float2(1, 1) : k == 2 ? float2(1, 0) : float2(0, 1);
    float3 q = q0 - ax * (lenA - rad) + ax * ((uv.x - 0.5) * 2 * lenA) + ay * ((uv.y - 0.5) * 2 * rad);
    float alpha = on * smoothstep(0.0, 0.06, tau) * (1 - life01 * life01);
    o.position = mul(float4(q, 1), frame_.Environment.view_projection_matrix);
    o.texcoord = uv;
    o.index = 0;
    o.wposition = q;
#ifdef LIT_PARTICLE
    float3 Vs = normalize(-q);
    o.light = CalculateShadowFast(q) + AmbientDiffuse(Vs, -1.0f) * frame_.Light.ambientDiffuseFactor;
#endif
    o.hw_bd0 = float4(alpha, r3, lenA, rad);
    o.hw_bd1 = float4(windS, t);
    o.hw_bd2 = float4(dirE, life01);
    o.hw_body = float4(-3, level, 0, 0);
    if (quiet)
    {
        o.position = float4(0, 0, -1, 1);
        o.hw_bd0 = float4(0, away ? -1 : -2, 0, 0);                    // (for GpuCheck: -1 out of sight, -2 not thrown)
    }
    }
    return o;
}

// 2026-10-23 STRIPS (the GPU water's first in-game run cost ~80 ms a frame on an RTX 2060): the gravity grid and the lakes' patches
// are drawn as ONE triangle strip each -- a band of the grid is 2 (cols + 1) vertices, two degenerate ones join it to the next --
// so every grid vertex is run through the vertex shader twice instead of six times (a non-indexed triangle list has no vertex
// reuse). HW_StripCount gives the vertex count (GpuData.StripVertices is its C# twin).
static const float HW_SAG_CELL = 150.0;
static const float HW_DEPTH_BIAS = 5e-5;     // explained by __pixel_shader's sag note; the raster depth carries it too (SV_DepthLessEqual)
static const uint HW_STRIP_EXTRA = 2;
// 2026-12-26 the sea's own rings (GpuData.FineRing, number for number): 1.3 % apart to 40 m, where the breakers are and the chop has a shape,
// easing to 4 % over the next 40 rings. x: ring j's radius (m), y: the spacing there over the radius. At 1.3 % to the horizon the far half
// of the vertices drew waves under a pixel.
float2 HW_FineRing(float j)
{
    const float g0 = 0.0129, g1 = 0.040, j0 = 379.0, jr = 40.0;
    float a = min(j, j0), b = clamp(j - j0, 0.0, jr), c = max(j - j0 - jr, 0.0);
    return float2(0.3 * exp(g0 * a + g0 * b + (g1 - g0) * b * b / (2.0 * jr) + g1 * c), g0 + (g1 - g0) * b / jr);
}

// 2026-12-26 THE PLUNGING BREAKER (owner: waves that fall into themselves). A height field cannot overhang, but this surface is a mesh of
// moved points: where the crest is carried shoreward faster than the water in front of it, the sheet folds over it. The push is a narrow
// lobe a little behind the crest line (after Fournier and Reeves 1986, where the orbits lag; a co-developer's Genesis build does the same
// with a lagged sine), and the lip then falls. sb: metres seaward of the crest line (negative: in front of it, shoreward). Hb: its
// height (m). P: how far it has thrown its lip, B: how far it has collapsed into a bore. x: moved shoreward (m), y: raised (m).
float2 HW_BreakerAt(float sb, float Hb, float P, float B)
{
    // the mesh's points drawn toward the crest: 2.6 times as many where the lip is, none lost (the push below is told of it)
    float s = sb * (1.0 - 0.62 * (1.0 - 0.7 * B) * exp(-(sb * sb) / (9.0 * Hb * Hb)));
    float back = max(s, 0.0) / (lerp(2.9, 2.2, P) * Hb), front = max(-s, 0.0) / (lerp(1.7, 0.72, P) * lerp(1.0, 1.7, B) * Hb);
    float eta = exp(-back * back - front * front);
    float l = (s - 0.12 * Hb) / (0.46 * Hb), tip = (s + 0.02 * Hb) / (0.27 * Hb);
    float thrown = P * (1.0 - smoothstep(0.0, 0.55, B));             // the lip is down before the bore runs: no folded shards in the white water
    return float2(sb - s + 1.42 * Hb * thrown * exp(-l * l), Hb * (eta * (1.0 - 0.42 * B) - 0.46 * thrown * thrown * exp(-tip * tip)));
}
// Where the crest line is and what the wave is doing at a point of the shore: D the distance to the waterline (m, ShoreWaveField.BuildArrival),
// d the bed's depth there (HW_ShoreSmooth), sl its slope, ph the shore clock, Hs the sea's height, q the place on the tile (m), cyc: whole turns
// of the clock so far. (sb, Hb, P, B); Hb 0: no breaker here.
// 2026-12-26, measured on the owner's reference (Fluid Flux 2.0 Coastline, 0:04-0:45): 25 to 40 cm high at the break, 8 to 10 m apart, running at
// 2.5 to 3 m/s. The phase is the time a wave takes from D to the shore over a plain beach (c^2 = g (0.035 D + 0.1)): the same speed on every sand.
float HW_ShoreC2(float D) { return 0.343 * max(D, 0.0) + 0.98; }
// (past the waterline the sheet swings up and back nearly as one: at a wave's own pace strips of water marched up the sand by themselves)
float HW_ShorePhase(float D, float2 q)
{
    return HW_SHORE_W * (5.8309 * (sqrt(HW_ShoreC2(D)) - 0.98995) + 0.16 * max(D, -14.0) * (D < 0 ? 1.0 : 0.0)) + 1.5 * (HW_Noise(q * 0.045 + 3.1) - 0.5) + 0.5 * (HW_Noise(q * 0.13 + 1.7) - 0.5);
}
float4 HW_BreakerState(float D, float Fs, float d, float sl, float ph, float Hs, float2 q, float cyc, float cellM)
{
    float F = Fs + ph, turn = floor(F / 6.2831853 + 0.5), f = F - 6.2831853 * turn;
    float sb = f * sqrt(HW_ShoreC2(D)) / HW_SHORE_W;
    // THE BREAK OPENS IN ONE PLACE AND SPREADS. Each wave (its own count, so no two alike) has its own field of weak spots along the crest;
    // where that is strongest it breaks first, in deeper water, and the break runs outward from there until the pieces meet as one line.
    float n = fmod(cyc + turn + 4096.0, 4096.0);
    float2 seed = float2(frac(n * 0.61803), frac(n * 0.75488)) * 61.0;
    float weak = smoothstep(0.18, 0.82, 0.75 * HW_Noise(q * 0.075 + seed) + 0.25 * HW_Noise(q * 0.21 - seed));
    // waves come in sets: about one in three is small and slips by without breaking (the owner: too many of them)
    float strong = lerp(0.42, 1.0, smoothstep(0.18, 0.55, frac(n * 0.38197 + 0.3 * HW_Noise(q * 0.02 + 7.7))));
    float H0 = lerp(0.24, 1.05, saturate((Hs - 0.5) / 3.5)) * lerp(0.80, 1.15, weak) * strong;
    float dn = d / H0, db = dn - 0.95 * (weak - 0.5);
    float Hb = H0 * smoothstep(6.0, 2.3, dn) * smoothstep(0.10, 0.40, d);
    Hb *= 1.0 - smoothstep(2.1, 2.8, abs(f));                          // none half way to the next wave: sb changes sign there, and a triangle across it would pass through 0
    Hb = min(Hb, 0.85 * d) * (1.0 - smoothstep(0.55, 1.4, cellM)) * (1.0 - smoothstep(0.35, 0.6, sl));
    float P = smoothstep(2.35, 1.75, db);
    return float4(sb, max(Hb, 0.0), P, smoothstep(1.65, 0.95, db));
}
// How far a crest may throw its lip here. The lip is a quarter of the wave's height: with fewer than three cells across it the fold was one
// upright wall. Past that distance the wave steepens and spills instead (as the reference's knee-high ones do).
float HW_FoldShare(float Hb, float cellM) { return 1.0 - smoothstep(0.10, 0.26, cellM / max(Hb, 0.05)); }
uint2 HW_StripIJ(uint vid, uint cols)
{
    uint row = 2 * (cols + 1), per = row + HW_STRIP_EXTRA;
    uint band = vid / per, k = vid % per;
    if (k < row) return uint2(k >> 1, band + (k & 1));
    return k == row ? uint2(cols, band + 1) : uint2(0, band + 1);
}

VsOut __vertex_shader(uint vid : SV_VertexID, uint iid : SV_InstanceID)
{
    VsOut o = (VsOut)0;
    uint quad = vid / 6, corner = vid % 6;
    // two triangles a quad: (0,0) (1,1) (1,0) / (0,0) (0,1) (1,1)
    uint2 off = corner == 0 || corner == 3 ? uint2(0, 0) : corner == 1 || corner == 5 ? uint2(1, 1) : corner == 2 ? uint2(1, 0) : uint2(0, 1);
    float3 c = HW_PlanetRel.xyz;
    float level = HW_PlanetRel.w;
    float3 p = 0;
    float cellM = 0;
    float4 bd0 = HW_Bd0, bd1 = HW_Bd1, bd2 = float4(0, 0, 0, HW_Bd2.x);
    float bodyId = HW_Bd2.z;
    float flatWaves = 0;
    float stepAside = 0;
    if (HW_Draw.x < 0.5)
    {
        // the sea: a screen grid; each ray from the camera (the origin) to an unprojected point at depth 0.5
        uint cols = (uint)HW_Draw.y, rows = (uint)HW_Draw.z;
        uint2 ij = uint2(quad % cols, quad / cols) + off;
        // 2026-10-23: the grid reaches 20 % past every screen edge -- a crest raised near the camera lifts the bottom row's
        // vertices up the screen, and the grid must still cover the bottom (the storm sea's 5 m waves showed the seabed there)
        float2 ndc = (float2(ij.x / (float)cols, ij.y / (float)rows) * 2 - 1) * HW_GRID_MARGIN;
        float4 q = mul(float4(ndc, 0.5, 1), frame_.Environment.inv_view_proj_matrix);
        float3 d = normalize(q.xyz / q.w);
        float t = HW_SphereHit(0, d, c, level);
        if (t > 0) p = d * t;
        else
        {
            // a ray past the sea: the horizon in its direction, so the grid ends at the horizon with no gap or spike
            float D = length(c);
            float3 up0 = -c / D;
            float3 side = d - dot(d, up0) * up0;
            side = dot(side, side) > 1e-12 ? normalize(side) : (abs(up0.y) < 0.9 ? normalize(cross(up0, float3(0, 1, 0))) : normalize(cross(up0, float3(1, 0, 0))));
            float ct = min(level / D, 1.0), st = sqrt(saturate(1 - ct * ct));
            p = c + level * (up0 * ct + side * st);
        }
        cellM = length(p) * HW_Bd2.y;                 // range x the grid's angle per cell
        bd2.xyz = 0;                                    // AngleCode below
    }
    else if (HW_Draw.x > 3.5)
    {
        // 2026-10-23 (rev. b) THE SPINDRIFT, TORN FROM THE CRESTS (Beaufort 8: 'edges of crests begin to break into spindrift'; 12: 'the
        // air is filled with foam and spray'). Owner: 'It doesn't look right with mist just standing in the air.' So no standing
        // sheets: drops. A lattice of emitters travels downwind with the dominant waves (HW_Draw: y its side in emitters, z their
        // spacing m, w the waves' phase speed m/s); each emitter lets go a drop every HW_SPRAY_LIFE / HW_SPRAY_P seconds, and a
        // drop exists only if, AT THE MOMENT IT LEFT, its emitter stood on a crest tip (the trochoidal motion's Jacobian low,
        // HW_WindWaves at that past moment) where a whitecap was active (HW_StormScores, the water's own score). From there it
        // flies: thrown up, pulled downwind to the wind's speed, pulled down by gravity, spreading, fading. When the crest passes
        // the emitter goes quiet and its drops already in the air fly on and fall.
        HW_StormIn = HW_Storm;
        if (HW_FftT.x > 0.5) return HW_SprayFft(vid, c, level);
        uint n = (uint)HW_Draw.y;
        float S = HW_Draw.z, cp = HW_Draw.w, t = frame_.frameTime, U = HW_Storm.x;
        uint inst = vid / 6, cand, part;
        int2 ij; float st; bool skip; HW_SprayRing(inst, n, cand, part, ij, st, skip);   // 2026-11-08 the rings (HW_SprayRing)
        float3 foot = normalize(-c);
        // the wind (as the water's pixel shader reads it: the phase frame and the wind code)
        float3 pUp = HW_UnpackUp(HW_Bd2.x);
        float3 T1, T2; HW_Frame(pUp, T1, T2);
        float wa = (-HW_Bd1.w - 1) * 6.2831853;
        float3 windS = T1 * cos(wa) + T2 * sin(wa);
        float3 sideS = cross(pUp, windS);
        float3 camW = HW_W4PhaseAnchor.w > 0.5 ? HW_W4PhaseAnchor.xyz : frame_.Environment.world_offset.xyz;   // the camera's world position (anchored when the host packed it)
        float2 camP = float2(dot(camW, windS), dot(camW, sideS));
        S *= st;
        float2 base = floor((camP - float2(cp * t, 0)) / S);
        int2 cij = int2(base) + ij;
        float2 jit = float2(HW_Hash(cij), HW_Hash(cij + int2(57, 113)));
        int2 pk = cij * 31 + int2(part * 7 + 3, part * 13 + 5);
        float r0 = HW_Hash(pk), r1 = HW_Hash(pk + int2(11, 2)), r2 = HW_Hash(pk + int2(4, 19)), r3 = HW_Hash(pk + int2(23, 8));
        // its age, and the moment it left the crest
        float tau = frac(t / HW_SPRAY_LIFE + r0) * HW_SPRAY_LIFE;
        float te = t - tau;
        // where the emitter stood then (world-anchored in the frame that travels with the waves), spread along the crest
        float2 pe = (float2(cij) + jit) * S + float2(cp * te, (r1 - 0.5) * S);
        float3 footW = c + foot * level;                                  // camera-relative
        float3 plane = footW + windS * (pe.x - camP.x) + sideS * (pe.y - camP.y) - (windS * dot(footW, windS) + sideS * dot(footW, sideS));
        float3 dirE = normalize(plane - c);
        // cheap outs first (most emitters): a quiet one (30 %, CHOSEN), or one well behind the eye (its drops fly under 45 m)
        if (skip || HW_Hash(cij + int2(9, 4)) >= 0.7 || mul(float4(plane, 1), frame_.Environment.view_projection_matrix).w < -45)
        {
            o = (VsOut)0;
            o.position = float4(0, 0, -1, 1);                             // a degenerate quad, outside the view
            o.hw_bd0 = float4(0, -1, 0, 0);                               // (-1: skipped, for GpuCheck)
            o.hw_body = float4(-3, level, 0, 0);
            o.hw_shore = 0;
            return o;
        }
        float2 rT = HW_TilePlane(dirE) - HW_Cam.xy;
        float2 D; float3 J;
        float hE = 0, gxE, gyE; D = 0; J = float3(1, 0, 1);
        if (HW_Cam.w > 0.5) { hE = HW_WavesAt(rT.x, rT.y, -tau, 2.0, HW_Cam.z, 0, 0, gxE, gyE); HW_WindWaves(rT.x, rT.y, -tau, 2.0, D, J); }
        float detJ = J.x * J.z - J.y * J.y;
        float sA = HW_StormScores(pe, hE, te).x;
        // CHOSEN: a crest tip is where the motion squeezes the surface to under 0.75 of its area (fully at 0.45); the storm's
        // steepest 5 % (WaveSet.ChoppyFor)
        float tip = 1 - smoothstep(0.45, 0.75, detJ);
        float on = smoothstep(HW_Storm.z, HW_Storm.z + 0.06, sA) * tip * smoothstep(17.2, 24.5, U);
        // the crest tip it left, as the water drew it then (its wind waves and its trochoidal motion)
        float3 dW = HW_E1.xyz * D.x + HW_E2.xyz * D.y;
        float3 E = c + dirE * (level + hE) + dW - dot(dW, dirE) * dirE;
        // the flight (CHOSEN, a spindrift drop of about 0.2 mm): it leaves at half the waves' phase speed (the crest's water,
        // Duncan 1981's breaking crest moves near it) and is dragged to the wind's speed with a response time of 0.4 s; it is
        // thrown up at 1-3 m/s at Beaufort 8 to 3.5-10.5 at hurricane force (up to 0.5 m and 5.6 m above the crest) and falls
        // under gravity; a little spread across the wind
        float kS = saturate((U - 17.2) / 15.5);
        const float Td = 0.4, g = 9.81;
        float u0 = 0.5 * cp, ex = exp(-tau / Td);
        float xAlong = U * tau + (u0 - U) * Td * (1 - ex);
        float vAlong = U + (u0 - U) * ex;
        float v0 = lerp(2.0, 7.0, kS) * (0.5 + r2);
        float zUp = v0 * tau - 0.5 * g * tau * tau, vUp = v0 - g * tau;
        float vSide = (r3 - 0.5) * 3.0;
        float3 q0 = E + windS * xAlong + dirE * zUp + sideS * (vSide * tau);
        float3 vel = windS * vAlong + dirE * vUp + sideS * vSide;
        // its size: a puff of drops that spreads as it flies (CHOSEN 0.25 m at Beaufort 8 to 0.6 m at hurricane force, 3.5 times
        // that by the end of its flight)
        float life01 = tau / HW_SPRAY_LIFE;
        float rad = lerp(0.25, 0.6, kS) * (0.7 + 0.6 * r1) * (1 + 2.5 * life01) * st;   // the ring's puffs: st times as wide
        // drawn as a quad facing the camera along the last 0.1 s of its path: a streak (CHOSEN: spindrift is seen as streaks
        // blown off the crest, not as drops)
        float3 toCam = normalize(-q0);
        float3 vs = vel - dot(vel, toCam) * toCam;
        float vl = length(vs);
        float3 ax = vl > 1e-3 ? vs / vl : normalize(cross(toCam, dirE));
        float3 ay = normalize(cross(toCam, ax));
        float lenA = rad + 0.5 * vl * 0.1;
        uint k = vid % 6;
        float2 uv = k == 0 || k == 3 ? float2(0, 0) : k == 1 || k == 5 ? float2(1, 1) : k == 2 ? float2(1, 0) : float2(0, 1);
        float3 q = q0 - ax * (lenA - rad) + ax * ((uv.x - 0.5) * 2 * lenA) + ay * ((uv.y - 0.5) * 2 * rad);   // its head at the drop
        // gone: none here, or not yet thrown, or the far side of the planet
        float alpha = on * smoothstep(0.0, 0.06, tau) * (1 - life01 * life01);
        if (alpha <= 0.002 || dot(q0 - c, q0) > 0) q = q0;              // a degenerate quad
        o.position = mul(float4(q, 1), frame_.Environment.view_projection_matrix);
        o.texcoord = uv;
        o.index = 0;
        o.wposition = q;
#ifdef LIT_PARTICLE
        float3 Vs = normalize(-q);
        o.light = CalculateShadowFast(q) + AmbientDiffuse(Vs, -1.0f) * frame_.Light.ambientDiffuseFactor;
#endif
        o.hw_bd0 = float4(alpha, r3, lenA, rad);
        o.hw_bd1 = float4(windS, t);
        o.hw_bd2 = float4(dirE, life01);
        o.hw_body = float4(-3, level, 0, 0);
        o.hw_shore = 0;
        return o;
    }
    else if (HW_Draw.x > 2.5)
    {
        // 2026-10-23 THE NEAR DISC: rings round the camera's foot out to HW_Draw.w (y rings, z sectors), the same body and waves.
        // The screen grid cannot cover the water under a low camera when the waves are high: a crest near the camera lifts the
        // grid's bottom row up the screen and the seabed showed beneath it (the storm sea's 5 m waves, an eye 8 m up). The disc
        // covers everything within its radius whatever the view; the grid leaves that to it (__pixel_shader).
        // 2026-10-23 THE GRAVITY GRID (owner: 'we need to tie the water to gravity instead of the camera view to avoid this stepping'):
        // the disc is now ALL the water of a body, out to the true horizon -- rings round the camera's foot (the axis of gravity
        // through the eye), sectors at fixed angles round it. Nothing in it depends on where the camera looks: the screen grid's
        // horizon stepped and its cells swam with the view. Only a window of sectors is drawn (HW_Pass.z the first, HW_Pass.w all
        // of them; HW_Draw.z those drawn: GpuData.DiscWindow, from the view, with a margin) -- the sectors themselves never move.
        uint rings = (uint)HW_Draw.y, drawnS = (uint)HW_Draw.z;
        uint sectors = HW_Pass.w > 0.5 ? (uint)HW_Pass.w : drawnS;
        uint2 ij = HW_StripIJ(vid, drawnS);                       // x sector (in the window), y ring (a strip)
        float rNear = HW_Draw.w * HW_DISC_OVER;                   // the outermost ring
        float r = ij.y == 0 ? 0 : HW_DISC_R0 * pow(rNear / HW_DISC_R0, (ij.y - 1) / (float)(rings - 1));
        bool fineRings = sectors == HW_FINE_SECTORS;
        float2 fr = fineRings && ij.y > 0 ? HW_FineRing(ij.y - 1.0) : 0;
        if (fineRings) r = fr.x;
        float a = ((uint)HW_Pass.z + ij.x) % sectors / (float)sectors * 6.2831853;
        float3 foot = normalize(-c);
        float3 f1, f2; HW_Frame(foot, f1, f2);
        float th = r / level;
        float3 dirD = normalize(foot * cos(th) + (f1 * cos(a) + f2 * sin(a)) * sin(th));
        // the cell: the ring spacing or the arc between sectors there, whichever is longer
        float ratio = pow(rNear / HW_DISC_R0, 1.0 / max(1.0, rings - 1.0));
        if (fineRings) ratio = 1.0 + max(fr.y, 0.0129);
        cellM = max(max(r, HW_DISC_R0) * (ratio - 1), max(r, HW_DISC_R0) * 6.2831853 / sectors);
        // lifted by its cell's sag (cell^2 / 8 R): the flat triangles then lie on or above the sphere, never under it, so the pixel's
        // own sphere point (__pixel_shader) is never nearer than the triangle -- what SV_DepthLessEqual needs to keep early depth
        // rejection (the first in-game run had none: any SV_Depth turns it off)
        p = c + dirD * (level + cellM * cellM / (8 * level));
    }
    else if (HW_Draw.x > 1.5)
    {
        // a river's segment: two triangles a0 a1 b1 / a0 b1 b0, as Hydro's far layer drew it (FarWaterLayer)
        HW_River Rv = HW_Rivers[(uint)HW_Draw.w + iid];
        float3 a0 = Rv.a.xyz - Rv.sa.xyz * Rv.a.w, a1 = Rv.a.xyz + Rv.sa.xyz * Rv.a.w;
        float3 b0 = Rv.b.xyz - Rv.sb.xyz * Rv.b.w, b1 = Rv.b.xyz + Rv.sb.xyz * Rv.b.w;
        uint k = vid % 6;
        float3 q = k == 0 || k == 3 ? a0 : k == 1 ? a1 : k == 2 || k == 4 ? b1 : b0;
        float3 upR = Rv.up.xyz;
        o.position = mul(float4((c + q) * (1 - HW_DEPTH_BIAS), 1), frame_.Environment.view_projection_matrix);
        o.texcoord = 0;                                 // flat: no slope (Hydro's far cells)
        o.index = 0;
        o.wposition = c + q;
#ifdef LIT_PARTICLE
        float3 Vr = normalize(get_camera_position() - o.wposition);
        o.light = CalculateShadowFast(o.wposition) + AmbientDiffuse(Vr, -1.0f) * frame_.Light.ambientDiffuseFactor;
#endif
        o.hw_bd0 = Rv.bd0;
        o.hw_bd1 = Rv.bd1;
        o.hw_bd2 = float4(upR * (1 + max(1e-5, Rv.sb.w / 1000.0)), Rv.up.w);    // Look.CellCode(up, the segment's length), the phase
        o.hw_body = float4(-2, length(Rv.a.xyz), 0, 0);
        o.hw_shore = 0;
        return o;
    }
    else
    {
        // a lake: a lat/long patch over its outline, at its level
        HW_Patch P = HW_Patches[(uint)HW_Draw.w + iid];
        uint n = (uint)HW_Draw.y;
        uint2 ij = HW_StripIJ(vid, n);                            // a strip (HW_StripIJ)
        float lon = lerp(P.box.x, P.box.z, ij.x / (float)n);
        float lat = lerp(P.box.y, P.box.w, ij.y / (float)n);
        float cl = cos(lat);
        float3 dir = float3(cl * sin(lon), sin(lat), -cl * cos(lon));
        level = P.lvl.x;
        cellM = P.lvl.z;
        p = c + dir * (level + cellM * cellM / (8 * level));   // lifted by its cell's sag, as the gravity grid (SV_DepthLessEqual)
        bodyId = P.lvl.y;
        flatWaves = fmod(P.lvl.w, 2);                   // bit 1: no waves of its own
        stepAside = P.lvl.w >= 2 ? 1 : 0;               // bit 2: Hydro's simulated region draws this lake's water there
        bd0 = P.bd0; bd1 = P.bd1; bd2 = float4(0, 0, 0, P.bd2.x);
    }
    float3 dirW = normalize(p - c);
    float3 up = dirW;
    // the body's waves (WaveSet.Height), in its tile's plane; the bed depth and the ice of its tile where the point is on it
        float h = 0, gxP = 0, gyP = 0; float2 chop = 0; float4 restV = 0; float fftA = 1;
        float cliffW = 0, knownBed = 0, surgeCue = 0, waterDepth = 0, shoreRb = 0;
        if (HW_Cam.w > 0.5 && flatWaves < 0.5)
        {
            float2 q = HW_TilePlane(dirW);
            float2 rel = q - HW_Cam.xy;
            waterDepth = HW_Cam.z; float depthX = 0, depthY = 0, ice = 0, shoreD = -1, smG = -1;
            if (HW_InTile(q))
            {
            float gdx, gdy;
            float ground = HW_TileGroundAt(q, gdx, gdy, ice);
            // 2026-12-13 THE FINE SHORE (HW_FineGroundAt): in a band cell the bed and its slope are the 2 m samples', bilinear -- not the 32 m
            // cells' (the stair of the cliff weight on mountain voxels). Elsewhere, and with no atlas, the coarse tile as before.
            float lvRel = level - HW_Up.w;
            float coarseRel = ground - lvRel;
            float gFine; float2 gradFine; float vMinC, vMaxC;
            bool fineV = HW_FineGroundAtEx(q, coarseRel, gFine, gradFine, vMinC, vMaxC);
            float cliffMaskV = fineV ? smoothstep(0.8, 1.8, length(gradFine)) : 0.0;
            float gFineEff = vMinC < 0.0 ? lerp(gFine, min(gFine, min(vMinC, -0.5)), cliffMaskV) : gFine;
            if (fineV) { ground = gFineEff + lvRel; gdx = gradFine.x; gdy = gradFine.y; }
            shoreRb = ground - lvRel;
            float bedSlope = length(float2(gdx, gdy));
            cliffW = smoothstep(0.8, 1.2, bedSlope);
            float bed = max(0, (level - HW_Up.w) - ground);
            waterDepth = bed; depthX = bed > 0 ? -gdx : 0; depthY = bed > 0 ? -gdy : 0;
            bd0.w = bed;                                    // the depth to the bed (the emitter's Color.a)
            shoreD = bed;                                   // 2026-10-25 the Fourier sea's shore reads the bed only where the tile knows it
            if (fineV) shoreD = HW_FineShoreD(q, coarseRel, bed);   // the continuous, isotropic shore calm
            smG = shoreRb;
            [branch] if (HW_RegOwn.w > 0.5 && cellM < 1.5 && shoreRb > -7.5 && shoreRb < 2.0) smG = HW_ShoreSmooth(q, coarseRel, shoreRb);
            // outside the fine blocks the calm is the bed itself: continuous and isotropic (the 4 / 8 / 12 m cardinal wet-bit clamps made a stair)
        }
        h = HW_Waves(rel.x, rel.y, cellM, waterDepth, depthX, depthY, gxP, gyP);
        // 2026-11-09 the river's jet calms the body's waves where it leads (HW_RiverShare): the sea meets the river at the river's calm
        float calm = 1 - HW_RiverShare(dirW, level);
        h *= calm; gxP *= calm; gyP *= calm;
        // 2026-11-08 THE NEAR-SHORE WATER (GpuSurf): in its window the swells and the Fourier sea's long cascade are the model's surface
        // (they came in through its edge: GpuSurf.FillSource), so they give way to it there by its weight wN
        float wN, brkN; float4 surfV = HW_NhAt(q, wN, brkN);
        h *= 1 - wN; gxP *= 1 - wN; gyP *= 1 - wN;
        // 2026-10-23 the peaked crests: the vertex moves with its water (HW_WindWaves; the Fourier sea's HW_FftAt), and the slope is
        // the moved surface's (WaterLake.Surface: grad h = J^-1 grad H, J symmetric)
        float3 Jc;
        if (HW_FftT.x > 0.5)
        {
            // The pixel reads this from hw_rest.w. It is the waterline, not the whole shelf (HW_FftShelf).
            fftA = HW_FftShelf(shoreD) * calm;
            float3 fw = HW_FftWeights(cellM) * fftA; fw.x *= 1 - wN;
            float fftScale = HW_MouthN.y > 0.0 ? HW_MouthN.y : 1.0;
            float2 fs; float fftH = HW_FftAt(rel, fw, chop, fs, Jc);
            h += fftH * fftScale; chop *= fftScale; gxP += fs.x * fftScale; gyP += fs.y * fftScale;
            Jc = float3(1, 0, 1) + (Jc - float3(1, 0, 1)) * fftScale;
        }
        else HW_WindWaves(rel.x, rel.y, 0, cellM, chop, Jc);
        restV = float4(rel, cellM, 1 - fftA);           // w: how much the shore calms the Fourier sea (0: none -- the default)
        float det = max(0.05, Jc.x * Jc.z - Jc.y * Jc.y);
        float ex = (Jc.z * gxP - Jc.y * gyP) / det, ey = (-Jc.y * gxP + Jc.x * gyP) / det;
        gxP = ex; gyP = ey;
        // Wave 4E: incident surge before the 0.78 * shoreD shallow cap (visual-only interpolator; p/chop/cap unchanged).
        surgeCue = saturate(max(h, 0.0) / 1.4);
        knownBed = HW_InTile(q) && shoreD >= 0.0 ? 1.0 : 0.0;
        // The crest's height stays under the water it stands in, so it does not cut the beach. The bore is added on the next line.
        // The slope is not scaled. Scaling it with the height turned the shelf into a flat mirror: the pale sheet, and the hard edge at the shore window.
        // Past the tile the depth is unknown and this does not run.
        if (shoreD >= 0)
        {
            float capH = 0.78 * shoreD;
            float mag = max(abs(h), 1e-3);
            float keep = saturate(capH / mag);
            keep = keep * keep * (3.0 - 2.0 * keep);
            h *= keep;
            chop *= keep;
            // Track 1 (Fluid Flux 2.0, Polish #1): visual-only shoaling crest + swash run-up onto beach sand; +ph propagates crests shoreward.
            // 2026-12-26: the wave itself is now HW_BreakerAt's -- it steepens, throws its lip over, falls into itself and runs in as a bore.
            o.hw_sm = float2(0.0, -1.0);
            [branch] if (HW_RegOwn.w > 0.5 && -smG < 10.0)
            {
                float ph = HW_RegOwn.w - 1.0;
                float cyc = floor((HW_SHORE_W * HW_Bd2.w - ph) / 6.2831853 + 0.5);
                float gl = length(float2(depthX, depthY)), dSm = max(-smG, 0.0);
                float4 sfV = HW_ShoreFieldAt(q);                                   // (a tile with no shore has no map and no shore waves)
                bool map = sfV.w > 0.5;
                [branch] if (map)
                {
                    float2 inl = dot(sfV.yz, sfV.yz) > 1e-4 ? normalize(sfV.yz) : float2(0, 0);
                    float D = sfV.w - 64.0, Fs = HW_ShorePhase(D, q);
                    o.hw_sm = float2(Fs, 1.0);
                    [branch] if (cellM < 1.45 && dSm < 8.5)
                    {
                        o.hw_brk = HW_BreakerState(D, Fs, dSm, gl, ph, HW_FftShore.x, q, cyc, cellM);
                        [branch] if (o.hw_brk.y > 0.02)
                        {
                            float4 bk = o.hw_brk; float e = 0.06 * bk.y; bk.z *= HW_FoldShare(bk.y, cellM);
                            float in0 = smoothstep(0.02, 0.10, bk.y), calmB = lerp(1.0, 0.55, in0);
                            float2 b0 = HW_BreakerAt(bk.x, bk.y, bk.z, bk.w), bIn = HW_BreakerAt(bk.x - e, bk.y, bk.z, bk.w), bOut = HW_BreakerAt(bk.x + e, bk.y, bk.z, bk.w);
                            h = h * calmB + b0.y; chop = chop * calmB + inl * b0.x;
                            // the folded sheet's own normal, in the plane of its travel; a face past the vertical is held just short of it (a slope cannot say more)
                            float2 nB = normalize(float2(bOut.y - bIn.y, 2.0 * e + bIn.x - bOut.x));
                            float sB = -nB.x / max(nB.y, 0.30);
                            gxP = gxP * calmB + inl.x * sB; gyP = gyP * calmB + inl.y * sB;
                        }
                    }
                    // the thin sheet that runs up the sand
                    [branch] if (cellM < 2.05 && dSm < 0.95)
                    {
                        float f = Fs + ph, fSkew = f + 0.42 * sin(f) - 0.34 * (1.0 - cos(f)), u = 0.5 + 0.5 * cos(fSkew);
                        float A = (lerp(0.06, 0.16, saturate(HW_FftShore.x / 1.5)) + 0.24 * smoothstep(1.5, 4.5, HW_FftShore.x)) * (1.0 - smoothstep(0.6, 2.0, cellM)) * (1.0 - cliffW) * (1.0 - smoothstep(0.25, 0.9, dSm));
                        float land = 1.0 - smoothstep(0.0, 0.46, max(shoreRb, 0.0));
                        h += A * u * u * land;
                        float dh = A * land * u * sin(fSkew) * (1.0 + 0.42 * cos(f) - 0.34 * sin(f)) * HW_SHORE_W * (D < 0 ? 0.16 : 1.0 / sqrt(HW_ShoreC2(D)));   // the phase falls toward the land
                        gxP += dh * inl.x; gyP += dh * inl.y;
                    }
                }
            }
        }
        h += wN * surfV.x * calm; gxP += wN * surfV.y * calm; gyP += wN * surfV.z * calm;   // the model's surface is the water's own (no Lagrangian move); 2026-11-09 calmed by the river's jet as the rest
        // 2026-10-24 the interaction field (GpuWake): its height, from the windows this vertex's cell can carry (the slope is the
        // pixel's: __pixel_shader)
        float wdx; float4 wkv = HW_WakeAtCellDx(q, cellM, wdx);
        float wakeOpen = min(HW_WakeOpen(q), HW_WakeOpen(q + chop));
        h += wkv.x * wakeOpen;
        chop += HW_WakeChop(wkv, wdx) * wakeOpen;                  // 2026-10-25 and its water moves toward the crests (GpuWake.HW_WakeChop)
        // a cover of ice damps the water under it (WaterLake.IceCalm 0.05 m)
        // 2026-11-13 the tile is 16 km and it follows the player. Ice is known only inside it, so the damping
        // stopped on a straight edge: a hard square up close, a sawtooth where the far rings are hundreds of
        // metres across. It fades across the outer 2 km, which is wider than those rings, and the outside
        // (no ice sample) is already full waves. The beach cap above is not touched.
        if (ice > 0)
        {
            float e = HW_E2.w * HW_E1.w;
            float edge = min(min(q.x, e - q.x), min(q.y, e - q.y));
            ice *= saturate(edge / 2000.0);
        }
        float open = 1 - ice / 0.05;
        if (open < 1) { open = max(open, 0); h *= open; gxP *= open; gyP *= open; chop *= open; }
    }
    p += up * h;
    float3 chopW = HW_E1.xyz * chop.x + HW_E2.xyz * chop.y;
    p += chopW - dot(chopW, up) * up;
    // the slope about up in HW_Frame(up) (Look.Slope of the surface normal up - E1 gx - E2 gy)
    float3 t1, t2; HW_Frame(up, t1, t2);
    float3 gW = HW_E1.xyz * gxP + HW_E2.xyz * gyP;
    gW -= dot(gW, up) * up;
    o.texcoord = float2(dot(gW, t1), dot(gW, t2));
    // Distant clipmap teeth are bridged over deep water; lake banks remain at their true depth.
    float3 drawP = p;
    float eyeD = length(get_camera_position() - p);
    float lakeCover = (bodyId >= 0.5 && eyeD > 250 && knownBed > 0.5)
        ? lerp(2.0, 10.0, saturate((eyeD - 250.0) / 1750.0)) * smoothstep(2.0, 6.0, waterDepth) : 0;
    float cover = bodyId < 0.5 ? (eyeD > 250 ? lerp(8.0, 40.0, saturate((eyeD - 250.0) / 1750.0)) : 0) : lakeCover;
    if (cover > 0) drawP += (get_camera_position() - p) * (min(cover, eyeD * 0.25) / max(eyeD, 1));
    o.position = mul(float4(drawP * (1 - HW_DEPTH_BIAS), 1), frame_.Environment.view_projection_matrix);
    o.index = 0;
    o.wposition = p;
#ifdef LIT_PARTICLE
    float3 V = normalize(get_camera_position() - p);
    o.light = CalculateShadowFast(p) + AmbientDiffuse(V, -1.0f) * frame_.Light.ambientDiffuseFactor;
#endif
    // the billboard's data: the cell (Emitter.CellNormal: metres for a patch, the angle per cell for the screen grid),
    // the still-water plane under this vertex (Look.StillPlane, camera-relative), the rest per body
    if (HW_Draw.x < 0.5) bd2.xyz = up * (1 - clamp(HW_Bd2.y, 1e-5, 0.5));
    else if (HW_Draw.x > 2.5) bd2.xyz = up * (1 + max(1e-5, cellM / 1000.0));
    else bd2.xyz = up * (1 + max(1e-5, cellM / 1000.0));
    bd0.y = dot(c + dirW * level, up);
    o.hw_bd0 = bd0;
    o.hw_bd1 = bd1;
    o.hw_bd2 = bd2;
    o.hw_body = float4(bodyId, level, stepAside, 0);
    o.hw_rest = restV;
    o.hw_shore = float4(cliffW, knownBed, surgeCue, 0);
    return o;
}

// Is this pixel water of this body? Its tile's wet cells (and their neighbours) on the tile, else the manifest's mask.
// Inside Hydro's simulated region (its gnomonic square round its up, Region.ToGrid)?
bool HW_InRegion(float3 d)
{
    if (HW_RegUp.w <= 0) return false;
    float cosA = dot(d, HW_RegUp.xyz);
    if (cosA < 0.5) return false;
    float3 p = d * (HW_RegUp.w / cosA);
    float half = HW_RegE1.w * 0.5;
    float x = dot(p, HW_RegE1.xyz), y = dot(p, HW_RegE2.xyz);
    return abs(x) < half && abs(y) < half;
}

// 2026-10-26 STAGE B PART 2: is direction d over a block of Hydro's region that Hydro owns by depth (the shallows)? The block of
// Region.ToGrid's column: (x + half) / its side, x the gnomonic point at R0 along E1 (HW_InRegion's plane)
bool HW_OwnedAt(float3 d)
{
    if (HW_RegOwn.z < 0.5 || HW_RegUp.w <= 0) return false;
    float cosA = dot(d, HW_RegUp.xyz);
    if (cosA < 0.5) return false;
    float3 p = d * (HW_RegUp.w / cosA);
    float half = HW_RegE1.w * 0.5;
    float x = dot(p, HW_RegE1.xyz) + half, y = dot(p, HW_RegE2.xyz) + half;
    if (x < 0 || y < 0 || x >= HW_RegE1.w || y >= HW_RegE1.w) return false;
    int nb = (int)(HW_RegOwn.y + 0.5);
    int bx = min((int)floor(x / HW_RegOwn.x), nb - 1), by = min((int)floor(y / HW_RegOwn.x), nb - 1);
    return HW_HydroOwn.Load(int3(bx, by, 0)) > 0.5;
}

bool HW_GpuWet(VsOut v, float coastCov, float coastW, float shoreCov)
{
    HW_WetCover = 1.0;
    float3 d = normalize(v.wposition - HW_PlanetRel.xyz);
    float id = v.hw_body.x;
    if (id < -1.5) return true;                       // a river's ribbon is its own outline
    if (HW_OwnedAt(d)) return false;                  // 2026-10-26 Hydro's shallows: Hydro draws them (its surf, Water's sea laid on past 3 m)
    // Hydro's simulated water is drawn there: its lakes that are in (the patch's flag), its ocean when it is in
    if ((v.hw_body.z > 0.5 || (abs(id) < 0.5 && HW_RegE2.w > 0.5)) && HW_InRegion(d)) return false;
        if (HW_E2.w > 0 && abs(id - HW_Bd2.z) < 0.5)
        {
            float2 q = HW_TilePlane(d);
            // A lake's disc stops at its tile. Past that tile the coarse mask is the sheet on the slope.
            // The sea keeps the ocean mask out there, or the horizon ends in a stair.
            if (id > 0.5 && !HW_InTile(q)) return false;
            if (HW_InTile(q))
            {
                int n = (int)HW_E2.w;
                float fx = q.x / HW_E1.w, fy = q.y / HW_E1.w;
                int cx = (int)floor(fx), cy = (int)floor(fy);
                if (cx < 0 || cy < 0 || cx >= n || cy >= n) return false;
                uint2 m = HW_TileWet.Load(int3(cx, cy, 0));
                bool bitW = false;
                if ((m.x | m.y) != 0u)
                {
                    uint sx = min(7u, (uint)max(0, (int)floor((fx - cx) * 8.0)));
                    uint sy = min(7u, (uint)max(0, (int)floor((fy - cy) * 8.0)));
                    uint bit = (sy << 3) | sx;
                    uint word = bit < 32u ? m.x : m.y;
                    bitW = ((word >> (bit & 31u)) & 1u) != 0u;
                }
                if (!bitW && shoreCov >= 0.0) return false; // animated run-up never expands the dilated wet mask
                // 2026-12-13 the 4 m bit is only the dilated gate: in a band cell the coverage is the 2 m ground's (shoreCov), smooth over the
                // beach; across the tile's outer 500 m it hands over to the global coast field (coastW) so the tile's edge has no seam
                float tcov = shoreCov >= 0.0 ? shoreCov : (bitW ? 1.0 : 0.0);
                if (coastCov >= 0.0) tcov = lerp(tcov, coastCov, coastW);
                HW_WetCover = tcov;
                return tcov > 0.004;
            }
        }
    if (id < -0.5)
    {   // a tile with no manifest body: nothing past its tile -- but a saved /water ocean tile (id -1) goes on as the global coast field's sea
        if (id > -1.5 && coastCov >= 0.0 && HW_MouthN.z > 0.5) { HW_WetCover = coastCov; return coastCov > 0.004; }
        return false;
    }
    if (id < 0.5)
    {
        // 2026-12-13 past the tile the sea is the global coast field's (the ground over the drawn level, bilinear) while it is ready: dry land
        // (> +0.5 m) is never water. The 374 m nearest-sampled mask below only while the field is still being baked.
        if (coastCov >= 0.0) { HW_WetCover = coastCov; return coastCov > 0.004; }
        int2 ij = HW_Cell(d, HW_Mask.x, HW_Mask.y);
        return HW_OceanMask.Load(int3(ij, 0)) > 0.5;
    }
    int w = (int)HW_Mask.z, hgt = (int)HW_Mask.w;
    int2 ij = HW_Cell(d, HW_Mask.z, HW_Mask.w);
    uint want = (uint)(id + 0.5);
    // the lake's own texel only. A neighbour texel is the next 370 m of slope, and that is the sheet
    // beside the basin. The built tile cuts the same slope with the ground; this is the far patch.
    return ij.x >= 0 && ij.y >= 0 && ij.x < w && ij.y < hgt && HW_LakeIds.Load(int3(ij.x, ij.y, 0)) == want;
}

// Where the screen grid's flat triangles would sag under the sphere by more than a few centimetres (cells over ~150 m on a
// 60 km planet: sag = cell^2 / 8R), the pixel takes the sphere's own point on its ray instead (the waves there are already
// faded out by the cell size, WaveSet.Fade). Past the limb a pixel's ray misses the sphere: no water there.
// HW_DEPTH_BIAS: the water's depth is taken a little nearer the camera, in proportion to its range (5 cm at 1 km, 2 m at
// 40 km), so the coarse far levels of the terrain's mesh, whose flat triangles cut a few metres above the true ground, do
// not show through a shallow sea far away in stripes (seen in the render kit from orbit before it).
// (HW_SAG_CELL, HW_DEPTH_BIAS: defined by the vertex shader, which projects with the same bias)
// 2026-10-23 the spindrift's sheet: wind-torn spray, densest low by its crest and thinning up and downwind, streaming along the
// wind faster than the crest; white, lit by the sun (far brighter seen toward it: the drops scatter forward) and the sky; soft
// where it meets the water or anything behind it.
float4 HW_SprayPixel(VsOut v)
{
    // 2026-10-23 (rev. b) one drop's puff (the vertex shader's flight): round, smeared along its motion, ragged at the edge
    float alpha = v.hw_bd0.x, seed = v.hw_bd0.y, lenA = v.hw_bd0.z, rad = v.hw_bd0.w;
    float life01 = v.hw_bd2.w; float3 up = v.hw_bd2.xyz;
    float2 uv = v.texcoord * 2 - 1;
    // a capsule: the puff's radius round the segment it was smeared along
    float halfSeg = max(0, lenA - rad) / max(lenA, 1e-4);
    float2 d = float2(max(0, abs(uv.x) - halfSeg) * lenA / max(rad, 1e-4), uv.y);
    float r = length(d);
    float tail = saturate(0.5 + 0.5 * uv.x);                   // 0 at the tail's end, 1 at the drop (+x: its motion)
    r /= lerp(0.45, 1.0, tail);                                 // thinner toward the tail
    float n = (2 * HW_Noise(v.texcoord * 3.1 + seed * 41.0) + HW_Noise(v.texcoord * 6.7 - seed * 17.0)) / 3;
    // young: a dense core; old: a thin, ragged veil
    float edge = lerp(0.55, 0.25, life01) + 0.35 * (n - 0.5);
    float density = (1 - smoothstep(edge, 1.0, r)) * lerp(0.95, 0.3, life01) * lerp(0.35, 1.0, tail) * alpha;
    // torn into wisps along its motion, more as it spreads (drops, not smoke)
    float2 wq = float2(v.texcoord.x * 2.0, v.texcoord.y * 7.0) + seed * 23.0;
    float wisp = (2 * HW_Noise(wq) + HW_Noise(wq * 2.3 + 5.1)) / 3;
    density *= smoothstep(lerp(0.15, 0.45, life01), lerp(0.55, 0.75, life01), wisp);
    // 2026-11-11 the diffuse particles' spray look inside the puff (Diffuse.hlsl's streak; the Overlord: use the new particles): a young
    // puff is drops torn off a crest, so it shows a few thin threads along its motion with drops on them; as it ages it thins to the veil
    {
        float th = 0, ar = lenA / max(rad, 1e-4);
        [unroll] for (int kq = 0; kq < 3; kq++)
        {
            float off = (frac(sin(dot(float2(seed * 100, kq), float2(127.1, 311.7))) * 43758.5453) - 0.5) * 1.2;
            float wd = 0.08 + 0.12 * frac(sin(dot(float2(kq, seed * 100), float2(127.1, 311.7))) * 43758.5453);
            th = max(th, 1 - smoothstep(wd * 0.5, wd, abs(uv.y - off)));
        }
        float drops = step(0.82, HW_Noise(float2(uv.y * 6 + seed * 100, uv.x * 6 * ar)));
        float streak = saturate(max(th * (0.5 + 0.5 * HW_Noise(float2(seed * 100, uv.x * 3 * ar))), drops)) * (1 - smoothstep(0.8, 1.0, abs(uv.y))) * (1 - smoothstep(0.55, 1.0, abs(uv.x)));
        density = lerp(density, max(density * 0.5, streak * alpha * 0.8), 1 - life01);
    }
    // soft against the scene (the water is drawn without writing depth)
    float sceneLin = linearize_depth(Depth.Load(int3(v.position.xy, 0)).r, frame_.Environment.projection_matrix);
    float myLin = linearize_depth(v.position.z, frame_.Environment.projection_matrix);
    density *= saturate((myLin - sceneLin) / max(0.3, rad));
    float3 L = -frame_.Light.directionalLightVec, V = normalize(-v.wposition);
    float shadow = 1;
#ifdef LIT_PARTICLE
    shadow = saturate(dot(v.light - AmbientDiffuse(V, -1.0f) * frame_.Light.ambientDiffuseFactor, float3(1, 1, 1) / 3));
#endif
    // drops scatter forward (toward the eye when it looks into the sun)
    float forward = 0.35 + 1.6 * pow(saturate(dot(-V, L)), 4);
    float3 alb = float3(0.95, 0.97, 0.98);                      // a cloud of drops scatters nearly all the light it takes
    float3 lit = AmbientDiffuse(alb, up, -1) * frame_.Light.ambientDiffuseFactor + alb / 3.14159265 * forward * frame_.Light.directionalLightColor * frame_.Light.directionalLightDiffuseFactor * shadow;
    float a = saturate(density);
    return float4(lit * a, a);
}

// 2026-10-23 SV_DepthLessEqual (conservative depth): what the pixel writes is never nearer the camera than the triangle's own
// depth (reversed depth: never larger), so the hardware may reject a hidden pixel BEFORE running this shader. With a plain SV_Depth
// every water pixel was shaded, occluded or not. The vertex shader lifts the gravity grid by its cells' sag and projects with the
// same HW_DEPTH_BIAS, so the clamp at the end changes nothing it should not.
void __pixel_shader(VsOut vertex, out float4 accumTarget : SV_TARGET0, out float depthOut : SV_DepthLessEqual)
{
    accumTarget = 0;
    float rasterZ = vertex.position.z;
    if (HW_Draw.x > 3.5)
    {
        float4 sp = HW_SprayPixel(vertex);
        if (sp.a < 0.003 || HW_DrySurface(vertex.wposition)) discard;
        accumTarget = sp;
        depthOut = vertex.position.z;
        return;
    }
    bool keep = true;
    float3 physical = vertex.wposition; // the true surface, before the depth correction
    float3 p = physical;
    float discCell = (length(vertex.hw_bd2.xyz) - 1) * 1000;     // the gravity grid's cell (m, Look.CellCode)
    if ((HW_Draw.x < 0.5 && length(p) * HW_Bd2.y > HW_SAG_CELL) || (HW_Draw.x > 2.5 && HW_Draw.x < 3.5 && discCell > HW_SAG_CELL))
    {
        float2 ndc = float2(vertex.position.x / frame_.Screen.resolution.x * 2 - 1, 1 - vertex.position.y / frame_.Screen.resolution.y * 2);
        float4 q = mul(float4(ndc, 0.5, 1), frame_.Environment.inv_view_proj_matrix);
        float3 d = normalize(q.xyz / q.w);
        float t = HW_SphereHit(0, d, HW_PlanetRel.xyz, HW_PlanetRel.w);
        if (t > 0) p = d * t; else keep = false;
    }
    // 2026-12-13 (0.1.3) THE GLOBAL COAST FIELD and THE FINE SHORE at this pixel's own sphere point. The fwidth()s are taken here, outside any
    // branch (a quad's derivatives need every pixel); the fields are read with Load (no sampler, no gradient).
    float3 dCoast = normalize(p - HW_PlanetRel.xyz);
    bool coastOn = HW_MouthN.z > 0.5 && (abs(vertex.hw_body.x) < 0.5 || abs(vertex.hw_body.x + 1.0) < 0.5) && (HW_Draw.x < 0.5 || (HW_Draw.x > 2.5 && HW_Draw.x < 3.5));
    float coastH = coastOn ? HW_CoastAt(dCoast) : 0.0;
    float coastAA = fwidth(coastH);
    float coastCov = coastOn ? 1.0 - saturate(coastH / max(0.5, coastAA)) : -1.0;     // 1 over the drawn level, 0 on land (> +0.5 m)
    float coastTooth = coastOn ? saturate(-coastH / 8.0) : 1.0;                       // the tooth bridge: none on land or at a shallow coast
    float2 qC = HW_TilePlane(dCoast);
    bool tileBody = HW_E2.w > 0 && abs(vertex.hw_body.x - HW_Bd2.z) < 0.5;
    float coastW = 1.0;
    bool inTile = tileBody && HW_InTile(qC);
    float shoreG = 0.0;
    float shoreMinC = 0.0;
    float shoreMaxC = 0.0;
    float2 shoreGr = float2(0.0, 0.0);
    bool shoreOn = false;
    float cliffSlope = 0.0, cliffMask = 0.0, shoreEdgeG = 0.0;
    HW_FineBedIn = -1.0;
    HW_BodyIdIn = vertex.hw_body.x;
    if (inTile)
    {
        float tileE = HW_E2.w * HW_E1.w;
        float coastEdge = min(500.0, max(1.0, tileE * 0.25));
        coastW = 1.0 - smoothstep(0.0, coastEdge, min(min(qC.x, tileE - qC.x), min(qC.y, tileE - qC.y)));
        float dx, dy, ice;
        float coarseRel = HW_TileGroundAt(qC, dx, dy, ice) - (vertex.hw_body.y - HW_Up.w);
        shoreOn = HW_FineGroundAtEx(qC, coarseRel, shoreG, shoreGr, shoreMinC, shoreMaxC);
        cliffSlope = shoreOn ? length(shoreGr) : 0.0;
        cliffMask = shoreOn ? smoothstep(0.8, 1.8, cliffSlope) : 0.0;
        shoreEdgeG = (shoreOn && shoreMinC < 0.0) ? lerp(shoreG, min(shoreG, min(shoreMinC, -0.5)), cliffMask) : shoreG;
        HW_FineBedIn = HW_TileBed(qC, coarseRel, shoreOn, shoreEdgeG);
        float4 sf = HW_ShoreFieldAt(qC);
        HW_ShoreDistIn = sf.w > 0.5 ? max(sf.x, 0.0) : -1.0;
        if (sf.w > 0.5)
        {
            float3 shW = HW_E1.xyz * sf.y + HW_E2.xyz * sf.z;
            float shL2 = dot(shW, shW);
            HW_ShoreInwardW = shL2 > 1e-6 ? shW * rsqrt(shL2) : float3(0, 0, 0);
        }
        else HW_ShoreInwardW = float3(0, 0, 0);
        HW_ShoreSlopeW = shoreOn ? (HW_E1.xyz * shoreGr.x + HW_E2.xyz * shoreGr.y) : float3(0, 0, 0);
    }
    else
    {
        HW_ShoreDistIn = -1.0;
        HW_ShoreInwardW = float3(0, 0, 0);
        HW_ShoreSlopeW = float3(0, 0, 0);
    }
    // Steep carved rock tucks coverage behind its Z-depth-tested face; gentle banks retain the real ground.
    float shoreAA = min(fwidth(shoreEdgeG), 2.0);
    HW_SwashPhase = HW_RegOwn.w - 1.0;
    HW_BreakIn = vertex.hw_brk;
    HW_ShoreSmIn = HW_RegOwn.w > 0.5 && inTile ? vertex.hw_sm : float2(0.0, -1.0);
    HW_UnfoldW = 0;
    [branch] if (vertex.hw_brk.y > 0.03 && HW_Cam.w > 0.5)
    {
        // on a breaker the water's own pattern is read where the water came from: by its place in space it was smeared down the steep face
        float2 dq = HW_Cam.xy + vertex.hw_rest.xy - qC;
        HW_UnfoldW = (HW_E1.xyz * dq.x + HW_E2.xyz * dq.y) * smoothstep(0.03, 0.12, vertex.hw_brk.y);
    }
    HW_SwashSet = sin(HW_Bd2.w * 0.23009711); // 150 cycles / 4096 s: wrap-free 3-5 wave-set envelope (H2)
    float phRun = HW_SwashPhase + (HW_ShoreSmIn.y > 0.0 ? HW_ShoreSmIn.x : 0.0) + 0.5 * saturate(vertex.hw_shore.z);   // up as the crest comes in, here
    float phRunSkew = phRun + 0.42 * sin(phRun) - 0.34 * (1.0 - cos(phRun));
    float runSetEnv = 0.62 + 0.38 * (0.5 + 0.5 * HW_SwashSet);
    float shoreRunup = HW_SwashPhase >= 0.0
        ? lerp(0.18, 0.46, (0.5 + 0.5 * cos(phRunSkew)) * runSetEnv)
        : 0.35;
    shoreRunup = lerp(shoreRunup, 0.35, cliffMask);
    float shoreCov = shoreOn ? 1.0 - smoothstep(0.0, shoreRunup + shoreAA, shoreEdgeG) : -1.0;
    float4 cp = mul(float4(p * (1 - HW_DEPTH_BIAS), 1), frame_.Environment.view_projection_matrix);
    depthOut = saturate(cp.z / cp.w);
    if (HW_Pass.x > 0.5)
    {
        // 2026-10-23 BEFORE THE ATMOSPHERE (GpuWater.BeforeAtmosphere): the water is drawn into the lit scene before the game's
        // atmosphere and clouds, and WRITES the depth they read. The hardware test is on what this writes, so the pixel behind
        // the scene is dropped here, by the test the hardware would have made on the surface itself.
        float rawE = Depth.Load(int3(vertex.position.xy, 0)).r;
        float dS0 = max(-linearize_depth(depthOut, frame_.Environment.projection_matrix), 1e-3);
        float dE0 = rawE > 0 ? -linearize_depth(rawE, frame_.Environment.projection_matrix) : 1e30;
        // Sea bridge follows the coast tooth; lake bridge only covers known deep interior.
        float eyeD = length(get_camera_position() - p);
        float lakeCover = (vertex.hw_body.x >= 0.5 && eyeD > 250 && inTile && HW_FineBedIn > 2.0)
            ? lerp(2.0, 10.0, saturate((eyeD - 250.0) / 1750.0)) * smoothstep(2.0, 6.0, HW_FineBedIn) : 0;
        float cover = vertex.hw_body.x < 0.5 ? (eyeD > 250 ? lerp(8.0, 40.0, saturate((eyeD - 250.0) / 1750.0)) : 0) : lakeCover;
        cover *= coastTooth;
        bool tooth = cover > 0 && dE0 < 1e20 && dS0 > dE0 && (dS0 - dE0) < cover;
        if (rawE >= depthOut && !tooth) keep = false;
        else if (!tooth)
        {
            // what it writes: past HW_Pass.y (the atmosphere's ATMOSPHERE_DISTANCE_MIN, 1000 m, less a metre) the surface itself,
            // a hair farther (the game's haze then ends at the water, not at a seabed kilometres down the ray); nearer, as far
            // down the ray as the scene behind allows short of HW_Pass.y -- no haze there either way, and what the transparent
            // pass draws later under the near water (the surf, Hydro's water, particles) is not cut by the surface -- and still
            // rising with the surface's own range (a tenth of it), so where a wave folds over itself the nearer sheet wins
            // whichever is drawn first. Each kind of draw a little nearer than the last (HW_Draw.x), so a river over the sea
            // passes the test the sea wrote.
            float dS = max(-linearize_depth(depthOut, frame_.Environment.projection_matrix), 1e-3);
            float dE = rawE > 0 ? -linearize_depth(rawE, frame_.Environment.projection_matrix) : 1e30;
            float dFar = min(dE * 0.999, HW_Pass.y - 0.5 * HW_Draw.x);
            float dW = dS < HW_Pass.y ? max(dS, 0.1 * dS + 0.9 * dFar) : max(dS, min(dS * 1.002, dE * 0.9999));
            float4 cw = mul(float4(p * (1 - HW_DEPTH_BIAS) * (dW / dS), 1), frame_.Environment.view_projection_matrix);
            depthOut = saturate(cw.z / cw.w);
        }
    }
    depthOut = min(depthOut, rasterZ);                               // the promise SV_DepthLessEqual makes
    vertex.wposition = p;
    vertex.position.z = mul(float4(p, 1), frame_.Environment.view_projection_matrix).z / mul(float4(p, 1), frame_.Environment.view_projection_matrix).w;
    // shaded first and dropped after: the water's code takes screen derivatives (fwidth), which need every pixel of a quad
    // the storm sea's whitecaps, foam streaks and crest light (BillboardWater.hlsli HW_StormIn): this body's sea only
    HW_StormIn = (HW_Draw.x < 0.5 || HW_Draw.x > 2.5) ? HW_Storm : float4(0, 0, 0, 0);
    // the near disc and the grid share the water round the camera's foot: the disc inside HW_Draw.w (and a seam past it), the grid outside
    if (HW_Draw.w > 0 && HW_Draw.x < 0.5 && HW_FootDist(p) < HW_Draw.w) keep = false;
    bool wet = keep && HW_GpuWet(vertex, coastCov, coastW, shoreCov) && !HW_DrySurface(p);   // 2026-12-13 the dry hull test on the same sphere-corrected point as HW_GpuWet
    // 2026-10-23 A DRY QUAD IS NOT SHADED. The water's code takes screen derivatives, so a dry pixel was shaded beside its wet
    // neighbours and dropped after -- and so was every pixel of a quad with no water in it at all (land under the grid, a lake
    // patch's box round its shore, what the scene hides). The four pixels of a 2 x 2 quad each learn the quad's count of wet
    // pixels from the fine derivatives (their row's pair, then the other row's), so the drop below is the same for all four:
    // the derivatives of a quad that is kept stay whole. (D3D11 has no quad intrinsics; this is the same answer from ddx_fine / ddy_fine.)
    float wetF = wet ? 1.0 : 0.0;
    bool leftPx = ((uint)vertex.position.x & 1) == 0, topPx = ((uint)vertex.position.y & 1) == 0;
    float rowWet = 2 * wetF + (leftPx ? 1 : -1) * ddx_fine(wetF);
    float quadWet = 2 * rowWet + (topPx ? 1 : -1) * ddy_fine(rowWet);
    // a whole quad dropped (all four pixels: no helper is left that a neighbour's derivative needs). Not a branch round the code
    // below: the game's compiler refuses implicit-gradient sampling inside one (X4014), quad-uniform or not; a GPU stops a quad all
    // of whose pixels are dropped, and a warp all of whose quads are.
#ifndef HW_PROF_NOCUT
    if (quadWet < 0.5) discard;
#endif
#ifndef HW_PROF_NOFFT
    // 2026-10-23 the Fourier sea: the cascades the vertex could not carry become the pixel's slope (as many as its footprint can
    // show: the same fade, the pixel as the cell), and its breaking crests are the active whitecaps (HW_CrestFoamIn)
    if (HW_FftT.x > 0.5 && (HW_Draw.x < 0.5 || (HW_Draw.x > 2.5 && HW_Draw.x < 3.5)))
    {
        // 2026-10-23 (owner: 'make it look closer to what we have at ground level. you can make the shader visible from any distance
        // with proper lod and scaling'): every cascade the vertex could not carry is read FILTERED to this pixel's footprint -- its
        // mean slope bends the pixel, and the variance under it is the roughness (HW_ResidualVarIn), as the near sea's own detail
        // waves hand theirs over. Before, a cascade was dropped whole once its shortest wave was under 3 footprints: from a few km
        // up the sea had no waves at all, and the far pixels' point samples crawled.
        float2 rest = vertex.hw_rest.xy, rdx = ddx(rest), rdy = ddy(rest);
        float2 absP = HW_Cam.xy + rest;                               // the point in the tile's plane: fixed to the sea, not the camera
        float3 wV = HW_FftWeights(vertex.hw_rest.z);
        float shoreA = saturate(1 - vertex.hw_rest.w);                    // 2026-10-25 the shore's scale on the sea (the vertex's HW_FftShoreScale)
        float2 sAdd = 0; float vAdd = 0, foam = 0, crest = 0;
        [unroll] for (int c = 0; c < 3; c++)
        {
            // the vertex's simulated cascade fades out as the pixel's hex-tiled one fades in, uncorrelated: power-complementary
            // weights (wV^2 + w^2 = 1) keep the slope variance through the hand-over
            float w = sqrt(saturate(1 - wV[c] * wV[c]));
            float2 m = 0, f = 0; float v = 0;
            // (only what is used is read: the hex-tiled cascade where the vertex does not carry it all, the simulated foam where it does)
            if (w > 0) HW_FftLeanHex(c, absP, rest, rdx, rdy, m, v, f);
            sAdd += w * m; vAdd += w * w * v;
            // the foam and the pinched crests sit on the waves drawn: the simulated field's where the vertex carries the cascade, the
            // hex-tiled one's past it
            float2 fP = 0;
            if (c < 2 && wV[c] > 0) { float2 mP; float vP; HW_FftLeanAt(c, rest, rdx, rdy, true, mP, vP, fP); }
            if (c == 0) foam = f.x + (fP.x - f.x) * wV[0];
            crest += w * f.y + wV[c] * fP.y;
        }
        // shoreA is the waterline fade (HW_FftShelf), 1 across the shelf. The last fraction of a metre still loses its slope.
        float lift = smoothstep(0.06, 0.18, shoreA);
        float shade = lerp(shoreA, max(shoreA, 0.55), lift);
        float fftScalePx = HW_MouthN.y > 0.0 ? HW_MouthN.y : 1.0;
        sAdd *= shade * fftScalePx; vAdd *= shade * shade * fftScalePx * fftScalePx; foam *= saturate(4 * shoreA) * saturate(fftScalePx);
        // 2026-11-08 in the near-shore window the long cascade's crests are the model's: its breaking (and the foam it leaves) is the foam
        float wNp, brkP; HW_NhAt(absP, wNp, brkP);
        foam = lerp(foam, max(foam * (1 - wNp), brkP), wNp);
        // past the cascades: the spectrum's slope variance under cascade 2's shortest wave (the band model's, Look.VarCode)
        HW_ResidualVarIn = vAdd + HW_MeshVar(HW_DecodeVar(vertex.hw_bd0.x), HW_Fft[2].w);
        float3 upP = normalize(p - HW_PlanetRel.xyz);
        float3 f1, f2; HW_Frame(upP, f1, f2);
        float3 gW = HW_E1.xyz * sAdd.x + HW_E2.xyz * sAdd.y; gW -= dot(gW, upP) * upP;
        vertex.texcoord += float2(dot(gW, f1), dot(gW, f2));
        HW_CrestFoamIn = foam;
        HW_CrestScoreIn = crest * saturate(4 * shoreA) * saturate(fftScalePx);
    }
#endif
    // 2026-10-24 THE INTERACTION FIELD (GpuWake: wakes, displacement, downwash, splash rings): its slope at this pixel, from the
    // finest window its footprint can show, bends the pixel; its foam whitens it (HW_ExtraFoamIn, the shared shader)
    HW_WaterTypeIn = HW_Optic.x - 1;   // 2026-10-31 the water's type and place (the shared shader's HW_ApplyOptics)
    HW_EyeDepthIn = HW_Optic.y;
    HW_CloudCovIn = saturate(HW_Optic.z);
    HW_AtmoIn = saturate(HW_Optic.w);
    HW_CSNear = HW_W4CSNear; HW_CSFar = HW_W4CSFar; HW_CSSun = HW_W4CSSun; HW_CSE1 = HW_W4CSE1; HW_CSE2 = HW_W4CSE2; HW_CSPlanet = HW_W4CSPlanet;
    HW_HiZ = HW_W4HiZ; HW_W4S = HW_W4Flags; HW_Moon4 = HW_W4Moon; HW_Night4 = HW_W4Night;
    HW_PhaseAnchorIn = HW_W4PhaseAnchor;
    // 2026-11-09 the river's plume: the share of its water here shades the sea's look toward river water's (HW_ApplyOptics); the tracer
    // taken to follow the jet's share (a plane jet's tracer also falls as x^-1/2: GAME CHOICE, the same law)
    HW_RiverMixIn = (HW_Draw.x < 0.5 || (HW_Draw.x > 2.5 && HW_Draw.x < 3.5)) ? HW_RiverShare(normalize(vertex.wposition - HW_PlanetRel.xyz), HW_PlanetRel.w) : 0;
    HW_WakeFlowWorld = 0;
    bool wakeBody = HW_Draw.x < 0.5 || (HW_Draw.x > 2.5 && HW_Draw.x < 3.5);
    // HydroPlane uses N=0: HW_TilePlane then has half=0 and returns lake.Plane(world) metres.
    bool wakeHydro = HW_Draw.x > 4.5 && HW_Up.w > 100.0;
    if (HW_WakeOn.x > 0.5 && HW_Cam.w > 0.5 && (wakeBody || wakeHydro))
    {
        float2 wrest = vertex.hw_rest.xy;
        float wfoot = wakeBody ? max(length(ddx(wrest)), length(ddy(wrest))) : 0.0;
        float2 wakePoint = wakeBody ? HW_Cam.xy + wrest : HW_TilePlane(normalize(p - HW_PlanetRel.xyz));
        if (wakeHydro) wfoot = max(length(ddx(wakePoint)), length(ddy(wakePoint)));
        float4 wk = HW_WakeAtCell(wakePoint, wfoot);
        float3 upW = normalize(p - HW_PlanetRel.xyz);
        float wakeOpen = min(HW_WakeOpen(wakePoint), HW_WakeOpen(HW_TilePlane(upW)));
        wk *= wakeOpen;
        HW_WakeFillIn *= wakeOpen;
        HW_WakeCrestIn *= wakeOpen;
        float3 w1, w2; HW_Frame(upW, w1, w2);
        float3 wg = HW_E1.xyz * wk.y + HW_E2.xyz * wk.z; wg -= dot(wg, upW) * upW;
        vertex.texcoord += float2(dot(wg, w1), dot(wg, w2));
        HW_ExtraFoamIn = wk.w;
        float3 shipFlow = (HW_E1.xyz * HW_WakeOn.z + HW_E2.xyz * HW_WakeOn.w) * 2.5;
        float3 slopeFlow = HW_E1.xyz * wk.y + HW_E2.xyz * wk.z;
        float slopeMag2 = dot(slopeFlow, slopeFlow);
        float3 radialOut = slopeMag2 > 1e-5
            ? slopeFlow * (min(3.5, 4.5 * sqrt(slopeMag2)) * rsqrt(max(slopeMag2, 1e-6)))
            : float3(0, 0, 0);
        HW_WakeFlowWorld = slopeMag2 > 0.0025 ? lerp(shipFlow, radialOut, saturate(sqrt(slopeMag2) * 3.0)) : shipFlow;
    }
    // 2026-10-23 the up and the still-water plane PER PIXEL. They come from the vertex flat (nointerpolation: the triangle's first
    // vertex's), and the sphere's up turns by the grid's angle across a triangle (from orbit 1-3 degrees on a 60 km planet): the sun's
    // glint, as narrow as the sea is smooth, drew every cell of the grid as a facet (the render kit from 25 km, 2026-10-23). On the
    // sphere (the grid, the lakes' patches, the near disc: up = the direction from the centre, VS) both are the pixel's own; the
    // cell code in |up| is kept. Rivers keep theirs (their up is the segment's).
    if (abs(HW_Draw.x - 2) > 0.5)
    {
        float3 upPix = normalize(p - HW_PlanetRel.xyz);
        vertex.hw_bd2.xyz = upPix * length(vertex.hw_bd2.xyz);
        vertex.hw_bd0.y = dot(HW_PlanetRel.xyz, upPix) + vertex.hw_body.y;
    }
#if defined(HW_PROF_COUNT)
    accumTarget = float4(HW_ReadsNow / 64.0, HW_ReadsWas / 64.0, 0, 1);
#elif defined(HW_PROF_NOSHADE)
    accumTarget = float4(vertex.texcoord * 0.1, 0.1, 1);
#else
    HW_BillboardPixel(vertex, accumTarget);
#endif
    accumTarget *= HW_WetCover;                      // 2026-12-13 the smooth coast and fine-shore coverage (1 everywhere else)
    if (!wet) discard;
}
";
    }
}
