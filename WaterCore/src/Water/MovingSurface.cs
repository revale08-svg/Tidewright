// THE MOVING SURFACE. The owner, 2026-10-15: "I will accept nothing less than a moving surface."
//
// Every frame the visible part of each lake is drawn fresh: a projected grid (ProjectedGrid) laid over
// the screen and dropped onto the water, each vertex raised by the lake's own waves (WaveSpectrum,
// from the wind and the fetch) and the ripples bodies make (Ripples), each triangle shaded as water
// from where the eye is (WaterLook), and handed to the engine as a triangle billboard -- the one
// route in Space Engineers for geometry that changes every frame, drawn by Transparent\Billboards.hlsl
// with no back-face culling (MyBillboardRenderer sets NocullRasterizerState), so it is seen from above
// and from below. The swimmer reads the same surface (WaterBody), so what you see is what you float in.
//
// Ripples: the player's lake carries a ripple field around the player; a body crossing the surface
// pushes water -- down into it, out around it, ahead of it and behind it -- and the rings run outward.
//
// Under the water the engine's fog is set from the water (IMyWeatherEffects overrides: Content\Shaders\
// Lighting\Fog.hlsli is fog = mult * (1 - exp(-dist * density)), Beer-Lambert in the density), and put
// back the moment the eye is out.
//
// If anything here throws, the moving surface is switched off for the run and every lake is rebuilt
// as the still glass sheet of 0.4.0, so there is always water to see.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Character;
using Sandbox.Game.World;
using Sandbox.ModAPI;
using VRage.Game.Components;
using VRage.Utils;
using VRageMath;
using VRageRender;
using W = HopelessWorlds;
using HopelessWorlds;

namespace HopelessWater
{
    [MySessionComponentDescriptor(MyUpdateOrder.BeforeSimulation)]
    public class MovingSurface : MySessionComponentBase
    {
        internal const int Cols = 112, Rows = 78, MaxTriangles = 40000;
        internal const double MaxRange = 6000, WeatherEvery = 10;
        internal static volatile string Fault;
        /// <summary>Drawing this session: the component was loaded by the game (plugin session components
        /// are registered from the plugin's assembly, MySession.RegisterComponentsFromAssemblies) and has
        /// not failed. Until then -- or if the game never loads it -- the still sheet is drawn.</summary>
        internal static bool Active { get { return Running && Fault == null && RenderBridge.Ready; } }
        /// <summary>2026-10-29 (Torch): the bodies' tiles may be built -- drawn (Active), or on a dedicated server where nothing is drawn but
        /// the server needs the water for grids, the voxel ice and swimmers (HopelessWorlds.Net.Dedicated).</summary>
        internal static bool Tiles { get { return Active || (HopelessWorlds.Net.Dedicated && Running && Fault == null); } }
        internal static volatile bool Running;
        internal static string MaterialName { get { return Brand.WaterMaterial + "_Surface"; } }

        // Readouts.
        internal static int LastTriangles, LastLakes, LastVertices, BudgetHits, Frames;
        internal static double LastMs, SumMs; internal static int SumN;
        internal static bool Underwater;
        // Independent artistic controls: transmission/sun loss and scattered water colour.
        // The latter changes the veil's light, not the view-distance coefficient.
        internal static double DirectLoss = .8, ScatteredLight = 1.25;
        internal static string LastNote = "not drawn yet";

        readonly ProjectedGrid _grid = new ProjectedGrid(Cols, Rows);
        readonly NearGrid _near = new NearGrid();
        double _cellAngle;
        bool _gpuOwns;
        readonly WaterLook.SkyTable _sky = new WaterLook.SkyTable();
        static readonly Vector3D Body = WaterLook.Body();
        SurfaceFrame _frame;
        bool _gpu; Vector3 _wind, _varSamples, _phaseUpV; float _phaseCode;
        double _placeMs, _placeSum;
        readonly List<WaterLake> _iceWant = new List<WaterLake>();
        internal static long GpuDrawn, GpuSkipped, IceToWorker, CpuMeshed, GpuWaiting;
        internal const double PendingFallbackS = 120;
        static double _pendingSince = -1; static bool _pendingTold;
        /// <summary>True once the GPU water has been starting for PendingFallbackS without drawing: then the CPU fallback draws the lakes.</summary>
        static bool PendingTooLong()
        {
            double now = WaterBody.Time;
            if (!GpuWater.Pending) { _pendingSince = -1; return false; }
            if (_pendingSince < 0) _pendingSince = now;
            bool late = now - _pendingSince > PendingFallbackS;
            if (late && !_pendingTold) { _pendingTold = true; Log.Line("moving surface: the GPU water is still not drawing after " + PendingFallbackS + " s (no fault) -- the CPU draws the lakes on the game thread until it does"); }
            return late;
        }   // 2026-10-31 probe: which path each lake took, every frame
        static IceSpan[] _icePub;
        static int _icePubN;
        static double _iceMs;
        static int _iceTold;
        static Task _iceTask;
        const int IceCap = 8000;
        struct IceSpan { public Vector3D Pa, Pb, Pc; public Vector3 Ua, Ub, Uc; public double Ha, Hb, Hc, Density, Rot; }   // Rot: 2026-10-29 spring's candling (SeaIce.Rot)
        MyStringId _mat, _foamMat;
        double _lastLog;
        bool _fogSet;
        readonly Stopwatch _sw = new Stopwatch();

        public override void LoadData()
        {
            Running = true; Fault = null; Frames = 0; BudgetHits = 0; SumMs = 0; SumN = 0; _lastLog = 0;
            _lakeWeatherAt.Clear();
            _lakeWindGen.Clear();
            _weatherCursor = 0;
            _mat = MyStringId.GetOrCompute(MaterialName);
            // 0.7.0: Revale's own shader material (_SurfaceFoam7, his detail atlas) is not requested: the shared water material
            // carries the same atlas (W.Look.SurfaceTexture).
            int n = (Cols + 1) * (Rows + 1);
            _frame = new SurfaceFrame(n);
            if (W.Net.Dedicated) { Log.Line("moving surface: on a dedicated server -- the water's tiles, waves and ice, nothing drawn"); return; }   // 2026-10-29 (Torch)
            RenderBridge.RequestTransparent(MaterialName, WaterMaterials.Surface);
            // 0.7.0: with the shader, the shared Hopeless Worlds surface (Hydro's encoding and shader, Revale's visual43 merged into
            // it), one material per liquid, the detail atlas on water's (Look.WriteDetail at init)
            W.RenderHook.RequestTransparent(W.Look.MaterialName, () => W.Look.Material(W.MoonLight.Code));
            W.RenderHook.RequestTransparent(W.Look.MethaneMaterialName, () => W.Look.MethaneMaterial(W.MoonLight.Code));
            W.RenderHook.RequestTransparent(W.Look.BloomMaterialName, () => W.Look.BloomMaterial(W.MoonLight.Code));
            Log.Line("moving surface: on -- " + Cols + " x " + Rows + " projected grid per lake, near " + NearGrid.N + " x " + NearGrid.Step.ToString("0.0") + " m, at most " + MaxTriangles + " triangles a frame, out to " + MaxRange + " m; waves from the wind (JONSWAP), ripples around you");
        }

        static int _lastWindGen = -1; // C2: tracks CalmWind.OverrideGen; forces rebuild on /water wind (bypasses weather throttle)
        static readonly Dictionary<WaterLake, double> _lakeWeatherAt = new Dictionary<WaterLake, double>(32);
        static readonly Dictionary<WaterLake, int> _lakeWindGen = new Dictionary<WaterLake, int>(32);
        static int _weatherCursor;
        static WaveSet _openSea;
        static long _openPlanet;
        static int _openEpoch;
        static void ForgetSea() { _openSea = null; _openPlanet = 0; _openEpoch = 0; }

