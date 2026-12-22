// HOPELESS WORLDS SHARED SOURCE (Hydro's src/worlds is the master; sync-worlds.sh pushes it to Water).
// 2026-10-31 WATER COLOUR AND CLARITY BY TYPE AND PLACE. Owner: "the color shouldn't be a catch all it should be dependent on
// the type of water and the location", then "we also need to take underwater into account as well as gameplay. It needs to be
// natural, but not blindingly dark". Game-free (test/SwimCheck drives it); the shader carries the same table (BillboardWater.hlsli
// HW_TYPE_*), and a check keeps the two equal.
//
// THE TYPES AND WHERE THEIR NUMBERS COME FROM
//   Hue: the Forel-Ule (FU) class of natural water, chromaticities from Novoa, Wernand & van der Woerd 2013, "The Forel-Ule scale
//   revisited spectrally", J. Eur. Opt. Soc. 8, 13057 (https://www.jeos.org/index.php/jeos_rp/article/view/13057).
//   Clarity: the MEDIAN diffuse attenuation Kd(490) and Secchi depth of each FU class from 15 years of global satellite ocean
//   colour, Pitarch, van der Woerd, Brewin & Zielinski 2019, Remote Sens. Environ. 231, 111249 (Tables A2, A3).
//   Lakes cross-check: Carlson's trophic classes (Secchi > 4-8 m oligotrophic, 2-4 mesotrophic, 0.5-2 eutrophic; Carlson 1996,
//   https://en.wikipedia.org/wiki/Trophic_state_index); humic colour lowers Secchi (NALMS, https://www.nalms.org/secchidipin/).
//   Glacial lakes: turquoise from suspended rock flour (EGU GeoLog 2022, Lake Louise). No published MEDIAN Secchi was found: the
//   Secchi (2 m) is UNSOURCED, inside the published spread of glacier-fed lakes (Glacier National Park, MT: 0.3 m in glacier-
//   connected Chaney Lake to 12.5 m, Peoples et al. 2025, FEMS Microbiol. Ecol. 101, fiaf060); its Kd is now from a published
//   ratio: glacially turbid Alaskan lakes have Kd x Secchi = 0.93 (median, range 0.52-2.56; Koenings & Edmundson 1991, Limnol.
//   Oceanogr. 36, 91), so Kd = 0.93 / 2.0 = 0.465 (was 0.80, invented).
//   Vision under water: a black target's horizontal sighting range y = 4.8 / c (Davies-Colley; Zaneveld & Pegau 2003, Opt.
//   Express 11, 2997, https://misclab.umeoce.maine.edu/ftp/classes/OO2017/readings/Zaneveld_visibility_OX2003.pdf); the Secchi
//   depth from c + K: (c + K) = 7.5 / Zsd, the best fit to the field data in Aas, Hojerslev, Hokedal & Sorensen 2014, "Secchi
//   depth in the Oslofjord-Skagerrak area: theory, experiments and relationships to other quantities", Ocean Sci. 10, 177
//   (https://os.copernicus.org/preprints/10/1833/2013/osd-10-1833-2013.pdf; ln A = 7.3 for a white disc seen from above). So
//   c = 7.5 / Zsd - Kd and y = 4.8 / c. (A BRIDGE: their K is the upwelling radiance's and c photopic; Pitarch's Kd is 490 nm.)
//
//   type          FU   Kd490  Secchi  where
//   WarmOpen       2   0.037  25.1 m  deep open sea, warm (subtropical gyres)
//   CoolOpen       5   0.099   9.9 m  open sea, temperate/cool -- THE DEFAULT (no data): the colour sheet's option E
//   Coastal        8   0.372   3.3 m  shelf and coast
//   SandShallow    4   0.069  13.6 m  a few metres of clear water over sand: the bed shows (turquoise)
//   Mountain       4   0.069  13.6 m  deep clear (oligotrophic) lake
//   Glacial        5   0.465   2.0 m  meltwater lake, milky turquoise (rock flour) -- Secchi UNSOURCED, Kd from K x SD 0.93
//   Eutrophic     11   0.781   1.7 m  warm lowland lake, green
//   Humic         16   2.061   0.7 m  cool lowland forest/wetland lake, tea-brown
//   River         14   1.345   1.0 m  river water
//
// CHECKS AGAINST DIRECT RECORDS (2026-10-31, owner: "the visability numbers are published records like everything else. you dont
// need to guess ... everything we do needs to be grounded in real research to maintain a realistic feel"). The natural sight
// these give (y = 4.8 / c, c = 7.5 / Secchi - Kd):
//   WarmOpen 18.3 m, CoolOpen 7.3, Coastal 2.5, SandShallow 10.0, Mountain 10.0, Glacial 1.5, Eutrophic 1.3, Humic 0.6, River 0.8.
//   - The upper limit: optically pure water ~80 m; the clearest fresh water measured, Blue Lake (Nelson, NZ), 70-81.4 m black-disc
//     horizontal sight (Gall, Davies-Colley & Merrilees 2013, NZ J. Mar. Freshw. Res.; NIWA 2015). The Secchi records (Weddell Sea
//     80 m, Gieskes et al. 1987; Sargasso 66 m, Taber & Dubach 1972; Crater Lake 44 m, Larson 1972; Tahoe 33 m, Le Conte 1883;
//     NALMS Secchi records) are maxima, not typical water; the Pitarch medians above are typical water of each colour.
//   - Rivers: 96 New Zealand rivers at base flow, black-disc sight 0.25-10.75 m (Davies-Colley & Close 1990, NZ J. Mar. Freshw.
//     Res. 24, 357): the river's 0.8 m is inside it.
//   - The owner's Hawaii photo (clear blue ocean, 2026-10-31): the bed still shows at roughly 10-20 m and the open water is near
//     black beyond -- the warm sea's 18 m.
//
// GAMEPLAY, ONE FLOOR (the owner's "not blindingly dark", and the 10 m floor he accepted with the colour sheet): the sight is the
// natural one, never under GameMinVisibility (10 m, four large blocks: a player still sees his hull and the bed under him). It
// lifts every type but the warm sea (cool sea 7.3 -> 10, humic 0.6 -> 10). The record and the played value are both logged.
// The Subnautica fit (60 x (natural / 7.3)^0.35 held to 25..90 m) is GONE: it was a game, not water. Two more GAMEPLAY floors,
// both kept: the underwater light is never under GameMinBright, and above water no type's colour is darker than GameMinColour
// (a brown lake reads as brown water, not a black hole).
//
// THE LIGHT AND ITS LOOK UP AND DOWN, FROM MEASURED UNDERWATER RADIANCE (replaces the Subnautica fit). Tyler 1960, "Radiance
// distribution as a function of depth in an underwater environment", Bull. Scripps Inst. Oceanogr. 7, 363 (SIO Ref. 60-9; Lake
// Pend Oreille, Idaho), overcast, sun's vertical plane, tables 12-16: zenith / horizontal / nadir radiance
//     6.1 m   321000 / 10455 / 1830        18.3 m  26800 / 862 / 111        55.0 m  29.6 / 1.11 / 0.163
// so looking straight up is 27-31 x the level radiance and looking straight down 1/5.7-1/7.8 of it: UP = 30, DOWN = 6.6 (the
// level radiance x UP^s looking up, / DOWN^-s looking down, s the sine of the view's elevation; FogShader.Gradient). The owner's
// Hawaii photo agrees: the surface seen from below 0.07-0.13 against the level water 0.003 (25-40 x). The level radiance against
// the downwelling irradiance from the same shape (L(mu) = L_h UP^mu over the upper hemisphere, integrated with cos): E_d =
// 2 pi L_h (UP (ln UP - 1) + 1) / ln^2 UP, so L_h / E_d = 0.025 /sr for UP 30; a sunlit grey (albedo 0.5) sends 0.5/pi E_d, so the
// fog's level is FogShareFor(UP) = 0.16 of that grey (was 0.25, the clip). Clear and absorbing (brown) water take Tyler's shape.
// Scattering (green) water: NO measured downwelling distribution was found (searched Antoine et al. 2013 J. Atmos. Ocean. Tech.;
// Kirk 1981, 1984, 1994; Aas & Hojerslev 1999); Antoine et al. measured the upwelling field nearly isotropic in highly turbid
// water, so its distribution is flatter -- UP 10 and DOWN 3 are UNSOURCED bridges, marked GreenUp/GreenDown below.
using System;
using VRageMath;

