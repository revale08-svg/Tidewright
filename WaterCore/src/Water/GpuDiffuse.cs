// 2026-11-10 DIFFUSE PARTICLES ON THE GPU: spray, foam and air bubbles (the Overlord's task: "physically based spray, foam and air bubbles
// to the sea surf and to waterfalls. Effects must appear only where the physical process that makes them happens").
//
// THE METHOD: Ihmsen, Akinci, Akinci & Teschner 2012, "Unified spray, foam and air bubbles for particle-based fluids", The Visual
// Computer 28 (CGI 2012) -- [I12] below. The constants it leaves to the user are taken from SPlisHSPlasH's FoamGenerator, the reference
// implementation of [I12] by the same group (splishsplash.readthedocs.io, FoamGenerator: --ta 4000, --wc 50000, -b 2.0, -d 0.8,
// --lifetime 2.0 5.0, -r 0.025, -t 0.02) -- [SPH] below.
//
// OUR WATER IS NOT SPH. The samples are the columns of the GPU near-shore window (GpuSurf: 256 x 256 columns of 2 m, the depth-integrated
// non-hydrostatic shallow-water model): a column's surface point (its centre at the surface eta), its velocity (the depth-averaged
// face velocities, and the surface's own vertical speed, S_Qf.w) and its normal (from the surface's slope). What changes for that, each
// on top of the cited value (DiffuseScale, logged at start):
//   - the neighbour sums ([I12] eq. 2, 4, 5) run over the columns within h = 2 dx (as [SPH]'s support 4 r = 2 particle spacings). A
//     surface particle in [I12]'s 3D lattice has fluid neighbours in its own layer and below; a column has them only in its own plane.
//     The sums are scaled by NeighbourScale = (the 3D half-space lattice's sum of W) / (the 2D lattice's), so tau_ta and tau_wc keep
//     their meaning (computed, not chosen: Lattice()).
//   - E_k = 0.5 m v^2: [I12]'s tau_k 5..50 are in its scenes' own units ([SPH] even sets them from each frame's maxima). The mass is set so
//     that tau_k's lower limit falls where real water starts to trap air: a turbulent plunging jet entrains air above V_e ~ 0.8 m/s (Chanson,
//     'Air bubble entrainment in turbulent water flows', the onset correlation mu V / sigma = 0.0109 (1 + 3.375 e^(-70 v'/V)) over the data
//     of Ervine et al. 1980 and McKeogh 1978; 0.5-2 m/s in turbulent flows generally): m = 2 tau_k,min / V_e^2 = 15.6, so I_k rises from
//     0.8 m/s to full at 2.5 m/s ([I12]'s own 10:1 between the limits).
//   - one sprite stands for many of [I12]'s droplets: [I12]'s diffuse radius is a tenth of the fluid's (r_d = 0.0025 m at [SPH]'s
//     r = 0.025 m); a sprite of radius Rs holds (Rs / r_d)^3 of them, and a column has dx^2 / (2 r)^2 of [SPH]'s surface particles. So the
//     sprites a column makes = [SPH]'s k x (dx^2 / (2r)^2) x (r_d / Rs)^3.
//   - the classification ([I12] 3.2: under 6 fluid neighbours spray, over 20 bubble) by the fraction phi of the kernel ball (radius
//     h_c = [SPH]'s 4 r = 0.1 m) under the surface: the full 3D lattice has 33 points within 2 spacings, so spray = phi < 6/33, bubble =
//     phi > 20/33. The ball's fraction under a plane at t = (eta - z) / h_c: (1 + t)^2 (2 - t) / 4.
//   - the bubbles' drag k_d is per [SPH]'s step of 0.02 s; per our dt: 1 - (1 - k_d)^(dt / 0.02) (the same relaxation per second).
//   - the water's velocity under the surface: the shallow-water profile, horizontal = the depth average, vertical linear from 0 at the bed
//     to the surface's own speed.
// COLLISION: the bed as a signed distance -- d = (z - b) / sqrt(1 + |grad b|^2), the normal (-grad b, 1) normalised (the first-order
// distance to a height field). A particle closer than its radius is pushed out along the normal and loses its speed into the ground; a
// spray drop that reaches dry ground is gone (soaked in). One that is found deeper than its radius under the ground went through it in
// one step: counted (the "through terrain" probe), then pushed out.
// THE POOL: a ring of MaxParticles slots; a spawn takes the next slot (InterlockedAdd on the cursor). A slot still alive when it is taken
// is counted (the overflow probe).
// Everything here runs in compute shaders on the render thread's context (GpuSurfDrive), nothing on the game thread.
using System;

namespace HopelessWater
{
    internal static class GpuDiffuse
    {
        internal const int MaxParticles = 1 << 18;          // 262144 slots x 32 bytes = 8 MB
        internal const int Stats = 64;                      // the probe counters (ST_* below; 32.. the falls')
        internal static readonly string[] Entries = { "D_Clear", "D_Spawn", "D_Step", "D_FClear", "D_FSpawn", "D_FStep", "D_BSpawn", "D_Birth", "D_Crest" };   // 2026-11-12 D_Crest: air on the Fourier crests, across the sea, not the shore band
        internal const int MaxFallParticles = 1 << 16;      // 65536 slots for the waterfalls' particles (2 MB)
        internal const float TerminalV = 9.09f;            // m/s: a drop of [I12]'s r_d (5 mm across), Gunn & Kinzer 1949 (J. Meteor. 6, table 2)
        internal static bool On = true;                     // default ON (the Overlord: no switches to flip)

        // [I12] section 4: the potentials' limits, all scenes
        internal const float TauTaMin = 5, TauTaMax = 20, TauWcMin = 2, TauWcMax = 8, TauKMin = 5, TauKMax = 50;
        internal const float NormalVel = 0.6f;              // [I12] eq. 7
        internal const float KTa = 4000, KWc = 50000;       // [SPH] --ta, --wc (samples a second a fluid particle at full potentials)
        internal const float Buoyancy = 2.0f, Drag = 0.8f;  // [SPH] -b, -d (per its 0.02 s step)
        internal const float LifeMin = 2, LifeMax = 5;      // [SPH] --lifetime (s, the foam)
        internal const float RSph = 0.025f, DtSph = 0.02f;  // [SPH] -r (m), -t (s)
        internal const float SprayN = 6, BubbleN = 20;      // [I12] 3.2
        internal const float OnsetV = 0.8f;                 // m/s, air entrainment's onset (Chanson; Ervine et al. 1980): sets E_k's mass (see the head)
        internal static float KMass { get { return 2 * TauKMin / (OnsetV * OnsetV); } }
        internal const float SpriteR = 0.1f;                // CHOSEN: a sprite's radius (m); sets how many of [I12]'s droplets one holds

        /// <summary>[I12]'s W(x, h) = 1 - |x| / h summed over a lattice of spacing 1 within h = 2: the 3D half-space a surface particle
        /// has (its own layer and the layers below, itself left out) and the 2D plane a column has. And the 3D full ball's point count.</summary>
        internal static void Lattice(out double half3, out double plane2, out int full3)
        {
            half3 = 0; plane2 = 0; full3 = 0;
            for (int z = -2; z <= 2; z++) for (int y = -2; y <= 2; y++) for (int x = -2; x <= 2; x++)
            {
                double r = Math.Sqrt(x * x + y * y + z * z); if (r > 2) continue; full3++;
                if (r == 0) continue; double wgt = 1 - r / 2;
                if (z <= 0) half3 += wgt; if (z == 0) plane2 += wgt;
            }
        }

        /// <summary>The numbers that carry [I12]/[SPH] to our columns (see the head). Logged once.</summary>
        internal static string DiffuseScale(float dx, out float nScale, out float perCol, out int full)
        {
            double h3, p2; Lattice(out h3, out p2, out full); nScale = (float)(h3 / p2);
            double rd = RSph / 10, area = dx * dx / ((2.0 * RSph) * (2.0 * RSph)), vol = Math.Pow(rd / SpriteR, 3); perCol = (float)(area * vol);
            return "diffuse: [I12] Ihmsen et al. 2012 + [SPH] FoamGenerator; neighbour sums x " + nScale.ToString("0.000") + " (3D half-space " + h3.ToString("0.000") + " / 2D " + p2.ToString("0.000") + "), "
                 + "a column = " + area.ToString("0") + " of [SPH]'s surface particles, a sprite (r " + SpriteR + " m) = " + (1 / vol).ToString("0") + " droplets of r " + rd + " m: sprites a column a second at full potentials "
                 + (KTa * perCol).ToString("0.0") + " (trapped air) / " + (KWc * perCol).ToString("0.0") + " (crests); spray under " + SprayN + "/" + full + ", bubbles over " + BubbleN + "/" + full + " of the kernel ball under water (h_c " + (4 * RSph) + " m); E_k's mass " + KMass.ToString("0.0") + " (I_k from " + OnsetV + " to " + Math.Sqrt(2 * TauKMax / KMass).ToString("0.00") + " m/s)";
        }

        /// <summary>The constant buffer (16 floats x 4) for one frame.</summary>
        /// <summary>Where the window lies on the planet (the bricks are in the planet's own metres): the tile's frame (TangentGrid), the sea
        /// level's radius, the window's corner, and the bricks' size; HashCap 0: no bricks (the bed's height field alone).</summary>
        internal struct BrickFrame { public VRageMath.Vector3 Up, E1, E2; public float R0, Half, Level, CornerX, CornerY, Span, Step; public int HashCap; }

        /// <summary>The Fourier sea the air streaks ride (cascade 0 and 1). On is 0 for a river. CamX/CamY are the camera in the window, metres.</summary>
        internal struct Skim { public float On, Blend, Hs, Field, M0x, M0y, L0, S0, M1x, M1y, L1, S1, CamX, CamY, Omega; }

        /// <summary>The constant buffer for one frame. Skim is zero for a river or a fall.</summary>
        internal static float[] Cb(float dt, float g, float dx, uint frame, float nScale, float perCol, int full, float shiftX, float shiftY, BrickFrame bf, int lips = 0, bool river = false, float windX = 0, float windY = 0, Skim skim = default(Skim))
        {
            float kd = 1 - (float)Math.Pow(1 - Drag, dt / DtSph);
            return new float[]
            {
                dt, g, dx, BitConverter.ToSingle(BitConverter.GetBytes(frame), 0),            // D_P: w the frame number (as uint bits)
                nScale, KTa * perCol, KWc * perCol, NormalVel,                                 // D_K
                SprayN / full, BubbleN / full, 4 * RSph, SpriteR,                              // D_C: the classification fractions, h_c, the sprite's radius
                Buoyancy, kd, shiftX, shiftY,                                                  // D_B: k_b, k_d this dt, the window's shift this frame (m)
                bf.Up.X, bf.Up.Y, bf.Up.Z, bf.R0,                                              // D_U
                bf.E1.X, bf.E1.Y, bf.E1.Z, bf.Half,                                            // D_E1
                bf.E2.X, bf.E2.Y, bf.E2.Z, bf.Level,                                           // D_E2
                bf.CornerX, bf.CornerY, bf.Span, bf.Step,                                      // D_W
                BitConverter.ToSingle(BitConverter.GetBytes(bf.HashCap), 0), (float)(1.0 / 2048), KMass, river ? 1 : 0,   // D_X: the hash's slots (int bits), the samples' unit (m), E_k's mass
                TerminalV, FallPerM3, (float)JetLattice(), lips,                              // D_A
                windX, windY, 0, 0,                                                        // D_N: the wind drift (m/s) in the window's plane
                skim.M0x, skim.M0y, skim.L0, skim.S0,                                      // D_S0: cascade 0, camera modulo its length, the length, the cell
                skim.M1x, skim.M1y, skim.L1, skim.S1,                                      // D_S1: cascade 1
                skim.Blend, skim.Hs, skim.On, skim.Field,                                  // D_S2: the pair's blend, Hs, 1 when the crests are on, 1 when the shore field is bound
                skim.CamX, skim.CamY, skim.Omega, 0,                                     // D_S3: the camera in the window (m), z the peak wave's angular frequency (rad/s)
            };
        }
        internal const int CbFloats = 60;
        /// <summary>A jet particle's trapped-air sum in [I12]'s lattice (spacing 1, h = 2): its pool neighbours (its own layer and the ones
        /// below), each W (1 - v.x) with the jet's velocity straight down into them: sum W (1 + |o_z| / r).</summary>
        internal static double JetLattice()
        {
            double s = 0;
            for (int z = -2; z <= 0; z++) for (int y = -2; y <= 2; y++) for (int x = -2; x <= 2; x++) { double r = Math.Sqrt(x * x + y * y + z * z); if (r == 0 || r > 2) continue; s += (1 - r / 2) * (1 - z / r); }
            return s;
        }
        /// <summary>The falls' sprites a cubic metre of impact zone a second at I = 1: [SPH]'s k_ta per (2r)^3 particle, times (r_d / Rs)^3.</summary>
        internal static float FallPerM3 { get { double rd = RSph / 10; return (float)(KTa / Math.Pow(2 * RSph, 3) * Math.Pow(rd / SpriteR, 3)); } }
        internal const int BrickB = 8, BrickUints = BrickB * BrickB * BrickB / 2;   // GroundBricks.B; two 16-bit samples a uint

        /// <summary>The bricks' hash slot of a cell (the kernel's D_Hash3, the same arithmetic).</summary>
        internal static uint Hash3(int x, int y, int z, int cap) { unchecked { return (((uint)x * 73856093u) ^ ((uint)y * 19349663u) ^ ((uint)z * 83492791u)) & (uint)(cap - 1); } }

        // the probe counters (uint each)
        internal const int ST_Spawned = 0, ST_FromTa = 1, ST_FromWc = 2, ST_Spray = 3, ST_Foam = 4, ST_Bubble = 5, ST_Trans = 6 /* 9: from x 3 + to */,
            ST_Through = 15, ST_Overflow = 16, ST_DiedLife = 17, ST_DiedOut = 18, ST_DiedDry = 19, ST_TaMilli = 20, ST_WcMilli = 21, ST_Cols = 22, ST_Cursor = 23,
            ST_KMilli = 24, ST_Wanted = 25, ST_CurvCols = 26, ST_CrestCols = 27, ST_BrickReads = 28, ST_FieldReads = 29, ST_NotBorn = 30, ST_DiedSolid = 31;
        internal static readonly string[] ClassName = { "dead", "spray", "foam", "bubble" };

