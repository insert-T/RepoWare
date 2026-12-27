using System.Collections.Generic;
using UnityEngine;

namespace RepoInsighware.Design
{
    public static class ESPStyle
    {
        public static int FontSize = 12;
        public static FontStyle FontStyle = FontStyle.Normal;
        public static TextAnchor TextAlignment = TextAnchor.MiddleCenter;

        // Kept low so the glass plate floats behind the text instead of stamping
        // a hard dark rectangle onto the scene.
        public static float BackgroundAlpha = 0.60f;
        public static float DotSize = 3.2f;
        public static float LineThickness = 1.0f;
        public static float LineAlpha = 0.16f;

        public static Color Accent =
            new Color(0.58f, 0.72f, 0.82f, 1f);

        public static Color Panel =
            new Color(0.035f, 0.052f, 0.070f, 1f);

        public static Color Text =
            new Color(0.91f, 0.95f, 0.98f, 1f);

        // Subtle blue-gray used only for the existing distance line.
        public static Color DistanceTextColor =
            new Color(0.64f, 0.71f, 0.77f, 0.88f);

        private const int SurfaceTextureSize = 32;
        private const float SurfaceCornerRadius = 8.5f;
        private const float SurfaceBorderWidth = 1.15f;
        private const int SurfaceSlice = 9;

        private static GUIStyle labelStyle;
        private static GUIStyle panelStyle;
        private static GUIStyle outlineStyle;
        private static int cachedStyleKey = -1;

        private static Texture2D panelMask;
        private static Texture2D outlineMask;
        private static Texture2D dotMask;
        private static Texture2D designRingMask;

        // One GUIStyle per (size, weight, alignment). Monster, item and player labels use
        // different sizes within the same frame; a single shared style would be rebuilt on
        // every switch and allocate each time.
        private static readonly Dictionary<int, GUIStyle> styleCache = new Dictionary<int, GUIStyle>(4);

        public static void Init()
        {
            RefreshStyleIfNeeded();
            EnsureRenderResources();
        }

        public static GUIStyle GetLabelStyle()
        {
            Init();
            return labelStyle;
        }

        public static void SetFontSize(int size)
        {
            FontSize = Mathf.Clamp(size, 8, 32);
            RefreshStyleIfNeeded();
        }

        private static void DrawLabelBackground(Rect rect, bool withBackground, Color previous)
        {
            if (!withBackground)
                return;

            // Keep the glass plate readable without introducing a large opaque box.
            GUI.color = new Color(
                Panel.r,
                Panel.g,
                Panel.b,
                BackgroundAlpha * previous.a);
            GUI.Box(rect, GUIContent.none, panelStyle);

            GUI.color = new Color(
                Accent.r,
                Accent.g,
                Accent.b,
                0.17f * previous.a);
            GUI.Box(rect, GUIContent.none, outlineStyle);
        }

        private static bool TrySplitDistanceText(
            string text,
            out string nameText,
            out string distanceText)
        {
            nameText = text;
            distanceText = null;

            // If the caller already supplies two lines, style the final line as distance.
            int newline = text.LastIndexOf('\n');
            if (newline >= 0)
            {
                string candidateName = text.Substring(0, newline).TrimEnd('\r', ' ', '\t');
                string candidateDistance = text.Substring(newline + 1).Trim();

                if (candidateName.Length > 0 && IsBracketedMeterValue(candidateDistance))
                {
                    nameText = candidateName;
                    distanceText = candidateDistance;
                    return true;
                }
            }

            // Also support the common existing combined form: "Name [99m]".
            int openBracket = text.LastIndexOf('[');
            int closeBracket = text.LastIndexOf(']');
            if (openBracket > 0 && closeBracket == text.Length - 1)
            {
                string candidateName = text.Substring(0, openBracket).TrimEnd();
                string candidateDistance = text.Substring(openBracket).Trim();

                if (candidateName.Length > 0 && IsBracketedMeterValue(candidateDistance))
                {
                    nameText = candidateName;
                    distanceText = candidateDistance;
                    return true;
                }
            }

            return false;
        }

