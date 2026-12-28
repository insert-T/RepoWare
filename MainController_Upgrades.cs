using Insightware;
using Insightware.Styles;
using RepoInsighware.Design;
using System;
using UnityEngine;

namespace RepoInsighware
{
    // UPGRADES tab: compact tiles grouped by category.
    //
    // Each tile: icon, current level, name and one row "[-] level pips [+]".
    // Icons are drawn procedurally (signed-distance shapes, white on transparent) and
    // tinted with the menu accent, same approach as the sidebar category icons.
    //
    // To change grouping edit UpgradeCategoryOf (index = upgrade id from upgradeEntries).
    // To change the pip scale edit UpgradePipMax.
    public partial class MainController
    {
        private static readonly string[] UpgradeCategoryNames =
            { "SURVIVAL", "MOVEMENT", "TUMBLE", "GRAB", "OTHER" };

        // id:  0 Health, 1 Energy, 2 Extra Jump, 3 Map Player Count, 4 Tumble Launch,
        //      5 Tumble Climb, 6 Death Head Battery, 7 Tumble Wings, 8 Sprint Speed,
        //      9 Crouch Rest, 10 Grab Strength, 11 Throw Strength, 12 Grab Range
        private static readonly int[] UpgradeCategoryOf =
            { 0, 0, 1, 4, 2, 2, 0, 2, 1, 1, 3, 3, 3 };

        private const int UpgradePipMax = 10;

        private const float UpSummaryH = 18f;
        private const float UpTopBarH = 24f;
        private const float UpResetRowH = 24f;
        private const float UpGroupHeaderH = 18f;
        private const float UpTileH = 62f;
        private const float UpTileGap = 6f;
        private const float UpGroupGap = 8f;

        // Names used by the reset buttons (same mapping as ApplyUpgrade / GetAppliedUpgradeCount).
        private static readonly string[] UpgradeMethodNames =
        {
            "UpgradePlayerHealth", "UpgradePlayerEnergy", "UpgradePlayerExtraJump", "UpgradeMapPlayerCount",
            "UpgradePlayerTumbleLaunch", "UpgradePlayerTumbleClimb", "UpgradeDeathHeadBattery",
            "UpgradePlayerTumbleWings", "UpgradePlayerSprintSpeed", "UpgradePlayerCrouchRest",
            "UpgradePlayerGrabStrength", "UpgradePlayerThrowStrength", "UpgradePlayerGrabRange"
        };

        private static readonly string[] UpgradeStatKeys =
        {
            "playerUpgradeHealth", "playerUpgradeStamina", "playerUpgradeExtraJump", "playerUpgradeMapPlayerCount",
            "playerUpgradeLaunch", "playerUpgradeTumbleClimb", "playerUpgradeDeathHeadBattery",
            "playerUpgradeTumbleWings", "playerUpgradeSpeed", "playerUpgradeCrouchRest",
            "playerUpgradeStrength", "playerUpgradeThrow", "playerUpgradeRange"
        };

        private const float UpResetConfirmSeconds = 3f;
        private int editingUpgradeLevelId = -1;
        private string editingUpgradeLevelText = "";
        private int editingUpgradeLevelStartedFrame = -1;
        private const string UpgradeLevelControlPrefix = "iwUpgradeLevel_";
        private float upgradeResetMineArmedUntil;
        private float upgradeResetAllArmedUntil;

        private GUIStyle upgradeNameStyle;
        private GUIStyle upgradeTotalStyle;
        private readonly GUIContent upgradeNameContent = new GUIContent();
        private static Texture2D[] upgradeIconTextures;

        // ------------------------------------------------------------
        // Layout helpers
        // ------------------------------------------------------------

        private static int GetUpgradeCategory(int id)
        {
            return id >= 0 && id < UpgradeCategoryOf.Length ? UpgradeCategoryOf[id] : UpgradeCategoryNames.Length - 1;
        }

        private static int GetUpgradeColumns(float width)
        {
            return width < 430f ? 3 : 4;
        }

        // Total scroll height of the tab (used by GetContentHeight).
        private float GetUpgradesContentHeight(float width)
        {
            int cols = GetUpgradeColumns(width);
            float h = 49f + UpSummaryH + UpTopBarH + 6f + UpResetRowH + 10f;

            for (int c = 0; c < UpgradeCategoryNames.Length; c++)
            {
                int count = 0;
                for (int i = 0; i < upgradeEntries.Length; i++)
                    if (GetUpgradeCategory(upgradeEntries[i].Id) == c)
                        count++;
                if (count == 0)
                    continue;

                int rows = (count + cols - 1) / cols;
                h += UpGroupHeaderH + 6f + rows * UpTileH + (rows - 1) * UpTileGap + UpGroupGap;
            }

            return h + 28f + 12f;
        }

        private void EnsureUpgradeStyles()
        {
            if (upgradeNameStyle == null)
            {
                upgradeNameStyle = new GUIStyle(bodyStyle);
                upgradeNameStyle.wordWrap = false;
                upgradeNameStyle.clipping = TextClipping.Clip;
            }

            if (upgradeTotalStyle == null)
            {
                upgradeTotalStyle = new GUIStyle(featureStatusStyle ?? bodyStyle);
                upgradeTotalStyle.alignment = TextAnchor.MiddleRight;
            }
        }

