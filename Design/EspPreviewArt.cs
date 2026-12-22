// EspPreviewArt.cs
//
// Procedural artwork for the live preview on the ESP tab.
//
//   * Figures (monster, player, valuable, regular item) are signed-distance
//     shapes baked once into greyscale + alpha textures with soft relief shading.
//     The caller tints them with GUI.color, so one texture serves the lit body,
//     the visible chams colour and the through-wall chams colour.
//   * The backdrop (corridor with a foreground wall, or a solid wall for world
//     markers) is baked at the exact pixel size of the stage, already rounded at
//     its top corners, and rebuilt only when that size or the theme changes.
//   * No external assets. Everything is released through Release().
//
// Scene space: 304 x 400 units, origin top-left, Y down.

using System;
using UnityEngine;
using Insightware.Styles;

namespace RepoInsighware.Design
{
    internal static class EspPreviewArt
    {
        internal const float SceneWidth = 304f;
        internal const float SceneHeight = 400f;

        // Foreground wall: its front face ends at WallFace, its lit side face at WallEdge.
        // A figure is hidden left of WallFace and visible right of WallEdge.
        internal const float WallFace = 157f;
        internal const float WallEdge = 165f;

        internal const int Monster = 0;
        internal const int Player = 1;
        internal const int Valuable = 2;
        internal const int Item = 3;
        private const int FigureCount = 4;

        private const float FigurePixelsPerUnit = 1.5f;
        private const float StageCornerRadius = 7f;
        private const float WallBottom = 352f;

        // Rebake the backdrop only after its size has been stable for this long, so the
        // sidebar collapse animation does not trigger a bake on every frame.
        private const float ResizeSettleTime = 0.15f;

        private static readonly Rect[] figureBounds =
        {
            new Rect(90f, 100f, 140f, 228f),
            new Rect(98f, 140f, 124f, 188f),
            new Rect(112f, 192f, 96f, 134f),
            new Rect(228f, 272f, 52f, 52f)
        };

        private static readonly Texture2D[] figures = new Texture2D[FigureCount];

        private sealed class Stage
        {
            internal Texture2D Texture;
            internal int Theme = -1;
            internal int PendingWidth;
            internal int PendingHeight;
            internal float PendingSince;
        }

        private static readonly Stage corridor = new Stage();
        private static readonly Stage solidWall = new Stage();

        private static Texture2D track;
        private static Texture2D shadow;

        // ------------------------------------------------------------------
        // Public API
        // ------------------------------------------------------------------

        internal static Rect FigureBounds(int kind)
        {
            return figureBounds[kind];
        }

        internal static Texture2D Figure(int kind)
        {
            if (figures[kind] == null)
                figures[kind] = BakeFigure(kind);

            return figures[kind];
        }

        /// <summary>White 12x4 capsule, drawn 9-sliced as a slider track.</summary>
        internal static Texture2D Track
        {
            get
            {
                if (track == null)
                    track = BakeTrack();
                return track;
            }
        }

        /// <summary>Soft elliptical blob used as a contact shadow.</summary>
        internal static Texture2D Shadow
        {
            get
            {
                if (shadow == null)
                    shadow = BakeShadow();
                return shadow;
            }
        }

        /// <summary>
        /// Backdrop for a stage of the given pixel size. While the size is changing the
        /// previous texture is returned (the caller stretches it).
        /// </summary>
        internal static Texture2D Backdrop(int width, int height, bool wallOnly)
        {
            width = Mathf.Clamp(width, 16, 1024);
            height = Mathf.Clamp(height, 16, 1024);

            Stage stage = wallOnly ? solidWall : corridor;
            int theme = UIThemeStyleRender.ThemeVersion;

            if (stage.Texture != null && stage.Theme == theme)
            {
                if (stage.Texture.width == width && stage.Texture.height == height)
                {
                    stage.PendingWidth = width;
                    stage.PendingHeight = height;
                    return stage.Texture;
                }

                float now = Time.unscaledTime;
                if (stage.PendingWidth != width || stage.PendingHeight != height)
                {
                    stage.PendingWidth = width;
                    stage.PendingHeight = height;
                    stage.PendingSince = now;
                }

                if (now - stage.PendingSince < ResizeSettleTime)
                    return stage.Texture;
            }

            DestroyTexture(ref stage.Texture);
            stage.Texture = BakeBackdrop(width, height, wallOnly);
            stage.Theme = theme;
            stage.PendingWidth = width;
            stage.PendingHeight = height;
            return stage.Texture;
        }

