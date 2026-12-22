#if TIDEWRIGHT_HEADLESS
namespace HopelessWater
{
    internal static class TidewrightConfigScreen
    {
        internal static void Open() { }
        internal static void ApplyClientSettingsToLive() { }
    }
}
#else
using System;
using System.Text;
using Sandbox;
using Sandbox.Game;
using Sandbox.Graphics.GUI;
using Sandbox.ModAPI;
using VRage.Game;
using VRage.Game.ModAPI;
using VRage.Utils;
using VRageMath;
using HopelessWorlds;
using Revale.WaterAudio;

namespace HopelessWater
{
    internal sealed class TidewrightConfigScreen : MyGuiScreenBase
    {
        const float LeftLabelX = -0.42f;
        const float LeftCtrlX = -0.025f;
        const float RightLabelX = 0.025f;
        const float RightCtrlX = 0.42f;
        const float RowStep = 0.048f;
        const float SliderWidth = 0.17f;

        MyGuiControlCheckbox _gasTankBallast;
        MyGuiControlCheckbox _disableBlocks;
        MyGuiControlCheckbox _disableWeapons;
        MyGuiControlCheckbox _waterImpact;
        MyGuiControlCheckbox _parachute;
        MyGuiControlCheckbox _floatItems;
        MyGuiControlCheckbox _respawnPods;
        MyGuiControlCheckbox _suppressWaterMod;
        MyGuiControlSlider _collectorIce;
        MyGuiControlSlider _crushMult;
        MyGuiControlSlider _breathHold;

        MyGuiControlCheckbox _showCob;
        MyGuiControlCheckbox _showDepthHud;
        MyGuiControlCheckbox _fireSuppress;
        MyGuiControlCheckbox _underfx;
        MyGuiControlCheckbox _ssr;
        MyGuiControlCheckbox _highQuality;
        MyGuiControlSlider _audioGain;
        MyGuiControlSlider _godrays;
        MyGuiControlSlider _caustics;
        MyGuiControlSlider _snow;

        internal static void Open()
        {
            if (MyScreenManager.GetFirstScreenOfType<TidewrightConfigScreen>() != null)
                return;
            try { MyGuiSandbox.AddScreen(new TidewrightConfigScreen()); }
            catch (Exception ex) { Log.Line("tidewright settings: could not open -- " + ex.Message); }
        }

        internal static void ApplyClientSettingsToLive()
        {
            WaterAudio.Gain = TidewrightConfig.AudioGain;
            UnderwaterEnvironmentPass.Enabled = TidewrightConfig.UnderfxEnabled;
            UnderwaterEnvironmentPass.GodraysScale = TidewrightConfig.UnderfxGodrays;
            UnderwaterEnvironmentPass.CausticsScale = TidewrightConfig.UnderfxCaustics;
            UnderwaterEnvironmentPass.SnowScale = TidewrightConfig.UnderfxSnow;
            UnderwaterEnvironmentPass.ShimmerScale = TidewrightConfig.UnderfxShimmer;
            GpuWave4.SsrEnabled = TidewrightConfig.SsrEnabled;
            GpuWave4.HighQuality = TidewrightConfig.HighQuality;
        }

        public TidewrightConfigScreen()
            : base(
                new Vector2(0.5f, 0.5f),
                MyGuiConstants.SCREEN_BACKGROUND_COLOR * MySandboxGame.Config.UIBkOpacity,
                new Vector2(0.92f, 0.84f),
                false,
                MyGuiConstants.TEXTURE_SCREEN_BACKGROUND.Texture,
                MySandboxGame.Config.UIBkOpacity,
                MySandboxGame.Config.UIOpacity)
        {
            EnabledBackgroundFade = true;
            CloseButtonEnabled = true;
            CanHideOthers = true;
            RecreateControls(true);
        }

        public override string GetFriendlyName() => "TidewrightConfigScreen";