        protected override void UnloadData()
        {
            try { ClearFog(); } catch { }
            Running = false;
            ForgetSea();
            _lakeWeatherAt.Clear();
            _lakeWindGen.Clear();
            _weatherCursor = 0;
            try { FftSeaDrive.EndSession(); } catch { }
            try { BedReadDrive.Stop(); } catch { }
            try { GpuSurfDrive.Reset(); } catch { }
            try { GpuWakeDepth.Reset(); } catch { }
            try { GpuWater.SessionEnding(); } catch { }
            try { HopelessWorlds.UnderwaterState.Clear(); } catch { }
        }

        void Trip(string where, Exception ex)
        {
            if (Fault != null) return;
            Fault = where + ": " + ex.Message;
            Log.Line("moving surface: switched OFF for this run -- " + where + " threw " + ex);
            try { ClearFog(); } catch { }
            Plugin.Say("the moving water surface switched off for this run -- lakes go back to the still sheet. The log has why.");
            Plugin.RebuildAll("the moving surface switched off");
        }

        // ------------------------------------------------------------------ 60 Hz: time, wind, ripples, fog

        public override void UpdateBeforeSimulation()
        {
            W.FrameProbe.Tick();                                 // 2026-10-26: the whole game tick, and this plugin's share of it
            long t0 = W.FrameProbe.Now(); long a0 = W.FrameProbe.Alloc();
            try { UpdateInner(); } finally { W.FrameProbe.Add("moving surface update", t0, a0); }
        }
        void UpdateInner()
        {
            if (Fault != null) return;
            try
            {
                var session = MySession.Static;
                if (session == null) return;
                WaterBody.Time = W.Net.WorldSeconds();                // 2026-10-29: the server's clock on a player's plugin (the waves match the server's)
                double t = WaterBody.Time;
                int curWindGen = W.CalmWind.OverrideGen;
                if (curWindGen != _lastWindGen)
                {
                    _lastWindGen = curWindGen;
                    _lakeWeatherAt.Clear();
                }
                // v0.2.21: stagger per-lake weather checks with round-robin fairness and cap non-nearest
                // WaveSpectrum.Build to at most 1 per tick across both initial builds and weather/wind rebuilds.
                var allLakes = WaterBody.All;
                WaterLake nearest = null; double nearDist = double.MaxValue;
                var cam0 = !W.Net.Dedicated && MyAPIGateway.Session != null && MyAPIGateway.Session.Camera != null
                    ? MyAPIGateway.Session.Camera.WorldMatrix.Translation : (Vector3D?)null;
                for (int i = 0; i < allLakes.Length; i++)
                {
                    var lk = allLakes[i];
                    if (lk.Sheet == null || lk.Sheet.Grid == null) continue;
                    var lg = lk.Sheet.Grid;
                    double d = cam0.HasValue ? Vector3D.Distance(cam0.Value, lk.Centre + lg.Up * (lg.R0 + lk.Sheet.Level)) : 0;
                    if (d < nearDist) { nearDist = d; nearest = lk; }
                }
                int nonNearestRebuildsThisTick = 0;
                int nLakes = allLakes.Length;
                int start = nLakes > 0 ? (_weatherCursor % nLakes) : 0;
                bool deferredAny = false;
                for (int k = 0; k < nLakes; k++)
                {
                    var lake = allLakes[(start + k) % nLakes];
                    if (lake.Sheet != null && SeaIce.Frozen(lake.Sheet))
                    {
                        if (lake.Waves != null) { lake.Waves = null; lake.OldWaves = null; Log.Line("moving surface: " + lake.Name + " is frozen over -- its waves stop"); }
                        continue;
                    }
                    if (lake.Sheet == null) continue;
                    bool isNearest = ReferenceEquals(lake, nearest);
                    bool wasNull = lake.Waves == null;
                    int lakeGen;
                    bool lakeWindChanged = !_lakeWindGen.TryGetValue(lake, out lakeGen) || lakeGen != curWindGen;
                    double dueAt;
                    bool hasDue = _lakeWeatherAt.TryGetValue(lake, out dueAt);
                    if (!hasDue && !wasNull && !lakeWindChanged)
                    {
                        dueAt = t + LakeWeatherPacing.StaggerOffset(lake.Body, WeatherEvery);
                        _lakeWeatherAt[lake] = dueAt;
                        hasDue = true;
                    }
                    bool weatherDue = hasDue && t >= dueAt;
                    if (wasNull || weatherDue || lakeWindChanged)
                    {
                        if (!isNearest && nonNearestRebuildsThisTick >= 1)
                        {
                            if (!hasDue) _lakeWeatherAt[lake] = t;
                            deferredAny = true;
                            continue;
                        }
                        bool built = Wind(lake, t, lakeWindChanged);
                        _lakeWindGen[lake] = curWindGen;
                        _lakeWeatherAt[lake] = t + WeatherEvery + LakeWeatherPacing.StaggerOffset(lake.Body, 2.0);
                        if (!isNearest && built) nonNearestRebuildsThisTick++;
                    }
                }
                if (deferredAny && nLakes > 0) _weatherCursor = (_weatherCursor + 1) % nLakes;
                if (_lakeWeatherAt.Count > nLakes + 16)
                {
                    _lakeWeatherAt.Clear();
                    _lakeWindGen.Clear();
                }
                if (!W.Net.Dedicated) { Ripple(); Fog(); SeasonDemo.Tick(); }          // 2026-10-29: a server has no camera, nothing to ripple or fog
                long tv = W.FrameProbe.Now(); VoxelIce.Update(t); W.FrameProbe.Add("voxel ice", tv);
                if (VoxelIce.Active) SeaIceSolid.Clear(); else SeaIceSolid.Update(t);   // stage 3: walkable sea ice under the player
            }
            catch (Exception ex) { Trip("the surface update", ex); }
        }

        /// <summary>Waves for a lake from the wind there: built once, rebuilt (crossfaded) when the weather's
        /// wind changes by more than 5 %, or - when Hopeless Volumetrics is driving - when its wind changes by
        /// more than 5 % or TURNS by more than ten degrees.
        ///
        /// 2026-10-25, the weather bridge (worlds/VolWeather.cs): with Volumetrics loaded the wind over the water
        /// is a simulated field rather than the game's wind MULTIPLIER on a chosen 5 m/s, and it has a real
        /// DIRECTION. That direction is the one worth having: WaveModel.WindFor is a smooth spatial field of two
        /// slow sines, deliberately stable per lake so a lake keeps its wind between sessions (0.3.0 hashed the
        /// centre and the owner's lake read 213 degrees one session and 312 the next), but it does not turn when
        /// the weather turns, because it has no weather in it. Now it can.
        ///
        /// WHAT IS DELIBERATELY NOT CHANGED: SeaWind's latitude profile still sets the floor, so the owner's
        /// choice of permanently rough storm belts survives - the bridge's wind may RAISE the sea's own and
        /// never lowers it, which is the rule that was already there. And with no Volumetrics loaded every line
        /// below behaves exactly as before.
        ///
        /// A TURN HAS TO BE GATED or this rebuilds every frame: the spectrum is an FFT and crossfading it is not
        /// free. Ten degrees is about the angular resolution a directional spectrum has anyway.</summary>
        /// <summary>An angle difference folded into -pi..pi, so a wind turning through north does not read as
        /// a 350 degree turn and rebuild the spectrum for nothing.</summary>
        static double WrapPi(double a)
        {
            while (a > Math.PI) a -= 2 * Math.PI;
            while (a < -Math.PI) a += 2 * Math.PI;
            return a;
        }

