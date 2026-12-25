using Insightware.Styles;
using RepoInsighware.Design;
using UnityEngine;

namespace RepoInsighware
{
    // ================================================================
    // SETTINGS -> CONFIGS PAGE  (logic and files: Configs.cs)
    // ================================================================
    public partial class MainController
    {
        private const int SettingsSubTabMain = 0;
        private const int SettingsSubTabConfigs = 1;

        private static readonly string[] SettingsSubTabLabels = { "Main", "Configs" };

        private int settingsSubTab = SettingsSubTabMain;

        private const float ConfigSaveCardHeight = 98f;
        private const float ConfigListTop = 64f;        // card title and description
        private const float ConfigRowHeight = 44f;
        private const float ConfigRowGap = 6f;
        private const float ConfigListFooter = 32f;     // folder path
        private const float ConfigCardGap = 12f;

        private const string ConfigNameControl = "IWConfigName";
        private const float ConfigConfirmSeconds = 3f;

        // Tween kinds of the "On start" chip.
        private const int KindConfigChipHover = 42;
        private const int KindConfigChipValue = 43;

        private static readonly Color ConfigDangerColor = new Color(1f, 0.42f, 0.30f, 1f);

        private enum ConfigAction { None, Load, Save, Delete, Start }

        private string configNameInput = "";
        private string configConfirmName = "";
        private ConfigAction configConfirmAction;
        private float configConfirmUntil;

        private GUIStyle configNameStyle;
        private GUIStyle configInfoStyle;

        // ============================================================
        // SETTINGS SUB-TABS
        // ============================================================

        private void DrawSettingsSubTabs(Rect strip)
        {
            int selected = DrawSubTabStrip(strip, SettingsSubTabLabels, settingsSubTab);
            if (selected == settingsSubTab)
                return;

            settingsSubTab = selected;
            contentScroll = Vector2.zero;
            StopKeybindCapture();
            GUIUtility.keyboardControl = 0;
            configConfirmAction = ConfigAction.None;
            configTickAt = 0f;      // read the folder before the page is seen for long
        }

        // Header and sub-tab strip, same metrics as the Level tab.
        private const float SettingsPageTop =
            LevelPageHeaderHeight + LevelSubTabStripHeight + LevelSubTabStripGap;

        private float GetSettingsContentHeight()
        {
            if (settingsSubTab == SettingsSubTabConfigs)
                return SettingsPageTop + ConfigSaveCardHeight + ConfigCardGap +
                       GetConfigListHeight() + ConfigCardGap + LevelStatusHeight;

            return SettingsPageTop + SettingsInterfaceCardHeight + SettingsExtrasHeight + 10f + 28f + 39f;
        }

        private float GetConfigListHeight()
        {
            // default.cfg is always there; without own configs a hint takes the second row.
            int rows = Mathf.Max(2, configFiles.Count);
            return ConfigListTop + rows * (ConfigRowHeight + ConfigRowGap) + ConfigListFooter;
        }

        // ============================================================
        // CONFIGS PAGE
        // ============================================================

        private void DrawConfigsPage(Rect area)
        {
            EnsureRailResources();
            EnsureConfigStyles();

            float y = area.y + SettingsPageTop;

            DrawConfigSaveCard(new Rect(area.x, y, area.width, ConfigSaveCardHeight));
            y += ConfigSaveCardHeight + ConfigCardGap;

            Rect list = new Rect(area.x, y, area.width, GetConfigListHeight());
            DrawConfigListCard(list);

            DrawStatus(area, list.yMax + ConfigCardGap - area.y);
        }

        private void EnsureConfigStyles()
        {
            if (configNameStyle != null)
                return;

            configNameStyle = CreateEspTextStyle(13, FontStyle.Bold, TextAnchor.MiddleLeft);
            configNameStyle.clipping = TextClipping.Clip;
            configInfoStyle = CreateEspTextStyle(11, FontStyle.Normal, TextAnchor.MiddleLeft);
            configInfoStyle.clipping = TextClipping.Clip;
        }

