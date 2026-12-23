// NavIcons.cs
//
// Procedural, resolution-independent navigation icons for the Insightware menu.
//
//   * One consistent family: 24-unit grid, 1.8-unit round-capped strokes, no fills.
//   * Every pixel is computed from signed distances to the stroke centre-lines
//     (segments, circles, arcs), so edges are analytically anti-aliased.
//   * Textures are white + alpha and mip-mapped; the caller tints them with GUI.color,
//     which lets one texture serve every colour scheme, hover and selection state.
//   * Created once, cached, released through Release().

using System;
using UnityEngine;

namespace RepoInsighware.Design
{
    internal static class NavIcons
    {
        public const int Self = 1;
        public const int Upgrades = 2;
        public const int Movement = 3;
        public const int Players = 4;
        public const int Spoofing = 5;
        public const int Lobby = 6;
        public const int Esp = 7;
        public const int Overview = 8;
        public const int Spawn = 9;
        public const int Enemies = 10;
        public const int Economy = 11;
        public const int Collectors = 12;
        public const int Level = 13;
        public const int Cosmetics = 14;
        public const int Settings = 15;
        public const int ChevronsLeft = 16;
        public const int ChevronsRight = 17;
        public const int Visualizer = 18;
        public const int Skull = 19;

        // Collection point states and the point lock (Collectors tab).
        public const int StateReady = 20;
        public const int StateActive = 21;
        public const int StateSuccess = 22;
        public const int StateSurplus = 23;
        public const int StateWarning = 24;
        public const int StateExtracting = 25;
        public const int StateComplete = 26;
        public const int StateCancel = 27;
        public const int StateTaxReturn = 28;
        public const int Lock = 29;
        public const int Unlock = 30;
        public const int Count = 31;

        private const int TextureSize = 96;
        private const float Grid = 24f;
        private const float HalfStroke = 0.9f;

        private static readonly Texture2D[] cache = new Texture2D[Count];

        // ------------------------------------------------------------------
        // Public API
        // ------------------------------------------------------------------

        public static Texture2D Get(int kind)
        {
            if (kind < 0 || kind >= Count)
                return null;

            Texture2D tex = cache[kind];
            if (tex == null)
            {
                tex = Create(kind, TextureSize);
                cache[kind] = tex;
            }

            return tex;
        }

        /// <summary>Draws an icon centred in rect, tinted by the current GUI.color.</summary>
        public static void Draw(Rect rect, int kind)
        {
            Texture2D tex = Get(kind);
            if (tex == null)
                return;

            GUI.DrawTexture(rect, tex, ScaleMode.ScaleToFit, true);
        }

        public static void Release()
        {
            for (int i = 0; i < cache.Length; i++)
            {
                Texture2D tex = cache[i];
                cache[i] = null;

                if (tex == null)
                    continue;

                if (Application.isPlaying)
                    UnityEngine.Object.Destroy(tex);
                else
                    UnityEngine.Object.DestroyImmediate(tex);
            }
        }

        // ------------------------------------------------------------------
        // Rasterisation
        // ------------------------------------------------------------------

        private static Texture2D Create(int kind, int size)
        {
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, true);
            tex.name = "Insightware_NavIcon_" + kind;
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Trilinear;
            tex.anisoLevel = 1;

            float scale = size / Grid;
            Color32[] pixels = new Color32[size * size];

