// 2026-10-24 WHAT PUSHES THE WATER: the interaction field's stamps (GpuWake), built on the game thread with the GPU water's frame
// (GpuWater.Build) and stepped on the render thread (GpuWater.WakeFrame). Owner: "propagating waves and foam from player and grid
// interaction plus splashes and water displacement from both. Also when grids fly above they displace the air around them".
//
// Every number is the physics' own unless marked CHOSEN or GUESS (design and sources: vault Inbox/2026-10-24-water-interaction-design.md).
//
// BODIES IN THE WATER (characters, grids) hold the surface down by what they displace: a stamp of 'depth' d = p / (rho g) where
// the body cuts the surface. Moving, that pressure makes the bow wave, the trough along the hull and the Kelvin wake by itself
// (GpuWake's exact dispersion: the feathery V, not a painted wedge). A body that comes in fast also gives the surface a cavity at
// once (the height impulse: down by the stagnation height U^2 / 2g, capped by its size), whose collapse sends the rings out.
// The bow deposits local foam. Several soft sources feed turbulent wash just aft of the stern.
// Moving pressure at the bow and stern excites the gravity waves; GpuWake whitens their crowns where they steepen.
//   - a character: a capsule 1.8 m tall, its waterline 0.6 x 0.44 m (CHOSEN, a torso), what it displaces pi r^2 x its draft
//     (r 0.17 m, as SwimModel shares a body's volume) spread over that waterline;
//   - a grid: its buckets find the still-water waterline. Speed controls the steady bow and stern pressures;
//     fast vertical entries perturb the water briefly. The waterline footprint blocks the interaction field.
// THRUSTERS over water (air displacement): a round jet (Hussein, Capp & George 1994; Pope 'Turbulent Flows'): from a nozzle d0
// at U0 = sqrt(T / (rho_a A0)), the centreline speed Uc = U0 min(1, 5.8 d0 / z), the width s = max(d0 / 2, 0.1 z); where it
// meets the water its momentum is the thrust, spread as a pressure p0 = T / (pi s^2): the dimple d = p0 / (rho_w g) and the
// rings it sends out; foam from an outwash of 4 m/s (whitecaps begin at 3-4 m/s of wind), spray from 8 m/s (spume, Andreas
// 2010; GpuWakeSplash). Past 50 nozzle widths the jet is taken to be spent into the air (GUESS: 1 / (1 + (z / 50 d0)^2)).
// A FAST LOW GRID pushes the air under it: a pressure 1/2 rho_a U^2 Cp exp(-2 h / L) over its footprint (GUESS: Cp 0.3; a
// wing-in-ground craft carries its weight this way), which moves over the water as a wake of its own.
using System;
using System.Collections.Generic;
using Sandbox;
using Sandbox.Game.Entities;
using Sandbox.Game.GameSystems;
using Sandbox.Game.World;
using Sandbox.ModAPI;
using VRage.Game.Entity;
using VRage.Game.ModAPI;
using VRage.ModAPI;
using VRageMath;
using IngameThrust = Sandbox.ModAPI.Ingame.IMyThrust;

namespace HopelessWater
{
    internal static class GpuWakeSources
    {
        internal const double Reach = 2000;               // m round the camera (the coarsest window's half)
        internal const int MaxBuckets = 96;               // a grid's cubes (CHOSEN)
        internal const double RhoW = 1000, RhoA = 1.2;
        internal static float G = 9.81f;
        internal static int LastStamps, LastBodies, LastJets, LastShips, LastShots;
        internal static long TotalShots, TotalBulletShots, TotalMissileShots, TotalBlastShots;
        internal static double LastShipSpeed, LastShipHead, LastShipWash;
        static double _wakeLogged;
        internal static string Fault;

        internal sealed class GridCache
        {
            internal int Blocks = -1; internal double Cube; internal int B; internal int Cells, KeptCells; internal double Built = -1e9;
            internal double CellSize;
            internal Vector3D[] WakeCells = Array.Empty<Vector3D>();
            internal readonly WakeSection[] Sections = new WakeSection[128];
            internal readonly List<Vector3D> Centre = new List<Vector3D>();      // local (m)
            internal readonly List<Vector3D> HalfSpan = new List<Vector3D>(); // occupied extents about each bucket centre (metres)
            internal readonly List<float> Fill = new List<float>();             // blocks in the cube / B^3
            internal readonly List<float> Column = new List<float>();           // blocks in the cube / B^2 x grid size (m of solid a column holds)
            internal readonly List<IngameThrust> Thrusters = new List<IngameThrust>();
            internal readonly List<float> Nozzle = new List<float>();
            internal readonly List<bool> IsHydrogen = new List<bool>();
            internal double Seen;
            internal double[] Wet = Array.Empty<double>();
            internal bool WaterlineKnown;
        }
        static readonly Dictionary<long, GridCache> _grids = new Dictionary<long, GridCache>();
        static readonly Dictionary<long, double> _wasIn = new Dictionary<long, double>();   // character id to its last submerged height
        static readonly List<IMySlimBlock> _blocks = new List<IMySlimBlock>();
        static readonly List<MyEntity> _nearEntities = new List<MyEntity>();
        static readonly List<long> _drop = new List<long>();
        static readonly List<MyEntity> _missileEntities = new List<MyEntity>();
        struct RemovedShot
        {
            public ulong Key;
            public int Frame;
            public Vector3D MuzzleOrigin;
            public Vector3D EndPos;
            public Vector3D Velocity;
            public double MassOrDamage;
            public double ExplosionRadius;
            public bool IsMissile;
            public bool IsExplosive;
        }
        const int MaxRemovedShots = 64;
        const int SplashedKeyRingSize = 256;
        static readonly object _removedLock = new object();
        static readonly RemovedShot[] _removedShots = new RemovedShot[MaxRemovedShots];
        static readonly RemovedShot[] _drainedShots = new RemovedShot[MaxRemovedShots];
        static int _removedCount;
        static readonly ulong[] _splashedKeys = new ulong[SplashedKeyRingSize];
        static int _splashedKeyCursor;
        static Sandbox.Game.Weapons.MyProjectiles _hookedProjectiles;
        static Sandbox.Game.Weapons.MyMissiles _hookedMissiles;
        static double _lastNow;
        static int _lastShotFrame = -1;

        internal static void EndSession()
        {
            try
            {
                if (_hookedProjectiles != null)
                {
                    _hookedProjectiles.OnProjectileRemoving -= OnProjectileRemoving;
                    _hookedProjectiles = null;
                }
            }
            catch { _hookedProjectiles = null; }
            try
            {
                if (_hookedMissiles != null)
                {
                    _hookedMissiles.OnMissileRemoved -= OnMissileRemoved;
                    _hookedMissiles = null;
                }
            }
            catch { _hookedMissiles = null; }
            lock (_removedLock) _removedCount = 0;
            Array.Clear(_splashedKeys, 0, _splashedKeys.Length);
            _splashedKeyCursor = 0;
            _lastShotFrame = -1;
            TotalShots = 0; TotalBulletShots = 0; TotalMissileShots = 0; TotalBlastShots = 0;
            _grids.Clear();
            _wasIn.Clear();
        }

        static void EnsureShotHooks(Sandbox.Game.Weapons.MyProjectiles pr, Sandbox.Game.Weapons.MyMissiles ms)
        {
            if (!ReferenceEquals(_hookedProjectiles, pr))
            {
                if (_hookedProjectiles != null)
                {
                    try { _hookedProjectiles.OnProjectileRemoving -= OnProjectileRemoving; } catch { }
                }
                _hookedProjectiles = pr;
                if (pr != null) pr.OnProjectileRemoving += OnProjectileRemoving;
            }
            if (!ReferenceEquals(_hookedMissiles, ms))
            {
                if (_hookedMissiles != null)
                {
                    try { _hookedMissiles.OnMissileRemoved -= OnMissileRemoved; } catch { }
                }
                _hookedMissiles = ms;
                if (ms != null) ms.OnMissileRemoved += OnMissileRemoved;
            }
        }