        // ------------------------------------------------------------
        // Tab
        // ------------------------------------------------------------

        private int[] upgradeLevels;

        // All levels from one snapshot of the player's upgrades: the game builds a new
        // dictionary for every FetchPlayerUpgrades call.
        private void ReadAppliedUpgradeLevels(int[] levels)
        {
            System.Collections.Generic.Dictionary<string, int> upgrades = null;
            try
            {
                StatsManager stats = StatsManager.instance;
                if (stats != null)
                {
                    RefreshLocalPlayer(false);
                    if (!string.IsNullOrEmpty(localSteamId))
                        upgrades = stats.FetchPlayerUpgrades(localSteamId);
                }
            }
            catch { }

            for (int i = 0; i < levels.Length; i++)
            {
                int id = upgradeEntries[i].Id;
                int count;
                levels[i] = upgrades != null && id >= 0 && id < UpgradeStatKeys.Length &&
                            upgrades.TryGetValue(UpgradeStatKeys[id], out count)
                    ? Mathf.Max(0, count)
                    : 0;
            }
        }

        private void DrawUpgradesTab(Rect area)
        {
            EnsureUpgradeStyles();

            DrawPageHeader(
                area,
                "Upgrades",
                "Click a level number to enter any non-negative count, or use − / +."
            );

            // Read every level once per event. The Layout pass shows nothing, so it needs none.
            if (upgradeLevels == null || upgradeLevels.Length != upgradeEntries.Length)
                upgradeLevels = new int[upgradeEntries.Length];
            int[] levels = upgradeLevels;
            if (Event.current == null || Event.current.type != EventType.Layout)
                ReadAppliedUpgradeLevels(levels);

            int totalLevels = 0;
            for (int i = 0; i < levels.Length; i++)
                totalLevels += levels[i];

            float y = area.y + 49f;

            // Summary line.
            GUI.Label(
                new Rect(area.x, y, area.width, UpSummaryH),
                upgradeEntries.Length + Loc.T(" upgrades  |  ") + totalLevels + Loc.T(" levels"),
                featureStatusStyle ?? bodyStyle
            );
            y += UpSummaryH;

            // Primary action stands alone; destructive resets sit together below it.
            // This gives the main operation room and reduces accidental clicks.
            const float rowGap = 6f;
            Color accent = UIThemeStyleRender.Accent;
            Color resetAccent = new Color(0.68f, 0.68f, 0.71f, 1f);

            float topButtonWidth = (area.width - rowGap) * 0.5f;
            if (DrawActionButton(new Rect(area.x, y, topButtonWidth, UpTopBarH), "Apply Purchased Upgrades", accent))
                ApplyPurchasedShopUpgrades();

            if (DrawActionButton(new Rect(area.x + topButtonWidth + rowGap, y, topButtonWidth, UpTopBarH),
                "Max All (" + UpgradePipMax + ")", accent))
                MaxAllUpgrades();

            y += UpTopBarH + rowGap;
            float resetButtonWidth = (area.width - rowGap) * 0.5f;
            bool mineArmed = Time.unscaledTime < upgradeResetMineArmedUntil;
            if (DrawActionButton(
                new Rect(area.x, y, resetButtonWidth, UpResetRowH),
                mineArmed ? "Confirm Reset · Mine" : "Reset My Upgrades",
                mineArmed ? new Color(1f, 0.42f, 0.30f, 1f) : resetAccent))
            {
                if (mineArmed)
                {
                    upgradeResetMineArmedUntil = 0f;
                    ResetMyUpgrades();
                }
                else
                {
                    upgradeResetMineArmedUntil = Time.unscaledTime + UpResetConfirmSeconds;
                    featureStatus = "Click again within " + (int)UpResetConfirmSeconds + "s to reset YOUR upgrades.";
                }
            }

            bool allArmed = Time.unscaledTime < upgradeResetAllArmedUntil;
            Rect resetAllUpgradesBtn = HostSlot(new Rect(
                area.x + resetButtonWidth + rowGap, y, resetButtonWidth, UpResetRowH));
            if (DrawActionButton(
                resetAllUpgradesBtn,
                allArmed ? "Confirm Reset · All" : "Reset All Players",
                allArmed ? new Color(1f, 0.42f, 0.30f, 1f) : resetAccent,
                cachedHostOrSolo))
            {
                if (allArmed)
                {
                    upgradeResetAllArmedUntil = 0f;
                    ResetAllPlayersUpgrades();
                }
                else
                {
                    upgradeResetAllArmedUntil = Time.unscaledTime + UpResetConfirmSeconds;
                    featureStatus = "Click again within " + (int)UpResetConfirmSeconds + "s to reset upgrades of ALL players.";
                }
            }
            DrawHostBadge(resetAllUpgradesBtn);

            y += UpResetRowH + 10f;

            int cols = GetUpgradeColumns(area.width);
            float tileW = (area.width - UpTileGap * (cols - 1)) / cols;

            for (int c = 0; c < UpgradeCategoryNames.Length; c++)
            {
                int count = 0;
                int sum = 0;
                for (int i = 0; i < upgradeEntries.Length; i++)
                {
                    if (GetUpgradeCategory(upgradeEntries[i].Id) != c)
                        continue;
                    count++;
                    sum += levels[i];
                }
                if (count == 0)
                    continue;

                // Group header: name, divider, total.
                string name = UpgradeCategoryNames[c];
                upgradeNameContent.text = name;
                float nameW = sectionStyle.CalcSize(upgradeNameContent).x + 10f;
                GUI.Label(new Rect(area.x, y, nameW, UpGroupHeaderH), name, sectionStyle);
                DrawDivider(new Rect(area.x + nameW, y + UpGroupHeaderH * 0.5f, area.width - nameW - 44f, 1f));
                GUI.Label(new Rect(area.xMax - 40f, y, 40f, UpGroupHeaderH), sum.ToString(), upgradeTotalStyle);
                y += UpGroupHeaderH + 6f;

                int k = 0;
                for (int i = 0; i < upgradeEntries.Length; i++)
                {
                    UpgradeEntry entry = upgradeEntries[i];
                    if (GetUpgradeCategory(entry.Id) != c)
                        continue;

                    Rect tile = new Rect(
                        area.x + (k % cols) * (tileW + UpTileGap),
                        y + (k / cols) * (UpTileH + UpTileGap),
                        tileW,
                        UpTileH
                    );
                    DrawUpgradeTile(tile, entry, levels[i]);
                    k++;
                }

                int rows = (count + cols - 1) / cols;
                y += rows * UpTileH + (rows - 1) * UpTileGap + UpGroupGap;
            }

            GUI.color = Color.white;
            DrawStatus(area, y - area.y);
        }

