// HOPELESS WORLDS SHARED SOURCE: compiled into BOTH Hopeless Hydro and Hopeless Water, and kept byte-identical in both trees
// (Hydro's src/worlds is the master). Namespace HopelessWorlds.
// 2026-10-29 THE SEASONS, OUR OWN (owner: "We won't be using hopeless volumetrics for the seasons. This needs to be part of the water and
// hydro plugins themselves"). A year of air temperature at a place from its climate's annual mean (the manifest) and its latitude, and
// the lake ice that year grows and melts -- a pure function of the world's own clock, so it needs no saving, is the same in both plugins,
// and the same on every machine (multiplayer).
//   - THE CALENDAR: 2026-10-29 (owner: "The year for seasons needs dropped to 96 real hours"): a year is 96 hours of the world's
//     elapsed game time (it is in the save; it runs while the world is played), so a season day is 96 h / 365 = 947 s (15.8 minutes),
//     not the sun's cycle. 365 days with real month lengths, day 0 is 1 January (ten days after the northern winter solstice:
//     Volumetrics' 2026-10-25 new year). The ice still follows a real year's physics day by day (Ashton, Bilello per season day): the
//     whole year's ice, compressed into 96 hours.
//   - THE ANNUAL CYCLE: a sinusoid that lags the sun. The heat equation's eighth of a cycle (46 days, Volumetrics' choice) put
//     Minneapolis's ice-out on 27 April -- Lake Minnetonka's median is 13 April (CBS Minnesota, 2026) -- MEASURED (test, 2026-10-29) two weeks
//     late. NOAA NCEI's "warmest day of the year" normals put it in mid to late July over the interior US: here 30 days after the
//     solstice, 21 July (the coldest 20 January) -- the south opposed. Then Minneapolis (mean 7.8 C): ice-in 26 November, ice-out
//     13 April, 68 cm at the most (test/SeasonCheck).
//     Half its range from the latitude, least squares to NOAA NCEI 1991-2020 normals (January and July means, the mid of the average
//     high and low; currentresults.com's tables of them, read 2026-10-29): Miami 25.8 N 4.4 C, Kansas City 39.1 N 13.6, Chicago 41.9 N
//     13.9, Minneapolis 44.9 N 16.0, Fairbanks 64.8 N 19.7 -- here 1 + 23 |sin lat|^1.6: 7.1, 12.0, 13.1, 14.2, 20.6 (Miami, on the
//     sea, swings less than an inland lake would); the south opposed.
//   - THE ICE: Ashton's growth and Bilello's melt (IceModel.Step) day by day from the warmest day of the cycle (open water then, unless
//     the place is frozen all year: then two cycles, the second kept).
//   - THE STAGES (MN DNR "ice safety"; WI DNR; US Army CRREL "Ice Engineering"): NEW -- the first weeks after freeze-up, clear black
//     ice with little snow on it; WINTER -- snow patches, white ice, refrozen cracks; SPRING -- once the air is over freezing and the ice
//     thins, it CANDLES: it rots along its crystals' boundaries into vertical columns, grey and wet, and holds far less than its
//     thickness says (CRREL: candled ice may hold under half; the DNRs: "white ice is only half as strong", "ice weakens rapidly in
//     spring") -- here its load falls to 40 % as it rots; OPEN -- out.
using System;
using System.Collections.Generic;

namespace HopelessWorlds
{
    internal static class IceSeason
    {
        internal const double YearDays = 365, WarmestNorth = 202;                 // day 202: 21 July
        internal const int Open = 0, New = 1, Winter = 2, Spring = 3;
        internal const double YearSeconds = 96 * 3600.0;                         // 2026-10-29 owner: a year in 96 real hours of play
        internal const double DaySeconds = YearSeconds / YearDays;              // a season day: 946.8 s
        internal static readonly string[] StageNames = { "open water", "new black ice", "winter ice", "candled spring ice" };
        internal const double NewDays = 21, CandledHold = 0.4;

