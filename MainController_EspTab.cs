// MainController_EspTab.cs  -  partial class extension for MainController
//
// ESP tab with a live preview.
//
//   * Target bar: Monsters / Players / Items / World.
//   * Left card: a stage that shows the result of the current settings. Labels, the
//     player box and the world markers go through the same renderers as the in-game
//     overlays (ESPStyle, DrawEspScreenBox, EspWorldIcons, ApplyEspDistanceFade).
//   * Right card: settings of the selected target only. A switch turns a feature on,
//     chips choose what the label contains, sliders hold the numeric limits.
//
// The page fills the window; taller settings cards scroll inside the right-hand
// card so the live stage stays fixed. Artwork lives in Design/EspPreviewArt.cs.

using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using Insightware.Styles;
using RepoInsighware.Design;

namespace RepoInsighware
{
    public partial class MainController
    {
        // ============================================================
        // STATE
        // ============================================================

        private const int EspTargetMonsters = 0;
        private const int EspTargetPlayers = 1;
        private const int EspTargetItems = 2;
        private const int EspTargetWorld = 3;

        private static readonly string[] espTargetNames = { "Monsters", "Players", "Items", "World" };
        private static readonly int[] espTargetIcons =
        {
            NavIcons.Enemies, NavIcons.Players, NavIcons.Collectors, NavIcons.Level
        };

        private int espTarget = EspTargetMonsters;
        private float espTargetDirection = 1f;

        // Opacity of the block being drawn. Every control of this tab multiplies its
        // colours by it, which gives fades and "master is off" dimming in one place.
        private float espUiAlpha = 1f;

        // ============================================================
        // LAYOUT
        // ============================================================

        private const float EspBarTop = 57f;
        private const float EspBarHeight = 40f;
        private const float EspBlockGap = 12f;
        private const float EspStatusHeight = 28f;
        private const float EspStatusGap = 8f;
        private const float EspPanelMinHeight = 352f;
        private const float EspPanelPadX = 22f;
        private const float EspPanelPadY = 16f;
        private const float EspMasterRowHeight = 24f;
        private const float EspRowHeight = 26f;
        private const float EspLabelColumn = 88f;
        private const float EspValueColumn = 50f;
        private const float EspStageFooter = 36f;
        private const float EspSettingsGap = 10f;

        // Title height of a DrawCard card; also used by WorldVisuals.cs.
        private const float EspCardHeaderHeight = 36f;

        // Space around the page inside the window (same as contentArea in MainWindow).
        private const float EspWindowChrome = 72f;

        // Tween kinds used only on this tab; the shared kinds end at 9 (+100 for schemes).
        private const int KindEspValue = 40;
        private const int KindEspPreview = 41;

        // ============================================================
        // PREVIEW SCENE
        // ============================================================

        private const float EspPreviewNearDistance = 9f;
        private const float EspPreviewFarDistance = 18f;
        private const float EspPreviewItemDistance = 11f;

        // Same colours as the in-game label overlays.
        private static readonly Color espPreviewMonsterText = new Color(0.80f, 0.52f, 0.98f, 0.94f);
        private static readonly Color espPreviewPlayerText = new Color(0.72f, 0.84f, 0.90f, 0.94f);
        private static readonly Color espPreviewItemText = new Color(0.82f, 0.76f, 0.60f, 0.93f);
        private static readonly Color espPreviewBody = new Color(0.50f, 0.50f, 0.55f, 1f);

        // ============================================================
        // STYLES
        // ============================================================

        private GUIStyle espTitleStyle;
        private GUIStyle espTextStyle;
        private GUIStyle espSmallStyle;
        private GUIStyle espValueStyle;
        private GUIStyle espChipStyle;
        private readonly Dictionary<string, float> espChipWidths =
            new Dictionary<string, float>(8, StringComparer.Ordinal);

        private void EnsureEspTabStyles()
        {
            if (espTitleStyle != null)
                return;

            espTextStyle = CreateEspTextStyle(12, FontStyle.Normal, TextAnchor.MiddleLeft);
            espTitleStyle = CreateEspTextStyle(13, FontStyle.Bold, TextAnchor.MiddleLeft);
            espSmallStyle = CreateEspTextStyle(11, FontStyle.Normal, TextAnchor.MiddleLeft);
            espValueStyle = CreateEspTextStyle(12, FontStyle.Normal, TextAnchor.MiddleRight);
            espChipStyle = CreateEspTextStyle(12, FontStyle.Normal, TextAnchor.MiddleCenter);
            espChipWidths.Clear();
        }

        // White text: the colour always comes from GUI.color, so it follows the theme.
        private static GUIStyle CreateEspTextStyle(int size, FontStyle weight, TextAnchor anchor)
        {
            GUIStyle style = new GUIStyle(GUI.skin.label)
            {
                fontSize = size,
                fontStyle = weight,
                alignment = anchor,
                wordWrap = false,
                richText = false,
                clipping = TextClipping.Overflow,
                padding = new RectOffset(0, 0, 0, 0),
                margin = new RectOffset(0, 0, 0, 0)
            };
            style.normal.textColor = Color.white;
            style.hover.textColor = Color.white;
            style.active.textColor = Color.white;
            style.focused.textColor = Color.white;
            return style;
        }

        // ============================================================
        // PAGE
        // ============================================================

        private float GetEspTabContentHeight()
        {
            float minimum = EspBarTop + EspBarHeight + EspBlockGap +
                            EspPanelMinHeight + EspStatusGap + EspStatusHeight;
            return Mathf.Max(minimum, mainWindowRect.height - EspWindowChrome);
        }

        private void DrawEspTab(Rect area)
        {
            EnsureEspTabStyles();
            EnsureRailResources();

            Color previousColor = GUI.color;
            espUiAlpha = previousColor.a;

            DrawPageHeader(area, "ESP", "Labels, chams and world markers.");

            DrawEspTargetBar(new Rect(area.x, area.y + EspBarTop, area.width, EspBarHeight));

            float top = area.y + EspBarTop + EspBarHeight + EspBlockGap;
            float statusTop = area.yMax - EspStatusHeight;
            float panelHeight = statusTop - EspStatusGap - top;

            float previewWidth = Mathf.Floor(Mathf.Clamp(area.width * 0.39f, 220f, 352f));
            Rect preview = new Rect(area.x, top, previewWidth, panelHeight);
            Rect settings = new Rect(
                preview.xMax + EspBlockGap, top,
                area.width - previewWidth - EspBlockGap, panelHeight);

            float baseAlpha = espUiAlpha;
            float transition = Anim.LocalTransitionEase(0.24f);

            DrawEspSurface(preview);
            DrawEspStage(preview, transition);
            DrawEspSwitch(
                new Rect(preview.x + 14f, preview.yMax - EspStageFooter + 1f, preview.width - 28f, EspStageFooter - 2f),
                "Distance opacity", "ESP Distance Opacity", ref espDistanceFadeEnabled, false);

            DrawEspSurface(settings);

            // The group keeps control rects constant while the content slides, so the
            // hover and value tweens (keyed by rect) are not recreated every frame.
            espUiAlpha = baseAlpha * transition;
            GUI.BeginGroup(new Rect(
                settings.x + espTargetDirection * (1f - transition) * 10f,
                settings.y, settings.width, settings.height));
            try
            {
                Rect viewport = new Rect(
                    EspPanelPadX, EspPanelPadY,
                    settings.width - EspPanelPadX * 2f,
                    settings.height - EspPanelPadY * 2f);
                float contentHeight = GetEspSettingsContentHeight(espTarget, viewport.height);
                bool needsScroll = contentHeight > viewport.height + 1f;
                float contentWidth = Mathf.Max(
                    1f, viewport.width - (needsScroll ? 12f : 0f));

                // The preview stays fixed while the taller Design card scrolls.
                // This avoids making the whole ESP page (and its live stage) grow.
                Rect prevEspHostClip = SetHostBadgeClip(viewport);
                UIThemeStyleRender.BeginRectScrollView(
                    viewport, ref espSettingsScroll,
                    new Rect(0f, 0f, contentWidth, contentHeight),
                    false, needsScroll, true);
                try
                {
                    Rect inner = new Rect(0f, 0f, contentWidth, contentHeight);
                    switch (espTarget)
                    {
                        case EspTargetMonsters: DrawEspMonsterSettings(inner); break;
                        case EspTargetPlayers: DrawEspPlayerSettings(inner); break;
                        case EspTargetItems: DrawEspItemSettings(inner); break;
                        default: DrawEspWorldSettings(inner); break;
                    }
                }
                finally
                {
                    UIThemeStyleRender.EndRectScrollView();
                    hostBadgeClip = prevEspHostClip;
                }
            }
            finally
            {
                GUI.EndGroup();
                espUiAlpha = baseAlpha;
            }

            GUI.color = previousColor;
            DrawStatus(area, statusTop - area.y);
            GUI.color = previousColor;
        }

