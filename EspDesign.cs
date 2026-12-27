// EspDesign.cs — independent ESP label design for monsters and players.
//
// The world markers and the item renderer deliberately do not use this file's
// design settings. Items keep their existing one-line labels; their snaplines
// use the same bottom-centre origin as players and monsters.

using System;
using System.Collections.Generic;
using System.Globalization;
using Insightware.Styles;
using RepoInsighware.Design;
using UnityEngine;

namespace RepoInsighware
{
    // A category owns its colour, but the geometry and effects can be copied
    // between categories with the "All" button.
    internal sealed class EspLabelDesignSettings
    {
        internal int ColorIndex;
        internal int NamePoint;
        internal int DistancePoint;
        internal bool DragInPreview;
        internal float Offset;
        internal float Opacity;
        internal bool Shadow;
        internal bool Outline;
        internal bool DotMarker;

        internal EspLabelDesignSettings(bool playerCategory)
        {
            ColorIndex = playerCategory ? 5 : 0;
            NamePoint = 0;                 // Top
            DistancePoint = 4;             // Bottom
            DragInPreview = false;
            Offset = 10f;
            Opacity = 1f;
            Shadow = true;
            Outline = true;
            DotMarker = true;
        }

        internal void CopyViewFrom(EspLabelDesignSettings other)
        {
            if (other == null)
                return;

            NamePoint = other.NamePoint;
            DistancePoint = other.DistancePoint;
            DragInPreview = other.DragInPreview;
            Offset = other.Offset;
            Opacity = other.Opacity;
            Shadow = other.Shadow;
            Outline = other.Outline;
            DotMarker = other.DotMarker;
            // ColorIndex is intentionally not copied.
        }
    }

    public partial class MainController
    {
        private const int EspDesignName = 0;
        private const int EspDesignDistance = 1;
        private const float EspDesignMoveDuration = 0.18f;
        private const float EspDesignNodeRadius = 8f;

        private static readonly string[] EspDesignPointGlyphs =
        {
            "↑", "↗", "→", "↘", "↓", "↙", "←", "↖"
        };

        // Seven category colours plus the current theme accent (index 7).
        private static readonly Color[] EspDesignPalette =
        {
            new Color(0.96f, 0.38f, 0.40f, 1f),
            new Color(0.98f, 0.63f, 0.30f, 1f),
            new Color(0.96f, 0.83f, 0.38f, 1f),
            new Color(0.47f, 0.86f, 0.57f, 1f),
            new Color(0.36f, 0.82f, 0.84f, 1f),
            new Color(0.48f, 0.66f, 0.96f, 1f),
            new Color(0.76f, 0.56f, 0.96f, 1f)
        };

        private EspLabelDesignSettings espMonsterDesign = new EspLabelDesignSettings(false);
        private EspLabelDesignSettings espPlayerDesign = new EspLabelDesignSettings(true);

        // Items have no Design card. This flag is the shared ESP.ItemSnaplines
        // behaviour requested for item labels as well.
        private bool espItemSnaplines;

        private Vector2 espSettingsScroll;
        private int espDesignActivePart = EspDesignName;
        private readonly int[] espDesignRevision = new int[2];

        private sealed class EspDesignMotion
        {
            internal Vector2 Current;
            internal Vector2 Target;
            internal Vector2 From;
            internal float StartedAt;
            internal bool Tweening;
            internal int Point = -1;
            internal int Revision = -1;
            internal int Frame = -1;
        }

        private readonly Dictionary<long, EspDesignMotion> espDesignMotions =
            new Dictionary<long, EspDesignMotion>(64);
        private readonly List<long> espDesignMotionPrune = new List<long>(64);
        private int espDesignMotionPruneFrame = -1;
        private readonly Dictionary<int, string> espDesignDistanceTextCache =
            new Dictionary<int, string>(64);

        private sealed class EspDesignPreviewDrag
        {
            internal bool Active;
            internal int Category = -1;
            internal int Part;
            internal Vector2 GrabOffset;
            internal Vector2 StartCenter;
            internal Vector2 CurrentCenter;
            internal bool Moved;
        }

        private readonly EspDesignPreviewDrag espDesignDrag = new EspDesignPreviewDrag();

        // The last repaint supplies stable hit rectangles to IMGUI input events.
        // Input and repaint can be separate events in the same Unity frame.
        private bool espDesignPreviewLayoutValid;
        private int espDesignPreviewCategory = -1;
        private Rect espDesignPreviewStage;
        private Rect espDesignPreviewObject;
        private Rect espDesignPreviewNameRect;
        private Rect espDesignPreviewDistanceRect;
        private Vector2 espDesignPreviewNameCenter;
        private Vector2 espDesignPreviewDistanceCenter;

        private EspLabelDesignSettings GetEspDesignSettings(int category)
        {
            return category == EspTargetPlayers ? espPlayerDesign : espMonsterDesign;
        }

        private static Color GetEspDesignPaletteColor(int index)
        {
            if (index == 7)
                return UIThemeStyleRender.Accent;

            index = Mathf.Clamp(index, 0, EspDesignPalette.Length - 1);
            return EspDesignPalette[index];
        }

        private Color GetEspDesignColor(int category)
        {
            return GetEspDesignPaletteColor(GetEspDesignSettings(category).ColorIndex);
        }

