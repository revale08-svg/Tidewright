// THE GPU WATER (0.10.0, 2026-10-22). Owner: "I need you to apply it everywhere and not just lie about it being there".
//
// Every body of water Hopeless Water knows is drawn by the GPU as one mesh a body, shaded by the shared water code
// (GpuShader.cs): the sea of the planet's manifest out to the horizon, every lake Water has built a tile for (the manifest's
// lakes near the player, the planet's ice lakes, /water fill), and every other lake of the manifest Water owns as a patch at
// its own level from orbit down. The billboard sheet (MovingSurface) and the far billboards (FarBodies) stand down for what
// this draws; the ice, the surf and the spray are still billboards on top of it.
//
// 2026-10-23, THE ORBIT PASS (owner: "we need to work on how water looks from orbit"; "make it look closer to what we have at ground
// level ... with proper lod and scaling"; "tie the water to gravity instead of the camera view"; "the tiling is horrible ... fix them"):
//   - drawn BEFORE THE ATMOSPHERE (BeforeAtmosphere, a prefix on MyAtmosphereRenderer.RenderGBuffer), writing the main depth, so the
//     game's own haze is over it and the clouds -- whoever draws them -- go over it; the billboard pass below is the fallback;
//   - THE GRAVITY GRID: one disc of rings round the camera's foot out to the true horizon (GpuData.Disc), sectors fixed round
//     gravity's axis, a window of them drawn; no screen grid (its horizon stepped and its cells swam with the view);
//   - THE FOURIER SEA'S LEVEL OF DETAIL: cascades the vertex cannot carry are read filtered to the pixel's footprint from mipped
//     slope moments (FftSea.Lean, FftLeanUpload; Bruneton et al. 2010), the variance under it is the roughness
//     (HW_ResidualVarIn), and the reads are hex-tiled (Heitz & Neyret 2018; Mikkelsen 2022) so no tile repeats.
//   The GPU water had been OFF in the game since the spindrift's rev. b: the game's compiler refused the vertex shader (X4580); the
//   error now says so in the log, and test/run.sh runs gpugate.sh (the game's compiler on this shader).
//
// WHERE AND HOW (read out of VRage.Render11 IL, build b4a6502f):
//   - A postfix on MyBillboardRenderer.RenderStandard(rc, depthRead), run before the shared scene-copy's own postfix
//     (HarmonyPriority First), so the water is drawn in the standard billboard pass, into the lit HDR scene (the LBuffer,
//     read-only depth), with the lit-scene copy (t3) the shared water reads still bound -- where and as the water billboards
//     were drawn, so its look is theirs.
//   - Everything the engine caches is bound through the render context's own setters (MyCommonStage.SetSrv / SetSamplers /
//     SetConstantBuffer, MyRenderContext.SetBlendState / SetDepthStencilState / SetRasterizerState / SetInputLayout /
//     SetPrimitiveTopology, MyVertexStage.Set / MyPixelStage.Set): the frame constants (b0), the shadow cascades (b4, t16, VS s15 / PS s14),
//     the standard samplers, the exposure (VS t2), the environment probe (PS t11, t17), the scene's depth (PS t1) -- as
//     MyBillboardRenderer.BindResourcesCommon binds them -- and the billboards' own states: BlendAlphaPremult,
//     DefaultDepthState (Greater: the game's depth is complementary), NocullRasterizerState. The engine's cache therefore
//     stays true. The water's texture (t0) is cleared through the engine's setter first, set raw, and cleared raw after, so
//     the cache's "nothing at t0" stays true. Our own slots (b12, t40-t44) are set raw and cleared after.
//   - The pass may run on a deferred context: only Map(WriteDiscard) of our own dynamic buffers, never UpdateSubresource
//     (Revale's visual55 access violation); the masks and tile textures are made immutable at creation.
//   - The shader is compiled by the engine's own compiler (MyShaderCompiler.Compile, 11 arguments, as Pixels compiles the
//     water billboards), from the game's Billboards.hlsl + the shared water + GpuShader.Make, with LIT_PARTICLE and
//     SOFT_PARTICLE (the water material's variant), and HW_PS_SHADOW when the shared code binds the shadow per pixel.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using HarmonyLib;
using SharpDX;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using VRageMath;
using HopelessWorlds;
using DxBuffer = SharpDX.Direct3D11.Buffer;
using DxDevice = SharpDX.Direct3D11.Device;
using W = HopelessWorlds;

namespace HopelessWater
{
    // ---------------------------------------------------------------------------------------------- one frame's water
    internal sealed class GpuBody
    {
        internal float Id;                  // 0 the sea, lake + 1, -1 a tile with no manifest body
        internal double Level;              // m from the planet's centre
        internal byte Kind;
        internal SheetLake Tile;            // null: none
        internal WaterLake Lake;            // 2026-10-24 the body's lake (its plane, for the interaction field's stamps)
        internal Vector3 Up, E1, E2; internal float R0, Cell; internal int N;
        internal float CamX, CamY, FarDepth; internal bool Waves;
        internal int WaveCount; internal float[] A = new float[4 * GpuShader.MaxWaves * GpuShader.WaveSets], B = new float[4 * GpuShader.MaxWaves * GpuShader.WaveSets], C = new float[4 * GpuShader.MaxWaves * GpuShader.WaveSets];
        internal Vector4 Bd0, Bd1; internal float Phase;
        internal Vector4 Storm;             // 2026-10-23 the storm sea's shader input (StormSea.ShaderIn); 0: not a sea
        internal float NearR;               // 2026-10-23 the near disc's radius (m; 0: none) -- GpuShader mode 3 (unused since the gravity grid)
        internal float DiscR; internal int DiscRings, DiscS0, DiscDrawn, DiscAll;   // 2026-10-23 the gravity grid: outer ring (m), rings, its window of sectors
        internal float SprayCp;             // 2026-10-23 the spindrift (mode 4): the dominant waves' phase speed (m/s); 0: none
        internal FftSea.Pair Fft;           // 2026-10-23 the Fourier sea (FftSeaDrive) when this body is the one it builds; null: wave bands
        internal float FftScale = 1f;       // ForShared amplitude vs the published sea (1 for the owner)
        internal bool FftHold;
        internal long FftStampA, FftStampB;
        internal float FftFrac;
        internal double FftCamX, FftCamY;   // the camera's plane point, in double (the cascades' phase at the camera)
        internal string Name;
        internal float Optic = -1;          // 2026-10-31 WaterOptics.ShaderCode for this body (-1: the default)
        internal float EyeDepth = -1e6f;    // signed wave-aware eye depth (m) in THIS body's water; -1e6: the eye is not in this body (HW_Optic.y)
        internal bool CoastOn;              // 2026-12-13 the global coast field (t110) is ready for this body's level: HW_MouthN.z
        internal int FineSub;               // 2026-12-13 the fine shore atlas's samples a cell side (0: this tile has none): HW_MouthN.w

        internal void Reset()
        {
            Id = 0f; Level = 0.0; Kind = 0; Tile = null; Lake = null;
            Up = default(Vector3); E1 = default(Vector3); E2 = default(Vector3);
            R0 = 0f; Cell = 0f; N = 0; CamX = 0f; CamY = 0f; FarDepth = 0f;
            Waves = false; WaveCount = 0;
            Bd0 = default(Vector4); Bd1 = default(Vector4); Phase = 0f;
            Storm = default(Vector4); NearR = 0f;
            DiscR = 0f; DiscRings = 0; DiscS0 = 0; DiscDrawn = 0; DiscAll = 0;
            SprayCp = 0f;
            Fft = null; FftScale = 1f; FftHold = false;
            FftStampA = 0L; FftStampB = 0L; FftFrac = 0f; FftCamX = 0.0; FftCamY = 0.0;
            Name = null; Optic = -1f; EyeDepth = -1e6f; CoastOn = false; FineSub = 0;
        }
    }

    internal sealed class GpuFrame
    {
        internal static readonly Vector4[] EmptyVec4 = Array.Empty<Vector4>();
        internal Vector3D Centre;
        internal Vector3D Eye;
        internal Manifest Man;              // the masks' source (null: no manifest here)
        internal readonly List<GpuBody> Bodies = new List<GpuBody>(32);
        internal readonly List<GpuBody> BodyPool = new List<GpuBody>(32);
        internal GpuPatch[] Patches = Array.Empty<GpuPatch>();
        internal GpuRiver[] Rivers = Array.Empty<GpuRiver>();
        internal GpuFall[] Falls = Array.Empty<GpuFall>();
        internal bool HydroOnly;            // 2026-11-10 no body of Water's: drawn only for Hydro's own program and its falls   // 2026-11-10 waterfalls (GpuFalls, Waterfall.hlsl)
        internal bool All;                  // every body is drawn here, Hydro's too (HydroLink.LetsAll): Hydro's far layer stands down
        internal HydroRegion Region;        // Hydro's simulated square, where its own water is drawn by it
        internal bool SeaAside;             // its ocean is in there and is Hydro's
        internal HydroOwn Own;              // 2026-10-26 Hydro's blocks by depth in that region (the shallows), or null
        internal readonly List<KeyValuePair<int, int>> Groups = new List<KeyValuePair<int, int>>();   // (cells a side, count), in order
        internal float CellAngle; internal int Cols, Rows;
        internal double Time;
        internal List<WakeHull> WakeHulls;
        internal List<WakeStamp> Stamps;     // 2026-10-24 the interaction field's (GpuWakeSources, the game thread)
        internal bool WakeStepped;          // the field has stepped with this frame (a frame drawn twice gives its impulses once)
        // 2026-10-25 the plane the field steps in this frame: a Water body's sea tile, or Hydro's water (GpuWater.HydroPlane)
        internal WaterLake WakeLake; internal object WakeKey; internal double WakeCamX, WakeCamY; internal bool WakeOnTile;
        internal bool HoldSeaWake;
        internal GpuSurfDrive.Window Surf; internal GpuBody SurfBody;
        internal FftField FftA, FftB; internal long FftStampA, FftStampB;
        internal Vector4[] Mouths = EmptyVec4, MouthAx = EmptyVec4;   // 2026-11-09 the river mouths near the eye (GpuMouths)
        internal float EyeDepth = -1e6f;    // signed wave-aware eye depth (m); + under the live surface; missing = out-of-band
        internal float CloudCov;            // 0..1 live RevaleWeather.SkyState[1]; 0.22 default on atmospheric planets
        internal float AtmoStrength;        // 1 if MyPlanet.HasAtmosphere, else 0
        internal long PlanetId;             // active planet entity ID for coast-field planet matching

        internal GpuBody AcquireBody()
        {
            int idx = Bodies.Count;
            GpuBody b;
            if (idx < BodyPool.Count)
            {
                b = BodyPool[idx];
                b.Reset();
            }
            else
            {
                b = new GpuBody();
                BodyPool.Add(b);
            }
            Bodies.Add(b);
            return b;
        }

        internal void Reset()
        {
            Centre = default(Vector3D); Eye = default(Vector3D); Man = null;
            Bodies.Clear();
            Patches = Array.Empty<GpuPatch>(); Rivers = Array.Empty<GpuRiver>(); Falls = Array.Empty<GpuFall>();
            HydroOnly = false; All = false; Region = null; SeaAside = false; Own = null;
            Groups.Clear();
            CellAngle = 0f; Cols = 0; Rows = 0; Time = 0.0;
            WakeHulls = null; Stamps = null; WakeStepped = false;
            WakeLake = null; WakeKey = null; WakeCamX = 0.0; WakeCamY = 0.0; WakeOnTile = false;
            HoldSeaWake = false;
            Surf = null; SurfBody = null;
            FftA = null; FftB = null; FftStampA = 0L; FftStampB = 0L;
            Mouths = EmptyVec4; MouthAx = EmptyVec4;
            EyeDepth = -1e6f; CloudCov = 0f; AtmoStrength = 0f; PlanetId = 0L;
        }

