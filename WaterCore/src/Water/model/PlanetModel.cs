// THE PLANET MODEL (Hopeless Worlds, stage 3): one planet's climate, drainage and water, made from its own heightmap, its
// own definition and what its maker painted on it -- any planet, Keen's or a mod's, with one biome or many. No bake.
// Game-free (offline checks: lab/ModelCheck.cs).
//
// THE ORDER, as nature runs it:
//   1. CLIMATE per cell, two ways, then compared (owner, 2026-10-20: "both, compared"; the painted climate wins where it
//      speaks, and every disagreement is counted):
//      SCIENCE (Science.cs, each formula sourced): the planet's stated air density and gravity give its pressure at every
//      height (no air, or below water's triple point: no liquid; above the boiling point at that pressure: none either);
//      its temperature level, latitude (North 1981) and height (lapse rate) give the temperature and the year's swing;
//      precipitation follows the general circulation's zonal bands (GPCP); evaporation is Hargreaves (FAO-56); the land
//      gives back Fu's share of what falls (Budyko); snow below 1 C (Jennings 2018) melts and runs where the warmest
//      month is above freezing, and stays as ice where it is not (Koppen EF).
//      PAINTED (Painted.cs, read the way the game reads it): each place's surface material, from the material map and the
//      planet's own rules, carries the weather its maker gave it. Where the maker gave only dust, sand and heat it is dry;
//      where rain, snow or hail outweigh them it is wet; where snow is most of what falls it is cold.
//   2. DRAINAGE. Every cell drains to its lowest neighbour (D8 over the cube, across its edges); a cell with none is a pit.
//   3. HOLLOWS, the join tree: cells taken lowest first; where two hollows meet, that cell is their saddle.
//   4. LAKES by the water budget, bottom up the tree: a hollow fills until what leaves its water (evaporation off it, less
//      the rain on it, against the runoff its cells gave as land) equals what flows in. Full to its saddle: the rest spills
//      into the hollow beside it. Both full: one lake. A lake whose deepest point never thaws is ice.
//   5. THE SEA: the largest unfrozen lake over a share of the planet.
//   6. RIVERS: where the gathered flow passes a threshold, down the drainage net to the lake or sea they reach.
//   7. HAND-OVER: Hopeless Hydro's own manifest (HHYD v2).
//
// GAMEPLAY numbers are knobs (ModelKnobs) and say so; science numbers are in Science.cs with their sources.
using System;
using System.Collections.Generic;
using System.IO;
using VRageMath;

namespace HopelessWater.Model
{
    /// <summary>What the game says about a planet (MyPlanetGeneratorDefinition), as the model needs it. Keen's numbers win.</summary>
    internal sealed class PlanetFacts
    {
        public string Name = "planet";
        public bool Atmosphere = true;                   // HasAtmosphere
        public double AirDensity = 1.0;                  // Atmosphere/Density (MyPlanetAtmosphere's default is 1, IL)
        public double Gravity = 1.0;                     // SurfaceGravity, in g
        public int Temperature = 2;                      // DefaultSurfaceTemperature: 0 ExtremeFreeze .. 4 ExtremeHot (2 Cozy, Keen's default)
        public double HillMin = -0.01, HillMax = 0.12;   // HillParams (MinRadius = R (1 + HillMin))
    }

    internal sealed class ModelKnobs
    {
        // 2026-10-26 (owner: "there are valleys and places that rivers could exist on earthlike and alien planets. you just need to look at the
        // heightmap"; then "Climate decides"): 4 x 4 texels a cell (1,572,864 cells on a 2048-texel planet; a cell ~185 m on a 60 km planet), so the
        // drainage follows the valleys the heightmap has. 16 (740 m cells) merged valleys into hollows. MEASURED on EarthLike: 6.3-6.9 s (2 cores).
        public int CellTexels = 4;                       // GAMEPLAY (was 16, GaianProphesy 0.6.0)
        public double LevelStepC = 35;                   // GAMEPLAY: degrees C between Keen's temperature levels (Science.LevelMeanC)
        public double SeasonAmpC = 12;                   // GAMEPLAY: the year's half swing at the pole (North 1981: 8-16 C)
        public double DayRangeC = 12;                    // GAMEPLAY: the day's temperature range for Hargreaves where it is wet...
        public double DayRangeAridC = 18;                // ...and where it is dry (desert days swing more; UNCONFIRMED values)
        public double FuW = 2.6;                         // Budyko's curve (Zhang 2004)
        public double OpenWater = 1.2;                   // open-water evaporation over Hargreaves' reference: CALIBRATED to Lake Mead (USGS SIR 2013-5229, 1.98 m/yr measured; Hargreaves at 36.1 N, 20.3 C, an 18 C desert day: 1.65 m)
        public double SeaShare = 0.03;                   // GAMEPLAY: a lake over 3 % of the planet is its sea
        // 2026-10-26: a perennial creek, not a large river (was 1.0). MEASURED on EarthLike (science climate): runoff 0.187 m/yr, the largest flow
        // anywhere 3.4 m^3/s -- the planet is ~45,000 km^2 of surface cut into many basins, so 1 m^3/s needed a 168 km^2 catchment and allowed 458
        // river cells; 0.05 m^3/s (a catchment of ~8 km^2 at that runoff) gives 5,180, along the valleys.
        public double RiverQ60 = 0.05;                   // GAMEPLAY (owner, 2026-10-21: more rivers): m^3/s for a course to be a river on a 60 km
                                                         // planet; scaled with the planet's area (a catchment-size rule), never below Hydro's MinQ 0.01
        public double RiverQ = 1.0;                      // set per planet by Build
        public bool UsePainted = true;                   // compare with what the planet's maker painted (off: science alone, for the checks)
        // 2026-11-03 (rebuilt from Hopeless Water 0.10.2, whose source was lost): the climate's second pass over the sea.
        public bool SeaDatum = true;                     // heights for the climate are over the sea's level, not the planet's reference radius
        public bool PrecipVariety = true;                // rain spread by moisture recycling downwind of the sea (Variety), not one value per latitude
        public bool Continentality = true;               // inland, the warm month swings wider (Science.ContinentalHalfC)
        public double RecycleLengthEarthKm = 3000;       // the moisture-recycling length on Earth, scaled with the planet's radius
        public double PrecipFactorMin = 0.05;            // the driest a cell's rain can be made, as a share of its latitude's
        public int Version = 7;                          // bump on any change that moves water: a world pins it (3: the bloom, the owners; 4: the fine grid, creeks; 5: the sea fills its basin to the rim, 2026-10-29; 6: the sea datum and the rain spread, 7: continentality -- 0.10.2)
        // THE BLOOM (owner, 2026-10-21: "glowing algal water on alien ... by the science"). Glowing toxic plankton is real and
        // marine: Pyrodinium bahamense glows blue-green when stirred and makes saxitoxin; it is found above 20 psu and above
        // 22 C, densest in lagoons and bays with long residence (Wikipedia, Pyrodinium; JIRCAS: dinoflagellate blooms > ~23 C
        // in semi-closed bays). Fresh water almost never glows (UCSB bioluminescence FAQ). So a lake blooms where it is
        // salty (closed: it keeps its salts), warm, and still -- on the planets that carry it.
        public string[] BloomPlanets = { "Alien" };      // CHOSEN (owner): the planets whose water carries the bloom
        public double BloomMinC = 22;                    // MEASURED: Pyrodinium is found in water warmer than 22 C
        // THE OWNERS (owner, 2026-10-21): Hopeless Water draws the sea and every lake larger than one Hydro region; Hydro the rest.
        public double WaterOwnsAboveM2 = 1024.0 * 1024.0;   // MEASURED: Hydro's region, 1024 columns x 1 m (HydroSession.Size, Cell)
    }

