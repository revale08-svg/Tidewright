// HOPELESS WORLDS SHARED SOURCE: compiled into BOTH Hopeless Hydro and Hopeless Water, and kept byte-identical in both trees
// (Hydro's src/worlds is the master; Water's build refuses to compile a copy that differs). Owner, 2026-10-21: Water gets every
// liquid kind Hydro has. Namespace HopelessWorlds; it logs through WLog, which each plugin points at its own log.
// THE WATER'S PIXELS (0.3.0). The shader is Hopeless Water 0.6.2's, carried here unchanged
// (shaders/BillboardWater.hlsli, byte for byte the same file -- test/LookCheck holds them together), and
// installed exactly as Hopeless Water installs it. Hopeless Hydro replaces Hopeless Water once it carries
// the look and swimming; until then both can be installed, and two plugins must never patch the same
// compiler:
//
//   - Hopeless Water present (its HopelessWater.BillboardShader type is loaded): Hydro patches NOTHING.
//     Hopeless Water's patch already draws every billboard marked as water (AlphaCutout < -0.5), so
//     Hydro's triangles are sent in that same format and drawn by it. Active is read from it.
//   - Hopeless Water absent: Hydro installs the patch itself (below, as Hopeless Water does it).
//   - If both ever end up patched, Hydro's prefix steps aside on every call.
//
// How the patch works (read out of VRage.Render11 IL by Hopeless Water, 2026-10-15):
//
//   MyBillboardRenderer.Init -> GeneratePS -> MyPixelShaders.Create("Transparent/Billboards.hlsl", macros)
//     for every combination of its variants (LIT_PARTICLE, SOFT_PARTICLE, OIT, ...). Create compiles at
//     once: MyPixelShaders.Init(ref info, out PixelShader) -> MyShaderCompiler.Compile(ref info) ->
//     MyShaderCompiler.Compile(filepath = ShadersPath + file, macros, profile, file, invalidateCache)
//     -> Compile(11 args), which preprocesses the file and looks the result up in the shader cache by the
//     hash of the PREPROCESSED source (MyShaderCache.GetShaderHash): changed source, new cache entry.
//   The draw looks the shader up by id every time (MyPixelShaders.GetShader -> m_shaders.Data[index]).
//
// So: a prefix on the 5-argument Compile catches the PIXEL compiles of Transparent/Billboards.hlsl,
// reads the game's own file from the path it was given, adds the water and compiles that through the
// 11-argument Compile. If OURS fails to compile, the prefix steps aside and the game compiles its own
// file: particles never lose their shader. Billboard shaders compiled before the patch existed are
// compiled again, once, on the render thread. Active is true only when EVERY billboard pixel shader is
// ours; until then the water is drawn with its plain debug colours.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using HarmonyLib;
using VRage.Utils;

namespace HopelessWorlds
{
    internal static class Pixels
    {
        internal const string GameFile = "Transparent/Billboards.hlsl";
        internal const string Marker = "HOPELESS WATER";
        internal const int CompilePrefixPriority = Priority.High;
        internal const string WaterType = "HopelessWater.BillboardShader", WaterHarmony = "hopeless.water";
        static volatile bool _ownActive;
        static FieldInfo _waterActive;
        /// <summary>Who draws the pixels: the prefix of the plugin whose patch is on the compiler ("HopelessHydro",
        /// "HopelessWater"), "Hopeless Water" for Water 0.6.3 and older, or null (nobody yet).</summary>
        internal static string Owner;
        /// <summary>2026-10-21, THE HANDSHAKE. Hydro and Water carry this same code and the same shader. The first to patch the
        /// compiler publishes {its prefix, its shader's hash, its Active} here; the other patches nothing and draws through it.</summary>
        internal const string HandshakeKey = "HopelessWorlds.Pixels/1";
        static Func<bool> _otherActive; static string _myHarmony;
        /// <summary>This plugin's own patch draws the pixels.</summary>
        internal static bool Mine { get { return Owner != null && Owner == WLog.Prefix; } }
        /// <summary>The shader drawing the pixels is byte for byte this plugin's own (its own patch, or the partner's
        /// identical copy): every branch this plugin's triangles ask for is there.</summary>
        internal static bool Shared;
        internal static string OtherHash;
        /// <summary>Every billboard pixel shader carries the water, whoever put it there.</summary>
        internal static bool Active
        {
            get
            {
                if (_waterActive != null) { try { return (bool)_waterActive.GetValue(null); } catch { return false; } }
                if (_otherActive != null) { try { return _otherActive(); } catch { return false; } }
                return _ownActive;
            }
        }
        internal static volatile string Fault;
        internal static int OurCompiles, OurFailures, Recompiled, BillboardShaders;
        internal static string LastError;
        static string _folder, _patched, _patchedFor;
        static readonly object _lock = new object();
        static readonly HashSet<string> _ours = new HashSet<string>();      // macro sets compiled from our source
        static MethodInfo _compile11;
        static bool _patchedHarmony, _checkPending = true, _steppedAside;
        // 0.14.0 (Revale's visual34, ShaderProgress): the paced start. In the main menu the game compiles its own billboard
        // variants first (the menu then paints); ours are compiled afterwards one at a time, 180 ms apart, on the render thread,
        // while ShaderProgress shows the engine's progress screen "Water Shaders compiling x / total". Inside a world (or if
        // the screen could not open) everything compiles as before.
        static volatile bool _startupCompilation, _startupFinished;
        static readonly System.Diagnostics.Stopwatch _startupClock = System.Diagnostics.Stopwatch.StartNew();
        static long _lastVanillaCompile = -1, _nextStartupCompile;
        static Queue<KeyValuePair<object, object>> _startupQueue;
        internal static int StartupTotal;
        internal static bool StartupFinished { get { return _startupFinished; } }
        internal static bool StartupStarted { get { return _startupCompilation; } }
        /// <summary>The game's own billboard variants have compiled and nothing has compiled for half a second: the menu is up.</summary>
        /// Hydro's own addition: if the patch attached after the menu had already compiled its shaders (none seen), 3 s after it.
        internal static bool MenuBatchReady
        {
            get
            {
                long last = Interlocked.Read(ref _lastVanillaCompile), now = _startupClock.ElapsedMilliseconds;
                return last >= 0 ? now - last > 500 : _patchedAt >= 0 && now - _patchedAt > 3000;
            }
        }
        static long _patchedAt = -1;
        internal static void StartStartupCompilation()
        {
            ShaderProgress.KeepAwake();
            _startupCompilation = true;
            _checkPending = true;
        }
        static bool InMenu { get { return Sandbox.Game.World.MySession.Static == null; } }

        internal sealed class Members
        {
            public Type Compiler, PixelShaders, Shaders, ShaderKey;
            public MethodInfo Compile5, Compile11, Init, GetCompilationInfo;
            public FieldInfo KeyToId, ShadersFreelist, KeyFileId, KeyMacros, IdIndex;
            public readonly List<string> Missing = new List<string>();
        }