        internal static void Release()
        {
            for (int i = 0; i < figures.Length; i++)
                DestroyTexture(ref figures[i]);

            DestroyTexture(ref corridor.Texture);
            DestroyTexture(ref solidWall.Texture);

            // The track is drawn through a cached 9-slice style; drop that first.
            UIThemeStyleRender.ForgetNineSliceTexture(track);
            DestroyTexture(ref track);
            DestroyTexture(ref shadow);
        }

        private static void DestroyTexture(ref Texture2D texture)
        {
            if (texture != null)
            {
                if (Application.isPlaying)
                    UnityEngine.Object.Destroy(texture);
                else
                    UnityEngine.Object.DestroyImmediate(texture);
            }

            texture = null;
        }

        private static Texture2D CreateTexture(string name, int width, int height, bool mipmaps)
        {
            return new Texture2D(width, height, TextureFormat.RGBA32, mipmaps)
            {
                name = name,
                hideFlags = HideFlags.HideAndDontSave,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = mipmaps ? FilterMode.Trilinear : FilterMode.Bilinear,
                anisoLevel = 1
            };
        }

        private static byte ToByte(float value)
        {
            return (byte)(Mathf.Clamp01(value) * 255f + 0.5f);
        }

        // ------------------------------------------------------------------
        // Figures
        // ------------------------------------------------------------------

        private static Texture2D BakeFigure(int kind)
        {
            Rect bounds = figureBounds[kind];
            int width = Mathf.RoundToInt(bounds.width * FigurePixelsPerUnit);
            int height = Mathf.RoundToInt(bounds.height * FigurePixelsPerUnit);

            float[] distance = new float[width * height];
            for (int y = 0; y < height; y++)
            {
                float sy = bounds.y + (y + 0.5f) / FigurePixelsPerUnit;
                for (int x = 0; x < width; x++)
                {
                    float sx = bounds.x + (x + 0.5f) / FigurePixelsPerUnit;
                    distance[y * width + x] = FigureDistance(kind, sx, sy);
                }
            }

            // Relief radius: how far from the contour the surface keeps curving.
            float relief = kind == Valuable ? 30f : kind == Item ? 5f : 13f;
            Color32[] pixels = new Color32[width * height];

            for (int y = 0; y < height; y++)
            {
                // Texture rows run bottom-up, the scene runs top-down.
                int row = height - 1 - y;
                float sy = bounds.y + (y + 0.5f) / FigurePixelsPerUnit;

                for (int x = 0; x < width; x++)
                {
                    int i = y * width + x;
                    float d = distance[i];
                    float coverage = Mathf.Clamp01(0.5f - d * FigurePixelsPerUnit);
                    if (coverage <= 0f)
                    {
                        pixels[row * width + x] = new Color32(190, 190, 190, 0);
                        continue;
                    }

                    // The distance gradient is the outward contour normal. Bending it
                    // towards the viewer with depth gives a rounded, clay-like volume.
                    float gx = distance[y * width + Mathf.Min(x + 1, width - 1)] -
                               distance[y * width + Mathf.Max(x - 1, 0)];
                    float gy = distance[Mathf.Min(y + 1, height - 1) * width + x] -
                               distance[Mathf.Max(y - 1, 0) * width + x];
                    float length = Mathf.Sqrt(gx * gx + gy * gy);
                    float edge = Mathf.Clamp01(1f + d / relief);
                    float bend = length > 1e-5f ? edge * edge / length : 0f;
                    float nx = gx * bend;
                    float ny = gy * bend;
                    float nz = Mathf.Sqrt(Mathf.Max(0f, 1f - nx * nx - ny * ny));

                    // Key light from the upper right, where the corridor lamp hangs.
                    float light = Mathf.Max(0f, nx * 0.42f - ny * 0.58f + nz * 0.70f);
                    float sx = bounds.x + (x + 0.5f) / FigurePixelsPerUnit;
                    float value = FigureAlbedo(kind, sx, sy) * (0.42f + 0.62f * light);

                    byte grey = ToByte(value);
                    pixels[row * width + x] = new Color32(grey, grey, grey, ToByte(coverage));
                }
            }

            Texture2D texture = CreateTexture("IW_EspPreview_Figure" + kind, width, height, true);
            texture.SetPixels32(pixels);
            texture.Apply(true, true);
            return texture;
        }

