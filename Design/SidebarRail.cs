// SidebarRail.cs  -  partial class extension for MainController
//
// Collapsible navigation rail, colour-scheme switching and the shared
// surface helpers used by the redesigned menu.
//
//   * 164 px sidebar <-> 48 px icon rail, width driven by Anim.Rail().
//   * Every tab has a procedural line icon (NavIcons); the rail shows tooltips.
//   * Colour schemes (Frost / Mono / Violet) are applied between GUI events:
//     RequestScheme() queues the change, ApplyPendingTheme() rebuilds textures.
//   * DrawRoundedSurface() draws rounded textures 9-sliced, so corner radii stay
//     perfectly round at every control size (no stretched ellipses).

using System;
using System.Collections.Generic;
using UnityEngine;
using Insightware.Styles;
using RepoInsighware.Design;
using static RepoInsighware.Watermarkss;

namespace RepoInsighware
{
    public partial class MainController
    {
        // ============================================================
        // DESIGN TOKENS
        // ============================================================

        private const float SidebarExpandedWidth = 164f;
        private const float SidebarCollapsedWidth = 48f;
        private const float RailIconSize = 18f;
        private const float RailLabelX = 44f;
        private const float RadiusControl = 6f;
        private const float RadiusCard = 8f;
        private const float RadiusWindow = 10f;
        private const float SettingsInterfaceCardHeight = 276f;

        private const string RailPrefKey = "Insightware.UI.RailCollapsed";
        private const string VersionLabel = "v4.9.3";

        // ============================================================
        // STATE
        // ============================================================

        private bool railCollapsed;
        private int pendingScheme = -1;
        private int builtThemeVersion = -1;
        private float railUiAlpha = 1f;

        private string railTipText;
        private Rect railTipRect;

        private Texture2D surfaceFillControl;
        private Texture2D surfaceRingControl;
        private Texture2D surfaceRingCard;
        private Texture2D toggleThumbOnBackground;
        private Texture2D schemeDotTexture;

        private GUIStyle railLabelStyle;
        private GUIStyle railChipCenteredStyle;
        private GUIStyle railCategoryStyle;
        private GUIStyle railHintStyle;
        private GUIStyle railTipStyle;
        private readonly GUIContent railTipContent = new GUIContent();

        private readonly Dictionary<string, float> railCategoryWidths =
            new Dictionary<string, float>(8);

        // ============================================================
        // PERSISTENCE
        // ============================================================

        private void LoadRailPref()
        {
            try
            {
                railCollapsed = PlayerPrefs.GetInt(RailPrefKey, 0) != 0;
            }
            catch (Exception)
            {
                railCollapsed = false;
            }
        }

        private void SetRailCollapsed(bool collapsed)
        {
            if (railCollapsed == collapsed)
                return;

            railCollapsed = collapsed;

            try
            {
                PlayerPrefs.SetInt(RailPrefKey, collapsed ? 1 : 0);
                PlayerPrefs.Save();
            }
            catch (Exception)
            {
                // Best effort only.
            }
        }

        // ============================================================
        // THEME SWITCHING
        // ============================================================

        private void RequestScheme(int scheme)
        {
            pendingScheme = scheme;
        }

        // Called at the top of OnGUI, before any style is touched in this event.
        private void ApplyPendingTheme()
        {
            if (pendingScheme >= 0)
            {
                int scheme = pendingScheme;
                pendingScheme = -1;
                UIThemeStyleRender.SetScheme(scheme);
            }

            if (stylesInitialized && builtThemeVersion != UIThemeStyleRender.ThemeVersion)
                ReleaseThemeTextures();
        }

