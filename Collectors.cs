// Collectors.cs  -  partial class extension for MainController
//
// COLLECTORS tab (WORLD category): one card per collection point.
//
//   * A card holds everything that belongs to its point: state, distance, quota,
//     state strip, Activate / Teleport and the local lock. Nothing has to be
//     selected first.
//   * The ring around the number shows how much of the quota is on the platform.
//   * On the active point "Spawn loot" takes the place of "Activate".
//   * The side column holds what applies to every point: automation and bulk actions.
//
// The page always fills the window, so the page itself never scrolls. Up to six points
// fit at 1080p; with more of them only the card grid scrolls.
// Ring and strip textures live in Design/CollectorArt.cs, icons in Design/NavIcons.cs.

using Insightware.Styles;
using Photon.Pun;
using RepoInsighware.Design;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using UnityEngine;

namespace RepoInsighware
{
    public partial class MainController
    {
        // ------------------------------------------------------------
        // LAYOUT
        // ------------------------------------------------------------

        private const float CollectorsTop = 57f;
        private const float CollectorsGap = 12f;
        private const float CollectorsStatusHeight = 28f;
        private const float CollectorsStatusGap = 8f;
        private const float CollectorsSideWidth = 196f;
        private const float CollectorsScrollGutter = 10f;
        private const float CollectorCardMinWidth = 200f;
        private const float CollectorCardMinHeight = 168f;
        private const float CollectorButtonHeight = 28f;
        private const float CollectorButtonGap = 6f;

        private const float CollectorsRefreshInterval = 0.25f;
        private const float CollectorConfirmTime = 3f;
        // A double click must not both ask for the confirmation and give it.
        private const float CollectorConfirmGuard = 0.35f;

        // Tween kinds used only on this tab (the ESP tab uses 40 and 41).
        private const int KindCollectorLock = 50;
        private const int KindCollectorBar = 51;

        // ------------------------------------------------------------
        // STATES
        // ------------------------------------------------------------

        // The order in which the game walks through the states; the last two leave it.
        private const int CollectorFlowStates = 7;

        private static readonly ExtractionPoint.State[] collectorStates =
        {
            ExtractionPoint.State.Idle,
            ExtractionPoint.State.Active,
            ExtractionPoint.State.Success,
            ExtractionPoint.State.Surplus,
            ExtractionPoint.State.Warning,
            ExtractionPoint.State.Extracting,
            ExtractionPoint.State.Complete,
            ExtractionPoint.State.Cancel,
            ExtractionPoint.State.TaxReturn
        };

        private static readonly string[] collectorStateHints =
        {
            "Set to Ready", "Set to Active", "Set to Success", "Set to Surplus", "Set to Warning",
            "Set to Extracting", "Set to Complete", "Set to Cancel", "Set to Tax return"
        };

        private static readonly Color CollectorColorActive = new Color(0.56f, 0.82f, 0.66f, 1f);
        private static readonly Color CollectorColorBusy = new Color(0.88f, 0.73f, 0.42f, 1f);
        private static readonly Color CollectorColorOnAccent = new Color(0.055f, 0.055f, 0.063f, 1f);
        private static readonly Color CollectorColorBad = new Color(0.88f, 0.54f, 0.51f, 1f);

        // ------------------------------------------------------------
        // DATA
        // ------------------------------------------------------------

        // What a card shows. Rebuilt a few times per second, so drawing a card needs no
        // reflection and no string building.
        private sealed class CollectorView
        {
            public ExtractionPoint Point;
            public ExtractionPoint.State State;
            public bool StateKnown;
            public bool Locked;

            public bool HasQuota;
            public int Goal;
            public int Placed;
            public string PlacedText;
            public string GoalText;

            public int Distance = -1;
            public string DistanceText = string.Empty;

            public bool Ready { get { return StateKnown && State == ExtractionPoint.State.Idle && !Locked; } }
        }

        private readonly List<CollectorView> collectorViews = new List<CollectorView>(8);
        private readonly List<CollectorView> collectorViewPool = new List<CollectorView>(8);
        private Vector2 collectorListScroll;
        private float collectorListRefreshAt;
        private int collectorsCompleted;
        private bool collectorAnyReady;
        // The point that is highlighted as the next step; null while another one is running.
        private CollectorView collectorNext;
        private string collectorsSummary = string.Empty;

        private float collectorConfirmFrom = -100f;

        // Displayed fill of the quota ring; follows the real value smoothly.
        private ExtractionPoint collectorRingPoint;
        private float collectorRingFill;

        private string collectorTip;
        private Rect collectorTipAnchor;
        private float collectorTipAlpha;

        private GUIStyle collectorNumberStyle;
        private GUIStyle collectorStateStyle;
        private GUIStyle collectorButtonStyle;
        private GUIStyle collectorPrimaryStyle;
        private GUIStyle collectorNoteStyle;

