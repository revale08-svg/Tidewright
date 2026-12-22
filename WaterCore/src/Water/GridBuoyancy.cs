// 2026-10-24 GRIDS FLOAT AND FEEL THE WATER (owner: grids get "buoyancy and drag too"). The game thread, each update, on the
// authority only (single player, or the server: a client's forces would fight the server's simulation).
//
// Each grid near the player that reaches into a water body is the cubes GpuWakeSources gathers its blocks into (at most
// MaxBuckets, each B x B x B blocks; the same cubes push the water: GpuWake). Per cube, its share under the MOVING surface at
// that point (WaterBody.At: the Fourier sea and its waves included):
//   - BUOYANCY  rho g V up the gravity, from the hull's submerged material and
//     the air volume that still excludes water (HullDisplacement);
//   - TRAVEL DRAG  Water Mod's quadratic resistance across the submerged hull's projected faces, at the centre of mass.
//   - LOCAL DRAG   Distributed heave and rotational damping at each cube, with a cap for light bodies.
// The forces sum to one body force and one torque, applied once per step.
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Sandbox.Game.Entities;
using Sandbox.Game.GameSystems;
using Sandbox.ModAPI;
using VRage.Game.Entity;
using VRage.Game.ModAPI;
using VRage.ModAPI;
using VRage.Utils;
using VRageMath;
using Sandbox.Engine.Physics;
using VRage.Game.Components;

namespace HopelessWater
{
    internal struct GridTelemetry
    {
        public Vector3D BuoyancyForce;
        public Vector3D CenterOfBuoyancy;
        public Vector3D DragForce;
        public Vector3 FluidVelocity;
        public double FluidDepth;
        public float FluidPressure;
        public float PercentUnderwater;
        public double WeightN;
        public double BuoyancyRatio;
        public int StampTick;
    }

    internal static class GridBuoyancy
    {
        static readonly ConditionalWeakTable<IMyCubeGrid, HullDisplacement> Hulls =
            new ConditionalWeakTable<IMyCubeGrid, HullDisplacement>();
        static readonly ConditionalWeakTable<IMyCubeGrid, HullDisplacement>.CreateValueCallback CreateHull = _ => new HullDisplacement();
        static readonly Func<IMyEntity, bool> IsCubeGridPred = x => x is IMyCubeGrid;
        static MyPhysicsComponentBase _curPh;
        static PlanetWater.StillSampler _curStill;
        static HullContactFx.Contact _curContact;
        static readonly Func<Vector3D, Vector3D> CurVelFn = p => (Vector3D)_curPh.GetVelocityAtPoint(p);
        static readonly Func<Vector3D, WaterSample> ForceAtFn = WaterBody.ForceAt;      // one delegate, not a method-group allocation per grid per step
        static readonly Func<Vector3D, WaterSample> CurWaterWithStillFn = q => { var s = WaterBody.ForceAt(q); return s.Hit ? s : _curStill.At(q); };
        static readonly Action<HullContactFx.Contact> CurOnContactFn = candidate => _curContact = candidate;
        [ThreadStatic] static WetBounds[] _sweptScratch;
        static double _displaced, _flooded;
        internal static bool Off;
        internal const double Reach = 3000, Cd = 1.0, RhoW = 1000;
        // Water Mod 3.24's travel coefficient is the liquid density times the physics step.
        // The game's own thrusters supply all propulsion.
        internal static int Grids, Cubes; internal static double LastN, LastMs, LastWeight;
        static int _waveContacts;
        static double _lowestWave, _highestWave, _maxTorque, _travelDrag;
        internal static string Fault;
        internal static Vector3D LastWet; internal static int LastWetTick = int.MinValue / 2;
        static double _t;
        // A grid that was afloat stays afloat when the camera leaves. The search is only how a grid is found.
        static readonly Dictionary<long, byte> _afloat = new Dictionary<long, byte>();
        static readonly Dictionary<long, GridTelemetry> _telemetry = new Dictionary<long, GridTelemetry>(64);
        static readonly Dictionary<long, HullDisplacement> _hullIndex = new Dictionary<long, HullDisplacement>(64);
        static readonly HashSet<long> _seen = new HashSet<long>();
        static readonly List<long> _drop = new List<long>();
        internal static Action<MyEntity> OnNearNonGridEntity;
        internal static Vector3D LastSumTravelDrag;
        static readonly List<Vector3D> _centres = new List<Vector3D>(), _all3 = new List<Vector3D>();
        static readonly List<MyEntity> _nearEntities = new List<MyEntity>();
        // 2026-10-28 (owner: "its only conserving ships within 16km range"): every grid in the world is looked at once a second, on any
        // planet, so a ship the camera never came near (loaded far away, or already on a lake bed) is found and floats (PlanetWater)
        static readonly HashSet<VRage.ModAPI.IMyEntity> _all = new HashSet<VRage.ModAPI.IMyEntity>();
        internal const int SweepTicks = 60;
        static int _tick; internal static int Afloat, FarFound, LastSweepGrids; internal static double LastSweepMs;

