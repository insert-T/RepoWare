// WorldVisuals.cs  —  partial class extension for MainController
// VISUAL → Visualizer tab → "WORLD VISUALS" card (moved from Overview).
//
// Feature A  —  Noise Indicator  (3D sound spheres)
//   The game alerts enemies through EnemyDirector.SetInvestigate(position, radius, ...).
//   A Harmony postfix records every call into a small fixed ring buffer. Each noise is
//   drawn as a translucent sphere made of meridians + parallels, with a fresnel-style
//   fill (brighter on the silhouette). The shell EXPANDS from the source to the real
//   hearing radius (ease-out), followed by a thin trailing wave shell made of great
//   circles, and fades out. A small "NOISE / 10 m" tag is attached.
//   NOTE: the game only reports most noises on the HOST / singleplayer.
//
// Feature B  —  Enemy Trajectory  (full rewrite)
//   The NavMeshAgent path of every spawned enemy is read ~10x per second, de-duplicated
//   and smoothed with a Hermite spline into a dense polyline. It is drawn with
//   perspective-correct width as:
//     * a glowing ribbon (glow + core) that fades along its length,
//     * a translucent "light curtain" standing on the path,
//     * chevrons flowing in the direction of travel,
//     * a scanner ring under the enemy,
//     * a destination reticle with a vertical light pillar and a floating diamond.
//   Colour = AGGRESSION: calm blue -> yellow -> red.
//
// Feature C  —  Arrival Time (ETA)
//   A tag above each destination shows the enemy name and the time it needs to reach
//   the end of its path at its current speed, as "2 s 314 ms" / "480 ms".
//   "[YOU]" appears when the destination is next to your player.
//
// Feature D  —  Attention Cones  (new)
//   For every enemy: a 3D VISION cone (apex at the eye, clipped by the floor, with a
//   floor footprint sector) and a HEARING zone (dashed ground ring, dome frame and a faint
//   disc). Colour/intensity follow the aggression level; aggressive enemies pulse.
//   Aggression = max(state-based value read from the enemy's AI state, heading-to-you
//   urgency), smoothed over time.
//
//   Enemy data (state, vision transform, vision distance/angle) is read through reflection
//   with safe fall-backs. The first time an enemy is seen, the interesting member names of
//   its "Enemy" / "EnemyVision" classes are written to the Unity log once, so the lookup
//   names below can be adjusted if the game uses different ones.
//
// Performance
//   * Nothing runs while all toggles are off (the Harmony postfix returns immediately).
//   * Fixed buffers, no per-frame allocations in the draw path; paths refresh at 10 Hz,
//     ETA text at 20 Hz. Reflection reads run at 10 Hz per enemy only.
//   * All world points are projected ONCE per frame (own view-projection matrix) and
//     reused by the three GL batches per frame (fill / glow / core).

using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.Rendering;
using Insightware.Styles;

namespace RepoInsighware
{
    public partial class MainController
    {
        // ============================================================
        // SETTINGS
        // ============================================================

        // 178 before; +44 for the "Attention Cones" toggle + description row.
        private const float EspWorldVisualCardHeight = 292f;

        // --- noise ---
        private const float VisualNoiseLifetime = 2.4f;      // seconds a noise stays visible
        private const float VisualNoiseMinRadius = 0.75f;    // ignore tiny noises (footstep clutter)
        private const float VisualNoiseTagMinRadius = 2.5f;  // tag only for noticeable noises
        private const float VisualNoiseMaxViewDistance = 140f;
        private const int VisualNoiseCapacity = 32;
        private const int VisualNoiseSphereMax = 12;         // spheres drawn per frame (newest first)
        private const float VisualNoiseExpandTime = 0.40f;   // seconds for the shell to reach full radius

        // --- paths ---
        private const float VisualPathRefreshInterval = 0.1f;
        private const float VisualEtaTextInterval = 0.05f;
        private const int VisualPathMaxCorners = 48;
        private const int VisualSmoothMaxPoints = 192;
        private const float VisualSmoothStep = 0.55f;        // metres between smoothed samples
        private const int VisualPathPts = VisualSmoothMaxPoints + 1;
        private const int VisualMaxEnemies = 24;
        private const int VisualMaxLabels = 40;

        private const float VisualHeadingRadius = 4f;        // destination this close to you = "heading to you"
        private const float VisualNear = 0.15f;              // near-plane clip distance (metres)

        private const float VisualPathLift = 0.10f;          // path floats this high over the floor
        private const float VisualCurtainHeight = 0.42f;
        private const float VisualPillarHeight = 1.8f;

        // --- cones (defaults, used when the game does not expose a value) ---
        private const float VisualDefaultVisionRange = 14f;
        private const float VisualDefaultVisionHalfAngle = 55f;   // degrees
        private const float VisualDefaultHearRadius = 8f;
        private const float VisualEyeHeight = 1.5f;
        private const int VisualConeN = 28;                  // rim segments of the vision cone
        private const int VisualConeFootN = 16;              // floor footprint segments

        // --- sphere tessellation ---
        private const int VisualSphLon = 24;
        private const int VisualSphLat = 12;
        private const int VisualSphPts = (VisualSphLon + 1) * (VisualSphLat + 1);

        private static readonly Color VisualNoiseColor = new Color(1.00f, 0.76f, 0.24f, 1f);
        private static readonly Color VisualCalmColor = new Color(0.44f, 0.72f, 1.00f, 1f);
        private static readonly Color VisualWarnColor = new Color(1.00f, 0.82f, 0.28f, 1f);
        private static readonly Color VisualDangerColor = new Color(1.00f, 0.28f, 0.32f, 1f);

        // ============================================================
        // STATE
        // ============================================================

        // static: read by the Harmony postfix.
        private static bool visualNoiseIndicator;
        private static bool visualEnemyTrajectory;
        private static bool visualShowEta;
        private static bool visualAttentionCones;
        private static bool visualAttackFields;
        private static float visualAttackFieldRadius = 3.2f;
        private static float visualTrajectoryRange = 80f;

        private struct VisualNoiseEvent
        {
            public Vector3 Position;
            public float Radius;
            public float Time;
            public string Text;     // cached "10 m"
        }

        private static readonly VisualNoiseEvent[] visualNoiseBuffer = new VisualNoiseEvent[VisualNoiseCapacity];
        private static int visualNoiseHead;

        private static Harmony visualHarmony;
        private static bool visualNoiseHookTried;

        private static Material visualLineMaterial;
        private static bool visualLineMaterialWarned;
        private static Camera visualCamera;
        private static float visualCameraNextSearch;

        // Per-frame projection state (own view-projection: one matrix multiply per point).
        private static Camera visualFrameCam;
        private static Matrix4x4 visualVP;
        private static Vector3 visualCamPos;
        private static float visualFrameTime;
        private static float visualFrameDt;
        private static float visualProjScaleY;      // proj.m11 * displayHeight / 2 -> px per metre at depth 1

        // Screen rect the game actually displays its rendered picture in - see
        // GetVisualDisplayRect. The GL lines AND every ESP label/box must land
        // inside THIS rect, not the full screen, or they slide against the image.
        private static RectTransform visualDisplayRT;
        private static Canvas visualDisplayCanvas;
        private static bool visualDisplaySearched;
        private static float visualDisplayNextSearch;
        private static readonly Vector3[] visualDisplayCorners = new Vector3[4];

        private enum VisualLayer { Fill, Glow, Core }

        private sealed class VisualPathCache
        {
            public NavMeshAgent Agent;

            // Raw navmesh corners + smoothing scratch + smoothed result.
            public readonly Vector3[] Corners = new Vector3[VisualPathMaxCorners];
            public readonly Vector3[] Ctrl = new Vector3[VisualPathMaxCorners];
            public readonly Vector3[] Tan = new Vector3[VisualPathMaxCorners];
            public readonly Vector3[] Smooth = new Vector3[VisualSmoothMaxPoints];
            public readonly float[] SmoothLen = new float[VisualSmoothMaxPoints];
            public int Count;
            public int SmoothCount;

            public Vector3 Destination;
            public Vector3 DisplayDestination;
            public Vector3 DisplayDestinationVelocity;
            public float DestinationAlpha;
            public bool DestinationInitialized;
            public bool HasLivePath;
            public bool Valid;
            public bool Dead;          // enemy killed or fully despawned: stop drawing
            public float NextUpdate;
            public float Speed;
            public bool Heading;
            public float LastSeen;

            public string Name;
            public string NameYou;
            public string EtaText = "--";
            public float NextText;

            // Aggression (0 calm .. 1 hunting).
            public float StateAggr;
            public float Aggr;

            // Attack field: true while the monster is in an attack state;
            // AttackMorph smoothly interpolates sphere <-> attack-zone grid.
            public bool Attacking;
            public float AttackMorph;

            // Attention data (reflection with fall-backs).
            public object EnemyObj;
            public object VisionObj;
            public Transform VisionTransform;
            public float VisionRange = VisualDefaultVisionRange;
            public float VisionHalf = VisualDefaultVisionHalfAngle * Mathf.Deg2Rad;
            public float HearRadius = VisualDefaultHearRadius;
            public Vector3 Facing;
        }

        private struct VisualEnemyDraw
        {
            public VisualPathCache Cache;
            public Vector3 Position;
            public int Start;
            public float Remaining;
            public bool Heading;
            public bool HasPath;
            public Color Color;
            public float Alpha;
            public float DestinationAlpha;
            public float Aggr;

            // cone data
            public Vector3 Eye;
            public Vector3 Facing;
            public float VisionRange;
            public float VisionHalf;
            public float HearRadius;

            // attack field
            public bool Attacking;
            public float Morph;

            // filled by VisualProjectPaths
            public int PathCount;
        }

        private struct VisualLabel
        {
            public int Id;
            public Vector3 Anchor;
            public string Top;
            public string Bottom;
            public Color Accent;
            public float Alpha;
        }

        private struct VisualSphereDraw
        {
            public Vector3 Center;
            public float Radius;        // current (expanding) shell radius
            public float FullRadius;    // real hearing radius
            public float WaveT;         // 0..1 progress of the trailing wave
            public float Fade;
            public float Flash;
        }

        private readonly Dictionary<int, VisualPathCache> visualPaths = new Dictionary<int, VisualPathCache>(32);
        private readonly List<int> visualPurgeKeys = new List<int>(16);
        private float visualPathNextPurge;

        private readonly VisualEnemyDraw[] visualEnemies = new VisualEnemyDraw[VisualMaxEnemies];
        private int visualEnemyCount;
        private readonly VisualLabel[] visualLabels = new VisualLabel[VisualMaxLabels];
        private int visualLabelCount;
        private readonly Rect[] visualDrawnLabelRects = new Rect[VisualMaxLabels];
        private int visualDrawnLabelRectCount;

        // How far a tag is moved up to stay clear of another one.
        private struct VisualLabelLift
        {
            public float Pixels;
            public bool Raised;
            public int Frame;
        }

        private readonly Dictionary<int, VisualLabelLift> visualLabelLifts = new Dictionary<int, VisualLabelLift>(32);

        // --- projected path buffers (slot = enemy draw index) ---
        private readonly Vector3[] visualPathWorld = new Vector3[VisualMaxEnemies * VisualPathPts];
        private readonly Vector2[] visualPathScr = new Vector2[VisualMaxEnemies * VisualPathPts];
        private readonly Vector2[] visualPathScrTop = new Vector2[VisualMaxEnemies * VisualPathPts];
        private readonly Vector2[] visualPathNrm = new Vector2[VisualMaxEnemies * VisualPathPts];
        private readonly float[] visualPathDepth = new float[VisualMaxEnemies * VisualPathPts];
        private readonly float[] visualPathDist = new float[VisualMaxEnemies * VisualPathPts];
        private readonly bool[] visualPathOk = new bool[VisualMaxEnemies * VisualPathPts];
        private readonly bool[] visualPathOkTop = new bool[VisualMaxEnemies * VisualPathPts];

        // --- projected cone buffers ---
        private readonly Vector2[] visualConeApex = new Vector2[VisualMaxEnemies];
        private readonly bool[] visualConeApexOk = new bool[VisualMaxEnemies];
        private readonly Vector2[] visualConeOrg = new Vector2[VisualMaxEnemies];
        private readonly bool[] visualConeOrgOk = new bool[VisualMaxEnemies];
        private readonly Vector2[] visualConeRim = new Vector2[VisualMaxEnemies * VisualConeN];
        private readonly bool[] visualConeRimOk = new bool[VisualMaxEnemies * VisualConeN];
        private readonly Vector2[] visualConeFoot = new Vector2[VisualMaxEnemies * (VisualConeFootN + 1)];
        private readonly bool[] visualConeFootOk = new bool[VisualMaxEnemies * (VisualConeFootN + 1)];

        // --- projected sphere buffers ---
        private readonly VisualSphereDraw[] visualSpheres = new VisualSphereDraw[VisualNoiseSphereMax];
        private int visualSphereCount;
        private readonly Vector2[] visualSphScr = new Vector2[VisualNoiseSphereMax * VisualSphPts];
        private readonly float[] visualSphFill = new float[VisualNoiseSphereMax * VisualSphPts];
        private readonly float[] visualSphLine = new float[VisualNoiseSphereMax * VisualSphPts];
        private readonly bool[] visualSphOk = new bool[VisualNoiseSphereMax * VisualSphPts];

