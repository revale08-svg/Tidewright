// HOPELESS HYDRO -- the water's pixels, inside the engine's billboard shader. Hopeless Hydro carries this file
// from 0.5.0 on (Hopeless Water, which it replaces, keeps its 0.6.3 copy and gets nothing new).
// 0.9.0: REVALE'S VISUAL5 (Hopeless Water 0.6.3-Revale.visual1..5, 2026-10-18) taken as the base, with Hydro's own
// work re-applied on top: the current (rivers, rapids), the far sea's measured depth, the per-pixel shadow.
// From visual5: eight wave bands from 8 m to 8 cm with one shared phase frame (no per-triangle snapping), the
// float-precision footprint, crest weights normalised by the visible bands, the underside's detail-only slope
// (its mesh-slope defect fixed) and no swash under the surface, thin contact foam and whitecaps that move with
// the waves, receiver caustics (AdditiveBottom, from the depth buffer) and the soft procedural sprites (spray,
// wake froth, sun shafts, underwater wash), and VISUAL7's textured sea foam (Revale's froth mask, on the shore, the
// crests and the wake). Hydro sends the phase frame in SoftParticleDistanceScale, because
// Reflectivity already carries the current (Hopeless Water sent the frame in Reflectivity).
// 0.10.0: REVALE'S VISUAL8-13 (Hopeless Water 0.6.3-Revale.visual13, 2026-10-19): the underside rebuilt (visual9: no
// Snell's window -- the surface is seen through at every angle, the waves bending sky and sun; real shore and ships
// show through it; the surface and the sky behind it fogged by exactly the engine's water fog, per channel; foam
// and whitecaps seen from below), the moon (visual10-12: a lobe above, a wave-bent glow below; night only), the
// underwater wash's forward-scattered sun glow and horizon fade, and the particulates' round dot (marker -4.5).
// Hydro sends the moon in the water MATERIAL's AlphaSaturation (MyBillboardData.AlphaSaturation, copied from the
// material per billboard; the game's shader never reads it): SoftParticleDistanceScale carries the phase frame.
// 0.14.0: REVALE'S VISUAL14-43 (Hopeless Water 0.6.3-Revale.visual43, 2026-10-21; its owner confirmed visual43's moving-camera
// wave flicker fixed in game). Taken in: the teal grade (visual14); the detail waves' 14-8-4.6 m faces, packet field and
// slope-derivative variance (visual15/25); two scrolling normal maps from Tardif's sample (visual17: the material's texture is
// now Revale's detail atlas); the broad white surface foam REMOVED (visual21) and crest foam from the drawn mesh's own height
// above the still water instead (visual22-27, 38, 40: HW_CrestFoam, HW_FoamBreakup); the sun's two lobes and their 0.008 floor
// (visual18/39); the lit-scene copy refraction and its five-tap filter (visual19/41; HW_SceneCopy, t3, Hydro's SceneRefraction);
// the probe's 1.5-mip floor (visual41); the caustic carrier (visual35-37); the physical Snell window again (visual30/32: the
// underside's index 1.333); lightning on the waves (visual31/33); /hydro visualdebug (visual42). Hydro's own stay: the liquids
// (methane keeps its froth texture and HW_Foam, and no normal maps: Titan's seas are near-mirror calm), the current and
// rapids, the rain rings, the per-pixel shadow, the far sea's depth, the surf, swash and ice branches.
// THE TRIANGLE'S COLOR, ENCODING 2 (worlds/Look.cs, Emitter.cs): r = the three roughness samples packed (HW_DecodeVar),
// g = the camera-relative still-water plane (visual22; crest height = dot(pixel, up) - g), b = the debug mask, a = depth.
// 0.5.0, after Star Citizen's rivers (vault: "Star Citizen water", parts 1-3; technique and numbers only):
// a river is the same water with the current through it. The plugin sends each triangle's current
// (Reflective = 2 + 2 round(10 v) + its direction as a fraction of a turn in the phase frame); where it flows, the
// fine waves line up with it and are carried along by it (two layers half a cycle apart, crossfaded, as a
// flow map is drawn), it roughens with speed, and fast water foams in streaks along it (rapids).
//
// The plugin takes the game's own Content\Shaders\Transparent\Billboards.hlsl as it is on the player's
// disk, adds THIS file's functions before its pixel shader and one branch at the top of it, and has the
// engine compile that (BillboardShader.cs). Nothing of the game's shader is shipped with the plugin.
// The branch is taken only by billboards the plugin marks as water (AlphaCutout < -0.5, a value no
// billboard of the game uses: the engine's cutout is a threshold in [0, 1]); every other billboard runs
// the game's code exactly as before.
//
// What the plugin puts in a water triangle (MovingSurface, SurfaceGpu):
//   normal               the lake's up, scaled by 1 + the projected grid's angle per cell (the same for
//                        every triangle of the lake: the drawn cell size is range x that angle, per pixel)
//   texcoord (per vertex) the mesh's own slope at that corner, in a frame made from 'up' alone (HW_Frame),
//                        so the slope -- and the normal -- is SMOOTH across the triangle
//   Color.rgb            the lake's roughness: log10 of the slope variance a mesh cannot show, for cells of
//                        0.5, 3 and 18 m (SurfaceGpu.VarSamples) -- the same for every triangle of the lake
//   Color.a              metres of water to the bed under the triangle (used only where the scene's depth
//                        cannot be read)
//   AlphaCutout          -1 - (wind direction in HW_Frame, as a fraction of a turn)
// 0.6.1: nothing is per TRIANGLE any more but the corners' slopes: the water's thickness comes from the
// scene's depth per pixel and the roughness from the per-pixel cell size, so no triangle edge shows.
// Everything else is computed here per pixel, as the C# fallback (WaterLook) does per triangle:
//   exact Fresnel (n = 1.333) and total internal reflection from below; the reflection of the engine's
//   own environment probe (what every glossy surface in the game reflects, terrain and sky included) at
//   that Fresnel; the sun's glitter as a Beckmann lobe over the slopes too small to draw, in the game's
//   sun colour and shadow; the
//   water's own colour lit by sun and sky the way the deferred pass lights a surface; and the bed fading
//   with depth. Eight waves (8 m down to 8 cm, capillary dispersion) ride on the mesh per pixel,
//   carrying the share of the unresolved slope a pixel can show; what a pixel cannot show widens the
//   glitter instead, so nothing shimmers.

static const float HW_N = 1.333;
static const float HW_K = 0.12;                       // per metre, green (WaterLook.K)
static const float3 HW_EXT = float3(0.40, 0.12, 0.11); // per metre, R G B (WaterLook.Extinction) -- 0.10.0, Revale's visual9
static const float HW_N_VIEW = 1.333;                 // water-to-air index; critical angle about 48.6 degrees (Revale, visual30: Snell's window back)
static const float HW_REFRACT_GAIN = 1.0;             // the actual detail slopes with the physical index (visual30)
// THE OWNER'S LOOK (0.6.2, asked for, CHOSEN -- not measured): "a little too transparent when viewing it
// from above ... strengthen the colour tint ... reduce how clearly you can see the seabed without making the
// water completely opaque, especially in shallow areas". So the water hides more of what is under it than
// clear lake water would: even the thinnest film covers HW_FLOOR of the bed, it closes over the bed
// HW_MURK times as fast as the clear-water K, and its own colour is HW_TINT times stronger.
// LOOK PASS: a downward look was still glass, because the thickness read the depth buffer backwards
// (linearize_depth is negative; Pixel.hlsl already subtracts scene from water). With that fixed, the
// column actually deepens. HW_FLOOR is higher and HW_COLUMN multiplies the path, so a metre of water
// covers the bed the way the underwater fog already darkens it. HW_SKYFILL is the skylight that still
// reaches the bed in full shadow -- the same lack of sun you see from under the surface.
static const float HW_FLOOR = 0.0;
static const float HW_MURK = 1.0;
static const float HW_TINT = 1.0;
static const float HW_COLUMN = 1.65;
static const float3 HW_SIG_COAST = float3(0.45, 0.12, 0.08);
static const float3 HW_SIG_DEEP = float3(0.40, 0.06, 0.02);
static const float3 HW_SIG_BROWN = float3(0.38, 0.24, 0.41);
static const float3 HW_SIG_EUTRO = float3(0.36, 0.22, 0.18);
static const float3 HW_SIG_CH4 = float3(0.085, 0.045, 0.040);
static const float HW_SKYFILL = 0.40;
static const float HW_FOAM_M = 0.90;                  // shore foam, metres of water
static const float HW_GERSTNER = 0.50;                // crest steepness of the detail waves (0 = Airy)
static const float HW_FLOW_CYCLE = 2.0;               // s: a flow layer's cycle (two of them, half a cycle apart; CHOSEN)
static const float HW_RAPIDS = 1.5;                   // m/s: water faster than this starts to foam (CHOSEN; SC's river foam 6-10 against the sea's 3)
static const float HW_CELL_UNIT = 1000.0;             // m: Hydro's cell size travels as (|Normal0| - 1) x this (0.9.1)
static const float HW_SOFT_SCALE = 1.5;               // the water's soft-edge distance scale (was the material's; that channel now carries the phase frame)
static const float HW_TENSION = 7.3e-5;               // surface tension / density, m3/s2 (capillary dispersion)
static const float HW_G = 9.81;
// The deep water's own colour as a reflectance, pi Rrs (Lee et al. 1996): WaterLook.Body(), checked
// against the C# value by SurfaceCheck.
static const float3 HW_BODY = float3(0.0013493684, 0.0095825426, 0.0184876214);
// Revale's visual14: art-directed colour of light scattered back toward the eye, for WATER (the other liquids keep their own,
// chosen from renders). HW_BODY and the fog's packed hue stay untouched: those are shared with the C# optical model.
// 2026-10-31: the default is now the cool open sea (worlds/WaterOptics CoolOpen, option E: FU 4-5 on the GPU sea), not the navy.
static const float3 HW_OCEAN_GRADE = float3(0.669, 0.817, 1.206);
// Revale's visual19: a copy of the lit scene, bound only while the standard water billboard pass runs (Hydro: SceneRefraction.cs).
// The source target itself must never be sampled while it is also being written. Unbound: its size reads 0 and it is not used.
Texture2D<float4> HW_SceneCopy : register(t3);
// Encoding 2's roughness: three log10 variances, 8 bits each over [HW_VAR_LO, HW_VAR_LO + 4] (Look.VarCode).
static const float HW_VAR_LO = -4.0;
static const float HW_VAR_STEP = 4.0 / 255.0;
// Lightning (Revale's visual31/33) rides in the liquid's material code above every other flag (Look.FlashFlag): its direction
// and strength are coded as the moon's are. Floats past 2^24 step by 2, so its lowest bit is lost (1/1023 of a direction).
static const float HW_FLASH_FLAG = 16777216.0;         // 2^24

// 2026-10-21 (Hopeless Worlds): the LIQUID. The material says which: water's material carries the moon's code in
// AlphaSaturation (>= 0), liquid methane's carries it as -(code + 1) (Look.MethaneMaterial). The water's optics above are
// the water's; methane's are below, and HW_SetLiquid picks one set per pixel before anything uses them.
static const float HW_N_CH4 = 1.29;                   // derived: Lorentz-Lorenz from methane's polarizability (2.59 A^3) at NIST's 447 kg/m3
// THE OWNER'S METHANE LOOK (2026-10-21, CHOSEN from rendered options, "A: Titan amber"): methane must not look like the
// water. Pure liquid methane is not colourless in depth -- it has overtone bands from 619 nm into the infrared (Ramaprasad,
// McClure & Caldwell 1978, Icarus 35), which would tint it green -- but Titan's seas also hold dissolved and settling
// organics (the haze's tholins, reddish-brown), and that is the look chosen: a tea-amber body that hides the bed in a few
// metres. Radar's 160 m into Ligeia Mare (Mastrogiuseppe 2014) is microwave, not light, and does not bound this.
static const float HW_K_CH4 = 0.15;                   // per metre: GAMEPLAY (the organics' cloud)
static const float3 HW_BODY_CH4 = float3(0.0900, 0.0420, 0.0110);   // GAMEPLAY: tea-amber reflectance
static const float HW_FLOOR_CH4 = 0.45;               // GAMEPLAY
static const float HW_MURK_CH4 = 2.0;
static const float HW_TINT_CH4 = 2.0;
static const float HW_TENSION_CH4 = 3.7e-5;           // surface tension / density at 94 K, NIST (0.0164 N/m / 447 kg/m3)
// The column's pigment under the body light (the "ocean" term): the water's darker ocean teal (0.6.x, CHOSEN), methane's amber
static const float3 HW_OCEAN = float3(0.222, 0.511, 0.9815);  // CoolOpen, WaterOptics.OceanT
static const float3 HW_OCEAN_CH4 = float3(3.00, 1.86, 0.66);   // GAMEPLAY: amber (1, 0.62, 0.22) x 3, so it reads from above
// THE BLOOM (owner, 2026-10-21: "glowing algal water on alien", glowing "when disturbed", by the science). The water of warm,
// salty, still lakes thick with dinoflagellates (Pyrodinium bahamense). By day a dense bloom is murky and green-brown; at night
// it flashes where it is stirred -- dinoflagellate light peaks near 472 nm, flashes last 0.1-0.5 s, is set off by mechanical
// disturbance (acceleration with shear; steady laminar shear does not), and is far brighter at night (Hamburg/MSU library;
// Cussatlegras & Le Gal 2005). The material says which liquid: AlphaSaturation = moon code + 2^23 (Look.BloomMaterial).
static const float HW_BLOOM_FLAG = 8388608.0;          // 2^23: the moon's code fills the 23 bits under it
static const float HW_N_BLOOM = 1.34;                  // salty water's index (sea water ~1.339 at 589 nm)
static const float HW_K_BLOOM = 1.0;                   // per metre: GAMEPLAY -- a dense bloom (the bed gone within a metre or two)
static const float3 HW_BODY_BLOOM = float3(0.0200, 0.0340, 0.0120);   // GAMEPLAY: murky green-brown reflectance
static const float HW_FLOOR_BLOOM = 0.55;              // GAMEPLAY
static const float HW_MURK_BLOOM = 1.5;
static const float HW_TINT_BLOOM = 2.0;
static const float HW_TENSION_BLOOM = 7.3e-5;           // salty water: as water's within a few %
static const float3 HW_OCEAN_BLOOM = float3(0.75, 1.00, 0.45);    // GAMEPLAY: green-brown pigment
// The glow (GAMEPLAY values, measured hue): 472 nm is blue, gamut-clipped (0, 0.06, 1) in linear sRGB; observers call it
// blue-green, and that is the colour taken. Faint at rest, bright where stirred, only with the sun down.
static const float3 HW_GLOW_RGB = float3(0.05, 0.55, 1.00);
static const float HW_GLOW_REST = 0.004;                // radiance at rest
static const float HW_GLOW_STIRRED = 0.35;              // radiance where it is stirred hardest
static const float HW_GLOW_FLOW = 0.8;                  // m/s of current for a full flash
static const float HW_GLOW_SLOPE0 = 0.02, HW_GLOW_SLOPEK = 6.0;   // the mesh's slope over a calm lake's that starts it (wakes, swimmers, swell)
static float HW_Ln = HW_N, HW_Lk = HW_K, HW_Lfloor = HW_FLOOR, HW_Lmurk = HW_MURK, HW_Ltint = HW_TINT, HW_Ltension = HW_TENSION;
static float3 HW_Lbody = HW_BODY, HW_Locean = HW_OCEAN, HW_Lgrade = HW_OCEAN_GRADE;
static bool HW_Methane = false, HW_Bloom = false;
static float HW_FlashCode = 0;                          // lightning's code this pixel (0: none)
/// The pixel's liquid from its material's code; returns the moon's code (0 while lightning rides instead: HW_FlashCode).
float HW_SetLiquid(float code)
{
    HW_FlashCode = 0;
    float mag = code < 0 ? -code - 1 : code;
    if (mag >= HW_FLASH_FLAG)
    {
        mag -= HW_FLASH_FLAG;
        float bloomBit = mag >= HW_BLOOM_FLAG ? HW_BLOOM_FLAG : 0;
        HW_FlashCode = mag - bloomBit;
        code = code < 0 ? -(bloomBit) - 1 : bloomBit;    // the liquid stays what it was, with no moon
    }
    HW_Methane = code < 0;
    HW_Bloom = code >= HW_BLOOM_FLAG;
    if (HW_Bloom)
    {
        HW_Ln = HW_N_BLOOM; HW_Lk = HW_K_BLOOM; HW_Lbody = HW_BODY_BLOOM; HW_Lfloor = HW_FLOOR_BLOOM; HW_Lmurk = HW_MURK_BLOOM; HW_Ltint = HW_TINT_BLOOM; HW_Ltension = HW_TENSION_BLOOM; HW_Locean = HW_OCEAN_BLOOM; HW_Lgrade = 1;
        return code - HW_BLOOM_FLAG;
    }
    if (HW_Methane)
    {
        HW_Ln = HW_N_CH4; HW_Lk = HW_K_CH4; HW_Lbody = HW_BODY_CH4; HW_Lfloor = HW_FLOOR_CH4; HW_Lmurk = HW_MURK_CH4; HW_Ltint = HW_TINT_CH4; HW_Ltension = HW_TENSION_CH4; HW_Locean = HW_OCEAN_CH4; HW_Lgrade = 1;
        return -code - 1;
    }
    HW_Ln = HW_N; HW_Lk = HW_K; HW_Lbody = HW_BODY; HW_Lfloor = HW_FLOOR; HW_Lmurk = HW_MURK; HW_Ltint = HW_TINT; HW_Ltension = HW_TENSION; HW_Locean = HW_OCEAN; HW_Lgrade = HW_OCEAN_GRADE;
    return code;
}

// 2026-10-31 WATER COLOUR AND CLARITY BY TYPE AND PLACE (worlds/WaterOptics.cs is the model and its sources; test/OpticsCheck
// keeps these tables equal to it). Water only: methane and the bloom keep their own looks. HW_WaterTypeIn, set before the water's
// code runs: -1 none (the default, CoolOpen), 0..8 a lake's or river's type, 100 + t the sea with offshore type t, which shallows
// per pixel toward the shallows' type (cool: the coast's green; warm: the sand's turquoise) by the bed's depth. Types: 0 WarmOpen,
// 1 CoolOpen, 2 Coastal, 3 SandShallow, 4 Mountain, 5 Glacial, 6 Eutrophic, 7 Humic, 8 River.
static const float3 HW_TYPE_GRADE[9] = {
    float3(0.739, 0.927, 1.186), float3(0.669, 0.817, 1.206), float3(0.78, 1.08, 1.16), float3(0.95462, 1.22366, 1.37588), float3(0.746, 0.938, 1.184),
    float3(1.020, 1.310, 1.455), float3(16.6186, 3.9199, 0.2357), float3(37.9965, 3.4297, 0.1525), float3(27.0661, 3.4950, 0.1719) };
static const float3 HW_TYPE_OCEAN[9] = {
    float3(0.282, 0.641, 1.0265), float3(0.222, 0.511, 0.9815), float3(0.32, 0.78, 1.06), float3(0.40356, 0.90978, 1.26437), float3(0.288, 0.654, 1.031),
    float3(0.435, 0.980, 1.345), float3(1.486, 1.486, 1.486), float3(1.486, 1.486, 1.486), float3(1.486, 1.486, 1.486) };
// the bed's fade (HW_Lk): Kd (Pitarch 2019), capped at the GAMEPLAY floor's sight (4.8 / 10 m), scaled so CoolOpen keeps HW_K
static const float HW_TYPE_K[9] = { 0.044848, 0.12, 0.450909, 0.083636, 0.083636, 0.563636, 0.581818, 0.581818, 0.581818 };   // glacial: Kd 0.465 (Koenings & Edmundson 1991)
static float HW_WaterTypeIn = -1;
static float HW_EyeDepthIn = -1e6; // signed wave-aware eye depth (m); GPU water copies HW_Optic.y. Missing = out-of-band (no meniscus).
static float HW_FineBedIn = -1;     // continuous GPU tile bed under this pixel (m); -1 for untiled water
static float HW_BodyIdIn = 0.0;     // GPU body id (<= 0 sea/ocean, > 0.5 manifest inland lake)
static float HW_CloudCovIn = 0.22; // HW_Optic.z: RevaleWeather.SkyState[1]; default 0.22 on atmospheric planets
static float HW_AtmoIn = 1.0;      // HW_Optic.w: 1 if the planet has an atmosphere, else 0
static float4 HW_CSNear, HW_CSFar, HW_CSSun, HW_CSE1, HW_CSE2, HW_CSPlanet, HW_HiZ, HW_W4S, HW_Moon4, HW_Night4;
static float4 HW_PhaseAnchorIn = 0;   // HW_W4PhaseAnchor: camera minus a 4096 m double-precision anchor (xyz), w = 1 valid
#ifndef HW_GPU_SURFACE
// The billboard pass's view of PS b12: GpuWater binds its own HW_Gpu buffer (GpuData.CbFloats, 135 float4) there, so only the vectors
// this file reads are named. The sea's generated program (GpuShader.Make defines HW_GPU_SURFACE) declares the same buffer in full
// itself, and two declarations of HW_Gpu would not compile. Offsets: Wave15Check (Marshal.OffsetOf on GpuWave4.CbImage) and
// Wave15Warp (the compiled cbuffer's reflected StartOffset) pin HW_BFft at vector 99, HW_BFftT at 102, HW_W4CSNear at 124, HW_W4PhaseAnchor at 134.
cbuffer HW_Gpu : register(b12)
{
    float4 HW_BPad0[3];
    float4 HW_BE1;
    float4 HW_BE2;
    float4 HW_BPad0b[94];
    float4 HW_BFft[3];     // the Fourier sea per cascade: the camera's plane point mod its length (m), its length, its shortest wave
    float4 HW_BFftT;       // x 1: the Fourier sea is live, y the pair's blend, z time past the newer field's
    float4 HW_BPad1[21];
    float4 HW_W4CSNear;
    float4 HW_W4CSFar;
    float4 HW_W4CSSun;
    float4 HW_W4CSE1;
    float4 HW_W4CSE2;
    float4 HW_W4CSPlanet;
    float4 HW_W4HiZ;
    float4 HW_W4Flags;
    float4 HW_W4Moon;
    float4 HW_W4Night;
    float4 HW_W4PhaseAnchor;
};
Texture2D<float4> HW_FftTex : register(t46);   // the sea's field pair (FftField x 2), bound by GpuWater.BindRoomBillboards while the sea is live
#endif
// Camera-relative position -> a phase-stable local world position. With the CPU's double-precision anchor (HW_W4PhaseAnchor.w = 1)
// the sum stays within +-8 km so float32 keeps sub-mm precision; without it the legacy world_offset sum is used (float32 ULP of
// several metres at tens of thousands of km from the origin). The billboard pass reads b12 directly; the sea's generated program
// (HW_GPU_SURFACE) declares the buffer after this file, so it reads HW_PhaseAnchorIn, which its pixel shader fills.
float3 HW_LocalWorldPos(float3 camRelPos)
{
#ifndef HW_GPU_SURFACE
    if (HW_W4PhaseAnchor.w > 0.5)
        return camRelPos + HW_W4PhaseAnchor.xyz;
#else
    if (HW_PhaseAnchorIn.w > 0.5)
        return camRelPos + HW_PhaseAnchorIn.xyz;
#endif
    return camRelPos + frame_.Environment.world_offset.xyz;
}
Texture2D<float3> HW_SkyCloudOcta : register(t100);      // world-space octahedral sky + cloud (RevaleWeather SkyCloudOcta), +Y pole
Texture2D<float2> HW_OpaqueDepthPyramid : register(t101); // RevRenderEngine: .g = min positive view-axis linear depth (m) per 2^mip block; sky 65000
Texture2DArray<float> HW_CloudShadowCascade : register(t102);
// 2026-11-09 RIVER MEETS SEA: the share of a river's water here (the GPU sea's HW_RiverShare, a plane jet from the mouth): the look
// shades from the body's own to river water's (WaterType.River, FU 14) by it -- the fresh plume fading into the sea. 0: the body's own.
static float HW_RiverMixIn = 0;

void HW_TypeLook(int t, out float3 g, out float3 o, out float k) { t = clamp(t, 0, 8); g = HW_TYPE_GRADE[t]; o = HW_TYPE_OCEAN[t]; k = HW_TYPE_K[t]; }

/// The water's colour terms for its type here (WaterOptics.SeaAt for the sea: a cool sea shades to the coast's turquoise from 12 m
/// to 1.5 m, a warm sea to the sand's turquoise from 30 m to 5 m). Sets HW_Lgrade, HW_Locean, HW_Lk; call after HW_SetLiquid, once the bed's depth is known.
void HW_ApplyOptics(float code, float depthM)
{
    if (HW_Methane || HW_Bloom) return;
    float3 g, o; float k;
    if (code < 99.5)
    {
        HW_TypeLook(code < -0.5 ? 1 : (int)(code + 0.5), g, o, k);
    }
    else
    {
        int off = (int)(code - 100 + 0.5);
        bool warm = off == 0;
        float3 g0, o0, g1, o1; float k0, k1;
        HW_TypeLook(off, g0, o0, k0);
        HW_TypeLook(warm ? 3 : 2, g1, o1, k1);
        float f = warm ? saturate((30 - depthM) / 25) : saturate((12.0 - depthM) / 10.5);
        g = lerp(g0, g1, f); o = lerp(o0, o1, f); k = lerp(k0, k1, f);
    }
    if (HW_RiverMixIn > 0.001) { float3 gr, orv; float kr; HW_TypeLook(8, gr, orv, kr); g = lerp(g, gr, HW_RiverMixIn); o = lerp(o, orv, HW_RiverMixIn); k = lerp(k, kr, HW_RiverMixIn); }
    HW_Lgrade = g; HW_Locean = o; HW_Lk = k;
}

void HW_ApplyBedOptics(float code, float depth, bool farSea, float farBlue)
{
    float opticsBed = (HW_FineBedIn >= 0.0 && !farSea) ? HW_FineBedIn : depth;
    HW_ApplyOptics(code, lerp(opticsBed, 80.0, farBlue));
}

float3 HW_SpectralSigma(float depthM)
{
    if (HW_Methane || HW_Bloom) return HW_SIG_CH4;
    float3 coast = lerp(HW_SIG_COAST, HW_SIG_DEEP, smoothstep(12.0, 60.0, depthM));
    float code = HW_WaterTypeIn;
    int t = code >= 99.5 ? (int)(code - 100.0 + 0.5) : (int)(code + 0.5);
    if (t == 6) return HW_SIG_EUTRO;
    if (t == 7 || t == 8) return HW_SIG_BROWN;
    return coast;
}

float HW_TirTransmit(float nv) { return smoothstep(0.62, 0.70, nv); }
// Underside: V toward the submerged eye, Nr upward. refract(-V, -Nr, HW_Ln) so nadir V=(0,-1,0) -> cos(+1).
float HW_WindowNv(float3 V, float3 Nr) { return saturate(dot(-V, Nr)); }
float HW_WindowTransmit(float3 V, float3 Nr) { return HW_TirTransmit(HW_WindowNv(V, Nr)); }
float HW_Meniscus()
{
    float d = abs(HW_EyeDepthIn);
    return d < 0.45 ? saturate(1.0 - d / 0.45) : 0.0;
}
// Uniform camera side of the live surface. Packed HW_Optic.y wins; the -1e6 sentinel
// keeps unpacked/legacy callers on the old per-pixel dot(V, up) test.
bool HW_EyeUnder(float3 V, float3 up)
{
    return (HW_EyeDepthIn > -1e5) ? (HW_EyeDepthIn > 0.002) : (dot(V, up) < 0);
}

// Detail waves: wavelength (m), direction off the wind (rad), phase (rad).
// The mesh carries the physical swell. These continuously evaluated normals add
// broad 8/4.6 m moving wave faces plus short ripples, without extra mesh or CPU work.
// Incommensurate wavelengths and crossed directions reduce obvious repetition.
// 0.14.0: Revale's visual15 redistribution toward broad 14-8-4.6 m faces (slope gain 1.45), the same count of waves.
static const float3 HW_DETAIL[8] =
{
    float3(14.00,  0.08, 0.0),
    float3(8.00, -0.55, 1.7),
    float3(4.60,  0.72, 3.9),
    float3(2.40, -0.28, 0.8),
    float3(1.10,  0.95, 5.1),
    float3(0.57, -0.80, 2.4),
    float3(0.28,  0.40, 4.6),
    float3(0.13, -0.18, 1.1),
};

// The tangent frame both sides agree on: made from 'up' alone.
void HW_Frame(float3 up, out float3 t1, out float3 t2)
{
    float3 a = abs(up.z) < 0.9 ? float3(0, 0, 1) : float3(1, 0, 0);
    t1 = normalize(cross(up, a));
    t2 = cross(up, t1);
}

// The slope variance a mesh of 'cell' metres cannot show: the lake's spectrum sampled at 0.5, 3 and 18 m
// (log10, SurfaceGpu.VarSamples) and joined in log-log, flat beyond the ends (SurfaceGpu.MeshVar).
float3 HW_DecodeVar(float code)
{
    float c = round(code), q2 = floor(c / 65536.0), r = c - 65536.0 * q2, q1 = floor(r / 256.0), q0 = r - 256.0 * q1;
    return HW_VAR_LO + HW_VAR_STEP * float3(q0, q1, q2);
}

float HW_MeshVar(float3 lv, float cell)
{
    float x = clamp(log(max(cell, 1e-3) / 0.5) / log(6.0), 0, 2);
    float l = x < 1 ? lerp(lv.x, lv.y, x) : lerp(lv.y, lv.z, x - 1);
    return max(0.002, pow(10, l));
}

float HW_Fresnel(float cosI, float n1, float n2)
{
    cosI = saturate(cosI);
    float sinT = n1 / n2 * sqrt(max(0, 1 - cosI * cosI));
    if (sinT >= 1) return 1;
    float cosT = sqrt(1 - sinT * sinT);
    float rs = (n1 * cosI - n2 * cosT) / (n1 * cosI + n2 * cosT);
    float rp = (n1 * cosT - n2 * cosI) / (n1 * cosT + n2 * cosI);
    return 0.5 * (rs * rs + rp * rp);
}

// One soft disc inside a metre cell, drifting with bp. Most cells are empty,
// so this is a bubble and not a lit square.
float HW_Bubble(float2 bp)
{
    float2 id = floor(bp);
    float2 f = frac(bp) - 0.5;
    float n = frac(sin(dot(id, float2(127.1, 311.7))) * 43758.5453);
    float2 c = (float2(frac(n * 13.7), frac(n * 27.3)) - 0.5) * 0.65;
    float d = length(f - c);
    return step(0.78, n) * saturate(1.0 - smoothstep(0.012, 0.055, d));
}

float3 HW_UnpackUp(float code)
{
    float2 oct = float2(fmod(code, 4096.0), floor(code / 4096.0)) / 4095.0 * 2 - 1;
    float3 n = float3(oct, 1 - abs(oct.x) - abs(oct.y));
    float t = max(-n.z, 0);
    n.xy -= float2(n.x >= 0 ? t : -t, n.y >= 0 ? t : -t);
    return normalize(n);
}

// One exact-float integer from MoonLight.cs: 10+10 octahedral direction bits and
// three strength bits. Zero means no visible moon. Decode once per water pixel. (Revale's visual10, verbatim.)
float3 HW_Moon(float code, out float strength)
{
    float level = floor(code / 1048576.0);
    strength = saturate(level / 7.0);
    float packed = code - level * 1048576.0;
    float qy = floor(packed / 1024.0);
    float qx = packed - qy * 1024.0;
    float2 oct = float2(qx, qy) / 1023.0 * 2.0 - 1.0;
    float3 n = float3(oct, 1.0 - abs(oct.x) - abs(oct.y));
    float fold = max(-n.z, 0.0);
    n.xy -= float2(n.x >= 0 ? fold : -fold, n.y >= 0 ? fold : -fold);
    return normalize(n);
}

float HW_Hash(int2 cell)
{
    uint h = (uint)cell.x * 1597334677u ^ (uint)cell.y * 3812015801u;
    h ^= h >> 16; h *= 2246822519u; h ^= h >> 13;
    return (h & 0x00ffffffu) / 16777215.0;
}

float HW_Noise(float2 p)
{
    int2 cell = (int2)floor(p);
    float2 f = frac(p);
    // Quintic interpolation: smooth slopes across cell boundaries, no sine lattice.
    float2 u = f*f*f*(f*(f*6-15)+10);
    return lerp(lerp(HW_Hash(cell), HW_Hash(cell+int2(1,0)), u.x),
                lerp(HW_Hash(cell+int2(0,1)), HW_Hash(cell+int2(1,1)), u.x), u.y);
}

// ---- 0.14.0: Revale's visual22-43 crest foam and visual17 normal maps, verbatim (BillboardGate checks them against visual43).
// Tardif's height + upward-facing crest gate, adapted to the actual CPU mesh.
// The previous forward-slope gate painted the broad falling face and exposed
// individual triangles. Anti-alias the narrow height cutoff in screen space.
float HW_CrestFoam(float height, float meshSlope2, float footprint, float cell,
                   float edgeWidth, float slopeFootprint)
{
    // The previous 2.5 cm cap stopped the height threshold widening as more
    // moving surface fitted into a distant pixel. Filter the narrow slope
    // crown as well; otherwise its pow(...,900) gate aliases even when the
    // height edge is smooth. Reduce energy as either footprint widens so the
    // result settles instead of becoming a thick distant white ribbon.
    float aa = max(.006, edgeWidth);
    float crest = smoothstep(.18 - aa, .28 + aa, height) * (.10 / (.10 + .75 * aa));
    float slope = sqrt(max(meshSlope2, 0.0));
    float slopeAa = min(.15, max(.002, slopeFootprint));
    float crown = (1.0 - smoothstep(max(0.0, .012 - .5 * slopeAa),
                                    .075 + .5 * slopeAa, slope))
                * (.075 / (.075 + slopeAa));
    // A projected grid cell can stretch far along a grazing ray. Range times
    // angular cell size misses that stretch, while a screen derivative sees it.
    // A narrow crown sampled by one large triangle will flash as the camera
    // moves even when its pixel-space threshold has a smoothstep edge.
    float projectedCell = max(cell, footprint * 14.0);
    float detail = 1.0 - smoothstep(.07, .24, footprint);
    float geometry = 1.0 - smoothstep(1.2, 4.0, projectedCell);
    return .42 * crest * crown * detail * geometry;
}

// HW_FoamBreakup is below HW_CrestFoamIn. The 0.5.94 crest mask reads that flag.

// ---- 2026-10-23 THE STORM SEA (worlds/StormSea.cs has the why, the sources and the numbers). Owner: "I want it to look like
// [the gif] but only at sea." Set ONLY by Hopeless Water's GPU sea (GpuShader.cs: x U10 m/s, y the drawn wave height's standard
// deviation m (0: no waves drawn), z the active whitecaps' threshold, w the residual foam's); 0 everywhere else, so every
// billboard, lake and river is drawn exactly as before.
static float4 HW_StormIn = float4(0, 0, 0, 0);
// 2026-10-23 THE FOURIER SEA (Hopeless Water's GPU sea only): where its own crests are breaking (the displacement's Jacobian under
// the threshold that makes the breaking share Monahan's active whitecap fraction). The white it leaves fades on Callaghan's
// clock (FftSea.TauWhitecap: 3 s e-folding, longer where the patch is solid). -1 (everywhere else): the active caps come from
// HW_StormScores as before.
static float HW_CrestFoamIn = -1;
// 2026-12-26: how hard the drawn sea is pinched here, in standard deviations of the whole field (FftSea.CrestInv). Read only with the above.
static float HW_CrestScoreIn = 0;
// 2026-12-26 the shore's plunging breaker at this pixel (GpuShader HW_BreakerState): metres seaward of its crest line, its height (0: none), thrown, collapsed
static float4 HW_BreakIn = 0;

// A whitecap is a short-lived patch on a crest, not the entire crest line.
// 0.5.94: on the Fourier sea the patches stretch across the wind, along a typical crest.
// Lakes and rivers (HW_CrestFoamIn still -1) keep the old crown.
float HW_FoamBreakup(float2 p, float t, float packet, float footprint)
{
    float2 parcel = p - float2(t * 2.2, t * .3);
    float packetMask = smoothstep(.24, .60, packet);
    float mask = .5;
    [branch] if (HW_CrestFoamIn < 0.0)
    {
        float2 q = float2(.19 * parcel.x + .11 * parcel.y,
                         -.14 * parcel.x + .23 * parcel.y) + float2(3.7, 11.3);
        float legacyFine = lerp(HW_Noise(q), .5, smoothstep(.06, .20, footprint));
        mask = smoothstep(.33, .67, legacyFine);
    }
    else
    {
        float broadN = HW_Noise(parcel * float2(.23, .09) + float2(3.7, 11.3));
        float fineN = HW_Noise(parcel * float2(.65, .23) + float2(7.2, -2.1));
        float torn = smoothstep(.33, .67, lerp(broadN, fineN, .23));
        float patchN = lerp(smoothstep(.33, .67, broadN), torn, 1.0 - smoothstep(.045, .13, footprint));
        float nearM = lerp(.5, patchN, 1.0 - smoothstep(.10, .22, footprint));
        float broadF = HW_Noise(parcel * float2(.05, .018) + float2(3.7, 11.3));
        float fineF = HW_Noise(parcel * float2(.19, .07) + float2(7.2, -2.1));
        float farM = smoothstep(.28, .74, lerp(broadF, fineF, .40));
        float lod = smoothstep(0.14, 0.32, footprint);
        mask = lerp(nearM, farM, lod);
        float farMean = smoothstep(0.6, 3.5, footprint);
        mask = lerp(mask, 0.5, farMean);
    }
    return packetMask * mask;
}
// 2026-10-23 THE FOURIER SEA'S LEVEL OF DETAIL (Water's GPU sea only; Bruneton, Neyret & Holzschuch 2010, "Real-time realistic
// ocean lighting using seamless transitions from geometry to BRDF"): the slope variance of every wave this pixel's footprint cannot
// show, from the mipmapped slope moments of the Fourier cascades (E[s^2] - E[s]^2) plus the spectrum's tail past them, set by
// Water's pixel shader. It takes the place of the mesh's own unresolved variance (HW_MeshVar), so the same lobe the near sea's
// detail waves leave behind as they fade carries the far sea's waves. -1 (everywhere else): as before.
static float HW_ResidualVarIn = -1;
// 2026-10-24 THE INTERACTION FIELD'S FOAM (Hopeless Water's GPU water only: GpuWake -- wakes, bow waves, downwash, splash rings),
// set by Water's pixel shader before the water's code runs: whitened as the crest foam is. 0 everywhere else.
static float HW_ExtraFoamIn = 0;
// 2026-11-10 Hydro's own program (HW_FLOWMAP): the current at this pixel, world m/s, set by its entry point; 0 everywhere else
static float3 HW_FlowWorldIn = 0;
// the turbulent wake's own cover (GpuWake's long channel), for the 2026-10-25 soft fill. 0 everywhere else.
static float HW_WakeFillIn = 0;
static float HW_WakeCrestIn = 0;
// Aft drift of the bow bubbles, world metres per second (GpuShader). 0 in Hydro.
static float3 HW_WakeFlowWorld = 0;

