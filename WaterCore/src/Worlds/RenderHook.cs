// HOPELESS WORLDS SHARED SOURCE: compiled into BOTH Hopeless Hydro and Hopeless Water, and kept byte-identical in both trees
// (Hydro's src/worlds is the master; Water's build refuses to compile a copy that differs). Owner, 2026-10-21: Water gets every
// liquid kind Hydro has. Namespace HopelessWorlds; it logs through WLog, which each plugin points at its own log.
// THE RENDER THREAD. Two jobs must happen on the renderer's own thread, before it processes a message:
//   1. Hydro's transparent material for its surface is added there (MyTransparentMaterials is read by the
//      renderer while it draws; Hopeless Water learned to write it from this thread only).
//   2. When Hydro itself carries the water's pixels (Hopeless Water not installed), billboard shaders the
//      game compiled before the patch are compiled again (Pixels.RenderTick).
// A Harmony PREFIX on MyRender11.ProcessMessageInternal(MyRenderMessageBase, int), the method Hopeless
// Water hooks for the same reason (read from VRage.Render11 IL). Two prefixes on one method chain; ours
// always returns true and never throws into the renderer.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using VRage.Utils;
using VRageRender;
using VRageRender.Messages;

namespace HopelessWorlds
{
    internal static class RenderHook
    {
        internal static bool Patched;
        internal static string Missing = "not tried yet";
        internal static volatile string Fault;
        internal static int MaterialsAdded;
        // A queue, not one slot: Hopeless Water 0.6.2's single slot would drop the first material when a
        // second was asked for (Revale's handoff, 2026-10-16). Hydro asks for two (the surface and the bubbles).
        static readonly ConcurrentQueue<KeyValuePair<string, Func<MyTransparentMaterial>>> _want = new ConcurrentQueue<KeyValuePair<string, Func<MyTransparentMaterial>>>();
        static readonly ConcurrentDictionary<string, byte> _asked = new ConcurrentDictionary<string, byte>(), _ready = new ConcurrentDictionary<string, byte>();

        internal static MethodInfo Resolve(Func<string, Type> type)
        {
            var r11 = type("VRageRender.MyRender11");
            if (r11 == null) return null;
            return r11.GetMethod("ProcessMessageInternal", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public, null, new[] { typeof(MyRenderMessageBase), typeof(int) }, null);
        }

        internal static bool TryInit(Harmony harmony)
        {
            if (Patched) return true;
            try
            {
                var target = Resolve(n => AccessTools.TypeByName(n));
                if (target == null) { Missing = "MyRender11.ProcessMessageInternal(MyRenderMessageBase, int) not found (renderer not loaded yet?)"; return false; }
                harmony.Patch(target, new HarmonyMethod(typeof(RenderHook).GetMethod("Prefix", BindingFlags.Static | BindingFlags.NonPublic)));
                var info = Harmony.GetPatchInfo(target);
                Patched = info != null && info.Prefixes.Count > 0;
                Missing = Patched ? null : "patch did not attach";
                WLog.Line("render thread: " + (Patched ? "hooked " + target.DeclaringType.FullName + "." + target.Name + " (prefix; " + info.Prefixes.Count + " prefix(es) on it in all)" : Missing));
                return Patched;
            }
            catch (Exception ex) { Missing = ex.Message; WLog.Line("render thread: hook failed -- " + ex); return false; }
        }

        internal static void RequestTransparent(string name, Func<MyTransparentMaterial> make)
        {
            if (_ready.ContainsKey(name) || !_asked.TryAdd(name, 0)) return;
            _want.Enqueue(new KeyValuePair<string, Func<MyTransparentMaterial>>(name, make));
        }

        internal static bool TransparentReady(string name) { return _ready.ContainsKey(name); }

        // 0.10.0 (the moon, MoonLight.cs): a material REPLACED in the renderer's table, on this thread. MyTransparentMaterial's
        // fields are readonly, so the moon's code goes in by adding a new instance under the same name (AddMaterial is
        // Dictionary.set_Item: the old entry is replaced). The latest request wins; one at most per render message.
        // 2026-10-21: one pending replacement PER MATERIAL (the moon now writes the water's and the methane's), the latest of each
        static readonly Dictionary<string, Func<MyTransparentMaterial>> _replace = new Dictionary<string, Func<MyTransparentMaterial>>();
        static readonly object _replaceLock = new object();
        internal static long Replaced;
        internal static void Replace(string name, Func<MyTransparentMaterial> make) { lock (_replaceLock) _replace[name] = make; }
        // The probe: what the renderer's own lookup (MyTransparentMaterials.GetMaterial, the call MyBillboardRenderer makes
        // per billboard before it copies AlphaSaturation into the billboard's data) returns, read here twice a second.
        // Control: the effects material, which Hydro never replaces, must read 1.
        internal static float MoonSeen = float.NaN, ControlSeen = float.NaN;
        internal static long MoonReads;
        static int _nextRead;
        internal static string MoonSeenNote()
        {
            if (float.IsNaN(MoonSeen)) return "nothing yet (the water material is not in the renderer's table)";
            return MoonSeen.ToString("0") + (MoonSeen == MoonLight.Code ? " (the code sent: it arrives)" : " (NOT the code sent, " + MoonLight.Code.ToString("0") + ")")
                 + "; control (effects material, never replaced) " + (float.IsNaN(ControlSeen) ? "not in the table" : ControlSeen.ToString("0.###") + (ControlSeen == 1f ? " (untouched, as it must be)" : " (CHANGED -- something else writes it)")) + "; " + MoonReads + " reads, " + Replaced + " replacements";
        }

        static void ReadBack()
        {
            KeyValuePair<string, Func<MyTransparentMaterial>>[] rs = null;
            lock (_replaceLock) { if (_replace.Count > 0) { rs = new KeyValuePair<string, Func<MyTransparentMaterial>>[_replace.Count]; int q = 0; foreach (var kv in _replace) rs[q++] = kv; _replace.Clear(); } }
            if (rs != null) foreach (var r in rs) if (_ready.ContainsKey(r.Key)) { MyTransparentMaterials.AddMaterial(r.Value()); Interlocked.Increment(ref Replaced); }
            int now = Environment.TickCount;
            if (now - _nextRead < 0) return;
            _nextRead = now + 500;
            var w = MyStringId.GetOrCompute(Look.MaterialName);
            if (MyTransparentMaterials.ContainsMaterial(w)) { MoonSeen = MyTransparentMaterials.GetMaterial(w).AlphaSaturation; MoonReads++; }
            var e = MyStringId.GetOrCompute(WLog.ExtraMaterial ?? "-");
            if (MyTransparentMaterials.ContainsMaterial(e)) ControlSeen = MyTransparentMaterials.GetMaterial(e).AlphaSaturation;
        }

        static bool Prefix(MyRenderMessageBase message)
        {
            if (Fault != null) return true;
            try
            {
                Pixels.RenderTick();
                KeyValuePair<string, Func<MyTransparentMaterial>> want;
                while (_want.TryDequeue(out want))
                {
                    var id = MyStringId.GetOrCompute(want.Key);
                    if (!MyTransparentMaterials.ContainsMaterial(id))
                    {
                        MyTransparentMaterials.AddMaterial(want.Value());
                        Interlocked.Increment(ref MaterialsAdded);
                        WLog.Line("render thread: transparent material '" + want.Key + "' added");
                    }
                    _ready[want.Key] = 0;
                }
                ReadBack();
            }
            catch (Exception ex) { Fault = ex.Message; WLog.Line("render thread: OFF -- " + ex); }
            return true;
        }
    }
}
