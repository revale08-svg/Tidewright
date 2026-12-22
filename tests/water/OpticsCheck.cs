// 2026-10-31 THE WATER TYPES (worlds/WaterOptics.cs + the shader's HW_TYPE_* tables): classification by place, the gameplay
// floors, the sea's shading by depth, the shader tables equal to the model, and methane and the bloom left as they were.
// Shared by Hydro's and Water's test folders (the same source, built against each plugin's DLL). args[0]: BillboardWater.hlsli.
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using VRageMath;
using HopelessWorlds;

static class OpticsCheck
{
    static int _fail;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what); if (!ok) _fail++; }

    static BodyFacts Lake(float t, float alt, float area, float inflow, bool endo = false)
    { return new BodyFacts { MeanTempC = t, AltitudeM = alt, AreaKm2 = area, InflowM3s = inflow, Endorheic = endo }; }

    static int Main(string[] args)
    {
        string hlsl = args.Length > 0 ? args[0] : "../../WaterCore/shaders/BillboardWater.hlsli";
        Console.WriteLine("OpticsCheck: the water types");

        // 1. the table: natural and played clarity
        Console.WriteLine("  type          FU  Kd490  Secchi  sight natural  played  fog c   bed K");
        for (int i = 0; i < WaterOptics.Types; i++)
        {
            var o = WaterOptics.Of((WaterType)i);
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "  {0,-12} {1,3} {2,6:0.000} {3,6:0.00} m {4,8:0.0} m {5,6:0.0} m {6,6:0.000} {7,7:0.000}",
                o.Type, o.FU, o.Kd, o.Secchi, o.NaturalVisibility, o.Visibility, o.FogDensity, o.ShaderK));
        }

        // 2. classification
        Check(WaterOptics.Classify(new BodyFacts { IsSea = true, MeanTempC = 26 }) == WaterType.WarmOpen, "a 26 C sea is warm open sea");
        Check(WaterOptics.Classify(new BodyFacts { IsSea = true, MeanTempC = 12 }) == WaterType.CoolOpen, "a 12 C sea is cool open sea");
        Check(WaterOptics.Classify(new BodyFacts { IsRiver = true, MeanTempC = 12 }) == WaterType.River, "a river is river water");
        Check(WaterOptics.Classify(Lake(-4, 2200, 1.5f, 2)) == WaterType.Glacial, "cold, high, fed: glacial");
        Check(WaterOptics.Classify(Lake(-4, 2200, 1.5f, 0)) == WaterType.Mountain, "cold, high, no inflow: mountain");
        Check(WaterOptics.Classify(Lake(6, 1500, 3, 0.2f)) == WaterType.Mountain, "high and cool: mountain");
        Check(WaterOptics.Classify(Lake(22, 120, 40, 5)) == WaterType.Eutrophic, "warm lowland: eutrophic");
        Check(WaterOptics.Classify(Lake(6, 150, 2, 0.3f)) == WaterType.Humic, "cool lowland, small: humic");
        Check(WaterOptics.Classify(Lake(6, 150, 200, 0.3f)) == WaterType.Mountain, "cool lowland, large, little inflow: clear");
        Check(WaterOptics.Classify(Lake(12, 900, 50, 1, true)) == WaterType.Eutrophic, "closed and mild: eutrophic");
        Check(WaterOptics.Default == WaterType.CoolOpen, "no data: the cool open sea (option E), not the navy");

        // 3. the sea by depth
        WaterType n; float f;
        WaterOptics.SeaAt(WaterType.CoolOpen, 200, out n, out f); Check(f == 0, "cool sea at 200 m: offshore");
        WaterOptics.SeaAt(WaterType.CoolOpen, 6.75f, out n, out f); Check(n == WaterType.Coastal && Math.Abs(f - 0.5f) < 1e-3, "cool sea at 6.75 m: half coastal");
        WaterOptics.SeaAt(WaterType.CoolOpen, 1.5f, out n, out f); Check(n == WaterType.Coastal && f == 1, "cool sea at 1.5 m: coastal");
        WaterOptics.SeaAt(WaterType.CoolOpen, 12f, out n, out f); Check(f == 0, "cool sea at 12 m: CoolOpen");
        WaterOptics.SeaAt(WaterType.WarmOpen, 3, out n, out f); Check(n == WaterType.SandShallow && f == 1, "warm sea at 3 m: sand turquoise");
        WaterOptics.SeaAt(WaterType.WarmOpen, 50, out n, out f); Check(f == 0, "warm sea at 50 m: offshore");

        // 4. GAMEPLAY floors and the played sight (2026-10-31: the published records, one 10 m floor)
        for (int i = 0; i < WaterOptics.Types; i++)
        {
            var o = WaterOptics.Of((WaterType)i);
            double bright, dens, brightNight, densDeep;
            WaterOptics.Underwater(o, 3, 1, 1, 50 * 0.75, 1, 1.25, 0.8, out bright, out dens);
            WaterOptics.Underwater(o, 200, 0.05, 0.1, 50 * 0.12, 1, 1.25, 2.0, out brightNight, out densDeep);
            Check(Math.Abs(WaterOptics.Sight(dens) - WaterOptics.PlayedSight(o)) < 0.02 * WaterOptics.PlayedSight(o) && WaterOptics.PlayedSight(o) == WaterOptics.GameSight, o.Type + ": at the default attenuation the sight is the owner's 500 m (" + WaterOptics.Sight(dens).ToString("0.0") + " m; records " + o.Visibility.ToString("0.0") + " m)");
            WaterOptics.UseRecords = true; WaterOptics.Underwater(o, 3, 1, 1, 50 * 0.75, 1, 1.25, 0.8, out bright, out dens); WaterOptics.UseRecords = false;
            Check(Math.Abs(WaterOptics.Sight(dens) - o.Visibility) < 0.02 * o.Visibility, o.Type + ": /water sight records plays the published sight (" + WaterOptics.Sight(dens).ToString("0.0") + " m vs " + o.Visibility.ToString("0.0") + " m)");
            Check(WaterOptics.Sight(densDeep) >= WaterOptics.GameMinVisibility - 1e-3,
                o.Type + ": sight >= 10 m at the strongest attenuation (200 m night attenuation x2 " + WaterOptics.Sight(densDeep).ToString("0.0") + " m)");
            Check(brightNight >= WaterOptics.GameMinBright - 1e-6, o.Type + ": light >= the floor deep at night (" + brightNight.ToString("0.000") + "; 3 m noon " + bright.ToString("0.000") + ")");
            Check(Math.Abs(o.Visibility - Math.Max(WaterOptics.GameMinVisibility, o.NaturalVisibility)) < 1e-4 && o.NaturalVisibility <= 80f,
                o.Type + ": played sight = the published natural sight, floored at 10 m, never past pure water's ~80 m (" + o.Visibility.ToString("0.0") + " m; natural " + o.NaturalVisibility.ToString("0.0") + " m)");
            var bg = o.Grade * WaterOptics.BodyHue; float lum = 0.2126f * bg.X + 0.7152f * bg.Y + 0.0722f * bg.Z;
            Check(lum >= WaterOptics.GameMinColour, o.Type + ": above water no darker than the floor (body luminance " + lum.ToString("0.00") + "; the cool sea 0.72)");
        }
        var cool = WaterOptics.Of(WaterType.CoolOpen);
        Check(Math.Abs(cool.NaturalVisibility - 7.3f) < 0.1f && Math.Abs(cool.Visibility - 10f) < 0.01f, "the default cool sea: natural 7.3 m (Pitarch FU 5 median Secchi 9.95 m, Kd 0.099), played at the 10 m floor");
        var nat = new[] { 18.3f, 7.3f, 2.5f, 10.0f, 10.0f, 1.5f, 1.3f, 0.6f, 0.8f };
        bool natOk = true; string natS = "";
        for (int i = 0; i < WaterOptics.Types; i++) { var oi = WaterOptics.Of((WaterType)i); natS += " " + oi.Type + " " + oi.NaturalVisibility.ToString("0.0"); if (Math.Abs(oi.NaturalVisibility - nat[i]) > 0.06f) natOk = false; }
        Check(natOk, "the natural sights are the header's (y = 4.8 / (7.5 / Secchi - Kd)):" + natS);
        var riv = WaterOptics.Of(WaterType.River);
        Check(riv.NaturalVisibility >= 0.25f && riv.NaturalVisibility <= 10.75f, "river: inside the 96 NZ rivers' measured black-disc range 0.25-10.75 m (Davies-Colley & Close 1990)");
        var order = Enumerable.Range(0, WaterOptics.Types).Select(i => WaterOptics.Of((WaterType)i)).ToArray();
        bool ordered = true;
        for (int i = 0; i < order.Length; i++) for (int j = 0; j < order.Length; j++)
            if (order[i].NaturalVisibility < order[j].NaturalVisibility - 1e-3 && order[i].Visibility > order[j].Visibility + 1e-3) ordered = false;
        Check(ordered, "the played sight keeps the natural order (murkier water never sees farther)");
        var hum = WaterOptics.Of(WaterType.Humic);
        Check(hum.NaturalVisibility < 1.5f && Math.Abs(hum.Visibility - WaterOptics.GameMinVisibility) < 0.01f, "humic: natural sight under 1.5 m, played at the 10 m floor");
        var warm = WaterOptics.Of(WaterType.WarmOpen);
        Check(warm.Visibility > 18f && warm.Visibility < 19f, "warm open sea: its natural 18.3 m (no floor needed; the Hawaii photo: the bed shows to roughly 10-20 m)");
        {
            double b1, d1, b2, d2;
            WaterOptics.Underwater(cool, 3, 1, 1, 37.5, 1, 1.25, 0.8, out b1, out d1);
            WaterOptics.Underwater(cool, 30, 1, 1, 37.5, 1, 1.25, 0.8, out b2, out d2);
            Check(Math.Abs(d1 - d2) < 1e-9, "no extra murk with depth (the old +0.06 /m is gone)");
            WaterOptics.SightOverride = 120; WaterOptics.Underwater(cool, 3, 1, 1, 37.5, 1, 1.25, 1.6, out b1, out d1);
            Check(Math.Abs(WaterOptics.Sight(d1) - 120) < 0.5, "/water sight 120: exactly 120 m whatever the attenuation");
            WaterOptics.SightOverride = 3; WaterOptics.Underwater(cool, 3, 1, 1, 37.5, 1, 1.25, 0.8, out b1, out d1);
            Check(WaterOptics.Sight(d1) >= WaterOptics.GameMinVisibility - 1e-3, "an override under 10 m still meets the 10 m floor");
            WaterOptics.SightOverride = double.NaN;
            // the light: the level radiance over a sunlit mid-grey's, from Tyler 1960's distribution (UP 30 -> 0.16)
            WaterOptics.Underwater(cool, 3, 1, 1, 37.5, 1, 1.25, 0.8, out b1, out d1);
            double grey = 0.5 / Math.PI * 37.5;
            double share = WaterOptics.FogShareFor(WaterOptics.ClearUp);
            // independent integral of L_h UP^mu cos over the upper hemisphere (numeric), so the closed form is checked
            double sum = 0; int nStep = 20000; for (int k = 0; k < nStep; k++) { double mu = (k + 0.5) / nStep; sum += Math.Pow(30, mu) * mu / nStep; }
            double shareNum = (1.0 / (2 * Math.PI * sum)) / (0.5 / Math.PI);
            Check(Math.Abs(share - shareNum) < 1e-4 && Math.Abs(share - 0.159) < 0.005 && Math.Abs(b1 / grey - share) < 0.002,
                "noon, sun overhead: the fog's light is L_h / E_d of Tyler's shape over a grey's: " + share.ToString("0.000") + " (numeric " + shareNum.ToString("0.000") + "; was 0.25)");
            Check(Math.Abs(FogShader.Gradient(1) - 30) < 1e-9 && Math.Abs(FogShader.Gradient(-1) - 1 / 6.6) < 1e-9 && FogShader.Gradient(0) == 1
                && Math.Abs(FogShader.Gradient(1, 1) - 10) < 1e-9 && Math.Abs(FogShader.Gradient(-1, 1) - 1 / 3.0) < 1e-9 && Math.Abs(FogShader.Gradient(1, 2) - 30) < 1e-9,
                "the look up/down is Tyler 1960's (zenith x30, nadir 1/6.6; brown the same) and green's bridge (x10, 1/3)");
            WaterOptics.Underwater(cool, 3, 1, 1, 37.5, 1, 2.5, 0.8, out b2, out d2);
            Check(Math.Abs(b2 / b1 - 2) < 1e-6, "/water scatter scales the light (2.5 = twice the default 1.25)");
        }

        string srcW = File.ReadAllText(hlsl);
        // 4b. THE FOG COLOUR AS THE SHADER GETS IT (the engine: one byte per channel, read as sRGB; the shader x FogGain)
        {
            bool hueKept = true, levelOk = true; string worst = "";
            foreach (double L in new[] { 0.02, 0.1, 0.5, 1.0, 2.0 })
            {
                float r, g, b; FogShader.EncodeColour(L, out r, out g, out b);
                var c = new Color(r, g, b, 1f);
                Vector3 lin = c.ToVector3().ToLinearRGB() * (float)FogShader.FogGain;   // the game's own conversion (VRage.Math)
                double lum = 0.2126 * lin.X + 0.7152 * lin.Y + 0.0722 * lin.Z;
                double tol = L < 0.05 ? 0.12 : 0.04;                                   // a byte's step at the floor's level
                if (Math.Abs(lum / L - 1) > tol) { levelOk = false; worst += " L " + L + " -> " + lum.ToString("0.0000"); }
                if (Math.Abs(lin.X / lin.Z - FogShader.LinearHue[0]) > 0.03 || Math.Abs(lin.Y / lin.Z - FogShader.LinearHue[1]) > 0.03) { hueKept = false; worst += " hue@" + L; }
                double er, eg, eb; FogShader.EngineFog(r, g, b, out er, out eg, out eb);
                if (Math.Abs(er - lin.X) > 1e-5 || Math.Abs(eg - lin.Y) > 1e-5 || Math.Abs(eb - lin.Z) > 1e-5) { levelOk = false; worst += " mirror@" + L; }
            }
            Check(levelOk, "the fog's light reaches the shader at the level asked, through the game's own byte + sRGB step (VRage Color, ToLinearRGB)" + worst);
            Check(hueKept, "the fog's hue in the shader is the one the game showed before (linear " + FogShader.LinearHue[0].ToString("0.000") + " : " + FogShader.LinearHue[1].ToString("0.000") + " : 1)" + worst);
            float r0, g0, b0; FogShader.EncodeColour(10, out r0, out g0, out b0);
            Check(r0 <= 1 && g0 <= 1 && b0 <= 1 && b0 > 0.999f, "a light over the gain's reach saturates at 1, no wrap");
            float r1, g1, b1; FogShader.EncodeColour(2.0, out r1, out g1, out b1);
            Check(b1 < 1f, "a noon fog at the surface (light 2.0) fits under the byte's top with FogGain 8 (blue " + b1.ToString("0.000") + ")");
            Check(r1 < 0.5f * g1, "the fog stays water-coloured (red under half of green: the shader's guard)");
            Check(srcW.Contains("static const float HW_FOG_GAIN_W = " + FogShader.FogGain.ToString("0.0", CultureInfo.InvariantCulture) + ";")
                && srcW.Contains("static const float HW_FOG_UP = " + WaterOptics.ClearUp.ToString("0.0", CultureInfo.InvariantCulture) + ", HW_FOG_DOWN = " + WaterOptics.ClearDown.ToString("0.0", CultureInfo.InvariantCulture)
                    + ", HW_FOG_UP_GREEN = " + WaterOptics.GreenUp.ToString("0.0", CultureInfo.InvariantCulture) + ", HW_FOG_DOWN_GREEN = " + WaterOptics.GreenDown.ToString("0.0", CultureInfo.InvariantCulture) + ";")
                && srcW.Contains("abs(HW_UnderFogSpectrum(frame_.Fog.density).r - 1.97) < 0.01"),
                "the water shader's fog gain and measured up/down gradient equal FogShader's");
            string fogPatch, why0; fogPatch = FogShader.Patch("#ifndef X\nfloat3 Fog(float3 color, float3 fogColor, float dist, float fogMultiplier)\n{\n    float b = frame_.Fog.density;\n    float fog0 = fogMultiplier * FogUniform(dist, b);\n    return lerp(color, fogColor, fog0);\n}\n#endif\n", out why0);
            Check(fogPatch != null && fogPatch.Contains("pow(hwGreen ? 10.0 : 30.0, hwS) : pow(hwGreen ? 3.0 : 6.6, hwS)"), "the engine fog's up/down gradient is the same measured pair (" + (why0 ?? "") + ")");
            Check(!Regex.IsMatch(srcW, @"frame_\.Fog\.color\s*\*\s*(0\.3|fogT|veil)"), "every use of the fog colour under the water goes through HW_WaterFogColour (gain + gradient)");
            Check(Regex.Matches(srcW, @"HW_WaterFogColour\(").Count >= 4, "the underside's light, both fog blends and the veil use HW_WaterFogColour");
        }
        {
            WaterOptics.Frame(1.0, 0.08);
            float a0 = WaterOptics.ShaftAlpha(1, 0), a10 = WaterOptics.ShaftAlpha(1, 10);
            Check(Math.Abs(a0 - 0.30 / 0.87) < 1e-3 && Math.Abs(a10 / a0 - Math.Exp(-0.8)) < 1e-3, "shafts: 30% of the fog's light, faded by the same fog (" + a0.ToString("0.000") + ", at 10 m " + a10.ToString("0.000") + ")");
            WaterOptics.Frame(0.0, 0.08);
            Check(Math.Abs(WaterOptics.ShaftAlpha(1, 0) - 0.10f) < 1e-4, "shafts never under their old 0.10");
            Check(WaterOptics.ShaftLength(20, 0) >= 26 && WaterOptics.ShaftLength(1, 0) >= 5 && WaterOptics.ShaftLength(200, 1) <= 45, "shafts reach down past the eye (20 m deep: " + WaterOptics.ShaftLength(20, 0) + " m), 45 m at most");
        }

        // the green and brown types: their grade is the FU class's hue over the body's (re-derived)
        var coast = WaterOptics.Of(WaterType.Coastal);
        Check(Near3(new Vector3(0.78f, 1.08f, 1.16f), coast.Grade) && Near3(new Vector3(0.32f, 0.78f, 1.06f), coast.Ocean)
            && Near3(WaterOptics.FuGrade(new Vector3(0.597f, 1f, 0.116f), 2.4f), WaterOptics.Of(WaterType.Eutrophic).Grade)
            && Near3(WaterOptics.FuGrade(new Vector3(1f, 0.641f, 0.055f), 2.6f), WaterOptics.Of(WaterType.Humic).Grade)
            && Near3(WaterOptics.FuGrade(new Vector3(1f, 0.917f, 0.087f), 2.4f), WaterOptics.Of(WaterType.River).Grade),
            "coastal pigment is sapphire-turquoise; green and brown grades stay FuGrade");

        // 5. the shader's tables are the model's
        string src = File.ReadAllText(hlsl);
        // 2026-11-01: the sprites are compiled only into variants without ALPHA_CUTOUT (Pixels.cs), and the game takes that
        // variant from MyTransparentMaterial.AlphaCutout -- so every material the plugin makes must say alphaCutout: false.
        {
            int made = 0, bad = 0;
            var rx = new System.Text.RegularExpressions.Regex(@"new MyTransparentMaterial\(.*?alphaCutout:\s*(\w+)", System.Text.RegularExpressions.RegexOptions.Singleline);
            foreach (var cs in Directory.GetFiles("../../WaterCore/src", "*.cs", SearchOption.AllDirectories))
            {
                // each constructor call, up to the next one (its comments may hold ';'), must name alphaCutout and say false
                string[] parts = File.ReadAllText(cs).Split(new[] { "new MyTransparentMaterial(" }, StringSplitOptions.None);
                for (int k = 1; k < parts.Length; k++)
                {
                    made++;
                    var m = rx.Match("new MyTransparentMaterial(" + parts[k]);
                    if (!m.Success || m.Groups[1].Value != "false") bad++;
                }
            }
            bool neg = rx.Match("new MyTransparentMaterial(a, b, alphaCutout: true, c);").Groups[1].Value == "true";
            Check(made > 0 && bad == 0 && neg, "every material the plugin makes has alphaCutout: false (" + made + " made, " + bad + " not), so no sprite needs the ALPHA_CUTOUT variants; control: a true is seen " + neg);
            // 2026-11-03: the sprite block is compiled only without LIT_PARTICLE (Pixels.cs); the game sets it from the material's
            // CanBeAffectedByOtherLights -- the 6th argument -- so every material that draws a sprite (marker under -3) must pass false.
            Func<string, string> sixth = call => { int d = 0, k = 0, st = call.IndexOf('(') + 1; for (int q = st; q < call.Length; q++) { char ch = call[q]; if (ch == '(' || ch == '[') d++; else if (ch == ')' || ch == ']') { if (d == 0) break; d--; } else if (ch == ',' && d == 0) { k++; if (k == 5) st = q + 1; else if (k == 6) return call.Substring(st, q - st).Trim(); } } return null; };
            int spriteMats = 0, lit = 0;
            foreach (var cs in new[] { "../../WaterCore/src/Water/RevaleVisualSupport.cs", "../../WaterCore/src/Worlds/LeakBubbles.cs", "../../WaterCore/src/Water/VolumeLook.cs" })
            {
                string t = File.ReadAllText(cs);
                foreach (var part in t.Split(new[] { "new MyTransparentMaterial(" }, StringSplitOptions.None).Skip(1))
                {
                    // strip line comments so a comma in a comment is not an argument
                    var clean = string.Join("\n", ("(" + part).Split('\n').Select(l => { int c = l.IndexOf("//"); return c >= 0 ? l.Substring(0, c) : l; }));
                    spriteMats++; if (sixth(clean) != "false") lit++;
                }
            }
            bool litNeg = sixth("(a, b, c, d, 1f, true, false, x)") == "true";
            Check(spriteMats >= 3 && lit == 0 && litNeg, "every sprite material is unlit (canBeAffectedByLights false: " + spriteMats + " made, " + lit + " lit), so the sprites need no LIT_PARTICLE variant; control: a true is seen " + litNeg);
        }
        float[] G = Floats(src, "HW_TYPE_GRADE"), O = Floats(src, "HW_TYPE_OCEAN"), K = Floats(src, "HW_TYPE_K");
        bool same = G.Length == 27 && O.Length == 27 && K.Length == 9;
        for (int i = 0; same && i < 9; i++)
        {
            var o = WaterOptics.Of((WaterType)i);
            same &= Near(G[3 * i], o.Grade.X) && Near(G[3 * i + 1], o.Grade.Y) && Near(G[3 * i + 2], o.Grade.Z);
            same &= Near(O[3 * i], o.Ocean.X) && Near(O[3 * i + 1], o.Ocean.Y) && Near(O[3 * i + 2], o.Ocean.Z);
            same &= Near(K[i], o.ShaderK);
            if (!same) Console.WriteLine("    differs at type " + (WaterType)i);
        }
        Check(same, "the shader's HW_TYPE_GRADE / OCEAN / K equal WaterOptics");
        var dg = WaterOptics.Of(WaterType.CoolOpen);
        Check(src.Contains("HW_OCEAN_GRADE = float3(0.669, 0.817, 1.206)") && src.Contains("HW_OCEAN = float3(0.222, 0.511, 0.9815)")
            && Near3(new Vector3(0.669f, 0.817f, 1.206f), dg.Grade) && Near3(new Vector3(0.222f, 0.511f, 0.9815f), dg.Ocean),
            "the default CoolOpen grade and ocean pigment are sapphire-blue");

        // 6. methane and the bloom untouched
        Check(Regex.IsMatch(src, @"void HW_ApplyOptics\(float code, float depthM\)\s*\{\s*if \(HW_Methane \|\| HW_Bloom\) return;"), "HW_ApplyOptics leaves methane and the bloom alone");
        Check(src.Contains("static const float HW_K_CH4 = 0.15;") && src.Contains("static const float3 HW_BODY_CH4 = float3(0.0900, 0.0420, 0.0110);")
            && src.Contains("static const float3 HW_OCEAN_CH4 = float3(3.00, 1.86, 0.66);"), "methane's look constants unchanged");
        Check(src.Contains("HW_Locean = HW_OCEAN_BLOOM; HW_Lgrade = 1;") && src.Contains("HW_Locean = HW_OCEAN_CH4; HW_Lgrade = 1;"), "methane and bloom keep their own colour set");
        Vector3 col; float dens2; double sk;
        Check(LiquidFog.Plain(Liquids.MethaneKind, 3, 1, 1, 0.8, out col, out dens2, out sk) && LiquidFog.Plain(Liquids.BloomKind, 3, 1, 1, 0.8, out col, out dens2, out sk),
            "under methane and the bloom the plain fog still rules (LiquidFog.Plain)");
        Check(!LiquidFog.Plain(Liquids.WaterKind, 3, 1, 1, 0.8, out col, out dens2, out sk), "water goes the typed path");

        {
            // 2026-10-31: the shafts scatter by each type's RECORDED c (HW_SHAFT_C), not the gameplay fog (owner: "Im not seing sun shafts at any setting")
            var m = System.Text.RegularExpressions.Regex.Match(srcW, @"static const float HW_SHAFT_C\[9\] = \{([^}]*)\}");
            bool okC = m.Success; string got = "";
            if (okC)
            {
                var v = m.Groups[1].Value.Split(',');
                okC = v.Length == WaterOptics.Types;
                for (int i = 0; okC && i < v.Length; i++)
                {
                    double cs = double.Parse(v[i].Trim(), CultureInfo.InvariantCulture), cr = WaterOptics.SightK / WaterOptics.Of((WaterType)i).NaturalVisibility;
                    got += " " + (WaterType)i + " " + cs.ToString("0.000", CultureInfo.InvariantCulture);
                    if (Math.Abs(cs - cr) > 0.001) okC = false;
                }
            }
            Check(okC, "the shader's shaft c table is each type's recorded c = 4.8 / natural sight:" + got);
            Check(UnderParticles.ShaftWord(WaterType.Humic) == UnderParticles.ShaftCode + 256 * (int)WaterType.Humic, "the shaft word carries the water type (code + 256 x type)");
        }
        {
            // 2026-10-31 STAGE 2 events (UnderParticles.Events / EventConstants): the entry burst and the silt clouds
            double w250 = UnderParticles.SettleSpeed(250e-6), w30 = UnderParticles.SettleSpeed(30e-6), stokes30 = 1.65 * 9.81 * 30e-6 * 30e-6 / (18 * 1.0e-6);
            Check(w250 > 0.028 && w250 < 0.036, "medium sand (0.25 mm) settles at about 3 cm/s (Ferguson & Church 2004): " + w250.ToString("0.0000", CultureInfo.InvariantCulture) + " m/s");
            Check(Math.Abs(w30 / stokes30 - 1) < 0.05, "silt (30 um) settles at the Stokes speed, the law's small-grain limit: " + w30.ToString("0.000000", CultureInfo.InvariantCulture) + " vs " + stokes30.ToString("0.000000", CultureInfo.InvariantCulture) + " m/s");
            Vector3D up = Vector3D.Up; var oC = WaterOptics.Of(WaterType.Coastal);
            UnderParticles.ClearEvents();
            int e0 = UnderParticles.Entries; double t = 100;
            for (int i = 0; i < 10; i++) { t += 1 / 60.0; UnderParticles.BodyVelocity = new Vector3D(0, -4, 0); UnderParticles.Events(t, new Vector3D(0, 1 - 4 * (t - 100), 0), up, -1, false, 4, oC); }
            t += 1 / 60.0; UnderParticles.BodyVelocity = new Vector3D(0, -4, 0); UnderParticles.Events(t, new Vector3D(0, -0.5, 0), up, 0.3, false, 4, oC);
            Vector4 ec; Vector2 euv; float er; Vector3 en;
            bool shown = UnderParticles.EventConstants(0, new Vector3D(0, -0.5, 3), up, 0.8, t + 1, out ec, out euv, out er, out en);
            Check(UnderParticles.Entries == e0 + 1 && shown && Math.Floor(ec.W / 100) == 1 && Math.Abs(en.X - 4) < 1e-3, "a 4 m/s entry makes one burst, drawn as kind 1 with its speed (" + (UnderParticles.Entries - e0) + ", w " + ec.W.ToString("0.00", CultureInfo.InvariantCulture) + ")");
            Check(!UnderParticles.EventConstants(0, Vector3D.Zero, up, 0.8, t + UnderParticles.EntryLife + 0.1, out ec, out euv, out er, out en), "the burst is gone after its life");
            UnderParticles.ClearEvents(); e0 = UnderParticles.Entries; t += 10;
            for (int i = 0; i < 10; i++) { t += 1 / 60.0; UnderParticles.BodyVelocity = new Vector3D(0, -0.5, 0); UnderParticles.Events(t, new Vector3D(0, 0.2, 0), up, -1, false, 0.5, oC); }
            t += 1 / 60.0; UnderParticles.BodyVelocity = new Vector3D(0, -0.5, 0); UnderParticles.Events(t, new Vector3D(0, 0.1, 0), up, 0.1, false, 0.5, oC);
            Check(UnderParticles.Entries == e0, "control: easing in at 0.5 m/s makes no burst");
            UnderParticles.ClearEvents();
            t += 10;
            for (int i = 0; i <= 30; i++)
            {
                t += 0.1;
                UnderParticles.Events(t, new Vector3D(0.3 * i, -4.1, 0), up, 4, true, 3.0, oC);
            }
            for (int eventIndex = 0; eventIndex < UnderParticles.EventCount; eventIndex++)
                Check(!UnderParticles.EventConstants(eventIndex, new Vector3D(6, -4, 2), up, 5, t, out ec, out euv, out er, out en),
                    "running on the bed does not draw underwater footprints (event " + eventIndex + ")");
            // 2026-10-31 STAGE 3: the jetpack's stream follows the pack while it runs, and its bubbles outlive it by JetLife
            {
                UnderParticles.ClearEvents(); double tj = 3000; var oJ = WaterOptics.Of(WaterType.CoolOpen);
                for (int i = 0; i < 60; i++) { tj += 1 / 60.0; UnderParticles.BodyVelocity = new Vector3D(1, 0, 0); UnderParticles.JetRunning = true; UnderParticles.JetPack = new Vector3D(i / 60.0, -3, 0); UnderParticles.Events(tj, new Vector3D(i / 60.0, -3.4, 0), up, 2.5, false, 1, oJ); }
                Vector4 jc; Vector2 ju; float jr; Vector3 jn;
                bool on = UnderParticles.EventConstants(5, Vector3D.Zero, up, 0.5, tj, out jc, out ju, out jr, out jn);
                Check(on && Math.Floor(jc.W / 100) == 3 && jc.W - 300 < 1e-3 && Math.Abs(jn.X - 1) < 1e-4 && Math.Abs(jc.X - 59 / 60.0) < 1e-3, "a running jetpack under water is one kind-3 event at the pack, with the body's velocity (w " + jc.W.ToString("0.00", CultureInfo.InvariantCulture) + ")");
                tj += 1 / 60.0; UnderParticles.JetRunning = false; UnderParticles.Events(tj, new Vector3D(1, -3.4, 0), up, 2.5, false, 1, oJ);
                on = UnderParticles.EventConstants(5, Vector3D.Zero, up, 0.5, tj + 2, out jc, out ju, out jr, out jn);
                Check(on && Math.Abs(jc.W - 302) < 1e-2, "stopped, its bubbles keep rising: 2 s after, w = 302 (" + jc.W.ToString("0.00", CultureInfo.InvariantCulture) + ")");
                Check(!UnderParticles.EventConstants(5, Vector3D.Zero, up, 0.5, tj + UnderParticles.JetLife + 0.5, out jc, out ju, out jr, out jn), "and are gone after the jet's bubble life");
                UnderParticles.ClearEvents(); tj += 20;
                for (int i = 0; i < 10; i++) { tj += 1 / 60.0; UnderParticles.JetRunning = true; UnderParticles.JetPack = new Vector3D(0, 1, 0); UnderParticles.Events(tj, new Vector3D(0, 0.6, 0), up, -1, false, 0, oJ); }
                Check(!UnderParticles.EventConstants(5, Vector3D.Zero, up, 0.5, tj, out jc, out ju, out jr, out jn), "control: a jetpack running over the water makes no bubbles");
                // the seeps' table in the shader: a chance per cell, none in rivers or glacial water
                var mS = System.Text.RegularExpressions.Regex.Match(srcW, @"static const float HW_SEEP_F\[9\] = \{([^}]*)\}");
                bool okS = mS.Success; string gotS = "";
                if (okS)
                {
                    var v = mS.Groups[1].Value.Split(',');
                    okS = v.Length == 9;
                    for (int i = 0; okS && i < 9; i++)
                    {
                        double fS = double.Parse(v[i].Trim(), CultureInfo.InvariantCulture), pv = fS / 1000 * 144 / (2.0e-6 * 86400);
                        gotS += " " + (WaterType)i + " " + pv.ToString("0.000", CultureInfo.InvariantCulture);
                        if (pv < 0 || pv > 1 || fS > 10.82) okS = false;    // inside the reviewed 0.05-10.8 L/m^2/d range, a chance per cell
                        if (((WaterType)i == WaterType.River || (WaterType)i == WaterType.Glacial) && fS != 0) okS = false;
                    }
                }
                Check(okS, "gas seeps: a vent's chance per 12 m cell from each type's areal flux / a vent's mean flow, none in rivers or glacial water:" + gotS);
            }
            // 2026-10-31 STAGE 4: hand tools under water
            {
                UnderParticles.ClearEvents(); double tt4 = 4000; var o4 = WaterOptics.Of(WaterType.Coastal);
                Vector4 tc4; Vector2 tu4; float tr4; Vector3 tn4;
                for (int i = 0; i < 30; i++) { tt4 += 1 / 60.0; UnderParticles.ToolKind = 1; UnderParticles.ToolAt = new Vector3D(0.5, -3, -1); UnderParticles.Events(tt4, new Vector3D(0, -3.2, 0), up, 2.5, true, 0, o4); }
                bool w4 = UnderParticles.EventConstants(6, Vector3D.Zero, up, 0.5, tt4, out tc4, out tu4, out tr4, out tn4);
                Check(w4 && Math.Floor(tc4.W / 100) == 4 && Math.Abs(tn4.X - 1) < 1e-4 && UnderParticles.ArcBurning, "a welder at work under water: one kind-4 event at its muzzle, and the arc burns");
                tt4 += 1 / 60.0; UnderParticles.Events(tt4, new Vector3D(0, -3.2, 0), up, 2.5, true, 0, o4);
                Check(!UnderParticles.ArcBurning && UnderParticles.EventConstants(6, Vector3D.Zero, up, 0.5, tt4 + 1, out tc4, out tu4, out tr4, out tn4) && Math.Abs(tc4.W - 401) < 1e-2, "let go: the arc goes out at once, its bubbles keep rising (w " + tc4.W.ToString("0.00", CultureInfo.InvariantCulture) + ")");
                double ws = UnderParticles.SettleSpeed(UnderParticles.SteelD, 6.85);
                Check(ws > 0.006 && ws < 0.010, "steel dust (50 um) settles at about 8 mm/s by Ferguson & Church: " + ws.ToString("0.0000", CultureInfo.InvariantCulture) + " m/s");
                UnderParticles.ClearEvents();
                for (int i = 0; i < 10; i++) { tt4 += 1 / 60.0; UnderParticles.ToolKind = 2; UnderParticles.ToolAt = new Vector3D(0.5, -3, -1); UnderParticles.Events(tt4, new Vector3D(0, -3.2, 0), up, 2.5, true, 0, o4); }
                w4 = UnderParticles.EventConstants(6, Vector3D.Zero, up, 0.5, tt4, out tc4, out tu4, out tr4, out tn4);
                Check(w4 && Math.Abs(tn4.X - 2) < 1e-4 && Math.Abs(tn4.Y - ws) < 1e-6 && !UnderParticles.ArcBurning, "a grinder: kind 4, tool 2, the steel's settling speed, no arc");
                UnderParticles.ClearEvents();
                for (int i = 0; i < 10; i++) { tt4 += 1 / 60.0; UnderParticles.ToolKind = 1; UnderParticles.ToolAt = new Vector3D(0.5, 1, -1); UnderParticles.Events(tt4, new Vector3D(0, 0.6, 0), up, -1, true, 0, o4); }
                Check(!UnderParticles.EventConstants(6, Vector3D.Zero, up, 0.5, tt4, out tc4, out tu4, out tr4, out tn4) && !UnderParticles.ArcBurning, "control: welding in the air makes nothing in the water");
            }
            // 2026-10-31 THIRD PERSON ABOVE THE WATER: the water's look rides in one float and comes back within its steps
            {
                double r0 = 0.012, g0 = 0.085, b0 = 0.14, d0 = 0.0096, r1, g1, b1, d1;
                float code = UnderParticles.EncodeLook(r0, g0, b0, d0);
                UnderParticles.DecodeLook(code, out r1, out g1, out b1, out d1);
                double L0 = 0.2126 * r0 + 0.7152 * g0 + 0.0722 * b0, L1 = 0.2126 * r1 + 0.7152 * g1 + 0.0722 * b1;
                Check(code >= 2 && code < 16777216 && code == Math.Floor(code), "the look code is a whole number a float holds exactly (" + code.ToString("0", CultureInfo.InvariantCulture) + ")");
                Check(Math.Abs(L1 / L0 - 1) < 0.03 && Math.Abs(r1 - r0) < 0.04 * L0 && Math.Abs(b1 - b0) < 0.04 * L0 && Math.Abs(d1 / d0 - 1) < 0.35,
                    "the look comes back within its steps: L " + L1.ToString("0.0000", CultureInfo.InvariantCulture) + " (" + L0.ToString("0.0000", CultureInfo.InvariantCulture) + "), density " + d1.ToString("0.0000", CultureInfo.InvariantCulture));
                double eyeS = UnderParticles.SignedEyeDepth(new Vector3D(0, 1.5, 0), new Vector3D(0, -2, -3), 2.0, Vector3D.Up);
                Check(Math.Abs(eyeS + 1.5) < 1e-9, "a camera 1.5 m over the water has a signed depth of -1.5 m: " + eyeS.ToString("0.000", CultureInfo.InvariantCulture));
                Vector4 cc; Vector3 cn; Vector2 cu; float cr;
                UnderParticles.Constants(new Vector3D(0, 1.5, 0), Vector3D.Up, -1.5, Vector3D.Zero, 200, oC, 1f, 0, false, false, 2.0, out cc, out cn, out cu, out cr, new Vector3D(0, -2, -3), new Vector3D(0, -1.2, -3), Vector3D.Zero);
                Check(cr < -1.49f && cr > -1.51f, "the sprites carry the negative depth (they used to be clamped to 0): " + cr.ToString("0.00", CultureInfo.InvariantCulture));
            }
            string dump = Environment.GetEnvironmentVariable("EVENT_DUMP");
            if (dump != null)
            {
                // the preview's input: a dive at 4 m/s seen 1.2 s later, and three strides on a sandy and a silty bed 2 s after the first
                var lines = new System.Collections.Generic.List<string>();
                foreach (var ty in new[] { WaterType.Coastal, WaterType.SandShallow, WaterType.Glacial })
                {
                    var o = WaterOptics.Of(ty); UnderParticles.ClearEvents(); double tt = 500;
                    UnderParticles.BodyVelocity = new Vector3D(0, -4, 0); UnderParticles.Events(tt, new Vector3D(0, 1, 0), up, -1, false, 4, o);
                    tt += 1 / 60.0; UnderParticles.BodyVelocity = new Vector3D(0, -4, 0); UnderParticles.Events(tt, new Vector3D(0, -0.6, 0), up, 0.4, false, 4, o);
                    Vector3D eye = new Vector3D(0, -0.5, 3.5);
                    UnderParticles.EventConstants(0, eye, up, 0.5, tt + 1.2, out ec, out euv, out er, out en);
                    lines.Add(string.Format(CultureInfo.InvariantCulture, "entry {0} {1} {2} {3} {4} {5} {6} {7} {8} {9} {10}", ty, ec.X, ec.Y, ec.Z, ec.W, euv.X, euv.Y, er, en.X, en.Y, en.Z));
                    UnderParticles.ClearEvents(); tt = 900;
                    for (int i = 0; i <= 16; i++) { tt += 0.125; UnderParticles.Events(tt, new Vector3D(0.125 * i, -3.1, 0), up, 3.6, true, 1.0, o); }
                    Vector3D eye2 = new Vector3D(1.0, -3.0, 4.0);
                    for (int ei = 1; ei <= 4; ei++)
                        if (UnderParticles.EventConstants(ei, eye2, up, 1.9, tt + 1.0, out ec, out euv, out er, out en))
                            lines.Add(string.Format(CultureInfo.InvariantCulture, "silt {0} {1} {2} {3} {4} {5} {6} {7} {8} {9} {10}", ty, ec.X, ec.Y, ec.Z, ec.W, euv.X, euv.Y, er, en.X, en.Y, en.Z));
                }
                {
                    // third person ABOVE the water: the camera 1.6 m over the surface, the body 2 m under it and 3.5 m ahead
                    var o = WaterOptics.Of(WaterType.Coastal); UnderParticles.ClearEvents();
                    Vector3D eye = new Vector3D(0, 1.6, 0), bodyP = new Vector3D(0, -2.0, -3.5), mouth = new Vector3D(0, -1.25, -3.6);
                    float look = UnderParticles.AboveLook(o, 2.0, 0.77, WaterOptics.DefaultSun, 1.25, 0.8);
                    double eyeS = UnderParticles.SignedEyeDepth(eye, bodyP, 2.0, up);
                    Vector4 cc = default(Vector4); Vector3 cn = default(Vector3); Vector2 cu = default(Vector2); float cr = 0; double tt = 1200;
                    UnderParticles.BodyVelocity = new Vector3D(0, -4, 0); UnderParticles.Events(tt - 0.6, bodyP + up * 2.2, up, -1, false, 4, o);
                    for (int i = 0; i < 40; i++) { tt += 1 / 60.0; UnderParticles.BodyVelocity = Vector3D.Zero; UnderParticles.Constants(eye, up, eyeS, Vector3D.Zero, tt, o, 1f, 0, false, false, 1.4, out cc, out cn, out cu, out cr, bodyP, mouth, Vector3D.Zero); }
                    lines.Add(string.Format(CultureInfo.InvariantCulture, "above motes {0} {1} {2} {3} {4} {5} {6} {7} {8} {9} {10} {11}", cc.X, cc.Y, cc.Z, cc.W, cu.X, cu.Y, cr, cn.X, cn.Y, cn.Z, look, eyeS));
                    if (UnderParticles.BodyConstants(eye, up, eyeS, out cc, out cu, out cr))
                        lines.Add(string.Format(CultureInfo.InvariantCulture, "above body {0} {1} {2} {3} {4} {5} {6} 0 1 0 {7} {8}", cc.X, cc.Y, cc.Z, cc.W, cu.X, cu.Y, cr, look, eyeS));
                    Vector4 ec2; Vector2 eu2; float er2; Vector3 en2;
                    UnderParticles.ClearEvents(); tt = 1300;
                    UnderParticles.BodyVelocity = new Vector3D(0, -4, 0); UnderParticles.Events(tt, bodyP + up * 2.2, up, -1, false, 4, o);
                    tt += 1 / 60.0; UnderParticles.BodyVelocity = new Vector3D(0, -4, 0); UnderParticles.Events(tt, bodyP, up, 1.5, false, 4, o);
                    if (UnderParticles.EventConstants(0, eye, up, eyeS, tt + 1.0, out ec2, out eu2, out er2, out en2))
                        lines.Add(string.Format(CultureInfo.InvariantCulture, "above entry {0} {1} {2} {3} {4} {5} {6} {7} {8} {9} {10} {11}", ec2.X, ec2.Y, ec2.Z, ec2.W, eu2.X, eu2.Y, er2, en2.X, en2.Y, en2.Z, look, eyeS));
                    // the jetpack seen from above: the pack 1.5 m under, the body swimming at 1.2 m/s for 3 s
                    UnderParticles.ClearEvents(); tt = 1350;
                    for (int i = 0; i < 180; i++) { tt += 1 / 60.0; UnderParticles.BodyVelocity = new Vector3D(1.2, 0, 0); UnderParticles.JetRunning = true; UnderParticles.JetPack = new Vector3D(-1.8 + 1.2 * (i / 60.0) - 3.6, -1.5, -3.5); UnderParticles.Events(tt, new Vector3D(-5.4 + 1.2 * (i / 60.0), -1.9, -3.5), up, 1.3, false, 1.2, o); }
                    if (UnderParticles.EventConstants(5, eye, up, eyeS, tt, out ec2, out eu2, out er2, out en2))
                        lines.Add(string.Format(CultureInfo.InvariantCulture, "above jet {0} {1} {2} {3} {4} {5} {6} {7} {8} {9} {10} {11} {12}", ec2.X, ec2.Y, ec2.Z, ec2.W, eu2.X, eu2.Y, er2, en2.X, en2.Y, en2.Z, look, eyeS, tt));
                    // tools under water, seen by a camera in the water 1.2 m from the muzzle (eye 2.4 m down)
                    foreach (int tk in new[] { 1, 2, 3 })
                    {
                        UnderParticles.ClearEvents(); double t5 = 1500 + tk * 100;
                        for (int i = 0; i < 360; i++) { t5 += 1 / 60.0; UnderParticles.ToolKind = tk; UnderParticles.ToolAt = new Vector3D(0.3, -2.8, -1.2); UnderParticles.Events(t5, new Vector3D(0, -3.0, 0), up, 1.9, true, 0, o); }
                        Vector3D eyeU = new Vector3D(0, -2.4, 0);
                        if (UnderParticles.EventConstants(6, eyeU, up, 2.4, t5, out ec2, out eu2, out er2, out en2))
                            lines.Add(string.Format(CultureInfo.InvariantCulture, "tool{13} under {0} {1} {2} {3} {4} {5} {6} {7} {8} {9} {10} {11} {12}", ec2.X, ec2.Y, ec2.Z, ec2.W, eu2.X, eu2.Y, er2, en2.X, en2.Y, en2.Z, 1, 2.4, t5, tk));
                    }
                    UnderParticles.ClearEvents(); tt = 1400;
                    for (int i = 0; i <= 16; i++) { tt += 0.125; UnderParticles.Events(tt, new Vector3D(-1 + 0.125 * i, -2.0, -4.0), up, 1.5, true, 1.0, o); }
                    for (int ei = 1; ei <= 4; ei++)
                        if (UnderParticles.EventConstants(ei, eye, up, eyeS, tt + 1.0, out ec2, out eu2, out er2, out en2))
                            lines.Add(string.Format(CultureInfo.InvariantCulture, "above silt {0} {1} {2} {3} {4} {5} {6} {7} {8} {9} {10} {11}", ec2.X, ec2.Y, ec2.Z, ec2.W, eu2.X, eu2.Y, er2, en2.X, en2.Y, en2.Z, look, eyeS));
                }
                File.WriteAllLines(dump, lines);
            }
        }
        Console.WriteLine(_fail == 0 ? "OpticsCheck: all passed" : "OpticsCheck: " + _fail + " FAILED");
        return _fail == 0 ? 0 : 1;
    }

    static bool Near3(Vector3 a, Vector3 b) { return Math.Abs(a.X - b.X) < 2e-3f * Math.Max(1, b.X) && Math.Abs(a.Y - b.Y) < 2e-3f * Math.Max(1, b.Y) && Math.Abs(a.Z - b.Z) < 2e-3f; }
    static bool Near(float a, float b) { return Math.Abs(a - b) <= 1e-4f * Math.Max(1, Math.Abs(b)); }

    static float[] Floats(string src, string name)
    {
        var m = Regex.Match(src, name + @"\[9\]\s*=\s*\{(.*?)\};", RegexOptions.Singleline);
        if (!m.Success) return new float[0];
        return Regex.Matches(Regex.Replace(m.Groups[1].Value, "float3", ""), @"-?\d+(\.\d+)?").Cast<Match>().Select(x => float.Parse(x.Value, CultureInfo.InvariantCulture)).ToArray();
    }
}