        internal static readonly string Source = @"
// HW_DIFF: spray, foam and air bubbles (GpuDiffuse.cs; Ihmsen et al. 2012). Generated -- do not edit.
#define SN 256
#define DMAX 262144
cbuffer D_Cb : register(b0)
{
    float4 D_P;   // x dt (s), y g, z dx (m), w the frame (uint bits)
    float4 D_K;   // x the neighbour sums' scale, y sprites a column a second at I_ta = 1 (k_ta), z at I_wc = 1 (k_wc), w the normal-velocity bar (eq. 7)
    float4 D_C;   // x the spray fraction, y the bubble fraction, z h_c (m), w the sprite's radius (m)
    float4 D_B;   // x k_b, y k_d this dt, zw the window's shift this frame (m: the particles move by -shift)
    float4 D_U;   // the tile's up; w its R0 (m)
    float4 D_E1;  // its E1; w half its width (m)
    float4 D_E2;  // its E2; w the sea level's radius (m)
    float4 D_W;   // xy the window's corner in the tile's plane (m); z the bricks' span (m); w their sample step (m)
    float4 D_X;   // x the bricks' hash slots (int bits; 0: no bricks), y the samples' unit (m), z E_k's mass (GpuDiffuse.KMass), w 1: Hydro's river window (Qf.x 1: spawn nothing)
    float4 D_A;   // x the drops' terminal speed (m/s, Gunn & Kinzer 1949), y the falls' sprites a m^3 of impact zone a second at full potentials, z the jet's trapped-air lattice sum, w the lips
    float4 D_N;   // xy the wind in the window's plane, at about half of U10 (m/s). Its direction is the way the waves travel. Rivers pass 0.
    float4 D_S0;  // cascade 0: camera modulo its length (m), the length, the cell
    float4 D_S1;  // cascade 1, the same
    float4 D_S2;  // x the pair's blend, y Hs (m), z 1: crest air is on, w 1: the shore field is bound
    float4 D_S3;  // xy the camera in the window (m), z the peak wave's angular frequency (rad/s)
};
Texture2D<float4> D_Fft : register(t46);   // the Fourier sea (the water's HW_FftTex). Crest air reads it. The shore columns do not.
StructuredBuffer<float>  D_Bed : register(t0);     // GpuSurf's S_Bed
StructuredBuffer<float>  D_Dd  : register(t1);     // S_Dd: depth (m)
StructuredBuffer<float2> D_UV  : register(t2);     // S_UV: the face velocities
StructuredBuffer<float4> D_Qf  : register(t3);     // S_Qf: w the surface's vertical speed
StructuredBuffer<float4> D_Nh  : register(t4);     // S_Nh: z 1 breaking (logged with the spawns)
struct DPart { float3 x; float life; float3 v; uint meta; };   // meta: bits 0-1 the class (0 dead, 1 spray, 2 foam, 3 bubble), 2-3 the source (1 trapped air, 2 crest; the falls' pool: 1 a fall, 2 a body, 3 a splash), 8-31 a bubble's depth (cm) (the falls' pool: 4-12 its record, 13-31 the depth)
StructuredBuffer<uint>   D_BrickD : register(t5);  // the bricks' samples: GpuDiffuse.BrickUints a slot, two 16-bit samples a uint (Cosmos' GroundBricks: 1/2048 m, > 0 air)
StructuredBuffer<int4>   D_BrickH : register(t6);  // the hash: cell x, y, z (in spans of the planet's own metres), slot + 1 (0: empty)
RWStructuredBuffer<DPart> D_Pool : register(u0);
RWByteAddressBuffer D_St : register(u1);           // the probe counters (GpuDiffuse.ST_*)

uint D_Ix(int i, int j) { return (uint)(i + SN * j); }
bool D_In(int i, int j) { return i >= 0 && j >= 0 && i < SN && j < SN; }
float D_Phi(float I, float lo, float hi) { return (min(I, hi) - min(I, lo)) / (hi - lo); }   // [I12] eq. 1
uint D_Hash(uint s) { s ^= 2747636419u; s *= 2654435769u; s ^= s >> 16; s *= 2654435769u; s ^= s >> 16; s *= 2654435769u; return s; }
float D_Rand(inout uint s) { s = D_Hash(s); return (s & 0xFFFFFF) / 16777216.0; }

float D_Eta(uint c) { return D_Bed[c] + D_Dd[c]; }
// a column's surface point, velocity and normal
float3 D_Vel(int i, int j)
{
    uint a = D_Ix(i, j);
    float u = 0.5 * (D_UV[a].x + (i > 0 ? D_UV[a - 1].x : D_UV[a].x)), v = 0.5 * (D_UV[a].y + (j > 0 ? D_UV[a - SN].y : D_UV[a].y));
    return float3(u, v, D_Qf[a].w);
}
float3 D_Nrm(int i, int j)
{
    uint a = D_Ix(i, j); float dx = D_P.z;
    float ex = (i > 0 && i + 1 < SN) ? (D_Eta(a + 1) - D_Eta(a - 1)) / (2 * dx) : 0, ey = (j > 0 && j + 1 < SN) ? (D_Eta(a + SN) - D_Eta(a - SN)) / (2 * dx) : 0;
    return normalize(float3(-ex, -ey, 1));
}
// the SURFACE water's velocity for the potentials: in a breaking column (GpuSurf's S_Nh.z, Kazolea et al. 2014's front) the crest's water
// moves with the crest -- Barthelemy et al. 2018 (JFM 841, 'On a unified breaking onset threshold for gravity waves in deep and
// intermediate depth water'): breaking starts where the crest's surface speed reaches 0.85 of the crest's speed, and a breaker's crest
// water runs at it. The crest's speed: the long-wave speed of the local water, sqrt(g d) (d the column's whole depth). Elsewhere the depth
// average (the shallow-water model's own velocity; the profile under a non-breaking wave is near uniform in shallow water).
float3 D_VelS(int i, int j)
{
    float3 v = D_Vel(i, j); uint a = D_Ix(i, j);
    if (D_Nh[a].z > 0.5)
    {
        float c = sqrt(D_P.y * max(D_Dd[a], 0)), hs = length(v.xy);
        float2 nh = D_Nrm(i, j).xy; float2 dir = hs > 1e-3 ? v.xy / hs : (length(nh) > 1e-4 ? normalize(nh) : float2(1, 0));   // still water under a front: the way the front faces
        if (hs < c) v.xy = dir * c;
    }
    return v;
}
// the SURFACE's normal for the crest potential: a breaking column's front face is vertical -- a breaker's front steepens to the vertical and
// then overturns (Longuet-Higgins & Cokelet 1976, Proc. R. Soc. A 350, the computed overturning wave), far under our 2 m columns, whose
// own slope only shows the smooth hump round it. So its normal is horizontal, the way the crest runs. Elsewhere the resolved slope's.
float3 D_NrmS(int i, int j)
{
    uint a = D_Ix(i, j);
    if (D_Nh[a].z > 0.5) { float2 d = D_VelS(i, j).xy; if (length(d) > 1e-4) return float3(normalize(d), 0); }
    return D_Nrm(i, j);
}
// the bilinear field at a point of the window's plane (m): bed, depth, the gradient of the bed
void D_Field(float2 p, out float bed, out float dep, out float2 gb, out float3 vel)
{
    float dx = D_P.z; float2 t = p / dx - 0.5; int2 i0 = clamp((int2)floor(t), 0, SN - 2); float2 f = saturate(t - i0);
    uint a = D_Ix(i0.x, i0.y);
    float b00 = D_Bed[a], b10 = D_Bed[a + 1], b01 = D_Bed[a + SN], b11 = D_Bed[a + SN + 1];
    float d00 = D_Dd[a], d10 = D_Dd[a + 1], d01 = D_Dd[a + SN], d11 = D_Dd[a + SN + 1];
    bed = lerp(lerp(b00, b10, f.x), lerp(b01, b11, f.x), f.y); dep = lerp(lerp(d00, d10, f.x), lerp(d01, d11, f.x), f.y);
    gb = float2(lerp(b10 - b00, b11 - b01, f.y), lerp(b01 - b00, b11 - b10, f.x)) / dx;
    float3 v00 = D_Vel(i0.x, i0.y), v10 = D_Vel(i0.x + 1, i0.y), v01 = D_Vel(i0.x, i0.y + 1), v11 = D_Vel(i0.x + 1, i0.y + 1);
    vel = lerp(lerp(v00, v10, f.x), lerp(v01, v11, f.x), f.y);
}

// THE BRICKS (Hopeless Cosmos' GroundBricks, shared through its CcdGuard: the TRUE distance to the ground -- caves, overhangs, the edit
// log -- where the height field cannot say it). A window point -> the planet's own metres the way GpuSurfDrive.Build lays the window's
// columns (the tile's gnomonic plane onto the sphere at the sea level's radius); the cell's slot by an open-addressed hash; the read is
// GroundBricks.Read's trilinear with its Lipschitz correction (a lower bound), in floats (the CPU's is integer for multiplayer; a drawn
// particle needs no bit-identity).
float3 D_Planet(float3 x)
{
    float2 pl = D_W.xy + x.xy - D_E1.w;
    float3 d = normalize(D_U.xyz * D_U.w + D_E1.xyz * pl.x + D_E2.xyz * pl.y);
    return d * (D_E2.w + x.z);
}
int D_Slot(int3 c)
{
    uint cap = asuint(D_X.x); if (cap == 0) return -1;
    uint h = (((uint)c.x * 73856093u) ^ ((uint)c.y * 19349663u) ^ ((uint)c.z * 83492791u)) & (cap - 1);
    [loop] for (uint k = 0; k < 32; k++) { int4 e = D_BrickH[(h + k) & (cap - 1)]; if (e.w == 0) return -1; if (all(e.xyz == c)) return e.w > 0 ? e.w - 1 : -2; }   // -2: a brick wholly in the ground (Cosmos shares those as SOLID)
    return -1;
}
float D_Sample(int slot, int i) { uint u = D_BrickD[slot * " + BrickUints + @" + (i >> 1)]; int v = (int)((i & 1) ? (u >> 16) : (u & 0xFFFF)); return (v >= 32768 ? v - 65536 : v) * D_X.y; }
float D_BrickRead(int slot, float3 q)   // q in samples within the brick
{
    int3 i0 = clamp((int3)floor(q), 0, " + (BrickB - 2) + @"); float3 t = saturate(q - i0); int B = " + BrickB + @";
    int i = i0.x + B * (i0.y + B * i0.z);
    float c00 = lerp(D_Sample(slot, i), D_Sample(slot, i + 1), t.x), c10 = lerp(D_Sample(slot, i + B), D_Sample(slot, i + B + 1), t.x);
    float c01 = lerp(D_Sample(slot, i + B * B), D_Sample(slot, i + B * B + 1), t.x), c11 = lerp(D_Sample(slot, i + B * B + B), D_Sample(slot, i + B * B + B + 1), t.x);
    float v = lerp(lerp(c00, c10, t.y), lerp(c01, c11, t.y), t.z);
    float corr = 0;
    [unroll] for (int c = 0; c < 8; c++)
    {
        float3 w = float3((c & 1) ? t.x : 1 - t.x, (c & 2) ? t.y : 1 - t.y, (c & 4) ? t.z : 1 - t.z);
        float3 a = float3((c & 1) ? 1 - t.x : t.x, (c & 2) ? 1 - t.y : t.y, (c & 4) ? 1 - t.z : t.z);
        corr += w.x * w.y * w.z * length(a);
    }
    float m = abs(v) - corr * D_W.w; return m <= 0 ? 0 : sign(v) * m;   // GroundBricks.Read: the magnitude shrinks by sum w |p - c|
}
// the distance (> 0 air) and the ground's normal (the planet's axes) at a point in the planet's own metres; false: no brick there
bool D_BrickAtP(float3 p, out float d, out float3 nP)
{
    d = 0; nP = normalize(p);
    int3 c = (int3)floor(p / D_W.z); int slot = D_Slot(c);
    if (slot == -1) return false;
    if (slot == -2) { d = -D_W.z; return true; }                      // wholly in the ground: at least its span deep
    float3 q = (p - c * D_W.z) / D_W.w; d = D_BrickRead(slot, q);
    float e = 0.5;   // half a sample: the normal from central differences inside the brick
    float3 g = float3(D_BrickRead(slot, q + float3(e, 0, 0)) - D_BrickRead(slot, q - float3(e, 0, 0)), D_BrickRead(slot, q + float3(0, e, 0)) - D_BrickRead(slot, q - float3(0, e, 0)), D_BrickRead(slot, q + float3(0, 0, e)) - D_BrickRead(slot, q - float3(0, 0, e)));
    if (dot(g, g) >= 1e-12) nP = normalize(g);
    return true;
}
// the same at a window point, the normal in the window's axes
bool D_BrickAt(float3 x, out float d, out float3 nW)
{
    float3 p = D_Planet(x), g; nW = float3(0, 0, 1);
    if (!D_BrickAtP(p, d, g)) return false;
    float3 up = normalize(p);
    nW = normalize(float3(dot(g, D_E1.xyz), dot(g, D_E2.xyz), dot(g, up)));   // the planet's axes -> the window's (its plane's E1, E2 and the local up)
    return true;
}

// Cascade c of the Fourier sea at a plane offset from the camera (HW_FftFetch, the newer and the older field, then the blend).
void D_FftFetch(int c, float2 rel, float2 mod, float L, out float4 A, out float4 B)
{
    A = 0; B = 0;
    if (L < 1) return;
    const int N = 128;
    float2 u = (mod + rel) / L;
    u = (u - floor(u)) * N;
    int2 i0 = (int2)floor(u); float2 t = u - i0;
    if (i0.x >= N) i0.x -= N; if (i0.y >= N) i0.y -= N;
    if (i0.x < 0) i0.x += N; if (i0.y < 0) i0.y += N;
    int2 i1 = int2(i0.x + 1 == N ? 0 : i0.x + 1, i0.y + 1 == N ? 0 : i0.y + 1);
    float4 Ap[2], Bp[2];
    [unroll] for (int s = 0; s < 2; s++)
    {
        int ya = s * 2 * N, yb = ya + N, x0 = c * N + i0.x, x1 = c * N + i1.x;
        float4 a00 = D_Fft.Load(int3(x0, ya + i0.y, 0)), a10 = D_Fft.Load(int3(x1, ya + i0.y, 0));
        float4 a01 = D_Fft.Load(int3(x0, ya + i1.y, 0)), a11 = D_Fft.Load(int3(x1, ya + i1.y, 0));
        float4 b00 = D_Fft.Load(int3(x0, yb + i0.y, 0)), b10 = D_Fft.Load(int3(x1, yb + i0.y, 0));
        float4 b01 = D_Fft.Load(int3(x0, yb + i1.y, 0)), b11 = D_Fft.Load(int3(x1, yb + i1.y, 0));
        Ap[s] = (a00 * (1 - t.x) + a10 * t.x) * (1 - t.y) + (a01 * (1 - t.x) + a11 * t.x) * t.y;
        Bp[s] = (b00 * (1 - t.x) + b10 * t.x) * (1 - t.y) + (b01 * (1 - t.x) + b11 * t.x) * t.y;
    }
    A = Ap[0] + (Ap[1] - Ap[0]) * D_S2.x;
    B = Bp[0] + (Bp[1] - Bp[0]) * D_S2.x;
}
// Horizontal only. A foam streak lies along the wind (Langmuir windrows, Holthuijsen 2012), drifting at the
// surface current D_N already holds (about 3% of U10) plus a small orbital shear. The crest decides where it is born.
// Pointing each speck along its own chop made a starburst around the camera. Nothing goes upward.
float2 D_Carry(float4 A, float4 B)
{
    float2 wind = D_N.xy, chop = A.xy;
    float wl = length(wind), cl = length(chop);
    float2 dir = wl > 0.05 ? wind / wl : (cl > 0.05 ? chop / cl : float2(1, 0));
    float2 along = float2(-B.y, B.x);
    float al = length(along);
    if (al > 0.04) { along /= al; if (dot(along, dir) < 0) along = -along; dir = normalize(dir * 0.82 + along * 0.22); }
    float slip = lerp(0.25, 1.1, saturate(cl * 0.4));
    return dir * (wl + slip);
}
// The newer field only, one texel. The step runs this on every live streak; the bilinear fetch is for the birth.
void D_FftPoint(int c, float2 rel, float2 mod, float L, out float4 A, out float4 B)
{
    A = 0; B = 0;
    if (L < 1) return;
    const int N = 128;
    float2 u = (mod + rel) / L;
    u = (u - floor(u)) * N;
    int2 i0 = (int2)floor(u);
    i0.x = i0.x % N; if (i0.x < 0) i0.x += N;
    i0.y = i0.y % N; if (i0.y < 0) i0.y += N;
    int x = c * N + i0.x, ya = 2 * N;
    A = D_Fft.Load(int3(x, ya + i0.y, 0));
    B = D_Fft.Load(int3(x, ya + N + i0.y, 0));
}
void D_SeaPoint(float2 rel, out float h, out float2 carry)
{
    float4 A, B, A1, B1;
    D_FftPoint(0, rel, D_S0.xy, D_S0.z, A, B);
    D_FftPoint(1, rel, D_S1.xy, D_S1.z, A1, B1);
    A += A1; B += B1;
    h = A.z; carry = D_Carry(A, B);
}
// The contour of the swell: the slope's cross, so a streak lies along the curl instead of straight down the wind.
void D_SeaCurl(float2 rel, out float h, out float2 tangent)
{
    float4 A, B, A1, B1;
    D_FftPoint(0, rel, D_S0.xy, D_S0.z, A, B);
    D_FftPoint(1, rel, D_S1.xy, D_S1.z, A1, B1);
    B += B1;
    h = A.z + A1.z;
    tangent = float2(-B.y, B.x);
}
void D_SeaAt(float2 rel, out float h, out float2 carry)
{
    float4 A, B, A1, B1;
    D_FftFetch(0, rel, D_S0.xy, D_S0.z, A, B);
    D_FftFetch(1, rel, D_S1.xy, D_S1.z, A1, B1);
    A += A1; B += B1;
    h = A.z; carry = D_Carry(A, B);
}
// The height field cannot overturn, so the plunging jet is missing (Tang, Adcock & Mostert 2025, arXiv:2510.02486).
// Spray leaves only a crest pinched near a cusp, and it leaves down that crest's own face. A mild squeeze is every
// wave, and throwing those down the wind peppered the troughs with identical drops.
// The drawn sea is the open-sea Fourier height times the shore cap (FftSea.ShoreGamma): a crest stays under 0.6 of the
// depth, and it is gone at the waterline. The spawn was testing the open-sea crest and then sitting the drop on the
// calmed shallow, so spray popped up in flat water.
float D_Drawn(float dep)
{
    if (D_S2.w < 0.5 || dep < 0) return 1;
    if (dep <= 0.05) return 0;
    return min(1.0, 0.60 * dep / max(D_S2.y, 1e-3));
}
void D_SeaBreak(float2 rel, float sc, out float h, out float tip, out float2 face)
{
    float4 A, B, A1, B1;
    D_FftFetch(0, rel, D_S0.xy, D_S0.z, A, B);
    D_FftFetch(1, rel, D_S1.xy, D_S1.z, A1, B1);
    A += A1; B += B1;
    h = A.z * sc;
    face = B.xy * sc;
    float3 J = float3(1 + sc * B.z, sc * A.w, 1 + sc * B.w);
    float det = J.x * J.z - J.y * J.y;
    tip = saturate(1 - smoothstep(0.45, 0.75, det));
}
void D_CrestAt(float2 rel, float fade)
{
    // The shore buffers are not read in this kernel. One depth read beside these fetches makes d3dcompiler_47
    // recurse until the stack overflows (c00000fd), and the process dies with the last frame stuck on the desktop.
    // A calm shallow is rejected in the step, which already reads the depth.
    float sc = 1;
    float h, tip; float2 face; D_SeaBreak(rel, sc, h, tip, face);
    // D_S2.y is Hs. 0.32*Hs was the small sea. Half of Hs, with the wake's 0.18 slope, passed nothing:
    // a 6 m swell on a 150 m length is only about 0.13 steep. 0.40*Hs is the tall crest, and the face only has to be a real slope.
    if (tip < 0.80 || h < 0.40 * D_S2.y) return;
    int2 e = (int2)floor(rel / 8);
    // Adjacent cells on one crest were a bead string. One cell in four may throw a clump.
    if (((e.x + e.y * 3) & 3) != 1) return;
    uint seed = (uint)(e.x * 17 + e.y * 131) * 9781u + asuint(D_P.w) * 6271u;
    if (D_Rand(seed) > 0.10 * fade) return;
    // A random step inside the cell landed on the shoulder. The shore is steep across the whole face, so that
    // shoulder still qualified and the discs piled up inshore. Keep the pinch inside this 8 m cell.
    float2 at = rel;
    [loop] for (int s = 0; s < 4; s++)
    {
        float2 off = float2(s == 0 ? 3.0 : (s == 1 ? -3.0 : 0.0), s == 2 ? 3.0 : (s == 3 ? -3.0 : 0.0));
        float hs, tips; float2 faces; D_SeaBreak(at + off, sc, hs, tips, faces);
        if (tips > tip + 0.02 || (abs(tips - tip) <= 0.02 && hs > h))
        { tip = tips; h = hs; face = faces; rel = at + off; }
    }
    float fl = length(face);
    if (fl < 0.08 || tip < 0.70 || h < 0.34 * D_S2.y) return;
    float2 dir = face / fl;
    float2 side = float2(-dir.y, dir.x);
    float upv = lerp(1.2, 2.6, saturate(tip));
    float fwd = lerp(1.0, 2.2, saturate(tip));
    { float db; float3 nb; if (D_BrickAt(float3(D_S3.xy + rel, h + 0.45), db, nb) && db < 0) return; }
    // Four drops from one pinch, spread across the face. Tang 2025: a jet, then gravity, not a dotted rail.
    [unroll] for (int k = 0; k < 4; k++)
    {
        float along = (D_Rand(seed) - 0.5) * 1.8;
        float across = (D_Rand(seed) - 0.5) * 2.8;
        float spd = lerp(0.55, 1.35, D_Rand(seed));
        DPart p;
        p.x = float3(D_S3.xy + rel + dir * along + side * across, h + 0.30 + D_Rand(seed) * 0.50);
        p.v = float3((dir * fwd + side * (D_Rand(seed) - 0.5) * 1.6) * spd, upv * lerp(0.65, 1.25, D_Rand(seed)));
        p.life = lerp(0.35, 0.85, D_Rand(seed));
        // One pinch is one splash. Four rings on the same hit stacked into a scribble.
        p.meta = 1u | 16u | (k == 0 ? 64u : 0u);
        uint slot; D_St.InterlockedAdd(23 * 4, 1, slot); slot = slot % DMAX;
        D_Pool[slot] = p;
        D_St.InterlockedAdd(0, 1); D_St.InterlockedAdd(4 * 4, 1);
    }
}
void D_CrestE(int i, int j)
{
    return;   // 0.5.64 airborne crest spray is off. The drops over the water read as cheap splashes.
    if (D_S2.z < 0.5 || i < 0 || j < 0 || i >= 128 || j >= 128) return;
    float reach = max(D_S0.z, 64);
    float cell = 2 * reach / 128;
    float2 rel = (float2(i, j) - 63.5) * cell;
    float dist = length(rel);
    float fade = saturate((reach - dist) / (0.40 * reach));
    if (fade < 0.04) return;
    D_CrestAt(rel, fade);
}
// Detached spray. Gravity ends it (Tang 2025). It is not glued to the crest, which is what made the yard sticks twitch.
void D_SpraySurface(float2 xy, out float surface, out bool dry)
{
    surface = 0; dry = false;
    float2 rel = xy - D_S3.xy;
    float h; float2 carry; D_SeaPoint(rel, h, carry);
    surface = h;
    if (D_S2.w > 0.5)
    {
        int i = (int)floor(xy.x / D_P.z), j = (int)floor(xy.y / D_P.z);
        if (D_In(i, j))
        {
            float bed, dep; float2 gb; float3 vf; D_Field(xy, bed, dep, gb, vf);
            if (dep < 0.30) dry = true;
            // The tall-crest gate is 0.40*Hs. Under the shore cap the drawn crest is at most 0.30*depth, so shallower than that cannot hold one.
            else if (0.30 * dep < 0.40 * D_S2.y) dry = true;
            else surface = bed + dep;
        }
    }
}
void D_SprayE(uint id, DPart p)
{
    float dt = D_P.x, g = D_P.y;
    p.x.xy -= D_B.zw;
    if ((p.meta & 32u) != 0)
    {   // the drop has landed: a ring rides the surface and dies. It is the re-entry, not another toss.
        p.v.xy *= max(0, 1 - 3.0 * dt);
        p.v.z = 0;
        p.x.xy += dt * p.v.xy;
        p.life -= dt;
        if (p.life <= 0) { p.meta = 0; D_Pool[id] = p; D_St.InterlockedAdd(17 * 4, 1); return; }
        if (length(p.x.xy - D_S3.xy) > max(D_S0.z, 64) * 1.15) { p.meta = 0; D_Pool[id] = p; D_St.InterlockedAdd(18 * 4, 1); return; }
        float surface; bool dry; D_SpraySurface(p.x.xy, surface, dry);
        if (dry) { p.meta = 0; D_Pool[id] = p; D_St.InterlockedAdd(19 * 4, 1); return; }
        p.x.z = surface + 0.04;
        p.meta = 1u | 16u | 32u;
        D_Pool[id] = p;
        D_St.InterlockedAdd(4 * 4, 1);
        return;
    }
    p.v.z -= g * dt;
    p.v.xy *= max(0, 1 - 0.45 * dt);
    p.x += dt * p.v;
    p.life -= dt;
    if (p.life <= 0) { p.meta = 0; D_Pool[id] = p; D_St.InterlockedAdd(17 * 4, 1); return; }
    if (length(p.x.xy - D_S3.xy) > max(D_S0.z, 64) * 1.15) { p.meta = 0; D_Pool[id] = p; D_St.InterlockedAdd(18 * 4, 1); return; }
    float surface; bool dry; D_SpraySurface(p.x.xy, surface, dry);
    if (dry) { p.meta = 0; D_Pool[id] = p; D_St.InterlockedAdd(19 * 4, 1); return; }
    if (p.x.z < surface + 0.05)
    {   // the drop has fallen back into the water. A ring on the surface read as a stamp, so it just ends.
        p.meta = 0; D_Pool[id] = p; D_St.InterlockedAdd(17 * 4, 1); return;
    }
    p.meta = 1u | 16u | (p.meta & 64u);
    D_Pool[id] = p;
    D_St.InterlockedAdd(4 * 4, 1);
}

// the counters: cleared each frame but for the ring's cursor
void D_ClearE(uint i) { if (i < 32 && i != 23) D_St.Store(i * 4, 0); }

// [I12] 3.1: the potentials of each column, and its new particles (eq. 8), placed in the cylinder round its velocity (3.3)
void D_SpawnE(int i, int j)
{
    if (!D_In(i, j)) return;
    uint a = D_Ix(i, j);
    float dx = D_P.z, dt = D_P.x;
    if (D_X.w > 0.5 && D_Qf[a].x > 0.5) return;      // the river window (Hydro's columns): a column of Water's body (its own particles are there)
    if (D_Dd[a] <= 0.05) return;                    // the draw's wet bar (GpuSurf.Read: smoothstep(0, 0.05) of the depth): water not drawn makes nothing
    // The sea's white is HW_FaceLace, in the water pixel. These cards are the old carpet that covers the sea from altitude.
    if (D_X.w < 0.5) return;
    float3 xi = float3((i + 0.5) * dx, (j + 0.5) * dx, D_Eta(a)), vi = D_VelS(i, j), ni = D_NrmS(i, j);
    float h = 2 * dx, vdiff = 0, kap = 0;
    [loop] for (int oj = -2; oj <= 2; oj++) [loop] for (int oi = -2; oi <= 2; oi++)
    {
        if (oi == 0 && oj == 0) continue;
        int ii = i + oi, jj = j + oj; if (!D_In(ii, jj)) continue;
        uint b = D_Ix(ii, jj); if (D_Dd[b] <= 0.05) continue;
        float3 xj = float3((ii + 0.5) * dx, (jj + 0.5) * dx, D_Eta(b)), xij = xi - xj; float r = length(xij); if (r >= h || r <= 0) continue;
        float W = 1 - r / h;                                                              // eq. 3
        float3 vij = vi - D_VelS(ii, jj); float sv = length(vij);
        if (sv > 1e-6) vdiff += sv * (1 - dot(vij / sv, xij / r)) * W;                     // eq. 2
        float3 nj = D_NrmS(ii, jj);
        if (dot(-xij / r, ni) < 0) kap += (1 - dot(ni, nj)) * W;                           // eq. 4-6: only the neighbours under the tangent plane (convex)
    }
    vdiff *= D_K.x; kap *= D_K.x;
    float sp = length(vi); float dvn = (sp > 1e-6 && dot(vi / sp, ni) >= D_K.w) ? 1 : 0;      // eq. 7
    if (kap > 2) D_St.InterlockedAdd(26 * 4, 1); if (kap > 2 && dvn > 0) D_St.InterlockedAdd(27 * 4, 1);
    float Ita = D_Phi(vdiff, 5, 20), Iwc = D_Phi(kap * dvn, 2, 8), Ik = D_Phi(0.5 * D_X.z * sp * sp, 5, 50);
    float nd = Ik * (D_K.y * Ita + D_K.z * Iwc) * dt;                                  // eq. 8 (with the sprites a column: GpuDiffuse.DiffuseScale)
    uint seed = a * 9781u + asuint(D_P.w) * 6271u;
    int n = nd > 0 ? (int)floor(nd + D_Rand(seed)) : 0;
    float2 crestLay = float2(0, 0);
    // 0.5.62 the crest cards stay off. The white is the water pixel (HW_FaceLace). 0.5.131 is the card line, on the shortlist.
    if (n <= 0) return;
    D_St.InterlockedAdd(25 * 4, (uint)round(nd * 1000));
    if (n <= 0) return;
    D_St.InterlockedAdd(22 * 4, 1); D_St.InterlockedAdd(20 * 4, (uint)round(Ita * 1000)); D_St.InterlockedAdd(21 * 4, (uint)round(Iwc * 1000)); D_St.InterlockedAdd(24 * 4, (uint)round(Ik * 1000));
    uint src = Ita * D_K.y >= Iwc * D_K.z ? 1 : 2;
    D_St.InterlockedAdd((src == 1 ? 1 : 2) * 4, (uint)n); D_St.InterlockedAdd(0, (uint)n);
    // the cylinder (3.3): its axis the velocity, radius the column's (dx / 2), height |dt v|
    float3 ax = sp > 1e-6 ? vi / sp : float3(0, 0, 1), e1 = normalize(abs(ax.z) < 0.9 ? cross(ax, float3(0, 0, 1)) : cross(ax, float3(1, 0, 0))), e2 = cross(ax, e1);
    float rV = 0.5 * dx, life = lerp(" + LifeMin + @", " + LifeMax + @", saturate(0.5 * (Ita + Iwc)));    // the foam's lifetime: [SPH] 2..5 s, by the potentials (CHOSEN: their mean)
    for (int k = 0; k < n && k < 64; k++)
    {
        float spread = length(crestLay) > 0.5 ? 0.12 : rV;
        float r = spread * sqrt(D_Rand(seed)), th = 6.2831853 * D_Rand(seed);
        DPart p;
        p.x = xi + r * cos(th) * e1 + r * sin(th) * e2; p.x.z = xi.z + 0.30;   // air, just above the surface. Not up the column.
        if (length(crestLay) > 0.5) p.x.xy += crestLay * ((float)k - (n - 1) * 0.5) * 0.72;   // the chain stays centred, whatever its length
        p.v = float3(vi.xy, 0);
        p.life = life; p.meta = 2 | (src << 2) | ((uint)(D_Rand(seed) * 16.0) << 8);   // bits 8-11: this thread's own length, kept by the step
        { float db; float3 nb; if (D_BrickAt(p.x, db, nb) && db < 0) { D_St.InterlockedAdd(30 * 4, 1); continue; } }   // not born inside the ground (a rock the water does not know of)
        uint slot; D_St.InterlockedAdd(23 * 4, 1, slot); slot = slot % DMAX;
        if ((D_Pool[slot].meta & 3) != 0) D_St.InterlockedAdd(16 * 4, 1);       // the ring took a live particle: the overflow probe
        D_Pool[slot] = p;
    }
}

// [I12] 3.2 the class from where it is, 3.4 the motion of each class, and the ground
void D_StepE(uint id)
{
    if (id >= DMAX) return;
    DPart p = D_Pool[id]; uint cls = p.meta & 3; if (cls == 0) return;
    if ((p.meta & 16u) != 0) { D_SprayE(id, p); return; }
    // 02:10 the air layer lived in this pool and rode the flow. Crest spray is the bit-16 path above. It does not replace the riders.
    float dt = D_P.x, g = D_P.y, dx = D_P.z, L = SN * dx;
    p.x.xy -= D_B.zw;                                                              // the window moved: the particles stay where they are on the planet
    if (any(p.x.xy < dx) || any(p.x.xy > L - dx)) { p.meta = 0; D_Pool[id] = p; D_St.InterlockedAdd(18 * 4, 1); return; }
    if (cls == 1 || cls == 3) cls = 2;   // spray ballistics and bubble buoyancy are the upward ejection and the towers. This layer is air skimming the surface.
    float bed, dep; float2 gb; float3 vf; D_Field(p.x.xy, bed, dep, gb, vf);
    float eta = bed + dep, hc = D_C.z;
    float t = dep > 0.05 ? clamp((eta - p.x.z) / hc, -1, 1) : -1;                  // the kernel ball's place against the surface (dry: all air)
    float phi = (1 + t) * (1 + t) * (2 - t) / 4;                                    // its fraction under the surface
    uint nc = cls;
    if (cls == 1) nc = phi > 0.55 ? 2 : 1;                                          // spray stays in the air until it enters the water
    else if (cls == 3) nc = phi < 0.45 ? 2 : 3;                                     // a bubble becomes foam only as it reaches the surface
    else nc = 2;                                                                    // foam stays foam, on the surface. A crest does not throw it into the air.
    if (nc != cls) D_St.InterlockedAdd((6 + 3 * (cls - 1) + (nc - 1)) * 4, 1);
    cls = nc;
    // the water's velocity at the particle: horizontal the depth average, vertical linear from the bed to the surface's speed
    float3 vw = float3(vf.xy, dep > 0.05 ? vf.z * saturate((p.x.z - bed) / dep) : 0);
    if (cls == 1) { p.v += dt * (float3(0, 0, -g) - g * length(p.v) * p.v / (D_A.x * D_A.x)); p.x += dt * p.v; }   // spray: Euler-Cromer ([I12] eq. 9), gravity and the air's drag (F_ext: quadratic, to the drops' terminal speed)
    else if (cls == 2)
    {
        bool sea = D_X.w < 0.5;
        float2 carry = vw.xy;
        if (sea && D_S2.z > 0.5 && D_S3.z > 0.05)
        {
            // With the water. A 2–5 m/s run along the crest, plus the uphill shove, was the stamp racing over the sea.
            p.v = float3(carry, 0);
            p.x.xy += dt * carry; float bedF, depF; float2 gbF; float3 vfF; D_Field(p.x.xy, bedF, depF, gbF, vfF); if (depF <= 0.05) { p.meta = 0; D_Pool[id] = p; return; } p.x.z = bedF + depF + (sea ? 0.30 : 0); p.life -= dt;
        }
        else
        {
            p.x.xy += dt * carry; float bedF, depF; float2 gbF; float3 vfF; D_Field(p.x.xy, bedF, depF, gbF, vfF); if (depF <= 0.05) { p.meta = 0; D_Pool[id] = p; return; } p.x.z = bedF + depF + (sea ? 0.30 : 0); p.v = float3(carry, 0); p.life -= dt;
        }
    }
    else { p.v += -D_B.x * float3(0, 0, -g) * dt + D_B.y * (vw - p.v); p.x += dt * p.v; } // bubbles: buoyancy and drag ([I12] eq. 11)
    if (cls == 2 && p.life <= 0) { p.meta = 0; D_Pool[id] = p; D_St.InterlockedAdd(17 * 4, 1); return; }
    // the ground: the bed as a signed distance (see the head)
    float bed2, dep2; float2 gb2; float3 vf2; D_Field(p.x.xy, bed2, dep2, gb2, vf2);
    float sq = sqrt(1 + dot(gb2, gb2)), d = (p.x.z - bed2) / sq, rs = D_C.w; float3 nrm = float3(-gb2, 1) / sq;
    if (d < 3) { float db; float3 nb; if (D_BrickAt(p.x, db, nb)) { d = db; nrm = nb; D_St.InterlockedAdd(28 * 4, 1); } else D_St.InterlockedAdd(29 * 4, 1); }
    if (d <= -0.99 * D_W.z && asuint(D_X.x) != 0) { p.meta = 0; D_Pool[id] = p; D_St.InterlockedAdd(31 * 4, 1); return; }   // deep in solid ground (carried in by water that does not know the rock): gone   // the brick where one covers p, else the height field (GroundBricks.Distance's rule)
    if (d < -rs) D_St.InterlockedAdd(15 * 4, 1);                                                 // went through the ground in one step: the probe
    if (d < rs)
    {
        if (cls == 1 && dep2 <= 0.05) { p.meta = 0; D_Pool[id] = p; D_St.InterlockedAdd(19 * 4, 1); return; }   // a drop on dry ground: soaked in
        p.x += (rs - d) * nrm; float vn = dot(p.v, nrm); if (vn < 0) p.v -= vn * nrm;     // out along the normal, its speed into the ground gone (CHOSEN: no bounce)
        { float db; float3 nb; if (D_BrickAt(p.x, db, nb) && db < rs) p.x += (rs - db) * nb; }   // once more: the brick's read is a lower bound (Lipschitz), one push can fall short
    }
    uint depCm = cls == 3 ? min(16777215u, (uint)(max(0, bed2 + dep2 - p.x.z) * 100)) : ((p.meta >> 8) & 15u);   // foam keeps its length nibble; a bubble's depth (cm) uses the same bits
    p.meta = cls | (p.meta & 12u) | (depCm << 8);
    D_Pool[id] = p;
    D_St.InterlockedAdd((cls == 1 ? 3 : (cls == 2 ? 4 : 5)) * 4, 1);
}

// ---- THE WATERFALLS (Hopeless Hydro's lips, GpuFalls: the nappe's path in the planet's own metres; Waterfall.hlsl draws the sheet).
// [I12]'s potentials at the FOOT, where the jet meets the plunge pool: the jet's water and the pool's around it, within h_c of the impact.
// Trapped air: the jet runs at V = sqrt(V_b^2 + 2 g H) (the shader's: no loss in the fall) into still water; in [I12]'s lattice a jet
// particle's pool neighbours give V x sum W (1 - v.x) = V x D_A.z (GpuDiffuse.JetLattice). Crests: none ([I12] eq. 7: the sheet moves along
// its own surface, v.n ~ 0). Kinetic: 0.5 V^2. The particles in the impact zone (w + 2h)(B + 2h)(2h) / (2r)^3, B = q / V the sheet's
// thickness (continuity), w the sheet's width at the foot (Castillo eq. 12, the shader's). A new particle is the jet's (velocity V along the
// path) or the pool's round it, by their share of the zone; the pool's water is thrown out along the surface at the jet's speed (a jet
// striking water turns and spreads at its own speed: Watson 1964, J. Fluid Mech. 20). The pool: the lower body's level at the foot, its
// depth there (Hydro: FallsOf), within max(H, 2 m) of the foot (CHOSEN: the plunge pool's reach), its water carried downstream at q / depth.
struct DFall { float4 pts[9]; float4 side; float4 outw; float4 up; float4 prm; float4 rock; };
StructuredBuffer<DFall> D_Falls : register(t7);
struct DEmit { float4 at; float4 up; float4 cur; float4 rel; };   // at: planet m, w 1 body, 2 plane only (0 free); up.w the water's depth (m);
                                                                  // cur: the water's velocity, w the reach (m); rel: the body's velocity through the water, w half its waterline
StructuredBuffer<DEmit> D_Em : register(t8);
StructuredBuffer<DPart> D_Births : register(t9);

void D_FClearE(uint i) { if (i < 32 && i != 12) D_St.Store((32 + i) * 4, 0); }

void D_FSpawnE(uint lip, uint k)
{
    if (lip >= (uint)D_A.w) return;
    DFall F = D_Falls[lip];
    float H = F.prm.y, q = F.outw.w, Vb = F.up.w, g = D_P.y, dt = D_P.x, hc = D_C.z;
    if (H <= 0.05 || q <= 0) return;
    float V = sqrt(Vb * Vb + 2 * g * H);
    float3 foot = F.pts[8].xyz, dirF = normalize(F.pts[8].xyz - F.pts[7].xyz), up = normalize(foot), side = F.side.xyz;
    float hw = F.side.w + F.prm.z * (sqrt(H + F.prm.w) - sqrt(F.prm.w));
    float B = q / max(V, 0.1);
    float Ita = D_Phi(V * D_A.z, 5, 20), Ik = D_Phi(0.5 * D_X.z * V * V, 5, 50);
    float zone = (2 * hw + 2 * hc) * (B + 2 * hc) * (2 * hc), pj = (2 * hw * B) / ((2 * hw + 2 * hc) * (B + 2 * hc));
    float nd = Ik * Ita * D_A.y * zone * dt / 16;
    if (k == 0) { D_St.InterlockedAdd(45 * 4, (uint)round(V * 1000)); D_St.InterlockedAdd(33 * 4, 1); }
    if (nd <= 0) return;
    uint seed = (lip * 16 + k) * 7919u + asuint(D_P.w) * 104729u;
    int n = (int)floor(nd + D_Rand(seed));
    float3 e1 = normalize(cross(up, side)), e2 = normalize(cross(up, e1));
    for (int m = 0; m < n && m < 64; m++)
    {
        float u = ((k + D_Rand(seed)) / 16) * 2 - 1;
        float3 vf;
        if (D_Rand(seed) < pj) vf = V * dirF;
        else { float th = 6.2831853 * D_Rand(seed); vf = V * (cos(th) * e1 + sin(th) * e2); }   // the pool's water, thrown out along the surface (Watson 1964)
        float3 ax = normalize(vf), a1 = normalize(cross(ax, abs(dot(ax, up)) < 0.9 ? up : side)), a2 = cross(ax, a1);
        float r = hc * sqrt(D_Rand(seed)), th2 = 6.2831853 * D_Rand(seed), hh = D_Rand(seed) * length(dt * vf);
        DPart p;
        p.x = foot + side * (u * hw) + r * cos(th2) * a1 + r * sin(th2) * a2 + hh * ax;
        p.v = r * cos(th2) * a1 + r * sin(th2) * a2 + vf;
        p.life = lerp(" + LifeMin + @", " + LifeMax + @", Ita); p.meta = 2 | (1 << 2) | (lip << 4);
        { float db; float3 nb; if (D_BrickAtP(p.x, db, nb) && db < 0) { D_St.InterlockedAdd(48 * 4, 1); continue; } }
        D_St.InterlockedAdd(32 * 4, 1);
        uint slot; D_St.InterlockedAdd(44 * 4, 1, slot); slot = slot % " + MaxFallParticles + @";
        if ((D_Pool[slot].meta & 3) != 0) D_St.InterlockedAdd(39 * 4, 1);
        D_Pool[slot] = p;
    }
}

void D_FStepE(uint id)
{
    if (id >= " + MaxFallParticles + @") return;
    DPart p = D_Pool[id]; uint cls = p.meta & 3; if (cls == 0) return;
    uint lip = (p.meta >> 4) & 511;
    float dt = D_P.x, g = D_P.y, hc = D_C.z, H, dp; float3 foot, vw0;
    if (lip < 256)
    {   // a fall's
        if (lip >= (uint)D_A.w) { p.meta = 0; D_Pool[id] = p; D_St.InterlockedAdd(41 * 4, 1); return; }   // its lip is gone
        DFall F = D_Falls[lip]; H = max(F.prm.y, 2); dp = F.rock.z; foot = F.pts[8].xyz; vw0 = F.outw.xyz * (F.outw.w / max(dp, 1e-3));
    }
    else
    {   // 2026-11-11 a body's or a splash's (GpuDiffuseFx): the water's plane where it was born
        DEmit E = D_Em[lip - 256];
        if (E.at.w < 0.5) { p.meta = 0; D_Pool[id] = p; D_St.InterlockedAdd(41 * 4, 1); return; }
        H = E.cur.w; dp = E.up.w; foot = E.at.xyz; vw0 = E.cur.xyz;
    }
    float3 up = normalize(foot); float Rs = length(foot);
    float r = length(p.x); float3 rel = p.x - foot; float horiz = length(rel - up * dot(rel, up));
    if (horiz > 3 * H || abs(r - Rs) > 2 * H) { p.meta = 0; D_Pool[id] = p; D_St.InterlockedAdd(41 * 4, 1); return; }
    bool water = dp > 0.05 && horiz < H;
    float t = water ? clamp((Rs - r) / hc, -1, 1) : -1;
    float phi = (1 + t) * (1 + t) * (2 - t) / 4;
    uint nc = phi < D_C.x ? 1 : (phi > D_C.y ? 3 : 2);
    // Splash/thruster drops (src == 3, D_BirthE) live as ballistic airborne spray (cls == 1) and vanish upon water re-entry
    // (matching Splashes.Step and D_SprayE) instead of freezing as motionless vw=0 flat cls=2 foam rings across thruster craters.
    uint src = (p.meta >> 2) & 3u;
    if (src == 3u && nc != 1u) { p.meta = 0; D_Pool[id] = p; D_St.InterlockedAdd(40 * 4, 1); return; }
    if (nc != cls) D_St.InterlockedAdd(37 * 4, 1);
    cls = nc;
    float3 vw = water ? vw0 : 0;
    if (cls == 1) { p.v += dt * (-g * normalize(p.x) - g * length(p.v) * p.v / (D_A.x * D_A.x)); p.x += dt * p.v; }
    else if (cls == 2) { p.x += dt * vw; p.v = vw; p.life -= dt; }
    else { p.v += D_B.x * g * normalize(p.x) * dt + D_B.y * (vw - p.v); p.x += dt * p.v; }
    if (cls == 2 && p.life <= 0) { p.meta = 0; D_Pool[id] = p; D_St.InterlockedAdd(40 * 4, 1); return; }
    // the ground: the bricks where Cosmos has them, else the pool's bottom (or the rock at the foot's level where there is no pool)
    float d; float3 nrm; float rs = D_C.w;
    if (D_BrickAtP(p.x, d, nrm)) D_St.InterlockedAdd(43 * 4, 1);
    else { float bottom = water ? Rs - dp : Rs; d = length(p.x) - bottom; nrm = normalize(p.x); D_St.InterlockedAdd(46 * 4, 1); }
    if (d <= -0.99 * D_W.z && asuint(D_X.x) != 0) { p.meta = 0; D_Pool[id] = p; D_St.InterlockedAdd(47 * 4, 1); return; }
    if (d < -rs) D_St.InterlockedAdd(38 * 4, 1);
    if (d < rs)
    {
        if (cls == 1 && !water) { p.meta = 0; D_Pool[id] = p; D_St.InterlockedAdd(42 * 4, 1); return; }   // a drop on the rock: gone
        p.x += (rs - d) * nrm; float vn = dot(p.v, nrm); if (vn < 0) p.v -= vn * nrm;
    }
    uint depCm = cls == 3 ? min(524287u, (uint)(max(0, Rs - length(p.x)) * 100)) : 0;
    p.meta = cls | (p.meta & (12u | (511u << 4))) | (depCm << 13);   // 2026-11-11 the record in bits 4-12 (512: the falls' 256, GpuDiffuseFx's 256), the bubble's depth (cm) in 13-31
    D_Pool[id] = p;
    D_St.InterlockedAdd((cls == 1 ? 34 : (cls == 2 ? 35 : 36)) * 4, 1);
}

// ---- 2026-11-11 BODIES AND SPLASHES (GpuDiffuseFx; the Overlord: use the new particles): the same pool, the same step, records 256-511.
// A BODY moving through the water at U against it (a swimmer, a hull at the waterline): the falls' law turned on its side -- water meets
// water (here the body's skin) at U, so [I12]'s trapped air is U x the jet lattice's sum (GpuDiffuse.JetLattice; the body's front holds
// the water before it as the jet's head holds the pool), E_k 0.5 m U^2; the impact zone the waterline's width w by 2 h_c by 2 h_c. Its
// water, in the body's frame, comes at U and spreads over the bow at U (a jet on a plate: Watson 1964) across the motion, sideways and
// up (the bow's sheet; CHOSEN: evenly over that half circle); in the water's frame the body's U is added, then the water's own current. They are born foam and D_FStep classifies them by where they are: what lies on the
// water rides it and stays behind (the wake's froth), what flies is spray.
// A SPLASH (Hopeless Worlds' Splashes: the crown, the Worthington jet, the spume) is born by the game thread's law as drops (D_Birth): a
// queue of up to GpuDiffuseFx.MaxBirths a frame copied into the ring as they are; then the same step.

void D_BSpawnE(uint e, uint k)
{
    DEmit E = D_Em[e];
    if (E.at.w < 0.5 || E.at.w > 1.5) return;
    if (k == 0) D_St.InterlockedAdd(51 * 4, 1);
    float3 up = normalize(E.at.xyz), rel = E.rel.xyz - up * dot(E.rel.xyz, up); float U = length(rel);
    if (U < 1e-3) return;
    float g = D_P.y, dt = D_P.x, hc = D_C.z, hw = E.rel.w;
    float Ita = D_Phi(U * D_A.z, 5, 20), Ik = D_Phi(0.5 * D_X.z * U * U, 5, 50);
    float zone = (2 * hw + 2 * hc) * (2 * hc) * (2 * hc);
    float nd = Ik * Ita * D_A.y * zone * dt / 16;
    if (nd <= 0) return;
    float3 fw = rel / U, sd = cross(up, fw);
    uint seed = (e * 16 + k) * 7919u + asuint(D_P.w) * 104729u + 17u;
    int n = (int)floor(nd + D_Rand(seed));
    for (int m = 0; m < n && m < 64; m++)
    {
        float u = ((k + D_Rand(seed)) / 16) * 2 - 1, ph = D_Rand(seed) * 3.14159265;
        float3 out_ = fw + cos(ph) * sd + sin(ph) * up;   // in the body's frame the water comes at U and spreads over the bow at U (Watson), sideways and up; + the body's U
        DPart p;
        p.x = E.at.xyz + sd * (u * hw) + fw * (hc * D_Rand(seed)) + up * (hc * (D_Rand(seed) - 0.5));
        p.v = U * out_ + E.cur.xyz;
        p.life = lerp(" + LifeMin + @", " + LifeMax + @", Ita); p.meta = 2 | (2 << 2) | ((256 + e) << 4);
        { float db; float3 nb; if (D_BrickAtP(p.x, db, nb) && db < 0) { D_St.InterlockedAdd(48 * 4, 1); continue; } }
        D_St.InterlockedAdd(50 * 4, 1);
        uint slot; D_St.InterlockedAdd(44 * 4, 1, slot); slot = slot % " + MaxFallParticles + @";
        if ((D_Pool[slot].meta & 3) != 0) D_St.InterlockedAdd(39 * 4, 1);
        D_Pool[slot] = p;
    }
}
void D_BirthE(uint i)
{
    if (i >= (uint)D_B.z) return;                     // D_B.z: this frame's births (the falls' cb has no window to shift)
    DPart p = D_Births[i];
    { float db; float3 nb; if (D_BrickAtP(p.x, db, nb) && db < 0) { D_St.InterlockedAdd(48 * 4, 1); return; } }
    D_St.InterlockedAdd(49 * 4, 1);
    uint slot; D_St.InterlockedAdd(44 * 4, 1, slot); slot = slot % " + MaxFallParticles + @";
    if ((D_Pool[slot].meta & 3) != 0) D_St.InterlockedAdd(39 * 4, 1);
    D_Pool[slot] = p;
}

#if D_E == 0
[numthreads(32, 1, 1)] void __compute_shader(uint3 id : SV_DispatchThreadID) { D_ClearE(id.x); }
#elif D_E == 1
[numthreads(16, 16, 1)] void __compute_shader(uint3 id : SV_DispatchThreadID) { D_SpawnE((int)id.x, (int)id.y); }
#elif D_E == 2
[numthreads(64, 1, 1)] void __compute_shader(uint3 id : SV_DispatchThreadID) { D_StepE(id.x); }
#elif D_E == 3
[numthreads(32, 1, 1)] void __compute_shader(uint3 id : SV_DispatchThreadID) { D_FClearE(id.x); }
#elif D_E == 4
[numthreads(16, 1, 1)] void __compute_shader(uint3 gid : SV_GroupID, uint3 tid : SV_GroupThreadID) { D_FSpawnE(gid.x, tid.x); }
#elif D_E == 5
[numthreads(64, 1, 1)] void __compute_shader(uint3 id : SV_DispatchThreadID) { D_FStepE(id.x); }
#elif D_E == 6
[numthreads(16, 1, 1)] void __compute_shader(uint3 gid : SV_GroupID, uint3 tid : SV_GroupThreadID) { D_BSpawnE(gid.x, tid.x); }
#elif D_E == 7
[numthreads(64, 1, 1)] void __compute_shader(uint3 id : SV_DispatchThreadID) { D_BirthE(id.x); }
#elif D_E == 8
[numthreads(16, 16, 1)] void __compute_shader(uint3 id : SV_DispatchThreadID) { D_CrestE((int)id.x, (int)id.y); }
#endif
";
    }
}