        /// <summary>The water at p for a grid: Water's and Hydro's bodies (HydroLink), else the still water of the manifest of whatever
        /// planet p is on (PlanetWater) -- the camera's planet or another.</summary>
        internal static WaterSample Water(Vector3D p)
        {
            var s = WaterBody.ForceAt(p);
            if (s.Hit) return s;
            WaterSample w;
            return PlanetWater.At(p, out w) ? w : s;
        }

        internal static void Tick()
        {
            Grids = 0; Cubes = 0; LastN = 0; LastWeight = 0; _displaced = 0; _flooded = 0;
            _waveContacts = 0; _travelDrag = 0; _lowestWave = double.PositiveInfinity; _highestWave = double.NegativeInfinity; _maxTorque = 0;
            PlanetWater.GameThread = System.Threading.Thread.CurrentThread.ManagedThreadId;
            if (Off || MyAPIGateway.Session == null || MyAPIGateway.Entities == null ) return;
            // 2026-10-29 (the Torch test; Revale's note of 10-29, point 5): a player's machine in multiplayer SIMULATES the grid he
            // flies (MyCubeGrid.IsClientPredicted: the game steps that body on his machine and corrects it from the server). Without
            // the water's force there it sinks on his screen and pops back. So a player's plugin floats that grid -- the same force
            // the server puts on it (the calm level in multiplayer: WaterBody.ForceAt) -- and no other: the rest are the server's.
            bool client = MyAPIGateway.Multiplayer != null && MyAPIGateway.Multiplayer.MultiplayerActive && !MyAPIGateway.Multiplayer.IsServer;
            long swStart = System.Diagnostics.Stopwatch.GetTimestamp();
            _t += 1 / 60.0;
            try
            {
                _seen.Clear(); _drop.Clear();
                // 2026-10-29 (Torch): round the camera, or on a dedicated server round every player (Net.Positions); the world sweep below
                // finds the rest either way
                _centres.Clear();
                if (HopelessWorlds.Net.Dedicated)
                {   // (the efficiency check) players within 4 km of one already searched are inside his 16 km sphere: one search for them
                    HopelessWorlds.Net.Positions(_all3);
                    foreach (var p in _all3) { bool near = false; foreach (var c in _centres) if (Vector3D.DistanceSquared(c, p) < 4000.0 * 4000.0) { near = true; break; } if (!near) _centres.Add(p); }
                }
                else { var cam = MyAPIGateway.Session.Camera; if (cam != null) _centres.Add(cam.WorldMatrix.Translation); }
                foreach (var centre in _centres)
                {
                    var sphere = new BoundingSphereD(centre, 16000);
                    _nearEntities.Clear();
                    try
                    {
                        MyGamePruningStructure.GetAllTopMostEntitiesInSphere(ref sphere, _nearEntities, MyEntityQueryType.Both);
                        for (int ei = 0; ei < _nearEntities.Count; ei++)
                        {
                            var e = _nearEntities[ei];
                            if (e == null || !e.InScene || e.Closed || e.MarkedForClose) continue;
                            var grid = e as IMyCubeGrid;
                            if (grid == null)
                            {
                                var cb = OnNearNonGridEntity;
                                if (cb != null) cb(e);
                                continue;
                            }
                            if (grid.Physics == null || grid.IsStatic || grid.Physics.IsStatic) continue;
                            if (client && !Predicted(grid)) continue;
                            if (!_seen.Add(grid.EntityId)) continue;
                            var box = grid.WorldAABB;
                            if (!NearWater(box, grid.Physics.LinearVelocity))
                            {
                                _afloat.Remove(grid.EntityId);
                                _telemetry.Remove(grid.EntityId);
                                _hullIndex.Remove(grid.EntityId);
                                Hulls.Remove(grid);
                                continue;
                            }
                            bool wasAfloat = _afloat.ContainsKey(grid.EntityId);
                            float prevPct = 0f;
                            GridTelemetry prevTel;
                            if (wasAfloat && _telemetry.TryGetValue(grid.EntityId, out prevTel))
                                prevPct = prevTel.PercentUnderwater;
                            if (Apply(grid, GpuWakeSources.Cache(grid, _t), !wasAfloat, prevPct) > 0) _afloat[grid.EntityId] = 1;
                            else { _afloat.Remove(grid.EntityId); _telemetry.Remove(grid.EntityId); _hullIndex.Remove(grid.EntityId); }
                        }
                    }
                    finally { _nearEntities.Clear(); }
                }
                foreach (var id in _afloat.Keys)
                {
                    if (_seen.Contains(id)) continue;
                    IMyEntity ent;
                    if (!MyAPIGateway.Entities.TryGetEntityById(id, out ent) || ent.MarkedForClose) { _drop.Add(id); continue; }
                    var grid = ent as IMyCubeGrid;
                    if (grid == null || grid.Physics == null || grid.IsStatic || grid.Physics.IsStatic || (client && !Predicted(grid))) { _drop.Add(id); continue; }
                    if (Apply(grid, GpuWakeSources.Cache(grid, _t), false, 1f) == 0) _drop.Add(id);
                }
                for (int i = 0; i < _drop.Count; i++) { _afloat.Remove(_drop[i]); _telemetry.Remove(_drop[i]); _hullIndex.Remove(_drop[i]); }
                if (!client && ++_tick % SweepTicks == 0) Sweep();       // the far grids are the server's
                Afloat = _afloat.Count;
            }
            catch (Exception ex) { if (Fault == null) { Fault = ex.Message; Log.Line("buoyancy threw (once; the grids are left to the game this step) -- " + ex); } }
            LastMs = (System.Diagnostics.Stopwatch.GetTimestamp() - swStart) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        }

