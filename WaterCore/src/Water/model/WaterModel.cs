// THE PLANET'S WATER MANIFEST, MADE BY HOPELESS WATER ITSELF (2026-10-26). Owner: "we will no longer be using gaian prophesy. it is
// too resource intensive" -- then "build the manifest within water like you suggested".
//
// GaianProphesy's frame cost was its TERRAIN HOOK (it added its field to every one of Keen's height functions and made the voxels again),
// not its planet model. The model -- climate, drainage, lakes by the water budget, the sea, rivers, who draws each body -- is ported here
// unchanged (PlanetModel, CellGrid, Science, Painted, Cube: the same code its offline checks ran) and nothing touches the ground:
//   - made the first time a plugin asks for a planet, on a worker thread, from the planet's own loaded heightmap (KeenGround, read only),
//     its definition and its material map; MEASURED offline on EarthLike's maps: 0.46 s for the model, 0.17 s for the manifest (2 cores);
//   - handed out over the same bridge GaianProphesy used, "HopelessWorlds.Manifest/1" (Func<string subtype, double radius, byte[]>), so
//     Hopeless Water's and Hopeless Hydro's own ManifestSource read it unchanged; null while it is being made;
//   - published only when nobody else answers that key (a GaianProphesy loaded again would keep its own).
//   - kept on disk once made (%AppData%\SpaceEngineers\HopelessWater\manifests, keyed by the heightmap's checksum and the model's version),
//     so a planet is made once, not every load;
//   - /water manifest: what was made, how long it took.
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using Sandbox.Definitions;
using Sandbox.Engine.Voxels.Planet;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Planet;
using VRage.Game;

namespace HopelessWater.Model
{
    /// <summary>Keen's own loaded heightmap, read the way his height functions read it (read only).</summary>
    internal sealed class NotReadyException : Exception { }

    internal sealed class KeenGround : Ground16
    {
        readonly MyHeightmapFace[] _f;
        public KeenGround(MyPlanetShapeProvider shape)
        {
            var hm = shape.Heightmap;
            if (hm == null || hm.Faces == null) throw new NotReadyException();   // a shape can come before its maps (the game's load order)
            _f = new MyHeightmapFace[6];
            for (int i = 0; i < 6; i++) _f[i] = hm.Faces[i];
            Res = hm.Resolution; Radius = shape.Radius; MinHill = shape.MinHillHeight; HeightRatio = shape.HeightRatio;
        }
        protected override ushort Raw(int f, int x, int y) { return _f[f].GetValue(x, y); }
    }

    internal static class WaterModel
    {
        public const string BridgeKey = "HopelessWorlds.Manifest/1";
        sealed class Entry { public Task<byte[]> Job; public byte[] Bytes; public bool Failed; public string Note = "being made"; }
        static readonly object _lock = new object();
        static readonly Dictionary<string, Entry> _made = new Dictionary<string, Entry>();
        static Func<string, double, byte[]> _bridge;
        internal static bool Published; internal static string Note = "not published";
        /// <summary>The test kit's stand-in for the game's planets (subtype, radius) -> the parts the model reads.</summary>
        internal static Func<string, double, Func<byte[]>> TestMaker;

        static string Key(string sub, double r) { return sub + "@" + Math.Round(r); }

        /// <summary>Plugin init: answer the manifest bridge unless someone already does.</summary>
        internal static void Publish()
        {
            try
            {
                var other = AppDomain.CurrentDomain.GetData(BridgeKey) as Func<string, double, byte[]>;
                if (other != null && !ReferenceEquals(other, _bridge)) { Note = "another plugin answers the manifest bridge (left to it)"; Log.Line("water model: " + Note); return; }
                _bridge = Manifest; AppDomain.CurrentDomain.SetData(BridgeKey, _bridge); Published = true;
                Note = "Hopeless Water makes each planet's water manifest (its own planet model, no terrain changed)";
                Log.Line("water model: " + Note);
            }
            catch (Exception ex) { Note = "could not publish: " + ex.Message; Log.Line("water model: " + Note); }
        }

