// HOPELESS HYDRO -- a Pulsar plugin for Space Engineers. By ToothlessOneX (Hopeless Engineering).
//
// Water that is a quantity. A square of columns over the planet's real ground (read from its voxels)
// holds water that flows downhill, fills what is dug, rises when ground is pushed up under it, settles
// by bed friction, and is never made or lost: every drop poured is in the ledger until it is drained.
// The physics is the shallow-water equations (Basin.cs); the technique of a column grid, block skipping,
// sources that hold a level and the shoreline drawn by the depth test was read from Cities: Skylines 1's
// own code (technique only, 2026-10-16). It replaces Hopeless Water once it carries what that plugin
// does (the finished look, swimming, lakes); until then both can be installed.
//
// 0.1.0: the core running in game near you. /hydro pour, spring, level, drain, sink, stop, clear, here;
//        a debug surface; a status line every 10 s in the log; the ground re-read where it changes.
//        Water is not saved with the world yet, and the region is one 256 m square.
// 0.1.1: THE PROBE FOR WHAT THE WATER SEES. The owner's first run: water poured in a valley "settled on a
//        tree instead of moving around the tree". The water's ground is the planet's VOXELS; trees are not
//        voxels. /hydro map writes, for every column around you, the ground the water was given, the water,
//        and what a physics ray from above hits first (type and height over that ground). Every pour,
//        spring and level logs what the aim ray hit; the status line says where the deepest water is and
//        whether its bed is a real hollow.
// 0.2.0: THE GROUND WHERE THE WATER NEEDS IT, AND THE WATER KEPT. The owner's second run read the whole
//        square for 68.6 s and left 2256 columns "bottomless" with a false pit for a bed (the terrain is not
//        where the planet's surface function says). The ground is now read in 32 x 32 tiles where the water
//        or a source is, searched up or down window by window from the beds around it; a column that is
//        not read yet takes no part, and one that never finds its surface is never given an invented bed.
//        The water, its sources and its ledger are saved with the world and put back when it loads.
//        The aim no longer stops at the player's own character.
//        The surface is found at the game's own iso level, 127 (MyVoxelConstants.VOXEL_ISO_LEVEL; it was
//        127.5), and the crossing is narrowed by halving so it no longer moves with where the 0.25 m steps
//        fell (that moved it by up to 8 mm between two searches of the same column).
// 0.3.0: THE LOOK. "We know flow works. we need to make it look more like hopeless water now." The surface
//        is drawn by Hopeless Water's own water shader (0.6.2: Fresnel, the engine's reflections, the sun's
//        glitter, fine waves per pixel, the owner's tint and opacity, the bed fading with the water's depth
//        per pixel). While Hopeless Water is installed its patch draws Hydro's triangles; without it Hydro
//        installs the same shader itself (Pixels). The shore is carried into the bank and cut by it (CS1's
//        technique); films under 2 cm are not drawn. Corner slopes go to the GPU, so the light is smooth.
// 0.3.1: REVALE'S LOOK PASS, the same as Hopeless Water 0.6.3 (the shader is one file, byte for byte): the
//        water's thickness read the right way round (since Water 0.6.1 it never got past its floor from above),
//        the darker body, the shared ripple frame, the surf zone keyed to the bed's vertical depth with
//        breakers along depth contours, the underside; and shafts and bubbles under Hydro's own water.
//        Material requests queue (the bubbles are a second material).
// 0.3.2: LARGE AREAS. "256 m square is really limiting ... the goal is to eventually be able to fill oceans."
//        The simulation, the ground-read wish list and the drawing now work only over the blocks that hold
//        water (equal to 0.3.1 to the tick: test/SparseCheck), so a dry region costs memory, not time. The
//        default region is 1 km (1024 x 1024 columns of 1 m); "/hydro region here <metres>" up to 4 km (2 m
//        columns for 2 km, 4 m for 4 km). An empty region moves itself to where you aim. A save remembers
//        its region's size. Oceans need more than one square: the next step is many regions, made and
//        freed as the water needs them, with coarser columns far from the player.
// 0.4.0: FILLING A HOLLOW. "we need a better way of filling depressions. this is too slow and too inacurate.
//        There has to be a way of making this more automatic." /hydro fill [metres under the spill = 1]: from
//        where you aim down to the hollow's bottom, then a priority flood up to the height where it spills
//        (its rim, or the region's edge), reading the ground as it goes (those tiles first, three at a time);
//        the lake goes in at once, flat, to the tick. AND STILL WATER SLEEPS: the large test of 0.3.2 spent
//        20 ms a step on 1090 blocks of mostly still water; a block whose water has been still for half a
//        second, level with its neighbours, is no longer stepped until something reaches it.
// 0.5.0: HOPELESS HYDRO DOES IT ALL. "hopeless water will be replaced. I need hopeless hydro to handle everything
//        for this to work. I stated that and you continued to build hopeless water instead." Swimming (float,
//        swim, tread, sink, no breath under water, Revale's jetpack fix) and the underwater fog come over from
//        Hopeless Water 0.6.3, on Hydro's own water -- and a swimmer is now carried by the current. From here
//        on, nothing is added to Hopeless Water.
//        From the Star Citizen research (technique only, nothing copied): rivers drawn as the sea with the
//        current through it (flow-aligned waves, rougher with speed, rapids foam), surf only where there is a
//        sea to make it; a four-layer splash when you hit the water (Splash.cs); and wet banks, the ground the
//        water has left, drying over five minutes (WetBank.cs).
//        Fixed: water TAKEN out of a sleeping lake (a sink, a clear) did not wake it, so the hole stood for ever.
// 0.6.0: FILL EVERY HOLLOW, AND A SEA. "There has to be a way of making this more automatic"; "the goal is to
//        eventually be able to fill oceans". /hydro fillall [metres under each spill=1]: the whole region read,
//        then flooded in from its edge (Priority-Flood), every hollow filled at once to its own spill less the
//        margin, nested hollows under one lake, puddles under 25 m^2 left (FillAll.cs). /hydro sea [metres deep
//        where you aim=5]: everything lower joined to it, out to the region's edge, under one level. Both run a
//        slice an update so no frame waits on them. /hydro sea radius <metres from the centre>: one sea level for a
//        planet ("none of the planets heightmap contain oceans. we will be filling terrain to a point to make
//        oceans"); every sea reports its radius, and /hydro here gives yours.
//        THE WATER ANSWERS THE BODY AGAIN: "we are missing the water reactions that we had to the player body
//        within hopeless water. That was supposed to come over to hopeless hydro as well." Water 0.6.3's ripples
//        (Ripples.cs, unchanged) and its push rule (Wake.cs: rising around a body going in, piling ahead and
//        dropping behind one moving through), drawn on Hydro's surface by a fine 0.5 m patch around the player
//        (RipplePatch.cs) that meets the coarse surface with no crack. New: a body standing in a current parts it.
//        Probe: the status line says where the fastest water is (0.5.0's 4 km test showed 105-109 m/s).
// 0.7.0: planet hydration -- "The bodies of water on the planet need to be able to call upon the different
//        functions within hopeless hydro ... automate the commands into a hydration system". A planet whose mod ships
//        Data/Hydro/<subtype>.hydro (Gaian does) gets its ocean, lakes, springs and rivers from Hydro's own calls as the
//        player moves, with no command typed (Hydration.cs). /hydro auto off|on is the escape; /hydro shows it.
// 0.9.2: "EVERYTHING TOGETHER" (the owner's choice, 2026-10-18): "rivers and streams need the same treatment as we gave
//        the sea. so do lakes as well." and "we also havent implemented weather effects on water. rain droplets causing
//        ripples and wind causing waves" -- "The waves mainly applies to large bodies of water. rivers and streams are
//        more influenced by flow" -- and rain putting water in: "i do want it in the next pass".
//        (1) Far lakes from orbit down, each at its own level, from the manifest's new lake outlines (v2; Gaian-v2.hydro).
//        (2) Far rivers as ribbons at their own width (a pixel at least), with their current. Both chosen off the game
//        thread, as is the far sea now. (3) River channels in the region prefilled to Manning's normal depth the moment
//        their ground is read. (4) Filled lakes sponged like the sea. (5) The weather: its wind in the waves' strength and
//        heading everywhere; swell on the sea and big lakes laid on the mesh every frame (JONSWAP, depth-limited, calm on
//        fast water, none at the shore), which the swimmer rides; rain rings in the shader; rain into the water, and its
//        runoff down the planet's rivers. (6) A lake whose deepest point a river reached first was never filled (its seed
//        was "wet"); filled now unless already at its level.
// 0.9.1: the owner, on 0.9.0: "the water surface has some issues. also performance is horrible. this is unplayible".
//        (1) The water stepped on the GAME thread, 56-61 ms a step for an ocean region of 500,000 wet columns (the log):
//        the game ran at about a third of its speed. It now steps on a worker; the game never waits for it (the water's
//        own clock slows instead, and the status says by how much). (2) The sponge: still open sea 3 m deep or more,
//        within 2 cm of the sea level, away from the player, is put back level (booked) and asleep -- the ocean stops
//        costing anything; the coast, rivers and the water around the player still step. (3) The video's patchwork:
//        per-triangle changes of the waves (a cell size coded per triangle's midpoint range; the current turning and
//        shifting the waves per triangle) made every triangle edge a seam -- the cell size is metres now and the current
//        no longer touches the waves (the rapids keep their foam). (4) Pale tiles far up the beach: a coarse level's
//        bank corner now goes under the lowest dry ground around it.
// 0.9.0: REVALE'S VISUAL5 (Hopeless Water 0.6.3-Revale.visual1..5, 2026-10-18), everything that ports, on top of 0.8.3:
//        the shader (eight wave bands 8 m - 8 cm in ONE shared phase frame a region -- sent in SoftParticleDistanceScale,
//        because Reflectivity carries Hydro's current; the float-precision footprint; crest weights normalised; the
//        underside's detail-only slope and no swash under the surface, two defects 0.6.3 and Hydro both had; thin
//        contact foam and whitecaps that move with the waves, with Hydro's rapids kept); receiver caustics
//        (AdditiveBottom, from the scene's depth); spray from a body moving through the water and from crests of the
//        near water; wake froth patches; the underwater wash; sun shafts as soft refracted beams; and cargo that no
//        longer floats like a sealed tank. Kept from Hydro: the current, the far sea's measured depth, the per-pixel
//        shadow. Probes: the renderer's own list read back once a second, Hydro's billboards counted by kind; a ladder
//        of why the caustics did not draw.
// 0.8.3: from the 0.8.2 log of the owner's coast session. (1) The near water was drawn at one stride for the whole
//        region -- 16 m triangles at the player -- and still ran out of budget every frame, cutting rows from one corner,
//        so up to 40% of the region was not drawn. Now NearLod: nested windows around the camera, 2 m cells where you
//        are and twice as coarse each step out, nearest first, the whole region in ~9,700 triangles, no cracks between
//        levels. (2) The far sea had no horizon with the camera at or under the sea and took 99 ms a build: it now
//        takes the horizon from 2 m up. (3) Hydro asked the engine for ~45,700 billboards a frame against its cap of
//        32,768 (past it the engine drops the rest silently): Hydro now keeps to 26,000, the wet banks taking what the
//        water leaves, nearest first. Probes, read back from the running game: the engine's own billboard count
//        against its cap, every frame (BillboardProbe); and the shadow binding read back out of Direct3D after the
//        billboards drew, with the game's own vertex-stage binding as the control and the empty slot after the unbind
//        as the negative control.
// 0.8.2: the owner's video skimming a Gaian coast (2026-10-18): the water was a patchwork of light and dark
//        triangles. "dark surface you see is shadows" -- it was: the game gives billboards the sun's shadow from
//        the vertex stage only, one unfiltered tap per corner, and water a metre over its bed flips lit/dark corner
//        by corner. Hydro now binds the shadow cascades to the billboard pixel stage as well (Pixels.BindShadow;
//        unbound again after the pass) and the water takes its shadow per pixel, lifted toward the sun clear of
//        its own bed and filtered over 8 taps. If the binding cannot be made, the old per-corner shadow is kept.
// 0.8.1: the owner's screenshots from orbit (F4, 2026-10-18): the sea drew, but stopped in a sharp ring short of
//        the planet's edge, and coasts of big cells had holes. The ring: the shader took the water's thickness from
//        the depth buffer, which far away cannot tell a seabed kilometres down from the surface, so the water read
//        as paper thin and the planet showed through. The far sea now sends the depth it measured on the planet's
//        own ground (flagged by a negative depth) and the shader uses that. The holes: a cell is drawn if ANY of it
//        may be ocean (an OR pyramid over the mask), not just its centre (FarCheck F9, F10).
// 0.8.0: THE SEA FROM ORBIT -- "the water could technicaly spawn when im orbiting the planet at a much lower
//        resolution ... and then we increase to max detail in steps as the player comes closer" (FarWater.cs). A
//        planet that ships its water gets its ocean drawn from orbit down: a cube-face quadtree, finer in steps as the
//        camera comes near, only what is above the horizon and over the ocean, under a hard triangle budget, with the
//        simulated water taking over under the player. /hydro far shows it (and off|on).
// 0.7.3: "can i start the same save and have the water work now since it didnt place any last time?" -- it would
//        not have: the save brings back 0.7.0's EMPTY region (its ocean holder, no water), hydration adopted it as
//        done, and /hydro clear drained it but kept it, so nothing was planned until the player moved ~600 m.
//        Now an empty region that comes back with a save is planned again, and /hydro clear hands the place back to
//        the planet's water as the log always said (HydrationPlan.Decide, checked offline: A18, H21, H22).
// 0.7.2: owner, 2026-10-18: "remember that the player has access to a jetpack and the player location will not
//        always be at ground level". Every region made on a planet (hydration, a command's, one restored with a
//        save) now searches its ground from the planet's own surface (Region's constructor), never from the height
//        it was anchored at -- 0.7.1 did this for hydration only.
// 0.7.1: Gaian's first test (2026-10-17): the planet loaded and Hydro found its water, but no ocean came. The
//        region was made at the player, flying 1.5 km over a seabed 2.5 km down; every ground search started from
//        the player's height and reached +-312 m, and all 12 ocean seeds were tried in 0.7 s before any ground was
//        read. Now: the region sits on the ground under the player; every tile's search starts from the planet's
//        own surface (the heightmap, Region.Surface); a seed waits for its ground; the height gate is measured from
//        the surface the player sees; and the PLACEMENT CHECK compares the manifest with the planet's ground before
//        filling (ocean on ground above the sea, or a lake seed above its level, is refused, and said so).
// 0.6.1: /hydro why -- "the fill all command created a sheet around the valley attached at the right level on
//        the valley and did not fill the valley". After a fill all, aim anywhere: it says the ground there, the
//        level its water could stand to, and the way that water would run out (the highest point on it and the
//        edge column it leaves by). Ground that drains out past the region's edge is not a hollow to the region.
using System;
using Sandbox.Game.Entities;
using Sandbox.ModAPI;
using VRage.Game.ModAPI;
using VRage.Plugins;
using VRageMath;
using HopelessWorlds;

