// THE WATER'S OWN SHADER, THROUGH THE ENGINE'S OWN MATERIAL-SHADER PATH.
//
// Read out of VRage.Render11.dll on 2026-10-14 (game build on this machine) before any of it was written:
//
//   MyRenderableComponent.AssignShadersToProxy(proxy, MyStringId shaderMaterial, VertexLayoutId,
//       MyShaderUnifiedFlags, MyStringId forwardMaterial)                        family instance
//     Every old-pipeline proxy gets its shader bundles here: MyMaterialShaders.Get(shaderMaterial, pass,
//     layout, flags, textureTypes) for its default pass, Depth, Highlight, Forward and transparent-depth.
//     For a GLASS material, shaderMaterial is MyMaterialShaders.GLASS_MATERIAL_TAG ("Glass").
//   MyMaterialShaders.GetMaterialSources(tag, out MyMaterialShaderInfo)          internal static
//     Looks the tag up in m_materialSources first; only on a miss does it build
//     Shaders\Geometry\Materials\<tag>\{Vertex,Pixel}.hlsl. So a tag WE put in that dictionary, with our
//     own file paths, is compiled by the engine with the engine's pass templates, macros and vertex
//     layouts, exactly as it compiles Glass.
//   MyShaderCompiler.Compile(filepath, macros, profile, descriptor, invalidateCache)   internal static
//     Reads the file with File.ReadAllText(filepath); includes in quotes resolve next to it, includes in
//     <> from the game's Shaders folder. ON A COMPILE ERROR IT LOGS AND CALLS Debugger.Break() WITH NO
//     DEBUGGER CHECK. So for OUR files a prefix calls the 11-argument Compile (the same work, no break),
//     logs the compiler's own message to our log, and returns null on failure.
//   MyTransparentModelPass.RecordCommandsInternal(proxy)                         family virtual
//     Draws one transparent proxy; reads MyTransparentMaterials.TryGetMaterial(name) and fills the
//     material constant buffer from it on every draw. Its Begin() binds the IBL cubemaps, the BRDF table
//     and the shadow cascades -- NOT the depth buffer (slot 21) or the lit scene (slot 18), which the
//     new-pipeline pass binds for ShieldLit. So for OUR water proxies a prefix binds
//     MyGBuffer.Main.m_resolvedDepthStencil.SrvDepth and MyGBuffer.Main.m_lbuffer there and a postfix
//     clears them; the same prefix writes the lake's camera-relative frame into its material (see
//     WaterSurfaces) using MyRender11.Environment.Matrices.CameraPosition -- the camera this frame is
//     drawn with.
//
// SAFETY: the swap is checked. After the engine has built the bundles for one of our proxies, the
// postfix confirms every bundle has its shaders; if any is missing (our shader failed to compile in some
// pass), the shader is marked failed for the run, that proxy is rebuilt with the stock Glass shaders,
// and every later proxy keeps Glass. The water then looks like 0.2.x instead of not showing at all.
// Every member is resolved by Resolve(), which test/BridgeCheck runs offline against the real DLLs.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using VRage.Utils;
using VRageMath;
using VRageRender;

namespace HopelessWater
{
    internal static class ShaderBridge
    {
        internal sealed class Members
        {
            public Type MaterialShaders, ShaderInfo, Bundle, BundleId, Proxy, MeshMaterialId, MeshMaterialInfo, Pass, RenderingPass,
                        RenderContext, CommonStage, GBuffer, DepthStencil, Render11, Environment, Matrices, Compiler;
            public FieldInfo Sources, GlassTag, Bundles, BundleIndex, BundleVS, BundlePS, VFilename, VFilepath, PFilename, PFilepath,
                             ProxyMaterial, ProxyShaders, ProxyDepthShaders, ProxyTransparentDepthShaders, InfoName,
                             GBufferMain, ResolvedDepth, LBuffer, EnvironmentField, MatricesField, CameraPosition;
            public MethodInfo Assign, Compile5, Compile11, Record, GetInfo, GetRC, GetPixelShader, SetSrv, GetSrvDepth;
            public readonly List<string> Missing = new List<string>();
        }

