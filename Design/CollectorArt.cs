// CollectorArt.cs
//
// Procedural artwork for the point cards on the Collectors tab.
//
//   * Ring: a thin closed circle, used as the track around the point number and as the
//     full ring of a completed point.
//   * Arc: the part of the ring that is filled by the quota. One texture is re-baked
//     when the visible progress changes; it costs nothing while the value rests.
//   * Bar: a small rounded block, drawn 9-sliced, for the state strip.
//   * Everything is white + alpha and tinted by the caller with GUI.color, so the same
//     textures serve every colour scheme. No external assets, released through Release().

using System;
using UnityEngine;
using Insightware.Styles;

namespace RepoInsighware.Design
{
    internal static class CollectorArt
    {
        internal const int BarCap = 3;

        private const int RingSize = 128;
        private const float RingGrid = 46f;
        private const float RingRadius = 20f;
        private const float RingHalfStroke = 1.5f;
        private const int ArcSteps = 240;

        private static Texture2D ring;
        private static Texture2D arc;
        private static Texture2D bar;
        private static Color32[] arcPixels;
        private static int arcStep = -1;

        // ------------------------------------------------------------------
        // Public API
        // ------------------------------------------------------------------

        internal static Texture2D Ring
        {
            get
            {
                if (ring == null)
                {
                    Color32[] pixels = new Color32[RingSize * RingSize];
                    BakeArc(pixels, 1f);
                    ring = CreateTexture("IW_Collector_Ring", RingSize);
                    ring.SetPixels32(pixels);
                    ring.Apply(true, true);
                }

                return ring;
            }
        }

        /// <summary>
        /// Clockwise arc that starts at 12 o'clock. Returns null for an empty ring and the
        /// closed ring for a full one.
        /// </summary>
        internal static Texture2D Arc(float progress)
        {
            int step = Mathf.RoundToInt(Mathf.Clamp01(progress) * ArcSteps);
            if (step <= 0)
                return null;
            if (step >= ArcSteps)
                return Ring;

            if (arc == null)
            {
                arc = CreateTexture("IW_Collector_Arc", RingSize);
                arcStep = -1;
            }

            if (arcStep != step)
            {
                if (arcPixels == null)
                    arcPixels = new Color32[RingSize * RingSize];

                BakeArc(arcPixels, step / (float)ArcSteps);
                arc.SetPixels32(arcPixels);
                arc.Apply(true, false);
                arcStep = step;
            }

            return arc;
        }

        internal static Texture2D Bar
        {
            get
            {
                if (bar == null)
                    bar = UIThemeStyleRender.CreateRoundedTexture(12, 12, 2, Color.white, Color.white);

                return bar;
            }
        }

        internal static void Release()
        {
            // The bar is drawn through a cached 9-slice style; drop that first.
            UIThemeStyleRender.ForgetNineSliceTexture(bar);
            DestroyTexture(ref bar);
            DestroyTexture(ref ring);
            DestroyTexture(ref arc);
            arcPixels = null;
            arcStep = -1;
        }

        // ------------------------------------------------------------------
        // Baking
        // ------------------------------------------------------------------

        private static Texture2D CreateTexture(string name, int size)
        {
            return new Texture2D(size, size, TextureFormat.RGBA32, true)
            {
                name = name,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 1
            };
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

        // Distance to a round-capped arc, turned into coverage. Pixels away from the
        // circle are skipped before the angle is needed, which keeps a re-bake cheap.
        private static void BakeArc(Color32[] pixels, float progress)
        {
            const float scale = RingSize / RingGrid;
            const float centre = RingGrid * 0.5f;
            const float reach = RingHalfStroke + 1f;

            bool closed = progress >= 1f;
            float sweep = progress * Mathf.PI * 2f;
            float endX = Mathf.Sin(sweep) * RingRadius;
            float endY = -Mathf.Cos(sweep) * RingRadius;

            for (int y = 0; y < RingSize; y++)
            {
                // Texture rows run bottom-up, the ring is described top-down.
                int row = (RingSize - 1 - y) * RingSize;
                float dy = (y + 0.5f) / scale - centre;

                for (int x = 0; x < RingSize; x++)
                {
                    float dx = (x + 0.5f) / scale - centre;
                    float distance = Mathf.Abs(Mathf.Sqrt(dx * dx + dy * dy) - RingRadius);
                    byte alpha = 0;

                    if (distance < reach)
                    {
                        if (!closed)
                        {
                            float angle = Mathf.Atan2(dx, -dy);
                            if (angle < 0f)
                                angle += Mathf.PI * 2f;

                            if (angle > sweep)
                            {
                                float startDistance = Length(dx, dy + RingRadius);
                                float endDistance = Length(dx - endX, dy - endY);
                                distance = Mathf.Min(startDistance, endDistance);
                            }
                        }

                        float coverage = Mathf.Clamp01(0.5f - (distance - RingHalfStroke) * scale);
                        alpha = (byte)Mathf.RoundToInt(coverage * 255f);
                    }

                    pixels[row + x] = new Color32(255, 255, 255, alpha);
                }
            }
        }

        private static float Length(float x, float y)
        {
            return Mathf.Sqrt(x * x + y * y);
        }
    }
}