    internal sealed class PlanetModel
    {
        public CellGrid G;
        public PlanetFacts Facts; public ModelKnobs K;
        public float[] TempC, WarmC, PrecipM, PetM, RunoffM; // per cell: mean and warmest-month C; m/yr
        public float[] LossM;                            // per cell: what open water here loses a year beyond the land's own balance (m)
        public byte[] Phase;                             // per cell: 0 liquid possible, 1 ice (never thaws), 2 no liquid (no air / boils)
        public WeatherMix[] Painted;                     // per cell: the weather its maker gave it (Known false: none declared)
        public float[] MethanePainted;                   // per cell: share painted as a methane sea (a material group named so)
        public byte[] Liquid;                            // per cell: 0 water, 1 methane (painted, or where only methane can be liquid)
        public int PaintedMethaneCells, ScienceMethaneCells;
        public double SunkInMethane;                     // m^3/s of water that reached a painted methane sea (it freezes there and sinks)
        public int PaintedDry, PaintedSemiArid, PaintedWet, PaintedCold, NoPaint, DisagreeDry, DisagreeWet, DisagreeCold;
        public double SurfacePa;                         // pressure at the datum (Pa)
        public int[] Down;                               // D8 receiver, -1 a pit
        public int Hollows;                              // the join tree's leaves: every pit (Down -1) begins exactly one
        public double[] Flow;                            // m^3/s gathered at the cell (runoff and lake spills)
        public float[] Water;                            // water surface height at the cell (m over the radius), NaN dry
        public int[] LakeOf;                             // lake index per wet cell, -1 dry
        public List<Lake> Lakes = new List<Lake>();
        public int Sea = -1;                             // the lake that is the sea, -1 none
        public double DatumM;                            // 0.10.2: the sea's level the climate measures heights from (0 on the first pass)
        public float[] ContinentK, PrecipFactor;         // 0.10.2: per cell, continentality (0-100) and the rain's share of its latitude's
        public string FirstPass = string.Empty;
        public string Report = "", ClimateReport = "";

        internal sealed class Lake { public int Node, Deepest; public double Level, Area, Inflow, Spill, Evap /* m^3/s off it */, MaxCell /* the most one cell gives off */; public bool Full, Frozen, Playa, Cut /* lost cells to a painted methane sea */; public byte Kind /* 0 water, 1 methane, 2 the bloom */; public bool PaintedFill; public int SaddleCell = -1, SpillTo = -1; }
        public const byte KindWater = 0, KindMethane = 1, KindBloom = 2;      // the liquid kinds (Hydro's Liquids: WaterKind, MethaneKind, BloomKind)
        public int Blooms;                                        // lakes the bloom took

        public static PlanetModel Build(IGround ground, PlanetFacts facts, ModelKnobs k) { return Build(ground, facts, k, null, null); }

        public static PlanetModel Build(IGround ground, PlanetFacts facts, ModelKnobs k, PaintedRules rules, IMaterialMap map)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var m = new PlanetModel { Facts = facts, K = k };
            m.G = new CellGrid(ground, k.CellTexels);
            k.RiverQ = Math.Max(0.01, k.RiverQ60 * (m.G.Radius / 60000) * (m.G.Radius / 60000));
            double tGrid = sw.Elapsed.TotalSeconds;
            if (k.UsePainted && rules != null && map != null) m.ReadPainted(ground, rules, map);
            double tPaint = sw.Elapsed.TotalSeconds - tGrid;
            m.Run();
            // 0.10.2: once the sea is known, the climate again -- heights over the sea's level, the rain spread downwind of it, and
            // the inland swing -- and the water steps after it as before.
            if ((k.SeaDatum || k.PrecipVariety) && k.Version >= 6 && m.Sea >= 0)
            {
                double level = m.Lakes[m.Sea].Level;
                m.DatumM = k.SeaDatum ? level : 0.0;
                if (k.PrecipVariety || (k.Continentality && k.Version >= 7))
                {
                    float[] pf = m.Variety(m.DatumM);
                    if (k.PrecipVariety) m.PrecipFactor = pf;
                    if (!k.Continentality || k.Version < 7) m.ContinentK = null;
                }
                m.ClimateStep();
                m.FirstPass = string.Format("climate again over the sea at {0:0} m", level);
            }
            m.Report = string.Format("{0}: {1:N0} cells in {2:0.00} s (grid {3:0.00} s, painted {4:0.00} s); {5} lakes ({6}), {7}; rivers over {8} m3/s: {9:N0} cells; {10} nodes, {11} passes",
                facts.Name, m.G.Count, sw.Elapsed.TotalSeconds, tGrid, tPaint, m.Lakes.Count, m.LakesSummary(), m.Sea >= 0 ? string.Format("a sea of {0:0.0} % at {1:0} m", 100 * m.Lakes[m.Sea].Area / m.TotalArea(), m.Lakes[m.Sea].Level) : "no sea",
                k.RiverQ, m.RiverCells(), m._nParent.Count, m._passes)
                + (m.FirstPass.Length > 0 ? "; " + m.FirstPass + ", datum " + m.DatumM.ToString("0") + " m, rain spread " + (m.PrecipFactor != null) : string.Empty);
            return m;
        }

        void Run() { ClimateStep(); DrainStep(); JoinTree(); Settle(); FillPaintedMethane(); FillSeaToRim(); BloomStep(); RiversStep(); }

