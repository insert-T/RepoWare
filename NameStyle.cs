using Insightware;
using Insightware.Styles;
using RepoInsighware.Design;
using System;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;

namespace RepoInsighware
{
    // NAME STYLE: "Unlimited nick" toggle + colored nick (solid / gradient / rainbow).
    //
    // The color is plain TextMeshPro rich text (<color=#RRGGBB>), so it is part of the
    // name string itself and is sent through the same AddToStatsManagerRPC as the name.
    // Everything that draws playerName through a TMP text will show it (lobby list, etc.).
    //
    // Used from:
    //   - NameSpoofer.cs        -> ApplyNameSpoof: string name = BuildStyledName(rawName);
    //   - MainController.Lobby  -> DrawSpoofingTab: DrawNameStyleCard(rect) / GetNameStyleCardHeight();
    //
    // This file also hosts the small shared UI kit of the Spoofing tab
    // (segmented control, color editor on the menu's own slider style, preview box).
    public partial class MainController
    {
        // Normal mode: visible characters (tags do not count).
        private const int NameVisibleMaxNormal = 24;
        // Safety ceiling for the whole raw string (tags included), also in unlimited mode.
        // Photon strings are limited to ~32k bytes, this keeps the RPC small.
        private const int NameRawMaxHard = 1500;

        // Shared layout metrics of the Spoofing tab.
        private const float SpoofPad = 12f;          // card inner padding
        private const float SpoofHeaderH = 40f;      // card title + accent marker
        private const float SpoofRowH = 24f;         // toggle / field / button row
        private const float SpoofRowGap = 8f;
        private const float SpoofCardGap = 10f;
        private const float SpoofColorEditorH = 22f + 3f * 24f;   // title row + R/G/B sliders

        private static readonly Regex NameTagRegex = new Regex("<[^>]*>", RegexOptions.Compiled);

        private bool nameUnlimited;
        private int nameColorMode;   // 0 = off (text as typed), 1 = solid, 2 = gradient A->B, 3 = rainbow
        private bool nameBold;
        private Color nameColorA = new Color(1f, 0.55f, 0f, 1f);
        private Color nameColorB = new Color(1f, 0.9f, 0f, 1f);
        private GUIStyle namePreviewStyle;
        private GUIStyle spoofValueStyle;

        private static readonly string[] NameColorModeLabels = { "Off", "Solid", "Gradient", "Rainbow" };

        // ------------------------------------------------------------
        // Building the name string
        // ------------------------------------------------------------

        // Turns the typed text into the string that is actually sent.
        // Tags are never cut in half: the length limit counts visible characters only.
        private string BuildStyledName(string input)
        {
            string text = (input ?? "").Trim();
            int maxVisible = nameUnlimited ? int.MaxValue : NameVisibleMaxNormal;

            // This separate toggle colors the actual lobby nickname by embedding
            // a TMP rich-text tag in playerName. MenuPageLobby assigns playerName
            // directly to its TMP label, so all clients can render the same color.
            // It takes precedence over the optional solid/gradient/rainbow styling
            // while enabled; disabling it restores the regular Name Style behavior.
          

            // Off: keep whatever the user typed (including their own tags), just limit it safely.
            if (nameColorMode == 0)
                return TruncateVisible(text, maxVisible);

            // Color modes: the typed text is treated as plain text.
            string plain = TruncateVisible(NameTagRegex.Replace(text, ""), maxVisible);
            if (plain.Length == 0)
                return plain;

            string open = nameBold ? "<b>" : "";
            string close = nameBold ? "</b>" : "";

            if (nameColorMode == 1)
            {
                // Leave room for the color and optional bold tags so the final RPC
                // string remains within NameRawMaxHard.
                int wrapperLength = 15 + 8 + open.Length + close.Length;
                plain = TruncateRawPreservingSurrogates(plain, NameRawMaxHard - wrapperLength);
                return open + "<color=#" + Hex(nameColorA) + ">" + plain + "</color>" + close;
            }

            // Gradient / rainbow: one color per chunk of characters. The chunk grows
            // automatically for long names so the raw string stays under the ceiling.
            int chunk = 1;
            while (EstimateStyledLength(plain.Length, chunk) > NameRawMaxHard)
                chunk++;

            int chunks = CountStyledChunks(plain, chunk);
            StringBuilder sb = new StringBuilder(open);
            int pos = 0;
            int chunkIndex = 0;
            while (pos < plain.Length)
            {
                int len = Math.Min(chunk, plain.Length - pos);
                // Keep UTF-16 surrogate pairs (for example emoji) in the same color chunk.
                if (pos + len < plain.Length && len > 0 &&
                    char.IsHighSurrogate(plain[pos + len - 1]) && char.IsLowSurrogate(plain[pos + len]))
                    len++;

                float t = chunks <= 1 ? 0f : chunkIndex / (float)(chunks - 1);
                Color c = nameColorMode == 2
                    ? Color.Lerp(nameColorA, nameColorB, t)
                    : Color.HSVToRGB(t * 0.85f, 0.85f, 1f);

                sb.Append("<color=#").Append(Hex(c)).Append('>');
                sb.Append(plain, pos, len);
                sb.Append("</color>");
                pos += len;
                chunkIndex++;
            }
            sb.Append(close);
            return sb.ToString();
        }