        private void EnsureCollectorStyles()
        {
            if (collectorNumberStyle != null)
                return;

            collectorNumberStyle = CreateEspTextStyle(15, FontStyle.Normal, TextAnchor.MiddleCenter);
            collectorStateStyle = CreateEspTextStyle(13, FontStyle.Normal, TextAnchor.MiddleLeft);
            collectorButtonStyle = CreateEspTextStyle(12, FontStyle.Normal, TextAnchor.MiddleCenter);
            collectorPrimaryStyle = CreateEspTextStyle(12, FontStyle.Bold, TextAnchor.MiddleCenter);
            collectorNoteStyle = CreateEspTextStyle(11, FontStyle.Normal, TextAnchor.MiddleRight);
        }

        // ------------------------------------------------------------
        // PAGE
        // ------------------------------------------------------------

        private float GetCollectorsTabContentHeight()
        {
            float minimum = CollectorsTop + CollectorCardMinHeight * 2f + CollectorsGap +
                            CollectorsStatusGap + CollectorsStatusHeight;
            return Mathf.Max(minimum, mainWindowRect.height - EspWindowChrome);
        }

        private void DrawCollectorsTab(Rect area)
        {
            EnsureEspTabStyles();
            EnsureCollectorStyles();
            EnsureRailResources();

            Color previousColor = GUI.color;
            espUiAlpha = previousColor.a;

            RefreshCollectorViews();

            // States, loot and bulk actions need the host. Teleport and the lock are local, and
            // activating a point is a request that the game itself sends to the host.
            bool host = cachedHostOrSolo;

            DrawPageHeader(area, "Collectors", "Each point has its own card.");
            if (!host && HostBadgesVisible())
                DrawCollectorHostNotice(area);

            float top = area.y + CollectorsTop;
            float statusTop = area.yMax - CollectorsStatusHeight;
            float height = statusTop - CollectorsStatusGap - top;

            Rect side = new Rect(area.xMax - CollectorsSideWidth, top, CollectorsSideWidth, height);
            Rect grid = new Rect(area.x, top, side.x - CollectorsGap - area.x, height);

            collectorTip = null;

            if (collectorViews.Count == 0)
                DrawCollectorsEmpty(grid);
            else
                DrawCollectorGrid(grid, host);

            DrawCollectorSide(side, host);

            GUI.color = previousColor;
            DrawStatus(area, statusTop - area.y);

            DrawCollectorTip(area);
            GUI.color = previousColor;
        }

        private void DrawCollectorHostNotice(Rect area)
        {
            if (Event.current.type != EventType.Repaint)
                return;

            const string text = "Not the host: greyed controls are host only";
            float width = Mathf.Ceil(collectorNoteStyle.CalcSize(TempCollectorContent(text)).x);
            Rect label = new Rect(area.xMax - width - 2f, area.y + 4f, width + 2f, 18f);

            GUI.color = EspTint(CollectorColorBusy);
            GUI.Label(label, text, collectorNoteStyle);
            NavIcons.Draw(new Rect(label.x - 20f, label.y + 1f, 16f, 16f), NavIcons.StateWarning);
        }

        private void DrawCollectorsEmpty(Rect rect)
        {
            DrawEspSurface(rect);
            if (Event.current.type != EventType.Repaint)
                return;

            float y = Mathf.Round(rect.center.y - 42f);
            GUI.color = EspTint(UIThemeStyleRender.TextMuted);
            NavIcons.Draw(new Rect(Mathf.Round(rect.center.x - 15f), y, 30f, 30f), NavIcons.Collectors);
            GUI.Label(new Rect(rect.x, y + 60f, rect.width, 18f), Loc.T("They appear once a level is loaded."), espChipStyle);
            GUI.color = EspTint(UIThemeStyleRender.TextHeader);
            GUI.Label(new Rect(rect.x, y + 40f, rect.width, 18f), Loc.T("No collection points found"), espChipStyle);
        }

        // ------------------------------------------------------------
        // CARD GRID
        // ------------------------------------------------------------

        private void DrawCollectorGrid(Rect grid, bool host)
        {
            int count = collectorViews.Count;

            // A third column is used only when it saves a row and there is room for it.
            int columns = 2;
            if (count > 4 && grid.width >= CollectorCardMinWidth * 3f + CollectorsGap * 2f)
                columns = 3;

            // Two rows are always reserved, so one or two points do not become huge cards.
            int rows = Mathf.Max(2, (count + columns - 1) / columns);
            float cardHeight = Mathf.Floor((grid.height - CollectorsGap * (rows - 1)) / rows);
            bool scroll = cardHeight < CollectorCardMinHeight;
            if (scroll)
                cardHeight = CollectorCardMinHeight;

            float innerWidth = grid.width - (scroll ? CollectorsScrollGutter : 0f);
            float cardWidth = Mathf.Floor((innerWidth - CollectorsGap * (columns - 1)) / columns);
            float contentHeight = scroll
                ? rows * cardHeight + (rows - 1) * CollectorsGap
                : grid.height;

            Event e = Event.current;
            bool pointerInside = grid.Contains(e.mousePosition);
            Rect prevHostClip = SetHostBadgeClip(grid);

            UIThemeStyleRender.BeginRectScrollView(
                grid,
                ref collectorListScroll,
                new Rect(0f, 0f, innerWidth, contentHeight),
                false,
                scroll);

            try
            {
                // Cards scrolled out of view must not receive clicks meant for what is there.
                if (e.type != EventType.MouseDown || pointerInside)
                {
                    float viewTop = collectorListScroll.y;
                    float viewBottom = viewTop + grid.height;

                    for (int i = 0; i < count; i++)
                    {
                        CollectorView view = collectorViews[i];
                        if (view.Point == null)
                            continue;

                        // The last column takes the rounding remainder: right edges line up.
                        int column = i % columns;
                        float x = column * (cardWidth + CollectorsGap);
                        Rect card = new Rect(
                            x,
                            (i / columns) * (cardHeight + CollectorsGap),
                            column == columns - 1 ? innerWidth - x : cardWidth,
                            cardHeight);

                        if (card.yMax < viewTop || card.y > viewBottom)
                            continue;

                        Vector2 toPage = new Vector2(grid.x, grid.y - collectorListScroll.y);
                        DrawCollectorCard(card, view, i + 1, host, pointerInside, toPage);
                    }
                }
            }
            finally
            {
                UIThemeStyleRender.EndRectScrollView();
                hostBadgeClip = prevHostClip;
            }
        }

