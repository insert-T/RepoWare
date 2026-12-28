// Visualizer.cs — partial class extension for MainController
// VISUAL → Visualizer tab: Cart HUD over the physical cart, a small
// translucent session-stats plaque, and the (moved here) World Visuals card.
//
// Everything here is client-side drawing only. Cart discovery and values are
// cached (search ~0.8 s, value reads ~0.2 s). The ring-bounds helpers at the
// bottom (IsRingRendererUsable / RingBoundsContainPoint / TryGetValuableRingBounds)
// remain because the ESP tab's item ground rings (espItemRing) measure each
// item's renderer bounds with them.

using HarmonyLib;
using Insightware.Styles;
using Photon.Pun;
using RepoInsighware.Design;
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;

namespace RepoInsighware
{
    public partial class MainController
    {
        // ============================================================
        // VISUALIZER — SETTINGS & STATE
        // ============================================================

        private bool visualizerCartHud = false;
        private bool cartHudDangerBar = true;
        private float cartHudMaxDistance = 35f;

        private bool sessionStatsEnabled = false;
        // Count-up animation is always on - no user toggle (design decision).
        private const bool sessionStatsAnimate = true;

        // Session Plaque gear settings: which fields the plaque shows, a
        // compact one-line mode and the plaque opacity.
        private bool plaqueShowTime = true;
        private bool plaqueShowFps = true;
        private bool plaqueShowPing = true;
        private bool plaqueShowCart = true;
        private bool plaqueShowKills;
        private bool plaqueShowDeaths;
        private bool plaqueCompact;
        private float plaqueOpacity = 1f;
        private bool plaqueDrawerOpen;
        private float plaqueDrawerT;
        private float plaqueGearHover;

        // Session counters for the KILLS / DEATHS plaque fields. Kills count
        // monsters that died while the game ran (polled gently from the same
        // list the Enemies tab uses); deaths count the local player's deaths.
        private int sessionKills;
        private int sessionDeaths;
        private float sessionKillPollTimer;
        private int sessionKillPollEpoch = -1;
        private readonly HashSet<int> sessionSeenEnemyIds = new HashSet<int>();
        private readonly HashSet<int> sessionCountedDeadIds = new HashSet<int>();

        private const float VisualizerCartCardHeight = 118f;
        // One card owns both overlay controls. The plaque drawer expands this
        // card instead of making a second card overlap it.
        private const float VisualizerOverlayCardHeight = 139f;
        private const float VisualizerPlaqueDrawerHeight = 126f;

        // Cart cache (PhysGrabCart is read through reflection by type name so a
        // renamed game class degrades to "no HUD" instead of breaking the build).
        private Component[] visualizerCartComponents;
        private Transform[] visualizerCartTransforms;
        private Rigidbody[] visualizerCartBodies;
        private int visualizerNearestCartIndex = -1;
        private int visualizerCartHudValue;
        private string visualizerCartHudText = "$0";
        private int visualizerCartHudTextValue = -1;
        private float visualizerCartSearchTimer;
        private float visualizerCartValueTimer;
        private FieldInfo visualizerCartHaulField;
        private bool visualizerCartHaulFieldSearched;

        // Session stats state.
        private float statsSessionStart = -1f;
        private float statsFpsSmooth = 60f;
        private bool statsWasEnabled;
        private float statsAnimStart;
        private int statsCacheSeconds = -1;
        private int statsCacheFps = -1;
        private int statsCachePing = -1;
        private int statsCacheCart = -1;
        private int statsCacheKills = -1;
        private int statsCacheDeaths = -1;
        private string statsTimeText = "00:00";
        private string statsFpsText = "0";
        private string statsPingText = "0";
        private string statsCartText = "$0";
        private string statsKillsText = "0";
        private string statsDeathsText = "0";

        // One plaque line: label on the left, value on the right.
        private struct PlaqueRow
        {
            public string Label;
            public string Value;
            public bool Money;
        }

        private GUIStyle visualizerHudStyle;
        private GUIStyle statsLabelStyle;
        private GUIStyle statsValueStyle;
        private readonly GUIContent statsCompactContent = new GUIContent();
        private GUIStyle statsMoneyStyle;

        private static readonly Color VisualizerDangerGood = new Color(0.48f, 0.88f, 0.58f, 1f);
        private static readonly Color VisualizerDangerMid = new Color(0.98f, 0.74f, 0.32f, 1f);
        private static readonly Color VisualizerDangerBad = new Color(0.96f, 0.38f, 0.34f, 1f);
        private static readonly Color VisualizerMoneyGold = new Color(0.96f, 0.80f, 0.45f, 1f);