        const BindingFlags A = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        internal static Members Resolve(Func<string, Type> type)
        {
            var m = new Members();
            Func<string, Type> T = n => { var t = type(n); if (t == null) m.Missing.Add("type " + n); return t; };
            Func<Type, string, FieldInfo> F = (t, n) => { var f = t == null ? null : t.GetField(n, A); if (t != null && f == null) m.Missing.Add(t.Name + "." + n); return f; };
            m.MaterialShaders = T("VRageRender.MyMaterialShaders");
            m.ShaderInfo = T("VRageRender.MyMaterialShaderInfo");
            m.Bundle = T("VRageRender.MyMaterialShadersBundle");
            m.BundleId = T("VRageRender.MyMaterialShadersBundleId");
            m.Proxy = T("VRageRender.MyRenderableProxy");
            m.MeshMaterialId = T("VRageRender.MyMeshMaterialId");
            m.MeshMaterialInfo = T("VRageRender.MyMeshMaterialInfo");
            m.Pass = T("VRageRender.MyTransparentModelPass");
            m.RenderingPass = T("VRageRender.MyRenderingPass");
            m.RenderContext = T("VRage.Render11.RenderContext.MyRenderContext");
            m.CommonStage = T("VRage.Render11.RenderContext.MyCommonStage");
            m.GBuffer = T("VRage.Render11.Resources.MyGBuffer");
            m.DepthStencil = T("VRage.Render11.Resources.IDepthStencil");
            m.Render11 = T("VRageRender.MyRender11");
            m.Environment = T("VRageRender.MyEnvironment");
            m.Matrices = T("VRageRender.MyEnvironmentMatrices");
            m.Compiler = T("VRageRender.MyShaderCompiler");
            var renderable = T("VRage.Render11.Scene.Components.MyRenderableComponent");
            if (m.Missing.Count > 0) return m;

            m.Sources = m.MaterialShaders.GetFields(A).FirstOrDefault(f => f.IsStatic && f.Name.StartsWith("m_materialSou", StringComparison.Ordinal)
                                                                      && f.FieldType.IsGenericType && f.FieldType.GetGenericArguments()[1] == m.ShaderInfo);
            if (m.Sources == null) m.Missing.Add("MyMaterialShaders.m_materialSources");
            m.GlassTag = F(m.MaterialShaders, "GLASS_MATERIAL_TAG");
            m.Bundles = F(m.MaterialShaders, "Bundles");
            m.BundleIndex = F(m.BundleId, "Index");
            m.BundleVS = F(m.Bundle, "VS");
            m.BundlePS = F(m.Bundle, "PS");
            m.VFilename = F(m.ShaderInfo, "VertexShaderFilename");
            m.VFilepath = F(m.ShaderInfo, "VertexShaderFilepath");
            m.PFilename = F(m.ShaderInfo, "PixelShaderFilename");
            m.PFilepath = F(m.ShaderInfo, "PixelShaderFilepath");
            m.ProxyMaterial = F(m.Proxy, "Material");
            m.ProxyShaders = F(m.Proxy, "Shaders");
            m.ProxyDepthShaders = F(m.Proxy, "DepthShaders");
            m.ProxyTransparentDepthShaders = F(m.Proxy, "TransparentDepthShaders");
            m.InfoName = F(m.MeshMaterialInfo, "Name");
            m.GBufferMain = F(m.GBuffer, "Main");
            m.ResolvedDepth = F(m.GBuffer, "m_resolvedDepthStencil");
            m.LBuffer = F(m.GBuffer, "m_lbuffer");
            m.EnvironmentField = F(m.Render11, "Environment");
            m.MatricesField = F(m.Environment, "Matrices");
            m.CameraPosition = F(m.Matrices, "CameraPosition");

            m.Assign = renderable.GetMethods(A).FirstOrDefault(x => x.Name == "AssignShadersToProxy" && x.GetParameters().Length == 5);
            if (m.Assign == null) m.Missing.Add("MyRenderableComponent.AssignShadersToProxy(5)");
            m.Compile5 = m.Compiler.GetMethods(A).FirstOrDefault(x => x.Name == "Compile" && x.GetParameters().Length == 5
                                                                    && x.GetParameters()[0].ParameterType == typeof(string) && x.ReturnType == typeof(byte[]));
            if (m.Compile5 == null) m.Missing.Add("MyShaderCompiler.Compile(5)");
            m.Compile11 = m.Compiler.GetMethods(A).FirstOrDefault(x => x.Name == "Compile" && x.GetParameters().Length == 11 && x.ReturnType == typeof(byte[]));
            if (m.Compile11 == null) m.Missing.Add("MyShaderCompiler.Compile(11)");
            m.Record = m.Pass.GetMethods(A).FirstOrDefault(x => x.Name == "RecordCommandsInternal" && x.DeclaringType == m.Pass
                                                              && x.GetParameters().Length == 1 && x.GetParameters()[0].ParameterType == m.Proxy);
            if (m.Record == null) m.Missing.Add("MyTransparentModelPass.RecordCommandsInternal(proxy)");
            m.GetInfo = m.MeshMaterialId.GetMethod("get_Info", A);
            if (m.GetInfo == null) m.Missing.Add("MyMeshMaterialId.get_Info");
            m.GetRC = m.RenderingPass.GetMethod("get_RC", A);
            if (m.GetRC == null) m.Missing.Add("MyRenderingPass.get_RC");
            m.GetPixelShader = m.RenderContext.GetMethod("get_PixelShader", A);
            if (m.GetPixelShader == null) m.Missing.Add("MyRenderContext.get_PixelShader");
            m.SetSrv = m.CommonStage.GetMethods(A).FirstOrDefault(x => x.Name == "SetSrv" && x.GetParameters().Length == 2 && x.GetParameters()[0].ParameterType == typeof(int));
            if (m.SetSrv == null) m.Missing.Add("MyCommonStage.SetSrv(int, srv)");
            m.GetSrvDepth = m.DepthStencil.GetMethod("get_SrvDepth", A);
            if (m.GetSrvDepth == null) m.Missing.Add("IDepthStencil.get_SrvDepth");
            return m;
        }