        const BindingFlags A = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        internal static Members Resolve(Func<string, Type> type)
        {
            var m = new Members();
            Func<string, Type> T = n => { var t = type(n); if (t == null) m.Missing.Add("type " + n); return t; };
            m.Compiler = T("VRageRender.MyShaderCompiler");
            m.PixelShaders = T("VRageRender.MyPixelShaders");
            m.Shaders = T("VRageRender.MyShaders");
            m.ShaderKey = T("VRageRender.MyShaderKey");
            if (m.Missing.Count > 0) return m;
            m.Compile5 = m.Compiler.GetMethods(A).FirstOrDefault(x => x.Name == "Compile" && x.GetParameters().Length == 5 && x.GetParameters()[0].ParameterType == typeof(string) && x.ReturnType == typeof(byte[]));
            m.Compile11 = m.Compiler.GetMethods(A).FirstOrDefault(x => x.Name == "Compile" && x.GetParameters().Length == 11 && x.ReturnType == typeof(byte[]));
            m.Init = m.PixelShaders.GetMethods(A).FirstOrDefault(x => x.Name == "Init" && x.GetParameters().Length == 2);
            m.GetCompilationInfo = m.Shaders.GetMethods(A).FirstOrDefault(x => x.Name == "GetCompilationInfo" && x.GetParameters().Length == 1);
            m.KeyToId = m.PixelShaders.GetField("m_keyToId", A);
            m.ShadersFreelist = m.PixelShaders.GetField("m_shaders", A);
            m.KeyFileId = m.ShaderKey.GetField("FileId", A);
            m.KeyMacros = m.ShaderKey.GetField("Macros", A);
            var idType = m.PixelShaders.GetNestedType("Id", A);
            m.IdIndex = idType != null ? idType.GetField("Index", A) : null;
            if (m.Compile5 == null) m.Missing.Add("MyShaderCompiler.Compile(5)");
            if (m.Compile11 == null) m.Missing.Add("MyShaderCompiler.Compile(11)");
            if (m.Init == null) m.Missing.Add("MyPixelShaders.Init(ref info, out shader)");
            if (m.GetCompilationInfo == null) m.Missing.Add("MyShaders.GetCompilationInfo");
            if (m.KeyToId == null) m.Missing.Add("MyPixelShaders.m_keyToId");
            if (m.ShadersFreelist == null) m.Missing.Add("MyPixelShaders.m_shaders");
            if (m.KeyFileId == null) m.Missing.Add("MyShaderKey.FileId");
            if (m.KeyMacros == null) m.Missing.Add("MyShaderKey.Macros");
            if (m.IdIndex == null) m.Missing.Add("MyPixelShaders.Id.Index");
            return m;
        }

        static Members _m;

