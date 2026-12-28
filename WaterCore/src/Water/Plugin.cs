// HOPELESS WATER -- a Pulsar plugin for Space Engineers. By ToothlessOneX (Hopeless Engineering).
//
// Voxel-field water. SE1's engine has two voxel channels (content, material) and draws its voxel
// meshes opaque: the Transparent pass declares USE_VOXEL_DATA unsupported (Content\Shaders\
// CacheGenerator.xml). So the water is not stored in the planet. It is a field this plugin computes
// FROM the planet -- every open voxel below a level, connected to a basin -- meshed by the plugin and
// handed to the renderer as runtime models drawn with a GLASS material: transparent, fresnel
// reflection, sun highlight, shadows (Content\Shaders\Geometry\Materials\Glass\Pixel.hlsl).
//
// 0.1.0: the route, the 3-D field, the mesher, lakes remembered per world.
// 0.2.0: LAKES AT THE PLANET'S SCALE. 0.1.0's 64 m scan could never contain a real lake (EarthLike's are
//        ~2 km across), so on open ground /water fill now solves on the planet's own surface, and the
//        planet's own lake areas (EarthLike "Lake areas" = its ice lakes) are found and filled
//        automatically near the player. The 3-D field stays for pockets underground.
// 0.2.1: THE RENDERER CRASH FIXED. Runtime meshes lack MyLodMeshInfo.SectionNames, which the renderer's
//        proxy builder walks unchecked; the bridge now sets it, refuses entities for any mesh not made safe,
//        and catches a proxy fault on our own actors. See RenderBridge.cs.
// 0.2.2: A MARKED LAKE IS FILLED TO ITS AREA, NOT ITS BOWL. The owner's ice lake is a flat plateau at the
//        bottom of a bowl that spills 130 m higher; 0.2.1 filled the bowl. Now the level is the highest one
//        whose flood stays inside the planet's lake area (0.5 % tolerance): R+1126.3 there, 10 m over the ice.
//        /water fill on a lake area fills that lake; on flat ground it searches further instead of giving up.
// 0.2.3: THE FILL POINT IS WHERE YOU STAND. The owner's plan: fill the depression a lake sits in to a few
//        feet under the fill point and keep the ice on the bottom to swim down to. /water fill now fills
//        from the lowest point (the lowest ice, on a lake area) to 0.9 m under your feet, never above the
//        way out. Ice lakes nobody filled stay at the ice's banks (the overflow of his lake's highland basin
//        climbs from R+1247 to R+1789 as the search widens: there is no one overflow), and a fill replaces
//        the ice lake in its basin. The shore check no longer calls a dip one cell past the shore a way out.
// 0.2.4: A RELOADED WORLD READS ITS OWN PLANET. 0.2.3's second world in one run kept the first world's
//        planet surface (same EntityId, dead material map): every ice-lake scan and /water fill threw.
// 0.2.5: SEEN FROM ABOVE. The transparent pass culls back faces regardless of NoBackFaceCulling; the
//        sheet showed from below only. Every quad is now drawn with both windings.
// 0.3.0: A MOVING SURFACE, DRAWN BY OUR OWN SHADER. The lakes are drawn by a water shader written for
//        this plugin and compiled by the engine's own material-shader path (ShaderBridge): eight waves
//        moving with deep-water dispersion (the three longest move the mesh), the scene behind the water
//        dimmed by the depth of water it crosses (Beer-Lambert, per colour), the sky's reflection and the
//        sun by Fresnel, a clear shore, and from below the sky only inside the critical angle. If the
//        shader cannot be compiled or bound, the lakes keep the 0.2.x glass look.
// 0.3.1: A LAKE KEEPS ITS WIND between sessions (a smooth wind field, not a hash of the lake's centre).
// 0.3.2: THE WATER PROVES ITSELF ON SCREEN. 0.3.0 passed every check and showed nothing: the checks were
//        about plumbing. SelfTest reads pixels back from the game's own screenshots and falls back to a
//        translucent surface, or to glass, whatever is actually seen.
// 0.4.0: THE WATER IS A BODY. The owner, 2026-10-15: "A png of water is not water" -- water is something
//        the game knows you are in. WaterBody answers "in water, how deep, where is the surface" for every
//        lake, from exactly what is drawn; Swim hands it to the game's own character step: buoyancy, drag,
//        swimming where you look, Space up / C down, treading water at the surface, sinking under a load,
//        no air for an open helmet with the eyes under, and the jetpack no longer switches itself on in the
//        water. Every step is measured against what was commanded. The water shader (ShaderBridge) and its
//        screenshot self-test (SelfTest) are parked -- compiled, not switched on: 0.3.x showed nothing --
//        and the lakes are drawn with the glass look seen in game in 0.2.4, now from both sides.
// 0.5.0: THE SURFACE ACTS LIKE WATER. The owner, 2026-10-15: "I will accept nothing less than a moving
//        surface." Sheet lakes are drawn fresh every frame (MovingSurface): a projected grid over the
//        screen, raised by waves the wind makes over each lake's fetch (WaveSpectrum: JONSWAP), and by
//        ripples, splashes and a wake from your body (Ripples), each triangle shaded as water from where
//        you look -- Fresnel, the sky, sun glitter, the lake's own colour, the bed fading with depth
//        (WaterLook) -- and under the water the fog is the water's. You float in the same surface you
//        see, riding its waves, and a body floating high now sculls against its bobbing.
// 0.6.0: THE WATER'S PIXELS. The game's own billboard shader (Transparent\Billboards.hlsl, read from the
//        player's disk) is compiled with the water added (BillboardShader, shaders/BillboardWater.hlsli):
//        per pixel, a smooth normal from the mesh's slopes, six fine waves riding on it, exact Fresnel,
//        the engine's environment reflection at full strength, the sun's glitter under the game's sun and
//        shadows, the water's colour lit like any surface, the bed fading with depth. If any billboard
//        shader fails with the water in it, the game's own is used and the water keeps its 0.5.0 look.
// 0.6.1: NO TRIANGLE EDGES. The owner: "the triangles are a bit of an eye sore". Each triangle carried one
//        water depth (so one transparency) and one roughness; both are now per pixel -- the water's
//        thickness from the scene's depth along the view, the roughness from the lake's spectrum at the
//        pixel's own cell size -- so nothing steps at a triangle's edge. The grid is finer (112 x 78, up to
//        18000 triangles), the waves are worked out only where a triangle can use them, the log splits the
//        cost into placing and handing over, and the underwater fog no longer flickers at the surface.
// 0.6.2: THE OWNER'S LOOK. "a little too transparent ... strengthen the colour tint ... reduce how clearly
//        you can see the seabed without making the water completely opaque, especially in shallow areas":
//        the thinnest water now covers 30 % of the bed, it closes over the bed 2.5 times as fast as clear
//        water, and its colour is 3 times as strong (BillboardWater.hlsli HW_FLOOR / HW_MURK / HW_TINT).
// 0.6.3: REVALE'S LOOK PASS (his playtest of 2026-10-16), merged from his shader, VolumeLook.cs and handoff.
//        His find, checked against the game's own Content/Shaders: since 0.6.1 the water's thickness read the
//        depth buffer backwards (linearize_depth is negative), so from above the water was never thicker than
//        its 30 % floor -- the "too transparent" of 0.6.2. Now: the thickness the right way round, his darker
//        body, floor 0.42, one shared ripple frame (no lattice), eight detail waves with a Gerstner fold,
//        anisotropic Cox-Munk glitter, the surf zone (merged with the bed's vertical depth and breaker lines
//        along depth contours), the underside lit by the fine waves, shafts and bubbles under the surface
//        (VolumeLook), rows that follow gravity (a rolled camera no longer stair-steps the horizon), and the
//        jetpack in the water (the dampeners no longer double-cancel the weight). Material requests queue.
// Not yet: floating grids, water sound, flowing water; rivers and riverbeds from the terrain on any
//        planet (the owner's direction, 2026-10-14).
using System;
using System.Diagnostics;
using HarmonyLib;
using Sandbox.Game.Entities;
using Sandbox.Game.World;
using Sandbox.ModAPI;
using VRage.Plugins;
using VRageMath;

