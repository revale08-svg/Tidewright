// HOPELESS WORLDS SHARED SOURCE: compiled into BOTH Hopeless Hydro and Hopeless Water, and kept byte-identical in both trees
// (Hydro's src/worlds is the master). Namespace HopelessWorlds.
// 2026-10-29 GRIDS FROZEN IN ARE MADE STATIC (owner: "grids that are frozen in when water becomes frozen need to be switched to static
// status to avoid a clang issue"). A ship floating in a lake when it freezes has the ice round its hull: Water's voxel crust (3 m deep,
// a pocket left round the grid) or Hydro's solid slabs (the ice's thickness, at its top). A dynamic grid wedged in solid voxels or boxes
// is pushed every physics step -- the "clang" (the grid shakes, gains speed, is thrown or breaks). Real ships frozen in are held
// fast ("beset"); here they become static (a station) while the ice holds them, and a ship again when it lets go.
//   - FROZEN IN (game-free, InIce): part of the hull is inside the crust -- its lowest point more than Contact (0.3 m) under the ice's
//     top and its highest point over the crust's bottom -- and it is still (under MaxSpeed, 0.5 m/s: a ship driven into the ice edge is
//     not seized as it moves). A grid resting ON the ice (its lowest point within Contact of the top) is not frozen in: Gold's load.
//   - THE WHOLE GROUP (grids joined by rotors, pistons, connectors) is made static together, else the joints tear.
//   - LET GO (Thaw): when the ice there is gone (melted: no walkable ice and no crust left), the plugin converts back only the grids it
//     made static itself (kept in the world's folder, Prefix + ".frozengrids"); a station the player made stays a station.
//   - THE PLAYER DECIDES: a grid of ours the player turns back into a ship (the terminal's "Convert to ship") is released and not seized
//     again until the ice it was in has melted.
//   - Single player: ConvertToStatic / OnConvertToDynamic (what the server does). Multiplayer: ONLY THE SERVER decides (Net.Authority;
//     2026-10-29, the Torch test): it uses the game's own requests (RequestConversionToStation / RequestConversionToShip), which run on
//     the server and are sent to every player by the game. A player's plugin never converts a grid.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Sandbox.Game.Entities;
using VRage.Game.ModAPI;

namespace HopelessWorlds
{
    internal sealed class FrozenGrids
    {
        internal const double Contact = 0.3, MaxSpeed = 0.5;

        /// <summary>Game-free: is a grid frozen into the ice? lowest/highest: its lowest and highest points' radii (m from the planet's
        /// centre), iceTop/iceBottom: the crust's top and bottom radii there, speed: its speed (m/s).</summary>
        internal static bool InIce(double lowest, double highest, double iceTop, double iceBottom, double speed)
        {
            return speed < MaxSpeed && lowest < iceTop - Contact && highest > iceBottom && lowest < iceTop;
        }

        /// <summary>Game: a grid's lowest and highest points' radii from a planet's centre (its world box along the up there) and its speed.</summary>
        internal static void Extent(IMyCubeGrid g, VRageMath.Vector3D centre, out double lowest, out double highest, out double speed)
        {
            var box = g.WorldAABB; var up = VRageMath.Vector3D.Normalize(box.Center - centre);
            double ext = Math.Abs(box.HalfExtents.X * up.X) + Math.Abs(box.HalfExtents.Y * up.Y) + Math.Abs(box.HalfExtents.Z * up.Z), rc = (box.Center - centre).Length();
            lowest = rc - ext; highest = rc + ext;
            speed = g.Physics != null ? g.Physics.LinearVelocity.Length() : 0;
        }

        readonly string _what;                                          // the plugin, for the log
        readonly HashSet<long> _ours = new HashSet<long>(), _released = new HashSet<long>();
        bool _dirty; double _dirtyAt; string _file; bool _read;
        internal long Frozen, Thawed, Released, Failed;
        internal FrozenGrids(string what) { _what = what; }
        internal int Count { get { return _ours.Count; } }
        internal bool Ours(long id) { return _ours.Contains(id); }
        internal bool WasReleased(long id) { return _released.Contains(id); }

        static readonly List<IMyCubeGrid> _group = new List<IMyCubeGrid>();
        static void Group(IMyCubeGrid g)
        {
            _group.Clear();
            try { g.GetGridGroup(VRage.Game.ModAPI.GridLinkTypeEnum.Physical).GetGrids(_group); } catch (Exception) { }
            if (_group.Count == 0) _group.Add(g);
        }
        static bool Multiplayer { get { return Net.Multiplayer; } }

