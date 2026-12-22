// 2026-11-08 THE NEAR-SHORE WATER ON THE GPU: the water core's non-hydrostatic shallow-water model (Hydro's Basin + BasinNH), ported to
// compute shaders. The Overlord: "is this only being applied to hydro or the shader itself as well because that is where it will really
// show this effect" -- then "yes" to moving it to the GPU and feeding the shared water shader.
//
// WHAT IT IS. One square window of N x N columns (GpuSurf.N), Dx metres each, that follows the camera near a shore. In it the waves are not
// formulas: they are the depth-integrated non-hydrostatic shallow-water equations (Yamazaki, Kowalik & Cheung 2009; the same pressure
// correction as SWASH, Zijlema, Stelling & Smit 2011), on the staggered momentum-conservative scheme of Stelling & Duinmeijer (2003) --
// line for line the CPU core's (Basin.Substep, Basin.Momentum, Basin.FaceDepth, BasinNH.NonHydro), in 32-bit floats instead of whole
// ticks (this water is drawn, not booked: the ledger stays the CPU core's), so the GPU and the CPU cores answer the same tank the same way
// (the Lab's bowl, BOWL_CORE=gpu). Waves run at their own speed (dispersion), shoal on the real seabed and break where real ones break
// (Smit, Zijlema & Stelling 2013, with Kazolea et al. 2014's front criterion, as BasinNH).
//
// PER SUBSTEP (one dispatch each, 16 x 16 threads, one thread a column):
//   S_Mom     the hydrostatic momentum step, every face (Basin.Momentum)                      UV, Qf.xy -> UV2
//   S_Brk     breaking from the surface's rise, and which columns join the pressure solve      D, Nh -> Nh, Qf.w
//   S_Coef    the pressure system's coefficients and right-hand side (BasinNH step 2)          UV2, D, Nh, Qf.w -> C1, C2
//   S_Red/S_Black  red-black SOR on the pressure, NhSweeps times (warm-started from the last substep)
//   S_Corr    the corrected face velocities and the surface's vertical speed (BasinNH step 4)  -> UV, Qf.w
//   S_Flux    the face depths (water above the higher bed, upwind) and fluxes (Basin step 2)   -> UV, Qf.xy
//   S_Lim     no column gives more than it holds (Basin step 3)                                -> Qf.z
//   S_Cont    the depths move by the limited fluxes (Basin step 4), plus the sources           -> D
//   S_Relax   the waves coming in: in the relaxation zone the surface is drawn toward the sea outside (Jacobsen, Fuhrman & Fredsoe 2012,
//             'A wave generation toolbox for the open-source CFD library OpenFoam', IJNMF 70: eta = a eta + (1 - a) eta_target, a from 0 at
//             the outer edge to 1 inside), which also takes up the waves going out. S_Rlx holds a per column (1: outside the zone),
//             S_Tgt the sea's surface there this substep (in the game: the Fourier sea's long cascade; in the Lab: Airy waves)
//   S_Out     (per frame) the render texture: surface, its slopes, breaking foam
using System;

namespace HopelessWater
{
    internal static class GpuSurf
    {
        internal const int N = 256;
        /// <summary>The entries, in dispatch order (S_E picks one when compiling; the engine compiles one entry a file).</summary>
        internal static readonly string[] Entries = { "S_Mom", "S_Brk", "S_Coef", "S_Red", "S_Black", "S_Corr", "S_Flux", "S_Lim", "S_Cont", "S_Out", "S_Relax", "S_Reset" };
        /// <summary>Red-black sweeps of the pressure a substep. The CPU core iterates to 1e-5 (up to 400); the GPU does a fixed number,
        /// warm-started. MEASURED in the Lab's tank (BOWL_CORE=gpu, 6 s waves, stroke 1.5 m, 90 s; CPU core: 4.99 m/s, H/h 0.95, standing
        /// period 3.78 s): 10 sweeps 4.98 m/s, H/h 0.96; 20 sweeps 4.98, 0.93, standing 3.77 s; 40 sweeps 4.98, 0.91; 160 sweeps 4.98, 0.92.
        /// Airy 5.12 m/s, 3.59 s; Battjes 1974 H/h 0.94.</summary>
        internal static int Sweeps = 20;