Texture2D<float4> HW_FoamTex : register(t51);
SamplerState HW_LeanSampler : register(s12); // shared with the GPU sea's LEAN moments
static float HW_SwashPhase = -1.0;             // radians, set from the same clock as OceanShoreState
static float HW_SwashSet = 0.0;                // H2: continuous sin(time * 0.23009711) wave-set envelope (wrap-free)
static float4 HW_ShoreFoamDelta = 0;
static float HW_ShoreLace = 0.5;
static float2 HW_ShoreSmIn = float2(0.0, -1.0); // the shore waves' phase in space at this pixel (GpuShader HW_ShorePhase); y < 0: unknown
static float3 HW_UnfoldW = float3(0, 0, 0);     // from this pixel to where its water rests (m): a breaker's fold
static float HW_ShoreDistIn = -1.0;            // Track 1: tile-baked smoothed shore distance (m) from t113 (<0 fallback to zM)
static float3 HW_ShoreInwardW = float3(0, 0, 0); // Track 1: world-space unit shore-inward vector from t113
static float3 HW_ShoreSlopeW = float3(0, 0, 0);  // Track 1: world-space fine rock gradient (FluidNinja deflection)
static float2 HW_ShoreDirP = float2(1, 0);       // Track 1: shore-inward unit dir in (windS, sideS) plane
static float2 HW_ShoreSlopeP = float2(0, 0);     // Track 1: rock gradient in (windS, sideS) plane
static float HW_WindwardIn = 0.75;               // Track 1: EasyWaterscape windward mask (0=sheltered leeward, 1=exposed windward)
#ifdef HW_GPU_SURFACE
static float HW_WetCover = 1.0;
#endif

bool HW_HasFoamTex()
{
    uint w, h;
    HW_FoamTex.GetDimensions(w, h);
    return w > 0 && h > 0;
}

float HW_FoamMip(float footprint)
{
    return max(0.0, log2(max(footprint * 512.0 / 7.0, 1.0)));
}

float4 HW_FoamTap(float2 uv, float lod, bool textured)
{
    float4 value = 0.5;
    [branch] if (textured)
        value = HW_FoamTex.SampleLevel(HW_LeanSampler, uv, lod);
    else
    {
        float n = HW_Noise(uv * 7.7), m = HW_Noise(uv * float2(17.0, 39.0) + 4.7);
        value = lerp(float4(n, m, m, saturate(1.0 - abs(n - m) * 2.0)), 0.5, smoothstep(5.0, 8.0, lod));
    }
    return value;
}

float4 HW_WakeCellular(float2 p, float2 flow, float t, float footprint, bool textured)
{
    float flowLen2 = dot(flow, flow);
    float2 eddy = float2(0.45 * cos(p.y * 0.17) + 0.25, 0.45 * sin(p.x * 0.17) + 0.12);
    float2 driftFlow = flowLen2 > 1e-4
        ? lerp(eddy, flow * min(1.0, 3.5 * rsqrt(max(flowLen2, 1e-6))), smoothstep(0.04, 0.35, sqrt(flowLen2)))
        : eddy;
    float ph0 = frac(t / 3.2), ph1 = frac(t / 3.2 + 0.5);
    float w0 = 1.0 - abs(2.0 * ph0 - 1.0);
    float2 uv0 = (p - driftFlow * (ph0 * 3.2)) / 7.0;
    float2 q = (p - driftFlow * (ph1 * 3.2)) / 7.0;
    float2 uv1 = float2(0.7986 * q.x - 0.6018 * q.y, 0.6018 * q.x + 0.7986 * q.y) / 1.618 + float2(0.37, 0.71);
    float lod = HW_FoamMip(footprint);
    return lerp(HW_FoamTap(uv1, max(0.0, lod - 0.694), textured), HW_FoamTap(uv0, lod, textured), w0);
}

float HW_WakeErosion(float4 cells, float cover, float footprint)
{
    float dense = smoothstep(0.18, 0.30, cover);
    float mid = smoothstep(0.045, 0.095, cover);
    float rank = lerp(lerp(cells.a, lerp(cells.a, cells.b, 0.25), mid), lerp(cells.r, cells.g, 0.28), dense);
    // Keep cellular lace gaps open even under intense thruster outwash instead of saturating to an opaque white slab.
    float cut = lerp(0.77, 0.42, smoothstep(0.015, 0.55, cover));
    return lerp(smoothstep(cut - 0.09, cut + 0.09, rank), 0.22, smoothstep(1.8, 4.5, footprint));
}

float HW_BowLace(float2 p, float footprint, float4 cells)
{
    // Keep the outer lace distinct from the center wash, but fresh bow foam starts dense.
    float cover = saturate(HW_ExtraFoamIn * (1.0 - smoothstep(0.05, 0.18, HW_WakeFillIn)));
    return 0.85 * saturate(cover / 0.28) * HW_WakeErosion(cells, cover, footprint)
         * (1.0 - smoothstep(0.55, 1.50, footprint));
}

float HW_WakeCrestFoam(float2 p, float footprint, float4 cells)
{
    float cover = HW_WakeCrestIn;
    float patches = HW_WakeErosion(cells, max(cover, HW_WakeFillIn), footprint);
    return 0.19 * smoothstep(0.015, 0.60, cover) * (1.0 - smoothstep(1.3, 5.5, footprint))
         + 0.65 * smoothstep(0.50, 0.97, cover) * lerp(0.28, 1.0, patches) * (1.0 - smoothstep(0.65, 3.0, footprint));
}

float HW_WakeRibbon(float2 p, float footprint, float4 cells)
{
    float fk = HW_WakeFillIn;
    float cover = smoothstep(0.018, 0.32, fk);
    float mask = HW_WakeErosion(cells, fk, footprint);
    float aeration = lerp(0.30, 0.06, smoothstep(0.12, 0.31, fk));
    return 0.62 * cover * lerp(aeration * (0.55 + 0.45 * cells.g), 1.0, mask)
         * (1.0 - smoothstep(2.4, 6.5, footprint));
}

// Preserve the underside's procedural wake masks and Snell-window suppression.
float HW_UnderBowLace(float2 p, float footprint)
{
    float bowFoam = HW_ExtraFoamIn * (1.0 - smoothstep(.05, .18, HW_WakeFillIn));
    float visible = 1.0 - smoothstep(.55, 1.50, footprint);
    if (bowFoam <= .002 || visible <= 0.0) return 0.0;
    float2 bend = float2(HW_Noise(p * .35 + 1.7), HW_Noise(p * .35 - 2.4)) - .5;
    float2 q = p + bend * 1.5;
    float broad = HW_Noise(q * .46 + 7.1);
    float edge = 1.0 - min(saturate(bowFoam), .44);
    float mask = smoothstep(edge - .14, edge + .14, broad);
    float detail = 1.0 - smoothstep(.16, .50, footprint);
    [branch] if (detail > 0.0)
    {
        float fine = HW_Noise(q * 1.10 - 3.7);
        float torn = smoothstep(edge - .16, edge + .16, lerp(broad, fine, .25));
        mask = lerp(mask, torn, detail);
    }
    return .85 * mask * saturate(bowFoam / .28) * visible;
}

float HW_UnderWakeCrestFoam(float2 p, float footprint)
{
    float cover = HW_WakeCrestIn;
    if (cover <= .003) return 0;
    float contrast = 1 - smoothstep(.28, 1.2, footprint);
    float patches = .7;
    [branch] if (contrast > 0)
        patches = lerp(patches, smoothstep(.26, .71, HW_Noise(p * .42 + 13.7)), contrast);
    float ridge = 0.19 * smoothstep(.015, .60, cover);
    float breaking = 0.65 * smoothstep(.50, .97, cover) * lerp(.28, 1, patches);
    return ridge * (1 - smoothstep(1.3, 5.5, footprint))
         + breaking * (1 - smoothstep(.65, 3.0, footprint));
}

float HW_UnderWakeRibbon(float2 p, float footprint)
{
    float cover = smoothstep(.018, .32, HW_WakeFillIn);
    float visible = 1.0 - smoothstep(2.4, 6.5, footprint);
    if (cover < .002 || visible <= 0.0) return 0.0;
    float2 bend = float2(HW_Noise(p * .07 + 2.2), HW_Noise(p * .07 - 3.8)) - .5;
    float2 q = p + bend * 2.5;
    float broad = HW_Noise(q * .13 + 1.4);
    float nearWash = smoothstep(.025, .40, HW_WakeFillIn);
    float edge = lerp(.64, .50, nearWash);
    float mask = smoothstep(edge - .09, edge + .09, broad);
    float detail = 1.0 - smoothstep(.55, 1.8, footprint);
    [branch] if (detail > 0.0)
    {
        float fine = HW_Noise(q * .31 + 4.2);
        float torn = smoothstep(edge - .09, edge + .09, lerp(broad, fine, .22));
        mask = lerp(mask, torn, detail);
    }
    mask = lerp(mask, 0.22, smoothstep(1.8, 4.5, footprint));
    float aeration = lerp(.30, .06, smoothstep(.12, .31, HW_WakeFillIn));
    return .62 * cover * lerp(aeration, 1, mask) * visible;
}

// The crest's height term: 0 below 0.6 sigma over the still water, 1 at 2 sigma (0.5 where no waves are drawn).
float HW_StormHigh(float h, float sigma)
{
    return sigma > 1e-3 ? saturate((h / sigma - 0.6) / 1.4) : 0.5;
}

// Steep-face threads. The angle turns across the water, and each thread breaks along its length, so the white is a curl on the face rather than one set of rails. It is gone once a pixel covers the face, so a high camera does not become a white sheet.
float HW_CurlFoam(float2 p, float steepLen, float h, float footprint)
{
    float gate = saturate((steepLen - 0.06) / 0.16) * saturate((h - 0.35) / 1.1) * (1.0 - smoothstep(8.0, 26.0, footprint));
    [branch] if (gate < 0.03) return 0;
    float ang = HW_Noise(p * 0.018) * 6.2831853;
    float2 axis = float2(cos(ang), sin(ang));
    float along = dot(p, axis);
    float across = dot(p, float2(-axis.y, axis.x));
    float spacing = lerp(0.7, 2.6, HW_Noise(p * 0.04 + 1.7));
    float band = sin(across * spacing);
    float cut = HW_Noise(float2(along * 0.07, across * 0.33) + 4.2);
    float thread = smoothstep(0.58, 0.96, band) * smoothstep(0.32, 0.6, cut);
    return thread * gate * 0.7;
}

// Threads along the mesh slope, in the slope's own frame. A noise angle in the wind frame read as blotches.
float HW_FaceFoam(float2 slope, float3 wpos, float3 t1, float3 t2, float h, float footprint)
{
    float steep = length(slope);
    float gate = saturate((steep - 0.08) / 0.12) * saturate((h - 0.5) / 1.4) * (1.0 - smoothstep(4.0, 16.0, footprint));
    [branch] if (gate < 0.04) return 0;
    float2 down = slope / steep;
    float2 axis = float2(-down.y, down.x);
    float2 q = float2(dot(wpos, t1), dot(wpos, t2));
    float along = dot(q, axis);
    float across = dot(q, down);
    float spacing = lerp(1.6, 4.2, HW_Noise(q * 0.015 + 2.4));
    float band = sin(across * spacing + HW_Noise(q * 0.008) * 2.0);
    float cut = HW_Noise(float2(along * 0.045, across * 0.18) + 6.1);
    float reach = HW_Noise(float2(along * 0.011, 1.7));
    float thread = smoothstep(0.62, 0.94, band) * smoothstep(0.34, 0.62, cut) * smoothstep(0.25, 0.6, reach);
    return thread * gate * 0.62;
}

// Broad broken streaks along the mesh crest. The earlier face threads were too thin to see, and the particle cards read as clouds.
float HW_RidgeFoam(float2 slope, float3 wpos, float3 t1, float3 t2, float h, float footprint)
{
    float steep = length(slope);
    float gate = saturate((steep - 0.05) / 0.10) * saturate((h - 0.8) / 1.6) * (1.0 - smoothstep(10.0, 40.0, footprint));
    [branch] if (gate < 0.04) return 0;
    float2 down = slope / max(steep, 1e-3);
    float2 axis = float2(-down.y, down.x);
    float2 q = float2(dot(wpos, t1), dot(wpos, t2));
    float along = dot(q, axis);
    float across = dot(q, down);
    float spacing = lerp(1.2, 2.4, HW_Noise(q * 0.01 + 3.1));
    float band = abs(frac(across * spacing) - 0.5);
    float thread = 1.0 - smoothstep(0.08, 0.28, band);
    float cut = HW_Noise(float2(along * 0.03, across * 0.1) + 2.2);
    float reach = HW_Noise(float2(along * 0.008, 4.4));
    return thread * smoothstep(0.25, 0.55, cut) * smoothstep(0.15, 0.5, reach) * gate * 0.85;
}

// The round patches were clouds. Stretch the same slope gate along the crest.
float HW_CapSlope(float2 slope, float2 q, float footprint)
{
    float steep = length(slope);
    float gate = saturate((steep - 0.015) / 0.04) * (1.0 - smoothstep(8.0, 40.0, footprint));
    [branch] if (gate < 0.04) return 0;
    float2 down = slope / max(steep, 1e-4);
    float2 axis = float2(-down.y, down.x);
    float along = dot(q, axis);
    float across = dot(q, down);
    float n = HW_Noise(float2(along * 0.07, across * 0.28) + 1.7);
    float n2 = HW_Noise(float2(along * 0.16, across * 0.55) + 8.2);
    float mask = smoothstep(0.52, 0.78, n * 0.6 + n2 * 0.4);
    return mask * saturate(gate * 3.0);
}

// The whitecap scores (StormSea.ActiveScore / ResidualScore, the same arithmetic): x active (a crest breaking now: groups of
// breakers along the crests, high on the wave), y residual (the foam it leaves, drawn out into streaks along the wind from
// Beaufort 7, dense at 9). p: the wind frame (x downwind, m); the foam drifts with the wind's surface current (3 % of U10).
float2 HW_StormScores(float2 p, float h, float t)
{
    float U = HW_StormIn.x;
    float2 q = p - float2(0.03 * U * t, 0);
    float grp = HW_Noise(q * float2(0.010, 0.022) + float2(t * 0.05, 3.7));
    float2 qa = q * float2(0.35, 0.50) + float2(11.3, -t * 0.2);
    float torn = (4 * HW_Noise(qa) + 2 * HW_Noise(qa * 2.03 + 5.7) + HW_Noise(qa * 4.11 - 3.1)) / 7;   // the cap's torn edge, 3 octaves
    float sA = 0.45 * grp + 0.30 * HW_StormHigh(h, HW_StormIn.y) + 0.25 * torn;   // only the crests of a breaking group (wave groups) break
    float streaky = smoothstep(13.9, 20.8, U);
    float2 qs = q * float2(lerp(0.05, 0.010, streaky), lerp(0.08, 0.35, streaky)) + float2(-5.1, 2.3);
    float str = (2 * HW_Noise(qs) + HW_Noise(qs * 2.03 + 1.9)) / 3;
    float lace = 1 - abs(2 * str - 1);                                    // ridges: thin lines along the stretched axis
    float2 qf = q * float2(0.30, 0.80) + float2(2.9, 8.1);
    float fine2 = (2 * HW_Noise(qf) + HW_Noise(qf * 2.07 - 4.3)) / 3;
    float2 qb = q * float2(0.08, 0.20) + float2(7.7, -1.3);
    float brk = HW_Noise(qb);                                            // a streak broken along its length (12 m)
    float sR = 0.55 * lace + 0.25 * brk + 0.20 * fine2;
    return float2(sA, sR);
}

// The breaking face's own white. The 0.5.64 placement: streaks run along this face's crest.
// One wind axis painted every face with the same bands. No screen derivative.
// Keep the long streaks crest-aligned. Blend between fixed orientations:
// rotating world coordinates by the changing per-pixel slope jumps the noise
// phase (especially far from the planet origin) and makes lace crawl.
float2 HW_FaceBands(float2 p, float angle, float midWeight)
{
    float sa, ca;
    sincos(angle, sa, ca);
    float2 q = float2(dot(p, float2(-sa, ca)), dot(p, float2(ca, sa)));
    float broad = HW_Noise(q * float2(0.035, 0.20) + 1.7);
    float mid = broad;
    [branch] if (midWeight > 0.001)
        mid = HW_Noise(q * float2(0.09, 0.55) + 6.4);
    return float2(broad, mid);
}

float HW_FaceLace(float2 slope, float2 p, float t, float u10, float footprint)
{
    float steep = length(slope);
    float gate = smoothstep(0.20, 0.30, steep) *
                 lerp(0.45, 1.0, smoothstep(0.18, 0.55, steep));
    float broadW = 1.0 - smoothstep(8.0, 20.0, footprint);
    if (gate <= 0.0 || broadW <= 0.0) return 0.0;

    float midW = 0.76 * (1.0 - smoothstep(0.45, 2.1, footprint));
    const float axisStep = 0.392699082; // eight undirected crest orientations
    float a = atan2(slope.y, slope.x) / axisStep;
    float lower = floor(a);
    float lo = (lower - 8.0 * floor(lower / 8.0)) * axisStep;
    float hi = lo + axisStep;
    if (hi > 3.0) hi = 0.0;
    // Advect breaking-face lace continuously downwind so wave-face streaks travel with the water
    // instead of staying glued to stationary world coordinates (zero extra taps / branches).
    float driftV = max(0.35, 0.08 * max(u10, 0.0));
    float2 pAdv = p - float2(driftV * t, 0.14 * driftV * t);
    float2 weights = float2(1.0, midW) / (1.0 + midW);
    float2 lace = float2(dot(HW_FaceBands(pAdv, lo, midW), weights),
                         dot(HW_FaceBands(pAdv, hi, midW), weights));
    float edge = clamp(footprint * 0.12, 0.04, 0.12);
    float2 coverage = smoothstep(0.52 - edge, 0.69 + edge, lace);
    return lerp(coverage.x, coverage.y, smoothstep(0.0, 1.0, a - lower)) * gate * broadW;
}

float HW_FaceLace(float2 slope, float2 p, float footprint)
{
    return HW_FaceLace(slope, p, 0.0, 0.0, footprint);
}

// The storm's foam over this pixel (0..1, at the foam's albedo): active caps whole, the residual foam at 60 %; where a pixel covers
// more than a streak's width the pattern gives way to its mean (StormSea.Wa + 0.6 Wr), so the far sea greys, not sparkles.
float HW_StormFoamCover(float2 p, float h, float t, float footprint)
{
    float W = saturate(3.84e-6 * pow(max(HW_StormIn.x, 0), 3.41));          // Monahan & O'Muircheartaigh 1980
    // the noise residual was the foam a crest leaves, drawn when the Fourier field died in a second. The field now keeps
    // that foam (Callaghan). Where it has some, the noise gives way, so the two whites are not stacked. Lakes (no field) unchanged.
    float gap = HW_CrestFoamIn >= 0 ? (1 - saturate(HW_CrestFoamIn)) : 1;
    // the far sea: the Fourier sea's own foam, already filtered to the footprint (HW_CrestFoamIn, mipmapped), keeps its patches
    // at any range and tends to its mean; else Monahan's active fraction
    float far = (HW_CrestFoamIn >= 0 ? HW_CrestFoamIn : .3 * W) + .6 * .7 * W * gap;
    // From altitude a pixel covers many metres and this mean was the whole sea: a pale tiled sheet around the camera.
    // The near water is the look. The mean stays a dusting, and the hand-over starts further out.
    far = min(far, 0.16);
    float toFar = smoothstep(12.0, 64.0, footprint);
    float2 s = 0;
    [branch] if (HW_CrestFoamIn < 0) s = HW_StormScores(p, h, t);   // rc3: the Fourier sea never reads the noise scores (10 noise fields a pixel)
    float active = HW_CrestFoamIn >= 0 ? HW_CrestFoamIn : smoothstep(HW_StormIn.z - .02, HW_StormIn.z + .02, s.x);
    // 2026-11-12 the gale lace (qs stretched to 100 m across) was painting parallel rails in every gap between caps.
    // The Fourier field already keeps the foam a crest leaves. The rails stay for a lake, which has no field.
    float resid = HW_CrestFoamIn >= 0 ? 0 : smoothstep(HW_StormIn.w - .02, HW_StormIn.w + .02, s.y);
    float near = max(active, .6 * resid * gap);
    float cover = lerp(near, far, toFar);
    [branch] if (HW_CrestFoamIn >= 0)
    {
        cover *= HW_FoamBreakup(p, t, 0.72, footprint);
        cover *= smoothstep(0.06, 0.18, cover);
    }
    return cover;
}

// 2026-12-26 THE SEA'S WHITE. rc3 whitened wherever a smooth cover said so, and the cover was wrong in a light wind: slabs. The white now
// sits where the drawn surface itself is pinched (HW_CrestScoreIn: the Fourier field's compression in standard deviations, down to the
// finest cascade), so a cap is as narrow as its crest and runs along it. Behind it the simulated foam (HW_CrestFoamIn) leaves thin veins.
// Off-white and see-through: bubbles a few centimetres deep, not paint. x: opacity, y: how thick (its brightness).
float2 HW_CrestLace(float2 p, float t, float score, float resid, float u10, float footprint, bool textured)
{
    // the level a crest must pass: 0.6 % of the sea at 5 m/s, 2.5 % at 8, 7 % at 12 and up (a visible cap is wider than Monahan's)
    float level = max(1.55, 3.30 - 0.150 * u10);
    // a wider pixel sees a smoother field: lower the level with it, so far caps stay instead of stopping at a ring round the camera
    level *= lerp(1.0, 0.62, smoothstep(0.25, 5.0, footprint));
    float group = HW_Noise(p * float2(0.021, 0.034) + float2(-0.012 * u10 * t * 0.034, 5.3)) - 0.5;    // breakers come in sets: moves the level, draws no edge
    level -= 0.55 * group;
    // the foam a crest leaves spreads round it: it starts a little under the level, thin, and only the hardest pinch is white. A hard start drew
    // white specks a hand wide, scattered like paper.
    float crest = smoothstep(level - 0.55, level + 1.45, score);
    float trail = saturate(resid * 2.2) * smoothstep(3.5, 7.0, u10);
    float2 outv = 0.0;
    [branch] if (crest + trail > 0.01)
    {
        float2 q = p - float2(max(0.12, 0.03 * u10) * t, 0.05 * t);
        float lod = max(0.0, log2(max(footprint * 512.0 / 4.2, 1.0)) - 0.6);
        float4 a = HW_FoamTap(float2(0.951 * q.x - 0.309 * q.y, 0.309 * q.x + 0.951 * q.y) * float2(0.34, 0.52), lod + 1.0, textured);
        float4 b = HW_FoamTap(float2(0.829 * q.x + 0.559 * q.y, -0.559 * q.x + 0.829 * q.y) * float2(0.93, 1.37) + 0.37, lod + 2.4, textured);
        float vein = 0.58 * a.a + 0.42 * b.a;
        float w = lerp(0.07, 0.30, smoothstep(0.03, 0.8, footprint));
        float cutC = lerp(0.74, 0.10, crest), cutT = lerp(0.97, 0.66, trail);
        float body = smoothstep(cutC - 1.6 * w, cutC + 1.6 * w, vein) * smoothstep(0.02, 0.55, crest);
        float vane = smoothstep(cutT - 0.5 * w, cutT + w, vein) * smoothstep(0.0, 0.12, trail);
        outv.x = max(body * lerp(0.16, 0.74, crest), vane * 0.30);
        // a fresh breeze's caps are thin and see-through; the white ones belong to a stiff wind (Monahan: 0.3 % of the sea at 7 m/s, 1.4 % at 11)
        float stiff = smoothstep(5.5, 11.5, u10);
        outv.x *= lerp(0.30, 1.0, stiff);
        outv.y = lerp(0.45, 1.0, stiff) * body * smoothstep(0.1, 0.9, crest) * lerp(0.55, 1.0, b.r);
    }
    return outv;
}

// The painted turquoise on crest tops is out. It was a flat transmission colour (0.02, 0.30, 0.26) added on the
// high faces, and it read as a light-blue slab. A crest is the sun's specular lobe, already in the pixel.
float3 HW_StormCrestLight(float h, float3 V, float3 L, float3 N, float shadow)
{
    return (h + dot(V, L) + dot(N, N) + shadow) * 0;
}

// Two authored normal maps occupy the left and right halves of the water material's
// one texture slot. The alpha remains in the atlas for compatibility, but surface
// foam no longer samples it because its mirrored tiling was visible in game.
// Wake sprites keep their original material and texture.
float2 HW_AtlasUv(float2 uv, float halfIndex)
{
    // 16 texels of replicated/wrapped gutter around each 480-texel tile keep
    // bilinear filtering and the first five mip levels off the neighbouring map.
    float2 tile = (16.0 + saturate(uv) * 480.0) / 512.0;
    return float2((tile.x + halfIndex) * .5, tile.y);
}

float2 HW_ScrollNormals(float2 parcel, float footprint, float t, bool windAdvected, float u10, float2 gMesh, float windAmp)
{
    float2 a = parcel, b = parcel;
    float2 ta = float2(.023, -.016) * t, tb = float2(-.014, -.022) * t;
    if (windAdvected)
    {
        float drift = t * lerp(0.18, 0.52, saturate(u10 / 12.0));
        float2 q = parcel + gMesh * 0.32;
        a = q - float2(0.8988, 0.4384) * drift;
        b = q - float2(0.8988, -0.4384) * drift;
        ta = tb = 0;
    }
    float2 uvA = frac(a * .32 + ta);
    float2 uvB = frac(float2(.82 * b.x - .57 * b.y, .57 * b.x + .82 * b.y) * .21 + tb + float2(.37, .19));
    bool fine = windAdvected || HW_CrestFoamIn >= 0.0;
    float fadeB = 1.0 - smoothstep(.12, .48, footprint);
    float fadeA = fine ? 1.0 - smoothstep(.08, .30, footprint) : fadeB;
    float lodA = clamp(log2(max(footprint * .32 * 480.0, 1.0)), 0.0, 5.0);
    float lodB = fine ? clamp(log2(max(footprint * .21 * 480.0, 1.0)) + .5, 0.0, 5.0) : lodA;

    float2 slope = 0;
    [branch] if (fadeA > 0.0)
    {
        float3 nA = TextureAtlas.SampleLevel(LinearSampler, HW_AtlasUv(uvA, 0.0), lodA).rgb * 2.0 - 1.0;
        slope += fadeA * nA.xy / max(nA.z, .45);
    }
    [branch] if (fadeB > 0.0)
    {
        float3 nB = TextureAtlas.SampleLevel(LinearSampler, HW_AtlasUv(uvB, 1.0), lodB).rgb * 2.0 - 1.0;
        float2 slopeB = windAdvected ? float2(.82 * nB.x + .57 * nB.y, -.57 * nB.x + .82 * nB.y) : nB.xy;
        slope += fadeB * slopeB / max(nB.z, .45);
    }
    // rc3: on the Fourier sea two more octaves of the same maps -- 0.9 m capillaries by the eye, 13 m chop that keeps mid-range faces
    // faceted -- each gone before a pixel covers it. Cox-Munk's slope at this wind sets the gain; under 4 m/s nothing changes.
    float seaWind = windAdvected && HW_CrestFoamIn >= 0.0 ? smoothstep(3.0, 9.0, u10) : 0.0;
    [branch] if (seaWind > 0.0)
    {
        float fadeC = 1.0 - smoothstep(.03, .13, footprint), fadeD = 1.0 - smoothstep(.40, 1.6, footprint);
        [branch] if (fadeC > 0.0)
        {
            float3 nC = TextureAtlas.SampleLevel(LinearSampler, HW_AtlasUv(frac(float2(.94 * a.x + .34 * a.y, -.34 * a.x + .94 * a.y) * 1.13), 1.0),
                clamp(log2(max(footprint * 1.13 * 480.0, 1.0)) - .5, 0.0, 5.0)).rgb * 2.0 - 1.0;
            slope += (0.70 * seaWind * fadeC) * float2(.94 * nC.x - .34 * nC.y, .34 * nC.x + .94 * nC.y) / max(nC.z, .45);
        }
        [branch] if (fadeD > 0.0)
        {
            float3 nD = TextureAtlas.SampleLevel(LinearSampler, HW_AtlasUv(frac(b * float2(.082, .067) + float2(.61, .23)), 0.0),
                clamp(log2(max(footprint * .075 * 480.0, 1.0)) - .9, 0.0, 5.0)).rgb * 2.0 - 1.0;
            slope += (1.30 * seaWind * fadeD) * nD.xy / max(nD.z, .45);
        }
    }
    return (windAdvected ? lerp(.21, .46, seaWind) * windAmp : .14 * (u10 > 0 ? lerp(0.12, 1.0, smoothstep(0.35, 3.2, u10)) : 1.0)) * slope;
}

float2 HW_ScrollNormals(float2 parcel, float footprint, float t)
{
    return HW_ScrollNormals(parcel, footprint, t, false, 0, 0, 0);
}
#ifdef HW_FLOWMAP
// 2026-11-10 HYDRO'S FLOWING WATER (HW_FLOWMAP, only Hydro's own program defines it -- task #109, Overlord: "make a separate one to make
// Hydro look right"): the detail waves for one parcel position pp, as the inline code below draws them for p
void HW_DetailWavesAt(float2 pp, float t, float footprint, float share, float windAmp, float calm01, float3 windS, float3 sideS, float3 t1, float3 t2,
                      inout float s, inout float2 g, inout float crest, inout float crestWeight, inout float pixelVar, inout float packet)
{
    packet = .5;                                     // read again only by HW_FoamBreakup, under crest foam, which is 0 past 0.24 m
    [branch] if (footprint * 10 < HW_DETAIL[0].x)
    {
    packet = HW_Noise(pp * .052 + float2(t * .013, -t * .008));
    float detailShift = (packet - .5) * 1.4;
    s *= lerp(.72, 1.20, packet);
    [unroll] for (int i = 0; i < 8; i++)
    {
        float lambda = HW_DETAIL[i].x;
        float vis = smoothstep(10 * footprint, 20 * footprint, lambda);
        float k = 6.2831853 / lambda;
        float omega = sqrt(HW_G * k + HW_Ltension * k * k * k);
        float2 d = float2(cos(HW_DETAIL[i].y), sin(HW_DETAIL[i].y));
        float sp, cp;
        sincos(k * dot(d, pp) - omega * t + HW_DETAIL[i].z + detailShift * (.70 - .04 * i), sp, cp);
        float fold = max(0.35, 1.0 - HW_GERSTNER * s * sp);
        float lakeCalm = step(0.5, HW_BodyIdIn) * (1.0 - calm01);
        float longDamp = lerp(1.0, 1.0 - smoothstep(1.8, 5.0, lambda), lakeCalm);
        float2 gs = vis * longDamp * (s * cp / fold) * d;
        float3 gW = windS * gs.x + sideS * gs.y;
        g += float2(dot(gW, t1), dot(gW, t2));
        crest += vis * longDamp * saturate(sp);
        crestWeight += vis * longDamp;
        pixelVar += (1 - vis * vis) * share * windAmp * windAmp * 2.1025;
    }
    }
    else pixelVar += 8 * share * windAmp * windAmp * 2.1025;   // the far path: every wave's vis is 0, all its slope is variance
}
#endif

// 0.14.0: kept for LIQUID METHANE only (its froth rafts, assets/make_methane_texture.py; the owner's "custom textures"). Water
// and the bloom lost this broad surface foam with Revale's visual21 (rejected in game as static repeating white).
// Visual7 (Revale, 2026-10-18): the foam's look is a texture -- Revale's original sea-froth mask (assets/RevaleFoam.DDS,
// 512 x 512 BC3, ten mips, coverage in alpha), bound as the water material's own texture (TextureAtlas, t0). Two
// explicitly mip-filtered reads at different orientations and scales, in mirrored coordinates (the tile's edges are
// not assumed to match); the world-pixel footprint picks the mip.
float HW_SurfaceFroth(float2 parcel, float footprint)
{
    float2 uv=parcel*.26;
    float2 a=abs(frac(uv*.5)*2-1);
    float2 rotated=float2(.8*uv.x-.6*uv.y,.6*uv.x+.8*uv.y)*1.61+float2(.31,.73);
    float2 b=abs(frac(rotated*.5)*2-1);
    float lod=max(0,log2(max(footprint*.26*512,1)));
    float fa=TextureAtlas.SampleLevel(LinearSampler,a,lod).a;
    float fb=TextureAtlas.SampleLevel(LinearSampler,b,lod+.687).a;
    return saturate(.65*fa+.35*fb);
}

float HW_Foam(float2 p, float z, float slope, float crest, float footprint, float t)
{
    float visibility = saturate(1 - footprint / 2.0);
    // Orbital motion uses the same directions, phases and dispersion as surface detail.
    // Foam texture moves with water parcels; formation follows the visible crest signal.
    float2 orbital=0;
    [unroll] for(int j=0;j<3;j++) {
        float k=6.2831853/HW_DETAIL[j].x;
        float2 d=float2(cos(HW_DETAIL[j].y),sin(HW_DETAIL[j].y));
        float omega=sqrt(HW_G*k+HW_Ltension*k*k*k);
        orbital+=d*(.09*cos(k*dot(d,p)-omega*t+HW_DETAIL[j].z));
    }
    float2 parcel=p-orbital;
    float froth=HW_SurfaceFroth(parcel,footprint);
    float breakup=HW_Noise(parcel*.83+17);
    float broken=smoothstep(.3,.68,breakup);
    float breaking=smoothstep(.35,.62,crest);
    float contact=(1-smoothstep(.025,.32,z))*broken*froth*(.12+.88*breaking);
    float whitecap=smoothstep(.08,.24,slope)*breaking*broken*froth*smoothstep(.3,1.2,z);
    return saturate((.85*contact+.95*whitecap)*visibility);
}

// Caustic filaments: smoothly warped interference, not crossed sine stripes.
// Narrow bright ridges widen with pixel footprint and fade when unresolved.
float HW_CausticField(float2 q, float t)
{
    float2 warp = float2(HW_Noise(q*.31 + t*.035), HW_Noise(q*.27 - t*.029 + 13.7)) - .5;
    q += warp * 3.0;
    return (sin(q.x + t * .43) + sin(q.y - t * .37)
          + .7 * sin(q.x * .61 + q.y * .79 + t * .19)) / 2.7;
}

// 0.14.0: Revale's visual35-43 receiver caustics, verbatim: a 50 m bed and 60 m view reach, separate sun and eye paths scaled
// by /hydro attenuation, and the dominant swell's local phase (the carrier, Effects.DrawCaustics) moving and focusing them.
#include "GridWaterMask.hlsli"

float4 HW_ReceiverCaustics(VsOut vertex)
{
#if defined(SOFT_PARTICLE) && !defined(OIT)
    BillboardData bd = BillboardBuffer[vertex.index];
    float rawDepth = Depth[vertex.position.xy].r;
    float sceneZ = linearize_depth(rawDepth, frame_.Environment.projection_matrix);
    float planeZ = linearize_depth(vertex.position.z, frame_.Environment.projection_matrix);
    float3 receiver = vertex.wposition * (sceneZ / min(planeZ, -1e-4));
    float range = length(receiver);
    float3 up = normalize(bd.normal);
    float submerged = bd.Color.a - dot(receiver, up);
    float3 L = -frame_.Light.directionalLightVec;
    float sunHeight = dot(up, L);
    float3 dx = ddx(receiver), dy = ddy(receiver);
    float3 crossN = cross(dx, dy);
    float3 normal = crossN * rsqrt(max(dot(crossN, crossN), 1e-12));
    normal *= dot(normal, -receiver) >= 0 ? 1 : -1;
    float pixelSize = max(length(dx), length(dy));
    if (HW_DrySurface(receiver)) return 0;
    // All derivatives before discard. Sky, air, unlit deep receivers and depth-edge
    // quads contribute nothing. Range/depth bounds keep this local and restrained.
    float3 phaseUp = HW_UnpackUp(bd.reflective);
    float3 a, b; HW_Frame(phaseUp, a, b);
    // Trace back toward the light along its refracted underwater direction.
    float3 refracted = refract(-L, up, 1.0 / HW_N);
    float3 surfacePoint = receiver - refracted * (submerged / max(-dot(refracted, up), .2));
    float3 world = HW_LocalWorldPos(surfacePoint);
    float2 q = float2(dot(world, a), dot(world, b)) * 2.2;
    // The host supplies the dominant CPU swell's local phase and tangent
    // direction at the eye. Deform the projected filaments with that travelling
    // crest instead of scrolling an unrelated pattern across the receiver.
    float waveK = max(0, vertex.texcoord.x);
    float2 waveDir = float2(cos(bd.Color.g), sin(bd.Color.g));
    float wavePhase = waveK * dot(surfacePoint, a * waveDir.x + b * waveDir.y) + bd.Color.b;
    float waveSlope = bd.SoftParticleDistanceScale * waveK * cos(wavePhase);
    float waveFocus = saturate(bd.SoftParticleDistanceScale * waveK * 10.0);
    // First-order Snell deflection by the travelling surface normal: the
    // projected offset grows with receiver depth. A small phase term retains
    // motion in very shallow water where the ray path is short.
    q += waveDir * (2.1 * min(submerged, 24.0) * waveSlope
                    + .85 * sin(wavePhase) * waveFocus);
    float field = HW_CausticField(q, 0.0);
    // Depth defocus broadens the light smoothly instead of painting hard outlines.
    float baseWidth = .12 + .008 * min(submerged, 35);
    float width = max(baseWidth, fwidth(field));
    float modulation = HW_Noise(q*.43 + float2(0.0, 7.3));
    clip(rawDepth - 1e-7);
    clip(min(min(submerged - .08, 50 - submerged), 60 - range));
    float lines = exp2(-2 * field*field / (width*width)) * (.10 / width)
                * smoothstep(.25, .75, modulation);
    float fade = smoothstep(.05, .5, bd.Color.a) * (1 - smoothstep(48, 60, bd.Color.a))
               * (1 - smoothstep(38, 60, range)) * (1 - smoothstep(34, 50, submerged))
               * (1 - smoothstep(.15, .65, pixelSize));
    float light = smoothstep(.08, .35, sunHeight) * saturate(dot(normal, L));
    // Additive illumination approximation: no scene-colour read or material albedo.
    // Treat downwelling sun and the receiver-to-eye path separately. The previous
    // coefficients and hard 18 m fade made even a visibly sunlit 26 m bed go dark.
    // This is an art-directed lake-water approximation, not a measured Jerlov type.
    // Low-energy, near-neutral addition. Strong differential extinction made v1
    // cyan even in shallow water; this is a restrained artistic approximation.
    float directLoss = clamp(bd.Color.r, .2, 2.0);
    float3 sigC = HW_SpectralSigma(submerged);
    float3 attenuation = exp(-sigC * (submerged * directLoss) - sigC * 0.85 * (range * directLoss));
    // Moving surface curvature gates the already broken-up caustic network.
    // A quiet/no-wave lake keeps the old neutral lighting; live swells now
    // visibly concentrate and release filaments as crests pass over them.
    float crest = smoothstep(-.35, .75, sin(wavePhase + .55 * (modulation - .5)));
    float focusing = lerp(1.0, .28 + 1.05 * crest, waveFocus);
    float3 rgb = lines * fade * light * focusing * .018 * attenuation
               * frame_.Light.directionalLightColor * frame_.Light.directionalLightDiffuseFactor;
    return float4(rgb, 0);
#else
    return 0; // Never sample an unbound depth slot (e.g. AdditiveTop).
#endif
}

