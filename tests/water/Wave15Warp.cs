using System;
using System.IO;
using HopelessWater;
using HopelessWorlds;
using SharpDX;
using SharpDX.D3DCompiler;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using Device = SharpDX.Direct3D11.Device;

static class Wave15Warp
{
    static bool TryContextDevice(DeviceContext ctx, out Device dev, out IntPtr ptr)
    {
        dev = null;
        ptr = IntPtr.Zero;
        if (ctx == null) return false;
        try
        {
            dev = ctx.Device;
            if (dev == null) return false;
            ptr = dev.NativePointer;
            return ptr != IntPtr.Zero;
        }
        catch (NullReferenceException)
        {
            return false;
        }
    }

    /// <summary>BindRoomBillboards/BindDevice must read context.Device without Dispose; disposing SharpDX's cached wrapper nulls ctx.Device.</summary>
    static int CheckDeviceContextLifetime()
    {
        using (var device = new Device(DriverType.Warp, DeviceCreationFlags.None))
        {
            var ctx = device.ImmediateContext;
            IntPtr firstPtr = IntPtr.Zero;
            for (int frame = 0; frame < 8; frame++)
            {
                Device dev;
                IntPtr p;
                if (!TryContextDevice(ctx, out dev, out p))
                {
                    Console.WriteLine("FAIL ctx.Device unreadable after " + frame + " billboard-style reads (never disposed)");
                    return 1;
                }
                if (!TryContextDevice(ctx, out dev, out p))
                {
                    Console.WriteLine("FAIL BindDevice-style ctx.Device check failed on frame " + frame);
                    return 1;
                }
                if (firstPtr == IntPtr.Zero) firstPtr = p;
                else if (p != firstPtr)
                {
                    Console.WriteLine("FAIL ctx.Device.NativePointer changed between frames");
                    return 1;
                }
            }
        }
        using (var poison = new Device(DriverType.Warp, DeviceCreationFlags.None))
        {
            var ctx2 = poison.ImmediateContext;
            Device wrap;
            IntPtr ptr;
            if (!TryContextDevice(ctx2, out wrap, out ptr)) { Console.WriteLine("FAIL poison sanity: wrap unreadable"); return 1; }
            wrap.Dispose();
            if (TryContextDevice(ctx2, out wrap, out ptr))
            {
                Console.WriteLine("FAIL poison control: ctx.Device still readable after disposing cached Device wrapper");
                return 1;
            }
        }
        Console.WriteLine("PASS DeviceContext.Device survives repeated BindRoomBillboards/BindDevice reads; Dispose poisons ctx");
        return 0;
    }