namespace HopelessWater
{
    public class Plugin
    {
        // 0.7.0 (2026-10-21): Revale's 0.6.3-Revale.visual43 (its owner confirmed the moving-camera wave flicker fixed in game) as the
        // base, drawn through the shared Hopeless Worlds stack (Hydro's encoding and shader, his visual14-43 merged into it), so
        // Hopeless Hydro and Hopeless Water draw with one shader and the same bytes.
        // 0.8.0 (2026-10-21, stage 3): the manifest's sea and big lakes (GaianProphesy's, any planet), each in its own liquid,
        // with the sea ice its climate keeps; Hydro told where Water draws them (SheetLakes.Manifest.cs)
        // 0.9.0 (stage 3 step 3): Water draws its bodies from orbit down too (FarBodies, the shared far cells); Hydro leaves them
        // 0.10.0 (2026-10-22): Revale's visual44-73 (his JONSWAP FFT sea, the near grid, the GPU grid) merged three ways onto 0.9.0
        // (base: his visual43, which 0.7.0 took in); the GPU water draws every sea and lake of a planet's manifest (GpuWater.cs).
        // 0.10.3 (2026-11-03): 0.10.2's room work (leak bubbles, room windows, the room fog tags) and its climate pass, rebuilt from
        // the installed build (its source was lost), with the shader line that failed every variant in game fixed
        public const string Version = "0.15.4";   // 0.15.4: the river particles' draw took the surf's branch (null body): all particles turned off at load   // 0.15.3: over its GPU budget the water sheds the stream window, then the particles -- it never falls back to the game thread   // 0.15.2: the stream window 512^2 (25.6 m) and its substeps from the streams in it: at 1024^2 it cost 10+ ms of GPU and the GPU water turned itself off   // 0.15.1: the stream window's mesh at its real height (it was R0 too high: drawn 60 km up)   // 0.15.0: the streams in cm near the player on the GPU (GpuStream: 1024^2 x 5 cm, fed by Hydro's 1D streams, drawn by Hydro's program)  //   // 0.14.3: river window particles (GpuDiffuseRiver), bodies and splashes (GpuDiffuseFx), the falls' foot discs stand down, spindrift streaks   // 0.14.2: the diffuse particles drawn as the photos show them (no discs): foam a lace fixed to the planet that thins with age, spray torn streaks along the motion, bubbles soft clouds   // 0.14.1: the diffuse particles at the waterfalls (the plunge pool), against Hopeless Cosmos' SDF bricks (caves, overhangs, edits), the kinetic bar at the air-entrainment onset (0.8 m/s), the spray's air drag   // 0.14.0: SPRAY, FOAM AND AIR BUBBLES (GpuDiffuse, Ihmsen et al. 2012): spawned on the GPU where the near-shore water breaks (trapped air, crests, kinetic energy), classed by where they are, moved as spray / foam / bubbles, against the bed; drawn by their own shader; probes every 10 s   // 0.13.2: a fast grid's water force is the mean along its step path, and it is found in water anywhere along the step (a 2.5 m grid over a 3 m stream at 400 m/s: impulse error 108 % -> 1 %)   // 0.13.1: Hydro's program also drawn with no body of Water near; probes   // 0.13.0: draws Hydro with Hydro's own program; ring water (sea, lakes, rivers, ice)   // 0.12.0   // 0.12.0: the waterfall's own shader (Waterfall.hlsl: nappe, air, break-up, mist, foam), river mouth calm and plume   // 0.11.2: the river buffer at t52 (t45 is Biosphere's VAT: city people drew as floating heads)   // 0.11.1: a dry column of the near-shore window gives no weight (the sea was lifted onto the land as a film)   // 0.11.0: the near-shore water -- the non-hydrostatic model on the GPU in a window round the camera, drawn by the shared shader (GpuSurf)

        Harmony _harmony;
        bool _gpuTried;
        bool _leak;   // 0.10.3: the leak bubbles' patch is tried once
        bool _chatHooked;
        int _bridgeRetry, _worldsTries, _audioRetry;
        static object _session;
        static readonly Stopwatch _readyFor = new Stopwatch();
        static bool _restored;
        static bool _configLoaded;
        static bool _gameplayInit;
        /// <summary>Authored and ice lakes wait for streamed terrain. Saved planetary water is
        /// primed separately inside the engine's world-loading phase from immutable shape data.</summary>
        const int RestoreDelayMs = 10000;

        /// <summary>Called by Pulsar after construction, before Init, when HopelessWater.xml names assets
        /// (a Pulsar source build has no embedded resources; see PluginAssets).</summary>
        public void LoadAssets(System.Collections.Generic.IReadOnlyDictionary<string, string> assets) { PluginAssets.Set(assets); }

        /// <summary>0.10.3 (from 0.10.2): is a breach at this point under water (deeper than 0.3 m)? The water's up, for the bubbles.</summary>
        static bool LeakUnder(Vector3D at, out Vector3D up)
        {
            up = Vector3D.Up;
            var w = WaterBody.At(at);
            if (!w.Hit || w.Depth <= 0.3 || w.Up.LengthSquared() < 0.25) return false;
            up = Vector3D.Normalize(w.Up);
            return true;
        }

        public void Init(object gameInstance)
        {
            Log.Open();
            Log.Line("Hopeless Water v" + Version + " by ToothlessOneX (Hopeless Engineering)");
            Log.Line("assets: " + PluginAssets.Describe());
            // 0.7.0: the shared Hopeless Worlds code logs here and names its materials and written textures after this plugin
            HopelessWorlds.WLog.Sink = Log.Line; HopelessWorlds.WLog.FolderOf = () => Log.Folder; HopelessWorlds.WLog.Prefix = Brand.Prefix; HopelessWorlds.FrameProbe.Name = "Hopeless Water";
            // a Pulsar source build embeds nothing: the shared shader and textures then come from the "Worlds" asset folder
            HopelessWorlds.WLog.OpenAsset = r => PluginAssets.Open(r, PluginAssets.WorldsKey, HopelessWorlds.WLog.RelativePath(r) ?? r);
            Model.WaterModel.Publish();    // 2026-10-26: Water makes each planet's water manifest itself (GaianProphesy retired)
            SheetLakes.PublishBridge();   // stage 3: Hydro asks which bodies Water draws (HopelessWater.Draws/1, Near/1)
            bool server = HopelessWorlds.Net.Dedicated;
            if (server) Log.Line("2026-10-29 (Torch): a DEDICATED SERVER -- nothing drawn or played; the water's tiles, buoyancy, voxel ice, frozen-in grids and the players' messages run here");
            try
            {
                // v0.2.28 (D5/D6): inactive voxel ice-freezing and BergIce removed (zero custom voxel materials, zero startup texture stall)
                if (!server)
                {
                    try { InitLooks(); } catch (Exception ex) { Log.Line("init: the textures and sounds threw -- " + ex.Message); }   // (a throw here no longer stops the patches)
                }
                _harmony = new Harmony("hopeless.water");
                if (!server && !RenderBridge.TryInit(_harmony)) Log.Line("render bridge: waiting for the renderer (" + RenderBridge.Missing + ")");
                // The water shader is parked (see 0.4.0): the lakes are drawn with the glass look.
                Swim.TryInit(_harmony);
                // v0.2.28 (D5/D6): InitVoxelMaterials hook removed along with LakeIce/BergIce custom voxel materials
                if (!server) { RainSurface.TryInit(_harmony); InitUnderwaterAudio(_harmony); InitHud(_harmony); }
                GridBuoyancy.OnNearNonGridEntity = EntityWaterPhysics.TrackNearEntity;
                // 0.7.0: the moving surface's pixels are the shared Hopeless Worlds shader, installed from the first Update, when every
                // plugin has loaded: whichever of Hydro and Water patches first, the other draws through it (Pixels' handshake).
                var beforeStart = HarmonyLib.AccessTools.Method(typeof(MySession), "BeforeStartComponents");
                if (beforeStart != null)
                    _harmony.Patch(beforeStart, null, new HarmonyLib.HarmonyMethod(typeof(Plugin), "BeforeStartPostfix"));
                else Log.Line("planet water: engine loading hook unavailable; normal ready-time restoration remains");
                MySession.OnUnloading += OnUnloading;
            }
            catch (Exception ex) { Log.Line("init FAILED: " + ex); }
        }

        /// <summary>The textures and sounds a player's plugin needs (not a server's: Init skips this). Its own method, not inlined, so a
        /// server never compiles the calls into the audio and visual classes.</summary>
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static void InitLooks()
        {
            WaterMaterials.WriteTextures(Log.Folder);
            // v0.2.28 (D5/D6): LakeIce & BergIce background texture generators removed
            Revale.WaterVisuals.VisualSupport.WriteFoam(Log.Folder);
            HopelessWorlds.Look.WriteFoam(Log.Folder); HopelessWorlds.Look.WriteMethane(Log.Folder); HopelessWorlds.Look.WriteDetail(Log.Folder);   // the shared look's textures
            Revale.WaterAudio.WaterAudio.Prepare();
        }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static void InitUnderwaterAudio(Harmony h) { HopelessWorlds.UnderwaterAudioFilter.TryInit(h); }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static void AudioTick() { Revale.WaterAudio.WaterAudio.Tick(); }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static void AudioStop() { Revale.WaterAudio.WaterAudio.Stop(); }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static void AudioDispose(string id) { Revale.WaterAudio.WaterAudio.Stop(); HopelessWorlds.UnderwaterAudioFilter.Dispose(id); }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static void InitHud(Harmony h) { TidewrightHudAndBuilders.TryInit(h); }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static void TickGroan(double nowSec) { TidewrightHudAndBuilders.TickHullGroan(nowSec); }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static void OpenConfigMenu() { TidewrightConfigScreen.Open(); }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static void EndHudSession() { TidewrightHudAndBuilders.SessionEnding(); }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static void DisposeHud() { TidewrightHudAndBuilders.Dispose(); }

        static void BeforeStartPostfix(MySession __instance)
        {
            try
            {
                if(__instance==null || string.IsNullOrEmpty(__instance.CurrentPath))return;
                if(!HopelessWorlds.Net.SimAllowed)return; // Viktor #531 Low #3: never prime ocean on unconfirmed MP clients
                _session=__instance;_restored=false;_configLoaded=false;_readyFor.Reset();
                OceanConfig.Load();
                SheetLakes.Auto=OceanConfig.AutoIce;
                _configLoaded=true;
                var character=__instance.LocalCharacter;
                if(character!=null)SheetLakes.PrimeSavedOcean(character.PositionComp.GetPosition());
                else Log.Line("planet water: no local character during loading; first ready frame will prime the level");
            }
            catch(Exception ex)
            {
                _configLoaded=false;
                Log.Line("planet water: loading-screen priming unavailable -- " + ex);
            }
        }

