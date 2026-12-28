// Island.cs  -  partial class extension for MainController
//
// A small black pill in the spirit of the iPhone's Dynamic Island.
//
//   compact   the blocks the user picked: goal, cart, timer, nearest monster ...
//   event     grows for a few seconds when something happens, then shrinks back
//   settings  opened with the gear; blocks and events are switched right here
//
// The gear slides out while the menu is open or while the mouse is over the island.
// With the menu open the island and the Session Plaque can be dragged anywhere: they
// snap to the screen edges and centre lines, and their places are kept in the UI config.
//
// Structure: IslandTick() (once per frame) collects data and advances every animation,
// DrawIsland() only draws. The island is its own GUI.Window, so it stays above the menu.
// Toasts are separate and unaffected.

using System;
using System.Collections.Generic;
using System.Globalization;
using Insightware.Styles;
using Photon.Pun;
using RepoInsighware.Design;
using UnityEngine;

namespace RepoInsighware
{
    public partial class MainController
    {
        // ============================================================
        // SETTINGS  (saved in the UI config)
        // ============================================================

        private const int IslandLogo = 0;
        private const int IslandGoal = 1;
        private const int IslandCart = 2;
        private const int IslandTime = 3;
        private const int IslandMonster = 4;
        private const int IslandEnemies = 5;
        private const int IslandHealth = 6;
        private const int IslandFps = 7;
        private const int IslandPing = 8;

        private const int IslandEventMonster = 0;
        private const int IslandEventGoal = 1;
        private const int IslandEventHealth = 2;
        private const int IslandEventKilled = 3;   // a monster was just killed (skull)

        private static readonly string[] IslandEventNames = { "Monsters", "Goal reached", "Low health" };

        private bool islandEnabled = false;   // off by default; enable it from the Island settings
        private int islandBlockMask = 1 << IslandLogo | 1 << IslandGoal | 1 << IslandCart | 1 << IslandTime;
        private int islandEventMask = 1 << IslandEventMonster | 1 << IslandEventGoal | 1 << IslandEventHealth | 1 << IslandEventKilled;

        private readonly OverlayPlacement islandPlace =
            new OverlayPlacement(12f, OverlayPlacement.Middle, OverlayPlacement.Start);
        private readonly OverlayPlacement plaquePlace =
            new OverlayPlacement(16f, OverlayPlacement.Start, OverlayPlacement.End);

        // ============================================================
        // LAYOUT
        // ============================================================

        private const int IslandWindowId = 4713;
        private const float IslandShadow = 5f;          // room for the shadow around the pill
        private const float IslandHeight = 34f;
        private const float IslandPadding = 12f;
        private const float IslandBlockGap = 17f;
        private const float IslandGearSlot = 25f;
        private const float IslandEventHeight = 56f;
        private const float IslandPanelWidth = 336f;
        private const float IslandPanelHeight = 262f;
        private const float IslandMaxRadius = 24f;

        // ============================================================
        // STATE
        // ============================================================

        private sealed class IslandBlock
        {
            public string Name;             // chip caption in the settings
            public string Label;            // small grey caption before the value
            public int Icon = -1;
            public string Text = string.Empty;
            public Color Color = Color.white;
            public bool Available = true;   // false: nothing to show right now, the block folds away
            public float Bar = -1f;         // 0..1 progress, negative = no bar
            public float BarShown;

            public string MeasuredText;
            public bool MeasuredBar;
            public float MeasuredWidth;     // full width of the current content
            public float Width;             // animated width
            public float Shown;             // 0..1
        }

        private sealed class IslandEvent
        {
            public int Kind;
            public int Priority;
            public string Title;
            public string Text;
            public string Value;
            public Color Color;
            public float Duration;
            public Transform Anchor;        // the distance to it is updated live
            public float Remaining;
        }

        private readonly IslandBlock[] islandBlocks =
        {
            new IslandBlock { Name = "Icon" },
            new IslandBlock { Name = "Goal", Icon = NavIcons.Collectors },
            new IslandBlock { Name = "Cart", Icon = NavIcons.Economy },
            new IslandBlock { Name = "Session time" },
            new IslandBlock { Name = "Nearest monster", Icon = NavIcons.Enemies },
            new IslandBlock { Name = "Monster count", Label = "MONSTERS" },
            new IslandBlock { Name = "Health", Label = "HP" },
            new IslandBlock { Name = "FPS", Label = "FPS" },
            new IslandBlock { Name = "Ping", Label = "PING" }
        };

        private readonly List<IslandEvent> islandQueue = new List<IslandEvent>();
        private readonly Dictionary<int, float> islandMonsterAlerts = new Dictionary<int, float>();
        private IslandEvent islandEvent;

        // Per-enemy kill detection: remembers which spawned enemies were alive last
        // frame so a death transition can fire the skull announcement exactly once.
        private static readonly HashSet<int> islandKilledSeen = new HashSet<int>();
        private readonly Dictionary<int, bool> islandEnemyWasAlive = new Dictionary<int, bool>();
        // Reused scratch list for pruning dead enemy slots (avoids a per-frame allocation).
        private readonly List<int> islandDeathPrune = new List<int>();

        private bool islandSettingsOpen;
        private bool islandReady;               // styles exist and the blocks were measured
        private bool islandHover;
        private float islandLeftAt;
        private Rect islandRect;                // pill on the screen
        private Vector2 islandSize = new Vector2(IslandHeight, IslandHeight);
        private Vector2 islandVelocity;
        private float islandVisible;
        private float islandCompactAlpha = 1f;
        private float islandEventAlpha;
        private float islandPanelAlpha;
        private float islandGear;
        private float islandGearAngle;
        private float islandGearHover;
        private float islandLift;
        private float islandEditGlow;
        private float overlayGuideX;
        private float overlayGuideY;

        // Collected data.
        private float islandDataTimer;
        private float islandEnemyTimer;
        private bool islandInLevel;
        private int islandGoalValue;
        private int islandGoalTarget;
        private float islandGoalShown;
        private float islandCartShown;
        private bool islandGoalAnnounced;
        private int islandHealth = -1;
        private bool islandHealthWarned;

        // Resources.
        private const int IslandGearFrames = 8;
        private static readonly Texture2D[] islandGearTextures = new Texture2D[IslandGearFrames];
        private static Texture2D islandDisc;
        private GUIStyle islandValueStyle;
        private GUIStyle islandLabelStyle;
        private GUIStyle islandTitleStyle;
        private GUIStyle islandCenterStyle;
        private GUI.WindowFunction islandWindow;

        // Island colours are derived from the active menu theme (UIThemeStyleRender)
        // so the pill, text and status tints recolour together with the rest of the UI.
        private static int islandThemeVersion = -1;
        private static Color IslandMuted = new Color(0.62f, 0.63f, 0.68f, 1f);
        private static Color IslandGreen = new Color(0.40f, 0.86f, 0.53f, 1f);
        private static Color IslandAmber = new Color(1.00f, 0.74f, 0.30f, 1f);
        private static Color IslandRed = new Color(1.00f, 0.38f, 0.35f, 1f);