        private static float FigureDistance(int kind, float x, float y)
        {
            switch (kind)
            {
                case Monster: return MonsterDistance(x, y);
                case Player: return PlayerDistance(x, y);
                case Valuable: return VaseDistance(x, y);
                default: return MedkitDistance(x, y);
            }
        }

        private static float FigureAlbedo(int kind, float x, float y)
        {
            switch (kind)
            {
                case Monster:
                {
                    // Hollow eyes.
                    float eye = Mathf.Min(
                        Ellipse(x, y, 151f, 130f, 4.4f, 6.4f),
                        Ellipse(x, y, 171f, 129f, 4.4f, 6.4f));
                    return Mathf.Lerp(0.10f, 0.92f, Mathf.Clamp01(eye + 0.5f));
                }

                case Player:
                {
                    // Dark mouth seam between head and body, bright eyes with pupils.
                    float seam = Mathf.Abs(y - 192.5f) - 1.8f;
                    float albedo = Mathf.Lerp(0.16f, 0.86f, Mathf.Clamp01(seam + 0.5f));

                    float eyes = Mathf.Min(Circle(x, y, 145f, 171f, 9f), Circle(x, y, 177f, 171f, 9f));
                    albedo = Mathf.Lerp(1.25f, albedo, Mathf.Clamp01(eyes + 0.5f));

                    float pupils = Mathf.Min(Circle(x, y, 146.5f, 172f, 3.8f), Circle(x, y, 178.5f, 172f, 3.8f));
                    return Mathf.Lerp(0.10f, albedo, Mathf.Clamp01(pupils + 0.5f));
                }

                case Valuable:
                {
                    // Two glazed bands with a zigzag between them.
                    float band = Mathf.Min(Mathf.Abs(y - 243f), Mathf.Abs(y - 273f)) - 1.6f;
                    float centre = 160f;
                    float radius = Mathf.Max(1f, VaseRadius(y));
                    float around = Mathf.Asin(Mathf.Clamp((x - centre) / radius, -1f, 1f)) * 42f;
                    float wave = 258f + (Mathf.Abs(Mathf.Repeat(around, 18f) - 9f) - 4.5f) * 1.7f;
                    float zigzag = (Mathf.Abs(y - wave) - 1.9f) * 0.5f;
                    float ink = Mathf.Min(band, zigzag);
                    return Mathf.Lerp(0.50f, 0.98f, Mathf.Clamp01(ink + 0.5f));
                }

                default:
                {
                    float cross = Mathf.Min(
                        Box(x, y, 254f, 303f, 3f, 9f, 0.6f),
                        Box(x, y, 254f, 303f, 9f, 3f, 0.6f));
                    return Mathf.Lerp(1.35f, 0.74f, Mathf.Clamp01(cross + 0.5f));
                }
            }
        }