namespace HopelessHydro
{
    public class Plugin
    {
        // 0.18.0 (2026-10-23): Hopeless Water 0.10.0's GPU water draws all far water; this far layer stands down for it (Partner.FarAll)
        // and Hydro tells it where its simulated region is (Partner.PublishRegion).
        public const string Version = "0.25.0";   // 0.25.0: THE 3D WATER LAYER (Cells3D, the back port of Keen's SE2 cells on our rules): /hydro cells, pour, stop, off; its own worker thread; drawn by Hydro's GPU program   // 0.24.4: no far-river ribbon inside Hydro's region (a straight sheet beside the real stream)   // 0.24.3: the 1D streams may run at their friction-balanced (Manning) flow on steep ground: the Froude limit alone backed them up 7 m   // 0.24.2: the streams drawn (the slab rule took their columns for dry ground and dropped them)   // 0.24.1: the 1D streams held to Froude 0.8 (Coulthard et al. 2013): game log 1437 m/s on a mountain stream   // 0.24.0: streams narrower than the 2 m columns are 1D channels (Stream1D: cm cross-sections of the real ground, local inertial flow, weirs to the field); no level holders, inflows give their flow, no 20/64 m draw drop, thin water drawn on its ground   // 0.23.2: the swimmer's spray and froth on the GPU particles; its unrounded quads never drawn under Waters' program   // 0.23.1: drawn 20/64 m under the simulated surface (Cities: Skylines 1), no squares on slopes   // 0.23.0: the contact with Water is a submerged weir both ways (Villemonte 1947); no slabs over lower dry ground   // 0.22.0: its own GPU program (mode 5, the current at each corner, the flow map); ring mode   // 0.21.0   // 0.21.0: Water's bodies blocked (sea edge too), mouth zones, outfalls over lips (broad-crested weir) with the nappe path published   // 0.20.0: the NH pressure by multigrid after 20 SOR sweeps (40 m deep: 103 -> 40 ms a solve)   // 0.19.0: the non-hydrostatic water core ON (Yamazaki 2009; waves at Airy speed, breaking per Smit 2013)

