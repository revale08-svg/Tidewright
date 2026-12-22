// HOPELESS WORLDS SHARED SOURCE: compiled into BOTH Hopeless Hydro and Hopeless Water, and kept byte-identical in both trees
// (Hydro's src/worlds is the master; Water's build refuses to compile a copy that differs). Owner, 2026-10-21: Water gets every
// liquid kind Hydro has. Namespace HopelessWorlds; it logs through WLog, which each plugin points at its own log.
// THE MOON ON THE WATER (0.10.0): Revale's MoonLight (Hopeless Water visual10-12, 2026-10-19), ported.
//
// Once a second the game thread picks the brightest sunlit body in the sky that is not the planet under the water
// (an angular size of 0.06-14 deg, above the horizon, lit by the sun as seen from here), and only at night: the sun
// at least 0.08 below the water's horizon (visual12: a daytime moon must not put a lobe on the water). Its direction
// (10 + 10 bits, octahedral) and a strength of 1..7 are packed into ONE exact float integer (under 2^23); 0 = no moon.
// The water shader (HW_Moon) adds a broad specular lobe from above and a wave-bent glow from below.
//
// HOW IT REACHES THE SHADER, Hydro's way. Revale sends it in the water triangle's SoftParticleDistanceScale, which in
// Hydro already carries the shared phase frame (0.9.0). The moon is the same for every water triangle of a frame, so
// Hydro sends it through the water MATERIAL instead: MyBillboardRenderer copies MyTransparentMaterial.AlphaSaturation
// into every billboard's BillboardData.AlphaSaturation (read from VRage.Render11 IL, 2026-10-19: GetMaterial(
// billboard.Material) -> ldfld AlphaSaturation -> stfld MyBillboardData::AlphaSaturation), and the game's billboard
// shader never reads that field (its one use is commented out in Transparent/Billboards.hlsl). The material's fields
// are readonly, so when the code changes the render thread puts a new water material, identical but for that number,
// in the renderer's table under the same name (RenderHook.Replace; MyTransparentMaterials.AddMaterial = set_Item).
// PROBE: the render thread reads the code back out of the renderer's own lookup every frame (RenderHook.MoonSeen),
// and the effects material, which Hydro never writes, must still read 1 (the control).
using System;
using Sandbox.Game.Entities;
using VRageMath;

namespace HopelessWorlds
{
    internal static class MoonLight
    {
        internal static string Status = "not sampled";
        internal static float Code;                        // what the game thread last wrote into the water material
        internal static long Writes, NoMaterial;
        static double _next;

        /// <summary>10-bit octahedral direction in each axis, plus a 3-bit strength: every code is under 2^23, so it
        /// round-trips through the renderer's 32-bit float exactly. 0 = no moon. (Revale's arithmetic, verbatim.)</summary>
        internal static float Pack(Vector3D direction, int strength)
        {
            if (strength <= 0) return 0;
            direction.Normalize();
            double l = Math.Abs(direction.X) + Math.Abs(direction.Y) + Math.Abs(direction.Z);
            if (!(l > 0)) return 0;
            double x = direction.X / l, y = direction.Y / l, z = direction.Z / l;
            if (z < 0) { double old = x; x = (1 - Math.Abs(y)) * (old >= 0 ? 1 : -1); y = (1 - Math.Abs(old)) * (y >= 0 ? 1 : -1); }
            int qx = (int)Math.Round(Math.Max(0, Math.Min(1023, (x + 1) * 511.5)));
            int qy = (int)Math.Round(Math.Max(0, Math.Min(1023, (y + 1) * 511.5)));
            return (float)(Math.Min(strength, 7) * 1048576 + qy * 1024 + qx);
        }

        /// <summary>HW_Moon's read-back (for the tests).</summary>
        internal static Vector3D Unpack(float code, out int strength)
        {
            int bits = (int)code; strength = bits / 1048576; int packed = bits - strength * 1048576;
            double x = (packed % 1024) / 1023.0 * 2 - 1, y = (packed / 1024) / 1023.0 * 2 - 1, z = 1 - Math.Abs(x) - Math.Abs(y);
            if (z < 0) { double ox = x; x = (1 - Math.Abs(y)) * (ox >= 0 ? 1 : -1); y = (1 - Math.Abs(ox)) * (y >= 0 ? 1 : -1); }
            return Vector3D.Normalize(new Vector3D(x, y, z));
        }