        private static string Hex(Color c)
        {
            return ColorUtility.ToHtmlStringRGB(c);
        }

        // "<color=#RRGGBB>" (15) + "</color>" (8) per chunk, plus bold tags.
        private static int EstimateStyledLength(int plainLength, int chunk)
        {
            int chunks = (plainLength + chunk - 1) / chunk;
            return plainLength + chunks * 23 + 8;
        }

        private static int CountStyledChunks(string value, int chunkSize)
        {
            int count = 0;
            int pos = 0;
            while (pos < value.Length)
            {
                int len = Math.Min(chunkSize, value.Length - pos);
                if (pos + len < value.Length && len > 0 &&
                    char.IsHighSurrogate(value[pos + len - 1]) && char.IsLowSurrogate(value[pos + len]))
                    len++;
                pos += len;
                count++;
            }
            return count;
        }

        private static string TruncateRawPreservingSurrogates(string value, int maxRawLength)
        {
            if (string.IsNullOrEmpty(value) || maxRawLength <= 0)
                return "";
            if (value.Length <= maxRawLength)
                return value;

            int length = maxRawLength;
            if (length < value.Length && length > 0 &&
                char.IsHighSurrogate(value[length - 1]) && char.IsLowSurrogate(value[length]))
                length--;
            return value.Substring(0, length);
        }

        // Copies tags as they are and counts only visible characters.
        private static string TruncateVisible(string s, int maxVisible)
        {
            if (string.IsNullOrEmpty(s))
                return "";

            StringBuilder sb = new StringBuilder();
            int visible = 0;
            int i = 0;
            while (i < s.Length)
            {
                if (sb.Length >= NameRawMaxHard - 8)
                    break;

                if (s[i] == '<')
                {
                    int end = s.IndexOf('>', i);
                    if (end > i)
                    {
                        int tagLen = end - i + 1;
                        if (sb.Length + tagLen > NameRawMaxHard - 8)
                            break;
                        sb.Append(s, i, tagLen);
                        i = end + 1;
                        continue;
                    }
                }

                if (visible >= maxVisible)
                    break;

                if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
                {
                    sb.Append(s[i]).Append(s[i + 1]);
                    i += 2;
                }
                else
                {
                    sb.Append(s[i]);
                    i++;
                }
                visible++;
            }
            return sb.ToString();
        }

        // ------------------------------------------------------------
        // UI: NAME STYLE card
        // ------------------------------------------------------------

        public float GetNameStyleCardHeight()
        {
            return LayoutNameStyleCard(new Rect(0f, 0f, 100f, 0f), false);
        }

        private void DrawNameStyleCard(Rect card)
        {
            LayoutNameStyleCard(card, true);
        }