#ifdef HW_PS_SHADOW
SamplerComparisonState HW_ShadowSampler : register(s14);
// The sun's shadow per PIXEL (0.8.2). The game binds the cascades to the billboard pass's vertex stage only,
// so a billboard's shadow was one unfiltered, unbiased tap per corner, blended across the triangle: on
// water a metre over its bed that flips lit/dark corner by corner and draws the triangles as a patchwork
// (the owner's video, 2026-10-18). Hydro also binds the cascades to the pixel stage (Pixels.BindShadow), so:
//   - taken at the pixel, not the corner;
//   - lifted toward the sun, clear of the ground just under the surface: the bed cannot shade the water
//     over it, and the map's error near a flat receiver is about a texel / tan(sun elevation); trees,
//     hills and grids taller than the lift still shade it;
//   - 8 Poisson taps over 1.5 texels, so an edge is a gradient and not a staircase.
static const float HW_SHADOW_LIFT_TEXELS = 2.0;        // CHOSEN
static const float HW_SHADOW_LIFT_MIN = 0.5;           // m, CHOSEN
static const float HW_SHADOW_LIFT_MAX = 30.0;          // m, CHOSEN
float HW_Shadow(float3 p, float3 up, float3 L)
{
    float distance = length(p);
    float3 lpos;
    int ci = CalculateCascadeIndexFromSplitAndSkipInvalid(distance, p, lpos);
    if (ci >= csm_.CascadeCount) return 1;
    matrix M = csm_.CascadeMatrix[ci];
    float perM = max(length(float3(M[0][0], M[1][0], M[2][0])), 1e-9);
    float texel = csm_.ResolutionInv / perM;                       // metres a texel covers
    float sinE = max(dot(L, up), 0.05);
    float lift = clamp(HW_SHADOW_LIFT_TEXELS * texel / sinE, HW_SHADOW_LIFT_MIN, HW_SHADOW_LIFT_MAX);
    lpos = WorldToShadowmap(p + L * lift, M);
    if (any(lpos.xy != saturate(lpos.xy))) return 1;
    float r = 1.5 * csm_.ResolutionInv, s = 0;
    [unroll] for (uint k = 0; k < 8; k++)
        s += CSM.SampleCmpLevelZero(HW_ShadowSampler, float3(lpos.xy + r * PoissonSamplesArray[k], ci), lpos.z);
    return s / 8;
}
#endif

// Cinema-grade capillary rain: two staggered, cycle-indexed layers. Drops never repeat a cell
// coordinate across consecutive lives. Returns a finite slope; exact (0,0) when rain <= 0.
static const float HW_RAIN_VAR = 0.0065;             // distant specular softening when rings are below the footprint
float2 HW_RainLayer(float2 p, float t, float rain, float vis, float cellSize, float lifeMin, float lifeMax, float wave, float speedMin, float speedMax, int2 seedA, int2 seedB)
{
    float2 g = 0;
    if (vis <= 0 || rain <= 0) return g;
    int2 c0 = (int2)floor(p / cellSize);
    float maxR = cellSize * 0.85;
    // 2026-10-25 [loop], not [unroll]: unrolled nine cells cost a third of the billboard shader's compile
    [loop] for (int dy = -1; dy <= 1; dy++)
    [loop] for (int dx = -1; dx <= 1; dx++)
    {
        int2 cell = c0 + int2(dx, dy);
        float cellPhase = HW_Hash(cell + seedA);
        float cellLife = lerp(lifeMin, lifeMax, HW_Hash(cell + seedB));
        cellLife = max(cellLife, 1e-3);
        float cycRaw = t / cellLife + cellPhase * 11.37;
        int cyc = (int)floor(cycRaw);
        float age01 = frac(cycRaw);
        int2 key = cell + int2(cyc * 127, cyc * 311);
        float hProb = HW_Hash(key);
        float dropGate = smoothstep(hProb, hProb + 0.08, rain);
        if (dropGate <= 0) continue;
        float2 hOff = float2(HW_Hash(key + int2(37, 11)), HW_Hash(key + int2(-23, 71)));
        float2 centre = ((float2)cell + lerp(0.18, 0.82, hOff)) * cellSize;
        float2 d = p - centre;
        float r = length(d);
        float clip = 1.0 - smoothstep(maxR * 0.55, maxR, r);
        if (clip <= 0) continue;
        float birth = smoothstep(0.0, 0.07, age01);
        float decay = pow(saturate(1.0 - age01), 1.45);
        float amp = lerp(0.55, 1.20, HW_Hash(key + int2(19, 7)));
        float speed = lerp(speedMin, speedMax, HW_Hash(key + int2(5, 41)));
        float age = age01 * cellLife;
        float front = age * speed;
        float x = (r - front) / max(wave, 1e-4);
        float env = exp(-0.35 * x * x);
        env *= x <= 0.5 ? 1.0 : exp(-2.4 * (x - 0.5) * (x - 0.5));
        float rings = sin(6.2831853 * x)
            + 0.42 * sin(6.2831853 * (x + 1.05)) * exp(-0.35 * (x + 1.05) * (x + 1.05))
            + 0.18 * sin(6.2831853 * (x + 2.10)) * exp(-0.55 * (x + 2.10) * (x + 2.10));
        float dimple = 0;
        if (age01 < 0.14)
        {
            float da = 1.0 - age01 / 0.14;
            dimple = -da * (r / (r + 0.012)) * exp(-r / 0.018);
        }
        float mag = (0.32 * rings * env + 0.22 * dimple) * birth * decay * clip * vis * amp * dropGate;
        g += mag * d / (r + 0.012);
    }
    return g;
}
float2 HW_RainRings(float2 p, float t, float rain, float footprint)
{
    float2 g = 0;
    if (rain <= 0) return g;
    float visA = 1.0 - smoothstep(0.006, 0.018, footprint);
    float visB = 1.0 - smoothstep(0.012, 0.030, footprint);
    g += HW_RainLayer(p, t, rain, visA, 0.36, 0.68, 0.95, 0.032, 0.24, 0.34, int2(17, 91), int2(-41, 23));
    float2x2 rot = float2x2(0.7986, -0.6018, 0.6018, 0.7986);
    float2 pB = mul(rot, p);
    float2 gB = HW_RainLayer(pB, t, rain, visB, 0.78, 0.90, 1.30, 0.052, 0.30, 0.44, int2(53, -11), int2(8, 101));
    g += mul(transpose(rot), gB);
    return g;
}

// Same rule as the patched engine fog (FogShader): per channel under water when the density carries
// Hopeless Hydro's tag and the fog is water-coloured; otherwise the game's scalar fog. (Revale's visual9.)
float3 HW_UnderFogSpectrum(float density)
{
    float tag = frac(density * 1000.0);
    float3 c = frame_.Fog.color;
    float vs = frame_.Fog.sky * 1073741824.0, rs = round(vs), ks = (rs - 1017) / 31;
    bool skyMark = abs(vs - rs) < 0.01 && rs >= 1017 && abs((rs - 1017) - 31 * round(ks)) < 0.5;
    bool blue = abs(tag - 0.0371) < 0.002 || abs(tag - 0.0471) < 0.002 || abs(tag - 0.0571) < 0.002 || abs(tag - 0.0871) < 0.002;
    bool green = abs(tag - 0.0671) < 0.002 || abs(tag - 0.0971) < 0.002, brown = abs(tag - 0.0771) < 0.002 || abs(tag - 0.1071) < 0.002;
    bool eutrophic = abs(tag - 0.1171) < 0.002 || abs(tag - 0.1271) < 0.002;
    // Same class rules as FogShader: blue, coastal green (raw sigma lerp then normalize), eutrophic (0.1171/0.1271), brown.
    bool water = (blue && (c.r < 0.5 * c.g || skyMark)) || ((green || brown || eutrophic) && skyMark);
    if (!water) return float3(1.0, 1.0, 1.0);
    if (eutrophic) return HW_SIG_EUTRO / max(HW_SIG_EUTRO.g, 1e-6);
    if (brown) return float3(1.59, 1.0, 1.71);
    float depthM = max(0.0, (frame_.Fog.mult - 1.0) / 1e-5);
    float3 sigma = lerp(HW_SIG_COAST, HW_SIG_DEEP, smoothstep(12.0, 60.0, depthM));
    return sigma / max(sigma.g, 1e-6);
}
bool HW_UnderIsWater(float density) { float3 s = HW_UnderFogSpectrum(density); return s.r != 1.0 || s.b != 1.0; }

// 2026-10-31: the water's fog colour exactly as the patched engine fog uses it (worlds/FogShader): the plugin sends it divided by
// FogShader.FogGain (the engine passes the colour as bytes read as sRGB), and it is brighter looking up, darker looking down
// (FogShader.Gradient: measured underwater radiance, Tyler 1960 -- zenith x30 / nadir 1/6.6 of the level for clear and brown water;
// green water's x10 / 1/3 UNSOURCED bridges). OpticsCheck keeps these equal.
static const float HW_FOG_GAIN_W = 8.0;
static const float HW_FOG_UP = 30.0, HW_FOG_DOWN = 6.6, HW_FOG_UP_GREEN = 10.0, HW_FOG_DOWN_GREEN = 3.0;
float HW_FogGradient(float s)
{
    s = clamp(s, -1.0, 1.0);
    bool green = abs(HW_UnderFogSpectrum(frame_.Fog.density).r - 1.97) < 0.01;
    return s >= 0 ? pow(green ? HW_FOG_UP_GREEN : HW_FOG_UP, s) : pow(green ? HW_FOG_DOWN_GREEN : HW_FOG_DOWN, s);
}
float HW_MoteZenith(float s) { return min(HW_FogGradient(s), 2.0); }
float HW_HG(float mu, float g)
{
    float g2 = g * g;
    return (1.0 - g2) / max(pow(max(1.0 + g2 - 2.0 * g * mu, 1e-4), 1.5), 1e-4);
}
float3 HW_WaterColumnExtra(float3 dirWorld, float3 upW)
{
    float lu = length(upW);
    if (lu < 1e-4) return 0;
    float3 up = upW / lu;
    float3 V = length(dirWorld) > 1e-4 ? dirWorld / length(dirWorld) : up;
    float3 L = -frame_.Light.directionalLightVec;
    float sunElev = dot(L, up);
    float sunVis = saturate(sunElev);
    float cloudCov = saturate(HW_CloudCovIn);
    float depth = max(0.0, (frame_.Fog.mult - 1.0) / 1e-5);
    float3 sigma = lerp(HW_SIG_COAST, HW_SIG_DEEP, smoothstep(12.0, 60.0, depth));
    float3 sunColor = frame_.Light.directionalLightColor * max(frame_.Light.directionalLightDiffuseFactor, 0.5);
    float3 trans = exp(-sigma * depth);
    float3 glow = sunColor * trans * HW_HG(dot(V, L), 0.65) * sunVis * (1.0 - 0.5 * cloudCov) * 0.018;
    return glow * saturate(1.1 - 1.4 * max(dot(V, up), 0));
}
float3 HW_WaterFogColour(float3 dirWorld, float3 upW)
{
    float3 c = frame_.Fog.color;
    if (!HW_UnderIsWater(frame_.Fog.density)) return c;
    float l = length(dirWorld), lu = length(upW);
    float s = l > 1e-4 && lu > 1e-4 ? dot(dirWorld / l, upW / lu) : 0.0;
    float3 fog = c * HW_FOG_GAIN_W * HW_FogGradient(s) + HW_WaterColumnExtra(dirWorld, upW);
    return min(max(fog, 0), 48.0);
}
float HW_CloudHash(float2 p)
{
    return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453);
}
float HW_CloudNoise(float2 p)
{
    float2 i = floor(p), f = frac(p);
    float2 u = f * f * (3.0 - 2.0 * f);
    float a = HW_CloudHash(i), b = HW_CloudHash(i + float2(1, 0));
    float c = HW_CloudHash(i + float2(0, 1)), d = HW_CloudHash(i + float2(1, 1));
    return lerp(lerp(a, b, u.x), lerp(c, d, u.x), u.y);
}
void HW_LoadWave4()
{
#ifndef HW_GPU_SURFACE
    HW_CSNear = HW_W4CSNear; HW_CSFar = HW_W4CSFar; HW_CSSun = HW_W4CSSun;
    HW_CSE1 = HW_W4CSE1; HW_CSE2 = HW_W4CSE2; HW_CSPlanet = HW_W4CSPlanet;
    HW_HiZ = HW_W4HiZ; HW_W4S = HW_W4Flags; HW_Moon4 = HW_W4Moon; HW_Night4 = HW_W4Night;
    HW_PhaseAnchorIn = HW_W4PhaseAnchor;
#endif
}
float HW_OctaSignNotZero(float x) { return x < 0.0 ? -1.0 : 1.0; }
// The inverse of RevaleWeather SkyCloudOcta.hlsl OctaDecode (world-space +Y pole); HW_OctaDecode below is that function verbatim and
// Wave15Warp round-trips both through a real texture. t100 is world space: no cubemap X flip is applied to what is sampled with it.
float2 HW_OctaEncode(float3 dir)
{
    float l1 = abs(dir.x) + abs(dir.y) + abs(dir.z);
    if (!(l1 > 0.0)) return float2(0.5, 0.5);
    float x = dir.x / l1, z = dir.z / l1;
    if (dir.y < 0.0)
    {
        float foldedX = (1.0 - abs(z)) * HW_OctaSignNotZero(x);
        z = (1.0 - abs(x)) * HW_OctaSignNotZero(z);
        x = foldedX;
    }
    return float2(x * 0.5 + 0.5, z * 0.5 + 0.5);
}
float3 HW_OctaDecode(float2 uv)
{
    float x = uv.x * 2.0 - 1.0;
    float z = uv.y * 2.0 - 1.0;
    float y = 1.0 - abs(x) - abs(z);
    if (y < 0.0)
    {
        float foldedX = (1.0 - abs(z)) * HW_OctaSignNotZero(x);
        z = (1.0 - abs(x)) * HW_OctaSignNotZero(z);
        x = foldedX;
    }
    float3 v = float3(x, y, z);
    float lenSq = dot(v, v);
    return lenSq > 1e-6 ? v * rsqrt(lenSq) : float3(0.0, 1.0, 0.0);
}
float3 HW_ReadOctaEnv(float3 dir, float mip)
{
    float ls = dot(dir, dir);
    float3 n = ls > 1e-6 ? dir * rsqrt(ls) : float3(0, 1, 0);
    return min(max(HW_SkyCloudOcta.SampleLevel(LinearSampler, HW_OctaEncode(n), mip).rgb, 0.0), 64.0);
}

float3 HW_SampleOctaEnvMip(float3 dir, float mip)
{
    if (HW_W4S.y < 0.5) return 0;
    uint w, h, levels;
    HW_SkyCloudOcta.GetDimensions(0, w, h, levels);
    if (w == 0 || h == 0) return 0;
    return HW_ReadOctaEnv(dir, min(mip, max((float)levels - 1.0, 0.0)));
}

float3 HW_SampleOctaEnv(float3 dir) { return HW_SampleOctaEnvMip(dir, 0.0); }

// Track 3 (EasyWaterscape): cheap 2D swirly current breakup + travelling wind-gust roughness patches
// to break high-altitude ocean tiling repetition (explicitly 2D for perf; M9 early-out on near pixels;
// gated off on calm inland lakes to preserve v0.2.27 RainLight fixes).
float2 HW_MacroSurfaceLife(float2 p, float t, float u10, float calm01, float footprint, out float gustVar)
{
    gustVar = 0.0;
    if (footprint <= 0.04) return float2(0.0, 0.0);
    float windW = smoothstep(0.35, 3.2, u10) * calm01;
    if (windW <= 0.01) return float2(0.0, 0.0);
    // Swirly 2D current curl (non-repeating macro eddies at ~55-140 m wavelength)
    float2 qCurr = p * 0.011 + float2(-t * 0.018, t * 0.011);
    float c0 = HW_Noise(qCurr);
    float cx = HW_Noise(qCurr + float2(0.12, 0.0));
    float cy = HW_Noise(qCurr + float2(0.0, 0.12));
    float2 curl = float2(cy - c0, -(cx - c0));
    // Travelling wind-gust patches advecting downwind (modulate micro-roughness across 45-160 m bands)
    float2 qGust = float2(p.x * 0.0085 - t * lerp(0.03, 0.11, saturate(u10 / 16.0)), p.y * 0.021 + t * 0.012);
    float g0 = HW_Noise(qGust + curl * 1.4);
    float g1 = HW_Noise(qGust * 2.15 + float2(5.7, -3.1));
    float gust = smoothstep(0.28, 0.76, 0.65 * g0 + 0.35 * g1);
    float macroFade = smoothstep(0.06, 0.42, footprint) * (1.0 - smoothstep(6.0, 22.0, footprint));
    gustVar = gust * lerp(0.0035, 0.022, saturate(u10 / 14.0)) * windW * smoothstep(0.04, 0.32, footprint);
    return curl * (0.42 * windW * macroFade * (0.50 + 0.50 * gust));
}

// Track 3 (Acerola / Atlas / Horvath): 4-term physical crest SSS
// (k1 thin-crest backlit transmission, k2 view-grazing forward scatter, k3 trough diffuse, k4 foam-coupled aerated bubbles).
float3 HW_AcerolaCrestSSS(float3 N, float3 V, float3 L, float3 up, float meshHeight, float zM, float foam, float footprint)
{
    // rc3: measured against the drawn sea's own standard deviation, or on a 3 m sea every face above the mean glowed.
    float seaS = max(HW_StormIn.y, 0.0);
    float H = max(0.0, meshHeight - max(0.04, 0.45 * seaS)) / max(1.0, 3.2 * seaS);
    float hNorm = saturate(H / 0.32);
    float nl = saturate(dot(N, L));
    float nv = saturate(dot(V, N));
    float lvBack = pow(saturate(dot(L, -V)), 4.0);
    float thinCrest = pow(saturate(0.5 - 0.5 * dot(N, L)), 3.0);
    float k1 = 6.2 * hNorm * lvBack * thinCrest;
    float k2 = 0.32 * (nv * nv) * saturate(H / 0.42) * saturate(dot(up, L) * 1.4);
    float k3 = 0.18 * nl * saturate(H / 0.48);
    float k4 = 0.46 * saturate(foam) * saturate(dot(up, L) + 0.15);
    float3 scatterCol = lerp(float3(0.012, 0.36, 0.33), float3(0.035, 0.46, 0.29), saturate((12.0 - zM) / 10.5));
    float3 bubbleCol = float3(0.12, 0.48, 0.42);
    float vis = 1.0 - smoothstep(0.35, 0.85, footprint);
    return ((k1 + k2 + k3) * scatterCol + k4 * bubbleCol) * vis * exp(-HW_SIG_DEEP * max(meshHeight, 0.0));
}

float HW_SurfaceRoughness(float pixelVar)
{
    return saturate(sqrt(max(pixelVar, 1e-4)) * 2.2);
}

float HW_RoughFresnel(float nv, float pixelVar)
{
    float fMax = lerp(1.0, 0.48, HW_SurfaceRoughness(pixelVar));
    float mF = 1.0 - nv, mF2 = mF * mF;
    return 0.0204 + (fMax - 0.0204) * (mF2 * mF2 * mF);
}

float3 HW_ReflectedSky(float3 Rw, float3 ibl, float pixelVar, float calm01, float rain)
{
    if (HW_W4S.y < 0.5) return ibl;
    uint w, h, levels;
    HW_SkyCloudOcta.GetDimensions(0, w, h, levels);
    if (w == 0 || h == 0) return ibl;
    float rough = HW_SurfaceRoughness(pixelVar);
    bool mipped = levels >= 4;
    float lakeQuiet = step(0.5, HW_BodyIdIn) * (1.0 - calm01);
    float rainVis = saturate(rain);
    float minMip = lerp(0.0, lerp(1.25, 2.0, rainVis), lakeQuiet);
    float3 octa = HW_ReadOctaEnv(Rw, mipped ? max(rough * 3.0, minMip) : 0.0);
    float octaW = saturate(HW_W4S.y) * lerp(1.0, mipped ? 0.55 : 0.28, rough);
    octaW *= lerp(1.0, 0.58, lakeQuiet * (0.40 + 0.60 * rainVis));
    return dot(octa, octa) > 1e-8 ? lerp(ibl, octa, octaW) : ibl;
}
// The cascade's transmittance at a camera-relative point; false when t102 is not usable (unbound, disabled, or its constants unset).
bool HW_CloudShadowT(float3 posCamRel, out float t)
{
    t = 1.0;
    if (HW_W4S.w < 0.5 || HW_CSE1.w < 0.5 || HW_CSE2.w <= 1e-4) return false;
    uint w, h, e;
    HW_CloudShadowCascade.GetDimensions(w, h, e);
    if (w == 0 || e < 2) return false;
    float3 radial = posCamRel - HW_CSPlanet.xyz;
    float radius = sqrt(max(dot(radial, radial), 1.0));
    float sunCos = max(dot(HW_CSSun.xyz, radial / radius), 0.14);
    float3 pHit = posCamRel + HW_CSSun.xyz * max(0.0, (HW_CSSun.w - radius) / sunCos);
    float2 uvMeters = float2(dot(pHit, HW_CSE1.xyz), dot(pHit, HW_CSE2.xyz));
    float2 nearPos = (uvMeters - HW_CSNear.xy) / max(HW_CSNear.z, 1.0);
    float2 farPos = (uvMeters - HW_CSFar.xy) / max(HW_CSFar.z, 1.0);
    float nearEdge = max(abs(nearPos.x), abs(nearPos.y));
    float farEdge = max(abs(farPos.x), abs(farPos.y));
    float farMix = smoothstep(0.72, 0.92, nearEdge);
    float nearT = 1.0, farT = 1.0;
    if (farMix < 1.0)
        nearT = HW_CloudShadowCascade.SampleLevel(LinearSampler, float3(nearPos * 0.5 + 0.5, 0.0), 0.0);
    if (farMix > 0.0 && farEdge < 1.0)
    {
        farT = HW_CloudShadowCascade.SampleLevel(LinearSampler, float3(farPos * 0.5 + 0.5, 1.0), 0.0);
        farT = lerp(farT, 1.0, smoothstep(0.88, 1.0, farEdge));
    }
    float m = lerp(nearT, farT, farMix);
    t = (isnan(m) || isinf(m)) ? 1.0 : saturate(m);
    return true;
}
// The SURFACE (sun glint, crest scattering): without t102 the answer is exactly 1.0 (no cloud shadow is invented from the cover scalar).
float HW_SampleCloudShadowDual(float3 posCamRel)
{
    float t;
    return HW_CloudShadowT(posCamRel, t) ? t : 1.0;
}
// UNDER the surface only: the godrays keep the cover scalar when t102 is missing, so a clouded sky still dims the shafts.
float HW_SampleCloudShadowUnder(float3 posCamRel)
{
    float t;
    return HW_CloudShadowT(posCamRel, t) ? t : 1.0 - 0.5 * saturate(HW_CloudCovIn);
}
// t101.g (RevRenderEngine DepthPyramid.hlsl): POSITIVE view-axis linear depth in metres, the minimum over the 2^mip block; sky is 65000.
bool HW_HiZValid(float z) { return z > 0.01 && z < 60000.0; }
float HW_HiZLoadMinZ(float2 uv, uint mip, uint2 fullSize, uint2 mipSize)
{
    // PUL-77: texel i of mip k covers full-res pixels [i 2^k, (i + 1) 2^k), including non-Po2 sizes.
    uint mipScale = 1u << mip;
    uint2 px = min(uint2(uv * float2(fullSize)) / mipScale, mipSize - 1u);
    return HW_OpaqueDepthPyramid.Load(int3(px, mip)).g;
}
uint2 HW_HiZFullSize(uint2 textureSize)
{
    return all(HW_HiZ.xy > 1.0) ? uint2(HW_HiZ.xy) : textureSize;
}
float HW_HiZMinZ(float2 uv, uint mip)
{
    if (HW_W4S.z < 0.5) return 0;
    uint W, H, levels;
    HW_OpaqueDepthPyramid.GetDimensions(0, W, H, levels);
    if (W == 0 || H == 0 || levels == 0) return 0;
    mip = min(mip, levels - 1u);
    uint2 size = uint2(W, H);
    return HW_HiZLoadMinZ(uv, mip, HW_HiZFullSize(size), max(size >> mip, 1u));
}
// A camera-relative point on the screen: uv, and its POSITIVE view-axis depth (clip.w of the engine's right-handed perspective is
// -z_view, the same axis the pyramid stores). False behind the camera, off screen, or not finite.
bool HW_ProjectView(float3 q, out float2 uv, out float zView)
{
    float4 clip = mul(float4(q, 1), frame_.Environment.view_projection_matrix);
    uv = 0; zView = 0;
    if (!(clip.w > 1e-3) || !isfinite(clip.w) || !isfinite(clip.x) || !isfinite(clip.y)) return false;
    uv = clip.xy / clip.w * float2(0.5, -0.5) + 0.5;
    zView = clip.w;
    return all(uv >= 0.0) && all(uv <= 1.0);
}
// Screen-space reflection (/water ssr off to disable): march mip 2 and refine the first coarse crossing at mip 0.
// Alpha fades to the sky response at screen edges and at the limits of the ray/normal footprint. Rw is in world space.
float4 HW_WaterHiZSSR(VsOut vertex, float3 Rw, float Feff, float pixelVar, float footprint)
{
#ifdef SOFT_PARTICLE
    HW_LoadWave4();
    if (HW_W4S.x < 0.5 || HW_W4S.z < 0.5) return 0;
    float weight = smoothstep(0.16, 0.28, Feff)
                 * (1.0 - smoothstep(0.035, 0.060, pixelVar))
                 * (1.0 - smoothstep(0.28, 0.45, footprint));
    if (weight <= 0.0) return 0;
    if (HW_EyeUnder(normalize(-vertex.wposition), normalize(BillboardBuffer[vertex.index].normal))) return 0;
    uint sw, sh;
    HW_SceneCopy.GetDimensions(sw, sh);
    if (sw == 0 || sh == 0) return 0;
    uint W, H, levels;
    HW_OpaqueDepthPyramid.GetDimensions(0, W, H, levels);
    if (W == 0 || H == 0 || levels == 0) return 0;
    uint2 size = uint2(W, H);
    uint2 fullSize = HW_HiZFullSize(size);
    uint coarseMip = min(2u, levels - 1u);
    uint2 coarseSize = max(size >> coarseMip, 1u);
    float ls = dot(Rw, Rw);
    if (ls < 1e-8) return 0;
    float3 dir = Rw * rsqrt(ls);
    float3 p = vertex.wposition;
    float tPrev = 0.0, t = 0.45, dt = 0.45;
    [loop] for (int i = 0; i < 10; i++)
    {
        float2 uv; float zq;
        if (!HW_ProjectView(p + dir * t, uv, zq)) break;
        float zc = HW_HiZLoadMinZ(uv, coarseMip, fullSize, coarseSize);
        if (HW_HiZValid(zc) && zq >= zc - 0.10)
        {
            float lo = tPrev, hi = t;
            float2 hitUv = uv;
            float hitZ = zq;
            float z0 = HW_HiZLoadMinZ(uv, 0u, fullSize, size);
            [loop] for (int j = 0; j < 4; j++)
            {
                float tf = (lo + hi) * 0.5;
                float2 uf; float zf;
                if (!HW_ProjectView(p + dir * tf, uf, zf)) { lo = tf; continue; }
                float zd = HW_HiZLoadMinZ(uf, 0u, fullSize, size);
                if (HW_HiZValid(zd) && zf - zd >= -0.02)
                {
                    hi = tf; hitUv = uf; hitZ = zf; z0 = zd;
                }
                else lo = tf;
            }
            float d = hitZ - z0;
            float thick = min(0.45 + 0.035 * z0 + 0.8 * (hi - lo), 6.0);
            if (HW_HiZValid(z0) && d >= -0.02 && d < thick)
            {
                float edge = smoothstep(0.0, 0.10, min(min(hitUv.x, hitUv.y), min(1.0 - hitUv.x, 1.0 - hitUv.y)));
                float alpha = edge * weight * (1.0 - smoothstep(42.0, 60.0, hi));
                if (alpha <= 1e-4) break;
                float3 col = HW_SceneCopy.SampleLevel(LinearSampler, hitUv, 0).rgb;
                return all(isfinite(col)) ? float4(col, alpha) : 0;
            }
            if (HW_HiZValid(z0) && d >= thick) break;
        }
        tPrev = t; dt *= 1.48;
        t = i == 8 ? 60.0 : t + dt; // ten geometric taps alone only reach 46.4 m
    }
    return 0;
#else
    return 0;
#endif
}
float3 HW_SnellWindowSky(float3 Tr, float3 Ts, float3 L, float3 up)
{
    HW_LoadWave4();
    // t100 is WORLD space (+Y pole): it is sampled with Tr. Ts is the ray already flipped for the engine's cubemap, for SampleIBL only.
    float3 octa = HW_SampleOctaEnv(Tr);
    float hasOcta = HW_W4S.y * (dot(octa, octa) > 1e-8 ? 1.0 : 0.0);
    if (hasOcta > 0.5) return min(max(octa * saturate(frame_.Light.ambientSpecularFactor), 0.0), 10.0);
    float3 nightSpaceIbl = SampleIBL(Ts, 3.5 + frame_.Light.SkipIBLevels, -1) * frame_.Light.ambientSpecularFactor;
    float sunElev = dot(L, up);
    float atmoW = saturate(HW_AtmoIn);
    float dayW = smoothstep(-0.08, 0.22, sunElev) * atmoW;
    float sunsetW = (1.0 - smoothstep(0.02, 0.32, sunElev)) * smoothstep(-0.10, 0.04, sunElev) * atmoW;
    if (dayW <= 0.001) return min(max(nightSpaceIbl, 0), 32.0);
    float trUp = saturate(dot(Tr, up));
    float3 zenith = float3(0.16, 0.44, 0.90);
    float3 horizon = float3(0.62, 0.82, 0.98);
    float3 blue = lerp(horizon, zenith, pow(trUp, 0.65));
    float3 amber = float3(1.00, 0.55, 0.18);
    float sunAz = saturate(dot(normalize(Tr + up * 0.15), L));
    blue = lerp(blue, lerp(blue, amber, 0.62), sunsetW * saturate(1.0 - trUp * 0.55) * (0.35 + 0.65 * sunAz));
    float mie = pow(saturate(dot(Tr, L)), 8.0) * (0.16 + 0.55 * sunsetW);
    blue += float3(1.00, 0.86, 0.62) * mie;
    float3 t1, t2; HW_Frame(up, t1, t2);
    float2 uv = float2(dot(Tr, t1), dot(Tr, t2)) / (trUp + 0.30);
    float t = frame_.frameTime;
    float n = HW_CloudNoise(uv * 2.4 + float2(t * 0.012, t * 0.007)) * 0.62
            + HW_CloudNoise(uv * 5.1 - float2(t * 0.019, t * 0.011)) * 0.38;
    float cloudCov = saturate(HW_CloudCovIn);
    float cover = saturate((n - (1.0 - cloudCov) * 0.72) / max(0.16, 0.28 * cloudCov + 0.10));
    cover *= saturate(cloudCov * 1.35);
    float3 baseGrey = float3(0.42, 0.50, 0.62);
    float3 topWhite = float3(0.96, 0.98, 1.00);
    float3 cloudCol = lerp(baseGrey, topWhite, saturate(0.28 + 0.72 * sunAz));
    float3 procAtmoSky = lerp(blue, cloudCol, cover);
    float3 sunCol = frame_.Light.directionalLightColor * max(frame_.Light.directionalLightDiffuseFactor, 0.5);
    float sunLum = max(dot(sunCol, float3(0.2126, 0.7152, 0.0722)), 1e-4);
    float asf = max(frame_.Light.ambientSpecularFactor, 0.25);
    float skyScale = lerp(0.90, 3.20, saturate(sunElev)) * saturate(asf);
    float aureole = pow(saturate(dot(Tr, L)), 8.0) * lerp(3.50, 6.00, sunsetW);
    procAtmoSky *= sunCol * (skyScale / max(sunLum, 1.0));
    procAtmoSky += float3(1.00, 0.86, 0.62) * aureole * 0.12 * saturate(sunElev);
    float3 atmoSky = min(lerp(procAtmoSky, octa * saturate(frame_.Light.ambientSpecularFactor), hasOcta), 10.0);
    float3 sky = lerp(nightSpaceIbl, atmoSky, dayW);
    sky = min(max(sky, 0), 10.0);
    return sky;
}

#ifdef SOFT_PARTICLE
float3 HW_SceneBed(float zM, float2 uv)
{
    uint sceneWidth, sceneHeight;
    HW_SceneCopy.GetDimensions(sceneWidth, sceneHeight);
    if (sceneWidth == 0 || sceneHeight == 0 || zM <= 0.02 || zM >= 24.0) return 0;
    if ((1.0 - smoothstep(20.0, 24.0, zM)) <= 0.001) return 0;
    return HW_SceneCopy.SampleLevel(LinearSampler, saturate(uv), 0).rgb;
}
#endif

static const float HW_SHORE_W = 1.2271846;       // rad/s: a shore wave every 5.12 s (GpuWave4.ShoreWaveOmega)
static const float HW_SHORE_K = 16.0;            // rad per sqrt(m): how closely the crests stand toward the shore (GpuShader HW_BreakerState has the why)
float HW_CellularShore(float zM, float2 p, float phase, float zMFw, float cliffW, float surgeCue, float footprint, bool textured, out float lace)
{
    // Track 1 (Fluid Flux 2.0 Coastline + EasyWaterscape CoastMaker + FluidNinja Rock Deflection):
    // Asymmetric shoaling/breaking profile + 3-5 wave-set grouping + windward/leeward masking +
    // 2-phase velocity-advected cellular foam lace (dense shoreward roller + stretched receding glassy backwash).
    // Dissolve cleanly by 1.65 m vertical depth so submerged rock shelves (>= 1.9 m) NEVER spawn offshore foam rings.
    float brkW = smoothstep(0.03, 0.16, HW_BreakIn.y);
    float outer = max(1.0 - smoothstep(0.60, 1.65, zM), brkW * (1.0 - smoothstep(2.2, 3.1, zM)));
    float lip = 1.0 - smoothstep(0.14, 0.58, zM);
    float visibility = 1.0 - smoothstep(0.30, 0.95, max(zMFw * 0.4, footprint));
    float zGate = HW_ShoreSmIn.y > 0.0 ? smoothstep(0.001, 0.007, zM) : smoothstep(0.006, 0.040, zM);
    if (outer * visibility * zGate <= 1e-4 && lip * visibility * zGate <= 1e-4) { lace = 0.5; return 0.0; }

    // FluidNinja rock/obstacle tangential deflection around steep shore gradients (HW_ShoreSlopeP)
    float2 flowDir = dot(HW_ShoreDirP, HW_ShoreDirP) > 1e-4 ? normalize(HW_ShoreDirP) : float2(1.0, 0.0);
    float slopeLen2 = dot(HW_ShoreSlopeP, HW_ShoreSlopeP);
    if (slopeLen2 > 0.12)
    {
        float slopeLen = sqrt(slopeLen2);
        float2 rockN = HW_ShoreSlopeP / slopeLen;
        float2 tang = float2(-rockN.y, rockN.x);
        if (dot(flowDir, tang) < 0.0) tang = -tang;
        float deflectW = smoothstep(0.35, 1.20, slopeLen) * 0.72;
        flowDir = normalize(lerp(flowDir, tang, deflectW));
    }
    float2 sideDir = float2(-flowDir.y, flowDir.x);

    // H2: wrap-free periodic warp (zero jump at 2*pi swash phase wrap)
    float warp = (HW_Noise(p * 0.36 + 0.35 * float2(cos(phase), sin(phase))) - 0.5) * 1.15;
    bool known = HW_ShoreSmIn.y > 0.0;
    float shoalDepth = HW_ShoreDistIn >= 0.0 ? lerp(zM, min(zM, max(0.0, HW_ShoreDistIn * 0.12)), 0.40) : zM;
    // H5: +phase propagates shore bores SHOREWARD (depth decreases as phase advances); even -(1-cos) adds true front/back asymmetry.
    // Phase span across zM = 0..1.65 m stays < 2*pi (prevents secondary concentric underwater shelf rings).
    float phi = known ? HW_ShoreSmIn.x + phase + 0.30 * warp : HW_SHORE_K * sqrt(max(shoalDepth, 0.0) + 0.08) + phase + warp - 0.52;
    float phiSkew = phi + 0.48 * sin(phi) + 0.16 * sin(2.0 * phi) - 0.42 * (1.0 - cos(phi));
    // Natural 3-5 wave-set grouping (continuous wrap-free HW_SwashSet) + EasyWaterscape windward/leeward sheltering mask.
    float setEnv = lerp(0.58, 1.0, 0.5 + 0.5 * HW_SwashSet);
    float windMask = lerp(0.28, 1.0, saturate(HW_WindwardIn));
    float crestCos = cos(phiSkew);
    // rc3: how long ago the bore passed this point, 0 at its lip to 1 as the next one arrives. The wrap falls on the lip itself,
    // which is solid white, and frac() of a 2*pi multiple is continuous, so there is no pop.
    float sinceBore = frac(phiSkew / 6.2831853);
    if (known) sinceBore = lerp(0.62, sinceBore, smoothstep(0.05, 0.20, zM));
    float lipW = smoothstep(0.80, 0.985, crestCos) * (known ? smoothstep(0.05, 0.20, zM) : 1.0);      // the thin sheet's white is its edge (swashEdge)
    [branch] if (brkW > 0.0)
    {
        // the drawn breaker decides: white where its lip has been thrown and where it has fallen, threads in the metres behind it, clear in front
        float sb = HW_BreakIn.x, Hb = HW_BreakIn.y, P = HW_BreakIn.z, B = HW_BreakIn.w;
        float edgeN = HW_Noise(p * 1.7 + 0.6 * phase) - 0.5;
        float lipB = exp(-pow((sb + 0.25 * Hb * edgeN) / (0.34 * Hb + 0.05), 2.0)) * smoothstep(0.35, 0.95, P);
        float churn = B * exp(-pow((sb + (0.35 + 0.8 * edgeN) * Hb) / (0.85 * Hb + 0.10), 2.0));
        float splash = P * (1.0 - P) * 4.0 * exp(-pow((sb - 0.5 * Hb) / (1.5 * Hb + 0.10), 2.0)) * 0.75;     // the patch where it has just opened, thrown back over the crest
        float face = smoothstep(0.55, 0.95, P) * smoothstep(-1.5 * Hb, -0.5 * Hb, sb) * (1.0 - smoothstep(-0.05 * Hb, 0.25 * Hb, sb));   // the falling front is aerated all over
        lipW = lerp(lipW, saturate(max(max(max(lipB, splash), 0.92 * face) * (1.0 - 0.6 * B), churn)), brkW);
        float gone = sb > 0.0 ? 0.10 + 0.82 * saturate(sb / 4.5) + 0.30 * (1.0 - smoothstep(0.45, 1.0, P)) : 0.62 + 0.3 * saturate(-sb / 4.0);
        sinceBore = lerp(sinceBore, saturate(gone), brkW);
    }

    // H2 + H3: dual phase-blended flow-map taps along +/-flowDir (zero 2*pi pop, zero dot(p, flowDir) curved-shore shear)
    // The tile is drawn out in the FIXED wind frame (never per-pixel flowDir): threads, not round cells.
    float foamLod = max(0.0, HW_FoamMip(footprint) - 0.35);
    float a0 = frac(phase / 6.2831853), a1 = frac(a0 + 0.5), w0 = 1.0 - abs(2.0 * a0 - 1.0);
    // 2026-12-26 THE FOAM RIDES THE WATER (the owner: it ran up the beach while the water drew back). A particle under a passing wave goes
    // forward under the crest and back under the trough; at the waterline it goes up with the sheet and down with it. One swing a wave, so it
    // closes on itself; the two taps only trade places slowly, neither has a drift of its own.
    // never so far that neighbours cross: the swing is held to 0.4 of a wave's length over 2 pi (the phase tells how far out this is)
    float reachM = known ? lerp(1.10, 0.33 * (max(HW_ShoreSmIn.x, 0.0) / 7.156 + 0.99), smoothstep(-0.6, 0.6, HW_ShoreSmIn.x)) : 0.5;
    float swing = reachM * lerp(0.75 * sin(phi), cos(phi) - 0.25 * cos(2.0 * phi), 1.0 - smoothstep(0.05, 0.45, zM));
    float2 r0 = flowDir * swing, r1 = r0 + float2(3.71, 1.93);
    float2 tile = float2(0.205, 0.315);
    float4 cellsRun = lerp(HW_FoamTap((p - r1) * tile + 0.37, foamLod, textured),
                           HW_FoamTap((p - r0) * tile, foamLod, textured), w0);
    // the threads' own fine structure, near the eye only
    float4 cellsFine = cellsRun;
    [branch] if (footprint < 0.16)
        cellsFine = lerp(HW_FoamTap((p - 0.6 * r1).yx * float2(0.47, 0.39) + 0.61, foamLod + 1.1, textured),
                         HW_FoamTap((p - 0.6 * r0).yx * float2(0.47, 0.39), foamLod + 1.1, textured), w0);
    float vein = lerp(cellsRun.a, 0.72 * cellsRun.a + 0.28 * cellsFine.a, 1.0 - smoothstep(0.06, 0.16, footprint));
    lace = vein;

    // Surf.dds A has a uniform histogram, so the cutoff IS the clear share: 25 % clear right behind the lip, 96 % by the time the
    // next bore comes. Thin bright threads on clear water, never a sheet with holes.
    float cut = lerp(0.26, 0.93, pow(sinceBore, 0.42)) + 0.10 * (1.0 - setEnv);
    float edgeW = lerp(0.050, 0.12, smoothstep(0.03, 0.40, footprint));
    float threads = smoothstep(cut - edgeW, cut + edgeW, vein) * (1.0 - smoothstep(0.55, 0.92, sinceBore));
    float white = lerp(0.58, 1.0, smoothstep(0.18, 0.66, lerp(cellsRun.r, cellsFine.r, 0.5)));
    float laceRun = smoothstep(0.38, 0.70, lerp(cellsRun.a, cellsRun.g, 0.30));
    float laceBack = threads;
    // the swash's own leading edge: a hand's width of water, bright and torn, that draws the waterline
    float rim = (1.0 - smoothstep(0.035, 0.12, zM + 0.05 * (vein - 0.5))) * lerp(0.42, 0.90, 0.5 + 0.5 * crestCos);
    // on flat sand 12 cm of depth is six metres of beach: the edge is a width on the ground there, or the whole sheet went white with holes in it
    if (known) rim = (1.0 - smoothstep(0.30, 1.30, zM / clamp(length(HW_ShoreSlopeP), 0.012, 0.5) + 0.7 * (vein - 0.5))) * lerp(0.50, 0.95, 0.5 + 0.5 * crestCos);
    float swashEdge = rim * smoothstep(0.24, 0.52, vein + 0.22 * lipW) * lerp(0.55, 1.0, windMask);

    // contact water is never quite clean between bores: a thin film with stray bubble lines (W4-G6: contact foam stays above zero)
    float residue = lip * windMask * lerp(0.035, 0.12, smoothstep(0.60, 0.95, vein));

    // the white is torn by the same cells wherever it is: lipW is how much of the water is covered, not how opaque a smooth disc is
    float torn = 0.45 * cellsRun.a + 0.55 * cellsFine.a, cutL = lerp(1.02, 0.10, lipW);
    lipW = smoothstep(cutL - 0.10, cutL + 0.10, torn) * smoothstep(0.02, 0.30, lipW);
    float strength = lerp(setEnv * windMask, 1.0, 0.85 * brkW);
    float beach = max(max(outer * strength * max(lipW * lerp(white, 0.35 + 0.65 * white, brkW), threads * 0.62), swashEdge), residue);

    // Steep windward rock face impact collar (cliffW > 0.65 gets crisp rebound surge foam)
    float wallFactor = max(cliffW, smoothstep(0.35, 1.10, zMFw));
    float impact = saturate(0.42 + 0.42 * crestCos * setEnv + 0.26 * surgeCue) * lerp(0.42, 1.15, windMask);
    float cliffBoost = 1.0 + 0.30 * smoothstep(0.65, 0.95, cliffW) * saturate(HW_WindwardIn);
    float collar = (lip * lerp(laceRun, white, saturate(impact))
                 + outer * (0.22 + 0.36 * saturate(surgeCue)) * lerp(laceRun, white, 0.72) * saturate(impact)
                 + (1.0 - lip) * outer * laceBack * (1.0 - saturate(impact) * 0.75) * 0.38) * cliffBoost;
    return saturate(lerp(beach, collar, wallFactor) * visibility * zGate);
}