        private void DrawUpgradeTile(Rect r, UpgradeEntry entry, int level)
        {
            Event e = Event.current;
            bool hover = e != null && r.Contains(e.mousePosition);
            Color accent = UIThemeStyleRender.Accent;
            bool active = level > 0;

            if (e != null && e.type == EventType.Repaint)
            {
                float hb = Anim.HoverProgress(r, "upg", entry.Id, hover, Anim.KindCardHover);
                Color previous = GUI.color;

                // Translucent rounded tile and restrained glass rim.
                GUI.color = new Color(1f, 1f, 1f, 0.82f);
                DrawRoundedSurface(r, panelBackground);
                GUI.color = new Color(1f, 1f, 1f, 0.08f + 0.08f * hb);
                DrawRoundedSurface(r, surfaceRingCard);

                GUI.color = new Color(
                    Mathf.Lerp(0.72f, accent.r, hb),
                    Mathf.Lerp(0.72f, accent.g, hb),
                    Mathf.Lerp(0.72f, accent.b, hb),
                    Mathf.Lerp(0.10f, 0.26f, hb));
                GUI.DrawTexture(new Rect(r.x + 8f, r.y, r.width - 16f, 1f), Texture2D.whiteTexture);

                // Icon.
                Texture2D icon = GetUpgradeIcon(entry.Id);
                if (icon != null)
                {
                    GUI.color = active
                        ? accent
                        : new Color(UIThemeStyleRender.TextMuted.r, UIThemeStyleRender.TextMuted.g, UIThemeStyleRender.TextMuted.b, 0.85f);
                    GUI.DrawTexture(new Rect(r.x + 8f, r.y + 7f, 18f, 18f), icon, ScaleMode.ScaleToFit, true);
                }

                // Name.
                GUI.color = active ? UIThemeStyleRender.TextHeader : Color.white;
                GUI.Label(new Rect(r.x + 8f, r.y + 26f, r.width - 16f, 14f), entry.Label, upgradeNameStyle);

                // Pips between the two buttons.
                const float btnW = 26f;
                float px0 = r.x + 8f + btnW + 6f;
                float px1 = r.xMax - 8f - btnW - 6f;
                float pw = (px1 - px0 - (UpgradePipMax - 1)) / UpgradePipMax;
                float py = r.y + 43f + 6f;
                Texture2D white = Texture2D.whiteTexture;
                for (int p = 0; p < UpgradePipMax; p++)
                {
                    // The colour changes at most once along the row.
                    if (p == 0 || p == level)
                        GUI.color = p < level
                            ? new Color(accent.r, accent.g, accent.b, 0.95f)
                            : new Color(1f, 1f, 1f, 0.09f);
                    GUI.DrawTexture(new Rect(px0 + p * (pw + 1f), py, pw, 4f), white);
                }

                GUI.color = previous;
            }

            Rect levelRect = new Rect(r.xMax - 56f, r.y + 5f, 48f, 22f);
            DrawUpgradeLevelControl(levelRect, entry, level, active);

            // Buttons are drawn for every event type so clicks are processed.
            // DrawActionButton cannot be used here: it reserves 16 px of padding for its text,
            // which leaves nothing for a 26 px wide button, so the +/- glyphs were clipped away.
            const float bw = 26f;
            const float bh = 16f;
            float by = r.y + 43f;

            if (DrawStepButton(new Rect(r.x + 8f, by, bw, bh), false, accent))
                DowngradeUpgrade(entry.Id, entry.Label);

            if (DrawStepButton(new Rect(r.xMax - 8f - bw, by, bw, bh), true, accent))
                ApplyUpgrade(entry.Id, entry.Label);
        }

