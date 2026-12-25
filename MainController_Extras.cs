using Insightware;
using RepoInsighware.Design;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;
using Insightware.Styles;

namespace RepoInsighware
{
    // ================================================================
    // MainController.Extras.cs
    //   1) Rebindable hotkeys (menu / noclip / manual tumble) + "press a key" widget
    //   2) UiToast notifications (hooked onto featureStatus, so every existing status message becomes a toast)
    //   3) Favorites tab (pin toggles with the diamond icon)
    //   4) Small UI config file that stores all of the above
    // ================================================================
    public partial class MainController
    {
        // ------------------------------------------------------------
        // 1) KEYBINDS
        // ------------------------------------------------------------

        private KeyCode bindMenuKey = KeyCode.Insert;
        private KeyCode bindNoclipKey = KeyCode.F2;

        // static: ManualTumbleKey (used from other partial files) is a static property now.
        private static KeyCode bindTumbleKey = KeyCode.G;
        private static bool keybindCapturing;

        private int keybindListeningId = -1; // 0 = menu, 1 = noclip, 2 = tumble

        private const int BindMenu = 0;
        private const int BindNoclip = 1;
        private const int BindTumble = 2;
        private const int BindThirdPerson = 3;
        private const int BindFreeCamera = 4;

        private KeyCode bindThirdPersonKey = KeyCode.F3;
        private KeyCode bindFreeCameraKey = KeyCode.F4;

        private static string KeyName(KeyCode k)
        {
            if (k == KeyCode.None)
                return "None";

            string s = k.ToString();

            if (s.StartsWith("Alpha", StringComparison.Ordinal))
                return s.Substring(5);

            if (s.StartsWith("Keypad", StringComparison.Ordinal))
                return "Num " + s.Substring(6);

            switch (k)
            {
                case KeyCode.LeftControl: return "L-Ctrl";
                case KeyCode.RightControl: return "R-Ctrl";
                case KeyCode.LeftShift: return "L-Shift";
                case KeyCode.RightShift: return "R-Shift";
                case KeyCode.LeftAlt: return "L-Alt";
                case KeyCode.RightAlt: return "R-Alt";
                case KeyCode.BackQuote: return "`";
                case KeyCode.Return: return "Enter";
            }

            return s;
        }

        private string BindOwner(KeyCode k, int exceptId)
        {
            if (k == KeyCode.None)
                return null;

            if (exceptId != BindMenu && k == bindMenuKey) return "Menu";
            if (exceptId != BindNoclip && k == bindNoclipKey) return "Noclip";
            if (exceptId != BindTumble && k == bindTumbleKey) return "Manual Tumble";
            if (exceptId != BindThirdPerson && k == bindThirdPersonKey) return "Third Person";
            if (exceptId != BindFreeCamera && k == bindFreeCameraKey) return "Free Camera";
            return null;
        }

        private static bool IsTypingKey(KeyCode k)
        {
            return (k >= KeyCode.A && k <= KeyCode.Z) ||
                   (k >= KeyCode.Alpha0 && k <= KeyCode.Alpha9) ||
                   (k >= KeyCode.Keypad0 && k <= KeyCode.Keypad9) ||
                   k == KeyCode.Space || k == KeyCode.Minus || k == KeyCode.Equals ||
                   k == KeyCode.Comma || k == KeyCode.Period || k == KeyCode.Slash;
        }

        // False while a key is being captured, and for letter/digit binds while a text field in the
        // menu has keyboard focus (so typing a name does not toggle noclip or hide the menu).
        private bool HotkeyAllowed(KeyCode k)
        {
            if (k == KeyCode.None || keybindCapturing)
                return false;

            if (showMenu && GUIUtility.keyboardControl != 0 && IsTypingKey(k))
                return false;

            return true;
        }

        private void StopKeybindCapture()
        {
            keybindListeningId = -1;
            keybindCapturing = false;
        }

        private void ApplyBind(int id, KeyCode value)
        {
            if (id == BindMenu) bindMenuKey = value;
            else if (id == BindNoclip) bindNoclipKey = value;
            else if (id == BindTumble) bindTumbleKey = value;
            else if (id == BindThirdPerson) bindThirdPersonKey = value;
            else if (id == BindFreeCamera) bindFreeCameraKey = value;

            UpdateNoclipLabel();
            MarkUiCfgDirty();
        }

        private KeyCode GetBind(int id)
        {
            if (id == BindMenu) return bindMenuKey;
            if (id == BindNoclip) return bindNoclipKey;
            if (id == BindThirdPerson) return bindThirdPersonKey;
            if (id == BindFreeCamera) return bindFreeCameraKey;
            return bindTumbleKey;
        }