        private static void IslandEnsureTheme()
        {
            if (islandThemeVersion == UIThemeStyleRender.ThemeVersion)
                return;
            islandThemeVersion = UIThemeStyleRender.ThemeVersion;

            UIThemeStyleRender.ThemePalette pal = UIThemeStyleRender.Palette;
            IslandMuted = pal.TextMuted;
            // Status tints harmonised with the selected scheme's accent.
            IslandGreen = pal.Accent;
            IslandAmber = Color.Lerp(pal.Accent, new Color(1f, 0.72f, 0.22f), 0.55f);
            IslandRed = new Color(1f, 0.36f, 0.33f);
        }

        private bool IslandActive => islandEnabled && RuntimeLicenseAuthorized;

        // The game locks the cursor while playing; there is nothing to hover with then.
        private bool IslandPointerFree => menuTargetVisible || Cursor.lockState != CursorLockMode.Locked;

        private bool IslandWants(int block)
        {
            return IslandActive && (islandBlockMask & (1 << block)) != 0;
        }

        private bool IslandWantsMonsters()
        {
            return IslandWants(IslandMonster) || IslandWants(IslandEnemies) ||
                   (IslandActive && (islandEventMask & (1 << IslandEventMonster)) != 0);
        }

        // ============================================================
        // TICK  (once per frame from Update)
        // ============================================================

        private void IslandTick(float dt)
        {
            dt = Mathf.Clamp(dt, 0f, 0.05f);

            if (IslandActive)
            {
                islandDataTimer -= dt;
                if (islandDataTimer <= 0f)
                {
                    islandDataTimer = 0.25f;
                    ReadIslandData();
                }

                UpdateIslandValues(dt);
                UpdateIslandEvent(dt);
                UpdateIslandMonsterDeaths();
            }
            else
            {
                islandEvent = null;
                islandQueue.Clear();
            }

            // Hover is only meaningful with a free cursor; settings follow it.
            Vector2 mouse = new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y);
            islandHover = islandVisible > 0.5f && IslandPointerFree && islandRect.Contains(mouse);

            if (islandHover || menuTargetVisible)
                islandLeftAt = Time.unscaledTime;
            if (islandSettingsOpen &&
                (!IslandActive || !IslandPointerFree || Time.unscaledTime - islandLeftAt > 1.2f))
                islandSettingsOpen = false;

            AnimateIsland(dt);

            plaquePlace.Tick(dt, menuTargetVisible, mouse);
            islandPlace.Tick(dt, menuTargetVisible, mouse);
            if (plaquePlace.TakeMoved() | islandPlace.TakeMoved())
                MarkUiCfgDirty();

            islandRect = islandPlace.GetRect(islandSize.x, islandSize.y);

            bool guideX = (islandPlace.Dragging && islandPlace.SnapX == OverlayPlacement.Middle) ||
                          (plaquePlace.Dragging && plaquePlace.SnapX == OverlayPlacement.Middle);
            bool guideY = (islandPlace.Dragging && islandPlace.SnapY == OverlayPlacement.Middle) ||
                          (plaquePlace.Dragging && plaquePlace.SnapY == OverlayPlacement.Middle);
            overlayGuideX = Approach(overlayGuideX, guideX ? 1f : 0f, 16f, dt);
            overlayGuideY = Approach(overlayGuideY, guideY ? 1f : 0f, 16f, dt);
            islandEditGlow = Approach(islandEditGlow, menuTargetVisible ? 1f : 0f, 9f, dt);
        }

        // Frame-rate independent ease towards a target.
        private static float Approach(float value, float target, float speed, float dt)
        {
            float next = Mathf.Lerp(value, target, 1f - Mathf.Exp(-speed * dt));
            return Mathf.Abs(next - target) < 0.002f ? target : next;
        }

        private void AnimateIsland(float dt)
        {
            bool settings = islandSettingsOpen;
            bool showEvent = !settings && islandEvent != null;

            islandVisible = Approach(islandVisible, IslandActive && islandReady ? 1f : 0f, 10f, dt);
            islandGear = Approach(islandGear,
                settings || (IslandPointerFree && (menuTargetVisible || islandHover)) ? 1f : 0f, 12f, dt);
            islandGearAngle = Approach(islandGearAngle, settings ? 1f : 0f, 8f, dt);
            islandLift = Approach(islandLift,
                islandPlace.Dragging ? 1f : (islandHover && !settings ? 0.45f : 0f), 14f, dt);

            // Old content leaves quickly, new content comes in a little later: the two
            // never sit on top of each other while the pill changes its shape.
            float busy = Mathf.Max(islandEventAlpha, islandPanelAlpha);
            islandCompactAlpha = Approach(islandCompactAlpha,
                settings || showEvent || busy > 0.12f ? 0f : 1f, settings || showEvent ? 26f : 12f, dt);
            islandEventAlpha = Approach(islandEventAlpha,
                showEvent && islandCompactAlpha < 0.12f && islandPanelAlpha < 0.12f ? 1f : 0f,
                showEvent ? 11f : 24f, dt);
            islandPanelAlpha = Approach(islandPanelAlpha,
                settings && islandCompactAlpha < 0.12f && islandEventAlpha < 0.12f ? 1f : 0f,
                settings ? 8f : 24f, dt);

            // Blocks fold in and out on their own, the pill follows their total width.
            float content = 0f;
            float before = 0f;
            for (int i = 0; i < islandBlocks.Length; i++)
            {
                IslandBlock block = islandBlocks[i];
                bool on = (islandBlockMask & (1 << i)) != 0 && block.Available;
                block.Shown = Approach(block.Shown, on ? 1f : 0f, 11f, dt);
                block.Width = block.Shown < 0.02f
                    ? block.MeasuredWidth
                    : Approach(block.Width, block.MeasuredWidth, 16f, dt);
                block.BarShown = Approach(block.BarShown, Mathf.Max(0f, block.Bar), 7f, dt);

                float shown = Anim.Smooth01(block.Shown);
                content += shown * (block.Width + IslandBlockGap * Mathf.Min(1f, before));
                before += shown;
            }

            Vector2 target;
            if (!IslandActive)
                target = new Vector2(IslandHeight, IslandHeight);
            else if (settings)
                target = new Vector2(IslandPanelWidth, IslandPanelHeight);
            else if (showEvent)
                target = new Vector2(islandEventWidth + islandGear * IslandGearSlot, IslandEventHeight);
            else
                target = new Vector2(
                    Mathf.Max(IslandHeight + 14f, content + IslandPadding * 2f) + islandGear * IslandGearSlot,
                    IslandHeight);

            if (!settings)
                target += new Vector2(8f, 3f) * islandLift;

            // A slightly under-damped spring gives the soft iPhone-like settle.
            const float stiffness = 330f;
            const float damping = 28f;
            for (float left = dt; left > 0f; left -= 0.008f)
            {
                float step = Mathf.Min(left, 0.008f);
                islandVelocity += ((target - islandSize) * stiffness - islandVelocity * damping) * step;
                islandSize += islandVelocity * step;
            }

            islandSize.x = Mathf.Max(IslandHeight, islandSize.x);
            islandSize.y = Mathf.Max(IslandHeight * 0.8f, islandSize.y);
        }

        // ============================================================
        // DATA
        // ============================================================

