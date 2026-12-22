using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Xml;
using Sandbox.ModAPI;
using VRage.Game;

namespace HopelessWater
{
    internal struct BlockWaterRule
    {
        public bool FunctionalUnderwater;
        public bool FunctionalAboveWater;
        public float MaxFunctionalPressure;
        public float MaximumPressure;
        public bool PlayDamageEffect;
        public bool IsPressurized;
        public bool IsWeapon;
    }

    internal struct CharacterWaterRule
    {
        public float MaximumPressure;
        public float Breath;
        public float DrowningDamage;
        public bool CanBreathUnderwater;
    }

    internal struct MaterialWaterRule
    {
        public double Density;
        public string CollectedItem;
        public float CollectedAmount;
    }

    internal struct RespawnPodWaterRule
    {
        public double SpawnAltitude;
        public bool SpawnOnWater;
        public bool SpawnOnLand;
    }

    internal static class WaterRulesConfig
    {
        static readonly Dictionary<string, BlockWaterRule> Blocks = new Dictionary<string, BlockWaterRule>(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<MyDefinitionId, BlockWaterRule> BlockDefCache = new Dictionary<MyDefinitionId, BlockWaterRule>();
        static readonly Dictionary<string, CharacterWaterRule> Characters = new Dictionary<string, CharacterWaterRule>(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, MaterialWaterRule> Materials = new Dictionary<string, MaterialWaterRule>(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, RespawnPodWaterRule> RespawnPods = new Dictionary<string, RespawnPodWaterRule>(StringComparer.OrdinalIgnoreCase);
        static bool _adopted;

        internal static void ResetSession() { _adopted = false; BlockDefCache.Clear(); }

        internal static void ResetDefaults()
        {
            Blocks.Clear();
            BlockDefCache.Clear();
            Characters.Clear();
            Materials.Clear();
            RespawnPods.Clear();

            var def = new BlockWaterRule
            {
                FunctionalUnderwater = true,
                FunctionalAboveWater = true,
                MaxFunctionalPressure = float.PositiveInfinity,
                MaximumPressure = 2500f,
                PlayDamageEffect = false,
                IsPressurized = false,
                IsWeapon = false
            };

            void Block(string type, string subtype, bool functionalUnderwater, bool functionalAboveWater, bool isWeapon, bool isPressurized, float maxPressureKpa)
            {
                var r = def;
                r.FunctionalUnderwater = functionalUnderwater;
                r.FunctionalAboveWater = functionalAboveWater;
                r.IsWeapon = isWeapon;
                r.IsPressurized = isPressurized;
                if (maxPressureKpa > 0f) r.MaximumPressure = maxPressureKpa;
                Blocks[Key(type, subtype)] = r;
            }

            Block("SolarPanel", "LargeBlockSolarPanel", false, true, false, false, 0f);
            Block("SolarPanel", "SmallBlockSolarPanel", false, true, false, false, 0f);
            Block("OxygenFarm", "LargeBlockOxygenFarm", false, true, false, false, 0f);
            Block("JumpDrive", "LargeJumpDrive", false, true, false, false, 0f);
            Block("Thrust", "LargeBlockSmallThrust", false, true, false, false, 0f);
            Block("Thrust", "LargeBlockLargeThrust", false, true, false, false, 0f);
            Block("Thrust", "SmallBlockSmallThrust", false, true, false, false, 0f);
            Block("Thrust", "SmallBlockLargeThrust", false, true, false, false, 0f);
            Block("Thrust", "LargeBlockSmallModularThruster", false, true, false, false, 0f);
            Block("Thrust", "LargeBlockLargeModularThruster", false, true, false, false, 0f);
            Block("Thrust", "SmallBlockSmallModularThruster", false, true, false, false, 0f);
            Block("Thrust", "SmallBlockLargeModularThruster", false, true, false, false, 0f);
            Block("Thrust", "LargeBlockSmallThrustSciFi", false, true, false, false, 0f);
            Block("Thrust", "LargeBlockLargeThrustSciFi", false, true, false, false, 0f);
            Block("Thrust", "SmallBlockSmallThrustSciFi", false, true, false, false, 0f);
            Block("Thrust", "SmallBlockLargeThrustSciFi", false, true, false, false, 0f);

            Block("LargeGatlingTurret", "", false, true, true, false, 0f);
            Block("LargeGatlingTurret", "SmallGatlingTurret", false, true, true, false, 0f);
            Block("LargeMissileTurret", "", false, true, true, false, 0f);
            Block("LargeMissileTurret", "SmallMissileTurret", false, true, true, false, 0f);
            Block("LargeMissileTurret", "LargeCalibreTurret", false, true, true, false, 0f);
            Block("LargeMissileTurret", "LargeBlockMediumCalibreTurret", false, true, true, false, 0f);
            Block("LargeMissileTurret", "SmallBlockMediumCalibreTurret", false, true, true, false, 0f);
            Block("InteriorTurret", "LargeInteriorTurret", false, true, true, false, 0f);
            Block("SmallMissileLauncher", "", false, true, true, false, 0f);
            Block("SmallMissileLauncher", "LargeMissileLauncher", false, true, true, false, 0f);
            Block("SmallMissileLauncher", "SmallMissileLauncherWarfare2", false, true, true, false, 0f);
            Block("SmallMissileLauncher", "LargeBlockLargeCalibreGun", false, true, true, false, 0f);
            Block("SmallMissileLauncherReload", "SmallRocketLauncherReload", false, true, true, false, 0f);
            Block("SmallMissileLauncherReload", "SmallBlockMediumCalibreGun", false, true, true, false, 0f);
            Block("SmallMissileLauncherReload", "LargeRailgun", false, true, true, false, 0f);
            Block("SmallMissileLauncherReload", "SmallRailgun", false, true, true, false, 0f);
            Block("SmallGatlingGun", "", false, true, true, false, 0f);
            Block("SmallGatlingGun", "SmallBlockAutocannon", false, true, true, false, 0f);
            Block("SmallGatlingGun", "SmallGatlingGunWarfare2", false, true, true, false, 0f);
            Block("LargeGatlingTurret", "AutoCannonTurret", false, true, true, false, 0f);

            Block("Cockpit", "LargeBlockCockpit", true, true, false, true, 4014.08f);
            Block("Cockpit", "SmallBlockCockpit", true, true, false, true, 4014.08f);
            Block("Cockpit", "DBSmallBlockFighterCockpit", true, true, false, true, 4014.08f);
            Block("Cockpit", "RoverCockpit", true, true, false, true, 4014.08f);

            Characters["Default_Astronaut"] = new CharacterWaterRule { MaximumPressure = 2940f, Breath = 15f, DrowningDamage = 10f, CanBreathUnderwater = false };
            Characters["Default_Astronaut_Female"] = new CharacterWaterRule { MaximumPressure = 2940f, Breath = 15f, DrowningDamage = 10f, CanBreathUnderwater = false };
            Characters["SpaceSpiderBlack"] = new CharacterWaterRule { MaximumPressure = 10035.2f, Breath = 30f, DrowningDamage = 10f, CanBreathUnderwater = true };
            Characters["SpaceSpiderBrown"] = new CharacterWaterRule { MaximumPressure = 10035.2f, Breath = 30f, DrowningDamage = 10f, CanBreathUnderwater = true };
            Characters["SpaceSpiderGreen"] = new CharacterWaterRule { MaximumPressure = 10035.2f, Breath = 30f, DrowningDamage = 10f, CanBreathUnderwater = true };
            Characters["Space_Wolf"] = new CharacterWaterRule { MaximumPressure = 501.76f, Breath = 30f, DrowningDamage = 10f, CanBreathUnderwater = false };

            Materials["Water"] = new MaterialWaterRule { Density = 1024, CollectedItem = "Ice", CollectedAmount = 10f };
            Materials["Lava"] = new MaterialWaterRule { Density = 3100, CollectedItem = "Stone", CollectedAmount = 5f };

            RespawnPods["Respawn Boat"] = new RespawnPodWaterRule { SpawnAltitude = 2.0, SpawnOnWater = true, SpawnOnLand = false };
            RespawnPods["RespawnPlanetPod"] = new RespawnPodWaterRule { SpawnAltitude = 1000.0, SpawnOnWater = false, SpawnOnLand = true };
        }

        internal static void AdoptWorkshopConfigs()
        {
            if (_adopted) return;
            ResetDefaults();
            var session = MyAPIGateway.Session;
            var utilities = MyAPIGateway.Utilities;
            if (session == null || utilities == null || session.Mods == null) { _adopted = true; return; }
            int loaded = 0;
            foreach (var mod in session.Mods)
            {
                try
                {
                    if (!utilities.FileExistsInModLocation("Data\\WaterConfig.xml", mod)) continue;
                    using (var reader = utilities.ReadFileInModLocation("Data\\WaterConfig.xml", mod))
                    {
                        if (reader != null) ParseXml(reader);
                    }
                    loaded++;
                }
                catch (Exception ex) { Log.Line("water rules: WaterConfig skipped -- " + ex.Message); }
            }
            _adopted = true;
            if (loaded > 0) Log.Line("water rules: merged WaterConfig from " + loaded + " mod(s); " + Blocks.Count + " block rule(s)");
        }

        internal static void ParseXml(TextReader reader)
        {
            BlockDefCache.Clear();
            var document = new XmlDocument { XmlResolver = null };
            document.Load(reader);

            foreach (XmlElement block in document.SelectNodes("/WaterConfig/BlockConfigs/BlockConfig"))
            {
                string typeId = NormalizeType(block.GetAttribute("TypeId"));
                string subtypeId = block.GetAttribute("SubtypeId") ?? string.Empty;
                if (typeId.Length == 0) continue;
                BlockWaterRule rule;
                if (!Blocks.TryGetValue(Key(typeId, subtypeId), out rule))
                {
                    rule = new BlockWaterRule
                    {
                        FunctionalUnderwater = true,
                        FunctionalAboveWater = true,
                        MaxFunctionalPressure = float.PositiveInfinity,
                        MaximumPressure = 2500f,
                        PlayDamageEffect = false,
                        IsPressurized = false,
                        IsWeapon = false
                    };
                }
                rule.FunctionalUnderwater = ReadBoolAttr(block, "FunctionalUnderwater", rule.FunctionalUnderwater);
                rule.FunctionalAboveWater = ReadBoolAttr(block, "FunctionalAboveWater", rule.FunctionalAboveWater);
                rule.PlayDamageEffect = ReadBoolAttr(block, "PlayDamageEffect", rule.PlayDamageEffect);
                rule.IsPressurized = ReadBoolAttr(block, "IsPressurized", rule.IsPressurized);
                float maxPress;
                if (float.TryParse(block.GetAttribute("MaximumPressure"), NumberStyles.Float, CultureInfo.InvariantCulture, out maxPress))
                    rule.MaximumPressure = maxPress < 0f ? float.PositiveInfinity : maxPress;
                float maxFunc;
                if (float.TryParse(block.GetAttribute("MaxFunctionalPressure"), NumberStyles.Float, CultureInfo.InvariantCulture, out maxFunc))
                    rule.MaxFunctionalPressure = maxFunc < 0f ? float.PositiveInfinity : maxFunc;
                if (!rule.IsWeapon && LooksLikeWeaponType(typeId)) rule.IsWeapon = true;
                Blocks[Key(typeId, subtypeId)] = rule;
            }

            foreach (XmlElement ch in document.SelectNodes("/WaterConfig/CharacterConfigs/CharacterConfig"))
            {
                string subtypeId = ch.GetAttribute("SubtypeId");
                if (string.IsNullOrEmpty(subtypeId)) continue;
                CharacterWaterRule rule;
                if (!Characters.TryGetValue(subtypeId, out rule))
                    rule = new CharacterWaterRule { MaximumPressure = 2940f, Breath = 15f, DrowningDamage = 10f, CanBreathUnderwater = false };
                float f;
                if (float.TryParse(ch.GetAttribute("MaximumPressure"), NumberStyles.Float, CultureInfo.InvariantCulture, out f))
                    rule.MaximumPressure = f < 0f ? float.PositiveInfinity : f;
                if (float.TryParse(ch.GetAttribute("Breath"), NumberStyles.Float, CultureInfo.InvariantCulture, out f))
                    rule.Breath = f;
                if (float.TryParse(ch.GetAttribute("DrowningDamage"), NumberStyles.Float, CultureInfo.InvariantCulture, out f))
                    rule.DrowningDamage = f;
                rule.CanBreathUnderwater = ReadBoolAttr(ch, "CanBreathUnderwater", rule.CanBreathUnderwater);
                Characters[subtypeId] = rule;
            }

            foreach (XmlElement mat in document.SelectNodes("/WaterConfig/MaterialConfigs/MaterialConfig"))
            {
                string subtypeId = mat.GetAttribute("SubtypeId");
                if (string.IsNullOrEmpty(subtypeId)) continue;
                MaterialWaterRule rule;
                if (!Materials.TryGetValue(subtypeId, out rule))
                    rule = new MaterialWaterRule { Density = 1024, CollectedItem = "Ice", CollectedAmount = 10f };
                double density;
                if (double.TryParse(mat.SelectSingleNode("Density")?.InnerText, NumberStyles.Float, CultureInfo.InvariantCulture, out density) && density > 0)
                    rule.Density = density;
                string item = mat.SelectSingleNode("CollectedItem")?.InnerText?.Trim();
                if (!string.IsNullOrEmpty(item)) rule.CollectedItem = item;
                float amount;
                if (float.TryParse(mat.SelectSingleNode("CollectedAmount")?.InnerText, NumberStyles.Float, CultureInfo.InvariantCulture, out amount))
                    rule.CollectedAmount = amount;
                Materials[subtypeId] = rule;
            }

            foreach (XmlElement pod in document.SelectNodes("/WaterConfig/RespawnPodConfigs/RespawnPodConfig"))
            {
                string subtypeId = pod.GetAttribute("SubtypeId");
                if (string.IsNullOrEmpty(subtypeId)) continue;
                RespawnPodWaterRule rule;
                if (!RespawnPods.TryGetValue(subtypeId, out rule))
                    rule = new RespawnPodWaterRule { SpawnAltitude = 0, SpawnOnWater = false, SpawnOnLand = false };
                double alt;
                if (double.TryParse(pod.SelectSingleNode("SpawnAltitude")?.InnerText, NumberStyles.Float, CultureInfo.InvariantCulture, out alt))
                    rule.SpawnAltitude = alt;
                rule.SpawnOnWater = ReadBoolNode(pod, "SpawnOnWater", rule.SpawnOnWater);
                rule.SpawnOnLand = ReadBoolNode(pod, "SpawnOnLand", rule.SpawnOnLand);
                RespawnPods[subtypeId] = rule;
            }
        }

        internal static int BlockDefCacheCount { get { return BlockDefCache.Count; } }

        internal static BlockWaterRule GetCubeBlockRuleCachedForTest(string subtype, bool isHeavyArmor)
        {
            var defId = new MyDefinitionId(typeof(MyObjectBuilder_CubeBlock), subtype);
            return GetBlockRuleCached(defId, false, isHeavyArmor, !isHeavyArmor, false);
        }

        internal static BlockWaterRule GetBlockRuleCached(MyDefinitionId defId, bool isWeaponBlock, bool isHeavyArmor, bool isLightArmor, bool isCockpitPressurized)
        {
            BlockWaterRule rule;
            if (BlockDefCache.TryGetValue(defId, out rule)) return rule;
            rule = GetBlockRule(defId.TypeId.ToString(), defId.SubtypeName, isWeaponBlock, isHeavyArmor, isLightArmor, isCockpitPressurized);
            BlockDefCache[defId] = rule;
            return rule;
        }

        internal static BlockWaterRule GetBlockRule(string typeId, string subtypeId, bool isWeaponBlock, bool isHeavyArmor, bool isLightArmor, bool isCockpitPressurized)
        {
            BlockWaterRule rule;
            string normType = NormalizeType(typeId);
            string sub = subtypeId ?? string.Empty;
            if (Blocks.TryGetValue(Key(normType, sub), out rule) ||
                Blocks.TryGetValue(Key(normType, string.Empty), out rule))
            {
                if (!rule.IsWeapon && isWeaponBlock) rule.IsWeapon = true;
                return rule;
            }
            rule = new BlockWaterRule
            {
                FunctionalUnderwater = true,
                FunctionalAboveWater = true,
                MaxFunctionalPressure = float.PositiveInfinity,
                MaximumPressure = 2500f,
                PlayDamageEffect = false,
                IsPressurized = false,
                IsWeapon = isWeaponBlock
            };
            if (isWeaponBlock)
            {
                rule.FunctionalUnderwater = false;
                rule.IsWeapon = true;
            }
            if (isCockpitPressurized)
            {
                rule.IsPressurized = true;
                rule.MaximumPressure = 4014.08f;
            }
            else if (isHeavyArmor)
                rule.MaximumPressure = 6021.12f;
            else if (isLightArmor)
                rule.MaximumPressure = 4014.08f;
            return rule;
        }

        internal static CharacterWaterRule GetCharacterRule(string subtypeId)
        {
            CharacterWaterRule rule;
            if (!string.IsNullOrEmpty(subtypeId) && Characters.TryGetValue(subtypeId, out rule)) return rule;
            return new CharacterWaterRule { MaximumPressure = 2940f, Breath = 15f, DrowningDamage = 10f, CanBreathUnderwater = false };
        }

        internal static MaterialWaterRule GetMaterialRule(string materialId)
        {
            MaterialWaterRule rule;
            if (!string.IsNullOrEmpty(materialId) && Materials.TryGetValue(materialId, out rule)) return rule;
            return new MaterialWaterRule { Density = 1024, CollectedItem = "Ice", CollectedAmount = 10f };
        }

        internal static RespawnPodWaterRule GetRespawnPodRule(string prefabName)
        {
            RespawnPodWaterRule rule;
            if (!string.IsNullOrEmpty(prefabName) && RespawnPods.TryGetValue(prefabName, out rule)) return rule;
            return new RespawnPodWaterRule { SpawnAltitude = 0, SpawnOnWater = false, SpawnOnLand = false };
        }

        static string Key(string typeId, string subtypeId) { return NormalizeType(typeId) + "/" + (subtypeId ?? string.Empty); }

        static string NormalizeType(string typeId)
        {
            if (string.IsNullOrEmpty(typeId)) return string.Empty;
            const string prefix = "MyObjectBuilder_";
            return typeId.StartsWith(prefix, StringComparison.Ordinal) ? typeId.Substring(prefix.Length) : typeId;
        }

        static bool ReadBoolAttr(XmlElement el, string name, bool fallback)
        {
            string v = el.GetAttribute(name);
            return v.Length == 0 ? fallback : v != "0" && !string.Equals(v, "false", StringComparison.OrdinalIgnoreCase);
        }

        static bool ReadBoolNode(XmlElement parent, string name, bool fallback)
        {
            var node = parent.SelectSingleNode(name);
            if (node == null) return fallback;
            string v = node.InnerText?.Trim();
            return string.IsNullOrEmpty(v) ? fallback : v != "0" && !string.Equals(v, "false", StringComparison.OrdinalIgnoreCase);
        }

        static bool LooksLikeWeaponType(string normType)
        {
            return normType.IndexOf("Turret", StringComparison.OrdinalIgnoreCase) >= 0
                || normType.IndexOf("MissileLauncher", StringComparison.OrdinalIgnoreCase) >= 0
                || normType.IndexOf("GatlingGun", StringComparison.OrdinalIgnoreCase) >= 0
                || normType.IndexOf("Railgun", StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}