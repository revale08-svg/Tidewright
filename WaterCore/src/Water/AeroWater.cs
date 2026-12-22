// Aerodynamics (workshop 571920453) does not know about this water. It asks Jakaria's Water Mod,
// on mod message 50271, and then does two things with the answer: a ship above the sea uses the
// water surface as the ground for its cushion, and air drag and lift are scaled by how much of the
// hull is still in the air. A hull that is fully under gets none of that air force. This publishes
// the same dictionary as WaterModAPI v22 (channel 50271). Versions 19 and newer are accepted.
using System;
using System.Collections.Generic;
using Sandbox.Game.Entities;
using Sandbox.Game.GameSystems;
using Sandbox.ModAPI;
using VRage;
using VRage.Game;
using VRage.Game.Entity;
using VRage.Game.ModAPI;
using VRageMath;
using HopelessWorlds;

namespace HopelessWater
{
    internal static class AeroWater
    {
        public const ushort Channel = 50271;
        public const int MinVersion = 19;
        static Dictionary<string, Delegate> _api;
        static int _tick;
        static bool _logged;

        internal static void SessionEnding()
        {
            _tick = 0;
            _logged = false;
        }

        internal static void Tick()
        {
            if (MyAPIGateway.Utilities == null) return;
            if (_api == null) _api = Build();
            _tick++;
            if (_tick != 1 && _tick % 600 != 0) return;
            try
            {
                MyAPIGateway.Utilities.SendModMessage(Channel, _api);
                if (!_logged)
                {
                    _logged = true;
                    Log.Line("aerodynamics: this water answers on 50271 (API " + MinVersion + " and newer)");
                }
            }
            catch (Exception ex) { Log.Line("aerodynamics water API threw: " + ex.Message); }
        }

        static Dictionary<string, Delegate> Build()
        {
            return new Dictionary<string, Delegate>
            {
                ["VerifyVersion"] = new Func<int, string, bool>(Verify),
                ["IsUnderwater"] = new Func<Vector3D, MyPlanet, bool>(Under),
                ["GetClosestWater"] = new Func<Vector3D, MyPlanet>(Closest),
                ["GetClosestSurfacePoint"] = new Func<Vector3D, MyPlanet, Vector3D>(SurfaceAt),
                ["GetClosestSurfacePointList"] = new Action<List<Vector3D>, ICollection<Vector3D>, MyPlanet>(SurfaceList),
                ["SphereIntersectsWater"] = new Func<BoundingSphereD, MyPlanet, int>(Sphere),
                ["SphereIntersectsWaterList"] = new Action<List<BoundingSphereD>, ICollection<int>, MyPlanet>(SphereList),
                ["LineIntersectsWater"] = new Func<LineD, MyPlanet, int>(Line),
                ["LineIntersectsWaterList"] = new Action<List<LineD>, ICollection<int>, MyPlanet>(LineList),
                ["GetDepth"] = new Func<Vector3D, MyPlanet, float?>(Depth),
                ["GetUpDirection"] = new Func<Vector3D, MyPlanet, Vector3D>(Up),
                ["HasWater"] = new Func<MyPlanet, bool>(Has),
                ["GetBuoyancyMultiplier"] = new Func<Vector3D, MyCubeSize, MyPlanet, float>(Buoyancy),
                ["GetCrushDepth"] = new Func<MyPlanet, int>(Crush),
                ["GetPhysicalData"] = new Func<MyPlanet, MyTuple<Vector3D, float, float, float>>(Physical),
                ["GetWaveData"] = new Func<MyPlanet, MyTuple<float, float, float, int>>(Waves),
                ["GetRenderData"] = new Func<MyPlanet, MyTuple<Vector3D, bool, bool>>(Render),
                ["GetPhysicsData"] = new Func<MyPlanet, MyTuple<float, float>>(Physics),
                ["GetTideData"] = new Func<MyPlanet, MyTuple<float, float>>(Tide),
                ["GetTideDirection"] = new Func<MyPlanet, Vector3D>(TideDir),
                ["CreateSplash"] = new Action<Vector3D, float, bool>(CreateSplash),
                ["CreatePhysicsSplash"] = new Action<Vector3D, Vector3D, float, int>(CreatePhysicsSplash),
                ["CreateBubble"] = new Action<Vector3D, float>(CreateBubble),
                ["ForceSync"] = new Action(ForceSync),
                ["RunCommand"] = new Action<string>(RunCommand),
                ["SetWaterRadius"] = new Func<MyPlanet, float, bool>(SetWaterRadius),
                ["SetSeaLevel"] = new Func<MyPlanet, double, bool>(SetSeaLevel),
                ["CreateWater"] = new Func<MyPlanet, bool>(CreateWater),
                ["EntityGetFluidPressure"] = new Func<MyEntity, float>(Pressure),
                ["EntityGetFluidDepth"] = new Func<MyEntity, double>(FluidDepth),
                ["EntityGetFluidVelocity"] = new Func<MyEntity, Vector3>(FluidVelocity),
                ["EntityGetBuoyancyForce"] = new Func<MyEntity, Vector3>(BuoyancyForce),
                ["EntityGetCenterOfBuoyancy"] = new Func<MyEntity, Vector3D>(BuoyancyCentre),
                ["EntityGetDragForce"] = new Func<MyEntity, Vector3D>(DragForce),
                ["EntityGetPercentUnderwater"] = new Func<MyEntity, float>(Percent),
            };
        }

