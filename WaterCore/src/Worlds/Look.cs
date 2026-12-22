// HOPELESS WORLDS SHARED SOURCE: compiled into BOTH Hopeless Hydro and Hopeless Water, and kept byte-identical in both trees
// (Hydro's src/worlds is the master; Water's build refuses to compile a copy that differs). Owner, 2026-10-21: Water gets every
// liquid kind Hydro has. Namespace HopelessWorlds; it logs through WLog, which each plugin points at its own log.
// WHAT A WATER TRIANGLE CARRIES TO THE GPU -- the format of Hopeless Water 0.6.2 (its SurfaceGpu.cs and
// shaders/BillboardWater.hlsli, which Hydro carries unchanged), so ONE shader draws both plugins' water.
// Game-free; each encode has its decode here and test/LookCheck holds them to the shader's arithmetic.
//
//   normal       up x (1 + the angle one drawn cell subtends from the eye): the shader rebuilds the cell
//                size per pixel as range x that angle, and from it the roughness the mesh cannot show
//   texcoord     per corner: the surface's slope there, in the frame Frame(up) -- interpolated by the GPU,
//                so the normal is smooth across the triangle
//   Color        rgb: log10 of the slope variance the mesh cannot show at cells of 0.5, 3, 18 m;
//                a: metres of water to the bed (used only where the scene's depth cannot be read)
//   AlphaCutout  -1 - (the wind's direction in Frame(up), as a fraction of a turn): the marker that sends
//                the triangle down the water branch, and the direction its fine waves run
//
// ROUGHNESS. Hopeless Hydro's surface is the simulated water itself, drawn one column (1 m) per corner; it
// carries no wind waves. So everything the wind roughens is unresolved, at every cell size: the Cox & Munk
// (1954) clean-surface mean square slope, 0.003 + 5.12e-3 W, at the mean 10 m wind over land, 3.28 m/s
// (Archer & Jacobson 2005) -- the same source and wind Hopeless Water uses for its lakes. The shader
// spends that on its six fine waves where a pixel can show them and on the sun's glitter where it cannot.
// The wind's direction is not something the game has: one direction per region, along its first axis.
using System;
using VRage.Utils;
using VRageMath;
using VRageRender;

namespace HopelessWorlds
{
    internal static class Look
    {
        internal const double LandWind = 3.28;                       // m/s, Archer & Jacobson 2005
        internal static double CoxMunk(double w) { return 0.003 + 5.12e-3 * w; }
        internal static readonly double[] SampleCells = { 0.5, 3.0, 18.0 };

        /// <summary>Hydro's roughness for the shader: nothing is resolved by the mesh, so the same Cox &amp; Munk
        /// variance at all three sample cells.</summary>
        internal static Vector3 VarSamples() { return VarSamples(LandWind); }

        /// <summary>0.9.2: the same at the weather's wind (the shader reads U10 back from the 18 m sample).</summary>
        internal static Vector3 VarSamples(double wind)
        {
            float l = (float)Math.Log10(Math.Max(0.002, CoxMunk(wind)));
            return new Vector3(l, l, l);
        }

