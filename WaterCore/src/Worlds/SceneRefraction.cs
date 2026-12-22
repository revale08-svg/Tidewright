// HOPELESS WORLDS SHARED SOURCE: compiled into BOTH Hopeless Hydro and Hopeless Water, and kept byte-identical in both trees
// (Hydro's src/worlds is the master; Water's build refuses to compile a copy that differs). Namespace HopelessWorlds.
// THE LIT SCENE BEHIND THE WATER (0.14.0): Revale's SceneRefraction (Hopeless Water visual19, 2026-10-19), ported. In his words:
// copy the opaque lit scene once before the standard billboard pass. Sampling MyGBuffer.LBuffer directly is unsafe: that target
// may also be written by the transparent renderer. The borrowed copy stays alive only for this pass. Read from VRage.Render11
// (his IL reading, rechecked by test/BridgeCheck there and HydroGate here): MyBillboardRenderer.RenderStandard(rc, ...) runs
// after the lit MyGBuffer.LBuffer exists; MyManagers.RwTexturesPool.BorrowRtv lends a target of the same format; the render
// context's CopyResource copies it; the pixel stage's SetSrv binds it to t3 (HW_SceneCopy) for the pass; it is unbound and
// released after. A multisampled LBuffer is skipped (no resolve route yet). Any failure turns it off for the run.
// Only the plugin that owns the water's pixels (Pixels.Mine) copies, and only when a water triangle was sent in the last second.
using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;

namespace HopelessWorlds
{
    internal static class SceneRefraction
    {
        const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        static FieldInfo _main, _lbuffer, _pool, _samples;
        static MethodInfo _borrow, _copy, _pixelShader, _setSrv;
        internal static bool Ready;
        internal static int Copies, Failures, SkippedMsaa;
        internal static string Fault;
        internal const int Slot = 3;

        /// <summary>Every renderer member the copy needs, game-free (HydroGate resolves it against the game's VRage.Render11).
        /// Returns what is missing.</summary>
        internal static System.Collections.Generic.List<string> Resolve(Func<string, Type> type, out MethodInfo render)
        {
            var missing = new System.Collections.Generic.List<string>();
            render = null;
            var renderer = type("VRageRender.MyBillboardRenderer");
            var gbuffer = type("VRage.Render11.Resources.MyGBuffer");
            var managers = type("VRage.Render11.Common.MyManagers");
            var rc = type("VRage.Render11.RenderContext.MyRenderContext");
            var stage = type("VRage.Render11.RenderContext.MyCommonStage");
            var texture = type("VRage.Render11.Resources.Textures.MyTextureInternal");
            if (renderer == null || gbuffer == null || managers == null || rc == null || stage == null || texture == null) { missing.Add("a renderer type"); return missing; }
            render = renderer.GetMethods(All).FirstOrDefault(m => m.Name == "RenderStandard" && m.GetParameters().Length == 2);
            _main = gbuffer.GetField("Main", All);
            _lbuffer = gbuffer.GetField("m_lbuffer", All);
            _pool = managers.GetField("RwTexturesPool", All);
            _samples = texture.GetField("m_samplesCount", All);
            _borrow = _pool == null ? null : _pool.FieldType.GetMethods(All).FirstOrDefault(m => m.Name == "BorrowRtv" && m.GetParameters().Length == 4);
            _copy = rc.GetMethods(All).FirstOrDefault(m => m.Name == "CopyResource" && m.GetParameters().Length == 2
                && m.GetParameters()[0].ParameterType.Name == "IResource" && m.GetParameters()[1].ParameterType.Name == "IResource");
            _pixelShader = rc.GetMethod("get_PixelShader", All);
            _setSrv = stage.GetMethods(All).FirstOrDefault(m => m.Name == "SetSrv" && m.GetParameters().Length == 2);
            if (render == null) missing.Add("MyBillboardRenderer.RenderStandard(2)");
            if (_main == null) missing.Add("MyGBuffer.Main");
            if (_lbuffer == null) missing.Add("MyGBuffer.m_lbuffer");
            if (_pool == null) missing.Add("MyManagers.RwTexturesPool");
            if (_samples == null) missing.Add("MyTextureInternal.m_samplesCount");
            if (_borrow == null) missing.Add("RwTexturesPool.BorrowRtv(4)");
            if (_copy == null) missing.Add("MyRenderContext.CopyResource(IResource, IResource)");
            if (_pixelShader == null) missing.Add("MyRenderContext.PixelShader");
            if (_setSrv == null) missing.Add("MyCommonStage.SetSrv(2)");
            return missing;
        }