        bool _chatHooked;
        HarmonyLib.Harmony _harmony;
        static bool _rainPatched;
        int _hookTries;

        public void Init(object gameInstance)
        {
            Log.Open();
            WLog.Sink = Log.Line; WLog.FolderOf = () => Log.Folder; FrameProbe.Name = "Hopeless Hydro";     // 2026-10-21: the shared Hopeless Worlds code logs here
            WLog.Prefix = Brand.Prefix; WLog.ExtraMaterial = Effects.MaterialName;
            Log.Line("Hopeless Hydro v" + Version + " by ToothlessOneX (Hopeless Engineering)");
            Partner.PublishRegion();                               // 0.18.0: where the simulated region is, for the GPU water
            Partner.PublishSurface();                              // 2026-10-24: Hydro's own surface, for Water's interaction
            if (Net.Dedicated) { Log.Line("2026-10-29 (Torch): a DEDICATED SERVER -- nothing drawn or played; the rivers' region round the players, their ice, frozen-in grids, toxic water and swimmers' breath run here"); return; }
            try { InitLooks(); } catch (Exception ex) { Log.Line("init: the textures threw -- " + ex.Message); }
            try { AudioPrepare(); } catch (Exception ex) { Log.Line("water audio: the clips could not be prepared -- " + ex); }   // 0.10.0 (Revale's visual8)
        }

        /// <summary>A player's plugin's textures and sounds (a server's Init returns before them). Own methods, not inlined: a server
        /// never compiles the calls into the audio and visual classes.</summary>
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static void InitLooks()
        {
            Look.WriteFoam(Log.Folder);                            // 0.9.0: Revale's sea-foam texture, beside the log
            Look.WriteMethane(Log.Folder);                         // 2026-10-21: the methane froth
            Look.WriteDetail(Log.Folder);                          // 0.14.0: Revale's detail atlas (water's normal maps)
            SurfDriver.WriteTexture(Log.Folder);                   // 0.11.0: the surf's own texture (lace, white water, bubbles, streaks)
        }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static void AudioPrepare() { WaterAudio.Prepare(); }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static void AudioTick() { WaterAudio.Tick(); }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static void AudioStop() { WaterAudio.Stop(); }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static void AudioDispose(string id) { WaterAudio.Stop(); UnderwaterAudioFilter.Dispose(id); }

        public void Update()
        {
            FlushSay();
            try
            {
                // The renderer's hook and the water's pixels: from the first Update, when every plugin has
                // loaded (Hopeless Water's presence decides who patches), retried while the renderer loads.
                if (_harmony == null) _harmony = new HarmonyLib.Harmony("hopeless.hydro");
                if (Net.Dedicated)
                {   // 2026-10-29 (Torch): a server patches only the swimmers (their breath is the server's), and hears no chat
                    if (!Swim.Patched && _hookTries < 600 && (_hookTries++ % 60) == 0) Swim.TryInit(_harmony);
                    HydroNet.Tick();
                    return;
                }
                PlayerUpdate();
            }
            catch (Exception ex) { Log.Line("update threw: " + ex); }
        }
        // 2026-10-29 (Torch): the player's update in its own method, never compiled on a dedicated server -- it names the render
        // hook, the rain, the shader progress and audio, whose classes hold SharpDX fields (a server without SharpDX would fail to load them).
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        void PlayerUpdate()
        {
            try
            {
                if ((!RenderHook.Patched || Pixels.Owner == null || !Swim.Patched) && _hookTries < 600 && (_hookTries++ % 60) == 0)
                {
                    RenderHook.TryInit(_harmony);
                    if (RenderHook.Patched) Pixels.TryInit(_harmony);
                    if (RenderHook.Patched) BillboardProbe.TryInit(_harmony);
                    if (!Swim.Patched) Swim.TryInit(_harmony);
                    if (!_rainPatched) { _rainPatched = true; RainSurface.TryInit(_harmony); }   // 0.14.0 (Revale's visual30)
                    if (!UnderwaterAudioFilter.Patched) UnderwaterAudioFilter.TryInit(_harmony);
                    if (_hookTries >= 600 && (!RenderHook.Patched || Pixels.Owner == null)) Log.Line("render hook / water pixels gave up: " + RenderHook.Missing + "; " + Pixels.Status());
                }
                AudioTick();                                        // 0.10.0: the water's sound (its own try; off for the run on a fault)
                HydroNet.Tick();                                    // 2026-10-29: the server's ice breaks
                // 0.14.0 (Revale's visual34): in the main menu, once the game's own shaders are in, the water's are compiled one at a
                // time behind the engine's progress screen (only by the plugin that owns the compiler patch)
                if (Sandbox.Game.World.MySession.Static == null) { try { ShaderProgress.Tick(); } catch (Exception ex) { Log.Line("shader progress threw (the shaders still compile): " + ex.Message); Pixels.StartStartupCompilation(); } }
                if (!_chatHooked && MyAPIGateway.Utilities != null)
                {
                    MyAPIGateway.Utilities.MessageEntered += OnMessage;
                    _chatHooked = true;
                    Log.Line("chat command " + Brand.Command + " ready");
                }
            }
            catch (Exception ex) { Log.Line("update threw: " + ex); }
        }