namespace HopelessWater
{
    using System.Collections.Generic;
    using SharpDX.Direct3D11;
    using DxDevice = SharpDX.Direct3D11.Device;
    using DxBuffer = SharpDX.Direct3D11.Buffer;

    /// <summary>The diffuse particles in the game: their pool and kernels on the render thread's context, stepped right after the near-shore
    /// window (GpuSurfDrive.Step, the same buffers read as shader resources), drawn by GpuWater after the falls, their probes read back on
    /// the immediate context a few frames late (GpuTimer's frame callback, never waiting) and logged every 10 s.</summary>
    internal static class GpuDiffuseDrive
    {
        static ComputeShader[] _cs; static DxBuffer _pool, _st, _cb; static DxBuffer[] _stage = new DxBuffer[4]; static int[] _stageAge = { -1, -1, -1, -1 }; static int _stageNext;
        static UnorderedAccessView _poolUav, _stUav, _fpoolUav; internal static ShaderResourceView PoolSrv, FallPoolSrv; static DxBuffer _fpool, _fcb; internal static bool FallActive; internal static long FallSteps; static long _fallT = -1;
        internal static VertexShader Vs; internal static PixelShader Ps; static DxBuffer _drawCb; internal static DxBuffer DrawCb { get { return _drawCb; } }
        internal static bool Ready, Active; internal static string Fault, Note = "not run"; static bool _tried;
        static float _nScale, _perCol; static int _full; static uint _frame; static int _ci = int.MinValue, _cj; internal static float ShiftX, ShiftY;
        static readonly float[] _cbData = new float[16];
        // the probes, summed between logs
        static readonly long[] _sum = new long[GpuDiffuse.Stats]; static long _frames, _lastLog = Environment.TickCount; internal static readonly long[] Last = new long[GpuDiffuse.Stats];
        internal static long Steps, Drawn;
        internal static ComputeShader[] Kernels { get { return _cs; } }