        /// <summary>Game thread, once every plugin has loaded (the first Update): find who draws the water's
        /// pixels; patch the compiler only if Hopeless Water is not installed.</summary>
        internal static bool TryInit(Harmony harmony)
        {
            if (_patchedHarmony || Owner != null) return true;
            try
            {
                _myHarmony = harmony.Id;
                // the partner (Hydro or Water, this same code) patched first: draw through it, patch nothing
                var other = AppDomain.CurrentDomain.GetData(HandshakeKey) as object[];
                if (other != null && other.Length >= 3 && other[0] is string && other[1] is string && other[2] is Func<bool>)
                {
                    Owner = (string)other[0]; OtherHash = (string)other[1]; _otherActive = (Func<bool>)other[2];
                    Shared = OtherHash == ShaderHash();
                    WLog.Line(Shared ? "water pixels: drawn by " + Owner + "'s patch, the same shader byte for byte (" + OtherHash + "); this plugin patches nothing"
                                     : "WARNING water pixels: " + Owner + "'s shader (" + OtherHash + ") is not this plugin's (" + ShaderHash() + "): it draws this water too, but what is newer in one of them will not show -- install matching builds");
                    return true;
                }
                var water = AccessTools.TypeByName(WaterType);
                if (water != null)
                {
                    _waterActive = water.GetField("Active", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                    if (_waterActive == null || _waterActive.FieldType != typeof(bool)) { Fault = "Hopeless Water is installed but its " + WaterType + ".Active could not be read"; _waterActive = null; WLog.Line("water pixels: OFF -- " + Fault); Owner = "nobody"; return true; }
                    Owner = "Hopeless Water";
                    WLog.Line("water pixels: Hopeless Water is installed -- its billboard shader draws this water too (the same shader, the same marker); Hopeless Hydro patches nothing");
                    return true;
                }
                _folder = Path.Combine(WLog.Folder, "Shaders", "Billboards");
                Directory.CreateDirectory(_folder);
                var m = Resolve(n => AccessTools.TypeByName(n));
                if (m.Missing.Count > 0) { Fault = "missing " + string.Join(", ", m.Missing); WLog.Line("water pixels: NOT installed -- " + Fault); return false; }
                _m = m; _compile11 = m.Compile11;
                TryBindShadow(harmony);                            // before the compiler patch: it decides the shader text
                // v0.2.5: Priority.High ensures Pixels.CompilePrefix runs BEFORE RevRenderBus's Priority.Normal
                // CompilePrefix on Transparent/Billboards.hlsl (which transitively includes Lighting/Fog.hlsli via
                // Transparent/oit/Globals.hlsli), while still returning true on all other shaders so RevRenderBus
                // composes RevRenderEngine + Waters.FogPerChannel / LightDir / AtmosphereGBuffer / Triplanar cleanly.
                var compilePrefix = new HarmonyMethod(typeof(Pixels).GetMethod("CompilePrefix", BindingFlags.Static | BindingFlags.NonPublic))
                {
                    priority = CompilePrefixPriority
                };
                harmony.Patch(m.Compile5, compilePrefix);
                SceneRefraction.TryInit(harmony);                  // 0.14.0 (Revale's visual19): the lit scene behind the water, t3
                _patchedHarmony = Harmony.GetPatchInfo(m.Compile5) != null;
                if (_patchedHarmony)
                {
                    _patchedAt = _startupClock.ElapsedMilliseconds;
                    Owner = WLog.Prefix; Shared = true;
                    AppDomain.CurrentDomain.SetData(HandshakeKey, new object[] { WLog.Prefix, ShaderHash(), (Func<bool>)(() => _ownActive) });
                }
                WLog.Line("water pixels: " + (_patchedHarmony ? "installed by " + WLog.Prefix + " (shader " + ShaderHash() + ") -- the game's " + GameFile + " is compiled with the water added (" + _folder + ")" : "patch did not attach"));
                return _patchedHarmony;
            }
            catch (Exception ex) { Fault = ex.Message; WLog.Line("water pixels: install failed -- " + ex); return false; }
        }

        // --------------------------------------------------------------- the sun's shadow, per pixel (0.8.2)
        //
        // MyBillboardRenderer.BindResourcesCommon(rc) binds the shadow cascades (t16, CASCADES_SM_SLOT) and their
        // comparison sampler (s15, SHADOW_SAMPLER_SLOT) to the VERTEX stage only; the cascade constants (b4) go
        // to every stage. A postfix binds the same two to the pixel stage, through the render context's own
        // stage (MyCommonStage.SetSrv / SetSampler), so the engine's binding cache stays true. A postfix on
        // MyBillboardRenderer.Render (its only caller) unbinds t16 again, so the cascade array is never left on
        // the pixel stage when the next frame's shadow pass draws into it. Read out of VRage.Render11 IL,
        // 2026-10-18. If any of it is missing the water keeps the per-corner shadow (HW_PS_SHADOW not defined).
        // Keen's CalculateShadowFast still reads VS s15. Only water's pixel comparison moves.
        internal const int ShadowSrvSlot = 16, VertexShadowSamplerSlot = 15, ShadowSamplerSlot = 14;
        static readonly object[] ClearShadowSampler = { ShadowSamplerSlot, null };
        internal static void UnbindShadowSampler(object ps) { _setSampler.Invoke(ps, ClearShadowSampler); }
        internal static bool ShadowBound;
        internal static string ShadowFault;
        internal static long ShadowBinds;
        static MethodInfo _getPs, _setSrv, _setSampler, _getCascades, _getArray;
        static FieldInfo _shadows, _shadowSampler;
        static bool _shadowNullNoted;

        /// <summary>Finds every member the pixel-stage shadow needs; game-free (test/HydroGate resolves it against
        /// the game's own VRage.Render11). Missing lists what is not there.</summary>
        internal static List<string> ResolveShadow(Func<string, Type> type, out MethodInfo bind, out MethodInfo render)
        {
            var missing = new List<string>();
            bind = null; render = null;
            Func<string, Type> T = n => { var t = type(n); if (t == null) missing.Add("type " + n); return t; };
            var bb = T("VRageRender.MyBillboardRenderer"); var rcT = T("VRage.Render11.RenderContext.MyRenderContext");
            var stage = T("VRage.Render11.RenderContext.MyCommonStage"); var mgr = T("VRage.Render11.Common.MyManagers");
            var samplers = T("VRage.Render11.Resources.MySamplerStateManager"); var shadowsT = T("VRageRender.MyShadows");
            var cascT = T("VRageRender.MyShadowCascades");
            if (missing.Count > 0) return missing;
            bind = bb.GetMethods(A).FirstOrDefault(x => x.Name == "BindResourcesCommon" && x.GetParameters().Length == 1 && x.GetParameters()[0].ParameterType == rcT && x.GetParameters()[0].Name == "rc");
            var renders = bb.GetMethods(A).Where(x => x.Name == "Render" && x.IsPrivate && x.GetParameters().Length > 0 && x.GetParameters()[0].ParameterType == rcT && x.GetParameters()[0].Name == "rc").ToList();
            render = renders.Count == 1 ? renders[0] : null;
            _getPs = rcT.GetMethod("get_PixelShader", A);
            _setSrv = stage.GetMethods(A).FirstOrDefault(x => x.Name == "SetSrv" && x.GetParameters().Length == 2 && x.GetParameters()[0].ParameterType == typeof(int) && x.GetParameters()[1].ParameterType.Name == "ISrvBindable");
            _setSampler = stage.GetMethods(A).FirstOrDefault(x => x.Name == "SetSampler" && x.GetParameters().Length == 2 && x.GetParameters()[0].ParameterType == typeof(int) && x.GetParameters()[1].ParameterType.Name == "ISamplerState");
            _shadows = mgr.GetField("Shadows", A); _shadowSampler = samplers.GetField("Shadowmap", A);
            _getCascades = shadowsT.GetMethod("get_ShadowCascades", A); _getArray = cascT.GetMethod("get_CascadeShadowmapArray", A);
            if (bind == null) missing.Add("MyBillboardRenderer.BindResourcesCommon(rc)");
            if (render == null) missing.Add("MyBillboardRenderer.Render(rc, ...) (found " + renders.Count + ")");
            if (_getPs == null) missing.Add("MyRenderContext.PixelShader");
            if (_setSrv == null) missing.Add("MyCommonStage.SetSrv(int, ISrvBindable)");
            if (_setSampler == null) missing.Add("MyCommonStage.SetSampler(int, ISamplerState)");
            if (_shadows == null) missing.Add("MyManagers.Shadows");
            if (_shadowSampler == null) missing.Add("MySamplerStateManager.Shadowmap");
            if (_getCascades == null) missing.Add("MyShadows.ShadowCascades");
            if (_getArray == null) missing.Add("MyShadowCascades.CascadeShadowmapArray");
            else if (_setSrv != null && !_setSrv.GetParameters()[1].ParameterType.IsAssignableFrom(_getArray.ReturnType)) missing.Add("the cascade array is not an ISrvBindable");
            if (_shadowSampler != null && _setSampler != null && !_setSampler.GetParameters()[1].ParameterType.IsAssignableFrom(_shadowSampler.FieldType)) missing.Add("the shadow sampler is not an ISamplerState");
            return missing;
        }

        static void TryBindShadow(Harmony harmony)
        {
            try
            {
                MethodInfo bind, render;
                var missing = ResolveShadow(n => AccessTools.TypeByName(n), out bind, out render);
                if (missing.Count > 0) ShadowFault = string.Join(", ", missing);
                else
                {
                    harmony.Patch(bind, postfix: new HarmonyMethod(typeof(Pixels).GetMethod("BindShadowPostfix", BindingFlags.Static | BindingFlags.NonPublic)));
                    harmony.Patch(render, postfix: new HarmonyMethod(typeof(Pixels).GetMethod("UnbindShadowPostfix", BindingFlags.Static | BindingFlags.NonPublic)));
                    ShadowBound = Harmony.GetPatchInfo(bind) != null && Harmony.GetPatchInfo(render) != null;
                    if (!ShadowBound) ShadowFault = "the postfixes did not attach";
                }
            }
            catch (Exception ex) { ShadowFault = ex.Message; ShadowBound = false; }
            WLog.Line(ShadowBound ? "water shadow: the shadow cascades are bound to the billboard pixel stage too (t" + ShadowSrvSlot + ", s" + ShadowSamplerSlot + ") -- the water takes the sun's shadow per pixel, lifted clear of its bed"
                                 : "water shadow: per corner, as the game gives particles -- could not bind the cascades to the pixel stage: " + ShadowFault);
        }

        static void BindShadowPostfix(object rc)
        {
            if (!ShadowBound) return;
            try
            {
                object ps = _getPs.Invoke(rc, null);
                object arr = _getArray.Invoke(_getCascades.Invoke(_shadows.GetValue(null), null), null);
                if (arr == null) { if (!_shadowNullNoted) { _shadowNullNoted = true; WLog.Line("water shadow: the game has no shadow cascades this frame (shadows off?) -- nothing bound"); } return; }
                _setSampler.Invoke(ps, new object[] { ShadowSamplerSlot, _shadowSampler.GetValue(null) });
                _setSrv.Invoke(ps, new object[] { ShadowSrvSlot, arr });
                ShadowBinds++;
            }
            catch (Exception ex) { ShadowBound = false; ShadowFault = ex.Message; WLog.Line("water shadow: binding threw, stopped (until the game restarts the water reads an empty shadow map and is drawn as if in shade): " + ex); }
        }

        static void UnbindShadowPostfix(object rc)
        {
            if (!ShadowBound) return;
            try
            {
                object ps = _getPs.Invoke(rc, null);
                bool probe = ProbeFault == null && ShadowBinds >= ProbeAfter && (ShadowProbes == 0 || ShadowBinds - _lastProbeAt >= ProbeEvery);
                if (probe) { try { ProbeBefore(rc, ps); } catch (Exception ex) { ProbeOff(ex); probe = false; } }
                UnbindShadowSampler(ps);
                _setSrv.Invoke(ps, new object[] { ShadowSrvSlot, null });
                if (probe) { try { ProbeAfterUnbind(ps); } catch (Exception ex) { ProbeOff(ex); } }
            }
            catch (Exception ex) { ShadowBound = false; ShadowFault = ex.Message; WLog.Line("water shadow: unbinding threw, stopped: " + ex); }
        }

        // ------------------------------------------------------------------ the shadow probe (0.8.3)
        //
        // Reads the binding back out of Direct3D itself (the pixel stage's own slot, CommonShaderStage.
        // GetShaderResources), not out of the engine's cache and not out of our own counter: after the billboard
        // pass has drawn, before we unbind, the pixel stage's t16 must be the cascade array (PRESENT), not something
        // else (WRONG) or nothing (MISSING). CONTROL: the vertex stage's t16, which the GAME binds, must be the
        // same array. NEGATIVE CONTROL: after our unbind the pixel stage's t16 must be empty. Not at load: the
        // first reading waits ProbeAfter binds (about 10 s of drawing), then one every ProbeEvery.
        internal const long ProbeAfter = 600, ProbeEvery = 3600;
        internal static long ShadowProbes, ShadowPresent, ShadowWrong, ShadowMissing, ShadowControlBad, ShadowNotCleared;
        static long _lastProbeAt;
        static FieldInfo _stageField;
        static MethodInfo _getSrvs;
        static object _vs; static MethodInfo _getVs;

        static IntPtr Native(object o)
        {
            if (o == null) return IntPtr.Zero;
            var p = o.GetType().GetProperty("NativePointer", BindingFlags.Instance | BindingFlags.Public);
            return p != null ? (IntPtr)p.GetValue(o, null) : IntPtr.Zero;
        }

        /// <summary>The view Direct3D holds in one slot of a stage (released again at once), as a pointer.</summary>
        static IntPtr Slot(object stage, int slot)
        {
            if (_stageField == null) _stageField = stage.GetType().BaseType != null ? FindField(stage.GetType(), "m_shaderStage") : null;
            object css = _stageField != null ? _stageField.GetValue(stage) : null;
            if (css == null) throw new InvalidOperationException("the stage's m_shaderStage could not be read");
            if (_getSrvs == null) _getSrvs = css.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public).FirstOrDefault(x => x.Name == "GetShaderResources" && x.GetParameters().Length == 2 && x.ReturnType.IsArray);
            if (_getSrvs == null) throw new InvalidOperationException("CommonShaderStage.GetShaderResources(int, int) not found");
            var arr = (Array)_getSrvs.Invoke(css, new object[] { slot, 1 });
            object v = arr != null && arr.Length > 0 ? arr.GetValue(0) : null;
            IntPtr p = Native(v);
            var d = v as IDisposable; if (d != null) d.Dispose();
            return p;
        }

