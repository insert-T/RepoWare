using System;
using System.Collections.Generic;
using UnityEngine;

namespace RepoInsighware.Design
{
    /// <summary>
    /// Central animation engine for the IMGUI-based Insightware menu.
    /// MainController only sends targets and reads interpolated values; it does not
    /// own easing state, tween velocities, hover caches, or animation timing.
    /// All timing is unscaled and each cache is ticked at most once per Unity frame.
    /// </summary>
    internal static class Anim
    {
        public const int KindSidebarHover = 1;
        public const int KindSidebarSelection = 2;
        public const int KindButtonHover = 3;
        public const int KindButtonPress = 4;
        public const int KindToggleHover = 5;
        public const int KindToggleValue = 6;
        public const int KindCardHover = 7;
        public const int KindSidebarCollapse = 8;
        public const int KindSchemeSelect = 9;

        private struct TweenKey : IEquatable<TweenKey>
        {
            public Rect Rect;
            public string Label;
            public int SubId;
            public int Kind;

            public bool Equals(TweenKey other)
            {
                return Rect.Equals(other.Rect) &&
                       SubId == other.SubId &&
                       Kind == other.Kind &&
                       string.Equals(Label, other.Label, StringComparison.Ordinal);
            }

            public override bool Equals(object obj)
            {
                return obj is TweenKey && Equals((TweenKey)obj);
            }