        public void Dispose()
        {
            try { if (!Net.Dedicated) AudioDispose("hopeless.hydro"); } catch { }
            try { if (_chatHooked && MyAPIGateway.Utilities != null) MyAPIGateway.Utilities.MessageEntered -= OnMessage; } catch { }
            try { if (_harmony != null) _harmony.UnpatchAll("hopeless.hydro"); } catch { }
            Log.Close();
        }

        // 0.9.1: the water steps on a worker thread, which must not touch the game's UI: messages are queued and shown
        // from the game thread (Update).
        static readonly System.Collections.Concurrent.ConcurrentQueue<string> _say = new System.Collections.Concurrent.ConcurrentQueue<string>();
        internal static void Say(string s) { _say.Enqueue(s); }
        static void FlushSay()
        {
            string s;
            while (_say.TryDequeue(out s)) { try { MyAPIGateway.Utilities.ShowMessage(Brand.ChatName, s); } catch { } }
        }

        // ------------------------------------------------------------------ chat

        // 2026-10-31 (Revale's Torch gap list, must-ship 5): the commands that change the water. In a multiplayer game a player's plugin
        // sends these to the server (HydroNet REQUEST), which checks he is an admin, runs it, and has every player's plugin run it too.
        internal static readonly string[] WorldVerbs = { "pour", "spring", "level", "drain", "sink", "stop", "clear", "fill", "fillall", "fill-all", "sea" };
        internal static readonly string[] WorldVerbsWithArg = { "region", "auto" };   // "region" reads, "region here" moves; "auto" reads, "auto off" changes
        internal static bool Changes(string[] a) { return NetRelay.Changes(a, WorldVerbs, WorldVerbsWithArg); }

        // a command run for someone else (the server for a player, or a player's plugin for the server): where he stands and aims
        static Vector3D? _aimFor, _posFor;

        void OnMessage(string text, ref bool sendToOthers)
        {
            var a = NetRelay.Verbs(text, Brand.Command);
            if (a == null) return;
            sendToOthers = false;
            string t = text.Trim();
            if (Net.Client && Changes(a))
            {
                var q = new NetRequest { Text = t };
                var ctl = MyAPIGateway.Session != null ? MyAPIGateway.Session.ControlledObject : null;
                if (ctl != null && ctl.Entity != null) q.Pos = ctl.Entity.GetPosition();
                Vector3D at; string aerr; if (Aim(out at, out aerr)) q.Aim = at;
                HydroNet.SendRequest(q);
                Log.Line("command sent to the server: " + t);
                Say("sent to the server (it runs world changes for admins): " + t);
                return;
            }
            Say(Run(t));
            if (Net.Multiplayer && Net.Authority && Changes(a))
            {   // a listen host's own command: the players' plugins run it too, as for a player's command on a dedicated server
                var q = new NetRequest { Text = t };
                var ctl = MyAPIGateway.Session != null ? MyAPIGateway.Session.ControlledObject : null;
                if (ctl != null && ctl.Entity != null) q.Pos = ctl.Entity.GetPosition();
                Vector3D at; string aerr; if (Aim(out at, out aerr)) q.Aim = at;
                HydroNet.SendExec(q);
            }
        }

        /// <summary>Run a command for another machine's player: at his aim point and position (HydroNet).</summary>
        internal static string RunFor(NetRequest q)
        {
            _aimFor = q.Aim; _posFor = q.Pos;
            try { return Run(q.Text); }
            finally { _aimFor = null; _posFor = null; }
        }

