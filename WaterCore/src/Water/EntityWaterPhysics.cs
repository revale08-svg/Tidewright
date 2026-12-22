using System;
using System.Collections.Generic;
using Sandbox.Engine.Physics;
using Sandbox.Game;
using Sandbox.Game.Entities;
using Sandbox.Game.GameSystems;
using Sandbox.Game.World;
using Sandbox.ModAPI;
using VRage.Game.Components;
using VRage.Game.Entity;
using VRage.Game.ModAPI;
using VRage.ModAPI;
using VRageMath;
using HopelessWorlds;

namespace HopelessWater
{
    internal static class EntityWaterPhysics
    {
        const int MaxTracked = 128;
        const double Dt = 1.0 / 60.0;
        static readonly Dictionary<long, Tracked> _tracked = new Dictionary<long, Tracked>();
        static readonly List<long> _keys = new List<long>(MaxTracked);
        static readonly List<long> _prune = new List<long>();
        static bool _respawnHooked;
        internal static int LastFloatedCount;

        struct Tracked
        {
            public bool WasInWater;
        }

        internal static void SessionEnding()
        {
            _tracked.Clear();
            _keys.Clear();
            _prune.Clear();
            LastFloatedCount = 0;
            if (_respawnHooked)
            {
                try { MyVisualScriptLogicProvider.RespawnShipSpawned -= OnRespawnShipSpawned; } catch (Exception) { }
                _respawnHooked = false;
            }
        }

        internal static void Dispose() { SessionEnding(); }

        internal static string Status()
        {
            return "floating entities: " + LastFloatedCount + " wet (" + _tracked.Count + " tracked), respawn hook " + (_respawnHooked ? "on" : "off");
        }

        internal static void TrackNearEntity(MyEntity entity)
        {
            if (entity == null) return;
            if (!(entity is IMyFloatingObject) && !(entity is IMyInventoryBag) && !(entity is MyMeteor)) return;
            if (_tracked.Count >= MaxTracked && !_tracked.ContainsKey(entity.EntityId)) return;
            if (!_tracked.ContainsKey(entity.EntityId)) _tracked[entity.EntityId] = new Tracked();
        }

        internal static void ComputeBagForces(double mass, double radius, double depth, double density, double gravity, bool isInventoryBag,
            out double buoyancyN, out double submergence)
        {
            radius = Math.Max(0.15, radius);
            submergence = depth <= 0 ? 0 : Math.Min(1.0, depth / radius);
            double volume = 4.0 / 3.0 * Math.PI * radius * radius * radius * 0.45 * submergence;
            buoyancyN = density * gravity * volume;
            if (isInventoryBag && mass > 0 && buoyancyN < 1.25 * mass * gravity * submergence)
                buoyancyN = 1.25 * mass * gravity * submergence;
        }

