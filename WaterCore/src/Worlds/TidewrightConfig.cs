// Unified persisted configuration for Tidewright (Pulsar client + Torch server).
// Backward-compatible with existing config.xml (<TidewrightConfig><SuppressWaterModScripts>...).
// Server-authoritative gameplay flags sync to MP clients via WaterNet (packet kind GameplayConfig = 6).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Xml;

namespace HopelessWorlds
{
    internal static class TidewrightConfig
    {
        // --- Compatibility & Water Mod suppressor ---
        internal static bool SuppressWaterModScripts = true;
        /// <summary>Servers that passed the nonce handshake, oldest first (a player's own list; WaterModSuppressor).</summary>
        internal const int MaxConfirmedServers = 32;
        static readonly List<ulong> _confirmedServers = new List<ulong>();

        internal static bool IsConfirmedServer(ulong serverId)
        {
            if (serverId == 0) return false;
            lock (_confirmedServers) return _confirmedServers.Contains(serverId);
        }

        internal static void RememberConfirmedServer(ulong serverId)
        {
            lock (_confirmedServers) { if (!AddConfirmed(serverId)) return; }
            Save();
        }

        internal static void ForgetConfirmedServer(ulong serverId)
        {
            lock (_confirmedServers) { if (!_confirmedServers.Remove(serverId)) return; }
            Save();
        }

        /// <summary>To the newest place; the oldest falls off past the cap. False when nothing changed. Under the list's lock.</summary>
        static bool AddConfirmed(ulong serverId)
        {
            int n = _confirmedServers.Count;
            if (serverId == 0 || (n > 0 && _confirmedServers[n - 1] == serverId)) return false;
            _confirmedServers.Remove(serverId);
            _confirmedServers.Add(serverId);
            if (_confirmedServers.Count > MaxConfirmedServers) _confirmedServers.RemoveAt(0);
            return true;
        }

        // --- Gameplay & Server-Authoritative Rules (synced to MP clients via WaterNet) ---
        internal static bool GasTankBallast = true;
        internal static bool DisableBlocksUnderwater = true;
        internal static bool DisableWeaponsUnderwater = true;
        internal static float CollectorIceRate = 1.0f;
        internal static float CrushDamageMultiplier = 0.5f;
        internal static float BreathHoldSeconds = 15.0f;
        internal static bool WaterImpactDamage = true;
        internal static bool ParachuteWaterDeploy = true;
        internal static bool FloatItemsAndBags = true;
        internal static bool RespawnPodWaterPlacement = true;
        internal static bool ForceCollectorWithCompanion = false;
        internal static bool ForceCrushWithCompanion = false;

        // --- Client Visuals, Audio & Builder Helpers (local only) ---
        internal static bool ShowCenterOfBuoyancy = false;
        internal static bool ShowDepthHud = true;
        internal static float DepthHudMinAltitude = 0f;
        internal static bool UnderwaterFireSuppression = true;
        internal static float AudioGain = 0.65f;
        internal static bool UnderfxEnabled = true;
        internal static float UnderfxGodrays = 1.0f;
        internal static float UnderfxCaustics = 1.0f;
        internal static float UnderfxSnow = 1.0f;
        internal static float UnderfxShimmer = 1.0f;
        internal static bool SsrEnabled = true;
        internal static bool HighQuality = false;

        // --- Runtime / MP sync state ---
        internal static string ConfigPathOverride;
        internal static int GameplayVersion;
        internal static bool GameplayFromServer;
        internal static bool CompanionModDetected;

        struct GameplaySnapshot
        {
            public bool Valid;
            public bool GasTankBallast, DisableBlocksUnderwater, DisableWeaponsUnderwater;
            public float CollectorIceRate, CrushDamageMultiplier, BreathHoldSeconds;
            public bool WaterImpactDamage, ParachuteWaterDeploy, FloatItemsAndBags, RespawnPodWaterPlacement;
            public bool ForceCollectorWithCompanion, ForceCrushWithCompanion;
        }

        static GameplaySnapshot _localGameplay;

        static GameplaySnapshot CaptureGameplay()
        {
            return new GameplaySnapshot
            {
                Valid = true,
                GasTankBallast = GasTankBallast,
                DisableBlocksUnderwater = DisableBlocksUnderwater,
                DisableWeaponsUnderwater = DisableWeaponsUnderwater,
                CollectorIceRate = CollectorIceRate,
                CrushDamageMultiplier = CrushDamageMultiplier,
                BreathHoldSeconds = BreathHoldSeconds,
                WaterImpactDamage = WaterImpactDamage,
                ParachuteWaterDeploy = ParachuteWaterDeploy,
                FloatItemsAndBags = FloatItemsAndBags,
                RespawnPodWaterPlacement = RespawnPodWaterPlacement,
                ForceCollectorWithCompanion = ForceCollectorWithCompanion,
                ForceCrushWithCompanion = ForceCrushWithCompanion,
            };
        }