        // One row: [label ............ [ key button ] [Reset]]
        private void DrawKeybindRow(Rect row, int id, string label, KeyCode defaultKey, bool allowNone)
        {
            bool listening = keybindListeningId == id;

            GUI.Label(
                new Rect(row.x, row.y, Mathf.Max(40f, row.width - 196f), row.height),
                Loc.T(label),
                bodyStyle);

            Rect keyRect = new Rect(row.xMax - 190f, row.y, 128f, row.height);
            Rect resetRect = new Rect(row.xMax - 56f, row.y, 56f, row.height);

            string text = listening ? "Press a key..." : KeyName(GetBind(id));

            if (DrawActionButton(
                keyRect,
                text,
                listening ? UIThemeStyleRender.Accent : UIThemeStyleRender.TextMuted))
            {
                if (listening)
                {
                    StopKeybindCapture();
                }
                else
                {
                    keybindListeningId = id;
                    keybindCapturing = true;
                }
            }

            if (DrawActionButton(resetRect, "Reset", UIThemeStyleRender.TextMuted))
            {
                string owner = BindOwner(defaultKey, id);
                if (owner != null)
                {
                    featureStatus = "Default key " + KeyName(defaultKey) + " is used by " + owner + ".";
                }
                else
                {
                    ApplyBind(id, defaultKey);
                    featureStatus = label + " reset to " + KeyName(defaultKey) + ".";
                }

                StopKeybindCapture();
            }

            if (!listening)
                return;

            Event e = Event.current;
            if (e == null || e.type != EventType.KeyDown || e.keyCode == KeyCode.None)
                return;

            e.Use();
            KeyCode k = e.keyCode;

            if (k == KeyCode.Escape)
            {
                StopKeybindCapture();
                featureStatus = "Key binding cancelled.";
                return;
            }

            if (k == KeyCode.Backspace || k == KeyCode.Delete)
            {
                if (allowNone)
                {
                    ApplyBind(id, KeyCode.None);
                    featureStatus = label + " unbound.";
                }
                else
                {
                    featureStatus = "The menu key cannot be unbound.";
                }

                StopKeybindCapture();
                return;
            }

            string used = BindOwner(k, id);
            if (used != null)
            {
                featureStatus = KeyName(k) + " is already used by " + used + ".";
                StopKeybindCapture();
                return;
            }

            ApplyBind(id, k);
            featureStatus = label + " set to " + KeyName(k) + ".";
            StopKeybindCapture();
        }

        // ------------------------------------------------------------
        // 2) TOASTS
        // ------------------------------------------------------------

        private const int ToastInfo = 0;
        private const int ToastOn = 1;
        private const int ToastOff = 2;
        private const int ToastWarn = 3;

        private struct UiToast
        {
            public string Text;
            public float Born;
            public float Life;
            public int Kind;
            public int Count;
        }

        private readonly List<UiToast> toasts = new List<UiToast>();
        private GUIStyle toastStyle;
        private float toastRateStart;
        private int toastRateCount;

        private bool toastsEnabled = true;
        private float toastDuration = 3.2f;
        private int toastMax = 5;
        private int toastCorner = 1; // 0 = top-left, 1 = top-right, 2 = bottom-left, 3 = bottom-right

        // featureStatus is a property: every existing "featureStatus = ..." now also raises a toast.
        private string featureStatusValue = "Ready.";

        private string featureStatus
        {
            get { return featureStatusValue; }
            set
            {
                featureStatusValue = value;
                OnFeatureStatusChanged(value);
            }
        }

        private void OnFeatureStatusChanged(string text)
        {
            if (string.IsNullOrEmpty(text) || text == "Ready.")
                return;

            try
            {
                PushToast(text, ClassifyToast(text));
            }
            catch (Exception)
            {
                // Time.* can throw when a status is set off the main thread; the status bar still works.
            }
        }

        private static int ClassifyToast(string s)
        {
            string l = s.ToLowerInvariant();

            if (l.Contains("not found") || l.Contains("failed") || l.Contains("invalid") ||
                l.Contains("only for") || l.Contains("only in") || l.Contains("available only") ||
                l.Contains("not ready") || l.Contains("cannot") || l.Contains("already used") ||
                l.Contains("is used by"))
                return ToastWarn;

            if (l.Contains(" enabled"))
                return ToastOn;

            if (l.Contains(" disabled") || l.Contains("unbound") || l.Contains("unpinned"))
                return ToastOff;

            return ToastInfo;
        }

        private void PushToast(string text, int kind)
        {
            if (!toastsEnabled || string.IsNullOrEmpty(text))
                return;

            float now = Time.unscaledTime;

            // Same message as the newest toast that is still alive -> just refresh it (x2, x3 ...).
            if (toasts.Count > 0)
            {
                UiToast last = toasts[toasts.Count - 1];
                if (last.Text == text && now - last.Born < last.Life)
                {
                    last.Born = now;
                    last.Count++;
                    toasts[toasts.Count - 1] = last;
                    return;
                }
            }

            // Safety net against a status that is rewritten every frame by some other code path.
            if (now - toastRateStart > 1f)
            {
                toastRateStart = now;
                toastRateCount = 0;
            }

            if (++toastRateCount > 8)
                return;

            UiToast t = new UiToast();
            t.Text = text;
            t.Born = now;
            t.Life = Mathf.Clamp(toastDuration, 1f, 10f);
            t.Kind = kind;
            t.Count = 1;
            toasts.Add(t);

            int max = Mathf.Clamp(toastMax, 1, 8);
            while (toasts.Count > max)
                toasts.RemoveAt(0);
        }

        // ============================================================
        // C5 EDGE TONGUE TOASTS
        // Glass tongues slide out of the screen wall with a droplet
        // overshoot landing, glow their status dot and drain a thin
        // life line back into the wall on expiry. Colours come from
        // the active theme; nothing is hard-coded per scheme.
        // ============================================================

