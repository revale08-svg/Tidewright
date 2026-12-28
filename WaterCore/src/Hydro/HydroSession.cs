// THE WATER IN THE GAME: one region of simulated water, stepped with the game and drawn every frame.
//
// 60 times a game second (UpdateBeforeSimulation, which stops when the game pauses): new beds from dug or
// filled ground are applied, every source runs, the water moves one step (Basin.Step, split for
// stability). Every 10 s while there is water, one status line goes to the log -- volume, the ledger
// (which must balance to the tick), cost, speed, depth -- so a run can be judged from the log alone.
//
// 0.2.0: the ground is read tile by tile where the water needs it (Region), and the water is saved with the
// world (SaveData -> Persist) and put back when the world loads (once the world is ready).
//
// Drawing (0.1.0 is a DEBUG SURFACE, not the finished look): a sheet over the wet columns, through their
// corners. A corner's height is the mean surface of the wet columns touching it, so at the shore the
// sheet runs on flat into the bank and the ground's own depth hides it where the bank rises -- the
// shoreline is drawn by the depth test, exactly where water meets ground (Cities: Skylines 1 draws its
// shore the same way; technique only). Colour: clear and pale where shallow, blue where deep, whiter
// where it runs fast. Triangle billboards in the stock "Square" material, at most MaxTriangles a frame;
// a large wet area is drawn at 2, 4 or 8 columns per quad so the count stays inside that.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using Sandbox.Game.GameSystems;
using Sandbox.ModAPI;
using VRage.Game;
using VRage.Game.Components;
using VRage.Utils;
using VRageMath;
using VRageRender;
using HopelessWorlds;

namespace HopelessHydro
{
    [MySessionComponentDescriptor(MyUpdateOrder.BeforeSimulation)]
    public class HydroSession : MySessionComponentBase
    {
        // THE REGION'S SIZE (0.3.2). The work is only over the water (Basin's active blocks), so a large region
        // costs memory, not time, where it is dry: 93 MB for 1024 x 1024 columns, measured (test/SparseCheck).
        // The default is 1024 columns of 1 m (a 1 km square). "/hydro region here <metres>" picks the side: up to
        // 1024 m the columns stay 1 m; beyond it they widen (2 m for 2 km, 4 m for 4 km) so the memory stays
        // that of 1024 x 1024.
        internal const int MaxColumns = 1024;
        internal static int Size = 1024;          // columns per side, for the next region
        internal static double Cell = 1.0;        // metres per column, for the next region

        /// <summary>Columns and their width for a square of 'metres' a side (a multiple of 32 columns).</summary>
        internal static void Pick(double metres, out int n, out double cell)
        {
            cell = Math.Max(1.0, Math.Ceiling(metres / MaxColumns));
            n = (int)Math.Ceiling(metres / cell / 32.0) * 32;
            n = Math.Max(64, Math.Min(MaxColumns, n));
        }
        internal const int MaxTriangles = 12000;
        internal const double Dt = 1.0 / 60.0;

        internal static volatile bool Running;
        internal static string Fault;
        internal static Region Region;
        internal static readonly List<Source> Sources = new List<Source>();
        static int _nextSource = 1;

        // Readouts.
        internal static long Updates;
        internal static double StepMsSum, StepMsMax; internal static int StepN;
        internal static int LastTriangles, LastStride, BudgetHits;
        internal static double DrawMs;
        internal static string LedgerProblem;
        static bool _gravitySet, _controlLogged, _restoreTried, _restoreFailed;
        static int _controlTries;

        public override void LoadData()
        {
            Running = true; Fault = null; Updates = 0; _restoreTried = false; _restoreFailed = false;
            if (Net.Dedicated) { Log.Line("water session: on a dedicated server -- the rivers' region round the players, nothing drawn"); return; }   // 2026-10-29 (Torch)
            RenderHook.RequestTransparent(Look.MaterialName, Look.Material);
            RenderHook.RequestTransparent(Look.MethaneMaterialName, () => Look.MethaneMaterial(MoonLight.Code));   // 2026-10-21
            RenderHook.RequestTransparent(Look.BloomMaterialName, () => Look.BloomMaterial(MoonLight.Code));       // 2026-10-21: the bloom
            Log.Line("water session: on -- regions of " + Size + " x " + Size + " columns of " + Cell + " m (" + Brand.Command + " region here <metres> for another size), stepped 60 times a game second, drawn with the water shader (" + Pixels.Status() + "; plain debug colours until it is active), at most " + MaxTriangles + " triangles");
        }