        // 0.10.2 (ToothlessOneX's own rainfall/continentality code, recovered on 2026-11-03 from his own compiled HopelessWater 0.10.2 build after the original source file was lost; contains no Space Engineers or third-party code). On a 2048 x 1024 latitude-longitude grid, each row is
        // walked downwind from the sea (easterlies under 30 and over 60 degrees, westerlies between): air leaves the sea saturated,
        // its moisture decays over the recycling length and is capped by what the rising ground lets it hold (Clausius-Clapeyron,
        // SatVapourPa with the lapse rate), and what it loses falls as rain. Each row's rain is made relative to its mean, smoothed
        // over a tenth of the recycling length, and read back per cell (never under PrecipFactorMin). ContinentK is how far inland
        // a cell sits in the same walk (0 at the coast, towards 100 far inland).
internal float[] Variety(double datum)
        {
            int num = 2048;
            int num2 = 1024;
            float[] array = new float[num * num2];
            double radius = G.Radius;
            double num3 = K.RecycleLengthEarthKm * 1000.0 * radius / 6371000.0;
            double meanC = Science.LevelMeanC(Facts.Temperature, K.LevelStepC);
            double num4 = Science.LapseKPerM(Facts.Gravity);
            double[] array2 = new double[num];
            bool[] array3 = new bool[num];
            double[] array4 = new double[num];
            float[] array5 = new float[num * num2];
            for (int i = 0; i < num2; i++)
            {
                double num5 = Math.PI / 2.0 - ((double)i + 0.5) / (double)num2 * Math.PI;
                double num6 = Math.Abs(num5 * 180.0 / Math.PI);
                double sinLat = Math.Sin(num5);
                int num7 = ((!(num6 < 30.0) && !(num6 >= 60.0)) ? 1 : (-1));
                double num8 = Math.Max(1.0, Math.PI * 2.0 * radius * Math.Cos(num5) / (double)num);
                double num9 = Math.Exp((0.0 - num8) / num3);
                double num10 = Science.LatitudeC(meanC, sinLat);
                int num11 = -1;
                for (int j = 0; j < num; j++)
                {
                    double num12 = -Math.PI + ((double)j + 0.5) / (double)num * 2.0 * Math.PI;
                    int num13 = G.CellOf(new Vector3D(Math.Cos(num5) * Math.Sin(num12), Math.Sin(num5), (0.0 - Math.Cos(num5)) * Math.Cos(num12)));
                    array3[j] = LakeOf[num13] == Sea;
                    array2[j] = ((!array3[j]) ? Math.Max(0.0, (double)G.Elev[num13] - datum) : 0.0);
                    if (array3[j] && num11 < 0)
                    {
                        num11 = j;
                    }
                }
                int num14 = ((num11 >= 0) ? 1 : 2);
                if (num11 < 0)
                {
                    num11 = 0;
                }
                double num15 = 1.0;
                double num16 = Science.SatVapourPa(num10);
                double num17 = 1.0;
                for (int k = 0; k < num14; k++)
                {
                    for (int l = 0; l < num; l++)
                    {
                        int num18 = ((num11 + num7 * l) % num + num) % num;
                        double num19 = num15;
                        double val = Science.SatVapourPa(num10 - num4 * array2[num18]) / num16;
                        num15 = ((!array3[num18]) ? Math.Min(num15 * num9, val) : 1.0);
                        num17 = ((!array3[num18]) ? (num17 * num9) : 1.0);
                        array5[i * num + num18] = ((!array3[num18]) ? ((float)(100.0 * (1.0 - num17))) : 0f);
                        array4[num18] = ((!array3[num18]) ? (num19 - num15) : (1.0 - num9));
                    }
                }
                double num20 = 0.0;
                for (int m = 0; m < num; m++)
                {
                    num20 += array4[m];
                }
                double num21 = num20 / (double)num;
                for (int n = 0; n < num; n++)
                {
                    array[i * num + n] = (float)((!(num21 > 0.0)) ? 1.0 : (array4[n] / num21));
                }
            }
            double num22 = Math.PI * radius / (double)num2;
            double num23 = num3 / 10.0;
            double[] tmp = new double[Math.Max(num, num2) * 2 + 2];
            for (int num24 = 0; num24 < num2; num24++)
            {
                double d = Math.PI / 2.0 - ((double)num24 + 0.5) / (double)num2 * Math.PI;
                double num25 = Math.Max(1.0, Math.PI * 2.0 * radius * Math.Cos(d) / (double)num);
                int num26 = Math.Min(num / 8, Math.Max(0, (int)Math.Round(num23 / num25)));
                for (int num27 = 0; num27 < 3; num27++)
                {
                    if (num26 <= 0)
                    {
                        break;
                    }
                    BoxRow(array, num24 * num, num, num26, tmp);
                    BoxRow(array5, num24 * num, num, num26, tmp);
                }
            }
            int num28 = Math.Max(0, (int)Math.Round(num23 / num22));
            for (int num29 = 0; num29 < num; num29++)
            {
                if (num28 <= 0)
                {
                    break;
                }
                for (int num30 = 0; num30 < 3; num30++)
                {
                    BoxCol(array, num29, num, num2, num28, tmp);
                    BoxCol(array5, num29, num, num2, num28, tmp);
                }
            }
            for (int num31 = 0; num31 < num2; num31++)
            {
                double num32 = 0.0;
                for (int num33 = 0; num33 < num; num33++)
                {
                    num32 += (double)array[num31 * num + num33];
                }
                double num34 = num32 / (double)num;
                for (int num35 = 0; num35 < num; num35++)
                {
                    array[num31 * num + num35] = (float)((!(num34 > 0.0)) ? 1.0 : ((double)array[num31 * num + num35] / num34));
                }
            }
            float[] array6 = new float[G.Count];
            ContinentK = new float[G.Count];
            for (int num36 = 0; num36 < G.Count; num36++)
            {
                Vector3D vector3D = G.Dir[num36];
                double num37 = Math.Asin(Math.Max(-1.0, Math.Min(1.0, vector3D.Y)));
                double num38 = Math.Atan2(vector3D.X, 0.0 - vector3D.Z);
                int num39 = Math.Max(0, Math.Min(num2 - 1, (int)((0.5 - num37 / Math.PI) * (double)num2)));
                int num40 = Math.Max(0, Math.Min(num - 1, (int)((num38 + Math.PI) / (Math.PI * 2.0) * (double)num)));
                array6[num36] = (float)Math.Max(K.PrecipFactorMin, array[num39 * num + num40]);
                ContinentK[num36] = Math.Max(0f, Math.Min(100f, array5[num39 * num + num40]));
            }
            return array6;
        }


private static void BoxRow(float[] F, int o, int W, int b, double[] tmp)
        {
            double num = 0.0;
            for (int i = 0; i < W; i++)
            {
                num = (tmp[i + 1] = num + (double)F[o + i]);
            }
            tmp[0] = 0.0;
            double num2 = num;
            float[] array = new float[W];
            for (int j = 0; j < W; j++)
            {
                int num3 = j - b;
                int num4 = j + b + 1;
                double num5 = ((num3 >= 0 && num4 <= W) ? (tmp[num4] - tmp[num3]) : ((num3 >= 0) ? (num2 - tmp[num3] + tmp[num4 - W]) : (tmp[Math.Min(num4, W)] + (num2 - tmp[W + num3]))));
                array[j] = (float)(num5 / (double)(2 * b + 1));
            }
            Array.Copy(array, 0, F, o, W);
        }


private static void BoxCol(float[] F, int i, int W, int H, int b, double[] tmp)
        {
            double num = 0.0;
            tmp[0] = 0.0;
            for (int j = 0; j < H; j++)
            {
                num = (tmp[j + 1] = num + (double)F[j * W + i]);
            }
            for (int k = 0; k < H; k++)
            {
                int num2 = Math.Max(0, k - b);
                int num3 = Math.Min(H, k + b + 1);
                F[k * W + i] = (float)((tmp[num3] - tmp[num2]) / (double)(num3 - num2));
            }
        }


        public double TotalArea() { double a = 0; for (int c = 0; c < G.Count; c++) a += G.Area[c]; return a; }
        public int RiverCells() { int n = 0; for (int c = 0; c < G.Count; c++) if (float.IsNaN(Water[c]) && Flow[c] >= K.RiverQ) n++; return n; }
        string LakesSummary()
        {
            int full = 0, closed = 0, frozen = 0, playa = 0; foreach (var l in Lakes) { if (l.Full) full++; else closed++; if (l.Frozen) frozen++; if (l.Playa) playa++; }
            int water = 0; for (int l = 0; l < Lakes.Count; l++) if (OwnerOf(l) == 1) water++;
            return full + " spilling, " + closed + " closed, " + frozen + " frozen, " + playa + " playas, " + Blooms + " blooms; Hopeless Water draws " + water;
        }

        // ------------------------------------------------------------------------------------------------- 1a. painted
        /// <summary>Each cell's weather as its maker painted it: 4 x 4 places a cell, each one's surface material found the way
        /// the game finds it (material value, height, latitude, slope), its weather averaged.</summary>
        void ReadPainted(IGround g, PaintedRules rules, IMaterialMap map)
        {
            int n = G.Count, N = G.N, step = G.Step, res = G.Res, sub = Math.Max(1, step / 4);
            Painted = new WeatherMix[n]; MethanePainted = new float[n];
            var cache = new Dictionary<string, WeatherMix>(StringComparer.Ordinal);
            double mapScale = (double)map.Res / res;
            for (int f = 0; f < 6; f++)
                for (int j = 0; j < N; j++)
                    for (int i = 0; i < N; i++)
                    {
                        int c = G.Cell(f, i, j); var mix = new WeatherMix(); int cnt = 0, meth = 0;
                        for (int y = j * step + sub / 2; y < (j + 1) * step; y += sub)
                            for (int x = i * step + sub / 2; x < (i + 1) * step; x += sub)
                            {
                                double h = g.H(f, x, y);
                                double hx, hy; Cube.TexelSize(x, y, res, G.Radius, out hx, out hy);
                                double gx = (g.H(f, x + 1, y) - g.H(f, x - 1, y)) / (2 * hx), gy = (g.H(f, x, y + 1) - g.H(f, x, y - 1)) / (2 * hy);
                                double cosSlope = 1 / Math.Sqrt(1 + gx * gx + gy * gy);
                                double sinLat = Cube.TexelDir(f, x, y, res).Y;
                                byte v = map.Value(f, Math.Min(map.Res - 1, (int)(x * mapScale)), Math.Min(map.Res - 1, (int)(y * mapScale)));
                                if (rules.IsMethane(v)) meth++;
                                string mat = rules.SurfaceMaterial(v, h, sinLat, cosSlope) ?? "";
                                WeatherMix w; if (!cache.TryGetValue(mat, out w)) cache[mat] = w = rules.MixFor(mat);
                                mix.Add(w, 1); cnt++;
                            }
                        if (mix.Known) mix.Normalise();
                        Painted[c] = mix; MethanePainted[c] = cnt > 0 ? (float)meth / cnt : 0;
                    }
        }

