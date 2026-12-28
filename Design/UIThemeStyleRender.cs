using System;
using System.Collections.Generic;
using UnityEngine;
using System.Text;
using RepoInsighware;


namespace Insightware.Styles
{
    public static class UIThemeStyleRender
    {
        // ============================================================
        // COLOUR SCHEMES
        // ============================================================
        // Five brand colourways share one palette structure. Everything that is
        // colour dependent (surfaces, controls, accents, text) is read from
        // Palette, so switching a scheme is: SetScheme -> rebuild textures.

        public const int SchemeFrost = 0;
        public const int SchemeMono = 1;
        public const int SchemeViolet = 2;
        public const int SchemeEmber = 3;
        public const int SchemeOcean = 4;
        // Aurora was removed from the picker: the constant stays so the dormant
        // palette code keeps compiling, but SchemeCount excludes it, so the
        // theme can never be switched to Aurora any more.
        public const int SchemeAurora = 5;
        public const int SchemeCount = 5;

        public sealed class ThemePalette
        {
            public string Name;

            // Brand
            public Color Accent;
            public Color AccentGlow;
            public Color AccentDim;
            public Color AccentActive;
            public Color BrandFrom;
            public Color BrandTo;
            public Color TileFill;
            public Color TileBorder;

            // Text
            public Color TextHeader;
            public Color TextMuted;
            public Color ExpiryText;

            // Surfaces
            public Color BgTop;
            public Color BgBottom;
            public Color Keyline;
            public Color WindowA;
            public Color WindowB;
            public Color PanelA;
            public Color PanelB;
            public Color HoverA;
            public Color FieldA;
            public Color FieldFocus;
            public Color ButtonA;
            public Color ButtonHover;
            public Color ButtonActive;
            public Color ToggleA;
            public Color ToggleOnBg;
            public Color StatusA;

            // Switch / slider
            public Color SwitchOff;
            public Color SwitchOn;
            public Color SwitchKnob;
            public Color SwitchKnobOn;
            public Color SliderTrack;
            public Color SliderTrackEdge;

            // Scrollbar
            public Color ScrollTrack;
            public Color ScrollThumb;
            public Color ScrollThumbHover;
        }

        private static readonly string[] schemeNames = { "Frost", "Mono", "Violet", "Ember", "Ocean" };

        private static Color Rgba(float r, float g, float b, float a = 1f)
        {
            return new Color(r, g, b, a);
        }

        private static ThemePalette BuildPalette(int scheme)
        {
            ThemePalette p = new ThemePalette();

            switch (scheme)
            {
                case SchemeMono:
                    // Black and clean white. Neutral greys only; the accent is white.
                    p.Name = "Mono";
                    p.Accent = Rgba(0.94f, 0.94f, 0.95f);
                    p.AccentGlow = Rgba(1.00f, 1.00f, 1.00f);
                    p.AccentDim = Rgba(0.19f, 0.19f, 0.20f);
                    p.AccentActive = Rgba(1.00f, 1.00f, 1.00f);
                    p.BrandFrom = Rgba(1.00f, 1.00f, 1.00f);
                    p.BrandTo = Rgba(0.62f, 0.62f, 0.65f);
                    p.TileFill = Rgba(1.00f, 1.00f, 1.00f, 0.07f);
                    p.TileBorder = Rgba(0.60f, 0.60f, 0.64f, 0.42f);
                    p.TextHeader = Rgba(0.96f, 0.96f, 0.97f);
                    p.TextMuted = Rgba(0.58f, 0.58f, 0.61f);
                    p.ExpiryText = Rgba(0.80f, 0.80f, 0.83f);
                    p.BgTop = Rgba(0.050f, 0.050f, 0.054f, 0.97f);
                    p.BgBottom = Rgba(0.032f, 0.032f, 0.036f, 0.97f);
                    p.Keyline = Rgba(0.90f, 0.90f, 0.93f);
                    // Smoked monochrome glass: the camera blur remains visible through
                    // layered surfaces, while the near-black tint protects text contrast.
                    p.WindowA = Rgba(0.025f, 0.025f, 0.028f, 0.62f);
                    p.WindowB = Rgba(0.020f, 0.020f, 0.023f, 0.78f);
                    p.PanelA = Rgba(0.075f, 0.075f, 0.080f, 0.66f);
                    p.PanelB = Rgba(0.052f, 0.052f, 0.057f, 0.68f);
                    p.HoverA = Rgba(0.135f, 0.135f, 0.142f, 0.82f);
                    p.FieldA = Rgba(0.025f, 0.025f, 0.028f, 0.82f);
                    p.FieldFocus = Rgba(0.105f, 0.105f, 0.112f, 0.90f);
                    p.ButtonA = Rgba(0.070f, 0.070f, 0.076f, 0.78f);
                    p.ButtonHover = Rgba(0.145f, 0.145f, 0.152f, 0.86f);
                    p.ButtonActive = Rgba(0.205f, 0.205f, 0.215f, 0.92f);
                    p.ToggleA = Rgba(0.035f, 0.035f, 0.039f, 0.82f);
                    p.ToggleOnBg = Rgba(0.13f, 0.13f, 0.14f, 0.86f);
                    p.StatusA = Rgba(0.040f, 0.040f, 0.044f, 0.78f);
                    p.SwitchOff = Rgba(0.20f, 0.20f, 0.215f);
                    p.SwitchOn = Rgba(0.93f, 0.93f, 0.94f, 0.96f);
                    p.SwitchKnob = Rgba(0.86f, 0.86f, 0.88f);
                    p.SwitchKnobOn = Rgba(0.055f, 0.055f, 0.060f);
                    p.SliderTrack = Rgba(0.17f, 0.17f, 0.18f);
                    p.SliderTrackEdge = Rgba(0.14f, 0.14f, 0.15f);
                    p.ScrollTrack = Rgba(0.30f, 0.30f, 0.32f, 0.16f);
                    p.ScrollThumb = Rgba(0.62f, 0.62f, 0.65f, 0.70f);
                    p.ScrollThumbHover = Rgba(0.94f, 0.94f, 0.96f, 0.96f);
                    break;

                case SchemeViolet:
                    // Deep violet-tinted blacks, a moderate violet accent, near-white text.
                    p.Name = "Violet";
                    p.Accent = Rgba(0.60f, 0.50f, 0.98f);
                    p.AccentGlow = Rgba(0.73f, 0.65f, 1.00f);
                    p.AccentDim = Rgba(0.20f, 0.17f, 0.28f);
                    p.AccentActive = Rgba(0.80f, 0.72f, 1.00f);
                    p.BrandFrom = Rgba(0.98f, 0.97f, 1.00f);
                    p.BrandTo = Rgba(0.70f, 0.62f, 0.96f);
                    p.TileFill = Rgba(1.00f, 1.00f, 1.00f, 0.07f);
                    p.TileBorder = Rgba(0.40f, 0.32f, 0.70f, 0.50f);
                    p.TextHeader = Rgba(0.96f, 0.95f, 0.99f);
                    p.TextMuted = Rgba(0.60f, 0.58f, 0.69f);
                    p.ExpiryText = Rgba(0.84f, 0.80f, 0.95f);
                    p.BgTop = Rgba(0.066f, 0.056f, 0.092f, 0.97f);
                    p.BgBottom = Rgba(0.040f, 0.034f, 0.058f, 0.97f);
                    p.Keyline = Rgba(0.58f, 0.50f, 0.88f);
                    p.WindowA = Rgba(0.040f, 0.034f, 0.060f, 0.66f);
                    p.WindowB = Rgba(0.028f, 0.023f, 0.044f, 0.98f);
                    p.PanelA = Rgba(0.066f, 0.057f, 0.094f, 0.99f);
                    p.PanelB = Rgba(0.050f, 0.043f, 0.075f, 0.99f);
                    p.HoverA = Rgba(0.092f, 0.078f, 0.135f, 0.99f);
                    p.FieldA = Rgba(0.034f, 0.029f, 0.052f);
                    p.FieldFocus = Rgba(0.058f, 0.049f, 0.088f);
                    p.ButtonA = Rgba(0.070f, 0.060f, 0.102f, 0.99f);
                    p.ButtonHover = Rgba(0.105f, 0.088f, 0.158f);
                    p.ButtonActive = Rgba(0.150f, 0.120f, 0.235f);
                    p.ToggleA = Rgba(0.045f, 0.038f, 0.068f);
                    p.ToggleOnBg = Rgba(0.085f, 0.070f, 0.135f);
                    p.StatusA = Rgba(0.050f, 0.042f, 0.076f, 0.96f);
                    p.SwitchOff = Rgba(0.19f, 0.17f, 0.27f);
                    p.SwitchOn = Rgba(0.60f, 0.50f, 0.98f, 0.96f);
                    p.SwitchKnob = Rgba(0.94f, 0.92f, 1.00f);
                    p.SwitchKnobOn = Rgba(0.97f, 0.96f, 1.00f);
                    p.SliderTrack = Rgba(0.18f, 0.16f, 0.25f);
                    p.SliderTrackEdge = Rgba(0.14f, 0.12f, 0.20f);
                    p.ScrollTrack = Rgba(0.075f, 0.060f, 0.11f, 0.72f);
                    p.ScrollThumb = Rgba(0.48f, 0.40f, 0.72f, 0.90f);
                    p.ScrollThumbHover = Rgba(0.70f, 0.62f, 0.98f, 0.98f);
                    break;

                case SchemeAurora:
                {
                    // Living dark-blue glass. The static palette is tinted by the
                    // chosen Aurora accent; the Accent/AccentGlow properties
                    // additionally drift around that hue every frame.
                    Color auroraBase = GetAuroraBaseAccent(auroraAccentChoice);
                    p.Name = "Aurora";
                    p.Accent = auroraBase;
                    p.AccentGlow = Color.Lerp(auroraBase, Color.white, 0.35f);
                    p.AccentDim = Color.Lerp(auroraBase, Color.black, 0.78f);
                    p.AccentActive = Color.Lerp(auroraBase, Color.white, 0.18f);
                    p.BrandFrom = Rgba(0.95f, 0.97f, 1.00f);
                    p.BrandTo = auroraBase;
                    p.TileFill = Rgba(1.00f, 1.00f, 1.00f, 0.07f);
                    p.TileBorder = Rgba(0.30f, 0.45f, 0.80f, 0.50f);
                    p.TextHeader = Rgba(0.95f, 0.96f, 0.99f);
                    p.TextMuted = Rgba(0.58f, 0.64f, 0.78f);
                    p.ExpiryText = Rgba(0.80f, 0.87f, 1.00f);
                    p.BgTop = Rgba(0.040f, 0.055f, 0.110f, 0.97f);
                    p.BgBottom = Rgba(0.025f, 0.035f, 0.075f, 0.97f);
                    p.Keyline = Rgba(0.40f, 0.60f, 0.98f);
                    p.WindowA = Rgba(0.025f, 0.040f, 0.085f, 0.66f);
                    p.WindowB = Rgba(0.018f, 0.030f, 0.065f, 0.98f);
                    p.PanelA = Rgba(0.045f, 0.060f, 0.115f, 0.99f);
                    p.PanelB = Rgba(0.035f, 0.048f, 0.095f, 0.99f);
                    p.HoverA = Rgba(0.070f, 0.090f, 0.160f, 0.99f);
                    p.FieldA = Rgba(0.030f, 0.045f, 0.090f);
                    p.FieldFocus = Rgba(0.055f, 0.080f, 0.150f);
                    p.ButtonA = Rgba(0.055f, 0.075f, 0.135f, 0.99f);
                    p.ButtonHover = Rgba(0.080f, 0.110f, 0.190f);
                    p.ButtonActive = Rgba(0.110f, 0.160f, 0.270f);
                    p.ToggleA = Rgba(0.040f, 0.055f, 0.105f);
                    Color auroraToggleOn = Color.Lerp(auroraBase, Color.black, 0.72f);
                    p.ToggleOnBg = new Color(auroraToggleOn.r, auroraToggleOn.g, auroraToggleOn.b, 0.90f);
                    p.StatusA = Rgba(0.040f, 0.055f, 0.100f, 0.96f);
                    p.SwitchOff = Rgba(0.18f, 0.22f, 0.34f);
                    p.SwitchOn = new Color(auroraBase.r, auroraBase.g, auroraBase.b, 0.96f);
                    p.SwitchKnob = Rgba(0.92f, 0.95f, 1.00f);
                    p.SwitchKnobOn = Rgba(0.96f, 0.98f, 1.00f);
                    p.SliderTrack = Rgba(0.17f, 0.21f, 0.33f);
                    p.SliderTrackEdge = Rgba(0.13f, 0.17f, 0.27f);
                    p.ScrollTrack = Rgba(0.05f, 0.08f, 0.16f, 0.60f);
                    p.ScrollThumb = Color.Lerp(auroraBase, Color.black, 0.35f);
                    p.ScrollThumbHover = Color.Lerp(auroraBase, Color.white, 0.25f);
                    break;
                }

                case SchemeEmber:
                    // Warm ember accent over deep warm blacks.
                    p.Name = "Ember";
                    p.Accent = Rgba(1.00f, 0.58f, 0.24f);
                    p.AccentGlow = Rgba(1.00f, 0.72f, 0.42f);
                    p.AccentDim = Rgba(0.27f, 0.17f, 0.11f);
                    p.AccentActive = Rgba(1.00f, 0.66f, 0.32f);
                    p.BrandFrom = Rgba(1.00f, 0.97f, 0.94f);
                    p.BrandTo = Rgba(1.00f, 0.66f, 0.36f);
                    p.TileFill = Rgba(1.00f, 1.00f, 1.00f, 0.07f);
                    p.TileBorder = Rgba(0.72f, 0.40f, 0.20f, 0.50f);
                    p.TextHeader = Rgba(0.98f, 0.96f, 0.94f);
                    p.TextMuted = Rgba(0.70f, 0.62f, 0.57f);
                    p.ExpiryText = Rgba(0.92f, 0.82f, 0.74f);
                    p.BgTop = Rgba(0.082f, 0.062f, 0.050f, 0.97f);
                    p.BgBottom = Rgba(0.052f, 0.039f, 0.032f, 0.97f);
                    p.Keyline = Rgba(0.95f, 0.55f, 0.26f);
                    p.WindowA = Rgba(0.052f, 0.038f, 0.030f, 0.66f);
                    p.WindowB = Rgba(0.036f, 0.026f, 0.021f, 0.98f);
                    p.PanelA = Rgba(0.082f, 0.060f, 0.047f, 0.99f);
                    p.PanelB = Rgba(0.062f, 0.045f, 0.036f, 0.99f);
                    p.HoverA = Rgba(0.120f, 0.086f, 0.066f, 0.99f);
                    p.FieldA = Rgba(0.044f, 0.032f, 0.026f);
                    p.FieldFocus = Rgba(0.078f, 0.056f, 0.044f);
                    p.ButtonA = Rgba(0.084f, 0.061f, 0.048f, 0.99f);
                    p.ButtonHover = Rgba(0.128f, 0.092f, 0.070f);
                    p.ButtonActive = Rgba(0.185f, 0.128f, 0.094f);
                    p.ToggleA = Rgba(0.056f, 0.041f, 0.032f);
                    p.ToggleOnBg = Rgba(0.118f, 0.078f, 0.052f);
                    p.StatusA = Rgba(0.060f, 0.043f, 0.034f, 0.96f);
                    p.SwitchOff = Rgba(0.27f, 0.20f, 0.16f);
                    p.SwitchOn = Rgba(1.00f, 0.58f, 0.24f, 0.96f);
                    p.SwitchKnob = Rgba(0.98f, 0.94f, 0.90f);
                    p.SwitchKnobOn = Rgba(0.10f, 0.06f, 0.03f);
                    p.SliderTrack = Rgba(0.24f, 0.18f, 0.14f);
                    p.SliderTrackEdge = Rgba(0.19f, 0.14f, 0.11f);
                    p.ScrollTrack = Rgba(0.10f, 0.07f, 0.05f, 0.60f);
                    p.ScrollThumb = Rgba(0.72f, 0.45f, 0.26f, 0.90f);
                    p.ScrollThumbHover = Rgba(1.00f, 0.62f, 0.32f, 0.98f);
                    break;

                case SchemeOcean:
                    // Deep sea glass: blue-green blacks with a clear cyan accent.
                    p.Name = "Ocean";
                    p.Accent = Rgba(0.22f, 0.78f, 0.86f);
                    p.AccentGlow = Rgba(0.42f, 0.90f, 0.96f);
                    p.AccentDim = Rgba(0.10f, 0.22f, 0.25f);
                    p.AccentActive = Rgba(0.34f, 0.88f, 0.94f);
                    p.BrandFrom = Rgba(0.94f, 0.99f, 1.00f);
                    p.BrandTo = Rgba(0.40f, 0.84f, 0.92f);
                    p.TileFill = Rgba(1.00f, 1.00f, 1.00f, 0.07f);
                    p.TileBorder = Rgba(0.18f, 0.50f, 0.58f, 0.50f);
                    p.TextHeader = Rgba(0.93f, 0.98f, 0.99f);
                    p.TextMuted = Rgba(0.55f, 0.66f, 0.70f);
                    p.ExpiryText = Rgba(0.78f, 0.90f, 0.93f);
                    p.BgTop = Rgba(0.042f, 0.070f, 0.078f, 0.97f);
                    p.BgBottom = Rgba(0.026f, 0.046f, 0.052f, 0.97f);
                    p.Keyline = Rgba(0.24f, 0.72f, 0.80f);
                    p.WindowA = Rgba(0.028f, 0.052f, 0.060f, 0.66f);
                    p.WindowB = Rgba(0.019f, 0.036f, 0.042f, 0.98f);
                    p.PanelA = Rgba(0.046f, 0.076f, 0.086f, 0.99f);
                    p.PanelB = Rgba(0.034f, 0.056f, 0.064f, 0.99f);
                    p.HoverA = Rgba(0.066f, 0.108f, 0.120f, 0.99f);
                    p.FieldA = Rgba(0.030f, 0.052f, 0.060f);
                    p.FieldFocus = Rgba(0.052f, 0.088f, 0.100f);
                    p.ButtonA = Rgba(0.048f, 0.080f, 0.090f, 0.99f);
                    p.ButtonHover = Rgba(0.070f, 0.118f, 0.132f);
                    p.ButtonActive = Rgba(0.098f, 0.164f, 0.184f);
                    p.ToggleA = Rgba(0.034f, 0.058f, 0.066f);
                    p.ToggleOnBg = Rgba(0.048f, 0.104f, 0.116f);
                    p.StatusA = Rgba(0.036f, 0.062f, 0.070f, 0.96f);
                    p.SwitchOff = Rgba(0.16f, 0.26f, 0.29f);
                    p.SwitchOn = Rgba(0.22f, 0.78f, 0.86f, 0.96f);
                    p.SwitchKnob = Rgba(0.92f, 0.98f, 0.99f);
                    p.SwitchKnobOn = Rgba(0.04f, 0.08f, 0.09f);
                    p.SliderTrack = Rgba(0.15f, 0.23f, 0.26f);
                    p.SliderTrackEdge = Rgba(0.12f, 0.19f, 0.21f);
                    p.ScrollTrack = Rgba(0.03f, 0.07f, 0.08f, 0.60f);
                    p.ScrollThumb = Rgba(0.16f, 0.50f, 0.56f, 0.90f);
                    p.ScrollThumbHover = Rgba(0.30f, 0.74f, 0.82f, 0.98f);
                    break;

                default:
                    // Frost: the original graphite + cool blue scheme.
                    p.Name = "Frost";
                    p.Accent = Rgba(0.31f, 0.55f, 1.00f);
                    p.AccentGlow = Rgba(0.46f, 0.67f, 1.00f);
                    p.AccentDim = Rgba(0.16f, 0.19f, 0.25f);
                    p.AccentActive = Rgba(0.34f, 0.70f, 1.00f);
                    p.BrandFrom = Rgba(0.94f, 0.96f, 1.00f);
                    p.BrandTo = Rgba(0.56f, 0.72f, 1.00f);
                    p.TileFill = Rgba(1.00f, 1.00f, 1.00f, 0.07f);
                    p.TileBorder = Rgba(0.16f, 0.25f, 0.42f, 0.48f);
                    p.TextHeader = Rgba(0.95f, 0.96f, 0.98f);
                    p.TextMuted = Rgba(0.56f, 0.60f, 0.68f);
                    p.ExpiryText = Rgba(0.76f, 0.83f, 0.92f);
                    p.BgTop = Rgba(0.063f, 0.067f, 0.078f, 0.97f);
                    p.BgBottom = Rgba(0.039f, 0.043f, 0.051f, 0.97f);
                    p.Keyline = Rgba(0.30f, 0.53f, 0.78f);
                    p.WindowA = Rgba(0.030f, 0.043f, 0.064f, 0.66f);
                    p.WindowB = Rgba(0.020f, 0.029f, 0.045f, 0.98f);
                    p.PanelA = Rgba(0.050f, 0.068f, 0.096f, 0.99f);
                    p.PanelB = Rgba(0.037f, 0.050f, 0.073f, 0.99f);
                    p.HoverA = Rgba(0.066f, 0.096f, 0.139f, 0.99f);
                    p.FieldA = Rgba(0.026f, 0.037f, 0.055f);
                    p.FieldFocus = Rgba(0.045f, 0.071f, 0.105f);
                    p.ButtonA = Rgba(0.050f, 0.070f, 0.102f, 0.99f);
                    p.ButtonHover = Rgba(0.070f, 0.112f, 0.168f);
                    p.ButtonActive = Rgba(0.085f, 0.160f, 0.245f);
                    p.ToggleA = Rgba(0.035f, 0.050f, 0.074f);
                    p.ToggleOnBg = Rgba(0.052f, 0.099f, 0.153f);
                    p.StatusA = Rgba(0.035f, 0.052f, 0.078f, 0.96f);
                    p.SwitchOff = Rgba(0.16f, 0.20f, 0.27f);
                    p.SwitchOn = Rgba(0.31f, 0.55f, 1.00f, 0.96f);
                    p.SwitchKnob = Rgba(0.91f, 0.95f, 1.00f);
                    p.SwitchKnobOn = Rgba(0.91f, 0.95f, 1.00f);
                    p.SliderTrack = Rgba(0.16f, 0.18f, 0.23f);
                    p.SliderTrackEdge = Rgba(0.13f, 0.15f, 0.19f);
                    // Preserve the original cool-blue scrollbar in Frost.
                    p.ScrollTrack = Rgba(0.025f, 0.040f, 0.070f, 0.30f);
                    p.ScrollThumb = Rgba(0.10f, 0.25f, 0.46f, 0.88f);
                    p.ScrollThumbHover = Rgba(0.16f, 0.36f, 0.62f, 0.96f);
                    break;
            }

            return p;
        }