        static ulong ProjectileKey(Vector3D muzzleOrigin, float maxTrajectory)
        {
            unchecked
            {
                ulong h = 14695981039346656037UL;
                h = (h ^ (ulong)BitConverter.DoubleToInt64Bits(muzzleOrigin.X)) * 1099511628211UL;
                h = (h ^ (ulong)BitConverter.DoubleToInt64Bits(muzzleOrigin.Y)) * 1099511628211UL;
                h = (h ^ (ulong)BitConverter.DoubleToInt64Bits(muzzleOrigin.Z)) * 1099511628211UL;
                h = (h ^ (ulong)BitConverter.DoubleToInt64Bits((double)maxTrajectory)) * 1099511628211UL;
                return h == 0 ? 1UL : h;
            }
        }

        static ulong MissileKey(long entityId)
        {
            unchecked
            {
                ulong h = ((ulong)entityId) ^ 0x9E3779B97F4A7C15UL;
                return h == 0 ? 1UL : h;
            }
        }

        static bool HasSplashedKey(ulong key)
        {
            for (int i = 0; i < _splashedKeys.Length; i++)
                if (_splashedKeys[i] == key) return true;
            return false;
        }

        static void MarkSplashedKey(ulong key)
        {
            _splashedKeys[_splashedKeyCursor] = key;
            _splashedKeyCursor = (_splashedKeyCursor + 1) & (SplashedKeyRingSize - 1);
        }

        static void OnProjectileRemoving(ref MyProjectileInfo p, int index)
        {
            Vector3D curPos, muzzleOrigin;
            WaterShotEntry.ResolveProjectileEndpoints(p.Position, p.Origin, p.Velocity, out curPos, out muzzleOrigin);
            double massDamage = 100.0;
            double explRadius = 0.0;
            bool isExplosive = false;
            var ammo = p.ProjectileAmmoDefinition as Sandbox.Definitions.MyProjectileAmmoDefinition;
            if (ammo != null)
            {
                if (ammo.ProjectileMassDamage > 0f) massDamage = ammo.ProjectileMassDamage;
                if (ammo.ProjectileExplosionDamage > 0f && ammo.ProjectileExplosionRadius > 0f)
                {
                    explRadius = ammo.ProjectileExplosionRadius;
                    isExplosive = explRadius >= 1.5;
                }
            }
            var session = MySession.Static;
            EnqueueRemovedShot(new RemovedShot
            {
                Key = ProjectileKey(muzzleOrigin, p.MaxTrajectory),
                Frame = session != null ? session.GameplayFrameCounter : 0,
                MuzzleOrigin = muzzleOrigin,
                EndPos = curPos,
                Velocity = p.Velocity,
                MassOrDamage = massDamage,
                ExplosionRadius = explRadius,
                IsMissile = false,
                IsExplosive = isExplosive,
            });
        }

        static void OnMissileRemoved(IMyMissile missile)
        {
            var m = missile as Sandbox.Game.Weapons.MyMissile;
            if (m == null || m.PositionComp == null) return;
            double mass = 45.0;
            double explRadius = 3.5;
            bool isExplosive = true;
            var ammo = m.AmmoDefinition as Sandbox.Definitions.MyMissileAmmoDefinition;
            if (ammo != null)
            {
                if (ammo.MissileMass > 0f) mass = ammo.MissileMass;
                isExplosive = ammo.IsExplosive && ammo.MissileExplosionDamage > 0f && ammo.MissileExplosionRadius >= 1.5;
                explRadius = (ammo.IsExplosive && ammo.MissileExplosionDamage > 0f) ? ammo.MissileExplosionRadius : 0.0;
            }
            var session = MySession.Static;
            EnqueueRemovedShot(new RemovedShot
            {
                Key = MissileKey(m.EntityId),
                Frame = session != null ? session.GameplayFrameCounter : 0,
                MuzzleOrigin = m.Origin,
                EndPos = m.PositionComp.GetPosition(),
                Velocity = (Vector3D)m.LinearVelocity,
                MassOrDamage = mass,
                ExplosionRadius = explRadius,
                IsMissile = true,
                IsExplosive = isExplosive,
            });
        }

        static Vector3D BackProjectLowAltitudeMissile(Vector3D origin, Vector3D velocity, Vector3D prevPos, Vector3D centre, double levelSq, double minOrigSq)
        {
            double origSq = Vector3D.DistanceSquared(origin, centre);
            if (origSq <= levelSq && origSq > minOrigSq)
            {
                double speedSq = velocity.LengthSquared();
                if (speedSq >= 1.0 && !double.IsInfinity(speedSq))
                {
                    Vector3D backLaunch = origin - velocity * (4.5 / Math.Sqrt(speedSq));
                    if (Vector3D.DistanceSquared(backLaunch, centre) > levelSq) return backLaunch;
                }
            }
            return prevPos;
        }

        static void EnqueueRemovedShot(RemovedShot shot)
        {
            lock (_removedLock)
            {
                if (_removedCount < MaxRemovedShots) _removedShots[_removedCount++] = shot;
            }
        }

        // The frame is handed to the render thread, which may still be reading frame N's list while the game thread builds N+1: a ring, not one list.
        // (The hull list is NOT pooled: GpuWake keeps it in a readback snapshot that the game thread reads long after the frame.)
        const int StampRing = 4;
        static readonly List<WakeStamp>[] _stampRing = { new List<WakeStamp>(), new List<WakeStamp>(), new List<WakeStamp>(), new List<WakeStamp>() };
        static int _stampRingAt;

        /// <summary>The game thread, with the frame: this frame's stamps on the field's plane -- 'lake' (a body's sea tile, or the plane
        /// over Hydro's water, GpuWater.HydroPlane), its still level 'level' (m from the planet's centre); null lake: none.</summary>
        internal static List<WakeStamp> Collect(GpuFrame f, WaterLake lake, double level, Vector3D eye, double now)
        {
            _stampRingAt = (_stampRingAt + 1) % StampRing;
            var list = _stampRing[_stampRingAt]; list.Clear();
            LastStamps = 0; LastBodies = 0; LastJets = 0; LastShips = 0; LastShots = 0;
            LastShipSpeed = LastShipHead = LastShipWash = 0;
            if (now < _lastNow) _wakeLogged = 0;
            GpuWakeSplash.Dt = _lastNow > 0 && now > _lastNow ? Math.Min(0.1, now - _lastNow) : 1 / 60.0; _lastNow = now;
            if (lake == null || lake.Sheet == null || MyAPIGateway.Entities == null)
            {
                lock (_removedLock) _removedCount = 0;
                return list;
            }
            try
            {
                var gv = MyGravityProviderSystem.CalculateNaturalGravityInPoint(eye);
                double gl = gv.Length(); G = gl > 0.1 ? (float)gl : 9.81f;
                var sphere = new BoundingSphereD(eye, Reach);
                _nearEntities.Clear();
                try
                {
                    MyGamePruningStructure.GetAllTopMostEntitiesInSphere(ref sphere, _nearEntities, MyEntityQueryType.Both);
                    f.WakeHulls = new List<WakeHull>();
                    for (int i = 0; i < _nearEntities.Count; i++)
                    {
                        var e = _nearEntities[i];
                        if (e == null || !e.InScene || e.Closed || e.MarkedForClose) continue;
                        if (list.Count >= GpuWake.MaxStamps) break;
                        var ch = e as IMyCharacter;
                        if (ch != null) { Character(list, lake, ch); continue; }
                        var grid = e as IMyCubeGrid;
                        if (grid != null && grid.Physics != null && !grid.IsStatic) Grid(list, f.WakeHulls, lake, level, grid, now);
                    }
                    if (!HopelessWorlds.Net.Dedicated)
                    {
                        var session = MySession.Static;
                        if (session != null && !MySandboxGame.IsPaused)
                        {
                            int frame = session.GameplayFrameCounter;
                            if (_lastShotFrame < 0 || frame < _lastShotFrame) _lastShotFrame = frame - 1;
                            int df = frame - _lastShotFrame;
                            if (df > 0)
                            {
                                _lastShotFrame = frame;
                                CollectShots(list, lake, level, eye, Math.Min(0.25, df * (1.0 / 60.0)), frame);
                            }
                        }
                    }
                    _drop.Clear();
                    foreach (var kv in _grids) if (now - kv.Value.Seen > 10) _drop.Add(kv.Key);
                    for (int i = 0; i < _drop.Count; i++) _grids.Remove(_drop[i]);
                }
                finally
                {
                    _nearEntities.Clear();
                }
            }
            catch (Exception ex) { if (Fault == null) { Fault = ex.Message; Log.Line("gpu water: the wake sources threw (no stamps this frame; once) -- " + ex); } }
            LastStamps = list.Count;
            return list;
        }