        private float GetVisualizerContentHeight()
        {
            // Keep this sequence identical to DrawVisualizerTab(). In particular,
            // the drawer belongs to the combined overlays card, not to a separate
            // stats card whose height could drift from the following card.
            float y = 49f + VisualizerCartCardHeight + 12f;
            y += VisualizerOverlayCardHeight +
                 VisualizerPlaqueDrawerHeight * Anim.Smooth01(plaqueDrawerT) + 12f;
            y += EspWorldVisualCardHeight + 12f;
            return y + 8f + 28f + 8f; // status top, status height, bottom padding
        }

        private void EnsureVisualizerStyles()
        {
            if (visualizerHudStyle != null && statsLabelStyle != null &&
                statsValueStyle != null && statsMoneyStyle != null)
                return;

            GUIStyle hudBase = bodyStyle ?? GUI.skin.label;
            visualizerHudStyle = new GUIStyle(hudBase)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = 14,
                fontStyle = FontStyle.Bold,
                wordWrap = false,
                clipping = TextClipping.Clip,
                padding = new RectOffset(0, 0, 0, 0),
                margin = new RectOffset(0, 0, 0, 0)
            };
            visualizerHudStyle.normal.textColor = Color.white;

            GUIStyle labelBase = featureStatusStyle ?? hudBase;
            statsLabelStyle = new GUIStyle(labelBase)
            {
                alignment = TextAnchor.MiddleLeft,
                fontSize = 10,
                fontStyle = FontStyle.Normal,
                wordWrap = false,
                clipping = TextClipping.Clip,
                padding = new RectOffset(0, 0, 0, 0),
                margin = new RectOffset(0, 0, 0, 0)
            };
            statsLabelStyle.normal.textColor = UIThemeStyleRender.TextMuted;

            statsValueStyle = new GUIStyle(labelBase)
            {
                alignment = TextAnchor.MiddleRight,
                fontSize = 12,
                fontStyle = FontStyle.Bold,
                wordWrap = false,
                clipping = TextClipping.Clip,
                padding = new RectOffset(0, 0, 0, 0),
                margin = new RectOffset(0, 0, 0, 0)
            };
            statsValueStyle.normal.textColor = UIThemeStyleRender.TextHeader;

            statsMoneyStyle = new GUIStyle(statsValueStyle);
            statsMoneyStyle.normal.textColor = VisualizerMoneyGold;
        }

        // ============================================================
        // VISUALIZER — PER-FRAME TRACKING (Update)
        // ============================================================

        private void UpdateVisualizerTracking(float dt)
        {
            if (statsSessionStart < 0f)
            {
                statsSessionStart = Time.unscaledTime;
                statsFpsSmooth = dt > 0f ? 1f / dt : 60f;
            }
            else if (dt > 0f)
            {
                float instantFps = 1f / dt;
                float blend = 1f - Mathf.Exp(-dt * 2f);
                statsFpsSmooth += (instantFps - statsFpsSmooth) * blend;
            }

            // Reset here, not in DrawSessionStatsPlaque(): that is never called while the
            // plaque is hidden. Makes the entrance animation replay on every re-enable.
            if (!sessionStatsEnabled)
                statsWasEnabled = false;

            // Session Plaque gear drawer (eased, frame-rate independent).
            plaqueDrawerT = Approach(plaqueDrawerT, plaqueDrawerOpen ? 1f : 0f, 11f, Mathf.Min(dt, 0.05f));

            // KILLS counter: gentle poll, only while the plaque shows the field.
            if (sessionStatsEnabled && plaqueShowKills)
                TickSessionKillPoll(dt);

            if (!visualizerCartHud && !sessionStatsEnabled &&
                !IslandWants(IslandCart))
                return;

            visualizerCartSearchTimer -= dt;
            if (visualizerCartSearchTimer <= 0f)
            {
                visualizerCartSearchTimer = 1.25f;
                RefreshVisualizerCarts();
            }

            visualizerCartValueTimer -= dt;
            if (visualizerCartValueTimer <= 0f)
            {
                visualizerCartValueTimer = 0.2f;
                ReadVisualizerCartValues();
            }
        }