        static void ApplySnapshot(GameplaySnapshot s)
        {
            GasTankBallast = s.GasTankBallast;
            DisableBlocksUnderwater = s.DisableBlocksUnderwater;
            DisableWeaponsUnderwater = s.DisableWeaponsUnderwater;
            CollectorIceRate = s.CollectorIceRate;
            CrushDamageMultiplier = s.CrushDamageMultiplier;
            BreathHoldSeconds = s.BreathHoldSeconds;
            WaterImpactDamage = s.WaterImpactDamage;
            ParachuteWaterDeploy = s.ParachuteWaterDeploy;
            FloatItemsAndBags = s.FloatItemsAndBags;
            RespawnPodWaterPlacement = s.RespawnPodWaterPlacement;
            ForceCollectorWithCompanion = s.ForceCollectorWithCompanion;
            ForceCrushWithCompanion = s.ForceCrushWithCompanion;
        }

        internal static void RestoreLocalGameplay()
        {
            if (GameplayFromServer && _localGameplay.Valid)
                ApplySnapshot(_localGameplay);
            GameplayFromServer = false;
            _localGameplay.Valid = false;
        }

        internal static bool EffectiveCollectorEnabled
        {
            get { return CollectorIceRate > 0.001f && (!CompanionModDetected || ForceCollectorWithCompanion); }
        }

        internal static bool EffectiveGridCrushEnabled
        {
            get { return CrushDamageMultiplier > 0.001f && (!CompanionModDetected || ForceCrushWithCompanion); }
        }

        internal static bool EffectiveCharacterCrushEnabled
        {
            get { return CrushDamageMultiplier > 0.001f; }
        }

        internal static string ConfigPath()
        {
            if (!string.IsNullOrEmpty(ConfigPathOverride)) return ConfigPathOverride;
            if (!string.IsNullOrEmpty(Net.HostFolder))
                return Path.Combine(Net.HostFolder, "Tidewright_Config.xml");
            string root = null;
            try { root = VRage.FileSystem.MyFileSystem.UserDataPath; } catch (Exception) { }
            if (string.IsNullOrEmpty(root))
                root = AppDomain.CurrentDomain.BaseDirectory;
            if (string.IsNullOrEmpty(root))
                return Path.Combine(".", "Tidewright", "config.xml");
            return Path.Combine(root, "Tidewright", "config.xml");
        }

        internal static void ResetDefaults()
        {
            SuppressWaterModScripts = true;
            lock (_confirmedServers) _confirmedServers.Clear();
            GasTankBallast = true;
            DisableBlocksUnderwater = true;
            DisableWeaponsUnderwater = true;
            CollectorIceRate = 1.0f;
            CrushDamageMultiplier = 0.5f;
            BreathHoldSeconds = 15.0f;
            WaterImpactDamage = true;
            ParachuteWaterDeploy = true;
            FloatItemsAndBags = true;
            RespawnPodWaterPlacement = true;
            ForceCollectorWithCompanion = false;
            ForceCrushWithCompanion = false;

            ShowCenterOfBuoyancy = false;
            ShowDepthHud = true;
            DepthHudMinAltitude = 0f;
            UnderwaterFireSuppression = true;
            AudioGain = 0.65f;
            UnderfxEnabled = true;
            UnderfxGodrays = 1.0f;
            UnderfxCaustics = 1.0f;
            UnderfxSnow = 1.0f;
            UnderfxShimmer = 1.0f;
            SsrEnabled = true;
            HighQuality = false;
            GameplayFromServer = false;
            _localGameplay.Valid = false;
            GameplayVersion++;
        }