namespace HopelessWorlds
{
    internal enum WaterType : byte { WarmOpen = 0, CoolOpen = 1, Coastal = 2, SandShallow = 3, Mountain = 4, Glacial = 5, Eutrophic = 6, Humic = 7, River = 8 }

    internal struct Optics
    {
        public WaterType Type;
        public int FU;
        public float Kd, Secchi;            // natural, m^-1 and m
        public float NaturalVisibility;     // m, y = 4.8 / c
        public float Visibility;            // m, after the gameplay floor
        public float FogDensity;            // m^-1 = 4.8 / Visibility (the c the engine fog takes)
        public Vector3 Grade, Ocean;        // the shader's HW_OCEAN_GRADE / HW_OCEAN for this type
        public float ColumnK;               // m^-1, the bed's fade: Kd, capped for gameplay at the floor's sight
        public float ShaderK;               // the shader's HW_Lk: ColumnK scaled so the default (CoolOpen) keeps HW_K = 0.12
        public Vector3 UnderHue;            // 2026-10-31: the fog's hue under this water (linear, max 1; WaterOptics.UnderHue)
    }

    internal struct BodyFacts
    {
        public bool IsSea, IsRiver;
        public float MeanTempC;      // at the water's level (the manifest's climate, lapse-corrected)
        public float AltitudeM;      // the water's level over the sea's
        public float AreaKm2;
        public float InflowM3s;      // what rivers bring in
        public bool Endorheic;       // closed: no outlet
    }