        internal static void DropDeviceGpu()
        {
            Ready = Active = FallActive = _tried = false;
            _ci = int.MinValue; _frame = 0; _fallT = -1;
            GpuWater.DropAll(_cs); GpuWater.DropAll(_stage);
            for (int i = 0; i < _stageAge.Length; i++) _stageAge[i] = -1;
            GpuWater.Drop(ref Vs); GpuWater.Drop(ref Ps); GpuWater.Drop(ref _drawCb);
            GpuWater.Drop(ref PoolSrv); GpuWater.Drop(ref FallPoolSrv);
            GpuWater.Drop(ref _poolUav); GpuWater.Drop(ref _stUav); GpuWater.Drop(ref _fpoolUav);
            GpuWater.Drop(ref _pool); GpuWater.Drop(ref _st); GpuWater.Drop(ref _cb);
            GpuWater.Drop(ref _fpool); GpuWater.Drop(ref _fcb);
            GpuDiffuseRiver.DropDeviceGpu();
            GpuDiffuseBricks.DropDeviceGpu();
            GpuDiffuseFx.DropDeviceGpu();
        }

        internal static bool Ensure(DxDevice dev, byte[][] kernels, byte[] vs, byte[] ps)
        {
            if (Ready) return true; if (_tried) return false; _tried = true;
            try
            {
                if (!GpuDiffuse.On) { Note = "off"; return false; }
                if (kernels == null || kernels.Length != GpuDiffuse.Entries.Length || Array.Exists(kernels, k => k == null)) { Fault = "a kernel did not compile"; Log.Line("gpu water: diffuse particles OFF -- " + Fault); return false; }
                _cs = new ComputeShader[kernels.Length]; for (int e = 0; e < kernels.Length; e++) _cs[e] = new ComputeShader(dev, kernels[e]);
                _pool = new DxBuffer(dev, new BufferDescription { SizeInBytes = GpuDiffuse.MaxParticles * 32, Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource | BindFlags.UnorderedAccess, OptionFlags = ResourceOptionFlags.BufferStructured, StructureByteStride = 32 });
                _poolUav = new UnorderedAccessView(dev, _pool); PoolSrv = new ShaderResourceView(dev, _pool);
                _fpool = new DxBuffer(dev, new BufferDescription { SizeInBytes = GpuDiffuse.MaxFallParticles * 32, Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource | BindFlags.UnorderedAccess, OptionFlags = ResourceOptionFlags.BufferStructured, StructureByteStride = 32 });
                _fpoolUav = new UnorderedAccessView(dev, _fpool); FallPoolSrv = new ShaderResourceView(dev, _fpool);
                _fcb = new DxBuffer(dev, new BufferDescription { SizeInBytes = GpuDiffuse.CbFloats * 4, Usage = ResourceUsage.Dynamic, BindFlags = BindFlags.ConstantBuffer, CpuAccessFlags = CpuAccessFlags.Write });
                _st = new DxBuffer(dev, new BufferDescription { SizeInBytes = GpuDiffuse.Stats * 4, Usage = ResourceUsage.Default, BindFlags = BindFlags.UnorderedAccess, OptionFlags = ResourceOptionFlags.BufferAllowRawViews });
                _stUav = new UnorderedAccessView(dev, _st, new UnorderedAccessViewDescription { Format = SharpDX.DXGI.Format.R32_Typeless, Dimension = UnorderedAccessViewDimension.Buffer, Buffer = new UnorderedAccessViewDescription.BufferResource { FirstElement = 0, ElementCount = GpuDiffuse.Stats, Flags = UnorderedAccessViewBufferFlags.Raw } });
                for (int k = 0; k < _stage.Length; k++) _stage[k] = new DxBuffer(dev, new BufferDescription { SizeInBytes = GpuDiffuse.Stats * 4, Usage = ResourceUsage.Staging, CpuAccessFlags = CpuAccessFlags.Read });
                _cb = new DxBuffer(dev, new BufferDescription { SizeInBytes = GpuDiffuse.CbFloats * 4, Usage = ResourceUsage.Dynamic, BindFlags = BindFlags.ConstantBuffer, CpuAccessFlags = CpuAccessFlags.Write });
                GpuDiffuseBricks.Ensure(dev); GpuDiffuseRiver.Ensure(dev); GpuDiffuseFx.Ensure(dev);
                _drawCb = new DxBuffer(dev, new BufferDescription { SizeInBytes = 80, Usage = ResourceUsage.Dynamic, BindFlags = BindFlags.ConstantBuffer, CpuAccessFlags = CpuAccessFlags.Write });
                if (vs != null && ps != null) { Vs = new VertexShader(dev, vs); Ps = new PixelShader(dev, ps); }
                Log.Line("gpu water: " + GpuDiffuse.DiffuseScale(GpuSurfDrive.Dx, out _nScale, out _perCol, out _full));
                Log.Line("gpu water: diffuse particles ready -- 3 kernels, " + GpuDiffuse.MaxParticles + " slots (" + (GpuDiffuse.MaxParticles * 32 >> 20) + " MB), " + (Vs != null ? "drawn" : "NOT drawn (the draw shader did not compile)"));
                Ready = true; return true;
            }
            catch (Exception ex) { Fault = ex.Message; Log.Line("gpu water: diffuse particles OFF -- " + ex); return false; }
        }

