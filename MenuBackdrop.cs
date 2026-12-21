// MenuBackdrop.cs  —  partial class extension for MainController
//
// Animated "warp" starfield drawn BEHIND the menu window while it is open.
//   * Medium density: a dark navy vignette (centre lighter, edges darker) so the game
//     and the menu area stay partly visible through it.
//   * ~220 stars fly out of a slowly drifting vanishing point and accelerate towards
//     the screen edges, leaving streaks (glow pass for the nearest ones).
//   * ~90 static stars twinkle in the background for depth, plus two soft nebula glows.
//   * On open the warp starts fast with long streaks and settles within ~2 s;
//     on close everything fades together with the menu.
//
// Hook: one call in MainController.OnGUI (see the patched MainController.cs):
//     if (current != null && current.type == EventType.Repaint) DrawMenuBackdrop(alpha, animatedRect);
// placed right after "float alpha = ...;" and before GUI.Window(...).
// EVERYTHING (vignette, nebula glows, dust, streaks) is clipped out of the window rectangle,
// so the backdrop never draws over / through the menu, whatever the menu opacity is.
//
// Reuses VisualEnsureLineMaterial / VisualTri / VisualRibbonW / VisualDiamond from
// WorldVisuals.cs. No per-frame allocations; all random data is generated once.

using System;
using UnityEngine;

namespace RepoInsighware
{
    public partial class MainController
    {
        // ============================================================
        // SETTINGS
        // ============================================================

        private static bool menuBackdropEnabled = true;
        private static bool menuBackdropOverWindow;     // true = stars may also show behind the window area

        private const int MenuStarCount = 220;          // flying (warp) stars
        private const int MenuDustCount = 90;           // static twinkling stars
        private const float MenuBackdropDimCenter = 0.34f;
        private const float MenuBackdropDimEdge = 0.68f;
        private const float MenuBackdropSpeed = 0.11f;  // warp cycles per second (calm state)
        private const float MenuBackdropBurst = 4.0f;   // extra speed multiplier right after opening
        private const float MenuBackdropBurstDecay = 2.0f;

        private static readonly Color MenuBackdropDim = new Color(0.012f, 0.020f, 0.045f, 1f);
        private static readonly Color MenuStarCool = new Color(0.70f, 0.85f, 1.00f, 1f);
        private static readonly Color MenuStarViolet = new Color(0.78f, 0.64f, 1.00f, 1f);
        private static readonly Color MenuGlowBlue = new Color(0.26f, 0.46f, 1.00f, 1f);
        private static readonly Color MenuGlowViolet = new Color(0.52f, 0.30f, 0.95f, 1f);

        // ============================================================
        // STATE
        // ============================================================

        private static float[] menuStarDirX, menuStarDirY, menuStarPhase, menuStarSpeed, menuStarTint, menuStarBright;
        private static float[] menuDustX, menuDustY, menuDustPhase, menuDustSpeed, menuDustSize;

        private static float menuBackdropPhase;
        private static float menuBackdropLastTime = -10f;
        private static float menuBackdropOpenStart;

        private static void MenuBackdropEnsureData()
        {
            if (menuStarDirX != null)
                return;

            System.Random rng = new System.Random(20260607);

            menuStarDirX = new float[MenuStarCount];
            menuStarDirY = new float[MenuStarCount];
            menuStarPhase = new float[MenuStarCount];
            menuStarSpeed = new float[MenuStarCount];
            menuStarTint = new float[MenuStarCount];
            menuStarBright = new float[MenuStarCount];

            for (int i = 0; i < MenuStarCount; i++)
            {
                double a = rng.NextDouble() * Math.PI * 2.0;
                menuStarDirX[i] = (float)Math.Cos(a);
                menuStarDirY[i] = (float)Math.Sin(a);
                menuStarPhase[i] = (float)rng.NextDouble();
                menuStarSpeed[i] = 0.55f + (float)rng.NextDouble() * 0.85f;
                menuStarTint[i] = (float)rng.NextDouble();
                menuStarBright[i] = 0.55f + (float)rng.NextDouble() * 0.45f;
            }

            menuDustX = new float[MenuDustCount];
            menuDustY = new float[MenuDustCount];
            menuDustPhase = new float[MenuDustCount];
            menuDustSpeed = new float[MenuDustCount];
            menuDustSize = new float[MenuDustCount];

            for (int i = 0; i < MenuDustCount; i++)
            {
                menuDustX[i] = (float)rng.NextDouble();
                menuDustY[i] = (float)rng.NextDouble();
                menuDustPhase[i] = (float)rng.NextDouble() * 6.2832f;
                menuDustSpeed[i] = 0.6f + (float)rng.NextDouble() * 1.8f;
                menuDustSize[i] = 0.8f + (float)rng.NextDouble() * 0.9f;
            }
        }