        protected override void UnloadData()
        {
            Cells3DGame.Stop();   // 2026-11-13 the 3D water worker
            Join();
            try { Clear("the session ended"); } catch (Exception ex) { Log.Line("unload threw: " + ex); }
            try { if (!Net.Dedicated) { ClearFog(); StopAudio(); } Swim.SessionEnding(); Splash.Clear(); HydrationDriver.Forget(); FarWaterLayer.Forget(); } catch { }
            _restoreFailed = false;
            Running = false;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static void StopAudio() { WaterAudio.Stop(); }

        internal static void Clear(string why)
        {
            if (Region != null)
            {
                Log.Line("water region removed (" + why + "): " + Ledger());
                try { Region.Unwatch(); } catch { }
            }
            Region = null; ForgetBanks(); Wake.Clear(); Sources.Clear(); Filling = null; FillingAll = null; LastFillAll = null; Seaing = null; _gravitySet = false; _controlLogged = false; _controlTries = 0;
            StepMsSum = 0; StepMsMax = 0; StepN = 0; LedgerProblem = null;
            HydroWeather.Field = new SwellField();               // 0.9.2: the wave field belonged to that region
        }

        void Trip(string where, Exception ex)
        {
            if (Fault != null) return;
            Fault = where + ": " + ex.Message;
            Log.Line("water STOPPED for this run -- " + where + " threw " + ex);
            Plugin.Say("the water simulation stopped for this run -- the log says why: " + Log.Path_);
        }

        // ------------------------------------------------------------------ the step

        // 0.9.1, THE OWNER: "performance is horrible. this is unplayible at the moment because the sim speed it too slow".
        // The 0.9.0 log: a step of an ocean region (500,000 wet columns) took 56-61 ms ON THE GAME THREAD, every update --
        // the game ran at about a third of its speed. Now the water steps on a worker: the game thread reads the ground,
        // hands the step over and goes on; if the last step is not finished it does not wait, the water simply takes
        // its next step later (its own clock, Time, then runs slower than the game's, and the status line says how
        // much). Whatever changes the water from the game thread (a command, a save, a new region) first waits for the
        // step in hand (Join). The draw rebuilds its mesh only between steps and otherwise draws the last one.
        internal static bool Async = true;
        static System.Threading.Tasks.Task _job;
        internal static long Skipped, Launched;
        internal static bool Stepping { get { var j = _job; return j != null && !j.IsCompleted; } }

        /// <summary>Wait for the step in hand (game thread, before anything changes the water).</summary>
        internal static void Join()
        {
            var j = _job;
            if (j == null) return;
            try { j.Wait(); } catch { }
        }

        public override void UpdateBeforeSimulation()
        {
            FrameProbe.Tick();                                   // 2026-10-26: the whole game tick, and this plugin's share of it
            long t0 = FrameProbe.Now(); long a0 = FrameProbe.Alloc();
            try { UpdateInner(); } finally { FrameProbe.Add("update", t0, a0); }
        }
        void UpdateInner()
        {
            if (Fault != null) return;
            try
            {
                var camE = MyAPIGateway.Session != null ? MyAPIGateway.Session.Camera : null;
                if (camE != null) { Partner.DrawEye = camE.WorldMatrix.Translation; Partner.DrawEyeSet = true; }
            }
            catch (Exception) { Partner.DrawEyeSet = false; }
            Toxic.Update();                                    // 2026-10-21: the bloom's harm (server, every 100 ticks; Toxic.cs)
            if (Net.Dedicated) ServerDrawWork();               // 2026-10-29 (Torch): what Draw does that is not drawing (a server has no Draw)
            if (_job != null)
            {
                if (!_job.IsCompleted) { Skipped++; return; }          // still stepping: the game does not wait for it
                var done = _job; _job = null;
                if (done.Exception != null) { var ex = done.Exception.InnerException ?? done.Exception; Trip("the water step", ex); return; }
            }
            try
            {
                if (!_restoreTried && Sandbox.Game.World.MySession.Static != null && Sandbox.Game.World.MySession.Static.Ready)
                {
                    _restoreTried = true;
                    if (Sandbox.Game.Multiplayer.Sync.IsServer) Restore();      // a player's machine has no save of the server's world
                }
            }
            catch (Exception ex) { _restoreFailed = true; Log.Line("restoring the saved water threw: " + ex); }
            if (_restoreTried && !HydrationDriver.Off && !_restoreFailed && Net.SimAllowed)
            {
                try { HydrationDriver.Update(); }
                catch (Exception ex) { HydrationDriver.Off = true; Log.Line("hydration threw (turned off for this run; the water already placed stays): " + ex); Plugin.Say("planet hydration stopped -- the log says why"); }
            }
            var R = Region;
            if (R == null) return;
            try
            {
                if (R.ReadError != null) { if (!_readFailLogged) { _readFailLogged = true; Log.Line("ground read FAILED: " + R.ReadError); Plugin.Say("reading the ground failed -- see the log"); } }
                var b = R.Basin;
                if (!_gravitySet)
                {
                    _gravitySet = true;
                    double g = MyGravityProviderSystem.CalculateNaturalGravityInPoint(R.Origin).Length();
                    if (g > 0.01) b.G = g;
                    Log.Line("gravity at the region: " + b.G.ToString("0.000") + " m/s^2 (the planet's own, at the anchor)");
                }
                if (!_controlLogged && Updates % 60 == 0) _controlLogged = LogControl(R, ++_controlTries >= 30);

                int got = R.Service(Sources);                       // the ground: game thread (voxel reads)
                if (got > 0 && R.TilesRead <= 9 && !R.LastWasReread) Log.Line("ground: " + R.Describe());
                try { Wake.Step(); } catch (Exception ex) { Log.Line("the ripples threw (turned off): " + ex); Wake.Clear(); RipplesOff = true; }
                IceDriver.Update(R, Time);                          // 2026-10-21: the ice grows and melts with the place's climate and the day
                // The sponge (0.9.1): the player's column, and the sea level if hydration put an ocean in.
                double sea = HydrationDriver.SeaLevelFor(R); int pi = -1, pj = -1;
                double[] lakeFetch; double[] lakes = HydrationDriver.LakeLevelsFor(R, out lakeFetch);   // 0.9.2: the lakes are sponged as the sea is
                // 0.9.2: the weather on the water -- the swell's shape from the biggest body here, the rain and its runoff
                // 0.18.0 (2026-10-23): the open sea's wind is its latitude's (worlds/SeaWind: the storm belts always rough, the owner's
                // choice); the weather may raise it, never lower it. Lakes and rivers keep the weather's.
                double uSea = R.Water != null && R.Water.SeaKind == Liquids.WaterKind && !HydroWeather.Off ? SeaWind.WithWeather(R.Up, HydroWeather.U10) : HydroWeather.U10;
                var wx = new WeatherStep { U = HydroWeather.U10, USea = uSea, RainMmH = HydroWeather.Off ? 0 : HydroWeather.RainMmH, Runoff = HydroWeather.Off ? 1 : HydroWeather.Runoff, LakeFetch = lakeFetch };
                {
                    double fetch = !double.IsNaN(sea) ? WeatherModel.SeaFetch : 0;
                    foreach (double f in lakeFetch) fetch = Math.Max(fetch, f);
                    Vector3 w = HydroWeather.Wind((Vector3)R.Up);
                    double head = Math.Atan2(Vector3.Dot(w, (Vector3)R.E2), Vector3.Dot(w, (Vector3)R.E1));
                    if (!HydroWeather.Off) HydroWeather.Swell.Configure(!double.IsNaN(sea) ? uSea : HydroWeather.U10, head, fetch, b.G); else HydroWeather.Swell.On = false;
                    // 0.11.0 the surf: solved on its own worker from a copy of the basin (still here: no step is running)
                    try
                    {
                        var camS = MyAPIGateway.Session != null ? MyAPIGateway.Session.Camera : null;
                        double sgi = R.N * 0.5, sgj = R.N * 0.5, sgh;
                        if (camS != null && !R.ToGrid(camS.WorldMatrix.Translation, out sgi, out sgj, out sgh)) { sgi = R.N * 0.5; sgj = R.N * 0.5; }
                        // 2026-10-29 (Torch; the efficiency check): a server draws no surf, and in multiplayer nothing rides it (WaterAt): its
                        // solver (a worker) is not run there
                        if (!Net.Dedicated) SurfDriver.Tick(R, HydroWeather.Off ? double.NaN : sea, HydroWeather.Swell, HydroWeather.Now, head, sgi, sgj);
                    }
                    catch (Exception ex) { Log.Line("the surf threw (turned off): " + ex); SurfDriver.Off = true; }
                }
                var ctl = MyAPIGateway.Session != null && MyAPIGateway.Session.ControlledObject != null ? MyAPIGateway.Session.ControlledObject.Entity : null;
                if (ctl != null) { double h; if (!R.Cell(ctl.GetPosition(), out pi, out pj, out h)) { pi = -1; pj = -1; } }
                // stage 3 step 4: where Hopeless Water draws and swims the player's water, Hydro keeps no sea awake round them --
                // its open sea all sleeps (the sponge), the coast's shallows and the river mouths stay simulated as before
                if (pi >= 0 && WaterHas(R, pi, pj)) { pi = -1; pj = -1; PlayerInWaters++; }
                Launched++;
                if (Async) _job = System.Threading.Tasks.Task.Run(() => StepWork(R, sea, lakes, pi, pj, wx));
                else StepWork(R, sea, lakes, pi, pj, wx);
            }
            catch (Exception ex) { Trip("the water step", ex); }
        }

        /// <summary>One step of the water, everything that touches the basin and nothing that touches the game:
        /// fills, sources, the step, the sponge, the wet banks, the status line. On the worker (or inline).</summary>
        /// <summary>0.9.2: what the worker needs of the weather for one step (read on the game thread).</summary>
        internal struct WeatherStep { public double U, USea, RainMmH, Runoff; public double[] LakeFetch; }

        /// <summary>CHOSEN (0.9.2): the planet's own river sources that the rain's runoff scales. A command's pour,
        /// spring or drain is the player's and keeps its rate; the level holders take what comes, so they scale too.</summary>
        internal static bool Runs(Source s) { return Source.RunsOff(s.Kind); }

        static void StepWork(Region R, double sea, double[] lakes, int pi, int pj, WeatherStep wx)
        {
            var b = R.Basin;
            StepFill(R);
            // 0.10.1: while a sea or lake is going in, the region does not step (Sea.HoldsTheWater): no dam break at
            // every slice. The water's clock waits with it.
            if (StepBig(R)) { HeldSteps++; return; }
            // 0.9.2 the rain: on the water it falls on, and through the rivers (their sources x the runoff)
            if (wx.RainMmH > 0) RainM3 += b.Rain(wx.RainMmH / 1000.0 / 3600.0 * Dt) * Basin.Tick * b.Area;
            for (int k = Sources.Count - 1; k >= 0; k--)
            {
                var s = Sources[k];
                s.Scale = Runs(s) ? wx.Runoff : 1;
                double before = s.Delivered;
                s.Apply(b, Dt);
                if (s.Scale > 1 && s.Rate > 0) RunoffExtraM3 += (s.Delivered - before) * (1 - 1 / s.Scale);
                if (s.Done) { Log.Line("source " + s.Id + " (" + s.Kind + ") finished: " + s.Delivered.ToString("0.00") + " m^3 delivered" + (s.Kind == "hyd channel" ? " -- PREFILL PROBE: " + s.ColumnsFilled + " channel columns filled to Manning depth, " + s.ColumnsAlreadyWet + " already as deep, " + s.ColumnsUnderBody + " left dry under Water's sea or lakes" : "")); Sources.RemoveAt(k); }
            }
            b.Step(Dt, 8);
            Updates++;
            if (Updates % 3600 == 0) { foreach (var s in Sources) if (s.Net != null) LogLine(s.Net.Describe()); LogLine(HopelessWater.GpuStream.Describe()); }   // 2026-11-11 the streams' probe, once a minute
            // 0.9.2 each column's wave height, every FieldEvery steps (the swell is laid on the mesh every frame from it)
            if (Updates % HydroWeather.FieldEvery == 0)
            {
                // 0.10.1: computed whether or not there is a swell -- every wet column's surface wind comes from it too
                try { HydroWeather.Field.Compute(b, wx.U, HydroWeather.Swell, sea, lakes, wx.LakeFetch, wx.USea); }
                catch (Exception ex) { Log.Line("the wave field threw (the swell is off): " + ex); HydroWeather.Off = true; HydroWeather.Field.Hs = null; }
            }
            if (Updates % SpongeEvery == 0)
            {
                int sp = 0;
                if (!double.IsNaN(sea)) sp += b.Sponge(sea, SpongeDepth, SpongeTol, SpongeSpeed, pi, pj, SpongeKeep);
                if (lakes != null) foreach (double lv in lakes) { int n = b.Sponge(lv, SpongeDepth, SpongeTol, SpongeSpeed, pi, pj, SpongeKeep); sp += n; SpongeLakeBlocks += n; }
                SpongeLast = sp; SpongeLakeLevels = lakes != null ? lakes.Length : 0;
            }
            try
            {
                lock (_bankLock)
                {
                    if (!ReferenceEquals(_bankRegion, R)) { Banks = new WetBank(b.N); Banks.Seed(b, SurfaceMesh.DrawMin); _bankRegion = R; }
                    Banks.Update(b, Time, SurfaceMesh.DrawMin);
                }
            }
            catch (Exception ex) { Log.Line("the wet banks threw (turned off): " + ex); Banks = null; _bankRegion = null; BanksOff = true; }
            StepMsSum += b.LastMs; StepN++; if (b.LastMs > StepMsMax) StepMsMax = b.LastMs;
            if (Updates % 600 == 0 && (b.WetColumns > 0 || Sources.Count > 0))
            {
                string le = b.LedgerError();
                if (le != null && LedgerProblem == null) { LedgerProblem = le; Plugin.Say("WATER LEDGER DOES NOT BALANCE -- see the log"); }
                Log.Line("status: " + Status() + (le != null ? " -- LEDGER: " + le : ""));
                StepMsSum = 0; StepMsMax = 0; StepN = 0;
            }
        }

        // The sponge (0.9.1): open sea at least SpongeDepth deep, within SpongeTol of the sea level and slower than
        // SpongeSpeed everywhere in a block, farther than SpongeKeep columns from the player, is put back exactly level
        // (booked in the ledger like any source) and asleep -- the still ocean costs nothing; the coast, the rivers and
        // the water around the player keep stepping. Waves running out to sea are taken up where it begins. CHOSEN.
        internal const int SpongeEvery = 10;
        internal const double SpongeDepth = 3.0, SpongeTol = 0.02, SpongeSpeed = 0.05;
        internal const int SpongeKeep = 48;
        internal static int SpongeLast, SpongeLakeLevels; internal static long SpongeLakeBlocks;
        internal static double RainM3, RunoffExtraM3;
        internal static bool FlowLookOff;                       // 0.9.2: the river's moving look (FlowLook) -- on           // 0.9.2: m^3 the rain put on the water, and the runoff added to the rivers
        static readonly object _bankLock = new object();

        static bool _readFailLogged;

        /// <summary>The control for the ground read: where the player stands against the bed under them, once
        /// the player's column has been read. True when logged (or given up).</summary>
        static bool LogControl(Region R, bool last)
        {
            var ctl = MyAPIGateway.Session != null ? MyAPIGateway.Session.ControlledObject : null;
            if (ctl == null || ctl.Entity == null) { if (last) Log.Line("ground control: no player position"); return last; }
            Vector3D p = ctl.Entity.GetPosition();
            int i, j; double h;
            if (!R.Cell(p, out i, out j, out h)) { if (last) Log.Line("ground control: the player is outside the region"); return last; }
            int c = R.Basin.Index(i, j);
            if (!R.Basin.Known[c]) { if (last) Log.Line("ground control: the ground under the player was not read within 30 s"); return last; }
            Log.Line("ground control: player's position is " + (h - R.Basin.Bed[c]).ToString("+0.000;-0.000") + " m from the bed read under them (column " + i + "," + j + "; standing on the ground, this is where the game puts a character's position relative to the ground)");
            return true;
        }

        // ------------------------------------------------------------------ saved with the world

        /// <summary>2026-10-31: the world's water file is in the save folder (PersistPath; Revale's gap list, must-ship 3).</summary>
        static string WorldFile()
        {
            var s = Sandbox.Game.World.MySession.Static;
            if (s == null || string.IsNullOrEmpty(s.CurrentPath)) return null;
            return PersistPath.InWorld(s.CurrentPath);
        }

        public override void SaveData()
        {
            Join();                                                 // 0.9.1: never save a step half done
            try
            {
                var u = MyAPIGateway.Utilities;
                var R = Region;
                if (PersistPath.ShouldPreserveFailedRestore(_restoreFailed, R != null ? R.PlanetId : 0))
                {
                    Log.Line("world saved: preserving existing saved Hydro water because restore failed on load");
                    return;
                }
                if (u != null)
                {
                    if (R == null || R.PlanetId == 0)
                    {
                        // Emptied, not deleted: an earlier build's file elsewhere in Storage would otherwise be found and bring the water back.
                        var ws = Sandbox.Game.World.MySession.Static;
                        string kept = ws == null ? null : PersistPath.ToRead(ws.CurrentPath, ws.WorldSavePath, Log.Folder);
                        if (kept != null && new System.IO.FileInfo(kept).Length > 0)
                        {
                            using (u.WriteBinaryFileInWorldStorage(PersistPath.FileName, typeof(HydroSession))) { }
                            Log.Line("world saved with no water: world storage " + PersistPath.FileName + " emptied");
                        }
                        return;
                    }
                    var sv = Saved.From(R, Sources);
                    var ses = Sandbox.Game.World.MySession.Static;
                    sv.Note = ses != null ? ses.CurrentPath : string.Empty;
                    byte[] bytes;
                    using (var ms = new System.IO.MemoryStream())
                    {
                        sv.Write(ms);
                        bytes = ms.ToArray();
                    }
                    using (var bw = u.WriteBinaryFileInWorldStorage(PersistPath.FileName, typeof(HydroSession)))
                        bw.Write(bytes);
                    _restoreFailed = false;
                    Log.Line("world saved: the water went to world storage " + PersistPath.FileName + " (" + bytes.Length + " bytes) -- " + Ledger() + ", " + Sources.Count + " source(s)");
                    return;
                }
                string f = WorldFile();
                if (f == null) return;
                if (R == null || R.PlanetId == 0)
                {
                    if (System.IO.File.Exists(f)) { System.IO.File.Delete(f); Log.Line("world saved with no water: " + f + " removed"); }
                    return;
                }
                var svFallback = Saved.From(R, Sources);
                svFallback.Note = Sandbox.Game.World.MySession.Static.CurrentPath;
                string tmp = f + ".writing";
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(f));
                using (var fs = System.IO.File.Create(tmp)) svFallback.Write(fs);
                if (System.IO.File.Exists(f)) System.IO.File.Delete(f);
                System.IO.File.Move(tmp, f);
                _restoreFailed = false;
                Log.Line("world saved: the water went to " + f + " (" + new System.IO.FileInfo(f).Length + " bytes) for " + svFallback.Note + " -- " + Ledger() + ", " + Sources.Count + " source(s)");
            }
            catch (Exception ex) { Log.Line("saving the water threw: " + ex); Plugin.Say("the water could not be saved -- see the log"); }
        }

        static void Restore()
        {
            _restoreFailed = false;
            var ses0 = Sandbox.Game.World.MySession.Static;
            string f = ses0 != null ? PersistPath.ToRead(ses0.CurrentPath, ses0.WorldSavePath, Log.Folder) : null;
            byte[] bytes = f != null ? System.IO.File.ReadAllBytes(f) : null;
            if (bytes == null || bytes.Length == 0) { Log.Line("no saved water for this world"); return; }
            Saved sv;
            string err;
            using (var ms = new System.IO.MemoryStream(bytes))
                sv = Saved.Read(ms, out err);
            var u = MyAPIGateway.Utilities;
            if (sv != null && u != null && !u.FileExistsInWorldStorage(PersistPath.FileName, typeof(HydroSession)))
            {
                try
                {
                    using (var bw = u.WriteBinaryFileInWorldStorage(PersistPath.FileName, typeof(HydroSession)))
                        bw.Write(bytes);
                    Log.Line("saved water: imported " + f + " into this build's world storage");
                }
                catch (Exception ex) { Log.Line("saved water: import into world storage failed (" + ex.Message + ")"); }
            }
            if (sv == null) { _restoreFailed = true; Log.Line("saved water NOT restored: " + err + " (" + f + ")"); Plugin.Say("the saved water could not be read -- see the log"); return; }
            VRage.ModAPI.IMyEntity e;
            if (!MyAPIGateway.Entities.TryGetEntityById(sv.PlanetId, out e) || !(e is Sandbox.Game.Entities.MyPlanet)) { _restoreFailed = true; Log.Line("saved water NOT restored: its planet " + sv.PlanetId + " is not in this world"); return; }
            var R = new Region((Sandbox.Game.Entities.MyPlanet)e, sv.Anchor, sv.N, sv.Dx);   // the size it was saved at
            string bad = sv.Into(R);
            if (bad != null) { _restoreFailed = true; Log.Line("saved water NOT restored: " + bad); return; }
            Region = R;
            R.Watch();
            foreach (var s in sv.Sources) { Sources.Add(s); if (s.Id >= _nextSource) _nextSource = s.Id + 1; }
            Log.Line("saved water restored from " + f + ": " + Ledger() + ", " + Sources.Count + " source(s); its ground is read again tile by tile, and each column's water waits until its ground is read");
        }