        // ------------------------------------------------------------
        // New config
        // ------------------------------------------------------------

        private void DrawConfigSaveCard(Rect card)
        {
            const float buttonWidth = 128f;

            DrawCard(card, "NEW CONFIG");

            Rect field = new Rect(card.x + 14f, card.y + 38f, card.width - 28f - buttonWidth - 8f, 26f);
            string name = configNameInput.Trim();

            // Enter saves. Checked first: the text field would take the key.
            Event e = Event.current;
            bool enter = e.type == EventType.KeyDown &&
                         (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter) &&
                         GUI.GetNameOfFocusedControl() == ConfigNameControl;
            if (enter)
                e.Use();

            GUI.SetNextControlName(ConfigNameControl);
            configNameInput = CleanConfigName(DrawModernTextField(field, configNameInput) ?? "");

            if (configNameInput.Length == 0)
                DrawConfigText(
                    new Rect(field.x + 10f, field.y, field.width - 20f, field.height),
                    "Config name", configInfoStyle, UIThemeStyleRender.TextMuted, 0.6f);

            bool clicked = DrawActionButton(
                new Rect(field.xMax + 8f, field.y, buttonWidth, field.height),
                "Save settings", UIThemeStyleRender.Accent, name.Length > 0);

            if ((clicked || enter) && name.Length > 0)
                SaveNewConfig(name);

            DrawConfigText(
                new Rect(card.x + 14f, card.y + 72f, card.width - 28f, 16f),
                "Saves all menu settings as they are now to a new file.",
                configInfoStyle, UIThemeStyleRender.TextMuted, 1f);
        }

        private void SaveNewConfig(string name)
        {
            RefreshConfigFiles();

            if (IsReservedConfigName(name))
            {
                featureStatus = "Windows cannot use \"" + name + "\" as a file name.";
                return;
            }

            if (FindConfigFile(name) != null)
            {
                featureStatus = IsDefaultConfig(name)
                    ? "The default config cannot be changed. Choose another name."
                    : "Config \"" + name + "\" already exists. Use Save in its row to replace it.";
                return;
            }

            if (!SaveConfig(name))
                return;

            configNameInput = "";
            GUIUtility.keyboardControl = 0;
        }

        // ------------------------------------------------------------
        // List
        // ------------------------------------------------------------

        private void DrawConfigListCard(Rect card)
        {
            DrawCard(card, "CONFIGS");

            if (DrawActionButton(
                new Rect(card.xMax - 14f - 112f, card.y + 9f, 112f, 24f),
                "Open folder", UIThemeStyleRender.TextMuted))
                Application.OpenURL("file://" + GetConfigFolder());

            DrawConfigText(
                new Rect(card.x + 14f, card.y + 38f, card.width - 28f, 16f),
                "The config marked \"On start\" is loaded when the game starts.",
                configInfoStyle, UIThemeStyleRender.TextMuted, 1f);

            Rect row = new Rect(card.x + 14f, card.y + ConfigListTop, card.width - 28f, ConfigRowHeight);
            ConfigAction action = ConfigAction.None;
            string target = "";

            for (int i = 0; i < configFiles.Count; i++)
            {
                if (row.yMax >= contentViewTop && row.y <= contentViewBottom)
                {
                    ConfigAction clicked = DrawConfigRow(row, configFiles[i]);
                    if (clicked != ConfigAction.None)
                    {
                        action = clicked;
                        target = configFiles[i].Name;
                    }
                }
                row.y += ConfigRowHeight + ConfigRowGap;
            }

            if (configFiles.Count < 2)
                DrawConfigText(row, "No own configs yet: enter a name above and press \"Save settings\".",
                    configInfoStyle, UIThemeStyleRender.TextMuted, 0.8f);

            bool failed = configFolderError.Length > 0;
            DrawConfigText(
                new Rect(card.x + 14f, card.yMax - ConfigListFooter + 4f, card.width - 28f, 18f),
                failed ? "Folder is not available: " + configFolderError : GetConfigFolder(),
                configInfoStyle, failed ? ConfigDangerColor : UIThemeStyleRender.TextMuted, failed ? 1f : 0.7f);

            // After the loop: these change the list.
            RunConfigAction(action, target);
        }

