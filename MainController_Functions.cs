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
using System.Runtime.InteropServices;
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
            int frame = Time.frameCount;
            if (frame == camBasisFrame && camBasisCamera == cam)
                return;

            Transform t = cam.transform;
            camBasisPos = t.position;
            camBasisFwd = t.forward;
            camBasisRight = t.right;
            camBasisUp = t.up;

            float tanV = Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad);
            float tanH = tanV * cam.aspect;
            camBasisTanV = tanV;
            camBasisTanH = tanH;
            camBasisNormV = 1f / Mathf.Sqrt(1f + tanV * tanV);
            camBasisNormH = 1f / Mathf.Sqrt(1f + tanH * tanH);
            camBasisCamera = cam;
            camBasisFrame = frame;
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

        private float localPlayerSearchTime;

        private void RefreshLocalPlayer(bool force)
        {
            if (!force)
            {
                playerRefreshTimer -= Time.unscaledDeltaTime;
                if (playerRefreshTimer > 0f && localPlayer != null)
                    return;
            }

            playerRefreshTimer = PlayerRefreshInterval;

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

                PlayerAvatar[] avatars = UnityEngine.Object.FindObjectsOfType<PlayerAvatar>();
                for (int i = 0; i < avatars.Length; i++)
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

            if (unlimitedGrabDistance && grabber != null)
            {
                grabber.OverrideGrabDistance(999999f);
                grabber.OverrideMinimumGrabDistance(0f);
            }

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

            ItemHealthPack[] packs;
            try { packs = UnityEngine.Object.FindObjectsOfType<ItemHealthPack>(); }
            catch { packs = null; }

            if (packs != null)
            {
                PlayerAvatar local = localPlayer != null ? localPlayer : PlayerAvatar.instance;
                Camera cam = Camera.main;
                Vector3 origin = local != null
                    ? local.transform.position
                    : (cam != null ? cam.transform.position : Vector3.zero);

                for (int i = 0; i < packs.Length; i++)
                {
                    ItemHealthPack pack = packs[i];
                    if (pack == null)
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

        // GameDirector.PlayerList is the primary source and is read on every refresh. The
        // scene-wide search only adds avatars missing from it, and it is by far the most
        // expensive part (it also ran every frame with Player ESP on and nobody else around).
        private const float PlayerSceneSearchInterval = 2f;
        private const float PlayerSceneSearchIntervalUnlisted = 0.45f;
        private PlayerAvatar[] scenePlayerCache;
        private float scenePlayerSearchedAt;

        private void RefreshPlayers()
        {
            playerEntries.Clear();

            RefreshLocalPlayer(false);

            bool listed = false;
            GameDirector director = GameDirector.instance;
            if (director != null && director.PlayerList != null)
            {
                for (int i = 0; i < director.PlayerList.Count; i++)
                {
                    PlayerAvatar player = director.PlayerList[i];
                    if (player == null)
                        continue;

                    listed = true;
                    if (IsLocalPlayer(player) || playerEntries.Contains(player))
                        continue;

                    playerEntries.Add(player);
                }
            }

            float now = Time.unscaledTime;
            if (scenePlayerCache == null ||
                now - scenePlayerSearchedAt >=
                (listed ? PlayerSceneSearchInterval : PlayerSceneSearchIntervalUnlisted))
            {
                scenePlayerSearchedAt = now;
                scenePlayerCache = UnityEngine.Object.FindObjectsOfType<PlayerAvatar>();
            }

            PlayerAvatar[] scenePlayers = scenePlayerCache;
            for (int i = 0; i < scenePlayers.Length; i++)
            {
                PlayerAvatar player = scenePlayers[i];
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

        // Post-processing effects that only obscure the view. Enhanced Vision turns
        // every one of them off for a clean, unobstructed picture.
        private static readonly string[] VisionDisableEffectNames =
        {
            "Vignette", "Bloom", "DepthOfField", "LensDistortion",
            "ChromaticAberration", "FilmGrain", "MotionBlur",
            "PaniniProjection", "Tonemapping", "AmbientOcclusion"
        };

        private void ApplyEnhancedVisionPostProcessing()
        {
            // Re-scan on a throttle rather than once: REPO can load extra volume
            // profiles mid-level (rooms, events), and we want every one of them cleared.
            visionScanTimer -= Time.unscaledDeltaTime;
            if (visionScanTimer > 0f)
                return;
            visionScanTimer = VisionRescanInterval;

            try
            {
                Component[] components = FindVisionComponents();
                bool applied = false;

                for (int i = 0; i < components.Length; i++)
                {
                    Component component = components[i];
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

                        if (settingName.IndexOf("ColorGrading", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            settingName.IndexOf("ColorAdjustments", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            // Brighten and sharpen hard: a strong exposure lift plus
                            // contrast and saturation, and a neutral colour filter so any
                            // tint the game applies washes out to a clean, readable scene.
                            AdjustVisionParameter(setting, "postExposure", 1.25f);
                            AdjustVisionParameter(setting, "exposure", 1.0f);
                            AdjustVisionParameter(setting, "contrast", 22f);
                            AdjustVisionParameter(setting, "saturation", 28f);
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

        private static Component[] FindVisionComponents()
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

                        if (type.Name.Contains("Volume") || type.Name.Contains("PostProcess"))
                            found.Add(type);
                    }
                }

                visionComponentTypes = found.ToArray();
            }

            List<Component> result = new List<Component>();
            HashSet<int> seen = new HashSet<int>();
            for (int i = 0; i < visionComponentTypes.Length; i++)
            {
                UnityEngine.Object[] objects;
                try { objects = UnityEngine.Object.FindObjectsOfType(visionComponentTypes[i]); }
                catch { continue; }

                for (int o = 0; o < objects.Length; o++)
                {
                    Component component = objects[o] as Component;
                    if (component != null && seen.Add(component.GetInstanceID()))
                        result.Add(component);
                }
            }

            return result.ToArray();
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

        // Enhanced Vision turns the fog off. The game's camera far clip is tuned to its fog
        // (about 20 m), so with fog off the cut-off becomes visible as a white void. While
        // fog is disabled the far clip is raised so the scene keeps rendering behind it.
        // Set EnhancedVisionDisableFog = false to keep the game's fog and distance untouched.
        private const bool EnhancedVisionDisableFog = true;
        private const float EnhancedVisionFarClip = 150f;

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
                cameraStateCaptured = true;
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
                // Unity clips geometry beyond farClipPlane. Chams owns a separate range
                // control and raises the camera clip plane only while that feature is active.
                // Enhanced Vision changes lighting/post-processing, not draw distance.
                // Keep the game's original distance to avoid rendering extra geometry.
                float requiredFarClip = trackedCameraOriginalFarClip;
                if (playerChams)
                {
                    float chamsFarClip = Mathf.Clamp(playerChamsMaxDistance, 100f, 3000f) +
                                         PlayerChamsFarClipMargin;
                    requiredFarClip = Mathf.Max(requiredFarClip, chamsFarClip);
                }
                if (monsterChams)
                {
                    float chamsFarClip = Mathf.Clamp(monsterChamsMaxDistance, 100f, 3000f) +
                                         PlayerChamsFarClipMargin;
                    requiredFarClip = Mathf.Max(requiredFarClip, chamsFarClip);
                }
                if (itemChams)
                {
                    float chamsFarClip = Mathf.Clamp(itemChamsMaxDistance, 100f, 3000f) +
                                         PlayerChamsFarClipMargin;
                    requiredFarClip = Mathf.Max(requiredFarClip, chamsFarClip);
                }

                if (betterVision && EnhancedVisionDisableFog)
                    requiredFarClip = Mathf.Max(requiredFarClip, EnhancedVisionFarClip);

                // Writing these every frame forces a projection-matrix rebuild; only write
                // when the value really differs (the end result is identical).
                if (!Mathf.Approximately(camera.farClipPlane, requiredFarClip))
                    camera.farClipPlane = requiredFarClip;

                bool targetFog = (betterVision && EnhancedVisionDisableFog) ? false : trackedCameraOriginalFog;
                if (RenderSettings.fog != targetFog)
                    RenderSettings.fog = targetFog;

                float targetFov = customFov
                    ? Mathf.Clamp(customFovValue, 50f, 120f)
                    : trackedCameraOriginalFov;
                if (!Mathf.Approximately(camera.fieldOfView, targetFov))
                    camera.fieldOfView = targetFov;
            }
        }

        private void RestoreCameraState()
        {
            RestoreEnhancedVisionPostProcessing();

            if (!cameraStateCaptured || trackedCamera == null)
            {
                trackedCamera = null;
                cameraStateCaptured = false;
                return;
            }

            try
            {
                trackedCamera.fieldOfView = trackedCameraOriginalFov;
                trackedCamera.farClipPlane = trackedCameraOriginalFarClip;
                RenderSettings.fog = trackedCameraOriginalFog;
            }
            catch { }

            trackedCamera = null;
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
                FlashlightController[] found = UnityEngine.Object.FindObjectsOfType<FlashlightController>();
                for (int i = 0; i < found.Length; i++)
                {
                    FlashlightController controller = found[i];
                    if (controller == null || controller.spotlight == null)
                        continue;

                    flashlightControllers.Add(controller);
                    if (!flashlightStates.ContainsKey(controller))
                    {
                        flashlightStates[controller] = new FlashlightState
                        {
                            Intensity = controller.spotlight.intensity,
                            Angle = controller.spotlight.spotAngle
                        };
                    }
                }
            }

            for (int i = 0; i < flashlightControllers.Count; i++)
            {
                FlashlightController controller = flashlightControllers[i];
                if (controller == null || controller.spotlight == null)
                    continue;

                FlashlightState state;
                if (!flashlightStates.TryGetValue(controller, out state))
                    continue;

                if (flashlightIntensityEnabled)
                {
                    float reflectedBaseIntensity = GetFlashlightBaseIntensity(controller);
                    float baseIntensity = reflectedBaseIntensity > 0.01f
                        ? reflectedBaseIntensity
                        : state.Intensity;
                    controller.spotlight.intensity = baseIntensity * Mathf.Clamp(flashlightIntensityMultiplier, 0.1f, 10f);
                }
                else
                {
                    controller.spotlight.intensity = state.Intensity;
                }

                controller.spotlight.spotAngle = flashlightAngleEnabled
                    ? Mathf.Clamp(flashlightAngle, 10f, 179f)
                    : state.Angle;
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

                float target = baseValue * mult;

                try
                {
                    currentField.SetValue(valuable, target);
                    changed++;
                }
                catch { }
            }

            featureStatus = "Price multiplier x" + mult.ToString("0.0") +
                " applied to " + changed + " valuables.";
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
        //   2. Renderer targets are cached per player and rebuilt on a timer, never
        //      per frame (GetComponentsInChildren every frame allocates heavily).
        //   3. The buffer is re-recorded every LateUpdate. DrawRenderer resolves the
        //      renderer's transform / skinning at execution time, so animation is exact.
        //   4. Two passes per sub-mesh:
        //        - hidden  : ZTest Greater   -> only the parts behind walls
        //        - visible : ZTest LessEqual -> only the parts in direct line of sight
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

        // Thin Outline is built from actual silhouette edges, not an enlarged copy
        // of the model. The resulting edges are converted to narrow camera-facing
        // ribbons, so thickness stays clean and consistent on screen.
        private const float ChamsThinOutlinePixelWidth = 1.35f;
        private const float ChamsThinOutlineHiddenAlpha = 0.72f;
        private const float ChamsThinOutlineVisibleAlpha = 0.96f;
        private const float ChamsThinOutlineSurfaceBias = 0.0005f;

        private struct ChamsOutlineEdgeInfo
        {
            public int A;
            public int B;
            public int FaceCount;
            public bool HasFront;
            public bool HasBack;
        }

        // Fallback for imported meshes whose CPU copy was discarded (Read/Write off).
        // The hull is built from the world bounds of all failed renderers in one
        // character group, so the result remains a single thin screen-space contour
        // rather than a filled mesh or dozens of small boxes.
        private struct ChamsProjectedBoundsPoint
        {
            public Vector3 Screen;
            public Vector3 World;
        }

        private struct ChamsOutlineBound
        {
            public Bounds Bounds;
            public Matrix4x4 LocalToWorld;
        }

        private static ModuleBuilder chamsVertexReadbackModule;
        private static readonly Dictionary<long, Type> chamsVertexReadbackTypes =
            new Dictionary<long, Type>(16);

        private sealed class ChamsOutlineMeshCache
        {
            public Renderer Renderer;
            public SkinnedMeshRenderer SkinnedRenderer;
            public Mesh SourceMesh;
            public Mesh BakedMesh;
            public Mesh RibbonMesh;
            public bool StaticGpuReadbackAttempted;
            public bool StaticGpuReadbackSucceeded;
            public readonly List<Vector3> VertexScratch = new List<Vector3>(512);
            public readonly List<int> TriangleScratch = new List<int>(1024);
            public readonly List<int> CanonicalVertexIds = new List<int>(512);
            public readonly List<Vector3> CanonicalPositions = new List<Vector3>(512);
            public readonly List<Vector3> RibbonVertices = new List<Vector3>(1024);
            public readonly List<int> RibbonTriangles = new List<int>(1536);
            public readonly Dictionary<Vector3, int> WeldedPositions = new Dictionary<Vector3, int>(512);
            public readonly Dictionary<ulong, ChamsOutlineEdgeInfo> Edges = new Dictionary<ulong, ChamsOutlineEdgeInfo>(1024);
            public Color32[] WhiteRibbonColors;
            public float LastBuildTime = -1f;
        }

        private readonly Dictionary<Material, Color> chamsAppliedColors =
            new Dictionary<Material, Color>(8);
        private readonly List<ChamsOutlineBound> chamsOutlineBoundsScratch = new List<ChamsOutlineBound>(128);
        private readonly List<ChamsProjectedBoundsPoint> chamsOutlineProjectedScratch =
            new List<ChamsProjectedBoundsPoint>(1024);
        private readonly List<ChamsProjectedBoundsPoint> chamsOutlineUniqueScratch =
            new List<ChamsProjectedBoundsPoint>(1024);
        private readonly List<ChamsProjectedBoundsPoint> chamsOutlineHullScratch =
            new List<ChamsProjectedBoundsPoint>(1024);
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
        private readonly List<Renderer> playerChamsRendererScratch = new List<Renderer>(32);
        private readonly HashSet<Renderer> playerChamsRendererSet = new HashSet<Renderer>();
        private readonly Dictionary<LODGroup, ChamsLodTarget> playerChamsLodTargets =
            new Dictionary<LODGroup, ChamsLodTarget>();
        private readonly HashSet<LODGroup> playerChamsLodSeen = new HashSet<LODGroup>();
        private readonly List<LODGroup> playerChamsLodScratch = new List<LODGroup>(8);
        private readonly List<LODGroup> playerChamsLodStale = new List<LODGroup>(8);
        private float playerChamsRendererTimer;
        private float playerChamsRetryTimer;
        private float playerOutlineDiagnosticTimer;
        private int playerChamsCachedPlayerCount = -1;
        private bool playerChamsShaderMissingReported;
        private bool playerChamsRuntimeErrorReported;
        private Material playerChamsOutlineHiddenMaterial;
        private Material playerChamsOutlineVisibleMaterial;
        private Material playerChamsOutlineHiddenMirroredMaterial;
        private Material playerChamsOutlineVisibleMirroredMaterial;
        private readonly Dictionary<Renderer, ChamsOutlineMeshCache> playerChamsOutlineMeshes =
            new Dictionary<Renderer, ChamsOutlineMeshCache>(64);
        private readonly HashSet<Renderer> playerChamsOutlineSeen = new HashSet<Renderer>();
        private readonly List<Renderer> playerChamsOutlineStale = new List<Renderer>(16);
        private readonly List<ChamsOutlineMeshCache> playerChamsOutlineFrame =
            new List<ChamsOutlineMeshCache>(64);
        private readonly List<ChamsOutlineMeshCache> playerChamsBoundsOutlineMeshes =
            new List<ChamsOutlineMeshCache>(16);

        /// <summary>
        /// Called once per frame from LateUpdate (after the game has finished moving
        /// and animating characters). Owns the whole chams lifecycle.
        /// </summary>
        private void UpdatePlayerChams()
        {
            if ((!playerChams && !playerChamsThinOutline) || authorization == null || !authorization.IsAuthorized)
            {
                if (playerChamsCommandBuffer != null || playerChamsTargets.Count > 0 ||
                    playerChamsLodTargets.Count > 0 || playerChamsOutlineMeshes.Count > 0)
                    CleanupPlayerChams();
                return;
            }

            if (!playerChamsThinOutline &&
                (playerChamsOutlineMeshes.Count > 0 || playerChamsBoundsOutlineMeshes.Count > 0))
            {
                ReleaseChamsOutlineMeshes(playerChamsOutlineMeshes);
                ReleaseChamsBoundsOutlineCaches(playerChamsBoundsOutlineMeshes);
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

            bool needsOutline = playerChamsThinOutline;
            if (playerChamsHiddenMaterial != null && playerChamsVisibleMaterial != null &&
                (!needsOutline || (playerChamsOutlineHiddenMaterial != null && playerChamsOutlineVisibleMaterial != null)))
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

            if (needsOutline && playerChamsOutlineHiddenMaterial == null)
                playerChamsOutlineHiddenMaterial = CreateChamsOutlineMaterial(
                    shader, CompareFunction.Greater, 0f, 3003, "Insightware Player Thin Outline (Hidden)", CullMode.Off);

            if (needsOutline && playerChamsOutlineVisibleMaterial == null)
                playerChamsOutlineVisibleMaterial = CreateChamsOutlineMaterial(
                    shader, CompareFunction.LessEqual, 0f, 3004, "Insightware Player Thin Outline (Visible)", CullMode.Off);
            if (needsOutline && playerChamsOutlineHiddenMirroredMaterial == null)
                playerChamsOutlineHiddenMirroredMaterial = CreateChamsOutlineMaterial(
                    shader, CompareFunction.Greater, 0f, 3003, "Insightware Player Thin Outline Mirrored (Hidden)", CullMode.Off);
            if (needsOutline && playerChamsOutlineVisibleMirroredMaterial == null)
                playerChamsOutlineVisibleMirroredMaterial = CreateChamsOutlineMaterial(
                    shader, CompareFunction.LessEqual, 0f, 3004, "Insightware Player Thin Outline Mirrored (Visible)", CullMode.Off);

            return playerChamsHiddenMaterial != null && playerChamsVisibleMaterial != null &&
                   (!needsOutline || (playerChamsOutlineHiddenMaterial != null && playerChamsOutlineVisibleMaterial != null &&
                    playerChamsOutlineHiddenMirroredMaterial != null && playerChamsOutlineVisibleMirroredMaterial != null));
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

        private static Material CreateChamsOutlineMaterial(
            Shader shader,
            CompareFunction zTest,
            float zBias,
            int renderQueue,
            string materialName,
            CullMode cullMode)
        {
            Material material = CreatePlayerChamsMaterial(shader, zTest, zBias, renderQueue);
            if (material == null)
                return null;

            // The outline geometry consists of camera-facing ribbon quads, so both
            // sides must render regardless of mesh winding or mirrored transforms.
            material.SetInt("_Cull", (int)cullMode);
            material.name = materialName;
            return material;
        }

        private static Color MakeThinOutlineColor(Color source, float alpha)
        {
            Color color = Color.Lerp(source, Color.white, 0.16f);
            color.a = alpha;
            return color;
        }

        private void ApplyPlayerChamsColors()
        {
            float alpha = Mathf.Clamp01(playerChamsOpacity);

            Color hidden = playerChamsHiddenColor;
            hidden.a = alpha;
            ApplyChamsColor(playerChamsHiddenMaterial, hidden);

            Color visible = playerChamsVisibleColor;
            visible.a = alpha;
            ApplyChamsColor(playerChamsVisibleMaterial, visible);

            Color outlineHidden = MakeThinOutlineColor(playerChamsHiddenColor, ChamsThinOutlineHiddenAlpha);
            Color outlineVisible = MakeThinOutlineColor(playerChamsVisibleColor, ChamsThinOutlineVisibleAlpha);
            ApplyChamsColor(playerChamsOutlineHiddenMaterial, outlineHidden);
            ApplyChamsColor(playerChamsOutlineVisibleMaterial, outlineVisible);
            ApplyChamsColor(playerChamsOutlineHiddenMirroredMaterial, outlineHidden);
            ApplyChamsColor(playerChamsOutlineVisibleMirroredMaterial, outlineVisible);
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

            playerChamsOutlineSeen.Clear();
            for (int i = 0; i < playerChamsTargets.Count; i++)
            {
                Renderer renderer = playerChamsTargets[i].Renderer;
                if (renderer != null)
                    playerChamsOutlineSeen.Add(renderer);
            }
            PruneChamsOutlineMeshes(playerChamsOutlineMeshes, playerChamsOutlineSeen, playerChamsOutlineStale);
        }

        private void CollectPlayerChamsRenderers(PlayerAvatar owner, Transform root)
        {
            if (root == null)
                return;

            playerChamsRendererScratch.Clear();
            root.GetComponentsInChildren(true, playerChamsRendererScratch);

            int groupId = playerChamsGroupCounter++;
            int firstIndex = playerChamsTargets.Count;

            for (int i = 0; i < playerChamsRendererScratch.Count; i++)
            {
                Renderer renderer = playerChamsRendererScratch[i];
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

            playerChamsRendererScratch.Clear();
        }

        private void CollectPlayerChamsLodGroups(PlayerAvatar owner, Transform root)
        {
            if (owner == null || root == null)
                return;

            playerChamsLodScratch.Clear();
            root.GetComponentsInChildren(true, playerChamsLodScratch);

            for (int i = 0; i < playerChamsLodScratch.Count; i++)
            {
                LODGroup group = playerChamsLodScratch[i];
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

            playerChamsLodScratch.Clear();
        }

        private void UpdatePlayerChamsLodFallback(Camera camera)
        {
            if (camera == null || playerChamsLodTargets.Count == 0)
                return;

            Vector3 cameraPosition = camera.transform.position;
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

            bool drawFill = playerChams && playerChamsHiddenMaterial != null && playerChamsVisibleMaterial != null;
            // Use only the depth-tested visible silhouette pass. The Greater-depth
            // pass also renders the far side of the hull through the model itself,
            // which makes the entire model look filled instead of outlined.
            bool drawOutline = playerChamsThinOutline && playerChamsOutlineHiddenMaterial != null &&
                               playerChamsOutlineVisibleMaterial != null;
            if (!drawFill && !drawOutline)
                return;

            bool drawVisible = playerChamsShowVisible;
            Vector3 cameraPosition = camera.transform.position;
            float maxDistance = Mathf.Clamp(playerChamsMaxDistance, 100f, 3000f);
            float maxDistanceSqr = maxDistance * maxDistance;
            EnsureChamsFrustum(camera);

            // Pass 1: the original Chams fill. It is skipped completely when only
            // Thin Outline is enabled, leaving the old fill path unchanged.
            if (drawFill)
            {
                int lastGroup = -1;
                bool groupVisible = false;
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
                        }
                    }

                    if (!groupVisible)
                        continue;

                    Renderer renderer = target.Renderer;
                    if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy)
                        continue;

                    int liveSubMeshCount = GetPlayerChamsSubMeshCount(renderer);
                    int subMeshCount = Mathf.Min(target.SubMeshCount, liveSubMeshCount);
                    for (int sub = 0; sub < subMeshCount; sub++)
                    {
                        buffer.DrawRenderer(renderer, playerChamsHiddenMaterial, sub, 0);
                        if (drawVisible)
                            buffer.DrawRenderer(renderer, playerChamsVisibleMaterial, sub, 0);
                    }
                }
            }

            // Pass 2: build a true mesh silhouette and submit its ribbons twice:
            // Greater draws only edges behind the scene depth (x-ray), while LEqual
            // draws edges visible to the camera. Unlike a hull fill, these are lines.
            int outlinePrepared = 0;
            int outlinePrepareFailed = 0;
            int outlineBoundsGroups = 0;
            int outlineSubmitted = 0;
            int outlineSegments = 0;
            int outlineBoundsSegments = 0;
            List<ChamsOutlineMeshCache> outlineFrame = playerChamsOutlineFrame;
            outlineFrame.Clear();

            if (drawOutline)
            {
                int count = playerChamsTargets.Count;
                int groupStart = 0;
                while (groupStart < count)
                {
                    int groupId = playerChamsTargets[groupStart].Group;
                    int groupEnd = groupStart + 1;
                    while (groupEnd < count && playerChamsTargets[groupEnd].Group == groupId)
                        groupEnd++;

                    ChamsRenderTarget groupTarget = playerChamsTargets[groupStart];
                    PlayerAvatar owner = groupTarget.Owner;
                    bool groupVisible = false;
                    if (owner != null && owner.gameObject.activeInHierarchy)
                    {
                        Vector3 center = owner.transform.position;
                        float distanceSqr = (center - cameraPosition).sqrMagnitude;
                        // Uses the same Range slider as Player Chams; there is no separate outline range.
                        groupVisible = distanceSqr <= maxDistanceSqr &&
                                       ChamsGroupInFrustum(center, groupTarget.Radius, distanceSqr);
                    }

                    if (groupVisible)
                    {
                        chamsOutlineBoundsScratch.Clear();
                        for (int i = groupStart; i < groupEnd; i++)
                        {
                            ChamsRenderTarget target = playerChamsTargets[i];
                            Renderer renderer = target.Renderer;
                            if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy)
                                continue;

                            ChamsOutlineMeshCache cache;
                            if (TryPrepareChamsOutlineMesh(playerChamsOutlineMeshes, renderer, out cache) &&
                                BuildChamsSilhouetteRibbon(cache, renderer, camera))
                            {
                                outlinePrepared++;
                                outlineSegments += cache.RibbonTriangles.Count / 6;
                                outlineFrame.Add(cache);
                            }
                            else
                            {
                                outlinePrepareFailed++;
                                AddChamsOutlineBounds(renderer, chamsOutlineBoundsScratch);
                            }
                        }

                        if (chamsOutlineBoundsScratch.Count > 0)
                        {
                            ChamsOutlineMeshCache boundsCache = GetChamsBoundsOutlineCache(
                                playerChamsBoundsOutlineMeshes, groupId);
                            if (BuildChamsBoundsSilhouetteRibbon(boundsCache, chamsOutlineBoundsScratch, camera))
                            {
                                outlineBoundsGroups++;
                                int segments = boundsCache.RibbonTriangles.Count / 6;
                                outlineBoundsSegments += segments;
                                outlineSegments += segments;
                                outlineFrame.Add(boundsCache);
                            }
                        }
                    }

                    groupStart = groupEnd;
                }
            }

            // Draw all occluded edges first, then visible edges. This prevents a
            // hidden contour from being drawn over a nearer visible player's rim.
            for (int i = 0; i < outlineFrame.Count; i++)
            {
                Mesh ribbon = outlineFrame[i].RibbonMesh;
                if (ribbon == null || ribbon.vertexCount == 0)
                    continue;
                buffer.DrawMesh(ribbon, Matrix4x4.identity, playerChamsOutlineHiddenMaterial, 0, 0);
                outlineSubmitted++;
            }
            for (int i = 0; i < outlineFrame.Count; i++)
            {
                Mesh ribbon = outlineFrame[i].RibbonMesh;
                if (ribbon == null || ribbon.vertexCount == 0)
                    continue;
                buffer.DrawMesh(ribbon, Matrix4x4.identity, playerChamsOutlineVisibleMaterial, 0, 0);
                outlineSubmitted++;
            }

            if (drawOutline && Time.unscaledTime >= playerOutlineDiagnosticTimer)
            {
                playerOutlineDiagnosticTimer = Time.unscaledTime + 3f;
                UnityEngine.Debug.Log("[ThinOutline] Players: targets=" + playerChamsTargets.Count +
                    ", prepared=" + outlinePrepared + ", prepareFailed=" + outlinePrepareFailed +
                    ", silhouetteSegments=" + outlineSegments + ", drawCommands=" + outlineSubmitted +
                    ", boundsFallbackGroups=" + outlineBoundsGroups +
                    ", boundsFallbackSegments=" + outlineBoundsSegments +
                    ", range=" + Mathf.Clamp(playerChamsMaxDistance, 100f, 3000f).ToString("0") + "m" +
                    ", mode=visible+through-walls-silhouette");
            }
        }

        private bool TryPrepareChamsOutlineMesh(
            Dictionary<Renderer, ChamsOutlineMeshCache> caches,
            Renderer renderer,
            out ChamsOutlineMeshCache cache)
        {
            cache = null;
            if (renderer == null)
                return false;

            SkinnedMeshRenderer skinned = renderer as SkinnedMeshRenderer;
            Mesh sourceMesh = null;
            if (skinned != null)
            {
                sourceMesh = skinned.sharedMesh;
            }
            else
            {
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
                    if (filter != null)
                        sourceMesh = filter.sharedMesh;
                }
            }

            if (sourceMesh == null || sourceMesh.vertexCount <= 0 || sourceMesh.subMeshCount <= 0)
                return false;

            // Unreadable static meshes are not rejected here: their renderer bounds
            // are collected by the group fallback in Record*ChamsCommands. Readable
            // meshes and SkinnedMeshRenderer.BakeMesh still use exact triangle edges.

            if (!caches.TryGetValue(renderer, out cache) || cache == null || cache.SourceMesh != sourceMesh)
            {
                if (cache != null)
                    DestroyChamsOutlineMeshCache(cache);

                cache = CreateChamsOutlineMeshCache(renderer, skinned, sourceMesh);
                if (cache == null)
                {
                    caches.Remove(renderer);
                    return false;
                }
                caches[renderer] = cache;
            }

            if (cache.SkinnedRenderer != null)
                return cache.BakedMesh != null;

            if (cache.SourceMesh.isReadable)
                return true;

            // Read the GPU vertex/index buffers once for imported meshes with Read/Write
            // disabled. This preserves the real silhouette without changing import settings.
            if (!cache.StaticGpuReadbackAttempted)
            {
                cache.StaticGpuReadbackAttempted = true;
                cache.StaticGpuReadbackSucceeded = TryCreateReadableChamsMeshCopy(cache);
            }

            return cache.StaticGpuReadbackSucceeded && cache.BakedMesh != null;
        }

        private static ChamsOutlineMeshCache CreateChamsOutlineMeshCache(
            Renderer renderer,
            SkinnedMeshRenderer skinned,
            Mesh sourceMesh)
        {
            if (renderer == null || sourceMesh == null)
                return null;

            ChamsOutlineMeshCache cache = new ChamsOutlineMeshCache
            {
                Renderer = renderer,
                SkinnedRenderer = skinned,
                SourceMesh = sourceMesh,
                RibbonMesh = new Mesh
                {
                    name = "Insightware Thin Outline Silhouette",
                    hideFlags = HideFlags.HideAndDontSave,
                    indexFormat = IndexFormat.UInt32
                }
            };
            cache.RibbonMesh.MarkDynamic();

            if (skinned != null || !sourceMesh.isReadable)
            {
                cache.BakedMesh = new Mesh
                {
                    name = skinned != null
                        ? "Insightware Thin Outline Bake"
                        : "Insightware Thin Outline GPU Readback",
                    hideFlags = HideFlags.HideAndDontSave,
                    indexFormat = sourceMesh.indexFormat
                };
                cache.BakedMesh.MarkDynamic();
            }

            return cache;
        }

        private static Type GetChamsVertexReadbackType(int stride, int positionOffset)
        {
            if (stride <= 0 || positionOffset < 0 || positionOffset + 12 > stride)
                return null;

            long key = ((long)stride << 32) | (uint)positionOffset;
            Type cached;
            if (chamsVertexReadbackTypes.TryGetValue(key, out cached))
                return cached;

            try
            {
                if (chamsVertexReadbackModule == null)
                {
                    AssemblyName assemblyName = new AssemblyName("Insightware.MeshReadbackTypes");
                    AssemblyBuilder assembly = AppDomain.CurrentDomain.DefineDynamicAssembly(
                        assemblyName, AssemblyBuilderAccess.Run);
                    chamsVertexReadbackModule = assembly.DefineDynamicModule("MeshReadback");
                }

                TypeBuilder builder = chamsVertexReadbackModule.DefineType(
                    "IWVertexStride" + stride + "Offset" + positionOffset,
                    TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.ExplicitLayout,
                    typeof(ValueType),
                    PackingSize.Size4,
                    stride);

                FieldBuilder position = builder.DefineField(
                    "Position", typeof(Vector3), FieldAttributes.Public);
                position.SetOffset(positionOffset);
                cached = builder.CreateType();
                chamsVertexReadbackTypes[key] = cached;
                return cached;
            }
            catch
            {
                return null;
            }
        }

        private static bool TryCreateReadableChamsMeshCopy(ChamsOutlineMeshCache cache)
        {
            if (cache == null || cache.SourceMesh == null || cache.BakedMesh == null)
                return false;

            Mesh source = cache.SourceMesh;
            if (source.isReadable)
                return true;

            GraphicsBuffer vertexBuffer = null;
            GraphicsBuffer indexBuffer = null;
            try
            {
                if (!source.HasVertexAttribute(VertexAttribute.Position) ||
                    source.indexFormat != IndexFormat.UInt16 && source.indexFormat != IndexFormat.UInt32)
                    return false;

                int stream = source.GetVertexAttributeStream(VertexAttribute.Position);
                int offset = source.GetVertexAttributeOffset(VertexAttribute.Position);
                int stride = stream >= 0 ? source.GetVertexBufferStride(stream) : 0;
                VertexAttributeFormat format = source.GetVertexAttributeFormat(VertexAttribute.Position);
                int dimension = source.GetVertexAttributeDimension(VertexAttribute.Position);
                int vertexCount = source.vertexCount;

                // Unity character and REPO prop meshes use Float32 position data.
                // Unsupported packed formats fall back to their renderer bounds below.
                if (stream < 0 || offset < 0 || stride <= 0 || dimension < 3 ||
                    format != VertexAttributeFormat.Float32 || vertexCount <= 0 || vertexCount > 250000)
                    return false;

                Type elementType = GetChamsVertexReadbackType(stride, offset);
                if (elementType == null || Marshal.SizeOf(elementType) != stride)
                    return false;

                vertexBuffer = source.GetVertexBuffer(stream);
                if (vertexBuffer == null || !vertexBuffer.IsValid() || vertexBuffer.count < vertexCount)
                    return false;

                Array rawVertices = Array.CreateInstance(elementType, vertexCount);
                vertexBuffer.GetData(rawVertices);

                cache.VertexScratch.Clear();
                cache.VertexScratch.Capacity = Math.Max(cache.VertexScratch.Capacity, vertexCount);
                GCHandle pin = GCHandle.Alloc(rawVertices, GCHandleType.Pinned);
                try
                {
                    IntPtr baseAddress = pin.AddrOfPinnedObject();
                    for (int i = 0; i < vertexCount; i++)
                    {
                        IntPtr positionAddress = IntPtr.Add(baseAddress, i * stride + offset);
                        cache.VertexScratch.Add(Marshal.PtrToStructure<Vector3>(positionAddress));
                    }
                }
                finally
                {
                    if (pin.IsAllocated)
                        pin.Free();
                }

                indexBuffer = source.GetIndexBuffer();
                if (indexBuffer == null || !indexBuffer.IsValid() ||
                    indexBuffer.stride != 2 && indexBuffer.stride != 4)
                    return false;

                cache.BakedMesh.Clear(false);
                cache.BakedMesh.indexFormat = source.indexFormat;
                cache.BakedMesh.SetVertices(cache.VertexScratch);
                cache.BakedMesh.subMeshCount = source.subMeshCount;

                if (indexBuffer.stride == 2)
                {
                    ushort[] rawIndices = new ushort[indexBuffer.count];
                    indexBuffer.GetData(rawIndices);
                    for (int sub = 0; sub < source.subMeshCount; sub++)
                    {
                        SubMeshDescriptor descriptor = source.GetSubMesh(sub);
                        cache.TriangleScratch.Clear();
                        if (descriptor.topology == MeshTopology.Triangles &&
                            descriptor.indexStart >= 0 && descriptor.indexCount >= 3 &&
                            descriptor.indexStart + descriptor.indexCount <= rawIndices.Length)
                        {
                            for (int i = 0; i < descriptor.indexCount; i++)
                            {
                                int index = rawIndices[descriptor.indexStart + i] + descriptor.baseVertex;
                                if (index < 0 || index >= vertexCount)
                                    return false;
                                cache.TriangleScratch.Add(index);
                            }
                            cache.BakedMesh.SetIndices(
                                cache.TriangleScratch, MeshTopology.Triangles, sub, false);
                        }
                        else
                        {
                            cache.BakedMesh.SetIndices(new int[0], MeshTopology.Triangles, sub, false);
                        }
                    }
                }
                else
                {
                    uint[] rawIndices = new uint[indexBuffer.count];
                    indexBuffer.GetData(rawIndices);
                    for (int sub = 0; sub < source.subMeshCount; sub++)
                    {
                        SubMeshDescriptor descriptor = source.GetSubMesh(sub);
                        cache.TriangleScratch.Clear();
                        if (descriptor.topology == MeshTopology.Triangles &&
                            descriptor.indexStart >= 0 && descriptor.indexCount >= 3 &&
                            descriptor.indexStart + descriptor.indexCount <= rawIndices.Length)
                        {
                            for (int i = 0; i < descriptor.indexCount; i++)
                            {
                                long indexLong = (long)rawIndices[descriptor.indexStart + i] + descriptor.baseVertex;
                                if (indexLong < 0 || indexLong >= vertexCount)
                                    return false;
                                cache.TriangleScratch.Add((int)indexLong);
                            }
                            cache.BakedMesh.SetIndices(
                                cache.TriangleScratch, MeshTopology.Triangles, sub, false);
                        }
                        else
                        {
                            cache.BakedMesh.SetIndices(new int[0], MeshTopology.Triangles, sub, false);
                        }
                    }
                }

                cache.BakedMesh.bounds = source.bounds;
                return cache.BakedMesh.vertexCount == vertexCount && cache.BakedMesh.subMeshCount > 0;
            }
            catch
            {
                try { cache.BakedMesh.Clear(false); }
                catch { }
                return false;
            }
            finally
            {
                if (vertexBuffer != null)
                {
                    try { vertexBuffer.Release(); }
                    catch { }
                }
                if (indexBuffer != null)
                {
                    try { indexBuffer.Release(); }
                    catch { }
                }
            }
        }

        private static void AddChamsOutlineEdge(
            ChamsOutlineMeshCache cache,
            int a,
            int b,
            bool frontFacing)
        {
            if (a == b)
                return;
            if (a > b)
            {
                int swap = a;
                a = b;
                b = swap;
            }

            ulong key = ((ulong)(uint)a << 32) | (uint)b;
            ChamsOutlineEdgeInfo edge;
            if (!cache.Edges.TryGetValue(key, out edge))
            {
                edge.A = a;
                edge.B = b;
                edge.FaceCount = 0;
                edge.HasFront = false;
                edge.HasBack = false;
            }

            edge.FaceCount++;
            if (frontFacing)
                edge.HasFront = true;
            else
                edge.HasBack = true;
            cache.Edges[key] = edge;
        }

        private static float ChamsWorldUnitsPerPixel(Camera camera, float depth)
        {
            float pixelHeight = Mathf.Max(1f, camera.pixelHeight);
            if (camera.orthographic)
                return (camera.orthographicSize * 2f) / pixelHeight;

            float tanHalfFov = Mathf.Tan(camera.fieldOfView * 0.5f * Mathf.Deg2Rad);
            return (Mathf.Max(camera.nearClipPlane, depth) * 2f * tanHalfFov) / pixelHeight;
        }

        private static void AddChamsOutlineRibbonSegment(
            ChamsOutlineMeshCache cache,
            Camera camera,
            Vector3 a,
            Vector3 b)
        {
            Vector3 screenA = camera.WorldToScreenPoint(a);
            Vector3 screenB = camera.WorldToScreenPoint(b);
            if (screenA.z <= camera.nearClipPlane || screenB.z <= camera.nearClipPlane)
                return;

            Vector2 delta = new Vector2(screenB.x - screenA.x, screenB.y - screenA.y);
            float length = delta.magnitude;
            if (length < 0.35f)
                return;

            Vector2 perpendicular = new Vector2(-delta.y / length, delta.x / length);
            float halfWidth = ChamsThinOutlinePixelWidth * 0.5f;
            Vector3 cameraRight = camera.transform.right;
            Vector3 cameraUp = camera.transform.up;
            Vector3 cameraForward = camera.transform.forward;

            Vector3 offsetA =
                cameraRight * (perpendicular.x * halfWidth * ChamsWorldUnitsPerPixel(camera, screenA.z)) +
                cameraUp * (perpendicular.y * halfWidth * ChamsWorldUnitsPerPixel(camera, screenA.z));
            Vector3 offsetB =
                cameraRight * (perpendicular.x * halfWidth * ChamsWorldUnitsPerPixel(camera, screenB.z)) +
                cameraUp * (perpendicular.y * halfWidth * ChamsWorldUnitsPerPixel(camera, screenB.z));

            // Extend both ends by half a pixel. Adjacent contour segments then overlap
            // at corners instead of leaving tiny gaps or looking like dotted strokes.
            Vector3 tangentA =
                (cameraRight * (delta.x / length) + cameraUp * (delta.y / length)) *
                (halfWidth * ChamsWorldUnitsPerPixel(camera, screenA.z));
            Vector3 tangentB =
                (cameraRight * (delta.x / length) + cameraUp * (delta.y / length)) *
                (halfWidth * ChamsWorldUnitsPerPixel(camera, screenB.z));

            // A tiny camera-facing bias avoids z-fighting on visible silhouette edges.
            a -= tangentA + cameraForward * ChamsThinOutlineSurfaceBias;
            b += tangentB - cameraForward * ChamsThinOutlineSurfaceBias;

            int first = cache.RibbonVertices.Count;
            cache.RibbonVertices.Add(a + offsetA);
            cache.RibbonVertices.Add(b + offsetB);
            cache.RibbonVertices.Add(b - offsetB);
            cache.RibbonVertices.Add(a - offsetA);

            cache.RibbonTriangles.Add(first);
            cache.RibbonTriangles.Add(first + 1);
            cache.RibbonTriangles.Add(first + 2);
            cache.RibbonTriangles.Add(first);
            cache.RibbonTriangles.Add(first + 2);
            cache.RibbonTriangles.Add(first + 3);
        }

        private static bool BuildChamsSilhouetteRibbon(
            ChamsOutlineMeshCache cache,
            Renderer renderer,
            Camera camera)
        {
            if (cache == null || renderer == null || camera == null || cache.RibbonMesh == null)
                return false;

            // Rebuild at 30 Hz rather than every render frame. The camera-facing
            // ribbon is re-used between updates, keeping the feature lightweight.
            if (cache.LastBuildTime >= 0f &&
                Time.unscaledTime - cache.LastBuildTime < (1f / 30f) &&
                cache.RibbonMesh.vertexCount > 0)
                return true;

            if (cache.SkinnedRenderer != null)
            {
                try { cache.SkinnedRenderer.BakeMesh(cache.BakedMesh); }
                catch { return false; }
            }

            Mesh mesh = cache.SkinnedRenderer != null || cache.StaticGpuReadbackSucceeded
                ? cache.BakedMesh
                : cache.SourceMesh;
            if (mesh == null || !mesh.isReadable || mesh.vertexCount <= 0 || mesh.subMeshCount <= 0)
                return false;

            cache.VertexScratch.Clear();
            cache.TriangleScratch.Clear();
            cache.CanonicalVertexIds.Clear();
            cache.CanonicalPositions.Clear();
            cache.WeldedPositions.Clear();
            cache.Edges.Clear();
            cache.RibbonVertices.Clear();
            cache.RibbonTriangles.Clear();

            try { mesh.GetVertices(cache.VertexScratch); }
            catch { return false; }
            if (cache.VertexScratch.Count != mesh.vertexCount)
                return false;

            // Weld exact duplicate positions. Game meshes often split vertices at UV
            // seams; treating those as one geometric point prevents false inner lines.
            for (int i = 0; i < cache.VertexScratch.Count; i++)
            {
                Vector3 position = cache.VertexScratch[i];
                int canonical;
                if (!cache.WeldedPositions.TryGetValue(position, out canonical))
                {
                    canonical = cache.CanonicalPositions.Count;
                    cache.WeldedPositions.Add(position, canonical);
                    cache.CanonicalPositions.Add(position);
                }
                cache.CanonicalVertexIds.Add(canonical);
            }

            Matrix4x4 localToWorld = renderer.localToWorldMatrix;
            Vector3 cameraPosition = camera.transform.position;
            for (int sub = 0; sub < mesh.subMeshCount; sub++)
            {
                if (mesh.GetTopology(sub) != MeshTopology.Triangles)
                    continue;

                cache.TriangleScratch.Clear();
                try { mesh.GetTriangles(cache.TriangleScratch, sub); }
                catch { return false; }

                for (int tri = 0; tri + 2 < cache.TriangleScratch.Count; tri += 3)
                {
                    int ia = cache.TriangleScratch[tri];
                    int ib = cache.TriangleScratch[tri + 1];
                    int ic = cache.TriangleScratch[tri + 2];
                    if (ia < 0 || ib < 0 || ic < 0 ||
                        ia >= cache.VertexScratch.Count || ib >= cache.VertexScratch.Count ||
                        ic >= cache.VertexScratch.Count)
                        continue;

                    Vector3 a = localToWorld.MultiplyPoint3x4(cache.VertexScratch[ia]);
                    Vector3 b = localToWorld.MultiplyPoint3x4(cache.VertexScratch[ib]);
                    Vector3 c = localToWorld.MultiplyPoint3x4(cache.VertexScratch[ic]);
                    Vector3 normal = Vector3.Cross(b - a, c - a);
                    if (normal.sqrMagnitude < 0.00000001f)
                        continue;

                    bool frontFacing = Vector3.Dot(normal, cameraPosition - (a + b + c) / 3f) > 0.000001f;
                    AddChamsOutlineEdge(cache, cache.CanonicalVertexIds[ia], cache.CanonicalVertexIds[ib], frontFacing);
                    AddChamsOutlineEdge(cache, cache.CanonicalVertexIds[ib], cache.CanonicalVertexIds[ic], frontFacing);
                    AddChamsOutlineEdge(cache, cache.CanonicalVertexIds[ic], cache.CanonicalVertexIds[ia], frontFacing);
                }
            }

            foreach (KeyValuePair<ulong, ChamsOutlineEdgeInfo> pair in cache.Edges)
            {
                ChamsOutlineEdgeInfo edge = pair.Value;
                bool silhouette = edge.HasFront && edge.HasBack;
                bool openFrontBoundary = edge.FaceCount == 1 && edge.HasFront;
                if (!silhouette && !openFrontBoundary)
                    continue;
                if (edge.A < 0 || edge.B < 0 ||
                    edge.A >= cache.CanonicalPositions.Count || edge.B >= cache.CanonicalPositions.Count)
                    continue;

                Vector3 a = localToWorld.MultiplyPoint3x4(cache.CanonicalPositions[edge.A]);
                Vector3 b = localToWorld.MultiplyPoint3x4(cache.CanonicalPositions[edge.B]);
                AddChamsOutlineRibbonSegment(cache, camera, a, b);
            }

            bool finalized = FinalizeChamsOutlineRibbon(cache);
            cache.LastBuildTime = Time.unscaledTime;
            return finalized;
        }

        private static int CompareChamsProjectedBoundsPoint(
            ChamsProjectedBoundsPoint a,
            ChamsProjectedBoundsPoint b)
        {
            int x = a.Screen.x.CompareTo(b.Screen.x);
            if (x != 0) return x;
            int y = a.Screen.y.CompareTo(b.Screen.y);
            if (y != 0) return y;
            return a.Screen.z.CompareTo(b.Screen.z);
        }

        private static float ChamsCross2D(
            ChamsProjectedBoundsPoint a,
            ChamsProjectedBoundsPoint b,
            ChamsProjectedBoundsPoint c)
        {
            return (b.Screen.x - a.Screen.x) * (c.Screen.y - a.Screen.y) -
                   (b.Screen.y - a.Screen.y) * (c.Screen.x - a.Screen.x);
        }

        private static void AddChamsOutlineBounds(Renderer renderer, List<ChamsOutlineBound> bounds)
        {
            if (renderer == null || bounds == null)
                return;

            try
            {
                // MeshRenderer local bounds preserve the renderer's rotation/scale.
                // This is noticeably tighter than the already-expanded world AABB,
                // and Mesh.bounds remains available when CPU vertex data is not.
                MeshRenderer meshRenderer = renderer as MeshRenderer;
                if (meshRenderer != null)
                {
                    MeshFilter filter = meshRenderer.GetComponent<MeshFilter>();
                    Mesh sharedMesh = filter != null ? filter.sharedMesh : null;
                    if (sharedMesh != null)
                    {
                        Bounds localBounds = sharedMesh.bounds;
                        if (localBounds.extents.sqrMagnitude > 0.000001f)
                        {
                            bounds.Add(new ChamsOutlineBound
                            {
                                Bounds = localBounds,
                                LocalToWorld = renderer.localToWorldMatrix
                            });
                            return;
                        }
                    }
                }

                // Skinned renderers and other renderer types use their current world
                // bounds, which include animation/deformation and require no mesh readback.
                Bounds worldBounds = renderer.bounds;
                if (worldBounds.extents.sqrMagnitude > 0.000001f)
                {
                    bounds.Add(new ChamsOutlineBound
                    {
                        Bounds = worldBounds,
                        LocalToWorld = Matrix4x4.identity
                    });
                }
            }
            catch { }
        }

        private static ChamsOutlineMeshCache CreateChamsBoundsOutlineCache()
        {
            ChamsOutlineMeshCache cache = new ChamsOutlineMeshCache
            {
                RibbonMesh = new Mesh
                {
                    name = "Insightware Thin Outline Bounds Fallback",
                    hideFlags = HideFlags.HideAndDontSave,
                    indexFormat = IndexFormat.UInt32
                }
            };
            cache.RibbonMesh.MarkDynamic();
            return cache;
        }

        private static ChamsOutlineMeshCache GetChamsBoundsOutlineCache(
            List<ChamsOutlineMeshCache> caches,
            int groupId)
        {
            if (caches == null || groupId < 0 || groupId > 1024)
                return null;

            while (caches.Count <= groupId)
                caches.Add(CreateChamsBoundsOutlineCache());

            ChamsOutlineMeshCache cache = caches[groupId];
            if (cache == null || cache.RibbonMesh == null)
            {
                cache = CreateChamsBoundsOutlineCache();
                caches[groupId] = cache;
            }
            return cache;
        }

        private void AddProjectedChamsBoundsPoint(Vector3 world, Camera camera)
        {
            Vector3 screen = camera.WorldToScreenPoint(world);
            if (screen.z <= camera.nearClipPlane + 0.001f)
                return;

            chamsOutlineProjectedScratch.Add(new ChamsProjectedBoundsPoint
            {
                Screen = screen,
                World = world
            });
        }

        private bool BuildChamsBoundsSilhouetteRibbon(
            ChamsOutlineMeshCache cache,
            List<ChamsOutlineBound> bounds,
            Camera camera)
        {
            if (cache == null || cache.RibbonMesh == null || bounds == null ||
                bounds.Count == 0 || camera == null)
                return false;

            cache.RibbonVertices.Clear();
            cache.RibbonTriangles.Clear();
            chamsOutlineProjectedScratch.Clear();
            chamsOutlineUniqueScratch.Clear();
            chamsOutlineHullScratch.Clear();

            for (int i = 0; i < bounds.Count; i++)
            {
                ChamsOutlineBound bound = bounds[i];
                Bounds b = bound.Bounds;
                Vector3 c = b.center;
                Vector3 e = b.extents;
                Matrix4x4 localToWorld = bound.LocalToWorld;
                AddProjectedChamsBoundsPoint(localToWorld.MultiplyPoint3x4(c + new Vector3(-e.x, -e.y, -e.z)), camera);
                AddProjectedChamsBoundsPoint(localToWorld.MultiplyPoint3x4(c + new Vector3(e.x, -e.y, -e.z)), camera);
                AddProjectedChamsBoundsPoint(localToWorld.MultiplyPoint3x4(c + new Vector3(-e.x, e.y, -e.z)), camera);
                AddProjectedChamsBoundsPoint(localToWorld.MultiplyPoint3x4(c + new Vector3(e.x, e.y, -e.z)), camera);
                AddProjectedChamsBoundsPoint(localToWorld.MultiplyPoint3x4(c + new Vector3(-e.x, -e.y, e.z)), camera);
                AddProjectedChamsBoundsPoint(localToWorld.MultiplyPoint3x4(c + new Vector3(e.x, -e.y, e.z)), camera);
                AddProjectedChamsBoundsPoint(localToWorld.MultiplyPoint3x4(c + new Vector3(-e.x, e.y, e.z)), camera);
                AddProjectedChamsBoundsPoint(localToWorld.MultiplyPoint3x4(c + new Vector3(e.x, e.y, e.z)), camera);
            }

            if (chamsOutlineProjectedScratch.Count < 2)
            {
                cache.RibbonMesh.Clear(false);
                return false;
            }

            chamsOutlineProjectedScratch.Sort(CompareChamsProjectedBoundsPoint);

            // Merge near-identical projected corners. The nearest point is kept so
            // the visible pass hugs the front of the combined renderer silhouette.
            for (int i = 0; i < chamsOutlineProjectedScratch.Count; i++)
            {
                ChamsProjectedBoundsPoint point = chamsOutlineProjectedScratch[i];
                if (chamsOutlineUniqueScratch.Count > 0)
                {
                    int last = chamsOutlineUniqueScratch.Count - 1;
                    ChamsProjectedBoundsPoint previous = chamsOutlineUniqueScratch[last];
                    float dx = point.Screen.x - previous.Screen.x;
                    float dy = point.Screen.y - previous.Screen.y;
                    if (dx * dx + dy * dy < 0.04f)
                        continue;
                }
                chamsOutlineUniqueScratch.Add(point);
            }

            int pointCount = chamsOutlineUniqueScratch.Count;
            if (pointCount == 2)
            {
                AddChamsOutlineRibbonSegment(
                    cache, camera,
                    chamsOutlineUniqueScratch[0].World,
                    chamsOutlineUniqueScratch[1].World);
            }
            else if (pointCount >= 3)
            {
                // Monotonic-chain convex hull in screen space. It creates one clean
                // outer silhouette for the union of failed renderer bounds.
                List<ChamsProjectedBoundsPoint> points = chamsOutlineUniqueScratch;
                List<ChamsProjectedBoundsPoint> hull = chamsOutlineHullScratch;

                for (int i = 0; i < pointCount; i++)
                {
                    ChamsProjectedBoundsPoint point = points[i];
                    while (hull.Count >= 2 &&
                           ChamsCross2D(hull[hull.Count - 2], hull[hull.Count - 1], point) <= 0f)
                        hull.RemoveAt(hull.Count - 1);
                    hull.Add(point);
                }

                int lowerCount = hull.Count;
                for (int i = pointCount - 2; i >= 0; i--)
                {
                    ChamsProjectedBoundsPoint point = points[i];
                    while (hull.Count > lowerCount &&
                           ChamsCross2D(hull[hull.Count - 2], hull[hull.Count - 1], point) <= 0f)
                        hull.RemoveAt(hull.Count - 1);
                    hull.Add(point);
                }

                if (hull.Count > 1)
                    hull.RemoveAt(hull.Count - 1);

                for (int i = 0; i < hull.Count; i++)
                {
                    ChamsProjectedBoundsPoint a = hull[i];
                    ChamsProjectedBoundsPoint b = hull[(i + 1) % hull.Count];
                    AddChamsOutlineRibbonSegment(cache, camera, a.World, b.World);
                }
            }

            return FinalizeChamsOutlineRibbon(cache);
        }

        private static bool FinalizeChamsOutlineRibbon(ChamsOutlineMeshCache cache)
        {
            if (cache == null || cache.RibbonMesh == null || cache.RibbonTriangles.Count == 0)
            {
                if (cache != null && cache.RibbonMesh != null)
                    cache.RibbonMesh.Clear(false);
                return false;
            }

            try
            {
                cache.RibbonMesh.Clear(false);
                cache.RibbonMesh.SetVertices(cache.RibbonVertices);
                if (cache.WhiteRibbonColors == null || cache.WhiteRibbonColors.Length != cache.RibbonVertices.Count)
                {
                    cache.WhiteRibbonColors = new Color32[cache.RibbonVertices.Count];
                    for (int i = 0; i < cache.WhiteRibbonColors.Length; i++)
                        cache.WhiteRibbonColors[i] = new Color32(255, 255, 255, 255);
                }
                cache.RibbonMesh.colors32 = cache.WhiteRibbonColors;
                cache.RibbonMesh.SetTriangles(cache.RibbonTriangles, 0, false);
                cache.RibbonMesh.RecalculateBounds();
            }
            catch
            {
                cache.RibbonMesh.Clear(false);
                return false;
            }

            return cache.RibbonMesh.vertexCount > 0;
        }

        private void ReleaseChamsBoundsOutlineCaches(List<ChamsOutlineMeshCache> caches)
        {
            if (caches == null)
                return;
            for (int i = 0; i < caches.Count; i++)
                DestroyChamsOutlineMeshCache(caches[i]);
            caches.Clear();
        }

        private static void DestroyChamsOutlineMeshCache(ChamsOutlineMeshCache cache)
        {
            if (cache == null)
                return;
            if (cache.BakedMesh != null)
            {
                try { UnityEngine.Object.Destroy(cache.BakedMesh); }
                catch { }
                cache.BakedMesh = null;
            }
            if (cache.RibbonMesh != null)
            {
                try { UnityEngine.Object.Destroy(cache.RibbonMesh); }
                catch { }
                cache.RibbonMesh = null;
            }
        }

        private static void ReleaseChamsOutlineMeshes(
            Dictionary<Renderer, ChamsOutlineMeshCache> caches)
        {
            foreach (KeyValuePair<Renderer, ChamsOutlineMeshCache> pair in caches)
                DestroyChamsOutlineMeshCache(pair.Value);
            caches.Clear();
        }

        private static void PruneChamsOutlineMeshes(
            Dictionary<Renderer, ChamsOutlineMeshCache> caches,
            HashSet<Renderer> seen,
            List<Renderer> stale)
        {
            stale.Clear();
            foreach (KeyValuePair<Renderer, ChamsOutlineMeshCache> pair in caches)
            {
                if (pair.Key == null || !seen.Contains(pair.Key))
                    stale.Add(pair.Key);
            }

            for (int i = 0; i < stale.Count; i++)
            {
                Renderer renderer = stale[i];
                ChamsOutlineMeshCache cache;
                if (caches.TryGetValue(renderer, out cache))
                    DestroyChamsOutlineMeshCache(cache);
                caches.Remove(renderer);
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
            if (playerChamsOutlineHiddenMaterial != null)
            {
                try { UnityEngine.Object.Destroy(playerChamsOutlineHiddenMaterial); }
                catch { }
                playerChamsOutlineHiddenMaterial = null;
            }
            if (playerChamsOutlineVisibleMaterial != null)
            {
                try { UnityEngine.Object.Destroy(playerChamsOutlineVisibleMaterial); }
                catch { }
                playerChamsOutlineVisibleMaterial = null;
            }
            if (playerChamsOutlineHiddenMirroredMaterial != null)
            {
                try { UnityEngine.Object.Destroy(playerChamsOutlineHiddenMirroredMaterial); }
                catch { }
                playerChamsOutlineHiddenMirroredMaterial = null;
            }
            if (playerChamsOutlineVisibleMirroredMaterial != null)
            {
                try { UnityEngine.Object.Destroy(playerChamsOutlineVisibleMirroredMaterial); }
                catch { }
                playerChamsOutlineVisibleMirroredMaterial = null;
            }
            ReleaseChamsOutlineMeshes(playerChamsOutlineMeshes);
            ReleaseChamsBoundsOutlineCaches(playerChamsBoundsOutlineMeshes);
            playerChamsOutlineFrame.Clear();
            playerChamsOutlineSeen.Clear();
            playerChamsOutlineStale.Clear();

            chamsAppliedColors.Clear();
            playerChamsTargets.Clear();
            playerChamsRendererSet.Clear();
            playerChamsRendererScratch.Clear();
            playerChamsLodTargets.Clear();
            playerChamsLodSeen.Clear();
            playerChamsLodScratch.Clear();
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
        private readonly List<WorldChamsRenderTarget> worldChamsTargets =
            new List<WorldChamsRenderTarget>(256);
        private readonly List<Renderer> worldChamsRendererScratch = new List<Renderer>(64);
        private readonly HashSet<Renderer> worldChamsRendererSet = new HashSet<Renderer>();
        private readonly List<LODGroup> worldChamsLodScratch = new List<LODGroup>(32);
        private readonly HashSet<LODGroup> worldChamsLodSeen = new HashSet<LODGroup>();
        private readonly Dictionary<LODGroup, WorldChamsLodTarget> worldChamsLodTargets =
            new Dictionary<LODGroup, WorldChamsLodTarget>();
        private readonly List<LODGroup> worldChamsLodStale = new List<LODGroup>(16);
        private float worldChamsRefreshTimer;
        private float worldChamsRetryTimer;
        private float worldOutlineDiagnosticTimer;
        private bool worldChamsLastMonsterEnabled;
        private bool worldChamsLastMonsterOutlineEnabled;
        private bool worldChamsLastItemEnabled;
        private Material monsterChamsOutlineHiddenMaterial;
        private Material monsterChamsOutlineVisibleMaterial;
        private Material monsterChamsOutlineHiddenMirroredMaterial;
        private Material monsterChamsOutlineVisibleMirroredMaterial;
        private readonly Dictionary<Renderer, ChamsOutlineMeshCache> worldChamsOutlineMeshes =
            new Dictionary<Renderer, ChamsOutlineMeshCache>(128);
        private readonly HashSet<Renderer> worldChamsOutlineSeen = new HashSet<Renderer>();
        private readonly List<Renderer> worldChamsOutlineStale = new List<Renderer>(32);
        private readonly List<ChamsOutlineMeshCache> worldChamsOutlineFrame =
            new List<ChamsOutlineMeshCache>(128);
        private readonly List<ChamsOutlineMeshCache> worldChamsBoundsOutlineMeshes =
            new List<ChamsOutlineMeshCache>(32);
        private bool worldChamsShaderMissingReported;
        private bool worldChamsRuntimeErrorReported;

        private void UpdateWorldChams()
        {
            if ((!monsterChams && !monsterChamsThinOutline && !itemChams) ||
                authorization == null || !authorization.IsAuthorized)
            {
                if (worldChamsCommandBuffer != null || worldChamsTargets.Count > 0 ||
                    worldChamsLodTargets.Count > 0 || worldChamsOutlineMeshes.Count > 0)
                    CleanupWorldChams();
                return;
            }

            if (!monsterChamsThinOutline &&
                (worldChamsOutlineMeshes.Count > 0 || worldChamsBoundsOutlineMeshes.Count > 0))
            {
                ReleaseChamsOutlineMeshes(worldChamsOutlineMeshes);
                ReleaseChamsBoundsOutlineCaches(worldChamsBoundsOutlineMeshes);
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
                    worldChamsLastMonsterOutlineEnabled != monsterChamsThinOutline ||
                    worldChamsLastItemEnabled != itemChams)
                {
                    worldChamsRefreshTimer = WorldChamsRefreshInterval;
                    RebuildWorldChamsTargets();
                    worldChamsLastMonsterEnabled = monsterChams;
                    worldChamsLastMonsterOutlineEnabled = monsterChamsThinOutline;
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

            bool needsMonsterOutline = monsterChamsThinOutline;
            if (monsterChamsHiddenMaterial != null && monsterChamsVisibleMaterial != null &&
                itemChamsHiddenMaterial != null && itemChamsVisibleMaterial != null &&
                (!needsMonsterOutline || (monsterChamsOutlineHiddenMaterial != null && monsterChamsOutlineVisibleMaterial != null)))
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

            if (needsMonsterOutline && monsterChamsOutlineHiddenMaterial == null)
                monsterChamsOutlineHiddenMaterial = CreateChamsOutlineMaterial(
                    shader, CompareFunction.Greater, 0f, 3003, "Insightware Monster Thin Outline (Hidden)", CullMode.Off);

            if (needsMonsterOutline && monsterChamsOutlineVisibleMaterial == null)
                monsterChamsOutlineVisibleMaterial = CreateChamsOutlineMaterial(
                    shader, CompareFunction.LessEqual, 0f, 3004, "Insightware Monster Thin Outline (Visible)", CullMode.Off);
            if (needsMonsterOutline && monsterChamsOutlineHiddenMirroredMaterial == null)
                monsterChamsOutlineHiddenMirroredMaterial = CreateChamsOutlineMaterial(
                    shader, CompareFunction.Greater, 0f, 3003, "Insightware Monster Thin Outline Mirrored (Hidden)", CullMode.Off);
            if (needsMonsterOutline && monsterChamsOutlineVisibleMirroredMaterial == null)
                monsterChamsOutlineVisibleMirroredMaterial = CreateChamsOutlineMaterial(
                    shader, CompareFunction.LessEqual, 0f, 3004, "Insightware Monster Thin Outline Mirrored (Visible)", CullMode.Off);

            return monsterChamsHiddenMaterial != null && monsterChamsVisibleMaterial != null &&
                   itemChamsHiddenMaterial != null && itemChamsVisibleMaterial != null &&
                   (!needsMonsterOutline || (monsterChamsOutlineHiddenMaterial != null && monsterChamsOutlineVisibleMaterial != null &&
                    monsterChamsOutlineHiddenMirroredMaterial != null && monsterChamsOutlineVisibleMirroredMaterial != null));
        }

        private void ApplyWorldChamsColors()
        {
            float monsterAlpha = Mathf.Clamp01(monsterChamsOpacity);
            float itemAlpha = Mathf.Clamp01(itemChamsOpacity);

            Color color = monsterChamsHiddenColor;
            color.a = monsterAlpha;
            ApplyChamsColor(monsterChamsHiddenMaterial, color);

            color = monsterChamsVisibleColor;
            color.a = monsterAlpha;
            ApplyChamsColor(monsterChamsVisibleMaterial, color);

            color = itemChamsHiddenColor;
            color.a = itemAlpha;
            ApplyChamsColor(itemChamsHiddenMaterial, color);

            color = itemChamsVisibleColor;
            color.a = itemAlpha;
            ApplyChamsColor(itemChamsVisibleMaterial, color);

            Color monsterOutlineHidden = MakeThinOutlineColor(monsterChamsHiddenColor, ChamsThinOutlineHiddenAlpha);
            Color monsterOutlineVisible = MakeThinOutlineColor(monsterChamsVisibleColor, ChamsThinOutlineVisibleAlpha);
            ApplyChamsColor(monsterChamsOutlineHiddenMaterial, monsterOutlineHidden);
            ApplyChamsColor(monsterChamsOutlineVisibleMaterial, monsterOutlineVisible);
            ApplyChamsColor(monsterChamsOutlineHiddenMirroredMaterial, monsterOutlineHidden);
            ApplyChamsColor(monsterChamsOutlineVisibleMirroredMaterial, monsterOutlineVisible);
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

            if (monsterChams || monsterChamsThinOutline)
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

            worldChamsOutlineSeen.Clear();
            for (int i = 0; i < worldChamsTargets.Count; i++)
            {
                WorldChamsRenderTarget target = worldChamsTargets[i];
                if (target.Kind == WorldChamsKind.Monster && target.Renderer != null)
                    worldChamsOutlineSeen.Add(target.Renderer);
            }
            PruneChamsOutlineMeshes(worldChamsOutlineMeshes, worldChamsOutlineSeen, worldChamsOutlineStale);
        }

        // Kept for compatibility; the rebuild path no longer needs a separate geometry probe.
        private bool HasWorldChamsGeometry(Transform root)
        {
            if (root == null)
                return false;

            worldChamsRendererScratch.Clear();
            try
            {
                root.GetComponentsInChildren(true, worldChamsRendererScratch);
                for (int i = 0; i < worldChamsRendererScratch.Count; i++)
                {
                    Renderer renderer = worldChamsRendererScratch[i];
                    if (renderer != null && GetPlayerChamsSubMeshCount(renderer) > 0)
                    {
                        worldChamsRendererScratch.Clear();
                        return true;
                    }
                }
            }
            catch { }

            worldChamsRendererScratch.Clear();
            return false;
        }

        // Returns true when the subtree contains any drawable geometry.
        private bool AddWorldChamsRenderers(Transform root, Transform distanceRoot, WorldChamsKind kind)
        {
            if (root == null)
                return false;

            worldChamsRendererScratch.Clear();
            try { root.GetComponentsInChildren(true, worldChamsRendererScratch); }
            catch { worldChamsRendererScratch.Clear(); return false; }

            Transform effectiveRoot = distanceRoot != null ? distanceRoot : root;
            int groupId = worldChamsGroupCounter++;
            int firstIndex = worldChamsTargets.Count;
            bool foundGeometry = false;

            for (int i = 0; i < worldChamsRendererScratch.Count; i++)
            {
                Renderer renderer = worldChamsRendererScratch[i];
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
                Vector3 center = effectiveRoot.position;
                float reach = 0f;
                for (int j = firstIndex; j < endIndex; j++)
                {
                    Bounds b = worldChamsTargets[j].Renderer.bounds;
                    float r = (b.center - center).magnitude + b.extents.magnitude;
                    if (r > reach) reach = r;
                }

                float radius = FinishChamsGroupRadius(reach);
                for (int j = firstIndex; j < endIndex; j++)
                {
                    WorldChamsRenderTarget t = worldChamsTargets[j];
                    t.Radius = radius;
                    worldChamsTargets[j] = t;
                }
            }

            worldChamsRendererScratch.Clear();
            CollectWorldChamsLodGroups(root, effectiveRoot, kind);
            return foundGeometry;
        }

        private void CollectWorldChamsLodGroups(Transform root, Transform distanceRoot, WorldChamsKind kind)
        {
            if (root == null)
                return;

            worldChamsLodScratch.Clear();
            try { root.GetComponentsInChildren(true, worldChamsLodScratch); }
            catch { worldChamsLodScratch.Clear(); return; }

            for (int i = 0; i < worldChamsLodScratch.Count; i++)
            {
                LODGroup group = worldChamsLodScratch[i];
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
            worldChamsLodScratch.Clear();
        }

        private void UpdateWorldChamsLodFallback(Camera camera)
        {
            if (camera == null || worldChamsLodTargets.Count == 0)
                return;

            Vector3 cameraPosition = camera.transform.position;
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
                    ? (monsterChams || monsterChamsThinOutline)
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
            Vector3 cameraPosition = camera.transform.position;
            EnsureChamsFrustum(camera);

            float monsterMax = Mathf.Clamp(monsterChamsMaxDistance, 100f, 3000f);
            float itemMax = Mathf.Clamp(itemChamsMaxDistance, 100f, 3000f);
            float monsterMaxSqr = monsterMax * monsterMax;
            float itemMaxSqr = itemMax * itemMax;

            // Pass 1: existing fill Chams (monsters and valuables). The fill
            // renderer/material path is unchanged; it is simply skipped when off.
            int lastGroup = -1;
            bool groupVisible = false;
            Material hiddenMaterial = null;
            Material visibleMaterial = null;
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
                        ? (monsterChams || monsterChamsThinOutline)
                        : itemChams;

                    if (categoryActive && distanceRoot != null && distanceRoot.gameObject.activeInHierarchy)
                    {
                        hiddenMaterial = isMonster ? monsterChamsHiddenMaterial : itemChamsHiddenMaterial;
                        visibleMaterial = isMonster ? monsterChamsVisibleMaterial : itemChamsVisibleMaterial;
                        drawVisible = isMonster ? monsterChamsShowVisible : itemChamsShowVisible;

                        Vector3 center = distanceRoot.position;
                        float distanceSqr = (center - cameraPosition).sqrMagnitude;
                        groupVisible = distanceSqr <= (isMonster ? monsterMaxSqr : itemMaxSqr) &&
                                       ChamsGroupInFrustum(center, target.Radius, distanceSqr);
                    }
                }

                if (!groupVisible || !drawFill || hiddenMaterial == null || (drawVisible && visibleMaterial == null))
                    continue;

                Renderer renderer = target.Renderer;
                if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy)
                    continue;

                int subMeshCount = Mathf.Min(target.SubMeshCount, GetPlayerChamsSubMeshCount(renderer));
                for (int sub = 0; sub < subMeshCount; sub++)
                {
                    buffer.DrawRenderer(renderer, hiddenMaterial, sub, 0);
                    if (drawVisible)
                        buffer.DrawRenderer(renderer, visibleMaterial, sub, 0);
                }
            }

            // Pass 2: true monster silhouette ribbons. The hidden material uses
            // Greater depth, so only contour segments behind walls are drawn there;
            // the visible material uses LEqual. No filled hull is submitted.
            if (!monsterChamsThinOutline || monsterChamsOutlineHiddenMaterial == null ||
                monsterChamsOutlineVisibleMaterial == null)
                return;

            int outlinePrepared = 0;
            int outlinePrepareFailed = 0;
            int outlineBoundsGroups = 0;
            int outlineSubmitted = 0;
            int outlineSegments = 0;
            int outlineBoundsSegments = 0;
            List<ChamsOutlineMeshCache> outlineFrame = worldChamsOutlineFrame;
            outlineFrame.Clear();

            int groupStart = 0;
            while (groupStart < count)
            {
                int groupId = worldChamsTargets[groupStart].Group;
                int groupEnd = groupStart + 1;
                while (groupEnd < count && worldChamsTargets[groupEnd].Group == groupId)
                    groupEnd++;
                bool outlineGroupVisible = false;
                WorldChamsRenderTarget groupTarget = worldChamsTargets[groupStart];
                if (groupTarget.Kind == WorldChamsKind.Monster)
                {
                    Transform distanceRoot = groupTarget.DistanceRoot;
                    if (distanceRoot != null && distanceRoot.gameObject.activeInHierarchy)
                    {
                        Vector3 center = distanceRoot.position;
                        float distanceSqr = (center - cameraPosition).sqrMagnitude;

                        outlineGroupVisible = distanceSqr <= monsterMaxSqr &&
                                              ChamsGroupInFrustum(center, groupTarget.Radius, distanceSqr);
                    }


                    if (outlineGroupVisible)
                    {
                        chamsOutlineBoundsScratch.Clear();
                        for (int i = groupStart; i < groupEnd; i++)
                        {
                            WorldChamsRenderTarget target = worldChamsTargets[i];
                            if (target.Kind != WorldChamsKind.Monster)
                                continue;

                            Renderer renderer = target.Renderer;
                            if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy)
                                continue;

                            ChamsOutlineMeshCache cache;
                            if (TryPrepareChamsOutlineMesh(worldChamsOutlineMeshes, renderer, out cache) &&
                                BuildChamsSilhouetteRibbon(cache, renderer, camera))
                            {
                                outlinePrepared++;
                                outlineSegments += cache.RibbonTriangles.Count / 6;
                                outlineFrame.Add(cache);
                            }
                            else
                            {
                                outlinePrepareFailed++;
                                AddChamsOutlineBounds(renderer, chamsOutlineBoundsScratch);
                            }
                        }

                        if (chamsOutlineBoundsScratch.Count > 0)
                        {
                            ChamsOutlineMeshCache boundsCache = GetChamsBoundsOutlineCache(
                                worldChamsBoundsOutlineMeshes, groupId);
                            if (BuildChamsBoundsSilhouetteRibbon(boundsCache, chamsOutlineBoundsScratch, camera))
                            {
                                outlineBoundsGroups++;
                                int segments = boundsCache.RibbonTriangles.Count / 6;
                                outlineBoundsSegments += segments;
                                outlineSegments += segments;
                                outlineFrame.Add(boundsCache);
                            }
                        }
                    }
                }

                groupStart = groupEnd;
            }

            // Hidden pass first, visible pass second to preserve depth ordering when
            // several outlines overlap on screen.
            for (int i = 0; i < outlineFrame.Count; i++)
            {
                Mesh ribbon = outlineFrame[i].RibbonMesh;
                if (ribbon == null || ribbon.vertexCount == 0)
                    continue;
                buffer.DrawMesh(ribbon, Matrix4x4.identity, monsterChamsOutlineHiddenMaterial, 0, 0);
                outlineSubmitted++;
            }
            for (int i = 0; i < outlineFrame.Count; i++)
            {
                Mesh ribbon = outlineFrame[i].RibbonMesh;
                if (ribbon == null || ribbon.vertexCount == 0)
                    continue;
                buffer.DrawMesh(ribbon, Matrix4x4.identity, monsterChamsOutlineVisibleMaterial, 0, 0);
                outlineSubmitted++;
            }

            if (Time.unscaledTime >= worldOutlineDiagnosticTimer)
            {
                worldOutlineDiagnosticTimer = Time.unscaledTime + 3f;
                UnityEngine.Debug.Log("[ThinOutline] Monsters: targets=" + count +
                    ", prepared=" + outlinePrepared + ", prepareFailed=" + outlinePrepareFailed +
                    ", silhouetteSegments=" + outlineSegments + ", drawCommands=" + outlineSubmitted +
                    ", boundsFallbackGroups=" + outlineBoundsGroups +
                    ", boundsFallbackSegments=" + outlineBoundsSegments +
                    ", range=" + Mathf.Clamp(monsterChamsMaxDistance, 100f, 3000f).ToString("0") + "m" +
                    ", mode=visible+through-walls-silhouette");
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
            if (monsterChamsOutlineHiddenMaterial != null)
            {
                try { UnityEngine.Object.Destroy(monsterChamsOutlineHiddenMaterial); }
                catch { }
                monsterChamsOutlineHiddenMaterial = null;
            }
            if (monsterChamsOutlineVisibleMaterial != null)
            {
                try { UnityEngine.Object.Destroy(monsterChamsOutlineVisibleMaterial); }
                catch { }
                monsterChamsOutlineVisibleMaterial = null;
            }
            if (monsterChamsOutlineHiddenMirroredMaterial != null)
            {
                try { UnityEngine.Object.Destroy(monsterChamsOutlineHiddenMirroredMaterial); }
                catch { }
                monsterChamsOutlineHiddenMirroredMaterial = null;
            }
            if (monsterChamsOutlineVisibleMirroredMaterial != null)
            {
                try { UnityEngine.Object.Destroy(monsterChamsOutlineVisibleMirroredMaterial); }
                catch { }
                monsterChamsOutlineVisibleMirroredMaterial = null;
            }
            ReleaseChamsOutlineMeshes(worldChamsOutlineMeshes);
            ReleaseChamsBoundsOutlineCaches(worldChamsBoundsOutlineMeshes);
            worldChamsOutlineFrame.Clear();
            worldChamsOutlineSeen.Clear();
            worldChamsOutlineStale.Clear();

            chamsAppliedColors.Clear();
            worldChamsTargets.Clear();
            worldChamsRendererScratch.Clear();
            worldChamsRendererSet.Clear();
            worldChamsLodScratch.Clear();
            worldChamsLodSeen.Clear();
            worldChamsLodTargets.Clear();
            worldChamsLodStale.Clear();
            worldChamsRefreshTimer = 0f;
            worldChamsRetryTimer = 0f;
            worldChamsLastMonsterEnabled = false;
            worldChamsLastMonsterOutlineEnabled = false;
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

        // Renderer lists are re-resolved twice a second per player; the bounds
        // themselves are read live every frame so the box tracks animation and
        // movement instead of lagging behind the character.
        private readonly Dictionary<int, Renderer[]> playerEspRendererCache =
            new Dictionary<int, Renderer[]>(8);
        private readonly Dictionary<int, float> playerEspRendererRefreshAt =
            new Dictionary<int, float>(8);
        private const float PlayerEspRendererRefreshInterval = 0.5f;

        private Renderer[] GetPlayerEspRenderers(PlayerAvatar player)
        {
            int key = player.GetInstanceID();
            float now = Time.unscaledTime;
            float refreshAt;
            Renderer[] renderers;

            if (playerEspRendererRefreshAt.TryGetValue(key, out refreshAt) &&
                now < refreshAt &&
                playerEspRendererCache.TryGetValue(key, out renderers))
                return renderers;

            if (playerEspRendererCache.Count > 16)
            {
                // Drops renderers of players who left the lobby.
                playerEspRendererCache.Clear();
                playerEspRendererRefreshAt.Clear();
            }

            try
            {
                renderers = player.GetComponentsInChildren<Renderer>(true);
            }
            catch
            {
                renderers = null;
            }

            if (renderers == null)
                return null;

            playerEspRendererCache[key] = renderers;
            playerEspRendererRefreshAt[key] = now + PlayerEspRendererRefreshInterval;
            return renderers;
        }

        private bool TryGetPlayerEspBounds(PlayerAvatar player, out Bounds bounds)
        {
            bounds = default(Bounds);

            Renderer[] renderers = GetPlayerEspRenderers(player);
            if (renderers == null)
                return false;

            bool has = false;
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer renderer = renderers[i];
                if (renderer == null || !renderer.enabled ||
                    !renderer.gameObject.activeInHierarchy)
                    continue;

                // Particles, trails and beams would blow the silhouette up; only
                // mesh-like renderers describe the character.
                if (renderer is ParticleSystemRenderer ||
                    renderer is TrailRenderer ||
                    renderer is LineRenderer)
                    continue;

                if (!has)
                {
                    bounds = renderer.bounds;
                    has = true;
                }
                else
                {
                    bounds.Encapsulate(renderer.bounds);
                }
            }

            return has;
        }

        // Projects the eight bounds corners and takes the screen-space extremes,
        // which stays correct under any FOV or camera angle.
        private bool TryGetPlayerEspBoxRect(
            Camera cam,
            PlayerAvatar player,
            Transform anchor,
            out Rect rect)
        {
            rect = default(Rect);

            Bounds bounds;
            if (!TryGetPlayerEspBounds(player, out bounds))
            {
                // Fallback silhouette when the avatar exposes no mesh renderer:
                // a neutral, capsule-sized estimate anchored at the feet.
                Vector3 center = anchor.position + Vector3.up * 0.9f;
                bounds = new Bounds(center, new Vector3(0.8f, 1.8f, 0.8f));
            }

            Vector3 min = bounds.min;
            Vector3 max = bounds.max;

            float xMin = float.MaxValue, xMax = float.MinValue;
            float yMin = float.MaxValue, yMax = float.MinValue;
            bool any = false;

            for (int i = 0; i < 8; i++)
            {
                Vector3 corner = new Vector3(
                    (i & 1) == 0 ? min.x : max.x,
                    (i & 2) == 0 ? min.y : max.y,
                    (i & 4) == 0 ? min.z : max.z);

                Vector3 viewport = EspWorldToViewport(cam, corner);
                if (viewport.z <= 0f)
                    continue;

                float sx = viewport.x * Screen.width;
                float sy = (1f - viewport.y) * Screen.height;

                if (sx < xMin) xMin = sx;
                if (sx > xMax) xMax = sx;
                if (sy < yMin) yMin = sy;
                if (sy > yMax) yMax = sy;
                any = true;
            }

            if (!any)
                return false;

            rect = Rect.MinMaxRect(xMin, yMin, xMax, yMax);

            // Ignore degenerate projections (corner-on view, extreme angles).
            return rect.width >= 4f && rect.height >= 4f;
        }

        // A single 1px stroke. The colour keeps the caller's GUI.color alpha so
        // overlays composited through GUI.color stay predictable.
        private static void DrawEspStroke(float x, float y, float width, float height, Color color)
        {
            Color previous = GUI.color;
            GUI.color = new Color(color.r, color.g, color.b, color.a * previous.a);
            GUI.DrawTexture(
                new Rect(x, y, width, height),
                Texture2D.whiteTexture,
                ScaleMode.StretchToFill,
                true);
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
            GUIStyle labelStyle = espLabelStyle != null ? espLabelStyle : GUI.skin.label;

            Color previousColor = GUI.color;

            for (int i = 0; i < playerEntries.Count; i++)
            {
                PlayerAvatar player = playerEntries[i];
                if (player == null || player == local || !player.gameObject.activeInHierarchy)
                    continue;

                Transform anchor = player.playerTransform != null
                    ? player.playerTransform
                    : player.transform;

                if (anchor == null)
                    continue;

                bool isDead = IsPlayerDeadSet(player);

                // The box is optional and independent from the two label lines.
                bool hasBox = false;
                Rect boxRect = default(Rect);
                if (drawBox)
                    hasBox = TryGetPlayerEspBoxRect(cam, player, anchor, out boxRect);

                Vector3 world = anchor.position + Vector3.up * 1.75f;
                Vector3 viewport = EspWorldToViewport(cam, world);

                if (!hasBox &&
                    (viewport.z <= 0f || viewport.x < 0f || viewport.x > 1f ||
                     viewport.y < 0f || viewport.y > 1f))
                    continue;

                float distance = Vector3.Distance(playerPosition, world);
                string label = drawLabel ? GetPlayerEspLabel(player, distance) : null;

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

                // With a box the label rides just above it; otherwise it keeps
                // the classic head anchor.
                Vector2 labelPos = hasBox
                    ? new Vector2(boxRect.center.x, boxRect.yMin - 2f)
                    : new Vector2(
                        viewport.x * Screen.width,
                        (1f - viewport.y) * Screen.height);

                DrawEspTextAtScreen(labelPos, label, labelColor, labelStyle);
            }

            GUI.color = previousColor;
        }

        private readonly List<Transform> extractionEspCache = new List<Transform>(8);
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
                    extractionEspCache.Add(point.transform);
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
                Transform point = extractionEspCache[i];
                if (point == null)
                {
                    extractionEspCacheExpire = 0f; // rebuild on the next frame
                    continue;
                }

                Vector3 world = point.position + Vector3.up * 1.0f;
                Vector3 viewport = EspWorldToViewport(cam, world);
                if (viewport.z <= 0f) continue;

                float distance = Vector3.Distance(playerPosition, world);

                DrawEspWorldIcon(EspWorldIcons.Collector, viewport, distance);
            }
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

            DrawEspWorldIcon(EspWorldIcons.Truck, viewport, distance);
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

                Vector3 viewport = EspWorldToViewport(cam, obj.transform.position + Vector3.up * 0.8f);
                if (viewport.z <= 0f)
                    continue;

                float distance = Vector3.Distance(origin, obj.transform.position);
                DrawEspWorldIcon(EspWorldIcons.Cosmetic, viewport, distance);
            }
        }

        // Draws a world-marker icon centred on its anchor with a distance badge below.
        // The icon stays compact (38px close, 22px far) to avoid competing with gameplay.
        private static void DrawEspWorldIcon(Texture2D icon, Vector3 viewport, float distance)
        {
            if (icon == null)
                return;

            float size = Mathf.Clamp(38f - distance * 0.12f, 22f, 38f);
            Vector2 screenPos = new Vector2(
                viewport.x * Screen.width,
                (1f - viewport.y) * Screen.height
            );

            Color previousGuiColor = GUI.color;
            GUI.color = ApplyEspDistanceFade(Color.white, distance);
            EspWorldIcons.DrawMarker(icon, screenPos, size, distance);
            GUI.color = previousGuiColor;
        }

        // ESPStyle renders every ESP label; this applies the size of the label kind being
        // drawn (EspLabelFontSize for monsters, espItemFontSize for items). ESPStyle keeps one
        // GUIStyle per size, so switching between monster, item and player sizes is cheap.
        private static void SyncEspFontSize(int size)
        {
            if (size > 0 && ESPStyle.FontSize != size)
                ESPStyle.SetFontSize(size);
        }

        private void DrawEspTextAtViewport(
            Vector3 viewport,
            string text,
            Color color,
            GUIStyle style)
        {
            if (string.IsNullOrEmpty(text))
                return;

            color = ApplyEspDistanceFade(color, viewport.z);

            DrawEspTextAtScreen(
                new Vector2(
                    viewport.x * Screen.width,
                    (1f - viewport.y) * Screen.height
                ),
                text,
                color,
                style
            );
        }

        // Screen-space variant used by overlays that already resolved a pixel
        // position (e.g. the player box rides on top of its bracket rectangle).
        private void DrawEspTextAtScreen(
            Vector2 screenPos,
            string text,
            Color color,
            GUIStyle style)
        {
            if (string.IsNullOrEmpty(text))
                return;

            SyncEspFontSize(style != null ? style.fontSize : 0);
            ESPStyle.DrawStyled(
                screenPos,
                text,
                color
            );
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

            Camera cam = GetCachedMainCamera();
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

            for (int i = 0; i < director.enemiesSpawned.Count; i++)
            {
                EnemyParent parent = director.enemiesSpawned[i];
                if (parent == null || parent.EnableObject == null ||
                    !parent.EnableObject.activeInHierarchy)
                    continue;

                Enemy enemy = GetEnemyFromParent(parent);
                if (enemy == null || enemy.CenterTransform == null)
                    continue;

                Vector3 anchorWorld =
                    enemy.CenterTransform.position + Vector3.up * EspLabelHeightOffset;

                float distance = Vector3.Distance(playerPosition, anchorWorld);
                if (distance > espMaxDistance)
                    continue;

                Vector3 viewport = EspWorldToViewport(cam, anchorWorld);
                if (viewport.z <= 0f)
                    continue;

                string name = !string.IsNullOrEmpty(parent.enemyName)
                    ? CleanMonsterName(parent.enemyName)
                    : CleanMonsterName(enemy.gameObject.name);

                if (!espShowName && !espShowDistance)
                    continue;

                string label = GetMonsterEspLabel(parent.GetInstanceID(), name, distance);

                Vector2 screenPos = new Vector2(
                    viewport.x * Screen.width,
                    (1f - viewport.y) * Screen.height
                );

                SyncEspFontSize(EspLabelFontSize);
                ESPStyle.DrawStyled(
                    screenPos,
                    label,
                    // Muted rose rather than a saturated red: readable at a
                    // glance without burning the eyes during long sessions.
                    ApplyEspDistanceFade(new Color(0.82f, 0.65f, 0.62f, 0.92f), distance)
                );
            }

            GUI.color = previousColor;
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
        // RefreshItemEspTargets runs twice a second over every physics object in the level
        // and used to call GetComponent / GetComponentsInChildren several times per object.
        // The components of each root are now looked up once (cache purged every 20 s).
        private sealed class ItemEspRootCache
        {
            public PhysGrabObject Phys;
            public ValuableObject Valuable;
            public ItemAttributes Attributes;
            public Rigidbody Body;
            public Renderer[] Renderers;
        }

        private sealed class ItemLabelCache
        {
            public int Flags;
            public int Value;
            public int Distance;
            public string Text;
            public float RawValue;
            public float ValueReadAt;
            public float OffsetY;
            public float OffsetValidUntil;
            // Visualizer ground ring: base offset below the live centre and the
            // world-space ring radius, refreshed alongside the label offset.
            public float BaseOffsetY;
            public float RingRadiusWorld = 0.55f;
            public bool BaseValid;
        }

        private readonly Dictionary<int, ItemEspRootCache> itemEspRootCache =
            new Dictionary<int, ItemEspRootCache>(128);
        private readonly Dictionary<ItemEspTarget, ItemLabelCache> itemLabelCache =
            new Dictionary<ItemEspTarget, ItemLabelCache>(64);
        private float itemEspRootCachePurge;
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
        private const int ItemEspMergeThreshold = 3;
        private const float ItemEspMergeRadius = 1.5f;

        private sealed class ItemEspCluster
        {
            public readonly List<ItemEspTarget> Members = new List<ItemEspTarget>(16);
            public Vector3 Center;
            public string CachedText;
            public int CachedFlags = -1;
            public int CachedCount;
            public int CachedValue;
            public int CachedDistance;

            public void Reset()
            {
                Members.Clear();
                Center = Vector3.zero;
                CachedText = null;
                CachedFlags = -1;
                CachedCount = 0;
                CachedValue = 0;
                CachedDistance = 0;
            }
        }

        private readonly List<ItemEspCluster> itemEspClusters = new List<ItemEspCluster>(16);
        private int itemEspClusterCount;

        private static ItemEspRootCache BuildItemEspRootCache(GameObject root)
        {
            ItemEspRootCache cache = new ItemEspRootCache();

            cache.Phys = root.GetComponent<PhysGrabObject>();
            if (cache.Phys == null)
                cache.Phys = root.GetComponentInChildren<PhysGrabObject>(true);

            cache.Valuable = root.GetComponent<ValuableObject>();
            if (cache.Valuable == null)
                cache.Valuable = root.GetComponentInChildren<ValuableObject>(true);

            cache.Attributes = root.GetComponent<ItemAttributes>();
            if (cache.Attributes == null)
                cache.Attributes = root.GetComponentInChildren<ItemAttributes>(true);

            cache.Renderers = root.GetComponentsInChildren<Renderer>(true);

            cache.Body = root.GetComponent<Rigidbody>();
            if (cache.Body == null)
                cache.Body = root.GetComponentInChildren<Rigidbody>(true);

            return cache;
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

            float cacheNow = Time.unscaledTime;
            if (cacheNow >= itemEspRootCachePurge)
            {
                itemEspRootCachePurge = cacheNow + 20f;
                itemEspRootCache.Clear();
                // Bounds the pools; label strings are rebuilt lazily afterwards.
                itemEspTargetPool.Clear();
                itemLabelCache.Clear();
            }

            GameObject[] taggedItems;
            try
            {
                taggedItems = GameObject.FindGameObjectsWithTag("Phys Grab Object");
            }
            catch
            {
                return;
            }

            if (taggedItems == null || taggedItems.Length == 0)
                return;

            PlayerAvatar avatar = PlayerAvatar.instance;
            Vector3 playerPosition = avatar != null
                ? avatar.transform.position
                : (Camera.main != null ? Camera.main.transform.position : Vector3.zero);

            for (int i = 0; i < taggedItems.Length; i++)
            {
                GameObject root = taggedItems[i];
                if (root == null || !root.activeInHierarchy)
                    continue;

                int rootId = root.GetInstanceID();
                ItemEspRootCache rootCache;
                if (!itemEspRootCache.TryGetValue(rootId, out rootCache))
                {
                    rootCache = BuildItemEspRootCache(root);
                    itemEspRootCache[rootId] = rootCache;
                }

                PhysGrabObject phys = rootCache.Phys;
                if (phys != null && phys.grabbed)
                    continue;

                ValuableObject valuable = rootCache.Valuable;
                ItemAttributes attributes = rootCache.Attributes;

                // The two categories are filtered independently: valuables and
                // regular props can each be highlighted on or off, so both, one
                // or neither category can be shown.
                if (valuable != null)
                {
                    if (!espItemShowValuables && !valuableRingEnabled)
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
                float maxTargetDistance = Mathf.Max(
                    espItemMaxDistance,
                    valuableRingEnabled ? valuableRingMaxDistance : 0f);
                if (distance > maxTargetDistance)
                    continue;

                Renderer[] renderers = rootCache.Renderers;
                Rigidbody body = rootCache.Body;

                Transform anchor = body != null
                    ? body.transform
                    : (phys != null ? phys.transform : root.transform);

                // Targets are pooled per root: no new object, no reflection-based name lookup
                // and no discarded label cache on every 0.5 s refresh.
                ItemEspTarget target;
                if (!itemEspTargetPool.TryGetValue(rootId, out target) || target == null)
                {
                    target = new ItemEspTarget();
                    target.Name = GetItemDisplayName(root, attributes);
                    itemEspTargetPool[rootId] = target;
                }

                target.Root = root;
                target.Anchor = anchor;
                target.Body = body;
                target.Renderers = renderers;
                target.Valuable = valuable;
                target.Attributes = attributes;
                target.Value = GetItemDisplayValue(valuable, attributes);
                target.Distance = distance;

                itemEspTargets.Add(target);
            }

            itemEspTargets.Sort(itemEspDistanceComparison);
        }

        private void DrawItemEspOverlay()
        {
            if (!EspShouldDraw())
                return;

            Camera cam = GetCachedMainCamera();
            if (cam == null || !cam.isActiveAndEnabled || espItemLabelStyle == null)
                return;

            PlayerAvatar avatar = PlayerAvatar.instance;
            Vector3 playerPosition = avatar != null
                ? avatar.transform.position
                : cam.transform.position;

            // Group nearby items first. Piles of loot (items dropped into a cart
            // or into the extraction receiver) collapse into one merged label.
            float now = Time.unscaledTime;
            float mergeRadiusSq = ItemEspMergeRadius * ItemEspMergeRadius;
            itemEspClusterCount = 0;

            for (int i = 0; i < itemEspTargets.Count; i++)
            {
                ItemEspTarget target = itemEspTargets[i];
                if (target == null || target.Root == null || !target.Root.activeInHierarchy)
                    continue;

                Vector3 world = GetItemLabelWorldPosition(target);
                float distance = Vector3.Distance(playerPosition, world);
                if (distance > espItemMaxDistance)
                    continue;

                ItemEspCluster cluster = null;
                for (int c = 0; c < itemEspClusterCount; c++)
                {
                    ItemEspCluster candidate = itemEspClusters[c];
                    if ((candidate.Center - world).sqrMagnitude <= mergeRadiusSq)
                    {
                        cluster = candidate;
                        break;
                    }
                }

                if (cluster == null)
                {
                    while (itemEspClusters.Count <= itemEspClusterCount)
                        itemEspClusters.Add(new ItemEspCluster());

                    cluster = itemEspClusters[itemEspClusterCount++];
                    cluster.Reset();
                    cluster.Center = world;
                }
                else
                {
                    // Running average keeps the merged label centred on the pile.
                    cluster.Center = Vector3.Lerp(
                        cluster.Center, world, 1f / (cluster.Members.Count + 1));
                }

                cluster.Members.Add(target);
            }

            int drawn = 0;
            Color previous = GUI.color;
            SyncEspFontSize(espItemFontSize);

            for (int c = 0; c < itemEspClusterCount; c++)
            {
                if (drawn >= espItemMaxLabels)
                    break;

                ItemEspCluster cluster = itemEspClusters[c];

                if (cluster.Members.Count > ItemEspMergeThreshold)
                {
                    // One label for the whole pile.
                    Vector3 center = cluster.Center;
                    float distance = Vector3.Distance(playerPosition, center);

                    Vector3 viewport = EspWorldToViewport(cam, center);
                    if (viewport.z <= 0f || viewport.x < 0.01f || viewport.x > 0.99f ||
                        viewport.y < 0.01f || viewport.y > 0.99f)
                        continue;

                    string mergedLabel = BuildMergedItemLabel(cluster, distance, now);
                    if (string.IsNullOrEmpty(mergedLabel))
                        continue;

                    Vector2 screenPos = new Vector2(
                        viewport.x * Screen.width,
                        (1f - viewport.y) * Screen.height
                    );

                    ESPStyle.DrawStyled(
                        screenPos,
                        mergedLabel,
                        ApplyEspDistanceFade(new Color(0.82f, 0.76f, 0.60f, 0.93f), distance)
                    );

                    drawn++;
                    continue;
                }

                // Small groups and single items keep one label per item.
                List<ItemEspTarget> members = cluster.Members;
                for (int m = 0; m < members.Count; m++)
                {
                    if (drawn >= espItemMaxLabels)
                        break;

                    ItemEspTarget target = members[m];
                    if (target == null || target.Root == null || !target.Root.activeInHierarchy)
                        continue;

                    Vector3 world = GetItemLabelWorldPosition(target);
                    float distance = Vector3.Distance(playerPosition, world);

                    Vector3 viewport = EspWorldToViewport(cam, world);
                    if (viewport.z <= 0f || viewport.x < 0.01f || viewport.x > 0.99f ||
                        viewport.y < 0.01f || viewport.y > 0.99f)
                        continue;

                    string label = BuildItemLabel(target, distance);
                    if (string.IsNullOrEmpty(label))
                        continue;

                    Vector2 screenPos = new Vector2(
                        viewport.x * Screen.width,
                        (1f - viewport.y) * Screen.height
                    );

                    ESPStyle.DrawStyled(
                        screenPos,
                        label,
                        ApplyEspDistanceFade(new Color(0.82f, 0.76f, 0.60f, 0.93f), distance)
                    );

                    drawn++;
                }
            }

            GUI.color = previous;
        }

        private Vector3 GetItemLabelWorldPosition(ItemEspTarget target)
        {
            if (target == null || target.Root == null)
                return Vector3.zero;

            Vector3 livePosition;
            if (target.Body != null)
                livePosition = target.Body.worldCenterOfMass;
            else if (target.Anchor != null)
                livePosition = target.Anchor.position;
            else
                livePosition = target.Root.transform.position;

            // The label follows the object every frame; only the (renderer bounds based)
            // label height is refreshed a few times per second.
            ItemLabelCache cache = GetItemLabelCache(target);
            float now = Time.unscaledTime;
            if (now >= cache.OffsetValidUntil)
            {
                cache.OffsetY = ComputeItemLabelOffset(target, livePosition, cache);
                cache.OffsetValidUntil = now + 0.25f;
            }

            return livePosition + Vector3.up * cache.OffsetY;
        }

        private static float ComputeItemLabelOffset(
            ItemEspTarget target, Vector3 livePosition, ItemLabelCache cache)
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

                if (cache != null)
                {
                    cache.BaseOffsetY = bounds.min.y - livePosition.y;
                    cache.RingRadiusWorld = Mathf.Clamp(
                        Mathf.Max(bounds.size.x, bounds.size.z) * 0.58f, 0.25f, 2.5f);
                    cache.BaseValid = true;
                }
            }
            else if (cache != null)
            {
                cache.BaseValid = false;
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
        private static Texture2D cosmetic;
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

        internal static Texture2D Cosmetic
        {
            get
            {
                if (cosmetic == null)
                    cosmetic = Bake("IW_EspIcon_Cosmetic", BuildCosmetic(), Size, Size, Units, Units);
                return cosmetic;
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

            GUI.Label(badge, Mathf.RoundToInt(distance) + "m", badgeStyle);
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
            return controller == null || !controller.InvincibleEnabled || !controller.IsLocalPlayer(__instance);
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
            if (controller == null || !controller.MaxWeaponBatteryEnabled ||
                !controller.HostOrSoloCached || __instance == null)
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

    internal static class IW_GunTweaks
    {
        private sealed class GunDefaults
        {
            public float shootCooldown;
            public float buildUpTime;
            public int numberOfBullets;
            public float investigateRadius;
            public float misfirePercentageChange;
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
                    misfirePercentageChange = gun.misfirePercentageChange
                };
                defaults[gun] = d;
            }

            bool rapid = controller != null && controller.GunRapidFireEnabled;
            bool extra = controller != null && controller.GunExtraBulletsEnabled;
            bool silent = controller != null && controller.GunSilentShotsEnabled;
            bool noMisfire = controller != null && controller.GunNoMisfireEnabled;

            gun.shootCooldown = rapid
                ? Mathf.Min(d.shootCooldown, controller.GunRapidFireCooldown)
                : d.shootCooldown;

            gun.buildUpTime = rapid ? 0f : d.buildUpTime;

            gun.numberOfBullets = extra
                ? Mathf.Max(d.numberOfBullets, controller.GunBulletCount)
                : d.numberOfBullets;

            gun.investigateRadius = silent ? 0f : d.investigateRadius;

            gun.misfirePercentageChange = noMisfire ? 0f : d.misfirePercentageChange;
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
        static MethodBase TargetMethod() => InsightwarePatchUtil.FindMethod(typeof(ItemGun), "Update", 0);

        static void Postfix(ItemGun __instance)
        {
            MainController controller = InsightwarePatchUtil.Controller;
            if (controller == null || __instance == null)
                return;

            IW_GunTweaks.Apply(__instance, controller);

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

    [HarmonyPatch]
    internal static class IW_FlashlightCrawlPatch
    {
        private struct State
        {
            public bool Active;
            public bool OriginalCrouch;
        }

        static MethodBase TargetMethod() => InsightwarePatchUtil.FindMethod(typeof(FlashlightController), "Update", 0);

        static void Prefix(FlashlightController __instance, out State __state)
        {
            __state = default(State);
            MainController controller = InsightwarePatchUtil.Controller;
            if (controller == null || !controller.FlashlightCrawlEnabled || __instance == null)
                return;

            PlayerAvatar[] avatars = __instance.GetComponentsInParent<PlayerAvatar>(true);
            PlayerAvatar owner = avatars != null && avatars.Length > 0 ? avatars[0] : null;
            if (owner == null || !controller.IsLocalPlayer(owner))
                return;

            __state.Active = true;
            __state.OriginalCrouch = InsightwarePatchUtil.GetBoolField(owner, typeof(PlayerAvatar), "isCrouching");
            InsightwarePatchUtil.SetField(owner, typeof(PlayerAvatar), "isCrouching", false);
        }

        static void Postfix(FlashlightController __instance, State __state)
        {
            if (!__state.Active || __instance == null)
                return;

            PlayerAvatar[] avatars = __instance.GetComponentsInParent<PlayerAvatar>(true);
            PlayerAvatar owner = avatars != null && avatars.Length > 0 ? avatars[0] : null;
            if (owner != null)
                InsightwarePatchUtil.SetField(owner, typeof(PlayerAvatar), "isCrouching", __state.OriginalCrouch);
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