        // --------------------------------------------------------------- state

        internal const int SlotScene = 18, SlotDepth = 21;     // LBUFFER_SLOT, DEPTHBUFFER_SLOT (Content\Shaders\Common.hlsli)
        static Members _m;
        static string _folder;
        static MyStringId _tag, _glass;
        internal static bool Patched;
        /// <summary>Drawing with the water shader: installed and not switched off.</summary>
        internal static bool InUse { get { return Patched && Failed == null; } }
        internal static string Missing = "not resolved yet";
        internal static volatile string Failed;                // set once: the water shader is off for this run
        internal static int Swapped, Compiles, CompileFailures, Draws, SceneBound, SceneMissing, FrameWrites;
        internal static string LastCompileError;
        static int _loggedDraw;
        // Our water proxies, by reference (render thread only). Every transparent draw in the game passes
        // through RecordPrefix; this lookup is all a draw that is not ours pays.
        sealed class RefEq : IEqualityComparer<object>
        {
            public new bool Equals(object a, object b) { return ReferenceEquals(a, b); }
            public int GetHashCode(object o) { return System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o); }
        }
        static readonly Dictionary<object, WaterSurface> _proxies = new Dictionary<object, WaterSurface>(new RefEq());

        internal static string Folder { get { return _folder; } }

        /// <summary>Write the shader files and patch. Game thread, after RenderBridge is patched.</summary>
        internal static bool TryInit(Harmony harmony)
        {
            if (Patched) return true;
            try
            {
                _folder = Path.Combine(Log.Folder, "Shaders", Brand.Prefix);
                Directory.CreateDirectory(_folder);
                foreach (var name in new[] { "Declarations.hlsli", "Waves.hlsli", "Vertex.hlsl", "Pixel.hlsl" })
                    WriteResource(name, Path.Combine(_folder, name));
                var m = Resolve(n => AccessTools.TypeByName(n));
                if (m.Missing.Count > 0) { Missing = string.Join(", ", m.Missing); Log.Line("water shader: NOT installed -- missing " + Missing); return false; }
                _m = m;
                _tag = MyStringId.GetOrCompute(Brand.Prefix);
                _glass = (MyStringId)m.GlassTag.GetValue(null);
                var me = typeof(ShaderBridge);
                const BindingFlags SN = BindingFlags.Static | BindingFlags.NonPublic;
                harmony.Patch(m.Assign, new HarmonyMethod(me.GetMethod("AssignPrefix", SN)), new HarmonyMethod(me.GetMethod("AssignPostfix", SN)));
                harmony.Patch(m.Compile5, new HarmonyMethod(me.GetMethod("CompilePrefix", SN)));
                harmony.Patch(m.Record, new HarmonyMethod(me.GetMethod("RecordPrefix", SN)), new HarmonyMethod(me.GetMethod("RecordPostfix", SN)));
                Patched = Harmony.GetPatchInfo(m.Assign) != null && Harmony.GetPatchInfo(m.Compile5) != null && Harmony.GetPatchInfo(m.Record) != null;
                Missing = Patched ? null : "patches did not attach";
                Log.Line("water shader: " + (Patched ? "installed -- tag '" + Brand.Prefix + "' compiled from " + _folder + " in place of '" + _glass.String + "' for our water proxies" : Missing));
                return Patched;
            }
            catch (Exception ex) { Missing = ex.Message; Log.Line("water shader: install failed -- " + ex); return false; }
        }