    internal static class WaterOptics
    {
        internal const int Types = 9;
        internal const float GameMinVisibility = 10f, GameMinColour = 0.25f;   // colour: the body's luminance (the cool sea's 0.72)
        // the underwater light's floor, as the fog's LINEAR luminance in the shader (2026-10-31; was 0.035 in the old units, which
        // reached the shader as 0.0013): deep water at night stays a dark water colour, never black with the far terrain cut out
        internal const float GameMinBright = 0.02f;
        internal const double DefaultLoss = 0.8;   // /water attenuation's default: at it the played sight is what Of() says
        internal const double DefaultScatter = 1.25, DefaultSun = 50;   // /water scatter's default; DefaultSun: Environment.sbc SunIntensity
        // the radiance distribution (header): Tyler 1960 for clear and brown water; green water's are UNSOURCED bridges
        internal const double ClearUp = 30, ClearDown = 6.6, GreenUp = 10, GreenDown = 3;
        internal static double UpFor(int fogClass) { return fogClass == 1 ? GreenUp : ClearUp; }
        internal static double DownFor(int fogClass) { return fogClass == 1 ? GreenDown : ClearDown; }
        /// <summary>The level radiance over a sunlit albedo-0.5 grey's, from the distribution's UP ratio (header): (L_h / E_d) / (0.5 / pi).</summary>
        internal static double FogShareFor(double up)
        {
            double k = Math.Log(up), ed = 2 * Math.PI * (up * (k - 1) + 1) / (k * k);
            return (1.0 / ed) / (0.5 / Math.PI);
        }
        internal static double FogShare { get { return FogShareFor(ClearUp); } }   // 0.16 (was 0.25, the clip)
        /// <summary>/water sight N (or /hydro sight N): the sight in metres, for tuning in game; NaN = the played rule.</summary>
        internal static double SightOverride = double.NaN;
        // 2026-10-31 GAMEPLAY, the owner's choice after trying it in game ("I like the water visibility at 500"; asked how, he chose "500 m for
        // every type"): the engine fog's sight under water is GameSight in every water type. It departs from the records on purpose: the
        // published natural sights above (0.6-18 m) and the clearest water ever measured (~80 m, Blue Lake NZ, Gall et al. 2013) are far
        // shorter. The types still differ by colour, light and the bed's fade. The records stay in Optics.NaturalVisibility/Visibility and
        // in the log; '/water sight records' plays them, '/water sight auto' comes back here, '/water sight N' forces N.
        internal const float GameSight = 500f;
        internal static bool UseRecords;
        /// <summary>The sight the engine fog is given for this water (before /water attenuation and the override).</summary>
        internal static float PlayedSight(Optics o) { return UseRecords ? o.Visibility : GameSight; }
        internal const float SecchiGamma = 7.5f, SightK = 4.8f;
        internal const WaterType Default = WaterType.CoolOpen;
        internal const float ShaderKDefault = 0.12f;   // BillboardWater.hlsli HW_K (the bed's fade the water had before types)

