// HOPELESS WORLDS SHARED SOURCE: compiled into BOTH Hopeless Hydro and Hopeless
// Water, kept byte-identical (Hydro's src/worlds is the master; run
// ./sync-worlds.sh push <water dir> after changing it).
//
// HOPELESS VOLUMETRICS AS PARTNER: the real weather, instead of a lookup table.
//
// It lives here rather than in Hydro alone because both plugins want the same
// numbers for different reasons - Hydro for its rivers and its rain, Water for
// its wave spectrum - and two copies of a contract is how two copies of a
// contract drift.
//
// WHAT THIS REPLACES, and it is worth being blunt about it. WeatherModel's own
// header says it: the game gives a weather NAME, an intensity and a wind
// multiplier, and nothing else, so the wind speed, the wind DIRECTION and the
// rain rate were all CHOSEN and labelled as such -
//
//     wind     U10 = BaseWind x multiplier        5 m/s with no weather
//     heading  two slow sines about BaseHeading
//     rain     a switch on the name: RainLight 2.5, RainHeavy 10,
//              ThunderstormLight 5, ThunderstormHeavy 30, x intensity
//     snow     NONE. Snow, hail, fog and dust all returned zero rain and
//              therefore zero runoff, so snow fell and no water ever arrived.
//
// Hopeless Volumetrics simulates all of it - a real wind field with a
// direction, a rain rate from a plume model, the phase from a wet-bulb
// profile, and a snowpack with a mass balance - so when it is loaded, these
// read the simulation instead of the table. When it is not, nothing changes:
// the table is still there and still used, which is where this plugin started.
//
// THE SNOWMELT IS THE POINT. A snowy winter puts almost nothing into the
// rivers, because the pack holds it, and then the thaw delivers the whole
// winter at once. Hydro could not have that behaviour before: it had no store,
// and snow produced no water at all. The bridge hands over the pack's outflow
// and the runoff multiplier that already accounts for it, so the rivers rise
// in spring rather than in midwinter.
//
// FOUND THE SAME WAY HYDRO AND WATER FIND EACH OTHER (see Partner.cs):
// AppDomain data under a string key, a delegate of nothing but mscorlib types.
// The version is IN THE KEY, so a Hydro built against /3 asking a publisher
// that offers /4 finds nothing and keeps its table - it cannot half-read a
// contract it does not know.
//
//     "HopelessVolumetrics.Weather/3"
//         Func<double x, double y, double z, double[] into, bool>
//
// Planet-frame metres in, 14 doubles out, false when it has nothing to say -
// and false means KEEP YOUR OWN FALLBACK, not "calm and dry". A partner that
// throws is never asked again, exactly as Partner.Draws does it.
//
// ONE UNIT TRAP, AND IT WOULD HAVE BEEN SILENT. The bridge takes PLANET-FRAME
// metres - its first act is to turn (x, y, z) into a latitude with
// asin(y / |p|) - but HydroWeather.Tick is handed the camera's WORLD position,
// and a planet's centre is nowhere near the world origin. Passed a world
// position the bridge would have computed a latitude from an absolute
// coordinate and answered confidently with the weather of some meaningless
// place. Nothing would have thrown. So the centre is subtracted here, and
// there is a check that the untranslated call is refused.
using System;
using Sandbox.Game.Entities;
using VRageMath;

namespace HopelessWorlds
{
    internal static class VolWeather
    {
        internal const string Key = "HopelessVolumetrics.Weather/3";

        // The field layout the key promises. Named, not magic.
        internal const int WindSpeed = 0;
        internal const int WindHeading = 1;
        internal const int RainMmPerHour = 2;
        internal const int RunoffMultiplier = 3;
        internal const int CloudBase = 4;
        internal const int CloudTop = 5;
        internal const int FlashesPerMinute = 6;
        internal const int SurfaceTempC = 7;
        internal const int EvaporationMmPerDay = 8;
        internal const int DewPointC = 9;
        internal const int SnowSweMm = 10;
        internal const int SnowDepthMm = 11;
        internal const int SnowAlbedo = 12;
        internal const int SnowOutflowMmPerHour = 13;
        internal const int Fields = 14;

        static Func<double, double, double, double[], bool> _sample;
        static int _age = 120;              // starts due: the first ask looks
        static bool _broken;
        static Vector3D _centre; static bool _haveCentre; static int _centreAge = 120;