        private void NotifyEspDesignChanged(int category)
        {
            if (category < 0 || category > 1)
                return;

            espDesignRevision[category]++;
            if (espDesignRevision[category] < 0)
                espDesignRevision[category] = 0;
        }

        private static long GetEspDesignMotionKey(
            int category, int objectId, int part, bool preview)
        {
            // Keep the four fields in disjoint bit ranges. In particular, a
            // negative Unity instance id must never alias the preview flag.
            return ((long)(uint)objectId << 32) |
                   ((long)(category & 0xff) << 16) |
                   ((long)(part & 0xff) << 8) |
                   (preview ? 1L : 0L);
        }

        private static long GetEspDesignNodeMotionKey(
            int category, int objectId, int part, bool preview)
        {
            // Label keys use only bit zero for preview. Bit one is reserved for
            // node motion, so a node and its chip can never share a cache entry.
            return GetEspDesignMotionKey(category, objectId, part, preview) | 2L;
        }

        private string GetEspDesignDistanceText(int meters)
        {
            string text;
            if (espDesignDistanceTextCache.TryGetValue(meters, out text))
                return text;

            if (espDesignDistanceTextCache.Count >= 512)
                espDesignDistanceTextCache.Clear();
            text = "[" + meters.ToString(CultureInfo.InvariantCulture) + "m]";
            espDesignDistanceTextCache[meters] = text;
            return text;
        }

        private void PruneEspDesignMotions()
        {
            int frame = Time.frameCount;
            if (espDesignMotionPruneFrame == frame)
                return;
            espDesignMotionPruneFrame = frame;

            espDesignMotionPrune.Clear();
            foreach (KeyValuePair<long, EspDesignMotion> pair in espDesignMotions)
            {
                if (!pair.Value.Tweening && frame - pair.Value.Frame > 600)
                    espDesignMotionPrune.Add(pair.Key);
            }
            for (int i = 0; i < espDesignMotionPrune.Count; i++)
                espDesignMotions.Remove(espDesignMotionPrune[i]);

            if (espDesignMotions.Count <= 768)
                return;

            // Do not clear the whole dictionary on a large run: that would make
            // every visible label snap. Remove only old, settled entries, oldest
            // first, and leave recently visible/tweening entries for the next frame.
            espDesignMotionPrune.Clear();
            foreach (KeyValuePair<long, EspDesignMotion> pair in espDesignMotions)
            {
                if (!pair.Value.Tweening && frame - pair.Value.Frame > 60)
                    espDesignMotionPrune.Add(pair.Key);
            }
            espDesignMotionPrune.Sort(delegate(long a, long b)
            {
                return espDesignMotions[a].Frame.CompareTo(espDesignMotions[b].Frame);
            });
            int removeCount = Mathf.Min(
                espDesignMotions.Count - 768, espDesignMotionPrune.Count);
            for (int i = 0; i < removeCount; i++)
                espDesignMotions.Remove(espDesignMotionPrune[i]);
        }

        private Vector2 GetEspDesignMotionPosition(
            int category, long key, int point, Vector2 target)
        {
            if (espDesignMotions.Count > 512)
                PruneEspDesignMotions();

            EspDesignMotion state;
            if (!espDesignMotions.TryGetValue(key, out state))
            {
                state = new EspDesignMotion
                {
                    Current = target,
                    Target = target,
                    From = target,
                    Point = point,
                    Revision = espDesignRevision[category],
                    Frame = Time.frameCount
                };
                espDesignMotions[key] = state;
                return state.Current;
            }

            int revision = espDesignRevision[category];
            bool changed = state.Point != point || state.Revision != revision;
            if (changed)
            {
                state.From = state.Current;
                state.StartedAt = Time.unscaledTime;
                state.Tweening = true;
                state.Point = point;
                state.Revision = revision;
            }

            state.Target = target;
            int frame = Time.frameCount;
            float dt = state.Frame == frame ? 0f : Mathf.Clamp(Time.unscaledDeltaTime, 0f, 0.05f);
            state.Frame = frame;

            if (state.Tweening)
            {
                float t = (Time.unscaledTime - state.StartedAt) / EspDesignMoveDuration;
                if (t >= 1f)
                {
                    state.Current = target;
                    state.Tweening = false;
                }
                else
                {
                    state.Current = Vector2.Lerp(state.From, target, Anim.EaseOutCubic(t));
                }
            }
            else if (dt > 0f && state.Current != target)
            {
                // Object movement remains responsive during a run. A teleport or
                // a resize is snapped instead of dragging a label across the map.
                float rate = (target - state.Current).sqrMagnitude > 250f * 250f ? 1000f : 24f;
                state.Current = Vector2.Lerp(
                    state.Current, target, 1f - Mathf.Exp(-rate * dt));
                if ((target - state.Current).sqrMagnitude < 0.04f)
                    state.Current = target;
            }

            return state.Current;
        }

        private void SetEspDesignMotionCurrent(long key, Vector2 position)
        {
            EspDesignMotion state;
            if (!espDesignMotions.TryGetValue(key, out state))
            {
                state = new EspDesignMotion();
                espDesignMotions[key] = state;
            }

            state.Current = position;
            state.Target = position;
            state.From = position;
            state.Tweening = false;
            state.Frame = Time.frameCount;
        }

        // ------------------------------------------------------------
        // Geometry: eight perimeter points, independent for name/distance
        // ------------------------------------------------------------