        // per type: FU, Kd490, Secchi (Pitarch 2019 medians; Glacial's Secchi UNSOURCED, its Kd from Koenings & Edmundson's K x SD 0.93)
        static readonly int[] FUc = { 2, 5, 8, 4, 4, 5, 11, 16, 14 };
        static readonly float[] KdT = { 0.037f, 0.099f, 0.372f, 0.069f, 0.069f, 0.465f, 0.781f, 2.061f, 1.345f };
        static readonly float[] SdT = { 25.12f, 9.95f, 3.32f, 13.63f, 13.63f, 2.0f, 1.66f, 0.73f, 1.01f };
        // the shader's colour terms per type. The blue types lie on the line from Revale's 30 Oct navy (A: grade 0.72 0.78 1.15,
        // ocean 0.22 0.42 0.88) through the old teal (B: 1.05 1.22 0.70 / 0.55 0.85 0.62), measured on the GPU sea renderer
        // (tools/gpusea-render, 2026-10-31): x1 = FU 3, x2.5 = FU 4-5. The green and brown types take the FU class's own hue
        // (Novoa 2013 chromaticity -> linear sRGB, max 1) DIVIDED BY the water body's own hue (the shader multiplies the grade into
        // HW_BODY, which is blue: 0.073 0.518 1), scaled so the body's luminance is the cool sea's (0.72) x a factor CHOSEN per type
        // from GPU-sea renders (coast 2.0, green 2.4, humic 2.6, river 2.4), the ocean term a grey FuOcean (FuGrade below; OpticsCheck
        // re-derives them). Why over 1: the sky's reflection is most of what the eye sees on the water, and at the natural body
        // strength (x0.6-0.9) the green and brown waters still measured FU 2-3 (blue-grey) on the render -- GAMEPLAY/VISUAL: brighter
        // than nature so the type reads (a real humic lake is near black at a glance). First renders with the hue NOT divided by the
        // body's came out blue too (the blue body won).
        internal static readonly Vector3[] GradeT =
        {
            Line(0.85f, true),                                 // WarmOpen  rich sapphire-azure ocean matching underwater look
            Line(0.35f, true),                                 // CoolOpen  deep ocean sapphire-blue matching underwater Snell/volume hue
            new Vector3(0.78f, 1.08f, 1.16f),                  // Coastal   luminous coastal blue-turquoise (blue-led, zero swamp green)
            Line(1.35f, true) * 1.18f,                         // SandShallow: bright cerulean-turquoise over sunlit sand
            Line(0.90f, true),                                 // Mountain: crystal alpine sapphire-blue lake
            Line(1.40f, true) * 1.25f,                         // Glacial: bright milky powder-blue rock-flour lake
            new Vector3(16.6186f, 3.9199f, 0.2357f),            // Eutrophic FU 11 hue (0.597 1 0.116), body x2.4
            new Vector3(37.9965f, 3.4297f, 0.1525f),            // Humic     FU 16 hue (1 0.641 0.055), body x2.6
            new Vector3(27.0661f, 3.4950f, 0.1719f),            // River     FU 14 hue (1 0.917 0.087), body x2.4
        };
        internal static readonly Vector3[] OceanT =
        {
            Line(0.85f, false), Line(0.35f, false),
            new Vector3(0.32f, 0.78f, 1.06f),                  // Coastal   luminous coastal blue-turquoise pigment
            Line(1.35f, false) * 1.18f,
            Line(0.90f, false),
            Line(1.40f, false) * 1.25f,
            new Vector3(FuOcean), new Vector3(FuOcean), new Vector3(FuOcean),
        };

        internal static readonly Vector3 BodyHue = new Vector3(0.0729877f, 0.5183221f, 1f);   // HW_BODY / its max
        internal const float FuOcean = 1.486f;     // the cool sea's ocean-term luminance over its body's (1.07 / 0.72)
        /// <summary>The grade that gives a Forel-Ule hue t (linear sRGB) to the shader's blue body at luminance 0.72 x dark.</summary>
        internal static Vector3 FuGrade(Vector3 t, float dark) { return t * (0.72f * dark / Lum(t)) / BodyHue; }

        static Vector3 Line(float s, bool grade)
        {
            Vector3 a = grade ? new Vector3(0.62f, 0.74f, 1.22f) : new Vector3(0.18f, 0.42f, 0.95f);
            Vector3 b = grade ? new Vector3(0.76f, 0.96f, 1.18f) : new Vector3(0.30f, 0.68f, 1.04f);
            Vector3 v = a + (b - a) * s;
            return Vector3.Max(v, new Vector3(0.02f));
        }

        static float Lum(Vector3 c) { return 0.2126f * c.X + 0.7152f * c.Y + 0.0722f * c.Z; }