        /// <summary>Render thread. The sea's air is born on the Fourier crests (D_Crest) when skim is on. The column spawn stays for a river, and for a sea whose Fourier field is off.</summary>
        internal static void Step(DeviceContext ctx, ShaderResourceView[] inputs, float dt, float g, GpuSurfDrive.Window w, GpuDiffuse.Skim skim, ShaderResourceView fft)
        {
            Active = false;
            if (!Ready || !GpuDiffuse.On || ctx == null || dt <= 0 || w == null) return;
            bool crest = skim.On > 0.5f && fft != null && _cs != null && _cs.Length > 8 && _cs[8] != null;
            if (!crest && inputs == null) return;
            int ci = w.Ci, cj = w.Cj;
            ShiftX = ShiftY = 0;
            if (_ci != int.MinValue && (ci != _ci || cj != _cj)) { ShiftX = (ci - _ci) * GpuSurfDrive.Dx; ShiftY = (cj - _cj) * GpuSurfDrive.Dx; }
            _ci = ci; _cj = cj;
            GpuDiffuseBricks.Tick(w, GpuDiffuseBricks.FeetCentre == w.Centre ? GpuDiffuseBricks.Feet : null, w.Centre);   // the bricks round the surf (and the falls' pools): asked on a worker
            GpuDiffuseBricks.Upload(ctx);                       // what came back: into the GPU's atlas and hash
            var bf = GpuDiffuseBricks.Frame(w);
            float wx = 0, wy = 0;
            var grid = w.Grid;
            if (grid != null)
            {
                double ang = WaveModel.WindFor(grid.Up, grid.R0);                 // the same angle the sea's waves travel, in the window's E1/E2
                float drift = (float)(0.55 * HopelessWorlds.SeaWind.At(grid.Up)); // 02:10 the skim crossed at about half the wind. Spray does not use this.
                wx = (float)(Math.Cos(ang) * drift); wy = (float)(Math.Sin(ang) * drift);
            }
            var placed = skim; placed.Field = inputs != null ? skim.Field : 0;
            var cb = GpuDiffuse.Cb(dt, g, GpuSurfDrive.Dx, _frame++, _nScale, _perCol, _full, ShiftX, ShiftY, bf, 0, false, wx, wy, placed);
            var c = ctx.ComputeShader;
            var b = ctx.MapSubresource(_cb, 0, MapMode.WriteDiscard, SharpDX.Direct3D11.MapFlags.None); SharpDX.Utilities.Write<float>(b.DataPointer, cb, 0, cb.Length); ctx.UnmapSubresource(_cb, 0);
            c.SetUnorderedAccessViews(0, new UnorderedAccessView[8]);                 // the window's buffers leave u0-u7 before they are read as t0-t4
            c.SetConstantBuffer(0, _cb); c.SetShaderResources(0, inputs ?? new ShaderResourceView[7]); c.SetShaderResource(5, GpuDiffuseBricks.DataSrv); c.SetShaderResource(6, GpuDiffuseBricks.HashSrv);
            if (crest) c.SetShaderResource(46, fft);
            c.SetUnorderedAccessView(0, _poolUav); c.SetUnorderedAccessView(1, _stUav);
            c.Set(_cs[0]); ctx.Dispatch(1, 1, 1);
            if (crest) { c.Set(_cs[8]); ctx.Dispatch(8, 8, 1); }
            if (!crest || inputs != null) { c.Set(_cs[1]); ctx.Dispatch(GpuSurf.N / 16, GpuSurf.N / 16, 1); }
            c.Set(_cs[2]); ctx.Dispatch(GpuDiffuse.MaxParticles / 64, 1, 1);
            c.SetUnorderedAccessView(0, null); c.SetUnorderedAccessView(1, null); c.SetShaderResources(0, new ShaderResourceView[7]); c.SetShaderResource(46, null);
            // the probes: copied for the immediate context to read a few frames on
            int s = _stageNext; _stageNext = (_stageNext + 1) % _stage.Length;
            if (_stageAge[s] < 0) { ctx.CopyResource(_st, _stage[s]); _stageAge[s] = 0; }
            Steps++; Active = true;
        }