        private void DrawCollectorCard(
            Rect card, CollectorView view, int number, bool host, bool pointerInside, Vector2 toPage)
        {
            bool repaint = Event.current.type == EventType.Repaint;

            // Spacing grows with the card, from the minimum window to a 1080p one.
            float roomy = Mathf.InverseLerp(CollectorCardMinHeight, 256f, card.height);
            float pad = Mathf.Round(Mathf.Lerp(12f, 16f, roomy));
            float ringSize = Mathf.Round(Mathf.Lerp(46f, 56f, roomy));
            Rect inner = new Rect(card.x + pad, card.y + pad, card.width - pad * 2f, card.height - pad * 2f);

            DrawEspSurface(card);
            if (repaint && IsCollectorLive(view))
            {
                Color accent = UIThemeStyleRender.Accent;
                GUI.color = EspTint(new Color(accent.r, accent.g, accent.b, 0.60f));
                DrawRoundedSurface(card, surfaceRingCard);
            }

            // ---------------- number, state, distance, lock ----------------
            Rect ring = new Rect(inner.x, inner.y, ringSize, ringSize);
            Rect lockButton = new Rect(
                inner.xMax - 24f, Mathf.Round(ring.center.y - 14f), 28f, 28f);

            if (repaint)
            {
                DrawCollectorRing(ring, view, number);

                float textX = ring.xMax + 11f;
                float textY = Mathf.Round(ring.center.y - 18f);
                int icon;
                string label;
                Color tone = GetCollectorStateDisplay(view, out label, out icon);

                GUI.color = EspTint(tone);
                NavIcons.Draw(new Rect(textX, textY + 1f, 16f, 16f), icon);
                GUI.Label(
                    new Rect(textX + 22f, textY, lockButton.x - textX - 22f, 18f), label, collectorStateStyle);

                UpdateCollectorDistance(view);
                GUI.color = EspTint(UIThemeStyleRender.TextMuted);
                GUI.Label(
                    new Rect(textX, textY + 20f, lockButton.x - textX, 16f), view.DistanceText, espTextStyle);
            }

            DrawCollectorLock(lockButton, view, number, pointerInside, toPage);

            // ---------------- quota ----------------
            float quotaY = ring.yMax + Mathf.Round(Mathf.Lerp(4f, 14f, roomy));
            if (repaint)
                DrawCollectorQuota(new Rect(inner.x, quotaY, inner.width, 20f), view);

            // ---------------- state strip ----------------
            float buttonY = inner.yMax - CollectorButtonHeight;
            float stripY = buttonY - Mathf.Round(Mathf.Lerp(5f, 11f, roomy)) - 22f;
            Rect stripRect = HostSlot(new Rect(inner.x, stripY, inner.width, 22f));
            DrawCollectorStrip(stripRect, view, number, host, pointerInside);
            DrawCollectorHostBadge(stripRect);

            // ---------------- buttons ----------------
            float buttonWidth = Mathf.Floor((inner.width - CollectorButtonGap) * 0.5f);
            Rect main = new Rect(inner.x, buttonY, buttonWidth, CollectorButtonHeight);
            Rect teleport = new Rect(
                main.xMax + CollectorButtonGap, buttonY,
                inner.width - buttonWidth - CollectorButtonGap, CollectorButtonHeight);

            // Loot is spawned on the point the game treats as current, so the button is
            // offered only there, even when several points are active at once.
            if (view.HasQuota && view.State == ExtractionPoint.State.Active)
            {
                bool usable = host && !quotaSpawnRunning && view.Placed < view.Goal;
                Rect spawnLootBtn = HostSlot(main);
                if (DrawCollectorButton(spawnLootBtn, quotaSpawnRunning ? "Spawning..." : "Spawn loot", usable, true))
                {
                    SpawnQuotaLoot();
                    collectorListRefreshAt = 0f;
                }
                DrawCollectorHostBadge(spawnLootBtn);
            }
            else
            {
                if (DrawCollectorButton(main, "Activate", view.Ready, view == collectorNext))
                    ActivateCollector(view.Point, number, view.Ready);
            }

            if (DrawCollectorButton(teleport, "Teleport", true, false))
                TeleportToCollector(view.Point, number);
        }