            for (int y = 0; y < size; y++)
            {
                // Texture rows run bottom-up, the icon grid runs top-down.
                int row = size - 1 - y;

                for (int x = 0; x < size; x++)
                {
                    Vector2 p = new Vector2((x + 0.5f) / scale, (y + 0.5f) / scale);
                    float d = Distance(kind, p);
                    float coverage = Mathf.Clamp01(0.5f - (d - HalfStroke) * scale);
                    byte a = (byte)Mathf.RoundToInt(coverage * 255f);
                    pixels[row * size + x] = new Color32(255, 255, 255, a);
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(true, true);
            return tex;
        }

        // Distance (grid units) from p to the nearest stroke centre-line of the icon.
        private static float Distance(int kind, Vector2 p)
        {
            switch (kind)
            {
                case Self: return DistSelf(p);
                case Upgrades: return DistUpgrades(p);
                case Movement: return DistMovement(p);
                case Players: return DistPlayers(p);
                case Spoofing: return DistSpoofing(p);
                case Lobby: return DistLobby(p);
                case Esp: return DistEsp(p);
                case Overview: return DistOverview(p);
                case Spawn: return DistSpawn(p);
                case Enemies: return DistEnemies(p);
                case Economy: return DistEconomy(p);
                case Collectors: return DistCollectors(p);
                case Level: return DistLevel(p);
                case Cosmetics: return DistCosmetics(p);
                case Settings: return DistSettings(p);
                case ChevronsLeft: return DistChevrons(p, true);
                case ChevronsRight: return DistChevrons(p, false);
                case Visualizer: return DistVisualizer(p);
                case Skull: return DistSkull(p);
                case StateReady: return DistStateCircle(p);
                case StateActive: return Mathf.Min(DistStateCircle(p), Dot(p, 12f, 12f, 4.2f));
                case StateSuccess: return Mathf.Min(DistStateCircle(p), Poly(p, false, ShapeCheckSmall));
                case StateSurplus: return DistStateSurplus(p);
                case StateWarning: return DistStateWarning(p);
                case StateExtracting: return DistStateExtracting(p);
                case StateComplete: return Poly(p, false, ShapeCheck);
                case StateCancel: return DistStateCancel(p);
                case StateTaxReturn: return DistStateTaxReturn(p);
                case Lock: return DistLock(p, true);
                case Unlock: return DistLock(p, false);
                default: return 999f;
            }
        }

        // ------------------------------------------------------------------
        // Primitives
        // ------------------------------------------------------------------

        private static float Seg(Vector2 p, float ax, float ay, float bx, float by)
        {
            float pax = p.x - ax;
            float pay = p.y - ay;
            float bax = bx - ax;
            float bay = by - ay;
            float len2 = bax * bax + bay * bay;
            float h = len2 > 0f ? Mathf.Clamp01((pax * bax + pay * bay) / len2) : 0f;
            float dx = pax - bax * h;
            float dy = pay - bay * h;
            return Mathf.Sqrt(dx * dx + dy * dy);
        }

        private static float Circ(Vector2 p, float cx, float cy, float r)
        {
            float dx = p.x - cx;
            float dy = p.y - cy;
            return Mathf.Abs(Mathf.Sqrt(dx * dx + dy * dy) - r);
        }

        // Filled dot whose visible radius is r once the stroke half-width is subtracted.
        private static float Dot(Vector2 p, float cx, float cy, float r)
        {
            float dx = p.x - cx;
            float dy = p.y - cy;
            return Mathf.Sqrt(dx * dx + dy * dy) - r + HalfStroke;
        }

        // Distance (grid units) to an ellipse's centre-line. First-order
        // |F| / |grad F| on the implicit equation, accurate near the curve -
        // good enough for an analytically anti-aliased stroke.
        private static float EllipseRing(Vector2 p, float cx, float cy, float rx, float ry)
        {
            float dx = p.x - cx;
            float dy = p.y - cy;
            float invRx2 = 1f / (rx * rx);
            float invRy2 = 1f / (ry * ry);
            float f = dx * dx * invRx2 + dy * dy * invRy2 - 1f;
            float gx = dx * invRx2;
            float gy = dy * invRy2;
            float grad = Mathf.Sqrt(gx * gx + gy * gy);
            if (grad < 1e-5f)
                return Mathf.Min(rx, ry);
            return Mathf.Abs(f) / grad;
        }

        // Circular arc from a0 to a1 degrees (y-down grid, a1 > a0).
        private static float Arc(Vector2 p, float cx, float cy, float r, float a0, float a1)
        {
            float dx = p.x - cx;
            float dy = p.y - cy;
            float angle = Mathf.Atan2(dy, dx) * Mathf.Rad2Deg;
            float span = a1 - a0;
            float t = angle - a0;
            t -= Mathf.Floor(t / 360f) * 360f;

            if (t <= span)
                return Mathf.Abs(Mathf.Sqrt(dx * dx + dy * dy) - r);

            float r0 = a0 * Mathf.Deg2Rad;
            float r1 = a1 * Mathf.Deg2Rad;
            float e0x = cx + Mathf.Cos(r0) * r;
            float e0y = cy + Mathf.Sin(r0) * r;
            float e1x = cx + Mathf.Cos(r1) * r;
            float e1y = cy + Mathf.Sin(r1) * r;
            float d0 = Mathf.Sqrt((p.x - e0x) * (p.x - e0x) + (p.y - e0y) * (p.y - e0y));
            float d1 = Mathf.Sqrt((p.x - e1x) * (p.x - e1x) + (p.y - e1y) * (p.y - e1y));
            return Mathf.Min(d0, d1);
        }

        private static float RRect(Vector2 p, float cx, float cy, float hw, float hh, float r)
        {
            float qx = Mathf.Abs(p.x - cx) - (hw - r);
            float qy = Mathf.Abs(p.y - cy) - (hh - r);
            float ox = Mathf.Max(qx, 0f);
            float oy = Mathf.Max(qy, 0f);
            float d = Mathf.Sqrt(ox * ox + oy * oy) + Mathf.Min(Mathf.Max(qx, qy), 0f) - r;
            return Mathf.Abs(d);
        }

        // Open polyline through the given x,y pairs.
        private static float Poly(Vector2 p, bool closed, float[] xy)
        {
            int n = xy.Length / 2;
            float best = 999f;

            for (int i = 0; i < n - 1; i++)
                best = Mathf.Min(best, Seg(p, xy[i * 2], xy[i * 2 + 1], xy[i * 2 + 2], xy[i * 2 + 3]));

            if (closed && n > 2)
                best = Mathf.Min(best, Seg(p, xy[(n - 1) * 2], xy[(n - 1) * 2 + 1], xy[0], xy[1]));

            return best;
        }

        // Pre-built polyline vertex tables (x, y pairs) so rasterisation allocates nothing.
        private static readonly float[] Shape0 = { 6.5f, 11f, 12f, 5.5f, 17.5f, 11f };
        private static readonly float[] Shape1 = { 6.5f, 18.5f, 12f, 13f, 17.5f, 18.5f };
        private static readonly float[] Shape2 = { 3f, 11f, 21.5f, 2.5f, 13f, 21f, 11f, 13f };
        private static readonly float[] Shape3 = { 4.5f, 21.5f, 7.25f, 18.75f, 9.6f, 21f, 12f, 18.75f, 14.4f, 21f, 16.75f, 18.75f, 19.5f, 21.5f };
        private static readonly float[] Shape4 = { 3f, 9.5f, 12f, 2.5f, 21f, 9.5f, 21f, 20f };
        private static readonly float[] Shape5 = { 9f, 22f, 9f, 13f, 15f, 13f, 15f, 22f };
        private static readonly float[] Shape6 = { 21.5f, 6.5f, 13.5f, 14.5f, 9f, 10f, 2.5f, 16.5f };
        private static readonly float[] Shape7 = { 15.5f, 6.5f, 21.5f, 6.5f, 21.5f, 12.5f };
        private static readonly float[] Shape8 = { 12f, 2.5f, 20.5f, 7.25f, 20.5f, 16.75f, 12f, 21.5f, 3.5f, 16.75f, 3.5f, 7.25f };
        private static readonly float[] Shape9 = { 3.5f, 7.25f, 12f, 12f, 20.5f, 7.25f };
        private static readonly float[] Shape10 = { 12f, 3f, 21.5f, 7.75f, 12f, 12.5f, 2.5f, 7.75f };
        private static readonly float[] Shape11 = { 2.5f, 12.25f, 12f, 17f, 21.5f, 12.25f };
        private static readonly float[] Shape12 = { 2.5f, 16.75f, 12f, 21.5f, 21.5f, 16.75f };
        private static readonly float[] Shape13 = { 12f, 2.5f, 14.2f, 9.8f, 21.5f, 12f, 14.2f, 14.2f, 12f, 21.5f, 9.8f, 14.2f, 2.5f, 12f, 9.8f, 9.8f };
        private static readonly float[] Shape14 = { 11f, 6f, 5f, 12f, 11f, 18f };
        private static readonly float[] Shape15 = { 19f, 6f, 13f, 12f, 19f, 18f };
        private static readonly float[] Shape16 = { 13f, 6f, 19f, 12f, 13f, 18f };
        private static readonly float[] Shape17 = { 5f, 6f, 11f, 12f, 5f, 18f };
        private static readonly float[] ShapeCheck = { 5f, 12.5f, 9.5f, 17f, 19f, 7.5f };
        private static readonly float[] ShapeCheckSmall = { 8.5f, 12.3f, 11f, 14.7f, 15.6f, 9.7f };
        private static readonly float[] ShapeTriangle = { 12f, 3.5f, 21f, 19.5f, 3f, 19.5f };
        private static readonly float[] ShapeArrowDown = { 8.8f, 12.8f, 12f, 16f, 15.2f, 12.8f };
        private static readonly float[] ShapeArrowLeft = { 8f, 5f, 4f, 9f, 8f, 13f };

        // ------------------------------------------------------------------
        // Icons
        // ------------------------------------------------------------------

        private static float DistSelf(Vector2 p)
        {
            float d = Circ(p, 12f, 7.5f, 4f);
            d = Mathf.Min(d, Seg(p, 5f, 21f, 5f, 19f));
            d = Mathf.Min(d, Arc(p, 9f, 19f, 4f, 180f, 270f));
            d = Mathf.Min(d, Seg(p, 9f, 15f, 15f, 15f));
            d = Mathf.Min(d, Arc(p, 15f, 19f, 4f, 270f, 360f));
            d = Mathf.Min(d, Seg(p, 19f, 19f, 19f, 21f));
            return d;
        }

        private static float DistUpgrades(Vector2 p)
        {
            float d = Poly(p, false, Shape0);
            d = Mathf.Min(d, Poly(p, false, Shape1));
            return d;
        }

        private static float DistMovement(Vector2 p)
        {
            return Poly(p, true, Shape2);
        }

        private static float DistPlayers(Vector2 p)
        {
            float d = Circ(p, 9f, 7.5f, 3.8f);
            d = Mathf.Min(d, Seg(p, 2.5f, 21f, 2.5f, 19f));
            d = Mathf.Min(d, Arc(p, 6.5f, 19f, 4f, 180f, 270f));
            d = Mathf.Min(d, Seg(p, 6.5f, 15f, 11.5f, 15f));
            d = Mathf.Min(d, Arc(p, 11.5f, 19f, 4f, 270f, 360f));
            d = Mathf.Min(d, Seg(p, 15.5f, 19f, 15.5f, 21f));
            d = Mathf.Min(d, Arc(p, 15.5f, 7.5f, 3.8f, -75f, 75f));
            d = Mathf.Min(d, Seg(p, 21.5f, 21f, 21.5f, 19f));
            d = Mathf.Min(d, Arc(p, 17.5f, 19f, 4f, -75f, 0f));
            return d;
        }

        private static float DistSpoofing(Vector2 p)
        {
            float d = Arc(p, 12f, 10f, 7.5f, 180f, 360f);
            d = Mathf.Min(d, Seg(p, 4.5f, 10f, 4.5f, 21.5f));
            d = Mathf.Min(d, Seg(p, 19.5f, 10f, 19.5f, 21.5f));
            d = Mathf.Min(d, Poly(p, false, Shape3));
            d = Mathf.Min(d, Dot(p, 9f, 10f, 1.15f));
            d = Mathf.Min(d, Dot(p, 15f, 10f, 1.15f));
            return d;
        }

        private static float DistLobby(Vector2 p)
        {
            float d = Poly(p, false, Shape4);
            d = Mathf.Min(d, Arc(p, 19f, 20f, 2f, 0f, 90f));
            d = Mathf.Min(d, Seg(p, 19f, 22f, 5f, 22f));
            d = Mathf.Min(d, Arc(p, 5f, 20f, 2f, 90f, 180f));
            d = Mathf.Min(d, Seg(p, 3f, 20f, 3f, 9.5f));
            d = Mathf.Min(d, Poly(p, false, Shape5));
            return d;
        }

        private static float DistEsp(Vector2 p)
        {
            // Lens built from two circular arcs, plus an iris ring.
            float d = Arc(p, 12f, 19f, 12.21f, -145f, -35f);
            d = Mathf.Min(d, Arc(p, 12f, 5f, 12.21f, 35f, 145f));
            d = Mathf.Min(d, Circ(p, 12f, 12f, 3f));
            return d;
        }

        private static float DistOverview(Vector2 p)
        {
            float d = RRect(p, 6.5f, 8f, 3.5f, 5f, 1.4f);
            d = Mathf.Min(d, RRect(p, 17.5f, 5.5f, 3.5f, 2.5f, 1.4f));
            d = Mathf.Min(d, RRect(p, 17.5f, 16f, 3.5f, 5f, 1.4f));
            d = Mathf.Min(d, RRect(p, 6.5f, 18.5f, 3.5f, 2.5f, 1.4f));
            return d;
        }

        private static float DistSpawn(Vector2 p)
        {
            float d = Circ(p, 12f, 12f, 9.5f);
            d = Mathf.Min(d, Seg(p, 12f, 7.5f, 12f, 16.5f));
            d = Mathf.Min(d, Seg(p, 7.5f, 12f, 16.5f, 12f));
            return d;
        }

        private static float DistEnemies(Vector2 p)
        {
            float d = Circ(p, 12f, 12f, 7f);
            d = Mathf.Min(d, Seg(p, 12f, 2.5f, 12f, 7f));
            d = Mathf.Min(d, Seg(p, 12f, 17f, 12f, 21.5f));
            d = Mathf.Min(d, Seg(p, 2.5f, 12f, 7f, 12f));
            d = Mathf.Min(d, Seg(p, 17f, 12f, 21.5f, 12f));
            d = Mathf.Min(d, Dot(p, 12f, 12f, 1.3f));
            return d;
        }

        private static float DistEconomy(Vector2 p)
        {
            float d = Poly(p, false, Shape6);
            d = Mathf.Min(d, Poly(p, false, Shape7));
            return d;
        }

        private static float DistCollectors(Vector2 p)
        {
            float d = Poly(p, true, Shape8);
            d = Mathf.Min(d, Poly(p, false, Shape9));
            d = Mathf.Min(d, Seg(p, 12f, 12f, 12f, 21.5f));
            return d;
        }

        private static float DistLevel(Vector2 p)
        {
            float d = Poly(p, true, Shape10);
            d = Mathf.Min(d, Poly(p, false, Shape11));
            d = Mathf.Min(d, Poly(p, false, Shape12));
            return d;
        }

        private static float DistCosmetics(Vector2 p)
        {
            return Poly(p, true, Shape13);
        }

        private static float DistSettings(Vector2 p)
        {
            float d = Seg(p, 3f, 6.5f, 12.6f, 6.5f);
            d = Mathf.Min(d, Seg(p, 17.4f, 6.5f, 21f, 6.5f));
            d = Mathf.Min(d, Circ(p, 15f, 6.5f, 2.4f));

            d = Mathf.Min(d, Seg(p, 3f, 12f, 5.6f, 12f));
            d = Mathf.Min(d, Seg(p, 10.4f, 12f, 21f, 12f));
            d = Mathf.Min(d, Circ(p, 8f, 12f, 2.4f));

            d = Mathf.Min(d, Seg(p, 3f, 17.5f, 13.6f, 17.5f));
            d = Mathf.Min(d, Seg(p, 18.4f, 17.5f, 21f, 17.5f));
            d = Mathf.Min(d, Circ(p, 16f, 17.5f, 2.4f));
            return d;
        }

        // Visualizer: a flat ground ring drawn in perspective with the item
        // floating above it - the tab's rings-under-valuables overlay.
        private static float DistVisualizer(Vector2 p)
        {
            float d = EllipseRing(p, 12f, 16.2f, 8.6f, 4.1f);
            d = Mathf.Min(d, Dot(p, 12f, 7f, 2.4f));
            return d;
        }

        // Skull: a cranium ring, two eye sockets, a nose dot and a jaw with teeth.
        private static float DistSkull(Vector2 p)
        {
            float d = Circ(p, 12f, 9f, 6.5f);                       // cranium (ring)
            d = Mathf.Min(d, Dot(p, 9f, 9f, 1.9f));                  // left eye
            d = Mathf.Min(d, Dot(p, 15f, 9f, 1.9f));                 // right eye
            d = Mathf.Min(d, Dot(p, 12f, 12f, 1.1f));               // nose
            d = Mathf.Min(d, RRect(p, 12f, 16.5f, 3.6f, 2.2f, 1.0f)); // jaw
            d = Mathf.Min(d, Seg(p, 10.5f, 14.5f, 10.5f, 18.5f));   // teeth
            d = Mathf.Min(d, Seg(p, 13.5f, 14.5f, 13.5f, 18.5f));
            d = Mathf.Min(d, Seg(p, 8.6f, 16.5f, 15.4f, 16.5f));
            return d;
        }

        // Collection point states: one circle family, so the icons read as a set.
        private static float DistStateCircle(Vector2 p)
        {
            return Circ(p, 12f, 12f, 8.5f);
        }

        private static float DistStateSurplus(Vector2 p)
        {
            float d = DistStateCircle(p);
            d = Mathf.Min(d, Seg(p, 12f, 8.5f, 12f, 15.5f));
            d = Mathf.Min(d, Seg(p, 8.5f, 12f, 15.5f, 12f));
            return d;
        }

        private static float DistStateWarning(Vector2 p)
        {
            float d = Poly(p, true, ShapeTriangle);
            d = Mathf.Min(d, Seg(p, 12f, 9.5f, 12f, 13.6f));
            d = Mathf.Min(d, Dot(p, 12f, 16.6f, 1.1f));
            return d;
        }

        private static float DistStateExtracting(Vector2 p)
        {
            float d = DistStateCircle(p);
            d = Mathf.Min(d, Seg(p, 12f, 8f, 12f, 16f));
            d = Mathf.Min(d, Poly(p, false, ShapeArrowDown));
            return d;
        }

        private static float DistStateCancel(Vector2 p)
        {
            float d = DistStateCircle(p);
            d = Mathf.Min(d, Seg(p, 9f, 9f, 15f, 15f));
            d = Mathf.Min(d, Seg(p, 15f, 9f, 9f, 15f));
            return d;
        }

        private static float DistStateTaxReturn(Vector2 p)
        {
            float d = Poly(p, false, ShapeArrowLeft);
            d = Mathf.Min(d, Seg(p, 4f, 9f, 14f, 9f));
            d = Mathf.Min(d, Arc(p, 14f, 14.5f, 5.5f, -90f, 90f));
            d = Mathf.Min(d, Seg(p, 14f, 20f, 9f, 20f));
            return d;
        }

        // Padlock; an open one has its shackle lifted off the right side.
        private static float DistLock(Vector2 p, bool closed)
        {
            float d = RRect(p, 12f, 16f, 7f, 5f, 2f);
            d = Mathf.Min(d, Seg(p, 8f, 11f, 8f, 7.5f));
            d = Mathf.Min(d, Arc(p, 12f, 7.5f, 4f, 180f, closed ? 360f : 335f));
            if (closed)
                d = Mathf.Min(d, Seg(p, 16f, 7.5f, 16f, 11f));
            return d;
        }

        private static float DistChevrons(Vector2 p, bool left)
        {
            if (left)
            {
                float a = Poly(p, false, Shape14);
                return Mathf.Min(a, Poly(p, false, Shape15));
            }

            float b = Poly(p, false, Shape16);
            return Mathf.Min(b, Poly(p, false, Shape17));
        }
    }
}
