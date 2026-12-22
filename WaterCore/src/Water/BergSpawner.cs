// 2026-11-07 ICEBERGS IN THE GAME. The Overlord's rules (the Cosmos handoff, docs/cosmos-iceberg-handoff.md): icebergs do not melt; the
// count is set by the space in the cold seas (Hopeless Cosmos plans where they are); the berg itself is made by the Overlord's generator
// (Iceberg.Make, GiantBergProvider) and nothing else.
//   1. Hopeless Cosmos publishes AppDomain data "HopelessCosmos.Icebergs/1": Func<string subtype, double radius, double[]>, 9 numbers a berg
//      (dir x y z from the planet's centre, seed, HopelessWorlds.IceSize, HopelessWorlds.IceShape, giant, grounded, yaw). Asked with the planet's generator subtype and
//      AverageRadius (as Waters asks the water manifest); null = not a Cosmos planet or not planned yet: asked again every 10 s.
//   2. The authority only (single player, the host, a dedicated server): the voxel maps it adds are the game's entities and reach the
//      players through the game's own replication and the save.
//   3. Every 2 s: the nearest planned berg within SpawnRadius of a player (giants within GiantRadius) that has no voxel map yet is made
//      on ONE worker thread (Iceberg.Make: a medium berg takes 10-75 s; never the game thread), written into a new MyOctreeStorage and
//      read back (probe); then, on the game thread, placed (BergPlace) and added (MyWorldGenerator.AddVoxelMap).
//   4. The sea is Waters' own sea for that planet (the manifest's SeaRadius x its scale), else the radius asked with. A berg whose real
//      Draft is deeper than the water there stands on the floor (BergPlace.Lift); "grounded" from Cosmos only means it stopped drifting.
//   5. Each voxel map is named "HWBerg-<planet entity>-<index>-<seed>"; on load the names already in the world are counted as made, so
//      a saved berg is never made twice.
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Sandbox.Engine.Voxels;
using Sandbox.Game.Entities;
using Sandbox.Game.World;
using VRageMath;
using HopelessWorlds;

namespace HopelessWater
{
    internal static class BergSpawner
    {
        internal const string BridgeKey = "HopelessCosmos.Icebergs/1", NamePrefix = "HWBerg-";
        internal const int Stride = 9;
        internal static bool Enabled = true;                  // on by default (the Overlord: settings default to on)
        internal static double SpawnRadius = 3000;            // GAME CHOICE: about 4 bergs a km^2 / 2 km^2 -> ~14 bergs round a player
        internal static double GiantRadius = 20000;           // GAME CHOICE: a 4-9 km berg is seen from far
        internal static string Note = "waiting for a world", LastSpawn = "none";
        internal static long Asks, Planned, Made, Spawned, Grounded, Failed, Existing, ReadChecked, ReadWrong;
        internal static double LastMakeS, MaxMakeS;

        sealed class PlanetBergs { public MyPlanet P; public double[] A; public double SeaR; public DateTime NextAsk; public readonly HashSet<int> Done = new HashSet<int>(); public bool Logged; }
        sealed class Job
        {
            public PlanetBergs Pb; public int I; public int Seed; public HopelessWorlds.IceSize Size; public HopelessWorlds.IceShape Shape; public bool Giant; public double Yaw; public Vector3D Dir;
            public IcebergBody Body; public BergPlace.Layout L; public MyOctreeStorage Storage; public GiantBergProvider Gp; public string Error; public double Seconds;
        }

        static readonly Dictionary<long, PlanetBergs> _planets = new Dictionary<long, PlanetBergs>();
        static readonly List<Vector3D> _pos = new List<Vector3D>();
        static Task _task; static Job _job; static int _tick; static object _session; static byte[] _palette; static bool _scanned, _giantReg;

        internal static void Forget() { _planets.Clear(); _job = null; _task = null; _scanned = false; _palette = null; Note = "session ended"; }