        private void DrawCollectorRing(Rect rect, CollectorView view, int number)
        {
            GUI.color = EspTint(EspGlass(0.17f));
            GUI.DrawTexture(rect, CollectorArt.Ring, ScaleMode.StretchToFill, true);

            if (view.HasQuota)
            {
                float target = Mathf.Clamp01(view.Placed / (float)view.Goal);
                if (collectorRingPoint != view.Point)
                {
                    collectorRingPoint = view.Point;
                    collectorRingFill = target;
                }

                collectorRingFill = Mathf.Lerp(
                    target, collectorRingFill, Mathf.Exp(-9f * Mathf.Min(Time.unscaledDeltaTime, 0.1f)));

                Texture2D arc = CollectorArt.Arc(collectorRingFill);
                if (arc != null)
                {
                    GUI.color = EspTint(UIThemeStyleRender.Accent);
                    GUI.DrawTexture(rect, arc, ScaleMode.StretchToFill, true);
                }
            }
            else if (view.StateKnown && view.State == ExtractionPoint.State.Complete)
            {
                GUI.color = EspTint(EspGlass(0.32f));
                GUI.DrawTexture(rect, CollectorArt.Ring, ScaleMode.StretchToFill, true);
            }

            GUI.color = EspTint(UIThemeStyleRender.TextHeader);
            GUI.Label(rect, number.ToString(CultureInfo.InvariantCulture), collectorNumberStyle);
        }

        private void DrawCollectorQuota(Rect rect, CollectorView view)
        {
            Color muted = EspTint(UIThemeStyleRender.TextMuted);

            if (view.HasQuota)
            {
                const string caption = "Quota";
                float captionWidth = EspTextWidth(caption) + 6f;
                float placedWidth = espTextStyle.CalcSize(TempCollectorContent(view.PlacedText)).x;
                float goalWidth = espTextStyle.CalcSize(TempCollectorContent(view.GoalText)).x;
                float x = rect.x;

                // Six-digit quotas need the room of the caption on a narrow card.
                if (captionWidth + placedWidth + 5f + goalWidth <= rect.width)
                {
                    GUI.color = muted;
                    GUI.Label(new Rect(x, rect.y, captionWidth, rect.height), Loc.T(caption), espTextStyle);
                    x += captionWidth;
                }

                GUI.color = EspTint(UIThemeStyleRender.TextHeader);
                GUI.Label(new Rect(x, rect.y, placedWidth, rect.height), view.PlacedText, espTextStyle);
                GUI.color = muted;
                GUI.Label(
                    new Rect(x + placedWidth + 5f, rect.y, goalWidth, rect.height), view.GoalText, espTextStyle);
                return;
            }

            string text;
            if (!view.StateKnown)
                text = "State is not available";
            else if (view.State == ExtractionPoint.State.Complete)
                text = "Extracted";
            else if (view.State == ExtractionPoint.State.Idle)
                text = "Quota appears once active";
            else
                text = "No active quota";

            GUI.color = muted;
            GUI.Label(rect, text, espTextStyle);
        }

        private readonly GUIContent collectorContent = new GUIContent();

        private GUIContent TempCollectorContent(string text)
        {
            collectorContent.text = text;
            return collectorContent;
        }

        // Nine blocks: seven in the order of the game, then the two ways out of it.
        // Pointing at a block names it in the caption above; a click sets the state.
        private void DrawCollectorStrip(
            Rect strip, CollectorView view, int number, bool host, bool pointerInside)
        {
            const float blockGap = 3f;
            const float exitGap = 10f;

            Event e = Event.current;
            int count = collectorStates.Length;
            float blockWidth = (strip.width - blockGap * (count - 1) - exitGap) / count;

            int current = -1;
            int hovered = -1;
            for (int i = 0; i < count; i++)
            {
                if (view.StateKnown && collectorStates[i] == view.State)
                    current = i;

                Rect hit = CollectorBlock(strip, i, blockWidth, blockGap, exitGap);
                hit.xMin -= blockGap * 0.5f;
                hit.xMax += blockGap * 0.5f;
                if (host && pointerInside && hit.Contains(e.mousePosition))
                    hovered = i;
            }

            if (e.type == EventType.MouseDown && e.button == 0 && hovered >= 0)
            {
                e.Use();
                SetCollectorState(view.Point, number, collectorStates[hovered]);
                return;
            }

            if (e.type != EventType.Repaint)
                return;

            GUI.color = EspTint(hovered >= 0 ? UIThemeStyleRender.TextHeader : UIThemeStyleRender.TextMuted);
            GUI.Label(
                new Rect(strip.x, strip.y - 14f, strip.width, 15f),
                hovered >= 0 ? collectorStateHints[hovered] : (host ? Loc.T("Set state") : Loc.T("State")),
                espSmallStyle);

            bool inFlow = current >= 0 && current < CollectorFlowStates;
            for (int i = 0; i < count; i++)
            {
                Rect block = CollectorBlock(strip, i, blockWidth, blockGap, exitGap);
                float lift = Anim.EaseOutCubic(
                    Anim.HoverProgress(block, "collector.state", number, i == hovered, KindCollectorBar));

                Color color;
                if (i == current)
                    color = UIThemeStyleRender.Accent;
                else
                    color = Color.Lerp(
                        EspGlass(inFlow && i < current ? 0.30f : 0.17f), UIThemeStyleRender.TextHeader, lift);

                float half = Mathf.Lerp(3f, 6f, lift);
                GUI.color = EspTint(color);
                UIThemeStyleRender.DrawNineSlice(
                    new Rect(block.x, block.center.y - half, block.width, half * 2f),
                    CollectorArt.Bar, CollectorArt.BarCap);
            }
        }