        private static Vector2 GetEspDesignDirection(int point)
        {
            switch (Mathf.Clamp(point, 0, 7))
            {
                case 0: return new Vector2(0f, -1f);  // Top
                case 1: return new Vector2(1f, -1f);  // TopRight
                case 2: return new Vector2(1f, 0f);   // Right
                case 3: return new Vector2(1f, 1f);   // BottomRight
                case 4: return new Vector2(0f, 1f);   // Bottom
                case 5: return new Vector2(-1f, 1f);  // BottomLeft
                case 6: return new Vector2(-1f, 0f);  // Left
                default: return new Vector2(-1f, -1f); // TopLeft
            }
        }

        private static Vector2 GetEspDesignAnchorPoint(Rect bounds, int point)
        {
            point = Mathf.Clamp(point, 0, 7);
            float x = bounds.center.x;
            float y = bounds.center.y;

            if (point == 1 || point == 2 || point == 3)
                x = bounds.xMax;
            else if (point == 5 || point == 6 || point == 7)
                x = bounds.xMin;

            if (point == 0 || point == 1 || point == 7)
                y = bounds.yMin;
            else if (point == 3 || point == 4 || point == 5)
                y = bounds.yMax;

            return new Vector2(x, y);
        }

        private static Vector2 GetEspDesignNodePosition(Rect bounds, int point)
        {
            Vector2 anchor = GetEspDesignAnchorPoint(bounds, point);
            Vector2 direction = GetEspDesignDirection(point).normalized;
            return anchor + direction * 6f;
        }

        private static Vector2 GetEspDesignLabelCenter(
            Rect bounds, int point, float offset, Vector2 size)
        {
            Vector2 anchor = GetEspDesignAnchorPoint(bounds, point);
            Vector2 direction = GetEspDesignDirection(point);
            float gap = 6f + Mathf.Clamp(offset, 0f, 24f);

            if (direction.x != 0f && direction.y != 0f)
            {
                return anchor + new Vector2(
                    direction.x * (gap + size.x * 0.5f),
                    direction.y * (gap + size.y * 0.5f));
            }

            if (direction.y < 0f)
                return anchor + new Vector2(0f, -gap - size.y * 0.5f);
            if (direction.y > 0f)
                return anchor + new Vector2(0f, gap + size.y * 0.5f);
            if (direction.x < 0f)
                return anchor + new Vector2(-gap - size.x * 0.5f, 0f);
            return anchor + new Vector2(gap + size.x * 0.5f, 0f);
        }

        private static Vector2 ClampEspDesignCenter(
            Vector2 center, Vector2 size, Rect clip)
        {
            if (clip.width <= 0f || clip.height <= 0f)
                return center;

            const float margin = 4f;
            float halfX = size.x * 0.5f;
            float halfY = size.y * 0.5f;
            float minX = clip.xMin + margin + halfX;
            float maxX = clip.xMax - margin - halfX;
            float minY = clip.yMin + margin + halfY;
            float maxY = clip.yMax - margin - halfY;

            center.x = minX > maxX ? clip.center.x : Mathf.Clamp(center.x, minX, maxX);
            center.y = minY > maxY ? clip.center.y : Mathf.Clamp(center.y, minY, maxY);
            return center;
        }

        private static Rect GetEspDesignCenterRect(Vector2 center, Vector2 size)
        {
            return new Rect(
                center.x - size.x * 0.5f,
                center.y - size.y * 0.5f,
                size.x,
                size.y);
        }

        // If both parts choose the same point, move the distance chip to the
        // nearest free side instead of leaving two unreadable labels on top of
        // each other. No allocations are made on the gameplay hot path.
        private static void SeparateEspDesignLabels(
            ref Vector2 nameCenter,
            ref Vector2 distanceCenter,
            Vector2 nameSize,
            Vector2 distanceSize,
            Rect clip)
        {
            Rect nameRect = GetEspDesignCenterRect(nameCenter, nameSize);
            Rect distanceRect = GetEspDesignCenterRect(distanceCenter, distanceSize);
            if (!nameRect.Overlaps(distanceRect))
                return;

            Vector2 original = distanceCenter;
            Vector2 best = original;
            float bestDistance = float.MaxValue;
            bool found = false;

            for (int i = 0; i < 4; i++)
            {
                Vector2 candidate = nameCenter;
                if (i == 0) // right
                    candidate.x = nameCenter.x + nameSize.x * 0.5f + 6f + distanceSize.x * 0.5f;
                else if (i == 1) // left
                    candidate.x = nameCenter.x - nameSize.x * 0.5f - 6f - distanceSize.x * 0.5f;
                else if (i == 2) // below
                    candidate.y = nameCenter.y + nameSize.y * 0.5f + 6f + distanceSize.y * 0.5f;
                else // above
                    candidate.y = nameCenter.y - nameSize.y * 0.5f - 6f - distanceSize.y * 0.5f;

                candidate = ClampEspDesignCenter(candidate, distanceSize, clip);
                Rect candidateRect = GetEspDesignCenterRect(candidate, distanceSize);
                if (candidateRect.Overlaps(nameRect))
                    continue;

                float distance = (candidate - original).sqrMagnitude;
                if (!found || distance < bestDistance)
                {
                    found = true;
                    bestDistance = distance;
                    best = candidate;
                }
            }

            if (found)
            {
                distanceCenter = best;
                return;
            }

            // Very small preview/stage: prefer a vertical separation even if
            // clamping makes the two chips touch, rather than hiding either part.
            distanceCenter = ClampEspDesignCenter(
                new Vector2(
                    nameCenter.x,
                    nameCenter.y + nameSize.y * 0.5f + 6f + distanceSize.y * 0.5f),
                distanceSize, clip);
        }