        private void RefreshVisualizerCarts()
        {
            List<PhysGrabCart> found = sceneCarts.Get();
            int count = 0;
            for (int i = 0; i < found.Count; i++)
            {
                PhysGrabCart component = found[i];
                if (component != null && component.gameObject.activeInHierarchy)
                    count++;
            }

            if (count == 0)
            {
                visualizerCartComponents = null;
                visualizerCartTransforms = null;
                visualizerCartBodies = null;
                visualizerNearestCartIndex = -1;
                visualizerCartHudValue = 0;
                return;
            }

            Component[] components = new Component[count];
            Transform[] transforms = new Transform[count];
            Rigidbody[] bodies = new Rigidbody[count];
            int slot = 0;
            for (int i = 0; i < found.Count; i++)
            {
                PhysGrabCart component = found[i];
                if (component == null || !component.gameObject.activeInHierarchy)
                    continue;

                components[slot] = component;
                transforms[slot] = component.transform;
                Rigidbody body = component.GetComponent<Rigidbody>();
                if (body == null)
                    body = component.GetComponentInChildren<Rigidbody>(true);
                bodies[slot] = body;
                slot++;
            }

            visualizerCartComponents = components;
            visualizerCartTransforms = transforms;
            visualizerCartBodies = bodies;
            visualizerNearestCartIndex = -1;
            ReadVisualizerCartValues();
        }

        private void ReadVisualizerCartValues()
        {
            if (visualizerCartTransforms == null || visualizerCartTransforms.Length == 0)
            {
                visualizerNearestCartIndex = -1;
                visualizerCartHudValue = 0;
                return;
            }

            if (!visualizerCartHaulFieldSearched)
            {
                visualizerCartHaulFieldSearched = true;
                string[] candidateNames = { "haulCurrent", "haulValueCurrent", "currentHaul", "haulValue" };
                for (int i = 0; i < candidateNames.Length && visualizerCartHaulField == null; i++)
                {
                    try
                    {
                        visualizerCartHaulField =
                            GetCachedField(typeof(PhysGrabCart), candidateNames[i]);
                    }
                    catch { }
                }
            }

            Vector3 origin = localPlayer != null
                ? localPlayer.transform.position
                : (Camera.main != null ? Camera.main.transform.position : Vector3.zero);

            int nearest = -1;
            float bestDistance = float.MaxValue;
            for (int i = 0; i < visualizerCartTransforms.Length; i++)
            {
                Transform cartTransform = visualizerCartTransforms[i];
                if (cartTransform == null)
                    continue;

                float distance = Vector3.Distance(origin, cartTransform.position);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    nearest = i;
                }
            }

            visualizerNearestCartIndex = nearest;
            visualizerCartHudValue = 0;
            if (nearest < 0)
                return;

            if (visualizerCartHaulField != null &&
                visualizerCartComponents != null &&
                nearest < visualizerCartComponents.Length &&
                visualizerCartComponents[nearest] != null)
            {
                try
                {
                    object raw = visualizerCartHaulField.GetValue(visualizerCartComponents[nearest]);
                    if (raw != null)
                        visualizerCartHudValue = Convert.ToInt32(raw);
                }
                catch { }
                return;
            }

