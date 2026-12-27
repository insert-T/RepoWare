using HarmonyLib;
using Insightware.Styles;
using Photon.Pun;
using RepoInsighware.Design;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace RepoInsighware
{
    // Patch 4.6.8: Max All, dead head ESP, third person / free camera,
    // loot totals, exact money and quota loot spawning.
    public partial class MainController
    {
        // AccessTools.Field walks the type hierarchy on every call; the result never changes.
        private static readonly Dictionary<Type, Dictionary<string, FieldInfo>> gameFieldCache =
            new Dictionary<Type, Dictionary<string, FieldInfo>>();

        private static FieldInfo GetGameField(Type type, string name)
        {
            Dictionary<string, FieldInfo> fields;
            if (!gameFieldCache.TryGetValue(type, out fields))
            {
                fields = new Dictionary<string, FieldInfo>(StringComparer.Ordinal);
                gameFieldCache[type] = fields;
            }

            FieldInfo info;
            if (!fields.TryGetValue(name, out info))
            {
                info = AccessTools.Field(type, name);
                fields[name] = info;
            }

            return info;
        }

        // Reads a game field of any visibility; returns the fallback when it does not exist.
        private static T ReadGame<T>(object instance, string field, T fallback = default(T))
        {
            if (instance == null || (instance is UnityEngine.Object o && o == null))
                return fallback;

            try
            {
                FieldInfo info = GetGameField(instance.GetType(), field);
                if (info != null && info.GetValue(instance) is T value)
                    return value;
            }
            catch { }

            return fallback;
        }

        // Writes a game field of any visibility; silently ignored when it does not exist.
        private static void WriteGame(object instance, string field, object value)
        {
            if (instance == null)
                return;

            try { AccessTools.Field(instance.GetType(), field)?.SetValue(instance, value); }
            catch { }
        }

        // ============================================================
        // MAX ALL UPGRADES
        // ============================================================

        // Raises every own upgrade below the pip limit up to it; higher levels are left alone.
        private void MaxAllUpgrades()
        {
            RefreshLocalPlayer(true);
            if (localPlayer == null || string.IsNullOrEmpty(localSteamId) || PunManager.instance == null)
            {
                featureStatus = "Upgrades are not available right now.";
                return;
            }

            int raised = 0;
            for (int i = 0; i < upgradeEntries.Length; i++)
            {
                int id = upgradeEntries[i].Id;
                if (GetAppliedUpgradeCount(id) >= UpgradePipMax)
                    continue;

                SetUpgradeLevel(id, "Upgrade", UpgradePipMax);
                raised++;
            }

            featureStatus = raised == 0
                ? "All upgrades are already at " + UpgradePipMax + " or higher."
                : "Max All: " + raised + " upgrades set to " + UpgradePipMax + ".";
        }

        // ============================================================
        // DEAD HEAD ESP
        // ============================================================

        private bool espDeadHeads;
        private GUIStyle deadHeadNameStyle;

        // Draws a skull marker, distance and owner name over every dead player's head.
        private void DrawDeadHeadEspOverlay()
        {
            if (!EspShouldDraw())
                return;

            Camera cam = GetEspCamera();
            if (cam == null || !cam.isActiveAndEnabled)
                return;

            if (deadHeadNameStyle == null)
            {
                deadHeadNameStyle = new GUIStyle(GUI.skin.label)
                {
                    alignment = TextAnchor.LowerCenter,
                    fontSize = 13,
                    fontStyle = FontStyle.Bold,
                    richText = false
                };
                deadHeadNameStyle.normal.textColor = new Color(1f, 0.45f, 0.40f, 1f);
            }

            Vector3 origin = localPlayer != null ? localPlayer.transform.position : cam.transform.position;

            List<PlayerDeathHead> heads = sceneDeathHeads.Get();
            for (int i = 0; i < heads.Count; i++)
            {
                PlayerDeathHead head = heads[i];
                // "triggered" is set only while the owner is dead and the head is in the level.
                if (head == null || !head.gameObject.activeInHierarchy ||
                    !ReadGame(head, "triggered", false))
                    continue;

                PhysGrabObject body = ReadGame<PhysGrabObject>(head, "physGrabObject");
                Vector3 world = FollowEsp(head.GetInstanceID(),
                    body != null ? body.transform.position : head.transform.position);

                Vector3 viewport = EspWorldToViewport(cam, world + Vector3.up * 0.5f);
                if (viewport.z <= 0f)
                    continue;

                Vector2 screenPos = DrawEspWorldIcon(
                    EspWorldIcons.Skull, viewport, Vector3.Distance(origin, world), head.GetInstanceID());

                string name = ReadGame(ReadGame<PlayerAvatar>(head, "playerAvatar"), "playerName", "Player");
                Rect nameRect = new Rect(screenPos.x - 100f, screenPos.y - 42f, 200f, 20f);
                for (int part = 0, count = EspMask.Split(nameRect); part < count; part++)
                {
                    EspMask.Enter(part);
                    GUI.Label(nameRect, name, deadHeadNameStyle);
                    EspMask.Leave();
                }
            }
        }

        // ============================================================
        // THIRD PERSON / FREE CAMERA
        // ============================================================

        private bool thirdPersonEnabled;
        private bool freeCameraEnabled;
        private float thirdPersonDistance = 2.8f;
        private float freeCameraSpeed = 8f;

        private bool freeCameraStarted;
        private Vector3 freeCameraPosition;
        private float freeCameraYaw;
        private float freeCameraPitch;
        private object freeCameraOwner;

        private bool cameraHooked;
        private Coroutine cameraRestoreRoutine;
        private bool cameraOffsetApplied;
        private Transform cameraOffsetTarget;
        private Vector3 cameraSavedPosition;
        private Quaternion cameraSavedRotation;
        private MethodInfo showSelfMethod;

        // Runs every frame: handles hotkeys, free camera movement and hook lifetime.
        private void CameraModesTick()
        {
            if (HotkeyAllowed(bindThirdPersonKey) && Input.GetKeyDown(bindThirdPersonKey))
            {
                thirdPersonEnabled = !thirdPersonEnabled;
                featureStatus = "Third Person: " + (thirdPersonEnabled ? "ON" : "OFF");
            }

            if (HotkeyAllowed(bindFreeCameraKey) && Input.GetKeyDown(bindFreeCameraKey))
            {
                freeCameraEnabled = !freeCameraEnabled;
                featureStatus = "Free Camera: " + (freeCameraEnabled ? "ON" : "OFF");
            }

            // Safety net in case the end-of-frame restore did not run.
            RestoreCameraOffset();

            if (freeCameraEnabled)
                FreeCameraTick();
            else
                freeCameraStarted = false;

            bool active = thirdPersonEnabled || freeCameraEnabled;
            if (active && !cameraHooked)
            {
                Camera.onPreCull += ApplyCameraOffset;
                cameraRestoreRoutine = StartCoroutine(CameraRestoreLoop());
                cameraHooked = true;
            }
            else if (!active && cameraHooked)
            {
                ReleaseCameraModes();
            }

            // The local body is hidden in first person; keep it visible while looking from outside.
            if (active && localPlayer != null)
            {
                object visuals = ReadGame<PlayerAvatarVisuals>(localPlayer, "playerAvatarVisuals");
                if (visuals != null)
                {
                    if (showSelfMethod == null)
                        showSelfMethod = AccessTools.Method(typeof(PlayerAvatarVisuals), "ShowSelfOverride");
                    showSelfMethod?.Invoke(visuals, new object[] { 0.2f });
                }
            }
        }

        // Moves the free camera and keeps the character still while it is active.
        private void FreeCameraTick()
        {
            Camera cam = GetEspCamera();
            if (cam == null || localPlayer == null)
            {
                freeCameraEnabled = false;
                return;
            }

            if (!freeCameraStarted)
            {
                if (noclipEnabled)
                    SetNoclipEnabled(false);

                freeCameraStarted = true;
                freeCameraOwner = localPlayer;
                freeCameraPosition = cam.transform.position;
                Vector3 angles = cam.transform.eulerAngles;
                freeCameraYaw = angles.y;
                freeCameraPitch = angles.x > 180f ? angles.x - 360f : angles.x;
            }
            else if (!ReferenceEquals(freeCameraOwner, localPlayer))
            {
                // A new level created a new player: the old camera position is meaningless.
                freeCameraEnabled = false;
                return;
            }

            if (PlayerController.instance != null)
                PlayerController.instance.InputDisable(0.1f);
            if (CameraAim.Instance != null)
                CameraAim.Instance.OverrideAimStop();

            // While the menu is open the camera stays where it is.
            if (showMenu)
                return;

            freeCameraYaw += Input.GetAxisRaw("Mouse X") * 2f;
            freeCameraPitch = Mathf.Clamp(freeCameraPitch - Input.GetAxisRaw("Mouse Y") * 2f, -89f, 89f);

            Quaternion rotation = Quaternion.Euler(freeCameraPitch, freeCameraYaw, 0f);
            Vector3 move = Vector3.zero;
            if (Input.GetKey(KeyCode.W)) move += rotation * Vector3.forward;
            if (Input.GetKey(KeyCode.S)) move -= rotation * Vector3.forward;
            if (Input.GetKey(KeyCode.D)) move += rotation * Vector3.right;
            if (Input.GetKey(KeyCode.A)) move -= rotation * Vector3.right;
            if (Input.GetKey(KeyCode.Space)) move += Vector3.up;
            if (Input.GetKey(KeyCode.LeftControl)) move -= Vector3.up;

            float speed = freeCameraSpeed * (Input.GetKey(KeyCode.LeftShift) ? 3f : 1f);
            freeCameraPosition += Vector3.ClampMagnitude(move, 1f) * speed * Time.unscaledDeltaTime;
        }

        // Offsets the game camera only while the frame is rendered, so aiming and grabbing
        // logic keeps using the real first-person camera.
        private void ApplyCameraOffset(Camera rendering)
        {
            if (cameraOffsetApplied || rendering == null)
                return;

            Camera main = GetEspCamera();
            if (main == null || (rendering != main && !rendering.transform.IsChildOf(main.transform)))
                return;

            Transform t = main.transform;
            Vector3 position;
            Quaternion rotation;
            if (!TryGetCameraOffsetPose(t, out position, out rotation))
                return;

            cameraOffsetTarget = t;
            cameraSavedPosition = t.localPosition;
            cameraSavedRotation = t.localRotation;
            t.SetPositionAndRotation(position, rotation);
            cameraOffsetApplied = true;
        }

        // Where the picture is taken from while a camera mode is active; false = the game's
        // own camera pose. The transform must be in its original place.
        private bool TryGetCameraOffsetPose(Transform t, out Vector3 position, out Quaternion rotation)
        {
            position = t.position;
            rotation = t.rotation;

            if (freeCameraEnabled && freeCameraStarted)
            {
                position = freeCameraPosition;
                rotation = Quaternion.Euler(freeCameraPitch, freeCameraYaw, 0f);
                return true;
            }

            if (thirdPersonEnabled && localPlayer != null && !ReadGame(localPlayer, "deadSet", false))
            {
                // Pull the camera back, but stop in front of walls.
                Vector3 back = -t.forward * thirdPersonDistance + Vector3.up * 0.25f;
                float length = back.magnitude;
                Vector3 direction = back / length;
                if (Physics.SphereCast(t.position, 0.2f, direction, out RaycastHit hit, length,
                        SemiFunc.LayerMaskGetVisionObstruct(), QueryTriggerInteraction.Ignore))
                    length = hit.distance;

                position += direction * length;
                return true;
            }

            return false;
        }

        // Puts the game camera back exactly where the game left it.
        private void RestoreCameraOffset()
        {
            if (!cameraOffsetApplied)
                return;

            cameraOffsetApplied = false;
            if (cameraOffsetTarget != null)
            {
                cameraOffsetTarget.localPosition = cameraSavedPosition;
                cameraOffsetTarget.localRotation = cameraSavedRotation;
            }
        }

        // Restores the camera after all rendering and ESP drawing of the frame.
        private IEnumerator CameraRestoreLoop()
        {
            WaitForEndOfFrame endOfFrame = new WaitForEndOfFrame();
            while (true)
            {
                yield return endOfFrame;
                RestoreCameraOffset();
            }
        }

        // Removes the render hook and leaves the camera in its normal state.
        private void ReleaseCameraModes()
        {
            Camera.onPreCull -= ApplyCameraOffset;
            if (cameraRestoreRoutine != null)
                StopCoroutine(cameraRestoreRoutine);
            cameraRestoreRoutine = null;
            cameraHooked = false;
            RestoreCameraOffset();
        }

        // Overview card with both camera modes, their sliders and hotkeys.
        private void DrawCameraModesCard(Rect card)
        {
            DrawCard(card, "CAMERA MODES");

            const float gap = 16f;
            float x = card.x + 12f;
            float width = card.width - 24f;
            float column = (width - gap) * 0.5f;

            DrawToggle(new Rect(x, card.y + 35f, column, 20f), "Third Person", ref thirdPersonEnabled);
            DrawSlider(new Rect(x, card.y + 60f, column, 22f), 0f, "Distance", ref thirdPersonDistance, 1f, 6f, "0.0m");
            DrawToggle(new Rect(x + column + gap, card.y + 35f, column, 20f), "Free Camera", ref freeCameraEnabled);
            DrawSlider(new Rect(x + column + gap, card.y + 60f, column, 22f), 0f, "Speed", ref freeCameraSpeed, 2f, 25f, "0");

            DrawKeybindRow(new Rect(x, card.y + 90f, width, 22f), BindThirdPerson, "Third Person key", KeyCode.F3, true);
            DrawKeybindRow(new Rect(x, card.y + 116f, width, 22f), BindFreeCamera, "Free Camera key", KeyCode.F4, true);

            GUI.Label(new Rect(x, card.y + 143f, width, 20f),
                Loc.T("Free camera: close the menu, then WASD, mouse, Space / Ctrl, Shift = fast."), bodyStyle);
        }

        // ============================================================
        // LOOT TOTALS / QUOTA TELEPORT / EXACT MONEY
        // ============================================================

        private float lootRefreshAt;
        private long lootLevelValue;
        private int lootLevelCount;
        private long lootCartValue;
        private int lootCartCount;
        private bool runCurrencyAvailable;
        private int runCurrencyValue;
        private string setMoneyInput = "100";
        private bool quotaSpawnRunning;
        private Value quotaValuePreset;

        // Current dollar value of one valuable.
        private static float LootValue(ValuableObject valuable)
        {
            return ReadGame(valuable, "dollarValueCurrent", 0f);
        }

        // Recounts loot on the level and in all carts, at most twice per second.
        private void RefreshLootTotals()
        {
            if (Time.unscaledTime < lootRefreshAt)
                return;
            lootRefreshAt = Time.unscaledTime + 0.5f;

            double level = 0;
            lootLevelCount = 0;
            ValuableDirector director = ValuableDirector.instance;
            if (director != null && director.valuableList != null)
            {
                foreach (ValuableObject valuable in director.valuableList)
                {
                    if (valuable == null)
                        continue;
                    level += LootValue(valuable);
                    lootLevelCount++;
                }
            }
            lootLevelValue = (long)level;

            lootCartValue = 0;
            lootCartCount = 0;
            List<PhysGrabCart> carts = sceneCarts.Get();
            for (int i = 0; i < carts.Count; i++)
            {
                PhysGrabCart cart = carts[i];
                if (cart == null || !cart.gameObject.activeInHierarchy)
                    continue;

                lootCartCount++;
                lootCartValue += ReadGame(cart, "haulCurrent", 0);
            }

            runCurrencyAvailable = false;
            if (StatsManager.instance != null)
            {
                try
                {
                    runCurrencyValue = SemiFunc.StatGetRunCurrency();
                    runCurrencyAvailable = true;
                }
                catch { }
            }
        }

        // Reports the active extraction point, its goal and the value already inside it.
        private bool TryGetActiveQuota(out ExtractionPoint point, out int goal, out int placed,
            out HashSet<GameObject> inside)
        {
            point = null;
            goal = 0;
            placed = 0;
            inside = new HashSet<GameObject>();

            RoundDirector director = RoundDirector.instance;
            if (director == null || !ReadGame(director, "extractionPointActive", false))
                return false;

            point = ReadGame<ExtractionPoint>(director, "extractionPointCurrent");
            if (point == null)
                return false;

            goal = ReadGame(point, "haulGoal", 0);
            if (goal <= 0)
                goal = ReadGame(director, "extractionHaulGoal", 0);

            double sum = 0;
            List<GameObject> haul = ReadGame<List<GameObject>>(director, "dollarHaulList");
            if (haul != null)
            {
                foreach (GameObject item in haul)
                {
                    if (item == null || !inside.Add(item))
                        continue;
                    ValuableObject valuable = item.GetComponent<ValuableObject>();
                    if (valuable != null)
                        sum += LootValue(valuable);
                }
            }
            placed = (int)sum;

            return goal > 0;
        }

        // Small / tiny valuable prefabs available to spawn, taken from the level's
        // valuable presets. Small items always fit inside the extraction acceptance frame.
        private static List<PrefabRef> GetSmallValuablePrefabs()
        {
            List<PrefabRef> result = new List<PrefabRef>();

            LevelValuables[] presets = Resources.FindObjectsOfTypeAll<LevelValuables>();
            if (presets != null)
            {
                foreach (LevelValuables preset in presets)
                {
                    if (preset == null)
                        continue;

                    if (preset.small != null)
                        result.AddRange(preset.small);
                    if (preset.tiny != null)
                        result.AddRange(preset.tiny);
                }
            }

            // Fall back to the director's own spawn pools if the level presets were empty.
            if (result.Count == 0)
            {
                ValuableDirector director = ValuableDirector.instance;
                if (director != null)
                {
                    List<PrefabRef> small = ReadGame<List<PrefabRef>>(director, "smallValuables");
                    List<PrefabRef> tiny = ReadGame<List<PrefabRef>>(director, "tinyValuables");
                    if (small != null) result.AddRange(small);
                    if (tiny != null) result.AddRange(tiny);
                }
            }

            result.RemoveAll(p => p == null || !p.IsValid());
            return result;
        }

        // A shared high-value preset so spawned items are worth enough to be accepted.
        private Value GetQuotaValuePreset(int value)
        {
            if (quotaValuePreset == null)
                quotaValuePreset = ScriptableObject.CreateInstance<Value>();

            quotaValuePreset.valueMin = value;
            quotaValuePreset.valueMax = value;
            return quotaValuePreset;
        }

        // Host only: spawns small, high-value valuables on the active extraction point
        // until its quota is covered. Replaces the old teleport, which could leave items
        // behind or have them destroyed in the acceptance frame.
        private void SpawnQuotaLoot()
        {
            RefreshHostState(true);
            if (!cachedHostOrSolo)
            {
                featureStatus = "Quota loot spawning is available only in host or solo mode.";
                return;
            }

            if (quotaSpawnRunning)
                return;

            if (!TryGetActiveQuota(out ExtractionPoint point, out int goal, out int placed, out _))
            {
                featureStatus = "No active extraction point. Activate one first.";
                return;
            }

            int need = goal - placed;
            if (need <= 0)
            {
                featureStatus = "The quota is already covered.";
                return;
            }

            List<PrefabRef> prefabs = GetSmallValuablePrefabs();
            if (prefabs.Count == 0)
            {
                featureStatus = "No small valuables available to spawn on this level.";
                return;
            }

            // A few generous items so the quota is always met, with a little headroom.
            int perItem = Mathf.Max(1000, need / 8 + 250);
            int items = Mathf.Clamp(Mathf.CeilToInt((float)need / perItem), 1, 40);
            int valuePer = Mathf.CeilToInt((float)need / items) + 200;

            Transform platform = ReadGame<Transform>(point, "platform");
            if (platform == null)
                platform = point.transform;

            quotaSpawnRunning = true;
            StartCoroutine(SpawnQuotaRoutine(platform, prefabs, items, valuePer));
            featureStatus = "Spawning " + items + " high-value items for the $" + need + " quota.";
        }

        // Spawns the items one by one on the platform so they do not overlap and break.
        private IEnumerator SpawnQuotaRoutine(
            Transform platform, List<PrefabRef> prefabs, int items, int valuePer)
        {
            WaitForSeconds pause = new WaitForSeconds(0.18f);
            Value preset = GetQuotaValuePreset(valuePer);
            int spawned = 0;

            for (int i = 0; i < items; i++)
            {
                PrefabRef prefab = prefabs[i % prefabs.Count];
                if (prefab == null || !prefab.IsValid())
                    continue;

                int ring = i / 4;
                float angle = (i % 4) * (Mathf.PI * 0.5f);
                Vector3 flat = new Vector3(
                    Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * (0.45f + ring * 0.15f);
                Vector3 position = platform.position + flat + Vector3.up * (0.35f + ring * 0.25f);

                GameObject obj = null;
                try
                {
                    if (SemiFunc.IsMultiplayer())
                        obj = PhotonNetwork.InstantiateRoomObject(
                            prefab.ResourcePath, position, Quaternion.identity, 0, null);
                    else
                        obj = prefab.Prefab != null
                            ? UnityEngine.Object.Instantiate(prefab.Prefab, position, Quaternion.identity)
                            : null;
                }
                catch (Exception ex)
                {
                    Debug.LogWarning("[IW] Quota spawn: " + ex.Message);
                    continue;
                }

                if (obj == null)
                    continue;

                ValuableObject valuable = obj.GetComponent<ValuableObject>();
                if (valuable != null)
                {
                    // Let the game's own spawn logic use our high preset, and also
                    // re-assert the value after it settles so the item is accepted.
                    valuable.valuePreset = preset;
                    StartCoroutine(SetQuotaValueRoutine(valuable, valuePer));
                }

                spawned++;
                yield return pause;
            }

            quotaSpawnRunning = false;
            featureStatus = "Spawned " + spawned + " high-value items on the extraction point.";
        }

        // The game assigns a value on spawn; override it once that settles so the item
        // is always accepted, then re-assert in case the game re-runs its own setter.
        private IEnumerator SetQuotaValueRoutine(ValuableObject valuable, int value)
        {
            yield return new WaitForSeconds(0.7f);
            WriteGame(valuable, "dollarValueCurrent", (float)value);
            WriteGame(valuable, "dollarValueOriginal", (float)value);
            WriteGame(valuable, "dollarValueSet", true);
            yield return new WaitForSeconds(0.7f);
            WriteGame(valuable, "dollarValueCurrent", (float)value);
            WriteGame(valuable, "dollarValueOriginal", (float)value);
        }

        // Host only: sets the run currency to the exact number typed by the user.
        private void SetMoneyExact()
        {
            RefreshHostState(true);
            if (!cachedHostOrSolo)
            {
                featureStatus = "Setting run currency is available only in host or solo mode.";
                return;
            }

            if (!long.TryParse((setMoneyInput ?? "").Trim(), out long parsed) || parsed < 0)
            {
                featureStatus = "Invalid amount for Set Money.";
                return;
            }

            int amount = (int)Math.Min(parsed, int.MaxValue);
            try
            {
                SemiFunc.StatSetRunCurrency(amount);
                if (CurrencyUI.instance != null)
                    CurrencyUI.instance.FetchCurrency();
                featureStatus = "Balance set to $" + amount + ".";
            }
            catch
            {
                featureStatus = "Failed to set money through the run currency API.";
            }
        }

        // Economy Hero card: prominent level loot total, cart haul and extraction quota bar.
        private void DrawLootCard(Rect card)
        {
            RefreshLootTotals();

            // Everything below is display-only; the quota lookup walks the haul list.
            if (!IsRepaintEvent())
                return;

            EnsureEconomyStyles();
            DrawCard(card, "LOOT VALUE");

            Color previous = GUI.color;
            float uiAlpha = previous.a;
            Color muted = UIThemeStyleRender.TextMuted;
            Color header = UIThemeStyleRender.TextHeader;
            Color mutedTint = new Color(muted.r, muted.g, muted.b, muted.a * uiAlpha);
            Color headerTint = new Color(header.r, header.g, header.b, header.a * uiAlpha);
            float x = card.x + 12f;
            float width = card.width - 24f;
            string numFmt = Loc.T("N0");

            // Hero caption + primary level loot value.
            GUI.color = mutedTint;
            GUI.Label(
                new Rect(x, card.y + 32f, width, 13f),
                Loc.T("ON LEVEL") + " · " + lootLevelCount + " " + Loc.T("items"),
                economyCaptionStyle
            );

            GUI.color = headerTint;
            GUI.Label(
                new Rect(x, card.y + 44f, width, 26f),
                "$" + lootLevelValue.ToString(numFmt),
                economyHeroStyle
            );

            // Secondary row: loot currently in carts.
            float cartsY = card.y + 73f;
            GUI.color = mutedTint;
            GUI.Label(
                new Rect(x, cartsY, width * 0.54f, 16f),
                Loc.T("IN CARTS") + " (" + lootCartCount + ")",
                economyCaptionStyle
            );

            GUI.color = headerTint;
            GUI.Label(
                new Rect(x + width * 0.44f, cartsY, width * 0.56f, 16f),
                "$" + lootCartValue.ToString(numFmt),
                economyRightValueStyle
            );

            // Tertiary row: active extraction point quota + slim Liquid Glass progress bar.
            bool active = TryGetActiveQuota(out _, out int goal, out int placed, out _);
            float extractY = card.y + 92f;
            GUI.color = mutedTint;
            GUI.Label(
                new Rect(x, extractY, width * 0.44f, 16f),
                Loc.T("EXTRACTION"),
                economyCaptionStyle
            );

            GUI.color = active ? headerTint : mutedTint;
            string quotaText = active
                ? "$" + placed.ToString(numFmt) + " / $" + goal.ToString(numFmt)
                : Loc.T("No active point");
            GUI.Label(
                new Rect(x + width * 0.40f, extractY, width * 0.60f, 16f),
                quotaText,
                economyRightValueStyle
            );

            Rect barTrack = new Rect(x, card.yMax - 12f, width, 4f);
            GUI.color = new Color(1f, 1f, 1f, 0.08f * uiAlpha);
            GUI.DrawTexture(barTrack, Texture2D.whiteTexture, ScaleMode.StretchToFill, true);

            if (active && goal > 0)
            {
                float progress = Mathf.Clamp01((float)placed / goal);
                if (progress > 0.001f)
                {
                    Color accent = UIThemeStyleRender.Accent;
                    GUI.color = new Color(accent.r, accent.g, accent.b, 0.90f * uiAlpha);
                    GUI.DrawTexture(
                        new Rect(barTrack.x, barTrack.y, Mathf.Max(2f, barTrack.width * progress), barTrack.height),
                        Texture2D.whiteTexture,
                        ScaleMode.StretchToFill,
                        true
                    );
                }
            }

            GUI.color = previous;
        }
    }
}