        internal static bool TryGetTelemetry(long entityId, out GridTelemetry t) { return _telemetry.TryGetValue(entityId, out t); }
        internal static bool TryGetHull(IMyCubeGrid grid, out HullDisplacement hull)
        {
            hull = null;
            return grid != null && _hullIndex.TryGetValue(grid.EntityId, out hull);
        }

        internal static void SessionEnding()
        {
            _afloat.Clear();
            _telemetry.Clear();
            _hullIndex.Clear();
            _seen.Clear();
            _drop.Clear();
        }

        /// <summary>The grid's box reaches the water now -- or, for a grid that moves more than its own size in a step, anywhere along the
        /// step (2026-11-10: the path's middle and end are looked at too, so a fast grid crossing a stream between two steps is found).</summary>
        static bool NearWater(BoundingBoxD box, Vector3 v)
        {
            double r = box.HalfExtents.Length(); var s0 = Water(box.Center); if (s0.Hit && s0.Depth + r >= 0) return true;
            var run = (Vector3D)v * Dt; if (run.Length() <= r) return false;
            for (int k = 1; k <= 4; k++) { var q = box.Center + run * (k / 4.0); var s = Water(q); if (s.Hit && s.Depth + r >= 0) return true; }
            return false;
        }

        /// <summary>2026-10-29: the game simulates this grid on this player's machine (he flies it).</summary>
        static bool Predicted(IMyCubeGrid g) { var mg = g as Sandbox.Game.Entities.MyCubeGrid; return mg != null && mg.IsClientPredicted; }

        /// <summary>Once a second: every movable grid in the world that the near search did not see and that is not already afloat --
        /// in the water (its box's centre under the still level, or its box reaching it) -- is kept afloat from now on.</summary>
        static void Sweep()
        {
            long swStart = System.Diagnostics.Stopwatch.GetTimestamp();
            _all.Clear();
            try
            {
                MyAPIGateway.Entities.GetEntities(_all, IsCubeGridPred);
                int n = 0;
                foreach (var e in _all)
                {
                    var grid = e as IMyCubeGrid;
                    if (grid == null || grid.MarkedForClose || grid.Physics == null || grid.IsStatic || grid.Physics.IsStatic) continue;
                    n++;
                    if (_seen.Contains(grid.EntityId) || _afloat.ContainsKey(grid.EntityId)) continue;
                    var box = grid.WorldAABB;
                    var s0 = Water(box.Center);
                    if (!s0.Hit || s0.Depth + box.HalfExtents.Length() < 0) continue;
                    _afloat[grid.EntityId] = 1; FarFound++;
                    var cam = MyAPIGateway.Session.Camera;
                    double km = cam != null ? Vector3D.Distance(cam.WorldMatrix.Translation, box.Center) / 1000 : double.NaN;
                    Log.Line("buoyancy: grid '" + grid.DisplayName + "' found in the water " + km.ToString("0.0") + " km from the camera (" + (s0.Lake ?? "water") + ", centre " + s0.Depth.ToString("0.0") + " m under the still level) -- kept afloat");
                }
                LastSweepGrids = n;
                LastSweepMs = (System.Diagnostics.Stopwatch.GetTimestamp() - swStart) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            }
            finally { _all.Clear(); }
        }