        // --- static tables ---
        private static Vector3[] visualUnitSphere;
        private static float[] visualCosN;
        private static float[] visualSinN;

        private static Texture2D visualChipBackground;
        private static GUIStyle visualChipTopStyle;
        private static GUIStyle visualChipBottomStyle;

        // --- reflection helpers ---
        private static readonly Dictionary<Type, Dictionary<string, MemberInfo>> visualMemberCache =
            new Dictionary<Type, Dictionary<string, MemberInfo>>();
        private static readonly Dictionary<int, float> visualStateAggr = new Dictionary<int, float>();
        private static readonly HashSet<Type> visualLoggedTypes = new HashSet<Type>();
        private static readonly string[] visualLogKeywords =
            { "state", "vision", "hear", "aggro", "target", "sight", "angle", "dot", "radius", "distance" };

        // ============================================================
        // UI CARD  (drawn from the Overview tab)
        // ============================================================

        private void DrawWorldVisualsCard(Rect card)
        {
            DrawCard(card, "WORLD VISUALS");

            float x = card.x + 12f;
            float w = card.width - 24f;
            float cy = card.y + EspCardHeaderHeight;

            DrawToggle(new Rect(x, cy, w, 20f), "Noise Indicator", ref visualNoiseIndicator);
            cy += 22f;

            DrawCardDescription(new Rect(x, cy, w, 16f),
                "Expanding 3D sound spheres at the real hearing radius (host / solo).");
            cy += 21f;

            DrawToggle(new Rect(x, cy, w, 20f), "Enemy Trajectory", ref visualEnemyTrajectory);
            cy += 22f;

            DrawToggle(new Rect(x, cy, w, 20f), "Arrival Time (seconds + ms)", ref visualShowEta);
            cy += 22f;

            DrawCardDescription(new Rect(x, cy, w, 16f),
                "Tag per monster: time to reach its target. [YOU] = it is heading for you.");
            cy += 21f;

            DrawToggle(new Rect(x, cy, w, 20f), "Attention Cones", ref visualAttentionCones);
            cy += 22f;

            DrawCardDescription(new Rect(x, cy, w, 16f),
                "Vision cone + hearing zone per monster. Colour = aggression.");
            cy += 21f;

            DrawToggle(new Rect(x, cy, w, 20f), "Attack Field Grid (3D)", ref visualAttackFields);
            cy += 22f;

            DrawCardDescription(new Rect(x, cy, w, 16f),
                "Subtle red 3D grid sphere per monster; reforms into the attack zone while it strikes.");
            cy += 21f;

            DrawSlider(new Rect(x, cy, w, 24f), 0f, "Range",
                ref visualTrajectoryRange, 20f, 200f, "0m");
            cy += 26f;

            DrawSlider(new Rect(x, cy, w, 24f), 0f, "Field Radius",
                ref visualAttackFieldRadius, 1.5f, 6f, "0.0m");
        }

        // ============================================================
        // OVERLAY  (called from OnGUI on Repaint)
        // ============================================================

        private void DrawVisualWorldOverlay()
        {
            bool enemyFeatures = visualEnemyTrajectory || visualShowEta || visualAttentionCones ||
                visualAttackFields;
            if (!visualNoiseIndicator && !enemyFeatures)
                return;

            if (visualNoiseIndicator)
                VisualEnsureNoiseHook();

            // Use the same gameplay camera as the other world ESP overlays.
            // Camera.main may be a spectator/UI camera and makes world-anchored
            // paths and ETA labels drift away from the map.
            Camera cam = GetEspCamera();
            if (cam == null || !cam.isActiveAndEnabled || cam.orthographic)
                return;

            if (!VisualEnsureLineMaterial())
            {
                // The only remaining silent exit: say it once instead of
                // dropping every frame without a trace.
                if (!visualLineMaterialWarned)
                {
                    visualLineMaterialWarned = true;
                    Debug.LogWarning(
                        "[WorldVisuals] Hidden/Internal-Colored shader not found; world visuals stay hidden.");
                }
                return;
            }

            VisualEnsureTables();
            VisualPrepareFrame(cam);

            visualLineMaterial.SetPass(0);
            GL.PushMatrix();
            // EXPLICIT GUI-compatible pixel matrix: (0,0) at the top-left of the
            // screen, y growing downward - the very same space GUI.DrawTexture
            // and the 2D ESP labels draw in. The old no-argument
            // GL.LoadPixelMatrix() did not match that space, which is why the 3D
            // lines floated off their objects while every 2D label sat still.
            GL.LoadPixelMatrix(0f, Screen.width, Screen.height, 0f);
            try
            {
                // 1) soft fills
                GL.Begin(GL.TRIANGLES);
                try { VisualEmit(VisualLayer.Fill); }
                finally { GL.End(); }

                // 2) glow, then 3) crisp core on top
                GL.Begin(GL.QUADS);
                try
                {
                    VisualEmit(VisualLayer.Glow);
                    VisualEmit(VisualLayer.Core);
                }
                finally { GL.End(); }
            }
            finally
            {
                GL.PopMatrix();
            }

            VisualDrawLabels();
        }

        private void VisualEmit(VisualLayer layer)
        {
            if (visualNoiseIndicator)
                VisualEmitNoiseSpheres(layer);

            if (visualAttentionCones)
                VisualEmitCones(layer);

            if (visualEnemyTrajectory)
                VisualEmitPaths(layer);

            if (visualAttackFields)
                VisualEmitAttackFields(layer);
        }

        // ============================================================
        // FRAME PREPARATION  (data gathering + projection, no drawing)
        // ============================================================

        // Rebuilds the view-projection from the camera's own render matrices.
        //
        // This runs during the OnGUI REPAINT pass, which happens AFTER this
        // frame's camera render - so projectionMatrix / worldToCameraMatrix
        // describe exactly the picture the lines are being drawn over, with no
        // lag and no swimming while the camera turns.
        //
        // The old rebuild from the camera TRANSFORM was wrong in a fatal way:
        // cam.transform.worldToLocalMatrix is NOT a view matrix. A Unity camera
        // looks down its local -Z axis (worldToCameraMatrix negates Z), so
        // feeding worldToLocalMatrix into the perspective matrix flipped the
        // sign of clip w: points BEHIND the camera passed the depth test and
        // points in front failed it. Every world visual then projected mirrored
        // and drifted across the screen, anchored to nothing - exactly the
        // "world visuals are broken / floating" report. The correct pair is
        // projectionMatrix * worldToCameraMatrix, which also handles custom
        // projection, FOV zoom and orthographic cameras for free.
        private void VisualRefreshProjection(Camera cam)
        {
            Matrix4x4 proj = cam.projectionMatrix;

            visualFrameCam = cam;
            visualVP = proj * cam.worldToCameraMatrix;
            visualCamPos = cam.transform.position;
            // Pixel scale for line widths and marker sizes: the picture is
            // displayed inside the game's render-texture rect, not full screen
            // (see GetVisualDisplayRect).
            visualProjScaleY = proj.m11 * GetVisualDisplayRect().height * 0.5f;
            visualFrameTime = Time.unscaledTime;
            visualFrameDt = Mathf.Clamp(Time.unscaledDeltaTime, 0.0001f, 0.1f);
        }

        // ============================================================
        // DISPLAY RECT OF THE GAME'S RENDERED PICTURE
        //
        // R.E.P.O. does NOT render the world onto the screen directly. The main
        // camera renders into a render texture, and the finished picture is shown
        // by the UI object "Render Texture Main" (a RectTransform on a canvas),
        // letterboxed / stretched / framed by the game's own camera look and its
        // "Post Processing Overlay" - this is the game itself distorting the
        // picture. Camera NDC mapped onto the FULL screen therefore lands beside
        // the real image, and the mismatch is constant in screen pixels: large
        // nearby visuals still look anchored while small distant ones visibly
        // slide off their objects - exactly the "the farther I am, the more the
        // 3D visuals drift" report.
        //
        // Every world-anchored overlay maps camera coordinates into the display
        // rect of that render texture instead. The picture is shown by a linear
        // UV mapping of the texture onto the rect, so mapping NDC linearly into
        // the same rect reproduces EXACTLY however the game scales, stretches
        // or offsets the image - including its own distortion. Falls back to
        // the full screen if the object cannot be found, which matches the old
        // behaviour.
        //
        // The rect is returned in screen pixels with a BOTTOM-left origin; its only
        // consumer, EspViewportToScreen, converts it to GUI space (top-left
        // origin, y down) - the space every overlay, 2D and 3D, draws in.
        private static Rect GetVisualDisplayRect()
        {
            if (visualDisplayRT == null)
            {
                // GameObject.Find is expensive: search at most every 2 seconds.
                if (!visualDisplaySearched || Time.unscaledTime >= visualDisplayNextSearch)
                {
                    visualDisplaySearched = true;
                    visualDisplayNextSearch = Time.unscaledTime + 2f;
                    visualDisplayRT = null;
                    visualDisplayCanvas = null;
                    try
                    {
                        GameObject go = GameObject.Find("Render Texture Main");
                        if (go != null)
                        {
                            visualDisplayRT = go.GetComponent<RectTransform>();
                            visualDisplayCanvas = go.GetComponentInParent<Canvas>();
                        }
                    }
                    catch
                    {
                        visualDisplayRT = null;
                    }
                }

                if (visualDisplayRT == null)
                    return new Rect(0f, 0f, Screen.width, Screen.height);
            }

            try
            {
                if (!visualDisplayRT.gameObject.activeInHierarchy)
                    return new Rect(0f, 0f, Screen.width, Screen.height);

                visualDisplayRT.GetWorldCorners(visualDisplayCorners);

                // Screen Space - Overlay canvas: world corners are already
                // screen pixels (bottom-left origin). Other canvas modes need
                // their camera to convert.
                Vector3 bl = visualDisplayCorners[0];
                Vector3 tr = visualDisplayCorners[2];
                if (visualDisplayCanvas != null &&
                    visualDisplayCanvas.renderMode != RenderMode.ScreenSpaceOverlay &&
                    visualDisplayCanvas.worldCamera != null)
                {
                    bl = visualDisplayCanvas.worldCamera.WorldToScreenPoint(bl);
                    tr = visualDisplayCanvas.worldCamera.WorldToScreenPoint(tr);
                }

                float xMin = Mathf.Min(bl.x, tr.x);
                float xMax = Mathf.Max(bl.x, tr.x);
                float yMin = Mathf.Min(bl.y, tr.y);
                float yMax = Mathf.Max(bl.y, tr.y);

                // Sanity: a collapsed or absurd rect means the UI is not in a
                // displayable state - use the full screen instead of garbage.
                float w = xMax - xMin;
                float h = yMax - yMin;
                if (w < 16f || h < 16f ||
                    w > Screen.width * 2f || h > Screen.height * 2f)
                {
                    return new Rect(0f, 0f, Screen.width, Screen.height);
                }

                return new Rect(xMin, yMin, w, h);
            }
            catch
            {
                visualDisplayRT = null;
                visualDisplayCanvas = null;
                return new Rect(0f, 0f, Screen.width, Screen.height);
            }
        }

        private void VisualPrepareFrame(Camera cam)
        {
            VisualRefreshProjection(cam);

            visualEnemyCount = 0;
            visualLabelCount = 0;
            visualSphereCount = 0;

            if (visualNoiseIndicator)
            {
                VisualGatherNoiseLabels();
                VisualGatherNoiseSpheres();
            }

            if (visualEnemyTrajectory || visualShowEta || visualAttentionCones ||
                visualAttackFields)
            {
                VisualGatherEnemies();
                VisualProjectPaths();
                VisualProjectCones();
            }
        }

        private static void VisualEnsureTables()
        {
            if (visualUnitSphere == null)
            {
                Vector3[] t = new Vector3[VisualSphPts];
                for (int lat = 0; lat <= VisualSphLat; lat++)
                {
                    float th = lat / (float)VisualSphLat * Mathf.PI;
                    float y = Mathf.Cos(th);
                    float r = Mathf.Sin(th);
                    for (int lon = 0; lon <= VisualSphLon; lon++)
                    {
                        float ph = lon / (float)VisualSphLon * Mathf.PI * 2f;
                        t[lat * (VisualSphLon + 1) + lon] = new Vector3(r * Mathf.Cos(ph), y, r * Mathf.Sin(ph));
                    }
                }
                visualUnitSphere = t;
            }

            if (visualCosN == null)
            {
                visualCosN = new float[VisualConeN];
                visualSinN = new float[VisualConeN];
                for (int i = 0; i < VisualConeN; i++)
                {
                    float a = i / (float)VisualConeN * Mathf.PI * 2f;
                    visualCosN[i] = Mathf.Cos(a);
                    visualSinN[i] = Mathf.Sin(a);
                }
            }
        }

        // ------------------------------------------------------------
        // Noise: labels + sphere projection
        // ------------------------------------------------------------

