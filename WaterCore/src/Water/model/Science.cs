// THE SCIENCE OF WATER ON A PLANET (Hopeless Worlds): every formula the planet model uses to say where water can be liquid,
// how warm, wet and dry a place is, how much the land gives back to the air and how much runs off. Each comes from a
// published source (named beside it). Where the game needs something the science does not give, the number is marked
// GAMEPLAY. Owner, 2026-10-20: Keen's numbers win -- a planet's stated gravity, air density and temperature level are the
// truth, and the science is applied on top of them. Game-free.
using System;

namespace HopelessWater.Model
{
    internal static class Science
    {
        // ---- water's phase (IAPWS) ------------------------------------------------------------------------------------
        public const double TriplePointPa = 611.657;       // IAPWS: 273.16 K, 611.657 Pa -- below this pressure no liquid at all
        public const double FreezeC = 0.0;                 // the melting point barely moves with pressure: dT/dp = -7.4e-8 K/Pa (Clapeyron)

        /// <summary>Saturation vapour pressure over water, Pa (Buck 1996; t in C).</summary>
        public static double SatVapourPa(double t) { return 611.21 * Math.Exp((18.678 - t / 234.5) * t / (257.14 + t)); }

        /// <summary>The boiling point at a pressure, C: where the saturation pressure meets it (Buck 1996, solved by bisection;
        /// at 101,325 Pa it gives 100.0 C).</summary>
        public static double BoilingC(double pa)
        {
            if (pa <= TriplePointPa) return FreezeC;
            double lo = 0, hi = 374;                       // 374 C: water's critical point (647.096 K)
            for (int i = 0; i < 60; i++) { double m = 0.5 * (lo + hi); if (SatVapourPa(m) < pa) lo = m; else hi = m; }
            return 0.5 * (lo + hi);
        }

        // ---- air -------------------------------------------------------------------------------------------------------
        public const double Rd = 287.05;                   // J/(kg K), dry air
        public const double RhoEarth = 1.225;              // kg/m^3 at sea level (US Standard Atmosphere 1976)
        public const double G0 = 9.80665;

        /// <summary>Surface pressure, Pa, from the planet's air density (relative to Earth) and its temperature: the ideal gas
        /// law, p = rho Rd T (1.225 x 287.05 x 288.15 = 101,325 Pa).</summary>
        public static double SurfacePressurePa(double rhoRel, double tC) { return Math.Max(0, rhoRel) * RhoEarth * Rd * (tC + 273.15); }

        /// <summary>Pressure at a height over the datum: the barometric law with the scale height H = Rd T / g (stronger gravity
        /// thins the air faster with height).</summary>
        public static double PressureAtPa(double p0, double zM, double tC, double gRel)
        {
            double H = Rd * (tC + 273.15) / (G0 * Math.Max(0.01, gRel));
            return p0 * Math.Exp(-zM / H);
        }

        // ---- temperature -----------------------------------------------------------------------------------------------
        /// <summary>GAMEPLAY: Keen's five levels (MyTemperatureLevel) as a mean surface temperature. Keen spaces them evenly
        /// (MySectorWeatherComponent.LevelToTemperature: 0, .25, .5, .75, 1); Cozy, Keen's default, is Earth's mean (14.97 C,
        /// North 1981); one step is 35 C. ExtremeFreeze -55, Freeze -20, Cozy 15, Hot 50, ExtremeHot 85.</summary>
        public static double LevelMeanC(int level, double stepC) { return 14.97 + (Math.Max(0, Math.Min(4, level)) - 2) * stepC; }

        /// <summary>Annual mean temperature by latitude (North et al. 1981, Rev. Geophys., observed zonal mean):
        /// T = T0 + T2 P2(sin lat), T2 = -28.0 C, P2(x) = (3x^2 - 1)/2 -- about 29 C at the equator and -13 C at the pole on
        /// Earth.</summary>
        public static double LatitudeC(double meanC, double sinLat) { return meanC - 28.0 * 0.5 * (3 * sinLat * sinLat - 1); }

        /// <summary>Lapse rate, K per m: Earth's standard 6.5 K/km scaled by gravity (the dry adiabat g/cp scales with g; that the
        /// mean lapse does too is a modelling assumption).</summary>
        public static double LapseKPerM(double gRel) { return 0.0065 * Math.Max(0.01, gRel); }

        /// <summary>Half the year's temperature swing: about 8-16 C x sin(lat) (North et al. 1981; larger over land). GAMEPLAY:
        /// the middle, 12 C.</summary>
        public static double SeasonHalfC(double sinLat, double ampC) { return ampC * Math.Abs(sinLat); }
        // 0.10.2 (recovered): the warm month's rise over the mean for continentality k (0-100), the inverse of Conrad's index
        // (k = 1.7 A / sin(lat) - 20.4, A the annual range): half of A.
        public static double ContinentalHalfC(double sinLat, double k) { return (k + 20.4) * Math.Abs(sinLat) / 1.7 / 2.0; }

