// HOPELESS WORLDS SHARED SOURCE: compiled into BOTH Hopeless Hydro and Hopeless Water, and kept byte-identical in both trees
// (Hydro's src/worlds is the master; Water's build refuses to compile a copy that differs). Owner, 2026-10-21: Water gets every
// liquid kind Hydro has. Namespace HopelessWorlds; it logs through WLog, which each plugin points at its own log.
// THE ENGINE'S FOG UNDER HYDRO'S WATER (0.10.0): Revale's FogShader (Hopeless Water visual9-13, 2026-10-18/19),
// ported. What it does, in Revale's words (kept below), and how it reaches Hydro:
//   * the game's Lighting/Fog.hlsli is made per colour channel (red fades first) when the fog density carries the
//     tag that HydroSession.Fog sets while the eye is under Hydro's water (FogTag); otherwise it is the game's fog;
//   * the deferred sun pass (LightDir.hlsl) fogs a pixel above the water only over the stretch of its ray that is
//     under the water (HW_FogWater), learning the water's up and the eye's depth from the fog colour/multiplier and,
//     independently, from tiny integers in the skybox/atmosphere fog amounts (Encode*);
//   * very distant geometry (0.14.0, Revale's visual32: 50-60 km, was 5-8 km) is blended into the sky while submerged, AtmosphereGBuffer treats it as sky
//     depth, and the two triplanar voxel pixel shaders discard voxels over 50 km away (0.14.0, was 8 km) above the water's horizon
//     (visual13: the moon's depth silhouette). TRADEOFF, Revale's own: distant above-horizon terrain also goes
//     while the eye is under water. Above water nothing changes.
// Same route as the water's pixels (Pixels.CompilePrefix): the prefix on MyShaderCompiler.Compile(5) sees every
// compile; a shader whose include closure reaches Lighting/Fog.hlsli is compiled from one file with every include
// pasted in. If ours fails, the game compiles its own: nothing loses its shader. Only when Hydro owns the compiler
// patch (Pixels.Mine); its compiled fog serves the partner too (the tag is in the game's own fog density).
//
// ---- Revale's header ----
// THE ENGINE'S FOG, PER COLOUR CHANNEL UNDER WATER (Revale, visual9).
//
// Content/Shaders/Lighting/Fog.hlsli (game file, 499 B, 2026-10-18) is one scalar Beer-Lambert:
//   fog0 = mult * (1 - exp(-dist * density)); return lerp(color, fogColor, fog0);
// so every channel fades at the same rate and nothing loses red first. Only Lighting/LightingModel.hlsli
// includes it (fog-includers.txt), and that is included by the lighting shaders.
//
// Same route as the water's own pixels (BillboardShader): the prefix on MyShaderCompiler.Compile(5) sees
// every shader compile. For a file whose include closure reaches Lighting/Fog.hlsli we write ONE file with
// every #include pasted in (resolved like fxc /I root: next to the including file, then the shader root),
// Fog.hlsli replaced by the per-channel version below, and compile that through Compile(11). Includes the
// file cannot resolve are left as they are (they sit in inactive #if branches, e.g. the C++ fallback of
// D3DX_DXGIFormatConvert.inl). If ours fails to compile, the game compiles its own: nothing loses its shader.
//
// When is the fog per channel? Only when HydroSession.Fog says so (Revale: MovingSurface), through the one number it already sets:
// the fog density override carries a tag in its 4th-6th decimals (FogTag). The patched shader reads
// frac(density * 1000) == 0.0371 AND a water-coloured fog (red under half of green). If the engine ever
// scales the density on its way to the shader, the tag is lost and the fog is simply the game's own.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace HopelessWorlds
{
    internal static class FogShader
    {
        internal const string FogFile = "Lighting/Fog.hlsli";
        internal const string Marker = "HOPELESS HYDRO FOG";
        internal const double Tag = 0.0000371;                 // added to a density rounded to 1e-3
        internal const double DebugTag = 0.0000471;            // same, and paint what the shader decided (/water fogdebug)
        internal const double DebugTag2 = 0.0000571;           // same, and paint which values arrive intact (/water fogdebug 2)
        internal const double GreenTag = 0.0000671, BrownTag = 0.0000771, EutrophicTag = 0.0001171;   // 2026-10-31: the water's class (WaterOptics.FogClass)
        // 2026-11-03 (rebuilt from 0.10.2): the room forms of the three classes -- the eye is in a drained room's air, so the fog
        // keeps the water's colour and density for the sea seen through a window but is not painted onto the room (HW_FogWater).
        internal const double RoomTag = 0.0000871, RoomGreen = 0.0000971, RoomBrown = 0.0001071, RoomEutrophic = 0.0001271;
        internal static volatile int DebugMode;                // 0 off, 1 decision tint, 2 channel bands
        internal static bool Debug { get { return DebugMode != 0; } }
        internal static int CallSites;                         // LightDir fog calls redirected to HW_FogWater
        internal static volatile bool BusOwned;
        internal static volatile string Fault;
        internal static int OurCompiles, OurFailures, Recompiled;
        internal static string LastError, Root;
        static string _folder;
        static readonly object _lock = new object();
        static readonly Dictionary<string, string> _redirect = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // game path -> ours, or null = no fog
        static readonly HashSet<string> _ours = new HashSet<string>(StringComparer.Ordinal);        // file|macros compiled from ours
        static readonly HashSet<string> _files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static readonly HashSet<string> _noFog = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        internal static volatile bool RecompilePending = true;

        /// <summary>Every compile passes here first: learn the shader root from filepath = root + file.</summary>
        internal static void NoteRoot(string filepath, string sourceDescriptor)
        {
            if (Root != null || filepath == null || string.IsNullOrEmpty(sourceDescriptor)) return;
            string f = filepath.Replace('\\', '/'), d = sourceDescriptor.Replace('\\', '/');
            if (!f.EndsWith(d, StringComparison.OrdinalIgnoreCase)) return;
            lock (_lock)
            {
                if (Root != null) return;
                _folder = Path.Combine(WLog.Folder, "Shaders", "Fog");
                Directory.CreateDirectory(_folder);
                Root = filepath.Substring(0, filepath.Length - sourceDescriptor.Length);
            }
        }

        /// <summary>The fog density HydroSession.Fog sets under water, carrying the tag.</summary>
        internal static float FogTag(double density, bool debug = false, int fogClass = 0, bool room = false, bool eutrophic = false)
        {
            double t = debug ? (DebugMode == 2 ? DebugTag2 : DebugTag)
                : room ? (eutrophic ? RoomEutrophic : fogClass == 1 ? RoomGreen : fogClass == 2 ? RoomBrown : RoomTag)
                : eutrophic ? EutrophicTag : fogClass == 1 ? GreenTag : fogClass == 2 ? BrownTag : Tag;
            return (float)(Math.Round(Math.Max(0, density) * 1000) / 1000 + t);
        }

        // WHERE THE WATER ENDS, for the fog (visual9, playtest: the moon vanished under water). The engine fogs
        // by the whole distance to a pixel (Fog.hlsli caps it at 1000 m), so anything seen up through the surface
        // -- the moon, a ship, the shore -- is fogged as if all of it were water. The lighting pass knows each
        // pixel's position (LightDir.hlsl: Fog(shaded, input.depth), input = SurfaceInterface with .position,
        // camera-relative, world axes) but not the water. Two numbers tell it, through values HydroSession.Fog
        // already sets and that every shader receives (Frame.hlsli FogSettings):
        //   up      : the fog colour's hue is HW_BODY's, with red and blue nudged by at most 1% to carry the
        //             water's up vector (octahedral, 2 numbers). Invisible: the fog colour changes more than
        //             that with depth and daylight.
        //   depth   : the camera's depth under the surface, in the fog multiplier: 1 + depth * 1e-5 (<= 1.01).
        // A pixel above the water plane is then fogged only along the stretch of its ray that is under water.
        // If the engine changes either value on its way to the shader, decoding fails its range checks and
        // the fog is the plain distance fog (the visual9 behaviour before this).
        internal static readonly double[] Hue = { 0.0013493684 / 0.0184876214, 0.0095825426 / 0.0184876214, 1.0 };   // HW_BODY / its blue
        internal const double HueEps = 0.01, DepthScale = 1e-5, MaxDepth = 1000;
        // Powers of two, so value <-> float is exact; each integer also carries a check (mod 31 / mod 13) so a
        // value the engine scales or rounds on the way is refused rather than misread.
        internal static readonly double SkyScale = Math.Pow(2, -30), AtmoScale = Math.Pow(2, -32);  // sky <= 0.003, atmo <= 0.0032
        internal const double SkyBase = 1017, SkyCheck = 31, AtmoBase = 5, AtmoCheck = 13;

        /// <summary>Skybox fog amount carrying the camera depth: 1e-8 x (1000 + depth in cm), an integer.</summary>
        internal static float EncodeSky(double depth)
        {
            return (float)(SkyScale * (SkyBase + SkyCheck * Math.Round(Math.Min(MaxDepth, Math.Max(0, depth)) * 100)));
        }

        /// <summary>Atmosphere fog amount carrying the up vector: 1e-9 x (q1 x 1024 + q2), 10-bit octahedral.</summary>
        internal static float EncodeAtmo(double ux, double uy, double uz)
        {
            double e1, e2; Octa(ux, uy, uz, out e1, out e2);
            double q1 = Math.Round((e1 + 1) / 2 * 1023), q2 = Math.Round((e2 + 1) / 2 * 1023);
            return (float)(AtmoScale * (AtmoBase + AtmoCheck * (q1 * 1024 + q2)));
        }

        /// <summary>C# mirror of the shader's sky/atmo path, for the tests.</summary>
        internal static bool DecodeSkyAtmo(float sky, float atmo, out double ux, out double uy, out double uz, out double depth)
        {
            ux = 0; uy = 0; uz = 1; depth = 0;
            double vs = sky / SkyScale, rs = Math.Round(vs), va = atmo / AtmoScale, ra = Math.Round(va);
            if (Math.Abs(vs - rs) >= 0.01 || rs < SkyBase || rs > SkyBase + SkyCheck * MaxDepth * 100 || (rs - SkyBase) % SkyCheck != 0) return false;
            if (Math.Abs(va - ra) >= 0.01 || ra < AtmoBase || (ra - AtmoBase) % AtmoCheck != 0) return false;
            double pk = (ra - AtmoBase) / AtmoCheck;
            if (pk >= 1048576) return false;
            double q1 = Math.Floor(pk / 1024), q2 = pk - q1 * 1024;
            double x = q1 / 1023 * 2 - 1, y = q2 / 1023 * 2 - 1, z = 1 - Math.Abs(x) - Math.Abs(y);
            if (z < 0) { double ox = x; x = (1 - Math.Abs(y)) * (ox >= 0 ? 1 : -1); y = (1 - Math.Abs(ox)) * (y >= 0 ? 1 : -1); }
            double l = Math.Sqrt(x * x + y * y + z * z);
            ux = x / l; uy = y / l; uz = z / l; depth = (rs - SkyBase) / SkyCheck / 100;
            return true;
        }

        static void Octa(double x, double y, double z, out double e1, out double e2)
        {
            double l = Math.Abs(x) + Math.Abs(y) + Math.Abs(z);
            if (!(l > 0)) { e1 = 0; e2 = 0; return; }
            x /= l; y /= l; z /= l;
            if (z < 0) { double ox = x; x = (1 - Math.Abs(y)) * (ox >= 0 ? 1 : -1); y = (1 - Math.Abs(ox)) * (y >= 0 ? 1 : -1); }
            e1 = x; e2 = y;
        }

        // 2026-10-31 THE FOG COLOUR AS THE SHADER GETS IT. Measured in the game's own code (Sandbox.Game IL: MySector fills
        // MyRenderFogSettings.FogColor = (Color)FogProperties.FogColor; VRage.Render11 IL: frame Fog.Color = FogColor.ToVector3()
        // .ToLinearRGB()): the override goes through one BYTE per channel and is then read as sRGB. So what was set as a linear
        // brightness 0.1 arrived as (0.0006, 0.0040, 0.0103) linear -- about 1/150 of a weather fog (0.81 -> 0.62) -- and the water
        // beyond the fog's reach went near black ("not blindingly dark", owner 2026-10-31). Now the plugin works out the LINEAR colour
        // it wants and sends its sRGB code, divided by FogGain; the patched shader multiplies the water's fog by FogGain again
        // (HW_FOG_GAIN), so the fog can be as bright as daylight under water needs (a byte tops out at linear 1).
        // The hue is the one the game showed so far (the old code at its daytime level 0.1, decoded as sRGB): KEPT (owner: "the
        // color isnt what i wanted. the visibility is more of what i wanted").
        internal const double FogGain = 8.0;
        internal static readonly double[] LinearHue = MakeLinearHue();
        static double[] MakeLinearHue()
        {
            double r = SrgbToLinear(0.1 * Hue[0]), g = SrgbToLinear(0.1 * Hue[1]), b = SrgbToLinear(0.1 * Hue[2]);
            return new[] { r / b, g / b, 1.0 };
        }
        internal static double LinearHueLum { get { return 0.2126 * LinearHue[0] + 0.7152 * LinearHue[1] + 0.0722 * LinearHue[2]; } }
        internal static double SrgbToLinear(double c) { return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4); }   // VRage ToLinearRGBComponent
        internal static double LinearToSrgb(double c) { c = Math.Max(0, Math.Min(1, c)); return c <= 0.0031308 ? c * 12.92 : 1.055 * Math.Pow(c, 1 / 2.4) - 0.055; }

        /// <summary>The fog colour override that makes the water's fog (after the engine's byte + sRGB step and the shader's
        /// FogGain) the kept hue at linear luminance 'luminance'. The colour no longer carries the up vector (a byte cannot hold the
        /// 1% it needed; the sky/atmo route carries it: Encode*).</summary>
        internal static void EncodeColour(double luminance, out float r, out float g, out float b)
        {
            EncodeColour(luminance, LinearHue[0], LinearHue[1], LinearHue[2], out r, out g, out b);
        }

        /// <summary>The same for a hue of the water's own (linear, any scale; WaterOptics.UnderHue).</summary>
        internal static void EncodeColour(double luminance, double hr, double hg, double hb, out float r, out float g, out float b)
        {
            double lum = 0.2126 * hr + 0.7152 * hg + 0.0722 * hb;
            if (!(lum > 1e-9)) { hr = LinearHue[0]; hg = LinearHue[1]; hb = LinearHue[2]; lum = LinearHueLum; }
            double k = Math.Max(0, luminance) / lum / FogGain;
            r = (float)LinearToSrgb(k * hr);
            g = (float)LinearToSrgb(k * hg);
            b = (float)LinearToSrgb(k * hb);
        }

        /// <summary>C# mirror of the engine's path (byte, then sRGB to linear) and the shader's FogGain: the water fog's linear
        /// colour the patched shader uses for an override (r, g, b).</summary>
        internal static void EngineFog(float r, float g, float b, out double lr, out double lg, out double lb)
        {
            var c = new VRageMath.Color(r, g, b, 1f);
            lr = SrgbToLinear(c.R / 255.0) * FogGain; lg = SrgbToLinear(c.G / 255.0) * FogGain; lb = SrgbToLinear(c.B / 255.0) * FogGain;
        }

        // THE LOOK UP AND DOWN, FROM MEASURED UNDERWATER RADIANCE (2026-10-31; replaces the Subnautica fit GradK 2.0 / x2 up / x0.5
        // down -- owner: "everything we do needs to be grounded in real research"). The level fog colour is scaled by UP^s looking up
        // and DOWN^s (s < 0) looking down, s the sine of the view's elevation in the water's frame: Tyler 1960 (Lake Pend Oreille,
        // WaterOptics header) zenith 27-31 x level, nadir 1/5.7-1/7.8 -> UP 30, DOWN 6.6 for clear and brown water; green water's
        // flatter UP 10 / DOWN 3 are UNSOURCED bridges (WaterOptics.GreenUp). No clamp: the measured shape is the limit. The shader
        // picks the pair by the fog's class (HW_FogSpectrum: green's red ratio 1.97).
        internal static double Gradient(double s) { return Gradient(s, 0); }
        internal static double Gradient(double s, int fogClass)
        {
            s = Math.Max(-1, Math.Min(1, s));
            return s >= 0 ? Math.Pow(WaterOptics.UpFor(fogClass), s) : Math.Pow(WaterOptics.DownFor(fogClass), s);
        }

        internal static float EncodeMult(double depth) { return (float)(1 + Math.Min(MaxDepth, Math.Max(0, depth)) * DepthScale); }

        /// <summary>C# mirror of the shader's colour route (HW_FogWaterParams ok.x): OFF since 2026-10-31 -- the engine's byte per
        /// channel cannot carry the 1% hue nudge, and a nudge read through bytes could land in range with a WRONG up vector. Always
        /// false; the sky/atmo route (DecodeSkyAtmo) carries the up vector and the depth.</summary>
        internal static bool Decode(float r, float g, float b, float mult, out double ux, out double uy, out double uz, out double depth)
        {
            ux = 0; uy = 0; uz = 1; depth = 0;
            return false;
        }

        // FXC parses bare whole-number tokens as integers. 2^32 overflows that form,
        // even when the destination is float, so always emit a floating-point literal.
        static string F(double v)
        {
            string value = v.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
            return value.IndexOf('.') < 0 && value.IndexOf('E') < 0 && value.IndexOf('e') < 0 ? value + ".0" : value;
        }

        /// <summary>The game's Fog.hlsli made per channel. Game-free. Null (with why) if the file is not
        /// shaped as read on 2026-10-18.</summary>
        internal static string Patch(string original, out string why)
        {
            why = null;
            string src = original.Replace("\r\n", "\n");
            if (src.Contains(Marker)) { why = "already patched"; return null; }
            const string sig = "float3 Fog(float3 color, float3 fogColor, float dist, float fogMultiplier)";
            const string line = "float fog0 = fogMultiplier * FogUniform(dist, b);";
            const string ret = "return lerp(color, fogColor, fog0);";
            foreach (var need in new[] { sig, line, ret, "frame_.Fog.density" })
                if (src.IndexOf(need, StringComparison.Ordinal) < 0) { why = "Fog.hlsli has no '" + need + "'"; return null; }
            if (src.IndexOf(sig, StringComparison.Ordinal) != src.LastIndexOf(sig, StringComparison.Ordinal)
                || src.IndexOf(line, StringComparison.Ordinal) != src.LastIndexOf(line, StringComparison.Ordinal)) { why = "Fog.hlsli is not shaped as expected"; return null; }
            string spectrum = @"// " + Marker + @" (Revale): per-channel extinction under water. The density carries a tag
// (frac(density * 1000) = 0.0371) set only by Hopeless Hydro (HydroSession.Fog) while the camera is submerged; the fog colour
// must also be water-coloured. Otherwise every channel is 1: the game's own fog, unchanged.
// Ratios are WaterLook.Extinction / its green: 0.40, 0.12, 0.11 per metre.
float3 HW_FogSpectrum(float density)
{
    float tag = frac(density * 1000.0);
    float3 c = frame_.Fog.color;
    // Guard against an ordinary fog density that happens to match: the fog must also be water-coloured, or
    // the skybox fog amount must carry Hopeless Hydro's integer (either survives if the other is altered).
    float vs = frame_.Fog.sky * 1073741824.0;
    float rs = round(vs);
    float ks = (rs - 1017) / 31;
    bool skyMark = abs(vs - rs) < 0.01 && rs >= 1017 && abs((rs - 1017) - 31 * round(ks)) < 0.5;
    bool blue = abs(tag - 0.0371) < 0.002 || abs(tag - 0.0471) < 0.002 || abs(tag - 0.0571) < 0.002 || abs(tag - 0.0871) < 0.002;
    bool green = abs(tag - 0.0671) < 0.002 || abs(tag - 0.0971) < 0.002, brown = abs(tag - 0.0771) < 0.002 || abs(tag - 0.1071) < 0.002;
    bool eutrophic = abs(tag - 0.1171) < 0.002 || abs(tag - 0.1271) < 0.002;
    // 2026-10-31 (owner: ""when the waters surface is brown it shouldnt switch to blue underneath""): the tag also picks the
    // water's class. Blue: the clear-water ratios above. Green (coastal): Jerlov coastal 5 Kd 650/550/450 nm, depth-faded.
    // Eutrophic (its own tag): Jerlov eutrophic sigma at every depth. Brown (humic, river): Jerlov coastal 9 -- blue goes first.
    bool water = (blue && (c.r < 0.5 * c.g || skyMark)) || ((green || brown || eutrophic) && skyMark);
    if (!water) return float3(1.0, 1.0, 1.0);
    float depthM = max(0.0, (frame_.Fog.mult - 1.0) / 1e-5);
    float3 coastS = float3(" + F(UnderwaterState.SigmaCoast.X) + @", " + F(UnderwaterState.SigmaCoast.Y) + @", " + F(UnderwaterState.SigmaCoast.Z) + @");
    float3 deepS = float3(" + F(UnderwaterState.SigmaDeep.X) + @", " + F(UnderwaterState.SigmaDeep.Y) + @", " + F(UnderwaterState.SigmaDeep.Z) + @");
    if (eutrophic)
    {
        float3 euS = float3(" + F(UnderwaterState.SigmaEutrophic.X) + @", " + F(UnderwaterState.SigmaEutrophic.Y) + @", " + F(UnderwaterState.SigmaEutrophic.Z) + @");
        return euS / max(euS.g, 1e-6);
    }
    if (green)
    {
        float3 sigma = lerp(coastS, deepS, smoothstep(12.0, 60.0, depthM));
        return sigma / max(sigma.g, 1e-6);
    }
    if (brown) return float3(1.59, 1.0, 1.71);
    float3 ordSigma = lerp(coastS, deepS, smoothstep(12.0, 60.0, depthM));
    return ordSigma / max(ordSigma.g, 1e-6);
}
bool HW_IsWaterFog(float density) { float3 s = HW_FogSpectrum(density); return s.r != 1.0 || s.b != 1.0; }
// 2026-10-31: the plugin sends the water's fog colour divided by this (FogShader.FogGain: the engine passes it as a byte read as
// sRGB, which tops out at linear 1); every fog under the water multiplies it back.
static const float HW_FOG_GAIN = " + F(FogGain) + @";

";
            src = src.Replace(sig, spectrum + sig);
            src = src.Replace(line, "float3 hwSpec = HW_FogSpectrum(b);\n    float3 fog0 = fogMultiplier * (1 - exp(-dist * b * hwSpec));\n    fogColor *= (hwSpec.r != 1.0 || hwSpec.b != 1.0) ? HW_FOG_GAIN : 1.0;");
            int end = src.LastIndexOf("#endif", StringComparison.Ordinal);
            if (end < 0) { why = "Fog.hlsli has no closing #endif"; return null; }
            string water = @"
// " + Marker + @" (Revale): fog only the part of the view that is under water. The water's up vector and the
// camera's depth reach the shader twice, through values HydroSession.Fog sets (FogShader.Encode*): the fog colour's
// hue (up) and the fog multiplier (depth), and, as tiny integers, the skybox and atmosphere fog amounts (depth in
// sky, up in atmo; their own effect stays under 0.1%). Whichever pair arrives intact is used.
static const float3 HW_FOG_HUE = float3(" + F(Hue[0]) + ", " + F(Hue[1]) + ", " + F(Hue[2]) + @");
static const float HW_FOG_EPS = " + F(HueEps) + @";
static const float HW_FOG_DEPTHSCALE = " + F(DepthScale) + @";

float3 HW_FogOcta(float2 e)
{
    float3 n = float3(e.x, e.y, 1 - abs(e.x) - abs(e.y));
    if (n.z < 0)
    {
        float ox = n.x;
        n.x = (1 - abs(n.y)) * (ox >= 0 ? 1 : -1);
        n.y = (1 - abs(ox)) * (n.y >= 0 ? 1 : -1);
    }
    return normalize(n);
}

// ok.x: colour hue carries up; ok.y: multiplier carries depth; ok.z: sky carries depth; ok.w: atmo carries up.
bool HW_FogWaterParams(out float3 up, out float camDepth, out bool4 ok)
{
    up = float3(0, 0, 1); camDepth = 0; ok = bool4(false, false, false, false);
    if (!HW_IsWaterFog(frame_.Fog.density)) return false;               // not Hopeless Hydro's fog
    float3 c = frame_.Fog.color;
    float bright = c.g / HW_FOG_HUE.g;
    float2 e = float2(c.r / max(bright * HW_FOG_HUE.r, 1e-20) - 1, c.b / max(bright * HW_FOG_HUE.b, 1e-20) - 1) / HW_FOG_EPS;
    ok.x = false;   // 2026-10-31: the engine passes the colour as bytes read as sRGB -- it cannot carry the 1% nudge (sky/atmo carry up)
    float dm = (frame_.Fog.mult - 1) / HW_FOG_DEPTHSCALE;
    ok.y = dm >= -0.01 && dm <= " + F(MaxDepth + 0.5) + @";
    float vs = frame_.Fog.sky * " + F(1 / SkyScale) + @";
    float rs = round(vs);
    float ks = (rs - " + F(SkyBase) + @") / " + F(SkyCheck) + @";
    ok.z = abs(vs - rs) < 0.01 && rs >= " + F(SkyBase) + @" && abs((rs - " + F(SkyBase) + @") - " + F(SkyCheck) + @" * round(ks)) < 0.5 && ks <= " + F(MaxDepth * 100) + @";
    float va = frame_.Fog.atmo * " + F(1 / AtmoScale) + @";
    float ra = round(va);
    float ka = (ra - " + F(AtmoBase) + @") / " + F(AtmoCheck) + @";
    ok.w = abs(va - ra) < 0.01 && ra >= " + F(AtmoBase) + @" && abs((ra - " + F(AtmoBase) + @") - " + F(AtmoCheck) + @" * round(ka)) < 0.5 && ka < 1048576;
    if (!(ok.x || ok.w) || !(ok.y || ok.z)) return false;
    if (ok.x) up = HW_FogOcta(e);
    else
    {
        float pk = round(ka);
        float q1 = floor(pk / 1024);
        float q2 = pk - q1 * 1024;
        up = HW_FogOcta(float2(q1, q2) / 1023 * 2 - 1);
    }
    camDepth = ok.y ? max(dm, 0) : round(ks) / 100;
    return true;
}

bool HW_IsFogRoom(float density)
{
    // 0.0871 / 0.0971 / 0.1071 / 0.1271 are the sealed-room forms of the four water classes.
    float tag = frac(density * 1000.0);
    return abs(tag - 0.0871) < 0.002 || abs(tag - 0.0971) < 0.002 || abs(tag - 0.1071) < 0.002 || abs(tag - 0.1271) < 0.002;
}

float HW_WaterAtmosphereWeight(float3 position, float3 towardEye, float nativeDepth)
{
    float3 up; float camDepth; bool4 ok;
    if (!HW_FogWaterParams(up, camDepth, ok)) return 1.0;
    bool room = HW_IsFogRoom(frame_.Fog.density);
    if (nativeDepth <= 0.0)
        return room ? 1.0 : smoothstep(0.46, 0.66, dot(normalize(-towardEye), up));
    float h = dot(position, up);
    float above = smoothstep(camDepth + 0.5, camDepth + 6.0, h);
    return room ? above : above * smoothstep(0.54, 0.70, h / max(length(position), 1e-4));
}

// position: the pixel relative to the camera, world axes (SurfaceInterface.position).
float3 HW_FogWater(float3 color, float dist, float3 position)
{
    // A sealed room keeps this fog's colour and density for the water seen through a window (the billboards read them)
    // and does not paint that fog onto the room.
    if (HW_IsWaterFog(frame_.Fog.density) && HW_IsFogRoom(frame_.Fog.density)) return color;
    float3 up; float camDepth; bool4 ok;
    bool known = HW_FogWaterParams(up, camDepth, ok);
    bool above = false;
    if (known)
    {
        float len = length(position);
        float h = dot(position, up);                 // how far above the eye the pixel is
        above = h > camDepth && len > 1e-4;
        if (above)
        {
            // Revale's visual33: above-water scenery is visible through Snell's window only. At more grazing
            // angles total internal reflection blocks that path, even if the water mesh ends
            // before the distant terrain. Fade its underwater path smoothly across the wave-
            // roughened critical boundary instead of exposing a bright blue shore silhouette.
            float window = smoothstep(0.60, 0.72, h / len);
            dist *= lerp(1.0, saturate(camDepth / max(h, 1e-4)), window);
        }
    }
    // 2026-10-31 brighter looking up, darker looking down: measured radiance (FogShader.Gradient; Tyler 1960, green UNSOURCED)
    float hwGrad = 1.0;
    float hwLen = length(position);
    if (known && hwLen > 1e-4)
    {
        float hwS = clamp(dot(position / hwLen, up), -1.0, 1.0);
        bool hwGreen = abs(HW_FogSpectrum(frame_.Fog.density).r - 1.97) < 0.01;
        hwGrad = hwS >= 0 ? pow(hwGreen ? " + F(WaterOptics.GreenUp) + @" : " + F(WaterOptics.ClearUp) + @", hwS) : pow(hwGreen ? " + F(WaterOptics.GreenDown) + @" : " + F(WaterOptics.ClearDown) + @", hwS);
    }
    float3 result = Fog(color, frame_.Fog.color * hwGrad, dist, frame_.Fog.mult);
    float tag = frac(frame_.Fog.density * 1000.0);
    // /water fogdebug: green = above the water (fogged by its water path only), blue = under the water,
    // red = the water could not be read. No tint = this code never ran.
    // hop: the density was tagged by this plugin. An ordinary planet fog also passes through 0.0471,
    // and above water `known` is false, so the red paint landed on the character and the terrain.
    bool hop = HW_IsWaterFog(frame_.Fog.density);
    if (hop && abs(tag - 0.0471) < 0.002)
        result = lerp(result, !known ? float3(1, 0, 0) : above ? float3(0, 1, 0) : float3(0, 0, 1), 0.35);
    // /water fogdebug 2: four vertical bands, left to right: colour, multiplier, sky, atmo; green = that value
    // reaches the shader exactly as set, red = it is changed on the way.
    if (hop && abs(tag - 0.0571) < 0.002)
    {
        float3 v = world_to_view(position);
        float sx = v.x / max(abs(v.z), 1e-3);
        int band = (int)clamp(floor((sx + 1) * 2), 0, 3);
        bool good = band == 0 ? ok.x : band == 1 ? ok.y : band == 2 ? ok.z : ok.w;
        result = lerp(result, good ? float3(0, 1, 0) : float3(1, 0, 0), 0.5);
    }
    return result;
}

";
            src = src.Substring(0, end) + water + src.Substring(end);
            return src;
        }

        static readonly Regex CallSite = new Regex("\\bFog\\(\\s*shaded\\s*,\\s*input\\.depth\\s*\\)");
        static readonly Regex Include = new Regex("^[ \\t]*#[ \\t]*include[ \\t]*[<\"]([^>\"]+)[>\"][^\\n]*$", RegexOptions.Multiline);
        static bool IsVoxelPixel(string file)
        {
            return string.Equals(file, "Geometry/Materials/TriplanarSingle/Pixel.hlsl", StringComparison.OrdinalIgnoreCase)
                || string.Equals(file, "Geometry/Materials/TriplanarMulti/Pixel.hlsl", StringComparison.OrdinalIgnoreCase);
        }

        // A celestial voxel must be removed before it writes depth. Recolouring it in LightDir
        // leaves later sky and transparency passes with a circular depth mask (visual11/12).
        static string HideDistantVoxel(string source, out string why)
        {
            why = null;
            const string anchor = "    Dither(pixel.screen_position.xyz, pixel.custom_alpha);";
            if (source.IndexOf(anchor, StringComparison.Ordinal) < 0) { why = "voxel pixel entry changed"; return null; }
            const string helper = @"
bool HW_HideDistantVoxel(PixelInterface pixel)
{
    float tag = frac(frame_.Fog.density * 1000.0);
    bool water = abs(tag - 0.0371) < 0.002 || abs(tag - 0.0471) < 0.002 || abs(tag - 0.0571) < 0.002;
    // Revale's visual32: this is for remote celestial voxels, not terrain across a large lake.
    if (!water || pixel.custom.distance < 50000.0) return false;
    float vs = frame_.Fog.sky * 1073741824.0;
    float rs = round(vs);
    float ks = (rs - 1017.0) / 31.0;
    if (abs(vs - rs) >= 0.01 || rs < 1017.0 || abs((rs - 1017.0) - 31.0 * round(ks)) >= 0.5) return false;
    float va = frame_.Fog.atmo * 4294967296.0;
    float ra = round(va);
    float ka = (ra - 5.0) / 13.0;
    if (abs(va - ra) >= 0.01 || ra < 5.0 || abs((ra - 5.0) - 13.0 * round(ka)) >= 0.5 || ka >= 1048576.0) return false;
    float pk = round(ka);
    float q1 = floor(pk / 1024.0);
    float q2 = pk - q1 * 1024.0;
    float2 e = float2(q1, q2) / 1023.0 * 2.0 - 1.0;
    float3 up = float3(e, 1.0 - abs(e.x) - abs(e.y));
    if (up.z < 0.0) up.xy = (1.0 - abs(up.yx)) * sign(up.xy);
    float3 ray = normalize(view_to_world(compute_screen_ray(screen_to_uv(pixel.screen_position.xy))));
    return dot(ray, normalize(up)) > 0.03;
}
";
            int entry = source.IndexOf("void pixel_program(PixelInterface pixel", StringComparison.Ordinal);
            if (entry < 0) { why = "voxel pixel_program changed"; return null; }
            source = source.Insert(entry, helper);
            return source.Replace(anchor, "    if (HW_HideDistantVoxel(pixel)) discard;\n" + anchor);
        }

        /// <summary>The file with every resolvable #include pasted in and Fog.hlsli replaced by 'fog'.
        /// Game-free: read(path) returns the text or null. Null when the closure never reaches Fog.hlsli
        /// (why = null) or on an error (why set).</summary>
        internal static string Inline(string root, string file, Func<string, string> read, string fog, out string why)
        {
            why = null;
            root = Path.GetFullPath(root);
            bool hasFog = false;
            var once = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string top = Path.GetFullPath(Path.Combine(root, file));
            string text = read(top);
            if (text == null) { why = "cannot read " + top; return null; }
            string w = null;
            string result = Expand(root, top, text.Replace("\r\n", "\n"), read, fog, once, 0, ref hasFog, ref w);
            if (w != null) { why = w; return null; }
            bool voxel = IsVoxelPixel(file);
            if (!hasFog && !voxel) return null;
            if (voxel)
            {
                result = HideDistantVoxel(result, out why);
                if (result == null) return null;
            }
            // The deferred sun pass fogs every lit pixel here (LightDir.hlsl); give it the pixel's position.
            // Celestial planet geometry is opaque G-buffer content, so fogging only its short
            // under-water ray leaves a recognisable moon disc. Once submerged, blend only very distant
            // geometry into the same skybox behind it. This also hides the moon when the water mesh is
            // outside the camera frustum during banking, without removing nearby ships or shore.
            int sites = CallSite.Matches(result).Count;
            result = CallSite.Replace(result, @"HW_FogWater(shaded, input.depth, input.position);
        if (HW_IsWaterFog(frame_.Fog.density) && input.depth > 50000.0)
        {
            float farFade = smoothstep(50000.0, 60000.0, input.depth);
            output = lerp(output, SkyboxColor(input.VSkybox) * frame_.Light.skyboxBrightness, farFade);
        }");
            if (sites > 0) Interlocked.Add(ref CallSites, sites);
            // LightDir replaced the distant body's colour with sky, but its G-buffer depth remained.
            // AtmosphereGBuffer therefore omitted sky scattering inside the moon silhouette, leaving
            // a conspicuous star-filled circle. Give that pass the same sky-depth treatment when submerged.
            // The source anchor is deliberately exact: a changed game shader must fail visibly in tests.
            if (file.Equals("Transparent/Atmosphere/AtmosphereGBuffer.hlsl", StringComparison.OrdinalIgnoreCase))
            {
                const string anchor = "#ifdef SKIP_FOG\n    if(input.native_depth > 0)";
                if (result.IndexOf(anchor, StringComparison.Ordinal) < 0) { why = "atmosphere depth anchor changed"; return null; }
                result = result.Replace(anchor, @"// Hopeless Hydro: distant G-buffer bodies are sky behind the submerged eye.
    if (HW_IsWaterFog(frame_.Fog.density) && input.depth > 50000.0)
    {
        input.native_depth = 0.0;
        input.depth = compute_depth(0.0);
        float2 hwUv = screen_to_uv(svPos.xy);
        float3 hwRay = view_to_world(compute_screen_ray(hwUv));
        input.position = get_camera_position() + input.depth * hwRay;
    }
#ifdef SKIP_FOG
    if(input.native_depth > 0)");
                const string shade = "output = ComputeAtmosphere(input.V, input.position, frame_.Light.directionalLightVec, input.depth, input.native_depth, PASS_COUNT);";
                int at = result.IndexOf(shade, StringComparison.Ordinal);
                if (at < 0 || result.IndexOf(shade, at + shade.Length, StringComparison.Ordinal) >= 0)
                { why = "atmosphere output anchor changed"; return null; }
                result = result.Insert(at + shade.Length, "\n    output.rgb *= HW_WaterAtmosphereWeight(input.position, input.V, input.native_depth);");
            }
            return "// " + Marker + ": " + file + " with its includes pasted in (Hopeless Hydro)\n" + result;
        }

        static string Expand(string root, string path, string text, Func<string, string> read, string fog, HashSet<string> once,
                             int depth, ref bool hasFog, ref string why)
        {
            if (depth > 32) { why = "includes nested deeper than 32 at " + path; return text; }
            if (Regex.IsMatch(text, "^[ \\t]*#[ \\t]*pragma[ \\t]+once", RegexOptions.Multiline)) once.Add(path);
            var sb = new StringBuilder(text.Length + 1024);
            int at = 0;
            foreach (Match m in Include.Matches(text))
            {
                sb.Append(text, at, m.Index - at);
                at = m.Index + m.Length;
                string inc = m.Groups[1].Value.Replace('\\', '/');
                string found = null, body = null;
                foreach (var cand in new[] { Path.Combine(Path.GetDirectoryName(path), inc), Path.Combine(root, inc) })
                {
                    string full = Path.GetFullPath(cand);
                    body = read(full);
                    if (body != null) { found = full; break; }
                }
                if (found == null) { sb.Append(m.Value); continue; }          // unresolved: leave it (inactive branch)
                if (once.Contains(found)) continue;
                string rel = RelativeTo(root, found);
                sb.Append("\n// ---- ").Append(rel).Append('\n');
                if (string.Equals(rel, FogFile, StringComparison.OrdinalIgnoreCase))
                {
                    hasFog = true;
                    if (fog == null) { why = "no patched fog"; return text; }
                    sb.Append(fog);
                }
                else sb.Append(Expand(root, found, body.Replace("\r\n", "\n"), read, fog, once, depth + 1, ref hasFog, ref why));
                sb.Append("\n// ---- end ").Append(rel).Append('\n');
                if (why != null) return text;
            }
            sb.Append(text, at, text.Length - at);
            return sb.ToString();
        }

        internal static string RelativeTo(string root, string full)
        {
            string r = Path.GetFullPath(root).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            string f = Path.GetFullPath(full);
            return (f.StartsWith(r, StringComparison.OrdinalIgnoreCase) ? f.Substring(r.Length) : f).Replace('\\', '/');
        }

        static readonly Dictionary<string, string> _texts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>Game shader text, read once per file per session (every lighting shader shares the same headers).</summary>
        static string ReadOrNull(string path)
        {
            lock (_texts)
            {
                string t;
                if (_texts.TryGetValue(path, out t)) return t;
                try { t = File.Exists(path) ? File.ReadAllText(path) : null; } catch { t = null; }
                _texts[path] = t;
                return t;
            }
        }

        // --------------------------------------------------------------- any thread that compiles

        /// <summary>Called from BillboardShader.CompilePrefix for every compile that is not the water's own.
        /// True = let the game compile; false = __result is ours.</summary>
        internal static bool Prefix(string filepath, object macros, object profile, string sourceDescriptor, bool invalidateCache, ref byte[] __result, MethodInfo compile11)
        {
            if (BusOwned) return true;
            if (Fault != null || compile11 == null || filepath == null || string.IsNullOrEmpty(sourceDescriptor)) return true;
            try
            {
                string ours;
                NoteRoot(filepath, sourceDescriptor);
                if (Root == null) return true;
                string file = sourceDescriptor.IndexOf(',') >= 0 ? RelativeTo(Root, filepath) : sourceDescriptor.Replace('\\', '/');
                lock (_lock)
                {
                    if (!_redirect.TryGetValue(filepath, out ours))
                    {
                        string why;
                        string fogGame = ReadOrNull(Path.Combine(Root, FogFile));
                        if (fogGame == null) { Fault = "cannot read " + FogFile; WLog.Line("fog: OFF -- " + Fault); return true; }
                        string fog = Patch(fogGame, out why);
                        if (fog == null) { Fault = why; WLog.Line("fog: OFF -- " + why); return true; }
                        // Some voxel compile descriptors append a macro summary after a comma. The
                        // actual shader path is filepath, not that display string.
                        string text = Inline(Root, file, ReadOrNull, fog, out why);
                        if (why != null) WLog.Line("fog: " + sourceDescriptor + " left to the game -- " + why);
                        if (text != null)
                        {
                            ours = Path.Combine(_folder, file.Replace('/', '_'));
                            if (!File.Exists(ours) || File.ReadAllText(ours) != text) File.WriteAllText(ours, text);
                            _files.Add(file);
                            WLog.Line("fog: " + file + (IsVoxelPixel(file) ? " hides distant celestial voxels" : " uses " + FogFile) + " -> copy " + ours);
                        }
                        _redirect[filepath] = ours;
                    }
                }
                if (ours == null) return true;
                var args = new object[] { ours, macros, profile, "HopelessHydro/Fog/" + file, true, invalidateCache, false, null, null, false, false };
                var bytes = (byte[])compile11.Invoke(null, args);
                if (bytes == null)
                {
                    Interlocked.Increment(ref OurFailures);
                    LastError = file + ": " + (args[7] as string);
                    WLog.Line("fog: per-channel " + file + " [" + Pixels.MacroKey(macros) + "] FAILED -- the game's own is used:\n" + (args[7] as string));
                    return true;
                }
                lock (_lock) _ours.Add(Key(file, macros));
                if (Interlocked.Increment(ref OurCompiles) <= 3)
                    WLog.Line("fog: " + file + " [" + Pixels.MacroKey(macros) + "] compiled per-channel (" + bytes.Length + " B" + ((bool)args[6] ? ", from the cache" : "") + ")");
                __result = bytes;
                return false;
            }
            catch (Exception ex)
            {
                var inner = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
                Interlocked.Increment(ref OurFailures);
                LastError = inner.Message;
                WLog.Line("fog: compiling ours threw -- the game's own is used: " + inner);
                return true;
            }
        }

        static string Key(string file, object macros) { return file.Replace('\\', '/') + "|" + Pixels.MacroKey(macros); }

        /// <summary>Does this shader file (relative) use the fog? Only meaningful once Root is known.</summary>
        internal static bool Uses(string file)
        {
            if (Root == null || Fault != null) return false;
            string rel = file.Replace('\\', '/');
            lock (_lock)
            {
                if (_files.Contains(rel)) return true;
                if (_noFog.Contains(rel)) return false;
                string ours; if (_redirect.TryGetValue(Root + file, out ours)) return ours != null;
            }
            string why;
            string fogGame = ReadOrNull(Path.Combine(Root, FogFile));
            string fog = fogGame == null ? null : Patch(fogGame, out why);
            bool uses = fog != null && Inline(Root, file, ReadOrNull, fog, out why) != null;
            if (!uses) lock (_lock) _noFog.Add(rel);
            return uses;
        }

        internal static bool IsOurs(string file, object macros) { lock (_lock) return _ours.Contains(Key(file, macros)); }

        internal static string Status()
        {
            int n; lock (_lock) n = _files.Count;
            string mode = BusOwned ? "via RevRenderBus" : (n == 0 ? "no fog shader compiled yet" : "per-channel under water in " + n + " shader file(s)");
            return "fog: " + (Fault != null ? "OFF (" + Fault + ")" : mode)
                 + " (" + OurCompiles + " compiled, " + OurFailures + " failed, " + Recompiled + " recompiled, " + CallSites + " sun-pass fog call(s) water-aware" + (Debug ? ", DEBUG tint on" : "") + ")";
        }

        // ---- v0.2.4 composable patch methods for RevRenderBus ----

        /// <summary>Idempotent per-channel fog patch for Lighting/Fog.hlsli. Returns patched text, or src unchanged if already patched or anchor changed.</summary>
        internal static string PatchFogInclude(string src)
        {
            if (src == null) return src;
            string why;
            string result = Patch(src, out why);
            return result ?? src;
        }

        /// <summary>Idempotent LightDir.hlsl patch: replaces Fog(shaded, input.depth) with HW_FogWater + 50-60 km farFade.</summary>
        internal static string PatchLightDir(string src)
        {
            if (src == null) return src;
            if (src.IndexOf("HW_FogWater(", StringComparison.Ordinal) >= 0) return src;  // already patched
            int sites = CallSite.Matches(src).Count;
            if (sites == 0) return src;
            string result = CallSite.Replace(src, @"HW_FogWater(shaded, input.depth, input.position);
        if (HW_IsWaterFog(frame_.Fog.density) && input.depth > 50000.0)
        {
            float farFade = smoothstep(50000.0, 60000.0, input.depth);
            output = lerp(output, SkyboxColor(input.VSkybox) * frame_.Light.skyboxBrightness, farFade);
        }");
            Interlocked.Add(ref CallSites, sites);
            return result;
        }

        /// <summary>Idempotent AtmosphereGBuffer.hlsl patch: submerged celestial depth reset + HW_WaterAtmosphereWeight after atmosphere output.
        /// Handles both vanilla ComputeAtmosphere and RevRenderEngine.OrbitalAtmosphere (RevApplyOrbitalAtmospherePolish).
        /// Atomic fail-open: returns the original source untouched if either anchor is missing.</summary>
        internal static string PatchAtmosphereGBuffer(string src)
        {
            if (src == null) return src;
            if (src.IndexOf("HW_WaterAtmosphereWeight", StringComparison.Ordinal) >= 0) return src;  // already patched
            string orig = src;
            int psIdx = src.IndexOf("void __pixel_shader(", StringComparison.Ordinal);
            if (psIdx < 0) return orig;
            // (a) submerged celestial depth reset inside __pixel_shader, before #ifdef SKIP_FOG\n    if(input.native_depth > 0)
            string anchor1a = "#ifdef SKIP_FOG\r\n    if(input.native_depth > 0)";
            string anchor1b = "#ifdef SKIP_FOG\n    if(input.native_depth > 0)";
            int anchor1Idx = src.IndexOf(anchor1a, psIdx, StringComparison.Ordinal);
            if (anchor1Idx < 0) anchor1Idx = src.IndexOf(anchor1b, psIdx, StringComparison.Ordinal);
            if (anchor1Idx < 0) return orig;
            // (b) HW_WaterAtmosphereWeight after the atmosphere output INSIDE __pixel_shader (never matching
            //     RevApplyOrbitalAtmospherePolish's function definition above __pixel_shader!).
            int insertAfter = -1;
            int revIdx = src.IndexOf("output.rgb = RevApplyOrbitalAtmospherePolish(", psIdx, StringComparison.Ordinal);
            if (revIdx < 0) revIdx = src.IndexOf("RevApplyOrbitalAtmospherePolish(", psIdx, StringComparison.Ordinal);
            if (revIdx >= 0)
            {
                int semiAfterRev = src.IndexOf(';', revIdx);
                if (semiAfterRev >= 0) insertAfter = semiAfterRev + 1;
            }
            if (insertAfter < 0)
            {
                int vanIdx = src.IndexOf("output = ComputeAtmosphere(", psIdx, StringComparison.Ordinal);
                if (vanIdx >= 0)
                {
                    int semiAfterVan = src.IndexOf(';', vanIdx);
                    if (semiAfterVan >= 0) insertAfter = semiAfterVan + 1;
                }
            }
            if (insertAfter < 0 || insertAfter < anchor1Idx) return orig;
            string depthReset = @"// Hopeless Hydro: distant G-buffer bodies are sky behind the submerged eye.
    if (HW_IsWaterFog(frame_.Fog.density) && input.depth > 50000.0)
    {
        input.native_depth = 0.0;
        input.depth = compute_depth(0.0);
        float2 hwUv = screen_to_uv(svPos.xy);
        float3 hwRay = view_to_world(compute_screen_ray(hwUv));
        input.position = get_camera_position() + input.depth * hwRay;
    }
";
            // Insert later edit first so anchor1Idx remains exact.
            src = src.Insert(insertAfter, "\n    output.rgb *= HW_WaterAtmosphereWeight(input.position, input.V, input.native_depth);");
            src = src.Insert(anchor1Idx, depthReset);
            return src;
        }

        /// <summary>Idempotent voxel TriplanarSingle/Multi Pixel.hlsl patch: hides distant celestial voxels under water.</summary>
        internal static string PatchHideDistantVoxel(string src)
        {
            if (src == null) return src;
            if (src.IndexOf("HW_HideDistantVoxel", StringComparison.Ordinal) >= 0) return src;  // already patched
            string why;
            string result = HideDistantVoxel(src, out why);
            return result ?? src;
        }
    }
}