        public void Update()
        {
            long t0 = HopelessWorlds.FrameProbe.Now(); long a0 = HopelessWorlds.FrameProbe.Alloc();
            try { UpdateInner(); } finally { HopelessWorlds.FrameProbe.Add("plugin update", t0, a0); }
        }
        void UpdateInner()
        {
            try
            {
                bool server = HopelessWorlds.Net.Dedicated;
                if (server) { ServerUpdate(); return; }
                PlayerUpdate();
            }
            catch (Exception ex) { Log.Line("update threw: " + ex); }
        }
        // 2026-10-29 (Torch): the player's update in its own method, never compiled on a dedicated server -- it names the GPU water,
        // the render bridge and audio, whose classes hold SharpDX fields (a server without SharpDX would fail to load them).
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        void PlayerUpdate()
        {
            try
            {
                if (!RenderBridge.Patched && ++_bridgeRetry % 120 == 0)
                {
                    try { RenderBridge.TryInit(_harmony); } catch (Exception ex) { Log.Line("render bridge init threw: " + ex); _bridgeRetry = int.MinValue; }
                }
                if (!HopelessWorlds.UnderwaterAudioFilter.Patched && _audioRetry < 3600 && (++_audioRetry % 120) == 0)
                {
                    try { InitUnderwaterAudio(_harmony); } catch (Exception ex) { Log.Line("underwater audio retry threw: " + ex); }
                }
                // 0.7.0: the shared render hook (the shared materials, the shader's recompile) and the shared water pixels
                if ((!HopelessWorlds.RenderHook.Patched || HopelessWorlds.Pixels.Owner == null) && _worldsTries < 600 && (_worldsTries++ % 60) == 0)
                {
                    try
                    {
                        HopelessWorlds.RenderHook.TryInit(_harmony);
                        if (HopelessWorlds.RenderHook.Patched) HopelessWorlds.Pixels.TryInit(_harmony);
                        if (!_leak) { _leak = true; HopelessWorlds.LeakBubbles.Listen(LeakUnder); HopelessWorlds.LeakBubbles.TryInit(_harmony); }   // 0.10.3
                        if (_worldsTries >= 600 && (!HopelessWorlds.RenderHook.Patched || HopelessWorlds.Pixels.Owner == null)) Log.Line("render hook / water pixels gave up: " + HopelessWorlds.RenderHook.Missing + "; " + HopelessWorlds.Pixels.Status());
                    }
                    catch (Exception ex) { Log.Line("shared render hook threw: " + ex); _worldsTries = 600; }
                }
                // 0.10.0: the GPU water (GpuWater.cs) -- after the shared water pixels, whose shadow binding decides its shader
                if (!_gpuTried && HopelessWorlds.RenderHook.Patched && HopelessWorlds.Pixels.Owner != null) { _gpuTried = true; try { GpuWater.TryInit(_harmony); } catch (Exception ex) { Log.Line("gpu water init threw: " + ex); } }
                if (!_chatHooked && MyAPIGateway.Utilities != null)
                {
                    MyAPIGateway.Utilities.MessageEntered += OnMessage;
                    _chatHooked = true;
                }

                var s = MySession.Static;
                if(s==null)HopelessWorlds.ShaderProgress.Tick();   // 0.7.0: shared (only the compiler patch's owner shows it)
                if (!ReferenceEquals(s, _session)) { _session = s; _restored = false; _configLoaded = false; _gameplayInit = false; _readyFor.Reset(); }
                if (s != null && s.Ready && !_gameplayInit)
                {
                    _gameplayInit = true;
                    HopelessWorlds.TidewrightConfig.DetectCompanionMod();
                    WaterRulesConfig.AdoptWorkshopConfigs();
                    EntityWaterPhysics.InitRespawnHook();
                }
                // The ocean uses the planet's immutable source terrain rather than streamed
                // voxels. Restore its saved level as soon as the session is ready; only
                // authored/ice lake rebuilding still needs the terrain-streaming grace period.
                // Viktor #531 Low #3: On multiplayer clients, wait for server confirmation (Net.SimAllowed)
                // before adopting workshop/EarthLike ocean radii, restoring lakes, or ticking SheetLakes,
                // so servers without Tidewright never show a local Tidewright ocean.
                bool simAllowed = HopelessWorlds.Net.SimAllowed;
                bool configReady = simAllowed && (!HopelessWorlds.Net.Client || OceanConfig.FromServer);
                if (configReady && s != null && s.Ready && RenderBridge.Ready && !_configLoaded)
                {
                    OceanConfig.Load();
                    OceanConfig.AdoptWorkshopRadii();
                    SheetLakes.Auto = OceanConfig.AutoIce;
                    _configLoaded = true;
                    Log.Line("world ready: saved planetary water level available before lake restoration");
                }
                if (configReady && s != null && s.Ready && !_restored)
                {
                    if (!_readyFor.IsRunning) _readyFor.Start();
                    if (_readyFor.ElapsedMilliseconds >= RestoreDelayMs && RenderBridge.Ready)
                    {
                        _restored = true;
                        var specs = Lakes.LoadSpecs();
                        Log.Line("world ready: rebuilding " + specs.Count + " remembered lake(s) from the terrain");
                        Restore(specs);
                    }
                }
                if (RenderBridge.TakeDown)
                {
                    RenderBridge.TakeDown = false;
                    Probe.Stop(); Lakes.RemoveAll(false); SheetLakes.Clear("the render bridge stopped");
                    Say("water drawing STOPPED for this run to protect the game -- the log says why: " + Log.Path_);
                }
                long aq = HopelessWorlds.FrameProbe.Alloc(), tq = HopelessWorlds.FrameProbe.Now();
                Lakes.Tick(); HopelessWorlds.FrameProbe.Add("lakes", tq, aq);
                aq = HopelessWorlds.FrameProbe.Alloc(); tq = HopelessWorlds.FrameProbe.Now();
                Vector3D here;
                SheetLakes.Tick(simAllowed && s != null && s.Ready && _configLoaded && CallerPos(out here) ? (Vector3D?)here : null);
                HopelessWorlds.FrameProbe.Add("sheet lakes", tq, aq);
                aq = HopelessWorlds.FrameProbe.Alloc(); tq = HopelessWorlds.FrameProbe.Now();
                WaterBody.Refresh();
                HopelessWorlds.FrameProbe.Add("water body refresh", tq, aq);
                aq = HopelessWorlds.FrameProbe.Alloc(); tq = HopelessWorlds.FrameProbe.Now();
                // Viktor #531: Gate client-only gameplay until server confirmed (SP/host always confirmed)
                if (simAllowed)
                {
                    AeroWater.Tick();
                    GridBuoyancy.Tick();                                 // 2026-10-24 grids float and feel the water's drag
                    HopelessWorlds.FrameProbe.Add("grid buoyancy", tq, aq);
                    aq = HopelessWorlds.FrameProbe.Alloc(); tq = HopelessWorlds.FrameProbe.Now();
                    WaterBlockGameplay.Tick(s);
                    EntityWaterPhysics.Tick(s);
                    if (s != null && s.Ready) TickGroan(s.ElapsedPlayTime.TotalSeconds);
                    HopelessWorlds.FrameProbe.Add("water gameplay", tq, aq);
                }
                WaterNet.Tick(s);                                    // 2026-10-29: the server's messages (clock, holes, breaks)
                if (simAllowed)
                {
                    long tb = HopelessWorlds.FrameProbe.Now(); BergSpawner.Update(); HopelessWorlds.FrameProbe.Add("icebergs", tb);   // 2026-11-07: Cosmos's icebergs
                    AudioTick();
                }
                Probe.Tick(); HopelessWorlds.FrameProbe.Add("audio+probe", tq);
            }
            catch (Exception ex) { Log.Line("update threw: " + ex); }
        }

        /// <summary>2026-10-29 (Torch): a dedicated server's update -- no renderer, audio or camera: the saved config and lakes, the
        /// bodies' tiles round every player, the water's state, buoyancy, and the messages to the players. The voxel ice and the
        /// frozen-in grids run in MovingSurface (the session component the Torch adapter registers).</summary>
        void ServerUpdate()
        {
            if (!_chatHooked && MyAPIGateway.Utilities != null) { MyAPIGateway.Utilities.MessageEntered += OnMessage; _chatHooked = true; }
            var s = MySession.Static;
            if (!ReferenceEquals(s, _session)) { _session = s; _restored = false; _configLoaded = false; _gameplayInit = false; _readyFor.Reset(); }
            if (s != null && s.Ready && !_gameplayInit)
            {
                _gameplayInit = true;
                HopelessWorlds.TidewrightConfig.DetectCompanionMod();
                WaterRulesConfig.AdoptWorkshopConfigs();
                EntityWaterPhysics.InitRespawnHook();
            }
            if (s != null && s.Ready && !_configLoaded)
            {
                OceanConfig.Load();
                OceanConfig.AdoptWorkshopRadii();
                SheetLakes.Auto = OceanConfig.AutoIce;
                _configLoaded = true;
                Log.Line("world ready (server): saved planetary water level loaded");
            }
            if (s != null && s.Ready && !_restored)
            {
                if (!_readyFor.IsRunning) _readyFor.Start();
                if (_readyFor.ElapsedMilliseconds >= RestoreDelayMs)
                {   // 2026-10-31 (Revale's gap list, must-ship 4): the remembered lakes are built on the server too (their water: buoyancy,
                    // swimming; nothing drawn), and their list goes to the players (WaterNet LAKES)
                    _restored = true; var specs = Lakes.LoadSpecs(); Restore(specs); Lakes.SpecVersion++;
                    Log.Line("world ready (server): " + specs.Count + " remembered lake(s) being built on the server and sent to the players");
                }
            }
            Lakes.Tick();
            HopelessWorlds.Net.Positions(SheetLakes.Players);
            SheetLakes.Tick(s != null && s.Ready && _configLoaded && SheetLakes.Players.Count > 0 ? (Vector3D?)SheetLakes.Players[0] : null);
            WaterBody.Refresh();
            AeroWater.Tick();
            GridBuoyancy.Tick();
            WaterBlockGameplay.Tick(s);
            EntityWaterPhysics.Tick(s);
            WaterNet.Tick(s);
            BergSpawner.Update();
            if (s != null && ++_serverTicks % 3600 == 0) Log.Line("server status: " + SheetLakes.Players.Count + " player(s); " + Lakes.Count + " pocket lake(s), " + System.Linq.Enumerable.Count(SheetLakes.All) + " surface lake(s); " + SheetLakes.ManifestStatus() + "; buoyancy " + GridBuoyancy.Afloat + " grid(s) afloat; " + VoxelIce.Note + "; " + HopelessWorlds.Net.Describe() + "; " + WaterNet.Describe());
        }
        int _serverTicks;

