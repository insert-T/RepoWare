// EspOverlay.cs  —  partial class extension for MainController
//
// Everything that keeps the overlay steady on screen, plus the mask that keeps it out of the
// menu.
//
//   * SnapEsp      stateful whole-pixel anchor for world icons and other overlays that
//                  intentionally want held pixel/distance values. Gameplay ESP labels use
//                  EspGameplayLabelScreen instead, so they do not inherit this lag.
//   * FollowEsp    follows a point that physics moves in steps for world overlays that
//                  intentionally need smoothing. Player, monster and item labels do not use it.
//   * EspMask      the area covered by the menu windows. Labels, boxes, icons and the GL lines
//                  are cut at its edge.

using System.Collections.Generic;
using RepoInsighware.Design;
using UnityEngine;

namespace RepoInsighware
{
    public partial class MainController
    {
        // What a label belongs to: one object may carry several of them.
        private const int EspKindMonster = 1;
        private const int EspKindItem = 2;
        private const int EspKindItemPile = 3;
        private const int EspKindPlayer = 4;
        private const int EspKindPlayerBox = 5;
        private const int EspKindIcon = 6;
        private const int EspKindCart = 7;
        private const int EspKindWorldTag = 8;

        private const float EspSnapPixels = 0.75f;
        private const float EspSnapMeters = 0.6f;

        private struct EspSnapState
        {
            public float X;
            public float Y;
            public int Meters;
        }

        private readonly Dictionary<long, EspSnapState> espSnapStates = new Dictionary<long, EspSnapState>(128);

        // Keeps the previous whole pixel until the real position has clearly left it.
        private static float SnapPixel(float raw, float held)
        {
            return Mathf.Abs(raw - held) > EspSnapPixels ? Mathf.Round(raw) : held;
        }

        private Vector2 SnapEsp(int id, int kind, Vector2 raw, float distance, out int meters)
        {
            long key = ((long)kind << 32) | (uint)id;

            EspSnapState state;
            if (!espSnapStates.TryGetValue(key, out state))
            {
                if (espSnapStates.Count > 1024)
                    espSnapStates.Clear();

                state.X = Mathf.Round(raw.x);
                state.Y = Mathf.Round(raw.y);
                state.Meters = Mathf.RoundToInt(distance);
            }
            else
            {
                state.X = SnapPixel(raw.x, state.X);
                state.Y = SnapPixel(raw.y, state.Y);
                if (Mathf.Abs(distance - state.Meters) > EspSnapMeters)
                    state.Meters = Mathf.RoundToInt(distance);
            }

            espSnapStates[key] = state;
            meters = state.Meters;
            return new Vector2(state.X, state.Y);
        }

        private static Vector2 EspViewportToScreen(Vector3 viewport)
        {
            // The game does not draw the world fullscreen: it shows its rendered
            // picture inside the "Render Texture Main" UI rect, letterboxed and
            // scaled by its own camera look (see GetVisualDisplayRect). Mapping
            // the viewport onto the full screen therefore slides every label and
            // box against the real image. Map into that display rect instead.
            // The rect is in GL screen pixels (bottom-left origin); IMGUI works
            // with a top-left origin, so y is flipped here. When the rect is the
            // full screen this is identical to the old formula.
            Rect display = GetVisualDisplayRect();
            return new Vector2(
                display.x + viewport.x * display.width,
                Screen.height - (display.y + viewport.y * display.height));
        }

        // Gameplay labels use this stateless projection. In particular, do not
        // use SnapEsp here: its held pixel/distance state is intentional for
        // boxes and icons, but a label must follow its object without lingering.
        private static Vector2 EspGameplayLabelScreen(
            Vector3 viewport, float distance, out int meters)
        {
            Vector2 screen = EspViewportToScreen(viewport);
            meters = Mathf.RoundToInt(distance);
            return new Vector2(Mathf.Round(screen.x), Mathf.Round(screen.y));
        }

        private static bool EspIsViewportVisible(Vector3 viewport, float margin = 0.01f)
        {
            return viewport.z > 0f &&
                   viewport.x >= margin && viewport.x <= 1f - margin &&
                   viewport.y >= margin && viewport.y <= 1f - margin;
        }