        static bool Wind(WaterLake lake, double t, bool windOverrideChanged = false)
        {
            var g = lake.Sheet.Grid;
            Vector3D mid = lake.Centre + g.Up * (g.R0 + lake.Sheet.Level);
            double mult = 1;
            try
            {
                var w = MySession.Static.GetComponent<Sandbox.Game.SessionComponents.MySectorWeatherComponent>();
                if (w != null) mult = w.GetWindMultiplier(mid);
            }
            catch { mult = 1; }
            if (!(mult >= 0) || mult > 10) mult = 1;

            bool vol = W.VolWeather.Read(mid);
            double volU10 = vol ? W.VolWeather.At(W.VolWeather.WindSpeed) : double.NaN;
            double volHeading = vol ? W.VolWeather.At(W.VolWeather.WindHeading) : double.NaN;

            bool isOcean = (lake.Body == -1 || (lake.Body == -2 && lake.Name != null && lake.Name.StartsWith("ocean", StringComparison.Ordinal)))
                && lake.Liquid == W.Liquids.WaterKind;
            double u10 = isOcean ? W.CalmWind.OceanWind(mid - lake.Centre, t, mult, vol ? volU10 : double.NaN)
                                 : W.CalmWind.LakeWind(mid - lake.Centre, t, mult, vol ? volU10 : double.NaN);

            if (lake.Waves != null && !windOverrideChanged)
            {
                if (vol)
                {
                    double was = lake.VolWind;
                    double turned = Math.Abs(WrapPi(volHeading - lake.WindAngle));
                    if (!double.IsNaN(was)
                        && Math.Abs(volU10 - was) <= 0.05 * Math.Max(0.1, was)
                        && turned <= 10 * Math.PI / 180
                        && Math.Abs(u10 - lake.Waves.U10) <= 0.35
                        && Math.Abs(u10 - lake.Waves.U10) <= 0.12 * Math.Max(0.1, lake.Waves.U10))
                        return false;
                }
                else if (double.IsNaN(lake.VolWind)
                         && Math.Abs(mult - lake.WeatherWind) <= 0.05 * Math.Max(0.1, lake.WeatherWind)
                         && Math.Abs(u10 - lake.Waves.U10) <= 0.35
                         && Math.Abs(u10 - lake.Waves.U10) <= 0.12 * Math.Max(0.1, lake.Waves.U10))
                    return false;
            }
            if (vol) lake.WindAngle = volHeading;
            if (lake.Waves == null)
            {
                if (!vol) lake.WindAngle = WaveModel.WindFor(g.Up, g.R0);
                double grav = 9.81;
                try { grav = Sandbox.Game.GameSystems.MyGravityProviderSystem.CalculateNaturalGravityInPoint(mid).Length(); } catch { }
                if (!(grav > 0.1)) grav = 9.81;
                lake.Gravity = grav;
            }
            if (lake.Shore == null) lake.Shore = lake.Sheet.PrebuiltShore ?? new ShoreWaveField(lake.Sheet);
            int wetCells = lake.Sheet.Wet != null ? lake.Sheet.WetCells : 0;
            double rawFetch = double.IsNaN(lake.FetchM) ? WaveSpectrum.Fetch(lake.Sheet, lake.WindAngle) : lake.FetchM;
            bool seaBody = lake.Body == -1 || lake.Body == -2;
            long planet = lake.PlanetId != 0 ? lake.PlanetId : (SheetLakes.Surf != null ? SheetLakes.Surf.PlanetId : 0);
            if (seaBody && _openSea != null && _openEpoch == FftSeaDrive.Epoch && (_openPlanet == 0 || planet == 0 || _openPlanet == planet)
                && (lake.Waves == null || (WaveSpectrum.RejectSeaFetch(lake.Body, wetCells, rawFetch) && lake.Waves.Fetch < WaveSpectrum.SeaFetchMin)))
            {
                if (double.IsNaN(W.CalmWind.OverrideU10) && Math.Abs(_openSea.U10 - u10) <= 0.10 * Math.Max(0.1, _openSea.U10)
                    && (rawFetch >= WaveSpectrum.SeaFetchMin && rawFetch > _openSea.Fetch * 1.25))
                {
                    lake.Waves = WaveSet.Carry(_openSea, lake.Shore);
                    lake.U10 = _openSea.U10;
                    lake.FetchM = _openSea.Fetch;
                    return false;
                }
            }
            if (seaBody && WaveSpectrum.RejectSeaFetch(lake.Body, wetCells, rawFetch) && lake.Waves != null && lake.Waves.Fetch >= WaveSpectrum.SeaFetchMin)
                return false;
            double prevFetch = lake.Waves != null ? lake.Waves.Fetch : double.NaN;
            double fetch = WaveSpectrum.HoldSeaFetch(lake.Body, wetCells, rawFetch, SheetLakes.SeaFetch, prevFetch);
            if (seaBody && WaveSpectrum.RejectSeaFetch(lake.Body, wetCells, rawFetch))
            {
                if (!double.IsNaN(W.CalmWind.OverrideU10))
                {
                    // never override user's explicit u10 with openSea.U10 or BodyWind=5.0
                }
                else if (lake.Waves != null && lake.Waves.U10 >= 0.5) u10 = lake.Waves.U10;
                else if (!double.IsNaN(lake.U10) && lake.U10 >= 0.5) u10 = Math.Max(u10, lake.U10);
                else u10 = Math.Max(u10, SheetLakes.BodyWind);
            }
            int seed = unchecked((int)((long)Math.Floor(mid.X) * 73856093L ^ (long)Math.Floor(mid.Y) * 19349663L ^ (long)Math.Floor(mid.Z) * 83492791L));
            var ws = WaveSpectrum.Build(u10, fetch, lake.Gravity, lake.WindAngle, seed);
            ws.Shore = lake.Shore;
            bool first = lake.Waves == null;
            lake.OldWaves = first ? null : lake.Waves;
            lake.Waves = ws; lake.WeatherWind = mult; lake.VolWind = volU10; lake.U10 = u10;
            lake.BlendStart = first ? double.NegativeInfinity : t;
            bool tinyTile = lake.Sheet != null && lake.Sheet.Grid != null && lake.Sheet.Grid.N * lake.Sheet.Grid.Cell < 1000.0;
            if (seaBody && ws.Fetch >= WaveSpectrum.SeaFetchMin && !tinyTile) { _openSea = ws; _openPlanet = planet; _openEpoch = FftSeaDrive.Epoch; }

            Log.Line("moving surface: " + lake.Name + " waves -- wind " + u10.ToString("0.0") + " m/s (weather x" + mult.ToString("0.00") + ") from " + (lake.WindAngle * 180 / Math.PI).ToString("0")
                     + " deg over a fetch of " + fetch.ToString("0") + " m, g " + lake.Gravity.ToString("0.00") + ": significant height " + ws.Hs.ToString("0.000") + " m (wind " + ws.WindHs.ToString("0.000") + ", swell " + ws.SwellHs.ToString("0.000") + "), wind peak period " + ws.Tp.ToString("0.00")
                     + " s, peak wavelength " + ws.PeakLambda.ToString("0.00") + " m" + (ws.FullyDeveloped ? " (fully developed)" : " (fetch-limited)") + "; " + ws.N + " wave bands"
                     + (first ? "" : "; crossfading from the old waves over " + WaterLake.BlendSeconds + " s"));
            return true;
        }