        // ============================================================
        // DRAW  (call on Repaint, before GUI.Window)
        // ============================================================

        // windowRect = the menu window in IMGUI coordinates (top-left origin). Stars and
        // streaks are clipped OUT of that rectangle, so they can never show on top of (or
        // through) the menu. The dim vignette still covers the whole screen.
        private void DrawMenuBackdrop(float alpha, Rect windowRect)
        {
            if (!menuBackdropEnabled || alpha <= 0.002f)
                return;
            if (!VisualEnsureLineMaterial())
                return;

            MenuBackdropEnsureData();

            // Window rect in GL pixel space (bottom-left origin).
            bool clip = !menuBackdropOverWindow;
            Vector4 hole = new Vector4(
                windowRect.x,
                Screen.height - windowRect.yMax,
                windowRect.xMax,
                Screen.height - windowRect.y);

            float now = Time.unscaledTime;
            float dt = Mathf.Clamp(Time.unscaledDeltaTime, 0.0001f, 0.05f);

            // A gap in drawing means the menu was closed: restart the opening burst.
            if (now - menuBackdropLastTime > 0.25f)
                menuBackdropOpenStart = now;
            menuBackdropLastTime = now;

            float boost = MenuBackdropBurst * Mathf.Exp(-(now - menuBackdropOpenStart) * MenuBackdropBurstDecay);
            menuBackdropPhase += dt * MenuBackdropSpeed * (1f + boost);

            float w = Screen.width;
            float h = Screen.height;
            Vector2 mid = new Vector2(w * 0.5f, h * 0.5f);
            Vector2 vp = new Vector2(
                mid.x + Mathf.Sin(now * 0.35f) * 14f,
                mid.y + Mathf.Cos(now * 0.27f) * 10f);
            float maxR = Mathf.Sqrt(w * w + h * h) * 0.5f * 1.1f;

            visualLineMaterial.SetPass(0);
            GL.PushMatrix();
            GL.LoadPixelMatrix();
            try
            {
                // ---------- triangles: vignette + nebula glows ----------
                GL.Begin(GL.TRIANGLES);
                try
                {
                    Color dimC = MenuBackdropAlpha(MenuBackdropDim, MenuBackdropDimCenter * alpha);
                    Color dimE = MenuBackdropAlpha(MenuBackdropDim, MenuBackdropDimEdge * alpha);
                    Vector2 c0 = new Vector2(0f, 0f);
                    Vector2 c1 = new Vector2(w, 0f);
                    Vector2 c2 = new Vector2(w, h);
                    Vector2 c3 = new Vector2(0f, h);
                    MenuBackdropTri(mid, dimC, c0, dimE, c1, dimE, clip, hole);
                    MenuBackdropTri(mid, dimC, c1, dimE, c2, dimE, clip, hole);
                    MenuBackdropTri(mid, dimC, c2, dimE, c3, dimE, clip, hole);
                    MenuBackdropTri(mid, dimC, c3, dimE, c0, dimE, clip, hole);

                    float breathe = 0.5f + 0.5f * Mathf.Sin(now * 0.6f);
                    MenuBackdropFan(vp, h * (0.58f + 0.05f * breathe),
                        MenuBackdropAlpha(MenuGlowBlue, (0.12f + 0.03f * breathe) * alpha),
                        MenuBackdropAlpha(MenuGlowBlue, 0f), clip, hole);

                    Vector2 off = new Vector2(
                        mid.x + Mathf.Sin(now * 0.21f) * w * 0.22f,
                        mid.y + Mathf.Cos(now * 0.17f) * h * 0.18f);
                    MenuBackdropFan(off, h * 0.42f,
                        MenuBackdropAlpha(MenuGlowViolet, 0.07f * alpha),
                        MenuBackdropAlpha(MenuGlowViolet, 0f), clip, hole);
                }
                finally
                {
                    GL.End();
                }

                // ---------- quads: twinkling dust + warp streaks ----------
                GL.Begin(GL.QUADS);
                try
                {
                    // static twinkling stars
                    for (int i = 0; i < MenuDustCount; i++)
                    {
                        float tw = 0.5f + 0.5f * Mathf.Sin(now * menuDustSpeed[i] + menuDustPhase[i]);
                        float a = (0.12f + 0.38f * tw) * alpha;
                        Vector2 dp = new Vector2(menuDustX[i] * w, menuDustY[i] * h);
                        if (clip && MenuBackdropInside(dp, hole, 3f))
                            continue;
                        VisualDiamond(dp,
                            menuDustSize[i] * (0.8f + 0.4f * tw),
                            MenuBackdropAlpha(Color.Lerp(MenuStarCool, Color.white, 0.4f), a));
                    }

                    // warp stars
                    float trailBase = 0.045f + 0.045f * Mathf.Min(boost, MenuBackdropBurst);
                    float inner = maxR * 0.06f;

                    for (int i = 0; i < MenuStarCount; i++)
                    {
                        float z = Mathf.Repeat(menuStarPhase[i] - menuBackdropPhase * menuStarSpeed[i], 1f);
                        float u = 1f - z;                                   // 0 far .. 1 close
                        float u0 = Mathf.Max(0f, u - trailBase * (0.4f + u));

                        float r1 = maxR * u * u;
                        float r0 = maxR * u0 * u0;
                        if (r1 > maxR * 1.05f || r1 - r0 < 0.3f)
                            continue;

                        float dx = menuStarDirX[i];
                        float dy = menuStarDirY[i];
                        Vector2 p0 = new Vector2(vp.x + dx * r0, vp.y + dy * r0);
                        Vector2 p1 = new Vector2(vp.x + dx * r1, vp.y + dy * r1);

                        float centerFade = Mathf.Clamp01(r1 / inner);              // keep the centre calm
                        float a = alpha * centerFade * Mathf.Clamp01(u * 4f) * (0.35f + 0.65f * u) * menuStarBright[i];

                        Color tint = Color.Lerp(MenuStarCool, MenuStarViolet, menuStarTint[i]);
                        Color head = MenuBackdropAlpha(Color.Lerp(tint, Color.white, 0.25f + 0.55f * u), a);
                        Color tail = MenuBackdropAlpha(tint, 0f);

                        float hw = 0.5f + 1.8f * u;
                        MenuBackdropStreak(p0, p1, hw * 0.35f, hw, tail, head, clip, hole);

                        // glow pass for the nearest stars
                        if (u > 0.55f)
                        {
                            Color gHead = MenuBackdropAlpha(tint, a * 0.20f);
                            MenuBackdropStreak(p0, p1, hw * 1.1f, hw * 3.2f, tail, gHead, clip, hole);
                        }
                    }
                }
                finally
                {
                    GL.End();
                }
            }
            finally
            {
                GL.PopMatrix();
            }
        }