        // ------------------------------------------------------------------------------------------------- 1b. climate
        void ClimateStep()
        {
            int n = G.Count;
            TempC = new float[n]; WarmC = new float[n]; PrecipM = new float[n]; PetM = new float[n]; RunoffM = new float[n]; LossM = new float[n]; Phase = new byte[n]; Liquid = new byte[n];
            double mean = Science.LevelMeanC(Facts.Temperature, K.LevelStepC);
            double rho = Facts.Atmosphere ? Math.Max(0, Facts.AirDensity) : 0;
            SurfacePa = Science.SurfacePressurePa(rho, mean);
            var raByBand = new Dictionary<int, double>();
            for (int c = 0; c < n; c++)
            {
                double sinLat = Math.Max(-1, Math.Min(1, G.Dir[c].Y)), lat = Math.Asin(sinLat), latDeg = lat * 180 / Math.PI, z = G.Elev[c] - DatumM;   // 0.10.2: over the sea's level
                // ---- science
                double T = Science.LatitudeC(mean, sinLat) - Science.LapseKPerM(Facts.Gravity) * z;
                double warm = T + Math.Max(Science.SeasonHalfC(sinLat, K.SeasonAmpC),   // 0.10.2: inland the warm month swings wider
                    ContinentK == null || LakeOf[c] == Sea ? 0.0 : Science.ContinentalHalfC(sinLat, ContinentK[c]));
                double pa = Science.PressureAtPa(SurfacePa, z, mean, Facts.Gravity);
                double boil = Science.BoilingC(pa);
                double P = rho > 0 ? Science.ZonalPrecipM(latDeg) * (PrecipFactor == null ? 1f : PrecipFactor[c]) : 0;   // 0.10.2: spread by Variety
                int band = (int)Math.Round(latDeg * 2); double ra;
                if (!raByBand.TryGetValue(band, out ra)) raByBand[band] = ra = Science.RaYear(band / 2.0 * Math.PI / 180);
                double pet = Science.HargreavesM(T, K.DayRangeC, ra);
                // ---- what the maker painted, where it speaks; it wins locally, and disagreement is counted. Cold first (it
                // changes the temperature, and with it the evaporation the moisture tests are made against).
                if (Painted != null)
                {
                    var w = Painted[c];
                    if (!w.Known) NoPaint++;
                    else
                    {
                        double dry = w.Dry + w.Hot;
                        if (w.Snow > w.Rain && w.Snow > 0)
                        {
                            PaintedCold++; if (T > 10) DisagreeCold++;
                            T = Math.Min(T, 0); warm = Math.Min(warm, Science.SeasonHalfC(sinLat, K.SeasonAmpC));
                        }
                        bool arid = w.Wet <= 0 && dry > 0;
                        pet = Science.HargreavesM(T, arid ? K.DayRangeAridC : K.DayRangeC, ra);   // a desert's days swing wider
                        double ai = pet > 0 ? P / pet : double.PositiveInfinity;
                        if (arid)
                        {
                            PaintedDry++; if (ai > Science.AiSemiArid) DisagreeDry++;
                            P = Math.Min(P, Science.AiArid * pet);                        // arid at most (UNEP)
                        }
                        else if (w.Wet > 0 && w.Wet >= dry)
                        {
                            PaintedWet++; if (ai < Science.AiArid) DisagreeWet++;
                            P = Math.Max(P, Science.AiHumid * pet);                       // humid at least (UNEP)
                        }
                        else if (w.Wet > 0)
                        {
                            PaintedSemiArid++; if (ai > Science.AiHumid) DisagreeDry++;
                            P = Math.Min(P, Science.AiSemiArid * pet);                    // mostly dry, a little falls: semi-arid at most (UNEP)
                        }
                    }
                }
                if (rho <= 0) P = 0;
                // ---- phase and runoff
                byte phase = 0;
                if (pa <= Science.TriplePointPa || T >= boil) phase = 2;                  // no liquid water can stand here
                else if (warm <= Science.FreezeC) phase = 1;                               // it never thaws: what falls stays as ice
                // ---- methane: liquid where the place lies between methane's melting point and its boil at this pressure
                // (NIST) -- far colder than any water can be liquid, so the two never share a place; there the cycle is
                // methane's, its evaporation set by the corresponding-states rule (Science.MethaneEquivalentC)
                double tK = T + 273.15;
                if (rho > 0 && pa > Science.MethaneTripleBar * 1e5 && tK >= Science.MethaneMeltK && tK < Science.MethaneBoilK(pa))
                {
                    Liquid[c] = 1; ScienceMethaneCells++; phase = 0;
                    pet = Science.HargreavesM(Science.MethaneEquivalentC(tK, pa), K.DayRangeC, ra);
                }
                // a place painted as a methane sea: the sea is filled after (FillPaintedMethane); water that reaches it
                // freezes in the cold liquid and sinks (ice is twice methane's density), so for water it takes all that arrives
                if (MethanePainted != null && MethanePainted[c] >= 0.5f) { Liquid[c] = 1; PaintedMethaneCells++; phase = 2; }
                double evapShare = Science.FuEvapShare(pet, P, K.FuW);
                double R = phase == 0 ? P * (1 - evapShare) : 0;
                double lakeE = K.OpenWater * pet;                                          // open water gives back more than land (calibrated)
                // water reaching ground that never thaws freezes there and stays (ice, not a lake); where no liquid can stand at all it is
                // lost to the air: both take all that arrives (GAMEPLAY: the ice itself is drawn by whoever draws ice, not by Hydro)
                double loss = phase != 0 ? 1000 : Math.Max(0, lakeE - P + R);
                TempC[c] = (float)T; WarmC[c] = (float)warm; PrecipM[c] = (float)P; PetM[c] = (float)pet; RunoffM[c] = (float)R; LossM[c] = (float)loss; Phase[c] = phase;
            }
            ClimateReport = string.Format("pressure {0:0.0} kPa at the datum, mean {1:0.0} C; painted: {2} dry, {9} semi-arid, {3} wet, {4} cold, {5} undeclared; disagreements (science vs painted): {6} wet-but-painted-dry, {7} arid-but-painted-wet, {8} warm-but-painted-cold",
                SurfacePa / 1000, mean, PaintedDry, PaintedWet, PaintedCold, Painted == null ? n : NoPaint, DisagreeDry, DisagreeWet, DisagreeCold, PaintedSemiArid);
        }

        // ------------------------------------------------------------------------------------------------- 2. drainage
        void DrainStep()
        {
            // downhill in the order the hollows are built from (height, then the sort's rank): on a flat every cell still has
            // a way down, to the cell its hollow started from -- so water never ends on a flat beside the lake that holds it
            int n = G.Count; Down = new int[n]; var order = SortedCells(); var rank = new int[n];
            for (int q = 0; q < n; q++) rank[order[q]] = q;
            for (int c = 0; c < n; c++)
            {
                int best = -1; float bh = G.Elev[c]; int br = rank[c];
                for (int q = 0; q < 8; q++)
                {
                    int k = G.Nb[c * 8 + q]; if (k < 0) continue;
                    if (G.Elev[k] < bh || (G.Elev[k] == bh && rank[k] < br)) { bh = G.Elev[k]; br = rank[k]; best = k; }
                }
                Down[c] = best;                                                    // -1: the cell a hollow starts from
            }
        }

        // ------------------------------------------------------------------------------------------------- 3. the join tree
        // Nodes: a leaf is one hollow from its pit; a merge node joins two (a, b) at its saddle cell. A node's id is always
        // higher than its children's, so ascending ids are a bottom-up order. Every cell of a node's subtree lies at or
        // below its spill height (its parent's saddle), since cells are taken lowest first.
        int[] _cellNode;
        List<int> _nParent = new List<int>(), _nA = new List<int>(), _nB = new List<int>(), _nSaddle = new List<int>(), _nIntoA = new List<int>(), _nIntoB = new List<int>(), _nMin = new List<int>();
        List<double> _nArea = new List<double>(), _nEA = new List<double>();   // area, and evaporation off it as open water (m^3/s)
        List<List<int>> _nOwn = new List<List<int>>();                         // cells taken into the node itself, ascending