        private void ReadIslandData()
        {
            try { islandInLevel = SemiFunc.RunIsLevel(); }
            catch { islandInLevel = false; }

            // The active extraction point, or the number of finished ones between points.
            IslandBlock goal = islandBlocks[IslandGoal];
            RoundDirector director = islandInLevel ? RoundDirector.instance : null;
            bool pointActive = director != null && ReadGame(director, "extractionPointActive", false);
            islandGoalTarget = pointActive ? ReadGame(director, "extractionHaulGoal", 0) : 0;
            islandGoalValue = pointActive
                ? Mathf.Max(0, ReadGame(director, "currentHaul", 0) + ReadGame(director, "extractionPointSurplus", 0))
                : 0;

            if (islandGoalTarget <= 0)
            {
                int points = ReadGame(director, "extractionPoints", 0);
                int done = ReadGame(director, "extractionPointsCompleted", 0);
                goal.Available = points > 0;
                goal.Bar = -1f;
                islandGoalShown = 0f;
                islandGoalTextValue = -1;
                islandGoalAnnounced = false;
                if (points > 0)
                {
                    goal.Text = done + "/" + points + (points == 1 ? " point" : " points");
                    goal.Color = done >= points ? IslandGreen : Color.white;
                }
            }
            else
            {
                goal.Available = true;
                goal.Bar = Mathf.Clamp01(islandGoalValue / (float)islandGoalTarget);
                bool reached = islandGoalValue >= islandGoalTarget;
                goal.Color = reached ? IslandGreen : Color.white;

                if (reached && !islandGoalAnnounced)
                {
                    PushIslandEvent(new IslandEvent
                    {
                        Kind = IslandEventGoal,
                        Priority = 1,
                        Title = "Goal reached",
                        Text = "Quota " + IslandMoney(islandGoalTarget) + " is covered",
                        Value = IslandMoney(islandGoalValue),
                        Color = IslandGreen,
                        Duration = 3.6f
                    });
                }
                // Announced once per point; a value dipping under the goal re-arms it.
                islandGoalAnnounced = reached;
            }

            islandBlocks[IslandCart].Available = islandInLevel && visualizerNearestCartIndex >= 0;

            ReadIslandHealth();
            ReadIslandMonsters();

            IslandBlock fps = islandBlocks[IslandFps];
            fps.Text = Mathf.RoundToInt(statsFpsSmooth).ToString();

            int ping = 0;
            bool online = false;
            try
            {
                online = SemiFunc.IsMultiplayer();
                if (online)
                    ping = PhotonNetwork.GetPing();
            }
            catch { online = false; }
            islandBlocks[IslandPing].Available = online;
            islandBlocks[IslandPing].Text = ping.ToString();
            islandBlocks[IslandPing].Color = ping >= 160 ? IslandRed : ping >= 90 ? IslandAmber : Color.white;
        }

        private void ReadIslandHealth()
        {
            IslandBlock block = islandBlocks[IslandHealth];
            PlayerHealth health = islandInLevel && localPlayer != null ? localPlayer.playerHealth : null;
            islandHealth = ReadGame(health, "health", -1);
            int max = Mathf.Max(1, ReadGame(health, "maxHealth", 100));

            block.Available = islandHealth >= 0;
            if (islandHealth < 0)
                return;

            float part = islandHealth / (float)max;
            bool low = part <= 0.3f;
            block.Text = islandHealth.ToString();
            block.Color = low ? IslandRed : part <= 0.6f ? IslandAmber : Color.white;

            if (low && islandHealth > 0 && !islandHealthWarned)
            {
                PushIslandEvent(new IslandEvent
                {
                    Kind = IslandEventHealth,
                    Priority = 2,
                    Title = "Low health",
                    Text = "Find a health pack",
                    Value = islandHealth + " HP",
                    Color = IslandRed,
                    Duration = 3.2f
                });
            }
            islandHealthWarned = low || (islandHealthWarned && part < 0.4f);
        }

        private void ReadIslandMonsters()
        {
            IslandBlock nearestBlock = islandBlocks[IslandMonster];
            IslandBlock countBlock = islandBlocks[IslandEnemies];

            if (!islandInLevel || localPlayer == null || localPlayer.playerTransform == null || !IslandWantsMonsters())
            {
                nearestBlock.Available = countBlock.Available = false;
                islandMonsterAlerts.Clear();
                return;
            }

            // The Enemies tab already refreshes the list while it is open.
            islandEnemyTimer -= 0.25f;
            if (!(showMenu && activeTab == TAB_ENEMIES) && islandEnemyTimer <= 0f)
            {
                islandEnemyTimer = 0.5f;
                try { RefreshEnemyInfos(); }
                catch (Exception) { enemyInfos.Clear(); }
            }

            Vector3 origin = localPlayer.playerTransform.position;
            EnemyInfo nearest = null;
            float nearestDistance = float.MaxValue;
            for (int i = 0; i < enemyInfos.Count; i++)
            {
                EnemyInfo info = enemyInfos[i];
                if (info.Anchor == null || info.Parent == null)
                    continue;

                float distance = Vector3.Distance(origin, info.Anchor.position);
                if (distance < nearestDistance)
                {
                    nearestDistance = distance;
                    nearest = info;
                }

                if (islandHealth != 0)
                    CheckIslandMonster(info, distance);
            }

            countBlock.Available = true;
            countBlock.Text = enemyInfos.Count.ToString();

            nearestBlock.Available = true;
            nearestBlock.Text = nearest != null
                ? nearest.Name + "  " + Mathf.RoundToInt(nearestDistance) + " m"
                : "Clear";
            nearestBlock.Color = nearest == null ? IslandGreen
                : nearestDistance <= 10f ? IslandRed
                : nearestDistance <= 20f ? IslandAmber
                : Color.white;
        }

        private void CheckIslandMonster(EnemyInfo info, float distance)
        {
            bool hunting = info.Chasing && distance < 40f &&
                (ReadMemberObject(info.Enemy, "TargetPlayerAvatar") as PlayerAvatar) == localPlayer;
            if (!hunting && distance > 10f)
                return;

            // One alert per monster and kind; it is armed again once the monster was away
            // for a while, so one that stays close does not repeat itself.
            int key = info.Parent.GetInstanceID() * 2 + (hunting ? 1 : 0);
            float last;
            float now = Time.unscaledTime;
            bool known = islandMonsterAlerts.TryGetValue(key, out last) && now - last < 12f;
            islandMonsterAlerts[key] = now;
            if (known)
                return;

            PushIslandEvent(new IslandEvent
            {
                Kind = IslandEventMonster,
                Priority = hunting ? 3 : 1,
                Title = hunting ? "Hunting you" : "Monster nearby",
                Text = info.Name,
                Value = Mathf.RoundToInt(distance) + " m",
                Color = hunting ? IslandRed : IslandAmber,
                Duration = 3.4f,
                Anchor = info.Anchor
            });
        }

        // Money counts up smoothly instead of jumping.
        private void UpdateIslandValues(float dt)
        {
            if (islandGoalTarget > 0)
            {
                islandGoalShown = CountTo(islandGoalShown, islandGoalValue, dt);
                int goal = Mathf.RoundToInt(islandGoalShown);
                if (goal != islandGoalTextValue || islandGoalTarget != islandGoalTextTarget)
                {
                    islandGoalTextValue = goal;
                    islandGoalTextTarget = islandGoalTarget;
                    islandBlocks[IslandGoal].Text = IslandMoney(goal) + " / " + IslandMoney(islandGoalTarget);
                }
            }

            islandCartShown = CountTo(islandCartShown, visualizerCartHudValue, dt);
            int cart = Mathf.RoundToInt(islandCartShown);
            if (cart != islandCartTextValue)
            {
                islandCartTextValue = cart;
                islandBlocks[IslandCart].Text = IslandMoney(cart);
            }

            int seconds = statsSessionStart >= 0f
                ? Mathf.FloorToInt(Time.unscaledTime - statsSessionStart)
                : 0;
            if (seconds != islandShownSeconds)
            {
                islandShownSeconds = seconds;
                islandBlocks[IslandTime].Text = seconds >= 3600
                    ? seconds / 3600 + ":" + (seconds / 60 % 60).ToString("00") + ":" + (seconds % 60).ToString("00")
                    : (seconds / 60).ToString("00") + ":" + (seconds % 60).ToString("00");
            }
        }

