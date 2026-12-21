using System.Collections.Generic;
using UnityEngine;

namespace RepoInsighware.Design
{
    public static class ESPStyle
    {
        public static int FontSize = 12;
        public static FontStyle FontStyle = FontStyle.Normal;
        public static TextAnchor TextAlignment = TextAnchor.MiddleCenter;

        public static float BackgroundAlpha = 0.66f;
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

        public static void DrawLabel(
            Vector2 screenPos,
            string text,
            Color color,
            bool withBackground = true)
        {
            if (string.IsNullOrEmpty(text))
                return;

            Init();

            Color previous = GUI.color;
            string nameText;
            string distanceText;

            // Reuse the distance already included in the label. This supports both
            // "Name [99m]" and "Name\\n[99m]" without changing distance calculation
            // or any DrawLabel/DrawStyled call sites.
            if (TrySplitDistanceText(text, out nameText, out distanceText))
            {
                GUIContent nameContent = new GUIContent(nameText);
                GUIContent distanceContent = new GUIContent(distanceText);
                Vector2 nameSize = labelStyle.CalcSize(nameContent);
                Vector2 distanceSize = labelStyle.CalcSize(distanceContent);

                float lineHeight = Mathf.Max(
                    FontSize + 4f,
                    Mathf.Max(nameSize.y, distanceSize.y));
                const float lineSpacing = 1f;
                float width = Mathf.Max(nameSize.x, distanceSize.x) + 12f;
                float height = lineHeight * 2f + lineSpacing + 6f;

                Rect rect = new Rect(
                    screenPos.x - width * 0.5f,
                    screenPos.y - height * 0.5f,
                    width,
                    height);

                DrawLabelBackground(rect, withBackground, previous);

                Rect nameRect = new Rect(
                    rect.x + 6f,
                    rect.y + 2f,
                    rect.width - 12f,
                    lineHeight);
                Rect distanceRect = new Rect(
                    rect.x + 6f,
                    nameRect.yMax + lineSpacing,
                    rect.width - 12f,
                    lineHeight);

                labelStyle.normal.textColor = Color.white;

                GUI.color = new Color(
                    color.r,
                    color.g,
                    color.b,
                    color.a * previous.a);
                GUI.Label(nameRect, nameContent, labelStyle);

                GUI.color = new Color(
                    DistanceTextColor.r,
                    DistanceTextColor.g,
                    DistanceTextColor.b,
                    DistanceTextColor.a * previous.a);
                GUI.Label(distanceRect, distanceContent, labelStyle);

                GUI.color = previous;
                return;
            }

            // Keep the original one-line rendering unchanged for labels without distance.
            GUIContent content = new GUIContent(text);
            Vector2 size = labelStyle.CalcSize(content);

            size.x += 12f;
            size.y = Mathf.Max(size.y + 6f, FontSize + 8f);

            Rect singleLineRect = new Rect(
                screenPos.x - size.x * 0.5f,
                screenPos.y - size.y * 0.5f,
                size.x,
                size.y);

            DrawLabelBackground(singleLineRect, withBackground, previous);

            labelStyle.normal.textColor = Color.white;
            GUI.color = new Color(color.r, color.g, color.b, color.a * previous.a);
            GUI.Label(singleLineRect, content, labelStyle);

            GUI.color = previous;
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

        public static void DrawDot(
            Vector2 screenPos,
            Color color)
        {
            Init();

            Color previous = GUI.color;
            GUI.color = new Color(color.r, color.g, color.b, color.a * previous.a);

            float size = Mathf.Max(2f, DotSize);
            GUI.DrawTexture(
                new Rect(
                    screenPos.x - size * 0.5f,
                    screenPos.y - size * 0.5f,
                    size,
                    size),
                dotMask,
                ScaleMode.StretchToFill,
                true);

            GUI.color = previous;
        }

        public static void DrawConnectionLine(
            Vector2 dotPos,
            Vector2 textPos,
            Color color)
        {
            Init();

            Vector2 delta = textPos - dotPos;
            float length = delta.magnitude;

            if (length < 0.5f)
                return;

            Color previousColor = GUI.color;
            Matrix4x4 previousMatrix = GUI.matrix;

            GUI.color = new Color(
                color.r,
                color.g,
                color.b,
                color.a * LineAlpha * previousColor.a);

            float angle =
                Mathf.Atan2(delta.y, delta.x) *
                Mathf.Rad2Deg;

            GUIUtility.RotateAroundPivot(angle, dotPos);

            GUI.DrawTexture(
                new Rect(
                    dotPos.x,
                    dotPos.y - LineThickness * 0.5f,
                    length,
                    LineThickness),
                Texture2D.whiteTexture,
                ScaleMode.StretchToFill);

            GUI.matrix = previousMatrix;
            GUI.color = previousColor;
        }

        public static void DrawStyled(
            Vector2 screenPos,
            string text,
            Color color)
        {
            DrawDot(screenPos, color);

            if (string.IsNullOrEmpty(text))
                return;

            Vector2 textPos = new Vector2(
                screenPos.x,
                screenPos.y - Mathf.Max(11f, FontSize + 5f));

            DrawConnectionLine(screenPos, textPos, color);
            DrawLabel(textPos, text, color);
        }

        public static void Release()
        {
            DestroyTexture(ref panelMask);
            DestroyTexture(ref outlineMask);
            DestroyTexture(ref dotMask);

            panelStyle = null;
            outlineStyle = null;
            labelStyle = null;
            cachedStyleKey = -1;
            styleCache.Clear();
        }

        private static void EnsureRenderResources()
        {
            if (panelMask == null)
                panelMask = CreateRoundedMask("IW_ESP_GlassFill", SurfaceTextureSize, SurfaceCornerRadius, false);

            if (outlineMask == null)
                outlineMask = CreateRoundedMask("IW_ESP_GlassOutline", SurfaceTextureSize, SurfaceCornerRadius, true);

            if (dotMask == null)
                dotMask = CreateRoundedMask("IW_ESP_Dot", 16, 8f, false);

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