        private static Texture2D toastTongueRightTex;
        private static Texture2D toastTongueLeftTex;
        private static Texture2D toastSheenTex;
        private GUIStyle toastTongueRightStyle;
        private GUIStyle toastTongueLeftStyle;

        private static Color ToastKindColor(int kind)
        {
            switch (kind)
            {
                case ToastOff: return UIThemeStyleRender.TextMuted;
                case ToastWarn: return new Color(0.91f, 0.71f, 0.36f, 1f);
            }

            return UIThemeStyleRender.Accent;
        }

        // White alpha plate: rounded on the outer side, square against the
        // wall it slides out of. Built as a rounded rect whose far edge is
        // pushed beyond the canvas, so the visible part clips square there.
        private static Texture2D TongueTexture(bool flushRight)
        {
            const int w = 56;
            const int h = 32;
            const int ss = 4;
            const float rad = 13f;

            int resW = w * ss;
            int resH = h * ss;
            Color[] px = new Color[resW * resH];

            for (int yy = 0; yy < resH; yy++)
            {
                for (int xx = 0; xx < resW; xx++)
                {
                    float x = (xx + 0.5f) / ss;
                    float y = (yy + 0.5f) / ss;

                    float minX = flushRight ? 0.5f : -rad - 0.5f;
                    float maxX = flushRight ? w + rad - 0.5f : w - 0.5f;
                    float qx = Mathf.Clamp(x, minX + rad, maxX - rad);
                    float qy = Mathf.Clamp(y, 0.5f + rad, h - 0.5f - rad);
                    float dx = x - qx;
                    float dy = y - qy;
                    float d = Mathf.Sqrt(dx * dx + dy * dy) - rad;

                    px[yy * resW + xx] = new Color(1f, 1f, 1f, Mathf.Clamp01(1f - d));
                }
            }

            // Box-downsample the supersampled grid for a clean hairline AA.
            Color[] down = new Color[w * h];
            for (int yy = 0; yy < h; yy++)
            {
                for (int xx = 0; xx < w; xx++)
                {
                    float a = 0f;
                    for (int sy = 0; sy < ss; sy++)
                        for (int sx = 0; sx < ss; sx++)
                            a += px[(yy * ss + sy) * resW + (xx * ss + sx)].a;
                    down[yy * w + xx] = new Color(1f, 1f, 1f, a / (ss * ss));
                }
            }

            Texture2D tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            tex.SetPixels(down);
            tex.Apply();
            return tex;
        }

        // Vertical white ramp for the inner top sheen of the glass.
        private static Texture2D SheenTexture()
        {
            const int w = 4;
            const int h = 32;
            Color[] px = new Color[w * h];
            for (int yy = 0; yy < h; yy++)
            {
                float t = yy / (h - 1);
                float a = Mathf.Pow(1f - t, 1.6f);
                for (int xx = 0; xx < w; xx++)
                    px[yy * w + xx] = new Color(1f, 1f, 1f, a);
            }

            Texture2D tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            tex.SetPixels(px);
            tex.Apply();
            return tex;
        }

        private void EnsureTongueStyles()
        {
            if (toastTongueRightStyle == null)
            {
                toastTongueRightTex = TongueTexture(true);
                toastTongueRightStyle = new GUIStyle
                {
                    border = new RectOffset(18, 4, 14, 14)
                };
                toastTongueRightStyle.normal.background = toastTongueRightTex;
            }
            if (toastTongueLeftStyle == null)
            {
                toastTongueLeftTex = TongueTexture(false);
                toastTongueLeftStyle = new GUIStyle
                {
                    border = new RectOffset(4, 18, 14, 14)
                };
                toastTongueLeftStyle.normal.background = toastTongueLeftTex;
            }
            if (toastSheenTex == null)
                toastSheenTex = SheenTexture();
        }