        private static bool IsBracketedMeterValue(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length < 4 ||
                value[0] != '[' || value[value.Length - 1] != ']')
                return false;

            string inside = value.Substring(1, value.Length - 2).Trim();
            return inside.EndsWith("m", System.StringComparison.OrdinalIgnoreCase);
        }

        // ------------------------------------------------------------
        // Label layout: measured once per text, then reused every frame
        // ------------------------------------------------------------

        private sealed class LabelLayout
        {
            public int StyleKey;
            public GUIContent Name;
            public GUIContent Distance;     // null for a single-line label

            // Relative to the anchor. All edges are whole pixels, so a label drawn at a
            // whole-pixel anchor keeps exactly the same shape while it moves.
            public Rect Plate;
            public Rect DistanceRect;
            public float LineTop;
            public Rect Bounds;
        }

        private const int MaxLayouts = 512;
        private static readonly Dictionary<string, LabelLayout> layouts =
            new Dictionary<string, LabelLayout>(64);

        private static float EvenCeil(float value)
        {
            return Mathf.Ceil(value * 0.5f) * 2f;
        }

        private static LabelLayout GetLayout(string text)
        {
            LabelLayout layout;
            if (layouts.TryGetValue(text, out layout) && layout.StyleKey == cachedStyleKey)
                return layout;

            if (layouts.Count >= MaxLayouts)
                layouts.Clear();

            layout = new LabelLayout { StyleKey = cachedStyleKey };
            layouts[text] = layout;

            string nameText;
            string distanceText;

            // Name + distance: the name sits in the plate, the distance rides underneath as
            // bare muted text, so the plate never grows a mostly empty second row. The group
            // floats a short gap above the dot. Everything else is one centred line.
            if (TrySplitDistanceText(text, out nameText, out distanceText))
            {
                const float anchorGap = 10f;
                const float lineSpacing = 1f;

                layout.Name = new GUIContent(nameText);
                layout.Distance = new GUIContent(distanceText);

                Vector2 nameSize = labelStyle.CalcSize(layout.Name);
                float distanceHeight = Mathf.Ceil(Mathf.Max(
                    FontSize + 4f, labelStyle.CalcSize(layout.Distance).y));
                float width = EvenCeil(nameSize.x + 12f);
                float height = Mathf.Ceil(Mathf.Max(FontSize + 4f, nameSize.y) + 6f);

                float distanceTop = -anchorGap - distanceHeight;
                layout.Plate = new Rect(-width * 0.5f, distanceTop - lineSpacing - height, width, height);
                layout.DistanceRect = new Rect(-width * 0.5f, distanceTop, width, distanceHeight);
                layout.LineTop = -anchorGap;
            }
            else
            {
                layout.Name = new GUIContent(text);

                Vector2 size = labelStyle.CalcSize(layout.Name);
                float width = EvenCeil(size.x + 12f);
                float height = EvenCeil(Mathf.Max(size.y + 6f, FontSize + 8f));
                float centre = -Mathf.Round(Mathf.Max(11f, FontSize + 5f));

                layout.Plate = new Rect(-width * 0.5f, centre - height * 0.5f, width, height);
                layout.LineTop = centre;
            }

            // The distance may be wider than a very short name; the last two pixels are for
            // the dot and the text shadow.
            float half = layout.Plate.width * 0.5f;
            if (layout.Distance != null)
                half = Mathf.Max(half, Mathf.Ceil(labelStyle.CalcSize(layout.Distance).x * 0.5f));
            layout.Bounds = Rect.MinMaxRect(-half - 1f, layout.Plate.yMin - 1f, half + 2f, DotSize);
            return layout;
        }

        private static void DrawDot(Vector2 screenPos, Color color, float alpha)
        {
            float size = Mathf.Max(2f, DotSize);
            GUI.color = new Color(color.r, color.g, color.b, color.a * alpha);
            GUI.DrawTexture(
                new Rect(screenPos.x - size * 0.5f, screenPos.y - size * 0.5f, size, size),
                dotMask,
                ScaleMode.StretchToFill,
                true);
        }