        // Releases everything whose colours come from the palette. Textures that do not
        // depend on the scheme (NavIcons, ESP icons) are kept.
        private void ReleaseThemeTextures()
        {
            ReleaseOwnedTexture(ref windowBackground);
            ReleaseOwnedTexture(ref panelBackground);
            ReleaseOwnedTexture(ref panelHoverBackground);
            ReleaseOwnedTexture(ref fieldBackground);
            ReleaseOwnedTexture(ref fieldFocusBackground);
            ReleaseOwnedTexture(ref buttonBackground);
            ReleaseOwnedTexture(ref buttonHoverBackground);
            ReleaseOwnedTexture(ref buttonActiveBackground);
            ReleaseOwnedTexture(ref toggleBackground);
            ReleaseOwnedTexture(ref toggleOnBackground);
            ReleaseOwnedTexture(ref toggleTrackOffBackground);
            ReleaseOwnedTexture(ref toggleTrackOnBackground);
            ReleaseOwnedTexture(ref toggleThumbBackground);
            ReleaseOwnedTexture(ref toggleThumbOnBackground);
            ReleaseOwnedTexture(ref sliderTrack);
            ReleaseOwnedTexture(ref sliderThumb);
            ReleaseOwnedTexture(ref sliderThumbHover);
            ReleaseOwnedTexture(ref sliderThumbActive);
            ReleaseOwnedTexture(ref statusBackground);
            ReleaseOwnedTexture(ref popupBackground);
            ReleaseThemeSurfaceExtras();

            // The category icons are re-created together with the other styles.
            ReleaseOwnedTexture(ref categorySelfIcon);
            ReleaseOwnedTexture(ref categoryPlayersIcon);
            ReleaseOwnedTexture(ref categoryVisualIcon);
            ReleaseOwnedTexture(ref categoryWorldIcon);
            ReleaseOwnedTexture(ref categoryMiscIcon);

            selfCardBackground = null;
            WmReleaseResources();

            // Renderer-owned textures (scrollbars, brand tile) are rebuilt from the new palette.
            UIThemeStyleRender.ClearCache();
            stylesInitialized = false;
        }

        private void ReleaseThemeSurfaceExtras()
        {
            ReleaseOwnedTexture(ref surfaceFillControl);
            ReleaseOwnedTexture(ref surfaceRingControl);
            ReleaseOwnedTexture(ref surfaceRingCard);
            ReleaseOwnedTexture(ref schemeDotTexture);
        }

        // ============================================================
        // SURFACE HELPERS
        // ============================================================

        // Blend of a surface colour toward a light colour, keeping the surface alpha.
        private static Color BlendEdge(Color fill, Color toward, float amount)
        {
            Color c = Color.Lerp(fill, toward, amount);
            c.a = fill.a;
            return c;
        }

        // Rounded texture sized so that a 9-slice cap of (width - 4) / 2 covers the corner.
        private static Texture2D CreateSurface(float radius, Color fill, Color border)
        {
            int size = Mathf.RoundToInt(radius * 2f) + 8;
            return UIThemeStyleRender.CreateRoundedTexture(
                size, size, Mathf.RoundToInt(radius), fill, border);
        }

        private static Texture2D CreateRing(float radius, Color color)
        {
            int size = Mathf.RoundToInt(radius * 2f) + 8;
            Color clear = new Color(color.r, color.g, color.b, 0f);
            return UIThemeStyleRender.CreateRoundedTexture(
                size, size, Mathf.RoundToInt(radius), clear, color);
        }

        // Draws a rounded texture 9-sliced: corners keep their pixel radius at any size.
        private static void DrawRoundedSurface(Rect rect, Texture2D texture)
        {
            UIThemeStyleRender.DrawNineSliceAuto(rect, texture);
        }
        private void EnsureRailResources()
        {
            if (surfaceFillControl == null)
                surfaceFillControl = CreateSurface(RadiusControl, Color.white, Color.white);

            if (surfaceRingControl == null)
                surfaceRingControl = CreateRing(RadiusControl, Color.white);

            if (surfaceRingCard == null)
                surfaceRingCard = CreateRing(RadiusCard, Color.white);

            if (schemeDotTexture == null)
                schemeDotTexture = UIThemeStyleRender.CreateRoundedTexture(
                    32, 32, 16, Color.white, Color.white);

            if (railLabelStyle == null)
            {
                railLabelStyle = new GUIStyle(GUI.skin.label)
                {
                    alignment = TextAnchor.MiddleLeft,
                    fontSize = 12,
                    fontStyle = FontStyle.Normal,
                    wordWrap = false,
                    clipping = TextClipping.Clip,
                    padding = new RectOffset(0, 0, 0, 0),
                    margin = new RectOffset(0, 0, 0, 0)
                };
                railLabelStyle.normal.textColor = Color.white;
            }

            if (railCategoryStyle == null)
            {
                railCategoryStyle = new GUIStyle(railLabelStyle)
                {
                    fontSize = 9,
                    fontStyle = FontStyle.Bold
                };
            }

            if (railHintStyle == null)
            {
                railHintStyle = new GUIStyle(railLabelStyle)
                {
                    alignment = TextAnchor.MiddleRight,
                    fontSize = 9
                };
            }

            if (railTipStyle == null)
            {
                railTipStyle = new GUIStyle(railLabelStyle)
                {
                    alignment = TextAnchor.MiddleCenter,
                    fontSize = 11
                };
            }
        }

