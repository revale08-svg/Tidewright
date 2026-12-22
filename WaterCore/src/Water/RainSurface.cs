// Local rain impacts on the moving water. Weather is sampled at the water surface, not at the
// camera: the camera can be submerged even while rain is falling above it.
using System;
using System.Collections;
using System.Reflection;
using HarmonyLib;
using Sandbox.Game.SessionComponents;
using Sandbox.Game.World;
using Sandbox.ModAPI;
using VRage.Game;
using VRageMath;

namespace HopelessWater
{
    internal static class RainSurface
    {
        struct Impact { internal Vector3D Position, Up, Right, Forward; internal double Born; internal float Size, Life; }
        const int Capacity = 72;
        static readonly Impact[] Impacts = new Impact[Capacity];
        static int _serial;
        static double _nextBirth, _nextWeather;
        static float _rain;
        static bool _failed;
        static FieldInfo _particles;
        static MethodInfo _stop;
        static bool _patchLogged;

        internal static void TryInit(Harmony harmony)
        {
            try
            {
                var type = typeof(MySectorWeatherComponent);
                var method = AccessTools.Method(type, "ApplyParticle");
                _particles = AccessTools.Field(type, "m_particleEffects");
                if (method == null || _particles == null) throw new MissingMemberException("weather particle route");
                harmony.Patch(method, prefix: new HarmonyMethod(typeof(RainSurface).GetMethod("BeforeWeatherParticle", BindingFlags.Static | BindingFlags.NonPublic)));
                Log.Line("rain: underwater weather-particle suppression ready");
            }
            catch (Exception ex) { Log.Line("rain: underwater weather-particle suppression unavailable: " + ex); }
        }

        // Game weather particles are camera-centred and do not collide with plugin water. Clear the
        // existing pool once the eye submerges, then skip new spawns until it surfaces. This is a
        // camera-view fix, not a per-particle collision simulation.
        static bool BeforeWeatherParticle(MySectorWeatherComponent __instance)
        {
            if (!MovingSurface.Underwater || !MovingSurface.Active) return true;
            try
            {
                var list = _particles.GetValue(__instance) as IList;
                if (list != null)
                    for (int i = 0; i < list.Count; i++)
                    {
                        var effect = list[i];
                        if (effect == null) continue;
                        if (_stop == null) _stop = AccessTools.Method(effect.GetType(), "Stop", new[] { typeof(bool) });
                        if (_stop == null) throw new MissingMethodException("weather particle Stop(bool)");
                        _stop.Invoke(effect, new object[] { true });
                        list[i] = null;
                    }
                return false;
            }
            catch (Exception ex)
            {
                if (!_patchLogged) { _patchLogged = true; Log.Line("rain: particle suppression failed: " + ex); }
                return true;
            }
        }

        static float ReadWeather(Vector3D point)
        {
            var session = MySession.Static;
            var weather = session == null ? null : session.GetComponent<MySectorWeatherComponent>();
            if (weather == null) return 0;
            MyObjectBuilder_WeatherEffect effect;
            if (!weather.GetWeather(point, out effect) || effect == null) return 0;
            string name = effect.Weather;
            if (string.IsNullOrEmpty(name) ||
                (name.IndexOf("Rain", StringComparison.OrdinalIgnoreCase) < 0 &&
                 name.IndexOf("Thunderstorm", StringComparison.OrdinalIgnoreCase) < 0)) return 0;
            // The game's intensity includes the camera's height above terrain. Use it for local
            // weather fade above water, but retain rain on the surface when the eye is submerged.
            // The out-overload recognizes moving weather capsules; the string/intensity overloads
            // only check their stationary centre. Compute the capsule's local falloff as a fallback.
            Vector3D a = effect.StartPoint, b = effect.EndPoint;
            bool moving = Vector3D.DistanceSquared(a, b) > 1e-6;
            Vector3D nearest = effect.Position;
            if (moving)
            {
                Vector3D segment = b - a;
                double f = Math.Max(0, Math.Min(1, Vector3D.Dot(point - a, segment) / segment.LengthSquared()));
                nearest = a + segment * f;
            }
            double ratio = effect.Radius > 0 ? Math.Max(0, 1 - Math.Pow(Vector3D.Distance(point, nearest) / effect.Radius, 3)) : 0;
            float local = (float)(ratio * effect.Intensity);
            float intensity = MovingSurface.Underwater || moving ? local : weather.GetWeatherIntensity(point, effect);
            if (float.IsNaN(intensity) || intensity < 0) return 0;
            return Math.Min(1f, intensity) * (name.IndexOf("Heavy", StringComparison.OrdinalIgnoreCase) >= 0 ? 1f : .55f);
        }