        // Gaunt creature with an oversized head, long arms and claws.
        private static float MonsterDistance(float x, float y)
        {
            float body = Ellipse(x, y, 160f, 128f, 19f, 22f);
            body = Blend(body, Limb(x, y, 160f, 146f, 160f, 166f, 8f, 11f), 6f);
            body = Blend(body, Limb(x, y, 137f, 169f, 184f, 167f, 9f, 9f), 9f);
            body = Blend(body, Limb(x, y, 160f, 174f, 160f, 224f, 19f, 13f), 9f);

            // Arms: the left one hangs, the right one is slightly raised.
            float arm = Limb(x, y, 133f, 170f, 116f, 218f, 7.5f, 5.6f);
            arm = Blend(arm, Limb(x, y, 116f, 218f, 109f, 268f, 5.6f, 4.8f), 4f);
            arm = Blend(arm, Claws(x, y, 108.5f, 269f, -1f), 3f);
            body = Blend(body, arm, 7f);

            arm = Limb(x, y, 188f, 168f, 210f, 210f, 7.5f, 5.6f);
            arm = Blend(arm, Limb(x, y, 210f, 210f, 213f, 256f, 5.6f, 4.8f), 4f);
            arm = Blend(arm, Claws(x, y, 213f, 257f, 1f), 3f);
            body = Blend(body, arm, 7f);

            // Legs.
            float leg = Limb(x, y, 151f, 226f, 143f, 274f, 9.5f, 7f);
            leg = Blend(leg, Limb(x, y, 143f, 274f, 142f, 316f, 7f, 5.4f), 4f);
            leg = Blend(leg, Limb(x, y, 142f, 318.5f, 130f, 320f, 4.8f, 3.6f), 3f);
            body = Blend(body, leg, 7f);

            leg = Limb(x, y, 169f, 226f, 180f, 272f, 9.5f, 7f);
            leg = Blend(leg, Limb(x, y, 180f, 272f, 181f, 316f, 7f, 5.4f), 4f);
            leg = Blend(leg, Limb(x, y, 181f, 318.5f, 194f, 320f, 4.8f, 3.6f), 3f);
            return Blend(body, leg, 7f);
        }

        private static float Claws(float x, float y, float cx, float cy, float side)
        {
            float d = Limb(x, y, cx, cy, cx + side * 9f, cy + 21f, 3.4f, 0.9f);
            d = Mathf.Min(d, Limb(x, y, cx, cy, cx + side * 1.5f, cy + 25f, 3.4f, 0.9f));
            return Mathf.Min(d, Limb(x, y, cx, cy, cx - side * 6f, cy + 21f, 3.2f, 0.9f));
        }

        // Semibot: domed head over a barrel body, stubby arms and legs.
        private static float PlayerDistance(float x, float y)
        {
            float head = Limb(x, y, 160f, 177f, 160f, 186f, 34f, 34f);
            head = Mathf.Max(head, y - 192.5f);
            float body = Box(x, y, 160f, 231f, 34f, 39f, 13f);
            body = Mathf.Max(body, 192.5f - y);
            float d = Mathf.Min(head, body);

            float arm = Limb(x, y, 122f, 211f, 113f, 242f, 6.4f, 5.8f);
            arm = Blend(arm, Circle(x, y, 111.5f, 249f, 8f), 3f);
            d = Mathf.Min(d, arm);

            arm = Limb(x, y, 198f, 211f, 207f, 242f, 6.4f, 5.8f);
            arm = Blend(arm, Circle(x, y, 208.5f, 249f, 8f), 3f);
            d = Mathf.Min(d, arm);

            float leg = Limb(x, y, 146f, 266f, 145f, 308f, 8f, 7.4f);
            leg = Blend(leg, Box(x, y, 141.5f, 316f, 13f, 6.5f, 6f), 4f);
            d = Blend(d, leg, 3f);

            leg = Limb(x, y, 174f, 266f, 175f, 308f, 8f, 7.4f);
            leg = Blend(leg, Box(x, y, 178.5f, 316f, 13f, 6.5f, 6f), 4f);
            return Blend(d, leg, 3f);
        }

        // Turned vase: a radius profile around a vertical axis.
        private static readonly float[] vaseY = { 196f, 203f, 214f, 232f, 256f, 282f, 306f, 315f, 322f };
        private static readonly float[] vaseR = { 20f, 19f, 12.5f, 27f, 42f, 36f, 21f, 20f, 23f };

        private static float VaseRadius(float y)
        {
            int last = vaseY.Length - 1;
            if (y <= vaseY[0])
                return vaseR[0];
            if (y >= vaseY[last])
                return vaseR[last];

            int i = 0;
            while (y > vaseY[i + 1])
                i++;

            // Catmull-Rom tangents keep the silhouette smooth at every key.
            float span = vaseY[i + 1] - vaseY[i];
            float t = (y - vaseY[i]) / span;
            float m0 = VaseTangent(i) * span;
            float m1 = VaseTangent(i + 1) * span;
            float t2 = t * t;
            float t3 = t2 * t;
            return (2f * t3 - 3f * t2 + 1f) * vaseR[i] + (t3 - 2f * t2 + t) * m0 +
                   (3f * t2 - 2f * t3) * vaseR[i + 1] + (t3 - t2) * m1;
        }