        // Frame-rate independent approach of a value to its target; rate is in 1/s.
        private static float EspEase(float value, float target, float rate)
        {
            return Mathf.Lerp(value, target, 1f - Mathf.Exp(-rate * Time.unscaledDeltaTime));
        }

        // ------------------------------------------------------------
        // Following a moving point
        // ------------------------------------------------------------

        private const float EspFollowTime = 0.045f;
        private const float EspFollowJump = 1.5f;       // farther than this in one frame = teleport

        private sealed class EspFollowState
        {
            public Vector3 Position;
            public Vector3 Velocity;
            public int Frame = -100;
        }

        private readonly Dictionary<int, EspFollowState> espFollowStates = new Dictionary<int, EspFollowState>(32);

        private Vector3 FollowEsp(int id, Vector3 measured)
        {
            EspFollowState state;
            if (!espFollowStates.TryGetValue(id, out state))
            {
                if (espFollowStates.Count > 256)
                    espFollowStates.Clear();
                state = new EspFollowState();
                espFollowStates[id] = state;
            }
            return FollowEsp(state, measured);
        }

        private static Vector3 FollowEsp(EspFollowState state, Vector3 measured)
        {
            int frame = Time.frameCount;
            if (state.Frame == frame)
                return state.Position;

            bool continued = frame - state.Frame <= 2;
            state.Frame = frame;

            if (!continued || (measured - state.Position).sqrMagnitude > EspFollowJump * EspFollowJump)
            {
                state.Position = measured;
                state.Velocity = Vector3.zero;
                return measured;
            }

            float dt = Time.deltaTime;
            if (dt <= 0f)
                return state.Position;

            // Predict with the known speed, then correct both the position and the speed.
            float keep = Mathf.Exp(-dt / EspFollowTime);
            Vector3 predicted = state.Position + state.Velocity * dt;
            Vector3 error = measured - predicted;
            state.Position = predicted + error * (1f - keep * keep);
            state.Velocity += error * ((1f - keep) * (1f - keep) / dt);
            return state.Position;
        }

        private void ClearEspMotion()
        {
            espSnapStates.Clear();
            enemyClientHealthCache.Clear();
            monsterEspFits.Clear();
            espFollowStates.Clear();
            playerEspShapes.Clear();
            espDesignMotions.Clear();
            espDesignMotionPrune.Clear();
            espDesignMotionPruneFrame = -1;
            espDesignDistanceTextCache.Clear();
            espDesignPreviewLayouts.Clear();
            espDesignPreviewLayoutValid = false;
            CancelEspDesignPreviewDrag();
        }

        // ============================================================
        // MENU MASK
        // ============================================================

        // The menu window as it is drawn in this frame, including its entrance motion.
        private Rect GetAnimatedMenuRect(out float alpha)
        {
            float progress = Mathf.Clamp01(menuTargetVisible ? Anim.MenuProgress : menuCloseProgress);

            // Glass Rise: the window settles upward from slightly below with a
            // long quint ease and no overshoot - like a pane of glass being set
            // down. Closing keeps the quick fade in place.
            float rise = Anim.EaseOutQuint(progress);

            Rect rect = mainWindowRect;
            if (menuTargetVisible)
                rect.y += Mathf.Lerp(22f, 0f, rise);

            alpha = menuTargetVisible ? rise : progress;
            return rect;
        }

        // Marks the menu windows of this frame. Must be paired with EspMask.Close().
        private void OpenEspMask()
        {
            EspMask.Close();
            if (!showMenu)
                return;

            float alpha;
            EspMask.AddHole(GetAnimatedMenuRect(out alpha));

            if (menuTargetVisible && activeTab == TAB_ENEMIES && enemyPopupTarget != null)
                EspMask.AddHole(enemyPopupRect);
        }
    }

    // Screen area the overlays must not touch.
    //
    // IMGUI:  for (int i = 0, n = EspMask.Split(bounds); i < n; i++)
    //         { EspMask.Enter(i); draw; EspMask.Leave(); }
    // GL:     EspMask.Tri / EspMask.Quad instead of raw vertices.
    //
    // Without a hole Split returns one unclipped pass, so the closed menu costs nothing.
    internal static class EspMask
    {
        private const int MaxHoles = 2;

