// MenuBrand.cs  —  partial class extension for MainController
//
// Adds a brand label directly under the version text of the game's main menu.
//
// Performance notes (the whole point of this file):
//   * Does nothing outside the main menu.
//   * The version text is searched for a few times per second, only until it is
//     found (hard-capped), never every frame.
//   * The label's colour comes from the active colour scheme (see
//     UIThemeStyleRender.Palette) and is written once per label and again only
//     when the scheme changes — there is no per-frame string work or mesh rebuild.

using System.Text;
using System.Text.RegularExpressions;
using Insightware.Styles;
using TMPro;
using UnityEngine;

namespace RepoInsighware
{
    public partial class MainController
    {
        // ============================================================
        // SETTINGS
        // ============================================================

        private const string MenuBrandLabelText = "Insightware";
        private const float MenuBrandScanInterval = 0.5f;   // seconds between version-text searches
        private const int MenuBrandMaxScans = 40;           // ~20 s, then stop searching

        // ---- POSITION: change these two numbers to move the text ----------------
        // Offsets are in UI pixels and are added on top of the automatic
        // "one line below the version text" position.
        private const float MenuBrandOffsetY = 36f;   // bigger = higher, negative = lower
        private const float MenuBrandOffsetX = 0f;   // bigger = more to the right
        // --------------------------------------------------------------------------

        // ============================================================
        // STATE
        // ============================================================

        private TextMeshProUGUI menuBrandLabel;
        private GameObject menuBrandObject;
        private bool menuBrandOwnsObject;
        private bool menuBrandHadLabel;
        private bool menuBrandWasInMainMenu;
        private bool menuBrandMissLogged;
        private int menuBrandScanCount;
        private float menuBrandScanTimer;
        private int menuBrandThemeVersion = -1;

        private static readonly StringBuilder MenuBrandBuilder = new StringBuilder(256);
        private const string MenuBrandHex = "0123456789ABCDEF";

