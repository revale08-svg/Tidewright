// Toggleable suppressor for Jakaria Water Mod (workshop 2200451495) C# scripts.
// Data/WaterConfig.xml and planet SBC stay loaded; OceanConfig.AdoptWorkshopRadii() still reads radii.
//
// Viktor #531 Non-blocking Note: On multiplayer clients, we DON'T suppress Water Mod scripts at load time
// because LoadScripts runs BEFORE the network Hello/token exchange. If the server doesn't have Tidewright,
// the client needs Water Mod to work. If the server DOES have Tidewright, the server's authoritative water
// state takes precedence regardless of local Water Mod scripts. Net.ServerConfirmed gates client sim.
using System;
using System.IO;
using System.Reflection;
using System.Xml;
using HarmonyLib;
using Sandbox.ModAPI;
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
        static bool _loggedMpDefer;

        /// <summary>Check if we should suppress Water Mod scripts. Returns false for MP clients because
        /// LoadScripts runs before Hello exchange and we don't know if the server has Tidewright yet.</summary>
        internal static bool ShouldSuppressMod(bool enabled, bool isBaseGame, ulong publishedFileId, string modId)
        {
            if (!enabled || isBaseGame) return false;
            // Viktor #531: On multiplayer client, DON'T suppress at load time — LoadScripts runs before Hello.
            // If server has Tidewright, Net.ServerConfirmed gates the client sim anyway.
            // If server lacks Tidewright, Water Mod scripts must remain active.
            if (IsMultiplayerClient())
            {
                if (!_loggedMpDefer)
                {
                    _loggedMpDefer = true;
                    WLog.Line("watermod: multiplayer client detected — NOT suppressing Water Mod scripts at load time (server confirmation pending)");
                }
                return false;
            }
            if (publishedFileId == WaterModPublishedId) return true;
            return !string.IsNullOrEmpty(modId)
                && string.Equals(modId, WaterModFile, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Check if we're a multiplayer client (not host/server). Called at load time before Hello.</summary>
        static bool IsMultiplayerClient()
        {
            try
            {
                var mp = MyAPIGateway.Multiplayer;
                if (mp == null) return false;  // SP or not ready
                if (!mp.MultiplayerActive) return false;  // SP
                if (mp.IsServer) return false;  // We're the server/host
                return true;  // We're a client
            }
            catch (Exception) { return false; }
        }

        internal static string ConfigPath() { return TidewrightConfig.ConfigPath(); }

        internal static void Load() { TidewrightConfig.Load(); }

        internal static void Save() { TidewrightConfig.Save(); }

        internal static void Start()
        {
            Load();
            if (!File.Exists(ConfigPath())) Save();
            _loggedMpDefer = false;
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
            _loggedMpDefer = false;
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
                WLog.Line("watermod: script suppressor armed (2200451495=" + (SuppressWaterModScripts ? "suppressed" : "allowed") + "; MP client defers to server confirmation)");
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