        static bool Verify(int version, string name)
        {
            if (version < MinVersion)
            {
                Log.Line("aerodynamics: '" + name + "' asked for water API " + version + ", which is older than " + MinVersion);
                return false;
            }
            return true;
        }

        static WaterSample At(Vector3D p)
        {
            var s = WaterBody.ForceAt(p);
            if (s.Hit) return s;
            WaterSample w;
            return PlanetWater.At(p, out w) ? w : s;
        }

        static bool Under(Vector3D p, MyPlanet planet)
        {
            var s = At(p);
            return s.Hit && s.Depth > 0;
        }

        static MyPlanet Closest(Vector3D p)
        {
            var s = At(p);
            if (!s.Hit) return null;
            return MyGamePruningStructure.GetClosestPlanet(p);
        }

        static bool Has(MyPlanet planet)
        {
            if (planet == null) return false;
            var pos = planet.PositionComp.GetPosition();
            var lakes = WaterBody.All;
            if (lakes != null)
            {
                for (int i = 0; i < lakes.Length; i++)
                {
                    var lake = lakes[i];
                    if (lake == null) continue;
                    if (Vector3D.DistanceSquared(lake.Centre, pos) <= 10000.0) return true;
                }
            }
            if (OceanConfig.Ratios.ContainsKey(planet.EntityId)) return true;
            return PlanetWater.HasWater(planet);
        }

        internal static float? ConvertDepthToJakaria(bool hit, double depthPositiveDown)
        {
            return hit ? (float?)(-depthPositiveDown) : null;
        }

        internal static float ComputePressureKpa(double density, double gravity, double depthPositiveDown, float oxygenLevel)
        {
            return (float)(density * gravity * Math.Max(0.0, depthPositiveDown) / 1000.0) + Math.Max(0f, oxygenLevel) * 101.325f;
        }

        /// <summary>Share of a vertical extent under the surface. 'depth' is the centre, positive down. 'half' is half the height.</summary>
        internal static float Cover(double depth, double half)
        {
            if (half < 0.05) return depth > 0 ? 1f : 0f;
            double cover = (depth + half) / (2 * half);
            if (cover <= 0) return 0f;
            if (cover >= 1) return 1f;
            return (float)cover;
        }

        /// <summary>The surface point on the ray from 'centre' through 'up'.</summary>
        internal static Vector3D Surface(Vector3D centre, Vector3D up, double radius, double wave, bool ring)
        {
            if (ring) return centre - up * (radius - wave);
            return centre + up * (radius + wave);
        }

        static Vector3D SurfaceAt(Vector3D p, MyPlanet planet)
        {
            var s = At(p);
            if (!s.Hit || s.Up.LengthSquared() < 0.5) return p;
            return Surface(s.Centre, s.Up, s.SurfaceRadius, s.Wave, s.Ring);
        }

        static void SurfaceList(List<Vector3D> positions, ICollection<Vector3D> points, MyPlanet planet)
        {
            if (positions == null || points == null) return;
            for (int i = 0; i < positions.Count; i++) points.Add(SurfaceAt(positions[i], planet));
        }

