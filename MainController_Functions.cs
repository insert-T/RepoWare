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
using UnityEngine.AI;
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
        // The camera's REAL view and projection matrices, identical to what
        // Unity renders with and what the GL world visuals use (VisualRefreshProjection).
        // Labels, boxes and 3D rings share the exact same projection chain.
        private static Matrix4x4 camView = Matrix4x4.identity;
        private static Matrix4x4 camProj = Matrix4x4.identity;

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
            camView = cam.worldToCameraMatrix;
            camProj = cam.projectionMatrix;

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
        //
        // Built from the camera's ACTUAL projectionMatrix - the very same matrix
        // the GL world visuals use (VisualRefreshProjection) - instead of being
        // rebuilt from fieldOfView * aspect. R.E.P.O. renders the world into a
        // render texture and may hand the camera a custom projection matrix
        // (its own aspect handling, lens offsets, per-frame jitter); the old
        // FOV-based rebuild silently assumed a plain centred frustum and drifted
        // against the real picture whenever that assumption did not hold. For a
        // standard perspective camera this computes exactly the same numbers as
        // before, plus it now reproduces a custom matrix exactly, so every label
        // and every world line agree with each other AND with the rendered image.
        private static Vector3 EspWorldToViewport(Camera cam, Vector3 w)
        {
            EnsureCameraBasis(cam);

            // Unity camera space looks down -Z: point in view space is (xv, yv, -zv).
            float xv = camView.m00 * w.x + camView.m01 * w.y + camView.m02 * w.z + camView.m03;
            float yv = camView.m10 * w.x + camView.m11 * w.y + camView.m12 * w.z + camView.m13;
            float zv = -(camView.m20 * w.x + camView.m21 * w.y + camView.m22 * w.z + camView.m23);
            if (zv <= 0.0001f)
                return new Vector3(0f, 0f, -1f);

            float cx = camProj.m00 * xv + camProj.m01 * yv - camProj.m02 * zv + camProj.m03;
            float cy = camProj.m10 * xv + camProj.m11 * yv - camProj.m12 * zv + camProj.m13;
            float cw = camProj.m30 * xv + camProj.m31 * yv - camProj.m32 * zv + camProj.m33;
            if (cw <= 0.0001f)
                return new Vector3(0f, 0f, -1f);

            return new Vector3((cx / cw) * 0.5f + 0.5f, (cy / cw) * 0.5f + 0.5f, zv);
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
            PlayerTeleportStabilizeTick();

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
            // ApplyFlashlightSettings() runs from LateUpdate, after the game's own
            // FlashlightController.Update has written its intensity for this frame.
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
            if (player == null)
            {
                featureStatus = "Selected player is no longer available. Refresh the Players list.";
                RefreshPlayers();
                return;
            }

            TeleportToPlayerDirect(player);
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
            if (player == null)
            {
                featureStatus = "Selected player is no longer available. Refresh the Players list.";
                RefreshPlayers();
                return;
            }

            Vector3 targetPos;
            Transform targetRoot;
            if (!TryResolvePlayerLivePosition(player, out targetPos, out targetRoot))
            {
                featureStatus = "Selected player is no longer available. Refresh the Players list.";
                RefreshPlayers();
                return;
            }

            RefreshLocalPlayer(true);
            Transform localRoot = localPlayer != null ? localPlayer.transform : null;
            if (PlayerController.instance == null && ResolvePlayerTransform(localPlayer) == null)
            {
                featureStatus = "Local player transform not found.";
                return;
            }

            try
            {
                Vector3 targetForward = ResolvePlayerLiveForward(player, false);
                Vector3 dest = ResolveSafeSingleArrival(
                    targetPos,
                    targetForward,
                    1.25f,
                    localRoot,
                    targetRoot);

                string failReason;
                if (!TeleportLocalPlayerCore(dest, out failReason))
                {
                    featureStatus = failReason;
                    return;
                }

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

        private bool TryResolveLocalUpgradeViewId(out int viewId)
        {
            viewId = -1;

            try
            {
                viewId = SemiFunc.PhotonViewIDPlayerAvatarLocal();
            }
            catch { }

            if (viewId <= 0)
            {
                try
                {
                    PlayerAvatar avatar = localPlayer != null ? localPlayer : PlayerAvatar.instance;
                    if (avatar != null)
                    {
                        PhotonView pv = avatar.photonView != null
                            ? avatar.photonView
                            : avatar.GetComponent<PhotonView>();
                        if (pv != null)
                            viewId = pv.ViewID;
                    }
                }
                catch { }
            }

            bool isMultiplayer = false;
            try { isMultiplayer = SemiFunc.IsMultiplayer(); } catch { }

            if (!isMultiplayer && viewId == -1)
                viewId = 0;

            try
            {
                if (SemiFunc.PlayerAvatarGetFromPhotonID(viewId) == null)
                    return false;
            }
            catch
            {
                if (isMultiplayer && viewId <= 0)
                    return false;
            }

            return true;
        }

        private void ApplyPurchasedShopUpgrades()
        {
            RefreshLocalPlayer(true);
            if (localPlayer == null)
            {
                featureStatus = "Local player not found.";
                return;
            }

            // Never trigger unpurchased shelf upgrades inside the shop scene.
            // In R.E.P.O. 0.5.4 ItemUpgrade.Start() also disables itemToggle in the shop.
            if (IW_FreeShopPatch.IsShop())
            {
                featureStatus = "Cannot apply upgrades in the shop — purchase them first.";
                return;
            }

            int viewId;
            if (!TryResolveLocalUpgradeViewId(out viewId))
            {
                featureStatus = "Local player PhotonView is not ready.";
                return;
            }

            ItemUpgrade[] upgrades = UnityEngine.Object.FindObjectsOfType<ItemUpgrade>();
            int applied = 0;
            for (int i = 0; i < upgrades.Length; i++)
            {
                ItemUpgrade upgrade = upgrades[i];
                if (upgrade == null || !upgrade.gameObject.activeInHierarchy)
                    continue;

                if (!upgrade.isPlayerUpgrade)
                    continue;

                if (GetMemberBool(upgrade, typeof(ItemUpgrade), "upgradeDone"))
                    continue;

                ItemToggle itemToggle = GetMemberValue<ItemToggle>(upgrade, typeof(ItemUpgrade), "itemToggle");
                if (itemToggle == null)
                    itemToggle = upgrade.GetComponent<ItemToggle>();

                ItemAttributes itemAttributes = GetMemberValue<ItemAttributes>(upgrade, typeof(ItemUpgrade), "itemAttributes");
                if (itemAttributes == null)
                    itemAttributes = upgrade.GetComponent<ItemAttributes>();

                if (itemToggle == null || !itemToggle.enabled || itemAttributes == null)
                    continue;

                if (GetMemberBool(itemToggle, typeof(ItemToggle), "toggleState") ||
                    GetMemberBool(itemToggle, typeof(ItemToggle), "disabled") ||
                    GetMemberBool(itemToggle, typeof(ItemToggle), "toggleDisabled"))
                    continue;

                try
                {
                    itemToggle.ToggleItem(true, viewId);
                    applied++;
                }
                catch { }
            }

            featureStatus = applied > 0
                ? "Applied purchased upgrades: " + applied + "."
                : "No unused purchased upgrades found.";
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
            // game's ambient light is sampled separately from our own write,
            // and fullbright engages only while that game reading is dark.
            if (fullbright)
                ApplyFullbright();
            else if (fullbrightCaptured || fullbrightWroteLastFrame)
                RestoreFullbright();
        }

        private void ApplyFullbright()
        {
            Color currentLight = RenderSettings.ambientLight;
            AmbientMode currentMode = RenderSettings.ambientMode;

            // ApplyCameraFeatures() can run from both Update and LateUpdate. If
            // the value is still ours, do not interpret it as a new zone reading;
            // use the last ambient value supplied by the game instead.
            bool ownWrite = fullbrightWroteLastFrame &&
                            currentMode == AmbientMode.Flat &&
                            AmbientColorsClose(currentLight, fullbrightWrittenColor);

            Color gameLight = currentLight;
            AmbientMode gameMode = currentMode;
            if (ownWrite && fullbrightGameStateValid)
            {
                gameLight = fullbrightGameLight;
                gameMode = fullbrightGameMode;
            }
            else
            {
                fullbrightGameLight = currentLight;
                fullbrightGameMode = currentMode;
                fullbrightGameStateValid = true;
            }

            fullbrightZoneDark =
                (gameLight.r + gameLight.g + gameLight.b) / 3f < 0.36f;
            bool applyNow = !fullbrightOnlyDark || fullbrightZoneDark;

            if (!applyNow)
            {
                if (fullbrightCaptured)
                {
                    // Restore the latest game reading, not our previous Flat
                    // color. This is what makes leaving a dark zone visible.
                    fullbrightOriginalMode = gameMode;
                    fullbrightOriginalLight = gameLight;
                    RestoreFullbright();
                }
                else if (ownWrite && fullbrightGameStateValid)
                {
                    // Defensive recovery if another caller cleared only the
                    // capture flag while our write was still present.
                    RenderSettings.ambientMode = gameMode;
                    RenderSettings.ambientLight = gameLight;
                }
                fullbrightWroteLastFrame = false;
                return;
            }

            if (!fullbrightCaptured)
            {
                fullbrightOriginalMode = gameMode;
                fullbrightOriginalLight = gameLight;
                fullbrightCaptured = true;
            }
            else if (!ownWrite)
            {
                // The game replaced ambient after our previous write. Preserve
                // that new reading for the next dark/bright transition.
                fullbrightOriginalMode = gameMode;
                fullbrightOriginalLight = gameLight;
            }

            float brightness = Mathf.Clamp(fullbrightBrightness, 0.3f, 1.5f);
            Color written = new Color(
                Mathf.Clamp01(0.82f * brightness),
                Mathf.Clamp01(0.85f * brightness),
                Mathf.Clamp01(0.90f * brightness));
            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = written;
            fullbrightWrittenColor = written;
            fullbrightWroteLastFrame = true;
        }

        private static bool AmbientColorsClose(Color a, Color b)
        {
            return Mathf.Abs(a.r - b.r) < 0.004f &&
                   Mathf.Abs(a.g - b.g) < 0.004f &&
                   Mathf.Abs(a.b - b.b) < 0.004f;
        }

        private void RestoreFullbright()
        {
            if (!fullbrightCaptured && !fullbrightWroteLastFrame)
                return;

            try
            {
                if (fullbrightCaptured)
                {
                    RenderSettings.ambientMode = fullbrightOriginalMode;
                    RenderSettings.ambientLight = fullbrightOriginalLight;
                }
                else if (fullbrightGameStateValid)
                {
                    // Also recover if only the write flag survived a restore.
                    RenderSettings.ambientMode = fullbrightGameMode;
                    RenderSettings.ambientLight = fullbrightGameLight;
                }
            }
            catch { }

            fullbrightCaptured = false;
            fullbrightWroteLastFrame = false;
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

        // The game rewrites spotlight.intensity in its own Update every frame and
        // never touches spotAngle or innerSpotAngle. That asymmetry is the
        // whole design:
        //
        //   INTENSITY - while the switch is on we multiply the value the game
        //     itself wrote this very frame (its Update ran before LateUpdate,
        //     so spotlight.intensity IS the game's live value). When the switch
        //     goes off we write NOTHING: the game's next Update puts its own
        //     value back by itself. (The old code overwrote the game's value
        //     with a stale captured one every single frame, which froze the
        //     flashlight and made "off" change nothing at all.)
        //
        //   ANGLE - the game never writes it, so we remember the game's own value
        //     immediately before our very first write and hand it back exactly
        //     once when the switch is turned off. Nothing else ever touches it,
        //     so the remembered value cannot go stale.
        //
        // Runs in LateUpdate, after every game Update, so the values written
        // here are exactly the ones the frame is rendered with. Sliders apply
        // instantly - what you drag is what the light gets the next frame.
        private void ApplyFlashlightSettings()
        {
            List<FlashlightController> found = sceneFlashlights.Get();

            for (int i = 0; i < found.Count; i++)
            {
                FlashlightController controller = found[i];
                if (controller == null || !controller.enabled || controller.spotlight == null ||
                    !controller.gameObject.activeInHierarchy)
                    continue;

                // A skipped object does not run its Update, so its intensity
                // would be our own last write - never multiply that again.

                Light spotlight = controller.spotlight;

                // ---- Intensity: multiply the game's own live value ----
                if (flashlightIntensityEnabled)
                {
                    float gameIntensity = spotlight.intensity;
                    spotlight.intensity = gameIntensity * Mathf.Clamp(flashlightIntensityMultiplier, 0.1f, 10f);
                }

                // ---- Angle: the game never writes it ----
                FlashlightState state;
                bool hasState = flashlightStates.TryGetValue(controller, out state);

                if (flashlightAngleEnabled)
                {
                    if (!hasState)
                    {
                        state = new FlashlightState();
                        flashlightStates[controller] = state;
                        hasState = true;
                    }

                    if (!state.WroteAngle)
                    {
                        // First touch: remember the game's own angle exactly once.
                        state.RestAngle = spotlight.spotAngle;
                        state.WroteAngle = true;
                    }

                    spotlight.spotAngle = Mathf.Clamp(flashlightAngle, 1f, 180f);
                }
                else if (hasState && state.WroteAngle)
                {
                    // Switched off: hand the game's own angle back, exactly once.
                    spotlight.spotAngle = state.RestAngle;
                    state.WroteAngle = false;
                }
            }

            // Forget flashlights that no longer exist (level change, respawn).
            if (flashlightStates.Count > 0 && Time.frameCount % 300 == 0)
            {
                List<FlashlightController> dead = null;
                foreach (KeyValuePair<FlashlightController, FlashlightState> pair in flashlightStates)
                {
                    if (pair.Key == null)
                    {
                        if (dead == null)
                            dead = new List<FlashlightController>();
                        dead.Add(pair.Key);
                    }
                }

                if (dead != null)
                    for (int i = 0; i < dead.Count; i++)
                        flashlightStates.Remove(dead[i]);
            }
        }

        private void RestoreFlashlightStates()
        {
            foreach (KeyValuePair<FlashlightController, FlashlightState> pair in flashlightStates)
            {
                FlashlightController controller = pair.Key;
                FlashlightState state = pair.Value;
                if (controller == null || controller.spotlight == null || state == null)
                    continue;

                // Only the values we actually changed are handed back, each of
                // them exactly once. Intensity is never restored here: the game
                // rewrites it in its own Update every frame, so simply not
                // writing it restores it by itself.
                if (state.WroteAngle)
                    controller.spotlight.spotAngle = state.RestAngle;
            }

            flashlightStates.Clear();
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
            if (truck == null || (PlayerController.instance == null && ResolvePlayerTransform(localPlayer) == null))
            {
                featureStatus = "Truck or local player not found.";
                return;
            }

            Vector3 dest = truck.transform.position + Vector3.up * 0.15f;
            string failReason;
            if (!TeleportLocalPlayerCore(dest, out failReason))
            {
                featureStatus = failReason;
                return;
            }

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

        // 12-slot radial formation (local-space offsets: x = right, z = forward)
        // so TP All To Me / TP All To Truck never stacks teammates on top of each
        // other even in modded lobbies with >6 players.
        private static readonly Vector2[] TeleportRadialSlots =
        {
            new Vector2( 0.00f,  1.45f),
            new Vector2( 1.05f,  1.05f),
            new Vector2(-1.05f,  1.05f),
            new Vector2( 1.45f,  0.00f),
            new Vector2(-1.45f,  0.00f),
            new Vector2( 1.05f, -1.05f),
            new Vector2(-1.05f, -1.05f),
            new Vector2( 0.00f, -1.45f),
            new Vector2( 0.75f,  2.10f),
            new Vector2(-0.75f,  2.10f),
            new Vector2( 2.10f,  0.75f),
            new Vector2(-2.10f,  0.75f),
        };

        private sealed class PendingPlayerTeleport
        {
            public PlayerAvatar Player;
            public Vector3 Destination;
            public Quaternion Rotation;
            public int RetriesLeft;
            public float NextCheckTime;
        }

        private readonly List<PendingPlayerTeleport> pendingPlayerTeleports =
            new List<PendingPlayerTeleport>();

        private static bool playerSpawnMethodsResolved;
        private static MethodInfo cachedPlayerAvatarSpawnMethod;
        private static ParameterInfo[] cachedPlayerAvatarSpawnParams;
        private static MethodInfo cachedPlayerAvatarSpawnRpcMethod;
        private static ParameterInfo[] cachedPlayerAvatarSpawnRpcParams;

        private static bool playerTumbleMethodsResolved;
        private static MethodInfo cachedTumbleRequestMethod;
        private static ParameterInfo[] cachedTumbleRequestParams;
        private static MethodInfo cachedTumbleSetMethod;
        private static ParameterInfo[] cachedTumbleSetParams;

        private bool RequireHostAccess(string label)
        {
            RefreshHostState(true);
            if (!cachedHostOrSolo)
            {
                featureStatus = label + " is available only in host or solo mode.";
                return false;
            }
            return true;
        }

        private static void ResolvePlayerAvatarSpawnMethods()
        {
            if (playerSpawnMethodsResolved)
                return;
            playerSpawnMethodsResolved = true;

            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            try
            {
                MethodInfo[] methods = typeof(PlayerAvatar).GetMethods(flags);
                for (int i = 0; i < methods.Length; i++)
                {
                    MethodInfo m = methods[i];
                    if (m == null)
                        continue;

                    bool isSpawn = string.Equals(m.Name, "Spawn", StringComparison.Ordinal);
                    bool isSpawnRpc = !isSpawn && string.Equals(m.Name, "SpawnRPC", StringComparison.Ordinal);
                    if (!isSpawn && !isSpawnRpc)
                        continue;

                    ParameterInfo[] parms = m.GetParameters();
                    if (parms == null || parms.Length < 2)
                        continue;
                    if (parms[0].ParameterType != typeof(Vector3) ||
                        parms[1].ParameterType != typeof(Quaternion))
                        continue;

                    if (isSpawn)
                    {
                        if (cachedPlayerAvatarSpawnMethod == null ||
                            parms.Length < cachedPlayerAvatarSpawnParams.Length)
                        {
                            cachedPlayerAvatarSpawnMethod = m;
                            cachedPlayerAvatarSpawnParams = parms;
                        }
                    }
                    else
                    {
                        if (cachedPlayerAvatarSpawnRpcMethod == null ||
                            parms.Length < cachedPlayerAvatarSpawnRpcParams.Length)
                        {
                            cachedPlayerAvatarSpawnRpcMethod = m;
                            cachedPlayerAvatarSpawnRpcParams = parms;
                        }
                    }
                }
            }
            catch { }
        }

        private static object GetDefaultParamValue(ParameterInfo param)
        {
            if (param == null)
                return null;
            try
            {
                if (param.HasDefaultValue)
                    return param.DefaultValue;
            }
            catch { }

            Type t = param.ParameterType;
            if (t != null && t.IsValueType)
            {
                try { return Activator.CreateInstance(t); }
                catch { }
            }
            return null;
        }

        private static object[] BuildSpawnArgs(
            ParameterInfo[] parms,
            Vector3 position,
            Quaternion rotation,
            bool forPhotonRpc)
        {
            int count = parms != null ? parms.Length : 2;
            if (forPhotonRpc && count > 2 && parms != null)
            {
                Type lastType = parms[count - 1].ParameterType;
                if (lastType != null &&
                    string.Equals(lastType.Name, "PhotonMessageInfo", StringComparison.Ordinal))
                    count--;
            }

            if (count < 2)
                count = 2;

            object[] args = new object[count];
            args[0] = position;
            args[1] = rotation;
            for (int i = 2; i < count; i++)
                args[i] = GetDefaultParamValue(parms[i]);
            return args;
        }

        private static PhotonView ResolvePlayerPhotonView(PlayerAvatar player)
        {
            if (player == null)
                return null;

            try
            {
                if (player.photonView != null)
                    return player.photonView;
            }
            catch { }

            try
            {
                return player.GetComponent<PhotonView>();
            }
            catch
            {
                return null;
            }
        }

        // Calls PlayerAvatar.Spawn dynamically so it stays compatible with both
        // R.E.P.O. 0.1-0.4 (Vector3, Quaternion) and 0.5.x+ signatures. Never sends
        // AllBuffered RPCs so late joiners never replay old teleports.
        private static bool InvokePlayerAvatarSpawn(
            PlayerAvatar player,
            Vector3 position,
            Quaternion rotation)
        {
            if (player == null)
                return false;

            ResolvePlayerAvatarSpawnMethods();

            if (cachedPlayerAvatarSpawnMethod != null)
            {
                try
                {
                    object[] args = BuildSpawnArgs(
                        cachedPlayerAvatarSpawnParams, position, rotation, false);
                    cachedPlayerAvatarSpawnMethod.Invoke(player, args);
                    return true;
                }
                catch { }
            }

            if (cachedPlayerAvatarSpawnRpcMethod != null)
            {
                try
                {
                    bool multiplayer = false;
                    try { multiplayer = SemiFunc.IsMultiplayer(); } catch { }

                    PhotonView pv = multiplayer ? ResolvePlayerPhotonView(player) : null;
                    if (multiplayer && pv != null)
                    {
                        object[] rpcArgs = BuildSpawnArgs(
                            cachedPlayerAvatarSpawnRpcParams, position, rotation, true);
                        pv.RPC("SpawnRPC", RpcTarget.All, rpcArgs);
                        return true;
                    }

                    object[] directArgs = BuildSpawnArgs(
                        cachedPlayerAvatarSpawnRpcParams, position, rotation, false);
                    cachedPlayerAvatarSpawnRpcMethod.Invoke(player, directArgs);
                    return true;
                }
                catch { }
            }

            return false;
        }

        private static void ResolvePlayerTumbleMethods()
        {
            if (playerTumbleMethodsResolved)
                return;
            playerTumbleMethodsResolved = true;

            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            try
            {
                MethodInfo[] methods = typeof(PlayerTumble).GetMethods(flags);
                for (int i = 0; i < methods.Length; i++)
                {
                    MethodInfo m = methods[i];
                    if (m == null)
                        continue;

                    bool isReq = string.Equals(m.Name, "TumbleRequest", StringComparison.Ordinal);
                    bool isSet = !isReq && string.Equals(m.Name, "TumbleSet", StringComparison.Ordinal);
                    if (!isReq && !isSet)
                        continue;

                    ParameterInfo[] parms = m.GetParameters();
                    if (parms == null || parms.Length < 2)
                        continue;
                    if (parms[0].ParameterType != typeof(bool) ||
                        parms[1].ParameterType != typeof(bool))
                        continue;

                    if (isReq)
                    {
                        if (cachedTumbleRequestMethod == null ||
                            parms.Length < cachedTumbleRequestParams.Length)
                        {
                            cachedTumbleRequestMethod = m;
                            cachedTumbleRequestParams = parms;
                        }
                    }
                    else
                    {
                        if (cachedTumbleSetMethod == null ||
                            parms.Length < cachedTumbleSetParams.Length)
                        {
                            cachedTumbleSetMethod = m;
                            cachedTumbleSetParams = parms;
                        }
                    }
                }
            }
            catch { }
        }

        private static bool IsPlayerTumbling(PlayerAvatar player)
        {
            PlayerTumble tumble = GetPlayerTumble(player);
            if (tumble == null)
                return false;

            return GetMemberBool(tumble, typeof(PlayerTumble), "isTumbling");
        }

        private static void InvokeTumbleBoolMethod(
            PlayerTumble tumble,
            MethodInfo method,
            ParameterInfo[] parms,
            bool arg0,
            bool arg1)
        {
            if (tumble == null || method == null || parms == null || parms.Length < 2)
                return;

            try
            {
                object[] args = new object[parms.Length];
                args[0] = arg0;
                args[1] = arg1;
                for (int i = 2; i < parms.Length; i++)
                    args[i] = GetDefaultParamValue(parms[i]);
                method.Invoke(tumble, args);
            }
            catch { }
        }

        private static void StopPlayerTumble(PlayerAvatar player, Vector3 dest)
        {
            PlayerTumble tumble = GetPlayerTumble(player);
            if (tumble == null)
                return;

            if (!GetMemberBool(tumble, typeof(PlayerTumble), "isTumbling"))
                return;

            ResolvePlayerTumbleMethods();
            InvokeTumbleBoolMethod(tumble, cachedTumbleRequestMethod, cachedTumbleRequestParams, false, false);
            if (GetMemberBool(tumble, typeof(PlayerTumble), "isTumbling"))
                InvokeTumbleBoolMethod(tumble, cachedTumbleSetMethod, cachedTumbleSetParams, false, false);

            try
            {
                PhysGrabObject tumblePhys = ReadGame<PhysGrabObject>(tumble, "physGrabObject");
                if (tumblePhys != null)
                {
                    tumblePhys.Teleport(dest + Vector3.up * 0.25f, Quaternion.identity);
                    ResetPlayerRigidbody(tumblePhys.transform, dest + Vector3.up * 0.25f, true);
                }
            }
            catch { }

            try
            {
                Rigidbody tumbleRb = ReadGame<Rigidbody>(tumble, "rb");
                if (tumbleRb != null)
                {
                    tumbleRb.position = dest + Vector3.up * 0.25f;
                    tumbleRb.velocity = Vector3.zero;
                    tumbleRb.angularVelocity = Vector3.zero;
                }
            }
            catch { }
        }

        private static PlayerDeathHead ResolvePlayerDeathHead(PlayerAvatar player)
        {
            if (player == null)
                return null;

            try
            {
                PlayerDeathHead direct = ReadGame<PlayerDeathHead>(player, "playerDeathHead");
                if (direct != null && direct.gameObject.activeInHierarchy &&
                    ReadGame(direct, "triggered", false))
                    return direct;
            }
            catch { }

            PlayerDeathHead fallback = null;
            try
            {
                List<PlayerDeathHead> heads = sceneDeathHeads.Get();
                for (int i = 0; i < heads.Count; i++)
                {
                    PlayerDeathHead head = heads[i];
                    if (head == null || !head.gameObject.activeInHierarchy)
                        continue;

                    PlayerAvatar owner = ReadGame<PlayerAvatar>(head, "playerAvatar");
                    if (owner != player)
                        continue;

                    if (ReadGame(head, "triggered", false))
                        return head;

                    if (fallback == null)
                        fallback = head;
                }
            }
            catch { }

            return fallback;
        }

        private static bool TeleportDeadHead(PlayerAvatar player, Vector3 dest)
        {
            PlayerDeathHead head = ResolvePlayerDeathHead(player);
            if (head == null)
                return false;

            Vector3 headDest = dest + Vector3.up * 0.35f;
            try
            {
                PhysGrabObject phys = ReadGame<PhysGrabObject>(head, "physGrabObject");
                if (phys == null)
                    phys = head.GetComponent<PhysGrabObject>();
                if (phys == null)
                    phys = head.GetComponentInChildren<PhysGrabObject>(true);

                if (phys != null)
                {
                    phys.Teleport(headDest, Quaternion.identity);
                    ResetPlayerRigidbody(phys.transform, headDest, true);
                    return true;
                }

                head.transform.position = headDest;
                ResetPlayerRigidbody(head.transform, headDest, true);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private bool TryResolvePlayerLivePosition(
            PlayerAvatar player,
            out Vector3 position,
            out Transform rootTransform)
        {
            position = Vector3.zero;
            rootTransform = null;

            if (player == null)
                return false;

            bool isLocal = IsLocalPlayer(player);

            if (IsPlayerDeadSet(player))
            {
                PlayerDeathHead head = ResolvePlayerDeathHead(player);
                if (head != null)
                {
                    PhysGrabObject headPhys = ReadGame<PhysGrabObject>(head, "physGrabObject");
                    Transform headTr = headPhys != null ? headPhys.transform : head.transform;
                    if (headTr != null)
                    {
                        position = headTr.position;
                        rootTransform = head.transform;
                        return true;
                    }
                }
            }

            if (IsPlayerTumbling(player))
            {
                PlayerTumble tumble = GetPlayerTumble(player);
                if (tumble != null)
                {
                    PhysGrabObject tumblePhys = ReadGame<PhysGrabObject>(tumble, "physGrabObject");
                    Transform tumbleTr = tumblePhys != null ? tumblePhys.transform : tumble.transform;
                    if (tumbleTr != null)
                    {
                        position = tumbleTr.position;
                        rootTransform = player.transform;
                        return true;
                    }
                }
            }

            if (isLocal && PlayerController.instance != null)
            {
                position = PlayerController.instance.transform.position;
                rootTransform = PlayerController.instance.transform;
                return true;
            }

            Transform tr = ResolvePlayerTransform(player);
            if (tr != null)
            {
                position = tr.position;
                rootTransform = player.transform;
                return true;
            }

            return false;
        }

        private Vector3 ResolvePlayerLiveForward(PlayerAvatar player, bool preferLocalCamera)
        {
            if (preferLocalCamera)
            {
                Camera cam = GetCachedMainCamera();
                if (cam != null)
                {
                    Vector3 camFwd = cam.transform.forward;
                    camFwd.y = 0f;
                    if (camFwd.sqrMagnitude > 0.001f)
                        return camFwd.normalized;
                }
            }

            Transform tr = ResolvePlayerTransform(player);
            if (tr != null)
            {
                Vector3 fwd = tr.forward;
                fwd.y = 0f;
                if (fwd.sqrMagnitude > 0.001f)
                    return fwd.normalized;
            }

            return Vector3.forward;
        }

        private static bool IsTeleportObstacle(
            Collider col,
            Transform ignoreRootA,
            Transform ignoreRootB)
        {
            if (col == null || col.isTrigger)
                return false;

            Transform ct = col.transform;
            if (ct == null)
                return false;

            if (ignoreRootA != null && (ct == ignoreRootA || ct.IsChildOf(ignoreRootA)))
                return false;
            if (ignoreRootB != null && (ct == ignoreRootB || ct.IsChildOf(ignoreRootB)))
                return false;

            try
            {
                if (ct.GetComponentInParent<PlayerAvatar>() != null ||
                    ct.GetComponentInParent<PlayerController>() != null ||
                    ct.GetComponentInParent<PlayerTumble>() != null ||
                    ct.GetComponentInParent<PhysGrabObject>() != null)
                    return false;
            }
            catch { }

            return true;
        }

        private static bool IsTeleportLineClear(
            Vector3 origin,
            Vector3 dest,
            Transform ignoreRootA,
            Transform ignoreRootB)
        {
            Vector3 a = origin + Vector3.up * 0.75f;
            Vector3 b = dest + Vector3.up * 0.75f;
            Vector3 delta = b - a;
            float dist = delta.magnitude;
            if (dist < 0.05f)
                return true;

            try
            {
                RaycastHit[] hits = Physics.RaycastAll(
                    a,
                    delta / dist,
                    dist,
                    Physics.DefaultRaycastLayers,
                    QueryTriggerInteraction.Ignore);

                for (int i = 0; i < hits.Length; i++)
                {
                    if (IsTeleportObstacle(hits[i].collider, ignoreRootA, ignoreRootB))
                        return false;
                }
            }
            catch { }

            return true;
        }

        private static bool TrySnapTeleportCandidate(
            Vector3 anchorPos,
            Vector3 candidate,
            Transform ignoreRootA,
            Transform ignoreRootB,
            out Vector3 safePos)
        {
            safePos = candidate;

            if (!IsTeleportLineClear(anchorPos, candidate, ignoreRootA, ignoreRootB))
                return false;

            NavMeshHit navHit;
            if (NavMesh.SamplePosition(candidate, out navHit, 1.35f, NavMesh.AllAreas))
            {
                Vector2 flatDiff = new Vector2(
                    navHit.position.x - candidate.x,
                    navHit.position.z - candidate.z);

                if (Mathf.Abs(navHit.position.y - anchorPos.y) <= 1.15f &&
                    flatDiff.magnitude <= 1.25f &&
                    IsTeleportLineClear(anchorPos, navHit.position, ignoreRootA, ignoreRootB))
                {
                    safePos = navHit.position + Vector3.up * 0.12f;
                    return true;
                }
            }

            // Fallback for valid floors without a NavMesh (e.g. inside the truck).
            try
            {
                RaycastHit floorHit;
                if (Physics.Raycast(
                    candidate + Vector3.up * 0.85f,
                    Vector3.down,
                    out floorHit,
                    2.1f,
                    Physics.DefaultRaycastLayers,
                    QueryTriggerInteraction.Ignore))
                {
                    if (Mathf.Abs(floorHit.point.y - anchorPos.y) <= 1.15f &&
                        IsTeleportLineClear(anchorPos, floorHit.point, ignoreRootA, ignoreRootB))
                    {
                        safePos = floorHit.point + Vector3.up * 0.12f;
                        return true;
                    }
                }
            }
            catch { }

            return false;
        }

        private static Vector3 ResolveSafeSingleArrival(
            Vector3 anchorPos,
            Vector3 flatForward,
            float preferredDist,
            Transform ignoreRootA,
            Transform ignoreRootB)
        {
            if (flatForward.sqrMagnitude < 0.001f)
                flatForward = Vector3.forward;
            else
                flatForward = new Vector3(flatForward.x, 0f, flatForward.z).normalized;

            Vector3 flatRight = new Vector3(flatForward.z, 0f, -flatForward.x);
            float nearDist = preferredDist * 0.60f;

            Vector3[] offsets =
            {
                flatForward * preferredDist,
                (flatForward * 0.85f + flatRight * 0.75f).normalized * preferredDist,
                (flatForward * 0.85f - flatRight * 0.75f).normalized * preferredDist,
                flatRight * preferredDist,
                -flatRight * preferredDist,
                -flatForward * preferredDist,
                flatForward * nearDist,
                -flatForward * nearDist,
            };

            for (int i = 0; i < offsets.Length; i++)
            {
                Vector3 safePos;
                if (TrySnapTeleportCandidate(
                    anchorPos, anchorPos + offsets[i], ignoreRootA, ignoreRootB, out safePos))
                    return safePos;
            }

            return anchorPos + Vector3.up * 0.15f;
        }

        private static Vector3 ResolveSafeSlotPosition(
            Vector3 anchorPos,
            Vector3 flatForward,
            int slotIndex,
            Transform ignoreRootA,
            Transform ignoreRootB)
        {
            if (flatForward.sqrMagnitude < 0.001f)
                flatForward = Vector3.forward;
            else
                flatForward = new Vector3(flatForward.x, 0f, flatForward.z).normalized;

            Vector3 flatRight = new Vector3(flatForward.z, 0f, -flatForward.x);
            int count = TeleportRadialSlots.Length;

            for (int attempt = 0; attempt < count; attempt++)
            {
                Vector2 slot = TeleportRadialSlots[(slotIndex + attempt) % count];
                Vector3 candidate = anchorPos + flatRight * slot.x + flatForward * slot.y;
                Vector3 safePos;
                if (TrySnapTeleportCandidate(anchorPos, candidate, ignoreRootA, ignoreRootB, out safePos))
                    return safePos;
            }

            return anchorPos + Vector3.up * 0.15f;
        }

        private static Quaternion LookTowardAnchor(Vector3 fromPos, Vector3 anchorPos, Vector3 fallbackForward)
        {
            Vector3 dir = anchorPos - fromPos;
            dir.y = 0f;
            if (dir.sqrMagnitude > 0.001f)
                return Quaternion.LookRotation(dir.normalized, Vector3.up);

            Vector3 fb = new Vector3(-fallbackForward.x, 0f, -fallbackForward.z);
            return fb.sqrMagnitude > 0.001f
                ? Quaternion.LookRotation(fb.normalized, Vector3.up)
                : Quaternion.identity;
        }

        private static void ResetPlayerRigidbody(Transform target, Vector3? snapPos = null, bool movePos = false)
        {
            if (target == null)
                return;

            try
            {
                Rigidbody rb = target.GetComponent<Rigidbody>();
                if (rb == null)
                    rb = target.GetComponentInChildren<Rigidbody>();
                if (rb != null)
                {
                    if (movePos && snapPos.HasValue)
                        rb.position = snapPos.Value;
                    rb.velocity = Vector3.zero;
                    rb.angularVelocity = Vector3.zero;
                }
            }
            catch { }
        }

        // Local movement in R.E.P.O. is owned by PlayerController.instance (PlayerAvatar
        // only follows it), so every self-teleport must move PlayerController + Rigidbody
        // and clear any active tumble instead of only touching playerTransform.
        private bool TeleportLocalPlayerCore(Vector3 position, out string failReason)
        {
            failReason = null;
            RefreshLocalPlayer(true);

            if (localPlayer != null && IsPlayerDeadSet(localPlayer))
            {
                RefreshHostState(true);
                if (cachedHostOrSolo && TeleportDeadHead(localPlayer, position))
                    return true;

                failReason = "Cannot self-teleport while dead.";
                return false;
            }

            PlayerController controller = PlayerController.instance;
            Transform avatarTr = ResolvePlayerTransform(localPlayer);
            if (controller == null && avatarTr == null)
            {
                failReason = "Local player transform not found.";
                return false;
            }

            bool wasNoclip = noclipEnabled;
            if (wasNoclip)
            {
                try { SetNoclipEnabled(false); } catch { }
            }

            try
            {
                if (localPlayer != null)
                    StopPlayerTumble(localPlayer, position);

                if (controller != null)
                {
                    controller.transform.position = position;

                    Rigidbody controllerRb = controller.GetComponent<Rigidbody>();
                    if (controllerRb != null)
                    {
                        controllerRb.position = position;
                        controllerRb.velocity = Vector3.zero;
                        controllerRb.angularVelocity = Vector3.zero;
                    }

                    Rigidbody fieldRb = ReadGame<Rigidbody>(controller, "rb");
                    if (fieldRb != null && fieldRb != controllerRb)
                    {
                        fieldRb.position = position;
                        fieldRb.velocity = Vector3.zero;
                        fieldRb.angularVelocity = Vector3.zero;
                    }
                }

                if (localPlayer != null)
                {
                    localPlayer.transform.position = position;
                    ResetPlayerRigidbody(localPlayer.transform, position, true);

                    if (avatarTr != null && avatarTr != localPlayer.transform)
                    {
                        avatarTr.position = position;
                        ResetPlayerRigidbody(avatarTr, position, true);
                    }
                }
            }
            finally
            {
                if (wasNoclip)
                {
                    try { SetNoclipEnabled(true); } catch { }
                }
            }

            return true;
        }

        private void EnqueuePlayerTeleportStabilize(
            PlayerAvatar player,
            Vector3 dest,
            Quaternion rot)
        {
            if (player == null)
                return;

            for (int i = pendingPlayerTeleports.Count - 1; i >= 0; i--)
            {
                if (pendingPlayerTeleports[i].Player == player)
                    pendingPlayerTeleports.RemoveAt(i);
            }

            pendingPlayerTeleports.Add(new PendingPlayerTeleport
            {
                Player = player,
                Destination = dest,
                Rotation = rot,
                RetriesLeft = 2,
                NextCheckTime = Time.unscaledTime + 0.16f
            });
        }

        // Follow-up stabilization for remote players who were mid-tumble or mid-physics
        // when SpawnRPC arrived. Zero cost when idle; cancels immediately once arrived.
        private void PlayerTeleportStabilizeTick()
        {
            if (pendingPlayerTeleports.Count == 0)
                return;

            if (!cachedHostOrSolo)
            {
                pendingPlayerTeleports.Clear();
                return;
            }

            float now = Time.unscaledTime;
            for (int i = pendingPlayerTeleports.Count - 1; i >= 0; i--)
            {
                PendingPlayerTeleport item = pendingPlayerTeleports[i];
                if (item == null || item.Player == null || IsPlayerDeadSet(item.Player))
                {
                    pendingPlayerTeleports.RemoveAt(i);
                    continue;
                }

                if (now < item.NextCheckTime)
                    continue;

                Vector3 livePos;
                Transform unusedRoot;
                if (TryResolvePlayerLivePosition(item.Player, out livePos, out unusedRoot) &&
                    Vector3.Distance(livePos, item.Destination) <= 2.2f)
                {
                    pendingPlayerTeleports.RemoveAt(i);
                    continue;
                }

                if (item.RetriesLeft <= 0)
                {
                    pendingPlayerTeleports.RemoveAt(i);
                    continue;
                }

                item.RetriesLeft--;
                item.NextCheckTime = now + 0.18f;

                try
                {
                    StopPlayerTumble(item.Player, item.Destination);
                    InvokePlayerAvatarSpawn(item.Player, item.Destination, item.Rotation);
                    Transform tr = ResolvePlayerTransform(item.Player);
                    if (tr != null)
                    {
                        tr.position = item.Destination;
                        ResetPlayerRigidbody(tr, item.Destination, true);
                    }
                }
                catch
                {
                    pendingPlayerTeleports.RemoveAt(i);
                }
            }
        }

        // Host-authoritative teleport of another player (alive, tumbling, or dead head).
        private bool TeleportRemotePlayerCore(
            PlayerAvatar player,
            Vector3 dest,
            Quaternion rot,
            bool enqueueStabilize,
            out bool movedAsDeadHead)
        {
            movedAsDeadHead = false;
            if (player == null)
                return false;

            if (IsLocalPlayer(player))
            {
                string unusedReason;
                return TeleportLocalPlayerCore(dest, out unusedReason);
            }

            if (IsPlayerDeadSet(player))
            {
                if (TeleportDeadHead(player, dest))
                {
                    movedAsDeadHead = true;
                    return true;
                }
                return false;
            }

            StopPlayerTumble(player, dest);

            bool spawned = InvokePlayerAvatarSpawn(player, dest, rot);

            Transform target = ResolvePlayerTransform(player);
            try
            {
                player.transform.position = dest;
                ResetPlayerRigidbody(player.transform, dest, true);

                if (target != null && target != player.transform)
                {
                    target.position = dest;
                    ResetPlayerRigidbody(target, dest, true);
                }
            }
            catch { }

            bool multiplayer = false;
            try { multiplayer = SemiFunc.IsMultiplayer(); } catch { }

            if (enqueueStabilize && multiplayer && spawned)
                EnqueuePlayerTeleportStabilize(player, dest, rot);

            return spawned || (!multiplayer && target != null);
        }

        private void TeleportPlayerToMeDirect(PlayerAvatar player)
        {
            if (!RequireHostAccess("Teleporting players"))
                return;

            RefreshLocalPlayer(true);
            Vector3 myPos;
            Transform myRoot;
            if (player == null || !TryResolvePlayerLivePosition(localPlayer, out myPos, out myRoot))
            {
                featureStatus = "Player transform not found. Refresh the Players list.";
                RefreshPlayers();
                return;
            }

            try
            {
                Vector3 myFwd = ResolvePlayerLiveForward(localPlayer, true);
                Vector3 dest = ResolveSafeSingleArrival(
                    myPos, myFwd, 1.35f, myRoot, player.transform);
                Quaternion rot = LookTowardAnchor(dest, myPos, myFwd);

                bool movedDead;
                if (!TeleportRemotePlayerCore(player, dest, rot, true, out movedDead))
                {
                    featureStatus = IsPlayerDeadSet(player)
                        ? "Dead head not found: " + GetPlayerDisplayName(player) + "."
                        : "Teleport failed for: " + GetPlayerDisplayName(player) + ".";
                    return;
                }

                featureStatus = movedDead
                    ? "Teleported dead head to you: " + GetPlayerDisplayName(player) + "."
                    : "Teleported " + GetPlayerDisplayName(player) + " to you.";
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

            RefreshPlayers();
            RefreshLocalPlayer(true);

            Vector3 anchorPos = Vector3.zero;
            Vector3 anchorFwd = Vector3.forward;
            Transform anchorIgnore = localPlayer != null ? localPlayer.transform : null;

            if (!toMe)
            {
                TruckSafetySpawnPoint truck = TruckSafetySpawnPoint.instance;
                if (truck == null)
                {
                    featureStatus = "Truck not found.";
                    return;
                }
                anchorPos = truck.transform.position;
                anchorFwd = truck.transform.forward;
                anchorFwd.y = 0f;
                if (anchorFwd.sqrMagnitude < 0.001f)
                    anchorFwd = Vector3.forward;
                else
                    anchorFwd.Normalize();
            }
            else
            {
                if (!TryResolvePlayerLivePosition(localPlayer, out anchorPos, out anchorIgnore))
                {
                    featureStatus = "Local player transform not found.";
                    return;
                }
                anchorFwd = ResolvePlayerLiveForward(localPlayer, true);
            }

            if (toMe && playerEntries.Count == 0)
            {
                featureStatus = "No other players to teleport.";
                return;
            }

            int aliveMoved = 0;
            int deadMoved = 0;
            int slot = 0;

            for (int i = 0; i < playerEntries.Count; i++)
            {
                PlayerAvatar player = playerEntries[i];
                if (player == null || IsLocalPlayer(player))
                    continue;

                Vector3 dest = ResolveSafeSlotPosition(
                    anchorPos, anchorFwd, slot, anchorIgnore, player.transform);
                Quaternion rot = toMe
                    ? LookTowardAnchor(dest, anchorPos, anchorFwd)
                    : Quaternion.LookRotation(anchorFwd, Vector3.up);
                slot++;

                try
                {
                    bool movedDead;
                    if (TeleportRemotePlayerCore(player, dest, rot, true, out movedDead))
                    {
                        if (movedDead)
                            deadMoved++;
                        else
                            aliveMoved++;
                    }
                }
                catch { }
            }

            if (!toMe)
            {
                string unusedReason;
                if (TeleportLocalPlayerCore(anchorPos + Vector3.up * 0.15f, out unusedReason))
                    aliveMoved++;
            }

            int total = aliveMoved + deadMoved;
            if (toMe)
            {
                if (deadMoved > 0 && aliveMoved > 0)
                    featureStatus = Loc.T("Teleported to you: ") + aliveMoved + Loc.T(" alive, ") + deadMoved + Loc.T(" dead.");
                else if (deadMoved > 0)
                    featureStatus = "Teleported dead heads to you: " + deadMoved + ".";
                else
                    featureStatus = "Teleported players to you: " + total + ".";
            }
            else
            {
                if (deadMoved > 0 && aliveMoved > 0)
                    featureStatus = Loc.T("Teleported to truck: ") + aliveMoved + Loc.T(" alive, ") + deadMoved + Loc.T(" dead.");
                else
                    featureStatus = "Teleported to truck: " + total + ".";
            }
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

            if (PlayerController.instance == null && ResolvePlayerTransform(localPlayer) == null)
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
                    Vector3 dest = ResolveSafeSingleArrival(
                        point.transform.position,
                        point.transform.forward,
                        1.15f,
                        localPlayer != null ? localPlayer.transform : null,
                        null);
                    string failReason;
                    if (!TeleportLocalPlayerCore(dest, out failReason))
                    {
                        featureStatus = failReason;
                        return;
                    }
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

        // Dead player ESP box palette (alive players and monsters pull their
        // live box colour from the category's selected Design colour via GetEspBoxColors).
        private static readonly Color playerBoxDead =
            new Color(0.56f, 0.61f, 0.66f, 0.44f);
        private static readonly Color playerBoxDeadEdge =
            new Color(0.56f, 0.61f, 0.66f, 0.09f);

        // The box describes the size of the character, not its pose: following the live bounds
        // made it pulse with every step, arm swing and head turn. The size is measured a few
        // times per second and ignores small changes; the position follows the body every frame.
        // Measured values are applied directly so label anchors never ease behind the body.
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

            // The label anchor uses this shape's Top value. Apply the measured
            // shape directly so a player label cannot lag behind the body while
            // the silhouette size catches up.
            shape.Half = shape.TargetHalf;
            shape.Bottom = shape.TargetBottom;
            shape.Top = shape.TargetTop;
            shape.SeenFrame = Time.frameCount;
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

            // Keep the box and its design-label anchors on the same stateless
            // pixel grid at every distance; DrawEspScreenBox / DrawEspHealthBar
            // handle their own minimum visible size so labels never snap away
            // when a distant silhouette shrinks below a pixel threshold.
            float rawWidth = xMax - xMin;
            float rawHeight = yMax - yMin;
            if (rawWidth <= 0f || rawHeight <= 0f)
                return false;

            shape.Width = Mathf.Max(1f, Mathf.Round(rawWidth));
            shape.Height = Mathf.Max(1f, Mathf.Round(rawHeight));

            Vector2 topLeft = new Vector2(
                Mathf.Round((xMin + xMax - shape.Width) * 0.5f),
                Mathf.Round((yMin + yMax - shape.Height) * 0.5f));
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
            bool drawHealth = espPlayerHealth;
            Color previousColor = GUI.color;
            SyncEspFontSize(EspLabelFontSize);
            Rect screenClip = new Rect(0f, 0f, Screen.width, Screen.height);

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
                // Gameplay labels and boxes use the live transform directly.
                // FollowEsp is for overlays that intentionally need smoothing;
                // it must not leave a player label behind its object.
                Vector3 position = body.position;
                PlayerEspShape shape = GetPlayerEspShape(player, body, position);

                // Measure the silhouette even with the box hidden: the design
                // points and health bar are positioned around the object.
                Rect boxRect = default(Rect);
                bool hasBounds = (drawBox || drawLabel || drawHealth) &&
                                 TryGetPlayerEspBoxRect(cam, player, shape, position, out boxRect);
                bool hasBox = drawBox && hasBounds;
                bool hasHealth = drawHealth && hasBounds;

                Vector3 world = position + Vector3.up * shape.Top;
                Vector3 viewport = EspWorldToViewport(cam, world);
                bool inView = EspIsViewportVisible(viewport);
                float distance = Vector3.Distance(playerPosition, position);

                // Every snapline starts at the bottom centre of the screen.
                if (espPlayerSnaplines && viewport.z > 0f)
                {
                    Color snapColor = GetEspDesignColor(EspTargetPlayers);
                    snapColor.a = 1f;
                    DrawEspSnapline(
                        EspViewportToScreen(viewport),
                        ApplyEspDistanceFade(snapColor, distance));
                }

                if (!hasBox && !hasHealth && !inView)
                    continue;

                if (hasBox)
                {
                    Color boxBracket;
                    Color boxEdge;
                    GetEspBoxColors(EspTargetPlayers, isDead, out boxBracket, out boxEdge);
                    DrawEspScreenBox(
                        boxRect,
                        ApplyEspDistanceFade(boxBracket, distance),
                        ApplyEspDistanceFade(boxEdge, distance));
                }

                if (hasHealth)
                {
                    float ratio;
                    if (TryGetPlayerEspHealth(player, isDead, out ratio))
                        DrawEspHealthBar(boxRect, ratio, isDead, distance);
                }

                if (!drawLabel || !inView)
                    continue;

                int meters;
                Vector2 labelPos = EspGameplayLabelScreen(viewport, distance, out meters);
                Color labelColor = GetEspDesignColor(EspTargetPlayers);
                labelColor.a = isDead ? 0.88f : 0.94f;
                labelColor = ApplyEspDistanceFade(labelColor, distance);

                string name = espPlayerShowName ? GetPlayerEspName(player) : null;
                DrawEspDesignLabels(
                    EspTargetPlayers, id, hasBounds ? boxRect : default(Rect), labelPos,
                    name, meters, espPlayerShowName, espPlayerShowDistance,
                    labelColor, distance, screenClip, false);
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

            // Compiled accessor: same member, same value, no per-call reflection overhead.
            Func<object, object> getter = InsightwareReflectionCache.MemberGetter(instance.GetType(), memberName);
            if (getter == null)
                return null;

            try
            {
                return getter(instance);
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

        // Shared formatting for monster/player ESP labels. When a primary label exists,
        // the rounded distance is rendered as a second, centered line by ESPStyle.
        // Distance-only labels stay on one line because there is no name to place above them.
        // IL1 items use BuildEspItemLabelText instead: one line in the same plate.
        private static string BuildEspLabelText(string primaryText, int roundedDistance, bool showDistance)
        {
            if (!showDistance)
                return primaryText;

            string distanceText = roundedDistance.ToString() + "m";
            if (string.IsNullOrEmpty(primaryText))
                return distanceText;

            return primaryText + "\n[" + distanceText + "]";
        }

        // Item text builder retained for callers that want the legacy combined
        // plate. Gameplay design labels pass includeDistance=false and render
        // the primary and distance chips independently.
        private static string BuildEspItemLabelText(
            string primaryText, int roundedDistance, bool showDistance)
        {
            if (!showDistance)
                return primaryText;

            string distanceText = roundedDistance.ToString() + "m";
            if (string.IsNullOrEmpty(primaryText))
                return distanceText;

            return primaryText + " · " + distanceText;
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

            // Same name / distance layout as monsters; IL1 items have their own
            // single-line format. An empty primary yields distance-only/empty text.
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

            bool drawLabel = espShowName || espShowDistance;
            Color previousColor = GUI.color;
            SyncEspFontSize(EspLabelFontSize);
            Rect screenClip = new Rect(0f, 0f, Screen.width, Screen.height);

            // Always start with an empty ring batch so no stale request can leak in.
            espRingRequests.Clear();

            for (int i = 0; i < director.enemiesSpawned.Count; i++)
            {
                EnemyParent parent = director.enemiesSpawned[i];
                if (parent == null || parent.EnableObject == null ||
                    !parent.EnableObject.activeInHierarchy)
                    continue;

                try
                {
                    Enemy enemy = GetEnemyFromParent(parent);
                    if (IsMonsterEspInactiveOrDead(enemy, parent))
                        continue;

                    int id = parent.GetInstanceID();
                    // Use the current live CenterTransform, never a cached/smoothed point.
                    Vector3 position = enemy.CenterTransform.position;
                    Vector3 anchorWorld = position + Vector3.up * EspLabelHeightOffset;

                    float distance = Vector3.Distance(playerPosition, anchorWorld);
                    if (distance > espMaxDistance)
                        continue;

                    Vector3 viewport = EspWorldToViewport(cam, anchorWorld);
                    if (viewport.z <= 0f)
                        continue;
                    bool inView = EspIsViewportVisible(viewport);

                    if (espMonsterSnaplines)
                    {
                        Color snapColor = GetEspDesignColor(EspTargetMonsters);
                        snapColor.a = 1f;
                        DrawEspSnapline(
                            EspViewportToScreen(viewport),
                            ApplyEspDistanceFade(snapColor, distance));
                    }

                    Rect monsterBounds = default(Rect);
                    bool hasMonsterBounds = false;
                    // Bounds are needed by the design points even when Box,
                    // Ring and Health are all switched off.
                    if (espMonsterBox || espMonsterRing || espMonsterHealth || drawLabel)
                    {
                        hasMonsterBounds = DrawMonsterEspExtras(
                            cam, parent, enemy, position, distance, out monsterBounds);
                    }

                    if (!drawLabel || !inView)
                        continue;

                    string name = !string.IsNullOrEmpty(parent.enemyName)
                        ? CleanMonsterName(parent.enemyName)
                        : CleanMonsterName(enemy.gameObject.name);

                    int meters;
                    Vector2 screenPos = EspGameplayLabelScreen(viewport, distance, out meters);
                    Color labelColor = GetEspDesignColor(EspTargetMonsters);
                    labelColor.a = 0.92f;
                    labelColor = ApplyEspDistanceFade(labelColor, distance);

                    DrawEspDesignLabels(
                        EspTargetMonsters, id,
                        hasMonsterBounds ? monsterBounds : default(Rect), screenPos,
                        espShowName ? name : null, meters,
                        espShowName, espShowDistance,
                        labelColor, distance, screenClip, false);
                }
                catch (Exception ex)
                {
                    // One broken enemy must never black out the rest of ESP.
                    if (!loggedMonsterEspError)
                    {
                        loggedMonsterEspError = true;
                        UnityEngine.Debug.LogWarning("[RepoInsight] Monster ESP draw failed: " + ex);
                    }
                }
            }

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
        // Measures each live monster's active visible mesh renderers on the
        // current frame (cached once per frameCount, zero per-frame allocations
        // via GetRootRenderers). Never caches a world-space FeetRel offset from
        // enemy.transform (which stays parked at the spawn root on many prefabs
        // and used to make rings float in random rooms).
        private sealed class MonsterEspFit
        {
            public int Frame = -1;
            public Vector3 BoxCenter;
            public Vector3 BoxSize;
            public Vector3 FeetWorld;
            public float RingRadius;
            public bool HasLiveGeometry;
            public Vector3 LastValidSize;
            public float LastBottomOffset;
            public bool HasFallback;
        }

        private readonly Dictionary<int, MonsterEspFit> monsterEspFits =
            new Dictionary<int, MonsterEspFit>(64);

        private static readonly Dictionary<int, bool> enemyDespawnStateCache =
            new Dictionary<int, bool>(16);

        // One breadcrumb per session if a monster ever throws mid-draw.
        private bool loggedMonsterEspError;

        private static bool IsMonsterEspInactiveOrDead(Enemy enemy, EnemyParent parent)
        {
            if (enemy == null || !enemy.gameObject.activeInHierarchy ||
                enemy.CenterTransform == null || !enemy.CenterTransform.gameObject.activeInHierarchy)
                return true;

            Vector3 pos = enemy.CenterTransform.position;
            if (float.IsNaN(pos.x) || float.IsNaN(pos.y) || float.IsNaN(pos.z) ||
                float.IsInfinity(pos.x) || float.IsInfinity(pos.y) || float.IsInfinity(pos.z) ||
                pos.y < -150f)
                return true;

            int current;
            int max;
            bool dead;
            if (TryReadEnemyHealth(enemy, parent, out current, out max, out dead) && dead)
                return true;

            // Despawning monsters can leave EnableObject active briefly while
            // parked off-map or at their spawn root; drop them immediately.
            object stateObj = ReadMemberObject(enemy, "CurrentState") ??
                              ReadMemberObject(enemy, "currentState");
            if (stateObj != null)
            {
                int code;
                try { code = Convert.ToInt32(stateObj); }
                catch { code = int.MinValue; }

                bool isDespawn;
                if (code != int.MinValue && enemyDespawnStateCache.TryGetValue(code, out isDespawn))
                {
                    if (isDespawn)
                        return true;
                }
                else
                {
                    string stateName = stateObj.ToString();
                    isDespawn = !string.IsNullOrEmpty(stateName) &&
                                stateName.IndexOf("despawn", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (code != int.MinValue)
                        enemyDespawnStateCache[code] = isDespawn;
                    if (isDespawn)
                        return true;
                }
            }

            return false;
        }

        private static void AccumulateMonsterMeshBounds(
            Renderer[] renderers, Vector3 liveCenter, ref Bounds bounds, ref bool any)
        {
            if (renderers == null)
                return;

            // Reject particles, trails, lines, shadow proxies, inactive VFX and
            // any child renderer sitting >3.5 m away from CenterTransform
            // (projectiles, parked spawn props, detached sub-rigs).
            const float maxDistSqr = 3.5f * 3.5f;

            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer renderer = renderers[i];
                if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy)
                    continue;
                if (renderer.shadowCastingMode == ShadowCastingMode.ShadowsOnly)
                    continue;
                if (!(renderer is MeshRenderer) && !(renderer is SkinnedMeshRenderer))
                    continue;

                Bounds part = renderer.bounds;
                Vector3 c = part.center;
                Vector3 s = part.size;
                if (float.IsNaN(c.x) || float.IsNaN(c.y) || float.IsNaN(c.z) ||
                    float.IsInfinity(c.x) || float.IsInfinity(c.y) || float.IsInfinity(c.z))
                    continue;
                if (s.sqrMagnitude < 0.0001f || s.x > 10f || s.y > 10f || s.z > 10f)
                    continue;

                Vector3 delta = c - liveCenter;
                if (delta.x * delta.x + delta.y * delta.y + delta.z * delta.z > maxDistSqr)
                    continue;

                if (!any)
                {
                    bounds = part;
                    any = true;
                }
                else
                {
                    bounds.Encapsulate(part);
                }
            }
        }

        private bool TryGetMonsterEspFit(EnemyParent parent, Enemy enemy, out MonsterEspFit fit)
        {
            fit = null;
            if (enemy == null || enemy.CenterTransform == null)
                return false;

            int key = enemy.GetInstanceID();
            if (!monsterEspFits.TryGetValue(key, out fit))
            {
                if (monsterEspFits.Count > 128)
                    monsterEspFits.Clear();
                fit = new MonsterEspFit();
                monsterEspFits[key] = fit;
            }

            int frame = Time.frameCount;
            if (fit.Frame == frame)
                return true;

            Vector3 liveCenter = enemy.CenterTransform.position;
            Bounds bounds = default(Bounds);
            bool any = false;

            Transform enableRoot = parent != null && parent.EnableObject != null
                ? parent.EnableObject.transform
                : null;
            if (enableRoot != null)
                AccumulateMonsterMeshBounds(GetRootRenderers(enableRoot).Renderers, liveCenter, ref bounds, ref any);
            if (enableRoot == null || !enemy.transform.IsChildOf(enableRoot))
                AccumulateMonsterMeshBounds(GetRootRenderers(enemy.transform).Renderers, liveCenter, ref bounds, ref any);

            if (any && bounds.size.y >= 0.25f && bounds.size.x >= 0.05f && bounds.size.z >= 0.05f)
            {
                Vector3 size = new Vector3(
                    Mathf.Clamp(bounds.size.x, 0.35f, 4.2f),
                    Mathf.Clamp(bounds.size.y, 0.45f, 4.5f),
                    Mathf.Clamp(bounds.size.z, 0.35f, 4.2f));
                float minY = Mathf.Clamp(bounds.min.y, liveCenter.y - 2.6f, liveCenter.y + 0.15f);

                fit.BoxCenter = bounds.center;
                fit.BoxSize = size;
                fit.FeetWorld = new Vector3(bounds.center.x, minY + 0.02f, bounds.center.z);
                fit.RingRadius = Mathf.Clamp(Mathf.Max(size.x, size.z) * 0.56f + 0.05f, 0.35f, 2.8f);
                fit.LastValidSize = size;
                fit.LastBottomOffset = minY - liveCenter.y;
                fit.HasFallback = true;
                fit.HasLiveGeometry = true;
            }
            else
            {
                // Invisible enemies (e.g. Hidden) or 1-frame spawn poses: anchor
                // directly under live CenterTransform, never enemy.transform.
                Vector3 fallbackSize = fit.HasFallback ? fit.LastValidSize : new Vector3(1.0f, 1.9f, 1.0f);
                float bottomOffset = fit.HasFallback ? fit.LastBottomOffset : -0.95f;

                fit.BoxCenter = liveCenter;
                fit.BoxSize = fallbackSize;
                fit.FeetWorld = new Vector3(liveCenter.x, liveCenter.y + bottomOffset + 0.02f, liveCenter.z);
                fit.RingRadius = Mathf.Clamp(Mathf.Max(fallbackSize.x, fallbackSize.z) * 0.56f + 0.05f, 0.35f, 2.4f);
                fit.HasLiveGeometry = false;
            }

            fit.Frame = frame;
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
            if (xMax - xMin <= 0f || yMax - yMin <= 0f)
                return false;

            rect = Rect.MinMaxRect(xMin, yMin, xMax, yMax);
            return true;
        }

        // ---- Monster health tracking (host live + guest RPC sync) ----------
        // In R.E.P.O., EnemyHealth.Hurt runs only on the host / singleplayer
        // and broadcasts HurtRPC(_damage, ...) / DeathRPC(...) to guests
        // without changing the guest's local EnemyHealth.healthCurrent.
        // Without tracking those RPCs, non-host clients permanently see full HP.
        private sealed class EnemyClientHealthState
        {
            public int Current;
            public int Max;
            public int LastGameCurrent;
            public bool Dead;
            public bool SeenGameDead;
        }

        private static readonly Dictionary<int, EnemyClientHealthState> enemyClientHealthCache =
            new Dictionary<int, EnemyClientHealthState>(64);

        private static Type cachedEnemyHealthType;
        private static bool cachedEnemyHealthTypeResolved;

        private static Type GetEnemyHealthType()
        {
            if (!cachedEnemyHealthTypeResolved)
            {
                cachedEnemyHealthTypeResolved = true;
                cachedEnemyHealthType = InsightwarePatchUtil.FindType("EnemyHealth");
            }
            return cachedEnemyHealthType;
        }

        private static bool IsEnemyHealthAuthoritative()
        {
            try { return SemiFunc.IsMasterClientOrSingleplayer(); }
            catch { return true; }
        }

        private static bool IsValidUnityObject(object obj)
        {
            if (obj == null)
                return false;
            UnityEngine.Object uo = obj as UnityEngine.Object;
            return ReferenceEquals(uo, null) || uo != null;
        }

        private static int ReadHealthInt(
            object health, string primary, string fallback1, string fallback2, int defaultValue)
        {
            object raw = ReadMemberObject(health, primary);
            if (raw == null && fallback1 != null)
                raw = ReadMemberObject(health, fallback1);
            if (raw == null && fallback2 != null)
                raw = ReadMemberObject(health, fallback2);

            if (raw is int i) return i;
            if (raw is float f) return Mathf.RoundToInt(f);
            if (raw is double d) return Mathf.RoundToInt((float)d);
            return defaultValue;
        }

        private static object ResolveEnemyHealthObject(Enemy enemy, EnemyParent parent = null)
        {
            if (enemy == null)
                return null;

            object health = ReadMemberObject(enemy, "Health");
            if (IsValidUnityObject(health))
                return health;

            Type healthType = GetEnemyHealthType();
            if (healthType == null)
                return null;

            try
            {
                Component comp = enemy.GetComponent(healthType);
                if (comp != null)
                    return comp;

                comp = enemy.GetComponentInChildren(healthType, true);
                if (comp != null)
                    return comp;

                if (parent != null)
                {
                    comp = parent.GetComponentInChildren(healthType, true);
                    if (comp != null)
                        return comp;
                }
            }
            catch { }

            return null;
        }

        private static EnemyClientHealthState GetOrCreateEnemyHealthTrack(
            object healthObj, int gameCurrent, int gameMax, bool gameDead)
        {
            UnityEngine.Object uo = healthObj as UnityEngine.Object;
            if (uo == null)
                return null;

            int key = uo.GetInstanceID();
            EnemyClientHealthState state;
            if (!enemyClientHealthCache.TryGetValue(key, out state))
            {
                if (enemyClientHealthCache.Count > 256)
                    enemyClientHealthCache.Clear();

                int safeMax = Mathf.Max(1, gameMax);
                int safeCur = gameDead
                    ? 0
                    : Mathf.Clamp(gameCurrent >= 0 ? gameCurrent : safeMax, 0, safeMax);
                state = new EnemyClientHealthState
                {
                    Current = safeCur,
                    Max = safeMax,
                    LastGameCurrent = gameCurrent,
                    Dead = gameDead,
                    SeenGameDead = gameDead
                };
                enemyClientHealthCache[key] = state;
            }
            return state;
        }

        internal static void NotifyEnemyHealthHurtRpc(object healthObj, int damage)
        {
            if (!IsValidUnityObject(healthObj) || damage <= 0)
                return;

            // Host / singleplayer already updates EnemyHealth.healthCurrent directly.
            if (IsEnemyHealthAuthoritative())
                return;

            int gameMax = ReadHealthInt(healthObj, "health", "healthMax", "maxHealth", 0);
            if (gameMax <= 0)
                return;

            int gameCur = ReadHealthInt(healthObj, "healthCurrent", "currentHealth", null, gameMax);
            bool gameDead = ReadMemberObject(healthObj, "dead") is bool d && d;

            EnemyClientHealthState state = GetOrCreateEnemyHealthTrack(healthObj, gameCur, gameMax, gameDead);
            if (state == null)
                return;

            state.Max = Mathf.Max(1, gameMax);
            if (state.Dead && !gameDead)
            {
                // Enemy respawned without triggering OnSpawn on this client.
                state.Dead = false;
                state.SeenGameDead = false;
                state.Current = state.Max;
                state.LastGameCurrent = gameCur;
            }

            if (gameCur != state.LastGameCurrent)
            {
                state.Current = Mathf.Clamp(gameCur, 0, state.Max);
                state.LastGameCurrent = gameCur;
            }
            else
            {
                state.Current = Mathf.Max(0, state.Current - damage);
            }

            if (state.Current <= 0)
                state.Current = 1; // Non-lethal HurtRPC; DeathRPC zeroes HP on killing blow.
        }

        internal static void NotifyEnemyHealthDeathRpc(object healthObj)
        {
            if (!IsValidUnityObject(healthObj))
                return;
            if (IsEnemyHealthAuthoritative())
                return;

            int gameMax = ReadHealthInt(healthObj, "health", "healthMax", "maxHealth", 1);
            int gameCur = ReadHealthInt(healthObj, "healthCurrent", "currentHealth", null, 0);
            EnemyClientHealthState state =
                GetOrCreateEnemyHealthTrack(healthObj, gameCur, Mathf.Max(1, gameMax), true);
            if (state == null)
                return;

            state.Current = 0;
            state.Dead = true;
            state.SeenGameDead = ReadMemberObject(healthObj, "dead") is bool d && d;
        }

        internal static void NotifyEnemyHealthSpawn(object healthObj)
        {
            if (!IsValidUnityObject(healthObj))
                return;

            UnityEngine.Object uo = healthObj as UnityEngine.Object;
            if (uo == null)
                return;

            int gameMax = ReadHealthInt(healthObj, "health", "healthMax", "maxHealth", 0);
            if (gameMax <= 0)
            {
                enemyClientHealthCache.Remove(uo.GetInstanceID());
                return;
            }

            int gameCur = ReadHealthInt(healthObj, "healthCurrent", "currentHealth", null, gameMax);
            EnemyClientHealthState state = GetOrCreateEnemyHealthTrack(healthObj, gameCur, gameMax, false);
            if (state == null)
                return;

            state.Max = gameMax;
            state.Current = gameMax;
            state.LastGameCurrent = gameCur;
            state.Dead = false;
            state.SeenGameDead = false;
        }

        internal static void NotifyEnemyHealthHeal(object healthObj, int healAmount)
        {
            if (!IsValidUnityObject(healthObj) || healAmount <= 0)
                return;
            if (IsEnemyHealthAuthoritative())
                return;

            int gameMax = ReadHealthInt(healthObj, "health", "healthMax", "maxHealth", 0);
            if (gameMax <= 0)
                return;

            int gameCur = ReadHealthInt(healthObj, "healthCurrent", "currentHealth", null, gameMax);
            bool gameDead = ReadMemberObject(healthObj, "dead") is bool d && d;

            EnemyClientHealthState state = GetOrCreateEnemyHealthTrack(healthObj, gameCur, gameMax, gameDead);
            if (state == null)
                return;

            state.Max = gameMax;
            if (gameCur != state.LastGameCurrent)
            {
                state.Current = Mathf.Clamp(gameCur, 0, state.Max);
                state.LastGameCurrent = gameCur;
            }
            else if (!state.Dead)
            {
                state.Current = Mathf.Min(state.Max, state.Current + healAmount);
            }
        }

        private static bool TryReadEnemyHealth(
            Enemy enemy, EnemyParent parent, out int current, out int max, out bool dead)
        {
            current = 0;
            max = 0;
            dead = false;

            object healthObj = ResolveEnemyHealthObject(enemy, parent);
            if (!IsValidUnityObject(healthObj))
                return false;

            bool gameDead = ReadMemberObject(healthObj, "dead") is bool d && d;
            int gameMax = ReadHealthInt(healthObj, "health", "healthMax", "maxHealth", 0);
            int gameCur = ReadHealthInt(healthObj, "healthCurrent", "currentHealth", null, -1);

            if (gameMax <= 0)
                return false;

            if (IsEnemyHealthAuthoritative())
            {
                dead = gameDead || gameCur <= 0;
                max = gameMax;
                current = dead ? 0 : Mathf.Clamp(gameCur >= 0 ? gameCur : gameMax, 0, gameMax);
                return true;
            }

            EnemyClientHealthState state = GetOrCreateEnemyHealthTrack(healthObj, gameCur, gameMax, gameDead);
            if (state == null)
            {
                dead = gameDead;
                max = gameMax;
                current = gameCur >= 0 ? Mathf.Clamp(gameCur, 0, gameMax) : gameMax;
                return true;
            }

            if (state.Max != gameMax)
            {
                state.Max = gameMax;
                if (state.Current > state.Max)
                    state.Current = state.Max;
            }

            if (gameDead)
            {
                state.Dead = true;
                state.SeenGameDead = true;
                state.Current = 0;
            }
            else if (state.SeenGameDead)
            {
                // Enemy transitioned dead -> alive (respawned).
                state.Dead = false;
                state.SeenGameDead = false;
                state.Current = gameMax;
                state.LastGameCurrent = gameCur;
            }

            if (!state.Dead && gameCur >= 0 && gameCur != state.LastGameCurrent)
            {
                // Live game update (e.g. healing enemy RPC or host-side sync mod).
                state.Current = Mathf.Clamp(gameCur, 0, state.Max);
                state.LastGameCurrent = gameCur;
            }

            dead = state.Dead;
            max = state.Max;
            current = dead ? 0 : Mathf.Clamp(state.Current, 0, state.Max);
            return true;
        }

        private bool TryGetMonsterEspHealth(Enemy enemy, EnemyParent parent, out float ratio)
        {
            ratio = 0f;

            int current;
            int max;
            bool dead;
            if (!TryReadEnemyHealth(enemy, parent, out current, out max, out dead))
                return false;
            if (dead || max <= 0)
                return false;

            ratio = Mathf.Clamp01((float)current / max);
            return true;
        }

        private static bool TryGetPlayerEspHealth(PlayerAvatar player, bool isDead, out float ratio)
        {
            if (isDead)
            {
                ratio = 0f;
                return true;
            }

            float current;
            float max;
            float fraction = GetPlayerHealthFraction(player, out current, out max);
            if (fraction < 0f)
            {
                ratio = 0f;
                return false;
            }

            ratio = fraction;
            return true;
        }

        // Smooth health-bar tint shared by monster and player ESP overlays.
        private static Color GetEspHealthBarColor(float ratio, bool dead)
        {
            if (dead)
                return new Color(0.92f, 0.36f, 0.36f, 0.78f);

            float t = Mathf.Clamp01(ratio);
            Color low = new Color(0.94f, 0.36f, 0.36f, 0.86f);
            Color mid = new Color(0.95f, 0.78f, 0.32f, 0.82f);
            Color high = new Color(0.48f, 0.88f, 0.56f, 0.80f);

            if (t >= 0.5f)
                return Color.Lerp(mid, high, (t - 0.5f) * 2f);

            return Color.Lerp(low, mid, t * 2f);
        }

        private void DrawEspHealthBar(Rect boundsRect, float ratio, bool dead, float distance)
        {
            if (boundsRect.height < 6f)
                return;

            const float barWidth = 3.5f;
            Rect track = new Rect(boundsRect.xMax + 5f, boundsRect.y, barWidth, boundsRect.height);
            DrawMonsterEspBar(track, ApplyEspDistanceFade(new Color(0f, 0f, 0f, 0.44f), distance));

            if (dead || ratio <= 0f)
                return;

            float fillHeight = Mathf.Max(1f, track.height * Mathf.Clamp01(ratio));
            DrawMonsterEspBar(
                new Rect(track.x, track.yMax - fillHeight, barWidth, fillHeight),
                ApplyEspDistanceFade(GetEspHealthBarColor(ratio, false), distance));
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
            Camera cam, EnemyParent parent, Enemy enemy, Vector3 position, float distance, out Rect boundsRect)
        {
            boundsRect = default(Rect);

            MonsterEspFit fit;
            if (!TryGetMonsterEspFit(parent, enemy, out fit))
                return false;

            Vector3 boxCenter = fit.BoxCenter;
            bool hasRect = TryGetMonsterEspBoxRect(cam, boxCenter, fit.BoxSize, out boundsRect);
            if (!hasRect)
                boundsRect = default(Rect);

            if (espMonsterBox && hasRect)
            {
                Color boxBracket;
                Color boxEdge;
                GetEspBoxColors(EspTargetMonsters, false, out boxBracket, out boxEdge);
                DrawEspScreenBox(
                    boundsRect,
                    ApplyEspDistanceFade(boxBracket, distance),
                    ApplyEspDistanceFade(boxEdge, distance));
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
                Vector3 leftVp = EspWorldToViewport(cam, boxCenter - new Vector3(fit.BoxSize.x * 0.5f, 0f, 0f));
                Vector3 rightVp = EspWorldToViewport(cam, boxCenter + new Vector3(fit.BoxSize.x * 0.5f, 0f, 0f));
                halfW = leftVp.z > 0.05f && rightVp.z > 0.05f
                    ? Mathf.Abs(EspViewportToScreen(rightVp).x - EspViewportToScreen(leftVp).x) * 0.5f
                    : 0f;
            }

            // Ring at the monster's live feet: always anchored directly under
            // the live mesh / CenterTransform, never a cached spawn-root offset.
            Vector3 feetWorld = fit.FeetWorld;
            if (espMonsterRing && halfW >= 3f)
            {
                // VisualDepth читает проекцию visualVP — без этого обновления
                // она нулевая и ринг никогда не рисовался.
                EnsureEspRingProjection(cam);

                if (VisualDepth(feetWorld) > 0.05f)
                {
                    // Крупный монстр заполняет экран — приглушаем, чтобы не резало глаз.
                    float big = Mathf.Clamp01((halfW * 2f - 150f) / 380f);
                    float distAlpha = ApplyEspDistanceFade(Color.white, distance).a;

                    Esp3DRingRequest ring;
                    ring.Center = feetWorld;
                    ring.Radius = fit.RingRadius;
                    ring.Color = EspMonsterRingColor;
                    ring.Alpha = Mathf.Lerp(0.85f, 0.35f, big) * distAlpha;
                    ring.Style = EspRingStyle.MonsterBreath;
                    ring.Seed = GetEspMonsterRingSeed(parent, enemy);
                    espRingRequests.Add(ring);
                }
            }

            // Health: slim bar on the right side of the silhouette.
            if (espMonsterHealth && hasRect)
            {
                float ratio;
                if (TryGetMonsterEspHealth(enemy, parent, out ratio))
                    DrawEspHealthBar(boundsRect, ratio, false, distance);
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

            // Live pinpoint bounds measured once per frame from active visible
            // item mesh renderers (shared by label, snapline and 3D ring).
            public int BoundsFrame = -1;
            public bool HasMeshBounds;
            public Bounds LiveBounds;
            public Vector3 LiveCenter;
            public Vector3 RingCenter;
            public float RingRadius = 0.35f;
        }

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

        // Nearby item piles (> 3 items on the same floor, e.g. a cart or loot
        // heap) merge into one pinpoint label ("N items $total") and one shared
        // 3D ground ring. Vertical limits prevent merging across basement/floor slabs.
        private const int ItemEspMergeThreshold = 3;
        private const float ItemEspMergeRadius = 1.5f;
        private const float ItemEspLeaveRadius = 2.0f;
        private const float ItemEspMergeMaxY = 1.0f;
        private const float ItemEspLeaveMaxY = 1.35f;

        private sealed class ItemEspCluster
        {
            public readonly List<ItemEspTarget> Members = new List<ItemEspTarget>(16);
            public int Id;
            public Vector3 Center;
            public bool Merged;
            public float Distance;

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
            itemEspRegroup = false;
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
                // Small margin on root pivot so offset-mesh items are filtered
                // accurately by their live mesh centre during DrawItemEspOverlay.
                if (distance > espItemMaxDistance + 2f)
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

        private void EnsureItemEspClusters(Vector3 playerPosition)
        {
            if (!itemEspRegroup)
                return;

            itemEspRegroup = false;
            RegroupItemEsp(playerPosition);
        }

        private void DrawItemEspOverlay()
        {
            if (!EspShouldDraw())
                return;

            Camera cam = GetEspCamera();
            if (cam == null || !cam.isActiveAndEnabled)
                return;

            PlayerAvatar avatar = PlayerAvatar.instance;
            Vector3 playerPosition = avatar != null
                ? avatar.transform.position
                : cam.transform.position;

            EnsureItemEspClusters(playerPosition);

            int drawn = 0;
            int snaplinesDrawn = 0;
            Color previous = GUI.color;
            Rect screenClip = new Rect(0f, 0f, Screen.width, Screen.height);
            SyncEspFontSize(espItemFontSize);
            float now = Time.unscaledTime;

            for (int c = 0; c < itemEspClusters.Count &&
                         (drawn < espItemMaxLabels ||
                          (espItemSnaplines && snaplinesDrawn < espItemMaxLabels)); c++)
            {
                ItemEspCluster cluster = itemEspClusters[c];

                if (cluster.Merged)
                {
                    // More than 3 nearby items on the same floor: one pinpoint
                    // label showing item count and summed value over the pile's
                    // exact live 3D bounds (no vertical floor-hitting lift).
                    Bounds pileBounds;
                    if (!TryGetClusterBounds(cluster, out pileBounds))
                        continue;

                    Vector3 world = pileBounds.center;
                    float distance;
                    int meters;
                    Vector2 screenPos;
                    if (!TryPlaceItemLabel(cam, playerPosition, world,
                            ref snaplinesDrawn, out screenPos, out meters, out distance))
                        continue;

                    if (drawn >= espItemMaxLabels)
                        continue;

                    string primary = BuildMergedItemLabel(cluster, meters, now, false);
                    if (string.IsNullOrEmpty(primary) && !espItemShowDistance)
                        continue;

                    Rect pileRect = GetBoundsEspScreenRect(cam, pileBounds, screenPos);
                    Color labelColor = GetEspDesignColor(EspTargetItems);
                    labelColor.a = 0.93f;
                    labelColor = ApplyEspDistanceFade(labelColor, distance);
                    DrawEspDesignLabels(
                        EspTargetItems, cluster.Id, pileRect, screenPos,
                        primary, meters, !string.IsNullOrEmpty(primary), espItemShowDistance,
                        labelColor, distance, screenClip, false);
                    drawn++;
                    continue;
                }

                // Single items and small groups (<= 3): rendered individually
                // and pinpoint-anchored to each item's own live visible mesh.
                List<ItemEspTarget> members = cluster.Members;
                for (int m = 0; m < members.Count &&
                             (drawn < espItemMaxLabels ||
                              (espItemSnaplines && snaplinesDrawn < espItemMaxLabels)); m++)
                {
                    ItemEspTarget target = members[m];
                    if (target == null || target.Root == null || !target.Root.activeInHierarchy)
                        continue;

                    ItemLabelCache cache = GetItemLabelCache(target);
                    UpdateItemLiveBounds(target, cache);

                    Vector3 world = cache.LiveCenter;
                    float distance;
                    int meters;
                    Vector2 screenPos;
                    if (!TryPlaceItemLabel(cam, playerPosition, world,
                            ref snaplinesDrawn, out screenPos, out meters, out distance))
                        continue;

                    if (drawn >= espItemMaxLabels)
                        continue;

                    string primary = BuildItemLabel(target, meters, false);
                    if (string.IsNullOrEmpty(primary) && !espItemShowDistance)
                        continue;

                    Rect itemBounds = GetItemEspScreenRect(cam, cache, screenPos);
                    Color labelColor = GetEspDesignColor(EspTargetItems);
                    labelColor.a = 0.93f;
                    labelColor = ApplyEspDistanceFade(labelColor, distance);
                    DrawEspDesignLabels(
                        EspTargetItems, target.Root.GetInstanceID(), itemBounds, screenPos,
                        primary, meters, !string.IsNullOrEmpty(primary), espItemShowDistance,
                        labelColor, distance, screenClip, false);
                    drawn++;
                }
            }

            GUI.color = previous;
        }

        // ---- Item 3D rings ------------------------------------------------
        // True-3D ground rings under individual items, automatically merged
        // into one enclosing floor ring whenever more than 3 items sit in a
        // nearby same-floor pile.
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

                EnsureItemEspClusters(playerPosition);

                espRingRequests.Clear();

                // До любого VisualDepth — иначе проекция нулевая и ринги
                // не создаются (см. EspHaloRings.cs).
                EnsureEspRingProjection(cam);

                for (int c = 0; c < itemEspClusters.Count && espRingRequests.Count < 48; c++)
                {
                    ItemEspCluster cluster = itemEspClusters[c];

                    if (cluster.Merged)
                    {
                        Vector3 pileCenter;
                        float pileRadius;
                        float pileDistance;
                        if (!TryGetClusterRing(playerPosition, cluster,
                                out pileCenter, out pileRadius, out pileDistance))
                            continue;

                        if (VisualDepth(pileCenter) < 0.05f)
                            continue;

                        float pileAlpha = ApplyEspDistanceFade(Color.white, pileDistance).a;

                        Esp3DRingRequest pile;
                        pile.Center = pileCenter;
                        pile.Radius = pileRadius;
                        pile.Color = EspItemRingColor;
                        pile.Alpha = pileAlpha;
                        pile.Style = EspRingStyle.Item;
                        pile.Seed = 0;
                        espRingRequests.Add(pile);
                        continue;
                    }

                    List<ItemEspTarget> members = cluster.Members;
                    for (int m = 0; m < members.Count && espRingRequests.Count < 48; m++)
                        AddItemRingRequest(members[m], playerPosition);
                }

                // Safety net for any active target not currently inside a cluster.
                for (int i = 0; i < itemEspTargets.Count && espRingRequests.Count < 48; i++)
                {
                    ItemEspTarget target = itemEspTargets[i];
                    if (target == null || target.Cluster != null)
                        continue;
                    AddItemRingRequest(target, playerPosition);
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

        // Одно точечное кольцо прямо под реальной геометрией предмета.
        private void AddItemRingRequest(ItemEspTarget target, Vector3 playerPosition)
        {
            if (target == null || target.Root == null || !target.Root.activeInHierarchy)
                return;

            ItemLabelCache cache = GetItemLabelCache(target);
            UpdateItemLiveBounds(target, cache);

            float distance = Vector3.Distance(playerPosition, cache.LiveCenter);
            if (distance > espItemMaxDistance)
                return;

            Vector3 ringCenter = cache.RingCenter;
            if (VisualDepth(ringCenter) < 0.05f)
                return;

            float distAlpha = ApplyEspDistanceFade(Color.white, distance).a;

            // I2: тонкий контур и едва заметная подложка под предметом
            // (EspHaloRings.cs), в том же WorldVisuals GL-пайплайне.
            Esp3DRingRequest ring;
            ring.Center = ringCenter;
            ring.Radius = cache.RingRadius;
            ring.Color = EspItemRingColor;
            ring.Alpha = distAlpha;
            ring.Style = EspRingStyle.Item;
            ring.Seed = 0;
            espRingRequests.Add(ring);
        }

        // Одно общее кольцо вокруг слитой кучи (> 3 предметов): горизонтальный
        // центр — среднее участников, высота Y — нижняя опора кучи (не висит в
        // воздухе между полкой и полом), радиус охватывает всех участников.
        private bool TryGetClusterRing(
            Vector3 playerPosition, ItemEspCluster cluster,
            out Vector3 center, out float radius, out float distance)
        {
            center = default(Vector3);
            radius = 0f;
            distance = 0f;

            List<ItemEspTarget> members = cluster.Members;
            float sumX = 0f;
            float sumZ = 0f;
            float minY = float.MaxValue;
            int count = 0;

            for (int m = 0; m < members.Count; m++)
            {
                ItemEspTarget member = members[m];
                if (member == null || member.Root == null || !member.Root.activeInHierarchy)
                    continue;

                ItemLabelCache cache = GetItemLabelCache(member);
                UpdateItemLiveBounds(member, cache);

                sumX += cache.RingCenter.x;
                sumZ += cache.RingCenter.z;
                if (cache.RingCenter.y < minY)
                    minY = cache.RingCenter.y;
                count++;
            }

            if (count == 0)
                return false;

            center = new Vector3(sumX / count, minY, sumZ / count);

            float maxReach = 0f;
            for (int m = 0; m < members.Count; m++)
            {
                ItemEspTarget member = members[m];
                if (member == null || member.Root == null || !member.Root.activeInHierarchy)
                    continue;

                ItemLabelCache cache = GetItemLabelCache(member);
                float dx = cache.RingCenter.x - center.x;
                float dz = cache.RingCenter.z - center.z;
                float reach = Mathf.Sqrt(dx * dx + dz * dz) + cache.RingRadius;
                if (reach > maxReach)
                    maxReach = reach;
            }

            radius = Mathf.Clamp(maxReach + 0.08f, 0.35f, 4.5f);
            distance = Vector3.Distance(playerPosition, center);
            return distance <= espItemMaxDistance;
        }

        private bool TryPlaceItemLabel(
            Camera cam, Vector3 playerPosition, Vector3 world,
            ref int snaplinesDrawn, out Vector2 screenPos, out int meters, out float distance)
        {
            screenPos = default(Vector2);
            meters = 0;

            distance = Vector3.Distance(playerPosition, world);
            if (distance > espItemMaxDistance)
                return false;

            Vector3 viewport = EspWorldToViewport(cam, world);
            if (viewport.z <= 0f)
                return false;

            // Items use the very same bottom-centre snapline origin as the
            // player and monster overlays. Off-screen labels remain hidden,
            // but an in-front item can still provide directional awareness.
            if (espItemSnaplines && snaplinesDrawn < espItemMaxLabels)
            {
                Color snapColor = GetEspDesignColor(EspTargetItems);
                snapColor.a = 1f;
                DrawEspSnapline(
                    EspViewportToScreen(viewport),
                    ApplyEspDistanceFade(snapColor, distance));
                snaplinesDrawn++;
            }

            if (!EspIsViewportVisible(viewport, 0f))
                return false;

            // Stateless pinpoint gameplay projection with no screen-edge clamp.
            screenPos = EspGameplayLabelScreen(viewport, distance, out meters);
            return true;
        }

        private static bool IsWithinClusterRadius(
            Vector3 a, Vector3 b, float maxHorizSqr, float maxDeltaY)
        {
            float dy = a.y - b.y;
            if (dy > maxDeltaY || dy < -maxDeltaY)
                return false;
            float dx = a.x - b.x;
            float dz = a.z - b.z;
            return dx * dx + dz * dz <= maxHorizSqr;
        }

        // Groups nearby same-floor items into piles (> 3 items merge into one
        // label and one shared ground ring). Uses exact live mesh centres and
        // enforces vertical separation so basement items never merge with items
        // on the floor above.
        private void RegroupItemEsp(Vector3 playerPosition)
        {
            float mergeSqr = ItemEspMergeRadius * ItemEspMergeRadius;
            float leaveSqr = ItemEspLeaveRadius * ItemEspLeaveRadius;

            // 1) Drop removed items and members that moved out of their pile.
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
                    if (!IsWithinClusterRadius(
                            GetItemClusterPosition(members[m]), cluster.Center,
                            leaveSqr, ItemEspLeaveMaxY))
                    {
                        members[m].Cluster = null;
                        members.RemoveAt(m);
                    }
                }
                UpdateClusterCenter(cluster);
            }

            // 2) Assign unmerged items to the largest nearby same-floor pile.
            for (int i = 0; i < itemEspTargets.Count; i++)
            {
                ItemEspTarget target = itemEspTargets[i];
                if (!IsItemEspListed(target) || (target.Cluster != null && target.Cluster.Merged))
                    continue;

                Vector3 position = GetItemClusterPosition(target);
                ItemEspCluster current = target.Cluster;
                ItemEspCluster best = current;
                for (int c = 0; c < itemEspClusters.Count; c++)
                {
                    ItemEspCluster candidate = itemEspClusters[c];
                    if (candidate == current || candidate.Members.Count == 0 ||
                        !IsWithinClusterRadius(candidate.Center, position, mergeSqr, ItemEspMergeMaxY))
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

            // 3) Nearest first: strictly merge when more than 3 items are grouped.
            for (int c = itemEspClusters.Count - 1; c >= 0; c--)
            {
                ItemEspCluster cluster = itemEspClusters[c];
                int count = cluster.Members.Count;
                if (count == 0)
                {
                    itemEspClusters.RemoveAt(c);
                    continue;
                }

                cluster.Merged = count > ItemEspMergeThreshold;
                cluster.Distance = Vector3.Distance(playerPosition, cluster.Center);
            }
            itemEspClusters.Sort(itemEspClusterComparison);
        }

        private bool IsItemEspListed(ItemEspTarget target)
        {
            return target != null && target.Stamp == itemEspRefreshStamp &&
                   target.Root != null && target.Root.activeInHierarchy &&
                   (target.Valuable == null || espItemShowValuables);
        }

        private Vector3 GetItemClusterPosition(ItemEspTarget target)
        {
            ItemLabelCache cache = GetItemLabelCache(target);
            UpdateItemLiveBounds(target, cache);
            return cache.LiveCenter;
        }

        private void UpdateClusterCenter(ItemEspCluster cluster)
        {
            Vector3 sum = Vector3.zero;
            int count = cluster.Members.Count;
            for (int m = 0; m < count; m++)
                sum += GetItemClusterPosition(cluster.Members[m]);
            if (count > 0)
                cluster.Center = sum / count;
        }

        private bool TryGetClusterBounds(ItemEspCluster cluster, out Bounds bounds)
        {
            bounds = default(Bounds);
            bool any = false;
            List<ItemEspTarget> members = cluster.Members;

            for (int m = 0; m < members.Count; m++)
            {
                ItemEspTarget member = members[m];
                if (member == null || member.Root == null || !member.Root.activeInHierarchy)
                    continue;

                ItemLabelCache cache = GetItemLabelCache(member);
                UpdateItemLiveBounds(member, cache);

                if (!any)
                {
                    bounds = cache.LiveBounds;
                    any = true;
                }
                else
                {
                    bounds.Encapsulate(cache.LiveBounds);
                }
            }

            return any;
        }

        private static Vector3 GetItemFallbackCenter(ItemEspTarget target)
        {
            Transform anchor = target.Anchor != null ? target.Anchor : target.Root.transform;
            if (target.Body != null)
                return anchor.TransformPoint(target.Body.centerOfMass);
            if (target.Valuable != null)
                return target.Valuable.transform.position;
            return anchor.position;
        }

        // Measures the item's live visible mesh bounds once per frame so labels,
        // snaplines and 3D rings share the exact same pinpoint geometry with
        // zero stale world-space offsets or artificial vertical lifts.
        private static void UpdateItemLiveBounds(ItemEspTarget target, ItemLabelCache cache)
        {
            int frame = Time.frameCount;
            if (cache.BoundsFrame == frame)
                return;

            Vector3 fallbackCenter = GetItemFallbackCenter(target);
            Bounds bounds;
            if (TryGetValuableRingBounds(target, fallbackCenter, out bounds))
            {
                cache.HasMeshBounds = true;
                cache.LiveBounds = bounds;
                cache.LiveCenter = bounds.center;
                cache.RingCenter = new Vector3(
                    bounds.center.x,
                    bounds.min.y + 0.015f,
                    bounds.center.z);
                cache.RingRadius = Mathf.Clamp(
                    Mathf.Max(bounds.extents.x, bounds.extents.z) * 1.12f + 0.05f,
                    0.20f, 2.2f);
            }
            else
            {
                cache.HasMeshBounds = false;
                cache.LiveBounds = new Bounds(fallbackCenter, new Vector3(0.20f, 0.20f, 0.20f));
                cache.LiveCenter = fallbackCenter;
                cache.RingCenter = new Vector3(fallbackCenter.x, fallbackCenter.y + 0.015f, fallbackCenter.z);
                cache.RingRadius = 0.30f;
            }

            cache.BoundsFrame = frame;
        }

        private static Rect GetItemEspScreenRect(Camera cam, ItemLabelCache cache, Vector2 centerScreen)
        {
            if (!cache.HasMeshBounds)
                return new Rect(centerScreen.x - 1f, centerScreen.y - 1f, 2f, 2f);

            return GetBoundsEspScreenRect(cam, cache.LiveBounds, centerScreen);
        }

        // Projects a 3D world Bounds (single item or merged pile) to a tight 2D
        // screen rect centred on its rendered silhouette (falling back to a
        // pinpoint 2x2 rect at the projected centre when very close or tiny).
        private static Rect GetBoundsEspScreenRect(Camera cam, Bounds bounds, Vector2 centerScreen)
        {
            Vector3 center = bounds.center;
            Vector3 half = bounds.extents;

            float xMin = float.MaxValue, xMax = float.MinValue;
            float yMin = float.MaxValue, yMax = float.MinValue;

            for (int i = 0; i < 8; i++)
            {
                Vector3 corner = center + new Vector3(
                    (i & 1) == 0 ? -half.x : half.x,
                    (i & 2) == 0 ? -half.y : half.y,
                    (i & 4) == 0 ? -half.z : half.z);

                Vector3 viewport = EspWorldToViewport(cam, corner);
                if (viewport.z <= 0.05f)
                    return new Rect(centerScreen.x - 1f, centerScreen.y - 1f, 2f, 2f);

                Vector2 screen = EspViewportToScreen(viewport);
                if (screen.x < xMin) xMin = screen.x;
                if (screen.x > xMax) xMax = screen.x;
                if (screen.y < yMin) yMin = screen.y;
                if (screen.y > yMax) yMax = screen.y;
            }

            float w = xMax - xMin;
            float h = yMax - yMin;
            if (w <= 0f || h <= 0f || w > Screen.width || h > Screen.height)
                return new Rect(centerScreen.x - 1f, centerScreen.y - 1f, 2f, 2f);

            if (w < 2f)
            {
                float cx = (xMin + xMax) * 0.5f;
                xMin = cx - 1f;
                xMax = cx + 1f;
            }
            if (h < 2f)
            {
                float cy = (yMin + yMax) * 0.5f;
                yMin = cy - 1f;
                yMax = cy + 1f;
            }

            return Rect.MinMaxRect(xMin, yMin, xMax, yMax);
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

        // One label for a pile (> 3 nearby items): "<N> items $total" plus the
        // distance, following the same showName / showValue / showDistance flags.
        private string BuildMergedItemLabel(
            ItemEspCluster cluster, float distance, float now, bool includeDistance = true)
        {
            bool showName = espItemShowName;
            bool showValue = espItemShowValue;
            bool showDistance = includeDistance && espItemShowDistance;

            if (!showName && !showValue && !showDistance)
                return null;

            List<ItemEspTarget> members = cluster.Members;
            int count = 0;
            float total = 0f;

            for (int i = 0; i < members.Count; i++)
            {
                ItemEspTarget member = members[i];
                if (member == null || member.Root == null || !member.Root.activeInHierarchy)
                    continue;

                count++;
                if (showValue)
                    total += GetItemLiveValue(member, GetItemLabelCache(member), now);
            }

            if (count == 0)
                return null;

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
                if (sb.Length > 0) sb.Append(" ");
                sb.Append('$').Append(roundedValue);
            }

            if (sb.Length == 0 && !showDistance)
                return null;

            cluster.CachedText = BuildEspItemLabelText(sb.ToString(), roundedDistance, showDistance);
            cluster.CachedFlags = flags;
            cluster.CachedCount = count;
            cluster.CachedValue = roundedValue;
            cluster.CachedDistance = roundedDistance;
            return cluster.CachedText;
        }

        private string BuildItemLabel(
            ItemEspTarget target, float distance, bool includeDistance = true)
        {
            if (target == null)
                return null;

            ItemLabelCache cache = GetItemLabelCache(target);
            float value = GetItemLiveValue(target, cache, Time.unscaledTime);

            bool showName = espItemShowName && !string.IsNullOrEmpty(target.Name);
            bool showValue = espItemShowValue && value > 0.01f;
            bool showDistance = includeDistance && espItemShowDistance;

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
                if (sb.Length > 0) sb.Append(" ");
                sb.Append('$').Append(roundedValue);
            }
            // The distance stays in the same plate as the item title/value.
            cache.Text = BuildEspItemLabelText(sb.ToString(), roundedDistance, showDistance);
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

        // Compiled accessors. FieldInfo.GetValue/SetValue (and MethodInfo.Invoke) carry a
        // large per-call overhead, and the enemy/visual loops read and write the same
        // members every frame. Compiling each accessor once into a delegate turns those
        // per-frame reflection calls into direct invocations. Behaviour is identical:
        // the same field/property/method on the same type, just called without the
        // reflection shim. A failure to build a delegate simply falls back to reflection.
        private static readonly Dictionary<Key, Func<object, object>> fieldGetters = new Dictionary<Key, Func<object, object>>(128);
        private static readonly Dictionary<Key, Action<object, object>> fieldSetters = new Dictionary<Key, Action<object, object>>(64);

        // Reads an instance field or non-indexer property through a cached delegate.
        // Returns null for a missing member, exactly like reading through reflection.
        internal static Func<object, object> MemberGetter(Type type, string memberName)
        {
            if (type == null)
                return null;

            Key key = new Key(type, memberName, 0);
            Func<object, object> cached;
            if (fieldGetters.TryGetValue(key, out cached))
                return cached;

            MemberInfo member = MemberDeclaredWalk(type, memberName);
            Func<object, object> getter = null;
            if (member is FieldInfo field)
                getter = instance => field.GetValue(instance);
            else if (member is PropertyInfo property)
                getter = instance => property.GetValue(instance, null);

            fieldGetters[key] = getter;
            return getter;
        }

        // Writes an instance field through a cached delegate. Returns false for a
        // missing member, exactly like SetValue through reflection would.
        internal static Action<object, object> MemberSetter(Type type, string memberName)
        {
            if (type == null)
                return null;

            Key key = new Key(type, memberName, 0);
            Action<object, object> cached;
            if (fieldSetters.TryGetValue(key, out cached))
                return cached;

            FieldInfo field = InstanceFieldDeclaredWalk(type, memberName);
            Action<object, object> setter = field != null
                ? (instance, value) => field.SetValue(instance, value)
                : null;

            fieldSetters[key] = setter;
            return setter;
        }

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
            // default).
            bool keepCrouch = controller.FlashlightKeepCrouchEnabled;
            bool keepCrawl = controller.FlashlightKeepCrawlEnabled;
            bool keepFall = controller.FlashlightKeepFallEnabled;
            bool keepSlide = controller.FlashlightKeepSlideEnabled;
            if (!(keepCrouch || keepCrawl || keepFall || keepSlide))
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
            if (!__state.Active || __state.Avatar == null)
                return;

            InsightwarePatchUtil.SetMemberValue(__state.Avatar, typeof(PlayerAvatar), "isCrouching", __state.OriginalCrouch);
            InsightwarePatchUtil.SetMemberValue(__state.Avatar, typeof(PlayerAvatar), "isCrawling", __state.OriginalCrawl);
            InsightwarePatchUtil.SetMemberValue(__state.Avatar, typeof(PlayerAvatar), "isTumbling", __state.OriginalTumble);
            InsightwarePatchUtil.SetMemberValue(__state.Avatar, typeof(PlayerAvatar), "isSliding", __state.OriginalSlide);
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

    // Client-side EnemyHealth sync patches: in R.E.P.O. only the host runs
    // EnemyHealth.Hurt, while guests receive HurtRPC / DeathRPC / OnSpawn
    // without their local healthCurrent field being updated.
    internal static class IW_EnemyHealthPatchHelper
    {
        internal static MethodBase FindMethod(string methodName, bool requireFirstInt)
        {
            Type enemyHealthType = InsightwarePatchUtil.FindType("EnemyHealth");
            if (enemyHealthType == null)
                return null;

            MethodInfo[] methods = enemyHealthType.GetMethods(
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

            MethodInfo fallback = null;
            for (int i = 0; i < methods.Length; i++)
            {
                MethodInfo m = methods[i];
                if (m == null || !string.Equals(m.Name, methodName, StringComparison.Ordinal))
                    continue;

                ParameterInfo[] pars = m.GetParameters();
                if (requireFirstInt)
                {
                    if (pars.Length >= 1 && pars[0].ParameterType == typeof(int))
                        return m;
                }
                else
                {
                    if (pars.Length == 0)
                        return m;
                    if (fallback == null)
                        fallback = m;
                }
            }

            return fallback;
        }
    }

    [HarmonyPatch]
    internal static class IW_EnemyHealthHurtRpcPatch
    {
        static bool Prepare() => IW_EnemyHealthPatchHelper.FindMethod("HurtRPC", true) != null;
        static MethodBase TargetMethod() => IW_EnemyHealthPatchHelper.FindMethod("HurtRPC", true);

        static void Postfix(object __instance, int __0)
        {
            MainController.NotifyEnemyHealthHurtRpc(__instance, __0);
        }
    }

    [HarmonyPatch]
    internal static class IW_EnemyHealthDeathRpcPatch
    {
        static bool Prepare() => IW_EnemyHealthPatchHelper.FindMethod("DeathRPC", false) != null;
        static MethodBase TargetMethod() => IW_EnemyHealthPatchHelper.FindMethod("DeathRPC", false);

        static void Postfix(object __instance)
        {
            MainController.NotifyEnemyHealthDeathRpc(__instance);
        }
    }

    [HarmonyPatch]
    internal static class IW_EnemyHealthOnSpawnPatch
    {
        static bool Prepare() => IW_EnemyHealthPatchHelper.FindMethod("OnSpawn", false) != null;
        static MethodBase TargetMethod() => IW_EnemyHealthPatchHelper.FindMethod("OnSpawn", false);

        static void Postfix(object __instance)
        {
            MainController.NotifyEnemyHealthSpawn(__instance);
        }
    }

    [HarmonyPatch]
    internal static class IW_EnemyHealthHealPatch
    {
        static bool Prepare() => IW_EnemyHealthPatchHelper.FindMethod("Heal", true) != null;
        static MethodBase TargetMethod() => IW_EnemyHealthPatchHelper.FindMethod("Heal", true);

        static void Postfix(object __instance, int __0)
        {
            MainController.NotifyEnemyHealthHeal(__instance, __0);
        }
    }

}