        private void VisualGatherNoiseLabels()
        {
            float now = visualFrameTime;
            Vector3 camPos = visualCamPos;
            float maxSqr = VisualNoiseMaxViewDistance * VisualNoiseMaxViewDistance;

            for (int i = 0; i < VisualNoiseCapacity; i++)
            {
                float radius = visualNoiseBuffer[i].Radius;
                if (radius < VisualNoiseTagMinRadius) continue;

                float age = now - visualNoiseBuffer[i].Time;
                if (age < 0f || age > VisualNoiseLifetime) continue;
                if ((visualNoiseBuffer[i].Position - camPos).sqrMagnitude > maxSqr) continue;

                if (visualNoiseBuffer[i].Text == null)
                    visualNoiseBuffer[i].Text = Mathf.RoundToInt(radius) + " m";

                float life = 1f - age / VisualNoiseLifetime;
                VisualQueueLabel(
                    -1 - i,
                    visualNoiseBuffer[i].Position + Vector3.up * 0.5f,
                    "NOISE", visualNoiseBuffer[i].Text,
                    VisualNoiseColor, VisualSmooth(life));
            }
        }

        private void VisualGatherNoiseSpheres()
        {
            float now = visualFrameTime;
            Vector3 camPos = visualCamPos;
            float maxSqr = VisualNoiseMaxViewDistance * VisualNoiseMaxViewDistance;
            int stride = VisualSphLon + 1;

            // Newest first, so the spheres that get dropped under load are the oldest ones.
            for (int k = 1; k <= VisualNoiseCapacity && visualSphereCount < VisualNoiseSphereMax; k++)
            {
                int i = (visualNoiseHead - k + VisualNoiseCapacity * 2) % VisualNoiseCapacity;
                VisualNoiseEvent e = visualNoiseBuffer[i];
                if (e.Radius <= 0f) continue;

                float age = now - e.Time;
                if (age < 0f || age > VisualNoiseLifetime) continue;
                if ((e.Position - camPos).sqrMagnitude > maxSqr) continue;

                float life = 1f - age / VisualNoiseLifetime;
                float grow = VisualEaseOut(age / VisualNoiseExpandTime);
                float radius = e.Radius * grow;
                if (radius < 0.05f) continue;

                int slot = visualSphereCount++;
                VisualSphereDraw sp;
                sp.Center = e.Position + Vector3.up * 0.06f;
                sp.Radius = radius;
                sp.FullRadius = e.Radius;
                sp.WaveT = VisualEaseOut(age / (VisualNoiseLifetime * 0.70f));
                sp.Fade = VisualSmooth(life);
                sp.Flash = 1f + (1f - grow);
                visualSpheres[slot] = sp;

                int b = slot * VisualSphPts;
                for (int p = 0; p < VisualSphPts; p++)
                {
                    Vector3 n = visualUnitSphere[p];
                    Vector3 w = sp.Center + n * radius;

                    float depth;
                    visualSphOk[b + p] = VisualToScreen(w, out visualSphScr[b + p], out depth);

                    Vector3 toCam = camPos - w;
                    float len = toCam.magnitude;
                    float d = len > 0.0001f ? Vector3.Dot(n, toCam / len) : 1f;

                    float fres = 1f - Mathf.Abs(d);                 // 1 on the silhouette
                    visualSphFill[b + p] = 0.10f + 0.90f * fres * fres;
                    visualSphLine[b + p] = (d > 0f ? 1f : 0.42f) * (0.60f + 0.40f * fres);
                }
            }
        }

        // ------------------------------------------------------------
        // Enemies: path cache, aggression, cone data
        // ------------------------------------------------------------

        private void VisualGatherEnemies()
        {
            EnemyDirector director = EnemyDirector.instance;
            if (director == null || director.enemiesSpawned == null)
                return;

            float now = visualFrameTime;
            float dt = visualFrameDt;
            Vector3 camPos = visualCamPos;
            float range = visualTrajectoryRange;
            float rangeSqr = range * range;

            Vector3 playerPos = Vector3.zero;
            bool hasPlayer = false;
            if (PlayerAvatar.instance != null)
            {
                playerPos = PlayerAvatar.instance.transform.position;
                hasPlayer = true;
            }

            if (now >= visualPathNextPurge)
            {
                visualPathNextPurge = now + 10f;
                VisualPurgeCaches(now);
            }

            foreach (EnemyParent parent in director.enemiesSpawned)
            {
                if (visualEnemyCount >= VisualMaxEnemies)
                    break;
                if (parent == null || !parent.gameObject.activeInHierarchy)
                    continue;

                // A despawned/dead enemy keeps its NavMeshAgent at the spot where it
                // died and keeps returning its last path, which would otherwise pin the
                // trajectory, vision cone and attack field to that single point forever.
                // The root object stays active, only its EnableObject is switched off, so
                // the normal activeInHierarchy check misses it. Drop it the instant the
                // enemy's own visuals turn off so everything cleans up at once.
                if (parent.EnableObject == null || !parent.EnableObject.activeInHierarchy)
                {
                    visualPaths.Remove(parent.GetInstanceID());
                    continue;
                }

                int key = parent.GetInstanceID();
                VisualPathCache cache;
                if (!visualPaths.TryGetValue(key, out cache))
                {
                    cache = VisualCreateCache(parent, now);
                    visualPaths[key] = cache;
                }

                // Killed monsters (or any state == Despawn) are gone too: stop drawing
                // and let the cache expire on the next purge so nothing lingers.
                if (cache.Dead)
                {
                    cache.LastSeen = now;
                    continue;
                }

                NavMeshAgent agent = cache.Agent;
                if (agent == null)
                {
                    if (now >= cache.NextUpdate)
                    {
                        cache.NextUpdate = now + 2f;
                        cache.Agent = VisualFindAgent(parent, cache.EnemyObj);
                        VisualTrajectoryDiagAgent(cache.Agent);
                    }
                    continue;
                }

                VisualTrajectoryDiagAgent(agent);

                Vector3 enemyPos = agent.transform.position;
                float sqr = (enemyPos - camPos).sqrMagnitude;
                if (sqr > rangeSqr)
                    continue;

                cache.LastSeen = now;

                if (now >= cache.NextUpdate)
                    VisualRefreshCache(cache, agent, hasPlayer, playerPos, now);

                // ---- progress along the smoothed path ----
                bool hasPath = cache.Valid && cache.SmoothCount >= 2;
                float destinationTargetAlpha = cache.HasLivePath && hasPath ? 1f : 0f;
                cache.DestinationAlpha = Mathf.MoveTowards(cache.DestinationAlpha, destinationTargetAlpha, dt * 2.4f);
                if (hasPath)
                {
                    if (!cache.DestinationInitialized)
                    {
                        cache.DisplayDestination = cache.Destination;
                        cache.DisplayDestinationVelocity = Vector3.zero;
                        cache.DestinationInitialized = true;
                    }
                    else
                    {
                        // SmoothDamp absorbs abrupt NavMesh destination changes (for example,
                        // when a noise event instantly retargets an investigating enemy).
                        cache.DisplayDestination = Vector3.SmoothDamp(
                            cache.DisplayDestination, cache.Destination,
                            ref cache.DisplayDestinationVelocity, 0.42f, 35f, dt);
                    }
                }
                int start = 1;
                float remaining = 0f;
                float eta = 0f;
                bool hasEta = false;

                if (hasPath)
                {
                    Vector3[] s = cache.Smooth;
                    int last = cache.SmoothCount - 1;
                    while (start < last &&
                           Vector3.Dot(s[start] - enemyPos, s[start] - s[start - 1]) <= 0f)
                        start++;

                    remaining = Vector3.Distance(enemyPos, s[start]) +
                                (cache.SmoothLen[last] - cache.SmoothLen[start]);
                    hasEta = cache.Speed > 0.1f;
                    eta = hasEta ? remaining / cache.Speed : 0f;
                }

                // ---- aggression (smoothed) ----
                float target = cache.StateAggr;
                if (hasPath && cache.Heading)
                {
                    float urgency = hasEta ? Mathf.InverseLerp(8f, 1.5f, eta) : 0f;
                    target = Mathf.Max(target, Mathf.Lerp(0.55f, 1f, urgency));
                }
                cache.Aggr = Mathf.MoveTowards(cache.Aggr, target, dt * 2.2f);

                // Attack-field morph: smoothly reform the grid sphere into the
                // attack-zone grid while the monster is in an attack state.
                cache.AttackMorph = Mathf.MoveTowards(
                    cache.AttackMorph, cache.Attacking ? 1f : 0f, dt * 3.2f);

                Color color = VisualAggressionColor(cache.Aggr);
                float dist = Mathf.Sqrt(sqr);
                float alpha = 1f - 0.5f * Mathf.Clamp01(dist / range);

                // ---- facing / eye (needed for cones and attack fields) ----
                Vector3 eye = enemyPos + Vector3.up * VisualEyeHeight;
                if (visualAttentionCones || visualAttackFields)
                {
                    Transform vt = cache.VisionTransform;
                    Vector3 fwd;
                    if (vt != null)
                    {
                        eye = vt.position;
                        fwd = vt.forward;
                    }
                    else if (agent.velocity.sqrMagnitude > 0.1f)
                        fwd = agent.velocity;
                    else
                        fwd = agent.transform.forward;

                    fwd.y = 0f;
                    if (fwd.sqrMagnitude > 0.0001f)
                        fwd.Normalize();
                    else
                        fwd = cache.Facing.sqrMagnitude > 0.01f ? cache.Facing : Vector3.forward;

                    cache.Facing = cache.Facing.sqrMagnitude < 0.01f
                        ? fwd
                        : Vector3.Slerp(cache.Facing, fwd, Mathf.Clamp01(dt * 10f));
                    if (cache.Facing.sqrMagnitude < 0.0001f)
                        cache.Facing = fwd;
                }

                bool geomPath = visualEnemyTrajectory && cache.SmoothCount >= 2 &&
                    (hasPath || cache.DestinationAlpha > 0.01f);
                if (geomPath || visualAttentionCones || visualAttackFields)
                {
                    VisualEnemyDraw d = new VisualEnemyDraw();
                    d.Cache = cache;
                    d.Position = enemyPos;
                    d.Start = start;
                    d.Remaining = remaining;
                    d.Heading = cache.Heading;
                    d.HasPath = geomPath;
                    d.Color = color;
                    d.Alpha = alpha;
                    d.DestinationAlpha = cache.DestinationAlpha;
                    d.Aggr = cache.Aggr;
                    d.Attacking = cache.Attacking;
                    d.Morph = cache.AttackMorph;
                    d.Eye = eye;
                    d.Facing = cache.Facing.sqrMagnitude > 0.01f ? cache.Facing.normalized : Vector3.forward;
                    d.VisionRange = cache.VisionRange;
                    d.VisionHalf = cache.VisionHalf;
                    d.HearRadius = cache.HearRadius;
                    d.PathCount = 0;
                    visualEnemies[visualEnemyCount++] = d;
                }

                if (visualShowEta && hasPath && cache.DestinationAlpha > 0.05f)
                {
                    if (now >= cache.NextText)
                    {
                        cache.NextText = now + VisualEtaTextInterval;
                        cache.EtaText = VisualFormatEta(hasEta, eta);
                    }

                    // Pin the ETA chip above the destination pillar.
                    VisualQueueLabel(
                        key,
                        cache.DisplayDestination + Vector3.up * (VisualPillarHeight + 0.1f),
                        cache.Heading ? cache.NameYou : cache.Name,
                        cache.EtaText, color, alpha * cache.DestinationAlpha);
                }
            }
        }

        private void VisualPurgeCaches(float now)
        {
            visualPurgeKeys.Clear();
            foreach (KeyValuePair<int, VisualPathCache> kv in visualPaths)
            {
                if (now - kv.Value.LastSeen > 10f)
                    visualPurgeKeys.Add(kv.Key);
            }

            for (int i = 0; i < visualPurgeKeys.Count; i++)
                visualPaths.Remove(visualPurgeKeys[i]);
        }

        private static VisualPathCache VisualCreateCache(EnemyParent parent, float now)
        {
            VisualPathCache c = new VisualPathCache();
            c.Name = VisualCleanName(parent.name);
            c.NameYou = c.Name + "  [YOU]";
            c.LastSeen = now;
            VisualBindEnemyObjects(parent, c);
            c.Agent = VisualFindAgent(parent, c.EnemyObj);
            return c;
        }

        // Resolves the Unity NavMeshAgent behind an enemy. The plain child search
        // is only the first attempt: REPO exposes its agent as Enemy.NavMeshAgent
        // (an EnemyNavMeshAgent wrapper that may sit outside the EnemyParent
        // hierarchy or hold the component while it is toggled), so the wrapper is
        // unwrapped by reflection as a fallback.
        private static NavMeshAgent VisualFindAgent(EnemyParent parent, object enemyObj)
        {
            NavMeshAgent agent = null;
            try
            {
                agent = parent.GetComponentInChildren<NavMeshAgent>(true);
            }
            catch
            {
            }

            if (agent != null)
                return agent;

            if (enemyObj == null)
                return null;

            object wrapper = VisualGetMember2(enemyObj, "NavMeshAgent", "navMeshAgent");
            if (wrapper == null)
                return null;

            NavMeshAgent direct = wrapper as NavMeshAgent;
            if (direct != null)
                return direct;

            object inner = VisualGetMember2(wrapper, "NavMeshAgent", "navMeshAgent");
            if (inner == null)
                inner = VisualGetMember2(wrapper, "agent", "Agent");

            return inner as NavMeshAgent;
        }

