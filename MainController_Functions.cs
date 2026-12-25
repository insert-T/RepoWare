using HarmonyLib;
using Insightware;
using Photon.Pun;
using RepoInsighware.Design;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using UnityEngine;
using UnityEngine.Rendering;

namespace RepoInsighware
{
    public partial class MainController
    {
        private const float PlayerRefreshInterval = 0.50f;
        private const float HostRefreshInterval = 1.00f;

        // ============================================================
        // LOCAL PLAYER / HOST CACHE
        // ============================================================

        // Camera.main resolves through a tag lookup, and the overlays, the chams and the
        // camera features all asked for it every frame. The result is cached briefly.
        private static Camera cachedMainCamera;
        private static float cachedMainCameraExpire;

        private static Camera GetCachedMainCamera()
        {
            if (cachedMainCamera != null && Time.unscaledTime < cachedMainCameraExpire)
                return cachedMainCamera;

            cachedMainCamera = Camera.main;
            cachedMainCameraExpire = Time.unscaledTime + 0.5f;
            return cachedMainCamera;
        }

        // Same rule as before: the game director's camera wins, Camera.main is the fallback.
        private static Camera espCameraFrameCache;
        private static int espCameraFrame = -1;

        // Resolved once per frame: every overlay, both chams passes and the camera
        // features share the same result instead of repeating the director/tag lookup.
        private static Camera GetEspCamera()
        {
            int frame = Time.frameCount;
            if (frame == espCameraFrame && espCameraFrameCache != null)
                return espCameraFrameCache;

            Camera result = null;
            GameDirector director = GameDirector.instance;
            if (director != null && director.MainCamera != null)
                result = director.MainCamera;
            else
                result = GetCachedMainCamera();

            espCameraFrame = frame;
            espCameraFrameCache = result;
            return result;
        }

        // Per-frame camera basis. Everything below uses only Transform / Vector3 / Mathf,
        // no extra Unity types (keeps the project free of new assembly references).
        private static Camera camBasisCamera;
        private static int camBasisFrame = -1;
        private static Vector3 camBasisPos, camBasisFwd, camBasisRight, camBasisUp;
        private static float camBasisTanH, camBasisTanV, camBasisNormH, camBasisNormV;

        private static void EnsureCameraBasis(Camera cam)
        {
            if (Time.frameCount == camBasisFrame && camBasisCamera == cam)
                return;

            Transform t = cam.transform;
            SetCameraBasis(cam, t.position, t.rotation);
        }

        private static void SetCameraBasis(Camera cam, Vector3 position, Quaternion rotation)
        {
            camBasisPos = position;
            camBasisFwd = rotation * Vector3.forward;
            camBasisRight = rotation * Vector3.right;
            camBasisUp = rotation * Vector3.up;

            float tanV = Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad);
            float tanH = tanV * cam.aspect;
            camBasisTanV = tanV;
            camBasisTanH = tanH;
            camBasisNormV = 1f / Mathf.Sqrt(1f + tanV * tanV);
            camBasisNormH = 1f / Mathf.Sqrt(1f + tanH * tanH);
            camBasisCamera = cam;
            camBasisFrame = Time.frameCount;
        }

        // Chams fill the basis in LateUpdate. The game may still move the camera after that, so
        // the overlays read it again: a label must use the pose its frame was rendered with.
        private static void InvalidateCameraBasis()
        {
            camBasisFrame = -1;
        }

        // Managed equivalent of Camera.WorldToViewportPoint (perspective camera):
        // z <= 0 means behind the camera.
        private static Vector3 EspWorldToViewport(Camera cam, Vector3 w)
        {
            EnsureCameraBasis(cam);

            Vector3 d = w - camBasisPos;
            float z = Vector3.Dot(d, camBasisFwd);
            if (z <= 0.0001f)
                return new Vector3(0f, 0f, -1f);

            float x = Vector3.Dot(d, camBasisRight) / (z * camBasisTanH);
            float y = Vector3.Dot(d, camBasisUp) / (z * camBasisTanV);
            return new Vector3(x * 0.5f + 0.5f, y * 0.5f + 0.5f, z);
        }

        // IMGUI calls OnGUI for Layout, input and Repaint events. The overlays only
        // produce pixels on Repaint, so every other pass can return immediately.
        private static bool EspShouldDraw()
        {
            Event e = Event.current;
            return e == null || e.type == EventType.Repaint;
        }

        // Its own timer: sharing playerRefreshTimer made the two refreshes reset each other,
        // so the player list was updated irregularly.
        private float localPlayerTimer;
        private float localPlayerSearchTime;

        private void RefreshLocalPlayer(bool force)
        {
            if (!force)
            {
                localPlayerTimer -= Time.unscaledDeltaTime;
                if (localPlayerTimer > 0f && localPlayer != null)
                    return;
            }

            localPlayerTimer = PlayerRefreshInterval;

            PlayerAvatar candidate = PlayerAvatar.instance;

            if (candidate == null && !force && Time.unscaledTime < localPlayerSearchTime)
            {
                // No local player right now (menu, loading). PlayerAvatar.instance is still
                // checked every frame; only the scene-wide fallback search is rate limited.
                // It used to run on every call, i.e. at least once per frame.
                if (localPlayer == null)
                    localSteamId = string.Empty;
                return;
            }

            if (candidate == null)
            {
                localPlayerSearchTime = Time.unscaledTime + PlayerRefreshInterval;

                if (playerIsLocalField == null)
                {
                    playerIsLocalField = typeof(PlayerAvatar).GetField(
                        "isLocal",
                        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
                    );
                }

                List<PlayerAvatar> avatars = scenePlayers.Get();
                for (int i = 0; i < avatars.Count; i++)
                {
                    PlayerAvatar avatar = avatars[i];
                    if (avatar == null || playerIsLocalField == null)
                        continue;

                    try
                    {
                        if (playerIsLocalField.FieldType == typeof(bool) &&
                            (bool)playerIsLocalField.GetValue(avatar))
                        {
                            candidate = avatar;
                            break;
                        }
                    }
                    catch { }
                }
            }

            if (candidate == localPlayer && !string.IsNullOrEmpty(localSteamId))
                return;

            localPlayer = candidate;
            localSteamId = string.Empty;

            if (localPlayer != null)
            {
                try
                {
                    localSteamId = SemiFunc.PlayerGetSteamID(localPlayer);
                }
                catch (Exception ex)
                {
                    featureStatus = "Player ID error: " + ex.Message;
                }
            }
        }

        private void RefreshHostState(bool force)
        {
            if (!force)
            {
                hostRefreshTimer -= Time.unscaledDeltaTime;
                if (hostCacheReady && hostRefreshTimer > 0f)
                    return;
            }

            hostRefreshTimer = HostRefreshInterval;

            try
            {
                cachedHostOrSolo = SemiFunc.IsMasterClientOrSingleplayer();
                hostCacheReady = true;
            }
            catch
            {
                cachedHostOrSolo = false;
                hostCacheReady = true;
            }
        }

        // ============================================================
        // CONTINUOUS FEATURES
        // ============================================================

        // ------------------------------------------------------------
        // No Aggro, active part: the Harmony hooks only block NEW targeting. Enemies that
        // already chase, or pick targets through their own state code, are suppressed here
        // by repeatedly calling the game's own Enemy.DisableChase / EnemyVision.DisableVision.
        // Host / solo only.
        // ------------------------------------------------------------
        private const float NoAggroTickInterval = 0.25f;
        private const float NoAggroDisableTime = 1f;
        private float noAggroTimer;
        private static readonly object[] noAggroArgs = { NoAggroDisableTime };
        private bool noAggroReflectionReady;
        private static MethodInfo noAggroDisableChase;
        private static MethodInfo noAggroDisableVision;
        private static FieldInfo noAggroVisionField;
        private static Action<Enemy, float> noAggroDisableChaseAction;
        private static Action<EnemyVision, float> noAggroDisableVisionAction;
        private static Func<Enemy, EnemyVision> noAggroVisionGetter;

        private void EnemyNoAggroTick()
        {
            if (!enemyNoAggro || !cachedHostOrSolo)
                return;

            noAggroTimer -= Time.unscaledDeltaTime;
            if (noAggroTimer > 0f)
                return;
            noAggroTimer = NoAggroTickInterval;

            EnemyDirector director = EnemyDirector.instance;
            if (director == null || director.enemiesSpawned == null)
                return;

            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            if (!noAggroReflectionReady)
            {
                noAggroReflectionReady = true;
                noAggroDisableChase = typeof(Enemy).GetMethod("DisableChase", flags, null, new[] { typeof(float) }, null);
                noAggroDisableVision = typeof(EnemyVision).GetMethod("DisableVision", flags, null, new[] { typeof(float) }, null);
                foreach (FieldInfo f in typeof(Enemy).GetFields(flags))
                {
                    if (f.FieldType == typeof(EnemyVision))
                    {
                        noAggroVisionField = f;
                        break;
                    }
                }

                noAggroDisableChaseAction = FastAccess.FloatAction<Enemy>(noAggroDisableChase);
                noAggroDisableVisionAction = FastAccess.FloatAction<EnemyVision>(noAggroDisableVision);
                noAggroVisionGetter = FastAccess.Getter<Enemy, EnemyVision>(noAggroVisionField);

                UnityEngine.Debug.Log("[NoAggro] active suppression: DisableChase=" + (noAggroDisableChase != null) +
                    ", DisableVision=" + (noAggroDisableVision != null) +
                    ", Enemy.vision field=" + (noAggroVisionField != null ? noAggroVisionField.Name : "none"));
            }

            for (int i = 0; i < director.enemiesSpawned.Count; i++)
            {
                EnemyParent parent = director.enemiesSpawned[i];
                if (parent == null || parent.EnableObject == null || !parent.EnableObject.activeInHierarchy)
                    continue;

                Enemy enemy = GetEnemyFromParent(parent);
                if (enemy == null)
                    continue;

                try
                {
                    if (noAggroDisableChaseAction != null)
                        noAggroDisableChaseAction(enemy, NoAggroDisableTime);
                    else if (noAggroDisableChase != null)
                        noAggroDisableChase.Invoke(enemy, noAggroArgs);

                    if (noAggroDisableVisionAction != null && noAggroVisionGetter != null)
                    {
                        EnemyVision fastVision = noAggroVisionGetter(enemy);
                        if (fastVision != null)
                            noAggroDisableVisionAction(fastVision, NoAggroDisableTime);
                    }
                    else if (noAggroDisableVision != null && noAggroVisionField != null)
                    {
                        object vision = noAggroVisionField.GetValue(enemy);
                        if (vision != null)
                            noAggroDisableVision.Invoke(vision, noAggroArgs);
                    }
                }
                catch { }
            }
        }

        private static bool headBatteryFieldsResolved;
        private static FieldInfo headEnergyField;
        private static FieldInfo headEnergyEnoughField;
        private static readonly object BoxedHeadEnergy = 9999f;
        private static readonly object BoxedTrue = true;

        private void ApplyContinuousFeatures()
        {
            EnemyNoAggroTick();
            TeamAssistTick();

            if (localPlayer == null)
                return;

            PlayerHealth health = localPlayer.playerHealth;
            PhysGrabber grabber = localPlayer.physGrabber;

            if (invincible && health != null)
                health.InvincibleSet(1f);

            // Unlimited Range is implemented purely by the grab patches below
            // (IW_PhysGrabLogicPatch / IW_PhysGrabRayCheckPatch extend grabRange
            // and IW_PhysicsRaycastPatch extends every Physics.Raycast), so the
            // reach is already unlimited. This method must NOT touch
            // OverrideGrabDistance / OverrideMinimumGrabDistance any more:
            // overriding the HOLD distance to 999999 parked the hold point far
            // in front of the camera, so every grabbed (or just touched) item
            // was pushed forward forever, and a minimum hold distance of 0 let
            // point-blank items clip into the player and get shoved by the
            // collision solver. With the overrides gone, reach stays unlimited
            // while holding and dropping items behave exactly like vanilla.

            if (highStrength)
            {
                if (!cachedHostOrSolo)
                {
                    highStrength = false;
                    featureStatus = "High Strength is available only in host or solo mode.";
                }
                else if (grabber != null)
                {
                    grabber.OverrideGrabStrength(999999f, 1f);
                }
            }

            if (noOverload && grabber != null)
                grabber.OverrideOverchargeDisable(1f);

            if (infiniteDeadHeadBattery)
            {
                try
                {
                    SpectateCamera camera = SpectateCamera.instance;
                    if (camera != null)
                    {
                        if (!headBatteryFieldsResolved)
                        {
                            headBatteryFieldsResolved = true;
                            headEnergyField = InsightwarePatchUtil.FindField(typeof(SpectateCamera), "headEnergy");
                            headEnergyEnoughField = InsightwarePatchUtil.FindField(typeof(SpectateCamera), "headEnergyEnough");
                        }

                        if (headEnergyField != null)
                            headEnergyField.SetValue(camera, BoxedHeadEnergy);
                        if (headEnergyEnoughField != null)
                            headEnergyEnoughField.SetValue(camera, BoxedTrue);
                    }
                }
                catch { }
            }

            ApplyCameraFeatures();
            ApplyFlashlightSettings();
        }

        private void RestoreContinuousFeatures()
        {
            invincible = false;
            unlimitedGrabDistance = false;
            highStrength = false;
            noOverload = false;

            RestoreCameraState();
            CleanupFlashlights();
        }

        // ============================================================
        // MONEY ACTIONS
        // ============================================================

        private bool TryParseMoneyAmount(string input, out int amount)
        {
            amount = 0;

            if (string.IsNullOrWhiteSpace(input))
                return false;

            long parsed;
            if (!long.TryParse(input.Trim(), out parsed))
                return false;

            if (parsed <= 0)
                return false;

            amount = (int)Math.Min(parsed, int.MaxValue);
            return amount > 0;
        }

        private void AddMoneyFromRoundEndLogic()
        {
            RefreshHostState(true);
            if (!cachedHostOrSolo)
            {
                featureStatus = "Adding run currency is available only in host or solo mode.";
                return;
            }

            int amount;
            if (!TryParseMoneyAmount(addMoneyInput, out amount))
            {
                featureStatus = "Invalid amount for Add Money.";
                return;
            }

            try
            {
                // Use the same path the game uses when a round ends:
                // current run currency -> reward addition -> StatSetRunCurrency -> UI refresh.
                int runCurrencyBefore = SemiFunc.StatGetRunCurrency();
                long newCurrencyLong = (long)runCurrencyBefore + amount;
                int newCurrency = (int)Math.Min(newCurrencyLong, int.MaxValue);

                SemiFunc.StatSetRunCurrency(newCurrency);

                if (CurrencyUI.instance != null)
                    CurrencyUI.instance.FetchCurrency();

                featureStatus = "Added $" + amount + ". Balance: $" + newCurrency + ".";
            }
            catch
            {
                featureStatus = "Failed to add money through the run currency API.";
            }
        }

        private void RemoveMoneyFromRoundEndLogic()
        {
            RefreshHostState(true);
            if (!cachedHostOrSolo)
            {
                featureStatus = "Removing run currency is available only in host or solo mode.";
                return;
            }

            int amount;
            if (!TryParseMoneyAmount(removeMoneyInput, out amount))
            {
                featureStatus = "Invalid amount for Remove Money.";
                return;
            }

            try
            {
                // The built-in shop logic uses the same StatGet/StatSet API.
                int currentCurrency = SemiFunc.StatGetRunCurrency();
                int newCurrency = Mathf.Max(0, currentCurrency - amount);

                SemiFunc.StatSetRunCurrency(newCurrency);

                if (CurrencyUI.instance != null)
                    CurrencyUI.instance.FetchCurrency();

                featureStatus = "Removed $" + (currentCurrency - newCurrency) + ". Balance: $" + newCurrency + ".";
            }
            catch
            {
                featureStatus = "Failed to remove money through the run currency API.";
            }
        }

        // ============================================================
        // HEALTH / MOVEMENT / GRAB ACTIONS
        // ============================================================

        public bool IsLocalPlayer(PlayerAvatar avatar)
        {
            return avatar != null && (avatar == localPlayer || IsAvatarLocalByField(avatar));
        }

        public bool IsLocalHealth(PlayerHealth health)
        {
            return localPlayer != null && localPlayer.playerHealth == health;
        }

        private static bool IsAvatarLocalByField(PlayerAvatar avatar)
        {
            if (avatar == null)
                return false;

            if (playerIsLocalField == null)
            {
                playerIsLocalField = typeof(PlayerAvatar).GetField(
                    "isLocal",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            }

            try
            {
                return playerIsLocalField != null && playerIsLocalField.FieldType == typeof(bool) &&
                       (bool)playerIsLocalField.GetValue(avatar);
            }
            catch
            {
                return false;
            }
        }

        private void HealLocalPlayerToMax()
        {
            RefreshLocalPlayer(true);

            if (localPlayer == null || localPlayer.playerHealth == null)
            {
                featureStatus = "Local player not found.";
                return;
            }

            try
            {
                int maxHealth = 0;
                if (StatsManager.instance != null && !string.IsNullOrEmpty(localSteamId))
                    maxHealth = StatsManager.instance.GetPlayerMaxHealth(localSteamId);

                if (maxHealth <= 0)
                    maxHealth = 99999;

                localPlayer.playerHealth.Heal(maxHealth, true);
                featureStatus = "Healed to maximum health.";
            }
            catch (Exception ex)
            {
                featureStatus = "Heal: " + ex.Message;
            }
        }

        private void ApplyManualTumble()
        {
            RefreshLocalPlayer(true);
            PlayerTumble tumble = GetPlayerTumble(localPlayer);
            if (tumble == null)
            {
                featureStatus = "Local PlayerTumble not found.";
                return;
            }

            try
            {
                tumble.TumbleRequest(true, true);
                featureStatus = "Manual tumble triggered.";
            }
            catch (Exception ex)
            {
                featureStatus = "Tumble: " + ex.Message;
            }
        }

        // ============================================================
        // PLAYER TAB ACTIONS (legacy selected-index based)
        // ============================================================

        private void HealSelectedPlayer()
        {
            if (!cachedHostOrSolo)
            {
                featureStatus = "Healing other players is available only in host or solo mode.";
                return;
            }

            PlayerAvatar player = GetSelectedPlayer();
            PlayerHealth health = ResolvePlayerHealth(player);
            if (player == null || health == null)
            {
                featureStatus = player == null
                    ? "Selected player is no longer available. Refresh the Players list."
                    : "Player health component not found: " + GetPlayerDisplayName(player) + ".";
                return;
            }

            try
            {
                health.Heal(99999, true);
                featureStatus = "Player healed: " + GetPlayerDisplayName(player) + ".";
            }
            catch (Exception ex)
            {
                featureStatus = "Heal: " + ex.Message;
            }
        }

        private void TeleportToSelectedPlayer()
        {
            PlayerAvatar player = GetSelectedPlayer();
            Transform targetTransform = ResolvePlayerTransform(player);
            if (player == null || targetTransform == null)
            {
                featureStatus = "Selected player is no longer available. Refresh the Players list.";
                RefreshPlayers();
                return;
            }

            RefreshLocalPlayer(true);
            Transform localTransform = ResolvePlayerTransform(localPlayer);
            if (localTransform == null)
            {
                featureStatus = "Local player transform not found.";
                return;
            }

            try
            {
                localTransform.position = targetTransform.position;
                featureStatus = "Teleported to: " + GetPlayerDisplayName(player) + ".";
            }
            catch (Exception ex)
            {
                featureStatus = "Teleport: " + ex.Message;
            }
        }

        // ============================================================
        // PLAYER TAB ACTIONS (direct player param)
        // ============================================================

        private void HealPlayerDirect(PlayerAvatar player)
        {
            if (!cachedHostOrSolo)
            {
                featureStatus = "Healing other players is available only in host or solo mode.";
                return;
            }

            PlayerHealth health = ResolvePlayerHealth(player);
            if (player == null || health == null)
            {
                featureStatus = player == null
                    ? "Selected player is no longer available. Refresh the Players list."
                    : "Player health component not found: " + GetPlayerDisplayName(player) + ".";
                return;
            }

            try
            {
                health.Heal(99999, true);
                featureStatus = "Player healed: " + GetPlayerDisplayName(player) + ".";
            }
            catch (Exception ex)
            {
                featureStatus = "Heal: " + ex.Message;
            }
        }

        private void RevivePlayerDirect(PlayerAvatar player)
        {
            if (!cachedHostOrSolo)
            {
                featureStatus = "Reviving players is available only in host or solo mode.";
                return;
            }

            if (player == null)
            {
                featureStatus = "Player not found.";
                return;
            }

            try
            {
                player.Revive(false);
                featureStatus = "Player revived: " + GetPlayerDisplayName(player) + ".";
            }
            catch (Exception ex)
            {
                featureStatus = "Revive: " + ex.Message;
            }
        }

        private void KillPlayerDirect(PlayerAvatar player)
        {
            if (!cachedHostOrSolo)
            {
                featureStatus = "Killing players is available only in host or solo mode.";
                return;
            }

            if (player == null)
            {
                featureStatus = "Player not found.";
                return;
            }

            try
            {
                player.PlayerDeath(-1);
                featureStatus = "Player killed: " + GetPlayerDisplayName(player) + ".";
            }
            catch (Exception ex)
            {
                featureStatus = "Kill: " + ex.Message;
            }
        }

        private void TeleportToPlayerDirect(PlayerAvatar player)
        {
            Transform targetTransform = ResolvePlayerTransform(player);
            if (player == null || targetTransform == null)
            {
                featureStatus = "Selected player is no longer available. Refresh the Players list.";
                RefreshPlayers();
                return;
            }

            RefreshLocalPlayer(true);
            Transform localTransform = ResolvePlayerTransform(localPlayer);
            if (localTransform == null)
            {
                featureStatus = "Local player transform not found.";
                return;
            }

            try
            {
                localTransform.position = targetTransform.position;
                featureStatus = "Teleported to: " + GetPlayerDisplayName(player) + ".";
            }
            catch (Exception ex)
            {
                featureStatus = "Teleport: " + ex.Message;
            }
        }

        // ============================================================
        // WORLD TAB ACTIONS
        // ============================================================

        private void TeleportAllItemsToPlayer()
        {
            if (!cachedHostOrSolo)
            {
                featureStatus = "Available only in host or solo mode.";
                return;
            }

            RefreshLocalPlayer(true);
            if (localPlayer == null || localPlayer.playerTransform == null)
            {
                featureStatus = "Local player not found.";
                return;
            }

            GameObject[] taggedItems;
            try
            {
                taggedItems = GameObject.FindGameObjectsWithTag("Phys Grab Object");
            }
            catch
            {
                featureStatus = "Tag 'Phys Grab Object' not found.";
                return;
            }

            Vector3 targetPos =
                localPlayer.playerTransform.position +
                localPlayer.playerTransform.forward * 2f;

            Quaternion targetRot = Quaternion.identity;

            int moved = 0;

            for (int i = 0; i < taggedItems.Length; i++)
            {
                GameObject root = taggedItems[i];
                if (root == null || !root.activeInHierarchy)
                    continue;

                PhysGrabObject phys = root.GetComponent<PhysGrabObject>();
                if (phys == null)
                    phys = root.GetComponentInChildren<PhysGrabObject>(true);
                if (phys == null)
                    continue;

                if (phys.grabbed)
                    continue;

                try
                {
                    phys.Teleport(targetPos, targetRot);
                    moved++;
                }
                catch { }
            }

            featureStatus = "Items teleported: " + moved + ".";
        }

        private void RemoveLookedAtObject()
        {
            if (!cachedHostOrSolo)
            {
                featureStatus = "Object removal is available only in host or solo mode.";
                return;
            }

            Camera cam = Camera.main;
            if (cam == null)
            {
                featureStatus = "Camera not found.";
                return;
            }

            Ray ray = new Ray(cam.transform.position, cam.transform.forward);
            RaycastHit hit;

            if (!Physics.Raycast(ray, out hit, 100f, ~0, QueryTriggerInteraction.Ignore))
            {
                featureStatus = "No object found in the crosshair.";
                return;
            }

            GameObject target = hit.collider.gameObject;

            if (target.GetComponentInParent<PlayerAvatar>() != null)
            {
                featureStatus = "Players cannot be removed with this tool.";
                return;
            }

            if (target.GetComponentInParent<EnemyParent>() != null)
            {
                featureStatus = "Enemies cannot be removed with this tool.";
                return;
            }

            PhysGrabObject phys = target.GetComponentInParent<PhysGrabObject>();
            if (phys == null)
            {
                featureStatus = "The target is not a PhysGrabObject.";
                return;
            }

            try
            {
                phys.DestroyPhysGrabObject();
                featureStatus = "Object removed: " + phys.gameObject.name + ".";
            }
            catch (Exception ex)
            {
                featureStatus = "Remove: " + ex.Message;
            }
        }

        // ============================================================
        // UPGRADES
        // ============================================================

        private void ApplyUpgrade(int upgradeId, string label)
        {
            RefreshLocalPlayer(true);

            if (localPlayer == null || string.IsNullOrEmpty(localSteamId))
            {
                featureStatus = "Local player not found.";
                return;
            }

            PunManager pun = PunManager.instance;
            if (pun == null)
            {
                featureStatus = "PunManager has not been initialized yet.";
                return;
            }

            string methodName;
            switch (upgradeId)
            {
                case 0: methodName = "UpgradePlayerHealth"; break;
                case 1: methodName = "UpgradePlayerEnergy"; break;
                case 2: methodName = "UpgradePlayerExtraJump"; break;
                case 3: methodName = "UpgradeMapPlayerCount"; break;
                case 4: methodName = "UpgradePlayerTumbleLaunch"; break;
                case 5: methodName = "UpgradePlayerTumbleClimb"; break;
                case 6: methodName = "UpgradeDeathHeadBattery"; break;
                case 7: methodName = "UpgradePlayerTumbleWings"; break;
                case 8: methodName = "UpgradePlayerSprintSpeed"; break;
                case 9: methodName = "UpgradePlayerCrouchRest"; break;
                case 10: methodName = "UpgradePlayerGrabStrength"; break;
                case 11: methodName = "UpgradePlayerThrowStrength"; break;
                case 12: methodName = "UpgradePlayerGrabRange"; break;
                default:
                    featureStatus = "Unknown upgrade.";
                    return;
            }

            try
            {
                MethodInfo method = GetCachedUpgradeMethod(pun.GetType(), methodName);
                if (method == null)
                {
                    featureStatus = "The current game version does not contain method " + methodName + ".";
                    return;
                }

                ParameterInfo[] parameters = method.GetParameters();
                object[] args;

                if (parameters.Length == 2 &&
                    parameters[0].ParameterType == typeof(string) &&
                    parameters[1].ParameterType == typeof(int))
                {
                    args = new object[] { localSteamId, 1 };
                }
                else if (parameters.Length == 1 &&
                         parameters[0].ParameterType == typeof(string))
                {
                    args = new object[] { localSteamId };
                }
                else if (parameters.Length == 0)
                {
                    args = new object[0];
                }
                else
                {
                    featureStatus = "Unsupported method signature: " + methodName + ".";
                    return;
                }

                object result = method.Invoke(pun, args);
                featureStatus = "Applied: " + label + " (+1)" +
                    (result != null ? ". Result: " + result : ".");
            }
            catch (TargetInvocationException ex)
            {
                Exception inner = ex.InnerException ?? ex;
                featureStatus = "Upgrade " + label + ": " + inner.Message;
            }
            catch (Exception ex)
            {
                featureStatus = "Upgrade " + label + ": " + ex.Message;
            }
        }

        private void DowngradeUpgrade(int upgradeId, string label)
        {
            RefreshLocalPlayer(true);

            if (localPlayer == null || string.IsNullOrEmpty(localSteamId))
            {
                featureStatus = "Local player not found.";
                return;
            }

            PunManager pun = PunManager.instance;
            if (pun == null)
            {
                featureStatus = "PunManager has not been initialized yet.";
                return;
            }

            string methodName;
            switch (upgradeId)
            {
                case 0: methodName = "UpgradePlayerHealth"; break;
                case 1: methodName = "UpgradePlayerEnergy"; break;
                case 2: methodName = "UpgradePlayerExtraJump"; break;
                case 3: methodName = "UpgradeMapPlayerCount"; break;
                case 4: methodName = "UpgradePlayerTumbleLaunch"; break;
                case 5: methodName = "UpgradePlayerTumbleClimb"; break;
                case 6: methodName = "UpgradeDeathHeadBattery"; break;
                case 7: methodName = "UpgradePlayerTumbleWings"; break;
                case 8: methodName = "UpgradePlayerSprintSpeed"; break;
                case 9: methodName = "UpgradePlayerCrouchRest"; break;
                case 10: methodName = "UpgradePlayerGrabStrength"; break;
                case 11: methodName = "UpgradePlayerThrowStrength"; break;
                case 12: methodName = "UpgradePlayerGrabRange"; break;
                default:
                    featureStatus = "Unknown upgrade.";
                    return;
            }

            try
            {
                MethodInfo method = GetCachedUpgradeMethod(pun.GetType(), methodName);
                if (method == null)
                {
                    featureStatus = "The current game version does not contain method " + methodName + ".";
                    return;
                }

                ParameterInfo[] parameters = method.GetParameters();
                object[] args;

                if (parameters.Length == 2 &&
                    parameters[0].ParameterType == typeof(string) &&
                    parameters[1].ParameterType == typeof(int))
                {
                    args = new object[] { localSteamId, -1 };
                }
                else if (parameters.Length == 1 &&
                         parameters[0].ParameterType == typeof(string))
                {
                    args = new object[] { localSteamId };
                }
                else
                {
                    featureStatus = "Unsupported method signature for downgrade: " + methodName + ".";
                    return;
                }

                object result = method.Invoke(pun, args);
                featureStatus = "Downgraded: " + label + " (−1)" +
                    (result != null ? ". Result: " + result : ".");
            }
            catch (TargetInvocationException ex)
            {
                Exception inner = ex.InnerException ?? ex;
                featureStatus = "Downgrade " + label + ": " + inner.Message;
            }
            catch (Exception ex)
            {
                featureStatus = "Downgrade " + label + ": " + ex.Message;
            }
        }

        private MethodInfo GetCachedUpgradeMethod(Type ownerType, string methodName)
        {
            string cacheKey = ownerType.FullName + "::" + methodName;

            MethodInfo cached;
            if (cachedUpgradeMethods.TryGetValue(cacheKey, out cached))
                return cached;

            MethodInfo[] methods = ownerType.GetMethods(
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
            );

            for (int i = 0; i < methods.Length; i++)
            {
                MethodInfo candidate = methods[i];
                if (candidate.Name == methodName)
                {
                    cachedUpgradeMethods[cacheKey] = candidate;
                    return candidate;
                }
            }

            cachedUpgradeMethods[cacheKey] = null;
            return null;
        }

        // ============================================================
        // SHOP UPGRADES / MEDKITS
        // ============================================================

        private void ApplyPurchasedShopUpgrades()
        {
            RefreshLocalPlayer(true);
            if (localPlayer == null)
            {
                featureStatus = "Local player not found.";
                return;
            }

            ItemUpgrade[] upgrades = UnityEngine.Object.FindObjectsOfType<ItemUpgrade>();
            int viewId = -1;
            try { viewId = SemiFunc.PhotonViewIDPlayerAvatarLocal(); } catch { }

            int applied = 0;
            for (int i = 0; i < upgrades.Length; i++)
            {
                ItemUpgrade upgrade = upgrades[i];
                if (upgrade == null)
                    continue;

                ItemToggle itemToggle = GetMemberValue<ItemToggle>(upgrade, typeof(ItemUpgrade), "itemToggle");
                ItemAttributes itemAttributes = GetMemberValue<ItemAttributes>(upgrade, typeof(ItemUpgrade), "itemAttributes");
                bool isPlayerUpgrade = GetMemberBool(upgrade, typeof(ItemUpgrade), "isPlayerUpgrade");
                bool upgradeDone = GetMemberBool(upgrade, typeof(ItemUpgrade), "upgradeDone");
                if (itemToggle == null || itemAttributes == null || !isPlayerUpgrade || !upgradeDone)
                    continue;

                try
                {
                    itemToggle.ToggleItem(true, viewId);
                    applied++;
                }
                catch { }
            }

            featureStatus = "Applied shop/purchased upgrades: " + applied + ".";
        }

        private void ApplyMedkitToSelf()
        {
            RefreshLocalPlayer(true);
            if (localPlayer == null)
            {
                featureStatus = "Local player not found.";
                return;
            }

            ItemHealthPack[] packs = UnityEngine.Object.FindObjectsOfType<ItemHealthPack>();
            int viewId = -1;
            try { viewId = SemiFunc.PhotonViewIDPlayerAvatarLocal(); } catch { }

            for (int i = 0; i < packs.Length; i++)
            {
                ItemHealthPack pack = packs[i];
                if (pack == null)
                    continue;

                bool used = GetMemberBool(pack, typeof(ItemHealthPack), "used");
                ItemToggle itemToggle = GetMemberValue<ItemToggle>(pack, typeof(ItemHealthPack), "itemToggle");
                if (used || itemToggle == null)
                    continue;

                try
                {
                    itemToggle.ToggleItem(true, viewId);
                    featureStatus = "Medkit applied to self.";
                    return;
                }
                catch { }
            }

            featureStatus = "No unused medkit found.";
        }

        // Rebuilds the list of unused medkits in the level, nearest first.
        private void RefreshMedkitList()
        {
            medkitEntries.Clear();

            List<ItemHealthPack> packs = sceneMedkits.Get();
            if (packs.Count > 0)
            {
                PlayerAvatar local = localPlayer != null ? localPlayer : PlayerAvatar.instance;
                Camera cam = Camera.main;
                Vector3 origin = local != null
                    ? local.transform.position
                    : (cam != null ? cam.transform.position : Vector3.zero);

                for (int i = 0; i < packs.Count; i++)
                {
                    ItemHealthPack pack = packs[i];
                    if (pack == null || !pack.gameObject.activeInHierarchy)
                        continue;

                    if (GetMemberBool(pack, typeof(ItemHealthPack), "used"))
                        continue;

                    if (GetMemberValue<ItemToggle>(pack, typeof(ItemHealthPack), "itemToggle") == null)
                        continue;

                    ItemAttributes attributes =
                        GetMemberValue<ItemAttributes>(pack, typeof(ItemHealthPack), "itemAttributes");
                    if (attributes == null)
                        attributes = pack.GetComponent<ItemAttributes>();

                    medkitEntries.Add(new MedkitEntry
                    {
                        Pack = pack,
                        Name = GetItemDisplayName(pack.gameObject, attributes),
                        HealAmount = GetMemberFloat(pack, typeof(ItemHealthPack), "healAmount"),
                        Distance = Vector3.Distance(origin, pack.transform.position)
                    });
                }

                medkitEntries.Sort((a, b) => a.Distance.CompareTo(b.Distance));

                // Number identical names so every row is distinguishable ("Medkit #1", "Medkit #2").
                Dictionary<string, int> totals = new Dictionary<string, int>(StringComparer.Ordinal);
                for (int i = 0; i < medkitEntries.Count; i++)
                {
                    int total;
                    totals.TryGetValue(medkitEntries[i].Name, out total);
                    totals[medkitEntries[i].Name] = total + 1;
                }

                Dictionary<string, int> seen = new Dictionary<string, int>(StringComparer.Ordinal);
                for (int i = 0; i < medkitEntries.Count; i++)
                {
                    string baseName = medkitEntries[i].Name;
                    if (totals[baseName] < 2)
                        continue;

                    int index;
                    seen.TryGetValue(baseName, out index);
                    index++;
                    seen[baseName] = index;
                    medkitEntries[i].Name = baseName + " #" + index;
                }
            }

            // Keep the player's choice while it still exists, otherwise pick the nearest.
            bool stillThere = false;
            for (int i = 0; i < medkitEntries.Count; i++)
            {
                if (medkitEntries[i].Pack == selectedMedkit)
                {
                    stillThere = true;
                    break;
                }
            }

            if (!stillThere)
                selectedMedkit = medkitEntries.Count > 0 ? medkitEntries[0].Pack : null;
        }

        // Uses exactly the medkit the player picked in the list.
        private void UseSelectedMedkit()
        {
            RefreshLocalPlayer(true);
            if (localPlayer == null)
            {
                featureStatus = "Local player not found.";
                return;
            }

            ItemHealthPack pack = selectedMedkit;
            if (pack == null)
            {
                featureStatus = "No medkit selected.";
                return;
            }

            ItemToggle itemToggle = GetMemberValue<ItemToggle>(pack, typeof(ItemHealthPack), "itemToggle");
            if (GetMemberBool(pack, typeof(ItemHealthPack), "used") || itemToggle == null)
            {
                featureStatus = "The selected medkit is no longer available.";
                RefreshMedkitList();
                return;
            }

            int viewId = -1;
            try { viewId = SemiFunc.PhotonViewIDPlayerAvatarLocal(); } catch { }

            string name = "Medkit";
            for (int i = 0; i < medkitEntries.Count; i++)
            {
                if (medkitEntries[i].Pack == pack)
                {
                    name = medkitEntries[i].Name;
                    break;
                }
            }

            try
            {
                itemToggle.ToggleItem(true, viewId);
                featureStatus = name + " used.";
            }
            catch
            {
                featureStatus = "Failed to use the selected medkit.";
                return;
            }

            // Drop it from the list right away; the next refresh confirms the game state.
            medkitEntries.RemoveAll(entry => entry.Pack == pack);
            selectedMedkit = medkitEntries.Count > 0 ? medkitEntries[0].Pack : null;
            medkitRefreshTimer = 0.25f;
        }

        // ============================================================
        // ENEMY SPAWN / PLAYER CACHE
        // ============================================================

        private void RefreshEnemySpawnCatalog()
        {
            enemySpawnEntries.Clear();
            enemySpawnNames.Clear();

            EnemyDirector director = EnemyDirector.instance;
            if (director == null)
                return;

            AddEnemySetupList(director, "enemiesDifficulty1");
            AddEnemySetupList(director, "enemiesDifficulty2");
            AddEnemySetupList(director, "enemiesDifficulty3");

            if (selectedEnemySetupIndex >= enemySpawnEntries.Count)
                selectedEnemySetupIndex = Mathf.Max(0, enemySpawnEntries.Count - 1);
        }

        private void AddEnemySetupList(object owner, string fieldName)
        {
            FieldInfo field = FindInstanceFieldInHierarchy(owner.GetType(), fieldName);
            if (field == null)
                return;

            try
            {
                IEnumerable enumerable = field.GetValue(owner) as IEnumerable;
                if (enumerable == null)
                    return;

                foreach (object value in enumerable)
                {
                    EnemySetup setup = value as EnemySetup;
                    if (setup == null)
                        continue;

                    if (!ContainsEnemySetup(setup))
                    {
                        string displayName = CleanMonsterName(setup.name);
                        enemySpawnEntries.Add(setup);
                        enemySpawnNames.Add(displayName);
                    }
                }
            }
            catch { }
        }

        private bool ContainsEnemySetup(EnemySetup setup)
        {
            for (int i = 0; i < enemySpawnEntries.Count; i++)
            {
                if (enemySpawnEntries[i] == setup)
                    return true;
            }
            return false;
        }

        private void SpawnSelectedEnemy()
        {
            if (!cachedHostOrSolo)
            {
                featureStatus = "Enemy spawning is available only in host or solo mode.";
                return;
            }

            if (enemySpawnEntries.Count == 0)
            {
                RefreshEnemySpawnCatalog();
            }

            if (enemySpawnEntries.Count == 0)
            {
                featureStatus = "EnemySetup has not been found yet.";
                return;
            }

            EnemySetup setup = enemySpawnEntries[Mathf.Clamp(selectedEnemySetupIndex, 0, enemySpawnEntries.Count - 1)];
            LevelGenerator generator = LevelGenerator.Instance;
            if (generator == null)
                generator = UnityEngine.Object.FindObjectOfType<LevelGenerator>();

            if (generator == null)
            {
                featureStatus = "LevelGenerator not found.";
                return;
            }

            Vector3 spawnPosition;
            if (!TryGetEnemySpawnPosition(generator, out spawnPosition))
            {
                Camera cam = Camera.main;
                spawnPosition = cam != null
                    ? cam.transform.position + cam.transform.forward * 8f
                    : (localPlayer != null ? localPlayer.transform.position + Vector3.forward * 8f : Vector3.zero);
            }

            try
            {
                MethodInfo enemySpawn = FindMethod(generator.GetType(), "EnemySpawn", 2);
                if (enemySpawn == null)
                {
                    featureStatus = "EnemySpawn method not found.";
                    return;
                }

                enemySpawn.Invoke(generator, new object[] { setup, spawnPosition });
                featureStatus = "Enemy spawned: " + setup.name + ".";
            }
            catch (Exception ex)
            {
                featureStatus = "Enemy spawn: " + (ex.InnerException ?? ex).Message;
            }
        }

        private bool TryGetEnemySpawnPosition(LevelGenerator generator, out Vector3 result)
        {
            result = Vector3.zero;
            if (generator == null)
                return false;

            FieldInfo pointsField = FindInstanceFieldInHierarchy(generator.GetType(), "LevelPathPoints");
            if (pointsField == null)
                return false;

            try
            {
                IEnumerable points = pointsField.GetValue(generator) as IEnumerable;
                if (points == null)
                    return false;

                foreach (object point in points)
                {
                    Component component = point as Component;
                    if (component != null)
                    {
                        result = component.transform.position;
                        return true;
                    }
                }
            }
            catch { }

            return false;
        }

        // GameDirector.PlayerList is the primary source; the scene list only adds avatars that
        // are missing from it.
        private void RefreshPlayers()
        {
            playerEntries.Clear();

            RefreshLocalPlayer(false);

            GameDirector director = GameDirector.instance;
            if (director != null && director.PlayerList != null)
            {
                for (int i = 0; i < director.PlayerList.Count; i++)
                {
                    PlayerAvatar player = director.PlayerList[i];
                    if (player == null || IsLocalPlayer(player) || playerEntries.Contains(player))
                        continue;

                    playerEntries.Add(player);
                }
            }

            List<PlayerAvatar> avatars = scenePlayers.Get();
            for (int i = 0; i < avatars.Count; i++)
            {
                PlayerAvatar player = avatars[i];
                if (player == null || !player.gameObject.activeInHierarchy ||
                    IsLocalPlayer(player) || playerEntries.Contains(player))
                    continue;

                playerEntries.Add(player);
            }

            if (selectedPlayerIndex >= playerEntries.Count)
                selectedPlayerIndex = Mathf.Max(0, playerEntries.Count - 1);
        }

        private PlayerAvatar GetSelectedPlayer()
        {
            if (selectedPlayerIndex < 0 || selectedPlayerIndex >= playerEntries.Count)
                return null;

            PlayerAvatar player = playerEntries[selectedPlayerIndex];
            return player != null ? player : null;
        }

        // playerTransform can be unset on some PlayerAvatar instances even though
        // the Unity object itself is alive. Fall back to the component transform.
        private static Transform ResolvePlayerTransform(PlayerAvatar player)
        {
            if (player == null)
                return null;

            try
            {
                if (player.playerTransform != null)
                    return player.playerTransform;
            }
            catch { }

            try
            {
                return player.transform;
            }
            catch
            {
                return null;
            }
        }

        // PlayerHealth may be assigned on the avatar after initialization or live
        // below the avatar root. Resolve it instead of treating a null field as a
        // missing player.
        private static PlayerHealth ResolvePlayerHealth(PlayerAvatar player)
        {
            if (player == null)
                return null;

            try
            {
                if (player.playerHealth != null)
                    return player.playerHealth;
            }
            catch { }

            try
            {
                PlayerHealth health = player.GetComponent<PlayerHealth>();
                if (health != null)
                    return health;

                return player.GetComponentInChildren<PlayerHealth>(true);
            }
            catch
            {
                return null;
            }
        }

        private string GetPlayerDisplayName(PlayerAvatar player)
        {
            if (player == null)
                return "Player";

            try
            {
                string name = SemiFunc.PlayerGetName(player);
                if (!string.IsNullOrEmpty(name))
                    return name;
            }
            catch { }

            try
            {
                string reflectedName = ReadMemberString(player, "playerName");
                if (!string.IsNullOrEmpty(reflectedName))
                    return reflectedName;
            }
            catch { }

            return player.name;
        }

        private void TumbleSelectedPlayer()
        {
            if (!cachedHostOrSolo)
            {
                featureStatus = "This action is available only in host or solo mode.";
                return;
            }

            PlayerAvatar player = GetSelectedPlayer();
            PlayerTumble tumble = GetPlayerTumble(player);
            if (player == null || tumble == null)
            {
                featureStatus = player == null
                    ? "Selected player is no longer available. Refresh the Players list."
                    : "Player tumble component not found: " + GetPlayerDisplayName(player) + ".";
                return;
            }

            try
            {
                tumble.TumbleRequest(true, false);
                featureStatus = "Player tumbled: " + GetPlayerDisplayName(player) + ".";
            }
            catch (Exception ex)
            {
                featureStatus = "Tumble: " + ex.Message;
            }
        }

        private void KillSelectedPlayer()
        {
            if (!cachedHostOrSolo)
            {
                featureStatus = "Killing players is available only in host or solo mode.";
                return;
            }

            PlayerAvatar player = GetSelectedPlayer();
            if (player == null)
            {
                featureStatus = "Player not found.";
                return;
            }

            try
            {
                player.PlayerDeath(-1);
                featureStatus = "Player killed: " + GetPlayerDisplayName(player) + ".";
            }
            catch (Exception ex)
            {
                featureStatus = "Kill: " + ex.Message;
            }
        }

        private void ReviveSelectedPlayer()
        {
            if (!cachedHostOrSolo)
            {
                featureStatus = "Reviving players is available only in host or solo mode.";
                return;
            }

            PlayerAvatar player = GetSelectedPlayer();
            if (player == null)
            {
                featureStatus = "Player not found.";
                return;
            }

            try
            {
                player.Revive(false);
                featureStatus = "Player revived: " + GetPlayerDisplayName(player) + ".";
            }
            catch (Exception ex)
            {
                featureStatus = "Revive: " + ex.Message;
            }
        }

        private void SetVoiceMixer(bool deadPlayers)
        {
            RefreshLocalPlayer(true);
            PlayerVoiceChat voiceChat = GetMemberValue<PlayerVoiceChat>(localPlayer, typeof(PlayerAvatar), "voiceChat");
            if (localPlayer == null || voiceChat == null)
            {
                featureStatus = "Local voice chat not found.";
                return;
            }

            try
            {
                voiceChat.ToggleMixer(deadPlayers, false);
                featureStatus = deadPlayers ? "Voice chat mix: dead players." : "Voice chat mix: living players.";
            }
            catch (Exception ex)
            {
                featureStatus = "Voice chat: " + ex.Message;
            }
        }

        // Enhanced Vision post-processing state. Reflection is used so this remains
        // compatible with REPO builds that expose different post-processing packages.
        private readonly Dictionary<string, VisionOriginalValue> visionOriginalValues =
            new Dictionary<string, VisionOriginalValue>(StringComparer.Ordinal);
        private readonly HashSet<int> visionProcessedSettings = new HashSet<int>();
        private bool visionPostProcessingApplied;
        private bool visionScanCompleted;
        private float visionScanTimer;

        private const float VisionRescanInterval = 2f;

        // Finding the volumes walks the whole scene, so it runs once per level; the list is
        // re-applied every VisionRescanInterval. A volume that is switched on later is added
        // by a hook on its OnEnable (without the hook: a search every 15 s).
        private const float VisionVolumeSearchInterval = 15f;
        private static readonly List<Component> visionVolumes = new List<Component>();
        private int visionVolumeEpoch = -1;
        private float visionVolumeSearchTime;
        private static Harmony visionHarmony;
        private static bool visionVolumesHooked;

        // Post-processing effects that only obscure the view. Enhanced Vision turns
        // every one of them off for a clean, unobstructed picture.
        private static readonly string[] VisionDisableEffectNames =
        {
            "Vignette", "Bloom", "DepthOfField", "LensDistortion",
            "ChromaticAberration", "FilmGrain", "MotionBlur",
            "PaniniProjection", "Tonemapping", "AmbientOcclusion"
        };

        // Extra effects disabled only with "Don't Blind From Bright": the
        // blinding white / glare effects some rooms and events apply.
        private static readonly string[] VisionBrightEffectNames =
        {
            "LightLeak", "Anamorphic", "SunBeams", "LensFlare", "Glare", "Flash"
        };

        // How far the enhanced view reaches. "Remove Darkness Fully" (gear of
        // Enhanced Vision) pushes this far beyond the default.
        private float CurrentVisionDistance
        {
            get { return visionRemoveDarkness ? 120f : EnhancedVisionDistance; }
        }

        private void ApplyEnhancedVisionPostProcessing()
        {
            // Re-scan on a throttle rather than once: REPO can load extra volume
            // profiles mid-level (rooms, events), and we want every one of them cleared.
            // visionScanTimer holds the time of the next pass: this method is called from both
            // Update and LateUpdate, so subtracting deltaTime made the pass run too often.
            if (Time.unscaledTime < visionScanTimer)
                return;
            visionScanTimer = Time.unscaledTime + VisionRescanInterval;

            try
            {
                if (visionVolumeEpoch != sceneEpoch ||
                    (!visionVolumesHooked && Time.unscaledTime >= visionVolumeSearchTime))
                {
                    visionVolumeEpoch = sceneEpoch;
                    visionVolumeSearchTime = Time.unscaledTime + VisionVolumeSearchInterval;
                    FindVisionComponents();
                }

                bool applied = false;

                for (int i = 0; i < visionVolumes.Count; i++)
                {
                    Component component = visionVolumes[i];
                    if (component == null)
                        continue;

                    Type componentType = component.GetType();
                    if (!componentType.Name.Contains("Volume") &&
                        !componentType.Name.Contains("PostProcess"))
                        continue;

                    object profile = GetVisionMember(component, "profile");
                    if (profile == null)
                        profile = GetVisionMember(component, "sharedProfile");
                    if (profile == null)
                        continue;

                    object settingsObject = GetVisionMember(profile, "settings");
                    if (settingsObject == null)
                        settingsObject = GetVisionMember(profile, "components");
                    System.Collections.IEnumerable settings = settingsObject as System.Collections.IEnumerable;
                    if (settings == null)
                        continue;

                    foreach (object setting in settings)
                    {
                        if (setting == null)
                            continue;

                        string settingName = setting.GetType().Name;

                        // Kill every pure-obstruction effect.
                        for (int e = 0; e < VisionDisableEffectNames.Length; e++)
                        {
                            if (settingName.IndexOf(VisionDisableEffectNames[e], StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                SetVisionMember(setting, "active", false);
                                applied = true;
                                break;
                            }
                        }

                        // "Don't Blind From Bright" (Enhanced Vision gear): also
                        // switch off the glare / flash effects.
                        if (visionNoBlindBright)
                        {
                            for (int e = 0; e < VisionBrightEffectNames.Length; e++)
                            {
                                if (settingName.IndexOf(VisionBrightEffectNames[e], StringComparison.OrdinalIgnoreCase) >= 0)
                                {
                                    SetVisionMember(setting, "active", false);
                                    applied = true;
                                    break;
                                }
                            }
                        }

                        if (settingName.IndexOf("ColorGrading", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            settingName.IndexOf("ColorAdjustments", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            // Brighten and sharpen hard: a strong exposure lift plus
                            // contrast and saturation, and a neutral colour filter so any
                            // tint the game applies washes out to a clean, readable scene.
                            // Contrast and saturation come from the gear sliders; the
                            // two gear switches reshape the exposure: "Remove Darkness
                            // Fully" lifts it far beyond the default, "Don't Blind From
                            // Bright" caps it so nothing whites out.
                            float targetExposure = visionRemoveDarkness ? 2.4f
                                : (visionNoBlindBright ? 1.0f : 1.25f);
                            float targetExposure2 = visionRemoveDarkness ? 2.0f
                                : (visionNoBlindBright ? 0.6f : 1.0f);
                            float targetContrast = Mathf.Clamp(visionContrast, 0f, 50f);
                            float targetSaturation = Mathf.Clamp(visionSaturation, 0f, 50f);

                            AdjustVisionParameter(setting, "postExposure", targetExposure);
                            AdjustVisionParameter(setting, "exposure", targetExposure2);
                            AdjustVisionParameter(setting, "contrast", targetContrast);
                            AdjustVisionParameter(setting, "saturation", targetSaturation);
                            AdjustVisionParameter(setting, "hueShift", 0f);
                            SetVisionColorValue(setting, "colorFilter", new Color(1f, 1f, 1f, 1f));
                            applied = true;
                        }
                    }
                }

                if (applied)
                    visionScanCompleted = true;   // used only as a restore trigger
                visionPostProcessingApplied = applied;
            }
            catch
            {
                // Keep the rescan throttle after an unsuccessful scan.
            }
        }

        // Sets a Color-typed parameter (e.g. colorFilter) and records the original so it
        // can be restored when Enhanced Vision is turned off. Mirrors AdjustVisionParameter
        // but for Color values instead of floats.
        private void SetVisionColorValue(object setting, string name, Color color)
        {
            object parameter = GetVisionMember(setting, name);
            if (parameter == null)
                return;

            object current = GetVisionMember(parameter, "value");
            if (!(current is Color))
                return;

            SetVisionMember(parameter, "value", color);
        }

        // Component types whose name contains "Volume" / "PostProcess" are resolved once.
        // FindObjectsOfType<Component>() wrapped every component in the scene (thousands of
        // managed objects) on each retry; searching only these types is far cheaper.
        private static Type[] visionComponentTypes;

        private static void FindVisionComponents()
        {
            if (visionComponentTypes == null)
            {
                List<Type> found = new List<Type>();
                Assembly[] assemblies = AppDomain.CurrentDomain.GetAssemblies();
                for (int a = 0; a < assemblies.Length; a++)
                {
                    Assembly assembly = assemblies[a];
                    if (assembly == null || assembly.IsDynamic)
                        continue;

                    string assemblyName = assembly.GetName().Name;
                    if (!assemblyName.StartsWith("Assembly-CSharp", StringComparison.Ordinal) &&
                        !assemblyName.StartsWith("Unity", StringComparison.Ordinal))
                        continue;

                    Type[] types;
                    try { types = assembly.GetTypes(); }
                    catch (ReflectionTypeLoadException ex) { types = ex.Types; }
                    catch { continue; }

                    for (int t = 0; types != null && t < types.Length; t++)
                    {
                        Type type = types[t];
                        if (type == null || type.IsAbstract || !typeof(Component).IsAssignableFrom(type))
                            continue;

                        // RoomVolume, ValuableVolume and similar gameplay types match by name
                        // but carry no profile: skip them, each one costs a full scene search.
                        if ((type.Name.Contains("Volume") || type.Name.Contains("PostProcess")) &&
                            HasVisionProfile(type))
                            found.Add(type);
                    }
                }

                visionComponentTypes = found.ToArray();
                HookVisionVolumes();
            }

            visionVolumes.Clear();
            for (int i = 0; i < visionComponentTypes.Length; i++)
            {
                UnityEngine.Object[] objects;
                try { objects = UnityEngine.Object.FindObjectsOfType(visionComponentTypes[i]); }
                catch { continue; }

                for (int o = 0; o < objects.Length; o++)
                {
                    Component component = objects[o] as Component;
                    if (component != null && !visionVolumes.Contains(component))
                        visionVolumes.Add(component);
                }
            }
        }

        // Every type must be hooked, otherwise the timed search stays on.
        private static void HookVisionVolumes()
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            try
            {
                visionHarmony = new Harmony("repoinsightware.visionvolumes");
                HarmonyMethod postfix = new HarmonyMethod(typeof(MainController), nameof(VisionVolumeEnabledPostfix));
                bool all = visionComponentTypes.Length > 0;
                HashSet<MethodInfo> patched = new HashSet<MethodInfo>();

                for (int i = 0; i < visionComponentTypes.Length; i++)
                {
                    MethodInfo method = visionComponentTypes[i].GetMethod("OnEnable", flags, null, Type.EmptyTypes, null);
                    if (method != null && method.DeclaringType != visionComponentTypes[i])
                        method = method.DeclaringType.GetMethod("OnEnable", flags, null, Type.EmptyTypes, null);

                    if (method == null || method.IsAbstract || method.IsGenericMethod)
                        all = false;
                    else if (patched.Add(method))
                        visionHarmony.Patch(method, postfix: postfix);
                }

                visionVolumesHooked = all;
            }
            catch
            {
                visionVolumesHooked = false;
            }
        }

        private static void VisionVolumeEnabledPostfix(Component __instance)
        {
            if (__instance != null && !visionVolumes.Contains(__instance))
                visionVolumes.Add(__instance);
        }

        private static void ReleaseVisionVolumes()
        {
            try
            {
                if (visionHarmony != null)
                    visionHarmony.UnpatchSelf();
            }
            catch { }

            visionHarmony = null;
            visionVolumesHooked = false;
            visionComponentTypes = null;
            visionVolumes.Clear();
        }

        private static bool HasVisionProfile(Type type)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            try
            {
                return type.GetField("sharedProfile", flags) != null ||
                       type.GetProperty("sharedProfile", flags) != null ||
                       type.GetField("profile", flags) != null ||
                       type.GetProperty("profile", flags) != null;
            }
            catch { return false; }
        }

        private object GetVisionMember(object target, string name)
        {
            if (target == null)
                return null;

            Type type = target.GetType();
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            try
            {
                FieldInfo field = type.GetField(name, flags);
                if (field != null)
                    return field.GetValue(target);

                PropertyInfo property = type.GetProperty(name, flags);
                if (property != null && property.CanRead)
                    return property.GetValue(target, null);
            }
            catch { }

            return null;
        }

        private void SetVisionMember(object target, string name, object value)
        {
            if (target == null)
                return;

            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            try
            {
                Type type = target.GetType();
                FieldInfo field = type.GetField(name, flags);
                if (field != null && field.FieldType.IsInstanceOfType(value))
                {
                    SaveVisionOriginal(field, target);
                    field.SetValue(target, value);
                    return;
                }

                PropertyInfo property = type.GetProperty(name, flags);
                if (property != null && property.CanWrite &&
                    property.PropertyType.IsInstanceOfType(value))
                {
                    SaveVisionOriginal(property, target);
                    property.SetValue(target, value, null);
                }
            }
            catch { }
        }

        private void AdjustVisionParameter(object setting, string parameterName, float delta)
        {
            object parameter = GetVisionMember(setting, parameterName);
            if (parameter == null)
                return;

            object current = GetVisionMember(parameter, "value");
            if (!(current is float))
                return;

            // Always calculate from the captured baseline, not from the previous
            // frame's adjusted value; otherwise exposure/contrast would accumulate.
            string key = GetVisionObjectId(parameter) + ":value";
            VisionOriginalValue saved;
            float baseline = (float)current;
            if (visionOriginalValues.TryGetValue(key, out saved) && saved.Value is float)
                baseline = (float)saved.Value;

            float adjusted = parameterName == "postExposure"
                ? Mathf.Clamp(baseline + delta, -1f, 2f)
                : Mathf.Clamp(baseline + delta, -100f, 100f);

            SetVisionMember(parameter, "value", adjusted);
        }

        private void SaveVisionOriginal(MemberInfo member, object target)
        {
            string key = GetVisionObjectId(target) + ":" + member.Name;
            if (visionOriginalValues.ContainsKey(key))
                return;

            object value = null;
            try
            {
                FieldInfo field = member as FieldInfo;
                if (field != null)
                    value = field.GetValue(target);
                else
                {
                    PropertyInfo property = member as PropertyInfo;
                    if (property != null && property.CanRead)
                        value = property.GetValue(target, null);
                }
            }
            catch { }

            if (value != null)
                visionOriginalValues[key] = new VisionOriginalValue(target, member.Name, value, member.MemberType);
        }

        private sealed class VisionOriginalValue
        {
            public readonly object Target;
            public readonly string Name;
            public readonly object Value;
            public readonly MemberTypes MemberType;

            public VisionOriginalValue(object target, string name, object value, MemberTypes memberType)
            {
                Target = target;
                Name = name;
                Value = value;
                MemberType = memberType;
            }
        }

        private void RestoreEnhancedVisionPostProcessing()
        {
            // Profile parameters can be shared by several volumes, so restore each
            // captured member only once when Enhanced Vision is disabled.
            foreach (KeyValuePair<string, VisionOriginalValue> pair in visionOriginalValues)
            {
                VisionOriginalValue original = pair.Value;
                object target = original != null ? original.Target : null;
                if (target == null || original == null)
                    continue;

                try
                {
                    const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                    Type type = target.GetType();
                    if (original.MemberType == MemberTypes.Field)
                    {
                        FieldInfo field = type.GetField(original.Name, flags);
                        if (field != null)
                            field.SetValue(target, original.Value);
                    }
                    else if (original.MemberType == MemberTypes.Property)
                    {
                        PropertyInfo property = type.GetProperty(original.Name, flags);
                        if (property != null && property.CanWrite)
                            property.SetValue(target, original.Value, null);
                    }
                }
                catch { }
            }

            visionOriginalValues.Clear();
            visionProcessedSettings.Clear();
            visionPostProcessingApplied = false;
            visionScanCompleted = false;
            visionScanTimer = 0f;
        }

        private int GetVisionObjectId(object target)
        {
            UnityEngine.Object unityObject = target as UnityEngine.Object;
            return unityObject != null ? unityObject.GetInstanceID() : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(target);
        }

        // ============================================================
        // CAMERA / VISION
        // ============================================================

        // Enhanced Vision pushes the fog back instead of removing it. The fog hides the edge of
        // the drawn map, so a moderate distance is enough and there is no white void behind it.
        // One level module is 15 m long; walls do not stop Unity from drawing what is behind
        // them, so the cost grows roughly with the square of this distance. See MapLimit.cs.
        private const float EnhancedVisionDistance = 30f;
        private const float EnhancedVisionFogStart = 0.6f;   // share of the distance that stays clear

        // The death camera orbits far away (near 70 / far 90). It must keep its own range.
        private const float DeathCameraMinNearClip = 5f;
        private const float MinClipDepth = 20f;

        // Last value this mod wrote. Anything else on the camera was written by the game.
        private float trackedCameraWrittenFarClip;
        private bool trackedCameraFovWritten;
        private float visionSavedShadowDistance = -1f;
        private float visionAppliedShadowDistance;

        // Unity limits shadows by min(shadowDistance, farClipPlane), so raising the far clip
        // also makes distant lights and casters render shadow maps. 0 turns shadows off, a
        // negative range gives the game its own value back.
        private void ApplyShadowLimit(float range)
        {
            if (range >= 0f)
            {
                float current = QualitySettings.shadowDistance;
                if (visionSavedShadowDistance < 0f || !Mathf.Approximately(current, visionAppliedShadowDistance))
                    visionSavedShadowDistance = current;   // written by the game

                visionAppliedShadowDistance = Mathf.Min(visionSavedShadowDistance, range);
                if (!Mathf.Approximately(current, visionAppliedShadowDistance))
                    QualitySettings.shadowDistance = visionAppliedShadowDistance;
            }
            else if (visionSavedShadowDistance >= 0f)
            {
                // The game may have set its own value meanwhile (death camera, settings menu).
                if (Mathf.Approximately(QualitySettings.shadowDistance, visionAppliedShadowDistance))
                    QualitySettings.shadowDistance = visionSavedShadowDistance;
                visionSavedShadowDistance = -1f;
            }
        }

        private void ApplyCameraFeatures()
        {
            Camera camera = GetEspCamera();

            if (camera == null)
                return;

            if (trackedCamera != camera)
            {
                RestoreCameraState();
                trackedCamera = camera;
                trackedCameraOriginalFov = camera.fieldOfView;
                trackedCameraOriginalFarClip = camera.farClipPlane;
                trackedCameraOriginalFog = RenderSettings.fog;
                trackedCameraWrittenFarClip = trackedCameraOriginalFarClip;
                cameraStateCaptured = true;
            }
            else if (!Mathf.Approximately(camera.farClipPlane, trackedCameraWrittenFarClip))
            {
                // The game rewrites its far clip while playing (level setup, room fog, death
                // camera). A value captured once at scene load could stay far too large.
                trackedCameraOriginalFarClip = camera.farClipPlane;
            }

            if (betterVision)
            {
                ApplyEnhancedVisionPostProcessing();
            }
            else if (visionScanCompleted ||
                     visionPostProcessingApplied ||
                     visionOriginalValues.Count > 0)
            {
                RestoreEnhancedVisionPostProcessing();
            }
            else
            {
                // Avoid carrying a pending scan delay across an off/on toggle.
                visionScanTimer = 0f;
            }

            if (cameraStateCaptured)
            {
                // Unity clips geometry beyond farClipPlane. Chams own a separate range control
                // and raise the far clip only while they are active.
                bool deathCamera = camera.nearClipPlane > DeathCameraMinNearClip;
                bool outside = mapViewOutside && !deathCamera;

                float chamsRange = 0f;
                if (playerChams) chamsRange = Mathf.Max(chamsRange, playerChamsMaxDistance);
                if (monsterChams) chamsRange = Mathf.Max(chamsRange, monsterChamsMaxDistance);
                if (itemChams) chamsRange = Mathf.Max(chamsRange, itemChamsMaxDistance);
                bool anyChams = playerChams || monsterChams || itemChams;

                // How far walls, floor and decor are drawn inside the map.
                float mapDistance = trackedCameraOriginalFarClip;
                if (betterVision && !deathCamera)
                    mapDistance = Mathf.Max(mapDistance, CurrentVisionDistance);

                float requiredFarClip = mapDistance;
                if (outside)
                    requiredFarClip = Mathf.Max(requiredFarClip, GetOutsideRange());
                if (anyChams)
                    requiredFarClip = Mathf.Max(requiredFarClip,
                        Mathf.Clamp(chamsRange, 100f, 3000f) + PlayerChamsFarClipMargin);

                // A far plane in front of the near plane renders an empty frame.
                requiredFarClip = Mathf.Max(requiredFarClip, camera.nearClipPlane + MinClipDepth);

                // Writing these every frame forces a projection-matrix rebuild; only write
                // when the value really differs (the end result is identical).
                if (!Mathf.Approximately(camera.farClipPlane, requiredFarClip))
                    camera.farClipPlane = requiredFarClip;
                trackedCameraWrittenFarClip = requiredFarClip;

                // The far clip alone already ends the map when nothing asks for more.
                bool limitMap = !outside && !deathCamera && requiredFarClip > mapDistance + 0.5f;
                ApplyMapLimit(camera, limitMap ? mapDistance : 0f);

                bool targetFog = trackedCameraOriginalFog;
                if (outside || (betterVision && deathCamera))
                    targetFog = false;
                if (RenderSettings.fog != targetFog)
                    RenderSettings.fog = targetFog;

                // The game writes its own fog distances every Update, so ours are applied here,
                // after it, and vanish by themselves one frame after the toggle is turned off.
                if (betterVision && targetFog)
                {
                    RenderSettings.fogStartDistance = Mathf.Max(
                        RenderSettings.fogStartDistance, CurrentVisionDistance * EnhancedVisionFogStart);
                    RenderSettings.fogEndDistance = Mathf.Max(
                        RenderSettings.fogEndDistance, CurrentVisionDistance);
                }

                if (deathCamera || !(outside || betterVision || anyChams))
                    ApplyShadowLimit(-1f);
                else
                    ApplyShadowLimit(outside ? 0f : trackedCameraOriginalFarClip);

                // Without a custom FOV the value belongs to the game (sprint and aim zoom).
                if (customFov)
                {
                    float targetFov = Mathf.Clamp(customFovValue, 50f, 120f);
                    if (!Mathf.Approximately(camera.fieldOfView, targetFov))
                        camera.fieldOfView = targetFov;
                    trackedCameraFovWritten = true;
                }
                else if (trackedCameraFovWritten)
                {
                    camera.fieldOfView = trackedCameraOriginalFov;
                    trackedCameraFovWritten = false;
                }
            }

            // FULLBRIGHT - flat, bright ambient light that survives the game's
            // own environment lighting updates. Captured once on first apply
            // and restored the moment the toggle goes off. The gear adds a
            // brightness slider and "only in dark zones": in that mode the
            // game's own ambient light is sampled first (the game rewrites it
            // every frame, so a value that differs from what we wrote last
            // frame is a fresh reading of the current zone) and fullbright
            // engages only while that reading is dark.
            if (fullbright)
            {
                bool applyNow = true;
                if (fullbrightOnlyDark)
                {
                    Color currentAmbient = RenderSettings.ambientLight;
                    bool freshReading = !fullbrightWroteLastFrame ||
                                        !AmbientColorsClose(currentAmbient, fullbrightWrittenColor);
                    if (freshReading)
                        fullbrightZoneDark =
                            (currentAmbient.r + currentAmbient.g + currentAmbient.b) / 3f < 0.36f;
                    applyNow = fullbrightZoneDark;
                }

                if (applyNow)
                {
                    if (!fullbrightCaptured)
                    {
                        fullbrightOriginalMode = RenderSettings.ambientMode;
                        fullbrightOriginalLight = RenderSettings.ambientLight;
                        fullbrightCaptured = true;
                    }

                    float brightness = Mathf.Clamp(fullbrightBrightness, 0.3f, 1.5f);
                    Color written = new Color(
                        Mathf.Clamp01(0.82f * brightness),
                        Mathf.Clamp01(0.85f * brightness),
                        Mathf.Clamp01(0.90f * brightness));
                    RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
                    RenderSettings.ambientLight = written;
                    fullbrightWrittenColor = written;
                    fullbrightWroteLastFrame = true;
                }
                else
                {
                    if (fullbrightCaptured)
                        RestoreFullbright();
                    fullbrightWroteLastFrame = false;
                }
            }
            else if (fullbrightCaptured || fullbrightWroteLastFrame)
            {
                RestoreFullbright();
                fullbrightWroteLastFrame = false;
            }
        }

        private static bool AmbientColorsClose(Color a, Color b)
        {
            return Mathf.Abs(a.r - b.r) < 0.004f &&
                   Mathf.Abs(a.g - b.g) < 0.004f &&
                   Mathf.Abs(a.b - b.b) < 0.004f;
        }

        private void RestoreFullbright()
        {
            if (!fullbrightCaptured)
                return;

            try
            {
                RenderSettings.ambientMode = fullbrightOriginalMode;
                RenderSettings.ambientLight = fullbrightOriginalLight;
            }
            catch { }

            fullbrightCaptured = false;
        }

        private void RestoreCameraState()
        {
            RestoreEnhancedVisionPostProcessing();
            RestoreFullbright();
            ApplyShadowLimit(-1f);
            ReleaseMapLimit();

            if (!cameraStateCaptured || trackedCamera == null)
            {
                trackedCamera = null;
                trackedCameraFovWritten = false;
                cameraStateCaptured = false;
                return;
            }

            try
            {
                if (trackedCameraFovWritten)
                    trackedCamera.fieldOfView = trackedCameraOriginalFov;
                trackedCamera.farClipPlane = trackedCameraOriginalFarClip;
                RenderSettings.fog = trackedCameraOriginalFog;
            }
            catch { }

            trackedCamera = null;
            trackedCameraFovWritten = false;
            cameraStateCaptured = false;
        }

        // ============================================================
        // FLASHLIGHT
        // ============================================================

        private void ApplyFlashlightSettings()
        {
            bool any = flashlightIntensityEnabled || flashlightAngleEnabled;
            flashlightRefreshTimer -= Time.unscaledDeltaTime;

            if (!any)
            {
                if (flashlightStates.Count > 0)
                    RestoreFlashlightStates();
                return;
            }

            if (flashlightRefreshTimer <= 0f)
            {
                flashlightRefreshTimer = 0.75f;
                flashlightControllers.Clear();
                List<FlashlightController> found = sceneFlashlights.Get();
                for (int i = 0; i < found.Count; i++)
                {
                    FlashlightController controller = found[i];
                    if (controller == null || controller.spotlight == null ||
                        !controller.gameObject.activeInHierarchy)
                        continue;

                    flashlightControllers.Add(controller);
                    if (!flashlightStates.ContainsKey(controller))
                    {
                        flashlightStates[controller] = new FlashlightState
                        {
                            Intensity = controller.spotlight.intensity,
                            Angle = controller.spotlight.spotAngle,
                            CurrentIntensity = controller.spotlight.intensity,
                            CurrentAngle = controller.spotlight.spotAngle
                        };
                    }
                }
            }

            float dt = Time.unscaledDeltaTime;
            float intensitySmooth = Mathf.Clamp01(flashlightIntensitySmoothness);
            float angleSmooth = Mathf.Clamp01(flashlightAngleSmoothness);
            // 0 = write instantly, 1 = glide very softly towards the target.
            float intensityBlend = intensitySmooth <= 0.001f
                ? 1f
                : 1f - Mathf.Exp(-dt * Mathf.Lerp(40f, 3f, intensitySmooth));
            float angleBlend = angleSmooth <= 0.001f
                ? 1f
                : 1f - Mathf.Exp(-dt * Mathf.Lerp(40f, 3f, angleSmooth));

            for (int i = 0; i < flashlightControllers.Count; i++)
            {
                FlashlightController controller = flashlightControllers[i];
                if (controller == null || controller.spotlight == null)
                    continue;

                FlashlightState state;
                if (!flashlightStates.TryGetValue(controller, out state))
                    continue;

                // Gear setting "Other Players' Flashlights": when off, only the
                // local player's flashlights (the real one and its mirror copy,
                // both owned by the local avatar) are adjusted; everyone else
                // is restored to their captured values.
                bool affectsThis = flashlightAffectOthers ||
                    (controller.PlayerAvatar != null && IsLocalPlayer(controller.PlayerAvatar));
                if (!affectsThis)
                {
                    controller.spotlight.intensity = state.Intensity;
                    controller.spotlight.spotAngle = state.Angle;
                    state.CurrentIntensity = state.Intensity;
                    state.CurrentAngle = state.Angle;
                    continue;
                }

                if (flashlightIntensityEnabled)
                {
                    float reflectedBaseIntensity = GetFlashlightBaseIntensity(controller);
                    float baseIntensity = reflectedBaseIntensity > 0.01f
                        ? reflectedBaseIntensity
                        : state.Intensity;
                    float targetIntensity = baseIntensity * Mathf.Clamp(flashlightIntensityMultiplier, 0.1f, 10f);
                    state.CurrentIntensity = Mathf.Lerp(state.CurrentIntensity, targetIntensity, intensityBlend);
                    controller.spotlight.intensity = state.CurrentIntensity;
                }
                else
                {
                    controller.spotlight.intensity = state.Intensity;
                    state.CurrentIntensity = state.Intensity;
                }

                if (flashlightAngleEnabled)
                {
                    float targetAngle = Mathf.Clamp(flashlightAngle, 10f, 179f);
                    state.CurrentAngle = Mathf.Lerp(state.CurrentAngle, targetAngle, angleBlend);
                    controller.spotlight.spotAngle = state.CurrentAngle;
                }
                else
                {
                    controller.spotlight.spotAngle = state.Angle;
                    state.CurrentAngle = state.Angle;
                }
            }
        }

        private static Func<FlashlightController, float> flashlightBaseIntensityGetter;
        private static bool flashlightBaseIntensityGetterBuilt;

        private static float GetFlashlightBaseIntensity(FlashlightController controller)
        {
            if (!flashlightBaseIntensityGetterBuilt)
            {
                flashlightBaseIntensityGetterBuilt = true;
                flashlightBaseIntensityGetter = FastAccess.Getter<FlashlightController, float>(
                    CollectorGetCachedField(typeof(FlashlightController), "baseIntensity"));
            }

            if (flashlightBaseIntensityGetter != null)
            {
                try { return flashlightBaseIntensityGetter(controller); }
                catch { }
            }

            return GetMemberFloat(controller, typeof(FlashlightController), "baseIntensity");
        }

        private void RestoreFlashlightStates()
        {
            foreach (KeyValuePair<FlashlightController, FlashlightState> pair in flashlightStates)
            {
                FlashlightController controller = pair.Key;
                FlashlightState state = pair.Value;
                if (controller == null || controller.spotlight == null || state == null)
                    continue;

                controller.spotlight.intensity = state.Intensity;
                controller.spotlight.spotAngle = state.Angle;
            }

            flashlightStates.Clear();
            flashlightControllers.Clear();
        }

        private void CleanupFlashlights()
        {
            RestoreFlashlightStates();
            flashlightIntensityEnabled = false;
            flashlightAngleEnabled = false;
            flashlightCrawl = false;
        }

        // ============================================================
        // VALUES
        // ============================================================

        private void SetAllValuablesPrice(bool maximum)
        {
            if (!cachedHostOrSolo)
            {
                featureStatus = "Price controls are available only in host or solo mode.";
                return;
            }

            ValuableDirector director = ValuableDirector.instance;
            if (director == null)
            {
                featureStatus = "ValuableDirector not found.";
                return;
            }

            FieldInfo currentField = CollectorGetCachedField(typeof(ValuableObject), "dollarValueCurrent");
            FieldInfo originalField = CollectorGetCachedField(typeof(ValuableObject), "dollarValueOriginal");

            if (currentField == null)
            {
                featureStatus = "dollarValueCurrent field not found.";
                return;
            }

            int changed = 0;
            for (int i = 0; i < director.valuableList.Count; i++)
            {
                ValuableObject valuable = director.valuableList[i];
                if (valuable == null)
                    continue;

                float target = 0f;
                if (maximum && originalField != null)
                {
                    object orig = originalField.GetValue(valuable);
                    target = orig is float f ? f : 999999f;
                    if (target <= 0f) target = 999999f;
                }

                try
                {
                    currentField.SetValue(valuable, target);
                    changed++;
                }
                catch { }
            }

            featureStatus = maximum
                ? "Valuable prices set to maximum: " + changed + "."
                : "Valuable prices set to 0: " + changed + ".";
        }

        private void ApplyValuablePriceMultiplier()
        {
            if (!cachedHostOrSolo)
            {
                featureStatus = "Changing prices is available only in host or solo mode.";
                return;
            }

            ValuableDirector director = ValuableDirector.instance;
            if (director == null || director.valuableList == null)
            {
                featureStatus = "ValuableDirector not found.";
                return;
            }

            FieldInfo currentField = CollectorGetCachedField(typeof(ValuableObject), "dollarValueCurrent");
            FieldInfo originalField = CollectorGetCachedField(typeof(ValuableObject), "dollarValueOriginal");

            if (currentField == null)
            {
                featureStatus = "dollarValueCurrent field not found.";
                return;
            }

            float mult = Mathf.Clamp(valuablePriceMultiplier, 0.1f, 10f);
            int changed = 0;

            for (int i = 0; i < director.valuableList.Count; i++)
            {
                ValuableObject valuable = director.valuableList[i];
                if (valuable == null)
                    continue;

                float baseValue = 0f;

                if (originalField != null)
                {
                    try
                    {
                        object orig = originalField.GetValue(valuable);
                        if (orig is float of) baseValue = of;
                        else if (orig is int oi) baseValue = oi;
                        else if (orig is double od) baseValue = (float)od;
                    }
                    catch { }
                }

                if (baseValue <= 0f)
                {
                    try
                    {
                        object cur = currentField.GetValue(valuable);
                        if (cur is float cf) baseValue = cf;
                        else if (cur is int ci) baseValue = ci;
                    }
                    catch { }
                }

                if (baseValue <= 0f)
                    continue;

                // Gear settings: "Only Items In Cart" limits the multiplier to
                // valuables lying in a cart, "Skip Below $" leaves cheap items
                // at their original price. Filtered items are restored to the
                // original value, so changing the scope un-does itself cleanly.
                bool included = true;
                if (priceMinValue > 0f && baseValue < priceMinValue)
                    included = false;
                if (included && priceOnlyCart && !IsValuableInCart(valuable))
                    included = false;

                float target = included ? baseValue * mult : baseValue;

                try
                {
                    currentField.SetValue(valuable, target);
                    if (included)
                        changed++;
                }
                catch { }
            }

            featureStatus = "Price multiplier x" + mult.ToString("0.0") +
                " applied to " + changed + " valuables." +
                (priceOnlyCart ? " (cart only)" : "") +
                (priceMinValue > 0f ? " (skipping below $" + priceMinValue.ToString("0") + ")" : "");
        }

        // True when the valuable lies inside the footprint of any cart in the
        // scene (same footprint test the Cart HUD's fallback uses).
        private bool IsValuableInCart(ValuableObject valuable)
        {
            if (valuable == null)
                return false;

            List<PhysGrabCart> carts = sceneCarts.Get();
            if (carts == null || carts.Count == 0)
                return false;

            Vector3 position = valuable.transform.position;
            for (int i = 0; i < carts.Count; i++)
            {
                PhysGrabCart cart = carts[i];
                if (cart == null)
                    continue;

                Vector3 center = cart.transform.position;
                float dx = position.x - center.x;
                float dz = position.z - center.z;
                float dy = Mathf.Abs(position.y - center.y);
                if (dx * dx + dz * dz < 2.9f && dy < 1.8f)
                    return true;
            }

            return false;
        }

        // ============================================================
        // SPEND ALL TOKENS (gear of Fast Token Spend)
        //
        // Every Tax Token is spent through the same reward logic the machine
        // uses (locked cosmetic of the token's rarity -> unlock -> token
        // removed), split into three small batches over 1.7 seconds so a big
        // pile of tokens never freezes the game.
        // ============================================================

        private const float TokenSpendAllInterval = 1.7f / 3f;

        private void StartSpendAllTokens()
        {
            if (tokenSpendAllActive)
            {
                featureStatus = "Already spending tokens...";
                return;
            }

            MetaManager meta = MetaManager.instance;
            if (meta == null)
            {
                featureStatus = "MetaManager is not ready yet.";
                return;
            }

            List<int> tokens = GetCosmeticTokens(meta);
            if (tokens == null)
            {
                featureStatus = "Token list not found in this game version.";
                return;
            }

            if (tokens.Count == 0)
            {
                featureStatus = "No Tax Tokens to spend.";
                return;
            }

            tokenSpendAllActive = true;
            tokenSpendAllTotal = tokens.Count;
            tokenSpendAllDone = 0;
            tokenSpendAllNextAt = Time.unscaledTime;
            featureStatus = "Spending " + tokens.Count + " tokens in 3 steps...";
        }

        // Called from Update; a no-op while nothing is being spent.
        private void TickSpendAllTokens()
        {
            if (!tokenSpendAllActive)
                return;

            if (Time.unscaledTime < tokenSpendAllNextAt)
                return;

            MetaManager meta = MetaManager.instance;
            List<int> tokens = meta != null ? GetCosmeticTokens(meta) : null;
            if (tokens == null)
            {
                tokenSpendAllActive = false;
                featureStatus = "Token spending stopped: MetaManager disappeared.";
                return;
            }

            int batch = Mathf.Max(1, Mathf.CeilToInt(tokenSpendAllTotal / 3f));

            try
            {
                for (int i = 0; i < batch && tokens.Count > 0; i++)
                {
                    int rarity = tokens[tokens.Count - 1];
                    CosmeticAsset reward = meta.CosmeticLockedGet((SemiFunc.Rarity)rarity);
                    if (reward != null)
                        meta.CosmeticUnlock(reward);
                    meta.CosmeticTokenRemove();
                    tokenSpendAllDone++;
                }

                tokenSpendAllNextAt = Time.unscaledTime + TokenSpendAllInterval;

                // Keep the machine's token display in sync when it exists.
                try
                {
                    if (CosmeticTokenUI.instance != null)
                        CosmeticTokenUI.instance.Setup();
                }
                catch { }
            }
            catch (Exception ex)
            {
                tokenSpendAllActive = false;
                featureStatus = "Token spending failed: " + (ex.InnerException ?? ex).Message;
                return;
            }

            if (tokens.Count == 0 || tokenSpendAllDone >= tokenSpendAllTotal)
            {
                tokenSpendAllActive = false;
                featureStatus = "Spent " + tokenSpendAllDone + " Tax Tokens.";
            }
        }

        // cosmeticTokens is internal in the game's assembly - read it through
        // reflection so this mod assembly stays compilable against any build.
        private static List<int> GetCosmeticTokens(MetaManager meta)
        {
            object raw = InsightwarePatchUtil.GetField(meta, typeof(MetaManager), "cosmeticTokens");
            return raw as List<int>;
        }

        // ============================================================
        // EXTRACTION POINTS
        // ============================================================

        private void ProcessExtractionPoints()
        {
            if (!cachedHostOrSolo)
                return;

            RoundDirector director = RoundDirector.instance;
            if (director == null)
                return;

            FieldInfo listField = extractionPointListField;
            if (listField == null)
            {
                listField = CollectorGetCachedField(typeof(RoundDirector), "extractionPointList");
                extractionPointListField = listField;
            }

            IEnumerable enumerable = listField != null
                ? listField.GetValue(director) as IEnumerable
                : null;
            if (enumerable == null)
                return;

            foreach (object item in enumerable)
            {
                GameObject pointObject = item as GameObject;
                ExtractionPoint point = pointObject != null
                    ? pointObject.GetComponent<ExtractionPoint>()
                    : item as ExtractionPoint;

                if (point == null) continue;

                bool locked = GetMemberBool(point, typeof(ExtractionPoint), "isLocked");
                if (locked) continue;

                if (!discoveredExtractionPoints.Contains(point))
                    discoveredExtractionPoints.Add(point);

                if (autoDiscoverExtractionPoints || autoCompleteExtractionPoints)
                {
                    try { point.OnClick(); } catch { }
                }
            }

            if (autoDiscoverExtractionPoints || autoCompleteExtractionPoints)
            {
                // Report only when the discovered count changes. On steady state update
                // the status line directly (no toast) so it does not re-toast every pass.
                int found = discoveredExtractionPoints.Count;
                if (found != lastExtractionPointCount)
                {
                    lastExtractionPointCount = found;
                    featureStatus = "Collection points found: " + found + ".";
                }
                else
                {
                    featureStatusValue = "Collection points found: " + found + ".";
                }
            }
        }

        private void DiscoverAllExtractionPoints()
        {
            RefreshHostState(true);

            if (!cachedHostOrSolo)
            {
                featureStatus = "Available only in host or solo mode.";
                return;
            }

            RoundDirector director = RoundDirector.instance;
            if (director == null)
            {
                featureStatus = "RoundDirector not found.";
                return;
            }

            FieldInfo listField = extractionPointListField;
            if (listField == null)
            {
                listField = CollectorGetCachedField(typeof(RoundDirector), "extractionPointList");
                extractionPointListField = listField;
            }

            IEnumerable enumerable = listField != null
                ? listField.GetValue(director) as IEnumerable
                : null;
            if (enumerable == null)
            {
                featureStatus = "extractionPointList is empty.";
                return;
            }

            int activated = 0;

            foreach (object item in enumerable)
            {
                GameObject pointObject = item as GameObject;
                ExtractionPoint point = pointObject != null
                    ? pointObject.GetComponent<ExtractionPoint>()
                    : item as ExtractionPoint;

                if (point == null) continue;
                if (GetMemberBool(point, typeof(ExtractionPoint), "isLocked")) continue;

                try
                {
                    point.OnClick();
                    activated++;
                }
                catch { }
            }

            featureStatus = "Collection points activated: " + activated + ".";
        }

        private void CompleteAllExtractionPoints()
        {
            RefreshHostState(true);

            if (!cachedHostOrSolo)
            {
                featureStatus = "Available only in host or solo mode.";
                return;
            }

            RoundDirector director = RoundDirector.instance;
            if (director == null)
            {
                featureStatus = "RoundDirector not found.";
                return;
            }

            try
            {
                FieldInfo totalField = CollectorGetCachedField(typeof(RoundDirector), "extractionPoints");
                FieldInfo completedField = CollectorGetCachedField(typeof(RoundDirector), "extractionPointsCompleted");
                FieldInfo allCompletedField = CollectorGetCachedField(typeof(RoundDirector), "allExtractionPointsCompleted");

                if (totalField == null || completedField == null)
                {
                    featureStatus = "Collector fields were not found in RoundDirector.";
                    return;
                }

                int total = Convert.ToInt32(totalField.GetValue(director));
                if (total <= 0)
                {
                    featureStatus = "No collection points found.";
                    return;
                }

                completedField.SetValue(director, total);

                // This button intentionally bypasses the user-configured limit
                // and invokes the built-in completion check.
                director.ExtractionCompletedAllCheck();

                if (allCompletedField != null)
                    allCompletedField.SetValue(director, true);

                featureStatus = "All collection points completed (" + total + "/" + total + ").";
            }
            catch (Exception ex)
            {
                featureStatus = "Complete Collectors: " + (ex.InnerException ?? ex).Message;
            }
        }

        private void ActivateNextExtractionPoint()
        {
            RoundDirector director = RoundDirector.instance;
            if (director == null)
            {
                featureStatus = "RoundDirector not found.";
                return;
            }

            FieldInfo listField = extractionPointListField;
            if (listField == null)
            {
                listField = CollectorGetCachedField(typeof(RoundDirector), "extractionPointList");
                extractionPointListField = listField;
            }

            IEnumerable enumerable = listField != null
                ? listField.GetValue(director) as IEnumerable
                : null;
            if (enumerable == null)
            {
                featureStatus = "No collection points found.";
                return;
            }

            FieldInfo stateField = CollectorGetCachedField(typeof(ExtractionPoint), "currentState");

            foreach (object value in enumerable)
            {
                GameObject pointObject = value as GameObject;
                ExtractionPoint point = pointObject != null
                    ? pointObject.GetComponent<ExtractionPoint>()
                    : value as ExtractionPoint;

                if (point == null) continue;
                if (GetMemberBool(point, typeof(ExtractionPoint), "isLocked")) continue;

                bool idle = true;
                if (stateField != null)
                {
                    try
                    {
                        object state = stateField.GetValue(point);
                        idle = state == null ||
                               string.Equals(state.ToString(), "Idle", StringComparison.OrdinalIgnoreCase);
                    }
                    catch { }
                }

                if (!idle) continue;

                try
                {
                    point.OnClick();
                    featureStatus = "Next collection point activated.";
                    return;
                }
                catch (Exception ex)
                {
                    featureStatus = "Point activation: " + ex.Message;
                    return;
                }
            }

            featureStatus = "No available next collection point found.";
        }

        // ============================================================
        // TRUCK
        // ============================================================

        private void TeleportToTruck()
        {
            RefreshLocalPlayer(true);
            TruckSafetySpawnPoint truck = TruckSafetySpawnPoint.instance;
            if (truck == null || localPlayer == null || localPlayer.playerTransform == null)
            {
                featureStatus = "Truck or local player not found.";
                return;
            }

            localPlayer.playerTransform.position = truck.transform.position;
            featureStatus = "Teleported to the truck.";
        }

        // ============================================================
        // TEAM ASSIST  --  Auto-Revive, Auto-Heal, player teleports
        // ============================================================

        private const float TeamAssistTickInterval = 0.6f;
        private const float TeamAssistReviveCooldown = 4f;
        private float teamAssistTimer;
        private bool autoReviveTeam;
        private readonly HashSet<int> playerAutoHealIds = new HashSet<int>();
        private readonly Dictionary<int, float> teamAssistReviveCooldowns =
            new Dictionary<int, float>();
        private static readonly Vector3[] TeleportSlotOffsets =
        {
            new Vector3(1.1f, 0f, 0f), new Vector3(-1.1f, 0f, 0f),
            new Vector3(0f, 0f, 1.1f), new Vector3(0f, 0f, -1.1f),
            new Vector3(1.1f, 0f, 1.1f), new Vector3(-1.1f, 0f, -1.1f),
        };

        private bool RequireHostAccess(string label)
        {
            if (!cachedHostOrSolo)
            {
                featureStatus = label + " is available only in host or solo mode.";
                return false;
            }
            return true;
        }

        private static void ResetPlayerRigidbody(Transform target)
        {
            try
            {
                Rigidbody rb = target.GetComponent<Rigidbody>();
                if (rb == null)
                    rb = target.GetComponentInChildren<Rigidbody>();
                if (rb != null)
                {
                    rb.velocity = Vector3.zero;
                    rb.angularVelocity = Vector3.zero;
                }
            }
            catch { }
        }

        private void TeleportPlayerToMeDirect(PlayerAvatar player)
        {
            if (!RequireHostAccess("Teleporting players"))
                return;

            Transform target = ResolvePlayerTransform(player);
            RefreshLocalPlayer(true);
            Transform mine = ResolvePlayerTransform(localPlayer);

            if (player == null || target == null || mine == null)
            {
                featureStatus = "Player transform not found. Refresh the Players list.";
                RefreshPlayers();
                return;
            }

            try
            {
                target.position = mine.position + mine.forward * 1.2f;
                ResetPlayerRigidbody(target);
                featureStatus = "Teleported " + GetPlayerDisplayName(player) + " to you.";
            }
            catch (Exception ex)
            {
                featureStatus = "TP to me: " + ex.Message;
            }
        }

        private void TeleportAllPlayersCore(bool toMe)
        {
            if (!RequireHostAccess("Teleporting players"))
                return;

            if (playerEntries.Count == 0)
                RefreshPlayers();

            RefreshLocalPlayer(true);
            Transform mine = ResolvePlayerTransform(localPlayer);

            Vector3 truckPos = Vector3.zero;
            if (!toMe)
            {
                TruckSafetySpawnPoint truck = TruckSafetySpawnPoint.instance;
                if (truck == null)
                {
                    featureStatus = "Truck not found.";
                    return;
                }
                truckPos = truck.transform.position;
            }
            else if (mine == null)
            {
                featureStatus = "Local player transform not found.";
                return;
            }

            int moved = 0;
            int slot = 0;
            for (int i = 0; i < playerEntries.Count; i++)
            {
                PlayerAvatar player = playerEntries[i];
                if (player == null)
                    continue;

                Transform target = ResolvePlayerTransform(player);
                if (target == null)
                    continue;

                Vector3 dest = toMe
                    ? mine.position + TeleportSlotOffsets[slot % TeleportSlotOffsets.Length]
                    : truckPos + TeleportSlotOffsets[slot % TeleportSlotOffsets.Length];
                slot++;

                try
                {
                    target.position = dest;
                    ResetPlayerRigidbody(target);
                    moved++;
                }
                catch { }
            }

            featureStatus = toMe
                ? "Teleported " + moved + " player(s) to you."
                : "Teleported " + moved + " player(s) to the truck.";
        }

        // Passive loop behind the Auto-Revive Team toggle and the per-player
        // Auto-Heal toggle. Quiet: never touches featureStatus.
        private void TeamAssistTick()
        {
            if ((!autoReviveTeam && playerAutoHealIds.Count == 0) || !cachedHostOrSolo)
                return;

            teamAssistTimer -= Time.unscaledDeltaTime;
            if (teamAssistTimer > 0f)
                return;
            teamAssistTimer = TeamAssistTickInterval;

            if (playerEntries.Count == 0)
                RefreshPlayers();

            float now = Time.unscaledTime;

            for (int i = 0; i < playerEntries.Count; i++)
            {
                PlayerAvatar player = playerEntries[i];
                if (player == null)
                    continue;

                int id = player.GetInstanceID();

                try
                {
                    if (autoReviveTeam && IsPlayerDeadSet(player))
                    {
                        float nextAttempt;
                        if (!teamAssistReviveCooldowns.TryGetValue(id, out nextAttempt) ||
                            now >= nextAttempt)
                        {
                            teamAssistReviveCooldowns[id] = now + TeamAssistReviveCooldown;
                            player.Revive(false);
                        }
                    }

                    if (playerAutoHealIds.Contains(id) && !IsPlayerDeadSet(player))
                    {
                        PlayerHealth health = ResolvePlayerHealth(player);
                        if (health != null)
                            health.Heal(99999, true);
                    }
                }
                catch { }
            }
        }

        private void TeleportToNextExtractionPoint()
        {
            RefreshLocalPlayer(true);

            if (localPlayer == null || localPlayer.playerTransform == null)
            {
                featureStatus = "Local player not found.";
                return;
            }

            RoundDirector director = RoundDirector.instance;
            if (director == null)
            {
                featureStatus = "RoundDirector not found.";
                return;
            }

            FieldInfo listField = extractionPointListField;
            if (listField == null)
            {
                listField = CollectorGetCachedField(typeof(RoundDirector), "extractionPointList");
                extractionPointListField = listField;
            }

            IEnumerable enumerable = listField != null
                ? listField.GetValue(director) as IEnumerable
                : null;

            if (enumerable == null)
            {
                featureStatus = "No collection points found.";
                return;
            }

            FieldInfo stateField = CollectorGetCachedField(typeof(ExtractionPoint), "currentState");

            foreach (object value in enumerable)
            {
                GameObject pointObject = value as GameObject;
                ExtractionPoint point = pointObject != null
                    ? pointObject.GetComponent<ExtractionPoint>()
                    : value as ExtractionPoint;

                if (point == null)
                    continue;

                if (GetMemberBool(point, typeof(ExtractionPoint), "isLocked"))
                    continue;

                bool idle = true;
                if (stateField != null)
                {
                    try
                    {
                        object state = stateField.GetValue(point);
                        idle = state == null ||
                               string.Equals(state.ToString(), "Idle", StringComparison.OrdinalIgnoreCase);
                    }
                    catch { }
                }

                if (!idle)
                    continue;

                try
                {
                    localPlayer.playerTransform.position = point.transform.position;
                    featureStatus = "Teleported to the next collection point.";
                    return;
                }
                catch (Exception ex)
                {
                    featureStatus = "Next collector TP: " + ex.Message;
                    return;
                }
            }

            featureStatus = "No available next collection point found.";
        }

        // ============================================================
        // ITEM SPAWN
        // ============================================================

        private static string GetItemSpawnResourcePath(Item item)
        {
            if (item == null || item.prefab == null)
                return string.Empty;

            try
            {
                return item.prefab.ResourcePath ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        private static GameObject GetItemSpawnLocalPrefab(Item item)
        {
            if (item == null || item.prefab == null)
                return null;

            try
            {
                return item.prefab.Prefab;
            }
            catch
            {
                return null;
            }
        }

        // A prefab is an item candidate only when it has a physical/item component.
        // Valuable props and enemy/player prefabs are deliberately kept out of Items.
        private static bool IsCompatibleItemSpawnPrefab(GameObject prefab)
        {
            if (prefab == null)
                return false;

            try
            {
                if (prefab.GetComponentInChildren<ValuableObject>(true) != null)
                    return false;
                if (prefab.GetComponentInChildren<EnemyParent>(true) != null)
                    return false;
                if (prefab.GetComponentInChildren<PlayerAvatar>(true) != null)
                    return false;

                bool hasPhysicalGrab = prefab.GetComponentInChildren<PhysGrabObject>(true) != null;
                bool hasItemAttributes = prefab.GetComponentInChildren<ItemAttributes>(true) != null;
                return hasPhysicalGrab || hasItemAttributes;
            }
            catch
            {
                // A prefab whose components cannot be inspected is not safe to list.
                return false;
            }
        }

        private void AddItemSpawnCandidate(
            Item item,
            string sourceKey,
            HashSet<int> seenInstanceIds,
            HashSet<string> seenResourcePaths)
        {
            if (item == null || item.prefab == null)
                return;

            string resourcePath = GetItemSpawnResourcePath(item);
            GameObject localPrefab = GetItemSpawnLocalPrefab(item);

            // A valid candidate needs at least one route that the game can instantiate.
            if (string.IsNullOrEmpty(resourcePath) && localPrefab == null)
                return;

            // Filter out non-item prefabs when their local object is available. If only
            // a network resource path exists, keep it: Photon can resolve that resource.
            if (localPrefab != null && !IsCompatibleItemSpawnPrefab(localPrefab))
                return;

            int instanceId;
            try { instanceId = item.GetInstanceID(); }
            catch { return; }

            if (seenInstanceIds.Contains(instanceId))
                return;

            string pathKey = resourcePath.Trim();
            if (!string.IsNullOrEmpty(pathKey) && seenResourcePaths.Contains(pathKey))
                return;

            string rawName = item.itemName;
            if (string.IsNullOrWhiteSpace(rawName))
                rawName = !string.IsNullOrWhiteSpace(item.name) ? item.name : sourceKey;

            string label = CleanItemName(rawName);
            if (string.IsNullOrWhiteSpace(label) ||
                string.Equals(label, "Item", StringComparison.OrdinalIgnoreCase))
            {
                label = CleanItemName(sourceKey);
            }

            ItemSpawnCatalogRecord record = new ItemSpawnCatalogRecord();
            record.Item = item;
            record.Label = label;
            record.ResourcePath = resourcePath;
            record.HasLocalPrefab = localPrefab != null;
            record.SearchText = label + " " +
                (item.name ?? string.Empty) + " " +
                (sourceKey ?? string.Empty) + " " +
                resourcePath;

            itemSpawnCatalogRecords.Add(record);
            seenInstanceIds.Add(instanceId);
            if (!string.IsNullOrEmpty(pathKey))
                seenResourcePaths.Add(pathKey);
        }

        private static string GetItemSpawnIdentity(Item item)
        {
            if (item == null)
                return string.Empty;

            string path = GetItemSpawnResourcePath(item);
            if (!string.IsNullOrEmpty(path))
                return "path:" + path;

            try { return "id:" + item.GetInstanceID(); }
            catch { return string.Empty; }
        }

        private bool CanSpawnItemRecord(ItemSpawnCatalogRecord record)
        {
            if (record == null || record.Item == null)
                return false;

            if (SemiFunc.IsMultiplayer())
                return !string.IsNullOrEmpty(record.ResourcePath);

            return record.HasLocalPrefab && GetItemSpawnLocalPrefab(record.Item) != null;
        }

        private void RefreshItemSpawnCatalog()
        {
            Item previouslySelected = selectedItemSpawnIndex >= 0 &&
                selectedItemSpawnIndex < itemSpawnEntries.Count
                ? itemSpawnEntries[selectedItemSpawnIndex] as Item
                : null;
            string previousIdentity = GetItemSpawnIdentity(previouslySelected);

            spawnCatalogVersion++;
            itemSpawnEntries.Clear();
            itemSpawnLabels.Clear();
            itemSpawnCatalogRecords.Clear();

            HashSet<int> seenInstanceIds = new HashSet<int>();
            HashSet<string> seenResourcePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // The live game dictionary is the primary registry.
            StatsManager stats = StatsManager.instance;
            if (stats != null && stats.itemDictionary != null)
            {
                foreach (KeyValuePair<string, Item> pair in stats.itemDictionary)
                    AddItemSpawnCandidate(pair.Value, pair.Key, seenInstanceIds, seenResourcePaths);
            }

            // Some game item assets are loaded into Unity but are not present in the
            // dictionary snapshot. Merge those assets instead of silently omitting them.
            try
            {
                Item[] loadedItems = Resources.FindObjectsOfTypeAll<Item>();
                for (int i = 0; i < loadedItems.Length; i++)
                {
                    Item item = loadedItems[i];
                    if (item != null)
                        AddItemSpawnCandidate(item, item.name, seenInstanceIds, seenResourcePaths);
                }
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.LogWarning("[SpawnItems] Could not enumerate loaded Item assets: " + ex.Message);
            }

            // Stable alphabetical order; the selected item is restored by identity,
            // not by its old list index (which changes as assets are discovered).
            itemSpawnCatalogRecords.Sort((a, b) =>
                string.Compare(a.Label, b.Label, StringComparison.OrdinalIgnoreCase));

            Dictionary<string, int> duplicateLabels = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < itemSpawnCatalogRecords.Count; i++)
            {
                ItemSpawnCatalogRecord record = itemSpawnCatalogRecords[i];
                int duplicateCount;
                if (!duplicateLabels.TryGetValue(record.Label, out duplicateCount))
                    duplicateCount = 0;
                duplicateCount++;
                duplicateLabels[record.Label] = duplicateCount;

                if (duplicateCount > 1)
                {
                    string suffix = string.IsNullOrEmpty(record.ResourcePath)
                        ? duplicateCount.ToString()
                        : record.ResourcePath.Substring(record.ResourcePath.LastIndexOf('/') + 1);
                    record.Label += "  [" + suffix + "]";
                    record.SearchText += " " + suffix;
                }

                itemSpawnEntries.Add(record.Item);
                itemSpawnLabels.Add(record.Label);
            }

            selectedItemSpawnIndex = 0;
            if (!string.IsNullOrEmpty(previousIdentity))
            {
                for (int i = 0; i < itemSpawnCatalogRecords.Count; i++)
                {
                    if (string.Equals(
                        GetItemSpawnIdentity(itemSpawnCatalogRecords[i].Item),
                        previousIdentity,
                        StringComparison.OrdinalIgnoreCase))
                    {
                        selectedItemSpawnIndex = i;
                        break;
                    }
                }
            }

            itemCatalogInitialized = true;
            Item currentSelection = selectedItemSpawnIndex >= 0 &&
                selectedItemSpawnIndex < itemSpawnCatalogRecords.Count
                ? itemSpawnCatalogRecords[selectedItemSpawnIndex].Item
                : null;
            if (!object.ReferenceEquals(previouslySelected, currentSelection))
                spawnPreviewSelectionDirty = true;

            featureStatus = "Item catalog: " + itemSpawnCatalogRecords.Count + " compatible entries.";
        }

        private void SpawnSelectedItem()
        {
            if (!cachedHostOrSolo)
            {
                featureStatus = "Item spawning is available only in host or solo mode.";
                return;
            }

            if (!itemCatalogInitialized)
                RefreshItemSpawnCatalog();

            if (itemSpawnCatalogRecords.Count == 0)
            {
                featureStatus = "No compatible game item prefabs were found.";
                return;
            }

            selectedItemSpawnIndex = Mathf.Clamp(
                selectedItemSpawnIndex, 0, itemSpawnCatalogRecords.Count - 1);
            ItemSpawnCatalogRecord record = itemSpawnCatalogRecords[selectedItemSpawnIndex];
            Item item = record != null ? record.Item : null;
            if (item == null || item.prefab == null)
            {
                featureStatus = "Selected item is no longer available. Refresh the catalog.";
                return;
            }

            string resourcePath = GetItemSpawnResourcePath(item);
            GameObject localPrefab = GetItemSpawnLocalPrefab(item);
            Vector3 position = GetForwardSpawnPosition(2f);
            Quaternion rotation = Quaternion.identity;

            try
            {
                if (SemiFunc.IsMultiplayer())
                {
                    if (string.IsNullOrEmpty(resourcePath))
                    {
                        featureStatus = "This item has no network resource path and cannot be spawned in multiplayer.";
                        return;
                    }

                    PhotonNetwork.InstantiateRoomObject(resourcePath, position, rotation, 0, null);
                }
                else
                {
                    if (localPrefab == null)
                    {
                        featureStatus = "The game did not provide a local prefab for " + record.Label + ".";
                        return;
                    }

                    if (!IsCompatibleItemSpawnPrefab(localPrefab))
                    {
                        featureStatus = "The selected prefab is not a compatible physical item.";
                        RefreshItemSpawnCatalog();
                        return;
                    }

                    UnityEngine.Object.Instantiate(localPrefab, position, rotation);
                }

                featureStatus = "Spawned: " + record.Label + ".";
            }
            catch (Exception ex)
            {
                featureStatus = "Item spawn: " + (ex.InnerException ?? ex).Message;
            }
        }

        // ============================================================
        // VALUABLE SPAWNER
        // ============================================================

        private void RefreshValuableSpawnCatalog()
        {
            spawnCatalogVersion++;
            valuableSpawnEntries.Clear();
            valuableSpawnLabels.Clear();

            // The active level is not always the best source for the catalog.
            // Some vanilla/modded levels intentionally have an empty ValuablePresets
            // list and inherit the generic/proxy pool registered elsewhere.
            // Build the catalog from the active level first, then fall back to every
            // registered level and finally loaded LevelValuables assets.
            HashSet<string> seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            LevelGenerator generator = LevelGenerator.Instance;
            Level activeLevel = generator != null ? generator.Level : null;

            if (activeLevel != null)
                AddValuablePresets(activeLevel.ValuablePresets, seenPaths);

            RunManager runManager = RunManager.instance;
            if (runManager != null && runManager.levels != null)
            {
                for (int i = 0; i < runManager.levels.Count; i++)
                {
                    Level level = runManager.levels[i];
                    if (level == null || level == activeLevel)
                        continue;

                    AddValuablePresets(level.ValuablePresets, seenPaths);
                }
            }

            // Last-resort fallback for registered/modded presets that are loaded
            // as assets but are not currently present in RunManager.levels.
            if (valuableSpawnEntries.Count == 0)
            {
                LevelValuables[] loadedPresets =
                    Resources.FindObjectsOfTypeAll<LevelValuables>();

                if (loadedPresets != null)
                {
                    for (int i = 0; i < loadedPresets.Length; i++)
                    {
                        LevelValuables preset = loadedPresets[i];
                        if (preset == null)
                            continue;

                        AddValuablePreset(preset, seenPaths);
                    }
                }
            }

            if (selectedValuableIndex >= valuableSpawnEntries.Count)
                selectedValuableIndex = Mathf.Max(0, valuableSpawnEntries.Count - 1);

            featureStatus = "Valuable catalog: " + valuableSpawnEntries.Count + " entries.";
        }

        private void AddValuablePresets(
            List<LevelValuables> presets,
            HashSet<string> seenPaths)
        {
            if (presets == null)
                return;

            for (int i = 0; i < presets.Count; i++)
                AddValuablePreset(presets[i], seenPaths);
        }

        private void AddValuablePreset(
            LevelValuables lv,
            HashSet<string> seenPaths)
        {
            if (lv == null)
                return;

            AddValuableRefs(lv.tiny, seenPaths);
            AddValuableRefs(lv.small, seenPaths);
            AddValuableRefs(lv.medium, seenPaths);
            AddValuableRefs(lv.big, seenPaths);
            AddValuableRefs(lv.wide, seenPaths);
            AddValuableRefs(lv.tall, seenPaths);
            AddValuableRefs(lv.veryTall, seenPaths);
        }

        private void AddValuableRefs(
            List<PrefabRef> list,
            HashSet<string> seenPaths)
        {
            if (list == null)
                return;

            for (int i = 0; i < list.Count; i++)
            {
                PrefabRef prefab = list[i];
                if (prefab == null)
                    continue;

                string path;
                try { path = prefab.ResourcePath; }
                catch { continue; }

                if (string.IsNullOrEmpty(path))
                    continue;

                if (!seenPaths.Add(path))
                    continue;

                valuableSpawnEntries.Add(prefab);
                valuableSpawnLabels.Add(CleanItemName(prefab.PrefabName));
            }
        }

        // Kept for compatibility with any older call sites in this partial class.
        private void AddValuableRefs(List<PrefabRef> list)
        {
            HashSet<string> seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < valuableSpawnEntries.Count; i++)
            {
                PrefabRef existing = valuableSpawnEntries[i];
                if (existing == null)
                    continue;

                try
                {
                    if (!string.IsNullOrEmpty(existing.ResourcePath))
                        seenPaths.Add(existing.ResourcePath);
                }
                catch { }
            }

            AddValuableRefs(list, seenPaths);
        }

        private void SpawnSelectedValuable()
        {
            if (!cachedHostOrSolo)
            {
                featureStatus = "Valuable spawning is available only in host or solo mode.";
                return;
            }

            if (valuableSpawnEntries.Count == 0)
                RefreshValuableSpawnCatalog();

            if (valuableSpawnEntries.Count == 0)
            {
                featureStatus = "Valuable catalog is empty (start a level).";
                return;
            }

            PrefabRef template = valuableSpawnEntries[
                Mathf.Clamp(selectedValuableIndex, 0, valuableSpawnEntries.Count - 1)];

            Vector3 position = GetForwardSpawnPosition(2f);
            Quaternion rotation = Quaternion.identity;

            try
            {
                if (SemiFunc.IsMultiplayer())
                {
                    PhotonNetwork.InstantiateRoomObject(
                        template.ResourcePath, position, rotation, 0, null);
                }
                else
                {
                    GameObject prefab = template.Prefab;
                    if (prefab == null)
                    {
                        featureStatus = "Prefab() did not return an object for " +
                            valuableSpawnLabels[selectedValuableIndex] + ".";
                        return;
                    }
                    UnityEngine.Object.Instantiate(prefab, position, rotation);
                }

                featureStatus = "Valuable spawned: " +
                    valuableSpawnLabels[selectedValuableIndex] + ".";
            }
            catch (Exception ex)
            {
                featureStatus = "Valuable spawn: " + (ex.InnerException ?? ex).Message;
            }
        }

        // ============================================================
        // COSMETIC BOX SPAWNER
        // ============================================================

        private void SpawnSelectedCosmeticBox()
        {
            if (!cachedHostOrSolo)
            {
                featureStatus = "Cosmetic box spawning is available only in host or solo mode.";
                return;
            }

            ValuableDirector director = ValuableDirector.instance;
            if (director == null || director.cosmeticWorldObjectSetups == null)
            {
                featureStatus = "ValuableDirector not found.";
                return;
            }

            SemiFunc.Rarity targetRarity = (SemiFunc.Rarity)selectedCosmeticBoxIndex;

            ValuableDirector.CosmeticWorldObjectSetup setup = null;
            for (int i = 0; i < director.cosmeticWorldObjectSetups.Count; i++)
            {
                ValuableDirector.CosmeticWorldObjectSetup candidate = director.cosmeticWorldObjectSetups[i];
                if (candidate == null || candidate.prefab == null)
                    continue;

                if (candidate.rarity == targetRarity)
                {
                    setup = candidate;
                    break;
                }
            }

            if (setup == null)
            {
                featureStatus = "Setup not found for: " + cosmeticBoxLabels[selectedCosmeticBoxIndex] + ".";
                return;
            }

            Vector3 position = GetForwardSpawnPosition(2.5f);
            Quaternion rotation = Quaternion.identity;

            try
            {
                if (SemiFunc.IsMultiplayer())
                {
                    PhotonNetwork.InstantiateRoomObject(
                        setup.prefab.ResourcePath, position, rotation, 0, null);
                }
                else
                {
                    GameObject prefab = setup.prefab.Prefab;
                    if (prefab == null)
                    {
                        featureStatus = "Prefab() did not return an object.";
                        return;
                    }
                    UnityEngine.Object.Instantiate(prefab, position, rotation);
                }

                featureStatus = "Cosmetic box spawned: " +
                    cosmeticBoxLabels[selectedCosmeticBoxIndex] + ".";
            }
            catch (Exception ex)
            {
                featureStatus = "Cosmetic box: " + (ex.InnerException ?? ex).Message;
            }
        }

        private Vector3 GetForwardSpawnPosition(float distance)
        {
            Camera cam = GetEspCamera();

            if (cam != null)
                return cam.transform.position + cam.transform.forward * distance + Vector3.down * 0.25f;

            return localPlayer != null
                ? localPlayer.transform.position + localPlayer.transform.forward * distance
                : Vector3.zero;
        }

        // ============================================================
        // LEVEL / MAP FILTER
        // ============================================================

        // Reveal the complete layout locally by generating map visuals for every
        // floor/wall source currently present in the generated level. This is a
        // client-side map operation; it does not alter game progression or loot.
        private void RevealEntireMap()
        {
            Map map = Map.Instance;
            LevelGenerator generator = LevelGenerator.Instance;

            if (map == null)
            {
                featureStatus = "Map is not initialized yet.";
                return;
            }

            if (generator == null || !generator.Generated)
            {
                featureStatus = "Start a level before revealing the map.";
                return;
            }

            if (SemiFunc.RunIsShop() || SemiFunc.RunIsArena() || SemiFunc.RunIsLobby())
            {
                featureStatus = "Full map reveal is available only during a generated level.";
                return;
            }

            try
            {
                // The actual exploration state belongs to RoomVolume. Adding floor/wall
                // sprites alone does not clear the game's unexplored-room state.
                RoomVolume[] rooms = UnityEngine.Object.FindObjectsOfType<RoomVolume>(true);
                int roomsFound = rooms != null ? rooms.Length : 0;
                int roomsExplored = 0;

                for (int i = 0; i < roomsFound; i++)
                {
                    RoomVolume room = rooms[i];
                    if (room == null)
                        continue;

                    try
                    {
                        room.SetExplored();
                        roomsExplored++;
                    }
                    catch
                    {
                        // Keep processing remaining rooms if a single custom room fails.
                    }
                }

                // MapObject.parent points back to the world object represented by a map tile.
                // Use it to avoid creating duplicate visuals for already mapped pieces.
                HashSet<Transform> mappedSources = new HashSet<Transform>();
                FieldInfo parentField = FindInstanceFieldInHierarchy(typeof(MapObject), "parent");
                MapObject[] existingMapObjects = map.GetComponentsInChildren<MapObject>(true);

                if (parentField != null)
                {
                    for (int i = 0; i < existingMapObjects.Length; i++)
                    {
                        MapObject mapObject = existingMapObjects[i];
                        if (mapObject == null)
                            continue;

                        Transform source = parentField.GetValue(mapObject) as Transform;
                        if (source != null)
                            mappedSources.Add(source);
                    }
                }

                int floorsAdded = 0;
                int wallsAdded = 0;
                int floorsFound = 0;
                int wallsFound = 0;

                DirtFinderMapFloor[] floors = UnityEngine.Object.FindObjectsOfType<DirtFinderMapFloor>(true);
                for (int i = 0; i < floors.Length; i++)
                {
                    DirtFinderMapFloor floor = floors[i];
                    if (floor == null)
                        continue;

                    floorsFound++;
                    if (mappedSources.Contains(floor.transform))
                        continue;

                    try
                    {
                        mappedSources.Add(floor.transform);
                        map.AddFloor(floor);
                        floorsAdded++;
                    }
                    catch
                    {
                        mappedSources.Remove(floor.transform);
                    }
                }

                DirtFinderMapWall[] walls = UnityEngine.Object.FindObjectsOfType<DirtFinderMapWall>(true);
                for (int i = 0; i < walls.Length; i++)
                {
                    DirtFinderMapWall wall = walls[i];
                    if (wall == null)
                        continue;

                    wallsFound++;
                    if (mappedSources.Contains(wall.transform))
                        continue;

                    try
                    {
                        mappedSources.Add(wall.transform);
                        map.AddWall(wall);
                        wallsAdded++;
                    }
                    catch
                    {
                        mappedSources.Remove(wall.transform);
                    }
                }

                if (roomsFound == 0 && floorsFound == 0 && wallsFound == 0)
                {
                    featureStatus = "No room or map geometry sources found in this level.";
                    return;
                }

                featureStatus = "Map revealed locally: " + roomsExplored + "/" + roomsFound +
                    " rooms explored, " + floorsAdded + " floor pieces and " + wallsAdded +
                    " wall pieces added.";
            }
            catch (Exception ex)
            {
                featureStatus = "Map reveal failed: " + (ex.InnerException ?? ex).Message;
            }
        }

        private void RefreshLevelCatalog()
        {
            levelEntries.Clear();
            levelLabels.Clear();

            RunManager run = RunManager.instance;
            if (run == null || run.levels == null)
                return;

            for (int i = 0; i < run.levels.Count; i++)
            {
                Level level = run.levels[i];
                if (level == null)
                    continue;

                levelEntries.Add(level);
                string name = !string.IsNullOrEmpty(level.NarrativeName)
                    ? level.NarrativeName
                    : level.name;
                levelLabels.Add(name);
            }

            if (selectedMapIndex >= levelEntries.Count)
                selectedMapIndex = Mathf.Max(0, levelEntries.Count - 1);

            if (!completedLevelsInitialized)
            {
                requestedCompletedLevels = Mathf.Clamp(run.levelsCompleted, 0, MaxCompletedLevels);
                completedLevelsInitialized = true;
            }
        }

        private void ApplyCompletedLevels()
        {
            if (!cachedHostOrSolo)
            {
                featureStatus = "Changing completed levels is available only in host or solo mode.";
                return;
            }

            RunManager run = RunManager.instance;
            if (run == null)
            {
                featureStatus = "RunManager not found.";
                return;
            }

            try
            {
                // Completed levels is a progression counter, not a level-list index.
                // Do not clamp it to run.levels.Count - 1 (often only 3 or 4 maps).
                int targetCompleted = Mathf.Max(0, requestedCompletedLevels);
                run.levelsCompleted = targetCompleted;
                SemiFunc.StatSetRunLevel(targetCompleted);
                run.UpdateMoonLevel();
                requestedCompletedLevels = targetCompleted;
                completedLevelsInitialized = true;

                int maxMoon = run.moons != null && run.moons.Count > 0 ? run.moons.Count : 10;
                requestedMoonLevel = Mathf.Clamp(run.CalculateMoonLevel(targetCompleted), 0, maxMoon);
                moonLevelInitialized = true;
                featureStatus = "Completed level count set to: " + targetCompleted + ".";
            }
            catch (Exception ex)
            {
                featureStatus = "Level: " + ex.Message;
            }
        }

        private void ApplyMoonLevel()
        {
            if (!cachedHostOrSolo)
            {
                featureStatus = "Moon management is available only in host or solo mode.";
                return;
            }

            RunManager run = RunManager.instance;
            if (run == null)
            {
                featureStatus = "RunManager not found.";
                return;
            }

            if (run.moons == null || run.moons.Count == 0)
            {
                featureStatus = "Moon data is not available yet. Start a run and try again.";
                return;
            }

            try
            {
                int targetMoon = Mathf.Clamp(requestedMoonLevel, 0, run.moons.Count);

                // RunManager derives the moon tier as (levelsCompleted + 1) / 5.
                // Set the corresponding milestone so normal progression keeps the chosen tier.
                int targetCompleted = targetMoon <= 0 ? 0 : targetMoon * 5 - 1;
                targetCompleted = Mathf.Clamp(targetCompleted, 0, MaxCompletedLevels);

                run.levelsCompleted = targetCompleted;
                SemiFunc.StatSetRunLevel(targetCompleted);
                run.UpdateMoonLevel();

                requestedCompletedLevels = Mathf.Clamp(run.levelsCompleted, 0, MaxCompletedLevels);
                completedLevelsInitialized = true;
                requestedMoonLevel = Mathf.Clamp(run.CalculateMoonLevel(targetCompleted), 0, run.moons.Count);
                moonLevelInitialized = true;

                string moonName = targetMoon > 0 ? run.MoonGetName(targetMoon) : "No moon tier";
                featureStatus = "Moon tier set to " + targetMoon + " (" + moonName + "). Levels completed: " + targetCompleted + ".";
            }
            catch (Exception ex)
            {
                featureStatus = "Moon management: " + (ex.InnerException ?? ex).Message;
            }
        }

        private void NextLevel()
        {
            if (!cachedHostOrSolo)
            {
                featureStatus = "Advancing to the next level is available only in host or solo mode.";
                return;
            }

            RunManager run = RunManager.instance;
            if (run == null)
            {
                featureStatus = "RunManager not found.";
                return;
            }

            try
            {
                run.ChangeLevel(true, false, RunManager.ChangeLevelType.Normal);
                featureStatus = "Next-level transition requested.";
            }
            catch (Exception ex)
            {
                featureStatus = "Next level: " + ex.Message;
            }
        }

        private void JumpToSelectedLevel()
        {
            if (!cachedHostOrSolo)
            {
                featureStatus = "Changing levels is available only in host or solo mode.";
                return;
            }

            RunManager run = RunManager.instance;
            if (run == null || run.levels == null || run.levels.Count == 0)
            {
                featureStatus = "RunManager not found.";
                return;
            }

            try
            {
                int target = Mathf.Clamp(selectedMapIndex, 0, run.levels.Count - 1);
                Level targetLevel = run.levels[target];
                if (targetLevel == null)
                {
                    featureStatus = "Level not found.";
                    return;
                }

                run.levelCurrent = targetLevel;
                run.levelsCompleted = target;
                requestedCompletedLevels = Mathf.Clamp(target, 0, MaxCompletedLevels);
                completedLevelsInitialized = true;

                if (SemiFunc.IsMultiplayer())
                {
                    FieldInfo punField = CollectorGetCachedField(typeof(RunManager), "runManagerPUN");
                    object runPun = punField != null ? punField.GetValue(run) : null;
                    if (runPun != null)
                    {
                        FieldInfo pvField = CollectorGetCachedField(runPun.GetType(), "photonView");
                        object pvObj = pvField != null ? pvField.GetValue(runPun) : null;
                        PhotonView pv = pvObj as PhotonView;
                        if (pv != null)
                        {
                            try
                            {
                                pv.RPC("UpdateLevelRPC", RpcTarget.OthersBuffered,
                                    new object[] { targetLevel.name, target, false });
                            }
                            catch { }
                        }
                    }
                }

                run.RestartScene();
                featureStatus = "Transitioning to level: " + levelLabels[target] + ".";
            }
            catch (Exception ex)
            {
                featureStatus = "Level jump: " + (ex.InnerException ?? ex).Message;
            }
        }

        private void ToggleSelectedMapBan()
        {
            if (!cachedHostOrSolo)
            {
                featureStatus = "The map filter is available only in host or solo mode.";
                return;
            }

            if (selectedMapIndex < 0 || selectedMapIndex >= levelEntries.Count)
                return;

            if (bannedMapIndexes.Contains(selectedMapIndex))
                bannedMapIndexes.Remove(selectedMapIndex);
            else
                bannedMapIndexes.Add(selectedMapIndex);

            featureStatus = IsSelectedMapBanned()
                ? "Map removed from the selection pool."
                : "Map returned to the selection pool.";
        }

        private bool IsSelectedMapBanned()
        {
            return bannedMapIndexes.Contains(selectedMapIndex);
        }

        // ============================================================
        // COSMETICS
        // ============================================================

        private void UnlockAllCosmetics()
        {
            try
            {
                if (MetaManager.instance == null)
                {
                    featureStatus = "MetaManager not found.";
                    return;
                }

                MetaManager.instance.CosmeticUnlockAll();
                featureStatus = "All cosmetics unlocked.";
            }
            catch (Exception ex)
            {
                featureStatus = "Unlock cosmetics: " + ex.Message;
            }
        }

        private void ResetCosmetics()
        {
            try
            {
                if (MetaManager.instance == null)
                {
                    featureStatus = "MetaManager not found.";
                    return;
                }

                MetaManager.instance.Reset();
                featureStatus = "Cosmetics reset.";
            }
            catch (Exception ex)
            {
                featureStatus = "Reset cosmetics: " + ex.Message;
            }
        }

        // ============================================================
        // CHAMS
        // ============================================================
        //
        // Pipeline (built-in render pipeline, used by R.E.P.O.):
        //   1. A CommandBuffer is attached to the active gameplay camera at
        //      CameraEvent.AfterForwardAlpha. At that point the camera target still
        //      owns a valid depth buffer, so occlusion-aware passes work and the
        //      result goes through the game's own post-processing (pixel look).
        //   2. The renderers of an object are collected once (GetRootRenderers); the timer
        //      only decides which objects are in range.
        //   3. The buffer is re-recorded every LateUpdate. DrawRenderer resolves the
        //      renderer's transform / skinning at execution time, so animation is exact.
        //   4. Two passes per sub-mesh:
        //        - hidden  : ZTest Greater   -> only the parts behind walls
        //        - visible : ZTest LessEqual -> only the parts in direct line of sight
        //      Past the map distance (MapLimit.cs) there are no walls and no depth, so
        //      those objects get one pass without a depth test instead.
        //
        // The previous version relied on MonoBehaviour.OnPreRender, which Unity only
        // invokes for scripts attached to a Camera. MainController is not on a camera,
        // so the buffer was never filled and nothing was drawn.

        private const float PlayerChamsRendererRefreshInterval = 0.50f;
        private const float PlayerChamsLodReleaseDistance = 75f;
        private const float PlayerChamsFarClipMargin = 25f;
        private const CameraEvent PlayerChamsCameraEvent = CameraEvent.AfterForwardAlpha;

        // ---- Shared chams helpers ---------------------------------------------------
        private const bool ChamsFrustumCulling = true;
        private const float ChamsLodThrottleInterval = 0.10f;
        private const float ChamsMinGroupRadius = 1.5f;
        private const float ChamsMaxGroupRadius = 40f;
        private const float ChamsNoCullRadius = 1000000f;

        private readonly Dictionary<Material, Color> chamsAppliedColors =
            new Dictionary<Material, Color>(8);
        private float playerChamsLodTimer;
        private float worldChamsLodTimer;
        private int playerChamsGroupCounter;
        private int worldChamsGroupCounter;

        private static void EnsureChamsFrustum(Camera camera)
        {
            EnsureCameraBasis(camera);
        }

        // Sphere vs. side planes of the view frustum, using the camera basis only.
        // The radius gets a margin that grows with distance so fast turns never pop.
        private static bool ChamsGroupInFrustum(Vector3 center, float radius, float distanceSqr)
        {
            if (!ChamsFrustumCulling || radius >= ChamsNoCullRadius)
                return true;

            float r = radius + 0.5f + 0.07f * Mathf.Sqrt(distanceSqr);
            Vector3 d = center - camBasisPos;

            float z = Vector3.Dot(d, camBasisFwd);
            if (z < -r)
                return false;

            float x = Mathf.Abs(Vector3.Dot(d, camBasisRight));
            if ((z * camBasisTanH - x) * camBasisNormH < -r)
                return false;

            float y = Mathf.Abs(Vector3.Dot(d, camBasisUp));
            if ((z * camBasisTanV - y) * camBasisNormV < -r)
                return false;

            return true;
        }

        private static float FinishChamsGroupRadius(float reach)
        {
            float radius = reach * 1.15f + 1f;
            if (radius > ChamsMaxGroupRadius)
                return ChamsNoCullRadius; // suspicious bounds: never cull this group
            return Mathf.Max(radius, ChamsMinGroupRadius);
        }

        // Material.color is a native setter; it is only written when the value changed.
        private void ApplyChamsColor(Material material, Color color)
        {
            if (material == null)
                return;

            Color previous;
            if (chamsAppliedColors.TryGetValue(material, out previous) &&
                previous.r == color.r && previous.g == color.g &&
                previous.b == color.b && previous.a == color.a)
                return;

            material.color = color;
            chamsAppliedColors[material] = color;
        }

        private struct ChamsRenderTarget
        {
            public Renderer Renderer;
            public int SubMeshCount;
            public PlayerAvatar Owner;
            public int Group;
            public float Radius;
        }

        private sealed class ChamsLodTarget
        {
            public LODGroup Group;
            public PlayerAvatar Owner;
            public int FallbackLod;
            public Renderer[] AllRenderers;
            public bool Forced;
        }

        private readonly List<ChamsRenderTarget> playerChamsTargets = new List<ChamsRenderTarget>(64);
        private readonly HashSet<Renderer> playerChamsRendererSet = new HashSet<Renderer>();
        private readonly Dictionary<LODGroup, ChamsLodTarget> playerChamsLodTargets =
            new Dictionary<LODGroup, ChamsLodTarget>();
        private readonly HashSet<LODGroup> playerChamsLodSeen = new HashSet<LODGroup>();
        private readonly List<LODGroup> playerChamsLodStale = new List<LODGroup>(8);
        private float playerChamsRendererTimer;
        private float playerChamsRetryTimer;
        private int playerChamsCachedPlayerCount = -1;
        private bool playerChamsShaderMissingReported;
        private bool playerChamsRuntimeErrorReported;

        /// <summary>
        /// Called once per frame from LateUpdate (after the game has finished moving
        /// and animating characters). Owns the whole chams lifecycle.
        /// </summary>
        private void UpdatePlayerChams()
        {
            if (!playerChams || authorization == null || !authorization.IsAuthorized ||
                !Sentinel_Cicada_Cerbe.SCC.GroupAllowed(Sentinel_Cicada_Cerbe.SccFeatureGroup.Visuals))
            {
                if (playerChamsCommandBuffer != null || playerChamsTargets.Count > 0 ||
                    playerChamsLodTargets.Count > 0)
                    CleanupPlayerChams();
                return;
            }

            if (playerChamsRetryTimer > 0f)
            {
                playerChamsRetryTimer = Mathf.Max(0f, playerChamsRetryTimer - Time.unscaledDeltaTime);
                if (playerChamsRetryTimer > 0f)
                    return;
            }

            try
            {
                Camera camera = ResolvePlayerChamsCamera();
                if (camera == null)
                {
                    // Restore LOD state during loading and detach from a destroyed camera.
                    RestorePlayerChamsLodForces();
                    DetachPlayerChamsFromCamera();
                    playerChamsRendererTimer = 0f;
                    return;
                }

                if (!EnsurePlayerChamsResources())
                {
                    playerChamsRetryTimer = 1f;
                    return;
                }

                AttachPlayerChamsToCamera(camera);
                ApplyPlayerChamsColors();

                playerChamsRendererTimer -= Time.unscaledDeltaTime;
                if (playerChamsRendererTimer <= 0f || playerChamsCachedPlayerCount != playerEntries.Count)
                {
                    playerChamsRendererTimer = PlayerChamsRendererRefreshInterval;
                    RebuildPlayerChamsTargets();
                }

                // LOD fallback scans every LOD renderer; 10 Hz is indistinguishable and cheap.
                playerChamsLodTimer -= Time.unscaledDeltaTime;
                if (playerChamsLodTimer <= 0f)
                {
                    playerChamsLodTimer = ChamsLodThrottleInterval;
                    UpdatePlayerChamsLodFallback(camera);
                }
                RecordPlayerChamsCommands();
            }
            catch (Exception ex)
            {
                // A scene transition or a cosmetic changing its mesh must not leave
                // a stale command buffer attached to a camera or a forced LOD behind.
                if (!playerChamsRuntimeErrorReported)
                {
                    playerChamsRuntimeErrorReported = true;
                    featureStatus = "Player Chams recovered from a rendering error. See the BepInEx log.";

                }

                CleanupPlayerChams();
                playerChamsRetryTimer = 1f;
            }
        }

        private Camera ResolvePlayerChamsCamera()
        {
            Camera camera = GetEspCamera();
            if (camera == null || !camera.isActiveAndEnabled)
                return null;

            return camera;
        }

        private bool EnsurePlayerChamsResources()
        {
            if (playerChamsCommandBuffer == null)
                playerChamsCommandBuffer = new CommandBuffer { name = "Insightware Player Chams" };

            if (playerChamsHiddenMaterial != null && playerChamsVisibleMaterial != null &&
                playerChamsFarMaterial != null)
                return true;

            // Hidden/Internal-Colored is always included in player builds (used by GL/Gizmos)
            // and exposes _ZTest/_ZWrite/_Cull/_SrcBlend/_DstBlend/_ZBias as properties.
            Shader shader = Shader.Find("Hidden/Internal-Colored");
            if (shader == null)
            {
                if (!playerChamsShaderMissingReported)
                {
                    playerChamsShaderMissingReported = true;
                    featureStatus = "Player Chams: shader Hidden/Internal-Colored not found.";
                }
                return false;
            }

            if (playerChamsHiddenMaterial == null)
                playerChamsHiddenMaterial = CreatePlayerChamsMaterial(shader, CompareFunction.Greater, 0f, 3001);

            if (playerChamsVisibleMaterial == null)
                playerChamsVisibleMaterial = CreatePlayerChamsMaterial(shader, CompareFunction.LessEqual, -1f, 3002);

            if (playerChamsFarMaterial == null)
                playerChamsFarMaterial = CreatePlayerChamsMaterial(shader, CompareFunction.Always, 0f, 3001);

            return playerChamsHiddenMaterial != null && playerChamsVisibleMaterial != null &&
                   playerChamsFarMaterial != null;
        }

        private static Material CreatePlayerChamsMaterial(Shader shader, CompareFunction zTest, float zBias, int renderQueue)
        {
            Material material = new Material(shader)
            {
                name = "Insightware Chams (" + zTest + ")",
                hideFlags = HideFlags.HideAndDontSave,
                renderQueue = renderQueue
            };

            material.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
            material.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
            material.SetInt("_ZWrite", 0);
            material.SetInt("_ZTest", (int)zTest);
            material.SetInt("_Cull", (int)CullMode.Back);
            material.SetFloat("_ZBias", zBias);
            return material;
        }

        private void ApplyPlayerChamsColors()
        {
            float alpha = Mathf.Clamp01(playerChamsOpacity);

            Color hidden = playerChamsHiddenColor;
            hidden.a = alpha;
            ApplyChamsColor(playerChamsHiddenMaterial, hidden);
            ApplyChamsColor(playerChamsFarMaterial, hidden);

            Color visible = playerChamsVisibleColor;
            visible.a = alpha;
            ApplyChamsColor(playerChamsVisibleMaterial, visible);
        }

        private void AttachPlayerChamsToCamera(Camera camera)
        {
            if (playerChamsCommandBuffer == null)
                return;

            // Unity's overloaded == treats destroyed cameras as null, so a camera that
            // died during a scene change is detected here and replaced.
            if (playerChamsCamera == camera && playerChamsCamera != null)
                return;

            DetachPlayerChamsFromCamera();

            camera.AddCommandBuffer(PlayerChamsCameraEvent, playerChamsCommandBuffer);
            playerChamsCamera = camera;
        }

        private void DetachPlayerChamsFromCamera()
        {
            if (playerChamsCamera != null && playerChamsCommandBuffer != null)
            {
                try { playerChamsCamera.RemoveCommandBuffer(PlayerChamsCameraEvent, playerChamsCommandBuffer); }
                catch { }
            }

            playerChamsCamera = null;
        }

        private void RebuildPlayerChamsTargets()
        {
            playerChamsTargets.Clear();
            playerChamsRendererSet.Clear();
            playerChamsLodSeen.Clear();
            playerChamsGroupCounter = 0;
            playerChamsCachedPlayerCount = playerEntries.Count;

            for (int i = 0; i < playerEntries.Count; i++)
            {
                PlayerAvatar player = playerEntries[i];
                if (player == null || IsLocalPlayer(player) || !player.gameObject.activeInHierarchy)
                    continue;

                CollectPlayerChamsRenderers(player, player.transform);
                CollectPlayerChamsLodGroups(player, player.transform);

                // R.E.P.O. can detach avatar visuals from the PlayerAvatar hierarchy.
                Component visuals = GetMemberValue<Component>(player, typeof(PlayerAvatar), "playerAvatarVisuals");
                if (visuals != null && !visuals.transform.IsChildOf(player.transform))
                {
                    CollectPlayerChamsRenderers(player, visuals.transform);
                    CollectPlayerChamsLodGroups(player, visuals.transform);
                }
            }

            // Drop stale LOD groups after players leave/change scene, restoring any
            // temporary LOD override first. This prevents state leaking between scenes.
            playerChamsLodStale.Clear();
            foreach (KeyValuePair<LODGroup, ChamsLodTarget> pair in playerChamsLodTargets)
            {
                if (pair.Key == null || !playerChamsLodSeen.Contains(pair.Key))
                    playerChamsLodStale.Add(pair.Key);
            }

            for (int i = 0; i < playerChamsLodStale.Count; i++)
            {
                LODGroup staleGroup = playerChamsLodStale[i];
                ChamsLodTarget staleTarget;
                if (playerChamsLodTargets.TryGetValue(staleGroup, out staleTarget))
                    RestorePlayerChamsLodForce(staleTarget);
                playerChamsLodTargets.Remove(staleGroup);
            }
        }

        private void CollectPlayerChamsRenderers(PlayerAvatar owner, Transform root)
        {
            if (root == null)
                return;

            Renderer[] renderers = GetRootRenderers(root).Renderers;
            int groupId = playerChamsGroupCounter++;
            int firstIndex = playerChamsTargets.Count;

            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer renderer = renderers[i];
                if (renderer == null || !playerChamsRendererSet.Add(renderer))
                    continue;

                // Shadow-only renderers are never drawn: drop them here instead of
                // re-checking every frame.
                if (renderer.shadowCastingMode == ShadowCastingMode.ShadowsOnly)
                    continue;

                int subMeshCount = GetPlayerChamsSubMeshCount(renderer);
                if (subMeshCount <= 0)
                    continue;

                playerChamsTargets.Add(new ChamsRenderTarget
                {
                    Renderer = renderer,
                    SubMeshCount = subMeshCount,
                    Owner = owner,
                    Group = groupId,
                    Radius = ChamsNoCullRadius
                });
            }

            int endIndex = playerChamsTargets.Count;
            if (endIndex > firstIndex && owner != null)
            {
                Vector3 center = owner.transform.position;
                float reach = 0f;
                for (int j = firstIndex; j < endIndex; j++)
                {
                    Bounds b = playerChamsTargets[j].Renderer.bounds;
                    float r = (b.center - center).magnitude + b.extents.magnitude;
                    if (r > reach) reach = r;
                }

                float radius = FinishChamsGroupRadius(reach);
                for (int j = firstIndex; j < endIndex; j++)
                {
                    ChamsRenderTarget t = playerChamsTargets[j];
                    t.Radius = radius;
                    playerChamsTargets[j] = t;
                }
            }
        }

        private void CollectPlayerChamsLodGroups(PlayerAvatar owner, Transform root)
        {
            if (owner == null || root == null)
                return;

            LODGroup[] groups = GetRootRenderers(root).LodGroups;
            for (int i = 0; i < groups.Length; i++)
            {
                LODGroup group = groups[i];
                if (group == null || playerChamsLodSeen.Contains(group))
                    continue;

                // Known group: the LOD layout does not change at runtime, so skip the
                // GetLODs() call (allocates) and the renderer array rebuild.
                ChamsLodTarget knownTarget;
                if (playerChamsLodTargets.TryGetValue(group, out knownTarget))
                {
                    playerChamsLodSeen.Add(group);
                    knownTarget.Owner = owner;
                    continue;
                }

                LOD[] lods;
                try { lods = group.GetLODs(); }
                catch { continue; }
                if (lods == null || lods.Length == 0)
                    continue;

                int fallbackLod = -1;
                for (int lodIndex = lods.Length - 1; lodIndex >= 0; lodIndex--)
                {
                    Renderer[] renderers = lods[lodIndex].renderers;
                    if (renderers == null)
                        continue;

                    bool containsGeometry = false;
                    for (int r = 0; r < renderers.Length; r++)
                    {
                        if (GetPlayerChamsSubMeshCount(renderers[r]) > 0)
                        {
                            containsGeometry = true;
                            break;
                        }
                    }

                    if (containsGeometry)
                    {
                        fallbackLod = lodIndex;
                        break;
                    }
                }

                if (fallbackLod < 0)
                    continue;

                // Cache all LOD renderers. We only force the lowest geometry-bearing
                // LOD if Unity has culled every renderer in the group at long range.
                int rendererCount = 0;
                for (int lodIndex = 0; lodIndex < lods.Length; lodIndex++)
                    if (lods[lodIndex].renderers != null)
                        rendererCount += lods[lodIndex].renderers.Length;

                Renderer[] allRenderers = new Renderer[rendererCount];
                int writeIndex = 0;
                for (int lodIndex = 0; lodIndex < lods.Length; lodIndex++)
                {
                    Renderer[] lodRenderers = lods[lodIndex].renderers;
                    if (lodRenderers == null)
                        continue;
                    for (int r = 0; r < lodRenderers.Length; r++)
                        allRenderers[writeIndex++] = lodRenderers[r];
                }

                playerChamsLodSeen.Add(group);
                ChamsLodTarget target;
                if (playerChamsLodTargets.TryGetValue(group, out target))
                {
                    if (target.Forced && target.FallbackLod != fallbackLod)
                    {
                        try { group.ForceLOD(fallbackLod); }
                        catch { target.Forced = false; }
                    }
                    target.Owner = owner;
                    target.FallbackLod = fallbackLod;
                    target.AllRenderers = allRenderers;
                }
                else
                {
                    playerChamsLodTargets.Add(group, new ChamsLodTarget
                    {
                        Group = group,
                        Owner = owner,
                        FallbackLod = fallbackLod,
                        AllRenderers = allRenderers,
                        Forced = false
                    });
                }
            }

        }

        private void UpdatePlayerChamsLodFallback(Camera camera)
        {
            if (camera == null || playerChamsLodTargets.Count == 0)
                return;

            Vector3 cameraPosition = renderCameraPosition;
            float maxDistance = Mathf.Clamp(playerChamsMaxDistance, 100f, 3000f);
            float maxDistanceSqr = maxDistance * maxDistance;
            float releaseDistanceSqr = PlayerChamsLodReleaseDistance * PlayerChamsLodReleaseDistance;

            foreach (ChamsLodTarget target in playerChamsLodTargets.Values)
            {
                if (target == null)
                    continue;

                LODGroup group = target.Group;
                PlayerAvatar owner = target.Owner;
                if (group == null)
                {
                    target.Forced = false;
                    continue;
                }

                if (owner == null || !owner.gameObject.activeInHierarchy ||
                    !group.enabled || !group.gameObject.activeInHierarchy)
                {
                    RestorePlayerChamsLodForce(target);
                    continue;
                }

                float distanceSqr = (owner.transform.position - cameraPosition).sqrMagnitude;
                if (distanceSqr > maxDistanceSqr || distanceSqr < releaseDistanceSqr)
                {
                    RestorePlayerChamsLodForce(target);
                    continue;
                }

                if (target.Forced)
                    continue;

                bool hasEnabledRenderer = false;
                Renderer[] renderers = target.AllRenderers;
                for (int i = 0; renderers != null && i < renderers.Length; i++)
                {
                    Renderer renderer = renderers[i];
                    if (renderer != null && renderer.enabled && renderer.gameObject.activeInHierarchy)
                    {
                        hasEnabledRenderer = true;
                        break;
                    }
                }

                if (!hasEnabledRenderer && target.FallbackLod >= 0)
                {
                    try
                    {
                        group.ForceLOD(target.FallbackLod);
                        target.Forced = true;
                    }
                    catch { }
                }
            }
        }

        private void RestorePlayerChamsLodForce(ChamsLodTarget target)
        {
            if (target == null || !target.Forced)
                return;

            try
            {
                if (target.Group != null)
                    target.Group.ForceLOD(-1);
            }
            catch { }
            target.Forced = false;
        }

        private void RestorePlayerChamsLodForces()
        {
            foreach (ChamsLodTarget target in playerChamsLodTargets.Values)
                RestorePlayerChamsLodForce(target);
        }

        // The chams command buffers are re-recorded every frame and ask for the live sub-mesh
        // count of every renderer; the MeshFilter lookup is cached instead of repeated.
        private static readonly Dictionary<MeshRenderer, MeshFilter> chamsMeshFilterCache =
            new Dictionary<MeshRenderer, MeshFilter>(256);

        private static int GetPlayerChamsSubMeshCount(Renderer renderer)
        {
            // Only real geometry: skip particles, lines, trails, sprites, billboards.
            SkinnedMeshRenderer skinned = renderer as SkinnedMeshRenderer;
            if (skinned != null)
                return skinned.sharedMesh != null ? skinned.sharedMesh.subMeshCount : 0;

            MeshRenderer meshRenderer = renderer as MeshRenderer;
            if (meshRenderer != null)
            {
                MeshFilter filter;
                if (!chamsMeshFilterCache.TryGetValue(meshRenderer, out filter) || filter == null)
                {
                    filter = meshRenderer.GetComponent<MeshFilter>();
                    if (chamsMeshFilterCache.Count > 2048)
                        chamsMeshFilterCache.Clear();
                    chamsMeshFilterCache[meshRenderer] = filter;
                }

                return filter != null && filter.sharedMesh != null ? filter.sharedMesh.subMeshCount : 0;
            }

            return 0;
        }

        private void RecordPlayerChamsCommands()
        {
            CommandBuffer buffer = playerChamsCommandBuffer;
            Camera camera = playerChamsCamera;
            if (buffer == null || camera == null)
                return;

            buffer.Clear();

            if (!playerChams || playerChamsHiddenMaterial == null ||
                playerChamsVisibleMaterial == null || playerChamsFarMaterial == null)
                return;

            bool drawVisible = playerChamsShowVisible;
            EnsureChamsFrustum(camera);
            Vector3 cameraPosition = camBasisPos;
            float maxDistance = Mathf.Clamp(playerChamsMaxDistance, 100f, 3000f);
            float maxDistanceSqr = maxDistance * maxDistance;

            int lastGroup = -1;
            bool groupVisible = false;
            bool groupFar = false;
            int count = playerChamsTargets.Count;

            for (int i = 0; i < count; i++)
            {
                ChamsRenderTarget target = playerChamsTargets[i];
                if (target.Group != lastGroup)
                {
                    lastGroup = target.Group;
                    groupVisible = false;
                    PlayerAvatar owner = target.Owner;
                    if (owner != null && owner.gameObject.activeInHierarchy)
                    {
                        Vector3 center = owner.transform.position;
                        float distanceSqr = (center - cameraPosition).sqrMagnitude;
                        groupVisible = distanceSqr <= maxDistanceSqr &&
                                       ChamsGroupInFrustum(center, target.Radius, distanceSqr);
                        groupFar = groupVisible && IsBeyondMapLimit(center, target.Radius);
                    }
                }

                if (!groupVisible)
                    continue;

                Renderer renderer = target.Renderer;
                if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy)
                    continue;

                int liveSubMeshCount = GetPlayerChamsSubMeshCount(renderer);
                int subMeshCount = Mathf.Min(target.SubMeshCount, liveSubMeshCount);
                if (groupFar)
                {
                    KeepChamsAnimated(renderer);
                    for (int sub = 0; sub < subMeshCount; sub++)
                        buffer.DrawRenderer(renderer, playerChamsFarMaterial, sub, 0);
                    continue;
                }

                for (int sub = 0; sub < subMeshCount; sub++)
                {
                    buffer.DrawRenderer(renderer, playerChamsHiddenMaterial, sub, 0);
                    if (drawVisible)
                        buffer.DrawRenderer(renderer, playerChamsVisibleMaterial, sub, 0);
                }
            }
        }

        private void CleanupPlayerChams()
        {
            RestorePlayerChamsLodForces();
            DetachPlayerChamsFromCamera();

            if (playerChamsCommandBuffer != null)
            {
                try { playerChamsCommandBuffer.Release(); }
                catch { }
                playerChamsCommandBuffer = null;
            }

            if (playerChamsHiddenMaterial != null)
            {
                try { UnityEngine.Object.Destroy(playerChamsHiddenMaterial); }
                catch { }
                playerChamsHiddenMaterial = null;
            }

            if (playerChamsVisibleMaterial != null)
            {
                try { UnityEngine.Object.Destroy(playerChamsVisibleMaterial); }
                catch { }
                playerChamsVisibleMaterial = null;
            }

            if (playerChamsFarMaterial != null)
            {
                try { UnityEngine.Object.Destroy(playerChamsFarMaterial); }
                catch { }
                playerChamsFarMaterial = null;
            }

            chamsAppliedColors.Clear();
            playerChamsTargets.Clear();
            playerChamsRendererSet.Clear();
            playerChamsLodTargets.Clear();
            playerChamsLodSeen.Clear();
            playerChamsLodStale.Clear();
            playerChamsRendererTimer = 0f;
            playerChamsCachedPlayerCount = -1;
            playerChamsShaderMissingReported = false;
        }

        // ============================================================
        // WORLD CHAMS (MONSTERS + GRABBABLE ITEMS)
        // ============================================================
        // Uses one camera command buffer with separate material pairs for each
        // category. It does not modify renderer materials, so the game's original
        // materials, shaders and per-renderer property blocks remain untouched.
        private const float WorldChamsRefreshInterval = 0.75f;
        private const float WorldChamsLodReleaseDistance = 75f;
        private const float WorldChamsRebuildRangeMargin = 40f;

        private enum WorldChamsKind
        {
            Monster,
            Item
        }

        private struct WorldChamsRenderTarget
        {
            public Renderer Renderer;
            public Transform DistanceRoot;
            public int SubMeshCount;
            public WorldChamsKind Kind;
            public int Group;
            public float Radius;
        }

        private sealed class WorldChamsLodTarget
        {
            public LODGroup Group;
            public Transform DistanceRoot;
            public WorldChamsKind Kind;
            public int FallbackLod;
            public Renderer[] AllRenderers;
            public bool Forced;
        }

        private CommandBuffer worldChamsCommandBuffer;
        private Camera worldChamsCamera;
        private Material monsterChamsHiddenMaterial;
        private Material monsterChamsVisibleMaterial;
        private Material itemChamsHiddenMaterial;
        private Material itemChamsVisibleMaterial;
        private Material monsterChamsFarMaterial;       // no depth test: past the map distance
        private Material itemChamsFarMaterial;
        private readonly List<WorldChamsRenderTarget> worldChamsTargets =
            new List<WorldChamsRenderTarget>(256);
        private readonly HashSet<Renderer> worldChamsRendererSet = new HashSet<Renderer>();
        private readonly HashSet<LODGroup> worldChamsLodSeen = new HashSet<LODGroup>();
        private readonly Dictionary<LODGroup, WorldChamsLodTarget> worldChamsLodTargets =
            new Dictionary<LODGroup, WorldChamsLodTarget>();
        private readonly List<LODGroup> worldChamsLodStale = new List<LODGroup>(16);
        private float worldChamsRefreshTimer;
        private float worldChamsRetryTimer;
        private bool worldChamsLastMonsterEnabled;
        private bool worldChamsLastItemEnabled;

        private bool worldChamsShaderMissingReported;
        private bool worldChamsRuntimeErrorReported;

        private void UpdateWorldChams()
        {
            if ((!monsterChams && !itemChams) ||
                authorization == null || !authorization.IsAuthorized ||
                !Sentinel_Cicada_Cerbe.SCC.GroupAllowed(Sentinel_Cicada_Cerbe.SccFeatureGroup.Visuals))
            {
                if (worldChamsCommandBuffer != null || worldChamsTargets.Count > 0 ||
                    worldChamsLodTargets.Count > 0)
                    CleanupWorldChams();
                return;
            }

            if (worldChamsRetryTimer > 0f)
            {
                worldChamsRetryTimer = Mathf.Max(0f, worldChamsRetryTimer - Time.unscaledDeltaTime);
                if (worldChamsRetryTimer > 0f)
                    return;
            }

            try
            {
                Camera camera = ResolvePlayerChamsCamera();
                if (camera == null)
                {
                    RestoreWorldChamsLodForces();
                    DetachWorldChamsFromCamera();
                    worldChamsRefreshTimer = 0f;
                    return;
                }

                if (!EnsureWorldChamsResources())
                {
                    worldChamsRetryTimer = 1f;
                    return;
                }

                AttachWorldChamsToCamera(camera);
                ApplyWorldChamsColors();

                worldChamsRefreshTimer -= Time.unscaledDeltaTime;
                if (worldChamsRefreshTimer <= 0f ||
                    worldChamsLastMonsterEnabled != monsterChams ||
                    worldChamsLastItemEnabled != itemChams)
                {
                    worldChamsRefreshTimer = WorldChamsRefreshInterval;
                    RebuildWorldChamsTargets();
                    worldChamsLastMonsterEnabled = monsterChams;
                    worldChamsLastItemEnabled = itemChams;
                }

                worldChamsLodTimer -= Time.unscaledDeltaTime;
                if (worldChamsLodTimer <= 0f)
                {
                    worldChamsLodTimer = ChamsLodThrottleInterval;
                    UpdateWorldChamsLodFallback(camera);
                }
                RecordWorldChamsCommands();
            }
            catch (Exception ex)
            {
                // Do not let scene transitions or destroyed Unity objects leave a
                // stale buffer attached to the camera. Retry after a short pause.
                if (!worldChamsRuntimeErrorReported)
                {
                    worldChamsRuntimeErrorReported = true;
                    featureStatus = "World Chams recovered from a rendering error. See the BepInEx log.";

                }

                CleanupWorldChams();
                worldChamsRuntimeErrorReported = true;
                worldChamsRetryTimer = 1f;
            }
        }

        private bool EnsureWorldChamsResources()
        {
            if (worldChamsCommandBuffer == null)
                worldChamsCommandBuffer = new CommandBuffer { name = "Insightware World Chams" };

            if (monsterChamsHiddenMaterial != null && monsterChamsVisibleMaterial != null &&
                itemChamsHiddenMaterial != null && itemChamsVisibleMaterial != null &&
                monsterChamsFarMaterial != null && itemChamsFarMaterial != null)
                return true;

            Shader shader = Shader.Find("Hidden/Internal-Colored");
            if (shader == null)
            {
                if (!worldChamsShaderMissingReported)
                {
                    worldChamsShaderMissingReported = true;
                    featureStatus = "Monster / Item Chams: shader Hidden/Internal-Colored not found.";
                }
                return false;
            }

            if (monsterChamsHiddenMaterial == null)
            {
                monsterChamsHiddenMaterial = CreatePlayerChamsMaterial(
                    shader, CompareFunction.Greater, 0f, 3001);
                if (monsterChamsHiddenMaterial != null)
                    monsterChamsHiddenMaterial.name = "Insightware Monster Chams (Hidden)";
            }
            if (monsterChamsVisibleMaterial == null)
            {
                monsterChamsVisibleMaterial = CreatePlayerChamsMaterial(
                    shader, CompareFunction.LessEqual, -1f, 3002);
                if (monsterChamsVisibleMaterial != null)
                    monsterChamsVisibleMaterial.name = "Insightware Monster Chams (Visible)";
            }
            if (itemChamsHiddenMaterial == null)
            {
                itemChamsHiddenMaterial = CreatePlayerChamsMaterial(
                    shader, CompareFunction.Greater, 0f, 3001);
                if (itemChamsHiddenMaterial != null)
                    itemChamsHiddenMaterial.name = "Insightware Item Chams (Hidden)";
            }
            if (itemChamsVisibleMaterial == null)
            {
                itemChamsVisibleMaterial = CreatePlayerChamsMaterial(
                    shader, CompareFunction.LessEqual, -1f, 3002);
                if (itemChamsVisibleMaterial != null)
                    itemChamsVisibleMaterial.name = "Insightware Item Chams (Visible)";
            }

            if (monsterChamsFarMaterial == null)
                monsterChamsFarMaterial = CreatePlayerChamsMaterial(shader, CompareFunction.Always, 0f, 3001);
            if (itemChamsFarMaterial == null)
                itemChamsFarMaterial = CreatePlayerChamsMaterial(shader, CompareFunction.Always, 0f, 3001);

            return monsterChamsHiddenMaterial != null && monsterChamsVisibleMaterial != null &&
                   itemChamsHiddenMaterial != null && itemChamsVisibleMaterial != null &&
                   monsterChamsFarMaterial != null && itemChamsFarMaterial != null;
        }

        private void ApplyWorldChamsColors()
        {
            float monsterAlpha = Mathf.Clamp01(monsterChamsOpacity);
            float itemAlpha = Mathf.Clamp01(itemChamsOpacity);

            Color color = monsterChamsHiddenColor;
            color.a = monsterAlpha;
            ApplyChamsColor(monsterChamsHiddenMaterial, color);
            ApplyChamsColor(monsterChamsFarMaterial, color);

            color = monsterChamsVisibleColor;
            color.a = monsterAlpha;
            ApplyChamsColor(monsterChamsVisibleMaterial, color);

            color = itemChamsHiddenColor;
            color.a = itemAlpha;
            ApplyChamsColor(itemChamsHiddenMaterial, color);
            ApplyChamsColor(itemChamsFarMaterial, color);

            color = itemChamsVisibleColor;
            color.a = itemAlpha;
            ApplyChamsColor(itemChamsVisibleMaterial, color);
        }

        private void AttachWorldChamsToCamera(Camera camera)
        {
            if (worldChamsCommandBuffer == null || camera == null)
                return;
            if (worldChamsCamera == camera && worldChamsCamera != null)
                return;

            DetachWorldChamsFromCamera();
            camera.AddCommandBuffer(PlayerChamsCameraEvent, worldChamsCommandBuffer);
            worldChamsCamera = camera;
        }

        private void DetachWorldChamsFromCamera()
        {
            if (worldChamsCamera != null && worldChamsCommandBuffer != null)
            {
                try { worldChamsCamera.RemoveCommandBuffer(PlayerChamsCameraEvent, worldChamsCommandBuffer); }
                catch { }
            }
            worldChamsCamera = null;
        }

        private void RebuildWorldChamsTargets()
        {
            worldChamsTargets.Clear();
            worldChamsRendererSet.Clear();
            worldChamsLodSeen.Clear();
            worldChamsGroupCounter = 0;

            // Objects far outside the configured range are not collected at all (no
            // GetComponentsInChildren, no bounds). The margin covers movement between rebuilds.
            Camera rangeCamera = worldChamsCamera;
            bool haveRangeCamera = rangeCamera != null;
            Vector3 rangeOrigin = haveRangeCamera ? rangeCamera.transform.position : Vector3.zero;
            float monsterRange = Mathf.Clamp(monsterChamsMaxDistance, 100f, 3000f) + WorldChamsRebuildRangeMargin;
            float itemRange = Mathf.Clamp(itemChamsMaxDistance, 100f, 3000f) + WorldChamsRebuildRangeMargin;
            float monsterRangeSqr = monsterRange * monsterRange;
            float itemRangeSqr = itemRange * itemRange;

            if (monsterChams)
            {
                EnemyDirector director = EnemyDirector.instance;
                if (director != null && director.enemiesSpawned != null)
                {
                    for (int i = 0; i < director.enemiesSpawned.Count; i++)
                    {
                        EnemyParent parent = director.enemiesSpawned[i];
                        if (parent == null || parent.EnableObject == null ||
                            !parent.EnableObject.activeInHierarchy)
                            continue;

                        Enemy enemy = GetEnemyFromParent(parent);
                        if (enemy == null || !enemy.gameObject.activeInHierarchy)
                            continue;

                        Transform distanceRoot = enemy.CenterTransform != null
                            ? enemy.CenterTransform
                            : enemy.transform;

                        if (haveRangeCamera &&
                            (distanceRoot.position - rangeOrigin).sqrMagnitude > monsterRangeSqr)
                            continue;

                        AddWorldChamsRenderers(parent.EnableObject.transform, distanceRoot, WorldChamsKind.Monster);
                        if (!enemy.transform.IsChildOf(parent.EnableObject.transform))
                            AddWorldChamsRenderers(enemy.transform, distanceRoot, WorldChamsKind.Monster);
                    }
                }
            }

            if (itemChams)
            {
                // Only iterate the game's authoritative valuable list. The old
                // Phys Grab Object tag scan also matched doors, props and other
                // physics-driven scenery, which is not what Item Chams is for.
                ValuableDirector valuableDirector = ValuableDirector.instance;
                if (valuableDirector != null && valuableDirector.valuableList != null)
                {
                    for (int i = 0; i < valuableDirector.valuableList.Count; i++)
                    {
                        ValuableObject valuable = valuableDirector.valuableList[i];
                        if (valuable == null || !valuable.enabled ||
                            !valuable.gameObject.activeInHierarchy)
                            continue;

                        if (haveRangeCamera &&
                            (valuable.transform.position - rangeOrigin).sqrMagnitude > itemRangeSqr)
                            continue;

                        // Usually the ValuableObject lives on the rendered loot root.
                        // Some prefabs put the mesh on its PhysGrabObject parent instead;
                        // fall back to that parent only when the valuable subtree has no
                        // geometry. One traversal instead of the old check + collect pair.
                        if (!AddWorldChamsRenderers(valuable.transform, valuable.transform, WorldChamsKind.Item))
                        {
                            PhysGrabObject phys = valuable.GetComponentInParent<PhysGrabObject>();
                            if (phys != null && phys.gameObject.activeInHierarchy)
                                AddWorldChamsRenderers(phys.transform, valuable.transform, WorldChamsKind.Item);
                        }
                    }
                }
            }

            worldChamsLodStale.Clear();
            foreach (KeyValuePair<LODGroup, WorldChamsLodTarget> pair in worldChamsLodTargets)
            {
                if (pair.Key == null || !worldChamsLodSeen.Contains(pair.Key))
                    worldChamsLodStale.Add(pair.Key);
            }
            for (int i = 0; i < worldChamsLodStale.Count; i++)
            {
                LODGroup stale = worldChamsLodStale[i];
                WorldChamsLodTarget target;
                if (worldChamsLodTargets.TryGetValue(stale, out target))
                    RestoreWorldChamsLodForce(target);
                worldChamsLodTargets.Remove(stale);
            }
        }

        // Returns true when the subtree contains any drawable geometry.
        private bool AddWorldChamsRenderers(Transform root, Transform distanceRoot, WorldChamsKind kind)
        {
            if (root == null)
                return false;

            RootRenderers collected = GetRootRenderers(root);
            Renderer[] renderers = collected.Renderers;
            Transform effectiveRoot = distanceRoot != null ? distanceRoot : root;
            int groupId = worldChamsGroupCounter++;
            int firstIndex = worldChamsTargets.Count;
            bool foundGeometry = false;

            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer renderer = renderers[i];
                if (renderer == null)
                    continue;

                int subMeshCount = GetPlayerChamsSubMeshCount(renderer);
                if (subMeshCount <= 0)
                    continue;

                foundGeometry = true;

                if (!worldChamsRendererSet.Add(renderer))
                    continue;

                if (renderer.shadowCastingMode == ShadowCastingMode.ShadowsOnly)
                    continue;

                worldChamsTargets.Add(new WorldChamsRenderTarget
                {
                    Renderer = renderer,
                    DistanceRoot = effectiveRoot,
                    SubMeshCount = subMeshCount,
                    Kind = kind,
                    Group = groupId,
                    Radius = ChamsNoCullRadius
                });
            }

            int endIndex = worldChamsTargets.Count;
            if (endIndex > firstIndex)
            {
                // Loot does not change its shape, so its size is measured only once.
                float reach = kind == WorldChamsKind.Item ? collected.Reach : 0f;
                if (reach <= 0f)
                {
                    Vector3 center = effectiveRoot.position;
                    for (int j = firstIndex; j < endIndex; j++)
                    {
                        Bounds b = worldChamsTargets[j].Renderer.bounds;
                        float r = (b.center - center).magnitude + b.extents.magnitude;
                        if (r > reach) reach = r;
                    }
                    collected.Reach = reach;
                }

                float radius = FinishChamsGroupRadius(reach);
                for (int j = firstIndex; j < endIndex; j++)
                {
                    WorldChamsRenderTarget t = worldChamsTargets[j];
                    t.Radius = radius;
                    worldChamsTargets[j] = t;
                }
            }

            CollectWorldChamsLodGroups(collected.LodGroups, effectiveRoot, kind);
            return foundGeometry;
        }

        private void CollectWorldChamsLodGroups(LODGroup[] groups, Transform distanceRoot, WorldChamsKind kind)
        {
            for (int i = 0; i < groups.Length; i++)
            {
                LODGroup group = groups[i];
                if (group == null || !worldChamsLodSeen.Add(group))
                    continue;

                WorldChamsLodTarget knownTarget;
                if (worldChamsLodTargets.TryGetValue(group, out knownTarget))
                {
                    knownTarget.DistanceRoot = distanceRoot;
                    knownTarget.Kind = kind;
                    continue;
                }

                LOD[] lods;
                try { lods = group.GetLODs(); }
                catch { continue; }
                if (lods == null || lods.Length == 0)
                    continue;

                int fallbackLod = -1;
                for (int lodIndex = lods.Length - 1; lodIndex >= 0; lodIndex--)
                {
                    Renderer[] lodRenderers = lods[lodIndex].renderers;
                    if (lodRenderers == null)
                        continue;
                    for (int r = 0; r < lodRenderers.Length; r++)
                    {
                        if (GetPlayerChamsSubMeshCount(lodRenderers[r]) > 0)
                        {
                            fallbackLod = lodIndex;
                            break;
                        }
                    }
                    if (fallbackLod >= 0)
                        break;
                }
                if (fallbackLod < 0)
                    continue;

                int count = 0;
                for (int lodIndex = 0; lodIndex < lods.Length; lodIndex++)
                    if (lods[lodIndex].renderers != null)
                        count += lods[lodIndex].renderers.Length;

                Renderer[] allRenderers = new Renderer[count];
                int writeIndex = 0;
                for (int lodIndex = 0; lodIndex < lods.Length; lodIndex++)
                {
                    Renderer[] lodRenderers = lods[lodIndex].renderers;
                    if (lodRenderers == null)
                        continue;
                    for (int r = 0; r < lodRenderers.Length; r++)
                        allRenderers[writeIndex++] = lodRenderers[r];
                }

                WorldChamsLodTarget target;
                if (worldChamsLodTargets.TryGetValue(group, out target))
                {
                    if (target.Forced && target.FallbackLod != fallbackLod)
                    {
                        try { group.ForceLOD(fallbackLod); }
                        catch { target.Forced = false; }
                    }
                    target.DistanceRoot = distanceRoot;
                    target.Kind = kind;
                    target.FallbackLod = fallbackLod;
                    target.AllRenderers = allRenderers;
                }
                else
                {
                    worldChamsLodTargets.Add(group, new WorldChamsLodTarget
                    {
                        Group = group,
                        DistanceRoot = distanceRoot,
                        Kind = kind,
                        FallbackLod = fallbackLod,
                        AllRenderers = allRenderers,
                        Forced = false
                    });
                }
            }
        }

        private void UpdateWorldChamsLodFallback(Camera camera)
        {
            if (camera == null || worldChamsLodTargets.Count == 0)
                return;

            Vector3 cameraPosition = renderCameraPosition;
            float releaseDistanceSqr = WorldChamsLodReleaseDistance * WorldChamsLodReleaseDistance;
            foreach (WorldChamsLodTarget target in worldChamsLodTargets.Values)
            {
                if (target == null)
                    continue;

                LODGroup group = target.Group;
                if (group == null)
                {
                    target.Forced = false;
                    continue;
                }

                bool enabled = target.Kind == WorldChamsKind.Monster
                    ? monsterChams
                    : itemChams;
                Transform distanceRoot = target.DistanceRoot;
                if (!enabled || !group.enabled || !group.gameObject.activeInHierarchy ||
                    distanceRoot == null || !distanceRoot.gameObject.activeInHierarchy)
                {
                    RestoreWorldChamsLodForce(target);
                    continue;
                }

                float maxDistance = target.Kind == WorldChamsKind.Monster
                    ? Mathf.Clamp(monsterChamsMaxDistance, 100f, 3000f)
                    : Mathf.Clamp(itemChamsMaxDistance, 100f, 3000f);
                float distanceSqr = (distanceRoot.position - cameraPosition).sqrMagnitude;
                if (distanceSqr > maxDistance * maxDistance || distanceSqr < releaseDistanceSqr)
                {
                    RestoreWorldChamsLodForce(target);
                    continue;
                }
                if (target.Forced)
                    continue;

                bool hasEnabledGeometry = false;
                Renderer[] renderers = target.AllRenderers;
                for (int i = 0; renderers != null && i < renderers.Length; i++)
                {
                    Renderer renderer = renderers[i];
                    if (renderer != null && renderer.enabled && renderer.gameObject.activeInHierarchy &&
                        GetPlayerChamsSubMeshCount(renderer) > 0)
                    {
                        hasEnabledGeometry = true;
                        break;
                    }
                }

                if (!hasEnabledGeometry && target.FallbackLod >= 0)
                {
                    try
                    {
                        group.ForceLOD(target.FallbackLod);
                        target.Forced = true;
                    }
                    catch { }
                }
            }
        }

        private void RestoreWorldChamsLodForce(WorldChamsLodTarget target)
        {
            if (target == null || !target.Forced)
                return;
            try
            {
                if (target.Group != null)
                    target.Group.ForceLOD(-1);
            }
            catch { }
            target.Forced = false;
        }

        private void RestoreWorldChamsLodForces()
        {
            foreach (WorldChamsLodTarget target in worldChamsLodTargets.Values)
                RestoreWorldChamsLodForce(target);
        }

        private void RecordWorldChamsCommands()
        {
            CommandBuffer buffer = worldChamsCommandBuffer;
            Camera camera = worldChamsCamera;
            if (buffer == null || camera == null)
                return;

            buffer.Clear();
            EnsureChamsFrustum(camera);
            Vector3 cameraPosition = camBasisPos;

            float monsterMax = Mathf.Clamp(monsterChamsMaxDistance, 100f, 3000f);
            float itemMax = Mathf.Clamp(itemChamsMaxDistance, 100f, 3000f);
            float monsterMaxSqr = monsterMax * monsterMax;
            float itemMaxSqr = itemMax * itemMax;

            int lastGroup = -1;
            bool groupVisible = false;
            bool groupFar = false;
            Material hiddenMaterial = null;
            Material visibleMaterial = null;
            Material farMaterial = null;
            bool drawVisible = false;
            bool drawFill = false;
            int count = worldChamsTargets.Count;

            for (int i = 0; i < count; i++)
            {
                WorldChamsRenderTarget target = worldChamsTargets[i];
                if (target.Group != lastGroup)
                {
                    lastGroup = target.Group;
                    groupVisible = false;
                    bool isMonster = target.Kind == WorldChamsKind.Monster;
                    Transform distanceRoot = target.DistanceRoot;
                    drawFill = isMonster ? monsterChams : itemChams;
                    bool categoryActive = isMonster
                        ? monsterChams
                        : itemChams;

                    if (categoryActive && distanceRoot != null && distanceRoot.gameObject.activeInHierarchy)
                    {
                        hiddenMaterial = isMonster ? monsterChamsHiddenMaterial : itemChamsHiddenMaterial;
                        visibleMaterial = isMonster ? monsterChamsVisibleMaterial : itemChamsVisibleMaterial;
                        farMaterial = isMonster ? monsterChamsFarMaterial : itemChamsFarMaterial;
                        drawVisible = isMonster ? monsterChamsShowVisible : itemChamsShowVisible;

                        Vector3 center = distanceRoot.position;
                        float distanceSqr = (center - cameraPosition).sqrMagnitude;
                        groupVisible = distanceSqr <= (isMonster ? monsterMaxSqr : itemMaxSqr) &&
                                       ChamsGroupInFrustum(center, target.Radius, distanceSqr);
                        groupFar = groupVisible && IsBeyondMapLimit(center, target.Radius);
                    }
                }

                if (!groupVisible || !drawFill || hiddenMaterial == null || (drawVisible && visibleMaterial == null))
                    continue;

                Renderer renderer = target.Renderer;
                if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy)
                    continue;

                int subMeshCount = Mathf.Min(target.SubMeshCount, GetPlayerChamsSubMeshCount(renderer));
                if (groupFar && farMaterial != null)
                {
                    KeepChamsAnimated(renderer);
                    for (int sub = 0; sub < subMeshCount; sub++)
                        buffer.DrawRenderer(renderer, farMaterial, sub, 0);
                    continue;
                }

                for (int sub = 0; sub < subMeshCount; sub++)
                {
                    buffer.DrawRenderer(renderer, hiddenMaterial, sub, 0);
                    if (drawVisible)
                        buffer.DrawRenderer(renderer, visibleMaterial, sub, 0);
                }
            }
        }

        private void CleanupWorldChams()
        {
            RestoreWorldChamsLodForces();
            DetachWorldChamsFromCamera();

            if (worldChamsCommandBuffer != null)
            {
                try { worldChamsCommandBuffer.Release(); }
                catch { }
                worldChamsCommandBuffer = null;
            }

            if (monsterChamsHiddenMaterial != null)
            {
                try { UnityEngine.Object.Destroy(monsterChamsHiddenMaterial); }
                catch { }
                monsterChamsHiddenMaterial = null;
            }
            if (monsterChamsVisibleMaterial != null)
            {
                try { UnityEngine.Object.Destroy(monsterChamsVisibleMaterial); }
                catch { }
                monsterChamsVisibleMaterial = null;
            }
            if (itemChamsHiddenMaterial != null)
            {
                try { UnityEngine.Object.Destroy(itemChamsHiddenMaterial); }
                catch { }
                itemChamsHiddenMaterial = null;
            }
            if (itemChamsVisibleMaterial != null)
            {
                try { UnityEngine.Object.Destroy(itemChamsVisibleMaterial); }
                catch { }
                itemChamsVisibleMaterial = null;
            }
            if (monsterChamsFarMaterial != null)
            {
                try { UnityEngine.Object.Destroy(monsterChamsFarMaterial); }
                catch { }
                monsterChamsFarMaterial = null;
            }
            if (itemChamsFarMaterial != null)
            {
                try { UnityEngine.Object.Destroy(itemChamsFarMaterial); }
                catch { }
                itemChamsFarMaterial = null;
            }

            chamsAppliedColors.Clear();
            worldChamsTargets.Clear();
            worldChamsRendererSet.Clear();
            worldChamsLodSeen.Clear();
            worldChamsLodTargets.Clear();
            worldChamsLodStale.Clear();
            worldChamsRefreshTimer = 0f;
            worldChamsRetryTimer = 0f;
            worldChamsLastMonsterEnabled = false;
            worldChamsLastItemEnabled = false;
            worldChamsShaderMissingReported = false;
            worldChamsRuntimeErrorReported = false;
        }

        // ============================================================
        // ESP OVERLAYS
        // ============================================================

        // Player ESP box palette: desaturated, sub-70% alpha hairlines so the box
        // reads as a hint rather than a frame competing with the gameplay.
        private static readonly Color playerBoxAlive =
            new Color(0.74f, 0.87f, 0.92f, 0.58f);
        private static readonly Color playerBoxAliveEdge =
            new Color(0.74f, 0.87f, 0.92f, 0.13f);
        private static readonly Color playerBoxDead =
            new Color(0.56f, 0.61f, 0.66f, 0.44f);
        private static readonly Color playerBoxDeadEdge =
            new Color(0.56f, 0.61f, 0.66f, 0.09f);

        // The box describes the size of the character, not its pose: following the live bounds
        // made it pulse with every step, arm swing and head turn. The size is measured a few
        // times per second, ignores small changes and is eased to the new value; the position
        // follows the body every frame.
        private sealed class PlayerEspShape
        {
            public float Half = 0.4f;
            public float Bottom;
            public float Top = 1.8f;
            public float TargetHalf = 0.4f;
            public float TargetBottom;
            public float TargetTop = 1.8f;
            public float NextMeasure;
            public bool Measured;
            public int SeenFrame = -100;

            // Shown size in whole pixels.
            public float Width;
            public float Height;
        }

        private readonly Dictionary<int, PlayerEspShape> playerEspShapes = new Dictionary<int, PlayerEspShape>(16);

        private const float PlayerEspMeasureInterval = 0.2f;
        private const float PlayerEspShapeDeadZone = 0.12f;     // metres
        private const float PlayerEspWidthDeadZone = 0.2f;      // turning changes it slightly
        private const float PlayerEspShapeRate = 9f;

        // The rendered body. The visuals can live outside the PlayerAvatar hierarchy, and the
        // game moves them more smoothly than the avatar itself.
        private static Transform GetPlayerEspBody(PlayerAvatar player)
        {
            Transform avatar = ResolvePlayerTransform(player);
            PlayerAvatarVisuals visuals = player.playerAvatarVisuals;
            if (visuals == null || !visuals.gameObject.activeInHierarchy)
                return avatar;

            // Parked visuals (loading, revive) say nothing about where the player is.
            Transform body = visuals.transform;
            return avatar == null || (body.position - avatar.position).sqrMagnitude < 9f ? body : avatar;
        }

        private PlayerEspShape GetPlayerEspShape(PlayerAvatar player, Transform body, Vector3 position)
        {
            int id = player.GetInstanceID();
            PlayerEspShape shape;
            if (!playerEspShapes.TryGetValue(id, out shape))
            {
                if (playerEspShapes.Count > 64)
                    playerEspShapes.Clear();
                shape = new PlayerEspShape();
                playerEspShapes[id] = shape;
            }

            float now = Time.unscaledTime;
            if (now >= shape.NextMeasure)
            {
                shape.NextMeasure = now + PlayerEspMeasureInterval;
                MeasurePlayerEspShape(body, position, shape);
            }

            // Seen for the first time (or again after a break): no easing from an old size.
            int frame = Time.frameCount;
            if (frame - shape.SeenFrame > 2)
            {
                shape.Half = shape.TargetHalf;
                shape.Bottom = shape.TargetBottom;
                shape.Top = shape.TargetTop;
                shape.Width = 0f;
                shape.Height = 0f;
            }
            else
            {
                shape.Half = EspEase(shape.Half, shape.TargetHalf, PlayerEspShapeRate);
                shape.Bottom = EspEase(shape.Bottom, shape.TargetBottom, PlayerEspShapeRate);
                shape.Top = EspEase(shape.Top, shape.TargetTop, PlayerEspShapeRate);
            }
            shape.SeenFrame = frame;
            return shape;
        }

        private void MeasurePlayerEspShape(Transform body, Vector3 position, PlayerEspShape shape)
        {
            Renderer[] renderers = GetRootRenderers(body).Renderers;
            Bounds bounds = default(Bounds);
            bool has = false;

            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer renderer = renderers[i];

                // Particles, trails, beams and shadow proxies do not describe the character.
                if (!(renderer is SkinnedMeshRenderer) && !(renderer is MeshRenderer))
                    continue;
                if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy ||
                    renderer.shadowCastingMode == ShadowCastingMode.ShadowsOnly)
                    continue;

                Bounds part = renderer.bounds;
                if ((part.center - position).sqrMagnitude > 9f)
                    continue;       // held tool effects, parked parts

                if (has)
                    bounds.Encapsulate(part);
                else
                    bounds = part;
                has = true;
            }

            float half = 0.4f, bottom = 0f, top = 1.8f;
            if (has)
            {
                // The average of both sides depends little on where the character is facing.
                half = Mathf.Clamp((bounds.extents.x + bounds.extents.z) * 0.5f, 0.25f, 0.9f);
                bottom = Mathf.Clamp(bounds.min.y - position.y, -1.2f, 0.5f);
                top = Mathf.Clamp(bounds.max.y - position.y, bottom + 0.4f, 2.6f);
            }
            else if (shape.Measured)
            {
                return;
            }

            if (!shape.Measured || Mathf.Abs(half - shape.TargetHalf) > PlayerEspWidthDeadZone)
                shape.TargetHalf = half;
            if (!shape.Measured || Mathf.Abs(bottom - shape.TargetBottom) > PlayerEspShapeDeadZone)
                shape.TargetBottom = bottom;
            if (!shape.Measured || Mathf.Abs(top - shape.TargetTop) > PlayerEspShapeDeadZone)
                shape.TargetTop = top;
            shape.Measured = true;
        }

        // Projects the box corners and takes the screen-space extremes, which stays correct
        // under any FOV or camera angle. The size and the centre are kept in whole pixels
        // separately, so a moving box slides as one piece instead of breathing.
        private bool TryGetPlayerEspBoxRect(
            Camera cam,
            PlayerAvatar player,
            PlayerEspShape shape,
            Vector3 position,
            out Rect rect)
        {
            rect = default(Rect);

            float xMin = float.MaxValue, xMax = float.MinValue;
            float yMin = float.MaxValue, yMax = float.MinValue;

            for (int i = 0; i < 8; i++)
            {
                Vector3 corner = position + new Vector3(
                    (i & 1) == 0 ? -shape.Half : shape.Half,
                    (i & 2) == 0 ? shape.Bottom : shape.Top,
                    (i & 4) == 0 ? -shape.Half : shape.Half);

                // A corner behind the camera would turn the box inside out.
                Vector3 viewport = EspWorldToViewport(cam, corner);
                if (viewport.z <= 0.05f)
                    return false;

                Vector2 screen = EspViewportToScreen(viewport);
                if (screen.x < xMin) xMin = screen.x;
                if (screen.x > xMax) xMax = screen.x;
                if (screen.y < yMin) yMin = screen.y;
                if (screen.y > yMax) yMax = screen.y;
            }

            if (xMax < 0f || yMax < 0f || xMin > Screen.width || yMin > Screen.height)
                return false;

            shape.Width = SnapPixel(xMax - xMin, shape.Width);
            shape.Height = SnapPixel(yMax - yMin, shape.Height);

            // Ignore degenerate projections (corner-on view, extreme angles).
            if (shape.Width < 4f || shape.Height < 4f)
                return false;

            int meters;
            Vector2 topLeft = SnapEsp(player.GetInstanceID(), EspKindPlayerBox,
                new Vector2((xMin + xMax - shape.Width) * 0.5f, (yMin + yMax - shape.Height) * 0.5f),
                0f, out meters);
            rect = new Rect(topLeft.x, topLeft.y, shape.Width, shape.Height);
            return true;
        }

        // A single 1px stroke. The colour keeps the caller's GUI.color alpha so
        // overlays composited through GUI.color stay predictable.
        private static void DrawEspStroke(float x, float y, float width, float height, Color color)
        {
            Color previous = GUI.color;
            GUI.color = new Color(color.r, color.g, color.b, color.a * previous.a);
            int parts = EspMask.Split(new Rect(x, y, width, height));
            for (int i = 0; i < parts; i++)
                GUI.DrawTexture(EspMask.Part(i), Texture2D.whiteTexture, ScaleMode.StretchToFill, true);
            GUI.color = previous;
        }

        // Corner brackets over a whisper-faint full outline. Everything stays at
        // hairline thickness and low alpha so the box never cuts into the eyes.
        private static void DrawEspScreenBox(Rect rect, Color bracket, Color edge)
        {
            if (rect.width < 6f || rect.height < 6f)
                return;

            DrawEspStroke(rect.x, rect.y, rect.width, 1f, edge);
            DrawEspStroke(rect.x, rect.yMax - 1f, rect.width, 1f, edge);
            DrawEspStroke(rect.x, rect.y, 1f, rect.height, edge);
            DrawEspStroke(rect.xMax - 1f, rect.y, 1f, rect.height, edge);

            const float t = 1f;
            float length = Mathf.Clamp(
                Mathf.Min(rect.width, rect.height) * 0.28f, 6f, 24f);

            // Top-left.
            DrawEspStroke(rect.x, rect.y, length, t, bracket);
            DrawEspStroke(rect.x, rect.y, t, length, bracket);
            // Top-right.
            DrawEspStroke(rect.xMax - length, rect.y, length, t, bracket);
            DrawEspStroke(rect.xMax - t, rect.y, t, length, bracket);
            // Bottom-left.
            DrawEspStroke(rect.x, rect.yMax - t, length, t, bracket);
            DrawEspStroke(rect.x, rect.yMax - length, t, length, bracket);
            // Bottom-right.
            DrawEspStroke(rect.xMax - length, rect.yMax - t, length, t, bracket);
            DrawEspStroke(rect.xMax - t, rect.yMax - length, t, length, bracket);
        }

        // ============================================================
        // ESP DISTANCE OPACITY  (dedicated toggle)
        // Farther objects draw dimmer colours, but the colour never
        // fades away completely (alpha floor keeps it visible).
        // ============================================================

        private static bool espDistanceFadeEnabled = true;
        private const float EspDistanceFadeReference = 55f;
        private const float EspDistanceFadeFloor = 0.45f;

        private static Color ApplyEspDistanceFade(Color color, float distance)
        {
            if (!espDistanceFadeEnabled || distance <= 0f)
                return color;

            float t = Mathf.Clamp01(distance / EspDistanceFadeReference);
            float mul = Mathf.Lerp(1f, EspDistanceFadeFloor, t);
            return new Color(color.r, color.g, color.b, color.a * mul);
        }

        private void DrawPlayerEspOverlay()
        {
            if (!EspShouldDraw())
                return;

            Camera cam = GetEspCamera();

            if (cam == null || !cam.isActiveAndEnabled)
                return;

            if (playerEntries.Count == 0)
                RefreshPlayers();

            PlayerAvatar local = localPlayer != null ? localPlayer : PlayerAvatar.instance;
            Vector3 playerPosition = local != null ? local.transform.position : cam.transform.position;

            bool drawLabel = espPlayerShowName || espPlayerShowDistance;
            bool drawBox = espPlayerShowBox;
            Color previousColor = GUI.color;
            SyncEspFontSize(EspLabelFontSize);

            for (int i = 0; i < playerEntries.Count; i++)
            {
                PlayerAvatar player = playerEntries[i];
                if (player == null || player == local || !player.gameObject.activeInHierarchy)
                    continue;

                Transform body = GetPlayerEspBody(player);
                if (body == null)
                    continue;

                int id = player.GetInstanceID();
                bool isDead = IsPlayerDeadSet(player);
                Vector3 position = FollowEsp(id, body.position);
                PlayerEspShape shape = GetPlayerEspShape(player, body, position);

                // The box is optional and independent from the two label lines.
                Rect boxRect = default(Rect);
                bool hasBox = drawBox && TryGetPlayerEspBoxRect(cam, player, shape, position, out boxRect);

                Vector3 world = position + Vector3.up * shape.Top;
                Vector3 viewport = EspWorldToViewport(cam, world);

                // Snapline: gentle line from the bottom of the screen, drawn even
                // for targets outside the viewport so off-screen players stay aware.
                if (espPlayerSnaplines && viewport.z > 0f)
                {
                    float snapDistance = Vector3.Distance(playerPosition, position);
                    Color snapColor = isDead
                        ? new Color(0.62f, 0.66f, 0.72f, 1f)
                        : new Color(0.58f, 0.76f, 0.88f, 1f);
                    DrawEspSnapline(
                        EspViewportToScreen(viewport),
                        ApplyEspDistanceFade(snapColor, snapDistance));
                }

                if (!hasBox &&
                    (viewport.z <= 0f || viewport.x < 0f || viewport.x > 1f ||
                     viewport.y < 0f || viewport.y > 1f))
                    continue;

                float distance = Vector3.Distance(playerPosition, position);
                int meters;
                Vector2 labelPos = SnapEsp(id, EspKindPlayer, EspViewportToScreen(viewport), distance, out meters);

                // With a box the label rides just above it; otherwise it stays over the head.
                if (hasBox)
                    labelPos = new Vector2(Mathf.Floor(boxRect.center.x), boxRect.yMin - 2f);

                string label = drawLabel ? GetPlayerEspLabel(player, meters) : null;

                if (string.IsNullOrEmpty(label) && !hasBox)
                    continue;

                Color labelColor = isDead
                    ? new Color(0.60f, 0.65f, 0.70f, 0.88f)
                    : new Color(0.72f, 0.84f, 0.90f, 0.94f);
                labelColor = ApplyEspDistanceFade(labelColor, distance);

                if (hasBox)
                {
                    DrawEspScreenBox(
                        boxRect,
                        ApplyEspDistanceFade(isDead ? playerBoxDead : playerBoxAlive, distance),
                        ApplyEspDistanceFade(isDead ? playerBoxDeadEdge : playerBoxAliveEdge, distance));
                }

                if (string.IsNullOrEmpty(label))
                    continue;

                ESPStyle.DrawStyled(labelPos, label, labelColor);
            }

            GUI.color = previousColor;
        }

        private readonly List<ExtractionPoint> extractionEspCache = new List<ExtractionPoint>(8);
        private float extractionEspCacheExpire;

        private void RefreshExtractionEspCache(RoundDirector director)
        {
            extractionEspCache.Clear();

            FieldInfo listField = extractionPointListField;
            if (listField == null)
            {
                listField = CollectorGetCachedField(typeof(RoundDirector), "extractionPointList");
                extractionPointListField = listField;
            }

            IEnumerable enumerable = listField != null
                ? listField.GetValue(director) as IEnumerable
                : null;
            if (enumerable == null)
                return;

            foreach (object item in enumerable)
            {
                GameObject pointObject = item as GameObject;
                ExtractionPoint point = pointObject != null
                    ? pointObject.GetComponent<ExtractionPoint>()
                    : item as ExtractionPoint;
                if (point != null)
                    extractionEspCache.Add(point);
            }
        }

        private void DrawExtractionEspOverlay()
        {
            if (!EspShouldDraw())
                return;

            Camera cam = GetEspCamera();
            if (cam == null || !cam.isActiveAndEnabled)
                return;

            RoundDirector director = RoundDirector.instance;
            if (director == null)
                return;

            // Reflection, the boxed IEnumerable and GetComponent used to run every frame.
            // The point list is rebuilt once per second; positions are read live.
            float now = Time.unscaledTime;
            if (now >= extractionEspCacheExpire)
            {
                extractionEspCacheExpire = now + 1f;
                RefreshExtractionEspCache(director);
            }

            PlayerAvatar local = PlayerAvatar.instance;
            Vector3 playerPosition = local != null ? local.transform.position : cam.transform.position;

            for (int i = 0; i < extractionEspCache.Count; i++)
            {
                ExtractionPoint point = extractionEspCache[i];
                if (point == null)
                {
                    extractionEspCacheExpire = 0f; // rebuild on the next frame
                    continue;
                }

                Vector3 world = point.transform.position + Vector3.up * 1.0f;
                Vector3 viewport = EspWorldToViewport(cam, world);
                if (viewport.z <= 0f) continue;

                float distance = Vector3.Distance(playerPosition, world);

                DrawEspWorldIcon(GetExtractionEspIcon(point), viewport, distance, point.GetInstanceID());
            }
        }

        // One icon per status: plain = idle / everything else, green badge =
        // completed, amber badge = the point that is being filled right now
        // (Active, Extracting or Success). The state is the game's own
        // ExtractionPoint.currentState, kept in sync by StateSetRPC, read
        // through the same cached field the Collectors tab uses.
        private static Texture2D GetExtractionEspIcon(ExtractionPoint point)
        {
            FieldInfo stateField = CollectorGetCachedField(typeof(ExtractionPoint), "currentState");
            object value = stateField != null ? stateField.GetValue(point) : null;
            if (value is ExtractionPoint.State state)
            {
                if (state == ExtractionPoint.State.Complete)
                    return EspWorldIcons.CollectorDone;

                if (state == ExtractionPoint.State.Active ||
                    state == ExtractionPoint.State.Extracting ||
                    state == ExtractionPoint.State.Success)
                    return EspWorldIcons.CollectorActive;
            }

            return EspWorldIcons.Collector;
        }

        private void DrawTruckEspOverlay()
        {
            if (!EspShouldDraw())
                return;

            Camera cam = GetEspCamera();
            if (cam == null || !cam.isActiveAndEnabled)
                return;

            TruckSafetySpawnPoint truck = TruckSafetySpawnPoint.instance;
            if (truck == null)
                return;

            Vector3 world = truck.transform.position + Vector3.up * 1.2f;
            Vector3 viewport = EspWorldToViewport(cam, world);
            if (viewport.z <= 0f)
                return;

            float distance = localPlayer != null
                ? Vector3.Distance(localPlayer.transform.position, world)
                : 0f;

            DrawEspWorldIcon(EspWorldIcons.Truck, viewport, distance, truck.GetInstanceID());
        }

        private void DrawCosmeticBoxEspOverlay()
        {
            if (!EspShouldDraw())
                return;

            Camera cam = GetEspCamera();
            if (cam == null || !cam.isActiveAndEnabled)
                return;

            RoundDirector director = RoundDirector.instance;
            if (director == null || director.cosmeticWorldObjects == null)
                return;

            Vector3 origin = localPlayer != null
                ? localPlayer.transform.position
                : cam.transform.position;

            for (int i = 0; i < director.cosmeticWorldObjects.Count; i++)
            {
                CosmeticWorldObject obj = director.cosmeticWorldObjects[i];
                if (obj == null)
                    continue;

                int id = obj.GetInstanceID();
                Vector3 position = FollowEsp(id, obj.transform.position);
                Vector3 viewport = EspWorldToViewport(cam, position + Vector3.up * 0.8f);
                if (viewport.z <= 0f)
                    continue;

                DrawEspWorldIcon(EspWorldIcons.Cosmetic, viewport, Vector3.Distance(origin, position), id);
            }
        }

        // Secret shop door keycard (ShopKeycard): read straight from the game
        // singleton and drawn entirely by our own marker pipeline.
        private void DrawShopKeycardEspOverlay()
        {
            if (!EspShouldDraw())
                return;

            Camera cam = GetEspCamera();
            if (cam == null || !cam.isActiveAndEnabled)
                return;

            ShopKeycard keycard = ShopKeycard.instance;
            if (keycard == null)
                return;

            Vector3 origin = localPlayer != null ? localPlayer.transform.position : cam.transform.position;
            Vector3 world = FollowEsp(keycard.GetInstanceID(), keycard.transform.position);
            Vector3 viewport = EspWorldToViewport(cam, world + Vector3.up * 0.4f);
            if (viewport.z <= 0f)
                return;

            DrawEspWorldIcon(
                EspWorldIcons.Keycard, viewport,
                Vector3.Distance(origin, world), keycard.GetInstanceID());
        }

        // A soft gradient line from the bottom of the screen to a target. Drawn
        // in short segments that brighten towards the target so it never burns
        // the eyes; goes through the ESP mask like every other overlay element.
        private static void DrawEspSnapline(Vector2 target, Color color)
        {
            DrawEspSnapline(new Vector2(Screen.width * 0.5f, Screen.height + 2f), target, color);
        }

        // Same gradient line between two arbitrary points; the ESP tab preview
        // starts it at the bottom of its stage instead of the screen edge.
        private static void DrawEspSnapline(Vector2 origin, Vector2 target, Color color)
        {
            const int segments = 14;

            Rect bbox = Rect.MinMaxRect(
                Mathf.Min(origin.x, target.x) - 2f,
                Mathf.Min(origin.y, target.y) - 2f,
                Mathf.Max(origin.x, target.x) + 2f,
                Mathf.Max(origin.y, target.y) + 2f);

            Color previousColor = GUI.color;
            GUI.color = Color.white;

            int parts = EspMask.Split(bbox);
            for (int part = 0; part < parts; part++)
            {
                EspMask.Enter(part);
                for (int s = 0; s < segments; s++)
                {
                    float t0 = (float)s / segments;
                    float t1 = (float)(s + 1) / segments;
                    Vector2 a = Vector2.Lerp(origin, target, t0);
                    Vector2 b = Vector2.Lerp(origin, target, t1);
                    float dx = b.x - a.x;
                    float dy = b.y - a.y;
                    float length = Mathf.Sqrt(dx * dx + dy * dy);
                    if (length < 0.5f)
                        continue;

                    float alpha = Mathf.Lerp(0.05f, 0.30f, t0) * color.a;
                    Vector2 mid = (a + b) * 0.5f;
                    float angle = Mathf.Atan2(dy, dx) * Mathf.Rad2Deg;

                    // GUI has no DrawLine: a one-pixel strip of the white
                    // texture, rotated to lie along the segment.
                    Matrix4x4 oldMatrix = GUI.matrix;
                    GUIUtility.RotateAroundPivot(angle, mid);
                    GUI.color = new Color(color.r, color.g, color.b, alpha);
                    GUI.DrawTexture(
                        new Rect(mid.x - length * 0.5f, mid.y - 0.5f, length, 1f),
                        Texture2D.whiteTexture);
                    GUI.matrix = oldMatrix;
                }
                EspMask.Leave();
            }

            GUI.color = previousColor;
        }

        // Draws a world-marker icon centred on its anchor with a distance badge below.
        // The icon stays compact (38px close, 22px far) to avoid competing with gameplay.
        // Returns the pixel the icon is centred on.
        private Vector2 DrawEspWorldIcon(Texture2D icon, Vector3 viewport, float distance, int id)
        {
            int meters;
            Vector2 screenPos = SnapEsp(id, EspKindIcon, EspViewportToScreen(viewport), distance, out meters);
            if (icon == null)
                return screenPos;

            // Even sizes keep both edges of the icon on whole pixels.
            float size = Mathf.Round(Mathf.Clamp(38f - meters * 0.12f, 22f, 38f) * 0.5f) * 2f;

            Color previousGuiColor = GUI.color;
            GUI.color = ApplyEspDistanceFade(Color.white, distance);
            EspWorldIcons.DrawMarker(icon, screenPos, size, meters);
            GUI.color = previousGuiColor;
            return screenPos;
        }

        // ESPStyle renders every ESP label; this applies the size of the label kind being
        // drawn (EspLabelFontSize for monsters, espItemFontSize for items). ESPStyle keeps one
        // GUIStyle per size, so switching between monster, item and player sizes is cheap.
        private static void SyncEspFontSize(int size)
        {
            if (size > 0 && ESPStyle.FontSize != size)
                ESPStyle.SetFontSize(size);
        }

        // ============================================================
        // REFLECTION / CATALOG HELPERS
        // ============================================================

        private static MethodInfo FindMethod(Type type, string methodName, int parameterCount = -1)
        {
            return InsightwareReflectionCache.MethodDeclaredWalk(type, methodName, parameterCount);
        }

        private static string ReadMemberString(object instance, string memberName)
        {
            object value = ReadMemberObject(instance, memberName);
            return value as string;
        }

        private static object ReadMemberObject(object instance, string memberName)
        {
            if (instance == null)
                return null;

            MemberInfo member = InsightwareReflectionCache.MemberDeclaredWalk(instance.GetType(), memberName);
            if (member == null)
                return null;

            try
            {
                FieldInfo field = member as FieldInfo;
                if (field != null)
                    return field.GetValue(instance);

                return ((PropertyInfo)member).GetValue(instance, null);
            }
            catch
            {
                return null;
            }
        }

        private static Transform GetTransformFromObject(object value)
        {
            if (value == null)
                return null;
            if (value is Transform transform)
                return transform;
            if (value is GameObject gameObject)
                return gameObject.transform;
            if (value is Component component)
                return component.transform;
            return null;
        }

        // ============================================================
        // MONSTER ESP
        // ============================================================

        // ---- ESP label caches --------------------------------------------------------
        // Labels used to be concatenated from scratch for every player / monster on every
        // frame (garbage -> periodic GC hitches). The text is rebuilt only when the rounded
        // distance, the name or the display flags change.
        private struct EspLabelCacheEntry
        {
            public int Distance;
            public int Flags;
            public string Name;
            public string Text;
        }

        private readonly Dictionary<int, EspLabelCacheEntry> monsterLabelCache =
            new Dictionary<int, EspLabelCacheEntry>(32);
        private readonly Dictionary<int, EspLabelCacheEntry> playerLabelCache =
            new Dictionary<int, EspLabelCacheEntry>(16);

        // Shared formatting for every text-based ESP label. When a primary label exists,
        // the rounded distance is rendered as a second, centered line by ESPStyle.
        // Distance-only labels stay on one line because there is no name to place above them.
        private static string BuildEspLabelText(string primaryText, int roundedDistance, bool showDistance)
        {
            if (!showDistance)
                return primaryText;

            string distanceText = roundedDistance.ToString() + "m";
            if (string.IsNullOrEmpty(primaryText))
                return distanceText;

            return primaryText + "\n[" + distanceText + "]";
        }

        private string GetMonsterEspLabel(int key, string name, float distance)
        {
            bool showName = espShowName;
            bool showDistance = espShowDistance;
            int flags = (showName ? 1 : 0) | (showDistance ? 2 : 0);
            int rounded = showDistance
                ? (int)Math.Round(distance, MidpointRounding.AwayFromZero)
                : 0;

            EspLabelCacheEntry entry;
            if (monsterLabelCache.TryGetValue(key, out entry) &&
                entry.Distance == rounded && entry.Flags == flags &&
                string.Equals(entry.Name, name, StringComparison.Ordinal))
                return entry.Text;

            string primaryText = showName ? name : null;
            string text = BuildEspLabelText(primaryText, rounded, showDistance);

            if (monsterLabelCache.Count > 256)
                monsterLabelCache.Clear();

            entry.Distance = rounded;
            entry.Flags = flags;
            entry.Name = name;
            entry.Text = text;
            monsterLabelCache[key] = entry;
            return text;
        }

        private static Func<PlayerAvatar, bool> playerDeadSetGetter;
        private static bool playerDeadSetGetterBuilt;

        private static bool IsPlayerDeadSet(PlayerAvatar player)
        {
            if (!playerDeadSetGetterBuilt)
            {
                playerDeadSetGetterBuilt = true;
                playerDeadSetGetter = FastAccess.Getter<PlayerAvatar, bool>(
                    CollectorGetCachedField(typeof(PlayerAvatar), "deadSet"));
            }

            if (playerDeadSetGetter != null)
            {
                try { return playerDeadSetGetter(player); }
                catch { }
            }

            return GetMemberBool(player, typeof(PlayerAvatar), "deadSet");
        }

        // The display name goes through SemiFunc + reflection fallbacks; it is read once per
        // player every two seconds instead of once per player per frame.
        private readonly Dictionary<int, string> playerEspNameCache = new Dictionary<int, string>(16);
        private float playerEspNameCacheExpire;

        private string GetPlayerEspName(PlayerAvatar player)
        {
            float now = Time.unscaledTime;
            if (now >= playerEspNameCacheExpire)
            {
                playerEspNameCacheExpire = now + 2f;
                playerEspNameCache.Clear();
            }

            int id = player.GetInstanceID();
            string name;
            if (playerEspNameCache.TryGetValue(id, out name) && name != null)
                return name;

            name = GetPlayerDisplayName(player);
            playerEspNameCache[id] = name;
            return name;
        }

        private string GetPlayerEspLabel(PlayerAvatar player, float distance)
        {
            string name = GetPlayerEspName(player);

            // Names and distance are toggled independently for players, so both
            // flags live in the cache key and take effect immediately.
            bool showName = espPlayerShowName;
            bool showDistance = espPlayerShowDistance;
            int flags = (showName ? 1 : 0) | (showDistance ? 2 : 0);
            int rounded = showDistance ? Mathf.RoundToInt(distance) : 0;
            int key = player.GetInstanceID();

            EspLabelCacheEntry entry;
            if (playerLabelCache.TryGetValue(key, out entry) &&
                entry.Distance == rounded &&
                entry.Flags == flags &&
                string.Equals(entry.Name, name, StringComparison.Ordinal))
                return entry.Text;

            // Same name / distance layout as monsters and item labels; an empty
            // primary yields a distance-only or fully empty label.
            string primaryText = showName ? name : null;
            string text = BuildEspLabelText(primaryText, rounded, showDistance);

            if (playerLabelCache.Count > 128)
                playerLabelCache.Clear();

            entry.Distance = rounded;
            entry.Flags = flags;
            entry.Name = name;
            entry.Text = text;
            playerLabelCache[key] = entry;
            return text;
        }

        private void DrawMonsterEspOverlay()
        {
            if (!EspShouldDraw())
                return;

            Camera cam = GetEspCamera();
            if (cam == null || !cam.isActiveAndEnabled || espLabelStyle == null)
                return;

            EnemyDirector director = EnemyDirector.instance;
            if (director == null || director.enemiesSpawned == null)
                return;

            EnsureEnemyParentEnemyField();

            PlayerAvatar avatar = PlayerAvatar.instance;
            Vector3 playerPosition = avatar != null
                ? avatar.transform.position
                : cam.transform.position;

            Color previousColor = GUI.color;
            SyncEspFontSize(EspLabelFontSize);

            for (int i = 0; i < director.enemiesSpawned.Count; i++)
            {
                EnemyParent parent = director.enemiesSpawned[i];
                if (parent == null || parent.EnableObject == null ||
                    !parent.EnableObject.activeInHierarchy)
                    continue;

                try
                {
                    Enemy enemy = GetEnemyFromParent(parent);
                    if (enemy == null || enemy.CenterTransform == null)
                        continue;

                    int id = parent.GetInstanceID();
                    Vector3 smoothed = FollowEsp(id, enemy.CenterTransform.position);
                    Vector3 anchorWorld = smoothed + Vector3.up * EspLabelHeightOffset;

                    float distance = Vector3.Distance(playerPosition, anchorWorld);
                    if (distance > espMaxDistance)
                        continue;

                    Vector3 viewport = EspWorldToViewport(cam, anchorWorld);
                    if (viewport.z <= 0f)
                        continue;

                    // Snapline: same gentle gradient line, monsters only (players
                    // have their own).
                    if (espMonsterSnaplines)
                    {
                        DrawEspSnapline(
                            EspViewportToScreen(viewport),
                            ApplyEspDistanceFade(new Color(0.82f, 0.65f, 0.62f, 1f), distance));
                    }

                    // Box / ground ring / health share one smoothed anchor so the
                    // stack moves as a unit instead of sliding apart.
                    Rect monsterBounds = default(Rect);
                    bool hasMonsterBounds = false;
                    if (espMonsterBox || espMonsterRing || espMonsterHealth)
                        hasMonsterBounds = DrawMonsterEspExtras(
                            cam, enemy, smoothed, distance, out monsterBounds);

                    string name = !string.IsNullOrEmpty(parent.enemyName)
                        ? CleanMonsterName(parent.enemyName)
                        : CleanMonsterName(enemy.gameObject.name);

                    if (!espShowName && !espShowDistance)
                        continue;

                    int meters;
                    Vector2 screenPos = SnapEsp(id, EspKindMonster, EspViewportToScreen(viewport), distance, out meters);

                    // Muted rose rather than a saturated red: readable at a
                    // glance without burning the eyes during long sessions.
                    Color labelColor = ApplyEspDistanceFade(new Color(0.82f, 0.65f, 0.62f, 0.92f), distance);

                    if (espMonsterBox && hasMonsterBounds)
                    {
                        // Box on: NAME rides ABOVE the box, DISTANCE sits
                        // BELOW it - two small groups instead of one stack.
                        float boxCenterX = Mathf.Floor(monsterBounds.center.x);

                        if (espShowName && !string.IsNullOrEmpty(name))
                        {
                            string nameOnly = BuildEspLabelText(name, 0, false);
                            ESPStyle.DrawStyled(
                                new Vector2(boxCenterX, monsterBounds.yMin - 2f),
                                nameOnly,
                                labelColor);
                        }

                        if (espShowDistance)
                        {
                            string distanceOnly = BuildEspLabelText(null, meters, true);
                            float distanceAnchorY =
                                monsterBounds.yMax + 2f + ESPStyle.TopExtent(distanceOnly);
                            ESPStyle.DrawStyled(
                                new Vector2(boxCenterX, distanceAnchorY),
                                distanceOnly,
                                labelColor);
                        }
                    }
                    else
                    {
                        // Box off: one combined label over the head, as before.
                        string monsterLabel = GetMonsterEspLabel(id, name, meters);
                        ESPStyle.DrawStyled(screenPos, monsterLabel, labelColor);
                    }
                }
                catch (Exception ex)
                {
                    // Monsters draw FIRST in the ESP pass - one broken enemy
                    // used to black out everything else on screen. Keep the
                    // frame alive and leave a single breadcrumb in the log.
                    if (!loggedMonsterEspError)
                    {
                        loggedMonsterEspError = true;
                        UnityEngine.Debug.LogWarning("[RepoInsight] Monster ESP draw failed: " + ex);
                    }
                }
            }

            // All queued 3D monster rings go out in one GL pass.
            try
            {
                FlushEspRingRequests(cam);
            }
            catch (Exception ex)
            {
                if (!loggedMonsterEspError)
                {
                    loggedMonsterEspError = true;
                    UnityEngine.Debug.LogWarning("[RepoInsight] Monster ESP ring pass failed: " + ex);
                }
                espRingRequests.Clear();
            }

            GUI.color = previousColor;
        }

        // ---- Monster box / ground ring / health ----------------------------
        // The box measures EVERY monster individually on its first valid frame
        // and caches that monster's own world bounds, so each creature gets a
        // box fitted to its own silhouette instead of one shared rectangle.
        private struct MonsterEspFit
        {
            public Vector3 CenterRel; // bounds center relative to CenterTransform
            public Vector3 FeetRel;   // root position relative to CenterTransform
            public Vector3 Size;      // world bounds size, measured once
        }

        private readonly Dictionary<int, MonsterEspFit> monsterEspFits =
            new Dictionary<int, MonsterEspFit>(64);

        // One breadcrumb per session if a monster ever throws mid-draw.
        private bool loggedMonsterEspError;

        private bool TryGetMonsterEspFit(Enemy enemy, out MonsterEspFit fit)
        {
            int key = enemy.GetInstanceID();
            if (monsterEspFits.TryGetValue(key, out fit))
                return true;

            Renderer[] renderers = enemy.GetComponentsInChildren<Renderer>(true);
            if (renderers == null || renderers.Length == 0)
                return false;

            Bounds bounds = default(Bounds);
            bool any = false;
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer renderer = renderers[i];
                if (renderer == null)
                    continue;
                if (!any)
                {
                    bounds = renderer.bounds;
                    any = true;
                }
                else
                {
                    bounds.Encapsulate(renderer.bounds);
                }
            }

            Transform centerTransform = enemy.CenterTransform;
            if (!any || centerTransform == null)
                return false;

            Vector3 size = bounds.size;
            // A spawn-in pose can measure paper thin - never cache that.
            if (size.y < 0.3f || size.x < 0.05f || size.z < 0.05f)
                return false;

            fit.CenterRel = bounds.center - centerTransform.position;
            fit.FeetRel = enemy.transform.position - centerTransform.position;
            fit.Size = size;

            // Sessions spawn many monsters; drop stale entries wholesale and
            // re-measure the live ones on the next frame.
            if (monsterEspFits.Count > 128)
                monsterEspFits.Clear();

            monsterEspFits[key] = fit;
            return true;
        }

        private bool TryGetMonsterEspBoxRect(Camera cam, Vector3 center, Vector3 size, out Rect rect)
        {
            rect = default(Rect);
            Vector3 half = size * 0.5f;

            float xMin = float.MaxValue, xMax = float.MinValue;
            float yMin = float.MaxValue, yMax = float.MinValue;

            for (int i = 0; i < 8; i++)
            {
                Vector3 corner = center + new Vector3(
                    (i & 1) == 0 ? -half.x : half.x,
                    (i & 2) == 0 ? -half.y : half.y,
                    (i & 4) == 0 ? -half.z : half.z);

                // A corner behind the camera would turn the box inside out.
                Vector3 viewport = EspWorldToViewport(cam, corner);
                if (viewport.z <= 0.05f)
                    return false;

                Vector2 screen = EspViewportToScreen(viewport);
                if (screen.x < xMin) xMin = screen.x;
                if (screen.x > xMax) xMax = screen.x;
                if (screen.y < yMin) yMin = screen.y;
                if (screen.y > yMax) yMax = screen.y;
            }

            if (xMax < 0f || yMax < 0f || xMin > Screen.width || yMin > Screen.height)
                return false;
            if (xMax - xMin < 4f || yMax - yMin < 4f)
                return false;

            rect = Rect.MinMaxRect(xMin, yMin, xMax, yMax);
            return true;
        }

        private bool TryGetMonsterEspHealth(Enemy enemy, out float ratio)
        {
            ratio = 0f;

            object health = ReadMemberObject(enemy, "Health");
            if (health == null)
                return false;
            if (ReadMemberObject(health, "dead") is bool dead && dead)
                return false;

            object current = ReadMemberObject(health, "healthCurrent");
            object max = ReadMemberObject(health, "health");
            float currentValue = current is int ci ? ci : current is float cf ? cf : -1f;
            float maxValue = max is int mi ? mi : max is float mf ? mf : 0f;
            if (currentValue < 0f || maxValue <= 0f)
                return false;

            ratio = Mathf.Clamp01(currentValue / maxValue);
            return true;
        }

        // Bloody 3D "tube" ring texture generated once and stretched into an
        // ellipse at draw time. Directional lighting from the top-left,
        // a white-hot specular streak along the lit side, deep blood red in
        // the shadowed part and a soft red glow around it - so the ring
        // reads as a volumetric object lying on the ground. No GL, no
        // per-frame mesh.
        private static Texture2D monsterGroundRingTexture;

        private static Texture2D GetMonsterGroundRingTexture()
        {
            if (monsterGroundRingTexture != null)
                return monsterGroundRingTexture;

            const int size = 128;
            Texture2D texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
            float center = (size - 1) * 0.5f;

            const float ringRadius = 0.84f; // stroke centreline
            const float ringWidth = 0.13f;  // stroke half-width
            Color bloodRed = new Color(0.80f, 0.05f, 0.05f);
            Color bloodDark = new Color(0.30f, 0.01f, 0.02f);
            Color hot = new Color(1f, 0.93f, 0.90f);
            Vector2 light = new Vector2(-0.45f, -0.85f).normalized; // top-left

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = (x - center) / center;
                    float dy = (y - center) / center;
                    float d = Mathf.Sqrt(dx * dx + dy * dy);

                    Color color;
                    float u = (d - ringRadius) / ringWidth; // -1..1 across the tube
                    if (Mathf.Abs(u) < 1f)
                    {
                        float h = Mathf.Sqrt(1f - u * u);           // tube height profile
                        float invD = d > 0.0001f ? 1f / d : 0f;
                        float ndl = (dx * invD) * light.x + (dy * invD) * light.y;

                        // Lit side rolls from dark blood red into hot red.
                        float diffuse = Mathf.Clamp01(h * (0.45f + 0.55f * ndl));
                        Color tube = Color.Lerp(bloodDark, bloodRed, Mathf.Clamp01(diffuse * 1.7f));

                        // White-hot specular streak on the lit shoulder.
                        float spec = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.30f, 0.95f, h)) *
                            Mathf.Clamp01(ndl * 0.5f + 0.5f);
                        color = Color.Lerp(tube, hot, Mathf.Clamp01(spec));

                        // Soft anti-aliased edges instead of a hard cut.
                        color.a = Mathf.Clamp01((1f - Mathf.Abs(u)) * 3.5f);
                    }
                    else
                    {
                        // Blood-red glow spilling outwards (weaker inwards).
                        float beyond = d > ringRadius
                            ? d - ringRadius
                            : (ringRadius - d) * 0.55f;
                        color = new Color(bloodRed.r, bloodRed.g, bloodRed.b,
                            Mathf.Exp(-beyond * 13f) * 0.40f);
                    }

                    texture.SetPixel(x, y, color);
                }
            }

            texture.Apply(false);
            texture.filterMode = FilterMode.Bilinear;
            texture.wrapMode = TextureWrapMode.Clamp;
            monsterGroundRingTexture = texture;
            return texture;
        }

        // ---- True 3D ground rings (WorldVisuals GL pipeline) -------------
        // A REAL world-space circle lying flat on the ground: every segment
        // is projected through the gameplay camera, clipped against the near
        // plane and cut around open menu windows - the same proven drawing
        // the valuable ground rings use. Perspective-correct: the ellipse
        // shape, the line thickness and the travelling shimmer all follow
        // the actual 3D scene instead of being a flat screen decal.

        private static readonly Color EspRingBloodRed = new Color(0.85f, 0.06f, 0.06f, 1f);

        // Blood-red <-> white shimmer TRAVELLING around the circumference,
        // biased bright so the red phase still reads on dark floors.
        private static Color GetEspRingShimmerColor(float phase, float alpha, float colorScale)
        {
            float p = phase - Mathf.Floor(phase);
            float s = 0.5f + 0.5f * Mathf.Sin((p * 2f - 0.5f) * Mathf.PI);
            Color c = Color.Lerp(EspRingBloodRed, Color.white, 0.15f + 0.85f * s);
            c.r *= colorScale;
            c.g *= colorScale;
            c.b *= colorScale;
            c.a = Mathf.Clamp01(alpha);
            return c;
        }

        // One true-3D ring. Must run inside GL.Begin(GL.QUADS) - see
        // FlushEspRingRequests.
        private void DrawEsp3DRing(
            Vector3 center, float radius, float alpha, float now,
            float phaseOffset, float halfMeters, float minPx, float maxPx, float colorScale)
        {
            const int segments = 48;
            float phaseShift = now * 0.35f + phaseOffset;

            Vector3 prev = center + new Vector3(radius, 0f, 0f);
            Color prevColor = GetEspRingShimmerColor(phaseShift, alpha, colorScale);
            for (int s = 1; s <= segments; s++)
            {
                float frac = s / (float)segments;
                float angle = frac * Mathf.PI * 2f;
                Vector3 next = center + new Vector3(
                    Mathf.Cos(angle) * radius, 0f, Mathf.Sin(angle) * radius);
                Color nextColor = GetEspRingShimmerColor(phaseShift + frac, alpha, colorScale);
                VisualSegmentW(prev, next, halfMeters, minPx, maxPx, prevColor, nextColor);
                prev = next;
                prevColor = nextColor;
            }
        }

        // Opens the proven GL pass shared by every world visual. Returns
        // false when the pipeline is unavailable - then nothing may draw.
        private bool BeginEspRingGlPass(Camera cam)
        {
            if (cam == null || cam.orthographic)
                return false;
            if (!VisualEnsureLineMaterial())
                return false;

            if (visualFrameCam != cam || !Mathf.Approximately(visualFrameTime, Time.unscaledTime))
                VisualRefreshProjection(cam);

            visualLineMaterial.SetPass(0);
            GL.PushMatrix();
            GL.LoadPixelMatrix();
            return true;
        }

        private static void EndEspRingGlPass()
        {
            GL.PopMatrix();
        }

        // One queued ring draw. All rings of a frame go into a single GL
        // pass instead of one pass per monster.
        private struct Esp3DRingRequest
        {
            public Vector3 Center;
            public float Radius;
            public float Alpha;
            public float ColorScale;
            public float PhaseOffset;
            public float HalfMeters;
            public float MinPx;
            public float MaxPx;
        }

        private readonly List<Esp3DRingRequest> espRingRequests = new List<Esp3DRingRequest>(64);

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
                    float now = Time.unscaledTime;
                    for (int i = 0; i < espRingRequests.Count; i++)
                    {
                        Esp3DRingRequest r = espRingRequests[i];
                        DrawEsp3DRing(
                            r.Center, r.Radius, r.Alpha, now,
                            r.PhaseOffset, r.HalfMeters, r.MinPx, r.MaxPx, r.ColorScale);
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

        private void DrawMonsterEspRing(Rect rect, Color color)
        {
            if (color.a <= 0.004f || rect.width < 6f || rect.height < 3f)
                return;

            Color previous = GUI.color;
            GUI.color = color;
            Texture2D texture = GetMonsterGroundRingTexture();
            for (int i = 0, parts = EspMask.Split(rect); i < parts; i++)
            {
                EspMask.Enter(i);
                GUI.DrawTexture(rect, texture, ScaleMode.StretchToFill, true);
                EspMask.Leave();
            }
            GUI.color = previous;
        }

        private void DrawMonsterEspBar(Rect rect, Color color)
        {
            if (color.a <= 0.004f || rect.width < 1f || rect.height < 1f)
                return;

            Color previous = GUI.color;
            GUI.color = color;
            for (int i = 0, parts = EspMask.Split(rect); i < parts; i++)
            {
                EspMask.Enter(i);
                GUI.DrawTexture(rect, Texture2D.whiteTexture, ScaleMode.StretchToFill, true);
                EspMask.Leave();
            }
            GUI.color = previous;
        }

        // Box + ground ring + health for one monster. The box wraps the
        // monster's own measured silhouette, the ring hugs the feet and is
        // fitted to the model width (darkening as the monster fills more of
        // the screen so big ones never burn the eyes), and the health bar
        // sits on the right side of the silhouette - nothing near the head.
        // Returns the fitted screen rect (when the projection is usable) so
        // the caller can park the label under the box.
        private bool DrawMonsterEspExtras(
            Camera cam, Enemy enemy, Vector3 smoothed, float distance, out Rect boundsRect)
        {
            boundsRect = default(Rect);

            MonsterEspFit fit;
            if (!TryGetMonsterEspFit(enemy, out fit))
            {
                // The model could not be measured (spawn pose, missing
                // renderers). Fall back to a human-sized guess so the
                // visuals still appear instead of vanishing entirely; the
                // real measurement takes over as soon as it succeeds.
                Transform fallbackCenter = enemy.CenterTransform;
                if (fallbackCenter == null)
                    return false;

                fit.CenterRel = Vector3.zero;
                fit.FeetRel = enemy.transform.position - fallbackCenter.position;
                fit.Size = new Vector3(1.1f, 2.0f, 1.1f);
            }

            Vector3 boxCenter = smoothed + fit.CenterRel;
            bool hasRect = TryGetMonsterEspBoxRect(cam, boxCenter, fit.Size, out boundsRect);
            if (!hasRect)
                boundsRect = default(Rect);

            if (espMonsterBox && hasRect)
            {
                Color boxColor = ApplyEspDistanceFade(new Color(0.72f, 0.80f, 0.75f, 0.85f), distance);
                DrawEspScreenBox(boundsRect, boxColor, boxColor);
            }

            // Shared silhouette half-width: taken from the fitted rect when
            // possible, otherwise from a two-point projection of the width.
            float halfW;
            if (hasRect)
            {
                halfW = boundsRect.width * 0.5f;
            }
            else
            {
                Vector3 leftVp = EspWorldToViewport(cam, boxCenter - new Vector3(fit.Size.x * 0.5f, 0f, 0f));
                Vector3 rightVp = EspWorldToViewport(cam, boxCenter + new Vector3(fit.Size.x * 0.5f, 0f, 0f));
                halfW = leftVp.z > 0.05f && rightVp.z > 0.05f
                    ? Mathf.Abs(EspViewportToScreen(rightVp).x - EspViewportToScreen(leftVp).x) * 0.5f
                    : 0f;
            }

            // Ring at the feet: a REAL 3D circle lying on the ground plane,
            // fitted to the monster's own footprint, shimmering blood-red
            // <-> white around the circumference and darkening as the
            // monster fills more of the screen. Drawn through the
            // WorldVisuals pipeline (queued, one GL pass per frame).
            Vector3 feetWorld = smoothed + fit.FeetRel;
            if (espMonsterRing && halfW >= 3f && VisualDepth(feetWorld) > 0.05f)
            {
                float worldRadius = Mathf.Clamp(
                    Mathf.Max(fit.Size.x, fit.Size.z) * 0.5f * 1.15f + 0.05f,
                    0.25f, 4.5f);

                float big = Mathf.Clamp01((halfW * 2f - 150f) / 380f);
                float now = Time.unscaledTime;
                float breathe = 0.78f + 0.22f * (0.5f + 0.5f * Mathf.Sin(now * 2.4f));
                float distAlpha = ApplyEspDistanceFade(Color.white, distance).a;

                // Soft blood pool glowing on the ground around the ring.
                Esp3DRingRequest halo;
                halo.Center = feetWorld + Vector3.up * 0.015f;
                halo.Radius = worldRadius * 1.32f;
                halo.Alpha = Mathf.Lerp(0.17f, 0.05f, big) * breathe * distAlpha;
                halo.ColorScale = 1f;
                halo.PhaseOffset = 0.25f;
                halo.HalfMeters = 0.05f;
                halo.MinPx = 2f;
                halo.MaxPx = 7f;
                espRingRequests.Add(halo);

                // The bright 3D ring itself; big monsters dim it so it never
                // burns the eyes.
                Esp3DRingRequest main;
                main.Center = feetWorld + Vector3.up * 0.02f;
                main.Radius = worldRadius;
                main.Alpha = Mathf.Lerp(0.85f, 0.30f, big) * breathe * distAlpha;
                main.ColorScale = Mathf.Lerp(1f, 0.45f, big);
                main.PhaseOffset = 0f;
                main.HalfMeters = 0.024f;
                main.MinPx = 1.2f;
                main.MaxPx = 3.6f;
                espRingRequests.Add(main);
            }

            // Health: slim bar on the right side of the silhouette.
            if (espMonsterHealth && hasRect)
            {
                float ratio;
                if (TryGetMonsterEspHealth(enemy, out ratio))
                {
                    const float barWidth = 3.5f;
                    Rect track = new Rect(boundsRect.xMax + 5f, boundsRect.y, barWidth, boundsRect.height);
                    DrawMonsterEspBar(track, ApplyEspDistanceFade(new Color(0f, 0f, 0f, 0.26f), distance));

                    float fillHeight = track.height * ratio;
                    DrawMonsterEspBar(
                        new Rect(track.x, track.yMax - fillHeight, barWidth, fillHeight),
                        ApplyEspDistanceFade(new Color(0.55f, 0.86f, 0.58f, 0.70f), distance));
                }
            }

            return hasRect;
        }

        private static void EnsureEnemyParentEnemyField()
        {
            if (enemyParentEnemyField != null)
                return;

            enemyParentEnemyField = typeof(EnemyParent).GetField(
                "Enemy",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        }

        // Compiled accessors. FieldInfo.GetValue / MethodInfo.Invoke are slow on Mono and box
        // every value; a DynamicMethod getter or an open-instance delegate is a plain call.
        // Every user falls back to the original reflection path when a delegate cannot be built.
        private static class FastAccess
        {
            public static Func<TOwner, TValue> Getter<TOwner, TValue>(FieldInfo field)
            {
                if (field == null || field.IsStatic)
                    return null;

                try
                {
                    if (field.DeclaringType == null || !field.DeclaringType.IsAssignableFrom(typeof(TOwner)))
                        return null;
                    if (field.FieldType != typeof(TValue) &&
                        (field.FieldType.IsValueType || typeof(TValue).IsValueType ||
                         !typeof(TValue).IsAssignableFrom(field.FieldType)))
                        return null;

                    DynamicMethod method = new DynamicMethod(
                        "iw_get_" + field.Name,
                        typeof(TValue),
                        new Type[] { typeof(TOwner) },
                        typeof(TOwner).Module,
                        true);
                    ILGenerator il = method.GetILGenerator();
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldfld, field);
                    il.Emit(OpCodes.Ret);
                    return (Func<TOwner, TValue>)method.CreateDelegate(typeof(Func<TOwner, TValue>));
                }
                catch
                {
                    return null;
                }
            }

            public static Action<TOwner, float> FloatAction<TOwner>(MethodInfo method)
            {
                if (method == null || method.IsStatic)
                    return null;

                try
                {
                    return (Action<TOwner, float>)Delegate.CreateDelegate(typeof(Action<TOwner, float>), method);
                }
                catch
                {
                    return null;
                }
            }
        }

        private static Func<EnemyParent, Enemy> enemyParentEnemyGetter;
        private static bool enemyParentEnemyGetterBuilt;

        private static Enemy GetEnemyFromParent(EnemyParent parent)
        {
            if (parent == null)
                return null;

            if (!enemyParentEnemyGetterBuilt)
            {
                EnsureEnemyParentEnemyField();
                enemyParentEnemyGetter = FastAccess.Getter<EnemyParent, Enemy>(enemyParentEnemyField);
                enemyParentEnemyGetterBuilt = true;
            }

            if (enemyParentEnemyGetter != null)
            {
                try { return enemyParentEnemyGetter(parent); }
                catch { }
            }

            EnsureEnemyParentEnemyField();
            if (enemyParentEnemyField == null)
                return null;

            try
            {
                return enemyParentEnemyField.GetValue(parent) as Enemy;
            }
            catch
            {
                return null;
            }
        }

        private static readonly Dictionary<string, string> cleanMonsterNameCache =
            new Dictionary<string, string>(32);

        private static string CleanMonsterName(string value)
        {
            if (string.IsNullOrEmpty(value))
                return "Monster";

            string cached;
            if (cleanMonsterNameCache.TryGetValue(value, out cached))
                return cached;

            string result = CleanMonsterNameUncached(value);
            if (cleanMonsterNameCache.Count > 512)
                cleanMonsterNameCache.Clear();
            cleanMonsterNameCache[value] = result;
            return result;
        }

        private static string CleanMonsterNameUncached(string value)
        {
            if (string.IsNullOrEmpty(value))
                return "Monster";

            string name = value.Replace("(Clone)", string.Empty).Trim();
            if (name.StartsWith("Enemy - ", StringComparison.OrdinalIgnoreCase))
                name = name.Substring(8).Trim();

            return string.IsNullOrEmpty(name) ? "Monster" : name;
        }

        // ============================================================
        // ITEM ESP
        // ============================================================

        // ---- Item ESP caches ---------------------------------------------------------
        // RefreshItemEspTargets runs twice a second, but it only walks the list of known
        // objects (SceneObjects.cs) and picks those in range. The components of each object
        // are looked up once, its labels and measurements live as long as the object does.
        private sealed class ItemEspRootCache
        {
            public PhysGrabObject Phys;
            public ValuableObject Valuable;
            public ItemAttributes Attributes;
            public Rigidbody Body;
        }

        private sealed class ItemLabelCache
        {
            public int Flags;
            public int Value;
            public int Distance;
            public string Text;
            public float RawValue;
            public float ValueReadAt;

            // Centre of the object in the current frame.
            public int CenterFrame = -1;
            public Vector3 Center;
            public readonly EspFollowState Follow = new EspFollowState();

            // Measured from the renderers only when the object was turned, or once a second.
            public float NextMeasure;
            public bool Measured;
            public Quaternion MeasuredRotation;
            public float OffsetTarget = 0.35f;              // label height above the centre
            public Vector3 RingOffsetTarget = new Vector3(0f, -0.25f, 0f);
            public float RingRadiusTarget = 0.55f;

            // What is shown: eased towards the measured values.
            public float OffsetY = 0.35f;
            public Vector3 RingOffset = new Vector3(0f, -0.25f, 0f);
            public float RingRadius = 0.55f;
        }

        private const float ItemEspMeasureInterval = 0.25f;
        private const float ItemEspRemeasureInterval = 1f;
        private const float ItemEspTurnedAngle = 4f;
        private const float ItemEspEaseRate = 12f;
        private const float ItemEspPruneInterval = 10f;

        private readonly Dictionary<int, ItemEspRootCache> itemEspRootCache =
            new Dictionary<int, ItemEspRootCache>(128);
        private readonly Dictionary<ItemEspTarget, ItemLabelCache> itemLabelCache =
            new Dictionary<ItemEspTarget, ItemLabelCache>(64);
        private float itemEspNextPrune;
        private readonly List<int> itemEspDeadRoots = new List<int>();
        private readonly Dictionary<int, ItemEspTarget> itemEspTargetPool =
            new Dictionary<int, ItemEspTarget>(128);
        private static readonly Comparison<ItemEspTarget> itemEspDistanceComparison =
            (a, b) => a.Distance.CompareTo(b.Distance);
        private static readonly System.Text.StringBuilder itemLabelBuilder =
            new System.Text.StringBuilder(64);

        // Nearby item labels merge: when more than ItemEspMergeThreshold items sit
        // within ItemEspMergeRadius of each other (loot piles in a cart or in the
        // extraction receiver), their labels collapse into a single label that
        // shows how many items are in the pile and their summed value.
        //
        // The piles are kept between refreshes. A pile accepts items within MergeRadius and
        // lets them go only past LeaveRadius, so nothing flips while standing on the edge.
        private const int ItemEspMergeThreshold = 3;
        private const float ItemEspMergeRadius = 1.5f;
        private const float ItemEspLeaveRadius = 2f;

        private sealed class ItemEspCluster
        {
            public readonly List<ItemEspTarget> Members = new List<ItemEspTarget>(16);
            public int Id;
            public Vector3 Center;
            public bool Merged;
            public float Distance;

            // When items join or leave, the label glides to the new centre.
            public Vector3 Shown;
            public Vector3 Shift;
            public int ShownFrame = -100;
            public int ShownCount;

            public string CachedText;
            public int CachedFlags = -1;
            public int CachedCount;
            public int CachedValue;
            public int CachedDistance;
        }

        private readonly List<ItemEspCluster> itemEspClusters = new List<ItemEspCluster>(32);
        private static readonly Comparison<ItemEspCluster> itemEspClusterComparison =
            (a, b) => a.Distance.CompareTo(b.Distance);
        private int itemEspClusterNextId;
        private int itemEspRefreshStamp;
        private bool itemEspRegroup;

        private static ItemEspRootCache BuildItemEspRootCache(GameObject root)
        {
            ItemEspRootCache cache = new ItemEspRootCache();

            cache.Phys = root.GetComponent<PhysGrabObject>();

            cache.Valuable = root.GetComponent<ValuableObject>();
            if (cache.Valuable == null)
                cache.Valuable = root.GetComponentInChildren<ValuableObject>(true);

            cache.Attributes = root.GetComponent<ItemAttributes>();
            if (cache.Attributes == null)
                cache.Attributes = root.GetComponentInChildren<ItemAttributes>(true);

            cache.Body = root.GetComponent<Rigidbody>();
            if (cache.Body == null)
                cache.Body = root.GetComponentInChildren<Rigidbody>(true);

            return cache;
        }

        private void ClearItemEspCaches()
        {
            itemEspTargets.Clear();
            itemEspClusters.Clear();
            itemEspRootCache.Clear();
            itemEspTargetPool.Clear();
            itemLabelCache.Clear();
        }

        // Forgets objects that no longer exist.
        private void PruneItemEspCaches()
        {
            itemEspDeadRoots.Clear();
            foreach (KeyValuePair<int, ItemEspRootCache> pair in itemEspRootCache)
                if (pair.Value.Phys == null)
                    itemEspDeadRoots.Add(pair.Key);

            for (int i = 0; i < itemEspDeadRoots.Count; i++)
            {
                int id = itemEspDeadRoots[i];
                itemEspRootCache.Remove(id);

                ItemEspTarget target;
                if (itemEspTargetPool.TryGetValue(id, out target))
                {
                    itemEspTargetPool.Remove(id);
                    itemLabelCache.Remove(target);
                }
            }
        }

        private ItemLabelCache GetItemLabelCache(ItemEspTarget target)
        {
            ItemLabelCache cache;
            if (!itemLabelCache.TryGetValue(target, out cache))
            {
                cache = new ItemLabelCache();
                cache.Flags = -1;
                itemLabelCache[target] = cache;
            }
            return cache;
        }

        private void RefreshItemEspTargets()
        {
            itemEspTargets.Clear();
            itemEspRefreshStamp++;
            itemEspRegroup = true;

            float now = Time.unscaledTime;
            if (now >= itemEspNextPrune)
            {
                itemEspNextPrune = now + ItemEspPruneInterval;
                PruneItemEspCaches();
            }

            List<PhysGrabObject> objects = sceneGrabObjects.Get();

            PlayerAvatar avatar = PlayerAvatar.instance;
            Vector3 playerPosition = avatar != null
                ? avatar.transform.position
                : (Camera.main != null ? Camera.main.transform.position : Vector3.zero);

            for (int i = 0; i < objects.Count; i++)
            {
                PhysGrabObject phys = objects[i];
                if (phys == null)
                    continue;

                GameObject root = phys.gameObject;
                if (!root.activeInHierarchy)
                    continue;

                int rootId = root.GetInstanceID();
                ItemEspRootCache rootCache;
                if (!itemEspRootCache.TryGetValue(rootId, out rootCache))
                {
                    rootCache = BuildItemEspRootCache(root);
                    itemEspRootCache[rootId] = rootCache;
                }

                if (phys.grabbed)
                    continue;

                ValuableObject valuable = rootCache.Valuable;
                ItemAttributes attributes = rootCache.Attributes;

                // The two categories are filtered independently: valuables and
                // regular props can each be highlighted on or off, so both, one
                // or neither category can be shown.
                if (valuable != null)
                {
                    if (!espItemShowValuables)
                        continue;
                }
                else
                {
                    // Regular items require ItemAttributes; bare level geometry
                    // is never shown. A valuable prefab that also carries
                    // ItemAttributes still counts as a valuable.
                    if (!espItemShowRegular || attributes == null)
                        continue;
                }

                Vector3 basePosition = root.transform.position;
                float distance = Vector3.Distance(playerPosition, basePosition);
                if (distance > espItemMaxDistance)
                    continue;

                Rigidbody body = rootCache.Body;
                Transform anchor = body != null ? body.transform : root.transform;

                // Targets are pooled per root: no new object, no reflection-based name lookup
                // and no discarded label cache on every 0.5 s refresh.
                ItemEspTarget target;
                if (!itemEspTargetPool.TryGetValue(rootId, out target))
                {
                    target = new ItemEspTarget { NameFinalAt = now + 3f };
                    itemEspTargetPool[rootId] = target;
                }

                // The game fills in the name of a new item a moment after creating it.
                if (target.Name == null || now < target.NameFinalAt)
                    target.Name = GetItemDisplayName(root, attributes);

                target.Root = root;
                target.Anchor = anchor;
                target.Body = body;
                target.Renderers = GetRootRenderers(root.transform).Renderers;
                target.Valuable = valuable;
                target.Attributes = attributes;
                target.Value = GetItemDisplayValue(valuable, attributes);
                target.Distance = distance;
                target.Stamp = itemEspRefreshStamp;

                itemEspTargets.Add(target);
            }

            itemEspTargets.Sort(itemEspDistanceComparison);
        }

        private void DrawItemEspOverlay()
        {
            if (!EspShouldDraw())
                return;

            Camera cam = GetEspCamera();
            if (cam == null || !cam.isActiveAndEnabled || espItemLabelStyle == null)
                return;

            PlayerAvatar avatar = PlayerAvatar.instance;
            Vector3 playerPosition = avatar != null
                ? avatar.transform.position
                : cam.transform.position;

            if (itemEspRegroup)
            {
                itemEspRegroup = false;
                RegroupItemEsp(playerPosition);
            }

            int drawn = 0;
            Color previous = GUI.color;
            SyncEspFontSize(espItemFontSize);

            for (int c = 0; c < itemEspClusters.Count && drawn < espItemMaxLabels; c++)
            {
                ItemEspCluster cluster = itemEspClusters[c];

                if (cluster.Merged)
                {
                    // One label for the whole pile.
                    Vector3 center;
                    if (!TryGetClusterLabelPosition(cluster, out center))
                        continue;

                    int meters;
                    Vector2 screenPos;
                    if (!TryPlaceItemLabel(cam, playerPosition, center, cluster.Id, EspKindItemPile,
                            out screenPos, out meters))
                        continue;

                    if (DrawItemLabel(screenPos, BuildMergedItemLabel(cluster, meters, Time.unscaledTime), meters))
                        drawn++;
                    continue;
                }

                // Small groups and single items keep one label per item.
                List<ItemEspTarget> members = cluster.Members;
                for (int m = 0; m < members.Count && drawn < espItemMaxLabels; m++)
                {
                    ItemEspTarget target = members[m];
                    if (target.Root == null || !target.Root.activeInHierarchy)
                        continue;

                    int meters;
                    Vector2 screenPos;
                    if (!TryPlaceItemLabel(cam, playerPosition, GetItemLabelWorldPosition(target),
                            target.Root.GetInstanceID(), EspKindItem, out screenPos, out meters))
                        continue;

                    if (DrawItemLabel(screenPos, BuildItemLabel(target, meters), meters))
                        drawn++;
                }
            }

            GUI.color = previous;
        }

        // ---- Item 3D rings ------------------------------------------------
        // One true-3D blood-red/white ring lying on the ground under every
        // item of the items list, drawn through the WorldVisuals GL pipeline:
        // perspective-correct, near-plane clipped, cut around open menu
        // windows. Runs standalone of the item labels.
        private void DrawItemEspRingOverlay()
        {
            if (!EspShouldDraw())
                return;

            Camera cam = GetEspCamera();
            if (cam == null || !cam.isActiveAndEnabled || cam.orthographic)
                return;

            try
            {
                PlayerAvatar avatar = PlayerAvatar.instance;
                Vector3 playerPosition = avatar != null
                    ? avatar.transform.position
                    : cam.transform.position;

                espRingRequests.Clear();
                float now = Time.unscaledTime;
                int added = 0;

                for (int i = 0; i < itemEspTargets.Count && added < 48; i++)
                {
                    ItemEspTarget target = itemEspTargets[i];
                    if (target == null || target.Root == null || !target.Root.activeInHierarchy)
                        continue;

                    Vector3 anchorPosition = target.Anchor != null
                        ? target.Anchor.position
                        : target.Root.transform.position;
                    float distance = Vector3.Distance(playerPosition, anchorPosition);
                    if (distance > espItemMaxDistance)
                        continue;

                    // Ground-hugging placement measured from the item's own
                    // renderers and eased by the label cache.
                    ItemLabelCache cache = GetItemLabelCache(target);
                    Vector3 liveCenter = GetItemLiveCenter(target, cache);
                    Vector3 ringCenter = liveCenter + cache.RingOffset;
                    float radius = Mathf.Clamp(cache.RingRadius * 1.1f, 0.22f, 2.2f);

                    if (VisualDepth(ringCenter) < 0.05f)
                        continue;

                    float distAlpha = ApplyEspDistanceFade(Color.white, distance).a;
                    float breathe = 0.78f + 0.22f *
                        (0.5f + 0.5f * Mathf.Sin(now * 2.4f + i * 0.7f));
                    float phaseOffset = i * 0.13f;

                    // Faint blood pool under the ring.
                    Esp3DRingRequest halo;
                    halo.Center = ringCenter + Vector3.up * 0.012f;
                    halo.Radius = radius * 1.3f;
                    halo.Alpha = 0.16f * breathe * distAlpha;
                    halo.ColorScale = 1f;
                    halo.PhaseOffset = phaseOffset + 0.25f;
                    halo.HalfMeters = 0.05f;
                    halo.MinPx = 2f;
                    halo.MaxPx = 6f;
                    espRingRequests.Add(halo);

                    // The bright 3D ring itself.
                    Esp3DRingRequest main;
                    main.Center = ringCenter + Vector3.up * 0.02f;
                    main.Radius = radius;
                    main.Alpha = 0.80f * breathe * distAlpha;
                    main.ColorScale = 1f;
                    main.PhaseOffset = phaseOffset;
                    main.HalfMeters = 0.022f;
                    main.MinPx = 1.1f;
                    main.MaxPx = 3.2f;
                    espRingRequests.Add(main);
                    added++;
                }

                FlushEspRingRequests(cam);
            }
            catch (Exception ex)
            {
                // Never take the rest of the ESP pass down with us.
                if (!loggedMonsterEspError)
                {
                    loggedMonsterEspError = true;
                    UnityEngine.Debug.LogWarning("[RepoInsight] Item ESP ring pass failed: " + ex);
                }
                espRingRequests.Clear();
            }
        }

        private bool TryPlaceItemLabel(
            Camera cam, Vector3 playerPosition, Vector3 world, int id, int kind,
            out Vector2 screenPos, out int meters)
        {
            screenPos = default(Vector2);
            meters = 0;

            float distance = Vector3.Distance(playerPosition, world);
            if (distance > espItemMaxDistance)
                return false;

            Vector3 viewport = EspWorldToViewport(cam, world);
            if (viewport.z <= 0f || viewport.x < 0.01f || viewport.x > 0.99f ||
                viewport.y < 0.01f || viewport.y > 0.99f)
                return false;

            screenPos = SnapEsp(id, kind, EspViewportToScreen(viewport), distance, out meters);
            return true;
        }

        private static bool DrawItemLabel(Vector2 screenPos, string label, float distance)
        {
            if (string.IsNullOrEmpty(label))
                return false;

            ESPStyle.DrawStyled(
                screenPos,
                label,
                ApplyEspDistanceFade(new Color(0.82f, 0.76f, 0.60f, 0.93f), distance));
            return true;
        }

        // Puts every item of the last refresh into a pile (or a pile of its own).
        private void RegroupItemEsp(Vector3 playerPosition)
        {
            float mergeSqr = ItemEspMergeRadius * ItemEspMergeRadius;
            float leaveSqr = ItemEspLeaveRadius * ItemEspLeaveRadius;

            // 1) drop what is gone, then what has moved away from its pile. The centre is taken
            //    from the current positions, so a pile that travels in a cart stays together.
            for (int c = 0; c < itemEspClusters.Count; c++)
            {
                ItemEspCluster cluster = itemEspClusters[c];
                List<ItemEspTarget> members = cluster.Members;
                for (int m = members.Count - 1; m >= 0; m--)
                {
                    if (!IsItemEspListed(members[m]))
                    {
                        members[m].Cluster = null;
                        members.RemoveAt(m);
                    }
                }

                UpdateClusterCenter(cluster);
                for (int m = members.Count - 1; m >= 0 && members.Count > 1; m--)
                {
                    if ((GetItemLabelWorldPosition(members[m]) - cluster.Center).sqrMagnitude > leaveSqr)
                    {
                        members[m].Cluster = null;
                        members.RemoveAt(m);
                    }
                }
                UpdateClusterCenter(cluster);
            }

            // 2) loose items join the biggest pile in reach.
            for (int i = 0; i < itemEspTargets.Count; i++)
            {
                ItemEspTarget target = itemEspTargets[i];
                if (!IsItemEspListed(target) || (target.Cluster != null && target.Cluster.Merged))
                    continue;

                Vector3 position = GetItemLabelWorldPosition(target);
                ItemEspCluster current = target.Cluster;
                ItemEspCluster best = current;
                for (int c = 0; c < itemEspClusters.Count; c++)
                {
                    ItemEspCluster candidate = itemEspClusters[c];
                    if (candidate == current || candidate.Members.Count == 0 ||
                        (candidate.Center - position).sqrMagnitude > mergeSqr)
                        continue;

                    if (best == null || candidate.Members.Count > best.Members.Count ||
                        (candidate.Members.Count == best.Members.Count && candidate.Id < best.Id))
                        best = candidate;
                }

                if (best == null)
                {
                    best = new ItemEspCluster { Id = ++itemEspClusterNextId };
                    itemEspClusters.Add(best);
                }
                if (best == current)
                    continue;

                if (current != null)
                {
                    current.Members.Remove(target);
                    UpdateClusterCenter(current);
                }
                best.Members.Add(target);
                target.Cluster = best;
                UpdateClusterCenter(best);
            }

            // 3) nearest first: the label limit cuts off the farthest ones.
            for (int c = itemEspClusters.Count - 1; c >= 0; c--)
            {
                ItemEspCluster cluster = itemEspClusters[c];
                int count = cluster.Members.Count;
                if (count == 0)
                {
                    itemEspClusters.RemoveAt(c);
                    continue;
                }

                cluster.Merged = count > ItemEspMergeThreshold ||
                                 (cluster.Merged && count == ItemEspMergeThreshold);
                cluster.Distance = Vector3.Distance(playerPosition, cluster.Center);
            }
            itemEspClusters.Sort(itemEspClusterComparison);
        }

        // The refresh also lists valuables that are needed for the ground rings only.
        private bool IsItemEspListed(ItemEspTarget target)
        {
            return target.Stamp == itemEspRefreshStamp && target.Root != null &&
                   (target.Valuable == null || espItemShowValuables);
        }

        private void UpdateClusterCenter(ItemEspCluster cluster)
        {
            Vector3 sum = Vector3.zero;
            int count = cluster.Members.Count;
            for (int m = 0; m < count; m++)
                sum += GetItemLabelWorldPosition(cluster.Members[m]);
            if (count > 0)
                cluster.Center = sum / count;
        }

        private bool TryGetClusterLabelPosition(ItemEspCluster cluster, out Vector3 position)
        {
            Vector3 sum = Vector3.zero;
            int count = 0;
            for (int m = 0; m < cluster.Members.Count; m++)
            {
                ItemEspTarget member = cluster.Members[m];
                if (member.Root == null || !member.Root.activeInHierarchy)
                    continue;

                sum += GetItemLabelWorldPosition(member);
                count++;
            }

            position = default(Vector3);
            if (count == 0)
                return false;

            Vector3 center = sum / count;
            int frame = Time.frameCount;
            if (frame - cluster.ShownFrame > 2)
                cluster.Shift = Vector3.zero;
            else if (count != cluster.ShownCount)
                cluster.Shift = cluster.Shown - center;
            else
                cluster.Shift *= Mathf.Exp(-ItemEspEaseRate * Time.unscaledDeltaTime);

            cluster.Shown = center + cluster.Shift;
            cluster.ShownFrame = frame;
            cluster.ShownCount = count;
            position = cluster.Shown;
            return true;
        }

        // Centre of mass of the object as it is drawn. Rigidbody.worldCenterOfMass moves in
        // physics steps; the transform is what the camera shows.
        private Vector3 GetItemLiveCenter(ItemEspTarget target, ItemLabelCache cache)
        {
            int frame = Time.frameCount;
            if (cache.CenterFrame == frame)
                return cache.Center;

            Transform anchor = target.Anchor != null ? target.Anchor : target.Root.transform;
            Quaternion rotation = anchor.rotation;
            Vector3 center = anchor.position;
            if (target.Body != null)
                center += rotation * target.Body.centerOfMass;

            bool continued = cache.CenterFrame >= frame - 2;
            cache.Center = FollowEsp(cache.Follow, center);
            cache.CenterFrame = frame;

            float now = Time.unscaledTime;
            if (now >= cache.NextMeasure &&
                (!cache.Measured || now >= cache.NextMeasure + ItemEspRemeasureInterval ||
                 Quaternion.Angle(rotation, cache.MeasuredRotation) > ItemEspTurnedAngle))
            {
                cache.NextMeasure = now + ItemEspMeasureInterval;
                cache.MeasuredRotation = rotation;
                MeasureItem(target, center, cache);
                if (!cache.Measured)
                    continued = false;
                cache.Measured = true;
            }

            float rate = continued ? ItemEspEaseRate : 1000f;
            cache.OffsetY = EspEase(cache.OffsetY, cache.OffsetTarget, rate);
            cache.RingRadius = EspEase(cache.RingRadius, cache.RingRadiusTarget, rate);
            cache.RingOffset = Vector3.Lerp(cache.RingOffset, cache.RingOffsetTarget,
                1f - Mathf.Exp(-rate * Time.unscaledDeltaTime));
            return cache.Center;
        }

        private Vector3 GetItemLabelWorldPosition(ItemEspTarget target)
        {
            if (target == null || target.Root == null)
                return Vector3.zero;

            ItemLabelCache cache = GetItemLabelCache(target);
            Vector3 center = GetItemLiveCenter(target, cache);
            center.y += cache.OffsetY;
            return center;
        }

        // Label height and ground ring of one object, relative to its centre.
        private static void MeasureItem(ItemEspTarget target, Vector3 center, ItemLabelCache cache)
        {
            cache.OffsetTarget = ComputeItemLabelOffset(target, center);

            Bounds bounds;
            if (TryGetValuableRingBounds(target, center, out bounds))
            {
                // The ring sits on the object's actual support height (floor, shelf, tabletop)
                // and hugs the object itself.
                cache.RingRadiusTarget = Mathf.Clamp(
                    Mathf.Max(bounds.size.x, bounds.size.z) * 0.56f + 0.06f,
                    0.28f, 2.4f);
                cache.RingOffsetTarget = new Vector3(
                    bounds.center.x - center.x,
                    Mathf.Max(bounds.min.y + 0.03f - center.y, -2.5f),
                    bounds.center.z - center.z);
            }
            else
            {
                // No trustworthy renderer bounds: just under the centre.
                cache.RingRadiusTarget = 0.55f;
                cache.RingOffsetTarget = new Vector3(0f, -0.25f, 0f);
            }
        }

        private static float ComputeItemLabelOffset(ItemEspTarget target, Vector3 livePosition)
        {
            float verticalOffset = 0.35f;
            Bounds bounds = default(Bounds);
            bool hasBounds = false;

            Renderer[] renderers = target.Renderers;
            if (renderers != null)
            {
                for (int i = 0; i < renderers.Length; i++)
                {
                    Renderer renderer = renderers[i];
                    if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy)
                        continue;

                    if (!hasBounds)
                    {
                        bounds = renderer.bounds;
                        hasBounds = true;
                    }
                    else
                    {
                        bounds.Encapsulate(renderer.bounds);
                    }
                }
            }

            if (hasBounds)
            {
                float topDelta = bounds.max.y - livePosition.y;
                if (topDelta > 0.10f && topDelta < 10f)
                    verticalOffset = Mathf.Max(0.20f, topDelta + 0.05f);
            }

            return verticalOffset;
        }

        private static string GetMemberString(object instance, Type ownerType, string fieldName)
        {
            object value = GetRawMemberValue(instance, ownerType, fieldName);
            return value as string;
        }

        private static string GetItemDisplayName(GameObject root, ItemAttributes attributes)
        {
            if (attributes != null)
            {
                string value = GetMemberString(attributes, typeof(ItemAttributes), "itemName");
                if (!string.IsNullOrEmpty(value))
                    return CleanItemName(value);

                value = GetMemberString(attributes, typeof(ItemAttributes), "instanceName");
                if (!string.IsNullOrEmpty(value))
                    return CleanItemName(value);

                object itemObj = ReadMemberObject(attributes, "item");
                if (itemObj != null)
                {
                    string itemName = ReadMemberString(itemObj, "itemName");
                    if (!string.IsNullOrEmpty(itemName))
                        return CleanItemName(itemName);
                }
            }

            return root != null ? CleanItemName(root.name) : "ITEM";
        }

        private static float GetItemDisplayValue(ValuableObject valuable, ItemAttributes attributes)
        {
            if (valuable != null)
            {
                FieldInfo f = CollectorGetCachedField(typeof(ValuableObject), "dollarValueCurrent");
                if (f != null)
                {
                    try
                    {
                        object v = f.GetValue(valuable);
                        if (v is float fl) return fl;
                        if (v is int i) return i;
                        if (v is double d) return (float)d;
                    }
                    catch { }
                }
                return 0f;
            }

            if (attributes == null)
                return 0f;

            FieldInfo vf = CollectorGetCachedField(typeof(ItemAttributes), "value");
            if (vf != null)
            {
                try
                {
                    object v = vf.GetValue(attributes);
                    if (v is int i) return i;
                    if (v is float fl) return fl;
                }
                catch { }
            }

            return 0f;
        }

        // Live dollar value for one label. Valuables go through the cached
        // reflection read (boxing); a few reads per second are plenty for a
        // label that shows whole dollars.
        private static float GetItemLiveValue(ItemEspTarget target, ItemLabelCache cache, float now)
        {
            if (target.Valuable == null)
                return target.Value;

            if (now >= cache.ValueReadAt)
            {
                cache.ValueReadAt = now + 0.1f;
                float read = 0f;
                FieldInfo f = CollectorGetCachedField(typeof(ValuableObject), "dollarValueCurrent");
                if (f != null)
                {
                    try
                    {
                        object v = f.GetValue(target.Valuable);
                        if (v is float fl) read = fl;
                        else if (v is int i) read = i;
                        else if (v is double d) read = (float)d;
                    }
                    catch { }
                }
                cache.RawValue = read;
            }

            return cache.RawValue;
        }

        // One label for a pile of items: "<N> items  $total" plus the distance,
        // following the same showName / showValue / showDistance toggles as the
        // per-item labels. The item count is the primary text.
        private string BuildMergedItemLabel(ItemEspCluster cluster, float distance, float now)
        {
            bool showName = espItemShowName;
            bool showValue = espItemShowValue;
            bool showDistance = espItemShowDistance;

            if (!showName && !showValue && !showDistance)
                return null;

            int count = cluster.Members.Count;

            float total = 0f;
            if (showValue)
            {
                List<ItemEspTarget> members = cluster.Members;
                for (int i = 0; i < members.Count; i++)
                {
                    ItemEspTarget member = members[i];
                    if (member == null)
                        continue;

                    total += GetItemLiveValue(member, GetItemLabelCache(member), now);
                }
            }

            int roundedValue = (showValue && total > 0.01f) ? Mathf.RoundToInt(total) : 0;
            int roundedDistance = showDistance ? Mathf.RoundToInt(distance) : 0;
            int flags = (showName ? 1 : 0) | (showValue ? 2 : 0) | (showDistance ? 4 : 0);

            if (cluster.CachedText != null && cluster.CachedFlags == flags &&
                cluster.CachedCount == count && cluster.CachedValue == roundedValue &&
                cluster.CachedDistance == roundedDistance)
                return cluster.CachedText;

            System.Text.StringBuilder sb = itemLabelBuilder;
            sb.Length = 0;
            if (showName)
                sb.Append(count).Append(" items");
            if (roundedValue > 0)
            {
                if (sb.Length > 0) sb.Append("  ");
                sb.Append('$').Append(roundedValue);
            }

            if (sb.Length == 0 && !showDistance)
                return null;

            cluster.CachedText = BuildEspLabelText(sb.ToString(), roundedDistance, showDistance);
            cluster.CachedFlags = flags;
            cluster.CachedCount = count;
            cluster.CachedValue = roundedValue;
            cluster.CachedDistance = roundedDistance;
            return cluster.CachedText;
        }

        private string BuildItemLabel(ItemEspTarget target, float distance)
        {
            if (target == null)
                return null;

            ItemLabelCache cache = GetItemLabelCache(target);
            float value = GetItemLiveValue(target, cache, Time.unscaledTime);

            bool showName = espItemShowName && !string.IsNullOrEmpty(target.Name);
            bool showValue = espItemShowValue && value > 0.01f;
            bool showDistance = espItemShowDistance;

            if (!showName && !showValue && !showDistance)
                return null;

            int roundedValue = showValue ? Mathf.RoundToInt(value) : 0;
            int roundedDistance = showDistance ? Mathf.RoundToInt(distance) : 0;
            int flags = (showName ? 1 : 0) | (showValue ? 2 : 0) | (showDistance ? 4 : 0);

            if (cache.Text != null && cache.Flags == flags &&
                cache.Value == roundedValue && cache.Distance == roundedDistance)
                return cache.Text;

            System.Text.StringBuilder sb = itemLabelBuilder;
            sb.Length = 0;
            if (showName)
                sb.Append(target.Name);
            if (showValue)
            {
                if (sb.Length > 0) sb.Append("  ");
                sb.Append('$').Append(roundedValue);
            }
            // Keep the item title (and optional value) together on the first line.
            // BuildEspLabelText adds the distance as a separate line underneath it.
            cache.Text = BuildEspLabelText(sb.ToString(), roundedDistance, showDistance);
            cache.Flags = flags;
            cache.Value = roundedValue;
            cache.Distance = roundedDistance;
            return cache.Text;
        }

        internal static FieldInfo CollectorGetCachedField(Type type, string name)
        {
            if (type == null || string.IsNullOrEmpty(name))
                return null;

            return FindInstanceFieldInHierarchy(type, name);
        }

        private static FieldInfo FindInstanceFieldInHierarchy(Type type, string fieldName)
        {
            return InsightwareReflectionCache.InstanceFieldDeclaredWalk(type, fieldName);
        }

        private static PlayerTumble GetPlayerTumble(PlayerAvatar player)
        {
            if (player == null)
                return null;

            PlayerTumble tumble = GetMemberValue<PlayerTumble>(player, typeof(PlayerAvatar), "tumble");
            if (tumble != null)
                return tumble;

            try
            {
                return player.GetComponentInChildren<PlayerTumble>(true);
            }
            catch
            {
                return null;
            }
        }

        private static T GetMemberValue<T>(object instance, Type ownerType, string fieldName) where T : class
        {
            if (instance == null || ownerType == null || string.IsNullOrEmpty(fieldName))
                return null;

            try
            {
                FieldInfo field = FindInstanceFieldInHierarchy(ownerType, fieldName);
                if (field == null)
                    return null;
                return field.GetValue(instance) as T;
            }
            catch
            {
                return null;
            }
        }

        private static object GetRawMemberValue(object instance, Type ownerType, string fieldName)
        {
            if (instance == null || ownerType == null || string.IsNullOrEmpty(fieldName))
                return null;

            try
            {
                FieldInfo field = FindInstanceFieldInHierarchy(ownerType, fieldName);
                return field != null ? field.GetValue(instance) : null;
            }
            catch
            {
                return null;
            }
        }

        private static bool GetMemberBool(object instance, Type ownerType, string fieldName)
        {
            object value = GetRawMemberValue(instance, ownerType, fieldName);
            return value is bool b && b;
        }

        private static float GetMemberFloat(object instance, Type ownerType, string fieldName)
        {
            object value = GetRawMemberValue(instance, ownerType, fieldName);
            if (value is float f) return f;
            if (value is double d) return (float)d;
            if (value is int i) return i;
            return 0f;
        }

        private static readonly Dictionary<string, string> cleanItemNameCache =
            new Dictionary<string, string>(128);

        private static string CleanItemName(string value)
        {
            if (string.IsNullOrEmpty(value))
                return CleanItemNameUncached(value);

            string cached;
            if (cleanItemNameCache.TryGetValue(value, out cached))
                return cached;

            string result = CleanItemNameUncached(value);
            if (cleanItemNameCache.Count > 1024)
                cleanItemNameCache.Clear();
            cleanItemNameCache[value] = result;
            return result;
        }

        private static string CleanItemNameUncached(string value)
        {
            if (string.IsNullOrEmpty(value))
                return "Item";

            string name = value.Replace("(Clone)", string.Empty).Trim();
            if (name.StartsWith("Items/", StringComparison.OrdinalIgnoreCase))
                name = name.Substring(6);
            if (name.StartsWith("Item ", StringComparison.OrdinalIgnoreCase))
                name = name.Substring(5);

            return string.IsNullOrEmpty(name) ? "Item" : name;
        }
    }

    // ============================================================
    // ESP WORLD ICONS
    // ============================================================

    // Procedural, resolution-independent marker icons for the world ESP
    // (Truck, Collector). Each icon is a stack of signed-distance-field layers
    // rasterised once with 4x4 supersampling into a mip-mapped 96px texture,
    // so there are no external assets and edges stay crisp at 20-36px.
    // Scene coordinates: 128x128 units, origin bottom-left, Y up.
    internal static class EspWorldIcons
    {
        private const int Size = 128;
        private const int PillWidth = 128;
        private const int PillHeight = 48;
        private const int Samples = 4;
        private const float Units = 128f;
        private const float OutlineRadius = 2.2f;

        private static readonly Color OutlineColor = new Color(0.039f, 0.051f, 0.071f, 0.92f);

        private static Texture2D truck;
        private static Texture2D collector;
        private static Texture2D collectorDone;
        private static Texture2D collectorActive;
        private static Texture2D cosmetic;
        private static Texture2D keycard;
        private static Texture2D skull;
        private static Texture2D pill;
        private static GUIStyle badgeStyle;

        // Small distance badge under each marker icon. Set to false for icon-only markers.
        internal static bool ShowDistanceBadge = true;

        private const float BadgeWidth = 42f;
        private const float BadgeHeight = 16f;

        internal static Texture2D Truck
        {
            get
            {
                if (truck == null)
                    truck = Bake("IW_EspIcon_Truck", BuildTruck(), Size, Size, Units, Units);
                return truck;
            }
        }

        internal static Texture2D Collector
        {
            get
            {
                if (collector == null)
                    collector = Bake("IW_EspIcon_Collector", BuildCollector(), Size, Size, Units, Units);
                return collector;
            }
        }

        // Collector + green badge: extraction completed at this point.
        internal static Texture2D CollectorDone
        {
            get
            {
                if (collectorDone == null)
                    collectorDone = Bake("IW_EspIcon_CollectorDone", BuildCollectorDone(), Size, Size, Units, Units);
                return collectorDone;
            }
        }

        // Collector + amber badge: the point currently being filled.
        internal static Texture2D CollectorActive
        {
            get
            {
                if (collectorActive == null)
                    collectorActive = Bake("IW_EspIcon_CollectorActive", BuildCollectorActive(), Size, Size, Units, Units);
                return collectorActive;
            }
        }

        internal static Texture2D Cosmetic
        {
            get
            {
                if (cosmetic == null)
                    cosmetic = Bake("IW_EspIcon_Cosmetic", BuildCosmetic(), Size, Size, Units, Units);
                return cosmetic;
            }
        }

        // Secret-shop keycard for the hidden door: teal card, gold chip,
        // magnetic stripe and a keyhole cut-out.
        internal static Texture2D Keycard
        {
            get
            {
                if (keycard == null)
                    keycard = Bake("IW_EspIcon_Keycard", BuildKeycard(), Size, Size, Units, Units);
                return keycard;
            }
        }

        // Red-eyed skull used by the dead head marker.
        internal static Texture2D Skull
        {
            get
            {
                if (skull == null)
                    skull = Bake("IW_EspIcon_Skull", BuildSkull(), Size, Size, Units, Units);
                return skull;
            }
        }

        private static Texture2D Pill
        {
            get
            {
                if (pill == null)
                    pill = Bake("IW_EspIcon_Badge", BuildPill(), PillWidth, PillHeight, PillWidth, PillHeight);
                return pill;
            }
        }

        internal static void Release()
        {
            DestroyTexture(ref truck);
            DestroyTexture(ref collector);
            DestroyTexture(ref cosmetic);
            DestroyTexture(ref keycard);
            DestroyTexture(ref skull);
            DestroyTexture(ref pill);
            badgeStyle = null;
        }

        // Draws a world marker: the icon centred on the anchor point and, optionally,
        // a compact distance badge directly beneath it.
        internal static void DrawMarker(Texture2D icon, Vector2 center, float size, float distance)
        {
            if (icon == null)
                return;

            float half = Mathf.Max(size, BadgeWidth) * 0.5f + 1f;
            int parts = EspMask.Split(Rect.MinMaxRect(
                center.x - half, center.y - size * 0.5f - 1f,
                center.x + half, center.y + size * 0.5f + BadgeHeight + 2f));
            for (int i = 0; i < parts; i++)
            {
                EspMask.Enter(i);
                DrawMarkerParts(icon, center, size, distance);
                EspMask.Leave();
            }
        }

        private static string[] badgeTexts = new string[256];

        private static string BadgeText(int meters)
        {
            if (meters < 0 || meters >= 4096)
                return meters + "m";
            if (meters >= badgeTexts.Length)
                Array.Resize(ref badgeTexts, 4096);
            return badgeTexts[meters] ?? (badgeTexts[meters] = meters + "m");
        }

        private static void DrawMarkerParts(Texture2D icon, Vector2 center, float size, float distance)
        {
            Draw(icon, center, size, 0.86f);

            if (!ShowDistanceBadge)
                return;

            Rect badge = new Rect(
                center.x - BadgeWidth * 0.5f,
                center.y + size * 0.5f + 1f,
                BadgeWidth,
                BadgeHeight);

            if (badge.xMax < 0f || badge.yMax < 0f || badge.x > Screen.width || badge.y > Screen.height)
                return;

            Texture2D background = Pill;
            if (background != null)
                GUI.DrawTexture(badge, background, ScaleMode.StretchToFill, true);

            if (badgeStyle == null)
            {
                badgeStyle = new GUIStyle(GUI.skin.label);
                badgeStyle.fontSize = 9;
                badgeStyle.fontStyle = FontStyle.Normal;
                badgeStyle.alignment = TextAnchor.MiddleCenter;
                badgeStyle.wordWrap = false;
                badgeStyle.clipping = TextClipping.Overflow;
                badgeStyle.padding = new RectOffset(0, 0, 0, 1);
                badgeStyle.normal.textColor = new Color(0.86f, 0.90f, 0.93f, 0.92f);
            }

            GUI.Label(badge, BadgeText(Mathf.RoundToInt(distance)), badgeStyle);
        }

        // Draws an icon centred on a screen-space (GUI coordinates) point.
        internal static void Draw(Texture2D icon, Vector2 center, float size, float alpha)
        {
            if (icon == null)
                return;

            Rect rect = new Rect(center.x - size * 0.5f, center.y - size * 0.5f, size, size);
            if (rect.xMax < 0f || rect.yMax < 0f || rect.x > Screen.width || rect.y > Screen.height)
                return;

            Color previous = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, Mathf.Clamp01(alpha) * previous.a);
            GUI.DrawTexture(rect, icon, ScaleMode.ScaleToFit, true);
            GUI.color = previous;
        }

        private static void DestroyTexture(ref Texture2D texture)
        {
            if (texture != null)
            {
                try { UnityEngine.Object.Destroy(texture); }
                catch { }
            }
            texture = null;
        }

        // ------------------------------------------------------------
        // Scene description
        // ------------------------------------------------------------

        private static List<Layer> BuildTruck()
        {
            List<Layer> s = new List<Layer>(64);

            // Ground shadow, chassis and exhaust stack.
            s.Add(RBox(64f, 21f, 56f, 3f, 3f, Hex(0x000000, 0.35f)));
            s.Add(RBox(66f, 41f, 57f, 5f, 2f, Hex(0x2B323D), Hex(0x434C5A), true));
            s.Add(RBox(86.5f, 100f, 1.9f, 11f, 0.8f, Hex(0x6E7888), Hex(0xA3ADBB), true));
            s.Add(RBox(86.5f, 111.5f, 2.6f, 1.3f, 0.6f, Hex(0x4A5362)));

            // Cargo container with ribs, highlight and stripes.
            s.Add(RBox(47f, 72f, 37f, 26f, 4f, Hex(0x3B9AE0), Hex(0x9BDCFF), true));
            for (int i = 1; i <= 5; i++)
                s.Add(RBox(10f + i * 12.33f, 70f, 0.8f, 21f, 0.4f, Hex(0x1F6AA6, 0.55f)));
            s.Add(RBox(47f, 95f, 35f, 1.5f, 0.7f, Hex(0xE6F6FF, 0.9f)));
            s.Add(RBox(47f, 52f, 35f, 2.2f, 1f, Hex(0x1B5F98)));
            s.Add(RBox(47f, 60f, 35f, 1.8f, 0.9f, Hex(0xFFD24A)));

            // Cab with windshield, reflections and door handle.
            s.Add(Poly(new[]
            {
                new Vector2(88f, 47f), new Vector2(88f, 90f), new Vector2(106f, 90f),
                new Vector2(121f, 68f), new Vector2(121f, 47f)
            }, Hex(0xB9C5D4), Hex(0xF4F8FC), true));
            s.Add(Poly(new[]
            {
                new Vector2(92f, 62f), new Vector2(92f, 85f), new Vector2(104f, 85f),
                new Vector2(114f, 66f), new Vector2(114f, 62f)
            }, Hex(0x16324D), Hex(0x5AA0D0)));
            s.Add(Poly(new[]
            {
                new Vector2(95.5f, 63f), new Vector2(99f, 63f), new Vector2(104f, 83f), new Vector2(100.5f, 83f)
            }, Hex(0xFFFFFF, 0.28f)));
            s.Add(Poly(new[]
            {
                new Vector2(101f, 63f), new Vector2(102.8f, 63f), new Vector2(106.5f, 76f), new Vector2(104.7f, 76f)
            }, Hex(0xFFFFFF, 0.18f)));
            s.Add(RBox(98f, 55f, 4f, 1f, 0.5f, Hex(0x667184)));

            // Bumper and headlight with glow.
            s.Add(RBox(121f, 48.5f, 3.6f, 4f, 1.5f, Hex(0x59626F), Hex(0x8A95A5), true));
            s.Add(Disc(120.5f, 57f, 5.5f, Hex(0xFFF1A8, 0.22f)));
            s.Add(Disc(120.3f, 57f, 2.8f, Hex(0xFFD84D), Hex(0xFFF7C9)));

            // Roof beacon.
            s.Add(Disc(98f, 96f, 6.5f, Hex(0xFFB02E, 0.28f)));
            s.Add(RBox(98f, 93.5f, 4f, 2.4f, 1.2f, Hex(0xFF8A00), Hex(0xFFD05A), true));

            // Wheel wells, then tyres, rims, bolts and hubs.
            float[] wheelX = { 26f, 50f, 100f };
            for (int i = 0; i < wheelX.Length; i++)
                s.Add(Disc(wheelX[i], 30f, 15.5f, Hex(0x12161C)));

            for (int i = 0; i < wheelX.Length; i++)
            {
                float wx = wheelX[i];
                s.Add(Disc(wx, 30f, 13f, Hex(0x1D222B), Hex(0x2C333F), true));
                s.Add(Disc(wx, 30f, 8.2f, Hex(0x8791A1), Hex(0xDBE2EC)));
                s.Add(Disc(wx, 30f, 6.2f, Hex(0x4A5362), Hex(0x7D8899)));
                for (int k = 0; k < 5; k++)
                {
                    float a = k * (Mathf.PI * 2f / 5f) + Mathf.PI * 0.5f;
                    s.Add(Disc(wx + Mathf.Cos(a) * 4.3f, 30f + Mathf.Sin(a) * 4.3f, 1f, Hex(0xE9EEF5)));
                }
                s.Add(Disc(wx, 30f, 2.2f, Hex(0x1D222B)));
            }

            return s;
        }

        private static List<Layer> BuildCollector()
        {
            List<Layer> s = new List<Layer>(48);

            // Shadow and base plate with a glowing status ring.
            s.Add(RBox(64f, 15f, 50f, 3f, 3f, Hex(0x000000, 0.35f)));
            s.Add(RBox(64f, 22f, 50f, 7f, 4f, Hex(0x333B48), Hex(0x5C6778), true));
            s.Add(RBox(64f, 24.5f, 44f, 5.5f, 2.5f, Hex(0xFFD24A, 0.20f)));
            s.Add(RBox(64f, 25f, 42f, 2.2f, 1.1f, Hex(0xFFB82E), Hex(0xFFE27A)));

            // Collection tank with a glass window, coin fill level and status lights.
            s.Add(RBox(64f, 48f, 27f, 19f, 5f, Hex(0xA86512), Hex(0xF4B83C), true));
            s.Add(RBox(64f, 46f, 18.5f, 10f, 3f, Hex(0x2A1C08)));
            s.Add(RBox(64f, 43.4f, 16.8f, 6.8f, 2f, Hex(0xF2A91D), Hex(0xFFF0A0)));
            s.Add(Disc(55f, 42.5f, 2.6f, Hex(0xFFCF4A), Hex(0xFFE27A)));
            s.Add(Disc(64f, 44f, 2.6f, Hex(0xFFCF4A), Hex(0xFFE27A)));
            s.Add(Disc(73f, 42.5f, 2.6f, Hex(0xFFCF4A), Hex(0xFFE27A)));
            s.Add(RBox(64f, 53.8f, 16.8f, 0.7f, 0.35f, Hex(0xFFFFFF, 0.28f)));
            s.Add(Disc(46f, 63.5f, 1.8f, Hex(0x45E07A)));
            s.Add(Disc(52f, 63.5f, 1.8f, Hex(0xFFC83A)));
            s.Add(Disc(58f, 63.5f, 1.8f, Hex(0x7A3A3A)));
            s.Add(RBox(82f, 63.5f, 7f, 1.3f, 0.6f, Hex(0x5A3A0A, 0.7f)));

            // Intake funnel with an inner shaft, rim and a down arrow.
            s.Add(Poly(new[]
            {
                new Vector2(20f, 101f), new Vector2(108f, 101f), new Vector2(80f, 67f), new Vector2(48f, 67f)
            }, Hex(0xB97A10), Hex(0xF9CB4B), true));
            s.Add(Poly(new[]
            {
                new Vector2(27f, 99f), new Vector2(101f, 99f), new Vector2(77f, 71f), new Vector2(51f, 71f)
            }, Hex(0x5E3A06), Hex(0x8C5A0C)));
            s.Add(RBox(64f, 101f, 44f, 3f, 1.5f, Hex(0xFFD866), Hex(0xFFF0B0), true));
            s.Add(RBox(64f, 89f, 3f, 7f, 0.8f, Hex(0xFFF3C0)));
            s.Add(Poly(new[]
            {
                new Vector2(54.5f, 83f), new Vector2(73.5f, 83f), new Vector2(64f, 72.5f)
            }, Hex(0xFFF3C0)));

            // Falling coins.
            AddCoin(s, 64f, 114f, 7f);
            AddCoin(s, 42f, 109f, 4.8f);
            AddCoin(s, 86f, 109f, 4.8f);

            return s;
        }

        // The same collector with a green "done" badge (check mark) in the
        // bottom-right - used for completed extraction points.
        private static List<Layer> BuildCollectorDone()
        {
            List<Layer> s = BuildCollector();

            s.Add(Disc(104f, 25f, 17f, Hex(0x1B9E55), Hex(0x93FFB8), true));
            s.Add(Poly(new[]
            {
                new Vector2(96.5f, 24f), new Vector2(101f, 19.5f), new Vector2(103.5f, 22f),
                new Vector2(111.5f, 26.5f), new Vector2(109f, 30f), new Vector2(103f, 24.5f),
                new Vector2(99f, 28f)
            }, Hex(0xF2FFF6), Hex(0xFFFFFF)));

            return s;
        }

        // The same collector with an amber "active" badge (exclamation mark)
        // in the top-right corner - the point that is being filled right now.
        private static List<Layer> BuildCollectorActive()
        {
            List<Layer> s = BuildCollector();

            s.Add(Disc(105f, 103f, 17f, Hex(0xF5A623), Hex(0xFFE27A), true));
            s.Add(RBox(105f, 107.5f, 2.3f, 5f, 2.3f, Hex(0x3A2408)));
            s.Add(Disc(105f, 97f, 2.8f, Hex(0x3A2408)));

            return s;
        }

        // Layers of the skull icon: jaw, cranium, eyes, nose and teeth.
        private static List<Layer> BuildSkull()
        {
            List<Layer> s = new List<Layer>(16);

            s.Add(RBox(64f, 38f, 27f, 20f, 9f, Hex(0xC9C2B4), Hex(0xF3EEE2), true));
            s.Add(Disc(64f, 74f, 44f, Hex(0xD8D1C2), Hex(0xFFFBF0)));
            s.Add(Disc(46f, 68f, 13f, Hex(0x2A0A0A)));
            s.Add(Disc(82f, 68f, 13f, Hex(0x2A0A0A)));
            s.Add(Disc(46f, 68f, 6f, Hex(0xFF3B30), Hex(0xFF8A70)));
            s.Add(Disc(82f, 68f, 6f, Hex(0xFF3B30), Hex(0xFF8A70)));
            s.Add(Poly(new[]
            {
                new Vector2(57f, 46f), new Vector2(71f, 46f), new Vector2(64f, 58f)
            }, Hex(0x3A2020)));
            for (int i = -1; i <= 1; i++)
                s.Add(RBox(64f + i * 12f, 28f, 1.8f, 9f, 0.9f, Hex(0x5A4A40)));

            return s;
        }

        private static List<Layer> BuildCosmetic()
        {
            List<Layer> s = new List<Layer>(40);

            // Shadow and gift-box body with shading, edge highlight and studs.
            s.Add(RBox(64f, 14f, 46f, 3f, 3f, Hex(0x000000, 0.35f)));
            s.Add(RBox(64f, 41f, 38f, 25f, 4f, Hex(0x5A24A3), Hex(0xA468EE), true));
            s.Add(RBox(64f, 24.5f, 35f, 1.8f, 0.9f, Hex(0x2F0F5E, 0.55f)));
            s.Add(RBox(30.5f, 42f, 1.1f, 20f, 0.55f, Hex(0xFFFFFF, 0.22f)));
            s.Add(Disc(44f, 50f, 2.3f, Hex(0xD9B8FF, 0.55f)));
            s.Add(Disc(84f, 50f, 2.3f, Hex(0xD9B8FF, 0.55f)));
            s.Add(Disc(44f, 32f, 2.3f, Hex(0xD9B8FF, 0.55f)));
            s.Add(Disc(84f, 32f, 2.3f, Hex(0xD9B8FF, 0.55f)));

            // Lid with a top highlight.
            s.Add(RBox(64f, 72f, 43f, 9f, 3f, Hex(0x7A3CC8), Hex(0xC994FF), true));
            s.Add(RBox(64f, 79.2f, 39f, 1.2f, 0.6f, Hex(0xFFFFFF, 0.3f)));

            // Gold ribbon over body and lid, with a pink gem.
            s.Add(RBox(64f, 41f, 6.2f, 25f, 1f, Hex(0xF0A81A), Hex(0xFFE27A)));
            s.Add(RBox(64f, 72f, 6.2f, 9f, 0.8f, Hex(0xF0A81A), Hex(0xFFE27A)));
            s.Add(Poly(new[]
            {
                new Vector2(64f, 54f), new Vector2(71f, 46.5f), new Vector2(64f, 39f), new Vector2(57f, 46.5f)
            }, Hex(0xFF4FA8), Hex(0xFFB3E0), true));
            s.Add(Poly(new[]
            {
                new Vector2(64f, 52f), new Vector2(67f, 46.5f), new Vector2(64f, 44f), new Vector2(61f, 46.5f)
            }, Hex(0xFFFFFF, 0.35f)));

            // Bow.
            s.Add(Disc(52.5f, 91f, 8.2f, Hex(0xE39A12), Hex(0xFFD75A), true));
            s.Add(Disc(52.5f, 91f, 4.2f, Hex(0xA86A08, 0.75f), Hex(0xD9971B, 0.75f)));
            s.Add(Disc(75.5f, 91f, 8.2f, Hex(0xE39A12), Hex(0xFFD75A), true));
            s.Add(Disc(75.5f, 91f, 4.2f, Hex(0xA86A08, 0.75f), Hex(0xD9971B, 0.75f)));
            s.Add(RBox(64f, 86.5f, 5f, 4.2f, 2f, Hex(0xF0A81A), Hex(0xFFF0A0), true));

            // Sparkles.
            s.Add(Star(20f, 100f, 10f, 2.8f, Hex(0xFFF3C0), Hex(0xFFFFFF), true));
            s.Add(Star(109f, 103f, 8f, 2.24f, Hex(0xFFF3C0), Hex(0xFFFFFF), true));
            s.Add(Star(113f, 56f, 5.5f, 1.54f, Hex(0xFFF3C0), Hex(0xFFFFFF), true));
            s.Add(Star(15f, 58f, 4.8f, 1.34f, Hex(0xFFF3C0), Hex(0xFFFFFF), true));

            return s;
        }

        // Secret-shop keycard: teal card body with gold chip, magnetic stripe
        // and a keyhole cut-out, drawn for the hidden shop door marker.
        private static List<Layer> BuildKeycard()
        {
            List<Layer> s = new List<Layer>(32);

            // Shadow and card body with edge outline.
            s.Add(RBox(64f, 14f, 46f, 3f, 3f, Hex(0x000000, 0.35f)));
            s.Add(RBox(64f, 56f, 46f, 30f, 6f, Hex(0x0F6E62), Hex(0x3FE0CC), true));

            // Top highlight and bottom shade.
            s.Add(RBox(64f, 82f, 41f, 1.4f, 0.7f, Hex(0xFFFFFF, 0.30f)));
            s.Add(RBox(64f, 30.5f, 41f, 1.6f, 0.8f, Hex(0x083F38, 0.55f)));

            // Magnetic stripe across the top.
            s.Add(RBox(64f, 73f, 46f, 8f, 0f, Hex(0x141A24)));

            // Gold chip with contact lines.
            s.Add(RBox(43f, 50f, 11f, 8.5f, 2f, Hex(0xF2C14E), Hex(0xFFE9A8), true));
            s.Add(RBox(43f, 50f, 11f, 0.7f, 0f, Hex(0xB8860B, 0.85f)));
            s.Add(RBox(43f, 50f, 0.7f, 8.5f, 0f, Hex(0xB8860B, 0.85f)));

            // Keyhole cut-out on the right half: round head, flared stem.
            s.Add(Disc(88f, 54f, 7f, Hex(0x08211E)));
            s.Add(Poly(new[]
            {
                new Vector2(84.5f, 51f), new Vector2(91.5f, 51f),
                new Vector2(94f, 41f), new Vector2(82f, 41f)
            }, Hex(0x08211E)));

            // Sparkle on the top-right corner.
            s.Add(Star(105f, 89f, 7f, 2f, Hex(0xFFF3C0), Hex(0xFFFFFF), true));

            return s;
        }

        // Dark rounded badge with a faint light border (distance read-out background).
        private static List<Layer> BuildPill()
        {
            List<Layer> s = new List<Layer>(2);
            s.Add(RBox(64f, 24f, 63.5f, 23.5f, 23.5f, Hex(0xFFFFFF, 0.30f)));
            s.Add(RBox(64f, 24f, 61.5f, 21.5f, 21.5f, Hex(0x0B0E14, 0.80f)));
            return s;
        }

        private static Layer Star(
            float cx, float cy, float outer, float inner,
            Color bottom, Color? top = null, bool outline = false)
        {
            Vector2[] points = new Vector2[8];
            for (int k = 0; k < 8; k++)
            {
                float angle = k * Mathf.PI * 0.25f + Mathf.PI * 0.5f;
                float radius = (k % 2 == 0) ? outer : inner;
                points[k] = new Vector2(cx + Mathf.Cos(angle) * radius, cy + Mathf.Sin(angle) * radius);
            }
            return Poly(points, bottom, top, outline);
        }

        private static void AddCoin(List<Layer> scene, float cx, float cy, float r)
        {
            scene.Add(Disc(cx, cy, r, Hex(0xF0A81A), Hex(0xFFE066), true));
            scene.Add(Disc(cx, cy, r * 0.68f, Hex(0xD98F0B), Hex(0xFFCC33)));
            scene.Add(RBox(cx, cy, r * 0.13f, r * 0.38f, r * 0.06f, Hex(0xFFF3C0, 0.95f)));
        }

        // ------------------------------------------------------------
        // Rasteriser
        // ------------------------------------------------------------

        private sealed class Layer
        {
            internal Func<float, float, float> Distance;   // signed distance, <= 0 is inside
            internal float MinX, MinY, MaxX, MaxY;         // cheap rejection bounds
            internal Color Bottom;                         // colour at MinY
            internal Color Top;                            // colour at MaxY (vertical gradient)
            internal bool Outline;                         // adds a dark outline around the layer
        }

        private static Color Hex(int rgb, float alpha = 1f)
        {
            return new Color(
                ((rgb >> 16) & 0xFF) / 255f,
                ((rgb >> 8) & 0xFF) / 255f,
                (rgb & 0xFF) / 255f,
                alpha);
        }

        private static Layer RBox(
            float cx, float cy, float hx, float hy, float r,
            Color bottom, Color? top = null, bool outline = false)
        {
            float innerX = hx - r;
            float innerY = hy - r;

            return new Layer
            {
                Distance = (x, y) =>
                {
                    float qx = Mathf.Abs(x - cx) - innerX;
                    float qy = Mathf.Abs(y - cy) - innerY;
                    float ox = Mathf.Max(qx, 0f);
                    float oy = Mathf.Max(qy, 0f);
                    return Mathf.Sqrt(ox * ox + oy * oy) + Mathf.Min(Mathf.Max(qx, qy), 0f) - r;
                },
                MinX = cx - hx,
                MinY = cy - hy,
                MaxX = cx + hx,
                MaxY = cy + hy,
                Bottom = bottom,
                Top = top ?? bottom,
                Outline = outline
            };
        }

        private static Layer Disc(
            float cx, float cy, float r,
            Color bottom, Color? top = null, bool outline = false)
        {
            return new Layer
            {
                Distance = (x, y) =>
                {
                    float dx = x - cx;
                    float dy = y - cy;
                    return Mathf.Sqrt(dx * dx + dy * dy) - r;
                },
                MinX = cx - r,
                MinY = cy - r,
                MaxX = cx + r,
                MaxY = cy + r,
                Bottom = bottom,
                Top = top ?? bottom,
                Outline = outline
            };
        }

        private static Layer Poly(
            Vector2[] points,
            Color bottom, Color? top = null, bool outline = false)
        {
            float minX = float.MaxValue, minY = float.MaxValue;
            float maxX = float.MinValue, maxY = float.MinValue;
            for (int i = 0; i < points.Length; i++)
            {
                minX = Mathf.Min(minX, points[i].x);
                minY = Mathf.Min(minY, points[i].y);
                maxX = Mathf.Max(maxX, points[i].x);
                maxY = Mathf.Max(maxY, points[i].y);
            }

            return new Layer
            {
                Distance = (x, y) =>
                {
                    float best = float.MaxValue;
                    bool inside = false;

                    for (int i = 0, j = points.Length - 1; i < points.Length; j = i++)
                    {
                        Vector2 a = points[j];
                        Vector2 b = points[i];
                        float ex = b.x - a.x;
                        float ey = b.y - a.y;
                        float lengthSq = ex * ex + ey * ey;
                        float t = lengthSq > 1e-8f
                            ? Mathf.Clamp01(((x - a.x) * ex + (y - a.y) * ey) / lengthSq)
                            : 0f;
                        float px = a.x + t * ex - x;
                        float py = a.y + t * ey - y;
                        best = Mathf.Min(best, Mathf.Sqrt(px * px + py * py));

                        if ((a.y > y) != (b.y > y) &&
                            x < ex * (y - a.y) / (b.y - a.y) + a.x)
                        {
                            inside = !inside;
                        }
                    }

                    return inside ? -best : best;
                },
                MinX = minX,
                MinY = minY,
                MaxX = maxX,
                MaxY = maxY,
                Bottom = bottom,
                Top = top ?? bottom,
                Outline = outline
            };
        }

        private static Layer Expand(Layer source, float radius)
        {
            Func<float, float, float> distance = source.Distance;
            return new Layer
            {
                Distance = (x, y) => distance(x, y) - radius,
                MinX = source.MinX - radius,
                MinY = source.MinY - radius,
                MaxX = source.MaxX + radius,
                MaxY = source.MaxY + radius,
                Bottom = OutlineColor,
                Top = OutlineColor,
                Outline = false
            };
        }

        private static Texture2D Bake(string textureName, List<Layer> scene, int width, int height, float unitsW, float unitsH)
        {
            // Outlines of every flagged layer go underneath all fills so that
            // overlapping parts merge into one clean silhouette.
            List<Layer> stack = new List<Layer>(scene.Count * 2);
            for (int i = 0; i < scene.Count; i++)
            {
                if (scene[i].Outline)
                    stack.Add(Expand(scene[i], OutlineRadius));
            }
            stack.AddRange(scene);

            Color[] pixels = new Color[width * height];
            float sampleWeight = 1f / (Samples * Samples);

            for (int py = 0; py < height; py++)
            {
                for (int px = 0; px < width; px++)
                {
                    float sumR = 0f, sumG = 0f, sumB = 0f, sumA = 0f;

                    for (int sy = 0; sy < Samples; sy++)
                    {
                        float y = (py + (sy + 0.5f) / Samples) / height * unitsH;

                        for (int sx = 0; sx < Samples; sx++)
                        {
                            float x = (px + (sx + 0.5f) / Samples) / width * unitsW;
                            float r = 0f, g = 0f, b = 0f, a = 0f;

                            for (int li = 0; li < stack.Count; li++)
                            {
                                Layer layer = stack[li];

                                if (x < layer.MinX || x > layer.MaxX ||
                                    y < layer.MinY || y > layer.MaxY)
                                    continue;

                                if (layer.Distance(x, y) > 0f)
                                    continue;

                                float t = Mathf.Clamp01(
                                    (y - layer.MinY) / Mathf.Max(layer.MaxY - layer.MinY, 0.0001f));
                                float la = layer.Bottom.a;
                                float keep = 1f - la;

                                r = Mathf.Lerp(layer.Bottom.r, layer.Top.r, t) * la + r * keep;
                                g = Mathf.Lerp(layer.Bottom.g, layer.Top.g, t) * la + g * keep;
                                b = Mathf.Lerp(layer.Bottom.b, layer.Top.b, t) * la + b * keep;
                                a = la + a * keep;
                            }

                            sumR += r;
                            sumG += g;
                            sumB += b;
                            sumA += a;
                        }
                    }

                    float alpha = sumA * sampleWeight;
                    pixels[py * width + px] = alpha > 0.00001f
                        ? new Color(
                            sumR * sampleWeight / alpha,
                            sumG * sampleWeight / alpha,
                            sumB * sampleWeight / alpha,
                            alpha)
                        : new Color(0f, 0f, 0f, 0f);
                }
            }

            Texture2D texture = new Texture2D(width, height, TextureFormat.RGBA32, true);
            texture.name = textureName;
            texture.hideFlags = HideFlags.HideAndDontSave;
            texture.wrapMode = TextureWrapMode.Clamp;
            texture.filterMode = FilterMode.Trilinear;
            texture.anisoLevel = 4;
            texture.SetPixels(pixels);
            texture.Apply(true, true);
            return texture;
        }
    }

    // ============================================================
    // HARMONY PATCHES
    // ============================================================

    // Reflection lookups (GetField / GetMethods + hierarchy walk) used to run again on every
    // call, including per-frame ESP and feature code. Results, including "not found", are
    // cached per (type, name). Lookup rules are identical to the original helpers.
    internal static class InsightwareReflectionCache
    {
        private struct Key : IEquatable<Key>
        {
            public readonly Type Type;
            public readonly string Name;
            public readonly int Extra;

            public Key(Type type, string name, int extra)
            {
                Type = type;
                Name = name;
                Extra = extra;
            }

            public bool Equals(Key other)
            {
                return Type == other.Type && Extra == other.Extra &&
                       string.Equals(Name, other.Name, StringComparison.Ordinal);
            }

            public override bool Equals(object obj)
            {
                return obj is Key && Equals((Key)obj);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = Type != null ? Type.GetHashCode() : 0;
                    hash = hash * 397 ^ (Name != null ? Name.GetHashCode() : 0);
                    return hash * 397 ^ Extra;
                }
            }
        }

        private static readonly Dictionary<Key, FieldInfo> instanceFields = new Dictionary<Key, FieldInfo>(128);
        private static readonly Dictionary<Key, FieldInfo> anyFields = new Dictionary<Key, FieldInfo>(64);
        private static readonly Dictionary<Key, MemberInfo> members = new Dictionary<Key, MemberInfo>(128);
        private static readonly Dictionary<Key, MethodInfo> declaredMethods = new Dictionary<Key, MethodInfo>(64);
        private static readonly Dictionary<Key, MethodInfo> allMethods = new Dictionary<Key, MethodInfo>(64);

        // Instance field, searched type by type (DeclaredOnly) up the base chain.
        internal static FieldInfo InstanceFieldDeclaredWalk(Type type, string fieldName)
        {
            if (type == null)
                return null;

            Key key = new Key(type, fieldName, 0);
            FieldInfo cached;
            if (instanceFields.TryGetValue(key, out cached))
                return cached;

            FieldInfo result = null;
            Type current = type;
            while (current != null)
            {
                try
                {
                    FieldInfo field = current.GetField(
                        fieldName,
                        BindingFlags.Instance | BindingFlags.Public |
                        BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                    if (field != null)
                    {
                        result = field;
                        break;
                    }
                }
                catch { }

                current = current.BaseType;
            }

            instanceFields[key] = result;
            return result;
        }

        // Instance or static field, searched type by type (DeclaredOnly) up the base chain.
        internal static FieldInfo AnyFieldDeclaredWalk(Type type, string fieldName)
        {
            if (type == null)
                return null;

            Key key = new Key(type, fieldName, 0);
            FieldInfo cached;
            if (anyFields.TryGetValue(key, out cached))
                return cached;

            FieldInfo result = null;
            Type current = type;
            while (current != null)
            {
                try
                {
                    FieldInfo field = current.GetField(fieldName,
                        BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public |
                        BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                    if (field != null)
                    {
                        result = field;
                        break;
                    }
                }
                catch { }

                current = current.BaseType;
            }

            anyFields[key] = result;
            return result;
        }

        // Field first, then a non-indexer property, level by level up the base chain.
        internal static MemberInfo MemberDeclaredWalk(Type type, string memberName)
        {
            if (type == null)
                return null;

            Key key = new Key(type, memberName, 0);
            MemberInfo cached;
            if (members.TryGetValue(key, out cached))
                return cached;

            MemberInfo result = null;
            Type current = type;
            while (current != null && result == null)
            {
                try
                {
                    FieldInfo field = current.GetField(memberName,
                        BindingFlags.Instance | BindingFlags.Public |
                        BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                    if (field != null)
                    {
                        result = field;
                        break;
                    }

                    PropertyInfo property = current.GetProperty(memberName,
                        BindingFlags.Instance | BindingFlags.Public |
                        BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                    if (property != null && property.GetIndexParameters().Length == 0)
                    {
                        result = property;
                        break;
                    }
                }
                catch { }

                current = current.BaseType;
            }

            members[key] = result;
            return result;
        }

        // Method by name (and optional parameter count), DeclaredOnly, up the base chain.
        internal static MethodInfo MethodDeclaredWalk(Type type, string methodName, int parameterCount)
        {
            if (type == null)
                return null;

            Key key = new Key(type, methodName, parameterCount);
            MethodInfo cached;
            if (declaredMethods.TryGetValue(key, out cached))
                return cached;

            MethodInfo result = null;
            Type current = type;
            while (current != null && result == null)
            {
                MethodInfo[] methods = current.GetMethods(
                    BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public |
                    BindingFlags.NonPublic | BindingFlags.DeclaredOnly);

                for (int i = 0; i < methods.Length; i++)
                {
                    MethodInfo method = methods[i];
                    if (method.Name != methodName)
                        continue;
                    if (parameterCount >= 0 && method.GetParameters().Length != parameterCount)
                        continue;

                    result = method;
                    break;
                }

                current = current.BaseType;
            }

            declaredMethods[key] = result;
            return result;
        }

        // Method by name (and optional parameter count), including inherited members.
        internal static MethodInfo MethodAll(Type type, string methodName, int parameterCount)
        {
            if (type == null)
                return null;

            Key key = new Key(type, methodName, parameterCount);
            MethodInfo cached;
            if (allMethods.TryGetValue(key, out cached))
                return cached;

            MethodInfo result = null;
            MethodInfo[] methods = type.GetMethods(
                BindingFlags.Instance | BindingFlags.Static |
                BindingFlags.Public | BindingFlags.NonPublic);

            for (int i = 0; i < methods.Length; i++)
            {
                MethodInfo method = methods[i];
                if (method.Name != methodName)
                    continue;
                if (parameterCount >= 0 && method.GetParameters().Length != parameterCount)
                    continue;

                result = method;
                break;
            }

            allMethods[key] = result;
            return result;
        }
    }

    internal static class InsightwarePatchUtil
    {
        internal static MethodInfo FindMethod(Type type, string methodName, int parameterCount = -1)
        {
            return InsightwareReflectionCache.MethodAll(type, methodName, parameterCount);
        }

        internal static Type FindType(string typeName)
        {
            if (string.IsNullOrEmpty(typeName))
                return null;

            // Direct lookup by full name
            Type direct = Type.GetType(typeName, false);
            if (direct != null)
                return direct;

            // Iterate through all loaded assemblies
            Assembly[] assemblies = AppDomain.CurrentDomain.GetAssemblies();
            for (int i = 0; i < assemblies.Length; i++)
            {
                Assembly asm = assemblies[i];
                if (asm == null || asm.IsDynamic)
                    continue;

                try
                {
                    Type t = asm.GetType(typeName, false);
                    if (t != null)
                        return t;
                }
                catch { }
            }

            return null;
        }
        internal static FieldInfo FindField(Type type, string fieldName)
        {
            return InsightwareReflectionCache.AnyFieldDeclaredWalk(type, fieldName);
        }

        internal static object GetField(object instance, Type type, string fieldName)
        {
            FieldInfo field = FindField(type, fieldName);
            try { return field != null ? field.GetValue(instance) : null; }
            catch { return null; }
        }

        internal static T GetFieldValue<T>(object instance, Type type, string fieldName) where T : class
        {
            return GetField(instance, type, fieldName) as T;
        }

        internal static bool GetBoolField(object instance, Type type, string fieldName)
        {
            object value = GetField(instance, type, fieldName);
            return value is bool b && b;
        }

        // Field OR property, walked up the hierarchy; null when missing. For
        // game members that may be implemented either way (e.g. the player's
        // "tumble" object).
        internal static object GetMemberValue(object instance, Type type, string memberName)
        {
            if (instance == null)
                return null;

            MemberInfo member = InsightwareReflectionCache.MemberDeclaredWalk(type, memberName);
            if (member == null)
                return null;

            try
            {
                FieldInfo field = member as FieldInfo;
                if (field != null)
                    return field.GetValue(instance);

                return ((PropertyInfo)member).GetValue(instance, null);
            }
            catch { return null; }
        }

        internal static bool GetBoolMember(object instance, Type type, string memberName)
        {
            object value = GetMemberValue(instance, type, memberName);
            return value is bool b && b;
        }

        internal static void SetMemberValue(object instance, Type type, string memberName, object value)
        {
            if (instance == null)
                return;

            MemberInfo member = InsightwareReflectionCache.MemberDeclaredWalk(type, memberName);
            if (member == null)
                return;

            try
            {
                FieldInfo field = member as FieldInfo;
                if (field != null)
                {
                    field.SetValue(instance, value);
                    return;
                }

                PropertyInfo property = member as PropertyInfo;
                if (property != null && property.CanWrite)
                    property.SetValue(instance, value, null);
            }
            catch { }
        }

        internal static int GetIntField(object instance, Type type, string fieldName)
        {
            object value = GetField(instance, type, fieldName);
            return value is int i ? i : 0;
        }

        internal static void SetField(object instance, Type type, string fieldName, object value)
        {
            FieldInfo field = FindField(type, fieldName);
            if (field == null || instance == null)
                return;
            try { field.SetValue(instance, value); }
            catch { }
        }

        internal static MainController Controller
        {
            get { return MainController.Instance; }
        }
    }

    [HarmonyPatch]
    internal static class IW_PhysicsRaycastPatch
    {
        static MethodBase TargetMethod()
        {
            return typeof(Physics).GetMethod(
                "Raycast",
                BindingFlags.Static | BindingFlags.Public,
                null,
                new Type[]
                {
                    typeof(Vector3),
                    typeof(Vector3),
                    typeof(RaycastHit).MakeByRefType(),
                    typeof(float),
                    typeof(int),
                    typeof(QueryTriggerInteraction)
                },
                null);
        }

        static bool Prefix(ref float __3)
        {
            MainController controller = InsightwarePatchUtil.Controller;
            if (controller != null && controller.UnlimitedGrabDistanceEnabled)
                __3 = 999999f;
            return true;
        }
    }

    // Cosmetic box quota bypass. Vanilla CosmeticWorldObject.ExtractRPC silently
    // drops extracted boxes once the level's expected amount is exceeded
    // ("Attempted to extract more cosmetic boxes than expected. This will not
    // work in release versions!" anti-exploit guard). This prefix replays the
    // method's accept path unconditionally — the exact code a debug build
    // reaches past the LogError — so every box in the extraction is accepted,
    // counted and unlocks its cosmetic.
    [HarmonyPatch]
    internal static class IW_CosmeticBoxExtractQuotaPatch
    {
        static bool Prepare()
        {
            // Skipped (never crashes) if a game update renames the method.
            return InsightwarePatchUtil.FindMethod(typeof(CosmeticWorldObject), "ExtractRPC", 1) != null;
        }

        static MethodBase TargetMethod() =>
            InsightwarePatchUtil.FindMethod(typeof(CosmeticWorldObject), "ExtractRPC", 1);

        static bool Prefix(CosmeticWorldObject __instance, PhotonMessageInfo _info)
        {
            // Toggle off: vanilla behaviour with the original quota limit.
            MainController controller = InsightwarePatchUtil.Controller;
            if (controller == null || !controller.UnlimitedCosmeticBoxesEnabled)
                return true;

            // Same early-outs as vanilla. "inExtraction" is internal in the game
            // assembly, so it is read through the reflection helper.
            if (!SemiFunc.MasterOnlyRPC(_info))
                return false;

            if (!InsightwarePatchUtil.GetBoolField(
                    __instance, typeof(CosmeticWorldObject), "inExtraction"))
                return false;

            // Accept path. Vanilla reaches this only while under the quota.
            CosmeticWorldObjectUI.instance.Add(__instance.rarity);
            RoundDirector.instance.CosmeticWorldObjectExtracted(__instance.rarity);
            return false;
        }
    }

    [HarmonyPatch]
    internal static class IW_PlayerHealthHurtPatch
    {
        static MethodBase TargetMethod() => InsightwarePatchUtil.FindMethod(typeof(PlayerHealth), "Hurt", 4);

        static bool Prefix(PlayerHealth __instance)
        {
            MainController controller = InsightwarePatchUtil.Controller;
            return controller == null || !controller.InvincibleEnabled || !controller.IsLocalHealth(__instance);
        }
    }

    [HarmonyPatch]
    internal static class IW_PlayerDeathPatch
    {
        static MethodBase TargetMethod() => InsightwarePatchUtil.FindMethod(typeof(PlayerAvatar), "PlayerDeath", 1);

        static bool Prefix(PlayerAvatar __instance)
        {
            MainController controller = InsightwarePatchUtil.Controller;
            if (controller == null)
                return true;

            bool local = controller.IsLocalPlayer(__instance);
            bool deathAllowed = !controller.InvincibleEnabled || !local;

            // Session Plaque "Deaths": count the local player's real deaths
            // (a death prevented by Immortality is not a death).
            if (local && deathAllowed)
                controller.NotifyLocalPlayerDeath();

            return deathAllowed;
        }
    }

    [HarmonyPatch]
    internal static class IW_PlayerTumbleBreakImpactPatch
    {
        private static FieldInfo _impactHurtTimerField;

        static MethodBase TargetMethod() => InsightwarePatchUtil.FindMethod(typeof(PlayerTumble), "BreakImpact", 0);

        static bool Prefix(PlayerTumble __instance)
        {
            MainController controller = InsightwarePatchUtil.Controller;
            if (controller == null || !controller.NoFallDamageEnabled || __instance == null)
                return true;

            PlayerAvatar avatar = __instance.playerAvatar;
            if (avatar == null || !controller.IsLocalPlayer(avatar))
                return true;

            try
            {
                if (_impactHurtTimerField == null)
                {
                    _impactHurtTimerField = typeof(PlayerTumble).GetField(
                        "impactHurtTimer",
                        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                }

                if (_impactHurtTimerField != null &&
                    _impactHurtTimerField.FieldType == typeof(float))
                {
                    _impactHurtTimerField.SetValue(__instance, 0f);
                }
            }
            catch { }

            return false;
        }
    }

    // No Aggro. The old version hooked only Enemy.SetChaseTarget(1 arg): if that method does not
    // exist (or enemies pick their target through other paths) nothing happens, and nothing is logged.
    // This version patches every overload of every candidate "notice / chase / investigate"
    // entry point it can find, and writes to the Unity log what it found and what it skipped.
    // Only void methods are patched (skipping a bool/value-returning method needs a __result).
    [HarmonyPatch]
    internal static class IW_EnemyNoAggroPatch
    {
        // { type name, method name }. Verify/extend against Assembly-CSharp (dnSpy);
        // the Unity log lists the real candidates on first run (see DumpCandidates).
        private static readonly string[][] Candidates =
        {
            new[] { "Enemy",       "SetChaseTarget" },
            new[] { "EnemyVision", "VisionTrigger" },
            new[] { "SemiFunc",    "EnemyInvestigate" },
            new[] { "Enemy",       "SetChaseTimer" },
            new[] { "SemiFunc",    "PlayerCausingRuckus" },
            new[] { "SemiFunc",    "PlayerCausingRuckusHost" },
        };

        private static readonly string[] DumpKeywords =
            { "Target", "Chase", "Vision", "Investigate", "Aggro", "Hear", "Alert", "Notice", "Player" };

        private static bool _logged;

        static IEnumerable<MethodBase> TargetMethods()
        {
            List<MethodBase> result = new List<MethodBase>();
            System.Text.StringBuilder log = new System.Text.StringBuilder("[NoAggro] hook report:\n");

            for (int i = 0; i < Candidates.Length; i++)
            {
                string typeName = Candidates[i][0];
                string methodName = Candidates[i][1];
                Type type = InsightwarePatchUtil.FindType(typeName);
                if (type == null)
                {
                    log.Append("  ").Append(typeName).Append(": TYPE NOT FOUND\n");
                    continue;
                }

                int found = 0;
                MethodInfo[] methods = type.GetMethods(
                    BindingFlags.Instance | BindingFlags.Static |
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                for (int m = 0; m < methods.Length; m++)
                {
                    MethodInfo method = methods[m];
                    if (method.Name != methodName || method.IsAbstract || method.ContainsGenericParameters)
                        continue;

                    if (method.ReturnType != typeof(void))
                    {
                        log.Append("  ").Append(typeName).Append('.').Append(methodName)
                           .Append(": SKIPPED (returns ").Append(method.ReturnType.Name).Append(")\n");
                        continue;
                    }

                    result.Add(method);
                    found++;
                    log.Append("  ").Append(typeName).Append('.').Append(methodName)
                       .Append(": patched (").Append(method.GetParameters().Length).Append(" params)\n");
                }

                if (found == 0)
                    log.Append("  ").Append(typeName).Append('.').Append(methodName).Append(": METHOD NOT FOUND\n");
            }

            if (!_logged)
            {
                _logged = true;
                try { DumpCandidates(log); } catch { }
                UnityEngine.Debug.Log(log.ToString());
            }

            return result;
        }

        // Lists methods of the enemy AI types whose names look relevant, so the right
        // entry points can be added to Candidates without opening dnSpy.
        private static void DumpCandidates(System.Text.StringBuilder log)
        {
            string[] typeNames = { "Enemy", "EnemyVision", "EnemyParent", "SemiFunc" };
            log.Append("[NoAggro] candidate methods in game types:\n");
            for (int t = 0; t < typeNames.Length; t++)
            {
                Type type = InsightwarePatchUtil.FindType(typeNames[t]);
                if (type == null)
                    continue;

                MethodInfo[] methods = type.GetMethods(
                    BindingFlags.Instance | BindingFlags.Static |
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                for (int m = 0; m < methods.Length; m++)
                {
                    string name = methods[m].Name;
                    bool match = false;
                    for (int k = 0; k < DumpKeywords.Length && !match; k++)
                        match = name.IndexOf(DumpKeywords[k], StringComparison.OrdinalIgnoreCase) >= 0;
                    if (!match)
                        continue;

                    ParameterInfo[] ps = methods[m].GetParameters();
                    log.Append("  ").Append(type.Name).Append('.').Append(name).Append('(');
                    for (int p = 0; p < ps.Length; p++)
                    {
                        if (p > 0) log.Append(", ");
                        log.Append(ps[p].ParameterType.Name).Append(' ').Append(ps[p].Name);
                    }
                    log.Append(") : ").Append(methods[m].ReturnType.Name).Append('\n');
                }
            }
        }

        static bool Prefix()
        {
            MainController controller = InsightwarePatchUtil.Controller;
            if (controller == null || !controller.EnemyNoAggroEnabled || !controller.HostOrSoloCached)
                return true;

            return false;
        }
    }

    [HarmonyPatch]
    internal static class IW_PlayerControllerFixedUpdatePatch
    {
        private struct State
        {
            public bool Active;
            public float EnergyCurrent;
            public float MoveSpeed;
            public float SprintSpeed;
            public float CrouchSpeed;
            public float JumpForce;
            public float CustomGravity;
        }

        static MethodBase TargetMethod() => InsightwarePatchUtil.FindMethod(typeof(PlayerController), "FixedUpdate", 0);

        static void Prefix(PlayerController __instance, out State __state)
        {
            __state = default(State);
            MainController controller = InsightwarePatchUtil.Controller;
            if (controller == null || !controller.IsLocalPlayerController(__instance))
                return;

            bool active = controller.InfiniteStaminaEnabled ||
                          Mathf.Abs(controller.WalkSpeedMultiplier - 1f) > 0.001f ||
                          Mathf.Abs(controller.CrouchSpeedMultiplier - 1f) > 0.001f ||
                          Mathf.Abs(controller.SprintSpeedMultiplier - 1f) > 0.001f ||
                          Mathf.Abs(controller.JumpForceMultiplier - 1f) > 0.001f ||
                          Mathf.Abs(controller.GravityMultiplier - 1f) > 0.001f;
            if (!active)
                return;

            __state.Active = true;
            __state.EnergyCurrent = __instance.EnergyCurrent;
            __state.MoveSpeed = __instance.MoveSpeed;
            __state.SprintSpeed = __instance.SprintSpeed;
            __state.CrouchSpeed = __instance.CrouchSpeed;
            __state.JumpForce = __instance.JumpForce;
            __state.CustomGravity = __instance.CustomGravity;

            if (controller.InfiniteStaminaEnabled)
                __instance.EnergyCurrent = __instance.EnergyStart;

            __instance.MoveSpeed *= controller.WalkSpeedMultiplier;
            __instance.CrouchSpeed *= controller.CrouchSpeedMultiplier;
            __instance.SprintSpeed *= controller.SprintSpeedMultiplier;

            if (Mathf.Abs(controller.JumpForceMultiplier - 1f) > 0.001f)
                __instance.JumpForce *= controller.JumpForceMultiplier;

            if (Mathf.Abs(controller.GravityMultiplier - 1f) > 0.001f)
                __instance.CustomGravity *= controller.GravityMultiplier;
        }

        static void Postfix(PlayerController __instance, State __state)
        {
            if (!__state.Active)
                return;

            __instance.EnergyCurrent = __state.EnergyCurrent;
            __instance.MoveSpeed = __state.MoveSpeed;
            __instance.SprintSpeed = __state.SprintSpeed;
            __instance.CrouchSpeed = __state.CrouchSpeed;
            __instance.JumpForce = __state.JumpForce;
            __instance.CustomGravity = __state.CustomGravity;
        }
    }

    [HarmonyPatch]
    internal static class IW_PlayerControllerUpdatePatch
    {
        private struct State
        {
            public bool Active;
            public int JumpExtra;
        }

        static MethodBase TargetMethod() => InsightwarePatchUtil.FindMethod(typeof(PlayerController), "Update", 0);

        static void Prefix(PlayerController __instance, out State __state)
        {
            __state = default(State);
            MainController controller = InsightwarePatchUtil.Controller;
            if (controller == null || !controller.InfiniteJumpsEnabled || !controller.IsLocalPlayerController(__instance))
                return;

            __state.Active = true;
            __state.JumpExtra = InsightwarePatchUtil.GetIntField(__instance, typeof(PlayerController), "JumpExtra");
            InsightwarePatchUtil.SetField(__instance, typeof(PlayerController), "JumpExtra", 9999);
        }

        static void Postfix(PlayerController __instance, State __state)
        {
            if (__state.Active)
                InsightwarePatchUtil.SetField(__instance, typeof(PlayerController), "JumpExtra", __state.JumpExtra);
        }
    }

    [HarmonyPatch]
    internal static class IW_PlayerTumblePatch
    {
        static MethodBase TargetMethod() => InsightwarePatchUtil.FindMethod(typeof(PlayerTumble), "TumbleRequest", 2);

        static bool Prefix(PlayerTumble __instance, object[] __args)
        {
            MainController controller = InsightwarePatchUtil.Controller;
            if (controller == null || __instance == null)
                return true;

            PlayerAvatar avatar = __instance.playerAvatar;
            if (!controller.IsLocalPlayer(avatar))
                return true;

            bool tumbling = __args != null && __args.Length > 0 && __args[0] is bool && (bool)__args[0];
            bool playerInput = __args != null && __args.Length > 1 && __args[1] is bool && (bool)__args[1];

            // Remembered so Anti-Knockback leaves the player's own tumble moves alone.
            if (tumbling)
                IW_AntiKnockbackPatch.PlayerStartedTumble =
                    playerInput || Input.GetKey(ModeKeys.ManualTumbleKey);

            // Getting up is always allowed, and so is a tumble the player asked for.
            if (!tumbling || playerInput || Input.GetKey(ModeKeys.ManualTumbleKey))
                return true;

            if (!controller.NoTumbleEnabled && !controller.AntiKnockbackEnabled)
                return true;

            return false;
        }
    }

    // Anti-Knockback: ignore pushes from monsters, explosions and traps on the local player.
    [HarmonyPatch]
    internal static class IW_AntiKnockbackPatch
    {
        internal static bool PlayerStartedTumble;

        static bool Prepare() => TargetMethods().GetEnumerator().MoveNext();

        static IEnumerable<MethodBase> TargetMethods()
        {
            MethodBase[] methods =
            {
                InsightwarePatchUtil.FindMethod(typeof(PlayerController), "ForceImpulse", 1),
                InsightwarePatchUtil.FindMethod(typeof(PlayerAvatar), "ForceImpulse", 1),
                InsightwarePatchUtil.FindMethod(typeof(PlayerAvatar), "ForceImpulseRPC", -1),
                InsightwarePatchUtil.FindMethod(typeof(PlayerTumble), "TumbleForce", 1),
                InsightwarePatchUtil.FindMethod(typeof(PlayerTumble), "TumbleTorque", 1)
            };

            for (int i = 0; i < methods.Length; i++)
                if (methods[i] != null)
                    yield return methods[i];
        }

        static bool Prefix(object __instance)
        {
            MainController controller = InsightwarePatchUtil.Controller;
            if (controller == null || !controller.AntiKnockbackEnabled)
                return true;

            PlayerController body = __instance as PlayerController;
            if (body != null)
                return !controller.IsLocalPlayerController(body);

            PlayerAvatar avatar = __instance as PlayerAvatar;
            if (avatar != null)
                return !controller.IsLocalPlayer(avatar);

            PlayerTumble tumble = __instance as PlayerTumble;
            if (tumble == null || !controller.IsLocalPlayer(tumble.playerAvatar))
                return true;

            // Forces during the player's own tumble (launch, wings) keep working.
            return PlayerStartedTumble &&
                   InsightwarePatchUtil.GetBoolField(tumble.playerAvatar, typeof(PlayerAvatar), "isTumbling");
        }
    }

    internal static class ModeKeys
    {
        internal const KeyCode ManualTumbleKey = KeyCode.G;
    }

    [HarmonyPatch]
    internal static class IW_PhysGrabLogicPatch
    {
        static MethodBase TargetMethod() => InsightwarePatchUtil.FindMethod(typeof(PhysGrabber), "PhysGrabLogic", 0);

        static void Prefix(PhysGrabber __instance, out float __state)
        {
            __state = 0f;
            MainController controller = InsightwarePatchUtil.Controller;
            if (controller == null || !controller.UnlimitedGrabDistanceEnabled ||
                controller.LocalPlayer == null || controller.LocalPlayer.physGrabber != __instance)
                return;

            __state = __instance.grabRange;
            __instance.grabRange = 999999f;
        }

        static void Postfix(PhysGrabber __instance, float __state)
        {
            if (__state > 0f)
                __instance.grabRange = __state;
        }
    }

    [HarmonyPatch]
    internal static class IW_PhysGrabRayCheckPatch
    {
        static MethodBase TargetMethod() => InsightwarePatchUtil.FindMethod(typeof(PhysGrabber), "RayCheck", 1);

        static void Prefix(PhysGrabber __instance, out float __state)
        {
            __state = 0f;
            MainController controller = InsightwarePatchUtil.Controller;
            if (controller == null || !controller.UnlimitedGrabDistanceEnabled ||
                controller.LocalPlayer == null || controller.LocalPlayer.physGrabber != __instance)
                return;

            __state = __instance.grabRange;
            __instance.grabRange = 999999f;
        }

        static void Postfix(PhysGrabber __instance, float __state)
        {
            if (__state > 0f)
                __instance.grabRange = __state;
        }
    }

    [HarmonyPatch]
    internal static class IW_PhysGrabOverchargePatch
    {
        static MethodBase TargetMethod() => InsightwarePatchUtil.FindMethod(typeof(PhysGrabber), "PhysGrabOverCharge", 2);

        static bool Prefix(PhysGrabber __instance)
        {
            MainController controller = InsightwarePatchUtil.Controller;
            return controller == null || !controller.NoOverloadEnabled ||
                   controller.LocalPlayer == null ||
                   controller.LocalPlayer.physGrabber != __instance;
        }
    }

    [HarmonyPatch]
    internal static class IW_PhysGrabObjectStrengthPatch
    {
        static MethodBase TargetMethod() => InsightwarePatchUtil.FindMethod(typeof(PhysGrabObject), "PhysicsGrabbingManipulation", 0);

        static void Prefix(PhysGrabObject __instance, out float __state)
        {
            __state = 0f;
            MainController controller = InsightwarePatchUtil.Controller;
            if (controller == null || !controller.HighStrengthEnabled || !controller.HostOrSoloCached ||
                controller.LocalPlayer == null || controller.LocalPlayer.physGrabber == null ||
                __instance == null)
                return;

            __state = controller.LocalPlayer.physGrabber.grabStrength;
            controller.LocalPlayer.physGrabber.grabStrength = 20f;
        }

        static void Postfix(PhysGrabObject __instance, float __state)
        {
            MainController controller = InsightwarePatchUtil.Controller;
            if (controller == null || __state <= 0f || controller.LocalPlayer == null || controller.LocalPlayer.physGrabber == null)
                return;

            controller.LocalPlayer.physGrabber.grabStrength = __state;
        }
    }

    // Unlimited Hold: stop the game from tearing a held monster out of the players' hands.
    [HarmonyPatch]
    internal static class IW_EnemyGrabReleasePatch
    {
        static bool Prepare() => TargetMethods().GetEnumerator().MoveNext();

        static IEnumerable<MethodBase> TargetMethods()
        {
            string[] names = { "GrabRelease", "GrabReleaseShake" };
            for (int i = 0; i < names.Length; i++)
            {
                MethodBase method = InsightwarePatchUtil.FindMethod(typeof(EnemyRigidbody), names[i], -1);
                if (method != null)
                    yield return method;
            }
        }

        static bool Prefix(EnemyRigidbody __instance, MethodBase __originalMethod, object[] __args)
        {
            // GrabRelease without effects is housekeeping (the monster is being
            // teleported), so only forced "shake off" releases are blocked.
            if (__originalMethod.Name == "GrabRelease" &&
                __args.Length > 0 && __args[0] is bool effects && !effects)
                return true;

            MainController controller = InsightwarePatchUtil.Controller;
            return controller == null || !controller.ShouldBlockEnemyRelease(__instance);
        }
    }

    [HarmonyPatch]
    internal static class IW_EnemyParentSpawnPatch
    {
        static bool Prepare() => TargetMethod() != null;

        static MethodBase TargetMethod() => InsightwarePatchUtil.FindMethod(typeof(EnemyParent), "Spawn", 0);

        static bool Prefix(EnemyParent __instance)
        {
            MainController controller = InsightwarePatchUtil.Controller;
            return controller == null || !controller.ShouldBlockEnemyRespawn(__instance);
        }
    }

    [HarmonyPatch]
    internal static class IW_SpectateHeadBatteryPatch
    {
        static MethodBase TargetMethod() => InsightwarePatchUtil.FindMethod(typeof(SpectateCamera), "HeadEnergyLogic", 0);

        static void Postfix(SpectateCamera __instance)
        {
            MainController controller = InsightwarePatchUtil.Controller;
            if (controller == null || !controller.InfiniteDeadHeadBatteryEnabled || __instance == null)
                return;

            InsightwarePatchUtil.SetField(__instance, typeof(SpectateCamera), "headEnergy", 9999f);
            InsightwarePatchUtil.SetField(__instance, typeof(SpectateCamera), "headEnergyEnough", true);
        }
    }

    [HarmonyPatch]
    internal static class IW_ItemBatteryPatch
    {
        static MethodBase TargetMethod() => InsightwarePatchUtil.FindMethod(typeof(ItemBattery), "Update", 0);

        static void Postfix(ItemBattery __instance)
        {
            MainController controller = InsightwarePatchUtil.Controller;
            // No host/solo gate here: as a client the LOCAL copy still has to be
            // pinned every frame (the old HostOrSoloCached check made the whole
            // feature silently do nothing in someone else's lobby). Host-driven
            // overwrites are re-pinned by IW_ItemBatterySnapshotPatch below.
            if (controller == null || !controller.MaxWeaponBatteryEnabled ||
                __instance == null)
                return;

            try
            {
                PhysGrabObject grabObject = InsightwarePatchUtil.GetFieldValue<PhysGrabObject>(
                    __instance, typeof(ItemBattery), "physGrabObject");
                if (grabObject == null || !grabObject.grabbedLocal)
                    return;

                int bars = Mathf.Max(1, __instance.batteryBars);
                MethodInfo setBatteryLife = InsightwarePatchUtil.FindMethod(
                    typeof(ItemBattery), "SetBatteryLife", 1);
                if (setBatteryLife != null)
                {
                    setBatteryLife.Invoke(__instance, new object[] { 100 });
                }
                else
                {
                    InsightwarePatchUtil.SetField(__instance, typeof(ItemBattery), "batteryLife", 100f);
                    InsightwarePatchUtil.SetField(__instance, typeof(ItemBattery), "batteryLifeInt", bars);
                }
            }
            catch { }
        }
    }

    // Every host-driven battery write on a client lands in
    // BatteryFullPercentChangeLogic - both NetworkSnapshotApply and the
    // BatteryFullPercentChangeRPC call it - and overwrites the pinned value
    // with the host's real (drained) charge. Re-pin right after it runs and
    // repaint the bars, so the local copy and the UI stay full between
    // snapshots instead of flickering back to the host's value.
    [HarmonyPatch]
    internal static class IW_ItemBatterySnapshotPatch
    {
        static MethodBase TargetMethod() => InsightwarePatchUtil.FindMethod(
            typeof(ItemBattery), "BatteryFullPercentChangeLogic", 4);

        static void Postfix(ItemBattery __instance)
        {
            MainController controller = InsightwarePatchUtil.Controller;
            if (controller == null || !controller.MaxWeaponBatteryEnabled || __instance == null)
                return;

            try
            {
                PhysGrabObject grabObject = InsightwarePatchUtil.GetFieldValue<PhysGrabObject>(
                    __instance, typeof(ItemBattery), "physGrabObject");
                if (grabObject == null || !grabObject.grabbedLocal)
                    return;

                int bars = Mathf.Max(1, __instance.batteryBars);
                InsightwarePatchUtil.SetField(__instance, typeof(ItemBattery), "batteryLife", 100f);
                InsightwarePatchUtil.SetField(__instance, typeof(ItemBattery), "batteryLifeInt", bars);

                // The logic above just painted the host's bars; repaint full.
                MethodInfo updateBars = InsightwarePatchUtil.FindMethod(
                    typeof(ItemBattery), "BatteryUpdateBars", 1);
                if (updateBars != null)
                    updateBars.Invoke(__instance, new object[] { bars });
            }
            catch { }
        }
    }

    // Shared guard for the ItemBattery drain prefixes.
    internal static class IW_ItemBatteryUtil
    {
        // True when Max Battery is on and this battery is the one held locally.
        internal static bool ShouldSkipDrain(ItemBattery battery)
        {
            MainController controller = InsightwarePatchUtil.Controller;
            if (controller == null || !controller.MaxWeaponBatteryEnabled || battery == null)
                return false;

            try
            {
                PhysGrabObject grabObject = InsightwarePatchUtil.GetFieldValue<PhysGrabObject>(
                    battery, typeof(ItemBattery), "physGrabObject");
                return grabObject != null && grabObject.grabbedLocal;
            }
            catch
            {
                return false;
            }
        }
    }

    // The machine we run on must not actually spend the charge of the held
    // battery. DrainContinuous is master-only inside, so on a client this is
    // belt-and-braces; in host/solo it stops the drain before SaveBatteryCharge
    // can write the temporary drained value to stats ahead of the pin.
    [HarmonyPatch]
    internal static class IW_ItemBatteryDrainPatch
    {
        static MethodBase TargetMethod() => InsightwarePatchUtil.FindMethod(
            typeof(ItemBattery), "DrainContinuous", 2);

        static bool Prefix(ItemBattery __instance)
        {
            return !IW_ItemBatteryUtil.ShouldSkipDrain(__instance);
        }
    }

    // Full-bar consumers (guns, staves, cart cannon) drop the charge through
    // RemoveFullBar, which - unlike the rest of ItemBattery - has NO master
    // check and writes the fields directly on every machine. Block it for the
    // held battery while Max Battery is on.
    [HarmonyPatch]
    internal static class IW_ItemBatteryFullBarPatch
    {
        static MethodBase TargetMethod() => InsightwarePatchUtil.FindMethod(
            typeof(ItemBattery), "RemoveFullBar", 1);

        static bool Prefix(ItemBattery __instance)
        {
            return !IW_ItemBatteryUtil.ShouldSkipDrain(__instance);
        }
    }

    internal static class IW_GunTweaks
    {
        private sealed class GunDefaults
        {
            public float shootCooldown;
            public float buildUpTime;
            public int numberOfBullets;
            public float investigateRadius;
            public float misfirePercentageChange;
            public float gunRecoilForce;
            public float cameraShakeMultiplier;
        }

        private static readonly Dictionary<ItemGun, GunDefaults> defaults =
            new Dictionary<ItemGun, GunDefaults>();

        private static readonly List<ItemGun> deadKeys = new List<ItemGun>(16);

        internal static void Apply(ItemGun gun, MainController controller)
        {
            if (gun == null)
                return;

            GunDefaults d;
            if (!defaults.TryGetValue(gun, out d))
            {
                Cleanup();
                d = new GunDefaults
                {
                    shootCooldown = gun.shootCooldown,
                    buildUpTime = gun.buildUpTime,
                    numberOfBullets = gun.numberOfBullets,
                    investigateRadius = gun.investigateRadius,
                    misfirePercentageChange = gun.misfirePercentageChange,
                    gunRecoilForce = gun.gunRecoilForce,
                    cameraShakeMultiplier = gun.cameraShakeMultiplier
                };
                defaults[gun] = d;
            }

            bool rapid = controller != null && controller.GunRapidFireEnabled;
            bool extra = controller != null && controller.GunExtraBulletsEnabled;
            bool silent = controller != null && controller.GunSilentShotsEnabled;
            bool noMisfire = controller != null && controller.GunNoMisfireEnabled;
            bool noRecoil = controller != null && controller.GunNoRecoilEnabled;

            gun.shootCooldown = rapid
                ? Mathf.Min(d.shootCooldown, controller.GunRapidFireCooldown)
                : d.shootCooldown;

            gun.buildUpTime = rapid ? 0f : d.buildUpTime;

            gun.numberOfBullets = extra
                ? Mathf.Max(d.numberOfBullets, controller.GunBulletCount)
                : d.numberOfBullets;

            gun.investigateRadius = silent ? 0f : d.investigateRadius;

            gun.misfirePercentageChange = noMisfire ? 0f : d.misfirePercentageChange;

            gun.gunRecoilForce = noRecoil ? 0f : d.gunRecoilForce;
            gun.cameraShakeMultiplier = noRecoil ? 0f : d.cameraShakeMultiplier;
        }

        private static void Cleanup()
        {
            if (defaults.Count < 32)
                return;

            deadKeys.Clear();
            foreach (KeyValuePair<ItemGun, GunDefaults> pair in defaults)
            {
                if (pair.Key == null)
                    deadKeys.Add(pair.Key);
            }

            for (int i = 0; i < deadKeys.Count; i++)
                defaults.Remove(deadKeys[i]);

            deadKeys.Clear();
        }
    }

    [HarmonyPatch]
    internal static class IW_ItemGunPatch
    {
        // ---- hold-to-fire ------------------------------------------------
        // While the shoot key is held, ItemGun.Shoot() is re-invoked at the
        // rapid-fire rate so the weapon keeps firing without re-pressing the
        // key. Everything game-side (Shoot, the input layer) is resolved by
        // reflection: no new compile-time references to game members.
        private static MethodInfo gunShootMethod;
        private static bool gunShootResolved;
        private static bool gunShootMissingLogged;

        private static MethodInfo inputHoldMethod;
        private static MethodInfo noTextInputMethod;
        private static object inputInteractKey;
        private static bool inputResolved;

        private static ItemGun holdFireGun;
        private static float holdFireNextShot;

        private static void ResolveGunShoot()
        {
            if (gunShootResolved)
                return;
            gunShootResolved = true;
            try
            {
                gunShootMethod = typeof(ItemGun).GetMethod(
                    "Shoot",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                    null,
                    Type.EmptyTypes,
                    null);
            }
            catch
            {
                gunShootMethod = null;
            }
        }

        private static void ResolveShootInput()
        {
            if (inputResolved)
                return;
            inputResolved = true;
            try
            {
                // The game's action enum is a global type in Assembly-CSharp;
                // custom keybinds cast ints into it, so it has always been there.
                Type keyType = typeof(SemiFunc).Assembly.GetType("InputKey");
                if (keyType != null && keyType.IsEnum)
                {
                    inputInteractKey = Enum.Parse(keyType, "Interact");
                    inputHoldMethod = typeof(SemiFunc).GetMethod(
                        "InputHold",
                        BindingFlags.Public | BindingFlags.Static,
                        null,
                        new[] { keyType },
                        null);
                    if (inputHoldMethod == null)
                        inputInteractKey = null;
                }

                noTextInputMethod = typeof(SemiFunc).GetMethod(
                    "NoTextInputsActive",
                    BindingFlags.Public | BindingFlags.Static,
                    null,
                    Type.EmptyTypes,
                    null);
            }
            catch
            {
                inputHoldMethod = null;
                inputInteractKey = null;
                noTextInputMethod = null;
            }
        }

        // True while the shoot key may fire: chat/menus suppress the action,
        // the rebindable Interact action counts first, E is the legacy fallback.
        private static bool ShootButtonHeld()
        {
            ResolveShootInput();

            if (noTextInputMethod != null)
            {
                try
                {
                    if (!(bool)noTextInputMethod.Invoke(null, null))
                        return false;
                }
                catch { }
            }

            if (inputHoldMethod != null && inputInteractKey != null)
            {
                try
                {
                    if ((bool)inputHoldMethod.Invoke(null, new[] { inputInteractKey }))
                        return true;
                }
                catch { }
            }

            return Input.GetKey(KeyCode.E);
        }

        private static void HoldFireTick(ItemGun gun, MainController controller)
        {
            bool modeOn = controller.GunHoldFireEnabled;

            bool localHeld = false;
            if (modeOn)
            {
                PhysGrabObject grab = InsightwarePatchUtil.GetFieldValue<PhysGrabObject>(
                    gun, typeof(ItemGun), "physGrabObject");
                localHeld = grab != null && grab.grabbedLocal;
            }

            bool want = modeOn && localHeld && ShootButtonHeld();

            // Stop tracking when the gun is released, the mode goes off or the
            // key is let go. Only the tracked gun may clear the state, so other
            // ItemGun instances ticking in the same frame cannot reset it.
            if (holdFireGun == gun && !want)
            {
                holdFireGun = null;
                holdFireNextShot = 0f;
                return;
            }

            if (!want)
                return;

            if (holdFireGun != gun)
            {
                holdFireGun = gun;
                holdFireNextShot = 0f;
            }

            float interval = controller.GunRapidFireCooldown;
            if (holdFireNextShot <= 0f)
            {
                // The key-down edge already fired this frame's first shot; the
                // automatic follow-ups start one interval later.
                holdFireNextShot = Time.time + interval;
                return;
            }

            if (Time.time < holdFireNextShot)
                return;

            holdFireNextShot = Time.time + interval;

            ResolveGunShoot();
            if (gunShootMethod == null)
            {
                if (!gunShootMissingLogged)
                {
                    gunShootMissingLogged = true;
                    UnityEngine.Debug.LogWarning(
                        "[IW] ItemGun.Shoot() not found - hold-to-fire stays off.");
                }
                return;
            }

            try
            {
                gunShootMethod.Invoke(gun, null);
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.LogWarning(
                    "[IW] hold-to-fire Shoot() failed: " + (ex.InnerException ?? ex).Message);
            }
        }

        static MethodBase TargetMethod() => InsightwarePatchUtil.FindMethod(typeof(ItemGun), "Update", 0);

        static void Postfix(ItemGun __instance)
        {
            MainController controller = InsightwarePatchUtil.Controller;
            if (controller == null || __instance == null)
                return;

            IW_GunTweaks.Apply(__instance, controller);

            if (controller.GunHoldFireEnabled || holdFireGun == __instance)
                HoldFireTick(__instance, controller);

            // Kill muzzle/barrel particles the moment they start: with rapid
            // fire the smoke puffs pile up into a black cloud in front of the
            // camera. (Spawning of new effects is blocked by the MuzzleFlash
            // prefix below; this clears anything played directly on the gun.)
            if (controller.GunNoEffectsEnabled)
            {
                ParticleSystem[] effects = __instance.GetComponentsInChildren<ParticleSystem>(true);
                for (int i = 0; i < effects.Length; i++)
                {
                    if (effects[i].isEmitting || effects[i].particleCount > 0)
                        effects[i].Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                }
            }

            LineRenderer line = __instance.gameObject.GetComponent<LineRenderer>();
            if (!controller.WeaponLaserEnabled)
            {
                if (line != null)
                    line.enabled = false;
                return;
            }

            if (line == null)
            {
                line = __instance.gameObject.AddComponent<LineRenderer>();
                line.material = new Material(Shader.Find("Sprites/Default")) { hideFlags = HideFlags.HideAndDontSave };
                line.startWidth = 0.018f;
                line.endWidth = 0.018f;
                line.startColor = new Color(1f, 0.12f, 0.12f, 0.95f);
                line.endColor = new Color(1f, 0.12f, 0.12f, 0.20f);
                line.sortingOrder = 5;
                line.useWorldSpace = true;
            }

            PhysGrabObject gunGrabObject = InsightwarePatchUtil.GetFieldValue<PhysGrabObject>(
                __instance, typeof(ItemGun), "physGrabObject");

            if (gunGrabObject == null || !gunGrabObject.grabbedLocal || __instance.gunMuzzle == null)
            {
                line.enabled = false;
                return;
            }

            line.enabled = true;
            line.positionCount = 2;
            line.SetPosition(0, __instance.gunMuzzle.position);
            line.SetPosition(1, __instance.gunMuzzle.position + __instance.gunMuzzle.forward * __instance.gunRange);
        }
    }

    // Skips ItemGun.MuzzleFlash() while "No Gun Effects" is on: the method
    // spawns muzzleFlashPrefab (flash + smoke) at the barrel, and under rapid
    // fire those instances pile up into a black cloud that hides the target.
    [HarmonyPatch]
    internal static class IW_GunMuzzleFlashPatch
    {
        static MethodBase TargetMethod() => InsightwarePatchUtil.FindMethod(typeof(ItemGun), "MuzzleFlash");

        static bool Prefix()
        {
            MainController controller = InsightwarePatchUtil.Controller;
            return controller == null || !controller.GunNoEffectsEnabled;
        }
    }

    // "Works While Crawling" - keeps the local player's flashlight on through
    // crouching, crawling, sliding and falling. Built directly against the
    // game's FlashlightController source (0.5.4):
    //
    //   * Update computes: active = !(isDisabled || isCrouching || isTumbling)
    //     from the PlayerAvatar state flags, and the state machine
    //     (Hidden -> Intro -> LightOn -> Idle -> LightOff -> Outro) switches the
    //     spotlight off whenever active is false. isSliding additionally
    //     fast-forwards the off animation.
    //   * So during the local flashlight's Update exactly those flags are
    //     cleared and restored right after: the game itself computes
    //     active = true and its own state machine keeps the light on - or
    //     brings it back through the normal Intro/LightOn path when it was
    //     already off (e.g. the player crouched before enabling the toggle, or
    //     a fall set isTumbling). No forcing of spotlight.enabled - that would
    //     fight the state machine, whose LightOff() writes enabled = false
    //     every frame (the reason earlier patch versions flickered).
    //   * The avatar comes from the flashlight's own public PlayerAvatar field.
    //     The transform hierarchy cannot be used: Start() reparents the
    //     flashlight to FollowTransformLocal, so GetComponentsInParent found no
    //     owner and the old patch silently did nothing.
    //   * Covered: the local real flashlight AND its mirror-reflection copy
    //     (both belong to the local avatar, isLocal == true). Untouched on
    //     purpose: isDisabled (death/spectate - the light must go out) and
    //     hideFlashlight / lobby / shop / menu gating in Update - all of that
    //     keeps vanilla behaviour. Manually hiding the flashlight therefore
    //     still works.
    [HarmonyPatch]
    internal static class IW_FlashlightCrawlPatch
    {
        private struct State
        {
            public bool Active;
            public PlayerAvatar Avatar;
            public bool OriginalCrouch;
            public bool OriginalCrawl;
            public bool OriginalTumble;
            public bool OriginalSlide;
            public bool SuppressFlicker;
        }

        static MethodBase TargetMethod() =>
            InsightwarePatchUtil.FindMethod(typeof(FlashlightController), "Update", 0);

        static bool Prepare()
        {
            // Skipped (never crashes the other patches) if a game update
            // renames the method.
            return TargetMethod() != null;
        }

        static void Prefix(FlashlightController __instance, out State __state)
        {
            __state = default(State);
            MainController controller = InsightwarePatchUtil.Controller;
            if (controller == null || !controller.FlashlightCrawlEnabled || __instance == null)
                return;

            // Gear settings: which states keep the light on (all four by
            // default) and whether the vanilla flicker is left alone.
            bool keepCrouch = controller.FlashlightKeepCrouchEnabled;
            bool keepCrawl = controller.FlashlightKeepCrawlEnabled;
            bool keepFall = controller.FlashlightKeepFallEnabled;
            bool keepSlide = controller.FlashlightKeepSlideEnabled;
            bool keepFlicker = controller.FlashlightKeepFlickerEnabled;
            if (!(keepCrouch || keepCrawl || keepFall || keepSlide) && keepFlicker)
                return;   // the gear switched every state protection off

            // The flashlight's own avatar reference (public field). Falls back
            // to the avatar's own isLocal flag, so both the real flashlight and
            // its mirror copy are covered while other players' flashlights are
            // never touched.
            PlayerAvatar avatar = __instance.PlayerAvatar;
            if (avatar == null)
                return;
            if (!controller.IsLocalPlayer(avatar) &&
                !InsightwarePatchUtil.GetBoolMember(avatar, typeof(PlayerAvatar), "isLocal"))
                return;

            __state.Active = true;
            __state.Avatar = avatar;
            __state.SuppressFlicker = !keepFlicker;

            // Member access goes through reflection that accepts fields AND
            // properties, whatever visibility the game assembly gave them.
            __state.OriginalCrouch = InsightwarePatchUtil.GetBoolMember(avatar, typeof(PlayerAvatar), "isCrouching");
            __state.OriginalCrawl = InsightwarePatchUtil.GetBoolMember(avatar, typeof(PlayerAvatar), "isCrawling");
            __state.OriginalTumble = InsightwarePatchUtil.GetBoolMember(avatar, typeof(PlayerAvatar), "isTumbling");
            __state.OriginalSlide = InsightwarePatchUtil.GetBoolMember(avatar, typeof(PlayerAvatar), "isSliding");

            if (keepCrouch)
                InsightwarePatchUtil.SetMemberValue(avatar, typeof(PlayerAvatar), "isCrouching", false);
            if (keepCrawl)
                InsightwarePatchUtil.SetMemberValue(avatar, typeof(PlayerAvatar), "isCrawling", false);
            if (keepFall)
                InsightwarePatchUtil.SetMemberValue(avatar, typeof(PlayerAvatar), "isTumbling", false);
            if (keepSlide)
                InsightwarePatchUtil.SetMemberValue(avatar, typeof(PlayerAvatar), "isSliding", false);
        }

        static void Postfix(FlashlightController __instance, State __state)
        {
            if (!__state.Active)
                return;

            if (__state.Avatar != null)
            {
                InsightwarePatchUtil.SetMemberValue(__state.Avatar, typeof(PlayerAvatar), "isCrouching", __state.OriginalCrouch);
                InsightwarePatchUtil.SetMemberValue(__state.Avatar, typeof(PlayerAvatar), "isCrawling", __state.OriginalCrawl);
                InsightwarePatchUtil.SetMemberValue(__state.Avatar, typeof(PlayerAvatar), "isTumbling", __state.OriginalTumble);
                InsightwarePatchUtil.SetMemberValue(__state.Avatar, typeof(PlayerAvatar), "isSliding", __state.OriginalSlide);
            }

            // "Keep Low-Battery Flicker" off: flatten the flicker state the
            // Update just wrote, so the light burns steady (the flicker lives in
            // private fields the game reads again next frame).
            if (__state.SuppressFlicker && __instance != null)
            {
                Type flashlightType = typeof(FlashlightController);
                InsightwarePatchUtil.SetField(__instance, flashlightType, "flickerMultiplier", 1f);
                InsightwarePatchUtil.SetField(__instance, flashlightType, "flickerMultiplierTarget", 1f);
                InsightwarePatchUtil.SetField(__instance, flashlightType, "flickerIntensity", 0f);
            }
        }
    }

    [HarmonyPatch]
    internal static class IW_ValuableBreakPatch
    {
        static MethodBase TargetMethod() => InsightwarePatchUtil.FindMethod(typeof(PhysGrabObjectImpactDetector), "Break");

        static bool Prefix(PhysGrabObjectImpactDetector __instance)
        {
            MainController controller = InsightwarePatchUtil.Controller;
            return controller == null || !controller.ValuableNoDamageEnabled ||
                   !controller.HostOrSoloCached ||
                   __instance == null || !__instance.isValuable;
        }
    }

    [HarmonyPatch]
    internal static class IW_ValuableDestroyPatch
    {
        static MethodBase TargetMethod() => InsightwarePatchUtil.FindMethod(typeof(PhysGrabObjectImpactDetector), "DestroyObject");

        static bool Prefix(PhysGrabObjectImpactDetector __instance)
        {
            MainController controller = InsightwarePatchUtil.Controller;
            return controller == null || !controller.ValuableNoDamageEnabled ||
                   !controller.HostOrSoloCached ||
                   __instance == null || !__instance.isValuable;
        }
    }

    [HarmonyPatch]
    internal static class IW_RunManagerSetRunLevelPatch
    {
        static MethodBase TargetMethod() => InsightwarePatchUtil.FindMethod(typeof(RunManager), "SetRunLevel", 0);

        static bool Prefix(RunManager __instance)
        {
            MainController controller = InsightwarePatchUtil.Controller;
            if (controller == null || !controller.MapFilterEnabled ||
                !controller.HostOrSoloCached || __instance == null ||
                __instance.levels == null)
                return true;

            int count = __instance.levels.Count;
            if (count == 0)
                return true;

            for (int offset = 0; offset < count; offset++)
            {
                int index = (__instance.levelsCompleted + offset) % count;
                if (controller.IsMapBanned(index))
                    continue;

                if (__instance.levels[index] == null)
                    continue;

                __instance.levelCurrent = __instance.levels[index];
                return false;
            }

            return true;
        }
    }

    [HarmonyPatch]
    internal static class IW_FreeShopPatch
    {
        internal sealed class PurchaseState
        {
            public readonly List<ItemAttributes> Items = new List<ItemAttributes>(8);
            public readonly List<int> OriginalValues = new List<int>(8);
        }

        private static FieldInfo shoppingListField;
        private static FieldInfo valueField;

        internal static bool IsShop()
        {
            try
            {
                if (SemiFunc.RunIsShop())
                    return true;
            }
            catch { }

            try
            {
                RunManager run = RunManager.instance;
                FieldInfo shopField = InsightwarePatchUtil.FindField(
                    typeof(RunManager), "levelIsShop");

                return run != null &&
                       shopField != null &&
                       shopField.FieldType == typeof(bool) &&
                       (bool)(shopField.GetValue(run) ?? false);
            }
            catch
            {
                return false;
            }
        }

        private static FieldInfo GetShoppingListField()
        {
            if (shoppingListField == null)
            {
                shoppingListField = InsightwarePatchUtil.FindField(
                    typeof(ShopManager), "shoppingList");
            }

            return shoppingListField;
        }

        private static FieldInfo GetValueField()
        {
            if (valueField == null)
            {
                valueField = InsightwarePatchUtil.FindField(
                    typeof(ItemAttributes), "value");
            }

            return valueField;
        }

        internal static PurchaseState MakeFree(IEnumerable<ItemAttributes> source)
        {
            if (!IsShop() || source == null)
                return null;

            FieldInfo costField = GetValueField();
            if (costField == null || costField.FieldType != typeof(int))
                return null;

            PurchaseState state = new PurchaseState();

            foreach (ItemAttributes item in source)
            {
                if (item == null)
                    continue;

                try
                {
                    int original = Convert.ToInt32(costField.GetValue(item));
                    state.Items.Add(item);
                    state.OriginalValues.Add(original);
                    costField.SetValue(item, 0);
                }
                catch { }
            }

            return state.Items.Count > 0 ? state : null;
        }

        internal static void Restore(PurchaseState state)
        {
            if (state == null || state.Items.Count == 0)
                return;

            FieldInfo costField = GetValueField();
            if (costField == null || costField.FieldType != typeof(int))
                return;

            int count = Mathf.Min(state.Items.Count, state.OriginalValues.Count);
            for (int i = 0; i < count; i++)
            {
                ItemAttributes item = state.Items[i];
                if (item == null)
                    continue;

                try
                {
                    costField.SetValue(item, state.OriginalValues[i]);
                }
                catch { }
            }
        }

        internal static PurchaseState MakeFreeForAll(IEnumerable<ItemAttributes> source)
        {
            return MakeFree(source);
        }

        internal static void RestoreForAll(PurchaseState state)
        {
            Restore(state);
        }

        static MethodBase TargetMethod() =>
            InsightwarePatchUtil.FindMethod(
                typeof(ExtractionPoint),
                "DestroyTheFirstPhysObjectsInShopList",
                0);

        static void Prefix(out PurchaseState __state)
        {
            __state = null;

            MainController controller = InsightwarePatchUtil.Controller;
            if (controller == null || !controller.FreeShopEnabled)
                return;

            try
            {
                ShopManager shop = ShopManager.instance;
                if (shop == null)
                    return;

                FieldInfo listField = GetShoppingListField();
                if (listField == null)
                    return;

                IEnumerable list = listField.GetValue(shop) as IEnumerable;
                if (list == null)
                    return;

                List<ItemAttributes> items = new List<ItemAttributes>(1);
                foreach (object value in list)
                {
                    ItemAttributes item = value as ItemAttributes;
                    if (item != null)
                    {
                        items.Add(item);
                        break;
                    }
                }

                __state = MakeFree(items);
            }
            catch { }
        }

        static void Postfix(PurchaseState __state)
        {
            Restore(__state);
        }
    }

    [HarmonyPatch]
    internal static class IW_FreeShopAllItemsPatch
    {
        static MethodBase TargetMethod() =>
            InsightwarePatchUtil.FindMethod(
                typeof(ExtractionPoint),
                "DestroyAllPhysObjectsInShoppingList",
                0);

        static void Prefix(out IW_FreeShopPatch.PurchaseState __state)
        {
            __state = null;

            MainController controller = InsightwarePatchUtil.Controller;
            if (controller == null || !controller.FreeShopEnabled)
                return;

            try
            {
                ShopManager shop = ShopManager.instance;
                if (shop == null)
                    return;

                FieldInfo listField = InsightwarePatchUtil.FindField(
                    typeof(ShopManager), "shoppingList");
                if (listField == null)
                    return;

                IEnumerable enumerable = listField.GetValue(shop) as IEnumerable;
                if (enumerable == null)
                    return;

                List<ItemAttributes> items = new List<ItemAttributes>(8);
                foreach (object value in enumerable)
                {
                    ItemAttributes item = value as ItemAttributes;
                    if (item != null)
                        items.Add(item);
                }

                __state = IW_FreeShopPatch.MakeFreeForAll(items);
            }
            catch { }
        }

        static void Postfix(IW_FreeShopPatch.PurchaseState __state)
        {
            IW_FreeShopPatch.RestoreForAll(__state);
        }
    }

    // When enabled, only currency calls made from ExtractionPoint logic while
    // the shop is active are altered. The UI and ordinary run currency reads remain
    // unchanged. Currency writes from that purchase path are suppressed, so a buy
    // succeeds without converting the fake affordability balance into real currency.
    [HarmonyPatch]
    internal static class IW_ShopPurchaseWithoutFundsPatch
    {
        static MethodBase TargetMethod() =>
            InsightwarePatchUtil.FindMethod(typeof(SemiFunc), "StatGetRunCurrency", 0);

        static void Postfix(ref int __result)
        {
            MainController controller = InsightwarePatchUtil.Controller;
            if (controller == null || !controller.ShopPurchaseWithoutFundsEnabled)
                return;

            if (IsShopPurchaseCall())
                __result = int.MaxValue;
        }

        internal static bool IsShopPurchaseCall()
        {
            if (!IW_FreeShopPatch.IsShop())
                return false;

            try
            {
                StackTrace trace = new StackTrace(false);
                StackFrame[] frames = trace.GetFrames();
                if (frames == null)
                    return false;

                // A shop purchase is executed by ExtractionPoint. Restrict the spoof
                // to that call path to avoid changing unrelated currency/UI reads.
                int max = Mathf.Min(frames.Length, 18);
                for (int i = 0; i < max; i++)
                {
                    MethodBase method = frames[i] != null ? frames[i].GetMethod() : null;
                    if (method != null && method.DeclaringType == typeof(ExtractionPoint))
                        return true;
                }
            }
            catch { }

            return false;
        }
    }  //

    [HarmonyPatch]
    internal static class IW_ShopKeepCurrencyPatch
    {
        static MethodBase TargetMethod() =>
            InsightwarePatchUtil.FindMethod(typeof(SemiFunc), "StatSetRunCurrency", 1);

        static bool Prefix()
        {
            MainController controller = InsightwarePatchUtil.Controller;
            if (controller == null || !controller.ShopPurchaseWithoutFundsEnabled)
                return true;

            // Suppress the purchase-path deduction only. Set calls from other systems
            // and any currency changes outside the shop continue to use vanilla logic.
            return !IW_ShopPurchaseWithoutFundsPatch.IsShopPurchaseCall();
        }
    }

    // Fast Token Spend. The reward machine (CosmeticShopMachine) accepts one
    // token per interact and then walks a fixed state sequence (Interact →
    // FetchReward → … → Outro) that refuses further input until it is back in
    // Idle — plus a 1 s re-accept cooldown in Idle and short prompt/UI hides.
    // When enabled, this postfix:
    //   1. marks the animator's token intro as finished (unblocks FetchRewardDone),
    //   2. drives the whole state sequence to completion inside one frame by
    //      re-running the machine step with the state timer forced past its
    //      threshold (countdown convention; an accumulator fallback is tried too),
    //   3. clears the Idle re-accept cooldown and the prompt hide timer so the
    //      next token can be clicked immediately.
    // Every state's entry logic (token spend, reward grant, RPCs) runs exactly
    // as in vanilla. In multiplayer the network hops still take the frames they
    // need (network-gated steps are waited out, never skipped).
    [HarmonyPatch]
    internal static class IW_FastTokenSpendPatch
    {
        private static MethodBase stateMachineMethod;

        static bool Prepare()
        {
            // Skipped (never crashes) if a game update renames the method.
            return InsightwarePatchUtil.FindMethod(typeof(CosmeticShopMachine), "Update", 0) != null;
        }

        static MethodBase TargetMethod() =>
            InsightwarePatchUtil.FindMethod(typeof(CosmeticShopMachine), "Update", 0);

        static void Postfix(CosmeticShopMachine __instance)
        {
            MainController controller = InsightwarePatchUtil.Controller;
            if (controller == null || !controller.FastTokenSpendEnabled)
                return;

            try
            {
                if (stateMachineMethod == null)
                    stateMachineMethod = InsightwarePatchUtil.FindMethod(
                        typeof(CosmeticShopMachine), "StateMachine", 0);
                if (stateMachineMethod == null)
                    return;

                Type machineType = typeof(CosmeticShopMachine);

                // 1. FetchRewardDone → TokenOutro is gated on the token intro
                //    animation finishing; report it as finished.
                object animator = InsightwarePatchUtil.GetField(__instance, machineType, "animator");
                if (animator != null)
                    InsightwarePatchUtil.SetField(animator, animator.GetType(), "tokenIntroDone", true);

                // 2. Drive the per-token state sequence to completion now.
                for (int i = 0; i < 48; i++)
                {
                    CosmeticShopMachine.State state = ReadState(__instance, machineType);
                    if (state == CosmeticShopMachine.State.Idle)
                        break;

                    // The token UI hides during the ceremony; keep it visible.
                    InsightwarePatchUtil.SetField(__instance, machineType, "hideTokenUITimer", 0f);

                    bool advanced = TryAdvance(__instance, machineType, 0f, ref state);
                    if (!advanced)
                        advanced = TryAdvance(__instance, machineType, 0f, ref state);
                    if (!advanced)
                        advanced = TryAdvance(__instance, machineType, 9999f, ref state);
                    if (!advanced)
                        break;   // network-gated step (multiplayer): wait
                }

                // 3. Back at Idle: drop the 1 s re-accept cooldown and the
                //    prompt hide left over from the ceremony frame.
                if (ReadState(__instance, machineType) == CosmeticShopMachine.State.Idle)
                {
                    InsightwarePatchUtil.SetField(__instance, machineType, "stateTimer", 0f);

                    object trigger = InsightwarePatchUtil.GetField(__instance, machineType, "infoTextTrigger");
                    if (trigger != null)
                        InsightwarePatchUtil.SetField(trigger, trigger.GetType(), "disabledTimer", 0f);
                }
            }
            catch { }
        }

        private static CosmeticShopMachine.State ReadState(
            CosmeticShopMachine machine, Type machineType)
        {
            object stateObj = InsightwarePatchUtil.GetField(machine, machineType, "stateCurrent");
            return stateObj is CosmeticShopMachine.State s
                ? s
                : CosmeticShopMachine.State.Idle;
        }

        private static bool TryAdvance(
            CosmeticShopMachine machine, Type machineType, float timerValue,
            ref CosmeticShopMachine.State state)
        {
            InsightwarePatchUtil.SetField(machine, machineType, "stateTimer", timerValue);
            stateMachineMethod.Invoke(machine, null);

            CosmeticShopMachine.State next = ReadState(machine, machineType);
            if (next == state)
                return false;

            state = next;
            return true;
        }
    }

    [HarmonyPatch]
    internal static class IW_DamageMultiplierPatch
    {
        static MethodBase TargetMethod() => InsightwarePatchUtil.FindMethod(typeof(PlayerHealth), "Hurt", 4);

        static void Prefix(PlayerHealth __instance, ref int __0)
        {
            MainController controller = InsightwarePatchUtil.Controller;
            if (controller == null || !controller.DamageMultiplierEnabled)
                return;

            if (__instance == null || controller.LocalPlayer == null ||
                controller.LocalPlayer.playerHealth != __instance)
                return;

            if (__0 > 0)
                __0 = Mathf.RoundToInt(__0 * controller.DamageMultiplierValue);
        }
    }
    [HarmonyPatch]
    internal static class IW_MenuBlockBooleanInputPatch
    {
        private static readonly HashSet<string> blockedMethods =
            new HashSet<string>(StringComparer.Ordinal)
            {
            "InputDown",
            "InputHold"
            };

        static IEnumerable<MethodBase> TargetMethods()
        {
            MethodInfo[] methods = typeof(SemiFunc).GetMethods(
                BindingFlags.Static | BindingFlags.Public |
                BindingFlags.NonPublic);

            for (int i = 0; i < methods.Length; i++)
            {
                MethodInfo method = methods[i];

                if (method.ReturnType == typeof(bool) &&
                    blockedMethods.Contains(method.Name))
                {
                    yield return method;
                }
            }
        }

        static bool Prefix(ref bool __result)
        {
            MainController controller = InsightwarePatchUtil.Controller;

            if (controller == null || !controller.MenuInputBlocked)
                return true;

            __result = false;
            return false;
        }
    }
    [HarmonyPatch]
    internal static class IW_MenuBlockAnalogInputPatch
    {
        private static readonly HashSet<string> blockedMethods =
            new HashSet<string>(StringComparer.Ordinal)
            {
            "InputMovementX",
            "InputMovementY",
            "InputMouseX",
            "InputMouseY",
            "InputMouseScroll",
            "InputScrollWheel"
            };

        static IEnumerable<MethodBase> TargetMethods()
        {
            MethodInfo[] methods = typeof(SemiFunc).GetMethods(
                BindingFlags.Static | BindingFlags.Public |
                BindingFlags.NonPublic);

            for (int i = 0; i < methods.Length; i++)
            {
                MethodInfo method = methods[i];

                if (method.ReturnType == typeof(float) &&
                    blockedMethods.Contains(method.Name))
                {
                    yield return method;
                }
            }
        }

        static bool Prefix(ref float __result)
        {
            MainController controller = InsightwarePatchUtil.Controller;

            if (controller == null || !controller.MenuInputBlocked)
                return true;

            __result = 0f;
            return false;
        }
    }
    [HarmonyPatch]
    internal static class IW_MenuBlockCameraAimPatch
    {
        static MethodBase TargetMethod()
        {
            return InsightwarePatchUtil.FindMethod(
                typeof(CameraAim), "Update", 0);
        }

        static bool Prefix(CameraAim __instance)
        {
            MainController controller = InsightwarePatchUtil.Controller;

            if (controller == null || !controller.MenuInputBlocked)
                return true;

            return CameraAim.Instance == null ||
                   __instance != CameraAim.Instance;
        }
    }

    [HarmonyPatch]
    internal static class IW_RoundDirectorExtractionRequiredPatch
    {
        static MethodBase TargetMethod() =>
            InsightwarePatchUtil.FindMethod(typeof(RoundDirector), "ExtractionCompletedAllCheck", 0);

        static bool Prefix(RoundDirector __instance)
        {
            MainController controller = InsightwarePatchUtil.Controller;
            if (controller == null || __instance == null)
                return true;

            if (SemiFunc.RunIsShop() || !SemiFunc.IsMasterClientOrSingleplayer())
                return true;

            FieldInfo completedField = MainController.GetCachedField(typeof(RoundDirector), "extractionPointsCompleted");
            if (completedField == null)
                return true;

            int completed;
            try
            {
                completed = Convert.ToInt32(completedField.GetValue(__instance));
            }
            catch
            {
                return true;
            }

            int required = MainController.GetCollectorRequiredCount(controller);
            if (completed < required)
                return false;

            try
            {
                if (SemiFunc.IsMultiplayer())
                {
                    FieldInfo photonViewField = MainController.GetCachedField(typeof(RoundDirector), "photonView");
                    PhotonView photonView = photonViewField != null
                        ? photonViewField.GetValue(__instance) as PhotonView
                        : null;

                    if (photonView != null)
                    {
                        photonView.RPC("ExtractionCompletedAllRPC", RpcTarget.All, Array.Empty<object>());
                        return false;
                    }
                }
                else
                {
                    MethodInfo localMethod = typeof(RoundDirector).GetMethod(
                        "ExtractionCompletedAllRPC",
                        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

                    if (localMethod != null)
                    {
                        localMethod.Invoke(__instance, new object[] { default(PhotonMessageInfo) });
                        return false;
                    }
                }
            }
            catch { }

            return true;
        }
    }

}