        private void FinishUpgradeLevelEdit(bool commit)
        {
            if (editingUpgradeLevelId < 0)
                return;

            int editId = editingUpgradeLevelId;
            string editText = editingUpgradeLevelText;
            editingUpgradeLevelId = -1;
            editingUpgradeLevelText = "";
            editingUpgradeLevelStartedFrame = -1;
            GUI.FocusControl(null);

            if (!commit)
                return;

            UpgradeEntry entry = null;
            for (int i = 0; i < upgradeEntries.Length; i++)
            {
                if (upgradeEntries[i].Id == editId)
                {
                    entry = upgradeEntries[i];
                    break;
                }
            }

            int level;
            if (entry != null && int.TryParse(editText, out level))
                SetUpgradeLevel(entry.Id, entry.Label, Mathf.Max(0, level));
            else if (!string.IsNullOrEmpty(editText))
                featureStatus = "Enter a whole number of 0 or greater.";
        }

        private static readonly string[] upgradeLevelTexts = new string[100];

        private static string UpgradeLevelText(int level)
        {
            if (level < 0 || level >= upgradeLevelTexts.Length)
                return level.ToString();

            return upgradeLevelTexts[level] ?? (upgradeLevelTexts[level] = level.ToString());
        }

        private void DrawUpgradeLevelControl(Rect rect, UpgradeEntry entry, int currentLevel, bool active)
        {
            if (editingUpgradeLevelId != entry.Id)
            {
                // Neither drawing nor a click can happen on the other passes.
                Event current = Event.current;
                if (current == null ||
                    (current.type != EventType.Repaint && current.type != EventType.MouseDown))
                    return;

                Color previous = GUI.color;
                GUI.color = active ? Color.white : new Color(1f, 1f, 1f, 0.76f);
                if (DrawActionButton(rect, UpgradeLevelText(currentLevel), UIThemeStyleRender.Accent))
                {
                    string controlName = UpgradeLevelControlPrefix + entry.Id;
                    editingUpgradeLevelId = entry.Id;
                    editingUpgradeLevelText = currentLevel.ToString();
                    editingUpgradeLevelStartedFrame = Time.frameCount;
                    GUI.SetNextControlName(controlName);
                    GUI.FocusControl(controlName);
                }
                GUI.color = previous;
                return;
            }

            Event e = Event.current;
            string editControlName = UpgradeLevelControlPrefix + entry.Id;
            GUI.SetNextControlName(editControlName);
            editingUpgradeLevelText = GUI.TextField(
                rect,
                editingUpgradeLevelText ?? "",
                10,
                modernFieldStyle);

            // Keep only digits; the value itself is not limited by the ten visual pips.
            string digits = "";
            string raw = editingUpgradeLevelText ?? "";
            for (int i = 0; i < raw.Length && digits.Length < 10; i++)
            {
                char c = raw[i];
                if (c >= '0' && c <= '9')
                    digits += c;
            }
            if (digits != raw)
                editingUpgradeLevelText = digits;

            bool commit = e != null && e.type == EventType.KeyDown &&
                (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter);
            bool cancel = e != null && e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape;
            bool clickedAway = e != null && e.type == EventType.MouseDown && !rect.Contains(e.mousePosition);

            if (!commit && !cancel && clickedAway)
                commit = true;
            else if (!commit && !cancel &&
                     Time.frameCount > editingUpgradeLevelStartedFrame &&
                     GUI.GetNameOfFocusedControl() != editControlName)
                commit = true;

            if (cancel)
            {
                editingUpgradeLevelId = -1;
                editingUpgradeLevelText = "";
                GUI.FocusControl(null);
                if (e != null)
                    e.Use();
                return;
            }

            if (commit)
            {
                int requestedLevel;
                if (int.TryParse(editingUpgradeLevelText, out requestedLevel))
                    SetUpgradeLevel(entry.Id, entry.Label, Mathf.Max(0, requestedLevel));
                else
                    featureStatus = "Enter a whole number of 0 or greater.";

                editingUpgradeLevelId = -1;
                editingUpgradeLevelText = "";
                GUI.FocusControl(null);
                if (e != null && e.type == EventType.KeyDown)
                    e.Use();
            }
        }