        private int islandShownSeconds = -1;
        private int islandGoalTextValue = -1;
        private int islandGoalTextTarget = -1;
        private int islandCartTextValue = -1;

        private static float CountTo(float value, float target, float dt)
        {
            float next = Mathf.Lerp(value, target, 1f - Mathf.Exp(-6f * dt));
            return Mathf.Abs(next - target) < 0.6f ? target : next;
        }

        private static string IslandMoney(int value)
        {
            if (value < 10000)
                return "$" + value.ToString("N0", CultureInfo.InvariantCulture);
            return "$" + (value / 1000f).ToString(value < 100000 ? "0.0" : "0", CultureInfo.InvariantCulture) + "K";
        }

        // ============================================================
        // EVENTS
        // ============================================================

        private void PushIslandEvent(IslandEvent item)
        {
            if (!IslandActive || islandSettingsOpen || (islandEventMask & (1 << item.Kind)) == 0)
                return;

            item.Remaining = item.Duration;
            if (islandEvent == null || item.Priority > islandEvent.Priority)
            {
                // An event interrupted before it could be read is shown again afterwards.
                if (islandEvent != null && islandEvent.Remaining > islandEvent.Duration * 0.5f)
                {
                    islandEvent.Remaining = islandEvent.Duration;
                    islandQueue.Insert(0, islandEvent);
                }

                // Let the new text fade in again.
                islandEvent = item;
                islandEventAlpha = 0f;
            }
            else if (islandQueue.Count < 3)
            {
                islandQueue.Add(item);
            }
        }

        private void UpdateIslandEvent(float dt)
        {
            if (islandSettingsOpen)
            {
                islandEvent = null;
                islandQueue.Clear();
                return;
            }

            if (islandEvent == null)
                return;

            islandShownEvent = islandEvent;
            islandEvent.Remaining -= dt;
            if (islandEvent.Anchor != null && localPlayer != null && localPlayer.playerTransform != null)
                islandEvent.Value = Mathf.RoundToInt(Vector3.Distance(
                    localPlayer.playerTransform.position, islandEvent.Anchor.position)) + " m";

            if (islandEvent.Remaining > 0f)
                return;

            islandEvent = null;
            if (islandQueue.Count > 0)
            {
                islandEvent = islandQueue[0];
                islandQueue.RemoveAt(0);
                islandEventAlpha = 0f;
            }
        }

        private IslandEvent islandShownEvent;   // kept so the text can fade out

        // ============================================================
        // KILL ANNOUNCEMENT
        // ============================================================

        // Island notification shown the moment a monster dies: a red pill with a skull.
        // Public so the rest of the mod can call it directly (e.g. from a kill action).
        public void IslandAnnounceMonsterKilled(EnemyParent parent)
        {
            if (!IslandActive)
                return;
            if ((islandEventMask & (1 << IslandEventKilled)) == 0)
                return;

            string name = "Monster";
            if (parent != null)
            {
                try
                {
                    string raw = ReadMemberObject(parent, "enemyName") as string;
                    if (!string.IsNullOrEmpty(raw))
                        name = CleanMonsterName(raw);
                    else if (!string.IsNullOrEmpty(parent.name))
                        name = CleanMonsterName(parent.name);
                }
                catch { }
            }

            PushIslandEvent(new IslandEvent
            {
                Kind = IslandEventKilled,
                Priority = 3,
                Title = "Monster killed",
                Text = name,
                Color = new Color(1f, 0.30f, 0.30f),
                Duration = 3.5f
            });
        }

        // Watches the live enemies every frame and announces a kill the instant one
        // transitions from alive to dead (health.dead flips to true). Runs only while
        // the Island is active, so it costs nothing otherwise.
        private void UpdateIslandMonsterDeaths()
        {
            EnemyDirector director = EnemyDirector.instance;
            if (director == null || director.enemiesSpawned == null)
                return;

            islandKilledSeen.Clear();
            foreach (EnemyParent parent in director.enemiesSpawned)
            {
                if (parent == null)
                    continue;

                int id = parent.GetInstanceID();
                islandKilledSeen.Add(id);

                // Only a real kill matters: the game flips health.dead when the enemy
                // dies, so a plain despawn (object switched off, not killed) is ignored.
                bool dead = false;
                Enemy enemy = GetEnemyFromParent(parent);
                object health = enemy != null ? ReadMemberObject(enemy, "Health") : null;
                object deadObj = health != null ? ReadMemberObject(health, "dead") : null;
                if (deadObj is bool d)
                    dead = d;

                islandEnemyWasAlive.TryGetValue(id, out bool wasAlive);
                if (dead)
                {
                    if (wasAlive)
                        IslandAnnounceMonsterKilled(parent);
                    islandEnemyWasAlive[id] = false;   // dead now, don't re-announce
                }
                else
                {
                    islandEnemyWasAlive[id] = true;     // alive this frame
                }
            }

            // Free the slots of enemies that left the level so they can be re-detected.
            islandDeathPrune.Clear();
            foreach (int id in islandEnemyWasAlive.Keys)
                if (!islandKilledSeen.Contains(id))
                    islandDeathPrune.Add(id);
            for (int i = 0; i < islandDeathPrune.Count; i++)
                islandEnemyWasAlive.Remove(islandDeathPrune[i]);
        }

        private float islandEventWidth = 240f;
        private readonly GUIContent islandContent = new GUIContent();

        // ============================================================
        // DRAW  (from OnGUI, after the menu windows)
        // ============================================================

        private void DrawIsland()
        {
            IslandEnsureTheme();

            if (!IslandActive && islandVisible <= 0.004f)
                return;

            EnsureIslandResources();
            MeasureIslandBlocks();
            islandReady = true;

            DrawOverlayGuides();
            if (islandVisible <= 0.004f)
                return;

            Rect window = new Rect(
                islandRect.x - IslandShadow, islandRect.y - IslandShadow,
                islandRect.width + IslandShadow * 2f, islandRect.height + IslandShadow * 2f);

            Color previous = GUI.color;
            GUI.color = Color.white;
            GUI.Window(IslandWindowId, window, islandWindow, GUIContent.none, GUIStyle.none);
            if (showMenu)
                GUI.BringWindowToFront(IslandWindowId);
            GUI.color = previous;
        }

