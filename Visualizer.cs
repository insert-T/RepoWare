// Visualizer.cs — partial class extension for MainController
// VISUAL → Visualizer tab: Cart HUD over the physical cart, world-space rings
// under valuables, a small translucent session-stats plaque, and the
// (moved here) World Visuals card.
//
// Everything here is client-side drawing only. Cart discovery and values are
// cached (search ~0.8 s, value reads ~0.2 s); valuable rings use fresh
// renderer bounds on Repaint so they hug each object's real support height.

using HarmonyLib;
using Insightware.Styles;
using Photon.Pun;
using RepoInsighware.Design;
using System;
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

        private bool valuableRingEnabled = true;
        private float valuableRingMaxDistance = 30f;
        private float valuableRingMinValue = 250f;

        private bool sessionStatsEnabled = true;
        private bool sessionStatsAnimate = true;

        private const float VisualizerCartCardHeight = 118f;
        private const float VisualizerRingCardHeight = 132f;
        private const float VisualizerStatsCardHeight = 104f;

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
        private Type visualizerCartType;
        private bool visualizerCartTypeSearched;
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

        private readonly Vector3[] valuableRingScratchCenters = new Vector3[24];
        private readonly float[] valuableRingScratchRadii = new float[24];
        private readonly float[] valuableRingScratchAlphas = new float[24];
        private GUIStyle visualizerHudStyle;
        private GUIStyle statsLabelStyle;
        private GUIStyle statsValueStyle;
        private GUIStyle statsMoneyStyle;

        private static readonly Color VisualizerDangerGood = new Color(0.48f, 0.88f, 0.58f, 1f);
        private static readonly Color VisualizerDangerMid = new Color(0.98f, 0.74f, 0.32f, 1f);
        private static readonly Color VisualizerDangerBad = new Color(0.96f, 0.38f, 0.34f, 1f);
        private static readonly Color VisualizerMoneyGold = new Color(0.96f, 0.80f, 0.45f, 1f);
        private static readonly Color VisualizerRingDeepBlue = new Color(0.02f, 0.08f, 0.34f, 1f);
        private static readonly Color VisualizerRingBrightBlue = new Color(0.20f, 0.42f, 1.00f, 1f);
        private static readonly Color VisualizerRingWhite = new Color(0.94f, 0.97f, 1.00f, 1f);
        private static readonly Color VisualizerRingBlack = new Color(0.008f, 0.012f, 0.030f, 1f);

        private float GetVisualizerContentHeight()
        {
            return 49f + VisualizerCartCardHeight + 12f +
                   VisualizerRingCardHeight + 12f +
                   VisualizerStatsCardHeight + 12f +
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

            if (!visualizerCartHud && !valuableRingEnabled && !sessionStatsEnabled)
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
            if (!visualizerCartTypeSearched)
            {
                visualizerCartTypeSearched = true;
                try { visualizerCartType = AccessTools.TypeByName("PhysGrabCart"); }
                catch { visualizerCartType = null; }
            }

            if (visualizerCartType == null)
            {
                visualizerCartComponents = null;
                visualizerCartTransforms = null;
                visualizerCartBodies = null;
                visualizerNearestCartIndex = -1;
                visualizerCartHudValue = 0;
                return;
            }

            UnityEngine.Object[] found;
            try { found = UnityEngine.Object.FindObjectsOfType(visualizerCartType); }
            catch { return; }
            if (found == null || found.Length == 0)
            {
                visualizerCartComponents = null;
                visualizerCartTransforms = null;
                visualizerCartBodies = null;
                visualizerNearestCartIndex = -1;
                visualizerCartHudValue = 0;
                return;
            }

            int count = 0;
            for (int i = 0; i < found.Length; i++)
            {
                Component component = found[i] as Component;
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
            for (int i = 0; i < found.Length; i++)
            {
                Component component = found[i] as Component;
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
                            GetCachedField(visualizerCartType, candidateNames[i]);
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

        private bool IsInsideVisualizerCart(Vector3 worldPosition)
        {
            Transform[] carts = visualizerCartTransforms;
            if (carts == null)
                return false;

            for (int i = 0; i < carts.Length; i++)
            {
                Transform cart = carts[i];
                if (cart == null)
                    continue;

                float dx = worldPosition.x - cart.position.x;
                float dz = worldPosition.z - cart.position.z;
                if (dx * dx + dz * dz < 2.9f &&
                    Mathf.Abs(worldPosition.y - cart.position.y) < 2.2f)
                    return true;
            }

            return false;
        }

        // ============================================================
        // VISUALIZER — TAB
        // ============================================================

        private void DrawVisualizerTab(Rect area)
        {
            DrawPageHeader(
                area,
                "Visualizer",
                "Cart HUD, valuable rings, session stats and world-space indicators.");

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

            Rect ringCard = new Rect(area.x, y, area.width, VisualizerRingCardHeight);
            DrawCard(ringCard, "VALUABLE RINGS");
            DrawToggle(new Rect(ringCard.x + 12f, ringCard.y + 35f, ringCard.width - 24f, 20f),
                "Ground Rings Under Valuables", ref valuableRingEnabled);
            Rect ringSliders = new Rect(ringCard.x + 12f, ringCard.y + 60f, ringCard.width - 24f, 52f);
            DrawSlider(ringSliders, 0f, "Range", ref valuableRingMaxDistance, 10f, 60f, "0m");
            DrawSlider(ringSliders, 26f, "Min Value", ref valuableRingMinValue, 0f, 5000f, "$#,##0");
            y += VisualizerRingCardHeight + 12f;

            Rect statsCard = new Rect(area.x, y, area.width, VisualizerStatsCardHeight);
            DrawCard(statsCard, "SESSION STATS");
            DrawToggle(new Rect(statsCard.x + 12f, statsCard.y + 35f, statsCard.width - 24f, 20f),
                "Show Session Plaque", ref sessionStatsEnabled);
            DrawToggle(new Rect(statsCard.x + 12f, statsCard.y + 57f, statsCard.width - 24f, 20f),
                "Count-Up Animation", ref sessionStatsAnimate);
            GUI.Label(new Rect(statsCard.x + 12f, statsCard.y + 82f, statsCard.width - 24f, 18f),
                "Small translucent plaque in the bottom-left corner.", featureStatusStyle);
            y += VisualizerStatsCardHeight + 12f;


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

            Vector3 anchor = cartPosition + Vector3.up * 1.45f;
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
            float screenX = Mathf.Clamp(viewport.x * Screen.width,
                plaqueWidth * 0.5f + 8f, Screen.width - plaqueWidth * 0.5f - 8f);
            float screenY = Mathf.Clamp((1f - viewport.y) * Screen.height,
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

            Color previous = GUI.color;

            if (panelBackground != null)
            {
                GUI.color = new Color(0f, 0f, 0f, 0.28f * alpha);
                DrawRoundedSurface(new Rect(plaque.x, plaque.y + 1f, plaque.width, plaque.height),
                    panelBackground);
                GUI.color = new Color(1f, 1f, 1f, 0.80f * alpha);
                DrawRoundedSurface(plaque, panelBackground);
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
                Rigidbody body = visualizerCartBodies != null && index < visualizerCartBodies.Length
                    ? visualizerCartBodies[index]
                    : null;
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
        // VISUALIZER — VALUABLE GROUND RINGS
        // ============================================================

        private static bool TryGetValuableRingBounds(ItemEspTarget target, out Bounds bounds)
        {
            bounds = default(Bounds);
            if (target == null || target.Renderers == null)
                return false;

            Renderer[] renderers = target.Renderers;
            bool hasBounds = false;

            // Pass 0: visible mesh geometry only (most reliable footprint).
            // Pass 1: any enabled renderer. Pass 2: any active renderer.
            for (int pass = 0; pass < 3 && !hasBounds; pass++)
            {
                for (int i = 0; i < renderers.Length; i++)
                {
                    Renderer renderer = renderers[i];
                    if (renderer == null || !renderer.gameObject.activeInHierarchy)
                        continue;
                    if (pass < 2 && !renderer.enabled)
                        continue;
                    if (pass == 0 && !(renderer is MeshRenderer) && !(renderer is SkinnedMeshRenderer))
                        continue;

                    if (!hasBounds)
                    {
                        bounds = renderer.bounds;
                        hasBounds = true;
                    }
                    else
                    {
                        bounds.Encapsulate(renderer.bounds);
                    }
                }
            }

            return hasBounds;
        }

        private static Color GetValuableRingShimmerColor(float phase, float alpha)
        {
            float p = phase - Mathf.Floor(phase);
            Color color;
            if (p < 0.34f)
            {
                float s = p / 0.34f;
                s = s * s * (3f - 2f * s);
                color = Color.Lerp(VisualizerRingDeepBlue, VisualizerRingWhite, s);
            }
            else if (p < 0.54f)
            {
                color = Color.Lerp(VisualizerRingWhite, VisualizerRingBlack, (p - 0.34f) / 0.20f);
            }
            else if (p < 0.84f)
            {
                color = Color.Lerp(VisualizerRingBlack, VisualizerRingDeepBlue, (p - 0.54f) / 0.30f);
            }
            else
            {
                color = Color.Lerp(VisualizerRingDeepBlue, VisualizerRingBrightBlue, (p - 0.84f) / 0.16f);
            }

            color.a = Mathf.Clamp01(alpha);
            return color;
        }

        private static void DrawValuableRingFill3D(Vector3 baseCenter, float radius, float alpha, float now)
        {
            if (radius < 0.05f || alpha <= 0.004f)
                return;

            float pulse = 0.5f + 0.5f * Mathf.Sin(now * 2.7f);
            float mainRadius = radius * (1.02f + 0.06f * pulse);
            Vector3 mainCenter = new Vector3(
                baseCenter.x,
                baseCenter.y + 0.018f * Mathf.Sin(now * 2.1f),
                baseCenter.z);

            Color fillCenter = VisualizerRingDeepBlue;
            fillCenter.a = alpha * (0.07f + 0.05f * pulse);
            Color fillRim = VisualizerRingBrightBlue;
            fillRim.a = alpha * (0.13f + 0.07f * pulse);
            VisualDiscFill(mainCenter, mainRadius * 0.98f, fillCenter, fillRim);
        }

        private static void DrawValuableRingStroke3D(Vector3 baseCenter, float radius, float alpha, float now)
        {
            if (radius < 0.05f || alpha <= 0.004f)
                return;

            float pulse = 0.5f + 0.5f * Mathf.Sin(now * 2.7f);
            float mainRadius = radius * (1.02f + 0.06f * pulse);
            Vector3 mainCenter = new Vector3(
                baseCenter.x,
                baseCenter.y + 0.018f * Mathf.Sin(now * 2.1f),
                baseCenter.z);

            const int segments = 36;
            float halfMeters = 0.036f + 0.018f * pulse;
            float phaseShift = now * 0.22f;
            Vector3 prev = mainCenter + new Vector3(mainRadius, 0f, 0f);
            Color prevColor = GetValuableRingShimmerColor(phaseShift, alpha);

            for (int s = 1; s <= segments; s++)
            {
                float angle = (s / (float)segments) * Mathf.PI * 2f;
                Vector3 next = mainCenter + new Vector3(
                    Mathf.Cos(angle) * mainRadius, 0f, Mathf.Sin(angle) * mainRadius);
                Color nextColor = GetValuableRingShimmerColor(
                    phaseShift + s / (float)segments, alpha);
                VisualSegmentW(prev, next, halfMeters, 1.1f, 4.6f, prevColor, nextColor);
                prev = next;
                prevColor = nextColor;
            }

            // Rotating dashed echo just outside/above the main ring: sells the
            // 3D pulse without turning the marker into a solid blob.
            float echoRadius = mainRadius * 1.22f;
            Vector3 echoCenter = new Vector3(
                baseCenter.x,
                baseCenter.y + 0.045f + 0.020f * Mathf.Sin(now * 2.1f + 0.7f),
                baseCenter.z);
            int dashOffset = Mathf.FloorToInt(now * 7f) & 3;
            prev = echoCenter + new Vector3(echoRadius, 0f, 0f);
            prevColor = GetValuableRingShimmerColor(phaseShift + 0.37f, alpha * 0.42f);

            for (int s = 1; s <= segments; s++)
            {
                float angle = (s / (float)segments) * Mathf.PI * 2f;
                Vector3 next = echoCenter + new Vector3(
                    Mathf.Cos(angle) * echoRadius, 0f, Mathf.Sin(angle) * echoRadius);
                Color nextColor = GetValuableRingShimmerColor(
                    phaseShift + 0.37f + s / (float)segments, alpha * 0.42f);
                if (((s + dashOffset) & 3) != 0)
                    VisualSegmentW(prev, next, halfMeters * 0.48f, 0.8f, 2.6f, prevColor, nextColor);
                prev = next;
                prevColor = nextColor;
            }
        }

        private void DrawValuableRingOverlay()
        {
            if (!EspShouldDraw() || !valuableRingEnabled)
                return;

            Camera cam = GetEspCamera();
            if (cam == null || !cam.isActiveAndEnabled)
                return;

            if (!VisualEnsureLineMaterial())
                return;

            float now = Time.unscaledTime;
            if (visualFrameCam != cam || !Mathf.Approximately(visualFrameTime, now))
                VisualPrepareFrame(cam);

            Vector3 origin = localPlayer != null
                ? localPlayer.transform.position
                : cam.transform.position;

            int ringCount = 0;
            for (int i = 0; i < itemEspTargets.Count && ringCount < valuableRingScratchCenters.Length; i++)
            {
                ItemEspTarget target = itemEspTargets[i];
                if (target == null || target.Valuable == null ||
                    target.Root == null || !target.Root.activeInHierarchy)
                    continue;
                if (target.Value < valuableRingMinValue)
                    continue;

                Bounds bounds;
                Vector3 baseCenter;
                float radius;
                if (TryGetValuableRingBounds(target, out bounds))
                {
                    // Fresh world bounds every Repaint: the ring sits on the
                    // object's actual support height (floor, shelf, tabletop...)
                    // instead of a stale cached label offset.
                    radius = Mathf.Clamp(
                        Mathf.Max(bounds.size.x, bounds.size.z) * 0.56f + 0.06f,
                        0.28f, 2.4f);
                    baseCenter = new Vector3(
                        bounds.center.x,
                        bounds.min.y + 0.03f,
                        bounds.center.z);
                }
                else
                {
                    Vector3 fallback = target.Anchor != null
                        ? target.Anchor.position
                        : target.Root.transform.position;
                    radius = 0.55f;
                    baseCenter = new Vector3(fallback.x, fallback.y - 0.3f, fallback.z);
                }

                float distance = Vector3.Distance(origin, baseCenter);
                if (distance > valuableRingMaxDistance || distance < 0.1f)
                    continue;
                if (IsInsideVisualizerCart(baseCenter))
                    continue;
                if (VisualDepth(baseCenter) < 0.05f)
                    continue;

                float fadeStart = valuableRingMaxDistance * 0.72f;
                float distanceFade = 1f - Mathf.Clamp01(
                    (distance - fadeStart) / Mathf.Max(0.01f, valuableRingMaxDistance - fadeStart));

                valuableRingScratchCenters[ringCount] = baseCenter;
                valuableRingScratchRadii[ringCount] = radius;
                valuableRingScratchAlphas[ringCount] = Mathf.Lerp(0.35f, 0.96f, distanceFade);
                ringCount++;
            }

            if (ringCount <= 0)
                return;

            visualLineMaterial.SetPass(0);
            GL.PushMatrix();
            GL.LoadPixelMatrix();
            try
            {
                GL.Begin(GL.TRIANGLES);
                try
                {
                    for (int i = 0; i < ringCount; i++)
                    {
                        DrawValuableRingFill3D(
                            valuableRingScratchCenters[i],
                            valuableRingScratchRadii[i],
                            valuableRingScratchAlphas[i],
                            now);
                    }
                }
                finally
                {
                    GL.End();
                }

                GL.Begin(GL.QUADS);
                try
                {
                    for (int i = 0; i < ringCount; i++)
                    {
                        DrawValuableRingStroke3D(
                            valuableRingScratchCenters[i],
                            valuableRingScratchRadii[i],
                            valuableRingScratchAlphas[i],
                            now);
                    }
                }
                finally
                {
                    GL.End();
                }
            }
            finally
            {
                GL.PopMatrix();
            }
        }

        // ============================================================
        // VISUALIZER — SESSION STATS PLAQUE
        // ============================================================

        private void DrawSessionStatsPlaque()
        {
            if (!EspShouldDraw())
                return;

            if (!sessionStatsEnabled)
            {
                statsWasEnabled = false;
                return;
            }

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
            Rect plaque = new Rect(
                16f - (1f - ease) * 10f,
                Screen.height - plaqueHeight - 16f,
                plaqueWidth,
                plaqueHeight);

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

            GUI.color = previous;
        }
    }
}