        /// <summary>The bridge: the planet's manifest, made on first ask on a worker; null while it is being made or unknown.</summary>
        internal static byte[] Manifest(string sub, double radius)
        {
            string k = Key(sub, radius); Entry e;
            lock (_lock)
            {
                if (_made.TryGetValue(k, out e)) { if (e.Bytes != null || e.Failed) return e.Bytes; if (!e.Job.IsCompleted) return null; }
                else
                {
                    Func<byte[]> make = TestMaker != null ? TestMaker(sub, radius) : Maker(sub, radius);
                    if (make == null) return null;
                    e = new Entry(); e.Job = Task.Run(make); _made[k] = e; return null;
                }
            }
            try { e.Bytes = e.Job.Result; }
            catch (Exception ex)
            {
                var inner = ex.GetBaseException();
                if (inner is NotReadyException) { lock (_lock) _made.Remove(k); return null; }   // its maps were not loaded yet: ask again
                e.Failed = true; e.Note = "failed: " + inner.Message; Log.Line("water model: " + sub + " could not be made: " + inner);
            }
            if (e.Bytes == null) e.Failed = true;
            return e.Bytes;
        }

        /// <summary>The job for a planet the game has (game thread: MyPlanets is read here, the heavy part runs on the worker).</summary>
        static Func<byte[]> Maker(string sub, double radius)
        {
            MyPlanet best = null; double bd = double.MaxValue;
            foreach (var p in MyPlanets.GetPlanets())
            {
                var gen = p != null ? p.Generator : null; if (gen == null || gen.Id.SubtypeName != sub || p.Provider == null || p.Provider.Shape == null) continue;
                double d = Math.Abs(p.Provider.Shape.Radius - radius); if (d < bd) { bd = d; best = p; }
            }
            if (best == null) return null;
            var voxelStorage = best.Storage;
            var pin = voxelStorage != null ? voxelStorage.Pin() : default(VRage.Game.Voxels.StoragePin);
            if (!pin.Valid) return null;
            var storage = best.Provider; var shape = storage.Shape; var g0 = best.Generator;
            return () => { using (pin) return Make(storage, shape, g0); };
        }

        static byte[] Make(MyPlanetStorageProvider storage, MyPlanetShapeProvider shape, MyPlanetGeneratorDefinition gen)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var g = new KeenGround(shape);
            var facts = new PlanetFacts
            {
                Name = gen.Id.SubtypeName, Atmosphere = gen.HasAtmosphere, AirDensity = gen.Atmosphere != null ? gen.Atmosphere.Density : 1,
                Gravity = gen.SurfaceGravity, Temperature = (int)gen.DefaultSurfaceTemperature, HillMin = gen.HillParams.Min, HillMax = gen.HillParams.Max
            };
            PaintedRules rules = null; IMaterialMap map = null; string why = "";
            try { rules = Rules(gen, g); map = GameMaterialMap.From(storage); }
            catch (Exception ex) { why = " (painted climate not read: " + ex.Message + ")"; rules = null; map = null; }
            if (map == null && rules != null) why = " (the planet has no material map: science only)";
            return MakeFrom(gen.Id.SubtypeName, g, facts, rules, map, why, sw);
        }