        // ---- precipitation ---------------------------------------------------------------------------------------------
        /// <summary>Zonal-mean precipitation, m a year, by latitude: the general circulation's wet tropics, dry subtropics,
        /// wet storm tracks and dry poles (GPCP; global mean 2.69 mm/day = 0.98 m/yr). The band values are read from the
        /// GPCP zonal-mean figure (UNCONFIRMED to the millimetre): 2.1 m at the equator, 0.65 m at 25 deg, 1.1 m at 45-50
        /// deg, 0.15 m at the poles.</summary>
        public static double ZonalPrecipM(double latDeg)
        {
            double a = Math.Abs(latDeg);
            double[] L = { 0, 10, 20, 25, 30, 40, 47, 55, 65, 75, 90 };
            double[] P = { 2.10, 1.75, 0.95, 0.65, 0.70, 0.95, 1.10, 0.95, 0.55, 0.25, 0.15 };
            for (int i = 1; i < L.Length; i++) if (a <= L[i]) { double t = (a - L[i - 1]) / (L[i] - L[i - 1]); return P[i - 1] + t * (P[i] - P[i - 1]); }
            return P[P.Length - 1];
        }
        /// <summary>Rain or snow: half falls as snow at 1.0 C (Jennings et al. 2018, Nature Comms, Northern Hemisphere).</summary>
        public const double RainSnowC = 1.0;

        // ---- evaporation -----------------------------------------------------------------------------------------------
        /// <summary>Top-of-atmosphere radiation, MJ/m^2/day, at a latitude on a day of the year (FAO-56, eq. 21-25).</summary>
        public static double Ra(double latRad, int day)
        {
            double dr = 1 + 0.033 * Math.Cos(2 * Math.PI * day / 365), dec = 0.409 * Math.Sin(2 * Math.PI * day / 365 - 1.39);
            double x = -Math.Tan(latRad) * Math.Tan(dec), ws = x >= 1 ? 0 : x <= -1 ? Math.PI : Math.Acos(x);
            double r = 24 * 60 / Math.PI * 0.0820 * dr * (ws * Math.Sin(latRad) * Math.Sin(dec) + Math.Cos(latRad) * Math.Cos(dec) * Math.Sin(ws));
            return Math.Max(0, r);
        }
        /// <summary>The year's mean of Ra (12 mid-month days).</summary>
        public static double RaYear(double latRad) { double s = 0; for (int m = 0; m < 12; m++) s += Ra(latRad, 15 + 30 * m); return s / 12; }

        /// <summary>Reference evaporation, m a year: Hargreaves (FAO-56 eq. 52), ET0 = 0.0023 (T + 17.8) dT^0.5 Ra x 0.408
        /// mm/day, the FAO's method when only temperature is known. dT is the day's temperature range.</summary>
        public static double HargreavesM(double tC, double dayRangeC, double raMJ)
        {
            if (tC <= -17.8) return 0;
            return Math.Max(0, 0.0023 * (tC + 17.8) * Math.Sqrt(Math.Max(0, dayRangeC)) * raMJ * 0.408) * 365.25 / 1000;
        }

        // ---- runoff ----------------------------------------------------------------------------------------------------
        /// <summary>What the land gives back to the air as a share of precipitation: Fu's form of Budyko's curve,
        /// E/P = 1 + phi - (1 + phi^w)^(1/w), phi = PET/P; w = 2.6 reproduces Budyko's own curve (Zhang et al. 2004).</summary>
        public static double FuEvapShare(double pet, double p, double w)
        {
            if (p <= 0) return 1;
            double phi = Math.Max(0, pet) / p;
            return Math.Max(0, Math.Min(1, 1 + phi - Math.Pow(1 + Math.Pow(phi, w), 1 / w)));
        }

        // ---- liquid methane (NIST Chemistry WebBook, methane: phase data and saturation tables) ----------------------------
        public const double MethaneMeltK = 90.67;          // triple point 90.67 K, 0.1169 bar; melting barely moves with pressure
        public const double MethaneTripleBar = 0.1169;
        public const double MethaneDensity = 447;          // kg/m^3 of the liquid at 94 K, Titan's surface (NIST: 451.5 at 90.7 K, 438.8 at 100 K)

        /// <summary>Methane's boiling point at a pressure, K: Antoine, log10 P[bar] = 3.9895 - 443.028 / (T - 0.49)
        /// (Prydz and Goodwin 1972, 90.99-189.99 K; 111.7 K at 1 atm).</summary>
        public static double MethaneBoilK(double pa)
        {
            double bar = pa / 1e5; if (bar <= MethaneTripleBar) return MethaneMeltK;
            return Math.Min(190.6, 443.028 / (3.9895 - Math.Log10(bar)) + 0.49);   // 190.6 K: the critical point
        }
        /// <summary>GAMEPLAY: where methane is the liquid, its evaporation follows water's at the same place in the liquid's
        /// range (a corresponding-states rule: melting -> 0 C, boiling -> 100 C), so one cycle drives both liquids.</summary>
        public static double MethaneEquivalentC(double tK, double pa)
        {
            double b = MethaneBoilK(pa); return (tK - MethaneMeltK) / Math.Max(1e-6, b - MethaneMeltK) * 100;
        }

        // ---- aridity (UNEP 1992: AI = P / PET) ---------------------------------------------------------------------------
        public const double AiArid = 0.20, AiSemiArid = 0.50, AiHumid = 0.65;
    }
}