        static float? Depth(Vector3D p, MyPlanet planet)
        {
            var s = At(p);
            return ConvertDepthToJakaria(s.Hit, s.Depth);
        }

        static Vector3D Up(Vector3D p, MyPlanet planet)
        {
            var s = At(p);
            if (s.Hit && s.Up.LengthSquared() > 0.5) return s.Up;
            if (planet != null)
            {
                var from = p - planet.PositionComp.GetPosition();
                if (from.LengthSquared() > 1) return Vector3D.Normalize(from);
            }
            return Vector3D.Up;
        }

        // 0 fully above, 1 leaving, 2 entering, 3 fully under. Aerodynamics reads the surface point, not these.
        internal static int Cross(double depth, double reach)
        {
            if (depth >= reach) return 3;
            if (depth <= -reach) return 0;
            return depth >= 0 ? 1 : 2;
        }

        static int Sphere(BoundingSphereD sphere, MyPlanet planet)
        {
            var s = At(sphere.Center);
            if (!s.Hit) return 0;
            return Cross(s.Depth, sphere.Radius);
        }

        static void SphereList(List<BoundingSphereD> spheres, ICollection<int> hits, MyPlanet planet)
        {
            if (spheres == null || hits == null) return;
            for (int i = 0; i < spheres.Count; i++) hits.Add(Sphere(spheres[i], planet));
        }

        static int Line(LineD line, MyPlanet planet)
        {
            var a = At(line.From);
            var b = At(line.To);
            bool aw = a.Hit && a.Depth > 0, bw = b.Hit && b.Depth > 0;
            if (aw && bw) return 3;
            if (!aw && bw) return 2;
            if (aw && !bw) return 1;
            return 0;
        }

        static void LineList(List<LineD> lines, ICollection<int> hits, MyPlanet planet)
        {
            if (lines == null || hits == null) return;
            for (int i = 0; i < lines.Count; i++) hits.Add(Line(lines[i], planet));
        }

        static bool TryEntitySample(MyEntity entity, out Vector3D centre, out WaterSample s, out double gravity, out float oxygen)
        {
            centre = Vector3D.Zero; s = new WaterSample(); gravity = 0; oxygen = 0f;
            if (entity == null || entity.PositionComp == null) return false;
            centre = entity.PositionComp.WorldAABB.Center;
            s = At(centre);
            gravity = MyGravityProviderSystem.CalculateNaturalGravityInPoint(centre).Length();
            var planet = MyGamePruningStructure.GetClosestPlanet(centre);
            if (planet != null && planet.HasAtmosphere) oxygen = planet.GetOxygenForPosition(centre);
            return true;
        }

        static float Percent(MyEntity entity)
        {
            GridTelemetry t;
            if (entity is IMyCubeGrid && GridBuoyancy.TryGetTelemetry(entity.EntityId, out t)) return t.PercentUnderwater;
            Vector3D centre; WaterSample s; double g; float oxy;
            if (!TryEntitySample(entity, out centre, out s, out g, out oxy) || !s.Hit) return 0;
            var box = entity.PositionComp.WorldAABB;
            double half = 0.5 * Math.Abs(Vector3D.Dot(box.Max - box.Min, s.Up));
            return Cover(s.Depth, half);
        }

        static double FluidDepth(MyEntity entity)
        {
            GridTelemetry t;
            if (entity is IMyCubeGrid && GridBuoyancy.TryGetTelemetry(entity.EntityId, out t)) return t.FluidDepth;
            Vector3D centre; WaterSample s; double g; float oxy;
            if (!TryEntitySample(entity, out centre, out s, out g, out oxy) || !s.Hit) return double.PositiveInfinity;
            return -s.Depth;
        }

        static float Pressure(MyEntity entity)
        {
            GridTelemetry t;
            if (entity is IMyCubeGrid && GridBuoyancy.TryGetTelemetry(entity.EntityId, out t)) return t.FluidPressure;
            Vector3D centre; WaterSample s; double g; float oxy;
            if (!TryEntitySample(entity, out centre, out s, out g, out oxy) || !s.Hit) return 0;
            return ComputePressureKpa(OceanConfig.TravelDensity(s), g, Math.Max(0.0, s.Depth), oxy);
        }