        static void OnUnloading()
        {
            _gameplayInit = false;
            HopelessWorlds.Net.EndSession(); HopelessWorlds.WaterModSuppressor.SessionEnding();
            try
            {
                if (!HopelessWorlds.Net.Dedicated) { AudioStop(); EndHudSession(); }
                Probe.Stop(); Lakes.SessionEnding(); SheetLakes.SessionEnding();
                GridBuoyancy.SessionEnding(); WaterBlockGameplay.SessionEnding(); EntityWaterPhysics.SessionEnding(); AeroWater.SessionEnding();
                HopelessWorlds.TidewrightConfig.RestoreLocalGameplay();
                SeaIceSolid.Clear(); VoxelIce.Clear(); BergSpawner.Forget(); PlanetWater.Forget(); FarBodies.Forget();
                WaterBody.Clear(); Swim.SessionEnding(); FftSeaDrive.EndSession(); BedReadDrive.Stop();
                GpuSurfDrive.Reset(); GpuWakeDepth.Reset(); GpuWater.SessionEnding();
                Log.Line("session unloading: water taken off screen");
            }
            catch (Exception ex) { Log.Line("unload threw: " + ex); }
        }

        public void Dispose()
        {
            if (!HopelessWorlds.Net.Dedicated) { AudioDispose("hopeless.water"); DisposeHud(); }
            try { SheetLakes.SessionEnding(); } catch (Exception ex) { Log.Line("manifest tile shutdown: " + ex); }
            try { GridBuoyancy.OnNearNonGridEntity = null; GridBuoyancy.SessionEnding(); WaterBlockGameplay.Dispose(); EntityWaterPhysics.Dispose(); } catch { }
            try { FftSeaDrive.EndSession(); BedReadDrive.Stop(); GpuSurfDrive.Reset(); GpuWakeDepth.Reset(); GpuWater.SessionEnding(); } catch { }
            try { MySession.OnUnloading -= OnUnloading; HopelessWorlds.Net.EndSession(); } catch { }
            try { if (_chatHooked && MyAPIGateway.Utilities != null) MyAPIGateway.Utilities.MessageEntered -= OnMessage; } catch { }
            try { if (_harmony != null) _harmony.UnpatchAll("hopeless.water"); } catch { }
            Log.Close();
        }

        // ------------------------------------------------------------------ chat

        // 2026-10-31: a command run for a player on the server: its replies are collected for him, not shown on the server
        static System.Collections.Generic.List<string> _replies;
        static Vector3D? _posFor;

        internal static void Say(string s)
        {
            var r = _replies; if (r != null) { r.Add(s); return; }
            try { MyAPIGateway.Utilities.ShowMessage(Brand.ChatName, s); } catch { }
        }

        // 2026-10-31 (Revale's Torch gap list, must-ship 5): the commands that change the world. In a multiplayer game a player's plugin
        // sends these to the server (WaterNet REQUEST), which checks he is an admin, runs them and sends every player the new lakes and
        // ocean settings. Everything else (status, here, probes, looks, gpu, wakes, manifest, rebuild, frozen) stays on his own plugin.
        internal static readonly string[] WorldVerbs = { "fill", "undo", "clear", "ocean" };
        internal static readonly string[] WorldVerbsWithArg = { "lakes" };
        internal static bool Changes(string[] a) { return HopelessWorlds.NetRelay.Changes(a, WorldVerbs, WorldVerbsWithArg); }

        void OnMessage(string text, ref bool sendToOthers)
        {
            var a = HopelessWorlds.NetRelay.Verbs(text, Brand.Command);
            if (a == null) return;
            sendToOthers = false;
            string t = text.Trim();
            if (HopelessWorlds.Net.Client && Changes(a))
            {
                var q = new HopelessWorlds.NetRequest { Text = t };
                Vector3D p; if (CallerPos(out p)) q.Pos = p;
                WaterNet.SendRequest(q);
                Log.Line("command sent to the server: " + t);
                Say("sent to the server (it runs world changes for admins): " + t);
                return;
            }
            Run(t);
        }

        /// <summary>WaterModAPI RunCommand entry point: enforces MP client->server relay & caller position.</summary>
        internal static void RunApiCommand(string t)
        {
            var a = HopelessWorlds.NetRelay.Verbs(t, Brand.Command);
            if (a == null) return;
            if (HopelessWorlds.Net.Client && Changes(a))
            {
                var q = new HopelessWorlds.NetRequest { Text = t, Pos = new Vector3D(double.NaN, 0, 0) };
                Vector3D p; if (CallerPos(out p)) q.Pos = p;
                WaterNet.SendRequest(q);
                return;
            }
            Run(t);
        }

        /// <summary>The server: run a player's command where he stands; returns its replies.</summary>
        internal static System.Collections.Generic.List<string> RunFor(HopelessWorlds.NetRequest q)
        {
            var r = new System.Collections.Generic.List<string>();
            _replies = r; _posFor = double.IsNaN(q.Pos.X) ? (Vector3D?)null : q.Pos;
            try { Run(q.Text); }
            finally { _replies = null; _posFor = null; }
            if (r.Count == 0) r.Add("done");
            return r;
        }

        /// <summary>A player's plugin: the server's lake list (WaterNet LAKES). Built at once if this world's lakes are already up.</summary>
        internal static void ServerLakes(System.Collections.Generic.List<LakeSpec> specs)
        {
            string was = Lakes.ServerSpecs == null ? null : string.Join("\n", Lakes.ServerSpecs.ConvertAll(x => x.ToLine()).ToArray());
            string now = string.Join("\n", specs.ConvertAll(x => x.ToLine()).ToArray());
            Lakes.ServerSpecs = specs;
            if (was == now) return;
            if (_restored && RenderBridge.Ready) RebuildAll("the server's lakes changed (" + specs.Count + ")");
        }

        /// <summary>A player's plugin: the server's ocean settings (WaterNet CONFIG).</summary>
        internal static void ServerConfig(System.Collections.Generic.List<string> lines)
        {
            string was = string.Join("\n", OceanConfig.Format().ToArray());
            OceanConfig.Parse(lines); OceanConfig.FromServer = true; SheetLakes.Auto = OceanConfig.AutoIce;
            string now = string.Join("\n", OceanConfig.Format().ToArray());
            Log.Line("ocean settings from the server: " + OceanConfig.Ratios.Count + " planet ratio(s), auto ice " + OceanConfig.AutoIce);
            if (was != now) SheetLakes.Clear("the server's ocean settings changed");
        }