        /// <summary>The choice, game-free: a body at 'dir' with angular radius 'angle' and phase 'phase' (0 dark .. 1 full).
        /// Revale's score: phase x min(angle / 0.055, 1.5); none under 0.1. Returns the level 1..7, or 0.</summary>
        internal static int Level(double phase, double angle)
        {
            if (angle < 0.001 || angle > 0.25) return 0;
            double score = Math.Max(0, phase) * Math.Min(angle / 0.055, 1.5);
            return score < 0.1 ? 0 : (int)Math.Round(Math.Min(7, Math.Max(1, score * 7)));
        }

        /// <summary>Night only: the sun at least 0.08 below the horizon of 'up' (visual12).</summary>
        internal static bool Night(Vector3D sun, Vector3D up) { return Vector3D.Dot(sun, up) <= -0.08; }

        /// <summary>Game thread, every frame: the moon is picked once a second; the game's lightning (0.14.0, Revale's visual31/33)
        /// is looked for every frame, as its bolts live seven ticks. A bolt rides in the same field above the moon (Look.FlashFlag)
        /// while it lasts; the material is replaced only when the code changes.</summary>
        internal static void Tick(Vector3D eye, Vector3D sun, double time)
        {
            if (!(time < _next && time >= _next - 2))
            {
                _next = time + 1;
                // a fault here must not take the water down with it (Water's MovingSurface.Draw trips on any throw): no moon then
                try { MoonCode = Find(eye, sun); } catch (Exception ex) { MoonCode = 0; if (Status == null || !Status.StartsWith("unavailable")) WLog.Line("moon: unavailable -- " + ex.Message); Status = "unavailable: " + ex.Message; }
            }
            float flash = LightningLight.Find(eye, time);
            float code = LiquidCode(flash, MoonCode);
            if (!RenderHook.TransparentReady(Look.MaterialName)) { NoMaterial++; return; }
            if (code == Code && Writes > 0) return;        // unchanged: the renderer already holds it
            RenderHook.Replace(Look.MaterialName, () => Look.Material(code));
            if (RenderHook.TransparentReady(Look.MethaneMaterialName)) RenderHook.Replace(Look.MethaneMaterialName, () => Look.MethaneMaterial(code));
            if (RenderHook.TransparentReady(Look.BloomMaterialName)) RenderHook.Replace(Look.BloomMaterialName, () => Look.BloomMaterial(code));
            Code = code; Writes++;
            if (flash > 0) FlashWrites++;
        }
        /// <summary>The liquids' material code: a bolt (flash > 0) rides above every flag; otherwise the moon. Above 2^24 a float
        /// steps by 2, and methane's code is -(c + 1), so the bolt's lowest TWO bits are cleared first. Left to the float's
        /// round-to-even, an x of 1023 carries into y (and the top of y into the strength): a bolt from the far side (MEASURED
        /// 2026-10-21: 180 deg off), and methane's +1 lands on a tie. Cleared, water, methane and bloom all read the bolt back
        /// exactly (MEASURED: every code, float32), and its x loses two 10-bit bits: MEASURED worst 1.03 deg over 190,000 directions.</summary>
        internal static float LiquidCode(float flash, float moon) { return flash > 0 ? Look.FlashFlag + (flash - flash % 4f) : moon; }
        internal static float MoonCode;
        internal static long FlashWrites;

        static float Find(Vector3D eye, Vector3D sun)
        {
            var host = MyGamePruningStructure.GetClosestPlanet(eye);
            if (host == null) { Status = "no planet under the water"; return 0; }
            Vector3D hostCentre = host.PositionComp.GetPosition();
            Vector3D up = Vector3D.Normalize(eye - hostCentre);
            if (!Night(sun, up)) { Status = "daylight or twilight"; return 0; }
            double best = 0; Vector3D bestDir = Vector3D.Zero; string bestName = null; int bestLevel = 0;
            foreach (var entity in MyEntities.GetEntities())
            {
                var planet = entity as MyPlanet;
                if (planet == null || planet.Closed || ReferenceEquals(planet, host)) continue;
                Vector3D centre = planet.PositionComp.GetPosition();
                if (Vector3D.DistanceSquared(centre, hostCentre) < 1) continue;
                Vector3D offset = centre - eye;
                double distance = offset.Length();
                if (distance <= planet.MaximumRadius) continue;
                Vector3D dir = offset / distance;
                if (Vector3D.Dot(dir, up) < 0.02) continue;
                double angle = Math.Atan(planet.AverageRadius / distance);
                double phase = Math.Max(0, (1 - Vector3D.Dot(dir, sun)) * 0.5);
                int level = Level(phase, angle);
                double score = level == 0 ? 0 : phase * Math.Min(angle / 0.055, 1.5);
                if (score > best) { best = score; bestDir = dir; bestLevel = level; bestName = planet.Generator == null ? "planet" : planet.Generator.Id.SubtypeName; }
            }
            if (bestLevel == 0) { Status = "no visible bright body"; return 0; }
            Status = bestName + " (" + bestLevel + "/7)";
            return Pack(bestDir, bestLevel);
        }

