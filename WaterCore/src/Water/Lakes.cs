// LAKES: from a point on a planet to transparent water on screen.
//
//   game thread    pick the planet and the point; snapshot the corner and centre (entities are not
//                  touched off the game thread)
//   worker thread  read the voxels back (ReadRange, LOD 0, content only -- the terrain the game actually
//                  built, Hopeless Caverns' caves included), solve the level, flood, build the field,
//                  mesh it in chunks. One worker at a time, and nothing parallel inside it: nested
//                  parallelism inside voxel reads is what collapsed the sim in Caverns 1.9.4.
//   game thread    send each chunk to the renderer, a few per frame
//
// A lake is remembered for the world in <save folder>\HopelessWater.lakes, one line per lake, and rebuilt
// from the terrain when the world is loaded -- the level is re-solved from the ground, not trusted.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Sandbox.Game.Entities;
using Sandbox.Game.World;
using Sandbox.ModAPI;
using VRage.Voxels;
using VRageMath;

namespace HopelessWater
{
    internal sealed class LakeSpec
    {
        public long PlanetId;
        public Vector3D Seed;
        /// <summary>Metres above the seed to fill to; NaN = fill to just below the spill level.</summary>
        public float Rise = float.NaN;
        public int Radius = 64;
        /// <summary>"voxel" (a 3-D field, for pockets underground) or "surface" (a sheet on the planet's surface).</summary>
        public string Mode = "voxel";

        public string ToLine()
        {
            var c = CultureInfo.InvariantCulture;
            return "2|" + Mode + "|" + PlanetId.ToString(c) + "|" + Seed.X.ToString("R", c) + "|" + Seed.Y.ToString("R", c) + "|" + Seed.Z.ToString("R", c)
                 + "|" + (float.IsNaN(Rise) ? "auto" : Rise.ToString("R", c)) + "|" + Radius.ToString(c);
        }

        public static LakeSpec FromLine(string s)
        {
            var p = s.Split('|');
            var c = CultureInfo.InvariantCulture;
            if (p.Length == 8 && p[0] == "2")
                return new LakeSpec
                {
                    Mode = p[1], PlanetId = long.Parse(p[2], c),
                    Seed = new Vector3D(double.Parse(p[3], c), double.Parse(p[4], c), double.Parse(p[5], c)),
                    Rise = p[6] == "auto" ? float.NaN : float.Parse(p[6], c), Radius = int.Parse(p[7], c),
                };
            if (p.Length != 7 || p[0] != "1") return null;
            return new LakeSpec
            {
                PlanetId = long.Parse(p[1], c),
                Seed = new Vector3D(double.Parse(p[2], c), double.Parse(p[3], c), double.Parse(p[4], c)),
                Rise = p[5] == "auto" ? float.NaN : float.Parse(p[5], c),
                Radius = int.Parse(p[6], c),
            };
        }
    }

    internal sealed class LakeResult
    {
        public LakeSpec Spec;
        public int Generation;
        public string Error;
        public Vector3D BlockOrigin;         // world position of voxel (0,0,0) of the block
        public Vector3D Centre;
        public double LevelRadius;           // the water surface, distance from the planet centre
        public float SpillAbove;             // spill level minus fill level, metres (inf = sealed)
        public bool RimAtScanEdge;
        public int Voxels, Chunks, Triangles, Vertices;
        public float FloorH;
        public long ReadMs, SolveMs, MeshMs;
        public List<KeyValuePair<Vector3D, MeshData>> Meshes = new List<KeyValuePair<Vector3D, MeshData>>();
        // For /water here: the block and its water mask.
        public VoxelBlock Block; public bool[] Water;
    }

    internal sealed class Lake
    {
        public int Id;
        public LakeResult Result;
        public readonly List<uint> RenderIds = new List<uint>();
    }

    internal static class Lakes
    {
        internal const int ChunkCells = 32;
        internal const int Dilate = 2;
        internal const float Clamp = 2f;
        internal const float SpillMargin = 0.25f;
        internal const int MaxRadius = 96;

