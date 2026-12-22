// 2026-10-29 HOLES IN THE ICE REFREEZE (owner: "All of them" -- the list's "refreezing holes: Stefan growth, persisted per world, weak new
// ice"). A hole drilled or broken through lake ice is open water again; in a cold spell it skins over within hours and thickens as any ice
// does (Ashton's growth from nothing, IceModel.Step, on the season's air -- IceSeason), and new ice in an old hole is thinner than the ice
// round it for the rest of the winter (MN DNR: "refrozen holes ... are weaker"; the ice there is only as old as the hole).
//   - A HOLE is a 1 m column of the planet (its point on the water's sphere, floored -- the same key from every window) and the game time it
//     opened. Found by VoxelIce: a column of a window laid before (some of our ice in it) whose crust's full voxels are gone; or made by a
//     load breaking through (VoxelIce.Load). When the game tells us the voxels changed (the storage's RangeChanged, not our writes), the
//     time of that change is the hole's time, not the time the window was looked at again.
//   - OPEN until its new ice is walkable (IceModel.Walkable, 10 cm): VoxelIce leaves it open. Then the crust comes back in thin, clear ice
//     (LakeIce.Thin), and a load there is held only by the new ice. Forgotten when the new ice is as thick as the lake's there.
//   - KEPT in the world's folder (Brand.Prefix + ".iceholes", written a few seconds after a change), read when the world loads: the game time
//     is in the save, so a hole opened yesterday has refrozen by the day's play since.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using VRageMath;
using HopelessWorlds;

namespace HopelessWater
{
    internal static class IceHoles
    {
        sealed class Hole { public double Opened, Mean, Lat, Tf; public Vector3D At = new Vector3D(double.NaN, 0, 0); public int CacheDay = int.MinValue; public double CacheH; }   // At: the column (planet-centred, 2026-10-29)
        static readonly Dictionary<long, Hole> _holes = new Dictionary<long, Hole>();
        static bool _dirty; static double _dirtyAt;
        internal static int Count { get { lock (_holes) return _holes.Count; } }
        internal static long Opened, Forgotten;
        /// <summary>2026-10-29 (Torch): bumped at every change -- the server sends the players its holes when it moves (WaterNet).</summary>
        internal static int Version;
        internal static string Note = "none";

        /// <summary>The key of the 1 m column through p (planet-centred, any radius) on a planet: its point on the sphere of radius level, floored.</summary>
        internal static long Key(long planet, Vector3D p, double level)
        {
            var q = Vector3D.Normalize(p) * level;
            ulong h = (ulong)(long)Math.Floor(q.X) * 73856093UL ^ (ulong)(long)Math.Floor(q.Y) * 19349663UL ^ (ulong)(long)Math.Floor(q.Z) * 83492791UL ^ (ulong)planet * 0x9E3779B97F4A7C15UL;
            h ^= h >> 33; h *= 0xff51afd7ed558ccdUL; h ^= h >> 33; h *= 0xc4ceb9fe1a85ec53UL; h ^= h >> 33;
            return (long)h;
        }

        /// <summary>Game-free: the new ice (m) in a hole opened at game time opened, now, the game's day dayLen, where the air's annual mean is
        /// mean (C), the latitude lat, the freezing point tf: Ashton day by day from nothing on the season's air (IceSeason.Offset).</summary>
        internal static double Regrow(double opened, double now, double dayLen, double mean, double lat, double tf)
        {
            double days = (now - opened) / Math.Max(60, dayLen); if (days <= 0) return 0;
            double d0 = IceSeason.DayOfYear(opened, dayLen), h = 0;
            for (double t = 0; t < days; t += 1)
            {
                double step = Math.Min(1, days - t);
                double ta = mean + IceSeason.Offset(lat, d0 + t + 0.5 * step);
                h = IceModel.Step(h, ta, tf, step, 0, IceModel.MaxThick);
            }
            return h;
        }

        /// <summary>A hole at key, opened at game time opened (kept if one is there).</summary>
        internal static void Open(long key, double opened, double mean, double lat, double tf) { Open(key, opened, mean, lat, tf, new Vector3D(double.NaN, 0, 0)); }
        /// <summary>at: the column's point (planet-centred) -- a player's plugin lays again only the windows round the holes that changed.</summary>
        internal static void Open(long key, double opened, double mean, double lat, double tf, Vector3D at)
        {
            lock (_holes)
            {
                if (_holes.ContainsKey(key)) return;
                _holes[key] = new Hole { Opened = opened, Mean = mean, Lat = lat, Tf = tf, At = at }; Opened++; _dirty = true; Version++;
            }
        }

        /// <summary>The new ice in the hole at key now (NaN: no hole there). Any thread.</summary>
        internal static double NewIce(long key, double now, double dayLen)
        {
            Hole h; lock (_holes) { if (!_holes.TryGetValue(key, out h)) return double.NaN; }
            int day = (int)Math.Floor(now / Math.Max(60, dayLen) * 20);                                // asked again each twentieth of a day
            if (h.CacheDay == day) return h.CacheH;
            double v = Regrow(h.Opened, now, dayLen, h.Mean, h.Lat, h.Tf);
            h.CacheH = v; h.CacheDay = day; return v;
        }