        static void WriteResource(string name, string path)
        {
            using (var s = PluginAssets.Open("HopelessWater.shaders." + name, PluginAssets.ShadersKey, name))
            {
                if (s == null) throw new InvalidOperationException("embedded shader " + name + " is missing from the DLL");
                byte[] bytes; using (var ms = new MemoryStream()) { s.CopyTo(ms); bytes = ms.ToArray(); }
                if (File.Exists(path) && File.ReadAllBytes(path).SequenceEqual(bytes)) return;
                File.WriteAllBytes(path, bytes);
                Log.Line("water shader: wrote " + path + " (" + bytes.Length + " B)");
            }
        }

        /// <summary>When false the water does not composite the scene behind it (depth + lit scene) and is
        /// drawn as a translucent surface instead. SelfTest turns it off if the composite is not seen.</summary>
        internal static volatile bool SceneEnabled = true;

        internal static void Fail(string why)
        {
            if (Failed != null) return;
            Failed = why;
            try { Log.Line("water shader: OFF for this run, the water keeps the stock glass look -- " + why); } catch { }
        }

        // --------------------------------------------------------------- render thread

        /// <summary>Our tag in the engine's material-source table (render thread; cheap when present).</summary>
        static void EnsureSources()
        {
            var dict = (IDictionary)_m.Sources.GetValue(null);
            if (dict.Contains(_tag)) return;
            object info = Activator.CreateInstance(_m.ShaderInfo);
            _m.VFilename.SetValue(info, Path.Combine(Brand.Prefix, "Vertex.hlsl"));
            _m.VFilepath.SetValue(info, Path.Combine(_folder, "Vertex.hlsl"));
            _m.PFilename.SetValue(info, Path.Combine(Brand.Prefix, "Pixel.hlsl"));
            _m.PFilepath.SetValue(info, Path.Combine(_folder, "Pixel.hlsl"));
            dict[_tag] = info;
            Log.Line("render thread: water shader sources registered for tag '" + _tag.String + "'");
        }

        static string MaterialName(object proxy)
        {
            object matId = _m.ProxyMaterial.GetValue(proxy);
            if (matId == null) return null;
            object info = _m.GetInfo.Invoke(matId, null);
            if (info == null) return null;
            return ((MyStringId)_m.InfoName.GetValue(info)).String;
        }

        static bool IsOurWater(object component, object proxy)
        {
            var comp = component as VRage.Render.Scene.Components.MyActorComponent;
            var actor = comp != null ? comp.Owner : null;
            if (actor == null || !RenderBridge.IsOurs(actor.ID)) return false;
            string name = MaterialName(proxy);
            WaterSurface s;
            return WaterSurfaces.IsWaterMaterial(name) && WaterSurfaces.TryGet(MyStringId.GetOrCompute(name), out s);
        }

        static void AssignPrefix(object __instance, object renderableProxy, ref MyStringId shaderMaterial, out bool __state)
        {
            __state = false;
            if (_m == null || Failed != null || RenderBridge.Fault != null) return;
            try
            {
                if (shaderMaterial != _glass || !IsOurWater(__instance, renderableProxy)) return;
                EnsureSources();
                shaderMaterial = _tag;
                __state = true;
            }
            catch (Exception ex) { Fail("swap failed: " + ex); }
        }

