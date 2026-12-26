// HOPELESS WORLDS SHARED SOURCE (Tidewright v0.2.13 / Hydro 0.19, 2026-12-17): compiled into BOTH Hopeless Hydro and Tidewright water.
// NATURAL STILL-LAKE CALM WIND CYCLE (Part C2) + /water wind command + SeaWind calm swells for non-manifest /water ocean (Part A-Wind).
// Owner: glassy mirror-calm lakes with sustained still periods (~35-40% time c<0.25, full 0.0 troughs) via slow 15-min + 1430s harmonic cycle with spatial phase from planet dir. Storms raise via blend to 5*mult. Low-latitude oceans/doldrums can calm to 1.4-2.5 m/s in clear spells while storm belts (42-64°) stay 21-25 m/s intact. Override via command forces immediate wave rebuild via gen counter. No 5 m/s floor; volU10 respected with shelter for lakes. Preserves all SeaWind numerical outputs.
// C# 7.3, TIDEWRIGHT_HEADLESS safe, zero alloc hot path.
using System;
using VRageMath;

namespace HopelessWorlds
{
    internal static class CalmWind
    {
        internal static double OverrideU10 = double.NaN; // NaN = auto, else clamped 0.2..30.0 m/s
        internal static int OverrideGen; // incremented on Set/Clear; forces MovingSurface rebuild next tick
        internal const double CalmPresetU10 = 0.30; // Beaufort 0 glassy mirror-calm water

        internal static void SetOverride(double u10)
        {
            OverrideU10 = Math.Max(0.2, Math.Min(30.0, u10));
            OverrideGen++;
        }

        internal static void ClearOverride()
        {
            OverrideU10 = double.NaN;
            OverrideGen++;
        }

        internal static double Smoothstep(double edge0, double edge1, double x)
        {
            double span = edge1 - edge0;
            if (Math.Abs(span) < 1e-9) return x >= edge1 ? 1.0 : 0.0;
            x = (x - edge0) / span;
            x = Math.Max(0.0, Math.Min(1.0, x));
            return x * x * (3.0 - 2.0 * x);
        }

        internal static double CalmCycle01(Vector3D dir, double worldTimeSeconds)
        {
            double t = worldTimeSeconds;
            double phase = 0.0;
            double len = dir.Length();
            if (len > 1e-12)
            {
                double nx = dir.X / len;
                double nz = dir.Z / len;
                phase = Math.Atan2(nz, nx) * 3.0; // quantized spatial variation by planet longitude
            }
            double p1 = 2.0 * Math.PI * t / 900.0 + phase;
            double p2 = 2.0 * Math.PI * t / 1430.0 + phase * 0.6;
            double c = 0.5 + 0.5 * (0.72 * Math.Cos(p1) + 0.38 * Math.Cos(p2));
            c = Math.Max(0.0, Math.Min(1.0, c));
            c = Math.Pow(c, 1.65); // gentle flat calm trough: sustained glassy periods, ~35-40% time <0.25, dips to 0.0
            return c;
        }

        internal static double LakeWind(Vector3D dir, double worldTimeSeconds, double weatherMult, double volU10)
        {
            if (!double.IsNaN(OverrideU10)) return OverrideU10;
            weatherMult = double.IsNaN(weatherMult) || weatherMult <= 0.0 ? 1.0 : Math.Max(0.05, Math.Min(10.0, weatherMult));
            double c = CalmCycle01(dir, worldTimeSeconds);
            double calmBreeze = 0.30 + 3.90 * c * c; // 0.30 glassy to 4.2 m/s breeze; c=0.25 -> 0.54 m/s
            double lakeU10;
            if (weatherMult <= 1.05)
            {
                lakeU10 = calmBreeze * weatherMult;
            }
            else
            {
                // blend cleanly up toward 5.0*weatherMult for storms (HighWinds 1.45->~7.3, ThunderstormHeavy->~8.8)
                double trans = calmBreeze * 1.05;
                double stormy = 5.0 * weatherMult;
                double blendT = (weatherMult - 1.05) / 0.95;
                blendT = Math.Max(0.0, Math.Min(1.0, blendT));
                double blend = blendT * blendT * (3.0 - 2.0 * blendT); // smoothstep
                lakeU10 = trans + (stormy - trans) * blend;
            }
            if (!double.IsNaN(volU10))
            {
                if (volU10 < 1.5)
                {
                    lakeU10 = Math.Min(lakeU10, Math.Max(0.30, volU10)); // allow calm air to calm lakes below cycle
                }
                else
                {
                    double sheltered = volU10 * 0.75; // shelter factor for inland lakes
                    lakeU10 = Math.Max(calmBreeze, sheltered); // storms drive waves, clear Vol breezes don't force 5+ m/s on sheltered lakes
                }
            }
            return Math.Max(0.2, Math.Min(30.0, lakeU10));
        }

        internal static double OceanWind(Vector3D dir, double worldTimeSeconds, double weatherMult, double volU10)
        {
            if (!double.IsNaN(OverrideU10)) return OverrideU10;
            double len = dir.Length();
            double y = len > 1e-12 ? dir.Y / len : 0.0;
            double latDeg = Math.Abs(Math.Asin(Math.Max(-1.0, Math.Min(1.0, y))) * 180.0 / Math.PI);
            double baseSea = SeaWind.At(dir);
            bool clearLowLat = latDeg < 38.0 && weatherMult <= 1.05 && (double.IsNaN(volU10) || volU10 < 4.0);
            if (clearLowLat)
            {
                double c = CalmCycle01(dir, worldTimeSeconds);
                double calmed = baseSea * (0.78 + 0.22 * c); // 2026-12-26: a sea's lull is about 5-7 m/s (it was 1.4-2.5: a flat sea with no crests). Lakes keep their glassy spells.
                double stormBeltKeep = Smoothstep(32.0, 44.0, latDeg); // storm belts 42°..64° 100% intact (keep=1)
                return calmed + (baseSea - calmed) * stormBeltKeep; // lerp
            }
            // storms or storm belts or high volU10: raise via Math.Max as before (owner-locked 21-25 m/s belts)
            double weatherU = double.IsNaN(volU10) ? (weatherMult * 5.0) : volU10;
            return SeaWind.WithWeather(dir, weatherU);
        }
    }
}