        static void CollectShots(List<WakeStamp> list, WaterLake lake, double level, Vector3D eye, double dt, int currentFrame)
        {
            if (double.IsNaN(level) || double.IsInfinity(level) || level <= 1.0) return;
            const double ShotRange = 600.0;
            const double ShotRangeSq = ShotRange * ShotRange;
            const int MaxProjectileScan = 512;
            const int MaxShotSplashesPerFrame = 32;
            double levelSq = level * level;
            double missileOriginMinR = Math.Max(1.0, level - 4.5);
            double missileOriginMinRSq = missileOriginMinR * missileOriginMinR;
            int emitted = 0;
            // Game-thread only (called from GpuWakeSources.Collect while unpaused).
            var pr = Sandbox.Game.Weapons.MyProjectiles.Static;
            var ms = Sandbox.Game.Weapons.MyMissiles.Static;
            EnsureShotHooks(pr, ms);

            // 1. Live projectiles (rifles, pistols, gatlings, autocannons).
            int pCount = pr != null ? pr.GetAllProjectileCount() : 0;
            int scan = Math.Min(pCount, MaxProjectileScan);
            for (int i = 0; i < scan && emitted < MaxShotSplashesPerFrame; i++)
            {
                var p = pr.GetProjectile(i);
                Vector3D curPos, muzzleOrigin;
                WaterShotEntry.ResolveProjectileEndpoints(p.Position, p.Origin, p.Velocity, out curPos, out muzzleOrigin);
                if (Vector3D.DistanceSquared(curPos, eye) > ShotRangeSq) continue;
                if (Vector3D.DistanceSquared(muzzleOrigin, lake.Centre) <= levelSq) continue;
                ulong key = ProjectileKey(muzzleOrigin, p.MaxTrajectory);
                if (HasSplashedKey(key)) continue;
                double massDamage = 100.0;
                double explRadius = 0.0;
                var ammo = p.ProjectileAmmoDefinition as Sandbox.Definitions.MyProjectileAmmoDefinition;
                if (ammo != null)
                {
                    if (ammo.ProjectileMassDamage > 0f) massDamage = ammo.ProjectileMassDamage;
                    if (ammo.ProjectileExplosionRadius > 0f) explRadius = ammo.ProjectileExplosionRadius;
                }
                if (TryEmitShotSplash(list, lake, level, curPos - p.Velocity * dt, curPos, p.Velocity, false, massDamage, explRadius, ref emitted))
                {
                    MarkSplashedKey(key);
                    TotalBulletShots++;
                }
            }

            // 2. Live missiles / shells / railguns / torpedoes (MyMissile covers rockets, assault cannons, artillery, railguns, torpedoes).
            if (ms != null && emitted < MaxShotSplashesPerFrame)
            {
                var shotSphere = new BoundingSphereD(eye, ShotRange);
                _missileEntities.Clear();
                try
                {
                    ms.GetAllMissilesInSphere(ref shotSphere, _missileEntities);
                    for (int i = 0; i < _missileEntities.Count && emitted < MaxShotSplashesPerFrame; i++)
                    {
                        var m = _missileEntities[i] as Sandbox.Game.Weapons.MyMissile;
                        if (m == null || !m.InScene || m.Closed || m.MarkedForClose || m.PositionComp == null) continue;
                        var position = m.PositionComp.GetPosition();
                        if (Vector3D.DistanceSquared(position, eye) > ShotRangeSq) continue;
                        // Allow low-altitude launches where SPAWN_DISTANCE (4 m) places m.Origin just under level.
                        if (Vector3D.DistanceSquared(m.Origin, lake.Centre) <= missileOriginMinRSq) continue;
                        ulong key = MissileKey(m.EntityId);
                        if (HasSplashedKey(key)) continue;
                        double mass = 45.0;
                        double explRadius = 3.5;
                        var ammo = m.AmmoDefinition as Sandbox.Definitions.MyMissileAmmoDefinition;
                        if (ammo != null)
                        {
                            if (ammo.MissileMass > 0f) mass = ammo.MissileMass;
                            explRadius = (ammo.IsExplosive && ammo.MissileExplosionDamage > 0f) ? ammo.MissileExplosionRadius : 0.0;
                        }
                        var vel = (Vector3D)m.LinearVelocity;
                        // If a low-altitude launch placed m.Origin just under water (MyMissile.SPAWN_DISTANCE = 4 m),
                        // back-project prevPos along velocity up to 4.5 m to catch the entry point under the launcher.
                        Vector3D prevPos = BackProjectLowAltitudeMissile(m.Origin, vel, position - vel * dt, lake.Centre, levelSq, missileOriginMinRSq);
                        if (TryEmitShotSplash(list, lake, level, prevPos, position, vel, true, mass, explRadius, ref emitted))
                        {
                            MarkSplashedKey(key);
                            TotalMissileShots++;
                        }
                    }
                }
                finally
                {
                    _missileEntities.Clear();
                }
            }

            // 3. Removed shots (shallow-water seabed hits killed before Draw() + shallow/surface rocket & artillery detonations).
            int drained = 0;
            lock (_removedLock)
            {
                drained = _removedCount;
                for (int i = 0; i < drained; i++) _drainedShots[i] = _removedShots[i];
                _removedCount = 0;
            }
            for (int i = 0; i < drained && emitted < MaxShotSplashesPerFrame; i++)
            {
                var r = _drainedShots[i];
                if (r.Frame > 0 && currentFrame - r.Frame > 15) continue;
                if (Vector3D.DistanceSquared(r.EndPos, eye) > ShotRangeSq) continue;
                bool emittedBlast = false;
                if (r.IsExplosive && r.ExplosionRadius >= 1.5)
                {
                    emittedBlast = TryEmitExplosionPlume(list, lake, level, r.EndPos, r.ExplosionRadius, ref emitted);
                    if (emittedBlast)
                    {
                        MarkSplashedKey(r.Key);
                        TotalBlastShots++;
                    }
                }
                if (emittedBlast || HasSplashedKey(r.Key)) continue;
                double minOrigSq = r.IsMissile ? missileOriginMinRSq : levelSq;
                if (Vector3D.DistanceSquared(r.MuzzleOrigin, lake.Centre) <= minOrigSq) continue;
                // Walk back along velocity up to the 15-tick Low-Sim-Quality projectile raycast window (+ margin), never past muzzle.
                double lookbackDt = Math.Max(dt, 0.26);
                Vector3D back = r.Velocity * lookbackDt;
                Vector3D fromMuzzle = r.EndPos - r.MuzzleOrigin;
                Vector3D segStart = back.LengthSquared() < fromMuzzle.LengthSquared() ? r.EndPos - back : r.MuzzleOrigin;
                if (r.IsMissile)
                    segStart = BackProjectLowAltitudeMissile(r.MuzzleOrigin, r.Velocity, segStart, lake.Centre, levelSq, missileOriginMinRSq);
                if (TryEmitShotSplash(list, lake, level, segStart, r.EndPos, r.Velocity, r.IsMissile, r.MassOrDamage, r.ExplosionRadius, ref emitted))
                {
                    MarkSplashedKey(r.Key);
                    if (r.IsMissile) TotalMissileShots++;
                    else TotalBulletShots++;
                }
            }
        }