        /// <summary>Game thread, every frame (cheap: works every 120th).</summary>
        internal static void Update()
        {
            if (!Enabled || ++_tick % 120 != 0) return;
            var s = MySession.Static; if (s == null || !s.Ready) return;
            if (!ReferenceEquals(s, _session)) { Forget(); _session = s; }
            if (!Net.Authority) { Note = "a multiplayer player: the host or server spawns the bergs"; return; }
            var ask = AppDomain.CurrentDomain.GetData(BridgeKey) as Func<string, double, double[]>;
            if (ask == null) { Note = "Hopeless Cosmos is not loaded (no " + BridgeKey + "): no bergs"; return; }
            if (!_giantReg) { _giantReg = true; Log.Line("bergs: giant berg provider " + GiantBergProvider.Register()); }
            if (_palette == null) _palette = Palette();
            if (!_scanned) Scan();
            Finish();
            Net.Positions(_pos); if (_pos.Count == 0) return;
            foreach (var p in Sandbox.Game.Entities.Planet.MyPlanets.GetPlanets())
            {
                if (p == null || p.Generator == null || p.Closed) continue;
                PlanetBergs pb; if (!_planets.TryGetValue(p.EntityId, out pb)) _planets[p.EntityId] = pb = new PlanetBergs { P = p, SeaR = double.NaN };
                if (pb.A == null && DateTime.UtcNow >= pb.NextAsk)
                {
                    pb.NextAsk = DateTime.UtcNow.AddSeconds(10); Asks++;
                    double[] a = null; try { a = ask(p.Generator.Id.SubtypeName, p.AverageRadius); } catch (Exception ex) { Log.Line("bergs: Cosmos's plan threw -- " + ex.Message); }
                    if (a != null) { pb.A = a; Planned += a.Length / Stride; pb.SeaR = SeaRadius(p); Log.Line("bergs: " + p.StorageName + ": " + a.Length / Stride + " bergs planned by Hopeless Cosmos; sea at radius " + pb.SeaR.ToString("0.0") + " m (planet average radius " + p.AverageRadius.ToString("0.0") + ")" + (pb.Done.Count > 0 ? "; " + pb.Done.Count + " already in the world" : "")); }
                }
            }
            if (_task == null) Pick();
            Note = Status();
        }

        /// <summary>The voxel material index of each palette name (Iceberg.Palette order); the game's Ice when ours was not added.</summary>
        static byte[] Palette()
        {
            var r = new byte[Iceberg.Palette.Length]; var why = new List<string>();
            VRage.Game.MyVoxelMaterialDefinition ice; Sandbox.Definitions.MyDefinitionManager.Static.TryGetVoxelMaterialDefinition("Ice", out ice);
            for (int i = 0; i < r.Length; i++)
            {
                VRage.Game.MyVoxelMaterialDefinition d; Sandbox.Definitions.MyDefinitionManager.Static.TryGetVoxelMaterialDefinition(Iceberg.Palette[i], out d);
                if (d == null) { d = ice; why.Add(Iceberg.Palette[i] + " missing -> Ice"); }
                r[i] = d != null ? d.Index : (byte)0;
            }
            Log.Line("bergs: materials " + string.Join(", ", System.Linq.Enumerable.Select(System.Linq.Enumerable.Range(0, r.Length), i => Iceberg.Palette[i] + "=" + r[i])) + (why.Count > 0 ? " (" + string.Join("; ", why) + ")" : ""));
            return r;
        }

        static void Scan()
        {
            _scanned = true; int n = 0;
            foreach (var v in MySession.Static.VoxelMaps.Instances)
            {
                var name = v != null ? v.StorageName : null; if (name == null || !name.StartsWith(NamePrefix)) continue;
                var parts = name.Substring(NamePrefix.Length).Split('-'); long pid; int i;
                if (parts.Length < 2 || !long.TryParse(parts[0], out pid) || !int.TryParse(parts[1], out i)) continue;
                var p = MyEntities.GetEntityById(pid) as MyPlanet; if (p == null) continue;
                PlanetBergs pb; if (!_planets.TryGetValue(pid, out pb)) _planets[pid] = pb = new PlanetBergs { P = p, SeaR = double.NaN };
                if (pb.Done.Add(i)) n++;
            }
            Existing = n; Log.Line("bergs: " + n + " berg voxel map(s) already in this world");
        }

