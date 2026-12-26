#if TIDEWRIGHT_HEADLESS
namespace HopelessWater
{
    internal static class TidewrightHudAndBuilders
    {
        internal static bool TryInit(object h) { return true; }
        internal static void SessionEnding() { }
        internal static void Dispose() { }
        internal static void DrawBuilderHelpers() { }
        internal static void TickHullGroan(double nowSec) { }
    }
}
#else
using System;
using System.Collections.Generic;
using System.Text;
using HarmonyLib;
using Sandbox.Game.Entities;
using Sandbox.Game.Gui;
using Sandbox.Game.World;
using Sandbox.Graphics;
using Sandbox.Graphics.GUI;
using Sandbox.ModAPI;
using VRage.Game;
using VRage.Game.Entity;
using VRage.Game.ModAPI;
using VRage.Utils;
using VRageMath;
using VRageRender;
using HopelessWorlds;

namespace HopelessWater
{
    internal static class TidewrightHudAndBuilders
    {
        static readonly StringBuilder _sb = new StringBuilder(128);
        static readonly StringBuilder _sb2 = new StringBuilder(96);
        static string _shipLine = string.Empty;
        static int _lastShipDepth = int.MinValue, _lastShipPress = int.MinValue, _lastShipBuoy = int.MinValue;
        static string _charLine = string.Empty;
        static int _lastCharDepth = int.MinValue, _lastCharPress = int.MinValue;
        static string _breathLine = string.Empty;
        static int _lastBreathSec = int.MinValue;
        static readonly MyStringId SquareMat = MyStringId.GetOrCompute("Square");
        static readonly List<MyEntity> _cobEntities = new List<MyEntity>(32);
        static readonly Vector4 CobColor = new Vector4(0.1f, 0.95f, 1.0f, 0.95f);
        static readonly Vector4 ComColor = new Vector4(1.0f, 0.55f, 0.1f, 0.95f);
        static readonly Vector4 LinkColor = new Vector4(1.0f, 0.92f, 0.2f, 0.85f);
        static readonly MySoundPair GroanCue = new MySoundPair("ArcImpMetalMetalCat3");
        static MyEntity3DSoundEmitter _groanEmitter;
        static double _nextGroanSec = -1;
        static bool _patched;

        internal static bool TryInit(Harmony h)
        {
            if (_patched) return true;
            if (h == null) return false;
            try
            {
                var draw = AccessTools.Method(typeof(MyGuiScreenHudSpace), "Draw");
                if (draw == null) return false;
                var postfix = new HarmonyMethod(typeof(TidewrightHudAndBuilders), nameof(HudDrawPostfix));
                h.Patch(draw, postfix: postfix);
                _patched = Harmony.GetPatchInfo(draw) != null;
            }
            catch (Exception ex)
            {
                Log.Line("tidewright hud: patch failed -- " + ex.Message);
                _patched = false;
            }
            return _patched;
        }

        internal static void SessionEnding()
        {
            _nextGroanSec = -1;
            if (_groanEmitter != null)
            {
                try { _groanEmitter.StopSound(true); _groanEmitter.Cleanup(); } catch { }
                _groanEmitter = null;
            }
        }

        internal static void Dispose()
        {
            SessionEnding();
            _patched = false;
        }

        internal static void DrawBuilderHelpers()
        {
            if (!TidewrightConfig.ShowCenterOfBuoyancy || Net.Dedicated)
                return;
            var session = MyAPIGateway.Session;
            if (session == null || session.Camera == null)
                return;
            Vector3D cam = session.Camera.Position;
            var sphere = new BoundingSphereD(cam, 150.0);
            _cobEntities.Clear();
            try
            {
                MyGamePruningStructure.GetAllTopMostEntitiesInSphere(ref sphere, _cobEntities, MyEntityQueryType.Dynamic);
            }
            catch
            {
                return;
            }

            for (int i = 0; i < _cobEntities.Count; i++)
            {
                var ent = _cobEntities[i];
                if (ent == null || !ent.InScene || ent.Closed || ent.MarkedForClose)
                    continue;
                var grid = ent as IMyCubeGrid;
                if (grid == null || grid.Physics == null)
                    continue;
                GridTelemetry t;
                if (!GridBuoyancy.TryGetTelemetry(grid.EntityId, out t))
                    continue;
                if (t.PercentUnderwater <= 0.001f || t.BuoyancyForce.LengthSquared() <= 1.0)
                    continue;

                float radius = (float)grid.WorldAABB.HalfExtents.Length();
                float arm = Math.Max(1.5f, Math.Min(12f, radius * 0.45f));
                Vector3D cob = t.CenterOfBuoyancy;
                Vector3D com = grid.Physics.CenterOfMassWorld;
                DrawCrosshair(cob, arm, CobColor);
                DrawCrosshair(com, arm * 0.85f, ComColor);
                DrawWorldLine(com, cob, 0.035f, LinkColor);
            }
        }