        internal static void Load()
        {
            ResetDefaults();
            string path = ConfigPath();
            try
            {
                if (!File.Exists(path)) return;
                var doc = new XmlDocument { XmlResolver = null };
                doc.Load(path);

                SuppressWaterModScripts = ReadBool(doc, "//SuppressWaterModScripts", SuppressWaterModScripts);
                lock (_confirmedServers)
                    foreach (XmlNode node in doc.SelectNodes("//ConfirmedTidewrightServers/Server"))
                    {
                        ulong id;
                        if (ulong.TryParse(node.InnerText.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out id)) AddConfirmed(id);
                    }
                GasTankBallast = ReadBool(doc, "//GasTankBallast", GasTankBallast);
                DisableBlocksUnderwater = ReadBool(doc, "//DisableBlocksUnderwater", DisableBlocksUnderwater);
                DisableWeaponsUnderwater = ReadBool(doc, "//DisableWeaponsUnderwater", DisableWeaponsUnderwater);
                CollectorIceRate = Clamp(ReadFloat(doc, "//CollectorIceRate", CollectorIceRate), 0f, 10f);
                CrushDamageMultiplier = Clamp(ReadFloat(doc, "//CrushDamageMultiplier", CrushDamageMultiplier), 0f, 5f);
                BreathHoldSeconds = Clamp(ReadFloat(doc, "//BreathHoldSeconds", BreathHoldSeconds), 0f, 60f);
                WaterImpactDamage = ReadBool(doc, "//WaterImpactDamage", WaterImpactDamage);
                ParachuteWaterDeploy = ReadBool(doc, "//ParachuteWaterDeploy", ParachuteWaterDeploy);
                FloatItemsAndBags = ReadBool(doc, "//FloatItemsAndBags", FloatItemsAndBags);
                RespawnPodWaterPlacement = ReadBool(doc, "//RespawnPodWaterPlacement", RespawnPodWaterPlacement);
                ForceCollectorWithCompanion = ReadBool(doc, "//ForceCollectorWithCompanion", ForceCollectorWithCompanion);
                ForceCrushWithCompanion = ReadBool(doc, "//ForceCrushWithCompanion", ForceCrushWithCompanion);

                ShowCenterOfBuoyancy = ReadBool(doc, "//ShowCenterOfBuoyancy", ShowCenterOfBuoyancy);
                ShowDepthHud = ReadBool(doc, "//ShowDepthHud", ShowDepthHud);
                DepthHudMinAltitude = Clamp(ReadFloat(doc, "//DepthHudMinAltitude", DepthHudMinAltitude), 0f, 5000f);
                UnderwaterFireSuppression = ReadBool(doc, "//UnderwaterFireSuppression", UnderwaterFireSuppression);
                AudioGain = Clamp(ReadFloat(doc, "//AudioGain", AudioGain), 0f, 1f);
                UnderfxEnabled = ReadBool(doc, "//UnderfxEnabled", UnderfxEnabled);
                UnderfxGodrays = Clamp(ReadFloat(doc, "//UnderfxGodrays", UnderfxGodrays), 0f, 3f);
                UnderfxCaustics = Clamp(ReadFloat(doc, "//UnderfxCaustics", UnderfxCaustics), 0f, 3f);
                UnderfxSnow = Clamp(ReadFloat(doc, "//UnderfxSnow", UnderfxSnow), 0f, 3f);
                UnderfxShimmer = Clamp(ReadFloat(doc, "//UnderfxShimmer", UnderfxShimmer), 0f, 2f);
                SsrEnabled = ReadBool(doc, "//SsrEnabled", SsrEnabled);
                HighQuality = ReadBool(doc, "//HighQuality", HighQuality);
                GameplayVersion++;
            }
            catch (Exception ex)
            {
                WLog.Line("tidewright config: load failed -- " + ex.Message);
            }
        }