        internal static string Describe()
        {
            return "moon: " + Status + "; code " + Code.ToString("0") + " sent " + Writes + "x (lightning " + FlashWrites + "x; " + LightningLight.Note + ")" + (NoMaterial > 0 ? " (" + NoMaterial + "x the water material was not in the renderer yet)" : "")
                 + "; the renderer's own lookup reads " + RenderHook.MoonSeenNote();
        }
    }

    /// <summary>0.14.0: Revale's LightningLight (Hopeless Water visual31/33, MovingSurface.cs), ported. In his words: read the
    /// game's synchronized lightning list on the draw thread; its bolts live only seven ticks, and weather-name polling would
    /// invent flashes at the wrong time or miss most of them. The strongest bolt within 15 km (fading with its life and with
    /// distance / 8 km) is coded as the moon is (direction to the bolt's middle, strength 1..7); none under 0.05.</summary>
    internal static class LightningLight
    {
        static readonly System.Reflection.FieldInfo ListField = HarmonyLib.AccessTools.Field(typeof(Sandbox.Game.SessionComponents.MySectorWeatherComponent), "m_lightnings");
        static System.Reflection.FieldInfo _builderField;
        static bool _warned;
        static double _lastObservedLog = -1000;
        internal static string Note = "no bolt seen";
        internal static long Seen;

        internal static float Find(Vector3D eye, double time)
        {
            try
            {
                var session = Sandbox.Game.World.MySession.Static;
                var weather = session == null ? null : session.GetComponent<Sandbox.Game.SessionComponents.MySectorWeatherComponent>();
                if (weather == null || ListField == null) return 0;
                var list = ListField.GetValue(weather) as System.Collections.IList;
                if (list == null || list.Count == 0) return 0;
                double best = 0; Vector3D direction = Vector3D.Zero;
                var planet = MyGamePruningStructure.GetClosestPlanet(eye);
                if (planet == null) return 0;
                Vector3D up = Vector3D.Normalize(eye - planet.PositionComp.GetPosition());
                for (int i = 0; i < list.Count; i++)
                {
                    object item = list[i]; if (item == null) continue;
                    if (_builderField == null) _builderField = HarmonyLib.AccessTools.Field(item.GetType(), "ObjectBuilder");
                    var bolt = _builderField == null ? null : _builderField.GetValue(item) as VRage.Game.MyObjectBuilder_WeatherLightning;
                    if (bolt == null || bolt.MaxLife <= 0) continue;
                    Vector3D tip = bolt.Position + up * bolt.BoltLength * .5;
                    Vector3D offset = tip - eye;
                    double dist = offset.Length();
                    if (dist < 1 || dist > 15000) continue;
                    double power = Math.Max(0, 1.0 - (double)bolt.Life / (bolt.MaxLife + 1)) / (1 + dist / 8000);
                    if (power > best) { best = power; direction = offset / dist; }
                }
                if (best > 0 && time - _lastObservedLog > 15)
                {
                    _lastObservedLog = time; Seen++;
                    Note = "a game bolt observed (" + Seen + "x), strength " + best.ToString("0.00");
                    WLog.Line("lightning: actual game bolt observed; flash strength " + best.ToString("0.00"));
                }
                return best > .05 ? MoonLight.Pack(direction, Math.Max(1, Math.Min(7, (int)Math.Round(best * 7)))) : 0;
            }
            catch (Exception ex) { if (!_warned) { _warned = true; Note = "unavailable: " + ex.Message; WLog.Line("lightning reflection unavailable: " + ex); } return 0; }
        }
    }
}