        private void SetUpgradeLevel(int upgradeId, string label, int targetLevel)
        {
            targetLevel = Mathf.Max(0, targetLevel);
            RefreshLocalPlayer(true);
            if (localPlayer == null || string.IsNullOrEmpty(localSteamId))
            {
                featureStatus = "Local player not found.";
                return;
            }

            PunManager pun = PunManager.instance;
            if (pun == null)
            {
                featureStatus = "PunManager has not been initialized yet.";
                return;
            }

            if (upgradeId < 0 || upgradeId >= UpgradeMethodNames.Length)
            {
                featureStatus = "Unknown upgrade.";
                return;
            }

            int currentLevel = GetAppliedUpgradeCount(upgradeId);
            int delta = targetLevel - currentLevel;
            if (delta == 0)
            {
                featureStatus = label + " is already at level " + targetLevel + ".";
                return;
            }

            System.Reflection.MethodInfo method = GetCachedUpgradeMethod(
                pun.GetType(), UpgradeMethodNames[upgradeId]);
            if (method == null)
            {
                featureStatus = "The current game version does not contain method " +
                    UpgradeMethodNames[upgradeId] + ".";
                return;
            }

            System.Reflection.ParameterInfo[] parameters = method.GetParameters();
            int direction = delta > 0 ? 1 : -1;
            int steps = Mathf.Abs(delta);
            if (parameters.Length == 1 && parameters[0].ParameterType == typeof(string) && direction < 0)
            {
                featureStatus = "This game version does not support decreasing " + label + ".";
                return;
            }
            if (parameters.Length == 2 &&
                (parameters[0].ParameterType != typeof(string) || parameters[1].ParameterType != typeof(int)))
            {
                featureStatus = "Unsupported method signature for " + UpgradeMethodNames[upgradeId] + ".";
                return;
            }
            if (parameters.Length == 1 && parameters[0].ParameterType != typeof(string))
            {
                featureStatus = "Unsupported method signature for " + UpgradeMethodNames[upgradeId] + ".";
                return;
            }
            if (parameters.Length != 0 && parameters.Length != 1 && parameters.Length != 2)
            {
                featureStatus = "Unsupported method signature for " + UpgradeMethodNames[upgradeId] + ".";
                return;
            }

            try
            {
                if (parameters.Length == 2)
                {
                    // The game's amount overload accepts signed deltas; send the
                    // whole difference once so large requested values do not cause
                    // hundreds or thousands of sequential RPCs.
                    method.Invoke(pun, new object[] { localSteamId, delta });
                }
                else
                {
                    // Compatibility path for older one-step overloads. These do not
                    // accept an amount, so they must be invoked once per level.
                    const int SafeLegacyStepLimit = 1000;
                    if (steps > SafeLegacyStepLimit)
                    {
                        featureStatus = "This game version only supports one-step upgrades; " +
                            "the requested change is too large for a safe batch.";
                        return;
                    }

                    for (int i = 0; i < steps; i++)
                    {
                        object[] args;
                        if (parameters.Length == 1)
                            args = new object[] { localSteamId };
                        else
                        {
                            if (direction < 0)
                            {
                                featureStatus = "This game version does not support decreasing " + label + ".";
                                return;
                            }
                            args = new object[0];
                        }

                        method.Invoke(pun, args);
                    }
                }

                featureStatus = "Set " + label + " to level " + targetLevel + ".";
            }
            catch (System.Reflection.TargetInvocationException ex)
            {
                Exception inner = ex.InnerException ?? ex;
                featureStatus = "Set " + label + " failed: " + inner.Message;
            }
            catch (Exception ex)
            {
                featureStatus = "Set " + label + " failed: " + ex.Message;
            }
        }

        // Small square button with a drawn "+" or "-" (rectangles, so it never depends on the font).
        private bool DrawStepButton(Rect rect, bool plus, Color accent)
        {
            Event e = Event.current;
            bool hover = e != null && rect.Contains(e.mousePosition);
            bool clicked = false;
            string key = plus ? "upg+" : "upg-";

            if (e != null && e.type == EventType.MouseDown && e.button == 0 && hover)
            {
                e.Use();
                clicked = true;
                Anim.TriggerPress(rect, key, Anim.KindButtonPress);
            }

            if (e != null && e.type == EventType.Repaint)
            {
                float hb = Anim.HoverProgress(rect, key, hover, Anim.KindButtonHover);
                float pb = Anim.PressProgress(rect, key, Anim.KindButtonPress);
                Color previous = GUI.color;

                GUI.color = Color.white;
                if (buttonBackground != null)
                    DrawRoundedSurface(rect, buttonBackground);

                if (buttonHoverBackground != null && hb > 0.001f)
                {
                    GUI.color = new Color(1f, 1f, 1f, hb);
                    DrawRoundedSurface(rect, buttonHoverBackground);
                }

                if (buttonActiveBackground != null && pb > 0.001f)
                {
                    GUI.color = new Color(1f, 1f, 1f, pb);
                    DrawRoundedSurface(rect, buttonActiveBackground);
                }

                Texture2D white = Texture2D.whiteTexture;
                float washAlpha = Mathf.Clamp01(hb * 0.14f + pb * 0.24f);
                if (washAlpha > 0f)
                {
                    GUI.color = new Color(accent.r, accent.g, accent.b, washAlpha);
                    GUI.DrawTexture(rect, white, ScaleMode.StretchToFill, true);
                }

                GUI.color = new Color(accent.r, accent.g, accent.b, Mathf.Lerp(0.14f, 0.42f, Mathf.Max(hb, pb)));
                GUI.DrawTexture(new Rect(rect.x, rect.yMax - 2f, rect.width, 2f), white);

                // Glyph.
                GUI.color = UIThemeStyleRender.TextHeader;
                float cx = Mathf.Round(rect.center.x);
                float cy = Mathf.Round(rect.center.y) - 1f;
                GUI.DrawTexture(new Rect(cx - 4f, cy - 1f, 8f, 2f), white);
                if (plus)
                    GUI.DrawTexture(new Rect(cx - 1f, cy - 4f, 2f, 8f), white);

                GUI.color = previous;
            }

            return clicked;
        }