        static double SeaRadius(MyPlanet p)
        {
            try
            {
                bool building; var m = ManifestSource.Read(p, out building);
                if (m != null && !double.IsNaN(m.SeaRadius)) return m.SeaRadius * ManifestSource.Scale(m, p.MinimumRadius);
            }
            catch (Exception ex) { Log.Line("bergs: manifest read failed -- " + ex.Message); }
            return p.AverageRadius;
        }

        /// <summary>The nearest unmade berg to any player, within reach.</summary>
        static void Pick()
        {
            Job best = null; double bestD = double.MaxValue;
            foreach (var pb in _planets.Values)
            {
                if (pb.A == null || pb.P.Closed) continue;
                var c = pb.P.PositionComp.GetPosition();
                for (int i = 0; i < pb.A.Length / Stride; i++)
                {
                    if (pb.Done.Contains(i)) continue;
                    int k = i * Stride; var dir = new Vector3D(pb.A[k], pb.A[k + 1], pb.A[k + 2]); bool giant = pb.A[k + 6] > 0.5;
                    var at = c + dir * pb.SeaR; double reach = giant ? GiantRadius : SpawnRadius;
                    foreach (var q in _pos)
                    {
                        double d = Vector3D.Distance(q, at);
                        if (d < reach && d < bestD) { bestD = d; best = new Job { Pb = pb, I = i, Dir = dir, Seed = (int)pb.A[k + 3], Size = (HopelessWorlds.IceSize)(int)pb.A[k + 4], Shape = (HopelessWorlds.IceShape)(int)pb.A[k + 5], Giant = giant, Yaw = pb.A[k + 8] }; }
                    }
                }
            }
            if (best == null) return;
            best.Pb.Done.Add(best.I);   // taken: a failed berg is not retried this session (its error is logged)
            _job = best; var pal = _palette; var j = best;
            Log.Line("bergs: making " + (j.Giant ? "a GIANT berg" : j.Size + " " + j.Shape) + " seed " + j.Seed + " (berg " + j.I + ", " + bestD.ToString("0") + " m from a player)");
            _task = Task.Run(() => Work(j, pal));
        }