        internal static float LiveRain01(Vector3D at)
        {
            float hydro = 0f;
            if (!HopelessHydro.HydroWeather.Off)
            {
                int lvl = HopelessHydro.HydroWeather.RainLvl;
                if (lvl < 0) lvl = 0;
                else if (lvl > 15) lvl = 15;
                hydro = lvl / 15f;
            }
            float vanilla = ReadWeather(at);
            double rw;
            float weather = HopelessWorlds.UnderwaterState.TryReadSurfaceRain(out rw) ? (float)rw : 0f;
            float rain = hydro;
            if (vanilla > rain) rain = vanilla;
            if (weather > rain) rain = weather;
            if (float.IsNaN(rain) || rain < 0f) return 0f;
            return rain > 1f ? 1f : rain;
        }

        internal static int LiveRainLvl(Vector3D at)
        {
            return Math.Max(0, Math.Min(15, (int)Math.Round(LiveRain01(at) * 15.0)));
        }

        internal static void Draw()
        {
            if (_failed || !MovingSurface.Active || !HopelessWorlds.Pixels.Active) return;
            try { DrawCore(); }
            catch (Exception ex) { _failed = true; Log.Line("rain: surface impacts disabled: " + ex); }
        }

        static void DrawCore()
        {
            var session = MyAPIGateway.Session;
            var cam = session == null ? null : session.Camera;
            if (cam == null) return;
            double time = WaterBody.Time;
            if (time < _nextBirth - 2) { Array.Clear(Impacts, 0, Impacts.Length); _nextBirth = _nextWeather = 0; }
            var eye = cam.Position;
            var at = WaterBody.At(eye);
            if (!at.Hit || at.Owner == null || at.Owner.Sheet == null || at.Owner.Liquid == HopelessWorlds.Liquids.MethaneKind || Math.Abs(at.Depth) > 55) { _rain = 0; return; }
            Vector3D surface = eye + at.Up * at.Depth;
            if (time >= _nextWeather)
            {
                _rain = LiveRain01(surface + at.Up * 0.2);
                _nextWeather = time + 0.35;
            }
            if (_rain > .22f && time >= _nextBirth)
            {
                _nextBirth = time + .027 / Math.Max(.25, _rain);
                for (int born = 0; born < 2; born++)
                {
                int seed = ++_serial;
                double u = Frac(seed * .754877666), v = Frac(seed * .569840296);
                double angle = u * Math.PI * 2, radius = 1.5 + 11 * Math.Sqrt(v);
                Vector3D right = Vector3D.Normalize(Vector3D.Cross(at.Up, Math.Abs(at.Up.Z) < .9 ? Vector3D.UnitZ : Vector3D.UnitX));
                Vector3D forward = Vector3D.Cross(at.Up, right);
                Vector3D candidate = surface + right * (Math.Cos(angle) * radius) + forward * (Math.Sin(angle) * radius);
                var hit = WaterBody.At(candidate);
                if (hit.Hit && !hit.Frozen && hit.Owner == at.Owner)
                {
                    int slot = seed % Capacity;
                    Impacts[slot] = new Impact { Position = candidate, Up = hit.Up, Right = right, Forward = forward,
                        Born = time - born * .013, Size = (float)(.045 + .065 * Frac(seed * .347296355)),
                        Life = (float)(.11 + .09 * Frac(seed * .618033988)) };
                }
                if (_rain < .7f) break;
                }
            }
            if (_rain <= .02f) return;
            float rainRamp = Math.Max(0f, Math.Min(1f, (_rain - 0.18f) / 0.15f));
            float sun = Math.Max(0f, Vector3.Dot(Vector3.Normalize((Vector3)at.Up), MySector.DirectionToSunNormalized));
            float ambient = 0.10f + 0.55f * sun;
            for (int i = 0; i < Capacity; i++)
            {
                var impact = Impacts[i];
                double age = time - impact.Born;
                float span = impact.Life > 0.05f ? impact.Life : 0.16f;
                if (impact.Born <= 0 || age < 0 || age > span) continue;
                var hit = WaterBody.At(impact.Position);
                if (!hit.Hit || hit.Frozen || hit.Owner != at.Owner) continue;
                Vector3D position = impact.Position + hit.Up * (hit.Depth + .008);
                float life = (float)(1 - age / span);
                float size = impact.Size * (float)(1.0 + 0.28 * age / span);
                float alpha = (0.18f + 0.12f * (float)Frac(i * .754877666)) * life * _rain * rainRamp;
                Revale.WaterVisuals.VisualSupport.Sprite(position, impact.Right * size, impact.Forward * size,
                    new Vector4(ambient * .62f, ambient * .68f, ambient * .74f, alpha), false, -4.1f,
                    (float)(age / span), (Vector3)impact.Up);
            }
        }

        static double Frac(double x) { return x - Math.Floor(x); }
    }
}
