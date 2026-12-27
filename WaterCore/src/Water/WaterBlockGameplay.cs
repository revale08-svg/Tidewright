using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using HarmonyLib;
using Sandbox.Definitions;
using Sandbox.Game;
using Sandbox.Game.Entities;
using Sandbox.Game.GameSystems;
using Sandbox.Game.World;
using Sandbox.ModAPI;
using VRage;
using VRage.Game;
using VRage.Game.Entity;
using VRage.Game.ModAPI;
using VRage.ModAPI;
using VRage.ObjectBuilders;
using VRageMath;
using HopelessWorlds;

namespace HopelessWater
{
    internal static class WaterBlockGameplay
    {
        const int BlockTickInterval = 10;
        const int CrushTickInterval = 60;
        const int CollectorTickInterval = 100;
        const int FireTickInterval = 30;
        const double ImpactCooldownSeconds = 0.75;
        const double MaxParachuteProbeAltitude = 5000.0;

        internal static int LastDisabledBlocks;
        internal static int LastCollectorsActive;
        internal static int LastCrushedBlocks;
        internal static int LastParachutesDeployed;
        internal static int LastImpactHits;

        internal static float LocalGridCrushRatio;
        internal static float LocalGridPressureKpa;
        internal static double LocalGridDepthMeters;