        private void SelectEspTarget(int target)
        {
            if (espTarget == target)
                return;

            espTargetDirection = target > espTarget ? 1f : -1f;
            espTarget = target;
            espSettingsScroll = Vector2.zero;
            espDesignPreviewLayoutValid = false;
            CancelEspDesignPreviewDrag();
            Anim.RestartLocalTransition();
        }

        private void DrawEspTargetBar(Rect bar)
        {
            DrawEspSurface(bar);

            Event e = Event.current;
            const float inset = 4f;
            const float gap = 4f;
            const float iconSize = 18f;
            float width = (bar.width - inset * 2f - gap * (espTargetNames.Length - 1)) / espTargetNames.Length;

            for (int i = 0; i < espTargetNames.Length; i++)
            {
                Rect cell = new Rect(
                    bar.x + inset + i * (width + gap), bar.y + inset, width, bar.height - inset * 2f);
                bool hover = cell.Contains(e.mousePosition);

                if (e.type == EventType.MouseDown && e.button == 0 && hover)
                {
                    e.Use();
                    SelectEspTarget(i);
                }

                if (e.type != EventType.Repaint)
                    continue;

                string name = espTargetNames[i];
                float hovered = Anim.HoverProgress(cell, name, hover, Anim.KindButtonHover);
                float selected = Anim.EaseOutCubic(
                    Anim.ValueProgress(cell, name, espTarget == i, KindEspValue, 0.12f));

                DrawEspFill(cell, EspGlass(0.055f * hovered * (1f - selected) + 0.15f * selected));

                float textWidth = EspTextWidth(name);
                float x = Mathf.Round(cell.x + (cell.width - iconSize - 8f - textWidth) * 0.5f);
                GUI.color = EspTint(Color.Lerp(
                    UIThemeStyleRender.TextMuted, UIThemeStyleRender.TextHeader,
                    Mathf.Max(hovered * 0.8f, selected)));
                NavIcons.Draw(
                    new Rect(x, Mathf.Round(cell.center.y - iconSize * 0.5f), iconSize, iconSize),
                    espTargetIcons[i]);
                GUI.Label(
                    new Rect(x + iconSize + 8f, cell.y, textWidth + 2f, cell.height), name, espTextStyle);
            }
        }

        // ============================================================
        // SETTINGS PANELS
        // ============================================================

        // A fixed rhythm keeps the scroll content height deterministic. The
        // settings viewport, rather than the whole page, owns overflow.
        private static float EspRowGap(float innerHeight)
        {
            return EspSettingsGap;
        }

        private static float GetEspSettingsContentHeight(int target, float viewportHeight)
        {
            const float gap = EspSettingsGap;
            float chamsHeight = gap * 3f + EspMasterRowHeight + gap +
                                EspMasterRowHeight + (gap + EspRowHeight) * 2f;
            float monsterHeight = EspMasterRowHeight + (gap + EspRowHeight) * 3f +
                                  chamsHeight + GetEspDesignBlockHeight();
            float playerHeight = EspMasterRowHeight + (gap + EspRowHeight) * 2f +
                                 chamsHeight + GetEspDesignBlockHeight();
            float itemHeight = EspMasterRowHeight + (gap + EspRowHeight) * 5f + chamsHeight +
                               GetEspDesignBlockHeight();

            float required;
            switch (target)
            {
                case EspTargetMonsters: required = monsterHeight; break;
                case EspTargetPlayers: required = playerHeight; break;
                case EspTargetItems: required = itemHeight; break;
                default: return Mathf.Max(1f, viewportHeight);
            }

            return Mathf.Max(viewportHeight, required + 4f);
        }

        private void DrawEspMonsterSettings(Rect inner)
        {
            float gap = EspRowGap(inner.height);
            float y = inner.y;

            DrawEspMaster(inner, ref y, "Labels", "Monster Labels", ref espMonsters);
            float restore = BeginEspDependent(espMonsters, "Monster Labels");

            float x = BeginEspChipRow(inner, ref y, gap, "Show");
            DrawEspChip(ref x, y, "Name", "Monster Name", ref espShowName);
            DrawEspChip(ref x, y, "Distance", "Monster Distance", ref espShowDistance);
            DrawEspChip(ref x, y, "Lines", "Monster Snaplines", ref espMonsterSnaplines);
            y += EspRowHeight;

            x = BeginEspChipRow(inner, ref y, gap, "Overlay");
            DrawEspChip(ref x, y, "Box", "Monster Box", ref espMonsterBox);
            DrawEspChip(ref x, y, "Ring", "Monster Ring", ref espMonsterRing);
            DrawEspChip(ref x, y, "Health", "Monster Health", ref espMonsterHealth);
            y += EspRowHeight;

            DrawEspSlider(inner, ref y, gap, "Range", "monster.range", ref espMaxDistance, 25f, 300f, 1f, "0m");
            espUiAlpha = restore;

            float afterChams = DrawEspChamsSettings(
                inner, y, gap, "Chams", "Monster Chams", ref monsterChams,
                ref monsterChamsShowVisible, ref monsterChamsOpacity, ref monsterChamsMaxDistance);
            DrawEspDesignSettings(inner, afterChams, gap, EspTargetMonsters);
        }