        // ------------------------------------------------------------
        // Clipping: keep the backdrop out of the menu window rectangle
        // ------------------------------------------------------------

        private static bool MenuBackdropInside(Vector2 p, Vector4 r, float margin)
        {
            return p.x > r.x - margin && p.x < r.z + margin &&
                   p.y > r.y - margin && p.y < r.w + margin;
        }

        // Liang-Barsky helper.
        private static bool MenuBackdropClipTest(float p, float q, ref float t0, ref float t1)
        {
            if (Mathf.Abs(p) < 1e-6f)
                return q >= 0f;

            float r = q / p;
            if (p < 0f)
            {
                if (r > t1) return false;
                if (r > t0) t0 = r;
            }
            else
            {
                if (r < t0) return false;
                if (r < t1) t1 = r;
            }
            return true;
        }

        // Streak tail->head with a gradient; the part inside the window rect is cut out.
        private static void MenuBackdropStreak(Vector2 p0, Vector2 p1, float wTail, float wHead,
            Color cTail, Color cHead, bool clip, Vector4 hole)
        {
            if (!clip)
            {
                VisualRibbonW(p0, p1, wTail, wHead, cTail, cHead);
                return;
            }

            // Grow the hole by the ribbon width so the ribbon's sides never touch the window.
            float m = Mathf.Max(wTail, wHead) + 1f;
            hole = new Vector4(hole.x - m, hole.y - m, hole.z + m, hole.w + m);

            float t0 = 0f, t1 = 1f;
            float dx = p1.x - p0.x;
            float dy = p1.y - p0.y;

            bool overlaps =
                MenuBackdropClipTest(-dx, p0.x - hole.x, ref t0, ref t1) &&
                MenuBackdropClipTest(dx, hole.z - p0.x, ref t0, ref t1) &&
                MenuBackdropClipTest(-dy, p0.y - hole.y, ref t0, ref t1) &&
                MenuBackdropClipTest(dy, hole.w - p0.y, ref t0, ref t1);

            if (!overlaps)
            {
                VisualRibbonW(p0, p1, wTail, wHead, cTail, cHead);
                return;
            }

            if (t0 > 0.001f)
                MenuBackdropPiece(p0, p1, 0f, t0, wTail, wHead, cTail, cHead);
            if (t1 < 0.999f)
                MenuBackdropPiece(p0, p1, t1, 1f, wTail, wHead, cTail, cHead);
        }