        static int _tick;
#if !TIDEWRIGHT_HEADLESS
        static bool _explosionHooked;
#endif
        static readonly Dictionary<long, GridCache> _grids = new Dictionary<long, GridCache>();
        static readonly List<IMySlimBlock> _blockScratch = new List<IMySlimBlock>();
        static readonly List<Vector3D> _centres = new List<Vector3D>();
        static readonly List<Vector3D> _rawCentres = new List<Vector3D>();
        static readonly List<MyEntity> _nearEntities = new List<MyEntity>();
        static readonly Dictionary<string, MyObjectBuilder_Ore> _oreBuilders = new Dictionary<string, MyObjectBuilder_Ore>(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, VRage.Game.ModAPI.Ingame.MyItemType> _oreTypes = new Dictionary<string, VRage.Game.ModAPI.Ingame.MyItemType>(StringComparer.OrdinalIgnoreCase);
        static readonly List<ImpactBlock> _impactScratch = new List<ImpactBlock>();
        static readonly HashSet<Vector3I> _impactSeen = new HashSet<Vector3I>();
        static readonly HashSet<Vector3I> _airScratch = new HashSet<Vector3I>();
        static readonly List<IMyOxygenRoom> _roomScratch = new List<IMyOxygenRoom>();
        static readonly Dictionary<long, bool> _savedScratch = new Dictionary<long, bool>();
        static readonly Dictionary<long, double> _lastImpactTime = new Dictionary<long, double>();
        static readonly List<long> _pruneGrids = new List<long>();
        static readonly HashSet<long> _processedGrids = new HashSet<long>();

        // v0.2.28 (#531 Finding #3): save-safe block suppression -- Harmony patch on MySession.GetSector
        const string GetSectorHarmonyId = "tidewright.getsector";
        const string SubmergedStoreName = "Tidewright.SubmergedBlocks.txt";
        static Harmony _getSectorHarmony;
        static bool _submergedLoaded;
        static readonly Dictionary<long, bool> _persistedSuppressed = new Dictionary<long, bool>();
        [ThreadStatic] static List<KeyValuePair<IMyFunctionalBlock, bool>> _restoreScratch;

        struct WatchedBlock
        {
            public IMySlimBlock Slim;
            public IMyFunctionalBlock Functional;
            public BlockWaterRule Rule;
            public bool? SavedEnabled;
            public bool WasUnderwater;
        }

        struct CrushCandidate
        {
            public IMySlimBlock Slim;
            public float MaxPressureKpa;
            public bool IsPressurized;
        }

        internal interface ICrushCellProbe
        {
            bool CubeExists(Vector3I cell);
            bool IsAir(Vector3I cell);
        }

        struct LiveGridCrushProbe : ICrushCellProbe
        {
            public IMyCubeGrid Grid;
            public HullDisplacement Hull;
            public bool CubeExists(Vector3I cell) { return Grid.CubeExists(cell); }
            public bool IsAir(Vector3I cell) { return _airScratch.Contains(cell) || (Hull != null && Hull.HasAirCell(cell)); }
        }

        sealed class GridCache
        {
            public int BlocksCount = -1;
            public readonly List<WatchedBlock> WatchedBlocks = new List<WatchedBlock>();
            public readonly List<IMyCollector> Collectors = new List<IMyCollector>();
            public readonly List<IMyCubeBlock> Parachutes = new List<IMyCubeBlock>();
            public readonly List<CrushCandidate> ExteriorBlocks = new List<CrushCandidate>();
            public readonly List<IMyCubeBlock> FunctionalBlocks = new List<IMyCubeBlock>();
            public float CachedMinActiveCrushKpa = float.MaxValue;
            public int AirEvalTick = -1;
        }

        struct ImpactBlock
        {
            public IMySlimBlock Slim;
            public double Depth;
        }

        static bool IsServer
        {
            get
            {
                var mp = MyAPIGateway.Multiplayer;
                return mp == null || !mp.MultiplayerActive || mp.IsServer;
            }
        }

        internal static void Tick(MySession session)
        {
            if (session == null || !session.Ready) return;
            if (!_submergedLoaded) { LoadSubmergedBlocks(); InstallGetSectorPatch(); }
            WaterRulesConfig.AdoptWorkshopConfigs();
            _tick++;

#if !TIDEWRIGHT_HEADLESS
            if (!HopelessWorlds.Net.Dedicated) EnsureExplosionHook();
            if (!HopelessWorlds.Net.Dedicated && _tick % FireTickInterval == 0 && TidewrightConfig.UnderwaterFireSuppression)
                TickFireSuppression();
#endif

            bool blockTick = _tick % BlockTickInterval == 0;
            bool crushTick = _tick % CrushTickInterval == 0;
            bool collectorTick = _tick % CollectorTickInterval == 0;
            if (!blockTick && !crushTick && !collectorTick) return;

            if (blockTick)
            {
                LastDisabledBlocks = 0;
                LastParachutesDeployed = 0;
            }
            if (collectorTick) LastCollectorsActive = 0;
            if (crushTick) LastCrushedBlocks = 0;

            bool server = IsServer;
            _centres.Clear();
            if (HopelessWorlds.Net.Dedicated)
            {
                _rawCentres.Clear();
                HopelessWorlds.Net.Positions(_rawCentres);
                for (int pi = 0; pi < _rawCentres.Count; pi++)
                {
                    Vector3D p = _rawCentres[pi];
                    bool near = false;
                    for (int ci = 0; ci < _centres.Count; ci++)
                        if (Vector3D.DistanceSquared(_centres[ci], p) < 4000.0 * 4000.0) { near = true; break; }
                    if (!near) _centres.Add(p);
                }
            }
            else
            {
                var api = MyAPIGateway.Session;
                if (api != null && api.Camera != null) _centres.Add(api.Camera.WorldMatrix.Translation);
                else if (api != null && api.Player != null && api.Player.Character != null) _centres.Add(api.Player.Character.GetPosition());
            }

            _processedGrids.Clear();
            for (int ci = 0; ci < _centres.Count; ci++)
            {
                var sphere = new BoundingSphereD(_centres[ci], 16000);
                _nearEntities.Clear();
                try
                {
                    MyGamePruningStructure.GetAllTopMostEntitiesInSphere(ref sphere, _nearEntities, MyEntityQueryType.Both);
                    for (int i = 0; i < _nearEntities.Count; i++)
                    {
                        var ent = _nearEntities[i];
                        var grid = ent as IMyCubeGrid;
                        if (grid == null || !grid.InScene || grid.Closed || grid.MarkedForClose) continue;
                        if (!_processedGrids.Add(grid.EntityId)) continue;

                        GridCache existing;
                        _grids.TryGetValue(grid.EntityId, out existing);
                        bool hasSaved = server && existing != null && GridHasSavedDisabled(existing);
                        Vector3 vel = grid.Physics != null ? grid.Physics.LinearVelocity : Vector3.Zero;
                        bool nearWater = NearWater(grid.WorldAABB, vel);
                        bool paraAirborne = server && TidewrightConfig.ParachuteWaterDeploy && !nearWater && IsDescendingOverWater(grid, existing);

                        if (!hasSaved && !nearWater && !paraAirborne) continue;
                        if (!server && !nearWater) continue;

                        GridCache cache = GetCache(grid);
                        if (blockTick)
                        {
                            if (server && (nearWater || hasSaved)) TickBlocks(grid, cache);
                            if (server && TidewrightConfig.ParachuteWaterDeploy && (nearWater || paraAirborne) && cache.Parachutes.Count > 0)
                                TickParachutes(grid, cache);
                        }
                        if (collectorTick && server && TidewrightConfig.EffectiveCollectorEnabled && nearWater && cache.Collectors.Count > 0)
                            TickCollectors(grid, cache);
                        if (crushTick && server && nearWater)
                            TickCrush(grid, cache);
                    }
                }
                finally { _nearEntities.Clear(); }
            }

            if (blockTick && server)
            {
                foreach (var pair in _grids)
                {
                    if (_processedGrids.Contains(pair.Key) || !GridHasSavedDisabled(pair.Value)) continue;
                    IMyEntity ent;
                    if (!MyAPIGateway.Entities.TryGetEntityById(pair.Key, out ent) || ent.MarkedForClose) continue;
                    var grid = ent as IMyCubeGrid;
                    if (grid == null) continue;
                    TickBlocks(grid, pair.Value);
                }
            }

            if (crushTick) PruneClosedGrids();
            if (blockTick) UpdatePilotGridReadouts(session);
        }

        static void PruneClosedGrids()
        {
            if (_grids.Count == 0 && _lastImpactTime.Count == 0) return;
            _pruneGrids.Clear();
            foreach (var pair in _grids)
            {
                IMyEntity ent;
                if (!MyAPIGateway.Entities.TryGetEntityById(pair.Key, out ent) || ent == null || ent.Closed || ent.MarkedForClose)
                    _pruneGrids.Add(pair.Key);
            }
            for (int i = 0; i < _pruneGrids.Count; i++)
            {
                _grids.Remove(_pruneGrids[i]);
                _lastImpactTime.Remove(_pruneGrids[i]);
            }
            if (_lastImpactTime.Count > 0)
            {
                _pruneGrids.Clear();
                foreach (var id in _lastImpactTime.Keys)
                {
                    IMyEntity ent;
                    if (!MyAPIGateway.Entities.TryGetEntityById(id, out ent) || ent == null || ent.Closed || ent.MarkedForClose)
                        _pruneGrids.Add(id);
                }
                for (int i = 0; i < _pruneGrids.Count; i++)
                    _lastImpactTime.Remove(_pruneGrids[i]);
            }
        }

        internal static bool ShouldCrushBlock(bool isPressurizedBlock, bool bordersAirCell, bool hasMissingNeighbor)
        {
            return (isPressurizedBlock || bordersAirCell) && hasMissingNeighbor;
        }

        internal static bool ShouldDeployParachute(double altitudeAboveWater, double gridRadius, double autoDeployHeight,
            double downwardSpeed, double totalSpeed, float openRatio)
        {
            return openRatio == 0f
                && altitudeAboveWater > gridRadius
                && altitudeAboveWater < autoDeployHeight
                && totalSpeed > 1.5
                && downwardSpeed > 0.6 * totalSpeed;
        }

        internal static bool ShouldCloseParachute(double altitudeAboveWater, double gridRadius, double totalSpeed, float openRatio)
        {
            return openRatio > 0f && altitudeAboveWater <= gridRadius && totalSpeed < 3.0;
        }

        /// <summary>
        /// Computes per-block water-impact damage for a high-speed vertical water entry.
        /// Boats, seaplanes, and parachutes (&lt;= ~24 m/s) take zero damage; unbraked falls (&gt; 25 m/s)
        /// deal Jakaria-scale per-block Fall damage so rovers and crashing ships visibly crumple on impact.
        /// </summary>
        internal static float ComputeImpactDamage(double verticalEntrySpeed, double density, out bool triggers)
        {
            double densityMult = Math.Max(0.2, density / 1000.0);
            double threshold = 25.0 / densityMult;
            if (verticalEntrySpeed <= threshold) { triggers = false; return 0f; }
            triggers = true;
            return (float)Math.Min(5000.0, 50.0 * (verticalEntrySpeed - threshold * 0.6) * densityMult);
        }

        internal static void SessionEnding()
        {
            UninstallGetSectorPatch();
#if !TIDEWRIGHT_HEADLESS
            if (_explosionHooked)
            {
                try { MyExplosions.OnExplosion -= OnExplosion; } catch (Exception) { }
                _explosionHooked = false;
            }
#endif
            RestoreAllDisabledBlocks();
            _grids.Clear();
            _lastImpactTime.Clear();
            _oreBuilders.Clear();
            _oreTypes.Clear();
            _savedScratch.Clear();
            _pruneGrids.Clear();
            _impactScratch.Clear();
            _impactSeen.Clear();
            _blockScratch.Clear();
            _persistedSuppressed.Clear();
            _submergedLoaded = false;
            LocalGridCrushRatio = 0f;
            LocalGridPressureKpa = 0f;
            LocalGridDepthMeters = 0;
            LastImpactHits = 0;
            _tick = 0;
            WaterRulesConfig.ResetSession();
        }

        internal static void Dispose() { SessionEnding(); }

        internal static string Status()
        {
            return "block rules: disabled " + LastDisabledBlocks + ", collectors " + LastCollectorsActive + ", crushed " + LastCrushedBlocks + ", parachutes " + LastParachutesDeployed + ", impacts " + LastImpactHits;
        }

        static void RestoreAllDisabledBlocks()
        {
            foreach (var cache in _grids.Values)
            {
                for (int i = 0; i < cache.WatchedBlocks.Count; i++)
                {
                    var wb = cache.WatchedBlocks[i];
                    if (wb.SavedEnabled.HasValue && wb.Functional != null && !wb.Functional.Closed)
                    {
                        wb.Functional.Enabled = wb.SavedEnabled.Value;
                        wb.SavedEnabled = null;
                        cache.WatchedBlocks[i] = wb;
                    }
                }
            }
        }

        static int GetBlocksCount(IMyCubeGrid grid)
        {
            var myGrid = grid as MyCubeGrid;
            return myGrid != null ? myGrid.BlocksCount : -1;
        }

        static bool CanDamageGrid(IMyCubeGrid grid)
        {
            var myGrid = grid as MyCubeGrid;
            if (myGrid == null) return true;
            return myGrid.BlocksDestructionEnabled && myGrid.GridGeneralDamageModifier != 0f && !myGrid.Immune;
        }

        static GridCache GetCache(IMyCubeGrid grid)
        {
            GridCache cache;
            if (!_grids.TryGetValue(grid.EntityId, out cache))
            {
                cache = new GridCache();
                _grids[grid.EntityId] = cache;
            }
            int count = GetBlocksCount(grid);
            if (count != cache.BlocksCount)
                RefreshCache(grid, cache, count);
            return cache;
        }

        static bool IsDescendingOverWater(IMyCubeGrid grid, GridCache existing)
        {
            if (grid.IsStatic || grid.Physics == null || grid.Physics.IsStatic) return false;
            Vector3 vel = grid.Physics.LinearVelocity;
            float speedSq = vel.LengthSquared();
            if (speedSq <= 2.25f) return false;
            if (existing != null && existing.Parachutes.Count == 0 && existing.BlocksCount == GetBlocksCount(grid))
                return false;
            WaterSample s = Sample(grid.WorldAABB.Center);
            if (!s.Hit || s.Depth >= 0 || -s.Depth > MaxParachuteProbeAltitude) return false;
            Vector3D up = s.Up.LengthSquared() > 0.5 ? Vector3D.Normalize(s.Up) : Vector3D.Up;
            double speed = Math.Sqrt(speedSq);
            double down = -Vector3D.Dot((Vector3D)vel, up);
            return down > 0.6 * speed;
        }

        static bool GridHasSavedDisabled(GridCache cache)
        {
            for (int i = 0; i < cache.WatchedBlocks.Count; i++)
                if (cache.WatchedBlocks[i].SavedEnabled.HasValue) return true;
            return false;
        }

        static bool NearWater(BoundingBoxD box, Vector3 velocity)
        {
            double r = box.HalfExtents.Length();
            var s0 = Sample(box.Center);
            if (s0.Hit && s0.Depth + r >= 0) return true;
            var run = (Vector3D)velocity * (1.0 / 60.0);
            if (run.Length() <= r) return false;
            for (int k = 1; k <= 4; k++)
            {
                var q = box.Center + run * (k / 4.0);
                var s = Sample(q);
                if (s.Hit && s.Depth + r >= 0) return true;
            }
            return false;
        }

        static WaterSample Sample(Vector3D p)
        {
            WaterSample s = WaterBody.ForceAt(p);
            if (s.Hit) return s;
            WaterSample w;
            return PlanetWater.At(p, out w) ? w : s;
        }

        static void RefreshCache(IMyCubeGrid grid, GridCache cache, int blocksCount)
        {
            _savedScratch.Clear();
            for (int i = 0; i < cache.WatchedBlocks.Count; i++)
            {
                var prev = cache.WatchedBlocks[i];
                if (prev.SavedEnabled.HasValue && prev.Functional != null)
                    _savedScratch[prev.Functional.EntityId] = prev.SavedEnabled.Value;
            }

            cache.BlocksCount = blocksCount;
            cache.WatchedBlocks.Clear();
            cache.Collectors.Clear();
            cache.Parachutes.Clear();
            cache.ExteriorBlocks.Clear();
            cache.FunctionalBlocks.Clear();
            cache.AirEvalTick = -1;

            _blockScratch.Clear();
            grid.GetBlocks(_blockScratch);
            for (int i = 0; i < _blockScratch.Count; i++)
            {
                var slim = _blockScratch[i];
                if (slim == null || slim.CubeGrid == null || slim.IsDestroyed) continue;
                var fat = slim.FatBlock;
                AnalyzeBlock(slim, fat, grid, cache);
            }
            _blockScratch.Clear();
            _savedScratch.Clear();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static bool IsParachuteBlock(IMyCubeBlock fat)
        {
            return fat is SpaceEngineers.Game.ModAPI.Ingame.IMyParachute;
        }

        static void AnalyzeBlock(IMySlimBlock slim, IMyCubeBlock fat, IMyCubeGrid grid, GridCache cache)
        {
            var defId = slim.BlockDefinition.Id;
            string subtype = defId.SubtypeName;
            var def = slim.BlockDefinition;
            bool isWeapon = def is MyWeaponBlockDefinition || def is MyLargeTurretBaseDefinition;
            bool heavy = subtype.IndexOf("HeavyBlockArmor", StringComparison.OrdinalIgnoreCase) >= 0
                || subtype.IndexOf("HeavyArmor", StringComparison.OrdinalIgnoreCase) >= 0;
            bool light = !heavy && (subtype.IndexOf("Armor", StringComparison.OrdinalIgnoreCase) >= 0);
            bool pressurizedCockpit = fat is IMyCockpit && def is MyCockpitDefinition && ((MyCockpitDefinition)def).IsPressurized;
            BlockWaterRule rule = WaterRulesConfig.GetBlockRuleCached(defId, isWeapon, heavy, light, pressurizedCockpit);

            var functional = fat as IMyFunctionalBlock;
            if (functional != null)
            {
                cache.FunctionalBlocks.Add(fat);
                if (!rule.FunctionalUnderwater || !rule.FunctionalAboveWater || !float.IsPositiveInfinity(rule.MaxFunctionalPressure))
                {
                    WatchedBlock wb = new WatchedBlock
                    {
                        Slim = slim,
                        Functional = functional,
                        Rule = rule
                    };
                    bool savedVal;
                    if (_savedScratch.TryGetValue(functional.EntityId, out savedVal))
                        wb.SavedEnabled = savedVal;
                    else
                    {
                        bool persisted;
                        if (_persistedSuppressed.TryGetValue(functional.EntityId, out persisted))
                            wb.SavedEnabled = persisted;
                    }
                    cache.WatchedBlocks.Add(wb);
                }
            }

            var collector = fat as IMyCollector;
            if (collector != null) cache.Collectors.Add(collector);

            if (fat != null && IsParachuteBlock(fat))
                cache.Parachutes.Add(fat);

            if (HasEmptyNeighborOnPerimeter(grid, slim.Min, slim.Max))
            {
                cache.ExteriorBlocks.Add(new CrushCandidate
                {
                    Slim = slim,
                    MaxPressureKpa = rule.MaximumPressure,
                    IsPressurized = rule.IsPressurized
                });
            }
        }

        static bool HasEmptyNeighborOnPerimeter(IMyCubeGrid grid, Vector3I min, Vector3I max)
        {
            for (int y = min.Y; y <= max.Y; y++)
                for (int z = min.Z; z <= max.Z; z++)
                    if (!grid.CubeExists(new Vector3I(min.X - 1, y, z)) || !grid.CubeExists(new Vector3I(max.X + 1, y, z)))
                        return true;
            for (int x = min.X; x <= max.X; x++)
                for (int z = min.Z; z <= max.Z; z++)
                    if (!grid.CubeExists(new Vector3I(x, min.Y - 1, z)) || !grid.CubeExists(new Vector3I(x, max.Y + 1, z)))
                        return true;
            for (int x = min.X; x <= max.X; x++)
                for (int y = min.Y; y <= max.Y; y++)
                    if (!grid.CubeExists(new Vector3I(x, y, min.Z - 1)) || !grid.CubeExists(new Vector3I(x, y, max.Z + 1)))
                        return true;
            return false;
        }

        static void PopulateGridAirCells(IMyCubeGrid grid)
        {
            _airScratch.Clear();
            var gas = grid.GasSystem;
            if (gas == null) return;
            _roomScratch.Clear();
            if (!gas.GetRooms(_roomScratch)) return;
            float cell = grid.GridSize;
            for (int ri = 0; ri < _roomScratch.Count; ri++)
            {
                var room = _roomScratch[ri];
                if (room == null || !room.IsAirtight || room.OxygenLevel(cell) < DryRoom.Pressure) continue;
                foreach (Vector3I cellPos in room.Blocks)
                    _airScratch.Add(cellPos);
            }
        }

        internal static bool EvaluateCrushPerimeter<TProbe>(Vector3I min, Vector3I max, bool isPressurized, TProbe probe)
            where TProbe : struct, ICrushCellProbe
        {
            bool bordersAir = isPressurized;
            bool hasOutside = false;

            for (int y = min.Y; y <= max.Y; y++)
            {
                for (int z = min.Z; z <= max.Z; z++)
                {
                    if (CheckNeighborCell(new Vector3I(min.X - 1, y, z), probe, ref bordersAir, ref hasOutside)) return true;
                    if (CheckNeighborCell(new Vector3I(max.X + 1, y, z), probe, ref bordersAir, ref hasOutside)) return true;
                }
            }
            for (int x = min.X; x <= max.X; x++)
            {
                for (int z = min.Z; z <= max.Z; z++)
                {
                    if (CheckNeighborCell(new Vector3I(x, min.Y - 1, z), probe, ref bordersAir, ref hasOutside)) return true;
                    if (CheckNeighborCell(new Vector3I(x, max.Y + 1, z), probe, ref bordersAir, ref hasOutside)) return true;
                }
            }
            for (int x = min.X; x <= max.X; x++)
            {
                for (int y = min.Y; y <= max.Y; y++)
                {
                    if (CheckNeighborCell(new Vector3I(x, y, min.Z - 1), probe, ref bordersAir, ref hasOutside)) return true;
                    if (CheckNeighborCell(new Vector3I(x, y, max.Z + 1), probe, ref bordersAir, ref hasOutside)) return true;
                }
            }
            return ShouldCrushBlock(isPressurized, bordersAir, hasOutside);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static bool CheckNeighborCell<TProbe>(Vector3I cell, TProbe probe, ref bool bordersAir, ref bool hasOutside)
            where TProbe : struct, ICrushCellProbe
        {
            if (probe.IsAir(cell)) bordersAir = true;
            else if (!probe.CubeExists(cell)) hasOutside = true;
            return bordersAir && hasOutside;
        }

        static bool CandidateIsLiveCrushTarget(IMyCubeGrid grid, CrushCandidate cand, HullDisplacement hull)
        {
            var probe = new LiveGridCrushProbe { Grid = grid, Hull = hull };
            return EvaluateCrushPerimeter(cand.Slim.Min, cand.Slim.Max, cand.IsPressurized, probe);
        }

        static void TickBlocks(IMyCubeGrid grid, GridCache cache)
        {
            bool blocksUnder = TidewrightConfig.DisableBlocksUnderwater;
            bool weaponsUnder = TidewrightConfig.DisableWeaponsUnderwater;
            if (!blocksUnder && !weaponsUnder)
            {
                RestoreGrid(cache);
                return;
            }

            bool dirty = false;
            for (int i = 0; i < cache.WatchedBlocks.Count; i++)
            {
                WatchedBlock wb = cache.WatchedBlocks[i];
                if (wb.Functional == null || wb.Functional.Closed) continue;
                Vector3D pos = grid.GridIntegerToWorld(wb.Slim.Position);
                WaterSample s = Sample(pos);
                bool under = s.Hit && s.Depth > 0 && !HopelessWorlds.DryRoom.Inside(pos);
                double density = s.Hit ? OceanConfig.TravelDensity(s) : OceanConfig.DefaultTravelDensity;
                Vector3D grav = MyGravityProviderSystem.CalculateTotalGravityInPoint(pos);
                double g = grav.Length();
                if (g < 0.01) g = 9.81;
                float pressureKpa = under ? (float)(density * g * Math.Max(0.0, s.Depth) / 1000.0) : 0f;

                bool shouldDisable;
                if (under)
                {
                    shouldDisable = (wb.Rule.IsWeapon && weaponsUnder && !wb.Rule.FunctionalUnderwater)
                        || (!wb.Rule.IsWeapon && blocksUnder && !wb.Rule.FunctionalUnderwater)
                        || (pressureKpa > wb.Rule.MaxFunctionalPressure && blocksUnder);
                }
                else
                    shouldDisable = blocksUnder && !wb.Rule.FunctionalAboveWater;

                if (shouldDisable)
                {
                    if (wb.Functional.Enabled)
                    {
                        if (!wb.SavedEnabled.HasValue)
                        {
                            wb.SavedEnabled = true;
                            _persistedSuppressed[wb.Functional.EntityId] = true;
                            dirty = true;
                        }
                        wb.Functional.Enabled = false;
                    }
                    if (wb.SavedEnabled.HasValue) LastDisabledBlocks++;
                }
                else if (wb.SavedEnabled.HasValue)
                {
                    wb.Functional.Enabled = wb.SavedEnabled.Value;
                    wb.SavedEnabled = null;
                    if (_persistedSuppressed.Remove(wb.Functional.EntityId)) dirty = true;
                }
                wb.WasUnderwater = under;
                cache.WatchedBlocks[i] = wb;
            }
            if (dirty) SaveSubmergedBlocks();
        }

        static void RestoreGrid(GridCache cache)
        {
            bool changed = false;
            for (int i = 0; i < cache.WatchedBlocks.Count; i++)
            {
                WatchedBlock wb = cache.WatchedBlocks[i];
                if (wb.SavedEnabled.HasValue && wb.Functional != null)
                {
                    wb.Functional.Enabled = wb.SavedEnabled.Value;
                    if (_persistedSuppressed.Remove(wb.Functional.EntityId)) changed = true;
                    wb.SavedEnabled = null;
                    cache.WatchedBlocks[i] = wb;
                }
            }
            if (changed) SaveSubmergedBlocks();
        }

        static void TickCollectors(IMyCubeGrid grid, GridCache cache)
        {
            bool isLarge = grid.GridSizeEnum == MyCubeSize.Large;
            float rateScale = isLarge ? 1f : 0.2f;
            for (int i = 0; i < cache.Collectors.Count; i++)
            {
                var collector = cache.Collectors[i];
                if (collector == null || collector.Closed || !collector.IsWorking) continue;
                var inv = collector.GetInventory(0);
                if (inv == null) continue;
                Vector3D pos = collector.GetPosition();
                WaterSample s = Sample(pos);
                if (!s.Hit || s.Depth <= 0 || HopelessWorlds.DryRoom.Inside(pos)) continue;
                string matName = s.Owner != null ? Liquids.Of(s.Owner.Liquid).Name : "Water";
                MaterialWaterRule localMat = WaterRulesConfig.GetMaterialRule(matName);
                float amount = localMat.CollectedAmount * TidewrightConfig.CollectorIceRate * rateScale;
                if (amount <= 0) continue;
                MyObjectBuilder_Ore ob = GetOreBuilder(localMat.CollectedItem);
                VRage.Game.ModAPI.Ingame.MyItemType itemType = GetOreType(localMat.CollectedItem);
                var add = (MyFixedPoint)amount;
                if (!inv.CanItemsBeAdded(add, itemType)) continue;
                inv.AddItems(add, ob);
                LastCollectorsActive++;
            }
        }

        static MyObjectBuilder_Ore GetOreBuilder(string subtype)
        {
            MyObjectBuilder_Ore ob;
            if (_oreBuilders.TryGetValue(subtype, out ob)) return ob;
            ob = new MyObjectBuilder_Ore { SubtypeName = subtype };
            _oreBuilders[subtype] = ob;
            return ob;
        }

        static VRage.Game.ModAPI.Ingame.MyItemType GetOreType(string subtype)
        {
            VRage.Game.ModAPI.Ingame.MyItemType t;
            if (_oreTypes.TryGetValue(subtype, out t)) return t;
            t = VRage.Game.ModAPI.Ingame.MyItemType.MakeOre(subtype);
            _oreTypes[subtype] = t;
            return t;
        }

        static void TickCrush(IMyCubeGrid grid, GridCache cache)
        {
            if (grid.Physics == null) return;
            if (!IsServer || !TidewrightConfig.EffectiveGridCrushEnabled) return;
            if (!CanDamageGrid(grid)) return;
            if (cache.ExteriorBlocks.Count == 0) return;

            WaterSample centre = Sample(grid.WorldAABB.Center);
            double density = centre.Hit ? OceanConfig.TravelDensity(centre) : OceanConfig.DefaultTravelDensity;
            Vector3D grav = MyGravityProviderSystem.CalculateTotalGravityInPoint(grid.WorldAABB.Center);
            double g = grav.Length();
            if (g < 0.01) g = 9.81;

            float damage = TidewrightConfig.CrushDamageMultiplier * 6f;
            if (damage <= 0) return;

            PopulateGridAirCells(grid);
            HullDisplacement hull;
            GridBuoyancy.TryGetHull(grid, out hull);
            float minActive = float.MaxValue;
            int crushed = 0;
            for (int i = 0; i < cache.ExteriorBlocks.Count; i++)
            {
                var cand = cache.ExteriorBlocks[i];
                if (cand.Slim == null || cand.Slim.IsDestroyed) continue;
                if (!CandidateIsLiveCrushTarget(grid, cand, hull)) continue;
                if (cand.MaxPressureKpa > 0) minActive = Math.Min(minActive, cand.MaxPressureKpa);
                if (crushed >= 16) continue;
                WaterSample s = Sample(grid.GridIntegerToWorld(cand.Slim.Position));
                if (!s.Hit || s.Depth <= 0) continue;
                float blockPressure = (float)(density * g * s.Depth / 1000.0);
                if (blockPressure < cand.MaxPressureKpa) continue;
                cand.Slim.DoDamage(damage, MyDamageType.Environment, true);
                crushed++;
                LastCrushedBlocks++;
            }
            cache.CachedMinActiveCrushKpa = minActive;
            cache.AirEvalTick = _tick;
        }

        static void UpdatePilotGridReadouts(MySession session)
        {
            IMyCubeGrid grid = null;
            var api = MyAPIGateway.Session;
            if (api != null && api.ControlledObject != null && api.ControlledObject.Entity != null)
            {
                grid = api.ControlledObject.Entity as IMyCubeGrid;
                if (grid == null)
                {
                    var block = api.ControlledObject.Entity as IMyCubeBlock;
                    if (block != null) grid = block.CubeGrid;
                }
            }
            if (grid == null)
            {
                LocalGridCrushRatio = 0f;
                LocalGridPressureKpa = 0f;
                LocalGridDepthMeters = 0;
                return;
            }
            WaterSample centre = Sample(grid.WorldAABB.Center);
            double depthMeters = centre.Hit ? Math.Max(0, centre.Depth) : 0;
            if (depthMeters <= 0 && !NearWater(grid.WorldAABB, grid.Physics != null ? grid.Physics.LinearVelocity : Vector3.Zero))
            {
                LocalGridCrushRatio = 0f;
                LocalGridPressureKpa = 0f;
                LocalGridDepthMeters = 0;
                return;
            }
            GridCache cache = GetCache(grid);
            if (cache.AirEvalTick < 0 || _tick - cache.AirEvalTick >= CrushTickInterval)
            {
                PopulateGridAirCells(grid);
                HullDisplacement hull;
                GridBuoyancy.TryGetHull(grid, out hull);
                float minActive = float.MaxValue;
                for (int i = 0; i < cache.ExteriorBlocks.Count; i++)
                {
                    var cand = cache.ExteriorBlocks[i];
                    if (cand.Slim == null || cand.Slim.IsDestroyed) continue;
                    if (CandidateIsLiveCrushTarget(grid, cand, hull) && cand.MaxPressureKpa > 0)
                        minActive = Math.Min(minActive, cand.MaxPressureKpa);
                }
                cache.CachedMinActiveCrushKpa = minActive;
                cache.AirEvalTick = _tick;
            }
            double density = centre.Hit ? OceanConfig.TravelDensity(centre) : OceanConfig.DefaultTravelDensity;
            Vector3D grav = MyGravityProviderSystem.CalculateTotalGravityInPoint(grid.WorldAABB.Center);
            double g = grav.Length();
            if (g < 0.01) g = 9.81;
            float pressureKpa = (float)(density * g * depthMeters / 1000.0);
            float crushRatio = (pressureKpa > 0 && cache.CachedMinActiveCrushKpa < float.MaxValue)
                ? pressureKpa / cache.CachedMinActiveCrushKpa : 0f;
            LocalGridPressureKpa = pressureKpa;
            LocalGridDepthMeters = depthMeters;
            LocalGridCrushRatio = crushRatio;
        }

        /// <summary>
        /// 60 Hz water-entry impact handler called from GridBuoyancy.Apply BEFORE drag/buoyancy decelerates the grid.
        /// Catches fast falling rovers/ships on their exact water-contact tick with zero allocations on slow grids.
        /// </summary>
        internal static void OnGridWaterEntry(IMyCubeGrid grid, Vector3 preForceVelocity, WaterSample centreSample, Vector3D upHint, double g)
        {
            if (!TidewrightConfig.WaterImpactDamage || grid == null || grid.Closed || grid.MarkedForClose || grid.IsStatic || grid.Physics == null || grid.Physics.IsStatic)
                return;

            Vector3D up = centreSample.Hit && centreSample.Up.LengthSquared() > 0.5 ? centreSample.Up : upHint;
            if (up.LengthSquared() < 1e-12) up = Vector3D.Up;
            else up.Normalize();

            double down = -Vector3D.Dot((Vector3D)preForceVelocity, up);
            if (down <= 0) return;

            double density = centreSample.Hit ? OceanConfig.TravelDensity(centreSample) : OceanConfig.DefaultTravelDensity;
            float perBlockDamage = ComputeImpactDamage(down, density, out bool triggers);
            if (!triggers || perBlockDamage <= 0) return;

            var session = MyAPIGateway.Session;
            if (session == null) return;
            double now = session.ElapsedPlayTime.TotalSeconds;
            double lastTime;
            if (_lastImpactTime.TryGetValue(grid.EntityId, out lastTime) && now - lastTime <= ImpactCooldownSeconds)
                return;
            _lastImpactTime[grid.EntityId] = now;
            LastImpactHits++;

#if !TIDEWRIGHT_HEADLESS
            if (!HopelessWorlds.Net.Dedicated)
            {
                try
                {
                    Vector3D anchor = grid.Physics != null ? grid.Physics.CenterOfMassWorld : grid.WorldAABB.Center;
                    Vector3D surface = centreSample.Hit ? anchor + up * centreSample.Depth : anchor;
                    double speedU = Math.Min(30.0, down);
                    double radiusR = Math.Min(12.0, grid.WorldAABB.HalfExtents.Length());
                    Splashes.Entry(surface, up, speedU, radiusR, Math.Max(0.1, g));
                }
                catch (Exception) { }
            }
#endif

            if (!IsServer || !CanDamageGrid(grid)) return;

            // Include blocks touching water now or crossing the surface within 2 ticks of vertical motion
            // so thin rover wheels/belly plates never miss by half a block on the initial contact tick.
            double margin = Math.Max(grid.GridSize * 1.5, down * (2.0 / 60.0));
            _impactScratch.Clear();
            _impactSeen.Clear();
            _blockScratch.Clear();
            try
            {
                grid.GetBlocks(_blockScratch);
                for (int i = 0; i < _blockScratch.Count; i++)
                {
                    var slim = _blockScratch[i];
                    if (slim == null || slim.IsDestroyed || !_impactSeen.Add(slim.Position)) continue;
                    WaterSample bs = Sample(grid.GridIntegerToWorld(slim.Position));
                    if (bs.Hit && bs.Depth + margin >= 0)
                        _impactScratch.Add(new ImpactBlock { Slim = slim, Depth = bs.Depth });
                }
                _blockScratch.Clear();
                if (_impactScratch.Count == 0) return;
                _impactScratch.Sort((a, b) => b.Depth.CompareTo(a.Depth));
                int n = Math.Min(24, _impactScratch.Count);
                for (int i = 0; i < n; i++)
                {
                    if (grid.Closed || grid.MarkedForClose) break;
                    var slim = _impactScratch[i].Slim;
                    if (slim == null || slim.IsDestroyed) continue;
                    slim.DoDamage(perBlockDamage, MyDamageType.Fall, true);
                }
            }
            finally
            {
                _impactScratch.Clear();
                _impactSeen.Clear();
                _blockScratch.Clear();
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void TickParachutes(IMyCubeGrid grid, GridCache cache)
        {
            for (int i = 0; i < cache.Parachutes.Count; i++)
                TickParachuteBlock(grid, cache.Parachutes[i]);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void TickParachuteBlock(IMyCubeGrid grid, IMyCubeBlock block)
        {
            if (block == null || block.Closed) return;
            var para = block as SpaceEngineers.Game.ModAPI.Ingame.IMyParachute;
            var functional = block as IMyFunctionalBlock;
            if (para == null || functional == null || !functional.IsWorking || !para.AutoDeploy) return;
            if (grid.Physics == null || grid.IsStatic || grid.Physics.IsStatic) return;

            Vector3D paraPos = block.GetPosition();
            WaterSample s = Sample(paraPos);
            if (!s.Hit) return;

            double gridRadius = grid.WorldAABB.HalfExtents.Length();
            double alt = -s.Depth;
            Vector3 vel = grid.Physics.LinearVelocity;
            double gridSpeed = vel.Length();
            Vector3D up = s.Up.LengthSquared() > 0.5 ? Vector3D.Normalize(s.Up) : Vector3D.Up;
            double downSpeed = -Vector3D.Dot((Vector3D)vel, up);

            if (ShouldDeployParachute(alt, gridRadius, para.AutoDeployHeight, downSpeed, gridSpeed, para.OpenRatio))
            {
                para.OpenDoor();
                LastParachutesDeployed++;
            }
            else if (ShouldCloseParachute(alt, gridRadius, gridSpeed, para.OpenRatio))
                para.CloseDoor();
        }

        // ---- v0.2.28 (#531 Finding #3): Two-layer save-safe submerged block restoration ----
        // Layer 1: Harmony Prefix+Finalizer on MySession.GetSector() restores Enabled right before
        // SANDBOX_0_0_0_.sbs serializes block states, then re-suppresses in Finalizer.
        // Layer 2: World-storage persistence (Tidewright.SubmergedBlocks.txt) recovers blocks even after crashes.

        internal static string SerializeSuppressedBlocks(IDictionary<long, bool> map)
        {
            if (map == null || map.Count == 0) return string.Empty;
            var sb = new System.Text.StringBuilder();
            sb.Append("# Tidewright suppressed underwater blocks (entityId=originalEnabled)\n");
            foreach (var kv in map)
            {
                sb.Append(kv.Key.ToString(System.Globalization.CultureInfo.InvariantCulture))
                  .Append('=')
                  .Append(kv.Value ? '1' : '0')
                  .Append('\n');
            }
            return sb.ToString();
        }

        internal static void DeserializeSuppressedBlocks(string text, IDictionary<long, bool> into)
        {
            if (into == null) return;
            into.Clear();
            if (string.IsNullOrEmpty(text)) return;
            using (var sr = new System.IO.StringReader(text))
            {
                string line;
                while ((line = sr.ReadLine()) != null)
                {
                    line = line.Trim();
                    if (line.Length == 0 || line[0] == '#') continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    long id;
                    if (!long.TryParse(line.Substring(0, eq), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out id))
                        continue;
                    string val = line.Substring(eq + 1).Trim();
                    into[id] = (val == "1" || string.Equals(val, "true", StringComparison.OrdinalIgnoreCase));
                }
            }
        }

        static void LoadSubmergedBlocks()
        {
            _submergedLoaded = true;
            _persistedSuppressed.Clear();
            try
            {
                var u = MyAPIGateway.Utilities;
                if (u == null) return;
                if (u.FileExistsInWorldStorage(SubmergedStoreName, typeof(WaterBlockGameplay)))
                {
                    using (var r = u.ReadFileInWorldStorage(SubmergedStoreName, typeof(WaterBlockGameplay)))
                        DeserializeSuppressedBlocks(r.ReadToEnd(), _persistedSuppressed);
                    return;
                }
                string previous = StorageRecovery.FindInSession(SubmergedStoreName);     // an earlier build's (Pulsar renames the assembly)
                if (previous == null) return;
                DeserializeSuppressedBlocks(System.IO.File.ReadAllText(previous), _persistedSuppressed);
                Log.Line("water blocks: recovered " + _persistedSuppressed.Count + " suppressed block(s) from earlier source-build storage");
                if (IsServer && _persistedSuppressed.Count > 0) SaveSubmergedBlocks();
            }
            catch (Exception ex) { Log.Line("water blocks: load suppressed store failed -- " + ex.Message); }
        }

        static void SaveSubmergedBlocks()
        {
            try
            {
                var u = MyAPIGateway.Utilities;
                if (u == null) return;
                string data = SerializeSuppressedBlocks(_persistedSuppressed);
                using (var w = u.WriteFileInWorldStorage(SubmergedStoreName, typeof(WaterBlockGameplay)))
                    w.Write(data);
            }
            catch (Exception ex) { Log.Line("water blocks: save suppressed store failed -- " + ex.Message); }
        }

        static void InstallGetSectorPatch()
        {
            if (_getSectorHarmony != null) return;
            try
            {
                var getSector = typeof(MySession).GetMethod("GetSector",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic,
                    null, new[] { typeof(bool) }, null);
                if (getSector == null) { Log.Line("water blocks: MySession.GetSector(bool) not found"); return; }
                var h = new Harmony(GetSectorHarmonyId);
                var pre = new HarmonyMethod(typeof(WaterBlockGameplay), nameof(GetSectorPrefix));
                var fin = new HarmonyMethod(typeof(WaterBlockGameplay), nameof(GetSectorFinalizer));
                h.Patch(getSector, prefix: pre, finalizer: fin);
                _getSectorHarmony = h;
            }
            catch (Exception ex) { Log.Line("water blocks: GetSector save hook failed -- " + ex.Message); }
        }

        static void UninstallGetSectorPatch()
        {
            if (_getSectorHarmony == null) return;
            try { _getSectorHarmony.UnpatchAll(GetSectorHarmonyId); } catch (Exception) { }
            _getSectorHarmony = null;
        }

        static void GetSectorPrefix(bool includeEntities)
        {
            if (!includeEntities) return;
            try
            {
                if (_grids.Count == 0) return;
                if (_restoreScratch == null) _restoreScratch = new List<KeyValuePair<IMyFunctionalBlock, bool>>();
                else _restoreScratch.Clear();
                foreach (var cache in _grids.Values)
                {
                    for (int i = 0; i < cache.WatchedBlocks.Count; i++)
                    {
                        var wb = cache.WatchedBlocks[i];
                        if (!wb.SavedEnabled.HasValue || wb.Functional == null || wb.Functional.Closed) continue;
                        bool current = wb.Functional.Enabled;
                        if (current != wb.SavedEnabled.Value)
                        {
                            _restoreScratch.Add(new KeyValuePair<IMyFunctionalBlock, bool>(wb.Functional, current));
                            try { wb.Functional.Enabled = wb.SavedEnabled.Value; } catch (Exception) { }
                        }
                    }
                }
            }
            catch (Exception) { }
        }

        static Exception GetSectorFinalizer(Exception __exception)
        {
            try
            {
                if (_restoreScratch != null && _restoreScratch.Count > 0)
                {
                    for (int i = 0; i < _restoreScratch.Count; i++)
                    {
                        var kv = _restoreScratch[i];
                        if (kv.Key != null && !kv.Key.Closed)
                        {
                            try { kv.Key.Enabled = kv.Value; } catch (Exception) { }
                        }
                    }
                    _restoreScratch.Clear();
                }
            }
            catch (Exception) { }
            return __exception;
        }

#if !TIDEWRIGHT_HEADLESS
        static void EnsureExplosionHook()
        {
            if (_explosionHooked || HopelessWorlds.Net.Dedicated) return;
            try
            {
                MyExplosions.OnExplosion += OnExplosion;
                _explosionHooked = true;
            }
            catch (Exception ex) { Log.Line("underwater explosions: hook failed -- " + ex.Message); }
        }

        static void TickFireSuppression()
        {
            foreach (var cache in _grids.Values)
            {
                for (int i = 0; i < cache.FunctionalBlocks.Count; i++)
                {
                    var fb = cache.FunctionalBlocks[i];
                    if (fb == null || fb.Closed || fb.IsFunctional) continue;
                    Vector3D pos = fb.GetPosition();
                    WaterSample s = Sample(pos);
                    if (s.Hit && s.Depth > 0 && !HopelessWorlds.DryRoom.Inside(pos))
                    {
                        try { fb.SetDamageEffect(false); } catch (Exception) { }
                    }
                }
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void OnExplosion(ref MyExplosionInfo explosionInfo)
        {
            if (HopelessWorlds.Net.Dedicated || !TidewrightConfig.UnderwaterFireSuppression) return;
            try
            {
                Vector3D at = explosionInfo.ExplosionSphere.Center;
                WaterSample s = Sample(at);
                if (!s.Hit || s.Depth <= 0.5 || HopelessWorlds.DryRoom.Inside(at)) return;
                explosionInfo.CreateParticleEffect = false;
                if (s.Depth < explosionInfo.ExplosionSphere.Radius * 2.5)
                {
                    Vector3D up = s.Up;
                    if (up.LengthSquared() < 1e-12) up = Vector3D.Up;
                    Vector3D surface = at + up * s.Depth;
                    double g = MyGravityProviderSystem.CalculateTotalGravityInPoint(at).Length();
                    if (g < 0.01) g = 9.81;
                    Splashes.Entry(surface, up, Math.Min(8.0, explosionInfo.ExplosionSphere.Radius), Math.Min(1.5, explosionInfo.ExplosionSphere.Radius * 0.25), g);
                }
            }
            catch (Exception) { }
        }
#endif
    }
}