        private struct EspDesignLabelLayout
        {
            internal string NameText;
            internal string DistanceText;
            internal Vector2 NameAnchor;
            internal Vector2 DistanceAnchor;
            internal Vector2 NameTarget;
            internal Vector2 DistanceTarget;
            internal Vector2 NameSize;
            internal Vector2 DistanceSize;
            internal Rect NameRect;
            internal Rect DistanceRect;
        }

        private EspDesignLabelLayout CreateEspDesignLabelLayout(
            int category,
            Rect bounds,
            Vector2 fallbackAnchor,
            string name,
            int meters,
            bool showName,
            bool showDistance,
            Rect clip)
        {
            EspLabelDesignSettings settings = GetEspDesignSettings(category);
            EspDesignLabelLayout layout = new EspDesignLabelLayout();

            if (bounds.width < 12f || bounds.height < 12f ||
                float.IsNaN(bounds.x) || float.IsNaN(bounds.y))
            {
                bounds = new Rect(
                    fallbackAnchor.x - 40f, fallbackAnchor.y - 50f, 80f, 100f);
            }

            layout.NameText = showName && !string.IsNullOrEmpty(name) ? name : null;
            layout.DistanceText = showDistance
                ? GetEspDesignDistanceText(meters)
                : null;

            layout.NameSize = layout.NameText == null
                ? Vector2.zero : ESPStyle.GetChipSize(layout.NameText);
            layout.DistanceSize = layout.DistanceText == null
                ? Vector2.zero : ESPStyle.GetChipSize(layout.DistanceText);

            layout.NameAnchor = GetEspDesignNodePosition(bounds, settings.NamePoint);
            layout.DistanceAnchor = GetEspDesignNodePosition(bounds, settings.DistancePoint);
            layout.NameTarget = GetEspDesignLabelCenter(
                bounds, settings.NamePoint, settings.Offset, layout.NameSize);
            layout.DistanceTarget = GetEspDesignLabelCenter(
                bounds, settings.DistancePoint, settings.Offset, layout.DistanceSize);

            layout.NameTarget = ClampEspDesignCenter(layout.NameTarget, layout.NameSize, clip);
            layout.DistanceTarget = ClampEspDesignCenter(layout.DistanceTarget, layout.DistanceSize, clip);

            if (layout.NameText != null && layout.DistanceText != null)
            {
                SeparateEspDesignLabels(
                    ref layout.NameTarget, ref layout.DistanceTarget,
                    layout.NameSize, layout.DistanceSize, clip);
            }

            layout.NameRect = GetEspDesignCenterRect(layout.NameTarget, layout.NameSize);
            layout.DistanceRect = GetEspDesignCenterRect(layout.DistanceTarget, layout.DistanceSize);
            return layout;
        }

        // ------------------------------------------------------------
        // Rendering
        // ------------------------------------------------------------

        private void DrawEspDesignPreviewNodes(
            int category, Rect objectRect, ref EspDesignLabelLayout layout)
        {
            EspLabelDesignSettings settings = GetEspDesignSettings(category);
            Color designColor = GetEspDesignColor(category);
            Color previous = GUI.color;
            GUI.color = EspTint(Color.white);
            Event e = Event.current;
            Vector2 mouse = e != null ? e.mousePosition : new Vector2(-1000f, -1000f);

            // Use separate motion entries for the two markers. They tween with
            // the chips when a point changes, while the eight hit targets stay
            // fixed and therefore remain easy to click.
            long nameNodeKey = GetEspDesignNodeMotionKey(
                category, -1, EspDesignName, true);
            long distanceNodeKey = GetEspDesignNodeMotionKey(
                category, -1, EspDesignDistance, true);
            Vector2 nameNode = GetEspDesignMotionPosition(
                category, nameNodeKey, settings.NamePoint,
                GetEspDesignNodePosition(objectRect, settings.NamePoint));
            Vector2 distanceNode = GetEspDesignMotionPosition(
                category, distanceNodeKey, settings.DistancePoint,
                GetEspDesignNodePosition(objectRect, settings.DistancePoint));
            layout.NameAnchor = nameNode;
            layout.DistanceAnchor = distanceNode;

            for (int i = 0; i < 8; i++)
            {
                Vector2 point = GetEspDesignNodePosition(objectRect, i);
                bool hover = (point - mouse).sqrMagnitude <= EspDesignNodeRadius * EspDesignNodeRadius;
                bool isName = settings.NamePoint == i;
                bool isDistance = settings.DistancePoint == i;
                bool activeName = espDesignActivePart == EspDesignName && isName;
                bool activeDistance = espDesignActivePart == EspDesignDistance && isDistance;

                Color muted = UIThemeStyleRender.TextMuted;
                ESPStyle.DrawDesignMarker(
                    point, hover ? 10f : 7f, muted, hover ? 0.75f : 0.32f, true);

                if (isName)
                {
                    float alpha = string.IsNullOrEmpty(layout.NameText) ? 0.35f : 0.95f;
                    ESPStyle.DrawDesignMarker(nameNode, 8f, designColor, alpha, false);
                }

                if (isDistance)
                {
                    float alpha = string.IsNullOrEmpty(layout.DistanceText) ? 0.35f : 0.95f;
                    ESPStyle.DrawDesignMarker(distanceNode, 13f, designColor, alpha, true);
                }

                if (activeName)
                {
                    ESPStyle.DrawDesignMarker(
                        nameNode, 17f, UIThemeStyleRender.TextHeader, 0.85f, true);
                }
                if (activeDistance)
                {
                    ESPStyle.DrawDesignMarker(
                        distanceNode, 17f, UIThemeStyleRender.TextHeader, 0.85f, true);
                }
                if (hover && !activeName && !activeDistance)
                {
                    ESPStyle.DrawDesignMarker(
                        point, 14f, designColor, 0.55f, true);
                }
            }

            GUI.color = previous;
        }