        private void DrawEspPlayerSettings(Rect inner)
        {
            float gap = EspRowGap(inner.height);
            float y = inner.y;

            DrawEspMaster(inner, ref y, "Labels", "Show Players Through Walls", ref espPlayers);
            float restore = BeginEspDependent(espPlayers, "Show Players Through Walls");

            float x = BeginEspChipRow(inner, ref y, gap, "Show");
            DrawEspChip(ref x, y, "Name", "Player Name", ref espPlayerShowName);
            DrawEspChip(ref x, y, "Distance", "Player Distance", ref espPlayerShowDistance);
            DrawEspChip(ref x, y, "Lines", "Player Snaplines", ref espPlayerSnaplines);
            y += EspRowHeight;

            x = BeginEspChipRow(inner, ref y, gap, "Overlay");
            DrawEspChip(ref x, y, "Box", "Player Box", ref espPlayerShowBox);
            DrawEspChip(ref x, y, "Ring", "Player Ring", ref espPlayerRing);
            DrawEspChip(ref x, y, "Health", "Player Health", ref espPlayerHealth);
            y += EspRowHeight;
            espUiAlpha = restore;

            float afterChams = DrawEspChamsSettings(
                inner, y, gap, "Chams", "Player Chams", ref playerChams,
                ref playerChamsShowVisible, ref playerChamsOpacity, ref playerChamsMaxDistance);
            DrawEspDesignSettings(inner, afterChams, gap, EspTargetPlayers);
        }

        private void DrawEspItemSettings(Rect inner)
        {
            float gap = EspRowGap(inner.height);
            float y = inner.y;

            DrawEspMaster(inner, ref y, "Labels", "Item Labels", ref espItems);
            float restore = BeginEspDependent(espItems, "Item Labels");

            float x = BeginEspChipRow(inner, ref y, gap, "Show");
            DrawEspChip(ref x, y, "Name", "Item Name", ref espItemShowName);
            DrawEspChip(ref x, y, "Value", "Item Value", ref espItemShowValue);
            DrawEspChip(ref x, y, "Distance", "Item Distance", ref espItemShowDistance);
            y += EspRowHeight;

            x = BeginEspChipRow(inner, ref y, gap, "Categories");
            DrawEspChip(ref x, y, "Regular", "Regular Items", ref espItemShowRegular);
            DrawEspChip(ref x, y, "Valuables", "Valuables", ref espItemShowValuables);
            y += EspRowHeight;

            DrawEspSlider(inner, ref y, gap, "Range", "item.range", ref espItemMaxDistance, 10f, 60f, 1f, "0m");

            float maxLabels = espItemMaxLabels;
            DrawEspSlider(inner, ref y, gap, "Max labels", "item.max", ref maxLabels, 10f, 80f, 1f, "0");
            espItemMaxLabels = Mathf.RoundToInt(maxLabels);

            // The 3D ground ring belongs to the item-labels master like every other
            // chip of this tab: it is dimmed while "Labels" is off and only shows
            // up (in the preview and in the world) when the master switch is on.
            x = BeginEspChipRow(inner, ref y, gap, "Ground");
            DrawEspChip(ref x, y, "3D Ring", "Item 3D Ring", ref espItemRing);
            DrawEspChip(ref x, y, "Lines", "Item Snaplines", ref espItemSnaplines);
            y += EspRowHeight;
            espUiAlpha = restore;

            // Valuable chams are restricted to ValuableDirector's valuableList, rather
            // than every physics-tagged prop.
            float afterChams = DrawEspChamsSettings(
                inner, y, gap, "Valuable chams", "Valuable Chams", ref itemChams,
                ref itemChamsShowVisible, ref itemChamsOpacity, ref itemChamsMaxDistance);
            DrawEspDesignSettings(inner, afterChams, gap, EspTargetItems);
        }

        private float DrawEspChamsSettings(
            Rect inner,
            float y,
            float gap,
            string title,
            string statusName,
            ref bool enabled,
            ref bool showVisible,
            ref float opacity,
            ref float maxDistance)
        {
            y += gap * 1.5f;
            if (Event.current.type == EventType.Repaint)
                DrawEspLine(inner.x, Mathf.Round(y), inner.width);
            y += gap * 1.5f;

            DrawEspMaster(inner, ref y, title, statusName, ref enabled);
            float restore = BeginEspDependent(enabled, statusName);

            y += gap;
            DrawEspSwitch(
                new Rect(inner.x, y, inner.width, EspMasterRowHeight),
                "Show visible parts", "Show Visible Parts", ref showVisible, false);
            y += EspMasterRowHeight;

            DrawEspSlider(inner, ref y, gap, "Opacity", statusName, ref opacity, 0.10f, 1.00f, 0.01f, "0%");
            DrawEspSlider(inner, ref y, gap, "Range", statusName, ref maxDistance, 100f, 3000f, 10f, "0m");
            espUiAlpha = restore;
            return y;
        }

        private void DrawEspWorldSettings(Rect inner)
        {
            if (Event.current.type == EventType.Repaint)
            {
                GUI.color = EspTint(UIThemeStyleRender.TextHeader);
                GUI.Label(new Rect(inner.x, inner.y, inner.width, 20f), Loc.T("World markers"), espTitleStyle);
                GUI.color = EspTint(UIThemeStyleRender.TextMuted);
                GUI.Label(new Rect(inner.x, inner.y + 20f, inner.width, 18f), Loc.T("Icons shown through walls."), espSmallStyle);
            }

            const float listTop = 46f;
            float rowHeight = Mathf.Floor(Mathf.Clamp((inner.height - listTop) / 5f, 44f, 58f));
            Rect row = new Rect(inner.x, inner.y + listTop, inner.width, rowHeight);

            if (DrawEspWorldRow(row, EspWorldIcons.Truck, "Truck", "Truck Through Walls",
                    ref espTruck, "Teleport", 88f, true))
                TeleportToTruck();

            row.y += rowHeight;
            if (DrawEspWorldRow(row, EspWorldIcons.Collector, "Collectors", "Collection Points Through Walls",
                    ref espExtractionPoints, "Teleport to next", 126f, true))
                TeleportToNextExtractionPoint();

            row.y += rowHeight;
            DrawEspWorldRow(row, EspWorldIcons.Cosmetic, "Cosmetic boxes", "Cosmetic Box Labels",
                ref espCosmeticBoxes, null, 0f, true);

            row.y += rowHeight;
            float keycardToMeSlotW = HostSlotWidth(64f);
            if (DrawEspWorldRow(row, EspWorldIcons.Keycard, "Shop keycard", "Shop Keycard Through Walls",
                    ref espShopKeycard, "To me", keycardToMeSlotW, true, true))
                TeleportKeycardToMe();

            // Spawn sits left of "To me" (the row helper owns only the right button).
            float keycardSpawnSlotW = HostSlotWidth(58f);
            Rect spawnCardButton = HostSlot(new Rect(
                row.xMax - 46f - keycardToMeSlotW - 2f - keycardSpawnSlotW - 4f,
                Mathf.Round(row.center.y - 13f), keycardSpawnSlotW, 26f));
            if (DrawActionButton(spawnCardButton, "Spawn", UIThemeStyleRender.Accent))
                ForceSpawnKeycard();
            DrawCollectorHostBadge(spawnCardButton);

            row.y += rowHeight;
            DrawEspWorldRow(row, EspWorldIcons.Skull, "Dead heads", "Dead Heads Through Walls",
                ref espDeadHeads, null, 0f, false);
        }