        // ------------------------------------------------------------------ filling a hollow (0.4.0)

        internal static Fill Filling;
        internal static FillAll FillingAll, LastFillAll;      // the last finished one, for /hydro why
        internal const double FillAllMs = 4;           // ms of fill-all or sea work per update -- CHOSEN (a frame is 16.7)
        internal static Sea Seaing;
        /// <summary>The sea in progress was started by Hydration: its progress goes to the log, not the chat.</summary>
        internal static bool SeaQuiet;
        static int _allWaits; static System.Diagnostics.Stopwatch _allClock;

        internal static bool Busy(out string what)
        {
            what = Filling != null ? "a fill is still running (" + Filling.Taken + " columns so far)"
                 : FillingAll != null ? "a fill-all is still running (" + (FillingAll.Now == FillAll.State.NeedGround ? "reading the ground, " + FillingAll.Unread + " columns to go" : "flooding") + ")"
                 : Seaing != null ? "a sea is still going in (" + Seaing.Taken + " columns so far)" : null;
            return what != null;
        }

        internal static string StartFillAll(Region R, double margin)
        {
            FillingAll = new FillAll(R.Basin, margin, c => R.TileRead(c % R.N, c / R.N));
            _allWaits = 0; _allClock = System.Diagnostics.Stopwatch.StartNew();
            Log.Line("fill all: started, " + margin.ToString("0.##") + " m under each spill, the whole region (" + R.TilesTotal + " tiles, " + R.TilesRead + " read)");
            return "filling every hollow in the region (" + (R.N * R.Dx).ToString("0") + " m square), " + margin.ToString("0.##") + " m under where each would spill -- reading all the ground first (" + R.TilesRead + " of " + R.TilesTotal + " tiles read)";
        }

        internal static string StartSeaAt(Region R, int seed, double radius)
        {
            double level = radius - R.R0;
            Seaing = Sea.AtLevel(R.Basin, seed, level, c => R.TileRead(c % R.N, c / R.N)); SeaQuiet = false;
            _allWaits = 0; _allClock = System.Diagnostics.Stopwatch.StartNew();
            Log.Line("sea: started at column " + (seed % R.N) + "," + (seed / R.N) + ", at radius " + radius.ToString("0.00") + " m (" + level.ToString("0.00") + " m on this region's reference)");
            return "a sea at " + radius.ToString("0.00") + " m from the planet's centre, over everything lower joined to where you aim -- reading the ground as it spreads";
        }

        /// <summary>A sea at a level on the region's reference, started by Hydration (quiet; a lake uses it too).</summary>
        internal static Sea StartSeaQuiet(Region R, int seed, double level, string what)
        {
            Seaing = Sea.AtLevel(R.Basin, seed, level, c => R.TileRead(c % R.N, c / R.N)); SeaQuiet = true;
            _allWaits = 0; _allClock = System.Diagnostics.Stopwatch.StartNew();
            Log.Line("hydration: " + what + " at column " + (seed % R.N) + "," + (seed / R.N) + ", level " + level.ToString("0.00") + " m on this region's reference (radius " + (R.R0 + level).ToString("0.00") + " m)");
            return Seaing;
        }

        internal static string StartSea(Region R, int seed, double above)
        {
            Seaing = new Sea(R.Basin, seed, above, c => R.TileRead(c % R.N, c / R.N)); SeaQuiet = false;
            _allWaits = 0; _allClock = System.Diagnostics.Stopwatch.StartNew();
            Log.Line("sea: started at column " + (seed % R.N) + "," + (seed / R.N) + ", " + above.ToString("0.##") + " m deep there");
            return "a sea " + above.ToString("0.##") + " m deep where you aim, over everything lower joined to it -- reading the ground as it spreads";
        }

        /// <summary>Each update: a slice of a fill-all or a sea, and the tiles they wait for asked first.</summary>
        internal static long HeldSteps;
        /// <summary>True while a sea is putting its water in (the step is held).</summary>
        static bool StepBig(Region R)
        {
            var fa = FillingAll;
            if (fa != null)
            {
                var st = fa.AdvanceFor(FillAllMs);
                if (st == FillAll.State.NeedGround)
                {
                    _allWaits++;
                    int k = 0; foreach (int c in fa.Wanted(Region.Tile)) { R.RequestTileFirst(c % R.N, c / R.N); if (++k >= 64) break; }
                    if (_allWaits % 600 == 0) Log.Line("fill all: reading the ground, " + R.TilesRead + " of " + R.TilesTotal + " tiles");
                    return false;
                }
                if (st != FillAll.State.Done) return false;
                FillingAll = null; LastFillAll = fa;
                string msg = fa.Lakes == 0
                    ? "fill all: no hollow in this region holds water more than " + fa.Margin.ToString("0.##") + " m under its spill (" + fa.SkippedSmall + " too small, under " + FillAll.MinLakeM2 + " m^2). Hollows open to the region's edge are left: they may be bigger than the region"
                    : "fill all: " + fa.Lakes + " lake(s), " + fa.VolumeM3.ToString("#,0") + " m^3 into " + fa.Filled + " columns (" + (fa.Filled * R.Basin.Area / 1e6).ToString("0.000") + " km^2); biggest " + (fa.BiggestM2 / 1e6).ToString("0.000") + " km^2, deepest " + fa.Deepest.ToString("0.0") + " m; "
                      + fa.SkippedSmall + " puddle(s) under " + FillAll.MinLakeM2 + " m^2 left dry; hollows open to the region's edge are left; " + _allClock.Elapsed.TotalSeconds.ToString("0.0") + " s";
                Log.Line(msg + " | " + Ledger());
                Plugin.Say(msg);
                return false;
            }
            var se = Seaing;
            if (se != null)
            {
                var st = se.AdvanceFor(FillAllMs);
                if (st == Sea.State.NeedGround)
                {
                    _allWaits++;
                    R.RequestTileFirst(se.Wanted % R.N, se.Wanted / R.N);
                    int k = 0; foreach (int c in se.Waiting) { R.RequestTileFirst(c % R.N, c / R.N); if (++k > 4096) break; }
                    if (_allWaits % 600 == 0 && !SeaQuiet) Log.Line("sea: " + se.Taken + " columns so far, reading the ground around it");
                    return false;
                }
                if (st == Sea.State.Failed) { Log.Line("sea FAILED" + (SeaQuiet ? " (hydration)" : "") + ": " + se.Error); if (!SeaQuiet) Plugin.Say("sea: " + se.Error); Seaing = null; return false; }
                if (st != Sea.State.Done) return se.HoldsTheWater;
                Seaing = null;
                string msg = "sea: " + se.VolumeM3.ToString("#,0") + " m^3 into " + se.Filled + " columns (" + (se.Taken * R.Basin.Area / 1e6).ToString("0.000") + " km^2) up to " + se.Level.ToString("0.00") + " m on this region's reference -- radius " + (R.R0 + se.Level).ToString("0.00") + " m from the planet's centre (" + Brand.Command + " sea radius " + (R.R0 + se.Level).ToString("0.00") + " puts the same sea level anywhere)"
                           + (se.AtEdge ? "; it reaches the region's edge, which holds it -- a bigger region holds more of it" : "") + "; " + _allClock.Elapsed.TotalSeconds.ToString("0.0") + " s"
                           + "; went in still (" + se.Stilled + " moving faces stopped; the region held for " + HeldSteps + " steps in all so far)";
                Log.Line(msg + " | " + Ledger());
                if (!SeaQuiet) Plugin.Say(msg);
            }
            return false;
        }

        static int _fillStarted, _fillWaits;
        static System.Diagnostics.Stopwatch _fillClock;

        internal static string StartFill(Region R, int seed, double margin)
        {
            Filling = new Fill(R.Basin, seed, margin, c => R.TileRead(c % R.N, c / R.N));
            _fillWaits = 0; _fillClock = System.Diagnostics.Stopwatch.StartNew();
            Log.Line("fill: started at column " + (seed % R.N) + "," + (seed / R.N) + ", " + margin.ToString("0.##") + " m under the spill");
            return "finding the bottom of this hollow and the height where it spills -- the ground is read as the flood reaches it; the lake goes in at once when the rim is found";
        }

        /// <summary>Each update: up to 50,000 columns of the flood (about 5 ms), and the tiles it waits for asked first.</summary>
        static void StepFill(Region R)
        {
            var f = Filling; if (f == null) return;
            var st = f.Advance(50000);
            if (st == Fill.State.NeedGround)
            {
                _fillWaits++;
                R.RequestTileFirst(f.Wanted % R.N, f.Wanted / R.N);
                int k = 0; foreach (int c in f.Waiting) { R.RequestTileFirst(c % R.N, c / R.N); if (++k > 4096) break; }
                if (_fillWaits % 600 == 0) Log.Line("still filling: " + f.Taken + " columns of hollow found so far, level " + f.Level.ToString("0.00") + " m; reading the ground around it");
                return;
            }
            if (st == Fill.State.Failed) { Log.Line("fill FAILED: " + f.Error); Plugin.Say("fill: " + f.Error); Filling = null; return; }
            if (st != Fill.State.Done) return;
            Filling = null;
            int ri = f.Rim >= 0 ? f.Rim % R.N : -1, rj = f.Rim >= 0 ? f.Rim / R.N : -1;
            string msg = "filled: " + f.VolumeM3.ToString("#,0") + " m^3 into " + f.Filled + " columns (" + (f.Filled * R.Basin.Area / 1e6).ToString("0.000") + " km^2), surface "
                       + (f.Spill - f.Margin).ToString("0.00") + " m -- " + f.Margin.ToString("0.##") + " m under where " + f.Reason
                       + " (" + f.Spill.ToString("0.00") + " m, column " + ri + "," + rj + "); bottom " + (f.Bottom >= 0 ? R.Basin.Bed[f.Bottom].ToString("0.00") : "?") + " m; "
                       + _fillClock.Elapsed.TotalSeconds.ToString("0.0") + " s, " + R.TilesRead + " tiles read" + (f.AtEdge ? ". The hollow is bigger than the region: " + Brand.Command + " clear, then " + Brand.Command + " region here <bigger size>" : "");
            string none = f.Nothing();
            if (none != null) msg = none + " [" + msg + "]";
            Log.Line("fill: " + msg + " | " + Ledger());
            Plugin.Say(none ?? msg);
        }

        internal static string Ledger()
        {
            var R = Region; if (R == null) return "no water";
            var b = R.Basin;
            return (b.Poured * Basin.Tick * b.Area).ToString("0.000") + " m^3 in, " + (b.Drained * Basin.Tick * b.Area).ToString("0.000") + " m^3 out, " + b.VolumeM3.ToString("0.000") + " m^3 held -- " + (b.LedgerError() ?? "balanced to the tick");
        }