        static double SafeSurfaceRadius(WaterSample s, double fallbackLevel)
        {
            double surfR = (!double.IsNaN(s.SurfaceRadius) && !double.IsInfinity(s.SurfaceRadius) && s.SurfaceRadius > 1.0)
                ? s.SurfaceRadius : fallbackLevel;
            double wave = (!double.IsNaN(s.Wave) && !double.IsInfinity(s.Wave)) ? s.Wave : 0.0;
            return s.Ring ? surfR - wave : surfR + wave;
        }

        static bool TryEmitShotSplash(List<WakeStamp> list, WaterLake lake, double level, Vector3D prevPos, Vector3D currentPos,
            Vector3D velocity, bool isMissile, double massOrDamage, double explosionRadius, ref int emitted)
        {
            Vector3D hitPos, hitUp;
            double downwardSpeed;
            if (!WaterShotEntry.TryCrossSurfaceSegment(prevPos, currentPos, velocity, lake.Centre, level, out hitPos, out hitUp, out downwardSpeed)) return false;
            var s = HydroLink.At(hitPos);
            if (!s.Hit || s.Frozen || (s.Owner != null && !ReferenceEquals(s.Owner, lake))) return false;
            // Lift splash visuals onto the actual moving wave surface so plumes never spawn occluded under a wave crest.
            Vector3D surfaceHitPos = lake.Centre + hitUp * SafeSurfaceRadius(s, level);
            if (GridWaterMask.ExcludesCharacter(surfaceHitPos, hitUp, 0.05)) return false;
            var impact = WaterShotEntry.ComputeImpact(velocity.Length(), downwardSpeed, isMissile, massOrDamage, explosionRadius);
            var along = velocity - hitUp * Vector3D.Dot(velocity, hitUp);
            double alongLength = along.Length();
            if (alongLength > 1e-6) along /= alongLength;
            else along = Vector3D.Zero;
            if (list.Count < GpuWake.MaxStamps)
                list.Add(Stamp(lake, surfaceHitPos, along, impact.CraterRadius, impact.CraterRadius, 0, -impact.CraterDepth, impact.WhitecapRate, impact.WakeCover, 0.9));
            GpuWakeSplash.Entry(surfaceHitPos, hitUp, impact.SplashSpeed, impact.SplashRadius);
            emitted++;
            LastShots++;
            TotalShots++;
            return true;
        }

        static bool TryEmitExplosionPlume(List<WakeStamp> list, WaterLake lake, double level, Vector3D blastPos,
            double explosionRadius, ref int emitted)
        {
            Vector3D surfacePos, hitUp;
            ShotImpact impact;
            if (!WaterShotEntry.TryComputeExplosionImpact(blastPos, explosionRadius, lake.Centre, level, out surfacePos, out hitUp, out impact)) return false;
            var s = HydroLink.At(surfacePos);
            if (!s.Hit || s.Frozen || (s.Owner != null && !ReferenceEquals(s.Owner, lake))) return false;
            Vector3D waveSurfacePos = lake.Centre + hitUp * SafeSurfaceRadius(s, level);
            if (GridWaterMask.ExcludesCharacter(waveSurfacePos, hitUp, 0.05)) return false;
            if (list.Count < GpuWake.MaxStamps)
                list.Add(Stamp(lake, waveSurfacePos, Vector3D.Zero, impact.CraterRadius, impact.CraterRadius, 0, -impact.CraterDepth, impact.WhitecapRate, impact.WakeCover, 0.95));
            GpuWakeSplash.Entry(waveSurfacePos, hitUp, impact.SplashSpeed, impact.SplashRadius);
            emitted++;
            LastShots++;
            TotalShots++;
            return true;
        }

        static WakeStamp Stamp(WaterLake lake, Vector3D at, Vector3D along, double halfL, double halfW, double depth, double impulse, double whitecap, double wake, double soft, double washDecay = 0)
        {
            var p = lake.Plane(at);
            var g = lake.Sheet.Grid;
            var ax = new Vector2D(Vector3D.Dot(along, g.E1), Vector3D.Dot(along, g.E2));
            if (ax.LengthSquared() < 1e-8) ax = new Vector2D(1, 0); else ax.Normalize();
            return new WakeStamp
            {
                A = new Vector4((float)p.X, (float)p.Y, (float)halfL, (float)halfW),
                B = new Vector4((float)ax.X, (float)ax.Y, (float)depth, (float)impulse),
                C = new Vector4((float)whitecap, (float)wake, (float)soft, (float)washDecay),
            };
        }

        // ---------------------------------------------------------------- a character
        static void Character(List<WakeStamp> list, WaterLake lake, IMyCharacter ch)
        {
            var feet = ch.WorldMatrix.Translation;
            var s = HydroLink.At(feet + ch.WorldMatrix.Up * 0.9);
            if (s.Frozen) return;                                         // 2026-10-28: under ice nothing pushes a wake
            if (!s.Hit || (s.Owner != null && !ReferenceEquals(s.Owner, lake))) return;
            double draft = Math.Max(0, Math.Min(1.8, s.DepthOf(feet)));
            long id = ch.EntityId;
            if (GridWaterMask.ExcludesCharacter(feet, s.Up, s.DepthOf(feet)))
            {
                _wasIn.Remove(id);
                return;
            }
            double was; _wasIn.TryGetValue(id, out was); _wasIn[id] = draft;
            if (draft <= 0 && was <= 0) return;
            var v = ch.Physics != null ? (Vector3D)ch.Physics.LinearVelocity : Vector3D.Zero;
            var up = s.Up;
            double vUp = Vector3D.Dot(v, up);
            var vH = v - up * vUp; double speed = vH.Length();
            // what it displaces (pi r^2 x draft, r 0.17 m) over its waterline (0.6 x 0.44 m), at most 0.4 m: a body under the
            // surface does not hold it down
            double depth = draft >= 1.75 ? 0 : Math.Min(0.4, Math.PI * 0.17 * 0.17 * draft / (0.6 * 0.44));
            // coming in: the cavity, down by the stagnation height of its fall (capped by its size)
            double impulse = 0;
            if (was <= 0 && draft > 0 && vUp < -2) { impulse = -Math.Min(vUp * vUp / (2 * G), 0.8); GpuWakeSplash.Entry(feet + up * draft, up, -vUp, 0.25); }
            double foam = speed > 1 && draft > 0 && draft < 1.75 ? Math.Min(2.0, 0.5 * (speed - 1)) : 0;
            var along = speed > 0.1 ? vH / speed : (Vector3D)ch.WorldMatrix.Forward;
            list.Add(Stamp(lake, feet, along, 0.3, 0.22, depth, impulse, foam, foam * 0.1, 0.8));
            // 2026-11-11 its spray and froth: the GPU's diffuse particles (GpuDiffuseFx, D_BSpawn) at the front of its waterline (half 0.3 m
            // ahead, 0.22 m across: the torso's, as above); Water's own water has no current here (the waves move it, not a flow)
            if (draft > 0 && draft < 1.75 && GpuDiffuseFx.Take) GpuDiffuseFx.Body(id, feet + up * draft + along * 0.3, s.Centre, GpuDiffuseFx.PlaneDepth, Vector3D.Zero, vH, 0.22);
            LastBodies++;
        }

        // ---------------------------------------------------------------- a grid
        struct Waterline
        {
            public double MinFore, MaxFore, MinSide, MaxSide;
            public Vector3D Forward, Side;

            public Waterline(Vector3D forward, Vector3D up)
            {
                Forward = forward;
                Side = Vector3D.Normalize(Vector3D.Cross(up, forward));
                MinFore = MinSide = double.PositiveInfinity;
                MaxFore = MaxSide = double.NegativeInfinity;
            }