        internal static void Save()
        {
            string path = ConfigPath();
            string temp = null;
            try
            {
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                var doc = new XmlDocument();
                doc.AppendChild(doc.CreateXmlDeclaration("1.0", "utf-8", null));
                XmlElement root = doc.CreateElement("TidewrightConfig");
                doc.AppendChild(root);

                // When connected as an MP client with server-synced gameplay rules,
                // keep persisting the player's own local gameplay settings to config.xml so MP rules never clobber local SP config.
                GameplaySnapshot g = (GameplayFromServer && _localGameplay.Valid)
                    ? _localGameplay : CaptureGameplay();

                WriteBool(doc, root, "SuppressWaterModScripts", SuppressWaterModScripts);
                XmlElement servers = doc.CreateElement("ConfirmedTidewrightServers");
                root.AppendChild(servers);
                lock (_confirmedServers)
                    foreach (ulong id in _confirmedServers)
                    {
                        XmlElement el = doc.CreateElement("Server");
                        el.InnerText = id.ToString(CultureInfo.InvariantCulture);
                        servers.AppendChild(el);
                    }
                WriteBool(doc, root, "GasTankBallast", g.GasTankBallast);
                WriteBool(doc, root, "DisableBlocksUnderwater", g.DisableBlocksUnderwater);
                WriteBool(doc, root, "DisableWeaponsUnderwater", g.DisableWeaponsUnderwater);
                WriteFloat(doc, root, "CollectorIceRate", Clamp(g.CollectorIceRate, 0f, 10f));
                WriteFloat(doc, root, "CrushDamageMultiplier", Clamp(g.CrushDamageMultiplier, 0f, 5f));
                WriteFloat(doc, root, "BreathHoldSeconds", Clamp(g.BreathHoldSeconds, 0f, 60f));
                WriteBool(doc, root, "WaterImpactDamage", g.WaterImpactDamage);
                WriteBool(doc, root, "ParachuteWaterDeploy", g.ParachuteWaterDeploy);
                WriteBool(doc, root, "FloatItemsAndBags", g.FloatItemsAndBags);
                WriteBool(doc, root, "RespawnPodWaterPlacement", g.RespawnPodWaterPlacement);
                WriteBool(doc, root, "ForceCollectorWithCompanion", g.ForceCollectorWithCompanion);
                WriteBool(doc, root, "ForceCrushWithCompanion", g.ForceCrushWithCompanion);

                WriteBool(doc, root, "ShowCenterOfBuoyancy", ShowCenterOfBuoyancy);
                WriteBool(doc, root, "ShowDepthHud", ShowDepthHud);
                WriteFloat(doc, root, "DepthHudMinAltitude", Clamp(DepthHudMinAltitude, 0f, 5000f));
                WriteBool(doc, root, "UnderwaterFireSuppression", UnderwaterFireSuppression);
                WriteFloat(doc, root, "AudioGain", Clamp(AudioGain, 0f, 1f));
                WriteBool(doc, root, "UnderfxEnabled", UnderfxEnabled);
                WriteFloat(doc, root, "UnderfxGodrays", Clamp(UnderfxGodrays, 0f, 3f));
                WriteFloat(doc, root, "UnderfxCaustics", Clamp(UnderfxCaustics, 0f, 3f));
                WriteFloat(doc, root, "UnderfxSnow", Clamp(UnderfxSnow, 0f, 3f));
                WriteFloat(doc, root, "UnderfxShimmer", Clamp(UnderfxShimmer, 0f, 2f));
                WriteBool(doc, root, "SsrEnabled", SsrEnabled);
                WriteBool(doc, root, "HighQuality", HighQuality);

                temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                doc.Save(temp);
                if (File.Exists(path)) File.Delete(path);
                File.Move(temp, path);
                temp = null;
            }
            catch (Exception ex)
            {
                WLog.Line("tidewright config: save failed -- " + ex.Message);
                try { if (temp != null && File.Exists(temp)) File.Delete(temp); } catch { }
            }
        }

        internal static List<string> FormatGameplayLines()
        {
            return new List<string>
            {
                "ballast|" + (GasTankBallast ? "1" : "0"),
                "blockrules|" + (DisableBlocksUnderwater ? "1" : "0"),
                "weaponrules|" + (DisableWeaponsUnderwater ? "1" : "0"),
                "collector|" + Clamp(CollectorIceRate, 0f, 10f).ToString("R", CultureInfo.InvariantCulture),
                "crush|" + Clamp(CrushDamageMultiplier, 0f, 5f).ToString("R", CultureInfo.InvariantCulture),
                "breath|" + Clamp(BreathHoldSeconds, 0f, 60f).ToString("R", CultureInfo.InvariantCulture),
                "impact|" + (WaterImpactDamage ? "1" : "0"),
                "parachute|" + (ParachuteWaterDeploy ? "1" : "0"),
                "floatitems|" + (FloatItemsAndBags ? "1" : "0"),
                "respawnpods|" + (RespawnPodWaterPlacement ? "1" : "0"),
                "forcecollector|" + (ForceCollectorWithCompanion ? "1" : "0"),
                "forcecrush|" + (ForceCrushWithCompanion ? "1" : "0"),
            };
        }