        static FieldInfo FindField(Type t, string name)
        {
            for (; t != null; t = t.BaseType) { var f = t.GetField(name, A); if (f != null) return f; }
            return null;
        }

        static IntPtr CascadeSrv()
        {
            object arr = _getArray.Invoke(_getCascades.Invoke(_shadows.GetValue(null), null), null);
            if (arr == null) return IntPtr.Zero;
            var p = arr.GetType().GetProperty("Srv", A) ?? arr.GetType().GetInterfaces().Select(i => i.GetProperty("Srv")).FirstOrDefault(x => x != null);
            return p != null ? Native(p.GetValue(arr, null)) : IntPtr.Zero;
        }

        static void ProbeBefore(object rc, object ps)
        {
            _lastProbeAt = ShadowBinds; ShadowProbes++;
            IntPtr want = CascadeSrv(), got = Slot(ps, ShadowSrvSlot);
            if (_getVs == null) _getVs = rc.GetType().GetMethod("get_VertexShader", A);
            IntPtr vs = Slot(_getVs.Invoke(rc, null), ShadowSrvSlot);
            string verdict = got == IntPtr.Zero ? "MISSING" : got == want ? "PRESENT" : "WRONG";
            if (verdict == "PRESENT") ShadowPresent++; else if (verdict == "WRONG") ShadowWrong++; else ShadowMissing++;
            bool control = vs == want && want != IntPtr.Zero;
            if (!control) ShadowControlBad++;
            if (ShadowProbes <= 3 || verdict != "PRESENT" || !control)
                WLog.Line("water shadow probe " + ShadowProbes + " (after " + ShadowBinds + " binds, read back from Direct3D after the billboards drew): pixel stage t" + ShadowSrvSlot + " " + verdict
                         + (verdict == "WRONG" ? " (holds 0x" + got.ToString("x") + ", the cascades are 0x" + want.ToString("x") + ")" : "")
                         + "; control, the game's own vertex-stage t" + ShadowSrvSlot + ": " + (control ? "the same cascades" : vs == IntPtr.Zero ? "EMPTY" : "something else (0x" + vs.ToString("x") + ")"));
        }

        static void ProbeAfterUnbind(object ps)
        {
            IntPtr left = Slot(ps, ShadowSrvSlot);
            if (left != IntPtr.Zero) { ShadowNotCleared++; WLog.Line("water shadow probe " + ShadowProbes + ": negative control FAILED -- the pixel stage still holds 0x" + left.ToString("x") + " after the unbind"); }
            else if (ShadowProbes <= 3) WLog.Line("water shadow probe " + ShadowProbes + ": negative control -- after the unbind the pixel stage's t" + ShadowSrvSlot + " is empty");
        }

        internal static string ProbeFault;
        static void ProbeOff(Exception ex)
        {
            var inner = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
            ProbeFault = inner.Message;
            WLog.Line("water shadow probe: could not read the binding back, the probe is off (the shadow itself is unaffected): " + inner);
        }

        internal static string ShadowProbeStatus()
        {
            if (ProbeFault != null && ShadowBound) return "sun shadow per pixel: bound " + ShadowBinds + "x; probe OFF (" + ProbeFault + ")";
            if (!ShadowBound) return "sun shadow per corner" + (ShadowFault != null ? " (" + ShadowFault + ")" : "");
            return "sun shadow per pixel: bound " + ShadowBinds + "x; read back from Direct3D " + ShadowProbes + "x: " + ShadowPresent + " present, " + ShadowWrong + " wrong, " + ShadowMissing + " missing"
                 + (ShadowControlBad > 0 ? ", control bad " + ShadowControlBad + "x" : "") + (ShadowNotCleared > 0 ? ", NOT cleared after the pass " + ShadowNotCleared + "x" : "")
                 + (ShadowProbes == 0 ? " (the first reading waits " + ProbeAfter + " binds)" : "");
        }

        /// <summary>Hopeless Water's patch is on the same compiler: ours must step aside. (Water itself never steps aside: the
        /// patch it would find is its own. With the handshake two patches only happen with an older build of either.)</summary>
        static bool WaterAlsoPatched()
        {
            if (_myHarmony == WaterHarmony) return false;
            try
            {
                var info = Harmony.GetPatchInfo(_m.Compile5);
                if (info == null) return false;
                foreach (var o in info.Owners) if (o == WaterHarmony) return true;
            }
            catch { }
            return false;
        }