        void JoinTree()
        {
            int n = G.Count; var order = SortedCells();
            var uf = new int[n]; for (int c = 0; c < n; c++) uf[c] = -1;
            var compNode = new int[n]; _cellNode = new int[n];
            var roots = new List<int>(8);
            foreach (int c in order)
            {
                roots.Clear();
                for (int q = 0; q < 8; q++) { int k = G.Nb[c * 8 + q]; if (k < 0 || uf[k] < 0) continue; int r = Find(uf, k); if (!roots.Contains(r)) roots.Add(r); }
                uf[c] = c;
                if (roots.Count == 0) { int nd = NewNode(c, -1, -1); compNode[c] = nd; AddCell(nd, c); Hollows++; continue; }
                // a cell meeting one hollow joins it; meeting several, it is their saddle: it belongs to the merge, never
                // to the hollows below it (it stands at their spill height and can never be under their water)
                int r0 = roots[0];
                for (int q = 1; q < roots.Count; q++)
                {
                    int ra = Find(uf, r0), rb = roots[q]; if (ra == rb) continue;
                    int na = compNode[ra], nb = compNode[rb];
                    int nd = NewNode(G.Elev[_nMin[na]] <= G.Elev[_nMin[nb]] ? _nMin[na] : _nMin[nb], na, nb);
                    _nSaddle[nd] = c; _nIntoA[nd] = LowestNbIn(uf, c, ra); _nIntoB[nd] = LowestNbIn(uf, c, rb);
                    _nParent[na] = nd; _nParent[nb] = nd; _nArea[nd] = _nArea[na] + _nArea[nb]; _nEA[nd] = _nEA[na] + _nEA[nb];
                    uf[rb] = ra; compNode[ra] = nd;
                }
                int rr = Find(uf, r0); uf[c] = rr; AddCell(compNode[rr], c);
            }
        }
        int LowestNbIn(int[] uf, int c, int root)
        {
            int best = -1;
            for (int z = 0; z < 8; z++) { int k = G.Nb[c * 8 + z]; if (k >= 0 && k != c && uf[k] >= 0 && Find(uf, k) == root && (best < 0 || G.Elev[k] < G.Elev[best])) best = k; }
            return best;
        }
        int[] SortedCells()
        {
            int n = G.Count; var order = new int[n]; for (int c = 0; c < n; c++) order[c] = c;
            var key = new float[n]; Array.Copy(G.Elev, key, n); Array.Sort(key, order); return order;
        }
        static int Find(int[] uf, int x) { while (uf[x] != x) { uf[x] = uf[uf[x]]; x = uf[x]; } return x; }
        int NewNode(int minCell, int a, int b)
        {
            int id = _nParent.Count; _nParent.Add(-1); _nA.Add(a); _nB.Add(b); _nSaddle.Add(-1); _nIntoA.Add(-1); _nIntoB.Add(-1); _nMin.Add(minCell); _nArea.Add(0); _nEA.Add(0); _nOwn.Add(new List<int>());
            return id;
        }
        void AddCell(int nd, int c) { _nOwn[nd].Add(c); _nArea[nd] += G.Area[c]; _nEA[nd] += CellEA(c); _cellNode[c] = nd; }
        /// <summary>What this cell would lose were it open water, m^3/s (evaporation off it, less the rain on it, plus the runoff it gave as land).</summary>
        double CellEA(int c) { return LossM[c] / (365.25 * 86400) * G.Area[c]; }
        bool Leaf(int nd) { return _nA[nd] < 0; }
        public double SpillOf(Lake l) { return SpillHeight(l.Node); }
        double SpillHeight(int nd) { int p = _nParent[nd]; return p < 0 ? double.PositiveInfinity : G.Elev[_nSaddle[p]]; }
        void Cells(int nd, List<int> into)
        {
            var st = new Stack<int>(); st.Push(nd);
            while (st.Count > 0) { int x = st.Pop(); into.AddRange(_nOwn[x]); if (_nA[x] >= 0) { st.Push(_nA[x]); st.Push(_nB[x]); } }
        }
        /// <summary>The leaf holding a node's lowest point (where water arriving anywhere in it ends up first).</summary>
        int DeepestLeaf(int nd) { while (!Leaf(nd)) nd = G.Elev[_nMin[_nA[nd]]] <= G.Elev[_nMin[_nB[nd]]] ? _nA[nd] : _nB[nd]; return nd; }
        /// <summary>The leaf that water entering at a cell runs down into.</summary>
        int LandingLeaf(int cell) { int guard = 0; while (Down[cell] >= 0 && guard++ < 1000000) cell = Down[cell]; return DeepestLeaf(_cellNode[cell]); }

        // ------------------------------------------------------------------------------------------------- 4. lakes
        // Steady state, per node: In = water arriving (m^3/s), E = evaporation off open water (m/s). A hollow is FULL when
        // In > E x its area at the spill height; its excess crosses the saddle into the hollow beside it (a push, landing
        // where that water runs). Both hollows full: one lake (the merge node), full in turn by the same test. Pushes only
        // grow, so repeating the bottom-up pass until no push changes reaches the fixed point.
        double[] _in, _exc, _push; bool[] _full; int _passes;
        void Settle()
        {
            int n = G.Count, nn = _nParent.Count;
            var acc = new double[n]; var order = SortedCells();
            for (int c = 0; c < n; c++) acc[c] = RunoffM[c] * G.Area[c] / (365.25 * 86400);
            for (int q = n - 1; q >= 0; q--) { int c = order[q]; if (Down[c] >= 0) acc[Down[c]] += acc[c]; }
            var ext = new double[nn];
            for (int c = 0; c < n; c++) if (Down[c] < 0 && acc[c] > 0) ext[DeepestLeaf(_cellNode[c])] += acc[c];
            _in = new double[nn]; _exc = new double[nn]; _push = new double[nn]; _full = new bool[nn];
            var landA = new int[nn]; var landB = new int[nn];
            for (int nd = 0; nd < nn; nd++) if (!Leaf(nd)) { landA[nd] = LandingLeaf(_nIntoA[nd]); landB[nd] = LandingLeaf(_nIntoB[nd]); }
            bool changed = true; _passes = 0;
            while (changed && _passes < 100000)
            {
                changed = false; _passes++;
                for (int nd = 0; nd < nn; nd++)
                {
                    if (Leaf(nd)) _in[nd] = ext[nd];
                    else
                    {
                        int a = _nA[nd], b = _nB[nd];
                        _in[nd] = _in[a] + _in[b] - _push[nd];
                        if (!(_full[a] && _full[b]))
                        {
                            _full[nd] = false; _exc[nd] = 0;
                            if (_full[a] != _full[b])
                            {
                                double want = _full[a] ? _exc[a] : _exc[b];
                                if (want > _push[nd] * (1 + 1e-9) + 1e-12)
                                { ext[_full[a] ? landB[nd] : landA[nd]] += want - _push[nd]; _push[nd] = want; changed = true; }
                            }
                            continue;
                        }
                    }
                    bool root = _nParent[nd] < 0;
                    _full[nd] = !root && _in[nd] > 0 && _in[nd] > _nEA[nd];
                    _exc[nd] = _full[nd] ? _in[nd] - _nEA[nd] : 0;
                }
            }
            Water = new float[n]; LakeOf = new int[n];
            for (int c = 0; c < n; c++) { Water[c] = float.NaN; LakeOf[c] = -1; }
            MarkLakes();
            PickSea();
        }