        /// <summary>Jacobsen et al. 2012's relaxation weight at chi (0 at the zone's outer edge, 1 at its inner): 1 - (e^(chi^3.5) - 1) / (e - 1).
        /// As the weight per substep it is used as is (their eq. 12, applied each time step).</summary>
        internal static float Relax(double chi) { chi = Math.Max(0, Math.Min(1, chi)); return (float)(1 - (Math.Exp(Math.Pow(1 - chi, 3.5)) - 1) / (Math.E - 1)); }

        /// <summary>The constant buffer (16 floats x 4): what one substep needs.</summary>
        internal static float[] Cb(float dt, float g, float dx, float manning, float srcScale, bool nh, float foamDecay = 1)
        {
            return new float[]
            {
                dt, g, dx, manning * manning,                            // S_P
                0.35f, 0.3f, (float)Math.Tan(20 * Math.PI / 180), 0.1f,  // S_B: BasinNH BreakAlpha, BreakBeta, BreakSlope, BreakFrontRise
                1.6f, 0.05f, 1e-4f, 1.0f,                                 // S_C: NhOmega, NhMinDepth, Basin.WetFace, NhMaxBedSlope
                srcScale, 0.5f, nh ? 1 : 0, foamDecay,                    // S_D: the sources' scale (m/s per unit of S_Src), NhSourceMax, NH on, the foam's decay
            };
        }