        // Icon, name, optional teleport button and the marker switch. Returns true when
        // the button was pressed.
        private bool DrawEspWorldRow(
            Rect row,
            Texture2D icon,
            string label,
            string statusName,
            ref bool value,
            string action,
            float actionWidth,
            bool divider,
            bool actionHostOnly = false)
        {
            const float iconSize = 28f;
            const float switchWidth = 46f;
            bool pressed = false;

            if (action != null)
            {
                Rect actionRect = new Rect(
                    row.xMax - switchWidth - actionWidth - 2f,
                    Mathf.Round(row.center.y - 13f), actionWidth, 26f);
                if (actionHostOnly)
                    actionRect = HostSlot(actionRect);

                pressed = DrawActionButton(
                    actionRect,
                    action,
                    UIThemeStyleRender.Accent);

                if (actionHostOnly)
                    DrawCollectorHostBadge(actionRect);
            }

            // Without a button the whole row toggles the marker; with one, the switch
            // area starts after the button so the two targets never overlap.
            Rect hit = action == null
                ? row
                : new Rect(row.xMax - switchWidth, row.y, switchWidth, row.height);
            bool hover = HandleEspSwitchInput(hit, statusName, ref value);

            if (Event.current.type == EventType.Repaint)
            {
                float hovered = Anim.HoverProgress(row, statusName, hover, Anim.KindToggleHover);
                float on = Anim.ValueProgress(row, statusName, value, KindEspValue);

                GUI.color = EspTint(new Color(1f, 1f, 1f, Mathf.Lerp(0.55f, 1f, on)));
                GUI.DrawTexture(
                    new Rect(row.x, Mathf.Round(row.center.y - iconSize * 0.5f), iconSize, iconSize),
                    icon, ScaleMode.ScaleToFit, true);

                GUI.color = EspTint(Color.Lerp(
                    UIThemeStyleRender.TextMuted, UIThemeStyleRender.TextHeader, Mathf.Max(on, hovered)));
                GUI.Label(
                    new Rect(row.x + iconSize + 12f, row.y, 120f, row.height), label, espTextStyle);

                DrawEspSwitchTrack(row.xMax - 34f, row.center.y, on);

                if (divider)
                    DrawEspLine(row.x, row.yMax - 1f, row.width);
            }

            return pressed;
        }

        // ============================================================
        // CONTROLS
        // ============================================================

        private Color EspTint(Color color)
        {
            color.a *= espUiAlpha;
            return color;
        }

        private static Color EspGlass(float alpha)
        {
            return GlassColor(alpha);
        }

        private float EspTextWidth(string text)
        {
            float width;
            if (!espChipWidths.TryGetValue(text, out width))
            {
                width = Mathf.Ceil(espTextStyle.CalcSize(new GUIContent(text)).x);
                espChipWidths[text] = width;
            }

            return width;
        }

        // Card surface without the title that DrawCard adds.
        private void DrawEspSurface(Rect rect)
        {
            if (Event.current.type != EventType.Repaint)
                return;

            GUI.color = EspTint(new Color(1f, 1f, 1f, Mathf.Clamp01(menuOpacity / 0.96f)));
            DrawRoundedSurface(rect, panelBackground);
            GUI.color = EspTint(new Color(1f, 1f, 1f, 0.045f));
            DrawRoundedSurface(rect, surfaceRingCard);
        }

        private void DrawEspFill(Rect rect, Color color)
        {
            if (color.a <= 0.002f)
                return;

            GUI.color = EspTint(color);
            DrawRoundedSurface(rect, surfaceFillControl);
        }

        private void DrawEspLine(float x, float y, float width)
        {
            GUI.color = EspTint(EspGlass(0.09f));
            GUI.DrawTexture(new Rect(x, y, width, 1f), Texture2D.whiteTexture, ScaleMode.StretchToFill, true);
        }

        // Dims everything drawn until espUiAlpha is restored to the returned value.
        // The controls stay usable, so a feature can be set up before it is enabled.
        private float BeginEspDependent(bool enabled, string key)
        {
            float restore = espUiAlpha;
            float on = Anim.ValueProgress(new Rect(0f, 0f, 1f, 1f), key, enabled, KindEspValue + 100);
            espUiAlpha = restore * Mathf.Lerp(0.42f, 1f, on);
            return restore;
        }

        private void DrawEspMaster(Rect inner, ref float y, string label, string statusName, ref bool value)
        {
            DrawEspSwitch(
                new Rect(inner.x, y, inner.width, EspMasterRowHeight), label, statusName, ref value, true);
            y += EspMasterRowHeight;
        }

        private bool HandleEspSwitchInput(Rect rect, string statusName, ref bool value)
        {
            Event e = Event.current;
            bool hover = rect.Contains(e.mousePosition);

            if (e.type == EventType.MouseDown && e.button == 0 && hover)
            {
                e.Use();
                value = !value;
                ApplyToggleEffects(statusName, value);
            }

            return hover;
        }

        // Label on the left, switch on the right; the whole row is clickable.
        private void DrawEspSwitch(Rect row, string label, string statusName, ref bool value, bool master)
        {
            bool hover = HandleEspSwitchInput(row, statusName, ref value);
            if (Event.current.type != EventType.Repaint)
                return;

            float hovered = Anim.HoverProgress(row, statusName, hover, Anim.KindToggleHover);
            float on = Anim.ValueProgress(row, statusName, value, KindEspValue);

            GUI.color = EspTint(master
                ? UIThemeStyleRender.TextHeader
                : Color.Lerp(
                    UIThemeStyleRender.TextMuted, UIThemeStyleRender.TextHeader, Mathf.Max(on, hovered)));
            GUI.Label(
                new Rect(row.x, row.y, row.width - 44f, row.height),
                Loc.T(label), master ? espTitleStyle : espTextStyle);

            DrawEspSwitchTrack(row.xMax - 34f, row.center.y, on);
        }

        // Same textures and geometry as DrawModernToggleButton, without its plate.
        private void DrawEspSwitchTrack(float x, float centerY, float on)
        {
            Rect track = new Rect(Mathf.Round(x), Mathf.Round(centerY - 7f), 34f, 14f);

            GUI.color = EspTint(Color.white);
            UIThemeStyleRender.DrawNineSlice(track, toggleTrackOffBackground, 7);
            if (on > 0.001f)
            {
                GUI.color = EspTint(new Color(1f, 1f, 1f, on));
                UIThemeStyleRender.DrawNineSlice(track, toggleTrackOnBackground, 7);
            }

            Rect knob = new Rect(
                Mathf.Lerp(track.x + 1f, track.xMax - 13f, on), track.y + 1f, 12f, 12f);
            GUI.color = EspTint(new Color(1f, 1f, 1f, 1f - on));
            GUI.DrawTexture(knob, toggleThumbBackground, ScaleMode.StretchToFill, true);
            if (on > 0.001f)
            {
                GUI.color = EspTint(new Color(1f, 1f, 1f, on));
                GUI.DrawTexture(knob, toggleThumbOnBackground, ScaleMode.StretchToFill, true);
            }
        }

        // Draws the caption of a chip row and returns the x of its first chip.
        private float BeginEspChipRow(Rect inner, ref float y, float gap, string caption)
        {
            y += gap;
            if (Event.current.type == EventType.Repaint)
            {
                GUI.color = EspTint(UIThemeStyleRender.TextMuted);
                GUI.Label(new Rect(inner.x, y, EspLabelColumn, EspRowHeight), Loc.T(caption), espTextStyle);
            }

            return inner.x + EspLabelColumn;
        }