            // The position already separates almost every control, so the label only
            // contributes its length and edge characters instead of a full string hash.
            // Equals still compares the complete key.
            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = 17;
                    hash = hash * 31 + Rect.GetHashCode();
                    int length = Label == null ? 0 : Label.Length;
                    if (length > 0)
                        hash = hash * 31 + length * 65599 + Label[0] * 257 + Label[length - 1];
                    hash = hash * 31 + SubId;
                    hash = hash * 31 + Kind;
                    return hash;
                }
            }
        }

        // A reference type: drawing code and Tick() update the same object in place
        // instead of copying it out of the dictionary and storing it back.
        private sealed class Tween
        {
            public TweenKey Key;
            public float Value;
            public float Target;
            public float Velocity;
            public float SmoothTime;
            public int LastTouchedFrame;
        }

        private static readonly Dictionary<TweenKey, Tween> Tweens = new Dictionary<TweenKey, Tween>(256);
        private static readonly List<Tween> ActiveTweens = new List<Tween>(256);

        private static float menuProgress;
        private static float menuVelocity;
        private static float menuTarget;
        private static float menuOpenStart = -100f;
        private static float tabProgress = 1f;
        private static float tabVelocity;
        private static float tabDirection = 1f;
        // Singleton local transition (spawn sub-sections): time-based, so it
        // needs no dictionary entry and allocates nothing while running.
        private static float localTransitionStart = -100f;
        private static int lastTickFrame = -1;

        public static float MenuProgress => menuProgress;
        public static float TabProgress => tabProgress;
        public static float TabDirection => tabDirection;

        /// <summary>Reset transient animation state when the controller is created/destroyed.</summary>
        public static void Reset()
        {
            menuProgress = 0f;
            menuVelocity = 0f;
            menuTarget = 0f;
            menuOpenStart = -100f;
            tabProgress = 1f;
            tabVelocity = 0f;
            tabDirection = 1f;
            localTransitionStart = -100f;
            lastTickFrame = -1;
            Tweens.Clear();
            ActiveTweens.Clear();
        }

        /// <summary>Retargets the menu spring without restarting it mid-flight.</summary>
        public static void SetMenuTarget(bool open)
        {
            // Stamp the moment the menu starts opening (closed -> open edge
            // only), so the opening cascade can run on its own timeline.
            if (open && menuTarget < 0.5f)
                menuOpenStart = Time.unscaledTime;

            menuTarget = open ? 1f : 0f;
        }

        /// <summary>
        /// Hides the menu immediately without fade, translation, or a closing spring.
        /// The opening transition is intentionally kept animated.
        /// </summary>
        public static void HideMenuImmediately()
        {
            menuTarget = 0f;
            menuProgress = 0f;
            menuVelocity = 0f;
            menuOpenStart = -100f;
        }

        /// <summary>Starts a short content transition when the user changes tabs.</summary>
        public static void PlayTabTransition()
        {
            PlayTabTransition(1f);
        }

        /// <summary>
        /// Starts the tab transition sliding from the direction of travel:
        /// moving down the rail enters from the right, moving up from the left.
        /// </summary>
        public static void PlayTabTransition(float direction)
        {
            tabProgress = 0f;
            tabVelocity = 0f;
            if (direction < -0.01f)
                tabDirection = -1f;
            else if (direction > 0.01f)
                tabDirection = 1f;
        }

        /// <summary>Restarts the singleton local (sub-section) transition.</summary>
        public static void RestartLocalTransition()
        {
            localTransitionStart = Time.unscaledTime;
        }

        /// <summary>
        /// Eased 0..1 progress of the local transition. Returns exactly 1 when
        /// settled (the common case), so callers can skip all offset/alpha work.
        /// </summary>
        public static float LocalTransitionEase(float duration)
        {
            if (duration <= 0.001f)
                return 1f;

            float t = (Time.unscaledTime - localTransitionStart) / duration;
            if (!(t < 1f))
                return 1f;
            if (t <= 0f || float.IsNaN(t))
                return 0f;

            return EaseOutCubic(t);
        }

        /// <summary>Advance all animations once per Unity frame.</summary>
        public static void Tick(float unscaledDeltaTime)
        {
            int frame = Time.frameCount;
            if (lastTickFrame == frame)
                return;

            lastTickFrame = frame;
            float dt = Mathf.Clamp(unscaledDeltaTime, 0f, 0.05f);
            if (dt <= 0f)
                return;

            // Settled values cost nothing: SmoothDamp is skipped entirely once
            // the menu rests at its target (the idle case for most frames).
            if (!(menuProgress == menuTarget && menuVelocity == 0f))
            {
                float menuSmoothTime = menuTarget > menuProgress ? 0.235f : 0.18f;
                menuProgress = Mathf.SmoothDamp(
                    menuProgress,
                    menuTarget,
                    ref menuVelocity,
                    menuSmoothTime,
                    9f,
                    dt);

                if (Mathf.Abs(menuProgress - menuTarget) < 0.001f)
                {
                    menuProgress = menuTarget;
                    menuVelocity = 0f;
                }
            }

            if (tabProgress < 0.9999f)
            {
                tabProgress = Mathf.SmoothDamp(tabProgress, 1f, ref tabVelocity, 0.19f, 13f, dt);
                if (tabProgress > 0.9999f)
                {
                    tabProgress = 1f;
                    tabVelocity = 0f;
                }
            }

            // Update the small set of cached control tweens without enumerator or LINQ allocations.
            // Inactive settled entries are pruned to keep the cache bounded over long sessions.
            for (int i = 0; i < ActiveTweens.Count;)
            {
                Tween tween = ActiveTweens[i];

                // Most cached tweens are settled most of the time; skip the
                // SmoothDamp math for them and only run the prune check below.
                if (!(tween.Value == tween.Target && tween.Velocity == 0f))
                {
                    tween.Value = Mathf.SmoothDamp(
                        tween.Value,
                        tween.Target,
                        ref tween.Velocity,
                        tween.SmoothTime,
                        14f,
                        dt);

                    if (Mathf.Abs(tween.Value - tween.Target) < 0.0015f)
                    {
                        tween.Value = tween.Target;
                        tween.Velocity = 0f;
                    }
                }

                bool settled = tween.Value == tween.Target && Mathf.Abs(tween.Velocity) < 0.001f;
                bool stale = frame - tween.LastTouchedFrame > 900;
                if (settled && stale)
                {
                    Tweens.Remove(tween.Key);
                    ActiveTweens[i] = ActiveTweens[ActiveTweens.Count - 1];
                    ActiveTweens.RemoveAt(ActiveTweens.Count - 1);
                    continue;
                }

                i++;
            }
        }

        public static float EaseOutCubic(float value)
        {
            float t = Mathf.Clamp01(value);
            float inv = 1f - t;
            return 1f - inv * inv * inv;
        }

        /// <summary>Long, soft ease-out with no overshoot: fast start, silent landing.</summary>
        public static float EaseOutQuint(float value)
        {
            float t = Mathf.Clamp01(value);
            float inv = 1f - t;
            return 1f - inv * inv * inv * inv * inv;
        }

        /// <summary>
        /// 0..1 reveal of the liquid-glass backdrop while the menu opens. The blur
        /// starts fading in slightly after the window surface and settles with it,
        /// so the glass looks like it materialises instead of sliding in.
        /// </summary>
        public static float GlassRevealEase()
        {
            float t = Mathf.InverseLerp(0.10f, 0.92f, menuProgress);
            return EaseOutCubic(t);
        }

        /// <summary>
        /// Cascade step for one tier of menu content while the menu opens:
        /// 0 when the tier has not started, 1 once it has risen into place.
        /// Exactly 1 while the menu is closing or fully open, so callers can
        /// skip all offset and alpha work on the normal hot path.
        /// </summary>
        public static float MenuCascadeEase(float delay, float duration)
        {
            if (menuTarget < 0.5f)
                return 1f;

            if (duration <= 0.001f)
                return 1f;

            float t = (Time.unscaledTime - menuOpenStart - delay) / duration;
            if (!(t < 1f))
                return 1f;
            if (t <= 0f || float.IsNaN(t))
                return 0f;

            return EaseOutQuint(t);
        }

        /// <summary>Classic smoothstep (0 at both ends' slopes, raised-cosine feel).</summary>
        public static float Smooth01(float value)
        {
            float t = Mathf.Clamp01(value);
            return t * t * (3f - 2f * t);
        }

        /// <summary>
        /// Ease-out with a small overshoot past 1 near the end, for a gentle
        /// "settle" bounce on entrances. Callers that need a hard 0..1 range
        /// (alpha, sizes) should keep using EaseOutCubic/Smooth01.
        /// </summary>
        public static float EaseOutBack(float value, float overshoot = 1.35f)
        {
            float t = Mathf.Clamp01(value);
            float inv = t - 1f;
            float c1 = overshoot;
            float c3 = c1 + 1f;
            return 1f + c3 * inv * inv * inv + c1 * inv * inv;
        }

        /// <summary>Small continuous pulse for a selected navigation marker.</summary>
        public static float Pulse01(float unscaledTime, float frequency)
        {
            return 0.5f + 0.5f * Mathf.Sin(unscaledTime * frequency);
        }

        /// <summary>Fades a UI control toward its current hover state.</summary>
        public static float HoverProgress(Rect rect, string label, bool hovered, int kind)
        {
            return HoverProgress(rect, label, 0, hovered, kind);
        }

        /// <summary>
        /// HoverProgress keyed by a constant label plus a numeric sub-id, so
        /// per-row keys need no string concatenation allocation on Repaint.
        /// </summary>
        public static float HoverProgress(Rect rect, string label, int subId, bool hovered, int kind)
        {
            TweenKey id = MakeKey(rect, label, subId, kind);
            Tween tween = GetOrCreate(id, 0f, 0.105f);
            tween.Target = hovered ? 1f : 0f;
            tween.SmoothTime = 0.105f;
            tween.LastTouchedFrame = Time.frameCount;
            return tween.Value;
        }

        /// <summary>Interpolates a persistent boolean state, e.g. the toggle thumb position.</summary>
        public static float ValueProgress(Rect rect, string label, bool enabled, int kind, float smoothTime = 0.16f)
        {
            TweenKey id = MakeKey(rect, label, kind);
            float target = enabled ? 1f : 0f;
            Tween tween = GetOrCreate(id, target, smoothTime);
            tween.Target = target;
            tween.SmoothTime = Mathf.Clamp(smoothTime, 0.06f, 0.45f);
            tween.LastTouchedFrame = Time.frameCount;
            return tween.Value;
        }

        private static readonly Rect SingletonRect = new Rect(0f, 0f, 1f, 1f);

        /// <summary>
        /// 0 = sidebar fully expanded, 1 = collapsed to the icon rail. The rectangle that
        /// normally keys a tween is constant here, because the sidebar width itself animates.
        /// </summary>
        public static float Rail(bool collapsed)
        {
            return ValueProgress(SingletonRect, "sidebar.rail", collapsed, KindSidebarCollapse, 0.17f);
        }

        /// <summary>Creates a short press flash that fades out smoothly.</summary>
        public static void TriggerPress(Rect rect, string label, int kind)
        {
            TriggerPress(rect, label, 0, kind);
        }

        /// <summary>TriggerPress keyed by a constant label plus a numeric sub-id.</summary>
        public static void TriggerPress(Rect rect, string label, int subId, int kind)
        {
            TweenKey id = MakeKey(rect, label, subId, kind);
            Tween tween = GetOrCreate(id, 0f, 0.12f);
            tween.Value = 1f;
            tween.Target = 0f;
            tween.Velocity = 0f;
            tween.SmoothTime = 0.12f;
            tween.LastTouchedFrame = Time.frameCount;
        }

        /// <summary>Reads a press flash; absent controls are fully idle.</summary>
        public static float PressProgress(Rect rect, string label, int kind)
        {
            return PressProgress(rect, label, 0, kind);
        }

        /// <summary>PressProgress keyed by a constant label plus a numeric sub-id.</summary>
        public static float PressProgress(Rect rect, string label, int subId, int kind)
        {
            TweenKey id = MakeKey(rect, label, subId, kind);
            Tween tween;
            if (!Tweens.TryGetValue(id, out tween))
                return 0f;

            tween.LastTouchedFrame = Time.frameCount;
            return tween.Value;
        }

        private static Tween GetOrCreate(TweenKey id, float initialValue, float smoothTime)
        {
            Tween tween;
            if (Tweens.TryGetValue(id, out tween))
                return tween;

            tween = new Tween
            {
                Key = id,
                Value = initialValue,
                Target = initialValue,
                Velocity = 0f,
                SmoothTime = smoothTime,
                LastTouchedFrame = Time.frameCount
            };

            Tweens.Add(id, tween);
            ActiveTweens.Add(tween);
            return tween;
        }

        private static TweenKey MakeKey(Rect rect, string label, int kind)
        {
            return new TweenKey { Rect = rect, Label = label, SubId = 0, Kind = kind };
        }

        private static TweenKey MakeKey(Rect rect, string label, int subId, int kind)
        {
            return new TweenKey { Rect = rect, Label = label, SubId = subId, Kind = kind };
        }
    }
}