            public void Add(Vector3D offset, Vector3D half, MatrixD world)
            {
                double fore = Vector3D.Dot(offset, Forward), side = Vector3D.Dot(offset, Side);
                double df = Extent(half, world, Forward), ds = Extent(half, world, Side);
                MinFore = Math.Min(MinFore, fore - df);
                MaxFore = Math.Max(MaxFore, fore + df);
                MinSide = Math.Min(MinSide, side - ds);
                MaxSide = Math.Max(MaxSide, side + ds);
            }

            public double Length { get { return MaxFore - MinFore; } }
            public double HalfBeam { get { return (MaxSide - MinSide) * 0.5; } }
            public Vector3D At(Vector3D origin, double fore)
            {
                return origin + Forward * fore + Side * ((MinSide + MaxSide) * 0.5);
            }
        }

        internal struct WakeSection
        {
            internal double Port, Starboard;
            internal bool Used;
            internal double Beam => Starboard - Port;

            internal void Add(double side, double half)
            {
                Port = Used ? Math.Min(Port, side - half) : side - half;
                Starboard = Used ? Math.Max(Starboard, side + half) : side + half;
                Used = true;
            }
        }

        internal struct SurfaceWakeProfile
        {
            internal double Bow, Stern, Draft, Beam, BowRun, SternRun, BowSide, SternSide;
            internal double BowBeam, SternBeam;
        }

        // Section the wetted envelope before grouping cells for buoyancy. A
        // fitted section uses the actual grid pitch and the gravity plane.
        internal static SurfaceWakeProfile MeasureWake(GridCache c, MatrixD world, Vector3D origin,
            Vector3D travel, Vector3D up, double stillDepth, double halfLength)
        {
            var side = Vector3D.Cross(up, travel);
            var frame = MatrixD.Transpose(world);
            var localUp = Vector3D.TransformNormal(up, frame);
            var localTravel = Vector3D.TransformNormal(travel, frame);
            var localSide = Vector3D.TransformNormal(side, frame);
            var offset = world.Translation - origin;
            double originFore = Vector3D.Dot(offset, travel);
            double originSide = Vector3D.Dot(offset, side);
            double originUp = Vector3D.Dot(offset, up);
            var rows = c.Sections;
            Array.Clear(rows, 0, rows.Length);
            bool fine = c.WakeCells.Length != 0;
            double pitch = fine ? c.CellSize : c.Cube;
            double spacing = Math.Max(pitch, 2 * halfLength / rows.Length);
            var halfCell = new Vector3D(c.CellSize * 0.5);
            int count = fine ? c.WakeCells.Length : c.Centre.Count;
            double bow = double.NegativeInfinity, stern = double.PositiveInfinity, draft = 0;
            double port = double.PositiveInfinity, starboard = double.NegativeInfinity;
            int first = rows.Length, last = -1;
            for (int i = 0; i < count; i++)
            {
                var p = fine ? c.WakeCells[i] : c.Centre[i];
                var half = fine ? halfCell : c.HalfSpan[i];
                double depth = stillDepth - (originUp + Vector3D.Dot(p, localUp));
                double radius = ProjectHalf(half, localUp);
                draft = Math.Max(draft, depth + radius);
                if (depth <= -radius || depth > radius) continue;
                double x = originFore + Vector3D.Dot(p, localTravel);
                double y = originSide + Vector3D.Dot(p, localSide);
                double ex = ProjectHalf(half, localTravel);
                double ey = ProjectHalf(half, localSide);
                bow = Math.Max(bow, x + ex);
                stern = Math.Min(stern, x - ex);
                port = Math.Min(port, y - ey);
                starboard = Math.Max(starboard, y + ey);
                int row = Math.Max(0, Math.Min(rows.Length - 1, (int)((x + halfLength) / spacing)));
                rows[row].Add(y, ey);
                first = Math.Min(first, row);
                last = Math.Max(last, row);
            }
            if (last < first) return default;
            double beam = starboard - port;
            double sectionBeam = 0;
            for (int i = first; i <= last; i++) sectionBeam = Math.Max(sectionBeam, rows[i].Beam);
            int fore = last, aft = first;
            while (fore > first && rows[fore].Beam < 0.5 * sectionBeam) fore--;
            while (aft < last && rows[aft].Beam < 0.5 * sectionBeam) aft++;
            var bowSection = rows[fore].Used ? rows[fore] : rows[last];
            var sternSection = rows[aft].Used ? rows[aft] : rows[first];
            return new SurfaceWakeProfile
            {
                Bow = bow, Stern = stern, Draft = draft, Beam = beam,
                BowRun = (last - fore + 1) * spacing, SternRun = (aft - first + 1) * spacing,
                BowBeam = bowSection.Beam, SternBeam = sternSection.Beam,
                BowSide = (bowSection.Port + bowSection.Starboard) * 0.5,
                SternSide = (sternSection.Port + sternSection.Starboard) * 0.5
            };
        }

        static double ProjectHalf(Vector3D half, Vector3D direction)
        {
            return half.X * Math.Abs(direction.X) + half.Y * Math.Abs(direction.Y) + half.Z * Math.Abs(direction.Z);
        }

        internal static double EmitSurfaceWake(List<WakeStamp> list, WaterLake lake, Vector3D origin,
            Vector3D travel, Vector3D up, SurfaceWakeProfile profile, double speed, double waterDepth, double gravity)
        {
            if (speed <= 0.25 || profile.Beam <= 0 || gravity <= 0 || list.Count + 1 >= GpuWake.MaxStamps) return 0;
            var side = Vector3D.Cross(up, travel);
            // The moving free-surface load is the equivalent pressure in the
            // linear gravity-wave model. Negative at the bow raises the level.
            double bowHalf = Math.Max(1.5 * GpuWake.Dx[0], 0.5 * Math.Max(profile.BowRun, profile.BowBeam));
            double sternHalf = Math.Max(1.5 * GpuWake.Dx[0], 0.5 * Math.Max(profile.SternRun, profile.SternBeam));
            double regime = speed * speed / (2 * gravity);
            double draft = waterDepth > 0 ? Math.Min(profile.Draft, waterDepth) : profile.Draft;
            double limit = Math.Min(bowHalf, draft);
            if (limit <= 0) return 0;
            double drift = Math.Min(1, speed - 0.25);
            double head = regime / (1 + regime / limit) * drift * drift * (3 - 2 * drift);
            double coupling = WaveCoupling(speed, draft, waterDepth, gravity);
            double sternHalfBeam = profile.SternBeam * 0.5;
            double sternSlope = sternHalfBeam * sternHalfBeam /
                (profile.SternRun * profile.SternRun + sternHalfBeam * sternHalfBeam);
            double feather = Math.Min(0.65, Math.Max(0.20, profile.Beam * 0.075));
            var bow = origin + travel * (profile.Bow + feather) + side * profile.BowSide;
            var stern = origin + travel * (profile.Stern - feather) + side * profile.SternSide;
            list.Add(Stamp(lake, bow, travel, bowHalf, profile.BowBeam * 0.5,
                -head * coupling, head * (1 - coupling), 0, 0, 0.8, WakeStamp.AttachedBow));
            list.Add(Stamp(lake, stern, travel, sternHalf, sternHalfBeam, head * sternSlope * coupling, 0, 0, 0, 0.8));
            return head;
        }

        static double WaveCoupling(double speed, double draft, double depth, double gravity)
        {
            // Vertical structure of the outgoing gravity wave averaged over the
            // draft. In deep water this is the average of exp(-k*z).
            double k = gravity / (speed * speed);
            if (depth > 0 && k * depth < 12)
            {
                if (k * depth <= 1) return 1; // no stationary transverse mode
                double lo = 0, hi = k;
                for (int i = 0; i < 14; i++)
                {
                    double mid = (lo + hi) * .5;
                    if (k * Math.Tanh(mid * depth) > mid) lo = mid;
                    else hi = mid;
                }
                k = (lo + hi) * .5;
            }
            double kd = k * draft;
            if (kd < 1e-4) return 1;
            double deep = (1 - Math.Exp(-kd)) / kd;
            return depth > 0 ? deep * (1 + Math.Exp(-k * (2 * depth - draft))) /
                (1 + Math.Exp(-2 * k * depth)) : deep;
        }