        internal static void TickHullGroan(double nowSec)
        {
            if (Net.Dedicated || !TidewrightConfig.EffectiveGridCrushEnabled)
                return;
            float ratio = WaterBlockGameplay.LocalGridCrushRatio;
            if (ratio < 0.75f)
                return;
            if (_nextGroanSec > 0 && nowSec < _nextGroanSec)
                return;

            MyEntity host = GetGroanHost();
            if (host == null)
                return;
            if (_groanEmitter == null)
                _groanEmitter = new MyEntity3DSoundEmitter(host, true);
            else if (!ReferenceEquals(_groanEmitter.Entity, host))
            {
                try { _groanEmitter.StopSound(true); _groanEmitter.Cleanup(); } catch { }
                _groanEmitter = new MyEntity3DSoundEmitter(host, true);
            }

            Vector3D pos = host.WorldMatrix.Translation;
            var ctl = MyAPIGateway.Session != null ? MyAPIGateway.Session.ControlledObject as IMyShipController : null;
            if (ctl != null)
                pos = ctl.WorldAABB.Center;

            _groanEmitter.SetPosition(pos);
            try { _groanEmitter.PlaySingleSound(GroanCue, true, false, false, true); }
            catch { return; }

            _nextGroanSec = nowSec + (ratio >= 1.0f ? 5.5 : 11.5);
        }

        static MyEntity GetGroanHost()
        {
            var session = MyAPIGateway.Session;
            if (session == null)
                return null;
            var co = session.ControlledObject;
            if (co != null && co.Entity is MyEntity controlled)
                return controlled;
            var ch = session.Player != null ? session.Player.Character as MyEntity : null;
            return ch;
        }

        static void HudDrawPostfix(bool __result)
        {
            if (!__result || !TidewrightConfig.ShowDepthHud)
                return;
            var session = MySession.Static;
            if (session == null || !session.Ready || MyHud.MinimalHud || MyHud.CutsceneHud)
                return;

            try
            {
                if (TryDrawShipHud(session))
                    return;
                DrawCharacterHud(session);
            }
            catch (Exception ex)
            {
                Log.Line("tidewright hud: draw fault -- " + ex.Message);
            }
        }

        static bool TryDrawShipHud(MySession session)
        {
            var api = MyAPIGateway.Session;
            if (api == null)
                return false;
            var controlled = api.ControlledObject;
            if (controlled == null || controlled.Entity == null)
                return false;
            var block = controlled.Entity as IMyCubeBlock;
            var grid = block != null ? block.CubeGrid : controlled.Entity as IMyCubeGrid;
            if (grid == null)
                return false;

            GridTelemetry t;
            bool haveT = GridBuoyancy.TryGetTelemetry(grid.EntityId, out t);
            float crush = WaterBlockGameplay.LocalGridCrushRatio;
            float depthM = (float)WaterBlockGameplay.LocalGridDepthMeters;
            float pressure = WaterBlockGameplay.LocalGridPressureKpa;
            if (haveT)
            {
                if (depthM <= 0f && t.FluidDepth < 0) depthM = (float)(-t.FluidDepth);
                if (pressure <= 0f && t.FluidPressure > 0f) pressure = t.FluidPressure;
            }

            bool inWater = (haveT && t.PercentUnderwater > 0f) || depthM > 0f;
            bool nearSurface = false;
            if (!inWater && TidewrightConfig.DepthHudMinAltitude > 0f && api.Camera != null)
            {
                var sample = WaterBody.At(api.Camera.Position);
                if (sample.Hit && sample.Depth <= 0 && -sample.Depth <= TidewrightConfig.DepthHudMinAltitude)
                    nearSurface = true;
            }
            if (!inWater && !nearSurface)
                return true;

            if (crush >= 1.0f)
            {
                DrawHudLine("!! CRUSH DEPTH !!", Color.Red, 0.085f);
                return true;
            }

            int dInt = (int)Math.Round(depthM);
            int pInt = (int)Math.Round(pressure);
            int bInt = (haveT && t.BuoyancyRatio > 0) ? (int)Math.Round(t.BuoyancyRatio * 100.0) : -1;
            if (dInt != _lastShipDepth || pInt != _lastShipPress || bInt != _lastShipBuoy)
            {
                _lastShipDepth = dInt;
                _lastShipPress = pInt;
                _lastShipBuoy = bInt;
                _sb.Clear();
                _sb.Append("DEPTH: ");
                AppendInt(_sb, dInt);
                _sb.Append(" m  |  ");
                AppendInt(_sb, pInt);
                _sb.Append(" kPa  |  BUOYANCY: ");
                if (bInt >= 0) AppendInt(_sb, bInt);
                else _sb.Append("---");
                _sb.Append('%');
                _shipLine = _sb.ToString();
            }

            Color col = crush >= 0.75f ? Color.Orange : Color.White;
            DrawHudLine(_shipLine, col, 0.085f);
            return true;
        }

