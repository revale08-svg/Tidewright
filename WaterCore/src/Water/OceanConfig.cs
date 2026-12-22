using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Xml;
using Sandbox.Game.World;
using Sandbox.ModAPI;
using VRageMath;

namespace HopelessWater
{
    // World-local settings. The ratio has the same meaning as Water Mod /wradius:
    // water radius = planet.MinimumRadius * ratio.
    internal static class OceanConfig
    {
        const string StoreName = "HopelessWater.oceans";
        internal const double DefaultTravelDensity = 1024;
        internal static bool AutoIce = true;
        internal static readonly Dictionary<long, double> Ratios = new Dictionary<long, double>();
        static readonly Dictionary<Vector3D, double> TravelDensities = new Dictionary<Vector3D, double>();
        // 2026-10-31 (Revale's gap list): the settings go to the players (WaterNet CONFIG). Version moves when they are loaded or saved on
        // the server; a player's plugin that has the server's (FromServer) does not read its own copy of the world over them.
        internal static int Version;
        internal static bool FromServer;
        static bool _workshopApplied;

        internal static string FileName()
        {
            var s = MySession.Static;
            return s != null && !string.IsNullOrEmpty(s.CurrentPath)
                ? Path.Combine(s.CurrentPath, Brand.Prefix + ".oceans") : null;
        }

        internal static void Load()
        {
            if (FromServer && HopelessWorlds.Net.Client) { Log.Line("ocean settings: the server's are in use (" + Ratios.Count + " planet ratio(s); auto ice " + AutoIce + ")"); return; }
            Version++;
            AutoIce = true; Ratios.Clear(); TravelDensities.Clear(); _workshopApplied = false;
            string[] lines = null;
            var utilities = MyAPIGateway.Utilities;
            try
            {
                if (utilities != null && utilities.FileExistsInWorldStorage(StoreName, typeof(OceanConfig)))
                {
                    using (var reader = utilities.ReadFileInWorldStorage(StoreName, typeof(OceanConfig)))
                        lines = reader.ReadToEnd().Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                    Log.Line("ocean settings: loaded from world storage");
                }
            }
            catch (Exception ex) { Log.Line("ocean settings: world-storage read failed -- " + ex); }
            if (lines == null)
            {
                // Pulsar recompiles source plugins into assemblies with changing identities. SE's
                // world-storage directory includes that identity, so a new build cannot see a file
                // written by the previous build through the API. Recover only this exact file from
                // this world's own older Hopeless Water storage directories.
                try
                {
                    var s = MySession.Static;
                    lines = RecoverPreviousStorage(s == null ? null : s.CurrentPath);
                    if (lines != null) Log.Line("ocean settings: recovered earlier source-build storage in this world");
                }
                catch (Exception ex) { Log.Line("ocean settings: source-build recovery failed -- " + ex); }
            }
            if (lines == null)
            {
                // Import the earlier loose file if it survived a save. The game can discard files
                // placed directly beside Sandbox.sbc; world storage is the supported durable route.
                string old = FileName();
                if (old != null && File.Exists(old))
                {
                    lines = File.ReadAllLines(old);
                    Log.Line("ocean settings: importing legacy save-folder file");
                }
            }
            if (lines == null) { Log.Line("ocean settings: none in this world"); return; }
            Parse(lines);
            Log.Line("ocean settings: restored " + Ratios.Count + " planet ratio(s); auto ice " + AutoIce);
            if (utilities != null && lines.Length > 0 && lines[0].IndexOf("# Hopeless Water", StringComparison.Ordinal) == 0)
            {
                // A surviving loose file is moved to supported storage on first load.
                try { if (!utilities.FileExistsInWorldStorage(StoreName, typeof(OceanConfig))) Save(); }
                catch (Exception ex) { Log.Line("ocean settings: legacy import could not be saved -- " + ex); }
            }
        }

        internal static string[] RecoverPreviousStorage(string worldPath)
        {
            if (string.IsNullOrEmpty(worldPath)) return null;
            string storage = Path.Combine(worldPath, "Storage");
            if (!Directory.Exists(storage)) return null;
            string newest = null;
            DateTime newestTime = DateTime.MinValue;
            foreach (string dir in Directory.GetDirectories(storage, "Hopeless Water_*"))
            {
                string candidate = Path.Combine(dir, StoreName);
                if (!File.Exists(candidate)) continue;
                DateTime modified = File.GetLastWriteTimeUtc(candidate);
                if (modified > newestTime) { newest = candidate; newestTime = modified; }
            }
            return newest == null ? null : File.ReadAllLines(newest);
        }

        internal static void Parse(IEnumerable<string> lines)
        {
            AutoIce = true; Ratios.Clear();
            foreach (string line in lines)
            {
                var p = line.Split('|');
                double ratio; long id;
                if (p.Length == 2 && p[0] == "auto") AutoIce = p[1] != "0";
                else if (p.Length == 3 && p[0] == "ocean" && long.TryParse(p[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out id)
                    && double.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out ratio) && Valid(ratio)) Ratios[id] = ratio;
            }
        }

        internal static bool Valid(double ratio) { return !double.IsNaN(ratio) && !double.IsInfinity(ratio) && ratio >= 0.1 && ratio <= 2.0; }

        internal static double TravelDensity(WaterSample sample)
        {
            double density;
            return sample.Hit && TravelDensities.TryGetValue(sample.Centre, out density) ? density : DefaultTravelDensity;
        }