        internal static string Status()
        {
            var R = Region;
            if (R == null) return "no water region yet (pour some: /hydro pour)";
            var b = R.Basin;
            return b.VolumeM3.ToString("0.0") + " m^3 in " + b.WetColumns + " wet columns, deepest " + b.MaxDepth.ToString("0.00") + " m" + DeepNote(R) + ", fastest " + b.MaxSpeed.ToString("0.00") + " m/s" + FastNote(R) + "; "
                 + "step " + (StepN > 0 ? (StepMsSum / StepN).ToString("0.00") : b.LastMs.ToString("0.00")) + " ms avg / " + StepMsMax.ToString("0.00") + " max, " + b.SubstepsLast + " substep(s), " + b.ActiveBlocks + " active blocks, " + b.SleepingBlocks + " asleep (" + b.Wakes + " wakes), CFL cap hit " + b.CflCapped + "x; "
                 + Sources.Count + " source(s); drawn " + LastLod + " (" + LastDrawnColumns + " columns of 2 cm or more, " + LastExtended + " shore corners into the bank) " + (LastGpu ? (LastGpuHydro ? "by Hydro's own GPU program (the flow map; " + GpuHydroFrames + " frames sent, the GPU drew " + HopelessWater.GpuWater.HydroDrawn + " triangles last)" : "by the water shader (" + Pixels.Owner + "'s patch; Hydro's own GPU program not used: " + HopelessWater.GpuHydro.Why + ")") : "in plain debug colours (" + Pixels.Status() + "; material " + (RenderHook.TransparentReady(Look.MaterialName) ? "ready" : "not ready") + ")") + " in " + DrawMs.ToString("0.00") + " ms (budget hit " + BudgetHits + "x); "
                 + (BanksOff ? "wet banks OFF after an error; " : Banks != null ? "wet bank " + Banks.Count + " columns drying (" + LastBankTriangles + " triangles of the " + LastBankCap + " the water left, out to " + LastBankReach.ToString("0") + " m); " : "")
                 + "far water " + FarWaterLayer.LastTriangles + " triangles (lakes " + FarWaterLayer.LakeTriangles + ": " + FarWaterLayer.LakeDescribe + "; rivers " + FarWaterLayer.RiverTriangles + ": " + FarWaterLayer.RiverDescribe + ") in " + FarWaterLayer.LastMs.ToString("0.00") + " ms to send (worst " + FarWaterLayer.PeakMs.ToString("0.0") + "), chosen off the game thread " + FarWaterLayer.Rebuilds + "x in " + FarWaterLayer.LastSelectMs.ToString("0.0") + " ms (worst " + FarWaterLayer.PeakSelectMs.ToString("0.0") + "); "
                 + "the step " + (Async ? "on a worker" : "on the game thread") + ": " + Launched + " steps, " + Skipped + " game updates went on without waiting (the water's clock at " + (Launched + Skipped > 0 ? (100.0 * Launched / (Launched + Skipped)).ToString("0") : "100") + "% of the game's), mesh rebuilt " + LodBuilds + "x / drawn again " + LodReused + "x; "
                 + HydroWeather.Status() + "; the rain put " + RainM3.ToString("0.000") + " m^3 on the water (" + R.Basin.RainColumns + " column-steps), the runoff " + RunoffExtraM3.ToString("0.000") + " m^3 more down the rivers; the swell on " + _lodRef.AnimatedCorners + " corners (" + _lodRef.SurfCorners + " of them the surf's), highest " + _lodRef.MaxEta.ToString("0.00") + " m; " + SurfDriver.Status() + "; the current's moving look on " + _lodRef.FlowCorners + " corners; "
                 + "sponge: " + R.Basin.SpongeLevelled + " block-levellings, " + R.Basin.SpongeSlept + " put to sleep (last pass " + SpongeLast + "; " + SpongeLakeBlocks + " of them in lakes, " + SpongeLakeLevels + " lake level(s) held); "
                 + BillboardProbe.Status() + "; " + BillboardProbe.Census_() + "; " + Pixels.ShadowProbeStatus() + "; " + Effects.Status() + "; "
                 + FogShader.Status() + "; " + MoonLight.Describe() + "; sun flare " + SunFlare.Note + ", sunlight left at the eye " + SunLeftNow.ToString("0.00") + "; " + WaterAudio.Status() + "; "   // 0.10.0
                 + "splashes " + Splash.Splashes + " (" + Splash.Count + " drops in the air); "
                 + (RipplesOff ? "ripples OFF after an error; " : Wake.Status() + " (" + LastPatchTriangles + " fine triangles); ")
                 + ShoreOwn.Describe(Own) + " (" + KeptByDepth + " triangles kept by depth); "
                 + "ground: " + R.TilesRead + " of " + R.TilesTotal + " tiles read (" + (R.TilesRead > 0 ? (R.ReadMs / R.TilesRead).ToString("0") : "0") + " ms a tile, " + R.ExtraWindows + " extra windows, " + R.Roofed + " roofed / " + R.Bottomless + " bottomless left unknown); "
                 + "ground changes: " + R.ChangeEvents + " events, " + R.BedUpdates + " columns re-read (largest change " + R.LastBedChangeMax.ToString("0.00") + " m); " + Ledger();
        }

        /// <summary>Where the deepest water is, and whether its bed is a real hollow or one column dropped
        /// below all its neighbours (a pit the ground read may have invented).</summary>
        /// <summary>Where the fastest water is, and what the ground and water do across that face (0.6.0 probe: the
        /// 0.5.0 test on a 4 km region showed 105-109 m/s for minutes; free fall from 50 m is 31 m/s).</summary>
        internal static string FastNote(Region R)
        {
            var b = R.Basin; int a = b.Fastest; if (a < 0 || b.MaxSpeed < 1) return "";
            int n = b.N, i = a % n, j = a / n, c = b.FastestX ? a + 1 : a + n;
            if (c >= n * n || (b.FastestX && i + 1 >= n)) return "";
            double drop = b.Bed[a] - b.Bed[c];
            return " (" + (b.FastestX ? "x" : "z") + " face of column " + i + "," + j + ": beds " + b.Bed[a].ToString("0.00") + " / " + b.Bed[c].ToString("0.00")
                 + " m (a step of " + Math.Abs(drop).ToString("0.00") + " m over " + b.Dx.ToString("0.#") + " m), water " + b.Depth(a).ToString("0.00") + " / " + b.Depth(c).ToString("0.00") + " m deep, surfaces "
                 + b.Surface(a).ToString("0.00") + " / " + b.Surface(c).ToString("0.00") + " m)";
        }

        static string DeepNote(Region R)
        {
            var b = R.Basin; int c = b.Deepest;
            if (c < 0) return "";
            int i = c % b.N, j = c / b.N;
            double lo = double.MaxValue, sum = 0; int k = 0;
            for (int dj = -1; dj <= 1; dj++) for (int di = -1; di <= 1; di++)
            {
                if (di == 0 && dj == 0) continue;
                int x = i + di, y = j + dj; if (x < 0 || y < 0 || x >= b.N || y >= b.N) continue;
                double bd = b.Bed[x + b.N * y]; lo = Math.Min(lo, bd); sum += bd; k++;
            }
            return " (column " + i + "," + j + ": bed " + b.Bed[c].ToString("0.00") + ", neighbours' beds " + (k > 0 ? (sum / k).ToString("0.00") + " mean / " + lo.ToString("0.00") + " lowest" : "none") + ")";
        }

        internal static void LogLine(string t) { try { Log.Line(t); } catch { } }
        internal static Source Add(Source s)
        {
            s.Id = _nextSource++;
            if (s.Kind == "hyd streams" && s.Ground == null) s.Ground = StreamGround(Region);   // 2026-11-11 the streams' cross-sections: the planet's own ground
            Sources.Add(s);
            return s;
        }

        /// <summary>2026-11-11 the ground at a grid point (columns, fractional) on the region's reference: the planet's shape (Region.Bed, the very
        /// surface its voxels are written from) or, if not set, the closest surface point (Region.Surface). NaN: not known.</summary>
        internal static Func<double, double, double> StreamGround(Region R)
        {
            if (R == null) return null; var f = R.Bed ?? R.Surface; if (f == null) return null;
            return (x, y) => { var d = R.PlanePoint(x, y) - R.Centre; d.Normalize(); return f(d); };
        }

        // ------------------------------------------------------------------ drawing

        // ------------------------------------------------------------------ the water at a point

        internal struct Sample
        {
            public bool Hit; public double Depth; public Vector3D Up;
            public double SurfaceRadius;   // the water's surface here, as a distance from the planet's centre
            public Vector3D Centre;        // the planet's centre
            public Vector3D Current;       // m/s, world: the water's own flow in this column
            public byte Liquid;            // 0 water, 1 liquid methane (Liquid.cs)
            public bool Ring;              // 2026-11-10 ring mode: Centre is the axis point, the water deepens AWAY from it
            /// <summary>How deep another point near this one (the eyes over the feet) is under the same surface.</summary>
            public double DepthOf(Vector3D p) { return Ring ? (p - Centre).Length() - SurfaceRadius : SurfaceRadius - (p - Centre).Length(); }
        }
        /// <summary>Simulation time, seconds (stops with the game).</summary>
        internal static double Time { get { return Updates * Dt; } }

        /// <summary>The water at a world point: the column under it, how deep the point is under that column's
        /// surface (negative above it), the column's up, and its current. No hit where the ground is not read or
        /// the column holds less than the drawn minimum.</summary>
        /// <summary>0.9.2: the swell's height at column (i, j) now (0 with none) -- the drawn surface's own.</summary>
        [ThreadStatic] static double[] _swimQ, _swimO;
        /// <summary>2026-10-25 /hydro sea off: Hopeless Water's sea is not laid on this region's sea (the surf alone, as before).</summary>
        internal static bool SeaOff;
        internal static string SeaNote = "not drawn yet"; static bool _seaLogged;
        internal static double SwellAt(Region R, int i, int j)
        {
            // 0.11.0: on the sea, the surf's own surface (the mean of the column's four corners, as drawn)
            if (!HydroWeather.Off && SurfDriver.Active && SurfDriver.View.Cur.N == R.N && SurfDriver.View.Cur.SeaCol[i + R.N * j])
            {
                double sum = 0; int k = 0, e1x, e1y;
                for (int q = 0; q < 4; q++)
                {
                    e1x = i + (q & 1); e1y = j + (q >> 1);
                    double e, gx0, gy0;
                    if (SurfDriver.View.Eta(e1x, e1y, R.Dx, 0, HydroWeather.Now, out e, out gx0, out gy0)) { sum += e; k++; }
                }
                double surfE = k > 0 ? sum / k : 0;
                // 2026-10-25 and Water's sea over it by depth, as drawn (NearLod.SeaWeight): the water AT the column's centre (rest false)
                double dep = R.Basin.Depth(R.Basin.Index(i, j)), w = SeaOff ? 0 : NearLod.SeaWeight(dep);
                if (w > 0 && Partner.SeaFn != null)
                {
                    var c = R.CellPoint(i, j, R.Basin.Surface(R.Basin.Index(i, j)));   // 2026-11-10 ring mode: the column's own origin
                    if (_swimQ == null) { _swimQ = new double[5]; _swimO = new double[7]; }
                    _swimQ[0] = c.X; _swimQ[1] = c.Y; _swimQ[2] = c.Z; _swimQ[3] = 0; _swimQ[4] = dep;
                    if (Partner.SeaAt(_swimQ, 1, false, _swimO) == 1 && !double.IsNaN(_swimO[0])) return (1 - w) * surfE + w * _swimO[0];
                }
                return surfE;
            }
            var hs = HydroWeather.Field.Hs; var sw = HydroWeather.Swell;
            if (HydroWeather.Off || hs == null || !sw.On || hs.Length != R.N * R.N) return 0;
            double h = hs[i + R.N * j]; if (h <= 0) return 0;
            double gx, gy;
            return h * sw.Eta((i + 0.5) * R.Dx, (j + 0.5) * R.Dx, HydroWeather.Now, 0, R.Dx, out gx, out gy);
        }

        internal static Sample WaterAt(Vector3D p)
        {
            var s = new Sample { Depth = double.NaN };
            var R = Region; if (R == null) return s;
            int i, j; double h;
            if (!R.Cell(p, out i, out j, out h)) return s;
            var b = R.Basin; int c = b.Index(i, j);
            if (!b.Known[c] || b.Depth(c) < SurfaceMesh.DrawMin) return s;
            // stage 3: where Hopeless Water draws its body, it is Water's to swim, fog and splash (its WaterBody): Hydro's own
            // swimmer, fog, wake, splash, rain and sound step aside there, or a swimmer would be held up twice
            if (WaterHas(R, i, j)) { LeftToWaterAsked++; return s; }
            // 0.9.2: the swimmer rides the swell that is drawn. 2026-10-29 (the Torch test; Revale's note of 10-29): NOT IN MULTIPLAYER --
            // the server's region follows its first player and each player's region himself, and the swell's and the surf's phase come
            // from the region, so two machines would swim him on different crests (the server swims him too). The calm level is the
            // same on both; the swell is still drawn. Single player: unchanged.
            double eta = Net.Multiplayer ? 0 : SwellAt(R, i, j);
            s.Hit = true; s.Depth = b.Surface(c) + eta - h; s.Up = R.CellDir(i, j);
            s.SurfaceRadius = R.SampleRadius(b.Surface(c) + eta); s.Centre = R.SampleCentre(R.CellPoint(i, j, 0)); s.Ring = R.Ring;   // 2026-11-10 ring mode
            double ux, uz; b.Velocity(i, j, out ux, out uz);
            s.Current = R.E1 * ux + R.E2 * uz;
            s.Liquid = R.LiquidAt(c);
            return s;
        }

        // ------------------------------------------------------------------ under the water: the fog (0.5.0)
        // Carried over from Hopeless Water 0.6.3: with the eye under Hydro's water the game's fog is set from the
        // water (Content\Shaders\Lighting\Fog.hlsli: fog = mult * (1 - exp(-dist * density)), Beer-Lambert in the
        // density) -- the deep water's own colour (the shader's HW_BODY) at a brightness of 0.08 at its bluest
        // (CHOSEN in Water 0.6.0), dimmed as the sun goes down; density the green extinction 0.12 /m. Given back
        // to the weather the moment the eye is out, with 5 cm each way before switching (the surface moves).
        static readonly Vector3D Body = new Vector3D(0.0013493684, 0.0095825426, 0.0184876214);
        internal const double FogK = 0.12;
        internal const double BloomFogK = LiquidFog.BloomK;       // 2026-10-21: the shader's HW_K_BLOOM (stage 3: LiquidFog, shared)
        static double _sunK = MethaneFogK;             // the clarity the sun is dimmed by under a plain-fog liquid
        internal const double MethaneFogK = LiquidFog.MethaneK;    // 2026-10-21: the shader's HW_K_CH4 (stage 3: LiquidFog, shared)
        static bool _sunMethane;
        static bool _fogSet;
        internal static bool Underwater;