        static void DrawCharacterHud(MySession session)
        {
            var api = MyAPIGateway.Session;
            if (!CharacterSurvival.LocalEyesUnderwater)
            {
                if (api == null || api.Camera == null)
                    return;
                var sample = WaterBody.At(api.Camera.Position);
                if (!Revale.WaterVisuals.VisualSupport.HasRenderedSurface(sample, HopelessHydro.HydroSession.Underwater, GpuWater.HasUntiledSea) || sample.Depth <= 0)
                    return;
            }

            float crush = CharacterSurvival.LocalCrushRatio;
            if (crush >= 1.0f)
            {
                DrawHudLine("!! CRUSH DEPTH !!", Color.Red, 0.085f);
            }
            else
            {
                int dInt = (int)Math.Round(CharacterSurvival.LocalDepthMeters);
                int pInt = (int)Math.Round(CharacterSurvival.LocalPressureKpa);
                if (dInt != _lastCharDepth || pInt != _lastCharPress)
                {
                    _lastCharDepth = dInt;
                    _lastCharPress = pInt;
                    _sb.Clear();
                    _sb.Append("DEPTH: ");
                    AppendInt(_sb, dInt);
                    _sb.Append(" m  |  ");
                    AppendInt(_sb, pInt);
                    _sb.Append(" kPa");
                    _charLine = _sb.ToString();
                }
                Color col = crush >= 0.75f ? Color.Orange : Color.White;
                DrawHudLine(_charLine, col, 0.085f);
            }

            if (!CharacterSurvival.LocalHelmetClosed && CharacterSurvival.LocalEyesUnderwater)
            {
                if (CharacterSurvival.LocalDrowning)
                {
                    DrawHudLine("!! DROWNING !!", Color.Red, 0.112f);
                }
                else
                {
                    int bSec = (int)Math.Round(CharacterSurvival.LocalBreathRemaining);
                    if (bSec != _lastBreathSec)
                    {
                        _lastBreathSec = bSec;
                        _sb2.Clear();
                        _sb2.Append("BREATH: ");
                        AppendInt(_sb2, bSec);
                        _sb2.Append(" s");
                        _breathLine = _sb2.ToString();
                    }
                    DrawHudLine(_breathLine, Color.White, 0.112f);
                }
            }
        }

        static void DrawHudLine(string text, Color color, float y)
        {
            var pos = new Vector2(0.5f, y);
            var shadow = pos + new Vector2(0.0012f, 0.0015f);
            MyGuiManager.DrawString("White", text, shadow, 0.78f, new Color(0, 0, 0, 160),
                MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_TOP);
            MyGuiManager.DrawString("White", text, pos, 0.78f, color,
                MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_TOP);
        }

        static void DrawCrosshair(Vector3D center, float arm, Vector4 color)
        {
            const float thick = 0.04f;
            DrawWorldLine(center, center + new Vector3D(arm, 0, 0), thick, color);
            DrawWorldLine(center, center - new Vector3D(arm, 0, 0), thick, color);
            DrawWorldLine(center, center + new Vector3D(0, arm, 0), thick, color);
            DrawWorldLine(center, center - new Vector3D(0, arm, 0), thick, color);
            DrawWorldLine(center, center + new Vector3D(0, 0, arm), thick, color);
            DrawWorldLine(center, center - new Vector3D(0, 0, arm), thick, color);
        }

        static void DrawWorldLine(Vector3D from, Vector3D to, float thickness, Vector4 color)
        {
            Vector3D delta = to - from;
            double len = delta.Length();
            if (len < 1e-4)
                return;
            Vector3 dir = (Vector3)(delta / len);
            MyTransparentGeometry.AddLineBillboard(SquareMat, color, from, dir, (float)len, thickness,
                MyBillboard.BlendTypeEnum.AdditiveTop);
        }

        static void AppendInt(StringBuilder sb, int v)
        {
            if (v < 0)
            {
                sb.Append('-');
                v = v == int.MinValue ? 0 : -v;
            }
            if (v == 0)
            {
                sb.Append('0');
                return;
            }
            int n = v;
            int digits = 0;
            while (n > 0)
            {
                digits++;
                n /= 10;
            }
            int start = sb.Length;
            for (int i = 0; i < digits; i++)
                sb.Append('0');
            int p = start + digits - 1;
            while (v > 0)
            {
                sb[p--] = (char)('0' + (v % 10));
                v /= 10;
            }
        }
    }
}
#endif