        // ------------------------------------------------------------------ the triangle's Color, encoding 2 (2026-10-21)
        // Revale's visual22-43 (Hopeless Water 0.6.3-Revale.visual43) needs, per triangle, the camera-relative still-water plane
        // (crest foam from the drawn mesh's own height) and a debug switch mask, beside the three roughness samples and Hydro's
        // depth. Four floats, so the three samples share one: each log10 variance quantised to 8 bits over [VarLo, VarLo + 4]
        // (steps of 0.0157, a 3.7 % variance step), packed q0 + 256 q1 + 65536 q2 -- under 2^24, so one exact float.
        //   Color.r  VarCode(samples)     Color.g  StillPlane (NoCrest: none)     Color.b  DebugMask     Color.a  depth (Hydro's)
        internal const double VarLo = -4.0, VarStep = 4.0 / 255.0;
        static int VarQ(double l) { return (int)Math.Max(0, Math.Min(255, Math.Round((l - VarLo) / VarStep))); }
        internal static float VarCode(Vector3 lv) { return VarQ(lv.X) + 256f * VarQ(lv.Y) + 65536f * VarQ(lv.Z); }
        /// <summary>HW_DecodeVar in BillboardWater.hlsli, the same arithmetic.</summary>
        internal static Vector3 DecodeVar(float code)
        {
            double c = Math.Round(code), q2 = Math.Floor(c / 65536.0), r = c - 65536.0 * q2, q1 = Math.Floor(r / 256.0), q0 = r - 256.0 * q1;
            return new Vector3((float)(VarLo + VarStep * q0), (float)(VarLo + VarStep * q1), (float)(VarLo + VarStep * q2));
        }
        /// <summary>Revale's still-water plane (visual22): the still surface's offset from the eye along 'up', camera-relative; the
        /// shader takes dot(pixel, up) - this as the drawn crest's height. One scalar a triangle.</summary>
        internal static float StillPlane(Vector3D stillPoint, Vector3D eye, Vector3 up) { return (float)Vector3D.Dot(stillPoint - eye, (Vector3D)up); }
        /// <summary>No crest foam on this triangle: its height above this plane is always hugely negative.</summary>
        internal const float NoCrest = 1e6f;
        /// <summary>Revale's /water visualdebug (visual42), per run: 1 foam, 2 lights, 4 probe, 8 refraction, 16 normals (hidden).</summary>
        internal static int DebugMask;
        /// <summary>Bit 32 of the mask (0.14.0): no detail atlas on the material, so the shader must not read its texture as
        /// normal maps (a white or foam texture would tilt every pixel the same way).</summary>
        internal const int NoNormalMaps = 32;
        /// <summary>The mask a water triangle carries: the debug switches, and NoNormalMaps when the atlas is not on disk.</summary>
        internal static float MaskCode { get { return DebugMask | (DetailPath == null ? NoNormalMaps : 0); } }

        /// <summary>0.9.2 RAIN, in the same Reflective as the current: + 4096 x level (0..15). The current's code is at
        /// most 2 + 2 x 500 + 1 = 1003, so the two never meet; the shader takes the rain off first.</summary>
        internal const float RainStep = 4096f;
        internal static float WithRain(float flowCode, int level) { return flowCode + RainStep * Math.Max(0, Math.Min(15, level)); }
        /// <summary>The shader's read-back: the rain level, and what is left (the current's code).</summary>
        internal static int DecodeRain(float code, out float flowCode)
        {
            float r = (float)Math.Floor(code / RainStep);
            flowCode = code - RainStep * r;
            return (int)r;
        }

        /// <summary>HW_Frame in BillboardWater.hlsli: a tangent frame made from 'up' alone.</summary>
        internal static void Frame(Vector3 up, out Vector3 t1, out Vector3 t2)
        {
            Vector3 a = Math.Abs(up.Z) < 0.9f ? new Vector3(0, 0, 1) : new Vector3(1, 0, 0);
            t1 = Vector3.Normalize(Vector3.Cross(up, a));
            t2 = Vector3.Cross(up, t1);
        }

        /// <summary>The slope (dh/dt1, dh/dt2) of a surface with normal n, about 'up'.</summary>
        internal static Vector2 Slope(Vector3 n, Vector3 up, Vector3 t1, Vector3 t2)
        {
            float nu = Math.Max(1e-3f, Vector3.Dot(n, up));
            return new Vector2(-Vector3.Dot(n, t1) / nu, -Vector3.Dot(n, t2) / nu);
        }

        /// <summary>The normal the shader rebuilds from a slope: normalize(up - t1 gx - t2 gy).</summary>
        internal static Vector3 Normal(Vector2 g, Vector3 up, Vector3 t1, Vector3 t2) { return Vector3.Normalize(up - t1 * g.X - t2 * g.Y); }

        internal static Vector3 NormalCode(Vector3 up, double cellAngle) { return up * (float)(1 + Math.Max(1e-5, cellAngle)); }
        /// <summary>0.9.1: the cell's size in metres, as the shader reads it (|Normal0| - 1) x HW_CELL_UNIT.</summary>
        internal const double CellUnit = 1000.0;
        internal static Vector3 CellCode(Vector3 up, double cellMetres) { return NormalCode(up, cellMetres / CellUnit); }
        internal static double DecodeCellAngle(Vector3 code) { return Math.Max(1e-5, code.Length() - 1); }
        /// <summary>2026-10-21, Hopeless Water's projected grid: its cells grow with distance, so it sends its angle per cell
        /// and the shader takes the cell as that pixel's range x the angle (Water 0.6.1's own rule, smooth across the lake).
        /// Coded as |Normal0| = 1 - angle, below 1, where Hydro's metres sit above it (1 + metres / CellUnit).</summary>
        internal const double MaxCellAngle = 0.5;
        internal static Vector3 AngleCode(Vector3 up, double cellAngle) { return up * (float)(1 - Math.Min(MaxCellAngle, Math.Max(1e-5, cellAngle))); }
        /// <summary>The cell the shader uses at a pixel 'range' metres from the eye, for either code.</summary>
        internal static double DecodeCell(Vector3 code, double range)
        {
            double len = code.Length();
            return len >= 1 ? Math.Max(1e-5, len - 1) * CellUnit : range * Math.Max(1e-5, 1 - len);
        }