        // 2026-10-26 THE AIR'S TEMPERATURE FOR THE ICE (owner: "the lake and river seem to be freezing. you need to remember that we are also
        // building a weather plug-in, called hopeless volumetrics and that all of this needs tuned together"). Volumetrics' SurfaceTempC is its
        // airmass at the SEA-LEVEL surface (plugin/Weather.cs Build: DayCycle.Airmass with no ground height; Layers.SeaLevel is the planet's
        // AverageRadius, plugin/Layers.cs), and its air lapses at DayCycle.Airmass's envLapse, 0.0065 K/m (src/DayCycle.cs, read 0.40.0). So
        // the air over water at radius r is SurfaceTempC - 0.0065 (r - AverageRadius): the same air its snowpack and its rain see.
        internal const double HvLapse = 0.0065;
        internal static double SeaRadius = double.NaN;      // the planet's AverageRadius (Volumetrics' sea level), NaN: no planet
        /// <summary>The air at radius r (planet-centred metres) from the last answer, C; NaN when Volumetrics is not live.</summary>
        internal static double AirAt(double r) { return Live && !double.IsNaN(SeaRadius) ? Buf[SurfaceTempC] - HvLapse * (r - SeaRadius) : double.NaN; }
        static readonly double[] Buf = new double[Fields];

        internal static long Asked, Answered;
        internal static bool Live;          // did the LAST ask answer?
        internal static string Fault;

        /// <summary>The weather at a point in planet-frame metres, or false if
        /// Volumetrics is absent, not ready, or has thrown. Looked up at most
        /// every 2 s, like Partner.Draws; a partner that throws is never asked
        /// again and Hydro goes back to its own table for the rest of the
        /// session.</summary>
        internal static bool Read(Vector3D worldPos)
        {
            Live = false; FarFrame();
            if (_broken) return false;
            // The planet under the camera, at most every 2 s like the lookup -
            // GetClosestPlanet walks a pruning structure and is not free.
            if (_centreAge++ > 120 || !_haveCentre)
            {
                _centreAge = 0;
                try
                {
                    var planet = MyGamePruningStructure.GetClosestPlanet(worldPos);
                    if (planet != null)
                    { _centre = planet.PositionComp.GetPosition(); _haveCentre = true; SeaRadius = planet.AverageRadius; }
                    else _haveCentre = false;
                }
                catch (Exception) { _haveCentre = false; }
            }
            if (!_haveCentre) return false;         // in space: no ground weather
            Vector3D local = worldPos - _centre;
            double x = local.X, y = local.Y, z = local.Z;
            if (++_age > 120)
            {
                _age = 0;
                try
                {
                    _sample = AppDomain.CurrentDomain.GetData(Key)
                        as Func<double, double, double, double[], bool>;
                }
                catch (Exception) { _sample = null; }
            }
            if (_sample == null) return false;
            try
            {
                Asked++;
                if (!_sample(x, y, z, Buf)) return false;
                // A partner that answers with nonsense is worse than one that
                // does not answer: a NaN here would spread into the wind, the
                // waves and the rivers and be very hard to trace back.
                for (int i = 0; i < Fields; i++)
                    if (double.IsNaN(Buf[i]) || double.IsInfinity(Buf[i]))
                    {
                        Fault = "field " + i + " came back " + Buf[i];
                        return false;
                    }
                Answered++; Live = true;
                return true;
            }
            catch (Exception ex)
            {
                _broken = true; Fault = ex.Message;
                WLog.Line("Hopeless Volumetrics' weather bridge threw (Hydro"
                         + " uses its own table again): " + ex.Message);
                return false;
            }
        }

        internal static double At(int field) { return Buf[field]; }