        private static int schemeIndex = SchemeMono;
        private static ThemePalette currentPalette = BuildPalette(SchemeMono);
        private static int themeVersion;

        // ============================================================
        // AURORA LIVING ACCENT
        // 0 Mono (black & white), 1 Deep Blue, 2 Violet, 3 Emerald.
        // The baked palette uses the static base colour of the choice; the
        // Accent/AccentGlow properties drift around it once per frame.
        // ============================================================
        private const string AuroraAccentPrefKey = "Insightware.UI.AuroraAccent";
        private static readonly string[] auroraAccentNames = { "Mono", "Deep Blue", "Violet", "Emerald" };
        private static readonly float[] auroraAccentHoverT = new float[4];
        private static int auroraAccentChoice = 1;
        private static float auroraRevealTime = -100f;
        private static float auroraAnimFrame = -1f;
        private static Color auroraAnimAccent;
        private static Color auroraAnimGlow;
        private static Texture2D auroraDiscTexture;

        public static bool IsAuroraActive
        {
            get { return schemeIndex == SchemeAurora; }
        }

        public static int AuroraAccentChoice
        {
            get { return auroraAccentChoice; }
        }

        public static string AuroraAccentName(int choice)
        {
            return auroraAccentNames[Mathf.Clamp(choice, 0, auroraAccentNames.Length - 1)];
        }

        private static Color GetAuroraBaseAccent(int choice)
        {
            switch (choice)
            {
                case 0: return Rgba(0.92f, 0.92f, 0.94f);
                case 2: return Rgba(0.62f, 0.50f, 1.00f);
                case 3: return Rgba(0.30f, 0.90f, 0.70f);
                default: return Rgba(0.32f, 0.55f, 1.00f);
            }
        }

        public static void SetAuroraAccentChoice(int choice)
        {
            choice = Mathf.Clamp(choice, 0, auroraAccentNames.Length - 1);
            if (choice == auroraAccentChoice)
                return;

            auroraAccentChoice = choice;
            swatchCache = null;

            try
            {
                PlayerPrefs.SetInt(AuroraAccentPrefKey, choice);
                PlayerPrefs.Save();
            }
            catch (Exception)
            {
                // Persistence is best-effort only.
            }

            // Rebuild baked surfaces in the new hue on the next GUI event.
            if (schemeIndex == SchemeAurora)
            {
                currentPalette = BuildPalette(SchemeAurora);
                themeVersion++;
            }
        }

        private static Color GetAuroraAnimatedAccent(bool glow)
        {
            float frame = Time.frameCount;
            if (frame != auroraAnimFrame)
            {
                auroraAnimFrame = frame;
                float t = Time.unscaledTime;
                if (auroraAccentChoice == 0)
                {
                    float v = 0.84f + 0.11f * Mathf.Sin(t * 0.55f);
                    auroraAnimAccent = new Color(v, v, v, 1f);
                    auroraAnimGlow = new Color(1f, 1f, 1f, 1f);
                }
                else
                {
                    float baseHue = auroraAccentChoice == 1 ? 0.60f :
                                    auroraAccentChoice == 2 ? 0.74f : 0.44f;
                    float hue = Mathf.Repeat(baseHue + 0.045f * Mathf.Sin(t * 0.32f), 1f);
                    auroraAnimAccent = Color.HSVToRGB(hue, 0.72f, 0.96f);
                    auroraAnimGlow = Color.HSVToRGB(hue, 0.45f, 1f);
                }
            }

            return glow ? auroraAnimGlow : auroraAnimAccent;
        }

