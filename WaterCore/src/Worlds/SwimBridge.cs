// 2026-10-30 THE SWIM STATE, FOR THE ANIMATIONS. Owner: "the swimming animation doesnt fire when you are in the water."
// Water and Hydro each decide, every character step, whether a character is in the water (Swim.Evaluate). That answer was private
// to each plugin, so nothing told the animation controller: the Hopeless Astronaut swim states are entered only by named triggers
// (swim_start, swim_move, swim_hold, hop_swim_up, hop_swim_down, swim_stop), and only a plugin can send them.
//
// Each plugin now writes its answer into ONE table per plugin, kept in the AppDomain's data under "HopelessWorlds.Swim/1/<source>"
// (source "Water" or "Hydro"). The table is a ConcurrentDictionary<long, double[]> keyed by the character's entity id: only .NET's own
// types, so the reader (the Hopeless Astronaut plugin) needs neither plugin's assembly and neither plugin needs it. Two tables, not
// one: where only one of the two plugins has water, a shared row would flip between "in" and "out" every step.
//
// Row layout (Version 1) -- the reader must check Row.Length >= Fields:
//   0 time      ms, Stopwatch.GetTimestamp clock (one clock for every assembly in the process)
//   1 inWater   1 or 0 (the swimmer's own answer: feet under the moving surface)
//   2 submerged fraction of the body's volume under water, 0..1
//   3 feetDepth m under the surface (negative: above)
//   4 eyeDepth  m under the surface at the eyes
//   5 vUp       m/s along the water's up
//   6 vAcross   m/s across it
//   7 moveLen   0..1, the player's horizontal move keys (W/A/S/D) as a length
//   8 moveUp    -1..1, the player's up/down keys (Space +, C -)
//   9 supported 1 if standing on something
//  10 jetpack   1 if the jetpack is on
//  11 cruise    m/s, the pace W holds in the suit as it is (2026-10-30; rows may be 11 long from an older plugin: check Length)
//  12 sprint    m/s, the pace W + Shift holds
using System;
using System.Collections.Concurrent;
using System.Diagnostics;

namespace HopelessWorlds
{
    public static class SwimBridge
    {
        public const string KeyPrefix = "HopelessWorlds.Swim/1/";
        public const int Fields = 13;
        public static int Published;   // rows written by this plugin (for its status line)

        static ConcurrentDictionary<long, double[]> _table;
        static string _source;

        /// <summary>The table every reader shares for this source, created on first use.</summary>
        static ConcurrentDictionary<long, double[]> Table(string source)
        {
            if (_table != null && _source == source) return _table;
            string key = KeyPrefix + source;
            lock (typeof(AppDomain))
            {
                var t = AppDomain.CurrentDomain.GetData(key) as ConcurrentDictionary<long, double[]>;
                if (t == null) { t = new ConcurrentDictionary<long, double[]>(); AppDomain.CurrentDomain.SetData(key, t); }
                _table = t; _source = source;
                return t;
            }
        }

        public static double NowMs() { return Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency; }

        /// <summary>Write one character's swim state (called from the character step; never throws).</summary>
        public static void Publish(string source, long entityId, bool inWater, float submerged, float feetDepth, float eyeDepth,
                                   float vUp, float vAcross, float moveLen, float moveUp, bool supported, bool jetpack, float cruise = 0, float sprint = 0)
        {
            try
            {
                var row = new double[Fields];
                row[0] = NowMs(); row[1] = inWater ? 1 : 0; row[2] = submerged; row[3] = feetDepth; row[4] = eyeDepth;
                row[5] = vUp; row[6] = vAcross; row[7] = moveLen; row[8] = moveUp; row[9] = supported ? 1 : 0; row[10] = jetpack ? 1 : 0; row[11] = cruise; row[12] = sprint;
                Table(source)[entityId] = row;   // a new array each time: a reader never sees a half-written row
                Published++;
            }
            catch (Exception) { }
        }

        /// <summary>Forget a character (session end).</summary>
        public static void Clear(string source)
        {
            try { Table(source).Clear(); } catch (Exception) { }
        }
    }
}
