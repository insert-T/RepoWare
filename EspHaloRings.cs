// EspHaloRings.cs  —  partial class extension for MainController
//
// Единая система 3D-рингов ESP в дизайне «Нимб»:
//
//   * Настоящий 3D: мировая окружность, лежащая на земле; каждый сегмент
//     проецируется через игровую камеру с отсечением по ближней плоскости —
//     эллипс, толщина и положение честно следуют за сценой, а не являются
//     плоской экранной наклейкой.
//   * Профиль «Нимб»: яркое тонкое ядро + плавное затухание наружу
//     (несколько вложенных лент с убывающей альфой). Статично, без бегущих
//     бликов — не мешает глазам и не создаёт кашу.
//   * Цвета холодные, приглушённые: монстр — красный, предмет — жёлтый,
//     игрок — серо-голубой (мёртвый игрок — серый).
//
// Ринги монстров, предметов и игроков рисуются через один GL-проход на кадр
// (FlushEspRingRequests). GL-пайплайн — проверенный конвейер WorldVisuals
// (VisualSegmentW / VisualDepth / VisualRefreshProjection), тот же, что у
// колец ценностей.
//
// ВАЖНО про баг «ринг не рисуется»: VisualDepth читает матрицу visualVP,
// которая обновляется только внутри world-визуального прохода. Если ни одна
// world-фича не включена, матрица остаётся нулевой, глубина получается 0,
// и запросы рингов никогда не создавались. EnsureEspRingProjection решает
// это: проекция обновляется перед любым чтением VisualDepth.

using System.Collections.Generic;
using UnityEngine;

namespace RepoInsighware
{
    public partial class MainController
    {
        // ============================================================
        // ПАЛИТРА (холодные приглушённые тона)
        // ============================================================

        // Монстр: холодный красный (малиновый уклон, без оранжевого).
        private static readonly Color EspMonsterRingColor = new Color(0.80f, 0.21f, 0.24f, 1f);
        // Предмет: холодный приглушённый жёлтый.
        private static readonly Color EspItemRingColor = new Color(0.80f, 0.74f, 0.32f, 1f);
        // Игрок: серо-голубой; мёртвый — нейтральный серый.
        private static readonly Color EspPlayerRingColor = new Color(0.55f, 0.65f, 0.78f, 1f);
        private static readonly Color EspPlayerRingDeadColor = new Color(0.50f, 0.54f, 0.60f, 1f);

        // Радиус ринга игрока ограничен по дистанции, чтобы кольца по всей
        // карте не превращались в кашу.
        private const float EspPlayerRingMaxDistance = 60f;

        // ============================================================
        // ОЧЕРЕДЬ И GL-ПРОХОД (один на кадр для всех рингов)
        // ============================================================

        // Один запрос на ринг. Все ринги кадра уходят в один GL-проход.
        private struct Esp3DRingRequest
        {
            public Vector3 Center;
            public float Radius;
            public Color Color;      // холодный приглушённый цвет типа
            public float Alpha;      // общий множитель (дистанция, размер)
        }

        private readonly List<Esp3DRingRequest> espRingRequests = new List<Esp3DRingRequest>(64);

        // VisualDepth / VisualSegmentW читают матрицу visualVP. Обновляем её
        // ЗДЕСЬ, до любого чтения глубины, иначе при выключенных world-фичах
        // она остаётся нулевой и ринги не рисуются вовсе.
        private void EnsureEspRingProjection(Camera cam)
        {
            if (visualFrameCam != cam || !Mathf.Approximately(visualFrameTime, Time.unscaledTime))
                VisualRefreshProjection(cam);
        }

        private void FlushEspRingRequests(Camera cam)
        {
            if (espRingRequests.Count == 0)
                return;

            if (!BeginEspRingGlPass(cam))
            {
                espRingRequests.Clear();
                return;
            }

            try
            {
                GL.Begin(GL.QUADS);
                try
                {
                    for (int i = 0; i < espRingRequests.Count; i++)
                    {
                        Esp3DRingRequest r = espRingRequests[i];
                        DrawEspHalo3D(r.Center, r.Radius, r.Color, r.Alpha);
                    }
                }
                finally
                {
                    GL.End();
                }
            }
            finally
            {
                EndEspRingGlPass();
                espRingRequests.Clear();
            }
        }