        // ============================================================
        // NAVIGATION ICONS
        // ============================================================

        private int NavIconForTab(int tabId)
        {
            switch (tabId)
            {
                case TAB_SELF: return NavIcons.Self;
                case TAB_UPGRADES: return NavIcons.Upgrades;
                case TAB_MOVEMENT: return NavIcons.Movement;
                case TAB_PLAYER: return NavIcons.Players;
                case TAB_SPOOFING: return NavIcons.Spoofing;
                case TAB_LOBBY: return NavIcons.Lobby;
                case TAB_ESP: return NavIcons.Esp;
                case TAB_VISUALIZER: return NavIcons.Visualizer;
                case TAB_OVERVIEW: return NavIcons.Overview;
                case TAB_SPAWN: return NavIcons.Spawn;
                case TAB_ENEMIES: return NavIcons.Enemies;
                case TAB_ECONOMY: return NavIcons.Economy;
                case TAB_COLLECTORS: return NavIcons.Collectors;
                case TAB_LEVEL: return NavIcons.Level;
                case TAB_COSMETICS: return NavIcons.Cosmetics;
                case TAB_SETTINGS: return NavIcons.Settings;
                default: return NavIcons.Overview;
            }
        }

        // ============================================================
        // SIDEBAR
        // ============================================================

        // Draws the whole sidebar (categories, tabs, footer) and returns its current width.
        private float DrawNavigationRail(float height, float windowAlpha)
        {
            EnsureRailResources();

            railUiAlpha = Mathf.Clamp01(windowAlpha);
            railTipText = null;

            float collapse = Anim.Rail(railCollapsed);
            float labelAlpha = Mathf.Clamp01(1f - collapse * 2.4f);
            float sidebarX = 16f;
            float sidebarY = 57f;
            float sidebarW = Mathf.Lerp(SidebarExpandedWidth, SidebarCollapsedWidth, collapse);
            float y = 0f;
            string category = null;

            // Shrink the tab pitch a little on short windows instead of running over the footer.
            float sbNeed = 0f;
            string sbCat = null;
            for (int i = 0; i < sidebarTabs.Length; i++)
            {
                if (!string.Equals(sbCat, sidebarTabs[i].Category, StringComparison.Ordinal))
                {
                    sbCat = sidebarTabs[i].Category;
                    sbNeed += 19f;
                }

                sbNeed += 30f;
            }

            float sbAvail = height - 39f - sidebarY - 6f;
            float sbScale = sbNeed > sbAvail ? Mathf.Max(0.6f, sbAvail / sbNeed) : 1f;

            for (int i = 0; i < sidebarTabs.Length; i++)
            {
                TabDefinition entry = sidebarTabs[i];

                if (!string.Equals(category, entry.Category, StringComparison.Ordinal))
                {
                    category = entry.Category;
                    DrawRailCategory(
                        new Rect(sidebarX, sidebarY + y, sidebarW, 16f),
                        category,
                        collapse,
                        labelAlpha);
                    y += 19f * sbScale;
                }

                float rowHeight = 29f * sbScale;
                Rect tabRect = new Rect(sidebarX, sidebarY + y, sidebarW, rowHeight);

                // Hover/selection tweens are keyed by rect; use the expanded width so the key
                // stays stable while the sidebar width animates.
                Rect keyRect = new Rect(sidebarX, sidebarY + y, SidebarExpandedWidth, rowHeight);

                if (DrawRailTab(tabRect, keyRect, entry.Title, NavIconForTab(entry.Id),
                        activeTab == entry.Id, collapse, labelAlpha))
                {
                    SelectSidebarTab(entry);
                }

                y += 30f * sbScale;
            }

            DrawRailFooter(sidebarX, sidebarW, height, collapse, labelAlpha);
            return sidebarW;
        }