        static string _hash;
        /// <summary>The first 16 hex digits of the SHA-256 of the water shader this plugin carries.</summary>
        internal static string ShaderHash()
        {
            if (_hash != null) return _hash;
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                var h = sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(Water()));
                var sb = new System.Text.StringBuilder(); for (int i = 0; i < 8; i++) sb.Append(h[i].ToString("x2"));
                return _hash = sb.ToString();
            }
        }

        internal static string Water()
        {
            using (var s = WLog.Open(WLog.ShaderResource))
            {
                if (s == null) throw new InvalidOperationException("embedded BillboardWater.hlsli is missing from the DLL");
                using (var r = new StreamReader(s)) return WithGridWaterMask(r.ReadToEnd());
            }
        }

        internal static string WithGridWaterMask(string shader)
        {
            using (var s = WLog.Open("HopelessWater.shaders.GridWaterMask.hlsli"))
            {
                if (s == null) throw new InvalidOperationException("embedded GridWaterMask.hlsli is missing from the DLL");
                using (var r = new StreamReader(s))
                    return shader.Replace("#include \"GridWaterMask.hlsli\"", r.ReadToEnd());
            }
        }

        /// <summary>
        /// The game's billboard shader with the water added: our functions before its pixel shader, and a
        /// branch for water billboards at the top of the pixel shader's body. Game-free (the offline gate
        /// compiles exactly this). Null, with the reason, if the file is not shaped as expected.
        /// </summary>
        internal static string Patch(string original, string water, out string why) { return Patch(original, water, false, out why); }

        /// <summary>The game's own output line the lightning remap goes before (Revale's visual33 anchor, read from the game's file).</summary>
        internal const string LightningAnchor = "#ifdef OIT\n\tTransparentColorOutput(resultColor, linearDepth, vertex.position.z, 1.0f, accumTarget, coverageTarget);";
        /// <summary>Whether the last Patch found that anchor (and so remaps the bolt under water).</summary>
        internal static bool LightningHook;

        /// <summary>As above; pixelShadow adds HW_PS_SHADOW: the water takes the sun's shadow per pixel from the
        /// cascades Hydro binds to the pixel stage (BindShadow), instead of per corner from the vertex stage.</summary>
        internal static string Patch(string original, string water, bool pixelShadow, out string why)
        {
            why = null;
            string src = original.Replace("\r\n", "\n");
            if (src.Contains(Marker)) { why = "already patched"; return null; }
            int last = src.LastIndexOf("__pixel_shader(", StringComparison.Ordinal);
            int first = src.IndexOf("void __pixel_shader(", StringComparison.Ordinal);
            if (first < 0 || last < 0) { why = "no __pixel_shader"; return null; }
            foreach (var need in new[] { "struct VsOut", "BillboardBuffer", "struct BillboardData", "AlphaCutout", "wposition", "SoftParticleDistanceScale", "TransparentColorOutput", "accumTarget", "coverageTarget" })
                if (!src.Contains(need)) { why = "the game's shader has no '" + need + "'"; return null; }
            // 0.14.0 (Revale's visual33): the game's weather lightning (WeaponLaser, Color 100,100,100,1000) turns dark in the
            // underwater transparent composite; only that exact signature, only under our water, is remapped to bounded cool light
            // (HW_UnderwaterLightning). Unlike Revale's, a changed anchor costs only this remap, not the water: LightningHook says.
            LightningHook = src.Contains(LightningAnchor);
            if (LightningHook)
                src = src.Replace(LightningAnchor, "    resultColor = HW_UnderwaterLightning(resultColor, BillboardBuffer[vertex.index].Color);\n" + LightningAnchor);
            last = src.LastIndexOf("__pixel_shader(", StringComparison.Ordinal);
            first = src.IndexOf("void __pixel_shader(", StringComparison.Ordinal);
            int brace = src.IndexOf('{', last);
            if (brace < 0) { why = "no body after __pixel_shader"; return null; }
            // Insert our functions before the pixel shader's signature block (before its '#ifdef OIT' if any).
            int sig = src.LastIndexOf("#ifdef OIT", first, StringComparison.Ordinal);
            int insertAt = sig >= 0 && first - sig < 120 ? sig : src.LastIndexOf('\n', first) + 1;
            const string branch = @"
    // " + Marker + @": water billboards (marked AlphaCutout < -0.5) are drawn by HW_WaterPixel.
    // The pixel's footprint is a screen derivative: taken here, outside any branch.
    accumTarget = 0;
#ifdef OIT
    coverageTarget = 0;
#endif
    float hwFootprint = length(fwidth(vertex.wposition));
#ifndef HW_GPU_SURFACE
    bool hwDry = BillboardBuffer[vertex.index].AlphaCutout < -0.5 &&
                 BillboardBuffer[vertex.index].AlphaCutout > -3.0 &&
                 HW_DrySurface(vertex.wposition);
#endif
    // 0.9.0 (Revale's visual5): below -8 the receiver caustics (AdditiveBottom, which binds the scene's depth);
    // -3 .. -8 the soft procedural sprites (-3.5 wake froth, -4 spray, -4.1 rain impact, -4.5 particulates, -5.5 helmet lamp,
    // -6 sun shafts, -7 underwater veil; 0.14.0: Revale's visual43 set).
    if (BillboardBuffer[vertex.index].AlphaCutout < -8.0f)
    {
        accumTarget = HW_ReceiverCaustics(vertex);
#ifdef OIT
        coverageTarget = 0;
#endif
        return;
    }
    // 2026-10-21: the ice (-7.75), a sheet over frozen water (Ice.cs)
    if (BillboardBuffer[vertex.index].AlphaCutout < -7.6f && BillboardBuffer[vertex.index].AlphaCutout > -7.9f)
    {
        float4 hwIce = HW_IcePixel(vertex, hwFootprint);
        float hwIceDepth = linearize_depth(vertex.position.z, frame_.Environment.projection_matrix);
#ifdef OIT
        TransparentColorOutput(hwIce, hwIceDepth, vertex.position.z, 1.0f, accumTarget, coverageTarget);
#else
        float4 hwIceCoverage;
        TransparentColorOutput(hwIce, hwIceDepth, vertex.position.z, 1.0f, accumTarget, hwIceCoverage);
#endif
        return;
    }
    // 2026-11-01: the sprites are compiled only into the variants they can be drawn with. The game picks the variant from the
    // material (MyBillboardRenderer: ALPHA_CUTOUT = MyTransparentMaterial.AlphaCutout) and the heat-map debug view
    // (DEBUG_UNIFORM_ACCUM); every water material is made with alphaCutout false (OpticsCheck checks the source), so those
    // variants never see a sprite. Measured: the fresh compile on the owner's PC had grown to 1133.5 s for 63 variants.
    // 2026-11-03: and only without LIT_PARTICLE. The game sets LIT_PARTICLE from the material's CanBeAffectedByOtherLights
    // (MyBillboardRenderer, decompiled), and every material that draws a marker under -3 is made with it false (Revale's
    // VisualSupport sprites, Hydro's Effects -- rain, spray, motes, shafts --, the leak bubbles, the volume look; OpticsCheck
    // checks the source). The lit water materials draw only the wind codes (-1..-2), the surf (-2.5/-2.75), the ice (-7.75) and
    // the receiver caustics (under -8), all routed above or below this block. MEASURED: the sprite code is 28 s of a 37 s compile
    // per variant under wine; this halves the variants that carry it (16 -> 8 of the game's 63).
#if !defined(ALPHA_CUTOUT) && !defined(DEBUG_UNIFORM_ACCUM) && !defined(LIT_PARTICLE)
    if (BillboardBuffer[vertex.index].AlphaCutout < -3.0f)
    {
        // 2026-10-31: the particles' one full-screen sprite (UnderParticles.Marker -6.25) sits inside the shafts' band; it is NOT a
        // shaft. Routed as one, HW_VisualSprite skipped HW_UnderParticles and the sprite's constants (the eye's cell fractions) were
        // added over the whole screen as colour: the owner's pink flashes (15:04 video). It goes through the normal sprite output.
        bool hwParticles = BillboardBuffer[vertex.index].AlphaCutout < -6.1f && BillboardBuffer[vertex.index].AlphaCutout > -6.4f;
        bool hwShaft = !hwParticles && BillboardBuffer[vertex.index].AlphaCutout < -5.0f && BillboardBuffer[vertex.index].AlphaCutout > -6.5f;
        float4 hwSprite = HW_VisualSprite(vertex, hwShaft);
        float hwSpriteDepth = linearize_depth(vertex.position.z, frame_.Environment.projection_matrix);
        if (hwShaft) {
            accumTarget = hwSprite;
#ifdef OIT
            coverageTarget = 0;
#endif
        } else {
#ifdef OIT
            TransparentColorOutput(hwSprite, hwSpriteDepth, vertex.position.z, 1.0f, accumTarget, coverageTarget);
#else
            float4 hwSpriteCoverage;
            TransparentColorOutput(hwSprite, hwSpriteDepth, vertex.position.z, 1.0f, accumTarget, hwSpriteCoverage);
#endif
        }
        return;
    }
#endif
    // 0.11.0 the surf (-2.5 foam over the sea, -2.75 swash on the beach), between the water's wind codes (-1 .. -2)
    // and the sprites (under -3).
    if (BillboardBuffer[vertex.index].AlphaCutout < -2.25f && BillboardBuffer[vertex.index].AlphaCutout > -2.95f)
    {
        float hwLinearS = linearize_depth(vertex.position.z, frame_.Environment.projection_matrix);
        bool hwSwash = BillboardBuffer[vertex.index].AlphaCutout < -2.625f;
        // the swash lies a few cm over the sand: the soft edge (1.5 m) would fade it out; the foam keeps the water's
        float4 hwSurf = hwSwash ? HW_SwashPixel(vertex, hwFootprint) : HW_SoftEdge(vertex, hwLinearS, HW_SurfPixel(vertex, hwFootprint));
#ifndef HW_GPU_SURFACE
        if (hwDry) discard;
#endif
#ifdef OIT
        TransparentColorOutput(hwSurf, hwLinearS, vertex.position.z, 1.0f, accumTarget, coverageTarget);
#else
        float4 hwSurfCoverage;
        TransparentColorOutput(hwSurf, hwLinearS, vertex.position.z, 1.0f, accumTarget, hwSurfCoverage);
#endif
        return;
    }
    if (BillboardBuffer[vertex.index].AlphaCutout < -0.5f)
    {
        float hwLinear = linearize_depth(vertex.position.z, frame_.Environment.projection_matrix);
        float4 hwColor = HW_SoftEdge(vertex, hwLinear, HW_WaterPixel(vertex, hwLinear, hwFootprint));
#ifndef HW_GPU_SURFACE
        // Room draining draws its own interior volume while the water level falls.
        if (hwDry && BillboardBuffer[vertex.index].Color.b <= 500) discard;
#endif
#ifdef OIT
        TransparentColorOutput(hwColor, hwLinear, vertex.position.z, 1.0f, accumTarget, coverageTarget);
#else
        float4 hwCoverage;
        TransparentColorOutput(hwColor, hwLinear, vertex.position.z, 1.0f, accumTarget, hwCoverage);
#endif
        return;
    }
";
            var sb = new StringBuilder();
            sb.Append("// ").Append(Marker).Append(": generated at run time from the game's ").Append(GameFile).Append(" -- do not edit\n");
            sb.Append(src, 0, insertAt);
            sb.Append("\n// ---- ").Append(Marker).Append(" (BillboardWater.hlsli) ----\n");
            if (pixelShadow) sb.Append("#define HW_PS_SHADOW\n");
            sb.Append(water.Replace("\r\n", "\n")).Append("\n// ---- end ----\n\n");
            sb.Append(src, insertAt, brace + 1 - insertAt);
            sb.Append(branch);
            sb.Append(src, brace + 1, src.Length - brace - 1);
            return sb.ToString();
        }

        static bool IsBillboardPixel(string filepath, object profile)
        {
            if (filepath == null || profile == null || profile.ToString() != "ps_5_0") return false;
            string f = filepath.Replace('\\', '/');
            return f.EndsWith("/" + GameFile, StringComparison.OrdinalIgnoreCase);
        }

        internal static string MacroKey(object macros)
        {
            var arr = macros as Array;
            if (arr == null) return "";
            var parts = new List<string>();
            foreach (var mac in arr)
            {
                var t = mac.GetType();
                var n = t.GetField("Name"); var d = t.GetField("Definition");
                parts.Add((n != null ? n.GetValue(mac) : "") + "=" + (d != null ? d.GetValue(mac) : ""));
            }
            parts.Sort(StringComparer.Ordinal);
            return string.Join(";", parts);
        }

        // --------------------------------------------------------------- any thread that compiles

        static bool CompilePrefix(string filepath, object macros, object profile, string sourceDescriptor, bool invalidateCache, ref byte[] __result)
        {
            if (WaterAlsoPatched())
            {
                if (!_steppedAside) { _steppedAside = true; WLog.Line("water pixels: Hopeless Water patched the compiler too -- Hopeless Hydro's patch (and its fog) steps aside"); }
                return true;
            }
            // 0.10.0: every other compile goes to the engine-fog patch (Revale's visual9-13, FogShader.cs); it compiles
            // its own copy only for shaders that reach Lighting/Fog.hlsli or the voxel pixel shaders, else the game's.
            FogShader.NoteRoot(filepath, sourceDescriptor);
            if (!IsBillboardPixel(filepath, profile)) return FogShader.Prefix(filepath, macros, profile, sourceDescriptor, invalidateCache, ref __result, _compile11);
            if (Fault != null) return true;
            _gameFilepath = filepath; _pixelProfile = profile;            // 2026-10-25 what the background compiles need
            // 0.14.0 (Revale's visual34): in the menu, before the paced start, the game's own variants compile untouched.
            if (!_startupCompilation && InMenu)
            {
                Interlocked.Exchange(ref _lastVanillaCompile, _startupClock.ElapsedMilliseconds);
                // v0.2.5: when FogShader is owned by RevRenderBus, pass vanilla Billboards.hlsl directly to _compile11
                // so RevRenderBus does not waste time flattening 63 menu billboard variants that Pixels replaces moments later.
                if (FogShader.BusOwned && _compile11 != null)
                {
                    try
                    {
                        var vargs = new object[] { filepath, macros, profile, sourceDescriptor, true, invalidateCache, false, null, null, false, false };
                        var vbytes = (byte[])_compile11.Invoke(null, vargs);
                        if (vbytes != null) { __result = vbytes; return false; }
                    }
                    catch { }
                }
                return true;
            }
            // 2026-10-25 compiled already in the background (BackgroundStart): hand it over; one still compiling there is waited for
            // rather than compiled twice. A failed one falls through and is compiled here, as before.
            {
                string pk = MacroKey(macros); PreJob job;
                lock (_preLock) _pre.TryGetValue(pk, out job);
                if (job != null)                                    // compiled this session from the current file: good whatever the cache flag says
                {
                    job.Done.Wait();
                    if (job.Bytes != null)
                    {
                        lock (_lock) _ours.Add(pk);
                        Interlocked.Increment(ref OurCompiles); Interlocked.Increment(ref PreUsed);
                        __result = job.Bytes;
                        _checkPending = true;
                        return false;
                    }
                }
            }
            try
            {
                string ours = EnsurePatched(filepath);
                if (ours == null) return true;
                var args = new object[] { ours, macros, profile, "HopelessHydro/Billboards.hlsl", true, invalidateCache, false, null, null, false, false };   // optimised, as the game compiles its own
                var bytes = (byte[])_compile11.Invoke(null, args);
                string key = MacroKey(macros);
                if (bytes == null)
                {
                    Interlocked.Increment(ref OurFailures);
                    LastError = key + ": " + (args[7] as string);
                    WLog.Line("water pixels: our billboard shader FAILED for [" + key + "] -- the game's own is used for it:\n" + (args[7] as string));
                    _ownActive = false;
                    return true;                                   // the game compiles its own: particles keep working
                }
                lock (_lock) _ours.Add(key);
                Interlocked.Increment(ref OurCompiles);
                __result = bytes;
                if (OurCompiles <= 2 || !string.IsNullOrEmpty(args[7] as string) && OurCompiles <= 4)
                    WLog.Line("water pixels: billboard shader [" + key + "] compiled with the water (" + bytes.Length + " B" + ((bool)args[6] ? ", from the cache" : "") + ")" + (string.IsNullOrEmpty(args[7] as string) ? "" : ": " + args[7]));
                _checkPending = true;
                return false;
            }
            catch (Exception ex)
            {
                var inner = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
                Interlocked.Increment(ref OurFailures);
                LastError = inner.Message;
                WLog.Line("water pixels: compiling ours threw -- the game's own is used: " + inner);
                return true;
            }
        }

        /// <summary>The game's billboard file with the water added, written once (any thread); null (and Fault) if it cannot be.</summary>
        static string EnsurePatched(string filepath)
        {
            lock (_lock)
            {
                if (_patched == null || _patchedFor != filepath)
                {
                    string why;
                    string text = Patch(File.ReadAllText(filepath), Water(), ShadowBound, out why);
                    if (text == null) { Fault = "could not add the water to " + GameFile + ": " + why; WLog.Line("water pixels: OFF -- " + Fault); return null; }
                    string path = Path.Combine(_folder, "Billboards.hlsl");
                    if (!File.Exists(path) || File.ReadAllText(path) != text) File.WriteAllText(path, text);
                    _patched = path; _patchedFor = filepath;
                    WLog.Line("water pixels: " + GameFile + " (" + new FileInfo(filepath).Length + " B) + the water -> " + path);
                }
                return _patched;
            }
        }

        // --------------------------------------------------------------- 2026-10-25 THE BACKGROUND START
        // Owner: "the initial water compile keeps freezing the game". Measured: one billboard variant with the water takes the game's
        // compiler 9-18 s on his machine (26 s here under wine), and the paced start compiled them ON THE RENDER THREAD, one per
        // 180 ms: 63 variants held the frame for ten minutes (Windows ghosts the window past 5 s; Revale's KeepAwake stops the
        // ghost, not the stall). Read from the game: MyShaderCompiler.Compile keeps its macro list [ThreadStatic] and the game's own
        // cache builder (MyShaderCacheGenerator) calls it inside Parallel.For -- it is made to run on many threads. So the variants
        // compile on background threads, several at once, below normal priority, and the render thread only hands each finished
        // one to the engine (the prefix returns its bytes at once). A variant the background could not compile is compiled on the
        // render thread as before.
        internal sealed class PreJob { public readonly ManualResetEventSlim Done = new ManualResetEventSlim(false); public byte[] Bytes; public string Message, Key; public object Macros; }
        static readonly Dictionary<string, PreJob> _pre = new Dictionary<string, PreJob>(StringComparer.Ordinal);
        static readonly object _preLock = new object();
        static volatile string _gameFilepath; static volatile object _pixelProfile;
        internal static int PreUsed, PreDone, PreTotal, PreFailed, PreThreads;
        static long _preStartMs;

        /// <summary>The billboard file and the pixel profile, even when the game compiled its menu shaders before this patch attached.</summary>
        static void EnsureCompileTarget()
        {
            if (_pixelProfile == null)
            {
                var profile = AccessTools.TypeByName("VRageRender.MyShaderProfile");
                if (profile != null) _pixelProfile = Enum.Parse(profile, "ps_5_0");
            }
            if (_gameFilepath != null) return;
            var compiler = AccessTools.TypeByName("VRageRender.MyShaderCompiler");
            var pathProp = compiler != null ? compiler.GetProperty("ShadersPath", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic) : null;
            string root = pathProp != null ? pathProp.GetValue(null, null) as string : null;
            if (root == null) return;
            string path = Path.Combine(root, GameFile.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(path)) return;
            _gameFilepath = path;
            WLog.Line("water pixels: billboard shader taken from the game's shader folder, so the variants can compile off the render thread");
        }

        /// <summary>Render thread, once, with the variants the paced start will hand over: start compiling them all.</summary>
        static void BackgroundStart(List<KeyValuePair<string, object>> sets)
        {
            EnsureCompileTarget();
            string file = _gameFilepath; object prof = _pixelProfile;
            if (file == null || prof == null || _compile11 == null || sets.Count == 0) { WLog.Line("water pixels: background start not run (" + (file == null ? "no billboard compile seen yet" : "nothing to do") + "); the paced start compiles on the render thread"); return; }
            var jobs = new System.Collections.Concurrent.ConcurrentQueue<PreJob>();
            lock (_preLock)
                foreach (var kv in sets)
                {
                    if (_pre.ContainsKey(kv.Key)) continue;
                    var j = new PreJob { Key = kv.Key, Macros = kv.Value };
                    _pre[kv.Key] = j; jobs.Enqueue(j);
                }
            Interlocked.Add(ref PreTotal, jobs.Count); PreThreads = Math.Max(1, Math.Min(8, Environment.ProcessorCount / 2));
            _preStartMs = _startupClock.ElapsedMilliseconds;
            WLog.Line("water pixels: " + jobs.Count + " billboard variants compiling in the background on " + PreThreads + " threads (the game's compiler, below normal priority); the render thread only hands them over");
            for (int i = 0; i < PreThreads; i++)
            {
                var th = new Thread(() =>
                {
                    PreJob j;
                    while (jobs.TryDequeue(out j))
                    {
                        try
                        {
                            string ours = EnsurePatched(file);
                            if (ours != null)
                            {
                                var args = new object[] { ours, j.Macros, prof, "HopelessHydro/Billboards.hlsl", true, false, false, null, null, false, false };
                                j.Bytes = (byte[])_compile11.Invoke(null, args);
                                j.Message = args[7] as string;
                            }
                        }
                        catch (Exception ex) { var inner = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex; j.Message = inner.Message; j.Bytes = null; }
                        finally
                        {
                            if (j.Bytes == null) { Interlocked.Increment(ref PreFailed); WLog.Line("water pixels: background compile of [" + j.Key + "] failed -- the render thread will compile it: " + j.Message); }
                            j.Done.Set();
                            if (Interlocked.Increment(ref PreDone) == PreTotal)
                                WLog.Line("water pixels: background start done -- " + PreTotal + " variants in " + ((_startupClock.ElapsedMilliseconds - _preStartMs) / 1000.0).ToString("0.0") + " s on " + PreThreads + " threads, " + PreFailed + " failed");
                        }
                    }
                }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Hopeless water shaders " + i };
                th.Start();
            }
        }

        /// <summary>The paced start's next variant: true when the background has it ready (or has no job for it, or failed it:
        /// then it compiles on the render thread as before), false while it is still compiling.</summary>
        static bool PreReady(string key)
        {
            PreJob j; lock (_preLock) _pre.TryGetValue(key, out j);
            return j == null || j.Done.IsSet;
        }

        // --------------------------------------------------------------- render thread

        /// <summary>Render thread, before a message: make every billboard pixel shader ours (once for those
        /// compiled before the patch), and say whether they all are.</summary>
        /// <summary>Render thread, once (0.10.0, Revale's visual9): pixel shaders that use Lighting/Fog.hlsli (or are the
        /// voxel pixel shaders) and were compiled before the patch are compiled again, through the prefix, so as ours.
        /// Vertex/compute shaders compiled earlier are not revisited.</summary>
        static void RecompileFog()
        {
            FogShader.RecompilePending = false;
            if (FogShader.Fault != null) return;
            int redone = 0, seen = 0;
            try
            {
                var keyToId = (IDictionary)_m.KeyToId.GetValue(null);
                object freelist = _m.ShadersFreelist.GetValue(null);
                var data = (Array)freelist.GetType().GetMethod("get_Data", A).Invoke(freelist, null);
                var todo = new List<KeyValuePair<object, object>>();
                lock (keyToId)
                {
                    foreach (DictionaryEntry e in keyToId)
                    {
                        string file = ((MyStringId)_m.KeyFileId.GetValue(e.Key)).String.Replace('\\', '/');
                        if (string.Equals(file, GameFile, StringComparison.OrdinalIgnoreCase)) continue;
                        if (!FogShader.Uses(file)) continue;
                        seen++;
                        if (!FogShader.IsOurs(file, _m.KeyMacros.GetValue(e.Key))) todo.Add(new KeyValuePair<object, object>(e.Key, e.Value));
                    }
                }
                foreach (var kv in todo)
                {
                    int idx = (int)_m.IdIndex.GetValue(kv.Value);
                    object info = data.GetValue(idx);
                    var fShader = info.GetType().GetField("Shader", A); var fInfo = info.GetType().GetField("InfoId", A);
                    object ci = _m.GetCompilationInfo.Invoke(null, new[] { fInfo.GetValue(info) });
                    var args = new object[] { ci, null };
                    _m.Init.Invoke(null, args);                    // compiles through our prefix
                    if (args[1] == null) continue;
                    object old = fShader.GetValue(info);
                    fShader.SetValue(info, args[1]);
                    data.SetValue(info, idx);
                    var d = old as IDisposable; if (d != null) d.Dispose();
                    redone++;
                }
                Interlocked.Add(ref FogShader.Recompiled, redone);
                WLog.Line("fog: " + seen + " pixel shader(s) use the fog or are voxel pixel shaders; " + redone + " compiled again on the render thread");
            }
            catch (Exception ex) { WLog.Line("fog: recompiling the fog pixel shaders failed (water pixels unaffected) -- " + ex); }
        }

        internal static void RenderTick()
        {
            if (!_startupCompilation && InMenu) return;          // 0.14.0: the menu paints first (ShaderProgress starts us)
            if (FogShader.RecompilePending && _m != null && FogShader.Root != null && Mine) RecompileFog();
            if (!_checkPending || _m == null || Fault != null) return;
            try
            {
                // 0.14.0 (Revale's visual34): one billboard variant every 180 ms while the progress screen shows the count.
                if (_startupCompilation && !_startupFinished)
                {
                    if (_startupQueue == null)
                    {
                        var queue = new Queue<KeyValuePair<object, object>>();
                        var all = (IDictionary)_m.KeyToId.GetValue(null);
                        lock (all)
                            foreach (DictionaryEntry e in all)
                            {
                                var file = (MyStringId)_m.KeyFileId.GetValue(e.Key);
                                string key = MacroKey(_m.KeyMacros.GetValue(e.Key));
                                bool mine; lock (_lock) mine = _ours.Contains(key);
                                if (!mine && string.Equals(file.String.Replace('\\', '/'), GameFile, StringComparison.OrdinalIgnoreCase)) queue.Enqueue(new KeyValuePair<object, object>(e.Key, e.Value));
                            }
                        _startupQueue = queue; StartupTotal = queue.Count;
                        WLog.Line("water pixels: " + StartupTotal + " billboard variants staged for the paced start (the progress screen shows the count)");
                        var sets = new List<KeyValuePair<string, object>>();
                        foreach (var e in queue) { object mac = _m.KeyMacros.GetValue(e.Key); sets.Add(new KeyValuePair<string, object>(MacroKey(mac), mac)); }
                        BackgroundStart(sets);
                    }
                    if (_startupQueue.Count > 0)
                    {
                        if (_startupClock.ElapsedMilliseconds < _nextStartupCompile) return;
                        string headKey = MacroKey(_m.KeyMacros.GetValue(_startupQueue.Peek().Key));
                        if (!PreReady(headKey)) return;                 // still compiling in the background: the frame goes on
                        PreJob headJob; lock (_preLock) _pre.TryGetValue(headKey, out headJob);
                        // a variant the background has: no wait after it; one the render thread must compile: 180 ms after, as before
                        _nextStartupCompile = _startupClock.ElapsedMilliseconds + (headJob != null && headJob.Bytes != null ? 0 : 180);
                        var kv0 = _startupQueue.Dequeue();
                        object freelist0 = _m.ShadersFreelist.GetValue(null);
                        var data0 = (Array)freelist0.GetType().GetMethod("get_Data", A).Invoke(freelist0, null);
                        int idx0 = (int)_m.IdIndex.GetValue(kv0.Value);
                        object info0 = data0.GetValue(idx0);
                        var fShader0 = info0.GetType().GetField("Shader", A); var fInfo0 = info0.GetType().GetField("InfoId", A);
                        object ci0 = _m.GetCompilationInfo.Invoke(null, new[] { fInfo0.GetValue(info0) });
                        var args0 = new object[] { ci0, null };
                        _m.Init.Invoke(null, args0);                   // compiles through our prefix
                        if (args0[1] != null)
                        {
                            object old0 = fShader0.GetValue(info0);
                            fShader0.SetValue(info0, args0[1]); data0.SetValue(info0, idx0);
                            var d0 = old0 as IDisposable; if (d0 != null) d0.Dispose();
                            Interlocked.Increment(ref Recompiled);
                        }
                        if (_startupQueue.Count > 0) return;
                    }
                    _startupQueue = null;
                }
                _checkPending = false;
                var keyToId = (IDictionary)_m.KeyToId.GetValue(null);
                object freelist = _m.ShadersFreelist.GetValue(null);
                var data = (Array)freelist.GetType().GetMethod("get_Data", A).Invoke(freelist, null);
                var todo = new List<KeyValuePair<object, object>>();
                int total = 0, ours = 0;
                lock (keyToId)
                {
                    foreach (DictionaryEntry e in keyToId)
                    {
                        var file = (MyStringId)_m.KeyFileId.GetValue(e.Key);
                        if (!string.Equals(file.String.Replace('\\', '/'), GameFile, StringComparison.OrdinalIgnoreCase)) continue;
                        total++;
                        string key = MacroKey(_m.KeyMacros.GetValue(e.Key));
                        bool mine; lock (_lock) mine = _ours.Contains(key);
                        if (mine) ours++; else todo.Add(new KeyValuePair<object, object>(e.Key, e.Value));
                    }
                }
                // 2026-10-25 not on the render thread either here (no paced start: straight into a world, or no progress screen): the
                // variants still to do compile in the background, and are handed over once all are ready
                if (todo.Count > 0 && _gameFilepath != null)
                {
                    var sets = new List<KeyValuePair<string, object>>(); bool waiting = false;
                    foreach (var kv in todo)
                    {
                        object mac = _m.KeyMacros.GetValue(kv.Key); string k = MacroKey(mac);
                        PreJob j; lock (_preLock) _pre.TryGetValue(k, out j);
                        if (j == null) sets.Add(new KeyValuePair<string, object>(k, mac)); else if (!j.Done.IsSet) waiting = true;
                    }
                    if (sets.Count > 0) { BackgroundStart(sets); waiting = true; }
                    if (waiting) { _checkPending = true; return; }
                }
                foreach (var kv in todo)
                {
                    int idx = (int)_m.IdIndex.GetValue(kv.Value);
                    object info = data.GetValue(idx);
                    var fShader = info.GetType().GetField("Shader", A); var fInfo = info.GetType().GetField("InfoId", A);
                    object ci = _m.GetCompilationInfo.Invoke(null, new[] { fInfo.GetValue(info) });
                    var args = new object[] { ci, null };
                    _m.Init.Invoke(null, args);                    // compiles through our prefix
                    if (args[1] == null) continue;
                    string key = MacroKey(_m.KeyMacros.GetValue(kv.Key));
                    bool mine; lock (_lock) mine = _ours.Contains(key);
                    object old = fShader.GetValue(info);
                    fShader.SetValue(info, args[1]);
                    data.SetValue(info, idx);                      // the slot is a struct: write it back
                    var d = old as IDisposable; if (d != null) d.Dispose();
                    Interlocked.Increment(ref Recompiled);
                    if (mine) ours++;
                }
                BillboardShaders = total;
                _ownActive = total > 0 && ours == total && Fault == null;
                WLog.Line("water pixels: " + ours + " of " + total + " billboard pixel shaders carry the water" + (todo.Count > 0 ? " (" + todo.Count + " compiled again on the render thread)" : "")
                         + (_ownActive ? " -- the water is drawn per pixel" : " -- the water keeps its debug colours" + (LastError != null ? " (" + LastError + ")" : "")));
                _startupFinished = true;
            }
            catch (Exception ex)
            {
                _ownActive = false; Fault = "recompile failed: " + ex.Message;
                _startupFinished = true;
                WLog.Line("water pixels: OFF -- " + ex);
            }
        }

        internal static string Status()
        {
            if (Owner == "Hopeless Water") return "water pixels: drawn by Hopeless Water's shader -- " + (Active ? "on" : "not active");
            if (Owner != null && !Mine) return "water pixels: drawn by " + Owner + "'s patch -- " + (Active ? "on" : "not active") + (Shared ? ", the same shader" : ", A DIFFERENT SHADER (" + OtherHash + " there, " + ShaderHash() + " here)");
            return "water pixels: " + (Active ? "on" : Fault != null ? "OFF (" + Fault + ")" : "not active") + " (" + OurCompiles + " compiled with the water, " + OurFailures + " failed, "
                 + Recompiled + " recompiled, " + BillboardShaders + " billboard shaders); "
                 + ShadowProbeStatus() + "; " + FogShader.Status();
        }
    }
}