        /// <summary>Run one command here; returns the reply.</summary>
        internal static string Run(string text)
        {
            HydroSession.Join();                                    // 0.9.1: a command may change the water -- never while it steps
            string t = text.Trim();
            var a = NetRelay.Verbs(t, Brand.Command) ?? new string[0];
            string verb = a.Length > 0 ? a[0].ToLowerInvariant() : "";
            Log.Line("command: " + t);
            try
            {
                string reply;
                switch (verb)
                {
                    case "status":                                  // 0.4.0 in game: the owner typed /hydro status
                    case "": reply = "Tidewright v" + Brand.ProductVersion + " (by Revale & ToothlessOneX). " + (HydroSession.Fault != null ? "STOPPED: " + HydroSession.Fault + ". " : "") + (HydroSession.Region != null ? HydroSession.Region.Describe() + ". " : "") + HydroSession.Status() + ". " + HydrationDriver.Status() + ". " + Swim.Status() + ". " + IceDriver.Describe() + ". " + WaterTemp.Note + ". " + VolWeather.Status() + ". " + Toxic.Describe() + ". " + Partner.Describe() + " (" + FarWaterLayer.LeftToWaterCells + " far cells and " + HydroSession.LeftToWater + " region triangles left to it)"; break;
                    case "help": reply = Help(); break;
                    // 0.10.0, Revale's run settings (they last the plugin run)
                    case "audio":
                    case "immersion":
                    case "motes":
                    case "attenuation":
                    case "scatter":
                        {
                            float strength;
                            string range = verb == "audio" ? "0..1" : verb == "motes" ? "0..3" : verb == "attenuation" ? "0.2..2" : "0..2";
                            if (a.Length != 2 || !float.TryParse(a[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out strength) || float.IsNaN(strength) || float.IsInfinity(strength))
                            { reply = verb == "audio" ? WaterAudio.Status() + " (" + Brand.Command + " audio " + range + ")" : "use " + Brand.Command + " " + verb + " " + range + ". " + Effects.Status(); break; }
                            if (verb == "audio") WaterAudio.Gain = Math.Max(0, Math.Min(1, strength));
                            else if (verb == "motes") Effects.MoteGain = Math.Max(0, Math.Min(3, strength));
                            else if (verb == "attenuation") Effects.DirectLoss = Math.Max(.2, Math.Min(2, strength));   // 0.14.0 (Revale's visual31)
                            else if (verb == "scatter") Effects.ScatteredLight = Math.Max(0, Math.Min(2, strength));
                            else Effects.Immersion = Math.Max(0, Math.Min(2, strength));
                            reply = verb + " set to " + strength.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + " for this run"; break;
                        }
                    case "shafts":                                  // 2026-10-31: the GPU sun shafts (worlds/UnderParticles, HW_UnderShafts), live
                        {
                            float k;
                            if (a.Length == 2 && a[1] == "on") { UnderParticles.ShaftsOn = true; reply = "sun shafts ON"; }
                            else if (a.Length == 2 && a[1] == "off") { UnderParticles.ShaftsOn = false; reply = "sun shafts OFF for this run (only the shafts; particles, bubbles and fog stay)"; }
                            else if (a.Length == 2 && float.TryParse(a[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out k) && k >= 0.25f && k <= 3f)
                            { UnderParticles.ShaftsOn = true; UnderParticles.ShaftScale = k; reply = "sun shafts x" + k.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + " for this run"; }
                            else { reply = "use " + Brand.Command + " shafts on|off|0.25..3. Now: " + (UnderParticles.ShaftsOn ? "on x" + UnderParticles.ShaftScale.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) : "off"); break; }
                            Log.Line(Brand.Command + " shafts " + a[1]); break;
                        }
                    case "particles":                               // 2026-10-31: the underwater particles (worlds/UnderParticles), live
                        {
                            float k;
                            if (a.Length == 2 && a[1] == "on") { UnderParticles.Enabled = true; reply = "underwater particles ON (x" + UnderParticles.Scale.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + ")"; }
                            else if (a.Length == 2 && a[1] == "off") { UnderParticles.Enabled = false; reply = "underwater particles OFF for this run (motes, flecks, breath; the bubbles and shafts stay)"; }
                            else if (a.Length == 2 && float.TryParse(a[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out k) && k >= 0.25f && k <= 3f)
                            { UnderParticles.Enabled = true; UnderParticles.Scale = k; reply = "underwater particles x" + k.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + " for this run"; }
                            else { reply = "use " + Brand.Command + " particles on|off|0.25..3. Now: " + (UnderParticles.Enabled ? "on x" + UnderParticles.Scale.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) : "off"); break; }
                            Log.Line(Brand.Command + " particles " + a[1]); break;
                        }
                    case "rivers":                                  // 2026-11-07: rivers and streams on or off (HydrationPlan.Rivers); the next region uses it
                        {
                            if (a.Length == 2 && a[1] == "on") HydrationPlan.Rivers = true;
                            else if (a.Length == 2 && a[1] == "off") HydrationPlan.Rivers = false;
                            reply = "rivers and streams " + (HydrationPlan.Rivers ? "ON" : "OFF") + " -- the next water region (move about a quarter region, or /hydro region here) "
                                  + (HydrationPlan.Rivers ? "places the manifest's river springs and channels" : "places none; poured water, springs and drains by command still work");
                            Log.Line(Brand.Command + " rivers -> " + (HydrationPlan.Rivers ? "on" : "off")); break;
                        }
                    case "sight":                                   // 2026-10-31: the underwater sight, live, for tuning (local only)
                        {
                            double m;
                            if (a.Length == 2 && a[1] == "auto") { WaterOptics.SightOverride = double.NaN; WaterOptics.UseRecords = false; reply = "underwater sight: the default " + WaterOptics.GameSight + " m in every water type (" + Brand.Command + " sight records for the published sight)"; Log.Line(Brand.Command + " sight auto"); break; }
                            if (a.Length == 2 && a[1] == "records") { WaterOptics.SightOverride = double.NaN; WaterOptics.UseRecords = true; reply = "underwater sight: the published records, by water type (floor " + WaterOptics.GameMinVisibility + " m; " + Brand.Command + " sight auto for " + WaterOptics.GameSight + " m)"; Log.Line(Brand.Command + " sight records"); break; }
                            if (a.Length != 2 || !double.TryParse(a[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out m) || !(m >= 10 && m <= 500))
                            { reply = "use " + Brand.Command + " sight 10..500 (metres), " + Brand.Command + " sight auto or " + Brand.Command + " sight records. Now: " + (double.IsNaN(WaterOptics.SightOverride) ? "auto" : WaterOptics.SightOverride.ToString("0") + " m"); break; }
                            WaterOptics.SightOverride = m;
                            reply = "underwater sight " + m.ToString("0") + " m for this run (" + Brand.Command + " sight auto to go back)"; Log.Line(Brand.Command + " sight " + m.ToString("0") + " m"); break;
                        }
                    case "visualdebug":                             // 0.14.0 (Revale's visual42): hide one part of the water's light
                        {
                            string mode = a.Length > 1 ? a[1].ToLowerInvariant() : "";
                            int bit = mode == "foam" ? 1 : mode == "lights" ? 2 : mode == "probe" ? 4 : mode == "refraction" ? 8 : mode == "normals" ? 16 : 0;
                            if (mode == "spray") { Effects.CrestSprayEnabled = true; Look.DebugMask = 0; reply = "visualdebug: the random crest spray is back on for a comparison (" + Brand.Command + " visualdebug off stops it)"; break; }
                            if (mode == "off") { Effects.CrestSprayEnabled = false; Look.DebugMask = 0; reply = "visualdebug off: the water is drawn whole, crest spray off"; break; }
                            if (bit == 0) { reply = "use " + Brand.Command + " visualdebug off|foam|lights|probe|refraction|normals|spray (each hides one part of the water's light; it lasts this run). Now: " + Look.DebugMask; break; }
                            Look.DebugMask = bit;
                            reply = "visualdebug: " + mode + " hidden (the others drawn); " + Brand.Command + " visualdebug off restores it"; break;
                        }
                    case "fogdebug":
                        {
                            int mode = a.Length > 1 && a[1] == "2" ? 2 : a.Length > 1 && a[1] == "0" ? 0 : (FogShader.DebugMode == 0 ? 1 : 0);
                            FogShader.DebugMode = mode;
                            reply = "fog debug " + (mode == 1 ? "ON: under water, lit pixels are tinted -- green: above the water (fogged by the water part only), blue: under the water, red: the shader could not read the water; no tint: the patched fog is not running. "
                                : mode == 2 ? "BANDS: under water, four vertical bands, left to right: fog colour, multiplier, skybox amount, atmosphere amount; green = arrives as set, red = changed on the way. "
                                : "off. ") + FogShader.Status();
                            break;
                        }
                    case "under":
                        reply = FogShader.Status() + ". " + MoonLight.Describe() + ". " + SceneRefraction.Status() + ". " + RainSurface.Status() + ". shader progress " + ShaderProgress.Note + ". sun flare: " + SunFlare.Note + "; sunlight left at the eye " + HydroSession.SunLeftNow.ToString("0.00") + ". " + WaterAudio.Status() + ". " + Effects.Status(); break;
                    case "cells": reply = Cells3DGame.Cmd(a, () => { Vector3D at; string err; bool ok = Aim(out at, out err); return Tuple.Create(at, ok ? null : err); }); break;   // 2026-11-13 the 3D water layer
                    case "pour": reply = Pour(a); break;
                    case "spring": reply = Spring(a); break;
                    case "level": reply = Level(a); break;
                    case "drain": reply = Drain(a); break;
                    case "sink": reply = Sink(a); break;
                    case "stop": { int n = HydroSession.Sources.Count; HydroSession.Sources.Clear(); reply = n + " source(s) stopped; the water stays"; break; }
                    case "clear": reply = ClearAll(); break;
                    case "here": reply = Here(); break;
                    case "map": reply = Map(a); break;
                    case "region": reply = RegionCmd(a); break;
                    case "fill": reply = FillCmd(a); break;
                    case "fillall": case "fill-all": reply = FillAllCmd(a); break;
                    case "sea": reply = SeaCmd(a); break;
                    case "why": reply = WhyCmd(); break;
                    case "surf": reply = SurfDriver.Status(); break;      // 0.11.0: the surf, the swash
                    case "layer":                                          // 2026-10-25 Hopeless Water's sea on this region's sea (stage B)
                        if (a.Length > 1 && a[1].Equals("off", StringComparison.OrdinalIgnoreCase)) HydroSession.SeaOff = true;
                        else if (a.Length > 1 && a[1].Equals("on", StringComparison.OrdinalIgnoreCase)) HydroSession.SeaOff = false;
                        reply = "Water's sea on the columns: " + (HydroSession.SeaOff ? "off (" + Brand.Command + " layer on)" : HydroSession.SeaNote); break;
                    case "own":                                            // 2026-10-26 stage B part 2: the shallows are Hydro's by depth
                        if (a.Length > 1 && a[1].Equals("off", StringComparison.OrdinalIgnoreCase)) ShoreOwn.On = false;
                        else if (a.Length > 1 && a[1].Equals("on", StringComparison.OrdinalIgnoreCase)) ShoreOwn.On = true;
                        reply = ShoreOwn.Describe(HydroSession.Own) + "; " + HydroSession.KeptByDepth + " triangles kept by depth, " + HydroSession.LeftToWater + " left to Water" + (ShoreOwn.On ? "" : " (" + Brand.Command + " own on)"); break;
                    case "far":
                        if (a.Length > 1 && a[1].Equals("off", StringComparison.OrdinalIgnoreCase)) FarWaterLayer.Off = true;
                        else if (a.Length > 1 && a[1].Equals("on", StringComparison.OrdinalIgnoreCase)) FarWaterLayer.Off = false;
                        reply = "far sea " + (FarWaterLayer.Off ? "off (" + Brand.Command + " far on)" : "on: " + FarWaterLayer.LastDescribe + "; " + FarWaterLayer.LastTriangles + " triangles this frame, peak " + FarWaterLayer.PeakTriangles + "; " + FarWaterLayer.LastMs.ToString("0.00") + " ms this frame, peak " + FarWaterLayer.PeakMs.ToString("0.00") + " ms"); break;
                    case "auto":
                        if (a.Length > 1 && a[1].Equals("off", StringComparison.OrdinalIgnoreCase)) HydrationDriver.Off = true;
                        else if (a.Length > 1 && a[1].Equals("on", StringComparison.OrdinalIgnoreCase)) HydrationDriver.Off = false;
                        reply = HydrationDriver.Status(); break;
                    default: reply = "unknown: " + verb + ". " + Help(); break;
                }
                Log.Line("reply: " + reply);
                return reply;
            }
            catch (Exception ex) { Log.Line("command failed: " + ex); return "that failed -- the log has the details: " + Log.Path_; }
        }

        static string Help()
        {
            string c = Brand.Command;
            return c + " | " + c + " cells [metres=48] | " + c + " cells pour [m^3/s=1] | " + c + " cells stop|off|status (the 3D water: falls, holes, caves, rooms) | " + c + " fill [metres under the spill=1] | " + c + " fillall [metres under each spill=1] | " + c + " sea [metres deep where you aim=5] | " + c + " sea radius <metres from the planet's centre> | " + c + " why (after fillall: why the ground you aim at got the water it did) | " + c + " surf (the waves breaking on the shore: where, how high, the swash) | " + c + " pour [m^3=200] [m^3/s=5] | " + c + " spring [m^3/s=1] | " + c + " level [metres above the ground=2] [m^3/s=10] | "
                 + c + " drain [radius m=5] | " + c + " map [radius m=32] | " + c + " sink [m^3/s=5] | " + c + " stop | " + c + " clear | " + c + " here | " + c + " region [here [metres=1024, up to 4096]] | " + c + " far [on|off] | " + c + " own [on|off] (the shallows Hydro's by depth) | " + c + " auto [on|off] (planet hydration) | "
                 + c + " under (the underwater look, moon and sound: what is running) | " + c + " audio 0..1 | " + c + " immersion 0..2 | " + c + " motes 0..3 | " + c + " attenuation 0.2..2 | " + c + " scatter 0..2 | " + c + " sight 10..500|auto | " + c + " visualdebug off|foam|lights|probe|refraction|normals|spray | " + c + " fogdebug [0|1|2]. "
                 + "Fill fills the hollow you look at, at once, to just under where it would spill. Pour, spring, level, drain and sink act where you look; an empty region moves to where you aim. On a planet that ships its water (Gaian), the ocean, lakes and rivers come by themselves.";
        }

        static bool Num(string[] a, int k, double def, double lo, double hi, out double v, out string err)
        {
            v = def; err = null;
            if (a.Length <= k) return true;
            if (!double.TryParse(a[k], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v) || v < lo || v > hi)
            { err = "'" + a[k] + "' must be a number from " + lo + " to " + hi; return false; }
            return true;
        }

        /// <summary>Where the player looks: the first thing a physics ray hits, up to 300 m.</summary>
        static string _aimHit = "";
        static bool Aim(out Vector3D at, out string err)
        {
            at = default(Vector3D); err = null; _aimHit = "";
            if (_aimFor.HasValue)
            {   // 2026-10-31: the player's own aim, sent with his command (HydroNet)
                if (double.IsNaN(_aimFor.Value.X)) { err = "look at the ground within 300 m"; return false; }
                at = _aimFor.Value; _aimHit = "(the player's aim, sent with the command)"; return true;
            }
            var cam = MyAPIGateway.Session != null ? MyAPIGateway.Session.Camera : null;
            if (cam == null) { err = "no camera"; return false; }
            Vector3D from = cam.WorldMatrix.Translation, fwd = cam.WorldMatrix.Forward, to = from + fwd * 300;
            IHitInfo hit = null;
            // Past the player's own body (0.1.1's log: "pour 1: the aim ray hit MyCharacter" -- the third-person
            // camera looks through the character, and the pour landed at the player's feet).
            var me = MyAPIGateway.Session.ControlledObject != null ? MyAPIGateway.Session.ControlledObject.Entity : null;
            for (int tries = 0; tries < 4; tries++)
            {
                if (!MyAPIGateway.Physics.CastRay(from, to, out hit) || hit == null) { err = "look at the ground within 300 m"; return false; }
                var he = hit.HitEntity;
                bool mine = he != null && me != null && (he == me || he.GetTopMostParent() == me.GetTopMostParent());
                if (!mine) break;
                from = hit.Position + fwd * 0.6;
                if (tries == 3) { err = "only your own character is in the way -- look at the ground"; return false; }
            }
            at = hit.Position;
            _aimHit = hit.HitEntity != null ? hit.HitEntity.GetType().Name : "nothing named";
            return true;
        }

        /// <summary>Log what the aim ray hit and how high that is over the ground read in that column.</summary>
        static void LogAim(string what, Region R, double i, double j)
        {
            string over = "";
            if (R != null && R.Ready)
            {
                int ci = (int)Math.Floor(i), cj = (int)Math.Floor(j); double x, y, h;
                Vector3D at; string e;
                if (Aim(out at, out e) && R.ToGrid(at, out x, out y, out h) && ci >= 0 && cj >= 0 && ci < R.N && cj < R.N)
                    over = ", " + (h - R.Basin.Bed[R.Basin.Index(ci, cj)]).ToString("+0.00;-0.00") + " m over the ground read in column " + ci + "," + cj;
            }
            Log.Line(what + ": the aim ray hit " + _aimHit + over);
        }

        /// <summary>The region the aimed point is in, creating one there if there is none.</summary>
        internal static Region RegionAt(Vector3D at, out double i, out double j, out string err)
        {
            i = j = 0; err = null;
            var R = HydroSession.Region;
            if (R == null)
            {
                var planet = MyGamePruningStructure.GetClosestPlanet(at);
                if (planet == null) { err = "no planet here"; return null; }
                R = new Region(planet, at, HydroSession.Size, HydroSession.Cell);
                HydroSession.Region = R;
                R.Watch();
                Log.Line("water region created on " + (planet.Generator != null ? planet.Generator.Id.SubtypeName : "?") + ": " + R.Describe());
            }
            double h;
            if (!R.ToGrid(at, out i, out j, out h) || i < 0 || j < 0 || i >= R.N || j >= R.N)
            {
                // 0.3.2: an EMPTY region moves itself to where you aim (no water is thrown away by it); one that
                // holds water or a source stays, and says so.
                if (R.Basin.Held == 0 && HydroSession.Sources.Count == 0)
                {
                    HydroSession.Clear("moved to where you aim (it was empty)");   // at the size chosen for new regions
                    return RegionAt(at, out i, out j, out err);
                }
                err = "that is outside the water region (a " + (R.N * R.Dx).ToString("0") + " m square) and the region still holds water; " + Brand.Command + " clear, then aim again (an empty region moves to where you aim)"; return null;
            }
            R.RequestAround((int)i, (int)j, 1);   // the ground where you aim is read first
            return R;
        }

        static string Pour(string[] a)
        {
            double vol, rate; string err; Vector3D at;
            if (!Num(a, 1, 200, 0.001, 1e7, out vol, out err) || !Num(a, 2, 5, 0.001, 10000, out rate, out err)) return err;
            if (!Aim(out at, out err)) return err;
            double i, j; var R = RegionAt(at, out i, out j, out err); if (R == null) return err;
            var s = HydroSession.Add(new Source { Kind = "pour", I = i, J = j, Radius = 1.5, Rate = rate, Remaining = vol });
            LogAim("pour " + s.Id, R, i, j);
            return "pouring " + vol.ToString("0.###") + " m^3 at " + rate.ToString("0.###") + " m^3/s where you look (source " + s.Id + ")" + (R.TileRead((int)i, (int)j) ? "" : " -- the ground there is read first, the water follows");
        }

        /// <summary>Fill the hollow you aim at, at once, to a margin under where it spills (0.4.0).</summary>
        static string FillAllCmd(string[] a)
        {
            double margin; string err, busy;
            if (!Num(a, 1, Fill.DefaultMargin, 0, 50, out margin, out err)) return err;
            if (HydroSession.Busy(out busy)) return busy;
            var R = HydroSession.Region;
            if (R == null)
            {
                Vector3D at; if (!Aim(out at, out err)) return err;
                double i, j; R = RegionAt(at, out i, out j, out err); if (R == null) return err;
            }
            return HydroSession.StartFillAll(R, margin);
        }

        /// <summary>Why the ground you aim at holds the water it does after a fill all (0.6.1 probe).</summary>
        static string WhyCmd()
        {
            var fa = HydroSession.LastFillAll; string err; Vector3D at;
            if (fa == null) return "run " + Brand.Command + " fillall first (this tells you why each place got the water it did)";
            if (!Aim(out at, out err)) return err;
            double i, j; var R = RegionAt(at, out i, out j, out err); if (R == null) return err;
            string why = fa.Why(R.Basin.Index((int)i, (int)j), R.Dx);
            Log.Line("why: " + why);
            return why;
        }

        static string SeaCmd(string[] a)
        {
            double above; string err, busy; Vector3D at;
            if (a.Length > 1 && (a[1] == "radius" || a[1] == "r"))
            {
                double radius;
                if (a.Length < 3 || !double.TryParse(a[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out radius) || !(radius > 1000))
                    return "sea radius <metres from the planet's centre> -- every sea's reply gives its radius; " + Brand.Command + " here gives yours";
                if (HydroSession.Busy(out busy)) return busy;
                if (!Aim(out at, out err)) return err;
                double i0, j0; var R0 = RegionAt(at, out i0, out j0, out err); if (R0 == null) return err;
                LogAim("sea", R0, i0, j0);
                return HydroSession.StartSeaAt(R0, R0.Basin.Index((int)i0, (int)j0), radius);
            }
            if (!Num(a, 1, 5, 0.05, 2000, out above, out err)) return err;
            if (HydroSession.Busy(out busy)) return busy;
            if (!Aim(out at, out err)) return err;
            double i, j; var R = RegionAt(at, out i, out j, out err); if (R == null) return err;
            LogAim("sea", R, i, j);
            return HydroSession.StartSea(R, R.Basin.Index((int)i, (int)j), above);
        }

        static string FillCmd(string[] a)
        {
            double margin; string err, busy; Vector3D at;
            if (!Num(a, 1, Fill.DefaultMargin, 0, 50, out margin, out err)) return err;
            if (HydroSession.Busy(out busy)) return busy;
            if (!Aim(out at, out err)) return err;
            double i, j; var R = RegionAt(at, out i, out j, out err); if (R == null) return err;
            LogAim("fill", R, i, j);
            return HydroSession.StartFill(R, R.Basin.Index((int)i, (int)j), margin);
        }

        static string Spring(string[] a)
        {
            double rate; string err; Vector3D at;
            if (!Num(a, 1, 1, 0.001, 10000, out rate, out err)) return err;
            if (!Aim(out at, out err)) return err;
            double i, j; var R = RegionAt(at, out i, out j, out err); if (R == null) return err;
            var s = HydroSession.Add(new Source { Kind = "spring", I = i, J = j, Radius = 1.5, Rate = rate });
            LogAim("spring " + s.Id, R, i, j);
            return "spring " + s.Id + ": " + rate.ToString("0.###") + " m^3/s until " + Brand.Command + " stop";
        }

        static string Level(string[] a)
        {
            double above, rate; string err; Vector3D at;
            if (!Num(a, 1, 2, -50, 200, out above, out err) || !Num(a, 2, 10, 0.001, 10000, out rate, out err)) return err;
            if (!Aim(out at, out err)) return err;
            double i, j; var R = RegionAt(at, out i, out j, out err); if (R == null) return err;
            double ground; double x, y; R.ToGrid(at, out x, out y, out ground);
            var s = HydroSession.Add(new Source { Kind = "level", I = i, J = j, Radius = 3, Rate = rate, Target = ground + above });
            LogAim("level " + s.Id, R, i, j);
            return "level source " + s.Id + ": holds the water " + above.ToString("0.##") + " m above the ground where you look, filling at up to " + rate.ToString("0.###") + " m^3/s";
        }

        static string Drain(string[] a)
        {
            double radius; string err; Vector3D at;
            if (!Num(a, 1, 5, 0.5, 128, out radius, out err)) return err;
            if (!Aim(out at, out err)) return err;
            var R = HydroSession.Region; if (R == null || !R.Ready) return "no water yet";
            double i, j, h; if (!R.ToGrid(at, out i, out j, out h)) return "that is not over the water region";
            long got = Source.DrainAll(R.Basin, i, j, radius);
            return "drained " + (got * Basin.Tick * R.Basin.Area).ToString("0.000") + " m^3 within " + radius.ToString("0.#") + " m of where you look; " + HydroSession.Ledger();
        }

        static string Sink(string[] a)
        {
            double rate; string err; Vector3D at;
            if (!Num(a, 1, 5, 0.001, 10000, out rate, out err)) return err;
            if (!Aim(out at, out err)) return err;
            double i, j; var R = RegionAt(at, out i, out j, out err); if (R == null) return err;
            var s = HydroSession.Add(new Source { Kind = "drain", I = i, J = j, Radius = 2, Rate = -rate });
            return "sink " + s.Id + ": takes up to " + rate.ToString("0.###") + " m^3/s where you look until " + Brand.Command + " stop";
        }

        static string ClearAll()
        {
            var R = HydroSession.Region; if (R == null) return "no water";
            HydroSession.Sources.Clear();
            var b = R.Basin; long got = 0;
            for (int c = 0; c < b.D.Length; c++) got += -b.Change(c, -b.D[c]);
            for (int c = 0; c < b.U.Length; c++) { b.U[c] = 0; b.V[c] = 0; }
            HydroSession.ForgetBanks();      // drained by hand: the ground is not left wet
            return "all water drained (" + (got * Basin.Tick * b.Area).ToString("0.000") + " m^3) and every source stopped; " + HydroSession.Ledger();
        }

        static string RegionCmd(string[] a)
        {
            var R = HydroSession.Region;
            if (a.Length > 1 && a[1].Equals("here", StringComparison.OrdinalIgnoreCase))
            {
                if (R != null && R.Ready && R.Basin.Held > 0) return "the region still holds " + R.Basin.VolumeM3.ToString("0.0") + " m^3; " + Brand.Command + " clear first, so no water is thrown away by moving it";
                if (a.Length > 2)
                {
                    double metres; string nerr;
                    if (!Num(a, 2, 1024, 64, 4096, out metres, out nerr)) return nerr;
                    int n; double cell; HydroSession.Pick(metres, out n, out cell);
                    HydroSession.Size = n; HydroSession.Cell = cell;
                }
                HydroSession.Clear(Brand.Command + " region here");
                var ctl = MyAPIGateway.Session != null ? MyAPIGateway.Session.ControlledObject : null;
                Vector3D me;
                if (_posFor.HasValue && !double.IsNaN(_posFor.Value.X)) me = _posFor.Value;   // 2026-10-31: the player's, sent with his command
                else if (ctl == null || ctl.Entity == null) return "no player position"; else me = ctl.Entity.GetPosition();
                double i, j; string err; var nr = RegionAt(me, out i, out j, out err);
                return nr == null ? err : "new water region centred on you: " + nr.Describe();
            }
            return R == null ? "no water region yet" : R.Describe();
        }

        static string Here()
        {
            var R = HydroSession.Region;
            if (R == null || !R.Ready) return "no water region here yet";
            var ctl = MyAPIGateway.Session != null ? MyAPIGateway.Session.ControlledObject : null;
            if (ctl == null || ctl.Entity == null) return "no player position";
            Vector3D p = ctl.Entity.GetPosition();
            int i, j; double h;
            if (!R.Cell(p, out i, out j, out h)) return "you are outside the water region";
            var b = R.Basin; int c = b.Index(i, j);
            double ux, uz; b.Velocity(i, j, out ux, out uz);
            double depth = b.Depth(c), surf = b.Surface(c);
            string w = depth * 1000 >= 2 ? "water " + depth.ToString("0.000") + " m deep here, its surface " + (surf - h).ToString("+0.00;-0.00") + " m from your position, flowing " + Math.Sqrt(ux * ux + uz * uz).ToString("0.00") + " m/s"
                                         : "dry here";
            string sw = Swim.Here(ctl.Entity as Sandbox.Game.Entities.Character.MyCharacter);
            return w + (sw != null ? "; " + sw : "") + "; the ground read under you is " + (h - b.Bed[c]).ToString("+0.000;-0.000") + " m from your position (column " + i + "," + j + "); your feet are " + (R.R0 + h).ToString("0.00") + " m from the planet's centre and the ground under you " + (R.R0 + b.Bed[c]).ToString("0.00") + " m (for " + Brand.Command + " sea radius); " + HydroSession.Ledger();
        }

        /// <summary>THE PROBE FOR WHAT THE WATER SEES. Around you, every column: the ground the water was
        /// given (the voxel read), the water on it, and what a physics ray coming straight down from 40 m
        /// above actually hits first -- its height over that ground and the type of thing it hit. Trees,
        /// grids and anything else that is not voxel show up as hits above the ground read; a wrong ground
        /// read shows up as voxel hits that disagree with it. Written to a CSV next to the log.</summary>
        static string Map(string[] a)
        {
            double rad; string err;
            if (!Num(a, 1, 32, 4, 96, out rad, out err)) return err;
            var R = HydroSession.Region;
            if (R == null || !R.Ready) return "no water region here yet";
            var ctl = MyAPIGateway.Session != null ? MyAPIGateway.Session.ControlledObject : null;
            if (ctl == null || ctl.Entity == null) return "no player position";
            Vector3D p = ctl.Entity.GetPosition();
            int pi, pj; double ph;
            if (!R.Cell(p, out pi, out pj, out ph)) return "you are outside the water region";
            var b = R.Basin; int n = (int)rad;
            string path = System.IO.Path.Combine(Log.Folder, "map-" + DateTime.Now.ToString("HHmmss") + ".csv");
            int rows = 0, above = 0, voxelOff = 0;
            var types = new System.Collections.Generic.Dictionary<string, int>();
            using (var w = new System.IO.StreamWriter(path))
            {
                w.WriteLine("# Hopeless Hydro " + Version + " map around column " + pi + "," + pj + "; player height over the ground read " + (ph - b.Bed[b.Index(pi, pj)]).ToString("0.000") + " m; reference radius " + R.R0.ToString("0.000"));
                w.WriteLine("i,j,bed,depth,surface,ray_hit_over_bed,hit_type,ux,uz");
                for (int j = Math.Max(0, pj - n); j <= Math.Min(b.N - 1, pj + n); j++)
                    for (int i = Math.Max(0, pi - n); i <= Math.Min(b.N - 1, pi + n); i++)
                    {
                        int c = b.Index(i, j);
                        Vector3D dir = R.CellDir(i, j);
                        double bed = b.Bed[c];
                        Vector3D co = R.CellOrigin(i, j), from = co + dir * (R.R0 + bed + 40), to = co + dir * (R.R0 + bed - 3);
                        IHitInfo hit; string type = "none"; string over = "";
                        if (MyAPIGateway.Physics.CastRay(from, to, out hit) && hit != null)
                        {
                            type = hit.HitEntity != null ? hit.HitEntity.GetType().Name : "unnamed";
                            double hh = (hit.Position - co).Length() - R.R0 - bed;
                            over = hh.ToString("0.000");
                            if (hh > 0.5) above++;
                            if (type.IndexOf("Planet", StringComparison.OrdinalIgnoreCase) >= 0 || type.IndexOf("Voxel", StringComparison.OrdinalIgnoreCase) >= 0)
                            { if (Math.Abs(hh) > 0.5) voxelOff++; }
                        }
                        int t; types.TryGetValue(type, out t); types[type] = t + 1;
                        double ux, uz; b.Velocity(i, j, out ux, out uz);
                        w.WriteLine(i + "," + j + "," + bed.ToString("0.000") + "," + b.Depth(c).ToString("0.0000") + "," + b.Surface(c).ToString("0.000") + "," + over + "," + type + "," + ux.ToString("0.000") + "," + uz.ToString("0.000"));
                        rows++;
                    }
            }
            var sb = new System.Text.StringBuilder();
            foreach (var kv in types) sb.Append(kv.Key).Append(' ').Append(kv.Value).Append("; ");
            Log.Line("map written: " + path + " -- " + rows + " columns; ray hit types: " + sb + above + " columns hit something more than 0.5 m over the ground read, " + voxelOff + " voxel hits more than 0.5 m off it");
            return "map of " + rows + " columns written next to the log (" + above + " columns have something standing more than 0.5 m over the ground the water sees -- trees, grids, rocks; " + voxelOff + " voxel hits disagree with the ground read by more than 0.5 m)";
        }
    }
}