        private static Rect Offset(Rect rect, Vector2 by)
        {
            return new Rect(rect.x + by.x, rect.y + by.y, rect.width, rect.height);
        }

        private static void DrawGroup(Vector2 screenPos, LabelLayout layout, Color color, Color previous)
        {
            DrawDot(screenPos, color, previous.a);

            // The connector always runs straight up, so it is a plain one-pixel column.
            GUI.color = new Color(color.r, color.g, color.b, color.a * LineAlpha * previous.a);
            GUI.DrawTexture(
                new Rect(screenPos.x, screenPos.y + layout.LineTop, LineThickness, -layout.LineTop),
                Texture2D.whiteTexture,
                ScaleMode.StretchToFill);

            Rect plate = Offset(layout.Plate, screenPos);
            DrawLabelBackground(plate, true, previous);

            labelStyle.normal.textColor = Color.white;
            GUI.color = new Color(color.r, color.g, color.b, color.a * previous.a);
            GUI.Label(plate, layout.Name, labelStyle);

            if (layout.Distance == null)
                return;

            // A 1px dark shadow keeps the bare distance readable on bright scenes.
            Rect distance = Offset(layout.DistanceRect, screenPos);
            GUI.color = new Color(0f, 0f, 0f, 0.45f * previous.a);
            GUI.Label(Offset(distance, Vector2.one), layout.Distance, labelStyle);

            GUI.color = new Color(
                DistanceTextColor.r,
                DistanceTextColor.g,
                DistanceTextColor.b,
                DistanceTextColor.a * previous.a);
            GUI.Label(distance, layout.Distance, labelStyle);
        }

        public static void DrawStyled(
            Vector2 screenPos,
            string text,
            Color color)
        {
            if (string.IsNullOrEmpty(text))
                return;

            Init();

            LabelLayout layout = GetLayout(text);
            Color previous = GUI.color;

            // Usually one pass; more only while the menu covers a part of the label.
            int parts = EspMask.Split(Offset(layout.Bounds, screenPos));
            for (int i = 0; i < parts; i++)
            {
                EspMask.Enter(i);
                DrawGroup(screenPos, layout, color, previous);
                EspMask.Leave();
            }

            GUI.color = previous;
        }

        private sealed class ChipLayout
        {
            public int StyleKey;
            public Vector2 Size;
            public GUIContent Content;
        }

        private const int MaxChipLayouts = 256;
        private static readonly Dictionary<string, ChipLayout> chipLayouts =
            new Dictionary<string, ChipLayout>(32);

        private static ChipLayout GetChipLayout(string text)
        {
            ChipLayout layout;
            if (chipLayouts.TryGetValue(text, out layout) && layout.StyleKey == cachedStyleKey)
                return layout;

            if (chipLayouts.Count >= MaxChipLayouts)
                chipLayouts.Clear();

            GUIContent content = new GUIContent(text);
            Vector2 size = labelStyle.CalcSize(content);
            layout = new ChipLayout
            {
                StyleKey = cachedStyleKey,
                Size = new Vector2(
                    EvenCeil(size.x + 14f),
                    EvenCeil(Mathf.Max(size.y + 6f, FontSize + 8f))),
                Content = content
            };
            chipLayouts[text] = layout;
            return layout;
        }

        // Size of a standalone glass chip. PL/ML use this to park the name
        // above the box and the distance below it without changing the box.
        public static Vector2 GetChipSize(string text)
        {
            if (string.IsNullOrEmpty(text))
                return Vector2.zero;

            Init();
            return GetChipLayout(text).Size;
        }

