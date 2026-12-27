// EspHaloRings.cs  —  partial class extension for MainController
//
// Единая система 3D-рингов ESP:
//
//   * Настоящий 3D: мировая окружность, лежащая на земле; каждый сегмент
//     проецируется через игровую камеру с отсечением по ближней плоскости —
//     эллипс, толщина и положение честно следуют за сценой, а не являются
//     плоской экранной наклейкой.
//   * M3 — спокойный контур монстра с рассинхронизированной волной дыхания;
//     I2 — тонкий контур предмета с 5% подложкой; P1 — двойной контур игрока.
//   * Цвета холодные, приглушённые: монстр — ледяной синий, предмет — жёлтый,
//     игрок — серо-голубой (мёртвый игрок — серый).
//
// Ринги монстров, предметов и игроков рисуются через общий GL-конвейер
// (FlushEspRingRequests; подложка предмета использует отдельный triangle-pass).
// GL-пайплайн — проверенный конвейер WorldVisuals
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

        // Монстр: холодный аметистово-фиолетовый контур — чётко отличается от ледяного голубого игроков.
        private static readonly Color EspMonsterRingColor = new Color(0.70f, 0.44f, 0.96f, 1f);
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

        // Стиль определяется вызывающей ESP-функцией. Seed нужен только для
        // рассинхронизации дыхания монстров; для остальных стилей он не используется.
        private enum EspRingStyle { MonsterBreath, Item, PlayerDouble }

        // Один запрос на ринг. Контуры уходят в общий GL-проход; мягкая
        // подложка предмета рисуется отдельным triangle-пассом перед ними.
        private struct Esp3DRingRequest
        {
            public Vector3 Center;
            public float Radius;
            public Color Color;      // холодный приглушённый цвет типа
            public float Alpha;      // общий множитель (дистанция, размер)
            public EspRingStyle Style;
            public int Seed;
        }

        private readonly List<Esp3DRingRequest> espRingRequests = new List<Esp3DRingRequest>(64);

        // VisualDepth / VisualSegmentW читают матрицу visualVP. Обновляем её
        // ЗДЕСЬ, до любого чтения глубины, иначе при выключенных world-фичах
        // она остаётся нулевой и ринги не рисуются вовсе.
        private void EnsureEspRingProjection(Camera cam)
        {
            if (visualFrameCam != cam || visualFrameCount != Time.frameCount)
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
                // VisualDiscFill emits triangles. Keep that pass separate from
                // the quad contours instead of submitting triangles to GL.QUADS.
                bool hasItemFill = false;
                for (int i = 0; i < espRingRequests.Count; i++)
                {
                    if (espRingRequests[i].Style == EspRingStyle.Item)
                    {
                        hasItemFill = true;
                        break;
                    }
                }

                if (hasItemFill)
                {
                    GL.Begin(GL.TRIANGLES);
                    try
                    {
                        for (int i = 0; i < espRingRequests.Count; i++)
                        {
                            Esp3DRingRequest r = espRingRequests[i];
                            if (r.Style == EspRingStyle.Item)
                                DrawEspItemFill(r);
                        }
                    }
                    finally
                    {
                        GL.End();
                    }
                }

                GL.Begin(GL.QUADS);
                try
                {
                    for (int i = 0; i < espRingRequests.Count; i++)
                        DrawEspRingLines(espRingRequests[i]);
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
        // РИНГИ (настоящий 3D)
        // ============================================================

        // Все стили рисуются как настоящие мировые окружности на земле.
        // Вызывать внутри GL.Begin(GL.QUADS) — см. FlushEspRingRequests.
        private void DrawEspRingLines(Esp3DRingRequest r)
        {
            if (r.Alpha <= 0.004f || r.Radius < 0.03f)
                return;

            switch (r.Style)
            {
                case EspRingStyle.MonsterBreath:
                    DrawEspMonsterRing(r);
                    break;
                case EspRingStyle.Item:
                    // I2: тонкий контур с альфой 0.7.
                    DrawEspHaloLayer(r.Center, r.Radius, r.Color,
                        r.Alpha * 0.70f, 0.007f, 0.75f, 1.6f);
                    break;
                case EspRingStyle.PlayerDouble:
                    DrawEspPlayerRing(r);
                    break;
            }
        }

        // M3: спокойный контур и одна волна каждые 2 секунды. Волна
        // расширяется до +28% радиуса и растворяется; Seed сдвигает фазу.
        private void DrawEspMonsterRing(Esp3DRingRequest r)
        {
            DrawEspHaloLayer(r.Center, r.Radius, r.Color,
                r.Alpha * 0.72f, 0.008f, 0.8f, 1.8f);

            float offset = Mathf.Repeat((r.Seed & 0x7fffffff) * 0.61803398875f, 2f);
            float phase = Mathf.Repeat(Time.unscaledTime + offset, 2f) * 0.5f;
            float waveRadius = r.Radius * (1f + 0.28f * phase);
            float waveAlpha = r.Alpha * 0.34f * (1f - phase) *
                              Mathf.SmoothStep(0f, 0.12f, phase);
            DrawEspHaloLayer(r.Center, waveRadius, r.Color,
                waveAlpha, 0.006f, 0.7f, 1.5f);
        }

        // I2: едва заметное пятно под предметом, ровно 5% альфы в центре.
        // VisualDiscFill проектирует его в той же мировой плоскости.
        private void DrawEspItemFill(Esp3DRingRequest r)
        {
            if (r.Alpha <= 0.004f || r.Radius < 0.03f)
                return;

            Color center = new Color(
                r.Color.r, r.Color.g, r.Color.b,
                Mathf.Clamp01(r.Color.a * r.Alpha * 0.05f));
            Color rim = new Color(
                r.Color.r, r.Color.g, r.Color.b,
                Mathf.Clamp01(r.Color.a * r.Alpha * 0.012f));
            VisualDiscFill(r.Center, r.Radius * 0.94f, center, rim);
        }

        // P1: второй тонкий контур с внешним эхо ровно на +15% радиуса.
        private void DrawEspPlayerRing(Esp3DRingRequest r)
        {
            DrawEspHaloLayer(r.Center, r.Radius, r.Color,
                r.Alpha * 0.72f, 0.007f, 0.75f, 1.6f);
            DrawEspHaloLayer(r.Center, r.Radius * 1.15f, r.Color,
                r.Alpha * 0.26f, 0.005f, 0.6f, 1.3f);
        }

        // Одна тонкая лента контура: мировая окружность спроецирована через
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

        // Берём игровой Seed, если игра его предоставляет. Иначе стабильный
        // instance id даёт тот же рассинхронизированный эффект между монстрами.
        private static int GetEspMonsterRingSeed(EnemyParent parent, Enemy enemy)
        {
            object value = null;
            if (parent != null)
            {
                value = GetRawMemberValue(parent, typeof(EnemyParent), "Seed");
                if (value == null)
                    value = GetRawMemberValue(parent, typeof(EnemyParent), "seed");
            }

            if (value == null && enemy != null)
            {
                value = GetRawMemberValue(enemy, typeof(Enemy), "Seed");
                if (value == null)
                    value = GetRawMemberValue(enemy, typeof(Enemy), "seed");
            }

            if (value != null)
            {
                try
                {
                    return System.Convert.ToInt32(value);
                }
                catch
                {
                    // Non-numeric seed: fall through to the stable Unity id.
                }
            }

            if (parent != null)
                return parent.GetInstanceID();
            return enemy != null ? enemy.GetInstanceID() : 0;
        }

        // ============================================================
        // RINGS ДЛЯ ИГРОКОВ (новая функция)
        // ============================================================

        // P1: двойной тонкий контур под каждым игроком (кроме локального):
        // серо-голубой у живых, серый у мёртвых. Живёт отдельно от боксов и
        // меток, рисуется после DrawPlayerEspOverlay из общего прохода OnGUI.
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
                    ring.Style = EspRingStyle.PlayerDouble;
                    ring.Seed = 0;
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