        static void Run(string text)
        {
            string t = text.Trim();
            var a = HopelessWorlds.NetRelay.Verbs(t, Brand.Command) ?? new string[0];
            string verb = a.Length > 0 ? a[0].ToLowerInvariant() : "";
            Log.Line("command: " + t);
            try
            {
                switch (verb)
                {
                    case "": Say(Status()); break;
                    case "help": Say(Help()+" | config | cob [on|off] | depth [on|off|alt <m>] | gameplay | underfx [on|off|godrays 0..3|caustics 0..3|snow 0..3|shimmer 0..2|status] | tank [on|off|status] | suppresswatermod [on|off|status] | audio 0..1 | immersion 0..2 | motes 0..3 | attenuation 0.2..2 | scatter 0..2 | sight 10..500|auto | ssr on|off | visualdebug off|foam|lights|probe|refraction|normals|detailonly|base|flat|depth|spec|through|foamonly|specflat|throughflat|spray"); break;
                    case "config":
                    case "settings":
                    case "menu":
                        if (HopelessWorlds.Net.Dedicated) { Say("config UI is client-only; edit RevaleTidewright_Config.xml on the server"); break; }
                        OpenConfigMenu();
                        break;
                    case "cob":
                        {
                            string arg = a.Length > 1 ? a[1].ToLowerInvariant() : "";
                            if (arg == "on") HopelessWorlds.TidewrightConfig.ShowCenterOfBuoyancy = true;
                            else if (arg == "off") HopelessWorlds.TidewrightConfig.ShowCenterOfBuoyancy = false;
                            else if (arg == "") HopelessWorlds.TidewrightConfig.ShowCenterOfBuoyancy = !HopelessWorlds.TidewrightConfig.ShowCenterOfBuoyancy;
                            else { Say("use /water cob [on|off]"); break; }
                            HopelessWorlds.TidewrightConfig.Save();
                            Say("3D Center of Buoyancy overlay " + (HopelessWorlds.TidewrightConfig.ShowCenterOfBuoyancy ? "ON (cyan = CoB, orange = CoM)" : "OFF"));
                            break;
                        }
                    case "depth":
                        {
                            string arg = a.Length > 1 ? a[1].ToLowerInvariant() : "";
                            if (arg == "on") HopelessWorlds.TidewrightConfig.ShowDepthHud = true;
                            else if (arg == "off") HopelessWorlds.TidewrightConfig.ShowDepthHud = false;
                            else if (arg == "alt" && a.Length == 3)
                            {
                                float alt;
                                if (!float.TryParse(a[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out alt) || float.IsNaN(alt) || float.IsInfinity(alt) || alt < 0f || alt > 5000f)
                                { Say("use /water depth alt <0..5000>"); break; }
                                HopelessWorlds.TidewrightConfig.DepthHudMinAltitude = alt;
                            }
                            else if (arg == "") HopelessWorlds.TidewrightConfig.ShowDepthHud = !HopelessWorlds.TidewrightConfig.ShowDepthHud;
                            else { Say("use /water depth [on|off|alt <0..5000>]"); break; }
                            HopelessWorlds.TidewrightConfig.Save();
                            Say("Depth/Pressure/Breath HUD " + (HopelessWorlds.TidewrightConfig.ShowDepthHud ? "ON" : "OFF") + " (surface alt range " + HopelessWorlds.TidewrightConfig.DepthHudMinAltitude.ToString("0") + " m)");
                            break;
                        }
                    case "gameplay":
                        {
                            Say("WaterModAPI v22 (ch 50271); ballast " + (HopelessWorlds.TidewrightConfig.GasTankBallast ? "ON" : "OFF")
                                + "; blocks " + (HopelessWorlds.TidewrightConfig.DisableBlocksUnderwater ? "ON" : "OFF")
                                + ", weapons " + (HopelessWorlds.TidewrightConfig.DisableWeaponsUnderwater ? "ON" : "OFF")
                                + "; collector " + (HopelessWorlds.TidewrightConfig.EffectiveCollectorEnabled ? ("x" + HopelessWorlds.TidewrightConfig.CollectorIceRate.ToString("0.0")) : (HopelessWorlds.TidewrightConfig.CompanionModDetected ? "YIELDED to Revale_Tidewright" : "OFF"))
                                + "; crush " + (HopelessWorlds.TidewrightConfig.EffectiveGridCrushEnabled ? ("x" + HopelessWorlds.TidewrightConfig.CrushDamageMultiplier.ToString("0.0")) : (HopelessWorlds.TidewrightConfig.CompanionModDetected ? "YIELDED to Revale_Tidewright" : "OFF"))
                                + "; breath " + HopelessWorlds.TidewrightConfig.BreathHoldSeconds.ToString("0") + "s | "
                                + WaterBlockGameplay.Status() + " | " + EntityWaterPhysics.Status() + " | " + CharacterSurvival.Status());
                            break;
                        }
                    case "underfx":
                        {
                            string mode = a.Length > 1 ? a[1].ToLowerInvariant() : "status";
                            bool changedFx = false;
                            if (mode == "on" && a.Length == 2) { UnderwaterEnvironmentPass.Enabled = true; HopelessWorlds.TidewrightConfig.UnderfxEnabled = true; changedFx = true; }
                            else if (mode == "off" && a.Length == 2) { UnderwaterEnvironmentPass.Enabled = false; HopelessWorlds.TidewrightConfig.UnderfxEnabled = false; changedFx = true; }
                            else if ((mode == "v4" || mode == "v5" || mode == "toggle") && a.Length == 2)
                            { Say("underwater V5 is now the sole mode (V4 retired)"); break; }
                            else if (mode == "status" && a.Length <= 2) { }
                            else if (a.Length == 3 && (mode == "godrays" || mode == "caustics" || mode == "snow" || mode == "shimmer"))
                            {
                                float value;
                                float hi = mode == "shimmer" ? 2f : 3f;
                                if (!float.TryParse(a[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value)
                                    || float.IsNaN(value) || float.IsInfinity(value) || value < 0f || value > hi)
                                { Say("use /water underfx " + mode + " <0.." + hi.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + ">"); break; }
                                if (mode == "godrays") { UnderwaterEnvironmentPass.GodraysScale = value; HopelessWorlds.TidewrightConfig.UnderfxGodrays = value; }
                                else if (mode == "caustics") { UnderwaterEnvironmentPass.CausticsScale = value; HopelessWorlds.TidewrightConfig.UnderfxCaustics = value; }
                                else if (mode == "snow") { UnderwaterEnvironmentPass.SnowScale = value; HopelessWorlds.TidewrightConfig.UnderfxSnow = value; }
                                else { UnderwaterEnvironmentPass.ShimmerScale = value; HopelessWorlds.TidewrightConfig.UnderfxShimmer = value; }
                                changedFx = true;
                            }
                            else { Say("use /water underfx [on|off|godrays <0..3>|caustics <0..3>|snow <0..3>|shimmer <0..2>|status]"); break; }
                            if (changedFx) HopelessWorlds.TidewrightConfig.Save();
                            Say(UnderwaterEnvironmentPass.Status());
                            break;
                        }
                    case "suppresswatermod":
                        {
                            string arg = a.Length > 1 ? a[1].ToLowerInvariant() : "status";
                            if (arg == "on") { HopelessWorlds.WaterModSuppressor.SuppressWaterModScripts = true; HopelessWorlds.WaterModSuppressor.Save(); }
                            else if (arg == "off") { HopelessWorlds.WaterModSuppressor.SuppressWaterModScripts = false; HopelessWorlds.WaterModSuppressor.Save(); }
                            else if (arg != "status") { Say("use /water suppresswatermod [on|off|status]"); break; }
                            Say("Water Mod script suppressor " + (HopelessWorlds.WaterModSuppressor.SuppressWaterModScripts ? "ON" : "OFF")
                                + " (workshop 2200451495 C# only; Data/WaterConfig.xml kept). Reload the world for this to take effect.");
                            break;
                        }
                    case "own":
                        {
                            // 2026-10-26 stage B part 2: Hydro's shallows (its blocks by depth): Water discards its water and its swimmer steps aside there
                            string arg = a.Length > 1 ? a[1].ToLowerInvariant() : "";
                            if (arg == "off") HydroLink.OwnOff = true; else if (arg == "on") HydroLink.OwnOff = false;
                            Say(HydroLink.OwnDescribe() + "; uploaded " + GpuWater.OwnUploads + " times");
                            break;
                        }
                    case "surf":
                        {
                            // 2026-11-08 the near-shore water (GpuSurf / GpuSurfDrive): the non-hydrostatic model in a window round the camera
                            string arg = a.Length > 1 ? a[1].ToLowerInvariant() : "";
                            if (arg == "off") { GpuSurfDrive.OceanSolverEnabled = false; GpuSurfDrive.Reset(); }
                            else if (arg == "on") { GpuSurfDrive.Off = false; GpuSurfDrive.OceanSolverEnabled = true; }
                            else if (arg != "" && arg != "status") { Say("use /water surf [on|off|status]"); break; }
                            Say("near-shore water: " + GpuSurfDrive.Describe());
                            break;
                        }
                    case "diffuse":
                        {
                            // 2026-11-10 spray, foam and air bubbles (GpuDiffuse, Ihmsen et al. 2012) on the near-shore water. Turning them off stops only
                            // these particles: the water, its breaking foam in the water's own shader and the falls' own mist are not touched.
                            string arg = a.Length > 1 ? a[1].ToLowerInvariant() : "";
                            if (arg == "off") GpuDiffuse.On = false; else if (arg == "on") GpuDiffuse.On = true;
                            else if (arg == "debug") GpuWater.DiffuseDebug = GpuWater.DiffuseDebug > 0.5f ? 0 : 1;   // classes in colour: spray red, foam yellow, bubbles blue
                            Say(GpuDiffuseDrive.Describe());
                            break;
                        }
                    case "wakes":
                        {
                            // 2026-10-24 the interaction field: wakes, displacement, downwash, splashes, foam
                            string arg = a.Length > 1 ? a[1].ToLowerInvariant() : "";
                            if (arg == "off") GpuWater.WakesOff = true; else if (arg == "on") GpuWater.WakesOff = false;
                            Say("wakes " + (GpuWater.WakesOff ? "off" : "on") + " (Hydro's water: " + GpuWater.HydroPlaneNote + "; GPU water: " + (GpuWater.Fault ?? (GpuWater.Off ? "off" : "on")) + "): " + (GpuWake.Ready ? GpuWake.Steps + " steps" : "not running (" + (GpuWake.Fault ?? "no sea tile yet") + ")") + "; this frame " + GpuWakeSources.LastStamps + " stamps from " + GpuWakeSources.LastBodies + " bodies and " + GpuWakeSources.LastJets + " thruster jets; moving hulls " + GpuWakeSources.LastShips
                                + ", fastest " + GpuWakeSources.LastShipSpeed.ToString("0.00") + " m/s, head "
                                + GpuWakeSources.LastShipHead.ToString("0.000") + " m, wash target "
                                + GpuWakeSources.LastShipWash.ToString("0.00") + "; shots " + GpuWakeSources.LastShots + " (total " + GpuWakeSources.TotalShots
                                + ": " + GpuWakeSources.TotalBulletShots + " bullets, " + GpuWakeSources.TotalMissileShots + " missiles, " + GpuWakeSources.TotalBlastShots
                                + " blasts); splashes " + HopelessWorlds.Splashes.Entries + ", jets of water " + HopelessWorlds.Splashes.Jets + ", " + HopelessWorlds.Splashes.Count + " drops in the air; shore mask: " + GpuWakeDepth.Note + "; " + SeaBridge.Status());
                            break;
                        }
                    case "buoyancy":
                        {
                            string arg = a.Length > 1 ? a[1].ToLowerInvariant() : "";
                            if (arg == "off") GridBuoyancy.Off = true; else if (arg == "on") GridBuoyancy.Off = false;
                            Say(GridBuoyancy.Status());
                            break;
                        }
                    case "gpu":
                        {
                            // 0.10.0: the GPU water (owner, 2026-10-22: "apply it everywhere"); off puts the billboards back for this run
                            string arg = a.Length > 1 ? a[1].ToLowerInvariant() : "";
                            if (arg == "off") { GpuWater.Off = true; GpuWave4.RevokeOceanShore(); WaterSurfaceMap.Clear(); }
                            else if (arg == "on") { GpuWater.Off = false; GpuStream.Off = false; GpuDiffuse.On = true; }   // 2026-11-11 also what the budget shed
                            else if (arg != "") { Say("use /water gpu [on|off]"); break; }
                            Say(GpuWater.Status());
                            break;
                        }
                    case "visualdebug":
                        {
                            string mode = a.Length > 1 ? a[1].ToLowerInvariant() : "off";
                            int mask = mode == "foam" ? 1 : mode == "lights" ? 2 : mode == "probe" ? 4
                                     : mode == "refraction" ? 8 : mode == "normals" ? 16
                                     : mode == "flat" ? 30 : mode == "base" ? 31 : mode == "depth" ? 29
                                     : mode == "spec" ? 32 : mode == "through" ? 33 : mode == "foamonly" ? 34
                                     : mode == "specflat" ? 48 : mode == "throughflat" ? 49
                                     : mode == "detailonly" ? 64 : 0;
                            if (mode != "off" && mode != "foam" && mode != "lights" && mode != "probe"
                                && mode != "refraction" && mode != "normals" && mode != "base"
                                && mode != "flat" && mode != "depth" && mode != "spec"
                                && mode != "through" && mode != "foamonly" && mode != "specflat"
                                && mode != "throughflat" && mode != "detailonly" && mode != "spray")
                            { Say("use /water visualdebug off|foam|lights|probe|refraction|normals|detailonly|base|flat|depth|spec|through|foamonly|specflat|throughflat|spray"); break; }
                            HopelessWorlds.Look.DebugMask = mask;   // 0.7.0: encoding 2 carries it (Color.b)
                            Revale.WaterVisuals.VisualSupport.CrestSprayEnabled = mode == "spray";
                            Say(mode == "spray" ? "visual diagnosis: random crest spray enabled for comparison"
                                : mode == "off" ? "visual diagnosis off; random crest spray stays disabled"
                                : mode == "flat" ? "visual diagnosis: solid opaque water; /water visualdebug off restores it"
                                : mode == "base" ? "visual diagnosis: only water body and depth blend remain; /water visualdebug off restores it"
                                : mode == "depth" ? "visual diagnosis: grayscale receiver depth (black shallow, white 20 m or deeper); /water visualdebug off restores it"
                                : mode == "spec" ? "visual diagnosis: environment and direct-light reflections only; /water visualdebug off restores it"
                                : mode == "through" ? "visual diagnosis: transmitted scene and water body only; /water visualdebug off restores it"
                                : mode == "foamonly" ? "visual diagnosis: crest foam mask only; /water visualdebug off restores it"
                                : mode == "specflat" ? "visual diagnosis: reflections with a flat water normal; /water visualdebug off restores it"
                                : mode == "throughflat" ? "visual diagnosis: transmission with a flat water normal; /water visualdebug off restores it"
                                : mode == "detailonly" ? "visual diagnosis: fine normal detail only, with mesh normal and crest foam hidden; /water visualdebug off restores normal water"
                                : "visual diagnosis: " + mode + " hidden for this run; /water visualdebug off restores it");
                            break;
                        }
                    case "audio":
                    case "immersion":
                    case "motes":
                    case "attenuation":
                    case "scatter":
                        float strength;
                        string range=verb=="audio"?"0..1":verb=="motes"?"0..3":verb=="attenuation"?"0.2..2":"0..2";
                        if(a.Length!=2 || !float.TryParse(a[1],System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out strength) || float.IsNaN(strength) || float.IsInfinity(strength)) { Say(verb=="audio" ? "water audio volume "+Revale.WaterAudio.WaterAudio.Gain.ToString("0.00")+"; "+HopelessWorlds.UnderwaterAudioFilter.Status()+" (use /water audio "+range+")" : "use /water "+verb+" "+range); break; }
                        if(verb=="audio") { float g = Math.Max(0,Math.Min(1,strength)); Revale.WaterAudio.WaterAudio.Gain=g; HopelessWorlds.TidewrightConfig.AudioGain=g; HopelessWorlds.TidewrightConfig.Save(); }
                        else if(verb=="motes") Revale.WaterVisuals.VisualSupport.MoteGain=Math.Max(0,Math.Min(3,strength));
                        else if(verb=="attenuation") MovingSurface.DirectLoss=Math.Max(.2,Math.Min(2,strength));
                        else if(verb=="scatter") MovingSurface.ScatteredLight=Math.Max(0,Math.Min(2,strength));
                        else Revale.WaterVisuals.VisualSupport.Immersion=Math.Max(0,Math.Min(2,strength));
                        Say(verb+" strength changed for this run"); break;
                    case "ssr":
                        {
                            string arg = a.Length > 1 ? a[1].ToLowerInvariant() : "";
                            if (arg == "on") { GpuWave4.SsrEnabled = true; HopelessWorlds.TidewrightConfig.SsrEnabled = true; HopelessWorlds.TidewrightConfig.Save(); }
                            else if (arg == "off") { GpuWave4.SsrEnabled = false; HopelessWorlds.TidewrightConfig.SsrEnabled = false; HopelessWorlds.TidewrightConfig.Save(); }
                            else if (arg != "") { Say("use /water ssr [on|off]"); break; }
                            Say("water Hi-Z SSR " + (GpuWave4.SsrEnabled ? "ON (default)" : "OFF") + " — up to 60 m, falls back to octahedral sky / IBL on miss");
                            break;
                        }
                    case "quality":
                        {
                            string arg = a.Length == 2 ? a[1].ToLowerInvariant() : "";
                            if (arg == "high") { GpuWave4.HighQuality = true; HopelessWorlds.TidewrightConfig.HighQuality = true; HopelessWorlds.TidewrightConfig.Save(); }
                            else if (arg == "normal") { GpuWave4.HighQuality = false; HopelessWorlds.TidewrightConfig.HighQuality = false; HopelessWorlds.TidewrightConfig.Save(); }
                            else { Say("use /water quality high|normal"); break; }
                            Say("water quality " + arg + (GpuWave4.HighQuality ? " (20 underfx / 12 legacy godray steps)" : " (15 underfx / 8 legacy godray steps)"));
                            break;
                        }
                    case "shafts":   // Wave 4D: real volumetric godrays (was HW_UnderShafts)
                        {
                            float k;
                            if (a.Length == 2 && a[1] == "on") { HopelessWorlds.UnderParticles.ShaftsOn = true; Say("sun shafts ON"); }
                            else if (a.Length == 2 && a[1] == "off") { HopelessWorlds.UnderParticles.ShaftsOn = false; Say("sun shafts OFF for this run (only the shafts; particles, bubbles and fog stay)"); }
                            else if (a.Length == 2 && float.TryParse(a[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out k) && k >= 0.25f && k <= 3f)
                            { HopelessWorlds.UnderParticles.ShaftsOn = true; HopelessWorlds.UnderParticles.ShaftScale = k; Say("sun shafts x" + k.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + " for this run"); }
                            else { Say("use /water shafts on|off|0.25..3. Now: " + (HopelessWorlds.UnderParticles.ShaftsOn ? "on x" + HopelessWorlds.UnderParticles.ShaftScale.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) : "off")); break; }
                            Log.Line("/water shafts " + a[1]); break;
                        }
                    case "particles":   // 2026-10-31: the underwater particles (worlds/UnderParticles), live
                        {
                            float k;
                            if (a.Length == 2 && a[1] == "on") { HopelessWorlds.UnderParticles.Enabled = true; Say("underwater particles ON"); }
                            else if (a.Length == 2 && a[1] == "off") { HopelessWorlds.UnderParticles.Enabled = false; Say("underwater particles OFF for this run (motes, flecks, breath; the bubbles and shafts stay)"); }
                            else if (a.Length == 2 && float.TryParse(a[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out k) && k >= 0.25f && k <= 3f)
                            { HopelessWorlds.UnderParticles.Enabled = true; HopelessWorlds.UnderParticles.Scale = k; Say("underwater particles x" + k.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + " for this run"); }
                            else { Say("use /water particles on|off|0.25..3. Now: " + (HopelessWorlds.UnderParticles.Enabled ? "on x" + HopelessWorlds.UnderParticles.Scale.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) : "off")); break; }
                            Log.Line("/water particles " + a[1]); break;
                        }
                    case "sight":   // 2026-10-31: the underwater sight, live, for tuning (local only; WaterOptics.SightOverride)
                        {
                            double m;
                            if (a.Length == 2 && a[1] == "auto") { HopelessWorlds.WaterOptics.SightOverride = double.NaN; HopelessWorlds.WaterOptics.UseRecords = false; Say("underwater sight: the default " + HopelessWorlds.WaterOptics.GameSight + " m in every water type (/water sight records for the published sight)"); Log.Line("/water sight auto"); break; }
                            if (a.Length == 2 && a[1] == "records") { HopelessWorlds.WaterOptics.SightOverride = double.NaN; HopelessWorlds.WaterOptics.UseRecords = true; Say("underwater sight: the published records, by water type (floor " + HopelessWorlds.WaterOptics.GameMinVisibility + " m; /water sight auto for " + HopelessWorlds.WaterOptics.GameSight + " m)"); Log.Line("/water sight records"); break; }
                            if (a.Length != 2 || !double.TryParse(a[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out m) || !(m >= 10 && m <= 500))
                            { Say("use /water sight 10..500 (metres), /water sight auto or /water sight records. Now: " + (double.IsNaN(HopelessWorlds.WaterOptics.SightOverride) ? "auto" : HopelessWorlds.WaterOptics.SightOverride.ToString("0") + " m")); break; }
                            HopelessWorlds.WaterOptics.SightOverride = m;
                            Say("underwater sight " + m.ToString("0") + " m for this run (/water sight auto to go back)"); Log.Line("/water sight " + m.ToString("0") + " m"); break;
                        }
                    case "fogdebug":
                        {
                            int mode = a.Length > 1 && a[1] == "2" ? 2 : a.Length > 1 && a[1] == "0" ? 0 : (HopelessWorlds.FogShader.DebugMode == 0 ? 1 : 0);
                            HopelessWorlds.FogShader.DebugMode = mode;
                            Say("fog debug " + (mode == 1 ? "ON: under water, lit pixels are tinted -- green: above the water (fogged by the water part only), blue: under the water, red: the shader could not read the water; no tint: the patched fog is not running. "
                                : mode == 2 ? "BANDS: under water, four vertical bands, left to right: fog colour, multiplier, skybox amount, atmosphere amount; green = arrives as set, red = changed on the way. "
                                : "off. ") + HopelessWorlds.FogShader.Status());
                            break;
                        }
                    case "probe":
                        if (a.Length > 1 && a[1].Equals("off", StringComparison.OrdinalIgnoreCase)) { Probe.Stop(); Say("probe removed"); }
                        else Say(Probe.Start());
                        break;
                    case "fill": Fill(a); break;
                    case "here": Here(); break;
                    case "frozen": Say(IceFind.Go(a)); break;
                    case "bergs":   // 2026-11-07: Cosmos's icebergs: status | near [n] | go/goto [n] | on | off
                        {
                            string v = a.Length > 1 ? a[1] : ""; int k;
                            if (v == "near") Say(BergSpawner.Nearest(a.Length > 2 && int.TryParse(a[2], out k) ? k : 5));
                            else if (v == "go" || v == "goto") Say(BergSpawner.Go(a.Length > 2 && int.TryParse(a[2], out k) ? k : 1));
                            else if (v == "on" || v == "off") { BergSpawner.Enabled = v == "on"; Say("icebergs " + v); }
                            else Say(BergSpawner.Status());
                            break;
                        }
                    case "season": Say(SeasonDemo.Command(a, SheetLakes.All)); break;   // 2026-11-02 the season demo: a whole year of ice on the nearest lake             // 2026-10-28: go to the n-th nearest frozen lake
                    case "undo": Say(SheetLakes.RemoveLastFill() || Lakes.RemoveLast() ? "last filled lake removed (and forgotten for this world)" : "no filled lakes"); break;
                    case "clear": { int n = Lakes.RemoveAll(true); OceanConfig.Ratios.Clear(); OceanConfig.Save(); SheetLakes.Clear("/water clear"); Say("removed " + n + " pocket lake(s), every surface lake and planetary water level; automatic ice lakes follow their current setting"); break; }
                    case "rebuild":
                        {
                            Lakes.RemoveAll(false); SheetLakes.Clear("/water rebuild");
                            var specs = Lakes.LoadSpecs();
                            Restore(specs);
                            Say("rebuilding " + specs.Count + " remembered lake(s); ice lakes nearby are found again");
                            break;
                        }
                    case "lakes":
                        if (a.Length > 1 && a[1].Equals("off", StringComparison.OrdinalIgnoreCase)) { SheetLakes.Auto = false; OceanConfig.AutoIce = false; OceanConfig.Save(); SheetLakes.Clear("/water lakes off"); Say("automatic ice lakes off for this world"); }
                        else if (a.Length > 1 && a[1].Equals("on", StringComparison.OrdinalIgnoreCase)) { SheetLakes.Auto = true; OceanConfig.AutoIce = true; OceanConfig.Save(); Say("automatic ice lakes on for this world"); }
                        else Lakes_();
                        break;
                    case "wind":
                        WindCommand(a);
                        break;
                    case "manifest":
                        Say(ManifestCommand(a));
                        break;
                    case "ocean": Ocean(a); break;
                }
            }
            catch (Exception ex) { Log.Line("command failed: " + ex); Say("that failed -- the log has the details: " + Log.Path_); }
        }

        /// <summary>Take every lake down and build it again.</summary>
        internal static void RebuildAll(string why)
        {
            Lakes.RemoveAll(false); SheetLakes.Clear(why);
            var specs = Lakes.LoadSpecs();
            Restore(specs);
            Log.Line("rebuilding every lake: " + why);
        }

        static string Help()
        {
            string c = Brand.Command;
            return c + " | " + c + " probe [off] | " + c + " fill [metres from your feet, default -0.9] | " + c + " ocean <Water Mod /wradius ratio|off> | " + c + " wind [calm|auto|<m/s>] | " + c + " lakes [on|off] | " + c + " manifest [on|off] | "
                 + c + " here | " + c + " frozen [n] (go to the n-th nearest frozen lake) | " + c + " undo | " + c + " clear | " + c + " rebuild | " + c + " gpu [on|off] | " + c + " wakes [on|off] (waves, wakes, foam, splashes and thruster downwash from players and grids) | " + c + " buoyancy [on|off] (grids float and feel the water's drag) | " + c + " own [on|off] (Hydro's shallows: Hydro draws and swims them) | " + c + " tank [on|off|status]";
        }

        static void Restore(System.Collections.Generic.List<LakeSpec> specs)
        {
            foreach (var sp in specs)
            {
                string err = sp.Mode == "surface" ? SheetLakes.RequestFill(sp, false) : Lakes.Request(sp, false);
                if (err != null) Log.Line("restore: " + sp.ToLine() + " -- " + err);
            }
        }

        static void Lakes_()
        {
            var surf = SheetLakes.Surface;
            Say("planet " + (surf != null ? surf.Name + ", lake areas in its generator: " + surf.LakeGroups : "not known yet") + "; automatic ice lakes " + (SheetLakes.Auto ? "on" : "off")
                + "; last scan: " + SheetLakes.LastDiscovery);
            foreach (var st in SheetLakes.All)
                Say(st.Kind + " " + st.Id + " (" + (st.Distance / 1000).ToString("0.0") + " km): " + st.State
                    + (st.State == "built" ? ", level R" + st.Lake.Level.ToString("+0.00;-0.00") + ", " + st.Lake.MaxDepth.ToString("0.0") + " m deep" : ""));
        }

        static void Ocean(string[] a)
        {
            Vector3D pos;
            if (!CallerPos(out pos)) { Say("no position"); return; }
            var planet = MyGamePruningStructure.GetClosestPlanet(pos);
            if (planet == null) { Say("no planet here"); return; }
            if (a.Length == 2 && a[1].Equals("off", StringComparison.OrdinalIgnoreCase))
            {
                double before;
                bool had = OceanConfig.Ratios.TryGetValue(planet.EntityId, out before);
                OceanConfig.Ratios.Remove(planet.EntityId);
                try { OceanConfig.Save(); }
                catch { if (had) OceanConfig.Ratios[planet.EntityId] = before; throw; }
                SheetLakes.Clear("planet water off");
                Say("planetary water level removed from " + planet.Generator.Id.SubtypeName); return;
            }
            double ratio;
            if (a.Length != 2 || !double.TryParse(a[1], System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out ratio) || !OceanConfig.Valid(ratio))
            { Say("use /water ocean <ratio 0.1..2.0> -- the same number as Water Mod /wradius; or /water ocean off"); return; }
            if (SheetLakes.ManifestSuppressesSavedOcean && SheetLakes.Surf != null && SheetLakes.Surf.PlanetId == planet.EntityId)
            {
                Say(planet.Generator.Id.SubtypeName + " uses a lake-only water manifest (no sea), so /water ocean <ratio> does not apply here. Use /water manifest off first for a global ocean, or /water fill for a single basin.");
                return;
            }
            double old;
            bool existed = OceanConfig.Ratios.TryGetValue(planet.EntityId, out old);
            OceanConfig.Ratios[planet.EntityId] = ratio;
            try { OceanConfig.Save(); }
            catch { if (existed) OceanConfig.Ratios[planet.EntityId] = old; else OceanConfig.Ratios.Remove(planet.EntityId); throw; }
            SheetLakes.Clear("planet water level changed");
            Say("planetary water on " + planet.Generator.Id.SubtypeName + " set to " + ratio.ToString("R", System.Globalization.CultureInfo.InvariantCulture)
                + " x minimum radius = " + (planet.MinimumRadius * ratio).ToString("0.0") + " m from the centre. Local lakes and ocean will generate as you move.");
        }

        internal static string Status()
        {
            return "RevaleTidewright v" + Brand.ProductVersion + ". " + RenderBridge.Status() + "; " + (MovingSurface.Active ? "lakes drawn as a moving surface (" + MovingSurface.LastNote + ")" : "lakes drawn as the still glass sheet" + (MovingSurface.Fault != null ? " (moving surface OFF: " + MovingSurface.Fault + ")" : MovingSurface.Running ? "" : " (moving surface not loaded)")) + ". "
                 + HopelessWorlds.Pixels.Status() + ". " + HopelessWorlds.FogShader.Status() + ". " + HopelessWorlds.SceneRefraction.Status() + ". sun flare: " + SunFlare.Note + ". " + Swim.Status() + ". " + GpuWater.Status() + ". " + UnderwaterEnvironmentPass.Status() + ". " + SheetLakes.ManifestStatus() + "; " + FarBodies.Describe() + ". " + SeaIceSolid.Describe() + ". " + VoxelIce.Note + ". " + BergSpawner.Note + ". berg ice: " + BergIce.Note + ". sea ice: " + SeaIce.LiveNote + ". Pocket lakes: " + Lakes.Count + (WaterMaterials.TextureError != null ? ". TEXTURES NOT WRITTEN, see log" : "")
                 + ". Log: " + Log.Path_;
        }
        internal static string ManifestCommand(string[] a)
        {
            string arg = a != null && a.Length > 1 && a[1] != null ? a[1].ToLowerInvariant() : "status";
            if (arg == "off" && a != null && a.Length == 2)
            {
                SheetLakes.ManifestOn = false;
                SheetLakes.Clear("/water manifest off");
                WaterSurfaceMap.Clear();
                WaterBody.Refresh();
                return "manifest water bodies OFF for this session (" + SheetLakes.ManifestStatus() + ")";
            }
            if (arg == "on" && a != null && a.Length == 2)
            {
                SheetLakes.ManifestOn = true;
                SheetLakes.Clear("/water manifest on");
                WaterSurfaceMap.Clear();
                WaterBody.Refresh();
                return "manifest water bodies ON for this session (" + SheetLakes.ManifestStatus() + ")";
            }
            if (arg == "status" && (a == null || a.Length <= 2))
                return SheetLakes.ManifestStatus();
            return "use /water manifest [on|off|status]";
        }

        static void WindCommand(string[] a)
        {
            string arg = a.Length > 1 ? a[1].ToLowerInvariant() : "";
            if (arg == "" || arg == "status")
            {
                string mode = double.IsNaN(HopelessWorlds.CalmWind.OverrideU10) ? "auto (natural still-lake calm/breeze cycle + SeaWind ocean)" : "override " + HopelessWorlds.CalmWind.OverrideU10.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " m/s";
                Say("wind mode: " + mode + ". Nearest lake U10 & Hs from last Wind() log (or /water probe). Usage: /water wind [calm|still|glass|auto|off|reset|<0.2..30>].");
                return;
            }
            if (arg == "calm" || arg == "still" || arg == "glass")
            {
                HopelessWorlds.CalmWind.SetOverride(HopelessWorlds.CalmWind.CalmPresetU10);
                Say("glassy calm mode (0.3 m/s) engaged for lakes and oceans -- perfect for reflection inspection.");
                Log.Line("/water wind calm");
                return;
            }
            if (arg == "auto" || arg == "off" || arg == "reset")
            {
                HopelessWorlds.CalmWind.ClearOverride();
                Say("natural dynamic wind restored (lake calm↔breeze ~15 min cycle with spatial phase + low-lat ocean calm spells).");
                Log.Line("/water wind auto");
                return;
            }
            double val;
            if (double.TryParse(a[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out val) && val >= 0.2 && val <= 30.0)
            {
                HopelessWorlds.CalmWind.SetOverride(val);
                Say("wind forced to " + val.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " m/s (override active until /water wind auto).");
                Log.Line("/water wind " + val.ToString(System.Globalization.CultureInfo.InvariantCulture));
                return;
            }
            Say("use /water wind [calm|still|glass | auto|off|reset | <0.2..30 m/s>]. Current: " + (double.IsNaN(HopelessWorlds.CalmWind.OverrideU10) ? "auto" : HopelessWorlds.CalmWind.OverrideU10.ToString("0.0") + " m/s"));
        }

        static bool CallerPos(out Vector3D pos)
        {
            pos = default(Vector3D);
            if (_posFor.HasValue) { pos = _posFor.Value; return true; }   // 2026-10-31: the player's, sent with his command
            var ctl = MyAPIGateway.Session != null ? MyAPIGateway.Session.ControlledObject : null;
            if (ctl != null && ctl.Entity != null) { pos = ctl.Entity.GetPosition(); return true; }
            if (MyAPIGateway.Session != null && MyAPIGateway.Session.Camera != null) { pos = MyAPIGateway.Session.Camera.Position; return true; }
            return false;
        }

        static void Fill(string[] a)
        {
            Vector3D pos;
            if (!CallerPos(out pos)) { Say("no position"); return; }
            var planet = MyGamePruningStructure.GetClosestPlanet(pos);
            if (planet == null) { Say("no planet here"); return; }
            var spec = new LakeSpec { PlanetId = planet.EntityId, Seed = pos };
            // Open ground or underground? The surface function against where you are.
            var surf = PlanetSurface.For(planet);
            if (surf == null) { Say("this planet's surface is not available"); return; }
            double you = (pos - surf.Centre).Length(), ground = surf.Height(Vector3D.Normalize(pos - surf.Centre));
            spec.Mode = ground > you + 2.0 ? "voxel" : "surface";
            Log.Line("fill at " + pos.X.ToString("0.0") + ", " + pos.Y.ToString("0.0") + ", " + pos.Z.ToString("0.0") + " on " + surf.Name
                     + ": you are " + (you - ground).ToString("+0.00;-0.00") + " m relative to the surface function -> " + spec.Mode + " lake; map value here " + surf.MapValue(Vector3D.Normalize(pos - surf.Centre)));
            // The level, relative to your feet: default 0.9 m (3 ft) under them on the surface -- the owner's
            // "a few feet away from the fill point". Underground pockets keep filling to their own spill.
            float f = spec.Mode == "surface" ? -SheetLakes.Margin : float.NaN;
            if (a.Length > 1)
            {
                if (a[1].Equals("auto", StringComparison.OrdinalIgnoreCase)) f = float.NaN;
                else if (!float.TryParse(a[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out f) || f < -500f || f > 200f)
                { Say("fill level must be metres relative to your feet, -500 to 200 (e.g. -0.9 = 3 ft under them), or auto"); return; }
            }
            // A surface lake stores Rise relative to the ground under the fill point (that is what rebuilds
            // identically) and your feet are (you - ground) above it; a pocket stores it relative to you.
            if (!float.IsNaN(f)) spec.Rise = spec.Mode == "surface" ? (float)(you - ground) + f : f;
            int rad;
            if (a.Length > 2)
            {
                if (!int.TryParse(a[2], out rad) || rad < 16 || rad > Lakes.MaxRadius) { Say("scan radius must be 16-" + Lakes.MaxRadius); return; }
                spec.Radius = rad;
            }
            string err = spec.Mode == "surface" ? SheetLakes.RequestFill(spec, true) : Lakes.Request(spec, true);
            Say(err ?? ("filling the basin you are in" + (float.IsNaN(spec.Rise) ? " up to just below where it would spill" : " up to " + Math.Abs(f).ToString("0.0") + " m " + (f < 0 ? "under" : "over") + " your feet (lower, if it would spill out first)")
                        + (spec.Mode == "surface" ? "; searching up to 6 km around you..." : "; underground: scanning " + spec.Radius + " m of voxels around you...")));
        }

        static void Here()
        {
            Vector3D pos;
            if (!CallerPos(out pos)) { Say("no position"); return; }
            Lake l;
            double d = Lakes.DepthAt(pos, out l);
            Site st;
            double ds = SheetLakes.DepthAt(pos, out st);
            string where = l != null ? ("in pocket lake " + l.Id + ": " + d.ToString("0.00") + " m below its surface")
                         : st != null ? ("in " + st.Kind + " " + st.Id + ": " + ds.ToString("0.00") + " m below its surface") : "not in any lake";
            // What the swimming reads: the same water, through WaterBody.
            var w = WaterBody.At(pos);
            where += "; the water body says " + (w.Hit ? (w.Lake + ", " + w.Depth.ToString("+0.00;-0.00") + " m (under the surface is +)") : "no lake here");
            var me = MyAPIGateway.Session != null && MyAPIGateway.Session.ControlledObject != null ? MyAPIGateway.Session.ControlledObject.Entity as Sandbox.Game.Entities.Character.MyCharacter : null;
            string sw = Swim.Here(me);
            if (sw != null) where += "; " + sw;
            where += "; " + MovingSurface.Here(pos) + "; " + HopelessWorlds.Pixels.Status();
            // The control for the surface function: where you stand against what it says the ground is.
            var planet = MyGamePruningStructure.GetClosestPlanet(pos);
            if (planet != null)
            {
                var surf = PlanetSurface.For(planet);
                if (surf == null) { Say(where); return; }
                var dir = Vector3D.Normalize(pos - surf.Centre);
                double you = (pos - surf.Centre).Length(), ground = surf.Height(dir);
                string note; double vox = double.NaN;
                try { vox = surf.VoxelGround(dir, out note); } catch (Exception ex) { note = ex.Message; }
                where += "; you are " + (you - ground).ToString("+0.00;-0.00") + " m from the surface function"
                       + (double.IsNaN(vox) ? "" : (", the voxels put the ground " + (vox - ground).ToString("+0.00;-0.00") + " m from it"))
                       + "; map value " + surf.MapValue(dir) + (surf.IsLake(surf.MapValue(dir)) ? " (a lake area)" : "");
            }
            Log.Line("here: " + where);
            Say(where);
        }
    }
}