        static double Extent(Vector3D half, MatrixD world, Vector3D direction)
        {
            return Math.Abs(Vector3D.Dot(world.Right, direction)) * half.X +
                   Math.Abs(Vector3D.Dot(world.Up, direction)) * half.Y +
                   Math.Abs(Vector3D.Dot(world.Backward, direction)) * half.Z;
        }

        static Vector3D HullAxis(IMyCubeGrid grid, MatrixD m, Vector3D up)
        {
            var size = grid.Max - grid.Min + Vector3I.One;
            var x = m.Right - up * Vector3D.Dot(m.Right, up);
            var y = m.Up - up * Vector3D.Dot(m.Up, up);
            var z = m.Backward - up * Vector3D.Dot(m.Backward, up);
            double lx = x.LengthSquared() * size.X * size.X;
            double ly = y.LengthSquared() * size.Y * size.Y;
            double lz = z.LengthSquared() * size.Z * size.Z;
            return Vector3D.Normalize(lx >= ly && lx >= lz ? x : ly >= lz ? y : z);
        }

        // Use dynamic pressure head and ship length to keep a slow displacement
        // hull's steady wave small. This is the forcing height, not draft.
        /// <summary>1 on the surface, fading to 0 once the hull's top is 'band' metres under. A deep hull leaves no surface wake.</summary>
        internal static double NearSurfaceWake(double crown, double band)
        {
            if (crown <= 0) return 1;
            if (band < 1) band = 1;
            if (crown >= band) return 0;
            double u = 1 - crown / band;
            return u * u;
        }

        internal static double HullWaveHead(double speed, double length, double draft, double gravity)
        {
            if (speed <= 0.25 || draft <= 0 || gravity <= 0) return 0;
            double froude = speed / Math.Sqrt(gravity * Math.Max(0.5, length));
            double drift = Math.Min(1, (speed - 0.25) / 0.65);
            double coefficient = 0.23 + 0.27 * Math.Max(0, Math.Min(1, (froude - 0.12) / 0.25));
            double head = coefficient * speed * speed / (2 * gravity) * drift * drift * (3 - 2 * drift);
            return Math.Min(0.65, Math.Min(draft * 0.65, head));
        }

        internal static double HullEntryImpulse(bool knownWaterline, double was, double wet, double down,
            double fill, int buckets, double gravity)
        {
            if (!knownWaterline || was > 0 || wet <= 0 || down < 3 || gravity <= 0) return 0;
            return -Math.Min(0.12, (down - 3) * (down - 3) / (2 * gravity)) * fill /
                Math.Sqrt(Math.Max(1, buckets));
        }

        static void Grid(List<WakeStamp> list, List<WakeHull> hulls, WaterLake lake, double level, IMyCubeGrid grid, double now)
        {
            var c = Cache(grid, now);
            var m = grid.WorldMatrix;
            var box = grid.WorldAABB;
            var s0 = HydroLink.At(box.Center);
            if (s0.Frozen) { c.WaterlineKnown = false; return; }
            if (!s0.Hit || s0.Up.LengthSquared() < 0.5 || (s0.Owner != null && !ReferenceEquals(s0.Owner, lake)))
            {
                c.WaterlineKnown = false;
                Jets(list, lake, level, grid, c, double.NaN, null);
                return;
            }
            var up = s0.Up;
            double cube = c.Cube;
            WakeHull? obstacle = null;
            if (s0.Depth + box.HalfExtents.Length() > -cube)
            {
                var velocity = (Vector3D)grid.Physics.LinearVelocity;
                var horizontal = velocity - up * Vector3D.Dot(velocity, up);
                double speed = horizontal.Length();
                var axis = HullAxis(grid, m, up);
                var travel = speed > 0.25 ? horizontal / speed : axis;
                var footprint = new Waterline(axis, up);
                var alongTrack = new Waterline(travel, up);
                var upper = new Waterline(travel, up);
                int count = c.Centre.Count, cuts = 0, upperN = 0;
                double draftSum = 0, upperDraft = 0, crownMin = double.PositiveInfinity;
                for (int i = 0; i < count; i++)
                {
                    var at = Vector3D.Transform(c.Centre[i], m);
                    var half = c.HalfSpan[i];
                    var offset = at - box.Center;
                    double surfaceDepth = s0.DepthOf(at);
                    // Use the still contour for dry clipping and submerged-hull classification.
                    double depth = surfaceDepth - s0.Wave;
                    double r = Math.Max(0.025, Extent(half, m, up));
                    double wet = Math.Max(0, Math.Min(2 * r, depth + r));
                    double was = c.Wet[i];
                    c.Wet[i] = wet;
                    if (wet <= 0) continue;
                    double crown = depth - r;
                    if (crown < crownMin) crownMin = crown;
                    if (wet < 2 * r)
                    {
                        footprint.Add(offset, half, m);
                        alongTrack.Add(offset, half, m);
                        draftSum += Math.Min(wet, c.Column[i]);
                        cuts++;
                    }
                    else if (crown < 12)
                    {
                        upper.Add(offset, half, m);
                        upperDraft += Math.Min(wet, c.Column[i]);
                        upperN++;
                    }
                    if (list.Count >= GpuWake.MaxStamps || !c.WaterlineKnown || was > 0) continue;
                    double down = -Vector3D.Dot(grid.Physics.GetVelocityAtPoint(at), up);
                    double impulse = HullEntryImpulse(c.WaterlineKnown, was, wet, down, c.Fill[i], count, G);
                    if (impulse != 0) list.Add(Stamp(lake, at, travel, cube * 0.5, cube * 0.5, 0, impulse, 0, 0, 0.7));
                }
                c.WaterlineKnown = true;
                var centre = box.Center;
                double head = 0;
                double bedDepth = 0;
                if (speed > 0.25)
                {
                    double halfLength = ProjectHalf(box.HalfExtents, travel);
                    var profile = MeasureWake(c, m, centre, travel, up, s0.Depth - s0.Wave, halfLength);
                    bedDepth = GpuWakeDepth.At(lake, lake.Plane(centre));
                    head = EmitSurfaceWake(list, lake, centre, travel, up, profile, speed, bedDepth, G);
                }
                if (cuts > 0)
                {
                    var face = footprint.At(box.Center, (footprint.MinFore + footprint.MaxFore) * 0.5);
                    var shape = WakeHull.At(lake, face, axis, footprint.Length * 0.5, footprint.HalfBeam);
                    obstacle = shape;
                    if (hulls.Count < GpuWake.MaxHulls) hulls.Add(shape);
                    if (speed > 0.25 && (head > 0 || speed > 1))
                        EmitWash(list, lake, box.Center, alongTrack, draftSum / cuts, speed, 1, head);
                    if (speed > 2.5 && GpuDiffuseFx.Take)
                    {
                        var bow = alongTrack.At(centre, alongTrack.MaxFore);
                        var bowWaterlinePos = s0.Centre + Vector3D.Normalize(bow - s0.Centre) * SafeSurfaceRadius(s0, level);
                        GpuDiffuseFx.Body(grid.EntityId, bowWaterlinePos, s0.Centre, Math.Max(1.0, bedDepth),
                            Vector3D.Zero, horizontal, Math.Max(0.4, footprint.HalfBeam * 0.65));
                    }
                    LastBodies++;
                }
                else if (upperN > 0 && speed > 0.25)
                {
                    double strength = NearSurfaceWake(crownMin, 12);
                    if (strength > 0.02)
                    {
                        var face = upper.At(box.Center, (upper.MinFore + upper.MaxFore) * 0.5);
                        var shape = WakeHull.At(lake, face, axis, upper.Length * 0.5, upper.HalfBeam);
                        obstacle = shape;
                        if (hulls.Count < GpuWake.MaxHulls) hulls.Add(shape);
                        double draft = Math.Max(0.4, upperDraft / upperN);
                        if (head > 0)
                            EmitWash(list, lake, box.Center, upper, draft, speed, strength, head);
                        else
                            EmitSubmergedWake(list, lake, box.Center, upper, cube, draft, speed, strength);
                        LastBodies++;
                    }
                }
            }
            else c.WaterlineKnown = false;
            Jets(list, lake, level, grid, c, s0.SurfaceRadius, obstacle);
            Air(list, lake, grid, s0, box);
        }