        // Edges are snapped to whole pixels, so every block stays crisp.
        private static Rect CollectorBlock(Rect strip, int index, float width, float gap, float exitGap)
        {
            float start = strip.x + index * (width + gap) + (index >= CollectorFlowStates ? exitGap : 0f);
            float from = Mathf.Round(start);
            return new Rect(from, strip.y, Mathf.Round(start + width) - from, strip.height);
        }

        private void DrawCollectorLock(
            Rect rect, CollectorView view, int number, bool pointerInside, Vector2 toPage)
        {
            Event e = Event.current;
            bool hover = pointerInside && rect.Contains(e.mousePosition);

            if (e.type == EventType.MouseDown && e.button == 0 && hover)
            {
                e.Use();
                SetCollectorLock(view.Point, number, !view.Locked);
                return;
            }

            if (e.type != EventType.Repaint)
                return;

            float hovered = Anim.HoverProgress(rect, "collector.lock", number, hover, KindCollectorLock);
            DrawEspFill(rect, EspGlass(0.10f * hovered));
            GUI.color = EspTint(Color.Lerp(
                UIThemeStyleRender.TextMuted, UIThemeStyleRender.TextHeader, hovered));
            NavIcons.Draw(
                new Rect(rect.x + 6f, rect.y + 6f, 16f, 16f), view.Locked ? NavIcons.Lock : NavIcons.Unlock);

            if (hover)
            {
                collectorTip = view.Locked ? "Unlock (this client only)" : "Lock (this client only)";
                collectorTipAnchor = new Rect(rect.x + toPage.x, rect.y + toPage.y, rect.width, rect.height);
                collectorTipAlpha = hovered;
            }
        }

        // Drawn last and in page space, so neither the grid nor a card cuts it off.
        private void DrawCollectorTip(Rect area)
        {
            if (collectorTip == null || Event.current.type != EventType.Repaint)
                return;

            const float height = 24f;
            float width = EspTextWidth(collectorTip) + 20f;
            float x = Mathf.Clamp(
                collectorTipAnchor.center.x - width * 0.5f, area.x, Mathf.Max(area.x, area.xMax - width));
            Rect tip = new Rect(Mathf.Round(x), Mathf.Round(collectorTipAnchor.yMax + 4f), width, height);

            GUI.color = EspTint(new Color(1f, 1f, 1f, collectorTipAlpha));
            DrawRoundedSurface(tip, popupBackground);
            Color text = UIThemeStyleRender.TextHeader;
            GUI.color = EspTint(new Color(text.r, text.g, text.b, collectorTipAlpha));
            GUI.Label(tip, Loc.T(collectorTip), espChipStyle);
        }

        // ------------------------------------------------------------
        // SIDE COLUMN
        // ------------------------------------------------------------

        private void DrawCollectorSide(Rect side, bool host)
        {
            DrawEspSurface(side);

            const float pad = 12f;
            const float rowHeight = 28f;
            Rect inner = new Rect(side.x + pad, side.y + 12f, side.width - pad * 2f, side.height - 24f);
            float y = inner.y;

            DrawCollectorSideTitle(inner, ref y, "Automation");
            Rect autoDetectRow = HostSlot(new Rect(inner.x, y, inner.width, rowHeight));
            DrawCollectorSwitch(autoDetectRow, "Auto-Detect", host, ref autoDiscoverExtractionPoints);
            DrawCollectorHostBadge(autoDetectRow);
            y += rowHeight;
            Rect autoActivateRow = HostSlot(new Rect(inner.x, y, inner.width, rowHeight));
            DrawCollectorSwitch(autoActivateRow, "Auto-Activate", host, ref autoCompleteExtractionPoints);
            DrawCollectorHostBadge(autoActivateRow);
            y += rowHeight + 10f;

            if (Event.current.type == EventType.Repaint)
                DrawEspLine(inner.x, y, inner.width);
            y += 12f;

            DrawCollectorSideTitle(inner, ref y, collectorsSummary);

            if (DrawCollectorButton(
                new Rect(inner.x, y, inner.width, CollectorButtonHeight),
                "Activate next", collectorAnyReady, false))
            {
                ActivateNextExtractionPoint();
                collectorListRefreshAt = 0f;
            }
            y += CollectorButtonHeight + CollectorButtonGap;

            Rect activateAllBtn = HostSlot(new Rect(inner.x, y, inner.width, CollectorButtonHeight));
            if (DrawCollectorButton(activateAllBtn, "Activate all", host && collectorAnyReady, false))
            {
                DiscoverAllExtractionPoints();
                collectorListRefreshAt = 0f;
            }
            DrawCollectorHostBadge(activateAllBtn);

            // Kept away from the other two: it finishes the whole level at once.
            Rect completeAllBtn = HostSlot(new Rect(inner.x, inner.yMax - CollectorButtonHeight, inner.width, CollectorButtonHeight));
            DrawCollectorCompleteAll(completeAllBtn, host && collectorViews.Count > 0);
            DrawCollectorHostBadge(completeAllBtn);
        }