        /// <summary>The hole's new ice has caught the lake's: forgotten.</summary>
        internal static void Forget(long key) { lock (_holes) { if (_holes.Remove(key)) { Forgotten++; _dirty = true; Version++; } } }
        internal static void Clear() { lock (_holes) { _holes.Clear(); _dirty = false; } }

        // ------------------------------------------------------------------ the world's file

        internal static string FileIn(string worldFolder) { return string.IsNullOrEmpty(worldFolder) ? null : Path.Combine(worldFolder, Brand.Prefix + ".iceholes"); }

        // ------------------------------------------------------------------ 2026-10-29 the server's holes, sent to the players (WaterNet)

        /// <summary>Every hole as bytes: count, then key, opened, mean, lat, tf.</summary>
        internal static byte[] Snapshot()
        {
            lock (_holes)
            {
                var ms = new MemoryStream(); var w = new BinaryWriter(ms);
                w.Write(_holes.Count);
                foreach (var kv in _holes) { w.Write(kv.Key); w.Write(kv.Value.Opened); w.Write(kv.Value.Mean); w.Write(kv.Value.Lat); w.Write(kv.Value.Tf); w.Write(kv.Value.At.X); w.Write(kv.Value.At.Y); w.Write(kv.Value.At.Z); }
                w.Flush(); return ms.ToArray();
            }
        }
        /// <summary>A player's plugin: the server's holes replace its own (it keeps no file and finds none itself).</summary>
        internal static int ReplaceAll(byte[] b, int offset) { List<Vector3D> ch; return ReplaceAll(b, offset, out ch); }
        /// <summary>changed: the points of the holes added or gone (their windows are laid again).</summary>
        internal static int ReplaceAll(byte[] b, int offset, out List<Vector3D> changed)
        {
            var r = new BinaryReader(new MemoryStream(b, offset, b.Length - offset)); int n = r.ReadInt32();
            var all = new Dictionary<long, Hole>(); changed = new List<Vector3D>();
            for (int i = 0; i < n; i++) { long k = r.ReadInt64(); all[k] = new Hole { Opened = r.ReadDouble(), Mean = r.ReadDouble(), Lat = r.ReadDouble(), Tf = r.ReadDouble(), At = new Vector3D(r.ReadDouble(), r.ReadDouble(), r.ReadDouble()) }; }
            lock (_holes)
            {
                foreach (var kv in all) if (!_holes.ContainsKey(kv.Key)) changed.Add(kv.Value.At);
                foreach (var kv in _holes) if (!all.ContainsKey(kv.Key)) changed.Add(kv.Value.At);
                _holes.Clear(); foreach (var kv in all) _holes[kv.Key] = kv.Value; Version++;
            }
            Note = n + " hole(s) from the server";
            return n;
        }

        internal static void Load(string file)
        {
            if (!HopelessWorlds.Net.Authority) { Clear(); Note = "a player's plugin: the server's holes (none yet)"; return; }   // the server's file only
            Clear();
            if (file == null || !File.Exists(file)) { Note = "no holes kept in this world"; return; }
            int n = 0, bad = 0;
            foreach (var line in File.ReadAllLines(file))
            {
                if (line.Length == 0 || line[0] == '#') continue;
                var f = line.Split(' ');
                try
                {
                    var ci = System.Globalization.CultureInfo.InvariantCulture;
                    long k = long.Parse(f[0], ci); var h = new Hole { Opened = double.Parse(f[1], ci), Mean = double.Parse(f[2], ci), Lat = double.Parse(f[3], ci), Tf = double.Parse(f[4], ci) };
                    if (f.Length >= 8) h.At = new Vector3D(double.Parse(f[5], ci), double.Parse(f[6], ci), double.Parse(f[7], ci));
                    lock (_holes) _holes[k] = h; n++;
                }
                catch (Exception) { bad++; }
            }
            Note = n + " hole(s) read from the world" + (bad > 0 ? " (" + bad + " lines not read)" : "");
            Log.Line("ice holes: " + Note);
        }

        /// <summary>Game thread, every update: the file written a few seconds after the last change.</summary>
        internal static void Tick(string file, double now)
        {
            if (!HopelessWorlds.Net.Authority) return;
            if (!_dirty) { _dirtyAt = now; return; }
            if (now - _dirtyAt < 5 || file == null) return;
            var sb = new StringBuilder("# Hopeless Water: holes in the lake ice refreezing (key, game seconds opened, air mean C, latitude rad, freezing C)\n");
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            lock (_holes) { foreach (var kv in _holes) sb.Append(kv.Key.ToString(ci)).Append(' ').Append(kv.Value.Opened.ToString("R", ci)).Append(' ').Append(kv.Value.Mean.ToString("R", ci)).Append(' ').Append(kv.Value.Lat.ToString("R", ci)).Append(' ').Append(kv.Value.Tf.ToString("R", ci)).Append(' ').Append(kv.Value.At.X.ToString("R", ci)).Append(' ').Append(kv.Value.At.Y.ToString("R", ci)).Append(' ').Append(kv.Value.At.Z.ToString("R", ci)).Append('\n'); _dirty = false; }
            try { File.WriteAllText(file, sb.ToString()); } catch (Exception ex) { Log.Line("ice holes: could not write " + file + " -- " + ex.Message); }
            _dirtyAt = now;
        }
    }
}