        /// <summary>The type's optics: natural clarity, then the gameplay floors.</summary>
        internal static Optics Of(WaterType t)
        {
            int i = (int)t;
            var o = new Optics { Type = t, FU = FUc[i], Kd = KdT[i], Secchi = SdT[i] };
            float c = Math.Max(0.01f, SecchiGamma / o.Secchi - o.Kd);
            o.NaturalVisibility = SightK / c;
            o.Visibility = Played(o.NaturalVisibility);                                // GAMEPLAY: the one floor
            o.FogDensity = SightK / o.Visibility;
            o.ColumnK = Math.Min(o.Kd, SightK / GameMinVisibility);                    // the bed fades no faster than the floor's sight
            o.ShaderK = o.ColumnK * (ShaderKDefault / KdT[(int)Default]);
            Vector3 g = GradeT[i], oc = OceanT[i];
            float lg = Lum(g * BodyHue); if (lg < GameMinColour) g *= GameMinColour / lg;   // GAMEPLAY floor 3 (above water): the body's luminance
            o.Grade = g; o.Ocean = oc;
            o.UnderHue = UnderHueT[i];
            return o;
        }

        /// <summary>The played sight: the natural (published) one, never under the GAMEPLAY floor GameMinVisibility (header).</summary>
        internal static float Played(float natural) { return Math.Max(GameMinVisibility, natural); }

        /// <summary>A lake's or the sea's type from what the manifest holds (rules CHOSEN from the limnology above; there is no
        /// rainfall or depth in the manifest, so wet forest is read as cool lowland and nutrients as warm lowland with inflow).</summary>
        internal static WaterType Classify(BodyFacts f)
        {
            if (f.IsRiver) return WaterType.River;
            if (f.IsSea) return f.MeanTempC >= 20f ? WaterType.WarmOpen : WaterType.CoolOpen;
            if (f.MeanTempC < 0f && f.AltitudeM > 800f && f.InflowM3s > 0.05f) return WaterType.Glacial;     // meltwater-fed, high and cold
            if (f.AltitudeM > 1200f || f.MeanTempC < 2f) return WaterType.Mountain;                           // high or cold: clear
            if (f.MeanTempC >= 16f && f.AltitudeM < 600f) return WaterType.Eutrophic;                          // warm lowland: algae
            if (f.MeanTempC < 10f && f.AltitudeM < 500f && f.AreaKm2 < 20f) return WaterType.Humic;           // cool lowland, small: forest water
            if (f.Endorheic && f.MeanTempC >= 10f) return WaterType.Eutrophic;                                 // closed and warm: nutrients stay
            return f.InflowM3s / Math.Max(0.1f, f.AreaKm2) > 0.5f ? WaterType.Eutrophic : WaterType.Mountain;
        }

        /// <summary>The sea at a place, by the bed's depth: offshore's type, shading toward the shallows' type -- a cool sea's coastal
        /// turquoise from 12 m to 1.5 m, a warm clear sea's sand turquoise from 30 m to 5 m. The shader's
        /// HW_ApplyOptics is the same rule.</summary>
        internal static void SeaAt(WaterType offshore, float depthM, out WaterType near, out float f)
        {
            if (offshore == WaterType.WarmOpen) { near = WaterType.SandShallow; f = Clamp01((30f - depthM) / 25f); }
            else { near = WaterType.Coastal; f = Clamp01((12f - depthM) / 10.5f); }
        }

        static float Clamp01(float x) { return x < 0 ? 0 : x > 1 ? 1 : x; }

        /// <summary>The blended optics of the sea at a depth (colour and fog lerped).</summary>
        internal static Optics SeaOptics(WaterType offshore, float depthM)
        {
            WaterType n; float f; SeaAt(offshore, depthM, out n, out f);
            Optics a = Of(offshore), b = Of(n);
            if (f <= 0) return a;
            a.Grade = Vector3.Lerp(a.Grade, b.Grade, f); a.Ocean = Vector3.Lerp(a.Ocean, b.Ocean, f); a.UnderHue = Vector3.Lerp(a.UnderHue, b.UnderHue, f);
            a.ShaderK += (b.ShaderK - a.ShaderK) * f; a.ColumnK += (b.ColumnK - a.ColumnK) * f;
            a.NaturalVisibility += (b.NaturalVisibility - a.NaturalVisibility) * f; a.Visibility += (b.Visibility - a.Visibility) * f;
            a.FogDensity = SightK / a.Visibility;
            if (f >= 0.5f) { a.Type = b.Type; a.FU = b.FU; a.Kd = b.Kd; a.Secchi = b.Secchi; }
            return a;
        }