        internal static bool ApplyGameplayLines(IEnumerable<string> lines, bool fromServer)
        {
            if (lines == null) return false;
            if (fromServer && !GameplayFromServer)
                _localGameplay = CaptureGameplay();
            bool changed = false;
            foreach (string line in lines)
            {
                if (string.IsNullOrEmpty(line)) continue;
                int sep = line.IndexOf('|');
                if (sep <= 0 || sep + 1 >= line.Length) continue;
                string key = line.Substring(0, sep);
                string val = line.Substring(sep + 1);
                float fv;
                switch (key)
                {
                    case "ballast": { bool b = val != "0"; if (GasTankBallast != b) { GasTankBallast = b; changed = true; } break; }
                    case "blockrules": { bool b = val != "0"; if (DisableBlocksUnderwater != b) { DisableBlocksUnderwater = b; changed = true; } break; }
                    case "weaponrules": { bool b = val != "0"; if (DisableWeaponsUnderwater != b) { DisableWeaponsUnderwater = b; changed = true; } break; }
                    case "collector":
                        if (float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out fv) && !float.IsNaN(fv) && !float.IsInfinity(fv))
                        { fv = Clamp(fv, 0f, 10f); if (Math.Abs(CollectorIceRate - fv) > 1e-4f) { CollectorIceRate = fv; changed = true; } }
                        break;
                    case "crush":
                        if (float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out fv) && !float.IsNaN(fv) && !float.IsInfinity(fv))
                        { fv = Clamp(fv, 0f, 5f); if (Math.Abs(CrushDamageMultiplier - fv) > 1e-4f) { CrushDamageMultiplier = fv; changed = true; } }
                        break;
                    case "breath":
                        if (float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out fv) && !float.IsNaN(fv) && !float.IsInfinity(fv))
                        { fv = Clamp(fv, 0f, 60f); if (Math.Abs(BreathHoldSeconds - fv) > 1e-4f) { BreathHoldSeconds = fv; changed = true; } }
                        break;
                    case "impact": { bool b = val != "0"; if (WaterImpactDamage != b) { WaterImpactDamage = b; changed = true; } break; }
                    case "parachute": { bool b = val != "0"; if (ParachuteWaterDeploy != b) { ParachuteWaterDeploy = b; changed = true; } break; }
                    case "floatitems": { bool b = val != "0"; if (FloatItemsAndBags != b) { FloatItemsAndBags = b; changed = true; } break; }
                    case "respawnpods": { bool b = val != "0"; if (RespawnPodWaterPlacement != b) { RespawnPodWaterPlacement = b; changed = true; } break; }
                    case "forcecollector": { bool b = val != "0"; if (ForceCollectorWithCompanion != b) { ForceCollectorWithCompanion = b; changed = true; } break; }
                    case "forcecrush": { bool b = val != "0"; if (ForceCrushWithCompanion != b) { ForceCrushWithCompanion = b; changed = true; } break; }
                }
            }
            if (fromServer) GameplayFromServer = true;
            else if (changed) GameplayVersion++;
            return changed;
        }

        internal static void DetectCompanionMod()
        {
            CompanionModDetected = false;
            try
            {
                var mgr = Sandbox.Definitions.MyDefinitionManager.Static;
                if (mgr == null) return;
                Sandbox.Definitions.MyCubeBlockDefinition def;
                VRage.Game.MyDefinitionId id;
                if (VRage.Game.MyDefinitionId.TryParse("MyObjectBuilder_Collector/Revale_SubmersiblePumpLarge", out id)
                    && mgr.TryGetCubeBlockDefinition(id, out def) && def != null)
                {
                    CompanionModDetected = true;
                    WLog.Line("tidewright config: companion submersible pump mod detected -- plugin basic collector/grid-crush auto-yielding");
                }
            }
            catch (Exception ex)
            {
                WLog.Line("tidewright config: companion mod probe skipped -- " + ex.Message);
            }
        }

        static bool ReadBool(XmlDocument doc, string xpath, bool fallback)
        {
            XmlNode node = doc.SelectSingleNode(xpath);
            if (node == null || string.IsNullOrEmpty(node.InnerText)) return fallback;
            bool v;
            if (bool.TryParse(node.InnerText.Trim(), out v)) return v;
            WLog.Line("tidewright config: unrecognised value '" + node.InnerText.Trim() + "' for " + xpath + ", defaulting to " + (fallback ? "true" : "false"));
            return fallback;
        }

        static float ReadFloat(XmlDocument doc, string xpath, float fallback)
        {
            XmlNode node = doc.SelectSingleNode(xpath);
            if (node == null || string.IsNullOrEmpty(node.InnerText)) return fallback;
            float v;
            if (float.TryParse(node.InnerText.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v) && !float.IsNaN(v) && !float.IsInfinity(v))
                return v;
            return fallback;
        }

        static void WriteBool(XmlDocument doc, XmlElement root, string name, bool value)
        {
            XmlElement el = doc.CreateElement(name);
            el.InnerText = value ? "true" : "false";
            root.AppendChild(el);
        }

        static void WriteFloat(XmlDocument doc, XmlElement root, string name, float value)
        {
            XmlElement el = doc.CreateElement(name);
            el.InnerText = value.ToString("0.###", CultureInfo.InvariantCulture);
            root.AppendChild(el);
        }

        static float Clamp(float v, float lo, float hi)
        {
            if (float.IsNaN(v) || float.IsInfinity(v)) return lo;
            return v < lo ? lo : (v > hi ? hi : v);
        }
    }
}