        /// <summary>Game-free: the manifest of a planet from its ground, facts and painted climate -- from the cache when it was made before.</summary>
        internal static byte[] MakeFrom(string sub, IGround g, PlanetFacts facts, PaintedRules rules, IMaterialMap map, string why, System.Diagnostics.Stopwatch sw)
        {
            // made before with the same maps and the same model? (the cache: %AppData%\SpaceEngineers\HopelessWater\manifests)
            var knobs = new ModelKnobs();
            string cache = CachePath(sub, g, knobs, rules != null && map != null);
            try
            {
                if (cache != null && System.IO.File.Exists(cache))
                {
                    var cached = System.IO.File.ReadAllBytes(cache);
                    using (var s = new System.IO.MemoryStream(cached)) HopelessWorlds.Manifest.Read(s);   // whole and readable, or made again
                    string cn = sub + ": the manifest made before (" + System.IO.Path.GetFileName(cache) + ", " + cached.Length + " bytes), read in " + sw.Elapsed.TotalSeconds.ToString("0.00") + " s";
                    Log.Line("water model: " + cn); lock (_lock) LastNote = cn; CacheHits++;
                    return cached;
                }
            }
            catch (Exception ex) { Log.Line("water model: the cached manifest " + cache + " was not used (" + ex.Message + "); made again"); }
            var m = PlanetModel.Build(g, facts, knobs, rules, map);
            // 2026-10-29: with the painted climate read, the sea takes the science climate's level (PlanetModel.RaiseSea; the owner's choice)
            string seaNote = "";
            if (rules != null && map != null && m.Sea >= 0 && knobs.Version >= 5)
            {
                try
                {
                    var sci = PlanetModel.Build(g, facts, new ModelKnobs());
                    if (sci.Sea >= 0) { m.RaiseSea(sci.Lakes[sci.Sea].Level, sci.Lakes[sci.Sea].Deepest); seaNote = "; " + m.SeaRaiseNote; }
                }
                catch (Exception ex) { seaNote = "; the science climate's sea could not be made (" + ex.Message + "): the painted sea kept"; }
            }
            var bytes = m.HydroManifest(1024, 512);
            try { if (cache != null) { System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(cache)); System.IO.File.WriteAllBytes(cache + ".part", bytes); if (System.IO.File.Exists(cache)) System.IO.File.Delete(cache); System.IO.File.Move(cache + ".part", cache); } }
            catch (Exception ex) { Log.Line("water model: the manifest could not be cached (" + ex.Message + ")"); }
            string note = m.Report + "; " + m.ClimateReport + why + seaNote + "; manifest " + bytes.Length + " bytes, " + sw.Elapsed.TotalSeconds.ToString("0.00") + " s on a worker";
            Log.Line("water model: " + note);
            lock (_lock) LastNote = note;
            return bytes;
        }
        internal static string LastNote = "no planet made yet";
        internal static int CacheHits;
        /// <summary>The test kit's stand-in for the cache folder.</summary>
        internal static string TestCacheFolder;

        /// <summary>The cache file for a planet: its subtype, size, the model's version and grid, whether its painted climate was read, and a
        /// checksum of its heightmap (every 7th texel of every 7th row of all six faces: a changed map is a new file).</summary>
        internal static string CachePath(string sub, IGround g, ModelKnobs k, bool painted)
        {
            string folder = TestCacheFolder ?? (Log.Folder != null ? System.IO.Path.Combine(Log.Folder, "manifests") : null);
            if (folder == null) return null;
            ulong h = 1469598103934665603UL;                            // FNV-1a 64
            for (int f = 0; f < 6; f++)
                for (int y = 0; y < g.Res; y += 7)
                    for (int x = 0; x < g.Res; x += 7) { long v = (long)Math.Round(g.H(f, x, y) * 100); h ^= (ulong)v; h *= 1099511628211UL; }
            string safe = sub; foreach (char c in System.IO.Path.GetInvalidFileNameChars()) safe = safe.Replace(c, '_');
            return System.IO.Path.Combine(folder, safe + "-r" + Math.Round(g.Radius) + "-v" + k.Version + "-c" + k.CellTexels + (painted ? "-p" : "-s") + "-" + h.ToString("x16") + ".hydro");
        }

        internal static string Describe()
        {
            int made = 0, making = 0, failed = 0;
            lock (_lock) foreach (var e in _made.Values) { if (e.Bytes != null) made++; else if (e.Failed) failed++; else making++; }
            return Note + "; " + made + " made, " + making + " being made, " + failed + " failed; last: " + LastNote;
        }

        /// <summary>The planet's painted climate from its definition, as the game holds it after loading (its rules' latitude
        /// already in sines and slope in cosines: MyPlanetGeneratorDefinition.Init, ConvertToSine / ConvertToCosine).</summary>
        static PaintedRules Rules(MyPlanetGeneratorDefinition gen, KeenGround g)
        {
            var r = new PaintedRules { MinHill = g.MinHill, MaxHill = g.MinHill + g.HeightRatio };
            r.DefaultMaterial = MaterialOf(gen.DefaultSurfaceMaterial);
            var used = new HashSet<string>(StringComparer.Ordinal); if (r.DefaultMaterial != null) used.Add(r.DefaultMaterial);
            if (gen.SurfaceMaterialTable != null)
                foreach (var d in gen.SurfaceMaterialTable) { string m = MaterialOf(d); if (m == null) continue; r.Custom[d.Value] = m; used.Add(m); }
            if (gen.MaterialGroups != null)
                foreach (var grp in gen.MaterialGroups)
                {
                    r.GroupName[grp.Value] = grp.Name;
                    if (grp.MaterialRules == null) continue;
                    foreach (var rule in grp.MaterialRules)
                    {
                        string m = MaterialOf(rule); if (m == null) continue; used.Add(m);
                        r.AddRuleConverted(grp.Value, rule.Height.Min, rule.Height.Max, rule.Latitude.Min, rule.Latitude.Max, rule.Slope.Min, rule.Slope.Max, m);
                    }
                }
            foreach (var m in used)
            {
                try { var vm = MyDefinitionManager.Static.GetVoxelMaterialDefinition(m); if (vm != null && vm.MaterialTypeName != null) r.MaterialType[m] = vm.MaterialTypeName; }
                catch (Exception) { }
            }
            if (gen.WeatherGenerators != null)
            {
                bool first = true;
                foreach (var wg in gen.WeatherGenerators)
                {
                    if (wg == null || wg.Weathers == null) { first = false; continue; }
                    var list = new List<KeyValuePair<string, int>>();
                    foreach (var w in wg.Weathers) list.Add(new KeyValuePair<string, int>(w.Name, w.Weight));
                    if (string.IsNullOrEmpty(wg.Voxel)) { if (first) r.PlanetWideWeather = list; }
                    else r.Weather[wg.Voxel] = list;
                    first = false;
                }
            }
            foreach (var def in MyDefinitionManager.Static.GetWeatherDefinitions())
                if (def != null) r.Kind[def.Id.SubtypeName] = PaintedRules.Classify(def.Id.SubtypeName, def.EffectName, def.TemperatureModifier);
            return r;
        }

        static string MaterialOf(MyPlanetMaterialDefinition d)
        {
            if (d == null) return null;
            if (d.Layers != null && d.Layers.Length > 0 && !string.IsNullOrEmpty(d.Layers[0].Material)) return d.Layers[0].Material;
            return string.IsNullOrEmpty(d.Material) ? null : d.Material;
        }
        }

    /// <summary>The material map as the game loaded it (MyPlanetMaterialProvider.m_materialMap: six byte faces, each read as
    /// MyCubemapData.GetValue(x, y) reads it, Data[(y + 1) * realResolution + x + 1]).</summary>
    internal sealed unsafe class GameMaterialMap : IMaterialMap
    {
        readonly byte*[] _data = new byte*[6]; readonly int[] _stride = new int[6]; readonly object[] _keep = new object[6];
        public int Res { get; private set; }
        public byte Value(int face, int x, int y) { return _data[face][(y + 1) * _stride[face] + x + 1]; }

        public static GameMaterialMap From(MyPlanetStorageProvider storage)
        {
            var prov = storage.Material; if (prov == null) return null;
            var fMap = typeof(MyPlanetMaterialProvider).GetField("m_materialMap", BindingFlags.Instance | BindingFlags.NonPublic);
            var cube = fMap != null ? fMap.GetValue(prov) : null; if (cube == null) return null;
            var faces = cube.GetType().GetProperty("Faces", BindingFlags.Instance | BindingFlags.Public).GetValue(cube, null) as Array;
            if (faces == null || faces.Length != 6) return null;
            var m = new GameMaterialMap();
            for (int i = 0; i < 6; i++)
            {
                object face = faces.GetValue(i); var t = face.GetType();
                var data = t.GetField("Data", BindingFlags.Instance | BindingFlags.Public).GetValue(face);
                m._data[i] = (byte*)Pointer.Unbox(data);
                m._stride[i] = (int)t.GetField("m_realResolution", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(face);
                m.Res = (int)t.GetProperty("Resolution", BindingFlags.Instance | BindingFlags.Public).GetValue(face, null);
                m._keep[i] = face;
                if (m._data[i] == null || m._stride[i] < m.Res) throw new InvalidOperationException("material map face " + i + " not readable");
            }
            return m;
        }
    }
}