        private void DrawToasts()
        {
            Event ev = Event.current;
            if (ev == null || ev.type != EventType.Repaint || toasts.Count == 0)
                return;

            if (bodyStyle == null)
                EnsureStyles();

            if (bodyStyle == null)
                return;

            if (toastStyle == null)
            {
                toastStyle = new GUIStyle(bodyStyle);
                toastStyle.wordWrap = true;
                toastStyle.alignment = TextAnchor.MiddleLeft;
                toastStyle.clipping = TextClipping.Overflow;
                toastStyle.normal.textColor = Color.white;
            }

            EnsureTongueStyles();

            float now = Time.unscaledTime;
            const float margin = 16f;
            const float gap = 8f;
            const float maxW = 340f;
            const float minW = 170f;
            const float padL = 24f;   // dot + breathing room on the text side
            const float padR = 18f;   // wall-side padding
            const float inDur = 0.5f;
            const float outDur = 0.32f;

            bool top = toastCorner < 2;
            bool right = (toastCorner & 1) == 1;
            float cursor = top ? margin : Screen.height - margin;

            Color previous = GUI.color;

            for (int i = toasts.Count - 1; i >= 0; i--)
            {
                UiToast t = toasts[i];
                float age = now - t.Born;
                if (age >= t.Life)
                    continue;

                string text = t.Count > 1 ? Loc.T(t.Text) + "  x" + t.Count : Loc.T(t.Text);
                GUIContent content = new GUIContent(text);
                float w = Mathf.Clamp(toastStyle.CalcSize(content).x + padL + padR, minW, maxW);
                float th = Mathf.Max(36f, toastStyle.CalcHeight(content, w - padL - padR) + 17f);

                // Droplet motion: flies out of the wall with a soft overshoot
                // landing, then retracts back with an ease-in on expiry.
                float inT = Mathf.Clamp01(age / inDur);
                float land = Anim.EaseOutBack(inT, 0.7f);
                float outT = Mathf.Clamp01((t.Life - age) / outDur);
                float travel = (1f - land) + Mathf.Pow(1f - outT, 3f);
                float a = Mathf.Min(Mathf.Clamp01(age / 0.15f), outT);

                if (a <= 0.01f)
                    continue;

                float x = right ? Screen.width - w + travel * w : -travel * w;
                float y = top ? cursor : cursor - th;
                Rect r = new Rect(x, y, w, th);

                Color panel = UIThemeStyleRender.Palette.PanelA;
                Color status = ToastKindColor(t.Kind);

                // Glass body: themed panel, a touch denser for HUD readability.
                GUI.color = new Color(panel.r, panel.g, panel.b, Mathf.Clamp01(panel.a + 0.06f) * a);
                if (right)
                    toastTongueRightStyle.Draw(r, GUIContent.none, false, false, false, false);
                else
                    toastTongueLeftStyle.Draw(r, GUIContent.none, false, false, false, false);

                // The window's glass language: specular top edge + bottom hairline.
                GUI.color = new Color(1f, 1f, 1f, 0.24f * a);
                GUI.DrawTexture(new Rect(r.x + 14f, r.y + 1.5f, r.width - 32f, 1.2f),
                    Texture2D.whiteTexture, ScaleMode.StretchToFill, true);
                GUI.color = new Color(1f, 1f, 1f, 0.06f * a);
                GUI.DrawTexture(new Rect(r.x + 14f, r.yMax - 2.5f, r.width - 32f, 1f),
                    Texture2D.whiteTexture, ScaleMode.StretchToFill, true);

                // Inner sheen fading downwards, like the window's top light.
                GUI.color = new Color(1f, 1f, 1f, 0.09f * a);
                GUI.DrawTexture(new Rect(r.x + 2f, r.y + 2f, r.width - 4f, Mathf.Max(8f, r.height * 0.42f)),
                    toastSheenTex, ScaleMode.StretchToFill, true);

                // Status dot: glow halo + soft core (reuses the crown glow texture).
                float dotCx = r.x + 15f;
                float dotCy = r.center.y - 1f;
                GUI.color = new Color(status.r, status.g, status.b, 0.42f * a);
                GUI.DrawTexture(new Rect(dotCx - 11f, dotCy - 11f, 22f, 22f),
                    HostBadgeGlowTexture(), ScaleMode.StretchToFill, true);
                GUI.color = new Color(status.r, status.g, status.b, 0.9f * a);
                GUI.DrawTexture(new Rect(dotCx - 5f, dotCy - 5f, 10f, 10f),
                    HostBadgeGlowTexture(), ScaleMode.StretchToFill, true);
                GUI.color = new Color(status.r, status.g, status.b, a);
                GUI.DrawTexture(new Rect(dotCx - 3.25f, dotCy - 3.25f, 6.5f, 6.5f),
                    HostBadgeGlowTexture(), ScaleMode.StretchToFill, true);

                // Text.
                Color tc = UIThemeStyleRender.TextHeader;
                GUI.color = new Color(tc.r, tc.g, tc.b, a);
                GUI.Label(new Rect(r.x + padL, r.y + 3f, w - padL - padR, th - 9f), content, toastStyle);

                // Life line draining into the wall.
                float remain = Mathf.Clamp01(1f - age / Mathf.Max(t.Life, 0.01f));
                float lineW = (w - padL - padR) * remain;
                if (lineW > 1f)
                {
                    GUI.color = new Color(status.r, status.g, status.b, 0.85f * a);
                    Rect line = right
                        ? new Rect(r.xMax - 14f - lineW, r.yMax - 5.5f, lineW, 1.6f)
                        : new Rect(r.x + 14f, r.yMax - 5.5f, lineW, 1.6f);
                    GUI.DrawTexture(line, Texture2D.whiteTexture, ScaleMode.StretchToFill, true);
                }

                cursor += top ? th + gap : -(th + gap);
            }

            GUI.color = previous;

            toasts.RemoveAll(delegate (UiToast t) { return now - t.Born >= t.Life; });
        }

        // ------------------------------------------------------------
        // 3) FAVORITES
        // ------------------------------------------------------------

        private const int TAB_FAVORITES = 16;

        private sealed class FavDef
        {
            public string Key;
            public string Label;
            public Func<bool> Get;
            public Action<bool> Set;
        }

        private List<FavDef> favDefs;
        private FavDef noclipFav;
        private readonly List<string> favOrder = new List<string>();