        static int Apply(IMyCubeGrid grid, GpuWakeSources.GridCache c, bool freshEntry, float prevPct)
        {
            var ph = grid.Physics;
            var m = grid.WorldMatrix;
            Vector3D F, T;
            // the water for its cubes: Water's and Hydro's bodies where the grid's centre finds them; else the still water of its planet's
            // manifest, resolved once for the grid (2026-10-28)
            int wet;
            double displaced;
            double g;
            HullDisplacement hull;
            WaterSample waterAtCentre = default(WaterSample);
            Vector3D upHint = m.Up;
            Func<Vector3D, WaterSample> water = ForceAtFn;      // 2026-10-29 the calm level in multiplayer
            _curStill = default(PlanetWater.StillSampler);
            try
            {
                if (!HydroLink.At(ph.CenterOfMassWorld).Hit)
                {
                    _curStill = PlanetWater.For(ph.CenterOfMassWorld);
                    if (_curStill.Valid) water = CurWaterWithStillFn;
                }
                var gravity = MyGravityProviderSystem.CalculateNaturalGravityInPoint(ph.CenterOfMassWorld);
                g = gravity.Length();
                waterAtCentre = water(ph.CenterOfMassWorld);
                hull = Hulls.GetValue(grid, CreateHull);
                _hullIndex[grid.EntityId] = hull;
                var topologyWater = waterAtCentre;
                if (!topologyWater.Hit)
                {
                    // A body may intersect a narrow channel while its centre is on land.
                    topologyWater.Up = g > 0.01 ? -(Vector3D)gravity / g : m.Up;
                }
                upHint = topologyWater.Up;
                hull.Refresh(grid, topologyWater, g, _t);
                double entry = 0;
                // Multiplayer's force path uses the same calm level for the server and pilot.
                if (!HopelessWorlds.Net.Multiplayer && g > 0)
                {
                    if (waterAtCentre.Hit && waterAtCentre.Owner != null && waterAtCentre.Owner.Sheet != null)
                    {
                        var velocity = (Vector3D)ph.LinearVelocity;
                        var alongWater = velocity - waterAtCentre.Up * Vector3D.Dot(velocity, waterAtCentre.Up);
                        double speed = alongWater.Length();
                        if (speed > 2.0)
                        {
                            var travel = Vector3D.TransformNormal(alongWater / speed, MatrixD.Transpose(m));
                            var hullSize = grid.Max - grid.Min + Vector3I.One;
                            double length = grid.GridSize * (Math.Abs(travel.X) * hullSize.X
                                + Math.Abs(travel.Y) * hullSize.Y + Math.Abs(travel.Z) * hullSize.Z);
                            entry = EntryWeight(speed, length, g);
                        }
                    }
                }
                _curContact = default(HullContactFx.Contact);
                Action<HullContactFx.Contact> onContact = entry > 0 && !HopelessWorlds.Net.Dedicated && !GpuWater.WakesOff
                    ? CurOnContactFn : null;
                _curPh = ph;
                wet = Sum(c, m, ph.CenterOfMassWorld, Math.Max(1, ph.Mass), CurVelFn,
                    water, g, out F, out T, entry, onContact, waves: !HopelessWorlds.Net.Multiplayer, displace: false,
                    travelUp: topologyWater.Up, travelDensity: OceanConfig.TravelDensity(waterAtCentre));
                displaced = hull.AddLift(m, ph.CenterOfMassWorld, waterAtCentre, ph.LinearVelocity,
                    ph.AngularVelocity, Math.Max(1, ph.Mass), water, g, !HopelessWorlds.Net.Multiplayer, ref F, ref T);
            }
            finally { _curPh = null; _curStill = default(PlanetWater.StillSampler); }
            HullContactFx.Contact contact = _curContact;
            _curContact = default(HullContactFx.Contact);
            if (wet == 0 && displaced <= 0) { _telemetry.Remove(grid.EntityId); _hullIndex.Remove(grid.EntityId); return 0; }
            if (HopelessWorlds.TidewrightConfig.WaterImpactDamage && (freshEntry || (prevPct < 0.08f && hull.LastPercentUnderwater >= 0.08f)))
            {
                WaterBlockGameplay.OnGridWaterEntry(grid, ph.LinearVelocity, waterAtCentre, upHint, g);
                if (grid.Closed || grid.MarkedForClose || grid.Physics == null) { _telemetry.Remove(grid.EntityId); _hullIndex.Remove(grid.EntityId); return 0; }
            }
            _displaced += displaced;
            _flooded += hull.Flooded;
            wet = Math.Max(1, wet);
            double weightN = Math.Max(1, ph.Mass) * g;
            float oxy = 0f;
            var planet = MyGamePruningStructure.GetClosestPlanet(ph.CenterOfMassWorld);
            if (planet != null && planet.HasAtmosphere) oxy = planet.GetOxygenForPosition(ph.CenterOfMassWorld);
            double depthDown = waterAtCentre.Hit ? Math.Max(0.0, waterAtCentre.Depth) : 0.0;
            _telemetry[grid.EntityId] = new GridTelemetry
            {
                BuoyancyForce = hull.LastBuoyancyForce,
                CenterOfBuoyancy = hull.LastCenterOfBuoyancy,
                DragForce = LastSumTravelDrag,
                FluidVelocity = Vector3.Zero,
                FluidDepth = waterAtCentre.Hit ? -waterAtCentre.Depth : double.PositiveInfinity,
                FluidPressure = AeroWater.ComputePressureKpa(OceanConfig.TravelDensity(waterAtCentre), g, depthDown, oxy),
                PercentUnderwater = hull.LastPercentUnderwater,
                WeightN = weightN,
                BuoyancyRatio = hull.LastBuoyancyForce.Length() / Math.Max(1.0, weightN),
                StampTick = Environment.TickCount
            };
            LastWet = ph.CenterOfMassWorld; LastWetTick = Environment.TickCount;   // 2026-10-25 where the field's plane may be laid (GpuWater.HydroPlane)
            Grids++; Cubes += wet; LastN += F.Length(); LastWeight += weightN;
            _maxTorque = Math.Max(_maxTorque, T.Length());
            // 2026-10-25 THE TORQUE MUST GO IN THE BODY'S FRAME. Read from the game (Sandbox.Game MyPhysicsBody.AddForceInternal):
            // APPLY_WORLD_FORCE calls ApplyForceWorld(force, position) and DROPS the torque argument, so the grids were lifted at their
            // centre of mass with no righting moment and none of the drag's turning. ADD_BODY_FORCE_AND_BODY_TORQUE takes both in the
            // body's frame, turns them to the world by the rigid body's matrix, and with no position applies the force at the centre
            // of mass (F dt) and the torque as an angular impulse (T dt), dt 1/60 s.
            var toBody = MatrixD.Transpose(m);
            ph.AddForce(MyPhysicsForceType.ADD_BODY_FORCE_AND_BODY_TORQUE, (Vector3)Vector3D.TransformNormal(F, toBody), null, (Vector3)Vector3D.TransformNormal(T, toBody));
            if (contact.Force > 0)
            {
                try { HullContactFx.Record(grid, contact); }
                catch (Exception ex) { HullContactFx.Report(ex); }
            }
            return wet;
        }