        /// <summary>Game thread: the grid (and its group) frozen in -- made static, remembered as ours.</summary>
        internal void Freeze(IMyCubeGrid g, string why)
        {
            if (g == null || g.MarkedForClose || _released.Contains(g.EntityId) || !Net.Authority) return;
            Group(g); int n = 0;
            foreach (var x in _group)
            {
                var mg = x as MyCubeGrid; if (mg == null || mg.IsStatic) continue;
                try
                {
                    if (Multiplayer) mg.RequestConversionToStation(); else mg.ConvertToStatic();
                    _ours.Add(mg.EntityId); n++;
                }
                catch (Exception ex) { Failed++; WLog.Line(_what + " frozen grids: could not make '" + mg.DisplayName + "' static -- " + ex.Message); }
            }
            if (n == 0) return;
            Frozen += n; _dirty = true;
            WLog.Line(_what + " frozen grids: FROZEN IN -- '" + g.DisplayName + "' and " + (n - 1) + " joined grid(s) made static (" + why + ")");
        }

        /// <summary>Game thread: the ice let it go -- our grids of the group made ships again.</summary>
        internal void Thaw(IMyCubeGrid g, string why)
        {
            if (g == null || !Net.Authority) return;
            Group(g); int n = 0;
            foreach (var x in _group)
            {
                var mg = x as MyCubeGrid; if (mg == null || !_ours.Contains(mg.EntityId)) continue;
                try
                {
                    if (mg.IsStatic) { if (Multiplayer) mg.RequestConversionToShip(null); else mg.OnConvertToDynamic(); }
                    _ours.Remove(mg.EntityId); n++;
                }
                catch (Exception ex) { Failed++; WLog.Line(_what + " frozen grids: could not make '" + mg.DisplayName + "' a ship again -- " + ex.Message); }
            }
            if (n == 0) return;
            Thawed += n; _dirty = true;
            WLog.Line(_what + " frozen grids: LET GO -- '" + g.DisplayName + "' and " + (n - 1) + " joined grid(s) are ships again (" + why + ")");
        }

        /// <summary>Game thread: a grid of ours the player made a ship himself: released, not seized again until its ice melts.</summary>
        internal void Release(IMyCubeGrid g)
        {
            if (g == null || !Net.Authority || !_ours.Remove(g.EntityId)) return;
            _released.Add(g.EntityId); Released++; _dirty = true;
            WLog.Line(_what + " frozen grids: '" + g.DisplayName + "' was made a ship by the player -- released (not seized again until the ice melts)");
        }
        /// <summary>The ice it was released from has melted: it may be seized again next winter.</summary>
        internal void Unrelease(long id) { if (_released.Remove(id)) _dirty = true; }

        internal void TestAdd(long id, bool released) { if (released) _released.Add(id); else _ours.Add(id); _dirty = true; }   // test only (SeasonCheck)
        internal void Clear() { _ours.Clear(); _released.Clear(); _dirty = false; _read = false; }

        internal string Describe()
        {
            return "frozen-in grids: " + _ours.Count + " held static (" + Frozen + " frozen in, " + Thawed + " let go, " + Released + " released by the player" + (Failed > 0 ? ", " + Failed + " FAILED" : "") + ")";
        }

        // ------------------------------------------------------------------ the world's file

        /// <summary>Game thread, every second: read once a world, written a few seconds after a change.</summary>
        internal void Tick(string worldFolder, double now)
        {
            if (!Net.Authority) return;                                     // the server's file, not a player's
            string file = string.IsNullOrEmpty(worldFolder) ? null : Path.Combine(worldFolder, WLog.Prefix + ".frozengrids");
            if (!_read || file != _file) { _file = file; _read = true; Load(file); }
            if (!_dirty) { _dirtyAt = now; return; }
            if (now - _dirtyAt < 5 || file == null) return;
            var sb = new StringBuilder("# " + WLog.Prefix + ": grids it made static because they froze into the ice (entity id; R: released by the player)\n");
            foreach (var id in _ours) sb.Append(id).Append('\n');
            foreach (var id in _released) sb.Append('R').Append(id).Append('\n');
            try { File.WriteAllText(file, sb.ToString()); _dirty = false; } catch (Exception ex) { WLog.Line(_what + " frozen grids: could not write " + file + " -- " + ex.Message); }
            _dirtyAt = now;
        }

        void Load(string file)
        {
            _ours.Clear(); _released.Clear();
            if (file == null || !File.Exists(file)) return;
            foreach (var line in File.ReadAllLines(file))
            {
                if (line.Length == 0 || line[0] == '#') continue;
                long id;
                if (line[0] == 'R') { if (long.TryParse(line.Substring(1), out id)) _released.Add(id); }
                else if (long.TryParse(line, out id)) _ours.Add(id);
            }
            WLog.Line(_what + " frozen grids: " + _ours.Count + " held static, " + _released.Count + " released, read from " + file);
        }
    }
}