        private void AddFav(string key, string label, Func<bool> get, Action<bool> set)
        {
            FavDef d = new FavDef();
            d.Key = key;
            d.Label = label;
            d.Get = get;
            d.Set = set;
            favDefs.Add(d);
        }

        // Labels must match the DrawToggle labels used in the tabs - the pin icon is matched by label.
        private void EnsureFavDefs()
        {
            if (favDefs != null)
                return;

            favDefs = new List<FavDef>();

            AddFav("immortality", "Immortality", () => invincible, v => invincible = v);
            AddFav("infstamina", "Infinite Stamina", () => infiniteStamina, v => infiniteStamina = v);
            AddFav("nofalldmg", "No Fall Damage", () => noFallDamage, v => noFallDamage = v);
            AddFav("notumble", "No Tumble", () => noTumble, v => noTumble = v);
            AddFav("highstrength", "High Strength", () => highStrength, v => highStrength = v);
            AddFav("unlimrange", "Unlimited Range", () => unlimitedGrabDistance, v => unlimitedGrabDistance = v);
            AddFav("nooverload", "No Overload", () => noOverload, v => noOverload = v);
            AddFav("maxbattery", "Max Battery", () => maxWeaponBattery, v => maxWeaponBattery = v);
            AddFav("lasersight", "Laser Sight", () => weaponLaser, v => weaponLaser = v);
            AddFav("dmgmult", "Damage Multiplier", () => damageMultiplierEnabled, v => damageMultiplierEnabled = v);
            AddFav("rapidfire", "Rapid Fire", () => gunRapidFire, v => gunRapidFire = v);
            AddFav("extrabullets", "Extra Bullets", () => gunExtraBullets, v => gunExtraBullets = v);
            AddFav("silentshots", "Silent Shots", () => gunSilentShots, v => gunSilentShots = v);
            AddFav("nomisfire", "No Misfire", () => gunNoMisfire, v => gunNoMisfire = v);
            AddFav("infjumps", "Infinite Jumps", () => infiniteJumps, v => infiniteJumps = v);
            AddFav("antiknockback", "Anti-Knockback", () => antiKnockback, v => antiKnockback = v);
            AddFav("holdtime", "Unlimited Hold Duration", () => enemyNoHoldTime, v => enemyNoHoldTime = v);
            AddFav("noaggro", "No Aggro", () => enemyNoAggro, v => enemyNoAggro = v);
            AddFav("espmonsters", "Monster Labels", () => espMonsters, v => espMonsters = v);
            AddFav("espplayers", "Show Players Through Walls", () => espPlayers, v => espPlayers = v);
            AddFav("espitems", "Item Labels", () => espItems, v => espItems = v);
            AddFav("esptruck", "Truck Through Walls", () => espTruck, v => espTruck = v);
            AddFav("espextract", "Collection Points Through Walls", () => espExtractionPoints, v => espExtractionPoints = v);
            AddFav("espcosmetic", "Cosmetic Box Labels", () => espCosmeticBoxes, v => espCosmeticBoxes = v);
            AddFav("espheads", "Dead Heads Through Walls", () => espDeadHeads, v => espDeadHeads = v);
            AddFav("espkeycard", "Shop Keycard Through Walls", () => espShopKeycard, v => espShopKeycard = v);
            AddFav("thirdperson", "Third Person", () => thirdPersonEnabled, v => thirdPersonEnabled = v);
            AddFav("freecam", "Free Camera", () => freeCameraEnabled, v => freeCameraEnabled = v);
            AddFav("vision", "Enhanced Vision", () => betterVision, v => betterVision = v);
            AddFav("vision", "Fullbright", () => fullbright, v => fullbright = v);
            AddFav("deadhead", "Infinite Dead Head", () => infiniteDeadHeadBattery, v => infiniteDeadHeadBattery = v);
            AddFav("customfov", "Field of View (FOV)", () => customFov, v => customFov = v);
            AddFav("valuablenodmg", "Invulnerable", () => valuableNoDamage, v => valuableNoDamage = v);
            AddFav("freeshop", "Free Shop (all items are free)", () => freeShop, v => freeShop = v);
            AddFav("buynofunds", "Buy Without Funds (keep current balance)", () => shopBuyWithoutFunds, v => shopBuyWithoutFunds = v);
            AddFav("fasttokenspend", "Fast Token Spend (skip machine cooldown)", () => fastTokenSpend, v => fastTokenSpend = v);

            // Noclip goes through SetNoclipEnabled; its label contains the (rebindable) hotkey.
            AddFav("noclip", NoclipToggleLabel, () => noclipEnabled, v => SetNoclipEnabled(v));
            noclipFav = favDefs[favDefs.Count - 1];
        }

        private string NoclipToggleLabel
        {
            get { return "Noclip / Fly (" + KeyName(bindNoclipKey) + ")"; }
        }

        private void UpdateNoclipLabel()
        {
            if (noclipFav != null)
                noclipFav.Label = NoclipToggleLabel;
        }

        private FavDef FindFavByLabel(string label)
        {
            EnsureFavDefs();

            for (int i = 0; i < favDefs.Count; i++)
            {
                if (string.Equals(favDefs[i].Label, label, StringComparison.Ordinal))
                    return favDefs[i];
            }

            return null;
        }