        // Single layout routine: with draw = false it only measures, so the card
        // height and the drawn content can never drift apart.
        private float LayoutNameStyleCard(Rect card, bool draw)
        {
            if (draw)
                DrawCard(card, "NAME STYLE");

            float x = card.x + SpoofPad;
            float w = card.width - SpoofPad * 2f;
            float y = card.y + SpoofHeaderH;

            // --- options row -------------------------------------------------
            if (draw)
            {
                float half = (w - SpoofRowGap) * 0.5f;
                DrawToggle(new Rect(x, y, half, SpoofRowH), "Unlimited nickname", ref nameUnlimited);
                DrawToggle(new Rect(x + half + SpoofRowGap, y, half, SpoofRowH), "Bold", ref nameBold);
            }
            y += SpoofRowH + SpoofRowGap + 2f;

            // --- color mode --------------------------------------------------
            if (draw)
            {
                DrawSpoofCaption(new Rect(x, y, w, 14f), "COLOR MODE");
            }
            y += 16f;

            if (draw)
                nameColorMode = DrawSegmented(new Rect(x, y, w, 26f), NameColorModeLabels, nameColorMode);
            y += 26f + SpoofRowGap + 2f;

            // --- mode specific area ------------------------------------------
            if (nameColorMode == 0)
            {
                if (draw)
                    DrawCardDescription(new Rect(x, y, w, 16f), "Text is sent exactly as typed (your own tags are kept).");
                y += 16f + SpoofRowGap;
            }
            else if (nameColorMode == 1)
            {
                if (draw)
                    nameColorA = DrawColorEditor(new Rect(x, y, w, SpoofColorEditorH), "Color", nameColorA);
                y += SpoofColorEditorH + SpoofRowGap;
            }
            else if (nameColorMode == 2)
            {
                if (draw)
                {
                    nameColorA = DrawColorEditor(new Rect(x, y, w, SpoofColorEditorH), "Start color", nameColorA);
                    DrawCardDivider(new Rect(x, y + SpoofColorEditorH + 4f, w, 1f));
                }
                y += SpoofColorEditorH + 9f;
                if (draw)
                    nameColorB = DrawColorEditor(new Rect(x, y, w, SpoofColorEditorH), "End color", nameColorB);
                y += SpoofColorEditorH + SpoofRowGap;

                if (draw)
                    DrawColorStrip(new Rect(x, y, w, 8f), 2);
                y += 8f + SpoofRowGap;
            }
            else
            {
                if (draw)
                {
                    DrawColorStrip(new Rect(x, y + 2f, w, 8f), 3);
                    DrawCardDescription(new Rect(x, y + 14f, w, 16f), "Hue is spread evenly across the characters of the name.");
                }
                y += 34f + SpoofRowGap;
            }
            // --- preview -----------------------------------------------------
            if (draw)
            {
                DrawSpoofCaption(new Rect(x, y, w, 14f), "PREVIEW");
            }
            y += 16f;

            if (draw)
            {
                string source = string.IsNullOrEmpty(nameSpoofInput) ? "Preview" : nameSpoofInput;
                string preview = BuildStyledName(source);
                int visibleLen = NameTagRegex.Replace(preview, "").Length;
                string counter = "Visible " + visibleLen + "   Raw " + preview.Length + " / " + NameRawMaxHard;
                DrawPreviewBox(new Rect(x, y, w, 30f), preview, counter);
            }
            y += 30f + SpoofRowGap + 2f;

            // --- apply -------------------------------------------------------
            if (draw)
            {
                if (DrawActionButton(new Rect(x, y, w, 28f), "Apply Style", UIThemeStyleRender.Accent))
                    ApplyNameSpoof(nameSpoofInput);
            }
            y += 28f + SpoofPad;

            return y - card.y;
        }

        // ------------------------------------------------------------
        // Shared UI kit of the Spoofing tab
        // ------------------------------------------------------------

        private void EnsureSpoofStyles()
        {
            if (namePreviewStyle == null)
            {
                namePreviewStyle = new GUIStyle(bodyStyle);
                namePreviewStyle.richText = true;
                namePreviewStyle.wordWrap = false;
                namePreviewStyle.clipping = TextClipping.Clip;
                namePreviewStyle.fontSize = 13;
                namePreviewStyle.alignment = TextAnchor.MiddleLeft;
            }

            if (spoofValueStyle == null)
            {
                spoofValueStyle = new GUIStyle(featureStatusStyle ?? bodyStyle);
                spoofValueStyle.alignment = TextAnchor.MiddleRight;
            }
        }

        // Small muted caps label above a group of controls.
        private void DrawSpoofCaption(Rect rect, string text)
        {
            GUI.Label(rect, Loc.T(text), featureStatusStyle ?? bodyStyle);
        }

        // "Label ........ [text field]" row.
        private string DrawLabeledField(Rect row, string label, string value)
        {
            const float labelW = 100f;
            GUI.Label(new Rect(row.x, row.y, labelW, row.height), Loc.T(label), bodyStyle);
            return DrawModernTextField(
                new Rect(row.x + labelW, row.y, row.width - labelW, row.height),
                value
            ) ?? "";
        }

        // Row of mutually exclusive segments. Returns the selected index.
        private int DrawSegmented(Rect rect, string[] labels, int selected)
        {
            Event e = Event.current;
            const float gap = 4f;
            int count = labels.Length;
            float segW = (rect.width - gap * (count - 1)) / count;
            int result = selected;
            Color accent = UIThemeStyleRender.Accent;

            for (int i = 0; i < count; i++)
            {
                Rect r = new Rect(rect.x + i * (segW + gap), rect.y, segW, rect.height);
                bool on = i == selected;
                bool hover = e != null && r.Contains(e.mousePosition);

                if (e != null && e.type == EventType.MouseDown && e.button == 0 && hover)
                {
                    e.Use();
                    result = i;
                }

                if (e == null || e.type != EventType.Repaint)
                    continue;

                float blend = Anim.HoverProgress(r, "seg", i, hover, Anim.KindButtonHover);
                Color previous = GUI.color;

                if (buttonBackground != null)
                {
                    GUI.color = new Color(1f, 1f, 1f, on ? 0.60f : 0.28f + 0.22f * blend);
                    GUI.DrawTexture(r, buttonBackground, ScaleMode.StretchToFill, true);
                }
                else
                {
                    GUI.color = new Color(1f, 1f, 1f, 0.06f + 0.05f * blend);
                    GUI.DrawTexture(r, Texture2D.whiteTexture, ScaleMode.StretchToFill, true);
                }

                if (on)
                {
                    GUI.color = new Color(accent.r, accent.g, accent.b, 0.16f);
                    GUI.DrawTexture(r, Texture2D.whiteTexture, ScaleMode.StretchToFill, true);
                    GUI.color = new Color(accent.r, accent.g, accent.b, 0.95f);
                    GUI.DrawTexture(new Rect(r.x, r.yMax - 2f, r.width, 2f), Texture2D.whiteTexture, ScaleMode.StretchToFill, true);
                }
                else if (blend > 0.01f)
                {
                    GUI.color = new Color(accent.r, accent.g, accent.b, 0.30f * blend);
                    GUI.DrawTexture(new Rect(r.x, r.yMax - 2f, r.width, 2f), Texture2D.whiteTexture, ScaleMode.StretchToFill, true);
                }

                GUI.color = on ? Color.white : new Color(1f, 1f, 1f, 0.60f + 0.35f * blend);
                GUI.Label(r, Loc.T(labels[i]), buttonStyle);
                GUI.color = previous;
            }

            return result;
        }