        /// <summary>Worker: make the berg and its storage, and read the storage back.</summary>
        static void Work(Job j, byte[] pal)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                if (j.Giant)
                {
                    j.Gp = new GiantBergProvider(j.Seed, pal);
                    j.Storage = new MyOctreeStorage(j.Gp, new Vector3I(j.Gp.Field.SizeVoxels));
                }
                else
                {
                    j.Body = Iceberg.Make(j.Seed, j.Size, j.Shape);
                    j.L = BergPlace.Lay(j.Body);
                    j.Storage = new MyOctreeStorage(null, new Vector3I(j.L.S));
                    BergPlace.Write(j.Body, j.L, j.Storage, pal);
                    long bad, n = ReadBack(j, pal, out bad); ReadChecked += n; ReadWrong += bad;
                    if (bad > 0) j.Error = "read back " + bad + " of " + n + " voxels wrong";
                }
            }
            catch (Exception ex) { j.Error = ex.GetType().Name + ": " + ex.Message; Log.Line("bergs: making failed -- " + ex); }
            j.Seconds = sw.Elapsed.TotalSeconds;
        }

        /// <summary>Probe: three slices of the storage (the waterline layer, the middle x and the middle y) read back with the storage's
        /// own ReadRange, against the body.</summary>
        static long ReadBack(Job j, byte[] pal, out long bad)
        {
            var b = j.Body; var L = j.L; long n = 0; bad = 0; var d = new VRage.Voxels.MyStorageData(); var p = new Vector3I();
            var cuts = new[] { new[] { 0, b.NX - 1, 0, b.NY - 1, b.WaterZ, b.WaterZ }, new[] { b.NX / 2, b.NX / 2, 0, b.NY - 1, 0, b.NZ - 1 }, new[] { 0, b.NX - 1, b.NY / 2, b.NY / 2, 0, b.NZ - 1 } };
            foreach (var c in cuts)
            {
                var a0 = BergPlace.ToStorage(L, b, c[0], c[3], c[4]); var a1 = BergPlace.ToStorage(L, b, c[1], c[2], c[5]);
                var min = Vector3I.Min(a0, a1); var max = Vector3I.Max(a0, a1);
                d.Resize(max - min + 1); j.Storage.ReadRange(d, VRage.Voxels.MyStorageDataTypeFlags.ContentAndMaterial, 0, min, max);
                for (int z = c[4]; z <= c[5]; z++) for (int y = c[2]; y <= c[3]; y++) for (int x = c[0]; x <= c[1]; x++)
                {
                    int i = x + b.NX * (y + b.NY * z); p = BergPlace.ToStorage(L, b, x, y, z) - min; n++;
                    if (d.Content(ref p) != b.Content[i] || (b.Content[i] > 0 && d.Material(ref p) != pal[b.Material[i]])) bad++;
                }
            }
            return n;
        }

        /// <summary>Game thread: place and add a finished berg.</summary>
        static void Finish()
        {
            if (_task == null || !_task.IsCompleted) return;
            var j = _job; _task = null; _job = null; if (j == null) return;
            LastMakeS = j.Seconds; MaxMakeS = Math.Max(MaxMakeS, j.Seconds);
            if (j.Error != null || j.Storage == null) { Failed++; LastSpawn = "FAILED: " + j.Error; Log.Line("bergs: berg " + j.I + " not added -- " + j.Error); return; }
            var p = j.Pb.P; if (p.Closed) return;
            try
            {
                var c = p.PositionComp.GetPosition(); var up = Vector3D.Normalize(j.Dir); double seaR = j.Pb.SeaR;
                double ground = (p.GetClosestSurfacePointGlobal(c + up * seaR) - c).Length(), depth = seaR - ground;
                MatrixD w; double lift = 0; string what;
                if (j.Giant)
                {
                    w = BergPlace.GiantWorld(c, up, j.Yaw, seaR, j.Gp.Field.SizeVoxels, j.Gp.Field.WaterY);
                    what = "GIANT berg seed " + j.Seed + ", storage " + j.Gp.Field.SizeVoxels + "^3";
                }
                else
                {
                    if (depth <= 0) { Failed++; LastSpawn = "berg " + j.I + " is on land (" + (-depth).ToString("0.0") + " m above the sea): not added"; Log.Line("bergs: " + LastSpawn); return; }
                    lift = BergPlace.Lift(j.Body.Draft, depth); if (lift > 0) Grounded++;
                    w = BergPlace.World(c, up, j.Yaw, seaR, lift, j.Body, j.L);
                    what = j.Body.Describe() + "; " + j.L;
                }
                string name = NamePrefix + p.EntityId + "-" + j.I + "-" + j.Seed;
                var vm = MyWorldGenerator.AddVoxelMap(name, j.Storage, w, 0, false, false);
                Spawned++; Made++;
                var keel = j.Giant ? w.Translation : BergPlace.BodyToWorld(w, j.L, j.Body, j.Body.NX / 2.0, j.Body.NY / 2.0, j.Body.WaterZ);
                LastSpawn = name + ": " + what + "; made in " + j.Seconds.ToString("0.0") + " s; water " + depth.ToString("0.0") + " m deep" + (lift > 0 ? ", GROUNDED: raised " + lift.ToString("0.0") + " m (draft " + j.Body.Draft.ToString("0.0") + " m)" : ", afloat")
                    + "; waterline middle at radius " + ((keel - c).Length()).ToString("0.0") + " m (sea " + seaR.ToString("0.0") + ")" + (vm != null ? "; entity " + vm.EntityId : "; AddVoxelMap returned null");
                Log.Line("bergs: added " + LastSpawn);
                j.Body = null;
            }
            catch (Exception ex) { Failed++; LastSpawn = "FAILED to add: " + ex.Message; Log.Line("bergs: adding failed -- " + ex); }
        }

        internal static string Status()
        {
            int planets = 0; foreach (var pb in _planets.Values) if (pb.A != null) planets++;
            return "icebergs " + (Enabled ? "on" : "off") + ": " + planets + " planet(s) with a Cosmos plan, " + Planned + " planned, " + Spawned + " added this session (" + Grounded + " grounded), " + Existing + " in the world at load, "
                + Failed + " failed; " + (_job != null ? "making berg " + _job.I + " (" + (_job.Giant ? "giant" : _job.Size + " " + _job.Shape) + ")" : "idle") + "; reach " + SpawnRadius.ToString("0") + " m (giants " + GiantRadius.ToString("0") + " m); last make " + LastMakeS.ToString("0.0") + " s (worst " + MaxMakeS.ToString("0.0") + " s); storage read-back " + ReadWrong + " wrong of " + ReadChecked + "; last: " + LastSpawn;
        }

        /// <summary>The nearest planned bergs to the local player: distance, kind, made or not (chat).</summary>
        internal static string Nearest(int count)
        {
            var me = new List<Vector3D>(); Net.Positions(me); if (me.Count == 0) return "no player position";
            var rows = new List<KeyValuePair<double, string>>();
            foreach (var pb in _planets.Values)
            {
                if (pb.A == null) continue; var c = pb.P.PositionComp.GetPosition();
                for (int i = 0; i < pb.A.Length / Stride; i++)
                {
                    int k = i * Stride; var at = c + new Vector3D(pb.A[k], pb.A[k + 1], pb.A[k + 2]) * pb.SeaR; double d = Vector3D.Distance(at, me[0]);
                    rows.Add(new KeyValuePair<double, string>(d, "berg " + i + " " + (pb.A[k + 6] > 0.5 ? "GIANT" : (HopelessWorlds.IceSize)(int)pb.A[k + 4] + " " + (HopelessWorlds.IceShape)(int)pb.A[k + 5]) + " " + (d / 1000).ToString("0.0") + " km" + (pb.Done.Contains(i) ? " (made)" : "")));
                }
            }
            if (rows.Count == 0) return "no Cosmos berg plan yet";
            rows.Sort((a, b) => a.Key.CompareTo(b.Key));
            var sb = new System.Text.StringBuilder(); for (int i = 0; i < Math.Min(count, rows.Count); i++) sb.Append(i > 0 ? "; " : "").Append(rows[i].Value);
            return sb.ToString();
        }

        /// <summary>Chat "bergs go [n]": move the local character 60 m above the sea, 400 m from the n-th nearest planned berg (tests).</summary>
        internal static string Go(int n)
        {
            var ses = Sandbox.ModAPI.MyAPIGateway.Session; var ch = ses != null && ses.Player != null ? ses.Player.Character : null;
            if (ch == null || ch.IsDead) return "no character to move";
            if (ch.Parent != null) return "leave your seat first (a ship is not moved)";
            var rows = new List<KeyValuePair<double, Vector3D>>(); Vector3D centre = Vector3D.Zero; double seaR = 0;
            foreach (var pb in _planets.Values)
            {
                if (pb.A == null) continue; var c = pb.P.PositionComp.GetPosition();
                for (int i = 0; i < pb.A.Length / Stride; i++) { int k = i * Stride; var dir = new Vector3D(pb.A[k], pb.A[k + 1], pb.A[k + 2]); rows.Add(new KeyValuePair<double, Vector3D>(Vector3D.Distance(c + dir * pb.SeaR, ch.GetPosition()), dir)); centre = c; seaR = pb.SeaR; }
            }
            if (rows.Count == 0) return "no Cosmos berg plan yet";
            rows.Sort((a, b) => a.Key.CompareTo(b.Key)); var t = rows[Math.Max(0, Math.Min(rows.Count - 1, n - 1))].Value;
            Vector3D right, back; BergPlace.Basis(t, 0, out right, out back);
            var to = centre + t * (seaR + 60) + right * 400; ch.SetPosition(to);
            return "moved 400 m from berg #" + n + ", 60 m above the sea; it is made within " + (SpawnRadius / 1000).ToString("0.0") + " km (watch " + Brand.Command + " bergs)";
        }
    }
}