        /// <summary>HW_MeshVar in BillboardWater.hlsli, the same arithmetic.</summary>
        internal static double MeshVar(Vector3 lv, double cell)
        {
            double x = Math.Min(2, Math.Max(0, Math.Log(Math.Max(cell, 1e-3) / 0.5) / Math.Log(6.0)));
            double l = x < 1 ? lv.X + (lv.Y - lv.X) * x : lv.Y + (lv.Z - lv.Y) * (x - 1);
            return Math.Max(0.002, Math.Pow(10, l));
        }

        internal static float WindCode(Vector3 windWorld, Vector3 up)
        {
            Vector3 t1, t2; Frame(up, out t1, out t2);
            double a = Math.Atan2(Vector3.Dot(windWorld, t2), Vector3.Dot(windWorld, t1));
            double frac = a / (2 * Math.PI); frac -= Math.Floor(frac);
            return (float)(-1 - frac * 0.999);
        }

        internal static double DecodeWind(float code) { return (-code - 1) * 2 * Math.PI; }

        /// <summary>THE CURRENT, in the billboard's Reflective (0.5.0; the game's own use of it comes after the water
        /// branch returns, and it is read per billboard: MyBillboardData.Reflective = MyBillboard.Reflectivity, read from
        /// VRage.Render11 IL): 2 + 2 round(10 v) + the direction as a fraction of a turn in Frame(up). 0 = no current.</summary>
        // ------------------------------------------------------------------ the shared phase frame (0.9.0)
        // Revale's visual1 (Hopeless Water 0.6.3-Revale): every triangle of a body of water carries the SAME frame
        // for the waves' phase, an octahedral unit vector at 12 bits an axis -- an integer under 2^24, so exactly
        // one float. The shader no longer snaps each triangle's up to a coarse direction (the old lattice).
        // HW_UnpackUp in BillboardWater.hlsli is this arithmetic. Hydro sends it in SoftParticleDistanceScale.
        static float Sign(float x) { return x >= 0 ? 1 : -1; }
        internal static float PhaseCode(Vector3 n)
        {
            n /= Math.Abs(n.X) + Math.Abs(n.Y) + Math.Abs(n.Z);
            float x = n.X, y = n.Y;
            if (n.Z < 0) { x = (1 - Math.Abs(n.Y)) * Sign(n.X); y = (1 - Math.Abs(n.X)) * Sign(n.Y); }
            int a = (int)Math.Round((x * .5f + .5f) * 4095);
            int b = (int)Math.Round((y * .5f + .5f) * 4095);
            return a + b * 4096;
        }
        internal static Vector3 PhaseUp(float code)
        {
            int v = (int)code;
            float x = (v % 4096) / 4095f * 2 - 1, y = (v / 4096) / 4095f * 2 - 1;
            Vector3 n = new Vector3(x, y, 1 - Math.Abs(x) - Math.Abs(y));
            float t = Math.Max(-n.Z, 0);
            n.X -= Sign(n.X) * t; n.Y -= Sign(n.Y) * t;
            return Vector3.Normalize(n);
        }

        internal static float FlowCode(Vector3 flowWorld, Vector3 up)
        {
            float v = flowWorld.Length();
            if (v < 0.05f) return 0f;
            Vector3 t1, t2; Frame(up, out t1, out t2);
            double a = Math.Atan2(Vector3.Dot(flowWorld, t2), Vector3.Dot(flowWorld, t1));
            double frac = a / (2 * Math.PI); frac -= Math.Floor(frac);
            int S = (int)Math.Min(500, Math.Round(v * 10));
            return (float)(2 + 2 * S + Math.Min(frac, 0.999));
        }

