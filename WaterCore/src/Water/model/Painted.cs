// WHAT A PLANET'S MAKER PAINTED (Hopeless Worlds): the climate a planet declares about itself, place by place, read the way
// the game reads it -- any planet, Keen's or a mod's, with one biome or many. Game-free; filled from the game's definitions
// in game, and from the same files offline (lab).
//
// MEASURED from Sandbox.Game IL (2026-10-20):
// - The material map's channel 0 (red) holds the material value (MyPlanetTextureMapProvider.GetPlanetMaps; channel 1 is the
//   biome -- foliage only -- channel 2 the ore).
// - The surface material (MyPlanetMaterialProvider.GetLayeredMaterialForPosition): a value in the CustomMaterialTable is
//   that material; else the first rule of the ComplexMaterials group with that value that passes Check(height01, |sin lat|,
//   longitude, cos slope); else the DefaultSurfaceMaterial. height01 = (h - MinHill) / (MaxHill - MinHill); the rules'
//   degrees are converted at load (latitude to sines, mirrored; slope to cosines). The top layer is the surface.
// - The weather (MySectorWeatherComponent): the WeatherGenerator whose <Voxel> equals the surface material's
//   MaterialTypeName; a planet whose first generator names no voxel uses that one everywhere.
// So every place on every planet carries the weather its maker gave it: rain, snow, hail, dust, heat or none.
using System;
using System.Collections.Generic;

namespace HopelessWater.Model
{
    /// <summary>The weather a place gets, as shares of its generator's weights (they sum to 1 when Known).</summary>
    internal struct WeatherMix
    {
        public bool Known;                               // the planet declares weather for this place
        public double Rain, Snow, Hail, Dry, Hot, Calm;  // Dry: dust and sand; Hot: heat waves; Calm: wind, fog, clear
        public double Wet { get { return Rain + Snow + Hail; } }
        public void Add(WeatherMix o, double w)
        {
            if (!o.Known) return; Known = true;
            Rain += o.Rain * w; Snow += o.Snow * w; Hail += o.Hail * w; Dry += o.Dry * w; Hot += o.Hot * w; Calm += o.Calm * w;
        }
        public void Normalise()
        {
            double s = Rain + Snow + Hail + Dry + Hot + Calm; if (s <= 0) { Known = false; return; }
            Rain /= s; Snow /= s; Hail /= s; Dry /= s; Hot /= s; Calm /= s;
        }
    }

    internal enum WeatherKind { Calm, Rain, Snow, Hail, Dry, Hot }

    internal sealed class PaintedRules
    {
        internal sealed class Rule { public float HMin, HMax, SinLatMin, SinLatMax, CosSlopeMin, CosSlopeMax; public string Material; }

        public double MinHill, MaxHill;                                  // m over the radius (HillParams x R)
        public string DefaultMaterial;
        public readonly Dictionary<byte, string> Custom = new Dictionary<byte, string>();
        public readonly Dictionary<byte, List<Rule>> Groups = new Dictionary<byte, List<Rule>>();
        public readonly Dictionary<string, string> MaterialType = new Dictionary<string, string>(StringComparer.Ordinal);
        public readonly Dictionary<string, List<KeyValuePair<string, int>>> Weather = new Dictionary<string, List<KeyValuePair<string, int>>>(StringComparer.Ordinal);
        public List<KeyValuePair<string, int>> PlanetWideWeather;     // the first generator named no voxel
        public readonly Dictionary<string, WeatherKind> Kind = new Dictionary<string, WeatherKind>(StringComparer.Ordinal);
        public readonly Dictionary<byte, string> GroupName = new Dictionary<byte, string>();   // ComplexMaterials group names
        /// <summary>A maker marks a methane sea only by naming its material group so (Keen's Titan: "Methane sea", value 255).</summary>
        public bool IsMethane(byte value) { string n; return GroupName.TryGetValue(value, out n) && n != null && n.IndexOf("methane", StringComparison.OrdinalIgnoreCase) >= 0; }
        public int UnknownWeathers;                                      // weather names with no effect definition (counted, Calm)