        private void DrawEspChip(ref float x, float y, string label, string statusName, ref bool value)
        {
            Rect rect = new Rect(x, y, EspTextWidth(Loc.T(label)) + 22f, EspRowHeight);
            x = rect.xMax + 6f;

            bool hover = HandleEspSwitchInput(rect, statusName, ref value);
            if (Event.current.type != EventType.Repaint)
                return;

            float hovered = Anim.HoverProgress(rect, statusName, hover, Anim.KindToggleHover);
            float on = Anim.ValueProgress(rect, statusName, value, KindEspValue, 0.10f);
            Color accent = UIThemeStyleRender.Accent;

            DrawEspFill(rect, EspGlass(0.16f * on + 0.06f * hovered));

            Color ring = Color.Lerp(EspGlass(0.14f), new Color(accent.r, accent.g, accent.b, 0.60f), on);
            GUI.color = EspTint(ring);
            DrawRoundedSurface(rect, surfaceRingControl);

            GUI.color = EspTint(Color.Lerp(
                UIThemeStyleRender.TextMuted, UIThemeStyleRender.TextHeader, Mathf.Max(on, hovered)));
            GUI.Label(rect, Loc.T(label), espChipStyle);
        }

        // Caption, track with a filled part and the current value. Pressing anywhere on
        // the track jumps there and starts dragging.
        private void DrawEspSlider(
            Rect inner,
            ref float y,
            float gap,
            string label,
            string key,
            ref float value,
            float min,
            float max,
            float step,
            string format)
        {
            y += gap;
            Rect row = new Rect(inner.x, y, inner.width, EspRowHeight);
            y += EspRowHeight;

            const float thumbSize = 16f;
            Rect hit = new Rect(
                row.x + EspLabelColumn, row.y,
                Mathf.Max(thumbSize * 2f, row.width - EspLabelColumn - EspValueColumn - 10f), row.height);
            float travelStart = hit.x + thumbSize * 0.5f;
            float travel = hit.width - thumbSize;

            Event e = Event.current;
            int id = GUIUtility.GetControlID(FocusType.Passive, hit);
            bool hover = hit.Contains(e.mousePosition);
            bool drag = false;

            switch (e.GetTypeForControl(id))
            {
                case EventType.MouseDown:
                    if (hover && e.button == 0)
                    {
                        GUIUtility.hotControl = id;
                        drag = true;
                    }
                    break;

                case EventType.MouseDrag:
                    drag = GUIUtility.hotControl == id;
                    break;

                case EventType.MouseUp:
                    if (GUIUtility.hotControl == id)
                    {
                        GUIUtility.hotControl = 0;
                        e.Use();
                    }
                    break;
            }

            if (drag)
            {
                float t = Mathf.Clamp01((e.mousePosition.x - travelStart) / travel);
                value = Mathf.Clamp(Mathf.Round(Mathf.Lerp(min, max, t) / step) * step, min, max);
                e.Use();
            }

            if (e.type != EventType.Repaint)
                return;

            bool held = GUIUtility.hotControl == id;
            float active = Anim.HoverProgress(hit, key, hover || held, Anim.KindButtonHover);
            float position = Mathf.Clamp01((value - min) / (max - min));
            float thumbX = travelStart + travel * position;
            float trackY = Mathf.Round(row.center.y - 2f);
            Color accent = UIThemeStyleRender.Accent;

            GUI.color = EspTint(Color.Lerp(
                UIThemeStyleRender.TextMuted, UIThemeStyleRender.TextHeader, active * 0.7f));
            GUI.Label(new Rect(row.x, row.y, EspLabelColumn, row.height), Loc.T(label), espTextStyle);

            // Leave a small ring of the card around the thumb, so the track never shows
            // through it when the row is dimmed.
            const float clearance = 9f;
            DrawEspTrack(hit.x, thumbX - clearance, trackY, new Color(accent.r, accent.g, accent.b, 0.85f));
            DrawEspTrack(thumbX + clearance, hit.xMax, trackY, EspGlass(Mathf.Lerp(0.17f, 0.24f, active)));

            Texture2D thumb = held ? sliderThumbActive : hover ? sliderThumbHover : sliderThumb;
            GUI.color = EspTint(Color.white);
            GUI.DrawTexture(
                new Rect(thumbX - thumbSize * 0.5f, trackY + 2f - thumbSize * 0.5f, thumbSize, thumbSize),
                thumb, ScaleMode.StretchToFill, true);

            GUI.color = EspTint(UIThemeStyleRender.TextHeader);
            GUI.Label(
                new Rect(row.xMax - EspValueColumn, row.y, EspValueColumn, row.height),
                value.ToString(format, CultureInfo.InvariantCulture), espValueStyle);
        }

        private void DrawEspTrack(float from, float to, float y, Color color)
        {
            if (to - from < 4f)
                return;

            GUI.color = EspTint(color);
            UIThemeStyleRender.DrawNineSlice(
                new Rect(from, y, to - from, 4f), EspPreviewArt.Track, 2, 2, 2, 2);
        }

        // ============================================================
        // LIVE PREVIEW
        // ============================================================

        // Maps scene units to stage pixels (cover fit, see EspPreviewArt.BakeBackdrop).
        private struct EspStageTransform
        {
            private readonly float scale;
            private readonly float x;
            private readonly float y;

            internal EspStageTransform(float width, float height)
            {
                scale = Mathf.Max(width / EspPreviewArt.SceneWidth, height / EspPreviewArt.SceneHeight);
                x = (width - EspPreviewArt.SceneWidth * scale) * 0.5f;
                y = (height - EspPreviewArt.SceneHeight * scale) * 0.5f;
            }

            internal Vector2 Point(float sceneX, float sceneY)
            {
                return new Vector2(x + sceneX * scale, y + sceneY * scale);
            }

            internal Rect Area(float sceneX, float sceneY, float width, float height)
            {
                return new Rect(x + sceneX * scale, y + sceneY * scale, width * scale, height * scale);
            }
        }

        private void DrawEspStage(Rect card, float transition)
        {
            Rect stage = new Rect(
                card.x + 1f, card.y + 1f,
                Mathf.Floor(card.width - 2f), Mathf.Floor(card.height - 1f - EspStageFooter));

            // IMGUI sends input separately from Repaint. Handle the preview in
            // its own stage group so dragging does not depend on a repaint event.
            if (Event.current.type != EventType.Repaint)
            {
                if (espTarget == EspTargetMonsters || espTarget == EspTargetPlayers ||
                    espTarget == EspTargetItems)
                {
                    GUI.BeginGroup(stage);
                    try { HandleEspDesignPreviewInput(stage); }
                    finally { GUI.EndGroup(); }
                }
                return;
            }

            float baseAlpha = espUiAlpha;
            bool world = espTarget == EspTargetWorld;

            GUI.BeginGroup(stage);
            try
            {
                GUI.color = EspTint(Color.white);
                GUI.DrawTexture(
                    new Rect(0f, 0f, stage.width, stage.height),
                    EspPreviewArt.Backdrop((int)stage.width, (int)stage.height, world),
                    ScaleMode.StretchToFill, true);

                espUiAlpha = baseAlpha * transition;
                EspStageTransform map = new EspStageTransform(stage.width, stage.height);
                BeginEspDesignPreviewLayout(espTarget, stage);

                switch (espTarget)
                {
                    case EspTargetMonsters: DrawEspMonsterPreview(map, stage); break;
                    case EspTargetPlayers: DrawEspPlayerPreview(map, stage); break;
                    case EspTargetItems: DrawEspItemPreview(map, stage); break;
                    default: DrawEspWorldPreview(map, stage); break;
                }
            }
            finally
            {
                GUI.EndGroup();
                espUiAlpha = baseAlpha;
            }

            DrawEspLine(stage.x, stage.yMax, stage.width);
        }