        private static readonly Rect[] holes = new Rect[MaxHoles];
        private static int holeCount;

        private static Rect[] parts = new Rect[32];
        private static Rect[] spare = new Rect[32];
        private static int partCount;
        private static bool clipped;

        internal static bool Active { get { return holeCount > 0; } }

        internal static void Close()
        {
            holeCount = 0;
        }

        internal static void AddHole(Rect rect)
        {
            if (holeCount >= MaxHoles || rect.width <= 0f || rect.height <= 0f)
                return;

            // Whole pixels, rounded outwards, so no line of the overlay stays on the edge.
            holes[holeCount++] = Rect.MinMaxRect(
                Mathf.Floor(rect.xMin), Mathf.Floor(rect.yMin),
                Mathf.Ceil(rect.xMax), Mathf.Ceil(rect.yMax));
        }

        // Number of passes needed to draw something with these bounds: 0 when it is completely
        // covered, 1 when it does not touch the menu, otherwise one per visible piece.
        internal static int Split(Rect bounds)
        {
            parts[0] = bounds;
            partCount = 1;
            clipped = false;

            for (int h = 0; h < holeCount; h++)
            {
                Rect hole = holes[h];
                int count = 0;
                for (int i = 0; i < partCount; i++)
                {
                    Rect p = parts[i];
                    if (!p.Overlaps(hole))
                    {
                        spare[count++] = p;
                        continue;
                    }

                    clipped = true;
                    float top = Mathf.Max(p.yMin, hole.yMin);
                    float bottom = Mathf.Min(p.yMax, hole.yMax);

                    if (p.yMin < hole.yMin)
                        spare[count++] = Rect.MinMaxRect(p.xMin, p.yMin, p.xMax, hole.yMin);
                    if (p.yMax > hole.yMax)
                        spare[count++] = Rect.MinMaxRect(p.xMin, hole.yMax, p.xMax, p.yMax);
                    if (p.xMin < hole.xMin)
                        spare[count++] = Rect.MinMaxRect(p.xMin, top, hole.xMin, bottom);
                    if (p.xMax > hole.xMax)
                        spare[count++] = Rect.MinMaxRect(hole.xMax, top, p.xMax, bottom);
                }

                Rect[] swap = parts;
                parts = spare;
                spare = swap;
                partCount = count;
            }

            return partCount;
        }

        // Visible piece of the last Split; enough for plain rectangles, no clip needed.
        internal static Rect Part(int index)
        {
            return parts[index];
        }

        internal static void Enter(int index)
        {
            if (!clipped)
                return;

            // The scroll offset cancels the clip origin: screen coordinates stay valid inside.
            Rect part = parts[index];
            GUI.BeginClip(part, -part.position, Vector2.zero, false);
        }

        internal static void Leave()
        {
            if (clipped)
                GUI.EndClip();
        }

        // ------------------------------------------------------------
        // GL primitives (GUI pixel space: origin at the top left, y down -
        // the same space the IMGUI labels and the world-visual GL lines use)
        // ------------------------------------------------------------

        private const int MaxVertices = 16;

        private static readonly Vector2[] inPos = new Vector2[4];
        private static readonly Color[] inCol = new Color[4];

        // Two work buffers per hole: the pieces cut by one hole go on to the next.
        private static readonly Vector2[][] workPosA = NewBuffers<Vector2>(), workPosB = NewBuffers<Vector2>();
        private static readonly Color[][] workColA = NewBuffers<Color>(), workColB = NewBuffers<Color>();

        private static TValue[][] NewBuffers<TValue>()
        {
            TValue[][] buffers = new TValue[MaxHoles][];
            for (int i = 0; i < MaxHoles; i++)
                buffers[i] = new TValue[MaxVertices];
            return buffers;
        }

        // Inside GL.Begin(GL.TRIANGLES).
        internal static void Tri(Vector2 a, Color ca, Vector2 b, Color cb, Vector2 c, Color cc)
        {
            inPos[0] = a; inCol[0] = ca;
            inPos[1] = b; inCol[1] = cb;
            inPos[2] = c; inCol[2] = cc;
            Cut(0, inPos, inCol, 3, false);
        }