        /// <summary>A manifest lake's facts (its climate at its level, its height over the sea, its area, what flows in).</summary>
        internal static BodyFacts LakeFacts(Manifest m, int lake)
        {
            var L = m.Lakes[lake];
            double sea = double.IsNaN(m.SeaRadius) ? m.R : m.SeaRadius, meanC, range;
            m.ClimateAt(L.Dir, L.Level - m.R, out meanC, out range);
            return new BodyFacts
            {
                MeanTempC = (float)meanC, AltitudeM = (float)(L.Level - sea), AreaKm2 = (float)(L.Area / 1e6),
                InflowM3s = m.LakeInflow != null && lake < m.LakeInflow.Length ? (float)m.LakeInflow[lake] : 0f, Endorheic = L.Endorheic,
            };
        }

        /// <summary>The sea's offshore type where the camera is (its climate at the sea's level there).</summary>
        internal static WaterType SeaHere(Manifest m, Vector3D dir)
        {
            double meanC, range;
            if (m == null || !m.ClimateAt(dir, (double.IsNaN(m.SeaRadius) ? m.R : m.SeaRadius) - m.R, out meanC, out range)) return Default;
            return Classify(new BodyFacts { IsSea = true, MeanTempC = (float)meanC });
        }

        /// <summary>The type of the water at a place on the planet (dir from its centre): the manifest lake whose cell it is, else the
        /// sea where the mask says ocean, else the default (a pond the manifest does not hold).</summary>
        internal static WaterType AtPlace(Manifest m, Vector3D dir)
        {
            if (m == null) return Default;
            dir = Vector3D.Normalize(dir);
            if (m.LakeIds != null && m.Lakes != null && m.LakeW > 0)
            {
                double lat = Math.Asin(Math.Max(-1, Math.Min(1, dir.Y))), lon = Math.Atan2(dir.X, -dir.Z);
                int j = Math.Max(0, Math.Min(m.LakeH - 1, (int)((0.5 - lat / Math.PI) * m.LakeH))), i = Math.Max(0, Math.Min(m.LakeW - 1, (int)((lon + Math.PI) / (2 * Math.PI) * m.LakeW)));
                int id = m.LakeIds[j * m.LakeW + i];
                if (id > 0 && id - 1 < m.Lakes.Length) return Classify(LakeFacts(m, id - 1));
            }
            return m.Ocean(dir) ? SeaHere(m, dir) : Default;
        }

        /// <summary>The value the shader takes (HW_WaterTypeIn): a lake's or river's type, or 100 + the sea's offshore type, which
        /// the shader blends per pixel by the bed's depth (HW_SeaType, the same rule as SeaAt). The GPU cbuffer carries it + 1.</summary>
        internal static float ShaderCode(WaterType t, bool sea) { return sea ? 100f + (int)t : (int)t; }

        // the underwater light's strength per type against the clear blue's: UNSOURCED (no measured L_h / E_d per water type was
        // found). Their order follows the single-scattering albedo -- the more of the attenuation is scattering, the more light comes
        // in from the side (Mobley, Ocean Optics Web Book, the asymptotic radiance distribution: "in highly scattering water the
        // upwelling radiance is relatively much greater") -- humic and river water absorb most of what they attenuate. The GAMEPLAY
        // floor GameMinBright still holds.
        static readonly float[] BrightT = { 1.0f, 1.0f, 0.85f, 1.15f, 1.0f, 1.2f, 0.75f, 0.55f, 0.7f };

        /// <summary>The underwater view for the engine fog: its brightness (the fog's LINEAR luminance in the shader, before the
        /// look-up gradient; FogShader.EncodeColour turns it into the override) and density (m^-1, its extinction). depthM the eye's
        /// depth, day 0..1 the sun's height, sunUp the sun direction's dot with the water's up, sunIntensity the engine's sun under
        /// the water now (after SunLeft), immersion and the two tunings the plugin's own (/water scatter, /water attenuation).</summary>
        internal static Vector3 SpectralSigma(Optics o, double depthM)
        {
            Vector3 hue, sigma;
            CoastalDeep(o, depthM, out hue, out sigma);
            return sigma;
        }