        /// <summary>Half the annual range of the air, C, at a latitude (radians).</summary>
        internal static double HalfRange(double lat) { return 1 + 23 * Math.Pow(Math.Abs(Math.Sin(lat)), 1.6); }

        /// <summary>The air's offset from its annual mean, C, on day (fractional, from 1 January) at a latitude: warmest on 21 July in the
        /// north, 20 January in the south.</summary>
        internal static double Offset(double lat, double day)
        {
            double warm = lat >= 0 ? WarmestNorth : WarmestNorth - YearDays / 2;
            return HalfRange(lat) * Math.Cos(2 * Math.PI * (day - warm) / YearDays);
        }

        /// <summary>The day of the year (0..365) from the world's elapsed game time (s): YearSeconds a year.</summary>
        internal static double DayOfYear(double elapsed) { return DayOfYear(elapsed, DaySeconds); }
        /// <summary>The day of the year from elapsed seconds and the length of a day in seconds (DaySeconds for the seasons).</summary>
        internal static double DayOfYear(double elapsed, double dayLen)
        {
            double d = elapsed / Math.Max(60, dayLen);
            d %= YearDays; if (d < 0) d += YearDays;
            return d;
        }

        /// <summary>The place's lake ice on a day: thickness (m), its stage, and how far it has rotted (0..1, spring only).</summary>
        internal struct State { public double H, Rot, AirC, DaysFrozen; public int Stage; }

        sealed class Year { public float[] H, Rot, Frozen; }
        static readonly Dictionary<long, Year> _years = new Dictionary<long, Year>();
        internal static int Cached { get { lock (_years) return _years.Count; } }

        /// <summary>Game-free: the ice on a day (fractional, day of the year) at a place whose annual mean air is meanC, at latitude lat
        /// (radians), over water freezing at tf, depth deep. The year is made once (365 days of Ashton and Bilello) for each mean (0.25 C),
        /// latitude (0.5 degree), freezing point and depth (0.25 m to 3), then read.</summary>
        internal static State At(double meanC, double lat, double day, double tf, double depth)
        {
            var s = new State();
            int mq = (int)Math.Round(meanC * 4), lq = (int)Math.Round(lat * 180 / Math.PI * 2), tq = (int)Math.Round(tf * 4);
            int dq = (int)Math.Round(Math.Min(depth, IceModel.MaxThick) * 4);
            long key = ((long)(mq & 0xFFFF) << 40) | ((long)(lq & 0xFFF) << 28) | ((long)(tq & 0xFFF) << 16) | (long)(dq & 0xFFFF);
            Year y;
            lock (_years)
            {
                if (!_years.TryGetValue(key, out y))
                {
                    if (_years.Count > 4000) _years.Clear();
                    y = Make(mq / 4.0, lq / 2.0 * Math.PI / 180, tq / 4.0, Math.Max(0.05, dq / 4.0)); _years[key] = y;
                }
            }
            double d = day % YearDays; if (d < 0) d += YearDays;
            int i0 = (int)Math.Floor(d), i1 = (i0 + 1) % (int)YearDays; double f = d - i0;
            s.H = y.H[i0] + (y.H[i1] - y.H[i0]) * f;
            s.Rot = y.Rot[i0] + (y.Rot[i1] - y.Rot[i0]) * f;
            s.DaysFrozen = y.Frozen[i0] + (y.H[i1] > 0 && y.H[i0] > 0 ? f : 0);
            s.AirC = meanC + Offset(lat, d);
            s.Stage = s.H < IceModel.MinShow ? Open : s.Rot > 0 ? Spring : s.DaysFrozen < NewDays ? New : Winter;
            return s;
        }