        private void SelectSidebarTab(TabDefinition entry)
        {
            if (activeTab == entry.Id)
                return;

            if (activeTab == TAB_UPGRADES)
                FinishUpgradeLevelEdit(true);

            long perfSwitch = System.Diagnostics.Stopwatch.GetTimestamp();

            // Slide direction follows travel along the rail: a lower tab enters
            // from the right, a higher one from the left.
            int direction = 1;
            int previousIndex = -1;
            int newIndex = -1;
            for (int i = 0; i < sidebarTabs.Length; i++)
            {
                if (sidebarTabs[i].Id == activeTab)
                    previousIndex = i;
                if (sidebarTabs[i].Id == entry.Id)
                    newIndex = i;
            }
            if (previousIndex >= 0 && newIndex >= 0 && newIndex < previousIndex)
                direction = -1;
            Anim.PlayTabTransition(direction);
            activeTab = entry.Id;
            contentScroll = Vector2.zero;
            UIThemeStyleRender.NotifyTabChanged();
            PerfLog("tab switch to " + entry.Title, perfSwitch, 15.0);
            perfWatchTab = entry.Id;
            perfWatchFrames = 6;
        }

        private float RailCategoryTextWidth(string category)
        {
            float width;
            if (!railCategoryWidths.TryGetValue(category, out width))
            {
                width = railCategoryStyle.CalcSize(new GUIContent(category)).x;
                railCategoryWidths[category] = width;
            }

            return width;
        }

        private void DrawRailCategory(Rect rect, string category, float collapse, float labelAlpha)
        {
            Event e = Event.current;
            if (e == null || e.type != EventType.Repaint)
                return;

            Color previous = GUI.color;
            Color muted = UIThemeStyleRender.TextMuted;
            float a = railUiAlpha;

            if (labelAlpha > 0.01f)
            {
                float textWidth = RailCategoryTextWidth(category);

                GUI.color = new Color(muted.r, muted.g, muted.b, 0.85f * a * labelAlpha);
                GUI.Label(
                    new Rect(rect.x + 12f, rect.y, textWidth + 4f, rect.height),
                    Loc.T(category),
                    railCategoryStyle);

                float lineX = rect.x + 12f + textWidth + 10f;
                float lineW = rect.xMax - 6f - lineX;
                if (lineW > 4f)
                {
                    GUI.color = new Color(1f, 1f, 1f, 0.07f * a * labelAlpha);
                    GUI.DrawTexture(
                        new Rect(lineX, rect.y + rect.height * 0.5f, lineW, 1f),
                        Texture2D.whiteTexture, ScaleMode.StretchToFill, true);
                }
            }

            float railAlpha = 1f - labelAlpha;
            if (railAlpha > 0.01f)
            {
                GUI.color = new Color(1f, 1f, 1f, 0.10f * a * railAlpha);
                GUI.DrawTexture(
                    new Rect(rect.x + 14f, rect.y + rect.height * 0.5f, Mathf.Max(0f, rect.width - 28f), 1f),
                    Texture2D.whiteTexture, ScaleMode.StretchToFill, true);
            }

            GUI.color = previous;
        }