        // One-shot diagnostics so a silent "nothing draws" case can be told apart
        // from "no agent", "agent never paths" and "paths read fine".
        private static bool visualTrajectoryDiagAgentLogged;
        private static bool visualTrajectoryDiagOutcomeLogged;

        private static void VisualTrajectoryDiagAgent(NavMeshAgent agent)
        {
            if (visualTrajectoryDiagAgentLogged || !visualEnemyTrajectory)
                return;
            visualTrajectoryDiagAgentLogged = true;

            if (agent == null)
            {
                Debug.Log("[WorldVisuals] Trajectory: no NavMeshAgent resolved " +
                    "(child search + Enemy.NavMeshAgent wrapper both failed).");
                return;
            }

            try
            {
                Debug.Log("[WorldVisuals] Trajectory: agent resolved. active=" +
                    agent.isActiveAndEnabled + " onNavMesh=" + agent.isOnNavMesh +
                    " hasPath=" + agent.hasPath + ".");
            }
            catch (Exception ex)
            {
                Debug.Log("[WorldVisuals] Trajectory: agent resolved, state read failed: " +
                    ex.Message);
            }
        }

        private static void VisualTrajectoryDiagOutcome(bool readPath, bool usedFallback)
        {
            if (visualTrajectoryDiagOutcomeLogged || !visualEnemyTrajectory)
                return;
            visualTrajectoryDiagOutcomeLogged = true;

            Debug.Log(usedFallback
                ? "[WorldVisuals] Trajectory: agent will not expose a path (disabled / " +
                  "off-mesh / pending) — drawing a direct segment to its destination."
                : "[WorldVisuals] Trajectory: navmesh path read successfully.");
        }

        // Finds the game's "Enemy" and "EnemyVision" components without a compile-time
        // dependency on their members.
        private static void VisualBindEnemyObjects(EnemyParent parent, VisualPathCache c)
        {
            try
            {
                object enemy = VisualGetMember(parent, "Enemy");
                object vision = enemy != null ? VisualGetMember(enemy, "Vision") : null;

                if (enemy == null || vision == null)
                {
                    Component[] comps = parent.GetComponentsInChildren<Component>(true);
                    for (int i = 0; i < comps.Length; i++)
                    {
                        Component comp = comps[i];
                        if (comp == null) continue;
                        string tn = comp.GetType().Name;
                        if (enemy == null && tn == "Enemy") enemy = comp;
                        else if (vision == null && tn == "EnemyVision") vision = comp;
                    }
                }

                c.EnemyObj = enemy;
                c.VisionObj = vision;
                if (vision != null)
                    c.VisionTransform = VisualGetMember(vision, "VisionTransform") as Transform;

                VisualLogMembersOnce(enemy);
                VisualLogMembersOnce(vision);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[WorldVisuals] Enemy binding failed: " + ex.Message);
            }
        }

        // 10 Hz: path, speed, smoothing, state-based aggression, vision parameters.
        private static void VisualRefreshCache(VisualPathCache c, NavMeshAgent agent,
            bool hasPlayer, Vector3 playerPos, float now)
        {
            c.NextUpdate = now + VisualPathRefreshInterval;
            VisualReadEnemyState(c);
            c.HasLivePath = false;

            Vector3 enemyPos;
            try
            {
                enemyPos = agent.transform.position;
            }
            catch
            {
                return;
            }

            Vector3 destination = c.Destination;
            float velocity = -1f;
            float speedSetting = -1f;
            int corners = 0;
            bool readPath = false;

            // Unity throws on several reads while the agent is disabled or off the
            // nav mesh (REPO toggles the component), so every access is guarded.
            // The previous strict gate (active && onNavMesh && hasPath) silently
            // produced nothing in those states, which looked like a dead feature.
            try
            {
                if (agent.hasPath)
                {
                    NavMeshPath path = agent.path;
                    corners = path.GetCornersNonAlloc(c.Corners);
                    readPath = corners > 1;
                }

                destination = agent.destination;
                velocity = agent.velocity.magnitude;
                speedSetting = agent.speed;
            }
            catch
            {
                readPath = false;
            }

            if (readPath)
            {
                VisualTrajectoryDiagOutcome(true, false);
            }
            else if (VisualDestinationUsable(destination, enemyPos))
            {
                // Fallback: the agent knows where it is going but will not hand
                // out a path right now (disabled / off-mesh / pending). Draw a
                // direct segment so the trajectory degrades instead of vanishing.
                c.Corners[0] = enemyPos;
                c.Corners[1] = destination;
                corners = 2;
                readPath = true;
                VisualTrajectoryDiagOutcome(false, true);
            }

            if (!readPath)
                return;   // keep the last good path — same as the old behaviour

            c.Count = corners;
            c.Destination = destination;

            float v = velocity >= 0f ? velocity : 0f;
            if (v < 0.35f && speedSetting > 0f)
                v = speedSetting;
            c.Speed = c.Speed <= 0.01f ? v : Mathf.Lerp(c.Speed, v, 0.35f);

            c.Heading = hasPlayer &&
                (destination - playerPos).sqrMagnitude < VisualHeadingRadius * VisualHeadingRadius;

            c.Valid = false;
            VisualBuildSmooth(c);
            c.Valid = c.SmoothCount > 1;
            c.HasLivePath = c.Valid;
        }

        // A destination is only usable for the straight-segment fallback when it
        // was actually set (never-set reads come back as Vector3.zero) and lies a
        // sane distance away from the monster.
        private static bool VisualDestinationUsable(Vector3 destination, Vector3 from)
        {
            if (destination.sqrMagnitude < 0.0001f)
                return false;

            float sqr = (destination - from).sqrMagnitude;
            return sqr > 0.25f && sqr < 150f * 150f;
        }

        private static void VisualReadEnemyState(VisualPathCache c)
        {
            c.Dead = false;
            if (c.EnemyObj != null)
            {
                object st = VisualGetMember2(c.EnemyObj, "CurrentState", "currentState");
                if (st != null)
                {
                    int code;
                    try { code = Convert.ToInt32(st); }
                    catch { code = -1; }

                    float v;
                    if (code < 0 || !visualStateAggr.TryGetValue(code, out v))
                    {
                        v = VisualStateToAggression(st.ToString());
                        if (code >= 0)
                            visualStateAggr[code] = v;
                    }
                    c.StateAggr = v;
                    c.Attacking = st.ToString().IndexOf("attack", StringComparison.OrdinalIgnoreCase) >= 0;
                    // A fully despawned enemy must not keep its 3D visuals on screen.
                    if (st.ToString().IndexOf("despawn", StringComparison.OrdinalIgnoreCase) >= 0)
                        c.Dead = true;
                }

                // A killed monster (health depleted) is equally gone: hide its visuals.
                object health = VisualGetMember(c.EnemyObj, "Health");
                object dead = health != null ? VisualGetMember(health, "dead") : null;
                if (dead is bool bd && bd)
                    c.Dead = true;
            }

            if (c.VisionObj != null)
            {
                float r = VisualReadFloat(c.VisionObj, "VisionDistance", "visionDistance");
                if (!float.IsNaN(r) && r > 0.5f)
                    c.VisionRange = Mathf.Min(r, 60f);

                // "VisionDot" style values are cos(half angle).
                float dot = VisualReadFloat(c.VisionObj, "VisionDot", "visionDot");
                if (!float.IsNaN(dot) && dot > 0.05f && dot < 0.995f)
                    c.VisionHalf = Mathf.Clamp(Mathf.Acos(dot), 15f * Mathf.Deg2Rad, 85f * Mathf.Deg2Rad);
            }
        }

        private static float VisualStateToAggression(string state)
        {
            if (string.IsNullOrEmpty(state))
                return 0f;

            string s = state.ToLowerInvariant();
            if (s.Contains("attack")) return 1.00f;
            if (s.Contains("chaseslow")) return 0.85f;
            if (s.Contains("chasebegin")) return 0.75f;
            if (s.Contains("chase")) return 1.00f;
            if (s.Contains("lookunder")) return 0.60f;
            if (s.Contains("investigate")) return 0.50f;
            if (s.Contains("sneak") || s.Contains("alert")) return 0.40f;
            return 0f;   // idle / roaming / spawn / despawn / stunned ...
        }

        // ------------------------------------------------------------
        // Path smoothing (Hermite spline through the navmesh corners)
        // ------------------------------------------------------------

        private static void VisualBuildSmooth(VisualPathCache c)
        {
            c.SmoothCount = 0;

            // 1) de-duplicate control points
            int m = 0;
            for (int i = 0; i < c.Count; i++)
            {
                if (m > 0 && (c.Corners[i] - c.Ctrl[m - 1]).sqrMagnitude < 0.0025f)
                    continue;
                c.Ctrl[m++] = c.Corners[i];
            }
            if (m < 2)
                return;

            // 2) tangents (bisector at interior corners)
            for (int i = 0; i < m; i++)
            {
                Vector3 t;
                if (i == 0)
                    t = c.Ctrl[1] - c.Ctrl[0];
                else if (i == m - 1)
                    t = c.Ctrl[i] - c.Ctrl[i - 1];
                else
                {
                    Vector3 din = (c.Ctrl[i] - c.Ctrl[i - 1]).normalized;
                    Vector3 dout = (c.Ctrl[i + 1] - c.Ctrl[i]).normalized;
                    t = din + dout;
                    if (t.sqrMagnitude < 0.01f)
                        t = dout;
                }
                c.Tan[i] = t.normalized;
            }

            // 3) adaptive step so the result always fits the buffer
            float total = 0f;
            for (int i = 0; i < m - 1; i++)
                total += Vector3.Distance(c.Ctrl[i], c.Ctrl[i + 1]);
            float step = Mathf.Max(VisualSmoothStep, total / (VisualSmoothMaxPoints - m - 2));

            // 4) sample every segment
            c.Smooth[0] = c.Ctrl[0];
            c.SmoothLen[0] = 0f;
            int cnt = 1;

            for (int i = 0; i < m - 1 && cnt < VisualSmoothMaxPoints; i++)
            {
                Vector3 p0 = c.Ctrl[i];
                Vector3 p1 = c.Ctrl[i + 1];
                float len = Vector3.Distance(p0, p1);
                Vector3 m0 = c.Tan[i] * len;
                Vector3 m1 = c.Tan[i + 1] * len;
                int k = Mathf.Max(1, Mathf.CeilToInt(len / step));

                for (int s = 1; s <= k && cnt < VisualSmoothMaxPoints; s++)
                {
                    float t = s / (float)k;
                    float t2 = t * t;
                    float t3 = t2 * t;
                    float h00 = 2f * t3 - 3f * t2 + 1f;
                    float h10 = t3 - 2f * t2 + t;
                    float h01 = -2f * t3 + 3f * t2;
                    float h11 = t3 - t2;

                    Vector3 p = p0 * h00 + m0 * h10 + p1 * h01 + m1 * h11;
                    c.SmoothLen[cnt] = c.SmoothLen[cnt - 1] + Vector3.Distance(c.Smooth[cnt - 1], p);
                    c.Smooth[cnt++] = p;
                }
            }

            c.SmoothCount = cnt;
        }

        // ------------------------------------------------------------
        // Projection of paths / cones (once per frame, reused by every layer)
        // ------------------------------------------------------------

        private void VisualProjectPaths()
        {
            Vector3 lift = Vector3.up * VisualPathLift;
            Vector3 curtain = Vector3.up * VisualCurtainHeight;

            for (int n = 0; n < visualEnemyCount; n++)
            {
                if (!visualEnemies[n].HasPath)
                {
                    visualEnemies[n].PathCount = 0;
                    continue;
                }

                VisualPathCache c = visualEnemies[n].Cache;
                int b = n * VisualPathPts;
                int cnt = 0;
                float dist = 0f;

                Vector3 prev = visualEnemies[n].Position + lift;
                VisualPushPathPoint(b + cnt++, prev, 0f, curtain);

                for (int i = visualEnemies[n].Start; i < c.SmoothCount && cnt < VisualPathPts; i++)
                {
                    Vector3 pathPoint = (i == c.SmoothCount - 1 && c.DestinationInitialized)
                        ? c.DisplayDestination : c.Smooth[i];
                    Vector3 w = pathPoint + lift;
                    dist += Vector3.Distance(prev, w);
                    prev = w;
                    VisualPushPathPoint(b + cnt++, w, dist, curtain);
                }

                // screen-space normals (shared at joints -> seamless strip)
                for (int i = 0; i < cnt; i++)
                {
                    int idx = b + i;
                    bool okPrev = i > 0 && visualPathOk[idx - 1];
                    bool okNext = i < cnt - 1 && visualPathOk[idx + 1];

                    Vector2 dv;
                    if (okPrev && okNext) dv = visualPathScr[idx + 1] - visualPathScr[idx - 1];
                    else if (okNext) dv = visualPathScr[idx + 1] - visualPathScr[idx];
                    else if (okPrev) dv = visualPathScr[idx] - visualPathScr[idx - 1];
                    else dv = Vector2.right;

                    float len = dv.magnitude;
                    if (len < 0.001f)
                        visualPathNrm[idx] = i > 0 ? visualPathNrm[idx - 1] : Vector2.up;
                    else
                        visualPathNrm[idx] = new Vector2(-dv.y, dv.x) / len;
                }

                visualEnemies[n].PathCount = cnt;
            }
        }

