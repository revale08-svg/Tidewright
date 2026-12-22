// 2026-11-02 THE SEASON DEMO (owner: "add a chat command that could demo the full freeze and thaw cycle in a sped up frame"; he chose
// "warp the real clock" and "nearest lake only").
//
//   /water season demo [minutes]   the nearest lake (or sea tile) runs one whole year of OUR seasons (IceSeason: Ashton and Bilello's
//                                  ice through the year at that water's own climate, latitude and depth) in that many minutes (default 4,
//                                  1..60), starting from today. The real systems do the work: SeaIce lays the tile's cover for the
//                                  demo's day, VoxelIce writes and removes the real voxel ice, the stages (open water, new black ice,
//                                  winter ice, candled spring ice) change its look. A line on the screen once a second: the date, the
//                                  stage, the thickness, the air.
//   /water season stop             ends it now.            /water season    today's real date, and the demo if one runs.
//
// Only that one tile's date is warped; every other lake keeps the real date. At the end (or on stop) the tile is laid again for the real
// date on SeaIce.Live's next second, so the voxel ice goes back to what the season really holds. A save made during the demo holds the
// demo's ice; on the next load the same relay puts the real season back (the ice is a function of the date).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using Sandbox.ModAPI;
using VRageMath;
using HopelessWorlds;

namespace HopelessWater
{
    internal static class SeasonDemo
    {
        internal const double DefaultMinutes = 4, MinMinutes = 1, MaxMinutes = 60;
        static SheetLake _lake; static Site _site;
        static readonly Stopwatch _clock = new Stopwatch();
        static double _minutes, _startDay, _lastNote = -1; static int _lastStage = -1;
        internal static bool Active { get { return _lake != null; } }

        /// <summary>Game-free: the demo's day of the year after elapsed seconds of a demo of minutes starting on startDay; NaN when over.</summary>
        internal static double Day(double startDay, double minutes, double elapsedS)
        {
            double f = elapsedS / (Math.Max(MinMinutes, minutes) * 60);
            if (f >= 1) return double.NaN;
            double d = (startDay + f * IceSeason.YearDays) % IceSeason.YearDays;
            return d < 0 ? d + IceSeason.YearDays : d;
        }

        /// <summary>The date SeaIce lays a tile for: the demo's for the demo tile, the real one (today) for every other.</summary>
        internal static double DayFor(SheetLake L, double today)
        {
            if (_lake == null || !ReferenceEquals(L, _lake) || double.IsNaN(today)) return today;
            double d = Day(_startDay, _minutes, _clock.Elapsed.TotalSeconds);
            if (double.IsNaN(d)) { Finish("the year is over"); return today; }
            return d;
        }

        internal static string Command(string[] a, IEnumerable<Site> sites)
        {
            string sub = a.Length > 1 ? a[1].ToLowerInvariant() : "";
            if (sub == "stop") return Active ? Finish("stopped") : "no season demo is running";
            if (sub != "demo")
                return "seasons: today is " + (double.IsNaN(SeaIce.Today) ? "unknown (no session)" : IceSeason.Date(SeaIce.Today)) + " (a year is " + (IceSeason.YearSeconds / 3600).ToString("0") + " h of play)"
                     + (Active ? "; demo running on " + Name(_site) + ", " + IceSeason.Date(Day(_startDay, _minutes, _clock.Elapsed.TotalSeconds)) : "")
                     + " -- " + Brand.Command + " season demo [minutes] plays a whole year of ice on the nearest lake, " + Brand.Command + " season stop ends it";
            if (SeaIce.Off) return "ice is off (IceModel.Enabled)";
            if (double.IsNaN(SeaIce.Today)) return "no date yet (no session, or the sheet lakes have not run)";
            double minutes = DefaultMinutes;
            if (a.Length > 2 && (!double.TryParse(a[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out minutes) || minutes < MinMinutes || minutes > MaxMinutes))
                return "use: " + Brand.Command + " season demo [" + MinMinutes + ".." + MaxMinutes + " minutes]";
            Site best = null;
            foreach (var s in sites)
            {
                var L = s.Lake;
                if (L == null || L.Wet == null || L.MeanAt == null || !Liquids.Of(s.Liquid).FloatingIce) continue;
                if (best == null || s.Distance < best.Distance) best = s;
            }
            if (best == null) return "no lake near you that can freeze (sheet lakes with a climate, water that floats its ice)";
            if (Active) Finish("replaced by a new demo");
            _site = best; _lake = best.Lake; _minutes = minutes; _startDay = SeaIce.Today; _lastStage = -1; _lastNote = -1;
            _clock.Restart();
            string msg = "season demo: " + Name(best) + " (" + (best.Distance / 1000).ToString("0.0") + " km away) plays a whole year of ice in " + minutes.ToString("0.#")
                       + " min, from " + IceSeason.Date(_startDay) + " (" + (IceSeason.YearSeconds / (minutes * 60)).ToString("0") + "x speed); the rest of the planet keeps the real date";
            Log.Line(msg);
            return msg;
        }

        static string Name(Site s) { return s == null ? "?" : s.Body == -1 ? "the sea" : s.Body >= 0 ? "lake " + s.Body : s.Kind + " " + s.Id; }

        static string Finish(string why)
        {
            string msg = "season demo " + why + " on " + Name(_site) + " after " + _clock.Elapsed.TotalSeconds.ToString("0") + " s; the ice goes back to the real date ("
                       + (double.IsNaN(SeaIce.Today) ? "?" : IceSeason.Date(SeaIce.Today)) + ") within a second";
            _lake = null; _site = null; _clock.Stop();
            Log.Line(msg);
            try { MyAPIGateway.Utilities.ShowNotification(msg, 5000); } catch (Exception) { }
            return msg;
        }

        /// <summary>Once a frame while it runs (MovingSurface): the line on the screen (once a second) and the log line at each stage.</summary>
        internal static void Tick()
        {
            if (_lake == null) return;
            double t = _clock.Elapsed.TotalSeconds;
            double day = Day(_startDay, _minutes, t);
            if (double.IsNaN(day)) { Finish("the year is over"); return; }
            var L = _lake;
            double air = double.NaN, h = 0; int stage = 0;
            try
            {
                var up = L.Grid.Up;
                var c = IceSeason.Cover(L.IceKind, L.IceSalt, L.MeanAt(up), IceSeason.Lat(up.Y), day, Math.Max(0.1, L.MaxDepth));
                air = c.AirC; h = c.H; stage = c.Stage;
            }
            catch (Exception) { }
            if (stage != _lastStage)
            {
                _lastStage = stage;
                Log.Line("season demo: " + IceSeason.Date(day) + " -- " + IceSeason.StageNames[stage] + ", " + (h * 100).ToString("0.0") + " cm, air " + air.ToString("0.0") + " C (the tile drawn: "
                         + (double.IsNaN(L.IceLive) ? "-" : (L.IceLive * 100).ToString("0.0") + " cm") + ", " + L.IceCells + " iced cells)");
            }
            if (t - _lastNote < 1) return;
            _lastNote = t;
            string line = "Season demo  " + IceSeason.Date(day) + "  |  " + IceSeason.StageNames[stage] + "  |  ice " + (h * 100).ToString("0") + " cm  |  air " + air.ToString("0") + " C  |  "
                        + ((1 - t / (_minutes * 60)) * _minutes).ToString("0.0") + " min left";
            try { MyAPIGateway.Utilities.ShowNotification(line, 1050); } catch (Exception) { }
        }
    }
}