        // A standalone dark glass capsule with a coloured hairline edge.
        // center is the chip centre in GUI screen pixels; the caller decides
        // whether it belongs above or below an ESP box.
        public static void DrawChip(Vector2 center, string text, Color color)
        {
            if (string.IsNullOrEmpty(text))
                return;

            Init();
            ChipLayout layout = GetChipLayout(text);
            Vector2 size = layout.Size;
            Rect rect = new Rect(
                Mathf.Round(center.x - size.x * 0.5f),
                Mathf.Round(center.y - size.y * 0.5f),
                size.x,
                size.y);

            Color previous = GUI.color;
            int parts = EspMask.Split(rect);
            for (int i = 0; i < parts; i++)
            {
                EspMask.Enter(i);

                GUI.color = new Color(
                    Panel.r,
                    Panel.g,
                    Panel.b,
                    BackgroundAlpha * previous.a * color.a);
                GUI.Box(rect, GUIContent.none, panelStyle);

                GUI.color = new Color(
                    color.r,
                    color.g,
                    color.b,
                    0.62f * previous.a * color.a);
                GUI.Box(rect, GUIContent.none, outlineStyle);

                labelStyle.normal.textColor = Color.white;
                GUI.color = new Color(1f, 1f, 1f, previous.a * color.a);
                GUI.Label(rect, layout.Content, labelStyle);

                EspMask.Leave();
            }

            GUI.color = previous;
        }

        // ------------------------------------------------------------
        // Independent design labels
        // ------------------------------------------------------------
        // DrawStyled/DrawChip are kept for the existing item and world overlays.
        // These methods are used by EspDesign.cs for player/monster name and
        // distance chips, which can have different perimeter anchors.

        public static void DrawDesignMarker(
            Vector2 center, float diameter, Color color, float alpha, bool ring)
        {
            Init();

            diameter = Mathf.Max(2f, diameter);
            Rect rect = new Rect(
                center.x - diameter * 0.5f,
                center.y - diameter * 0.5f,
                diameter,
                diameter);
            Texture2D texture = ring ? designRingMask : dotMask;
            Color previous = GUI.color;

            for (int i = 0, parts = EspMask.Split(rect); i < parts; i++)
            {
                EspMask.Enter(i);
                GUI.color = new Color(
                    color.r, color.g, color.b,
                    color.a * alpha * previous.a);
                GUI.DrawTexture(rect, texture, ScaleMode.StretchToFill, true);
                EspMask.Leave();
            }

            GUI.color = previous;
        }

        private static Vector2 ClosestPointOnDesignRect(Vector2 point, Rect rect)
        {
            return new Vector2(
                Mathf.Clamp(point.x, rect.xMin, rect.xMax),
                Mathf.Clamp(point.y, rect.yMin, rect.yMax));
        }

        private static void DrawDesignConnector(
            Vector2 from, Rect rect, Color color, float alpha)
        {
            Vector2 to = ClosestPointOnDesignRect(from, rect);
            float dx = to.x - from.x;
            float dy = to.y - from.y;
            float length = Mathf.Sqrt(dx * dx + dy * dy);
            if (length < 3f)
                return;

            Vector2 mid = (from + to) * 0.5f;
            float angle = Mathf.Atan2(dy, dx) * Mathf.Rad2Deg;
            Rect bounds = Rect.MinMaxRect(
                Mathf.Min(from.x, to.x) - 2f,
                Mathf.Min(from.y, to.y) - 2f,
                Mathf.Max(from.x, to.x) + 2f,
                Mathf.Max(from.y, to.y) + 2f);

            Color previous = GUI.color;
            int parts = EspMask.Split(bounds);
            for (int i = 0; i < parts; i++)
            {
                EspMask.Enter(i);
                Matrix4x4 oldMatrix = GUI.matrix;
                GUIUtility.RotateAroundPivot(angle, mid);
                GUI.color = new Color(
                    color.r, color.g, color.b,
                    alpha * 0.22f);
                GUI.DrawTexture(
                    new Rect(mid.x - length * 0.5f, mid.y - 0.5f, length, 1f),
                    Texture2D.whiteTexture, ScaleMode.StretchToFill, true);
                GUI.matrix = oldMatrix;
                EspMask.Leave();
            }
            GUI.color = previous;
        }