        internal static void ReadWorkshopWater(TextReader reader, Dictionary<string, double> ratios,
            Dictionary<string, string> planetMaterials, Dictionary<string, double> densities)
        {
            var document = new XmlDocument { XmlResolver = null };
            document.Load(reader);
            foreach (XmlElement planet in document.SelectNodes("/WaterConfig/PlanetConfigs/PlanetConfig"))
            {
                string subtype = planet.GetAttribute("SubtypeId");
                if (subtype.Length == 0) continue;
                string material = planet.SelectSingleNode("WaterSettings/MaterialId")?.InnerText.Trim();
                planetMaterials[subtype] = string.IsNullOrEmpty(material) ? "Water" : material;
                double ratio;
                if (double.TryParse(planet.SelectSingleNode("WaterSettings/Radius")?.InnerText,
                    NumberStyles.Float, CultureInfo.InvariantCulture, out ratio) && Valid(ratio)) ratios[subtype] = ratio;
            }
            foreach (XmlElement material in document.SelectNodes("/WaterConfig/MaterialConfigs/MaterialConfig"))
            {
                string subtype = material.GetAttribute("SubtypeId");
                double density;
                if (subtype.Length > 0 && double.TryParse(material.SelectSingleNode("Density")?.InnerText,
                    NumberStyles.Float, CultureInfo.InvariantCulture, out density) && density > 0 && !double.IsInfinity(density))
                    densities[subtype] = density;
            }
        }

        // A planet mod's Data/WaterConfig.xml <Radius> is the same number as Water Mod /wradius:
        // sea radius in metres = planet.MinimumRadius * ratio. A ratio already saved for this world wins.
        internal static int AdoptWorkshopRadii()
        {
            if (_workshopApplied) return 0;
            var session = MyAPIGateway.Session;
            var utilities = MyAPIGateway.Utilities;
            if (session == null || utilities == null || session.Mods == null) return 0;
            var map = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            var planetMaterials = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var densities = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var mod in session.Mods)
            {
                try
                {
                    if (!utilities.FileExistsInModLocation("Data\\WaterConfig.xml", mod)) continue;
                    using (var reader = utilities.ReadFileInModLocation("Data\\WaterConfig.xml", mod))
                    {
                        if (reader != null) ReadWorkshopWater(reader, map, planetMaterials, densities);
                    }
                }
                catch (Exception ex) { Log.Line("ocean settings: WaterConfig skipped -- " + ex.Message); }
            }
            // No WaterConfig in the workshop item. The sea is the height where 10% of that
            // planet's height map is below the line, using the generator's HillParams.
            // EarthLike 2388951769: Min -0.01, Max 0.12. City-Planet 2919032687: Min -0.04, Max 0.035.
            var fromHeight = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!map.ContainsKey("EarthLike")) { map["EarthLike"] = 1.01856; fromHeight.Add("EarthLike"); }
            if (!map.ContainsKey("City-Planet")) { map["City-Planet"] = 1.01104; fromHeight.Add("City-Planet"); }
            if (map.Count == 0)
            {
                var early = Sandbox.Game.Entities.Planet.MyPlanets.GetPlanets();
                if (early != null && early.Count > 0) _workshopApplied = true;
                return 0;
            }
            var planets = Sandbox.Game.Entities.Planet.MyPlanets.GetPlanets();
            if (planets == null || planets.Count == 0) return 0;
            _workshopApplied = true;
            int added = 0;
            foreach (var planet in planets)
            {
                if (planet == null || planet.Generator == null) continue;
                string subtype = planet.Generator.Id.SubtypeName;
                string material;
                double density;
                if (!planetMaterials.TryGetValue(subtype, out material)) material = "Water";
                if (densities.TryGetValue(material, out density)) TravelDensities[planet.PositionComp.GetPosition()] = density;
                if (Ratios.ContainsKey(planet.EntityId)) continue;
                double ratio;
                if (!map.TryGetValue(subtype, out ratio)) continue;
                Ratios[planet.EntityId] = ratio;
                added++;
                string how = fromHeight.Contains(planet.Generator.Id.SubtypeName) ? "heightmap sea" : "Water Mod radius";
                Log.Line("ocean settings: " + planet.StorageName + " (" + planet.Generator.Id.SubtypeName + ") sea at its " + how + " " + ratio.ToString("0.00000", CultureInfo.InvariantCulture));
            }
            if (added > 0)
            {
                try { Save(); }
                catch (Exception ex) { Log.Line("ocean settings: workshop radii could not be saved -- " + ex.Message); }
            }
            return added;
        }

        internal static void Save()
        {
            var utilities = MyAPIGateway.Utilities;
            if (utilities == null || MySession.Static == null || string.IsNullOrEmpty(MySession.Static.CurrentPath))
                throw new IOException("ocean settings: world storage is unavailable");
            var lines = Format();
            using (var writer = utilities.WriteFileInWorldStorage(StoreName, typeof(OceanConfig)))
                foreach (var line in lines) writer.WriteLine(line);
            string receipt;
            using (var reader = utilities.ReadFileInWorldStorage(StoreName, typeof(OceanConfig))) receipt = reader.ReadToEnd();
            foreach (var line in lines) if (receipt.IndexOf(line, StringComparison.Ordinal) < 0)
                throw new IOException("ocean settings: world-storage readback differs from requested values");
            Log.Line("ocean settings: saved " + Ratios.Count + " planet ratio(s) to world storage");
            Version++;
        }

        internal static List<string> Format()
        {
            var lines = new List<string> { "# Hopeless Water; /wradius-compatible multiplier of planet.MinimumRadius", "auto|" + (AutoIce ? "1" : "0") };
            foreach (var pair in Ratios) lines.Add("ocean|" + pair.Key.ToString(CultureInfo.InvariantCulture) + "|" + pair.Value.ToString("R", CultureInfo.InvariantCulture));
            return lines;
        }
    }
}