        static void AssignPostfix(object __instance, object renderableProxy, object[] __args, bool __state)
        {
            if (!__state) return;
            string why = null;
            try { why = CheckBundles(renderableProxy); }
            catch (Exception ex) { why = "bundle check threw: " + ex; }
            if (why == null)
            {
                try
                {
                    WaterSurface surface;
                    if (WaterSurfaces.TryGet(MyStringId.GetOrCompute(MaterialName(renderableProxy)), out surface)) _proxies[renderableProxy] = surface;
                }
                catch (Exception ex) { Fail("could not record the proxy: " + ex); }
                if (Interlocked.Increment(ref Swapped) == 1) Log.Line("render thread: water shader compiled and assigned (first proxy: every bundle has its shaders)");
                return;
            }
            Fail(why + (LastCompileError != null ? " | compiler: " + LastCompileError : ""));
            try
            {
                __args[1] = _glass;                              // rebuild this proxy with the stock glass shaders
                _m.Assign.Invoke(__instance, __args);
            }
            catch (Exception ex) { RenderBridge.StopFromShader("could not fall back to glass shaders: " + ex); }
        }

        static string CheckBundles(object proxy)
        {
            var bundles = (Array)_m.Bundles.GetValue(null);
            Func<FieldInfo, bool, string> check = (f, needPs) =>
            {
                object id = f.GetValue(proxy);
                if (id == null) return f.Name + " has no bundle";
                object b = bundles.GetValue((int)_m.BundleIndex.GetValue(id));
                if (b == null) return f.Name + " bundle is empty";
                if (_m.BundleVS.GetValue(b) == null) return f.Name + " has no vertex shader";
                if (needPs && _m.BundlePS.GetValue(b) == null) return f.Name + " has no pixel shader";
                return null;
            };
            return check(_m.ProxyShaders, true) ?? check(_m.ProxyDepthShaders, false) ?? check(_m.ProxyTransparentDepthShaders, false);
        }

        static bool CompilePrefix(string filepath, object macros, object profile, string sourceDescriptor, bool invalidateCache, ref byte[] __result)
        {
            if (filepath == null || _folder == null || !filepath.StartsWith(_folder, StringComparison.OrdinalIgnoreCase)) return true;
            Interlocked.Increment(ref Compiles);
            try
            {
                var args = new object[] { filepath, macros, profile, sourceDescriptor, false, invalidateCache, false, null, null, false, false };
                __result = (byte[])_m.Compile11.Invoke(null, args);
                string log = args[7] as string;
                if (__result == null)
                {
                    Interlocked.Increment(ref CompileFailures);
                    LastCompileError = sourceDescriptor + ": " + log;
                    Log.Line("render thread: water shader FAILED to compile (" + sourceDescriptor + "):\n" + log);
                }
                else if (!string.IsNullOrEmpty(log) && Compiles <= 4) Log.Line("render thread: water shader compiled with messages (" + sourceDescriptor + "):\n" + log);
            }
            catch (Exception ex)
            {
                __result = null;
                Interlocked.Increment(ref CompileFailures);
                var inner = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
                LastCompileError = sourceDescriptor + ": " + inner.Message;
                Log.Line("render thread: water shader FAILED to compile (" + sourceDescriptor + "): " + inner);
            }
            return false;                                        // never the engine's path: it breaks into a debugger on errors
        }