float3 HW_CliffPerturbN(float3 N, float3 t1, float3 t2, float cliffW, float surgeCue, float zM, float2 p)
{
    float nearCliff = saturate((3.5 - zM) / 3.5) * saturate(cliffW) * saturate(surgeCue);
    float2 n = float2(HW_Noise(p * 2.15) - 0.5, HW_Noise(p * 1.87 + 8.3) - 0.5);
    return normalize(N + (t1 * n.x + t2 * n.y) * (0.22 * nearCliff));
}

float HW_CliffSpecBoost(float cliffW, float surgeCue, float zM)
{
    return 1.0 + 0.55 * saturate(cliffW) * saturate(surgeCue) * saturate((3.5 - zM) / 3.5);
}

float HW_SwashWetDial(float wetA)
{
    return wetA * (1.0 - 0.80 * saturate(HW_Night4.z));
}

float HW_SwashRecedeLace(float age, float ts, float x, float xf, float4 tex, float4 texB)
{
    float retreat = saturate((age - 0.48 * ts) / max(0.52 * ts, 1e-3)) * (1.0 - saturate((age - ts) / max(0.12 * ts, 1e-3)));
    float behind = saturate((xf - x) / 0.55) * (1.0 - smoothstep(0.55, 1.15, xf - x));
    float lace = max(smoothstep(0.42, 0.72, tex.a), smoothstep(0.50, 0.80, texB.g));
    return saturate(retreat * behind * lace);
}

#ifdef SOFT_PARTICLE
bool HW_RefractTapOk(int2 tapPx, float waterLinAtTap, out float3 rgb, out float tapSceneLin)
{
    rgb = 0;
    tapSceneLin = 0;
    float tapRaw = Depth.Load(int3(tapPx, 0)).r;
    if (tapRaw <= 1e-7 || tapRaw >= 1.0 - 1e-7 || !isfinite(tapRaw)) return false;
    tapSceneLin = linearize_depth(tapRaw, frame_.Environment.projection_matrix);
    if (!isfinite(tapSceneLin)) return false;
    if (!(tapSceneLin < waterLinAtTap - 0.03)) return false;
    rgb = HW_SceneCopy.Load(int3(tapPx, 0)).rgb;
    return isfinite(rgb.r) && isfinite(rgb.g) && isfinite(rgb.b);
}

bool HW_RefractTapOk(int2 tapPx, float waterLinAtTap, out float3 rgb)
{
    float tapSceneLin;
    return HW_RefractTapOk(tapPx, waterLinAtTap, rgb, tapSceneLin);
}

bool HW_WaterLinAtTap(float linearDepth, float2 dLin, int2 tapPx, int2 centerPx, out float waterLin)
{
    waterLin = linearDepth;
    if (tapPx.x == centerPx.x && tapPx.y == centerPx.y) return isfinite(linearDepth);
    float2 dPx = float2(tapPx - centerPx);
    float mag = length(dLin);
    if (mag > 0.18 || !isfinite(mag)) return false;
    float w = linearDepth + dLin.x * dPx.x + dLin.y * dPx.y;
    if (!isfinite(w)) return false;
    waterLin = w;
    return true;
}

bool HW_TexelValidatedRefract(float2 screenUv, float2 bentUv, float linearDepth, float2 dLin, float zM,
    float centerRaw, float centerSceneLin, out float3 rgb, out float copyWeight, out float usedSceneLin)
{
    rgb = 0;
    copyWeight = 0;
    usedSceneLin = centerSceneLin;
    uint copyW, copyH;
    HW_SceneCopy.GetDimensions(copyW, copyH);
    if (copyW == 0 || copyH == 0) return false;
    int2 copyDim = int2(copyW, copyH);
    int2 centerPx = clamp(int2(screenUv * float2(copyDim)), int2(0, 0), copyDim - 1);
    int2 tapPx = clamp(int2(bentUv * float2(copyDim)), int2(0, 0), copyDim - 1);
    float waterTap;
    bool ok = HW_WaterLinAtTap(linearDepth, dLin, tapPx, centerPx, waterTap) && HW_RefractTapOk(tapPx, waterTap, rgb, usedSceneLin);
    int2 usedPx = tapPx;
    if (!ok)
    {
        bool centerOk = centerRaw > 1e-7 && centerRaw < 1.0 - 1e-7 && isfinite(centerRaw)
            && isfinite(centerSceneLin) && centerSceneLin < linearDepth - 0.03;
        if (!centerOk) return false;
        rgb = HW_SceneCopy.Load(int3(centerPx, 0)).rgb;
        if (!(isfinite(rgb.r) && isfinite(rgb.g) && isfinite(rgb.b))) return false;
        usedPx = centerPx;
        usedSceneLin = centerSceneLin;
    }
    [branch] if (zM > 2.5)
    {
        float2 ox = float2(1, 0), oy = float2(0, 1);
        float3 acc = rgb;
        float wsum = 1.0;
        int2 n0 = clamp(usedPx + int2(ox), int2(0, 0), copyDim - 1);
        int2 n1 = clamp(usedPx - int2(ox), int2(0, 0), copyDim - 1);
        int2 n2 = clamp(usedPx + int2(oy), int2(0, 0), copyDim - 1);
        int2 n3 = clamp(usedPx - int2(oy), int2(0, 0), copyDim - 1);
        float3 c;
        float wn;
        if (HW_WaterLinAtTap(linearDepth, dLin, n0, centerPx, wn) && HW_RefractTapOk(n0, wn, c)) { acc += c; wsum += 1; }
        if (HW_WaterLinAtTap(linearDepth, dLin, n1, centerPx, wn) && HW_RefractTapOk(n1, wn, c)) { acc += c; wsum += 1; }
        if (HW_WaterLinAtTap(linearDepth, dLin, n2, centerPx, wn) && HW_RefractTapOk(n2, wn, c)) { acc += c; wsum += 1; }
        if (HW_WaterLinAtTap(linearDepth, dLin, n3, centerPx, wn) && HW_RefractTapOk(n3, wn, c)) { acc += c; wsum += 1; }
        rgb = acc / wsum;
    }
    copyWeight = smoothstep(0.01, 0.14, zM);
    return true;
}

float HW_CausticWaveCore(float2 q, float t)
{
    float v = (sin(q.x + t * 0.43) + sin(q.y - t * 0.37)
             + 0.7 * sin(q.x * 0.61 + q.y * 0.79 + t * 0.19)) / 2.7;
    float r = saturate(1.0 - abs(v));
    return r * r * r;
}

float3 HW_SurfaceCausticRGBCore(float zM, float footprint, float3 pCam, float3 B_cam, float3 dBx, float3 dBy,
    float3 V, float3 L, float3 up, float3 windS, float3 sideS, float t, float shadow)
{
    float3 caustic = 0.0;
    [branch] if (zM > 0.04 && zM < 12.0 && dot(L, up) > 0.04 && footprint < 0.55)
    {
        float3 cN = cross(dBx, dBy);
        float cL2 = dot(cN, cN);
        float edgeLim = max(0.40, length(B_cam) * 0.11);
        float3 faceN = (cL2 > 1e-10 && length(dBx) < edgeLim && length(dBy) < edgeLim)
            ? cN * rsqrt(cL2)
            : up;
        if (dot(faceN, V) < 0.0) faceN = -faceN;

        float3 sr = -refract(-L, up, 1.0 / HW_Ln);
        if (dot(sr, up) < 0.05) sr = up;
        float faceAlign = saturate(dot(faceN, sr) * 0.82 + 0.18);

        float zBed = max(0.0, dot(pCam - B_cam, up));
        float3 surfPt = HW_LocalWorldPos(B_cam) + sr * (zBed / max(dot(sr, up), 0.18));
        float2 q0 = float2(dot(surfPt, windS), dot(surfPt, sideS));
        // Ben Cloward Ep. 41/42: pre-warp both counter-scrolling caustic layers once per layer with a scrolling ripple offset.
        float2 ripple = float2(
            HW_Noise(q0 * 0.42 + float2(0.0, t * 0.30)) - 0.5,
            HW_Noise(q0 * 0.42 + float2(6.3, t * 0.30 - 3.7)) - 0.5) * 0.78;
        float2 qW = q0 + ripple;
        // Refracted sun-tangent chromatic dispersion split (+delta R, 0 G, -delta B) growing with water depth.
        float2 dispDir = float2(dot(sr, windS), dot(sr, sideS));
        float dL2 = dot(dispDir, dispDir);
        dispDir = dL2 > 1e-4 ? dispDir * rsqrt(dL2) : float2(0.83, -0.55);
        float2 delta = dispDir * lerp(0.11, 0.24, saturate(zM / 5.0));

        // Dual counter-scrolling caustic layers (Ep. 41) sharing per-layer warp (saves 60% ALU vs 6x noise evals!)
        float2 qA0 = qW * 1.55 + float2(0.42, 0.26) * t;
        float2 warpA = (float2(HW_Noise(qA0 * 0.31 + t * 0.035), HW_Noise(qA0 * 0.27 - t * 0.029 + 13.7)) - 0.5) * 2.6;
        float2 qA = qA0 + warpA;

        float2 qB0 = float2(qW.x * 0.76 - qW.y * 0.65, qW.x * 0.65 + qW.y * 0.76) * 2.05 + float2(-0.35, -0.29) * t;
        float2 warpB = (float2(HW_Noise(qB0 * 0.29 - t * 0.032 + 5.1), HW_Noise(qB0 * 0.25 + t * 0.027 + 19.3)) - 0.5) * 2.4;
        float2 qB = qB0 + warpB;

        float2 dA = delta * 1.45;
        float2 dB = float2(delta.x * 0.76 - delta.y * 0.65, delta.x * 0.65 + delta.y * 0.76) * 1.65;

        float3 a3 = float3(HW_CausticWaveCore(qA + dA, t), HW_CausticWaveCore(qA, t), HW_CausticWaveCore(qA - dA, t));
        float3 b3 = float3(HW_CausticWaveCore(qB + dB, t * 1.12), HW_CausticWaveCore(qB, t * 1.12), HW_CausticWaveCore(qB - dB, t * 1.12));
        float3 net = 0.56 * max(a3, b3) + 0.44 * (a3 * b3 * 2.15 + min(a3, b3) * 0.45);
        // 2026-12-26: a cloud or a low sun's long way through one took nearly all of the net away; it showed only under an open sky at noon (the
        // owner). A lit bed keeps a good half of it: light through a broken deck is still directional.
        bool sea = HW_WaterTypeIn >= 99.5 && HW_BodyIdIn < 0.5;
        float lit = sea ? lerp(0.30, 1.0, shadow) * lerp(0.55, 1.0, HW_SampleCloudShadowDual(pCam)) : shadow * HW_SampleCloudShadowDual(pCam);
        float env = faceAlign * lit
                  * smoothstep(0.04, 0.35, zM) * (1.0 - smoothstep(6.0, 12.0, zM))
                  * (1.0 - smoothstep(0.18, 0.55, footprint));
        caustic = net * env;
    }
    return caustic;
}

float3 HW_SurfaceCausticRGB(float zM, float footprint, float3 pCam, float3 V, float3 L, float3 up,
    float3 windS, float3 sideS, float linearDepth, float usedSceneLin, float t, float shadow)
{
    float thickRefr = min(max(linearDepth - usedSceneLin, 0.0) * length(pCam) / max(-linearDepth, 1e-3), 24.0);
    float3 B_cam = pCam - V * thickRefr;
    return HW_SurfaceCausticRGBCore(zM, footprint, pCam, B_cam, ddx(B_cam), ddy(B_cam), V, L, up, windS, sideS, t, shadow);
}

float HW_SurfaceCaustic(float zM, float footprint, float3 pCam, float3 V, float3 L, float3 up,
    float3 windS, float3 sideS, float linearDepth, float usedSceneLin, float t, float shadow)
{
    return dot(HW_SurfaceCausticRGB(zM, footprint, pCam, V, L, up, windS, sideS, linearDepth, usedSceneLin, t, shadow),
        float3(0.2126, 0.7152, 0.0722));
}

bool HW_UndersideTap(float2 uv, float2 dim, float linearDepth, out float3 rgb, out float geomWeight)
{
    rgb = 0;
    geomWeight = 0;
    // Validate the whole bilinear footprint, not just its centre: an adjacent foreground texel must not bleed in.
    float4 raw = Depth.GatherRed(LinearSampler, uv);
    float nearest = max(max(raw.x, raw.y), max(raw.z, raw.w));
    if (!all(isfinite(raw)) || nearest >= 1.0 - 1e-7) return false;
    // Complementary depth: zero is sky, and farther geometry has a more negative view Z.
    if (nearest > 1e-7 && !(linearize_depth(nearest, frame_.Environment.projection_matrix) < linearDepth - 0.03))
        return false;
    float farthest = min(min(raw.x, raw.y), min(raw.z, raw.w));
    if (farthest > 1e-7)
    {
        rgb = min(max(HW_SceneCopy.SampleLevel(LinearSampler, uv, 0).rgb, 0.0), 64.0);
        geomWeight = 1.0;
        return true;
    }
    if (nearest <= 1e-7)
    {
        // Pure pre-atmosphere sky behind the wave: let HW_SnellWindowSky supply the blue sky instead of dark skybox copy.
        return true;
    }
    // Mixed sky/terrain silhouette footprint: average only the behind-water geometry texels so ridgelines ripple without a dark skybox fringe.
    float2 pos = uv * dim - 0.5;
    int2 base = int2(floor(pos));
    float2 f = saturate(pos - float2(base));
    int2 lim = int2(dim) - 1;
    int2 p00 = clamp(base, int2(0, 0), lim);
    int2 p10 = clamp(base + int2(1, 0), int2(0, 0), lim);
    int2 p01 = clamp(base + int2(0, 1), int2(0, 0), lim);
    int2 p11 = clamp(base + int2(1, 1), int2(0, 0), lim);
    float w00 = (1.0 - f.x) * (1.0 - f.y);
    float w10 = f.x * (1.0 - f.y);
    float w01 = (1.0 - f.x) * f.y;
    float w11 = f.x * f.y;
    float3 acc = 0;
    float wSum = 0;
    if (Depth.Load(int3(p00, 0)).r > 1e-7) { acc += min(max(HW_SceneCopy.Load(int3(p00, 0)).rgb, 0.0), 64.0) * w00; wSum += w00; }
    if (Depth.Load(int3(p10, 0)).r > 1e-7) { acc += min(max(HW_SceneCopy.Load(int3(p10, 0)).rgb, 0.0), 64.0) * w10; wSum += w10; }
    if (Depth.Load(int3(p01, 0)).r > 1e-7) { acc += min(max(HW_SceneCopy.Load(int3(p01, 0)).rgb, 0.0), 64.0) * w01; wSum += w01; }
    if (Depth.Load(int3(p11, 0)).r > 1e-7) { acc += min(max(HW_SceneCopy.Load(int3(p11, 0)).rgb, 0.0), 64.0) * w11; wSum += w11; }
    geomWeight = saturate(wSum);
    rgb = wSum > 1e-4 ? acc / wSum : 0;
    return true;
}

bool HW_UndersideRefract(float2 pixel, float linearDepth, float3 Nr, float3 up, float transW, out float3 rgb, out float geomWeight)
{
    rgb = 0;
    geomWeight = 0;
    uint width, height;
    HW_SceneCopy.GetDimensions(width, height);
    if (width == 0 || height == 0) return false;
    float2 dim = float2(width, height);
    float2 texel = 1.0 / dim;
    float2 uv = pixel * texel;
    float2 edge = min(uv, 1.0 - uv);
    float3 waveDeltaW = Nr - up;
    float3 viewWaveN = mul(waveDeltaW, (float3x3)frame_.Environment.view_matrix);
    // Water-to-air Snell refraction shifts Tr by -(eta*cosI - cosT)*(Nr - up); in D3D11 UV space (+U=+X_view, +V=-Y_view) that gives (-viewWaveN.x, +viewWaveN.y).
    float2 bend = float2(-viewWaveN.x, viewWaveN.y) * (0.085 * transW * smoothstep(0.0, 0.10, min(edge.x, edge.y)));
    float2 lo = texel * 0.5, hi = 1.0 - lo;
    float2 tap = clamp(uv + bend, lo, hi);
    if (!HW_UndersideTap(tap, dim, linearDepth, rgb, geomWeight))
    {
        bend *= 0.45;
        tap = clamp(uv + bend, lo, hi);
        if (!HW_UndersideTap(tap, dim, linearDepth, rgb, geomWeight))
        {
            int2 center = clamp(int2(pixel), int2(0, 0), int2(dim) - 1);
            float raw = Depth.Load(int3(center, 0)).r;
            if (!isfinite(raw) || raw >= 1.0 - 1e-7) return false;
            if (raw <= 1e-7)
            {
                rgb = 0;
                geomWeight = 0;
                return true;
            }
            // Let the original blend handle coplanar/foreground depth rather than copying it into the water.
            if (!(linearize_depth(raw, frame_.Environment.projection_matrix) < linearDepth - 0.03))
                return false;
            rgb = min(max(HW_SceneCopy.Load(int3(center, 0)).rgb, 0.0), 64.0);
            geomWeight = 1.0;
            return true;
        }
    }
    if (geomWeight > 0.99)
    {
        // Water Cauchy dispersion (n_blue > n_red): blue bends slightly further than red.
        float2 redUv = clamp(uv + 0.93 * bend, lo, hi);
        float2 blueUv = clamp(uv + 1.07 * bend, lo, hi);
        float3 rCol, bCol;
        float rW, bW;
        if (HW_UndersideTap(redUv, dim, linearDepth, rCol, rW) && rW > 0.99) rgb.r = rCol.r;
        if (HW_UndersideTap(blueUv, dim, linearDepth, bCol, bW) && bW > 0.99) rgb.b = bCol.b;
    }
    return true;
}