        // 0..1 fade of one preview element, driven by its settings.
        private static float EspPreviewFade(string key, bool visible)
        {
            return Anim.ValueProgress(new Rect(0f, 0f, 1f, 1f), key, visible, KindEspPreview, 0.09f);
        }

        private void DrawEspMonsterPreview(EspStageTransform map, Rect stage)
        {
            // Snapline first, so the figure, box and labels sit on top of it.
            // Like every other monster feature it only appears while the
            // "Labels" master switch is on - exactly as in game.
            float lineFade = EspPreviewFade("monster.lines", espMonsters && espMonsterSnaplines);
            if (lineFade > 0.002f)
            {
                Color snapColor = GetEspDesignColor(EspTargetMonsters);
                snapColor.a = lineFade;
                DrawEspSnapline(
                    new Vector2(stage.width * 0.5f, stage.height + 2f),
                    map.Point(160f, 214f),
                    ApplyEspDistanceFade(snapColor, EspPreviewFarDistance));
            }

            DrawEspFigure(
                map, EspPreviewArt.Monster,
                EspPreviewFade("monster.chams", monsterChams),
                EspPreviewFade("monster.visible", monsterChams && monsterChamsShowVisible),
                monsterChamsOpacity, monsterChamsHiddenColor, monsterChamsVisibleColor);

            // Mirror of the three overlay visuals, fitted to the preview
            // figure exactly like the real overlay fits them to the model.
            Rect figure = EspPreviewArt.FigureBounds(EspPreviewArt.Monster);
            Rect figureRect = map.Area(figure.x, figure.y, figure.width, figure.height);
            figureRect = new Rect(
                Mathf.Round(figureRect.x) - 3f, Mathf.Round(figureRect.y) - 3f,
                Mathf.Round(figureRect.width) + 6f, Mathf.Round(figureRect.height) + 6f);

            // Box, ring and health are parts of the monster overlay in game, so
            // they follow the "Labels" master here as well: flipping the chip
            // while the master is off changes nothing on the stage.
            float boxFade = EspPreviewFade("monster.box", espMonsters && espMonsterBox);
            if (boxFade > 0.002f)
            {
                Color previewBoxBracket;
                Color previewBoxEdge;
                GetEspBoxColors(EspTargetMonsters, false, out previewBoxBracket, out previewBoxEdge);
                GUI.color = EspTint(new Color(1f, 1f, 1f, boxFade));
                DrawEspScreenBox(
                    figureRect,
                    ApplyEspDistanceFade(previewBoxBracket, EspPreviewFarDistance),
                    ApplyEspDistanceFade(previewBoxEdge, EspPreviewFarDistance));
            }

            float ringFade = EspPreviewFade("monster.ring", espMonsters && espMonsterRing);
            if (ringFade > 0.002f)
            {
                // M3 preview: calm contour + a desynchronised breathing wave.
                float rx = figureRect.width * 0.62f;
                float ry = rx * 0.34f;
                float centerX = figureRect.center.x;
                float centerY = figureRect.yMax;

                Color ringColor = EspMonsterRingColor;
                ringColor.a = 0.72f * ringFade;
                DrawEspHaloRing2D(
                    new Rect(centerX - rx, centerY - ry, rx * 2f, ry * 2f),
                    ApplyEspDistanceFade(ringColor, EspPreviewFarDistance));

                float phase = Mathf.Repeat(Time.unscaledTime + 0.37f, 2f) * 0.5f;
                float waveScale = 1f + 0.28f * phase;
                float waveRx = rx * waveScale;
                float waveRy = ry * waveScale;
                Color waveColor = EspMonsterRingColor;
                waveColor.a = 0.34f * ringFade * (1f - phase) *
                              Mathf.SmoothStep(0f, 0.12f, phase);
                DrawEspHaloRing2D(
                    new Rect(centerX - waveRx, centerY - waveRy, waveRx * 2f, waveRy * 2f),
                    ApplyEspDistanceFade(waveColor, EspPreviewFarDistance));
            }

            float healthFade = EspPreviewFade("monster.health", espMonsters && espMonsterHealth);
            if (healthFade > 0.002f)
            {
                Rect track = new Rect(figureRect.xMax + 5f, figureRect.y, 3.5f, figureRect.height);
                DrawMonsterEspBar(track, EspTint(new Color(0f, 0f, 0f, 0.44f * healthFade)));

                float fill = track.height * 0.62f;
                Color fillColor = GetEspHealthBarColor(0.62f, false);
                fillColor.a *= healthFade;
                DrawMonsterEspBar(
                    new Rect(track.x, track.yMax - fill, track.width, fill),
                    EspTint(fillColor));
            }

            float labelFade = EspPreviewFade(
                "monster.design", espMonsters && (espShowName || espShowDistance));
            Color labelColor = ApplyEspDistanceFade(
                espPreviewMonsterText, EspPreviewFarDistance);
            labelColor.a *= labelFade;
            SyncEspFontSize(EspLabelFontSize);
            Rect designBounds = GetEspDesignPreviewObjectRect(EspTargetMonsters, stage);
            EspDesignLabelLayout designLayout = DrawEspDesignLabels(
                EspTargetMonsters, 0, designBounds, map.Point(161f, 101f),
                "Shadow Child", Mathf.RoundToInt(EspPreviewFarDistance),
                espMonsters && espShowName, espMonsters && espShowDistance,
                labelColor, EspPreviewFarDistance,
                new Rect(0f, 0f, stage.width, stage.height), true);
            StoreEspDesignPreviewLayout(
                EspTargetMonsters, stage, designBounds, designLayout,
                designLayout.NameRect.center, designLayout.DistanceRect.center);
        }