        static readonly List<Lake> _lakes = new List<Lake>();
        static readonly ConcurrentQueue<LakeResult> _done = new ConcurrentQueue<LakeResult>();
        static readonly Queue<KeyValuePair<Lake, int>> _toShow = new Queue<KeyValuePair<Lake, int>>();
        static readonly Queue<LakeSpec> _pending = new Queue<LakeSpec>();
        static int _busy, _nextId = 1;
        internal static int Generation;
        internal static string LastReport;

        internal static int Count { get { return _lakes.Count; } }

        // --------------------------------------------------------------- requests (game thread)

        // 2026-10-31 (Revale's gap list, must-ship 4): the lake list goes to the players (WaterNet LAKES). SpecVersion moves when the
        // world's list changes; a player's plugin builds the server's list (ServerSpecs), not a file of its own.
        internal static int SpecVersion;
        internal static List<LakeSpec> ServerSpecs;

        internal static string Request(LakeSpec spec, bool remember)
        {
            // 2026-10-31: a dedicated server builds pocket lakes too (no renderer: their water for buoyancy and swimming, nothing drawn)
            if (!RenderBridge.Ready && !HopelessWorlds.Net.Dedicated) return "the renderer bridge is not ready -- " + RenderBridge.Status();
            if (remember) Remember(spec);
            _pending.Enqueue(spec);
            return null;
        }

        /// <summary>Called every frame on the game thread.</summary>
        internal static void Tick()
        {
            if (_pending.Count > 0 && Interlocked.CompareExchange(ref _busy, 1, 0) == 0)
            {
                var spec = _pending.Dequeue();
                MyPlanet planet;
                string err = Snapshot(spec, out planet);
                if (err != null) { Interlocked.Exchange(ref _busy, 0); Report("lake not built: " + err); }
                else
                {
                    int gen = Generation;
                    Vector3D corner = planet.PositionLeftBottomCorner, centre = planet.PositionComp.GetPosition();
                    var storage = planet.Storage;
                    Task.Run(() =>
                    {
                        LakeResult r;
                        try { r = Build(spec, storage, corner, centre); }
                        catch (Exception ex) { r = new LakeResult { Spec = spec, Error = ex.ToString() }; }
                        r.Generation = gen;
                        _done.Enqueue(r);
                        Interlocked.Exchange(ref _busy, 0);
                    });
                }
            }

            LakeResult res;
            while (_done.TryDequeue(out res))
            {
                if (res.Generation != Generation) continue; // from a session that has ended
                if (res.Error != null) { Report("lake not built: " + res.Error); continue; }
                var lake = new Lake { Id = _nextId++, Result = res };
                _lakes.Add(lake);
                for (int i = 0; i < res.Meshes.Count; i++) _toShow.Enqueue(new KeyValuePair<Lake, int>(lake, i));
                Report(Describe(lake));
            }

            // A few chunks per frame: each one is a message the renderer must turn into GPU buffers.
            if (HopelessWorlds.Net.Dedicated) { _toShow.Clear(); return; }   // 2026-10-31: a server draws nothing
            for (int n = 0; n < 6 && _toShow.Count > 0; n++)
            {
                var job = _toShow.Dequeue();
                if (!_lakes.Contains(job.Key)) continue;
                var m = job.Key.Result.Meshes[job.Value];
                string name = Brand.ModelPrefix + "lake" + job.Key.Id + "/g" + Generation + "/c" + job.Value + "/" + Guid.NewGuid().ToString("N").Substring(0, 8);
                uint id = RenderBridge.Show(name, m.Value, Brand.WaterMaterial, m.Key);
                if (id != uint.MaxValue) job.Key.RenderIds.Add(id);
            }
        }