void HW_CompositeRefract(inout float3 rgb, inout float alpha, float3 env, float3 spec, float F,
    float3 refracted, float3 bedTint, float3 cover, float copyWeight, float copyFade)
{
    float w = copyWeight * copyFade;
    [branch] if (w > 0.001)
    {
        float3 rgbRefr = env + spec + (1 - F) * lerp(refracted, bedTint, cover);
        rgb = lerp(rgb, rgbRefr, w);
        alpha = lerp(alpha, 1.0, w);
    }
}
#endif
float4 HW_WaterPixel(VsOut vertex, float linearDepth, float footprint)
{
    HW_LoadWave4();
    HW_ShoreFoamDelta = 0;
    HW_ShoreLace = 0.5;
    BillboardData bd = BillboardBuffer[vertex.index];
    float hwMoonCode = HW_SetLiquid(bd.AlphaSaturation);   // 2026-10-21: water, liquid methane or the bloom (+ lightning, 0.14.0)
    // 0.14.0 (Revale's visual42): /hydro visualdebug hides one part -- 1 crest foam, 2 sun/moon/lightning, 4 probe, 8 refraction,
    // 16 normal detail; 32 is set by the plugin when the material has no detail atlas. Encoding 2 carries it in Color.b, the roughness in Color.r and the still-water plane in Color.g.
    // A room sheet packs 1000 + its water type in Color.b (Emitter.Tri). Every other triangle keeps the debug mask, and the GPU sea's HW_WaterTypeIn.
    float sheetCode = bd.Color.b;
    int hwDebug = (int)round(sheetCode);
    float opticIn = HW_WaterTypeIn;
    if (sheetCode > 500)
    {
        opticIn = sheetCode - 1000;
        hwDebug = 0;
    }
    float3 varianceSamples = HW_DecodeVar(bd.Color.r);
    float lenN = max(length(bd.normal), 1e-4);
    float3 up = bd.normal / lenN;
    // The cell the mesh was built with at this pixel: its range x the grid's angle per cell -- smooth
    // across the whole lake, so the roughness has no seam at a triangle's edge.
    // 0.9.1: Hydro sends the cell's size in metres (x 1/1000), the same for every triangle of a level -- not an angle
    // per cell times this pixel's range, which differed between neighbouring triangles (each was coded with its own
    // midpoint's range) and so changed the waves' strength at every triangle edge (the owner's 0.9.0 video: facets).
    // 2026-10-21: Hopeless Water's projected grid sends its angle per cell instead, as |normal| = 1 - angle (Look.AngleCode):
    // its cells grow with distance, so the cell is this pixel's range x that angle (Water 0.6.1's rule)
    float cell = lenN >= 1 ? max(lenN - 1, 1e-5) * HW_CELL_UNIT : length(vertex.wposition) * max(1 - lenN, 1e-5);
    float3 t1, t2; HW_Frame(up, t1, t2);

    float wind = (-bd.AlphaCutout - 1) * 6.2831853;
    // The current (Hydro 0.5.0): its speed and direction, if the plugin sent one.
    // 0.9.2: the rain rides above the current in Reflective (+ 4096 x a level of 0..15, Look.WithRain); taken off first.
    float refl = bd.reflective;
    float rainLvl = floor(refl / 4096.0);
    refl -= 4096.0 * rainLvl;
    float rain = rainLvl / 15.0;
    float flowV = 0, flowA = 0;
    if (refl >= 2)
    {
        float fx = refl - 2;
        float fS = floor(fx * 0.5);
        flowA = (fx - 2 * fS) * 6.2831853;
        flowV = fS * 0.1;
    }
    // 0.9.1: the current no longer turns, shifts or roughens the waves. The current is sent per TRIANGLE; any change
    // of the waves' direction or phase from one triangle to the next, dotted with a world position kilometres long,
    // is a jump at every edge -- the very lattice Revale's shared frame removed (the owner's 0.9.0 video: the shore
    // and every flowing stretch drawn as a patchwork of light and dark triangles). The rapids keep their foam.
    // One encoded phase frame per region, shared by every triangle (Revale, visual1). Never dot a
    // screen-derived or per-triangle direction with an absolute planet position. Hydro: in SoftParticleDistanceScale.
    float3 phaseUp = HW_UnpackUp(bd.SoftParticleDistanceScale);
    float3 phaseT1, phaseT2; HW_Frame(phaseUp, phaseT1, phaseT2);
    float3 windS = phaseT1 * cos(wind) + phaseT2 * sin(wind);
    float3 sideS = cross(phaseUp, windS);
    float3 wp = HW_LocalWorldPos(vertex.wposition);
    float2 p = float2(dot(wp, windS), dot(wp, sideS)) + float2(dot(HW_UnfoldW, windS), dot(HW_UnfoldW, sideS));
    float mpp = length(vertex.wposition) * 2.0
        / max(frame_.Environment.projection_matrix._22 * frame_.Screen.resolution.y, 1.0);
    // At distant world origins, don't draw wavelengths smaller than float precision.
    float coordinateUlp = max(abs(wp.x), max(abs(wp.y), abs(wp.z))) * 2.3841858e-7;
    footprint = max(footprint, max(mpp, max(coordinateUlp, 1e-3)));
    // Revale's visual15: the grid spans about 14 screen pixels per row at 1080p. At a grazing angle the true projected
    // footprint is much larger than the cell; use it for the residual variance so glitter widens instead of crawling.
    float meshVar = HW_ResidualVarIn >= 0 ? HW_ResidualVarIn : HW_MeshVar(varianceSamples, max(cell, footprint * 14.0));

    // Wind speed from the 18 m unresolved variance (Cox-Munk sum). Calm water
    // keeps a little ripple; a stronger wind steepens the detail and the foam.
    float varFar = max(0.002, pow(10.0, varianceSamples.z));
    float u10 = clamp((varFar - 0.003) / 0.00512, 0.3, 18.0);
    float calm01 = smoothstep(0.35, 3.2, u10);
    float windAmp = lerp(0.04, saturate(0.45 + 0.55 * (u10 / 7.0)), calm01);
    float detailVar = max(0, meshVar - 0.002);
    float share = detailVar / 8;
    float s = sqrt(2 * share) * windAmp * 1.25; // leave more slope energy in the filtered lobe
    float2 g = vertex.texcoord;                            // the mesh's slope, smooth across the triangle
    float2 gRain = 0;                                      // M8: rain-ring slope tracked separately so beachSmooth preserves RainLight in shallows
    float pixelVar = lerp(0.00025, 0.002, calm01);
    float crest = 0;
    float crestWeight = 0;
    float t = frame_.frameTime;
    // Revale's visual25: one slowly drifting packet field bends and varies the detail waves as a group. It breaks up the
    // regular sun-glitter rows seen from above without restoring a tiled white foam texture or evaluating eight noise fields.
    // 2026-10-24 THE FAR PATH (owner: "make the black flag change"). Assassin's Creed III/IV's ocean drew two shader levels, the
    // cheap one past ~400 m with an opacity ramp to hide the change. Here there is no change to hide: each part below is skipped
    // only where its own fade has already reached zero, so far pixels are the same pixels, made with less work:
    //   - the eight detail waves once the longest is under 10 footprints (each one's vis is 0 there; their slope variance is kept);
    //   - the scrolling normal maps past their fade (footprint .48 m);
    //   - the storm's foam pattern past its own (8 m: only its mean is drawn), HW_StormFoamCover.
#ifdef HW_FLOWMAP
    // THE FLOW MAP (Vlachos 2010, "Water Flow in Portal 2", SIGGRAPH): two layers of the same detail carried down the current, half a
    // cycle (HW_FLOW_CYCLE) apart, each weighted by a triangle in its phase so it fades out before it is carried too far (stretched)
    // and comes back where it started; the second layer is offset so the two never repeat each other. The current is this pixel's
    // own (HW_FlowWorldIn: interpolated from the mesh's corners, smooth -- not one value a triangle, which drew the 0.9.0 checker).
    float packet = .5;
    float2 flowP = float2(dot(HW_FlowWorldIn, windS), dot(HW_FlowWorldIn, sideS));
    {
        float ph0 = frac(t / HW_FLOW_CYCLE), ph1 = frac(t / HW_FLOW_CYCLE + 0.5);
        float w0 = 1 - abs(2 * ph0 - 1), w1 = 1 - w0;
        float2 p0 = p - flowP * (ph0 * HW_FLOW_CYCLE), p1 = p - flowP * (ph1 * HW_FLOW_CYCLE) + float2(17.3, 9.1);
        float s0 = s, s1 = s, c0 = crest, c1 = crest, cw0 = crestWeight, cw1 = crestWeight, v0 = pixelVar, v1 = pixelVar, pk0 = packet, pk1 = packet;
        float2 g0 = g, g1 = g;
        HW_DetailWavesAt(p0, t, footprint, share, windAmp, calm01, windS, sideS, t1, t2, s0, g0, c0, cw0, v0, pk0);
        HW_DetailWavesAt(p1, t, footprint, share, windAmp, calm01, windS, sideS, t1, t2, s1, g1, c1, cw1, v1, pk1);
        s = w0 * s0 + w1 * s1; g = w0 * g0 + w1 * g1; crest = w0 * c0 + w1 * c1; crestWeight = w0 * cw0 + w1 * cw1; pixelVar = w0 * v0 + w1 * v1; packet = w0 * pk0 + w1 * pk1;
        // the rain falls on the water where it is (not carried)
        // 0.9.2 the rain: rings where a pixel can show them, roughness where it cannot
        if (rain > 0)
        {
            float2 rr = HW_RainRings(p, t, rain, footprint);
            float3 rW = windS * rr.x + sideS * rr.y;
            gRain = float2(dot(rW, t1), dot(rW, t2));
            g += gRain;
            pixelVar += rain * lerp(HW_RAIN_VAR, lerp(0.026, HW_RAIN_VAR, calm01), step(0.5, HW_BodyIdIn));
        }
        // Revale's visual17: Tardif's two moving normal layers supply the fine, independent facets missing from the analytic
        // wave bands. They only bend light, never the swimmer's height or the mesh silhouette. Not on methane: its material's
        // texture is its froth, and Titan's seas are near-mirror calm.
        if (!HW_Methane && (hwDebug & 32) == 0)
        {
            bool windAdvected = !HW_Bloom && !HW_EyeUnder(normalize(-vertex.wposition), up) && opticIn != 8.0;
            [branch] if (footprint < 0.48)
            {
                float3 grad = t1 * vertex.texcoord.x + t2 * vertex.texcoord.y;
                float2 orbital = float2(dot(grad, windS), dot(grad, sideS));
                float2 n = w0 * HW_ScrollNormals(p0, footprint, t, windAdvected, u10, orbital, windAmp)
                         + w1 * HW_ScrollNormals(p1, footprint, t, windAdvected, u10, orbital, windAmp);
                float3 wn = windS * n.x + sideS * n.y;
                g += windAdvected ? float2(dot(wn, t1), dot(wn, t2)) : n;
            }
            if (windAdvected) pixelVar += 0.010 * windAmp * windAmp * smoothstep(0.10, 0.48, footprint);
        }
    }
#else
    float packet = .5;                                     // read again only by HW_FoamBreakup, under crest foam, which is 0 past 0.24 m
    // 2026-12-26: not on the Fourier sea, which carries every wave down to 16 cm itself. Eight fixed directions crossed into a plaid there.
    bool fftSea = HW_CrestFoamIn >= 0.0 && opticIn >= 99.5;
    [branch] if (!fftSea && footprint * 10 < HW_DETAIL[0].x)
    {
    packet = HW_Noise(p * .052 + float2(t * .013, -t * .008));
    float detailShift = (packet - .5) * 1.4;
    s *= lerp(.72, 1.20, packet);
    [unroll] for (int i = 0; i < 8; i++)
    {
        float lambda = HW_DETAIL[i].x;
        float vis = smoothstep(10 * footprint, 20 * footprint, lambda);
        float k = 6.2831853 / lambda;
        float omega = sqrt(HW_G * k + HW_Ltension * k * k * k);
        float2 d = float2(cos(HW_DETAIL[i].y), sin(HW_DETAIL[i].y));
        float sp, cp;
        sincos(k * dot(d, p) - omega * t + HW_DETAIL[i].z + detailShift * (.70 - .04 * i), sp, cp);
        float fold = max(0.35, 1.0 - HW_GERSTNER * s * sp);
        float lakeCalm = step(0.5, HW_BodyIdIn) * (1.0 - calm01);
        float longDamp = lerp(1.0, 1.0 - smoothstep(1.8, 5.0, lambda), lakeCalm);
        float2 gs = vis * longDamp * (s * cp / fold) * d;
        float3 gW = windS * gs.x + sideS * gs.y;
        g += float2(dot(gW, t1), dot(gW, t2));
        crest += vis * longDamp * saturate(sp);
        crestWeight += vis * longDamp;
        pixelVar += (1 - vis * vis) * share * windAmp * windAmp * 2.1025;
    }
    }
    else pixelVar += 8 * share * windAmp * windAmp * 2.1025;   // the far path: every wave's vis is 0, all its slope is variance
    // 0.9.2 the rain: rings where a pixel can show them, roughness where it cannot
    if (rain > 0)
    {
        float2 rr = HW_RainRings(p, t, rain, footprint);
        float3 rW = windS * rr.x + sideS * rr.y;
        gRain = float2(dot(rW, t1), dot(rW, t2));
        g += gRain;
        pixelVar += rain * lerp(HW_RAIN_VAR, lerp(0.026, HW_RAIN_VAR, calm01), step(0.5, HW_BodyIdIn));
    }
    // Revale's visual17: Tardif's two moving normal layers supply the fine, independent facets missing from the analytic
    // wave bands. They only bend light, never the swimmer's height or the mesh silhouette. Not on methane: its material's
    // texture is its froth, and Titan's seas are near-mirror calm.
    if (!HW_Methane && (hwDebug & 32) == 0)
    {
        bool windAdvected = !HW_Bloom && !HW_EyeUnder(normalize(-vertex.wposition), up) && opticIn != 8.0;
        [branch] if (footprint < (HW_CrestFoamIn >= 0.0 ? 1.6 : 0.48))
        {
            float3 grad = t1 * vertex.texcoord.x + t2 * vertex.texcoord.y;
            float2 orbital = float2(dot(grad, windS), dot(grad, sideS));
            float2 n = HW_ScrollNormals(p, footprint, t, windAdvected, u10, orbital, windAmp);
            float3 wn = windS * n.x + sideS * n.y;
            g += windAdvected ? float2(dot(wn, t1), dot(wn, t2)) : n;
        }
        if (windAdvected) pixelVar += 0.010 * windAmp * windAmp * smoothstep(0.10, 0.48, footprint);
    }
#endif   // 32: no atlas on the material (Look.NoNormalMaps); past .48 m it fades to 0 (the far path)
    // Track 3 (EasyWaterscape): 2D swirly currents + travelling wind-gust tiling breakup on open/windy water
    // (preserves v0.2.27 calm inland-lake RainLight fixes by fading out on calm inland lakes).
    if (!HW_Methane && !HW_Bloom)
    {
        float lakeCalmGate = lerp(1.0, calm01, step(0.5, HW_BodyIdIn));
        float gustVar = 0.0;
        float2 swirl = HW_MacroSurfaceLife(p, t, u10, lakeCalmGate, footprint, gustVar);
        if (dot(swirl, swirl) > 1e-8)
        {
            float3 swirlW = windS * swirl.x + sideS * swirl.y;
            g += float2(dot(swirlW, t1), dot(swirlW, t2));
        }
        pixelVar += gustVar * lakeCalmGate;
    }
#ifdef HW_GPU_SURFACE
    // Distant inland lakes retain wind-patch texture as short normal detail fades.
    if (HW_BodyIdIn > 0.5 && !HW_Methane && !HW_Bloom)
    {
        float lakeFar = smoothstep(0.08, 0.48, footprint);
        if (lakeFar > 0.001)
        {
            float2 catP = float2(p.x * 0.014 - t * 0.035, p.y * 0.038 + t * 0.012);
            float cat0 = HW_Noise(catP);
            float catX = HW_Noise(catP + float2(0.08, 0.0));
            float catY = HW_Noise(catP + float2(0.0, 0.08));
            float cat1 = HW_Noise(float2(p.x * 0.032 + t * 0.020, p.y * 0.085 - t * 0.018) + float2(7.3, 13.1));
            float band = saturate(0.35 + 0.65 * (0.65 * cat0 + 0.35 * cat1));
            float farSlopeVis = lakeFar * (1.0 - smoothstep(2.5, 9.0, footprint));
            farSlopeVis *= 1.0 - 0.55 * saturate(rain * 2.5) * (1.0 - calm01);
            if (farSlopeVis > 0.001)
            {
                float2 breezeS = float2(catX - cat0, catY - cat0) * (0.12 * band * farSlopeVis);
                float3 breezeW = windS * breezeS.x + sideS * breezeS.y;
                g += float2(dot(breezeW, t1), dot(breezeW, t2));
            }
            float farLakeVar = lerp(0.0012, 0.0055, band) * lakeFar;
            pixelVar = max(pixelVar, farLakeVar);
        }
    }
#endif
    // Depth of the bed. The surf zone is this depth, so a gentle shore shows
    // breakers farther out than a cliff. Swim height on the CPU is unchanged.
    // Hydro 0.8.1: the far sea (FarWater.cs) sends its depth as -(depth + 1). Far from the camera the depth
    // buffer cannot tell a seabed kilometres down from the surface, so the far sea's thickness is the depth
    // the plugin measured on the planet's own ground.
    bool farSea = bd.Color.a < -0.5;
    float depth = farSea ? (-bd.Color.a - 1) : max(0, bd.Color.a);
    float centerRaw = 0, centerSceneLin = 0;
    // Fade to offshore blue before the tile/terrain detail gives way to the horizon (sea bodies only;
    // inland mountain lakes keep their real shallow bed optics instead of turning 40-80 m offshore blue).
    float farBlue = saturate((length(vertex.wposition) - 250.0) / 150.0);
#ifdef HW_GPU_SURFACE
    if (HW_BodyIdIn > 0.5) farBlue = 0.0;
    // 2026-12-26: over a shelf the sea turned from turquoise to 40 m blue between 250 and 400 m from the eye -- a bright disc that went where
    // the player went. The tile knows its bed for kilometres: the blue takes over only where that ends, in the haze.
    if (HW_BodyIdIn < 0.5 && HW_FineBedIn >= 0.0 && bd.Color.a > -0.5) farBlue = saturate((length(vertex.wposition) - 3500.0) / 2500.0);
#endif
    float thickM;
#ifdef SOFT_PARTICLE
    if (farSea)
        thickM = depth / max(saturate(dot(normalize(-vertex.wposition), up)), 0.02);
    else
    {
        float rawDepth = Depth[vertex.position.xy].r;
        centerRaw = rawDepth;
        if (rawDepth <= 1e-7)
            thickM = max(depth, 40.0);
        else
        {
            float sceneLin = linearize_depth(rawDepth, frame_.Environment.projection_matrix);
            centerSceneLin = sceneLin;
            float viewGap = max(linearDepth - sceneLin, 0);
            thickM = min(viewGap * length(vertex.wposition) / max(-linearDepth, 1e-3), 1e4);
        }
    }
#else
    thickM = depth;
#endif
    float elevation = dot(normalize(-vertex.wposition), up);
    // Approximate vertical separation to the visible receiver, only above water.
    // This is not a terrain depth cache: steep/occluded beds remain view-dependent.
    float zM = depth;
#ifdef SOFT_PARTICLE
    zM = farSea ? depth : thickM * max(elevation, 0.0);
#endif
    // Preserve smooth per-pixel scene-depth shoreline height BEFORE HW_FineBedIn replaces zM at 18..65 m,
    // so shoreline foam hugs the curved 3D terrain mesh instead of inheriting blocky 2 m / 32 m heightmap corners.
    float zShore = zM;
    float zShoreFw = fwidth(zShore);
#ifdef HW_GPU_SURFACE
    // Keep depth-buffer thickness for nearby hulls and swimmers. Beyond 65 m the tile
    // bed replaces the voxel clipmap's stepped receiver depth when looking down on water,
    // fading smoothly across grazing elevation 0.05..0.12 so fwidth(zM) never steps.
    float farBed = HW_BodyIdIn < 0.5 ? smoothstep(120.0, 260.0, length(vertex.wposition)) : 0.0;     // the sea: past that at every angle
    if (HW_FineBedIn >= 0.0 && !farSea && (elevation > 0.05 || farBed > 0.0))
    {
        float wBed = max(farBed, smoothstep(18.0, 65.0, length(vertex.wposition)) * smoothstep(0.05, 0.12, elevation));
        thickM = lerp(thickM, min(HW_FineBedIn / max(elevation, 0.05), 1e4), wBed);
        zM = lerp(zM, HW_FineBedIn, wBed);
    }
#endif
    if (farBlue > 0)
    {
        thickM = lerp(thickM, max(thickM, 40.0), farBlue);
        zM = lerp(zM, max(zM, 40.0), farBlue);
        zShore = lerp(zShore, max(zShore, 40.0), farBlue);
    }
    HW_ApplyBedOptics(opticIn, depth, farSea, farBlue);
    float2 dLin = float2(ddx(linearDepth), ddy(linearDepth));
    float drySurf = HW_DrySurface(vertex.wposition) ? 0.0 : 1.0;
#ifdef HW_GPU_SURFACE
    float cliffW = saturate(vertex.hw_shore.x) * saturate(vertex.hw_shore.y) * drySurf;
    float surgeCue = saturate(vertex.hw_shore.z) * drySurf;
#else
    float cliffW = 0;
    float surgeCue = 0;
#endif
    bool seaBody = opticIn >= 99.5 && HW_BodyIdIn < 0.5 && !HW_Methane && !HW_Bloom;
    float swash = elevation > 0 ? saturate((0.65 - zM) / 0.65) : 0;
    float steepen = elevation > 0 ? saturate((3.5 - zM) / 3.0) * (1.0 - swash) : 0;
    float2 gMesh = vertex.texcoord;
    float2 gDetail = g - gMesh;
    // M8: Track 3 shallow beach meso-normal attenuation applies to wind detail ONLY (keeps gMesh and RainLight rings intact).
    float2 gWind = gDetail - gRain;
    if (elevation > 0 && !HW_Methane && !HW_Bloom)
    {
        float beachSmooth = lerp(pow(saturate(zM / 1.4), 0.65), 1.0, cliffW);
        gWind *= lerp(1.0, seaBody ? max(beachSmooth, 0.90) : beachSmooth, smoothstep(1.6, 0.04, zM));
    }
    float flatten = seaBody ? 0.15 * swash : swash;
    gDetail = (gWind + gRain) * (1.0 + 0.9 * steepen) * (1.0 - flatten);
    g = gMesh * lerp(1.0, seaBody ? 0.7 : 0.3, swash) + gDetail;
    if ((hwDebug & 16) != 0) g = gMesh * lerp(1.0, 0.3, swash);
    // Revale's visual15: analytic screen-pixel slope variance (a linear slope changes by dx/dy across the pixel). Widen
    // specular lobes where a low camera angle packs several moving wave faces into one pixel, rather than letting them flash.
    float2 slopeDx = ddx(g), slopeDy = ddy(g);
    pixelVar += min(0.25, (dot(slopeDx, slopeDx) + dot(slopeDy, slopeDy)) / 6.0);
    float3 N = normalize(up - t1 * g.x - t2 * g.y);
    if (elevation > 0)
        N = HW_CliffPerturbN(N, t1, t2, cliffW, surgeCue, zM, p);
    float3 V = normalize(-vertex.wposition);               // the camera is at 0 (camera-relative)
    // rc3: a facet turned away from the eye is hidden behind the wave it belongs to, but a normal map draws it: N.V clamped to .02
    // made it a flat mirror of the horizon with a hard outline. On the wind sea such normals lean back to the last visible angle.
    // seaBody: the optic code 100 + t is only ever the sea's. Rivers, lakes and room water keep rc2's optics to the bit.
    float leanW = elevation > 0 && seaBody ? smoothstep(3.0, 9.0, u10) : 0.0;
    float hidden = 0.07 + 0.42 * saturate(elevation) - dot(N, V);
    hidden = 0.5 * (hidden + sqrt(hidden * hidden + 0.012));           // a smooth floor: a hard one drew a bright line round every such facet
    if (leanW * hidden > 0.0) N = normalize(N + V * (0.80 * leanW * hidden));
    float3 L = -frame_.Light.directionalLightVec;
    // 0.10.0 the moon (Revale's visual10-12): Hydro's code rides in the material's AlphaSaturation (MoonLight.cs).
    float moonStrength;
    float3 M = HW_Moon(hwMoonCode, moonStrength);
    float3 moonColor = float3(0.72, 0.82, 1.0) * moonStrength;
    // 0.14.0 lightning on the waves (Revale's visual31): the game's own bolt, coded as the moon is, in the same material field.
    float flashStrength;
    float3 flashDir = HW_Moon(HW_FlashCode, flashStrength);
    // The sun's shadow. The billboard pass binds the shadow cascades for its VERTEX stage only (the lit
    // variant computes light = shadow + sky there), so it is taken back out of that: light - sky.
    float shadow = 1;
#if defined(HW_PS_SHADOW)
    shadow = HW_Shadow(vertex.wposition, up, L);
#elif defined(LIT_PARTICLE)
    shadow = saturate(dot(vertex.light - AmbientDiffuse(V, -1.0f) * frame_.Light.ambientDiffuseFactor, float3(1, 1, 1) / 3));
#endif
    float3 body = HW_Lbody * HW_Ltint * HW_Lgrade;

    // The water's own colour, lit the way the deferred pass lights a surface (LightDir.hlsl).
    bool eyeUnder = HW_EyeUnder(V, up);
    bool liquid = !HW_Methane && !HW_Bloom;
    float3 Nb = !eyeUnder && liquid ? normalize(lerp(up, N, 0.45)) : up;
    float sunUp = max(0.05, dot(up, L));
    float3 bodyLight = AmbientDiffuse(body, Nb, -1) * frame_.Light.ambientDiffuseFactor
                     + body / 3.14159265 * max(0.05, dot(Nb, L)) * frame_.Light.directionalLightColor * frame_.Light.directionalLightDiffuseFactor * shadow;
    // Compute gradients across the quad before splitting the two optical paths (M6: includes bed ddx/ddy outside branch!).
    float meshHeight = dot(vertex.wposition, up) - bd.Color.g;
    float crestWidth = fwidth(meshHeight);
    float slopeFootprint = length(ddx(gMesh)) + length(ddy(gMesh));
#ifdef SOFT_PARTICLE
    float centerBedThick = min(max(linearDepth - centerSceneLin, 0.0) * length(vertex.wposition) / max(-linearDepth, 1e-3), 24.0);
    float3 centerBedCam = vertex.wposition - V * centerBedThick;
    float3 centerBedDx = ddx(centerBedCam);
    float3 centerBedDy = ddy(centerBedCam);
#endif

    [branch] if (!eyeUnder)
    {
        // Track 3 (Acerola): couple foam into micro-roughness (a = roughness + foam * k) so aerated crests & wakes roughen reflections naturally.
        float foamRoughHint = saturate(max(max(HW_CrestFoamIn, 0.0), HW_ExtraFoamIn));
        float effPixelVar = pixelVar + foamRoughHint * 0.042;
        float nv = max(dot(N, V), 0.02);
        float F = liquid ? HW_RoughFresnel(nv, effPixelVar) : HW_Fresnel(nv, 1, HW_Ln);
        // Track 3 (EasyWaterscape): preserve crisp grazing specular reflection on dark/night water
        float darkWater = 1.0 - smoothstep(0.04, 0.26, dot(up, L));
        float grazeTerm = pow(1.0 - nv, 4.0) * (1.0 - 0.65 * HW_SurfaceRoughness(effPixelVar));
        F = saturate(F + 0.14 * darkWater * grazeTerm);
        // The environment the engine reflects in every glossy surface (its probe), at the water's own
        // Fresnel -- not through the BRDF lookup table, which the billboard pass does not bind.
        float gloss = saturate(1 - 2.5 * sqrt(effPixelVar));
        float3 Rw = -reflect(V, N);                        // the WORLD ray: t100 and the screen-space march use it
        float3 R = Rw; R.x = -R.x;                         // Keen's cubemap X flip, for the probe (SampleIBL) only
        uint iw, ih, levels; SkyboxIBLCloseTex.GetDimensions(0, iw, ih, levels);
        levels -= frame_.Light.SkipIBLevels;
        // Revale's visual41: keep the sky/probe reflection prefiltered even at night. A sub-mip reflection turns small
        // changes of a moving mesh normal into flashing probe texels; the lost sharpness belongs in the resolved wave normal.
        float level = max((1 - gloss) * levels, lerp(0.35, 1.5, calm01)) + frame_.Light.SkipIBLevels;
        float3 ibl = SampleIBL(R, level, -1);
        float3 env = HW_ReflectedSky(Rw, ibl, effPixelVar, calm01, rain) * F * frame_.Light.ambientSpecularFactor;
        // 2026-12-26 THE SEA REFLECTS THE SKY THAT IS DRAWN. The engine's probe is a dim grey and RevaleWeather's sky map (t100) is display
        // referred (about 0.9 at a clear horizon); beside sunlit sand the drawn sky measures 5 to 9 on the owner's recording (first read as 5 to 9: the tonemap had flattened it, and rc4's sea came out whiter than its sky). Either one gave a
        // slate sea under a bright sky, and every wave face went flat. By day the map is brought to that level; without it the analytic sky is.
        float skyDay = smoothstep(-0.08, 0.22, dot(L, up)) * saturate(HW_AtmoIn);
        [branch] if (seaBody && skyDay > 0.0)
        {
            float rough0 = HW_SurfaceRoughness(effPixelVar);
            float3 Ru = normalize(Rw + up * max(0.0, 0.03 - dot(Rw, up)));
            float3 skyS = HW_W4S.y >= 0.5 ? HW_SampleOctaEnvMip(Ru, 3.0 * rough0) * float3(3.3, 5.2, 5.4) : 0.0;
            [branch] if (dot(skyS, skyS) < 1e-6)
                skyS = HW_SnellWindowSky(Ru, float3(-Ru.x, Ru.yz), L, up) * float3(1.8, 3.1, 3.6) * (1.0 - 0.45 * saturate(HW_CloudCovIn - 0.22));
            env = lerp(env, min(skyS, 14.0) * F, skyDay * (1.0 - 0.25 * rough0));
        }
        float4 ssr = HW_WaterHiZSSR(vertex, Rw, F, effPixelVar, footprint);
        env = lerp(env, ssr.rgb * F, ssr.w);
        if ((hwDebug & 4) != 0) env = 0;
        // Glitter: anisotropic Beckmann. Cox-Munk (1954) splits the unresolved slope into
        // along-wind and cross-wind. The 18 m sample is that unresolved variance;
        // U10 = (var - 0.003) / 0.00512 recovers the wind the spectrum was built at.
        // When the two variances match, this is the old round lobe.
        float3 sun = 0;
        float nl = dot(N, L);
        if (nl > 0 && dot(L, up) > 0)
        {
            float r2 = clamp((3.16e-3 * u10) / max(0.003 + 1.92e-3 * u10, 1e-4), 0.35, 2.0);
            // Revale's visual39: the narrow lobe already has a .008 floor. Give the broad lobe the same minimum before
            // anisotropy, so subpixel changes in the moving mesh normal cannot make isolated sun-lit pixels flash.
            // Keep the smaller variance for environment and moon reflections.
            // The Fourier sea keeps pin glints at close range. A pixel covering
            // more water sees a wider lobe and less of the sharp component.
            float glintFade = HW_CrestFoamIn >= 0.0 ? smoothstep(.04, .24, footprint) : 0.0;
            float sunVar = max(pixelVar, seaBody ? lerp(.0035, .014, glintFade) : lerp(.008, .016, glintFade));   // rc4: sea glints are points, not a sheet
            float sigmaA2 = max(sunVar * sqrt(r2), 1e-4);
            float sigmaC2 = max(sunVar / sqrt(r2), 1e-4);
            float3 Talong = t1 * cos(wind) + t2 * sin(wind);
            float3 Tw = Talong - N * dot(Talong, N);
            Tw = dot(Tw, Tw) > 1e-8 ? normalize(Tw) : t1;
            float3 Tc = cross(N, Tw);
            float3 H = normalize(L + V);
            float nh = max(dot(N, H), 1e-3);
            float zx = dot(H, Tw) / nh;
            float zy = dot(H, Tc) / nh;
            float D = exp(-(zx * zx / sigmaA2 + zy * zy / sigmaC2))
                    / (3.14159265 * sqrt(sigmaA2 * sigmaC2) * nh * nh * nh * nh);
            // Revale's visual18: a second, narrower lobe lets the two scrolling normal layers break the sun into small
            // moving highlights. The pixel footprint remains in both widths, so distant facets broaden instead of
            // flashing. The broad old lobe is subdued, not discarded.
            float sharpMin = seaBody ? .0022 : .008;
            float sharpA2 = max(sigmaA2 * .60, sharpMin);
            float sharpC2 = max(sigmaC2 * .60, sharpMin);
            float Dsharp = exp(-(zx * zx / sharpA2 + zy * zy / sharpC2))
                         / (3.14159265 * sqrt(sharpA2 * sharpC2) * nh * nh * nh * nh);
            float Fh = HW_Fresnel(dot(V, H), 1, HW_Ln);
            float sharpShare = .45 * (1.0 - glintFade);
            sun = frame_.Light.directionalLightColor * frame_.Light.directionalLightSpecularFactor * shadow
                * min(lerp(D, Dsharp, sharpShare) * Fh / (4 * nv), seaBody ? lerp(lerp(0.24, 0.42, smoothstep(0.4, 3.0, zM)), 0.75, glintFade) : 3.0);
            sun *= HW_SampleCloudShadowDual(vertex.wposition);
            sun *= HW_CliffSpecBoost(cliffW, surgeCue, zM);
        }
        // Through the surface: the bed fades on the light's way down and back up.
        // linearize_depth is negative (right-handed). Farther is more negative, so the water
        // thickness is water minus scene -- the same difference Pixel.hlsl uses. Dividing by
        // the positive view range turns that into metres along the ray.
        float sinT = sqrt(max(0, 1 - nv * nv)) / HW_Ln, cosV = sqrt(1 - sinT * sinT);
        float sinS = sqrt(max(0, 1 - sunUp * sunUp)) / HW_Ln, cosS = sqrt(1 - sinS * sinS);
#ifdef SOFT_PARTICLE
        float optical = thickM * (1.0 + saturate(dot(V, up)) / cosS);
#else
        float optical = thickM / cosS + thickM / cosV;
#endif
#ifdef SOFT_PARTICLE
        // rc3: the light's own path. thickM is the straight eye ray; at a beach's grazing view it is 3-5 times the refracted one, and a
        // knee-deep shallow lost its red and turned neon. Water bends the ray to within 48.6 degrees of the vertical, so the path is
        // the depth over the refracted cosine, down and back up. Never longer than before: a view straight down is unchanged.
        float viewPath = thickM;
        if (seaBody)
        {
            float cosG = sqrt(1.0 - (1.0 - saturate(elevation) * saturate(elevation)) / (HW_Ln * HW_Ln));
            viewPath = min(thickM, zM * (1.0 / cosG + 1.0 / cosS));
        }
#else
        float viewPath = thickM / max(nv, 0.15);
#endif
        float3 sigma = HW_SpectralSigma(zM);
        // surf-zone water at sea: stirred sediment and dissolved organics (Bricaud 1981) shorten the sight and take a little blue,
        // so the bed goes amber, olive, then deep teal instead of staying lit cyan. Lakes and rivers keep their own spectrum.
        if (seaBody)
        {
            float surfZone = 1.0 - smoothstep(4.0, 14.0, zM);
            sigma = sigma * (1.0 - 0.18 * surfZone) + float3(0.0, 0.0, 0.03) * (1.0 - smoothstep(0.4, 2.4, zM));
        }
        float3 Tbed = exp(-sigma * viewPath);
        float3 cover = 1.0 - Tbed;
        float opaque;
        if (!HW_Methane && !HW_Bloom)
            opaque = max(cover.r, max(cover.g, cover.b));
        else
        {
            opaque = 1 - (1 - HW_Lfloor) * exp(-HW_Lk * HW_Lmurk * HW_COLUMN * optical);
            opaque = 1 - (1 - opaque) * lerp(HW_SKYFILL, 1.0, shadow);
            cover = opaque;
            Tbed = 1.0 - cover;
        }
        // Same pigment as the underwater fog (body hue at 0.08), pulled toward a darker
        // ocean teal. The lit body is held down so daylight does not turn the sheet
        // into a bright pool while the column underneath stays dark.
        // 2026-12-26 THE LOW SUN (owner: the reference's colours when the sun is low, and the light through its water). Its light has crossed
        // the most air: gold on the glints and the foam, amber where it comes through a wave, the water between dark brown, not green.
        float lowSun = seaBody ? (1.0 - smoothstep(0.10, 0.45, dot(up, L))) * smoothstep(-0.06, 0.03, dot(up, L)) : 0.0;
        float3 sunTone = lerp(float3(1, 1, 1), float3(1.0, 0.46, 0.09), lowSun);
        // the path of the low sun: points of gold on the faces that catch it, not a white sheet
        sun *= sunTone * lerp(1.0, 0.30 * saturate(0.12 + dot(sun, float3(0.02, 0.02, 0.02))), lowSun);
        float sunGate = clamp((dot(up, L) + 0.1) / 0.4, 0.05, 1.0);
        float bodyMax = max(HW_Lbody.r, max(HW_Lbody.g, HW_Lbody.b));
        float3 fogRgb = (HW_Lbody / max(bodyMax, 1e-4)) * 0.08 * sunGate * lerp(HW_SKYFILL, 1.0, shadow);
        float3 ocean = fogRgb * HW_Locean * HW_Lgrade;
        if (liquid) ocean *= lerp(1.12, 0.74, saturate(dot(V, up)));
        if (seaBody) ocean *= float3(1.0, 1.30, 0.97);   // rc3: the open sea's scatter toward cerulean-teal; it read purple-navy under a warm sky
        bool wake = max(HW_WakeFillIn, max(HW_ExtraFoamIn, HW_WakeCrestIn)) > 0.002;
        bool textured = false;
        float4 wakeCells = 0.5;
        [branch] if (wake && footprint < 6.5)
        {
            textured = HW_HasFoamTex();
            float2 flow = float2(dot(HW_WakeFlowWorld, windS), dot(HW_WakeFlowWorld, sideS));
            wakeCells = HW_WakeCellular(p, flow, t, footprint, textured);
        }
        // Zhang, Lewis, Bissett, Johnson and Kohler 2004 (Appl. Opt. 43, 3122): the
        // lighter water in a ship wake is the submerged bubble cloud. The bubbles
        // are colorless. They raise the backscatter, so open-ocean water brightens
        // and shifts a little greener. Foam is only the fraction that has packed
        // at the surface, drawn later, on top of this.
        {
            float veil = smoothstep(.025, .50, HW_WakeFillIn);
            veil = max(veil, saturate(HW_ExtraFoamIn) * 0.28);
            float3 wakePigment = float3(0.42, 0.78, 0.90);
            float3 wakeOcean = fogRgb * wakePigment * HW_Lgrade + float3(0.012, 0.038, 0.042) * sunGate;
            ocean = lerp(ocean, wakeOcean, veil * 0.40 * (0.55 + 0.45 * wakeCells.g));
        }
        float3 moon = 0;
        if (moonStrength > 0 && dot(M, up) > 0 && dot(N, M) > 0)
        {
            float3 Hm = normalize(M + V);
            float nhm = max(dot(N, Hm), 1e-3);
            float slope2 = max(pixelVar, 0.006);
            float dm = exp(-(1 - nhm * nhm) / max(slope2 * nhm * nhm, 1e-4))
                     / (3.14159265 * slope2 * nhm * nhm * nhm * nhm);
            moon = moonColor * 0.75 * min(dm * HW_Fresnel(dot(V, Hm), 1, HW_Ln) / (4 * nv), 3.0);
        }
        float3 flash = 0;
        if (flashStrength > 0 && dot(flashDir, up) > 0.02)
        {
            float3 Hf = normalize(flashDir + V);
            float nhf = saturate(dot(N, Hf));
            float flashRough = max(pixelVar, .012);
            float lobe = pow(nhf, 2.0 / flashRough);
            flash = float3(.73, .83, 1.0) * flashStrength * (0.05 + 1.8 * lobe) *
                    saturate(dot(N, flashDir)) * (0.2 + 0.8 * F);
        }
        if ((hwDebug & 2) != 0) { sun = 0; moon = 0; flash = 0; }
        float3 bedTint = bodyLight * 0.22 + ocean;
        // rc4: the light the water itself sends back. It was near black offshore and left the shallows to the sand's colour (green over orange
        // sand). Backscatter follows the sun; bright and turquoise over a shallow bed, a deep teal-blue past it.
        if (seaBody)
        {
            float sunLit = dot(frame_.Light.directionalLightColor, float3(0.2126, 0.7152, 0.0722)) * frame_.Light.directionalLightDiffuseFactor * sunUp * lerp(0.35, 1.0, shadow);
            float shoal = 1.0 - smoothstep(2.0, 16.0, zM);
            bedTint += lerp(lerp(float3(0.0016, 0.0098, 0.0128), float3(0.0032, 0.0290, 0.0490), shoal), lerp(float3(0.0120, 0.0084, 0.0050), float3(0.0560, 0.0220, 0.0046), shoal), lowSun) * sunLit;
        }
        float3 rgb = env + sun + moon + flash + (1 - F) * (HW_Methane || HW_Bloom ? opaque * bedTint : cover * bedTint);
        float alpha = saturate(F + (1 - F) * opaque);
#ifdef SOFT_PARTICLE
        uint sceneWidth, sceneHeight;
        HW_SceneCopy.GetDimensions(sceneWidth, sceneHeight);
        if (!HW_Methane && !HW_Bloom && !farSea && sceneWidth > 0 && sceneHeight > 0 && zM < 24.0 && (hwDebug & 8) == 0)
        {
            float2 screenUv = vertex.position.xy / float2(sceneWidth, sceneHeight);
            float3 viewN = mul(N, (float3x3)frame_.Environment.view_matrix);
            float2 bend = viewN.xy * 0.018 * saturate(thickM / 1.2);
            float3 refracted = 0;
            float copyFade = 1.0 - smoothstep(20.0, 24.0, zM);
            float copyWeight = 0;
            [branch] if (copyFade > 0.001 && max(Tbed.r, max(Tbed.g, Tbed.b)) > 1.0 / 4096.0)
            {
                float2 bentUv = saturate(screenUv + bend);
                float usedSceneLin;
                if (HW_TexelValidatedRefract(screenUv, bentUv, linearDepth, dLin, zM, centerRaw, centerSceneLin, refracted, copyWeight, usedSceneLin)
                    && copyWeight > 0.01)
                {
                    float usedThick = min(max(linearDepth - usedSceneLin, 0.0) * length(vertex.wposition) / max(-linearDepth, 1e-3), 24.0);
                    float3 usedBedCam = vertex.wposition - V * usedThick;
                    float3 net = HW_SurfaceCausticRGBCore(zM, footprint, vertex.wposition, usedBedCam, centerBedDx, centerBedDy,
                                                                       V, L, up, windS, sideS, t, shadow);
                    // stronger on the sea's clear shallows (the owner: see them through the water), so its rainbow is held to a fringe there
                    if (seaBody) net = 1.55 * lerp(dot(net, float3(0.30, 0.45, 0.25)), net, 0.45) - 0.16 * smoothstep(0.1, 0.5, zM) * (1.0 - smoothstep(6.0, 12.0, zM)) * (1.0 - smoothstep(0.18, 0.55, footprint)); else net *= 0.58;
                    refracted *= (1.0 + net) * lerp(float3(1, 1, 1), float3(0.92, 0.46, 0.20), lowSun);
                    // RevaleWeather darkens wet sand down to a wave's trough and stops; through the water that edge was a grey stripe along the
                    // beach. All of the seabed is wet: bring the band back to the bed beside it. Only in a frame that coat was drawn in (ShoreCoatState): without it the whole bed flashed.
                    if (seaBody && HW_Night4.z > 0.01) refracted *= 1.0 + 0.85 * saturate(HW_Night4.z) * smoothstep(0.03, 0.16, zM) * (1.0 - smoothstep(0.40, 0.95, zM));
                }
            }
            HW_CompositeRefract(rgb, alpha, env, sun + moon + flash, F, refracted, bedTint, cover, copyWeight, copyFade);
        }
#endif
        float foam;
        if (HW_Methane)
        {
            // Methane's froth rafts (Hydro 2026-10-21, its own texture): the 0.13.0 path, unchanged
            foam = HW_Foam(p, zM, length(g), crest / max(crestWeight, 1e-4), footprint, t) * smoothstep(0.03, 0.18, elevation);
        }
        else
        {
            // Track 3 (Acerola / Atlas / Horvath 4-term crest SSS + Polish #5 sun-tinted dusk ramp):
            foam = HW_CrestFoam(meshHeight, dot(gMesh, gMesh), footprint, cell,
                                crestWidth, slopeFootprint)
                 * smoothstep(.08, .60, zM);
            [branch] if (foam > .001) foam *= HW_FoamBreakup(p, t, packet, footprint);
            float sssFoamHint = max(foam, max(HW_CrestFoamIn, 0.0));
            [branch] if (liquid && footprint < 0.85 && (meshHeight > 0.04 || sssFoamHint > 0.05) && dot(L, up) > 0.0)
            {
                float3 sunC = frame_.Light.directionalLightColor * frame_.Light.directionalLightDiffuseFactor;
                float3 sunT = sunC / max(dot(sunC, float3(0.2126, 0.7152, 0.0722)), 1.0);
                rgb += HW_AcerolaCrestSSS(N, V, L, up, meshHeight, zM, sssFoamHint, footprint)
                     * lerp(float3(1, 1, 1), float3(9.0, 1.10, 0.25), lowSun) * sunT * smoothstep(0.0, 0.12, dot(L, up)) * (1.0 - F)
                     * shadow * HW_SampleCloudShadowDual(vertex.wposition);
            }
        }
        // the sun comes through a wave where it is thin: all of a breaker's ridge, most at its lip, and the tops of the sea's own crests when the
        // sun is low. Seen on the face turned to the eye. Green by day (the red is gone in a metre), amber when the light is.
        [branch] if (seaBody && dot(L, up) > -0.02)
        {
            float3 Vh = V - up * dot(V, up);
            float facing = smoothstep(-0.05, 0.50, dot(N, Vh * rsqrt(max(dot(Vh, Vh), 1e-4))));
            // open crests only between the eye and the sun: away from it the amber lay on the sea in patches
            float toSun = saturate(dot(L - up * dot(L, up), -Vh) / max(length(L - up * dot(L, up)) * length(Vh), 1e-3));
            float glow = lowSun * 0.22 * smoothstep(0.1, 2.2, meshHeight / max(HW_StormIn.y, 0.12)) * facing * toSun * toSun * toSun * (1.0 - smoothstep(1.5, 8.0, footprint));
            if (HW_BreakIn.y > 0.04)
            {
                float sbn = HW_BreakIn.x / HW_BreakIn.y;
                float ridge = exp(-(sbn + 0.15) * (sbn + 0.15) / 1.3) * smoothstep(0.05, 0.28, HW_BreakIn.y) * (1.0 - 0.65 * HW_BreakIn.w);
                float lipT = smoothstep(0.15, 0.9, HW_BreakIn.z) * (1.0 - HW_BreakIn.w) * exp(-(sbn - 0.05) * (sbn - 0.05) / 0.30);
                glow = max(glow, max(lipT, ridge * lerp(0.35, 1.0, facing) * lerp(0.45, 1.0, lowSun)));
            }
            float through = 0.38 + 0.62 * pow(saturate(dot(L, -V) * 0.5 + 0.5), 1.6);
            rgb += lerp(float3(0.006, 0.040, 0.036), float3(0.104, 0.0410, 0.0085), lowSun) * dot(frame_.Light.directionalLightColor, float3(0.2126, 0.7152, 0.0722))
                 * frame_.Light.directionalLightDiffuseFactor * glow * through * (1.0 - F) * lerp(0.3, 1.0, shadow) * lerp(1.0, HW_SampleCloudShadowDual(vertex.wposition), 0.8);
        }
        float shore = 0;
        [branch] if (liquid && zShore > 0.015 && zShore < (HW_BreakIn.y > 0.03 ? 3.1 : 1.85) && drySurf > 0.01 && (hwDebug & 1) == 0 && footprint < 0.95)
        {
            if (!wake) textured = HW_HasFoamTex();
            float phase;
            if (HW_SwashPhase >= 0.0) phase = HW_SwashPhase;
            else { phase = fmod(HW_SHORE_W * t, 6.2831853); HW_SwashSet = sin(t * 0.23009711); }
            if (dot(HW_ShoreInwardW, HW_ShoreInwardW) > 1e-4)
            {
                float2 sd = float2(dot(HW_ShoreInwardW, windS), dot(HW_ShoreInwardW, sideS));
                float sdL2 = dot(sd, sd);
                HW_ShoreDirP = sdL2 > 1e-6 ? sd * rsqrt(sdL2) : float2(1.0, 0.0);
                HW_WindwardIn = saturate(0.5 + 0.5 * HW_ShoreDirP.x);
            }
            else
            {
                HW_ShoreDirP = float2(1.0, 0.0);
                HW_WindwardIn = 0.75;
            }
            HW_ShoreSlopeP = float2(dot(HW_ShoreSlopeW, windS), dot(HW_ShoreSlopeW, sideS));
            shore = HW_CellularShore(zShore, p, phase, zShoreFw, cliffW, surgeCue, footprint, textured, HW_ShoreLace);
        }
        // 2026-10-23 the storm sea (HW_StormIn: Hopeless Water's GPU sea only): whitecaps and foam streaks by the wind, and the
        // light through the crests
        float stormTex = 1.0;
        float seaThick = -1.0;                                  // the Fourier sea's caps: how thick their bubbles are (-1: not that sea)
        [branch] if (HW_StormIn.x > 0)
        {
            // foam is bubbles: a little texture in its white. 2026-10-24: filtered to its mean as a pixel outgrows its ~1 m cells (it
            // sparkled there, as HW_FoamBreakup's did before Revale filtered it), and not read at all past that (the far path)
            float bub = .5, bubFade = smoothstep(.3, 1.2, footprint);
            float2 stormDrift = float2(max(0.25, 0.04 * HW_StormIn.x) * t, 0.09 * t);
            [branch] if (bubFade < 1) bub = HW_Noise((p - stormDrift) * 0.9 + 3.3);
            stormTex = 0.80 + 0.20 * lerp(bub, .5, bubFade);
            float hS = dot(vertex.wposition, up) - bd.Color.g;
            if (HW_StormIn.y <= 0) hS = 0;
            [branch] if (HW_CrestFoamIn >= 0)
            {
                float2 lace = HW_CrestLace(p, t, HW_CrestScoreIn, HW_CrestFoamIn, HW_StormIn.x, footprint, HW_HasFoamTex());
                foam = lace.x; seaThick = lace.y;
            }
            else foam = max(max(foam, HW_FaceLace(gMesh, p, t, max(u10, HW_StormIn.x), footprint)), HW_StormFoamCover(p, hS, t, footprint));
        }
        else if (HW_CrestFoamIn >= 0)
        {
            // Track 3 (EasyWaterscape): decouple crest foam edge smoothing from low-g choppiness damping
            float fftFoam = HW_CrestFoamIn * HW_FoamBreakup(p, t, 0.72, footprint);
            fftFoam *= smoothstep(0.04, 0.22, fftFoam);
            foam = max(foam, fftFoam);
        }
        [branch] if (wake)
            foam = max(foam, max(HW_BowLace(p, footprint, wakeCells), HW_WakeCrestFoam(p, footprint, wakeCells)));
        if ((hwDebug & 1) != 0) foam = 0;
        // Rapids (Hydro 0.5.0): fast water foams in streaks drawn out along the current.
        float rapids = saturate((flowV - HW_RAPIDS) / 2.5);
        float streak = saturate(0.5 + 0.5 * sin(p.y * 2.3 + crest * 1.7) * sin((p.x - flowV * t) * 0.35));
        foam = saturate(max(foam, rapids * (0.25 + 0.75 * streak)));
        float ribbon = wake && (hwDebug & 1) == 0 ? HW_WakeRibbon(p, footprint, wakeCells) : 0.0;
        float thickFoam = max(max(foam, ribbon), shore);
        float3 nFoam = normalize(lerp(up, N, 0.55));
        float relief = 0.0;
        [branch] if (liquid && thickFoam > 0.15 && footprint < 0.95 && dot(L, up) > 0.02)
        {
            if (!wake && shore == 0.0) textured = HW_HasFoamTex();
            float2 Lplane = float2(dot(L, windS), dot(L, sideS));
            float foamLod = HW_FoamMip(footprint);
            float2 wakeDrift = float2(dot(HW_WakeFlowWorld, windS), dot(HW_WakeFlowWorld, sideS));
            float wakeLen2 = dot(wakeDrift, wakeDrift);
            float2 foamDrift = wake && wakeLen2 > 1e-4
                ? wakeDrift * min(1.0, 3.5 * rsqrt(max(wakeLen2, 1e-6)))
                : float2(max(0.28, 0.06 * u10), 0.05);
            float2 uvR = (p - foamDrift * t) / 7.0;
            float baseRim = HW_FoamTap(uvR, foamLod, textured).r;
            float rim = HW_FoamTap(uvR + Lplane * (0.14 / 7.0), foamLod, textured).r;
            relief = (baseRim - rim) * 0.32;
        }
        float3 foamAlb = lerp(float3(.78, .82, .83) * stormTex, float3(.70, .75, .76), shore);
        if (seaThick >= 0.0) foamAlb = lerp(lerp(float3(.40, .50, .52), float3(.74, .79, .80), seaThick), float3(.70, .75, .76), saturate(max(shore, ribbon)));   // a fresh breaking lip is close to white
        float3 foamLit = AmbientDiffuse(foamAlb, nFoam, -1) * frame_.Light.ambientDiffuseFactor
                     * (1.0 + min(relief, 0.0) * float3(1.0, 0.7, 0.35))
                     + foamAlb / 3.14159265 * saturate(dot(nFoam, L) + relief) * frame_.Light.directionalLightColor * sunTone
                     * frame_.Light.directionalLightDiffuseFactor * shadow;
        // bubbles pass the low sun on: foam between it and the eye glows, it does not go grey
        foamLit += float3(0.030, 0.0120, 0.0024) * dot(frame_.Light.directionalLightColor, float3(0.2126, 0.7152, 0.0722)) * frame_.Light.directionalLightDiffuseFactor * lowSun * (0.35 + 0.65 * saturate(dot(L, -V))) * lerp(0.3, 1.0, shadow);
        if (liquid) foamLit += 0.18 * (sun + env * 0.25) * (1.0 - 0.65 * thickFoam);
        float coverFoam = max(foam, ribbon);
        rgb = lerp(rgb, foamLit, coverFoam);
        alpha = saturate(alpha + coverFoam * (1.0 - alpha));
        float shoreOverlay = saturate((shore - coverFoam) / max(1.0 - coverFoam, 1e-4));
        float3 shoreRgb = max(foamLit, 0.0) * shoreOverlay;
        rgb = rgb * (1.0 - shoreOverlay) + shoreRgb;
        alpha = saturate(alpha * (1.0 - shoreOverlay) + shoreOverlay);
        HW_ShoreFoamDelta = float4(shoreRgb, shoreOverlay);
        float meniscusTop = HW_Meniscus();
        rgb += float3(0.03, 0.05, 0.06) * meniscusTop * 0.35;
        alpha = saturate(alpha + meniscusTop * 0.08);
        if (HW_Bloom)
        {
            // the bloom's light: where the water is stirred (foam at crests, rapids, current, the slopes of wakes and
            // swimmers over the calm's), faint at rest, and only once the sun is down
            float night = saturate((0.05 - dot(up, L)) / 0.15);
            // the MESH's slope (gMesh): wakes, splashes, ripples and swell -- not the detail waves, which ride every calm surface
            // 0.14.0: the white foam is now only the drawn crests' (Revale's visual21-43), far sparser than 0.13's froth; the
            // disturbance that lights the bloom is still 0.13's (shore contact and broken crests, HW_Foam over the atlas's foam
            // alpha), so the glow the owner chose stays where it was. It is light only: nothing white is drawn from it.
            float disturbed = HW_Foam(p, zM, length(g), crest / max(crestWeight, 1e-4), footprint, t) * smoothstep(0.03, 0.18, elevation);
            float stir = saturate(max(max(max(max(foam, ribbon), disturbed), rapids), max(flowV / HW_GLOW_FLOW, (length(gMesh) - HW_GLOW_SLOPE0) * HW_GLOW_SLOPEK)));
            rgb += HW_GLOW_RGB * lerp(HW_GLOW_REST, HW_GLOW_STIRRED, stir) * night;
        }
        return float4(rgb, alpha);
    }
    else
    {
        // From below (Revale, visual9-43). The chop here is only the detail waves, which are continuous in
        // world position. The triangle's own slope is left out, so the grid facets do not each take a
        // different light. Soft edges are also skipped under the sheet.
        //
        // The view through the surface. Real water bends the view ray at n = 1.333, which leaves only
        // Snell's window (48.6 deg around overhead) to see out of; beyond it is total internal reflection.
        // Each liquid's refractive index sets its view cone. Outside the cone, reflected water replaces
        // the sky. Fresnel and moving normals soften the boundary.
        float2 gd = gDetail;
        // Dominant swell carrier (longest analytic band), not noisy per-facet mesh normals.
        float kS = 6.2831853 / HW_DETAIL[0].x;
        float2 dS = float2(cos(HW_DETAIL[0].y), sin(HW_DETAIL[0].y));
        float swellPh = kS * dot(dS, p) - sqrt(HW_G * kS) * t + HW_DETAIL[0].z;
        float swell = 0.11 * cos(swellPh);
        gd += swell * dS;
        // the mesh slope, which carries the wake, is mixed in gently so the underside shows the
        // displacement. The full slope is what drew each grid facet as its own light.
        // v0.2.5: include real 3D FFT/mesh swell slope (gMesh * 0.65) in Nr so ocean waves physically warp
        // Snell's 48.6 deg critical cone (Lynch 2015: wave slopes expand/dent the rim into glittering facets),
        // and evaluate Fresnel F + critical transmission transW from the same Nr for a crisp rim.
        float2 gWave = gd + gMesh * 0.65;
        float3 Nr = normalize(up - (t1 * gWave.x + t2 * gWave.y) * HW_REFRACT_GAIN);
        float nvR = saturate(dot(-V, Nr));
        float F = HW_Fresnel(nvR, HW_Ln, 1);
        float chop = saturate(length(gWave) * 3.5);
        float eyeD = HW_EyeDepthIn > -1e5 ? max(HW_EyeDepthIn, 0.0) : max(dot(vertex.wposition, up), 0.0);
        // Total internal reflection looks DOWN into the dark ocean abyss (~2-6% of sky radiance, Mobley §4.2)
        // rather than sampling the bright above-water daytime sky cubemap: preserves true dark-ring contrast.
        float3 tirWaterCol = HW_WaterFogColour(vertex.wposition, up);
        float rimCatch = smoothstep(0.46, 0.66, nvR) * (0.25 + 0.75 * chop);
        float3 lit = bodyLight * (0.14 + 0.10 * chop)
                   + tirWaterCol * (0.10 + 0.07 * exp(-eyeD * 0.06) + rimCatch * 0.22);

        // The water between the eye and this point, exactly as the engine fogs everything else under
        // water (frame_.Fog, per channel when FogShader's tag is in the density): the far TIR surface melts
        // into deep pelagic water, while direct Snell-window sky/clouds undergo slant-path Beer-Lambert extinction.
        float dist = length(vertex.wposition);
        float3 fogK = HW_UnderFogSpectrum(frame_.Fog.density);
        float3 fogF = frame_.Fog.mult * (1 - exp(-min(dist, 1000.0) * frame_.Fog.density * fogK));

        // Nearby shore and ships are shown through the surface with the water part of their ray fogged.
        // The deferred light pass now blends very distant planet geometry into sky while submerged,
        // concealing the moon disc even when the camera banks away from the drawn water mesh.
        bool skyBehind = true;
#ifdef SOFT_PARTICLE
        {
            float raw = Depth[vertex.position.xy].r;
            skyBehind = raw <= 1e-7 || raw >= 1 - 1e-7;
        }
#endif
        float3 Tr = refract(-V, -Nr, HW_Ln);
        // Physical critical cosine cos(48.61 deg) = 0.6612: tight transition lets exact Fresnel F drive the glittering rim.
        float transW = smoothstep(0.635, 0.680, nvR);
        if (dot(Tr, Tr) < 1e-8) Tr = reflect(-V, -Nr);
        float3 sky = 0, sunGlint = 0, moonGlint = 0;
        if (transW > 0.001)
        {
            Tr = normalize(Tr);
            float3 Ts = Tr; Ts.x = -Ts.x;
            sky = HW_SnellWindowSky(Tr, Ts, L, up);
            // Depth- and slant-angle Beer-Lambert transmittance along dist = eyeD / cos(theta):
            // shallow dives keep crisp blue sky & white clouds; deeper dives & slanted 48.6 deg rim shift cyan-teal.
            float3 snellSigma = HW_SpectralSigma(eyeD) * float3(0.30, 0.12, 0.07);
            float3 snellAtten = exp(-snellSigma * min(dist, 120.0));
            sky *= snellAtten;
            // The sun through the surface: a lobe around the bent ray, broadened by unresolved slope so it
            // breaks into glints on the chop.
            float3 sunT = 0;
            if (dot(L, up) > 0)
            {
                float spread = 2.5e-4 + 0.5 * pixelVar;
                float D = min(exp((dot(Tr, L) - 1) / spread) / (6.2831853 * spread), 2000);
                sunT = frame_.Light.directionalLightColor * frame_.Light.directionalLightSpecularFactor * shadow * D;
            }
            float sunVis = saturate(dot(L, up));
            float skyDim = saturate(frame_.Light.directionalLightDiffuseFactor);
            sunT *= sunVis * skyDim;
            if (moonStrength > 0 && dot(M, up) > 0)
            {
                // Broad wave-bent glow, not a second moon disc. Its underwater path is
                // handled after the general fog so the light remains visible at ~20 m.
                float spreadM = 0.006 + pixelVar;
                moonGlint = (1 - F) * moonColor * 0.55 * exp((dot(Tr, M) - 1) / spreadM);
            }
            // Revale's visual34: do not cancel the water-column extinction. That compensation made a
            // depth-amplified, circular sun patch on the underside.
            sunGlint = (1 - F) * sunT * 0.18 * transW * snellAtten;
        }
        float alpha;
        float3 rgb;
        float tirWeight = lerp(1.0, F, transW);
        float snellCore = saturate(1.0 - tirWeight);
        float skyShare = skyBehind ? 1.0 : 0.0;
#ifdef SOFT_PARTICLE
        float3 refracted = 0;
        float geomWeight = 0;
        bool copied = false;
        [branch] if (tirWeight < 1.0 && !HW_Methane && !HW_Bloom && !farSea && (hwDebug & 8) == 0)
            copied = HW_UndersideRefract(vertex.position.xy, linearDepth, Nr, up, transW, refracted, geomWeight);
        if (copied)
        {
            skyShare = 1.0 - geomWeight;
            // Combine TIR + analytic sky for skyShare; refracted geometry is already deferred-fogged and added below.
            rgb = tirWeight * lit + (1.0 - tirWeight) * skyShare * sky + sunGlint * skyShare;
            alpha = 1.0 - (1.0 - tirWeight) * geomWeight;
        }
        else
#endif
        if (skyBehind)
        {
            // With only pre-atmosphere sky behind this pixel, the surface supplies the entire view.
            // transW=0 is pure internal reflection; transW=1 admits (1-F) refracted sky.
            rgb = tirWeight * lit + (1.0 - tirWeight) * sky + sunGlint;
            alpha = 1.0;
        }
        else
        {
            // Premultiplied fallback for unbound scene copy (including MSAA). TIR must still be opaque.
            alpha = tirWeight;
            rgb = tirWeight * lit;
        }
        // v0.2.5/v0.2.13: suppress opaque surface foam/meniscus decals inside Snell's window and advect
        // underside wake/thruster foam along the radial outwash flow so underwater craters show wispy,
        // living foam trails blended with the pelagic ceiling instead of flat stationary grey pancakes.
        float2 underFlow = float2(dot(HW_WakeFlowWorld, windS), dot(HW_WakeFlowWorld, sideS));
        float underFlow2 = dot(underFlow, underFlow);
        float2 underDrift = underFlow2 > 1e-4
            ? underFlow * min(1.0, 3.5 * rsqrt(max(underFlow2, 1e-6)))
            : float2(0.45, 0.14);
        float2 pUnder = p - underDrift * t;
        float underWhite = max(HW_UnderWakeCrestFoam(pUnder, footprint), max(HW_UnderBowLace(pUnder, footprint), HW_UnderWakeRibbon(pUnder, footprint)));
        underWhite *= lerp(1.0, 0.04, snellCore);
        float3 underFoamCol = tirWaterCol * 1.45 + float3(0.24, 0.38, 0.42) * 0.36;
        rgb = lerp(rgb, underFoamCol, underWhite * 0.40);
        alpha = saturate(alpha + underWhite * 0.35);
        float meniscus = HW_Meniscus() * (1.0 - 0.96 * snellCore);
        rgb += float3(0.03, 0.05, 0.06) * meniscus * 0.35;
        alpha = saturate(alpha + meniscus * 0.08);

        // Fog by the water between this point and the eye. Inside Snell's window, sky+sunGlint already carry
        // slant-path Beer-Lambert transmittance above, so dial down the 30x-boosted opaque fogC veil to preserve
        // real cloud & blue-sky clarity; outside Snell's window (TIR), keep full fogT so far water melts into pelagic blue.
        float3 fogT = saturate(fogF) * lerp(1.0, 0.14, snellCore);
        float3 fogC = tirWaterCol;
#ifdef SOFT_PARTICLE
        if (copied)
        {
            float geomShare = (1.0 - tirWeight) * geomWeight * (1.0 - underWhite * 0.62);
            float surfAndSkyCov = saturate(1.0 - geomShare);
            rgb = rgb * (1 - fogT) + fogC * fogT * surfAndSkyCov + refracted * geomShare;
            alpha = 1.0;
        }
        else
#endif
        if (skyBehind)
        {
            rgb = rgb * (1 - fogT) + fogC * fogT;
            alpha = 1.0;
        }
        else rgb = rgb * (1 - fogT) + fogC * fogT * alpha;
        // Moonlight scattering is weaker and wider than the surface sun lobe. Applying its
        // own extinction after the general fog keeps the light visible without the moon disc.
        rgb += moonGlint * skyShare * exp(-0.035 * dist);
        return float4(rgb, alpha);
    }
}