        /// <summary>BillboardWater.hlsli's read-back: speed (m/s) and direction (rad in Frame(up)).</summary>
        internal static void DecodeFlow(float code, out double speed, out double angle)
        {
            speed = 0; angle = 0;
            DecodeRain(code, out code);                      // 0.9.2: the rain rides above it
            if (code < 2) return;
            double x = code - 2, S = Math.Floor(x * 0.5);
            angle = (x - 2 * S) * 2 * Math.PI; speed = S * 0.1;
        }

        // ------------------------------------------------------------------ the material

        internal static string MaterialName { get { return WLog.Prefix + "_Surface"; } }

        // ------------------------------------------------------------------ the sea foam's texture (0.9.0, Revale's visual6/7)
        // Revale's original AI-generated sea-froth mask (assets/NOTICE.txt): 512 x 512, coverage in alpha, BC3 with ten
        // mips, 349,680 bytes, embedded in the DLL and written next to the log at load. The water's material carries it as
        // its texture (the shader's TextureAtlas), so the shore and crest foam and the wake sample it.
        internal const string FoamResource = "HopelessWorlds.assets.RevaleFoam.dds";
        internal const long FoamBytes = 349680;
        internal static string FoamPath;
        internal static string FoamFault;

        /// <summary>Write the embedded foam texture to folder\Textures\HopelessHydroFoam.dds; null path (and the
        /// reason) if it could not be. Read back and compared, byte for byte, with what was embedded.</summary>
        internal static void WriteFoam(string folder)
        {
            try
            {
                byte[] want;
                using (var input = WLog.Open(FoamResource))
                {
                    if (input == null) throw new InvalidOperationException("the embedded foam texture " + FoamResource + " is missing from the DLL");
                    using (var ms = new System.IO.MemoryStream()) { input.CopyTo(ms); want = ms.ToArray(); }
                }
                if (want.Length != FoamBytes) throw new InvalidOperationException("the embedded foam texture is " + want.Length + " bytes, not " + FoamBytes);
                string path = System.IO.Path.Combine(folder, "Textures", WLog.Prefix + "Foam.dds");
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
                if (!System.IO.File.Exists(path) || new System.IO.FileInfo(path).Length != want.Length) System.IO.File.WriteAllBytes(path, want);
                var got = System.IO.File.ReadAllBytes(path);
                bool same = got.Length == want.Length; for (int i = 0; same && i < got.Length; i++) if (got[i] != want[i]) same = false;
                if (!same) { System.IO.File.WriteAllBytes(path, want); got = System.IO.File.ReadAllBytes(path); same = got.Length == want.Length; }
                if (!same) throw new System.IO.IOException("the foam texture on disk does not match the embedded one after writing it");
                FoamPath = path;
                WLog.Line("sea foam: Revale's froth texture written and read back (" + got.Length + " bytes, 512 x 512 BC3, 10 mips) -> " + path);
            }
            catch (Exception ex) { FoamFault = ex.Message; FoamPath = null; WLog.Line("sea foam: NO texture -- " + ex.Message + "; the water's material keeps the plain white texture (foam then fills its whole band)"); }
        }