        internal static void Tick(MySession session)
        {
            LastFloatedCount = 0;
            if (session == null || !session.Ready) return;
            InitRespawnHook();
            if (!TidewrightConfig.FloatItemsAndBags || !HopelessWorlds.Net.Authority) return;
            if (_tracked.Count == 0) return;

            _keys.Clear();
            foreach (long k in _tracked.Keys) _keys.Add(k);
            _prune.Clear();
            for (int ki = 0; ki < _keys.Count; ki++)
            {
                long id = _keys[ki];
                Tracked tr;
                if (!_tracked.TryGetValue(id, out tr)) continue;
                IMyEntity entity;
                if (!MyAPIGateway.Entities.TryGetEntityById(id, out entity) || entity == null || !entity.InScene
                    || entity.Closed || entity.MarkedForClose || entity.Physics == null || entity.Physics.IsStatic)
                {
                    _prune.Add(id);
                    continue;
                }

                Vector3D pos = entity.PositionComp.GetPosition();
                double radius = Math.Max(0.15, entity.PositionComp.LocalVolume.Radius);
                WaterSample s = Sample(pos);
                bool dryRoom = s.Hit && DryRoom.Inside(pos);
                bool inWater = s.Hit && s.Depth > 0 && !dryRoom;
                if (!inWater)
                {
                    // Hysteresis: keep bobbing entities tracked across brief wave crests until clear by 1 radius
                    if (!s.Hit || dryRoom || s.Depth < -radius)
                        _prune.Add(id);
                    continue;
                }

                double g = MyGravityProviderSystem.CalculateTotalGravityInPoint(pos).Length();
                if (g < 0.01) g = 9.81;
                Vector3D up = s.Up;
                if (up.LengthSquared() < 1e-12) up = Vector3D.Up;
                else up.Normalize();

                double density = s.Hit ? OceanConfig.TravelDensity(s) : OceanConfig.DefaultTravelDensity;
                double mass = Math.Max(0.01, entity.Physics.Mass);
                bool isBag = entity is IMyInventoryBag;
                ComputeBagForces(mass, radius, s.Depth, density, g, isBag, out double buoyancyN, out double sub);

                if (entity is MyMeteor)
                {
                    try
                    {
                        MyVisualScriptLogicProvider.CreateExplosion(pos, 2f, 0);
                        entity.Close();
                    }
                    catch (Exception) { entity.Close(); }
                    _prune.Add(id);
                    continue;
                }

                var fo = entity as MyFloatingObject;
                if (fo != null && fo.Item.Content != null && fo.Item.Content.SubtypeName == "Ice" && s.Depth > 0.25)
                {
                    fo.Close();
                    _prune.Add(id);
                    continue;
                }

                Vector3 vel = entity.Physics.LinearVelocity;
                double speed = vel.Length();
                Vector3 upV = (Vector3)up;
                double maxBuoy = 4.0 * mass * g;
                if (buoyancyN > maxBuoy) buoyancyN = maxBuoy;
                Vector3 buoy = upV * (float)buoyancyN;
                Vector3 drag = Vector3.Zero;
                if (speed > 0.01)
                {
                    double dragCoef = 0.5 * density * radius * radius;
                    drag = -(Vector3)vel * (float)(dragCoef * speed);
                    Vector3 alongUp = upV * Vector3.Dot(vel, upV);
                    drag -= alongUp * (float)(2.5 * mass * sub);
                    double maxDrag = 0.5 * mass * speed / Dt;
                    double dragMag = drag.Length();
                    if (dragMag > maxDrag && maxDrag > 0)
                        drag *= (float)(maxDrag / dragMag);
                }

                Vector3 total = buoy + drag;

                try
                {
                    entity.Physics.AddForce(MyPhysicsForceType.APPLY_WORLD_FORCE, total, null, null);
                    if (entity.Physics.AngularVelocity.LengthSquared() > 1e-4)
                    {
                        Vector3 ang = entity.Physics.AngularVelocity;
                        ang *= (float)Math.Max(0.85, 1.0 - sub * 0.1);
                        entity.Physics.AngularVelocity = ang;
                    }
                }
                catch (Exception) { }

                LastFloatedCount++;
                if (!tr.WasInWater && inWater && !HopelessWorlds.Net.Dedicated)
                {
                    Vector3D surface = pos + up * s.Depth;
                    Splashes.Entry(surface, up, Math.Min(speed, 6.0), Math.Min(radius, 0.6), g);
                }
                tr.WasInWater = inWater;
                _tracked[id] = tr;
            }

            for (int i = 0; i < _prune.Count; i++) _tracked.Remove(_prune[i]);
        }

        internal static void InitRespawnHook()
        {
            if (_respawnHooked || !HopelessWorlds.Net.Authority) return;
            try
            {
                MyVisualScriptLogicProvider.RespawnShipSpawned += OnRespawnShipSpawned;
                _respawnHooked = true;
            }
            catch (Exception ex) { Log.Line("respawn water placement: hook failed -- " + ex.Message); }
        }