        static string Snapshot(LakeSpec spec, out MyPlanet planet)
        {
            planet = null;
            VRage.ModAPI.IMyEntity e;
            if (!Sandbox.ModAPI.MyAPIGateway.Entities.TryGetEntityById(spec.PlanetId, out e) || !(e is MyPlanet))
                return "planet " + spec.PlanetId + " is not in this world";
            planet = (MyPlanet)e;
            if (planet.Storage == null) return "the planet has no storage loaded";
            return null;
        }

        // --------------------------------------------------------------- the build (worker thread)

        internal static LakeResult Build(LakeSpec spec, VRage.Game.Voxels.IMyStorage storage, Vector3D corner, Vector3D centre)
        {
            var r = new LakeResult { Spec = spec, Centre = centre };
            var sw = Stopwatch.StartNew();
            int R = Math.Max(16, Math.Min(MaxRadius, spec.Radius));
            Vector3D vs = spec.Seed - corner;
            var seedV = new Vector3I((int)Math.Round(vs.X), (int)Math.Round(vs.Y), (int)Math.Round(vs.Z));
            Vector3I size = storage.Size;
            var min = Vector3I.Max(seedV - new Vector3I(R), Vector3I.Zero);
            var max = Vector3I.Min(seedV + new Vector3I(R), size - Vector3I.One);
            var dim = max - min + Vector3I.One;
            var data = new MyStorageData();
            data.Resize(dim);
            storage.ReadRange(data, MyStorageDataTypeFlags.Content, 0, min, max);
            var content = new byte[dim.X * dim.Y * dim.Z];
            var p = new Vector3I();
            int i = 0;
            for (p.Z = 0; p.Z < dim.Z; p.Z++)
            for (p.Y = 0; p.Y < dim.Y; p.Y++)
            for (p.X = 0; p.X < dim.X; p.X++)
                content[i++] = data.Content(ref p);
            r.ReadMs = sw.ElapsedMilliseconds; sw.Restart();

            r.BlockOrigin = corner + new Vector3D(min);
            var block = new VoxelBlock(dim.X, dim.Y, dim.Z, content, r.BlockOrigin - centre);
            Solve(r, block, seedV - min, spec.Rise);
            r.SolveMs = sw.ElapsedMilliseconds; sw.Restart();
            if (r.Error != null) return r;

            // Tangent frame at the seed, for texture coordinates that run along the water.
            Vector3 up = Vector3.Normalize((Vector3)(spec.Seed - centre));
            Vector3 e1 = Vector3.Cross(up, Vector3.Up);
            if (e1.LengthSquared() < 1e-6f) e1 = Vector3.Cross(up, Vector3.Right);
            e1 = Vector3.Normalize(e1);
            Vector3 e2 = Vector3.Cross(up, e1);
            var uvOrigin = new Vector3(seedV.X - min.X, seedV.Y - min.Y, seedV.Z - min.Z);
            float level = (float)(r.LevelRadius - block.R0);
            float[] g = LakeSolver.Field(block, r.Water, level, Dilate, Clamp);
            MeshAll(r, block, g, e1, e2, uvOrigin);
            r.MeshMs = sw.ElapsedMilliseconds;
            return r;
        }