        internal const string Source = @"
// HW_SURF: the near-shore water (GpuSurf.cs). Generated -- do not edit.
#define SN 256
cbuffer S_Cb : register(b0)
{
    float4 S_P;   // x dt (s), y g, z dx (m), w Manning n^2
    float4 S_B;   // x alpha (onset), y beta (persistence), z the breaking front's slope, w the front's rise bar
    float4 S_C;   // x SOR omega, y the NH minimum depth (m), z the wet-face depth (m), w the steepest bed slope in the NH solve
    float4 S_D;   // x the sources' scale (m/s per unit of S_Src), y NhSourceMax, z 1: non-hydrostatic, w the foam's decay this frame (S_Out)
};
StructuredBuffer<float> S_Bed : register(t0);      // the bed (m, the window's datum)
StructuredBuffer<float> S_Src : register(t1);      // a source's shape per column (times S_D.x: m/s of depth)
StructuredBuffer<float4> S_Tgt : register(t2);     // the sea to relax toward, this substep: x surface (m, the window's datum), y z its depth-averaged velocity (m/s), w 1: velocity given
StructuredBuffer<float> S_Rlx : register(t3);      // the relaxation weight a per column (1: free; 0: the target exactly)
RWStructuredBuffer<float>  S_Dd  : register(u0);   // depth (m)
RWStructuredBuffer<float2> S_UV  : register(u1);   // x the east face's velocity (column a to a+1), y the north face's (a to a+N)
RWStructuredBuffer<float2> S_UV2 : register(u2);   // the hydrostatic step's velocities (u*)
RWStructuredBuffer<float4> S_Qf  : register(u3);   // x the east face's flux (m2/s), y the north face's, z the outflow limiter, w the surface's vertical speed
RWStructuredBuffer<float4> S_Nh  : register(u4);   // x the non-hydrostatic pressure q, y the surface last substep, z 1: breaking, w 1: in the solve
RWStructuredBuffer<float4> S_C1  : register(u5);   // aP, aE, aW, aN
RWStructuredBuffer<float4> S_C2  : register(u6);   // aS, rhs, z the foam (kept from frame to frame: S_Out), w unused
RWTexture2D<float4> S_Out : register(u7);          // for the draw: surface (m), d/dx, d/dy, x foam (breaking), packed: 1000 * depth + saturate(foam)

uint S_Ix(uint i, uint j) { return i + SN * j; }
float S_Eta(uint c) { return S_Bed[c] + S_Dd[c]; }
float S_FaceDepth(uint a, uint b, float u)
{
    float top = max(S_Bed[a], S_Bed[b]);
    float hf = u > 0 ? S_Eta(a) - top : (u < 0 ? S_Eta(b) - top : max(S_Eta(a), S_Eta(b)) - top);
    return hf > S_C.z ? hf : 0;
}
float S_W(uint c, bool x) { return x ? S_UV[c].x : S_UV[c].y; }
float S_Q(uint c, bool x) { return x ? S_Qf[c].x : S_Qf[c].y; }

// Basin.Momentum, line for line
float S_Momentum(uint a, uint b, bool x, uint i, uint j)
{
    float dt = S_P.x, g = S_P.y, dx = S_P.z, cap = 0.5 * dx / dt, wf = S_C.z;
    float Da = S_Dd[a], Db = S_Dd[b];
    if (Da <= 0 && Db <= 0) return 0;
    float u = S_W(a, x);
    float ea = S_Bed[a] + Da, eb = S_Bed[b] + Db, top = max(S_Bed[a], S_Bed[b]);
    if (max(ea, eb) - top <= wf) return 0;
    float v = u - g * dt * (eb - ea) / dx;
    float hm = 0.5 * (Da + Db);
    if (hm > wf)
    {
        uint s = x ? 1 : SN;
        bool hasBack = x ? i > 0 : j > 0, hasFwd = x ? i + 2 < SN : j + 2 < SN;
        float qa = 0.5 * (S_Q(a, x) + (hasBack ? S_Q(a - s, x) : 0));
        float qb = 0.5 * (S_Q(a, x) + (hasFwd ? S_Q(a + s, x) : 0));
        float adv = 0;
        if (qa > 0 && hasBack) adv += qa * (u - S_W(a - s, x));
        if (qb < 0 && hasFwd) adv += qb * (S_W(a + s, x) - u);
        uint p = x ? SN : 1;
        bool hasLo = x ? j > 0 : i > 0, hasHi = x ? j + 1 < SN : i + 1 < SN;
        if (hasLo) { float ql = 0.5 * (S_Q(a - p, !x) + S_Q(b - p, !x)); if (ql > 0) adv += ql * (u - S_W(a - p, x)); }
        if (hasHi) { float qh = 0.5 * (S_Q(a, !x) + S_Q(b, !x)); if (qh < 0) adv += qh * (S_W(a + p, x) - u); }
        v -= dt * adv / (hm * dx);
    }
    float hf = S_FaceDepth(a, b, v);
    if (hf <= 0) return 0;
    v /= 1.0 + dt * g * S_P.w * abs(v) / pow(hf, 4.0 / 3.0);
    return clamp(v, -cap, cap);
}

void S_MomE(uint i, uint j)
{
    uint a = S_Ix(i, j);
    S_UV2[a] = float2(i + 1 < SN ? S_Momentum(a, a + 1, true, i, j) : 0, j + 1 < SN ? S_Momentum(a, a + SN, false, i, j) : 0);
}

bool S_Wet(uint c) { return S_Dd[c] > S_C.y; }
bool S_StepTo(uint a, uint b) { return S_Wet(b) && abs(S_Bed[b] - S_Bed[a]) > S_C.w * S_P.z; }

// BasinNH step 1 (breaking) and 1b (which columns join the solve)
void S_BrkE(uint i, uint j)
{
    uint a = S_Ix(i, j);
    float dt = S_P.x, g = S_P.y, dx = S_P.z;
    float4 nh = S_Nh[a];
    float eta = S_Eta(a), d = S_Dd[a], prev = nh.y;
    nh.y = eta;
    bool wet = S_Wet(a);
    if (!wet || prev < -1e29) nh.z = 0;
    else
    {
        float rise = (eta - prev) / dt, cw = sqrt(g * d), sl = 0;
        if (i + 1 < SN && S_Wet(a + 1)) sl = max(sl, abs(S_Eta(a + 1) - eta) / dx);
        if (i > 0 && S_Wet(a - 1)) sl = max(sl, abs(eta - S_Eta(a - 1)) / dx);
        if (j + 1 < SN && S_Wet(a + SN)) sl = max(sl, abs(S_Eta(a + SN) - eta) / dx);
        if (j > 0 && S_Wet(a - SN)) sl = max(sl, abs(eta - S_Eta(a - SN)) / dx);
        if (nh.z < 0.5) { if (rise > S_B.x * cw || (rise > S_B.w * cw && sl > S_B.z)) nh.z = 1; }
        else if (rise < S_B.y * cw) nh.z = 0;
    }
    bool on = S_D.z > 0.5 && wet && nh.z < 0.5
        && !(i + 1 < SN && S_StepTo(a, a + 1)) && !(i > 0 && S_StepTo(a, a - 1)) && !(j + 1 < SN && S_StepTo(a, a + SN)) && !(j > 0 && S_StepTo(a, a - SN));
    nh.w = on ? 1 : 0;
    if (!on) { nh.x = 0; float4 qf = S_Qf[a]; qf.w = 0; S_Qf[a] = qf; }
    S_Nh[a] = nh;
}

bool S_NhFace(uint a, uint b) { return S_Nh[b].w > 0.5 && abs(S_Bed[b] - S_Bed[a]) <= S_C.w * S_P.z; }
float S_ZB(uint c) { return S_Eta(c) + S_Bed[c]; }   // BasinNH's (Eta + Bed): the surface plus the bed, as Yamazaki's (zeta - h)

// BasinNH step 2
void S_CoefE(uint i, uint j)
{
    uint a = S_Ix(i, j);
    if (S_Nh[a].w < 0.5) { S_C1[a] = 0; float4 z0 = S_C2[a]; z0.xy = 0; S_C2[a] = z0; return; }
    float dt = S_P.x, g = S_P.y, dx = S_P.z;
    float DP = S_Dd[a], c = dt / dx, aP = 2 * dt / (DP * DP);
    float aE = 0, aW = 0, aN = 0, aS = 0;
    if (i + 1 < SN && S_NhFace(a, a + 1)) { float De = 0.5 * (DP + S_Dd[a + 1]), s = (S_ZB(a + 1) - S_ZB(a)) / dx; aE = -c * (0.5 / dx + s / (4 * De)); aP += -c * (-0.5 / dx + s / (4 * De)); }
    if (i > 0 && S_NhFace(a, a - 1)) { float Dw = 0.5 * (DP + S_Dd[a - 1]), s = (S_ZB(a) - S_ZB(a - 1)) / dx; aW = -c * (0.5 / dx - s / (4 * Dw)); aP += c * (0.5 / dx + s / (4 * Dw)); }
    if (j + 1 < SN && S_NhFace(a, a + SN)) { float Dn = 0.5 * (DP + S_Dd[a + SN]), s = (S_ZB(a + SN) - S_ZB(a)) / dx; aN = -c * (0.5 / dx + s / (4 * Dn)); aP += -c * (-0.5 / dx + s / (4 * Dn)); }
    if (j > 0 && S_NhFace(a, a - SN)) { float Ds = 0.5 * (DP + S_Dd[a - SN]), s = (S_ZB(a) - S_ZB(a - SN)) / dx; aS = -c * (0.5 / dx - s / (4 * Ds)); aP += c * (0.5 / dx + s / (4 * Ds)); }
    float ue = i + 1 < SN ? S_UV2[a].x : 0, uw = i > 0 ? S_UV2[a - 1].x : 0, vn = j + 1 < SN ? S_UV2[a].y : 0, vs = j > 0 ? S_UV2[a - SN].y : 0;
    float div = (ue - uw + vn - vs) / dx;
    float lim = S_C.w * dx, ba = S_Bed[a];
    bool wE = i + 1 < SN && S_Wet(a + 1) && abs(S_Bed[a + 1] - ba) <= lim, wW = i > 0 && S_Wet(a - 1) && abs(S_Bed[a - 1] - ba) <= lim;
    bool wN = j + 1 < SN && S_Wet(a + SN) && abs(S_Bed[a + SN] - ba) <= lim, wS = j > 0 && S_Wet(a - SN) && abs(S_Bed[a - SN] - ba) <= lim;
    float bx = wE && wW ? (S_Bed[a + 1] - S_Bed[a - 1]) / (2 * dx) : (wE ? (S_Bed[a + 1] - ba) / dx : (wW ? (ba - S_Bed[a - 1]) / dx : 0));
    float by = wN && wS ? (S_Bed[a + SN] - S_Bed[a - SN]) / (2 * dx) : (wN ? (S_Bed[a + SN] - ba) / dx : (wS ? (ba - S_Bed[a - SN]) / dx : 0));
    float wb = 0.5 * (ue + uw) * bx + 0.5 * (vn + vs) * by;
    float ws = S_Qf[a].w;
    float src = S_Src[a] * S_D.x;
    if (src != 0 && abs(src) > S_D.y * sqrt(g * DP)) { src = 0; ws = 0; float4 qf = S_Qf[a]; qf.w = 0; S_Qf[a] = qf; float4 nh = S_Nh[a]; nh.x = 0; S_Nh[a] = nh; }
    S_C1[a] = float4(aP, aE, aW, aN);
    float4 c2o = S_C2[a]; c2o.xy = float2(aS, -(div + (ws - wb - src) / DP)); S_C2[a] = c2o;
}

// BasinNH step 3, one colour: (i + j) & 1 == colour
void S_SorE(uint i, uint j, uint colour)
{
    if (((i + j) & 1) != colour) return;
    uint a = S_Ix(i, j);
    float4 c1 = S_C1[a];
    if (c1.x == 0) return;
    float2 c2 = S_C2[a].xy;
    float s = c2.y;
    if (c1.y != 0) s -= c1.y * S_Nh[a + 1].x;
    if (c1.z != 0) s -= c1.z * S_Nh[a - 1].x;
    if (c1.w != 0) s -= c1.w * S_Nh[a + SN].x;
    if (c2.x != 0) s -= c2.x * S_Nh[a - SN].x;
    float4 nh = S_Nh[a];
    nh.x = (1 - S_C.x) * nh.x + S_C.x * s / c1.x;
    S_Nh[a] = nh;
}

// BasinNH step 4
void S_CorrE(uint i, uint j)
{
    uint a = S_Ix(i, j);
    float dt = S_P.x, dx = S_P.z, cap = 0.5 * dx / dt;
    float2 uv = S_UV2[a];
    float4 c1 = S_C1[a];
    float4 qf = S_Qf[a];
    if (c1.x == 0) { qf.w = 0; S_Qf[a] = qf; S_UV[a] = uv; return; }
    float DP = S_Dd[a], qP = S_Nh[a].x;
    if (i + 1 < SN && c1.y != 0) { float De = 0.5 * (DP + S_Dd[a + 1]), s = (S_ZB(a + 1) - S_ZB(a)) / dx, qE = S_Nh[a + 1].x; uv.x = clamp(uv.x - dt * ((qE - qP) / (2 * dx) + (qE + qP) * s / (4 * De)), -cap, cap); }
    if (j + 1 < SN && c1.w != 0) { float Dn = 0.5 * (DP + S_Dd[a + SN]), s = (S_ZB(a + SN) - S_ZB(a)) / dx, qN = S_Nh[a + SN].x; uv.y = clamp(uv.y - dt * ((qN - qP) / (2 * dx) + (qN + qP) * s / (4 * Dn)), -cap, cap); }
    qf.w = qf.w + dt * 2 * qP / DP;
    S_Qf[a] = qf; S_UV[a] = uv;
}

// Basin step 2
void S_FluxE(uint i, uint j)
{
    uint a = S_Ix(i, j);
    float2 uv = S_UV[a];
    float hx = i + 1 < SN ? S_FaceDepth(a, a + 1, uv.x) : 0; if (hx <= 0) uv.x = 0;
    float hz = j + 1 < SN ? S_FaceDepth(a, a + SN, uv.y) : 0; if (hz <= 0) uv.y = 0;
    S_UV[a] = uv;
    float4 qf = S_Qf[a]; qf.x = uv.x * hx; qf.y = uv.y * hz; S_Qf[a] = qf;
}

// Basin step 3 (in metres of this column's depth: flux x dt / dx)
void S_LimE(uint i, uint j)
{
    uint a = S_Ix(i, j);
    float r = S_P.x / S_P.z, outT = 0;
    float4 qf = S_Qf[a];
    if (qf.x > 0) outT += qf.x * r;
    if (qf.y > 0) outT += qf.y * r;
    if (i > 0 && S_Qf[a - 1].x < 0) outT -= S_Qf[a - 1].x * r;
    if (j > 0 && S_Qf[a - SN].y < 0) outT -= S_Qf[a - SN].y * r;
    float d = S_Dd[a];
    qf.z = outT > d ? d / outT : 1.0;
    S_Qf[a] = qf;
}

// Basin step 4, as a sum per column (each face's limited flux is the same number seen from both sides: the water is conserved)
float S_Lf(uint a, uint b, float f) { return f > 0 ? f * S_Qf[a].z : f * S_Qf[b].z; }
void S_ContE(uint i, uint j)
{
    uint a = S_Ix(i, j);
    float r = S_P.x / S_P.z, d = S_Dd[a];
    if (i + 1 < SN) d -= S_Lf(a, a + 1, S_Qf[a].x * r);
    if (i > 0) d += S_Lf(a - 1, a, S_Qf[a - 1].x * r);
    if (j + 1 < SN) d -= S_Lf(a, a + SN, S_Qf[a].y * r);
    if (j > 0) d += S_Lf(a - SN, a, S_Qf[a - SN].y * r);
    d += S_Src[a] * S_D.x * S_P.x;
    S_Dd[a] = max(d, 0);
}

void S_OutE(uint i, uint j)
{
    uint a = S_Ix(i, j);
    float dx = S_P.z, d = S_Dd[a], e = S_Eta(a);
    // a dry or film column's eta is the ground. The draw lerps that height into the wet neighbour, so one sea vertex
    // is pulled up the beach or into a spike. The window follows the camera, which is why it sits on the player.
    // The drawn height there is the sea outside (S_Tgt), and the slope is taken only across water deep enough to show.
    bool deep = d > 0.30;
    float shown = deep ? e : S_Tgt[a].x;
    float ex = (deep && i + 1 < SN && i > 0 && S_Dd[a + 1] > 0.30 && S_Dd[a - 1] > 0.30) ? (S_Eta(a + 1) - S_Eta(a - 1)) / (2 * dx) : 0;
    float ey = (deep && j + 1 < SN && j > 0 && S_Dd[a + SN] > 0.30 && S_Dd[a - SN] > 0.30) ? (S_Eta(a + SN) - S_Eta(a - SN)) / (2 * dx) : 0;
    // the foam: breaking now, or what breaking left, fading (S_D.w: this frame's decay, e^(-dt / FftSea.TauWhitecap))
    float4 c2 = S_C2[a];
    float foam = max(saturate(S_Nh[a].z), c2.z * S_D.w);
    c2.z = foam; S_C2[a] = c2;
    S_Out[uint2(i, j)] = float4(shown, ex, ey, 1000 * floor(d * 100) / 100 + saturate(foam) * 0.999);
}

// the relaxation zone (after S_Cont): only water already there is drawn toward the target (the zone is in open water)
void S_RelaxE(uint i, uint j)
{
    uint a = S_Ix(i, j);
    float al = S_Rlx[a];
    if (al >= 1) return;
    float d = S_Dd[a];
    if (d <= S_C.z) return;
    float4 t = S_Tgt[a];
    float eta = S_Bed[a] + d, e2 = al * eta + (1 - al) * t.x;
    S_Dd[a] = max(e2 - S_Bed[a], 0);
    // the velocity too, when the target has one (Jacobsen et al. 2012 relax both): with the surface alone the zone is a wave maker that
    // sends half its waves backwards (Lab tank: 11 % too high from the reflection off the tank's end)
    if (t.w > 0.5) { float2 uv = S_UV[a]; S_UV[a] = al * uv + (1 - al) * t.yz; }
}

// a new window: the water at rest at the sea's level plus the sea outside (S_Tgt, filled first), nothing moving, nothing breaking
void S_ResetE(uint i, uint j)
{
    uint a = S_Ix(i, j);
    float bed = S_Bed[a], e = S_Tgt[a].x;
    S_Dd[a] = bed < 0 ? max(0, max(e, bed) - bed) : 0;
    S_UV[a] = 0; S_UV2[a] = 0; S_Qf[a] = float4(0, 0, 1, 0); S_Nh[a] = float4(0, -1e30, 0, 0); S_C1[a] = 0; S_C2[a] = 0;
    S_Out[uint2(i, j)] = float4(e, 0, 0, 1000 * floor(max(0, -bed) * 100) / 100);   // the sea's height, never the ground: a dry cell's bed in this channel is a spike once the draw lerps it
}

#define S_GO(f) [numthreads(16, 16, 1)] void __compute_shader(uint3 id : SV_DispatchThreadID) { f; }
#if S_E == 0
S_GO(S_MomE(id.x, id.y))
#elif S_E == 1
S_GO(S_BrkE(id.x, id.y))
#elif S_E == 2
S_GO(S_CoefE(id.x, id.y))
#elif S_E == 3
S_GO(S_SorE(id.x, id.y, 0))
#elif S_E == 4
S_GO(S_SorE(id.x, id.y, 1))
#elif S_E == 5
S_GO(S_CorrE(id.x, id.y))
#elif S_E == 6
S_GO(S_FluxE(id.x, id.y))
#elif S_E == 7
S_GO(S_LimE(id.x, id.y))
#elif S_E == 8
S_GO(S_ContE(id.x, id.y))
#elif S_E == 9
S_GO(S_OutE(id.x, id.y))
#elif S_E == 10
S_GO(S_RelaxE(id.x, id.y))
#elif S_E == 11
S_GO(S_ResetE(id.x, id.y))
#endif
";