        /// <summary>The sea: the largest standing liquid (never ice, never a salt flat), if it covers SeaShare of the planet.</summary>
        void PickSea()
        {
            double total = TotalArea(), best = 0; Sea = -1;
            for (int l = 0; l < Lakes.Count; l++) if (!Lakes[l].Frozen && !Lakes[l].Playa && Lakes[l].Area > best) { best = Lakes[l].Area; Sea = l; }
            if (Sea >= 0 && best < K.SeaShare * total) Sea = -1;
        }
        /// <summary>A lake that does not fill its hollow: below its children (both full, to the saddle) it covers all of
        /// them; above, the node's own cells, lowest first, until evaporation off the water matches what arrives. Returns
        /// how many own cells it covers (the last one is the one that tips the balance).</summary>
        int CoverFor(int nd, double inflow)
        {
            double ea = Leaf(nd) ? 0 : _nEA[_nA[nd]] + _nEA[_nB[nd]];
            var own = _nOwn[nd];
            if (ea >= inflow) return 0;
            for (int q = 0; q < own.Count; q++) { ea += CellEA(own[q]); if (ea >= inflow) return q + 1; }
            return own.Count;
        }
        void MarkLakes()
        {
            var stack = new Stack<int>(); var cs = new List<int>();
            for (int nd = 0; nd < _nParent.Count; nd++) if (_nParent[nd] < 0) stack.Push(nd);
            while (stack.Count > 0)
            {
                int nd = stack.Pop();
                if (!Leaf(nd) && !(_full[_nA[nd]] && _full[_nB[nd]])) { stack.Push(_nA[nd]); stack.Push(_nB[nd]); continue; }
                if (_in[nd] <= 0) continue;
                cs.Clear(); double h;
                if (_full[nd]) { Cells(nd, cs); h = SpillHeight(nd); }
                else
                {
                    if (!Leaf(nd)) { Cells(_nA[nd], cs); Cells(_nB[nd], cs); }
                    int k = CoverFor(nd, _in[nd]), own = _nOwn[nd].Count;
                    for (int q = 0; q < k; q++) cs.Add(_nOwn[nd][q]);
                    // the surface: between the last cell under water and the next (the saddle above it if none)
                    double top = k > 0 ? G.Elev[_nOwn[nd][k - 1]] : G.Elev[_nSaddle[nd]];
                    double next = k < own ? G.Elev[_nOwn[nd][k]] : Math.Min(SpillHeight(nd), top + 1);
                    h = Math.Min(SpillHeight(nd), 0.5 * (top + next));
                }
                if (cs.Count == 0) continue;
                int idx = Lakes.Count; double area = 0, ea = 0, maxEA = 0;
                foreach (int c in cs) { Water[c] = (float)Math.Max(h, G.Elev[c]); LakeOf[c] = idx; area += G.Area[c]; double e = CellEA(c); ea += e; maxEA = Math.Max(maxEA, e); }
                var lk = new Lake { Node = nd, Level = h, Deepest = _nMin[nd], Full = _full[nd], Spill = _exc[nd], Inflow = _in[nd], Area = area, Evap = ea, MaxCell = maxEA };
                lk.Kind = Liquid[lk.Deepest];                         // the liquid its deepest point holds
                lk.Frozen = Phase[lk.Deepest] == 1;                   // its deepest point never thaws (Koppen EF)
                // a closed lake in an arid place (AI = P/PET < 0.2 at its deepest point, UNEP) is a playa: it fills in the wet
                // season and dries in the dry one -- a salt flat, handed to Hydro dry (the spec's "Salt flats / playas")
                lk.Playa = !lk.Full && !lk.Frozen && PetM[lk.Deepest] > 0 && PrecipM[lk.Deepest] <= Science.AiArid * PetM[lk.Deepest] * 1.0001;
                if (lk.Full) { int p = _nParent[nd]; lk.SaddleCell = _nSaddle[p]; lk.SpillTo = _nA[p] == nd ? _nIntoB[p] : _nIntoA[p]; }
                Lakes.Add(lk);
            }
        }

        // ------------------------------------------------------------------------------------------------- 5a. the sea fills its basin
        /// <summary>2026-10-29 (owner: "the water I was in ... was only about 6 foot deep and stretched for miles. it should have been
        /// higher. played more like a swamp than a sea"). THE SEA IS NOT HELD BY THE WATER BUDGET. A lake with no outlet stops where the
        /// evaporation off it matches what flows in -- that is right for a lake. The sea is different: what evaporates off it is the
        /// planet's own rain (the water cycle is closed over the whole planet), so it comes back; a planet's sea is set by the water the
        /// planet holds, and fills its basin. MEASURED on EarthLike (test/SeaProbe, test/SeaFile): the budget left the game's sea at
        /// +945.8 m (painted climate), 93 m below its basin's rim at +1039.7 m, its edge out on a flat plain -- wide shallows; the
        /// science climate alone already gave +1038.9 m, 0.8 m under the rim. Here the sea's basin is filled to its rim (its node's
        /// spill height); the lakes inside that basin become part of the sea. A sea with no rim (the planet's last basin) keeps its
        /// level. A painted methane sea (no node) is the maker's size and is left as it is.</summary>
        void FillSeaToRim()
        {
            if (Sea < 0 || K.Version < 5) return;                         // (version 3, GaianProphesy's port, and 4 keep the budget's sea)
            var L = Lakes[Sea]; if (L.Full || L.Node < 0 || L.Kind != KindWater) return;
            double h = SpillHeight(L.Node); if (double.IsInfinity(h) || h <= L.Level) return;
            var cs = new List<int>(); Cells(L.Node, cs);
            SeaRaisedM = h - L.Level;
            TakeIntoSea(cs, h);
        }

        /// <summary>2026-10-29 (owner, asked: "Full basin" -- +1,039.7 m on EarthLike): the game's sea at the level the SCIENCE climate gives it.
        /// The painted climate is the maker's word on local weather (where it is dry, wet, cold), not on how much water the planet holds;
        /// read with it, EarthLike's budget stopped the sea at +945.8 m in a side basin whose rim is +946.2 m. WaterModel builds the planet
        /// a second time with the science climate alone and hands its sea's level (filled to its basin's rim) and deepest cell here: the
        /// sea floods out from its own cells through every neighbour lower than that level. If the flood does not reach the science sea's
        /// deepest cell it is another body, and nothing is changed. Returns the metres raised (0: not changed).</summary>
        public double RaiseSea(double level, int scienceDeepest)
        {
            if (Sea < 0 || K.Version < 5) return 0;
            var L = Lakes[Sea]; if (L.Kind != KindWater || level <= L.Level + 1e-3) return 0;
            int n = G.Count; var seen = new bool[n]; var q = new Queue<int>(); var cs = new List<int>();
            for (int c = 0; c < n; c++) if (LakeOf[c] == Sea) { seen[c] = true; q.Enqueue(c); }
            while (q.Count > 0) { int c = q.Dequeue(); if (LakeOf[c] != Sea && G.Elev[c] >= level) continue; cs.Add(c); for (int k = 0; k < 8; k++) { int b = G.Nb[c * 8 + k]; if (b >= 0 && !seen[b]) { seen[b] = true; q.Enqueue(b); } } }
            if (scienceDeepest < 0 || scienceDeepest >= n || !seen[scienceDeepest] || !cs.Contains(scienceDeepest)) { SeaRaiseNote = "the science climate's sea is another body: the sea kept at " + L.Level.ToString("0.0") + " m"; return 0; }
            double raised = level - L.Level;
            TakeIntoSea(cs, level);
            SeaRaisedM += raised; SeaRaiseNote = "the sea raised " + raised.ToString("0.0") + " m to the science climate's level, " + level.ToString("0.0") + " m (its basin full to the rim), " + SeaLakesMerged + " lakes taken in";
            return raised;
        }
        public string SeaRaiseNote = "";

        /// <summary>These cells are the sea's, at level h; the lakes among them are taken in (out of the table, the rest renumbered).</summary>
        void TakeIntoSea(List<int> cs, double h)
        {
            var L = Lakes[Sea];
            var gone = new HashSet<int>(); double area = 0, ea = 0, maxEA = 0;
            foreach (int c in cs) { int l = LakeOf[c]; if (l >= 0 && l != Sea) gone.Add(l); }
            foreach (int c in cs) { Water[c] = (float)Math.Max(h, G.Elev[c]); LakeOf[c] = Sea; }
            for (int c = 0; c < G.Count; c++) if (LakeOf[c] == Sea) { area += G.Area[c]; double e = CellEA(c); ea += e; maxEA = Math.Max(maxEA, e); }
            SeaLakesMerged += gone.Count;
            L.Level = h; L.Area = area; L.Evap = ea; L.MaxCell = maxEA;
            if (gone.Count == 0) return;
            // the lakes the sea took in: out of the table (as the methane seas drop the lakes they swallow), the rest renumbered
            var keep = new List<Lake>(); var remap = new int[Lakes.Count];
            for (int l = 0; l < Lakes.Count; l++) { if (gone.Contains(l)) { remap[l] = -1; continue; } remap[l] = keep.Count; keep.Add(Lakes[l]); }
            for (int c = 0; c < G.Count; c++) { int l = LakeOf[c]; if (l >= 0) LakeOf[c] = remap[l]; }
            Sea = remap[Sea]; Lakes = keep;
        }
        public double SeaRaisedM; public int SeaLakesMerged;              // what FillSeaToRim did (the log, the checks)