        /// <summary>Choose the start, the level and the water. Pure: runs offline too.</summary>
        internal static void Solve(LakeResult r, VoxelBlock b, Vector3I seedLocal, float rise)
        {
            int seed = Clamp3(b, seedLocal);
            if (!b.Open(seed))
            {
                // The seed is in rock (a position on the ground, rounded): look a few metres around for air.
                int best = -1; float bd = float.MaxValue;
                int sx, sy, sz; b.Coords(seed, out sx, out sy, out sz);
                for (int dz = -3; dz <= 3; dz++) for (int dy = -3; dy <= 3; dy++) for (int dx = -3; dx <= 3; dx++)
                {
                    int x = sx + dx, y = sy + dy, z = sz + dz;
                    if (x < 0 || y < 0 || z < 0 || x >= b.NX || y >= b.NY || z >= b.NZ) continue;
                    int n = b.Index(x, y, z);
                    float d = dx * dx + dy * dy + dz * dz;
                    if (b.Open(n) && d < bd) { bd = d; best = n; }
                }
                if (best < 0) { r.Error = "the point is inside solid rock"; return; }
                seed = best;
            }
            int start = LakeSolver.Descend(b, seed, b.NX + b.NY + b.NZ);
            int visited, rim;
            // The lip the water pours over, measured on the GROUND under each open voxel (sub-voxel), not
            // on voxel centres. Ground under a voxel is never above it, so this is never higher than the
            // voxel-centre spill, and a level below it is contained in the voxel flood too.
            float[] gb = LakeSolver.GroundBelow(b);
            float spill = LakeSolver.SpillLevel(b, start, b.Content.Length, gb, out visited, out rim);
            if (float.IsNaN(spill)) { r.Error = "the spill search did not finish"; return; }
            float level;
            if (float.IsNaN(rise))
            {
                if (float.IsPositiveInfinity(spill)) { r.Error = "this pocket is sealed -- give a height to fill to, e.g. /water fill 3"; return; }
                level = spill - SpillMargin;
            }
            else
            {
                level = b.H[seed] + rise;
                if (level > spill - SpillMargin) level = spill - SpillMargin;
            }
            // Ground against ground: the spill is measured on the ground under each open voxel, so the
            // comparison is with the ground under the start, not the start voxel's centre (0.1.0 mixed the
            // two and printed a negative depth).
            if (!(level > gb[start] + 0.05f))
            {
                r.Error = "nothing to fill: the lowest way out of a " + b.NX + " m scan is " + (spill - gb[start]).ToString("0.00") + " m above the lowest ground"
                        + (rim >= 0 && b.OnBoundary(rim) ? " (at the edge of the scan -- a larger radius may find the real rim)" : "");
                return;
            }
            int count; bool touched;
            r.Water = LakeSolver.Flood(b, start, level, out count, out touched);
            r.FloorH = gb[start];
            if (touched) { r.Error = "internal: the flood reached the scan edge below the spill level"; return; }
            r.Block = b;
            r.Voxels = count;
            r.LevelRadius = b.R0 + level;
            r.SpillAbove = spill - level;
            r.RimAtScanEdge = rim >= 0 && b.OnBoundary(rim) && !float.IsPositiveInfinity(spill);
        }

        static int Clamp3(VoxelBlock b, Vector3I v)
        {
            return b.Index(Math.Max(0, Math.Min(b.NX - 1, v.X)), Math.Max(0, Math.Min(b.NY - 1, v.Y)), Math.Max(0, Math.Min(b.NZ - 1, v.Z)));
        }

        internal static void MeshAll(LakeResult r, VoxelBlock b, float[] g, Vector3 e1, Vector3 e2, Vector3 uvOrigin)
        {
            var work = new Stack<KeyValuePair<Vector3I, int>>();
            for (int z = 0; z < b.NZ; z += ChunkCells)
            for (int y = 0; y < b.NY; y += ChunkCells)
            for (int x = 0; x < b.NX; x += ChunkCells)
                work.Push(new KeyValuePair<Vector3I, int>(new Vector3I(x, y, z), ChunkCells));
            while (work.Count > 0)
            {
                var w = work.Pop();
                var c0 = w.Key; int s = w.Value;
                var m = SurfaceNets.Chunk(b.NX, b.NY, b.NZ, g, c0, c0 + new Vector3I(s), e1, e2, 1f / 8f, uvOrigin);
                if (m.Overflow)
                {
                    int h = s / 2;
                    for (int dz = 0; dz < 2; dz++) for (int dy = 0; dy < 2; dy++) for (int dx = 0; dx < 2; dx++)
                        work.Push(new KeyValuePair<Vector3I, int>(c0 + new Vector3I(dx * h, dy * h, dz * h), h));
                    continue;
                }
                if (m.Indices.Count == 0) continue;
                r.Meshes.Add(new KeyValuePair<Vector3D, MeshData>(r.BlockOrigin + new Vector3D(c0), m));
                r.Chunks++; r.Triangles += m.Indices.Count / 3; r.Vertices += m.Positions.Count;
            }
        }