        private void DrawEspPlayerPreview(EspStageTransform map, Rect stage)
        {
            // Snapline first, drawn from the bottom of the stage to the head -
            // the same line as in game and, like every other player feature,
            // only while the "Labels" master switch is on.
            float lineFade = EspPreviewFade("player.lines", espPlayers && espPlayerSnaplines);
            if (lineFade > 0.002f)
            {
                Color snapColor = GetEspDesignColor(EspTargetPlayers);
                snapColor.a = lineFade;
                DrawEspSnapline(
                    new Vector2(stage.width * 0.5f, stage.height + 2f),
                    map.Point(160f, 139f),
                    ApplyEspDistanceFade(snapColor, EspPreviewFarDistance));
            }

            DrawEspFigure(
                map, EspPreviewArt.Player,
                EspPreviewFade("player.chams", playerChams),
                EspPreviewFade("player.visible", playerChams && playerChamsShowVisible),
                playerChamsOpacity, playerChamsHiddenColor, playerChamsVisibleColor);

            Rect box = map.Area(97f, 137f, 126f, 191f);
            box = new Rect(
                Mathf.Round(box.x), Mathf.Round(box.y), Mathf.Round(box.width), Mathf.Round(box.height));

            float boxFade = EspPreviewFade("player.box", espPlayers && espPlayerShowBox);
            if (boxFade > 0.002f)
            {
                Color previewBoxBracket;
                Color previewBoxEdge;
                GetEspBoxColors(EspTargetPlayers, false, out previewBoxBracket, out previewBoxEdge);
                GUI.color = EspTint(new Color(1f, 1f, 1f, boxFade));
                DrawEspScreenBox(
                    box,
                    ApplyEspDistanceFade(previewBoxBracket, EspPreviewFarDistance),
                    ApplyEspDistanceFade(previewBoxEdge, EspPreviewFarDistance));
            }

            float ringFade = EspPreviewFade("player.ring", espPlayers && espPlayerRing);
            if (ringFade > 0.002f)
            {
                // P1 preview: thin contour + outer echo at +15% radius.
                float ringRx = box.width * 0.42f;
                float ringRy = ringRx * 0.34f;
                float centerX = box.center.x;
                float centerY = box.yMax;

                Color ringColor = EspPlayerRingColor;
                ringColor.a = 0.72f * ringFade;
                DrawEspHaloRing2D(
                    new Rect(centerX - ringRx, centerY - ringRy, ringRx * 2f, ringRy * 2f),
                    ApplyEspDistanceFade(ringColor, EspPreviewFarDistance));

                Color echoColor = EspPlayerRingColor;
                echoColor.a = 0.26f * ringFade;
                float echoRx = ringRx * 1.15f;
                float echoRy = ringRy * 1.15f;
                DrawEspHaloRing2D(
                    new Rect(centerX - echoRx, centerY - echoRy, echoRx * 2f, echoRy * 2f),
                    ApplyEspDistanceFade(echoColor, EspPreviewFarDistance));
            }

            float healthFade = EspPreviewFade("player.health", espPlayers && espPlayerHealth);
            if (healthFade > 0.002f)
            {
                Rect track = new Rect(box.xMax + 5f, box.y, 3.5f, box.height);
                DrawMonsterEspBar(track, EspTint(new Color(0f, 0f, 0f, 0.44f * healthFade)));

                float fill = track.height * 0.74f;
                Color fillColor = GetEspHealthBarColor(0.74f, false);
                fillColor.a *= healthFade;
                DrawMonsterEspBar(
                    new Rect(track.x, track.yMax - fill, track.width, fill),
                    EspTint(fillColor));
            }

            float labelFade = EspPreviewFade(
                "player.design", espPlayers && (espPlayerShowName || espPlayerShowDistance));
            Color labelColor = ApplyEspDistanceFade(
                espPreviewPlayerText, EspPreviewFarDistance);
            labelColor.a *= labelFade;
            SyncEspFontSize(EspLabelFontSize);
            Rect designBounds = GetEspDesignPreviewObjectRect(EspTargetPlayers, stage);
            EspDesignLabelLayout designLayout = DrawEspDesignLabels(
                EspTargetPlayers, 0, designBounds, map.Point(160f, 139f),
                "Semibot", Mathf.RoundToInt(EspPreviewFarDistance),
                espPlayers && espPlayerShowName, espPlayers && espPlayerShowDistance,
                labelColor, EspPreviewFarDistance,
                new Rect(0f, 0f, stage.width, stage.height), true);
            StoreEspDesignPreviewLayout(
                EspTargetPlayers, stage, designBounds, designLayout,
                designLayout.NameRect.center, designLayout.DistanceRect.center);
        }

        private void DrawEspItemPreview(EspStageTransform map, Rect stage)
        {
            float itemLineFade = EspPreviewFade("item.lines", espItems && espItemSnaplines);
            if (itemLineFade > 0.002f)
            {
                Color snapColor = GetEspDesignColor(EspTargetItems);
                snapColor.a = itemLineFade;
                DrawEspSnapline(
                    new Vector2(stage.width * 0.5f, stage.height + 2f),
                    map.Point(254f, 273f),
                    ApplyEspDistanceFade(snapColor, EspPreviewItemDistance));
            }

            // Regular item: labels only, chams never apply to it.
            DrawEspShadow(map, 254f, 321f, 60f, 10f);
            GUI.color = EspTint(espPreviewBody);
            Rect bounds = EspPreviewArt.FigureBounds(EspPreviewArt.Item);
            GUI.DrawTexture(
                map.Area(bounds.x, bounds.y, bounds.width, bounds.height),
                EspPreviewArt.Figure(EspPreviewArt.Item), ScaleMode.StretchToFill, true);

            DrawEspFigure(
                map, EspPreviewArt.Valuable,
                EspPreviewFade("item.chams", itemChams),
                EspPreviewFade("item.visible", itemChams && itemChamsShowVisible),
                itemChamsOpacity, itemChamsHiddenColor, itemChamsVisibleColor);

            // 3D ring sample under the valuable: in game every item can wear
            // one of these (true world-space rings on the ground plane). The
            // ring is part of the item-labels master, so it only shows while
            // that master switch is on - same as the labels above.
            float itemRingFade = EspPreviewFade("item.ring", espItems && espItemRing);
            if (itemRingFade > 0.002f)
            {
                // I2 preview: thin contour + a 5% soft spot underneath.
                Rect valuableBounds = EspPreviewArt.FigureBounds(EspPreviewArt.Valuable);
                Rect valuableRect = map.Area(
                    valuableBounds.x, valuableBounds.y,
                    valuableBounds.width, valuableBounds.height);

                float ringRx = valuableRect.width * 0.68f;
                float ringRy = ringRx * 0.34f;
                float centerX = valuableRect.center.x;
                float centerY = valuableRect.yMax;
                Rect ringRect = new Rect(
                    centerX - ringRx, centerY - ringRy, ringRx * 2f, ringRy * 2f);

                Color spot = EspItemRingColor;
                spot.a = 0.05f * itemRingFade;
                GUI.color = EspTint(ApplyEspDistanceFade(spot, EspPreviewNearDistance));
                GUI.DrawTexture(ringRect, EspPreviewArt.Shadow, ScaleMode.StretchToFill, true);

                Color ringColor = EspItemRingColor;
                ringColor.a = 0.70f * itemRingFade;
                DrawEspHaloRing2D(
                    ringRect,
                    ApplyEspDistanceFade(ringColor, EspPreviewNearDistance));
            }

            Rect clip = new Rect(0f, 0f, stage.width, stage.height);

            // Valuable sample: name and value share the primary chip, while the
            // distance uses the same independent design chip as other targets.
            string primary = espItemShowName ? "Vase" : null;
            if (espItemShowValue)
                primary = primary == null ? "$4200" : primary + "  $4200";
            bool valuableVisible = espItems && espItemShowValuables &&
                                   (primary != null || espItemShowDistance);
            float valuable = EspPreviewFade("item.valuable", valuableVisible);
            Color valuableColor = ApplyEspDistanceFade(
                espPreviewItemText, EspPreviewNearDistance);
            valuableColor.a *= valuable;
            SyncEspFontSize(espItemFontSize);
            Rect valuableDesignBounds = GetEspDesignPreviewObjectRect(
                EspTargetItems, stage, 0);
            EspDesignLabelLayout valuableLayout = DrawEspDesignLabels(
                EspTargetItems, 0, valuableDesignBounds, map.Point(160f, 191f),
                primary, Mathf.RoundToInt(EspPreviewNearDistance),
                valuableVisible && primary != null,
                valuableVisible && espItemShowDistance,
                valuableColor, EspPreviewNearDistance, clip, true);
            StoreEspDesignPreviewLayout(
                EspTargetItems, stage, valuableDesignBounds, valuableLayout,
                valuableLayout.NameRect.center, valuableLayout.DistanceRect.center, 0);

            // Regular item sample is a separate draggable preview object. It no
            // longer uses DrawEspPreviewLabel or the old combined item plate.
            bool regularVisible = espItems && espItemShowRegular &&
                                  (espItemShowName || espItemShowDistance) &&
                                  EspPreviewItemDistance <= espItemMaxDistance;
            float regular = EspPreviewFade("item.regular", regularVisible);
            Color regularColor = ApplyEspDistanceFade(
                espPreviewItemText, EspPreviewItemDistance);
            regularColor.a *= regular;
            SyncEspFontSize(espItemFontSize);
            Rect regularDesignBounds = GetEspDesignPreviewObjectRect(
                EspTargetItems, stage, 1);
            EspDesignLabelLayout regularLayout = DrawEspDesignLabels(
                EspTargetItems, 1, regularDesignBounds, map.Point(254f, 273f),
                espItemShowName ? "Medkit" : null,
                Mathf.RoundToInt(EspPreviewItemDistance),
                regularVisible && espItemShowName,
                regularVisible && espItemShowDistance,
                regularColor, EspPreviewItemDistance, clip, true);
            StoreEspDesignPreviewLayout(
                EspTargetItems, stage, regularDesignBounds, regularLayout,
                regularLayout.NameRect.center, regularLayout.DistanceRect.center, 1);
        }