        // ------------------------------------------------------------------------------------------------- 5b. painted methane seas
        /// <summary>Every region its maker painted as a methane sea becomes one: its basin filled, lowest first, until the liquid
        /// covers as much ground as was painted (the painted area is the maker's statement of the sea's size). The painted
        /// sea wins over any water there; water lakes it covers lose those cells.</summary>
        public void FillPaintedMethane()
        {
            if (MethanePainted == null || PaintedMethaneCells == 0) return;
            int n = G.Count; var comp = new int[n]; for (int c = 0; c < n; c++) comp[c] = -1;
            var comps = new List<List<int>>(); var st = new Stack<int>();
            for (int c = 0; c < n; c++)
            {
                if (comp[c] >= 0 || MethanePainted[c] < 0.5f) continue;
                var list = new List<int>(); comp[c] = comps.Count; st.Push(c);
                while (st.Count > 0) { int x = st.Pop(); list.Add(x); for (int q = 0; q < 8; q++) { int k = G.Nb[x * 8 + q]; if (k >= 0 && comp[k] < 0 && MethanePainted[k] >= 0.5f) { comp[k] = comps.Count; st.Push(k); } } }
                comps.Add(list);
            }
            // lowest-first, so a sea that swallows a higher painted region takes it in
            var lowest = new int[comps.Count]; var orderC = new int[comps.Count];
            for (int i = 0; i < comps.Count; i++) { orderC[i] = i; int lo = comps[i][0]; foreach (int x in comps[i]) if (G.Elev[x] < G.Elev[lo]) lo = x; lowest[i] = lo; }
            Array.Sort(orderC, (a, b) => G.Elev[lowest[a]].CompareTo(G.Elev[lowest[b]]));
            var meth = new int[n]; for (int c = 0; c < n; c++) meth[c] = -1;
            var seas = new List<Lake>(); var seaCells = new List<List<int>>();
            foreach (int ci in orderC)
            {
                if (meth[lowest[ci]] >= 0) continue;                                    // already under an earlier sea
                double target = 0; foreach (int x in comps[ci]) target += G.Area[x];
                var pq = new SortedSet<long>(); var seen = new HashSet<int>(); var cells = new List<int>();
                Func<int, long> key = x => ((long)Math.Round((G.Elev[x] + 1e6) * 1000) << 21) | (uint)x;   // lowest first, ties by index (cells < 2^21)
                pq.Add(key(lowest[ci])); seen.Add(lowest[ci]);
                double area = 0, level = G.Elev[lowest[ci]];
                while (pq.Count > 0 && area < target)
                {
                    long top = pq.Min; pq.Remove(top); int x = (int)(top & 0x1FFFFF);
                    if (meth[x] >= 0) continue;
                    cells.Add(x); area += G.Area[x]; level = G.Elev[x];
                    for (int q = 0; q < 8; q++) { int k = G.Nb[x * 8 + q]; if (k >= 0 && seen.Add(k)) pq.Add(key(k)); }
                }
                double next = level + 0.5; if (pq.Count > 0) { int x = (int)(pq.Min & 0x1FFFFF); next = Math.Max(level, G.Elev[x]); }
                double h = 0.5 * (level + next);
                int idx = seas.Count; foreach (int x in cells) meth[x] = idx;
                seas.Add(new Lake { Node = -1, Deepest = lowest[ci], Level = h, Area = area, Kind = 1, PaintedFill = true, Full = false });
                seaCells.Add(cells);
            }
            // the water lakes: drop the ones the seas swallow (or that were only sinks in painted methane); trim the rest
            var keep = new List<Lake>(); var remap = new int[Lakes.Count];
            for (int l = 0; l < Lakes.Count; l++)
            {
                var lk = Lakes[l]; remap[l] = -1;
                if (meth[lk.Deepest] >= 0 || MethanePainted[lk.Deepest] >= 0.5f) { SunkInMethane += lk.Inflow - lk.Spill; continue; }   // water that froze in the methane
                remap[l] = keep.Count; keep.Add(lk);
            }
            for (int c = 0; c < n; c++)
            {
                int l = LakeOf[c];
                if (meth[c] >= 0) { if (l >= 0 && remap[l] >= 0) keep[remap[l]].Cut = true; LakeOf[c] = -1; Water[c] = float.NaN; continue; }
                if (l >= 0) { if (remap[l] < 0) { LakeOf[c] = -1; Water[c] = float.NaN; } else LakeOf[c] = remap[l]; }
            }
            if (keep.Exists(k => k.Cut)) { var ar = new double[keep.Count]; for (int c = 0; c < n; c++) if (LakeOf[c] >= 0) ar[LakeOf[c]] += G.Area[c]; for (int l = 0; l < keep.Count; l++) if (keep[l].Cut) keep[l].Area = ar[l]; }
            int first = keep.Count; keep.AddRange(seas);
            for (int s = 0; s < seaCells.Count; s++) foreach (int x in seaCells[s]) { LakeOf[x] = first + s; Water[x] = (float)Math.Max(seas[s].Level, G.Elev[x]); }
            Lakes = keep;
            PickSea();                                   // the sea, again, with the methane seas in
        }

        // ------------------------------------------------------------------------------------------------- 5c. the bloom
        /// <summary>On a planet that carries it, every closed (salty), warm, liquid water lake takes the bloom: the science of
        /// where glowing toxic plankton grows (ModelKnobs, the bloom). The sea is left clean here (a bloom is a bay's and a
        /// lagoon's, not a whole ocean's; the sea's bays are not modelled yet).</summary>
        void BloomStep()
        {
            Blooms = 0;
            if (K.BloomPlanets == null || Array.IndexOf(K.BloomPlanets, Facts.Name) < 0) return;
            for (int l = 0; l < Lakes.Count; l++)
            {
                var lk = Lakes[l];
                if (l == Sea || lk.Kind != KindWater || lk.Frozen || lk.Playa || lk.Full) continue;   // only standing, closed, liquid water
                if (TempC[lk.Deepest] < K.BloomMinC) continue;                                    // too cold for it
                lk.Kind = KindBloom; Blooms++;
            }
        }

        /// <summary>Who draws a body (owner, 2026-10-21): 1 Hopeless Water (the sea, and lakes larger than one Hydro region),
        /// 0 Hydro.</summary>
        public byte OwnerOf(int l) { return (byte)(l == Sea || Lakes[l].Area > K.WaterOwnsAboveM2 ? 1 : 0); }

        // ------------------------------------------------------------------------------------------------- 6. rivers
        void RiversStep()
        {
            int n = G.Count; Flow = new double[n];
            var order = new int[n]; for (int c = 0; c < n; c++) order[c] = c;
            var key = new float[n]; Array.Copy(G.Elev, key, n); Array.Sort(key, order);
            for (int c = 0; c < n; c++) Flow[c] = RunoffM[c] * G.Area[c] / (365.25 * 86400);
            foreach (var l in Lakes) if (l.Full && l.SpillTo >= 0) Flow[l.SpillTo] += l.Spill;
            for (int q = n - 1; q >= 0; q--)
            {
                int c = order[q]; if (!float.IsNaN(Water[c])) continue;            // into a lake: the lake takes it
                if (Down[c] >= 0) Flow[Down[c]] += Flow[c];
            }
        }