        // Draws the unified host crown at the tab's own opacity rather than
        // inheriting a disabled button's dimmed GUI.color.
        private void DrawCollectorHostBadge(Rect control)
        {
            Color prev = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, espUiAlpha);
            DrawHostBadge(control);
            GUI.color = prev;
        }

        private void DrawCollectorSideTitle(Rect inner, ref float y, string text)
        {
            if (Event.current.type == EventType.Repaint)
            {
                GUI.color = EspTint(UIThemeStyleRender.TextHeader);
                GUI.Label(new Rect(inner.x, y, inner.width, 20f), Loc.T(text), espTitleStyle);
            }

            y += 26f;
        }

        // A client can still switch off what was enabled while hosting.
        private void DrawCollectorSwitch(Rect row, string label, bool host, ref bool value)
        {
            if (host || value)
            {
                DrawEspSwitch(row, label, label, ref value, false);
                return;
            }

            if (Event.current.type != EventType.Repaint)
                return;

            GUI.color = EspTint(new Color(1f, 1f, 1f, 0.42f) * UIThemeStyleRender.TextMuted);
            GUI.Label(new Rect(row.x, row.y, row.width - 44f, row.height), label, espTextStyle);

            float restore = espUiAlpha;
            espUiAlpha *= 0.42f;
            DrawEspSwitchTrack(row.xMax - 34f, row.center.y, 0f);
            espUiAlpha = restore;
        }

        private void DrawCollectorCompleteAll(Rect rect, bool enabled)
        {
            float asked = Time.unscaledTime - collectorConfirmFrom;
            bool confirming = enabled && asked < CollectorConfirmTime;

            if (!confirming)
            {
                if (DrawCollectorButton(rect, "Complete all", enabled, false))
                    collectorConfirmFrom = Time.unscaledTime;
                return;
            }

            if (DrawCollectorButton(rect, "Click to confirm", true, false) && asked > CollectorConfirmGuard)
            {
                collectorConfirmFrom = -100f;
                CompleteAllExtractionPoints();
                collectorListRefreshAt = 0f;
            }

            if (Event.current.type == EventType.Repaint)
            {
                GUI.color = EspTint(CollectorColorBusy);
                DrawRoundedSurface(rect, surfaceRingControl);
            }
        }

        // The highlighted version is used for one thing only: the next useful step.
        private bool DrawCollectorButton(Rect rect, string label, bool enabled, bool highlighted)
        {
            Event e = Event.current;
            bool hover = enabled && rect.Contains(e.mousePosition);
            bool clicked = false;

            if (e.type == EventType.MouseDown && e.button == 0 && hover)
            {
                e.Use();
                clicked = true;
                Anim.TriggerPress(rect, label, Anim.KindButtonPress);
            }

            if (e.type != EventType.Repaint)
                return clicked;

            Color text = UIThemeStyleRender.TextHeader;
            if (!enabled)
            {
                GUI.color = EspTint(new Color(1f, 1f, 1f, 0.45f));
                DrawRoundedSurface(rect, buttonBackground);
                GUI.color = EspTint(new Color(text.r, text.g, text.b, 0.38f));
                GUI.Label(rect, Loc.T(label), collectorButtonStyle);
                return false;
            }

            float hovered = Anim.HoverProgress(rect, label, hover, Anim.KindButtonHover);
            float press = Anim.PressProgress(rect, label, Anim.KindButtonPress);

            // The button dips in while its press flash decays, like every button of the menu.
            Rect drawn = new Rect(
                rect.x + press * 1.5f, rect.y + press * 0.9f,
                rect.width - press * 3f, rect.height - press * 1.8f);

            if (highlighted)
            {
                Color fill = Color.Lerp(
                    UIThemeStyleRender.Accent, UIThemeStyleRender.Palette.AccentGlow, hovered);
                fill.a = 1f - press * 0.25f;
                DrawEspFill(drawn, fill);

                GUI.color = EspTint(CollectorColorOnAccent);
                GUI.Label(drawn, label, collectorPrimaryStyle);
                return clicked;
            }

            GUI.color = EspTint(Color.white);
            DrawRoundedSurface(drawn, buttonBackground);
            GUI.color = EspTint(new Color(1f, 1f, 1f, hovered));
            DrawRoundedSurface(drawn, buttonHoverBackground);
            GUI.color = EspTint(new Color(1f, 1f, 1f, press));
            DrawRoundedSurface(drawn, buttonActiveBackground);

            GUI.color = EspTint(text);
            GUI.Label(drawn, label, collectorButtonStyle);
            return clicked;
        }