        static void OnRespawnShipSpawned(long shipEntityId, long playerId, string respawnShipPrefabName)
        {
            try
            {
                if (!TidewrightConfig.RespawnPodWaterPlacement) return;
                RespawnPodWaterRule rule = WaterRulesConfig.GetRespawnPodRule(respawnShipPrefabName);
                if (rule.SpawnOnWater == rule.SpawnOnLand) return;
                IMyEntity ent;
                if (!MyAPIGateway.Entities.TryGetEntityById(shipEntityId, out ent) || ent == null) return;
                var grid = ent as IMyCubeGrid;
                if (grid == null || grid.Closed) return;

                Vector3D at = grid.WorldMatrix.Translation;
                var planet = MyGamePruningStructure.GetClosestPlanet(at);
                if (planet == null || !PlanetHasAnyWater(planet)) return;

                // If the pod's initial spawn column already satisfies the rule, do not relocate it.
                Vector3D curGround = planet.GetClosestSurfacePointGlobal(ref at);
                WaterSample curSample = Sample(curGround);
                bool curSubmerged = curSample.Hit && curSample.Depth > 0.5;
                if ((rule.SpawnOnWater && curSubmerged) || (rule.SpawnOnLand && !curSubmerged))
                    return;

                Vector3D planetCenter = planet.PositionComp.GetPosition();
                double radius = planet.AverageRadius;
                uint seed = (uint)(shipEntityId ^ playerId ^ respawnShipPrefabName.GetHashCode());
                for (int i = 0; i < 256; i++)
                {
                    Vector3D normal = RandomUnitVector(seed + (uint)i * 7919u);
                    Vector3D probe = planetCenter + normal * radius;
                    Vector3D surfacePos = planet.GetClosestSurfacePointGlobal(ref probe);
                    WaterSample s = Sample(surfacePos);
                    bool submerged = s.Hit && s.Depth > 0.5;
                    if (rule.SpawnOnWater && submerged)
                    {
                        Vector3D waterSurface = surfacePos + normal * s.Depth;
                        Vector3D target = waterSurface + normal * rule.SpawnAltitude;
                        if (planet.IsUnderGround(target)) continue;
                        TeleportGrid(grid, target, normal);
                        return;
                    }
                    if (rule.SpawnOnLand && !submerged)
                    {
                        Vector3D target = surfacePos + normal * Math.Abs(rule.SpawnAltitude);
                        if (planet.IsUnderGround(target)) continue;
                        TeleportGrid(grid, target, normal);
                        return;
                    }
                }
            }
            catch (Exception ex) { Log.Line("respawn water placement: " + ex.Message); }
        }

        static bool PlanetHasAnyWater(MyPlanet planet)
        {
            if (planet == null) return false;
            if (PlanetWater.HasWater(planet)) return true;
            var lakes = WaterBody.All;
            if (lakes != null)
            {
                var pos = planet.PositionComp.GetPosition();
                for (int i = 0; i < lakes.Length; i++)
                {
                    var lk = lakes[i];
                    if (lk != null && Vector3D.DistanceSquared(lk.Centre, pos) <= 10000.0) return true;
                }
            }
            return false;
        }

        static void TeleportGrid(IMyCubeGrid grid, Vector3D position, Vector3D up)
        {
            if (up.LengthSquared() < 1e-12) up = Vector3D.Up;
            up.Normalize();
            Vector3D forward = Math.Abs(Vector3D.Dot(up, Vector3D.Forward)) < 0.9 ? Vector3D.Forward : Vector3D.Right;
            Vector3D right = Vector3D.Normalize(Vector3D.Cross(up, forward));
            forward = Vector3D.Cross(right, up);
            var matrix = MatrixD.CreateWorld(position, forward, up);
            grid.Teleport(matrix);
            if (grid.Physics != null)
            {
                grid.Physics.LinearVelocity = Vector3.Zero;
                grid.Physics.AngularVelocity = Vector3.Zero;
            }
        }

        static WaterSample Sample(Vector3D p)
        {
            WaterSample s = WaterBody.ForceAt(p);
            if (s.Hit) return s;
            WaterSample w;
            return PlanetWater.At(p, out w) ? w : s;
        }

        static Vector3D RandomUnitVector(uint seed)
        {
            double u = Hash01(seed);
            double v = Hash01(seed + 17u);
            double theta = 2.0 * Math.PI * u;
            double z = 2.0 * v - 1.0;
            double r = Math.Sqrt(Math.Max(0, 1.0 - z * z));
            return new Vector3D(r * Math.Cos(theta), r * Math.Sin(theta), z);
        }

        static double Hash01(uint seed)
        {
            uint x = seed * 1664525u + 1013904223u;
            return (x & 0xFFFFFF) / (double)0x1000000;
        }
    }
}