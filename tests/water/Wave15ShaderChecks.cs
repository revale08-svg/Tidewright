using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using HopelessWater;
using HopelessWorlds;
using SharpDX;
using SharpDX.Direct3D;
using SharpDX.D3DCompiler;

static class Wave15ShaderChecks
{
    internal static string GameShaderRoot()
    {
        foreach (string root in new[] { "GameContent", "../../GameContent", "../../../../GameContent" })
        {
            string path = Path.GetFullPath(Path.Combine(root, "Shaders"));
            if (File.Exists(Path.Combine(path, "Transparent/Billboards.hlsl"))) return path;
        }
        throw new DirectoryNotFoundException("Run from the workspace, Tidewright project, or water/test/water to locate GameContent/Shaders.");
    }

    static string ReadShader(string path) => File.Exists(path) ? File.ReadAllText(path) : null;

    static string InlineFog(string root, string file, string fog)
    {
        string why;
        return FogShader.Inline(root, file, ReadShader, fog, out why)
            ?? throw new InvalidOperationException(file + ": " + why);
    }

    const string AtmosphereFile = "Transparent/Atmosphere/AtmosphereGBuffer.hlsl";

    internal static string Atmosphere(string root, out string fog)
    {
        string why;
        fog = FogShader.Patch(File.ReadAllText(Path.Combine(root, "Lighting/Fog.hlsli")), out why)
            ?? throw new InvalidOperationException("Fog.hlsli: " + why);
        return InlineFog(root, AtmosphereFile, fog);
    }

