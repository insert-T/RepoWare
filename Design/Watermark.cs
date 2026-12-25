// Watermark.cs  -  standalone helper class Watermarkss (not a partial of MainController)
//
// Brand-only overlay in the top-left corner:
//
//   [ IW ]  INSIGHTWARE
//
//   * quiet dark pill with a hairline border (9-sliced, so the corners stay round)
//   * monogram badge tinted by the active colour scheme
//   * brand text with a very subtle two-colour gradient taken from the palette
//
// Respects the "Show Watermark" and "Watermark opacity" settings and follows
// the colour scheme. Textures are generated once and rebuilt only when the
// scheme changes; per frame there are a handful of draw calls and no allocations.

using System;
using UnityEngine;
using Insightware.Styles;
using RepoInsighware;
using RepoInsighware.Design;
using Insightware;
using static RepoInsighware.MainController;

namespace RepoInsighware
{
    public class Watermarkss
    {
        // ============================================================
        // LAYOUT  (tweak here)
        // ============================================================

        private const float WatermarkX = 14f;        // distance from the left screen edge
        private const float WatermarkY = 14f;        // distance from the top screen edge

        private const float WmHeight = 34f;
        private const float WmBadgeSize = 26f;
        private const float WmPadding = 5f;
        private const float WmTextGap = 8f;
        private const float WmTextTail = 12f;
        // Text intensity (before the global opacity setting). Lower = quieter.
        private const float WmBrandAlpha = 0.80f;
        private const float WmBadgeTextAlpha = 0.80f;

        // ============================================================
        // CACHED RESOURCES
        // ============================================================
        private static Texture2D wmBackground;
        private static Texture2D wmBadge;

        private static GUIStyle wmBadgeStyle;
        private static GUIStyle wmBrandStyle;

        private static string wmBrandRich;
        private static float wmBrandRichAlpha = -1f;
        private static float wmWidth;
        private static int wmThemeVersion = -1;

        // Liquid-glass support: the host (MainController) owns a dedicated
        // LiquidGlassBlur instance for the watermark pill and assigns it here,
        // together with the last drawn pill bounds used to size the capture.
        internal static LiquidGlassBlur WmGlassBlur;
        internal static Rect WmBox;
        // Second stamp of the baked-in clock text; the rich string is rebuilt
        // when this changes (every second) so the watermark shows the local
        // computer time including seconds.
        private static int wmRichSecond = -1;

        // ============================================================
        // DRAW  (called from OnGUI on Repaint)
        // ============================================================

        public static void DrawProfessionalWatermark(float opacity = 1f)
        {
            if (MainController.Instance == null)
                return;

            opacity = Mathf.Clamp01(opacity);
            if (opacity <= 0.003f)
                return;

            if (wmThemeVersion != UIThemeStyleRender.ThemeVersion)
            {
                WmReleaseResources();
                wmThemeVersion = UIThemeStyleRender.ThemeVersion;
            }

            WmEnsureResources();


            // Rich-text <color> tags do not reliably follow GUI.color, so the opacity
            // is baked into the text colours themselves (rebuilt only when it changes).
            // The clock is baked in too: rebuild when the displayed minute rolls
            // over, so every machine shows its own local (computer) time.
            int secondKey = DateTime.Now.Hour * 3600 + DateTime.Now.Minute * 60 + DateTime.Now.Second;
            if (wmBrandRich == null || Mathf.Abs(wmBrandRichAlpha - opacity) > 0.004f ||
                wmRichSecond != secondKey)
                WmBuildBrandRich(opacity);

            float x = WatermarkX;
            float y = WatermarkY;
            Rect box = new Rect(x, y, wmWidth, WmHeight);
            WmBox = box;
            Color previous = GUI.color;

            // Soft drop shadow (same pill, black, slightly larger).
            GUI.color = new Color(0f, 0f, 0f, 0.30f * opacity);
            UIThemeStyleRender.DrawNineSlice(
                new Rect(x - 1f, y + 0.5f, wmWidth + 2f, WmHeight + 2f), wmBackground, 10);

            // Liquid-glass backdrop: a live, blurred crop of the scene behind the
            // pill. When no capture is available yet (first frames / unsupported
            // render path) DrawWindow is a no-op and the solid pill below is used.
            if (WmGlassBlur != null)
                WmGlassBlur.DrawWindow(box, opacity);

            // Pill body. Over the glass it is drawn at reduced opacity so the
            // frosted scene shows through; on its own it stays fully opaque.
            bool glassOn = WmGlassBlur != null && WmGlassBlur.HasRecentCapture;
            GUI.color = new Color(1f, 1f, 1f, opacity * (glassOn ? 0.5f : 1f));
            UIThemeStyleRender.DrawNineSlice(box, wmBackground, 10);

            // Product mark: same high-resolution, rounded asset used by the menu header.
            Rect badge = new Rect(x + WmPadding, y + (WmHeight - WmBadgeSize) * 0.5f, WmBadgeSize, WmBadgeSize);
            Texture2D productIcon = ProductIconAsset.Get();
            GUI.color = new Color(1f, 1f, 1f, opacity);
            if (productIcon != null)
            {
                GUI.DrawTexture(badge, productIcon, ScaleMode.StretchToFill, true);
            }
            else
            {
                GUI.DrawTexture(badge, wmBadge, ScaleMode.StretchToFill, true);
                Color header = UIThemeStyleRender.TextHeader;
                wmBadgeStyle.normal.textColor = new Color(header.r, header.g, header.b, WmBadgeTextAlpha * opacity);
                GUI.color = Color.white;
                GUI.Label(badge, Loc.T("IW"), wmBadgeStyle);
            }

            // Brand name.
            GUI.color = Color.white;
            GUI.Label(
                new Rect(x + WmPadding + WmBadgeSize + WmTextGap, y, wmWidth - WmPadding - WmBadgeSize - WmTextGap, WmHeight),
                wmBrandRich,
                wmBrandStyle);

            GUI.color = previous;
        }

