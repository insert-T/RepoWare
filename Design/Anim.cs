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
            public int Kind;

            public bool Equals(TweenKey other)
            {
                return Rect.Equals(other.Rect) &&
                       Kind == other.Kind &&
                       string.Equals(Label, other.Label, StringComparison.Ordinal);
            }

            public override bool Equals(object obj)
            {
                return obj is TweenKey && Equals((TweenKey)obj);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = 17;
                    hash = hash * 31 + Rect.GetHashCode();
                    hash = hash * 31 + (Label == null ? 0 : StringComparer.Ordinal.GetHashCode(Label));
                    hash = hash * 31 + Kind;
                    return hash;
                }
            }
        }

        private struct Tween
        {
            public float Value;
            public float Target;
            public float Velocity;
            public float SmoothTime;
            public int LastTouchedFrame;
        }

        private static readonly Dictionary<TweenKey, Tween> Tweens = new Dictionary<TweenKey, Tween>(256);
        private static readonly List<TweenKey> TweenIds = new List<TweenKey>(256);

        private static float menuProgress;
        private static float menuVelocity;
        private static float menuTarget;
        private static float tabProgress = 1f;
        private static float tabVelocity;
        private static int lastTickFrame = -1;

        public static float MenuProgress => menuProgress;
        public static float TabProgress => tabProgress;

        /// <summary>Reset transient animation state when the controller is created/destroyed.</summary>
        public static void Reset()
        {
            menuProgress = 0f;
            menuVelocity = 0f;
            menuTarget = 0f;
            tabProgress = 1f;
            tabVelocity = 0f;
            lastTickFrame = -1;
            Tweens.Clear();
            TweenIds.Clear();
        }

        /// <summary>Retargets the menu spring without restarting it mid-flight.</summary>
        public static void SetMenuTarget(bool open)
        {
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
        }

        /// <summary>Starts a short content transition when the user changes tabs.</summary>
        public static void PlayTabTransition()
        {
            tabProgress = 0f;
            tabVelocity = 0f;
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
            for (int i = 0; i < TweenIds.Count;)
            {
                TweenKey id = TweenIds[i];
                Tween tween;
                if (!Tweens.TryGetValue(id, out tween))
                {
                    TweenIds[i] = TweenIds[TweenIds.Count - 1];
                    TweenIds.RemoveAt(TweenIds.Count - 1);
                    continue;
                }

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

                bool settled = tween.Value == tween.Target && Mathf.Abs(tween.Velocity) < 0.001f;
                bool stale = frame - tween.LastTouchedFrame > 900;
                if (settled && stale)
                {
                    Tweens.Remove(id);
                    TweenIds[i] = TweenIds[TweenIds.Count - 1];
                    TweenIds.RemoveAt(TweenIds.Count - 1);
                    continue;
                }

                Tweens[id] = tween;
                i++;
            }
        }

        public static float EaseOutCubic(float value)
        {
            float t = Mathf.Clamp01(value);
            float inv = 1f - t;
            return 1f - inv * inv * inv;
        }

        /// <summary>Small continuous pulse for a selected navigation marker.</summary>
        public static float Pulse01(float unscaledTime, float frequency)
        {
            return 0.5f + 0.5f * Mathf.Sin(unscaledTime * frequency);
        }

        /// <summary>Fades a UI control toward its current hover state.</summary>
        public static float HoverProgress(Rect rect, string label, bool hovered, int kind)
        {
            TweenKey id = MakeKey(rect, label, kind);
            Tween tween = GetOrCreate(id, 0f, 0.105f);
            tween.Target = hovered ? 1f : 0f;
            tween.SmoothTime = 0.105f;
            tween.LastTouchedFrame = Time.frameCount;
            Tweens[id] = tween;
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
            Tweens[id] = tween;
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
            TweenKey id = MakeKey(rect, label, kind);
            Tween tween = GetOrCreate(id, 0f, 0.12f);
            tween.Value = 1f;
            tween.Target = 0f;
            tween.Velocity = 0f;
            tween.SmoothTime = 0.12f;
            tween.LastTouchedFrame = Time.frameCount;
            Tweens[id] = tween;
        }

        /// <summary>Reads a press flash; absent controls are fully idle.</summary>
        public static float PressProgress(Rect rect, string label, int kind)
        {
            TweenKey id = MakeKey(rect, label, kind);
            Tween tween;
            if (!Tweens.TryGetValue(id, out tween))
                return 0f;

            tween.LastTouchedFrame = Time.frameCount;
            Tweens[id] = tween;
            return tween.Value;
        }

        private static Tween GetOrCreate(TweenKey id, float initialValue, float smoothTime)
        {
            Tween tween;
            if (Tweens.TryGetValue(id, out tween))
                return tween;

            tween = new Tween
            {
                Value = initialValue,
                Target = initialValue,
                Velocity = 0f,
                SmoothTime = smoothTime,
                LastTouchedFrame = Time.frameCount
            };

            Tweens.Add(id, tween);
            TweenIds.Add(id);
            return tween;
        }

        private static TweenKey MakeKey(Rect rect, string label, int kind)
        {
            return new TweenKey { Rect = rect, Label = label, Kind = kind };
        }
    }
}