        private bool DrawRailTab(
            Rect rect,
            Rect keyRect,
            string label,
            int icon,
            bool selected,
            float collapse,
            float labelAlpha)
        {
            Event e = Event.current;
            bool hover = e != null && rect.Contains(e.mousePosition);
            bool clicked = false;

            if (e != null && e.type == EventType.MouseDown && hover && e.button == 0)
            {
                e.Use();
                clicked = true;
            }

            if (e == null || e.type != EventType.Repaint)
                return clicked;

            Color previous = GUI.color;
            float a = railUiAlpha;

            float hoverEase = Anim.EaseOutCubic(
                Anim.HoverProgress(keyRect, label, hover, Anim.KindSidebarHover));
            float sel = Anim.EaseOutCubic(
                Anim.ValueProgress(keyRect, label, selected, Anim.KindSidebarSelection, 0.15f));

            // Row background: soft on hover, solid when selected.
            float bgAlpha = Mathf.Max(0.55f * hoverEase, 0.95f * sel);
            if (bgAlpha > 0.003f && panelHoverBackground != null)
            {
                GUI.color = new Color(1f, 1f, 1f, bgAlpha * a);
                DrawRoundedSurface(rect, panelHoverBackground);
            }

            // Selection marker: a short pill that grows from the centre.
            if (sel > 0.01f)
            {
                Color accent = UIThemeStyleRender.Accent;
                float barH = Mathf.Lerp(6f, Mathf.Max(8f, rect.height - 14f), sel);
                GUI.color = new Color(accent.r, accent.g, accent.b, sel * a);
                GUI.DrawTexture(
                    new Rect(rect.x + 1f, rect.y + (rect.height - barH) * 0.5f, 3f, barH),
                    Texture2D.whiteTexture, ScaleMode.StretchToFill, true);
            }

            float ink = Mathf.Max(hoverEase, sel);
            Color tint = Color.Lerp(UIThemeStyleRender.TextMuted, UIThemeStyleRender.TextHeader, ink);

            GUI.color = new Color(tint.r, tint.g, tint.b, a);
            NavIcons.Draw(
                new Rect(
                    rect.x + SidebarCollapsedWidth * 0.5f - RailIconSize * 0.5f,
                    rect.y + (rect.height - RailIconSize) * 0.5f,
                    RailIconSize,
                    RailIconSize),
                icon);

            if (labelAlpha > 0.01f)
            {
                GUI.color = new Color(tint.r, tint.g, tint.b, a * labelAlpha);
                GUI.Label(
                    new Rect(rect.x + RailLabelX, rect.y, Mathf.Max(0f, rect.width - RailLabelX - 6f), rect.height),
                    Loc.T(label),
                    railLabelStyle);
            }

            if (hover && collapse > 0.85f)
            {
                railTipText = label;
                railTipRect = rect;
            }

            GUI.color = previous;
            return clicked;
        }

        private void DrawRailFooter(float sidebarX, float sidebarW, float height, float collapse, float labelAlpha)
        {
            DrawDivider(new Rect(sidebarX, height - 39f, sidebarW, 1f));

            Rect rect = new Rect(sidebarX, height - 35f, sidebarW, 28f);
            Rect keyRect = new Rect(sidebarX, height - 35f, SidebarExpandedWidth, 28f);
            const string key = "rail.toggle";

            Event e = Event.current;
            bool hover = e != null && rect.Contains(e.mousePosition);

            if (e != null && e.type == EventType.MouseDown && hover && e.button == 0)
            {
                e.Use();
                SetRailCollapsed(!railCollapsed);
            }

            if (e == null || e.type != EventType.Repaint)
                return;

            Color previous = GUI.color;
            float a = railUiAlpha;
            float hoverEase = Anim.EaseOutCubic(
                Anim.HoverProgress(keyRect, key, hover, Anim.KindSidebarHover));

            if (hoverEase > 0.003f && panelHoverBackground != null)
            {
                GUI.color = new Color(1f, 1f, 1f, 0.55f * hoverEase * a);
                DrawRoundedSurface(rect, panelHoverBackground);
            }

            Color tint = Color.Lerp(UIThemeStyleRender.TextMuted, UIThemeStyleRender.TextHeader, hoverEase);
            GUI.color = new Color(tint.r, tint.g, tint.b, a);
            NavIcons.Draw(
                new Rect(
                    rect.x + SidebarCollapsedWidth * 0.5f - RailIconSize * 0.5f,
                    rect.y + (rect.height - RailIconSize) * 0.5f,
                    RailIconSize,
                    RailIconSize),
                collapse > 0.5f ? NavIcons.ChevronsRight : NavIcons.ChevronsLeft);

            if (labelAlpha > 0.01f)
            {
                GUI.color = new Color(tint.r, tint.g, tint.b, a * labelAlpha);
                GUI.Label(
                    new Rect(rect.x + RailLabelX, rect.y, 70f, rect.height),
                    Loc.T("Collapse"),
                    railLabelStyle);

                Color muted = UIThemeStyleRender.TextMuted;
                GUI.color = new Color(muted.r, muted.g, muted.b, 0.7f * a * labelAlpha);
                GUI.Label(
                    new Rect(rect.xMax - 56f, rect.y, 46f, rect.height),
                    VersionLabel,
                    railHintStyle);
            }

            if (hover && collapse > 0.85f)
            {
                railTipText = railCollapsed ? "Expand" : "Collapse";
                railTipRect = rect;
            }

            GUI.color = previous;
        }