        // ------------------------------------------------------------
        // DATA
        // ------------------------------------------------------------

        private void RefreshCollectorViews()
        {
            if (Time.unscaledTime < collectorListRefreshAt)
                return;

            collectorListRefreshAt = Time.unscaledTime + CollectorsRefreshInterval;
            RefreshLocalPlayer(false);

            // Views are matched by their point, so a card keeps its quota when the list changes.
            collectorViewPool.AddRange(collectorViews);
            collectorViews.Clear();
            collectorsCompleted = 0;
            collectorAnyReady = false;
            collectorNext = null;
            bool anyLive = false;

            RoundDirector director = RoundDirector.instance;
            IEnumerable points = null;
            if (director != null)
            {
                if (extractionPointListField == null)
                    extractionPointListField =
                        CollectorGetCachedField(typeof(RoundDirector), "extractionPointList");

                if (extractionPointListField != null)
                    points = extractionPointListField.GetValue(director) as IEnumerable;
            }

            if (points != null)
            {
                ExtractionPoint quotaPoint;
                int goal;
                int placed;
                HashSet<GameObject> inside;
                bool hasQuota = TryGetActiveQuota(out quotaPoint, out goal, out placed, out inside);

                foreach (object item in points)
                {
                    GameObject pointObject = item as GameObject;
                    ExtractionPoint point = pointObject != null
                        ? pointObject.GetComponent<ExtractionPoint>()
                        : item as ExtractionPoint;

                    if (point == null || FindCollectorView(collectorViews, point) != null)
                        continue;

                    CollectorView view = FindCollectorView(collectorViewPool, point);
                    if (view == null)
                        view = new CollectorView { Point = point };

                    ReadCollectorState(view);
                    UpdateCollectorQuota(view, hasQuota && point == quotaPoint, goal, placed);
                    collectorViews.Add(view);

                    if (view.StateKnown && view.State == ExtractionPoint.State.Complete)
                        collectorsCompleted++;
                    anyLive |= IsCollectorLive(view);
                    if (view.Ready)
                    {
                        collectorAnyReady = true;
                        if (collectorNext == null)
                            collectorNext = view;
                    }
                }
            }

            collectorViewPool.Clear();
            if (anyLive)
                collectorNext = null;

            // "Complete all" changes the counter of the round, not the points themselves.
            int total = ReadRoundDirectorInt("extractionPoints");
            if (total <= 0)
                total = collectorViews.Count;
            int completed = Mathf.Clamp(
                Mathf.Max(collectorsCompleted, ReadRoundDirectorInt("extractionPointsCompleted")), 0, total);
            collectorsSummary = total > 0 ? "Points: " + completed + " of " + total + " done" : "All points";
        }

        private static CollectorView FindCollectorView(List<CollectorView> views, ExtractionPoint point)
        {
            for (int i = 0; i < views.Count; i++)
            {
                if (views[i].Point == point)
                    return views[i];
            }

            return null;
        }

        private static void ReadCollectorState(CollectorView view)
        {
            view.Locked = view.Point.isLocked;
            view.StateKnown = false;

            FieldInfo field = CollectorGetCachedField(typeof(ExtractionPoint), "currentState");
            if (field == null)
                return;

            try
            {
                object value = field.GetValue(view.Point);
                if (value is ExtractionPoint.State)
                {
                    view.State = (ExtractionPoint.State)value;
                    view.StateKnown = view.State != ExtractionPoint.State.None;
                }
            }
            catch { }
        }

        private static void UpdateCollectorQuota(CollectorView view, bool isCurrent, int goal, int placed)
        {
            if (!isCurrent || !IsCollectorLive(view))
            {
                view.HasQuota = false;
                return;
            }

            // Extraction removes the loot from the platform; the quota it covered stays covered.
            bool leaving = view.State == ExtractionPoint.State.Warning ||
                           view.State == ExtractionPoint.State.Extracting;
            if (leaving && view.HasQuota)
                placed = Mathf.Max(placed, view.Placed);

            if (!view.HasQuota || view.Placed != placed)
                view.PlacedText = FormatCollectorMoney(placed);
            if (!view.HasQuota || view.Goal != goal)
                view.GoalText = "of " + FormatCollectorMoney(goal);

            view.HasQuota = true;
            view.Goal = goal;
            view.Placed = placed;
        }

        private static string FormatCollectorMoney(int value)
        {
            return "$" + value.ToString("N0", CultureInfo.InvariantCulture);
        }

        private void UpdateCollectorDistance(CollectorView view)
        {
            int distance = -1;
            if (localPlayer != null && localPlayer.playerTransform != null)
                distance = Mathf.RoundToInt(Vector3.Distance(
                    localPlayer.playerTransform.position, view.Point.transform.position));

            if (view.Distance == distance)
                return;

            view.Distance = distance;
            view.DistanceText = distance >= 0 ? distance + " m away" : string.Empty;
        }

        // The point is working right now: from activation until the extraction ends.
        private static bool IsCollectorLive(CollectorView view)
        {
            if (!view.StateKnown)
                return false;

            switch (view.State)
            {
                case ExtractionPoint.State.Active:
                case ExtractionPoint.State.Success:
                case ExtractionPoint.State.Surplus:
                case ExtractionPoint.State.Warning:
                case ExtractionPoint.State.Extracting:
                    return true;

                default:
                    return false;
            }
        }