        /// <summary>Game-free (test/InteractionCheck): the force and the torque about 'com' the water puts on a grid of cubes 'c' at world
        /// matrix 'm', 'mass' kg, its velocity at a point 'velAt', the water at a point 'water'. Returns the cubes in the water.</summary>
        internal static int Sum(GpuWakeSources.GridCache c, MatrixD m, Vector3D com, double mass, Func<Vector3D, Vector3D> velAt, Func<Vector3D, WaterSample> water, double g, out Vector3D F, out Vector3D T, double entry = 0,
            Action<HullContactFx.Contact> onContact = null, bool waves = false, bool displace = true, Vector3D? travelUp = null,
            double travelDensity = OceanConfig.DefaultTravelDensity)
        {
            HullContactFx.Contact strongest = default(HullContactFx.Contact);
            F = Vector3D.Zero; T = Vector3D.Zero; int wet = 0;
            LastSumTravelDrag = Vector3D.Zero;
            int n = c.Centre.Count; double cube = c.Cube;
            double shareMass = mass / Math.Max(1, n);
            double scale = c.KeptCells > 0 ? (double)c.Cells / c.KeptCells : 1;   // the hull in cubes past MaxBuckets, spread over the kept
            var up = travelUp ?? water(com).Up;
            if (up.LengthSquared() < 0.5) up = m.Up;
            var toBody = MatrixD.Transpose(m);
            var localUp = Vector3D.TransformNormal(up, toBody);
            var velocity = velAt(com);
            var travel = velocity - up * Vector3D.Dot(velocity, up);
            double travelSpeed = travel.Length();
            int travelSteps = PathSteps(velocity.Length() * Dt, cube);
            WetBounds[] swept = null;
            if (travelSpeed > 0.001 && travelSteps > 1)
            {
                swept = _sweptScratch ?? (_sweptScratch = new WetBounds[MaxSub]);
                Array.Clear(swept, 0, travelSteps);
            }
            WetBounds bounds = default(WetBounds);
            for (int i = 0; i < n; i++)
            {
                var at = Vector3D.Transform(c.Centre[i], m);
                var vi = velAt(at); double run = vi.Length() * Dt;
                // 2026-11-10 SUB-STEPS (the Overlord: "If any of this can help the water, then it needs to be implemented there as well";
                // the CCD list, 18:32 item 9): a cube that moves more than half its side in a step meets the water along its PATH, not at
                // the point where the step starts -- a grid skimming a 3 m stream at 200 m/s was dry at both ends of every step and felt no
                // water at all. Its force is the mean over n points along the coming step (n = run / (side / 4), at most 16; measured: InteractionCheck, a 2.5 m grid at 400 m/s).
                int ns = Math.Max(travelSteps, PathSteps(run, cube));
                Vector3D fi = Vector3D.Zero, lift = Vector3D.Zero; bool any = false;
                for (int k = 0; k < ns; k++)
                {
                    var q = ns == 1 ? at : at + vi * (Dt * (k + 0.5) / ns);
                    var s = water(q);
                    if (!s.Hit) continue;
                    if (travelSpeed > 0.001)
                    {
                        if (swept == null) bounds.Include(c.Centre[i], c.HalfSpan[i], localUp, s.Depth);
                        else swept[k * travelSteps / ns].Include(c.Centre[i], c.HalfSpan[i], localUp, s.Depth);
                    }
                    bool movingSurface = waves && HullDisplacement.HasWaves(s);
                    double height = movingSurface && i < c.HalfSpan.Count ? ProjectDepth(c.HalfSpan[i], m, s.Up) : cube;
                    double immersion = s.Depth + height / 2;
                    if (immersion <= 0) continue;
                    any = true;
                    double fill = c.Fill[i] * scale;
                    if (movingSurface && immersion < height)
                    {
                        _waveContacts++;
                        _lowestWave = Math.Min(_lowestWave, s.Wave);
                        _highestWave = Math.Max(_highestWave, s.Wave);
                    }
                    var forceAtPoint = CubeForce(fill, cube, s.Depth, s.Up, vi - travel, shareMass, g, height,
                        radiation: displace || !movingSurface);
                    if (!displace)
                        forceAtPoint -= s.Up * (RhoW * g * HullDisplacement.ImmersedVolume(fill * cube * cube * cube, s.Depth, height));
                    double band = Math.Min(0.40 * height, 0.45);
                    if (entry > 0 && immersion < band && !s.Frozen && s.Owner != null
                        && s.Owner.Sheet != null && s.Owner.Waves != null)
                    {
                        // Follow the same piece of hull back one short interval to measure
                        // closure with the wave. Approaching a face counts as a water entry.
                        const double interval = 1.0 / 30.0;
                        var prior = s.Owner.Plane(q - vi * interval);
                        double sx, sy;
                        double priorWave = s.Owner.Surface(prior.X, prior.Y, WaterBody.Time - interval, 0, out sx, out sy);
                        double closing = (s.Wave - priorWave) / interval - Vector3D.Dot(vi, s.Up);
                        double force = EntryForce(fill, cube, immersion, band, closing, shareMass, g, entry);
                        forceAtPoint += s.Up * force;
                        if (onContact != null && closing >= 1 && force / ns > strongest.Force)
                        {
                            strongest = new HullContactFx.Contact {
                                Position = q + s.Up * s.Depth, Up = s.Up, Motion = vi,
                                Force = force / ns, Speed = closing, Radius = Math.Max(0.12, Math.Min(0.8, cube * 0.5))
                            };
                        }
                    }
                    fi += forceAtPoint;
                    // Local sideways drag damps rotation. Translation gets its
                    // own centre-of-mass force from the wetted hull below.
                    lift += s.Up * Vector3D.Dot(forceAtPoint, s.Up);
                }
                if (!any) continue;
                wet++; if (ns > 1) { fi /= ns; lift /= ns; SubStepCubes++; }
                F += lift; T += Vector3D.Cross(at - com, fi);
            }
            if (travelSpeed > 0.001)
            {
                var localTravel = Vector3D.TransformNormal(travel, toBody);
                var localDrag = bounds.Drag(localTravel);
                if (swept != null)
                {
                    for (int si = 0; si < travelSteps; si++) localDrag += swept[si].Drag(localTravel);
                    localDrag /= travelSteps;
                }
                var drag = Vector3D.TransformNormal(localDrag, m) * (travelDensity * Dt);
                drag -= up * Vector3D.Dot(drag, up);
                double magnitude = drag.Length();
                double limit = 0.5 * mass * travelSpeed / Dt;
                if (magnitude > limit) drag *= limit / magnitude;
                F += drag;
                LastSumTravelDrag = drag;
                _travelDrag += Math.Min(magnitude, limit);
            }
            if (strongest.Force > 0) onContact(strongest);
            return wet;
        }