        // 2026-10-26: the air somewhere else on the planet (a lake's tile, far water), not at the camera. Its own buffer, so the camera's
        // answer (Buf) is untouched. MEASURED in the owner's 12:29 session: the first far-water frame asked Volumetrics for every far lake
        // cell at once and took 6,372 ms (one Volumetrics sample is a full surface-weather closure, about 1.5 ms), and the sim ran at 0.08.
        // So: cells of about a degree (FarCell; Volumetrics' air does not change over a kilometre), at most FarBudget new asks a frame, a
        // cell kept for FarLife frames and its old value used while it waits to be asked again; a cell never asked yet is NaN (the caller
        // keeps its own rule for it) until its turn. The worst frame's asks and time are kept (FarStatus).
        internal const double FarCell = 60;          // cells per unit of direction: ~1 degree
        internal const int FarBudget = 4, FarLife = 7200;
        static readonly double[] _far = new double[Fields];
        static readonly System.Collections.Generic.Dictionary<long, double[]> _farCache = new System.Collections.Generic.Dictionary<long, double[]>();
        static int _farFrames, _farThisFrame; static double _farMsThisFrame;
        internal static long FarAsked, FarAnswered, FarDeferred; internal static int FarWorstAsks; internal static double FarWorstMs;
        static readonly System.Diagnostics.Stopwatch _farSw = new System.Diagnostics.Stopwatch();
        internal static long FarKey(Vector3D dir) { return ((long)Math.Round((dir.X + 1) * FarCell) << 32) | ((long)Math.Round((dir.Y + 1) * FarCell) << 16) | (long)Math.Round((dir.Z + 1) * FarCell); }
        /// <summary>Volumetrics' sea-level air (C) at a direction from the planet's centre (NaN: not live, nothing to say, or not asked yet).
        /// Game thread only. Call Read first in the frame (it binds the partner and finds the planet).</summary>
        internal static double SeaAirAt(Vector3D dir)
        {
            if (_broken || _sample == null || double.IsNaN(SeaRadius)) return double.NaN;
            dir = Vector3D.Normalize(dir);
            long key = FarKey(dir);
            double[] got; bool have = _farCache.TryGetValue(key, out got);
            if (have && got[1] > _farFrames - FarLife) return got[0];
            if (_farThisFrame >= FarBudget) { FarDeferred++; return have ? got[0] : double.NaN; }
            try
            {
                _farThisFrame++; FarAsked++;
                _farSw.Restart();
                double t = double.NaN;
                if (_sample(dir.X * SeaRadius, dir.Y * SeaRadius, dir.Z * SeaRadius, _far) && !double.IsNaN(_far[SurfaceTempC]) && !double.IsInfinity(_far[SurfaceTempC])) { t = _far[SurfaceTempC]; FarAnswered++; }
                _farMsThisFrame += _farSw.Elapsed.TotalMilliseconds;
                if (_farCache.Count > 8192) _farCache.Clear();
                _farCache[key] = new[] { t, _farFrames };
                return t;
            }
            catch (Exception ex) { _broken = true; Fault = ex.Message; return double.NaN; }
        }
        /// <summary>Once a game frame (Read does it): ages the far cache, opens the frame's budget, keeps the worst frame.</summary>
        static readonly System.Diagnostics.Stopwatch _farClock = System.Diagnostics.Stopwatch.StartNew(); static double _farOpened = -1;
        static void FarFrame()
        {
            // Read can be called several times in one frame (Water asks per lake): a new budget only once per frame's time (8 ms)
            double now = _farClock.Elapsed.TotalMilliseconds; if (now - _farOpened < 8) return; _farOpened = now;
            if (_farThisFrame > FarWorstAsks) FarWorstAsks = _farThisFrame;
            if (_farMsThisFrame > FarWorstMs) FarWorstMs = _farMsThisFrame;
            _farFrames++; _farThisFrame = 0; _farMsThisFrame = 0;
        }
        internal static string FarStatus()
        {
            return "far air: " + _farCache.Count + " cells, " + FarAsked + " asked (" + FarAnswered + " answered), " + FarDeferred + " waited for their turn; worst frame " + FarWorstAsks + " asks, " + FarWorstMs.ToString("0.0") + " ms";
        }
        /// <summary>The air at radius r over direction dir, C (Volumetrics' sea-level air there, lapsed); NaN without it.</summary>
        internal static double AirAt(Vector3D dir, double r) { double t = SeaAirAt(dir); return double.IsNaN(t) ? t : t - HvLapse * (r - SeaRadius); }

        /// <summary>Water arriving at the ground, mm/h: the rain falling now
        /// plus whatever left the snowpack. What the rivers are fed.</summary>
        internal static double SurfaceWaterMmPerHour
        {
            get { return Buf[RainMmPerHour] + Buf[SnowOutflowMmPerHour]; }
        }

        internal static string Status()
        {
            if (_broken) return "Volumetrics weather: BROKEN (" + Fault + ")";
            if (_sample == null) return "Volumetrics weather: not loaded"
                                      + " (Hydro's own table in use)";
            if (!Live) return "Volumetrics weather: bound, nothing to say yet"
                            + " (" + Asked + " asked)";
            return "Volumetrics weather: LIVE, " + Answered + "/" + Asked
                 + " answered - U10 " + Buf[WindSpeed].ToString("0.0")
                 + " m/s heading " + (Buf[WindHeading] * 180 / Math.PI).ToString("0")
                 + " deg, rain " + Buf[RainMmPerHour].ToString("0.00")
                 + " mm/h, snowpack " + Buf[SnowSweMm].ToString("0")
                 + " mm water " + Buf[SnowDepthMm].ToString("0") + " mm deep"
                 + " melting " + Buf[SnowOutflowMmPerHour].ToString("0.00")
                 + " mm/h, rivers x" + Buf[RunoffMultiplier].ToString("0.00")
                 + ", air " + Buf[SurfaceTempC].ToString("0.0") + " C at sea level (r " + SeaRadius.ToString("0") + " m)"
                 + (Fault != null ? " (last fault: " + Fault + ")" : "");
        }
    }
}