        private static Color GetCollectorStateDisplay(CollectorView view, out string label, out int icon)
        {
            if (!view.StateKnown)
            {
                label = "Unknown";
                icon = NavIcons.StateReady;
                return UIThemeStyleRender.TextMuted;
            }

            switch (view.State)
            {
                case ExtractionPoint.State.Idle:
                    label = view.Locked ? "Locked" : "Ready";
                    icon = view.Locked ? NavIcons.Lock : NavIcons.StateReady;
                    return view.Locked ? UIThemeStyleRender.TextMuted : UIThemeStyleRender.TextHeader;

                case ExtractionPoint.State.Active:
                    label = "Active";
                    icon = NavIcons.StateActive;
                    return CollectorColorActive;

                case ExtractionPoint.State.Success:
                    label = "Success";
                    icon = NavIcons.StateSuccess;
                    return CollectorColorActive;

                case ExtractionPoint.State.Surplus:
                    label = "Surplus";
                    icon = NavIcons.StateSurplus;
                    return CollectorColorActive;

                case ExtractionPoint.State.TaxReturn:
                    label = "Tax return";
                    icon = NavIcons.StateTaxReturn;
                    return CollectorColorActive;

                case ExtractionPoint.State.Warning:
                    label = "Warning";
                    icon = NavIcons.StateWarning;
                    return CollectorColorBusy;

                case ExtractionPoint.State.Extracting:
                    label = "Extracting";
                    icon = NavIcons.StateExtracting;
                    return CollectorColorBusy;

                case ExtractionPoint.State.Cancel:
                    label = "Canceled";
                    icon = NavIcons.StateCancel;
                    return CollectorColorBad;

                case ExtractionPoint.State.Complete:
                    label = "Completed";
                    icon = NavIcons.StateComplete;
                    return UIThemeStyleRender.TextMuted;

                default:
                    label = view.State.ToString();
                    icon = NavIcons.StateReady;
                    return UIThemeStyleRender.TextMuted;
            }
        }

        private static int ReadRoundDirectorInt(string fieldName)
        {
            RoundDirector director = RoundDirector.instance;
            if (director == null)
                return 0;

            try
            {
                FieldInfo field = GetCachedField(typeof(RoundDirector), fieldName);
                if (field != null)
                    return Convert.ToInt32(field.GetValue(director));
            }
            catch { }

            return 0;
        }

        // ------------------------------------------------------------
        // ACTIONS
        // ------------------------------------------------------------

        private void ActivateCollector(ExtractionPoint point, int number, bool canActivate)
        {
            if (!canActivate)
            {
                featureStatus = "Collector #" + number + " cannot be activated right now.";
                return;
            }

            try
            {
                point.OnClick();
                collectorListRefreshAt = 0f;
                featureStatus = "Collector #" + number + ": activation requested.";
            }
            catch (Exception ex)
            {
                featureStatus = "Collector #" + number + ": " + (ex.InnerException ?? ex).Message;
            }
        }

        private void TeleportToCollector(ExtractionPoint point, int number)
        {
            RefreshLocalPlayer(true);

            if (localPlayer == null || localPlayer.playerTransform == null)
            {
                featureStatus = "Local player not found.";
                return;
            }

            try
            {
                localPlayer.playerTransform.position = point.transform.position;
                featureStatus = "Teleported to collector #" + number + ".";
            }
            catch (Exception ex)
            {
                featureStatus = "Collector TP: " + ex.Message;
            }
        }

        private void SetCollectorState(ExtractionPoint point, int number, ExtractionPoint.State state)
        {
            RefreshHostState(true);

            if (!cachedHostOrSolo)
            {
                featureStatus = "Changing collector state is available only in host or solo mode.";
                return;
            }

            try
            {
                if (SemiFunc.IsMultiplayer())
                {
                    PhotonView view = point.GetComponent<PhotonView>();
                    if (view == null)
                    {
                        featureStatus = "Collector #" + number + ": PhotonView not found.";
                        return;
                    }

                    // Same call the game uses internally; MasterOnlyRPC accepts it from the host.
                    view.RPC("StateSetRPC", RpcTarget.All, new object[] { state });
                }
                else
                {
                    point.StateSetRPC(state, default(PhotonMessageInfo));
                }

                collectorListRefreshAt = 0f;
                featureStatus = "Collector #" + number + " -> " + state + ".";
            }
            catch (Exception ex)
            {
                featureStatus = "Collector #" + number + " state: " + (ex.InnerException ?? ex).Message;
            }
        }

        private void SetCollectorLock(ExtractionPoint point, int number, bool locked)
        {
            try
            {
                point.UpdateLock(locked);
                collectorListRefreshAt = 0f;
                featureStatus = "Collector #" + number + (locked ? " locked" : " unlocked") + " (local).";
            }
            catch (Exception ex)
            {
                featureStatus = "Collector #" + number + " lock: " + (ex.InnerException ?? ex).Message;
            }
        }
    }
}