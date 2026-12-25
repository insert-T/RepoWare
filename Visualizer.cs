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

namespace RepoInsighware
{
    public partial class MainController
    {
        // ============================================================
        // VISUALIZER — SETTINGS & STATE
        // ============================================================

        private bool visualizerCartHud = true;
        private bool cartHudDangerBar = true;
        private float cartHudMaxDistance = 35f;

        private bool sessionStatsEnabled = true;
        private bool sessionStatsAnimate = true;

        private const float VisualizerCartCardHeight = 118f;
        private const float VisualizerStatsCardHeight = 104f;
        private const float VisualizerIslandCardHeight = 82f;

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
        private string statsTimeText = "00:00";
        private string statsFpsText = "0";
        private string statsPingText = "0";
        private string statsCartText = "$0";

        private GUIStyle visualizerHudStyle;
        private GUIStyle statsLabelStyle;
        private GUIStyle statsValueStyle;
        private GUIStyle statsMoneyStyle;

        private static readonly Color VisualizerDangerGood = new Color(0.48f, 0.88f, 0.58f, 1f);
        private static readonly Color VisualizerDangerMid = new Color(0.98f, 0.74f, 0.32f, 1f);
        private static readonly Color VisualizerDangerBad = new Color(0.96f, 0.38f, 0.34f, 1f);
        private static readonly Color VisualizerMoneyGold = new Color(0.96f, 0.80f, 0.45f, 1f);

        private float GetVisualizerContentHeight()
        {
            return 49f + VisualizerCartCardHeight + 12f +
                   VisualizerStatsCardHeight + 12f +
                   VisualizerIslandCardHeight + 12f +
                   EspWorldVisualCardHeight + 8f + 39f;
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
                "Cart HUD, session stats and world-space indicators.");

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

            Rect statsCard = new Rect(area.x, y, area.width, VisualizerStatsCardHeight);
            DrawCard(statsCard, "SESSION STATS");
            DrawToggle(new Rect(statsCard.x + 12f, statsCard.y + 35f, statsCard.width - 24f, 20f),
                "Show Session Plaque", ref sessionStatsEnabled);
            DrawToggle(new Rect(statsCard.x + 12f, statsCard.y + 57f, statsCard.width - 24f, 20f),
                "Count-Up Animation", ref sessionStatsAnimate);
            GUI.Label(new Rect(statsCard.x + 12f, statsCard.y + 82f, statsCard.width - 24f, 18f),
                "Drag the plaque anywhere while the menu is open.", featureStatusStyle);
            y += VisualizerStatsCardHeight + 12f;

            Rect islandCard = new Rect(area.x, y, area.width, VisualizerIslandCardHeight);
            DrawCard(islandCard, "ISLAND");
            bool islandWasEnabled = islandEnabled;
            DrawToggle(new Rect(islandCard.x + 12f, islandCard.y + 35f, islandCard.width - 24f, 20f),
                "Show Island", ref islandEnabled);
            if (islandWasEnabled != islandEnabled)
                MarkUiCfgDirty();
            GUI.Label(new Rect(islandCard.x + 12f, islandCard.y + 60f, islandCard.width - 24f, 18f),
                "Drag to move. Press its gear to choose what it shows.", featureStatusStyle);
            y += VisualizerIslandCardHeight + 12f;

            // Moved from Overview: noise indicator + enemy trajectory card.
            DrawWorldVisualsCard(new Rect(area.x, y, area.width, EspWorldVisualCardHeight));
            y += EspWorldVisualCardHeight + 12f;