        private void VisualPushPathPoint(int idx, Vector3 w, float dist, Vector3 curtain)
        {
            float d;
            float d2;
            visualPathWorld[idx] = w;
            visualPathDist[idx] = dist;
            visualPathOk[idx] = VisualToScreen(w, out visualPathScr[idx], out d);
            visualPathDepth[idx] = d;
            visualPathOkTop[idx] = VisualToScreen(w + curtain, out visualPathScrTop[idx], out d2);
        }

        private void VisualProjectCones()
        {
            if (!visualAttentionCones)
                return;

            for (int n = 0; n < visualEnemyCount; n++)
            {
                VisualEnemyDraw d = visualEnemies[n];
                float depth;

                float groundY = d.Position.y + 0.04f;
                Vector3 ap = d.Eye;
                Vector3 ax = d.Facing;
                Vector3 right = new Vector3(ax.z, 0f, -ax.x);

                // --- 3D vision cone (spherical cap) ---
                float cosH = Mathf.Cos(d.VisionHalf);
                float sinH = Mathf.Sin(d.VisionHalf);
                Vector3 rimC = ap + ax * (d.VisionRange * cosH);
                float rimR = d.VisionRange * sinH;

                visualConeApexOk[n] = VisualToScreen(ap, out visualConeApex[n], out depth);

                int b = n * VisualConeN;
                for (int i = 0; i < VisualConeN; i++)
                {
                    Vector3 p = rimC + (right * visualCosN[i] + Vector3.up * visualSinN[i]) * rimR;
                    if (p.y < groundY)
                        p.y = groundY;      // the floor cuts the cone
                    visualConeRimOk[b + i] = VisualToScreen(p, out visualConeRim[b + i], out depth);
                }

                // --- floor footprint sector ---
                Vector3 org = new Vector3(d.Position.x, groundY, d.Position.z);
                visualConeOrgOk[n] = VisualToScreen(org, out visualConeOrg[n], out depth);

                int fb = n * (VisualConeFootN + 1);
                for (int k = 0; k <= VisualConeFootN; k++)
                {
                    float ang = Mathf.Lerp(-d.VisionHalf, d.VisionHalf, k / (float)VisualConeFootN);
                    Vector3 dir = ax * Mathf.Cos(ang) + right * Mathf.Sin(ang);
                    visualConeFootOk[fb + k] =
                        VisualToScreen(org + dir * d.VisionRange, out visualConeFoot[fb + k], out depth);
                }
            }
        }

        // ============================================================
        // NOISE  —  Harmony hook
        // ============================================================