        // ------------------------------------------------------------------ S_Fill: the sea outside, for the relaxation zone
        /// <summary>The fill kernel's source: the GPU water's own constant buffer and wave code (GpuShader.Gpu, up to HW_FftAt: HW_WavesAt,
        /// the swells; HW_FftFetch, the Fourier sea; HW_FftShoreScale, its shore) and S_FillE, which writes, per window column, what the
        /// water's shader draws there from the swells and the Fourier sea's long cascade (cascade 0) -- so the window's edge meets the sea
        /// outside it exactly. Null when the shader's text is not where it was.</summary>
        internal static string FillSource(out string why)
        {
            why = null;
            string g = GpuShader.Gpu;
            int a = g.IndexOf("cbuffer HW_Gpu", StringComparison.Ordinal), b = g.IndexOf("float HW_FftAt(", StringComparison.Ordinal);
            if (a < 0 || b < 0 || b < a) { why = "the water shader's wave code is not where it was"; return null; }
            return "// HW_SURF_FILL: the sea outside the near-shore window (GpuSurf.FillSource). Generated -- do not edit.\n"
                 + "#define HW_SURF_FILL 1\n" + g.Substring(a, b - a) + FillKernel;
        }

        const string FillKernel = @"
cbuffer SF_Cb : register(b0)
{
    float4 SF_Win;    // xy the window's corner in the tile's plane (m), z its cell (m), w unused
};
StructuredBuffer<float> SF_Bed : register(t0);       // the window's bed (m, under 0: under water)
RWStructuredBuffer<float4> SF_Tgt : register(u0);    // GpuSurf's S_Tgt
[numthreads(16, 16, 1)] void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    uint a = id.x + 256 * id.y;
    float dx = SF_Win.z;
    float2 rel = SF_Win.xy + (float2(id.xy) + 0.5) * dx - HW_Cam.xy;
    float depth = max(0, -SF_Bed[a]);
    float gx, gy;
    float h = HW_WavesAt(rel.x, rel.y, 0, dx, depth, 0, 0, gx, gy);      // the swells (the wind's bands are the Fourier sea's)
    if (HW_FftT.x > 0.5)
    {
        float4 A, B; HW_FftFetch(0, rel, A, B);
        h += A.z * HW_FftShelf(depth > 0 ? depth : -1);
    }
    SF_Tgt[a] = float4(h, 0, 0, 0);
}
";

        // ------------------------------------------------------------------ the draw's read (appended to the water's shader by GpuShader.Make)
        /// <summary>The window's texture for the water's draw (t50), with its place in HW_WakeR (GpuWake.RenderCb: HW_NhL, HW_NhOn).</summary>
        internal const string Read = @"
// HW_SURF: the near-shore water (GpuSurf.cs): the surface the non-hydrostatic model gives, its slope and its breaking, in its window
Texture2D<float4> HW_NhTex : register(t50);
// x the surface over the still level (m), yz its slope along the plane's axes, w 1000 x depth (cm steps) + breaking (0..1);
// the weight: 1 inside the window, fading to 0 over its outer RelaxCells (where the sea outside comes in) and on dry ground
float4 HW_NhAt(float2 p, out float wN, out float brk)
{
    wN = 0; brk = 0;
    // 2026-11-13 the window is 512 m and it follows the player. Drawing its surface on the sea was a grey
    // square that moved with him (15:36, 0.5.76). A depth gate still covered it: this shelf is only a few
    // metres deep, so the whole square stayed the model's. The waves stay the sea's own. The solver still runs.
    return 0;
}
";
    }
}
