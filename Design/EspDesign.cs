// EspDesign.cs — independent ESP label design for monsters, players and items.
//
// World markers deliberately do not use these settings. Gameplay labels are
// projected directly onto their objects; only the live preview uses tweens.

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
            DragInPreview = true;
            Offset = 10f;
            Opacity = 1f;
            Shadow = true;
            Outline = true;
            DotMarker = false;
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

        // EspDesignPalette remains the Item palette and is also the source for
        // the Monster palette after the requested Player/Monster swap.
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

        // Monster label/snapline palette: strictly cold violet-amethyst,
        // frost-magenta and glacial-berry hues so threats never blend into
        // the ice-cyan/sky-blue player palette.
        private static readonly Color[] EspMonsterDesignPalette =
        {
            new Color(0.80f, 0.52f, 0.98f, 1f), // Cold Amethyst (default)
            new Color(0.92f, 0.46f, 0.78f, 1f), // Frost Magenta
            new Color(0.90f, 0.40f, 0.58f, 1f), // Glacial Berry
            new Color(0.66f, 0.48f, 0.98f, 1f), // Ultraviolet Indigo
            new Color(0.76f, 0.64f, 0.98f, 1f), // Ice Lavender
            new Color(0.86f, 0.54f, 0.90f, 1f), // Cold Orchid
            new Color(0.58f, 0.52f, 0.92f, 1f)  // Shadow Periwinkle
        };

        // Player label/snapline palette: calm ice-cyan, frost-mint and
        // sky-blue tones, clearly separated on the colour wheel from monsters.
        private static readonly Color[] EspPlayerDesignPalette =
        {
            new Color(0.42f, 0.80f, 0.98f, 1f), // Sky Ice
            new Color(0.40f, 0.90f, 0.92f, 1f), // Glacial Cyan
            new Color(0.44f, 0.90f, 0.78f, 1f), // Frost Mint
            new Color(0.54f, 0.88f, 0.86f, 1f), // Arctic Aqua
            new Color(0.60f, 0.82f, 0.96f, 1f), // Mist Blue
            new Color(0.54f, 0.76f, 0.96f, 1f), // Ice Blue (default)
            new Color(0.74f, 0.87f, 0.94f, 1f)  // Pale Frost
        };

        private EspLabelDesignSettings espMonsterDesign = CreateEspDesignSettings(EspTargetMonsters);
        private EspLabelDesignSettings espPlayerDesign = CreateEspDesignSettings(EspTargetPlayers);
        private EspLabelDesignSettings espItemDesign = CreateEspDesignSettings(EspTargetItems);

        private bool espItemSnaplines;

        private Vector2 espSettingsScroll;
        private int espDesignActivePart = EspDesignName;
        private readonly int[] espDesignRevision = new int[3];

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

        // Preview motion is kept separate from gameplay. No gameplay label ever
        // calls GetEspDesignMotionPosition, so it cannot lag or drift back.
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
            internal int ObjectId = -1;
            internal int Part;
            internal Vector2 GrabOffset;
            internal Vector2 StartCenter;
            internal Vector2 CurrentCenter;
            internal bool Moved;
        }

        private readonly EspDesignPreviewDrag espDesignDrag = new EspDesignPreviewDrag();

        // A preview can contain two item examples. Keep a layout for each object
        // so either chip can be dragged without sharing another object's motion.
        private sealed class EspDesignPreviewLayoutState
        {
            internal Rect Object;
            internal Rect NameRect;
            internal Rect DistanceRect;
            internal Vector2 NameCenter;
            internal Vector2 DistanceCenter;
        }

        private readonly Dictionary<long, EspDesignPreviewLayoutState> espDesignPreviewLayouts =
            new Dictionary<long, EspDesignPreviewLayoutState>(8);
        private bool espDesignPreviewLayoutValid;
        private int espDesignPreviewCategory = -1;
        private Rect espDesignPreviewStage;

        private static EspLabelDesignSettings CreateEspDesignSettings(int category)
        {
            EspLabelDesignSettings settings = new EspLabelDesignSettings(category == EspTargetPlayers);
            if (category == EspTargetItems)
                settings.ColorIndex = 2;
            return settings;
        }

        private EspLabelDesignSettings GetEspDesignSettings(int category)
        {
            if (category == EspTargetPlayers)
                return espPlayerDesign;
            if (category == EspTargetItems)
                return espItemDesign;
            return espMonsterDesign;
        }

        private static string GetEspDesignPrefix(int category)
        {
            if (category == EspTargetPlayers)
                return "player";
            if (category == EspTargetItems)
                return "item";
            return "monster";
        }

        private static string GetEspDesignCategoryName(int category)
        {
            if (category == EspTargetPlayers)
                return "Player";
            if (category == EspTargetItems)
                return "Item";
            return "Monster";
        }

        private static Color GetEspDesignPaletteColor(int category, int index)
        {
            Color[] palette = category == EspTargetMonsters
                ? EspMonsterDesignPalette
                : category == EspTargetPlayers
                    ? EspPlayerDesignPalette : EspDesignPalette;

            if (index == 7)
            {
                // Keep Item on the live theme accent, but do not let a warm
                // theme accent make either swapped ESP palette warm.
                return category == EspTargetMonsters || category == EspTargetPlayers
                    ? palette[0] : UIThemeStyleRender.Accent;
            }

            index = Mathf.Clamp(index, 0, palette.Length - 1);
            return palette[index];
        }

        private Color GetEspDesignColor(int category)
        {
            return GetEspDesignPaletteColor(category, GetEspDesignSettings(category).ColorIndex);
        }

        // Derives box bracket + hairline edge colours from the category's
        // selected Design colour (dead players keep their desaturated grey).
        private void GetEspBoxColors(int category, bool isDead, out Color bracket, out Color edge)
        {
            if (category == EspTargetPlayers && isDead)
            {
                bracket = playerBoxDead;
                edge = playerBoxDeadEdge;
                return;
            }

            Color c = GetEspDesignColor(category);
            if (category == EspTargetPlayers)
            {
                bracket = new Color(c.r, c.g, c.b, 0.72f);
                edge = new Color(c.r, c.g, c.b, 0.22f);
            }
            else
            {
                bracket = new Color(c.r, c.g, c.b, 0.88f);
                edge = new Color(c.r, c.g, c.b, 0.34f);
            }
        }

        private void NotifyEspDesignChanged(int category)
        {
            if (category < 0 || category > EspTargetItems)
                return;

            espDesignRevision[category]++;
            if (espDesignRevision[category] < 0)
                espDesignRevision[category] = 0;
        }

        private static long GetEspDesignMotionKey(
            int category, int objectId, int part, bool preview)
        {
            // Keep the fields in disjoint bit ranges. In particular, a negative
            // Unity instance id must never alias the preview flag.
            return ((long)(uint)objectId << 32) |
                   ((long)(category & 0xff) << 16) |
                   ((long)(part & 0xff) << 8) |
                   (preview ? 1L : 0L);
        }

        private static long GetEspDesignPreviewLayoutKey(int category, int objectId)
        {
            return ((long)(uint)category << 32) | (uint)objectId;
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

        // This method is intentionally preview-only. Gameplay uses the layout
        // targets directly in DrawEspDesignLabels.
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

        // Keeps overlapping name/distance chips apart without ever flipping a
        // chip to a different side of the box when the box shrinks at distance.
        private static void SeparateEspDesignLabels(
            ref Vector2 nameCenter,
            ref Vector2 distanceCenter,
            Vector2 nameSize,
            Vector2 distanceSize,
            int namePoint,
            int distancePoint)
        {
            Rect nameRect = GetEspDesignCenterRect(nameCenter, nameSize);
            Rect distanceRect = GetEspDesignCenterRect(distanceCenter, distanceSize);
            if (!nameRect.Overlaps(distanceRect))
                return;

            const float pad = 4f;
            float halfW = (nameSize.x + distanceSize.x) * 0.5f + pad;
            float halfH = (nameSize.y + distanceSize.y) * 0.5f + pad;

            Vector2 dirName = GetEspDesignDirection(namePoint);
            Vector2 dirDist = GetEspDesignDirection(distancePoint);

            if (namePoint == distancePoint)
            {
                // Same anchor: always stack deterministically outward along the
                // anchor's own side so the relative position never changes.
                if (dirDist.y < 0f)
                    distanceCenter = new Vector2(nameCenter.x, nameCenter.y - halfH);
                else if (dirDist.y > 0f)
                    distanceCenter = new Vector2(nameCenter.x, nameCenter.y + halfH);
                else if (dirDist.x < 0f)
                    distanceCenter = new Vector2(nameCenter.x - halfW, nameCenter.y);
                else
                    distanceCenter = new Vector2(nameCenter.x + halfW, nameCenter.y);
                return;
            }

            // Different anchors touching when a distant box becomes small:
            // slide only along the relative anchor direction so the distance
            // chip stays on its chosen side and never jumps above the name.
            Vector2 delta = dirDist - dirName;
            float absX = Mathf.Abs(delta.x);
            float absY = Mathf.Abs(delta.y);

            if (absX > absY)
            {
                distanceCenter.x = delta.x > 0f
                    ? Mathf.Max(distanceCenter.x, nameCenter.x + halfW)
                    : Mathf.Min(distanceCenter.x, nameCenter.x - halfW);
            }
            else if (absY > absX)
            {
                distanceCenter.y = delta.y > 0f
                    ? Mathf.Max(distanceCenter.y, nameCenter.y + halfH)
                    : Mathf.Min(distanceCenter.y, nameCenter.y - halfH);
            }
            else
            {
                float targetX = delta.x > 0f ? nameCenter.x + halfW : nameCenter.x - halfW;
                float targetY = delta.y > 0f ? nameCenter.y + halfH : nameCenter.y - halfH;
                if (Mathf.Abs(targetX - distanceCenter.x) <= Mathf.Abs(targetY - distanceCenter.y))
                    distanceCenter.x = targetX;
                else
                    distanceCenter.y = targetY;
            }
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
            bool showDistance)
        {
            EspLabelDesignSettings settings = GetEspDesignSettings(category);
            EspDesignLabelLayout layout = new EspDesignLabelLayout();

            bool validBounds =
                bounds.width > 0f && bounds.height > 0f &&
                !float.IsNaN(bounds.x) && !float.IsNaN(bounds.y) &&
                !float.IsNaN(bounds.width) && !float.IsNaN(bounds.height) &&
                !float.IsInfinity(bounds.x) && !float.IsInfinity(bounds.y) &&
                !float.IsInfinity(bounds.width) && !float.IsInfinity(bounds.height);
            if (!validBounds)
            {
                // Never substitute a large phantom box when projected bounds are
                // tiny or unavailable — pin to fallbackAnchor so distant labels
                // stay locked to the object instead of jumping upward.
                bounds = new Rect(fallbackAnchor.x, fallbackAnchor.y, 0f, 0f);
            }

            layout.NameText = showName && !string.IsNullOrEmpty(name) ? name : null;
            layout.DistanceText = showDistance ? GetEspDesignDistanceText(meters) : null;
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

            // Do not clamp here. In gameplay an off-screen object is rejected by
            // its caller, and an on-screen label is allowed to leave the screen
            // naturally instead of being parked on an edge.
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

            // These are visual anchors, not clickable buttons. Dragging a chip is
            // the only way to change its anchor in the preview.
            for (int i = 0; i < 8; i++)
            {
                Vector2 point = GetEspDesignNodePosition(objectRect, i);
                ESPStyle.DrawDesignMarker(
                    point, 7f, UIThemeStyleRender.TextMuted, 0.28f, true);
            }

            Vector2 nameNode = GetEspDesignNodePosition(objectRect, settings.NamePoint);
            Vector2 distanceNode = GetEspDesignNodePosition(objectRect, settings.DistancePoint);
            layout.NameAnchor = nameNode;
            layout.DistanceAnchor = distanceNode;

            float nameAlpha = string.IsNullOrEmpty(layout.NameText) ? 0.35f : 0.95f;
            float distanceAlpha = string.IsNullOrEmpty(layout.DistanceText) ? 0.35f : 0.95f;
            ESPStyle.DrawDesignMarker(nameNode, 8f, designColor, nameAlpha, false);
            ESPStyle.DrawDesignMarker(distanceNode, 13f, designColor, distanceAlpha, true);

            if (espDesignActivePart == EspDesignName)
                ESPStyle.DrawDesignMarker(
                    nameNode, 17f, UIThemeStyleRender.TextHeader, 0.85f, true);
            if (espDesignActivePart == EspDesignDistance)
                ESPStyle.DrawDesignMarker(
                    distanceNode, 17f, UIThemeStyleRender.TextHeader, 0.85f, true);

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
            // The caller selects the font for the target category. In particular,
            // items must keep espItemFontSize rather than the monster/player size.
            EspLabelDesignSettings settings = GetEspDesignSettings(category);
            EspDesignLabelLayout layout = CreateEspDesignLabelLayout(
                category, bounds, fallbackAnchor, name, meters,
                showName, showDistance);

            Vector2 nameCenter = layout.NameTarget;
            Vector2 distanceCenter = layout.DistanceTarget;

            if (layout.NameText != null && layout.DistanceText != null)
                SeparateEspDesignLabels(
                    ref nameCenter, ref distanceCenter,
                    layout.NameSize, layout.DistanceSize,
                    settings.NamePoint, settings.DistancePoint);

            if (preview)
            {
                DrawEspDesignPreviewNodes(category, bounds, ref layout);
                nameCenter = ClampEspDesignCenter(nameCenter, layout.NameSize, clip);
                distanceCenter = ClampEspDesignCenter(distanceCenter, layout.DistanceSize, clip);
            }

            Color previous = GUI.color;
            if (preview)
                GUI.color = EspTint(Color.white);

            bool draggingName = preview && espDesignDrag.Active &&
                                espDesignDrag.Category == category &&
                                espDesignDrag.ObjectId == objectId &&
                                espDesignDrag.Part == EspDesignName;
            bool draggingDistance = preview && espDesignDrag.Active &&
                                    espDesignDrag.Category == category &&
                                    espDesignDrag.ObjectId == objectId &&
                                    espDesignDrag.Part == EspDesignDistance;

            if (preview)
            {
                long nameKey = GetEspDesignMotionKey(category, objectId, EspDesignName, true);
                long distanceKey = GetEspDesignMotionKey(category, objectId, EspDesignDistance, true);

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
                            category, nameKey, settings.NamePoint, nameCenter);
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
                            category, distanceKey, settings.DistancePoint, distanceCenter);
                    }
                }

                nameCenter = ClampEspDesignCenter(nameCenter, layout.NameSize, clip);
                distanceCenter = ClampEspDesignCenter(distanceCenter, layout.DistanceSize, clip);
            }
            // Gameplay deliberately has no motion lookup, no easing and no
            // screen-edge clamp: both chips use the raw projected layout.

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
        // Design card
        // ------------------------------------------------------------

        private static float GetEspDesignBlockHeight()
        {
            const float gap = EspSettingsGap;
            // separator/title, colour, drag, padding, opacity, effects, reset
            return 7f * gap + 44f + 5f * EspRowHeight + EspMasterRowHeight;
        }

        private void DrawEspDesignSettings(Rect inner, float y, float gap, int category)
        {
            EspLabelDesignSettings settings = GetEspDesignSettings(category);
            string prefix = GetEspDesignPrefix(category);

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
                    Loc.T("Drag chips in preview to choose anchors."),
                    espSmallStyle);
            }
            y += 36f;

            // Colour: seven swatches and the live theme accent. Monster swatches
            // come from the cold monster palette, not the warm player palette.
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
                    Color color = GetEspDesignPaletteColor(category, i);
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

            y += gap;
            DrawEspSwitch(
                new Rect(inner.x, y, inner.width, EspMasterRowHeight),
                "Drag chips in preview",
                prefix + " Design Drag",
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

        private void ResetEspDesign(int category)
        {
            EspLabelDesignSettings replacement = CreateEspDesignSettings(category);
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
            featureStatus = GetEspDesignCategoryName(category) + " ESP design reset.";
        }

        private void CopyEspDesignToOther(int category)
        {
            EspLabelDesignSettings source = GetEspDesignSettings(category);
            if (category == EspTargetItems)
            {
                // The new item card has two possible destinations. Preserve the
                // original player/monster pairwise behaviour below.
                for (int other = EspTargetMonsters; other <= EspTargetPlayers; other++)
                {
                    GetEspDesignSettings(other).CopyViewFrom(source);
                    NotifyEspDesignChanged(other);
                }
                featureStatus = "ESP design copied to all categories; category colours preserved.";
            }
            else
            {
                int other = category == EspTargetPlayers ? EspTargetMonsters : EspTargetPlayers;
                GetEspDesignSettings(other).CopyViewFrom(source);
                NotifyEspDesignChanged(other);
                featureStatus = "ESP design copied; category colours preserved.";
            }
            CancelEspDesignPreviewDrag();
        }

        // ------------------------------------------------------------
        // Live preview input: dragging chips is the only anchor editor
        // ------------------------------------------------------------

        private Rect GetEspDesignPreviewObjectRect(int category, Rect stage, int objectId = 0)
        {
            EspStageTransform map = new EspStageTransform(stage.width, stage.height);
            if (category == EspTargetItems)
            {
                int kind = objectId == 1 ? EspPreviewArt.Item : EspPreviewArt.Valuable;
                Rect figure = EspPreviewArt.FigureBounds(kind);
                Rect rect = map.Area(figure.x, figure.y, figure.width, figure.height);
                return new Rect(
                    Mathf.Round(rect.x) - 3f, Mathf.Round(rect.y) - 3f,
                    Mathf.Round(rect.width) + 6f, Mathf.Round(rect.height) + 6f);
            }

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

        private static int FindNearestEspDesignPoint(Rect objectRect, Vector2 center)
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
            espDesignDrag.ObjectId = -1;
            espDesignDrag.Moved = false;
        }

        private void BeginEspDesignPreviewLayout(int category, Rect stage)
        {
            espDesignPreviewLayouts.Clear();
            espDesignPreviewLayoutValid = false;
            espDesignPreviewCategory = category;
            espDesignPreviewStage = new Rect(0f, 0f, stage.width, stage.height);
        }

        private void HandleEspDesignPreviewInput(Rect stage)
        {
            Event e = Event.current;
            if (e == null || (espTarget != EspTargetMonsters &&
                              espTarget != EspTargetPlayers && espTarget != EspTargetItems))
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
                               Mathf.Abs(espDesignPreviewStage.height - stage.height) < 0.5f &&
                               espDesignPreviewLayouts.Count > 0;

            if (e.type == EventType.MouseDrag && espDesignDrag.Active)
            {
                if (espDesignDrag.Category != espTarget)
                {
                    CancelEspDesignPreviewDrag();
                    return;
                }

                EspDesignPreviewLayoutState state;
                long key = GetEspDesignPreviewLayoutKey(espTarget, espDesignDrag.ObjectId);
                if (!validLayout || !espDesignPreviewLayouts.TryGetValue(key, out state))
                {
                    CancelEspDesignPreviewDrag();
                    return;
                }

                Vector2 center = e.mousePosition - espDesignDrag.GrabOffset;
                Vector2 size = espDesignDrag.Part == EspDesignName
                    ? new Vector2(state.NameRect.width, state.NameRect.height)
                    : new Vector2(state.DistanceRect.width, state.DistanceRect.height);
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
                    EspDesignPreviewLayoutState state;
                    long key = GetEspDesignPreviewLayoutKey(espTarget, espDesignDrag.ObjectId);
                    Rect objectRect = validLayout && espDesignPreviewLayouts.TryGetValue(key, out state)
                        ? state.Object
                        : GetEspDesignPreviewObjectRect(espTarget, stage, espDesignDrag.ObjectId);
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

            if (e.type != EventType.MouseDown || e.button != 0 || !validLayout)
                return;

            int objectId = -1;
            int part = -1;
            foreach (KeyValuePair<long, EspDesignPreviewLayoutState> pair in espDesignPreviewLayouts)
            {
                if ((int)(pair.Key >> 32) != espTarget)
                    continue;
                EspDesignPreviewLayoutState state = pair.Value;
                if (state.NameRect.Contains(e.mousePosition))
                {
                    objectId = (int)(pair.Key & 0xffffffffL);
                    part = EspDesignName;
                    break;
                }
                if (state.DistanceRect.Contains(e.mousePosition))
                {
                    objectId = (int)(pair.Key & 0xffffffffL);
                    part = EspDesignDistance;
                    break;
                }
            }

            if (objectId < 0)
                return; // No node-click fallback: dragging chips is the only editor.

            espDesignActivePart = part;
            EspLabelDesignSettings design = GetEspDesignSettings(espTarget);
            if (design.DragInPreview)
            {
                EspDesignPreviewLayoutState state = espDesignPreviewLayouts[
                    GetEspDesignPreviewLayoutKey(espTarget, objectId)];
                espDesignDrag.Active = true;
                espDesignDrag.Category = espTarget;
                espDesignDrag.ObjectId = objectId;
                espDesignDrag.Part = part;
                espDesignDrag.CurrentCenter = part == EspDesignName
                    ? state.NameCenter : state.DistanceCenter;
                espDesignDrag.StartCenter = espDesignDrag.CurrentCenter;
                espDesignDrag.Moved = false;
                espDesignDrag.GrabOffset = e.mousePosition - espDesignDrag.CurrentCenter;
                long motionKey = GetEspDesignMotionKey(espTarget, objectId, part, true);
                SetEspDesignMotionCurrent(motionKey, espDesignDrag.CurrentCenter);
            }
            e.Use();
        }

        private void StoreEspDesignPreviewLayout(
            int category, Rect stage, Rect objectRect, EspDesignLabelLayout layout,
            Vector2 nameCenter, Vector2 distanceCenter, int objectId = 0)
        {
            if (!espDesignPreviewLayoutValid || espDesignPreviewCategory != category ||
                Mathf.Abs(espDesignPreviewStage.width - stage.width) >= 0.5f ||
                Mathf.Abs(espDesignPreviewStage.height - stage.height) >= 0.5f)
            {
                BeginEspDesignPreviewLayout(category, stage);
            }

            espDesignPreviewLayoutValid = true;
            espDesignPreviewCategory = category;
            espDesignPreviewStage = new Rect(0f, 0f, stage.width, stage.height);
            espDesignPreviewLayouts[GetEspDesignPreviewLayoutKey(category, objectId)] =
                new EspDesignPreviewLayoutState
                {
                    Object = objectRect,
                    NameRect = layout.NameRect,
                    DistanceRect = layout.DistanceRect,
                    NameCenter = nameCenter,
                    DistanceCenter = distanceCenter
                };
        }
    }
}