        private static float VaseTangent(int i)
        {
            int a = Mathf.Max(0, i - 1);
            int b = Mathf.Min(vaseY.Length - 1, i + 1);
            return (vaseR[b] - vaseR[a]) / (vaseY[b] - vaseY[a]);
        }

        private static float VaseDistance(float x, float y)
        {
            float slope = VaseRadius(y + 0.5f) - VaseRadius(y - 0.5f);
            float side = (Mathf.Abs(x - 160f) - VaseRadius(y)) / Mathf.Sqrt(1f + slope * slope);
            float ends = Mathf.Max(vaseY[0] - y, y - vaseY[vaseY.Length - 1]);
            return Mathf.Max(side, ends);
        }

        private static float MedkitDistance(float x, float y)
        {
            float box = Box(x, y, 254f, 303f, 22f, 17f, 4f);
            float handle = Mathf.Abs(Box(x, y, 254f, 285f, 8f, 6f, 3f)) - 1.6f;
            return Mathf.Min(box, handle);
        }

        // ------------------------------------------------------------------
        // Distance primitives
        // ------------------------------------------------------------------

        private static float Circle(float x, float y, float cx, float cy, float r)
        {
            float dx = x - cx;
            float dy = y - cy;
            return Mathf.Sqrt(dx * dx + dy * dy) - r;
        }

        // First-order ellipse distance; exact enough near the contour.
        private static float Ellipse(float x, float y, float cx, float cy, float rx, float ry)
        {
            float px = (x - cx) / rx;
            float py = (y - cy) / ry;
            float k = Mathf.Sqrt(px * px + py * py);
            float gx = px / rx;
            float gy = py / ry;
            float g = Mathf.Sqrt(gx * gx + gy * gy);
            return g > 1e-5f ? k * (k - 1f) / g : -Mathf.Min(rx, ry);
        }

        // Tapered capsule from a to b.
        private static float Limb(
            float x, float y, float ax, float ay, float bx, float by, float ra, float rb)
        {
            float dx = bx - ax;
            float dy = by - ay;
            float t = Mathf.Clamp01(((x - ax) * dx + (y - ay) * dy) / (dx * dx + dy * dy));
            return Circle(x, y, ax + dx * t, ay + dy * t, ra + (rb - ra) * t);
        }

        private static float Box(
            float x, float y, float cx, float cy, float hx, float hy, float r)
        {
            float qx = Mathf.Abs(x - cx) - (hx - r);
            float qy = Mathf.Abs(y - cy) - (hy - r);
            float ox = Mathf.Max(qx, 0f);
            float oy = Mathf.Max(qy, 0f);
            return Mathf.Sqrt(ox * ox + oy * oy) + Mathf.Min(Mathf.Max(qx, qy), 0f) - r;
        }

        // Smooth union with blend radius k.
        private static float Blend(float a, float b, float k)
        {
            float h = Mathf.Max(k - Mathf.Abs(a - b), 0f) / k;
            return Mathf.Min(a, b) - h * h * k * 0.25f;
        }

        // ------------------------------------------------------------------
        // Backdrop
        // ------------------------------------------------------------------