        static double BowHalfWidth(double halfBeam, double cube)
        {
            return Math.Max(cube * 0.5, halfBeam * 0.75);
        }

        static void EmitSubmergedWake(List<WakeStamp> list, WaterLake lake, Vector3D origin, Waterline line,
            double cube, double draft, double speed, double strength)
        {
            double head = HullWaveHead(speed, line.Length, draft, G) * strength;
            if (head <= 0 || list.Count + 1 >= GpuWake.MaxStamps) return;
            double halfAcross = Math.Max(0.28, line.HalfBeam * 0.60);
            double halfAlong = Math.Max(0.4, Math.Min(Math.Min(2.5, cube), line.Length * 0.14));
            var bow = line.At(origin, line.MaxFore + 0.45 * halfAlong);
            var stern = line.At(origin, line.MinFore - 0.50 * halfAlong);
            list.Add(Stamp(lake, bow, line.Forward, halfAlong, halfAcross, head, 0, 0, 0, 0.75));
            // A broad stern source drives the crests across the track. The
            // two quarter loads model the flow leaving the shoulders and
            // drive the shorter, diverging crests. The wash stays independent.
            list.Add(Stamp(lake, stern, line.Forward, halfAlong, halfAcross, head * 0.31, 0, 0, 0, 0.80));
            double waveScale = speed * speed / G;
            double quarterLength = Math.Max(.35, Math.Min(halfAlong, .75 * waveScale));
            double quarterWidth = Math.Max(.25, Math.Min(halfAcross * .65, .65 * waveScale));
            var quarters = line.Side * (line.HalfBeam * .79);
            var exit = line.At(origin, line.MinFore - quarterLength * .65);
            if (list.Count + 2 <= GpuWake.MaxStamps)
            {
                list.Add(Stamp(lake, exit + quarters, line.Forward, quarterLength, quarterWidth, head * .52, 0, 0, 0, 1));
                list.Add(Stamp(lake, exit - quarters, line.Forward, quarterLength, quarterWidth, head * .52, 0, 0, 0, 1));
            }

            EmitWash(list, lake, origin, line, draft, speed, strength, head);
        }

        static void EmitWash(List<WakeStamp> list, WaterLake lake, Vector3D origin, Waterline line,
            double draft, double speed, double strength, double head)
        {
            double cover = Math.Min(0.36, Math.Max(0, speed - 1.0) * 0.11) * strength;
            LastShips++;
            if (speed >= LastShipSpeed)
            {
                LastShipSpeed = speed;
                LastShipHead = head;
                LastShipWash = cover;
            }
            if (speed < _wakeLogged + 1) { if (cover <= 0) return; }
            else
            {
                _wakeLogged = speed;
                Log.Line("ship wake source: " + speed.ToString("0.00") + " m/s, bow pressure head "
                    + head.ToString("0.000") + " m, stern wash target " + cover.ToString("0.00"));
            }
            if (cover <= 0) return;
            // Put fresh wash just off the stern. The moving source leaves
            // the rest of the trail behind as the deposited foam ages.
            double washDecay = GpuWake.WashDecay(line.HalfBeam, draft, speed);
            double reach = Math.Max(0.5, 0.16 * line.Length + 0.25 * speed);
            for (int i = 0; i < 3 && list.Count < GpuWake.MaxStamps; i++)
            {
                double f = (i + 0.5) / 3.0;
                var at = line.At(origin, line.MinFore - f * reach - 0.3);
                list.Add(Stamp(lake, at, line.Forward, reach * 0.24,
                    Math.Max(0.28, line.HalfBeam * (0.45 + 0.18 * f)), 0, 0, 0, cover * (1 - 0.5 * f), 0.85, washDecay));
            }
            if (list.Count + 2 <= GpuWake.MaxStamps)
            {
                var stern = line.At(origin, line.MinFore - reach * 0.33 - 0.3);
                var shoulder = line.Side * (line.HalfBeam * 0.74);
                double width = Math.Max(0.25, line.HalfBeam * 0.19);
                list.Add(Stamp(lake, stern + shoulder, line.Forward, reach * 0.32, width, 0, 0, 0, cover * 0.58, 0.85, washDecay));
                list.Add(Stamp(lake, stern - shoulder, line.Forward, reach * 0.32, width, 0, 0, 0, cover * 0.58, 0.85, washDecay));
            }
        }

        internal static GridCache Cache(IMyCubeGrid grid, double now)
        {
            GridCache c;
            if (!_grids.TryGetValue(grid.EntityId, out c)) { c = new GridCache(); _grids[grid.EntityId] = c; }
            c.Seen = now;
            // 2026-10-25 the grid's own count (no walk of every block each frame to learn whether it changed)
            var mg = grid as Sandbox.Game.Entities.MyCubeGrid;
            if (mg != null && mg.BlocksCount == c.Blocks) return c;
            if (c.Blocks >= 0 && _clock.Elapsed.TotalSeconds - c.Built < 1) return c;          // welding or grinding: gather again at most once a second
            _blocks.Clear(); grid.GetBlocks(_blocks);
            if (_blocks.Count == c.Blocks) return c;
            c.Built = _clock.Elapsed.TotalSeconds;
            c.Blocks = _blocks.Count; c.Thrusters.Clear(); c.Nozzle.Clear(); c.IsHydrogen.Clear();
            double gs = grid.GridSize;
            _cells.Clear();
            foreach (var sb in _blocks)
            {
                // 2026-10-25 every CELL a block fills, not only its first: a 3x3x3 tank is 27 cells of hull, and was counted as one
                for (int x = sb.Min.X; x <= sb.Max.X; x++) for (int y = sb.Min.Y; y <= sb.Max.Y; y++) for (int z = sb.Min.Z; z <= sb.Max.Z; z++) _cells.Add(new Vector3I(x, y, z));
                var th = sb.FatBlock as IngameThrust;
                if (th != null)
                {
                    c.Thrusters.Add(th);
                    var bs = sb.Max - sb.Min + Vector3I.One;
                    c.Nozzle.Add((float)(Math.Max(1, Math.Min(bs.X, bs.Y)) * gs));
                    var mt = sb.FatBlock as Sandbox.Game.Entities.MyThrust;
                    bool isH2 = mt != null && mt.BlockDefinition != null && mt.BlockDefinition.ThrusterType.String == "Hydrogen";
                    c.IsHydrogen.Add(isH2);
                }
            }
            Bucket(c, _cells, grid.Min, grid.Max, gs);
            return c;
        }
        static readonly List<Vector3I> _cells = new List<Vector3I>();
        static readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();