        public static void DrawDesignChip(
            Vector2 center,
            string text,
            Color color,
            bool shadow,
            bool outline,
            bool dotMarker,
            Vector2 anchor)
        {
            if (string.IsNullOrEmpty(text))
                return;

            Init();
            ChipLayout layout = GetChipLayout(text);
            Vector2 size = layout.Size;
            Rect rect = new Rect(
                center.x - size.x * 0.5f,
                center.y - size.y * 0.5f,
                size.x,
                size.y);

            Color previous = GUI.color;
            float alpha = previous.a * color.a;

            DrawDesignConnector(anchor, rect, color, alpha);
            if (dotMarker)
                DrawDesignMarker(anchor, 6f, color, 0.95f, false);

            for (int i = 0, parts = EspMask.Split(rect); i < parts; i++)
            {
                EspMask.Enter(i);

                GUI.color = new Color(
                    Panel.r, Panel.g, Panel.b,
                    BackgroundAlpha * alpha);
                GUI.Box(rect, GUIContent.none, panelStyle);

                if (outline)
                {
                    GUI.color = new Color(
                        color.r, color.g, color.b,
                        0.62f * alpha);
                    GUI.Box(rect, GUIContent.none, outlineStyle);
                }

                Color oldTextColor = labelStyle.normal.textColor;
                labelStyle.normal.textColor = Color.white;

                if (shadow)
                {
                    GUI.color = new Color(0f, 0f, 0f, 0.52f * alpha);
                    GUI.Label(Offset(rect, new Vector2(1f, 1f)), layout.Content, labelStyle);
                }

                GUI.color = new Color(color.r, color.g, color.b, alpha);
                GUI.Label(rect, layout.Content, labelStyle);
                labelStyle.normal.textColor = oldTextColor;
                EspMask.Leave();
            }

            GUI.color = previous;
        }

        // Vertical extent of the whole label group above its anchor dot
        // (plate + distance + gap). Lets a caller park a label cleanly
        // underneath a box: anchor = box bottom + gap + TopExtent(text).
        public static float TopExtent(string text)
        {
            if (string.IsNullOrEmpty(text))
                return 0f;

            Init();
            return Mathf.Ceil(-GetLayout(text).Bounds.yMin);
        }

        public static void Release()
        {
            DestroyTexture(ref panelMask);
            DestroyTexture(ref outlineMask);
            DestroyTexture(ref dotMask);
            DestroyTexture(ref designRingMask);

            panelStyle = null;
            outlineStyle = null;
            labelStyle = null;
            cachedStyleKey = -1;
            styleCache.Clear();
            layouts.Clear();
            chipLayouts.Clear();
        }

        private static void EnsureRenderResources()
        {
            if (panelMask == null)
                panelMask = CreateRoundedMask("IW_ESP_GlassFill", SurfaceTextureSize, SurfaceCornerRadius, false);

            if (outlineMask == null)
                outlineMask = CreateRoundedMask("IW_ESP_GlassOutline", SurfaceTextureSize, SurfaceCornerRadius, true);

            if (dotMask == null)
                dotMask = CreateRoundedMask("IW_ESP_Dot", 16, 8f, false);

            if (designRingMask == null)
                designRingMask = CreateDesignRingMask("IW_ESP_DesignRing", 32, 1.5f);

            if (panelStyle == null || panelStyle.normal.background != panelMask)
                panelStyle = CreateSurfaceStyle(panelMask);

            if (outlineStyle == null || outlineStyle.normal.background != outlineMask)
                outlineStyle = CreateSurfaceStyle(outlineMask);
        }

        private static GUIStyle CreateSurfaceStyle(Texture2D background)
        {
            GUIStyle style = new GUIStyle(GUI.skin.box)
            {
                border = new RectOffset(SurfaceSlice, SurfaceSlice, SurfaceSlice, SurfaceSlice),
                padding = new RectOffset(0, 0, 0, 0),
                margin = new RectOffset(0, 0, 0, 0),
                overflow = new RectOffset(0, 0, 0, 0)
            };

            style.normal.background = background;
            style.hover.background = background;
            style.active.background = background;
            style.focused.background = background;
            style.onNormal.background = background;
            style.onHover.background = background;
            style.onActive.background = background;
            style.onFocused.background = background;
            return style;
        }