        static WaterType _fogType = (WaterType)255;
        static void Fog()
        {
            var cam = MyAPIGateway.Session != null ? MyAPIGateway.Session.Camera : null;
            var we = MyAPIGateway.Session != null ? MyAPIGateway.Session.WeatherEffects : null;
            if (cam == null || we == null) return;
            var w = WaterAt(cam.Position);
            if (w.Hit)
            {
                HopelessWorlds.DryRoom.Tick(cam.Position);
                if (HopelessWorlds.DryRoom.Easing) w.Depth = HopelessWorlds.DryRoom.Level;
            }
            bool under = w.Hit && (_fogSet ? w.Depth > -0.05 : w.Depth > 0.05) &&
                (DryRoom.Glass || !HopelessWater.GridWaterMask.Contains(cam.Position));
            Underwater = under;
            if (under)
            {
                Vector3D sun = (Vector3D)Sandbox.Game.World.MySector.DirectionToSunNormalized;
                double day = Math.Max(0.05, Math.Min(1, (Vector3D.Dot(sun, w.Up) + 0.1) / 0.4));
                // 0.10.0, Revale's visual8-11 (FogShader.cs): every value below also carries the water to the patched
                // engine fog. Hue: HW_BODY's, red and blue nudged <= 1% to carry the water's up; brightness 0.08 at the
                // surface, darkening with depth (x immersion); density: the green extinction 0.12 /m rising toward 0.18
                // with depth, rounded to 0.001 plus the tag that makes the patched fog per channel (red first);
                // multiplier 1 + depth x 1e-5 (the eye's depth); skybox and atmosphere amounts: the depth and the up
                // again as tiny integers (their own fog under 0.33%) -- the sky is only ever seen through the surface
                // from below, and the underside fogs it by the real water path.
                double immersion = Effects.Immersion;
                double submerged = Math.Max(0, 1 - Math.Exp(-Math.Max(0, w.Depth) / 2));
                Vector3 plainCol; float plainDensity; double plainK;
                bool inDryRoom = DryRoom.Glass || HopelessWater.GridWaterMask.Contains(cam.Position);
                var R0 = Region;
                long hydroPlanetId = R0 != null && R0.Planet != null ? R0.Planet.EntityId : 0;
                if (hydroPlanetId == 0)
                {
                    var closest = Sandbox.Game.Entities.MyGamePruningStructure.GetClosestPlanet(cam.Position);
                    if (closest != null) hydroPlanetId = closest.EntityId;
                }
                if (LiquidFog.Plain(w.Liquid, w.Depth, day, immersion, submerged, out plainCol, out plainDensity, out plainK))
                {
                    if (!HopelessWater.MovingSurface.Underwater)
                    {
                        float pk = (float)Math.Max(0.0, plainK);
                        UnderwaterState.Publish(w.Depth, 0.0, w.SurfaceRadius, hydroPlanetId, plainCol, new Vector3(pk, pk, pk), inDryRoom, cam.Position, !inDryRoom);
                    }
                    // 2026-10-21: under liquid methane and the bloom the engine's own fog, untagged (stage 3: LiquidFog, shared with
                    // Hopeless Water), the sun dimmed by the same cloud
                    we.FogColorOverride = plainCol; we.FogDensityOverride = plainDensity;
                    we.FogMultiplierOverride = 1f; we.FogSkyboxOverride = 1f; we.FogAtmoOverride = 1f;
                    _sunMethane = true; _sunK = plainK; Sunlight(we, w.Depth, Vector3D.Dot(sun, w.Up), immersion); _sunMethane = false; _sunK = MethaneFogK;
                    SunFlare.Apply(true);
                    if (!_fogSet) Log.Line("under " + Liquids.Of(w.Liquid).Name + ": plain fog, density " + we.FogDensityOverride + " /m, depth " + w.Depth.ToString("0.00") + " m");
                    _fogSet = true;
                    return;
                }
                // 0.14.0, Revale's visual34: at great depth direct sunlight is gone, but a black fog target makes the unfogged
                // planet LOD and sky stand out as bright cut-outs; keep a small water-coloured ambient floor (0.034 of 0.08), and
                // scale it by /hydro scatter (visual31). Was 0.08 x day x exp(-0.025 depth).
                // 2026-10-31 THE WATER'S TYPE (worlds/WaterOptics, shared with Water): clarity and light by type and place, with the
                // GAMEPLAY floors (sight >= 10 m, light >= 0.035). The hue stays HW_BODY's (the patched fog decodes it).
                var optics = WaterOptics.Of(R0 != null && R0.Planet != null ? WaterOptics.AtPlace(HydrationDriver.For(R0.Planet), cam.Position - w.Centre) : WaterOptics.Default);
                if (!HopelessWater.MovingSurface.Underwater)
                {
                    Vector3 hHue, hSig;
                    WaterOptics.CoastalDeep(optics, Math.Max(0, w.Depth), out hHue, out hSig);
                    UnderwaterState.Publish(w.Depth, 0.0, w.SurfaceRadius, hydroPlanetId, hHue, hSig, inDryRoom, cam.Position, !inDryRoom);
                }
                // 2026-10-31: the sun first -- the fog's light is a share of what the sun lights at this depth (WaterOptics.Underwater)
                Sunlight(we, w.Depth, Vector3D.Dot(sun, w.Up), immersion);
                double sunNow = _sunSet ? _sunMine : (SectorSunIntensity() ?? (float)WaterOptics.DefaultSun);
                double bright, density;
                WaterOptics.Underwater(optics, w.Depth, day, Vector3D.Dot(sun, w.Up), sunNow, immersion, Effects.ScatteredLight, Effects.DirectLoss, out bright, out density);
                var upW = w.Up.LengthSquared() > 1e-6 ? Vector3D.Normalize(w.Up) : Vector3D.Up;
                float cr, cg, cb;
                Vector3 underHue = WaterOptics.UnderHue(optics);   // 2026-10-31 the surface's hue carries under it
                FogShader.EncodeColour(bright, underHue.X, underHue.Y, underHue.Z, out cr, out cg, out cb);
                WaterOptics.Frame(bright, density, optics);   // 2026-10-31: the shafts take their light and fade from this
                we.FogColorOverride = new Vector3(cr, cg, cb);
                we.FogDensityOverride = FogShader.FogTag(density, FogShader.Debug, WaterOptics.FogClass(optics), false, optics.Type == WaterType.Eutrophic);   // 0.14.0: x /hydro attenuation (inside WaterOptics.Underwater)
                we.FogMultiplierOverride = FogShader.EncodeMult(w.Depth);
                we.FogSkyboxOverride = FogShader.EncodeSky(w.Depth);
                we.FogAtmoOverride = FogShader.EncodeAtmo(upW.X, upW.Y, upW.Z);
                SunFlare.Apply(true);
                double now0 = Time;
                if (!_fogSet || optics.Type != _fogType || now0 >= _fogLogNext)
                {
                    _fogLogNext = now0 + 10;
                    Log.Line("under the water: " + WaterOptics.Describe(optics, density, bright, sunNow, w.Depth));
                }
                _fogType = optics.Type;
                if (!_fogSet) Log.Line("under the water: fog colour " + cr.ToString("0.0000") + ", " + cg.ToString("0.0000") + ", " + cb.ToString("0.0000") + ", density " + we.FogDensityOverride + " /m (tagged for the per-channel fog), depth " + w.Depth.ToString("0.00") + " m; " + FogShader.Status());
                _fogSet = true;
            }
            else if (_fogSet) { ClearFog(); if (!HopelessWater.MovingSurface.Underwater) UnderwaterState.Clear(); Log.Line("out of the water: fog and sun given back to the weather"); }
        }

        // Sunlight under water (Revale, visual9): the engine's sun is scaled by what is left of it at the camera's depth
        // (UnderwaterModel.SunLeft: refracted path, green extinction, floor 0.12), so submerged geometry is lit less the
        // deeper you are; 1 at the surface, so nothing steps at the crossing. Base: an existing override (weather) if
        // any, else MySector.SunProperties.SunIntensity read by reflection; neither readable = the sun left alone.
        static bool _sunSet, _sunFault;
        static float? _sunBefore;
        static float _sunBase, _sunMine;
        internal static double SunLeftNow = 1;
        static double _fogLogNext;
        static void Sunlight(VRage.Game.ModAPI.IMyWeatherEffects we, double depth, double sunUp, double immersion)
        {
            if (_sunFault) return;
            if (!_sunSet)
            {
                _sunBefore = we.SunIntensityOverride;
                float? baseIntensity = _sunBefore ?? SectorSunIntensity();
                if (!baseIntensity.HasValue || !(baseIntensity.Value > 0)) { _sunFault = true; Log.Line("under the water: the sun's intensity could not be read -- the sunlight loss is OFF"); return; }
                _sunBase = baseIntensity.Value;
            }
            SunLeftNow = _sunMethane ? UnderwaterModel.SunLeft(Math.Max(0, depth) * immersion, sunUp, _sunK, .30) : UnderwaterModel.SunLeft(Math.Max(0, depth) * immersion, sunUp, FogK * Effects.DirectLoss, .12);   // 0.14.0: x attenuation
            _sunMine = (float)(_sunBase * SunLeftNow);
            we.SunIntensityOverride = _sunMine;
            _sunSet = true;
        }

        /// <summary>2026-10-31: the water's type and place at p (as the fog takes it at the camera) -- for the particles seen from above.</summary>
        internal static Optics OpticsAt(Vector3D p, Sample w)
        {
            var R0 = Region;
            return WaterOptics.Of(R0 != null && R0.Planet != null ? WaterOptics.AtPlace(HydrationDriver.For(R0.Planet), p - w.Centre) : WaterOptics.Default);
        }
        internal static float? SectorSunIntensity()
        {
            try
            {
                const System.Reflection.BindingFlags S = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
                const System.Reflection.BindingFlags I = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
                var f = typeof(Sandbox.Game.World.MySector).GetField("SunProperties", S); var pr = f == null ? typeof(Sandbox.Game.World.MySector).GetProperty("SunProperties", S) : null;
                object props = f != null ? f.GetValue(null) : pr != null ? pr.GetValue(null, null) : null;
                if (props == null) return null;
                var fi = props.GetType().GetField("SunIntensity", I); var pi = fi == null ? props.GetType().GetProperty("SunIntensity", I) : null;
                object v = fi != null ? fi.GetValue(props) : pi != null ? pi.GetValue(props, null) : null;
                return v is float ? (float?)(float)v : null;
            }
            catch { return null; }
        }

        static void ClearFog()
        {
            if (!_fogSet) return;
            var we = MyAPIGateway.Session != null ? MyAPIGateway.Session.WeatherEffects : null;
            SunFlare.Apply(false);
            if (we != null && _sunSet && we.SunIntensityOverride == _sunMine) we.SunIntensityOverride = _sunBefore;   // only if nobody else changed it
            _sunSet = false; SunLeftNow = 1;
            if (we != null) { we.FogColorOverride = null; we.FogDensityOverride = null; we.FogMultiplierOverride = null; we.FogSkyboxOverride = null; we.FogAtmoOverride = null; }
            _fogSet = false;
        }

        readonly Stopwatch _sw = new Stopwatch();
        // Wet banks (WetBank.cs): the ground the water has left, drying.
        internal static WetBank Banks;
        static Region _bankRegion;
        internal static bool BanksOff;
        internal static int LastBankTriangles;
        internal const int MaxBankTriangles = 20000;
        internal const double BankLift = 0.05;          // m over the ground read -- CHOSEN; the soft edge hides the rest
        internal static void ForgetBanks() { _bankRegion = null; Banks = null; }
        internal static string BankMaterial { get { return Brand.Prefix + "_WetBank"; } }
        static readonly MyStringId BankMat = MyStringId.GetOrCompute(BankMaterial);

        /// <summary>Hydro's share of the engine's 32,768 billboards a frame (MyBillboardRenderer.MAX_BILLBOARDS_SIZE;
        /// past it the engine drops the rest without a word): the rest is left for the game's own particles,
        /// flames and glare. CHOSEN.</summary>
        internal const int HydroBillboards = 26000;
        internal const double BankReach = 300.0;     // m: the wet banks are drawn no farther than this (CHOSEN)
        int[] _bankRing = new int[0];
        internal static int LastBankCap; internal static double LastBankReach;

        /// <summary>What the water leaves of Hydro's share for the banks this frame.</summary>
        internal static int BankBudget() { return Math.Max(0, HydroBillboards - FarWaterLayer.LastTriangles - LastTriangles - LastPatchTriangles - SurfDriver.SurfTris - SurfDriver.SwashTris); }

