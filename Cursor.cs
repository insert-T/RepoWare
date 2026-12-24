// Cursor.cs  -  partial class extension for MainController
//
// Заменяет стандартный системный курсор на кастомный (как в меню)
// Устраняет мерцание, так как игра больше не перехватывает управление курсором.

using System;
using UnityEngine;
using Insightware.Styles;

namespace RepoInsighware
{
    public partial class MainController
    {
        private Texture2D customCursorTexture;

        // Вызывается из EnsureStyles()

        private void EnsureCustomCursor()
        {
            if (customCursorTexture != null)
                return;

            const int width = 24;
            const int height = 28;
            const int samples = 4;

            Vector2[] polygon =
            {
        new Vector2(2f, 27f),
        new Vector2(2f, 5f),
        new Vector2(8f, 11f),
        new Vector2(12f, 1f),
        new Vector2(16f, 3f),
        new Vector2(12f, 13f),
        new Vector2(21f, 13f)
    };

            Color[] pixels = new Color[width * height];

            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    Color pixel = Color.clear;

                    for (int sy = 0; sy < samples; sy++)
                    {
                        for (int sx = 0; sx < samples; sx++)
                        {
                            float px = x + (sx + 0.5f) / samples;
                            float py = y + (sy + 0.5f) / samples;

                            bool inside = CursorPointInside(
                                px, py, polygon
                            );

                            float distance = inside
                                ? 0f
                                : CursorPolygonDistance(px, py, polygon);

                            Color sample;

                            if (inside)
                                sample = new Color(0.97f, 0.98f, 1f, 1f);
                            else if (distance <= 1.1f)
                                sample = new Color(0.035f, 0.04f, 0.05f, 1f);
                            else
                                sample = Color.clear;

                            pixel += sample;
                        }
                    }

                    pixels[y * width + x] =
                        pixel / (samples * samples);
                }
            }

            customCursorTexture = new Texture2D(
                width,
                height,
                TextureFormat.RGBA32,
                false
            );

            customCursorTexture.SetPixels(pixels);
            customCursorTexture.filterMode = FilterMode.Bilinear;
            customCursorTexture.wrapMode = TextureWrapMode.Clamp;
            customCursorTexture.Apply(false, true);
        }

        private static bool CursorPointInside(
            float x,
            float y,
            Vector2[] polygon)
        {
            bool inside = false;

            for (int i = 0, j = polygon.Length - 1;
                 i < polygon.Length;
                 j = i++)
            {
                Vector2 a = polygon[i];
                Vector2 b = polygon[j];

                bool intersect =
                    ((a.y > y) != (b.y > y)) &&
                    (x < (b.x - a.x) * (y - a.y) /
                    (b.y - a.y) + a.x);

                if (intersect)
                    inside = !inside;
            }

            return inside;
        }

        private static float CursorPolygonDistance(
            float x,
            float y,
            Vector2[] polygon)
        {
            Vector2 point = new Vector2(x, y);
            float minDistance = float.MaxValue;

            for (int i = 0; i < polygon.Length; i++)
            {
                Vector2 a = polygon[i];
                Vector2 b = polygon[(i + 1) % polygon.Length];

                Vector2 ab = b - a;

                float length = Vector2.Dot(ab, ab);

                float t = length > 0f
                    ? Mathf.Clamp01(Vector2.Dot(point - a, ab) / length)
                    : 0f;

                Vector2 closest = a + ab * t;

                float distance = Vector2.Distance(point, closest);

                if (distance < minDistance)
                    minDistance = distance;
            }

            return minDistance;
        }

        private void DrawCustomCursor()
        {
            const float cursorWidth = 16f;
            const float cursorHeight = 19f;


            if (!showMenu || customCursorTexture == null)
                return;

            Event e = Event.current;

            if (e == null || e.type != EventType.Repaint)
                return;

            // Остальной код отрисовки оставь прежним.
            if (customCursorTexture == null)
                return;
            Matrix4x4 oldMatrix = GUI.matrix;
            Color oldColor = GUI.color;
            int oldDepth = GUI.depth;

            try
            {
                GUI.matrix = Matrix4x4.identity;
                GUI.color = Color.white;

                // Стрелка рисуется отдельным слоем с меньшей глубиной: IMGUI
                // рисует содержимое GUI.Window (окно меню) поверх обычных
                // контролов той же глубины, поэтому без этого курсор
                // оказывался под меню.
                GUI.depth = -21000;

                Vector2 mouse = e.mousePosition;

                // Кончик стрелки точно совпадает с позицией мыши.
                Rect rect = new Rect(
                    mouse.x - 1.33f,
                    mouse.y - 0.68f,
                    cursorWidth,
                    cursorHeight
                );

                GUI.DrawTexture(
                    rect,
                    customCursorTexture,
                    ScaleMode.StretchToFill,
                    true
                );
            }
            finally
            {
                GUI.matrix = oldMatrix;
                GUI.color = oldColor;
                GUI.depth = oldDepth;
            }
        }



        // Вызывается из CleanupOwnedUiTextures()
        private void ReleaseCustomCursor()
        {
            if (customCursorTexture == null)
                return;

            if (Application.isPlaying)
                UnityEngine.Object.Destroy(customCursorTexture);
            else
                UnityEngine.Object.DestroyImmediate(customCursorTexture);

            customCursorTexture = null;
        }
    }
}