        /// <summary>The player's lake carries the ripples; the player's body pushes them.</summary>
        void Ripple()
        {
            var ctl = MyAPIGateway.Session != null ? MyAPIGateway.Session.ControlledObject : null;
            var ch = ctl != null ? ctl.Entity as MyCharacter : null;
            Vector3D at = ch != null ? ch.PositionComp.GetPosition() : (MyAPIGateway.Session != null && MyAPIGateway.Session.Camera != null ? MyAPIGateway.Session.Camera.Position : Vector3D.Zero);
            var w = WaterBody.At(at);
            var lake = w.Hit && !w.Frozen && w.Owner != null && w.Owner.Sheet != null && w.Depth > -30 ? w.Owner : null;   // no ripples under ice
            foreach (var l in WaterBody.All) if (l != lake && l.Ripples != null) l.Ripples = null;
            if (lake == null) return;
            var xy = lake.Plane(at);
            if (lake.Ripples == null) { var r = new Ripples(); r.Reset(xy.X, xy.Y, lake); lake.Ripples = r; }
            var rp = lake.Ripples;
            rp.Follow(xy.X, xy.Y);
            if (ch != null && !ch.IsDead && ch.Parent == null && ch.Physics != null)
            {
                Vector3D up = w.Up;
                Vector3 v = ch.Physics.LinearVelocity;
                double vUp = Vector3D.Dot(v, up);
                Vector3D vh = v - up * vUp;
                var def = ch.Definition;
                double H = def != null && def.CharacterHeight > 1f ? def.CharacterHeight : 1.8;
                double feet = w.Depth;                    // m of the body under the surface
                if (feet > 0 && feet < H)                  // the body crosses the surface
                {
                    double vol = Math.Max(0.02, ch.BaseMass / SwimModel.BodyDensity);
                    double z = feet, sh = SwimModel.ShoulderAt * H;
                    double area = z <= sh ? vol * (1 - SwimModel.HeadShare) / sh : vol * SwimModel.HeadShare / (H - sh);   // waterline area, m2
                    double dt = Ripples.Step;
                    // Going down: the body takes the place of water, which rises around it (and the reverse).
                    double dv = -area * vUp * dt;
                    if (Math.Abs(dv) > 1e-6) rp.Push(xy.X, xy.Y, 0.8, dv);
                    // Moving through it: water piles ahead and drops behind (a strip 0.45 m wide, 0.3 m deep -- CHOSEN).
                    double sp = vh.Length();
                    if (sp > 0.05)
                    {
                        var dir = lake.Plane(at + vh / sp * 0.4) - xy;
                        double q = 0.45 * 0.3 * sp * dt;
                        rp.Push(xy.X + dir.X, xy.Y + dir.Y, 0.35, q);
                        rp.Push(xy.X - dir.X, xy.Y - dir.Y, 0.35, -q);
                    }
                }
            }
            rp.Tick();
        }

        static WaterType _fogType = (WaterType)255;
        /// <summary>2026-10-31 the type of the water the camera is in: a manifest lake's, the sea's where it is (offshore), else the default.</summary>
        internal static WaterType OpticsType(WaterLake lake, Vector3D at)
        {
            var m = SheetLakes.ManifestOn ? SheetLakes.Man : null;
            if (m == null || lake == null) return WaterOptics.Default;
            if (lake.Body >= 0 && m.Lakes != null && lake.Body < m.Lakes.Length) return WaterOptics.Classify(WaterOptics.LakeFacts(m, lake.Body));
            return WaterOptics.SeaHere(m, Vector3D.Normalize(at - lake.Centre));
        }

        void Fog()
        {
            var cam = MyAPIGateway.Session != null ? MyAPIGateway.Session.Camera : null;
            var we = MyAPIGateway.Session != null ? MyAPIGateway.Session.WeatherEffects : null;
            if (cam == null || we == null) return;
            var w = DisplayedSea.VisualAt(cam.Position);   // 0.1.3: depth under the surface the GPU draws (displayed pair, presentation clock, chop); WaterBody.At stays for physics
            // 5 cm each way before switching (CHOSEN): with the eye right at the moving surface the fog
            // otherwise flips with every passing ripple (0.6.0 log: a dozen switches in three seconds).
            if (w.Hit && w.Owner != null)
            {
                HopelessWorlds.DryRoom.Tick(cam.Position);
                // 0.10.3 (from 0.10.2): the sea's own depth stays -- in a drained room the fog is kept (tagged as the room's,
                // so the patched fog does not paint the room) for the water seen through its windows
            }
            var opticsPub = w.Hit && w.Owner != null ? WaterOptics.Of(OpticsType(w.Owner, cam.Position)) : WaterOptics.Of(WaterOptics.Default);
            Vector3 huePub, sigPub;
            WaterOptics.CoastalDeep(opticsPub, Math.Max(0, w.Depth), out huePub, out sigPub);
            long planetId = w.Owner != null && w.Owner.PlanetId != 0
                ? w.Owner.PlanetId
                : (SheetLakes.Surf != null ? SheetLakes.Surf.PlanetId : 0);
            if (planetId == 0)
            {
                var closest = MyGamePruningStructure.GetClosestPlanet(cam.Position);
                if (closest != null) planetId = closest.EntityId;
            }
            double ampPub = 0;
            if (w.Hit && w.Owner != null)
            {
                var fft = FftSeaDrive.For(w.Owner);
                if (fft != null && fft.Cur != null) ampPub = 2.0 * fft.Cur.Rms;
                else if (w.Owner.Waves != null) ampPub = 0.5 * w.Owner.Waves.Hs;
            }
            bool inDryRoom = W.DryRoom.Glass || GridWaterMask.Contains(cam.Position);
            bool under = w.Hit && w.Owner != null && w.Owner.Sheet != null &&
                w.Depth > DisplayedSea.UnderwaterEpsilon &&
                (W.DryRoom.Glass || !GridWaterMask.Contains(cam.Position));
            if (under || !HopelessHydro.HydroSession.Underwater)
                HopelessWorlds.UnderwaterState.Publish(w.Hit ? w.Depth : -1e3, ampPub, w.Hit ? w.SurfaceRadius : 0, planetId, huePub, sigPub, inDryRoom, cam.Position, under && !inDryRoom);
            Underwater = under;
            if (under)
            {
                // Colour: the deep water's own colour, made a fog brightness of 0.08 at its bluest (CHOSEN),
                // dimmed as the sun goes down. Density: the green extinction, so half the light is gone in 5.8 m.
                Vector3D sun = (Vector3D)MySector.DirectionToSunNormalized;
                double day = Math.Max(0.05, Math.Min(1, (Vector3D.Dot(sun, w.Up) + 0.1) / 0.4));
                double immersion = Revale.WaterVisuals.VisualSupport.Immersion;
                double submerged = Math.Max(0, 1 - Math.Exp(-Math.Max(0,w.Depth) / 2));
                // stage 3: under methane or the bloom (a manifest body's liquid) the engine's own fog, untagged, as in Hydro (LiquidFog)
                Vector3 plainCol; float plainDensity; double plainK;
                if (W.LiquidFog.Plain(w.Owner.Liquid, w.Depth, day, immersion, submerged, out plainCol, out plainDensity, out plainK))
                {
                    we.FogColorOverride = plainCol; we.FogDensityOverride = plainDensity;
                    we.FogMultiplierOverride = 1f; we.FogSkyboxOverride = 1f; we.FogAtmoOverride = 1f;
                    Sunlight(we, w.Depth, Vector3D.Dot(sun, w.Up), immersion, plainK, W.LiquidFog.SunFloor);
                    SunFlare.Apply(true);
                    if (!_fogSet) Log.Line("moving surface: under " + W.Liquids.Of(w.Owner.Liquid).Name + " -- plain fog, density " + plainDensity + " /m");
                    _fogSet = true;
                    return;
                }
                // Hue: HW_BODY's (FogShader.Hue, within a fraction of Body / m), carrying the water's up vector;
                // the multiplier below carries the camera's depth. Together they let the patched engine fog
                // count only the water part of a view that leaves through the surface (FogShader).
                // At great depth direct sunlight is gone, but a black fog target makes the
                // unfogged planet LOD and sky stand out as bright cut-outs. Keep a small
                // water-coloured ambient floor for the final view-distance veil.
                // 2026-10-31 THE WATER'S TYPE (worlds/WaterOptics): its clarity and light by type and place, with the GAMEPLAY floors
                // (sight >= 10 m, light >= 0.035). The fog's hue stays HW_BODY's (the patched fog decodes it); its level and density vary.
                var optics = WaterOptics.Of(OpticsType(w.Owner, cam.Position));
                // 2026-10-31: the sun first -- the fog's light is a share of what the sun lights at this depth (WaterOptics.Underwater)
                double sunNow;
                if (HopelessWorlds.DryRoom.Glass)
                {
                    // 0.10.3 (from 0.10.2): in a drained room's air the room keeps the game's sun (ours is put back); the light for the
                    // water at the window is what reaches this depth, and its share is kept for the window's sprite (DryRoom.SunKeep).
                    if (_sunSet && we.SunIntensityOverride == _sunMine) we.SunIntensityOverride = _sunBefore;
                    _sunSet = false;
                    float? baseSun = _sunBefore ?? SectorSunIntensity();
                    double keep = Revale.WaterVisuals.UnderwaterModel.SunLeft(Math.Max(0, w.Depth) * immersion, Vector3D.Dot(sun, w.Up), WaterLook.K * DirectLoss, .12);
                    keep = Math.Max(0.02, Math.Min(1.0, keep));
                    HopelessWorlds.DryRoom.SunKeep = (float)keep;
                    sunNow = baseSun.HasValue && baseSun.Value > 0 ? baseSun.Value * keep : (SectorSunIntensity() ?? (float)WaterOptics.DefaultSun);
                }
                else
                {
                    Sunlight(we, w.Depth, Vector3D.Dot(sun, w.Up), immersion, WaterLook.K * DirectLoss, .12);
                    sunNow = _sunSet ? _sunMine : (SectorSunIntensity() ?? (float)WaterOptics.DefaultSun);
                }
                double bright, density;
                WaterOptics.Underwater(optics, w.Depth, day, Vector3D.Dot(sun, w.Up), sunNow, immersion, ScatteredLight, DirectLoss, out bright, out density);
                var upW = w.Up.LengthSquared() > 1e-6 ? Vector3D.Normalize(w.Up) : Vector3D.Up;
                float cr, cg, cb;
                Vector3 underHue, underSig;
                WaterOptics.CoastalDeep(optics, Math.Max(0, w.Depth), out underHue, out underSig);
                W.FogShader.EncodeColour(bright, underHue.X, underHue.Y, underHue.Z, out cr, out cg, out cb);
                if (underSig.Y <= 0) underSig.Y = UnderwaterState.SigmaCoast.Y;
                WaterOptics.Frame(bright, density, optics);   // 2026-10-31: the shafts take their light and fade from this
                var c = new Vector3D(cr, cg, cb);
                we.FogColorOverride = new Vector3(cr, cg, cb);
                // The density carries FogShader's tag: the patched engine fog then fades red first (per channel).
                we.FogDensityOverride = W.FogShader.FogTag(density, W.FogShader.Debug, WaterOptics.FogClass(optics), HopelessWorlds.DryRoom.Glass, optics.Type == WaterType.Eutrophic);   // 0.10.3: the room form in a drained room
                we.FogMultiplierOverride = W.FogShader.EncodeMult(w.Depth);
                // Sky and atmosphere are only ever seen through the surface from under water: the underside fogs
                // them by the real water path (and the wash fades the grazing horizon), so the engine leaves them.
                // Both carry the camera depth and the water's up as tiny integers (W.FogShader.EncodeSky/EncodeAtmo,
                // second route beside the colour and multiplier); their own fog stays under 0.11%.
                we.FogSkyboxOverride = W.FogShader.EncodeSky(w.Depth);
                we.FogAtmoOverride = W.FogShader.EncodeAtmo(upW.X, upW.Y, upW.Z);
                SunFlare.Apply(true);
                double now0 = WaterBody.Time;
                if (!_fogSet || optics.Type != _fogType || now0 >= _fogLogNext)
                {
                    _fogLogNext = now0 + 10;
                    Log.Line("moving surface: under the water -- " + WaterOptics.Describe(optics, density, bright, sunNow, w.Depth));
                }
                _fogType = optics.Type;
                if (!_fogSet) Log.Line("moving surface: under the water -- fog colour " + c.X.ToString("0.000") + ", " + c.Y.ToString("0.000") + ", " + c.Z.ToString("0.000") + ", density " + we.FogDensityOverride + " /m");
                _fogSet = true;
            }
            else if (_fogSet) { ClearFog(); Log.Line("moving surface: out of the water -- fog given back to the weather"); }
        }