        // ============================================================
        // RESOURCES
        // ============================================================

        private static void WmEnsureResources()
        {
            UIThemeStyleRender.ThemePalette pal = UIThemeStyleRender.Palette;

            if (wmBackground == null)
            {
                Color fill = new Color(pal.WindowA.r, pal.WindowA.g, pal.WindowA.b, 0.72f);
                Color border = Color.Lerp(fill, pal.Keyline, 0.30f);
                border.a = 0.80f;

                wmBackground = UIThemeStyleRender.CreateRoundedTexture(24, 24, 8, fill, border);
            }

            if (wmBadge == null)
            {
                Color fill = new Color(pal.WindowB.r, pal.WindowB.g, pal.WindowB.b, 0.92f);
                Color border = new Color(pal.Accent.r, pal.Accent.g, pal.Accent.b, 0.55f);

                wmBadge = UIThemeStyleRender.CreateRoundedTexture(18, 18, 5, fill, border);
            }

            if (wmBadgeStyle == null)
            {
                wmBadgeStyle = new GUIStyle(GUI.skin.label)
                {
                    alignment = TextAnchor.MiddleCenter,
                    fontSize = 8,
                    fontStyle = FontStyle.Bold,
                    padding = new RectOffset(0, 0, 0, 0),
                    margin = new RectOffset(0, 0, 0, 0)
                };
                wmBadgeStyle.normal.textColor = Color.white;
            }

            if (wmBrandStyle == null)
            {
                wmBrandStyle = new GUIStyle(GUI.skin.label)
                {
                    alignment = TextAnchor.MiddleLeft,
                    fontSize = 10,
                    fontStyle = FontStyle.Bold,
                    richText = true,
                    wordWrap = false,
                    clipping = TextClipping.Overflow,
                    padding = new RectOffset(0, 0, 0, 0),
                    margin = new RectOffset(0, 0, 0, 0)
                };
                wmBrandStyle.normal.textColor = Color.white;

                // Fixed placeholder: "HH:mm:ss" is always eight characters wide.
                float textWidth = wmBrandStyle.CalcSize(
                    new GUIContent("INSIGHTWARE  ·  00:00:00")).x;
                wmWidth = Mathf.Ceil(WmPadding + WmBadgeSize + WmTextGap + textWidth + WmTextTail);
            }
        }

        // Two-colour gradient from the active palette, letter by letter,
        // with the alpha written into every colour tag (#RRGGBBAA).
        // Ends with a dim separator and the local computer clock (HH:mm) so
        // every machine displays its own time.
        private static void WmBuildBrandRich(float opacity)
        {
            const string brand = "INSIGHTWARE";
            UIThemeStyleRender.ThemePalette pal = UIThemeStyleRender.Palette;
            float alpha = Mathf.Clamp01(WmBrandAlpha * opacity);

            System.Text.StringBuilder sb = new System.Text.StringBuilder(brand.Length * 26 + 48);
            for (int i = 0; i < brand.Length; i++)
            {
                float t = brand.Length > 1 ? i / (float)(brand.Length - 1) : 0f;
                Color c = Color.Lerp(pal.AccentDim, pal.Accent, t);
                c.a = alpha;
                sb.Append("<color=#").Append(ColorUtility.ToHtmlStringRGBA(c)).Append('>')
                  .Append(brand[i]).Append("</color>");
            }

            // Dim separator.
            Color separator = pal.TextMuted;
            separator.a = alpha * 0.55f;
            sb.Append("<color=#").Append(ColorUtility.ToHtmlStringRGBA(separator)).Append('>')
              .Append("  ·  ").Append("</color>");

            // Local machine time with seconds; rebuilt by the caller every second.
            DateTime now = DateTime.Now;
            wmRichSecond = now.Hour * 3600 + now.Minute * 60 + now.Second;
            Color timeColor = pal.TextMuted;
            timeColor.a = alpha * 0.90f;
            sb.Append("<color=#").Append(ColorUtility.ToHtmlStringRGBA(timeColor)).Append('>')
              .Append(now.ToString("HH:mm:ss")).Append("</color>");

            wmBrandRich = sb.ToString();
            wmBrandRichAlpha = opacity;
        }

        // Called from CleanupOwnedUiTextures and on scheme changes.
        public static void WmReleaseResources()
        {
            if (wmBackground != null)
                UIThemeStyleRender.ForgetNineSliceTexture(wmBackground);

            WmDestroy(ref wmBackground);
            WmDestroy(ref wmBadge);

            wmBadgeStyle = null;
            wmBrandStyle = null;
            wmBrandRich = null;
            wmBrandRichAlpha = -1f;
            wmWidth = 0f;
        }

        private static void WmDestroy(ref Texture2D texture)
        {
            if (texture == null)
                return;

            if (Application.isPlaying)
                UnityEngine.Object.Destroy(texture);
            else
                UnityEngine.Object.DestroyImmediate(texture);

            texture = null;
        }
    }
}