        // A small 9-sliced rounded mask keeps the corner radius consistent for short
        // and long labels. The fill has a very subtle vertical alpha gradient; the
        // outline is a one-pixel highlight rather than a bright border.
        private static Texture2D CreateRoundedMask(
            string textureName,
            int size,
            float radius,
            bool outline)
        {
            Texture2D texture = new Texture2D(size, size, TextureFormat.RGBA32, false, true)
            {
                name = textureName,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave
            };

            Color[] pixels = new Color[size * size];
            float half = size * 0.5f;
            float corner = Mathf.Clamp(radius, 1f, half - 1f);

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float qx = Mathf.Abs(x + 0.5f - half) - (half - corner);
                    float qy = Mathf.Abs(y + 0.5f - half) - (half - corner);
                    float outside = Mathf.Sqrt(
                        Mathf.Max(qx, 0f) * Mathf.Max(qx, 0f) +
                        Mathf.Max(qy, 0f) * Mathf.Max(qy, 0f));
                    float distance = outside + Mathf.Min(Mathf.Max(qx, qy), 0f) - corner;

                    float outer = 1f - Mathf.SmoothStep(-0.75f, 0.75f, distance);
                    float alpha;

                    if (outline)
                    {
                        float inner = 1f - Mathf.SmoothStep(
                            -0.75f,
                            0.75f,
                            distance + SurfaceBorderWidth);
                        alpha = Mathf.Clamp01(outer - inner);
                    }
                    else
                    {
                        float gradient = 0.94f + 0.06f * ((float)y / Mathf.Max(1, size - 1));
                        alpha = outer * gradient;
                    }

                    pixels[y * size + x] = new Color(1f, 1f, 1f, alpha);
                }
            }

            texture.SetPixels(pixels);
            texture.Apply(false, true);
            return texture;
        }

        private static Texture2D CreateDesignRingMask(
            string textureName, int size, float thickness)
        {
            Texture2D texture = new Texture2D(size, size, TextureFormat.RGBA32, false, true)
            {
                name = textureName,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave
            };

            Color[] pixels = new Color[size * size];
            float half = size * 0.5f;
            float radius = half - 1f;
            float innerRadius = Mathf.Max(0f, radius - thickness);

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = x + 0.5f - half;
                    float dy = y + 0.5f - half;
                    float distance = Mathf.Sqrt(dx * dx + dy * dy);
                    float outer = 1f - Mathf.SmoothStep(
                        radius - 0.75f, radius + 0.75f, distance);
                    float inner = 1f - Mathf.SmoothStep(
                        innerRadius - 0.75f, innerRadius + 0.75f, distance);
                    pixels[y * size + x] = new Color(
                        1f, 1f, 1f, Mathf.Clamp01(outer - inner));
                }
            }

            texture.SetPixels(pixels);
            texture.Apply(false, true);
            return texture;
        }

        private static void DestroyTexture(ref Texture2D texture)
        {
            if (texture != null)
            {
                try { UnityEngine.Object.Destroy(texture); }
                catch { }
            }
            texture = null;
        }

        private static int CurrentStyleKey()
        {
            // FontStyle is 0..3 and TextAnchor 0..8, so 16 slots each are plenty.
            return FontSize * 64 + (int)FontStyle * 16 + (int)TextAlignment;
        }

        private static void RefreshStyleIfNeeded(bool force = false)
        {
            int key = CurrentStyleKey();

            if (!force &&
                labelStyle != null &&
                cachedStyleKey == key)
                return;

            GUIStyle style;
            if (force ||
                !styleCache.TryGetValue(key, out style) ||
                style == null)
            {
                style = new GUIStyle(GUI.skin.label)
                {
                    fontSize = FontSize,
                    fontStyle = FontStyle,
                    alignment = TextAlignment,
                    richText = false,
                    wordWrap = false,
                    clipping = TextClipping.Overflow,
                    padding = new RectOffset(2, 2, 1, 1),
                    margin = new RectOffset(0, 0, 0, 0)
                };

                styleCache[key] = style;
            }

            labelStyle = style;
            cachedStyleKey = key;
        }
    }
}