// The soft edge where the water meets the ground, as the engine's CalculateColor does it.
float4 HW_SoftEdge(VsOut vertex, float linearDepth, float4 c)
{
#ifdef SOFT_PARTICLE
    // Preserve the underside edge bypass; its visual effect needs an in-game comparison.
    float3 up = normalize(BillboardBuffer[vertex.index].normal);
    float3 V = normalize(-vertex.wposition);
    if (HW_EyeUnder(V, up))
        return c;
    if (BillboardBuffer[vertex.index].Color.a < -0.5)     // the far sea: the depth buffer cannot resolve it (Hydro 0.8.1)
        return c;
    float depth = Depth[vertex.position.xy].r;
    if (depth <= 1e-7)
        return c;
    float targetDepth = linearize_depth(depth, frame_.Environment.projection_matrix);
    float depthFade = CalcSoftParticle(HW_SOFT_SCALE, targetDepth, linearDepth);
    c *= depthFade;
#ifdef HW_GPU_SURFACE
    // The body thins at terrain contact; only its foam overlay can reach past that feather.
    // On steep carved rock walls (cliffF -> 1), keep a tight 4 cm contact anti-alias instead of
    // fading sideways views (dot(V, up) -> 0) into a shimmering transparent strip along the cliff face.
    {
        float rngF = length(vertex.wposition);
        float gapF = min(max(linearDepth - targetDepth, 0) * rngF / max(-linearDepth, 1e-3), 1e4);
        float cliffF = saturate(vertex.hw_shore.x);
        float zF = gapF * max(dot(V, up), cliffF * 0.65);
        float knownF = saturate(vertex.hw_shore.y) * (1.0 - saturate((rngF - 250.0) / 150.0));
        float edgeSpan = lerp(0.20, 0.04, cliffF);
        float bodyEdge = smoothstep(0.0, edgeSpan, zF);
        // rc3: on a known beach the sheet ends within 5 cm of depth, not in a 20 cm haze (the body is already clear there)
        float beachW = knownF * (1.0 - cliffF);
        bodyEdge = max(bodyEdge, smoothstep(0.0, 0.05, zF) * beachW);
        float fadeB = max(depthFade, smoothstep(0.0, 0.05, zF) * beachW);
        c *= fadeB / max(depthFade, 1e-3);
        depthFade = fadeB;
        float lipEdge = bodyEdge;
        if (zF > 0.015 && HW_WetCover > 0.02)
            lipEdge = max(bodyEdge, smoothstep(0.0, edgeSpan, zF + (HW_ShoreLace - 0.5) * 0.10 * (1.0 - cliffF)));
        c = c * lerp(1.0, bodyEdge, knownF)
          + HW_ShoreFoamDelta * (depthFade * knownF * (lipEdge - bodyEdge));
    }
#endif
#endif
    return c;
}

// ---- 0.11.0 THE SURF (Hydro, Surf.cs / SurfDraw.cs). The owner's beach recording: spilling bores with a wide
// surf zone of several lines at once, lacy foam with dark holes left behind each bore and drifting, swash sheets
// running up the beach with a lace edge and back, leaving dark glossy sand. The CPU solves where and how big
// (refraction, shoaling, breaking, Stockdon's run-up); here each wave is whitened where it has broken.
static const float HW_SURF_TAU = 9.0;        // s: a broken wave's foam fades by e over this (CHOSEN; lace lasts many waves)
static const float HW_SURF_ROLLER = 1.5;     // the roller's length over the bore's height (CHOSEN; Svendsen's roller area 0.9 H^2)
static const float HW_SURF_DRIFT = 0.12;     // m/s: the foam's slow drift shoreward (CHOSEN)
static const float HW_SWASH_GLOSS = 4.0;     // s: sand the backwash has just left stays mirror-wet this long (CHOSEN)
static const float HW_SURF_TILE = 7.0;       // m across one tile of the surf's texture (512 px: lace holes ~0.1-1 m, CHOSEN against the recording)
static const float HW_SURF_FRESH = 1.3;      // s: a bore's whitewater stays dense this long behind its roller before it tears into lace (CHOSEN)

// The surf's own texture (bound as TextureAtlas on the surf material): A lace, R white water, G bubbles, B streaks,
// all read back linear. Two reads -- the tile and a 1.618x larger one turned 37 deg -- so the 4 m tile never repeats
// visibly; combined by max, so a threshold t keeps a share 1 - t^2 (each channel is rank-equalised: uniform).
// The game's LinearSampler clamps (VRage.Render11 MySamplerStateManager, address mode 3): the tile is wrapped here
// (it is seamless), and the mip is the pixel's footprint (SampleLevel: no derivative across the wrap).
float4 HW_SurfTex(float2 p, float footprint)
{
    float2 uv = p / HW_SURF_TILE;
    float2 uv2 = float2(0.7986 * uv.x - 0.6018 * uv.y, 0.6018 * uv.x + 0.7986 * uv.y) / 1.618 + float2(0.37, 0.71);
    float lod = max(0, log2(max(footprint * 512 / HW_SURF_TILE, 1)));
    float4 a = TextureAtlas.SampleLevel(LinearSampler, frac(uv), lod);
    float4 b = TextureAtlas.SampleLevel(LinearSampler, frac(uv2), max(0, lod - 0.694));
    return max(a, b);
}

// The threshold that leaves a share 'cover' of a max-of-two-uniforms mask.
float HW_Cover(float cover) { return sqrt(saturate(1 - cover)); }

// Wave n's height over the rms at world-frame point p: SurfMath.WaveQ, the same numbers (Rayleigh heights, in
// groups, wandering along the crest).
float HW_WaveQ(int n, float2 p)
{
    float u = max(0.002, HW_Hash(int2(n, 7919)));
    float q = sqrt(-log(u));
    float grp = 0.72 + 0.56 * HW_Noise(float2(n / 6.5, 3.5));
    float along = 0.78 + 0.44 * HW_Noise(p / 45.0 + float2(n * 0.37, n * 0.61));
    return q * grp * along;
}

// The light a white diffuse surface (foam, wet sand) gets: the sky's and the sun's, the sun shadowed.
float3 HW_DiffuseLight(VsOut vertex, float3 up, float3 albedo)
{
    float3 V = normalize(-vertex.wposition);
    float3 L = -frame_.Light.directionalLightVec;
    float shadow = 1;
#if defined(HW_PS_SHADOW)
    shadow = HW_Shadow(vertex.wposition, up, L);
#elif defined(LIT_PARTICLE)
    shadow = saturate(dot(vertex.light - AmbientDiffuse(V, -1.0f) * frame_.Light.ambientDiffuseFactor, float3(1, 1, 1) / 3));
#endif
    float sunUp = max(0.05, dot(up, L));
    return AmbientDiffuse(albedo, up, -1) * frame_.Light.ambientDiffuseFactor
         + albedo / 3.14159265 * sunUp * frame_.Light.directionalLightColor * frame_.Light.directionalLightDiffuseFactor * shadow;
}

// The foam of the surf zone (marker -2.5). texcoord: (the peak component's phase in time, rho); Color: (unbroken rms
// height m, period s, the waves' heading in the phase frame); Reflective: the fade with distance.
float4 HW_SurfPixel(VsOut vertex, float footprint)
{
    BillboardData bd = BillboardBuffer[vertex.index];
    float3 up = normalize(bd.normal);
    float theta = vertex.texcoord.x, rho = max(vertex.texcoord.y, 1e-3);
    float hrms = max(bd.Color.r, 1e-3), T = max(bd.Color.g, 0.5), dirA = bd.Color.b, fade = saturate(bd.reflective);
    float3 phaseUp = HW_UnpackUp(bd.SoftParticleDistanceScale);
    float3 pt1, pt2; HW_Frame(phaseUp, pt1, pt2);
    float3 wp = HW_LocalWorldPos(vertex.wposition);
    float2 p = float2(dot(wp, pt1), dot(wp, pt2));
    float2 kd = float2(cos(dirA), sin(dirA));
    float t = frame_.frameTime;
    // the latest bore front passed here dt0 s ago (wave n); fronts are at w t = 2 pi n (SurfField.Eta)
    float wt = -theta, cyc = wt / 6.2831853, nf = floor(cyc), fr = cyc - nf;
    int n = (int)nf;
    float dt0 = fr * T;
    float h = hrms / (0.78 * rho);                               // the depth, back from rho = hrms / 0.78 h
    float c = sqrt(HW_G * max(h, 0.02));                         // a bore's speed (shallow water)
    // the last three waves: each broke here if its own unbroken height passed 0.78 h (q rho > 1)
    float residual = 0, roller = 0, fresh = 0;
    [unroll] for (int m = 0; m < 3; m++)
    {
        float q = HW_WaveQ(n - m, p);
        float broke = saturate((q * rho - 1) / 0.12);
        float age = dt0 + m * T;
        residual += broke * exp(-age / HW_SURF_TAU);
        if (m == 0)
        {
            float H = min(q * hrms, 0.78 * h);                     // its own height (SurfMath.BoreHeight's onset)
            float tr = HW_SURF_ROLLER * H / c;                   // s the roller takes to pass
            float ragged = (HW_Noise(p * 0.9 + float2(n * 1.7, 0)) - 0.5) * 0.35 * tr;   // a torn front, not a ruled line
            roller = broke * (1 - smoothstep(0.55 * tr, tr, dt0 + ragged)) * step(-ragged, dt0 + 0.05);
            fresh = broke * (1 - smoothstep(0.3 * HW_SURF_FRESH, HW_SURF_FRESH, dt0 + ragged - tr)) * step(-ragged, dt0 + 0.05);
        }
    }
    // the older waves, on average: the share of waves that break here (Rayleigh: exp(-(1/rho)^2))
    float qb = exp(-1.0 / (rho * rho));
    residual += qb * exp(-(dt0 + 3 * T) / HW_SURF_TAU) / (1 - exp(-T / HW_SURF_TAU));
    // the surface's water parcels: back and forth with each wave (the orbit's excursion, shallow water: a / k h) and slowly ashore
    float k = 6.2831853 / (T * c);
    float sway = min(0.5 * hrms * 1.41421356 / max(k * h, 0.15), 0.3 / k) * sin(wt);   // capped: a bore's flow is at its front
    float2 parcel = p - kd * (sway + HW_SURF_DRIFT * t);
    float4 tex = HW_SurfTex(parcel, footprint);
    // lace: the foam's cover thins as it ages -- the strands last, the holes open from their middles
    // every wave breaking here keeps the sum at 1 / (1 - e^(-T/tau)): normalised, an inner surf is ~3/4 covered
    float cover = saturate(residual * (1 - exp(-T / HW_SURF_TAU))) * 0.75;
    float t0 = HW_Cover(cover);
    float lace = cover > 0.005 ? smoothstep(t0, t0 + 0.05 + 0.1 * saturate(footprint / 0.05), tex.a) : 0;
    // the roller: white water over ~92 % of it, pocked with small dark pores, torn at its edges
    float wcov = saturate(max(roller, 0.85 * fresh));
    float tw = HW_Cover(0.92 * wcov);
    float white = wcov > 0.005 ? smoothstep(tw, tw + 0.08, tex.r) : 0;
    float foam = max(white, lace * 0.9) * fade * saturate(1 - footprint / 3.0);
    if (foam <= 0.002) return 0;
    float3 V = normalize(-vertex.wposition);
    if (dot(V, up) < 0)
    {
        // v0.2.5: clear surf-foam decal overlays out of Snell's window when looking up from underwater.
        float snellSurf = smoothstep(0.60, 0.69, saturate(dot(-V, up)));
        foam *= (1.0 - 0.92 * snellSurf);
        if (foam <= 0.002) return 0;
    }
    float3 alb = lerp(float3(0.80, 0.82, 0.82), float3(0.92, 0.94, 0.95), white);
    float3 lit = HW_DiffuseLight(vertex, up, alb);
    if (dot(V, up) < 0) lit *= 0.5;                              // from below: lit through the water
    return float4(lit * foam, foam);
}

// 2026-10-21 (Hopeless Worlds) THE ICE (marker -7.75): a sheet over frozen water, from its thickness (Color.a, m) and the
// snow lying on it (Color.r, 0..1). Thin ice is clear and dark -- "black ice", the water shows through it; thicker ice
// turns white from the bubbles and cracks frozen into it (at ~30 cm it is opaque white-blue); thermal cracks show as thin
// bright lines; its surface is a glossy reflector at ice's Fresnel (n = 1.31) unless snow covers it. Opaque from 12 cm
// (IceLook.Opaque): the plugins then draw no water under it.
// 2026-10-29 Color.g: how far spring has candled it (0..1, IceSeason): rotten ice is grey, granular and dull, wet; its snow melted first.
float4 HW_IcePixel(VsOut vertex, float footprint)
{
    BillboardData bd = BillboardBuffer[vertex.index];
    float3 up = normalize(bd.normal);
    float h = max(bd.Color.a, 0), rot = saturate(bd.Color.g), snow = saturate(bd.Color.r) * (1 - rot);
    float3 wp = HW_LocalWorldPos(vertex.wposition);
    float3 t1, t2; HW_Frame(up, t1, t2);
    float2 p = float2(dot(wp, t1), dot(wp, t2));
    float white = saturate(h / 0.30);
    float n1 = HW_Noise(p * 0.35), n2 = HW_Noise(p * 1.7 + 11.3);
    float crack = (saturate(1 - abs(n1 - 0.5) * 40) * 0.6 + saturate(1 - abs(n2 - 0.5) * 60) * 0.3) * saturate(1 - footprint / 0.5);
    float3 alb = lerp(float3(0.16, 0.22, 0.27), float3(0.80, 0.86, 0.92), white);
    alb = lerp(alb, float3(0.92, 0.95, 0.98), crack * saturate(h / 0.05) * 0.7);
    alb = lerp(alb, float3(0.95, 0.96, 0.98), snow);
    alb = lerp(alb, float3(0.45, 0.48, 0.51) * (0.9 + 0.2 * n2), rot * 0.85);
    float a = max(saturate(0.30 + 0.70 * saturate(h / 0.12)), snow);
    float3 lit = HW_DiffuseLight(vertex, up, alb);
    float3 V = normalize(-vertex.wposition);
    float nv = max(dot(up, V), 0.02);
    float F = HW_Fresnel(nv, 1, 1.31) * (1 - snow) * (1 - 0.6 * rot);
    float3 R = -reflect(V, up); R.x = -R.x;
    float3 env = SampleIBL(R, 1.0, -1) * F * frame_.Light.ambientSpecularFactor;
    if (dot(V, up) < 0) { lit *= 0.35; env = 0; a = max(a, 0.6); }   // from below: the ice's underside, lit through it
    // stage 3 (2026-10-21): no fade with distance -- a polar sea's ice is seen from afar (the far layer draws it), and only the
    // cracks need to go as the pixel grows (they do, above). Was: everything x saturate(1 - footprint / 4), gone by ~3 km.
    return float4(lit * a + env, a);
}

// The swash on the beach (marker -2.75). texcoord: (the bores' phase at the still-water line, metres up the beach);
// Color: (R2 m, the face slope, period s, the uphill heading in the phase frame); Reflective: the fade with distance.
float4 HW_SwashPixel(VsOut vertex, float footprint)
{
    HW_LoadWave4();
    BillboardData bd = BillboardBuffer[vertex.index];
    float3 up = normalize(bd.normal);
    float theta = vertex.texcoord.x, x = max(vertex.texcoord.y, 0);
    float r2 = max(bd.Color.r, 1e-3), beta = clamp(bd.Color.g, 0.005, 0.5), T = max(bd.Color.b, 0.5), fade = saturate(bd.reflective);
    float3 phaseUp = HW_UnpackUp(bd.SoftParticleDistanceScale);
    float3 pt1, pt2; HW_Frame(phaseUp, pt1, pt2);
    float3 wp = HW_LocalWorldPos(vertex.wposition);
    float2 p = float2(dot(wp, pt1), dot(wp, pt2));
    float t = frame_.frameTime;
    float wt = -theta, cyc = wt / 6.2831853, nf = floor(cyc), fr = cyc - nf;
    int n = (int)nf;
    float dt0 = fr * T;
    float a = HW_G * beta;                                       // the sheet's deceleration up the slope (horizontal)
    float sheet = 0, edge = 0, swashLine = 0, gloss = 0, xFront = 0, edgeBest = 0;
    float recedeLace = 0;
    float2 dirU = float2(cos(bd.Color.a), sin(bd.Color.a));    // up the beach, in the phase frame
    float4 tex = HW_SurfTex(p, footprint);
    float4 texB = HW_SurfTex(float2(dot(p, float2(-dirU.y, dirU.x)), dot(p, dirU)), footprint);
    // each of the last four bores runs up and back: Shen & Meyer (1963), front x = u0 t - a t^2 / 2, u0 = sqrt(2 g R)
    [unroll] for (int m = 0; m < 4; m++)
    {
        float R = r2 * HW_WaveQ(n - m, p) / 1.97788;             // its run-up: its height's share of the 2 % one
        float u0 = sqrt(2 * HW_G * R), ts = 2 * u0 / a, age = dt0 + m * T;
        float xmax = R / beta;
        if (age < ts)
        {
            float xf = u0 * age - 0.5 * a * age * age;
            recedeLace = max(recedeLace, HW_SwashRecedeLace(age, ts, x, xf, tex, texB));
            float in_ = 1 - smoothstep(xf - 0.04, xf + 0.04, x);
            sheet = max(sheet, in_ * (1 - 0.6 * saturate(age / ts)));          // thinner as it drains
            float up_ = 1 - saturate(age / (0.5 * ts));                        // uprush: a lace of foam behind the front
            float e_ = up_ * in_ * (1 - smoothstep(0.0, 0.25 + 0.9 * up_, xf - x));
            if (e_ > edgeBest) { edgeBest = e_; xFront = xf; }
            edge = max(edge, e_);
        }
        // the swash mark: bubbles stranded at the top of the run-up, fading
        float since = age - 0.5 * ts;
        if (since > 0) swashLine = max(swashLine, exp(-since / 3.0) * (1 - smoothstep(0.0, 0.12, abs(x - xmax))));
        // sand the backwash uncovered: when the front passed x on its way down
        if (x < xmax)
        {
            float tb = (u0 + sqrt(max(0, u0 * u0 - 2 * a * x))) / a;
            float dry = age - tb;
            if (dry > 0) gloss = max(gloss, exp(-dry / HW_SWASH_GLOSS));
        }
    }
    // dark wet sand: wetted by at least one of the last ~25 bores (Rayleigh run-ups: P(R > x beta) = 50^-(x beta / R2)^2)
    float pr = pow(0.02, (x * beta / r2) * (x * beta / r2));
    float dark = 1 - pow(1 - pr, 25);
    float3 V = normalize(-vertex.wposition);
    float nv = saturate(dot(V, up));
    float F = HW_Fresnel(nv, 1, HW_Ln);
    float3 Rv = -reflect(V, up); Rv.x = -Rv.x;
    float3 env = SampleIBL(Rv, 1.0 + frame_.Light.SkipIBLevels, -1) * frame_.Light.ambientSpecularFactor;
    tex = HW_SurfTex(p - dirU * xFront, footprint);              // the lace rides up with the front
    texB = HW_SurfTex(float2(dot(p, float2(-dirU.y, dirU.x)), dot(p, dirU)), footprint);
    float tE = HW_Cover(saturate(edge) * 0.85), tL = HW_Cover(saturate(swashLine) * 0.6);
    float lace = max(edge > 0.005 ? smoothstep(tE, tE + 0.06, tex.a) : 0, swashLine > 0.005 ? smoothstep(tL, tL + 0.06, max(texB.a, texB.g)) : 0);
    lace = max(lace, sheet * 0.7 * smoothstep(0.55, 0.8, tex.g));       // bubbles carried in the sheet
    lace = max(lace, recedeLace);
    float sheen = recedeLace * 0.35 * tex.b;
    // the layers, premultiplied: wet sand darkens what is under it; the sheet and the shine reflect the sky; foam on top
    float3 rgb = 0; float alpha = 0;
    float wetA = 0.42 * max(dark, max(gloss, sheet)) * (0.85 + 0.15 * texB.b);   // drains in streaks
    wetA = HW_SwashWetDial(wetA);
    rgb = float3(0.012, 0.010, 0.008) * wetA; alpha = wetA;
    float shine = max(sheet, gloss * 0.8) + sheen;
    rgb += env * F * shine; alpha = saturate(alpha + F * shine * 0.5);
    float3 film = HW_DiffuseLight(vertex, up, float3(0.05, 0.07, 0.06));
    rgb += film * sheet * 0.25; alpha = saturate(alpha + 0.12 * sheet);
    float foam = saturate(lace) * 0.9;
    float3 lit = HW_DiffuseLight(vertex, up, float3(0.86, 0.88, 0.88));
    rgb = rgb * (1 - foam) + lit * foam; alpha = saturate(alpha * (1 - foam) + foam);
    float vis = fade * saturate(1 - footprint / 3.0);
    return float4(rgb, alpha) * vis;
}


// 2026-10-31 PARTICLES UNDER WATER, ALL ON THE GPU (owner: "could we also add some of the particle effects you see in the video?"
// -- his Subnautica clip -- and "It should only be on the gpu because that is where the shaders live"). One full-screen sprite
// (marker -6.25, worlds/UnderParticles) carries a handful of constants; every speck, flake and bubble is made here, per pixel:
//   Color.xyz  the camera in the motes' frame (the world moved by the water's current, modulo 1024 m); Color.w motes per cell
//   reflective the eye's depth; normal the water's up x (1 + mote gain); texcoord.x the swim speed (negative: standing on the
//   bed), texcoord.y the body's middle from the camera (UnderParticles.PackBody; the breath has its own sprite, HW_UnderBody)
// MOTES: Revale's world-anchored field (UnderwaterModel: a hashed place in each cell, a slow wander, 4-8 cm x HW_P_SIZE, a few
// 2.2x larger, a 2-pixel floor that dims instead of shrinking), walked cell by cell along the view ray (a 3D DDA) to HW_P_REACH or
// the scene's depth, so nothing behind terrain or a hull shows. MEASURED against the clip (pv/measure.py, the same code path on
// wine's D3D11): 1.5 m cells gave 70-98 visible specks to the clip's 260-360; 0.8 m cells (8 cm wander, so a disc never leaves its
// cell) with HW_P_BRIGHT 2.5 give 290 (cool sea) and 371 (brown lake), 3-4 px each. Lit by the fog's own colour (its light and the water's hue: the
// plugin's fog override), HW_P_BRIGHT over it, HW_P_WHITE white, brighter looking up (the fog's gradient), faded by the fog.
// FLECKS: motes within HW_P_STIR m of the swimmer, while he swims faster than 0.9 m/s (or walks the bed over 0.3 m/s), swirl
// round the water's up, grow and stretch into tumbling flakes. BREATH: 12 bubbles from the mouth (7 from the pack when sealed),
// rising ~0.6 m/s with a wobble, left behind as he swims on.
static const float HW_P_CELL = 0.8, HW_P_REACH = 7.0, HW_P_WANDER = 0.08, HW_P_SIZE = 0.32, HW_P_BRIGHT = 0.50, HW_P_WHITE = 0.55;
static const float HW_P_STIR = 2.5;
uint HW_PHash(int3 c, uint salt)
{
    uint h = (uint)c.x * 73856093u ^ (uint)c.y * 19349663u ^ (uint)c.z * 83492791u ^ salt * 2654435761u;
    h ^= h >> 16; h *= 0x7feb352du; h ^= h >> 15; h *= 0x846ca68bu; h ^= h >> 16;
    return h;
}
float HW_PU(inout uint h) { h = h * 1664525u + 1013904223u; return (h >> 8) * (1.0 / 16777216.0); }

