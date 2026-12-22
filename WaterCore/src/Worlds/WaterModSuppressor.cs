// Toggleable suppressor for Jakaria Water Mod (workshop 2200451495) C# scripts.
// Data/WaterConfig.xml and planet SBC stay loaded; OceanConfig.AdoptWorkshopRadii() still reads radii.
using System;
using System.IO;
using System.Reflection;
using System.Xml;
using HarmonyLib;
using VRage.Game;

namespace HopelessWorlds
{
    internal static class WaterModSuppressor
    {
        internal const ulong WaterModPublishedId = 2200451495UL;
        internal const string WaterModFile = "2200451495.sbm";
        const string HarmonyId = "tidewright.watermod.suppressor";

        internal static bool SuppressWaterModScripts
        {
            get { return TidewrightConfig.SuppressWaterModScripts; }
            set { TidewrightConfig.SuppressWaterModScripts = value; }
        }
        internal static string ConfigPathOverride
        {
            get { return TidewrightConfig.ConfigPathOverride; }
            set { TidewrightConfig.ConfigPathOverride = value; }
        }
        static Harmony _harmony;
        static bool _loggedSkip;

        internal static bool ShouldSuppressMod(bool enabled, bool isBaseGame, ulong publishedFileId, string modId)
        {
            if (!enabled || isBaseGame) return false;
            if (publishedFileId == WaterModPublishedId) return true;
            return !string.IsNullOrEmpty(modId)
                && string.Equals(modId, WaterModFile, StringComparison.OrdinalIgnoreCase);
        }

        internal static string ConfigPath() { return TidewrightConfig.ConfigPath(); }

        internal static void Load() { TidewrightConfig.Load(); }

        internal static void Save() { TidewrightConfig.Save(); }

        internal static void Start()
        {
            Load();
            if (!File.Exists(ConfigPath())) Save();
            Install();
        }

        internal static void Stop()
        {
            try
            {
                if (_harmony != null) _harmony.UnpatchAll(HarmonyId);
            }
            catch (Exception) { }
            _harmony = null;
            _loggedSkip = false;
        }

        static void Install()
        {
            try
            {
                Type mgr = Type.GetType("Sandbox.Game.World.MyScriptManager, Sandbox.Game", false)
                    ?? Type.GetType("Sandbox.Game.World.MyScriptManager, Sandbox.Game, Version=0.0.0.0, Culture=neutral, PublicKeyToken=null", false);
                if (mgr == null)
                {
                    foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                    {
                        if (asm.GetName().Name != "Sandbox.Game") continue;
                        mgr = asm.GetType("Sandbox.Game.World.MyScriptManager", false);
                        if (mgr != null) break;
                    }
                }
                if (mgr == null)
                {
                    WLog.Line("watermod: Sandbox.Game.World.MyScriptManager not found; script suppressor inactive");
                    return;
                }
                MethodInfo target = mgr.GetMethod("LoadScripts",
                    BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
                    null, new[] { typeof(string), typeof(MyModContext) }, null);
                if (target == null)
                {
                    WLog.Line("watermod: MyScriptManager.LoadScripts(string, MyModContext) not found; script suppressor inactive");
                    return;
                }
                if (_harmony == null) _harmony = new Harmony(HarmonyId);
                _harmony.Patch(target, new HarmonyMethod(typeof(WaterModSuppressor), "LoadScriptsPrefix"));
                WLog.Line("watermod: script suppressor armed (2200451495=" + (SuppressWaterModScripts ? "suppressed" : "allowed") + ")");
            }
            catch (Exception ex)
            {
                WLog.Line("watermod: script suppressor not installed -- " + ex.Message);
            }
        }

        static bool LoadScriptsPrefix(string path, MyModContext mod)
        {
            try
            {
                if (mod == null) return true;
                ulong published = 0;
                try { published = mod.ModItem.PublishedFileId; }
                catch (Exception) { published = 0; }
                if (!ShouldSuppressMod(SuppressWaterModScripts, mod.IsBaseGame, published, mod.ModId))
                    return true;
                if (!_loggedSkip)
                {
                    _loggedSkip = true;
                    WLog.Line("watermod: skipped Jakaria Water Mod C# scripts (2200451495); Data/WaterConfig.xml kept");
                }
                return false;
            }
            catch (Exception)
            {
                return true;
            }
        }
    }
}