        private static void MenuBackdropPiece(Vector2 p0, Vector2 p1, float ta, float tb,
            float wTail, float wHead, Color cTail, Color cHead)
        {
            VisualRibbonW(
                Vector2.Lerp(p0, p1, ta), Vector2.Lerp(p0, p1, tb),
                Mathf.Lerp(wTail, wHead, ta), Mathf.Lerp(wTail, wHead, tb),
                Color.Lerp(cTail, cHead, ta), Color.Lerp(cTail, cHead, tb));
        }

        // ------------------------------------------------------------
        // Triangle clipped against the window rectangle (exact, colours interpolated).
        // The area OUTSIDE the rect is split into 4 convex pieces: left, right, below, above.
        // ------------------------------------------------------------

        private static readonly Vector2[] mbPosA = new Vector2[12], mbPosB = new Vector2[12], mbPosC = new Vector2[12];
        private static readonly Color[] mbColA = new Color[12], mbColB = new Color[12], mbColC = new Color[12];

        private static void MenuBackdropTri(Vector2 a, Color ca, Vector2 b, Color cb, Vector2 c, Color cc,
            bool clip, Vector4 hole)
        {
            if (!clip)
            {
                VisualTri(a, ca, b, cb, c, cc);
                return;
            }

            float minX = Mathf.Min(a.x, Mathf.Min(b.x, c.x));
            float maxX = Mathf.Max(a.x, Mathf.Max(b.x, c.x));
            float minY = Mathf.Min(a.y, Mathf.Min(b.y, c.y));
            float maxY = Mathf.Max(a.y, Mathf.Max(b.y, c.y));

            if (maxX <= hole.x || minX >= hole.z || maxY <= hole.y || minY >= hole.w)
            {
                VisualTri(a, ca, b, cb, c, cc);
                return;
            }

            mbPosA[0] = a; mbColA[0] = ca;
            mbPosA[1] = b; mbColA[1] = cb;
            mbPosA[2] = c; mbColA[2] = cc;

            int n;

            // left of the window
            n = MenuBackdropClipHalf(mbPosA, mbColA, 3, mbPosB, mbColB, true, hole.x, false);
            MenuBackdropEmit(mbPosB, mbColB, n);

            // right of the window
            n = MenuBackdropClipHalf(mbPosA, mbColA, 3, mbPosB, mbColB, true, hole.z, true);
            MenuBackdropEmit(mbPosB, mbColB, n);

            // below the window (between left and right edges)
            n = MenuBackdropClipHalf(mbPosA, mbColA, 3, mbPosB, mbColB, true, hole.x, true);
            n = MenuBackdropClipHalf(mbPosB, mbColB, n, mbPosC, mbColC, true, hole.z, false);
            n = MenuBackdropClipHalf(mbPosC, mbColC, n, mbPosB, mbColB, false, hole.y, false);
            MenuBackdropEmit(mbPosB, mbColB, n);

            // above the window (between left and right edges)
            n = MenuBackdropClipHalf(mbPosA, mbColA, 3, mbPosB, mbColB, true, hole.x, true);
            n = MenuBackdropClipHalf(mbPosB, mbColB, n, mbPosC, mbColC, true, hole.z, false);
            n = MenuBackdropClipHalf(mbPosC, mbColC, n, mbPosB, mbColB, false, hole.w, true);
            MenuBackdropEmit(mbPosB, mbColB, n);
        }