        // "v0.3.2", "Version 0.3.2", "R.E.P.O. v0.3.2" ... (digits separated by dots)
        private static readonly Regex MenuBrandVersionRegex =
            new Regex(@"(^|\s)(v|ver\.?|version:?)?\s*\d+(\.\d+){1,3}", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // ============================================================
        // TICK  (called once per frame from Update)
        // ============================================================

        private void MenuBrandTick()
        {
            bool inMainMenu = false;
            try { inMainMenu = SemiFunc.IsMainMenu(); } catch { }

            if (!inMainMenu)
            {
                if (menuBrandWasInMainMenu)
                {
                    // Left the main menu: the scene objects are gone, start fresh next time.
                    menuBrandLabel = null;
                    menuBrandHadLabel = false;
                    menuBrandMissLogged = false;
                    menuBrandScanCount = 0;
                    menuBrandScanTimer = 0f;
                    menuBrandWasInMainMenu = false;
                }
                return;
            }
            menuBrandWasInMainMenu = true;

            // Unity's overloaded == also reports destroyed objects as null.
            if (menuBrandLabel == null)
            {
                if (menuBrandHadLabel)
                {
                    // The page was rebuilt (e.g. back from Settings) - search again.
                    menuBrandHadLabel = false;
                    menuBrandScanCount = 0;
                    menuBrandScanTimer = 0f;
                }

                if (menuBrandScanCount >= MenuBrandMaxScans)
                    return;

                menuBrandScanTimer -= Time.unscaledDeltaTime;
                if (menuBrandScanTimer > 0f)
                    return;
                menuBrandScanTimer = MenuBrandScanInterval;
                menuBrandScanCount++;

                TextMeshProUGUI version = MenuBrandFindVersionText();
                if (version != null)
                {
                    MenuBrandCreateLabel(version);
                    return;
                }

                if (menuBrandScanCount >= MenuBrandMaxScans && !menuBrandMissLogged)
                {
                    menuBrandMissLogged = true;
                    MenuBrandLogCandidates();
                }
                return;
            }

            if (!menuBrandLabel.gameObject.activeInHierarchy)
                return;

            // Static colour, taken from the active scheme; refreshed only on a scheme change.
            if (menuBrandThemeVersion != UIThemeStyleRender.ThemeVersion)
                MenuBrandApplyColor();
        }

        // ============================================================
        // FIND THE VERSION TEXT
        // ============================================================

        private TextMeshProUGUI MenuBrandFindVersionText()
        {
            TextMeshProUGUI[] all = UnityEngine.Object.FindObjectsOfType<TextMeshProUGUI>();
            TextMeshProUGUI byName = null;
            TextMeshProUGUI byText = null;

            for (int i = 0; i < all.Length; i++)
            {
                TextMeshProUGUI t = all[i];
                if (t == null || t == menuBrandLabel) continue;
                if (t.gameObject.name == "InsightwareBrand") continue;

                string txt = t.text;
                if (string.IsNullOrEmpty(txt) || txt.Length > 48) continue;

                if (byName == null &&
                    t.gameObject.name.IndexOf("version", System.StringComparison.OrdinalIgnoreCase) >= 0 &&
                    MenuBrandVersionRegex.IsMatch(txt))
                {
                    byName = t;
                    break;
                }

                if (byText == null && MenuBrandVersionRegex.IsMatch(txt))
                    byText = t;
            }

            return byName != null ? byName : byText;
        }

        private void MenuBrandLogCandidates()
        {
            try
            {
                TextMeshProUGUI[] all = UnityEngine.Object.FindObjectsOfType<TextMeshProUGUI>();
                StringBuilder sb = new StringBuilder();
                sb.Append("[MenuBrand] Version text not found in the main menu. Active TMP texts: ");
                int shown = 0;
                for (int i = 0; i < all.Length && shown < 25; i++)
                {
                    TextMeshProUGUI t = all[i];
                    if (t == null || string.IsNullOrEmpty(t.text)) continue;
                    string s = t.text.Length > 24 ? t.text.Substring(0, 24) : t.text;
                    sb.Append("\n  ").Append(t.gameObject.name).Append(" = \"").Append(s.Replace("\n", " ")).Append('"');
                    shown++;
                }
                Debug.LogWarning(sb.ToString());
            }
            catch { }
        }

        // ============================================================
        // CREATE THE LABEL
        // ============================================================

        private void MenuBrandCreateLabel(TextMeshProUGUI version)
        {
            try
            {
                // Reuse an existing label if the controller was recreated while the
                // main-menu scene remained loaded. Without this guard each controller
                // lifetime leaves another TMP object attached to the menu canvas.
                Transform existing = version.transform.parent != null
                    ? version.transform.parent.Find("InsightwareBrand")
                    : null;
                if (existing != null)
                {
                    TextMeshProUGUI existingLabel = existing.GetComponent<TextMeshProUGUI>();
                    if (existingLabel != null)
                    {
                        menuBrandObject = existing.gameObject;
                        menuBrandLabel = existingLabel;
                        menuBrandOwnsObject = true;
                        menuBrandHadLabel = true;
                        menuBrandThemeVersion = -1;
                        MenuBrandApplyColor();
                        return;
                    }
                }

                RectTransform vr = version.rectTransform;

                GameObject go = new GameObject("InsightwareBrand", typeof(RectTransform));
                go.layer = version.gameObject.layer;
                go.transform.SetParent(vr.parent, false);

                RectTransform rt = (RectTransform)go.transform;
                rt.anchorMin = vr.anchorMin;
                rt.anchorMax = vr.anchorMax;
                rt.pivot = vr.pivot;
                rt.sizeDelta = vr.sizeDelta;
                rt.localScale = vr.localScale;
                rt.localRotation = vr.localRotation;

                // One text line below the version text.
                float lineH = Mathf.Max(vr.rect.height, version.fontSize * 1.15f);
                rt.anchoredPosition = vr.anchoredPosition + new Vector2(MenuBrandOffsetX, -lineH + MenuBrandOffsetY);

                TextMeshProUGUI label = go.AddComponent<TextMeshProUGUI>();
                label.font = version.font;
                label.fontSharedMaterial = version.fontSharedMaterial;
                label.fontSize = version.fontSize;
                label.fontStyle = version.fontStyle | FontStyles.Bold;
                label.alignment = version.alignment;
                label.enableWordWrapping = false;
                label.overflowMode = TextOverflowModes.Overflow;
                label.richText = true;
                label.raycastTarget = false;
                label.color = Color.white;
                label.text = MenuBrandLabelText;

                menuBrandObject = go;
                menuBrandLabel = label;
                menuBrandOwnsObject = true;
                menuBrandHadLabel = true;
                menuBrandThemeVersion = -1;
                MenuBrandApplyColor();
            }
            catch (System.Exception ex)
            {
                menuBrandLabel = null;
                menuBrandScanCount = MenuBrandMaxScans; // do not retry a failing setup every 0.5 s
                Debug.LogWarning("[MenuBrand] Could not create label: " + ex.Message);
            }
        }

        // ============================================================
        // COLOUR  (static two-colour gradient taken from the active palette;
        // the same look as the in-game watermark's brand text. Rebuilt only
        // when the colour scheme changes, never per frame.)
        // ============================================================

        private void MenuBrandRelease()
        {
            if (menuBrandOwnsObject && menuBrandObject != null)
            {
                if (Application.isPlaying)
                    Destroy(menuBrandObject);
                else
                    DestroyImmediate(menuBrandObject);
            }

            menuBrandObject = null;
            menuBrandLabel = null;
            menuBrandOwnsObject = false;
            menuBrandHadLabel = false;
        }

        private void MenuBrandApplyColor()
        {
            if (menuBrandLabel == null)
                return;

            UIThemeStyleRender.ThemePalette pal = UIThemeStyleRender.Palette;
            menuBrandThemeVersion = UIThemeStyleRender.ThemeVersion;

            StringBuilder sb = MenuBrandBuilder;
            sb.Length = 0;

            int len = MenuBrandLabelText.Length;
            for (int i = 0; i < len; i++)
            {
                float t = len > 1 ? i / (float)(len - 1) : 0f;
                Color32 c = Color.Lerp(pal.BrandFrom, pal.BrandTo, t);

                sb.Append("<color=#");
                sb.Append(MenuBrandHex[c.r >> 4]).Append(MenuBrandHex[c.r & 15]);
                sb.Append(MenuBrandHex[c.g >> 4]).Append(MenuBrandHex[c.g & 15]);
                sb.Append(MenuBrandHex[c.b >> 4]).Append(MenuBrandHex[c.b & 15]);
                sb.Append('>');
                sb.Append(MenuBrandLabelText[i]);
                sb.Append("</color>");
            }

            menuBrandLabel.SetText(sb);
        }
    }
}