        private void DrawEspWorldPreview(EspStageTransform map, Rect stage)
        {
            DrawEspPreviewMarker(map.Point(92f, 118f), EspWorldIcons.Truck, 34f, "world.truck", espTruck);
            DrawEspPreviewMarker(map.Point(212f, 92f), EspWorldIcons.Collector, 18f, "world.collector", espExtractionPoints);
            DrawEspPreviewMarker(map.Point(104f, 246f), EspWorldIcons.Cosmetic, 12f, "world.cosmetic", espCosmeticBoxes);
            DrawEspPreviewMarker(map.Point(214f, 226f), EspWorldIcons.Skull, 25f, "world.head", espDeadHeads);
            DrawEspPreviewMarker(map.Point(66f, 330f), EspWorldIcons.Keycard, 16f, "world.keycard", espShopKeycard);

            float empty = EspPreviewFade(
                "world.empty", !espTruck && !espExtractionPoints && !espCosmeticBoxes &&
                !espShopKeycard && !espDeadHeads);
            if (empty > 0.002f)
            {
                const string hint = "All markers are off";
                float width = EspTextWidth(hint) + 24f;
                Rect plate = new Rect(
                    Mathf.Round((stage.width - width) * 0.5f), Mathf.Round(stage.height * 0.44f), width, 26f);
                DrawEspFill(plate, new Color(0f, 0f, 0f, 0.42f * empty));
                Color text = UIThemeStyleRender.TextMuted;
                GUI.color = EspTint(new Color(text.r, text.g, text.b, empty));
                GUI.Label(plate, Loc.T(hint), espChipStyle);
            }
        }

        // Lit half of the figure in the corridor, plus the chams colours on both sides
        // of the wall. The same greyscale texture is tinted for every layer.
        private void DrawEspFigure(
            EspStageTransform map,
            int kind,
            float chams,
            float visible,
            float opacity,
            Color hiddenColor,
            Color visibleColor)
        {
            Rect bounds = EspPreviewArt.FigureBounds(kind);
            DrawEspShadow(map, bounds.center.x + 8f, bounds.yMax - 5f, bounds.width * 0.95f, 15f);

            DrawEspFigureSlice(map, kind, EspPreviewArt.WallEdge, bounds.xMax, espPreviewBody);

            opacity = Mathf.Clamp01(opacity);
            if (visible > 0.002f)
            {
                visibleColor.a = opacity * visible;
                DrawEspFigureSlice(map, kind, EspPreviewArt.WallEdge, bounds.xMax, visibleColor);
            }

            if (chams > 0.002f)
            {
                hiddenColor.a = opacity * chams;
                DrawEspFigureSlice(map, kind, bounds.x, EspPreviewArt.WallEdge, hiddenColor);
            }
        }

        private void DrawEspFigureSlice(EspStageTransform map, int kind, float fromX, float toX, Color color)
        {
            Rect bounds = EspPreviewArt.FigureBounds(kind);
            float left = (fromX - bounds.x) / bounds.width;
            float right = (toX - bounds.x) / bounds.width;

            GUI.color = EspTint(color);
            GUI.DrawTextureWithTexCoords(
                map.Area(fromX, bounds.y, toX - fromX, bounds.height),
                EspPreviewArt.Figure(kind),
                new Rect(left, 0f, right - left, 1f),
                true);
        }

        // Contact shadow, cut at the wall so it only falls onto the corridor floor.
        private void DrawEspShadow(EspStageTransform map, float centerX, float centerY, float width, float height)
        {
            float from = Mathf.Max(EspPreviewArt.WallEdge, centerX - width * 0.5f);
            float to = centerX + width * 0.5f;
            float left = (from - (centerX - width * 0.5f)) / width;

            GUI.color = EspTint(new Color(0f, 0f, 0f, 0.55f));
            GUI.DrawTextureWithTexCoords(
                map.Area(from, centerY - height * 0.5f, to - from, height),
                EspPreviewArt.Shadow, new Rect(left, 0f, 1f - left, 1f), true);
        }

        private void DrawEspPreviewChip(
            Vector2 center, string text, Color color, float distance, int fontSize, float fade)
        {
            if (fade <= 0.002f || string.IsNullOrEmpty(text))
                return;

            GUI.color = EspTint(new Color(1f, 1f, 1f, fade));
            SyncEspFontSize(fontSize);
            ESPStyle.DrawChip(
                new Vector2(Mathf.Round(center.x), Mathf.Round(center.y)),
                text,
                ApplyEspDistanceFade(color, distance));
        }

        private void DrawEspPreviewLabel(
            Vector2 anchor, string text, Color color, float distance, int fontSize, float fade)
        {
            if (fade <= 0.002f || string.IsNullOrEmpty(text))
                return;

            GUI.color = EspTint(new Color(1f, 1f, 1f, fade));
            SyncEspFontSize(fontSize);
            ESPStyle.DrawStyled(
                new Vector2(Mathf.Round(anchor.x), Mathf.Round(anchor.y)),
                text, ApplyEspDistanceFade(color, distance));
        }

        private void DrawEspPreviewMarker(
            Vector2 center, Texture2D icon, float distance, string key, bool visible)
        {
            float fade = EspPreviewFade(key, visible);
            if (fade <= 0.002f)
                return;

            // Slightly larger than in game (DrawEspWorldIcon): the stage is a close-up.
            float size = Mathf.Round(Mathf.Clamp(38f - distance * 0.12f, 22f, 38f) * 1.35f);
            GUI.color = EspTint(ApplyEspDistanceFade(new Color(1f, 1f, 1f, fade), distance));
            EspWorldIcons.DrawMarker(
                icon, new Vector2(Mathf.Round(center.x), Mathf.Round(center.y)), size, distance);
        }
    }
}