        // Color editor: title, hex code, swatch and three R/G/B sliders drawn with the
        // menu's own slider style (DrawSlider). Returns the input color untouched unless
        // a slider was actually moved, so callers can compare colors safely.
        private Color DrawColorEditor(Rect r, string title, Color c)
        {
            EnsureSpoofStyles();

            float r0 = c.r * 255f;
            float g0 = c.g * 255f;
            float b0 = c.b * 255f;
            float rr = r0, gg = g0, bb = b0;

            GUI.Label(new Rect(r.x, r.y, 140f, 18f), Loc.T(title), bodyStyle);

            Rect swatch = new Rect(r.xMax - 40f, r.y + 1f, 40f, 16f);
            Color previous = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, 0.18f);
            GUI.DrawTexture(new Rect(swatch.x - 1f, swatch.y - 1f, swatch.width + 2f, swatch.height + 2f), Texture2D.whiteTexture);
            GUI.color = new Color(c.r, c.g, c.b, 1f);
            GUI.DrawTexture(swatch, Texture2D.whiteTexture);
            GUI.color = previous;

            GUI.Label(new Rect(swatch.x - 76f, r.y, 70f, 18f), Loc.T("#") + Hex(c), spoofValueStyle);

            Rect inner = new Rect(r.x, r.y + 22f, r.width, 72f);
            DrawSlider(inner, 0f, "Red", ref rr, 0f, 255f, "0");
            DrawSlider(inner, 24f, "Green", ref gg, 0f, 255f, "0");
            DrawSlider(inner, 48f, "Blue", ref bb, 0f, 255f, "0");

            if (rr == r0 && gg == g0 && bb == b0)
                return c;

            return new Color(
                Mathf.Clamp01(rr / 255f),
                Mathf.Clamp01(gg / 255f),
                Mathf.Clamp01(bb / 255f),
                1f
            );
        }

        // Thin gradient bar: kind 2 = A->B, kind 3 = rainbow.
        private void DrawColorStrip(Rect r, int kind)
        {
            Event e = Event.current;
            if (e == null || e.type != EventType.Repaint)
                return;

            const int slices = 48;
            float sw = r.width / slices;
            Color previous = GUI.color;
            for (int i = 0; i < slices; i++)
            {
                float t = i / (float)(slices - 1);
                GUI.color = kind == 2
                    ? Color.Lerp(nameColorA, nameColorB, t)
                    : Color.HSVToRGB(t * 0.85f, 0.85f, 1f);
                GUI.DrawTexture(new Rect(r.x + i * sw, r.y, sw + 0.6f, r.height), Texture2D.whiteTexture);
            }
            GUI.color = previous;
        }

        // Dark inset box with the rich-text preview on the left and a counter on the right.
        private void DrawPreviewBox(Rect r, string richText, string counter)
        {
            EnsureSpoofStyles();

            Color previous = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, 0.30f);
            GUI.DrawTexture(r, Texture2D.whiteTexture);
            GUI.color = new Color(1f, 1f, 1f, 0.07f);
            GUI.DrawTexture(new Rect(r.x, r.y, r.width, 1f), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(r.x, r.yMax - 1f, r.width, 1f), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(r.x, r.y, 1f, r.height), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(r.xMax - 1f, r.y, 1f, r.height), Texture2D.whiteTexture);
            GUI.color = previous;

            float counterW = 150f;
            GUI.Label(new Rect(r.x + 10f, r.y, r.width - counterW - 20f, r.height), richText, namePreviewStyle);
            GUI.Label(new Rect(r.xMax - counterW - 8f, r.y, counterW, r.height), counter, spoofValueStyle);
        }
    }
}