        private static Texture2D BakeBackdrop(int width, int height, bool wallOnly)
        {
            // Cover fit: identical to EspStageTransform in MainController_EspTab.cs.
            float scale = Mathf.Max(width / SceneWidth, height / SceneHeight);
            float offsetX = (width - SceneWidth * scale) * 0.5f;
            float offsetY = (height - SceneHeight * scale) * 0.5f;

            Color accent = UIThemeStyleRender.Palette.Accent;
            Color tint = Color.Lerp(Color.white, accent, 0.30f);
            float strongest = Mathf.Max(tint.r, Mathf.Max(tint.g, tint.b));
            tint = new Color(tint.r / strongest, tint.g / strongest, tint.b / strongest, 1f);

            Color32[] pixels = new Color32[width * height];

            for (int y = 0; y < height; y++)
            {
                int row = height - 1 - y;
                float sy = (y + 0.5f - offsetY) / scale;

                for (int x = 0; x < width; x++)
                {
                    float sx = (x + 0.5f - offsetX) / scale;
                    float value = wallOnly
                        ? FrontWall(sx, sy, false)
                        : CorridorScene(sx, sy, scale);

                    // Deterministic grain hides banding in the dark gradients.
                    int hash = x * 374761393 + y * 668265263;
                    hash = (hash ^ (hash >> 13)) * 1274126177;
                    value += (((hash ^ (hash >> 16)) & 255) / 255f - 0.5f) * 0.010f;

                    // Round only the two top corners; the bottom edge meets a divider.
                    float cx = Mathf.Max(StageCornerRadius - (x + 0.5f), x + 0.5f - (width - StageCornerRadius));
                    float cy = StageCornerRadius - (y + 0.5f);
                    float alpha = 1f;
                    if (cx > 0f && cy > 0f)
                        alpha = Mathf.Clamp01(StageCornerRadius + 0.5f - Mathf.Sqrt(cx * cx + cy * cy));

                    pixels[row * width + x] = new Color32(
                        ToByte(value * tint.r),
                        ToByte(value * tint.g),
                        ToByte(value * tint.b),
                        ToByte(alpha));
                }
            }

            Texture2D texture = CreateTexture(
                wallOnly ? "IW_EspPreview_Wall" : "IW_EspPreview_Corridor", width, height, false);
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            return texture;
        }

        // Corridor in one-point perspective with the foreground wall on the left.
        private static float CorridorScene(float x, float y, float scale)
        {
            // Lit side face of the foreground wall; its lower edge follows the perspective.
            float slant = WallBottom - (x - WallFace) * 1.1f;
            if (x < WallFace)
                return FrontWall(x, y, true);

            float room = Corridor(x, y);

            if (x < WallEdge + 1f && y < slant)
            {
                float t = Mathf.Clamp01((x - WallFace) / (WallEdge - WallFace));
                float side = Mathf.Lerp(0.29f, 0.215f, t);
                side *= Mathf.Lerp(1.08f, 0.70f, Mathf.Clamp01(y / WallBottom));
                float coverage = Mathf.Clamp01((WallEdge - x) * scale + 0.5f) *
                                 Mathf.Clamp01((slant - y) * scale + 0.5f);
                return Mathf.Lerp(room, side, coverage);
            }

            // The wall casts a soft shadow into the corridor.
            float occlusion = Mathf.Clamp01((x - WallEdge) / 34f);
            return room * Mathf.Lerp(0.72f, 1f, occlusion);
        }

        private static float Corridor(float x, float y)
        {
            const float vanishX = 206f;
            const float vanishY = 178f;
            const float backLeft = 112f;
            const float backRight = 252f;
            const float backTop = 86f;
            const float backBottom = 290f;

            float dx = x - vanishX;
            float dy = y - vanishY;
            float left = dx / (backLeft - vanishX);
            float right = dx / (backRight - vanishX);
            float top = dy / (backTop - vanishY);
            float bottom = dy / (backBottom - vanishY);
            float m = Mathf.Max(Mathf.Max(left, right), Mathf.Max(top, bottom));

            // Lamp glow under the ceiling at the far end.
            float gx = (x - 206f) / 95f;
            float gy = (y - 104f) / 120f;
            float glow = Mathf.Exp(-(gx * gx + gy * gy) * 1.6f);

            if (m <= 1f)
            {
                float wall = 0.105f + 0.085f * glow;
                // Skirting board and lamp fixture.
                if (y > backBottom - 9f)
                    wall *= 0.72f;
                float lamp = Box(x, y, 206f, 91f, 20f, 2.2f, 2f);
                return Mathf.Lerp(0.62f, wall, Mathf.Clamp01(lamp + 0.5f));
            }

            // Distance from the camera, 1 at the far wall and smaller when nearer.
            float depth = 1f / m;
            float near = Mathf.Clamp01((m - 1f) / 0.95f);

            if (m == bottom)
            {
                // Floor slabs: joints converge on the vanishing point.
                float slabX = dx * depth / 34f;
                float slabZ = depth * 9f;
                float jointX = JointCoverage(slabX, m * 34f);
                float jointZ = JointCoverage(slabZ, (backBottom - vanishY) * m * m / 9f);
                float floor = 0.150f + 0.07f * glow - 0.050f * near;
                return floor * (1f - 0.38f * Mathf.Max(jointX, jointZ));
            }

            if (m == top)
                return 0.070f + 0.10f * glow - 0.025f * near;

            // Side wall with a rail at a fixed height.
            float height = dy * depth;
            float side = 0.092f + 0.07f * glow - 0.022f * near;
            float rail = Mathf.Abs(height - 46f) - 2.2f;
            return Mathf.Lerp(side * 1.45f, side, Mathf.Clamp01(rail + 0.5f));
        }