        private ConfigAction DrawConfigRow(Rect row, ConfigFile file)
        {
            const float gap = 6f;
            const float buttonHeight = 26f;
            const float startWidth = 88f;
            const float loadWidth = 64f;
            const float changeWidth = 78f;      // fits "Confirm"

            bool loaded = SameConfigName(file.Name, configLoaded);
            bool changed = loaded && configChanged && !file.IsDefault;

            DrawConfigRowSurface(row, loaded);

            float x = row.xMax - 9f - startWidth - loadWidth - changeWidth * 2f - gap * 3f;
            float buttonY = row.y + (row.height - buttonHeight) * 0.5f;
            Rect text = new Rect(row.x + 14f, row.y, x - row.x - 24f, row.height);

            DrawConfigText(new Rect(text.x, row.y + 5f, text.width, 18f),
                file.Name, configNameStyle, UIThemeStyleRender.TextHeader, 1f);
            DrawConfigText(new Rect(text.x, row.y + 23f, text.width, 16f),
                changed ? "Loaded, has unsaved changes" : loaded ? "Loaded" : file.Info,
                configInfoStyle, loaded ? UIThemeStyleRender.Accent : UIThemeStyleRender.TextMuted, 1f);

            ConfigAction action = ConfigAction.None;

            if (DrawConfigStartChip(new Rect(x, buttonY, startWidth, buttonHeight), file.Name))
                action = ConfigAction.Start;
            x += startWidth + gap;

            if (DrawActionButton(new Rect(x, buttonY, loadWidth, buttonHeight), "Load", UIThemeStyleRender.Accent))
                action = ConfigAction.Load;
            x += loadWidth + gap;

            if (file.IsDefault)
            {
                DrawConfigText(new Rect(x + 12f, row.y, changeWidth * 2f + gap - 12f, row.height),
                    "Read-only", configInfoStyle, UIThemeStyleRender.TextMuted, 0.7f);
                return action;
            }

            // The loaded config is saved at once, replacing another one asks first.
            Rect save = new Rect(x, buttonY, changeWidth, buttonHeight);
            if (DrawConfigChangeButton(save, "Save", file.Name, ConfigAction.Save, !loaded))
                action = ConfigAction.Save;
            if (changed)
                DrawConfigRing(save, UIThemeStyleRender.Accent, 0.60f);
            x += changeWidth + gap;

            if (DrawConfigChangeButton(new Rect(x, buttonY, changeWidth, buttonHeight),
                    "Delete", file.Name, ConfigAction.Delete, true))
                action = ConfigAction.Delete;

            return action;
        }

        private void DrawConfigRowSurface(Rect row, bool loaded)
        {
            if (!IsRepaintEvent())
                return;

            Color previous = GUI.color;
            Color accent = UIThemeStyleRender.Accent;

            GUI.color = new Color(1f, 1f, 1f, 0.035f);
            DrawRoundedSurface(row, surfaceFillControl);

            if (loaded)
            {
                DrawConfigRing(row, accent, 0.45f);
                GUI.color = new Color(accent.r, accent.g, accent.b, 0.95f);
                GUI.DrawTexture(new Rect(row.x + 5f, row.y + 12f, 2f, row.height - 24f),
                    Texture2D.whiteTexture, ScaleMode.StretchToFill, true);
            }

            GUI.color = previous;
        }