        public override void RecreateControls(bool constructor)
        {
            base.RecreateControls(constructor);
            AddCaption("Tidewright v" + Brand.ProductVersion + " Settings (by Revale & ToothlessOneX)", null, new Vector2(0f, 0.003f), 0.85f);

            bool gameplayLocked = !CanEditGameplay();
            string leftHeader = gameplayLocked ? "Gameplay & Survival (Server Controlled)" : "Gameplay & Survival";
            AddHeader(LeftLabelX, -0.31f, leftHeader);
            AddHeader(RightLabelX, -0.31f, "Visuals, Audio & Helpers");

            float y = -0.255f;
            _gasTankBallast = AddGameplayCheckbox(LeftLabelX, LeftCtrlX, ref y, "Vanilla O2/H2 Tank Ballast", TidewrightConfig.GasTankBallast, gameplayLocked);
            _disableBlocks = AddGameplayCheckbox(LeftLabelX, LeftCtrlX, ref y, "Disable Non-Waterproof Blocks", TidewrightConfig.DisableBlocksUnderwater, gameplayLocked);
            _disableWeapons = AddGameplayCheckbox(LeftLabelX, LeftCtrlX, ref y, "Disable Weapons Underwater", TidewrightConfig.DisableWeaponsUnderwater, gameplayLocked);
            _waterImpact = AddGameplayCheckbox(LeftLabelX, LeftCtrlX, ref y, "Water Impact Damage (>25 m/s)", TidewrightConfig.WaterImpactDamage, gameplayLocked);
            _parachute = AddGameplayCheckbox(LeftLabelX, LeftCtrlX, ref y, "Parachute Water Deploy", TidewrightConfig.ParachuteWaterDeploy, gameplayLocked);
            _floatItems = AddGameplayCheckbox(LeftLabelX, LeftCtrlX, ref y, "Floating Items & Backpacks", TidewrightConfig.FloatItemsAndBags, gameplayLocked);
            _respawnPods = AddGameplayCheckbox(LeftLabelX, LeftCtrlX, ref y, "Respawn Pod Water Placement", TidewrightConfig.RespawnPodWaterPlacement, gameplayLocked);
            _suppressWaterMod = AddGameplayCheckbox(LeftLabelX, LeftCtrlX, ref y, "Suppress Water Mod (2200451495)",
                TidewrightConfig.SuppressWaterModScripts, false,
                "Skips Jakaria 2200451495 C# scripts while keeping WaterConfig.xml (reload world)");
            _collectorIce = AddGameplaySlider(LeftLabelX, LeftCtrlX, ref y, "Collector Ice Rate", 0f, 10f, TidewrightConfig.CollectorIceRate, 1, gameplayLocked, "{0}x");
            _crushMult = AddGameplaySlider(LeftLabelX, LeftCtrlX, ref y, "Crush Damage Mult", 0f, 5f, TidewrightConfig.CrushDamageMultiplier, 1, gameplayLocked, "{0}x");
            _breathHold = AddGameplaySlider(LeftLabelX, LeftCtrlX, ref y, "Breath Hold (sec)", 0f, 60f, TidewrightConfig.BreathHoldSeconds, 0, gameplayLocked, "{0} s", true);

            y = -0.255f;
            _showCob = AddClientCheckbox(RightLabelX, RightCtrlX, ref y, "Show 3D Center of Buoyancy", TidewrightConfig.ShowCenterOfBuoyancy,
                "Cyan = Center of Buoyancy, Orange = Center of Mass");
            _showDepthHud = AddClientCheckbox(RightLabelX, RightCtrlX, ref y, "Show Depth & Breath HUD", TidewrightConfig.ShowDepthHud);
            _fireSuppress = AddClientCheckbox(RightLabelX, RightCtrlX, ref y, "Suppress Underwater Fire/Blasts", TidewrightConfig.UnderwaterFireSuppression);
            _underfx = AddClientCheckbox(RightLabelX, RightCtrlX, ref y, "HDR Underwater FX (Godrays)", TidewrightConfig.UnderfxEnabled);
            _ssr = AddClientCheckbox(RightLabelX, RightCtrlX, ref y, "Hi-Z Reflections (SSR)", TidewrightConfig.SsrEnabled);
            _highQuality = AddClientCheckbox(RightLabelX, RightCtrlX, ref y, "High Shader Quality", TidewrightConfig.HighQuality);
            _audioGain = AddClientSlider(RightLabelX, RightCtrlX, ref y, "Water Audio Volume", 0f, 1f, TidewrightConfig.AudioGain, 2, "{0}");
            _godrays = AddClientSlider(RightLabelX, RightCtrlX, ref y, "Godrays Intensity", 0f, 3f, TidewrightConfig.UnderfxGodrays, 1, "{0}x");
            _caustics = AddClientSlider(RightLabelX, RightCtrlX, ref y, "Caustics Intensity", 0f, 3f, TidewrightConfig.UnderfxCaustics, 1, "{0}x");
            _snow = AddClientSlider(RightLabelX, RightCtrlX, ref y, "Marine Snow Density", 0f, 3f, TidewrightConfig.UnderfxSnow, 1, "{0}x");

            AddButton(new Vector2(-0.24f, 0.355f), "Apply & Save", OnApplySave);
            AddButton(new Vector2(0f, 0.355f), "Reset Defaults", OnResetDefaults);
            AddButton(new Vector2(0.24f, 0.355f), "Close", b => CloseScreen());
        }