        /// <summary>One coastal-to-deep pack: fog hue + Beer-Lambert sigma. Methane/bloom stay on LiquidFog; brown/green classes stay explicit.</summary>
        internal static void CoastalDeep(Optics o, double depthM, out Vector3 hue, out Vector3 sigma)
        {
            hue = UnderHue(o);
            if (o.Type == WaterType.Eutrophic) { sigma = UnderwaterState.SigmaEutrophic; return; }
            int cls = FogClass(o);
            if (cls == 2) { sigma = new Vector3(0.38f, 0.24f, 0.41f); return; }
            sigma = UnderwaterState.OrdinarySigma(depthM);
        }

        internal static void Underwater(Optics o, double depthM, double day, double sunUp, double sunIntensity, double immersion, double scattered, double loss, out double bright, out double density)
        {
            // what a sunlit mid-grey (albedo 0.5) surface at the eye sends back, in the shader's units (LightingModel: albedo / pi x
            // N.L x the light's colour, which is the sun's colour x SunIntensity); the refracted sun's slant (Snell) sets N.L for a
            // level surface
            double c = Math.Max(0, Math.Min(1, sunUp)), sinW = Math.Sqrt(1 - c * c) / 1.333, cosW = Math.Sqrt(Math.Max(0, 1 - sinW * sinW));
            double grey = 0.5 / Math.PI * Math.Max(0, sunIntensity) * cosW * Math.Max(0, Math.Min(1, day));
            double natural = FogShareFor(UpFor(FogClass(o))) * grey * (scattered / DefaultScatter) * BrightT[(int)o.Type];   // measured distribution (header)
            double cloud, fogSky, sunVis;
            UnderwaterState.ReadSky(out cloud, out fogSky, out sunVis);
            natural *= Math.Max(0.15, sunVis) * (1.0 - 0.45 * cloud);
            bright = Math.Max(GameMinBright, natural);                                                      // GAMEPLAY floor 2
            double d0 = SightK / PlayedSight(o) * (loss / DefaultLoss);                                      // GAMEPLAY: GameSight (owner), or the records
            if (!double.IsNaN(SightOverride) && SightOverride > 0) d0 = SightK / SightOverride;           // /water sight N: exactly N
            density = Math.Min(SightK / GameMinVisibility, d0);                                             // GAMEPLAY floor 1
            double veil = UnderwaterState.Smoothstep(-0.35, 0.65, depthM);
            density *= Math.Max(0.02, veil);
        }

        // 2026-10-31 THE SUN SHAFTS AGAINST THE BRIGHTER FOG. The shafts (VolumeLook) were set at a 0.10 alpha against the old near
        // black fog; the clip shows them ~30% over the water's own light. The fog code leaves this frame's light and density here,
        // and the shafts take ShaftShare of that light, reach down to the eye, and fade by the same fog.
        internal const double ShaftShare = 0.30, ShaftFloor = 0.10;
        internal static double FrameLight = 0, FrameDensity = 0.08;
        internal static void Frame(double bright, double density) { FrameLight = bright; FrameDensity = density; }
        // 2026-10-31: the water's type this frame, for the particles (worlds/UnderParticles)
        internal static Optics FrameOptics; internal static bool FrameHasOptics;
        internal static void Frame(double bright, double density, Optics o) { Frame(bright, density); FrameOptics = o; FrameHasOptics = true; }
        internal static Optics FrameOpticsOrDefault() { return FrameHasOptics ? FrameOptics : Of(Default); }
        /// <summary>A shaft's alpha (colour ~0.87 bright) for gain x edge, at 'distance' from the eye.</summary>
        internal static float ShaftAlpha(float gainEdge, double distance)
        {
            double a = Math.Max(ShaftFloor, ShaftShare * FrameLight / 0.87);
            return (float)(a * gainEdge * Math.Exp(-FrameDensity * Math.Max(0, distance)));
        }
        /// <summary>A shaft's length: from the surface down past the eye (was 5-9 m, hanging from the surface only).</summary>
        internal static float ShaftLength(double depth, float rnd) { return (float)Math.Min(45.0, Math.Max(5 + rnd * 4, depth + 6 + rnd * 6)); }