        static Vector3 FluidVelocity(MyEntity entity)
        {
            GridTelemetry t;
            if (entity is IMyCubeGrid && GridBuoyancy.TryGetTelemetry(entity.EntityId, out t)) return t.FluidVelocity;
            return Vector3.Zero;
        }

        static Vector3 BuoyancyForce(MyEntity entity)
        {
            GridTelemetry t;
            if (entity is IMyCubeGrid && GridBuoyancy.TryGetTelemetry(entity.EntityId, out t)) return (Vector3)t.BuoyancyForce;
            return Vector3.Zero;
        }

        static Vector3D BuoyancyCentre(MyEntity entity)
        {
            GridTelemetry t;
            if (entity is IMyCubeGrid && GridBuoyancy.TryGetTelemetry(entity.EntityId, out t)) return t.CenterOfBuoyancy;
            if (entity == null || entity.PositionComp == null) return Vector3D.Zero;
            return entity.PositionComp.WorldAABB.Center;
        }

        static Vector3D DragForce(MyEntity entity)
        {
            GridTelemetry t;
            if (entity is IMyCubeGrid && GridBuoyancy.TryGetTelemetry(entity.EntityId, out t)) return t.DragForce;
            return Vector3D.Zero;
        }

        static float Buoyancy(Vector3D p, MyCubeSize size, MyPlanet planet)
        {
            var s = At(p);
            return s.Hit && s.Depth > 0 ? 1f : 0f;
        }

        static int Crush(MyPlanet planet) { return TidewrightConfig.EffectiveGridCrushEnabled ? 400 : 0; }

        static MyTuple<Vector3D, float, float, float> Physical(MyPlanet planet)
        {
            if (planet == null) return new MyTuple<Vector3D, float, float, float>();
            var c = planet.PositionComp.GetPosition();
            double seaR;
            float radius;
            if (PlanetWater.TryGetSeaRadius(planet, out seaR) && seaR > 0)
                radius = (float)seaR;
            else
            {
                var lakes = WaterBody.All;
                float found = 0f;
                if (lakes != null)
                {
                    for (int i = 0; i < lakes.Length; i++)
                    {
                        var lk = lakes[i];
                        if (lk == null || lk.Sheet == null || lk.Sheet.Grid == null) continue;
                        if (Vector3D.DistanceSquared(lk.Centre, c) <= 10000.0)
                        {
                            found = (float)(lk.Sheet.Grid.R0 + lk.Sheet.Level);
                            break;
                        }
                    }
                }
                radius = found > 0f ? found : (planet.MinimumRadius + planet.MaximumRadius) * 0.5f;
            }
            float waveH = Waves(planet).Item1;
            return new MyTuple<Vector3D, float, float, float>(c, radius, Math.Max(0f, radius - waveH), radius + waveH);
        }

        static MyTuple<float, float, float, int> Waves(MyPlanet planet)
        {
            if (planet == null) return new MyTuple<float, float, float, int>(0, 0, 0, 0);
            var lakes = WaterBody.All;
            if (lakes != null)
            {
                var pos = planet.PositionComp.GetPosition();
                for (int i = 0; i < lakes.Length; i++)
                {
                    var lake = lakes[i];
                    if (lake == null || lake.Waves == null) continue;
                    if (Vector3D.DistanceSquared(lake.Centre, pos) > (planet.MaximumRadius + 2000) * (planet.MaximumRadius + 2000)) continue;
                    var w = lake.Waves;
                    float speed = w.Tp > 0.01 ? (float)(2 * Math.PI / w.Tp) : 0f;
                    return new MyTuple<float, float, float, int>((float)w.Hs, speed, 1f, w.RandomSeed);
                }
            }
            return new MyTuple<float, float, float, int>(0, 0, 0, 0);
        }

        static MyTuple<Vector3D, bool, bool> Render(MyPlanet planet)
        {
            return new MyTuple<Vector3D, bool, bool>(new Vector3D(0.02, 0.08, 0.12), true, true);
        }

