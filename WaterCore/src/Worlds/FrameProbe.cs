// HOPELESS WORLDS SHARED SOURCE: compiled into BOTH Hopeless Hydro and Hopeless Water, kept byte-identical (Hydro's src/worlds is the
// master; ./sync-worlds.sh push <water dir>).
//
// 2026-10-26 THE FRAME PROBE (owner: "something is killing my sim time again", then "you shouldnt need to run a full water sim to see what
// function is causing my problem"). The ANAL probe times plugin Update and Harmony patches, but not a session component's Draw, and the
// 12:29 and 13:19 sessions ran the game thread at ~160 ms a tick (sim 0.08-0.12) with every hooked method under 1 ms. So each plugin times
// its own game-thread entry points here, section by section, and the gap between two of its updates (the whole game tick), and logs one
// line every 10 s of real time: where the tick went, and how much of it was this plugin.
using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace HopelessWorlds
{
    internal static class FrameProbe
    {
        static readonly Stopwatch _clock = Stopwatch.StartNew();
        static readonly Dictionary<string, double[]> _sections = new Dictionary<string, double[]>();   // total ms, worst ms, calls, bytes allocated (-1 none)
        static readonly List<string> _order = new List<string>();
        static double _lastTick = -1, _tickSum, _tickWorst, _nextLog = 10000; static int _ticks;
        internal static string Name = "?";
        internal static string Last = "no report yet";

        internal static long Now() { return _clock.ElapsedTicks; }

        // 2026-11-02 ALLOCATION, per section, on the calling thread only (GC.GetAllocatedBytesForCurrentThread, found by reflection: a
        // runtime without it reports no bytes, it does not break). ANAL Probe's "Alloc KB" counts every thread during a call, so it could
        // not say which of our sections makes garbage; this can. -1 when the runtime has no per-thread counter.
        static readonly Func<long> _alloc = MakeAlloc();
        static Func<long> MakeAlloc()
        {
            try
            {
                var m = typeof(GC).GetMethod("GetAllocatedBytesForCurrentThread", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
                if (m == null) return null;
                var f = (Func<long>)Delegate.CreateDelegate(typeof(Func<long>), m);
                f();
                return f;
            }
            catch { return null; }
        }
        internal static long Alloc() { return _alloc != null ? _alloc() : -1; }

        /// <summary>Add the time since t0 and the bytes allocated on this thread since a0 (from Alloc) to a section.</summary>
        internal static void Add(string section, long t0, long a0)
        {
            Add(section, t0);
            if (a0 < 0 || _alloc == null) return;
            double[] s = _sections[section];
            if (s[3] < 0) s[3] = 0;
            s[3] += _alloc() - a0;
        }

        /// <summary>Add the time since t0 (from Now) to a section.</summary>
        internal static void Add(string section, long t0)
        {
            double ms = (_clock.ElapsedTicks - t0) * 1000.0 / Stopwatch.Frequency;
            double[] s;
            if (!_sections.TryGetValue(section, out s)) { s = new double[] { 0, 0, 0, -1 }; _sections[section] = s; _order.Add(section); }
            s[0] += ms; if (ms > s[1]) s[1] = ms; s[2]++;
        }

        /// <summary>Once a game tick, at the start of the plugin's update: the whole tick since the last one; the report every 10 s.</summary>
        internal static void Tick()
        {
            double now = _clock.Elapsed.TotalMilliseconds;
            if (_lastTick >= 0) { double d = now - _lastTick; _tickSum += d; if (d > _tickWorst) _tickWorst = d; _ticks++; }
            _lastTick = now;
            if (now < _nextLog) return;
            _nextLog = now + 10000;
            if (_ticks == 0) return;
            var sb = new System.Text.StringBuilder();
            double ours = 0;
            foreach (var k in _order) ours += _sections[k][0];
            sb.Append("FRAME PROBE (" + Name + "): game tick " + (_tickSum / _ticks).ToString("0.0") + " ms avg, worst " + _tickWorst.ToString("0") + " ms, over " + _ticks + " ticks; this plugin "
                + (ours / _ticks).ToString("0.00") + " ms a tick --");
            foreach (var k in _order)
            {
                var s = _sections[k];
                sb.Append(" " + k + " " + (s[0] / _ticks).ToString("0.00") + " (worst " + s[1].ToString("0.0") + ", " + s[2] + "x" + (s[3] >= 0 ? ", " + (s[3] / 1024.0 / _ticks).ToString("0.0") + " KB a tick" : "") + ");");
                s[0] = 0; s[1] = 0; s[2] = 0; if (s[3] > 0) s[3] = 0;
            }
            Last = sb.ToString();
            WLog.Line(Last);
            _tickSum = 0; _tickWorst = 0; _ticks = 0;
        }
    }
}