        private void IslandWindow(int id)
        {
            Event e = Event.current;
            Rect pill = new Rect(IslandShadow, IslandShadow, islandRect.width, islandRect.height);

            // Clicks go to the controls first, whatever is left starts a drag.
            if (e.type == EventType.MouseDown && e.button == 0 && IslandPointerFree)
            {
                Vector2 local = e.mousePosition - pill.position;
                if (islandGear > 0.5f && IslandGearRect(pill.width, pill.height).Contains(local))
                {
                    islandSettingsOpen = !islandSettingsOpen;
                    islandLeftAt = Time.unscaledTime;
                    e.Use();
                }
                else if (islandSettingsOpen && islandPanelAlpha > 0.6f && ClickIslandPanel(local))
                {
                    e.Use();
                }
                else if (menuTargetVisible && pill.Contains(e.mousePosition))
                {
                    islandPlace.BeginDrag(GUIUtility.GUIToScreenPoint(e.mousePosition));
                    e.Use();
                }
            }

            if (e.type != EventType.Repaint)
                return;

            Color previous = GUI.color;
            float radius = Mathf.Min(pill.height * 0.5f, IslandMaxRadius);
            islandGlassRadius = radius;

            // Liquid-glass backdrop: a live, blurred crop of the scene behind the
            // panel. DrawWindow is a no-op until a capture is available.
            if (islandGlassBlur != null)
                islandGlassBlur.DrawWindow(pill, islandVisible);

            FillRounded(Inflate(pill, 4f, 1f), radius + 4f, new Color(0f, 0f, 0f, 0.10f * islandVisible));
            FillRounded(Inflate(pill, 2f, 1f), radius + 2f, new Color(0f, 0f, 0f, 0.20f * islandVisible));

            // Hairline edge: brighter while the menu is open, to show it can be moved.
            Color edge = Color.Lerp(Color.white, UIThemeStyleRender.Accent, islandLift);
            edge.a = (0.13f + 0.14f * islandEditGlow + 0.30f * islandLift) * islandVisible;
            FillRounded(Inflate(pill, 1f, 0f), radius + 1f, edge);
            // Reduced dark tint over the glass so the frosted scene reads through
            // while keeping text legible.
            FillRounded(pill, radius, new Color(0.012f, 0.012f, 0.016f, 0.45f * islandVisible));

            // Taken before BeginGroup, which shifts Event.mousePosition.
            Vector2 mouse = e.mousePosition - pill.position;
            GUI.BeginGroup(pill);
            DrawIslandCompact(pill.width, pill.height, islandCompactAlpha * islandVisible);
            DrawIslandEvent(pill.width, pill.height, islandEventAlpha * islandVisible);
            DrawIslandPanel(mouse, islandPanelAlpha * islandVisible);
            DrawIslandGear(pill.width, pill.height, mouse);
            GUI.EndGroup();

            GUI.color = previous;

            // This window covers the cursor drawn from OnGUI.
            if (menuTargetVisible)
                DrawCustomCursor();
        }

        private static Rect Inflate(Rect rect, float by, float down)
        {
            return new Rect(rect.x - by, rect.y - by + down, rect.width + by * 2f, rect.height + by * 2f);
        }

        // ---- compact ------------------------------------------------

        // Text can only be measured during OnGUI; the tick uses the stored widths.
        private void MeasureIslandBlocks()
        {
            if (islandEvent != null)
            {
                float text = Mathf.Max(
                    Measure(islandTitleStyle, islandEvent.Title), Measure(islandLabelStyle, islandEvent.Text));
                islandEventWidth = Mathf.Ceil(Mathf.Max(220f,
                    58f + text + 22f + Measure(islandTitleStyle, islandEvent.Value) + 20f));
            }

            for (int i = 0; i < islandBlocks.Length; i++)
            {
                IslandBlock block = islandBlocks[i];
                bool bar = block.Bar >= 0f;
                if (block.Text == block.MeasuredText && bar == block.MeasuredBar)
                    continue;

                block.MeasuredText = block.Text;
                block.MeasuredBar = bar;
                float width = i == IslandLogo ? 22f : 0f;
                if (block.Icon >= 0)
                    width += 20f;
                if (block.Label != null)
                    width += Measure(islandLabelStyle, block.Label) + 5f;
                if (block.Text.Length > 0)
                    width += Measure(islandValueStyle, block.Text);
                if (bar)
                    width += 42f;
                block.MeasuredWidth = Mathf.Ceil(width);
            }
        }

        private float Measure(GUIStyle style, string text)
        {
            islandContent.text = text;
            return style.CalcSize(islandContent).x;
        }

        private void DrawIslandCompact(float width, float height, float alpha)
        {
            if (alpha <= 0.01f)
                return;

            float x = IslandPadding;
            float before = 0f;
            for (int i = 0; i < islandBlocks.Length; i++)
            {
                IslandBlock block = islandBlocks[i];
                float shown = Anim.Smooth01(block.Shown);
                if (shown <= 0.01f)
                    continue;

                float gap = IslandBlockGap * Mathf.Min(1f, before) * shown;
                float a = alpha * shown;
                if (before > 0f)
                    FillRounded(new Rect(Mathf.Round(x + gap * 0.5f - 1.5f), Mathf.Round(height * 0.5f - 1.5f), 3f, 3f),
                        1.5f, new Color(1f, 1f, 1f, 0.22f * a * Mathf.Min(1f, before)));
                x += gap;
                before += shown;

                // Clipped to the animated width, so the text is uncovered as the block opens.
                float slot = block.Width * shown;
                GUI.BeginGroup(new Rect(Mathf.Round(x), 0f, Mathf.Ceil(slot) + 1f, height));
                DrawIslandBlock(block, i, height, a);
                GUI.EndGroup();
                x += slot;
            }
        }

        private void DrawIslandBlock(IslandBlock block, int index, float height, float alpha)
        {
            float x = 0f;
            float middle = Mathf.Round(height * 0.5f);

            if (index == IslandLogo)
            {
                Texture2D logo = ProductIconAsset.Get();
                GUI.color = new Color(1f, 1f, 1f, alpha);
                if (logo != null)
                    GUI.DrawTexture(new Rect(0f, middle - 11f, 22f, 22f), logo, ScaleMode.StretchToFill, true);
                else
                    GUI.Label(new Rect(0f, 0f, 22f, height), Loc.T("IW"), islandValueStyle);
                return;
            }

            if (block.Icon >= 0)
            {
                Color tint = Color.Lerp(IslandMuted, block.Color, block.Color == Color.white ? 0f : 0.8f);
                GUI.color = new Color(tint.r, tint.g, tint.b, alpha);
                NavIcons.Draw(new Rect(0f, middle - 7.5f, 15f, 15f), block.Icon);
                x += 20f;
            }

            if (block.Label != null)
            {
                GUI.color = new Color(IslandMuted.r, IslandMuted.g, IslandMuted.b, alpha);
                GUI.Label(new Rect(x, 0f, 120f, height), Loc.T(block.Label), islandLabelStyle);
                x += Measure(islandLabelStyle, Loc.T(block.Label)) + 5f;
            }

            GUI.color = new Color(block.Color.r, block.Color.g, block.Color.b, alpha);
            GUI.Label(new Rect(x, 0f, 400f, height), Loc.T(block.Text), islandValueStyle);

            if (block.Bar >= 0f)
            {
                x += Measure(islandValueStyle, block.Text) + 8f;
                Rect track = new Rect(Mathf.Round(x), middle - 2f, 34f, 4f);
                FillRounded(track, 2f, new Color(1f, 1f, 1f, 0.18f * alpha));
                Color fill = block.BarShown >= 0.995f ? IslandGreen : UIThemeStyleRender.Accent;
                fill.a = alpha;
                if (block.BarShown > 0.01f)
                    FillRounded(new Rect(track.x, track.y, Mathf.Max(4f, track.width * block.BarShown), 4f), 2f, fill);
            }
        }