        // Sunlight under water (Revale, visual9): the engine's sun is scaled by what is left of it at the
        // camera's depth (UnderwaterModel.SunLeft: refracted path, green extinction), so submerged geometry
        // is lit less the deeper you are. 1 at the surface: no step at the crossing. Base intensity: an
        // existing override (e.g. weather) if any, else the sector's MySunProperties.SunIntensity read by
        // reflection; if neither can be read the sun is left alone (logged once). Global while submerged,
        // like the fog: what is seen above the water through Snell's window is also lit less.
        bool _sunSet, _sunFault;
        double _fogLogNext;
        float? _sunBefore;
        float _sunBase, _sunMine;
        void Sunlight(VRage.Game.ModAPI.IMyWeatherEffects we, double depth, double sunUp, double immersion, double k, double floor)
        {
            if (_sunFault) return;
            if (!_sunSet)
            {
                _sunBefore = we.SunIntensityOverride;
                float? baseIntensity = _sunBefore ?? SectorSunIntensity();
                if (!baseIntensity.HasValue || !(baseIntensity.Value > 0)) { _sunFault = true; Log.Line("moving surface: sun intensity not readable -- underwater sunlight loss OFF"); return; }
                _sunBase = baseIntensity.Value;
            }
            double left = Revale.WaterVisuals.UnderwaterModel.SunLeft(Math.Max(0, depth) * immersion, sunUp, k, floor);   // stage 3: the liquid's own K
            _sunMine = (float)(_sunBase * left);
            we.SunIntensityOverride = _sunMine;
            _sunSet = true;
        }
        internal static float? SectorSunIntensity()
        {
            try
            {
                const System.Reflection.BindingFlags S = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
                const System.Reflection.BindingFlags I = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
                var f = typeof(MySector).GetField("SunProperties", S); var pr = f == null ? typeof(MySector).GetProperty("SunProperties", S) : null;
                object props = f != null ? f.GetValue(null) : pr != null ? pr.GetValue(null, null) : null;
                if (props == null) return null;
                var fi = props.GetType().GetField("SunIntensity", I); var pi = fi == null ? props.GetType().GetProperty("SunIntensity", I) : null;
                object v = fi != null ? fi.GetValue(props) : pi != null ? pi.GetValue(props, null) : null;
                return v is float ? (float?)(float)v : null;
            }
            catch { return null; }
        }

        void ClearFog()
        {
            if (!_fogSet) return;
            var we = MyAPIGateway.Session != null ? MyAPIGateway.Session.WeatherEffects : null;
            SunFlare.Apply(false);
            if (we != null && _sunSet)
            {
                // Give the sun back only if nobody else changed it meanwhile.
                if (we.SunIntensityOverride == _sunMine) we.SunIntensityOverride = _sunBefore;
            }
            _sunSet = false;
            if (we != null)
            {
                we.FogColorOverride = null; we.FogDensityOverride = null; we.FogMultiplierOverride = null;
                we.FogSkyboxOverride = null; we.FogAtmoOverride = null;
            }
            _fogSet = false;
        }

        // ------------------------------------------------------------------ every frame: the drawing

