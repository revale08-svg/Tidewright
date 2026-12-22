// HOPELESS WORLDS SHARED SOURCE (Hydro's src/worlds is the master). 2026-10-30 THE SWIM PROBE (owner: "sounds like you need more
// probes"): event lines for the swimmer the player controls, written when something CHANGES, so a log shows what happened and when:
//   swim event: helmet shut -> sealed suit (neutral, 0.39/0.53 m/s)      swim event: Shift on/off
//   swim event: mode stroke -> hold                                      swim event: reached 90 % of the 1.20 m/s pace 1.4 s after the stroke began
//   swim event: stopped (under 0.1 m/s) 2.3 s after the stroke ended     swim event: dove / surfaced (eyes crossed the surface)
// Game-free: the caller passes the time and its log.
using System;

namespace HopelessWorlds
{
    internal sealed class SwimProbe
    {
        bool _have, _helmet, _sprint, _eyesUnder;
        string _mode;
        double _strokeAt = -1, _releasedAt = -1;
        bool _reached;
        public int Events;

        internal void Step(SwimIn i, SwimOut o, double t, Action<string> log)
        {
            if (log == null) return;
            bool eyesUnder = i.EyeDepth > 0;
            if (!_have)
            {
                _have = true; _helmet = i.HelmetClosed; _sprint = i.Sprint; _mode = o.Mode; _eyesUnder = eyesUnder;
                Say(log, "start: suit " + (i.HelmetClosed ? "SEALED (helmet shut)" : "soft (helmet open)") + ", mode " + o.Mode + ", paces W "
                    + SwimModel.Pace(i.HelmetClosed, false).ToString("0.00") + " / Shift " + SwimModel.Pace(i.HelmetClosed, true).ToString("0.00") + " m/s");
                return;
            }
            if (i.HelmetClosed != _helmet)
            {
                _helmet = i.HelmetClosed;
                Say(log, "helmet " + (_helmet ? "shut -> SEALED suit (neutral, no treading)" : "open -> soft suit (floats, treads)") + ", paces W "
                    + SwimModel.Pace(_helmet, false).ToString("0.00") + " / Shift " + SwimModel.Pace(_helmet, true).ToString("0.00") + " m/s");
            }
            if (i.Sprint != _sprint) { _sprint = i.Sprint; Say(log, "Shift " + (_sprint ? "held (sprint pace)" : "let go")); }
            if (eyesUnder != _eyesUnder) { _eyesUnder = eyesUnder; Say(log, eyesUnder ? "eyes went under the water" : "eyes came out of the water"); }
            bool stroking = o.Pace > 0;
            if (o.Mode != _mode)
            {
                Say(log, "mode " + _mode + " -> " + o.Mode + " at " + o.Speed.ToString("0.00") + " m/s");
                _mode = o.Mode;
            }
            if (stroking)
            {
                if (_strokeAt < 0) { _strokeAt = t; _reached = false; }
                _releasedAt = -1;
                if (!_reached && o.Speed >= 0.9f * o.Pace) { _reached = true; Say(log, "reached 90 % of the " + o.Pace.ToString("0.00") + " m/s pace " + (t - _strokeAt).ToString("0.0") + " s after the stroke began"); }
            }
            else
            {
                if (_strokeAt >= 0) { _strokeAt = -1; _releasedAt = t; }
                if (_releasedAt >= 0 && o.Speed < 0.1f) { Say(log, "stopped (under 0.1 m/s through the water) " + (t - _releasedAt).ToString("0.0") + " s after the stroke ended"); _releasedAt = -1; }
            }
        }

        void Say(Action<string> log, string s) { Events++; if (Events <= 2000) log("swim event: " + s); }
    }
}