        static int PathSteps(double distance, double cube)
        {
            return SubSteps && distance > cube * 0.25 ? Math.Min(MaxSub, (int)Math.Ceiling(distance / (cube * 0.25))) : 1;
        }

        /// <summary>Froude number compares the hull's speed with gravity waves on its own length scale.</summary>
        internal static double EntryWeight(double speed, double length, double g)
        {
            double froude = speed / Math.Sqrt(g * Math.Max(length, 0.5));
            double u = Math.Max(0.0, Math.Min(1.0, (froude - 0.45) / 0.40));
            return u * u * (3 - 2 * u);
        }

        /// <summary>An upward re-entry pressure over the first shallow band of wet contact.</summary>
        internal static double EntryForce(double fill, double cube, double immersion, double band,
            double closing, double shareMass, double g, double entry)
        {
            if (immersion <= 0 || immersion >= band || closing <= 0.35) return 0;
            double u = immersion / band;
            double pulse = Math.Min(u / 0.35, (1 - u) / 0.65);
            double speed = Math.Min(closing - 0.35, 8.0);
            double area = cube * cube * Math.Pow(fill, 2.0 / 3.0);
            double pressure = 0.5 * RhoW * area * speed * speed;
            return pulse * entry * Math.Min(pressure, 2 * shareMass * g);
        }