        public override void Draw()
        {
            long t0 = W.FrameProbe.Now(); long a0 = W.FrameProbe.Alloc();
            if (W.Net.Dedicated) return;                          // 2026-10-29 (Torch): nothing is drawn on a server
            try { DrawInner(); } finally { W.FrameProbe.Add("moving surface draw", t0, a0); }
        }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        void DrawInner()
        {
            if (Fault != null || !RenderBridge.Ready) return;
            try { HopelessWorlds.LeakBubbles.Draw(); } catch (Exception ex) { Log.Line("leak bubbles threw: " + ex.Message); }   // 0.10.3
            long tp = W.FrameProbe.Now();
            var cam = MyAPIGateway.Session != null ? MyAPIGateway.Session.Camera : null;
            if (cam == null) return;
            MatrixD wm = cam.WorldMatrix;
            Vector3D eye = wm.Translation;
            double t = WaterBody.Time;
            bool shader = W.Pixels.Active && W.RenderHook.TransparentReady(W.Look.MaterialName);
            if (shader) GridWaterMask.Update(eye, t);
            Revale.WaterVisuals.VisualSupport.DrawCaustics();
            Revale.WaterVisuals.VisualSupport.DrawSpray();
            RainSurface.Draw();
            VolumeLook.Draw();                              // under the surface: shafts and bubbles (0.6.3, Revale)
#if !TIDEWRIGHT_HEADLESS
            TidewrightHudAndBuilders.DrawBuilderHelpers();
#endif
            W.FrameProbe.Add("surface: caustics+spray+rain+volume", tp); tp = W.FrameProbe.Now();
            if (!RenderBridge.TransparentReady(MaterialName)) return;
            try
            {
                _sw.Restart();
                HopelessWorlds.DryRoom.Draw(eye);               // a pressurised room's own sheet, one quad per interior cell
                SheetLakes.SetEye(eye);                         // stage 3: where Water's bodies are drawn (Hydro asks: SheetLakes.Near)
                double tanY = Math.Tan(cam.FovWithZoom * 0.5) * 1.08;
                double aspect = cam.ViewportSize.Y > 0 ? cam.ViewportSize.X / cam.ViewportSize.Y : 16.0 / 9.0;
                double tanX = tanY * aspect;
                Vector3D sun = (Vector3D)MySector.DirectionToSunNormalized;
                // 0.7.0: the moon (once a second) and the game's bolts (every frame) go into the shared water material
                // (W.MoonLight.Tick, Hydro's route), drawn by whichever plugin owns the shader.
                if (shader && W.Pixels.Shared) W.MoonLight.Tick(eye, sun, t);
                // 0.10.0: the GPU water draws every body it can (GpuWater.cs); the far billboards stand down while it does
                tp = W.FrameProbe.Now();
                HullContactFx.Draw(eye);
                if (shader) GpuWater.Frame(eye, tanY / 1.08, cam.ViewportSize.Y > 0 ? cam.ViewportSize.Y : 1080, t, wm, aspect);
                W.FrameProbe.Add("surface: gpu frame", tp); tp = W.FrameProbe.Now();
                if (shader && !GpuWater.Live) FarBodies.Draw(eye);   // stage 3 step 3: Water's bodies from orbit down
                W.FrameProbe.Add("surface: far bodies", tp);
                int tris = 0, lakes = 0, verts = 0;
                DrainIce(eye);
                _iceWant.Clear();
                FftDrive.BeginFrame();
                FftSeaDrive.BeginFrame();                             // 2026-10-23 the Fourier sea: the nearest body's
                foreach (var lake in WaterBody.All)
                {
                    if (lake.Sheet == null || lake.Waves == null) continue;
                    FftSeaDrive.Consider(lake, eye);
                    var L = lake.Sheet; var g = L.Grid;
                    double radius = g.R0 + L.Level;
                    double half = g.N * g.Cell * 0.75;
                    if (Vector3D.Distance(eye, lake.Centre + g.Up * radius) > MaxRange + half) continue;
                    FftDrive.Consider(lake, eye);
                    bool gpu = shader;
                    _gpuOwns = gpu && GpuWater.Owns(lake);
                    // The GPU draws this water. Building the projected grid here was the sim hitch
                    // (lake place + the triangle walk), and it only existed so ice could be submitted.
                    // No ice: nothing to submit. Ice: a worker builds the corners; the next Draw submits them.
                    // A lake the GPU frame skipped (the eye is inside its sphere and not in its water) was
                    // still meshed here: about 14 ms on the game thread, and the few triangles that survived
                    // were the coarse grid, which reads as water whose detail never compiled.
                    bool iced = L.Ice != null && L.IceCells > 0 && !SeaIce.Off;
                    // 2026-10-31 (owner: "some new work ends back up on the game thread. It should only be on the gpu"): an ICED lake
                    // the GPU frame skipped still fell through to the CPU mesh below -- 4.7 ms a frame for 0 triangles in his 12:41 log
                    // (eye under lake 27's water, 2 lakes). The ice worker (KickIce/BuildIce) does not need the GPU to own the lake, so
                    // with the GPU water live, every iced lake goes to the worker and no lake is meshed on the game thread.
                    // 2026-10-31 (owner, 14:52: "As long as removing the fallback wont break things then go ahead and remove it"): his 14:37 log
                    // meshed 8 lakes on the game thread (19159 triangles, 4-8 ms a frame, 5294 lake-frames) for the 29 s the GPU water's
                    // shader compiled. While the GPU water is only starting (Pending) no lake is meshed here; the CPU path stays ONLY as the
                    // fallback for a GPU water that failed (Fault) or is off, or that is still not drawing after PendingFallbackS (else the
                    // lakes would have no surface at all) -- logged once.
                    bool waiting = GpuWater.Pending && !PendingTooLong();
                    if ((gpu && GpuWater.Live || waiting) && iced)
                    {
                        // 0.5.80: the sheet on the GPU sea was a 40 m square (NearGrid, 80 by 0.5 m) of ice
                        // plates. It was filled first, up to 8000 triangles, so it ended on a hard edge and
                        // followed the player. The sea stays the GPU's. A lake it is not drawing still gets the sheet.
                        // Revert: add every iced lake here again, with no Owns test.
                        if (!(GpuWater.Live && _gpuOwns)) { _iceWant.Add(lake); IceToWorker++; }
                        continue;
                    }
                    if (waiting) { GpuWaiting++; continue; }
                    if (gpu && GpuWater.Live && !_gpuOwns) { GpuSkipped++; continue; }
                    if (_gpuOwns) { GpuDrawn++; continue; }
                    CpuMeshed++;                                   // the CPU path: only with the GPU water off (no shader)
                    double tLake = _sw.Elapsed.TotalMilliseconds; long tl = W.FrameProbe.Now();
                    _grid.Build(eye, wm.Forward, wm.Right, wm.Up, tanX, tanY, lake.Centre, radius, MaxRange);
                    if (_grid.Valid == 0) continue;
                    lakes++; verts += _grid.Valid;
                    _sky.Update(sun, g.Up, g.E1);
                    _gpu = gpu;
                    _frame.Compute(_grid, lake, eye, sun, t, _sky, Body, true, !gpu);
                    _near.Build(lake, eye, wm.Forward, t);
                    if (gpu) { var g0 = lake.Sheet.Grid; _wind = (Vector3)(g0.E1 * Math.Cos(lake.WindAngle) + g0.E2 * Math.Sin(lake.WindAngle)); _varSamples = SurfaceGpu.VarSamples(lake.Waves); _phaseCode = W.Look.PhaseCode((Vector3)g0.Up); _phaseUpV = W.Look.PhaseUp(_phaseCode); }   // the lake's one phase frame (Revale's PackUp is the same arithmetic)
                    _placeMs += _sw.Elapsed.TotalMilliseconds - tLake;
                    if (gpu) Revale.WaterVisuals.VisualSupport.CrestSpray(_frame, _grid, lake, eye);
                    W.FrameProbe.Add("surface: lake place (grid, frame, near)", tl); tl = W.FrameProbe.Now();
                    _cellAngle = _near.CellAngle(eye);
                    tris += EmitNear(lake, eye, MaxTriangles - tris);
                    W.FrameProbe.Add("surface: lake near patch", tl); tl = W.FrameProbe.Now();
                    _cellAngle = _grid.CellAngle;
                    int C = Cols + 1;
                    for (int j = 0; j < Rows && tris < MaxTriangles; j++)
                        for (int i = 0; i < Cols && tris < MaxTriangles; i++)
                        {
                            int a = i + C * j, b = a + 1, c = a + 1 + C, d = a + C;
                            tris += Tri(lake, eye, a, b, c, MaxTriangles - tris);
                            if (tris < MaxTriangles) tris += Tri(lake, eye, a, c, d, MaxTriangles - tris);
                        }
                    W.FrameProbe.Add("surface: lake grid triangles", tl);
                    if (tris >= MaxTriangles) BudgetHits++;
                }
                KickIce(eye, wm.Forward, wm.Right, wm.Up, tanX, tanY, t);
                FftSeaDrive.EndFrame();
                _sw.Stop();
                LastTriangles = tris; LastLakes = lakes; LastVertices = verts; LastMs = _sw.Elapsed.TotalMilliseconds;
                SumMs += LastMs; SumN++; Frames++; _placeSum += _placeMs; _placeMs = 0;
                double now = WaterBody.Time;
                if (now - _lastLog >= 10 && SumN > 0)
                {
                    _lastLog = now;
                    LastNote = "lake-frames: GPU drawn " + GpuDrawn + ", GPU skipped " + GpuSkipped + ", waiting for the GPU shader " + GpuWaiting + ", ice to the worker " + IceToWorker + ", meshed on the GAME THREAD " + CpuMeshed + "; " + lakes + " lake(s), " + tris + " triangles" + (_gpu ? " shaded per pixel" : " shaded per triangle") + ", " + (SumMs / SumN).ToString("0.00") + " ms a frame on average (" + (_placeSum / SumN).ToString("0.00") + " placing the surface, " + ((SumMs - _placeSum) / SumN).ToString("0.00") + " handing triangles to the renderer) over " + SumN + " frames, grid " + Cols + " x " + Rows + ", near " + NearGrid.N + " x " + NearGrid.Step.ToString("0.0") + " m" + (Underwater ? ", eye under water" : "") + (BudgetHits > 0 ? ", triangle budget hit " + BudgetHits + " times" : "");
                    Log.Line("moving surface: " + LastNote);
                    SumMs = 0; SumN = 0; _placeSum = 0;
                }
            }
            catch (Exception ex) { Trip("the surface drawing", ex); }
        }