        // Drawn last so it sits above the page content.
        private void DrawRailTooltip()
        {
            Event e = Event.current;
            if (e == null || e.type != EventType.Repaint || string.IsNullOrEmpty(railTipText))
                return;

            if (panelBackground == null || railTipStyle == null)
                return;

            string tipText = Loc.T(railTipText);
            railTipContent.text = tipText;
            float textWidth = railTipStyle.CalcSize(railTipContent).x;
            Rect tip = new Rect(
                railTipRect.xMax + 8f,
                railTipRect.y + (railTipRect.height - 24f) * 0.5f,
                textWidth + 20f,
                24f);

            Color previous = GUI.color;

            GUI.color = new Color(0f, 0f, 0f, 0.35f * railUiAlpha);
            DrawRoundedSurface(new Rect(tip.x - 1f, tip.y + 1f, tip.width + 2f, tip.height + 2f), popupBackground);

            GUI.color = new Color(1f, 1f, 1f, railUiAlpha);
            DrawRoundedSurface(tip, popupBackground);

            Color header = UIThemeStyleRender.TextHeader;
            GUI.color = new Color(header.r, header.g, header.b, railUiAlpha);
            GUI.Label(tip, tipText, railTipStyle);

            GUI.color = previous;
        }

        // ============================================================
        // APPEARANCE CONTROLS (Settings)
        // ============================================================

        // One row: label on the left, three scheme chips on the right.
        private void DrawSchemePicker(Rect row)
        {
            EnsureRailResources();

            Event e = Event.current;

            GUI.Label(new Rect(row.x, row.y, 112f, row.height), Loc.T("Color scheme"), bodyStyle);

            float chipsX = row.x + 108f;
            float gap = 6f;
            float chipW = Mathf.Max(40f, (row.xMax - chipsX - gap * (UIThemeStyleRender.SchemeCount - 1)) / UIThemeStyleRender.SchemeCount);
            chipW = Mathf.Min(chipW, 96f);

            for (int i = 0; i < UIThemeStyleRender.SchemeCount; i++)
            {
                Rect chip = new Rect(chipsX + i * (chipW + gap), row.y, chipW, row.height);
                bool selected = UIThemeStyleRender.SchemeIndex == i;
                bool hover = e != null && chip.Contains(e.mousePosition);
                string name = UIThemeStyleRender.SchemeName(i);

                if (e != null && e.type == EventType.MouseDown && hover && e.button == 0)
                {
                    e.Use();
                    if (!selected)
                        RequestScheme(i);
                }

                if (e == null || e.type != EventType.Repaint)
                    continue;

                float hoverEase = Anim.EaseOutCubic(
                    Anim.HoverProgress(chip, name, hover, Anim.KindSchemeSelect));
                float sel = Anim.EaseOutCubic(
                    Anim.ValueProgress(chip, name, selected, Anim.KindSchemeSelect + 100, 0.14f));

                Color previous = GUI.color;

                GUI.color = Color.white;
                DrawRoundedSurface(chip, buttonBackground);

                if (hoverEase > 0.003f)
                {
                    GUI.color = new Color(1f, 1f, 1f, hoverEase * 0.8f);
                    DrawRoundedSurface(chip, buttonHoverBackground);
                }
                // The ring is drawn on top of the chip, so it can be partially transparent.
                Color accent = UIThemeStyleRender.Accent;
                float ringAlpha = Mathf.Max(0.10f * hoverEase, 0.80f * sel);
                if (ringAlpha > 0.003f)
                {
                    GUI.color = new Color(accent.r, accent.g, accent.b, ringAlpha);
                    DrawRoundedSurface(chip, surfaceRingControl);
                }

                Color swatch = UIThemeStyleRender.SchemeSwatch(i);
                GUI.color = new Color(swatch.r, swatch.g, swatch.b, 1f);
                GUI.DrawTexture(
                    new Rect(chip.x + 10f, chip.y + chip.height * 0.5f - 4f, 8f, 8f),
                    schemeDotTexture, ScaleMode.StretchToFill, true);

                Color text = Color.Lerp(
                    UIThemeStyleRender.TextMuted,
                    UIThemeStyleRender.TextHeader,
                    Mathf.Max(hoverEase, sel));
                GUI.color = new Color(text.r, text.g, text.b, 1f);
                GUI.Label(
                    new Rect(chip.x + 24f, chip.y, chip.width - 28f, chip.height),
                    name,
                    railLabelStyle);

                GUI.color = previous; //
            }
        }