        /// <summary>Game-free (test/InteractionCheck): the force on one cube -- 'fill' its share of blocks, 'cube' its side (m), its centre
        /// 'depth' m under the moving surface, 'up' the surface's, 'v' its velocity through the water, 'shareMass' its share of the
        /// grid's mass: buoyancy rho g V f up, drag 1/2 rho Cd A |v| v against v (at most half the share's momentum in a 1/60 s step).</summary>
        internal static double ProjectDepth(Vector3D halfSpan, MatrixD world, Vector3D up)
        {
            return Math.Max(0.05, 2 * (Math.Abs(Vector3D.Dot(world.Right, up)) * halfSpan.X +
                                      Math.Abs(Vector3D.Dot(world.Up, up)) * halfSpan.Y +
                                      Math.Abs(Vector3D.Dot(world.Backward, up)) * halfSpan.Z));
        }

        internal static Vector3D CubeForce(double fill, double cube, double depth, Vector3D up, Vector3D v, double shareMass, double g)
        {
            return CubeForce(fill, cube, depth, up, v, shareMass, g, cube, radiation: true);
        }

        // A bucket's part below the local water plane contributes to the hull's
        // overall wet dimensions. The submerged envelope clips continuously as
        // the hull pitches or lifts clear of the surface.
        struct WetBounds
        {
            bool _wet;
            Vector3D _min, _max;

            internal void Include(Vector3D centre, Vector3D half, Vector3D up, double depth)
            {
                double extent = Math.Abs(up.X) * half.X + Math.Abs(up.Y) * half.Y + Math.Abs(up.Z) * half.Z;
                double wetDepth = depth + extent;
                if (wetDepth <= 0) return;
                var lo = centre - half;
                var hi = centre + half;
                if (depth < extent)
                {
                    Clip(ref lo.X, ref hi.X, up.X, wetDepth);
                    Clip(ref lo.Y, ref hi.Y, up.Y, wetDepth);
                    Clip(ref lo.Z, ref hi.Z, up.Z, wetDepth);
                }
                _min = _wet ? Vector3D.Min(_min, lo) : lo;
                _max = _wet ? Vector3D.Max(_max, hi) : hi;
                _wet = true;
            }