        private static void EnsureAuroraDiscTexture()
        {
            if (auroraDiscTexture != null)
                return;

            const int size = 64;
            auroraDiscTexture = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = "IW_AuroraDisc",
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Bilinear
            };
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = (x / (float)(size - 1) - 0.5f) * 2f;
                    float dy = (y / (float)(size - 1) - 0.5f) * 2f;
                    float d = Mathf.Sqrt(dx * dx + dy * dy);
                    float a = Mathf.Clamp01((0.98f - d) / 0.12f);
                    a = a * a * (3f - 2f * a);
                    auroraDiscTexture.SetPixel(x, y, new Color(1f, 1f, 1f, a));
                }
            }
            auroraDiscTexture.Apply(false);
        }

        /// <summary>
        /// Colour circles for the living Aurora accent. They gently pop in
        /// (staggered, with a small overshoot) after Aurora is selected.
        /// Draw this in a reserved row; it is a no-op for other schemes.
        /// </summary>
        public static void DrawAuroraAccentPicker(Rect row)
        {
            if (schemeIndex != SchemeAurora)
                return;

            EnsureAuroraDiscTexture();
            Event e = Event.current;
            Color previous = GUI.color;

            GUI.color = Color.white;
            GUI.Label(
                new Rect(row.x, row.y, 112f, row.height),
                Loc.T("Aurora accent"),
                labelStyle ?? GUI.skin.label);

            const float baseSize = 24f;
            const float spacing = 36f;
            float startX = row.x + 116f;
            float centreY = row.y + row.height * 0.5f;

            for (int i = 0; i < auroraAccentNames.Length; i++)
            {
                Rect baseRect = new Rect(
                    startX + i * spacing,
                    centreY - baseSize * 0.5f,
                    baseSize,
                    baseSize);
                bool hovered = e != null && baseRect.Contains(e.mousePosition);
                bool selected = i == auroraAccentChoice;

                if (e != null && e.type == EventType.MouseDown && hovered && e.button == 0)
                {
                    e.Use();
                    SetAuroraAccentChoice(i);
                    selected = true;
                }

                if (e == null || e.type != EventType.Repaint)
                    continue;

                auroraAccentHoverT[i] = Mathf.MoveTowards(
                    auroraAccentHoverT[i], hovered ? 1f : 0f, SafeDelta * 10f);

                float rt = Mathf.Clamp01(
                    (Time.unscaledTime - auroraRevealTime - i * 0.08f) / 0.45f);
                if (rt <= 0.001f)
                    continue;

                float inv = rt - 1f;
                float back = 1f + 2.4f * inv * inv * inv + 1.4f * inv * inv;
                float alpha = rt * rt * (3f - 2f * rt);
                float scale = (0.55f + 0.45f * back) *
                              (1f + 0.10f * auroraAccentHoverT[i]) *
                              (selected ? 1.08f : 1f);
                float size = baseSize * Mathf.Max(0.1f, scale);
                Rect circle = new Rect(
                    baseRect.x + baseRect.width * 0.5f - size * 0.5f,
                    centreY - size * 0.5f,
                    size,
                    size);

                if (selected)
                {
                    float ringSize = size * 1.24f;
                    GUI.color = new Color(1f, 1f, 1f, 0.85f * alpha);
                    GUI.DrawTexture(
                        new Rect(
                            baseRect.x + baseRect.width * 0.5f - ringSize * 0.5f,
                            centreY - ringSize * 0.5f,
                            ringSize,
                            ringSize),
                        auroraDiscTexture,
                        ScaleMode.StretchToFill,
                        true);
                }

                Color choiceColor = GetAuroraBaseAccent(i);
                GUI.color = new Color(choiceColor.r, choiceColor.g, choiceColor.b, alpha);
                GUI.DrawTexture(circle, auroraDiscTexture, ScaleMode.StretchToFill, true);
            }

            if (e != null && e.type == EventType.Repaint)
            {
                GUI.color = new Color(1f, 1f, 1f, 0.9f);
                GUI.Label(
                    new Rect(startX + auroraAccentNames.Length * spacing + 2f,
                        row.y, 120f, row.height),
                    AuroraAccentName(auroraAccentChoice),
                    labelStyle ?? GUI.skin.label);
            }

            GUI.color = previous;
        }

        private const string SchemePrefKey = "Insightware.UI.Scheme";
        private const string LiquidGlassMonoMigrationKey = "Insightware.UI.LiquidGlassMonoV1";

        /// <summary>Active palette. Read this from drawing code instead of hard-coding colours.</summary>
        public static ThemePalette Palette
        {
            get { return currentPalette; }
        }

        public static int SchemeIndex
        {
            get { return schemeIndex; }
        }

        /// <summary>Increments every time the scheme changes; callers rebuild cached textures.</summary>
        public static int ThemeVersion
        {
            get { return themeVersion; }
        }

        public static string SchemeName(int scheme)
        {
            return schemeNames[Mathf.Clamp(scheme, 0, SchemeCount - 1)];
        }

        /// <summary>Selects a scheme. Returns true when the scheme actually changed.</summary>
        public static bool SetScheme(int scheme, bool persist = true)
        {
            scheme = Mathf.Clamp(scheme, 0, SchemeCount - 1);
            if (scheme == schemeIndex)
                return false;

            schemeIndex = scheme;
            currentPalette = BuildPalette(scheme);
            themeVersion++;
            if (scheme == SchemeAurora)
                auroraRevealTime = Time.unscaledTime;

            if (persist)
            {
                try
                {
                    PlayerPrefs.SetInt(SchemePrefKey, scheme);
                    PlayerPrefs.Save();
                }
                catch (Exception)
                {
                    // Persistence is best-effort only.
                }
            }

            return true;
        }

        /// <summary>Reads the saved scheme (if any). Call once from the controller's Awake.</summary>
        public static void LoadSavedScheme()
        {
            try
            {
                auroraAccentChoice = Mathf.Clamp(
                    PlayerPrefs.GetInt(AuroraAccentPrefKey, 1), 0, auroraAccentNames.Length - 1);
            }
            catch (Exception)
            {
                // Best-effort only; the Deep Blue default stays.
            }

            try
            {
                // Apply the approved monochrome Liquid Glass direction once when
                // upgrading from older menu builds, then continue respecting the
                // user's palette choice on subsequent launches.
                if (PlayerPrefs.GetInt(LiquidGlassMonoMigrationKey, 0) == 0)
                {
                    SetScheme(SchemeMono, false);
                    PlayerPrefs.SetInt(SchemePrefKey, SchemeMono);
                    PlayerPrefs.SetInt(LiquidGlassMonoMigrationKey, 1);
                    PlayerPrefs.Save();
                    return;
                }

                if (PlayerPrefs.HasKey(SchemePrefKey))
                {
                    int savedScheme = PlayerPrefs.GetInt(SchemePrefKey, SchemeMono);
                    // The Aurora switch was removed from the picker; a saved
                    // index outside the picker range falls back to the default.
                    // (Very old builds saved Aurora as index 3, which is Ember
                    // now - re-select the scheme once if that ever shows up.)
                    if (savedScheme == SchemeAurora)
                        savedScheme = SchemeMono;
                    SetScheme(savedScheme, false);
                }
                else
                    SetScheme(SchemeMono, false);
            }
            catch (Exception)
            {
                SetScheme(SchemeMono, false);
            }
        }

        private static Color[] swatchCache;

        /// <summary>Representative colour of a scheme, used by the scheme picker chips.</summary>
        public static Color SchemeSwatch(int scheme)
        {
            if (swatchCache == null)
            {
                swatchCache = new Color[SchemeCount];
                for (int i = 0; i < SchemeCount; i++)
                    swatchCache[i] = BuildPalette(i).Accent;
            }

            return swatchCache[Mathf.Clamp(scheme, 0, SchemeCount - 1)];
        }

        public static Color BgTop { get { return currentPalette.BgTop; } }
        public static Color BgBottom { get { return currentPalette.BgBottom; } }
        public static Color Accent
        {
            get { return schemeIndex == SchemeAurora ? GetAuroraAnimatedAccent(false) : currentPalette.Accent; }
        }
        public static Color AccentGlow
        {
            get { return schemeIndex == SchemeAurora ? GetAuroraAnimatedAccent(true) : currentPalette.AccentGlow; }
        }
        public static Color AccentDim { get { return currentPalette.AccentDim; } }
        public static Color TextHeader { get { return currentPalette.TextHeader; } }
        public static Color TextMuted { get { return currentPalette.TextMuted; } }

        // Semantic states stay monochrome: distinguish them with contrast and
        // wording rather than adding green/red accents to the glass palette.
        public static readonly Color ToggleOn =
            new Color(0.90f, 0.90f, 0.92f, 1f);

        public static readonly Color ToggleOff =
            new Color(0.62f, 0.62f, 0.65f, 1f);

        private static GUIStyle panelStyle;
        private static GUIStyle headerStyle;
        private static GUIStyle labelStyle;
        private static GUIStyle sectionStyle;
        private static GUIStyle buttonLabelStyle;
        private static GUIStyle headerShadowStyle;
        private static GUIStyle sectionCenteredStyle;
        private static GUIStyle checkboxLabelStyle;
        private static GUIStyle sidebarNavRectStyle;
        private static GUIStyle sidebarNavGUILayoutStyle;
        private static GUIStyle sidebarChevronStyle;

        private struct NineSliceStyleKey : IEquatable<NineSliceStyleKey>
        {
            public int textureId;
            public int left;
            public int right;
            public int top;
            public int bottom;

            public bool Equals(NineSliceStyleKey other)
            {
                return textureId == other.textureId &&
                       left == other.left && right == other.right &&
                       top == other.top && bottom == other.bottom;
            }

            public override bool Equals(object obj)
            {
                return obj is NineSliceStyleKey && Equals((NineSliceStyleKey)obj);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = textureId;
                    hash = (hash * 397) ^ left;
                    hash = (hash * 397) ^ right;
                    hash = (hash * 397) ^ top;
                    hash = (hash * 397) ^ bottom;
                    return hash;
                }
            }
        }

        private static readonly Dictionary<NineSliceStyleKey, GUIStyle> nineSliceStyleCache =
            new Dictionary<NineSliceStyleKey, GUIStyle>();

        private static readonly Dictionary<string, string> trackedTextCache =
            new Dictionary<string, string>(StringComparer.Ordinal);

        // Reused GUIContent for the label/header measurement helpers below. GUILayout and
        // CalcSize read the text immediately, so a single shared instance is safe and
        // removes a per-control-per-repaint allocation from the menu draw path.
        private static readonly GUIContent s_calcContent = new GUIContent();

        private static GUIStyle scrollViewStyle;
        private static GUIStyle verticalScrollbarStyle;
        private static GUIStyle verticalScrollbarThumbStyle;
        private static GUIStyle horizontalScrollbarStyle;
        private static GUIStyle horizontalScrollbarThumbStyle;

        private static Texture2D panelBg;
        private static Texture2D cardTex;
        private static Texture2D buttonTex;
        private static Texture2D hoverTex;
        private static Texture2D dividerTex;

        private static Texture2D checkboxOffTex;
        private static Texture2D checkboxOnTex;
        private static Texture2D checkboxHoverTex;
        private static Texture2D checkboxMarkTex;
        private static Texture2D scrollTrackTex;
        private static Texture2D scrollThumbTex;
        private static Texture2D scrollThumbHoverTex;

        private static bool initialized;

        private static readonly Stack<GUIStyle> savedVerticalScrollbars =
            new Stack<GUIStyle>();

        private static readonly Stack<GUIStyle> savedVerticalScrollbarThumbs =
            new Stack<GUIStyle>();

        private static readonly Stack<GUIStyle> savedHorizontalScrollbars =
            new Stack<GUIStyle>();

        private static readonly Stack<GUIStyle> savedHorizontalScrollbarThumbs =
            new Stack<GUIStyle>();

        // ============================================================
        // BUTTON ANIMATION
        // ============================================================

        private class Anim
        {
            public float hoverT;
            public float pressT;
            public float clickPulse;
            public Color tint;
            public bool tintInit;
        }

        private class SidebarAnim
        {
            public float selectT;
            public float hoverT;
        }

        // ============================================================
        // CHECKBOX ANIMATION
        // ============================================================

        private class CheckboxAnim
        {
            public float hoverT;
            public float pressT;
            public float checkT;
            public float pulseT;
        }

        private static readonly Dictionary<int, Anim> buttonAnims =
            new Dictionary<int, Anim>();

        private static readonly Dictionary<int, SidebarAnim> sidebarAnims =
            new Dictionary<int, SidebarAnim>();

        private static readonly Dictionary<int, CheckboxAnim> checkboxAnims =
            new Dictionary<int, CheckboxAnim>();

        // ============================================================
        // WINDOW / CONTENT MOTION
        // ============================================================

        private static float panelOpenStartTime = -1f;

        private const float PanelFadeDuration = 0.24f;

        private static int entranceIndex;
        private static int entranceFrame = -1;
        private static EventType entrancePassType = EventType.Ignore;

        private const float EntranceStagger = 0.035f;
        private const float EntranceMaxDelay = 0.28f;

        private static bool windowMotionInitialized;
        private static bool windowMotionTarget;
        private static float windowMotion;
        private static float contentMotion = 1f;

        private const float WindowOpenSpeed = 8.0f;
        private const float WindowCloseSpeed = 12.0f;
        private const float ContentMotionSpeed = 10.0f;

        // ============================================================
        // TEXTURE HELPERS
        // ============================================================

        /// <summary>
        /// Draws a rounded texture without stretching its corners. The border values
        /// are source-image cap sizes; only the centre and edge strips are stretched.
        /// Reuses a cached GUIStyle, so calling this from OnGUI does not allocate a
        /// new style every frame. Call ClearCache before destroying a texture passed here.
        /// </summary>
        public static void DrawNineSlice(
            Rect rect,
            Texture2D texture,
            int borderSize = 8)
        {
            DrawNineSlice(rect, texture, borderSize, UniformBorder, UniformBorder, UniformBorder);
        }

        /// <summary>
        /// Rounded surface created with a cap derived from its own size: the border is
        /// half of the shorter side minus a two-pixel stretchable centre.
        /// </summary>
        internal static void DrawNineSliceAuto(Rect rect, Texture2D texture)
        {
            DrawNineSlice(rect, texture, AutoBorder, UniformBorder, UniformBorder, UniformBorder);
        }

        // Markers for borders that are resolved from the texture size when the style is created.
        private const int UniformBorder = int.MinValue;     // same cap on all four sides
        private const int AutoBorder = int.MinValue + 1;    // cap derived from the texture size

        /// <summary>Draws a texture using fixed left/right/top/bottom nine-slice caps.</summary>
        public static void DrawNineSlice(
            Rect rect,
            Texture2D texture,
            int left,
            int right,
            int top,
            int bottom)
        {
            // Styles produce pixels on Repaint only; Layout and input passes skip the lookup.
            Event current = Event.current;
            if (current == null || current.type != EventType.Repaint)
                return;

            if (texture == null || rect.width <= 0f || rect.height <= 0f)
                return;

            // Keyed by the requested borders. The texture size is needed only to
            // clamp them, i.e. once, when the style is created.
            NineSliceStyleKey key = new NineSliceStyleKey
            {
                textureId = texture.GetInstanceID(),
                left = left,
                right = right,
                top = top,
                bottom = bottom
            };

            GUIStyle style;
            if (!nineSliceStyleCache.TryGetValue(key, out style) || style == null)
            {
                int width = texture.width;
                int height = texture.height;

                if (left == AutoBorder)
                    left = Mathf.Max(1, (Mathf.Min(width, height) - 4) / 2);

                if (right == UniformBorder)
                    left = right = top = bottom = Mathf.Clamp(left, 0, Mathf.Min(width, height) / 2);

                left = Mathf.Clamp(left, 0, width / 2);
                right = Mathf.Clamp(right, 0, width / 2);
                top = Mathf.Clamp(top, 0, height / 2);
                bottom = Mathf.Clamp(bottom, 0, height / 2);

                style = new GUIStyle(GUIStyle.none)
                {
                    border = new RectOffset(left, right, top, bottom),
                    padding = new RectOffset(0, 0, 0, 0),
                    margin = new RectOffset(0, 0, 0, 0),
                    stretchWidth = true,
                    stretchHeight = true
                };

                SetStyleBackgrounds(style, texture);
                nineSliceStyleCache[key] = style;
            }

            style.Draw(rect, GUIContent.none, false, false, false, false);
        }

        private static void SetStyleBackgrounds(GUIStyle style, Texture2D texture)
        {
            style.normal.background = texture;
            style.hover.background = texture;
            style.active.background = texture;
            style.focused.background = texture;
            style.onNormal.background = texture;
            style.onHover.background = texture;
            style.onActive.background = texture;
            style.onFocused.background = texture;
        }

        /// <summary>
        /// Removes cached draw styles for a texture passed to DrawNineSlice. Call this
        /// before destroying an externally-owned texture; the method does not destroy it.
        /// </summary>
        public static void ForgetNineSliceTexture(Texture2D texture)
        {
            if (texture == null || nineSliceStyleCache.Count == 0)
                return;

            int textureId = texture.GetInstanceID();
            List<NineSliceStyleKey> keysToRemove = new List<NineSliceStyleKey>();
            foreach (KeyValuePair<NineSliceStyleKey, GUIStyle> item in nineSliceStyleCache)
            {
                if (item.Key.textureId == textureId)
                    keysToRemove.Add(item.Key);
            }

            for (int i = 0; i < keysToRemove.Count; i++)
                nineSliceStyleCache.Remove(keysToRemove[i]);
        }

        /// <summary>
        /// Releases an owned texture using the correct Unity destruction API for
        /// play mode versus edit mode. Never pass Unity's shared built-in textures.
        /// </summary>
        internal static void DestroyTextureSafely(Texture2D texture)
        {
            if (texture == null || texture == Texture2D.whiteTexture)
                return;

            if (Application.isPlaying)
                UnityEngine.Object.Destroy(texture);
            else
                UnityEngine.Object.DestroyImmediate(texture);
        }

        public static Texture2D CreateSolidTexture(Color color)
        {
            Texture2D tex =
                new Texture2D(
                    2,
                    2,
                    TextureFormat.RGBA32,
                    false
                );

            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;

            tex.SetPixels(
                new Color[]
                {
                    color,
                    color,
                    color,
                    color
                }
            );

            tex.Apply();

            return tex;
        }

        public static Texture2D CreateRoundedTexture(
            int width,
            int height,
            int radius,
            Color fill,
            Color border)
        {
            width = Mathf.Max(8, width);
            height = Mathf.Max(8, height);

            radius = Mathf.Clamp(
                radius,
                0,
                Mathf.Min(width, height) / 2
            );

            // Keep mipmaps enabled: most controls are rendered considerably
            // smaller than their source texture by IMGUI. Trilinear minification
            // prevents the rounded edge from aliasing when that happens.
            Texture2D tex = new Texture2D(
                width,
                height,
                TextureFormat.RGBA32,
                true
            );
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Trilinear;
            tex.anisoLevel = 1;

            Color[] pixels = new Color[width * height];
            bool solidShape =
                Mathf.Abs(fill.r - border.r) < 0.001f &&
                Mathf.Abs(fill.g - border.g) < 0.001f &&
                Mathf.Abs(fill.b - border.b) < 0.001f &&
                Mathf.Abs(fill.a - border.a) < 0.001f;

            // Preserve the requested bounds. The signed-distance coverage
            // ramp anti-aliases rounded corners without shrinking wide rows
            // when IMGUI stretches their textures to different aspect ratios.
            float shapeWidth = width;
            float shapeHeight = height;
            float shapeRadius = Mathf.Clamp(
                radius,
                0f,
                Mathf.Min(shapeWidth, shapeHeight) * 0.5f
            );

            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    float d = SignedRoundedDistance(
                        x + 0.5f,
                        y + 0.5f,
                        shapeWidth,
                        shapeHeight,
                        shapeRadius
                    );

                    // Signed distance is negative inside the shape. This
                    // half-pixel coverage ramp anti-aliases the contour while
                    // retaining the edge colour in transparent texels to avoid
                    // dark halos when mip levels are blended.
                    float coverage = Mathf.Clamp01(0.5f - d);
                    Color c;

                    if (solidShape)
                    {
                        c = fill;
                        c.a *= coverage;
                    }
                    else
                    {
                        const float borderWidth = 1.5f;
                        float borderBlend = Mathf.Clamp01(
                            (d + borderWidth) / borderWidth
                        );
                        c = Color.Lerp(fill, border, borderBlend);
                        c.a *= coverage;
                    }

                    pixels[y * width + x] = c;
                }
            }

            tex.SetPixels(pixels);
            tex.Apply(true, false);
            return tex;
        }

        // Dedicated high-detail slider thumb. Unlike a plain rounded texture, this
        // creates a layered circular knob with an antialiased silhouette, a dark
        // outer rim, a narrow inner ring, directional shading and a restrained
        // specular highlight. It is generated at high resolution and mipmapped so
        // Unity IMGUI can minify it cleanly to the on-screen slider size.
        public static Texture2D CreateDetailedSliderThumbTexture(
            Color accent,
            float emphasis = 0f)
        {
            const int size = 256;
            const float radius = 103f;
            const float shadowSpread = 18f;

            emphasis = Mathf.Clamp01(emphasis);

            Texture2D tex = new Texture2D(
                size,
                size,
                TextureFormat.RGBA32,
                true
            );
            tex.name = "Insightware_DetailedSliderThumb";
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Trilinear;
            tex.anisoLevel = 2;

            Color rimDark = ScaleRgb(accent, 0.34f);
            Color rimLight = Color.Lerp(
                ScaleRgb(accent, 1.04f),
                Color.Lerp(Color.white, accent, 0.35f),
                0.15f + emphasis * 0.12f
            );
            Color shadowColor = new Color(0.018f, 0.030f, 0.052f, 1f);
            Color specularColor = new Color(0.96f, 0.985f, 1f, 1f);

            Color[] pixels = new Color[size * size];
            float center = (size - 1) * 0.5f;

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = x + 0.5f - center;
                    float dy = y + 0.5f - center;
                    float distance = Mathf.Sqrt(dx * dx + dy * dy);
                    float signedDistance = distance - radius;

                    // One-pixel analytical coverage ramp. This is kept separate
                    // from the mipmaps to preserve a clean circular silhouette.
                    float coreCoverage = Mathf.Clamp01(0.5f - signedDistance);
                    float inward = Mathf.Max(0f, -signedDistance);
                    float radial = Mathf.Clamp01(1f - distance / radius);

                    // Subtle directional lighting keeps the knob readable at 16-18 px.
                    // Texture rows run bottom-up (dy > 0 is the top), so the light comes from
                    // the upper left, the same side as the specular highlight below.
                    float nx = dx / radius;
                    float ny = dy / radius;
                    float light = Mathf.Clamp(
                        0.86f + ny * 0.105f - nx * 0.075f + radial * 0.08f,
                        0.62f,
                        1.08f
                    );
                    Color body = ScaleRgb(accent, light);

                    // Dark outer rim, then a thin cool highlight just inside it.
                    if (inward < 8f)
                    {
                        float rimT = Mathf.SmoothStep(0f, 1f, inward / 8f);
                        body = Color.Lerp(rimDark, body, rimT);
                    }

                    float ring = Mathf.Clamp01(1f - Mathf.Abs(inward - 13f) / 3.2f);
                    body = Color.Lerp(
                        body,
                        rimLight,
                        ring * (0.27f + emphasis * 0.12f)
                    );

                    // Soft, elongated specular highlight in the upper-left quadrant.
                    float highlightX = (dx + radius * 0.25f) / (radius * 0.34f);
                    float highlightY = (dy - radius * 0.31f) / (radius * 0.16f);
                    float highlightDistance = Mathf.Sqrt(
                        highlightX * highlightX + highlightY * highlightY
                    );
                    float specular = Mathf.Clamp01(1f - highlightDistance);
                    specular *= 0.20f + emphasis * 0.12f;
                    body = Color.Lerp(body, specularColor, specular);

                    // A small, soft halo beneath the rim gives the thumb separation
                    // from the track without turning it into a blurry glow.
                    float shadowT = Mathf.Clamp01(
                        1f - Mathf.Max(0f, signedDistance) / shadowSpread
                    );
                    float shadowAlpha = shadowT * shadowT * (0.20f + emphasis * 0.09f);
                    float outAlpha = coreCoverage + shadowAlpha * (1f - coreCoverage);

                    Color output;
                    if (outAlpha > 0.0001f)
                    {
                        float shadowWeight = shadowAlpha * (1f - coreCoverage);
                        output = new Color(
                            (body.r * coreCoverage + shadowColor.r * shadowWeight) / outAlpha,
                            (body.g * coreCoverage + shadowColor.g * shadowWeight) / outAlpha,
                            (body.b * coreCoverage + shadowColor.b * shadowWeight) / outAlpha,
                            outAlpha
                        );
                    }
                    else
                    {
                        // Keep RGB near the edge close to the rim colour to avoid
                        // dark/white fringes when mip levels are blended.
                        output = new Color(rimDark.r, rimDark.g, rimDark.b, 0f);
                    }

                    pixels[y * size + x] = output;
                }
            }

            tex.SetPixels(pixels);
            tex.Apply(true, false);
            return tex;
        }

        private static Color ScaleRgb(Color color, float scale)
        {
            return new Color(
                Mathf.Clamp01(color.r * scale),
                Mathf.Clamp01(color.g * scale),
                Mathf.Clamp01(color.b * scale),
                color.a
            );
        }

        public static float EaseOutCubic(float t)
        {
            t = Mathf.Clamp01(t);

            float inv = 1f - t;

            return 1f - inv * inv * inv;
        }


        private static Texture2D RoundedRect(
            int size,
            int radius,
            Color fill,
            Color border,
            int borderWidth)
        {
            size = Mathf.Max(8, size);
            radius = Mathf.Clamp(radius, 0, size / 2);
            borderWidth = Mathf.Max(0, borderWidth);

            Texture2D tex = new Texture2D(
                size,
                size,
                TextureFormat.RGBA32,
                true
            );
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Trilinear;
            tex.anisoLevel = 1;

            Color[] pixels = new Color[size * size];
            const float inset = 1.5f;
            float innerSize = Mathf.Max(1f, size - inset * 2f);
            float innerRadius = Mathf.Clamp(
                radius - inset,
                0f,
                innerSize * 0.5f
            );

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float d = SignedRoundedDistance(
                        x + 0.5f - inset,
                        y + 0.5f - inset,
                        innerSize,
                        innerSize,
                        innerRadius
                    );

                    float coverage = Mathf.Clamp01(0.5f - d);
                    float borderBlend = borderWidth > 0
                        ? Mathf.Clamp01((d + borderWidth) / borderWidth)
                        : 0f;

                    Color c = Color.Lerp(fill, border, borderBlend);
                    // Preserve RGB outside the mask so downsampled mip levels
                    // don't introduce dark fringes around bright checkbox edges.
                    c.a *= coverage;
                    pixels[y * size + x] = c;
                }
            }

            tex.SetPixels(pixels);
            tex.Apply(true, false);
            return tex;
        }

        // Signed distance for an axis-aligned rounded rectangle. Negative is
        // inside; zero is the contour; positive is outside.
        private static float SignedRoundedDistance(
            float x,
            float y,
            float width,
            float height,
            float radius)
        {
            float halfWidth = width * 0.5f;
            float halfHeight = height * 0.5f;
            float r = Mathf.Clamp(radius, 0f, Mathf.Min(width, height) * 0.5f);

            float qx = Mathf.Abs(x - halfWidth) - (halfWidth - r);
            float qy = Mathf.Abs(y - halfHeight) - (halfHeight - r);
            float outsideX = Mathf.Max(qx, 0f);
            float outsideY = Mathf.Max(qy, 0f);
            float outsideDistance = Mathf.Sqrt(
                outsideX * outsideX + outsideY * outsideY
            );
            float insideDistance = Mathf.Min(Mathf.Max(qx, qy), 0f);

            return outsideDistance + insideDistance - r;
        }

        private static Texture2D GlowRect(
            int size,
            int radius,
            Color glow)
        {
            Texture2D tex = new Texture2D(
                size,
                size,
                TextureFormat.RGBA32,
                true
            );
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Trilinear;

            Color[] pixels = new Color[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float signedDistance = SignedRoundedDistance(
                        x + 0.5f,
                        y + 0.5f,
                        size,
                        size,
                        radius
                    );
                    float distanceInside = -signedDistance;
                    float a = distanceInside <= 0f
                        ? 0f
                        : Mathf.Pow(
                            Mathf.Clamp01(1f - distanceInside / 12f),
                            2f
                        ) * glow.a;

                    Color c = glow;
                    c.a = a;
                    pixels[y * size + x] = c;
                }
            }

            tex.SetPixels(pixels);
            tex.Apply(true, false);
            return tex;
        }

        private static Texture2D FadingLine(
            int width,
            Color color)
        {
            Texture2D tex =
                new Texture2D(
                    width,
                    1,
                    TextureFormat.RGBA32,
                    false
                );

            tex.wrapMode = TextureWrapMode.Clamp;

            Color[] pixels =
                new Color[width];

            for (int x = 0; x < width; x++)
            {
                float t =
                    (float)x /
                    (width - 1);

                float a =
                    1f -
                    Mathf.Abs(t - 0.5f) * 2f;

                Color c = color;
                c.a *= a;

                pixels[x] = c;
            }

            tex.SetPixels(pixels);
            tex.Apply();

            return tex;
        }

        private static Texture2D ScrollbarTexture(
            Color color,
            int width,
            int height,
            int radius)
        {
            const int supersample = 4;
            width = Mathf.Max(4, width) * supersample;
            height = Mathf.Max(4, height) * supersample;
            radius = Mathf.Max(1, radius) * supersample;

            Texture2D tex = new Texture2D(
                width,
                height,
                TextureFormat.RGBA32,
                true
            );
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Trilinear;

            Color[] pixels = new Color[width * height];
            const float inset = 1.5f;
            float shapeWidth = Mathf.Max(1f, width - inset * 2f);
            float shapeHeight = Mathf.Max(1f, height - inset * 2f);
            float shapeRadius = Mathf.Clamp(
                radius - inset,
                0f,
                Mathf.Min(shapeWidth, shapeHeight) * 0.5f
            );

            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    float d = SignedRoundedDistance(
                        x + 0.5f - inset,
                        y + 0.5f - inset,
                        shapeWidth,
                        shapeHeight,
                        shapeRadius
                    );
                    Color c = color;
                    c.a *= Mathf.Clamp01(0.5f - d);
                    pixels[y * width + x] = c;
                }
            }

            tex.SetPixels(pixels);
            tex.Apply(true, false);
            return tex;
        }
        private static void SetScrollbarBackgrounds(
            GUIStyle style,
            Texture2D normalTexture,
            Texture2D hoverTexture)
        {
            if (style == null)
                return;

            style.normal.background = normalTexture;
            style.hover.background = hoverTexture;
            style.active.background = hoverTexture;
            style.focused.background = hoverTexture;

            style.onNormal.background = normalTexture;
            style.onHover.background = hoverTexture;
            style.onActive.background = hoverTexture;
            style.onFocused.background = hoverTexture;
        }

        // ============================================================
        // ANIMATION
        // ============================================================

        public static float SafeDelta
        {
            get
            {
                return Mathf.Min(
                    Time.unscaledDeltaTime,
                    0.05f
                );
            }
        }

        private static float Breathe(
            float speed = 2.0f,
            float min = 0.82f,
            float max = 1f)
        {
            float s =
                0.5f +
                0.5f *
                Mathf.Sin(
                    Time.realtimeSinceStartup *
                    speed
                );

            return Mathf.Lerp(
                min,
                max,
                s
            );
        }

        private static float BeginEntrance()
        {
            Event e = Event.current;

            if (
                e.type != entrancePassType ||
                Time.frameCount != entranceFrame
            )
            {
                entrancePassType = e.type;
                entranceFrame = Time.frameCount;
                entranceIndex = 0;
            }

            int index = entranceIndex++;

            float elapsed =
                panelOpenStartTime < 0f
                    ? 999f
                    : Time.realtimeSinceStartup -
                      panelOpenStartTime;

            float delay =
                Mathf.Min(
                    index * EntranceStagger,
                    EntranceMaxDelay
                );

            float t =
                Mathf.Clamp01(
                    (elapsed - delay) /
                    PanelFadeDuration
                );

            float fade =
                t * t *
                (3f - 2f * t);

            if (fade < 0.999f)
            {
                GUILayout.Space(
                    (1f - fade) * 7f
                );
            }

            return fade;
        }

        private static int GetStableControlHint(string label, int salt)
        {
            unchecked
            {
                int hash = 17 + salt;
                string value = label ?? string.Empty;
                for (int i = 0; i < value.Length; i++)
                    hash = hash * 31 + value[i];
                return hash;
            }
        }

        private static Anim GetAnim(int id)
        {
            Anim a;

            if (!buttonAnims.TryGetValue(id, out a))
            {
                a = new Anim();
                buttonAnims[id] = a;
            }

            return a;
        }

        private static SidebarAnim GetSidebarAnim(int id)
        {
            SidebarAnim a;

            if (!sidebarAnims.TryGetValue(id, out a))
            {
                a = new SidebarAnim();
                sidebarAnims[id] = a;
            }

            return a;
        }

        private static CheckboxAnim GetCheckboxAnim(int id)
        {
            CheckboxAnim a;

            if (!checkboxAnims.TryGetValue(id, out a))
            {
                a = new CheckboxAnim();
                checkboxAnims[id] = a;
            }

            return a;
        }

        // ============================================================
        // WINDOW MOTION API
        // ============================================================

        public static void NotifyWindowOpened()
        {
            panelOpenStartTime =
                Time.realtimeSinceStartup;
        }

        public static void NotifyWindowClosed()
        {
            panelOpenStartTime = -1f;
        }

        public static void UpdateWindowMotion(
            bool visible)
        {
            if (!windowMotionInitialized)
            {
                windowMotionInitialized = true;
                windowMotionTarget = visible;
                windowMotion =
                    visible ? 1f : 0f;

                return;
            }

            windowMotionTarget = visible;

            float speed =
                visible
                    ? WindowOpenSpeed
                    : WindowCloseSpeed;

            windowMotion =
                Mathf.MoveTowards(
                    windowMotion,
                    visible ? 1f : 0f,
                    SafeDelta * speed
                );
        }

        public static float WindowMotionProgress()
        {
            return EaseOutCubic(
                windowMotion
            );
        }

        public static void UpdateContentMotion()
        {
            contentMotion =
                Mathf.MoveTowards(
                    contentMotion,
                    1f,
                    SafeDelta *
                    ContentMotionSpeed
                );
        }

        public static float ContentMotionProgress()
        {
            return EaseOutCubic(
                contentMotion
            );
        }

        public static float PanelOpenProgress()
        {
            if (panelOpenStartTime < 0f)
                return 1f;

            float t =
                Mathf.Clamp01(
                    (
                        Time.realtimeSinceStartup -
                        panelOpenStartTime
                    ) /
                    PanelFadeDuration
                );

            return
                t * t *
                (3f - 2f * t);
        }

        public static void NotifyTabChanged()
        {
            entranceIndex = 0;
            entranceFrame = -1;
            entrancePassType =
                EventType.Ignore;

            contentMotion = 0f;
        }

        // ============================================================
        // INITIALIZATION
        // ============================================================

        public static void EnsureInitialized()
        {
            if (initialized)
                return;

            initialized = true;

            panelBg =
                RoundedRect(
                    48,
                    8,
                    BgTop,
                    AccentDim,
                    1
                );

            cardTex =
                RoundedRect(
                    48,
                    8,
                    new Color(
                        0.10f,
                        0.115f,
                        0.135f,
                        0.94f
                    ),
                    new Color(
                        0.19f,
                        0.22f,
                        0.27f,
                        1f
                    ),
                    1
                );

            buttonTex =
                RoundedRect(
                    48,
                    8,
                    new Color(
                        0.13f,
                        0.15f,
                        0.18f,
                        1f
                    ),
                    new Color(
                        0.26f,
                        0.30f,
                        0.36f,
                        1f
                    ),
                    1
                );

            hoverTex =
                GlowRect(
                    48,
                    5,
                    AccentGlow
                );

            dividerTex =
                FadingLine(
                    128,
                    AccentDim
                );

            // ========================================================
            // CHECKBOXES
            // ========================================================

            checkboxOffTex =
                RoundedRect(
                    64,
                    14,
                    new Color(
                        0.055f,
                        0.065f,
                        0.080f,
                        1f
                    ),
                    new Color(
                        0.22f,
                        0.27f,
                        0.34f,
                        1f
                    ),
                    3
                );

            checkboxOnTex =
                RoundedRect(
                    64,
                    14,
                    new Color(
                        0.10f,
                        0.25f,
                        0.42f,
                        1f
                    ),
                    Accent,
                    3
                );

            checkboxHoverTex =
                GlowRect(
                    40,
                    8,
                    AccentGlow
                );

            checkboxMarkTex = CreateRoundedTexture(
                64,
                24,
                12,
                Color.white,
                Color.white
            );

            checkboxLabelStyle =
                new GUIStyle(
                    GUI.skin.label
                )
                {
                    fontSize = 12,
                    fontStyle =
                        FontStyle.Normal,
                    alignment =
                        TextAnchor.MiddleLeft,
                    wordWrap = false,
                    clipping =
                        TextClipping.Clip,
                    padding =
                        new RectOffset(
                            0,
                            0,
                            0,
                            0
                        ),
                    margin =
                        new RectOffset(
                            0,
                            0,
                            0,
                            0
                        )
                };

            checkboxLabelStyle
                .normal
                .textColor =
                TextHeader;

            // ========================================================
            // CUSTOM SCROLLBAR
            // ========================================================

            scrollTrackTex =
                ScrollbarTexture(
                    Palette.ScrollTrack,
                    8,
                    8,
                    4
                );

            scrollThumbTex =
                ScrollbarTexture(
                    Palette.ScrollThumb,
                    8,
                    8,
                    4
                );

            scrollThumbHoverTex =
                ScrollbarTexture(
                    Palette.ScrollThumbHover,
                    8,
                    8,
                    4
                );

            scrollViewStyle =
                new GUIStyle(
                    GUI.skin.scrollView
                );

            verticalScrollbarStyle =
                new GUIStyle(
                    GUI.skin.verticalScrollbar
                )
                {
                    fixedWidth = 5f,
                    margin =
                        new RectOffset(
                            1,
                            1,
                            0,
                            0
                        ),
                    padding =
                        new RectOffset(
                            0,
                            0,
                            0,
                            0
                        )
                };

            SetScrollbarBackgrounds(
                verticalScrollbarStyle,
                scrollTrackTex,
                scrollTrackTex
            );

            verticalScrollbarThumbStyle =
                new GUIStyle(
                    GUI.skin.verticalScrollbarThumb
                )
                {
                    fixedWidth = 5f,
                    margin =
                        new RectOffset(
                            0,
                            0,
                            0,
                            0
                        ),
                    padding =
                        new RectOffset(
                            0,
                            0,
                            0,
                            0
                        )
                };

            SetScrollbarBackgrounds(
                verticalScrollbarThumbStyle,
                scrollThumbTex,
                scrollThumbHoverTex
            );

            horizontalScrollbarStyle =
                new GUIStyle(
                    GUI.skin.horizontalScrollbar
                )
                {
                    fixedHeight = 5f,
                    margin =
                        new RectOffset(
                            0,
                            0,
                            1,
                            1
                        ),
                    padding =
                        new RectOffset(
                            0,
                            0,
                            0,
                            0
                        )
                };

            SetScrollbarBackgrounds(
                horizontalScrollbarStyle,
                scrollTrackTex,
                scrollTrackTex
            );

            horizontalScrollbarThumbStyle =
                new GUIStyle(
                    GUI.skin.horizontalScrollbarThumb
                )
                {
                    fixedHeight = 5f,
                    margin =
                        new RectOffset(
                            0,
                            0,
                            0,
                            0
                        ),
                    padding =
                        new RectOffset(
                            0,
                            0,
                            0,
                            0
                        )
                };

            SetScrollbarBackgrounds(
                horizontalScrollbarThumbStyle,
                scrollThumbTex,
                scrollThumbHoverTex
            );

            // ========================================================
            // TEXT
            // ========================================================

            headerStyle =
                new GUIStyle(
                    GUI.skin.label
                )
                {
                    fontSize = 16,
                    fontStyle =
                        FontStyle.Bold,
                    normal =
                    {
                        textColor =
                            TextHeader
                    },
                    padding =
                        new RectOffset(
                            0,
                            0,
                            0,
                            2
                        )
                };

            labelStyle =
                new GUIStyle(
                    GUI.skin.label
                )
                {
                    fontSize = 12,
                    normal =
                    {
                        textColor =
                            TextMuted
                    }
                };

            sectionStyle =
                new GUIStyle(
                    GUI.skin.label
                )
                {
                    fontSize = 11,
                    fontStyle =
                        FontStyle.Bold,
                    normal =
                    {
                        textColor =
                            Accent
                    }
                };

            buttonLabelStyle =
                new GUIStyle(
                    GUI.skin.label
                )
                {
                    fontSize = 12,
                    fontStyle =
                        FontStyle.Bold,
                    alignment =
                        TextAnchor.MiddleCenter,
                    wordWrap = false,
                    clipping =
                        TextClipping.Overflow,
                    padding =
                        new RectOffset(
                            8,
                            8,
                            0,
                            0
                        ),
                    normal =
                    {
                        textColor =
                            TextHeader
                    }
                };

            // ========================================================
            // WINDOW
            // ========================================================

            panelStyle =
                new GUIStyle(
                    GUI.skin.window
                )
                {
                    border =
                        new RectOffset(
                            8,
                            8,
                            8,
                            8
                        ),
                    padding =
                        new RectOffset(
                            14,
                            14,
                            26,
                            14
                        ),
                    normal =
                    {
                        background =
                            panelBg,
                        textColor =
                            TextHeader
                    },
                    onNormal =
                    {
                        background =
                            panelBg,
                        textColor =
                            TextHeader
                    },
                    fontSize = 13,
                    fontStyle =
                        FontStyle.Bold
                };
        }

        // ============================================================
        // RESOURCE CLEANUP
        // ============================================================

        /// <summary>
        /// Releases textures and invalidates all cached GUI resources owned by this
        /// theme and its companion style classes. Call when unloading/rebuilding the UI.
        /// </summary>
        public static void ClearCache()
        {
            // Drop styles first, so none of the cached GUIStyle instances retain
            // references to textures while those textures are being released.
            panelStyle = null;
            headerStyle = null;
            labelStyle = null;
            sectionStyle = null;
            buttonLabelStyle = null;
            headerShadowStyle = null;
            sectionCenteredStyle = null;
            checkboxLabelStyle = null;
            sidebarNavRectStyle = null;
            sidebarNavGUILayoutStyle = null;
            sidebarChevronStyle = null;
            scrollViewStyle = null;
            verticalScrollbarStyle = null;
            verticalScrollbarThumbStyle = null;
            horizontalScrollbarStyle = null;
            horizontalScrollbarThumbStyle = null;
            nineSliceStyleCache.Clear();

            DestroyTextureSafely(panelBg);
            DestroyTextureSafely(cardTex);
            DestroyTextureSafely(buttonTex);
            DestroyTextureSafely(hoverTex);
            DestroyTextureSafely(dividerTex);
            DestroyTextureSafely(checkboxOffTex);
            DestroyTextureSafely(checkboxOnTex);
            DestroyTextureSafely(checkboxHoverTex);
            DestroyTextureSafely(checkboxMarkTex);
            DestroyTextureSafely(scrollTrackTex);
            DestroyTextureSafely(scrollThumbTex);
            DestroyTextureSafely(scrollThumbHoverTex);

            panelBg = null;
            cardTex = null;
            buttonTex = null;
            hoverTex = null;
            dividerTex = null;
            checkboxOffTex = null;
            checkboxOnTex = null;
            checkboxHoverTex = null;
            checkboxMarkTex = null;
            scrollTrackTex = null;
            scrollThumbTex = null;
            scrollThumbHoverTex = null;

            trackedTextCache.Clear();
            buttonAnims.Clear();
            sidebarAnims.Clear();
            checkboxAnims.Clear();
            savedVerticalScrollbars.Clear();
            savedVerticalScrollbarThumbs.Clear();
            savedHorizontalScrollbars.Clear();
            savedHorizontalScrollbarThumbs.Clear();

            initialized = false;
            panelOpenStartTime = -1f;
            entranceIndex = 0;
            entranceFrame = -1;
            entrancePassType = EventType.Ignore;
            windowMotionInitialized = false;
            windowMotionTarget = false;
            windowMotion = 0f;
            contentMotion = 1f;

            WatermarkStyle.ClearCache();
            ProductBrandStyle.ClearCache();
            SidebarStyle.ClearCache();
            ESPStyleRender.ClearCache();
        }

        // ============================================================
        // STYLES
        // ============================================================

        public static GUIStyle Header
        {
            get
            {
                EnsureInitialized();
                return headerStyle;
            }
        }

        public static GUIStyle Label
        {
            get
            {
                EnsureInitialized();
                return labelStyle;
            }
        }

        public static GUIStyle Section
        {
            get
            {
                EnsureInitialized();
                return sectionStyle;
            }
        }

        public static GUIStyle Window()
        {
            EnsureInitialized();
            return panelStyle;
        }

        // ============================================================
        // LABELS
        // ============================================================

        public static void HeaderLabel(string text)
        {
            EnsureInitialized();

            float fade =
                BeginEntrance();

            Color previous =
                GUI.color;

            GUI.color =
                new Color(
                    1f,
                    1f,
                    1f,
                    fade
                );

            s_calcContent.text = text;
            Rect r =
                GUILayoutUtility.GetRect(
                    s_calcContent,
                    headerStyle
                );

            Rect shadow = r;

            shadow.x += 1f;
            shadow.y += 1f;

            EnsureCachedTextStyles();

            GUI.Label(
                shadow,
                text,
                headerShadowStyle
            );

            GUI.Label(
                r,
                text,
                headerStyle
            );

            Rect line =
                GUILayoutUtility.GetRect(
                    Mathf.Min(
                        r.width,
                        170f
                    ),
                    4f
                );

            line.width =
                Mathf.Min(
                    r.width,
                    170f
                );

            if (
                Event.current.type ==
                EventType.Repaint
            )
            {
                Color c =
                    AccentGlow;

                c.a *=
                    Breathe(
                        2.2f,
                        0.65f,
                        1f
                    ) * fade;

                GUI.color = c;

                GUI.DrawTexture(
                    new Rect(
                        line.x,
                        line.y + 1f,
                        line.width,
                        1f
                    ),
                    dividerTex,
                    ScaleMode.StretchToFill,
                    true
                );
            }

            GUI.color = previous;
        }

        public static void BodyLabel(string text)
        {
            EnsureInitialized();

            float fade =
                BeginEntrance();

            Color previous =
                GUI.color;

            GUI.color =
                new Color(
                    1f,
                    1f,
                    1f,
                    fade
                );

            GUILayout.Label(
                Tracked(text, 1),
                labelStyle
            );

            GUI.color = previous;
        }

        public static void SectionLabel(
            string text,
            Color? accentColor = null)
        {
            EnsureInitialized();

            if (string.IsNullOrEmpty(text))
            {
                GUILayout.Space(4f);
                return;
            }

            Color accent =
                accentColor ?? Accent;

            float fade =
                BeginEntrance();

            GUILayout.Space(4f);

            GUILayout.BeginHorizontal();

            Rect markerRect =
                GUILayoutUtility.GetRect(
                    3f,
                    16f,
                    GUILayout.Width(3f),
                    GUILayout.Height(16f)
                );

            if (
                Event.current.type ==
                EventType.Repaint
            )
            {
                Color marker =
                    accent;

                marker.a =
                    0.95f * fade;

                Color previous =
                    GUI.color;

                GUI.color =
                    marker;

                GUI.DrawTexture(
                    markerRect,
                    Texture2D.whiteTexture,
                    ScaleMode.StretchToFill,
                    true
                );

                GUI.color =
                    previous;
            }

            GUILayout.Space(7f);

            s_calcContent.text = text.ToUpperInvariant();
            Rect textRect =
                GUILayoutUtility.GetRect(
                    s_calcContent,
                    sectionStyle,
                    GUILayout.Height(16f)
                );

            EnsureCachedTextStyles();

            sectionCenteredStyle.normal.textColor =
                new Color(
                    accent.r,
                    accent.g,
                    accent.b,
                    fade
                );

            GUI.Label(
                textRect,
                GetTrackedText(
                    text.ToUpperInvariant()
                ),
                sectionCenteredStyle
            );

            GUILayout.FlexibleSpace();

            GUILayout.EndHorizontal();

            GUI.color =
                Color.white;

            GUILayout.Space(3f);

            Rect line =
                GUILayoutUtility.GetRect(
                    1f,
                    1f,
                    GUILayout.ExpandWidth(true)
                );

            if (
                Event.current.type ==
                EventType.Repaint
            )
            {
                Color c =
                    accent;

                c.a =
                    0.22f * fade;

                Color previous =
                    GUI.color;

                GUI.color = c;

                GUI.DrawTexture(
                    line,
                    dividerTex,
                    ScaleMode.StretchToFill,
                    true
                );

                GUI.color =
                    previous;
            }
        }

        public static void Divider(
            float height = 10f)
        {
            EnsureInitialized();

            float fade =
                BeginEntrance();

            Rect r =
                GUILayoutUtility.GetRect(
                    1f,
                    height,
                    GUILayout.ExpandWidth(true)
                );

            if (
                Event.current.type ==
                EventType.Repaint
            )
            {
                Color c =
                    AccentDim;

                c.a *= fade;

                GUI.color = c;

                GUI.DrawTexture(
                    new Rect(
                        r.x,
                        r.y +
                        height * 0.5f,
                        r.width,
                        1f
                    ),
                    dividerTex,
                    ScaleMode.StretchToFill,
                    true
                );

                GUI.color =
                    Color.white;
            }
        }

        // ============================================================
        // SCROLLVIEW
        // ============================================================

        public static Vector2 BeginScrollView(
            Vector2 scrollPosition,
            params GUILayoutOption[] options)
        {
            EnsureInitialized();

            return GUILayout.BeginScrollView(
                scrollPosition,
                false,
                false,
                horizontalScrollbarStyle,
                verticalScrollbarStyle,
                scrollViewStyle,
                options
            );
        }

        public static void EndScrollView()
        {
            GUILayout.EndScrollView();
        }

        /// <param name="restoreSkin">
        /// True when the caller closes the view with EndRectScrollView, which puts the
        /// previous scrollbar styles back. The page scroll view passes false: it closes
        /// with plain GUI.EndScrollView, and the lists nested in it use the same
        /// themed scrollbars from the skin.
        /// </param>
        public static void BeginRectScrollView(
            Rect position,
            ref Vector2 scrollPosition,
            Rect viewRect,
            bool alwaysShowHorizontal,
            bool alwaysShowVertical,
            bool restoreSkin = true)
        {
            EnsureInitialized();

            GUISkin skin = GUI.skin;

            if (restoreSkin)
            {
                savedVerticalScrollbars.Push(skin.verticalScrollbar);
                savedVerticalScrollbarThumbs.Push(skin.verticalScrollbarThumb);
                savedHorizontalScrollbars.Push(skin.horizontalScrollbar);
                savedHorizontalScrollbarThumbs.Push(skin.horizontalScrollbarThumb);
            }

            ApplySkinScrollbars(
                skin,
                verticalScrollbarStyle,
                verticalScrollbarThumbStyle,
                horizontalScrollbarStyle,
                horizontalScrollbarThumbStyle);

            scrollPosition =
                GUI.BeginScrollView(
                    position,
                    scrollPosition,
                    viewRect,
                    alwaysShowHorizontal,
                    alwaysShowVertical
                );
        }

        public static void EndRectScrollView()
        {
            GUI.EndScrollView();

            // The four stacks are always pushed and cleared together.
            if (savedVerticalScrollbars.Count == 0)
                return;

            ApplySkinScrollbars(
                GUI.skin,
                savedVerticalScrollbars.Pop(),
                savedVerticalScrollbarThumbs.Pop(),
                savedHorizontalScrollbars.Pop(),
                savedHorizontalScrollbarThumbs.Pop());
        }

        // Every GUISkin style setter rebuilds the skin's complete name -> style
        // dictionary, so a style is assigned only when it really changes. Previously
        // the page scroll view alone forced eight rebuilds (~20 KB of garbage) per frame.
        private static void ApplySkinScrollbars(
            GUISkin skin,
            GUIStyle vertical,
            GUIStyle verticalThumb,
            GUIStyle horizontal,
            GUIStyle horizontalThumb)
        {
            if (!ReferenceEquals(skin.verticalScrollbar, vertical))
                skin.verticalScrollbar = vertical;

            if (!ReferenceEquals(skin.verticalScrollbarThumb, verticalThumb))
                skin.verticalScrollbarThumb = verticalThumb;

            if (!ReferenceEquals(skin.horizontalScrollbar, horizontal))
                skin.horizontalScrollbar = horizontal;

            if (!ReferenceEquals(skin.horizontalScrollbarThumb, horizontalThumb))
                skin.horizontalScrollbarThumb = horizontalThumb;
        }

        // ============================================================
        // OLD BUTTON CORE
        // ============================================================

        private static bool DrawButtonCore(
            Rect rect,
            string label,
            Color tint,
            float alphaMul = 1f)
        {
            int id = GUIUtility.GetControlID(
                GetStableControlHint(label, 101),
                FocusType.Passive,
                rect
            );

            Event e =
                Event.current;

            bool hover =
                rect.Contains(
                    e.mousePosition
                );

            bool clicked = false;

            Anim a =
                GetAnim(id);

            if (
                e.type ==
                EventType.MouseDown &&
                hover &&
                e.button == 0
            )
            {
                GUIUtility.hotControl = id;
                e.Use();
            }
            else if (
                e.type ==
                EventType.MouseUp &&
                GUIUtility.hotControl == id
            )
            {
                GUIUtility.hotControl = 0;
                e.Use();

                if (hover)
                {
                    clicked = true;
                    a.clickPulse = 1f;
                }
            }

            bool pressed =
                GUIUtility.hotControl == id &&
                hover;

            if (!a.tintInit)
            {
                a.tint = tint;
                a.tintInit = true;
            }

            if (
                e.type ==
                EventType.Repaint
            )
            {
                float dt =
                    SafeDelta;

                a.hoverT =
                    Mathf.MoveTowards(
                        a.hoverT,
                        hover ? 1f : 0f,
                        dt * 8f
                    );

                a.pressT =
                    Mathf.MoveTowards(
                        a.pressT,
                        pressed ? 1f : 0f,
                        dt * 16f
                    );

                a.clickPulse =
                    Mathf.MoveTowards(
                        a.clickPulse,
                        0f,
                        dt * 4f
                    );

                a.tint =
                    Color.Lerp(
                        a.tint,
                        tint,
                        1f -
                        Mathf.Exp(
                            -dt * 10f
                        )
                    );

                // Eased hover for the drawn glow/brightness; the underlying
                // MoveTowards state stays linear and allocation-free.
                float hoverEase =
                    a.hoverT * a.hoverT * (3f - 2f * a.hoverT);

                Color previous =
                    GUI.color;

                if (a.hoverT > 0.01f)
                {
                    Color glow =
                        a.tint;

                    glow.a =
                        hoverEase *
                        0.10f *
                        alphaMul;

                    GUI.color =
                        glow;

                    Rect gr =
                        new Rect(
                            rect.x -
                            4f * hoverEase,

                            rect.y -
                            3f * hoverEase,

                            rect.width +
                            8f * hoverEase,

                            rect.height +
                            6f * hoverEase
                        );

                    GUI.DrawTexture(
                        gr,
                        hoverTex,
                        ScaleMode.StretchToFill,
                        true
                    );
                }

                float brightness =
                    1f +
                    hoverEase * 0.045f -
                    a.pressT * 0.10f;

                Color draw =
                    new Color(
                        Mathf.Clamp01(
                            a.tint.r *
                            brightness
                        ),
                        Mathf.Clamp01(
                            a.tint.g *
                            brightness
                        ),
                        Mathf.Clamp01(
                            a.tint.b *
                            brightness
                        ),
                        alphaMul
                    );

                GUI.color =
                    draw;

                DrawNineSlice(rect, buttonTex, 9);

                GUI.color =
                    new Color(
                        1f,
                        1f,
                        1f,
                        alphaMul
                    );

                GUI.Label(
                    new Rect(
                        rect.x + 4f,
                        rect.y,
                        rect.width - 8f,
                        rect.height
                    ),
                    Loc.T(label),
                    buttonLabelStyle
                );

                GUI.color =
                    previous;
            }

            return clicked;
        }

        // ============================================================
        // CHECKBOX RECT IMPLEMENTATION
        // ============================================================

        private static bool DrawCheckboxCore(
            Rect rect,
            string label,
            bool value,
            float alphaMul = 1f)
        {
            int id = GUIUtility.GetControlID(
                GetStableControlHint(label, 211),
                FocusType.Passive,
                rect
            );

            Event e =
                Event.current;

            bool hover =
                rect.Contains(
                    e.mousePosition
                );

            bool clicked = false;

            CheckboxAnim a =
                GetCheckboxAnim(id);

            if (
                e.type ==
                EventType.MouseDown &&
                hover &&
                e.button == 0
            )
            {
                GUIUtility.hotControl = id;
                e.Use();
            }
            else if (
                e.type ==
                EventType.MouseUp &&
                GUIUtility.hotControl == id
            )
            {
                GUIUtility.hotControl = 0;
                e.Use();

                if (hover)
                {
                    clicked = true;
                    a.pulseT = 1f;
                }
            }

            bool pressed =
                GUIUtility.hotControl == id &&
                hover;

            if (
                e.type ==
                EventType.Repaint
            )
            {
                float dt =
                    SafeDelta;

                a.hoverT =
                    Mathf.MoveTowards(
                        a.hoverT,
                        hover ? 1f : 0f,
                        dt * 10f
                    );

                a.pressT =
                    Mathf.MoveTowards(
                        a.pressT,
                        pressed ? 1f : 0f,
                        dt * 14f
                    );

                a.checkT =
                    Mathf.MoveTowards(
                        a.checkT,
                        value ? 1f : 0f,
                        dt * 12f
                    );

                a.pulseT =
                    Mathf.MoveTowards(
                        a.pulseT,
                        0f,
                        dt * 5f
                    );

                Color previous =
                    GUI.color;

                // ----------------------------------------------------
                // LABEL
                // ----------------------------------------------------

                string text =
                    label ?? string.Empty;

                Color textColor =
                    Color.Lerp(
                        TextMuted,
                        TextHeader,
                        Mathf.Max(
                            a.hoverT * 0.65f,
                            a.checkT
                        )
                    );

                textColor.a *=
                    alphaMul;

                checkboxLabelStyle.normal.textColor =
                    textColor;

                GUI.color =
                    new Color(
                        1f,
                        1f,
                        1f,
                        alphaMul
                    );

                // ----------------------------------------------------
                // FIXED-LAYOUT LABEL + RIGHT-ALIGNED CHECKBOX
                // ----------------------------------------------------

                const float checkboxGap = 8f;
                const float leftPadding = 2f;
                const float rightPadding = 2f;
                const float boxSize = 16f;

                float boxX = Mathf.Max(
                    rect.x + leftPadding,
                    rect.xMax - rightPadding - boxSize
                );

                float labelWidth = Mathf.Max(
                    1f,
                    boxX - checkboxGap - (rect.x + leftPadding)
                );

                GUI.Label(
                    new Rect(
                        rect.x + leftPadding,
                        rect.y,
                        labelWidth,
                        rect.height
                    ),
                    Loc.T(text),
                    checkboxLabelStyle
                );

                // Keep the box at the same right edge regardless of label length.

                Rect box =
                    new Rect(
                        boxX,
                        rect.y +
                        (rect.height -
                        boxSize) *
                        0.5f,
                        boxSize,
                        boxSize
                    );

                // ----------------------------------------------------
                // HOVER GLOW
                // ----------------------------------------------------

                if (a.hoverT > 0.01f)
                {
                    Color glow =
                        AccentGlow;

                    glow.a =
                        a.hoverT *
                        0.10f *
                        alphaMul;

                    GUI.color =
                        glow;

                    GUI.DrawTexture(
                        new Rect(
                            box.x -
                            4f * a.hoverT,

                            box.y -
                            4f * a.hoverT,

                            box.width +
                            8f * a.hoverT,

                            box.height +
                            8f * a.hoverT
                        ),
                        checkboxHoverTex,
                        ScaleMode.StretchToFill,
                        true
                    );
                }

                // ----------------------------------------------------
                // MAIN CHECKBOX
                // ----------------------------------------------------

                GUI.color =
                    new Color(
                        1f,
                        1f,
                        1f,
                        alphaMul
                    );

                GUI.DrawTexture(
                    box,
                    value
                        ? checkboxOnTex
                        : checkboxOffTex,
                    ScaleMode.StretchToFill,
                    true
                );

                // ----------------------------------------------------
                // CHECKMARK
                // ----------------------------------------------------

                if (a.checkT > 0.01f)
                {
                    float checkAlpha =
                        Mathf.Clamp01(
                            a.checkT
                        );

                    Color checkColor =
                        new Color(
                            0.90f,
                            0.97f,
                            1.00f,
                            checkAlpha *
                            alphaMul
                        );

                    GUI.color =
                        checkColor;

                    float x = box.x;
                    float y = box.y;
                    float s = box.width;
                    float stroke = Mathf.Max(1.8f, s * 0.13f);
                    Matrix4x4 previousMatrix = GUI.matrix;

                    // Short arm: rounded capsule rotated downwards to form
                    // a clean checkmark rather than a square-ended line.
                    Rect shortArm = new Rect(
                        x + s * 0.15f,
                        y + s * 0.375f,
                        s * 0.30f,
                        stroke
                    );
                    GUIUtility.RotateAroundPivot(
                        42f,
                        new Vector2(
                            shortArm.x + shortArm.width * 0.5f,
                            shortArm.y + shortArm.height * 0.5f
                        )
                    );
                    GUI.DrawTexture(
                        shortArm,
                        checkboxMarkTex,
                        ScaleMode.StretchToFill,
                        true
                    );
                    GUI.matrix = previousMatrix;

                    // Long arm rises into the right side of the tick.
                    Rect longArm = new Rect(
                        x + s * 0.35f,
                        y + s * 0.335f,
                        s * 0.46f,
                        stroke
                    );
                    GUIUtility.RotateAroundPivot(
                        -45f,
                        new Vector2(
                            longArm.x + longArm.width * 0.5f,
                            longArm.y + longArm.height * 0.5f
                        )
                    );
                    GUI.DrawTexture(
                        longArm,
                        checkboxMarkTex,
                        ScaleMode.StretchToFill,
                        true
                    );
                    GUI.matrix = previousMatrix;
                }

                GUI.color =
                    previous;
            }

            return clicked;
        }

        // ============================================================
        // RECT BUTTON API
        // ============================================================

        public static bool DrawButton(
            Rect rect,
            string label,
            Color tint)
        {
            EnsureInitialized();

            return DrawButtonCore(
                rect,
                label,
                tint,
                1f
            );
        }

        // ============================================================
        // IMPORTANT:
        // SAME METHOD NAME / SAME SIGNATURE.
        // NOW IT IS A CHECKBOX INSTEAD OF A TOGGLE BUTTON.
        // ============================================================

        public static bool DrawToggleButton(
            Rect rect,
            string label,
            bool value)
        {
            EnsureInitialized();

            return DrawCheckboxCore(
                rect,
                label,
                value,
                1f
            )
                ? !value
                : value;
        }

        // ============================================================
        // NORMAL BUTTON
        // ============================================================

        public static bool DrawButton(
            string label,
            float height = 20f)
        {
            EnsureInitialized();

            float fade =
                BeginEntrance();

            GUILayout.Space(3f);

            Rect rect =
                GUILayoutUtility.GetRect(
                    GUIContent.none,
                    GUIStyle.none,
                    GUILayout.Height(height),
                    GUILayout.ExpandWidth(true)
                );

            return DrawButtonCore(
                rect,
                label,
                Accent,
                fade
            );
        }

        // ============================================================
        // SAME METHOD NAME / SAME SIGNATURE.
        // NOW RENDERS CHECKBOX.
        // ============================================================

        public static bool DrawToggleButton(
            string label,
            bool value,
            float height = 20f)
        {
            EnsureInitialized();

            float fade =
                BeginEntrance();

            GUILayout.Space(3f);

            Rect rect =
                GUILayoutUtility.GetRect(
                    GUIContent.none,
                    GUIStyle.none,
                    GUILayout.Height(height),
                    GUILayout.ExpandWidth(true)
                );

            return DrawCheckboxCore(
                rect,
                label,
                value,
                fade
            )
                ? !value
                : value;
        }

        // ============================================================
        // EXPLICIT CHECKBOX API
        // ============================================================

        public static bool DrawCheckbox(
            string label,
            bool value,
            float height = 26f)
        {
            EnsureInitialized();

            float fade =
                BeginEntrance();

            GUILayout.Space(2f);

            Rect rect =
                GUILayoutUtility.GetRect(
                    GUIContent.none,
                    GUIStyle.none,
                    GUILayout.Height(height),
                    GUILayout.ExpandWidth(true)
                );

            return DrawCheckboxCore(
                rect,
                label,
                value,
                fade
            )
                ? !value
                : value;
        }

        // ============================================================
        // SIDEBAR
        // ============================================================

        /// <summary>Absolute-position animated sidebar item for Rect-based IMGUI layouts.</summary>
        public static bool DrawSidebarTabRect(
            Rect rect,
            string label,
            bool selected,
            Color? accentColor = null)
        {
            EnsureInitialized();
            Color accent = accentColor ?? Accent;
            int id = GUIUtility.GetControlID(
                GetStableControlHint(label, 307),
                FocusType.Passive,
                rect
            );
            Event e = Event.current;
            bool hover = rect.Contains(e.mousePosition);
            bool clicked = false;
            SidebarAnim a = GetSidebarAnim(id);

            if (e.type == EventType.MouseDown && hover && e.button == 0)
            {
                e.Use();
                clicked = true;
            }

            if (e.type == EventType.Repaint)
            {
                float dt = SafeDelta;
                a.selectT = Mathf.MoveTowards(a.selectT, selected ? 1f : 0f, dt * 11f);
                a.hoverT = Mathf.MoveTowards(a.hoverT, hover ? 1f : 0f, dt * 13f);
                float fade = PanelOpenProgress();
                float motion = Mathf.SmoothStep(0f, 2.5f, Mathf.Max(a.selectT, a.hoverT * 0.72f));
                Color previous = GUI.color;

                float alpha = (a.selectT * 0.115f + a.hoverT * (1f - a.selectT) * 0.065f) * fade;
                if (alpha > 0.001f)
                {
                    Color bg = accent; bg.a = alpha; GUI.color = bg;
                    DrawNineSlice(
                        new Rect(rect.x + 4f + motion, rect.y + 1f, rect.width - 8f, rect.height - 2f),
                        cardTex,
                        9
                    );
                }

                if (a.selectT > 0.01f)
                {
                    float railHeight = Mathf.Lerp(rect.height * 0.48f, rect.height * 0.82f, a.selectT);
                    float railY = rect.y + (rect.height - railHeight) * 0.5f;
                    Color railColor = accent; railColor.a = a.selectT * fade; GUI.color = railColor;
                    GUI.DrawTexture(new Rect(rect.x + 1f, railY, 2.5f, railHeight), buttonTex, ScaleMode.StretchToFill, true);
                }

                GUI.color = previous;
                EnsureSidebarTextStyles();
                Color textColor = Color.Lerp(TextMuted, TextHeader, Mathf.Max(a.selectT, a.hoverT * 0.72f));
                textColor.a *= fade;
                sidebarNavRectStyle.normal.textColor = textColor;
                GUI.Label(
                    new Rect(rect.x + 15f + motion, rect.y, rect.width - 21f, rect.height),
                    label,
                    sidebarNavRectStyle
                );

                if (a.selectT > 0.35f)
                {
                    Color chevron = AccentGlow;
                    chevron.a = a.selectT * 0.72f * fade;
                    sidebarChevronStyle.normal.textColor = chevron;
                    GUI.Label(
                        new Rect(rect.xMax - 19f, rect.y, 12f, rect.height),
                        Loc.T("\u203A"),
                        sidebarChevronStyle
                    );
                }
            }

            return clicked;
        }

        public static bool DrawSidebarTab(
            string label,
            bool selected,
            float height = 32f,
            Color? accentColor = null)
        {
            EnsureInitialized();

            Color accent =
                accentColor ?? Accent;

            float fade =
                BeginEntrance();

            GUILayout.Space(2f);

            Rect rect =
                GUILayoutUtility.GetRect(
                    GUIContent.none,
                    GUIStyle.none,
                    GUILayout.Height(height),
                    GUILayout.ExpandWidth(true)
                );

            int id = GUIUtility.GetControlID(
                GetStableControlHint(label, 401),
                FocusType.Passive,
                rect
            );

            Event e =
                Event.current;

            bool hover =
                rect.Contains(
                    e.mousePosition
                );

            bool clicked = false;

            SidebarAnim a =
                GetSidebarAnim(id);

            if (
                e.type ==
                EventType.MouseDown &&
                hover &&
                e.button == 0
            )
            {
                e.Use();
                clicked = true;
            }

            if (
                e.type ==
                EventType.Repaint
            )
            {
                float dt =
                    SafeDelta;

                a.selectT =
                    Mathf.MoveTowards(
                        a.selectT,
                        selected ? 1f : 0f,
                        dt * 9f
                    );

                a.hoverT =
                    Mathf.MoveTowards(
                        a.hoverT,
                        hover ? 1f : 0f,
                        dt * 9f
                    );

                Color previous =
                    GUI.color;

                float alpha =
                    (
                        a.selectT * 0.11f +
                        a.hoverT *
                        (1f - a.selectT) *
                        0.055f
                    ) * fade;

                if (alpha > 0.001f)
                {
                    Color bg =
                        accent;

                    bg.a =
                        alpha;

                    GUI.color =
                        bg;

                    DrawNineSlice(
                        new Rect(
                            rect.x + 4f,
                            rect.y + 1f,
                            rect.width - 8f,
                            rect.height - 2f
                        ),
                        cardTex,
                        9
                    );
                }

                if (a.selectT > 0.01f)
                {
                    float h =
                        rect.height *
                        (
                            0.52f +
                            a.selectT * 0.30f
                        );

                    Rect bar =
                        new Rect(
                            rect.x,
                            rect.y +
                            (
                                rect.height -
                                h
                            ) * 0.5f,
                            3f,
                            h
                        );

                    Color bc =
                        accent;

                    bc.a =
                        a.selectT *
                        fade;

                    GUI.color =
                        bc;

                    GUI.DrawTexture(
                        bar,
                        buttonTex,
                        ScaleMode.StretchToFill,
                        true
                    );
                }

                GUI.color =
                    previous;

                EnsureSidebarTextStyles();
                Color tc =
                    Color.Lerp(
                        TextMuted,
                        TextHeader,
                        Mathf.Max(
                            a.selectT,
                            a.hoverT * 0.65f
                        )
                    );

                tc.a *= fade;

                sidebarNavGUILayoutStyle.normal.textColor = tc;

                GUI.Label(
                    new Rect(
                        rect.x + 13f,
                        rect.y,
                        rect.width - 18f,
                        rect.height
                    ),
                    label,
                    sidebarNavGUILayoutStyle
                );
            }

            return clicked;
        }

        // ============================================================
        // TEXT CACHE
        // ============================================================

        private static void EnsureSidebarTextStyles()
        {
            if (buttonLabelStyle == null)
                EnsureInitialized();

            if (sidebarNavRectStyle == null)
            {
                sidebarNavRectStyle = new GUIStyle(buttonLabelStyle)
                {
                    alignment = TextAnchor.MiddleLeft,
                    fontSize = 11,
                    wordWrap = false
                };
            }

            if (sidebarNavGUILayoutStyle == null)
            {
                sidebarNavGUILayoutStyle = new GUIStyle(buttonLabelStyle)
                {
                    alignment = TextAnchor.MiddleLeft,
                    fontSize = 12,
                    wordWrap = false
                };
            }

            if (sidebarChevronStyle == null)
            {
                sidebarChevronStyle = new GUIStyle(buttonLabelStyle)
                {
                    alignment = TextAnchor.MiddleCenter,
                    fontSize = 10,
                    wordWrap = false
                };
            }
        }

        private static void EnsureCachedTextStyles()
        {
            if (headerShadowStyle == null)
            {
                headerShadowStyle =
                    new GUIStyle(
                        headerStyle
                    );

                headerShadowStyle.normal.textColor =
                    new Color(
                        0f,
                        0f,
                        0f,
                        0.35f
                    );
            }

            if (sectionCenteredStyle == null)
            {
                sectionCenteredStyle =
                    new GUIStyle(
                        sectionStyle
                    )
                    {
                        alignment =
                            TextAnchor.MiddleLeft,

                        padding =
                            new RectOffset(
                                0,
                                0,
                                0,
                                0
                            ),

                        margin =
                            new RectOffset(
                                0,
                                0,
                                0,
                                0
                            )
                    };
            }
        }

        private static string GetTrackedText(
            string text)
        {
            string cached;

            if (
                trackedTextCache.TryGetValue(
                    text,
                    out cached
                )
            )
            {
                return cached;
            }

            cached =
                Tracked(
                    text,
                    1
                );

            trackedTextCache[text] =
                cached;

            return cached;
        }

        private static string Tracked(
            string text,
            int spaces)
        {
            if (
                spaces <= 0 ||
                string.IsNullOrEmpty(text)
            )
            {
                return text;
            }

            StringBuilder sb =
                new StringBuilder(
                    text.Length *
                    (spaces + 1)
                );

            for (
                int i = 0;
                i < text.Length;
                i++
            )
            {
                sb.Append(text[i]);

                if (
                    i <
                    text.Length - 1
                )
                {
                    sb.Append(
                        ' ',
                        spaces
                    );
                }
            }

            return sb.ToString();
        }
    }

    // ========================================================================
    // WATERMARK
    // ========================================================================

    public static class WatermarkStyle
    {
        public static bool Enabled = true;
        public static bool ShowBadge = true;
        public static bool ShowName = true;
        public static bool ShowGame = true;

        public static string BadgeText = "IW";
        public static string BrandText = "Insightware";
        public static string GameText = "REPO";

        public static float Opacity = 0.72f;
        public static float Scale = 1.00f;
        public static float X = 10f;
        public static float Y = 10f;

        private static Texture2D _background;
        private static Texture2D _badgeBackground;

        private static GUIStyle _badgeStyle;
        private static GUIStyle _brandStyle;
        private static GUIStyle _gameStyle;

        public static void Draw()
        {
            if (!Enabled)
                return;

            float scale =
                Mathf.Clamp(
                    Scale,
                    0.70f,
                    1.50f
                );

            float opacity =
                Mathf.Clamp01(
                    Opacity
                );

            const float baseWidth = 190f;
            const float baseHeight = 23f;

            float width =
                baseWidth * scale;

            float height =
                baseHeight * scale;

            float x =
                Mathf.Clamp(
                    X,
                    0f,
                    Mathf.Max(
                        0f,
                        Screen.width - width
                    )
                );

            float y =
                Mathf.Clamp(
                    Y,
                    0f,
                    Mathf.Max(
                        0f,
                        Screen.height - height
                    )
                );

            Ensure();

            Color oldColor =
                GUI.color;

            int oldDepth =
                GUI.depth;

            try
            {
                GUI.depth = -10000;

                GUI.color =
                    new Color(
                        1f,
                        1f,
                        1f,
                        opacity
                    );

                UIThemeStyleRender.DrawNineSlice(
                    new Rect(x, y, width, height),
                    _background,
                    7
                );

                if (ShowBadge)
                {
                    const float bx = 4f;
                    const float by = 3f;
                    const float bw = 31f;
                    const float bh = 17f;

                    UIThemeStyleRender.DrawNineSlice(
                        new Rect(
                            x + bx * scale,
                            y + by * scale,
                            bw * scale,
                            bh * scale
                        ),
                        _badgeBackground,
                        7
                    );

                    GUI.Label(
                        new Rect(
                            x + bx * scale,
                            y + by * scale,
                            bw * scale,
                            bh * scale
                        ),
                        BadgeText,
                        _badgeStyle
                    );
                }

                if (ShowName)
                {
                    GUI.Label(
                        new Rect(
                            x + 41f * scale,
                            y,
                            72f * scale,
                            height
                        ),
                        BrandText,
                        _brandStyle
                    );
                }

                if (ShowGame)
                {
                    GUI.DrawTexture(
                        new Rect(
                            x + 117f * scale,
                            y + 7f * scale,
                            Mathf.Max(
                                1f,
                                scale
                            ),
                            9f * scale
                        ),
                        Texture2D.whiteTexture
                    );

                    GUI.Label(
                        new Rect(
                            x + 127f * scale,
                            y,
                            58f * scale,
                            height
                        ),
                        GameText,
                        _gameStyle
                    );
                }
            }
            finally
            {
                GUI.color =
                    oldColor;

                GUI.depth =
                    oldDepth;
            }
        }

        public static void SetPosition(
            float x,
            float y)
        {
            X = x;
            Y = y;
        }

        public static void SetScale(
            float scale)
        {
            Scale =
                Mathf.Clamp(
                    scale,
                    0.70f,
                    1.50f
                );
        }

        public static void SetOpacity(
            float opacity)
        {
            Opacity =
                Mathf.Clamp01(
                    opacity
                );
        }

        public static void SetText(
            string badge,
            string brand,
            string game)
        {
            BadgeText =
                badge ?? string.Empty;

            BrandText =
                brand ?? string.Empty;

            GameText =
                game ?? string.Empty;
        }

        public static void Reset()
        {
            Enabled = true;
            ShowBadge = true;
            ShowName = true;
            ShowGame = true;

            BadgeText = "IW";
            BrandText = "Insightware";
            GameText = "REPO";

            Opacity = 0.72f;
            Scale = 1.00f;
            X = 10f;
            Y = 10f;
        }

        public static void ClearCache()
        {
            UIThemeStyleRender.ForgetNineSliceTexture(_background);
            UIThemeStyleRender.ForgetNineSliceTexture(_badgeBackground);
            UIThemeStyleRender.DestroyTextureSafely(_background);
            UIThemeStyleRender.DestroyTextureSafely(_badgeBackground);
            _background = null;
            _badgeBackground = null;
            _badgeStyle = null;
            _brandStyle = null;
            _gameStyle = null;
        }

        private static void Ensure()
        {
            if (_background == null)
            {
                _background =
                    UIThemeStyleRender.CreateRoundedTexture(
                        48,
                        24,
                        6,
                        new Color(
                            0.025f,
                            0.040f,
                            0.075f,
                            0.42f
                        ),
                        new Color(
                            0.16f,
                            0.25f,
                            0.42f,
                            0.48f
                        )
                    );
            }

            if (_badgeBackground == null)
            {
                _badgeBackground =
                    UIThemeStyleRender.CreateRoundedTexture(
                        32,
                        24,
                        6,
                        new Color(
                            0.10f,
                            0.16f,
                            0.28f,
                            0.38f
                        ),
                        new Color(
                            0.28f,
                            0.40f,
                            0.62f,
                            0.65f
                        )
                    );
            }

            if (_badgeStyle == null)
            {
                _badgeStyle =
                    new GUIStyle(
                        GUI.skin.label
                    )
                    {
                        alignment =
                            TextAnchor.MiddleCenter,

                        fontSize = 9,

                        fontStyle =
                            FontStyle.Bold,

                        padding =
                            new RectOffset(
                                0,
                                0,
                                0,
                                0
                            ),

                        margin =
                            new RectOffset(
                                0,
                                0,
                                0,
                                0
                            )
                    };

                _badgeStyle.normal.textColor =
                    new Color(
                        0.72f,
                        0.80f,
                        0.94f,
                        0.88f
                    );
            }

            if (_brandStyle == null)
            {
                _brandStyle =
                    new GUIStyle(
                        GUI.skin.label
                    )
                    {
                        alignment =
                            TextAnchor.MiddleLeft,

                        fontSize = 10,

                        fontStyle =
                            FontStyle.Bold,

                        padding =
                            new RectOffset(
                                0,
                                0,
                                0,
                                0
                            ),

                        margin =
                            new RectOffset(
                                0,
                                0,
                                0,
                                0
                            )
                    };

                _brandStyle.normal.textColor =
                    new Color(
                        0.78f,
                        0.81f,
                        0.88f,
                        0.78f
                    );
            }

            if (_gameStyle == null)
            {
                _gameStyle =
                    new GUIStyle(
                        GUI.skin.label
                    )
                    {
                        alignment =
                            TextAnchor.MiddleLeft,

                        fontSize = 8,

                        fontStyle =
                            FontStyle.Normal,

                        padding =
                            new RectOffset(
                                0,
                                0,
                                0,
                                0
                            ),

                        margin =
                            new RectOffset(
                                0,
                                0,
                                0,
                                0
                            )
                    };

                _gameStyle.normal.textColor =
                    new Color(
                        0.78f,
                        0.81f,
                        0.88f,
                        0.78f
                    );
            }
        }
    }

    // ========================================================================
    // PRODUCT ICON
    // ========================================================================

    public static class ProductBrandStyle
    {
        private static Texture2D _fallbackTexture;
        private static GUIStyle _iconStyle;

        public static void DrawIcon(
            Rect rect,
            string text = "IW",
            Color? textColor = null)
        {
            Texture2D productIcon = ProductIconAsset.Get();
            Color old = GUI.color;
            // Keep the inherited alpha so the icon joins the opening cascade.
            GUI.color = new Color(1f, 1f, 1f, Mathf.Clamp01(old.a));

            if (productIcon != null)
            {
                // ProductIconAsset has already rounded the artwork iOS-style;
                // keep its colours unmodified.
                GUI.DrawTexture(rect, productIcon, ScaleMode.StretchToFill, true);
                GUI.color = old;
                return;
            }

            // Safe fallback if the embedded asset is missing or cannot be decoded.
            if (_fallbackTexture == null)
            {
                _fallbackTexture = UIThemeStyleRender.CreateRoundedTexture(
                    48, 48, 8,
                    UIThemeStyleRender.Palette.TileFill,
                    UIThemeStyleRender.Palette.TileBorder);
            }
            if (_iconStyle == null)
            {
                _iconStyle = new GUIStyle(GUI.skin.label)
                {
                    alignment = TextAnchor.MiddleCenter,
                    fontSize = 12,
                    fontStyle = FontStyle.Bold,
                    padding = new RectOffset(0, 0, 0, 0),
                    margin = new RectOffset(0, 0, 0, 0)
                };
            }

            _iconStyle.normal.textColor = textColor ?? UIThemeStyleRender.TextHeader;
            UIThemeStyleRender.DrawNineSlice(rect, _fallbackTexture, 9);
            GUI.Label(rect, text ?? string.Empty, _iconStyle);
            GUI.color = old;
        }

        public static void ClearCache()
        {
            UIThemeStyleRender.ForgetNineSliceTexture(_fallbackTexture);
            UIThemeStyleRender.DestroyTextureSafely(_fallbackTexture);
            _fallbackTexture = null;
            _iconStyle = null;
        }
    }

    // ========================================================================
    // SIDEBAR
    // ========================================================================

    public static class SidebarStyle
    {
        public enum Icon
        {
            Self,
            Lobby,
            Visuals,
            World,
            Tools,
            Misc,
            Search
        }

        public static readonly Color Accent =
            new Color(
                0.31f,
                0.55f,
                1.00f,
                1f
            );

        public static readonly Color AccentSoft =
            new Color(
                0.31f,
                0.55f,
                1.00f,
                0.14f
            );

        public static readonly Color Line =
            new Color(
                0.20f,
                0.25f,
                0.34f,
                0.40f
            );

        private static Texture2D _backgroundTexture;
        private static Texture2D _activeTexture;
        private static Texture2D _lineTexture;
        private static GUIStyle _categoryNormalStyle;
        private static GUIStyle _categoryExpandedStyle;
        private static GUIStyle _tabNormalStyle;
        private static GUIStyle _tabSelectedStyle;

        private static GUIStyle CreateSidebarLabelStyle(int fontSize, FontStyle fontStyle, TextAnchor alignment)
        {
            GUIStyle style = new GUIStyle(GUI.skin.label)
            {
                alignment = alignment,
                fontSize = fontSize,
                fontStyle = fontStyle,
                padding = new RectOffset(0, 0, 0, 0),
                margin = new RectOffset(0, 0, 0, 0),
                wordWrap = false,
                clipping = TextClipping.Clip
            };
            return style;
        }

        private static void EnsureStyles()
        {
            if (_categoryNormalStyle == null)
            {
                _categoryNormalStyle = CreateSidebarLabelStyle(10, FontStyle.Normal, TextAnchor.MiddleLeft);
                _categoryNormalStyle.normal.textColor = UIThemeStyleRender.TextMuted;
            }
            if (_categoryExpandedStyle == null)
            {
                _categoryExpandedStyle = CreateSidebarLabelStyle(10, FontStyle.Bold, TextAnchor.MiddleLeft);
                _categoryExpandedStyle.normal.textColor = UIThemeStyleRender.TextHeader;
            }
            if (_tabNormalStyle == null)
            {
                _tabNormalStyle = CreateSidebarLabelStyle(11, FontStyle.Normal, TextAnchor.MiddleLeft);
                _tabNormalStyle.normal.textColor = UIThemeStyleRender.TextMuted;
            }
            if (_tabSelectedStyle == null)
            {
                _tabSelectedStyle = CreateSidebarLabelStyle(11, FontStyle.Bold, TextAnchor.MiddleLeft);
                _tabSelectedStyle.normal.textColor = UIThemeStyleRender.TextHeader;
            }
        }

        public static void EnsureInitialized()
        {
            if (_backgroundTexture == null)
            {
                _backgroundTexture =
                    UIThemeStyleRender.CreateSolidTexture(
                        new Color(
                            0.025f,
                            0.035f,
                            0.060f,
                            0.34f
                        )
                    );
            }

            if (_activeTexture == null)
            {
                _activeTexture =
                    UIThemeStyleRender.CreateSolidTexture(
                        AccentSoft
                    );
            }

            if (_lineTexture == null)
            {
                _lineTexture =
                    UIThemeStyleRender.CreateSolidTexture(
                        Line
                    );
            }
        }

        public static bool DrawCategory(
            string label,
            Icon icon,
            bool expanded,
            float height = 34f)
        {
            EnsureInitialized();
            EnsureStyles();

            GUILayout.Space(4f);

            Rect rect =
                GUILayoutUtility.GetRect(
                    1f,
                    height,
                    GUILayout.ExpandWidth(true)
                );

            bool hover =
                rect.Contains(
                    Event.current.mousePosition
                );

            if (expanded)
            {
                GUI.DrawTexture(
                    rect,
                    _activeTexture
                );

                GUI.DrawTexture(
                    new Rect(
                        rect.x,
                        rect.y + 5f,
                        2f,
                        rect.height - 10f
                    ),
                    _activeTexture
                );
            }
            else if (hover)
            {
                GUI.DrawTexture(
                    rect,
                    _backgroundTexture
                );
            }

            Color iconColor =
                expanded
                    ? Accent
                    : UIThemeStyleRender.TextMuted;

            Color textColor =
                expanded
                    ? UIThemeStyleRender.TextHeader
                    : UIThemeStyleRender.TextMuted;

            DrawIcon(
                new Rect(
                    rect.x + 9f,
                    rect.y + 8f,
                    17f,
                    17f
                ),
                icon,
                iconColor
            );

            GUIStyle style = expanded ? _categoryExpandedStyle : _categoryNormalStyle;
            style.normal.textColor = textColor;

            GUI.Label(
                new Rect(
                    rect.x + 34f,
                    rect.y,
                    rect.width - 42f,
                    rect.height
                ),
                label ?? string.Empty,
                style
            );

            if (
                Event.current.type ==
                EventType.MouseUp &&
                hover
            )
            {
                Event.current.Use();
                return true;
            }

            return false;
        }

        public static bool DrawTab(
            string label,
            bool selected,
            float height = 29f)
        {
            EnsureInitialized();
            EnsureStyles();

            Rect rect =
                GUILayoutUtility.GetRect(
                    1f,
                    height,
                    GUILayout.ExpandWidth(true)
                );

            bool hover =
                rect.Contains(
                    Event.current.mousePosition
                );

            if (selected)
            {
                GUI.DrawTexture(
                    new Rect(
                        rect.x + 8f,
                        rect.y + 3f,
                        2f,
                        rect.height - 6f
                    ),
                    _activeTexture
                );

                GUI.DrawTexture(
                    new Rect(
                        rect.x + 10f,
                        rect.y,
                        rect.width - 10f,
                        rect.height
                    ),
                    _activeTexture
                );
            }
            else if (hover)
            {
                GUI.DrawTexture(
                    new Rect(
                        rect.x + 10f,
                        rect.y,
                        rect.width - 10f,
                        rect.height
                    ),
                    _backgroundTexture
                );
            }

            GUIStyle style = selected ? _tabSelectedStyle : _tabNormalStyle;
            style.normal.textColor = selected
                ? UIThemeStyleRender.TextHeader
                : UIThemeStyleRender.TextMuted;

            GUI.Label(
                new Rect(
                    rect.x + 27f,
                    rect.y,
                    rect.width - 35f,
                    rect.height
                ),
                label ?? string.Empty,
                style
            );

            if (
                Event.current.type ==
                EventType.MouseUp &&
                hover
            )
            {
                Event.current.Use();
                return true;
            }

            return false;
        }

        public static void DrawDivider(
            float padding = 8f)
        {
            EnsureInitialized();

            GUILayout.Space(5f);

            Rect rect =
                GUILayoutUtility.GetRect(
                    1f,
                    1f,
                    GUILayout.ExpandWidth(true)
                );

            GUI.DrawTexture(
                new Rect(
                    rect.x + padding,
                    rect.y,
                    Mathf.Max(
                        0f,
                        rect.width -
                        padding * 2f
                    ),
                    1f
                ),
                _lineTexture
            );

            GUILayout.Space(3f);
        }

        private static Texture2D[] _iconTextures;

        public static void DrawIcon(
            Rect rect,
            Icon icon,
            Color color)
        {
            if (Event.current != null && Event.current.type != EventType.Repaint)
                return;

            int kind;
            switch (icon)
            {
                case Icon.Self: kind = InsightwareIconFactory.KindSelf; break;
                case Icon.Lobby: kind = InsightwareIconFactory.KindPlayers; break;
                case Icon.Visuals: kind = InsightwareIconFactory.KindVisual; break;
                case Icon.World: kind = InsightwareIconFactory.KindWorld; break;
                case Icon.Tools: kind = InsightwareIconFactory.KindTools; break;
                case Icon.Search: kind = InsightwareIconFactory.KindSearch; break;
                default: kind = InsightwareIconFactory.KindMisc; break;
            }

            int textureCount = InsightwareIconFactory.KindSearch + 1;
            if (_iconTextures == null || _iconTextures.Length < textureCount)
                Array.Resize(ref _iconTextures, textureCount);

            if (kind < 0 || kind >= _iconTextures.Length)
                kind = InsightwareIconFactory.KindMisc;

            if (_iconTextures[kind] == null)
                _iconTextures[kind] = InsightwareIconFactory.Create(kind, 64);

            Color previous = GUI.color;
            GUI.color = new Color(color.r, color.g, color.b, color.a * previous.a);
            GUI.DrawTexture(rect, _iconTextures[kind], ScaleMode.ScaleToFit, true);
            GUI.color = previous;
        }

        public static void ClearCache()
        {
            if (_iconTextures != null)
            {
                for (int i = 0; i < _iconTextures.Length; i++)
                {
                    UIThemeStyleRender.DestroyTextureSafely(_iconTextures[i]);
                }
                _iconTextures = null;
            }
            UIThemeStyleRender.DestroyTextureSafely(_backgroundTexture);
            UIThemeStyleRender.DestroyTextureSafely(_activeTexture);
            UIThemeStyleRender.DestroyTextureSafely(_lineTexture);
            _backgroundTexture = null;
            _activeTexture = null;
            _lineTexture = null;
            _categoryNormalStyle = null;
            _categoryExpandedStyle = null;
            _tabNormalStyle = null;
            _tabSelectedStyle = null;
        }
    }

    // ========================================================================
    // ICON FACTORY - detailed anti-aliased vector icons (SDF rasterizer)
    // Design grid 24x24, stroke 1.85, duotone (stroke + soft fill).
    // ========================================================================

    public static class InsightwareIconFactory
    {
        public const int KindSelf = 0;
        public const int KindPlayers = 1;
        public const int KindVisual = 2;
        public const int KindWorld = 3;
        public const int KindMisc = 4;
        public const int KindTools = 5;

        private const float W = 1.85f;
        private const float FillAlpha = 0.17f;

        public static Texture2D Create(int kind, int size)
        {
            size = Mathf.Clamp(size, 16, 256);
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, true);
            tex.filterMode = FilterMode.Trilinear;
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.anisoLevel = 1;

            float s = size / 24f;
            Color32[] pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                int row = size - 1 - y; // GUI space is top-down, texture space is bottom-up
                for (int x = 0; x < size; x++)
                {
                    Vector2 p = new Vector2((x + 0.5f) / s, (y + 0.5f) / s);
                    float stroke;
                    float fill;
                    Evaluate(kind, p, out stroke, out fill);
                    float a = Mathf.Max(Coverage(stroke * s), Coverage(fill * s) * FillAlpha);
                    pixels[row * size + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(Mathf.Clamp01(a) * 255f));
                }
            }
            tex.SetPixels32(pixels);
            tex.Apply(true, true);
            return tex;
        }

        private static float Coverage(float distancePx)
        {
            return Mathf.Clamp01(0.5f - distancePx);
        }

        // ---------------- primitives (signed distance, negative = inside) ----

        private static float Circle(Vector2 p, float cx, float cy, float r)
        {
            return (p - new Vector2(cx, cy)).magnitude - r;
        }

        private static float Ring(Vector2 p, float cx, float cy, float r, float w)
        {
            return Mathf.Abs(Circle(p, cx, cy, r)) - w * 0.5f;
        }

        private static float Segment(Vector2 p, float ax, float ay, float bx, float by)
        {
            Vector2 a = new Vector2(ax, ay);
            Vector2 ba = new Vector2(bx, by) - a;
            Vector2 pa = p - a;
            float h = Mathf.Clamp01(Vector2.Dot(pa, ba) / Mathf.Max(0.0001f, Vector2.Dot(ba, ba)));
            return (pa - ba * h).magnitude;
        }

        private static float Line(Vector2 p, float ax, float ay, float bx, float by, float w)
        {
            return Segment(p, ax, ay, bx, by) - w * 0.5f;
        }

        private static float Box(Vector2 p, float cx, float cy, float hx, float hy, float radius)
        {
            float qx = Mathf.Abs(p.x - cx) - hx + radius;
            float qy = Mathf.Abs(p.y - cy) - hy + radius;
            float outside = new Vector2(Mathf.Max(qx, 0f), Mathf.Max(qy, 0f)).magnitude;
            return outside + Mathf.Min(Mathf.Max(qx, qy), 0f) - radius;
        }

        private static float Ellipse(Vector2 p, float cx, float cy, float rx, float ry)
        {
            float k = new Vector2((p.x - cx) / rx, (p.y - cy) / ry).magnitude;
            return (k - 1f) * Mathf.Min(rx, ry);
        }

        private static Vector2 Rotate(Vector2 p, Vector2 c, float radians)
        {
            float cs = Mathf.Cos(radians);
            float sn = Mathf.Sin(radians);
            Vector2 d = p - c;
            return c + new Vector2(d.x * cs - d.y * sn, d.x * sn + d.y * cs);
        }

        private static float Outline(float d, float w)
        {
            return Mathf.Abs(d) - w * 0.5f;
        }

        private static float Sub(float a, float b)
        {
            return Mathf.Max(a, -b);
        }
        public const int KindSearch = 6;
        // ---------------- icon definitions ----------------------------------

        private static void Evaluate(int kind, Vector2 p, out float stroke, out float fill)
        {
            switch (kind)
            {
                case KindSelf:
                    {
                        // User with verified badge.
                        float headFill = Circle(p, 12f, 7.4f, 3.7f);
                        float bodyFill = Mathf.Max(Box(p, 12f, 20.6f, 6.6f, 5f, 4.2f), p.y - 20.7f);
                        float user = Mathf.Min(Outline(headFill, W), Mathf.Max(Outline(Box(p, 12f, 20.6f, 6.6f, 5f, 4.2f), W), p.y - 20.7f));
                        float badgeCut = Circle(p, 18.3f, 18.3f, 4.5f);
                        user = Sub(user, badgeCut);
                        float check = Mathf.Min(
                            Line(p, 16.7f, 18.4f, 17.8f, 19.5f, 1.25f),
                            Line(p, 17.8f, 19.5f, 20.0f, 17.2f, 1.25f));
                        float badge = Sub(Circle(p, 18.3f, 18.3f, 3.5f), check);
                        stroke = Mathf.Min(user, badge);
                        fill = Sub(Mathf.Min(headFill, bodyFill), badgeCut);
                        return;
                    }
                case KindPlayers:
                    {
                        // Group: front user + partially hidden back user.
                        float headFill = Circle(p, 9f, 7.4f, 3.7f);
                        float bodyBox = Box(p, 9f, 20.6f, 6.4f, 5f, 4.2f);
                        float front = Mathf.Min(Outline(headFill, W), Mathf.Max(Outline(bodyBox, W), p.y - 20.7f));
                        float backHead = Mathf.Max(Ring(p, 16f, 7.4f, 3.7f, W), 16.9f - p.x);
                        float backBody = Mathf.Max(Mathf.Max(Outline(Box(p, 17.2f, 20.6f, 4.9f, 5f, 4f), W), p.y - 20.7f), 18.4f - p.x);
                        stroke = Mathf.Min(front, Mathf.Min(backHead, backBody));
                        fill = Mathf.Min(headFill, Mathf.Max(bodyBox, p.y - 20.7f));
                        return;
                    }
                case KindVisual:
                    {
                        // Scan frame + eye with iris highlight (ESP).
                        float frame = Outline(Box(p, 12f, 12f, 9f, 9f, 2.6f), W);
                        float cornerMask = Mathf.Max(5.2f - Mathf.Abs(p.x - 12f), 5.2f - Mathf.Abs(p.y - 12f));
                        float brackets = Mathf.Max(frame, cornerMask);
                        float lens = Mathf.Max(Circle(p, 12f, 15.4f, 6.9f), Circle(p, 12f, 8.6f, 6.9f));
                        float eye = Outline(lens, W);
                        float pupil = Sub(Circle(p, 12f, 12f, 2.3f), Circle(p, 12.9f, 11.1f, 0.85f));
                        stroke = Mathf.Min(brackets, Mathf.Min(eye, pupil));
                        fill = lens;
                        return;
                    }
                case KindWorld:
                    {
                        // Globe with meridian and latitude lines.
                        float globe = Circle(p, 12f, 12f, 9.3f);
                        float d = Outline(globe, W);
                        d = Mathf.Min(d, Mathf.Max(Outline(Ellipse(p, 12f, 12f, 3.9f, 9.3f), W * 0.9f), globe));
                        d = Mathf.Min(d, Line(p, 2.9f, 12f, 21.1f, 12f, W * 0.9f));
                        d = Mathf.Min(d, Line(p, 4.8f, 7.3f, 19.2f, 7.3f, W * 0.75f));
                        d = Mathf.Min(d, Line(p, 4.8f, 16.7f, 19.2f, 16.7f, W * 0.75f));
                        stroke = d;
                        fill = globe;
                        return;
                    }
                case KindTools:
                    {
                        // Open-end wrench with hanging hole.
                        float shape = Mathf.Min(
                            Segment(p, 5.2f, 18.8f, 13.2f, 10.8f) - 2.0f,
                            Circle(p, 15.6f, 8.4f, 4.9f));
                        shape = Sub(shape, Segment(p, 15.6f, 8.4f, 21.5f, 2.5f) - 1.7f);
                        shape = Sub(shape, Circle(p, 6.3f, 17.7f, 0.8f));
                        stroke = Outline(shape, W);
                        fill = shape;
                        return;
                    }
                case KindSearch:
                    {
                        // Search icon: lens + handle
                        float lensFill = Circle(p, 10.5f, 10.5f, 6.2f);
                        stroke = Mathf.Min(Outline(lensFill, W), Line(p, 15.2f, 15.2f, 20.2f, 20.2f, W * 1.25f));
                        fill = lensFill;
                        return;
                    }
                default:
                    {
                        // Settings gear: 8 rounded teeth + hub.
                        Vector2 c = new Vector2(12f, 12f);
                        float gear = Circle(p, 12f, 12f, 6.4f);
                        for (int i = 0; i < 8; i++)
                        {
                            float ang = i * Mathf.PI * 0.25f;
                            Vector2 tc = c + new Vector2(Mathf.Cos(ang), Mathf.Sin(ang)) * 8.0f;
                            Vector2 q = Rotate(p, tc, -ang);
                            gear = Mathf.Min(gear, Box(q, tc.x, tc.y, 1.7f, 1.5f, 0.6f));
                        }
                        float hub = Circle(p, 12f, 12f, 2.6f);
                        stroke = Mathf.Min(Outline(gear, W), Outline(hub, W));
                        fill = Sub(gear, hub);
                        return;
                    }
            }
        }
    }

    // ========================================================================
    // ESP STYLE
    // ========================================================================

    public static class ESPStyleRender
    {
        // Reused GUIContent for DrawLabel's measurement + draw. CalcSize and GUI.Label
        // read the text immediately, so a single shared instance removes the per-label
        // allocation from the ESP label draw path.
        private static readonly GUIContent s_calcContent = new GUIContent();

        public static int FontSize = 12;

        public static FontStyle FontStyle =
            FontStyle.Bold;

        public static TextAnchor TextAlignment =
            TextAnchor.MiddleCenter;

        public static float BackgroundAlpha =
            0.72f;

        public static float DotSize =
            5f;

        public static float LineThickness =
            1.25f;

        public static float LineAlpha =
            0.42f;

        public static Color Accent =
            new Color(
                0.20f,
                0.68f,
                1.00f,
                1f
            );

        public static Color Panel =
            new Color(
                0.035f,
                0.045f,
                0.060f,
                1f
            );

        public static Color Text =
            new Color(
                0.93f,
                0.97f,
                1.00f,
                1f
            );

        public static Color PlayerColor =
            new Color(
                0.28f,
                0.72f,
                1f,
                1f
            );

        public static Color MonsterColor =
            new Color(
                1f,
                0.32f,
                0.28f,
                1f
            );

        public static Color ItemColor =
            new Color(
                1f,
                0.78f,
                0.20f,
                1f
            );

        public static Color TriggerColor =
            new Color(
                0.25f,
                0.86f,
                0.82f,
                1f
            );

        public static Color AggroColor =
            new Color(
                1f,
                0.50f,
                0f,
                1f
            );

        public static Color FlashlightColor =
            new Color(
                1f,
                0.90f,
                0.47f,
                1f
            );

        public static Color DefibColor =
            new Color(
                0.32f,
                0.95f,
                0.55f,
                1f
            );

        public static Color ShockStickColor =
            new Color(
                1f,
                0.58f,
                0.20f,
                1f
            );

        public static Color VideoCameraColor =
            new Color(
                0.35f,
                0.63f,
                1f,
                1f
            );

        public static Color RescueHookColor =
            new Color(
                0.35f,
                0.63f,
                1f,
                1f
            );

        private static GUIStyle _labelStyle;
        private static Texture2D _bgTexture;

        private static int _cachedFontSize = -1;

        private static FontStyle _cachedFontStyle;
        private static TextAnchor _cachedAlignment;

        public static void Init()
        {
            EnsureResources();
            RefreshStyleIfNeeded();
        }

        public static GUIStyle GetLabelStyle()
        {
            Init();
            return _labelStyle;
        }

        public static Texture2D GetBackgroundTexture()
        {
            Init();
            return _bgTexture;
        }

        public static void SetFontSize(
            int size)
        {
            FontSize =
                Mathf.Clamp(
                    size,
                    8,
                    32
                );

            RefreshStyleIfNeeded(true);
        }

        public static void DrawLabel(
            Vector2 screenPos,
            string text,
            Color color,
            bool withBackground = true)
        {
            if (string.IsNullOrEmpty(text))
                return;

            Init();

            Color previous =
                GUI.color;

            try
            {
                s_calcContent.text = text;

                Vector2 size =
                    _labelStyle.CalcSize(
                        s_calcContent
                    );

                size.x += 10f;

                size.y =
                    Mathf.Max(
                        size.y + 3f,
                        FontSize + 5f
                    );

                Rect rect =
                    new Rect(
                        screenPos.x -
                        size.x * 0.5f,

                        screenPos.y -
                        size.y * 0.5f,

                        size.x,
                        size.y
                    );

                if (withBackground)
                {
                    GUI.color =
                        new Color(
                            Panel.r,
                            Panel.g,
                            Panel.b,
                            BackgroundAlpha
                        );

                    GUI.DrawTexture(
                        rect,
                        _bgTexture,
                        ScaleMode.StretchToFill,
                        true
                    );
                }

                _labelStyle.normal.textColor =
                    color;

                GUI.color =
                    color;

                GUI.Label(
                    rect,
                    s_calcContent,
                    _labelStyle
                );
            }
            finally
            {
                GUI.color =
                    previous;
            }
        }

        public static void DrawDot(
            Vector2 screenPos,
            Color color)
        {
            Init();

            Color previous =
                GUI.color;

            GUI.color =
                color;

            float size =
                Mathf.Max(
                    1f,
                    DotSize
                );

            GUI.DrawTexture(
                new Rect(
                    screenPos.x -
                    size * 0.5f,

                    screenPos.y -
                    size * 0.5f,

                    size,
                    size
                ),
                _bgTexture,
                ScaleMode.StretchToFill
            );

            GUI.color =
                previous;
        }

        public static void DrawConnectionLine(
            Vector2 dotPos,
            Vector2 textPos,
            Color color)
        {
            Init();

            Vector2 delta =
                textPos - dotPos;

            float length =
                delta.magnitude;

            if (length < 0.5f)
                return;

            Color previousColor =
                GUI.color;

            Matrix4x4 previousMatrix =
                GUI.matrix;

            GUI.color =
                new Color(
                    color.r,
                    color.g,
                    color.b,
                    color.a *
                    LineAlpha
                );

            float angle =
                Mathf.Atan2(
                    delta.y,
                    delta.x
                ) *
                Mathf.Rad2Deg;

            GUIUtility.RotateAroundPivot(
                angle,
                dotPos
            );

            GUI.DrawTexture(
                new Rect(
                    dotPos.x,
                    dotPos.y -
                    LineThickness * 0.5f,
                    length,
                    LineThickness
                ),
                _bgTexture,
                ScaleMode.StretchToFill
            );

            GUI.matrix =
                previousMatrix;

            GUI.color =
                previousColor;
        }

        public static void DrawStyled(
            Vector2 screenPos,
            string text,
            Color color)
        {
            DrawDot(
                screenPos,
                color
            );

            if (
                string.IsNullOrEmpty(
                    text
                )
            )
            {
                return;
            }

            Vector2 textPos =
                new Vector2(
                    screenPos.x,
                    screenPos.y -
                    Mathf.Max(
                        10f,
                        FontSize + 2f
                    )
                );

            DrawConnectionLine(
                screenPos,
                textPos,
                color
            );

            DrawLabel(
                textPos,
                text,
                color
            );
        }

        public static void DrawBox(
            Rect rect,
            Color color,
            float thickness = 1.5f)
        {
            Init();

            Color old =
                GUI.color;

            GUI.color =
                color;

            GUI.DrawTexture(
                new Rect(
                    rect.x,
                    rect.y,
                    rect.width,
                    thickness
                ),
                _bgTexture
            );

            GUI.DrawTexture(
                new Rect(
                    rect.x,
                    rect.y +
                    rect.height -
                    thickness,
                    rect.width,
                    thickness
                ),
                _bgTexture
            );

            GUI.DrawTexture(
                new Rect(
                    rect.x,
                    rect.y,
                    thickness,
                    rect.height
                ),
                _bgTexture
            );

            GUI.DrawTexture(
                new Rect(
                    rect.x +
                    rect.width -
                    thickness,
                    rect.y,
                    thickness,
                    rect.height
                ),
                _bgTexture
            );

            GUI.color =
                old;
        }

        public static void DrawCornerBox(
            Rect rect,
            Color color,
            float thickness = 2f,
            float length = 10f)
        {
            Init();

            Color old =
                GUI.color;

            GUI.color =
                color;

            GUI.DrawTexture(
                new Rect(
                    rect.x,
                    rect.y,
                    length,
                    thickness
                ),
                _bgTexture
            );

            GUI.DrawTexture(
                new Rect(
                    rect.x,
                    rect.y,
                    thickness,
                    length
                ),
                _bgTexture
            );

            GUI.DrawTexture(
                new Rect(
                    rect.x +
                    rect.width -
                    length,
                    rect.y,
                    length,
                    thickness
                ),
                _bgTexture
            );

            GUI.DrawTexture(
                new Rect(
                    rect.x +
                    rect.width -
                    thickness,
                    rect.y,
                    thickness,
                    length
                ),
                _bgTexture
            );

            GUI.DrawTexture(
                new Rect(
                    rect.x,
                    rect.y +
                    rect.height -
                    thickness,
                    length,
                    thickness
                ),
                _bgTexture
            );

            GUI.DrawTexture(
                new Rect(
                    rect.x,
                    rect.y +
                    rect.height -
                    length,
                    thickness,
                    length
                ),
                _bgTexture
            );

            GUI.DrawTexture(
                new Rect(
                    rect.x +
                    rect.width -
                    length,
                    rect.y +
                    rect.height -
                    thickness,
                    length,
                    thickness
                ),
                _bgTexture
            );

            GUI.DrawTexture(
                new Rect(
                    rect.x +
                    rect.width -
                    thickness,
                    rect.y +
                    rect.height -
                    length,
                    thickness,
                    length
                ),
                _bgTexture
            );

            GUI.color =
                old;
        }

        public static void DrawTracer(
            Camera camera,
            Vector3 worldPos,
            Color color,
            float thickness = 1f,
            float bottomOffset = 6f)
        {
            Init();

            if (camera == null)
                return;

            Vector3 screenPos =
                camera.WorldToScreenPoint(
                    worldPos
                );

            if (screenPos.z <= 0f)
                return;

            Vector2 screenCenter =
                new Vector2(
                    Screen.width / 2f,
                    Screen.height -
                    bottomOffset
                );

            Vector2 targetPos =
                new Vector2(
                    screenPos.x,
                    Screen.height -
                    screenPos.y
                );

            Color oldColor =
                GUI.color;

            GUI.color =
                color;

            float length =
                Vector2.Distance(
                    screenCenter,
                    targetPos
                );

            float angle =
                Mathf.Atan2(
                    targetPos.y -
                    screenCenter.y,
                    targetPos.x -
                    screenCenter.x
                ) *
                Mathf.Rad2Deg;

            Matrix4x4 oldMatrix =
                GUI.matrix;

            GUIUtility.RotateAroundPivot(
                angle,
                screenCenter
            );

            GUI.DrawTexture(
                new Rect(
                    screenCenter.x,
                    screenCenter.y,
                    length,
                    thickness
                ),
                _bgTexture
            );

            GUI.matrix =
                oldMatrix;

            GUI.color =
                oldColor;
        }

        public static Vector2 WorldToGUI(
            Camera camera,
            Vector3 worldPos)
        {
            if (camera == null)
            {
                return new Vector2(
                    -10000f,
                    -10000f
                );
            }

            Vector3 screen =
                camera.WorldToScreenPoint(
                    worldPos
                );

            if (screen.z <= 0.01f)
            {
                return new Vector2(
                    -10000f,
                    -10000f
                );
            }

            return new Vector2(
                screen.x,
                Screen.height -
                screen.y
            );
        }

        public static void DrawWorldMarker(
            Camera camera,
            Vector3 worldPos,
            Color color,
            string label = null)
        {
            Vector2 gui =
                WorldToGUI(
                    camera,
                    worldPos
                );

            if (gui.x < -9999f)
                return;

            DrawStyled(
                gui,
                label,
                color
            );
        }

        public static void ClearCache()
        {
            // _bgTexture is Texture2D.whiteTexture (Unity-owned), never destroy it.
            _labelStyle = null;
            _bgTexture = null;
            _cachedFontSize = -1;
            _cachedFontStyle = FontStyle;
            _cachedAlignment = TextAlignment;
        }

        private static void EnsureResources()
        {
            if (_bgTexture == null)
                _bgTexture =
                    Texture2D.whiteTexture;
        }

        private static void RefreshStyleIfNeeded(
            bool force = false)
        {
            if (
                !force &&
                _labelStyle != null &&
                _cachedFontSize ==
                    FontSize &&
                _cachedFontStyle ==
                    FontStyle &&
                _cachedAlignment ==
                    TextAlignment
            )
            {
                return;
            }

            _labelStyle =
                new GUIStyle(
                    GUI.skin.label
                )
                {
                    fontSize =
                        FontSize,

                    fontStyle =
                        FontStyle,

                    alignment =
                        TextAlignment,

                    richText = false,

                    wordWrap = false,

                    clipping =
                        TextClipping.Overflow,

                    padding =
                        new RectOffset(
                            2,
                            2,
                            1,
                            1
                        ),

                    margin =
                        new RectOffset(
                            0,
                            0,
                            0,
                            0
                        )
                };

            _cachedFontSize =
                FontSize;

            _cachedFontStyle =
                FontStyle;

            _cachedAlignment =
                TextAlignment;
        }
    }
}