        static bool CanEditGameplay()
        {
            return !Net.Multiplayer
                || Net.Authority
                || (MyAPIGateway.Session != null && MyAPIGateway.Session.PromoteLevel >= MyPromoteLevel.Admin);
        }

        void AddHeader(float x, float y, string text)
        {
            Controls.Add(new MyGuiControlLabel(new Vector2(x, y), null, text, new Vector4(0.85f, 0.92f, 1f, 1f), 0.78f, "Blue",
                MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER));
        }

        MyGuiControlCheckbox AddGameplayCheckbox(float labelX, float ctrlX, ref float y, string label, bool value, bool locked, string toolTip = null)
        {
            var cb = AddCheckbox(ctrlX, y, value, toolTip);
            cb.Enabled = !locked;
            Controls.Add(cb);
            Controls.Add(new MyGuiControlLabel(new Vector2(labelX, y), null, label, Vector4.One, 0.72f, "Blue",
                MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER));
            y += RowStep;
            return cb;
        }

        MyGuiControlCheckbox AddClientCheckbox(float labelX, float ctrlX, ref float y, string label, bool value, string toolTip = null)
        {
            var cb = AddCheckbox(ctrlX, y, value, toolTip);
            Controls.Add(cb);
            Controls.Add(new MyGuiControlLabel(new Vector2(labelX, y), null, label, Vector4.One, 0.72f, "Blue",
                MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER));
            y += RowStep;
            return cb;
        }

        static MyGuiControlCheckbox AddCheckbox(Vector2 pos, bool value, string toolTip)
        {
            return new MyGuiControlCheckbox(pos, null, toolTip, value, MyGuiControlCheckboxStyleEnum.Default,
                MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_CENTER);
        }

        MyGuiControlSlider AddGameplaySlider(float labelX, float ctrlX, ref float y, string label, float min, float max, float value, int decimals, bool locked, string fmt = "{0}", bool intValue = false)
        {
            var sl = AddSlider(new Vector2(ctrlX, y), min, max, value, decimals, fmt, intValue);
            sl.Enabled = !locked;
            Controls.Add(sl);
            Controls.Add(new MyGuiControlLabel(new Vector2(labelX, y), null, label, Vector4.One, 0.72f, "Blue",
                MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER));
            y += RowStep;
            return sl;
        }

        MyGuiControlSlider AddClientSlider(float labelX, float ctrlX, ref float y, string label, float min, float max, float value, int decimals, string fmt = "{0}", bool intValue = false)
        {
            var sl = AddSlider(new Vector2(ctrlX, y), min, max, value, decimals, fmt, intValue);
            Controls.Add(sl);
            Controls.Add(new MyGuiControlLabel(new Vector2(labelX, y), null, label, Vector4.One, 0.72f, "Blue",
                MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER));
            y += RowStep;
            return sl;
        }