            static void Clip(ref double lo, ref double hi, double up, double depth)
            {
                if (up > 1e-9) hi = Math.Min(hi, lo + depth / up);
                if (up < -1e-9) lo = Math.Max(lo, hi + depth / up);
            }

            internal Vector3D Drag(Vector3D v)
            {
                if (!_wet) return Vector3D.Zero;
                var size = _max - _min;
                return -new Vector3D(
                    v.X * Math.Abs(v.X) * size.Y * size.Z,
                    v.Y * Math.Abs(v.Y) * size.X * size.Z,
                    v.Z * Math.Abs(v.Z) * size.X * size.Y);
            }
        }

        internal static Vector3D CubeForce(double fill, double cube, double depth, Vector3D up, Vector3D v, double shareMass, double g,
            double height, bool radiation)
        {
            double f = Math.Max(0, Math.Min(1, (depth + height / 2) / height));
            if (f <= 0) return Vector3D.Zero;
            double vol = fill * cube * cube * cube;                                  // the cube's blocks
            var fb = up * (RhoW * g * vol * f);
            double sp = v.Length();
            if (sp <= 1e-3) return fb;
            // 2026-10-25 the area the motion meets: the wet cube's bottom across the surface (its whole face, however little is under)
            // and its wet side along it -- not the face times the wet share, which left the hull's bottom almost no drag in heave
            double fs = Math.Pow(Math.Max(fill, 1e-3), 2.0 / 3.0), vu = Vector3D.Dot(v, up) / sp;
            double area = fs * (cube * cube * Math.Abs(vu) + cube * cube * f * Math.Sqrt(Math.Max(0, 1 - vu * vu)));
            var resist = v / sp * (0.5 * RhoW * Cd * area * sp * sp);
            // RADIATION DAMPING: a hull moving up and down through the surface makes waves, and they carry its energy away -- what
            // stops a ship's heave and roll (Journee & Massie, Offshore Hydromechanics, ch. 6: heave damping a tenth to a third of
            // critical for barges). Per cube across the surface: c = 2 zeta sqrt(k m), k = rho g A its waterplane, zeta Zeta (CHOSEN).
            if (radiation && f < 1)
            {
                double k = RhoW * g * cube * cube * fs * cube / height;
                resist += up * (2 * Zeta * Math.Sqrt(k * shareMass) * Vector3D.Dot(v, up));
            }
            double mag = resist.Length(), cap = 0.5 * shareMass * sp * 60;
            if (mag > cap) resist *= cap / mag;
            return fb - resist;
        }
        internal const double Zeta = 0.2, Dt = 1 / 60.0; internal const int MaxSub = 16;
        internal static bool SubSteps = true; internal static long SubStepCubes;   // the probe: cubes forced from their path this session

        internal static string Status()
        {
            if (Off) return "grid buoyancy off (/water buoyancy on)";
            string waves = _waveContacts == 0 ? "no live wave contacts" :
                _waveContacts + " live wave contacts, " + (_highestWave - _lowestWave).ToString("0.00") + " m of sampled height spread";
            return waves + "; travel drag " + (_travelDrag / 1000).ToString("0.0") + " kN; displacement " + _displaced.ToString("0.0") + " m3, flooded void " +
                _flooded.ToString("0.0") + " m3; max water torque " + (_maxTorque / 1000).ToString("0.00") + " kN*m; grid buoyancy: " + Grids + " grid(s) in the water this step, " + Cubes + " cube(s) wet, " + (LastN / 1000).ToString("0.0") + " kN" + (LastWeight > 0 ? " (" + (100 * LastN / LastWeight).ToString("0") + " % of their weight: about 100 floating at rest)" : "") + ", " + LastMs.ToString("0.00") + " ms, cubes forced along their path (fast) " + SubStepCubes + (Fault != null ? "; FAULT " + Fault : "") + "; " + Afloat + " kept afloat, " + FarFound + " found by the world sweep (" + LastSweepGrids + " movable grids, " + LastSweepMs.ToString("0.0") + " ms); " + PlanetWater.Last;
        }
    }
}