        /// <summary>The underwater probe line (2026-10-31): type, natural and played sight, the density sent, the light, the sun, the
        /// fog colour the shader will use and the look-up gradient.</summary>
        internal static string Describe(Optics o, double density, double bright, double sunNow, double depthM)
        {
            Vector3 uh = UnderHue(o);
            float r, g, b; FogShader.EncodeColour(bright, uh.X, uh.Y, uh.Z, out r, out g, out b);
            double lr, lg, lb; FogShader.EngineFog(r, g, b, out lr, out lg, out lb);
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            return string.Format(inv, "type {0} (FU {1}), depth {2:0.0} m, sight {3:0.0} m (natural {4:0.0} m, played {5:0.0} m{6}), density {7:0.0000} /m, "
                + "light {8:0.000} (floor {9:0.000}; sun {10:0.0}), fog colour set {11:0.000} {12:0.000} {13:0.000} -> shader linear {14:0.0000} {15:0.0000} {16:0.0000} (gain {17}), "
                + "gradient x{18:0.00} up 25 deg / x{19:0.00} down 25 deg (zenith x{20} / nadir 1/{21} of level, {22}), hue {23:0.000} {24:0.000} {25:0.000}, fading class {26}; "
                + "record: Secchi {27:0.00} m, Kd490 {28:0.000} /m ({29}) -> natural sight {4:0.0} m, played {5:0.0} m (floor {30} m)",
                o.Type, o.FU, depthM, Sight(density), o.NaturalVisibility, o.Visibility, (double.IsNaN(SightOverride) ? "" : ", OVERRIDE " + SightOverride.ToString("0", inv) + " m") + (UseRecords ? ", records" : ", GAMEPLAY " + GameSight.ToString("0", inv) + " m (owner)"),
                density, bright, GameMinBright, sunNow, r, g, b, lr, lg, lb, FogShader.FogGain,
                FogShader.Gradient(Math.Sin(25 * Math.PI / 180), FogClass(o)), FogShader.Gradient(-Math.Sin(25 * Math.PI / 180), FogClass(o)), UpFor(FogClass(o)), DownFor(FogClass(o)),
                FogClass(o) == 1 ? "UNSOURCED bridge" : "Tyler 1960", uh.X, uh.Y, uh.Z, FogClass(o) == 1 ? "green" : FogClass(o) == 2 ? "brown" : "blue",
                o.Secchi, o.Kd, o.Type == WaterType.Glacial ? "Secchi UNSOURCED, Kd Koenings & Edmundson 1991" : "Pitarch 2019 FU " + o.FU + " median", GameMinVisibility);
        }

        // 2026-10-31 THE UNDERWATER HUE FOLLOWS THE SURFACE'S (owner: "I need the underwater color to be influenced by the surface
        // color. when the waters surface is brown it shouldnt switch to blue underneath"). The clear types keep the blue already
        // approved under water (FogShader.LinearHue); the green and brown types take their Forel-Ule class's own hue, the one their
        // surface is graded to (GradeT: Novoa 2013 chromaticity -> linear sRGB, max 1). A first try scaled the blue by each type's
        // surface body over the cool sea's and came out blue for every type (the cool sea's body has almost no blue: 0.11 0.97
        // 0.03; its blue look is the sky's reflection), so the hue is taken straight from the FU class. The sea's shading toward its
        // coastal green (SeaOptics) blends it.
        static readonly Vector3 Blue = new Vector3((float)FogShader.LinearHue[0], (float)FogShader.LinearHue[1], (float)FogShader.LinearHue[2]);
        static readonly Vector3[] UnderHueT =
        {
            Blue, Blue,                                        // WarmOpen, CoolOpen
            new Vector3(0.252f, 1f, 0.373f),                   // Coastal   FU 8
            Blue, Blue, Blue,                                  // SandShallow, Mountain, Glacial
            new Vector3(0.597f, 1f, 0.116f),                   // Eutrophic FU 11
            new Vector3(1f, 0.641f, 0.055f),                   // Humic     FU 16
            new Vector3(1f, 0.917f, 0.087f),                   // River     FU 14
        };
        internal static Vector3 UnderHue(Optics o) { return o.UnderHue.LengthSquared() > 1e-12f ? o.UnderHue : Blue; }

        /// <summary>The per-channel fading class the fog's tag carries (FogShader.FogTag): 0 blue (clear: red goes first), 1 green
        /// (coastal, eutrophic: Jerlov coastal 5), 2 brown (humic, river: Jerlov coastal 9, blue goes first).</summary>
        internal static int FogClass(Optics o)
        {
            switch (o.Type)
            {
                case WaterType.Coastal: case WaterType.Eutrophic: return 1;
                case WaterType.Humic: case WaterType.River: return 2;
                default: return 0;
            }
        }

        /// <summary>The horizontal sighting range (m) a fog density gives (y = 4.8 / c).</summary>
        internal static double Sight(double density) { return SightK / Math.Max(1e-4, density); }
    }
}