        // One row: label on the left, two language chips on the right - the
        // same quiet look as the colour scheme picker right above it. The
        // names of the languages are always written in their own language.
        private void DrawLanguagePicker(Rect row)
        {
            EnsureRailResources();

            Event e = Event.current;

            GUI.Label(new Rect(row.x, row.y, 112f, row.height), Loc.T("Language"), bodyStyle);

            float chipsX = row.x + 108f;
            float gap = 6f;
            float chipW = Mathf.Min(110f, (row.xMax - chipsX - gap) * 0.5f);

            for (int i = 0; i < 2; i++)
            {
                Rect chip = new Rect(chipsX + i * (chipW + gap), row.y, chipW, row.height);
                bool selected = (int)Loc.Language == i;
                bool hover = e != null && chip.Contains(e.mousePosition);
                string name = i == 0 ? "English" : "Русский";

                if (e != null && e.type == EventType.MouseDown && hover && e.button == 0)
                {
                    e.Use();
                    if (Loc.SetLanguage((MenuLanguage)i))
                        MarkUiCfgDirty();
                }

                if (e == null || e.type != EventType.Repaint)
                    continue;

                float hoverEase = Anim.EaseOutCubic(
                    Anim.HoverProgress(chip, name, hover, Anim.KindSchemeSelect + 200));
                float sel = Anim.EaseOutCubic(
                    Anim.ValueProgress(chip, name, selected, Anim.KindSchemeSelect + 300, 0.14f));

                Color previous = GUI.color;

                GUI.color = Color.white;
                DrawRoundedSurface(chip, buttonBackground);

                if (hoverEase > 0.003f)
                {
                    GUI.color = new Color(1f, 1f, 1f, hoverEase * 0.8f);
                    DrawRoundedSurface(chip, buttonHoverBackground);
                }

                Color accent = UIThemeStyleRender.Accent;
                float ringAlpha = Mathf.Max(0.10f * hoverEase, 0.80f * sel);
                if (ringAlpha > 0.003f)
                {
                    GUI.color = new Color(accent.r, accent.g, accent.b, ringAlpha);
                    DrawRoundedSurface(chip, surfaceRingControl);
                }

                Color text = Color.Lerp(
                    UIThemeStyleRender.TextMuted,
                    UIThemeStyleRender.TextHeader,
                    Mathf.Max(hoverEase, sel));
                GUI.color = new Color(text.r, text.g, text.b, 1f);

                // The language names sit centred in their chips (the scheme
                // chips keep their left-aligned text next to the colour dot).
                if (railChipCenteredStyle == null)
                {
                    railChipCenteredStyle = new GUIStyle(railLabelStyle)
                    {
                        alignment = TextAnchor.MiddleCenter
                    };
                }

                GUI.Label(
                    new Rect(chip.x, chip.y, chip.width, chip.height),
                    name,
                    railChipCenteredStyle);

                GUI.color = previous;
            }
        }
    }
}