        /// <summary>Game-free (test/InteractionCheck): a grid's filled cells (grid coordinates, 'min'..'max' its bounds, 'gs' its block size, m)
        /// gathered into cubes of B x B x B cells, B so that the grid's box holds at most 4 MaxBuckets of them; the fullest MaxBuckets kept.
        /// Cells and KeptCells say how much of the hull the kept cubes hold (buoyancy scales by their ratio: no volume lost).</summary>
        internal static void Bucket(GridCache c, List<Vector3I> cells, Vector3I min, Vector3I max, double gs)
        {
            c.CellSize = gs;
            // Large stations and fleets keep the existing bounded geometry cost.
            c.WakeCells = cells.Count <= 16384 ? new Vector3D[cells.Count] : Array.Empty<Vector3D>();
            for (int i = 0; i < c.WakeCells.Length; i++) c.WakeCells[i] = (Vector3D)cells[i] * gs;
            c.Centre.Clear(); c.HalfSpan.Clear(); c.Fill.Clear(); c.Column.Clear();
            var size = max - min + Vector3I.One;
            int B = 1;
            while ((long)((size.X + B - 1) / B) * ((size.Y + B - 1) / B) * ((size.Z + B - 1) / B) > MaxBuckets * 4 && B < 64) B *= 2;
            var cubes = new Dictionary<Vector3I, Vector3D>(); var count = new Dictionary<Vector3I, int>();
            var lower = new Dictionary<Vector3I, Vector3I>();
            var upper = new Dictionary<Vector3I, Vector3I>();
            // 2026-10-25 B grows until every filled cube is kept: a solid hull of equal cubes past MaxBuckets lost an ARBITRARY
            // share of them (the sort has no order among equals), and its lift went lopsided
            for (; ; B *= 2)
            {
                cubes.Clear(); count.Clear(); lower.Clear(); upper.Clear();
                foreach (var p in cells)
                {
                    var k = new Vector3I((p.X - min.X) / B, (p.Y - min.Y) / B, (p.Z - min.Z) / B);
                    Vector3D acc; cubes.TryGetValue(k, out acc); cubes[k] = acc + (Vector3D)p * gs;
                    int n; count.TryGetValue(k, out n); count[k] = n + 1;
                    lower[k] = n == 0 ? p : Vector3I.Min(lower[k], p);
                    upper[k] = n == 0 ? p : Vector3I.Max(upper[k], p);
                }
                if (cubes.Count <= MaxBuckets || B >= 64) break;
            }
            // the cubes, fullest first, at most MaxBuckets
            var keys = new List<Vector3I>(cubes.Keys);
            keys.Sort((a, b) => count[b].CompareTo(count[a]));
            int kept = 0;
            for (int i = 0; i < keys.Count && i < MaxBuckets; i++)
            {
                int n = count[keys[i]]; kept += n;
                var key = keys[i];
                var centre = cubes[key] / n;
                c.Centre.Add(centre);
                // Keep the physical volume and centroid. A thin deck should not displace
                // its volume gradually over the full height of a mostly empty wake bucket.
                var low = (Vector3D)lower[key] * gs;
                var high = (Vector3D)upper[key] * gs;
                c.HalfSpan.Add(Vector3D.Max(centre - low, high - centre) + new Vector3D(gs * 0.5));
                c.Fill.Add((float)n / (B * B * B));
                c.Column.Add((float)Math.Min(B * gs, (double)n / (B * B) * gs));
            }
            c.B = B; c.Cube = B * gs; c.Cells = cells.Count; c.KeptCells = kept;
            c.Wet = new double[c.Centre.Count];
            c.WaterlineKnown = false;
        }

        /// <summary>The foam a hull's cube makes moving through the surface at 'speed' (m/s), per second, into the whitecap channel (it
        /// fades in 3 s: the white water close behind a hull) and the wake's (a minute: the band behind it). CHOSEN so the white water
        /// at the stern covers nearly all of it and the band behind about half (a cover of 1 - exp(-rate x the 3 s a 20 m hull at
        /// 7 m/s takes to pass): 0.87 and 0.5), which the shader breaks into lace by that cover.</summary>
        internal static void HullFoam(double speed, out double whitecap, out double wake)
        {
            whitecap = speed > 1.5 ? Math.Min(1.5, (speed - 1.5) / 8) : 0;
            wake = speed > 1.5 ? Math.Min(0.35, (speed - 1.5) / 24) : 0;
        }

        // ---------------------------------------------------------------- thrusters over the water
        static void Jets(List<WakeStamp> list, WaterLake lake, double level, IMyCubeGrid grid, GridCache c, double surfaceR, WakeHull? hull)
        {
            if (c.Thrusters.Count == 0) return;
            var centre = lake.Centre;
            double R = double.IsNaN(surfaceR) ? level : surfaceR;
            if (double.IsNaN(R) || R <= 0) return;
            var m = grid.WorldMatrix;
            for (int i = 0; i < c.Thrusters.Count && list.Count < GpuWake.MaxStamps; i++)
            {
                var th = c.Thrusters[i];
                if (th == null || th.Closed || !th.IsWorking) continue;
                double T = th.CurrentThrust;
                if (T < 1) continue;
                // 2026-10-25 the jet leaves along the BLOCK'S OWN FORWARD. Read from the game: the thrust component pushes the grid by
                // -ThrustForwardVector (the block's Forward), so the exhaust goes out along it. GridThrustDirection, used before, is that
                // turned into the COCKPIT's frame, and zero when the grid has no controller: wrong way under a turned cockpit, and no
                // jet at all from a grid nobody sits in.
                var ex = (Vector3D)th.WorldMatrix.Forward;
                if (ex.LengthSquared() < 1e-6) continue;
                ex = Vector3D.Normalize(ex);
                var from = th.GetPosition();
                // where it meets the water: the sphere of the surface
                var oc = from - centre; double bq = Vector3D.Dot(oc, ex), cq = oc.LengthSquared() - R * R, disc = bq * bq - cq;
                if (cq <= 0 || disc < 0) continue;                       // under the water, or pointing away
                double z = -bq - Math.Sqrt(disc);
                if (z <= 0) continue;
                double d0 = c.Nozzle[i];
                if (z > 60 * d0 + 50) continue;
                var hit = from + ex * z;
                var up = Vector3D.Normalize(hit - centre);
                double cosTheta = Vector3D.Dot(ex, -up);
                if (cosTheta < 0.1) continue;
                var dh = ex + up * cosTheta;
                double cosBeta = dh.Length();
                var hdir = cosBeta > 1e-3 ? dh / cosBeta : m.Forward;
                bool isH2 = i < c.IsHydrogen.Count && c.IsHydrogen[i];
                var jp = ThrusterJetPhysics.EvaluateStamp(isH2, T, d0, z, cosTheta, cosBeta, hull.HasValue,
                    c.Thrusters.Count, RhoA, RhoW, G);
                var stampPos = cosBeta > 1e-3 ? hit + hdir * jp.DownRangeShift : hit;
                if (hull.HasValue && hull.Value.Open(lake.Plane(stampPos)) < 0.99) continue;
                // Pass explicit thruster washDecay (0.55 /s -> ~1.8 s e-fold) so thruster downwash foam
                // activates radial outwash advection in W_Prep and dissipates cleanly instead of lingering as static discs.
                list.Add(Stamp(lake, stampPos, hdir, jp.HalfLength, jp.HalfWidth, jp.Depth, 0, jp.Whitecap, jp.Wake, 1.0, 0.55));
                if (!hull.HasValue || hull.Value.Open(lake.Plane(hit)) > 0.5)
                    GpuWakeSplash.Jet(hit, up, jp.OutwashSpeed, jp.HalfWidth / 1.5, d0, hdir, cosBeta);
                LastJets++;
            }
        }

        // ---------------------------------------------------------------- a fast grid low over the water pushes the air down
        static void Air(List<WakeStamp> list, WaterLake lake, IMyCubeGrid grid, WaterSample s0, BoundingBoxD box)
        {
            if (list.Count >= GpuWake.MaxStamps) return;
            var v = (Vector3D)grid.Physics.LinearVelocity; var up = s0.Up;
            var vH = v - up * Vector3D.Dot(v, up); double U = vH.Length();
            if (U < 15) return;
            double L = Math.Max(2 * box.HalfExtents.Length(), 1);
            double h = -s0.Depth - box.HalfExtents.Length();             // its lowest point over the surface (roughly)
            if (h < 0 || h > L) return;
            double p = 0.5 * RhoA * U * U * 0.3 * Math.Exp(-2 * h / L);  // GUESS: Cp 0.3
            double depth = Math.Min(1, p / (RhoW * G));
            if (depth < 0.002) return;
            var hx = box.HalfExtents;
            list.Add(Stamp(lake, box.Center + up * s0.Depth, vH / U, Math.Max(hx.X, hx.Z), Math.Min(hx.X, hx.Z), depth, 0, 0, 0, 1.0));
        }
    }
}