        struct ShoreVertex
        {
            internal Vector3D Pos;
            internal Vector3 Normal;
            internal Vector4 Colour;
            internal double Bed, U, V;
            internal bool Wet;
        }

        ShoreVertex Vertex(int i)
        {
            return new ShoreVertex { Pos = _frame.Pos[i], Normal = _frame.Normal[i],
                Colour = _frame.Colour[i], Bed = _frame.Bed[i],
                Wet = _frame.Covered[i] };
        }

        ShoreVertex BoundaryVertex(WaterLake lake, int i)
        {
            ShoreVertex v = Vertex(i);
            var uv = lake.Sheet.Grid.UV(_grid.P[i] - lake.Centre);
            v.U = uv.X; v.V = uv.Y;
            return v;
        }

        // Binary search only the two edges of a shoreline triangle. The lake's
        // fine coverage grid is the authority; a whole projected-grid cell must
        // not spill across the boundary as the large square blocks seen in game.
        ShoreVertex ShoreEdge(WaterLake lake, ShoreVertex wet, ShoreVertex dry)
        {
            double lo = 0, hi = 1;
            for (int k = 0; k < 8; k++)
            {
                double m = (lo + hi) * .5;
                if (WaterBody.CoveredRender(lake.Sheet, wet.U + (dry.U - wet.U) * m,
                                      wet.V + (dry.V - wet.V) * m)) lo = m;
                else hi = m;
            }
            double f = lo;
            return new ShoreVertex { Pos = wet.Pos + (dry.Pos - wet.Pos) * f,
                Normal = Vector3.Normalize(wet.Normal + (dry.Normal - wet.Normal) * (float)f),
                Colour = wet.Colour + (dry.Colour - wet.Colour) * (float)f,
                Bed = wet.Bed + (dry.Bed - wet.Bed) * f, Wet = true };
        }

        int EmitNear(WaterLake lake, Vector3D eye, int budget)
        {
            if (!_near.Active || budget < 1) return 0;
            int n = NearGrid.N, stride = n + 1, tris = 0;
            for (int j = 0; j < n && tris < budget; j++)
                for (int i = 0; i < n && tris < budget; i++)
                {
                    int a = i + stride * j, b = a + 1, c = a + stride + 1, d = a + stride;
                    if (_near.Wet[a] && _near.Wet[b] && _near.Wet[c] && EmitTri(lake, eye, NearVertex(a), NearVertex(b), NearVertex(c))) tris++;
                    if (tris < budget && _near.Wet[a] && _near.Wet[c] && _near.Wet[d] && EmitTri(lake, eye, NearVertex(a), NearVertex(c), NearVertex(d))) tris++;
                }
            return tris;
        }

        ShoreVertex NearVertex(int i)
        {
            return new ShoreVertex { Pos = _near.Pos[i], Normal = _near.Normal[i], Wet = _near.Wet[i] };
        }

        int Tri(WaterLake lake, Vector3D eye, int a, int b, int c, int budget)
        {
            if (!_grid.Hit[a] || !_grid.Hit[b] || !_grid.Hit[c] || budget < 1) return 0;
            var F0 = _frame;
            if (_near.Active && F0.Covered[a] && F0.Covered[b] && F0.Covered[c]
                && _near.Covers(_grid.P[a]) && _near.Covers(_grid.P[b]) && _near.Covers(_grid.P[c]))
                return 0;
            var F = _frame;
            int wetCount = (F.Covered[a] ? 1 : 0) + (F.Covered[b] ? 1 : 0) + (F.Covered[c] ? 1 : 0);
            if (wetCount == 0) return 0;
            if (wetCount == 3) return EmitTri(lake, eye, Vertex(a), Vertex(b), Vertex(c)) ? 1 : 0;
            ShoreVertex v0 = BoundaryVertex(lake, a), v1 = BoundaryVertex(lake, b), v2 = BoundaryVertex(lake, c);
            // Rotate cyclically to preserve winding while putting the wet vertex
            // first, or the dry vertex last for the two-wet case.
            if (wetCount == 1)
            {
                if (v1.Wet) { ShoreVertex q = v0; v0 = v1; v1 = v2; v2 = q; }
                else if (v2.Wet) { ShoreVertex q = v0; v0 = v2; v2 = v1; v1 = q; }
                return EmitTri(lake, eye, v0, ShoreEdge(lake, v0, v1), ShoreEdge(lake, v0, v2)) ? 1 : 0;
            }
            if (!v0.Wet) { ShoreVertex q = v0; v0 = v1; v1 = v2; v2 = q; }
            else if (!v1.Wet) { ShoreVertex q = v0; v0 = v2; v2 = v1; v1 = q; }
            ShoreVertex e12 = ShoreEdge(lake, v1, v2), e02 = ShoreEdge(lake, v0, v2);
            int count = EmitTri(lake, eye, v0, v1, e12) ? 1 : 0;
            if (count < budget && EmitTri(lake, eye, v0, e12, e02)) count++;
            return count;
        }

        internal static long IceOnly;   // stage 3: water triangles left under opaque ice
        bool EmitTri(WaterLake lake, Vector3D eye, ShoreVertex a, ShoreVertex b, ShoreVertex c)
        {
            Vector3D p0 = a.Pos, p1 = b.Pos, p2 = c.Pos;
            Vector3D mid = (p0 + p1 + p2) / 3.0;
            MyTriangleBillboard bb;
            if (_gpu)
            {
                // 0.7.0: the shared shader draws it, from the shared encoding (Hopeless Worlds Emitter, encoding 2): the corners'
                // slopes, the lake's own wave spectrum (Color.r), Revale's camera-relative still-water plane for crest foam
                // (Color.g, SurfaceGpu.StillPlane), the debug mask (Color.b), the depth to the bed (Color.a, read where the scene's
                // depth cannot be), still water (no current), the projected grid's angle per cell (the shader takes each pixel's
                // range x it), the lake's wind in its one phase frame (a single direction for every triangle: visual37), no rain.
                Vector3 up = (Vector3)Vector3D.Normalize(mid - lake.Centre);
                float still = SurfaceGpu.StillPlane(lake.Centre, lake.Sheet.Grid.R0 + lake.Sheet.Level, eye, up);
                float bed = (float)((a.Bed + b.Bed + c.Bed) / 3);
                // stage 3: its sea ice, where its climate keeps a cover; under opaque ice the water is not drawn (unseen, and the
                // engine's 32,768 billboards a frame are for everything)
                if (SeaIce.Tri(lake, eye, p0, p1, p2) == 2) { IceOnly++; return true; }
                if (_gpuOwns) return true;                       // 0.10.0: the GPU water draws the water itself
                W.Emitter.Tri(eye, p0, p1, p2, a.Normal, b.Normal, c.Normal, up, _varSamples, still, bed, Vector3.Zero, -_cellAngle,
                              _wind, _phaseUpV, _phaseCode, 0, W.Emitter.Drawable(lake.Liquid));   // stage 3: the body's own liquid
                return true;
            }
            else
            {
                var col = (a.Colour + b.Colour + c.Colour) / 3f;
                if (col.W < 0.002f) return false;
                MyRenderProxy.TriangleBillboardsPoolWrite.AllocateOrCreate(out bb);
                bb.UV0 = new Vector2(0, 0); bb.UV1 = new Vector2(1, 0); bb.UV2 = new Vector2(1, 1);
                bb.Normal0 = Vector3.Normalize(a.Normal + b.Normal + c.Normal);   // the only normal the renderer reads
                bb.Color = col;
                bb.AlphaCutout = 0f;
            }
            bb.BlendType = MyBillboard.BlendTypeEnum.Standard;
            bb.Position0 = p0; bb.Position1 = p1; bb.Position2 = p2; bb.Position3 = p0;
            bb.DistanceSquared = (float)Vector3D.DistanceSquared(eye, mid);
            bb.Material = _mat;                             // 0.7.0: only the per-triangle glass look comes here (the shader path returned above)
            bb.ColorIntensity = 1f;
            bb.CustomViewProjection = -1;
            bb.Reflectivity = 0f;
            bb.SoftParticleDistanceScale = 1f;
            bb.ParentID = uint.MaxValue;
            bb.LocalType = MyBillboard.LocalTypeEnum.Custom;
            MyRenderProxy.AddBillboard(bb);
            return true;
        }