        void DrawBanks(Region R, Vector3D eye)
        {
            LastBankTriangles = 0;
            var wb = Banks;
            if (wb == null || BanksOff || wb.Count == 0 || wb.N != R.N) return;
            RenderHook.RequestTransparent(BankMaterial, BankMat_);
            if (!RenderHook.TransparentReady(BankMaterial)) return;
            lock (_bankLock)
            {
            var b = R.Basin; int N = R.N, tris = 0; double now = Time;
            // 0.8.3: inside what is left of Hydro's share of the engine's billboards, and nearest first: the banks
            // are only a darkening of wet ground, so they take what the water leaves (BankBudget), and they are
            // drawn out from the camera in rings until that runs out (the farthest are the ones not drawn).
            int cap = Math.Min(MaxBankTriangles, BankBudget());
            LastBankCap = cap;
            if (cap < 2) return;
            double ex, ey, eh;
            if (!R.ToGrid(eye, out ex, out ey, out eh)) { ex = ey = N * 0.5; }
            const int Rings = 32; double ringM = BankReach / Rings;
            if (_bankRing.Length < Rings) _bankRing = new int[Rings];
            Array.Clear(_bankRing, 0, Rings);
            for (int q = 0; q < wb.Count; q++)
            {
                int c = wb.Column(q); double dxm = (c % N + 0.5 - ex) * R.Dx, dym = (c / N + 0.5 - ey) * R.Dx;
                int r = (int)(Math.Sqrt(dxm * dxm + dym * dym) / ringM); if (r < Rings) _bankRing[r]++;
            }
            int lastRing = -1, acc = 0;
            for (int r = 0; r < Rings; r++) { if (acc + 2 * _bankRing[r] > cap) break; acc += 2 * _bankRing[r]; lastRing = r; }
            double reach = (lastRing + 1) * ringM;
            LastBankReach = reach;
            for (int q = 0; q < wb.Count && tris + 2 <= cap; q++)
            {
                int c = wb.Column(q), i = c % N, j = c / N;
                double dxm = (i + 0.5 - ex) * R.Dx, dym = (j + 0.5 - ey) * R.Dx;
                if (dxm * dxm + dym * dym >= reach * reach) continue;
                double a = wb.Wetness(c, now);
                if (a <= 0.01) continue;
                Vector3D p00 = R.CornerWorld(i, j, CornerBed(b, i, j) + BankLift), p10 = R.CornerWorld(i + 1, j, CornerBed(b, i + 1, j) + BankLift),
                         p01 = R.CornerWorld(i, j + 1, CornerBed(b, i, j + 1) + BankLift), p11 = R.CornerWorld(i + 1, j + 1, CornerBed(b, i + 1, j + 1) + BankLift);
                Vector3 up = (Vector3)R.CornerDir[i + (N + 1) * j];
                // Star Citizen's wet-edge colour, premultiplied by how wet it still is.
                var col = new Vector4(0.032f, 0.023f, 0.019f, 1f) * (float)a;
                MyTransparentGeometry.AddTriangleBillboard(p00, p10, p11, up, up, up, Vector2.Zero, Vector2.UnitX, Vector2.One, BankMat, 0, p00, col, MyBillboard.BlendTypeEnum.Standard);
                MyTransparentGeometry.AddTriangleBillboard(p00, p11, p01, up, up, up, Vector2.Zero, Vector2.One, Vector2.UnitY, BankMat, 0, p00, col, MyBillboard.BlendTypeEnum.Standard);
                tris += 2;
            }
            LastBankTriangles = tris;
            }
        }

        /// <summary>The ground at a column corner: the mean of the read ground of the columns touching it.</summary>
        internal static double CornerBed(Basin b, int I, int J)
        {
            int N = b.N; double s = 0; int k = 0;
            for (int dj = -1; dj <= 0; dj++)
                for (int di = -1; di <= 0; di++)
                {
                    int i = I + di, j = J + dj;
                    if (i < 0 || j < 0 || i >= N || j >= N) continue;
                    int c = i + N * j; if (!b.Known[c]) continue;
                    s += b.Bed[c]; k++;
                }
            return k > 0 ? s / k : 0;
        }

        /// <summary>The bank's material: the water's plain white block, soft where it meets the ground so the
        /// 5 cm it floats (or the ground pokes through it) does not show as a hard line.</summary>
        static MyTransparentMaterial BankMat_()
        {
            return new MyTransparentMaterial(
                MyStringId.GetOrCompute(BankMaterial), MyTransparentMaterialTextureType.FileTexture,
                "Textures\\Particles\\WhiteBlock.dds", "Textures\\Particles\\WhiteBlock.dds",
                0.5f, true, false,
                Vector4.One, Vector4.Zero,
                new Vector4(0f, 0f, 0f, 2.0f), new Vector4(0.12f, 0.12f, 0.12f, 0.12f),
                false, false,
                useAtlas: false, alphaMistingStart: 1f, alphaMistingEnd: 4f, alphaSaturation: 1f,
                reflectivity: 0f, alphaCutout: false, targetSize: null,
                fresnel: 1f, reflectionShadow: 0f, gloss: 0f, glossTextureAdd: 0f, specularColorFactor: 0f);
        }

        static readonly MyStringId Mat = MyStringId.GetOrCompute("Square");     // the plain debug look
        readonly NearLod _lod = (_lodRef = new NearLod());
        static NearLod _lodRef = new NearLod();       // 0.9.2: the status line reads the swell's counts from it
        bool _lodBuilt; internal static long LodBuilds, LodReused;
        internal static string LastLod = "";
        readonly RipplePatch _patch = new RipplePatch();
        internal static bool RipplesOff;
        internal static int LastPatchTriangles;
        internal const double RippleSeen = 150;          // m from the camera to the field's middle -- CHOSEN
        internal const double RippleMin = 0.0005;        // m: ripples lower than this everywhere are not drawn -- CHOSEN
        internal static bool LastGpu;
        internal static int LastExtended, LastDrawnColumns;

        static double _waterTempNext, _farLogNext = 30; static bool _waterTempOff;
        /// <summary>2026-10-29 (Torch): Draw's work that is not drawing -- the weather on the water (at the region's anchor player) and the
        /// per-frame water cache's new frame. A dedicated server calls no Draw.</summary>
        void ServerDrawWork()
        {
            try { HydrationDriver.AnchorPosition(out _anchor); if (!double.IsNaN(_anchor.X)) HydroWeather.Tick(_anchor); }
            catch (Exception ex) { Log.Line("reading the weather threw (weather on the water off): " + ex); HydroWeather.Off = true; }
            WaterHasNewFrame();
        }
        static Vector3D _anchor = new Vector3D(double.NaN, 0, 0);

