// LevelGeneration.cs
// Replacement for the repository's existing LevelGeneration.cs.
// Level size is applied before TileGeneration starts; extra connected rooms are
// added after the game's tile-generation coroutine has built LevelGrid.

using HarmonyLib;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Insightware.Styles;
using UnityEngine;

namespace RepoInsighware
{
    public partial class MainController
    {
        private const float LevelGenCardHeight = 152f;
        private const float LevelRunCardHeight = 116f;
        private static GUIStyle levelRunNoteStyle;

        // 0.5x .. 3x. Size affects the grid; values above 1 also add real rooms.
        private static bool levelGenSizeEnabled;
        private static float levelGenSize = 1f;
        private static int levelGenValuableMode; // 0 Default, 1 All, 2 None

        private static bool levelRunNoGameOver;
        private static bool levelRunSkipShop;
        private static bool levelRunSkipLobby;

        private static FieldInfo valuableDebugField;
        private static FieldInfo valuableVolumeGridField;
        private static FieldInfo moduleAmountField;
        private static FieldInfo tileActiveField;
        private static FieldInfo tileTypeField;
        private static FieldInfo valuableTotalMaxAmountField;
        private static FieldInfo valuableTotalMaxValueField;
        private static FieldInfo valuableTargetAmountField;
        private static readonly List<FieldInfo> valuableAmountLimitFields = new List<FieldInfo>();

        private static readonly string[] LevelGenValuableLabels = { "Default", "All", "None" };
        private static Harmony levelGenHarmony;
        private static bool levelGenHooksTried;
        private static bool levelGenTileHookInstalled;
        private static bool levelGenValuableHookInstalled;

        // ------------------------------------------------------------
        // UI
        // ------------------------------------------------------------

        private void DrawLevelGenerationCard(Rect card)
        {
            DrawCard(card, "LEVEL GENERATION");

            float x = card.x + 12f;
            float w = card.width - 24f;
            float cy = card.y + 31f;

            Rect sizeRow = HostSlot(new Rect(x, cy, w, 20f));
            DrawToggle(sizeRow, "Override Level Size", ref levelGenSizeEnabled);
            DrawHostBadge(sizeRow);
            cy += 23f;

            DrawSlider(new Rect(x, cy, w, 24f), 0f, "Level Size",
                ref levelGenSize, 0.5f, 3f, "0.00x");
            cy += 30f;

            const float labelW = 112f;
            const float gap = 6f;
            GUI.Label(new Rect(x, cy + 2f, labelW, 22f), Loc.T("Valuable Spawn"), bodyStyle);

            Rect spawnStrip = HostSlot(new Rect(x + labelW, cy, w - labelW, 24f));
            float buttonW = (spawnStrip.width - gap * 2f) / 3f;
            for (int i = 0; i < LevelGenValuableLabels.Length; i++)
            {
                Rect r = new Rect(spawnStrip.x + i * (buttonW + gap), cy, buttonW, 24f);
                bool selected = levelGenValuableMode == i;
                if (DrawActionButton(r, LevelGenValuableLabels[i],
                    selected ? UIThemeStyleRender.Accent : UIThemeStyleRender.TextMuted))
                    levelGenValuableMode = i;
            }
            DrawHostBadge(spawnStrip);

            cy += 32f;
            DrawRestrictionNote(new Rect(x, cy, w, 12f),
                "Applies to the next generated level. Host / solo only. All loot can cause lag.");

            if (levelGenSizeEnabled || levelGenValuableMode != 0 ||
                levelRunNoGameOver || levelRunSkipShop || levelRunSkipLobby)
                LevelGenEnsureHooks();
        }

        private void DrawLevelRunCard(Rect card)
        {
            DrawCard(card, "RUN RULES");

            if (levelRunNoteStyle == null)
                levelRunNoteStyle = new GUIStyle(featureStatusStyle ?? bodyStyle)
                {
                    wordWrap = true,
                    alignment = TextAnchor.UpperLeft
                };

            const float gap = 10f;
            float width = (card.width - 24f - gap * 2f) / 3f;
            Rect column = new Rect(card.x + 12f, card.y + 33f, width, 20f);

            // Each rule has its own description right under its switch.
            DrawLevelRunRule(column, "No Game Over", ref levelRunNoGameOver,
                "A lost level counts as passed: no game over scene.");
            column.x += width + gap;
            DrawLevelRunRule(column, "Skip Shop", ref levelRunSkipShop,
                "The shop scene is skipped, the next scene loads.");
            column.x += width + gap;
            DrawLevelRunRule(column, "Skip Lobby", ref levelRunSkipLobby,
                "The truck lobby is skipped, the next level loads.");

            DrawRestrictionNote(new Rect(card.x + 12f, card.yMax - 18f, card.width - 24f, 14f),
                "Host / solo only. Applies at the next scene change.");

            if (levelRunNoGameOver || levelRunSkipShop || levelRunSkipLobby)
                LevelGenEnsureHooks();
        }

