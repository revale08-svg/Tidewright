// RAIN ON THE WATER, AS SEEN (0.14.0): Revale's RainSurface (Hopeless Water visual30-31, 2026-10-20), ported to Hydro's water.
// His owner's ask: rain should appear to stop at the surface -- a visible drop impact followed by an expanding ripple, dense in
// heavy rain, bounded in cost. So: at most 72 short-lived impact sprites within ~13 m of the eye (marker -4.1, HW_VisualSprite:
// a brief white pinprick, then two thin fading rings), each re-laid on the moving water every frame. Hydro already draws rain
// rings in the water's own pixels (HW_RainRings, 0.9.2); these are the near, visible drops on top of them.
// How hard it rains is Hydro's own weather reading (HydroWeather.RainLvl, 0..15, the same level the shader's rings use).
// And, his visual30: the game's weather particles are camera-centred and do not collide with plugin water, so rain streaks
// fell under the surface. A prefix on MySectorWeatherComponent.ApplyParticle (private; read from Sandbox.Game) stops and clears
// the weather particle pool while the eye is under Hydro's water and skips new spawns until it surfaces -- ALL weather particles,
// not only rain: a camera-view fix, not per-drop collision (from above some vanilla streaks may still cross the surface).
using System;
using System.Collections;
using System.Reflection;
using HarmonyLib;
using Sandbox.Game.SessionComponents;
using Sandbox.Game.World;
using Sandbox.ModAPI;
using VRageMath;

namespace HopelessHydro
{
    internal static class RainSurface
    {
        struct Impact { internal Vector3D Position, Up, Right, Forward; internal double Born; internal float Size; }
        internal const int Capacity = 72;
        static readonly Impact[] Impacts = new Impact[Capacity];
        static int _serial;
        static double _nextBirth;
        static bool _failed;
        static FieldInfo _particles;
        static MethodInfo _stop;
        static bool _patchLogged;
        internal static bool Suppressing;
        internal static long Born, Drawn, Suppressed;
        internal static string Note = "not started";

        internal static void TryInit(Harmony harmony)
        {
            try
            {
                var type = typeof(MySectorWeatherComponent);
                var method = AccessTools.Method(type, "ApplyParticle");
                _particles = AccessTools.Field(type, "m_particleEffects");
                if (method == null || _particles == null) throw new MissingMemberException("weather particle route (ApplyParticle, m_particleEffects)");
                harmony.Patch(method, prefix: new HarmonyMethod(typeof(RainSurface).GetMethod("BeforeWeatherParticle", BindingFlags.Static | BindingFlags.NonPublic)));
                Suppressing = true; Note = "underwater weather-particle suppression ready";
                Log.Line("rain: underwater weather-particle suppression ready (Revale's visual30)");
            }
            catch (Exception ex) { Note = "suppression unavailable: " + ex.Message; Log.Line("rain: underwater weather-particle suppression unavailable: " + ex); }
        }

        static bool BeforeWeatherParticle(MySectorWeatherComponent __instance)
        {
            if (!HydroSession.Underwater) return true;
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
                        Suppressed++;
                    }
                return false;
            }
            catch (Exception ex)
            {
                if (!_patchLogged) { _patchLogged = true; Log.Line("rain: particle suppression failed: " + ex); }
                return true;
            }
        }

        /// <summary>Hydro + RevaleWeather live surface rain, 0..1.</summary>
        internal static float Rain
        {
            get
            {
                float hydro = HydroWeather.Off ? 0f : Math.Max(0, Math.Min(15, HydroWeather.RainLvl)) / 15f;
                double rw;
                float weather = HopelessWorlds.UnderwaterState.TryReadSurfaceRain(out rw) ? (float)rw : 0f;
                float r = weather > hydro ? weather : hydro;
                if (float.IsNaN(r) || r < 0f) return 0f;
                return r > 1f ? 1f : r;
            }
        }

        internal static void Draw()
        {
            if (_failed || !Effects.Ours) return;
            try { DrawCore(); }
            catch (Exception ex) { _failed = true; Note = "impacts off: " + ex.Message; Log.Line("rain: surface impacts disabled: " + ex); }
        }

        static void DrawCore()
        {
            var session = MyAPIGateway.Session;
            var cam = session == null ? null : session.Camera;
            if (cam == null) return;
            double time = HydroSession.Time;
            if (time < _nextBirth - 2) { Array.Clear(Impacts, 0, Impacts.Length); _nextBirth = 0; }
            var eye = cam.Position;
            var at = HydroSession.WaterAt(eye);
            float rain = Rain;
            if (!at.Hit || at.Liquid == HopelessWorlds.Liquids.MethaneKind || Math.Abs(at.Depth) > 55 || rain <= .02f) return;
            Vector3D surface = eye + at.Up * at.Depth;
            if (rain > .22f && time >= _nextBirth)
            {
                _nextBirth = time + .027 / Math.Max(.25, rain);
                for (int born = 0; born < 2; born++)
                {
                    int seed = ++_serial;
                    double u = Frac(seed * .754877666), v = Frac(seed * .569840296);
                    double angle = u * Math.PI * 2, radius = 1.5 + 11 * Math.Sqrt(v);
                    Vector3D right = Vector3D.Normalize(Vector3D.Cross(at.Up, Math.Abs(at.Up.Z) < .9 ? Vector3D.UnitZ : Vector3D.UnitX));
                    Vector3D forward = Vector3D.Cross(at.Up, right);
                    Vector3D candidate = surface + right * (Math.Cos(angle) * radius) + forward * (Math.Sin(angle) * radius);
                    var hit = HydroSession.WaterAt(candidate);
                    if (hit.Hit && hit.Liquid == at.Liquid)
                    {
                        Impacts[seed % Capacity] = new Impact { Position = candidate, Up = hit.Up, Right = right, Forward = forward,
                            Born = time - born * .013, Size = (float)(.045 + .065 * Frac(seed * .347296355)) };
                        Born++;
                    }
                    if (rain < .7f) break;
                }
            }
            float rainRamp = Math.Max(0f, Math.Min(1f, (rain - 0.18f) / 0.15f));
            float sun = Math.Max(0f, Vector3.Dot(Vector3.Normalize((Vector3)at.Up), MySector.DirectionToSunNormalized));
            float ambient = 0.10f + 0.55f * sun;
            for (int i = 0; i < Capacity; i++)
            {
                var impact = Impacts[i];
                double age = time - impact.Born;
                const float span = 0.16f;
                if (impact.Born <= 0 || age < 0 || age > span) continue;
                var hit = HydroSession.WaterAt(impact.Position);
                if (!hit.Hit || hit.Liquid == HopelessWorlds.Liquids.MethaneKind) continue;
                Vector3D position = impact.Position + hit.Up * (hit.Depth + .008);
                float life = (float)(1 - age / span);
                float size = impact.Size * (float)(1.0 + 0.28 * age / span);
                float alpha = (0.18f + 0.12f * (float)Frac(i * .754877666)) * life * rain * rainRamp;
                Effects.Sprite(position, impact.Right * size, impact.Forward * size,
                    new Vector4(ambient * .62f, ambient * .68f, ambient * .74f, alpha), false, Effects.MarkRain,
                    (float)(age / span), (Vector3)impact.Up);
                Drawn++;
            }
        }

        static double Frac(double x) { return x - Math.Floor(x); }

        internal static string Status() { return "rain on the water: " + Note + ", rain " + Rain.ToString("0.00") + ", impacts born " + Born + ", drawn " + Drawn + ", weather particles stopped under water " + Suppressed; }
    }
}