            DrawStatus(area, y - area.y + 8f);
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
            // Hidden renderers never drive a visual ring: their bounds may sit
            // anywhere (old LODs, parked decorations, disabled shadow meshes).
            if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy)
                return false;
            if (meshOnly && !(renderer is MeshRenderer) && !(renderer is SkinnedMeshRenderer))
                return false;
            return true;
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
            // Inside each mode only renderers that belong to THIS object count:
            // either their bounds contain the live physics centre (the normal
            // case - the mesh surrounds its own centre of mass), or they are the
            // nearest renderer within 1.25 m of it. Floor decals, shadow quads
            // and other secondary renderers used to be unioned in blindly, which
            // dragged every ring down to one fixed height under elevated items.
            for (int mode = 0; mode < 2; mode++)
            {
                bool meshOnly = mode == 0;

                // 1) renderers whose bounds contain the live centre.
                bool unionAny = false;
                for (int i = 0; i < renderers.Length; i++)
                {
                    Renderer renderer = renderers[i];
                    if (!IsRingRendererUsable(renderer, meshOnly))
                        continue;

                    Bounds rendererBounds = renderer.bounds;
                    if (!RingBoundsContainPoint(rendererBounds, liveCenter, 0.12f))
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

                // 2) centre outside the mesh (odd shapes): nearest renderer wins.
                float bestSqr = 1.25f * 1.25f;
                bool found = false;
                for (int i = 0; i < renderers.Length; i++)
                {
                    Renderer renderer = renderers[i];
                    if (!IsRingRendererUsable(renderer, meshOnly))
                        continue;

                    Bounds rendererBounds = renderer.bounds;
                    Vector3 delta = rendererBounds.center - liveCenter;
                    float sqr = delta.x * delta.x + delta.y * delta.y + delta.z * delta.z;
                    if (sqr > bestSqr)
                        continue;

                    if (!found)
                    {
                        bounds = rendererBounds;
                        found = true;
                    }
                    else
                    {
                        bounds.Encapsulate(rendererBounds);
                    }
                }

                if (found)
                    return true;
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

            EnsureVisualizerStyles();
            float now = Time.unscaledTime;
            if (!statsWasEnabled)
            {
                statsWasEnabled = true;
                statsAnimStart = now;
            }

            float animT = sessionStatsAnimate
                ? Mathf.Clamp01((now - statsAnimStart) / 0.85f)
                : 1f;
            float ease = Anim.EaseOutCubic(animT);
            if (ease <= 0.001f)
                return;

            float countEase = sessionStatsAnimate ? ease : 1f;
            float sessionSeconds = statsSessionStart >= 0f ? now - statsSessionStart : 0f;
            int shownSeconds = Mathf.FloorToInt(sessionSeconds * countEase);
            int shownFps = Mathf.RoundToInt(statsFpsSmooth * countEase);

            int ping = 0;
            try { ping = PhotonNetwork.GetPing(); } catch { ping = 0; }
            int shownPing = Mathf.RoundToInt(ping * countEase);
            int shownCart = Mathf.RoundToInt(visualizerCartHudValue * countEase);

            if (shownSeconds != statsCacheSeconds || shownFps != statsCacheFps ||
                shownPing != statsCachePing || shownCart != statsCacheCart)
            {
                statsCacheSeconds = shownSeconds;
                statsCacheFps = shownFps;
                statsCachePing = shownPing;
                statsCacheCart = shownCart;

                int minutes = shownSeconds / 60;
                int seconds = shownSeconds % 60;
                statsTimeText = minutes.ToString("00") + ":" + seconds.ToString("00");
                statsFpsText = shownFps.ToString();
                statsPingText = shownPing.ToString();
                statsCartText = "$" + shownCart.ToString("N0");
            }

            const float plaqueWidth = 178f;
            const float plaqueHeight = 60f;
            // Placed by the user (Island.cs); slides in from the nearer side of the screen.
            Rect plaque = plaquePlace.GetRect(plaqueWidth, plaqueHeight);
            plaque.x += (1f - ease) * (plaque.center.x > Screen.width * 0.5f ? 10f : -10f);

            int parts = EspMask.Split(new Rect(plaque.x, plaque.y, plaque.width, plaque.height + 1f));
            for (int i = 0; i < parts; i++)
            {
                EspMask.Enter(i);
                DrawSessionStatsContent(plaque, ease);
                EspMask.Leave();
            }
        }

        private void DrawSessionStatsContent(Rect plaque, float ease)
        {
            Color previous = GUI.color;

            if (panelBackground != null)
            {
                GUI.color = new Color(0f, 0f, 0f, 0.25f * ease);
                DrawRoundedSurface(
                    new Rect(plaque.x, plaque.y + 1f, plaque.width, plaque.height),
                    panelBackground);
                GUI.color = new Color(1f, 1f, 1f, 0.62f * ease);
                DrawRoundedSurface(plaque, panelBackground);
            }
            else
            {
                GUI.color = new Color(0.02f, 0.03f, 0.05f, 0.62f * ease);
                GUI.DrawTexture(plaque, Texture2D.whiteTexture, ScaleMode.StretchToFill, true);
            }

            GUI.color = new Color(1f, 1f, 1f, ease);
            GUI.Label(new Rect(plaque.x + 12f, plaque.y + 5f, 70f, 16f),
                "SESSION", statsLabelStyle ?? bodyStyle);
            GUI.Label(new Rect(plaque.xMax - 82f, plaque.y + 4f, 70f, 18f),
                statsTimeText, statsValueStyle ?? bodyStyle);

            GUI.Label(new Rect(plaque.x + 12f, plaque.y + 23f, 44f, 16f),
                "FPS", statsLabelStyle ?? bodyStyle);
            GUI.Label(new Rect(plaque.x + 56f, plaque.y + 22f, 42f, 18f),
                statsFpsText, statsValueStyle ?? bodyStyle);
            GUI.Label(new Rect(plaque.x + 102f, plaque.y + 23f, 44f, 16f),
                "PING", statsLabelStyle ?? bodyStyle);
            GUI.Label(new Rect(plaque.xMax - 52f, plaque.y + 22f, 40f, 18f),
                statsPingText, statsValueStyle ?? bodyStyle);

            GUI.Label(new Rect(plaque.x + 12f, plaque.y + 41f, 70f, 16f),
                "IN CART", statsLabelStyle ?? bodyStyle);
            GUI.Label(new Rect(plaque.xMax - 92f, plaque.y + 40f, 80f, 18f),
                statsCartText, statsMoneyStyle ?? bodyStyle);

            DrawPlaqueOutline(plaque, ease);
            GUI.color = previous;
        }
    }
}