        // Radio button: exactly one config is loaded with the game.
        private bool DrawConfigStartChip(Rect rect, string name)
        {
            Event e = Event.current;
            bool selected = SameConfigName(name, configStart);
            bool hover = rect.Contains(e.mousePosition);

            if (e.type == EventType.MouseDown && e.button == 0 && hover)
            {
                e.Use();
                return !selected;
            }

            if (e.type != EventType.Repaint)
                return false;

            float hoverEase = Anim.EaseOutCubic(Anim.HoverProgress(rect, name, hover, KindConfigChipHover));
            float select = Anim.EaseOutCubic(Anim.ValueProgress(rect, name, selected, KindConfigChipValue, 0.14f));
            Color previous = GUI.color;
            Color accent = UIThemeStyleRender.Accent;

            GUI.color = Color.white;
            DrawRoundedSurface(rect, buttonBackground);
            if (hoverEase > 0.003f)
            {
                GUI.color = new Color(1f, 1f, 1f, hoverEase * 0.8f);
                DrawRoundedSurface(rect, buttonHoverBackground);
            }

            float ring = Mathf.Max(0.10f * hoverEase, 0.80f * select);
            if (ring > 0.003f)
            {
                GUI.color = new Color(accent.r, accent.g, accent.b, ring);
                DrawRoundedSurface(rect, surfaceRingControl);
            }

            Color dot = Color.Lerp(UIThemeStyleRender.TextMuted, accent, select);
            GUI.color = new Color(dot.r, dot.g, dot.b, Mathf.Lerp(0.30f, 1f, select));
            GUI.DrawTexture(new Rect(rect.x + 10f, rect.center.y - 4f, 8f, 8f),
                schemeDotTexture, ScaleMode.StretchToFill, true);

            Color label = Color.Lerp(UIThemeStyleRender.TextMuted, UIThemeStyleRender.TextHeader,
                Mathf.Max(hoverEase, select));
            GUI.color = new Color(label.r, label.g, label.b, 1f);
            GUI.Label(new Rect(rect.x + 25f, rect.y, rect.width - 29f, rect.height), Loc.T("On start"), configInfoStyle);

            GUI.color = previous;
            return false;
        }

        // With `confirm` the first click only asks, the second one within 3 seconds counts.
        private bool DrawConfigChangeButton(Rect rect, string label, string name, ConfigAction action, bool confirm)
        {
            bool armed = confirm && configConfirmAction == action && configConfirmName == name &&
                         Time.unscaledTime < configConfirmUntil;

            bool clicked = DrawActionButton(rect, armed ? "Confirm" : label,
                armed ? ConfigDangerColor : UIThemeStyleRender.TextMuted);

            if (armed)
                DrawConfigRing(rect, ConfigDangerColor, 0.75f);

            if (!clicked)
                return false;

            if (armed || !confirm)
            {
                configConfirmAction = ConfigAction.None;
                return true;
            }

            configConfirmAction = action;
            configConfirmName = name;
            configConfirmUntil = Time.unscaledTime + ConfigConfirmSeconds;
            return false;
        }

        private void RunConfigAction(ConfigAction action, string name)
        {
            switch (action)
            {
                case ConfigAction.Load:
                    LoadConfig(name);
                    break;

                case ConfigAction.Save:
                    SaveConfig(name);
                    break;

                case ConfigAction.Delete:
                    DeleteConfig(name);
                    break;

                case ConfigAction.Start:
                    SetStartConfig(name);
                    featureStatus = "The game now starts with config \"" + name + "\".";
                    break;
            }
        }

        private void DrawConfigRing(Rect rect, Color color, float alpha)
        {
            if (!IsRepaintEvent())
                return;

            Color previous = GUI.color;
            GUI.color = new Color(color.r, color.g, color.b, alpha);
            DrawRoundedSurface(rect, surfaceRingControl);
            GUI.color = previous;
        }

        private static void DrawConfigText(Rect rect, string text, GUIStyle style, Color color, float alpha)
        {
            if (!IsRepaintEvent())
                return;

            Color previous = GUI.color;
            GUI.color = new Color(color.r, color.g, color.b, alpha);
            GUI.Label(rect, Loc.T(text), style);
            GUI.color = previous;
        }
    }
}