        void DrainIce(Vector3D eye)
        {
            if (_iceTask == null || !_iceTask.IsCompleted) return;
            Exception fault = _iceTask.Exception;
            _iceTask = null;
            var spans = _icePub; int n = _icePubN;
            _icePub = null; _icePubN = 0;
            if (fault != null) { Log.Line("ice worker: " + fault.GetBaseException().Message); return; }
            if (spans == null || n < 1) return;
            long t0 = W.FrameProbe.Now();
            var mat = W.Emitter.Material(Liquids.WaterKind);
            for (int i = 0; i < n; i++)
            {
                var s = spans[i];
                IceLook.Tri(eye, s.Pa, s.Pb, s.Pc, s.Ua, s.Ub, s.Uc, s.Ha, s.Hb, s.Hc, 0, s.Rot, mat, s.Density);
            }
            W.FrameProbe.Add("surface: ice submit", t0);
            int now = Environment.TickCount;
            if (unchecked(now - _iceTold) > 10000)
            {
                _iceTold = now;
                Log.Line("ice worker: " + n + " triangles built in " + _iceMs.ToString("0.0") + " ms off the game thread; this frame only submits them");
            }
        }

        void KickIce(Vector3D eye, Vector3D fwd, Vector3D right, Vector3D up, double tanX, double tanY, double t)
        {
            if (_iceWant.Count == 0) return;
            if (_iceTask != null && !_iceTask.IsCompleted) return;
            var lakes = _iceWant.ToArray();
            _iceTask = Task.Run(() => BuildIce(lakes, eye, fwd, right, up, tanX, tanY, t));
        }

        static void BuildIce(WaterLake[] lakes, Vector3D eye, Vector3D fwd, Vector3D right, Vector3D up, double tanX, double tanY, double t)
        {
            var grid = new ProjectedGrid(Cols, Rows);
            var near = new NearGrid();
            var list = new List<IceSpan>(256);
            var sw = Stopwatch.StartNew();
            for (int li = 0; li < lakes.Length && list.Count < IceCap; li++)
            {
                var lake = lakes[li];
                var sheet = lake != null ? lake.Sheet : null;
                var g = sheet != null ? sheet.Grid : null;
                if (sheet == null || g == null) continue;
                double radius = g.R0 + sheet.Level;
                near.Build(lake, eye, fwd, t);
                if (near.Active)
                {
                    int n = NearGrid.N, stride = n + 1;
                    for (int j = 0; j < n && list.Count < IceCap; j++)
                        for (int i = 0; i < n && list.Count < IceCap; i++)
                        {
                            int a = i + stride * j, b = a + 1, c = a + stride + 1, d = a + stride;
                            if (near.Wet[a] && near.Wet[b] && near.Wet[c]) TakeIce(list, lake, near.Pos[a], near.Pos[b], near.Pos[c]);
                            if (list.Count < IceCap && near.Wet[a] && near.Wet[c] && near.Wet[d]) TakeIce(list, lake, near.Pos[a], near.Pos[c], near.Pos[d]);
                        }
                }
                grid.Build(eye, fwd, right, up, tanX, tanY, lake.Centre, radius, MaxRange);
                int C = Cols + 1;
                for (int j = 0; j < Rows && list.Count < IceCap; j++)
                    for (int i = 0; i < Cols && list.Count < IceCap; i++)
                    {
                        int a = i + C * j, b = a + 1, c = a + 1 + C, d = a + C;
                        if (!grid.Hit[a] || !grid.Hit[b] || !grid.Hit[c]) { }
                        else if (!(near.Active && near.Covers(grid.P[a]) && near.Covers(grid.P[b]) && near.Covers(grid.P[c])))
                            TakeIce(list, lake, grid.P[a], grid.P[b], grid.P[c]);
                        if (list.Count < IceCap && grid.Hit[a] && grid.Hit[c] && grid.Hit[d]
                            && !(near.Active && near.Covers(grid.P[a]) && near.Covers(grid.P[c]) && near.Covers(grid.P[d])))
                            TakeIce(list, lake, grid.P[a], grid.P[c], grid.P[d]);
                    }
            }
            _iceMs = sw.Elapsed.TotalMilliseconds;
            _icePub = list.ToArray();
            _icePubN = list.Count;
        }

        static void TakeIce(List<IceSpan> list, WaterLake lake, Vector3D p0, Vector3D p1, Vector3D p2)
        {
            if (list.Count >= IceCap) return;
            var sheet = lake != null ? lake.Sheet : null;
            if (sheet == null) return;
            Vector3D pa, pb, pc; Vector3 u0, u1, u2; double h0, h1, h2;
            if (!SeaIce.Sample(lake, p0, p1, p2, out pa, out pb, out pc, out u0, out u1, out u2, out h0, out h1, out h2)) return;
            list.Add(new IceSpan { Pa = pa, Pb = pb, Pc = pc, Ua = u0, Ub = u1, Uc = u2, Ha = h0, Hb = h1, Hc = h2, Density = SeaIce.Density(lake), Rot = SeaIce.Rot(sheet) });
        }

        /// <summary>The surface readout for /water here.</summary>
        internal static string Here(Vector3D at)
        {
            var w = WaterBody.At(at);
            if (!w.Hit || w.Owner == null || w.Owner.Sheet == null || w.Owner.Waves == null) return "moving surface: " + (Fault != null ? "OFF (" + Fault + ")" : LastNote);
            var ws = w.Owner.Waves; var rp = w.Owner.Ripples;
            return "surface here: " + w.Wave.ToString("+0.000;-0.000") + " m from the still level; " + w.Owner.Name + "'s waves: wind " + ws.U10.ToString("0.0") + " m/s over " + ws.Fetch.ToString("0") + " m, height "
                 + ws.Hs.ToString("0.00") + " m, period " + ws.Tp.ToString("0.0") + " s, wavelength " + ws.PeakLambda.ToString("0.0") + " m"
                 + (rp != null ? "; ripples: highest " + rp.Peak().ToString("0.000") + " m, " + rp.Pushes + " pushes" : "") + "; " + W.MoonLight.Describe() + "; drawing: " + LastNote;
        }
    }
    // 0.7.0: MoonLight and LightningLight are the shared Hopeless Worlds copies (src/worlds/MoonLight.cs), Revale's code
    // moved there: the moon and the bolts reach the shader through the water MATERIAL (Hydro's route), not this triangle.

    internal static class LakeWeatherPacing
    {
        internal static double StaggerOffset(int bodyId, double interval)
        {
            int slot = ((Math.Abs(bodyId) * 137 + 29) & 15);
            return slot * (interval / 16.0);
        }
    }
}