        static void RecordPrefix(object __instance, object proxy, out bool __state)
        {
            __state = false;
            if (_m == null || Failed != null) return;
            try
            {
                WaterSurface s;
                if (proxy == null || !_proxies.TryGetValue(proxy, out s)) return;
                // Proxies are pooled, and a rebuilt lake registers a fresh surface: confirm this proxy still
                // carries that lake's material, and take the lake's CURRENT registration.
                string name = MaterialName(proxy);
                WaterSurface now;
                if (!WaterSurfaces.IsWaterMaterial(name) || !WaterSurfaces.TryGet(MyStringId.GetOrCompute(name), out now)) { _proxies.Remove(proxy); return; }
                if (!ReferenceEquals(now, s)) _proxies[proxy] = s = now;
                if (s.Live == null)
                {
                    MyTransparentMaterial live;
                    if (!MyTransparentMaterials.TryGetMaterial(s.MaterialId, out live)) return;
                    s.Live = live;
                }
                var mat = (MyTransparentMaterial)s.Live;

                // The lake's frame relative to THIS draw's camera, in doubles.
                object env = _m.EnvironmentField.GetValue(null);
                object matrices = _m.MatricesField.GetValue(env);
                var cam = (Vector3D)_m.CameraPosition.GetValue(matrices);
                var rel = (Vector3)(s.Origin - cam);
                mat.ShadowMultiplier = new Vector4(rel, s.Amp);
                mat.LightMultiplier = new Vector4(s.Up, s.Gravity);
                Interlocked.Increment(ref FrameWrites);

                // The scene behind the water: depth (slot 21) and the lit scene (slot 18).
                object gb = _m.GBufferMain.GetValue(null);
                object depth = gb != null ? _m.ResolvedDepth.GetValue(gb) : null;
                object srvDepth = depth != null ? _m.GetSrvDepth.Invoke(depth, null) : null;
                object lbuffer = gb != null ? _m.LBuffer.GetValue(gb) : null;
                mat.Color = new Vector4(WaterMaterials.LakeExtinction, WaterMaterials.LakeBody + 10f * s.DebugView);
                bool bound = false;
                if (SceneEnabled && srvDepth != null && lbuffer != null)
                {
                    object ps = _m.GetPixelShader.Invoke(_m.GetRC.Invoke(__instance, null), null);
                    _m.SetSrv.Invoke(ps, new[] { (object)SlotDepth, srvDepth });
                    _m.SetSrv.Invoke(ps, new[] { (object)SlotScene, lbuffer });
                    bound = true;
                    __state = true;
                }
                mat.ColorAdd = new Vector4(s.E1, bound ? 1f : 0f);
                Interlocked.Increment(ref Draws);
                Interlocked.Increment(ref s.Draws);
                if (bound) Interlocked.Increment(ref SceneBound); else Interlocked.Increment(ref SceneMissing);
                if (Interlocked.Increment(ref _loggedDraw) == 1)
                    Log.Line("render thread: transparent multipliers (the shader's Color and Reflectivity are scaled by these): " + Multipliers());
                if (_loggedDraw == 1)
                    Log.Line("render thread: first water draw -- lake origin " + rel.Length().ToString("0") + " m from the camera; scene behind the water "
                             + (bound ? "bound (depth + lit scene)" : "NOT available (depth " + (srvDepth != null) + ", scene " + (lbuffer != null) + ") -- plain transparent fallback"));
            }
            catch (Exception ex) { Fail("draw setup failed: " + ex); }
        }

        static void RecordPostfix(object __instance, bool __state)
        {
            if (!__state) return;
            try
            {
                object ps = _m.GetPixelShader.Invoke(_m.GetRC.Invoke(__instance, null), null);
                _m.SetSrv.Invoke(ps, new object[] { SlotDepth, null });
                _m.SetSrv.Invoke(ps, new object[] { SlotScene, null });
            }
            catch (Exception ex) { Fail("draw cleanup failed: " + ex); }
        }

        static string Multipliers()
        {
            try
            {
                var f = _m.Render11.GetField("Settings", A);
                object st = f != null ? f.GetValue(null) : null;
                if (st == null) return "settings not found";
                var names = new[] { "TransparentColorMultiplier", "TransparentReflectivityMultiplier", "TransparentFresnelMultiplier", "TransparentGlossMultiplier" };
                return string.Join(", ", names.Select(n => { var fi = st.GetType().GetField(n, A); return n.Substring(11) + " " + (fi != null ? fi.GetValue(st).ToString() : "?"); }));
            }
            catch (Exception ex) { return "unreadable: " + ex.Message; }
        }

        internal static string Status()
        {
            return "water shader: " + (Patched ? (Failed != null ? "OFF (" + Failed + ")" : "on") : "not installed (" + Missing + ")")
                 + "; proxies " + Swapped + ", compiles " + Compiles + " (" + CompileFailures + " failed), draws " + Draws
                 + " (scene bound " + SceneBound + ", missing " + SceneMissing + "), lakes " + WaterSurfaces.Count;
        }
    }
}