        /// <summary>Add a ComplexMaterials rule from its degrees, converted the way the game converts them.</summary>
        public void AddRule(byte value, float hMin, float hMax, float latMinDeg, float latMaxDeg, float slopeMinDeg, float slopeMaxDeg, string material)
        {
            List<Rule> l; if (!Groups.TryGetValue(value, out l)) Groups[value] = l = new List<Rule>();
            l.Add(new Rule
            {
                HMin = hMin, HMax = hMax,
                SinLatMin = (float)Math.Sin(latMinDeg * Math.PI / 180), SinLatMax = (float)Math.Sin(latMaxDeg * Math.PI / 180),
                CosSlopeMin = (float)Math.Cos(slopeMaxDeg * Math.PI / 180), CosSlopeMax = (float)Math.Cos(slopeMinDeg * Math.PI / 180),
                Material = material
            });
        }

        /// <summary>Add a rule as the game holds it after loading: latitude already in sines (mirrored), slope in cosines
        /// (MyPlanetGeneratorDefinition.Init: ConvertToSine, ConvertToCosine -- the cosine's min is the steepest slope's).</summary>
        public void AddRuleConverted(byte value, float hMin, float hMax, float sinLatMin, float sinLatMax, float cosSlopeMin, float cosSlopeMax, string material)
        {
            List<Rule> l; if (!Groups.TryGetValue(value, out l)) Groups[value] = l = new List<Rule>();
            l.Add(new Rule { HMin = hMin, HMax = hMax, SinLatMin = sinLatMin, SinLatMax = sinLatMax, CosSlopeMin = cosSlopeMin, CosSlopeMax = cosSlopeMax, Material = material });
        }

        /// <summary>The surface material at a place (the game's own order of tests).</summary>
        public string SurfaceMaterial(byte value, double h, double sinLat, double cosSlope)
        {
            string m; if (Custom.TryGetValue(value, out m)) return m;
            List<Rule> l;
            if (Groups.TryGetValue(value, out l))
            {
                double h01 = (h - MinHill) / Math.Max(1e-9, MaxHill - MinHill), sl = Math.Abs(sinLat);
                foreach (var r in l)
                    if (h01 >= r.HMin && h01 <= r.HMax && sl >= r.SinLatMin && sl <= r.SinLatMax && cosSlope >= r.CosSlopeMin && cosSlope <= r.CosSlopeMax)
                        return r.Material;
            }
            return DefaultMaterial;
        }

        /// <summary>The weather a material gets on this planet.</summary>
        public WeatherMix MixFor(string material)
        {
            var mix = new WeatherMix();
            List<KeyValuePair<string, int>> list = PlanetWideWeather;
            if (list == null)
            {
                string type; if (material == null || !MaterialType.TryGetValue(material, out type)) type = material;
                if (type == null || !Weather.TryGetValue(type, out list)) return mix;
            }
            foreach (var kv in list)
            {
                WeatherKind k; if (!Kind.TryGetValue(kv.Key, out k)) k = WeatherKind.Calm;
                double w = Math.Max(0, kv.Value); mix.Known = true;
                switch (k) { case WeatherKind.Rain: mix.Rain += w; break; case WeatherKind.Snow: mix.Snow += w; break; case WeatherKind.Hail: mix.Hail += w; break; case WeatherKind.Dry: mix.Dry += w; break; case WeatherKind.Hot: mix.Hot += w; break; default: mix.Calm += w; break; }
            }
            mix.Normalise(); return mix;
        }

        /// <summary>What a weather effect is, from what it shows (its particle effect) and does (its temperature modifier):
        /// rain, snow and hail fall; dust and sand storms are dry; a heat wave is hot; wind, fog and clear skies are calm.</summary>
        public static WeatherKind Classify(string name, string effect, double tempModifier)
        {
            string s = ((effect ?? "") + " " + (name ?? "")).ToLowerInvariant();
            if (s.Contains("hail")) return WeatherKind.Hail;
            if (s.Contains("snow") || s.Contains("blizzard")) return WeatherKind.Snow;
            if (s.Contains("rain") || s.Contains("thunder")) return WeatherKind.Rain;
            if (s.Contains("sand") || s.Contains("dust") || s.Contains("marsstorm") || s.Contains("electricstorm")) return WeatherKind.Dry;
            if (s.Contains("heat")) return WeatherKind.Hot;
            return WeatherKind.Calm;
        }
    }

    /// <summary>A planet's material map (channel 0 of its six _mat images), one byte a texel.</summary>
    internal interface IMaterialMap { int Res { get; } byte Value(int face, int x, int y); }
}