        // Открывает общий GL-проход world-визуалов. False — пайплайн
        // недоступен, тогда ничего не рисуем.
        private bool BeginEspRingGlPass(Camera cam)
        {
            if (cam == null || cam.orthographic)
                return false;
            if (!VisualEnsureLineMaterial())
                return false;

            EnsureEspRingProjection(cam);

            visualLineMaterial.SetPass(0);
            GL.PushMatrix();
            // Same GUI-space pixel matrix as the world visuals (see
            // DrawVisualWorldOverlay): (0,0) at the top-left, y growing down -
            // the space the 2D ESP labels draw in.
            GL.LoadPixelMatrix(0f, Screen.width, Screen.height, 0f);
            return true;
        }

        private static void EndEspRingGlPass()
        {
            GL.PopMatrix();
        }

        // ============================================================
        // НИМБ (настоящий 3D)
        // ============================================================

        // Мировая окружность на земле с профилем «нимб»: яркое тонкое ядро
        // и плавное затухание наружу. 4 вложенные ленты с убывающей альфой
        // дают мягкое гало без резких краёв. Без анимации — дизайн статичный.
        // Вызывать внутри GL.Begin(GL.QUADS) — см. FlushEspRingRequests.
        private void DrawEspHalo3D(Vector3 center, float radius, Color color, float alpha)
        {
            if (alpha <= 0.004f || radius < 0.03f)
                return;

            // (полуширина ленты в метрах, мин px, макс px, доля альфы)
            // от яркого ядра наружу — гаснет почти до нуля.
            DrawEspHaloLayer(center, radius, color, alpha * 0.60f, 0.014f, 1.2f, 2.4f);
            DrawEspHaloLayer(center, radius, color, alpha * 0.20f, 0.032f, 2.0f, 4.8f);
            DrawEspHaloLayer(center, radius, color, alpha * 0.09f, 0.055f, 3.0f, 7.5f);
            DrawEspHaloLayer(center, radius, color, alpha * 0.035f, 0.090f, 4.0f, 10.5f);
        }

        // Одна лента нимба: та же мировая окружность, спроецированная через
        // камеру (перспективно корректно, с отсечением по ближней плоскости).
        private void DrawEspHaloLayer(
            Vector3 center, float radius, Color color, float alpha,
            float halfMeters, float minPx, float maxPx)
        {
            if (alpha <= 0.004f)
                return;

            Color c = new Color(color.r, color.g, color.b, Mathf.Clamp01(color.a * alpha));

            // Сегментов больше у крупных колец, меньше у мелких.
            int segments = Mathf.Clamp(Mathf.RoundToInt(radius * 16f), 24, 48);

            Vector3 prev = center + new Vector3(radius, 0f, 0f);
            for (int s = 1; s <= segments; s++)
            {
                float angle = (s / (float)segments) * Mathf.PI * 2f;
                Vector3 next = center + new Vector3(
                    Mathf.Cos(angle) * radius, 0f, Mathf.Sin(angle) * radius);
                VisualSegmentW(prev, next, halfMeters, minPx, maxPx, c, c);
                prev = next;
            }
        }

        // ============================================================
        // RINGS ДЛЯ ИГРОКОВ (новая функция)
        // ============================================================