        private FavDef FindFavByKey(string key)
        {
            EnsureFavDefs();

            for (int i = 0; i < favDefs.Count; i++)
            {
                if (string.Equals(favDefs[i].Key, key, StringComparison.Ordinal))
                    return favDefs[i];
            }

            return null;
        }

        private bool IsFav(string key)
        {
            return favOrder.Contains(key);
        }

        private void TogglePin(FavDef def)
        {
            if (favOrder.Remove(def.Key))
            {
                featureStatus = "Unpinned: " + def.Label + ".";
            }
            else
            {
                favOrder.Add(def.Key);
                featureStatus = "Pinned to Favorites: " + def.Label + ".";
            }

            MarkUiCfgDirty();
        }

        // Diamond pin icon (no font glyphs needed): outline = not pinned, filled accent = pinned.
        private void DrawPinButton(Rect r, FavDef def)
        {
            Event e = Event.current;
            bool hover = e != null && r.Contains(e.mousePosition);

            if (e != null && e.type == EventType.MouseDown && e.button == 0 && hover)
            {
                e.Use();
                TogglePin(def);
            }

            if (e == null || e.type != EventType.Repaint)
                return;

            bool pinned = IsFav(def.Key);

            Matrix4x4 matrix = GUI.matrix;
            Color previous = GUI.color;

            Vector2 c = r.center;
            GUIUtility.RotateAroundPivot(45f, c);

            float s = hover ? 9f : 8f;
            Rect sq = new Rect(c.x - s * 0.5f, c.y - s * 0.5f, s, s);

            if (pinned)
            {
                GUI.color = UIThemeStyleRender.Accent;
                GUI.DrawTexture(sq, Texture2D.whiteTexture, ScaleMode.StretchToFill, true);
            }
            else
            {
                Color o = UIThemeStyleRender.TextMuted;
                o.a = hover ? 0.95f : 0.5f;
                GUI.color = o;
                const float t = 1.3f;
                GUI.DrawTexture(new Rect(sq.x, sq.y, sq.width, t), Texture2D.whiteTexture, ScaleMode.StretchToFill, true);
                GUI.DrawTexture(new Rect(sq.x, sq.yMax - t, sq.width, t), Texture2D.whiteTexture, ScaleMode.StretchToFill, true);
                GUI.DrawTexture(new Rect(sq.x, sq.y, t, sq.height), Texture2D.whiteTexture, ScaleMode.StretchToFill, true);
                GUI.DrawTexture(new Rect(sq.xMax - t, sq.y, t, sq.height), Texture2D.whiteTexture, ScaleMode.StretchToFill, true);
            }

            GUI.matrix = matrix;
            GUI.color = previous;
        }

        // Row used on the Favorites tab: same look as a normal toggle + the pin on the right.
        private void DrawFavRow(Rect row, FavDef def)
        {
            DrawPinButton(new Rect(row.xMax - 22f, row.y, 22f, row.height), def);

            Rect t = new Rect(row.x, row.y, row.width - 26f, row.height);
            bool current = def.Get();
            bool next = DrawModernToggleButton(t, def.Label, current);

            if (next == current)
                return;

            def.Set(next);
            ApplyToggleEffects(def.Label, next);
        }

        private const float FavRowHeight = 25f;

        private List<FavDef> CollectPinned()
        {
            EnsureFavDefs();

            List<FavDef> list = new List<FavDef>();
            for (int i = 0; i < favOrder.Count; i++)
            {
                FavDef d = FindFavByKey(favOrder[i]);
                if (d != null)
                    list.Add(d);
            }

            return list;
        }

        private float GetFavoritesCardHeight()
        {
            int n = CollectPinned().Count;
            if (n == 0)
                return 96f;

            return 36f + n * FavRowHeight + 44f;
        }

        private float GetFavoritesContentHeight()
        {
            return 49f + GetFavoritesCardHeight() + 10f + 28f + 39f;
        }

        private void DrawFavoritesTab(Rect area)
        {
            DrawPageHeader(
                area,
                "Favorites",
                "Your pinned functions. Click the diamond next to any toggle to pin or unpin it."
            );

            float cardTop = area.y + 49f;
            List<FavDef> pinned = CollectPinned();
            float cardH = GetFavoritesCardHeight();

            Rect card = new Rect(area.x, cardTop, area.width, cardH);
            DrawCard(card, "PINNED");

            if (pinned.Count == 0)
            {
                GUI.Label(
                    new Rect(card.x + 14f, card.y + 38f, card.width - 28f, 44f),
                    Loc.T("Nothing pinned yet.\nOpen Self, Movement, ESP... and click the diamond next to a toggle."),
                    bodyStyle
                );
            }
            else
            {
                for (int i = 0; i < pinned.Count; i++)
                {
                    DrawFavRow(
                        new Rect(card.x + 12f, card.y + 36f + i * FavRowHeight, card.width - 24f, 22f),
                        pinned[i]);
                }

                if (DrawActionButton(
                    new Rect(card.x + 12f, card.yMax - 34f, 120f, 24f),
                    "Clear all",
                    UIThemeStyleRender.TextMuted))
                {
                    favOrder.Clear();
                    MarkUiCfgDirty();
                    featureStatus = "Favorites cleared.";
                }
            }

            DrawStatus(area, cardTop - area.y + cardH + 10f);
        }