        // ---- event --------------------------------------------------

        private void DrawIslandEvent(float width, float height, float alpha)
        {
            IslandEvent item = islandEvent ?? islandShownEvent;
            if (alpha <= 0.01f || item == null)
                return;

            float middle = Mathf.Round(height * 0.5f);
            float slide = (1f - Mathf.Clamp01(islandEventAlpha)) * 8f;

            // Icon on a tinted disc with a slow pulse.
            float pulse = 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 5f);
            FillRounded(new Rect(11f, middle - 18f, 36f, 36f), 18f,
                new Color(item.Color.r, item.Color.g, item.Color.b, (0.14f + 0.10f * pulse) * alpha));
            GUI.color = new Color(item.Color.r, item.Color.g, item.Color.b, alpha);
            NavIcons.Draw(new Rect(19f, middle - 10f, 20f, 20f),
                item.Kind == IslandEventMonster ? NavIcons.Enemies
                : item.Kind == IslandEventGoal ? NavIcons.Collectors
                : item.Kind == IslandEventKilled ? NavIcons.Skull
                : NavIcons.Self);

            GUI.color = new Color(1f, 1f, 1f, alpha);
            GUI.Label(new Rect(58f + slide, middle - 18f, width, 18f), Loc.T(item.Title), islandTitleStyle);
            GUI.color = new Color(IslandMuted.r, IslandMuted.g, IslandMuted.b, alpha);
            GUI.Label(new Rect(58f + slide, middle, width, 16f), Loc.T(item.Text), islandLabelStyle);

