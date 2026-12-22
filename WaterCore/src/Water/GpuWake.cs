// 2026-10-24 THE WATER ANSWERS BACK, ON THE GPU: the interaction field. Owner: "can we add propagating waves and foam from player
// and grid interaction plus splashes and water displacement from both. Also when grids fly above they displace the air around
// them" (design: vault Inbox/2026-10-24-water-interaction-design.md).
//
// WHAT IT IS. A linear water-wave simulation of the surface's departure from the sea (h, and the surface velocity potential phi),
// added on top of the Fourier sea, on three square windows of 256 x 256 cells that follow the camera in the sea tile's plane:
// 0.25 m (64 m across), 1 m (256 m) and 16 m (4 km). Each window is stepped EXACTLY in Fourier space (Tessendorf's eWave,
// 'eWave: Using an Exponential Solver on the iWave Problem'): with w(k)^2 = g k + (sigma/rho) k^3, over a step dt
//     h'   =  cos(w dt) h   + (k / w) sin(w dt) phi
//     phi' =  cos(w dt) phi - (g / w) sin(w dt) h
// so every wavelength runs at its own speed (long waves faster, as at sea), for any dt, without a stability limit. That is what
// makes a moving body's wake come out as a Kelvin wake (19.47 degrees, narrowing at high Froude numbers: Rabaud & Moisy 2013) by
// itself, instead of being painted.
//
// WHAT MOVES IT. 'Stamps' (WakeStamp, up to MaxStamps a frame, built on the CPU by GpuWakeSources): rounded rectangles in the plane,
//   - a pressure on the surface, as the depth of water it holds down (a hull's draft, a thruster's jet: p / (rho g)), applied as
//     the impulse it gives the potential, phi -= g s dt (the forcing term of the linearised Bernoulli equation, split from the step);
//   - an impulse to the height (m, once: a body entering or leaving the water, a splash's cavity);
//   - foam (per second, into the short-lived whitecap channel and the long-lived wake channel).
// A stamp too small for a window's cells is widened to them with its depth scaled down by the same area, so every window gets
// the same volume and none aliases it.
//
// THE WINDOWS. Each frame each window is re-centred on the stamps (GpuWater.WakeAnchor: the hulls and the jets), by whole cells.
// With no stamps the last centre is kept, so a camera move does not slide the field off. The state is read shifted (W_Prep), and
// what comes in at the edge is still water. A sponge (the outer 16 cells) damps waves out instead of wrapping them round. The render
// (GpuShader HW_WakeAt) reads the finest window that covers a point, blending into the next over its outer eighth.
//
// TWO OF THE FOUR WAKE STRUCTURES (Mou et al. 2024, Sensors 24(20):6708, their fig. 1, after the classical split). The Kelvin wake
// is not painted. Dispersion builds it: longer waves run faster and make the wider, more widely spaced V, shorter waves the narrow
// close feathers, and the sum is the 19.47 degree envelope with transverse arcs inside it (MinutePhysics, "The fascinating physics
// of boat wakes"). The turbulent wake, the wash, is the other one: foam left in the water behind the stern, not under the hull.
// The narrow V is the bright edge of that wash and of the divergent crests, not a third stamp. An internal-wave wake needs a
// density step under the surface, which this sea does not have, so it is not drawn.
//
// FOAM. Bow foam, turbulent stern wash and breaking gravity-wave crests have separate coverage.
// Crests leave a residue that decays with local wave period and weather. Wash keeps its source's eddy turnover
// rate and spreads and decays with the current wind and waves.
//
// THE ENGINE. The compute runs on the water's own render context (the deferred one the water draws on), before the water's
// draws. The compute stage's state the engine caches (MyComputeStage) is read from the context first and put back after, so the
// engine's cache stays true. Test: test/wakecheck.sh (the game's compiler, a real D3D11 device): dispersion, the Kelvin angle,
// stability, volume, the shift.
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using SharpDX;
using SharpDX.Direct3D11;
using DxDevice = SharpDX.Direct3D11.Device;
using DxBuffer = SharpDX.Direct3D11.Buffer;
using Vector2D = VRageMath.Vector2D;
using Vector3D = VRageMath.Vector3D;
using Vector4 = VRageMath.Vector4;