        /// <summary>Render thread, right after the falls are drawn (their lips in fallSrv, t53's buffer): the falls' particles spawn at the
        /// feet and move in the planet's own metres. centre: the planet's centre (world).</summary>
        internal static void FallStep(DeviceContext ctx, ShaderResourceView fallSrv, GpuFall[] falls, int n, VRageMath.Vector3D centre, float g)
        {
            FallActive = false;
            if (!Ready || !GpuDiffuse.On || ctx == null || _cs.Length < 8) return;
            if (fallSrv == null) n = 0;
            int births = GpuDiffuseFx.Upload(ctx, centre);    // 2026-11-11 the bodies' and the splashes' records and this frame's drops (game thread -> here)
            if (n <= 0 && births < 0) return;                 // < 0: no record live and nothing born
            long now = System.Diagnostics.Stopwatch.GetTimestamp(); float dt = _fallT < 0 ? 1 / 60f : (float)Math.Min(1 / 30.0, (now - _fallT) / (double)System.Diagnostics.Stopwatch.Frequency); _fallT = now;
            var feet = new double[4 * n]; for (int i = 0; i < n; i++) { var f = falls[i]; feet[4 * i] = f.P8.X; feet[4 * i + 1] = f.P8.Y; feet[4 * i + 2] = f.P8.Z; feet[4 * i + 3] = f.Prm.Y; }
            GpuDiffuseBricks.Feet = feet; GpuDiffuseBricks.FeetCentre = centre;
            if (!Active) { GpuDiffuseBricks.Tick(null, feet, centre); GpuDiffuseBricks.Upload(ctx); }
            var bf = new GpuDiffuse.BrickFrame { Span = GpuDiffuseBricks.SpanNow, Step = GpuDiffuseBricks.StepNow, HashCap = GpuDiffuseBricks.Live > 0 ? GpuDiffuseBricks.HashCap : 0 };
            var cb = GpuDiffuse.Cb(dt, g, GpuSurfDrive.Dx, _frame++, _nScale, _perCol, _full, Math.Max(0, births), 0, bf, n);   // D_B.z: the births (D_Birth)
            var c = ctx.ComputeShader;
            var cs0 = c.Get(); var srv0 = c.GetShaderResources(0, 10); var uav0 = c.GetUnorderedAccessViews(0, 2); var cb0 = c.GetConstantBuffers(0, 1);
            try
            {
                var b = ctx.MapSubresource(_fcb, 0, MapMode.WriteDiscard, SharpDX.Direct3D11.MapFlags.None); SharpDX.Utilities.Write<float>(b.DataPointer, cb, 0, cb.Length); ctx.UnmapSubresource(_fcb, 0);
                c.SetConstantBuffer(0, _fcb); c.SetShaderResource(5, GpuDiffuseBricks.DataSrv); c.SetShaderResource(6, GpuDiffuseBricks.HashSrv); c.SetShaderResource(7, fallSrv);
                c.SetShaderResource(8, GpuDiffuseFx.EmSrv); c.SetShaderResource(9, GpuDiffuseFx.BirthSrv);
                c.SetUnorderedAccessView(0, _fpoolUav); c.SetUnorderedAccessView(1, _stUav);
                c.Set(_cs[3]); ctx.Dispatch(1, 1, 1);
                if (n > 0) { c.Set(_cs[4]); ctx.Dispatch(n, 1, 1); }
                if (GpuDiffuseFx.BodiesLive > 0) { c.Set(_cs[6]); ctx.Dispatch(GpuDiffuseFx.Slots, 1, 1); }
                if (births > 0) { c.Set(_cs[7]); ctx.Dispatch((births + 63) / 64, 1, 1); }
                c.Set(_cs[5]); ctx.Dispatch(GpuDiffuse.MaxFallParticles / 64, 1, 1);
                if (!Active) { int s = _stageNext; _stageNext = (_stageNext + 1) % _stage.Length; if (_stageAge[s] < 0) { ctx.CopyResource(_st, _stage[s]); _stageAge[s] = 0; } }
                FallSteps++; FallActive = true;
            }
            finally
            {
                c.Set(cs0); c.SetShaderResources(0, srv0); c.SetUnorderedAccessViews(0, uav0); c.SetConstantBuffers(0, cb0);
                foreach (var x in srv0) if (x != null) x.Dispose(); foreach (var x in uav0) if (x != null) x.Dispose(); foreach (var x in cb0) if (x != null) x.Dispose(); if (cs0 != null) cs0.Dispose();
            }
        }

        /// <summary>Immediate context, once a frame (GpuTimer's callback): the probes that are ready, never waiting; the log every 10 s.</summary>
        internal static void Readback(DeviceContext imm)
        {
            if (!Ready) return;
            for (int s = 0; s < _stage.Length; s++)
            {
                if (_stageAge[s] < 0) continue;
                if (++_stageAge[s] < 2) continue;
                SharpDX.DataBox box;
                try { box = imm.MapSubresource(_stage[s], 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.DoNotWait); } catch (SharpDX.SharpDXException) { if (_stageAge[s] > 8) _stageAge[s] = -1; continue; }
                if (box.DataPointer == IntPtr.Zero) { if (_stageAge[s] > 8) _stageAge[s] = -1; continue; }
                unsafe { uint* u = (uint*)box.DataPointer; for (int k = 0; k < GpuDiffuse.Stats; k++) { Last[k] = u[k]; _sum[k] += u[k]; } }
                imm.UnmapSubresource(_stage[s], 0); _stageAge[s] = -1; _frames++;
            }
            GpuDiffuseRiver.Readback(imm);
            long now = Environment.TickCount;
            if (now - _lastLog >= 10000 && (_frames > 0 || GpuDiffuseRiver.Steps > 0)) { Log.Line("gpu water: " + Describe() + "; " + GpuDiffuseRiver.Describe(true)); Array.Clear(_sum, 0, _sum.Length); _frames = 0; _lastLog = now; }
        }

        internal static string Describe()
        {
            if (!Ready) return "diffuse particles: " + (Fault != null ? "OFF -- " + Fault : Note);
            var n = GpuDiffuse.ClassName; var tr = new System.Text.StringBuilder();
            for (int a = 0; a < 3; a++) for (int c = 0; c < 3; c++) if (a != c) tr.Append(n[a + 1] + "->" + n[c + 1] + " " + _sum[GpuDiffuse.ST_Trans + 3 * a + c] + ", ");
            long cols = Math.Max(1, _sum[GpuDiffuse.ST_Cols]);
            return "diffuse particles (" + _frames + " frames read): spawned " + _sum[0] + " (trapped air " + _sum[GpuDiffuse.ST_FromTa] + ", crests " + _sum[GpuDiffuse.ST_FromWc] + ") from " + _sum[GpuDiffuse.ST_Cols] + " column-frames, mean I_ta "
                 + (_sum[GpuDiffuse.ST_TaMilli] / 1000.0 / cols).ToString("0.00") + " I_wc " + (_sum[GpuDiffuse.ST_WcMilli] / 1000.0 / cols).ToString("0.00") + " I_k " + (_sum[GpuDiffuse.ST_KMilli] / 1000.0 / cols).ToString("0.00")
                 + "; alive now spray " + Last[GpuDiffuse.ST_Spray] + ", foam " + Last[GpuDiffuse.ST_Foam] + ", bubbles " + Last[GpuDiffuse.ST_Bubble] + "; class changes " + tr + "through the ground " + _sum[GpuDiffuse.ST_Through]
                 + ", pool overflow " + _sum[GpuDiffuse.ST_Overflow] + "; ground reads from the bricks " + _sum[GpuDiffuse.ST_BrickReads] + ", from the height field " + _sum[GpuDiffuse.ST_FieldReads] + ", not born in the ground " + _sum[GpuDiffuse.ST_NotBorn] + ", removed deep in solid ground " + _sum[GpuDiffuse.ST_DiedSolid] + " (" + GpuDiffuseBricks.Describe() + ")" + "; died: foam life " + _sum[GpuDiffuse.ST_DiedLife] + ", left the window " + _sum[GpuDiffuse.ST_DiedOut] + ", on dry ground " + _sum[GpuDiffuse.ST_DiedDry]
                 + "; FALLS: spawned " + _sum[32] + " at " + _sum[33] + " lip-frames (mean impact speed " + (_sum[33] > 0 ? _sum[45] / 1000.0 / _sum[33] : 0).ToString("0.0") + " m/s), alive spray " + Last[34] + ", foam " + Last[35] + ", bubbles " + Last[36]
                 + ", class changes " + _sum[37] + ", through the ground " + _sum[38] + ", overflow " + _sum[39] + ", died: foam life " + _sum[40] + ", far or lip gone " + _sum[41] + ", drops on rock " + _sum[42] + ", deep in solid ground " + _sum[47] + ", not born in the ground " + _sum[48]
                 + "; ground reads bricks " + _sum[43] + " / pool or rock plane " + _sum[46] + "; fall steps " + FallSteps
                 + "; BODIES AND SPLASHES (" + GpuDiffuseFx.Describe() + "): body-frames on the GPU " + _sum[51] + ", spawned by bodies " + _sum[50] + ", splash drops born " + _sum[49]
                 + "; steps " + Steps + ", draws " + Drawn + "; GPU: " + GpuTimer.PartMs("diffuse step") + " / " + GpuTimer.PartMs("diffuse draw") + " ms (step / draw, mean)";
        }
    }

    /// <summary>The ground's SDF bricks for the particles: Hopeless Cosmos' GroundBricks (CcdGuard.ShareBricks, AppDomain "HopelessCosmos.Bricks/1"),
    /// asked for over the surf band of the window (its columns with the bed from BandLow to BandHigh m: where the particles meet the ground)
    /// nearest the window's middle first, on a worker every Every seconds; each brick that came back new or changed gets a slot in the GPU's
    /// atlas (the least recently seen one when it is full) and the hash is made again. No Cosmos (another planet, or Waters alone): no
    /// bricks, the bed's height field alone -- on a heightmap planet that IS its ground.</summary>
    internal static class GpuDiffuseBricks
    {
        internal const int MaxBricks = 8192, HashCap = 65536, AskPerCall = 256, MaxSolid = 24576;   // 8 MB of samples; the hash (1 MB) half full at most
        internal const double BandLow = -6, BandHigh = 3, Every = 0.5;              // CHOSEN: the swash and the surf zone's bed
        internal const string Key = "HopelessCosmos.Bricks/1";
        const int UpBatch = 512;
        static DxBuffer _data, _hash, _upBuf; internal static ShaderResourceView DataSrv, HashSrv;
        static readonly KeyValuePair<int, uint[]>[] _batch = new KeyValuePair<int, uint[]>[UpBatch];
        sealed class Slot { public int Index, Version; public long Seen; }
        static readonly Dictionary<long, Slot> _slots = new Dictionary<long, Slot>(); static readonly HashSet<long> _solid = new HashSet<long>(); static readonly Stack<int> _free = new Stack<int>();
        static readonly System.Collections.Concurrent.ConcurrentQueue<KeyValuePair<int, uint[]>> _up = new System.Collections.Concurrent.ConcurrentQueue<KeyValuePair<int, uint[]>>();
        static volatile int[] _hashNew; static System.Threading.Tasks.Task _job; static long _lastJob, _call;
        static float _span = 1.75f, _step = 0.25f; static int _live; internal static float SpanNow { get { return _span; } } internal static float StepNow { get { return _step; } } internal static int Live { get { return _live; } }
        internal static long Received, Uploaded, Evicted, Asked, Calls; internal static string Note = "no bricks yet";

        internal static void DropDeviceGpu()
        {
            GpuWater.Drop(ref DataSrv); GpuWater.Drop(ref HashSrv);
            GpuWater.Drop(ref _data); GpuWater.Drop(ref _hash); GpuWater.Drop(ref _upBuf);
            lock (_slots)
            {
                _slots.Clear(); _solid.Clear(); _free.Clear();
                _live = 0; _hashNew = null;
                while (_up.TryDequeue(out _)) { }
            }
        }