// 2026-10-31 SUN SHAFTS ON THE GPU (owner: "sun shafts from the video would also be a nice addition", and "It should only be on the
// gpu because that is where the shaders live"; "everything we do needs to be grounded in real research"). Per pixel, HW_S_SAMPLES
// points along the view ray inside the water: each is lit by sunlight that the surface waves FOCUSED (Schenck 1957, JOSA 47:653:
// wave crests act as lenses), projected up the REFRACTED sun direction (Snell, n = 1.333) to the surface, where a moving
// three-ridge interference of gravity waves (spacing HW_S_LAMBDA, deep-water phase speed sqrt(g lambda / 2 pi)) gives the focusing.
// The focusing decays with depth as the light is scattered: Darecki/Stramski RaDyO (DTIC ADA556817): flashes reach ~10x the mean
// irradiance just under the surface and the fluctuations are nearly Gaussian (gone) by 10 m in water of c(555) 0.33-0.68 /m, i.e.
// by an optical depth c z ~ 7: amplitude exp(-c z / 3) (0.1 at c z = 7), the pattern's sharpness falling with it. A shaft is that
// excess light scattered toward the eye: fog colour x focusing excess x c exp(-c t) dt along the ray (the same scattering that makes
// the fog), so a shaft is coloured, lit and faded exactly as the water around it. Forward-peaked scattering (Petzold 1972 average
// phase function, Henyey-Greenstein g = 0.924, Mobley 1994): brighter looking toward the sun, held to HW_S_PHASEMAX (CHOSEN: the fog
// colour itself is not phase-weighted, so the cap keeps the toward-sun view from washing out). No sun above the water: none.
// MEASURED on the owner's clip (sub/sh, 5-13 s): streaks 5.0 deg wide, 18 deg apart, rms contrast 0.054 of the water behind them,
// peaks +0.19; HW_S_GAIN is set so the same measurement on our render matches (CHOSEN by that sweep, GAMEPLAY: the clip is
// Subnautica, not a field record).
static const float HW_S_N = 1.333, HW_S_PHASEMAX = 3.0;
static const float HW_S_GAIN = 0.31;
#ifdef HW_GPU_SURFACE
// The sea's generated program (GpuShader.cs) defines this after HW_FftAt: the same Jacobian from the sea's own cascades.
void HW_ShaftBasis(out float3 e1, out float3 e2);
bool HW_ShaftJacobian(float2 rel, out float3 J);
#else
// The billboard pass has no HW_FftAt (that code is the sea program's), so this is its Jacobian terms alone, number for number
// GpuShader.cs HW_FftFetch + HW_FftAt with every cascade weight 1 (HW_FftWeights(0)): the camera's plane point and each cascade's
// length come from the sea's last draw (HW_BFft, GpuWater.KeepFft), and its field pair from t46. False when the sea is not live.
bool HW_ShaftJacobian(float2 rel, out float3 J)
{
    J = float3(1, 0, 1);
    if (HW_BFftT.x < 0.5) return false;
    const int N = 128;
    uint tw, th;
    HW_FftTex.GetDimensions(tw, th);
    if (tw < (uint)(3 * N) || th < (uint)(4 * N)) return false;
    // Sample the newer field (rows 2N..4N-1, matching HW_FftBreak) with [loop] so billboard FXC compiles fast and runtime stays 6 loads/step.
    [loop] for (int c = 0; c < 3; c++)
    {
        float L = HW_BFft[c].z;
        if (!(L > 0)) continue;
        float2 u = (HW_BFft[c].xy + rel) / L;
        u = (u - floor(u)) * N;
        int2 i0 = clamp((int2)floor(u), int2(0, 0), int2(N - 1, N - 1));
        int x0 = c * N + i0.x;
        float4 A = HW_FftTex.Load(int3(x0, 2 * N + i0.y, 0));
        float4 B = HW_FftTex.Load(int3(x0, 3 * N + i0.y, 0));
        J.y += A.w; J.x += B.z; J.z += B.w;
    }
    return true;
}
#endif
// sRel: the surface point the shaft's light came through, camera-relative (the Fourier sea's offset from the camera is its plane
// part); sRidge: the same point in the particle phase frame (eF + sRel), which only the fallback ridge pattern needs.
float HW_CrestFocus(float3 sRel, float3 sRidge, float3 up, float z, float c)
{
    float focus = 0;
    float3 e1, e2;
#ifdef HW_GPU_SURFACE
    HW_ShaftBasis(e1, e2);
#else
    e1 = HW_BE1.xyz;
    e2 = HW_BE2.xyz;
#endif
    bool haveBasis = dot(e1, e1) >= 0.5 && dot(e2, e2) >= 0.5;
    if (!haveBasis) HW_Frame(up, e1, e2);
    float3 J;
    if (HW_ShaftJacobian(float2(dot(sRel, e1), dot(sRel, e2)), J))
    {
        float detJ = J.x * J.z - J.y * J.y;
        if (isnan(detJ) || isinf(detJ)) detJ = 1;
        focus = saturate(1.0 / max(detJ, 0.08) - 1.0) * exp(-c * z / 3.0);
        return (isnan(focus) || isinf(focus)) ? 0 : focus;
    }
    // The procedural ridge has its own phase frame, independent of the FFT field.
    if (haveBasis) HW_Frame(up, e1, e2);
    float2 q = float2(dot(sRidge, e1), dot(sRidge, e2));
    float k = 6.2831853 / HW_DETAIL[0].x;
    float2 dS = float2(cos(HW_DETAIL[0].y), sin(HW_DETAIL[0].y));
    float ridge = saturate(0.5 + 0.5 * cos(k * dot(dS, q) - sqrt(9.81 * k) * frame_.frameTime + HW_DETAIL[0].z));
    focus = 0.35 * ridge * exp(-c * z / 3.0);
    return (isnan(focus) || isinf(focus)) ? 0 : focus;
}
// Is the point p (camera-relative, under the water) hidden from the sun by opaque geometry? Four taps up the refracted ray against t101.g
// (positive view-axis metres, so the point's own view-axis depth is compared, never its radial length); sky (65000) and an unusable
// texel never occlude.
float HW_SunRayOcclude(float3 p, float3 sr)
{
    if (HW_W4S.z < 0.5) return 1;
    float vis = 1;
    [unroll] for (int k = 1; k <= 4; k++)
    {
        float2 uv; float zq;
        if (!HW_ProjectView(p + sr * (2.4 * (float)k), uv, zq)) continue;
        float z0 = HW_HiZMinZ(uv, 0u);
        if (!HW_HiZValid(z0)) continue;
        if (z0 + 0.12 < zq) { vis = 0; break; }
    }
    return vis;
}
// 2026-10-31: each water type's RECORDED beam attenuation c (m^-1) = 7.5 / Secchi - Kd (Aas et al. 2014; Pitarch 2019 medians; WaterOptics
// KdT/SdT, glacial's Secchi UNSOURCED) -- what scatters the sun into shafts, whatever the gameplay fog (owner's 500 m) is. Order: WaterType.
// OpticsCheck keeps it equal to 4.8 / Optics.NaturalVisibility.
static const float HW_SHAFT_C[9] = { 0.2616, 0.6548, 1.8870, 0.4813, 0.4813, 3.2850, 3.7371, 8.2130, 6.0807 };
float3 HW_UnderGodrays(float3 rd, float3 up, float eyeDepth, float3 eF, float maxRay, float c, float3 fogc, float time, float gain, float2 pix, float startT)
{
    HW_LoadWave4();
    float3 V = -rd;
    if (HW_EyeDepthIn <= -1e5) HW_EyeDepthIn = eyeDepth;
    if (!HW_EyeUnder(V, up)) return 0;
    if (gain <= 0 || c <= 0) return 0;
    float3 L = -frame_.Light.directionalLightVec;
    float cosI = dot(L, up);
    // NightSkyState (RevRenderEngine NightSkyStateCore: moonDir.xyz, moonIllum, sunElevRad) when published (HW_Night4.w); else the
    // elevation of this frame's own light vector and the moon opposite the sun.
    bool haveNight = HW_Night4.w > 0.5;
    float sunElevRad = haveNight ? HW_Night4.x : asin(clamp(cosI, -1.0, 1.0));
    float3 moonDir = haveNight ? HW_Moon4.xyz : -L;
    float ml = length(moonDir);
    moonDir = ml > 1e-4 ? moonDir / ml : -L;
    // the sun hands over to the moon smoothly through twilight (no switch at one elevation)
    float sunW = smoothstep(-0.08, 0.08, sunElevRad);
    float sunEl = saturate((cosI - 0.02) / 0.38);
    float sunK = sunW * sunEl;
    float moonW = (1.0 - sunW) * saturate(HW_Moon4.w) * smoothstep(-0.02, 0.10, dot(moonDir, up));
    if (sunK <= 1e-4 && moonW <= 1e-4) return 0;
    float3 Lm = L * sunK + moonDir * moonW;
    float lml = length(Lm);
    float3 Luse = lml > 1e-4 ? Lm / lml : L;
    float cosUse = dot(Luse, up);
    float3 tng = (Luse - up * cosUse) / HW_S_N;
    float3 sr = tng + up * sqrt(saturate(1 - dot(tng, tng)));
    float srUp = max(dot(sr, up), 0.05);
    float elev = dot(rd, up);
    float reach = min(maxRay, min(60.0, 7.0 / c));
    if (elev > 0.01) reach = min(reach, eyeDepth / elev);
    if (reach <= startT + 0.3) return 0;
    int n = (int)clamp(HW_Night4.y > 0.5 ? HW_Night4.y : 8.0, 8.0, 12.0);
    float jit = frac(52.9829189 * frac(dot(pix, float2(0.06711056, 0.00583715))));
    jit = frac(jit + frac(frame_.frameTime * 0.6180339887) * 0.37);
    float dt = (reach - startT) / (float)n;
    float Tr = 1, phaseMu = max(HW_HG(dot(rd, sr), 0.72), 0.15);
    float3 acc = 0;
    float skyDim = saturate(frame_.Light.directionalLightDiffuseFactor);
    float3 sunCol = frame_.Light.directionalLightColor * sunK * lerp(0.22, 1.0, skyDim);
    float3 moonCol = float3(0.72, 0.82, 1.0) * 0.22 * moonW;
    [loop] for (int i = 0; i < 12; i++)
    {
        if (i >= n) break;
        float t = startT + (i + jit) * dt;
        float3 p = rd * t;
        float z = eyeDepth - dot(p, up);
        if (z <= 0) break;
        float3 pRel = p + sr * (z / srUp);   // where the light crossed the surface, camera-relative (not offset by the wrapped particle phase eF)
        float focus = HW_CrestFocus(pRel, eF + pRel, up, z, c);
        float tCloud = HW_SampleCloudShadowUnder(pRel);
        float occ = HW_SunRayOcclude(p, sr);
        float seg = Tr * (1.0 - exp(-c * dt));
        Tr *= exp(-c * dt);
        acc += (sunCol + moonCol) * fogc * HW_FogGradient(elev) * (1.0 + focus) * tCloud * occ * phaseMu * seg;
    }
    acc *= HW_S_GAIN * gain;
    return any(isnan(acc) || isinf(acc)) ? 0 : min(acc, 8.0);
}

// 2026-10-31 THIRD PERSON, THE CAMERA ABOVE THE WATER (owner: "everything needs to work in 3rd person as well"; UnderParticles header).
// reflective < 0: the eye's height over the body's water. The view ray enters the water at tIn, bends there (Snell, n 1.333: refract) and
// loses the surface's reflection (Schlick 1994, F0 = ((n-1)/(n+1))^2 = 0.020); looking level or up from above, nothing under it shows.
// The water's light and density then come from the sprite's SoftParticleDistanceScale (UnderParticles.LookCode; 1: the frame's fog).
struct HW_ViewR { float3 ro; float3 rr; float tIn; float T; float ok; };
HW_ViewR HW_View(float3 rd, float3 up, float eyeDepthS)
{
    HW_ViewR v = (HW_ViewR)0; v.ro = 0; v.rr = rd; v.tIn = 0; v.T = 1; v.ok = 1;   // (HW_ViewR)0: no X4000 "potentially uninitialized"
    if (eyeDepthS >= 0) return v;
    float elev = dot(rd, up);
    if (elev > -0.02) { v.ok = 0; return v; }
    v.tIn = eyeDepthS / elev;
    v.ro = rd * v.tIn;
    v.rr = refract(rd, up, 1.0 / 1.333);
    float c = saturate(-elev);
    v.T = 1 - (0.02 + 0.98 * pow(1 - c, 5));
    return v;
}
void HW_WaterLook(float code, out float3 fogc, out float dens)
{
    fogc = frame_.Fog.color * HW_FOG_GAIN_W; dens = frame_.Fog.density;
    if (code < 1.5) return;
    float c = round(code) - 2, lq = fmod(c, 256), rest = floor(c / 256), qr = fmod(rest, 64), qb = fmod(floor(rest / 64), 64), dq = floor(rest / 4096);
    float L = exp2(lq / 255 * 14 - 10), r = qr / 63 * 4 * L, b = qb / 63 * 4 * L;
    fogc = float3(r, max(0, (L - 0.2126 * r - 0.0722 * b) / 0.7152), b);
    dens = exp2(dq / 14 * 11 - 10);
}
// 2026-10-31 PARTICLE BATCH, STAGE 1 (owner: "I want all of them, but some already exist in a fashion" -- extend, do not duplicate;
// "everything we do needs to be grounded in real research"). All per pixel, from the same full-screen sprite; the game thread adds no work.
// CAUSTICS ON THE SPECKS: a speck is lit by the sunlight the surface waves focused onto it (Schenck 1957, the same three-ridge focus as
// the shafts, live FFT Jacobian focusing, sampled where sunlight pierced the surface up the refracted sun) -- light x (1 + direct share x
// focus x exp(-c z / 3)); the focus is 0 on average (the mean light is the fog's, unchanged). HW_C_DIRECT the sun's share of a speck's
// light (CHOSEN); HW_C_MAX a cap on a focused flash (CHOSEN; measured flashes near the surface reach 5-10x the mean irradiance:
// Darecki, Stramski & Sokolski 2011, JGR 116 C00H09).
static const float HW_C_DIRECT = 0.5, HW_C_MAX = 6.0;
// GLINTS: a flat flake tumbling in the water mirrors the sun for an instant when its face turns to the half-vector (Blinn 1977 half
// vector; HW_G_POW the flake's sharpness and HW_G_GAIN its flash, CHOSEN), only as deep as the sun still reaches (exp(-c z / 3)).
static const float HW_G_POW = 60.0, HW_G_GAIN = 4.0;
float HW_Glint(float3 nrm, float3 rd, float3 up, float depthZ, float c)
{
    float3 L = -frame_.Light.directionalLightVec;
    if (dot(L, up) < 0.02) return 0;
    float3 h = normalize(L - rd);
    return HW_G_GAIN * pow(abs(dot(nrm, h)), HW_G_POW) * exp(-c * max(depthZ, 0) / 3);
}
// MARINE SNOW: aggregates of 0.5 mm and up (the definition: Alldredge & Silver 1988, Prog. Oceanogr. 20:41), sinking 16-25 m a day
// in situ (Pilskaln, Lehmann, Paduan & Silver 1998, Deep-Sea Res. II 45:1803, Monterey Bay: means 16.3-25.5 m/d, larger ones faster),
// at <5 a litre in winter to 15-40 a litre in an upwelling season (same study, 0.5 to >5 mm). The snow is drawn in its own near field
// of 1-litre cells (10 cm), so each cell holds the record's count; the j-th flake in a cell is the j-th largest of a power-law size
// spectrum N(>d) ~ d^-HW_SN_B (Jackson et al. 1997, Deep-Sea Res. I 44:1739, aggregate spectra slopes 2-4; HW_SN_B CHOSEN 2.5), so the
// walk stops as soon as the next flake is under a pixel at that range -- stable from pixel to pixel, no flicker. Fresh water has "lake
// snow" too (Grossart & Simon 1993, Limnol. Oceanogr. 38:532). Per-type litres CHOSEN inside the record's range (HW_SN_L).
// NIGHT GLOW: dinoflagellates flash when the water is sheared past ~0.24 Pa (Latz, Juhl, Ahmed, Elghobashi & Rohr 2004, J. Exp. Biol.
// 207:1941, Lingulodinium polyedrum); a flash lasts about 0.1 s (UCSB Bioluminescence Web, Latz lab), blue-green, most marine light
// 440-479 nm (same); fresh water has almost none (Haddock, Moline & Case 2010, Annu. Rev. Mar. Sci. 2:443). A swimmer's stroke shears the water
// round him: flakes within HW_BL_R of the body flash while he swims or walks the bed (the flecks' stir). Seen only when the water is
// dark -- the light is added, not swapped in. HW_BL_SHARE the flashing share by type (sea only, CHOSEN), HW_BL_GLOW its light (CHOSEN).
static const float HW_SN_CELL = 0.1, HW_SN_REACH = 2.5, HW_SN_D0 = 0.0005, HW_SN_B = 2.5, HW_SN_SINK = 20.0 / 86400.0;
static const float HW_SN_L[9] = { 1, 5, 15, 3, 1, 2, 30, 5, 10 };      // flakes a litre: WarmOpen .. River (WaterType order)
static const float HW_BL_SHARE[9] = { 0.25, 0.25, 0.5, 0.35, 0, 0, 0.5, 0, 0 };
static const float HW_BL_R = 1.2, HW_BL_FLASH = 0.1, HW_BL_GLOW = 2.0, HW_BL_PX = 1.2;
static const float3 HW_BL_COLOUR = float3(0.0, 0.42, 1.0);          // ~475 nm in linear sRGB
void HW_MarineSnow(inout float3 acc, inout float aacc, float3 eF, float3 bF, bool hasBody, float stir, float3 rd, float3 up, float eyeDepth,
                   float maxT, float pixAng, float3 tint, float dens, float c, int type, float scale, float time, HW_ViewR V)
{
    float litres = HW_SN_L[clamp(type, 0, 8)] * scale;
    if (litres <= 0 || maxT <= 0.15) return;
    float share = HW_BL_SHARE[clamp(type, 0, 8)];
    float3 eS = eF + up * (HW_SN_SINK * time);                    // the snow sinks: in its frame the eye rises
    float3 o = (eS + V.ro) / HW_SN_CELL;                          // from where the view ray enters the water (third person: V)
    int3 cell = (int3)floor(o);
    float3 stepv = sign(V.rr);
    float3 inv = 1.0 / max(abs(V.rr), 1e-5);
    float3 tMax = ((cell + max(stepv, 0)) - o) * stepv * inv;
    float limit = min(maxT, HW_SN_REACH) / HW_SN_CELL;
    [loop] for (int it = 0; it < 40; it++)
    {
        float tCell = min(tMax.x, min(tMax.y, tMax.z)) * HW_SN_CELL;
        float dMin = max(V.tIn + tCell - HW_SN_CELL, 0.15) * pixAng * 0.5;     // the smallest flake still worth a pixel this far out
        [loop] for (int j = 0; j < 6; j++)
        {
            uint h = HW_PHash(cell, 911u + (uint)j);
            float u = HW_PU(h);
            float rank = (j + u) / litres;                           // the j-th largest of this litre's flakes
            if (rank >= 1) break;
            float d = HW_SN_D0 * pow(rank, -1.0 / HW_SN_B);
            if (d < dMin) break;
            d = min(d, 0.01);
            float3 m = (cell + 0.2 + 0.6 * float3(HW_PU(h), HW_PU(h), HW_PU(h))) * HW_SN_CELL;
            float ph = HW_PU(h) * 6.2831853;
            m += float3(sin(time * 0.31 + ph), sin(time * 0.23 + ph * 1.9), sin(time * 0.27 + ph * 2.7)) * 0.015;
            float3 rel = m - eS;
            float3 relR = rel - V.ro;
            float tw = dot(relR, V.rr), tc = V.tIn + tw;
            if (tw < 0 || tc < 0.15 || tw > maxT) continue;
            float glow = 0;
            if (hasBody && stir > 0 && share > 0)
            {
                float db = length(m - (bF + up * (HW_SN_SINK * time)));
                if (db < HW_BL_R && HW_PU(h) < share)
                {
                    float cyc = 1.0 + 2.0 * HW_PU(h);                    // a cell flashes again every 1-3 s while sheared (CHOSEN)
                    float ft = frac(time / cyc + HW_PU(h));
                    glow = stir * (1 - db / HW_BL_R) * saturate(1 - ft * cyc / HW_BL_FLASH);
                }
            }
            // a flash is a point of light: drawn at least HW_BL_PX pixels across (the eye and the lens spread it), whatever its size
            float rEff = max(d * 0.5, tc * pixAng * (glow > 0 ? HW_BL_PX : 1.15));
            float3 off = relR - V.rr * tw;
            float r2 = dot(off, off) / (rEff * rEff);
            if (r2 > 1.2 || HW_DrySurface(rel)) continue;
            float cov = (d * 0.5 / rEff) * (d * 0.5 / rEff);
            float a = exp(-r2 * 2.5) * saturate((1 - r2) * 4) * cov;
            float vis = smoothstep(0.15, 0.4, tc) * (1 - smoothstep(HW_SN_REACH * 0.7, HW_SN_REACH, tw)) * exp(-dens * tw) * (V.tIn > 0 ? V.T : 1);
            a *= vis;
            float z = eyeDepth - dot(rel, up);
                float lit = 1;
            float3 tumb = normalize(float3(sin(time * 0.7 + ph), cos(time * 0.5 + ph * 1.3), sin(time * 0.6 + ph * 2.1)));
            float3 col = tint * 0.8 * (lit + HW_Glint(tumb, V.rr, up, z, c));
            float ga = glow * vis * exp(-r2 * 3.0);                     // the flash's own soft point
            a = saturate(a * 0.6 + ga * 0.6);
            col = (col * saturate(a - ga * 0.6) + HW_BL_COLOUR * HW_BL_GLOW * ga) / max(a, 1e-3);
            acc += (1 - aacc) * a * col; aacc += (1 - aacc) * a;
        }
        if (min(tMax.x, min(tMax.y, tMax.z)) > limit) break;
        if (tMax.x < tMax.y && tMax.x < tMax.z) { cell.x += (int)stepv.x; tMax.x += inv.x; }
        else if (tMax.y < tMax.z) { cell.y += (int)stepv.y; tMax.y += inv.y; }
        else { cell.z += (int)stepv.z; tMax.z += inv.z; }
    }
}

// 2026-10-31 STAGE 3: GAS SEEPS (they replace the 48 random "ambient" bubbles the game thread placed round the eye each frame --
// open water has no bubbles of its own; they rise from the bed where gas forms). Vents on a world grid of HW_SEEP_CELL m: a cell holds one
// with the chance its water's areal ebullition flux gives (HW_SEEP_F, L/m^2/day; urban and natural waters 0.05-10.8, Viana et al. 2012; a
// reservoir 0.04 and a stratified lake 0.022, as reviewed by Schwarz et al. 2023, Front. Earth Sci. 11:1113349; the per-type picks CHOSEN
// in that range, none in rivers and glacial water) over a vent's mean flow (HW_SEEP_Q, seeps 0.07-10.35 mL/s: Jordan et al. 2020). Each vent
// flows log-uniformly in that range as bubbles of ~5.5 mm (lakes and seeps 4.6-6.9 mm mean: Delwiche & Hemond 2017, Ostrovsky et al.
// 2008, DelSontro et al. 2015, Schmale et al. 2015) rising at Clift's speed for that size, so a strong vent is a close chain and a weak
// one a bubble every second or so. The stream fills the whole water column; the bed's own depth hides it below the bed.
static const float HW_SEEP_CELL = 12.0, HW_SEEP_REACH = 25.0, HW_SEEP_Q = 2.0e-6, HW_SEEP_D = 0.0055;
static const float HW_SEEP_F[9] = { 0.01, 0.02, 0.3, 0.02, 0.01, 0.0, 1.0, 0.5, 0.0 };
void HW_Seeps(inout float3 acc, inout float aacc, float3 eF, float3 up, float eyeDepthS, float travel, float pixAng, float lumF,
              float dens, int type, float time, HW_ViewR V)
{
    float pVent = HW_SEEP_F[clamp(type, 0, 8)] / 1000.0 * HW_SEEP_CELL * HW_SEEP_CELL / (HW_SEEP_Q * 86400.0);
    if (pVent <= 0) return;
    float3 hint = abs(up.z) < 0.9 ? float3(0, 0, 1) : float3(1, 0, 0);
    float3 ax = normalize(cross(up, hint)), az = cross(ax, up);
    float reach = min(HW_SEEP_REACH, travel - V.tIn);
    if (reach <= 0.3) return;
    // the view ray's path over the grid (its projection on the level plane), cell by cell
    float3 o3 = eF + V.ro;
    float2 o = float2(dot(o3, ax), dot(o3, az)) / HW_SEEP_CELL;
    float2 dh = float2(dot(V.rr, ax), dot(V.rr, az));
    float hl = length(dh);
    float2 dir = hl > 1e-4 ? dh / hl : float2(1, 0);
    int2 cell = (int2)floor(o);
    float2 stepv = sign(dir);
    float2 inv = 1.0 / max(abs(dir), 1e-5);
    float2 tMax = ((cell + max(stepv, 0)) - o) * stepv * inv;
    float limitH = reach * hl / HW_SEEP_CELL + 0.75;
    float bl = clamp(0.3 + lumF * 5, 0.25, 1.0);
    [loop] for (int it = 0; it < 8; it++)
    {
        uint h = HW_PHash(int3(cell.x, 4099, cell.y), 313u);
        if (HW_PU(h) < pVent)
        {
            float2 vxy = (cell + 0.1 + 0.8 * float2(HW_PU(h), HW_PU(h))) * HW_SEEP_CELL;
            float3 vRel = ax * vxy.x + az * vxy.y - eF;                // a point on the vent's line, from the eye (its height is arbitrary)
            float Q = 0.07e-6 * exp2(log2(10.35 / 0.07) * HW_PU(h));  // this vent's flow, m^3/s: log-uniform over 0.07-10.35 mL/s
            float Vb = 3.14159 / 6 * HW_SEEP_D * HW_SEEP_D * HW_SEEP_D;
            float vr = 0.24;                                            // ~5.5 mm in clean water (Clift et al. 1978, Fig. 7.3)
            float sp = vr * Vb / Q;                                     // the spacing between bubbles up the stream
            float ph = HW_PU(h);
            // the ray's closest approach to the vent's vertical line
            float3 w0 = V.ro - vRel;
            float b = dot(V.rr, up), dd = dot(V.rr, w0), e = dot(up, w0), den = 1 - b * b;
            float tw = den > 1e-4 ? (b * e - dd) / den : 0;
            float hh = e + b * tw;                                      // the height on the line, rel. vRel
            float zStar = eyeDepthS - dot(vRel, up) - hh;               // that point's depth
            float flow = time * vr / sp + ph;
            float jc = zStar / sp - 1 + frac(flow);
            [loop] for (int k = -2; k <= 2; k++)
            {
                float j = round(jc) + k;
                if (j < 0) continue;
                float z = sp * (j + 1 - frac(flow));                    // this bubble's depth now
                float id = j + floor(flow);
                uint hb = HW_PHash(int3(cell.x, (int)id, cell.y), 977u);
                float r = 0.5 * HW_SEEP_D * (0.6 + 0.8 * HW_PU(hb));
                float wob = HW_PU(hb) * 6.28 + time * 25;               // path wobble of a mm-size bubble (zig-zag, Clift et al.; CHOSEN 6 mm, 4 Hz)
                float3 B = vRel + up * (eyeDepthS - z - dot(vRel, up)) + (ax * cos(wob) + az * sin(wob)) * 0.006;
                float3 q = B - V.ro;
                float t = dot(q, V.rr), tc = V.tIn + t;
                if (t < 0 || tc < 0.2 || t > reach) continue;
                float rEff = max(r, tc * pixAng * 0.7);
                float rho = length(q - V.rr * t) / rEff;
                if (rho > 1.3 || HW_DrySurface(B)) continue;
                float mask = saturate(exp(-(rho - 0.75) * (rho - 0.75) / 0.08) * 0.9 + exp(-rho * rho * 3) * 0.25) * (r / rEff) * (r / rEff);
                float a = saturate(0.55 * mask) * (1 - smoothstep(HW_SEEP_REACH * 0.7, HW_SEEP_REACH, tc)) * exp(-dens * t) * (V.tIn > 0 ? V.T : 1);
                acc += (1 - aacc) * a * bl; aacc += (1 - aacc) * a;
            }
        }
        if (min(tMax.x, tMax.y) > limitH) break;
        if (tMax.x < tMax.y) { cell.x += (int)stepv.x; tMax.x += inv.x; }
        else { cell.y += (int)stepv.y; tMax.y += inv.y; }
    }
}

static const float HW_P_BODYQ = 0.05;                              // UnderParticles.PackBody: 5 cm steps
// 2026-10-31 THE BREATH, ANCHORED TO THE BODY (owner: "the new bubbles seem to not be attatched to the front of the helmet. they
// still show in the same place when in third person"). Its own full-screen sprite (marker -6.32, UnderParticles.BodyMarker):
// Color.xyz where the burst left the body (the mouth, measured on the model; helmet shut: none -- no tanks, a closed loop), FROZEN in the world
// at the burst and given here from the camera each frame -- the bubbles rise from where they were released, whatever the camera or
// the character do after; Color.w seconds since the burst (+1000: the pack); uv the water's up (octahedral); Reflectivity the eye's
// depth. Bubble sizes and rise from air bubbles in water (Clift, Grace & Weber 1978, Bubbles, Drops and Particles, Fig. 7.3:
// 1-10 mm across rise at about 0.20-0.35 m/s in clean water; larger ones are spherical caps rising at U = 0.711 (g d)^0.5, Davies &
// Taylor 1950: a breath is mostly small bubbles and a few caps up to 5 cm); nothing is drawn within HW_B_NEAR of the lens (in first person the
// bubbles leave the mouth under the eyes and rise past the face, mm-sized, not lens-sized blurs).
static const float HW_B_NEAR = 0.2;
float3 HW_OctUp(float2 e)
{
    float3 v = float3(e.x, e.y, 1 - abs(e.x) - abs(e.y));
    if (v.z < 0) v.xy = (1 - abs(v.yx)) * float2(v.x >= 0 ? 1 : -1, v.y >= 0 ? 1 : -1);
    return normalize(v);
}
float4 HW_UnderBody(VsOut vertex)
{
    BillboardData bd = BillboardBuffer[vertex.index];
    float3 origin = bd.Color.xyz;
    float since = bd.Color.w;
    float eyeDepthS = bd.reflective, eyeDepth = max(0, eyeDepthS);
    float3 up = HW_OctUp(vertex.texcoord);
    float3 rd = normalize(vertex.wposition);
    float3 vf = normalize(view_to_world(float3(0, 0, -1)));
    float raw = Depth[vertex.position.xy].r;
    bool sky = raw <= 1e-7 || raw >= 1 - 1e-7;
    float lin = sky ? 1e4 : abs(linearize_depth(raw, frame_.Environment.projection_matrix));
    float travel = lin / max(dot(rd, vf), 0.05);
    float3 fogc; float dens; HW_WaterLook(bd.SoftParticleDistanceScale, fogc, dens);   // 2026-11-03: the water's own look. (0.10.2 tested 'room && !shaftsOnly'
    // here, names that exist only in HW_UnderParticles: X3004, and every variant failed in game. The body's puff is never drawn in a room.)
    float lumF = dot(fogc, float3(0.2126, 0.7152, 0.0722));
    float pixAng = 2.0 / max(frame_.Environment.projection_matrix[1][1] * frame_.Screen.resolution.y, 1);
    HW_ViewR V = HW_View(rd, up, eyeDepthS);
    if (V.ok < 0.5) return 0;
    float3 acc = 0; float aacc = 0;
    bool sealed = since >= 1000;
    float s0 = sealed ? since - 1000 : since;
    if (s0 >= 0 && s0 < 8)
    {
        float3 hint = abs(up.z) < 0.9 ? float3(0, 0, 1) : float3(1, 0, 0);
        float3 sx = normalize(cross(up, hint)), sz = cross(sx, up);
        float originDepth = eyeDepthS - dot(origin, up);           // the release point's depth under the surface
        float bl = clamp(0.3 + lumF * 5, 0.25, 1.0);
        int count = sealed ? 7 : 12;
        [loop] for (int b = 0; b < 12; b++)
        {
            if (b >= count) break;
            uint h = HW_PHash(int3(b, 7, 3), 99u);
            float t = s0 - 0.06 * b;
            float u = HW_PU(h);
            float r = 0.0005 + 0.0245 * u * u * u;                 // radius 0.5 mm - 2.5 cm: mostly small, a few spherical caps
            float vr = r < 0.005 ? 0.20 + 0.15 * HW_PU(h)          // 1-10 mm across: 0.20-0.35 m/s (Clift et al. 1978)
                                 : 0.711 * sqrt(9.81 * 2 * r);     // spherical caps: U = 0.711 (g d)^0.5 (Davies & Taylor 1950)
            float life = originDepth / vr;                         // until it reaches the surface
            if (t <= 0 || t >= min(8.0, life)) continue;
            float an = HW_PU(h) * 6.2831853;
            float3 around = sx * cos(an) + sz * sin(an);
            float w = HW_PU(h) * 6.28 + t * (4 + 5 * HW_PU(h));
            float3 p = origin + up * (vr * t) + around * (0.02 + 0.05 * t * HW_PU(h)) + (sx * cos(w) + sz * sin(w)) * 0.01;
            if (HW_DrySurface(p)) continue;
            float3 q = p - V.ro;                                       // along the (refracted) view ray in the water
            float tw = dot(q, V.rr), tc = V.tIn + tw;
            if (tw < 0 || tc < HW_B_NEAR || tw > travel - V.tIn) continue;
            float rEff = max(r, tc * pixAng * 0.7);
            float rho = length(q - V.rr * tw) / rEff;
            if (rho > 1.3) continue;
            float mask = saturate(exp(-(rho - 0.75) * (rho - 0.75) / 0.08) * 0.9 + exp(-rho * rho * 3) * 0.25) * (r / rEff) * (r / rEff);
            float fade = saturate(t / 0.1) * saturate((min(8.0, life) - t) / (0.25 * min(8.0, life))) * smoothstep(HW_B_NEAR, HW_B_NEAR * 2, tc);
            float a = saturate(0.55 * fade * mask) * (V.tIn > 0 ? V.T * exp(-dens * tw) : 1);
            acc += (1 - aacc) * a * bl; aacc += (1 - aacc) * a;
        }
    }
    return float4(acc, aacc);
}

// The sealed room's air box, packed by RoomMask. Same bit order as that file.
int HW_Take(inout uint4 w, inout int at, int n)
{
    int v = 0;
    [loop] for (int i = 0; i < 12; i++)
    {
        if (i >= n) break;
        int wi = at / 23;
        int sh = at - wi * 23;
        uint word = wi == 0 ? w.x : wi == 1 ? w.y : wi == 2 ? w.z : w.w;
        if ((word >> sh) & 1u) v |= 1 << i;
        at++;
    }
    return v;
}
int HW_Sign12(int u)
{
    u &= 4095;
    if (u >= 2048) u -= 4096;
    return u;
}
// The four words are full floats. A triangle's texcoord is a half (MyBillboardRenderer writes HalfVector2),
// and a half becomes infinity past 65504, so the far side of the room was lost and the clear volume sat on the camera.
float3 HW_FogUp(float3 fallback)
{
    float va = frame_.Fog.atmo * 4294967296.0;
    float ra = round(va);
    float ka = (ra - 5.0) / 13.0;
    bool ok = abs(va - ra) < 0.01 && ra >= 5.0 && abs((ra - 5.0) - 13.0 * round(ka)) < 0.5 && ka < 1048576.0;
    if (!ok) return fallback;
    float pk = round(ka);
    float q1 = floor(pk / 1024.0);
    float q2 = pk - q1 * 1024.0;
    float2 e = float2(q1, q2) / 1023.0 * 2.0 - 1.0;
    float3 n = float3(e.x, e.y, 1.0 - abs(e.x) - abs(e.y));
    if (n.z < 0)
    {
        float ox = n.x;
        n.x = (1.0 - abs(n.y)) * (ox >= 0 ? 1 : -1);
        n.y = (1.0 - abs(ox)) * (n.y >= 0 ? 1 : -1);
    }
    return normalize(n);
}
void HW_RoomBox(float w0, float w1, float w2, float w3, out float3 bmin, out float3 bmax, out float yaw, out float depth)
{
    uint4 w = uint4((uint)w0, (uint)w1, (uint)w2, (uint)w3);
    int at = 0;
    int scaleBit = HW_Take(w, at, 1);
    float scale = scaleBit != 0 ? 0.05 : 0.01;
    int x0 = HW_Sign12(HW_Take(w, at, 12));
    int y0 = HW_Sign12(HW_Take(w, at, 12));
    int z0 = HW_Sign12(HW_Take(w, at, 12));
    int x1 = HW_Sign12(HW_Take(w, at, 12));
    int y1 = HW_Sign12(HW_Take(w, at, 12));
    int z1 = HW_Sign12(HW_Take(w, at, 12));
    bmin = float3(x0, y0, z0) * scale;
    bmax = float3(x1, y1, z1) * scale;
    yaw = ((float)HW_Take(w, at, 10) / 1023.0) * 6.28318530718 - 3.14159265359;
    depth = (float)HW_Take(w, at, 9);
}
void HW_RoomAxes(float3 up, float yaw, out float3 right, out float3 fwd)
{
    float3 hint = abs(up.z) < 0.9 ? float3(0, 0, 1) : float3(1, 0, 0);
    float3 ax = normalize(cross(up, hint));
    float3 az = normalize(cross(ax, up));
    right = ax * cos(yaw) + az * sin(yaw);
    fwd = normalize(cross(up, right));
}
float HW_RoomExit(float3 rd, float3 right, float3 up, float3 fwd, float3 bmin, float3 bmax)
{
    float3 d = float3(dot(rd, right), dot(rd, up), dot(rd, fwd));
    float3 inv = float3(abs(d.x) < 1e-5 ? (d.x >= 0 ? 1e8 : -1e8) : 1.0 / d.x,
                        abs(d.y) < 1e-5 ? (d.y >= 0 ? 1e8 : -1e8) : 1.0 / d.y,
                        abs(d.z) < 1e-5 ? (d.z >= 0 ? 1e8 : -1e8) : 1.0 / d.z);
    float3 t1 = bmin * inv, t2 = bmax * inv, farT = max(t1, t2);
    return max(min(farT.x, min(farT.y, farT.z)), 0);
}

// 2026-10-31 STAGE 2: EVENTS FROM THE BODY (UnderParticles.EventMarker -6.18; one sprite each, only while it lasts). Color.xyz where it
// happened from the camera (frozen in the world); Color.w seconds since + 100 x the kind; texcoord the water's up (octahedral);
// reflective the eye's depth; normal (strength, the grains' settling speed, the water's type).
// ENTRY BURST (kind 1): the air the body carried down (Aristoff et al. 2010: a cavity past Froude 4, pinching off 2.2 sqrt(R/g) later)
// rises as bubbles from round the body -- sizes and rise speeds as the breath (Clift et al. 1978; Davies & Taylor 1950). Count by the
// Froude number (HW_E_N CHOSEN): a slow slide-in brings a few, a dive brings a cloud.
// SILT CLOUD (kind 2): a stride on the bed throws up its fine grains HW_K_H high in a puff of HW_K_R0; it spreads by turbulent diffusion
// (radius^2 = r0^2 + 4 K t, K = HW_K_DIFF CHOSEN for still water near a bed) and settles at the grains' natural speed (Ferguson & Church
// 2004, from the game thread) until it lies on the bed again. Its optical depth is the line integral of a Gaussian puff (tau = tau0
// (r0/r)^2 exp(-b^2/r^2), b the ray's miss distance), lit by the water's light (the fog colour) times the grains' tint.
static const float HW_J_RATE = 24, HW_J_KICK = 0.25;
static const float HW_W_RATE = 16, HW_T_PUFF = 4, HW_T_R0 = 0.06, HW_T_TAU0 = 1.2;      // stage 4 (welding 14-19 Hz measured; the rest CHOSEN)
static const float3 HW_T_STEEL = float3(0.34, 0.34, 0.36), HW_T_ROCK = float3(0.62, 0.58, 0.52);
static const float HW_E_N = 48, HW_K_H = 0.25, HW_K_R0 = 0.25, HW_K_DIFF = 0.004, HW_K_TAU0 = 2.5;
static const float3 HW_K_TINT[9] = { float3(0.80,0.78,0.70), float3(0.72,0.72,0.66), float3(0.62,0.58,0.48), float3(0.86,0.80,0.66),
                                     float3(0.66,0.64,0.60), float3(0.80,0.80,0.80), float3(0.50,0.52,0.38), float3(0.42,0.32,0.22), float3(0.62,0.54,0.42) };