        // ------------------------------------------------------------------ the detail atlas (0.14.0, Revale's visual17)
        // Two authored normal maps from Alex Tardif's water sample (waterNM1/2; MIT, Ludwig Pethrus Engström -- the notice is
        // embedded beside it and in assets/WaterDetailAtlas-LICENSE.txt), packed by Revale into one 1024 x 512 BC3 texture with
        // 16-texel gutters and 11 mips. WATER's and the BLOOM's material carry it (the shader's TextureAtlas: HW_ScrollNormals);
        // methane keeps its froth texture, the wake its sea foam.
        internal const string DetailResource = "HopelessWorlds.assets.RevaleWaterDetailAtlas.dds";
        internal const string DetailLicenseResource = "HopelessWorlds.assets.WaterDetailAtlas-LICENSE.txt";
        internal const long DetailBytes = 699216;
        internal static string DetailPath;
        internal static string DetailFault;
        internal static void WriteDetail(string folder)
        {
            try
            {
                byte[] want;
                using (var input = WLog.Open(DetailResource))
                {
                    if (input == null) throw new InvalidOperationException("the embedded detail atlas " + DetailResource + " is missing from the DLL");
                    using (var ms = new System.IO.MemoryStream()) { input.CopyTo(ms); want = ms.ToArray(); }
                }
                if (want.Length != DetailBytes) throw new InvalidOperationException("the embedded detail atlas is " + want.Length + " bytes, not " + DetailBytes);
                string path = System.IO.Path.Combine(folder, "Textures", WLog.Prefix + "WaterDetailAtlas.dds");
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
                if (!System.IO.File.Exists(path) || new System.IO.FileInfo(path).Length != want.Length) System.IO.File.WriteAllBytes(path, want);
                var got = System.IO.File.ReadAllBytes(path);
                bool same = got.Length == want.Length; for (int i = 0; same && i < got.Length; i++) if (got[i] != want[i]) same = false;
                if (!same) { System.IO.File.WriteAllBytes(path, want); got = System.IO.File.ReadAllBytes(path); same = got.Length == want.Length; }
                if (!same) throw new System.IO.IOException("the detail atlas on disk does not match the embedded one after writing it");
                DetailPath = path;
                WLog.Line("water normals: Revale's detail atlas written and read back (" + got.Length + " bytes, 1024 x 512 BC3, 11 mips; Tardif's normal maps, MIT) -> " + path);
            }
            catch (Exception ex) { DetailFault = ex.Message; DetailPath = null; WLog.Line("water normals: NO detail atlas -- " + ex.Message + "; the water's material keeps the sea foam's texture (its normal maps then read as flat noise)"); }
        }
        /// <summary>Water's and the bloom's texture: the detail atlas, else (as before 0.14.0) the sea foam, else white.</summary>
        internal static string SurfaceTexture { get { return DetailPath ?? FoamPath ?? "Textures\\Particles\\WhiteBlock.dds"; } }

        internal static string FrothMaterialName { get { return WLog.Prefix + "_Froth"; } }

        // ------------------------------------------------------------------ liquid methane (Hopeless Worlds, 2026-10-21)
        // Its own material: the same shader branch, told it is methane by the sign of the moon's code in AlphaSaturation
        // (-(code + 1); BillboardWater.hlsli HW_SetLiquid), and its own froth texture (assets/make_methane_texture.py:
        // rafts of fine nitrogen bubbles, Titan's "magic islands") where the water's has Revale's sea foam.
        internal static string MethaneMaterialName { get { return WLog.Prefix + "_Methane"; } }
        internal const string MethaneResource = "HopelessWorlds.assets.Methane.dds";
        internal static string MethanePath;
        internal static void WriteMethane(string folder)
        {
            try
            {
                byte[] want;
                using (var input = WLog.Open(MethaneResource))
                {
                    if (input == null) throw new InvalidOperationException("the embedded methane texture " + MethaneResource + " is missing from the DLL");
                    using (var ms = new System.IO.MemoryStream()) { input.CopyTo(ms); want = ms.ToArray(); }
                }
                string path = System.IO.Path.Combine(folder, "Textures", WLog.Prefix + "Methane.dds");
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
                if (!System.IO.File.Exists(path) || new System.IO.FileInfo(path).Length != want.Length) System.IO.File.WriteAllBytes(path, want);
                var got = System.IO.File.ReadAllBytes(path);
                bool same = got.Length == want.Length; for (int i = 0; same && i < got.Length; i++) if (got[i] != want[i]) same = false;
                if (!same) { System.IO.File.WriteAllBytes(path, want); got = System.IO.File.ReadAllBytes(path); same = got.Length == want.Length; }
                if (!same) throw new System.IO.IOException("the methane texture on disk does not match the embedded one");
                MethanePath = path;
                WLog.Line("methane froth: texture written and read back (" + got.Length + " bytes) -> " + path);
            }
            catch (Exception ex) { MethanePath = null; WLog.Line("methane froth: NO texture -- " + ex.Message + "; methane uses the sea foam's"); }
        }
        /// <summary>The methane's material: the water's, its texture the methane froth, the moon's code carried as -(code + 1).</summary>
        // ------------------------------------------------------------------ the bloom (Hopeless Worlds, 2026-10-21)
        // Its own material: the same shader branch, told it is the bloom by the 24th bit of AlphaSaturation (the moon's code
        // fills 23 bits, MoonLight.Pack < 2^23; a float holds every integer to 2^24 exactly): bloom = code + 2^23. Water is
        // 0 <= code < 2^23, methane -(code + 1). The sea foam's texture (Revale's) froths it.
        internal const float BloomFlag = 8388608f;      // 2^23
        /// <summary>0.14.0 (Revale's visual31): lightning rides in the same field, above every other flag: the bolt's code (as the
        /// moon's) + 2^24, keeping the liquid's own sign and bloom flag; the moon is then not sent. Past 2^24 a float steps by 2,
        /// so the bolt's lowest bit is lost (one 1023rd of a direction): HW_SetLiquid.</summary>
        internal const float FlashFlag = 16777216f;     // 2^24
        internal static string BloomMaterialName { get { return WLog.Prefix + "_Bloom"; } }
        internal static MyTransparentMaterial BloomMaterial(float moonCode)
        {
            string tex = SurfaceTexture;                    // 0.14.0: the detail atlas (its normal maps)
            return new MyTransparentMaterial(
                MyStringId.GetOrCompute(BloomMaterialName), MyTransparentMaterialTextureType.FileTexture, tex, tex,
                1f, true, false, Vector4.One, Vector4.Zero,
                new Vector4(0f, 0f, 0f, 2.0f), new Vector4(0.12f, 0.12f, 0.12f, 0.12f),
                false, false,
                useAtlas: false, alphaMistingStart: 1f, alphaMistingEnd: 4f, alphaSaturation: moonCode + BloomFlag,
                reflectivity: 0f, alphaCutout: false, targetSize: null,
                fresnel: 1f, reflectionShadow: 0f, gloss: 0f, glossTextureAdd: 0f, specularColorFactor: 0f);
        }
        /// <summary>The material name a liquid kind is drawn with.</summary>
        internal static string MaterialNameFor(byte kind) { return kind == Liquids.MethaneKind ? MethaneMaterialName : kind == Liquids.BloomKind ? BloomMaterialName : MaterialName; }