        // ------------------------------------------------------------
        // Reset
        // ------------------------------------------------------------

        // Level of one upgrade for any player (by SteamID).
        private int GetUpgradeLevelFor(string steamId, int upgradeId)
        {
            try
            {
                StatsManager stats = StatsManager.instance;
                if (stats == null || string.IsNullOrEmpty(steamId) ||
                    upgradeId < 0 || upgradeId >= UpgradeStatKeys.Length)
                    return 0;

                System.Collections.Generic.Dictionary<string, int> upgrades = stats.FetchPlayerUpgrades(steamId);
                if (upgrades == null)
                    return 0;

                int count;
                return upgrades.TryGetValue(UpgradeStatKeys[upgradeId], out count) ? Mathf.Max(0, count) : 0;
            }
            catch
            {
                return 0;
            }
        }

        // Removes every level of every upgrade from one player by calling the game's own
        // -1 upgrade call (the same one the "-" button uses) once per level.
        // Returns the number of levels removed, or -1 when the upgrade API is unavailable.
        private int ResetUpgradesFor(string steamId)
        {
            PunManager pun = PunManager.instance;
            if (pun == null || string.IsNullOrEmpty(steamId))
                return -1;

            int removed = 0;
            for (int id = 0; id < UpgradeMethodNames.Length; id++)
            {
                int level = GetUpgradeLevelFor(steamId, id);
                if (level <= 0)
                    continue;

                System.Reflection.MethodInfo method = GetCachedUpgradeMethod(pun.GetType(), UpgradeMethodNames[id]);
                if (method == null)
                    continue;

                System.Reflection.ParameterInfo[] ps = method.GetParameters();
                if (ps.Length != 2 || ps[0].ParameterType != typeof(string) || ps[1].ParameterType != typeof(int))
                    continue;   // no amount parameter: cannot remove levels safely

                int guard = Mathf.Min(level, 200);
                for (int n = 0; n < guard; n++)
                {
                    try
                    {
                        method.Invoke(pun, new object[] { steamId, -1 });
                        removed++;
                    }
                    catch (Exception ex)
                    {
                        Exception inner = ex is System.Reflection.TargetInvocationException && ex.InnerException != null
                            ? ex.InnerException : ex;
                        UnityEngine.Debug.LogWarning("[Upgrades] Reset " + UpgradeMethodNames[id] + ": " + inner.Message);
                        n = guard;
                    }
                }
            }

            return removed;
        }

        private void ResetMyUpgrades()
        {
            RefreshLocalPlayer(true);
            if (localPlayer == null || string.IsNullOrEmpty(localSteamId))
            {
                featureStatus = "Local player not found.";
                return;
            }

            int removed = ResetUpgradesFor(localSteamId);
            featureStatus = removed < 0
                ? "PunManager has not been initialized yet."
                : "Your upgrades were reset (" + removed + " levels removed).";
        }

        private void ResetAllPlayersUpgrades()
        {
            RefreshHostState(true);
            if (!cachedHostOrSolo)
            {
                featureStatus = "Reset All Players is available only for host/solo.";
                return;
            }

            System.Collections.IList players = null;
            try { players = SemiFunc.PlayerGetList() as System.Collections.IList; } catch { }

            int playerCount = 0;
            int removedTotal = 0;
            bool includedLocal = false;

            if (players != null)
            {
                for (int i = 0; i < players.Count; i++)
                {
                    PlayerAvatar p = players[i] as PlayerAvatar;
                    if (p == null)
                        continue;

                    string id = null;
                    try { id = SemiFunc.PlayerGetSteamID(p); } catch { }
                    if (string.IsNullOrEmpty(id))
                        continue;

                    int removed = ResetUpgradesFor(id);
                    if (removed < 0)
                    {
                        featureStatus = "PunManager has not been initialized yet.";
                        return;
                    }

                    removedTotal += removed;
                    playerCount++;
                    if (id == localSteamId)
                        includedLocal = true;
                }
            }

            if (!includedLocal)
            {
                RefreshLocalPlayer(true);
                if (!string.IsNullOrEmpty(localSteamId))
                {
                    int removed = ResetUpgradesFor(localSteamId);
                    if (removed > 0)
                        removedTotal += removed;
                    playerCount++;
                }
            }

            featureStatus = "Reset upgrades of " + playerCount + " player(s): " + removedTotal + " levels removed.";
        }

        // ------------------------------------------------------------
        // Procedural icons (13 upgrades, unit square, y up)
        // ------------------------------------------------------------

        // Frees the procedurally generated icons (called from CleanupOwnedUiTextures);
        // GetUpgradeIcon rebuilds them lazily if the menu is used again.
        private static void ReleaseUpgradeIcons()
        {
            if (upgradeIconTextures == null)
                return;

            for (int i = 0; i < upgradeIconTextures.Length; i++)
            {
                Texture2D tex = upgradeIconTextures[i];
                if (tex == null)
                    continue;

                if (Application.isPlaying)
                    UnityEngine.Object.Destroy(tex);
                else
                    UnityEngine.Object.DestroyImmediate(tex);

                upgradeIconTextures[i] = null;
            }
        }

