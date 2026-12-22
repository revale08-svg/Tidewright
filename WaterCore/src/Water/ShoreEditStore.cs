using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using VRageMath;

namespace HopelessWater
{
    // Save-local sparse edit hints. Voxel content remains authoritative on every replay.
    internal static class ShoreEditStore
    {
        const int MaxBoxes = 2048;
        static readonly object _sync = new object();
        static readonly Dictionary<long, List<BoundingBoxI>> _boxes = new Dictionary<long, List<BoundingBoxI>>();
        static string _world;

        static string FileName()
        {
            string ocean = OceanConfig.FileName();
            return ocean == null ? null : Path.ChangeExtension(ocean, ".shore");
        }

        internal static void Load(long planetId)
        {
            string path = FileName();
            if (path == null) return;
            lock (_sync)
            {
                if (_world == path) return;
                _world = path;
                _boxes.Clear();
                try
                {
                    if (!File.Exists(path)) return;
                    foreach (string line in File.ReadAllLines(path))
                    {
                        string[] fields = line.Split(' ');
                        if (fields.Length != 7) continue;
                        long id; int[] b = new int[6];
                        if (!long.TryParse(fields[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out id)) continue;
                        bool valid = true;
                        for (int i = 0; i < 6; i++) valid &= int.TryParse(fields[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out b[i]);
                        if (!valid) continue;
                        List<BoundingBoxI> list;
                        if (!_boxes.TryGetValue(id, out list)) _boxes[id] = list = new List<BoundingBoxI>();
                        if (list.Count < MaxBoxes) list.Add(new BoundingBoxI(new Vector3I(b[0], b[1], b[2]), new Vector3I(b[3], b[4], b[5])));
                    }
                }
                catch (Exception ex) { Log.Line("shore store load: " + ex); }
            }
        }

        internal static void Replay(long planetId, ConcurrentQueue<BoundingBoxI> into)
        {
            lock (_sync)
            {
                List<BoundingBoxI> list;
                if (!_boxes.TryGetValue(planetId, out list)) return;
                foreach (var box in list) into.Enqueue(box);
            }
        }

        internal static void Record(long planetId, BoundingBoxI box)
        {
            lock (_sync)
            {
                List<BoundingBoxI> list;
                if (!_boxes.TryGetValue(planetId, out list)) _boxes[planetId] = list = new List<BoundingBoxI>();
                for (int i = 0; i < list.Count; i++)
                {
                    var old = list[i];
                    if (box.Min.X > old.Max.X + 1 || box.Max.X < old.Min.X - 1
                        || box.Min.Y > old.Max.Y + 1 || box.Max.Y < old.Min.Y - 1
                        || box.Min.Z > old.Max.Z + 1 || box.Max.Z < old.Min.Z - 1) continue;
                    var merged = new BoundingBoxI(Vector3I.Min(box.Min, old.Min), Vector3I.Max(box.Max, old.Max));
                    if (merged.Max.X - merged.Min.X > 31 || merged.Max.Y - merged.Min.Y > 31 || merged.Max.Z - merged.Min.Z > 31) continue;
                    list[i] = merged;
                    SaveLocked();
                    return;
                }
                if (list.Count >= MaxBoxes) { Log.Line("shore store: edit box cap reached"); return; }
                list.Add(box);
                SaveLocked();
            }
        }

        static void SaveLocked()
        {
            string path = FileName();
            if (path == null) return;
            string tmp = path + ".tmp";
            try
            {
                using (var writer = new StreamWriter(tmp, false))
                    foreach (var kv in _boxes)
                        foreach (var b in kv.Value)
                            writer.WriteLine(string.Format(CultureInfo.InvariantCulture, "{0} {1} {2} {3} {4} {5} {6}",
                                kv.Key, b.Min.X, b.Min.Y, b.Min.Z, b.Max.X, b.Max.Y, b.Max.Z));
                File.Copy(tmp, path, true);
                try { File.Delete(tmp); } catch { }
            }
            catch (Exception ex) { Log.Line("shore store save: " + ex); }
        }
    }
}