        // ------------------------------------------------------------
        // Settings tab: KEYBINDS + NOTIFICATIONS cards
        // ------------------------------------------------------------

        public const float SettingsKeybindCardH = 172f;
        public const float SettingsToastCardH = 200f;

        public static float SettingsExtrasHeight
        {
            get { return 12f + SettingsKeybindCardH + 12f + SettingsToastCardH; }
        }

        // Draws both cards below `top` (absolute y). Returns the y just below the last card.
        private float DrawSettingsExtras(Rect area, float top)
        {
            // ---- KEYBINDS ----
            Rect kb = new Rect(area.x, top, area.width, SettingsKeybindCardH);
            DrawCard(kb, "KEYBINDS");

            DrawKeybindRow(new Rect(kb.x + 14f, kb.y + 36f, kb.width - 28f, 24f), BindMenu, "Open / close menu", KeyCode.Insert, false);
            DrawKeybindRow(new Rect(kb.x + 14f, kb.y + 66f, kb.width - 28f, 24f), BindNoclip, "Noclip / Fly", KeyCode.F2, true);
            DrawKeybindRow(new Rect(kb.x + 14f, kb.y + 96f, kb.width - 28f, 24f), BindTumble, "Manual Tumble", KeyCode.G, true);

            GUI.Label(
                new Rect(kb.x + 14f, kb.y + 128f, kb.width - 28f, 34f),
                Loc.T("Click a key button, then press the new key.\nEsc cancels, Backspace / Delete unbinds."),
                bodyStyle
            );

            // ---- NOTIFICATIONS ----
            Rect nt = new Rect(area.x, kb.yMax + 12f, area.width, SettingsToastCardH);
            DrawCard(nt, "NOTIFICATIONS");

            bool prevEnabled = toastsEnabled;
            DrawToggle(new Rect(nt.x + 14f, nt.y + 36f, nt.width - 28f, 22f), "Show Notifications", ref toastsEnabled);

            float prevDur = toastDuration;
            DrawSlider(new Rect(nt.x + 14f, nt.y + 68f, nt.width - 28f, 22f), 0f, "Duration (s)", ref toastDuration, 1f, 8f, "0.0");

            int prevMax = toastMax;
            DrawSliderInt(new Rect(nt.x + 14f, nt.y + 96f, nt.width - 28f, 22f), 0f, "Max visible", ref toastMax, 1, 8);

            GUI.Label(new Rect(nt.x + 14f, nt.y + 128f, 112f, 22f), Loc.T("Position"), bodyStyle);

            string[] corners = { "Top Left", "Top Right", "Bottom Left", "Bottom Right" };
            float bx = nt.x + 14f + 108f;
            float bw = (nt.width - 28f - 108f - 3f * 6f) / 4f;
            int prevCorner = toastCorner;

            for (int i = 0; i < 4; i++)
            {
                if (DrawActionButton(
                    new Rect(bx + i * (bw + 6f), nt.y + 128f, bw, 24f),
                    corners[i],
                    i == toastCorner ? UIThemeStyleRender.Accent : UIThemeStyleRender.TextMuted))
                {
                    toastCorner = i;
                }
            }

            if (DrawActionButton(
                new Rect(nt.x + 14f, nt.y + 162f, 150f, 26f),
                "Test notification",
                UIThemeStyleRender.Accent))
            {
                PushToast("Test notification.", ToastInfo);
            }

            if (prevEnabled != toastsEnabled || prevDur != toastDuration || prevMax != toastMax || prevCorner != toastCorner)
                MarkUiCfgDirty();

            return nt.yMax;
        }

        // ------------------------------------------------------------
        // 4) UI CONFIG FILE
        // ------------------------------------------------------------

        private bool uiCfgLoaded;
        private bool uiCfgDirty;
        private float uiCfgSaveAt;

        private static string UiCfgPath()
        {
            return Path.Combine(Application.persistentDataPath, "insightware_ui.cfg");
        }

        private void MarkUiCfgDirty()
        {
            uiCfgDirty = true;
            uiCfgSaveAt = Time.unscaledTime + 0.6f;
        }

        // Called once per frame from Update().
        private void ExtrasTick(float dt)
        {
            if (!uiCfgLoaded)
            {
                uiCfgLoaded = true;
                LoadUiCfg();
            }

            // Never stay in "listening" mode when the page is not visible (it would block the hotkeys).
            if (keybindCapturing && (!showMenu || activeTab != TAB_SETTINGS))
                StopKeybindCapture();

            if (uiCfgDirty && Time.unscaledTime >= uiCfgSaveAt)
            {
                uiCfgDirty = false;
                SaveUiCfg();
            }
        }

        private static KeyCode ParseKey(string value, KeyCode fallback)
        {
            try
            {
                object parsed = Enum.Parse(typeof(KeyCode), value, true);
                return (KeyCode)parsed;
            }
            catch (Exception)
            {
                return fallback;
            }
        }