        internal static MyTransparentMaterial MethaneMaterial(float moonCode)
        {
            string tex = MethanePath ?? FoamPath ?? "Textures\\Particles\\WhiteBlock.dds";
            return new MyTransparentMaterial(
                MyStringId.GetOrCompute(MethaneMaterialName), MyTransparentMaterialTextureType.FileTexture, tex, tex,
                1f, true, false, Vector4.One, Vector4.Zero,
                new Vector4(0f, 0f, 0f, 2.0f), new Vector4(0.12f, 0.12f, 0.12f, 0.12f),
                false, false,
                useAtlas: false, alphaMistingStart: 1f, alphaMistingEnd: 4f, alphaSaturation: -(moonCode + 1f),
                reflectivity: 0f, alphaCutout: false, targetSize: null,
                fresnel: 1f, reflectionShadow: 0f, gloss: 0f, glossTextureAdd: 0f, specularColorFactor: 0f);
        }

        /// <summary>
        /// The surface's transparent material: Hopeless Water's moving-surface material, number for number
        /// (lit by the sun and sky at each vertex -> the shader's LIT_PARTICLE variant, which the water's
        /// shadow is taken from; soft-particle fade 1.5 where it meets the ground), on the game's own white
        /// texture (the water branch reads no texture; the plain debug look, before the shader is active, does).
        /// </summary>
        internal static MyTransparentMaterial Material() { return Material(1f); }

        /// <summary>0.10.0: the same material carrying the moon's code in AlphaSaturation (MoonLight.cs).</summary>
        internal static MyTransparentMaterial Material(float moonCode)
        {
            return new MyTransparentMaterial(
                MyStringId.GetOrCompute(MaterialName), MyTransparentMaterialTextureType.FileTexture,
                SurfaceTexture, SurfaceTexture,   // 0.9.0: Revale's sea foam (visual7); 0.14.0: his detail atlas (visual17)
                1f, true, false,          // soft-particle scale 1: the billboard's own value is the phase frame now (the shader's HW_SOFT_SCALE is the old 1.5)
                Vector4.One, Vector4.Zero,
                new Vector4(0f, 0f, 0f, 2.0f), new Vector4(0.12f, 0.12f, 0.12f, 0.12f),
                false, false,
                useAtlas: false, alphaMistingStart: 1f, alphaMistingEnd: 4f, alphaSaturation: moonCode,   // 0.10.0: the moon (the game's shader never reads it)
                reflectivity: 0f, alphaCutout: false, targetSize: null,
                fresnel: 1f, reflectionShadow: 0f, gloss: 0f, glossTextureAdd: 0f, specularColorFactor: 0f);
        }
    }
}