    static int Main()
    {
        string hlsl = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Wave15Warp.hlsl");
        if (!File.Exists(hlsl)) hlsl = "Wave15Warp.hlsl";
        using (var compiled = ShaderBytecode.CompileFromFile(hlsl, "main", "cs_5_0"))
        {
            if (compiled.HasErrors) { Console.WriteLine("FAIL compile " + compiled.Message); return 1; }
            using (var device = new Device(DriverType.Warp, DeviceCreationFlags.None))
            using (var cs = new ComputeShader(device, compiled))
            using (var buf = new SharpDX.Direct3D11.Buffer(device, new BufferDescription
            {
                SizeInBytes = 64,
                BindFlags = BindFlags.UnorderedAccess,
                Usage = ResourceUsage.Default
            }))
            using (var uav = new UnorderedAccessView(device, buf, new UnorderedAccessViewDescription
            {
                Dimension = UnorderedAccessViewDimension.Buffer,
                Format = SharpDX.DXGI.Format.R32G32B32A32_Float,
                Buffer = new UnorderedAccessViewDescription.BufferResource { ElementCount = 4 }
            }))
            using (var stage = new SharpDX.Direct3D11.Buffer(device, new BufferDescription
            {
                SizeInBytes = 64,
                CpuAccessFlags = CpuAccessFlags.Read,
                Usage = ResourceUsage.Staging
            }))
            {
                var ctx = device.ImmediateContext;
                ctx.ComputeShader.Set(cs);
                ctx.ComputeShader.SetUnorderedAccessView(0, uav);
                ctx.Dispatch(4, 1, 1);
                ctx.Flush();
                ctx.CopyResource(buf, stage);
                var box = ctx.MapSubresource(stage, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                var raw = new byte[64];
                System.Runtime.InteropServices.Marshal.Copy(box.DataPointer, raw, 0, 64);
                ctx.UnmapSubresource(stage, 0);
                float r0 = BitConverter.ToSingle(raw, 0), g0 = BitConverter.ToSingle(raw, 4), b0 = BitConverter.ToSingle(raw, 8);
                float r1 = BitConverter.ToSingle(raw, 16), b1 = BitConverter.ToSingle(raw, 24);
                float skip = BitConverter.ToSingle(raw, 44);
                float night = BitConverter.ToSingle(raw, 60);
                bool ok = r0 > 0.60f && g0 > 0.60f && b0 > 0.60f && r1 < b1 && r1 < 0.05f && skip > 0.5f && night < 0.01f;
                int prod = CompileProduction();
                int sea = CompileGeneratedSeaSurface();
                int devCtx = CheckDeviceContextLifetime();
                int link = CompileBillboardPatchLinkage();
                int rain = CheckRainRings();
                int under = CheckUnderwaterEnvironmentWarp();
                int v5warp = CheckUnderwaterV5Warp();
                // v0.2.4: composed shader patch compilation check
                int composed = 0;
                try { Wave15ShaderChecks.CompileComposedPatches((ok2, msg) => { Console.WriteLine((ok2 ? "  ok   " : "  FAIL ") + msg); if (!ok2) composed = 1; }); }
                catch (Exception ex) { Console.WriteLine("FAIL composed patch compilation: " + ex.Message); composed = 1; }
                bool passed = ok && prod == 0 && sea == 0 && devCtx == 0 && link == 0 && rain == 0 && under == 0 && v5warp == 0 && composed == 0;
                Console.WriteLine((passed ? "PASS" : "FAIL") + " WARP 0.5 m " + r0.ToString("0.000") + " " + g0.ToString("0.000") + " " + b0.ToString("0.000")
                    + " ; 15 m red " + r1.ToString("0.000") + " blue " + b1.ToString("0.000") + " ; 25 m skip " + skip.ToString("0.000") + " ; night SSS " + night.ToString("0.000"));
                return passed ? 0 : 1;
            }
        }
    }

    static string FindGameBillboards()
    {
        string[] roots = {
            Path.Combine("..", "..", "..", "..", "GameContent"),
            Path.Combine("..", "..", "..", "GameContent"),
            "GameContent",
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", "GameContent")
        };
        foreach (var root in roots)
        {
            string p = Path.Combine(root, "Shaders", "Transparent", "Billboards.hlsl");
            if (File.Exists(p)) return Path.GetFullPath(p);
        }
        return null;
    }

    static bool PsInputUsesTexCoord4(ShaderBytecode code)
    {
        using (var refl = new ShaderReflection(code))
        {
            for (int i = 0; i < refl.Description.InputParameters; i++)
            {
                var p = refl.GetInputParameterDescription(i);
                if (p.SemanticName == "TEXCOORD" && p.SemanticIndex == 4) return true;
            }
        }
        return false;
    }

    static void CheckPixelBindings(string name, string source, ShaderMacro[] macros, Inc includes)
    {
        using (var compiled = ShaderBytecode.Compile(source, "__pixel_shader", "ps_5_0",
            ShaderFlags.None, EffectFlags.None, macros, includes, name))
        using (var reflection = new ShaderReflection(compiled.Bytecode))
        {
            bool shadow = false;
            for (int i = 0; i < reflection.Description.BoundResources; i++)
            {
                var binding = reflection.GetResourceBindingDescription(i);
                if (binding.BindPoint + binding.BindCount > 128)
                    throw new InvalidOperationException(name + ": register overflow at " + binding.Name);
                if (binding.Type != ShaderInputType.Sampler) continue;
                if (binding.BindPoint + binding.BindCount > 15)
                    throw new InvalidOperationException(name + ": PS s15 occupied by " + binding.Name);
                if (binding.Name == "HW_ShadowSampler" || binding.Name == "ShadowmapSampler")
                    shadow = binding.BindPoint == 14 && binding.BindPoint == Pixels.ShadowSamplerSlot;
            }
            if (!shadow) throw new InvalidOperationException(name + ": no water comparison sampler at s14");
            Console.WriteLine("PASS " + name + " reflected PS s14, s15 free, registers < 128");
        }
    }

    static int CompileBillboardPatchLinkage()
    {
        string billboards = FindGameBillboards();
        if (billboards == null || !File.Exists(billboards))
        {
            Console.WriteLine("FAIL GameContent/Shaders/Transparent/Billboards.hlsl missing");
            return 1;
        }
        string why;
        string patched = Pixels.Patch(File.ReadAllText(billboards), Pixels.Water(), false, out why);
        if (patched == null) { Console.WriteLine("FAIL Pixels.Patch billboard " + why); return 1; }
        if (patched.Contains("hw_shore : TEXCOORD4"))
        {
            Console.WriteLine("FAIL non-GPU Pixels.Patch must not inject hw_shore TEXCOORD4");
            return 1;
        }
        var gameInc = new Inc(Path.GetDirectoryName(billboards), Path.GetFullPath(Path.Combine(Path.GetDirectoryName(billboards), "..")));
        var macros = new[] { new ShaderMacro("LIT_PARTICLE", ""), new ShaderMacro("SOFT_PARTICLE", ""), new ShaderMacro("OIT", "") };
        using (var psComp = ShaderBytecode.Compile(patched, "__pixel_shader", "ps_5_0", ShaderFlags.None, EffectFlags.None, macros, gameInc, "BillboardPatchPs.hlsl"))
        {
            if (psComp.HasErrors) { Console.WriteLine("FAIL non-GPU patched ps_5_0 " + psComp.Message); return 1; }
            if (PsInputUsesTexCoord4(psComp.Bytecode))
            {
                Console.WriteLine("FAIL non-GPU patched PS input signature requires TEXCOORD4");
                return 1;
            }
        }
        string gpu = GpuShader.Make(patched, out why);
        if (gpu == null) { Console.WriteLine("FAIL GpuShader.Make " + why); return 1; }
        int hwCount = 0;
        for (int i = 0; i < gpu.Length - 20; i++)
            if (gpu.Substring(i, 20) == "hw_shore : TEXCOORD4") hwCount++;
        if (hwCount != 1)
        {
            Console.WriteLine("FAIL GPU shader hw_shore TEXCOORD4 count=" + hwCount + " (expected 1)");
            return 1;
        }
        var gpuMacros = new[] { new ShaderMacro("LIT_PARTICLE", ""), new ShaderMacro("SOFT_PARTICLE", ""), new ShaderMacro("HW_GPU_SURFACE", "") };
        using (var vsComp = ShaderBytecode.Compile(gpu, "__vertex_shader", "vs_5_0", ShaderFlags.None, EffectFlags.None, gpuMacros, gameInc, "BillboardGpuVs.hlsl"))
        {
            if (vsComp.HasErrors) { Console.WriteLine("FAIL GPU vs_5_0 " + vsComp.Message); return 1; }
        }
        using (var psGpu = ShaderBytecode.Compile(gpu, "__pixel_shader", "ps_5_0", ShaderFlags.None, EffectFlags.None, gpuMacros, gameInc, "BillboardGpuPs.hlsl"))
        {
            if (psGpu.HasErrors) { Console.WriteLine("FAIL GPU ps_5_0 " + psGpu.Message); return 1; }
        }
        string lit = Pixels.Patch(File.ReadAllText(billboards), Pixels.Water(), true, out why);
        CheckPixelBindings("BillboardShadow.hlsl", lit, macros, gameInc);
        string sea = GpuShader.Make(lit, out why);
        CheckPixelBindings("SeaShadow.hlsl", sea, gpuMacros, gameInc);
        CheckPixelBindings("HydroShadow.hlsl", GpuShader.MakeHydro(sea, out why), gpuMacros, gameInc);
        CheckPixelBindings("Waterfall.hlsl", File.ReadAllText(Find("Waterfall.hlsl")), null, gameInc);
        CheckPixelBindings("Diffuse.hlsl", Pixels.WithGridWaterMask(File.ReadAllText(Find("Diffuse.hlsl"))), null, gameInc);
        Console.WriteLine("PASS Pixels.Patch + GpuShader.Make linkage (no duplicate hw_shore; non-GPU PS lacks TEXCOORD4)");
        return 0;
    }

    static string Find(string name)
    {
        string[] roots = { "", AppDomain.CurrentDomain.BaseDirectory, Path.Combine("tools", "Tidewright", "WaterCore"), Path.Combine("..", "..", "WaterCore"), Path.Combine("water"), Path.Combine("..", ".."), Path.Combine("..", "..", "..", "shaders") };
        foreach (var root in roots)
        {
            string a = Path.Combine(root, "test", "water", name);
            if (File.Exists(a)) return a;
            string b = Path.Combine(root, name);
            if (File.Exists(b)) return b;
            string c = Path.Combine(root, "shaders", name);
            if (File.Exists(c)) return c;
            string d = Path.Combine(root, "shaders", "water", name);
            if (File.Exists(d)) return d;
            string e = Path.Combine(root, "src", "Water", name);
            if (File.Exists(e)) return e;
        }
        return name;
    }

    static float OctaSignNotZero(float x) { return x < 0f ? -1f : 1f; }
    static ushort FloatToHalf(float f)
    {
        uint x = (uint)BitConverter.ToInt32(BitConverter.GetBytes(f), 0);
        uint sign = (x >> 16) & 0x8000u;
        int exp = (int)((x >> 23) & 0xFFu) - 127 + 15;
        uint mant = x & 0x007FFFFFu;
        if (exp <= 0) return (ushort)sign;
        if (exp >= 31) return (ushort)(sign | 0x7BFFu);
        return (ushort)(sign | ((uint)exp << 10) | (mant >> 13));
    }
    static void OctaDecode(float u, float v, out float dx, out float dy, out float dz)
    {
        float x = u * 2f - 1f, z = v * 2f - 1f;
        float y = 1f - Math.Abs(x) - Math.Abs(z);
        if (y < 0f)
        {
            float fx = (1f - Math.Abs(z)) * OctaSignNotZero(x);
            z = (1f - Math.Abs(x)) * OctaSignNotZero(z);
            x = fx;
        }
        float inv = 1f / (float)Math.Sqrt(Math.Max(x * x + y * y + z * z, 1e-6f));
        dx = x * inv; dy = y * inv; dz = z * inv;
    }

    static bool CheckCbReflection(ShaderBytecode code, string fftName, string fftTName, string label)
    {
        using (var refl = new ShaderReflection(code))
        {
            for (int i = 0; i < refl.Description.ConstantBuffers; i++)
            {
                var cb = refl.GetConstantBuffer(i);
                if (cb.Description.Name != "HW_Gpu") continue;
                int size = cb.Description.Size;
                int offFft = -1, offFftT = -1, offW4 = -1, offAnchor = -1;
                for (int v = 0; v < cb.Description.VariableCount; v++)
                {
                    var vd = cb.GetVariable(v).Description;
                    if (vd.Name == fftName) offFft = vd.StartOffset;
                    else if (vd.Name == fftTName) offFftT = vd.StartOffset;
                    else if (vd.Name == "HW_W4CSNear") offW4 = vd.StartOffset;
                    else if (vd.Name == "HW_W4PhaseAnchor") offAnchor = vd.StartOffset;
                }
                bool ok = size == 135 * 16 && offFft == 99 * 16 && offFftT == 102 * 16 && offW4 == 124 * 16 && offAnchor == 134 * 16;
                if (!ok)
                    Console.WriteLine("FAIL " + label + " b12 reflection size=" + size + " fft=" + offFft + " fftT=" + offFftT + " w4=" + offW4 + " anchor=" + offAnchor);
                return ok;
            }
        }
        Console.WriteLine("FAIL " + label + " missing HW_Gpu cbuffer in reflection");
        return false;
    }

    static int CompileGeneratedSeaSurface()
    {
        string gpuCsPath = Find("GpuShader.cs");
        if (!File.Exists(gpuCsPath)) { Console.WriteLine("FAIL GpuShader.cs missing"); return 1; }
        string gpuCs = File.ReadAllText(gpuCsPath);
        int cbStart = gpuCs.IndexOf("cbuffer HW_Gpu : register(b12)", StringComparison.Ordinal);
        int cbEnd = cbStart >= 0 ? gpuCs.IndexOf("};", cbStart, StringComparison.Ordinal) : -1;
        int basisStart = gpuCs.IndexOf("void HW_ShaftBasis(", StringComparison.Ordinal);
        int jacStart = gpuCs.IndexOf("bool HW_ShaftJacobian(", StringComparison.Ordinal);
        int jacEnd = jacStart >= 0 ? gpuCs.IndexOf("}", jacStart, StringComparison.Ordinal) : -1;
        if (cbStart < 0 || cbEnd < 0 || basisStart < 0 || jacStart < basisStart || jacEnd < 0)
        { Console.WriteLine("FAIL GpuShader.cs missing HW_Gpu or shaft helpers"); return 1; }
        string cbDecl = gpuCs.Substring(cbStart, cbEnd - cbStart + 2);
        string shaftHelpers = gpuCs.Substring(basisStart, jacEnd - basisStart + 1);
        string src = "#define SOFT_PARTICLE\n#define HW_GPU_SURFACE\n"
            + "struct VsOut { float4 position : SV_Position; float2 texcoord : TEXCOORD0; uint index : TEXCOORD1; float3 wposition : TEXCOORD2; float3 light : TEXCOORD3; float4 hw_shore : TEXCOORD4; };\n"
            + "struct BillboardData { float4 Color; int custom_projection_id; float reflective; float AlphaSaturation; float AlphaCutout; float3 normal; float SoftParticleDistanceScale; };\n"
            + "StructuredBuffer<BillboardData> BillboardBuffer : register(t30);\n"
            + "Texture2D<float4> TextureAtlas : register(t0);\n"
            + "Texture2D<float> Depth : register(t1);\n"
            + "SamplerState LinearSampler : register(s0);\n"
            + "TextureCube SkyboxIBLCloseTex;\n"
            + "struct HwLight { float3 directionalLightVec; float3 directionalLightColor; float directionalLightDiffuseFactor; float directionalLightSpecularFactor; float ambientDiffuseFactor; float ambientSpecularFactor; float SkipIBLevels; };\n"
            + "struct HwFog { float3 color; float sky; float density; float mult; float atmo; };\n"
            + "struct HwEnv { float4x4 projection_matrix; float4x4 view_matrix; float4x4 view_projection_matrix; float3 world_offset; };\n"
            + "struct HwScreen { float2 resolution; };\n"
            + "struct HwFrame { float frameTime; HwLight Light; HwFog Fog; HwEnv Environment; HwScreen Screen; };\n"
            + "static HwFrame frame_;\n"
            + "float linearize_depth(float depth, float4x4 proj) { return -max(depth, 1e-4); }\n"
            + "float3 AmbientDiffuse(float3 N, float farFactor) { return 0.1; }\n"
            + "float3 AmbientDiffuse(float3 albedo, float3 normal, float farFactor) { return albedo * 0.1; }\n"
            + "float3 SampleIBL(float3 dir, float level, float farFactor) { return 0.02; }\n"
            + "float CalcSoftParticle(float scale, float sceneZ, float particleZ) { return 1; }\n"
            + "float3 view_to_world(float3 v) { return v; }\n"
            + "#include \"BillboardWater.hlsli\"\n"
            + cbDecl + "\n"
            + "Texture2D<float4> HW_FftTex : register(t46);\n"
            + "float HW_FftAt(float2 rel, float3 w, out float2 D, out float2 S, out float3 J) { D = 0; S = 0; J = float3(1, 0, 1); return 0; }\n"
            + shaftHelpers + "\n"
            + "float4 main(float4 pos : SV_Position) : SV_Target {\n"
            + "    HW_CSNear = HW_W4CSNear; HW_CSFar = HW_W4CSFar; HW_CSSun = HW_W4CSSun; HW_CSE1 = HW_W4CSE1; HW_CSE2 = HW_W4CSE2; HW_CSPlanet = HW_W4CSPlanet;\n"
            + "    HW_HiZ = HW_W4HiZ; HW_W4S = HW_W4Flags; HW_Moon4 = HW_W4Moon; HW_Night4 = HW_W4Night; HW_PhaseAnchorIn = HW_W4PhaseAnchor;\n"
            + "    float focus = HW_CrestFocus(float3(1, 0, 1), float3(1, 0, 1), float3(0, 1, 0), 1.0, 0.26);\n"
            + "    return float4(HW_SampleCloudShadowDual(float3(0,0,0)), HW_Fft[0].z, HW_FftT.x, focus) + HW_PhaseAnchorIn * 0.0;\n"
            + "}\n";
        CompilationResult compiled;
        try { compiled = ShaderBytecode.Compile(src, "main", "ps_5_0", ShaderFlags.None, EffectFlags.None, null, new Inc(), "Wave15SeaGen.hlsl"); }
        catch (Exception ex) { Console.WriteLine("FAIL HW_GPU_SURFACE compile " + ex.Message); return 1; }
        using (compiled)
        {
            if (compiled.HasErrors) { Console.WriteLine("FAIL HW_GPU_SURFACE compile " + compiled.Message); return 1; }
            if (!CheckCbReflection(compiled.Bytecode, "HW_Fft", "HW_FftT", "HW_GPU_SURFACE")) return 1;
            // Also compile HW_FineGroundAt + HW_FineShoreD isotropic shoreline wave-calming under vs_5_0
            string tileGroundFn = ExtractFn(gpuCs, "float HW_TileGroundAt(");
            string fineTexFn = ExtractFn(gpuCs, "float HW_FineTexel(");
            string fineGroundFn = ExtractFn(gpuCs, "bool HW_FineGroundAt(");
            string fineShoreFn = ExtractFn(gpuCs, "float HW_FineShoreD(");
            if (tileGroundFn == null || fineTexFn == null || fineGroundFn == null || fineShoreFn == null || gpuCs.Contains("nearDry3"))
            { Console.WriteLine("FAIL GpuShader.cs missing continuous HW_FineShoreD or still contains legacy nearDry3 stairs"); return 1; }
            string vsSrc = cbDecl + "\n"
                + "Texture2D<float2> HW_TileGround : register(t42);\n"
                + "Texture2D<uint> HW_FineIdx : register(t111);\n"
                + "Texture2D<float> HW_FineAtlas : register(t112);\n"
                + "static const uint HW_FINE_ROW = 64u;\n"
                + tileGroundFn + "\n"
                + fineTexFn + "\n"
                + fineGroundFn + "\n"
                + fineShoreFn + "\n"
                + "float4 main(float2 q : TEXCOORD0) : SV_Position {\n"
                + "    float g; float2 gr;\n"
                + "    float shoreD = HW_FineGroundAt(q, -2.0, g, gr) ? HW_FineShoreD(q, -2.0, max(0.0, -g)) : 2.0;\n"
                + "    return float4(q, shoreD, 1.0);\n"
                + "}\n";
            using (var vsComp = ShaderBytecode.Compile(vsSrc, "main", "vs_5_0", ShaderFlags.None, EffectFlags.None, null, new Inc(), "Wave15SeaVsGen.hlsl"))
            {
                if (vsComp.HasErrors) { Console.WriteLine("FAIL HW_FineShoreD vs_5_0 compile " + vsComp.Message); return 1; }
            }
            string vsShore = "struct VsOut { float4 position : SV_Position; float4 hw_shore : TEXCOORD4; };\n"
                + "VsOut main(uint id : SV_VertexID) { VsOut o = (VsOut)0; o.hw_shore = float4(0.2,1,0.5,0); o.position = float4(0,0,0,1); return o; }\n";
            using (var vsShoreComp = ShaderBytecode.Compile(vsShore, "main", "vs_5_0"))
            {
                if (vsShoreComp.HasErrors) { Console.WriteLine("FAIL hw_shore vs_5_0 compile " + vsShoreComp.Message); return 1; }
            }
            Console.WriteLine("PASS HW_GPU_SURFACE compile + vs_5_0 HW_FineShoreD/hw_shore + b12 reflection (135x16=2160 B, HW_Fft@99, HW_FftT@102, HW_W4CSNear@124, HW_W4PhaseAnchor@134)");
            return 0;
        }
    }

    sealed class Inc : Include
    {
        readonly string[] _roots;
        public Inc(params string[] roots) { _roots = roots ?? new string[0]; }
        public IDisposable Shadow { get; set; }
        public void Dispose() { }
        public void Close(Stream stream) { if (stream != null) stream.Dispose(); }
        public Stream Open(IncludeType type, string fileName, Stream parentStream)
        {
            string rel = fileName.Replace('/', Path.DirectorySeparatorChar);
            var fs = parentStream as FileStream;
            if (fs != null)
            {
                string parentDir = Path.GetDirectoryName(fs.Name);
                if (!string.IsNullOrEmpty(parentDir))
                {
                    string sibling = Path.Combine(parentDir, rel);
                    if (File.Exists(sibling)) return File.OpenRead(sibling);
                }
            }
            foreach (string r in _roots)
            {
                if (string.IsNullOrEmpty(r)) continue;
                string cand = Path.Combine(r, rel);
                if (File.Exists(cand)) return File.OpenRead(cand);
            }
            string path = Find(Path.GetFileName(fileName));
            if (!File.Exists(path)) throw new FileNotFoundException(fileName);
            return File.OpenRead(path);
        }
    }

    static void Write4(byte[] dst, int i, float x, float y, float z, float w)
    {
        int o = i * 16;
        System.Buffer.BlockCopy(BitConverter.GetBytes(x), 0, dst, o, 4);
        System.Buffer.BlockCopy(BitConverter.GetBytes(y), 0, dst, o + 4, 4);
        System.Buffer.BlockCopy(BitConverter.GetBytes(z), 0, dst, o + 8, 4);
        System.Buffer.BlockCopy(BitConverter.GetBytes(w), 0, dst, o + 12, 4);
    }

    static void WriteBd(byte[] dst, int i, float r, float g, float b, float a, float reflective, float cutout)
    {
        int o = i * 48;
        System.Buffer.BlockCopy(BitConverter.GetBytes(r), 0, dst, o, 4);
        System.Buffer.BlockCopy(BitConverter.GetBytes(g), 0, dst, o + 4, 4);
        System.Buffer.BlockCopy(BitConverter.GetBytes(b), 0, dst, o + 8, 4);
        System.Buffer.BlockCopy(BitConverter.GetBytes(a), 0, dst, o + 12, 4);
        System.Buffer.BlockCopy(BitConverter.GetBytes(0), 0, dst, o + 16, 4);
        System.Buffer.BlockCopy(BitConverter.GetBytes(reflective), 0, dst, o + 20, 4);
        System.Buffer.BlockCopy(BitConverter.GetBytes(0f), 0, dst, o + 24, 4);
        System.Buffer.BlockCopy(BitConverter.GetBytes(cutout), 0, dst, o + 28, 4);
        System.Buffer.BlockCopy(BitConverter.GetBytes(0f), 0, dst, o + 32, 4);
        System.Buffer.BlockCopy(BitConverter.GetBytes(1f), 0, dst, o + 36, 4);
        System.Buffer.BlockCopy(BitConverter.GetBytes(0f), 0, dst, o + 40, 4);
        System.Buffer.BlockCopy(BitConverter.GetBytes(1f), 0, dst, o + 44, 4);
    }

    static string ExtractFn(string src, string sig)
    {
        int i = src.IndexOf(sig, StringComparison.Ordinal);
        if (i < 0) return null;
        int brace = src.IndexOf('{', i);
        if (brace < 0) return null;
        int depth = 0;
        for (int k = brace; k < src.Length; k++)
        {
            if (src[k] == '{') depth++;
            else if (src[k] == '}')
            {
                depth--;
                if (depth == 0) return src.Substring(i, k - i + 1);
            }
        }
        return null;
    }

    static int CheckRainRings()
    {
        string billboard = Find("BillboardWater.hlsli");
        if (!File.Exists(billboard)) { Console.WriteLine("FAIL BillboardWater.hlsli missing for rain"); return 1; }
        string srcFile = File.ReadAllText(billboard);
        string hash = ExtractFn(srcFile, "float HW_Hash(int2 cell)");
        string layer = ExtractFn(srcFile, "float2 HW_RainLayer(");
        string rings = ExtractFn(srcFile, "float2 HW_RainRings(");
        if (hash == null || layer == null || rings == null) { Console.WriteLine("FAIL rain functions missing in BillboardWater.hlsli"); return 1; }
        string src = hash + "\n" + layer + "\n" + rings + "\n"
            + "RWStructuredBuffer<float4> Out : register(u0);\n"
            + "[numthreads(1,1,1)]\n"
            + "void main() {\n"
            + "    float2 acc0 = 0, acc1 = 0, acc2 = 0, accFar = 0;\n"
            + "    [loop] for (int i = 0; i < 64; i++) {\n"
            + "        float2 p = float2(0.07 * i, 0.11 * (i * 3 % 19));\n"
            + "        acc0 += abs(HW_RainRings(p, 2.1, 0.0, 0.008));\n"
            + "        acc1 += abs(HW_RainRings(p, 2.1, 1.0, 0.008));\n"
            + "        acc2 += abs(HW_RainRings(p, 2.1 + 1.15, 1.0, 0.008));\n"
            + "        accFar += abs(HW_RainRings(p, 2.1, 1.0, 0.05));\n"
            + "    }\n"
            + "    Out[0] = float4(acc0, acc1);\n"
            + "    Out[1] = float4(acc2, accFar);\n"
            + "}\n";
        CompilationResult compiled;
        try { compiled = ShaderBytecode.Compile(src, "main", "cs_5_0"); }
        catch (Exception ex) { Console.WriteLine("FAIL HW_RainRings compile " + ex.Message); return 1; }
        using (compiled)
        {
            if (compiled.HasErrors) { Console.WriteLine("FAIL HW_RainRings compile " + compiled.Message); return 1; }
            using (var device = new Device(DriverType.Warp, DeviceCreationFlags.None))
            using (var cs = new ComputeShader(device, compiled))
            using (var buf = new SharpDX.Direct3D11.Buffer(device, new BufferDescription
            {
                SizeInBytes = 32,
                BindFlags = BindFlags.UnorderedAccess,
                Usage = ResourceUsage.Default,
                StructureByteStride = 16,
                OptionFlags = ResourceOptionFlags.BufferStructured
            }))
            using (var uav = new UnorderedAccessView(device, buf, new UnorderedAccessViewDescription
            {
                Dimension = UnorderedAccessViewDimension.Buffer,
                Format = SharpDX.DXGI.Format.Unknown,
                Buffer = new UnorderedAccessViewDescription.BufferResource { ElementCount = 2 }
            }))
            using (var stage = new SharpDX.Direct3D11.Buffer(device, new BufferDescription
            {
                SizeInBytes = 32,
                CpuAccessFlags = CpuAccessFlags.Read,
                Usage = ResourceUsage.Staging
            }))
            {
                var ctx = device.ImmediateContext;
                ctx.ComputeShader.Set(cs);
                ctx.ComputeShader.SetUnorderedAccessView(0, uav);
                ctx.Dispatch(1, 1, 1);
                ctx.Flush();
                ctx.CopyResource(buf, stage);
                var box = ctx.MapSubresource(stage, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                var raw = new byte[32];
                System.Runtime.InteropServices.Marshal.Copy(box.DataPointer, raw, 0, 32);
                ctx.UnmapSubresource(stage, 0);
                float z0 = BitConverter.ToSingle(raw, 0), z1 = BitConverter.ToSingle(raw, 4);
                float a0 = BitConverter.ToSingle(raw, 8), a1 = BitConverter.ToSingle(raw, 12);
                float b0 = BitConverter.ToSingle(raw, 16), b1 = BitConverter.ToSingle(raw, 20);
                float f0 = BitConverter.ToSingle(raw, 24), f1 = BitConverter.ToSingle(raw, 28);
                float lenA = (float)Math.Sqrt(a0 * a0 + a1 * a1), lenB = (float)Math.Sqrt(b0 * b0 + b1 * b1);
                bool finite = !(float.IsNaN(z0) || float.IsNaN(z1) || float.IsNaN(a0) || float.IsNaN(a1) || float.IsNaN(b0) || float.IsNaN(b1) || float.IsNaN(f0) || float.IsNaN(f1) || float.IsInfinity(z0) || float.IsInfinity(a0) || float.IsInfinity(b0) || float.IsInfinity(f0));
                bool zeroRain = Math.Abs(z0) < 1e-8f && Math.Abs(z1) < 1e-8f;
                bool farZero = Math.Abs(f0) < 1e-8f && Math.Abs(f1) < 1e-8f;
                bool live = lenA > 1e-5f;
                bool cycle = Math.Abs(a0 - b0) + Math.Abs(a1 - b1) > 1e-6f || Math.Abs(lenA - lenB) > 1e-6f;
                if (!finite || !zeroRain || !farZero || !live || !cycle)
                {
                    Console.WriteLine("FAIL HW_RainRings WARP z=" + z0.ToString("0.0000") + "," + z1.ToString("0.0000")
                        + " a=" + a0.ToString("0.0000") + "," + a1.ToString("0.0000")
                        + " b=" + b0.ToString("0.0000") + "," + b1.ToString("0.0000")
                        + " far=" + f0.ToString("0.0000") + "," + f1.ToString("0.0000"));
                    return 1;
                }
                Console.WriteLine("PASS HW_RainRings compile + WARP zero-when-dry, finite live slope, Nyquist far-cut, non-repeating cycles");
                return 0;
            }
        }
    }

    static int CompileProduction()
    {
        string hlsl = Find("Wave15Prod.hlsl");
        if (!File.Exists(hlsl)) { Console.WriteLine("FAIL production wrapper missing"); return 1; }
        string billboard = Find("BillboardWater.hlsli");
        string src = File.Exists(billboard) ? File.ReadAllText(billboard) : "";
        if (!src.Contains("HW_ApplyOptics") || !src.Contains("zM < 24.0") || !src.Contains("HW_DrySurface") || !src.Contains("HW_WakeRibbon"))
        { Console.WriteLine("FAIL production BillboardWater.hlsli"); return 1; }
        if (!src.Contains("cycRaw") || !src.Contains("HW_RAIN_VAR = 0.0065") || !src.Contains("float2 HW_RainLayer("))
        { Console.WriteLine("FAIL production rain rings missing cycle-indexed HW_RainLayer"); return 1; }
        if (src.Contains("if (toFar >= 1) return far") || !src.Contains("cover *= HW_FoamBreakup") || !src.Contains("smoothstep(0.06, 0.18, cover)"))
        { Console.WriteLine("FAIL production foam squares still leak"); return 1; }
        if (!src.Contains("HW_SIG_COAST = float3(0.45, 0.12, 0.08)") || !src.Contains("HW_SpectralSigma") || !src.Contains("HW_WindowTransmit") || !src.Contains("dot(-V, Nr)"))
        { Console.WriteLine("FAIL production caustic/coast sigma"); return 1; }
        if (!src.Contains("smoothstep(0.14, 0.32, footprint)") || !src.Contains("smoothstep(0.6, 3.5, footprint)"))
        { Console.WriteLine("FAIL production foam LOD crossfade"); return 1; }
        if (!src.Contains("SampleIBL(Ts, 3.5") || src.Contains("SampleIBL(Ts, 1.0") || !src.Contains("HW_SnellWindowSky"))
        { Console.WriteLine("FAIL production Snell sky still samples sharp nebula"); return 1; }
        if (src.Contains("smoothstep(0.32, 0.02, sunElev)") || !src.Contains("1.0 - smoothstep(0.02, 0.32, sunElev)"))
        { Console.WriteLine("FAIL production sunsetW still uses reversed smoothstep"); return 1; }
        if (!src.Contains("float2 uv = float2(dot(Tr, t1), dot(Tr, t2)) / (trUp + 0.30)") || src.Contains("tng / tn"))
        { Console.WriteLine("FAIL production cloud UV still pinwheels on the unit circle"); return 1; }
        if (!src.Contains("HW_P_BRIGHT = 0.50") || !src.Contains("HW_MoteZenith") || !src.Contains("min(HW_FogGradient(s), 2.0)"))
        { Console.WriteLine("FAIL production mote zenith still blows out"); return 1; }
        if (src.Contains("sin(uv.x * 38.0") || src.Contains("curtains = bands"))
        { Console.WriteLine("FAIL production still has plastic-bottle sin() curtains"); return 1; }
        if (!src.Contains("bool HW_EyeUnder(float3 V, float3 up)") || !src.Contains("HW_EyeDepthIn > 0.002") || src.Contains("HW_EyeDepthIn > 0.03") || !src.Contains("HW_EyeDepthIn > -1e5"))
        { Console.WriteLine("FAIL production missing uniform HW_EyeUnder at the shared 0.002 m epsilon"); return 1; }
        if (!src.Contains("eyeDepth <= 0.002") || !src.Contains("!HW_UnderIsWater(frame_.Fog.density)") || !src.Contains("smoothstep(0.0, 0.15, max(eyeDepth, 0.0))"))
        { Console.WriteLine("FAIL production wash veil missing air/untagged guard or 0..0.15 m ramp"); return 1; }
        if (!src.Contains("static float HW_FineBedIn = -1;") || !src.Contains("smoothstep(0.0, 0.20, zF)") || !src.Contains("smoothstep(18.0, 65.0, length(vertex.wposition))"))
        { Console.WriteLine("FAIL production missing the 18..65 m bed-thickness blend or soft-edge feather"); return 1; }
        if (src.Contains("HW_UnderShafts") || src.Contains("HW_ShaftFocus") || src.Contains("HW_SpeckCaustic")
            || !src.Contains("HW_UnderGodrays") || !src.Contains("HW_SampleOctaEnv") || !src.Contains("HW_SampleCloudShadowDual")
            || !src.Contains("HW_WaterHiZSSR") || !src.Contains("register(t102)"))
        { Console.WriteLine("FAIL production still has fake shafts or missing Wave 4D t100/t101/t102"); return 1; }
        if (!src.Contains("HW_TexelValidatedRefract") || !src.Contains("HW_CellularShore")
            || !src.Contains("HW_SwashWetDial") || !src.Contains("hw_shore"))
        { Console.WriteLine("FAIL production missing shallow refraction / cellular swash"); return 1; }
        string pixel = Find("Pixel.hlsl");
        string px = File.Exists(pixel) ? File.ReadAllText(pixel) : "";
        if (!px.Contains("smoothstep(0.62, 0.70, nv)"))
        { Console.WriteLine("FAIL Pixel.hlsl Snell window"); return 1; }
        CompilationResult compiled;
        string gpuSource = File.ReadAllText(Find("GpuShader.cs"));
        string fineFixture = "cbuffer FineBedFixture : register(b13) { float4 HW_E1, HW_E2, HW_Up, HW_MouthN; };\n"
            + "Texture2D<float2> HW_TileGround : register(t42);\nTexture2D<uint> HW_FineIdx : register(t111);\nTexture2D<float> HW_FineAtlas : register(t112);\n"
            + "static const uint HW_FINE_ROW = 64u;\n"
            + ExtractFn(gpuSource, "float HW_TileGroundAt(") + "\n"
            + ExtractFn(gpuSource, "float HW_FineTexel(") + "\n"
            + ExtractFn(gpuSource, "bool HW_FineGroundAt(") + "\n"
            + ExtractFn(gpuSource, "bool HW_HasFineBlock(") + "\n"
            + ExtractFn(gpuSource, "float HW_TileBed(") + "\n";
        if (!src.Contains("float zShore = zM;") || !src.Contains("HW_CellularShore(zShore,"))
        { Console.WriteLine("FAIL production shore foam must read smooth scene-depth zShore before HW_FineBedIn"); return 1; }
        string prodSource = File.ReadAllText(hlsl).Replace("#include \"TidewrightFineBedFixture.hlsli\"", fineFixture)
            + "\nfloat4 surface_0213(float4 pos : SV_Position) : SV_Target {\n"
            + "    HW_LoadWave4();\n"
            + "    if (pos.x < 1.0) return float4(HW_RoughFresnel(0.05, HW_BFftT.y), HW_SurfaceRoughness(HW_BFftT.y), 0, 1);\n"
            + "    if (pos.x < 2.0) { float l; return float4(HW_CellularShore(1.9, float2(3.1, 8.2), 2.5, 0.06, 0, 0, 0.04, true, l), HW_CellularShore(2.5, float2(6.4, 2.7), 5.2, 0.06, 0, 0, 0.04, true, l), 0, 1); }\n"
            + "    float2 fp = float2(pos.x * 1.9, pos.x * 1.1);\n"
            + "    float fl0 = HW_FaceLace(float2(0.45, 0.12), fp, 0.0, 6.0, 0.08);\n"
            + "    float fl1 = HW_FaceLace(float2(0.45, 0.12), fp, 3.2, 6.0, 0.08);\n"
            + "    return float4(abs(fl1 - fl0), fl0, fl1, 1);\n"
            + "}\n";
        Console.WriteLine("FXC: compiling production pixel fixtures");
        try { compiled = ShaderBytecode.Compile(prodSource, "main", "ps_5_0", ShaderFlags.None, EffectFlags.None, null, new Inc(), hlsl); }
        catch (Exception ex) { Console.WriteLine("FAIL production compile " + ex.Message); return 1; }
        using (compiled)
        using (var surfaceCompiled = ShaderBytecode.Compile(prodSource, "surface_0212", "ps_5_0",
            ShaderFlags.OptimizationLevel3 | ShaderFlags.WarningsAreErrors, EffectFlags.None, null, new Inc(), hlsl))
        using (var calmCompiled = ShaderBytecode.Compile(prodSource, "surface_0213", "ps_5_0",
            ShaderFlags.OptimizationLevel3 | ShaderFlags.WarningsAreErrors, EffectFlags.None, null, new Inc(), hlsl))
        using (var fineCompiled = ShaderBytecode.Compile(prodSource, "fine_bed", "ps_5_0",
            ShaderFlags.OptimizationLevel3 | ShaderFlags.WarningsAreErrors, EffectFlags.None, null, new Inc(), hlsl))
        using (var refractCompiled = ShaderBytecode.Compile(prodSource, "underside_refraction", "ps_5_0",
            ShaderFlags.OptimizationLevel3 | ShaderFlags.WarningsAreErrors, EffectFlags.None, null, new Inc(), hlsl))
        {
            if (compiled.HasErrors) { Console.WriteLine("FAIL production compile " + compiled.Message); return 1; }
            if (!CheckCbReflection(compiled.Bytecode, "HW_BFft", "HW_BFftT", "Billboard")) return 1;
            const int W = 87;
            using (var device = new Device(DriverType.Warp, DeviceCreationFlags.None))
            using (var ps = new PixelShader(device, compiled))
            using (var surfacePs = new PixelShader(device, surfaceCompiled))
            using (var calmPs = new PixelShader(device, calmCompiled))
            using (var finePs = new PixelShader(device, fineCompiled))
            using (var refractPs = new PixelShader(device, refractCompiled))
            using (var foamTex = GpuWater.CreateFoamTexture(device))
            using (var foamSrv = new ShaderResourceView(device, foamTex))
            using (var foamSampler = new SamplerState(device, new SamplerStateDescription
            {
                Filter = Filter.Anisotropic, AddressU = TextureAddressMode.Wrap, AddressV = TextureAddressMode.Wrap,
                AddressW = TextureAddressMode.Clamp, MaximumAnisotropy = 8, MaximumLod = float.MaxValue
            }))
            using (var farHiZ = ImmutableTexture(device, 1, 1, SharpDX.DXGI.Format.R32G32_Float, new[] { 60f, 60f }, 8))
            using (var farHiZSrv = new ShaderResourceView(device, farHiZ))
            using (var fineCbData = new DataStream(64, true, true))
            using (var tex = new Texture2D(device, new Texture2DDescription { Width = W, Height = 1, MipLevels = 1, ArraySize = 1, Format = SharpDX.DXGI.Format.R32G32B32A32_Float, SampleDescription = new SharpDX.DXGI.SampleDescription(1, 0), BindFlags = BindFlags.RenderTarget, Usage = ResourceUsage.Default }))
            using (var rtv = new RenderTargetView(device, tex))
            using (var stage = new Texture2D(device, new Texture2DDescription { Width = W, Height = 1, MipLevels = 1, ArraySize = 1, Format = SharpDX.DXGI.Format.R32G32B32A32_Float, SampleDescription = new SharpDX.DXGI.SampleDescription(1, 0), CpuAccessFlags = CpuAccessFlags.Read, Usage = ResourceUsage.Staging }))
            using (var coarse = ImmutableTexture(device, 2, 2, SharpDX.DXGI.Format.R32G32_Float,
                new float[] { -8, 0, -16, 0, -8, 0, -16, 0 }, 16))
            using (var fineIdx = ImmutableTexture(device, 2, 2, SharpDX.DXGI.Format.R32_UInt, new uint[] { 1, 0, 0, 0 }, 8))
            using (var fineAtlas = ImmutableTexture(device, 16, 16, SharpDX.DXGI.Format.R32_Float,
                Array.ConvertAll(new byte[256], _ => -2f), 64))
            using (var coarseSrv = new ShaderResourceView(device, coarse))
            using (var fineIdxSrv = new ShaderResourceView(device, fineIdx))
            using (var fineAtlasSrv = new ShaderResourceView(device, fineAtlas))
            {
                foreach (float value in new float[] { 0, 0, 0, 32, 0, 0, 0, 2, 0, 0, 0, 60000, 0, 0, 0, 16 })
                    fineCbData.Write(value);
                fineCbData.Position = 0;
                using (var fineCb = new SharpDX.Direct3D11.Buffer(device, fineCbData, new BufferDescription
                {
                    SizeInBytes = 64, BindFlags = BindFlags.ConstantBuffer, Usage = ResourceUsage.Immutable
                }))
                {
                var magenta = new byte[] { 255, 0, 255, 255 };
                var pin = System.Runtime.InteropServices.GCHandle.Alloc(magenta, System.Runtime.InteropServices.GCHandleType.Pinned);
                var scene4 = new byte[4 * 4 * 4];
                var depth4 = new float[4 * 4];
                for (int y = 0; y < 4; y++)
                    for (int x = 0; x < 4; x++)
                    {
                        int i = y * 4 + x;
                        bool w4g6Row = y == 3;
                        bool bedPx = w4g6Row && (x == 0 || x == 2);
                        bool fgPx = (w4g6Row && x == 1) || (y == 2);
                        bool skyPx = w4g6Row && x == 3;
                        scene4[i * 4 + 0] = bedPx ? (byte)0 : (byte)255;
                        scene4[i * 4 + 1] = 0;
                        scene4[i * 4 + 2] = 255;
                        scene4[i * 4 + 3] = 255;
                        depth4[i] = skyPx ? 0f : (fgPx ? 0.05f : 0.80f);
                    }
                var pin4 = System.Runtime.InteropServices.GCHandle.Alloc(scene4, System.Runtime.InteropServices.GCHandleType.Pinned);
                var pinD = System.Runtime.InteropServices.GCHandle.Alloc(depth4, System.Runtime.InteropServices.GCHandleType.Pinned);
                Texture2D bed = null; ShaderResourceView bedSrv = null; Texture2D depthTex = null; ShaderResourceView depthSrv = null; SamplerState samp = null; SharpDX.Direct3D11.Buffer dryCpu = null; ShaderResourceView drySrv = null;
                SharpDX.Direct3D11.Buffer bdBuf = null; ShaderResourceView bdSrv = null;
                SharpDX.Direct3D11.Buffer cbBuf = null;
                Texture2D octaTex = null; ShaderResourceView octaSrv = null;
                Texture2D hizTex = null; ShaderResourceView hizSrv = null;
                Texture2D cloudTex = null; ShaderResourceView cloudSrv = null;
                Texture2D fftTex = null; ShaderResourceView fftSrv = null;
                try
                {
                bed = new Texture2D(device, new Texture2DDescription { Width = 4, Height = 4, MipLevels = 1, ArraySize = 1, Format = SharpDX.DXGI.Format.R8G8B8A8_UNorm, SampleDescription = new SharpDX.DXGI.SampleDescription(1, 0), BindFlags = BindFlags.ShaderResource, Usage = ResourceUsage.Immutable }, new DataRectangle(pin4.AddrOfPinnedObject(), 16));
                bedSrv = new ShaderResourceView(device, bed);
                depthTex = new Texture2D(device, new Texture2DDescription { Width = 4, Height = 4, MipLevels = 1, ArraySize = 1, Format = SharpDX.DXGI.Format.R32_Float, SampleDescription = new SharpDX.DXGI.SampleDescription(1, 0), BindFlags = BindFlags.ShaderResource, Usage = ResourceUsage.Immutable }, new DataRectangle(pinD.AddrOfPinnedObject(), 16));
                depthSrv = new ShaderResourceView(device, depthTex);
                samp = new SamplerState(device, new SamplerStateDescription { Filter = Filter.MinMagMipLinear, AddressU = TextureAddressMode.Clamp, AddressV = TextureAddressMode.Clamp, AddressW = TextureAddressMode.Clamp });
                var bytes = new byte[16 * 9];
                Write4(bytes, 0, 1, 0, 0, 0);
                Write4(bytes, 1, 0, 0, 0, 1);
                Write4(bytes, 2, 1, 0, 0, 0);
                Write4(bytes, 3, 0, 1, 0, 0);
                Write4(bytes, 4, 0, 0, 1, 0);
                Write4(bytes, 7, 8, 1, 0, 0);
                var pinned = System.Runtime.InteropServices.GCHandle.Alloc(bytes, System.Runtime.InteropServices.GCHandleType.Pinned);
                try
                {
                    using (var stream = new DataStream(pinned.AddrOfPinnedObject(), bytes.Length, true, true))
                        dryCpu = new SharpDX.Direct3D11.Buffer(device, stream, new BufferDescription { SizeInBytes = bytes.Length, BindFlags = BindFlags.ShaderResource, Usage = ResourceUsage.Immutable, OptionFlags = ResourceOptionFlags.BufferStructured, StructureByteStride = 16 });
                }
                finally { pinned.Free(); }
                drySrv = new ShaderResourceView(device, dryCpu, new ShaderResourceViewDescription { Format = SharpDX.DXGI.Format.Unknown, Dimension = ShaderResourceViewDimension.Buffer, Buffer = new ShaderResourceViewDescription.BufferResource { ElementCount = 9, FirstElement = 0 } });
                var bdBytes = new byte[48 * 6];
                WriteBd(bdBytes, 0, 0.012f, 0.10f, 0.13f, 1f, -0.20f, -7f);
                WriteBd(bdBytes, 1, 0.012f, 0.10f, 0.13f, 1f, 0.0f, -7f);
                WriteBd(bdBytes, 2, 0.012f, 0.10f, 0.13f, 1f, 0.02f, -7f);
                WriteBd(bdBytes, 3, 0.012f, 0.10f, 0.13f, 1f, 0.20f, -7f);
                WriteBd(bdBytes, 4, 0.012f, 0.10f, 0.13f, 1f, 1.0f, -7f);
                // Slot 5: real wind-spectrum water billboard (q0=128, q1=156, q2=180 -> HW_DecodeVar ~ 6 m/s sea; hwDebug=32 skips unbound TextureAtlas)
                const float silVarCode = 128f + 256f * 156f + 65536f * 180f;
                WriteBd(bdBytes, 5, silVarCode, -2.0f, 32.0f, 20.0f, 0.0f, -1.25f);
                var bdPin = System.Runtime.InteropServices.GCHandle.Alloc(bdBytes, System.Runtime.InteropServices.GCHandleType.Pinned);
                try
                {
                    using (var stream = new DataStream(bdPin.AddrOfPinnedObject(), bdBytes.Length, true, true))
                        bdBuf = new SharpDX.Direct3D11.Buffer(device, stream, new BufferDescription { SizeInBytes = bdBytes.Length, BindFlags = BindFlags.ShaderResource, Usage = ResourceUsage.Immutable, OptionFlags = ResourceOptionFlags.BufferStructured, StructureByteStride = 48 });
                }
                finally { bdPin.Free(); }
                bdSrv = new ShaderResourceView(device, bdBuf, new ShaderResourceViewDescription { Format = SharpDX.DXGI.Format.Unknown, Dimension = ShaderResourceViewDimension.Buffer, Buffer = new ShaderResourceViewDescription.BufferResource { ElementCount = 6, FirstElement = 0 } });

                // Real 135x16 B HW_Gpu constant buffer (b12).
                cbBuf = new SharpDX.Direct3D11.Buffer(device, new BufferDescription { SizeInBytes = 135 * 16, BindFlags = BindFlags.ConstantBuffer, Usage = ResourceUsage.Dynamic, CpuAccessFlags = CpuAccessFlags.Write });

                // Real t100 SkyCloudOcta (16x16 R32G32B32A32_Float): encodes OctaDecode(uv) * 0.5 + 0.5 for exact world-space round-trip.
                var octaData = new float[16 * 16 * 4];
                for (int y = 0; y < 16; y++)
                    for (int x = 0; x < 16; x++)
                    {
                        float dx, dy, dz;
                        OctaDecode((x + 0.5f) / 16f, (y + 0.5f) / 16f, out dx, out dy, out dz);
                        int k = (y * 16 + x) * 4;
                        octaData[k] = dx * 0.5f + 0.5f;
                        octaData[k + 1] = dy * 0.5f + 0.5f;
                        octaData[k + 2] = dz * 0.5f + 0.5f;
                        octaData[k + 3] = 1f;
                    }
                var octaPin = System.Runtime.InteropServices.GCHandle.Alloc(octaData, System.Runtime.InteropServices.GCHandleType.Pinned);
                try
                {
                    octaTex = new Texture2D(device, new Texture2DDescription { Width = 16, Height = 16, MipLevels = 1, ArraySize = 1, Format = SharpDX.DXGI.Format.R32G32B32A32_Float, SampleDescription = new SharpDX.DXGI.SampleDescription(1, 0), BindFlags = BindFlags.ShaderResource, Usage = ResourceUsage.Immutable }, new DataRectangle(octaPin.AddrOfPinnedObject(), 16 * 16));
                }
                finally { octaPin.Free(); }
                octaSrv = new ShaderResourceView(device, octaTex);

                // Real t101 OpaqueDepthPyramid (16x16, 5 mips, R16G16_Float): left half z = 2.0 m hull blocker, right half z = 65000.0 sky sentinel.
                var hizBoxes = new DataBox[5];
                var hizPins = new System.Runtime.InteropServices.GCHandle[5];
                try
                {
                    for (int mip = 0; mip < 5; mip++)
                    {
                        int mw = 16 >> mip, mh = 16 >> mip;
                        var halfData = new ushort[mw * mh * 2];
                        ushort zHull = FloatToHalf(2.0f), zSky = FloatToHalf(65000.0f);
                        for (int y = 0; y < mh; y++)
                            for (int x = 0; x < mw; x++)
                            {
                                ushort z = (mw > 1 && x < mw / 2) ? zHull : zSky;
                                int k = (y * mw + x) * 2;
                                halfData[k] = z;
                                halfData[k + 1] = z;
                            }
                        hizPins[mip] = System.Runtime.InteropServices.GCHandle.Alloc(halfData, System.Runtime.InteropServices.GCHandleType.Pinned);
                        hizBoxes[mip] = new DataBox(hizPins[mip].AddrOfPinnedObject(), mw * 4, 0);
                    }
                    hizTex = new Texture2D(device, new Texture2DDescription { Width = 16, Height = 16, MipLevels = 5, ArraySize = 1, Format = SharpDX.DXGI.Format.R16G16_Float, SampleDescription = new SharpDX.DXGI.SampleDescription(1, 0), BindFlags = BindFlags.ShaderResource, Usage = ResourceUsage.Immutable }, hizBoxes);
                }
                finally { for (int m = 0; m < 5; m++) if (hizPins[m].IsAllocated) hizPins[m].Free(); }
                hizSrv = new ShaderResourceView(device, hizTex);

                // Real t102 CloudShadowCascade (128x128x2 R16_Float): slice 0 near = 0.25, slice 1 far = 0.60.
                var csNearData = new ushort[128 * 128];
                var csFarData = new ushort[128 * 128];
                ushort csN = FloatToHalf(0.25f), csF = FloatToHalf(0.60f);
                for (int i = 0; i < 128 * 128; i++) { csNearData[i] = csN; csFarData[i] = csF; }
                var csNearPin = System.Runtime.InteropServices.GCHandle.Alloc(csNearData, System.Runtime.InteropServices.GCHandleType.Pinned);
                var csFarPin = System.Runtime.InteropServices.GCHandle.Alloc(csFarData, System.Runtime.InteropServices.GCHandleType.Pinned);
                try
                {
                    var csBoxes = new[] { new DataBox(csNearPin.AddrOfPinnedObject(), 128 * 2, 0), new DataBox(csFarPin.AddrOfPinnedObject(), 128 * 2, 0) };
                    cloudTex = new Texture2D(device, new Texture2DDescription { Width = 128, Height = 128, MipLevels = 1, ArraySize = 2, Format = SharpDX.DXGI.Format.R16_Float, SampleDescription = new SharpDX.DXGI.SampleDescription(1, 0), BindFlags = BindFlags.ShaderResource, Usage = ResourceUsage.Immutable }, csBoxes);
                }
                finally { csNearPin.Free(); csFarPin.Free(); }
                cloudSrv = new ShaderResourceView(device, cloudTex, new ShaderResourceViewDescription { Format = SharpDX.DXGI.Format.R16_Float, Dimension = ShaderResourceViewDimension.Texture2DArray, Texture2DArray = new ShaderResourceViewDescription.Texture2DArrayResource { ArraySize = 2, FirstArraySlice = 0, MipLevels = 1, MostDetailedMip = 0 } });

                // Real t46: cascade 0 has a crest at E1 texels 20..28, on the positive-E2 side only.
                const int FftW = 384, FftH = 512;
                var fftData = new ushort[FftW * FftH * 4];
                ushort hJ = FloatToHalf(-0.5f);
                for (int y = 8; y < 64; y++)
                    for (int x = 20; x <= 28; x++)
                    {
                        int k = ((384 + y) * FftW + x) * 4; // newer field's Jacobian row
                        fftData[k + 2] = hJ;
                        fftData[k + 3] = hJ;
                    }
                var fftPin = System.Runtime.InteropServices.GCHandle.Alloc(fftData, System.Runtime.InteropServices.GCHandleType.Pinned);
                try
                {
                    fftTex = new Texture2D(device, new Texture2DDescription { Width = FftW, Height = FftH, MipLevels = 1, ArraySize = 1, Format = SharpDX.DXGI.Format.R16G16B16A16_Float, SampleDescription = new SharpDX.DXGI.SampleDescription(1, 0), BindFlags = BindFlags.ShaderResource, Usage = ResourceUsage.Immutable }, new DataRectangle(fftPin.AddrOfPinnedObject(), FftW * 8));
                }
                finally { fftPin.Free(); }
                fftSrv = new ShaderResourceView(device, fftTex);

                var ctx = device.ImmediateContext;
                var vsCode = ShaderBytecode.Compile("struct V { float4 p : SV_Position; }; V main(uint id : SV_VertexID) { V o; float2 q[3] = { float2(-1,-1), float2(-1,3), float2(3,-1) }; o.p = float4(q[id], 0, 1); return o; }", "main", "vs_5_0");
                using (var vs = new VertexShader(device, vsCode))
                {
                    Action<byte[]> uploadCb = (cbData) =>
                    {
                        var map = ctx.MapSubresource(cbBuf, 0, MapMode.WriteDiscard, SharpDX.Direct3D11.MapFlags.None);
                        System.Runtime.InteropServices.Marshal.Copy(cbData, 0, map.DataPointer, cbData.Length);
                        ctx.UnmapSubresource(cbBuf, 0);
                    };
                    PixelShader drawShader = ps;
                    Func<byte[]> drawRead = () =>
                    {
                        ctx.VertexShader.Set(vs);
                        ctx.PixelShader.Set(drawShader);
                        ctx.PixelShader.SetConstantBuffer(12, cbBuf);
                        ctx.PixelShader.SetShaderResource(1, depthSrv);
                        ctx.PixelShader.SetShaderResource(3, bedSrv);
                        ctx.PixelShader.SetSampler(0, samp);
                        ctx.PixelShader.SetShaderResource(56, drySrv);
                        ctx.PixelShader.SetShaderResource(30, bdSrv);
                        ctx.PixelShader.SetShaderResource(42, coarseSrv);
                        ctx.PixelShader.SetShaderResource(111, fineIdxSrv);
                        ctx.PixelShader.SetShaderResource(112, fineAtlasSrv);
                        ctx.OutputMerger.SetRenderTargets(rtv);
                        ctx.Rasterizer.SetViewport(0, 0, W, 1);
                        ctx.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                        try { ctx.Draw(3, 0); }
                        finally
                        {
                            ctx.PixelShader.SetShaderResource(42, null);
                            ctx.PixelShader.SetShaderResource(111, null);
                            ctx.PixelShader.SetShaderResource(112, null);
                        }
                        ctx.Flush();
                        ctx.CopyResource(tex, stage);
                        var box = ctx.MapSubresource(stage, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                        var outRaw = new byte[W * 16];
                        System.Runtime.InteropServices.Marshal.Copy(box.DataPointer, outRaw, 0, outRaw.Length);
                        ctx.UnmapSubresource(stage, 0);
                        return outRaw;
                    };

                    // --- DRAW 1: Unbound Wave 4D fallback (Wave 2.2b regression + fallback checks) ---
                    var cbUnbound = new byte[135 * 16];
                    Write4(cbUnbound, 124, 0, 0, 2400f, 37.5f);
                    Write4(cbUnbound, 125, 0, 0, 24000f, 375f);
                    Write4(cbUnbound, 126, 0, 1, 0, 1);
                    Write4(cbUnbound, 127, 1, 0, 0, 0);
                    Write4(cbUnbound, 128, 0, 0, 1, 0);
                    Write4(cbUnbound, 132, 0, 0, 0, 0.22f); // Night fallback moonIllum
                    Write4(cbUnbound, 133, 0, 8f, 0, 0);    // valid = 0
                    uploadCb(cbUnbound);
                    ctx.PixelShader.SetShaderResource(46, null);
                    ctx.PixelShader.SetShaderResource(100, null);
                    ctx.PixelShader.SetShaderResource(101, null);
                    ctx.PixelShader.SetShaderResource(102, null);
                    var raw = drawRead();
                    drawShader = surfacePs;
                    var surfaceUnbound = drawRead();
                    drawShader = ps;

                    // --- DRAW 2A: Real BOUND Day Wave 4D (b12 + t46 + t100 + t101 + t102) ---
                    var cbDay = new byte[135 * 16];
                    Write4(cbDay, 3, 1, 0, 0, 0);               // HW_BE1
                    Write4(cbDay, 4, 0, 0, 1, 0);               // HW_BE2 (HW_Frame(+Y) yields -Z here)
                    Write4(cbDay, 99, 0, 0, 64f, 1f);
                    Write4(cbDay, 100, 0, 0, 16f, 0.5f);
                    Write4(cbDay, 101, 0, 0, 4f, 0.1f);
                    Write4(cbDay, 102, 1f, 0f, 0f, 0.5f);       // HW_BFftT.x = 1 (live FFT sea)
                    Write4(cbDay, 124, 0, 0, 2400f, 37.5f);     // CSNear
                    Write4(cbDay, 125, 0, 0, 24000f, 375f);     // CSFar
                    Write4(cbDay, 126, 0, 1, 0, 61000f);        // CSSun (sun up, rBase = 61 km)
                    Write4(cbDay, 127, 1, 0, 0, 1f);            // CSE1 (enable = 1)
                    Write4(cbDay, 128, 0, 0, 1, 1f);            // CSE2 (horizonFade = 1)
                    Write4(cbDay, 129, 0, -60000f, 0, 0);       // CSPlanet (planet 60 km below camera)
                    Write4(cbDay, 130, 16f, 16f, 1f / 16f, 1f / 16f); // HiZ
                    Write4(cbDay, 131, 1f, 1f, 1f, 1f);         // Flags: ssr=1, octa=1, hiz=1, cloud=1
                    Write4(cbDay, 132, 0.15f, 0.98f, 0.05f, 0.85f); // Moon
                    Write4(cbDay, 133, 0.60f, 12f, 0f, 1f);     // Night: sunElevRad=+0.60 (day), steps=12, valid=1
                    Write4(cbDay, 134, 486.36f, 1257.30f, 291.02f, 1.0f); // PhaseAnchor: Silona camera minus its double-precision anchor, w = 1
                    uploadCb(cbDay);
                    ctx.PixelShader.SetShaderResource(46, fftSrv);
                    ctx.PixelShader.SetShaderResource(100, octaSrv);
                    ctx.PixelShader.SetShaderResource(101, hizSrv);
                    ctx.PixelShader.SetShaderResource(102, cloudSrv);
                    ctx.PixelShader.SetShaderResource(GpuShader.FoamTexSlot, foamSrv);
                    ctx.PixelShader.SetSampler(GpuShader.LeanSampler, foamSampler);
                    var rawBoundDay = drawRead();
                    drawShader = surfacePs;
                    var surfaceBound = drawRead();
                    var calmWave = WaveSpectrum.Build(0.3, SheetLakes.SeaFetch, 9.81, 0, 1);
                    var windyWave = WaveSpectrum.Build(6.0, SheetLakes.SeaFetch, 9.81, 0, 1);
                    float calmVariance = (float)calmWave.UnresolvedSlopeVar(1, 1);
                    float windyVariance = (float)windyWave.UnresolvedSlopeVar(1, 1);
                    drawShader = calmPs;
                    var cbCalm = (byte[])cbDay.Clone();
                    Write4(cbCalm, 102, 1f, calmVariance, 0f, 0.5f);
                    uploadCb(cbCalm);
                    var calmPixels = drawRead();
                    var cbWindy = (byte[])cbDay.Clone();
                    Write4(cbWindy, 102, 1f, windyVariance, 0f, 0.5f);
                    uploadCb(cbWindy);
                    var windyPixels = drawRead();
                    uploadCb(cbDay);
                    drawShader = surfacePs;
                    float calmFresnel = BitConverter.ToSingle(calmPixels, 0);
                    float windyFresnel = BitConverter.ToSingle(windyPixels, 0);
                    float calmRough = BitConverter.ToSingle(calmPixels, 4);
                    float windyRough = BitConverter.ToSingle(windyPixels, 4);
                    float shelf19 = BitConverter.ToSingle(calmPixels, 16);
                    float shelf25 = BitConverter.ToSingle(calmPixels, 20);
                    float faceLaceDelta = 0f;
                    for (int fi = 2; fi < 18; fi++)
                        faceLaceDelta = Math.Max(faceLaceDelta, BitConverter.ToSingle(calmPixels, fi * 16));
                    bool calm0213 = calmFresnel > windyFresnel + 0.02f && calmRough < windyRough
                        && shelf19 == 0f && shelf25 == 0f && faceLaceDelta > 0.05f;
                    Console.WriteLine((calm0213 ? "PASS" : "FAIL") + " v0.2.13-WARP calm/windy Fresnel="
                        + calmFresnel.ToString("F4") + "/" + windyFresnel.ToString("F4")
                        + " rough=" + calmRough.ToString("F4") + "/" + windyRough.ToString("F4")
                        + " shelfFoam(1.9/2.5m)=" + shelf19.ToString("F4") + "/" + shelf25.ToString("F4")
                        + " faceLaceDrift=" + faceLaceDelta.ToString("F4"));
                    ctx.PixelShader.SetShaderResource(101, farHiZSrv);
                    var rawLongSsr = drawRead();
                    ctx.PixelShader.SetShaderResource(101, hizSrv);
                    drawShader = ps;

                    // --- DRAW 2B: Real BOUND Night Wave 4D (NightSkyState active, clear sky) ---
                    var cbNight = (byte[])cbDay.Clone();
                    Write4(cbNight, 131, 1f, 1f, 1f, 0f);       // cloud=0 (clear moonlit night)
                    Write4(cbNight, 132, 0.15f, 0.98f, 0.05f, 0.85f);
                    Write4(cbNight, 133, -0.25f, 12f, 0f, 1f);  // sunElevRad=-0.25 (night), valid=1
                    uploadCb(cbNight);
                    ctx.PixelShader.SetShaderResource(102, null);
                    var rawBoundNight = drawRead();

                    // --- DRAW 2C: the same BOUND day with the phase anchor OFF (legacy world_offset path): isolates the anchor from the t100/t102 binding ---
                    var cbLegacyAnchor = (byte[])cbDay.Clone();
                    Write4(cbLegacyAnchor, 134, 0f, 0f, 0f, 0f);
                    uploadCb(cbLegacyAnchor);
                    ctx.PixelShader.SetShaderResource(102, cloudSrv);
                    var rawLegacyAnchor = drawRead();

                    float c0r = BitConverter.ToSingle(raw, 0), c0g = BitConverter.ToSingle(raw, 4), c0b = BitConverter.ToSingle(raw, 8);
                    float c1r = BitConverter.ToSingle(raw, 16), c1g = BitConverter.ToSingle(raw, 20), c1b = BitConverter.ToSingle(raw, 24);
                    float meth = BitConverter.ToSingle(raw, 44);
                    float s0r = BitConverter.ToSingle(raw, 48), s0b = BitConverter.ToSingle(raw, 56);
                    float s1r = BitConverter.ToSingle(raw, 64), s1g = BitConverter.ToSingle(raw, 68), s1b = BitConverter.ToSingle(raw, 72);
                    float dryPx = BitConverter.ToSingle(raw, 80);
                    float wetPx = BitConverter.ToSingle(raw, 96), kelvin = BitConverter.ToSingle(raw, 100);
                    float f10 = BitConverter.ToSingle(raw, 112), f22 = BitConverter.ToSingle(raw, 116), f50 = BitConverter.ToSingle(raw, 120), f200 = BitConverter.ToSingle(raw, 124);
                    float t58 = BitConverter.ToSingle(raw, 128), t64 = BitConverter.ToSingle(raw, 132), t66 = BitConverter.ToSingle(raw, 136), t72 = BitConverter.ToSingle(raw, 140);
                    float dR = BitConverter.ToSingle(raw, 144), dG = BitConverter.ToSingle(raw, 148), dB = BitConverter.ToSingle(raw, 152);
                    float oR = BitConverter.ToSingle(raw, 160), oG = BitConverter.ToSingle(raw, 164), oB = BitConverter.ToSingle(raw, 168);
                    float air = BitConverter.ToSingle(raw, 176), airB = BitConverter.ToSingle(raw, 184);
                    float night = BitConverter.ToSingle(raw, 192);
                    float moteZ = BitConverter.ToSingle(raw, 208), fogZ = BitConverter.ToSingle(raw, 212), pBright = BitConverter.ToSingle(raw, 216);
                    float zPr = BitConverter.ToSingle(raw, 224), zPg = BitConverter.ToSingle(raw, 228), zPb = BitConverter.ToSingle(raw, 232);
                    float zMr = BitConverter.ToSingle(raw, 240), zMg = BitConverter.ToSingle(raw, 244), zMb = BitConverter.ToSingle(raw, 248);
                    float vNegR = BitConverter.ToSingle(raw, 256), vNegG = BitConverter.ToSingle(raw, 260), vNegB = BitConverter.ToSingle(raw, 264), vNegA = BitConverter.ToSingle(raw, 268);
                    float v0R = BitConverter.ToSingle(raw, 272), v0G = BitConverter.ToSingle(raw, 276), v0B = BitConverter.ToSingle(raw, 280), v0A = BitConverter.ToSingle(raw, 284);
                    float v02A = BitConverter.ToSingle(raw, 300);
                    float v20A = BitConverter.ToSingle(raw, 316);
                    float v1A = BitConverter.ToSingle(raw, 332);
                    float vAirR = BitConverter.ToSingle(raw, 336), vAirG = BitConverter.ToSingle(raw, 340), vAirB = BitConverter.ToSingle(raw, 344), vAirA = BitConverter.ToSingle(raw, 348);
                    float crestUnder = BitConverter.ToSingle(raw, 352), crestLegacy = BitConverter.ToSingle(raw, 356), crestNv = BitConverter.ToSingle(raw, 360);
                    float sentUnder = BitConverter.ToSingle(raw, 368);
                    float colT = BitConverter.ToSingle(raw, 384), colS = BitConverter.ToSingle(raw, 388), colA = BitConverter.ToSingle(raw, 392);
                    float dTS = BitConverter.ToSingle(raw, 400), dSA = BitConverter.ToSingle(raw, 404);
                    // Unbound Wave 4D checks (px 26..34)
                    float gAboveU = BitConverter.ToSingle(raw, 26 * 16) + BitConverter.ToSingle(raw, 26 * 16 + 4) + BitConverter.ToSingle(raw, 26 * 16 + 8);
                    float gUnderU = BitConverter.ToSingle(raw, 27 * 16 + 12);
                    float surfNearU = BitConverter.ToSingle(raw, 28 * 16), underNearU = BitConverter.ToSingle(raw, 28 * 16 + 4), surfFarU = BitConverter.ToSingle(raw, 28 * 16 + 8);
                    float moonFallB = BitConverter.ToSingle(raw, 29 * 16 + 8), moonFallDiff = BitConverter.ToSingle(raw, 29 * 16 + 12);
                    float octaUnb = BitConverter.ToSingle(raw, 30 * 16) + BitConverter.ToSingle(raw, 30 * 16 + 4);
                    float gDownU = BitConverter.ToSingle(raw, 34 * 16 + 12);
                    // Bound Wave 4D checks (Draw 2A Day + Draw 2B Night)
                    float gAboveB = BitConverter.ToSingle(rawBoundDay, 26 * 16) + BitConverter.ToSingle(rawBoundDay, 26 * 16 + 4) + BitConverter.ToSingle(rawBoundDay, 26 * 16 + 8);
                    float gUnderB = BitConverter.ToSingle(rawBoundDay, 27 * 16 + 12);
                    float csNearB = BitConverter.ToSingle(rawBoundDay, 28 * 16), csUnderB = BitConverter.ToSingle(rawBoundDay, 28 * 16 + 4), csFarB = BitConverter.ToSingle(rawBoundDay, 28 * 16 + 8);
                    float octZenR = BitConverter.ToSingle(rawBoundDay, 30 * 16), octZenG = BitConverter.ToSingle(rawBoundDay, 30 * 16 + 4), octSideR = BitConverter.ToSingle(rawBoundDay, 30 * 16 + 8), octSideB = BitConverter.ToSingle(rawBoundDay, 30 * 16 + 12);
                    float occHit = BitConverter.ToSingle(rawBoundDay, 31 * 16), occSky = BitConverter.ToSingle(rawBoundDay, 31 * 16 + 4), zHullRead = BitConverter.ToSingle(rawBoundDay, 31 * 16 + 8), zSkyRead = BitConverter.ToSingle(rawBoundDay, 31 * 16 + 12);
                    float fftFocus = BitConverter.ToSingle(rawBoundDay, 32 * 16);
                    float fftOff = BitConverter.ToSingle(rawBoundDay, 32 * 16 + 4);
                    float fftMirrored = BitConverter.ToSingle(rawBoundDay, 32 * 16 + 8);
                    float snellOctaError = BitConverter.ToSingle(rawBoundDay, 35 * 16);
                    float ssrF = BitConverter.ToSingle(rawBoundDay, 36 * 16 + 12);
                    float ssrV = BitConverter.ToSingle(rawBoundDay, 37 * 16 + 12);
                    float ssrP = BitConverter.ToSingle(rawBoundDay, 38 * 16 + 12);
                    float ssrHitR = BitConverter.ToSingle(rawBoundDay, 33 * 16), ssrHitB = BitConverter.ToSingle(rawBoundDay, 33 * 16 + 4), ssrHitA = BitConverter.ToSingle(rawBoundDay, 33 * 16 + 8), ssrMissA = BitConverter.ToSingle(rawBoundDay, 33 * 16 + 12);
                    float ssrHalf = ssrHitA * 0.5f;
                    float ssrFadeError = Math.Abs(ssrF - ssrHalf) + Math.Abs(ssrV - ssrHalf) + Math.Abs(ssrP - ssrHalf);
                    float moonB = BitConverter.ToSingle(rawBoundNight, 29 * 16 + 8), moonDiff = BitConverter.ToSingle(rawBoundNight, 29 * 16 + 12);

                    bool coast = Math.Abs(c0r - 0.32f) < 1e-4f && Math.Abs(c0g - 0.78f) < 1e-4f && Math.Abs(c0b - 1.06f) < 1e-4f;
                    bool deep = Math.Abs(c1r - 0.222f) < 1e-4f && Math.Abs(c1g - 0.511f) < 1e-4f && Math.Abs(c1b - 0.9815f) < 1e-4f;
                    bool shallowBed = s0r > 0.5f && s0b > 0.5f;
                    bool deepBed = s1r < 0.05f && s1g < 0.05f && s1b < 0.05f;
                    bool foamOk = !float.IsNaN(f10) && !float.IsNaN(f22) && !float.IsNaN(f50) && !float.IsNaN(f200)
                        && Math.Abs(f10 - f22) < 0.35f && Math.Abs(f200 - 0.5f) < 0.25f;
                    bool tirOk = t58 > 0.95f && t64 < 0.05f && t66 < t72 && t72 > 0.95f;
                    float dayLum = 0.2126f * dR + 0.7152f * dG + 0.0722f * dB;
                    float overLum = 0.2126f * oR + 0.7152f * oG + 0.0722f * oB;
                    bool snellDay = dB > dR && dayLum > 0.15f && dayLum < 8.0f && !float.IsNaN(dR) && !float.IsInfinity(dB);
                    bool snellOver = overLum > dayLum * 1.02f && oB > 0.05f;
                    bool snellAir = air < 0.08f && Math.Abs(air - airB) < 0.05f;
                    bool snellNight = night < 0.08f;
                    bool moteOk = moteZ <= 2.001f && fogZ > 20f && Math.Abs(pBright - 0.50f) < 1e-4f;
                    float zenithDelta = Math.Abs(zPr - zMr) + Math.Abs(zPg - zMg) + Math.Abs(zPb - zMb);
                    float zMax = Math.Max(zPr, Math.Max(zPg, Math.Max(zPb, Math.Max(zMr, Math.Max(zMg, zMb)))));
                    bool zenithOk = zenithDelta < 0.08f && zPb > zPr && zMax <= 10.01f && zMax > 0.3f
                        && !float.IsNaN(zPr) && !float.IsInfinity(zPb);
                    bool veilZero = vNegR == 0 && vNegG == 0 && vNegB == 0 && vNegA == 0
                        && v0R == 0 && v0G == 0 && v0B == 0 && v0A == 0
                        && vAirR == 0 && vAirG == 0 && vAirB == 0 && vAirA == 0;
                    bool veilRamp = v02A > 0.01f && v02A < 0.20f && v20A >= 0.99f && v1A >= 0.99f && v20A > v02A;
                    bool crestOk = crestUnder < 0.5f && crestLegacy > 0.5f && crestNv >= 0.02f;
                    bool sentOk = sentUnder > 0.5f;
                    bool colOk = colT > colS && colS > colA && dTS > 0 && dSA > 0
                        && !float.IsNaN(colT) && !float.IsInfinity(colT);
                    bool w4Unbound = Math.Abs(gAboveU) < 1e-6f && gUnderU > 0.0005f && gDownU > 0.0002f
                        && Math.Abs(surfNearU - 1.0f) < 1e-4f && Math.Abs(underNearU - 0.5f) < 1e-4f && Math.Abs(surfFarU - 1.0f) < 1e-4f
                        && moonFallB > 0.0001f && moonFallDiff > 0f && Math.Abs(octaUnb) < 1e-6f;
                    bool w4Cloud = Math.Abs(csNearB - 0.25f) < 0.02f && Math.Abs(csUnderB - 0.25f) < 0.02f && Math.Abs(csFarB - 0.60f) < 0.02f
                        && Math.Abs(gAboveB) < 1e-6f && gUnderB > 0.0001f && gUnderB < gUnderU * 0.65f;
                    bool w4Octa = Math.Abs(octZenR - 0.5f) < 0.06f && octZenG > 0.94f && Math.Abs(octSideR - 0.8f) < 0.08f && Math.Abs(octSideB - 0.5f) < 0.06f;
                    bool w4HiZ = occHit < 0.01f && occSky > 0.99f && Math.Abs(zHullRead - 2.0f) < 0.05f && zSkyRead > 60000f;
                    bool w4Fft = fftFocus > 0.75f && fftFocus <= 1.01f && Math.Abs(fftOff) < 0.01f && Math.Abs(fftMirrored) < 0.01f;
                    bool w4Ssr = ssrHitA > 0.5f && ssrHitR > 0.9f && ssrHitB > 0.9f && ssrMissA < 0.01f && ssrFadeError < 0.01f;
                    bool w4Snell = snellOctaError < 0.01f;
                    bool w4Moon = moonB > 0.0005f && moonDiff > 0f && moonB > moonFallB * 2.0f;
                    float leak = BitConverter.ToSingle(rawBoundDay, 40 * 16);
                    float bedTap = BitConverter.ToSingle(rawBoundDay, 40 * 16 + 4);
                    float skyTap = BitConverter.ToSingle(rawBoundDay, 40 * 16 + 8);
                    float nanF = BitConverter.ToSingle(rawBoundDay, 40 * 16 + 12);
                    float cliffF = BitConverter.ToSingle(rawBoundDay, 41 * 16);
                    float beachF = BitConverter.ToSingle(rawBoundDay, 41 * 16 + 4);
                    float unkF = BitConverter.ToSingle(rawBoundDay, 41 * 16 + 8);
                    float specD = BitConverter.ToSingle(rawBoundDay, 41 * 16 + 12);
                    float coreF = BitConverter.ToSingle(rawBoundDay, 42 * 16);
                    float goneF = BitConverter.ToSingle(rawBoundDay, 42 * 16 + 4);
                    float killF = BitConverter.ToSingle(rawBoundDay, 42 * 16 + 8);
                    float wet0 = BitConverter.ToSingle(rawBoundDay, 43 * 16);
                    float wet1 = BitConverter.ToSingle(rawBoundDay, 43 * 16 + 4);
                    float recede = BitConverter.ToSingle(rawBoundDay, 43 * 16 + 8);
                    float linIll = BitConverter.ToSingle(rawBoundDay, 44 * 16);
                    float refrBed = BitConverter.ToSingle(rawBoundDay, 44 * 16 + 4);
                    float illFlag = BitConverter.ToSingle(rawBoundDay, 44 * 16 + 12);
                    float premulA = BitConverter.ToSingle(rawBoundDay, 45 * 16 + 12);
                    bool w4G6 = leak == 0f && bedTap > 0.5f && skyTap < 0.5f && nanF < 0.5f
                        && cliffF > beachF + 0.02f && unkF < 0.01f && specD > 0.1f
                        && coreF > 0.01f && goneF < 0.02f && killF == 0f
                        && wet0 > wet1 + 0.1f && recede > 0.01f
                        && !float.IsNaN(leak) && !float.IsInfinity(coreF);
                    bool w4Refr = linIll < 0.5f && refrBed > 0.5f && illFlag > 0.5f;
                    bool w4Premul = premulA > 0.5f;
                    // Silona (58,464 km out, float32 world_offset ULP = 4 m): px 46/47 topside grazing, px 48/49 Snell window 15.4 m down, px 50 HW_LocalWorldPos
                    Func<byte[], int, float> silLum = (buf, pxi) => 0.2126f * BitConverter.ToSingle(buf, pxi * 16) + 0.7152f * BitConverter.ToSingle(buf, pxi * 16 + 4) + 0.0722f * BitConverter.ToSingle(buf, pxi * 16 + 8);
                    Func<byte[], int, bool> silFinite = (buf, pxi) =>
                    {
                        for (int silCh = 0; silCh < 4; silCh++) { float silV = BitConverter.ToSingle(buf, pxi * 16 + silCh * 4); if (float.IsNaN(silV) || float.IsInfinity(silV)) return false; }
                        return true;
                    };
                    float silTopA46 = silLum(rawBoundDay, 46), silTopA47 = silLum(rawBoundDay, 47), silTopL46 = silLum(rawLegacyAnchor, 46), silTopL47 = silLum(rawLegacyAnchor, 47);
                    float silSnellA = Math.Abs(silLum(rawBoundDay, 48) - silLum(rawBoundDay, 49));
                    float silSnellL = Math.Abs(silLum(rawLegacyAnchor, 48) - silLum(rawLegacyAnchor, 49));
                    float silAnchDx = BitConverter.ToSingle(rawBoundDay, 50 * 16), silLegDx = BitConverter.ToSingle(rawBoundDay, 50 * 16 + 4);
                    float silUnbDx = BitConverter.ToSingle(raw, 50 * 16), silUnbLegDx = BitConverter.ToSingle(raw, 50 * 16 + 4);
                    bool w4SilonaFinite = true;
                    for (int silPx = 46; silPx <= 50; silPx++) w4SilonaFinite = w4SilonaFinite && silFinite(rawBoundDay, silPx) && silFinite(rawLegacyAnchor, silPx) && silFinite(raw, silPx);
                    bool w4SilonaTop = w4SilonaFinite && Math.Abs(silTopA46 - silTopA47) > 0.002f && silTopA46 > silTopL46 * 1.5f && silTopA47 > silTopL47 * 1.5f;
                    bool w4SilonaSnell = w4SilonaFinite && silSnellA < 0.05f;
                    bool w4SilonaStep = Math.Abs(silAnchDx - 0.10f) < 1e-3f && Math.Abs(silLegDx - 4.0f) < 1e-2f      // anchored: the true 0.10 m; legacy: the 4 m ULP staircase
                        && Math.Abs(silUnbDx - 4.0f) < 1e-2f && Math.Abs(silUnbLegDx - 4.0f) < 1e-2f;               // w = 0 falls back to world_offset unchanged
                    bool w4Silona = w4SilonaTop && w4SilonaSnell && w4SilonaStep;
                    drawShader = finePs;
                    ctx.PixelShader.SetConstantBuffer(13, fineCb);
                    var fineRaw = drawRead();
                    ctx.PixelShader.SetConstantBuffer(13, null);
                    float fineCenter = BitConverter.ToSingle(fineRaw, 12);
                    float bedLeft = BitConverter.ToSingle(fineRaw, 16 + 12);
                    float bedRight = BitConverter.ToSingle(fineRaw, 32 + 12);
                    float coarseCenter = BitConverter.ToSingle(fineRaw, 48 + 12);
                    float tileLum = silLum(fineRaw, 0), oldLum = silLum(raw, 1);
                    float legacyLum = silLum(fineRaw, 4), farLum = silLum(fineRaw, 5);
                    bool fineBed = Math.Abs(fineCenter - 2f) < 1e-4 && Math.Abs(coarseCenter - 16f) < 1e-4
                        && Math.Abs(bedLeft - 12f) < 0.001f && Math.Abs(bedRight - bedLeft) < 0.001f
                        && Math.Abs(tileLum - oldLum) > 0.01f && Math.Abs(legacyLum - oldLum) < 1e-6f && Math.Abs(farLum - oldLum) < 1e-6f
                        && Math.Abs(silLum(fineRaw, 1) - silLum(fineRaw, 2)) < 0.001f;
                    Console.WriteLine((fineBed ? "PASS" : "FAIL") + $" tile bed {fineCenter:F3}, seam {bedLeft:F5}/{bedRight:F5}, coarse {coarseCenter:F3}; colour {tileLum:F4}/{legacyLum:F4}/{farLum:F4}");
                    drawShader = refractPs;
                    bool undersideOk = CheckUndersideRefraction(device, (depth, scene) =>
                    {
                        depthSrv = depth;
                        bedSrv = scene;
                        return drawRead();
                    }, depthSrv, bedSrv);
                    drawShader = MakeAtmosphereFixture(device);
                    bool atmosphereOk;
                    using (drawShader)
                    {
                        var a = drawRead();
                        float Blue(int x) => BitConverter.ToSingle(a, x * 16 + 8);
                        atmosphereOk = Blue(0) == 0f && Blue(1) == 0f && Blue(2) == 32f && Blue(3) == 0f
                            && Blue(4) == 32f && Blue(5) == 0f && Blue(6) == 32f && Blue(7) == 32f && Blue(8) == 32f;
                        Console.WriteLine((atmosphereOk ? "PASS" : "FAIL")
                            + $" additive atmosphere submerged swim/room={Blue(0):F4}/{Blue(1):F4};"
                            + $" allowed={Blue(2):F1}/{Blue(4):F1}/{Blue(6):F1}/{Blue(7):F1}/{Blue(8):F1};"
                            + $" blocked={Blue(3):F4}/{Blue(5):F4}");
                    }
                    float P(byte[] pixels, int pixelIndex, int channel) => BitConverter.ToSingle(pixels, pixelIndex * 16 + channel * 4);
                    float causticPeak = 0f, wakeMotion = 0f, shoreMotion = 0f, seamError = 0f;
                    bool offshoreZero = true, foamBound = true;
                    for (int i = 51; i < 67; i++)
                    {
                        causticPeak = Math.Max(causticPeak, P(surfaceBound, i, 1));
                        offshoreZero &= P(surfaceBound, i, 2) == 0f;
                    }
                    for (int i = 67; i < 83; i++)
                    {
                        wakeMotion = Math.Max(wakeMotion, P(surfaceBound, i, 0));
                        seamError = Math.Max(seamError, P(surfaceBound, i, 1));
                        shoreMotion = Math.Max(shoreMotion, P(surfaceBound, i, 2));
                        foamBound &= P(surfaceBound, i, 3) == 1f && P(surfaceUnbound, i, 3) == 0f;
                    }
                    float fresnel = P(surfaceBound, 51, 0);
                    float ssr48 = P(rawLongSsr, 83, 3), ssr57 = P(rawLongSsr, 84, 3), ssr595 = P(rawLongSsr, 85, 3);
                    float lipR = P(rawBoundDay, 86, 0), lipG = P(rawBoundDay, 86, 1), lipB = P(rawBoundDay, 86, 2), lipA = P(rawBoundDay, 86, 3);
                    bool lipNonNeg = !float.IsNaN(lipR) && !float.IsNaN(lipG) && !float.IsNaN(lipB) && !float.IsNaN(lipA)
                        && lipR > 0.01f && lipG > 0.01f && lipB > 0.01f && lipA > 0.01f && lipA <= 1.0f;
                    bool surface0212 = fresnel > 0.50f && Math.Abs(P(surfaceBound, 51, 3) - 0.0204f) < 1e-5f
                        && causticPeak > 0.02f && offshoreZero && foamBound && foamTex.Description.Width == 512
                        && foamTex.Description.Height == 512 && foamTex.Description.MipLevels == 10
                        && foamTex.Description.Format == SharpDX.DXGI.Format.B8G8R8A8_UNorm
                        && seamError < 0.001f && wakeMotion > 0.05f && shoreMotion > 0.08f
                        && ssr48 > 0.2f && ssr57 > 0.005f && ssr57 < ssr48 && ssr595 < ssr57
                        && lipNonNeg;
                    Console.WriteLine((surface0212 ? "PASS" : "FAIL") +
                        $" v0.2.12-WARP Fresnel={fresnel:F4} shallowCaustic={causticPeak:F4} offshoreZero={offshoreZero}" +
                        $" DDS={foamBound} wrapError={seamError:F6} wakeMotion={wakeMotion:F4} swash={shoreMotion:F4}" +
                        $" SSR alpha 48/57/59.5m={ssr48:F4}/{ssr57:F4}/{ssr595:F4} shoreLip=({lipR:F3},{lipG:F3},{lipB:F3},{lipA:F3})");
                    bool pass = coast && deep && meth > 0.5f && shallowBed && deepBed && dryPx > 0.5f && wetPx < 0.5f && kelvin > 0.01f && foamOk && tirOk
                        && snellDay && snellOver && snellAir && snellNight && moteOk && zenithOk
                        && veilZero && veilRamp && crestOk && sentOk && colOk
                        && w4Unbound && w4Cloud && w4Octa && w4HiZ && w4Fft && w4Ssr && w4Moon && w4Snell && w4G6 && w4Refr && w4Premul && w4Silona && fineBed
                        && undersideOk && atmosphereOk && surface0212 && calm0213;
                    Console.WriteLine((w4Silona ? "PASS" : "FAIL") + " W4-PA Silona phase anchor: top lum anchored/legacy " + silTopA46.ToString("0.0000") + "," + silTopA47.ToString("0.0000") + "/" + silTopL46.ToString("0.0000") + "," + silTopL47.ToString("0.0000")
                        + " snell |d| anchored/legacy " + silSnellA.ToString("0.0000") + "/" + silSnellL.ToString("0.0000")
                        + " localWorld dx(0.10 m step) anchored/legacy " + silAnchDx.ToString("0.0000") + "/" + silLegDx.ToString("0.0000") + " unanchored " + silUnbDx.ToString("0.0000") + "/" + silUnbLegDx.ToString("0.0000"));
                    Console.WriteLine((pass ? "PASS" : "FAIL") + " production optics " + c0r.ToString("0.000") + " " + c0g.ToString("0.000") + " " + c0b.ToString("0.000")
                        + " ; 15 m " + c1r.ToString("0.000") + " " + c1g.ToString("0.000") + " " + c1b.ToString("0.000") + " ; methane " + meth.ToString("0.000")
                        + " ; scene 0.5 " + s0r.ToString("0.000") + "/" + s0b.ToString("0.000") + " ; scene 25 " + s1r.ToString("0.000") + " ; dry " + dryPx.ToString("0") + " wet " + wetPx.ToString("0") + " kelvin " + kelvin.ToString("0.000")
                        + " ; foam " + f10.ToString("0.000") + "/" + f22.ToString("0.000") + "/" + f50.ToString("0.000") + "/" + f200.ToString("0.000")
                        + " ; tir " + t58.ToString("0.000") + "/" + t64.ToString("0.000") + "/" + t66.ToString("0.000") + "/" + t72.ToString("0.000")
                        + " ; snell " + dR.ToString("0.000") + "/" + dB.ToString("0.000") + " over " + oR.ToString("0.000") + "/" + oB.ToString("0.000")
                        + " air " + air.ToString("0.000") + " night " + night.ToString("0.000") + " moteZ " + moteZ.ToString("0.000") + "/" + fogZ.ToString("0.000")
                        + " zenith dRGB " + zenithDelta.ToString("0.000") + " noon " + zPr.ToString("0.000") + "/" + zPb.ToString("0.000")
                        + " veil " + vNegA.ToString("0.000") + "/" + v0A.ToString("0.000") + "/" + v02A.ToString("0.000") + "/" + v20A.ToString("0.000") + "/" + v1A.ToString("0.000")
                        + " air " + vAirA.ToString("0.000") + " crest " + crestUnder.ToString("0") + "/" + crestLegacy.ToString("0") + " sent " + sentUnder.ToString("0")
                        + " col " + colT.ToString("0.000") + ">" + colS.ToString("0.000") + ">" + colA.ToString("0.000"));
                    Console.WriteLine((w4Refr && w4Premul ? "PASS" : "FAIL") + " W4-E refr linIll=" + linIll.ToString("0.00") + " bed=" + refrBed.ToString("0.00") + " ill=" + illFlag.ToString("0.00") + " premulA=" + premulA.ToString("0.00"));
                    Console.WriteLine((w4G6 ? "PASS" : "FAIL") + " W4-G6 leak=" + leak.ToString("0.0000") + " bed=" + bedTap.ToString("0.00")
                        + " sky=" + skyTap.ToString("0.00") + " nan=" + nanF.ToString("0.00")
                        + " cliff/beach/unk=" + cliffF.ToString("0.000") + "/" + beachF.ToString("0.000") + "/" + unkF.ToString("0.000")
                        + " specD=" + specD.ToString("0.000") + " contact=" + coreF.ToString("0.000") + "/" + goneF.ToString("0.000") + "/" + killF.ToString("0.000")
                        + " wet=" + wet0.ToString("0.000") + "/" + wet1.ToString("0.000") + " recede=" + recede.ToString("0.000"));
                    Console.WriteLine((w4Unbound && w4Cloud && w4Octa && w4HiZ && w4Fft && w4Ssr && w4Moon && w4Snell ? "PASS" : "FAIL")
                        + " W4-G5 bound: air=" + gAboveB.ToString("0.0000") + " underU/B=" + gUnderU.ToString("0.0000") + "/" + gUnderB.ToString("0.0000")
                        + " down=" + gDownU.ToString("0.0000")
                        + " cloudU(s/u)=" + surfNearU.ToString("0.00") + "/" + underNearU.ToString("0.00")
                        + " cloudB(n/f)=" + csNearB.ToString("0.00") + "/" + csFarB.ToString("0.00")
                        + " octa(zG/sR)=" + octZenG.ToString("0.00") + "/" + octSideR.ToString("0.00")
                        + " hiz(hit/sky)=" + occHit.ToString("0.0") + "/" + occSky.ToString("0.0")
                        + " fftFocus(crest/off/mirror)=" + fftFocus.ToString("0.00") + "/" + fftOff.ToString("0.00") + "/" + fftMirrored.ToString("0.00")
                        + " snellOctaError=" + snellOctaError.ToString("0.000") + " ssrFadeError=" + ssrFadeError.ToString("0.000")
                        + " ssr(hitA/missA)=" + ssrHitA.ToString("0.00") + "/" + ssrMissA.ToString("0.00")
                        + " moonB(fall/live)=" + moonFallB.ToString("0.0000") + "/" + moonB.ToString("0.0000"));
                    return pass ? 0 : 1;
                }
                }
                finally
                {
                    if (fftSrv != null) fftSrv.Dispose();
                    if (fftTex != null) fftTex.Dispose();
                    if (cloudSrv != null) cloudSrv.Dispose();
                    if (cloudTex != null) cloudTex.Dispose();
                    if (hizSrv != null) hizSrv.Dispose();
                    if (hizTex != null) hizTex.Dispose();
                    if (octaSrv != null) octaSrv.Dispose();
                    if (octaTex != null) octaTex.Dispose();
                    if (cbBuf != null) cbBuf.Dispose();
                    if (bdSrv != null) bdSrv.Dispose();
                    if (bdBuf != null) bdBuf.Dispose();
                    if (drySrv != null) drySrv.Dispose();
                    if (dryCpu != null) dryCpu.Dispose();
                    if (samp != null) samp.Dispose();
                    if (depthSrv != null) depthSrv.Dispose();
                    if (depthTex != null) depthTex.Dispose();
                    if (bedSrv != null) bedSrv.Dispose();
                    if (bed != null) bed.Dispose();
                    pin.Free();
                    pin4.Free();
                    pinD.Free();
                }
                }
            }
        }
    }

    static Texture2D ImmutableTexture(Device device, int w, int h, SharpDX.DXGI.Format format, Array data, int pitch)
    {
        var pin = System.Runtime.InteropServices.GCHandle.Alloc(data, System.Runtime.InteropServices.GCHandleType.Pinned);
        try
        {
            return new Texture2D(device, new Texture2DDescription
            {
                Width = w, Height = h, MipLevels = 1, ArraySize = 1, Format = format,
                SampleDescription = new SharpDX.DXGI.SampleDescription(1, 0),
                BindFlags = BindFlags.ShaderResource, Usage = ResourceUsage.Immutable
            }, new DataRectangle(pin.AddrOfPinnedObject(), pitch));
        }
        finally { pin.Free(); }
    }

    static bool CheckUndersideRefraction(Device device, Func<ShaderResourceView, ShaderResourceView, byte[]> draw,
        ShaderResourceView originalDepth, ShaderResourceView originalScene)
    {
        const int width = 128, height = 16;
        var rgb = new float[width * height * 4];
        var depth = new float[width * height];
        float Channel(byte[] a, int x, int c) => BitConverter.ToSingle(a, x * 16 + c * 4);
        byte[] Run(int foreground, bool copy = true, int skyFrom = width, bool uvRamp = false)
        {
            for (int i = 0; i < depth.Length; i++)
            {
                int x = i % width, y = i / width;
                if (uvRamp)
                {
                    rgb[i * 4] = (x + 0.5f) / width;
                    rgb[i * 4 + 1] = (y + 0.5f) / height;
                    rgb[i * 4 + 2] = 0.25f;
                    rgb[i * 4 + 3] = 1f;
                    depth[i] = 0.005f;
                    continue;
                }
                bool block = x >= foreground;
                bool isSky = !block && x >= skyFrom;
                // A cliff-colour edge at x=65. Foreground has a distinctive, brighter red; pre-atmosphere skybox is near-black.
                float color = isSky ? 0.001f : (x < 65 ? 0.125f : 0.625f + (x - 65) * 0.04f);
                rgb[i * 4] = block ? 32f : color;
                rgb[i * 4 + 1] = rgb[i * 4 + 2] = color;
                depth[i] = block ? 0.1f : (isSky ? 0.0f : 0.005f); // 1 m occluder vs. 20 m terrain vs. sky
            }
            using (var color = ImmutableTexture(device, width, height, SharpDX.DXGI.Format.R32G32B32A32_Float, rgb, width * 16))
            using (var depths = ImmutableTexture(device, width, height, SharpDX.DXGI.Format.R32_Float, depth, width * 4))
            using (var colorView = new ShaderResourceView(device, color))
            using (var depthView = new ShaderResourceView(device, depths))
                return draw(depthView, copy ? colorView : null);
        }
        try
        {
            var clear = Run(width);
            var half = Run(67);
            var center = Run(65);
            var skyEdge = Run(width, true, 65);
            var unbound = Run(width, false);
            var ramp = Run(width, true, width, true);
            float left = Channel(clear, 0, 1), right = Channel(clear, 1, 1);
            // Cauchy water dispersion: n_blue > n_red so blue shifts further right than green, and red less than green.
            bool moving = left < 0.2f && right > 0.65f && Channel(clear, 1, 2) > right && right > Channel(clear, 1, 0)
                && Channel(clear, 2, 1) < right && Channel(clear, 2, 1) > 0.65f;
            float halfR = Channel(half, 1, 0), centerR = Channel(center, 1, 0);
            bool guarded = halfR > 0.2f && halfR < 0.68f && centerR == 0.125f && Channel(center, 1, 3) == 1f;
            bool skyClean = Channel(skyEdge, 5, 3) == 0f && Channel(skyEdge, 5, 0) == 0f;
            float mixR = Channel(skyEdge, 6, 0), mixW = Channel(skyEdge, 6, 3);
            bool mixedSil = mixW > 0.05f && mixW < 0.95f && Math.Abs(mixR - 0.125f) < 0.002f;
            float u0 = 64.5f / width, v0 = 8.5f / height;
            float du = Channel(ramp, 7, 0) - u0, dv = Channel(ramp, 7, 1) - v0;
            float trU = Channel(ramp, 7, 2), trV = Channel(ramp, 7, 3);
            bool snellParity = trU > 0f && trV > 0f && du > 0.01f && dv > 0.01f && Math.Abs(du - dv) < 0.003f;
            bool copiedPixel = Channel(clear, 4, 3) == 1f && !float.IsNaN(Channel(clear, 4, 0)) && Channel(clear, 4, 0) > 0f;
            bool tir = Channel(clear, 3, 3) == 1f && Channel(unbound, 3, 3) == 1f
                && Channel(clear, 3, 0) == Channel(unbound, 3, 0) && Channel(unbound, 4, 3) < 0.95f;
            bool ok = moving && guarded && skyClean && mixedSil && snellParity && copiedPixel && tir;
            Console.WriteLine((ok ? "PASS" : "FAIL")
                + $" underside refraction wave={left:F4}/{right:F4} (r={Channel(clear, 1, 0):F4} b={Channel(clear, 1, 2):F4}),"
                + $" guarded half/centre={halfR:F4}/{centerR:F4}, skyW={Channel(skyEdge, 5, 3):F3},"
                + $" mix={mixR:F4}/w={mixW:F3}, snellParity du/dv={du:F4}/{dv:F4},"
                + $" copiedA={Channel(clear, 4, 3):F2}, TIR bound/unbound={Channel(clear, 3, 3):F4}/{Channel(unbound, 3, 3):F4}, unbound inside={Channel(unbound, 4, 3):F4}");
            return ok;
        }
        finally { draw(originalDepth, originalScene); }
    }

    static PixelShader MakeAtmosphereFixture(Device device)
    {
        string root = Wave15ShaderChecks.GameShaderRoot();
        string fog, patched = Wave15ShaderChecks.Atmosphere(root, out fog);
        // Execute the exact patched entry point. Provide an HDR atmosphere source and controlled G-buffer
        // samples instead of involving Keen's unrelated transmittance LUTs in this gate test.
        string source = @"
struct FogSettings { float3 color; float density, mult, sky, atmo; };
struct LightSettings { float3 directionalLightVec; };
struct Frame { FogSettings Fog; LightSettings Light; };
static Frame frame_;
float3 world_to_view(float3 p) { return p; }
float3 get_camera_position() { return 0; }
float2 screen_to_uv(float2 p) { return p; }
float3 compute_screen_ray(float2 uv) { return float3(0,1,0); }
float3 view_to_world(float3 v) { return v; }
float compute_depth(float z) { return 100000; }
struct SurfaceInterface { float3 V, position; float depth, native_depth; };
SurfaceInterface read_gbuffer(float2 pixel)
{
    int i = (int)pixel.x;
    bool room = i == 1 || i == 4 || i == 7;
    frame_.Fog.color = float3(0.01, 0.08, 0.15);
    frame_.Fog.density = i == 8 ? 0.0 : room ? ROOM_DENSITY : WATER_DENSITY;
    frame_.Fog.mult = DEPTH_ENCODING;
    frame_.Fog.sky = SKY_ENCODING;
    frame_.Fog.atmo = UP_ENCODING;
    float y = i == 2 || i == 6 ? 0.8 : i == 3 || i == 4 ? 0.25 : 0.012;
    float3 ray = float3(sqrt(1.0 - y * y), y, 0);
    SurfaceInterface s;
    s.V = -ray;
    s.depth = 1500;
    s.position = ray * s.depth;
    s.native_depth = i >= 5 && i <= 7 ? 0 : 0.00003;
    return s;
}
float4 ComputeAtmosphere(float3 v, float3 p, float3 l, float d, float z, int steps) { return float4(8, 18, 32, 1); }
#define PASS_COUNT 2
" + fog + "\n" + ExtractFn(patched, "void __pixel_shader(");
        var ic = System.Globalization.CultureInfo.InvariantCulture;
        var macros = new[]
        {
            new ShaderMacro("ROOM_DENSITY", FogShader.FogTag(0.06, room: true).ToString("R", ic)),
            new ShaderMacro("WATER_DENSITY", FogShader.FogTag(0.06).ToString("R", ic)),
            new ShaderMacro("DEPTH_ENCODING", FogShader.EncodeMult(30).ToString("R", ic)),
            new ShaderMacro("SKY_ENCODING", FogShader.EncodeSky(30).ToString("R", ic)),
            new ShaderMacro("UP_ENCODING", FogShader.EncodeAtmo(0, 1, 0).ToString("R", ic))
        };
        using (var compiled = ShaderBytecode.Compile(source, "__pixel_shader", "ps_5_0",
            ShaderFlags.WarningsAreErrors | ShaderFlags.OptimizationLevel3, EffectFlags.None, macros, null, "AtmosphereFixture.hlsl"))
            return new PixelShader(device, compiled);
    }

    static int CheckUnderwaterEnvironmentWarp()
    {
        byte[] vsBytes, psBytes;
        string err;
        if (!UnderwaterEnvironmentPass.CompileForTest(out vsBytes, out psBytes, out err))
        {
            Console.WriteLine("FAIL UnderwaterEnvironment.hlsl /WX compile: " + err);
            return 1;
        }
        const int W = 192, H = 108;
        const float Near = 0.05f;
        float aspect = (float)W / H;
        float fovY = (float)(70.0 * Math.PI / 180.0);
        float m22 = 1f / (float)Math.Tan(fovY * 0.5f);
        float m11 = m22 / aspect;

        using (var device = new Device(DriverType.Warp, DeviceCreationFlags.None))
        using (var vs = new VertexShader(device, vsBytes))
        using (var ps = new PixelShader(device, psBytes))
        using (var cb = new SharpDX.Direct3D11.Buffer(device, new BufferDescription
        {
            SizeInBytes = UnderwaterEnvironmentPass.CbVectors * 16,
            Usage = ResourceUsage.Dynamic,
            BindFlags = BindFlags.ConstantBuffer,
            CpuAccessFlags = CpuAccessFlags.Write
        }))
        using (var samp = new SamplerState(device, new SamplerStateDescription
        {
            Filter = Filter.MinMagMipLinear,
            AddressU = TextureAddressMode.Clamp,
            AddressV = TextureAddressMode.Clamp,
            AddressW = TextureAddressMode.Clamp,
            MaximumLod = float.MaxValue
        }))
        using (var outTex = new Texture2D(device, new Texture2DDescription
        {
            Width = W, Height = H, MipLevels = 1, ArraySize = 1,
            Format = SharpDX.DXGI.Format.R32G32B32A32_Float,
            SampleDescription = new SharpDX.DXGI.SampleDescription(1, 0),
            BindFlags = BindFlags.RenderTarget, Usage = ResourceUsage.Default
        }))
        using (var rtv = new RenderTargetView(device, outTex))
        using (var stage = new Texture2D(device, new Texture2DDescription
        {
            Width = W, Height = H, MipLevels = 1, ArraySize = 1,
            Format = SharpDX.DXGI.Format.R32G32B32A32_Float,
            SampleDescription = new SharpDX.DXGI.SampleDescription(1, 0),
            CpuAccessFlags = CpuAccessFlags.Read, Usage = ResourceUsage.Staging
        }))
        {
            float[] RunPass(float[] sceneRgba, float[] depthRaw, float[] cbFloats,
                ShaderResourceView fft = null, ShaderResourceView room = null)
            {
                var pScene = System.Runtime.InteropServices.GCHandle.Alloc(sceneRgba, System.Runtime.InteropServices.GCHandleType.Pinned);
                var pDepth = System.Runtime.InteropServices.GCHandle.Alloc(depthRaw, System.Runtime.InteropServices.GCHandleType.Pinned);
                try
                {
                    using (var sTex = new Texture2D(device, new Texture2DDescription
                    {
                        Width = W, Height = H, MipLevels = 1, ArraySize = 1,
                        Format = SharpDX.DXGI.Format.R32G32B32A32_Float,
                        SampleDescription = new SharpDX.DXGI.SampleDescription(1, 0),
                        BindFlags = BindFlags.ShaderResource, Usage = ResourceUsage.Immutable
                    }, new DataRectangle(pScene.AddrOfPinnedObject(), W * 16)))
                    using (var sSrv = new ShaderResourceView(device, sTex))
                    using (var dTex = new Texture2D(device, new Texture2DDescription
                    {
                        Width = W, Height = H, MipLevels = 1, ArraySize = 1,
                        Format = SharpDX.DXGI.Format.R32_Float,
                        SampleDescription = new SharpDX.DXGI.SampleDescription(1, 0),
                        BindFlags = BindFlags.ShaderResource, Usage = ResourceUsage.Immutable
                    }, new DataRectangle(pDepth.AddrOfPinnedObject(), W * 4)))
                    using (var dSrv = new ShaderResourceView(device, dTex))
                    {
                        var ctx = device.ImmediateContext;
                        var map = ctx.MapSubresource(cb, 0, MapMode.WriteDiscard, SharpDX.Direct3D11.MapFlags.None);
                        try { System.Runtime.InteropServices.Marshal.Copy(cbFloats, 0, map.DataPointer, cbFloats.Length); }
                        finally { ctx.UnmapSubresource(cb, 0); }

                        ctx.OutputMerger.SetTargets(rtv);
                        ctx.Rasterizer.SetViewport(0, 0, W, H, 0, 1);
                        ctx.InputAssembler.InputLayout = null;
                        ctx.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                        ctx.VertexShader.Set(vs);
                        ctx.PixelShader.Set(ps);
                        ctx.PixelShader.SetShaderResource(1, dSrv);
                        ctx.PixelShader.SetShaderResource(3, sSrv);
                        ctx.PixelShader.SetShaderResource(46, fft);
                        ctx.PixelShader.SetShaderResource(56, room);
                        ctx.PixelShader.SetShaderResource(101, null);
                        ctx.PixelShader.SetShaderResource(102, null);
                        ctx.PixelShader.SetConstantBuffer(13, cb);
                        ctx.PixelShader.SetSampler(12, samp);
                        try { ctx.Draw(3, 0); }
                        finally
                        {
                            ctx.PixelShader.SetShaderResource(1, null);
                            ctx.PixelShader.SetShaderResource(3, null);
                            ctx.PixelShader.SetShaderResource(46, null);
                            ctx.PixelShader.SetShaderResource(56, null);
                            ctx.PixelShader.SetShaderResource(101, null);
                            ctx.PixelShader.SetShaderResource(102, null);
                            ctx.PixelShader.SetConstantBuffer(13, null);
                            ctx.PixelShader.SetSampler(12, null);
                            ctx.OutputMerger.ResetTargets();
                        }
                        ctx.CopyResource(outTex, stage);

                        var res = new float[W * H * 4];
                        var rbox = ctx.MapSubresource(stage, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                        try
                        {
                            for (int y = 0; y < H; y++)
                                System.Runtime.InteropServices.Marshal.Copy(IntPtr.Add(rbox.DataPointer, y * rbox.RowPitch), res, y * W * 4, W * 4);
                        }
                        finally { ctx.UnmapSubresource(stage, 0); }
                        return res;
                    }
                }
                finally { pScene.Free(); pDepth.Free(); }
            }
            Func<float[], float[], float[], float[]> runPass = (scene, depth, constants) => RunPass(scene, depth, constants);

            Action<float[], int, float, float, float, float> put = (buf, vec, x, y, z, w) =>
            {
                int o = vec * 4; buf[o] = x; buf[o + 1] = y; buf[o + 2] = z; buf[o + 3] = w;
            };

            Func<float, float, float, float, bool, float, float[]> makeCb = (depthM, pitchRad, sunY, frameLight, dryRoom, time) =>
            {
                var buf = new float[UnderwaterEnvironmentPass.CbFloatCount];
                float cp = (float)Math.Cos(pitchRad), sp = (float)Math.Sin(pitchRad);
                // Camera basis at origin: right=(1,0,0), up=(0,cp,sp), fwd=(0,sp,-cp), back=-fwd=(0,-sp,cp)
                float rx = 1f, ry = 0f, rz = 0f;
                float ux = 0f, uy = cp, uz = sp;
                float fx = 0f, fy = sp, fz = -cp;
                // Row-vector View * Proj: view transforms p into (dot(p,right), dot(p,up), dot(p,-fwd))
                // Proj (RH infinite complementary): x'=m11*vx, y'=m22*vy, z'=Near, w'=-vz=dot(p,fwd)
                // So col0=(m11*right,0), col1=(m22*up,0), col2=(0,0,0,Near), col3=(fwd,0)
                put(buf, 0, rx, ry, rz, 1f / m11);
                put(buf, 1, ux, uy, uz, 1f / m22);
                put(buf, 2, fx, fy, fz, 0f);
                put(buf, 3, 0f, 0f, Near, time);
                put(buf, 4, m11 * rx, m11 * ry, m11 * rz, 0f);
                put(buf, 5, m22 * ux, m22 * uy, m22 * uz, 0f);
                put(buf, 6, 0f, 0f, 0f, Near);
                put(buf, 7, fx, fy, fz, 0f);
                put(buf, 8, W, H, 1f / W, 1f / H);
                put(buf, 9, 0f, 1f, 0f, depthM);
                float sx = -0.42f, sy = sunY, sz = -0.35f;
                float sLen = (float)Math.Sqrt(sx * sx + sy * sy + sz * sz);
                sx /= sLen; sy /= sLen; sz /= sLen;
                put(buf, 10, sx, sy, sz, 0.12f);
                put(buf, 11, 1.0f, 1.02f, 1.05f, 0f);
                put(buf, 12, -sx, -sy, -sz, 0.18f);
                put(buf, 13, 0.42f, 0.085f, 0.042f, 0.099f);
                put(buf, 14, 0.045f, 0.44f, 1.0f, frameLight);
                put(buf, 15, 123.4f, -45.6f, 78.9f, 1f);
                put(buf, 16, 1f, 1f, 1f, 1f);
                put(buf, 17, 0f, 0f, 0f, 1f);
                if (dryRoom)
                {
                    put(buf, 18, -3f, -2f, -3f, 1f);
                    put(buf, 19, 3f, 2f, 3f, 0f);
                    put(buf, 20, 1f, 0f, 0f, 0f);
                    put(buf, 21, 0f, 1f, 0f, 0f);
                    put(buf, 22, 0f, 0f, 1f, 0f);
                }
                put(buf, 35, 0f, 0f, 0f, -1f);
                put(buf, 36, 0f, 0f, 0f, -1f);
                put(buf, 37, 0f, 0f, 0f, -1f);
                put(buf, 38, 0f, 0f, 0f, -1f);
                return buf;
            };

            // Scenario 1: 3P astronaut floating at 6 m depth in open blue water (14 m below surface, matches user screenshot!)
            var s1Scene = new float[W * H * 4];
            var s1Depth = new float[W * H];
            for (int y = 0; y < H; y++)
            {
                float ny = (float)y / H;
                for (int x = 0; x < W; x++)
                {
                    int idx = y * W + x;
                    float dx = (x - W * 0.5f) / (H * 0.09f);
                    float dy = (y - H * 0.62f) / (H * 0.24f);
                    bool astro = (dx * dx + dy * dy) < 1.0f;
                    if (astro)
                    {
                        s1Scene[idx * 4 + 0] = 0.05f; s1Scene[idx * 4 + 1] = 0.12f; s1Scene[idx * 4 + 2] = 0.22f; s1Scene[idx * 4 + 3] = 1f;
                        s1Depth[idx] = Near / 5.5f;
                    }
                    else
                    {
                        float grad = 1f - ny;
                        s1Scene[idx * 4 + 0] = 0.015f; s1Scene[idx * 4 + 1] = 0.08f + 0.06f * grad; s1Scene[idx * 4 + 2] = 0.18f + 0.14f * grad; s1Scene[idx * 4 + 3] = 1f;
                        s1Depth[idx] = 0f; // open ocean background
                    }
                }
            }
            var out1 = runPass(s1Scene, s1Depth, makeCb(14.0f, 0.0f, 0.82f, 0.45f, false, 12.5f));
            bool finite1 = true;
            double sumL = 0, sumL2 = 0;
            int openCount = 0;
            for (int y = 0; y < H; y++)
            {
                for (int x = 0; x < W; x++)
                {
                    int o = (y * W + x) * 4;
                    float r = out1[o], g = out1[o + 1], b = out1[o + 2];
                    if (float.IsNaN(r) || float.IsNaN(g) || float.IsNaN(b) || float.IsInfinity(r) || float.IsInfinity(g) || float.IsInfinity(b))
                        finite1 = false;
                    if (s1Depth[y * W + x] == 0f)
                    {
                        double l = 0.2126 * r + 0.7152 * g + 0.0722 * b;
                        sumL += l; sumL2 += l * l; openCount++;
                    }
                }
            }
            double meanL = sumL / Math.Max(1, openCount);
            double stdL = Math.Sqrt(Math.Max(0, sumL2 / Math.Max(1, openCount) - meanL * meanL));
            // Shadow check: sun is upper-left (-0.42, +0.82), so shadow cone falls to lower-right of astronaut
            double litLeft = 0, shadowRight = 0; int sCnt = 0;
            int dxLo = Math.Max(4, (int)(W * 0.07f)), dxHi = Math.Max(dxLo + 4, (int)(W * 0.15f));
            for (int y = (int)(H * 0.68f); y < (int)(H * 0.88f); y++)
                for (int dx = dxLo; dx < dxHi; dx++)
                {
                    int iL = (y * W + (W / 2 - dx)) * 4;
                    int iR = (y * W + (W / 2 + dx)) * 4;
                    litLeft += 0.2126 * out1[iL] + 0.7152 * out1[iL + 1] + 0.0722 * out1[iL + 2];
                    shadowRight += 0.2126 * out1[iR] + 0.7152 * out1[iR + 1] + 0.0722 * out1[iR + 2];
                    sCnt++;
                }
            litLeft /= Math.Max(1, sCnt);
            shadowRight /= Math.Max(1, sCnt);

            // Export optional visual preview PNG when env var UNDERFX_PREVIEW_PNG is set
            string previewPath = Environment.GetEnvironmentVariable("UNDERFX_PREVIEW_PNG");
            if (!string.IsNullOrEmpty(previewPath))
                WriteToneMappedBmp(previewPath, W, H, out1);

            // Scenario 2: Shallow seabed (4 m deep, looking slightly down) — sunlit left vs dark cave right (isolate pure caustics delta!)
            var s2Scene = new float[W * H * 4];
            var s2Depth = new float[W * H];
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    int idx = y * W + x;
                    bool cave = x > (W * 2) / 3;
                    float baseV = cave ? 0.002f : 0.25f;
                    s2Scene[idx * 4 + 0] = baseV; s2Scene[idx * 4 + 1] = baseV * 1.1f; s2Scene[idx * 4 + 2] = baseV * 0.9f; s2Scene[idx * 4 + 3] = 1f;
                    float dist = 3.5f + 12.0f * (1f - (float)y / H);
                    s2Depth[idx] = Near / dist;
                }
            var cb2On = makeCb(4.5f, -0.45f, 0.88f, 0.55f, false, 8.2f);
            put(cb2On, 16, 0f, 1f, 0f, 0f); // caustics only
            var cb2Off = makeCb(4.5f, -0.45f, 0.88f, 0.55f, false, 8.2f);
            put(cb2Off, 16, 0f, 0f, 0f, 0f); // baseline without caustics
            var out2 = runPass(s2Scene, s2Depth, cb2On);
            var out2Base = runPass(s2Scene, s2Depth, cb2Off);
            double sunlitBoost = 0, caveBoost = 0, chromaSpread = 0; int sunN = 0, caveN = 0;
            for (int y = H / 2; y < H - 10; y++)
                for (int x = 10; x < W - 10; x++)
                {
                    int o = (y * W + x) * 4;
                    double dr = out2[o] - out2Base[o], dg = out2[o + 1] - out2Base[o + 1], db = out2[o + 2] - out2Base[o + 2];
                    double boost = Math.Max(0, 0.2126 * dr + 0.7152 * dg + 0.0722 * db);
                    if (x < W / 3) { sunlitBoost += boost; chromaSpread += Math.Abs(dr - db); sunN++; }
                    else if (x > (W * 2) / 3 + 10) { caveBoost += boost; caveN++; }
                }
            sunlitBoost /= Math.Max(1, sunN);
            caveBoost /= Math.Max(1, caveN);
            chromaSpread /= Math.Max(1, sunN);

            // Scenario 3: Looking up through Snell's window (sky stays bright & unfogged)
            var s3Scene = new float[W * H * 4];
            var s3Depth = new float[W * H];
            for (int i = 0; i < W * H; i++)
            {
                s3Scene[i * 4 + 0] = 0.85f; s3Scene[i * 4 + 1] = 0.92f; s3Scene[i * 4 + 2] = 1.0f; s3Scene[i * 4 + 3] = 1f;
                s3Depth[i] = 0f;
            }
            var out3 = runPass(s3Scene, s3Depth, makeCb(6.0f, 1.35f, 0.85f, 0.50f, false, 5.0f));
            int ctr = (H / 2 * W + W / 2) * 4;
            bool snellClear = out3[ctr] > 0.72f && out3[ctr + 1] > 0.80f && out3[ctr + 2] > 0.88f;

            // Scenario 4: DryRoom interior + waterline <= 0.002 m exact pass-through + midnight dark sanity
            var s4Scene = new float[W * H * 4];
            var s4Depth = new float[W * H];
            for (int i = 0; i < W * H; i++)
            {
                s4Scene[i * 4 + 0] = 0.42f; s4Scene[i * 4 + 1] = 0.31f; s4Scene[i * 4 + 2] = 0.19f; s4Scene[i * 4 + 3] = 1f;
                s4Depth[i] = Near / 1.5f; // inside 3 m DryRoom box
            }
            var outRoom = runPass(s4Scene, s4Depth, makeCb(10.0f, 0.0f, 0.80f, 0.50f, true, 5.0f));
            var outAir = runPass(s4Scene, s4Depth, makeCb(0.0015f, 0.0f, 0.80f, 0.50f, false, 5.0f));
            float maxRoomErr = 0f, maxAirErr = 0f;
            for (int i = 0; i < W * H * 4; i++)
            {
                maxRoomErr = Math.Max(maxRoomErr, Math.Abs(outRoom[i] - s4Scene[i]));
                maxAirErr = Math.Max(maxAirErr, Math.Abs(outAir[i] - s4Scene[i]));
            }
            var outNight = runPass(s1Scene, s1Depth, makeCb(14.0f, 0.0f, -0.50f, 0.02f, false, 12.5f));
            double nightMean = 0;
            for (int i = 0; i < W * H; i++)
                nightMean += 0.2126 * outNight[i * 4] + 0.7152 * outNight[i * 4 + 1] + 0.0722 * outNight[i * 4 + 2];
            nightMean /= (W * H);

            // One view contains a near bulkhead, the dry upper window and the submerged lower window.
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                    s4Depth[y * W + x] = x < W / 4 ? Near / 1.5f : Near / 24f;
            var windowCb = makeCb(-1.2f, 0f, 0.80f, 0.50f, true, 5.0f);
            var windowLit = runPass(s4Scene, s4Depth, windowCb);
            windowCb[16 * 4] = 0f;
            var windowNoRays = runPass(s4Scene, s4Depth, windowCb);
            var justAbove = runPass(s4Scene, s4Depth, makeCb(-0.05f, 0f, 0.80f, 0.50f, true, 5.0f));
            var justBelow = runPass(s4Scene, s4Depth, makeCb(+0.05f, 0f, 0.80f, 0.50f, true, 5.0f));
            float Diff(float[] a, float[] b, int o)
            {
                return Math.Max(Math.Abs(a[o] - b[o]), Math.Max(Math.Abs(a[o + 1] - b[o + 1]), Math.Abs(a[o + 2] - b[o + 2])));
            }
            int dry = (H / 8 * W + W / 2) * 4, wet = ((H - 5) * W + W / 2) * 4;
            float interiorErr = 0f, wetFog = Diff(windowNoRays, s4Scene, wet), rayBoost = 0f;
            int nonFinite = 0;
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    int o = (y * W + x) * 4;
                    if (x < W / 4) for (int c = 0; c < 4; c++)
                        interiorErr = Math.Max(interiorErr, Math.Abs(windowLit[o + c] - s4Scene[o + c]));
                    if (y > H * 5 / 6 && x >= W / 4)
                        rayBoost = Math.Max(rayBoost, windowLit[o + 2] - windowNoRays[o + 2]);
                    for (int c = 0; c < 4; c++)
                        if (float.IsNaN(windowLit[o + c]) || float.IsInfinity(windowLit[o + c])) nonFinite++;
                }
            float dryErr = Math.Max(Diff(windowLit, s4Scene, dry), Math.Abs(windowLit[dry + 3] - s4Scene[dry + 3]));
            float crossing = Diff(justAbove, justBelow, wet);

            // Complementary depth for a 1500 m terrain plane, seen just above horizontal but still
            // below the 20 m water plane. Only the incoming HDR radiance changes between draws.
            var farDepth = new float[W * H];
            var farHdr = new float[W * H * 4];
            var farBlack = new float[W * H * 4];
            for (int i = 0; i < farDepth.Length; i++)
            {
                farDepth[i] = Near / 1500f;
                farHdr[i * 4] = 8f;
                farHdr[i * 4 + 1] = 18f;
                farHdr[i * 4 + 2] = 32f;
                farHdr[i * 4 + 3] = farBlack[i * 4 + 3] = 1f;
            }
            var farCb = makeCb(20f, 0.0165f, 0.8f, 0.5f, false, 5f);
            float openBleed = Diff(runPass(farHdr, farDepth, farCb), runPass(farBlack, farDepth, farCb), ctr);
            farCb = makeCb(20f, 0.0165f, 0.8f, 0.5f, true, 5f);
            float roomBleed = Diff(runPass(farHdr, farDepth, farCb), runPass(farBlack, farDepth, farCb), ctr);
            bool noFarBleed = openBleed == 0f && roomBleed == 0f;
            Console.WriteLine((noFarBleed ? "PASS" : "FAIL") + $" 1500 m submerged HDR bleed swim/room={openBleed:G6}/{roomBleed:G6}");

            // Both A.z cascades together lift the exit into water; either alone is too small.
            // A.x has the opposite sign, and the two temporal bands deliberately differ.
            var fftData = new float[512 * 512 * 4];
            for (int pair = 0; pair < 2; pair++)
                for (int cascade = 0; cascade < 2; cascade++)
                    for (int y = 0; y < 128; y++)
                        for (int x = 0; x < 128; x++)
                        {
                            int o = (((pair * 256 + y) * 512) + cascade * 128 + x) * 4;
                            fftData[o + 2] = (x - 16) * (pair == 0 ? 0.045f : 0.075f);
                            fftData[o] = -fftData[o + 2];
                        }
            float fftDelta;
            using (var fftTex = ImmutableTexture(device, 512, 512, SharpDX.DXGI.Format.R32G32B32A32_Float, fftData, 512 * 16))
            using (var fftSrv = new ShaderResourceView(device, fftTex))
            {
                put(windowCb, 17, 1f, 0f, 0f, 1f);
                put(windowCb, 23, 4f, 4f, 32f, 1f);
                put(windowCb, 24, 4f, 4f, 32f, 1f);
                put(windowCb, 26, 0.5f, 0.95f, 0f, 0.25f);
                put(windowCb, 27, 0f, 0f, -1f, 0f);
                put(windowCb, 28, 1f, 0f, 0f, 0f);
                var fftWindow = RunPass(s4Scene, s4Depth, windowCb, fftSrv);
                fftDelta = Diff(fftWindow, windowNoRays, ctr);
            }
            // An L-shaped room can have a bounding box past the terrain in this direction.
            // The actual air cell ends at the pane, so the terrain must still fog.
            var roomData = new byte[16 * 16];
            Write4(roomData, 0, 1, 1, 0, 0);
            Write4(roomData, 8, 0, 0, 0, 0.25f);
            Write4(roomData, 9, 1, 0, 0, 0);
            Write4(roomData, 10, 0, 1, 0, 0);
            Write4(roomData, 11, 0, 0, 1, 0);
            Write4(roomData, 14, 15, 1, 0, 0);
            float exactDiff, boxDiff;
            var exactCb = makeCb(-1.2f, 0f, 0.80f, 0.50f, true, 5.0f);
            put(exactCb, 18, -30f, -30f, -30f, 1f);
            put(exactCb, 19, 30f, 30f, 30f, 0f);
            boxDiff = Diff(runPass(s4Scene, s4Depth, exactCb), s4Scene, wet);
            exactCb[19 * 4 + 3] = 1f;
            var roomPin = System.Runtime.InteropServices.GCHandle.Alloc(roomData, System.Runtime.InteropServices.GCHandleType.Pinned);
            try
            {
                using (var stream = new DataStream(roomPin.AddrOfPinnedObject(), roomData.Length, true, false))
                using (var roomBuffer = new SharpDX.Direct3D11.Buffer(device, stream, new BufferDescription
                {
                    SizeInBytes = roomData.Length, BindFlags = BindFlags.ShaderResource, Usage = ResourceUsage.Immutable,
                    OptionFlags = ResourceOptionFlags.BufferStructured, StructureByteStride = 16
                }))
                using (var roomSrv = new ShaderResourceView(device, roomBuffer))
                    exactDiff = Diff(RunPass(s4Scene, s4Depth, exactCb, room: roomSrv), s4Scene, wet);
            }
            finally { roomPin.Free(); }

            bool crossed = interiorErr == 0f && dryErr == 0f && wetFog > 0.15f && rayBoost > 0.001f
                && windowNoRays[wet + 2] > windowNoRays[wet] && windowNoRays[wet + 1] > windowNoRays[wet]
                && crossing < 0.03f && Diff(windowNoRays, s4Scene, ctr) == 0f && fftDelta > 0.15f && nonFinite == 0
                && boxDiff == 0f && exactDiff > 0.15f;
            Console.WriteLine((crossed ? "PASS" : "FAIL") + $" DryRoom eye=-1.2 m: interior={interiorErr:F6} dry={dryErr:F6} fog={wetFog:F4} shafts={rayBoost:F4} crossing={crossing:F4} FFT={fftDelta:F4} box/exact={boxDiff:F4}/{exactDiff:F4} NaN/Inf={nonFinite}");

            bool ok = crossed && noFarBleed && finite1 && stdL > 0.025 && meanL > 0.05 && meanL < 1.5
                && litLeft > shadowRight * 1.03
                && sunlitBoost > 0.010 && sunlitBoost > caveBoost * 3.0 && chromaSpread > 0.005
                && snellClear
                && maxRoomErr < 1e-6f && maxAirErr < 1e-6f
                && nightMean > 0.002 && nightMean < 0.05;

            Console.WriteLine((ok ? "PASS" : "FAIL")
                + " UnderwaterEnvironment WARP: finite=" + finite1
                + " openMean=" + meanL.ToString("0.000") + " std=" + stdL.ToString("0.000")
                + " litL/shadR=" + litLeft.ToString("0.000") + "/" + shadowRight.ToString("0.000")
                + " caustics(sun/cave/chroma)=" + sunlitBoost.ToString("0.000") + "/" + caveBoost.ToString("0.000") + "/" + chromaSpread.ToString("0.000")
                + " snell=" + snellClear + " roomErr=" + maxRoomErr.ToString("0.0e0") + " airErr=" + maxAirErr.ToString("0.0e0")
                + " nightMean=" + nightMean.ToString("0.000"));
            return ok ? 0 : 1;
        }
    }

    static int CheckUnderwaterV5Warp()
    {
        Console.WriteLine("--- v0.2.6 underwater V5 WARP ---");
        const int W = 64, H = 48;
        const float Near = 0.1f;
        float m11 = 1.3f, m22 = 1.3f * W / H;

        byte[] vsBytes, psBytes; string err;
        if (!UnderwaterEnvironmentPass.CompileForTest(out vsBytes, out psBytes, out err))
        {
            Console.WriteLine("FAIL v5 compile: " + err);
            return 1;
        }

        using (var device = new Device(DriverType.Warp, DeviceCreationFlags.None))
        using (var vs = new VertexShader(device, vsBytes))
        using (var psV5 = new PixelShader(device, psBytes))
        using (var cbBuf = new SharpDX.Direct3D11.Buffer(device, new BufferDescription
        {
            SizeInBytes = UnderwaterEnvironmentPass.CbFloatCount * 4,
            Usage = ResourceUsage.Dynamic,
            BindFlags = BindFlags.ConstantBuffer,
            CpuAccessFlags = CpuAccessFlags.Write
        }))
        using (var samp = new SamplerState(device, new SamplerStateDescription
        {
            Filter = Filter.MinMagMipLinear,
            AddressU = TextureAddressMode.Clamp,
            AddressV = TextureAddressMode.Clamp,
            AddressW = TextureAddressMode.Clamp,
            MaximumLod = float.MaxValue
        }))
        using (var outTex = new Texture2D(device, new Texture2DDescription
        {
            Width = W, Height = H, MipLevels = 1, ArraySize = 1,
            Format = SharpDX.DXGI.Format.R32G32B32A32_Float,
            SampleDescription = new SharpDX.DXGI.SampleDescription(1, 0),
            BindFlags = BindFlags.RenderTarget, Usage = ResourceUsage.Default
        }))
        using (var rtv = new RenderTargetView(device, outTex))
        using (var stageTex = new Texture2D(device, new Texture2DDescription
        {
            Width = W, Height = H, MipLevels = 1, ArraySize = 1,
            Format = SharpDX.DXGI.Format.R32G32B32A32_Float,
            SampleDescription = new SharpDX.DXGI.SampleDescription(1, 0),
            CpuAccessFlags = CpuAccessFlags.Read, Usage = ResourceUsage.Staging
        }))
        {
            Action<float[], int, float, float, float, float> put = (buf, vec, x, y, z, w) =>
            { int o = vec * 4; buf[o] = x; buf[o + 1] = y; buf[o + 2] = z; buf[o + 3] = w; };

            Func<float, float, float, float, bool, float, float[]> makeCb = (depthM, pitchRad, sunY, frameLight, dryRoom, time) =>
            {
                var buf = new float[UnderwaterEnvironmentPass.CbFloatCount];
                float cp = (float)Math.Cos(pitchRad), sp = (float)Math.Sin(pitchRad);
                put(buf, 0, 1f, 0f, 0f, 1f / m11);
                put(buf, 1, 0f, cp, sp, 1f / m22);
                put(buf, 2, 0f, sp, -cp, 0f);
                put(buf, 3, 0f, 0f, Near, time);
                put(buf, 4, m11, 0f, 0f, 0f);
                put(buf, 5, 0f, m22 * cp, m22 * sp, 0f);
                put(buf, 6, 0f, 0f, 0f, Near);
                put(buf, 7, 0f, sp, -cp, 0f);
                put(buf, 8, W, H, 1f / W, 1f / H);
                put(buf, 9, 0f, 1f, 0f, depthM);
                float sx = -0.42f, sy = sunY, sz = -0.35f;
                float sLen = (float)Math.Sqrt(sx * sx + sy * sy + sz * sz);
                sx /= sLen; sy /= sLen; sz /= sLen;
                put(buf, 10, sx, sy, sz, 0.12f);
                put(buf, 11, 1.0f, 1.02f, 1.05f, 0f);
                put(buf, 12, -sx, -sy, -sz, 0.18f);
                put(buf, 13, 0.42f, 0.085f, 0.042f, 0.099f);
                put(buf, 14, 0.045f, 0.44f, 1.0f, frameLight);
                put(buf, 15, 123.4f, -45.6f, 78.9f, 1f);
                put(buf, 16, 1f, 1f, 1f, 1f);
                put(buf, 17, 0f, 0f, 0f, 1f);
                if (dryRoom) { put(buf, 18, -3f, -2f, -3f, 1f); put(buf, 19, 3f, 2f, 3f, 0f); put(buf, 20, 1f, 0f, 0f, 0f); put(buf, 21, 0f, 1f, 0f, 0f); put(buf, 22, 0f, 0f, 1f, 0f); }
                put(buf, 35, 0f, 0f, 0f, -1f);
                put(buf, 36, 0f, 0f, 0f, -1f);
                put(buf, 37, 0f, 0f, 0f, -1f);
                put(buf, 38, 0f, 0f, 0f, -1f);
                return buf;
            };

            Func<PixelShader, float[], float[], float[], float[]> runPass = (pShader, sceneRgba, depthRaw, cbFloats) =>
            {
                var pScene = System.Runtime.InteropServices.GCHandle.Alloc(sceneRgba, System.Runtime.InteropServices.GCHandleType.Pinned);
                var pDepth = System.Runtime.InteropServices.GCHandle.Alloc(depthRaw, System.Runtime.InteropServices.GCHandleType.Pinned);
                try
                {
                    using (var sTex = new Texture2D(device, new Texture2DDescription { Width = W, Height = H, MipLevels = 1, ArraySize = 1, Format = SharpDX.DXGI.Format.R32G32B32A32_Float, SampleDescription = new SharpDX.DXGI.SampleDescription(1, 0), BindFlags = BindFlags.ShaderResource, Usage = ResourceUsage.Immutable }, new DataRectangle(pScene.AddrOfPinnedObject(), W * 16)))
                    using (var sSrv = new ShaderResourceView(device, sTex))
                    using (var dTex = new Texture2D(device, new Texture2DDescription { Width = W, Height = H, MipLevels = 1, ArraySize = 1, Format = SharpDX.DXGI.Format.R32_Float, SampleDescription = new SharpDX.DXGI.SampleDescription(1, 0), BindFlags = BindFlags.ShaderResource, Usage = ResourceUsage.Immutable }, new DataRectangle(pDepth.AddrOfPinnedObject(), W * 4)))
                    using (var dSrv = new ShaderResourceView(device, dTex))
                    {
                        var ctx = device.ImmediateContext;
                        var map = ctx.MapSubresource(cbBuf, 0, MapMode.WriteDiscard, SharpDX.Direct3D11.MapFlags.None);
                        try { System.Runtime.InteropServices.Marshal.Copy(cbFloats, 0, map.DataPointer, cbFloats.Length); }
                        finally { ctx.UnmapSubresource(cbBuf, 0); }
                        ctx.OutputMerger.SetTargets(rtv);
                        ctx.Rasterizer.SetViewport(0, 0, W, H, 0, 1);
                        ctx.InputAssembler.InputLayout = null;
                        ctx.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                        ctx.VertexShader.Set(vs);
                        ctx.PixelShader.Set(pShader);
                        ctx.PixelShader.SetShaderResource(1, dSrv);
                        ctx.PixelShader.SetShaderResource(3, sSrv);
                        ctx.PixelShader.SetConstantBuffer(13, cbBuf);
                        ctx.PixelShader.SetSampler(12, samp);
                        try { ctx.Draw(3, 0); }
                        finally { ctx.PixelShader.SetShaderResource(1, null); ctx.PixelShader.SetShaderResource(3, null); ctx.PixelShader.SetConstantBuffer(13, null); ctx.PixelShader.SetSampler(12, null); ctx.OutputMerger.ResetTargets(); }
                        ctx.CopyResource(outTex, stageTex);
                        var res = new float[W * H * 4];
                        var rbox = ctx.MapSubresource(stageTex, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                        try { for (int y = 0; y < H; y++) System.Runtime.InteropServices.Marshal.Copy(IntPtr.Add(rbox.DataPointer, y * rbox.RowPitch), res, y * W * 4, W * 4); }
                        finally { ctx.UnmapSubresource(stageTex, 0); }
                        return res;
                    }
                }
                finally { pScene.Free(); pDepth.Free(); }
            };

            // Build ocean scene: open pelagic water above + true horizontal seabed plane at y = -2.2 m below eye (normal = +Y so Voronoi caustics project cleanly)
            var scene = new float[W * H * 4];
            var depth = new float[W * H];
            for (int y = 0; y < H; y++) for (int x = 0; x < W; x++)
            {
                int idx = y * W + x;
                float ny = (y + 0.5f) / H;
                float vy = (1f - 2f * ny) / m22;
                bool seabed = ny > 0.70f && vy < -0.05f;
                if (seabed)
                {
                    float viewZ = 2.2f / (-vy);
                    scene[idx * 4] = 0.10f; scene[idx * 4 + 1] = 0.17f; scene[idx * 4 + 2] = 0.14f; scene[idx * 4 + 3] = 1f;
                    depth[idx] = Near / viewZ;
                }
                else
                {
                    scene[idx * 4] = 0.01f; scene[idx * 4 + 1] = 0.06f; scene[idx * 4 + 2] = 0.14f; scene[idx * 4 + 3] = 1f;
                    depth[idx] = 0f;
                }
            }

            var cb14 = makeCb(14f, 0f, 0.82f, 0.45f, false, 12.5f);
            var outV5 = runPass(psV5, scene, depth, cb14);

            // Check v5 invariants: no NaN/Inf
            bool v5Finite = true;
            for (int i = 0; i < outV5.Length; i++) if (float.IsNaN(outV5[i]) || float.IsInfinity(outV5[i])) { v5Finite = false; break; }

            // DryRoom interior must be untouched (bit-for-bit 0.000000)
            var cbRoom = makeCb(5f, 0f, 0.82f, 0.45f, true, 12.5f);
            var roomScene = new float[W * H * 4];
            var roomDepth = new float[W * H];
            for (int i = 0; i < W * H; i++) { roomScene[i * 4] = 0.5f; roomScene[i * 4 + 1] = 0.5f; roomScene[i * 4 + 2] = 0.5f; roomScene[i * 4 + 3] = 1f; roomDepth[i] = Near / 1.5f; }
            var roomV5 = runPass(psV5, roomScene, roomDepth, cbRoom);
            float maxRoomDelta = 0f;
            for (int i = 0; i < W * H; i++) { float r = roomV5[i * 4], g = roomV5[i * 4 + 1], b = roomV5[i * 4 + 2]; float d = Math.Max(Math.Abs(r - 0.5f), Math.Max(Math.Abs(g - 0.5f), Math.Abs(b - 0.5f))); maxRoomDelta = Math.Max(maxRoomDelta, d); }

            // 1500m far-plane submerged HDR sky-bleed check (bright HDR 32.0 distant submerged terrain must produce exact 0 bleed vs 0.0 control)
            var cbFar = makeCb(10f, -0.05f, 0.82f, 0.45f, false, 12.5f);
            var farSceneDark = new float[W * H * 4];
            var farSceneBright = new float[W * H * 4];
            var farDepth = new float[W * H];
            for (int i = 0; i < W * H; i++)
            {
                farSceneDark[i * 4 + 3] = 1f;
                farSceneBright[i * 4] = 32f; farSceneBright[i * 4 + 1] = 32f; farSceneBright[i * 4 + 2] = 32f; farSceneBright[i * 4 + 3] = 1f;
                farDepth[i] = Near / 1500f;
            }
            var farDarkV5 = runPass(psV5, farSceneDark, farDepth, cbFar);
            var farBrightV5 = runPass(psV5, farSceneBright, farDepth, cbFar);
            bool farFinite = true;
            float maxFarBleed = 0f;
            for (int i = 0; i < W * H; i++)
            {
                int o = i * 4;
                if (float.IsNaN(farBrightV5[o]) || float.IsInfinity(farBrightV5[o]) || float.IsNaN(farBrightV5[o + 1]) || float.IsInfinity(farBrightV5[o + 1]) || float.IsNaN(farBrightV5[o + 2]) || float.IsInfinity(farBrightV5[o + 2])) { farFinite = false; break; }
                // Looking slightly downward (lower half of frame) hits submerged terrain at 1500 m
                if (i >= (W * H) / 2)
                {
                    float d = Math.Max(Math.Abs(farBrightV5[o] - farDarkV5[o]), Math.Max(Math.Abs(farBrightV5[o + 1] - farDarkV5[o + 1]), Math.Abs(farBrightV5[o + 2] - farDarkV5[o + 2])));
                    if (d > maxFarBleed) maxFarBleed = d;
                }
            }

            // Above-waterline DryRoom: upper dry glass looking up at sky must be untouched (0.0), while lower pane looking down into water at 10 m gets active underwater response
            var cbDryUpper = makeCb(-1.2f, 0.0f, 0.82f, 0.45f, true, 12.5f);
            var upperScene = new float[W * H * 4];
            var upperDepth = new float[W * H];
            for (int y = 0; y < H; y++) for (int x = 0; x < W; x++)
            {
                int i = y * W + x;
                upperScene[i * 4] = 0.25f; upperScene[i * 4 + 1] = 0.40f; upperScene[i * 4 + 2] = 0.75f; upperScene[i * 4 + 3] = 1f;
                upperDepth[i] = y < H / 2 ? 0f : Near / 12f;
            }
            var upperV5 = runPass(psV5, upperScene, upperDepth, cbDryUpper);
            float maxDryUpperDelta = 0f, maxWetLowerDelta = 0f;
            for (int y = 0; y < H / 4; y++) for (int x = 0; x < W; x++)
            {
                int o = (y * W + x) * 4;
                float d = Math.Max(Math.Abs(upperV5[o] - 0.25f), Math.Max(Math.Abs(upperV5[o + 1] - 0.40f), Math.Abs(upperV5[o + 2] - 0.75f)));
                if (d > maxDryUpperDelta) maxDryUpperDelta = d;
            }
            for (int y = (3 * H) / 4; y < H; y++) for (int x = 0; x < W; x++)
            {
                int o = (y * W + x) * 4;
                float d = Math.Max(Math.Abs(upperV5[o] - 0.25f), Math.Max(Math.Abs(upperV5[o + 1] - 0.40f), Math.Abs(upperV5[o + 2] - 0.75f)));
                if (d > maxWetLowerDelta) maxWetLowerDelta = d;
            }

            // Snow on vs off: v5 with SnowScale=1 must produce measurable motes vs SnowScale=0
            var cbNoSnow = makeCb(14f, 0f, 0.82f, 0.45f, false, 12.5f);
            cbNoSnow[16 * 4 + 2] = 0f; // Controls.z = snow = 0
            var v5NoSnow = runPass(psV5, scene, depth, cbNoSnow);
            double snowDiff = 0;
            for (int i = 0; i < W * H; i++) { float d = Math.Abs(outV5[i * 4 + 1] - v5NoSnow[i * 4 + 1]); snowDiff += d; }
            snowDiff /= (W * H);

            // Isolated caustic delta: compare CausticsScale=1 vs CausticsScale=0 (with SnowScale=0) on lit seabed
            var cbNoCaust = makeCb(14f, 0f, 0.82f, 0.45f, false, 12.5f);
            cbNoCaust[16 * 4 + 1] = 0f; // Controls.y = caustics = 0
            cbNoCaust[16 * 4 + 2] = 0f; // Controls.z = snow = 0
            var v5NoCaust = runPass(psV5, scene, depth, cbNoCaust);
            double v5SeabedLum = 0, v5CaustDelta = 0; int seabedCount = 0;
            for (int y = (int)(H * 0.72f); y < H; y++) for (int x = 0; x < W; x++)
            {
                int o = (y * W + x) * 4;
                v5SeabedLum += 0.2126 * outV5[o] + 0.7152 * outV5[o + 1] + 0.0722 * outV5[o + 2];
                v5CaustDelta += Math.Abs(v5NoSnow[o + 1] - v5NoCaust[o + 1]);
                seabedCount++;
            }
            v5SeabedLum /= Math.Max(1, seabedCount);
            v5CaustDelta /= Math.Max(1, seabedCount);

            // Looking-up Snell ring chromatic sheen check (3.0 m depth, +0.75 rad upward pitch, SnowScale=0)
            var cbSnell = makeCb(3.0f, 0.75f, 0.88f, 0.55f, false, 12.5f);
            cbSnell[16 * 4 + 2] = 0f;
            var snellScene = new float[W * H * 4];
            var snellDepth = new float[W * H];
            for (int i = 0; i < W * H; i++) { snellScene[i * 4] = 0.02f; snellScene[i * 4 + 1] = 0.08f; snellScene[i * 4 + 2] = 0.16f; snellScene[i * 4 + 3] = 1f; snellDepth[i] = 0f; }
            var snellV5 = runPass(psV5, snellScene, snellDepth, cbSnell);
            bool snellFinite = true;
            double snellDiff = 0;
            for (int i = 0; i < W * H; i++)
            {
                int o = i * 4;
                if (float.IsNaN(snellV5[o]) || float.IsInfinity(snellV5[o]) || float.IsNaN(snellV5[o + 1]) || float.IsInfinity(snellV5[o + 1]) || float.IsNaN(snellV5[o + 2]) || float.IsInfinity(snellV5[o + 2])) { snellFinite = false; break; }
                snellDiff += Math.Abs(snellV5[o] - 0.02f) + Math.Abs(snellV5[o + 1] - 0.08f) + Math.Abs(snellV5[o + 2] - 0.16f);
            }
            snellDiff /= (W * H);

            // Peak/mean luminance sanity (not white-clipped)
            double v5PeakLum = 0, v5MeanLum = 0;
            for (int i = 0; i < W * H; i++) { double l = 0.2126 * outV5[i * 4] + 0.7152 * outV5[i * 4 + 1] + 0.0722 * outV5[i * 4 + 2]; v5MeanLum += l; v5PeakLum = Math.Max(v5PeakLum, l); }
            v5MeanLum /= (W * H);

            // Write preview BMPs if TIDEWRIGHT_PREVIEW_DIR is set
            string previewDir = Environment.GetEnvironmentVariable("TIDEWRIGHT_PREVIEW_DIR");
            if (!string.IsNullOrEmpty(previewDir) && Directory.Exists(previewDir))
            {
                WriteToneMappedBmp(Path.Combine(previewDir, "underfx_v5_preview.bmp"), W, H, outV5);
                WriteToneMappedBmp(Path.Combine(previewDir, "snell_v5_preview.bmp"), W, H, snellV5);
                Console.WriteLine("  wrote preview BMPs to " + previewDir);
            }

            var sky = new float[W * H * 4];
            var skyDepth = new float[W * H];
            for (int i = 0; i < W * H; i++) { sky[i * 4] = 0.02f; sky[i * 4 + 1] = 0.08f; sky[i * 4 + 2] = 0.16f; sky[i * 4 + 3] = 1f; skyDepth[i] = 0f; }
            float pitchTir = (float)Math.Asin(0.25);
            float pitchSnellWin = (float)Math.Asin(0.85);
            float spTir = (float)Math.Sin(pitchTir), cpTir = (float)Math.Cos(pitchTir);
            float spSn = (float)Math.Sin(pitchSnellWin), cpSn = (float)Math.Cos(pitchSnellWin);
            float distB = 1.15f;
            var cbTirOff = makeCb(8f, pitchTir, 0.82f, 0.45f, false, 12.5f);
            cbTirOff[16 * 4 + 2] = 0f;
            var cbTirOn = (float[])cbTirOff.Clone();
            cbTirOn[35 * 4] = 0f; cbTirOn[35 * 4 + 1] = spTir * distB; cbTirOn[35 * 4 + 2] = -cpTir * distB; cbTirOn[35 * 4 + 3] = 0.45f;
            var tirOff = runPass(psV5, sky, skyDepth, cbTirOff);
            var tirOn = runPass(psV5, sky, skyDepth, cbTirOn);
            double tirOffPeak = 0, tirOnPeak = 0;
            for (int i = 0; i < W * H; i++)
            {
                double la = 0.2126 * tirOff[i * 4] + 0.7152 * tirOff[i * 4 + 1] + 0.0722 * tirOff[i * 4 + 2];
                double lb = 0.2126 * tirOn[i * 4] + 0.7152 * tirOn[i * 4 + 1] + 0.0722 * tirOn[i * 4 + 2];
                if (la > tirOffPeak) tirOffPeak = la;
                if (lb > tirOnPeak) tirOnPeak = lb;
            }
            bool bubbleTir = tirOnPeak > tirOffPeak * 1.08 + 0.004;
            var cbSnOff = makeCb(8f, pitchSnellWin, 0.82f, 0.45f, false, 12.5f);
            cbSnOff[16 * 4 + 2] = 0f;
            var cbSnOn = (float[])cbSnOff.Clone();
            cbSnOn[35 * 4] = 0f; cbSnOn[35 * 4 + 1] = spSn * distB; cbSnOn[35 * 4 + 2] = -cpSn * distB; cbSnOn[35 * 4 + 3] = 0.45f;
            var snOff = runPass(psV5, sky, skyDepth, cbSnOff);
            var snOn = runPass(psV5, sky, skyDepth, cbSnOn);
            double snOffPeak = 0, snOnPeak = 0;
            for (int i = 0; i < W * H; i++)
            {
                double la = 0.2126 * snOff[i * 4] + 0.7152 * snOff[i * 4 + 1] + 0.0722 * snOff[i * 4 + 2];
                double lb = 0.2126 * snOn[i * 4] + 0.7152 * snOn[i * 4 + 1] + 0.0722 * snOn[i * 4 + 2];
                if (la > snOffPeak) snOffPeak = la;
                if (lb > snOnPeak) snOnPeak = lb;
            }
            bool bubbleSnell = snOnPeak > snOffPeak * 1.08 + 0.004;
            var occDepth = new float[W * H];
            for (int i = 0; i < W * H; i++) occDepth[i] = Near / 0.35f;
            var occOff = runPass(psV5, sky, occDepth, cbTirOff);
            var occOn = runPass(psV5, sky, occDepth, cbTirOn);
            float occDelta = 0f;
            for (int i = 0; i < W * H; i++)
            {
                float d = Math.Max(Math.Abs(occOn[i * 4] - occOff[i * 4]), Math.Max(Math.Abs(occOn[i * 4 + 1] - occOff[i * 4 + 1]), Math.Abs(occOn[i * 4 + 2] - occOff[i * 4 + 2])));
                if (d > occDelta) occDelta = d;
            }
            bool bubbleOcc = occDelta < 0.002f;
            var cbInactive = (float[])cbTirOff.Clone();
            cbInactive[35 * 4] = 0f; cbInactive[35 * 4 + 1] = spTir * distB; cbInactive[35 * 4 + 2] = -cpTir * distB; cbInactive[35 * 4 + 3] = -1f;
            var inactive = runPass(psV5, sky, skyDepth, cbInactive);
            float inactiveDelta = 0f;
            for (int i = 0; i < W * H; i++)
            {
                float d = Math.Max(Math.Abs(inactive[i * 4] - tirOff[i * 4]), Math.Max(Math.Abs(inactive[i * 4 + 1] - tirOff[i * 4 + 1]), Math.Abs(inactive[i * 4 + 2] - tirOff[i * 4 + 2])));
                if (d > inactiveDelta) inactiveDelta = d;
            }
            bool bubbleOff = inactiveDelta < 1e-6f;


            // v0.2.8 submerged bank: true 33-deg sloping rock bank p.y = 0.65*(-p.z) - 1.5 (normal faces +Y/+Z toward sun & camera)
            // rising from depth z=2.5 m up to z=0.45 m below the waterline at waterPlane=3.0 m.
            // Old heightTol=2.2 m misclassified z in [0.45, 2.2] as isUnderside (bankCaust==0); v0.2.8 tight tolerance keeps caustics crisp!
            var cbBank = makeCb(3.0f, 0.25f, 0.82f, 0.45f, false, 12.5f);
            var bankScene = new float[W * H * 4];
            var bankDepth = new float[W * H];
            float cpBank = (float)Math.Cos(0.25), spBank = (float)Math.Sin(0.25);
            int rowShallow = -1, rowMid15 = -1, rowMid04 = -1;
            for (int y = 0; y < H; y++) for (int x = 0; x < W; x++)
            {
                int idx = y * W + x;
                float ny = (y + 0.5f) / H;
                float vyView = (1f - 2f * ny) / m22;
                float wrY = spBank + cpBank * vyView;
                float wrZ = -cpBank + spBank * vyView;
                float denom = -0.65f * wrZ - wrY;
                float viewZ = denom > 0.05f ? (1.5f / denom) : -1f;
                float hitY = viewZ > 0f ? (wrY * viewZ) : 999f;
                float zDepth = 3.0f - hitY;
                if (viewZ > 0.3f && zDepth >= 0.45f && zDepth <= 3.5f)
                {
                    bankScene[idx * 4] = 0.14f; bankScene[idx * 4 + 1] = 0.20f; bankScene[idx * 4 + 2] = 0.17f; bankScene[idx * 4 + 3] = 1f;
                    bankDepth[idx] = Near / viewZ;
                    if (x == W / 2)
                    {
                        if (rowShallow < 0 && zDepth >= 0.45f && zDepth <= 0.85f) rowShallow = y;
                        if (rowMid15 < 0 && zDepth >= 1.35f && zDepth <= 1.75f) rowMid15 = y;
                        if (rowMid04 < 0 && zDepth >= 2.05f && zDepth <= 2.55f) rowMid04 = y;
                    }
                }
                else
                {
                    bankScene[idx * 4] = 0.02f; bankScene[idx * 4 + 1] = 0.08f; bankScene[idx * 4 + 2] = 0.16f; bankScene[idx * 4 + 3] = 1f;
                    bankDepth[idx] = 0f;
                }
            }
            var bankOut = runPass(psV5, bankScene, bankDepth, cbBank);
            var cbBankNoCaust = (float[])cbBank.Clone();
            cbBankNoCaust[16 * 4 + 1] = 0f;
            cbBankNoCaust[16 * 4 + 2] = 0f;
            var bankNoCaust = runPass(psV5, bankScene, bankDepth, cbBankNoCaust);
            Func<int, double> rowMeanLum = row =>
            {
                if (row < 0 || row >= H) return 0;
                double s = 0;
                for (int x = 0; x < W; x++)
                {
                    int o = (row * W + x) * 4;
                    s += 0.2126 * bankOut[o] + 0.7152 * bankOut[o + 1] + 0.0722 * bankOut[o + 2];
                }
                return s / W;
            };
            Func<int, double> rowCaustDelta = row =>
            {
                if (row < 0 || row >= H) return 0;
                double s = 0;
                for (int x = 0; x < W; x++)
                {
                    int o = (row * W + x) * 4;
                    s += Math.Abs(bankOut[o + 1] - bankNoCaust[o + 1]);
                }
                return s / W;
            };
            double shallowCaust = rowCaustDelta(rowShallow);
            double lum15 = rowMeanLum(rowMid15);
            double lum04 = rowMeanLum(rowMid04);
            bool bankCaustShallow = rowShallow >= 0 && shallowCaust > 0.01;
            bool bankNoFogStep = rowMid15 >= 0 && rowMid04 >= 0 && Math.Abs(lum15 - lum04) < 0.40;
            double skySnellBank = 0;
            int skyRows = Math.Max(1, rowShallow > 0 ? rowShallow : H / 6);
            for (int y = 0; y < skyRows; y++) for (int x = 0; x < W; x++)
            {
                int o = (y * W + x) * 4;
                skySnellBank += Math.Abs(bankOut[o] - 0.02f) + Math.Abs(bankOut[o + 1] - 0.08f) + Math.Abs(bankOut[o + 2] - 0.16f);
            }
            skySnellBank /= Math.Max(1, skyRows * W);
            bool bankSnellSky = skySnellBank > 0.02;

            // v0.2.8 distant FFT trough regression: shallow eye (0.8 m) looking near horizon (elev~0.02) over a -1.2 m
            // distant trough (Flags.x=1, FftMix.y=1) must NEVER collapse surface->0 and return raw un-fogged bright pixels
            // for sky OR misclassify a 5 m submerged rock as isUnderside.
            bool fftTroughSafe = false;
            {
                const int fftAtlasW = 512, fftAtlasH = 512;
                var fftData = new float[fftAtlasW * fftAtlasH * 4];
                // Cascade 0 (x in [0,128), y in [0,128) older and [256,384) newer), span L = 128 m.
                // Put +0.6 m crest near eye (u,v in [0..16] or [112..127]) and -0.6 m trough at 30..64 m away => fftWaveDelta = -1.2 m!
                for (int pair = 0; pair < 2; pair++)
                {
                    int yBase = pair * 256;
                    for (int fy = 0; fy < 128; fy++) for (int fx = 0; fx < 128; fx++)
                    {
                        int dFromEye = Math.Min(fy, 128 - fy);
                        float hVal = dFromEye < 16 ? 0.6f : -0.6f;
                        int off = ((yBase + fy) * fftAtlasW + fx) * 4;
                        fftData[off + 2] = hVal;
                    }
                }
                var pFft = System.Runtime.InteropServices.GCHandle.Alloc(fftData, System.Runtime.InteropServices.GCHandleType.Pinned);
                try
                {
                    using (var fftTex = new Texture2D(device, new Texture2DDescription { Width = fftAtlasW, Height = fftAtlasH, MipLevels = 1, ArraySize = 1, Format = SharpDX.DXGI.Format.R32G32B32A32_Float, SampleDescription = new SharpDX.DXGI.SampleDescription(1, 0), BindFlags = BindFlags.ShaderResource, Usage = ResourceUsage.Immutable }, new DataRectangle(pFft.AddrOfPinnedObject(), fftAtlasW * 16)))
                    using (var fftSrv = new ShaderResourceView(device, fftTex))
                    {
                        var cbTrough = makeCb(0.8f, 0.02f, 0.82f, 0.45f, false, 12.5f);
                        put(cbTrough, 17, 1f, 0f, 0f, 1f); // Flags.x = 1 (FFT live)
                        put(cbTrough, 23, 0f, 0f, 128f, 1f); // Fft0: camPlane=(0,0), L=128 m
                        put(cbTrough, 26, 0f, 1f, 0f, 1f); // FftMix: y=1.0 wave scale
                        put(cbTrough, 27, 1f, 0f, 0f, 0f); // FftE1 = +X
                        put(cbTrough, 28, 0f, 0f, -1f, 0f); // FftE2 = -Z (forward along camera view!)

                        var trScene = new float[W * H * 4];
                        var trDepth = new float[W * H];
                        for (int y = 0; y < H; y++) for (int x = 0; x < W; x++)
                        {
                            int idx = y * W + x;
                            // Bright raw 2.0 scene so any raw un-fogged bypass (path<=0.001) stands out immediately!
                            trScene[idx * 4] = 2.0f; trScene[idx * 4 + 1] = 2.0f; trScene[idx * 4 + 2] = 2.0f; trScene[idx * 4 + 3] = 1f;
                            // Left half = sky (depth=0), right half = 5 m submerged rock slab (depth = Near/5).
                            trDepth[idx] = x < W / 2 ? 0f : (Near / 5.0f);
                        }
                        var pSc = System.Runtime.InteropServices.GCHandle.Alloc(trScene, System.Runtime.InteropServices.GCHandleType.Pinned);
                        var pDp = System.Runtime.InteropServices.GCHandle.Alloc(trDepth, System.Runtime.InteropServices.GCHandleType.Pinned);
                        try
                        {
                            using (var sTex = new Texture2D(device, new Texture2DDescription { Width = W, Height = H, MipLevels = 1, ArraySize = 1, Format = SharpDX.DXGI.Format.R32G32B32A32_Float, SampleDescription = new SharpDX.DXGI.SampleDescription(1, 0), BindFlags = BindFlags.ShaderResource, Usage = ResourceUsage.Immutable }, new DataRectangle(pSc.AddrOfPinnedObject(), W * 16)))
                            using (var sSrv = new ShaderResourceView(device, sTex))
                            using (var dTex = new Texture2D(device, new Texture2DDescription { Width = W, Height = H, MipLevels = 1, ArraySize = 1, Format = SharpDX.DXGI.Format.R32_Float, SampleDescription = new SharpDX.DXGI.SampleDescription(1, 0), BindFlags = BindFlags.ShaderResource, Usage = ResourceUsage.Immutable }, new DataRectangle(pDp.AddrOfPinnedObject(), W * 4)))
                            using (var dSrv = new ShaderResourceView(device, dTex))
                            {
                                var ctx = device.ImmediateContext;
                                var map = ctx.MapSubresource(cbBuf, 0, MapMode.WriteDiscard, SharpDX.Direct3D11.MapFlags.None);
                                try { System.Runtime.InteropServices.Marshal.Copy(cbTrough, 0, map.DataPointer, cbTrough.Length); }
                                finally { ctx.UnmapSubresource(cbBuf, 0); }
                                ctx.OutputMerger.SetTargets(rtv);
                                ctx.Rasterizer.SetViewport(0, 0, W, H, 0, 1);
                                ctx.InputAssembler.InputLayout = null;
                                ctx.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                                ctx.VertexShader.Set(vs);
                                ctx.PixelShader.Set(psV5);
                                ctx.PixelShader.SetShaderResource(1, dSrv);
                                ctx.PixelShader.SetShaderResource(3, sSrv);
                                ctx.PixelShader.SetShaderResource(46, fftSrv);
                                ctx.PixelShader.SetConstantBuffer(13, cbBuf);
                                ctx.PixelShader.SetSampler(12, samp);
                                try { ctx.Draw(3, 0); }
                                finally { ctx.PixelShader.SetShaderResource(1, null); ctx.PixelShader.SetShaderResource(3, null); ctx.PixelShader.SetShaderResource(46, null); ctx.PixelShader.SetConstantBuffer(13, null); ctx.PixelShader.SetSampler(12, null); ctx.OutputMerger.ResetTargets(); }
                                ctx.CopyResource(outTex, stageTex);
                                var trOut = new float[W * H * 4];
                                var rbox = ctx.MapSubresource(stageTex, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                                try { for (int y = 0; y < H; y++) System.Runtime.InteropServices.Marshal.Copy(IntPtr.Add(rbox.DataPointer, y * rbox.RowPitch), trOut, y * W * 4, W * 4); }
                                finally { ctx.UnmapSubresource(stageTex, 0); }
                                // Center row (y = H/2) has elev ~ 0.02: neither sky (left) nor 5 m rock (right) may return raw 2.0 red!
                                int cy = H / 2;
                                float skyRed = trOut[(cy * W + W / 4) * 4];
                                float rockRed = trOut[(cy * W + (3 * W) / 4) * 4];
                                fftTroughSafe = !float.IsNaN(skyRed) && !float.IsNaN(rockRed) && skyRed < 1.2f && rockRed < 1.5f;
                            }
                        }
                        finally { pSc.Free(); pDp.Free(); }
                    }
                }
                finally { pFft.Free(); }
            }

            // v0.2.4: strengthened assertions for mote quality and Snell ring visibility
            // Motes: v5 peak luminance must stay bounded (no clipped/half-cut giant blobs)
            bool moteProfile = v5PeakLum < 40.0 && v5MeanLum > 0.001 && v5MeanLum < 8.0;
            // Snell ring: measurable RGB contrast at critical elevation
            bool snellVisible = snellDiff > 0.025;
            bool ok = v5Finite && farFinite && snellFinite
                && maxRoomDelta < 1e-6f
                && maxDryUpperDelta < 1e-6f
                && maxWetLowerDelta > 1e-3f
                && maxFarBleed == 0f
                && snowDiff > 1e-5
                && v5CaustDelta > 1e-5
                && snellVisible
                && moteProfile
                && bubbleTir && bubbleSnell && bubbleOcc && bubbleOff
                && bankCaustShallow && bankNoFogStep && bankSnellSky
                && fftTroughSafe;
            Console.WriteLine((ok ? "PASS" : "FAIL") + " v5-WARP: finite=" + v5Finite
                + " roomDelta=" + maxRoomDelta.ToString("0.0e0")
                + " dryUpper=" + maxDryUpperDelta.ToString("0.0e0")
                + " wetLower=" + maxWetLowerDelta.ToString("0.0e0")
                + " farBleed=" + maxFarBleed.ToString("0.0e0")
                + " snowDiff=" + snowDiff.ToString("0.0e0")
                + " caustV5=" + v5CaustDelta.ToString("0.000")
                + " snellDiff=" + snellDiff.ToString("0.0e0")
                + " v5peak=" + v5PeakLum.ToString("0.000") + " v5mean=" + v5MeanLum.ToString("0.000")
                + " farFinite=" + farFinite
                + " bubbleTir=" + bubbleTir + " bubbleSnell=" + bubbleSnell
                + " bubbleOcc=" + bubbleOcc + " bubbleOff=" + bubbleOff
                + " bankCaust=" + shallowCaust.ToString("0.000")
                + " bankStep=" + Math.Abs(lum15 - lum04).ToString("0.000")
                + " bankSnell=" + skySnellBank.ToString("0.000")
                + " fftTroughSafe=" + fftTroughSafe);
            return ok ? 0 : 1;
        }
    }

    static void WriteToneMappedBmp(string path, int w, int h, float[] rgba)
    {
        int stride = ((w * 3 + 3) / 4) * 4;
        int imgSize = stride * h;
        var bytes = new byte[54 + imgSize];
        bytes[0] = (byte)'B'; bytes[1] = (byte)'M';
        BitConverter.GetBytes(bytes.Length).CopyTo(bytes, 2);
        BitConverter.GetBytes(54).CopyTo(bytes, 10);
        BitConverter.GetBytes(40).CopyTo(bytes, 14);
        BitConverter.GetBytes(w).CopyTo(bytes, 18);
        BitConverter.GetBytes(h).CopyTo(bytes, 22);
        BitConverter.GetBytes((short)1).CopyTo(bytes, 26);
        BitConverter.GetBytes((short)24).CopyTo(bytes, 28);
        BitConverter.GetBytes(imgSize).CopyTo(bytes, 34);
        Func<float, byte> toSrgb = v =>
        {
            // ACES-like filmic curve matching SE post-tonemap exposure
            float x = Math.Max(0f, v * 1.4f);
            float t = (x * (2.51f * x + 0.03f)) / (x * (2.43f * x + 0.59f) + 0.14f);
            double s = Math.Pow(Math.Max(0.0, Math.Min(1.0, t)), 1.0 / 2.2);
            return (byte)Math.Round(s * 255.0);
        };
        for (int y = 0; y < h; y++)
        {
            int dstRow = 54 + (h - 1 - y) * stride;
            for (int x = 0; x < w; x++)
            {
                int src = (y * w + x) * 4;
                bytes[dstRow + x * 3 + 0] = toSrgb(rgba[src + 2]);
                bytes[dstRow + x * 3 + 1] = toSrgb(rgba[src + 1]);
                bytes[dstRow + x * 3 + 2] = toSrgb(rgba[src + 0]);
            }
        }
        File.WriteAllBytes(path, bytes);
    }


}
