// EspLabelProfile.cs  —  look of the ESP labels, one profile per category.
//
// The ESP tab used to draw every label with one fixed look (size, colour and
// two lines of text). Everything that the user can now tune per category lives
// in this file:
//
//   * Anchor  — one of 8 fixed points around the object (same idea as the
//               draggable dots in the mock-up);
//   * AnchorDistance — the same 8 points for the distance part, so the name and
//               the distance can be moved independently;
//   * Color   — the label colour of the category;
//   * Gap / Opacity / Shadow / Outline / Dot — the small look settings.
//
// ESPStyle reads the profile through EspLabelContext.Current, which the caller
// points at the profile of the category it is about to draw (the same pattern
// as SyncEspFontSize). Nothing here touches the menu or the overlay code.

using UnityEngine;

namespace RepoInsighware.Design
{
    // 8 fixed points. The label never floats freely: it is always attached to
    // one of them, so it cannot end up on the other side of the screen.
    public enum EspLabelAnchor
    {
        Top = 0,
        TopRight = 1,
        Right = 2,
        BottomRight = 3,
        Bottom = 4,
        BottomLeft = 5,
        Left = 6,
        TopLeft = 7
    }

    public sealed class EspLabelProfile
    {
        public EspLabelAnchor Anchor = EspLabelAnchor.Top;

        // The distance part has its own point: while both anchors are equal the
        // distance stays the second line of the plate, and as soon as they differ
        // it moves away on its own.
        public EspLabelAnchor AnchorDistance = EspLabelAnchor.Top;

        // Own colour of the category.
        public Color Color;

        public float Opacity = EspLabelDefaults.DefaultOpacity;
        public float Gap = EspLabelDefaults.DefaultGap;

        public bool Shadow;
        public bool Outline;
        public bool Dot = true;

        public EspLabelProfile(Color color)
        {
            Color = color;
        }

        // Copies the look but keeps the colour only when asked to: the "apply to
        // every category" button shares the layout, not necessarily the colours.
        public void CopyDesignFrom(EspLabelProfile other, bool copyColor)
        {
            Anchor = other.Anchor;
            AnchorDistance = other.AnchorDistance;
            Opacity = other.Opacity;
            Gap = other.Gap;
            Shadow = other.Shadow;
            Outline = other.Outline;
            Dot = other.Dot;

            if (copyColor)
                Color = other.Color;
        }

        public void ResetLook()
        {
            Anchor = EspLabelAnchor.Top;
            AnchorDistance = EspLabelAnchor.Top;
            Opacity = EspLabelDefaults.DefaultOpacity;
            Gap = EspLabelDefaults.DefaultGap;
            Shadow = false;
            Outline = false;
            Dot = true;
        }
    }

    public static class EspLabelDefaults
    {
        // Same colours the labels had before they became configurable.
        public static readonly Color Monster = new Color(0.82f, 0.65f, 0.62f, 0.92f);
        public static readonly Color Player = new Color(0.72f, 0.84f, 0.90f, 0.94f);
        public static readonly Color Item = new Color(0.82f, 0.76f, 0.60f, 0.93f);

        public const float DefaultGap = 10f;
        public const float DefaultOpacity = 1f;

        public const float MinGap = 0f;
        public const float MaxGap = 24f;
        public const float MinOpacity = 0.3f;
        public const float MaxOpacity = 1f;

        // Colours offered by the little palette that opens on the colour row.
        public static readonly Color[] Palette =
        {
            new Color(0.85f, 0.62f, 0.58f, 0.95f),
            new Color(0.50f, 0.83f, 0.91f, 0.95f),
            new Color(0.91f, 0.81f, 0.50f, 0.95f),
            new Color(0.50f, 0.86f, 0.61f, 0.95f),
            new Color(0.79f, 0.64f, 1.00f, 0.95f),
            new Color(1.00f, 0.58f, 0.25f, 0.95f),
            new Color(0.93f, 0.95f, 0.98f, 0.95f)
        };
    }

    // The profile that is being drawn right now. ESPStyle reads it instead of
    // keeping a second copy of every field, so a settings change is visible on
    // the next frame without any bookkeeping.
    public static class EspLabelContext
    {
        public static EspLabelProfile Current;

        public static EspLabelAnchor Anchor
        {
            get { return Current != null ? Current.Anchor : EspLabelAnchor.Top; }
        }

        public static EspLabelAnchor AnchorDistance
        {
            get { return Current != null ? Current.AnchorDistance : EspLabelAnchor.Top; }
        }

        // True while both parts sit on the same point, i.e. the label is one block.
        public static bool DistanceWithName
        {
            get { return AnchorDistance == Anchor; }
        }

        public static float Gap
        {
            get
            {
                return Current != null
                    ? Mathf.Clamp(Current.Gap, EspLabelDefaults.MinGap, EspLabelDefaults.MaxGap)
                    : EspLabelDefaults.DefaultGap;
            }
        }

        public static float Opacity
        {
            get
            {
                return Current != null
                    ? Mathf.Clamp(Current.Opacity, EspLabelDefaults.MinOpacity, EspLabelDefaults.MaxOpacity)
                    : EspLabelDefaults.DefaultOpacity;
            }
        }

        public static bool Shadow { get { return Current != null && Current.Shadow; } }
        public static bool Outline { get { return Current != null && Current.Outline; } }
        public static bool Dot { get { return Current == null || Current.Dot; } }

        public static void Use(EspLabelProfile profile)
        {
            Current = profile;
        }
    }
}