namespace HopelessWater
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct WakeStamp
    {
        internal const float AttachedBow = -1; // C.W tag. B.W then carries local elevation.
        internal Vector4 A;     // xy the centre in the tile's plane (m); z half-length (m); w half-width (m)
        internal Vector4 B;     // xy the length's direction (unit); z the depth held down (m of water, p / rho g; negative lifts); w the height impulse (m, this step)
        internal Vector4 C;     // x bow foam per s, y target wash cover, z edge softness, w wash decay rate or attached-bow tag
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct WakeHull
    {
        internal Vector4 A; // plane centre and half extents
        internal Vector4 B; // direction and the width of the feather at the edge

        internal static WakeHull At(WaterLake lake, Vector3D at, Vector3D axis, double halfLength, double halfBeam)
        {
            var p = lake.Plane(at);
            var grid = lake.Sheet.Grid;
            var direction = new Vector2D(Vector3D.Dot(axis, grid.E1), Vector3D.Dot(axis, grid.E2));
            double length = direction.Length();
            if (length > 1e-6) direction /= length;
            else direction = new Vector2D(1, 0);
            return new WakeHull
            {
                A = new Vector4((float)p.X, (float)p.Y, (float)halfLength, (float)halfBeam),
                B = new Vector4((float)direction.X, (float)direction.Y, (float)Math.Min(0.65, Math.Max(0.20, halfBeam * 0.15)), 0)
            };
        }

        internal double Open(Vector2D p)
        {
            double x = p.X - A.X, y = p.Y - A.Y;
            double d = Math.Max(Math.Abs(x * B.X + y * B.Y) - A.Z, Math.Abs(y * B.X - x * B.Y) - A.W);
            double u = Math.Max(0, Math.Min(1, d / Math.Max(0.001, B.Z)));
            return u * u * (3 - 2 * u);
        }
    }

    internal static class GpuWake
    {
        internal const int N = 256, Levels = 3, MaxStamps = 512, MaxHulls = 12;
        const int StepFloats = 4 * (3 * Levels + 3);
        internal const int HullDrawAt = 4 * (Levels + 3);

        const string HullType = "struct WakeHull { float4 a; float4 b; };\n";
        const string HullOpen = @"
float W_HullBoundary(float2 p, uint count, out float clearance)
{
    float open = 1;
    clearance = 1e6;
    [loop] for (uint h = 0; h < count; h++)
    {
        WakeHull ship = W_Hulls[h];
        float2 d = p - ship.a.xy;
        float2 local = float2(dot(d, ship.b.xy), dot(d, float2(-ship.b.y, ship.b.x)));
        float2 edge = abs(local) - ship.a.zw;
        float distance = max(edge.x, edge.y);
        clearance = min(clearance, distance);
        open = min(open, smoothstep(0, ship.b.z, distance));
    }
    return open;
}
float W_HullOpen(float2 p, uint count)
{
    float clearance;
    return W_HullBoundary(p, count, clearance);
}
";
        internal static readonly float[] Dx = { 0.25f, 1f, 16f };
        internal const float Sponge = 16f;                          // cells of the edge that damp

        // Eddy turnover rate of recently aerated water, in inverse seconds.
        // Larger wetted sections stir larger eddies. Speed increases mixing.
        // The compute step adds the current wind and sea-state contribution.
        internal static double WashDecay(double halfBeam, double draft, double speed)
        {
            return (0.10 + 0.012 * Math.Max(0, speed)) / Math.Max(0.30, halfBeam + draft);
        }
        internal static readonly string[] Entries = { "W_Prep", "W_FwdRows", "W_FwdCols", "W_Prop", "W_InvRows", "W_InvCols", "W_Post" };

        internal const string Source = @"
// HW_WAKE: the interaction field's simulation (GpuWake.cs). Generated -- do not edit.
#define WN 256
#define WL 3
struct WakeStamp { float4 a; float4 b; float4 c; };
cbuffer W_Cb : register(b0)
{
    float4 W_Lv[WL];      // per window: x dx (m), y the window's corner in the plane, x (m), z the corner, y (m), w 1: start empty
    int4   W_Sh[WL];      // per window: xy the shift since the last step (cells: the new corner - the old)
    float4 W_P;           // x dt (s), y g, z stamps, w sigma / rho (m3 s-2)
    float4 W_F;           // x wind speed (m/s), y significant wave height (m), z sponge width (cells)
    float4 W_D[WL];       // 2026-10-25 per window, its water-depth mask (GpuWakeDepth): xy the mask's corner (plane m), z its texel (m), w 1: there
    float4 W_H;           // x hull count, y representative depth, z attached bow active
};
struct WakeState
{
    float4 surface; // h, phi, direct bow/jet foam, stern wash
    float4 foam;    // wash cover times eddy decay rate, crest residue, residue times its decay rate, attached bow height (m)
};
StructuredBuffer<WakeState> W_Old : register(t0);
StructuredBuffer<WakeStamp> W_Stamps : register(t1);
StructuredBuffer<float> W_Depth : register(t2);        // WL masks of WM x WM: the water's depth (m; under 0: no water -- land)
" + HullType + @"
StructuredBuffer<WakeHull> W_Hulls : register(t3);
" + HullOpen + @"
#define WM 32
RWStructuredBuffer<WakeState> W_S : register(u0);
RWStructuredBuffer<float2> W_Z : register(u1);        // h + i phi, then its transform
RWStructuredBuffer<float2> W_Z2 : register(u2);       // the stepped transform, then h' + i phi'
RWTexture2DArray<float4> W_Out : register(u3);        // for the water's draw: h, dh/dx, dh/dy (plane axes), foam

static const float W_PI = 3.14159265358979;

uint W_Ix(uint l, uint i, uint j) { return (l * WN + j) * WN + i; }

// last step's foam on the next-finer window, averaged across this cell. False when this cell is outside that window.
bool W_FromFiner(uint l, float2 p, out float2 surface, out float3 foam)
{
    surface = 0;
    foam = 0;
    if (l == 0) return false;
    uint f = l - 1;
    if (W_Lv[f].w > 0.5) return false;
    float dxf = W_Lv[f].x;
    float2 origin = W_Lv[f].yz - float2(W_Sh[f].x, W_Sh[f].y) * dxf;
    float n = 0;
    [unroll] for (int a = 0; a < 4; a++)
    {
        float2 o = float2((a & 1) != 0 ? 0.25 : -0.25, (a & 2) != 0 ? 0.25 : -0.25) * W_Lv[l].x;
        float2 q = (p + o - origin) / dxf - 0.5;
        int ix = (int)floor(q.x), iy = (int)floor(q.y);
        if (ix >= 0 && iy >= 0 && ix < WN && iy < WN)
        {
            WakeState fine = W_Old[W_Ix(f, (uint)ix, (uint)iy)];
            surface += fine.surface.zw;
            foam += fine.foam.xyz;
            n += 1;
        }
    }
    if (n < 1) return false;
    surface /= n;
    foam /= n;
    return true;
}

// a stamp's shape at plane point p, widened to the window's cells: returns the weight (0..1); scale: the area kept
float W_Shape(WakeStamp s, float2 p, float dx, out float scale)
{
    float hl0 = max(s.a.z, 1e-3), hw0 = max(s.a.w, 1e-3);
    float hl = max(hl0, 1.5 * dx), hw = max(hw0, 1.5 * dx);
    scale = (hl0 * hw0) / (hl * hw);
    float2 d = p - s.a.xy;
    float2 ax = s.b.xy, sd = float2(-ax.y, ax.x);
    float2 q = abs(float2(dot(d, ax) / hl, dot(d, sd) / hw));
    // a rounded rectangle: flat inside, a smooth edge (soft: the share of the half-size that falls off; at least a cell)
    float soft = clamp(s.c.z, 0.05, 1.0);
    float2 e = saturate((q - (1 - soft)) / soft);
    float r = length(max(e, 0));
    float w = 1 - smoothstep(0, 1, r);
    return (q.x > 1 || q.y > 1) ? 0 : w;
}

void W_Prep(uint3 id : SV_DispatchThreadID)
{
    uint l = id.z, i = id.x, j = id.y;
    float dx = W_Lv[l].x, dt = W_P.x, g = W_P.y;
    float2 p = W_Lv[l].yz + (float2(i, j) + 0.5) * dx;
    int2 src = int2(i, j) + W_Sh[l].xy;
    float4 st = 0;
    float3 foam = 0;
    float attached = 0;
    uint n = (uint)W_P.z;
    // Semi-Lagrangian radial outwash + tangential swirl from active thruster downwash stamps (depth > 0.05 & washDecay >= 0.35):
    // blows thruster foam radially outward and swirls collision saddles between adjacent thrusters so no static discs form.
    float2 jetOut = 0;
    float2 jetSwirl = 0;
    float jetHeat = 0;
    if (l < 2)
    {
        for (uint kj = 0; kj < n; kj++)
        {
            WakeStamp sj = W_Stamps[kj];
            if (sj.b.z <= 0.05 || sj.c.w < 0.35) continue;
            float2 relJ = p - sj.a.xy;
            float rJ = length(relJ);
            float radJ = max(max(sj.a.z, sj.a.w), 1.5 * dx);
            if (rJ > 0.05 && rJ < radJ * 2.8)
            {
                float uR = rJ / radJ;
                float env = smoothstep(0.05, 0.45, uR) * (1.0 - smoothstep(1.35, 2.80, uR));
                float spd = min(5.5, 2.2 * sqrt(sj.b.z)) * env;
                float2 radDir = relJ / rJ;
                jetOut += radDir * spd;
                jetSwirl += float2(-radDir.y, radDir.x) * (0.28 * spd);
                jetHeat += spd;
            }
        }
        if (jetHeat > 0.1)
        {
            float cancel = saturate(1.0 - length(jetOut) / max(jetHeat, 1e-4));
            jetOut += jetSwirl * (0.45 + 1.35 * cancel);
        }
    }
    if (W_Lv[l].w < 0.5 && all(src >= 0) && all(src < WN))
    {
        WakeState prev = W_Old[W_Ix(l, src.x, src.y)];
        st = prev.surface;
        foam = prev.foam.xyz;
        if (l < 2 && dot(jetOut, jetOut) > 1e-4)
        {
            float2 adv = clamp(float2(src) - jetOut * (dt / dx), float2(0.0, 0.0), float2(WN - 1.001, WN - 1.001));
            int2 a0 = (int2)floor(adv);
            float2 af = adv - (float2)a0;
            int2 a1 = min(a0 + int2(1, 1), int2(WN - 1, WN - 1));
            WakeState w00 = W_Old[W_Ix(l, (uint)a0.x, (uint)a0.y)];
            WakeState w10 = W_Old[W_Ix(l, (uint)a1.x, (uint)a0.y)];
            WakeState w01 = W_Old[W_Ix(l, (uint)a0.x, (uint)a1.y)];
            WakeState w11 = W_Old[W_Ix(l, (uint)a1.x, (uint)a1.y)];
            st.zw = lerp(lerp(w00.surface.zw, w10.surface.zw, af.x), lerp(w01.surface.zw, w11.surface.zw, af.x), af.y);
            foam = lerp(lerp(w00.foam.xyz, w10.foam.xyz, af.x), lerp(w01.foam.xyz, w11.foam.xyz, af.x), af.y);
            if (jetHeat > 0.1)
            {
                float saddle = saturate(1.0 - length(jetOut) / max(jetHeat, 1e-4));
                st.zw *= exp(-dt * (0.20 + 0.55 * saddle));
            }
        }
        else if (l < 2 && all(src > 0) && all(src < WN - 1))
        {
            WakeState left = W_Old[W_Ix(l, src.x - 1, src.y)];
            WakeState right = W_Old[W_Ix(l, src.x + 1, src.y)];
            WakeState down = W_Old[W_Ix(l, src.x, src.y - 1)];
            WakeState up = W_Old[W_Ix(l, src.x, src.y + 1)];
            float diffusion = min(0.2, (0.12 + .005 * W_F.x + .02 * W_F.y) * dt / (dx * dx));
            st.zw = max(0, st.zw + diffusion * (left.surface.zw + right.surface.zw + down.surface.zw + up.surface.zw - 4 * st.zw));
            foam = max(0, foam + diffusion * (left.foam.xyz + right.foam.xyz + down.foam.xyz + up.foam.xyz - 4 * foam));
        }
    }
    // where the finer window covered this cell last step, its foam is the truth. The coarse
    // cell keeps that copy after the camera moves on, instead of a second, fatter stamp.
    float2 finer = 0;
    float3 fineFoam = 0;
    bool covered = false;
    [branch] if (l == 1) covered = W_FromFiner(l, p, finer, fineFoam);
    if (covered)
    {
        // Keep the decay rate with the cover it belongs to when crossing a window seam.
        st.z = max(st.z, finer.x);
        if (finer.y > st.w) { st.w = finer.y; foam.x = fineFoam.x; }
        if (fineFoam.y > foam.y) foam.yz = fineFoam.yz;
    }
    float hullOpen = l < 2 ? W_HullOpen(p, (uint)W_H.x) : 1;
    for (uint k = 0; k < n; k++)
    {
        WakeStamp s = W_Stamps[k];
        float scale, w = W_Shape(s, p, dx, scale);
        if (w <= 0) continue;
        st.y -= g * s.b.z * w * scale * dt;                  // the pressure: phi_t = -g (h + p / rho g)
        if (s.c.w == -1) attached += s.b.w * w * scale;      // attached bow rise follows this stamp
        else st.x += s.b.w * w * scale;                     // the height impulse
        bool isJet = s.b.z > 0.05 && s.c.w >= 0.35;
        float jetRing = 1.0;
        if (isJet)
        {
            float2 dj = p - s.a.xy;
            float2 axj = s.b.xy, sdj = float2(-axj.y, axj.x);
            float hlj = max(s.a.z, 1.5 * dx), hwj = max(s.a.w, 1.5 * dx);
            float qR = length(float2(dot(dj, axj) / hlj, dot(dj, sdj) / hwj));
            // Hollow the pressurized crater eye and deposit turbulent foam around the plunging rim so outwash carries it outward.
            jetRing = smoothstep(0.28, 0.70, qR);
        }
        if (l < 2 && !covered)
        {
            float zCap = isJet ? 0.56 : 1.0;
            st.z += max(0.0, zCap - saturate(st.z)) * saturate(s.c.x * w * jetRing * scale * dt);
        }
        // The long channel approaches the stamp's own cover (c.y, 0..1) and never climbs past it.
        // Pulling every cell toward a solid line made one white sheet. A coarser window used to
        // widen that stamp to its cell, so the 64 m window sat in the trail as a brighter square.
        // Foam is deposited at the stamp's real size. Where the finer window covers a coarse cell,
        // the copy above is the foam; the coarse cell only deposits outside that window.
        if (l < 2 && !covered && s.c.y * jetRing > st.w)
        {
            float scaleF, wF = W_Shape(s, p, 0.25, scaleF);
            float cap = saturate(s.c.y * jetRing);
            float rise = saturate(dt * 2.0) * wF * saturate(scaleF);
            float added = (cap - st.w) * rise;
            st.w += added;
            float rate = s.c.w > 0 ? s.c.w : 0.15 / max(.3, s.a.w);
            foam.x += rate * added;
        }
    }
    // The spectral solver needs a continuous height and potential field.
    // Clip foam here and apply the hull to the surface at sampling time.
    st.zw *= hullOpen;
    WakeState prepared;
    prepared.surface = st;
    prepared.foam = float4(foam * hullOpen, attached);
    W_S[W_Ix(l, i, j)] = prepared;
    W_Z[W_Ix(l, i, j)] = st.xy;
}

// one 256-point line of a 2D transform, Stockham radix 2 in shared memory (natural order in and out); sign -1 forward, +1 back
groupshared float2 W_Line[2][WN];
float2 W_Mul(float2 a, float2 b) { return float2(a.x * b.x - a.y * b.y, a.x * b.y + a.y * b.x); }
void W_Fft(uint t, float sgn)
{
    uint from = 0;
    [unroll] for (uint ns = 1; ns < WN; ns <<= 1)
    {
        float2 a = W_Line[from][t], b = W_Line[from][t + WN / 2];
        uint k = t & (ns - 1);
        float ang = sgn * W_PI * (float)k / (float)ns;
        float sn, cs; sincos(ang, sn, cs);
        b = W_Mul(b, float2(cs, sn));
        uint o = ((t / ns) * ns * 2) + k;
        W_Line[1 - from][o] = a + b;
        W_Line[1 - from][o + ns] = a - b;
        GroupMemoryBarrierWithGroupSync();
        from = 1 - from;
    }
    // 8 stages: the result is back in W_Line[0]
}

void W_FwdRows(uint3 gt : SV_GroupThreadID, uint3 g : SV_GroupID)
{
    uint t = gt.x, j = g.x, l = g.z;
    W_Line[0][t] = W_Z[W_Ix(l, t, j)]; W_Line[0][t + 128] = W_Z[W_Ix(l, t + 128, j)];
    GroupMemoryBarrierWithGroupSync();
    W_Fft(t, -1);
    W_Z[W_Ix(l, t, j)] = W_Line[0][t]; W_Z[W_Ix(l, t + 128, j)] = W_Line[0][t + 128];
}
void W_FwdCols(uint3 gt : SV_GroupThreadID, uint3 g : SV_GroupID)
{
    uint t = gt.x, i = g.x, l = g.z;
    W_Line[0][t] = W_Z[W_Ix(l, i, t)]; W_Line[0][t + 128] = W_Z[W_Ix(l, i, t + 128)];
    GroupMemoryBarrierWithGroupSync();
    W_Fft(t, -1);
    W_Z[W_Ix(l, i, t)] = W_Line[0][t]; W_Z[W_Ix(l, i, t + 128)] = W_Line[0][t + 128];
}
void W_InvRows(uint3 gt : SV_GroupThreadID, uint3 g : SV_GroupID)
{
    uint t = gt.x, j = g.x, l = g.z;
    W_Line[0][t] = W_Z2[W_Ix(l, t, j)]; W_Line[0][t + 128] = W_Z2[W_Ix(l, t + 128, j)];
    GroupMemoryBarrierWithGroupSync();
    W_Fft(t, 1);
    W_Z2[W_Ix(l, t, j)] = W_Line[0][t] / WN; W_Z2[W_Ix(l, t + 128, j)] = W_Line[0][t + 128] / WN;
}
void W_InvCols(uint3 gt : SV_GroupThreadID, uint3 g : SV_GroupID)
{
    uint t = gt.x, i = g.x, l = g.z;
    W_Line[0][t] = W_Z2[W_Ix(l, i, t)]; W_Line[0][t + 128] = W_Z2[W_Ix(l, i, t + 128)];
    GroupMemoryBarrierWithGroupSync();
    W_Fft(t, 1);
    W_Z2[W_Ix(l, i, t)] = W_Line[0][t] / WN; W_Z2[W_Ix(l, i, t + 128)] = W_Line[0][t + 128] / WN;
}

// the exact step in Fourier space: Z = FFT(h + i phi) holds both real fields' transforms -- H(k) = (Z(k) + conj Z(-k)) / 2,
// Phi(k) = (Z(k) - conj Z(-k)) / 2i -- each stepped by its own frequency, and packed back the same way
void W_Prop(uint3 id : SV_DispatchThreadID)
{
    uint l = id.z, i = id.x, j = id.y;
    uint mi = (WN - i) & (WN - 1), mj = (WN - j) & (WN - 1);
    float2 z = W_Z[W_Ix(l, i, j)], zm = W_Z[W_Ix(l, mi, mj)];
    float2 zc = float2(zm.x, -zm.y);
    float2 H = 0.5 * (z + zc);
    float2 Pd = 0.5 * (z - zc);                     // = i Phi
    float2 P = float2(Pd.y, -Pd.x);                 // Phi
    float dx = W_Lv[l].x, dt = W_P.x, g = W_P.y;
    float kx = (float)((int)i - (i >= WN / 2 ? WN : 0)) * 2 * W_PI / (WN * dx);
    float ky = (float)((int)j - (j >= WN / 2 ? WN : 0)) * 2 * W_PI / (WN * dx);
    float k = sqrt(kx * kx + ky * ky);
    // At kh >= 10 this is deep-water to float precision. Clamp the
    // intrinsic's argument before the shader compiler expands its exponential.
    float verticalK = W_H.y > 0 ? k * tanh(min(10, k * W_H.y)) : k;
    float restoring = g + W_P.w * k * k;
    float w = sqrt(restoring * verticalK);
    float2 H2 = H, P2 = 0;                          // k = 0: the mean height stays, the potential's constant is dropped
    if (k > 0)
    {
        float sn, cs; sincos(w * dt, sn, cs);
        H2 = cs * H + (verticalK / w) * sn * P;
        P2 = cs * P - (restoring / w) * sn * H;
        // only the shortest waves of a window, under four cells, lose energy. The block spikes are gone, so this is a slow
        // leak (CHOSEN: an e-fold of about 3 s at the Nyquist limit), not a wipe of the near-field feathers.
        float kn = k * dx / W_PI;
        // Wake energy dissipates as the field disperses; shorter ripples die
        // sooner. This damping is only for the boat and interaction field.
        float weatherMix = .0012 * W_F.x + .007 * W_F.y;
        float dissipation = .047 + weatherMix + .185 * smoothstep(.20, 1.8, k);
        float damp = exp(-dt * (dissipation + 0.35 * saturate((kn - 0.5) * 2) * saturate((kn - 0.5) * 2)));
        H2 *= damp; P2 *= damp;
    }
    W_Z2[W_Ix(l, i, j)] = H2 + float2(-P2.y, P2.x);     // H' + i Phi'
}

float W_CrestHeight(uint l, uint i, uint j)
{
    uint ix = W_Ix(l, i, j);
    return W_Z2[ix].x + (W_H.z > 0.5 ? W_S[ix].foam.w : 0);
}

void W_Post(uint3 id : SV_DispatchThreadID)
{
    uint l = id.z, i = id.x, j = id.y;
    float dx = W_Lv[l].x, dt = W_P.x;
    WakeState state = W_S[W_Ix(l, i, j)];
    float4 st = state.surface;
    float3 foam = state.foam.xyz;
    float2 z = W_Z2[W_Ix(l, i, j)];
    // the sponge: waves are taken out over the outer cells instead of wrapping round the window
    float edge = min(min(i, WN - 1 - i), min(j, WN - 1 - j));
    float sp = saturate(1 - edge / W_F.z);
    float keep = exp(-dt * 6.0 * sp * sp);
    // 2026-10-25 THE SHORE (as No Man's Sky damps its dynamic waves by the water's depth): on land the waves are gone at once, and in
    // water shallower than four cells (2 m at least) they lose their energy as they break and drag on the bottom -- they no longer
    // run through the land into the next lake. CHOSEN: 4 a second on land and at the waterline, rising as the square. No mask: no change.
    if (W_D[l].w > 0.5)
    {
        float2 pw = W_Lv[l].yz + (float2(i, j) + 0.5) * dx;
        float2 u = (pw - W_D[l].xy) / W_D[l].z - 0.5;
        if (all(u >= 0) && all(u <= WM - 1))
        {
            int2 u0 = min((int2)floor(u), WM - 2); float2 f = u - u0;
            uint b = l * WM * WM;
            float d00 = W_Depth[b + u0.y * WM + u0.x], d10 = W_Depth[b + u0.y * WM + u0.x + 1];
            float d01 = W_Depth[b + (u0.y + 1) * WM + u0.x], d11 = W_Depth[b + (u0.y + 1) * WM + u0.x + 1];
            float d = lerp(lerp(d00, d10, f.x), lerp(d01, d11, f.x), f.y);
            // a smooth rise, not a step: an absorber that switches on at once reflects the waves back like a wall (measured: 18 % of
            // the energy came back off a step to 30 a second)
            float dd = max(2.0, 4.0 * dx);
            float s = saturate(1 - d / dd);
            keep *= exp(-dt * 4.0 * s * s);
        }
    }
    float2 plane = W_Lv[l].yz + (float2(i, j) + 0.5) * dx;
    float clearance = 1e6;
    float hullOpen = l < 2 ? W_HullBoundary(plane, (uint)W_H.x, clearance) : 1;
    float ownHeight = z.x + state.foam.w;
    float h = ownHeight * keep, phi = z.y * keep;
    // the slope (centred differences of the new heights; one-sided at the window's edge)
    uint il = i > 0 ? i - 1 : i, ir = i < WN - 1 ? i + 1 : i, jd = j > 0 ? j - 1 : j, ju = j < WN - 1 ? j + 1 : j;
    float left = W_Z2[W_Ix(l, il, j)].x, right = W_Z2[W_Ix(l, ir, j)].x;
    float down = W_Z2[W_Ix(l, i, jd)].x, up = W_Z2[W_Ix(l, i, ju)].x;
    [branch] if (W_H.z > 0.5)
    {
        left += W_S[W_Ix(l, il, j)].foam.w;
        right += W_S[W_Ix(l, ir, j)].foam.w;
        down += W_S[W_Ix(l, i, jd)].foam.w;
        up += W_S[W_Ix(l, i, ju)].foam.w;
    }
    float sx = (right - left) * keep / ((ir - il) * dx);
    float sy = (up - down) * keep / ((ju - jd) * dx);

    float fw = 0, fk = 0, crest = 0;
    if (l < 2 && hullOpen > 0)
    {
        float mixing = .006 * W_F.x + .035 * W_F.y;
        float bowTau = lerp(1.5, 6.0, saturate(st.z));
        float cellRate = st.w > 1e-4 ? (foam.x / st.w) : 0.0;
        float bowRate = max(1 / bowTau, cellRate * 0.90);
        fw = saturate(st.z * exp(-dt * (bowRate + mixing))) * hullOpen;
        float washKeep = exp(-dt * (foam.x / max(st.w, .00001) + mixing)) * hullOpen;
        fk = saturate(st.w * washKeep);
        foam.x *= washKeep;

        // Foam uses a two-cell curvature stencil to reject alternating
        // rows from the moving grid. The drawn height and slopes above
        // keep their one-cell stencil.
        uint fi0 = i > 1 ? i - 2 : 0, fi1 = min(i + 2, WN - 1);
        uint fj0 = j > 1 ? j - 2 : 0, fj1 = min(j + 2, WN - 1);
        float fl = W_CrestHeight(l, fi0, j), fr = W_CrestHeight(l, fi1, j);
        float fd = W_CrestHeight(l, i, fj0), fu = W_CrestHeight(l, i, fj1);
        float hPos = max(0, h);
        float curvature = max(0, (4 * ownHeight - fl - fr - fd - fu) * keep / (4 * dx * dx));
        float steep2 = hPos * curvature;
        float k = sqrt(curvature / max(hPos, .001));
        float crown = sqrt(steep2 / max(steep2 + sx * sx + sy * sy, 1e-8));
        // The interaction field carries the resolved gravity wave, with
        // the smaller breaking rollers represented by this coverage.
        float resolved = (1 - smoothstep(1.0, 1.8, dx * k))
                       * smoothstep(0.5 * dx, 2.0 * dx, clearance);
        float front = smoothstep(.42, .90, crown) * resolved;
        float active = smoothstep(.06, .19, sqrt(steep2)) * front;
        // A breaking crest leaves a small amount of foam at that position.
        // Its turnover follows the local wave period, with faster erosion
        // in mixed water. Carry the rate with the foam after the crest moves on.
        float period = 2 * W_PI / sqrt(W_P.y * max(k, .02));
        float residualKeep = exp(-dt * (foam.z / max(foam.y, .00001) + 2 * mixing)) * hullOpen;
        foam.yz *= residualKeep;
        float added = (1 - saturate(foam.y)) * active * (1 - exp(-3 * dt / period));
        foam.y += added;
        foam.z += added / (period * lerp(.45, 1.25, saturate(foam.y)));
        crest = saturate(max(.97 * active, .55 * foam.y));
    }
    else foam = 0;

    // Only the radiated part is transported to the next step. The attached
    // part stays available for neighboring slope reads during this dispatch.
    W_S[W_Ix(l, i, j)].surface = float4(z.x * keep, phi, fw, fk);
    W_S[W_Ix(l, i, j)].foam.xyz = foam;
    // Three 8-bit coverages in one exactly representable float. Unpack each
    // texel before filtering, as with the former two-channel encoding.
    float packed = floor(fk * 255) + 256 * round(fw * 255) + 65536 * round(crest * 255);
    W_Out[uint3(i, j, l)] = float4(h, sx, sy, packed);
}

// the engine compiles one entry a file (__compute_shader); W_E picks which (GpuWake.Entries)
#if W_E == 0
[numthreads(16, 16, 1)] void __compute_shader(uint3 id : SV_DispatchThreadID) { W_Prep(id); }
#elif W_E == 1
[numthreads(128, 1, 1)] void __compute_shader(uint3 gt : SV_GroupThreadID, uint3 g : SV_GroupID) { W_FwdRows(gt, g); }
#elif W_E == 2
[numthreads(128, 1, 1)] void __compute_shader(uint3 gt : SV_GroupThreadID, uint3 g : SV_GroupID) { W_FwdCols(gt, g); }
#elif W_E == 3
[numthreads(16, 16, 1)] void __compute_shader(uint3 id : SV_DispatchThreadID) { W_Prop(id); }
#elif W_E == 4
[numthreads(128, 1, 1)] void __compute_shader(uint3 gt : SV_GroupThreadID, uint3 g : SV_GroupID) { W_InvRows(gt, g); }
#elif W_E == 5
[numthreads(128, 1, 1)] void __compute_shader(uint3 gt : SV_GroupThreadID, uint3 g : SV_GroupID) { W_InvCols(gt, g); }
#elif W_E == 6
[numthreads(16, 16, 1)] void __compute_shader(uint3 id : SV_DispatchThreadID) { W_Post(id); }
#endif
";

        // ------------------------------------------------------------------ the engine side
        static ComputeShader[] _cs;
        static DxBuffer _sA, _sB, _z, _z2, _stamps, _hulls, _cb;
        static ShaderResourceView _sASrv, _sBSrv, _stampSrv, _hullSrv, _outSrv;
        internal static ShaderResourceView HullField { get { return _hullSrv; } }
        static DxBuffer _depth; static ShaderResourceView _depthSrv; static int _depthSerial = -1; static float[] _depthMeta;
        static UnorderedAccessView _sAUav, _sBUav, _zUav, _z2Uav, _outUav;
        static Texture2D _out;
        static bool _aIsCur = true, _tried;
        internal static string Fault;
        internal static bool Ready;
        static readonly int[,] _corner = new int[Levels, 2];
        static readonly int[,] _stepCorner = new int[Levels, 2], _stepShift = new int[Levels, 2];
        static readonly float[] _cbBuf = new float[StepFloats];
        static bool _empty = true;
        static float _aftX, _aftY;
        internal static double Steps;
        static readonly WakeStamp[] _stampBuf = new WakeStamp[MaxStamps];
        static readonly WakeHull[] _hullBuf = new WakeHull[MaxHulls];

        // ---- 2026-10-24 THE FIELD ON THE CPU (for Hopeless Hydro's own water, which draws the near water in its region, and for
        // probes): the render texture copied to a staging texture after every other step on the water's context, mapped on the
        // immediate context a frame or two later without waiting (GpuTimer's frame callback), and published as a snapshot.
        internal sealed class Snap { internal float[] Data = new float[N * N * Levels * 4]; internal double[] Corner = new double[Levels * 2]; internal WaterLake Lake; internal double Time; internal List<WakeHull> Hulls; }
        static Texture2D[] _stage; static Snap[] _stageMeta; static bool[] _stagePending; static int _stageNext, _copyTick;
        static volatile Snap _snap;
        internal static Snap Latest { get { return _snap; } }
        internal static int Readbacks;
        static WaterLake _stepLake; static double _stepTime;

        /// <summary>The field for the water's draw (t48), or null.</summary>
        internal static ShaderResourceView Field { get { return Ready ? _outSrv : null; } }

        internal static void DropDeviceGpu()
        {
            Ready = _tried = false;
            GpuWater.DropAll(_cs);
            GpuWater.DropAll(_stage);
            _stage = null;
            _stageMeta = null;
            _stagePending = null;
            _snap = null;
            _depthSerial = -1;
            _depthMeta = null;
            _empty = _aIsCur = true;
            GpuWater.Drop(ref _sASrv); GpuWater.Drop(ref _sBSrv);
            GpuWater.Drop(ref _stampSrv); GpuWater.Drop(ref _hullSrv);
            GpuWater.Drop(ref _outSrv); GpuWater.Drop(ref _depthSrv);
            GpuWater.Drop(ref _sAUav); GpuWater.Drop(ref _sBUav);
            GpuWater.Drop(ref _zUav); GpuWater.Drop(ref _z2Uav); GpuWater.Drop(ref _outUav);
            GpuWater.Drop(ref _sA); GpuWater.Drop(ref _sB);
            GpuWater.Drop(ref _z); GpuWater.Drop(ref _z2);
            GpuWater.Drop(ref _stamps); GpuWater.Drop(ref _hulls);
            GpuWater.Drop(ref _cb); GpuWater.Drop(ref _depth); GpuWater.Drop(ref _out);
        }
        /// <summary>For the draw's b13: per window xy its corner (m), z dx, w 1 / (N dx); then (on, N, 0, 0).</summary>
        internal static readonly float[] RenderCb = new float[HullDrawAt + 4];   // + 2026-11-08 the near-shore window (GpuSurf): HW_NhL, HW_NhOn
        internal const int SurfCbAt = 4 * (Levels + 1);

        internal static bool Ensure(DxDevice dev, Func<string, int, byte[]> compile)
        {
            if (Ready) return true;
            if (_tried) return false;
            _tried = true;
            try
            {
                _cs = new ComputeShader[Entries.Length];
                for (int e = 0; e < Entries.Length; e++)
                {
                    var b = compile(Entries[e], e);
                    if (b == null) { Fault = "the wake simulation's " + Entries[e] + " did not compile"; Log.Line("gpu water: wakes OFF -- " + Fault); return false; }
                    _cs[e] = new ComputeShader(dev, b);
                }
                int cells = N * N * Levels;
                Func<int, DxBuffer> sb = stride => new DxBuffer(dev, new BufferDescription { SizeInBytes = cells * stride, Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource | BindFlags.UnorderedAccess, OptionFlags = ResourceOptionFlags.BufferStructured, StructureByteStride = stride });
                _sA = sb(32); _sB = sb(32); _z = sb(8); _z2 = sb(8);
                _sASrv = new ShaderResourceView(dev, _sA); _sBSrv = new ShaderResourceView(dev, _sB);
                _sAUav = new UnorderedAccessView(dev, _sA); _sBUav = new UnorderedAccessView(dev, _sB);
                _zUav = new UnorderedAccessView(dev, _z); _z2Uav = new UnorderedAccessView(dev, _z2);
                int ss = Marshal.SizeOf(typeof(WakeStamp));
                _stamps = new DxBuffer(dev, new BufferDescription { SizeInBytes = ss * MaxStamps, Usage = ResourceUsage.Dynamic, BindFlags = BindFlags.ShaderResource, CpuAccessFlags = CpuAccessFlags.Write, OptionFlags = ResourceOptionFlags.BufferStructured, StructureByteStride = ss });
                _stampSrv = new ShaderResourceView(dev, _stamps);
                int hs = Marshal.SizeOf(typeof(WakeHull));
                _hulls = new DxBuffer(dev, new BufferDescription {
                    SizeInBytes = hs * MaxHulls, Usage = ResourceUsage.Dynamic, BindFlags = BindFlags.ShaderResource,
                    CpuAccessFlags = CpuAccessFlags.Write, OptionFlags = ResourceOptionFlags.BufferStructured,
                    StructureByteStride = hs
                });
                _hullSrv = new ShaderResourceView(dev, _hulls);
                // 2026-10-25 the windows' depth masks (GpuWakeDepth), written whole when a new one is published
                _depth = new DxBuffer(dev, new BufferDescription { SizeInBytes = 4 * GpuWakeDepth.M * GpuWakeDepth.M * Levels, Usage = ResourceUsage.Dynamic, BindFlags = BindFlags.ShaderResource, CpuAccessFlags = CpuAccessFlags.Write, OptionFlags = ResourceOptionFlags.BufferStructured, StructureByteStride = 4 });
                _depthSrv = new ShaderResourceView(dev, _depth);
                _cb = new DxBuffer(dev, new BufferDescription { SizeInBytes = StepFloats * 4, Usage = ResourceUsage.Dynamic, BindFlags = BindFlags.ConstantBuffer, CpuAccessFlags = CpuAccessFlags.Write });
                _out = new Texture2D(dev, new Texture2DDescription { Width = N, Height = N, ArraySize = Levels, MipLevels = 1, Format = SharpDX.DXGI.Format.R32G32B32A32_Float, SampleDescription = new SharpDX.DXGI.SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource | BindFlags.UnorderedAccess });
                _outSrv = new ShaderResourceView(dev, _out); _outUav = new UnorderedAccessView(dev, _out);
                _stage = new Texture2D[3]; _stageMeta = new Snap[3]; _stagePending = new bool[3];
                for (int k = 0; k < 3; k++)
                {
                    _stage[k] = new Texture2D(dev, new Texture2DDescription { Width = N, Height = N, ArraySize = Levels, MipLevels = 1, Format = SharpDX.DXGI.Format.R32G32B32A32_Float, SampleDescription = new SharpDX.DXGI.SampleDescription(1, 0), Usage = ResourceUsage.Staging, BindFlags = BindFlags.None, CpuAccessFlags = CpuAccessFlags.Read });
                    _stageMeta[k] = new Snap();
                }
                Ready = true;
                Log.Line("gpu water: wakes on -- the interaction field: " + Levels + " windows of " + N + "^2 (" + Dx[0] + " / " + Dx[1] + " / " + Dx[2] + " m cells), stepped exactly in Fourier space (eWave)");
                return true;
            }
            catch (Exception ex) { Fault = ex.Message; Log.Line("gpu water: wakes OFF -- " + ex); return false; }
        }

        /// <summary>Forget the field (a new sea tile, a new session).</summary>
        internal static void Reset() { _empty = true; }

        /// <summary>The window corners for a camera at plane point (cx, cy): each window centred on it, snapped to its cells.</summary>
        internal static void Corners(double cx, double cy, int[,] into)
        {
            for (int l = 0; l < Levels; l++)
            {
                into[l, 0] = (int)Math.Floor(cx / Dx[l]) - N / 2;
                into[l, 1] = (int)Math.Floor(cy / Dx[l]) - N / 2;
            }
        }

        /// <summary>An int's bits as a float (the constant buffer's int4s), without BitConverter's byte[] allocations.</summary>
        [StructLayout(LayoutKind.Explicit)]
        internal struct IntFloatBits
        {
            [FieldOffset(0)] internal int I;
            [FieldOffset(0)] internal float F;
            internal static float ToFloat(int bits) { IntFloatBits b; b.F = 0; b.I = bits; return b.F; }
        }

        /// <summary>The constant buffer for one step: the windows (corners, shifts), dt, g, the stamps, the foam's decay.</summary>
        internal static float[] StepCb(int[,] corner, int[,] shift, bool empty, float dt, float g, int stamps,
            float[] depthMeta = null, int hulls = 0, float wind = 0, float waveHeight = 0, float waterDepth = 0,
            bool attachedBow = false)
        {
            return StepCbInto(new float[StepFloats], corner, shift, empty, dt, g, stamps, depthMeta, hulls, wind, waveHeight, waterDepth, attachedBow);
        }

        /// <summary>StepCb into a caller-owned StepFloats buffer (cleared first).</summary>
        internal static float[] StepCbInto(float[] c, int[,] corner, int[,] shift, bool empty, float dt, float g, int stamps,
            float[] depthMeta = null, int hulls = 0, float wind = 0, float waveHeight = 0, float waterDepth = 0,
            bool attachedBow = false)
        {
            Array.Clear(c, 0, c.Length);
            c[StepFloats - 4] = Math.Min(hulls, MaxHulls);
            c[StepFloats - 3] = waterDepth;
            c[StepFloats - 2] = attachedBow ? 1 : 0;
            if (depthMeta != null) Array.Copy(depthMeta, 0, c, 4 * (2 * Levels + 2), Math.Min(depthMeta.Length, 4 * Levels));
            for (int l = 0; l < Levels; l++)
            {
                c[4 * l] = Dx[l]; c[4 * l + 1] = corner[l, 0] * Dx[l]; c[4 * l + 2] = corner[l, 1] * Dx[l]; c[4 * l + 3] = empty ? 1 : 0;
                int o = 4 * (Levels + l);
                // int4 in the buffer: the bits of the ints
                c[o] = IntFloatBits.ToFloat(shift[l, 0]); c[o + 1] = IntFloatBits.ToFloat(shift[l, 1]);
            }
            int p = 4 * 2 * Levels;
            c[p] = dt; c[p + 1] = g; c[p + 2] = stamps; c[p + 3] = 7.3e-5f;
            c[p + 4] = wind; c[p + 5] = waveHeight; c[p + 6] = Sponge;
            return c;
        }

        /// <summary>One step of the field, on ctx, for a camera at plane point (cx, cy), with this frame's stamps.</summary>
        internal static void Step(DeviceContext ctx, double cx, double cy, float dt, float g, List<WakeStamp> stamps,
            List<WakeHull> hulls = null)
        {
            if (!Ready || ctx == null) return;
            dt = Math.Max(1e-4f, Math.Min(dt, 0.1f));
            var corner = _stepCorner; Corners(cx, cy, corner);        // render thread only (like _stampBuf, _hullBuf)
            var shift = _stepShift;
            bool empty = _empty;
            // W_Prep preserves the overlapping cells in each level. On a disjoint
            // jump it starts that level empty at the new anchor and applies fresh stamps.
            for (int l = 0; l < Levels; l++)
            {
                shift[l, 0] = corner[l, 0] - _corner[l, 0]; shift[l, 1] = corner[l, 1] - _corner[l, 1];
            }
            int n = Math.Min(stamps == null ? 0 : stamps.Count, MaxStamps);
            bool attachedBow = false;
            for (int i = 0; i < n; i++)
            {
                _stampBuf[i] = stamps[i];
                attachedBow |= stamps[i].C.W == WakeStamp.AttachedBow;
            }
            // 2026-10-25 the depth masks: a newly published set is written to the GPU once; none (or a new plane): no damping
            var mk = GpuWakeDepth.Published;
            if (mk == null || !ReferenceEquals(mk.Key, _stepKey)) _depthMeta = null;
            else if (mk.Serial != _depthSerial && _depth != null)
            {
                var dbx = ctx.MapSubresource(_depth, 0, MapMode.WriteDiscard, SharpDX.Direct3D11.MapFlags.None);
                Utilities.Write(dbx.DataPointer, mk.D, 0, mk.D.Length); ctx.UnmapSubresource(_depth, 0);
                _depthSerial = mk.Serial; _depthMeta = mk.Meta; DepthUploads++;
            }
            int ships = Math.Min(hulls == null ? 0 : hulls.Count, MaxHulls);
            if (ships > 0)
            {
                hulls.CopyTo(0, _hullBuf, 0, ships);
                var hullBox = ctx.MapSubresource(_hulls, 0, MapMode.WriteDiscard, SharpDX.Direct3D11.MapFlags.None);
                try { Utilities.Write(hullBox.DataPointer, _hullBuf, 0, ships); }
                finally { ctx.UnmapSubresource(_hulls, 0); }
            }
            RenderCb[HullDrawAt] = ships;
            var waves = _stepLake?.Waves;
            float wind = (float)Math.Max(0, waves?.U10 ?? 0);
            float waveHeight = (float)Math.Max(0, waves?.Hs ?? 0);
            float waterDepth = (float)GpuWakeDepth.At(_stepKey, new Vector2D(cx, cy));
            var cb = StepCbInto(_cbBuf, corner, shift, empty, dt, g, n, _depthMeta, ships, wind, waveHeight, waterDepth, attachedBow);
            // the compute stage as the engine left it (its cache must stay true)
            var cs0 = ctx.ComputeShader.Get();
            var srv0 = ctx.ComputeShader.GetShaderResources(0, 4);
            var uav0 = ctx.ComputeShader.GetUnorderedAccessViews(0, 4);
            var cb0 = ctx.ComputeShader.GetConstantBuffers(0, 1);
            try
            {
                var box = ctx.MapSubresource(_cb, 0, MapMode.WriteDiscard, SharpDX.Direct3D11.MapFlags.None);
                Utilities.Write(box.DataPointer, cb, 0, cb.Length); ctx.UnmapSubresource(_cb, 0);
                if (n > 0)
                {
                    var sbx = ctx.MapSubresource(_stamps, 0, MapMode.WriteDiscard, SharpDX.Direct3D11.MapFlags.None);
                    Utilities.Write(sbx.DataPointer, _stampBuf, 0, n); ctx.UnmapSubresource(_stamps, 0);
                }
                var old = _aIsCur ? _sASrv : _sBSrv; var cur = _aIsCur ? _sBUav : _sAUav;
                var cs = ctx.ComputeShader;
                cs.SetConstantBuffer(0, _cb);
                // prep: shift, stamps -> S, Z
                cs.SetShaderResources(0, old, _stampSrv);
                cs.SetShaderResource(3, ships > 0 ? _hullSrv : null);
                cs.SetUnorderedAccessViews(0, cur, _zUav, _z2Uav, _outUav);
                cs.Set(_cs[0]); ctx.Dispatch(N / 16, N / 16, Levels);
                cs.SetShaderResources(0, (ShaderResourceView)null, null);    // the old state is not read again
                cs.Set(_cs[1]); ctx.Dispatch(N, 1, Levels);
                cs.Set(_cs[2]); ctx.Dispatch(N, 1, Levels);
                cs.Set(_cs[3]); ctx.Dispatch(N / 16, N / 16, Levels);
                cs.Set(_cs[4]); ctx.Dispatch(N, 1, Levels);
                cs.Set(_cs[5]); ctx.Dispatch(N, 1, Levels);
                cs.SetShaderResource(2, _depthSrv);                            // the shore's damping (W_Post)
                cs.Set(_cs[6]); ctx.Dispatch(N / 16, N / 16, Levels);
                cs.SetShaderResource(2, null);
                cs.SetUnorderedAccessViews(0, (UnorderedAccessView)null, null, null, null);
            }
            finally
            {
                // put back what the engine had bound
                ctx.ComputeShader.Set(cs0);
                ctx.ComputeShader.SetShaderResources(0, srv0);
                ctx.ComputeShader.SetUnorderedAccessViews(0, uav0);
                ctx.ComputeShader.SetConstantBuffers(0, cb0);
                foreach (var x in srv0) if (x != null) x.Dispose();          // Get* adds a reference each
                foreach (var x in uav0) if (x != null) x.Dispose();
                foreach (var x in cb0) if (x != null) x.Dispose();
                if (cs0 != null) cs0.Dispose();
            }
            _aIsCur = !_aIsCur; _empty = false; Steps++;
            for (int l = 0; l < Levels; l++)
            {
                _corner[l, 0] = corner[l, 0]; _corner[l, 1] = corner[l, 1];
                RenderCb[4 * l] = (float)(corner[l, 0] * Dx[l]); RenderCb[4 * l + 1] = (float)(corner[l, 1] * Dx[l]);
                RenderCb[4 * l + 2] = Dx[l]; RenderCb[4 * l + 3] = 1f / (N * Dx[l]);
            }
            RenderCb[4 * Levels] = 1; RenderCb[4 * Levels + 1] = N;
            float aftX = 0, aftY = 0;
            for (int i = 0; i < n; i++)
            {
                if (_stampBuf[i].C.Y <= 0.05f) continue;
                aftX = -_stampBuf[i].B.X; aftY = -_stampBuf[i].B.Y;
                break;
            }
            if (aftX != 0 || aftY != 0) { _aftX = aftX; _aftY = aftY; }
            RenderCb[4 * Levels + 2] = _aftX; RenderCb[4 * Levels + 3] = _aftY;
            // every other step, a copy for the CPU (into a staging texture the immediate context is not reading)
            if (_stage != null && (++_copyTick & 1) == 0 && !_stagePending[_stageNext])
            {
                int k = _stageNext; _stageNext = (_stageNext + 1) % _stage.Length;
                ctx.CopyResource(_out, _stage[k]);
                var m = _stageMeta[k];
                for (int l = 0; l < Levels; l++) { m.Corner[2 * l] = corner[l, 0] * Dx[l]; m.Corner[2 * l + 1] = corner[l, 1] * Dx[l]; }
                m.Lake = _stepLake; m.Time = _stepTime; m.Hulls = hulls;
                _stagePending[k] = true;
            }
        }

        /// <summary>Which lake's plane the field is in, and the water's time, for the snapshot (GpuWater.WakeFrame).</summary>
        internal static void For(WaterLake lake, double time, object key = null) { _stepLake = lake; _stepTime = time; _stepKey = key; }
        static object _stepKey;
        internal static int DepthUploads;

        /// <summary>The immediate context, each frame (GpuTimer's callback): take any copy that has landed, never waiting.</summary>
        internal static void Readback(DeviceContext imm)
        {
            if (_stage == null || imm == null) return;
            for (int k = 0; k < _stage.Length; k++)
            {
                if (!_stagePending[k]) continue;
                var meta = _stageMeta[k];
                var snap = new Snap(); Array.Copy(meta.Corner, snap.Corner, snap.Corner.Length); snap.Lake = meta.Lake; snap.Time = meta.Time; snap.Hulls = meta.Hulls;
                bool ok = true;
                for (int l = 0; l < Levels && ok; l++)
                {
                    DataBox box;
                    try { box = imm.MapSubresource(_stage[k], l, MapMode.Read, SharpDX.Direct3D11.MapFlags.DoNotWait); }
                    catch (SharpDXException) { ok = false; break; }                 // still in flight: next frame
                    if (box.DataPointer == IntPtr.Zero) { ok = false; break; }
                    for (int y = 0; y < N; y++) Marshal.Copy(box.DataPointer + y * box.RowPitch, snap.Data, ((l * N) + y) * N * 4, N * 4);
                    imm.UnmapSubresource(_stage[k], l);
                }
                if (!ok) continue;
                _stagePending[k] = false;
                if (_snap == null || snap.Time >= _snap.Time) _snap = snap;
                Readbacks++;
            }
        }

        /// <summary>The field at a world point (any thread): {h (m), its gradient (world vector, per metre: 3), foam}; null where it
        /// does not reach. As the draw reads it: the finest window, blended to the next over its outer eighth.</summary>
        internal static double[] At(Vector3D world)
        {
            var sn = _snap; if (sn == null || sn.Lake == null || sn.Lake.Sheet == null) return null;
            var p = sn.Lake.Plane(world);
            var g = sn.Lake.Sheet.Grid;
            double h = 0, sx = 0, sy = 0, fo = 0; bool any = false;
            for (int l = Levels - 1; l >= 0; l--)
            {
                double u = (p.X - sn.Corner[2 * l]) / (N * Dx[l]), v = (p.Y - sn.Corner[2 * l + 1]) / (N * Dx[l]);
                double e = Math.Min(Math.Min(u, 1 - u), Math.Min(v, 1 - v));
                if (e <= 0) continue;
                double w = e >= 0.125 ? 1 : (e / 0.125) * (e / 0.125) * (3 - 2 * e / 0.125);
                double fx = u * N - 0.5, fy = v * N - 0.5; int x0 = (int)Math.Floor(fx), y0 = (int)Math.Floor(fy); double tx = fx - x0, ty = fy - y0;
                double vh = 0, vx = 0, vy = 0, vf = 0;
                for (int q = 0; q < 4; q++)
                {
                    int xi = Math.Max(0, Math.Min(N - 1, x0 + (q & 1))), yi = Math.Max(0, Math.Min(N - 1, y0 + (q >> 1)));
                    double wq = ((q & 1) == 1 ? tx : 1 - tx) * ((q >> 1) == 1 ? ty : 1 - ty);
                    int o = (((l * N) + yi) * N + xi) * 4;
                    int packed = (int)sn.Data[o + 3];
                    double wake = (packed & 255) / 255.0;
                    double crest = Math.Max((packed >> 8) & 255, (packed >> 16) & 255) / 255.0;
                    vh += wq * sn.Data[o]; vx += wq * sn.Data[o + 1]; vy += wq * sn.Data[o + 2]; vf += wq * Math.Min(1.0, wake + crest);
                }
                h += (vh - h) * w; sx += (vx - sx) * w; sy += (vy - sy) * w; fo += (vf - fo) * w; any = true;
            }
            if (!any) return null;
            double open = 1;
            if (sn.Hulls != null)
                foreach (var hull in sn.Hulls) open = Math.Min(open, hull.Open(p));
            var grad = (g.E1 * sx + g.E2 * sy) * open;
            return new[] { h * open, grad.X, grad.Y, grad.Z, fo * open };
        }

        /// <summary>The draw's read of the field (appended to the GPU water's shader by GpuShader.Make).</summary>
        internal const string Read = @"
// HW_WAKE: the interaction field (GpuWake.cs): h, its slope and its foam at a point of the sea tile's plane
Texture2DArray<float4> HW_WakeTex : register(t48);
cbuffer HW_WakeR : register(b13)
{
    float4 HW_WakeL[3];   // per window: xy its corner in the plane (m), z its cell (m), w 1 / its width (m)
    float4 HW_WakeOn;     // x 1: the field is there
    float4 HW_NhL;      // 2026-11-08 the near-shore window (GpuSurf): xy its corner in the plane (m), z its cell (m), w 1 / its width (m)
    float4 HW_NhOn;     // x its weight (0 off, fading in to 1), y the edge's blend (columns: the relaxation zone)
    float4 HW_HullInfo; // x: number of hull footprints
};
" + HullType + @"
StructuredBuffer<WakeHull> W_Hulls : register(t57);
" + HullOpen + @"
float HW_WakeOpen(float2 p) { return W_HullOpen(p, (uint)HW_HullInfo.x); }
// x h (m), yz the slope along the plane's axes, w foam (0..1); the finest window that covers p and whose cells are no finer than
// half of 'cell' (a vertex's cell, a pixel's footprint: what it can show), blended into the next over its outer eighth
float3 W_UnpackFoam(float packed)
{
    uint bits = (uint)packed;
    return float3(bits & 255, (bits >> 8) & 255, (bits >> 16) & 255) / 255.0;
}
float4 HW_WakeAtCellDx(float2 p, float cell, out float dxe)
{
    dxe = 1;
    HW_WakeFillIn = 0;
    HW_WakeCrestIn = 0;
    if (HW_WakeOn.x < 0.5) return 0;
    float4 r = 0;
    float3 foam = 0;
    [unroll] for (int l = 2; l >= 0; l--)
    {
        float lod = 1;
        if (l < 2)
        {
            // The stencil damps the shortest modes before storing the surface.
            // Keep the resolved wave height at ordinary chase-camera cell sizes.
            float limit = HW_WakeL[l].z * 3.0;
            lod = 1 - smoothstep(limit, limit * 2.0, cell);
        }
        float2 uv = (p - HW_WakeL[l].xy) * HW_WakeL[l].w;
        float2 e = min(uv, 1 - uv);
        bool inWin = e.x >= 0 && e.y >= 0;
        float w = smoothstep(0.0, 0.125, min(e.x, e.y)) * lod;
        if (!(w > 0) && !inWin) continue;
        float2 tuv = uv * 256.0 - 0.5;
        float2 fxy = frac(tuv);
        int2 i0 = clamp((int2)floor(tuv), 0, 254);
        float4 v00 = HW_WakeTex.Load(int4(i0.x, i0.y, l, 0));
        float4 v10 = HW_WakeTex.Load(int4(i0.x + 1, i0.y, l, 0));
        float4 v01 = HW_WakeTex.Load(int4(i0.x, i0.y + 1, l, 0));
        float4 v11 = HW_WakeTex.Load(int4(i0.x + 1, i0.y + 1, l, 0));
        float4 v = lerp(lerp(v00, v10, fxy.x), lerp(v01, v11, fxy.x), fxy.y);
        if (w > 0)
        {
            r.xyz = lerp(r.xyz, v.xyz, w);
            dxe = lerp(dxe, HW_WakeL[l].z, w);
        }
        // the finest window that contains the point draws the foam. Its margin blends to the next
        // window, so the seam does not open a hole. The 16 m window is not foam: its cells widened
        // the ribbon into a flat sheet with no lighting.
        if (l < 2 && inWin)
        {
            float edge = smoothstep(0.0, 0.125, min(e.x, e.y));
            // the margin blends toward the finer window, and never down. A fade toward an
            // empty coarser cell opened a gap in the bow crest at the window edge.
            // Neither channel fades toward an empty neighbour. A plain blend opened a hole
            // along the 64 m window, and that hole moved with the window.
            float3 covers = lerp(lerp(W_UnpackFoam(v00.w), W_UnpackFoam(v10.w), fxy.x),
                                 lerp(W_UnpackFoam(v01.w), W_UnpackFoam(v11.w), fxy.x), fxy.y);
            foam = max(foam, lerp(foam, covers, edge));
        }
    }
    HW_WakeFillIn = foam.x;
    HW_WakeCrestIn = foam.z;
    r.w = foam.y;
    return r;
}
float4 HW_WakeAtCell(float2 p, float cell) { float d; return HW_WakeAtCellDx(p, cell, d); }
// 2026-10-25 THE WAKE'S CHOP: the water moves sideways toward its crests, D = grad h / k (Gerstner and the Fourier sea alike:
// D~ = i k^ h~), k the waves a window carries (8 of its cells, CHOSEN), at most half a cell -- the bow and stern waves peak
// instead of swelling (No Man's Sky does the same from its dynamic waves' gradient)
float2 HW_WakeChop(float4 wk, float dxe)
{
    float2 d = wk.yz * (8.0 * dxe / 6.2831853);
    float n = length(d);
    float limit = min(0.18, 0.22 * dxe);
    return n > limit ? d * (limit / n) : d;
}
";
    }
}