    internal static void CompileVariants(Action<bool, string> check)
    {
        var jobs = new List<Func<string>>();
        string root = GameShaderRoot();
        void Add(string name, string source, string entry, string profile, bool warningsAsErrors, params ShaderMacro[] macros)
        {
            string file = Path.Combine(root, name);
            string label = name + " " + profile;
            foreach (var macro in macros) label += " " + macro.Name + "=" + macro.Definition;
            jobs.Add(() =>
            {
                try
                {
                    ShaderFlags compileFlags = ShaderFlags.OptimizationLevel3
                        | (warningsAsErrors ? ShaderFlags.WarningsAreErrors : ShaderFlags.None);
                    using (var include = new ShaderIncludes(root, Path.GetDirectoryName(file)))
                    using (var code = ShaderBytecode.Compile(source, entry, profile,
                        compileFlags, EffectFlags.None, macros, include, file))
                        return code.HasErrors ? label + ": " + code.Message : null;
                }
                catch (CompilationException ex) { return label + ": " + ex.Message; }
            });
        }

        const string billboard = "Transparent/Billboards.hlsl";
        string original = File.ReadAllText(Path.Combine(root, billboard));
        string why;
        string patched = Pixels.Patch(original, Pixels.Water(), true, out why)
            ?? throw new InvalidOperationException("Billboards.hlsl: " + why);
        string[] flags = { "LIT_PARTICLE", "ALPHA_CUTOUT", "SOFT_PARTICLE", "SINGLE_CHANNEL" };
        foreach (string mode in new[] { "", "OIT", "DEBUG_UNIFORM_ACCUM", "LDR" })
            for (int bits = 0; bits < 1 << flags.Length; bits++)
            {
                var macros = new List<ShaderMacro>();
                if (mode == "DEBUG_UNIFORM_ACCUM") macros.Add(new ShaderMacro("OIT", "1"));
                if (mode.Length > 0) macros.Add(new ShaderMacro(mode, "1"));
                for (int i = 0; i < flags.Length; i++)
                    if ((bits & (1 << i)) != 0) macros.Add(new ShaderMacro(flags[i], "1"));
                Add(billboard, patched, "__pixel_shader", "ps_5_0", false, macros.ToArray());
            }
        int billboardCount = jobs.Count;

        string gpu = GpuShader.Make(patched, out why) ?? throw new InvalidOperationException("GPU sea: " + why);
        string hydro = GpuShader.MakeHydro(gpu, out why) ?? throw new InvalidOperationException("GPU Hydro: " + why);
        // GpuShader.Make already defines HW_GPU_SURFACE at top of source; passing it again causes X1519 redefinition.
        var gpuMacros = new[] { new ShaderMacro("LIT_PARTICLE", "1"), new ShaderMacro("SOFT_PARTICLE", "1") };
        foreach (string source in new[] { gpu, hydro })
        {
            Add(billboard, source, "__vertex_shader", "vs_5_0", true, gpuMacros);
            Add(billboard, source, "__pixel_shader", "ps_5_0", true, gpuMacros);
        }
        int gpuCount = jobs.Count - billboardCount;

        string fog;
        string atmosphere = Atmosphere(root, out fog);
        foreach (string quality in new[] { "LQ", "MQ", "HQ" })
        {
            var q = new ShaderMacro(quality, "1");
            Add(AtmosphereFile, atmosphere, "__pixel_shader", "ps_5_0", true, q);
            foreach (string samples in new[] { "2", "4", "8" })
            {
                var msaa = new ShaderMacro("MS_SAMPLE_COUNT", samples);
                Add(AtmosphereFile, atmosphere, "__pixel_shader", "ps_5_0", true, q, msaa);
                Add(AtmosphereFile, atmosphere, "__pixel_shader", "ps_5_0", true, q, msaa, new ShaderMacro("SAMPLE_FREQ_PASS", "1"));
            }
        }
        int atmosphereCount = jobs.Count - billboardCount - gpuCount;
        const string light = "Lighting/LightDir.hlsl";
        Add(light, InlineFog(root, light, fog), "__pixel_shader", "ps_5_0", true);

        Console.WriteLine($"FXC: compiling {jobs.Count} production variants");
        var errors = new string[jobs.Count];
        Parallel.For(0, jobs.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(Environment.ProcessorCount, 8) }, i =>
        {
            errors[i] = jobs[i]();
            if (errors[i] != null) Console.WriteLine(errors[i]);
        });
        int failed = 0;
        foreach (string error in errors)
            if (error != null) failed++;
        check(failed == 0, $"FXC /O3 (+ /WX GPU/atmo/light): {jobs.Count - failed}/{jobs.Count} passed ({billboardCount} billboard, {gpuCount} GPU, {atmosphereCount} atmosphere, 1 deferred fog)");
    }

    /// <summary>v0.2.4: test that FogShader composable patches mutate RAW Keen shaders AND RevRenderEngine-composed shaders and compile with FXC /O3 /WX.</summary>
    internal static void CompileComposedPatches(Action<bool, string> check)
    {
        string root = GameShaderRoot();
        string repoRoot = Path.GetFullPath(Path.Combine(root, "..", ".."));
        var jobs = new List<Func<string>>();

        // Patch Lighting/Fog.hlsli once via FogShader.PatchFogInclude (mirrors RevRenderBus order 55)
        string fogOrig = File.ReadAllText(Path.Combine(root, "Lighting/Fog.hlsli"));
        string fogPatched = FogShader.PatchFogInclude(fogOrig);
        check(fogPatched != fogOrig && fogPatched.Contains(FogShader.Marker), "v0.2.4 PatchFogInclude modified raw Fog.hlsli");
        var fogOverride = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Lighting/Fog.hlsli"] = fogPatched
        };

        void Add(string labelTag, string name, string source, string entry, string profile, bool warningsAsErrors, params ShaderMacro[] macros)
        {
            string file = Path.Combine(root, name);
            string label = "v0.2.4-" + labelTag + " " + name + " " + profile;
            foreach (var macro in macros) label += " " + macro.Name + "=" + macro.Definition;
            jobs.Add(() =>
            {
                try
                {
                    ShaderFlags flags = ShaderFlags.OptimizationLevel3 | (warningsAsErrors ? ShaderFlags.WarningsAreErrors : ShaderFlags.None);
                    using (var include = new ShaderIncludes(root, Path.GetDirectoryName(file), fogOverride))
                    using (var code = ShaderBytecode.Compile(source, entry, profile, flags, EffectFlags.None, macros, include, file))
                        return code.HasErrors ? label + ": " + code.Message : null;
                }
                catch (CompilationException ex) { return label + ": " + ex.Message; }
            });
        }

        // 1) Raw LightDir.hlsl + Waters.LightDirFogWater (NO FogShader.Inline!)
        string lightRaw = File.ReadAllText(Path.Combine(root, "Lighting/LightDir.hlsl"));
        string lightPatched = FogShader.PatchLightDir(lightRaw);
        check(lightPatched != lightRaw && lightPatched.Contains("HW_FogWater("),
            "v0.2.4 PatchLightDir mutated raw LightDir.hlsl");
        Add("lightdir-vanilla", "Lighting/LightDir.hlsl", lightPatched, "__pixel_shader", "ps_5_0", true);

        // 2) RevRenderEngine.BentNormalLightDir (order 40) + Waters.LightDirFogWater (order 60)
        string bentHlsliPath = Path.Combine(repoRoot, "tools", "RevRenderEngine", "shaders", "BentNormalLightDir.hlsli");
        if (File.Exists(bentHlsliPath))
        {
            string bentBody = File.ReadAllText(bentHlsliPath);
            int incIdx = lightRaw.IndexOf("Texture2D<float> ShadowsMainView", StringComparison.Ordinal);
            check(incIdx >= 0, "v0.2.4 located ShadowsMainView anchor in raw LightDir.hlsl for RevRenderEngine composition");
            if (incIdx >= 0)
            {
                string revLight = lightRaw.Insert(incIdx, "// REV_RENDER_ENGINE_BENT_NORMAL_PATCH\n" + bentBody + "\n\n");
                string revLightComposed = FogShader.PatchLightDir(revLight);
                check(revLightComposed != revLight && revLightComposed.Contains("HW_FogWater("),
                    "v0.2.4 PatchLightDir mutated RevRenderEngine-patched LightDir.hlsl");
                Add("lightdir-rre", "Lighting/LightDir.hlsl", revLightComposed, "__pixel_shader", "ps_5_0", true);
            }
        }

        // 3) Raw AtmosphereGBuffer.hlsl + Waters.AtmosphereUnderwaterGate (NO FogShader.Inline!)
        string atmoRaw = File.ReadAllText(Path.Combine(root, AtmosphereFile));
        string atmoPatched = FogShader.PatchAtmosphereGBuffer(atmoRaw);
        int psVanilla = atmoPatched.IndexOf("void __pixel_shader(", StringComparison.Ordinal);
        int wtVanilla = atmoPatched.IndexOf("HW_WaterAtmosphereWeight", StringComparison.Ordinal);
        check(atmoPatched != atmoRaw && psVanilla >= 0 && wtVanilla > psVanilla,
            "v0.2.4 PatchAtmosphereGBuffer mutated raw AtmosphereGBuffer.hlsl inside __pixel_shader");
        foreach (string quality in new[] { "LQ", "MQ", "HQ" })
            Add("atmo-vanilla", AtmosphereFile, atmoPatched, "__pixel_shader", "ps_5_0", true, new ShaderMacro(quality, "1"));

        // 4) REAL RevRenderEngine.OrbitalAtmosphere (order 44, helper definition ABOVE __pixel_shader + call INSIDE) + Waters.AtmosphereUnderwaterGate (order 60)
        string orbHlsliPath = Path.Combine(repoRoot, "tools", "RevRenderEngine", "shaders", "OrbitalAtmospherePatch.hlsli");
        check(File.Exists(orbHlsliPath), "v0.2.4 found real RevRenderEngine OrbitalAtmospherePatch.hlsli");
        if (File.Exists(orbHlsliPath))
        {
            string orbBody = File.ReadAllText(orbHlsliPath);
            int headerAt = atmoRaw.IndexOf("void __pixel_shader(", StringComparison.Ordinal);
            const string callAnchor = "output = ComputeAtmosphere(input.V, input.position, frame_.Light.directionalLightVec, input.depth, input.native_depth, PASS_COUNT);";
            const string callPatch = "output.rgb = RevApplyOrbitalAtmospherePolish(output.rgb, GetPlanetCenter(), RadiusAtmosphere, RadiusGround, PlanetScaleFactor, input.position, input.V, frame_.Light.directionalLightVec, IsDepthForeground(input.native_depth));";
            int callAt = headerAt >= 0 ? atmoRaw.IndexOf(callAnchor, headerAt, StringComparison.Ordinal) : -1;
            check(headerAt >= 0 && callAt > headerAt, "v0.2.4 located real OrbitalAtmosphere anchors in raw AtmosphereGBuffer.hlsl");
            if (headerAt >= 0 && callAt > headerAt)
            {
                string revAtmo = atmoRaw.Substring(0, headerAt)
                    + "// REV_RENDER_ENGINE_ORBITAL_ATMO_PATCH\n" + orbBody + "\n\n"
                    + atmoRaw.Substring(headerAt, (callAt + callAnchor.Length) - headerAt)
                    + "\n    " + callPatch
                    + atmoRaw.Substring(callAt + callAnchor.Length);
                string revAtmoComposed = FogShader.PatchAtmosphereGBuffer(revAtmo);
                int psRev = revAtmoComposed.IndexOf("void __pixel_shader(", StringComparison.Ordinal);
                int polishCall = psRev >= 0 ? revAtmoComposed.IndexOf("output.rgb = RevApplyOrbitalAtmospherePolish(", psRev, StringComparison.Ordinal) : -1;
                int wtRev = revAtmoComposed.IndexOf("HW_WaterAtmosphereWeight", StringComparison.Ordinal);
                check(revAtmoComposed != revAtmo && psRev > 0 && polishCall > psRev && wtRev > polishCall,
                    "v0.2.4 PatchAtmosphereGBuffer placed HW_WaterAtmosphereWeight strictly AFTER __pixel_shader + RevApplyOrbitalAtmospherePolish call (never inside helper def)");
                foreach (string quality in new[] { "LQ", "MQ", "HQ" })
                    Add("atmo-rre", AtmosphereFile, revAtmoComposed, "__pixel_shader", "ps_5_0", true, new ShaderMacro(quality, "1"));
            }
        }

        // 5) TriplanarSingle/Multi Pixel.hlsl (with RevRenderEngine VoxelMaterialCap255 [255]) + Waters.HideDistantVoxel
        foreach (string voxFile in new[] { "Geometry/Materials/TriplanarSingle/Pixel.hlsl", "Geometry/Materials/TriplanarMulti/Pixel.hlsl" })
        {
            string voxRaw = File.ReadAllText(Path.Combine(root, voxFile));
            string voxCap = voxRaw.Replace("TriplanarMaterialConstants VoxelMaterials[MAX_VOXEL_MATERIALS];",
                "TriplanarMaterialConstants VoxelMaterials[255]; // REV_RENDER_ENGINE_VOXEL_MAT_CAP_255");
            string voxComposed = FogShader.PatchHideDistantVoxel(voxCap);
            check(voxComposed != voxCap && voxComposed.Contains("HW_HideDistantVoxel"),
                "v0.2.4 PatchHideDistantVoxel mutated " + voxFile);
            Add("voxel-rre", voxFile, voxComposed, "__pixel_shader", "ps_5_0", false);
        }

        var errors = new string[jobs.Count];
        Parallel.For(0, jobs.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(Environment.ProcessorCount, 4) }, i => errors[i] = jobs[i]());
        int failed = 0;
        foreach (string error in errors)
            if (error != null) { Console.WriteLine(error); failed++; }
        check(failed == 0, $"v0.2.4 composed shader patches FXC /O3 (+ /WX light/atmo): {jobs.Count - failed}/{jobs.Count} passed");
    }

    sealed class ShaderIncludes : Include
    {
        readonly string _root, _entryDir;
        readonly Dictionary<string, string> _overrides;
        internal ShaderIncludes(string root, string entryDir, Dictionary<string, string> overrides = null)
        {
            _root = root; _entryDir = entryDir; _overrides = overrides;
        }
        public IDisposable Shadow { get; set; }
        public void Dispose() { }
        public void Close(Stream stream) => stream.Dispose();
        public Stream Open(IncludeType type, string fileName, Stream parentStream)
        {
            string local = Path.Combine(parentStream is FileStream file ? Path.GetDirectoryName(file.Name) : _entryDir, fileName);
            string resolved = File.Exists(local) ? local : Path.Combine(_root, fileName);
            if (_overrides != null)
            {
                string rel = FogShader.RelativeTo(_root, resolved);
                string text;
                if (_overrides.TryGetValue(rel, out text))
                    return new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text));
            }
            return File.OpenRead(resolved);
        }
    }
}