        static MyTuple<float, float> Physics(MyPlanet planet)
        {
            if (planet == null) return new MyTuple<float, float>((float)OceanConfig.DefaultTravelDensity, 1f);
            var c = planet.PositionComp.GetPosition() + Vector3D.Up * planet.MinimumRadius;
            var s = At(c);
            return new MyTuple<float, float>((float)OceanConfig.TravelDensity(s), 1f);
        }

        static MyTuple<float, float> Tide(MyPlanet planet)
        {
            return new MyTuple<float, float>(0, 0);
        }

        static Vector3D TideDir(MyPlanet planet) { return Vector3D.Up; }

        static void CreateSplash(Vector3D pos, float radius, bool audible)
        {
            if (HopelessWorlds.Net.Dedicated) return;
            if (double.IsNaN(pos.X) || double.IsInfinity(pos.X) || radius <= 0 || float.IsNaN(radius)) return;
            double g = SplashGravity(pos);
            var s = At(pos);
            var up = s.Hit && s.Up.LengthSquared() > 0.5 ? s.Up : Up(pos, null);
            Splashes.Entry(pos, up, Math.Max(2.0, Math.Min(25.0, radius * 3.0)), Math.Max(0.2, Math.Min(15.0, radius)), g);
        }

        static void CreatePhysicsSplash(Vector3D pos, Vector3D vel, float radius, int count)
        {
            if (HopelessWorlds.Net.Dedicated) return;
            if (double.IsNaN(pos.X) || double.IsInfinity(pos.X) || radius <= 0) return;
            double g = SplashGravity(pos);
            var s = At(pos);
            var up = s.Hit && s.Up.LengthSquared() > 0.5 ? s.Up : Up(pos, null);
            double speed = vel.Length();
            Splashes.Entry(pos, up, Math.Max(2.0, Math.Min(30.0, speed)), Math.Max(0.2, Math.Min(12.0, radius)), g);
        }

        static void CreateBubble(Vector3D pos, float radius)
        {
            if (HopelessWorlds.Net.Dedicated) return;
            if (double.IsNaN(pos.X) || double.IsInfinity(pos.X) || radius <= 0 || float.IsNaN(radius)) return;
        }

        static double SplashGravity(Vector3D pos)
        {
            double g = MyGravityProviderSystem.CalculateNaturalGravityInPoint(pos).Length();
            return g > 0.01 ? g : 9.81;
        }

        static void ForceSync() { OceanConfig.Version++; }

        static void RunCommand(string text)
        {
            if (string.IsNullOrWhiteSpace(text) || MyAPIGateway.Session == null) return;
            string t = text.Trim();
            if (!t.StartsWith(Brand.Command, StringComparison.OrdinalIgnoreCase))
            {
                if (t.StartsWith("/", StringComparison.Ordinal)) t = Brand.Command + " " + t.Substring(1);
                else t = Brand.Command + " " + t;
            }
            try { Plugin.RunApiCommand(t); } catch (Exception ex) { Log.Line("water API RunCommand failed: " + ex.Message); }
        }

        static bool SetWaterRadius(MyPlanet planet, float radius)
        {
            if (planet == null || MyAPIGateway.Session == null || !MyAPIGateway.Session.IsServer) return false;
            if (float.IsNaN(radius) || float.IsInfinity(radius) || radius < 0.1f || radius > 2.0f) return false;
            double ratio = radius;
            double old;
            bool existed = OceanConfig.Ratios.TryGetValue(planet.EntityId, out old);
            OceanConfig.Ratios[planet.EntityId] = ratio;
            try { OceanConfig.Save(); }
            catch
            {
                if (existed) OceanConfig.Ratios[planet.EntityId] = old;
                else OceanConfig.Ratios.Remove(planet.EntityId);
                return false;
            }
            SheetLakes.Clear("WaterModAPI SetWaterRadius");
            PlanetWater.Forget();
            return true;
        }

        static bool SetSeaLevel(MyPlanet planet, double altitude)
        {
            if (planet == null || planet.MinimumRadius <= 0) return false;
            return SetWaterRadius(planet, (float)((planet.MinimumRadius + altitude) / planet.MinimumRadius));
        }

        static bool CreateWater(MyPlanet planet)
        {
            if (planet == null || MyAPIGateway.Session == null || !MyAPIGateway.Session.IsServer) return false;
            if (Has(planet)) return false;
            return SetWaterRadius(planet, 1.0f);
        }
    }
}