        internal static void Ensure(DxDevice dev)
        {
            _data = new DxBuffer(dev, new BufferDescription { SizeInBytes = MaxBricks * GpuDiffuse.BrickUints * 4, Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource, OptionFlags = ResourceOptionFlags.BufferStructured, StructureByteStride = 4 });
            _hash = new DxBuffer(dev, new BufferDescription { SizeInBytes = HashCap * 16, Usage = ResourceUsage.Dynamic, BindFlags = BindFlags.ShaderResource, CpuAccessFlags = CpuAccessFlags.Write, OptionFlags = ResourceOptionFlags.BufferStructured, StructureByteStride = 16 });
            _upBuf = new DxBuffer(dev, new BufferDescription { SizeInBytes = UpBatch * GpuDiffuse.BrickUints * 4, Usage = ResourceUsage.Dynamic, BindFlags = BindFlags.ShaderResource, CpuAccessFlags = CpuAccessFlags.Write, OptionFlags = ResourceOptionFlags.BufferStructured, StructureByteStride = 4 });
            DataSrv = new ShaderResourceView(dev, _data); HashSrv = new ShaderResourceView(dev, _hash);
            lock (_slots)
                for (int i = MaxBricks - 1; i >= 0; i--) _free.Push(i);
        }

        static long K(int x, int y, int z) { return ((long)(x & 0x1FFFFF)) | ((long)(y & 0x1FFFFF) << 21) | ((long)(z & 0x1FFFFF) << 42); }

        /// <summary>The window's frame for the kernel (no bricks yet: HashCap 0).</summary>
        internal static GpuDiffuse.BrickFrame Frame(GpuSurfDrive.Window w)
        {
            var g = w.Grid; var f = new GpuDiffuse.BrickFrame { CornerX = w.Ci * GpuSurfDrive.Dx, CornerY = w.Cj * GpuSurfDrive.Dx, Level = (float)w.Level, Span = _span, Step = _step, HashCap = _live > 0 ? HashCap : 0 };
            if (g != null) { f.Up = (VRageMath.Vector3)g.Up; f.E1 = (VRageMath.Vector3)g.E1; f.E2 = (VRageMath.Vector3)g.E2; f.R0 = (float)g.R0; f.Half = (float)(g.N * g.Cell * 0.5); }
            else f.HashCap = 0;
            return f;
        }

        /// <summary>Render thread: start the next ask when the last is done and Every seconds have passed.</summary>
        /// <summary>Render thread: start the next ask when the last is done and Every seconds have passed: the window's surf band (w, may
        /// be null) and the falls' feet (planet's metres, with their drop: boxes of the plunge pool's reach) on the planet at centre.</summary>
        internal static void Tick(GpuSurfDrive.Window w) { Tick(w, null, w != null ? w.Centre : VRageMath.Vector3D.Zero); }
        internal static volatile object[] River;   // the last window of Hydro's columns (GpuDiffuseRiver)
        internal static double[] Feet;   // the falls' feet: x, y, z (the planet's metres), H -- set by FallStep
        internal static VRageMath.Vector3D FeetCentre;
        internal static void Tick(GpuSurfDrive.Window w, double[] feet, VRageMath.Vector3D centre)
        {
            if ((w == null || w.Grid == null) && (feet == null || feet.Length == 0) && River == null) return;
            if (_job != null && !_job.IsCompleted) return;
            long now = Environment.TickCount; if (now - _lastJob < Every * 1000) return; _lastJob = now;
            Func<double[], object[]> share; try { share = AppDomain.CurrentDomain.GetData(Key) as Func<double[], object[]>; } catch (Exception) { share = null; }
            if (share == null) { Note = "no bricks (not a Hopeless Cosmos planet, or Cosmos not loaded): the bed's height field"; return; }
            var ww = w != null && w.Grid != null ? w : null; var ff = feet; var cc = centre;
            if (ww == null && ff == null && River == null) return;
            _job = System.Threading.Tasks.Task.Run(() => { try { Ask(ww, ff, ww != null ? ww.Centre : cc, share); } catch (Exception ex) { Note = "the ask failed: " + ex.Message; } });
        }

        /// <summary>Boxes (world) over a window of Hydro's columns (GpuDiffuseRiver's snapshot): its 8 x 8 tiles with fast water (the rapids,
        /// over the air-entrainment onset), the bed to the surface + 1 m; with their distance from the window's middle (tiles). The Lab uses it too.</summary>
        internal static List<KeyValuePair<double, double[]>> RiverBoxes(object[] rv, VRageMath.Vector3D centre)
        {
            var tiles = new List<KeyValuePair<double, double[]>>(); int T = 8;
            var rb = (float[])rv[0]; var rd = (float[])rv[1]; var ruv = (float[])rv[2]; var f = (double[])rv[5]; int rn = GpuDiffuseRiver.N; double dxr = f[14];
            var up = new VRageMath.Vector3D(f[3], f[4], f[5]); var e1 = new VRageMath.Vector3D(f[6], f[7], f[8]); var e2 = new VRageMath.Vector3D(f[9], f[10], f[11]); double R0 = f[12], h = f[13] * dxr * 0.5;
            for (int tj = 0; tj < rn / T; tj++) for (int ti = 0; ti < rn / T; ti++)
            {
                double lo = 1e9, hi = -1e9;
                for (int j = tj * T; j < tj * T + T; j++) for (int i = ti * T; i < ti * T + T; i++) { int c = i + rn * j; if (rd[c] > 0.05 && Math.Abs(ruv[2 * c]) + Math.Abs(ruv[2 * c + 1]) > GpuDiffuse.OnsetV) { lo = Math.Min(lo, rb[c]); hi = Math.Max(hi, rb[c] + rd[c]); } }
                if (lo > hi) continue;
                var box = VRageMath.BoundingBoxD.CreateInvalid();
                foreach (double x in new[] { (f[15] + ti * T) * dxr - h, (f[15] + ti * T + T) * dxr - h }) foreach (double y in new[] { (f[16] + tj * T) * dxr - h, (f[16] + tj * T + T) * dxr - h }) foreach (double z in new[] { lo - 1, hi + 1 })
                    box.Include(centre + VRageMath.Vector3D.Normalize(up * R0 + e1 * x + e2 * y) * (R0 + z));
                tiles.Add(new KeyValuePair<double, double[]>(0.5 * (Math.Abs(ti + 0.5 - rn / T / 2.0) + Math.Abs(tj + 0.5 - rn / T / 2.0)), new[] { box.Min.X, box.Min.Y, box.Min.Z, box.Max.X, box.Max.Y, box.Max.Z }));
            }
            return tiles;
        }

        static VRageMath.Vector3D PlanetAt(GpuSurfDrive.Window w, double x, double y, double z)
        {
            var g = w.Grid; double h = g.N * g.Cell * 0.5, a = w.Ci * GpuSurfDrive.Dx + x - h, b = w.Cj * GpuSurfDrive.Dx + y - h;
            var d = VRageMath.Vector3D.Normalize(g.Up * g.R0 + g.E1 * a + g.E2 * b); return d * (w.Level + z);
        }

        // worker: the surf band's tiles (8 x 8 columns), nearest the middle first, as world boxes; what came back into slots
        static void Ask(GpuSurfDrive.Window w, double[] feet, VRageMath.Vector3D centre, Func<double[], object[]> share)
        {
            int n = GpuSurf.N, T = 8; var tiles = new List<KeyValuePair<double, double[]>>();
            if (feet != null)   // the falls first (a plunge pool is small and busy): a box of the pool's reach (max(H, 2 m)) round each foot
                for (int i = 0; i + 3 < feet.Length; i += 4)
                {
                    double R = Math.Max(2, feet[i + 3]); var f = centre + new VRageMath.Vector3D(feet[i], feet[i + 1], feet[i + 2]);
                    tiles.Add(new KeyValuePair<double, double[]>(-1, new[] { f.X - R, f.Y - R, f.Z - R, f.X + R, f.Y + R, f.Z + R }));
                }
            var rv = River;
            if (rv != null && centre == new VRageMath.Vector3D(((double[])rv[5])[0], ((double[])rv[5])[1], ((double[])rv[5])[2])) tiles.AddRange(RiverBoxes(rv, centre));
            if (w != null) for (int tj = 0; tj < n / T; tj++) for (int ti = 0; ti < n / T; ti++)
            {
                double lo = 1e9, hi = -1e9;
                for (int j = tj * T; j < tj * T + T; j++) for (int i = ti * T; i < ti * T + T; i++) { double b = w.Bed[i + n * j]; if (b >= BandLow && b <= BandHigh) { lo = Math.Min(lo, b); hi = Math.Max(hi, b); } }
                if (lo > hi) continue;
                var box = VRageMath.BoundingBoxD.CreateInvalid();
                foreach (double x in new[] { ti * T * (double)GpuSurfDrive.Dx, (ti + 1) * T * (double)GpuSurfDrive.Dx }) foreach (double y in new[] { tj * T * (double)GpuSurfDrive.Dx, (tj + 1) * T * (double)GpuSurfDrive.Dx }) foreach (double z in new[] { lo - 1, hi + 1 }) box.Include(w.Centre + PlanetAt(w, x, y, z));
                double dm = Math.Abs(ti + 0.5 - n / T / 2.0) + Math.Abs(tj + 0.5 - n / T / 2.0);
                tiles.Add(new KeyValuePair<double, double[]>(dm, new[] { box.Min.X, box.Min.Y, box.Min.Z, box.Max.X, box.Max.Y, box.Max.Z }));
            }
            tiles.Sort((p, q) => p.Key.CompareTo(q.Key));
            var a = new List<double> { centre.X, centre.Y, centre.Z, AskPerCall }; foreach (var t in tiles) a.AddRange(t.Value);
            var r = share(a.ToArray()); Calls++;
            if (r == null) { Note = "this planet is not one of Cosmos'"; return; }
            var cells = (int[])r[0]; var data = (short[][])r[1]; var ver = (int[])r[2]; var dims = (double[])r[3];
            _span = (float)dims[0]; _step = (float)dims[1];
            if ((int)dims[2] != GpuDiffuse.BrickB) { Note = "Cosmos' bricks are " + dims[2] + "^3, the kernel reads " + GpuDiffuse.BrickB + "^3: not used"; return; }
            long call = ++_call; bool changed = false;
            lock (_slots)
                for (int k = 0; k < data.Length; k++)
                {
                    long key = K(cells[3 * k], cells[3 * k + 1], cells[3 * k + 2]); Slot sl;
                    if (data[k] == null) { if (_solid.Count < MaxSolid && _solid.Add(key)) changed = true; continue; }   // wholly in the ground: a hash entry, no slot
                    if (_slots.TryGetValue(key, out sl)) { sl.Seen = call; if (sl.Version == ver[k]) continue; }
                    else
                    {
                        if (_free.Count == 0)
                        {   // the least recently seen brick gives up its slot
                            long old = 0; Slot os = null; foreach (var kv in _slots) if (os == null || kv.Value.Seen < os.Seen) { os = kv.Value; old = kv.Key; }
                            if (os == null || os.Seen == call) continue; _slots.Remove(old); _free.Push(os.Index); Evicted++;
                        }
                        sl = new Slot { Index = _free.Pop(), Seen = call }; _slots[key] = sl;
                    }
                    sl.Version = ver[k]; var u = new uint[GpuDiffuse.BrickUints]; var d = data[k];
                    for (int i = 0; i < u.Length; i++) u[i] = (uint)(ushort)d[2 * i] | ((uint)(ushort)d[2 * i + 1] << 16);
                    _up.Enqueue(new KeyValuePair<int, uint[]>(sl.Index, u)); Received++; changed = true;
                }
            if (changed || _hashNew == null)
            {
                var h = new int[HashCap * 4];
                lock (_slots)
                    foreach (var kv in _slots)
                    {
                        int x = (int)((kv.Key << 43) >> 43), y = (int)((kv.Key << 22) >> 43), z = (int)(kv.Key >> 42 << 43 >> 43);
                        uint s = GpuDiffuse.Hash3(x, y, z, HashCap);
                        for (int k = 0; k < 32; k++) { int e = (int)((s + k) & (HashCap - 1)); if (h[4 * e + 3] == 0) { h[4 * e] = x; h[4 * e + 1] = y; h[4 * e + 2] = z; h[4 * e + 3] = kv.Value.Index + 1; break; } }
                    }
                lock (_slots)
                    foreach (var key in _solid)
                    {
                        int x = (int)((key << 43) >> 43), y = (int)((key << 22) >> 43), z = (int)(key >> 42 << 43 >> 43);
                        uint s = GpuDiffuse.Hash3(x, y, z, HashCap);
                        for (int k = 0; k < 32; k++) { int e = (int)((s + k) & (HashCap - 1)); if (h[4 * e + 3] == 0) { h[4 * e] = x; h[4 * e + 1] = y; h[4 * e + 2] = z; h[4 * e + 3] = -1; break; } }
                    }
                _hashNew = h;
            }
            Asked += AskPerCall; Note = _slots.Count + " bricks on the GPU, " + _solid.Count + " solid (" + tiles.Count + " boxes asked (surf tiles and plunge pools), " + data.Length + " came back this time)";
        }

        /// <summary>Bricks laid as this class lays them for the GPU (slots in order, the same hash; solid ones: data null), as the harness's
        /// bricks.bin: int count of slots, int4 x HashCap, uint x BrickUints a slot. The Lab writes Cosmos' real bricks with it.</summary>
        internal static byte[] Pack(int[] cells, short[][] data)
        {
            var h = new int[HashCap * 4]; var slots = new List<uint[]>(); int solid = 0;
            for (int k = 0; k < data.Length; k++)
            {
                int x = cells[3 * k], y = cells[3 * k + 1], z = cells[3 * k + 2], w;
                if (data[k] == null) { if (solid >= MaxSolid) continue; solid++; w = -1; }
                else
                {
                    if (slots.Count >= MaxBricks) continue;
                    var u = new uint[GpuDiffuse.BrickUints]; var d = data[k]; for (int i = 0; i < u.Length; i++) u[i] = (uint)(ushort)d[2 * i] | ((uint)(ushort)d[2 * i + 1] << 16);
                    slots.Add(u); w = slots.Count;
                }
                uint s = GpuDiffuse.Hash3(x, y, z, HashCap);
                for (int q = 0; q < 32; q++) { int e = (int)((s + q) & (HashCap - 1)); if (h[4 * e + 3] == 0) { h[4 * e] = x; h[4 * e + 1] = y; h[4 * e + 2] = z; h[4 * e + 3] = w; break; } }
            }
            var ms = new System.IO.MemoryStream(); var bw = new System.IO.BinaryWriter(ms);
            bw.Write(slots.Count); foreach (var v in h) bw.Write(v); foreach (var u in slots) foreach (var v in u) bw.Write(v); bw.Flush();
            return ms.ToArray();
        }