        private void LoadUiCfg()
        {
            EnsureFavDefs();

            try
            {
                string path = UiCfgPath();
                if (!File.Exists(path))
                {
                    UpdateNoclipLabel();
                    return;
                }

                string[] lines = File.ReadAllLines(path);
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i].Trim();
                    int eq = line.IndexOf('=');
                    if (eq <= 0)
                        continue;

                    string k = line.Substring(0, eq).Trim();
                    string v = line.Substring(eq + 1).Trim();

                    switch (k)
                    {
                        case "key_menu": bindMenuKey = ParseKey(v, KeyCode.Insert); break;
                        case "key_noclip": bindNoclipKey = ParseKey(v, KeyCode.F2); break;
                        case "key_tumble": bindTumbleKey = ParseKey(v, KeyCode.G); break;
                        case "key_thirdperson": bindThirdPersonKey = ParseKey(v, KeyCode.F3); break;
                        case "key_freecam": bindFreeCameraKey = ParseKey(v, KeyCode.F4); break;
                        case "toasts": toastsEnabled = v != "0"; break;
                        case "toast_duration":
                            {
                                float f;
                                if (float.TryParse(v, System.Globalization.NumberStyles.Float,
                                    System.Globalization.CultureInfo.InvariantCulture, out f))
                                    toastDuration = Mathf.Clamp(f, 1f, 8f);
                                break;
                            }
                        case "toast_max":
                            {
                                int n;
                                if (int.TryParse(v, out n))
                                    toastMax = Mathf.Clamp(n, 1, 8);
                                break;
                            }
                        case "toast_corner":
                            {
                                int n;
                                if (int.TryParse(v, out n))
                                    toastCorner = Mathf.Clamp(n, 0, 3);
                                break;
                            }
                        case "language": Loc.SetLanguage(v == "ru" ? MenuLanguage.Russian : MenuLanguage.English); break;
                        // "island" is intentionally not loaded: it must always start
                        // disabled (the field default) and only the in-UI toggle changes it.
                        case "island_blocks":
                            {
                                int n;
                                if (int.TryParse(v, out n))
                                    islandBlockMask = n;
                                break;
                            }
                        case "island_events":
                            {
                                int n;
                                if (int.TryParse(v, out n))
                                    islandEventMask = n;
                                break;
                            }
                        case "island_pos": islandPlace.Load(v); break;
                        case "plaque_pos": plaquePlace.Load(v); break;
                        case "favorites": LoadFavorites(v); break;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[Insightware] UI config load failed: " + ex.Message);
            }

            NormalizeBinds();
        }

        // Comma-separated keys, as written by SaveUiCfg.
        private void LoadFavorites(string value)
        {
            favOrder.Clear();
            string[] keys = value.Split(',');
            for (int i = 0; i < keys.Length; i++)
            {
                string key = keys[i].Trim();
                if (key.Length > 0 && FindFavByKey(key) != null && !favOrder.Contains(key))
                    favOrder.Add(key);
            }
        }

        // Keeps the loaded hotkeys consistent (no duplicates, menu key must exist).
        private void NormalizeBinds()
        {
            if (bindMenuKey == KeyCode.None) bindMenuKey = KeyCode.Insert;
            if (bindNoclipKey != KeyCode.None && bindNoclipKey == bindMenuKey) bindNoclipKey = KeyCode.F2;
            if (bindTumbleKey != KeyCode.None && (bindTumbleKey == bindMenuKey || bindTumbleKey == bindNoclipKey)) bindTumbleKey = KeyCode.G;
            if (BindOwner(bindThirdPersonKey, BindThirdPerson) != null) bindThirdPersonKey = KeyCode.None;
            if (BindOwner(bindFreeCameraKey, BindFreeCamera) != null) bindFreeCameraKey = KeyCode.None;

            UpdateNoclipLabel();
        }

        private void SaveUiCfg()
        {
            try
            {
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("key_menu=" + bindMenuKey);
                sb.AppendLine("key_noclip=" + bindNoclipKey);
                sb.AppendLine("key_tumble=" + bindTumbleKey);
                sb.AppendLine("key_thirdperson=" + bindThirdPersonKey);
                sb.AppendLine("key_freecam=" + bindFreeCameraKey);
                sb.AppendLine("toasts=" + (toastsEnabled ? "1" : "0"));
                sb.AppendLine("toast_duration=" + toastDuration.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture));
                sb.AppendLine("toast_max=" + toastMax);
                sb.AppendLine("toast_corner=" + toastCorner);
                // "island" is not persisted: it always starts disabled (field default).
                sb.AppendLine("island_blocks=" + islandBlockMask);
                sb.AppendLine("island_events=" + islandEventMask);
                sb.AppendLine("island_pos=" + islandPlace.Save());
                sb.AppendLine("plaque_pos=" + plaquePlace.Save());
                sb.AppendLine("favorites=" + string.Join(",", favOrder.ToArray()));
                sb.AppendLine("language=" + (Loc.Language == MenuLanguage.Russian ? "ru" : "en"));

                File.WriteAllText(UiCfgPath(), sb.ToString());
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[Insightware] UI config save failed: " + ex.Message);
            }
        }

        // Called from OnDestroy (also runs on quit) so a pending change is never lost.
        private void FlushUiCfg()
        {
            if (uiCfgDirty)
            {
                uiCfgDirty = false;
                SaveUiCfg();
            }
        }
    }
}