        // 3D-нимб под каждым игроком (кроме локального): серо-голубой у живых,
        // серый у мёртвых. Живёт отдельно от боксов и меток, рисуется после
        // DrawPlayerEspOverlay из общего прохода OnGUI.
        private void DrawPlayerEspRingOverlay()
        {
            if (!EspShouldDraw())
                return;

            Camera cam = GetEspCamera();
            if (cam == null || !cam.isActiveAndEnabled || cam.orthographic)
                return;

            try
            {
                // До любого VisualDepth — иначе проекция нулевая и ринги
                // не создаются (см. комментарий в шапке файла).
                EnsureEspRingProjection(cam);

                if (playerEntries.Count == 0)
                    RefreshPlayers();

                PlayerAvatar local = localPlayer != null ? localPlayer : PlayerAvatar.instance;
                Vector3 playerPosition = local != null
                    ? local.transform.position
                    : cam.transform.position;

                espRingRequests.Clear();

                for (int i = 0; i < playerEntries.Count; i++)
                {
                    PlayerAvatar player = playerEntries[i];
                    if (player == null || player == local || !player.gameObject.activeInHierarchy)
                        continue;

                    Transform body = GetPlayerEspBody(player);
                    if (body == null)
                        continue;

                    int id = player.GetInstanceID();
                    Vector3 feet = FollowEsp(id ^ 0x20000000, body.position);
                    if (VisualDepth(feet) < 0.05f)
                        continue;

                    float distance = Vector3.Distance(playerPosition, feet);
                    if (distance > EspPlayerRingMaxDistance)
                        continue;

                    bool isDead = IsPlayerDeadSet(player);

                    // Радиус — по измеренной ширине тела (как у бокса игрока).
                    float radius = 0.5f;
                    float bottom = 0f;
                    PlayerEspShape shape;
                    if (playerEspShapes.TryGetValue(id, out shape) && shape.Measured)
                    {
                        radius = Mathf.Clamp(shape.Half * 1.25f + 0.08f, 0.3f, 1.2f);
                        bottom = shape.Bottom;
                    }

                    float distAlpha = ApplyEspDistanceFade(Color.white, distance).a;

                    Esp3DRingRequest ring;
                    ring.Center = feet + Vector3.up * (bottom + 0.02f);
                    ring.Radius = radius;
                    ring.Color = isDead ? EspPlayerRingDeadColor : EspPlayerRingColor;
                    ring.Alpha = 0.72f * distAlpha;
                    espRingRequests.Add(ring);
                }

                FlushEspRingRequests(cam);
            }
            catch (System.Exception ex)
            {
                // Один сбойный игрок не должен ронять весь ESP-проход.
                if (!loggedMonsterEspError)
                {
                    loggedMonsterEspError = true;
                    Debug.LogWarning("[RepoInsight] Player ESP ring pass failed: " + ex);
                }
                espRingRequests.Clear();
            }
        }

        // ============================================================
        // 2D-НИМБ ДЛЯ ПРЕВЬЕ ВО ВКЛАДКЕ ESP
        // ============================================================

        // Мягкое гало-кольцо: белая текстура (яркое ядро + плавный спад),
        // окрашивается через GUI.color в цвет нужного ринга. Используется
        // только в превью вкладки — в игре ринги настоящие 3D.
        private static Texture2D espHaloRingTexture;

        private static Texture2D GetEspHaloRingTexture()
        {
            if (espHaloRingTexture != null)
                return espHaloRingTexture;

            const int size = 128;
            Texture2D texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
            float center = (size - 1) * 0.5f;

            const float ringRadius = 0.72f;   // центральная линия кольца
            const float coreWidth = 0.045f;   // полуширина яркого ядра

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = (x - center) / center;
                    float dy = (y - center) / center;
                    float d = Mathf.Sqrt(dx * dx + dy * dy);

                    float u = Mathf.Abs(d - ringRadius);
                    float alpha = Mathf.Exp(-(u * u) / (2f * coreWidth * coreWidth))   // яркое ядро
                                + 0.35f * Mathf.Exp(-u * 9f);                          // мягкое гало

                    texture.SetPixel(x, y, new Color(1f, 1f, 1f, Mathf.Clamp01(alpha)));
                }
            }

            texture.Apply(false);
            texture.filterMode = FilterMode.Bilinear;
            texture.wrapMode = TextureWrapMode.Clamp;
            espHaloRingTexture = texture;
            return texture;
        }

        private static void DrawEspHaloRing2D(Rect rect, Color color)
        {
            if (color.a <= 0.004f || rect.width < 6f || rect.height < 3f)
                return;

            Color previous = GUI.color;
            GUI.color = color;
            Texture2D texture = GetEspHaloRingTexture();
            for (int i = 0, parts = EspMask.Split(rect); i < parts; i++)
            {
                EspMask.Enter(i);
                GUI.DrawTexture(rect, texture, ScaleMode.StretchToFill, true);
                EspMask.Leave();
            }
            GUI.color = previous;
        }
    }
}