        private void DrawEspDesignSelection(Rect rect, int category)
        {
            if (rect.width <= 0f || rect.height <= 0f)
                return;

            Color previous = GUI.color;
            GUI.color = EspTint(Color.white);
            Color color = GetEspDesignColor(category);
            color.a = 0.72f;
            DrawEspStroke(rect.x - 2f, rect.y - 2f, rect.width + 4f, 1f, color);
            DrawEspStroke(rect.x - 2f, rect.yMax + 1f, rect.width + 4f, 1f, color);
            DrawEspStroke(rect.x - 2f, rect.y - 2f, 1f, rect.height + 4f, color);
            DrawEspStroke(rect.xMax + 1f, rect.y - 2f, 1f, rect.height + 4f, color);
            GUI.color = previous;
        }

        private EspDesignLabelLayout DrawEspDesignLabels(
            int category,
            int objectId,
            Rect bounds,
            Vector2 fallbackAnchor,
            string name,
            int meters,
            bool showName,
            bool showDistance,
            Color color,
            float distance,
            Rect clip,
            bool preview)
        {
            SyncEspFontSize(EspLabelFontSize);
            EspLabelDesignSettings settings = GetEspDesignSettings(category);
            EspDesignLabelLayout layout = CreateEspDesignLabelLayout(
                category, bounds, fallbackAnchor, name, meters,
                showName, showDistance, clip);

            if (preview)
            {
                DrawEspDesignPreviewNodes(category, bounds, ref layout);
            }
            else
            {
                // Gameplay has no separate marker pass, so advance the node
                // entries here. The chip dot and connector use these same
                // positions instead of jumping to the destination anchor.
                long nameNodeKey = GetEspDesignNodeMotionKey(
                    category, objectId, EspDesignName, false);
                long distanceNodeKey = GetEspDesignNodeMotionKey(
                    category, objectId, EspDesignDistance, false);
                layout.NameAnchor = GetEspDesignMotionPosition(
                    category, nameNodeKey, settings.NamePoint, layout.NameAnchor);
                layout.DistanceAnchor = GetEspDesignMotionPosition(
                    category, distanceNodeKey, settings.DistancePoint, layout.DistanceAnchor);
            }

            Color previous = GUI.color;
            if (preview)
                GUI.color = EspTint(Color.white);

            Vector2 nameCenter = layout.NameTarget;
            Vector2 distanceCenter = layout.DistanceTarget;
            long nameKey = GetEspDesignMotionKey(category, objectId, EspDesignName, preview);
            long distanceKey = GetEspDesignMotionKey(category, objectId, EspDesignDistance, preview);

            bool draggingName = preview && espDesignDrag.Active &&
                                espDesignDrag.Category == category &&
                                espDesignDrag.Part == EspDesignName;
            bool draggingDistance = preview && espDesignDrag.Active &&
                                    espDesignDrag.Category == category &&
                                    espDesignDrag.Part == EspDesignDistance;

            if (layout.NameText != null)
            {
                if (draggingName)
                {
                    nameCenter = espDesignDrag.CurrentCenter;
                    SetEspDesignMotionCurrent(nameKey, nameCenter);
                }
                else
                {
                    nameCenter = GetEspDesignMotionPosition(
                        category, nameKey, settings.NamePoint, layout.NameTarget);
                }
            }

            if (layout.DistanceText != null)
            {
                if (draggingDistance)
                {
                    distanceCenter = espDesignDrag.CurrentCenter;
                    SetEspDesignMotionCurrent(distanceKey, distanceCenter);
                }
                else
                {
                    distanceCenter = GetEspDesignMotionPosition(
                        category, distanceKey, settings.DistancePoint, layout.DistanceTarget);
                }
            }

            // A dragged chip must remain exactly under the pointer. Automatic
            // separation is useful for the normal anchor layout, but must not
            // fight an active drag; it resumes with the 0.18 s tween on release.
            if (layout.NameText != null && layout.DistanceText != null &&
                !draggingName && !draggingDistance)
            {
                SeparateEspDesignLabels(
                    ref nameCenter, ref distanceCenter,
                    layout.NameSize, layout.DistanceSize, clip);
            }

            if (layout.NameText != null)
                nameCenter = ClampEspDesignCenter(nameCenter, layout.NameSize, clip);
            if (layout.DistanceText != null)
                distanceCenter = ClampEspDesignCenter(distanceCenter, layout.DistanceSize, clip);

            Color designColor = GetEspDesignColor(category);
            designColor.a *= color.a * settings.Opacity;

            if (layout.NameText != null)
            {
                layout.NameRect = GetEspDesignCenterRect(nameCenter, layout.NameSize);
                ESPStyle.DrawDesignChip(
                    nameCenter, layout.NameText, designColor,
                    settings.Shadow, settings.Outline, settings.DotMarker,
                    layout.NameAnchor);
                if (preview && espDesignActivePart == EspDesignName)
                    DrawEspDesignSelection(layout.NameRect, category);
            }

            if (layout.DistanceText != null)
            {
                layout.DistanceRect = GetEspDesignCenterRect(distanceCenter, layout.DistanceSize);
                ESPStyle.DrawDesignChip(
                    distanceCenter, layout.DistanceText, designColor,
                    settings.Shadow, settings.Outline, settings.DotMarker,
                    layout.DistanceAnchor);
                if (preview && espDesignActivePart == EspDesignDistance)
                    DrawEspDesignSelection(layout.DistanceRect, category);
            }

            GUI.color = previous;
            return layout;
        }