        // Sutherland-Hodgman against one half-plane (keeps the side where coord >= bound if
        // keepGreater, otherwise coord <= bound). Returns the new vertex count.
        private static int MenuBackdropClipHalf(Vector2[] sp, Color[] sc, int n,
            Vector2[] dp, Color[] dc, bool useX, float bound, bool keepGreater)
        {
            int m = 0;
            for (int i = 0; i < n; i++)
            {
                int j = (i + 1) % n;
                Vector2 pa = sp[i];
                Vector2 pb = sp[j];

                float da = (useX ? pa.x : pa.y) - bound;
                float db = (useX ? pb.x : pb.y) - bound;
                if (!keepGreater)
                {
                    da = -da;
                    db = -db;
                }

                bool inA = da >= 0f;
                bool inB = db >= 0f;

                if (inA)
                {
                    dp[m] = pa;
                    dc[m] = sc[i];
                    m++;
                }

                if (inA != inB)
                {
                    float t = da / (da - db);
                    dp[m] = Vector2.Lerp(pa, pb, t);
                    dc[m] = Color.Lerp(sc[i], sc[j], t);
                    m++;
                }
            }
            return m;
        }

        private static void MenuBackdropEmit(Vector2[] p, Color[] c, int n)
        {
            for (int k = 1; k < n - 1; k++)
                VisualTri(p[0], c[0], p[k], c[k], p[k + 1], c[k + 1]);
        }

        // Radial gradient disc as a triangle fan.
        private static void MenuBackdropFan(Vector2 center, float radius, Color centerColor, Color rimColor,
            bool clip, Vector4 hole)
        {
            const int n = 32;
            Vector2 prev = new Vector2(center.x + radius, center.y);
            for (int i = 1; i <= n; i++)
            {
                float ang = i / (float)n * Mathf.PI * 2f;
                Vector2 next = new Vector2(center.x + Mathf.Cos(ang) * radius, center.y + Mathf.Sin(ang) * radius);
                MenuBackdropTri(center, centerColor, prev, rimColor, next, rimColor, clip, hole);
                prev = next;
            }
        }

        private static Color MenuBackdropAlpha(Color c, float a)
        {
            c.a = Mathf.Clamp01(a);
            return c;
        }
    }
}