        private static Texture2D GetUpgradeIcon(int id)
        {
            if (upgradeIconTextures == null)
                upgradeIconTextures = new Texture2D[13];
            if (id < 0 || id >= upgradeIconTextures.Length)
                return null;

            Texture2D tex = upgradeIconTextures[id];
            if (tex == null)
            {
                tex = BuildUpgradeIcon(id, 64);
                upgradeIconTextures[id] = tex;
            }
            return tex;
        }

        private static Texture2D BuildUpgradeIcon(int id, int size)
        {
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, true);
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            tex.hideFlags = HideFlags.HideAndDontSave;

            Color32[] pixels = new Color32[size * size];
            for (int py = 0; py < size; py++)
            {
                for (int px = 0; px < size; px++)
                {
                    float sd = IconSd(id, (px + 0.5f) / size, (py + 0.5f) / size);
                    float a = Mathf.Clamp01(0.5f - sd * size);
                    pixels[py * size + px] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(a * 255f));
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(true);
            return tex;
        }

        private static void IconAdd(ref float sd, float s) { if (s < sd) sd = s; }
        private static void IconCut(ref float sd, float s) { if (-s > sd) sd = -s; }

        private static float SdCircle(float x, float y, float cx, float cy, float r)
        {
            float dx = x - cx, dy = y - cy;
            return Mathf.Sqrt(dx * dx + dy * dy) - r;
        }

        private static float SdRing(float x, float y, float cx, float cy, float r, float w)
        {
            return Mathf.Abs(SdCircle(x, y, cx, cy, r)) - w * 0.5f;
        }

        private static float SdCapsule(float x, float y, float ax, float ay, float bx, float by, float w)
        {
            float pax = x - ax, pay = y - ay, bax = bx - ax, bay = by - ay;
            float h = Mathf.Clamp01((pax * bax + pay * bay) / (bax * bax + bay * bay));
            float dx = pax - bax * h, dy = pay - bay * h;
            return Mathf.Sqrt(dx * dx + dy * dy) - w * 0.5f;
        }

        private static float SdBox(float x, float y, float cx, float cy, float hw, float hh, float r)
        {
            float qx = Mathf.Abs(x - cx) - hw + r;
            float qy = Mathf.Abs(y - cy) - hh + r;
            float ox = Mathf.Max(qx, 0f), oy = Mathf.Max(qy, 0f);
            return Mathf.Sqrt(ox * ox + oy * oy) + Mathf.Min(Mathf.Max(qx, qy), 0f) - r;
        }

        private static float SdPoly(float x, float y, float[] p)
        {
            int n = p.Length / 2;
            float dx0 = x - p[0], dy0 = y - p[1];
            float d = dx0 * dx0 + dy0 * dy0;
            float s = 1f;

            for (int i = 0, j = n - 1; i < n; j = i, i++)
            {
                float ex = p[j * 2] - p[i * 2];
                float ey = p[j * 2 + 1] - p[i * 2 + 1];
                float wx = x - p[i * 2];
                float wy = y - p[i * 2 + 1];
                float t = Mathf.Clamp01((wx * ex + wy * ey) / (ex * ex + ey * ey));
                float bx = wx - ex * t, by = wy - ey * t;
                d = Mathf.Min(d, bx * bx + by * by);

                bool c1 = y >= p[i * 2 + 1];
                bool c2 = y < p[j * 2 + 1];
                bool c3 = ex * wy > ey * wx;
                if ((c1 && c2 && c3) || (!c1 && !c2 && !c3))
                    s = -s;
            }
            return s * Mathf.Sqrt(d);
        }

        private static readonly float[] IcHeart = { .16f, .52f, .84f, .52f, .50f, .12f };
        private static readonly float[] IcBolt = { .60f, .94f, .22f, .48f, .46f, .48f, .38f, .06f, .78f, .54f, .54f, .54f };
        private static readonly float[] IcArrow = { .50f, .92f, .18f, .55f, .82f, .55f };
        private static readonly float[] IcRocket = { .50f, .94f, .67f, .62f, .63f, .22f, .37f, .22f, .33f, .62f };
        private static readonly float[] IcFinL = { .34f, .46f, .14f, .18f, .36f, .26f };
        private static readonly float[] IcFinR = { .66f, .46f, .86f, .18f, .64f, .26f };
        private static readonly float[] IcFlame = { .42f, .18f, .58f, .18f, .50f, .02f };
        private static readonly float[] IcMountain = { .04f, .14f, .38f, .78f, .56f, .50f, .68f, .64f, .96f, .14f };
        private static readonly float[] IcFeather = { .16f, .12f, .28f, .62f, .60f, .92f, .88f, .90f, .86f, .58f, .56f, .26f };