        // ------------------------------------------------------------
        // Design card (only called for Monsters and Players)
        // ------------------------------------------------------------

        private static float GetEspDesignBlockHeight()
        {
            const float gap = 10f;
            // separator + title/subtitle, seven standard rows, one switch row
            return gap + 8f + 36f + 7f * (gap + EspRowHeight) +
                   (gap + EspMasterRowHeight);
        }

        private void DrawEspDesignSettings(Rect inner, float y, float gap, int category)
        {
            EspLabelDesignSettings settings = GetEspDesignSettings(category);
            string prefix = category == EspTargetPlayers ? "player" : "monster";

            y += gap;
            if (Event.current.type == EventType.Repaint)
                DrawEspLine(inner.x, Mathf.Round(y), inner.width);
            y += 8f;

            if (Event.current.type == EventType.Repaint)
            {
                GUI.color = EspTint(UIThemeStyleRender.TextHeader);
                GUI.Label(new Rect(inner.x, y, inner.width, 20f), Loc.T("Design"), espTitleStyle);
                GUI.color = EspTint(UIThemeStyleRender.TextMuted);
                GUI.Label(
                    new Rect(inner.x, y + 20f, inner.width, 16f),
                    Loc.T("Select a chip, then a point; drag chips in preview."),
                    espSmallStyle);
            }
            y += 36f;

            // Colour: seven swatches and the live theme accent.
            y += gap;
            if (Event.current.type == EventType.Repaint)
            {
                GUI.color = EspTint(UIThemeStyleRender.TextMuted);
                GUI.Label(new Rect(inner.x, y, EspLabelColumn, EspRowHeight), Loc.T("Color"), espTextStyle);
            }

            float x = inner.x + EspLabelColumn;
            Event current = Event.current;
            for (int i = 0; i < 8; i++)
            {
                Rect hit = new Rect(x, y, 22f, EspRowHeight);
                bool hover = hit.Contains(current.mousePosition);
                if (current.type == EventType.MouseDown && current.button == 0 && hover)
                {
                    settings.ColorIndex = i;
                    current.Use();
                }

                if (current.type == EventType.Repaint)
                {
                    Color color = GetEspDesignPaletteColor(i);
                    bool selected = settings.ColorIndex == i;
                    GUI.color = EspTint(Color.white);
                    ESPStyle.DrawDesignMarker(
                        hit.center, selected ? 15f : 13f, color,
                        selected ? 1f : 0.78f, false);
                    if (selected || hover)
                    {
                        ESPStyle.DrawDesignMarker(
                            hit.center, selected ? 21f : 19f,
                            selected ? UIThemeStyleRender.TextHeader : color,
                            selected ? 0.85f : 0.45f, true);
                    }
                }
                x += 26f;
            }
            y += EspRowHeight;

            DrawEspDesignPointSelector(
                inner, ref y, gap, "Name point", category, true);
            DrawEspDesignPointSelector(
                inner, ref y, gap, "Distance point", category, false);

            y += gap;
            DrawEspSwitch(
                new Rect(inner.x, y, inner.width, EspMasterRowHeight),
                "Drag in preview",
                category == EspTargetPlayers ? "Player Design Drag" : "Monster Design Drag",
                ref settings.DragInPreview, false);
            y += EspMasterRowHeight;

            float previousOffset = settings.Offset;
            DrawEspSlider(
                inner, ref y, gap, "Padding px", prefix + ".design.offset",
                ref settings.Offset, 0f, 24f, 1f, "0");
            if (previousOffset != settings.Offset)
                NotifyEspDesignChanged(category);
            DrawEspSlider(
                inner, ref y, gap, "Opacity", prefix + ".design.opacity",
                ref settings.Opacity, 0.30f, 1f, 0.01f, "0%");

            x = BeginEspChipRow(inner, ref y, gap, "Effects");
            DrawEspChip(ref x, y, "Shadow", prefix + ".design.shadow", ref settings.Shadow);
            DrawEspChip(ref x, y, "Outline", prefix + ".design.outline", ref settings.Outline);
            DrawEspChip(ref x, y, "Dot marker", prefix + ".design.dot", ref settings.DotMarker);
            y += EspRowHeight;

            y += gap;
            float buttonWidth = Mathf.Max(54f, (inner.width - EspLabelColumn - 6f) * 0.5f);
            if (DrawActionButton(
                    new Rect(inner.x + EspLabelColumn, y, buttonWidth, EspRowHeight),
                    "Reset", UIThemeStyleRender.TextMuted))
            {
                ResetEspDesign(category);
            }
            if (DrawActionButton(
                    new Rect(inner.x + EspLabelColumn + buttonWidth + 6f, y, buttonWidth, EspRowHeight),
                    "All", UIThemeStyleRender.Accent))
            {
                CopyEspDesignToOther(category);
            }
            y += EspRowHeight;
        }