        static MyGuiControlSlider AddSlider(Vector2 pos, float min, float max, float value, int decimals, string fmt, bool intValue)
        {
            var sl = new MyGuiControlSlider(pos, min, max, SliderWidth, value, null, fmt, decimals, 0.68f, 0.055f, "White", null,
                MyGuiControlSliderStyleEnum.Default, MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_CENTER, intValue, true);
            return sl;
        }

        void AddButton(Vector2 pos, string text, Action<MyGuiControlButton> onClick)
        {
            var btn = new MyGuiControlButton(pos, MyGuiControlButtonStyleEnum.Rectangular, new Vector2(0.19f, 0.048f), null,
                MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER, null, new StringBuilder(text), 0.78f,
                MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER, MyGuiControlHighlightType.WHEN_CURSOR_OVER, onClick);
            Controls.Add(btn);
        }

        void OnApplySave(MyGuiControlButton _)
        {
            if (CanEditGameplay())
            {
                TidewrightConfig.GasTankBallast = _gasTankBallast.IsChecked;
                TidewrightConfig.DisableBlocksUnderwater = _disableBlocks.IsChecked;
                TidewrightConfig.DisableWeaponsUnderwater = _disableWeapons.IsChecked;
                TidewrightConfig.WaterImpactDamage = _waterImpact.IsChecked;
                TidewrightConfig.ParachuteWaterDeploy = _parachute.IsChecked;
                TidewrightConfig.FloatItemsAndBags = _floatItems.IsChecked;
                TidewrightConfig.RespawnPodWaterPlacement = _respawnPods.IsChecked;
                TidewrightConfig.CollectorIceRate = _collectorIce.Value;
                TidewrightConfig.CrushDamageMultiplier = _crushMult.Value;
                TidewrightConfig.BreathHoldSeconds = _breathHold.Value;
            }
            TidewrightConfig.SuppressWaterModScripts = _suppressWaterMod.IsChecked;

            TidewrightConfig.ShowCenterOfBuoyancy = _showCob.IsChecked;
            TidewrightConfig.ShowDepthHud = _showDepthHud.IsChecked;
            TidewrightConfig.UnderwaterFireSuppression = _fireSuppress.IsChecked;
            TidewrightConfig.UnderfxEnabled = _underfx.IsChecked;
            TidewrightConfig.SsrEnabled = _ssr.IsChecked;
            TidewrightConfig.HighQuality = _highQuality.IsChecked;
            TidewrightConfig.AudioGain = _audioGain.Value;
            TidewrightConfig.UnderfxGodrays = _godrays.Value;
            TidewrightConfig.UnderfxCaustics = _caustics.Value;
            TidewrightConfig.UnderfxSnow = _snow.Value;

            ApplyClientSettingsToLive();
            TidewrightConfig.Save();

            if (CanEditGameplay())
            {
                if (!Net.Multiplayer || Net.Authority)
                    TidewrightConfig.GameplayVersion++;
                else
                    WaterNet.SendGameplayUpdate();
            }

            CloseScreen();
        }

        void OnResetDefaults(MyGuiControlButton _)
        {
            if (CanEditGameplay())
            {
                _gasTankBallast.IsChecked = true;
                _disableBlocks.IsChecked = true;
                _disableWeapons.IsChecked = true;
                _waterImpact.IsChecked = true;
                _parachute.IsChecked = true;
                _floatItems.IsChecked = true;
                _respawnPods.IsChecked = true;
                _collectorIce.Value = 1.0f;
                _crushMult.Value = 0.5f;
                _breathHold.Value = 15.0f;
            }
            _suppressWaterMod.IsChecked = true;
            _showCob.IsChecked = false;
            _showDepthHud.IsChecked = true;
            _fireSuppress.IsChecked = true;
            _underfx.IsChecked = true;
            _ssr.IsChecked = false;
            _highQuality.IsChecked = false;
            _audioGain.Value = 0.65f;
            _godrays.Value = 1.0f;
            _caustics.Value = 1.0f;
            _snow.Value = 1.0f;
        }

        static MyGuiControlCheckbox AddCheckbox(float x, float y, bool value, string toolTip)
        {
            var cb = AddCheckbox(new Vector2(x, y), value, toolTip);
            return cb;
        }
    }
}
#endif