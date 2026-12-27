// Toggleable suppressor for Jakaria Water Mod (workshop 2200451495) C# scripts.
// Data/WaterConfig.xml, fish, models and planet SBC stay loaded; OceanConfig.AdoptWorkshopRadii() still reads radii.
//
// Viktor #531: scripts load (MyScriptManager.LoadScripts) before a player's plugin can ask the server anything, so on a multiplayer
// client the decision comes from memory: scripts are skipped only for a server that has already confirmed Tidewright
// (TidewrightConfig.IsConfirmedServer). The first join keeps them and remembers the server; a remembered server that no longer
// answers is forgotten again. Single player, a listen host and a dedicated server run Tidewright themselves and always skip.
using System;
using System.IO;
using System.Reflection;
using HarmonyLib;
using Sandbox.Engine.Multiplayer;
using Sandbox.Game.Multiplayer;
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
        static ulong _scriptsLoadedOn, _scriptsSkippedOn;               // the server this load was for (0: none, or we are the server)

        static bool IsWaterMod(ulong publishedFileId, string modId)
        {
            return publishedFileId == WaterModPublishedId || string.Equals(modId, WaterModFile, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>The server we are on. MyAPIGateway.Multiplayer is still null while scripts load; MyMultiplayer.Static is not.</summary>
        internal static ulong CurrentServerId()
        {
            var mp = MyMultiplayer.Static;
            return mp != null ? mp.ServerId : 0UL;
        }

        internal static bool ShouldSuppressMod(bool enabled, bool isBaseGame, ulong publishedFileId, string modId)
        {
            return ShouldSuppressMod(enabled, isBaseGame, publishedFileId, modId, Sync.IsServer, CurrentServerId());
        }

        internal static bool ShouldSuppressMod(bool enabled, bool isBaseGame, ulong publishedFileId, string modId, bool isServer, ulong serverId)
        {
            if (!enabled || isBaseGame || !IsWaterMod(publishedFileId, modId)) return false;
            return isServer || TidewrightConfig.IsConfirmedServer(serverId);
        }

        /// <summary>What was decided for Water Mod's scripts while joining this server.</summary>
        internal static void NoteLoad(bool skipped, ulong serverId)
        {
            _scriptsLoadedOn = skipped ? 0 : serverId;
            _scriptsSkippedOn = skipped ? serverId : 0;
        }

        /// <summary>A player: the server passed the nonce handshake. Remember it; returns a chat line when Water Mod's scripts also run.</summary>
        internal static string OnServerConfirmed(ulong serverId)
        {
            if (serverId == 0) return null;
            TidewrightConfig.RememberConfirmedServer(serverId);
            if (_scriptsLoadedOn != serverId) return null;
            _scriptsLoadedOn = 0;
            return "Tidewright server confirmed (with Water Mod assets): reconnect once to suppress duplicate Water Mod scripts while keeping its assets.";
        }

        /// <summary>A player: the server has not answered. If Water Mod's scripts were skipped for it, forget it; returns the chat line.</summary>
        internal static string OnServerUnconfirmed(ulong serverId)
        {
            if (serverId == 0 || _scriptsSkippedOn != serverId) return null;
            _scriptsSkippedOn = 0;
            TidewrightConfig.ForgetConfirmedServer(serverId);
            WLog.Line("watermod: server " + serverId + " did not confirm Tidewright -- forgotten; its Water Mod scripts load on the next join");
            return "This server no longer confirms Tidewright: reconnect once to load its Water Mod scripts again.";
        }

        internal static void SessionEnding() { _scriptsLoadedOn = 0; _scriptsSkippedOn = 0; }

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
            SessionEnding();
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
                WLog.Line("watermod: script suppressor armed (2200451495=" + (SuppressWaterModScripts ? "suppressed" : "allowed") + "; on a multiplayer client only for servers that confirmed Tidewright)");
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
                if (mod == null || mod.IsBaseGame || !SuppressWaterModScripts) return true;
                ulong published = 0;
                try { published = mod.ModItem.PublishedFileId; }
                catch (Exception) { published = 0; }
                if (!IsWaterMod(published, mod.ModId)) return true;
                bool server = Sync.IsServer;
                ulong serverId = server ? 0 : CurrentServerId();
                bool skip = ShouldSuppressMod(true, false, published, mod.ModId, server, serverId);
                NoteLoad(skip, serverId);
                WLog.Line(skip ? "watermod: skipped Jakaria Water Mod C# scripts (2200451495); Data/WaterConfig.xml kept"
                    : "watermod: Water Mod C# scripts load normally -- server " + serverId + " has not confirmed Tidewright");
                return !skip;
            }
            catch (Exception)
            {
                return true;
            }
        }
    }
}