        internal void ReleaseRefs()
        {
            Reset();
            for (int i = 0; i < BodyPool.Count; i++) BodyPool[i].Reset();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct GpuPatch
    {
        internal Vector4 Box;   // lon0, lat0, lon1, lat1
        internal Vector4 Lvl;   // level (m), lake id + 1, cell (m), flags: 1 no waves, 2 step aside in Hydro's simulated square
        internal Vector4 Bd0, Bd1, Bd2;
    }

    internal static class GpuWater
    {
        const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        internal const int Cols = 192, Rows = 160;           // the screen grid a body is drawn with (61,440 triangles)
        internal const int MaxPatches = 4096;
        internal const int MaxRivers = GpuRivers.MaxSegments;
        internal const int DiscRings = 160, DiscSectors = 192;   // the near disc (60k triangles)
        internal const int SprayN = 48, SprayRings = 4; internal const float SprayS = 6f;    // 2026-11-08: rings (GpuShader HW_SPRAY_RINGS): 48 x 48 a ring, spacing 6/12/24/48 m, reach ~1150 m (was one 72 x 72 lattice, ~216 m) --    // the spindrift's emitters: 72 x 72, 6 m apart (CHOSEN; 2026-10-23 was 48 x 12 m: too sparse to sit on most breaking crests)
        internal static int SprayPartsOf(int r) { return Math.Max(SprayP >> r, 6); }   // GpuShader HW_SprayParts
        internal const int SprayP = 40;                         // 2026-10-23 drops in the air per emitter (GpuShader HW_SPRAY_P)
        // 2026-11-08 OFF (the Overlord: "our water doesnt crest ... this effect shouldnt exist without the actual waves that create it"):
        // spindrift is torn from crests that sharpen and break, and the water has no breaking crests yet. Back on when it does.
        // Nothing else uses it (the wakes' and thrusters' splashes are GpuWakeSplash, separate); its GPU time (6.25 ms in the log) goes too.
        internal static bool Spindrift = false;
        internal const double SprayFrom = 17.2;                 // m/s: Beaufort 8, "edges of crests begin to break into spindrift"
        /// <summary>The near disc's radius: far enough that no crest beyond it can rise above the screen's bottom edge for an eye eyeH m
        /// above the water with waves of significant height hs (CHOSEN: 4 eye heights + 10 Hs, 25-250 m).</summary>
        internal static float NearRadius(double eyeH, double hs) { return (float)Math.Max(25, Math.Min(250, 4 * Math.Abs(eyeH) + 10 * hs)); }
        /// <summary>The render kit's: draw every body (no SheetLakes.DrawsSub there).</summary>
        internal static bool TestAll;
        internal static readonly int[] PatchSizes = { 4, 16, 48, 96 };   // cells a side by the lake's size on screen

        internal static bool Off;                 // /water gpu off
        internal static string Fault;
        internal static bool Hooked;
        internal static int Draws, Bodies, PatchesDrawn, RiversDrawn, Frames;
        internal static long LastDrawTick = long.MinValue;
        internal static string Note = "not drawn yet";
        static volatile GpuFrame _frame;

        /// <summary>Drew in the last half second: the billboards stand down for what it draws.</summary>
        /// <summary>2026-10-31: the GPU water is on, has not failed, and is not drawing yet (its shader still compiling, or the hook not run
        /// yet). MovingSurface builds no lake mesh on the game thread while this holds (owner: "It should only be on the gpu").</summary>
        internal static bool Pending { get { return !Off && Fault == null && !Live; } }
        internal static bool Live { get { return !Off && Fault == null && Hooked && unchecked(Environment.TickCount - (int)LastDrawTick) < 500 && LastDrawTick != long.MinValue; } }

        // ------------------------------------------------------------------------------------------ the game thread

        internal static void PackOpticSky(GpuFrame fr)
        {
            if (fr == null) return;
            double cloud, fog, sunVis;
            bool live = W.UnderwaterState.TryReadSky(out cloud, out fog, out sunVis);
            float atmo = 0f;
            var surf = SheetLakes.Surf;
            var p = surf != null ? surf.Planet : null;
            if (p != null && p.InScene && !p.Closed && !p.MarkedForClose && p.HasAtmosphere) atmo = 1f;
            fr.AtmoStrength = atmo;
            if (live) fr.CloudCov = (float)cloud;
            else fr.CloudCov = atmo > 0.5f ? 0.22f : 0f;
        }

        /// <summary>The body the interaction field (wakes, surface drive) follows: the nearest to the eye by its own water, not by the
        /// planet's centre (manifest bodies share it), preferring the Fourier sea's body on a near tie.</summary>
        internal static GpuBody PickWakeBody(IList<GpuBody> bodies, Vector3D eye)
        {
            GpuBody best = null; bool bestCovered = false; double bestD = double.MaxValue;
            if (bodies == null) return null;
            for (int i = 0; i < bodies.Count; i++)
            {
                var b = bodies[i];
                if (b == null || b.Tile == null || !b.Waves) continue;
                bool covered;
                double d = FftSeaDrive.DistanceSqToSurface(b.Lake, eye, out covered);
                if (d == double.MaxValue) continue;
                bool better = best == null
                    || (covered && !bestCovered)
                    || (covered == bestCovered && (d < bestD - 1e-3 || (Math.Abs(d - bestD) <= 1e-3 && b.Fft != null && best.Fft == null)));
                if (better) { best = b; bestCovered = covered; bestD = d; }
            }
            return best;
        }

        /// <summary>Every frame, from MovingSurface.Draw: what to draw, from the camera's place.</summary>
        internal static void Frame(Vector3D eye, double tanY, double screenH, double t, MatrixD view, double aspect)
        {
            if (Off || Fault != null || !Hooked) { _frame = null; System.Threading.Volatile.Write(ref _hasUntiledSea, 0); GpuWave4.RevokeOceanShore(); WaterSurfaceMap.Clear(); return; }
            _view = view; _tanY = tanY; _aspect = aspect;
            try
            {
                var fr = Build(eye, tanY, screenH, t);
                if (fr != null)
                {
                    var sample = DisplayedSea.VisualAt(eye);   // 0.1.3: the depth under the surface the GPU draws (HW_Optic.y); WaterBody.At stays for physics
                    fr.EyeDepth = sample.Hit ? (float)sample.Depth : -1e6f;
                    foreach (var eb in fr.Bodies)
                    {
                        if (sample.Hit && eb.Lake != null && ReferenceEquals(sample.Owner, eb.Lake)) eb.EyeDepth = (float)sample.Depth;
                        else if (eb.Lake == null && eb.Id == 0f && sample.Hit && sample.Owner == null && string.Equals(sample.Lake, "sea", StringComparison.Ordinal)) eb.EyeDepth = (float)sample.Depth;
                        else eb.EyeDepth = -1e6f;
                    }
                    PackOpticSky(fr);
                    RequestCoast(fr);
                    GpuBody bestFftSnap = null; int bestFftPrio = 0;
                    foreach (var snap in fr.Bodies)
                    {
                        if (snap.Fft == null) continue;
                        int prio = snap.EyeDepth > -1e5f ? 3 : (snap.Fft.Cur != null && ReferenceEquals(snap.Fft.Cur.Owner, snap.Lake) ? 2 : 1);
                        if (prio > bestFftPrio) { bestFftPrio = prio; bestFftSnap = snap; }
                    }
                    if (bestFftSnap != null)
                    {
                        fr.FftA = bestFftSnap.Fft.Prev; fr.FftB = bestFftSnap.Fft.Cur;
                        fr.FftStampA = bestFftSnap.FftStampA; fr.FftStampB = bestFftSnap.FftStampB;
                    }
                    // Track 1: localized cliff-impact spray bursts on steep windward coastal faces (zero alloc, ~6 Hz gated)
                    if (GpuDiffuseFx.Take && fr.Bodies.Count > 0)
                    {
                        WaterLake cliffLake = fr.WakeLake;
                        if (cliffLake == null)
                            for (int ci = 0; ci < fr.Bodies.Count; ci++)
                                if (fr.Bodies[ci].Lake != null && fr.Bodies[ci].Lake.Sheet != null) { cliffLake = fr.Bodies[ci].Lake; break; }
                        if (cliffLake != null)
                        {
                            float swashRad = GpuWave4.SwashPhase01(t, GpuWave4.ShoreWaveOmega) * (float)(2.0 * Math.PI);
                            GpuDiffuseFx.TryEmitCliffSpray(cliffLake, eye, t, swashRad);
                        }
                    }
                }
                // 2026-10-24 the interaction field's stamps, from the bodies, grids and thrusters round the camera (game thread)
                if (fr != null && !WakesOff)
                {
                    GpuBody wb = PickWakeBody(fr.Bodies, eye);
                    // 2026-10-25 (owner: "a grid provided no wake ... zero signs of any other interaction"): in a world whose water is
                    // HYDRO's (no sea tile of Water's here), the field steps on a plane over Hydro's water instead of not at all.
                    // 2026-10-30: going under drops the sea body for a frame (the eye is inside the sphere and the sample misses).
                    // Starting the field again on a new key wiped the foam that was already in the water. Keep the lake the
                    // field is already on while the eye is still near it.
                    WaterLake wl = wb != null ? wb.Lake : null;
                    long activePlanet = 0;
                    if (wb != null && wb.Lake != null && wb.Lake.PlanetId != 0) activePlanet = wb.Lake.PlanetId;
                    else if (SheetLakes.Surf != null) activePlanet = SheetLakes.Surf.PlanetId;
                    else activePlanet = fr.PlanetId;
                    if (_wakePlanetId != 0 && activePlanet != _wakePlanetId)
                    {
                        _wakeSeaKey = null;
                        _wakeCentre = null;
                        _wakeLake = null;
                        _wakePlanetId = 0;
                    }
                    if (activePlanet != 0) _wakePlanetId = activePlanet;
                    bool inFlight = wb == null && _wakeLake != null && FftSeaDrive.IsSea(_wakeLake) && SeaTileRebuilding();
                    if (wl == null && _wakeLake != null && _wakeLake.Sheet != null && _wakeLake.Plane(eye).Length() < 2500)
                        wl = _wakeLake;
                    bool rebuiltSea = wb != null && _wakeLake != null && FftSeaDrive.IsSea(wb.Lake) && FftSeaDrive.IsSea(_wakeLake) && !ReferenceEquals(wb.Lake, _wakeLake) && FftSeaDrive.SamePlanet(wb.Lake, _wakeLake);
                    bool sameFrame = rebuiltSea && SameWakeFrame(_wakeLake, wb.Lake);
                    bool holdSeaWake = inFlight || (rebuiltSea && sameFrame);
                    if (rebuiltSea && !sameFrame)
                    {
                        _wakeSeaKey = null;
                        _wakeCentre = null;
                        wl = wb.Lake;
                        _wakeLake = wb.Lake;
                        holdSeaWake = false;
                    }
                    else if (holdSeaWake && _wakeLake != null)
                        wl = inFlight ? _wakeLake : wb.Lake;
                    if (sameFrame)
                    {
                        _wakeLake = wb.Lake;
                        if (_wakeSeaKey == null) _wakeSeaKey = _wakeKey ?? new object();
                    }
                    if (wl == null && !holdSeaWake) wl = HydroPlane(eye);
                    bool keepSeaKey = wb != null && FftSeaDrive.IsSea(wb.Lake) && _wakeSeaKey != null && _wakeLake != null && SameWakeFrame(_wakeLake, wb.Lake);
                    double level = wb != null ? wb.Level : (wl != null && ReferenceEquals(wl, _wakeLake) && !double.IsNaN(_wakeLevel) ? _wakeLevel : _hydroLevel);
                    fr.Stamps = GpuWakeSources.Collect(fr, wl, level, eye, t);
                    if (wl != null && wl.Sheet != null)
                    {
                        fr.WakeLake = wl;
                        fr.WakeOnTile = wb != null || holdSeaWake;
                        fr.HoldSeaWake = holdSeaWake;
                        fr.WakeKey = (holdSeaWake || keepSeaKey) && _wakeSeaKey != null ? _wakeSeaKey : wl;
                        if (wb != null && FftSeaDrive.IsSea(wb.Lake) && _wakeSeaKey == null && !holdSeaWake) _wakeSeaKey = fr.WakeKey;
                        _wakeLevel = level;
                        Vector2D anchor;
                        if (holdSeaWake && _wakeCentre.HasValue) anchor = _wakeCentre.Value;
                        else
                        {
                            // Keep the existing _wakeCentre across same-frame sea tile swaps, while still letting
                            // WakeCentre follow moving ships, thrusters, and gunfire across steady-state ocean frames.
                            if (keepSeaKey) _wakeLake = wl;
                            var camera = wb != null ? new Vector2D(wb.CamX, wb.CamY) : wl.Plane(eye);
                            anchor = WakeCentre(wl, fr.Stamps, camera);
                        }
                        fr.WakeCamX = anchor.X; fr.WakeCamY = anchor.Y;

                        // Keep the finer mesh while the wake disperses after the engine stops.
                        if (!ReferenceEquals(_wakeDetailLake, wl) || t < _wakeDetailAt)
                        {
                            _wakeDetailAt = double.NegativeInfinity;
                            _wakeDetailLake = wl;
                        }
                        if (GpuWakeSources.LastShipSpeed >= 1.5) _wakeDetailAt = t;
                        if (wb != null && t - _wakeDetailAt < 8)
                            wb.DiscRings = Math.Max(wb.DiscRings, GpuData.DiscRingCount(wb.DiscR, wake: true));   // the sea's own mesh is already finer
                        WakeTick = Environment.TickCount;
                        GpuWakeDepth.Tick(wl, fr.WakeKey, level, fr.WakeCamX, fr.WakeCamY);   // 2026-10-25 where the shore damps the field
                        // 2026-11-08 the near-shore water (GpuSurfDrive): its window round the camera on the sea tile (the Fourier sea's body)
                        if (wb != null && GpuSurfDrive.OceanSolverEnabled && !GpuSurfDrive.Off)
                        {
                            GpuSurfDrive.Tick(wl, fr.WakeKey, level, wb.CamX, wb.CamY);
                            var sw0 = GpuSurfDrive.Published;
                            if (sw0 != null && ReferenceEquals(sw0.Key, fr.WakeKey)) { fr.Surf = sw0; fr.SurfBody = wb; }
                        }
                    }
                }
                if (!_frameSeen) { _frameSeen = true; Log.Line("gpu water: first frame -- " + (fr == null ? "none" : fr.Bodies.Count + " body(ies) of Water's to draw" + (fr.WakeLake != null ? ", the interaction field on " + (fr.WakeOnTile ? "the sea tile" : "Hydro's water") : ", no water for the interaction field yet"))); }
                _frame = fr;
                WaterSurfaceMap.Prepare(fr, eye);
                if (!WakesOff) GpuWakeSplash.Draw();
            }
            catch (Exception ex) { Fault = "frame: " + ex.Message; Log.Line("gpu water: OFF (the billboards draw the water again) -- " + ex); _frame = null; System.Threading.Volatile.Write(ref _hasUntiledSea, 0); GpuWave4.RevokeOceanShore(); WaterSurfaceMap.Clear(); }
        }

        static MatrixD _view = MatrixD.Identity; static double _tanY = 0.7, _aspect = 16.0 / 9.0;

        static bool _frameSeen;
        static Vector2D? _wakeCentre;
        static WaterLake _wakeLake;
        static object _wakeSeaKey;
        static long _wakePlanetId;
        static double _wakeLevel = double.NaN;
        static WaterLake _wakeDetailLake;
        static double _wakeDetailAt = double.NegativeInfinity;

        static bool SameWakeFrame(WaterLake a, WaterLake b)
        {
            if (a == null || b == null || a.Sheet == null || b.Sheet == null || a.Sheet.Grid == null || b.Sheet.Grid == null) return false;
            if (a.PlanetId != 0 && b.PlanetId != 0 && a.PlanetId != b.PlanetId) return false;
            if ((a.Centre - b.Centre).LengthSquared() > 1.0) return false;
            if (Math.Abs(a.Sheet.Grid.Cell - b.Sheet.Grid.Cell) > 1e-4) return false;
            try
            {
                if ((a.Plane(a.Centre) - b.Plane(a.Centre)).LengthSquared() > 1.0) return false;
                var q = a.Centre + a.Sheet.Grid.Dir(10, 0);
                return (a.Plane(q) - b.Plane(q)).LengthSquared() < 1.0;
            }
            catch { return false; }
        }

        internal static Vector2D WakeCentre(WaterLake lake, List<WakeStamp> stamps, Vector2D camera)
        {
            // Plane coordinates belong to the specific tile. During world load
            // the small swimmer tile can give way to a sea tile kilometres wide.
            if (!ReferenceEquals(lake, _wakeLake)) { _wakeLake = lake; _wakeCentre = null; }
            double x, y;
            if (WakeAnchor(stamps, out x, out y)) _wakeCentre = new Vector2D(x, y);
            return _wakeCentre ?? camera;
        }

        static bool WakeAnchor(List<WakeStamp> stamps, out double x, out double y)
        {
            x = 0; y = 0;
            if (stamps == null || stamps.Count == 0) return false;
            double px = 0, py = 0, wPersist = 0;
            double ix = 0, iy = 0, wImpulse = 0;
            int n = Math.Min(stamps.Count, GpuWake.MaxStamps);
            for (int i = 0; i < n; i++)
            {
                // Foam left behind the stern has no pressure. Weighting it dragged the 64 m
                // window off the hull and onto the trail, so the bow crest sat on the edge
                // and left the fine cells when the camera moved.
                // Also separate persistent body/thruster pressure stamps (B.Z / AttachedBow) from
                // transient 1-frame impulse-only stamps (B.W, e.g. distant weapon/rocket craters) so
                // firing ordnance from a hovering or floating ship never yanks Level 0 off the ship.
                bool persistent = Math.Abs(stamps[i].B.Z) > 1e-4 || stamps[i].C.W == WakeStamp.AttachedBow;
                bool impulse = !persistent && Math.Abs(stamps[i].B.W) > 1e-4;
                if (!persistent && !impulse) continue;
                double w = Math.Max(1e-3, stamps[i].A.Z * stamps[i].A.W);
                if (persistent) { px += stamps[i].A.X * w; py += stamps[i].A.Y * w; wPersist += w; }
                else { ix += stamps[i].A.X * w; iy += stamps[i].A.Y * w; wImpulse += w; }
            }
            if (wPersist > 0) { x = px / wPersist; y = py / wPersist; return true; }
            if (wImpulse > 0) { x = ix / wImpulse; y = iy / wImpulse; return true; }
            return false;
        }

        // 2026-10-25 THE FIELD OVER HYDRO'S WATER: a plane tangent to Hydro's surface (gnomonic, metres: TangentGrid with a 1 m cell
        // and its origin at the touch point), found where the camera is over Hydro's water, or where a grid floats in it
        // (GridBuoyancy.LastWet); kept while the camera stays within 1 km of its origin, then laid again (the field starts empty).
        static WaterLake _hydroPlane; static double _hydroLevel = double.NaN; static int _hydroPlanes;
        internal static string HydroPlaneNote = "none";
        static WaterLake HydroPlane(Vector3D eye)
        {
            if (_hydroPlane != null && _hydroPlane.Plane(eye).Length() < 1000) return _hydroPlane;
            WaterSample s = HydroLink.At(eye);
            if (!(s.Hit && s.Owner == null) && GridBuoyancy.LastWetTick > Environment.TickCount - 2000 && Vector3D.Distance(eye, GridBuoyancy.LastWet) < 1500)
                s = HydroLink.At(GridBuoyancy.LastWet);
            if (!s.Hit || s.Owner != null || s.SurfaceRadius <= 0)
            {
                if (_hydroPlane != null && _hydroPlane.Plane(eye).Length() > 3000) { _hydroPlane = null; HydroPlaneNote = "none (left it)"; }
                return _hydroPlane;
            }
            var at = s.Centre + s.Up * s.SurfaceRadius;
            _hydroPlane = new WaterLake { Name = "Hydro's water (the interaction field's plane)", Centre = s.Centre, Sheet = new SheetLake { Grid = new TangentGrid(s.Up, s.SurfaceRadius, 1.0, 0) } };
            _hydroLevel = s.SurfaceRadius; _hydroPlanes++;
            HydroPlaneNote = "on Hydro's water, plane " + _hydroPlanes + " at radius " + s.SurfaceRadius.ToString("0.0") + " m";
            if (_hydroPlanes <= 5) Log.Line("gpu water: the interaction field is laid on Hydro's water (plane " + _hydroPlanes + ", radius " + s.SurfaceRadius.ToString("0.0") + " m, " + Vector3D.Distance(eye, at).ToString("0") + " m from the camera)");
            return _hydroPlane;
        }

        /// <summary>2026-10-31 the shader's water type for a body (WaterOptics): a manifest lake's from its facts, the sea's from the
        /// climate where the camera is (offshore; the shader shades it to the shallows' by depth). No manifest: the default.</summary>
        internal static float OpticFor(Manifest m, int body, string name, Vector3D dir)
        {
            if (m != null) return OpticFor(m, body, dir);
            if (body == -1 || (body == -2 && name != null && name.StartsWith("ocean", StringComparison.Ordinal)))
                return WaterOptics.ShaderCode(WaterType.CoolOpen, true);
            if (body == -2) return WaterOptics.ShaderCode(WaterType.CoolOpen, true);
            if (body >= 0)
                return WaterOptics.ShaderCode(name != null && name.StartsWith("ice lake", StringComparison.Ordinal)
                    ? WaterType.Glacial : WaterType.Mountain, false);
            return -1f;
        }

        internal static float OpticFor(Manifest m, int body, Vector3D dir)
        {
            if (m == null) return -1;
            if (body >= 0 && m.Lakes != null && body < m.Lakes.Length) return WaterOptics.ShaderCode(WaterOptics.Classify(WaterOptics.LakeFacts(m, body)), false);
            if (body == -1 || body == -2) return WaterOptics.ShaderCode(WaterOptics.SeaHere(m, Vector3D.Normalize(dir)), true);
            return -1;
        }

        // Lock-free 8-slot ring-buffered GpuFrame pool (~133 ms margin at 60 Hz): the render thread reads _frame
        // asynchronously while the game thread populates the next ring slot, eliminating the ~22 KB/tick allocation storm safely.
        internal const int FramePoolSize = 8;
        static readonly GpuFrame[] _framePool = CreateFramePool();
        static int _frameSlot;
        static int _hasUntiledSea;
        internal static bool HasUntiledSea { get { return System.Threading.Volatile.Read(ref _hasUntiledSea) != 0; } }
        static Sandbox.Game.Entities.MyPlanet _groundPlanet;
        static Vector3D _groundCentre;
        static readonly Func<Vector3D, double, double> _cachedGround = (d, r) => FarBodies.Ground(_groundPlanet, _groundCentre, d, r);

        static GpuFrame[] CreateFramePool()
        {
            var pool = new GpuFrame[FramePoolSize];
            for (int i = 0; i < FramePoolSize; i++) pool[i] = new GpuFrame();
            return pool;
        }

        internal static GpuFrame AcquireFrameSlot()
        {
            var f = _framePool[_frameSlot];
            _frameSlot = (_frameSlot + 1) % FramePoolSize;
            f.Reset();
            return f;
        }

        internal static void ReleaseFramePool()
        {
            // Swap in fresh slots instead of mutating old GpuFrame instances in place so an in-flight render frame
            // holding a local reference to the prior _frame finishes reading cleanly without any teardown race.
            for (int i = 0; i < _framePool.Length; i++) _framePool[i] = new GpuFrame();
            _frameSlot = 0;
            _groundPlanet = null;
            System.Threading.Volatile.Write(ref _hasUntiledSea, 0);
        }

        static GpuFrame Build(Vector3D eye, double tanY, double screenH, double t)
        {
            var f = AcquireFrameSlot();
            f.Cols = Cols; f.Rows = Rows; f.CellAngle = (float)(2 * Math.Atan(tanY) / Rows); f.Time = t; f.Eye = eye;
            var surf = SheetLakes.Surface;
            var m = SheetLakes.ManifestOn ? SheetLakes.Man : null;
            double k = SheetLakes.ManK;
            bool any = false;
            int rainLvl = RainSurface.LiveRainLvl(eye);
            var wetTiles = WaterBody.All;
            var dryTiles = SheetLakes.DryManifestTiles;
            bool oceanTile = false, manifestSeaTile = false, untiledSea = false;
            for (int i = 0; i < wetTiles.Length + dryTiles.Length; i++)
            {
                var lake = i < wetTiles.Length ? wetTiles[i] : dryTiles[i - wetTiles.Length];
                if (i >= wetTiles.Length && lake.Body != -1) continue;
                if (lake.Sheet == null) continue;
                oceanTile |= lake.Name != null && lake.Name.StartsWith("ocean", StringComparison.Ordinal);
                manifestSeaTile |= lake.Body == -1;
                f.Centre = lake.Centre; any = true;
                var L = lake.Sheet; var g = L.Grid;
                double level = g.R0 + L.Level;
                double r = Vector3D.Distance(eye, lake.Centre);
                // Mean-sphere cull dropped the mesh in wave troughs (r < mean level, local Depth <= 0).
                // Keep drawing; Under() still marks true submersion for underside lighting.
                var b = f.AcquireBody();
                b.Id = lake.Body == -1 ? 0 : lake.Body >= 0 ? lake.Body + 1 : -1;
                b.Level = level; b.Kind = lake.Liquid; b.Tile = L; b.Name = lake.Name;
                b.Up = (Vector3)g.Up; b.E1 = (Vector3)g.E1; b.E2 = (Vector3)g.E2;
                b.R0 = (float)g.R0; b.Cell = (float)g.Cell; b.N = g.N; b.Lake = lake;
                b.FarDepth = lake.Body == -1 ? FarBodies.DefaultDepth : 0f;
                var plane = lake.Plane(eye);
                b.CamX = (float)plane.X; b.CamY = (float)plane.Y;
                // v0.2.4: smooth wave reveal for approaching manifest lakes (applies to BOTH analytic waves and FFT;
                // clamps FftScale >= 1e-4 so frame 0 never triggers FillCb/HLSL's 0 -> 1.0 unset sentinel).
                float reveal = 1f;
                if (lake.Body >= 0 && lake.RevealStart > double.NegativeInfinity)
                {
                    double u = Math.Max(0.0, Math.Min(1.0, (t - lake.RevealStart) / WaterLake.RevealSeconds));
                    reveal = (float)(u * u * (3.0 - 2.0 * u));
                }
                if (lake.Waves != null)
                {
                    double fb = Math.Max(0, Math.Min(1, (t - lake.BlendStart) / WaterLake.BlendSeconds));
                    b.WaveCount = GpuData.Waves(lake.Waves, fb * reveal, lake.OldWaves, (1 - fb) * reveal, plane.X, plane.Y, t, b.A, b.B, b.C);
                    b.Waves = b.WaveCount > 0;
                    b.Fft = FftSeaDrive.ForShared(lake, out b.FftScale); b.FftCamX = plane.X; b.FftCamY = plane.Y;
                    if (b.Fft != null)
                    {
                        if (reveal < 1f) b.FftScale = Math.Max(1e-4f, b.FftScale * reveal);
                        b.FftStampA = b.Fft.StampA != 0 ? b.Fft.StampA : (b.Fft.Prev != null ? b.Fft.Prev.Stamp : 0);
                        b.FftStampB = b.Fft.StampB != 0 ? b.Fft.StampB : (b.Fft.Cur != null ? b.Fft.Cur.Stamp : 0);
                    }
                }
                // the codes the billboard emitter would send for this lake (MovingSurface: its one phase frame and wind)
                float pc = W.Look.PhaseCode((Vector3)g.Up);
                var wind = (Vector3)(g.E1 * Math.Cos(lake.WindAngle) + g.E2 * Math.Sin(lake.WindAngle));
                var var = lake.Waves != null ? SurfaceGpu.VarSamples(lake.Waves) : W.Look.VarSamples(SheetLakes.BodyWind);
                b.Bd0 = new Vector4(W.Look.VarCode(var), 0f, W.Look.MaskCode, 0f);
                bool rainBody = lake.Liquid == Liquids.WaterKind || lake.Liquid == Liquids.BloomKind;
                b.Bd1 = new Vector4(-1f, rainBody ? W.Look.WithRain(0f, rainLvl) : 0f, GpuData.LiquidCode(W.Emitter.Drawable(lake.Liquid), W.MoonLight.Code), W.Look.WindCode(wind, W.Look.PhaseUp(pc)));
                b.Phase = pc;
                // storm whitecaps: open sea, saved ocean, and fetch-rich liquid lakes
                if (lake.Liquid == Liquids.WaterKind && lake.Waves != null && (lake.Body == -1 || lake.Body == -2 || (lake.Body >= 0 && lake.Waves.Fetch >= 300.0))) b.Storm = Storm(lake.Waves.U10, lake.Waves.Hs / 4);
                // 2026-10-23 THE GRAVITY GRID: every body is the disc of rings round the camera's foot, out to its horizon (GpuData.Disc)
                GpuData.Disc(lake.Centre - eye, level, _view, _tanY, _aspect, (lake.Body == -1 || lake.Body == -2) && b.Fft != null, out b.DiscR, out b.DiscRings, out b.DiscS0, out b.DiscDrawn, out b.DiscAll);
                // v0.2.4: frustum-cull off-screen/behind-camera lakes (non-sea bodies only) to prevent DXGI_ERROR_DEVICE_HUNG.
                // v0.2.23: keep lakes within tileCentreR + 512 m unculled so 60 Hz game-thread _view vs 120 Hz render-thread
                // camera lag during fast scenery pans can never transiently cull a nearby or occupied lake.
                if (lake.Body >= 0 && L != null)
                {
                    double tileCentreR = 0.72 * g.N * g.Cell + 64.0;
                    var tileCentreRel = lake.Centre + (Vector3D)g.Up * level - eye;
                    double nearKeep = tileCentreR + 512.0;
                    if (tileCentreRel.LengthSquared() > nearKeep * nearKeep
                        && !GpuData.LakeInFrustum(tileCentreRel, tileCentreR, _view, _tanY, _aspect))
                    { b.DiscRings = 0; b.DiscDrawn = 0; }
                }
                // the spindrift: the sea at gale and above, seen from above its water (deep-water phase speed g Tp / 2 pi)
                if (Spindrift && (lake.Body == -1 || lake.Body == -2) && b.Storm.X >= SprayFrom && r > level) b.SprayCp = (float)(lake.Gravity * lake.Waves.Tp / (2 * Math.PI));
                b.Optic = OpticFor(m, lake.Body, lake.Name, eye - lake.Centre);
            }
            if (m != null && surf != null)
            {
                f.Man = m; f.Centre = surf.Centre; any = true;
                GpuMouths.Near(m, k, eye - surf.Centre, out f.Mouths, out f.MouthAx);   // 2026-11-09 river meets sea: the jets' places
                // 2026-10-23: every body, Hydro's too, where Hydro lets it (0.18.0 on, or no Hydro) and Water draws this planet --
                // the owner landed on EarthLike to "tons of water but zero lakes covered by our new tech": Hydro's lakes were left out
                bool all = TestAll || (HydroLink.LetsAll && SheetLakes.DrawsSub != null);
                f.All = all;
                f.Region = all ? HydroLink.Region(surf.Centre) : null;
                f.SeaAside = f.Region != null && f.Region.SeaIn && m.SeaOwner != 1;
                HydroLink.OwnRefresh();                                   // 2026-10-26 stage B part 2
                f.Own = f.Region != null ? HydroLink.OwnFor(f.Region) : null;
                // the sea past its tile (or with no tile built yet): the manifest's ocean, no waves of its own.
                // A saved /water ocean ratio is the sea the player stands in. The manifest sea is a different radius
                // (EarthLike: 61010.9 m against 60792.9 m), and the saved tile's body id is -2, so it does not count as
                // id 0. Drawing the manifest sea as well puts a second disc in the sky.
                double savedRatio;
                bool savedSea = OceanConfig.Ratios.TryGetValue(surf.PlanetId, out savedRatio) && OceanConfig.Valid(savedRatio);
                // The ocean tile is body -2, so it is not Id 0. Adding the disc anyway draws a second,
                // flat sea (the 16:05 log: "ocean 1" and "the sea"). One surface: the tile when it exists.
                if (!oceanTile && !double.IsNaN(m.SeaRadius) && (m.SeaOwner == 1 || all) && !manifestSeaTile)
                {
                    double level = savedSea && surf.Planet != null ? surf.Planet.MinimumRadius * savedRatio : m.SeaRadius * k;
                    double r = Vector3D.Distance(eye, surf.Centre);
                    Vector3D d = Vector3D.Normalize(eye - surf.Centre);
                    bool customSea = savedSea && surf.Planet != null && Math.Abs(level - m.SeaRadius * k) > 1.0;
                    if (r >= level || m.OceanNear(d) || customSea)
                    {
                        var b = f.AcquireBody();
                        b.Id = 0; b.Level = level; b.Kind = SheetLakes.BodyLiquid(m, -1); b.Name = "the sea"; b.FarDepth = FarBodies.DefaultDepth;
                        untiledSea = true;
                        Vector4 bd0, bd1; float ph;
                        GpuData.FarCodes(d, b.Kind == Liquids.WaterKind ? W.SeaWind.At(d) : SheetLakes.BodyWind, W.Emitter.Drawable(b.Kind), W.MoonLight.Code, out bd0, out bd1, out ph, rainLvl);   // 2026-10-23: the sea's wind by latitude
                        b.Bd0 = bd0; b.Bd1 = bd1; b.Phase = ph;
                        if (b.Kind == Liquids.WaterKind) b.Storm = Storm(W.SeaWind.At(d), 0);   // no waves drawn: placed by the noise alone
                        b.Optic = OpticFor(m, -1, d);   // 2026-10-31 the sea's type here
                        GpuData.Disc(surf.Centre - eye, level, _view, _tanY, _aspect, out b.DiscR, out b.DiscRings, out b.DiscS0, out b.DiscDrawn);
                    }
                }
                Vector3D ec = eye - surf.Centre;
                // the rivers: Hydro's far layer drew them; where every body is ours, they are ours too
                if (f.All && !HydroLink.HydroThere)   // 2026-10-26 the split: with Hydro loaded the rivers are Hydro's
                {
                    _groundPlanet = surf.Planet; _groundCentre = surf.Centre;
                    Func<Vector3D, double, double> ground = GpuRivers.Ground ?? FarBodies.TestGround ?? _cachedGround;
                    try
                    {
                        // the river graph as Hydro takes it: GaianProphesy's carved courses where this world has them (owner, 2026-10-23:
                        // "Hopeless Gaian was our river solution remember. We built it for making riverbeds.")
                        var rm = ProphesyLink.Rivers(m, SheetLakes.ManSub ?? m.Planet);
                        f.Rivers = GpuRivers.Frame(rm, k, ec, f.Region, f.Region != null ? HydroLink.WetAt() : null, ground, TestAll, rainLvl);
                    }
                    finally { _groundPlanet = null; }
                }
            }
            f.Falls = GpuFalls.Frame();
            // 2026-11-10 no body of Water's here (no manifest planet), but Hydro's own program has a fresh mesh: a frame for Hydro alone
            // (and its falls), so its water is drawn by its own program everywhere, not as billboards where Water has nothing
            if (!any)
            {
                System.Threading.Volatile.Write(ref _hasUntiledSea, 0);
                Vector3D hc;
                if (GpuHydro.Fresh(out hc)) { f.HydroOnly = true; f.Centre = hc; return f; }
                f.Reset();
                return null;
            }
            System.Threading.Volatile.Write(ref _hasUntiledSea, untiledSea ? 1 : 0);
            return f;
        }

        static Vector4 Storm(double u10, double sigma)
        {
            float x, y, z, w; W.StormSea.ShaderIn(u10, sigma, out x, out y, out z, out w);
            return new Vector4(x, y, z, w);
        }

        static bool Under(WaterLake lake, Vector3D eye)
        {
            var s = WaterBody.At(eye);
            return s.Hit && ReferenceEquals(s.Owner, lake) && s.Depth > 0;
        }

        /// <summary>Does the GPU draw this lake this frame (so its billboards stand down)?</summary>
        internal static bool Owns(WaterLake lake)
        {
            var f = _frame;
            if (f == null || !Live || lake == null || lake.Sheet == null) return false;
            foreach (var b in f.Bodies) if (ReferenceEquals(b.Tile, lake.Sheet)) return true;
            return false;
        }

        /// <summary>Does the GPU draw this planet's far water (Hydro's far layer then leaves Water's bodies to it)?</summary>
        internal static bool DrawsFar { get { var f = _frame; return f != null && !f.HydroOnly && f.Man != null && Live; } }
        /// <summary>Does it draw ALL of this planet's far water -- Hydro's lakes, sea and rivers too (Hydro's far layer then draws none)?</summary>
        internal static bool DrawsFarAll { get { var f = _frame; return f != null && !f.HydroOnly && f.Man != null && f.All && Live; } }

        // ------------------------------------------------------------------------------------------ the engine
        static MethodInfo _compile11, _setSrv, _setSamplers, _setSampler, _setCb, _setBlend, _setDepth, _setRaster, _setIl, _setTopo, _vsSet, _psSet, _getVs, _getPs, _getAll, _draw, _drawInst, _frameCb, _exposure, _defaultDepth, _cascadeCb, _cascades, _cascadeArray;
        static PropertyInfo _rcCtx;
        static FieldInfo _shadows, _probe, _probeClose, _probeFar, _shadowSampler, _standardSamplers, _blendPremult, _nocull, _env, _matrices, _camPos;
        static Func<Vector3D> _camGet;   // typed getter for the engine's camera position: no per-frame boxing (CameraPos)
        static Type _profileType;

        /// <summary>Every engine member the GPU water uses; game-free (test/GpuCheck resolves it against the game's VRage.Render11).</summary>
        internal static List<string> Resolve(Func<string, Type> type, out MethodInfo standard)
        {
            var miss = new List<string>(); standard = null;
            Func<string, Type> T = n => { var t = type(n); if (t == null) miss.Add("type " + n); return t; };
            var bb = T("VRageRender.MyBillboardRenderer"); var rcT = T("VRage.Render11.RenderContext.MyRenderContext");
            var stage = T("VRage.Render11.RenderContext.MyCommonStage"); var mgr = T("VRage.Render11.Common.MyManagers");
            var samplers = T("VRage.Render11.Resources.MySamplerStateManager"); var shadowsT = T("VRageRender.MyShadows");
            var cascT = T("VRageRender.MyShadowCascades"); var common = T("VRageRender.MyCommon"); var eyeA = T("VRageRender.MyEyeAdaptation");
            var blends = T("VRage.Render11.Resources.MyBlendStateManager"); var depths = T("VRage.Render11.Resources.MyDepthStencilStateManager");
            var rasters = T("VRage.Render11.Resources.MyRasterizerStateManager"); var compiler = T("VRageRender.MyShaderCompiler");
            var profile = T("VRageRender.MyShaderProfile"); var probeT = T("VRage.Render11.LightingStage.EnvironmentProbe.MyEnvironmentProbe");
            var render11 = T("VRageRender.MyRender11");
            if (miss.Count > 0) return miss;
            standard = bb.GetMethods(All).FirstOrDefault(x => x.Name == "RenderStandard" && x.GetParameters().Length == 2 && x.GetParameters()[0].ParameterType == rcT);
            _compile11 = compiler.GetMethods(All).FirstOrDefault(x => x.Name == "Compile" && x.GetParameters().Length == 11 && x.ReturnType == typeof(byte[]));
            _profileType = profile;
            _rcCtx = rcT.GetProperty("DeviceContext", All);
            _getVs = rcT.GetMethod("get_VertexShader", All); _getPs = rcT.GetMethod("get_PixelShader", All); _getAll = rcT.GetMethod("get_AllShaderStages", All);
            _setSrv = stage.GetMethods(All).FirstOrDefault(x => x.Name == "SetSrv" && x.GetParameters().Length == 2 && x.GetParameters()[0].ParameterType == typeof(int) && x.GetParameters()[1].ParameterType.Name == "ISrvBindable");
            _setSamplers = stage.GetMethods(All).FirstOrDefault(x => x.Name == "SetSamplers" && x.GetParameters().Length == 2 && x.GetParameters()[1].ParameterType.IsArray);
            _setSampler = stage.GetMethods(All).FirstOrDefault(x => x.Name == "SetSampler" && x.GetParameters().Length == 2 && x.GetParameters()[1].ParameterType.Name == "ISamplerState");
            var allT = _getAll != null ? _getAll.ReturnType : null;
            _setCb = allT == null ? null : allT.GetMethods(All).FirstOrDefault(x => x.Name == "SetConstantBuffer" && x.GetParameters().Length == 2 && x.GetParameters()[1].ParameterType.Name == "IConstantBuffer");
            _vsSet = _getVs == null ? null : _getVs.ReturnType.GetMethods(All).FirstOrDefault(x => x.Name == "Set" && x.GetParameters().Length == 1 && x.GetParameters()[0].ParameterType == typeof(VertexShader));
            _psSet = _getPs == null ? null : _getPs.ReturnType.GetMethods(All).FirstOrDefault(x => x.Name == "Set" && x.GetParameters().Length == 1 && x.GetParameters()[0].ParameterType == typeof(PixelShader));
            _setBlend = rcT.GetMethods(All).FirstOrDefault(x => x.Name == "SetBlendState" && x.GetParameters().Length == 2);
            _setDepth = rcT.GetMethods(All).FirstOrDefault(x => x.Name == "SetDepthStencilState" && x.GetParameters().Length == 2);
            _setRaster = rcT.GetMethods(All).FirstOrDefault(x => x.Name == "SetRasterizerState" && x.GetParameters().Length == 1);
            _setIl = rcT.GetMethods(All).FirstOrDefault(x => x.Name == "SetInputLayout" && x.GetParameters().Length == 1 && x.GetParameters()[0].ParameterType == typeof(InputLayout));
            _setTopo = rcT.GetMethods(All).FirstOrDefault(x => x.Name == "SetPrimitiveTopology" && x.GetParameters().Length == 1);
            _draw = rcT.GetMethods(All).FirstOrDefault(x => x.Name == "Draw" && x.GetParameters().Length == 2);
            _drawInst = rcT.GetMethods(All).FirstOrDefault(x => x.Name == "DrawInstanced" && x.GetParameters().Length == 4);
            _frameCb = common.GetMethod("get_FrameConstants", All);
            _exposure = eyeA.GetMethod("GetExposure", All, null, Type.EmptyTypes, null);
            _defaultDepth = depths.GetMethod("get_DefaultDepthState", All);
            _shadows = mgr.GetField("Shadows", All); _probe = mgr.GetField("EnvironmentProbe", All);
            _probeClose = probeT.GetField("CloseCubemapFinal", All); _probeFar = probeT.GetField("FarCubemapFinal", All);
            _cascades = shadowsT.GetMethod("get_ShadowCascades", All);
            _cascadeArray = cascT.GetMethod("get_CascadeShadowmapArray", All); _cascadeCb = cascT.GetMethod("get_CascadeConstantBuffer", All);
            _shadowSampler = samplers.GetField("Shadowmap", All); _standardSamplers = samplers.GetField("StandardSamplers", All);
            _blendPremult = blends.GetField("BlendAlphaPremult", All); _nocull = rasters.GetField("NocullRasterizerState", All);
            _env = render11.GetField("Environment", All);
            var named = new Dictionary<string, object>
            {
                { "MyBillboardRenderer.RenderStandard(rc, depthRead)", standard }, { "MyShaderCompiler.Compile(11)", _compile11 },
                { "MyRenderContext.DeviceContext", _rcCtx }, { "MyRenderContext.VertexShader", _getVs }, { "MyRenderContext.PixelShader", _getPs },
                { "MyRenderContext.AllShaderStages", _getAll }, { "MyCommonStage.SetSrv(int, ISrvBindable)", _setSrv },
                { "MyCommonStage.SetSamplers(int, ISamplerState[])", _setSamplers }, { "MyCommonStage.SetSampler(int, ISamplerState)", _setSampler },
                { "MyAllShaderStages.SetConstantBuffer(int, IConstantBuffer)", _setCb }, { "MyVertexStage.Set(VertexShader)", _vsSet },
                { "MyPixelStage.Set(PixelShader)", _psSet }, { "MyRenderContext.SetBlendState(2)", _setBlend },
                { "MyRenderContext.SetDepthStencilState(2)", _setDepth }, { "MyRenderContext.SetRasterizerState", _setRaster },
                { "MyRenderContext.SetInputLayout(InputLayout)", _setIl }, { "MyRenderContext.SetPrimitiveTopology", _setTopo },
                { "MyRenderContext.Draw(2)", _draw }, { "MyRenderContext.DrawInstanced(4)", _drawInst }, { "MyCommon.FrameConstants", _frameCb },
                { "MyEyeAdaptation.GetExposure()", _exposure }, { "MyDepthStencilStateManager.DefaultDepthState", _defaultDepth },
                { "MyManagers.Shadows", _shadows }, { "MyManagers.EnvironmentProbe", _probe }, { "MyEnvironmentProbe.CloseCubemapFinal", _probeClose },
                { "MyEnvironmentProbe.FarCubemapFinal", _probeFar }, { "MyShadows.ShadowCascades", _cascades },
                { "MyShadowCascades.CascadeShadowmapArray", _cascadeArray }, { "MyShadowCascades.CascadeConstantBuffer", _cascadeCb },
                { "MySamplerStateManager.Shadowmap", _shadowSampler }, { "MySamplerStateManager.StandardSamplers", _standardSamplers },
                { "MyBlendStateManager.BlendAlphaPremult", _blendPremult }, { "MyRasterizerStateManager.NocullRasterizerState", _nocull },
                { "MyRender11.Environment", _env },
            };
            foreach (var kv in named) if (kv.Value == null) miss.Add(kv.Key);
            _setSrvD = Fast<Action<object, int, object>>(_setSrv);
            _setTopoD = Fast<Action<object, PrimitiveTopology>>(_setTopo);
            _drawD = Fast<Action<object, int, int>>(_draw);
            _drawInstD = Fast<Action<object, int, int, int, int>>(_drawInst);
            if (standard != null && (standard.GetParameters()[0].Name != "rc" || standard.GetParameters()[1].Name != "depthRead")) miss.Add("RenderStandard's parameters are not (rc, depthRead)");
            return miss;
        }

        // ------------------------------------------------------------------------------------------ before the atmosphere
        // 2026-10-23 (owner: "we need to work on how water looks from orbit"; "we are rendering volumetric clouds. dont fuck that up").
        // Read out of VRage.Render11 IL (build b4a6502f): MyTransparentRendering.Render calls MyAtmosphereRenderer.RenderGBuffer first,
        // and RenderGBuffer draws, per atmosphere, the atmosphere (AtmosphereGBuffer.hlsl: ADDED to MyGBuffer.LBuffer, its path ending
        // at the depth buffer's point) and then that atmosphere's clouds (MyCloudRenderer.Render: DepthTestReadOnly, BlendTransparent,
        // its own targets, states and b1). The water drawn in the billboard pass after all that had no haze and painted over every
        // cloud below the camera. A prefix on RenderGBuffer draws it first instead, into the LBuffer with the main depth written
        // (GpuShader: HW_Pass), so the game's own atmosphere hazes it and the clouds -- whoever draws them -- go over it. Nothing of the
        // atmosphere's or the clouds' is changed or bound by this: RenderGBuffer and MyCloudRenderer.Render set every target, state,
        // shader and constant buffer they use themselves; what the transparent pass set before (b4 = CascadeConstantBufferOld) is put
        // back. The water reads a copy of the depth (t1, as the game's own DsTheSecondLayer is made) and of the lit scene (t3, as
        // Hydro's SceneRefraction makes it). Multisampling on, a missing member or any failure: the billboard pass draws it as before.
        static MethodInfo _srvGet, _dsSrvStencil, _releaseI, _setRtvNull, _atmoGBuffer, _gbDepth, _gbLBuffer, _dsDsv, _dsSrv, _resSize, _borrowDs, _borrowRtv, _copy, _setRtv2, _screenVp, _msaa, _cascadeCbOld, _lbFormat;
        static FieldInfo _stageSrvs, _gbMain, _pool, _depthTestRo, _settings, _settingsUser, _hqDepth;
        static bool _drewPre;
        internal static bool PreReady;
        internal static int PreDraws, PreFailures;
        internal static string PreFault;

        internal static List<string> ResolvePre(Func<string, Type> type)
        {
            var miss = new List<string>();
            Func<string, Type> T = n => { var t = type(n); if (t == null) miss.Add("type " + n); return t; };
            var atmo = T("VRageRender.MyAtmosphereRenderer"); var gb = T("VRage.Render11.Resources.MyGBuffer"); var ds = T("VRage.Render11.Resources.IDepthStencil");
            var res = T("VRage.Render11.Resources.IResource"); var mgr = T("VRage.Render11.Common.MyManagers"); var rcT = T("VRage.Render11.RenderContext.MyRenderContext");
            var depths = T("VRage.Render11.Resources.MyDepthStencilStateManager"); var render11 = T("VRageRender.MyRender11"); var cascT = T("VRageRender.MyShadowCascades");
            if (miss.Count > 0) return miss;
            _atmoGBuffer = atmo.GetMethods(All).FirstOrDefault(x => x.Name == "RenderGBuffer" && x.GetParameters().Length == 1 && x.GetParameters()[0].ParameterType == rcT);
            _gbMain = gb.GetField("Main", All); _gbDepth = gb.GetMethod("get_DepthStencil", All); _gbLBuffer = gb.GetMethod("get_LBuffer", All); _lbFormat = gb.GetMethod("get_LBufferFormat", All);
            _dsDsv = ds.GetMethod("get_Dsv", All); _dsSrv = ds.GetMethod("get_SrvDepth", All); _resSize = res.GetMethod("get_Size", All);
            _pool = mgr.GetField("RwTexturesPool", All);
            _borrowDs = _pool == null ? null : _pool.FieldType.GetMethods(All).FirstOrDefault(x => x.Name == "BorrowDepthStencil" && x.GetParameters().Length == 6);
            _borrowRtv = _pool == null ? null : _pool.FieldType.GetMethods(All).FirstOrDefault(x => x.Name == "BorrowRtv" && x.GetParameters().Length == 4);
            _copy = rcT.GetMethods(All).FirstOrDefault(x => x.Name == "CopyResource" && x.GetParameters().Length == 2 && x.GetParameters()[0].ParameterType.Name == "IResource" && x.GetParameters()[1].ParameterType.Name == "IResource");
            _setRtv2 = rcT.GetMethods(All).FirstOrDefault(x => x.Name == "SetRtv" && x.GetParameters().Length == 2 && x.GetParameters()[0].ParameterType.Name == "IDsvBindable" && x.GetParameters()[1].ParameterType.Name == "IRtvBindable");
            _screenVp = rcT.GetMethod("SetScreenViewport", All, null, Type.EmptyTypes, null);
            _setRtvNull = rcT.GetMethod("SetRtvNull", All, null, Type.EmptyTypes, null);
            var stageT = T("VRage.Render11.RenderContext.MyCommonStage");
            _stageSrvs = stageT == null ? null : stageT.GetField("m_srvs", All);
            _dsSrvStencil = ds.GetMethod("get_SrvStencil", All);
            var srvB = T("VRage.Render11.Resources.ISrvBindable");
            _srvGet = srvB == null ? null : srvB.GetMethod("get_Srv", All);
            var borrowedT = T("VRage.Render11.Resources.IBorrowedSrvTexture");
            _releaseI = borrowedT == null ? null : borrowedT.GetMethod("Release", All, null, Type.EmptyTypes, null);
            _msaa = render11.GetMethod("get_MultisamplingEnabled", All);
            _depthTestRo = depths.GetField("DepthTestReadOnly", All);
            _ignoreDepth = depths.GetField("IgnoreDepthStencil", All);   // 2026-11-10 the falls' own soft depth test
            _cascadeCbOld = cascT.GetMethod("get_CascadeConstantBufferOld", All);
            _settings = render11.GetField("Settings", All);
            _settingsUser = _settings == null ? null : _settings.FieldType.GetField("User", All);
            _hqDepth = _settingsUser == null ? null : _settingsUser.FieldType.GetField("HqDepth", All);
            var named = new Dictionary<string, object>
            {
                { "MyAtmosphereRenderer.RenderGBuffer(rc)", _atmoGBuffer }, { "MyGBuffer.Main", _gbMain }, { "MyGBuffer.DepthStencil", _gbDepth },
                { "MyGBuffer.LBuffer", _gbLBuffer }, { "MyGBuffer.LBufferFormat", _lbFormat }, { "IDepthStencil.Dsv", _dsDsv }, { "IDepthStencil.SrvDepth", _dsSrv },
                { "IResource.Size", _resSize }, { "MyManagers.RwTexturesPool", _pool }, { "BorrowDepthStencil(6)", _borrowDs }, { "BorrowRtv(4)", _borrowRtv },
                { "MyRenderContext.CopyResource(IResource, IResource)", _copy }, { "MyRenderContext.SetRtv(IDsvBindable, IRtvBindable)", _setRtv2 },
                { "MyRenderContext.SetScreenViewport()", _screenVp }, { "MyRender11.MultisamplingEnabled", _msaa },
                { "MyDepthStencilStateManager.DepthTestReadOnly", _depthTestRo }, { "MyShadowCascades.CascadeConstantBufferOld", _cascadeCbOld },
                { "MyRender11.Settings.User.HqDepth", _hqDepth },
                { "MyRenderContext.SetRtvNull()", _setRtvNull }, { "MyCommonStage.m_srvs", _stageSrvs }, { "IDepthStencil.SrvStencil", _dsSrvStencil }, { "ISrvBindable.Srv", _srvGet }, { "IBorrowedSrvTexture.Release()", _releaseI },
            };
            foreach (var kv in named) if (kv.Value == null) miss.Add(kv.Key);
            _copyD = Fast<Action<object, object, object>>(_copy);
            _setRtv2D = Fast<Action<object, object, object>>(_setRtv2);
            _screenVpD = Fast<Action<object>>(_screenVp);
            _setRtvNullD = Fast<Action<object>>(_setRtvNull);
            return miss;
        }

        static void Unread(object stage, object depth)
        {
            var cache = _stageSrvs.GetValue(stage) as ShaderResourceView[];
            if (cache == null) return;
            object a = _dsSrv.Invoke(depth, null), b = _dsSrvStencil.Invoke(depth, null);
            var da = a == null ? null : _srvGet.Invoke(a, null) as ShaderResourceView;
            var db = b == null ? null : _srvGet.Invoke(b, null) as ShaderResourceView;
            for (int i = 0; i < cache.Length; i++)
                if (cache[i] != null && (ReferenceEquals(cache[i], da) || ReferenceEquals(cache[i], db))) SetSrvFast(stage, i, null);
        }

        static void BeforeAtmosphere(object __0)
        {
            object rc = __0;
            var f = _frame;
            if (!PreReady || f == null || Off || Fault != null || rc == null) return;
            if ((bool)_msaa.Invoke(null, null)) return;                       // no resolve route: the billboard pass draws it
            object depthCopy = null, sceneCopy = null; DeviceContext ctx = null;
            long cpu0 = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                if (!Ensure()) return;
                ctx = _rcCtx.GetValue(rc, null) as DeviceContext;
                if (ctx == null) throw new InvalidOperationException("the render context has no device context");
                GpuTimer.FrameStart(); GpuTimer.Mark(ctx, 0);
                object main = _gbMain.GetValue(null);
                object depth = _gbDepth.Invoke(main, null), lbuffer = _gbLBuffer.Invoke(main, null);
                object pool = _pool.GetValue(null);
                var size = (VRageMath.Vector2I)_resSize.Invoke(depth, null);
                bool hq = (bool)_hqDepth.GetValue(_settingsUser.GetValue(_settings.GetValue(null)));
                depthCopy = _borrowDs.Invoke(pool, new object[] { "HopelessWater.DepthBeforeAtmosphere", size.X, size.Y, hq, 1, 0 });
                CopyFast(rc, depth, depthCopy);
                sceneCopy = _borrowRtv.Invoke(pool, new object[] { "HopelessWater.SceneBeforeAtmosphere", _lbFormat.Invoke(main, null), 1, 0 });
                CopyFast(rc, lbuffer, sceneCopy);
                ScreenVpFast(rc);
                // the depth is about to be bound for writing: Direct3D unbinds it from any shader stage that still reads it, behind the
                // engine's cache (MyCommonStage.m_srvs), which would then skip the atmosphere's own SetSrvs(0, gbuffer) as unchanged
                // and leave its depth unbound. Unbind it through the engine first.
                Unread(Ps(rc), depth); Unread(Vs(rc), depth);
                SetRtv2Fast(rc, _dsDsv.Invoke(depth, null), lbuffer);
                object ps = Ps(rc);
                SetSrvFast(ps, 3, sceneCopy);
                GpuTimer.Mark(ctx, 1);
                try
                {
                    DrawAll(rc, ctx, f, _dsSrv.Invoke(depthCopy, null), true);
                }
                finally { GpuWave4.Unbind(ctx); }
                GpuTimer.Mark(ctx, 9);
                _drewPre = true;
            }
            catch (Exception ex)
            {
                PreFailures++;
                PreFault = Describe(ex);
                if (PreFailures >= 3) { PreReady = false; Log.Line("gpu water: OFF before the atmosphere after " + PreFailures + " failures (drawn in the billboard pass again) -- " + ex); }
                else Log.Line("gpu water: a frame before the atmosphere failed -- " + PreFault);
            }
            finally
            {
                GpuData.PrePass = false;
                GpuTimer.Cpu((System.Diagnostics.Stopwatch.GetTimestamp() - cpu0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
                try
                {
                    object ps = Ps(rc);
                    SetSrvFast(ps, 1, null);
                    SetSrvFast(ps, 3, null);
                    // what MyTransparentRendering.Render bound before RenderGBuffer, for the passes after it
                    _setCb.Invoke(_getAll.Invoke(rc, null), new object[] { 4, _cascadeCbOld.Invoke(_cascades.Invoke(_shadows.GetValue(null), null), null) });
                    SetRtvNullFast(rc);
                }
                catch { }
                if (depthCopy != null) try { _releaseI.Invoke(depthCopy, null); } catch { }
                if (sceneCopy != null) try { _releaseI.Invoke(sceneCopy, null); } catch { }
            }
        }

        /// <summary>The same sea draw, scheduled by RevRenderBus. The bus owns the scene and depth copies,
        /// the depth unbind, and the cascade-constant restore. This method does not borrow or release them.</summary>
        internal static void BusBeforeAtmosphere(RevRenderBus.StageContext sc)
        {
            object rc = sc.RenderContext;
            var f = _frame;
            if (!PreReady || f == null || Off || Fault != null || rc == null || sc.Msaa) return;
            DeviceContext ctx = sc.DeviceContext;
            long cpu0 = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                if (!Ensure()) return;
                if (ctx == null) throw new InvalidOperationException("the render context has no device context");
                GpuTimer.FrameStart(); GpuTimer.Mark(ctx, 0);
                object depthCopy = sc.GetDepthCopy();
                object sceneCopy = sc.GetSceneCopy();
                if (depthCopy == null || sceneCopy == null || sc.DepthStencil == null || sc.LBuffer == null)
                    throw new InvalidOperationException("the render bus did not lend a scene and a depth copy");
                ScreenVpFast(rc);
                Unread(Ps(rc), sc.DepthStencil); Unread(Vs(rc), sc.DepthStencil);
                SetRtv2Fast(rc, _dsDsv.Invoke(sc.DepthStencil, null), sc.LBuffer);
                SetSrvFast(Ps(rc), 3, sceneCopy);
                GpuTimer.Mark(ctx, 1);
                DrawAll(rc, ctx, f, _dsSrv.Invoke(depthCopy, null), true);
                GpuTimer.Mark(ctx, 9);
                _drewPre = true;
            }
            catch (Exception ex)
            {
                PreFailures++;
                PreFault = Describe(ex);
                if (PreFailures >= 3) { PreReady = false; Log.Line("gpu water: OFF before the atmosphere after " + PreFailures + " failures (drawn in the billboard pass again) -- " + ex); }
                else Log.Line("gpu water: a frame before the atmosphere failed -- " + PreFault);
            }
            finally
            {
                GpuData.PrePass = false;
                GpuTimer.Cpu((System.Diagnostics.Stopwatch.GetTimestamp() - cpu0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
                try
                {
                    object ps = Ps(rc);
                    SetSrvFast(ps, 1, null);
                    SetSrvFast(ps, 3, null);
                }
                catch { }
                if (ctx != null)
                {
                    try { GpuWave4.Unbind(ctx); } catch { }
                    try { RevRenderBus.RenderBus.UnbindOwned(WaterRenderBus.Owner, ctx); } catch { }
                }
            }
        }

        internal static void BusAfterBillboards(RevRenderBus.StageContext sc)
        {
            DeviceContext ctx = sc.DeviceContext;
            try
            {
                AfterStandard(sc.RenderContext, sc.Payload);
            }
            finally { GpuWave4.Unbind(ctx); }
        }

        internal static void TryInit(Harmony harmony)
        {
            // 2026-10-24 THE INTERACTION FIELD FOR HOPELESS HYDRO (mscorlib types only):
            //   "HopelessWater.WakeAt/1"       Func<double, double, double, double[]>: the field at a world point -- {h (m), its gradient
            //                                  (world, per metre: 3), foam (0..1)} -- or null where it does not reach (GpuWake.At)
            //   "HopelessWater.Interaction/1"  Func<bool>: Water's interaction is running -- its sources push both mods' water and
            //                                  make the splashes, so Hydro's own wake and splash stand aside
            AppDomain.CurrentDomain.SetData("HopelessWater.WakeAt/1", (Func<double, double, double, double[]>)((x, y, z) => WakesOff ? null : GpuWake.At(new Vector3D(x, y, z))));
            SeaBridge.Publish();   // 2026-10-25 stage B of the hybrid shore: Water's sea for Hydro's columns
            AppDomain.CurrentDomain.SetData("HopelessWater.Interaction/1", (Func<bool>)(() => !WakesOff && !Off && GpuWake.Ready && GpuWake.Latest != null && Environment.TickCount - WakeTick < 1000));
            try
            {
                MethodInfo standard;
                var miss = Resolve(n => AccessTools.TypeByName(n), out standard);
                if (miss.Count > 0) { Fault = "missing " + string.Join(", ", miss); Log.Line("gpu water: OFF -- the game's renderer does not have: " + string.Join(", ", miss)); GpuWave4.RevokeOceanShore(); return; }
                bool onBus = false;
                try { onBus = WaterRenderBus.TryAttach(s => Log.Line(s)); }
                catch (Exception ex) { onBus = false; Log.Line("gpu water: RevRenderBus did not take the sea -- " + ex.Message); }
                if (!onBus)
                {
                    var post = new HarmonyMethod(typeof(GpuWater).GetMethod("AfterStandard", All)) { priority = Priority.First };
                    harmony.Patch(standard, postfix: post);
                }
                // Standard wash and additive shafts both use the private batch renderer.
                var batch = standard.DeclaringType.GetMethods(All).FirstOrDefault(m =>
                    m.Name == "Render" && m.IsPrivate && m.GetParameters().Length == 5 &&
                    m.GetParameters()[0].ParameterType == standard.GetParameters()[0].ParameterType &&
                    m.GetParameters()[4].ParameterType == typeof(bool));
                var pre = new HarmonyMethod(typeof(GpuWater).GetMethod("BindRoomBillboards", All)) { priority = Priority.First };
                var clear = new HarmonyMethod(typeof(GpuWater).GetMethod("ClearRoomBillboards", All)) { priority = Priority.Last };
                if (batch != null) harmony.Patch(batch, prefix: pre, finalizer: clear);
                else Log.Line("gpu water: HDR billboard bindings unavailable -- missing private MyBillboardRenderer.Render");
                Hooked = Harmony.GetPatchInfo(standard) != null;
                try
                {
                    var missPre = ResolvePre(n => AccessTools.TypeByName(n));
                    if (missPre.Count > 0) Log.Line("gpu water: not before the atmosphere -- the game's renderer does not have: " + string.Join(", ", missPre) + " (drawn in the billboard pass)");
                    else if (onBus)
                    {
                        PreReady = RevRenderBus.RenderBus.IsStageHooked(RevRenderBus.RenderStage.BeforeAtmosphere);
                        Log.Line("gpu water: " + (PreReady ? "drawn before the atmosphere by RevRenderBus: the game's haze over it, the clouds over it" : "the render bus did not hook the atmosphere -- drawn in the billboard pass"));
                    }
                    else
                    {
                        harmony.Patch(_atmoGBuffer, prefix: new HarmonyMethod(typeof(GpuWater).GetMethod("BeforeAtmosphere", All)) { priority = Priority.First });
                        PreReady = Harmony.GetPatchInfo(_atmoGBuffer) != null;
                        Log.Line("gpu water: " + (PreReady ? "drawn before the atmosphere (a prefix on MyAtmosphereRenderer.RenderGBuffer): the game's haze over it, the clouds over it" : "the atmosphere hook did not attach -- drawn in the billboard pass"));
                    }
                }
                catch (Exception ex) { PreReady = false; Log.Line("gpu water: not before the atmosphere -- " + ex.Message); }
                if (onBus) Hooked = true;
                Log.Line(onBus
                    ? "gpu water: the billboard fallback is a RevRenderBus pass after the standard billboards; the sea, the lakes and the far lakes are drawn on the GPU"
                    : "gpu water: " + (Hooked ? "attached to the standard billboard pass (a postfix on MyBillboardRenderer.RenderStandard, before the scene copy is released); the sea, the lakes and the far lakes are drawn on the GPU"
                                                 : "the hook did not attach -- the billboards draw the water"));
            }
            catch (Exception ex) { Fault = ex.Message; Log.Line("gpu water: OFF -- " + ex); GpuWave4.RevokeOceanShore(); }
        }

        // ------------------------------------------------------------------------------------------ the render thread
        static DxDevice _device;
        static IntPtr _devicePtr;
        static VertexShader _vs; static PixelShader _ps; static bool _shaderTried; static bool _shaderShadow;
        static DxBuffer _cb, _patchBuf, _riverBuf; static ShaderResourceView _patchSrv, _riverSrv;
        static Manifest _maskFor; static Texture2D _oceanTex, _lakeTex; static ShaderResourceView _oceanSrv, _lakeSrv;
        static readonly Dictionary<SheetLake, ShaderResourceView[]> _tiles = new Dictionary<SheetLake, ShaderResourceView[]>();
        static readonly Dictionary<SheetLake, int> _tileIce = new Dictionary<SheetLake, int>();   // 2026-10-26: the live ice version each tile was uploaded with
        static readonly Dictionary<SheetLake, int> _tileTerrain = new Dictionary<SheetLake, int>();
        static readonly Dictionary<string, ShaderResourceView> _atlas = new Dictionary<string, ShaderResourceView>();
        static readonly float[] Cb = new float[GpuData.CbFloats];
        static ShaderResourceView _empty2D;
        static int _faultCount;

        // The sea's Fourier field and tangent frame for the billboards' shafts, kept from this frame's sea draw.
        static readonly float[] _fftKeep = new float[16];
        static readonly float[] _fftBasisKeep = new float[8];
        static ShaderResourceView _keepFftSrv;
        static readonly int[] UnbindSlots = { GpuShader.OceanSlot, GpuShader.LakeSlot, GpuShader.TileGroundSlot, GpuShader.TileWetSlot, GpuShader.PatchSlot, GpuShader.RiverSlot, GpuShader.FftSlot, GpuShader.LeanSlot, GpuShader.WakeSlot, GpuShader.OwnSlot, GpuShader.SurfSlot, GpuShader.ShoreFieldSlot, GpuShader.CoastSlot, GpuShader.FineIdxSlot, GpuShader.FineAtlasSlot };

        static void KeepFft(ShaderResourceView srv, GpuBody body)
        {
            if (srv == null || srv.IsDisposed || Cb[GpuData.FftTAt] < 0.5f) return;
            Array.Copy(Cb, GpuData.FftAt, _fftKeep, 0, 16);
            Array.Copy(Cb, GpuData.E1At, _fftBasisKeep, 0, _fftBasisKeep.Length);
            _keepFftSrv = srv;
            UnderwaterEnvironmentPass.PublishLiveFft(srv, _fftKeep, _fftBasisKeep, body.Lake, body.FftScale);
        }

        static void ClearKeptFft()
        {
            _keepFftSrv = null;
            Array.Clear(_fftKeep, 0, _fftKeep.Length);
            Array.Clear(_fftBasisKeep, 0, _fftBasisKeep.Length);
            UnderwaterEnvironmentPass.ClearLiveFft();
        }

        // 2026-12-14 The render-thread calls below were MethodInfo.Invoke with a fresh object[] (and boxed ints/enum) every draw. Each is compiled once
        // into a typed delegate (Fast); if compilation ever fails the delegate stays null and the reflected call is made as before.
        static Action<object, int, object> _setSrvD;
        static Action<object, PrimitiveTopology> _setTopoD;
        static Action<object, int, int> _drawD;
        static Action<object, int, int, int, int> _drawInstD;
        static Action<object, object, object> _copyD, _setRtv2D;
        static Action<object> _screenVpD, _setRtvNullD;

        /// <summary>An instance method as a typed delegate (target first, then the method's parameters; each converted to its declared type). Null when it cannot be built.</summary>
        static TD Fast<TD>(MethodInfo m) where TD : class
        {
            if (m == null || m.IsStatic) return null;
            try
            {
                var dp = typeof(TD).GetMethod("Invoke").GetParameters();
                var mp = m.GetParameters();
                if (dp.Length != mp.Length + 1) return null;
                var ps = new ParameterExpression[dp.Length];
                for (int i = 0; i < ps.Length; i++) ps[i] = Expression.Parameter(dp[i].ParameterType);
                var args = new Expression[mp.Length];
                for (int j = 0; j < args.Length; j++)
                    args[j] = ps[j + 1].Type == mp[j].ParameterType ? (Expression)ps[j + 1] : Expression.Convert(ps[j + 1], mp[j].ParameterType);
                return Expression.Lambda<TD>(Expression.Call(Expression.Convert(ps[0], m.DeclaringType), m, args), ps).Compile();
            }
            catch (Exception) { return null; }
        }

        static void SetSrvFast(object stage, int slot, object srv) { var d = _setSrvD; if (d != null) d(stage, slot, srv); else _setSrv.Invoke(stage, new object[] { slot, srv }); }
        static void SetTopoFast(object rc, PrimitiveTopology t) { var d = _setTopoD; if (d != null) d(rc, t); else _setTopo.Invoke(rc, new object[] { t }); }
        static void DrawFast(object rc, int count, int start) { var d = _drawD; if (d != null) d(rc, count, start); else _draw.Invoke(rc, new object[] { count, start }); }
        static void DrawInstFast(object rc, int count, int instances, int start, int startInstance) { var d = _drawInstD; if (d != null) d(rc, count, instances, start, startInstance); else _drawInst.Invoke(rc, new object[] { count, instances, start, startInstance }); }
        static void CopyFast(object rc, object dst, object src) { var d = _copyD; if (d != null) d(rc, dst, src); else _copy.Invoke(rc, new object[] { dst, src }); }
        static void SetRtv2Fast(object rc, object dsv, object rtv) { var d = _setRtv2D; if (d != null) d(rc, dsv, rtv); else _setRtv2.Invoke(rc, new object[] { dsv, rtv }); }
        static void ScreenVpFast(object rc) { var d = _screenVpD; if (d != null) d(rc); else _screenVp.Invoke(rc, null); }
        static void SetRtvNullFast(object rc) { var d = _setRtvNullD; if (d != null) d(rc); else _setRtvNull.Invoke(rc, null); }

        /// <summary>The engine's camera position without the boxing of FieldInfo.GetValue (compiled once in Ensure; reflection if that failed).</summary>
        static Vector3D CameraPos()
        {
            var get = _camGet;
            if (get != null)
            {
                try { return get(); }
                catch (Exception) { _camGet = null; }
            }
            return (Vector3D)_camPos.GetValue(_matrices.GetValue(_env.GetValue(null)));
        }

        static void BindRoomBillboards(object __0, bool __4)
        {
            if (__4) return; // LDR and post-processing billboards do not draw water.
            object rc = __0;
            if (rc == null) return;
            try
            {
                var context = _rcCtx.GetValue(rc, null) as DeviceContext;
                if (context == null) return;
                var camera = CameraPos();
                IntPtr devicePtr;
                // Never using-dispose context.Device: SharpDX DeviceChild caches Device__; Dispose nulls ctx.Device for every pass on this context.
                var dev = context.Device;
                if (dev == null || (devicePtr = dev.NativePointer) == IntPtr.Zero) return;
                GridWaterMask.Bind(context, dev, camera);
                GpuWave4.BindBillboards(context, devicePtr, camera, Cb);
                GpuWave4.PublishOceanShore(_frame);
                if (_cb != null && _devicePtr == devicePtr)
                {
                    var fftSrv = _keepFftSrv;
                    bool fftLive = _frame != null && !Off && Fault == null && fftSrv != null && !fftSrv.IsDisposed;
                    if (fftLive)
                    {
                        Array.Copy(_fftKeep, 0, Cb, GpuData.FftAt, _fftKeep.Length);
                        Array.Copy(_fftBasisKeep, 0, Cb, GpuData.E1At, _fftBasisKeep.Length);
                    }
                    else
                    {
                        Array.Clear(Cb, GpuData.FftAt, _fftKeep.Length);
                        Array.Clear(Cb, GpuData.E1At, _fftBasisKeep.Length);
                    }
                    Upload(context);
                    context.PixelShader.SetConstantBuffer(GpuShader.CbSlot, _cb);   // the billboards read Wave 4D (and the sea's FFT for the shafts) from b12
                    context.PixelShader.SetShaderResource(GpuShader.FftSlot, fftLive ? fftSrv : null);
                    if (!Off && Fault == null && _foamSrv != null)
                    {
                        context.PixelShader.SetShaderResource(GpuShader.FoamTexSlot, _foamSrv);
                        context.PixelShader.SetSampler(GpuShader.LeanSampler, LeanSampler());
                    }
                }
            }
            catch { ClearRoomBillboards(rc, __4); }
        }

        static void ClearRoomBillboards(object __0, bool __4)
        {
            if (__4) return;
            object rc = __0;
            if (rc == null) return;
            try
            {
                var context = _rcCtx.GetValue(rc, null) as DeviceContext;
                if (context != null)
                {
                    // each slot on its own: one throwing must not leave the rest bound
                    try { context.PixelShader.SetShaderResource(GridWaterMask.Slot, null); } catch { }
                    GpuWave4.Unbind(context);
                    try { context.PixelShader.SetShaderResource(GpuShader.FftSlot, null); } catch { }
                    UnbindFoam(context);
                    try { context.PixelShader.SetConstantBuffer(GpuShader.CbSlot, null); } catch { }
                }
            }
            catch { } // The device may have gone away during this draw.
        }

        static void AfterStandard(object rc, object depthRead)
        {
            // 2026-10-23: drawn before the atmosphere this frame already (BeforeAtmosphere); this is the fallback when that pass is off or failed
            if (_drewPre) { _drewPre = false; return; }
            var f = _frame;
            if (!_standardSeen) { _standardSeen = true; Log.Line("gpu water: the billboard pass hook runs (" + (f == null ? "no frame yet" : "a frame") + (Off ? ", off" : "") + (Fault != null ? ", fault: " + Fault : "") + ")"); }
            if (f == null || Off || Fault != null || rc == null) return;
            try
            {
                if (!Ensure()) return;
                var ctx = _rcCtx.GetValue(rc, null) as DeviceContext;
                if (ctx == null) throw new InvalidOperationException("the render context has no device context");
                GpuTimer.FrameStart(); GpuTimer.Mark(ctx, 0); GpuTimer.Mark(ctx, 1);
                DrawAll(rc, ctx, f, depthRead, false);
                GpuTimer.Mark(ctx, 9);
            }
            catch (Exception ex)
            {
                _faultCount++;
                if (_faultCount >= 3) { Fault = ex.Message; Log.Line("gpu water: OFF after " + _faultCount + " failures (the billboards draw the water again) -- " + ex); _frame = null; GpuWave4.RevokeOceanShore(); WaterSurfaceMap.Clear(); }
                else Log.Line("gpu water: a frame failed -- " + Describe(ex));
            }
        }

        /// <summary>The exception and what it wraps (a reflected call's TargetInvocationException says nothing on its own).</summary>
        static string Describe(Exception ex)
        {
            var inner = ex; while (inner is TargetInvocationException && inner.InnerException != null) inner = inner.InnerException;
            return ReferenceEquals(inner, ex) ? ex.Message : ex.Message + " -> " + inner.GetType().Name + ": " + inner.Message + " " + (inner.StackTrace ?? "").Split('\n').FirstOrDefault();
        }

        /// <summary>Every body, patch and river of the frame. pre: drawn before the atmosphere into the lit scene with the depth
        /// written (the spray tests it and does not write).</summary>
        static void DrawAll(object rc, DeviceContext ctx, GpuFrame f, object depthRead, bool pre)
        {
                _tileUploadsThisFrame = 0;
                ClearKeptFft();
                if (!BindDevice(ctx)) return;
                if (_vs == null || _cb == null) { if (!Ensure()) return; }
                ServiceFftHold(ctx);
                GpuSurfDrive.Window leased = null;
                int surfSlot = -1;
                bool haveSurf = GpuSurfDrive.OceanSolverEnabled && !GpuSurfDrive.Off
                    && f.SurfBody != null && f.WakeKey != null && GpuSurfDrive.TryAcquireRead(f.WakeKey, out leased, out surfSlot);
                if (haveSurf) f.Surf = leased;
                else f.Surf = null;
                string stage = pre ? "BeforeAtmosphere" : "AfterBillboards";
                WaterRenderBus.Trace(stage, "water begin");
                try
                {
                if (f.Man != null && !ReferenceEquals(_maskFor, f.Man)) MakeMasks(f.Man);
                Vector3D cam = CameraPos();
                Vector3D rel = f.Centre - cam;
                GpuData.PrePass = pre;
                Bind(rc, ctx, depthRead);
                GpuWave4.BindSea(ctx, _device != null ? _device.NativePointer : IntPtr.Zero, cam, Cb);
                ctx.PixelShader.SetShaderResource(GpuShader.FoamTexSlot, _foamSrv);
                if (_foamSrv != null) ctx.PixelShader.SetSampler(GpuShader.LeanSampler, LeanSampler());
                GpuWave4.PublishOceanShore(f);
                WaterSurfaceMap.UploadAndPublish(ctx, _device);
                GridWaterMask.Bind(ctx, _device, cam);
                ctx.PixelShader.SetShaderResource(GpuShader.OwnSlot, OwnUpload(f.Own) ?? _empty2D);   // 2026-10-26 Hydro's shallows
                WakeFrame(ctx, f);
                int drawn = 0, keptFftPrio = 0; bool markedSurf = false;
                int shownPrio = 0; double coastLevel; long coastPlanet;
                ShaderResourceView coastSrv = ServiceCoast(out coastLevel, out coastPlanet);
                GpuData.TickPresent(f.Time);
                // v0.2.4: process f.SurfBody first (zero-alloc index order) so SurfFrame + GpuTimer.Mark(3) always run
                // strictly before any body's gravity-grid draw; if no SurfBody, Mark(3) immediately before the loop so
                // GpuTimer timestamps 2 <= 3 <= 4 <= 5 stay strictly monotonic on lake-only planets (e.g. Paradise).
                int surfIdx = -1;
                if (f.SurfBody != null && f.Surf != null)
                {
                    for (int si = 0; si < f.Bodies.Count; si++)
                        if (ReferenceEquals(f.Bodies[si], f.SurfBody)) { surfIdx = si; break; }
                }
                if (surfIdx < 0)
                {
                    SurfOff(ctx);
                    GpuTimer.Mark(ctx, 3);
                    markedSurf = true;
                }
                GpuBody sprayBody = null;
                FftSea.Pair sprayPair = null;
                float sprayFrac = 0f;
                bool sprayFftOn = false, sprayFftHold = false;
                ShaderResourceView sprayFftSrv = null, sprayLeanSrv = null;
                ShaderResourceView[] sprayTile = null;
                bool sprayFineTile = false;
                double activeSeaLevel = double.NaN, eyeSurfaceLevel = double.NaN;
                for (int ai = 0; ai < f.Bodies.Count; ai++)
                {
                    var cand = f.Bodies[ai];
                    if (cand == null) continue;
                    if (IsOceanBody(cand) && (double.IsNaN(activeSeaLevel) || cand.Level > activeSeaLevel))
                        activeSeaLevel = cand.Level;
                    if (cand.EyeDepth > -1e5f && (double.IsNaN(eyeSurfaceLevel) || cand.Level > eyeSurfaceLevel))
                        eyeSurfaceLevel = cand.Level;
                }
                FftSea.Pair lastLivePair = null, lastSelected = null;
                long lastStampA = 0, lastStampB = 0;
                bool lastPinned = false, lastFracValid = false;
                float lastDrawFrac = 0f;
                for (int bi = 0; bi < f.Bodies.Count; bi++)
                {
                    var b = surfIdx > 0 ? (bi == 0 ? f.Bodies[surfIdx] : (bi <= surfIdx ? f.Bodies[bi - 1] : f.Bodies[bi])) : f.Bodies[bi];
                    if (ShouldSkipBody(f, b, activeSeaLevel, eyeSurfaceLevel)) continue;
                    bool isPriority = b.Id <= 0f || ReferenceEquals(b, f.SurfBody);
                    var tile = b.Tile != null ? Tile(b.Tile, isPriority) : null;
                    // v0.2.4: if a brand-new non-priority lake tile was deferred by the 1-upload/frame throttle,
                    // skip drawing it cleanly this frame instead of binding null tile SRVs.
                    if (b.Tile != null && tile == null) continue;
                    bool fineTile = tile != null && tile.Length > 3 && tile[2] != null && tile[3] != null;
                    ShaderResourceView shoreTileSrv = tile != null && tile.Length > 4 ? tile[4] : null;
                    b.FineSub = fineTile ? b.Tile.Sub : 0;
                    b.CoastOn = coastSrv != null && IsOceanBody(b) && f.PlanetId != 0 && f.PlanetId == coastPlanet && Math.Abs(b.Level - coastLevel) < 0.05;
                    bool sea = b.Lake != null && FftSeaDrive.IsSea(b.Lake);
                    bool dry = sea && b.Tile != null && b.Tile.WetCells == 0;
                    bool holdOk = (sea || (b.Fft != null && b.FftScale > 0f)) && HoldFor(ctx, b);
                    var livePair = dry ? null : b.Fft;
                    bool sameLive = SameDrawInput(livePair, b.FftStampA, b.FftStampB, lastLivePair, lastStampA, lastStampB);
                    var selected = sameLive ? lastSelected : livePair != null ? GpuData.SelectDrawPair(livePair, b.FftStampA, b.FftStampB) : null;
                    bool pinned = sameLive ? lastPinned : selected != null && FftSeaDrive.TryPinRender(selected.Prev, selected.Cur,
                        selected.StampA != 0 ? selected.StampA : (selected.Prev != null ? selected.Prev.Stamp : 0),
                        selected.StampB != 0 ? selected.StampB : (selected.Cur != null ? selected.Cur.Stamp : 0));
                    if (!sameLive && !pinned && selected != null && livePair != null && !ReferenceEquals(selected, livePair))
                    {
                        double handT = livePair.Prev != null ? livePair.Prev.Time : livePair.Cur.Time;
                        if (!double.IsNaN(GpuData.PresentT) && GpuData.PresentT >= handT)
                        {
                            GpuData.CommitDrawPair(livePair, b.FftStampA, b.FftStampB);
                            selected = GpuData.ShownPair;
                            pinned = selected != null && FftSeaDrive.TryPinRender(selected.Prev, selected.Cur, b.FftStampA, b.FftStampB);
                        }
                    }
                    if (!sameLive && livePair != null)
                    {
                        lastLivePair = livePair; lastStampA = b.FftStampA; lastStampB = b.FftStampB;
                        lastSelected = selected; lastPinned = pinned;
                        lastFracValid = false;
                    }
                    bool torn = livePair != null && !pinned;
                    bool genuineHold = holdOk && (dry || torn || selected == null || !PairOwned(b));
                    ShaderResourceView fftSrv = null, leanSrv = null;
                    FftSea.Pair drawPair = null;
                    float drawFrac = 0f;
                    bool drawHold = false;
                    if (!genuineHold && selected != null && !dry && pinned)
                    {
                        fftSrv = FftUpload(ctx, selected);
                        leanSrv = fftSrv != null ? FftLeanUpload(ctx, selected) : null;
                        if (fftSrv == null) genuineHold = holdOk;
                    }
                    if (genuineHold && holdOk)
                    {
                        fftSrv = _holdFftSrv;
                        leanSrv = _holdLeanSrv;
                        drawPair = _holdPair;
                        drawHold = true;
                        drawFrac = _holdFrac;
                    }
                    else if (fftSrv != null && selected != null)
                    {
                        drawPair = selected;
                        drawFrac = sameLive && lastFracValid ? lastDrawFrac : GpuData.FracFor(selected);
                        if (sea && !dry) CaptureFftHold(ctx, b, selected, fftSrv, leanSrv, f.Time, drawFrac);
                        lastDrawFrac = drawFrac; lastFracValid = true;
                    }
                    bool fftEnabled = fftSrv != null && drawPair != null && drawPair.Cur != null;
                    if (!fftEnabled) { drawPair = null; drawFrac = 0f; drawHold = false; fftSrv = null; leanSrv = null; }
                    GpuData.FftDraw = drawPair;
                    GpuData.FftDrawFrac = drawFrac;
                    GpuData.FftDrawHold = drawHold;
                    if (fftEnabled && !drawHold && b.Lake != null && b.Tile != null)
                    {   // 0.1.3 what is drawn is what the eye's fog and wash read (DisplayedSea); the eye's own body wins
                        int shownP = b.EyeDepth > -1e5f ? 2 : 1;
                        if (shownP > shownPrio) { DisplayedSea.Publish(b.Lake, drawPair, drawFrac, b.FftScale); shownPrio = shownP; }
                    }
                    ctx.VertexShader.SetShaderResource(GpuShader.FftSlot, fftSrv);
                    ctx.PixelShader.SetShaderResource(GpuShader.FftSlot, fftSrv);
                    try { SurfFrame(ctx, f, b, rel, fftSrv, drawPair, drawFrac, fftEnabled, drawHold); }
                    catch (Exception ex) { GpuSurfDrive.Off = true; GpuSurfDrive.Fault = ex.Message; Log.Line("gpu water: the near-shore water OFF (the sea draws as before) -- " + ex); try { SurfOff(ctx); } catch { } }
                    if (!markedSurf) { GpuTimer.Mark(ctx, 3); markedSurf = true; }
                    ctx.PixelShader.SetShaderResource(GpuShader.LeanSlot, leanSrv);
                    ctx.PixelShader.SetSampler(GpuShader.LeanSampler, leanSrv != null || _foamSrv != null ? LeanSampler() : null);
                    ctx.VertexShader.SetShaderResource(GpuShader.TileGroundSlot, tile != null ? tile[0] : null);
                    ctx.PixelShader.SetShaderResource(GpuShader.TileGroundSlot, tile != null ? tile[0] : null);
                    ctx.VertexShader.SetShaderResource(GpuShader.TileWetSlot, tile != null ? tile[1] : null);
                    ctx.PixelShader.SetShaderResource(GpuShader.TileWetSlot, tile != null ? tile[1] : null);
                    ctx.VertexShader.SetShaderResource(GpuShader.FineIdxSlot, fineTile ? tile[2] : null);
                    ctx.PixelShader.SetShaderResource(GpuShader.FineIdxSlot, fineTile ? tile[2] : null);
                    ctx.VertexShader.SetShaderResource(GpuShader.FineAtlasSlot, fineTile ? tile[3] : null);
                    ctx.PixelShader.SetShaderResource(GpuShader.FineAtlasSlot, fineTile ? tile[3] : null);
                    ctx.VertexShader.SetShaderResource(GpuShader.ShoreFieldSlot, shoreTileSrv);
                    ctx.PixelShader.SetShaderResource(GpuShader.ShoreFieldSlot, shoreTileSrv);
                    ctx.PixelShader.SetShaderResource(GpuShader.CoastSlot, b.CoastOn ? coastSrv : null);
                    ctx.PixelShader.SetShaderResource(0, Atlas(b.Kind));
                    // 2026-10-23 THE GRAVITY GRID: the body's whole water, rings round the camera's foot out to its horizon (no screen grid)
                    if (b.DiscRings > 0 && b.DiscDrawn > 0)
                    {
                        GpuData.FillCb(Cb, f, b, rel, 3, b.DiscRings, b.DiscDrawn, 0, drawPair, drawFrac, fftEnabled, drawHold);
                        if (fftEnabled)
                        {
                            int fftPrio = b.EyeDepth > -1e5f ? 3 : (PairOwned(b) || ReferenceEquals(b, f.SurfBody) ? 2 : 1);
                            if (fftPrio > keptFftPrio) { KeepFft(fftSrv, b); keptFftPrio = fftPrio; }
                        }
                        Cb[7] = b.DiscR / GpuData.DiscOver;
                        Upload(ctx);
                        SetTopoFast(rc, PrimitiveTopology.TriangleStrip);   // 2026-10-23 strips (GpuShader HW_StripIJ)
                        DrawFast(rc, GpuData.StripVertices(b.DiscDrawn, b.DiscRings), 0);
                        SetTopoFast(rc, PrimitiveTopology.TriangleList);
                    }
                    if (b.SprayCp > 0 && sprayBody == null)
                    {
                        sprayBody = b; sprayPair = drawPair; sprayFrac = drawFrac;
                        sprayFftOn = fftEnabled; sprayFftHold = drawHold;
                        sprayFftSrv = fftSrv; sprayLeanSrv = leanSrv;
                        sprayTile = tile; sprayFineTile = fineTile;
                    }
                    GpuData.FftDraw = null;
                    GpuData.FftDrawHold = false;
                    drawn++;
                }
                if (!markedSurf) GpuTimer.Mark(ctx, 3);  // only reached if f.SurfBody was skipped (never for priority SurfBody)
                GpuTimer.Mark(ctx, 4);
                if (sprayBody != null)
                {
                    ctx.VertexShader.SetShaderResource(GpuShader.FftSlot, sprayFftSrv);
                    ctx.PixelShader.SetShaderResource(GpuShader.FftSlot, sprayFftSrv);
                    ctx.PixelShader.SetShaderResource(GpuShader.LeanSlot, sprayLeanSrv);
                    ctx.PixelShader.SetSampler(GpuShader.LeanSampler, sprayLeanSrv != null || _foamSrv != null ? LeanSampler() : null);
                    ctx.VertexShader.SetShaderResource(GpuShader.TileGroundSlot, sprayTile != null ? sprayTile[0] : null);
                    ctx.PixelShader.SetShaderResource(GpuShader.TileGroundSlot, sprayTile != null ? sprayTile[0] : null);
                    ctx.VertexShader.SetShaderResource(GpuShader.TileWetSlot, sprayTile != null ? sprayTile[1] : null);
                    ctx.PixelShader.SetShaderResource(GpuShader.TileWetSlot, sprayTile != null ? sprayTile[1] : null);
                    ctx.VertexShader.SetShaderResource(GpuShader.FineIdxSlot, sprayFineTile ? sprayTile[2] : null);
                    ctx.PixelShader.SetShaderResource(GpuShader.FineIdxSlot, sprayFineTile ? sprayTile[2] : null);
                    ctx.VertexShader.SetShaderResource(GpuShader.FineAtlasSlot, sprayFineTile ? sprayTile[3] : null);
                    ctx.PixelShader.SetShaderResource(GpuShader.FineAtlasSlot, sprayFineTile ? sprayTile[3] : null);
                    ShaderResourceView sprayShoreSrv = sprayTile != null && sprayTile.Length > 4 ? sprayTile[4] : null;
                    ctx.VertexShader.SetShaderResource(GpuShader.ShoreFieldSlot, sprayShoreSrv);
                    ctx.PixelShader.SetShaderResource(GpuShader.ShoreFieldSlot, sprayShoreSrv);
                    ctx.PixelShader.SetShaderResource(GpuShader.CoastSlot, sprayBody.CoastOn ? coastSrv : null);
                    ctx.PixelShader.SetShaderResource(0, Atlas(sprayBody.Kind));
                    GpuData.FillCb(Cb, f, sprayBody, rel, 4, SprayN, 0, 0, sprayPair, sprayFrac, sprayFftOn, sprayFftHold);
                    Cb[6] = SprayS; Cb[7] = sprayBody.SprayCp;
                    Upload(ctx);
                    if (pre) _setDepth.Invoke(rc, new object[] { _depthTestRo.GetValue(null), 0 });   // spray: tested, not written
                    // 2026-11-08 one draw a ring (GpuShader HW_SprayRing): ring r from vertex r n^2 P 6, its n^2 x P_r drops only
                    for (int r = 0; r < SprayRings; r++) DrawFast(rc, SprayN * SprayN * SprayPartsOf(r) * 6, r * SprayN * SprayN * SprayP * 6);
                    if (pre) _setDepth.Invoke(rc, new object[] { _defaultDepth.Invoke(null, null), 0 });
                }
                GpuTimer.Mark(ctx, 5);
                NullFineSlots(ctx);
                ctx.VertexShader.SetShaderResource(GpuShader.FftSlot, null);
                ctx.PixelShader.SetShaderResource(GpuShader.FftSlot, null);
                SurfOff(ctx);                                                   // the lakes' patches and the rivers: not the near-shore window's
                if (f.Patches.Length > 0)
                {
                    var box = ctx.MapSubresource(_patchBuf, 0, MapMode.WriteDiscard, SharpDX.Direct3D11.MapFlags.None);
                    Pack(box.DataPointer, f.Patches, f.Patches.Length);
                    ctx.UnmapSubresource(_patchBuf, 0);
                    ctx.VertexShader.SetShaderResource(GpuShader.PatchSlot, _patchSrv);
                    ctx.VertexShader.SetShaderResource(GpuShader.TileGroundSlot, null);
                    ctx.PixelShader.SetShaderResource(GpuShader.TileGroundSlot, null);
                    ctx.VertexShader.SetShaderResource(GpuShader.TileWetSlot, null);
                    ctx.PixelShader.SetShaderResource(GpuShader.TileWetSlot, null);
                    ctx.PixelShader.SetShaderResource(0, Atlas(Liquids.WaterKind));
                    int first = 0;
                    foreach (var g in f.Groups)
                    {
                        GpuData.FillCb(Cb, f, null, rel, 1, g.Key, 0, first);
                        Upload(ctx);
                        SetTopoFast(rc, PrimitiveTopology.TriangleStrip);
                        DrawInstFast(rc, GpuData.StripVertices(g.Key, g.Key), g.Value, 0, 0);
                        SetTopoFast(rc, PrimitiveTopology.TriangleList);
                        first += g.Value;
                    }
                }
                GpuTimer.Mark(ctx, 6);
                if (f.Rivers.Length > 0)
                {
                    int nr = Math.Min(f.Rivers.Length, MaxRivers);
                    var box = ctx.MapSubresource(_riverBuf, 0, MapMode.WriteDiscard, SharpDX.Direct3D11.MapFlags.None);
                    Pack(box.DataPointer, f.Rivers, nr);
                    ctx.UnmapSubresource(_riverBuf, 0);
                    ctx.VertexShader.SetShaderResource(GpuShader.RiverSlot, _riverSrv);
                    ctx.VertexShader.SetShaderResource(GpuShader.TileGroundSlot, null);
                    ctx.PixelShader.SetShaderResource(GpuShader.TileGroundSlot, null);
                    ctx.VertexShader.SetShaderResource(GpuShader.TileWetSlot, null);
                    ctx.PixelShader.SetShaderResource(GpuShader.TileWetSlot, null);
                    ctx.PixelShader.SetShaderResource(0, Atlas(Liquids.WaterKind));
                    GpuData.FillCb(Cb, f, null, rel, 2, 1, 0, 0);
                    Upload(ctx);
                    DrawInstFast(rc, 6, nr, 0, 0);
                }
                HydroDrawn = 0; StreamDrawn = 0;
                if (_hydVs != null && GpuHydro.Active)
                {   // 2026-11-10 (task #109) HYDRO'S WATER: its mesh with its own program (mode 5, the flow map)
                    Vector3D hc; int nh = GpuHydro.Take(_hydArr, out hc);
                    if (nh > 0)
                    {
                        var hb = ctx.MapSubresource(_hydBuf, 0, MapMode.WriteDiscard, SharpDX.Direct3D11.MapFlags.None);
                        Pack(hb.DataPointer, _hydArr, nh);
                        ctx.UnmapSubresource(_hydBuf, 0);
                        _vsSet.Invoke(Vs(rc), new object[] { _hydVs });
                        _psSet.Invoke(Ps(rc), new object[] { _hydPs });
                        ctx.VertexShader.SetShaderResource(54, _hydSrv);
                        ctx.VertexShader.SetShaderResource(GpuShader.TileGroundSlot, null);
                        ctx.PixelShader.SetShaderResource(GpuShader.TileGroundSlot, null);
                        ctx.VertexShader.SetShaderResource(GpuShader.TileWetSlot, null);
                        ctx.PixelShader.SetShaderResource(GpuShader.TileWetSlot, null);
                        ctx.PixelShader.SetShaderResource(0, Atlas(Liquids.WaterKind));
                        GpuData.FillCb(Cb, f, null, hc - cam, 5, 0, 0, 0);
                        Upload(ctx);
                        DrawFast(rc, nh, 0);
                        ctx.VertexShader.SetShaderResource(54, null);
                        HydroDrawn = nh / 3;
                    }
                    // 2026-11-11 THE STREAMS IN CM (GpuStream): stepped and meshed on the GPU, drawn by the same program
                    Vector3D sc; int ns = 0;
                    try { ns = GpuStream.Run(ctx, WaterBody.Time, (float)GpuWakeSources.G, out sc); } catch (Exception ex) { GpuStream.Off = true; sc = Vector3D.Zero; Log.Line("gpu water: the stream window OFF -- " + ex); }
                    if (ns > 0)
                    {
                        _vsSet.Invoke(Vs(rc), new object[] { _hydVs });
                        _psSet.Invoke(Ps(rc), new object[] { _hydPs });
                        ctx.VertexShader.SetShaderResource(54, GpuStream.VertSrv);
                        ctx.VertexShader.SetShaderResource(GpuShader.TileGroundSlot, null);
                        ctx.PixelShader.SetShaderResource(GpuShader.TileGroundSlot, null);
                        ctx.VertexShader.SetShaderResource(GpuShader.TileWetSlot, null);
                        ctx.PixelShader.SetShaderResource(GpuShader.TileWetSlot, null);
                        ctx.PixelShader.SetShaderResource(0, Atlas(Liquids.WaterKind));
                        GpuData.FillCb(Cb, f, null, sc - cam, 5, 0, 0, 0);
                        Upload(ctx);
                        DrawFast(rc, ns, 0);
                        ctx.VertexShader.SetShaderResource(54, null);
                        StreamDrawn = ns / 3;
                    }
                }
                FallsDrawn = 0;
                if (f.Falls.Length > 0 && _fallVs != null)
                {   // 2026-11-10 THE WATERFALLS: their own shader, the same target, blend and depth test as the water's
                    int nf = Math.Min(f.Falls.Length, GpuFalls.MaxLips);
                    var fb = ctx.MapSubresource(_fallBuf, 0, MapMode.WriteDiscard, SharpDX.Direct3D11.MapFlags.None);
                    Pack(fb.DataPointer, f.Falls, nf);
                    ctx.UnmapSubresource(_fallBuf, 0);
                    var fc = ctx.MapSubresource(_fallCb, 0, MapMode.WriteDiscard, SharpDX.Direct3D11.MapFlags.None);
                    unsafe { float* q = (float*)fc.DataPointer; q[0] = (float)rel.X; q[1] = (float)rel.Y; q[2] = (float)rel.Z; q[3] = (float)(WaterBody.Time % 3600.0); q[4] = (float)GpuFalls.Air0; q[5] = 1f; q[6] = FallDebug; q[7] = (float)FallDepthTol; }
                    ctx.UnmapSubresource(_fallCb, 0);
                    _vsSet.Invoke(Vs(rc), new object[] { _fallVs });
                    _psSet.Invoke(Ps(rc), new object[] { _fallPs });
                    ctx.VertexShader.SetShaderResource(53, _fallSrv);
                    ctx.VertexShader.SetConstantBuffer(11, _fallCb);
                    ctx.PixelShader.SetConstantBuffer(11, _fallCb);
                    object cascadesF = _cascades.Invoke(_shadows.GetValue(null), null);
                    _setSampler.Invoke(Ps(rc), new object[] { Pixels.ShadowSamplerSlot, _shadowSampler.GetValue(null) });
                    SetSrvFast(Ps(rc), Pixels.ShadowSrvSlot, _cascadeArray.Invoke(cascadesF, null));
                    if (_ignoreDepth != null) _setDepth.Invoke(rc, new object[] { _ignoreDepth.GetValue(null), 0 });   // the shader tests depth itself (soft)
                    DrawInstFast(rc, GpuDiffuse.On && GpuDiffuseDrive.Ready ? GpuFalls.VertsPerLip - 6 * GpuFalls.Foam : GpuFalls.VertsPerLip, nf, 0, 0);   // 2026-11-11 the foot's foam discs (the last 6 x FOAM vertices of a lip) stand down for the diffuse particles' foam (the Overlord: "use the new particles")
                    ctx.VertexShader.SetShaderResource(53, null);
                    FallsDrawn = nf;
                }
                // 2026-11-10 the falls' spray, foam and bubbles (GpuDiffuse D_F*); 2026-11-11 with them the bodies' and the splashes' (GpuDiffuseFx), falls or not
                try { GpuDiffuseDrive.FallStep(ctx, FallsDrawn > 0 ? _fallSrv : null, f.Falls, FallsDrawn, f.Centre, (float)GpuWakeSources.G); }
                catch (Exception ex) { GpuDiffuse.On = false; GpuDiffuseDrive.Fault = "falls' step: " + ex.Message; Log.Line("gpu water: diffuse particles OFF (the water goes on) -- " + ex); }
                try { GpuDiffuseRiver.Step(ctx, GpuDiffuseDrive.Kernels, cam, (float)GpuWakeSources.G, 0); }   // 2026-11-11 the rapids and the river mouths (Hydro's columns)
                catch (Exception ex) { GpuDiffuse.On = false; GpuDiffuseDrive.Fault = "rivers' step: " + ex.Message; Log.Line("gpu water: diffuse particles OFF (the water goes on) -- " + ex); }
                GpuTimer.Mark(ctx, 7);
                DiffuseDrawn = 0;
                if (GpuDiffuseDrive.Vs != null && GpuDiffuse.On && ((GpuDiffuseDrive.Active && f.Surf != null && f.SurfBody != null) || GpuDiffuseDrive.FallActive || GpuDiffuseRiver.Active))
                try
                {   // 2026-11-10 THE DIFFUSE PARTICLES: their own shader, the same target and blend; the surf's pool in the window's plane, the falls' in the planet's metres (Diffuse.hlsl)
                    _vsSet.Invoke(Vs(rc), new object[] { GpuDiffuseDrive.Vs });
                    _psSet.Invoke(Ps(rc), new object[] { GpuDiffuseDrive.Ps });
                    object cascadesD = _cascades.Invoke(_shadows.GetValue(null), null);
                    _setSampler.Invoke(Ps(rc), new object[] { Pixels.ShadowSamplerSlot, _shadowSampler.GetValue(null) });
                    SetSrvFast(Ps(rc), Pixels.ShadowSrvSlot, _cascadeArray.Invoke(cascadesD, null));
                    if (_ignoreDepth != null) _setDepth.Invoke(rc, new object[] { _ignoreDepth.GetValue(null), 0 });   // the shader tests depth itself (soft)
                    for (int pass = 0; pass < 3; pass++)
                    {
                        bool falls = pass == 1, river = pass == 2;
                        if (pass == 0 && !(GpuDiffuseDrive.Active && f.Surf != null && f.SurfBody != null)) continue;
                        if (falls && !GpuDiffuseDrive.FallActive) continue;
                        if (river && (!GpuDiffuseRiver.Active || GpuDiffuseRiver.Frame == null)) continue;
                        var dc = ctx.MapSubresource(GpuDiffuseDrive.DrawCb, 0, MapMode.WriteDiscard, SharpDX.Direct3D11.MapFlags.None);
                        unsafe
                        {
                            float* q = (float*)dc.DataPointer; for (int z = 0; z < 20; z++) q[z] = 0;
                            q[0] = (float)rel.X; q[1] = (float)rel.Y; q[2] = (float)rel.Z; q[15] = GpuDiffuse.SpriteR; q[19] = DiffuseDebug;
                            if (pass == 0)   // 2026-11-11: was !falls -- the rivers' pass took the surf's branch and read its null body (game log: particles OFF at load)
                            {
                                var sb = f.SurfBody; q[3] = (float)f.Surf.Level;
                                q[4] = sb.Up.X; q[5] = sb.Up.Y; q[6] = sb.Up.Z; q[7] = sb.R0;
                                q[8] = sb.E1.X; q[9] = sb.E1.Y; q[10] = sb.E1.Z; q[11] = sb.N * sb.Cell * 0.5f;
                                q[12] = sb.E2.X; q[13] = sb.E2.Y; q[14] = sb.E2.Z;
                                q[16] = f.Surf.Ci * GpuSurfDrive.Dx; q[17] = f.Surf.Cj * GpuSurfDrive.Dx; q[18] = 1;
                            }
                            else if (falls) q[18] = 2;
                            else
                            {   // Hydro's window: its region's plane (GpuDiffuseRiver.Frame), the planet's centre from the camera
                                var fr = GpuDiffuseRiver.Frame; var pc = new Vector3D(fr[0], fr[1], fr[2]) - cam; double dxr = fr[14];
                                q[0] = (float)pc.X; q[1] = (float)pc.Y; q[2] = (float)pc.Z; q[3] = (float)fr[12];
                                q[4] = (float)fr[3]; q[5] = (float)fr[4]; q[6] = (float)fr[5]; q[7] = (float)fr[12];
                                q[8] = (float)fr[6]; q[9] = (float)fr[7]; q[10] = (float)fr[8]; q[11] = (float)(fr[13] * dxr * 0.5);
                                q[12] = (float)fr[9]; q[13] = (float)fr[10]; q[14] = (float)fr[11];
                                q[16] = (float)(fr[15] * dxr); q[17] = (float)(fr[16] * dxr); q[18] = 1;
                            }
                        }
                        ctx.UnmapSubresource(GpuDiffuseDrive.DrawCb, 0);
                        ctx.VertexShader.SetShaderResource(55, falls ? GpuDiffuseDrive.FallPoolSrv : river ? GpuDiffuseRiver.PoolSrv : GpuDiffuseDrive.PoolSrv);
                        ctx.VertexShader.SetConstantBuffer(11, GpuDiffuseDrive.DrawCb);
                        ctx.PixelShader.SetConstantBuffer(11, GpuDiffuseDrive.DrawCb);
                        DrawFast(rc, 6 * (falls ? GpuDiffuse.MaxFallParticles : river ? GpuDiffuseRiver.MaxParticles : GpuDiffuse.MaxParticles), 0);
                        DiffuseDrawn++;
                    }
                    ctx.VertexShader.SetShaderResource(55, null);
                    GpuDiffuseDrive.Drawn++;
                }
                catch (Exception ex) { GpuDiffuse.On = false; GpuDiffuseDrive.Fault = "draw: " + ex.Message; Log.Line("gpu water: diffuse particles OFF (the water goes on) -- " + ex); try { ctx.VertexShader.SetShaderResource(55, null); } catch (Exception) { } }
                GpuTimer.Mark(ctx, 8);
                Draws++; Bodies = drawn; PatchesDrawn = f.Patches.Length; RiversDrawn = f.Rivers.Length; Frames++;
                LastDrawTick = Environment.TickCount;
                if (pre) PreDraws++;
                MarkDrawn();
                if (Draws == 1 || (pre && PreDraws == 1)) Log.Line("gpu water: " + (pre ? "drawn before the atmosphere (it and the clouds over the water)" : "first frame drawn in the billboard pass") + " on " + (ctx.TypeInfo == DeviceContextType.Deferred ? "a deferred" : "the immediate") + " context -- " + drawn + " bodies (" + string.Join(", ", f.Bodies.Select(x => x.Name)) + "), " + f.Patches.Length + " far lake patches, " + f.Rivers.Length + " river segments; " + HydroLink.Describe());
                Note = drawn + " bodies, " + f.Patches.Length + " far lakes, " + f.Rivers.Length + " river segments, Hydro's own program " + HydroDrawn + " triangles, falls " + FallsDrawn + (f.All ? " (every body)" : " (Water's bodies; Hydro's far layer its own)") + (pre ? "; before the atmosphere" : "; in the billboard pass");
                GpuData.PrePass = false;
                }
                finally
                {
                    UnbindFoam(ctx);
                    try { Unbind(rc, ctx); }
                    finally
                    {
                        FftSeaDrive.UnpinRender();
                        if (haveSurf) GpuSurfDrive.ReleaseRead(surfSlot);
                        WaterRenderBus.Trace(stage, "water end");
                    }
                }
        }

        static object Ps(object rc) { return _getPs.Invoke(rc, null); }

        /// <summary>2026-11-02: copy structs into a mapped buffer WITHOUT boxing. Marshal.StructureToPtr takes an object, so every patch
        /// and river segment was boxed every frame: ANAL Probe measured 151 KB allocated per call of BeforeAtmosphere (8.1 GB over the
        /// session, 878 gen-0 collections on the render thread). SharpDX's generic Write copies the array as bytes. Its stride is checked
        /// once against the marshalled size the shader's layout was built on; if they ever differ, the old copy is used (and logged).</summary>
        internal static void Pack<T>(IntPtr dst, T[] src, int count) where T : struct
        {
            if (count <= 0) return;
            if (StrideOk<T>.Value) SharpDX.Utilities.Write(dst, src, 0, count);
            else
            {
                int size = Marshal.SizeOf(typeof(T));
                for (int i = 0; i < count; i++) Marshal.StructureToPtr(src[i], dst + i * size, false);
            }
        }
        static class StrideOk<T> where T : struct
        {
            internal static readonly bool Value = Check();
            static bool Check()
            {
                int a = SharpDX.Utilities.SizeOf<T>(), b = Marshal.SizeOf(typeof(T));
                if (a != b) Log.Line("gpu water: " + typeof(T).Name + " packs at " + a + " bytes but marshals at " + b + " -- the boxed copy is kept");
                return a == b;
            }
        }
        static object Vs(object rc) { return _getVs.Invoke(rc, null); }

        static void Bind(object rc, DeviceContext ctx, object depthRead)
        {
            object vs = Vs(rc), ps = Ps(rc), all = _getAll.Invoke(rc, null);
            _setBlend.Invoke(rc, new object[] { _blendPremult.GetValue(null), null });
            _setDepth.Invoke(rc, new object[] { _defaultDepth.Invoke(null, null), 0 });
            _setRaster.Invoke(rc, new object[] { _nocull.GetValue(null) });
            _setIl.Invoke(rc, new object[] { null });
            SetTopoFast(rc, PrimitiveTopology.TriangleList);
            _vsSet.Invoke(vs, new object[] { _vs });
            _psSet.Invoke(ps, new object[] { _ps });
            object cascades = _cascades.Invoke(_shadows.GetValue(null), null);
            _setCb.Invoke(all, new object[] { 0, _frameCb.Invoke(null, null) });
            _setCb.Invoke(all, new object[] { 4, _cascadeCb.Invoke(cascades, null) });
            object samplers = _standardSamplers.GetValue(null), shadowSampler = _shadowSampler.GetValue(null), array = _cascadeArray.Invoke(cascades, null);
            _setSamplers.Invoke(vs, new object[] { 0, samplers });
            _setSamplers.Invoke(ps, new object[] { 0, samplers });
            _setSampler.Invoke(vs, new object[] { Pixels.VertexShadowSamplerSlot, shadowSampler });
            SetSrvFast(vs, Pixels.ShadowSrvSlot, array);
            SetSrvFast(vs, 2, _exposure.Invoke(null, null));
            if (_shaderShadow && array != null)
            {
                _setSampler.Invoke(ps, new object[] { Pixels.ShadowSamplerSlot, shadowSampler });
                SetSrvFast(ps, Pixels.ShadowSrvSlot, array);
            }
            object probe = _probe.GetValue(null);
            SetSrvFast(ps, 11, _probeClose.GetValue(probe));
            SetSrvFast(ps, 17, _probeFar.GetValue(probe));
            SetSrvFast(ps, 1, depthRead);
            SetSrvFast(ps, 0, null);         // the cache now says nothing at t0; ours goes there raw
            ctx.VertexShader.SetConstantBuffer(GpuShader.CbSlot, _cb);
            ctx.PixelShader.SetConstantBuffer(GpuShader.CbSlot, _cb);
            ctx.PixelShader.SetShaderResource(GpuShader.OceanSlot, _oceanSrv ?? _empty2D);
            ctx.PixelShader.SetShaderResource(GpuShader.LakeSlot, _lakeSrv);
        }

        // 2026-10-24 THE INTERACTION FIELD (GpuWake): one step a frame, on the context the water draws on, for the body that has the
        // sea tile (the body round the camera: the Fourier sea's), with this frame's stamps (GpuWakeSources); then bound for the draws
        // (t48, b13). Another body's tile starts it again empty. Off (WakeOn 0) where there is no tile or the field did not compile.
        static DxBuffer _wakeCb; static object _wakeKey; static double _wakeT = double.NaN; static int _wakeLogged;
        static ShaderResourceView _holdFftSrv, _holdLeanSrv;
        static Texture2D _holdFftTex, _holdLeanTex;
        static FftField _holdField;
        static FftField _holdSrc;
        static FftSea.Pair _holdPair;
        static float _holdFrac;
        static IntPtr _holdDevice;
        static bool _holdValid;
        static int _holdEpoch;
        static long _holdPlanet;
        static volatile int _dropFftHoldPending;
        static long _holdStampA, _holdStampB;
        static MethodInfo _holdEnqueue;

        internal static void SessionEnding()
        {
            GpuWakeSources.EndSession();
            _wakeCentre = null;
            _wakeLake = null;
            _wakeSeaKey = null;
            _wakePlanetId = 0;
            _wakeLevel = double.NaN;
            GpuWave4.RevokeOceanShore();
            WaterSurfaceMap.Clear();
            GpuWave4.ResetPhaseAnchor();
            DisplayedSea.Clear();
            CoastField.Reset();
            Interlocked.Exchange(ref _dropFftHoldPending, 1);
            _holdValid = false;
            _frame = null;
            ReleaseFramePool();
            ClearKeptFft();
            UnderwaterEnvironmentPass.ClearLiveFft();
            try
            {
                if (_holdEnqueue == null)
                {
                    var render11 = AccessTools.TypeByName("VRageRender.MyRender11");
                    _holdEnqueue = render11 == null ? null : render11.GetMethod("EnqueueUpdate", All);
                }
                if (_holdEnqueue != null) _holdEnqueue.Invoke(null, new object[] { (Action)DisposeFftHold });
            }
            catch { }
        }

        // Bus callbacks run on the render thread. Scene/depth copies are borrowed, not ours to dispose.
        internal static void ResolutionChanged(int width, int height)
        {
            _drewPre = false;
            ClearKeptFft();
            GpuWave4.ClearCameraHistory();
        }

        internal static void DeviceEnding()
        {
            ResolutionChanged(0, 0);
            UnderwaterEnvironmentPass.ClearLiveFft();
            UnderwaterEnvironmentPass.DeviceEnding();
            GpuWave4.RevokeOceanShore();
            DropDeviceGpu();
            _devicePtr = IntPtr.Zero;
            _device = null; // borrowed from Keen
        }

        static bool BindDevice(DeviceContext ctx)
        {
            if (ctx == null || ctx.Device == null) return false;
            IntPtr p = ctx.Device.NativePointer;
            if (p == IntPtr.Zero) return false;
            if (_devicePtr == p) return true;
            if (_devicePtr != IntPtr.Zero) DropDeviceGpu();
            _device = ctx.Device;
            _devicePtr = p;
            return true;
        }

        static void DropGpu(IDisposable d) { if (d == null) return; try { d.Dispose(); } catch { } }
        internal static void Drop<T>(ref T resource) where T : class, IDisposable
        {
            DropGpu(resource);
            resource = null;
        }

        internal static void DropAll<T>(T[] resources) where T : class, IDisposable
        {
            if (resources == null) return;
            for (int i = 0; i < resources.Length; i++) Drop(ref resources[i]);
        }

        static void DropDeviceGpu()
        {
            DisposeFftHold();
            DropGpu(_fftSrv); DropGpu(_fftTex); DropGpu(_fftStage);
            DropGpu(_leanSrv); DropGpu(_leanCurSrv); DropGpu(_leanTex); DropGpu(_leanStage); DropGpu(_leanStageCur); DropGpu(_leanSampler);
            Drop(ref _foamSrv); Drop(ref _foamTex);
            _fftSrv = null; _fftTex = null; _fftStage = null; _fftOld = null; _fftCur = null; _keepFftSrv = null;
            _leanSrv = null; _leanCurSrv = null; _leanTex = null; _leanStage = null; _leanStageCur = null; _leanSampler = null;
            DropGpu(_cb); DropGpu(_patchBuf); DropGpu(_patchSrv); DropGpu(_riverBuf); DropGpu(_riverSrv);
            _cb = null; _patchBuf = null; _patchSrv = null; _riverBuf = null; _riverSrv = null;
            DropGpu(_oceanSrv); DropGpu(_oceanTex); DropGpu(_lakeSrv); DropGpu(_lakeTex);
            _oceanSrv = null; _oceanTex = null; _lakeSrv = null; _lakeTex = null; _maskFor = null;
            DropGpu(_empty2D); _empty2D = null;
            ReleaseCoast();
            DropGpu(_wakeCb); _wakeCb = null; _wakeKey = null;
            DropGpu(_ownSrv); DropGpu(_ownTex); _ownSrv = null; _ownTex = null; _ownVerUp = int.MinValue;
            DropGpu(_fallVs); DropGpu(_fallPs); DropGpu(_fallBuf); DropGpu(_fallCb); DropGpu(_fallSrv);
            _fallVs = null; _fallPs = null; _fallBuf = null; _fallCb = null; _fallSrv = null;
            DropGpu(_hydVs); DropGpu(_hydPs); DropGpu(_hydBuf); DropGpu(_hydSrv);
            _hydVs = null; _hydPs = null; _hydBuf = null; _hydSrv = null; GpuHydro.Ready = false;
            foreach (var kv in _tiles) DisposeTileSrvs(kv.Value);
            _tiles.Clear(); _tileIce.Clear(); _tileTerrain.Clear();
            foreach (var kv in _atlas) DropGpu(kv.Value);
            _atlas.Clear();
            DropGpu(_vs); DropGpu(_ps);
            _vs = null; _ps = null; _shaderTried = false;
            GpuSurfDrive.DropDeviceGpu();
            GpuTimer.DropDeviceGpu();
            GpuWake.DropDeviceGpu();
            GpuStream.DropDeviceGpu();
            GpuDiffuseDrive.DropDeviceGpu();
            GridWaterMask.DropDeviceGpu();
            WaterSurfaceMap.DropDeviceGpu();
        }

        static void ServiceFftHold(DeviceContext ctx)
        {
            if (ctx == null || ctx.Device == null) return;
            bool drop = Interlocked.Exchange(ref _dropFftHoldPending, 0) != 0;
            IntPtr p = ctx.Device.NativePointer;
            if (p == IntPtr.Zero) drop = true;
            if (!drop && _holdDevice != IntPtr.Zero && p != _holdDevice) drop = true;
            if (drop) DisposeFftHold();
        }

        static bool HoldFor(DeviceContext ctx, GpuBody b)
        {
            if (!_holdValid || _holdFftSrv == null || b == null || b.Lake == null || ctx == null || ctx.Device == null) return false;
            if (ctx.Device.NativePointer == IntPtr.Zero || _holdDevice != ctx.Device.NativePointer) return false;
            if (_holdEpoch != FftSeaDrive.Epoch) return false;
            long id = b.Lake.PlanetId;
            if (id != 0 && _holdPlanet != 0 && id != _holdPlanet) return false;
            return true;
        }

        internal static bool SameDrawInput(FftSea.Pair pair, long stampA, long stampB, FftSea.Pair previous, long previousA, long previousB)
        {
            return pair != null && ReferenceEquals(pair, previous) && stampA == previousA && stampB == previousB;
        }

        internal static bool PairOwned(GpuBody b)
        {
            if (b == null || b.Lake == null || b.Fft == null || b.Fft.Cur == null) return false;
            if (b.Fft.Cur.L == null || b.Fft.Cur.L.Length == 0 || b.Fft.Cur.L[0] < 1f) return false;
            if (b.Fft.Cur.Stamp == 0) return false;
            return ReferenceEquals(b.Fft.Cur.Owner, b.Lake)
                || (b.FftScale > 0f && FftSeaDrive.IsSea(b.Fft.Cur.Owner as WaterLake));
        }

        static void DisposeFftHold()
        {
            _holdValid = false; _holdPair = null; _holdSrc = null; _holdDevice = IntPtr.Zero; _holdFrac = 0; _holdEpoch = -1; _holdPlanet = 0;
            try { if (_holdFftSrv != null) _holdFftSrv.Dispose(); } catch { }
            try { if (_holdLeanSrv != null) _holdLeanSrv.Dispose(); } catch { }
            try { if (_holdFftTex != null) _holdFftTex.Dispose(); } catch { }
            try { if (_holdLeanTex != null) _holdLeanTex.Dispose(); } catch { }
            _holdFftSrv = null; _holdLeanSrv = null; _holdFftTex = null; _holdLeanTex = null;
        }

        static void CaptureFftHold(DeviceContext ctx, GpuBody b, FftSea.Pair pair, ShaderResourceView fft, ShaderResourceView lean, double time, float frac)
        {
            if (!BindDevice(ctx) || fft == null || b == null || pair == null || pair.Cur == null) return;
            var dev = ctx.Device;
            if (dev == null || dev.NativePointer == IntPtr.Zero) return;
            if (_holdDevice != IntPtr.Zero && dev.NativePointer != _holdDevice) DisposeFftHold();
            long stampA = pair.StampA != 0 ? pair.StampA : (pair.Prev != null ? pair.Prev.Stamp : 0);
            long stampB = pair.StampB != 0 ? pair.StampB : pair.Cur.Stamp;
            bool changed = stampA != _holdStampA || stampB != _holdStampB;
            if (_holdFftTex == null)
            {
                _holdFftTex = new Texture2D(dev, new Texture2DDescription { Width = FftField.TexW, Height = 2 * FftField.TexH, MipLevels = 1, ArraySize = 1, Format = SharpDX.DXGI.Format.R16G16B16A16_Float, SampleDescription = new SharpDX.DXGI.SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource });
                _holdFftSrv = new ShaderResourceView(dev, _holdFftTex);
                changed = true;
            }
            if (_holdLeanTex == null && _leanTex != null)
            {
                var d = _leanTex.Description;
                d.Usage = ResourceUsage.Default; d.BindFlags = BindFlags.ShaderResource; d.CpuAccessFlags = CpuAccessFlags.None; d.OptionFlags = ResourceOptionFlags.None;
                _holdLeanTex = new Texture2D(dev, d);
                _holdLeanSrv = new ShaderResourceView(dev, _holdLeanTex);
                changed = true;
            }
            if (changed)
            {
                ctx.CopyResource(fft.Resource, _holdFftTex);
                if (lean != null && _holdLeanTex != null) ctx.CopyResource(lean.Resource, _holdLeanTex);
                if (_holdField == null) _holdField = new FftField();
                var F = pair.Cur;
                for (int c = 0; c < FftField.Cascades; c++) { _holdField.L[c] = F.L[c]; _holdField.LambdaMin[c] = F.LambdaMin[c]; }
                _holdField.Rms = F.Rms; _holdField.PeakLambda = F.PeakLambda; _holdField.Time = F.Time; _holdField.Owner = F.Owner;
                _holdPair = new FftSea.Pair { Cur = _holdField, Prev = _holdField };
                _holdSrc = F;
                _holdStampA = stampA;
                _holdStampB = stampB;
            }
            _holdFrac = frac;
            _holdDevice = dev.NativePointer;
            _holdEpoch = FftSeaDrive.Epoch;
            _holdPlanet = b.Lake != null ? b.Lake.PlanetId : 0;
            _holdValid = true;
        }

        static bool SeaTileRebuilding()
        {
            foreach (var s in SheetLakes.All)
                if (s != null && (s.Body == -1 || s.Body == -2) && (s.State == "found" || s.State == "solving")) return true;
            return false;
        }
        internal static double FallDepthTol = 2.0;                       // 2026-11-10 m: the falls' soft depth test (Waterfall.hlsl): one of Hydro's 2 m columns (1.0 left the lower sheet hidden in the drawn cliff)
        internal static float FallDebug;                                 // 2026-11-10 the Lab: 1 shows the falls' air (Waterfall.hlsl)
        internal static bool WakesOff;                                  // /water wakes off
        internal static volatile int WakeTick = int.MinValue / 2;       // when the field last had a sea tile to push (game thread)
        static void WakeFrame(DeviceContext ctx, GpuFrame f)
        {
            if (!BindDevice(ctx)) return;
            var wl = f.WakeLake;
            bool on = wl != null && !WakesOff && GpuWake.Ready && _wakeCb != null;
            if (on)
            {
                if (!ReferenceEquals(_wakeKey, f.WakeKey) && !f.HoldSeaWake)
                {
                    GpuWake.Reset(); _wakeKey = f.WakeKey; _wakeT = double.NaN;
                    if (_wakeLogged++ < 5) Log.Line("gpu water: the interaction field steps on " + (f.WakeOnTile ? "Water's sea tile" : "Hydro's water") + " (" + wl.Name + "), anchor (" + f.WakeCamX.ToString("F1") + ", " + f.WakeCamY.ToString("F1") + ") m");
                }

                GpuWake.For(wl, f.Time, f.WakeKey);
                double dt = double.IsNaN(_wakeT) ? 1 / 60.0 : f.Time - _wakeT; _wakeT = f.Time;
                if (dt > 0)
                {
                    var stamps = f.Stamps;
                    if (stamps != null && f.WakeStepped)
                    {
                        // the same frame drawn again: its pressures and foam go on, its one-off impulses do not
                        stamps = new List<WakeStamp>(stamps);
                        for (int i = 0; i < stamps.Count; i++) { var x = stamps[i]; x.B.W = 0; stamps[i] = x; }
                    }
                    f.WakeStepped = true;
                    GpuWake.Step(ctx, f.WakeCamX, f.WakeCamY, (float)dt, GpuWakeSources.G, stamps, f.WakeHulls);
                }
            }
            // drawn by THIS shader only on the sea tile's plane (the field on Hydro's water is drawn by Hydro, from GpuWake.At)
            // Hydro's mode-5 pixel program also reads the wake field directly in the tangent plane.
            bool drawn = on && (f.WakeOnTile || GpuHydro.Active);
            GpuWake.RenderCb[4 * GpuWake.Levels] = drawn ? 1 : 0;
            if (!drawn) GpuWake.RenderCb[GpuWake.HullDrawAt] = 0;
            if (_wakeCb == null) return;
            var box = ctx.MapSubresource(_wakeCb, 0, MapMode.WriteDiscard, SharpDX.Direct3D11.MapFlags.None);
            Utilities.Write(box.DataPointer, GpuWake.RenderCb, 0, GpuWake.RenderCb.Length);
            ctx.UnmapSubresource(_wakeCb, 0);
            ctx.VertexShader.SetConstantBuffer(GpuShader.WakeCbSlot, _wakeCb);
            ctx.PixelShader.SetConstantBuffer(GpuShader.WakeCbSlot, _wakeCb);
            ctx.VertexShader.SetShaderResource(GpuShader.WakeSlot, drawn ? GpuWake.Field : null);
            ctx.PixelShader.SetShaderResource(GpuShader.WakeSlot, drawn ? GpuWake.Field : null);
            var hulls = drawn && GpuWake.RenderCb[GpuWake.HullDrawAt] > 0 ? GpuWake.HullField : null;
            ctx.VertexShader.SetShaderResource(GpuShader.WakeHullSlot, hulls);
            ctx.PixelShader.SetShaderResource(GpuShader.WakeHullSlot, hulls);
        }

        // 2026-11-08 the near-shore water: step and bind it for body b when b is the sea body it lies on; else make sure it is off
        static bool _surfBound;
        static void SurfFrame(DeviceContext ctx, GpuFrame f, GpuBody b, Vector3D rel, ShaderResourceView fftSrv, FftSea.Pair selectedPair, float selectedFrac, bool fftEnabled, bool fftHold)
        {
            bool mine = f.Surf != null && ReferenceEquals(b, f.SurfBody) && GpuSurfDrive.Ready && _wakeCb != null;
            if (!mine) { SurfOff(ctx); return; }
            var surf = f.Surf;
            ctx.VertexShader.SetShaderResource(GpuShader.SurfSlot, null);
            ctx.PixelShader.SetShaderResource(GpuShader.SurfSlot, null);
            GpuData.FillCb(Cb, f, b, rel, 3, b.DiscRings, b.DiscDrawn, 0, selectedPair, selectedFrac, fftEnabled, fftHold);
            Upload(ctx);
            var skim = WaveSkim(b, surf, selectedPair, selectedFrac, fftEnabled);
            GpuSurfDrive.Step(ctx, surf, _cb, fftSrv, f.Time, (float)GpuWakeSources.G, skim);
            WakeCbUpload(ctx);
            var srv = GpuSurfDrive.Field;
            ctx.VertexShader.SetShaderResource(GpuShader.SurfSlot, srv);
            ctx.PixelShader.SetShaderResource(GpuShader.SurfSlot, srv);
            _surfBound = srv != null;
        }
        /// <summary>The camera's place in the Fourier sea, in the shore window's metres. Double until the subtraction, so a large plane coordinate does not lose the metres.</summary>
        static GpuDiffuse.Skim WaveSkim(GpuBody b, GpuSurfDrive.Window w, FftSea.Pair selectedPair, float selectedFrac, bool fftEnabled)
        {
            var s = new GpuDiffuse.Skim();
            if (!fftEnabled || b == null || selectedPair == null || selectedPair.Cur == null || w == null) return s;
            var F = selectedPair.Cur;
            if (F.L == null || F.L.Length < 2 || F.L[0] < 1f) return s;
            s.On = 1f;
            s.Blend = selectedFrac;
            s.Hs = 4f * F.Rms;
            s.Field = w.Run ? 1f : 0f;
            double L0 = F.L[0], L1 = F.L[1];
            s.M0x = (float)(b.FftCamX - Math.Floor(b.FftCamX / L0) * L0);
            s.M0y = (float)(b.FftCamY - Math.Floor(b.FftCamY / L0) * L0);
            s.L0 = (float)L0; s.S0 = (float)(L0 / FftField.N);
            if (L1 >= 1)
            {
                s.M1x = (float)(b.FftCamX - Math.Floor(b.FftCamX / L1) * L1);
                s.M1y = (float)(b.FftCamY - Math.Floor(b.FftCamY / L1) * L1);
                s.L1 = (float)L1; s.S1 = (float)(L1 / FftField.N);
            }
            s.CamX = (float)(b.FftCamX - w.Ci * GpuSurfDrive.Dx);
            s.CamY = (float)(b.FftCamY - w.Cj * GpuSurfDrive.Dx);
            double lam = F.PeakLambda;
            double k = lam > 1 ? 2 * Math.PI / lam : 0;
            s.Omega = k > 0 ? (float)FftSea.Omega(k, GpuWakeSources.G, 0) : 0f;
            return s;
        }

        static void SurfOff(DeviceContext ctx)
        {
            if (!_surfBound && GpuWake.RenderCb[GpuWake.SurfCbAt + 4] == 0) return;
            GpuWake.RenderCb[GpuWake.SurfCbAt + 4] = 0;
            WakeCbUpload(ctx);
            ctx.VertexShader.SetShaderResource(GpuShader.SurfSlot, null);
            ctx.PixelShader.SetShaderResource(GpuShader.SurfSlot, null);
            _surfBound = false;
        }
        static void WakeCbUpload(DeviceContext ctx)
        {
            if (!BindDevice(ctx) || _wakeCb == null) return;
            var box = ctx.MapSubresource(_wakeCb, 0, MapMode.WriteDiscard, SharpDX.Direct3D11.MapFlags.None);
            Utilities.Write(box.DataPointer, GpuWake.RenderCb, 0, GpuWake.RenderCb.Length);
            ctx.UnmapSubresource(_wakeCb, 0);
        }

        static readonly object[] ClearShadowSampler = { Pixels.ShadowSamplerSlot, null };

        static void Unbind(object rc, DeviceContext ctx)
        {
            if (ctx == null) return;
            // Anomaly uses b13 for FarSunClip in depth/shadow passes only. Release both
            // water stages even on a failed draw, before any other cleanup can throw.
            try { ctx.VertexShader.SetConstantBuffer(GpuShader.WakeCbSlot, null); }
            finally { ctx.PixelShader.SetConstantBuffer(GpuShader.WakeCbSlot, null); }
            // Clear through Keen before UnbindOwned touches raw DX state, or its cache skips the next bind.
            _setSampler.Invoke(Ps(rc), ClearShadowSampler);
            ctx.VertexShader.SetConstantBuffer(GpuShader.CbSlot, null);
            ctx.PixelShader.SetConstantBuffer(GpuShader.CbSlot, null);
            ctx.PixelShader.SetShaderResource(GridWaterMask.Slot, null);
            ctx.VertexShader.SetShaderResource(GpuShader.WakeHullSlot, null);
            ctx.PixelShader.SetShaderResource(GpuShader.WakeHullSlot, null);
            foreach (int s in UnbindSlots)
            {
                ctx.VertexShader.SetShaderResource(s, null);
                ctx.PixelShader.SetShaderResource(s, null);
            }
            ctx.PixelShader.SetShaderResource(0, null);             // as the engine's cache has it
            GpuWave4.Unbind(ctx);
            // the cascade array must not stay on the pixel stage when the next shadow pass draws into it (Pixels.UnbindShadowPostfix)
            if (_shaderShadow) SetSrvFast(Ps(rc), Pixels.ShadowSrvSlot, null);
        }

        // 2026-10-23 THE FOURIER SEA's fields: one dynamic texture, R16G16B16A16_FLOAT, 4N x 4N -- rows 0..2N-1 the pair's older field,
        // 2N..4N-1 the newer (FftField's layout each). Written with Map(WriteDiscard) every frame it is drawn: the only write a dynamic
        // resource may get on a deferred context, and the first use in each command list must be one (as the constant buffer is).
        // 2026-10-23 THE LEVEL OF DETAIL's slope moments (FftSea.Lean): a Texture2DArray of 12 slices N x N with every mip, made
        // GenerateMips-able; filled by a copy from a dynamic upload texture (Map(WriteDiscard) and CopySubresourceRegion are both
        // allowed on a deferred context; UpdateSubresource is what crashed visual55) and mipped by the GPU, only when the pair changes.
        static Texture2D _leanTex, _leanStage; static ShaderResourceView _leanSrv; static SamplerState _leanSampler;
        static Texture2D _foamTex;
        static ShaderResourceView _foamSrv;

        static void UnbindFoam(DeviceContext ctx)
        {
            try { ctx.PixelShader.SetShaderResource(GpuShader.FoamTexSlot, null); } catch { }
            try { ctx.PixelShader.SetSampler(GpuShader.LeanSampler, null); } catch { }
        }

        static void LoadFoam()
        {
            try
            {
                _foamTex = CreateFoamTexture(_device);
                _foamSrv = new ShaderResourceView(_device, _foamTex);
            }
            catch (Exception ex)
            {
                Drop(ref _foamTex);
                Log.Line("gpu water: Surf.dds unavailable; using procedural foam -- " + ex.Message);
            }
        }

        internal static Texture2D CreateFoamTexture(DxDevice device)
        {
            const string resource = "HopelessHydro.assets.Surf.dds";
            using (var stream = typeof(GpuWater).Assembly.GetManifestResourceStream(resource))
            {
                if (stream == null) throw new InvalidDataException("Missing " + resource);
                using (var reader = new BinaryReader(stream))
                {
                    byte[] h = reader.ReadBytes(128);
                    if (h.Length != 128 || BitConverter.ToUInt32(h, 0) != 0x20534444u ||
                        BitConverter.ToInt32(h, 4) != 124 || BitConverter.ToInt32(h, 76) != 32 ||
                        BitConverter.ToUInt32(h, 80) != 0x41u || BitConverter.ToInt32(h, 84) != 0 ||
                        BitConverter.ToInt32(h, 88) != 32 || BitConverter.ToUInt32(h, 104) != 0xFF000000u ||
                        BitConverter.ToInt32(h, 112) != 0)
                        throw new InvalidDataException("Expected an uncompressed DX9 RGBA8/BGRA8 2D DDS");
                    int width = BitConverter.ToInt32(h, 16), height = BitConverter.ToInt32(h, 12);
                    int mips = Math.Max(1, BitConverter.ToInt32(h, 28));
                    uint r = BitConverter.ToUInt32(h, 92), g = BitConverter.ToUInt32(h, 96), b = BitConverter.ToUInt32(h, 100);
                    bool bgra = r == 0x00FF0000u && b == 0x000000FFu;
                    if (g != 0x0000FF00u || (!bgra && !(r == 0x000000FFu && b == 0x00FF0000u)) ||
                        width < 1 || width > 16384 || height < 1 || height > 16384 ||
                        BitConverter.ToInt32(h, 20) != width * 4 || mips > 15)
                        throw new InvalidDataException("Unsupported DDS channel masks, dimensions, pitch or mips");
                    var boxes = new DataBox[mips];
                    int size = 0;
                    for (int i = 0; i < mips; i++)
                    {
                        if (i > 0 && (Math.Max(width, height) >> i) == 0)
                            throw new InvalidDataException("Too many DDS mip levels");
                        int pitch = Math.Max(1, width >> i) * 4;
                        boxes[i] = new DataBox(new IntPtr(size), pitch, pitch * Math.Max(1, height >> i));
                        size += boxes[i].SlicePitch;
                    }
                    if (stream.Length - stream.Position != size) throw new InvalidDataException("Invalid DDS mip payload length");
                    byte[] payload = reader.ReadBytes(size);
                    if (payload.Length != size) throw new EndOfStreamException(resource);
                    var pin = GCHandle.Alloc(payload, GCHandleType.Pinned);
                    try
                    {
                        IntPtr pixels = pin.AddrOfPinnedObject();
                        for (int i = 0; i < boxes.Length; i++)
                            boxes[i].DataPointer = pixels + boxes[i].DataPointer.ToInt32();
                        return new Texture2D(device, new Texture2DDescription
                        {
                            Width = width, Height = height, MipLevels = mips, ArraySize = 1,
                            Format = bgra ? SharpDX.DXGI.Format.B8G8R8A8_UNorm : SharpDX.DXGI.Format.R8G8B8A8_UNorm,
                            SampleDescription = new SharpDX.DXGI.SampleDescription(1, 0), Usage = ResourceUsage.Immutable,
                            BindFlags = BindFlags.ShaderResource
                        }, boxes);
                    }
                    finally { pin.Free(); }
                }
            }
        }
        static FftField _leanOld, _leanCur; static ushort[] _leanHalf;
        internal static int LeanUploads;
        const int LeanMips = 8;                                          // 128 .. 1
        static SamplerState LeanSampler()
        {
            if (_leanSampler == null)
                _leanSampler = new SamplerState(_device, new SamplerStateDescription { Filter = Filter.Anisotropic, AddressU = TextureAddressMode.Wrap, AddressV = TextureAddressMode.Wrap, AddressW = TextureAddressMode.Clamp, MaximumAnisotropy = 8, MinimumLod = 0, MaximumLod = float.MaxValue, MipLodBias = 0, ComparisonFunction = Comparison.Never });
            return _leanSampler;
        }
        static Texture2D _leanStageCur;
        static ShaderResourceView _leanCurSrv;

        static void CopyHalf2D(ushort[] src, int srcOffset, int width, int height, SharpDX.DataBox box, int dstY = 0)
        {
            int rowShorts = width * 4;
            int rowBytes = rowShorts * 2;
            var s16 = (short[])(object)src;
            if (box.RowPitch == rowBytes)
            {
                Marshal.Copy(s16, srcOffset, box.DataPointer + dstY * box.RowPitch, rowShorts * height);
            }
            else
            {
                for (int y = 0; y < height; y++)
                    Marshal.Copy(s16, srcOffset + y * rowShorts, box.DataPointer + (dstY + y) * box.RowPitch, rowShorts);
            }
        }

        static ShaderResourceView FftLeanUpload(DeviceContext ctx, FftSea.Pair p)
        {
            if (!BindDevice(ctx) || p == null || p.Cur == null) return null;
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            int N = FftField.N, S = FftSea.LeanSlices, HalfS = S / 2;
            if (_leanTex == null)
            {
                _leanTex = new Texture2D(_device, new Texture2DDescription { Width = N, Height = N, MipLevels = LeanMips, ArraySize = S, Format = SharpDX.DXGI.Format.R16G16B16A16_Float, SampleDescription = new SharpDX.DXGI.SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget, OptionFlags = ResourceOptionFlags.GenerateMipMaps });
                _leanSrv = new ShaderResourceView(_device, _leanTex);
                _leanCurSrv = new ShaderResourceView(_device, _leanTex, new ShaderResourceViewDescription
                {
                    Format = SharpDX.DXGI.Format.R16G16B16A16_Float,
                    Dimension = SharpDX.Direct3D.ShaderResourceViewDimension.Texture2DArray,
                    Texture2DArray = new ShaderResourceViewDescription.Texture2DArrayResource { MostDetailedMip = 0, MipLevels = LeanMips, FirstArraySlice = HalfS, ArraySize = HalfS }
                });
                _leanStage = new Texture2D(_device, new Texture2DDescription { Width = N, Height = N * S, MipLevels = 1, ArraySize = 1, Format = SharpDX.DXGI.Format.R16G16B16A16_Float, SampleDescription = new SharpDX.DXGI.SampleDescription(1, 0), Usage = ResourceUsage.Dynamic, BindFlags = BindFlags.ShaderResource, CpuAccessFlags = CpuAccessFlags.Write });
                _leanStageCur = new Texture2D(_device, new Texture2DDescription { Width = N, Height = N * HalfS, MipLevels = 1, ArraySize = 1, Format = SharpDX.DXGI.Format.R16G16B16A16_Float, SampleDescription = new SharpDX.DXGI.SampleDescription(1, 0), Usage = ResourceUsage.Dynamic, BindFlags = BindFlags.ShaderResource, CpuAccessFlags = CpuAccessFlags.Write });
                _leanHalf = new ushort[N * N * S * 4];
            }
            var older = p.Prev ?? p.Cur;
            // the same pair as last time: nothing to do. By the fields' build times as well as which buffers they are -- the worker
            // reuses four buffers, and at a slow frame rate the same two can come back holding newer fields
            if (ReferenceEquals(older, _leanOld) && ReferenceEquals(p.Cur, _leanCur) && older.Time == _leanOldT && p.Cur.Time == _leanCurT) return _leanSrv;

            bool sliding = ReferenceEquals(older, _leanCur) && older.Time == _leanCurT && p.Cur.HasLean;
            if (sliding)
            {
                // Shift already-mipped cur slices (6..11) -> older slices (0..5) on GPU, upload & mipgen ONLY the 6 new slices
                for (int k = 0; k < HalfS; k++)
                    for (int m = 0; m < LeanMips; m++)
                        ctx.CopySubresourceRegion(_leanTex, SharpDX.Direct3D11.Resource.CalculateSubResourceIndex(m, HalfS + k, LeanMips), null, _leanTex, SharpDX.Direct3D11.Resource.CalculateSubResourceIndex(m, k, LeanMips), 0, 0, 0);
                var box = ctx.MapSubresource(_leanStageCur, 0, MapMode.WriteDiscard, SharpDX.Direct3D11.MapFlags.None);
                try { CopyHalf2D(p.Cur.LeanHalf, 0, N, N * HalfS, box); }
                finally { ctx.UnmapSubresource(_leanStageCur, 0); }
                for (int k = 0; k < HalfS; k++)
                    ctx.CopySubresourceRegion(_leanStageCur, 0, new ResourceRegion(0, k * N, 0, N, (k + 1) * N, 1), _leanTex, SharpDX.Direct3D11.Resource.CalculateSubResourceIndex(0, HalfS + k, LeanMips), 0, 0, 0);
                ctx.GenerateMips(_leanCurSrv);
            }
            else
            {
                var box = ctx.MapSubresource(_leanStage, 0, MapMode.WriteDiscard, SharpDX.Direct3D11.MapFlags.None);
                try
                {
                    if (older.HasLean && p.Cur.HasLean)
                    {
                        CopyHalf2D(older.LeanHalf, 0, N, N * HalfS, box, 0);
                        CopyHalf2D(p.Cur.LeanHalf, 0, N, N * HalfS, box, N * HalfS);
                    }
                    else
                    {
                        FftSea.Lean(older, p.Cur, _leanHalf);
                        CopyHalf2D(_leanHalf, 0, N, N * S, box, 0);
                    }
                }
                finally { ctx.UnmapSubresource(_leanStage, 0); }
                for (int k = 0; k < S; k++)
                    ctx.CopySubresourceRegion(_leanStage, 0, new ResourceRegion(0, k * N, 0, N, (k + 1) * N, 1), _leanTex, SharpDX.Direct3D11.Resource.CalculateSubResourceIndex(0, k, LeanMips), 0, 0, 0);
                ctx.GenerateMips(_leanSrv);
            }
            _leanOld = older; _leanCur = p.Cur; _leanOldT = older.Time; _leanCurT = p.Cur.Time; LeanUploads++;
            GpuTimer.CpuLean((System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
            return _leanSrv;
        }

        static Texture2D _fftTex, _fftStage; static ShaderResourceView _fftSrv;
        static FftField _fftOld, _fftCur; static double _fftOldT = double.NaN, _fftCurT = double.NaN, _leanOldT = double.NaN, _leanCurT = double.NaN;
        internal static int FftUploads;
        // 2026-10-23 THE PAIR GOES UP ONCE, not every frame: 2 MB (two 512 x 256 half-float fields) was mapped and copied every frame,
        // on a deferred context (where a dynamic resource's contents last one command list, so it had to be). Now a dynamic stage is
        // filled when the worker has published a new pair, and copied into a default texture, which keeps it.
        static ShaderResourceView FftUpload(DeviceContext ctx, FftSea.Pair p)
        {
            if (!BindDevice(ctx) || p == null || p.Cur == null) return null;
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            if (_fftTex == null)
            {
                var desc = new Texture2DDescription { Width = FftField.TexW, Height = 2 * FftField.TexH, MipLevels = 1, ArraySize = 1, Format = SharpDX.DXGI.Format.R16G16B16A16_Float, SampleDescription = new SharpDX.DXGI.SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource };
                _fftTex = new Texture2D(_device, desc);
                _fftSrv = new ShaderResourceView(_device, _fftTex);
                desc.Usage = ResourceUsage.Dynamic; desc.CpuAccessFlags = CpuAccessFlags.Write;
                _fftStage = new Texture2D(_device, desc);
            }
            var older = p.Prev ?? p.Cur;
            if (ReferenceEquals(older, _fftOld) && ReferenceEquals(p.Cur, _fftCur) && older.Time == _fftOldT && p.Cur.Time == _fftCurT) return _fftSrv;
            var box = ctx.MapSubresource(_fftStage, 0, MapMode.WriteDiscard, SharpDX.Direct3D11.MapFlags.None);
            try
            {
                CopyHalf2D(older.Half, 0, FftField.TexW, FftField.TexH, box, 0);
                CopyHalf2D(p.Cur.Half, 0, FftField.TexW, FftField.TexH, box, FftField.TexH);
            }
            finally { ctx.UnmapSubresource(_fftStage, 0); }
            ctx.CopyResource(_fftStage, _fftTex);
            _fftOld = older; _fftCur = p.Cur; _fftOldT = older.Time; _fftCurT = p.Cur.Time; FftUploads++;
            GpuTimer.CpuFft((System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
            return _fftSrv;
        }

        static void Upload(DeviceContext ctx)
        {
            if (!BindDevice(ctx) || _cb == null) return;
            var box = ctx.MapSubresource(_cb, 0, MapMode.WriteDiscard, SharpDX.Direct3D11.MapFlags.None);
            Utilities.Write(box.DataPointer, Cb, 0, Cb.Length);
            ctx.UnmapSubresource(_cb, 0);
        }

        // 2026-10-25 the GPU water's shaders compile in the BACKGROUND (owner: "the initial water compile keeps freezing the game"):
        // the vertex and pixel shader and the wake's seven kernels went through the game's compiler on the render thread at the first
        // frame in a world. The compiler runs on any thread (MyShaderCompiler keeps its state [ThreadStatic]; the game's own cache
        // builder calls it in Parallel.For), so they compile on worker threads, and the water simply waits for them, frame by frame.
        static System.Threading.Tasks.Task<byte[][]> _shaderJob;
        static long _shaderJobStart;

        static bool Ensure()
        {
            if (_vs != null && _ps != null) return true;
            if (_shaderTried) return false;
            // Compiled bytecode survives device loss; its DX objects do not.
            if (_shaderJob != null && _device != null)
                return _shaderJob.IsCompleted && EnsureFinish();
            var render11 = AccessTools.TypeByName("VRageRender.MyRender11");
            var prop = render11.GetProperty("DeviceInstance", All);
            _device = prop == null ? null : prop.GetValue(null, null) as DxDevice;
            if (_device == null || _device.NativePointer == IntPtr.Zero) { Fault = "no device"; Log.Line("gpu water: OFF -- no Direct3D device found (MyRender11.DeviceInstance)"); GpuWave4.RevokeOceanShore(); return false; }
            _devicePtr = _device.NativePointer;
            if (_shaderJob != null) return _shaderJob.IsCompleted && EnsureFinish();
            object env = _env.GetValue(null);
            _matrices = env.GetType().GetField("Matrices", All);
            _camPos = _matrices.FieldType.GetField("CameraPosition", All);
            if (_camPos == null) { Fault = "no camera position"; Log.Line("gpu water: OFF -- the engine's camera position field was not found"); GpuWave4.RevokeOceanShore(); return false; }
            try
            {
                Expression field = Expression.Field(null, _env);
                if (_matrices.DeclaringType != _env.FieldType) field = Expression.Convert(field, _matrices.DeclaringType);
                _camGet = Expression.Lambda<Func<Vector3D>>(Expression.Field(Expression.Field(field, _matrices), _camPos)).Compile();
            }
            catch (Exception ex) { _camGet = null; Log.Line("gpu water: camera getter falls back to reflection -- " + ex.Message); }
            // the shader: the game's file + the shared water + the GPU variant, compiled by the engine
            var sw = System.Diagnostics.Stopwatch.StartNew();
            string game = Path.Combine(VRage.FileSystem.MyFileSystem.ContentPath, "Shaders", Pixels.GameFile.Replace('/', Path.DirectorySeparatorChar));
            _shaderShadow = Pixels.ShadowBound;
            string why;
            string patched = Pixels.Patch(File.ReadAllText(game), Pixels.Water(), _shaderShadow, out why);
            string gpu = patched == null ? null : GpuShader.Make(patched, out why);
            if (gpu == null) { Fault = "the GPU shader could not be made: " + why; Log.Line("gpu water: OFF -- " + Fault); GpuWave4.RevokeOceanShore(); return false; }
            string folder = Path.Combine(W.WLog.Folder, "Shaders", "Billboards");
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, "BillboardsGpu.hlsl");
            if (!File.Exists(path) || File.ReadAllText(path) != gpu) File.WriteAllText(path, gpu);
            // 2026-11-10 (task #109) Hydro's own program: the variant with the flow map and its mesh (GpuShader.MakeHydro)
            string hwhy, hydroSrc = GpuShader.MakeHydro(gpu, out hwhy), hydroPath = Path.Combine(folder, "BillboardsHydro.hlsl");
            if (hydroSrc != null && (!File.Exists(hydroPath) || File.ReadAllText(hydroPath) != hydroSrc)) File.WriteAllText(hydroPath, hydroSrc);
            if (hydroSrc == null) Log.Line("gpu water: Hydro's own program not made (" + hwhy + ") -- Hydro draws as billboards");
            var macros = new[] { new ShaderMacro("LIT_PARTICLE", ""), new ShaderMacro("SOFT_PARTICLE", "") };
            // 2026-10-24 the interaction field's compute shaders (GpuWake): one file, an entry per W_E; the water draws without them if they fail
            string wpath = Path.Combine(folder, "WakeSim.hlsl");
            if (!File.Exists(wpath) || File.ReadAllText(wpath) != GpuWake.Source) File.WriteAllText(wpath, GpuWake.Source);
            int kernels = GpuWake.Entries.Length;
            // 2026-11-08 the near-shore water's kernels (GpuSurf): its own file, an entry per S_E, and the fill (the water's waves, GpuSurf.FillSource)
            string spath = Path.Combine(folder, "SurfSim.hlsl"), fpath = Path.Combine(folder, "SurfFill.hlsl"), fwhy;
            string fillSrc = GpuSurf.FillSource(out fwhy);
            if (!File.Exists(spath) || File.ReadAllText(spath) != GpuSurf.Source) File.WriteAllText(spath, GpuSurf.Source);
            if (fillSrc != null && (!File.Exists(fpath) || File.ReadAllText(fpath) != fillSrc)) File.WriteAllText(fpath, fillSrc);
            if (fillSrc == null) Log.Line("gpu water: the near-shore water's fill not made -- " + fwhy);
            int skernels = GpuSurf.Entries.Length;
            // 2026-11-10 THE WATERFALL'S OWN SHADER (Waterfall.hlsl, embedded): its vertex and pixel stages, the last two entries
            string fallPath = Path.Combine(folder, "Waterfall.hlsl"), fallSrc = null;
            try
            {
                using (var rs = PluginAssets.Open("HopelessWater.shaders.Waterfall.hlsl", PluginAssets.ShadersKey, "Waterfall.hlsl"))
                    if (rs != null) using (var rd = new StreamReader(rs)) fallSrc = rd.ReadToEnd();
                if (fallSrc != null && (!File.Exists(fallPath) || File.ReadAllText(fallPath) != fallSrc)) File.WriteAllText(fallPath, fallSrc);
            }
            catch (Exception ex) { fallSrc = null; Log.Line("gpu water: the waterfall shader not written -- " + ex.Message); }
            if (fallSrc == null) Log.Line("gpu water: no waterfall shader in the DLL -- the falls are not drawn");
            // 2026-11-10 THE DIFFUSE PARTICLES: their kernels (GpuDiffuse.Source, a file, an entry per D_E) and their draw (Diffuse.hlsl, embedded)
            string dpath = Path.Combine(folder, "DiffuseSim.hlsl"), diffPath = Path.Combine(folder, "Diffuse.hlsl"), diffSrc = null;
            try
            {
                if (!File.Exists(dpath) || File.ReadAllText(dpath) != GpuDiffuse.Source) File.WriteAllText(dpath, GpuDiffuse.Source);
                using (var rs = PluginAssets.Open("HopelessWater.shaders.Diffuse.hlsl", PluginAssets.ShadersKey, "Diffuse.hlsl"))
                    if (rs != null) using (var rd = new StreamReader(rs)) diffSrc = Pixels.WithGridWaterMask(rd.ReadToEnd());
                if (diffSrc != null && (!File.Exists(diffPath) || File.ReadAllText(diffPath) != diffSrc)) File.WriteAllText(diffPath, diffSrc);
            }
            catch (Exception ex) { diffSrc = null; Log.Line("gpu water: the diffuse particles' shaders not written -- " + ex.Message); }
            if (diffSrc == null) Log.Line("gpu water: no diffuse draw shader in the DLL -- the particles are not drawn");
            // 2026-11-11 THE STREAMS IN CM (GpuStream): the near-shore kernels at SN 1024 (a file, an entry per S_E) and the mesh kernel
            string stPath = Path.Combine(folder, "StreamSim.hlsl"), stMesh = Path.Combine(folder, "StreamMesh.hlsl"); string stSrc = GpuStream.SimSource, stCheck = GpuStream.SimCheck();
            if (stCheck != null) Log.Line("gpu water: the stream window's kernels not made -- " + stCheck);
            if (!File.Exists(stPath) || File.ReadAllText(stPath) != stSrc) File.WriteAllText(stPath, stSrc);
            if (!File.Exists(stMesh) || File.ReadAllText(stMesh) != GpuStream.MeshSource) File.WriteAllText(stMesh, GpuStream.MeshSource);
            _shaderPath = path; _shaderJobStart = sw.ElapsedMilliseconds; _shaderClock = sw;
            _shaderJob = System.Threading.Tasks.Task.Factory.StartNew(() =>
            {
                int baseN = 2 + kernels + skernels + 1 + 2 + 2 + GpuDiffuse.Entries.Length + 2;
                int diffBase = 2 + kernels + skernels + 5, diffCount = GpuDiffuse.Entries.Length;
                var r = new byte[baseN + skernels + 1][];   // + 2026-11-11 the stream window: its kernels and its mesh   // + 2026-11-10 the diffuse particles: their kernels, vertex, pixel
                // Bytecode only, on the pool. The device objects are made later on the render thread (EnsureFinish).
                // A 32 MB compile thread still died in d3dcompiler_47 and left the last frame on the desktop.
                System.Threading.Tasks.Parallel.For(0, r.Length, new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Math.Min(4, Environment.ProcessorCount / 2)) }, i =>
                {
                    int k = i == 0 ? 1 : i == 1 ? 0 : i;
                    if (k < 2) r[k] = Compile(path, macros, k);
                    else if (k < 2 + kernels) r[k] = Compile(wpath, new[] { new ShaderMacro("W_E", (k - 2).ToString()) }, 3);
                    else if (k < 2 + kernels + skernels) r[k] = Compile(spath, new[] { new ShaderMacro("S_E", (k - 2 - kernels).ToString()) }, 3);
                    else if (k == 2 + kernels + skernels) r[k] = fillSrc == null ? null : Compile(fpath, new ShaderMacro[0], 3);
                    else if (k <= 2 + kernels + skernels + 2) r[k] = fallSrc == null ? null : CompileFall(fallPath, k == 2 + kernels + skernels + 1 ? 0 : 1);
                    else if (k <= 2 + kernels + skernels + 4) r[k] = hydroSrc == null ? null : Compile(hydroPath, macros, k == 2 + kernels + skernels + 3 ? 0 : 1);
                    else if (k < diffBase + diffCount) r[k] = CompileOwn(dpath, "HopelessWater/DiffuseSim.hlsl", new[] { new ShaderMacro("D_E", (k - diffBase).ToString()) }, 3);
                    else if (k >= baseN) r[k] = stCheck != null ? null : k < baseN + skernels ? CompileOwn(stPath, "HopelessWater/StreamSim.hlsl", new[] { new ShaderMacro("S_E", (k - baseN).ToString()) }, 3) : CompileOwn(stMesh, "HopelessWater/StreamMesh.hlsl", new ShaderMacro[0], 3);
                    else r[k] = diffSrc == null ? null : CompileOwn(diffPath, "HopelessWater/Diffuse.hlsl", new ShaderMacro[0], k == diffBase + diffCount ? 0 : 1);
                });
                return r;
            }, System.Threading.Tasks.TaskCreationOptions.LongRunning);
            Log.Line("gpu water: compiling its shaders in the background (vertex, pixel, " + kernels + " wake kernels and " + (skernels + 1) + " near-shore kernels); the sea is drawn when they are done");
            return false;
        }

        static string _shaderPath; static System.Diagnostics.Stopwatch _shaderClock;
        static bool _standardSeen;

        /// <summary>Render thread, once the background compile is done: make the shaders and buffers.</summary>
        static bool EnsureFinish()
        {
            _shaderTried = true;
            byte[][] r;
            try { r = _shaderJob.Result; } catch (Exception ex) { Fault = "the GPU shader compile threw: " + (ex.InnerException ?? ex).Message; Log.Line("gpu water: OFF -- " + Fault); GpuWave4.RevokeOceanShore(); return false; }
            byte[] vsb = r[0], psb = r[1];
            if (vsb == null || psb == null) return false;
            string path = _shaderPath; var sw = _shaderClock;
            GpuWake.Ensure(_device, (name, e) => r[2 + e]);
            { int wk = GpuWake.Entries.Length, sk = GpuSurf.Entries.Length; GpuSurfDrive.Ensure(_device, e => r[2 + wk + e], r.Length > 2 + wk + sk ? r[2 + wk + sk] : null); }
            _wakeCb = new DxBuffer(_device, new BufferDescription { SizeInBytes = GpuWake.RenderCb.Length * 4, Usage = ResourceUsage.Dynamic, BindFlags = BindFlags.ConstantBuffer, CpuAccessFlags = CpuAccessFlags.Write });
            _vs = new VertexShader(_device, vsb);
            _ps = new PixelShader(_device, psb);
            _cb = new DxBuffer(_device, new BufferDescription { SizeInBytes = Cb.Length * 4, Usage = ResourceUsage.Dynamic, BindFlags = BindFlags.ConstantBuffer, CpuAccessFlags = CpuAccessFlags.Write });
            int size = Marshal.SizeOf(typeof(GpuPatch));
            _patchBuf = new DxBuffer(_device, new BufferDescription { SizeInBytes = size * MaxPatches, Usage = ResourceUsage.Dynamic, BindFlags = BindFlags.ShaderResource, CpuAccessFlags = CpuAccessFlags.Write, OptionFlags = ResourceOptionFlags.BufferStructured, StructureByteStride = size });
            _patchSrv = new ShaderResourceView(_device, _patchBuf);
            int rsize = Marshal.SizeOf(typeof(GpuRiver));
            _riverBuf = new DxBuffer(_device, new BufferDescription { SizeInBytes = rsize * MaxRivers, Usage = ResourceUsage.Dynamic, BindFlags = BindFlags.ShaderResource, CpuAccessFlags = CpuAccessFlags.Write, OptionFlags = ResourceOptionFlags.BufferStructured, StructureByteStride = rsize });
            _riverSrv = new ShaderResourceView(_device, _riverBuf);
            {   // 2026-11-11 the stream window (GpuStream): its kernels and mesh, the last entries
                int sk = GpuSurf.Entries.Length, bn = r.Length - sk - 1;
                if (bn > 0) { var ks = new byte[sk][]; Array.Copy(r, bn, ks, 0, sk); GpuStream.Ensure(_device, ks, r[bn + sk]); }
            }
            {   // 2026-11-10 the diffuse particles (GpuDiffuseDrive): their kernels after Hydro's two entries, then their draw's two
                int wk = GpuWake.Entries.Length, sk = GpuSurf.Entries.Length, di = 2 + wk + sk + 1 + 2 + 2;
                int dn = GpuDiffuse.Entries.Length;
                if (r.Length >= di + dn + 2) { var ks = new byte[dn][]; Array.Copy(r, di, ks, 0, dn); GpuDiffuseDrive.Ensure(_device, ks, r[di + dn], r[di + dn + 1]); }
            }
            {   // 2026-11-10 the waterfall's shader and its lips' buffer (none: the falls are not drawn, the rest is)
                int wk = GpuWake.Entries.Length, sk = GpuSurf.Entries.Length, fi = 2 + wk + sk + 1;
                if (r.Length > fi + 1 && r[fi] != null && r[fi + 1] != null)
                {
                    _fallVs = new VertexShader(_device, r[fi]); _fallPs = new PixelShader(_device, r[fi + 1]);
                    int fsize = Marshal.SizeOf(typeof(GpuFall));
                    _fallBuf = new DxBuffer(_device, new BufferDescription { SizeInBytes = fsize * GpuFalls.MaxLips, Usage = ResourceUsage.Dynamic, BindFlags = BindFlags.ShaderResource, CpuAccessFlags = CpuAccessFlags.Write, OptionFlags = ResourceOptionFlags.BufferStructured, StructureByteStride = fsize });
                    _fallSrv = new ShaderResourceView(_device, _fallBuf);
                    _fallCb = new DxBuffer(_device, new BufferDescription { SizeInBytes = 32, Usage = ResourceUsage.Dynamic, BindFlags = BindFlags.ConstantBuffer, CpuAccessFlags = CpuAccessFlags.Write });
                    Log.Line("gpu water: the waterfall shader compiled (" + r[fi].Length + " + " + r[fi + 1].Length + " B, " + fsize + " B a lip)");
                }
                else Log.Line("gpu water: the waterfall shader did not compile -- the falls are not drawn");
                int hi = fi + 2;   // 2026-11-10 Hydro's own program and its mesh buffer (none: Hydro keeps its billboards)
                if (r.Length > hi + 1 && r[hi] != null && r[hi + 1] != null)
                {
                    _hydVs = new VertexShader(_device, r[hi]); _hydPs = new PixelShader(_device, r[hi + 1]);
                    int hsize = Marshal.SizeOf(typeof(GpuHVert));
                    _hydBuf = new DxBuffer(_device, new BufferDescription { SizeInBytes = hsize * GpuHydro.MaxVerts, Usage = ResourceUsage.Dynamic, BindFlags = BindFlags.ShaderResource, CpuAccessFlags = CpuAccessFlags.Write, OptionFlags = ResourceOptionFlags.BufferStructured, StructureByteStride = hsize });
                    _hydSrv = new ShaderResourceView(_device, _hydBuf);
                    GpuHydro.Ready = true;
                    Log.Line("gpu water: Hydro's own program compiled (" + r[hi].Length + " + " + r[hi + 1].Length + " B, the flow map) -- Hydro's water drawn by it, not as billboards");
                }
                else Log.Line("gpu water: Hydro's own program did not compile -- Hydro draws as billboards");
            }
            _empty2D = new ShaderResourceView(_device, Immutable(new byte[4], 1, 1, SharpDX.DXGI.Format.R8_UNorm, 1));
            LoadFoam();
            GpuTimer.Init(_device);
            Log.Line("gpu water: the shader compiled by the game's compiler (" + vsb.Length + " + " + psb.Length + " B, " + sw.ElapsedMilliseconds + " ms" + (_shaderShadow ? ", the shadow per pixel" : "") + ") -> " + path);
            return true;
        }

        static System.Reflection.FieldInfo _ignoreDepth;
        static VertexShader _hydVs; static PixelShader _hydPs; static DxBuffer _hydBuf; static ShaderResourceView _hydSrv;
        static readonly GpuHVert[] _hydArr = new GpuHVert[GpuHydro.MaxVerts];
        internal static int HydroDrawn, StreamDrawn;   // StreamDrawn (2026-11-11): the GPU stream window's triangles (most of them empty)
        internal static int DiffuseDrawn; internal static float DiffuseDebug;   // 2026-11-10 the diffuse particles drawn this frame; /water diffuse debug (classes in colour)
        static VertexShader _fallVs; static PixelShader _fallPs; static DxBuffer _fallBuf, _fallCb; static ShaderResourceView _fallSrv;
        internal static int FallsDrawn;
        static byte[] CompileOwn(string path, string name, ShaderMacro[] macros, int profile)
        {
            var args = new object[] { path, macros, Enum.ToObject(_profileType, profile), name, true, false, false, null, null, false, false };
            try { var b = (byte[])_compile11.Invoke(null, args); if (b == null) Log.Line("gpu water: " + name + " did not compile (profile " + profile + "):\n" + (args[7] as string)); return b; }
            catch (Exception ex) { Log.Line("gpu water: " + name + " did not compile (profile " + profile + ") -- " + Describe(ex) + (args[7] as string != null ? ":\n" + args[7] : "")); return null; }
        }

        static byte[] CompileFall(string path, int profile)
        {
            var args = new object[] { path, new ShaderMacro[0], Enum.ToObject(_profileType, profile), "HopelessWater/Waterfall.hlsl", true, false, false, null, null, false, false };
            try { var b = (byte[])_compile11.Invoke(null, args); if (b == null) Log.Line("gpu water: the waterfall shader did not compile (" + (profile == 0 ? "vertex" : "pixel") + "):\n" + (args[7] as string)); return b; }
            catch (Exception ex) { Log.Line("gpu water: the waterfall shader did not compile (" + (profile == 0 ? "vertex" : "pixel") + ") -- " + Describe(ex) + (args[7] as string != null ? ":\n" + args[7] : "")); return null; }
        }

        static byte[] Compile(string path, ShaderMacro[] macros, int profile)
        {
            var args = new object[] { path, macros, Enum.ToObject(_profileType, profile), "HopelessWater/BillboardsGpu.hlsl", true, false, false, null, null, false, false };
            byte[] bytes;
            // 2026-10-23: the engine's compiler throws on an error (the vertex shader's X4580 in the game was logged only as "a frame
            // failed -- Exception has been thrown by the target of an invocation", once, and the water silently never drawn): say so
            try { bytes = (byte[])_compile11.Invoke(null, args); }
            catch (Exception ex)
            {
                Fault = "the GPU shader did not compile (" + (profile == 0 ? "vertex" : "pixel") + ")";
                Log.Line("gpu water: OFF -- " + Fault + " -- " + Describe(ex) + (args[7] as string != null ? ":\n" + args[7] : ""));
                GpuWave4.RevokeOceanShore();
                return null;
            }
            if (bytes == null) { Fault = "the GPU shader did not compile (" + (profile == 0 ? "vertex" : "pixel") + ")"; Log.Line("gpu water: OFF -- " + Fault + ":\n" + (args[7] as string)); GpuWave4.RevokeOceanShore(); }
            return bytes;
        }

        // 2026-10-26 STAGE B PART 2: Hydro's blocks by depth on the device (R8, NB x NB, t49), made again only when Hydro's version changes
        static Texture2D _ownTex; static ShaderResourceView _ownSrv; static int _ownVerUp = int.MinValue;
        internal static int OwnUploads;
        static ShaderResourceView OwnUpload(HydroOwn o)
        {
            if (o == null) return null;
            if (o.Version == _ownVerUp && _ownSrv != null) return _ownSrv;
            Release(ref _ownSrv); if (_ownTex != null) { _ownTex.Dispose(); _ownTex = null; }
            var px = new byte[o.Own.Length]; for (int k = 0; k < px.Length; k++) px[k] = o.Own[k] != 0 ? (byte)255 : (byte)0;
            _ownTex = Immutable(px, o.NB, o.NB, SharpDX.DXGI.Format.R8_UNorm, 1);
            _ownSrv = new ShaderResourceView(_device, _ownTex);
            _ownVerUp = o.Version; OwnUploads++;
            if (OwnUploads == 1) Log.Line("gpu water: Hydro's shallows on the device -- " + HydroLink.OwnDescribe());
            return _ownSrv;
        }

        // 2026-12-13 (0.1.3) THE GLOBAL COAST FIELD (CoastField.cs): baked on a worker for (planet, the sea body's drawn level), uploaded once
        // as an immutable R16_Float 2048 x 1024 at t110, let go when the field is gone (session end) or the device is.
        static Texture2D _coastTex; static ShaderResourceView _coastSrv; static int _coastVer; static IntPtr _coastDevice;

        /// <summary>Game thread, every frame: ask for a bake when the sea body's drawn level has none (cheap when it has).</summary>
        static void RequestCoast(GpuFrame fr)
        {
            var surf = SheetLakes.Surf;
            if (fr == null) return;
            if (surf != null) fr.PlanetId = surf.PlanetId;
            if (fr.PlanetId == 0L && HopelessHydro.HydroSession.Region != null) fr.PlanetId = HopelessHydro.HydroSession.Region.PlanetId;
            if (fr.HydroOnly || surf == null || surf.Planet == null) return;
            GpuBody sea = null;
            foreach (var b in fr.Bodies) if (IsOceanBody(b)) { sea = b; break; }
            if (sea == null || !CoastField.Want(surf.PlanetId, sea.Level)) return;
            var pin = surf.Pin();
            if (!pin.Valid) return;
            CoastField.Start(surf.PlanetId, sea.Level, d => surf.Height(d), pin, surf.Name);
        }

        /// <summary>The sea body: the manifest's sea (Id 0) or a saved /water ocean tile (Id -1, named "ocean...").</summary>
        internal static bool IsOceanBody(GpuBody b)
        {
            return b != null && (b.Id == 0f || (b.Id == -1f && b.Name != null && b.Name.StartsWith("ocean", StringComparison.Ordinal)));
        }

        /// <summary>Game-free: true when body b must be skipped from GPU drawing so drowned lakes below the active sea
        /// or lower water bodies seen from underwater never render topside sky/cloud reflections beneath the water surface.</summary>
        internal static bool ShouldSkipBody(GpuFrame f, GpuBody b, double activeSeaLevel, double eyeSurfaceLevel)
        {
            if (f == null || b == null) return true;
            if (b.Id > 0f && SheetLakes.IsLakeSubmergedUnderSea(b.Level, activeSeaLevel)) return true;
            if (f.EyeDepth > 0.05f && b.EyeDepth <= -1e5f && !double.IsNaN(eyeSurfaceLevel) && b.Level <= eyeSurfaceLevel + 0.25)
                return true;
            return false;
        }

        /// <summary>Render thread: the field's SRV (uploaded when new), or null while none is ready; level/planet: what it was baked for.</summary>
        static ShaderResourceView ServiceCoast(out double level, out long planet)
        {
            var r = CoastField.Current;
            level = r != null ? r.Level : double.NaN;
            planet = r != null ? r.Planet : 0;
            if (r == null) { if (_coastSrv != null) ReleaseCoast(); return null; }
            if (_coastSrv != null && _coastVer == r.Version && _coastDevice == _devicePtr) return _coastSrv;
            ReleaseCoast();
            try
            {
                var bytes = new byte[CoastField.W * CoastField.H * 2];
                System.Buffer.BlockCopy(r.Half, 0, bytes, 0, bytes.Length);
                _coastTex = Immutable(bytes, CoastField.W, CoastField.H, SharpDX.DXGI.Format.R16_Float, 2);
                _coastSrv = new ShaderResourceView(_device, _coastTex);
                _coastVer = r.Version; _coastDevice = _devicePtr;
                Log.Line("gpu water: the global coast field on the device (4 MiB, level " + r.Level.ToString("0.0") + ")");
            }
            catch (Exception ex) { ReleaseCoast(); level = double.NaN; planet = 0; Log.Line("gpu water: the coast field could not be uploaded -- " + ex.Message); return null; }
            return _coastSrv;
        }

        static void ReleaseCoast()
        {
            Release(ref _coastSrv);
            if (_coastTex != null) { try { _coastTex.Dispose(); } catch { } _coastTex = null; }
            _coastVer = 0; _coastDevice = IntPtr.Zero;
        }

        static void NullFineSlots(DeviceContext ctx)
        {
            ctx.VertexShader.SetShaderResource(GpuShader.FineIdxSlot, null);
            ctx.PixelShader.SetShaderResource(GpuShader.FineIdxSlot, null);
            ctx.VertexShader.SetShaderResource(GpuShader.FineAtlasSlot, null);
            ctx.PixelShader.SetShaderResource(GpuShader.FineAtlasSlot, null);
            ctx.VertexShader.SetShaderResource(GpuShader.ShoreFieldSlot, null);
            ctx.PixelShader.SetShaderResource(GpuShader.ShoreFieldSlot, null);
            ctx.PixelShader.SetShaderResource(GpuShader.CoastSlot, null);
        }

        static void MakeMasks(Manifest m)
        {
            Release(ref _oceanSrv); Release(ref _lakeSrv); if (_oceanTex != null) { _oceanTex.Dispose(); _oceanTex = null; } if (_lakeTex != null) { _lakeTex.Dispose(); _lakeTex = null; }
            _maskFor = m;
            if (m.Mask != null && m.MaskW > 0 && m.MaskH > 0)
            {
                var near = GpuData.OceanNearMask(m);
                _oceanTex = Immutable(near, m.MaskW, m.MaskH, SharpDX.DXGI.Format.R8_UNorm, 1);
                _oceanSrv = new ShaderResourceView(_device, _oceanTex);
            }
            if (m.LakeIds != null && m.LakeW > 0 && m.LakeH > 0)
            {
                var bytes = new byte[m.LakeIds.Length * 2];
                System.Buffer.BlockCopy(m.LakeIds, 0, bytes, 0, bytes.Length);
                _lakeTex = Immutable(bytes, m.LakeW, m.LakeH, SharpDX.DXGI.Format.R16_UInt, 2);
                _lakeSrv = new ShaderResourceView(_device, _lakeTex);
            }
            Log.Line("gpu water: the manifest's masks on the device -- ocean " + m.MaskW + " x " + m.MaskH + ", lakes " + m.LakeW + " x " + m.LakeH);
        }

        static int IceKey(SheetLake L) { return L.IceVersion ^ (VoxelIce.Version << 12); }

        static int _tileUploadsThisFrame;

        static ShaderResourceView[] Tile(SheetLake L, bool priority = false)
        {
            ShaderResourceView[] v = null;
            int ver, terrain;
            if (_tiles.TryGetValue(L, out v))
            {
                if (_tileIce.TryGetValue(L, out ver) && ver == IceKey(L)
                    && _tileTerrain.TryGetValue(L, out terrain) && terrain == L.TerrainVersion) return v;
                // v0.2.4: keep existing valid tile on ice-version refresh if this frame's upload budget is used
                // (never dispose live textures before checking the throttle — prevents multi-frame lake flicker on VoxelIce bumps).
                if (!priority && _tileUploadsThisFrame >= 1) return v;
            }
            else if (!priority && _tileUploadsThisFrame >= 1)
            {
                // Brand-new non-priority lake tile deferred to next frame; caller skips drawing null-SRV body cleanly.
                return null;
            }
            ShaderResourceView[] previous = v;
            WaterLake owner = null; foreach (var wl in WaterBody.All) if (ReferenceEquals(wl.Sheet, L)) { owner = wl; break; }
            var live = new HashSet<SheetLake>(); var f = _frame; if (f != null) foreach (var b in f.Bodies) if (b.Tile != null) live.Add(b.Tile);
            foreach (var old in _tiles.Keys.Where(x => !live.Contains(x)).ToList()) { DisposeTileSrvs(_tiles[old]); _tiles.Remove(old); _tileIce.Remove(old); _tileTerrain.Remove(old); }
            // v0.2.4: use prepacked bytes from worker thread; repack GpuGroundBytes if SeaIce.Live bumped IceVersion
            if (L.GpuWetBytes == null || L.GpuGroundBytes == null) L.PrepareGpuAndShore();
            else if (L.GpuGroundIceVersion != L.IceVersion) L.PackGpuGround();
            int n = L.Grid.N;
            int S = L.Sub;
            byte[] gb = L.GpuGroundBytes;
            byte[] wb = L.GpuWetBytes;
            if (gb == null || wb == null) return v;
            // VoxelIce overlay: zero out ice where voxel ice covers (must be done on render thread)
            if (L.IceCells > 0 && owner != null)
            {
                gb = (byte[])gb.Clone();
                for (int i = 0; i < n * n; i++)
                {
                    int o = (2 * i + 1) * 4;
                    float ice = System.BitConverter.ToSingle(gb, o);
                    if (ice > 0 && VoxelIce.Covers(owner.Centre + L.Grid.Dir(i % n + .5, i / n + .5) * (L.Grid.R0 + L.Level)))
                    {
                        gb[o] = 0; gb[o + 1] = 0; gb[o + 2] = 0; gb[o + 3] = 0;
                    }
                }
            }
            using (var gt = Immutable(gb, n, n, SharpDX.DXGI.Format.R32G32_Float, 8))
            using (var wt = Immutable(wb, n, n, SharpDX.DXGI.Format.R32G32_UInt, 8))
            {
                ShaderResourceView shoreSrv = null;
                if (L.GpuShoreBytes != null && L.GpuShoreBytes.Length == n * n * 8)
                {
                    using (var st = Immutable(L.GpuShoreBytes, n, n, SharpDX.DXGI.Format.R16G16B16A16_Float, 8))
                        shoreSrv = new ShaderResourceView(_device, st);
                }
                if (L.GpuFineIdxBytes != null && L.GpuFineAtlasBytes != null && L.GpuFineW > 0)
                {
                    using (var it = Immutable(L.GpuFineIdxBytes, n, n, SharpDX.DXGI.Format.R32_UInt, 4))
                    using (var at = Immutable(L.GpuFineAtlasBytes, L.GpuFineW, L.GpuFineRows, SharpDX.DXGI.Format.R16_Float, 2))
                        v = new[] { new ShaderResourceView(_device, gt), new ShaderResourceView(_device, wt), new ShaderResourceView(_device, it), new ShaderResourceView(_device, at), shoreSrv };
                }
                else v = new[] { new ShaderResourceView(_device, gt), new ShaderResourceView(_device, wt), null, null, shoreSrv };
            }
            DisposeTileSrvs(previous);
            _tiles[L] = v;
            _tileIce[L] = IceKey(L);
            _tileTerrain[L] = L.TerrainVersion;
            _tileUploadsThisFrame++;
            return v;
        }

        static void DisposeTileSrvs(ShaderResourceView[] srvs)
        {
            if (srvs == null) return;
            for (int i = 0; i < srvs.Length; i++)
            {
                var s = srvs[i];
                if (s == null) continue;
                try { if (!s.IsDisposed && s.Resource != null && !s.Resource.IsDisposed) s.Resource.Dispose(); } catch { }
                DropGpu(s);
            }
        }

        static ShaderResourceView Atlas(byte kind)
        {
            string path = kind == Liquids.MethaneKind ? (W.Look.MethanePath ?? W.Look.SurfaceTexture) : W.Look.SurfaceTexture;
            ShaderResourceView v;
            if (path == null) return null;
            if (_atlas.TryGetValue(path, out v)) return v;
            try { v = DdsTexture(path); }
            catch (Exception ex) { Log.Line("gpu water: the water's texture " + path + " could not be read (" + ex.Message + "); drawn without it"); v = null; }
            _atlas[path] = v;
            return v;
        }

        /// <summary>A .dds (DXT1, DXT5, or 32-bit BGRA) with its mips, immutable.</summary>
        static ShaderResourceView DdsTexture(string path)
        {
            var d = File.ReadAllBytes(path);
            if (d.Length < 128 || d[0] != 'D' || d[1] != 'D' || d[2] != 'S' || d[3] != ' ') throw new InvalidDataException("not a DDS file");
            int h = BitConverter.ToInt32(d, 12), w = BitConverter.ToInt32(d, 16), mips = Math.Max(1, BitConverter.ToInt32(d, 28));
            string four = System.Text.Encoding.ASCII.GetString(d, 84, 4);
            int bits = BitConverter.ToInt32(d, 88);
            SharpDX.DXGI.Format fmt; int block;   // bytes a 4x4 block, or 0 for 4 bytes a pixel
            if (four == "DXT1") { fmt = SharpDX.DXGI.Format.BC1_UNorm; block = 8; }
            else if (four == "DXT5") { fmt = SharpDX.DXGI.Format.BC3_UNorm; block = 16; }
            else if (bits == 32 && BitConverter.ToUInt32(d, 92) == 0x00ff0000u) { fmt = SharpDX.DXGI.Format.B8G8R8A8_UNorm; block = 0; }
            else throw new InvalidDataException("format " + four + "/" + bits + " bits");
            var rects = new DataBox[mips]; var handles = new List<GCHandle>();
            int off = 128, mw = w, mh = h;
            var pin = GCHandle.Alloc(d, GCHandleType.Pinned); handles.Add(pin);
            try
            {
                for (int i = 0; i < mips; i++)
                {
                    int pitch = block > 0 ? Math.Max(1, (mw + 3) / 4) * block : mw * 4;
                    int rows = block > 0 ? Math.Max(1, (mh + 3) / 4) : mh;
                    if (off + pitch * rows > d.Length) { mips = i; Array.Resize(ref rects, i); break; }
                    rects[i] = new DataBox(pin.AddrOfPinnedObject() + off, pitch, pitch * rows);
                    off += pitch * rows; mw = Math.Max(1, mw / 2); mh = Math.Max(1, mh / 2);
                }
                var tex = new Texture2D(_device, new Texture2DDescription { Width = w, Height = h, MipLevels = mips, ArraySize = 1, Format = fmt, SampleDescription = new SharpDX.DXGI.SampleDescription(1, 0), Usage = ResourceUsage.Immutable, BindFlags = BindFlags.ShaderResource }, rects);
                return new ShaderResourceView(_device, tex);
            }
            finally { foreach (var g in handles) g.Free(); }
        }

        static Texture2D Immutable(byte[] data, int w, int h, SharpDX.DXGI.Format fmt, int bytesPerTexel)
        {
            var pin = GCHandle.Alloc(data, GCHandleType.Pinned);
            try
            {
                return new Texture2D(_device, new Texture2DDescription { Width = w, Height = h, MipLevels = 1, ArraySize = 1, Format = fmt, SampleDescription = new SharpDX.DXGI.SampleDescription(1, 0), Usage = ResourceUsage.Immutable, BindFlags = BindFlags.ShaderResource },
                                     new DataRectangle(pin.AddrOfPinnedObject(), w * bytesPerTexel));
            }
            finally { pin.Free(); }
        }

        static void Release(ref ShaderResourceView v) { if (v != null) { v.Dispose(); v = null; } }

        // the shared "a water triangle was drawn in the last second" box (Emitter.DrawnBox): the scene copy (t3) is made only then
        static void MarkDrawn()
        {
            var box = AppDomain.CurrentDomain.GetData("HopelessWorlds.Drawn/1") as int[];
            if (box != null && box.Length > 0) box[0] = Environment.TickCount;
        }

        internal static string Status()
        {
            return "gpu water: " + (Off ? "OFF (/water gpu on)" : Fault != null ? "FAULT " + Fault : !Hooked ? "not attached" : Live ? "drawing -- " + Note : "attached, nothing drawn yet")
                 + "; " + GpuTimer.Describe() + "; " + GpuDiffuseDrive.Describe() + "; " + GpuDiffuseRiver.Describe(false) + "; " + Draws + " frames drawn; rivers (" + ProphesyLink.Note + "): " + GpuRivers.Describe + ", " + GpuRivers.NoChannel + " segment draws left out with no channel; river mouths: " + GpuMouths.Note + ", " + GpuMouths.Count + " near the eye calm the body's waves by the river's jet; " + HydroLink.Describe();
        }
    }
}
