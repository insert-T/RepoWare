using Insightware.Styles;
using Photon.Pun;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace RepoInsighware
{
    // ================================================================
    // CONFIGS
    //
    // A config is a text file in <game folder>/Configs with every setting of the menu.
    //   * RegisterConfigSettings() is the full list. A new setting needs one line there.
    //   * default.cfg is the state the menu starts with. It is rebuilt from memory, so
    //     editing or deleting the file changes nothing.
    //   * The config chosen for the start is applied once, after the license check:
    //     until then Update() switches every function off each frame.
    // The page itself is in ConfigsPage.cs.
    // ================================================================
    public partial class MainController
    {
        private const string ConfigFolderName = "Configs";
        private const string ConfigExtension = ".cfg";
        private const string ConfigDefaultName = "default";
        private const string ConfigStartPrefKey = "Insightware.Config.Startup";
        private const int ConfigNameMaxLength = 28;
        private const float ConfigTickInterval = 0.5f;

        private delegate ref T ConfigField<T>();

        private sealed class ConfigSetting
        {
            public string Section;
            public string Key;
            public Func<string> Get;
            public Func<string, bool> Set;      // false = the text is not a valid value
            public string Default;
            public bool Interface;              // remembered between sessions by the menu itself

            public string Id { get { return Section + "." + Key; } }
        }

        private sealed class ConfigFile
        {
            public string Name;
            public string Info;
            public bool IsDefault;
        }

        private readonly List<ConfigSetting> configSettings = new List<ConfigSetting>(160);
        private readonly List<ConfigFile> configFiles = new List<ConfigFile>();
        private bool configInterfaceSection;

        private bool configsReady;
        private float configTickAt;
        private string configLoaded = "";
        private string configStart = ConfigDefaultName;
        private string configFolderError = "";
        private string configDefaultText = "";
        private string[] configBaseline;        // values right after the last load or save
        private bool configChanged;             // something differs from configBaseline

        // Settings that only work inside a level wait here until there is one.
        private bool configWaitNoclip;
        private bool configWaitFreeCamera;
        private bool configWaitPrices;
        private bool configWaitName;            // read by NameSpoofTick
        private string[] configWaitBannedMaps;

        // ============================================================
        // SETTINGS
        // ============================================================

        // Called from Awake, before the saved theme and UI settings are read, so the
        // current values are the defaults.
        private void RegisterConfigSettings()
        {
            if (configSettings.Count > 0)
                return;

            const string self = "Self";
            ConfigBool(self, "Immortality", () => ref invincible);
            ConfigBool(self, "InfiniteStamina", () => ref infiniteStamina);
            ConfigBool(self, "InfiniteJumps", () => ref infiniteJumps);
            ConfigBool(self, "NoTumble", () => ref noTumble);
            ConfigBool(self, "NoFallDamage", () => ref noFallDamage);
            ConfigBool(self, "AntiKnockback", () => ref antiKnockback);
            ConfigBool(self, "HighStrength", () => ref highStrength);
            ConfigBool(self, "UnlimitedRange", () => ref unlimitedGrabDistance);
            ConfigBool(self, "NoOverload", () => ref noOverload);
            ConfigBool(self, "AutoReviveTeam", () => ref autoReviveTeam);

            const string movement = "Movement";
            ConfigFloat(movement, "WalkSpeed", () => ref walkSpeedMultiplier, 0.5f, 3f);
            ConfigFloat(movement, "CrawlSpeed", () => ref crouchSpeedMultiplier, 0.5f, 3f);
            ConfigFloat(movement, "SprintSpeed", () => ref sprintSpeedMultiplier, 0.5f, 3f);
            ConfigFloat(movement, "JumpForce", () => ref jumpForceMultiplier, 0.5f, 3f);
            ConfigFloat(movement, "Gravity", () => ref gravityMultiplier, 0.1f, 3f);
            ConfigFlag(movement, "Noclip", () => noclipEnabled || configWaitNoclip, v =>
            {
                configWaitNoclip = v;
                if (!v)
                    SetNoclipEnabled(false);
            });
            ConfigFloat(movement, "NoclipSpeed", () => ref noclipSpeed, 2f, 35f);

            const string weapons = "Weapons";
            ConfigBool(weapons, "MaxBattery", () => ref maxWeaponBattery);
            ConfigBool(weapons, "LaserSight", () => ref weaponLaser);
            ConfigBool(weapons, "RapidFire", () => ref gunRapidFire);
            ConfigBool(weapons, "HoldToFire", () => ref gunHoldFire);
            ConfigFloat(weapons, "RapidFireCooldown", () => ref gunRapidFireCooldown, 0.001f, 0.1f);
            ConfigBool(weapons, "ExtraBullets", () => ref gunExtraBullets);
            ConfigInt(weapons, "BulletCount", () => ref gunBulletCount, 1, 10);
            ConfigBool(weapons, "SilentShots", () => ref gunSilentShots);
            ConfigBool(weapons, "NoMisfire", () => ref gunNoMisfire);
            ConfigBool(weapons, "NoRecoil", () => ref gunNoRecoil);
            ConfigBool(weapons, "NoGunEffects", () => ref gunNoEffects);
            ConfigBool(weapons, "DamageMultiplier", () => ref damageMultiplierEnabled);
            ConfigFloat(weapons, "DamageMultiplierValue", () => ref damageMultiplierValue, 0.5f, 10f);

            const string esp = "ESP";
            ConfigBool(esp, "Monsters", () => ref espMonsters);
            ConfigBool(esp, "MonsterName", () => ref espShowName);
            ConfigBool(esp, "MonsterDistance", () => ref espShowDistance);
            ConfigFloat(esp, "MonsterRange", () => ref espMaxDistance, 25f, 300f);
            ConfigBool(esp, "Players", () => ref espPlayers);
            ConfigBool(esp, "PlayerName", () => ref espPlayerShowName);
            ConfigBool(esp, "PlayerDistance", () => ref espPlayerShowDistance);
            ConfigBool(esp, "PlayerBox", () => ref espPlayerShowBox);
            ConfigBool(esp, "Items", () => ref espItems);
            ConfigBool(esp, "ItemName", () => ref espItemShowName);
            ConfigBool(esp, "ItemValue", () => ref espItemShowValue);
            ConfigBool(esp, "ItemDistance", () => ref espItemShowDistance);
            ConfigBool(esp, "ItemRegular", () => ref espItemShowRegular);
            ConfigBool(esp, "ItemValuables", () => ref espItemShowValuables);
            ConfigFloat(esp, "ItemRange", () => ref espItemMaxDistance, 10f, 60f);
            ConfigInt(esp, "ItemMaxLabels", () => ref espItemMaxLabels, 10, 80);
            ConfigBool(esp, "ExtractionPoints", () => ref espExtractionPoints);
            ConfigBool(esp, "Truck", () => ref espTruck);
            ConfigBool(esp, "CosmeticBoxes", () => ref espCosmeticBoxes);
            ConfigBool(esp, "DeadHeads", () => ref espDeadHeads);
            ConfigBool(esp, "PlayerSnaplines", () => ref espPlayerSnaplines);
            ConfigBool(esp, "MonsterSnaplines", () => ref espMonsterSnaplines);
            ConfigBool(esp, "MonsterBox", () => ref espMonsterBox);
            ConfigBool(esp, "MonsterRing", () => ref espMonsterRing);
            ConfigBool(esp, "MonsterHealth", () => ref espMonsterHealth);
            ConfigBool(esp, "PlayerHealth", () => ref espPlayerHealth);
            ConfigBool(esp, "ItemRings", () => ref espItemRing);
            ConfigBool(esp, "ItemSnaplines", () => ref espItemSnaplines);
            ConfigBool(esp, "PlayerRing", () => ref espPlayerRing);
            ConfigBool(esp, "DistanceFade", () => ref espDistanceFadeEnabled);

            // Independent monster/player/item label design. World labels
            // deliberately have no design settings in this section.
            ConfigInt(esp, "MonsterDesignColor", () => ref espMonsterDesign.ColorIndex, 0, 7);
            ConfigInt(esp, "MonsterDesignNamePoint", () => ref espMonsterDesign.NamePoint, 0, 7);
            ConfigInt(esp, "MonsterDesignDistancePoint", () => ref espMonsterDesign.DistancePoint, 0, 7);
            ConfigBool(esp, "MonsterDesignDrag", () => ref espMonsterDesign.DragInPreview);
            ConfigFloat(esp, "MonsterDesignOffset", () => ref espMonsterDesign.Offset, 0f, 24f);
            ConfigFloat(esp, "MonsterDesignOpacity", () => ref espMonsterDesign.Opacity, 0.30f, 1f);
            ConfigBool(esp, "MonsterDesignShadow", () => ref espMonsterDesign.Shadow);
            ConfigBool(esp, "MonsterDesignOutline", () => ref espMonsterDesign.Outline);
            ConfigBool(esp, "MonsterDesignDot", () => ref espMonsterDesign.DotMarker);

            ConfigInt(esp, "PlayerDesignColor", () => ref espPlayerDesign.ColorIndex, 0, 7);
            ConfigInt(esp, "PlayerDesignNamePoint", () => ref espPlayerDesign.NamePoint, 0, 7);
            ConfigInt(esp, "PlayerDesignDistancePoint", () => ref espPlayerDesign.DistancePoint, 0, 7);
            ConfigBool(esp, "PlayerDesignDrag", () => ref espPlayerDesign.DragInPreview);
            ConfigFloat(esp, "PlayerDesignOffset", () => ref espPlayerDesign.Offset, 0f, 24f);
            ConfigFloat(esp, "PlayerDesignOpacity", () => ref espPlayerDesign.Opacity, 0.30f, 1f);
            ConfigBool(esp, "PlayerDesignShadow", () => ref espPlayerDesign.Shadow);
            ConfigBool(esp, "PlayerDesignOutline", () => ref espPlayerDesign.Outline);
            ConfigBool(esp, "PlayerDesignDot", () => ref espPlayerDesign.DotMarker);

            ConfigInt(esp, "ItemDesignColor", () => ref espItemDesign.ColorIndex, 0, 7);
            ConfigInt(esp, "ItemDesignNamePoint", () => ref espItemDesign.NamePoint, 0, 7);
            ConfigInt(esp, "ItemDesignDistancePoint", () => ref espItemDesign.DistancePoint, 0, 7);
            ConfigBool(esp, "ItemDesignDrag", () => ref espItemDesign.DragInPreview);
            ConfigFloat(esp, "ItemDesignOffset", () => ref espItemDesign.Offset, 0f, 24f);
            ConfigFloat(esp, "ItemDesignOpacity", () => ref espItemDesign.Opacity, 0.30f, 1f);
            ConfigBool(esp, "ItemDesignShadow", () => ref espItemDesign.Shadow);
            ConfigBool(esp, "ItemDesignOutline", () => ref espItemDesign.Outline);
            ConfigBool(esp, "ItemDesignDot", () => ref espItemDesign.DotMarker);

            // Shop keycard (ESP row never persisted before this line).
            ConfigBool(esp, "ShopKeycard", () => ref espShopKeycard);

            const string chams = "Chams";
            ConfigBool(chams, "Monsters", () => ref monsterChams);
            ConfigBool(chams, "MonsterShowVisible", () => ref monsterChamsShowVisible);
            ConfigFloat(chams, "MonsterOpacity", () => ref monsterChamsOpacity, 0.1f, 1f);
            ConfigFloat(chams, "MonsterRange", () => ref monsterChamsMaxDistance, 100f, 3000f);
            ConfigBool(chams, "Players", () => ref playerChams);
            ConfigBool(chams, "PlayerShowVisible", () => ref playerChamsShowVisible);
            ConfigFloat(chams, "PlayerOpacity", () => ref playerChamsOpacity, 0.1f, 1f);
            ConfigFloat(chams, "PlayerRange", () => ref playerChamsMaxDistance, 100f, 3000f);
            ConfigBool(chams, "Items", () => ref itemChams);
            ConfigBool(chams, "ItemShowVisible", () => ref itemChamsShowVisible);
            ConfigFloat(chams, "ItemOpacity", () => ref itemChamsOpacity, 0.1f, 1f);
            ConfigFloat(chams, "ItemRange", () => ref itemChamsMaxDistance, 100f, 3000f);

            const string vision = "Vision";
            ConfigBool(vision, "EnhancedVision", () => ref betterVision);
            ConfigBool(vision, "Fullbright", () => ref fullbright);
            ConfigBool(vision, "CustomFov", () => ref customFov);
            ConfigFloat(vision, "Fov", () => ref customFovValue, 50f, 120f);
            ConfigBool(vision, "InfiniteDeadHead", () => ref infiniteDeadHeadBattery);
            ConfigBool(vision, "FlashlightIntensity", () => ref flashlightIntensityEnabled);
            ConfigFloat(vision, "FlashlightIntensityValue", () => ref flashlightIntensityMultiplier, 0.5f, 10f);
            ConfigBool(vision, "FlashlightAngle", () => ref flashlightAngleEnabled);
            ConfigFloat(vision, "FlashlightAngleValue", () => ref flashlightAngle, 1f, 180f);
            ConfigBool(vision, "FlashlightCrawl", () => ref flashlightCrawl);
            ConfigFloat(vision, "VisionContrast", () => ref visionContrast, 0f, 50f);
            ConfigFloat(vision, "VisionSaturation", () => ref visionSaturation, 0f, 50f);
            ConfigBool(vision, "VisionRemoveDarkness", () => ref visionRemoveDarkness);
            ConfigBool(vision, "VisionNoBlindBright", () => ref visionNoBlindBright);
            ConfigFloat(vision, "FullbrightBrightness", () => ref fullbrightBrightness, 0.3f, 1.5f);
            ConfigBool(vision, "FullbrightOnlyDark", () => ref fullbrightOnlyDark);
            ConfigBool(vision, "FlashlightKeepCrouch", () => ref flashlightKeepCrouch);
            ConfigBool(vision, "FlashlightKeepCrawl", () => ref flashlightKeepCrawl);
            ConfigBool(vision, "FlashlightKeepFall", () => ref flashlightKeepFall);
            ConfigBool(vision, "FlashlightKeepSlide", () => ref flashlightKeepSlide);
            ConfigBool(vision, "ThirdPerson", () => ref thirdPersonEnabled);
            ConfigFloat(vision, "ThirdPersonDistance", () => ref thirdPersonDistance, 1f, 6f);
            ConfigFlag(vision, "FreeCamera", () => freeCameraEnabled || configWaitFreeCamera, v =>
            {
                configWaitFreeCamera = v;
                if (!v)
                    freeCameraEnabled = false;
            });
            ConfigFloat(vision, "FreeCameraSpeed", () => ref freeCameraSpeed, 2f, 25f);

            const string visualizer = "Visualizer";
            ConfigBool(visualizer, "CartValue", () => ref visualizerCartHud);
            ConfigBool(visualizer, "CartDangerBar", () => ref cartHudDangerBar);
            ConfigFloat(visualizer, "CartRange", () => ref cartHudMaxDistance, 8f, 60f);
            ConfigBool(visualizer, "SessionStats", () => ref sessionStatsEnabled);
            ConfigBool(visualizer, "PlaqueTime", () => ref plaqueShowTime);
            ConfigBool(visualizer, "PlaqueFps", () => ref plaqueShowFps);
            ConfigBool(visualizer, "PlaquePing", () => ref plaqueShowPing);
            ConfigBool(visualizer, "PlaqueCart", () => ref plaqueShowCart);
            ConfigBool(visualizer, "PlaqueKills", () => ref plaqueShowKills);
            ConfigBool(visualizer, "PlaqueDeaths", () => ref plaqueShowDeaths);
            ConfigBool(visualizer, "PlaqueCompact", () => ref plaqueCompact);
            ConfigFloat(visualizer, "PlaqueOpacity", () => ref plaqueOpacity, 0.2f, 1f);
            ConfigBool(visualizer, "NoiseIndicator", () => ref visualNoiseIndicator);
            ConfigBool(visualizer, "EnemyTrajectory", () => ref visualEnemyTrajectory);
            ConfigFloat(visualizer, "EnemyTrajectoryRange", () => ref visualTrajectoryRange, 20f, 200f);
            ConfigBool(visualizer, "EnemyEta", () => ref visualShowEta);
            ConfigBool(visualizer, "AttentionCones", () => ref visualAttentionCones);
            ConfigBool(visualizer, "AttackFields", () => ref visualAttackFields);
            ConfigFloat(visualizer, "AttackFieldRadius", () => ref visualAttackFieldRadius, 1.5f, 6f);

            const string enemies = "Enemies";
            ConfigBool(enemies, "UnlimitedHoldDuration", () => ref enemyNoHoldTime);
            ConfigBool(enemies, "NoAggro", () => ref enemyNoAggro);
            ConfigBool(enemies, "FreezeAll", () => ref enemyFreezeAll);
            ConfigBool(enemies, "StunAll", () => ref enemyStunAll);
            ConfigBool(enemies, "DisableRespawn", () => ref enemyNoRespawn);
            ConfigInt(enemies, "SpawnPlace", () => ref enemySpawnPlace, 0, EnemySpawnPlaces.Length - 1);
            ConfigInt(enemies, "SpawnCount", () => ref enemySpawnCountIndex, 0, EnemySpawnCounts.Length - 1);
            ConfigFlag(enemies, "MapPlanView", () => enemyMapPlanMode, v =>
            {
                enemyMapPlanMode = v;
                enemyMapPlanDirty = true;
            });

            const string economy = "Economy";
            ConfigBool(economy, "InvulnerableValuables", () => ref valuableNoDamage);
            ConfigFloat(economy, "PriceMultiplier", () => ref valuablePriceMultiplier, 0.1f, 10f);
            ConfigBool(economy, "AutoDiscoverExtraction", () => ref autoDiscoverExtractionPoints);
            ConfigBool(economy, "AutoCompleteExtraction", () => ref autoCompleteExtractionPoints);
            ConfigBool(economy, "FreeShop", () => ref freeShop);
            ConfigBool(economy, "BuyWithoutFunds", () => ref shopBuyWithoutFunds);
            ConfigBool(economy, "FastTokenSpend", () => ref fastTokenSpend);
            ConfigBool(economy, "PriceOnlyCart", () => ref priceOnlyCart);
            ConfigFloat(economy, "PriceSkipBelow", () => ref priceMinValue, 0f, 500f);
            ConfigBool(economy, "UnlimitedCosmeticBoxes", () => ref unlimitedCosmeticBoxes);

            const string level = "Level";
            ConfigBool(level, "OverrideSize", () => ref levelGenSizeEnabled);
            ConfigFloat(level, "Size", () => ref levelGenSize, 0.5f, 3f);
            ConfigInt(level, "Valuables", () => ref levelGenValuableMode, 0, LevelGenValuableLabels.Length - 1);
            ConfigBool(level, "NoGameOver", () => ref levelRunNoGameOver);
            ConfigBool(level, "SkipShop", () => ref levelRunSkipShop);
            ConfigBool(level, "SkipLobby", () => ref levelRunSkipLobby);
            ConfigBool(level, "MapFilter", () => ref mapFilterEnabled);
            AddConfigSetting(level, "RemovedMaps", GetConfigBannedMaps, v =>
            {
                configWaitBannedMaps = v.Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries);
                return true;
            });

            const string spoofing = "Spoofing";
            AddConfigSetting(spoofing, "Name", GetConfigName, v =>
            {
                nameSpoofInput = v.Length > 24 ? v.Substring(0, 24) : v;
                nameSpoofInputInitialized = v.Length > 0;     // empty: the page fills in the real name
                return true;
            });
            ConfigFlag(spoofing, "KeepName", () => nameSpoofKeep, SetConfigNameKeep);
            ConfigBool(spoofing, "UnlimitedName", () => ref nameUnlimited);
            ConfigBool(spoofing, "NameBold", () => ref nameBold);
            ConfigInt(spoofing, "NameColorMode", () => ref nameColorMode, 0, NameColorModeLabels.Length - 1);
            ConfigColor(spoofing, "NameColorA", () => ref nameColorA);
            ConfigColor(spoofing, "NameColorB", () => ref nameColorB);
            ConfigBool(spoofing, "FakePing", () => ref fakePingEnabled);
            ConfigNumber(spoofing, "FakePingValue", () => fakePingCommitted, v =>
            {
                fakePingCommitted = v;
                fakePingInput = v.ToString(CultureInfo.InvariantCulture);
            }, 0, ushort.MaxValue);
            ConfigBool(spoofing, "FakePingJitter", () => ref fakePingJitter);
            ConfigInt(spoofing, "FakePingJitterMin", () => ref fakePingJitterMin, 0, ushort.MaxValue);
            ConfigInt(spoofing, "FakePingJitterMax", () => ref fakePingJitterMax, 0, ushort.MaxValue);

            configInterfaceSection = true;

            const string ui = "Interface";
            ConfigBool(ui, "Watermark", () => ref showWatermark);
            ConfigFloat(ui, "WatermarkOpacity", () => ref watermarkOpacity, 0f, 1f);
            ConfigFloat(ui, "MenuOpacity", () => ref menuOpacity, 0.55f, 1f);
            AddConfigSetting(ui, "ColorScheme", GetConfigScheme, SetConfigScheme);
            ConfigFlag(ui, "CompactSidebar", () => railCollapsed, SetRailCollapsed);
            AddConfigSetting(ui, "PinnedFunctions", () => string.Join(",", favOrder.ToArray()), v =>
            {
                LoadFavorites(v);
                return true;
            });

            const string keys = "Keybinds";
            ConfigKey(keys, "Menu", () => ref bindMenuKey);
            ConfigKey(keys, "Noclip", () => ref bindNoclipKey);
            ConfigKey(keys, "ManualTumble", () => ref bindTumbleKey);
            ConfigKey(keys, "ThirdPerson", () => ref bindThirdPersonKey);
            ConfigKey(keys, "FreeCamera", () => ref bindFreeCameraKey);

            const string notifications = "Notifications";
            ConfigBool(notifications, "Enabled", () => ref toastsEnabled);
            ConfigFloat(notifications, "Duration", () => ref toastDuration, 1f, 8f);
            ConfigInt(notifications, "MaxVisible", () => ref toastMax, 1, 8);
            ConfigInt(notifications, "Corner", () => ref toastCorner, 0, 3);

            const string island = "Island";
            ConfigBool(island, "Enabled", () => ref islandEnabled);
            ConfigInt(island, "Blocks", () => ref islandBlockMask, 0, int.MaxValue);
            ConfigInt(island, "Events", () => ref islandEventMask, 0, int.MaxValue);
            ConfigPlace(island, "Position", islandPlace);
            ConfigPlace(island, "StatsPosition", plaquePlace);

            configInterfaceSection = false;

            for (int i = 0; i < configSettings.Count; i++)
                configSettings[i].Default = configSettings[i].Get();
        }

        private void AddConfigSetting(string section, string key, Func<string> get, Func<string, bool> set)
        {
            configSettings.Add(new ConfigSetting
            {
                Section = section,
                Key = key,
                Get = get,
                Set = set,
                Interface = configInterfaceSection
            });
        }

        private void ConfigFlag(string section, string key, Func<bool> get, Action<bool> set)
        {
            AddConfigSetting(section, key, () => get() ? "true" : "false", text =>
            {
                bool value;
                if (!bool.TryParse(text, out value))
                    return false;
                set(value);
                return true;
            });
        }

        private void ConfigBool(string section, string key, ConfigField<bool> field)
        {
            ConfigFlag(section, key, () => field(), v => field() = v);
        }

        private void ConfigNumber(string section, string key, Func<int> get, Action<int> set, int min, int max)
        {
            AddConfigSetting(section, key, () => get().ToString(CultureInfo.InvariantCulture), text =>
            {
                int value;
                if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
                    return false;
                set(Mathf.Clamp(value, min, max));
                return true;
            });
        }

        private void ConfigInt(string section, string key, ConfigField<int> field, int min, int max)
        {
            ConfigNumber(section, key, () => field(), v => field() = v, min, max);
        }

        private void ConfigFloat(string section, string key, ConfigField<float> field, float min, float max)
        {
            AddConfigSetting(section, key, () => field().ToString("0.####", CultureInfo.InvariantCulture), text =>
            {
                float value;
                if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) ||
                    float.IsNaN(value))
                    return false;
                field() = Mathf.Clamp(value, min, max);
                return true;
            });
        }

        private void ConfigColor(string section, string key, ConfigField<Color> field)
        {
            AddConfigSetting(section, key, () => "#" + ColorUtility.ToHtmlStringRGB(field()), text =>
            {
                Color value;
                if (!ColorUtility.TryParseHtmlString(text, out value))
                    return false;
                field() = value;
                return true;
            });
        }

        private void ConfigKey(string section, string key, ConfigField<KeyCode> field)
        {
            AddConfigSetting(section, key, () => field().ToString(), text =>
            {
                KeyCode value;
                if (!Enum.TryParse(text, true, out value) || !Enum.IsDefined(typeof(KeyCode), value))
                    return false;
                field() = value;
                return true;
            });
        }

        private void ConfigPlace(string section, string key, OverlayPlacement place)
        {
            AddConfigSetting(section, key, place.Save, text =>
            {
                place.Load(text);
                return true;
            });
        }

        // ------------------------------------------------------------
        // Settings that are more than one field
        // ------------------------------------------------------------

        private string GetConfigScheme()
        {
            return UIThemeStyleRender.SchemeName(
                pendingScheme >= 0 ? pendingScheme : UIThemeStyleRender.SchemeIndex);
        }

        private bool SetConfigScheme(string text)
        {
            for (int i = 0; i < UIThemeStyleRender.SchemeCount; i++)
            {
                if (!SameConfigName(UIThemeStyleRender.SchemeName(i), text))
                    continue;

                RequestScheme(i);
                return true;
            }

            return false;
        }

        // The Name field shows the real name until the user types another one. The real
        // name is not a setting, so it is not written to the file.
        private string GetConfigName()
        {
            string name = (nameSpoofInput ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
            if (nameSpoofKeep || name.Length == 0)
                return name;

            string own = nameSpoofOriginal;
            if (string.IsNullOrEmpty(own))
            {
                try
                {
                    own = NormalizeNetworkNickname(PhotonNetwork.NickName);
                    if (own.Length == 0 && localPlayer != null)
                        own = NormalizeNetworkNickname(GetPlayerDisplayName(localPlayer));
                }
                catch (Exception)
                {
                    own = "";
                }
            }

            return name == own ? "" : name;
        }

        private void SetConfigNameKeep(bool keep)
        {
            if (!keep && nameSpoofKeep)
            {
                // Puts the real name back; the text just loaded stays in the field.
                string typed = nameSpoofInput;
                ResetNameSpoof();
                nameSpoofInput = typed;
                nameSpoofKeepPrev = false;
            }

            nameSpoofKeep = keep;
            configWaitName = keep;
        }

        // Maps are saved by name: their order can change with a game update.
        private static void GetConfigMapNames(List<string> names)
        {
            names.Clear();
            RunManager run = RunManager.instance;
            if (run == null || run.levels == null)
                return;

            // Same order and same skipped entries as RefreshLevelCatalog().
            for (int i = 0; i < run.levels.Count; i++)
            {
                if (run.levels[i] != null)
                    names.Add(run.levels[i].name);
            }
        }

        private string GetConfigBannedMaps()
        {
            if (configWaitBannedMaps != null)
                return string.Join("|", configWaitBannedMaps);
            if (bannedMapIndexes.Count == 0)
                return "";

            List<string> names = new List<string>();
            GetConfigMapNames(names);

            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < names.Count; i++)
            {
                if (!bannedMapIndexes.Contains(i))
                    continue;
                if (sb.Length > 0)
                    sb.Append('|');
                sb.Append(names[i]);
            }
            return sb.ToString();
        }

        private void ApplyConfigBannedMaps()
        {
            List<string> names = new List<string>();
            if (configWaitBannedMaps.Length > 0)
            {
                GetConfigMapNames(names);
                if (names.Count == 0)
                    return;     // not loaded yet, try again on the next tick
            }

            bannedMapIndexes.Clear();
            for (int i = 0; i < names.Count; i++)
            {
                if (Array.IndexOf(configWaitBannedMaps, names[i]) >= 0)
                    bannedMapIndexes.Add(i);
            }
            configWaitBannedMaps = null;
        }

        // ============================================================
        // START AND TICK
        // ============================================================

        // Called every frame from Update(), only while the license is active.
        private void ConfigsTick()
        {
            if (!configsReady)
            {
                configsReady = true;
                StartConfigs();
            }

            if (Time.unscaledTime < configTickAt)
                return;
            configTickAt = Time.unscaledTime + ConfigTickInterval;

            ApplyWaitingConfigSettings();

            if (showMenu && activeTab == TAB_SETTINGS && settingsSubTab == SettingsSubTabConfigs)
            {
                RefreshConfigFiles();
                configChanged = !ConfigMatchesBaseline();
            }
        }

        private void StartConfigs()
        {
            // The functions are now in the state the menu starts with: that is default.cfg.
            // Interface settings keep the values from Awake, the saved ones are read by now.
            for (int i = 0; i < configSettings.Count; i++)
            {
                if (!configSettings[i].Interface)
                    configSettings[i].Default = configSettings[i].Get();
            }

            string[] defaults = new string[configSettings.Count];
            for (int i = 0; i < defaults.Length; i++)
                defaults[i] = configSettings[i].Default;
            configDefaultText = BuildConfigText(
                "# Insightware config: default\r\n" +
                "# The state the menu starts with. Changes in this file have no effect,\r\n" +
                "# the menu puts it back. Save your own config instead.", defaults);

            RefreshConfigFiles();

            // With default.cfg there is nothing to apply. Theme, keys and positions stay
            // as the user left them, as before.
            configLoaded = ConfigDefaultName;
            configBaseline = TakeConfigValues();
            configStart = PlayerPrefs.GetString(ConfigStartPrefKey, ConfigDefaultName);
            if (IsDefaultConfig(configStart))
                return;

            if (FindConfigFile(configStart) == null)
            {
                string missing = configStart;
                SetStartConfig(ConfigDefaultName);
                featureStatus = "Startup config \"" + missing + "\" was not found. default is used.";
                return;
            }

            LoadConfig(configStart);
        }

        private void ApplyWaitingConfigSettings()
        {
            if (configWaitBannedMaps != null)
                ApplyConfigBannedMaps();

            if (!configWaitNoclip && !configWaitFreeCamera && !configWaitPrices)
                return;
            if (!CanRunNoclip(PlayerController.instance))
                return;

            if (configWaitNoclip)
            {
                configWaitNoclip = false;
                SetNoclipEnabled(true);
            }

            if (configWaitFreeCamera)
            {
                configWaitFreeCamera = false;
                freeCameraEnabled = true;
            }

            ValuableDirector director = ValuableDirector.instance;
            if (configWaitPrices && cachedHostOrSolo &&
                director != null && director.valuableList != null && director.valuableList.Count > 0)
            {
                configWaitPrices = false;
                ApplyValuablePriceMultiplier();
            }
        }

        // ============================================================
        // LOAD / SAVE
        // ============================================================

        private void LoadConfig(string name)
        {
            Dictionary<string, string> values = null;
            if (!IsDefaultConfig(name))
            {
                try
                {
                    values = ReadConfigFile(GetConfigPath(name));
                }
                catch (Exception ex)
                {
                    Debug.LogWarning("[Configs] Load \"" + name + "\" failed: " + ex);
                    featureStatus = "Loading config \"" + name + "\" failed: " + ex.Message;
                    return;
                }

                if (values.Count == 0)
                {
                    featureStatus = "Config \"" + name + "\" is invalid: no settings in the file.";
                    return;
                }
            }

            ApplyConfigValues(values);

            configLoaded = name;
            configBaseline = TakeConfigValues();
            configChanged = false;
            featureStatus = "Config \"" + name + "\" loaded.";
        }

        // Settings the file does not have get their default, so the result never depends
        // on what was on before. null = all defaults.
        private void ApplyConfigValues(Dictionary<string, string> values)
        {
            float priceBefore = valuablePriceMultiplier;

            for (int i = 0; i < configSettings.Count; i++)
            {
                ConfigSetting setting = configSettings[i];
                string text;
                if (values != null && values.TryGetValue(setting.Id, out text) && setting.Set(text))
                    continue;
                setting.Set(setting.Default);
            }

            NormalizeBinds();
            MarkUiCfgDirty();

            // These hooks are otherwise installed when their cards are first drawn.
            if (levelGenSizeEnabled || levelGenValuableMode != 0 ||
                levelRunNoGameOver || levelRunSkipShop || levelRunSkipLobby)
                LevelGenEnsureHooks();

            configWaitPrices = !Mathf.Approximately(priceBefore, 1f) ||
                               !Mathf.Approximately(valuablePriceMultiplier, 1f);
            ApplyWaitingConfigSettings();
        }

        // Writes the current settings. Returns false when the file could not be written.
        private bool SaveConfig(string name)
        {
            if (IsDefaultConfig(name))
                return false;

            string[] values = TakeConfigValues();
            try
            {
                WriteConfigFile(GetConfigPath(name), BuildConfigText(
                    "# Insightware config: " + name + "\r\n# Saved: " +
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), values));
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[Configs] Save \"" + name + "\" failed: " + ex);
                featureStatus = "Saving config \"" + name + "\" failed: " + ex.Message;
                return false;
            }

            configLoaded = name;
            configBaseline = values;
            configChanged = false;
            RefreshConfigFiles();
            featureStatus = "Config \"" + name + "\" saved.";
            return true;
        }

        private void DeleteConfig(string name)
        {
            if (IsDefaultConfig(name))
                return;

            try
            {
                File.Delete(GetConfigPath(name));
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[Configs] Delete \"" + name + "\" failed: " + ex);
                featureStatus = "Deleting config \"" + name + "\" failed: " + ex.Message;
                return;
            }

            if (SameConfigName(configLoaded, name))
                configLoaded = "";

            bool wasStart = SameConfigName(configStart, name);
            if (wasStart)
                SetStartConfig(ConfigDefaultName);

            RefreshConfigFiles();
            featureStatus = "Config \"" + name + "\" deleted." +
                            (wasStart ? " The game now starts with default." : "");
        }

        private void SetStartConfig(string name)
        {
            configStart = name;
            PlayerPrefs.SetString(ConfigStartPrefKey, name);
            PlayerPrefs.Save();
        }

        private string[] TakeConfigValues()
        {
            string[] values = new string[configSettings.Count];
            for (int i = 0; i < values.Length; i++)
                values[i] = configSettings[i].Get();
            return values;
        }

        private bool ConfigMatchesBaseline()
        {
            for (int i = 0; i < configSettings.Count; i++)
            {
                if (configSettings[i].Get() != configBaseline[i])
                    return false;
            }
            return true;
        }

        // ============================================================
        // FILES
        // ============================================================

        // <game folder>/Configs, next to the game's exe.
        private static string GetConfigFolder()
        {
            return Path.Combine(Path.GetDirectoryName(Path.GetFullPath(Application.dataPath)), ConfigFolderName);
        }

        private static string GetConfigPath(string name)
        {
            return Path.Combine(GetConfigFolder(), name + ConfigExtension);
        }

        private static bool SameConfigName(string a, string b)
        {
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsDefaultConfig(string name)
        {
            return SameConfigName(name, ConfigDefaultName);
        }

        private ConfigFile FindConfigFile(string name)
        {
            for (int i = 0; i < configFiles.Count; i++)
            {
                if (SameConfigName(configFiles[i].Name, name))
                    return configFiles[i];
            }
            return null;
        }

        // default first, then the user's files by name. Files added by hand appear as well.
        private void RefreshConfigFiles()
        {
            configFiles.Clear();
            configFiles.Add(new ConfigFile
            {
                Name = ConfigDefaultName,
                Info = "Base menu state, cannot be changed",
                IsDefault = true
            });

            try
            {
                string folder = GetConfigFolder();
                Directory.CreateDirectory(folder);
                RestoreDefaultConfigFile();

                string[] paths = Directory.GetFiles(folder);
                Array.Sort(paths, StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < paths.Length; i++)
                {
                    string name = Path.GetFileNameWithoutExtension(paths[i]);
                    if (IsDefaultConfig(name) || !SameConfigName(Path.GetExtension(paths[i]), ConfigExtension))
                        continue;

                    configFiles.Add(new ConfigFile
                    {
                        Name = name,
                        Info = "Saved " + File.GetLastWriteTime(paths[i]).ToString(
                            "dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture)
                    });
                }
                configFolderError = "";
            }
            catch (Exception ex)
            {
                if (configFolderError != ex.Message)
                    Debug.LogWarning("[Configs] Folder is not available: " + ex);
                configFolderError = ex.Message;
            }
        }

        // Only for people who open the folder: loading default never reads this file.
        private void RestoreDefaultConfigFile()
        {
            string path = GetConfigPath(ConfigDefaultName);
            try
            {
                if (File.Exists(path))
                {
                    if (File.ReadAllText(path) == configDefaultText)
                        return;
                    File.SetAttributes(path, FileAttributes.Normal);
                }

                WriteConfigFile(path, configDefaultText);
                File.SetAttributes(path, FileAttributes.ReadOnly);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // Open in another program or write-protected: the menu works without this file.
            }
        }

        private string BuildConfigText(string header, string[] values)
        {
            StringBuilder sb = new StringBuilder(8192);
            sb.Append(header).Append("\r\n");

            string section = null;
            for (int i = 0; i < configSettings.Count; i++)
            {
                if (configSettings[i].Section != section)
                {
                    section = configSettings[i].Section;
                    sb.Append("\r\n[").Append(section).Append("]\r\n");
                }
                sb.Append(configSettings[i].Key).Append(" = ").Append(values[i]).Append("\r\n");
            }
            return sb.ToString();
        }

        // Written next to the target first, so a crash cannot leave half a config.
        private static void WriteConfigFile(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp = path + ".tmp";
            File.WriteAllText(temp, text, new UTF8Encoding(false));
            if (File.Exists(path))
                File.Delete(path);
            File.Move(temp, path);
        }

        // "Section.Key" -> text, known settings only.
        private Dictionary<string, string> ReadConfigFile(string path)
        {
            HashSet<string> known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < configSettings.Count; i++)
                known.Add(configSettings[i].Id);

            Dictionary<string, string> values =
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string section = "";
            string[] lines = File.ReadAllLines(path);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0 || line[0] == '#')
                    continue;

                if (line[0] == '[' && line[line.Length - 1] == ']')
                {
                    section = line.Substring(1, line.Length - 2).Trim();
                    continue;
                }

                int equals = line.IndexOf('=');
                if (equals <= 0)
                    continue;

                string id = section + "." + line.Substring(0, equals).Trim();
                if (known.Contains(id))
                    values[id] = line.Substring(equals + 1).Trim();
            }
            return values;
        }

        // Drops what Windows does not allow in a file name.
        private static string CleanConfigName(string text)
        {
            StringBuilder sb = new StringBuilder(ConfigNameMaxLength);
            for (int i = 0; i < text.Length && sb.Length < ConfigNameMaxLength; i++)
            {
                char c = text[i];
                if (c >= ' ' && "\\/:*?\"<>|".IndexOf(c) < 0)
                    sb.Append(c);
            }
            return sb.ToString();
        }

        // Device names (con, nul, com1 ...) cannot be files on Windows.
        private static bool IsReservedConfigName(string name)
        {
            int dot = name.IndexOf('.');
            string stem = (dot < 0 ? name : name.Substring(0, dot)).Trim().ToUpperInvariant();
            return stem == "CON" || stem == "PRN" || stem == "AUX" || stem == "NUL" ||
                   (stem.Length == 4 && stem[3] >= '0' && stem[3] <= '9' &&
                    (stem.StartsWith("COM", StringComparison.Ordinal) ||
                     stem.StartsWith("LPT", StringComparison.Ordinal)));
        }
    }
}