        public override void Draw()
        {
            long t0 = FrameProbe.Now(); long a0 = FrameProbe.Alloc();
            try { DrawInner(); } finally { FrameProbe.Add("draw", t0, a0); }
        }
        void DrawInner()
        {
            if (Fault != null || !Net.SimAllowed) return;
            long tp = FrameProbe.Now();
            try { var camW = MyAPIGateway.Session != null ? MyAPIGateway.Session.Camera : null; if (camW != null) HydroWeather.Tick(camW.WorldMatrix.Translation); }
            catch (Exception ex) { Log.Line("reading the weather threw (weather on the water off): " + ex); HydroWeather.Off = true; }
            // 2026-10-26: the water under Hopeless Volumetrics' weather (WaterBridge, its WaterLookup), once a second
            if (Time >= _farLogNext) { _farLogNext = Time + 60; Log.Line("PROBE (Volumetrics' air for the ice and the water): " + VolWeather.FarStatus() + "; " + WaterTemp.Note); }
            if (!_waterTempOff && Time >= _waterTempNext) { _waterTempNext = Time + 1; try { var camT = MyAPIGateway.Session != null ? MyAPIGateway.Session.Camera : null; if (camT != null) WaterTemp.Tick(camT.WorldMatrix.Translation, Time); } catch (Exception ex) { Log.Line("the water temperature for Volumetrics threw (off): " + ex); _waterTempOff = true; } }
            FrameProbe.Add("draw:weather", tp); tp = FrameProbe.Now();
            WaterHasNewFrame();                             // stage 3 step 4
            try { Fog(); } catch (Exception ex) { Log.Line("the underwater fog threw: " + ex); }
            // 0.10.0: the moon for the water shader, once a second (MoonLight.cs), only when Hydro draws the pixels
            try { var camM = MyAPIGateway.Session != null ? MyAPIGateway.Session.Camera : null; if (camM != null && Pixels.Shared) MoonLight.Tick(camM.WorldMatrix.Translation, (Vector3D)Sandbox.Game.World.MySector.DirectionToSunNormalized, Time); }
            catch (Exception ex) { Log.Line("the moon threw: " + ex); }
            FrameProbe.Add("draw:fog+moon", tp); tp = FrameProbe.Now();
            try { Splash.Draw(Region != null ? Region.Basin.G : 9.81); } catch (Exception ex) { Log.Line("the splash drawing threw: " + ex); Splash.Clear(); }
            FrameProbe.Add("draw:splash", tp); tp = FrameProbe.Now();
            // 0.8.0: the far sea, from orbit down, drawn whether or not there is a region near the player.
            try
            {
                var camF = MyAPIGateway.Session != null ? MyAPIGateway.Session.Camera : null;
                if (camF != null) FarWaterLayer.Draw(camF.WorldMatrix.Translation, Pixels.Active && RenderHook.TransparentReady(Look.MaterialName));
            }
            catch (Exception ex) { Log.Line("the far sea threw (turned off): " + ex); FarWaterLayer.Off = true; }
            // 2026-11-10: a ringworld's water (Hopeless Ring), drawn the same way
            try
            {
                var camR = MyAPIGateway.Session != null ? MyAPIGateway.Session.Camera : null;
                if (camR != null) RingFarLayer.Draw(camR.WorldMatrix.Translation, Pixels.Active && RenderHook.TransparentReady(Look.MaterialName));
            }
            catch (Exception ex) { Log.Line("the ring's water threw (turned off): " + ex); RingFarLayer.Off = true; }
            FrameProbe.Add("draw:far", tp);
            var camRoom = MyAPIGateway.Session != null ? MyAPIGateway.Session.Camera : null;
            if (camRoom != null) HopelessWorlds.DryRoom.Draw(camRoom.WorldMatrix.Translation);
            var R = Region;
            if (R == null) { LastTriangles = 0; return; }
            Effects.BeginFrame();
            if (RenderHook.Patched) VolumeLook.Draw();          // under the surface: shafts and bubbles (0.3.1)
            try
            {
                _sw.Restart();
                var b = R.Basin;
                if (b.WetColumns == 0)
                {
                    var cam0 = MyAPIGateway.Session != null ? MyAPIGateway.Session.Camera : null;
                    LastTriangles = 0; LastPatchTriangles = 0;
                    try { DrawBanks(R, cam0 != null ? cam0.WorldMatrix.Translation : R.Origin); } catch (Exception ex) { Log.Line("drawing the wet banks threw (turned off): " + ex); BanksOff = true; }
                    LastTriangles = 0; DrawMs = 0; return;
                }
                var cam = MyAPIGateway.Session != null ? MyAPIGateway.Session.Camera : null;
                Vector3D eye = cam != null ? cam.WorldMatrix.Translation : R.Origin;
                // 0.8.3: fine where the camera is, coarser in steps away from it (NearLod), nearest first.
                double gx, gy, gh;
                if (!R.ToGrid(eye, out gx, out gy, out gh)) { gx = R.N * 0.5; gy = R.N * 0.5; }
                gx = Math.Max(0, Math.Min(R.N, gx)); gy = Math.Max(0, Math.Min(R.N, gy));
                // 0.9.1: the basin is read only between steps; while one is in hand the last mesh is drawn again.
                if (!Stepping || !_lodBuilt) { if (Stepping) Join(); _lod.Build(b, gx, gy); _lodBuilt = true; LodBuilds++; } else LodReused++;
                int drawn = _lod.DrawnColumns;
                if (drawn == 0)
                {
                    LastTriangles = 0; LastPatchTriangles = 0;
                    try { DrawBanks(R, eye); } catch (Exception ex) { Log.Line("drawing the wet banks threw (turned off): " + ex); BanksOff = true; }
                    LastTriangles = 0; DrawMs = 0; LastDrawnColumns = 0; return;
                }
                var m0 = _lod.Mesh[0];
                LastStride = 1; LastExtended = 0; for (int l = 0; l < NearLod.Levels; l++) LastExtended += _lod.Mesh[l].ExtendedCorners;
                LastDrawnColumns = drawn;
                bool gpu = Pixels.Active && RenderHook.TransparentReady(Look.MaterialName);
                LastGpu = gpu;
                if (gpu)
                {
                    // 0.9.2: the weather's wind -- its strength in the Cox & Munk variance, its heading in the phase frame
                    _var = Look.VarSamples(HydroWeather.Off ? Look.LandWind : HydroWeather.U10); _phase = Look.PhaseCode((Vector3)R.Up); _phaseUp = Look.PhaseUp(_phase);
                    _wind = HydroWeather.Off ? (Vector3)R.E1 : HydroWeather.Wind(_phaseUp);
                    try { HopelessWater.GpuStream.Tick(R, eye, _var, _wind, _phaseUp, _phase, HydroWeather.Off ? 0 : HydroWeather.RainLvl); }   // 2026-11-11 the streams in cm (GPU)
                    catch (Exception ex) { HopelessWater.GpuStream.Off = true; Log.Line("the stream window threw (turned off): " + ex); }
                }
                // 0.9.2 the swell, laid on the built surface every frame (then the levels are stitched again)
                SurfView surfView = null;
                if (!HydroWeather.Off && SurfDriver.Active)
                {
                    try { SurfDriver.Frame(R, Look.PhaseUp(Look.PhaseCode((Vector3)R.Up))); surfView = SurfDriver.View; }
                    catch (Exception ex) { Log.Line("the surf's frame threw (turned off): " + ex); SurfDriver.Off = true; }
                }
                // 2026-10-25 stage B of the hybrid shore: Hopeless Water's sea on the sea corners (NearLod.GatherSea), when Water offers it
                var Rs = R;
                _lod.Sea = SeaOff ? null : (Partner.SeaFn != null ? (Func<double[], int, bool, double[], int>)Partner.SeaAt : null);
                _lod.CornerAt = (I, J, hh) => Rs.CornerPoint(I + (Rs.N + 1) * J, hh);   // 2026-11-10 ring mode: each corner's own origin
                _lod.E1 = R.E1; _lod.E2 = R.E2;
                try { _lod.Animate(HydroWeather.Off ? null : HydroWeather.Swell, HydroWeather.Field.Hs, R.N, R.Dx, HydroWeather.Now, gx, gy, gpu && !FlowLookOff, surfView); }
                catch (Exception ex) { Log.Line("the swell threw (turned off): " + ex); HydroWeather.Off = true; _lod.Animate(null, null, R.N, R.Dx, 0, gx, gy); }
                SeaNote = _lod.Sea == null ? "Hopeless Water offers no sea (its SeaAt/1 is not there)" : surfView == null ? "no surf solved here (no sea in this region)"
                    : _lod.SeaCorners + " of " + _lod.SeaAsked + " sea corners ride it (" + _lod.SeaFullCorners + " past " + NearLod.SeaFull + " m wholly), " + _lod.SeaMs.ToString("0.00") + " ms this frame";
                if (!_seaLogged && _lod.SeaCorners > 0) { _seaLogged = true; Log.Line("the sea layer: Hopeless Water's sea laid on the region's sea -- " + SeaNote); }
                int tris = 0;
                // Ripples around the player (Wake, RipplePatch): only with the water shader, and only while the
                // camera is near enough to see them. Built over the finest level (one column a cell).
                var rp = RipplesOff || !gpu ? null : Wake.Field;
                // flat: nothing to draw finer -- unless Hopeless Water's field is what moves this water (2026-10-25: its own pushes stand
                // aside then, so this field is always flat, and the patch that carries Water's wake was never built)
                bool waterWaves = Partner.WaterInteracts;
                if (rp != null && !waterWaves && rp.Peak() < RippleMin) rp = null;
                if (rp != null && Vector3D.Distance(eye, R.PlanePoint((rp.X0 + Ripples.Size * Ripples.Cell / 2) / R.Dx, (rp.Y0 + Ripples.Size * Ripples.Cell / 2) / R.Dx)) > RippleSeen) rp = null;
                // 2026-10-24 Hopeless Water's interaction field on the fine near water (its wakes, displacement, downwash, splash rings)
                var RR = R;
                _patch.Field = waterWaves ? (Func<double, double, double[]>)((cx, cy) =>
                {
                    var wv = Partner.WakeAt(RR.PlanePoint(cx, cy)); if (wv == null) return null;
                    var gw = new Vector3D(wv[1], wv[2], wv[3]);
                    return new[] { wv[0], Vector3D.Dot(gw, RR.E1), Vector3D.Dot(gw, RR.E2) };
                }) : null;
                // 2026-10-25 and on the whole near surface too (NearLod.Wake): a ship's wake is wider than the 32 m ripple square
                _lod.Wake = _patch.Field;
                try { _patch.Build(m0, rp, R.Dx); } catch (Exception ex) { Log.Line("the ripple patch threw (turned off): " + ex); RipplesOff = true; _patch.Build(m0, null, R.Dx); }
                _gpuHydro = gpu && HopelessWater.GpuHydro.Active; LastGpuHydro = _gpuHydro;   // 2026-11-10 (task #109)
                if (_gpuHydro) HopelessWater.GpuHydro.Begin(R.Centre);
                LastPatchTriangles = 0;
                if (_patch.Tris > 0)
                {
                    double fine = _patch.FineMetres(m0.Stride, R.Dx);
                    for (int t = 0; t < _patch.Tris; t++) FineTri(R, eye, _patch.T[3 * t], _patch.T[3 * t + 1], _patch.T[3 * t + 2], fine);
                    LastPatchTriangles = _patch.Tris;
                }
                _lod.List(MaxTriangles, _patch.Cells > 0 ? _patch.Skip : null);
                OwnTick(R, _lod.Sea != null && surfView != null && _lod.SeaCorners > 0);   // 2026-10-26 stage B part 2
                for (int t = 0; t < _lod.Tris; t++)
                {
                    int k = 4 * t;
                    Tri(R, _lod.Mesh[_lod.T[k]], eye, gpu, _lod.T[k + 1], _lod.T[k + 2], _lod.T[k + 3]);
                    tris++;
                }
                // 2026-11-13 the 3D water layer's surface (Cells3DGame), on the same program, inside the same pass
                if (Cells3DGame.W != null && Cells3DGame.R == R)
                {
                    var eyeC = eye; var RC = R;
                    tris += Cells3DGame.Draw((pa, pb, pc, na, nb, nc, fa, fb, fc) =>
                    {
                        _fa = fa; _fb = fb; _fc = fc; var fm = (fa + fb + fc) / 3f;
                        Emit(RC, eyeC, pa, pb, pc, na, nb, nc, 1f, Vector3.Dot(fm, (Vector3)RC.E1), Vector3.Dot(fm, (Vector3)RC.E2), 0.5, 0f);
                    }, MaxTriangles);
                }
                if (_gpuHydro) { HopelessWater.GpuHydro.End(); GpuHydroFrames++; }
                LastLod = _lod.Describe();
                if (_lod.BudgetHit) BudgetHits++;
                // 0.11.0 the surf's foam over the water, the swash up the beach (Hydro's shader only)
                SurfDriver.SurfTris = 0; SurfDriver.SwashTris = 0;
                MyStringId surfMat;
                if (gpu && surfView != null && Effects.Ours && SurfDriver.Mat(out surfMat))
                {
                    try
                    {
                        int left = HydroBillboards - FarWaterLayer.LastTriangles - tris - LastPatchTriangles;
                        SurfDriver.DrawSurf(R, _lod, eye, (mesh, v) => { Vector3 u; return CornerPos(R, mesh, v, out u); }, surfMat, _phase, _phaseUp, HydroWeather.Now, left / 2);
                        left -= SurfDriver.SurfTris;
                        SurfDriver.DrawSwash(R, eye, surfMat, _phase, _phaseUp, HydroWeather.Now, left / 2);
                    }
                    catch (Exception ex) { Log.Line("drawing the surf threw (overlay off): " + ex); SurfDriver.OverlayOff = true; }
                }
                if (gpu) Effects.CrestSpray(R, m0, eye);            // 0.9.0: spray from the finest level's crests (no new water queries)
                LastTriangles = tris;
                try { DrawBanks(R, eye); } catch (Exception ex) { Log.Line("drawing the wet banks threw (turned off): " + ex); BanksOff = true; }
                DrawMs = _sw.Elapsed.TotalMilliseconds;
            }
            catch (Exception ex) { Trip("drawing the water", ex); }
            Effects.Draw(R);                                    // 0.9.0: caustics, spray, wake froth, the underwater wash (Revale's visual5)
            RainSurface.Draw();                                 // 0.14.0: rain impacts near the eye (Revale's visual30/31)
        }

        Vector3 _var, _wind, _phaseUp = Vector3.Up; float _phase;
        // 0.10.1: the shader's roughness at a surface wind, cached at 0.05 m/s steps (a float a triangle otherwise)
        static readonly Vector3[] _varTable = new Vector3[601];
        static readonly bool[] _varHave = new bool[601];
        internal static Vector3 SurfaceVar(double wind)
        {
            int k = (int)Math.Round(Math.Max(0, Math.Min(30, wind)) * 20);
            if (!_varHave[k]) { _varTable[k] = Look.VarSamples(k / 20.0); _varHave[k] = true; }
            return _varTable[k];
        }

        static Vector3D CornerPos(Region R, SurfaceMesh mesh, int v, out Vector3 up)
        {
            int m = mesh.M, s = mesh.Stride, ci = v % m, cj = v / m;
            int ck = ci * s + (R.N + 1) * cj * s; Vector3D dir = R.CornerDir[ck];
            up = (Vector3)dir;
            var p = R.CornerPoint(ck, mesh.H[v]);
            if (mesh.Mx != null && v < mesh.Mx.Length) p += R.E1 * mesh.Mx[v] + R.E2 * mesh.My[v];   // 2026-10-25 Water's sea moves its water toward the crests
            return p;
        }

        void Tri(Region R, SurfaceMesh _mesh, Vector3D eye, bool gpu, int a, int b, int c)
        {
            Vector3 ua, ub, uc;
            // 2026-11-13 the cold coast: a triangle that touches the open sea was Hydro's flat sheet, and the
            // diagonal of that sheet was the white zipper against the waves. The sea is Water's picture.
            // A river or a pond that is not the ocean mask still draws here.
            if (R.Water != null && WaterDrawsHere(R) && (OnOpenSea(R, _mesh, a) || OnOpenSea(R, _mesh, b) || OnOpenSea(R, _mesh, c)))
            {
                LeftToWater++;
                return;
            }
            // 2026-10-21: a body Hopeless Water draws (the sea, a lake over one region) is simulated here -- a river runs into it --
            // but not drawn twice: a triangle all of whose corners are on Water's body is left to Water (its shore edge stays ours)
            if (R.Owner != null && WaterDrawsHere(R) && OwnedByWater(R, _mesh, a) && OwnedByWater(R, _mesh, b) && OwnedByWater(R, _mesh, c))
            {
                // 2026-10-26 stage B part 2 (ShoreOwn): unless its block is Hydro's by depth -- the shallows, the surf, drawn and swum here
                int qx, qy; ShoreOwn.QuadOf(_mesh, a, b, c, out qx, out qy);
                var own = OwnFor(R);
                if (own == null || !ShoreOwn.Quad(own, qx, qy)) { LeftToWater++; return; }
                KeptByDepth++;
            }
            Vector3D pa = CornerPos(R, _mesh, a, out ua), pb = CornerPos(R, _mesh, b, out ub), pc = CornerPos(R, _mesh, c, out uc);
            Vector3D mid = (pa + pb + pc) / 3.0;
            if (!gpu)
            {
                double d = (_mesh.Depth[a] + _mesh.Depth[b] + _mesh.Depth[c]) / 3.0, sp = (_mesh.Speed[a] + _mesh.Speed[b] + _mesh.Speed[c]) / 3.0;
                MyTransparentGeometry.AddTriangleBillboard(pa, pb, pc, ua, ub, uc, Vector2.Zero, Vector2.UnitX, Vector2.One, Mat, 0, pa, Colour(d, sp), MyBillboard.BlendTypeEnum.Standard);
                return;
            }
            // The water shader draws it (BillboardWater.hlsli, Look): send what it needs.
            Vector3 e1 = (Vector3)R.E1, e2 = (Vector3)R.E2;
            Vector3 na = Vector3.Normalize(ua - e1 * _mesh.Gx[a] - e2 * _mesh.Gy[a]), nb = Vector3.Normalize(ub - e1 * _mesh.Gx[b] - e2 * _mesh.Gy[b]), nc = Vector3.Normalize(uc - e1 * _mesh.Gx[c] - e2 * _mesh.Gy[c]);
            float depth = (_mesh.Depth[a] + _mesh.Depth[b] + _mesh.Depth[c]) / 3f;
            float fu = (_mesh.Ux[a] + _mesh.Ux[b] + _mesh.Ux[c]) / 3f, fz = (_mesh.Uz[a] + _mesh.Uz[b] + _mesh.Uz[c]) / 3f;
            _fa = e1 * _mesh.Ux[a] + e2 * _mesh.Uz[a]; _fb = e1 * _mesh.Ux[b] + e2 * _mesh.Uz[b]; _fc = e1 * _mesh.Ux[c] + e2 * _mesh.Uz[c];   // 2026-11-10 the current at each corner (GpuHydro)
            Emit(R, eye, pa, pb, pc, na, nb, nc, depth, fu, fz, _mesh.Stride * R.Dx, StillPlane(R, _mesh, eye, a, b, c));
            // 2026-10-21: the ice over it (its own sheet, the shader's ice branch), where the columns under its corners froze
            if (IceDriver.Field != null && IceDriver.Field.Iced > 0)
            {
                double ia = IceAtCorner(R, _mesh, a), ib = IceAtCorner(R, _mesh, b), ic = IceAtCorner(R, _mesh, c);
                if (ia + ib + ic > 3 * IceModel.MinShow) IceDriver.Tri(eye, pa, pb, pc, ua, ub, uc, ia, ib, ic, Emitter.Material(Liquids.WaterKind));
            }
        }