        /// <summary>Game-free: a liquid's season of ice (IceLook.Cover's rules: methane keeps none -- its solid sinks; the sea freezes at
        /// -1.92 C where it is salt): open water (the default State) where it floats none.</summary>
        internal static State Cover(byte kind, bool salt, double meanC, double lat, double day, double depth)
        {
            if (!IceModel.Enabled || double.IsNaN(meanC) || double.IsNaN(day)) return new State();
            var L = Liquids.Of(kind); if (!L.FloatingIce) return new State();
            return At(meanC, lat, day, salt ? IceModel.SeaFreeze : L.FreezeC, Math.Max(0.1, depth));
        }

        /// <summary>The latitude (radians) of a planet-frame direction: the planets' north is +Y (the manifests' climate grid's rule).</summary>
        internal static double Lat(double upY) { return Math.Asin(Math.Max(-1, Math.Min(1, upY))); }

        /// <summary>Game-free: Gold's load on ice h m thick that has rotted rot (0..1): CandledHold of it when fully rotted.</summary>
        internal static double Capacity(double h, double rot) { return IceModel.Capacity(h) * (1 - (1 - CandledHold) * Math.Max(0, Math.Min(1, rot))); }

        static Year Make(double meanC, double lat, double tf, double depth)
        {
            int n = (int)YearDays; var y = new Year { H = new float[n], Rot = new float[n], Frozen = new float[n] };
            double warm = lat >= 0 ? WarmestNorth : WarmestNorth - YearDays / 2;
            int start = ((int)Math.Round(warm) % n + n) % n;
            double A = HalfRange(lat);                                           // (once: the year's days below only add the cosine)
            bool always = meanC + A < tf;                       // frozen all year: two cycles, the second kept
            double h = always ? IceModel.Initial(meanC, tf, depth) : 0, peak = h, frozen = always ? NewDays : 0;
            for (int pass = 0; pass < (always ? 2 : 1); pass++)
                for (int k = 0; k < n; k++)
                {
                    int dayI = (start + k) % n;
                    double ta = meanC + A * Math.Cos(2 * Math.PI * (dayI + 0.5 - warm) / YearDays);   // = meanC + Offset(lat, dayI + 0.5)
                    double h1 = IceModel.Step(h, ta, tf, 1.0, 0, depth);
                    if (h1 < IceModel.MinShow) { h1 = 0; peak = 0; frozen = 0; }
                    else { frozen = h > 0 ? frozen + 1 : 0; }
                    bool melting = h1 > 0 && ta > tf && h1 < h;
                    if (h1 > peak && !melting) peak = h1;
                    double rot = melting || (h1 > 0 && h1 < peak - 1e-6 && ta > tf) ? Math.Min(1, 1 - h1 / Math.Max(peak, 1e-6) + 0.25) : 0;
                    if (h1 > 0 && ta <= tf && rot > 0) rot = 0;                      // a cold snap in spring: refrozen hard (it stays thin)
                    h = h1; y.H[dayI] = (float)h; y.Rot[dayI] = (float)rot; y.Frozen[dayI] = (float)frozen;
                }
            return y;
        }

        /// <summary>Game: the day of the year now (the world's elapsed game time, YearSeconds a year), NaN with no session.</summary>
        internal static double Today()
        {
            try
            {
                var ses = Sandbox.ModAPI.MyAPIGateway.Session; if (ses == null) return double.NaN;
                return DayOfYear(Net.WorldSeconds());                                // 2026-10-29: the server's clock on a player's plugin (Net)
            }
            catch (Exception) { return double.NaN; }
        }

        static readonly string[] Months = { "January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December" };
        static readonly int[] MonthDays = { 31, 28, 31, 30, 31, 30, 31, 31, 30, 31, 30, 31 };
        /// <summary>"14 July" for a day of the year (the calendar's months; the day floored first, so no two days share a name).</summary>
        internal static string Date(double day)
        {
            int d = (int)Math.Floor(day) % (int)YearDays; if (d < 0) d += (int)YearDays;
            int m = 0; while (d >= MonthDays[m]) { d -= MonthDays[m]; m++; }
            return (d + 1) + " " + Months[m];
        }
    }
}