        private void DrawEspDesignPointSelector(
            Rect inner,
            ref float y,
            float gap,
            string label,
            int category,
            bool namePart)
        {
            EspLabelDesignSettings settings = GetEspDesignSettings(category);
            y += gap;
            if (Event.current.type == EventType.Repaint)
            {
                GUI.color = EspTint(UIThemeStyleRender.TextMuted);
                GUI.Label(new Rect(inner.x, y, EspLabelColumn, EspRowHeight), Loc.T(label), espTextStyle);
            }

            float x = inner.x + EspLabelColumn;
            Event current = Event.current;
            for (int i = 0; i < 8; i++)
            {
                Rect hit = new Rect(x, y, 24f, EspRowHeight);
                bool hover = hit.Contains(current.mousePosition);
                if (current.type == EventType.MouseDown && current.button == 0 && hover)
                {
                    if (namePart)
                    {
                        if (settings.NamePoint != i)
                        {
                            settings.NamePoint = i;
                            NotifyEspDesignChanged(category);
                        }
                    }
                    else if (settings.DistancePoint != i)
                    {
                        settings.DistancePoint = i;
                        NotifyEspDesignChanged(category);
                    }
                    espDesignActivePart = namePart ? EspDesignName : EspDesignDistance;
                    current.Use();
                }

                if (current.type == EventType.Repaint)
                {
                    bool selected = namePart ? settings.NamePoint == i : settings.DistancePoint == i;
                    DrawEspFill(hit, EspGlass((selected ? 0.24f : 0.06f) + (hover ? 0.06f : 0f)));
                    if (selected)
                    {
                        GUI.color = EspTint(new Color(1f, 1f, 1f, 0.32f));
                        DrawRoundedSurface(hit, surfaceRingControl);
                    }
                    GUI.color = EspTint(Color.Lerp(
                        UIThemeStyleRender.TextMuted,
                        selected ? GetEspDesignColor(category) : UIThemeStyleRender.TextHeader,
                        selected || hover ? 1f : 0.35f));
                    GUI.Label(hit, EspDesignPointGlyphs[i], espChipStyle);
                }
                x += 28f;
            }
            y += EspRowHeight;
        }

        private void ResetEspDesign(int category)
        {
            EspLabelDesignSettings replacement = new EspLabelDesignSettings(category == EspTargetPlayers);
            EspLabelDesignSettings settings = GetEspDesignSettings(category);
            settings.ColorIndex = replacement.ColorIndex;
            settings.NamePoint = replacement.NamePoint;
            settings.DistancePoint = replacement.DistancePoint;
            settings.DragInPreview = replacement.DragInPreview;
            settings.Offset = replacement.Offset;
            settings.Opacity = replacement.Opacity;
            settings.Shadow = replacement.Shadow;
            settings.Outline = replacement.Outline;
            settings.DotMarker = replacement.DotMarker;
            CancelEspDesignPreviewDrag();
            NotifyEspDesignChanged(category);
            featureStatus = (category == EspTargetPlayers ? "Player" : "Monster") +
                            " ESP design reset.";
        }

        private void CopyEspDesignToOther(int category)
        {
            int other = category == EspTargetPlayers ? EspTargetMonsters : EspTargetPlayers;
            GetEspDesignSettings(other).CopyViewFrom(GetEspDesignSettings(category));
            CancelEspDesignPreviewDrag();
            NotifyEspDesignChanged(other);
            featureStatus = "ESP design copied; category colours preserved.";
        }

        // ------------------------------------------------------------
        // Live preview input
        // ------------------------------------------------------------

        private Rect GetEspDesignPreviewObjectRect(int category, Rect stage)
        {
            EspStageTransform map = new EspStageTransform(stage.width, stage.height);
            if (category == EspTargetMonsters)
            {
                Rect figure = EspPreviewArt.FigureBounds(EspPreviewArt.Monster);
                Rect rect = map.Area(figure.x, figure.y, figure.width, figure.height);
                return new Rect(
                    Mathf.Round(rect.x) - 3f, Mathf.Round(rect.y) - 3f,
                    Mathf.Round(rect.width) + 6f, Mathf.Round(rect.height) + 6f);
            }

            Rect player = map.Area(97f, 137f, 126f, 191f);
            return new Rect(
                Mathf.Round(player.x), Mathf.Round(player.y),
                Mathf.Round(player.width), Mathf.Round(player.height));
        }

        private int FindEspDesignPreviewNode(Rect objectRect, Vector2 mouse)
        {
            int best = -1;
            float bestDistance = EspDesignNodeRadius * EspDesignNodeRadius * 1.5f;
            for (int i = 0; i < 8; i++)
            {
                float distance = (GetEspDesignNodePosition(objectRect, i) - mouse).sqrMagnitude;
                if (distance <= bestDistance)
                {
                    bestDistance = distance;
                    best = i;
                }
            }
            return best;
        }

        private int FindNearestEspDesignPoint(Rect objectRect, Vector2 center)
        {
            int best = 0;
            float bestDistance = float.MaxValue;
            for (int i = 0; i < 8; i++)
            {
                float distance = (GetEspDesignNodePosition(objectRect, i) - center).sqrMagnitude;
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = i;
                }
            }
            return best;
        }