        // --------------------------------------------------------------- queries and lifecycle

        /// <summary>Depth of water at a world point, or NaN if it is not in any lake.</summary>
        internal static double DepthAt(Vector3D w, out Lake inLake)
        {
            inLake = null;
            foreach (var l in _lakes)
            {
                var r = l.Result;
                if (r.Block == null) continue;
                Vector3D v = w - r.BlockOrigin;
                int x = (int)Math.Round(v.X), y = (int)Math.Round(v.Y), z = (int)Math.Round(v.Z);
                if (x < 0 || y < 0 || z < 0 || x >= r.Block.NX || y >= r.Block.NY || z >= r.Block.NZ) continue;
                if (!r.Water[r.Block.Index(x, y, z)]) continue;
                inLake = l;
                return r.LevelRadius - (w - r.Centre).Length();
            }
            return double.NaN;
        }

        internal static string Describe(Lake l)
        {
            var r = l.Result;
            return "lake " + l.Id + ": " + r.Voxels + " m3 of water, level " + r.LevelRadius.ToString("0.00") + " m from the planet centre, "
                 + (float.IsPositiveInfinity(r.SpillAbove) ? "sealed pocket" : ("spills " + r.SpillAbove.ToString("0.00") + " m higher"))
                 + (r.RimAtScanEdge ? " (rim found at the scan edge: the basin may continue past the scan)" : "")
                 + "; " + r.Chunks + " chunks, " + r.Triangles + " triangles; read " + r.ReadMs + " ms, solve " + r.SolveMs + " ms, mesh " + r.MeshMs + " ms";
        }

        internal static IEnumerable<Lake> All { get { return _lakes; } }
        internal static List<Lake>.Enumerator Instances() => _lakes.GetEnumerator();

        internal static bool RemoveLast()
        {
            if (_lakes.Count == 0) return false;
            var l = _lakes[_lakes.Count - 1];
            foreach (var id in l.RenderIds) RenderBridge.Hide(id);
            _lakes.RemoveAt(_lakes.Count - 1);
            Forget(l.Result.Spec);
            return true;
        }

        internal static int RemoveAll(bool forget)
        {
            int n = _lakes.Count;
            foreach (var l in _lakes) foreach (var id in l.RenderIds) RenderBridge.Hide(id);
            _lakes.Clear();
            _toShow.Clear();
            _pending.Clear();
            if (forget) SaveSpecs(new List<LakeSpec>());
            return n;
        }

        /// <summary>The session is ending: take our objects off screen while it still exists, and drop late results.</summary>
        internal static void SessionEnding()
        {
            RemoveAll(false);
            Generation++;
        }

        static void Report(string s) { LastReport = s; Log.Line(s); Plugin.Say(s); }

        // --------------------------------------------------------------- the world's lake list (v0.2.28: MyAPIGateway.Utilities world storage)

        const string StoreName = "Tidewright.Lakes.txt";

        /// <summary>Legacy loose file path (pre-v0.2.28, in the world root; deleted by MySessionSnapshot.Save).</summary>
        static string LegacySpecFile()
        {
            var s = MySession.Static;
            return s != null && !string.IsNullOrEmpty(s.CurrentPath) ? Path.Combine(s.CurrentPath, Brand.Prefix + ".lakes") : null;
        }