            // Fallback only (game renamed the haul field): sum cached valuable
            // targets sitting inside the nearest cart's footprint.
            Transform nearestTransform = visualizerCartTransforms[nearest];
            float total = 0f;
            for (int i = 0; i < itemEspTargets.Count; i++)
            {
                ItemEspTarget target = itemEspTargets[i];
                if (target == null || target.Valuable == null || target.Root == null)
                    continue;

                Vector3 position = target.Root.transform.position;
                float dx = position.x - nearestTransform.position.x;
                float dz = position.z - nearestTransform.position.z;
                if (dx * dx + dz * dz < 2.9f)
                    total += target.Value;
            }
            visualizerCartHudValue = Mathf.RoundToInt(total);
        }

        // ============================================================
        // VISUALIZER — TAB
        // ============================================================

        private void DrawVisualizerTab(Rect area)
        {
            DrawPageHeader(
                area,
                "Visualizer",
                "Cart HUD, overlays and world-space indicators.");

            float y = area.y + 49f;

            Rect cartCard = new Rect(area.x, y, area.width, VisualizerCartCardHeight);
            DrawCard(cartCard, "CART HUD");
            DrawToggle(new Rect(cartCard.x + 12f, cartCard.y + 35f, cartCard.width - 24f, 20f),
                "Show Cart HUD", ref visualizerCartHud);
            DrawToggle(new Rect(cartCard.x + 12f, cartCard.y + 57f, cartCard.width - 24f, 20f),
                "Danger Speed Bar", ref cartHudDangerBar);
            DrawSlider(
                new Rect(cartCard.x + 12f, cartCard.y + 82f, cartCard.width - 24f, 22f),
                0f, "Range", ref cartHudMaxDistance, 8f, 60f, "0m");
            y += VisualizerCartCardHeight + 12f;

            float plaqueT = Anim.Smooth01(plaqueDrawerT);
            float plaqueExtra = VisualizerPlaqueDrawerHeight * plaqueT;

            // Session Plaque and Island are two overlay controls in one card.
            // The island row moves with the plaque drawer, so the card never
            // overlaps the next section and both controls keep their own row.
            Rect overlaysCard = new Rect(
                area.x, y, area.width, VisualizerOverlayCardHeight + plaqueExtra);
            DrawCard(overlaysCard, "OVERLAYS");

            Rect plaqueRow = new Rect(
                overlaysCard.x + 12f, overlaysCard.y + 35f, overlaysCard.width - 24f, 20f);
            DrawToggle(new Rect(plaqueRow.x, plaqueRow.y, plaqueRow.width - 26f, 20f),
                "Show Session Plaque", ref sessionStatsEnabled);
            if (DrawGearButton(
                    new Rect(plaqueRow.xMax - 20f, plaqueRow.y, 20f, 20f),
                    ref plaqueGearHover, plaqueT))
            {
                plaqueDrawerOpen = !plaqueDrawerOpen;
                featureStatus = plaqueDrawerOpen
                    ? "Session Plaque settings opened."
                    : "Session Plaque settings closed.";
            }

            if (plaqueT > 0.004f)
                DrawPlaqueDrawer(overlaysCard, plaqueRow.y + 20f, plaqueT);

            GUI.Label(
                new Rect(overlaysCard.x + 12f, overlaysCard.y + 57f + plaqueExtra,
                    overlaysCard.width - 24f, 18f),
                Loc.T("Drag the plaque anywhere while the menu is open."),
                featureStatusStyle);

            float islandRowY = overlaysCard.y + 88f + plaqueExtra;
            bool islandWasEnabled = islandEnabled;
            DrawToggle(
                new Rect(overlaysCard.x + 12f, islandRowY, overlaysCard.width - 24f, 20f),
                "Show Island", ref islandEnabled);
            if (islandWasEnabled != islandEnabled)
                MarkUiCfgDirty();
            GUI.Label(
                new Rect(overlaysCard.x + 12f, islandRowY + 25f,
                    overlaysCard.width - 24f, 18f),
                Loc.T("Drag to move. Press its gear to choose what it shows."),
                featureStatusStyle);

            y += VisualizerOverlayCardHeight + plaqueExtra + 12f;

            // Moved from Overview: noise indicator + enemy trajectory card.
            DrawWorldVisualsCard(new Rect(area.x, y, area.width, EspWorldVisualCardHeight));
            y += EspWorldVisualCardHeight + 12f;

            DrawStatus(area, y - area.y + 8f);
        }

        // Session Plaque gear drawer: field checkboxes in two columns, the
        // compact one-line mode and the plaque opacity.
        private void DrawPlaqueDrawer(Rect card, float top, float t)
        {
            DrawGearDrawerHost(card, top, t, VisualizerPlaqueDrawerHeight, sessionStatsEnabled, (slide, width) =>
            {
                float col = (width - 24f - 10f) * 0.5f;
                float x2 = 12f + col + 10f;
                DrawToggle(new Rect(12f, 5f + slide, col, 20f), "Session Time", ref plaqueShowTime);
                DrawToggle(new Rect(x2, 5f + slide, col, 20f), "FPS", ref plaqueShowFps);
                DrawToggle(new Rect(12f, 27f + slide, col, 20f), "Ping", ref plaqueShowPing);
                DrawToggle(new Rect(x2, 27f + slide, col, 20f), "Loot Value", ref plaqueShowCart);
                DrawToggle(new Rect(12f, 49f + slide, col, 20f), "Kills", ref plaqueShowKills);
                DrawToggle(new Rect(x2, 49f + slide, col, 20f), "Deaths", ref plaqueShowDeaths);
                DrawToggle(new Rect(12f, 73f + slide, width - 24f, 20f), "Compact Mode", ref plaqueCompact);
                DrawSlider(new Rect(12f, 99f + slide, width - 24f, 22f), 0f, "Opacity", ref plaqueOpacity, 0.2f, 1f, "0.00");
            });
        }

        // KILLS counts monsters that died while the game ran this session. The
        // list is polled gently (every 0.7 s) from the same source the Enemies
        // tab uses; only a live -> dead transition of a seen enemy counts.
        private void TickSessionKillPoll(float dt)
        {
            if (sessionKillPollEpoch != sceneEpoch)
            {
                sessionKillPollEpoch = sceneEpoch;
                sessionSeenEnemyIds.Clear();
                sessionCountedDeadIds.Clear();
            }

            sessionKillPollTimer -= dt;
            if (sessionKillPollTimer > 0f)
                return;
            sessionKillPollTimer = 0.7f;

            EnemyDirector director = EnemyDirector.instance;
            if (director == null || director.enemiesSpawned == null)
                return;

            for (int i = 0; i < director.enemiesSpawned.Count; i++)
            {
                EnemyParent parent = director.enemiesSpawned[i];
                if (parent == null)
                    continue;

                Enemy enemy = GetEnemyFromParent(parent);
                if (enemy == null)
                    continue;

                object health = ReadMemberObject(enemy, "Health");
                if (health == null)
                    continue;

                int id = parent.GetInstanceID();
                bool dead = ReadMemberObject(health, "dead") is bool d && d;
                if (!dead)
                {
                    if (sessionSeenEnemyIds.Count < 4096)
                        sessionSeenEnemyIds.Add(id);
                }
                else if (!sessionCountedDeadIds.Contains(id))
                {
                    if (sessionSeenEnemyIds.Contains(id))
                        sessionKills++;
                    if (sessionCountedDeadIds.Count < 4096)
                        sessionCountedDeadIds.Add(id);
                }
            }
        }

        // ============================================================
        // VISUALIZER — CART HUD OVERLAY
        // ============================================================

        private void DrawCartHudOverlay()
        {
            if (!EspShouldDraw() || !visualizerCartHud)
                return;

            Transform[] transforms = visualizerCartTransforms;
            int index = visualizerNearestCartIndex;
            if (transforms == null || index < 0 || index >= transforms.Length ||
                transforms[index] == null || visualizerCartHudValue <= 0)
                return;

            Camera cam = GetEspCamera();
            if (cam == null || !cam.isActiveAndEnabled)
                return;

            Vector3 cartPosition = transforms[index].position;
            Vector3 origin = localPlayer != null
                ? localPlayer.transform.position
                : cam.transform.position;
            float distance = Vector3.Distance(origin, cartPosition);
            if (distance > cartHudMaxDistance || distance < 0.01f)
                return;

            int cartId = transforms[index].GetInstanceID();
            Vector3 anchor = FollowEsp(cartId, cartPosition) + Vector3.up * 1.45f;
            Vector3 viewport = EspWorldToViewport(cam, anchor);
            if (viewport.z <= 0f ||
                viewport.x < -0.05f || viewport.x > 1.05f ||
                viewport.y < -0.05f || viewport.y > 1.05f)
                return;

            EnsureVisualizerStyles();

            float fadeStart = cartHudMaxDistance * 0.62f;
            float fade = 1f - Mathf.Clamp01((distance - fadeStart) /
                Mathf.Max(0.01f, cartHudMaxDistance - fadeStart));
            float alpha = Mathf.Lerp(0.35f, 0.92f, fade);

            float plaqueWidth = 102f;
            float plaqueHeight = cartHudDangerBar ? 32f : 26f;
            int meters;
            Vector2 screenPos = SnapEsp(cartId, EspKindCart, EspViewportToScreen(viewport), distance, out meters);
            float screenX = Mathf.Clamp(screenPos.x,
                plaqueWidth * 0.5f + 8f, Screen.width - plaqueWidth * 0.5f - 8f);
            float screenY = Mathf.Clamp(screenPos.y,
                plaqueHeight * 0.5f + 8f, Screen.height - plaqueHeight * 0.5f - 8f);
            Rect plaque = new Rect(
                screenX - plaqueWidth * 0.5f,
                screenY - plaqueHeight * 0.5f,
                plaqueWidth,
                plaqueHeight);

            if (visualizerCartHudTextValue != visualizerCartHudValue)
            {
                visualizerCartHudTextValue = visualizerCartHudValue;
                visualizerCartHudText = "$" + visualizerCartHudValue.ToString("N0");
            }

            Rigidbody body = cartHudDangerBar && visualizerCartBodies != null && index < visualizerCartBodies.Length
                ? visualizerCartBodies[index]
                : null;

            int parts = EspMask.Split(new Rect(plaque.x, plaque.y, plaque.width, plaque.height + 1f));
            for (int i = 0; i < parts; i++)
            {
                EspMask.Enter(i);
                DrawCartHudPlaque(plaque, body, alpha);
                EspMask.Leave();
            }
        }

        private void DrawCartHudPlaque(Rect plaque, Rigidbody body, float alpha)
        {
            Color previous = GUI.color;

            if (popupBackground != null)
            {
                GUI.color = new Color(0f, 0f, 0f, 0.28f * alpha);
                DrawRoundedSurface(new Rect(plaque.x, plaque.y + 1f, plaque.width, plaque.height),
                    popupBackground);
                GUI.color = new Color(1f, 1f, 1f, 0.80f * alpha);
                DrawRoundedSurface(plaque, popupBackground);
            }
            else
            {
                GUI.color = new Color(0.02f, 0.03f, 0.05f, 0.80f * alpha);
                GUI.DrawTexture(plaque, Texture2D.whiteTexture, ScaleMode.StretchToFill, true);
            }

            GUI.color = new Color(1f, 1f, 1f, alpha);
            GUI.Label(
                new Rect(plaque.x + 4f, plaque.y + (cartHudDangerBar ? -2f : 0f),
                    plaque.width - 8f, plaque.height - (cartHudDangerBar ? 4f : 0f)),
                visualizerCartHudText,
                visualizerHudStyle ?? bodyStyle);

            if (cartHudDangerBar)
            {
                float speed = body != null ? body.velocity.magnitude : 0f;
                float danger = Mathf.Clamp01((speed - 2.2f) / 3.8f);
                Color dangerColor = danger < 0.5f
                    ? Color.Lerp(VisualizerDangerGood, VisualizerDangerMid, danger * 2f)
                    : Color.Lerp(VisualizerDangerMid, VisualizerDangerBad, (danger - 0.5f) * 2f);

                Rect track = new Rect(plaque.x + 16f, plaque.yMax - 7f, plaque.width - 32f, 3f);
                GUI.color = new Color(1f, 1f, 1f, 0.16f * alpha);
                GUI.DrawTexture(track, Texture2D.whiteTexture, ScaleMode.StretchToFill, true);
                if (danger > 0.01f)
                {
                    GUI.color = new Color(dangerColor.r, dangerColor.g, dangerColor.b, 0.95f * alpha);
                    GUI.DrawTexture(
                        new Rect(track.x, track.y, track.width * danger, track.height),
                        Texture2D.whiteTexture, ScaleMode.StretchToFill, true);
                }
            }

            GUI.color = previous;
        }

        // ============================================================
        // VISUALIZER — RENDERER BOUNDS FOR GROUND RINGS
        // Shared measurement helpers: the ESP tab's item ground rings
        // (Items -> Ground -> 3D Ring) fit every ring to the renderers that
        // surround the object's live centre. The old standalone Valuable ring
        // feature that also used these helpers was removed on request.
        // ============================================================

        private static bool IsRingRendererUsable(Renderer renderer, bool meshOnly)
        {
            // Hidden and shadow-only renderers never drive ESP bounds or rings:
            // their bounds may sit anywhere (old LODs, parked decorations,
            // disabled shadow proxies, floor decals).
            if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy)
                return false;
            if (renderer.shadowCastingMode == ShadowCastingMode.ShadowsOnly)
                return false;
            if (meshOnly && !(renderer is MeshRenderer) && !(renderer is SkinnedMeshRenderer))
                return false;
            return true;
        }

        private static bool IsItemBoundsSane(Bounds bounds)
        {
            Vector3 c = bounds.center;
            Vector3 s = bounds.size;
            if (float.IsNaN(c.x) || float.IsNaN(c.y) || float.IsNaN(c.z) ||
                float.IsInfinity(c.x) || float.IsInfinity(c.y) || float.IsInfinity(c.z))
                return false;
            if (s.sqrMagnitude < 0.000001f)
                return false;
            // Reject oversized helper/decal/room volumes that do not represent a carryable item.
            return s.x <= 6f && s.y <= 6f && s.z <= 6f;
        }

        private static bool RingBoundsContainPoint(Bounds bounds, Vector3 point, float pad)
        {
            return point.x >= bounds.min.x - pad && point.x <= bounds.max.x + pad &&
                   point.y >= bounds.min.y - pad && point.y <= bounds.max.y + pad &&
                   point.z >= bounds.min.z - pad && point.z <= bounds.max.z + pad;
        }

        private static bool TryGetValuableRingBounds(ItemEspTarget target, Vector3 liveCenter, out Bounds bounds)
        {
            bounds = default(Bounds);
            if (target == null || target.Renderers == null)
                return false;

            Renderer[] renderers = target.Renderers;

            // Two modes: visible mesh geometry first, then any enabled renderer.
            // Inside each mode only sane renderers that belong to THIS object
            // count: either their bounds surround / sit tight around the live
            // physics centre, or (for offset pivots / odd shapes) the single
            // nearest usable renderer and its immediate sibling parts win.
            for (int mode = 0; mode < 2; mode++)
            {
                bool meshOnly = mode == 0;

                // 1) renderers whose bounds contain or closely hug the live centre.
                bool unionAny = false;
                const float tightSqr = 0.85f * 0.85f;
                for (int i = 0; i < renderers.Length; i++)
                {
                    Renderer renderer = renderers[i];
                    if (!IsRingRendererUsable(renderer, meshOnly))
                        continue;

                    Bounds rendererBounds = renderer.bounds;
                    if (!IsItemBoundsSane(rendererBounds))
                        continue;

                    Vector3 delta = rendererBounds.center - liveCenter;
                    float sqr = delta.x * delta.x + delta.y * delta.y + delta.z * delta.z;
                    if (!RingBoundsContainPoint(rendererBounds, liveCenter, 0.15f) && sqr > tightSqr)
                        continue;

                    if (!unionAny)
                    {
                        bounds = rendererBounds;
                        unionAny = true;
                    }
                    else
                    {
                        bounds.Encapsulate(rendererBounds);
                    }
                }

                if (unionAny)
                    return true;

                // 2) centre outside the mesh (odd shapes / offset prefab pivots):
                // find the true nearest usable renderer within 2.25 m, then union
                // its directly attached sibling meshes.
                float bestSqr = 2.25f * 2.25f;
                bool foundNearest = false;
                Bounds nearestBounds = default(Bounds);
                for (int i = 0; i < renderers.Length; i++)
                {
                    Renderer renderer = renderers[i];
                    if (!IsRingRendererUsable(renderer, meshOnly))
                        continue;

                    Bounds rendererBounds = renderer.bounds;
                    if (!IsItemBoundsSane(rendererBounds))
                        continue;

                    Vector3 delta = rendererBounds.center - liveCenter;
                    float sqr = delta.x * delta.x + delta.y * delta.y + delta.z * delta.z;
                    if (sqr > bestSqr)
                        continue;

                    bestSqr = sqr;
                    nearestBounds = rendererBounds;
                    foundNearest = true;
                }

                if (foundNearest)
                {
                    bounds = nearestBounds;
                    for (int i = 0; i < renderers.Length; i++)
                    {
                        Renderer renderer = renderers[i];
                        if (!IsRingRendererUsable(renderer, meshOnly))
                            continue;

                        Bounds rendererBounds = renderer.bounds;
                        if (!IsItemBoundsSane(rendererBounds))
                            continue;

                        if (RingBoundsContainPoint(nearestBounds, rendererBounds.center, 0.75f))
                            bounds.Encapsulate(rendererBounds);
                    }
                    return true;
                }
            }

            return false;
        }


        // ============================================================
        // VISUALIZER — SESSION STATS PLAQUE
        // ============================================================

        private void DrawSessionStatsPlaque()
        {
            if (!EspShouldDraw())
                return;

            // Every field can be switched off in the plaque gear; with nothing
            // left to show the plaque disappears entirely.
            bool anyField = plaqueShowTime || plaqueShowFps || plaqueShowPing ||
                            plaqueShowCart || plaqueShowKills || plaqueShowDeaths;
            if (!anyField)
                return;

            EnsureVisualizerStyles();
            float now = Time.unscaledTime;
            if (!statsWasEnabled)
            {
                statsWasEnabled = true;
                statsAnimStart = now;
            }

            float ease = Anim.EaseOutCubic(Mathf.Clamp01((now - statsAnimStart) / 0.85f));
            if (ease <= 0.001f)
                return;

            float countEase = ease;
            float sessionSeconds = statsSessionStart >= 0f ? now - statsSessionStart : 0f;
            int shownSeconds = Mathf.FloorToInt(sessionSeconds * countEase);
            int shownFps = Mathf.RoundToInt(statsFpsSmooth * countEase);

            int ping = 0;
            try { ping = PhotonNetwork.GetPing(); } catch { ping = 0; }
            int shownPing = Mathf.RoundToInt(ping * countEase);
            int shownCart = Mathf.RoundToInt(visualizerCartHudValue * countEase);
            int shownKills = Mathf.RoundToInt(sessionKills * countEase);
            int shownDeaths = Mathf.RoundToInt(sessionDeaths * countEase);

            if (shownSeconds != statsCacheSeconds || shownFps != statsCacheFps ||
                shownPing != statsCachePing || shownCart != statsCacheCart ||
                shownKills != statsCacheKills || shownDeaths != statsCacheDeaths)
            {
                statsCacheSeconds = shownSeconds;
                statsCacheFps = shownFps;
                statsCachePing = shownPing;
                statsCacheCart = shownCart;
                statsCacheKills = shownKills;
                statsCacheDeaths = shownDeaths;

                int minutes = shownSeconds / 60;
                int seconds = shownSeconds % 60;
                statsTimeText = minutes.ToString("00") + ":" + seconds.ToString("00");
                statsFpsText = shownFps.ToString();
                statsPingText = shownPing.ToString();
                statsCartText = "$" + shownCart.ToString("N0");
                statsKillsText = shownKills.ToString();
                statsDeathsText = shownDeaths.ToString();
            }

            // The visible rows, in a fixed order; the gear decides which exist.
            List<PlaqueRow> rows = new List<PlaqueRow>(6);
            if (plaqueShowTime)
                rows.Add(new PlaqueRow { Label = "SESSION", Value = statsTimeText });
            if (plaqueShowFps)
                rows.Add(new PlaqueRow { Label = "FPS", Value = statsFpsText });
            if (plaqueShowPing)
                rows.Add(new PlaqueRow { Label = "PING", Value = statsPingText });
            if (plaqueShowCart)
                rows.Add(new PlaqueRow { Label = "IN CART", Value = statsCartText, Money = true });
            if (plaqueShowKills)
                rows.Add(new PlaqueRow { Label = "KILLS", Value = statsKillsText });
            if (plaqueShowDeaths)
                rows.Add(new PlaqueRow { Label = "DEATHS", Value = statsDeathsText });

            if (rows.Count == 0)
                return;

            float alpha = ease * Mathf.Clamp01(plaqueOpacity);

            // Compact mode: one slim line of values instead of labelled rows.
            float plaqueWidth;
            float plaqueHeight;
            string compactText = null;
            if (plaqueCompact)
            {
                compactText = rows[0].Value;
                for (int i = 1; i < rows.Count; i++)
                    compactText += "  \u00B7  " + rows[i].Value;
                statsCompactContent.text = compactText;
                float textWidth = statsValueStyle != null
                    ? statsValueStyle.CalcSize(statsCompactContent).x
                    : 120f;
                plaqueWidth = Mathf.Clamp(textWidth + 26f, 90f, 320f);
                plaqueHeight = 26f;
            }
            else
            {
                plaqueWidth = 178f;
                plaqueHeight = 12f + rows.Count * 18f;
            }

            // Placed by the user (Island.cs); slides in from the nearer side of the screen.
            Rect plaque = plaquePlace.GetRect(plaqueWidth, plaqueHeight);
            plaque.x += (1f - ease) * (plaque.center.x > Screen.width * 0.5f ? 10f : -10f);

            int parts = EspMask.Split(new Rect(plaque.x, plaque.y, plaque.width, plaque.height + 1f));
            for (int i = 0; i < parts; i++)
            {
                EspMask.Enter(i);
                DrawSessionStatsContent(plaque, alpha, rows, compactText);
                EspMask.Leave();
            }
        }

        private void DrawSessionStatsContent(Rect plaque, float alpha, List<PlaqueRow> rows, string compactText)
        {
            Color previous = GUI.color;

            if (panelBackground != null)
            {
                GUI.color = new Color(0f, 0f, 0f, 0.25f * alpha);
                DrawRoundedSurface(
                    new Rect(plaque.x, plaque.y + 1f, plaque.width, plaque.height),
                    panelBackground);
                GUI.color = new Color(1f, 1f, 1f, 0.62f * alpha);
                DrawRoundedSurface(plaque, panelBackground);
            }
            else
            {
                GUI.color = new Color(0.02f, 0.03f, 0.05f, 0.62f * alpha);
                GUI.DrawTexture(plaque, Texture2D.whiteTexture, ScaleMode.StretchToFill, true);
            }

            if (compactText != null)
            {
                GUI.color = new Color(1f, 1f, 1f, alpha);
                GUI.Label(
                    new Rect(plaque.x + 13f, plaque.y + 3f, plaque.width - 26f, 20f),
                    compactText,
                    statsValueStyle ?? bodyStyle);
            }
            else
            {
                float rowY = plaque.y + 7f;
                for (int i = 0; i < rows.Count; i++)
                {
                    GUI.color = new Color(1f, 1f, 1f, alpha);
                    GUI.Label(new Rect(plaque.x + 12f, rowY, 80f, 16f),
                        Loc.T(rows[i].Label), statsLabelStyle ?? bodyStyle);
                    GUI.color = new Color(1f, 1f, 1f, alpha);
                    GUI.Label(new Rect(plaque.xMax - 92f, rowY - 1f, 80f, 18f),
                        rows[i].Value,
                        rows[i].Money
                            ? (statsMoneyStyle ?? bodyStyle)
                            : (statsValueStyle ?? bodyStyle));
                    rowY += 18f;
                }
            }

            DrawPlaqueOutline(plaque, alpha);
            GUI.color = previous;
        }
    }
}