        private void CancelEspDesignPreviewDrag()
        {
            espDesignDrag.Active = false;
            espDesignDrag.Category = -1;
            espDesignDrag.Moved = false;
        }

        private void HandleEspDesignPreviewInput(Rect stage)
        {
            Event e = Event.current;
            if (e == null || (espTarget != EspTargetMonsters && espTarget != EspTargetPlayers))
                return;
            if (e.type != EventType.MouseDown && e.type != EventType.MouseDrag &&
                e.type != EventType.MouseUp)
                return;

            Rect stageLocal = new Rect(0f, 0f, stage.width, stage.height);
            bool continuingDrag = espDesignDrag.Active &&
                                  (e.type == EventType.MouseDrag || e.type == EventType.MouseUp);
            if (!continuingDrag && !stageLocal.Contains(e.mousePosition))
                return;

            bool validLayout = espDesignPreviewLayoutValid &&
                               espDesignPreviewCategory == espTarget &&
                               Mathf.Abs(espDesignPreviewStage.width - stage.width) < 0.5f &&
                               Mathf.Abs(espDesignPreviewStage.height - stage.height) < 0.5f;
            Rect objectRect = validLayout
                ? espDesignPreviewObject
                : GetEspDesignPreviewObjectRect(espTarget, stage);

            if (e.type == EventType.MouseDrag && espDesignDrag.Active)
            {
                if (espDesignDrag.Category != espTarget)
                {
                    CancelEspDesignPreviewDrag();
                    return;
                }

                Vector2 center = e.mousePosition - espDesignDrag.GrabOffset;
                Vector2 size = espDesignDrag.Part == EspDesignName
                    ? new Vector2(espDesignPreviewNameRect.width, espDesignPreviewNameRect.height)
                    : new Vector2(espDesignPreviewDistanceRect.width, espDesignPreviewDistanceRect.height);
                center = ClampEspDesignCenter(center, size, stageLocal);
                if ((center - espDesignDrag.StartCenter).sqrMagnitude > 4f)
                    espDesignDrag.Moved = true;
                espDesignDrag.CurrentCenter = center;
                e.Use();
                return;
            }

            if (e.type == EventType.MouseUp && espDesignDrag.Active)
            {
                if (espDesignDrag.Category == espTarget && espDesignDrag.Moved)
                {
                    int point = FindNearestEspDesignPoint(objectRect, espDesignDrag.CurrentCenter);
                    EspLabelDesignSettings settings = GetEspDesignSettings(espTarget);
                    if (espDesignDrag.Part == EspDesignName)
                        settings.NamePoint = point;
                    else
                        settings.DistancePoint = point;
                    NotifyEspDesignChanged(espTarget);
                }
                CancelEspDesignPreviewDrag();
                e.Use();
                return;
            }

            if (e.type != EventType.MouseDown || e.button != 0)
                return;

            if (espDesignDrag.Active)
                CancelEspDesignPreviewDrag();

            Vector2 mouse = e.mousePosition;
            int part = -1;
            if (validLayout)
            {
                if (espDesignPreviewNameRect.Contains(mouse))
                    part = EspDesignName;
                else if (espDesignPreviewDistanceRect.Contains(mouse))
                    part = EspDesignDistance;
            }

            if (part >= 0)
            {
                espDesignActivePart = part;
                EspLabelDesignSettings settings = GetEspDesignSettings(espTarget);
                if (settings.DragInPreview)
                {
                    espDesignDrag.Active = true;
                    espDesignDrag.Category = espTarget;
                    espDesignDrag.Part = part;
                    espDesignDrag.CurrentCenter = part == EspDesignName
                        ? espDesignPreviewNameCenter : espDesignPreviewDistanceCenter;
                    espDesignDrag.StartCenter = espDesignDrag.CurrentCenter;
                    espDesignDrag.Moved = false;
                    espDesignDrag.GrabOffset = mouse - espDesignDrag.CurrentCenter;
                    long key = GetEspDesignMotionKey(
                        espTarget, 0, part, true);
                    SetEspDesignMotionCurrent(key, espDesignDrag.CurrentCenter);
                }
                e.Use();
                return;
            }

            int node = FindEspDesignPreviewNode(objectRect, mouse);
            if (node < 0)
                return;

            EspLabelDesignSettings design = GetEspDesignSettings(espTarget);
            if (espDesignActivePart == EspDesignName)
            {
                if (design.NamePoint != node)
                {
                    design.NamePoint = node;
                    NotifyEspDesignChanged(espTarget);
                }
            }
            else if (design.DistancePoint != node)
            {
                design.DistancePoint = node;
                NotifyEspDesignChanged(espTarget);
            }
            e.Use();
        }

        private void StoreEspDesignPreviewLayout(
            int category, Rect stage, Rect objectRect, EspDesignLabelLayout layout,
            Vector2 nameCenter, Vector2 distanceCenter)
        {
            espDesignPreviewLayoutValid = true;
            espDesignPreviewCategory = category;
            espDesignPreviewStage = new Rect(0f, 0f, stage.width, stage.height);
            espDesignPreviewObject = objectRect;
            espDesignPreviewNameRect = layout.NameRect;
            espDesignPreviewDistanceRect = layout.DistanceRect;
            espDesignPreviewNameCenter = nameCenter;
            espDesignPreviewDistanceCenter = distanceCenter;
        }
    }
}