        private static void VisualEnsureNoiseHook()
        {
            if (visualNoiseHookTried)
                return;
            visualNoiseHookTried = true;

            try
            {
                MethodInfo target = null;
                MethodInfo[] methods = typeof(EnemyDirector).GetMethods(
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

                for (int i = 0; i < methods.Length; i++)
                {
                    MethodInfo m = methods[i];
                    if (m.Name != "SetInvestigate") continue;

                    ParameterInfo[] ps = m.GetParameters();
                    if (ps.Length >= 2 && ps[0].ParameterType == typeof(Vector3) &&
                        ps[1].ParameterType == typeof(float))
                    {
                        target = m;
                        break;
                    }
                }

                if (target == null)
                {
                    Debug.LogWarning("[WorldVisuals] EnemyDirector.SetInvestigate(Vector3, float, ...) not found; noise indicator disabled.");
                    return;
                }

                MethodInfo postfix = typeof(MainController).GetMethod(
                    "VisualNoisePostfix", BindingFlags.Static | BindingFlags.Public);

                visualHarmony = new Harmony("insightware.worldvisuals");
                visualHarmony.Patch(target, postfix: new HarmonyMethod(postfix));
                Debug.Log("[WorldVisuals] Noise hook installed on " + target.DeclaringType.Name + "." + target.Name);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[WorldVisuals] Could not install noise hook: " + ex.Message);
            }
        }

        // __0 = position, __1 = radius (injected by index: no boxing, no dependency on
        // the game's parameter names).
        public static void VisualNoisePostfix(Vector3 __0, float __1)
        {
            if (!visualNoiseIndicator || __1 < VisualNoiseMinRadius)
                return;

            try
            {
                float now = Time.unscaledTime;

                // Merge near-identical events (same spot, within 0.15 s) into one.
                for (int i = 0; i < VisualNoiseCapacity; i++)
                {
                    if (now - visualNoiseBuffer[i].Time > 0.15f) continue;
                    if ((visualNoiseBuffer[i].Position - __0).sqrMagnitude > 0.25f) continue;

                    if (__1 > visualNoiseBuffer[i].Radius)
                    {
                        visualNoiseBuffer[i].Radius = __1;
                        visualNoiseBuffer[i].Text = null;
                    }
                    return;
                }

                visualNoiseBuffer[visualNoiseHead].Position = __0;
                visualNoiseBuffer[visualNoiseHead].Radius = __1;
                visualNoiseBuffer[visualNoiseHead].Time = now;
                visualNoiseBuffer[visualNoiseHead].Text = null;
                visualNoiseHead = (visualNoiseHead + 1) % VisualNoiseCapacity;
            }
            catch
            {
            }
        }

        // ============================================================
        // NOISE  —  3D sphere geometry
        // ============================================================

        private void VisualEmitNoiseSpheres(VisualLayer layer)
        {
            int stride = VisualSphLon + 1;

            for (int s = 0; s < visualSphereCount; s++)
            {
                VisualSphereDraw sp = visualSpheres[s];
                int b = s * VisualSphPts;

                // ---------- translucent shell (fresnel fill) ----------
                if (layer == VisualLayer.Fill)
                {
                    float baseA = 0.20f * sp.Fade * sp.Flash;

                    for (int i = 0; i < VisualSphLat; i++)
                    {
                        for (int j = 0; j < VisualSphLon; j++)
                        {
                            int i00 = b + i * stride + j;
                            int i01 = i00 + 1;
                            int i10 = i00 + stride;
                            int i11 = i10 + 1;

                            if (!(visualSphOk[i00] && visualSphOk[i01] && visualSphOk[i10] && visualSphOk[i11]))
                                continue;

                            Color c00 = VisualWithAlpha(VisualNoiseColor, baseA * visualSphFill[i00]);
                            Color c01 = VisualWithAlpha(VisualNoiseColor, baseA * visualSphFill[i01]);
                            Color c10 = VisualWithAlpha(VisualNoiseColor, baseA * visualSphFill[i10]);
                            Color c11 = VisualWithAlpha(VisualNoiseColor, baseA * visualSphFill[i11]);

                            VisualTri(visualSphScr[i00], c00, visualSphScr[i01], c01, visualSphScr[i11], c11);
                            VisualTri(visualSphScr[i00], c00, visualSphScr[i11], c11, visualSphScr[i10], c10);
                        }
                    }
                    continue;
                }

                bool glow = layer == VisualLayer.Glow;
                float lw = glow ? 2.6f : 0.85f;
                float la = (glow ? 0.10f : 0.60f) * sp.Fade * sp.Flash;

                // ---------- meridians ----------
                for (int j = 0; j < VisualSphLon; j += 2)
                {
                    for (int i = 0; i < VisualSphLat; i++)
                    {
                        int i0 = b + i * stride + j;
                        int i1 = i0 + stride;
                        if (!visualSphOk[i0] || !visualSphOk[i1])
                            continue;

                        float f = 0.5f * (visualSphLine[i0] + visualSphLine[i1]);
                        Color c = VisualWithAlpha(VisualNoiseColor, la * f);
                        VisualRibbon(visualSphScr[i0], visualSphScr[i1], lw, c, c);
                    }
                }

                // ---------- parallels (equator emphasised) ----------
                for (int i = 2; i < VisualSphLat; i += 2)
                {
                    bool equator = i == VisualSphLat / 2;
                    float wMul = equator ? 1.35f : 1f;
                    float aMul = equator ? 1.50f : 1f;

                    for (int j = 0; j < VisualSphLon; j++)
                    {
                        int i0 = b + i * stride + j;
                        int i1 = i0 + 1;
                        if (!visualSphOk[i0] || !visualSphOk[i1])
                            continue;

                        float f = 0.5f * (visualSphLine[i0] + visualSphLine[i1]);
                        Color c = VisualWithAlpha(VisualNoiseColor, la * aMul * f);
                        VisualRibbon(visualSphScr[i0], visualSphScr[i1], lw * wMul, c, c);
                    }
                }

                // ---------- trailing wave shell: three great circles ----------
                if (sp.WaveT < 0.98f)
                {
                    float wr = sp.FullRadius * sp.WaveT;
                    float wa = (glow ? 0.07f : 0.45f) * (1f - sp.WaveT) * sp.Fade;
                    float ww = glow ? 2.4f : 0.9f;
                    Color wc = VisualWithAlpha(Color.Lerp(VisualNoiseColor, Color.white, 0.35f), wa);

                    VisualArc3D(sp.Center, Vector3.right, Vector3.forward, wr, 0f, Mathf.PI * 2f, ww, wc);
                    VisualArc3D(sp.Center, Vector3.right, Vector3.up, wr, 0f, Mathf.PI * 2f, ww, wc);
                    VisualArc3D(sp.Center, Vector3.forward, Vector3.up, wr, 0f, Mathf.PI * 2f, ww, wc);
                }

                // ---------- source marker ----------
                if (!glow)
                {
                    Vector2 sc;
                    float depth;
                    if (VisualToScreen(sp.Center, out sc, out depth))
                        VisualDiamond(sc, Mathf.Clamp(VisualPx(0.09f, depth), 2.6f, 6f),
                            VisualWithAlpha(Color.white, 0.9f * sp.Fade));
                }
            }
        }

        // ============================================================
        // ATTACK FIELD GRID  --  a barely-visible transparent red grid
        // sphere around each monster that smoothly reforms into the
        // attack-zone grid while the monster attacks (fully 3D).
        // ============================================================

        private void VisualEmitAttackFields(VisualLayer layer)
        {
            // The grid is line work only: no translucent fill pass.
            if (layer == VisualLayer.Fill)
                return;

            bool glow = layer == VisualLayer.Glow;
            float lw = glow ? 2.4f : 0.85f;
            // The glow pass is a wide halo: same colour at a fraction of the alpha.
            float layerA = glow ? 0.35f : 1f;

            for (int n = 0; n < visualEnemyCount; n++)
            {
                VisualEnemyDraw d = visualEnemies[n];
                float morph = Mathf.Clamp01(d.Morph);

                // Idle: barely visible. Attacking: slightly more visible.
                float baseA = Mathf.Lerp(0.115f, 0.30f, morph) * d.Alpha * layerA;
                if (baseA < 0.004f)
                    continue;

                Color col = Color.Lerp(
                    new Color(1f, 0.28f, 0.24f),
                    new Color(1f, 0.16f, 0.12f),
                    morph);

                Vector3 center = d.Position + Vector3.up * 0.9f;
                float radius = visualAttackFieldRadius;

                // ---------------- grid sphere (fades out while attacking) --
                float sphereA = baseA * (1f - morph);
                if (sphereA > 0.004f)
                {
                    float rs = radius * (1f - 0.22f * morph);
                    Color cs = VisualWithAlpha(col, sphereA);

                    // three meridian great-circles
                    for (int k = 0; k < 3; k++)
                    {
                        float ang = k * Mathf.PI / 3f;
                        Vector3 axis = new Vector3(Mathf.Cos(ang), 0f, Mathf.Sin(ang));
                        VisualArc3D(center, axis, Vector3.up, rs,
                            0f, Mathf.PI * 2f, lw, cs);
                    }

                    // parallels: two latitude rings + an emphasised equator
                    for (int k = -1; k <= 1; k++)
                    {
                        float lat = k * 38f * Mathf.Deg2Rad;
                        float rr = rs * Mathf.Cos(lat);
                        Vector3 pc = center + Vector3.up * (rs * Mathf.Sin(lat));
                        VisualArc3D(pc, Vector3.right, Vector3.forward, rr,
                            0f, Mathf.PI * 2f, lw * (k == 0 ? 1.3f : 1f), cs);
                    }
                }

                // ------------- attack-zone grid (fades in while attacking) --
                float coneA = baseA * morph;
                if (coneA > 0.004f)
                {
                    Vector3 fwd = d.Facing.sqrMagnitude > 0.01f ? d.Facing : Vector3.forward;
                    fwd.y = 0f;
                    if (fwd.sqrMagnitude < 0.0001f)
                        fwd = Vector3.forward;
                    fwd.Normalize();

                    Vector3 up = Vector3.up;
                    Vector3 side = Vector3.Cross(up, fwd).normalized;
                    if (side.sqrMagnitude < 0.0001f)
                        side = Vector3.right;

                    Vector3 apex = d.Position + Vector3.up * 0.55f;
                    float len = radius * 1.15f;
                    const float halfAngle = 32f * Mathf.Deg2Rad;

                    Color cc = VisualWithAlpha(col, coneA);

                    // cross rings of the zone cone (rim emphasised)
                    for (int k = 1; k <= 3; k++)
                    {
                        float t = k / 3f;
                        float rr = Mathf.Tan(halfAngle) * len * t;
                        Vector3 rc = apex + fwd * (len * t);
                        VisualArc3D(rc, side, up, rr,
                            0f, Mathf.PI * 2f, lw * (k == 3 ? 1.35f : 1f), cc);
                    }

                    // four ribs from apex to the rim
                    float rimR = Mathf.Tan(halfAngle) * len;
                    Vector3 rimC = apex + fwd * len;
                    for (int k = 0; k < 4; k++)
                    {
                        float ang = k * Mathf.PI * 0.5f + Mathf.PI * 0.25f;
                        Vector3 rim = rimC +
                            (side * Mathf.Cos(ang) + up * Mathf.Sin(ang)) * rimR;
                        VisualSegment(apex, rim, lw, cc);
                    }
                }
            }
        }

        // ============================================================
        // ATTENTION CONES  —  geometry
        // ============================================================

        private void VisualEmitCones(VisualLayer layer)
        {
            float t = visualFrameTime;

            for (int n = 0; n < visualEnemyCount; n++)
            {
                VisualEnemyDraw d = visualEnemies[n];

                float aggr = d.Aggr;
                float intensity = Mathf.Lerp(0.60f, 1.15f, aggr);
                float pulse = 0.5f + 0.5f * Mathf.Sin(t * (1.6f + 5.5f * aggr));
                float ka = d.Alpha * intensity * (1f + 0.30f * aggr * pulse);

                Color col = d.Color;
                Color hear = Color.Lerp(col, Color.white, 0.22f);

                int b = n * VisualConeN;
                int fb = n * (VisualConeFootN + 1);
                Vector3 hc = new Vector3(d.Position.x, d.Position.y + 0.05f, d.Position.z);

                // =================== FILL ===================
                if (layer == VisualLayer.Fill)
                {
                    // cone surface: strong at the eye, fading to the rim
                    if (visualConeApexOk[n])
                    {
                        Color cApex = VisualWithAlpha(col, 0.17f * ka);
                        Color cRim = VisualWithAlpha(col, 0.035f * ka);
                        for (int i = 0; i < VisualConeN; i++)
                        {
                            int j = (i + 1) % VisualConeN;
                            if (!visualConeRimOk[b + i] || !visualConeRimOk[b + j])
                                continue;
                            VisualTri(visualConeApex[n], cApex, visualConeRim[b + i], cRim, visualConeRim[b + j], cRim);
                        }
                    }

                    // floor footprint
                    if (visualConeOrgOk[n])
                    {
                        Color cOrg = VisualWithAlpha(col, 0.14f * ka);
                        Color cFoot = VisualWithAlpha(col, 0.02f * ka);
                        for (int k = 0; k < VisualConeFootN; k++)
                        {
                            if (!visualConeFootOk[fb + k] || !visualConeFootOk[fb + k + 1])
                                continue;
                            VisualTri(visualConeOrg[n], cOrg, visualConeFoot[fb + k], cFoot,
                                visualConeFoot[fb + k + 1], cFoot);
                        }
                    }

                    // hearing disc
                    VisualDiscFill(hc, d.HearRadius,
                        VisualWithAlpha(hear, 0f), VisualWithAlpha(hear, 0.07f * ka));
                    continue;
                }

                bool glow = layer == VisualLayer.Glow;
                float lw = glow ? 2.6f : 0.9f;
                float lineA = (glow ? 0.10f : 0.70f) * ka;

                // ----- rim ring -----
                Color rimCol = VisualWithAlpha(col, lineA);
                for (int i = 0; i < VisualConeN; i++)
                {
                    int j = (i + 1) % VisualConeN;
                    if (!visualConeRimOk[b + i] || !visualConeRimOk[b + j])
                        continue;
                    VisualRibbon(visualConeRim[b + i], visualConeRim[b + j], lw, rimCol, rimCol);
                }

                // ----- spokes (core only) -----
                if (!glow && visualConeApexOk[n])
                {
                    Color sA = VisualWithAlpha(col, 0.55f * ka);
                    Color sB = VisualWithAlpha(col, 0.20f * ka);
                    for (int i = 0; i < VisualConeN; i += 4)
                    {
                        if (!visualConeRimOk[b + i])
                            continue;
                        VisualRibbon(visualConeApex[n], visualConeRim[b + i], 0.7f, sA, sB);
                    }
                }

                // ----- footprint outline -----
                if (visualConeOrgOk[n])
                {
                    Color fc = VisualWithAlpha(col, lineA * 0.85f);
                    for (int k = 0; k < VisualConeFootN; k++)
                    {
                        if (!visualConeFootOk[fb + k] || !visualConeFootOk[fb + k + 1])
                            continue;
                        VisualRibbon(visualConeFoot[fb + k], visualConeFoot[fb + k + 1], lw, fc, fc);
                    }

                    if (visualConeFootOk[fb])
                        VisualRibbon(visualConeOrg[n], visualConeFoot[fb], lw * 0.8f, fc, fc);
                    if (visualConeFootOk[fb + VisualConeFootN])
                        VisualRibbon(visualConeOrg[n], visualConeFoot[fb + VisualConeFootN], lw * 0.8f, fc, fc);
                }

                // ----- hearing zone: dashed ring + dome frame -----
                float hw = glow ? 2.4f : 0.9f;
                float hearA = (glow ? 0.07f : 0.50f) * ka;
                Color hc1 = VisualWithAlpha(hear, hearA);
                Color hc2 = VisualWithAlpha(hear, hearA * 0.55f);

                const int dashes = 14;
                float stepA = Mathf.PI * 2f / dashes;
                float rot = t * (0.35f + 0.90f * aggr);
                for (int q = 0; q < dashes; q++)
                    VisualArc3D(hc, Vector3.right, Vector3.forward, d.HearRadius,
                        rot + q * stepA, stepA * 0.55f, hw, hc1);

                VisualArc3D(hc, Vector3.right, Vector3.up, d.HearRadius, 0f, Mathf.PI, hw * 0.8f, hc2);
                VisualArc3D(hc, Vector3.forward, Vector3.up, d.HearRadius, 0f, Mathf.PI, hw * 0.8f, hc2);

                // ----- eye marker -----
                if (!glow && visualConeApexOk[n])
                {
                    float depth;
                    Vector2 sc;
                    if (VisualToScreen(d.Eye, out sc, out depth))
                        VisualDiamond(sc, Mathf.Clamp(VisualPx(0.07f, depth), 2.2f, 5f),
                            VisualWithAlpha(Color.white, 0.85f * d.Alpha));
                }
            }
        }

        // ============================================================
        // TRAJECTORY  —  geometry
        // ============================================================

        private void VisualEmitPaths(VisualLayer layer)
        {
            float t = visualFrameTime;
            float pulse = 0.5f + 0.5f * Mathf.Sin(t * 3.2f);

            for (int n = 0; n < visualEnemyCount; n++)
            {
                VisualEnemyDraw d = visualEnemies[n];
                if (!d.HasPath || d.PathCount < 2)
                    continue;

                int b = n * VisualPathPts;
                int cnt = d.PathCount;
                float total = Mathf.Max(visualPathDist[b + cnt - 1], 0.01f);
                Color col = d.Color;
                float a = d.Alpha;

                Vector3 dest = visualPathWorld[b + cnt - 1];
                dest.y -= VisualPathLift - 0.05f;
                float destinationAlpha = d.DestinationAlpha;           // reticle lies almost on the floor
                float pillarH = d.Heading ? VisualPillarHeight * 1.25f : VisualPillarHeight;

                // =================== FILL ===================
                if (layer == VisualLayer.Fill)
                {
                    // light curtain standing on the path
                    for (int i = 0; i < cnt - 1; i++)
                    {
                        int i0 = b + i;
                        int i1 = i0 + 1;
                        if (!(visualPathOk[i0] && visualPathOk[i1] && visualPathOkTop[i0] && visualPathOkTop[i1]))
                            continue;

                        float f0 = a * 0.22f * VisualPathAlphaAlong(visualPathDist[i0]) * VisualRamp(visualPathDist[i0]);
                        float f1 = a * 0.22f * VisualPathAlphaAlong(visualPathDist[i1]) * VisualRamp(visualPathDist[i1]);
                        Color b0 = VisualWithAlpha(col, f0);
                        Color b1 = VisualWithAlpha(col, f1);
                        Color t0 = VisualWithAlpha(col, 0f);
                        Color t1 = VisualWithAlpha(col, 0f);

                        VisualTri(visualPathScr[i0], b0, visualPathScr[i1], b1, visualPathScrTop[i1], t1);
                        VisualTri(visualPathScr[i0], b0, visualPathScrTop[i1], t1, visualPathScrTop[i0], t0);
                    }

                    // pillar at the destination: two crossing translucent planes
                    VisualPillarFill(dest, new Vector3(1f, 0f, 0f), 0.34f, pillarH, col, a * destinationAlpha * (d.Heading ? 0.34f : 0.26f));
                    VisualPillarFill(dest, new Vector3(0f, 0f, 1f), 0.34f, pillarH, col, a * destinationAlpha * (d.Heading ? 0.34f : 0.26f));
                    continue;
                }

                bool glow = layer == VisualLayer.Glow;

                // ----- ribbon: perspective-correct width, shared joints, fades along the path -----
                float widthM = glow ? (d.Heading ? 0.085f : 0.065f) : (d.Heading ? 0.030f : 0.022f);
                float minPx = glow ? 2.2f : 0.9f;
                VisualEmitStrip(b, cnt, widthM, minPx, minPx * 5f, col, a * (glow ? 0.20f : 0.95f));

                // ----- scanner ring under the enemy -----
                Vector3 ep = d.Position + Vector3.up * 0.06f;
                VisualGroundRing(ep, 0.55f, glow ? 3.0f : 1.1f, VisualWithAlpha(col, a * (glow ? 0.16f : 0.80f)));

                float rot = t * 1.6f;
                for (int k = 0; k < 3; k++)
                    VisualGroundArc(ep, 0.82f, rot + k * 2.0944f, 1.05f, glow ? 2.4f : 0.9f,
                        VisualWithAlpha(col, a * (glow ? 0.12f : 0.70f)));

                if (d.Heading)
                    VisualGroundRing(ep, 0.9f + 0.55f * pulse, glow ? 2.6f : 0.9f,
                        VisualWithAlpha(col, a * (glow ? 0.12f : 0.55f) * (1f - pulse)));

                // ----- destination reticle -----
                VisualGroundRing(dest, 0.36f + 0.10f * pulse, glow ? 3.0f : 1.1f,
                    VisualWithAlpha(col, a * destinationAlpha * (glow ? 0.18f : 0.90f)));

                float arcRot = -t * 0.9f;
                for (int k = 0; k < 4; k++)
                    VisualGroundArc(dest, 0.66f, arcRot + k * 1.5708f, 0.50f, glow ? 2.4f : 0.9f,
                        VisualWithAlpha(col, a * destinationAlpha * (glow ? 0.14f : 0.75f)));

                if (glow)
                    continue;

                // ----- core-only: cross, pillar edges, floating diamond, chevrons -----
                Color crossCol = VisualWithAlpha(col, a * destinationAlpha * 0.9f);
                VisualSegment(dest + new Vector3(-0.22f, 0f, 0f), dest + new Vector3(0.22f, 0f, 0f), 1.0f, crossCol);
                VisualSegment(dest + new Vector3(0f, 0f, -0.22f), dest + new Vector3(0f, 0f, 0.22f), 1.0f, crossCol);

                Color edgeBase = VisualWithAlpha(col, a * destinationAlpha * 0.85f);
                Color edgeTop = VisualWithAlpha(col, 0f);
                Vector3 up = Vector3.up * pillarH;
                const float hw = 0.34f;
                VisualSegmentW(dest + new Vector3(hw, 0f, 0f), dest + new Vector3(hw, 0f, 0f) + up, 0.016f, 0.8f, 2.5f, edgeBase, edgeTop);
                VisualSegmentW(dest + new Vector3(-hw, 0f, 0f), dest + new Vector3(-hw, 0f, 0f) + up, 0.016f, 0.8f, 2.5f, edgeBase, edgeTop);
                VisualSegmentW(dest + new Vector3(0f, 0f, hw), dest + new Vector3(0f, 0f, hw) + up, 0.016f, 0.8f, 2.5f, edgeBase, edgeTop);
                VisualSegmentW(dest + new Vector3(0f, 0f, -hw), dest + new Vector3(0f, 0f, -hw) + up, 0.016f, 0.8f, 2.5f, edgeBase, edgeTop);

                Vector3 topPos = dest + Vector3.up * (pillarH + 0.15f + 0.08f * Mathf.Sin(t * 2.5f));
                Vector2 ds;
                float dd;
                if (VisualToScreen(topPos, out ds, out dd))
                    VisualDiamond(ds, Mathf.Clamp(VisualPx(0.10f, dd), 2.6f, 7f),
                        VisualWithAlpha(Color.Lerp(col, Color.white, 0.55f), a * destinationAlpha * 0.95f));

                VisualEmitChevrons(b, cnt, total, col, a, d.Heading, t);
            }
        }

        // Ribbon along the projected points: width in world metres converted to pixels at
        // each point's depth, shared normals at joints.
        private void VisualEmitStrip(int b, int cnt, float widthM, float minPx, float maxPx, Color col, float alphaBase)
        {
            for (int i = 0; i < cnt - 1; i++)
            {
                int i0 = b + i;
                int i1 = i0 + 1;
                if (!visualPathOk[i0] || !visualPathOk[i1])
                    continue;

                float a0 = alphaBase * VisualPathAlphaAlong(visualPathDist[i0]) * VisualRamp(visualPathDist[i0]);
                float a1 = alphaBase * VisualPathAlphaAlong(visualPathDist[i1]) * VisualRamp(visualPathDist[i1]);

                float w0 = Mathf.Clamp(VisualPx(widthM, visualPathDepth[i0]), minPx, maxPx);
                float w1 = Mathf.Clamp(VisualPx(widthM, visualPathDepth[i1]), minPx, maxPx);

                Vector2 s0 = visualPathScr[i0];
                Vector2 s1 = visualPathScr[i1];
                Vector2 n0 = visualPathNrm[i0] * w0;
                Vector2 n1 = visualPathNrm[i1] * w1;

                VisualQuad(s0 + n0, s0 - n0, VisualWithAlpha(col, a0),
                    s1 - n1, s1 + n1, VisualWithAlpha(col, a1));
            }
        }

        // V-shaped arrows lying on the floor and flowing along the path.
        private void VisualEmitChevrons(int b, int cnt, float total, Color col, float a, bool heading, float t)
        {
            float spacing = heading ? 1.25f : 1.80f;
            float speed = heading ? 3.4f : 2.2f;
            float s = Mathf.Repeat(t * speed, spacing);
            Color cc = Color.Lerp(col, Color.white, 0.5f);

            int seg = 0;
            int guard = 0;
            while (s < total && guard++ < 60)
            {
                while (seg < cnt - 2 && visualPathDist[b + seg + 1] < s)
                    seg++;

                Vector3 p0 = visualPathWorld[b + seg];
                Vector3 p1 = visualPathWorld[b + seg + 1];
                float sl = visualPathDist[b + seg + 1] - visualPathDist[b + seg];
                float f = sl > 0.0001f ? (s - visualPathDist[b + seg]) / sl : 0f;
                Vector3 p = Vector3.Lerp(p0, p1, Mathf.Clamp01(f));

                Vector3 tg = p1 - p0;
                tg.y = 0f;
                if (tg.sqrMagnitude > 0.000001f)
                {
                    tg.Normalize();
                    Vector3 sd = new Vector3(tg.z, 0f, -tg.x);

                    float al = a * 0.95f * VisualPathAlphaAlong(s) *
                               VisualSmooth(s / 1.0f) * VisualSmooth((total - s) / 1.4f);

                    if (al > 0.01f)
                    {
                        Vector3 tip = p + tg * 0.26f;
                        Vector3 l = p - tg * 0.16f + sd * 0.27f;
                        Vector3 r = p - tg * 0.16f - sd * 0.27f;
                        Color c1 = VisualWithAlpha(cc, al);
                        VisualSegmentW(l, tip, 0.032f, 1.0f, 4.5f, c1, c1);
                        VisualSegmentW(r, tip, 0.032f, 1.0f, 4.5f, c1, c1);
                    }
                }

                s += spacing;
            }
        }

        // Vertical translucent plane (bright at the floor, transparent at the top).
        private static void VisualPillarFill(Vector3 center, Vector3 axis, float halfWidth, float height, Color col, float alpha)
        {
            Vector3 a = center - axis * halfWidth;
            Vector3 b = center + axis * halfWidth;
            Vector3 up = Vector3.up * height;

            Vector2 sa, sb, sat, sbt;
            float d;
            if (!VisualToScreen(a, out sa, out d)) return;
            if (!VisualToScreen(b, out sb, out d)) return;
            if (!VisualToScreen(a + up, out sat, out d)) return;
            if (!VisualToScreen(b + up, out sbt, out d)) return;

            Color cb = VisualWithAlpha(col, alpha);
            Color ct = VisualWithAlpha(col, 0f);
            VisualTri(sa, cb, sb, cb, sbt, ct);
            VisualTri(sa, cb, sbt, ct, sat, ct);
        }

        // ============================================================
        // TAGS  (IMGUI chips drawn after the GL pass)
        // ============================================================

        private void VisualQueueLabel(int id, Vector3 anchor, string top, string bottom, Color accent, float alpha)
        {
            if (visualLabelCount >= VisualMaxLabels)
                return;

            VisualLabel l;
            l.Id = id;
            l.Anchor = anchor;
            l.Top = top;
            l.Bottom = bottom;
            l.Accent = accent;
            l.Alpha = alpha;
            visualLabels[visualLabelCount++] = l;
        }

        private void VisualDrawLabels()
        {
            if (visualLabelCount == 0)
                return;

            VisualEnsureChipResources();

            // Compact labels stay at their projected world position and slide off the screen
            // with it. Where two of them meet, the later one glides above the earlier one.
            const float w = 88f;
            const float h = 26f;
            const float anchorGap = 3f;
            Color previous = GUI.color;
            visualDrawnLabelRectCount = 0;

            for (int i = 0; i < visualLabelCount; i++)
            {
                VisualLabel l = visualLabels[i];
                Vector2 sp;
                float depth;
                if (!VisualToScreen(l.Anchor, out sp, out depth) || depth <= VisualNear)
                    continue;

                int meters;
                // sp is already in GUI screen pixels (see VisualToScreen) - the
                // same space every ESP label draws in - so no flip is needed.
                Vector2 pin = SnapEsp(l.Id, EspKindWorldTag, sp, depth, out meters);
                Rect r = new Rect(pin.x - w * 0.5f, pin.y - h - anchorGap, w, h);
                if (r.xMax < 0f || r.yMax < 0f || r.x > Screen.width || r.y > Screen.height)
                    continue;

                r.y -= VisualLiftLabel(l.Id, r);

                int parts = EspMask.Split(r);
                for (int part = 0; part < parts; part++)
                {
                    EspMask.Enter(part);
                    VisualDrawChip(r, l);
                    EspMask.Leave();
                }
            }

            GUI.color = previous;
        }

        private float VisualLiftLabel(int id, Rect r)
        {
            const float gap = 2f;
            const float keep = 8f;      // stay raised until the tags are clearly apart

            VisualLabelLift lift;
            if (!visualLabelLifts.TryGetValue(id, out lift) && visualLabelLifts.Count > 256)
                visualLabelLifts.Clear();

            bool continued = Time.frameCount - lift.Frame <= 2;
            float margin = continued && lift.Raised ? keep : 0f;

            Rect place = r;
            bool moved = true;
            for (int pass = 0; moved && pass < 4; pass++)
            {
                moved = false;
                for (int j = 0; j < visualDrawnLabelRectCount; j++)
                {
                    Rect other = visualDrawnLabelRects[j];
                    if (place.xMin < other.xMax + margin && place.xMax > other.xMin - margin &&
                        place.yMin < other.yMax + margin && place.yMax > other.yMin)
                    {
                        place.y = other.yMin - gap - place.height;
                        moved = true;
                    }
                }
            }
            visualDrawnLabelRects[visualDrawnLabelRectCount++] = place;

            float target = r.y - place.y;
            lift.Pixels = continued ? EspEase(lift.Pixels, target, 14f) : target;
            lift.Raised = target > 0f;
            lift.Frame = Time.frameCount;
            visualLabelLifts[id] = lift;
            return Mathf.Round(lift.Pixels);
        }

        private void VisualDrawChip(Rect r, VisualLabel l)
        {
            // Chip body.
            GUI.color = new Color(1f, 1f, 1f, 0.95f * l.Alpha);
            GUI.DrawTexture(r, visualChipBackground, ScaleMode.StretchToFill, true);

            // Accent bar.
            GUI.color = new Color(l.Accent.r, l.Accent.g, l.Accent.b, 0.95f * l.Alpha);
            GUI.DrawTexture(new Rect(r.x + 4f, r.y + 5f, 2f, r.height - 10f),
                Texture2D.whiteTexture, ScaleMode.StretchToFill, true);

            GUI.color = Color.white;
            visualChipTopStyle.normal.textColor = new Color(0.74f, 0.80f, 0.90f, 0.92f * l.Alpha);
            GUI.Label(new Rect(r.x + 10f, r.y + 1f, r.width - 13f, 11f), l.Top, visualChipTopStyle);

            Color bottom = Color.Lerp(l.Accent, Color.white, 0.35f);
            visualChipBottomStyle.normal.textColor = new Color(bottom.r, bottom.g, bottom.b, l.Alpha);
            GUI.Label(new Rect(r.x + 10f, r.y + 12f, r.width - 13f, 13f), l.Bottom, visualChipBottomStyle);
        }

        private static void VisualEnsureChipResources()
        {
            if (visualChipBackground == null)
            {
                visualChipBackground = UIThemeStyleRender.CreateRoundedTexture(
                    224, 64, 16,
                    new Color(0.030f, 0.040f, 0.062f, 0.80f),
                    new Color(0.38f, 0.50f, 0.74f, 0.32f));
            }

            if (visualChipTopStyle == null)
            {
                visualChipTopStyle = new GUIStyle(GUI.skin.label)
                {
                    alignment = TextAnchor.MiddleLeft,
                    fontSize = 8,
                    fontStyle = FontStyle.Normal,
                    wordWrap = false,
                    clipping = TextClipping.Clip,
                    padding = new RectOffset(0, 0, 0, 0),
                    margin = new RectOffset(0, 0, 0, 0)
                };
            }

            if (visualChipBottomStyle == null)
            {
                visualChipBottomStyle = new GUIStyle(GUI.skin.label)
                {
                    alignment = TextAnchor.MiddleLeft,
                    fontSize = 10,
                    fontStyle = FontStyle.Bold,
                    wordWrap = false,
                    clipping = TextClipping.Clip,
                    padding = new RectOffset(0, 0, 0, 0),
                    margin = new RectOffset(0, 0, 0, 0)
                };
            }
        }

        // ============================================================
        // HELPERS  —  colours, text, easing
        // ============================================================

        // 0 = calm blue, 0.5 = yellow, 1 = red.
        private static Color VisualAggressionColor(float aggr)
        {
            aggr = Mathf.Clamp01(aggr);
            if (aggr < 0.5f)
                return Color.Lerp(VisualCalmColor, VisualWarnColor, aggr / 0.5f);
            return Color.Lerp(VisualWarnColor, VisualDangerColor, (aggr - 0.5f) / 0.5f);
        }

        // Fade with distance along the path (absolute metres: long paths stay readable).
        private static float VisualPathAlphaAlong(float dist)
        {
            return 1f - 0.65f * Mathf.Clamp01(dist / 30f);
        }

        // Soft fade-in right at the enemy so the ribbon does not start with a hard edge.
        private static float VisualRamp(float dist)
        {
            return Mathf.Lerp(0.30f, 1f, Mathf.Clamp01(dist / 0.8f));
        }

        private static string VisualFormatEta(bool hasEta, float eta)
        {
            if (!hasEta)
                return "--";
            if (eta > 99f)
                return "> 99 s";

            int totalMs = Mathf.Clamp(Mathf.RoundToInt(eta * 1000f), 0, 99999);
            int s = totalMs / 1000;
            int ms = totalMs % 1000;
            return s > 0 ? s + " s " + ms.ToString("000") + " ms" : ms + " ms";
        }

        private static string VisualCleanName(string raw)
        {
            if (string.IsNullOrEmpty(raw))
                return "Enemy";

            string s = raw.Replace("(Clone)", "").Trim();
            if (s.StartsWith("Enemy - ", StringComparison.OrdinalIgnoreCase))
                s = s.Substring(8);
            return s.Length == 0 ? "Enemy" : s;
        }

        private static Color VisualWithAlpha(Color c, float a)
        {
            c.a = Mathf.Clamp01(a);
            return c;
        }

        private static float VisualSmooth(float t)
        {
            t = Mathf.Clamp01(t);
            return t * t * (3f - 2f * t);
        }

        private static float VisualEaseOut(float t)
        {
            t = Mathf.Clamp01(t);
            float u = 1f - t;
            return 1f - u * u * u;
        }

        // ============================================================
        // REFLECTION HELPERS  (cached, null-safe)
        // ============================================================

        private static MemberInfo VisualFindMember(Type type, string name)
        {
            Dictionary<string, MemberInfo> byName;
            if (!visualMemberCache.TryGetValue(type, out byName))
            {
                byName = new Dictionary<string, MemberInfo>(8);
                visualMemberCache[type] = byName;
            }

            MemberInfo m;
            if (byName.TryGetValue(name, out m))
                return m;     // may be null: misses are cached too

            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            m = type.GetField(name, flags);
            if (m == null)
            {
                PropertyInfo p = type.GetProperty(name, flags);
                if (p != null && p.CanRead && p.GetIndexParameters().Length == 0)
                    m = p;
            }

            byName[name] = m;
            return m;
        }

        private static object VisualGetMember(object obj, string name)
        {
            if (obj == null)
                return null;

            MemberInfo m = VisualFindMember(obj.GetType(), name);
            if (m == null)
                return null;

            try
            {
                FieldInfo f = m as FieldInfo;
                if (f != null)
                    return f.GetValue(obj);
                return ((PropertyInfo)m).GetValue(obj, null);
            }
            catch
            {
                return null;
            }
        }

        private static object VisualGetMember2(object obj, string a, string b)
        {
            object v = VisualGetMember(obj, a);
            return v != null ? v : VisualGetMember(obj, b);
        }

        private static float VisualReadFloat(object obj, string a, string b)
        {
            object v = VisualGetMember2(obj, a, b);
            if (v is float) return (float)v;
            if (v is int) return (int)v;
            if (v is double) return (float)(double)v;
            return float.NaN;
        }

        // One-time diagnostics: lists members whose names look relevant, so the lookup
        // names above can be matched to the game's real ones.
        private static void VisualLogMembersOnce(object obj)
        {
            if (obj == null)
                return;

            Type type = obj.GetType();
            if (!visualLoggedTypes.Add(type))
                return;

            try
            {
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                StringBuilder sb = new StringBuilder("[WorldVisuals] " + type.Name + " members: ");

                foreach (FieldInfo fi in type.GetFields(flags))
                    if (VisualNameInteresting(fi.Name))
                        sb.Append(fi.FieldType.Name).Append(' ').Append(fi.Name).Append("; ");

                foreach (PropertyInfo pi in type.GetProperties(flags))
                    if (VisualNameInteresting(pi.Name))
                        sb.Append(pi.PropertyType.Name).Append(' ').Append(pi.Name).Append("; ");

                Debug.Log(sb.ToString());
            }
            catch
            {
            }
        }

        private static bool VisualNameInteresting(string name)
        {
            string l = name.ToLowerInvariant();
            for (int i = 0; i < visualLogKeywords.Length; i++)
                if (l.Contains(visualLogKeywords[i]))
                    return true;
            return false;
        }

        // ============================================================
        // PROJECTION + DRAWING PRIMITIVES  (screen-space GL)
        // ============================================================

        private static float VisualDepth(Vector3 w)
        {
            return visualVP.m30 * w.x + visualVP.m31 * w.y + visualVP.m32 * w.z + visualVP.m33;
        }

        // World -> screen pixels in GUI space: origin at the TOP-LEFT of the
        // screen, y growing DOWNWARD - the very same point the 2D ESP visuals
        // (labels, boxes, cart HUD) hand to GUI.DrawTexture / GUI.Label.
        //
        // This is deliberately the EXACT anchor chain of the 2D visuals:
        // EspWorldToViewport, which shares the per-frame camera basis and the
        // camera's real projection matrix with every label, then
        // EspViewportToScreen, which maps into the rect the game actually
        // displays its rendered picture in. The 2D visuals are pixel-perfect on
        // the game's distorted picture; the 3D visuals now read the same basis,
        // the same matrix, the same display rect and the same screen mapping,
        // so they cannot disagree with them or float off their objects.
        // False when the point is behind the near plane.
        private static bool VisualToScreen(Vector3 w, out Vector2 s, out float depth)
        {
            s = default(Vector2);
            if (visualFrameCam == null)
            {
                depth = -1f;
                return false;
            }

            Vector3 viewport = EspWorldToViewport(visualFrameCam, w);
            depth = viewport.z;
            if (viewport.z <= 0f || viewport.z < VisualNear * 0.5f)
                return false;

            s = EspViewportToScreen(viewport);
            return true;
        }

        // Pixels covered by `meters` at the given depth.
        private static float VisualPx(float meters, float depth)
        {
            return meters * visualProjScaleY / Mathf.Max(depth, VisualNear);
        }

        // Projects a world segment, clipping it against the camera's near plane so lines
        // that run behind or past the camera are still drawn correctly.
        private static bool VisualProjectSegmentD(Vector3 a, Vector3 b,
            out Vector2 sa, out Vector2 sb, out float da, out float db)
        {
            sa = default(Vector2);
            sb = default(Vector2);
            da = 0f;
            db = 0f;

            float za = VisualDepth(a);
            float zb = VisualDepth(b);
            if (za < VisualNear && zb < VisualNear)
                return false;

            if (za < VisualNear)
                a = Vector3.Lerp(a, b, (VisualNear - za) / (zb - za));
            else if (zb < VisualNear)
                b = Vector3.Lerp(b, a, (VisualNear - zb) / (za - zb));

            return VisualToScreen(a, out sa, out da) & VisualToScreen(b, out sb, out db);
        }

        private static bool VisualProjectSegment(Vector3 a, Vector3 b, out Vector2 sa, out Vector2 sb)
        {
            float da, db;
            return VisualProjectSegmentD(a, b, out sa, out sb, out da, out db);
        }

        // Flat ribbon (quad) between two screen points with a colour per end.
        private static void VisualRibbon(Vector2 a, Vector2 b, float halfWidth, Color ca, Color cb)
        {
            VisualRibbonW(a, b, halfWidth, halfWidth, ca, cb);
        }

        // Ribbon with a different half-width at each end.
        private static void VisualRibbonW(Vector2 a, Vector2 b, float wa, float wb, Color ca, Color cb)
        {
            Vector2 d = b - a;
            float len = d.magnitude;
            if (len < 0.01f)
                return;

            Vector2 n = new Vector2(-d.y, d.x) / len;
            Vector2 na = n * wa;
            Vector2 nb = n * wb;

            VisualQuad(a + na, a - na, ca, b - nb, b + nb, cb);
        }

        // Every quad and triangle of the world visuals passes through these two, so the area
        // of an open menu is cut out in one place.
        private static void VisualQuad(Vector2 a, Vector2 b, Color cab, Vector2 c, Vector2 d, Color ccd)
        {
            if (EspMask.Active)
            {
                EspMask.Quad(a, cab, b, cab, c, ccd, d, ccd);
                return;
            }

            GL.Color(cab);
            GL.Vertex3(a.x, a.y, 0f);
            GL.Vertex3(b.x, b.y, 0f);
            GL.Color(ccd);
            GL.Vertex3(c.x, c.y, 0f);
            GL.Vertex3(d.x, d.y, 0f);
        }

        private static void VisualTri(Vector2 a, Color ca, Vector2 b, Color cb, Vector2 c, Color cc)
        {
            if (EspMask.Active)
            {
                EspMask.Tri(a, ca, b, cb, c, cc);
                return;
            }

            GL.Color(ca);
            GL.Vertex3(a.x, a.y, 0f);
            GL.Color(cb);
            GL.Vertex3(b.x, b.y, 0f);
            GL.Color(cc);
            GL.Vertex3(c.x, c.y, 0f);
        }

        // Segment with a pixel half-width.
        private static void VisualSegment(Vector3 a, Vector3 b, float halfWidth, Color color)
        {
            Vector2 sa, sb;
            if (VisualProjectSegment(a, b, out sa, out sb))
                VisualRibbon(sa, sb, halfWidth, color, color);
        }

        // Segment with a half-width in world metres (perspective-correct, clamped in pixels).
        private static void VisualSegmentW(Vector3 a, Vector3 b, float halfMeters,
            float minPx, float maxPx, Color ca, Color cb)
        {
            Vector2 sa, sb;
            float da, db;
            if (!VisualProjectSegmentD(a, b, out sa, out sb, out da, out db))
                return;

            float wa = Mathf.Clamp(VisualPx(halfMeters, da), minPx, maxPx);
            float wb = Mathf.Clamp(VisualPx(halfMeters, db), minPx, maxPx);
            VisualRibbonW(sa, sb, wa, wb, ca, cb);
        }

        // Arc of a circle in an arbitrary plane (axisA/axisB span the plane).
        private static void VisualArc3D(Vector3 center, Vector3 axisA, Vector3 axisB, float radius,
            float start, float sweep, float halfWidth, Color color)
        {
            if (radius < 0.05f || color.a < 0.004f)
                return;

            int full = Mathf.Clamp(Mathf.CeilToInt(radius * 4f), 24, 64);
            int n = Mathf.Clamp(Mathf.CeilToInt(Mathf.Abs(sweep) / (Mathf.PI * 2f) * full), 3, 64);

            Vector3 prev = center + (axisA * Mathf.Cos(start) + axisB * Mathf.Sin(start)) * radius;
            for (int s = 1; s <= n; s++)
            {
                float ang = start + sweep * (s / (float)n);
                Vector3 next = center + (axisA * Mathf.Cos(ang) + axisB * Mathf.Sin(ang)) * radius;
                VisualSegment(prev, next, halfWidth, color);
                prev = next;
            }
        }

        // Circle lying on the ground, drawn as a closed ribbon.
        private static void VisualGroundRing(Vector3 center, float radius, float halfWidth, Color color)
        {
            VisualArc3D(center, Vector3.right, Vector3.forward, radius, 0f, Mathf.PI * 2f, halfWidth, color);
        }

        private static void VisualGroundArc(Vector3 center, float radius, float start, float sweep,
            float halfWidth, Color color)
        {
            VisualArc3D(center, Vector3.right, Vector3.forward, radius, start, sweep, halfWidth, color);
        }

        // Filled ground disc as a triangle fan with a radial colour gradient.
        private static void VisualDiscFill(Vector3 center, float radius, Color centerColor, Color rimColor)
        {
            if (radius < 0.05f)
                return;

            Vector2 sc;
            float depth;
            if (!VisualToScreen(center, out sc, out depth))
                return;

            int n = Mathf.Clamp(Mathf.CeilToInt(radius * 3f), 20, 48);
            Vector2 prev;
            bool prevOk = VisualToScreen(center + new Vector3(radius, 0f, 0f), out prev, out depth);

            for (int s = 1; s <= n; s++)
            {
                float ang = (s / (float)n) * Mathf.PI * 2f;
                Vector2 next;
                bool nextOk = VisualToScreen(
                    center + new Vector3(Mathf.Cos(ang) * radius, 0f, Mathf.Sin(ang) * radius), out next, out depth);

                if (prevOk && nextOk)
                    VisualTri(sc, centerColor, prev, rimColor, next, rimColor);

                prev = next;
                prevOk = nextOk;
            }
        }

        private static void VisualDiamond(Vector2 s, float r, Color c)
        {
            VisualQuad(
                new Vector2(s.x, s.y + r), new Vector2(s.x + r, s.y), c,
                new Vector2(s.x, s.y - r), new Vector2(s.x - r, s.y), c);
        }

        // ============================================================
        // MATERIAL / CAMERA
        // ============================================================

        private static bool VisualEnsureLineMaterial()
        {
            if (visualLineMaterial != null)
                return true;

            Shader shader = Shader.Find("Hidden/Internal-Colored");
            if (shader == null)
                return false;

            visualLineMaterial = new Material(shader);
            visualLineMaterial.hideFlags = HideFlags.HideAndDontSave;
            visualLineMaterial.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
            visualLineMaterial.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
            visualLineMaterial.SetInt("_Cull", (int)CullMode.Off);
            visualLineMaterial.SetInt("_ZWrite", 0);
            visualLineMaterial.SetInt("_ZTest", (int)CompareFunction.Always);
            return true;
        }

        private static Camera VisualGetCamera()
        {
            if (visualCamera != null && visualCamera.isActiveAndEnabled)
                return visualCamera;

            float now = Time.unscaledTime;
            if (now < visualCameraNextSearch)
                return null;
            visualCameraNextSearch = now + 0.5f;

            Camera cam = Camera.main;
            if (cam == null || !cam.isActiveAndEnabled)
            {
                cam = null;
                Camera[] all = Camera.allCameras;
                float bestDepth = float.NegativeInfinity;
                for (int i = 0; i < all.Length; i++)
                {
                    Camera c = all[i];
                    if (c == null || !c.isActiveAndEnabled || c.targetTexture != null)
                        continue;
                    if (c.depth > bestDepth)
                    {
                        bestDepth = c.depth;
                        cam = c;
                    }
                }
            }

            visualCamera = cam;
            return cam;
        }

        // ============================================================
        // RESET / CLEANUP
        // ============================================================

        private void DisableWorldVisuals()
        {
            visualNoiseIndicator = false;
            visualEnemyTrajectory = false;
            visualShowEta = false;
            visualAttentionCones = false;
            visualPaths.Clear();
            visualEnemyCount = 0;
            visualLabelCount = 0;
            visualSphereCount = 0;
        }

        private void VisualWorldRelease()
        {
            DisableWorldVisuals();

            try
            {
                if (visualHarmony != null)
                {
                    visualHarmony.UnpatchSelf();
                    visualHarmony = null;
                }
            }
            catch
            {
            }
            visualNoiseHookTried = false;

            if (visualLineMaterial != null)
            {
                if (Application.isPlaying)
                    UnityEngine.Object.Destroy(visualLineMaterial);
                else
                    UnityEngine.Object.DestroyImmediate(visualLineMaterial);
                visualLineMaterial = null;
            }

            if (visualChipBackground != null)
            {
                if (Application.isPlaying)
                    UnityEngine.Object.Destroy(visualChipBackground);
                else
                    UnityEngine.Object.DestroyImmediate(visualChipBackground);
                visualChipBackground = null;
            }
            visualChipTopStyle = null;
            visualChipBottomStyle = null;

            visualCamera = null;
            Array.Clear(visualNoiseBuffer, 0, visualNoiseBuffer.Length);
            visualNoiseHead = 0;

            visualMemberCache.Clear();
            visualStateAggr.Clear();
            visualLoggedTypes.Clear();
        }
    }
}