        // Signed distance of icon 'id' at (x, y); negative = inside. Ops are applied in order.
        private static float IconSd(int id, float x, float y)
        {
            float sd = 1e9f;
            switch (id)
            {
                case 0: // Health: heart
                    IconAdd(ref sd, SdPoly(x, y, IcHeart));
                    IconAdd(ref sd, SdCircle(x, y, .34f, .63f, .21f));
                    IconAdd(ref sd, SdCircle(x, y, .66f, .63f, .21f));
                    break;
                case 1: // Energy: bolt
                    IconAdd(ref sd, SdPoly(x, y, IcBolt));
                    break;
                case 2: // Extra Jump: arrow up + ground line
                    IconAdd(ref sd, SdPoly(x, y, IcArrow));
                    IconAdd(ref sd, SdBox(x, y, .50f, .36f, .10f, .22f, .03f));
                    IconAdd(ref sd, SdCapsule(x, y, .24f, .08f, .76f, .08f, .07f));
                    break;
                case 3: // Map Player Count: two people
                    IconAdd(ref sd, SdCircle(x, y, .32f, .70f, .15f));
                    IconAdd(ref sd, SdBox(x, y, .32f, .30f, .22f, .15f, .10f));
                    IconAdd(ref sd, SdCircle(x, y, .72f, .64f, .12f));
                    IconAdd(ref sd, SdBox(x, y, .72f, .30f, .15f, .10f, .07f));
                    break;
                case 4: // Tumble Launch: rocket
                    IconAdd(ref sd, SdPoly(x, y, IcRocket));
                    IconAdd(ref sd, SdPoly(x, y, IcFinL));
                    IconAdd(ref sd, SdPoly(x, y, IcFinR));
                    IconAdd(ref sd, SdPoly(x, y, IcFlame));
                    IconCut(ref sd, SdCircle(x, y, .50f, .58f, .07f));
                    break;
                case 5: // Tumble Climb: mountain
                    IconAdd(ref sd, SdPoly(x, y, IcMountain));
                    break;
                case 6: // Death Head Battery
                    IconAdd(ref sd, SdBox(x, y, .46f, .50f, .36f, .24f, .05f));
                    IconCut(ref sd, SdBox(x, y, .46f, .50f, .28f, .16f, .02f));
                    IconAdd(ref sd, SdBox(x, y, .32f, .50f, .14f, .10f, .01f));
                    IconAdd(ref sd, SdBox(x, y, .86f, .50f, .05f, .09f, .02f));
                    break;
                case 7: // Tumble Wings: feather
                    IconAdd(ref sd, SdPoly(x, y, IcFeather));
                    IconCut(ref sd, SdCapsule(x, y, .20f, .18f, .74f, .76f, .035f));
                    break;
                case 8: // Sprint Speed: runner
                    IconAdd(ref sd, SdCircle(x, y, .64f, .84f, .09f));
                    IconAdd(ref sd, SdCapsule(x, y, .57f, .72f, .45f, .46f, .09f));
                    IconAdd(ref sd, SdCapsule(x, y, .57f, .66f, .80f, .56f, .07f));
                    IconAdd(ref sd, SdCapsule(x, y, .57f, .66f, .34f, .60f, .07f));
                    IconAdd(ref sd, SdCapsule(x, y, .45f, .46f, .68f, .28f, .08f));
                    IconAdd(ref sd, SdCapsule(x, y, .68f, .28f, .62f, .06f, .08f));
                    IconAdd(ref sd, SdCapsule(x, y, .45f, .46f, .28f, .26f, .08f));
                    IconAdd(ref sd, SdCapsule(x, y, .28f, .26f, .12f, .30f, .07f));
                    break;
                case 9: // Crouch Rest: moon
                    IconAdd(ref sd, SdCircle(x, y, .50f, .50f, .38f));
                    IconCut(ref sd, SdCircle(x, y, .66f, .60f, .32f));
                    break;
                case 10: // Grab Strength: hand
                    IconAdd(ref sd, SdBox(x, y, .50f, .32f, .26f, .20f, .08f));
                    IconAdd(ref sd, SdBox(x, y, .30f, .62f, .055f, .18f, .05f));
                    IconAdd(ref sd, SdBox(x, y, .43f, .68f, .055f, .22f, .05f));
                    IconAdd(ref sd, SdBox(x, y, .56f, .68f, .055f, .22f, .05f));
                    IconAdd(ref sd, SdBox(x, y, .69f, .62f, .055f, .18f, .05f));
                    IconAdd(ref sd, SdCapsule(x, y, .26f, .40f, .12f, .56f, .09f));
                    break;
                case 11: // Throw Strength: ball + speed lines
                    IconAdd(ref sd, SdCircle(x, y, .72f, .56f, .17f));
                    IconAdd(ref sd, SdCapsule(x, y, .08f, .76f, .42f, .76f, .07f));
                    IconAdd(ref sd, SdCapsule(x, y, .14f, .56f, .44f, .56f, .07f));
                    IconAdd(ref sd, SdCapsule(x, y, .08f, .36f, .42f, .36f, .07f));
                    break;
                case 12: // Grab Range: crosshair
                    IconAdd(ref sd, SdRing(x, y, .50f, .50f, .30f, .07f));
                    IconAdd(ref sd, SdCircle(x, y, .50f, .50f, .08f));
                    IconAdd(ref sd, SdCapsule(x, y, .50f, .05f, .50f, .20f, .07f));
                    IconAdd(ref sd, SdCapsule(x, y, .50f, .80f, .50f, .95f, .07f));
                    IconAdd(ref sd, SdCapsule(x, y, .05f, .50f, .20f, .50f, .07f));
                    IconAdd(ref sd, SdCapsule(x, y, .80f, .50f, .95f, .50f, .07f));
                    break;
            }
            return sd;
        }
    }
}