        internal static int LeftToWater; internal static long LeftToWaterAsked, PlayerInWaters;
        static bool WaterDrawsHere(Region R) { return R.Subtype != null && Partner.Draws(R.Subtype); }
        static bool OwnedByWater(Region R, SurfaceMesh mesh, int v)
        {
            int m = mesh.M, s = mesh.Stride, ci = Math.Min(R.N - 1, (v % m) * s), cj = Math.Min(R.N - 1, (v / m) * s);
            return WaterHasRaw(R, ci, cj);
        }
        /// <summary>The open sea in the manifest. One such corner is enough: the coarse diagonal into the bank was the zipper.</summary>
        static bool OnOpenSea(Region R, SurfaceMesh mesh, int v)
        {
            var w = R.Water;
            if (w == null) return false;
            int m = mesh.M, s = mesh.Stride, ci = Math.Min(R.N - 1, (v % m) * s), cj = Math.Min(R.N - 1, (v / m) * s);
            return w.Ocean(R.CellDir(ci, cj));
        }
        /// <summary>2026-10-26 stage B part 2: column (i, j) is Hopeless Water's to swim, fog, splash and keep awake -- its body is Water's
        /// and Water draws it there (WaterHasRaw) -- unless its block is Hydro's by depth (ShoreOwn: the shallows; Hydro draws and swims them).</summary>
        internal static bool WaterHas(Region R, int i, int j)
        {
            if (!WaterHasRaw(R, i, j)) return false;
            var own = OwnFor(R);
            return own == null || !own.Column(i, j);
        }
        /// <summary>The ownership-by-depth mask, when it is this region's.</summary>
        internal static ShoreOwnMask OwnFor(Region R) { var o = Own; return o != null && ReferenceEquals(_ownFor, R) && o.N == R.N ? o : null; }
        internal static volatile ShoreOwnMask Own; static volatile Region _ownFor;
        internal static long KeptByDepth;
        static System.Threading.Tasks.Task _ownJob; static int _ownFrames; static bool _ownLogged; static byte[] _ownDropped = new byte[0];
        /// <summary>Game thread, after the triangles are listed: rebuild the mask off the thread every 30 frames, or at once when the
        /// budget dropped a different set of blocks (those are not claimed). Published to Water as HopelessHydro.Own/1.</summary>
        void OwnTick(Region R, bool seaLive)
        {
            var dropped = _lod.DroppedBlocks ?? new byte[0];
            bool changed = !ReferenceEquals(_ownFor, R) || dropped.Length != _ownDropped.Length;
            for (int k = 0; !changed && k < dropped.Length; k++) if (dropped[k] != _ownDropped[k]) changed = true;
            if (++_ownFrames < 30 && !changed) return;
            if (_ownJob != null && !_ownJob.IsCompleted) return;
            _ownFrames = 0;
            var d = (byte[])dropped.Clone(); _ownDropped = d;
            bool draws = R.Owner != null && WaterDrawsHere(R);
            var owner = R.Owner; var b = R.Basin; double min = SurfaceMesh.DrawMin;
            _ownJob = System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    var m = ShoreOwn.Build(b, owner, draws, seaLive, d, min); _ownFor = R; Own = m;
                    if (m.Owned > 0 && !_ownLogged) { _ownLogged = true; Log.Line("the shallows: " + ShoreOwn.Describe(m) + " -- Hydro draws and swims them, Hopeless Water its deep water"); }
                }
                catch (Exception ex) { Log.Line("ownership by depth threw (Water draws its bodies whole again): " + ex); ShoreOwn.On = false; Own = null; }
            });
        }
        /// <summary>Stage 3: column (i, j) is Hopeless Water's to draw and swim -- its body is Water's (the manifest's owner),
        /// Water draws this planet, and Water's tile is there with its moving surface reaching it (Partner.Near). Else Hydro's.</summary>
        internal static bool WaterHasRaw(Region R, int i, int j)
        {
            int c = R.Basin.Index(i, j);
            if (R.Owner == null || R.OwnerAt(c) != 1 || !WaterDrawsHere(R)) return false;
            // stage 3 step 4: asked for every corner of every triangle a frame (and by the swimmer, the rain, the sound): the
            // answer is kept a frame per column (Water's tiles and its reach change far slower than that)
            var st = _whStamp; var va = _whVal;
            if (st == null || st.Length != R.Basin.D.Length || !ReferenceEquals(_whFor, R)) { _whStamp = st = new int[R.Basin.D.Length]; _whVal = va = new bool[st.Length]; _whFor = R; }
            int e = _whEpoch;
            if (st[c] == e) { WaterHasCached++; return va[c]; }
            var d = R.CellDir(i, j);
            bool y = Partner.Near(R.Subtype, R.BodyAt(d), d, 0);
            va[c] = y; st[c] = e;
            return y;
        }
        static int[] _whStamp; static bool[] _whVal; static Region _whFor; static int _whEpoch = 1;
        internal static long WaterHasCached;
        /// <summary>A new frame: WaterHas asks Water again.</summary>
        internal static void WaterHasNewFrame() { _whEpoch++; if (_whEpoch == int.MaxValue) { _whEpoch = 1; _whStamp = null; } }

        /// <summary>The ice at a mesh corner: the column at that corner (clamped into the grid).</summary>
        static double IceAtCorner(Region R, SurfaceMesh mesh, int v)
        {
            int m = mesh.M, s = mesh.Stride, ci = Math.Min(R.N - 1, (v % m) * s), cj = Math.Min(R.N - 1, (v / m) * s);
            return IceDriver.At(R, R.Basin.Index(ci, cj));
        }

        /// <summary>One fine triangle of the ripple patch (vertex indices into _patch).</summary>
        void FineTri(Region R, Vector3D eye, int a, int b, int c, double cell)
        {
            Vector3 ua, ub, uc;
            Vector3D pa = PatchPos(R, a, out ua), pb = PatchPos(R, b, out ub), pc = PatchPos(R, c, out uc);
            Vector3 e1 = (Vector3)R.E1, e2 = (Vector3)R.E2;
            Vector3 na = Vector3.Normalize(ua - e1 * _patch.Gx[a] - e2 * _patch.Gy[a]), nb = Vector3.Normalize(ub - e1 * _patch.Gx[b] - e2 * _patch.Gy[b]), nc = Vector3.Normalize(uc - e1 * _patch.Gx[c] - e2 * _patch.Gy[c]);
            float depth = (_patch.Dep[a] + _patch.Dep[b] + _patch.Dep[c]) / 3f;
            float fu = (_patch.Ux[a] + _patch.Ux[b] + _patch.Ux[c]) / 3f, fz = (_patch.Uz[a] + _patch.Uz[b] + _patch.Uz[c]) / 3f;
            _fa = e1 * _patch.Ux[a] + e2 * _patch.Uz[a]; _fb = e1 * _patch.Ux[b] + e2 * _patch.Uz[b]; _fc = e1 * _patch.Ux[c] + e2 * _patch.Uz[c];
            Emit(R, eye, pa, pb, pc, na, nb, nc, depth, fu, fz, cell, Look.NoCrest);   // the ripple patch: no swell crests on it
        }

        /// <summary>2026-10-21 (Revale's visual22): the still-water plane under a triangle for crest foam -- its corners as BUILT
        /// (SurfaceMesh.H0, before the swell is laid on), as an offset from the eye along the triangle's up (Emit's 'up').
        /// Without built heights there is no crest to measure: Look.NoCrest.</summary>
        static float StillPlane(Region R, SurfaceMesh mesh, Vector3D eye, int a, int b, int c)
        {
            if (mesh.H0 == null || mesh.H0.Length < mesh.H.Length) return Look.NoCrest;
            Vector3 ua, ub, uc;
            Vector3D sa = BuiltPos(R, mesh, a, out ua), sb = BuiltPos(R, mesh, b, out ub), sc = BuiltPos(R, mesh, c, out uc);
            Vector3D mid = (CornerPos(R, mesh, a, out ua) + CornerPos(R, mesh, b, out ub) + CornerPos(R, mesh, c, out uc)) / 3.0;
            Vector3 up = (Vector3)Vector3D.Normalize(mid - R.Centre);       // exactly Emit's up
            return Look.StillPlane((sa + sb + sc) / 3.0, eye, up);
        }

        static Vector3D BuiltPos(Region R, SurfaceMesh mesh, int v, out Vector3 up)
        {
            int m = mesh.M, s = mesh.Stride, ci = v % m, cj = v / m;
            int ck = ci * s + (R.N + 1) * cj * s; Vector3D dir = R.CornerDir[ck];
            up = (Vector3)dir;
            return R.CornerPoint(ck, mesh.H0[v]);
        }

        Vector3D PatchPos(Region R, int q, out Vector3 up)
        {
            Vector3D o, dir; R.Column(_patch.X[q], _patch.Y[q], out o, out dir);
            up = (Vector3)dir;
            return o + dir * (R.R0 + _patch.H[q]);
        }

        /// <summary>A water triangle for the shader: corners, their surface normals, depth, current, and how
        /// fine the mesh is there (metres a cell).</summary>
        Vector3 _fa, _fb, _fc; bool _gpuHydro;   // 2026-11-10 the corners' current for the next Emit; this frame on Hydro's own GPU program
        internal static long GpuHydroFrames; internal static bool LastGpuHydro;   // 2026-11-10 probe: this frame on Hydro's own GPU program
        void Emit(Region R, Vector3D eye, Vector3D pa, Vector3D pb, Vector3D pc, Vector3 na, Vector3 nb, Vector3 nc, float depth, float fu, float fz, double cell, float still)
        {
            Vector3D mid = (pa + pb + pc) / 3.0;
            Vector3 up = (Vector3)Vector3D.Normalize(mid - R.Centre);
            Vector3 e1 = (Vector3)R.E1, e2 = (Vector3)R.E2;
            // 0.10.1: the roughness this water's own sea has (fetch and depth, WeatherModel.EquivalentWind), not the open
            // sea's at the weather's wind -- a river, a pond or a 1 m shallow no longer shows ocean chop and whitecaps.
            Vector3 var = _var;
            byte kind = Liquids.WaterKind;
            {
                int ci, cj; double ch;
                if (R.Cell(mid, out ci, out cj, out ch))
                {
                    int cc = R.Basin.Index(ci, cj);
                    if (!HydroWeather.Off) var = SurfaceVar(HydroWeather.Field.WindAt(cc, HydroWeather.U10));
                    kind = R.Liquid != null ? R.LiquidAt(cc) : Liquids.WaterKind;
                    kind = Emitter.Drawable(kind);
                }
            }
            // the encoding itself is shared with Hopeless Water (worlds/Emitter.cs); 2026-11-10 Hydro's own GPU program when it is ready
            // (HopelessWater.GpuHydro: the current at each corner, the flow map), else the billboards as before
            if (_gpuHydro) Emitter.TriGpu(pa, pb, pc, na, nb, nc, up, var, still, depth, e1 * fu + e2 * fz, _fa, _fb, _fc, cell, _wind, _phaseUp, _phase, HydroWeather.Off ? 0 : HydroWeather.RainLvl, kind);
            else Emitter.Tri(eye, pa, pb, pc, na, nb, nc, up, var, still, depth, e1 * fu + e2 * fz, cell, _wind, _phaseUp, _phase, HydroWeather.Off ? 0 : HydroWeather.RainLvl, kind);
        }

        /// <summary>Debug colour, premultiplied: pale and clear where shallow, blue where deep, whiter where fast.</summary>
        internal static Vector4 Colour(double depth, double speed)
        {
            double t = Math.Min(1.0, depth / 4.0), f = Math.Min(1.0, speed / 2.0) * 0.6;
            double r = 0.55 + (0.05 - 0.55) * t, g = 0.80 + (0.25 - 0.80) * t, bl = 0.85 + (0.40 - 0.85) * t;
            r += (0.92 - r) * f; g += (0.96 - g) * f; bl += (1.0 - bl) * f;
            double a = 0.45 + 0.40 * t + 0.15 * f;
            return new Vector4((float)(r * a), (float)(g * a), (float)(bl * a), (float)a);
        }
    }
}