        /// <summary>Render thread: the bricks that came back, into the atlas; the new hash.</summary>
        internal static void Upload(DeviceContext ctx)
        {
            if (_data == null) return;
            KeyValuePair<int, uint[]> u; int n = 0;
            while (n < UpBatch && _up.TryDequeue(out u)) _batch[n++] = u;
            if (n > 0)
            {
                int bytes = GpuDiffuse.BrickUints * 4;
                var box = ctx.MapSubresource(_upBuf, 0, MapMode.WriteDiscard, SharpDX.Direct3D11.MapFlags.None);
                IntPtr dst = box.DataPointer;
                for (int i = 0; i < n; i++)
                {
                    var vals = _batch[i].Value;
                    SharpDX.Utilities.Write<uint>(dst, vals, 0, vals.Length);
                    dst = IntPtr.Add(dst, bytes);
                }
                ctx.UnmapSubresource(_upBuf, 0);
                for (int i = 0; i < n; i++)
                {
                    ctx.CopySubresourceRegion(_upBuf, 0, new ResourceRegion(i * bytes, 0, 0, (i + 1) * bytes, 1, 1), _data, 0, _batch[i].Key * bytes, 0, 0);
                    _batch[i] = default(KeyValuePair<int, uint[]>);
                }
                Uploaded += n;
            }
            var h = _hashNew;
            if (h != null)
            {
                _hashNew = null;
                var hb = ctx.MapSubresource(_hash, 0, MapMode.WriteDiscard, SharpDX.Direct3D11.MapFlags.None);
                SharpDX.Utilities.Write<int>(hb.DataPointer, h, 0, h.Length);
                ctx.UnmapSubresource(_hash, 0);
                lock (_slots) _live = _slots.Count + _solid.Count;
            }
        }

        internal static string Describe() { return Note + "; received " + Received + ", uploaded " + Uploaded + ", evicted " + Evicted + ", asks " + Calls; }
    }

    /// <summary>2026-11-11 THE RAPIDS AND THE RIVER MOUTHS: the same kernels (D_Clear, D_Spawn, D_Step) on a window of Hydro's own columns
    /// round the camera ("HopelessHydro.Columns/1": its solver's bed, depth, face velocities, surface speed and breaking -- the model the
    /// near-shore window is a port of), fetched on a worker 20 times a second and uploaded on the render thread; its own pool and probes.
    /// Water's body inside the window (the sea at a river's mouth) is still water there that spawns nothing (Water's own particles are there):
    /// a river's jet into it makes the velocity differences of the trapped-air potential at the mouth. Hydro's columns too shallow to draw
    /// (under the kernels' 5 cm wet bar) spawn nothing; no Hydro region near: nothing runs.</summary>
    internal static class GpuDiffuseRiver
    {
        internal const int N = 256, MaxParticles = 1 << 17;   // 131072 slots (4 MB)
        internal const double Every = 0.05;                   // s between fetches
        internal const string Key = "HopelessHydro.Columns/1";
        static DxBuffer _bed, _dep, _uv, _qf, _nh, _pool, _st, _cb; static ShaderResourceView[] _in; static UnorderedAccessView _poolUav, _stUav; internal static ShaderResourceView PoolSrv;
        static DxBuffer[] _stage = new DxBuffer[4]; static int[] _stageAge = { -1, -1, -1, -1 }; static int _stageNext;
        static volatile object[] _snap; static System.Threading.Tasks.Task _job; static long _lastJob; static object[] _cur;
        static int _ci = int.MinValue, _cj; static uint _frame; static long _t = -1;
        internal static bool Ready, Active; internal static long Fetches, Uploads, Steps; internal static string Note = "no Hydro region yet";
        static readonly long[] _sum = new long[32]; internal static readonly long[] Last = new long[32]; static long _frames;
        static float _sdx = -1, _sns, _spc; static int _sfull;
        internal static double[] Frame;   // the last window's { Centre, Up, E1, E2, R0, N, Dx, ci, cj }

        internal static void DropDeviceGpu()
        {
            Ready = Active = false;
            _cur = null; _ci = int.MinValue; _frame = 0; _t = -1;
            GpuWater.DropAll(_in); GpuWater.DropAll(_stage);
            for (int i = 0; i < _stageAge.Length; i++) _stageAge[i] = -1;
            GpuWater.Drop(ref PoolSrv); GpuWater.Drop(ref _poolUav); GpuWater.Drop(ref _stUav);
            GpuWater.Drop(ref _bed); GpuWater.Drop(ref _dep); GpuWater.Drop(ref _uv);
            GpuWater.Drop(ref _qf); GpuWater.Drop(ref _nh); GpuWater.Drop(ref _pool);
            GpuWater.Drop(ref _st); GpuWater.Drop(ref _cb);
        }

        internal static void Ensure(DxDevice dev)
        {
            int n = N * N;
            Func<int, DxBuffer> sb = stride => new DxBuffer(dev, new BufferDescription { SizeInBytes = n * stride, Usage = ResourceUsage.Dynamic, BindFlags = BindFlags.ShaderResource, CpuAccessFlags = CpuAccessFlags.Write, OptionFlags = ResourceOptionFlags.BufferStructured, StructureByteStride = stride });
            _bed = sb(4); _dep = sb(4); _uv = sb(8); _qf = sb(16); _nh = sb(16);
            _in = new[] { new ShaderResourceView(dev, _bed), new ShaderResourceView(dev, _dep), new ShaderResourceView(dev, _uv), new ShaderResourceView(dev, _qf), new ShaderResourceView(dev, _nh) };
            _pool = new DxBuffer(dev, new BufferDescription { SizeInBytes = MaxParticles * 32, Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource | BindFlags.UnorderedAccess, OptionFlags = ResourceOptionFlags.BufferStructured, StructureByteStride = 32 });
            _poolUav = new UnorderedAccessView(dev, _pool); PoolSrv = new ShaderResourceView(dev, _pool);
            _st = new DxBuffer(dev, new BufferDescription { SizeInBytes = 32 * 4, Usage = ResourceUsage.Default, BindFlags = BindFlags.UnorderedAccess, OptionFlags = ResourceOptionFlags.BufferAllowRawViews });
            _stUav = new UnorderedAccessView(dev, _st, new UnorderedAccessViewDescription { Format = SharpDX.DXGI.Format.R32_Typeless, Dimension = UnorderedAccessViewDimension.Buffer, Buffer = new UnorderedAccessViewDescription.BufferResource { FirstElement = 0, ElementCount = 32, Flags = UnorderedAccessViewBufferFlags.Raw } });
            for (int k = 0; k < _stage.Length; k++) _stage[k] = new DxBuffer(dev, new BufferDescription { SizeInBytes = 32 * 4, Usage = ResourceUsage.Staging, CpuAccessFlags = CpuAccessFlags.Read });
            _cb = new DxBuffer(dev, new BufferDescription { SizeInBytes = GpuDiffuse.CbFloats * 4, Usage = ResourceUsage.Dynamic, BindFlags = BindFlags.ConstantBuffer, CpuAccessFlags = CpuAccessFlags.Write });
            Ready = true;
        }

        /// <summary>Render thread, once a frame: fetch (worker), upload what came, step the kernels. cam: the camera (world).</summary>
        internal static void Step(DeviceContext ctx, ComputeShader[] cs, VRageMath.Vector3D cam, float g, float nScaleUnused)
        {
            Active = false;
            if (!Ready || !GpuDiffuse.On || ctx == null) return;
            long now = Environment.TickCount;
            if ((_job == null || _job.IsCompleted) && now - _lastJob >= Every * 1000)
            {
                _lastJob = now; Func<double[], object[]> get; try { get = AppDomain.CurrentDomain.GetData(Key) as Func<double[], object[]>; } catch (Exception) { get = null; }
                if (get != null) { var q = new[] { cam.X, cam.Y, cam.Z, N }; _job = System.Threading.Tasks.Task.Run(() => { try { var r = get(q); _snap = r; if (r != null) Fetches++; } catch (Exception ex) { Note = "the fetch failed: " + ex.Message; } }); }
                else Note = "Hydro does not publish its columns (not loaded)";
            }
            var sn = _snap;
            if (sn != null) { _snap = null; Upload(ctx, sn); _cur = sn; GpuDiffuseBricks.River = sn; }
            if (_cur == null) { Note = "no Hydro region near"; return; }
            var f = (double[])_cur[5]; Frame = f;
            if (!GpuDiffuseDrive.Active && !GpuDiffuseDrive.FallActive) { var rc = new VRageMath.Vector3D(f[0], f[1], f[2]); GpuDiffuseBricks.Tick(null, GpuDiffuseBricks.FeetCentre == rc ? GpuDiffuseBricks.Feet : null, rc); GpuDiffuseBricks.Upload(ctx); }   // the bricks for the rapids when nothing else asks
            long tt = System.Diagnostics.Stopwatch.GetTimestamp(); float dt = _t < 0 ? 1 / 60f : (float)Math.Min(1 / 30.0, (tt - _t) / (double)System.Diagnostics.Stopwatch.Frequency); _t = tt;
            int ci = (int)f[15], cj = (int)f[16]; float dx = (float)f[14];
            float sx = 0, sy = 0; if (_ci != int.MinValue && (ci != _ci || cj != _cj)) { sx = (ci - _ci) * dx; sy = (cj - _cj) * dx; } _ci = ci; _cj = cj;
            if (dx != _sdx) { GpuDiffuse.DiffuseScale(dx, out _sns, out _spc, out _sfull); _sdx = dx; }
            float nScale = _sns, perCol = _spc; int full = _sfull;
            var bf = new GpuDiffuse.BrickFrame { Up = new VRageMath.Vector3((float)f[3], (float)f[4], (float)f[5]), E1 = new VRageMath.Vector3((float)f[6], (float)f[7], (float)f[8]), E2 = new VRageMath.Vector3((float)f[9], (float)f[10], (float)f[11]),
                R0 = (float)f[12], Half = (float)(f[13] * dx * 0.5), Level = (float)f[12], CornerX = ci * dx, CornerY = cj * dx, Span = GpuDiffuseBricks.SpanNow, Step = GpuDiffuseBricks.StepNow, HashCap = GpuDiffuseBricks.Live > 0 ? GpuDiffuseBricks.HashCap : 0 };
            var cbd = GpuDiffuse.Cb(dt, g, dx, _frame++, nScale, perCol, full, sx, sy, bf, 0, true);
            var c = ctx.ComputeShader;
            var cs0 = c.Get(); var srv0 = c.GetShaderResources(0, 8); var uav0 = c.GetUnorderedAccessViews(0, 2); var cb0 = c.GetConstantBuffers(0, 1);
            try
            {
                var b = ctx.MapSubresource(_cb, 0, MapMode.WriteDiscard, SharpDX.Direct3D11.MapFlags.None); SharpDX.Utilities.Write<float>(b.DataPointer, cbd, 0, cbd.Length); ctx.UnmapSubresource(_cb, 0);
                c.SetConstantBuffer(0, _cb); c.SetShaderResources(0, _in); c.SetShaderResource(5, GpuDiffuseBricks.DataSrv); c.SetShaderResource(6, GpuDiffuseBricks.HashSrv);
                c.SetUnorderedAccessView(0, _poolUav); c.SetUnorderedAccessView(1, _stUav);
                c.Set(cs[0]); ctx.Dispatch(1, 1, 1);
                c.Set(cs[1]); ctx.Dispatch(N / 16, N / 16, 1);
                c.Set(cs[2]); ctx.Dispatch(MaxParticles / 64, 1, 1);
                int s = _stageNext; _stageNext = (_stageNext + 1) % _stage.Length; if (_stageAge[s] < 0) { ctx.CopyResource(_st, _stage[s]); _stageAge[s] = 0; }
                Steps++; Active = true; Note = "running";
            }
            finally
            {
                c.Set(cs0); c.SetShaderResources(0, srv0); c.SetUnorderedAccessViews(0, uav0); c.SetConstantBuffers(0, cb0);
                foreach (var x in srv0) if (x != null) x.Dispose(); foreach (var x in uav0) if (x != null) x.Dispose(); foreach (var x in cb0) if (x != null) x.Dispose(); if (cs0 != null) cs0.Dispose();
            }
        }

        static void WriteBuf(DeviceContext ctx, DxBuffer buf, float[] data)
        {
            var b = ctx.MapSubresource(buf, 0, MapMode.WriteDiscard, SharpDX.Direct3D11.MapFlags.None);
            SharpDX.Utilities.Write<float>(b.DataPointer, data, 0, data.Length);
            ctx.UnmapSubresource(buf, 0);
        }

        static void Upload(DeviceContext ctx, object[] sn)
        {
            WriteBuf(ctx, _bed, (float[])sn[0]); WriteBuf(ctx, _dep, (float[])sn[1]); WriteBuf(ctx, _uv, (float[])sn[2]);
            WriteBuf(ctx, _qf, (float[])sn[3]); WriteBuf(ctx, _nh, (float[])sn[4]); Uploads++;
        }

        internal static void Readback(DeviceContext imm)
        {
            if (!Ready) return;
            for (int s = 0; s < _stage.Length; s++)
            {
                if (_stageAge[s] < 0 || ++_stageAge[s] < 2) continue;
                SharpDX.DataBox box;
                try { box = imm.MapSubresource(_stage[s], 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.DoNotWait); } catch (SharpDX.SharpDXException) { if (_stageAge[s] > 8) _stageAge[s] = -1; continue; }
                if (box.DataPointer == IntPtr.Zero) { if (_stageAge[s] > 8) _stageAge[s] = -1; continue; }
                unsafe { uint* u = (uint*)box.DataPointer; for (int k = 0; k < 32; k++) { Last[k] = u[k]; _sum[k] += u[k]; } }
                imm.UnmapSubresource(_stage[s], 0); _stageAge[s] = -1; _frames++;
            }
        }

        /// <summary>The probes since the last call (the log every 10 s with GpuDiffuseDrive's line), then cleared.</summary>
        internal static string Describe(bool clear)
        {
            var n = GpuDiffuse.ClassName; var tr = new System.Text.StringBuilder();
            for (int a = 0; a < 3; a++) for (int c = 0; c < 3; c++) if (a != c) tr.Append(n[a + 1] + "->" + n[c + 1] + " " + _sum[GpuDiffuse.ST_Trans + 3 * a + c] + ", ");
            long cols = Math.Max(1, _sum[GpuDiffuse.ST_Cols]);
            string r = "RIVERS (Hydro's window, " + Note + ", fetched " + Fetches + "): spawned " + _sum[0] + " (trapped air " + _sum[GpuDiffuse.ST_FromTa] + ", crests " + _sum[GpuDiffuse.ST_FromWc] + ") from " + _sum[GpuDiffuse.ST_Cols] + " column-frames, mean I_ta "
                 + (_sum[GpuDiffuse.ST_TaMilli] / 1000.0 / cols).ToString("0.00") + " I_k " + (_sum[GpuDiffuse.ST_KMilli] / 1000.0 / cols).ToString("0.00") + "; alive spray " + Last[GpuDiffuse.ST_Spray] + ", foam " + Last[GpuDiffuse.ST_Foam] + ", bubbles " + Last[GpuDiffuse.ST_Bubble]
                 + "; class changes " + tr + "through the ground " + _sum[GpuDiffuse.ST_Through] + ", overflow " + _sum[GpuDiffuse.ST_Overflow] + "; died: foam life " + _sum[GpuDiffuse.ST_DiedLife] + ", left " + _sum[GpuDiffuse.ST_DiedOut] + ", dry " + _sum[GpuDiffuse.ST_DiedDry] + ", solid " + _sum[GpuDiffuse.ST_DiedSolid]
                 + "; reads bricks " + _sum[GpuDiffuse.ST_BrickReads] + " / height field " + _sum[GpuDiffuse.ST_FieldReads] + " (" + _frames + " frames read, " + Steps + " steps)";
            if (clear) { Array.Clear(_sum, 0, _sum.Length); _frames = 0; }
            return r;
        }
    }
}