        // One column of the Run Rules card: a switch with its explanation below it.
        private void DrawLevelRunRule(Rect row, string label, ref bool value, string description)
        {
            Rect toggleRow = HostSlot(row);
            DrawToggle(toggleRow, label, ref value);
            DrawHostBadge(toggleRow);
            GUI.Label(new Rect(row.x, row.y + 23f, row.width, 36f), Loc.T(description), levelRunNoteStyle);
        }

        // ------------------------------------------------------------
        // Harmony setup. Each hook is isolated so one missing game method
        // cannot prevent the other features from being patched.
        // ------------------------------------------------------------

        private static void LevelGenEnsureHooks()
        {
            if (levelGenHooksTried)
                return;

            levelGenHooksTried = true;
            levelGenHarmony = new Harmony("insightware.levelgen");

            try
            {
                MethodInfo tile = AccessTools.Method(typeof(LevelGenerator), "TileGeneration");
                if (tile != null)
                {
                    MethodInfo prefix = AccessTools.Method(typeof(MainController), nameof(LevelSizePrefix));
                    MethodInfo postfix = AccessTools.Method(typeof(MainController), nameof(LevelSizePostfix));
                    levelGenHarmony.Patch(tile,
                        prefix: prefix != null ? new HarmonyMethod(prefix) : null,
                        postfix: postfix != null ? new HarmonyMethod(postfix) : null);
                    levelGenTileHookInstalled = true;
                    Debug.Log("[LevelGen] TileGeneration prefix/postfix installed.");
                }
                else
                    Debug.LogWarning("[LevelGen] LevelGenerator.TileGeneration was not found.");
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[LevelGen] Could not patch TileGeneration: " + ex);
            }

            try
            {
                MethodInfo setup = AccessTools.Method(typeof(ValuableDirector), "SetupHost");
                if (setup != null)
                {
                    MethodInfo prefix = AccessTools.Method(typeof(MainController), nameof(ValuableModePrefix));
                    levelGenHarmony.Patch(setup,
                        prefix: prefix != null ? new HarmonyMethod(prefix) : null);
                    levelGenValuableHookInstalled = true;
                    Debug.Log("[LevelGen] ValuableDirector.SetupHost patched.");
                }
                else
                    Debug.LogWarning("[LevelGen] ValuableDirector.SetupHost was not found.");
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[LevelGen] Could not patch ValuableDirector.SetupHost: " + ex);
            }

            try
            {
                MethodInfo spawn = AccessTools.Method(typeof(ValuableDirector), "SpawnValuable");
                if (spawn != null)
                {
                    MethodInfo prefix = AccessTools.Method(typeof(MainController), nameof(ValuableSpawnPrefix));
                    levelGenHarmony.Patch(spawn,
                        prefix: prefix != null ? new HarmonyMethod(prefix) : null);
                    Debug.Log("[LevelGen] ValuableDirector.SpawnValuable patched.");
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[LevelGen] Could not patch SpawnValuable: " + ex);
            }

            try
            {
                MethodInfo changeLevel = AccessTools.Method(typeof(RunManager), "ChangeLevel");
                if (changeLevel != null)
                    levelGenHarmony.Patch(changeLevel, prefix: new HarmonyMethod(
                        AccessTools.Method(typeof(MainController), nameof(RunRulesChangeLevelPrefix))));
                else
                    Debug.LogWarning("[LevelGen] RunManager.ChangeLevel was not found.");
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[LevelGen] Could not patch ChangeLevel: " + ex);
            }

            try
            {
                MethodInfo setShop = AccessTools.Method(typeof(RunManager), "SetShopLevel");
                if (setShop != null)
                    levelGenHarmony.Patch(setShop, postfix: new HarmonyMethod(
                        AccessTools.Method(typeof(MainController), nameof(RunRulesShopPostfix))));
                else
                    Debug.LogWarning("[LevelGen] RunManager.SetShopLevel was not found.");
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[LevelGen] Could not patch SetShopLevel: " + ex);
            }
        }

        // ------------------------------------------------------------
        // LEVEL SIZE + ACTUAL ROOM COUNT
        // ------------------------------------------------------------

        // This runs before the coroutine is created. The game reads this field
        // to size the tile grid.
        public static void LevelSizePrefix(LevelGenerator __instance, ref float ___DebugLevelSize)
        {
            if (!levelGenSizeEnabled || !IsLevelGenHost())
                return;

            try
            {
                if (__instance == null || IsShopOrLobby(__instance))
                    return;

                ___DebugLevelSize = LevelGenSafeSize(
                    __instance.LevelWidth, __instance.LevelHeight, levelGenSize);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[LevelGen] Could not set grid size: " + ex.Message);
            }
        }

        // TileGeneration returns an IEnumerator. A normal postfix runs before the
        // coroutine executes, so it cannot change the finished grid. Wrap the
        // enumerator and add connected tiles only after the game's grid exists.
        public static void LevelSizePostfix(LevelGenerator __instance, ref IEnumerator __result)
        {
            if (!levelGenSizeEnabled || !IsLevelGenHost() || __instance == null ||
                __result == null || IsShopOrLobby(__instance))
                return;

            __result = AddRoomsAfterTileGeneration(__instance, __result);
        }

        private static IEnumerator AddRoomsAfterTileGeneration(
            LevelGenerator generator, IEnumerator original)
        {
            while (original.MoveNext())
                yield return original.Current;

            try
            {
                AddScaledConnectedRooms(generator);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[LevelGen] Room expansion failed safely: " + ex);
            }
        }

        private static void AddScaledConnectedRooms(LevelGenerator generator)
        {
            if (generator == null || levelGenSize <= 1.001f || !IsLevelGenHost())
                return;

            if (moduleAmountField == null)
                moduleAmountField = AccessTools.Field(typeof(LevelGenerator), "ModuleAmount");

            FieldInfo gridField = AccessTools.Field(typeof(LevelGenerator), "LevelGrid");
            if (gridField == null || moduleAmountField == null)
            {
                Debug.LogWarning("[LevelGen] LevelGrid or ModuleAmount field not found; extra rooms were not added.");
                return;
            }

            Array grid = gridField.GetValue(generator) as Array;
            if (grid == null || grid.Rank != 2)
            {
                Debug.LogWarning("[LevelGen] LevelGrid is not a two-dimensional array.");
                return;
            }

            if (tileActiveField == null || tileTypeField == null)
            {
                Type tileType = grid.GetType().GetElementType();
                if (tileType == null)
                    return;

                tileActiveField = AccessTools.Field(tileType, "active");
                tileTypeField = AccessTools.Field(tileType, "type");
            }

            if (tileActiveField == null || tileTypeField == null)
            {
                Debug.LogWarning("[LevelGen] Tile active/type fields were not found.");
                return;
            }

            int current = Convert.ToInt32(moduleAmountField.GetValue(generator));
            if (current <= 0)
                return;

            int target = Mathf.CeilToInt(current * Mathf.Clamp(levelGenSize, 1f, 3f));
            int width = grid.GetLength(0);
            int height = grid.GetLength(1);
            int capacity = width * height;
            target = Mathf.Min(target, capacity);

            int added = 0;
            while (current + added < target)
            {
                List<object> candidates = new List<object>();

                for (int x = 0; x < width; x++)
                {
                    for (int y = 0; y < height; y++)
                    {
                        object tile = grid.GetValue(x, y);
                        if (tile == null || IsTileActive(tile))
                            continue;

                        if (IsAdjacentToActive(grid, width, height, x, y))
                            candidates.Add(tile);
                    }
                }

                if (candidates.Count == 0)
                    break;

                object chosen = candidates[UnityEngine.Random.Range(0, candidates.Count)];
                tileActiveField.SetValue(chosen, true);
                SetTileTypeToRoom(chosen);
                added++;
            }

            if (added > 0)
            {
                moduleAmountField.SetValue(generator, current + added);
                Debug.Log("[LevelGen] Map expanded: " + current + " -> " +
                    (current + added) + " rooms (" + levelGenSize.ToString("0.00") + "x).");
            }
            else
                Debug.LogWarning("[LevelGen] No free adjacent tiles were available for extra rooms.");
        }

        private static bool IsTileActive(object tile)
        {
            return tile != null && tileActiveField != null &&
                Convert.ToBoolean(tileActiveField.GetValue(tile));
        }

        private static bool IsAdjacentToActive(Array grid, int width, int height, int x, int y)
        {
            return IsActiveAt(grid, width, height, x + 1, y) ||
                   IsActiveAt(grid, width, height, x - 1, y) ||
                   IsActiveAt(grid, width, height, x, y + 1) ||
                   IsActiveAt(grid, width, height, x, y - 1);
        }

        private static bool IsActiveAt(Array grid, int width, int height, int x, int y)
        {
            if (x < 0 || x >= width || y < 0 || y >= height)
                return false;

            object tile = grid.GetValue(x, y);
            return tile != null && IsTileActive(tile);
        }

        private static void SetTileTypeToRoom(object tile)
        {
            Type fieldType = tileTypeField.FieldType;
            if (fieldType.IsEnum)
                tileTypeField.SetValue(tile, Enum.ToObject(fieldType, 0));
            else
                tileTypeField.SetValue(tile, Convert.ChangeType(0, fieldType));
        }

        // For values below 1x, keep the game's original room count and only
        // shrink the grid when there is enough walkable capacity for every room.
        private static float LevelGenSafeSize(int baseWidth, int baseHeight, float wanted)
        {
            wanted = Mathf.Clamp(wanted, 0.5f, 3f);
            if (wanted >= 1f)
                return wanted;

            int completed = RunManager.instance != null ? RunManager.instance.levelsCompleted : 0;
            int modules = Mathf.Min(5 + completed, 10);
            if (completed >= 10)
                modules += Mathf.Min(completed - 9, 5);

            for (float size = wanted; size < 1f; size += 0.05f)
            {
                int width = Mathf.Max(2, Mathf.CeilToInt(baseWidth * size));
                int height = Mathf.Max(2, Mathf.CeilToInt(baseHeight * size));
                int capacity = width * (height - 1) + 1;
                if (modules + 1 <= capacity)
                    return size;
            }

            return 1f;
        }

        private static bool IsLevelGenHost()
        {
            try { return SemiFunc.IsMasterClientOrSingleplayer(); }
            catch { return false; }
        }

        private static bool IsShopOrLobby(LevelGenerator generator)
        {
            try
            {
                return generator == null || generator.Level == null ||
                    SemiFunc.IsLevelShop(generator.Level);
            }
            catch { return false; }
        }

        // ------------------------------------------------------------
        // VALUABLE SPAWN
        // ------------------------------------------------------------

        public static void ValuableModePrefix(ValuableDirector __instance)
        {
            if (__instance == null || levelGenValuableMode == 0 || !IsLevelGenHost())
                return;

            try
            {
                if (valuableDebugField == null)
                    valuableDebugField = AccessTools.Field(typeof(ValuableDirector), "valuableDebug");

                if (valuableDebugField == null)
                {
                    Debug.LogWarning("[LevelGen] ValuableDirector.valuableDebug was not found.");
                    return;
                }

                ValuableDirector.ValuableDebug mode = levelGenValuableMode == 1
                    ? ValuableDirector.ValuableDebug.All
                    : ValuableDirector.ValuableDebug.None;

                valuableDebugField.SetValue(__instance, mode);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[LevelGen] ValuableModePrefix failed: " + ex);
            }
        }

        // All mode removes the global and per-size caps at the actual spawn call.
        // The game still has a finite number of ValuableVolume spawn locations.
        public static void ValuableSpawnPrefix(ValuableDirector __instance)
        {
            if (__instance == null || levelGenValuableMode != 1 || !IsLevelGenHost())
                return;

            try
            {
                CacheValuableLimitFields();
                int volumeCount = UnityEngine.Object.FindObjectsOfType<ValuableVolume>(true).Length;
                int safeLimit = Mathf.Max(1, volumeCount);

                SetNumericField(valuableTotalMaxAmountField, __instance, safeLimit);
                SetNumericField(valuableTotalMaxValueField, __instance, 999999999);
                SetNumericField(valuableTargetAmountField, __instance, safeLimit);

                for (int i = 0; i < valuableAmountLimitFields.Count; i++)
                    SetNumericField(valuableAmountLimitFields[i], __instance, safeLimit);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[LevelGen] ValuableSpawnPrefix failed: " + ex);
            }
        }

        private static void CacheValuableLimitFields()
        {
            if (valuableTotalMaxAmountField != null)
                return;

            Type type = typeof(ValuableDirector);
            valuableTotalMaxAmountField = AccessTools.Field(type, "totalMaxAmount");
            valuableTotalMaxValueField = AccessTools.Field(type, "totalMaxValue");
            valuableTargetAmountField = AccessTools.Field(type, "valuableTargetAmount");

            FieldInfo[] fields = type.GetFields(BindingFlags.Instance |
                BindingFlags.Public | BindingFlags.NonPublic);

            for (int i = 0; i < fields.Length; i++)
            {
                FieldInfo field = fields[i];
                if (field.Name.EndsWith("MaxAmount", StringComparison.Ordinal) &&
                    field.FieldType == typeof(int) &&
                    !valuableAmountLimitFields.Contains(field))
                    valuableAmountLimitFields.Add(field);
            }
        }

        private static void SetNumericField(FieldInfo field, object instance, int value)
        {
            if (field == null || instance == null)
                return;

            Type type = field.FieldType;
            if (type == typeof(int)) field.SetValue(instance, value);
            else if (type == typeof(float)) field.SetValue(instance, (float)value);
            else if (type == typeof(double)) field.SetValue(instance, (double)value);
            else if (type == typeof(long)) field.SetValue(instance, (long)value);
        }

        // ------------------------------------------------------------
        // RUN RULES
        // ------------------------------------------------------------

        // No Game Over and Skip Lobby: runs before the game decides where to go next,
        // so the game itself does the whole scene change (save, network sync, loading).
        // Arguments: __0 = level completed, __1 = level failed, __2 = change type.
        public static void RunRulesChangeLevelPrefix(RunManager __instance,
            ref bool __0, ref bool __1, object __2)
        {
            try
            {
                if (__instance == null || !IsLevelGenHost() || RunRulesIsRestarting(__instance) ||
                    __2 == null || __2.ToString() != "Normal")
                    return;

                // A lost level is reported as completed: no arena, no game over.
                if (levelRunNoGameOver && __1 && SemiFunc.RunIsLevel())
                {
                    __0 = true;
                    __1 = false;
                }

                // Leaving the shop normally leads to the truck lobby. Telling the game
                // it is already in the lobby makes it pick the next level instead.
                if (levelRunSkipLobby && SemiFunc.IsLevelShop(__instance.levelCurrent))
                    __instance.levelCurrent = __instance.levelLobby;
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[LevelGen] Run rules failed: " + ex.Message);
            }
        }

        // Skip Shop: the game has just chosen a shop, so choose the following scene instead.
        // With Skip Lobby as well, that is the next level and not the truck.
        public static void RunRulesShopPostfix(RunManager __instance)
        {
            try
            {
                if (!levelRunSkipShop || __instance == null || !IsLevelGenHost())
                    return;

                if (levelRunSkipLobby)
                {
                    MethodInfo setRunLevel = AccessTools.Method(typeof(RunManager), "SetRunLevel");
                    if (setRunLevel != null)
                    {
                        setRunLevel.Invoke(__instance, null);
                        return;
                    }
                }

                __instance.levelCurrent = __instance.levelLobby;
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[LevelGen] Skip Shop failed: " + ex);
            }
        }

        // True while the game is already switching scenes.
        // "restarting" is internal in the game, so it has to be read through reflection.
        private static bool RunRulesIsRestarting(RunManager run)
        {
            FieldInfo field = AccessTools.Field(typeof(RunManager), "restarting");
            return field != null && field.GetValue(run) is bool value && value;
        }

        // ------------------------------------------------------------
        // CLEANUP
        // ------------------------------------------------------------

        private void DisableLevelGeneration()
        {
            levelGenSizeEnabled = false;
            levelGenSize = 1f;
            levelGenValuableMode = 0;
            levelRunNoGameOver = false;
            levelRunSkipShop = false;
            levelRunSkipLobby = false;
        }

        private void LevelGenerationRelease()
        {
            DisableLevelGeneration();

            try
            {
                if (levelGenHarmony != null)
                {
                    levelGenHarmony.UnpatchSelf();
                    levelGenHarmony = null;
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[LevelGen] Unpatch failed: " + ex.Message);
            }

            levelGenHooksTried = false;
            levelRunNoteStyle = null;
            levelGenTileHookInstalled = false;
            levelGenValuableHookInstalled = false;
            valuableDebugField = null;
            moduleAmountField = null;
            tileActiveField = null;
            tileTypeField = null;
            valuableTotalMaxAmountField = null;
            valuableTotalMaxValueField = null;
            valuableTargetAmountField = null;
            valuableAmountLimitFields.Clear();
        }
    }
}