        internal static List<LakeSpec> LoadSpecs()
        {
            if (ServerSpecs != null && HopelessWorlds.Net.Client) return new List<LakeSpec>(ServerSpecs);   // 2026-10-31: the server's list
            var list = new List<LakeSpec>();
            string[] lines = null;
            var utilities = MyAPIGateway.Utilities;
            // 1. World storage (v0.2.28+)
            try
            {
                if (utilities != null && utilities.FileExistsInWorldStorage(StoreName, typeof(Lakes)))
                {
                    using (var reader = utilities.ReadFileInWorldStorage(StoreName, typeof(Lakes)))
                        lines = reader.ReadToEnd().Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                    Log.Line("lakes file: loaded from world storage");
                }
            }
            catch (Exception ex) { Log.Line("lakes file: world-storage read failed -- " + ex); }
            // 2. Recover earlier source-build storage (Pulsar recompiles change the assembly identity)
            if (lines == null)
            {
                try
                {
                    var s = MySession.Static;
                    lines = RecoverPreviousStorage(s == null ? null : s.CurrentPath);
                    if (lines != null) Log.Line("lakes file: recovered earlier source-build storage in this world");
                }
                catch (Exception ex) { Log.Line("lakes file: source-build recovery failed -- " + ex); }
            }
            // 3. Legacy root file (pre-v0.2.28, deleted by MySessionSnapshot.Save)
            if (lines == null)
            {
                string old = LegacySpecFile();
                if (old != null && File.Exists(old))
                {
                    lines = File.ReadAllLines(old);
                    Log.Line("lakes file: importing legacy save-folder file");
                }
            }
            if (lines == null) return list;
            foreach (var line in lines)
            {
                if (line.Length == 0 || line[0] == '#') continue;
                try { var sp = LakeSpec.FromLine(line.Trim()); if (sp != null) list.Add(sp); }
                catch (Exception ex) { Log.Line("lakes file: skipped a line it could not read (" + ex.Message + "): " + line); }
            }
            // Migrate to world storage on first load from legacy
            if (utilities != null && list.Count > 0)
            {
                try { if (!utilities.FileExistsInWorldStorage(StoreName, typeof(Lakes))) SaveSpecs(list); }
                catch (Exception ex) { Log.Line("lakes file: legacy import could not be saved -- " + ex); }
            }
            return list;
        }

        static void SaveSpecs(List<LakeSpec> list)
        {
            var utilities = MyAPIGateway.Utilities;
            if (utilities == null || MySession.Static == null || string.IsNullOrEmpty(MySession.Static.CurrentPath))
            { Log.Line("lakes file: world storage is unavailable -- lakes will not be remembered"); return; }
            var sb = new StringBuilder();
            sb.AppendLine("# Tidewright: lakes in this world. One per line; the level is re-solved from the terrain at load.");
            foreach (var s in list) sb.AppendLine(s.ToLine());
            using (var writer = utilities.WriteFileInWorldStorage(StoreName, typeof(Lakes)))
                writer.Write(sb.ToString());
            SpecVersion++;                                   // 2026-10-31: the players get the new list (WaterNet)
        }

        static string[] RecoverPreviousStorage(string worldPath)
        {
            if (string.IsNullOrEmpty(worldPath)) return null;
            string storage = Path.Combine(worldPath, "Storage");
            if (!Directory.Exists(storage)) return null;
            string newest = null;
            DateTime newestTime = DateTime.MinValue;
            foreach (string dir in Directory.GetDirectories(storage))
            {
                string candidate = Path.Combine(dir, StoreName);
                if (!File.Exists(candidate)) continue;
                DateTime modified = File.GetLastWriteTimeUtc(candidate);
                if (modified > newestTime) { newest = candidate; newestTime = modified; }
            }
            return newest == null ? null : File.ReadAllLines(newest);
        }

        internal static void Remember(LakeSpec spec)
        {
            try { var l = LoadSpecs(); l.Add(spec); SaveSpecs(l); }
            catch (Exception ex) { Log.Line("lakes file: could not write -- " + ex); }
        }

        internal static void ForgetSpec(LakeSpec spec) { Forget(spec); }

        static void Forget(LakeSpec spec)
        {
            try
            {
                var l = LoadSpecs();
                string me = spec.ToLine();
                int k = l.FindLastIndex(s => s.ToLine() == me);
                if (k >= 0) { l.RemoveAt(k); SaveSpecs(l); }
            }
            catch (Exception ex) { Log.Line("lakes file: could not update -- " + ex); }
        }
    }
}