        // Inside GL.Begin(GL.QUADS).
        internal static void Quad(Vector2 a, Color ca, Vector2 b, Color cb,
            Vector2 c, Color cc, Vector2 d, Color cd)
        {
            inPos[0] = a; inCol[0] = ca;
            inPos[1] = b; inCol[1] = cb;
            inPos[2] = c; inCol[2] = cc;
            inPos[3] = d; inCol[3] = cd;
            Cut(0, inPos, inCol, 4, true);
        }

        private static void Cut(int index, Vector2[] pos, Color[] col, int count, bool quads)
        {
            if (count < 3)
                return;

            float minX = pos[0].x, maxX = pos[0].x, minY = pos[0].y, maxY = pos[0].y;
            for (int i = 1; i < count; i++)
            {
                if (pos[i].x < minX) minX = pos[i].x; else if (pos[i].x > maxX) maxX = pos[i].x;
                if (pos[i].y < minY) minY = pos[i].y; else if (pos[i].y > maxY) maxY = pos[i].y;
            }

            float x0 = 0f, x1 = 0f, y0 = 0f, y1 = 0f;
            for (; index < holeCount; index++)
            {
                Rect hole = holes[index];
                x0 = hole.xMin;
                x1 = hole.xMax;
                y0 = hole.yMin;
                y1 = hole.yMax;
                if (maxX > x0 && minX < x1 && maxY > y0 && minY < y1)
                    break;
            }

            if (index >= holeCount)
            {
                Emit(pos, col, count, quads);
                return;
            }

            Vector2[] pa = workPosA[index], pb = workPosB[index];
            Color[] ca = workColA[index], cb = workColB[index];

            int n = Half(pos, col, count, pa, ca, true, x0, false);     // left of the window
            Cut(index + 1, pa, ca, n, quads);
            n = Half(pos, col, count, pa, ca, true, x1, true);          // right of the window
            Cut(index + 1, pa, ca, n, quads);

            n = Half(pos, col, count, pa, ca, true, x0, true);          // the column in between
            n = Half(pa, ca, n, pb, cb, true, x1, false);
            int below = Half(pb, cb, n, pa, ca, false, y0, false);
            Cut(index + 1, pa, ca, below, quads);
            int above = Half(pb, cb, n, pa, ca, false, y1, true);
            Cut(index + 1, pa, ca, above, quads);
        }

        // Keeps the part of a convex polygon on one side of an axis-aligned line.
        private static int Half(Vector2[] pos, Color[] col, int count, Vector2[] outPos, Color[] outCol,
            bool alongX, float bound, bool keepGreater)
        {
            int written = 0;
            for (int i = 0; i < count && written < MaxVertices - 1; i++)
            {
                int j = i + 1 == count ? 0 : i + 1;
                float di = (alongX ? pos[i].x : pos[i].y) - bound;
                float dj = (alongX ? pos[j].x : pos[j].y) - bound;
                if (!keepGreater)
                {
                    di = -di;
                    dj = -dj;
                }

                if (di >= 0f)
                {
                    outPos[written] = pos[i];
                    outCol[written++] = col[i];
                }

                if ((di >= 0f) != (dj >= 0f))
                {
                    float t = di / (di - dj);
                    outPos[written] = Vector2.Lerp(pos[i], pos[j], t);
                    outCol[written++] = Color.Lerp(col[i], col[j], t);
                }
            }
            return written;
        }

        private static void Emit(Vector2[] pos, Color[] col, int count, bool quads)
        {
            if (quads && count == 4)
            {
                for (int i = 0; i < 4; i++)
                    Vertex(pos[i], col[i]);
                return;
            }

            for (int i = 1; i < count - 1; i++)
            {
                Vertex(pos[0], col[0]);
                Vertex(pos[i], col[i]);
                Vertex(pos[i + 1], col[i + 1]);
                if (quads)
                    Vertex(pos[i + 1], col[i + 1]);     // a triangle written as a flat quad
            }
        }

        private static void Vertex(Vector2 position, Color color)
        {
            GL.Color(color);
            GL.Vertex3(position.x, position.y, 0f);
        }
    }
}