float4 HW_UnderEvent(VsOut vertex)
{
    BillboardData bd = BillboardBuffer[vertex.index];
    float3 origin = bd.Color.xyz;
    if (HW_DrySurface(origin)) return 0;
    float kind = floor(max(bd.Color.w, 0) / 100);
    float since = bd.Color.w - kind * 100;
    float eyeDepthS = bd.reflective, eyeDepth = max(0, eyeDepthS);
    float3 P = bd.normal;
    float3 up = HW_OctUp(vertex.texcoord);
    float3 rd = normalize(vertex.wposition);
    float3 vf = normalize(view_to_world(float3(0, 0, -1)));
    float raw = Depth[vertex.position.xy].r;
    bool sky = raw <= 1e-7 || raw >= 1 - 1e-7;
    float lin = sky ? 1e4 : abs(linearize_depth(raw, frame_.Environment.projection_matrix));
    float travel = lin / max(dot(rd, vf), 0.05);
    float3 fogc; float dens; HW_WaterLook(bd.SoftParticleDistanceScale, fogc, dens);
    float lumF = dot(fogc, float3(0.2126, 0.7152, 0.0722));
    float pixAng = 2.0 / max(frame_.Environment.projection_matrix[1][1] * frame_.Screen.resolution.y, 1);
    float3 hint = abs(up.z) < 0.9 ? float3(0, 0, 1) : float3(1, 0, 0);
    float3 sx = normalize(cross(up, hint)), sz = cross(sx, up);
    HW_ViewR V = HW_View(rd, up, eyeDepthS);
    if (V.ok < 0.5) return 0;
    float3 acc = 0; float aacc = 0;
    [branch] if (kind == 1)
    {
        float U = P.x, F = U * U / (9.81 * 0.25);
        int count = (int)clamp(6 + HW_E_N * saturate((F - 1) / 12), 6, 64);
        float originDepth = eyeDepthS - dot(origin, up);
        float bl = clamp(0.3 + lumF * 5, 0.25, 1.0);
        float pinch = 2.2 * sqrt(0.25 / 9.81);                       // the cavity's pinch-off (Aristoff et al.)
        [loop] for (int b = 0; b < 64; b++)
        {
            if (b >= count) break;
            uint h = HW_PHash(int3(b, 13, 5), 77u);
            float rel = HW_PU(h) * pinch * 1.5;                       // released round the pinch-off
            float t = since - rel;
            float u = HW_PU(h);
            float r = 0.0005 + 0.0245 * u * u * u;
            float vr = r < 0.005 ? 0.20 + 0.15 * HW_PU(h) : 0.711 * sqrt(9.81 * 2 * r);
            float an = HW_PU(h) * 6.2831853, rad = 0.05 + 0.3 * sqrt(HW_PU(h));
            float down0 = -min(U * pinch, 1.5) * HW_PU(h);           // spread down the cavity's length
            float3 start = origin + (sx * cos(an) + sz * sin(an)) * rad + up * down0;
            float life = (originDepth - down0) / vr;
            if (t <= 0 || t >= min(8.0, life)) continue;
            float w = HW_PU(h) * 6.28 + t * (4 + 5 * HW_PU(h));
            float3 p = start + up * (vr * t) + (sx * cos(w) + sz * sin(w)) * 0.012;
            float3 q = p - V.ro;                                       // along the (refracted) view ray in the water
            float tw = dot(q, V.rr), tc = V.tIn + tw;
            if (tw < 0 || tc < HW_B_NEAR || tw > travel - V.tIn) continue;
            float rEff = max(r, tc * pixAng * 0.7);
            float rho = length(q - V.rr * tw) / rEff;
            if (rho > 1.3) continue;
            float mask = saturate(exp(-(rho - 0.75) * (rho - 0.75) / 0.08) * 0.9 + exp(-rho * rho * 3) * 0.25) * (r / rEff) * (r / rEff);
            float fade = saturate(t / 0.08) * saturate((min(8.0, life) - t) / (0.25 * min(8.0, life))) * smoothstep(HW_B_NEAR, HW_B_NEAR * 2, tc);
            float a = saturate(0.55 * fade * mask) * (V.tIn > 0 ? V.T * exp(-dens * tw) : 1);
            acc += (1 - aacc) * a * bl; aacc += (1 - aacc) * a;
        }
        return float4(acc, aacc);
    }
    [branch] if (kind == 3)
    {
        // 2026-10-31 STAGE 3: JETPACK BUBBLES (the game thread placed up to 16 sprites a frame for them; they are drawn here now). Gas let out
        // under water breaks up into bubbles that rise as the breath's do (Clift et al. 1978; Davies & Taylor 1950). A bubble is released
        // every 1/HW_J_RATE s (CHOSEN) from the pack -- where the pack WAS then: its place now less the body's velocity over the time
        // since (constant velocity) -- thrown HW_J_KICK m out and up the water. Color.w: seconds since the jet stopped (0 while it runs).
        float off = since, T = frame_.frameTime;
        float3 vB = P;
        float n0 = floor((T - off) * HW_J_RATE);
        float bl = clamp(0.3 + lumF * 5, 0.25, 1.0);
        [loop] for (int k = 0; k < 72; k++)
        {
            float n = n0 - k;
            uint h = HW_PHash(int3((int)fmod(n, 65536.0), 31, 7), 411u);
            float te = (n + HW_PU(h)) / HW_J_RATE;
            float s = T - te;                                         // its age
            if (s <= 0) continue;
            if (s > 8) break;
            float u = HW_PU(h);
            float r = 0.0005 + 0.0245 * u * u * u;
            float vr = r < 0.005 ? 0.20 + 0.15 * HW_PU(h) : 0.711 * sqrt(9.81 * 2 * r);
            float an = HW_PU(h) * 6.2831853;
            float3 kick = (sx * cos(an) + sz * sin(an)) * (HW_J_KICK * (0.4 + 0.6 * HW_PU(h)));
            float3 start = origin - vB * max(s - off, 0) + kick * saturate(s / 0.25);
            float depth0 = eyeDepthS - dot(start, up);
            float life = depth0 / vr;
            if (life <= 0 || s >= life) continue;
            float w = HW_PU(h) * 6.28 + s * (4 + 5 * HW_PU(h));
            float3 p = start + up * (vr * s) + (sx * cos(w) + sz * sin(w)) * 0.012;
            float3 q = p - V.ro;
            float tw = dot(q, V.rr), tc = V.tIn + tw;
            if (tw < 0 || tc < HW_B_NEAR || tw > travel - V.tIn) continue;
            float rEff = max(r, tc * pixAng * 0.7);
            float rho = length(q - V.rr * tw) / rEff;
            if (rho > 1.3) continue;
            float mask = saturate(exp(-(rho - 0.75) * (rho - 0.75) / 0.08) * 0.9 + exp(-rho * rho * 3) * 0.25) * (r / rEff) * (r / rEff);
            float fade = saturate(s / 0.05) * saturate((min(8.0, life) - s) / (0.25 * min(8.0, life))) * smoothstep(HW_B_NEAR, HW_B_NEAR * 2, tc);
            float a = saturate(0.55 * fade * mask) * (V.tIn > 0 ? V.T * exp(-dens * tw) : 1);
            acc += (1 - aacc) * a * bl; aacc += (1 - aacc) * a;
        }
        return float4(acc, aacc);
    }
    [branch] if (kind == 4)
    {
        // 2026-10-31 STAGE 4: A HAND TOOL UNDER WATER (UnderParticles header). P.x the tool (1 welder, 2 grinder, 3 hand drill), P.y the dust's
        // settling speed, P.z the water's type; Color.w seconds since it stopped (0 while it works); Color.xyz its muzzle from the camera.
        float off = since, T = frame_.frameTime, tool = P.x;
        if (tool < 1.5)
        {
            // WELDING: a gas bubble leaves the arc every 1/HW_W_RATE s (14-19 Hz measured; Welding Journal 2020, 99:28) as a spherical cap
            // (the "inverted bowl" of that imaging; 10-25 mm across CHOSEN), with a fizz of small ones (CHOSEN share), rising by
            // Davies & Taylor (U = 0.711 (g d)^0.5) and Clift et al. for the small.
            float n0 = floor((T - off) * HW_W_RATE);
            float bl = clamp(0.3 + lumF * 5, 0.25, 1.0);
            [loop] for (int k = 0; k < 96; k++)
            {
                float n = n0 - k;
                uint h = HW_PHash(int3((int)fmod(n, 65536.0), 53, 11), 733u);
                float s2 = T - (n + 0.3 * HW_PU(h)) / HW_W_RATE;
                if (s2 <= 0) continue;
                if (s2 > 6) break;
                bool cap = HW_PU(h) < 0.6;
                float r = cap ? 0.005 + 0.0075 * HW_PU(h) : 0.0005 + 0.002 * HW_PU(h);
                float vr = r < 0.005 ? 0.20 + 0.15 * HW_PU(h) : 0.711 * sqrt(9.81 * 2 * r);
                float an = HW_PU(h) * 6.2831853;
                float3 start = origin + (sx * cos(an) + sz * sin(an)) * (0.02 + 0.04 * HW_PU(h));
                float depth0 = eyeDepthS - dot(start, up);
                float life = depth0 / vr;
                if (life <= 0 || s2 >= life) continue;
                float w = HW_PU(h) * 6.28 + s2 * (3 + 4 * HW_PU(h));
                float3 p = start + up * (vr * s2) + (sx * cos(w) + sz * sin(w)) * (cap ? 0.02 : 0.008);
                float3 q = p - V.ro;
                float tw = dot(q, V.rr), tc = V.tIn + tw;
                if (tw < 0 || tc < HW_B_NEAR || tw > travel - V.tIn) continue;
                float rEff = max(r, tc * pixAng * 0.7);
                float rho = length(q - V.rr * tw) / rEff;
                if (rho > 1.3) continue;
                float mask = saturate(exp(-(rho - 0.75) * (rho - 0.75) / 0.08) * 0.9 + exp(-rho * rho * 3) * 0.25) * (r / rEff) * (r / rEff);
                float fade = saturate(s2 / 0.04) * saturate((min(6.0, life) - s2) / (0.25 * min(6.0, life))) * smoothstep(HW_B_NEAR, HW_B_NEAR * 2, tc);
                float a = saturate(0.55 * fade * mask) * (V.tIn > 0 ? V.T * exp(-dens * tw) : 1);
                acc += (1 - aacc) * a * bl; aacc += (1 - aacc) * a;
            }
            return float4(acc, aacc);
        }
        // GRINDING / DRILLING: the dust leaves the muzzle as a puff every 1/HW_T_PUFF s (CHOSEN), each spreading as the silt does (radius^2 =
        // r0^2 + 4 K t) and settling at its grains' speed (steel ~8 mm/s, rock flour ~0.8 mm/s: Ferguson & Church 2004, from the game thread)
        float wS = max(P.y, 0);
        float n0 = floor((T - off) * HW_T_PUFF);
        float tauSum = 0; float3 colSum = 0;
        float3 tint = tool < 2.5 ? HW_T_STEEL : HW_T_ROCK;
        float meanL = (HW_FogGradient(-1) + 4 * HW_FogGradient(0) + HW_FogGradient(1)) / 6;
        [loop] for (int k = 0; k < 48; k++)
        {
            float n = n0 - k;
            uint h = HW_PHash(int3((int)fmod(n, 65536.0), 71, 13), 557u);
            float s2 = T - (n + HW_PU(h)) / HW_T_PUFF;
            if (s2 <= 0) continue;
            if (s2 > 12) break;
            float r2 = HW_T_R0 * HW_T_R0 + 4 * HW_K_DIFF * s2;
            float r = sqrt(r2);
            float an = HW_PU(h) * 6.2831853;
            float3 c = origin + (sx * cos(an) + sz * sin(an)) * (0.1 * HW_PU(h) + 0.05 * s2) - up * (wS * s2);
            float3 cq = c - V.ro;
            float tw = dot(cq, V.rr);
            if (tw + V.tIn < 0.05 || tw - r > travel - V.tIn) continue;
            float3 off3 = cq - V.rr * tw;
            float b2 = dot(off3, off3);
            if (b2 > 9 * r2) continue;
            float tau = HW_T_TAU0 * (HW_T_R0 * HW_T_R0 / r2) * exp(-b2 / r2) * saturate(s2 / 0.2) * saturate((12 - s2) / 4);
            float2 qn = float2(dot(off3, sx), dot(off3, up)) / r * 1.6 + float2(HW_PU(h), HW_PU(h)) * 17;
            tau *= 0.35 + 1.3 * (0.65 * HW_Noise(qn + s2 * 0.05) + 0.35 * HW_Noise(qn * 2.3 - s2 * 0.08));
            tau *= saturate(((travel - V.tIn) - (tw - r)) / max(2 * r, 1e-3)) * (V.tIn > 0 ? exp(-dens * max(tw, 0)) : 1);
            tauSum += tau;
        }
        float a = saturate(1 - exp(-tauSum)) * (V.tIn > 0 ? V.T : 1);
        float3 col = fogc * meanL * tint;
        return float4(col * a, a);
    }
    [branch] if (kind == 2)
    {
        float wS = max(P.y, 0), strength = clamp(P.x, 0.3, 3);
        float rise = HW_K_H * min(1, strength / 0.8);
        float h = max(0, rise * saturate(since / 0.6) - wS * since);  // thrown up, then settling back to the bed
        float r2 = HW_K_R0 * HW_K_R0 + 4 * HW_K_DIFF * since;
        float r = sqrt(r2);
        float settled = saturate((wS * since - rise) / max(r, 0.05));  // the share lying on the bed again
        float3 c = origin + up * (h + 0.5 * r * (1 - settled));
        float3 cq = c - V.ro;
        float tw = dot(cq, V.rr), tc = V.tIn + tw;
        if (tc < 0.05 || tw - r > travel - V.tIn) return 0;
        float3 off = cq - V.rr * tw;
        float b2 = dot(off, off);
        if (b2 > 9 * r2) return 0;
        float tau = HW_K_TAU0 * strength / 0.8 * (HW_K_R0 * HW_K_R0 / r2) * exp(-b2 / r2) * (1 - settled) * saturate(since / 0.3);
        tau *= saturate(((travel - V.tIn) - (tw - r)) / max(2 * r, 1e-3));   // a puff behind a rock is hidden by it
        // lumps: a sediment puff is billows, not a ball (two octaves of the value noise over the puff's face, drifting as it spreads; CHOSEN)
        float2 q = float2(dot(off, sx), dot(off, up)) / r * 1.6 + frac(origin.xz * 0.37) * 17;
        tau *= 0.35 + 1.3 * (0.65 * HW_Noise(q + since * 0.05) + 0.35 * HW_Noise(q * 2.3 - since * 0.08));
        float a = saturate(1 - exp(-tau)) * (V.tIn > 0 ? V.T * exp(-dens * max(tw, 0)) : 1);
        float3 tint = HW_K_TINT[(int)clamp(P.z, 0, 8)];
        // grains scatter the light arriving from every side, so the puff takes the water's MEAN radiance (the fog's gradient averaged over
        // the sphere, Simpson's rule over up / level / down) times their albedo-like tint -- brighter than level water, as a lit silt-out is
        float meanL = (HW_FogGradient(-1) + 4 * HW_FogGradient(0) + HW_FogGradient(1)) / 6;
        float3 col = fogc * meanL * tint;
        return float4(col * a, a);
    }
    return 0;
}

// 2026-10-31 STAGE 4: THE WELDER'S ARC LIGHTS THE WATER (UnderParticles.ArcMarker -5.95, additive). The arc is a point of light; the water
// scatters part of it toward the eye along the whole view ray (single scattering of a point source: in-scatter b x I / (4 pi r^2) x
// exp(-c r) at each point of the ray; Mobley 1994, ch. 5), so the arc wears a halo that the water's own murk sizes. b = 0.8 c (sea water's
// single-scattering albedo is ~0.8-0.9 outside the blue: Mobley 1994; CHOSEN 0.8), c the water's RECORDED beam attenuation (HW_SHAFT_C);
// the arc's light HW_A_I and its flicker at the bubbles' rate CHOSEN.
static const float HW_A_I = 40.0;
static const float3 HW_A_COLOUR = float3(0.75, 0.88, 1.0);
float4 HW_ArcGlow(VsOut vertex)
{
    BillboardData bd = BillboardBuffer[vertex.index];
    float3 origin = bd.Color.xyz;
    float eyeDepthS = bd.reflective;
    float3 up = HW_OctUp(vertex.texcoord);
    float3 rd = normalize(vertex.wposition);
    float3 vf = normalize(view_to_world(float3(0, 0, -1)));
    float raw = Depth[vertex.position.xy].r;
    bool sky = raw <= 1e-7 || raw >= 1 - 1e-7;
    float lin = sky ? 1e4 : abs(linearize_depth(raw, frame_.Environment.projection_matrix));
    float travel = lin / max(dot(rd, vf), 0.05);
    HW_ViewR V = HW_View(rd, up, eyeDepthS);
    if (V.ok < 0.5) return 0;
    float c = HW_SHAFT_C[(int)clamp(bd.normal.z, 0, 8)], b = 0.8 * c;
    float T = frame_.frameTime;
    float flick = 0.75 + 0.25 * sin(T * 6.2831853 * HW_W_RATE) * sin(T * 37.0);
    // the closed form of the in-scatter integral along the ray for a point source: with the miss distance m and the ray's closest
    // approach at t0, the r^-2 part integrates to (atan((t1-t0)/m) - atan((ta-t0)/m)) / m; the exp(-c r) is taken at the closest approach
    float3 q = origin - V.ro;
    float t0 = dot(q, V.rr);
    float m = max(length(q - V.rr * t0), 0.01);
    float t1 = min(travel - V.tIn, 60.0);
    if (t1 <= 0) return 0;
    float ang = atan((t1 - t0) / m) - atan((0 - t0) / m);
    float L = HW_A_I * flick * b / (4 * 3.14159) * ang / m * exp(-c * (m + max(t0, 0)));
    float core = HW_A_I * flick * 0.02 * exp(-(m * m) / (0.015 * 0.015)) * (t0 > 0 && t0 < travel - V.tIn ? 1 : 0);   // the arc itself
    return float4(HW_A_COLOUR * (L + core) * (V.tIn > 0 ? V.T : 1), 0);
}

float4 HW_UnderParticles(VsOut vertex, bool shaftsOnly)
{
    BillboardData bd = BillboardBuffer[vertex.index];
    float3 eF = bd.Color.xyz;
    float shaftWord = floor(max(bd.Color.w, 0) / 8);               // 2026-10-31: Color.w = motes a cell + 8 x (the shafts' gain x 50 + 256 x the water type)
    float perCell = clamp(bd.Color.w - 8 * shaftWord, 0, 5);
    float shaftType = floor(shaftWord / 256);
    float shaftCode = shaftWord - 256 * shaftType;
    float shaftGain = shaftCode / 50;
    bool room = bd.AlphaCutout > -6.24 || (shaftsOnly && (abs(bd.normal.x) > 32.0 || abs(bd.normal.y) > 32.0 || abs(bd.normal.z) > 32.0));
    // Open water: the up and the mote gain ride in the normal. A room's normal is the box instead (three full
    // floats; the fourth is Reflectivity), because the UV cannot hold them. The up then comes from the fog.
    float shaftC = HW_SHAFT_C[(int)clamp(shaftType, 0, 8)];      // the water's RECORDED c, not the gameplay fog's (UnderParticles.ShaftWord)
    float eyeDepthS = bd.reflective;
    float3 nrm = bd.normal;
    float gain = room ? max(1.0, bd.SoftParticleDistanceScale - 1.0) : max(1.0, length(nrm) - 1.0);
    float3 up = room ? HW_FogUp(float3(0, 1, 0)) : normalize(nrm);
    float eyeDepth = room ? 0 : max(0, bd.reflective);
    float speedS = vertex.texcoord.x;
    // 2026-10-31 (owner: "Stop attatching to the camera and attach effects that are meant to be linked to the charactter to the correct
    // location"): uv.y carries the body's middle from the camera, 3 x 8 bits of 5 cm over +-6.4 m (UnderParticles.PackBody); -1: no body
    float bodyCode = vertex.texcoord.y;
    bool hasBody = bodyCode >= 0;
    float qz = floor(bodyCode / 65536), qy = floor((bodyCode - qz * 65536) / 256), qx = bodyCode - qz * 65536 - qy * 256;
    float3 bodyRel = hasBody ? float3(qx, qy, qz) * HW_P_BODYQ - 6.4 : float3(0, 0, 0);
    float3 bF = eF + bodyRel;                                      // the body in the motes' frame: the flecks stir round it, not the eye
    float3 rd = normalize(vertex.wposition);
    float3 vf = normalize(view_to_world(float3(0, 0, -1)));
    float raw = Depth[vertex.position.xy].r;
    bool sky = raw <= 1e-7 || raw >= 1 - 1e-7;
    float lin = sky ? 1e4 : abs(linearize_depth(raw, frame_.Environment.projection_matrix));
    float travel = lin / max(dot(rd, vf), 0.05);
    // A sealed room: specks and shafts start at the glass, not in the air. Marker -6.22 carries the room box (RoomMask).
    // The air box ends on the cell. The inner face of the armor sits just outside it, so a 40 cm skin
    // keeps those pixels clear. The field itself still starts at the glass, at the same size as open water.
    float roomExit = 0;
    float3 roomMin = float3(0, 0, 0), roomMax = float3(0, 0, 0), roomRight = float3(1, 0, 0), roomFwd = float3(0, 0, 1), roomUp = normalize(up);
    if (room)
    {
        float roomYaw, roomDepth;
        HW_RoomBox(bd.normal.x, bd.normal.y, bd.normal.z, bd.reflective, roomMin, roomMax, roomYaw, roomDepth);
        float fromFog = (frame_.Fog.mult - 1.0) * 100000.0;
        if (fromFog > 0.2 && fromFog < 900.0) eyeDepth = fromFog;
        else eyeDepth = roomDepth;
        eyeDepthS = eyeDepth;
        roomUp = normalize(up);
        HW_RoomAxes(roomUp, roomYaw, roomRight, roomFwd);
        roomExit = HW_ExactRoomExit(rd);
        if (roomExit < 0)
        {
            roomExit = HW_RoomExit(rd, roomRight, roomUp, roomFwd, roomMin, roomMax);
            float3 hitR = float3(dot(rd, roomRight), dot(rd, roomUp), dot(rd, roomFwd)) * travel;
            float3 skin = float3(0.40, 0.40, 0.40);
            if (all(hitR > roomMin - skin) && all(hitR < roomMax + skin)) return float4(0, 0, 0, 0);
        }
        if (travel <= roomExit) return float4(0, 0, 0, 0);
        speedS = 0;
        hasBody = false;
    }
    HW_ViewR V = HW_View(rd, up, eyeDepthS);                                   // 2026-10-31 third person: may start at the surface
    if (V.ok < 0.5) return 0;
    float maxT = room ? min(roomExit + HW_P_REACH, travel) : min(HW_P_REACH, travel - V.tIn);
    float elev = room ? dot(rd, up) : dot(V.rr, up);
    if (elev > 0.01) maxT = min(maxT, eyeDepth / elev);                        // never above the water
    float3 fogc; float dens; HW_WaterLook(bd.SoftParticleDistanceScale, fogc, dens);
    float lumF = dot(fogc, float3(0.2126, 0.7152, 0.0722));
    float pixAng = 2.0 / max(frame_.Environment.projection_matrix[1][1] * frame_.Screen.resolution.y, 1);
    float stir = !hasBody ? 0 : speedS > 0 ? saturate((speedS - 0.9) / 0.8) : saturate((-speedS - 0.3) / 1.0);
    float time = frame_.frameTime;
    float3 tint = (HW_P_WHITE * lumF + (1 - HW_P_WHITE) * fogc) * HW_P_BRIGHT * gain;
    float snellFade = (!room && eyeDepthS > 0.1) ? (1.0 - 0.85 * smoothstep(0.61, 0.70, elev)) : 1.0;
    if (shaftsOnly) return float4(HW_UnderGodrays(rd, up, eyeDepth, eF, travel, shaftC, fogc, time, shaftGain, vertex.position.xy, roomExit) * snellFade, 0);
    float3 acc = 0; float aacc = 0;

    if (perCell > 0 && maxT > 0.25)
    {
        // 3D DDA through the cells the ray crosses
        float3 o = room ? (eF + rd * roomExit) / HW_P_CELL : (eF + V.ro) / HW_P_CELL;
        int3 cell = (int3)floor(o);
        float3 stepv = sign(V.rr);
        float3 inv = 1.0 / max(abs(V.rr), 1e-5);
        float3 tMax = ((cell + max(stepv, 0)) - o) * stepv * inv;          // in cell units
        float3 tDelta = inv;
        float limit = (maxT - roomExit) / HW_P_CELL + 0.5;
        [loop] for (int it = 0; it < 40; it++)   // 18 m through a window, 7 m in open water; 0.8 m cells
        {
            // this cell and the far side of the wander: motes may sit up to the wander outside their own cell
            [loop] for (int j = 0; j < 5; j++)
            {
                if (j >= perCell) break;
                uint h = HW_PHash(cell, (uint)j);
                if (perCell - j < 1 && HW_PU(h) >= perCell - j) continue;
                float3 m = (cell + 0.15 + 0.7 * float3(HW_PU(h), HW_PU(h), HW_PU(h))) * HW_P_CELL;   // inside its cell with its wander and size: the walk never cuts a disc
                float phase = HW_PU(h) * 6.2831853, rate = 0.45 + 0.45 * HW_PU(h);
                m += float3(sin(time * rate + phase), sin(time * rate * 0.8 + phase * 1.7), sin(time * rate * 1.2 + phase * 2.3)) * HW_P_WANDER;
                float size = (0.02 + 0.02 * HW_PU(h)) * HW_P_SIZE;
                if (HW_PU(h) < 0.12) size *= 2.2;
                if (room)
                {
                    float3 moteR = float3(dot(m - eF, roomRight), dot(m - eF, roomUp), dot(m - eF, roomFwd));
                    float3 skin = float3(0.40, 0.40, 0.40);
                    if (all(moteR > roomMin - skin) && all(moteR < roomMax + skin)) continue;
                }
                float3 rel = m - eF;
                float elong = 1;
                float3 axis = up;
                float3 relB = m - bF;                                  // from the body (2026-10-31: was from the eye)
                float dist0 = length(relB);
                if (stir > 0 && dist0 < HW_P_STIR)
                {
                    // stirred: swirl round the body's up axis, grow, stretch into a tumbling flake
                    float near = stir * (1 - dist0 / HW_P_STIR);
                    float ang = near * (time * (1.0 + 2.0 * HW_PU(h)) + phase);
                    float3 side = relB - up * dot(relB, up);
                    float3 perp = cross(up, side);
                    relB = up * dot(relB, up) + side * cos(ang * 0.3) + perp * sin(ang * 0.3) + up * (0.15 * near * sin(time * 1.3 + phase));
                    rel = relB + bodyRel;
                    size *= 1 + 0.8 * near;
                    elong = 1 + 3.0 * near;
                    float spin = time * (2.0 + 4.0 * HW_PU(h)) + phase;
                    axis = normalize(side * cos(spin) + up * sin(spin) + 1e-4);
                }
                float tc, tw = 0;
                float3 off;
                if (room)
                {
                    tc = dot(rel, rd);
                    if (tc < max(0.2, roomExit) || tc > maxT) continue;
                    off = rel - rd * tc;
                }
                else
                {
                    float3 relR = rel - V.ro;
                    tw = dot(relR, V.rr);
                    tc = V.tIn + tw;
                    if (tw < 0 || tc < 0.2 || tw > maxT) continue;
                    off = relR - V.rr * tw;
                }
                float va = dot(off, axis);
                off -= axis * va * (1 - 1 / elong);
                float rEff = max(size, tc * pixAng * 1.25);
                float r2 = dot(off, off) / (rEff * rEff);
                if (r2 > 1.2 || HW_DrySurface(rel)) continue;
                float a = exp(-r2 * 3.5) * saturate((1 - r2) * 4) * (size / rEff) * (size / rEff);
                float seen = room ? tc - roomExit : tw;
                float fadeIn = room ? smoothstep(0.0, 0.15, seen) : smoothstep(0.25, 0.8, tc);
                float along = room ? seen : tw;
                a *= fadeIn * (1 - smoothstep(HW_P_REACH * 0.7, HW_P_REACH, along)) * exp(-dens * along) * (V.tIn > 0 ? V.T : 1);
                float g = HW_MoteZenith(dot(rel / max(length(rel), 1e-4), up));
                a = saturate(a * 0.85 * (1 + 0.4 * (elong - 1)));
                float lit = 1;
                float glint = elong > 1.05 ? HW_Glint(axis, V.rr, up, eyeDepthS - dot(rel, up), shaftC) : 0;   // stage 1: a tumbling flake's glint
                float3 c = tint * g * (1 + 0.25 * (elong - 1)) * (lit + glint);
                acc += (1 - aacc) * a * c; aacc += (1 - aacc) * a;
            }
            if (min(tMax.x, min(tMax.y, tMax.z)) > limit) break;
            if (tMax.x < tMax.y && tMax.x < tMax.z) { cell.x += (int)stepv.x; tMax.x += tDelta.x; }
            else if (tMax.y < tMax.z) { cell.y += (int)stepv.y; tMax.y += tDelta.y; }
            else { cell.z += (int)stepv.z; tMax.z += tDelta.z; }
        }
    }

    if (perCell > 0) HW_MarineSnow(acc, aacc, eF, bF, hasBody, stir, rd, up, eyeDepthS, maxT, pixAng, tint, dens, shaftC, (int)clamp(shaftType, 0, 8), 1.0, time, V);
    if (perCell > 0) HW_Seeps(acc, aacc, eF, up, eyeDepthS, travel, pixAng, lumF, dens, (int)clamp(shaftType, 0, 8), time, V);   // stage 3: gas seeps   // stage 1: the record's litres, whatever the motes' tuning
    // sun shafts: light added behind the specks (HW_UnderGodrays), up to the scene's depth
    // (2026-10-31: the shafts are no longer added here: light with no alpha is thrown away by the weighted transparency; see ShaftMarker)
    return float4(acc * snellFade, aacc * snellFade);
}

// 0.14.0: Revale's visual43 sprites, verbatim: the final-scene water veil (visual33/34: Reflectivity is now the eye's depth, the
// forward-scattered glow lobe is gone; the Snell boundary and distant water path are fogged), the helmet lamp's cone (-5.5), rain
// impacts (-4.1: a pinprick, then two thin ripples), the particulates' dot (-4.5), the wake's froth crops (> -3.75).
// Soft, bounded procedural sprites; no missile-glare texture or hard luminous core.
float4 HW_VisualSprite(VsOut vertex, bool shaft)
{
    float marker=BillboardBuffer[vertex.index].AlphaCutout;
    float4 payload=BillboardBuffer[vertex.index].Color;
    [branch] if(marker < -6.28 && marker > -6.4) return HW_UnderBody(vertex);       // 2026-10-31 breath / suit puff, anchored to the body (UnderParticles.BodyMarker -6.32)
    [branch] if(shaft && marker < -5.93 && marker > -5.97) return HW_ArcGlow(vertex);         // 2026-10-31 stage 4: the welder's arc in the water (UnderParticles.ArcMarker -5.95), additive; clear of MarkShaft -6
    bool hwSb = shaft && marker < -6.42 && marker > -6.48;   // the shafts' own sprite (ShaftMarker -6.45), additive. 2026-11-01: ONE call of HW_UnderParticles for both (two calls put two inlined copies of it in every variant)
    [branch] if(marker < -6.15 && marker > -6.21) return HW_UnderEvent(vertex);       // 2026-10-31 stage 2: entry burst / silt cloud (UnderParticles.EventMarker -6.18)
    [branch] if(hwSb || (marker < -6.1 && marker > -6.4)) return HW_UnderParticles(vertex, hwSb);   // 2026-10-31 particles under water (GPU), or the shafts' sprite
    if(marker < -6.5) {
        // Final-scene water veil. This pass sees opaque terrain and sky together, including
        // planet LOD that bypasses the engine's ordinary geometry fog. Reflectivity is the
        // eye's depth below the water surface; the normal is local water up.
        bool room=marker < -7.1 && marker > -7.3;
        float eyeDepth=BillboardBuffer[vertex.index].reflective;
        if(!room && (eyeDepth <= 0.002 || !HW_UnderIsWater(frame_.Fog.density)))
            return float4(0, 0, 0, 0);
        float sub=room ? 1.0 : smoothstep(0.0, 0.15, max(eyeDepth, 0.0));
        eyeDepth=max(0,eyeDepth);
        float3 wash=payload.rgb*payload.a;
        float alphaW=payload.a;
        float3 upB=BillboardBuffer[vertex.index].normal;
        if(dot(upB,upB) > 0.25) {
            float3 rdW=normalize(vertex.wposition);
            float elev=dot(rdW,normalize(upB));
            float window=smoothstep(0.60,0.72,elev);
            float rawB=Depth[vertex.position.xy].r;
            bool skyB=rawB <= 1e-7 || rawB >= 1-1e-7;
            float travel=skyB ? 10000 : abs(linearize_depth(rawB,frame_.Environment.projection_matrix));
            // A ray above the waterline exits at eyeDepth/elev. Beyond that point the
            // Snell boundary is opaque, even if the depth buffer contains terrain.
            bool exits=elev > .01 && (skyB || travel*elev > eyeDepth);
            float waterPath=exits ? min(travel,eyeDepth/max(elev,.01)) : travel;
            // Sealed room (marker -7.2): the grade starts at the glass. Interior pixels stay clear.
            if(room) {
                float3 bmin, bmax, right, fwd;
                float roomYaw, roomDepth;
                HW_RoomBox(payload.r, payload.g, payload.b, BillboardBuffer[vertex.index].reflective, bmin, bmax, roomYaw, roomDepth);
                float fromFog=(frame_.Fog.mult - 1.0) * 100000.0;
                eyeDepth=(fromFog > 0.2 && fromFog < 900.0) ? fromFog : roomDepth;
                float3 upN=normalize(upB);
                HW_RoomAxes(upN, roomYaw, right, fwd);
                float3 vf=normalize(view_to_world(float3(0, 0, -1)));
                float rayT=skyB ? 10000 : travel / max(dot(rdW, vf), 0.05);
                float exitT=HW_ExactRoomExit(rdW);
                 if (exitT < 0) exitT=HW_RoomExit(rdW, right, upN, fwd, bmin, bmax);
                if(rayT <= exitT) return float4(0, 0, 0, 0);
                float elevR=dot(rdW, upN);
                bool exitsR=elevR > 0.01 && (skyB || rayT * elevR > eyeDepth);
                float endR=exitsR ? min(rayT, eyeDepth / max(elevR, 0.01)) : rayT;
                waterPath=max(0, endR - exitT);
                // A flooded frame is dim sun (about 0.12 at 200 m) plus the same fog. The room tag
                // keeps that fog off the walls and the engine sun is restored so the room stays lit,
                // so this sprite has to put both back on whatever is past the glass. payload.a is that sun.
                float3 spec=HW_UnderFogSpectrum(frame_.Fog.density);
                float3 fogC=HW_WaterFogColour(rdW, upN);
                float3 beer=saturate(frame_.Fog.mult * (1.0 - exp(-waterPath * frame_.Fog.density * spec)));
                float beerA=beer.g;
                float sunK=saturate(payload.a);
                if(sunK < 0.02) sunK=0.12;
                float distantR=1-exp(-max(0, waterPath-24)*.023);
                float windowR=smoothstep(0.60, 0.72, elevR);
                float blockedR=exitsR ? 1-windowR : 0;
                if(skyB && elevR <= .01) blockedR=1;
                float veilR=saturate(max(blockedR, distantR));
                beerA=saturate(max(beerA, veilR));
                // Premultiplied, the same way the open veil is. A straight colour here was added on top of the
                // full-sun hillside, so the window stayed bright. keep is the share of that hillside that remains.
                float keep=sunK * (1.0 - beerA);
                return float4(fogC * beerA, saturate(1.0 - keep));
            }
            float distant=1-exp(-max(0,waterPath-24)*.023);
            float blocked=exits ? 1-window : 0;
            // Sky outside the mesh also needs the boundary, not just a distant fade.
            if(skyB && elev <= .01) blocked=1;
            // v0.2.5: clear the flat legacy -7 underwater wash decal inside Snell's window (Hydro lakes & MSAA fallback)
            // while keeping the TIR exterior and distant pelagic veil fully intact.
            float snellClear=exits ? (1.0 - 0.90 * window) : 1.0;
            wash*=snellClear;
            alphaW*=snellClear;
            float veil=saturate(max(blocked,distant));
            if(veil > 0) {
                wash=wash*(1-veil)+HW_WaterFogColour(vertex.wposition,upB)*veil;
                alphaW=1-(1-alphaW)*(1-veil);
            }
        }
        wash*=sub;
        alphaW*=sub;
        return float4(wash,alphaW);
    }
    float2 uv=vertex.texcoord*2-1;
    float2 a=uv-float2(-.25,.22), b=uv-float2(.3,-.18), c=uv-float2(.08,.48);
    float splash=saturate(1.4*(exp(-dot(a,a)*14)+.8*exp(-dot(b,b)*19)+.55*exp(-dot(c,c)*25)));
    splash *= saturate((1-dot(uv,uv))*3);
    float mask=shaft ? exp(-uv.x*uv.x*6)*pow(saturate(1-uv.y*uv.y),2) : splash;
    if(shaft && marker < -5.25 && marker > -5.75) {
        // Helmet spotlight: a soft cone that broadens away from the lamp.
        float along=saturate((uv.y+1)*.5);
        float cone=.12+.88*along;
        mask=exp(-uv.x*uv.x*4/(cone*cone))*smoothstep(-1,-.4,uv.y)*(1-smoothstep(.3,1,uv.y));
    }
    // Brief micro-splash crown: a soft drop plus a fading mist halo. Age arrives in Reflectivity.
    if(!shaft && marker < -4.0 && marker > -4.2) {
        float age=saturate(BillboardBuffer[vertex.index].reflective);
        float radius=length(uv);
        float drop=exp(-radius*radius*95);
        float halo=exp(-radius*radius*22);
        float life=smoothstep(0.0, 0.15, age)*(1.0-smoothstep(0.25, 1.0, age));
        mask=saturate(drop*0.95+halo*0.35)*life*(1-smoothstep(.86,.98,radius));
        if(HW_UnderIsWater(frame_.Fog.density)) {
            float elevU=dot(normalize(vertex.wposition), HW_FogUp(float3(0, 1, 0)));
            mask*=1.0 - 0.92 * smoothstep(0.60, 0.69, elevU);
        }
    }
    // Suspended particulate (marker -4.5, RevaleVisualSupport.UnderwaterMotes): one soft round dot.
    if(!shaft && marker < -4.25 && marker > -4.75) {
        float r2=dot(uv,uv);
        mask=exp(-r2*3.5)*saturate((1-r2)*4);
    }
    if(!shaft && marker > -3.75) {
        float radius=length(uv);
        // Randomized crop/rotation per patch; fade changes opacity, never texture coordinates.
        float seed=BillboardBuffer[vertex.index].reflective;
        float angle=seed*2.399963;
        float cs=cos(angle),sn=sin(angle);
        float2 q=float2(cs*uv.x-sn*uv.y,sn*uv.x+cs*uv.y)*.23;
        q+=float2(.35+frac(seed*.618)*.3,.35+frac(seed*.413)*.3);
        float froth=TextureAtlas.Sample(LinearSampler,q).a;
        mask=(1-smoothstep(.55,1,radius))*froth;
        if(HW_UnderIsWater(frame_.Fog.density)) {
            float elevU=dot(normalize(vertex.wposition), HW_FogUp(float3(0, 1, 0)));
            mask*=1.0 - 0.92 * smoothstep(0.60, 0.69, elevU);
        }
    }
    float4 color=payload;
    float fade=1;
#ifdef SOFT_PARTICLE
    float scene=linearize_depth(Depth[vertex.position.xy].r,frame_.Environment.projection_matrix);
    float here=linearize_depth(vertex.position.z,frame_.Environment.projection_matrix);
    fade=saturate((here-scene)/(shaft ? 1.5 : .15));
#else
    if(shaft) return 0; // fail dark when no opaque depth binding is available
#endif
    float alpha=color.a*mask*fade;
    return float4(color.rgb*alpha,shaft ? 0 : alpha);
}

// Vanilla weather lightning uses WeaponLaser with Color=(100,100,100,1000).
// Those extreme values can turn into a dark silhouette in the underwater
// transparent composite. Only that exact signature is remapped to bounded,
// cool emissive light; weapon lasers and other transparent materials are left alone.
float4 HW_UnderwaterLightning(float4 color, float4 raw)
{
    float tag=frac(frame_.Fog.density*1000.0);
    bool water=abs(tag-0.0371)<0.002 || abs(tag-0.0471)<0.002 || abs(tag-0.0571)<0.002 || abs(tag-0.0671)<0.002 || abs(tag-0.0771)<0.002;   // 2026-10-31 + green/brown classes
    if(water && abs(raw.r-100)<.5 && abs(raw.g-100)<.5 && abs(raw.b-100)<.5 && abs(raw.a-1000)<2)
    {
        float shape=sqrt(saturate(color.a/1000.0));
        return float4(2.0,2.35,2.8,1.0)*shape;
    }
    return color;
}
