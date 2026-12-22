// THE ENGINE'S BILLBOARD CAP, READ BACK (0.8.3).
//
// MyBillboardRenderer.PrepareList (read out of VRage.Render11 IL, 2026-10-18) counts every billboard sent this
// frame into m_bucketCounts and returns min(that, MAX_BILLBOARDS_SIZE = 0x8000 = 32,768): past the cap the rest
// are not drawn, and nothing says so. The 0.8.2 log asked for about 45,700 a frame (near water 12,001 + ripples
// 7,744 + far sea 6,000 + wet banks 20,000) before the game's own.
//
// A postfix on PrepareList reads what the engine itself counted (the sum of m_bucketCounts) and what it kept
// (the return value), every frame: PRESENT when all were kept, OVER when the engine dropped some -- with how many,
// on how many frames, the worst, and what Hydro sent that frame. Not at load: nothing is reported for the first
// 600 frames. The first over-cap frame is logged in full; the rest are counted (status line).
using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using HopelessWorlds;

namespace HopelessHydro
{
    internal static class BillboardProbe
    {
        internal const int EngineCap = 0x8000;
        internal const long Settle = 600;
        internal static bool Patched;
        internal static string Fault;
        internal static long Frames, Over, Worst, LastAsked, LastKept, WorstHydro;
        static FieldInfo _counts;
        static bool _firstOverLogged;

        internal static void TryInit(Harmony harmony)
        {
            if (Patched || Fault != null) return;
            try
            {
                var bb = AccessTools.TypeByName("VRageRender.MyBillboardRenderer");
                if (bb == null) { Fault = "type VRageRender.MyBillboardRenderer not found"; return; }
                var prep = bb.GetMethods(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public).FirstOrDefault(x => x.Name == "PrepareList" && x.GetParameters().Length == 0 && x.ReturnType == typeof(int));
                _counts = bb.GetField("m_bucketCounts", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                var cap = bb.GetField("MAX_BILLBOARDS_SIZE", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                if (prep == null || _counts == null || _counts.FieldType != typeof(int[])) { Fault = "MyBillboardRenderer.PrepareList / m_bucketCounts not found"; Log.Line("billboard probe: NOT installed -- " + Fault); return; }
                int engineCap = cap != null && cap.IsLiteral ? (int)cap.GetRawConstantValue() : -1;
                harmony.Patch(prep, postfix: new HarmonyMethod(typeof(BillboardProbe).GetMethod("Postfix", BindingFlags.Static | BindingFlags.NonPublic)));
                Patched = Harmony.GetPatchInfo(prep) != null;
                Log.Line("billboard probe: " + (Patched ? "installed -- the engine's own count of billboards each frame, against its cap of " + engineCap + (engineCap == EngineCap ? "" : " (NOT the " + EngineCap + " this build assumes)") : "did not attach"));
            }
            catch (Exception ex) { Fault = ex.Message; Log.Line("billboard probe: install failed -- " + ex); }
        }

        static void Postfix(int __result)
        {
            try
            {
                var c = (int[])_counts.GetValue(null);
                long asked = 0; if (c != null) for (int i = 0; i < c.Length; i++) asked += c[i];
                Frames++;
                LastAsked = asked; LastKept = __result;
                if (Frames < Settle) return;
                if (Frames % 60 == 0) Census();
                if (asked > __result)
                {
                    Over++;
                    long hydro = HydroSession.LastTriangles + HydroSession.LastPatchTriangles + FarWaterLayer.LastTriangles + HydroSession.LastBankTriangles;
                    if (asked > Worst) { Worst = asked; WorstHydro = hydro; }
                    if (!_firstOverLogged)
                    {
                        _firstOverLogged = true;
                        Log.Line("billboard probe: OVER the engine's cap -- " + asked + " billboards asked for this frame, " + __result + " drawn, " + (asked - __result) + " dropped by the engine; Hydro sent "
                                 + hydro + " (near water " + HydroSession.LastTriangles + ", ripples " + HydroSession.LastPatchTriangles + ", far sea " + FarWaterLayer.LastTriangles + ", wet banks " + HydroSession.LastBankTriangles + ")");
                    }
                }
            }
            catch (Exception ex) { Fault = ex.Message; Patched = false; Log.Line("billboard probe: threw, stopped: " + ex); }
        }

        // ------------------------------------------------------------------ what the renderer received, by kind (0.9.0)
        // Once a second, the render thread's own list for this frame (MyRenderProxy.BillboardsRead, the list PrepareList
        // counts) is walked and Hydro's billboards are told apart by material and marker. This is what reached the
        // renderer -- not what Hydro meant to send.
        internal static int NearWater, FarWater, Caustics, Wash, Shafts, Spray, WakeFroth, Banks, Other, Censuses;
        static VRage.Utils.MyStringId _surface, _effects, _bank, _froth;
        static void Census()
        {
            if (_surface == VRage.Utils.MyStringId.NullOrEmpty)
            {
                _surface = VRage.Utils.MyStringId.GetOrCompute(Look.MaterialName);
                _effects = VRage.Utils.MyStringId.GetOrCompute(Effects.MaterialName);
                _bank = VRage.Utils.MyStringId.GetOrCompute(HydroSession.BankMaterial);
                _froth = VRage.Utils.MyStringId.GetOrCompute(Look.FrothMaterialName);
            }
            int near = 0, far = 0, ca = 0, wa = 0, sh = 0, sp = 0, wk = 0, bk = 0, ot = 0;
            var list = VRageRender.MyRenderProxy.BillboardsRead;
            if (list == null) return;
            for (int i = 0; i < list.Count; i++)
            {
                var b = list[i]; if (b == null) continue;
                if (b.Material == _surface) { if (b.Color.W < -0.5f) far++; else near++; }
                else if (b.Material == _effects)
                {
                    float m = b.AlphaCutout;
                    if (m < -8f) ca++; else if (m < -6.5f) wa++; else if (m < -5f) sh++; else if (m < -3.75f) sp++; else wk++;
                }
                else if (b.Material == _froth) wk++;
                else if (b.Material == _bank) bk++;
                else ot++;
            }
            NearWater = near; FarWater = far; Caustics = ca; Wash = wa; Shafts = sh; Spray = sp; WakeFroth = wk; Banks = bk; Other = ot; Censuses++;
        }

        internal static string Census_()
        {
            if (Censuses == 0) return "renderer census: none yet";
            return "renderer received (census " + Censuses + "): near water " + NearWater + ", far sea " + FarWater + ", wet banks " + Banks + ", caustics " + Caustics + ", wash " + Wash + ", shafts " + Shafts
                 + ", spray " + Spray + ", wake froth " + WakeFroth + ", everything else " + Other;
        }

        internal static string Status()
        {
            if (!Patched) return "billboard probe " + (Fault != null ? "OFF (" + Fault + ")" : "not installed");
            if (Frames < Settle) return "billboards: settling (" + Frames + " of " + Settle + " frames)";
            return "billboards (the engine's own count): last frame " + LastAsked + " asked, " + LastKept + " drawn of its " + EngineCap + "; over the cap on " + Over + " of " + (Frames - Settle) + " frames"
                 + (Over > 0 ? " (worst " + Worst + " asked, Hydro's part " + WorstHydro + ")" : "");
        }
    }
}