        internal static void TryInit(Harmony harmony)
        {
            try
            {
                MethodInfo render;
                var missing = Resolve(n => AccessTools.TypeByName(n), out render);
                if (missing.Count > 0) throw new MissingMemberException("scene-copy renderer members: " + string.Join(", ", missing));
                harmony.Patch(render, new HarmonyMethod(typeof(SceneRefraction).GetMethod("Before", All)),
                    new HarmonyMethod(typeof(SceneRefraction).GetMethod("After", All)));
                Ready = Harmony.GetPatchInfo(render) != null;
                WLog.Line("scene refraction: " + (Ready ? "scene-copy hook ready (the water bends the lit scene behind it, HW_SceneCopy t3)" : "hook unavailable"));
            }
            catch (Exception ex) { Ready = false; Fault = ex.Message; WLog.Line("scene refraction: disabled -- " + ex.Message); }
        }

        static void Before(object __0, ref object __state)
        {
            __state = null;
            if (!Ready || !Pixels.Mine || !Pixels.Active || !Emitter.DrawnRecently) return;
            object copy = null;
            object ps = null;
            try
            {
                var gb = _main.GetValue(null);
                var source = gb == null ? null : _lbuffer.GetValue(gb);
                if (source == null) return;
                // The shader reads Texture2D, so an MSAA source needs a resolve path. Keep the established water look then.
                if ((int)_samples.GetValue(source) != 1)
                {
                    if (SkippedMsaa++ == 0) WLog.Line("scene refraction: multisampled scene needs a resolve; keeping the established surface look");
                    return;
                }
                var format = source.GetType().GetProperty("Format", All).GetValue(source, null);
                copy = _borrow.Invoke(_pool.GetValue(null), new[] { (object)(WLog.Prefix + ".SceneBeforeBillboards"), format, 1, 0 });
                _copy.Invoke(__0, new[] { source, copy });
                ps = _pixelShader.Invoke(__0, null);
                _setSrv.Invoke(ps, new[] { (object)Slot, copy });
                __state = new object[] { copy, ps };
                Copies++;
                if (Copies == 1) WLog.Line("scene refraction: first lit-scene copy bound to the water billboard pass");
            }
            catch (Exception ex)
            {
                Failures++;
                Ready = false; Fault = ex.Message;
                if (ps != null) try { _setSrv.Invoke(ps, new object[] { Slot, null }); } catch { }
                if (copy != null) try { copy.GetType().GetMethod("Release", All).Invoke(copy, null); } catch { }
                WLog.Line("scene refraction: disabled after copy/bind failure -- " + ex.Message);
            }
        }

        static void After(object __state)
        {
            var state = __state as object[];
            if (state == null) return;
            try { _setSrv.Invoke(state[1], new object[] { Slot, null }); }
            catch (Exception ex) { Ready = false; Failures++; Fault = ex.Message; WLog.Line("scene refraction: cleanup failed -- " + ex.Message); }
            finally
            {
                try { state[0].GetType().GetMethod("Release", All).Invoke(state[0], null); }
                catch (Exception ex) { Ready = false; Failures++; Fault = ex.Message; WLog.Line("scene refraction: texture release failed -- " + ex.Message); }
            }
        }

        internal static string Status()
        {
            return "scene refraction: " + (Ready ? "on" : "off" + (Fault != null ? " (" + Fault + ")" : "")) + ", " + Copies + " copies, " + Failures + " failures" + (SkippedMsaa > 0 ? ", " + SkippedMsaa + " skipped (MSAA)" : "");
        }
    }
}