        // ------------------------------------------------------------------------------------------------- 7. hand-over
        /// <summary>Hopeless Hydro's manifest (HHYD v2, Hydration.cs Manifest.Read), the planet's water as it reads it.</summary>
        public byte[] HydroManifest(int maskW, int maskH)
        {
            double R = G.Radius;
            var ms = new MemoryStream(); var w = new BinaryWriter(ms);
            w.Write(new[] { 'H', 'H', 'Y', 'D' }); w.Write(4);
            var mark = System.Text.Encoding.UTF8.GetBytes(Facts.Name + "/HopelessWorlds model v" + K.Version);
            for (int i = 0; i < mark.Length; i++) mark[i] ^= 0x5A; w.Write(mark.Length); w.Write(mark);
            w.Write(R); w.Write(R * (1 + Facts.HillMin)); w.Write(Sea >= 0 ? R + Lakes[Sea].Level : double.NaN);
            // the lat/lon masks: the sea, and every other lake by index
            var mask = new byte[(maskW * maskH + 7) / 8]; var lakeId = new ushort[maskW * maskH];
            var lakeIndex = new int[Lakes.Count]; int nl = 0; for (int l = 0; l < Lakes.Count; l++) lakeIndex[l] = l == Sea ? -1 : nl++;
            for (int j = 0; j < maskH; j++)
                for (int i = 0; i < maskW; i++)
                {
                    double lat = Math.PI / 2 - (j + 0.5) / maskH * Math.PI, lon = -Math.PI + (i + 0.5) / maskW * 2 * Math.PI;
                    var d = new Vector3D(Math.Cos(lat) * Math.Sin(lon), Math.Sin(lat), -Math.Cos(lat) * Math.Cos(lon));
                    int c = G.CellOf(d); int l = LakeOf[c]; if (l < 0) continue;
                    if (l == Sea) { long bit = (long)j * maskW + i; mask[bit >> 3] |= (byte)(1 << (int)(bit & 7)); }
                    else if (!Lakes[l].Frozen && !Lakes[l].Playa) lakeId[j * maskW + i] = (ushort)(lakeIndex[l] + 1);
                }
            w.Write(maskW); w.Write(maskH); w.Write(mask);
            // rivers: one node a river cell, down the drainage net
            int n = G.Count; var node = new int[n]; for (int c = 0; c < n; c++) node[c] = -1;
            var nodes = new List<int>();
            for (int c = 0; c < n; c++) if (float.IsNaN(Water[c]) && Flow[c] >= K.RiverQ) { node[c] = nodes.Count; nodes.Add(c); }
            // the lakes (not the sea)
            w.Write(nl);
            for (int l = 0; l < Lakes.Count; l++)
            {
                if (l == Sea) continue; var lk = Lakes[l]; var d = G.Dir[lk.Deepest];
                // a frozen lake goes over as a dry basin (area 0: Hydro's playa -- its rivers end there, no water is put in); the
                // ice itself is the planet model's to give to whoever draws ice
                w.Write((float)d.X); w.Write((float)d.Y); w.Write((float)d.Z); w.Write(R + lk.Level); w.Write(lk.Frozen || lk.Playa ? 0f : (float)lk.Area);
                w.Write((byte)(lk.Full ? 0 : 1)); w.Write(lk.Full && lk.SpillTo >= 0 && node[lk.SpillTo] >= 0 ? node[lk.SpillTo] : -1);
            }
            w.Write(nodes.Count);
            foreach (int c in nodes)
            {
                var d = G.Dir[c]; double q = Flow[c];
                int dn = Down[c], down;
                if (dn < 0) down = -1;                                                       // (a pit on a river: a dry sink; ends here)
                else if (node[dn] >= 0) down = node[dn];
                else if (LakeOf[dn] >= 0) down = LakeOf[dn] == Sea ? -1 : -2 - lakeIndex[LakeOf[dn]];
                else down = -1;
                if (dn < 0) down = -1;
                w.Write((float)d.X); w.Write((float)d.Y); w.Write((float)d.Z); w.Write(R + G.Elev[c]); w.Write((float)q);
                w.Write((float)Math.Max(1, 4.0 * Math.Sqrt(q)));                             // hydraulic geometry: width ~ 4 Q^0.5 (Leopold-Maddock)
                w.Write(down); w.Write((byte)(q > 100 ? 3 : q > 20 ? 2 : 1));
            }
            // v2: the lake outlines, run-length rows
            w.Write(new[] { 'L', 'A', 'K', 'M' }); w.Write(maskW); w.Write(maskH);
            for (int j = 0; j < maskH; j++)
            {
                var runs = new List<int[]>();
                for (int i = 0; i < maskW; )
                {
                    ushort id = lakeId[j * maskW + i]; if (id == 0) { i++; continue; }
                    int s = i; while (i < maskW && lakeId[j * maskW + i] == id) i++;
                    runs.Add(new[] { s, i - s, id });
                }
                w.Write(runs.Count); foreach (var r in runs) { w.Write(r[0]); w.Write(r[1]); w.Write((ushort)r[2]); }
            }
            // v3: the liquid of every lake and of the sea (0 water, 1 methane), and whether the sea is salt (it freezes at
            // -1.92 C, UNESCO 1983); then the climate on a lat/lon grid for Hydro's ice: each place's mean temperature at its
            // ground, the day's temperature range there, and that ground's height -- Hydro adds the lapse to its water's height
            w.Write(new[] { 'L', 'I', 'Q', 'K' }); w.Write(nl);
            for (int l = 0; l < Lakes.Count; l++) if (l != Sea) w.Write(Lakes[l].Kind);
            w.Write(Sea >= 0 ? Lakes[Sea].Kind : (byte)0); w.Write((byte)(Sea >= 0 && Lakes[Sea].Kind == KindWater ? 1 : 0));
            int cw = maskW / 2, ch = maskH / 2;
            w.Write(new[] { 'C', 'L', 'I', 'M' }); w.Write(cw); w.Write(ch); w.Write((float)Science.LapseKPerM(Facts.Gravity));
            for (int j = 0; j < ch; j++)
                for (int i = 0; i < cw; i++)
                {
                    double lat = Math.PI / 2 - (j + 0.5) / ch * Math.PI, lon = -Math.PI + (i + 0.5) / cw * 2 * Math.PI;
                    int c = G.CellOf(new Vector3D(Math.Cos(lat) * Math.Sin(lon), Math.Sin(lat), -Math.Cos(lat) * Math.Cos(lon)));
                    bool arid = Painted != null && Painted[c].Known && Painted[c].Wet <= 0 && Painted[c].Dry + Painted[c].Hot > 0;
                    w.Write(TempC[c]); w.Write((float)(arid ? K.DayRangeAridC : K.DayRangeC)); w.Write(G.Elev[c]);
                }
            // v4: who draws each body -- 1 Hopeless Water, 0 Hydro -- the threshold it was decided at, and the sea's owner
            w.Write(new[] { 'O', 'W', 'N', 'R' }); w.Write((float)K.WaterOwnsAboveM2); w.Write(nl);
            for (int l = 0; l < Lakes.Count; l++) if (l != Sea) w.Write(OwnerOf(l));
            w.Write(Sea >= 0 ? OwnerOf(Sea) : (byte)1);
            if (K.Version >= 6)
            {
                // 0.10.2: PREC -- the sea datum, then per climate cell this model's rain, evaporation and warm month (Manifest.WaterAt)
                w.Write(new[] { 'P', 'R', 'E', 'C' }); w.Write((float)DatumM); w.Write(cw); w.Write(ch);
                for (int y = 0; y < ch; y++)
                    for (int x = 0; x < cw; x++)
                    {
                        double la = Math.PI / 2 - (y + 0.5) / ch * Math.PI, lo = -Math.PI + (x + 0.5) / cw * 2 * Math.PI;
                        int c = G.CellOf(new Vector3D(Math.Cos(la) * Math.Sin(lo), Math.Sin(la), -Math.Cos(la) * Math.Cos(lo)));
                        w.Write(PrecipM[c]); w.Write(PetM[c]); w.Write(WarmC[c]);
                    }
            }
            w.Flush(); return ms.ToArray();
        }
    }
}