        // 1 on a joint at integer coordinates, about one unit wide on screen.
        private static float JointCoverage(float coordinate, float unitsPerCell)
        {
            float distance = Mathf.Abs(coordinate - Mathf.Round(coordinate)) * unitsPerCell;
            return Mathf.Clamp01(1.1f - distance);
        }

        // Concrete blocks in a running bond, with a floor strip below.
        private static float FrontWall(float x, float y, bool shadeTowardsEdge)
        {
            if (y > WallBottom)
            {
                float into = Mathf.Clamp01((y - WallBottom) / 48f);
                return Mathf.Lerp(0.082f, 0.125f, into);
            }

            const float courseHeight = 44f;
            const float blockWidth = 82f;

            float course = Mathf.Floor(y / courseHeight);
            float shift = Mathf.Repeat(course, 2f) * blockWidth * 0.5f;
            float localY = y - course * courseHeight;
            float column = Mathf.Floor((x + shift) / blockWidth);
            float localX = x + shift - column * blockWidth;

            // Every block gets its own tone, plus a bevel: light top edge, dark bottom.
            float tone = Mathf.Repeat(Mathf.Sin(course * 12.99f + column * 78.23f) * 437.58f, 1f);
            float value = 0.158f + (tone - 0.5f) * 0.016f;

            float toJoint = Mathf.Min(
                Mathf.Min(localX, blockWidth - localX),
                Mathf.Min(localY, courseHeight - localY));
            value += 0.030f * Mathf.Clamp01(2.6f - localY) * Mathf.Clamp01(localY - 0.6f);
            value -= 0.018f * Mathf.Clamp01(3f - (courseHeight - localY));
            value = Mathf.Lerp(0.092f, value, Mathf.Clamp01(toJoint - 0.35f));

            // Light falls from above; the wall darkens near the floor.
            value *= Mathf.Lerp(1.10f, 0.78f, Mathf.Clamp01(y / WallBottom));

            if (shadeTowardsEdge)
                value *= Mathf.Lerp(1f, 0.86f, Mathf.Clamp01((x - 118f) / 39f));

            return value;
        }

        // ------------------------------------------------------------------
        // Small shared shapes
        // ------------------------------------------------------------------

        private static Texture2D BakeTrack()
        {
            const int width = 12;
            const int height = 4;
            Color32[] pixels = new Color32[width * height];

            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    float d = Box(x + 0.5f, y + 0.5f, width * 0.5f, height * 0.5f,
                        width * 0.5f, height * 0.5f, height * 0.5f);
                    pixels[y * width + x] = new Color32(255, 255, 255, ToByte(0.5f - d));
                }
            }

            Texture2D texture = CreateTexture("IW_EspPreview_Track", width, height, false);
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            return texture;
        }

        private static Texture2D BakeShadow()
        {
            const int width = 64;
            const int height = 16;
            Color32[] pixels = new Color32[width * height];

            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    float px = (x + 0.5f) / width * 2f - 1f;
                    float py = (y + 0.5f) / height * 2f - 1f;
                    float falloff = Mathf.Clamp01(1f - Mathf.Sqrt(px * px + py * py));
                    pixels[y * width + x] = new Color32(255, 255, 255,
                        ToByte(falloff * falloff * (3f - 2f * falloff)));
                }
            }

            Texture2D texture = CreateTexture("IW_EspPreview_Shadow", width, height, false);
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            return texture;
        }
    }
}