            float valueWidth = Measure(islandTitleStyle, item.Value);
            GUI.color = new Color(item.Color.r, item.Color.g, item.Color.b, alpha);
            GUI.Label(new Rect(width - 20f - valueWidth - islandGear * IslandGearSlot, 0f, valueWidth + 4f, height),
                item.Value, islandTitleStyle);
        }

        // ---- gear ---------------------------------------------------

        private Rect IslandGearRect(float width, float height)
        {
            // Centred in the small shapes, moves to the header line as the panel opens.
            float y = height <= IslandEventHeight
                ? height * 0.5f
                : Mathf.Lerp(IslandEventHeight * 0.5f, 22f, (height - IslandEventHeight) / 60f);
            return new Rect(width - 11f - 20f, y - 10f, 20f, 20f);
        }

        private void DrawIslandGear(float width, float height, Vector2 mouse)
        {
            float alpha = islandGear * islandVisible;
            if (alpha <= 0.01f)
                return;

            Rect rect = IslandGearRect(width, height);
            islandGearHover = Approach(islandGearHover,
                IslandPointerFree && rect.Contains(mouse) ? 1f : 0f, 14f, Mathf.Min(Time.unscaledDeltaTime, 0.05f));

            FillRounded(rect, 10f, new Color(1f, 1f, 1f, (0.10f * islandGearHover + 0.08f * islandGearAngle) * alpha));

            // Rolls in from the right as it appears and turns half a round when opened.
            float turn = (1f - islandGear) * 90f + islandGearAngle * 180f + islandGearHover * 20f;
            float size = 15f * (0.6f + 0.4f * islandGear);
            Color tint = Color.Lerp(IslandMuted, Color.white, Mathf.Max(islandGearHover, islandGearAngle));
            tint.a = alpha;
            GUI.color = tint;
            GUI.DrawTexture(new Rect(
                    rect.center.x - size * 0.5f + (1f - islandGear) * 8f, rect.center.y - size * 0.5f, size, size),
                IslandGearTexture(turn), ScaleMode.StretchToFill, true);
        }

        // ---- settings panel -----------------------------------------

        private const float IslandChipHeight = 26f;

        private static Rect IslandBlockChip(int index)
        {
            return new Rect(14f + index % 3 * 104f, 66f + index / 3 * 31f, 100f, IslandChipHeight);
        }

        private static Rect IslandEventChip(int index)
        {
            return new Rect(14f + index * 104f, 180f, 100f, IslandChipHeight);
        }

        private static readonly Rect IslandResetChip = new Rect(208f, 222f, 114f, IslandChipHeight);

        private bool ClickIslandPanel(Vector2 mouse)
        {
            for (int i = 0; i < islandBlocks.Length; i++)
            {
                if (!IslandBlockChip(i).Contains(mouse))
                    continue;
                islandBlockMask ^= 1 << i;
                MarkUiCfgDirty();
                return true;
            }

            for (int i = 0; i < IslandEventNames.Length; i++)
            {
                if (!IslandEventChip(i).Contains(mouse))
                    continue;
                islandEventMask ^= 1 << i;
                MarkUiCfgDirty();
                return true;
            }

            if (!IslandResetChip.Contains(mouse))
                return false;

            ResetOverlayPositions();
            return true;
        }

        private void DrawIslandPanel(Vector2 mouse, float alpha)
        {
            if (alpha <= 0.01f)
                return;

            float t = islandPanelAlpha;

            float a = PanelRow(t, 0) * alpha;
            Texture2D logo = ProductIconAsset.Get();
            if (logo != null)
            {
                GUI.color = new Color(1f, 1f, 1f, a);
                GUI.DrawTexture(new Rect(14f, 11f, 22f, 22f), logo, ScaleMode.StretchToFill, true);
            }
            GUI.color = new Color(1f, 1f, 1f, a);
            GUI.Label(new Rect(logo != null ? 44f : 16f, 11f, 180f, 22f), Loc.T("Island"), islandTitleStyle);

            PanelCaption("SHOW", 47f, PanelRow(t, 1) * alpha);
            for (int i = 0; i < islandBlocks.Length; i++)
                DrawIslandChip(IslandBlockChip(i), islandBlocks[i].Name,
                    (islandBlockMask & (1 << i)) != 0, mouse, PanelRow(t, 1 + i / 3), alpha);

            PanelCaption("EXPAND ON", 161f, PanelRow(t, 4) * alpha);
            for (int i = 0; i < IslandEventNames.Length; i++)
                DrawIslandChip(IslandEventChip(i), IslandEventNames[i],
                    (islandEventMask & (1 << i)) != 0, mouse, PanelRow(t, 4), alpha);

            a = PanelRow(t, 5) * alpha;
            GUI.color = new Color(IslandMuted.r, IslandMuted.g, IslandMuted.b, 0.8f * a);
            GUI.Label(new Rect(16f, 222f, 186f, IslandChipHeight), Loc.T("Open the menu and drag to move"), islandLabelStyle);
            DrawIslandChip(IslandResetChip, "Reset positions", false, mouse, PanelRow(t, 5), alpha);
        }

        // Rows appear one after another.
        private static float PanelRow(float t, int row)
        {
            return Anim.Smooth01(Mathf.Clamp01((t - row * 0.09f) / 0.5f));
        }

        private void PanelCaption(string text, float y, float alpha)
        {
            GUI.color = new Color(IslandMuted.r, IslandMuted.g, IslandMuted.b, 0.8f * alpha);
            GUI.Label(new Rect(16f, y, 200f, 16f), text, islandLabelStyle);
        }

        private void DrawIslandChip(Rect rect, string text, bool on, Vector2 mouse, float row, float alpha)
        {
            float hover = Anim.HoverProgress(rect, text, rect.Contains(mouse), IslandAnimKind);
            float state = Anim.ValueProgress(rect, text, on, IslandAnimKind + 1, 0.10f);
            alpha *= row;
            rect.y += (1f - row) * 7f;

            Color accent = UIThemeStyleRender.Accent;
            FillRounded(rect, 9f, new Color(1f, 1f, 1f, (0.07f + 0.06f * hover) * alpha));
            if (state > 0.01f)
                FillRounded(rect, 9f, new Color(accent.r, accent.g, accent.b, 0.30f * state * alpha));

            Color tint = Color.Lerp(IslandMuted, Color.white, Mathf.Max(state, hover * 0.7f));
            tint.a = alpha;
            GUI.color = tint;
            GUI.Label(rect, text, islandCenterStyle);
        }

        private const int IslandAnimKind = 7300;

        // ============================================================
        // PLACEMENT
        // ============================================================

        private void ResetOverlayPositions()
        {
            islandPlace.Reset();
            plaquePlace.Reset();
            MarkUiCfgDirty();
        }

        // Called from OnGUI for every event. Windows have already taken their own clicks;
        // the extra checks keep a plaque lying under the menu from being picked up.
        private void HandlePlaqueDrag()
        {
            Event e = Event.current;
            if (e == null || e.type != EventType.MouseDown || e.button != 0 ||
                !menuTargetVisible || !sessionStatsEnabled)
                return;

            if (mainWindowRect.Contains(e.mousePosition) ||
                (IslandActive && islandRect.Contains(e.mousePosition)) ||
                (activeTab == TAB_ENEMIES && enemyPopupTarget != null && enemyPopupRect.Contains(e.mousePosition)) ||
                !plaquePlace.LastRect.Contains(e.mousePosition))
                return;

            plaquePlace.BeginDrag(e.mousePosition);
            e.Use();
        }

        private void DrawPlaqueOutline(Rect plaque, float alpha)
        {
            if (islandEditGlow <= 0.01f || surfaceRingControl == null)
                return;

            bool hover = plaquePlace.Dragging ||
                (menuTargetVisible && Event.current != null && plaque.Contains(Event.current.mousePosition));
            Color tint = hover ? UIThemeStyleRender.Accent : Color.white;
            tint.a = (hover ? 0.55f : 0.20f) * islandEditGlow * alpha;
            GUI.color = tint;
            DrawRoundedSurface(plaque, surfaceRingControl);
        }

        private void DrawOverlayGuides()
        {
            if (Event.current == null || Event.current.type != EventType.Repaint)
                return;

            // The lines cross the whole screen, but not the open menu.
            OpenEspMask();
            DrawOverlayGuide(new Rect(Mathf.Round(Screen.width * 0.5f), 0f, 1f, Screen.height), overlayGuideX);
            DrawOverlayGuide(new Rect(0f, Mathf.Round(Screen.height * 0.5f), Screen.width, 1f), overlayGuideY);
            EspMask.Close();
        }

        private static void DrawOverlayGuide(Rect line, float visible)
        {
            if (visible <= 0.01f)
                return;

            Color previous = GUI.color;
            Color accent = UIThemeStyleRender.Accent;
            GUI.color = new Color(accent.r, accent.g, accent.b, 0.45f * visible);
            for (int i = 0, parts = EspMask.Split(line); i < parts; i++)
                GUI.DrawTexture(EspMask.Part(i), Texture2D.whiteTexture);
            GUI.color = previous;
        }

        // Where a panel sits. A side is either snapped (start / middle / end) or free; free
        // positions are relative to the screen, so they survive a resolution change.
        // The panel grows away from the nearest horizontal edge, so expanding never pushes
        // it off the screen.
        private sealed class OverlayPlacement
        {
            public const int Free = -1;
            public const int Start = 0;
            public const int Middle = 1;
            public const int End = 2;

            private const float SnapDistance = 14f;

            private readonly float margin;
            private readonly int defaultX;
            private readonly int defaultY;

            public int SnapX;
            public int SnapY;
            private float x = 0.5f;         // centre, part of the screen width
            private float y;                // top or bottom edge, part of the screen height
            private bool fromBottom;

            private Vector2 grab;
            private Vector2 raw;            // position under the mouse, without snapping
            private Vector2 snapOffset;     // eased, so snapping glides instead of jumping
            private Vector2 settle;         // what is left to travel after release or reset
            private bool moved;

            public bool Dragging { get; private set; }
            public Rect LastRect { get; private set; }

            public OverlayPlacement(float margin, int snapX, int snapY)
            {
                this.margin = margin;
                defaultX = SnapX = snapX;
                defaultY = SnapY = snapY;
            }

            public Rect GetRect(float width, float height)
            {
                Vector2 position = Dragging ? raw + snapOffset : Resolve(width, height) + settle;
                LastRect = new Rect(Mathf.Round(position.x), Mathf.Round(position.y),
                    Mathf.Round(width), Mathf.Round(height));
                return LastRect;
            }

            private Vector2 Resolve(float width, float height)
            {
                float left = SnapX == Start ? margin
                    : SnapX == Middle ? (Screen.width - width) * 0.5f
                    : SnapX == End ? Screen.width - margin - width
                    : x * Screen.width - width * 0.5f;
                float top = SnapY == Start ? margin
                    : SnapY == Middle ? (Screen.height - height) * 0.5f
                    : SnapY == End ? Screen.height - margin - height
                    : fromBottom ? y * Screen.height - height : y * Screen.height;

                return new Vector2(
                    Mathf.Clamp(left, 0f, Mathf.Max(0f, Screen.width - width)),
                    Mathf.Clamp(top, 0f, Mathf.Max(0f, Screen.height - height)));
            }

            public void BeginDrag(Vector2 mouse)
            {
                raw = LastRect.position;
                grab = mouse - raw;
                snapOffset = Vector2.zero;
                Dragging = true;
            }

            public void Tick(float dt, bool canDrag, Vector2 mouse)
            {
                float ease = 1f - Mathf.Exp(-18f * dt);
                settle = Vector2.Lerp(settle, Vector2.zero, ease * 0.7f);
                if (!Dragging)
                    return;

                float width = LastRect.width;
                float height = LastRect.height;
                if (canDrag && Input.GetMouseButton(0))
                {
                    raw = mouse - grab;
                    raw.x = Mathf.Clamp(raw.x, 0f, Mathf.Max(0f, Screen.width - width));
                    raw.y = Mathf.Clamp(raw.y, 0f, Mathf.Max(0f, Screen.height - height));

                    SnapX = Snap(raw.x, width, Screen.width);
                    SnapY = Snap(raw.y, height, Screen.height);
                    x = (raw.x + width * 0.5f) / Mathf.Max(1f, Screen.width);
                    fromBottom = raw.y + height * 0.5f > Screen.height * 0.5f;
                    y = (fromBottom ? raw.y + height : raw.y) / Mathf.Max(1f, Screen.height);

                    snapOffset = Vector2.Lerp(snapOffset, Resolve(width, height) - raw, ease);
                    return;
                }

                settle = raw + snapOffset - Resolve(width, height);
                Dragging = false;
                moved = true;
            }

            private int Snap(float position, float size, float screen)
            {
                if (Mathf.Abs(position + size * 0.5f - screen * 0.5f) < SnapDistance) return Middle;
                if (position < margin + SnapDistance) return Start;
                if (position + size > screen - margin - SnapDistance) return End;
                return Free;
            }

            // True once after the user has moved the panel.
            public bool TakeMoved()
            {
                bool result = moved;
                moved = false;
                return result;
            }

            public void Reset()
            {
                Vector2 from = LastRect.position;
                Dragging = false;
                SnapX = defaultX;
                SnapY = defaultY;
                settle = from - Resolve(LastRect.width, LastRect.height);
            }

            public string Save()
            {
                return string.Join(";",
                    SnapX.ToString(CultureInfo.InvariantCulture),
                    SnapY.ToString(CultureInfo.InvariantCulture),
                    x.ToString("0.#####", CultureInfo.InvariantCulture),
                    y.ToString("0.#####", CultureInfo.InvariantCulture),
                    fromBottom ? "1" : "0");
            }

            public void Load(string value)
            {
                string[] parts = value.Split(';');
                int sx, sy;
                float fx, fy;
                if (parts.Length != 5 ||
                    !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out sx) ||
                    !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out sy) ||
                    !float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out fx) ||
                    !float.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out fy))
                    return;

                SnapX = Mathf.Clamp(sx, Free, End);
                SnapY = Mathf.Clamp(sy, Free, End);
                x = Mathf.Clamp01(fx);
                y = Mathf.Clamp01(fy);
                fromBottom = parts[4] == "1";
            }
        }

        // ============================================================
        // RESOURCES
        // ============================================================

        private void EnsureIslandResources()
        {
            if (islandWindow == null)
                islandWindow = IslandWindow;

            if (islandValueStyle != null)
                return;

            islandValueStyle = IslandStyle(12, FontStyle.Bold, TextAnchor.MiddleLeft);
            islandLabelStyle = IslandStyle(10, FontStyle.Normal, TextAnchor.MiddleLeft);
            islandTitleStyle = IslandStyle(14, FontStyle.Bold, TextAnchor.MiddleLeft);
            islandCenterStyle = IslandStyle(10, FontStyle.Bold, TextAnchor.MiddleCenter);
        }

        private static GUIStyle IslandStyle(int size, FontStyle fontStyle, TextAnchor alignment)
        {
            GUIStyle style = new GUIStyle(GUI.skin.label)
            {
                alignment = alignment,
                fontSize = size,
                fontStyle = fontStyle,
                wordWrap = false,
                richText = false,
                clipping = TextClipping.Overflow,
                padding = new RectOffset(0, 0, 0, 0),
                margin = new RectOffset(0, 0, 0, 0)
            };
            style.normal.textColor = Color.white;
            return style;
        }

        private static Texture2D IslandTexture(string name, int size, Color32[] pixels)
        {
            Texture2D texture = new Texture2D(size, size, TextureFormat.RGBA32, true)
            {
                name = name,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Trilinear,
                hideFlags = HideFlags.HideAndDontSave
            };
            texture.SetPixels32(pixels);
            texture.Apply(true, true);
            return texture;
        }

        // Rounded rectangle with any radius: four quarters of one disc plus plain rectangles.
        private static void FillRounded(Rect rect, float radius, Color color)
        {
            if (color.a <= 0.002f || rect.width <= 0f || rect.height <= 0f)
                return;

            if (islandDisc == null)
            {
                const int size = 128;
                Color32[] pixels = new Color32[size * size];
                for (int py = 0; py < size; py++)
                {
                    for (int px = 0; px < size; px++)
                    {
                        float dx = px + 0.5f - size * 0.5f;
                        float dy = py + 0.5f - size * 0.5f;
                        float cover = Mathf.Clamp01(size * 0.5f - Mathf.Sqrt(dx * dx + dy * dy) + 0.5f);
                        pixels[py * size + px] = new Color32(255, 255, 255, (byte)(cover * 255f + 0.5f));
                    }
                }
                islandDisc = IslandTexture("Insightware_IslandDisc", size, pixels);
            }

            float r = Mathf.Min(radius, Mathf.Min(rect.width, rect.height) * 0.5f);
            if (r > 3f)
                r = Mathf.Floor(r);

            GUI.color = color;
            GUI.DrawTextureWithTexCoords(new Rect(rect.x, rect.y, r, r), islandDisc, new Rect(0f, 0.5f, 0.5f, 0.5f), true);
            GUI.DrawTextureWithTexCoords(new Rect(rect.xMax - r, rect.y, r, r), islandDisc, new Rect(0.5f, 0.5f, 0.5f, 0.5f), true);
            GUI.DrawTextureWithTexCoords(new Rect(rect.x, rect.yMax - r, r, r), islandDisc, new Rect(0f, 0f, 0.5f, 0.5f), true);
            GUI.DrawTextureWithTexCoords(new Rect(rect.xMax - r, rect.yMax - r, r, r), islandDisc, new Rect(0.5f, 0f, 0.5f, 0.5f), true);

            Texture2D white = Texture2D.whiteTexture;
            if (rect.width > r * 2f)
                GUI.DrawTexture(new Rect(rect.x + r, rect.y, rect.width - r * 2f, rect.height), white);
            if (rect.height > r * 2f)
            {
                GUI.DrawTexture(new Rect(rect.x, rect.y + r, r, rect.height - r * 2f), white);
                GUI.DrawTexture(new Rect(rect.xMax - r, rect.y + r, r, rect.height - r * 2f), white);
            }
        }

        // An eight-tooth gear looks the same every 45 degrees, so a few pre-turned
        // pictures are enough and GUI.matrix (which breaks clipping) is not needed.
        private static Texture2D IslandGearTexture(float degrees)
        {
            int frame = Mathf.FloorToInt(Mathf.Repeat(degrees, 45f) / 45f * IslandGearFrames) % IslandGearFrames;
            if (islandGearTextures[frame] != null)
                return islandGearTextures[frame];

            const int size = 64;
            const int samples = 3;
            float turn = frame * Mathf.PI / 4f / IslandGearFrames;
            Color32[] pixels = new Color32[size * size];
            for (int py = 0; py < size; py++)
            {
                for (int px = 0; px < size; px++)
                {
                    int hits = 0;
                    for (int s = 0; s < samples * samples; s++)
                    {
                        float dx = (px + (s % samples + 0.5f) / samples) / size * 2f - 1f;
                        float dy = (py + (s / samples + 0.5f) / samples) / size * 2f - 1f;
                        float distance = Mathf.Sqrt(dx * dx + dy * dy);
                        float tooth = Mathf.Clamp01(Mathf.Cos((Mathf.Atan2(dy, dx) + turn) * 8f) * 2.2f + 0.5f);
                        if (distance > 0.36f && distance < Mathf.Lerp(0.72f, 0.97f, tooth))
                            hits++;
                    }
                    pixels[py * size + px] = new Color32(255, 255, 255, (byte)(hits * 255 / (samples * samples)));
                }
            }

            islandGearTextures[frame] = IslandTexture("Insightware_IslandGear" + frame, size, pixels);
            return islandGearTextures[frame];
        }

        // Called from CleanupOwnedUiTextures().
        private void ReleaseIsland()
        {
            ReleaseOwnedTexture(ref islandDisc);
            for (int i = 0; i < islandGearTextures.Length; i++)
                ReleaseOwnedTexture(ref islandGearTextures[i]);

            islandValueStyle = null;
        }
    }
}
