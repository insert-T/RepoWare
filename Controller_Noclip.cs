using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace RepoInsighware
{
    public partial class MainController
    {
        private const string NoclipHarmonyId = "repoinsightware.noclip";
        private const float NoclipAcceleration = 12f;
        private const float NoclipBoostMultiplier = 2.25f;

        private bool noclipEnabled;
        private float noclipSpeed = 12f;

        private static Harmony noclipHarmony;
        private static bool noclipPatchReady;

        private Rigidbody noclipPlayerBody;
        private readonly Dictionary<Collider, bool> noclipColliderStates =
            new Dictionary<Collider, bool>();
        private readonly Dictionary<Rigidbody, NoclipBodySnapshot> noclipBodyStates =
            new Dictionary<Rigidbody, NoclipBodySnapshot>();

        private sealed class NoclipBodySnapshot
        {
            public bool UseGravity;
            public float Drag;
            public bool IsKinematic;
        }

        private static readonly FieldInfo NoclipAvatarDisabledField =
            AccessTools.Field(typeof(PlayerAvatar), "isDisabled");
        private static readonly FieldInfo NoclipAvatarDeadField =
            AccessTools.Field(typeof(PlayerAvatar), "deadSet");
        private static readonly FieldInfo NoclipAvatarTumblingField =
            AccessTools.Field(typeof(PlayerAvatar), "isTumbling");

        // -----------------------------------------------------------------
        // Harmony setup
        // -----------------------------------------------------------------

        private void InitializeNoclipPatches()
        {
            if (noclipPatchReady)
                return;

            try
            {
                if (noclipHarmony == null)
                    noclipHarmony = new Harmony(NoclipHarmonyId);

                PatchNoclipMethod(
                    typeof(PlayerController), "FixedUpdate",
                    nameof(NoclipPlayerFixedUpdatePrefix), true);
                PatchNoclipMethod(
                    typeof(PlayerController), "Update",
                    nameof(NoclipPlayerUpdatePrefix), true);
                PatchNoclipMethod(
                    typeof(PlayerAvatar), "Update",
                    nameof(NoclipPlayerAvatarUpdatePostfix), false);
                PatchNoclipMethod(
                    typeof(PlayerCollisionController), "Update",
                    nameof(NoclipCollisionControllerUpdatePostfix), false);

                noclipPatchReady = true;
            }
            catch (Exception ex)
            {
                noclipPatchReady = false;
                featureStatus = "Noclip patch setup failed: " +
                    (ex.InnerException ?? ex).Message;
                Debug.LogError("[Insightware] Noclip patch setup failed: " + ex);
            }
        }

        private static void PatchNoclipMethod(
            Type targetType,
            string targetMethodName,
            string patchMethodName,
            bool prefix)
        {
            MethodInfo original = AccessTools.Method(targetType, targetMethodName);
            MethodInfo patch = AccessTools.Method(typeof(MainController), patchMethodName);

            if (original == null || patch == null)
            {
                throw new MissingMethodException(
                    "Could not find noclip patch target " +
                    targetType.FullName + "." + targetMethodName +
                    " or patch " + patchMethodName + ".");
            }

            HarmonyMethod harmonyMethod = new HarmonyMethod(patch);
            if (prefix)
                noclipHarmony.Patch(original, prefix: harmonyMethod);
            else
                noclipHarmony.Patch(original, postfix: harmonyMethod);
        }

        private static bool NoclipPlayerFixedUpdatePrefix(PlayerController __instance)
        {
            MainController controller = Instance;
            if (controller == null || !controller.noclipEnabled ||
                __instance == null || __instance != PlayerController.instance)
            {
                return true;
            }

            if (!controller.CanRunNoclip(__instance))
            {
                controller.DisableNoclip(true);
                return true;
            }

            controller.NoclipFixedStep(__instance);
            return false;
        }

        private static bool NoclipPlayerUpdatePrefix(PlayerController __instance)
        {
            MainController controller = Instance;
            if (controller == null || !controller.noclipEnabled ||
                __instance == null || __instance != PlayerController.instance)
            {
                return true;
            }

            if (!controller.CanRunNoclip(__instance))
            {
                controller.DisableNoclip(true);
                return true;
            }

            // The vanilla Update toggles the main collider and can switch the
            // body to kinematic while tumbling. Movement and collision state
            // are managed by this Noclip implementation until it is disabled.
            controller.MaintainNoclipState();
            return false;
        }

        private static void NoclipPlayerAvatarUpdatePostfix(PlayerAvatar __instance)
        {
            MainController controller = Instance;
            if (controller == null || !controller.noclipEnabled ||
                __instance == null || __instance != PlayerAvatar.instance)
            {
                return;
            }

            PlayerController player = PlayerController.instance;
            if (player == null || !controller.CanRunNoclip(player))
            {
                controller.DisableNoclip(true);
                return;
            }

            // PlayerAvatar.Update re-enables its collider every frame, so keep
            // all captured colliders disabled after the original method runs.
            controller.MaintainNoclipState();
            if (player.CollisionController != null)
                player.CollisionController.ResetFalling();
        }

        private static void NoclipCollisionControllerUpdatePostfix(
            PlayerCollisionController __instance)
        {
            MainController controller = Instance;
            PlayerController player = PlayerController.instance;
            if (controller == null || !controller.noclipEnabled ||
                __instance == null || player == null ||
                __instance != player.CollisionController)
            {
                return;
            }

            // Prevent the flight path from accumulating fall distance or
            // triggering the normal fall-loop / fall-damage sequence.
            __instance.ResetFalling();
        }

        // -----------------------------------------------------------------
        // Toggle / lifecycle
        // -----------------------------------------------------------------

        private void SetNoclipEnabled(bool enabled)
        {
            if (enabled == noclipEnabled)
                return;

            if (!enabled)
            {
                DisableNoclip(true);
                return;
            }

            if (!noclipPatchReady)
            {
                featureStatus = "Noclip is unavailable: Harmony patches were not initialized.";
                noclipEnabled = false;
                return;
            }

            PlayerController player = PlayerController.instance;
            if (!CanRunNoclip(player))
            {
                featureStatus = "Enable Noclip during active gameplay, while alive and not tumbling.";
                noclipEnabled = false;
                return;
            }

            try
            {
                noclipColliderStates.Clear();
                noclipBodyStates.Clear();

                noclipPlayerBody = player.rb;
                CaptureBody(noclipPlayerBody);
                CaptureCollider(player.col);
                CaptureColliderTree(player.transform);

                PlayerAvatar avatar = player.playerAvatarScript;
                if (avatar != null)
                {
                    CaptureBody(avatar.GetComponent<Rigidbody>());
                    CaptureColliderTree(avatar.transform);
                }

                noclipEnabled = true;

                // Clear queued jump and movement state so the original physics
                // controller cannot apply a delayed jump when Noclip is turned off.
                player.InputDirection = Vector3.zero;
                player.InputDirectionRaw = Vector3.zero;
                player.VelocityRelative = Vector3.zero;
                player.Velocity = Vector3.zero;
                player.Crouching = false;
                player.Crawling = false;
                player.Sliding = false;
                player.sprinting = false;
                player.moving = false;
                player.ChangeState();

                if (noclipPlayerBody != null)
                {
                    noclipPlayerBody.isKinematic = false;
                    noclipPlayerBody.useGravity = false;
                    noclipPlayerBody.drag = 0f;
                    noclipPlayerBody.velocity = Vector3.zero;
                    noclipPlayerBody.angularVelocity = Vector3.zero;
                }

                MaintainNoclipState();
                featureStatus = "Noclip enabled. WASD move, Space/Ctrl up/down, Shift boost; F6 toggles.";
            }
            catch (Exception ex)
            {
                DisableNoclip(false);
                featureStatus = "Could not enable Noclip: " +
                    (ex.InnerException ?? ex).Message;
                Debug.LogError("[Insightware] Could not enable Noclip: " + ex);
            }
        }

        private void DisableNoclip(bool updateStatus)
        {
            bool wasEnabled = noclipEnabled;
            noclipEnabled = false;

            foreach (KeyValuePair<Collider, bool> pair in noclipColliderStates)
            {
                if (pair.Key != null)
                {
                    try { pair.Key.enabled = pair.Value; }
                    catch { }
                }
            }

            foreach (KeyValuePair<Rigidbody, NoclipBodySnapshot> pair in noclipBodyStates)
            {
                Rigidbody body = pair.Key;
                NoclipBodySnapshot snapshot = pair.Value;
                if (body == null || snapshot == null)
                    continue;

                try
                {
                    body.useGravity = snapshot.UseGravity;
                    body.drag = snapshot.Drag;
                    body.isKinematic = snapshot.IsKinematic;
                }
                catch { }
            }

            if (noclipPlayerBody != null && !noclipPlayerBody.isKinematic)
            {
                // Do not carry flight momentum into the normal movement system.
                noclipPlayerBody.velocity = Vector3.zero;
                noclipPlayerBody.angularVelocity = Vector3.zero;
            }

            PlayerController player = PlayerController.instance;
            if (player != null)
            {
                if (player.CollisionController != null)
                    player.CollisionController.ResetFalling();

                if (player.playerAvatarScript != null)
                {
                    player.InputDirection = Vector3.zero;
                    player.InputDirectionRaw = Vector3.zero;
                    player.VelocityRelative = Vector3.zero;
                    player.Velocity = Vector3.zero;
                }
            }

            noclipColliderStates.Clear();
            noclipBodyStates.Clear();
            noclipPlayerBody = null;

            if (updateStatus && wasEnabled)
                featureStatus = "Noclip disabled. Original collider and Rigidbody settings restored.";
        }

        private bool CanRunNoclip(PlayerController player)
        {
            if (player == null || player != PlayerController.instance ||
                player.rb == null || player.playerAvatarScript == null)
            {
                return false;
            }

            PlayerAvatar avatar = player.playerAvatarScript;
            if (avatar != PlayerAvatar.instance)
                return false;

            if (ReadNoclipAvatarFlag(NoclipAvatarDisabledField, avatar, true) ||
                ReadNoclipAvatarFlag(NoclipAvatarDeadField, avatar, true) ||
                ReadNoclipAvatarFlag(NoclipAvatarTumblingField, avatar, true))
            {
                return false;
            }

            try
            {
                if (LevelGenerator.Instance == null || !LevelGenerator.Instance.Generated)
                    return false;
                if (GameDirector.instance == null ||
                    GameDirector.instance.currentState != GameDirector.gameState.Main)
                {
                    return false;
                }
                if (SemiFunc.MenuLevel())
                    return false;
            }
            catch
            {
                return false;
            }

            return true;
        }

        private static bool ReadNoclipAvatarFlag(
            FieldInfo field,
            PlayerAvatar avatar,
            bool missingValue)
        {
            if (field == null || avatar == null)
                return missingValue;

            try { return (bool)field.GetValue(avatar); }
            catch { return missingValue; }
        }

        private void NoclipUpdate()
        {
            PlayerController player = PlayerController.instance;
            if (!CanRunNoclip(player))
            {
                DisableNoclip(true);
                return;
            }

            MaintainNoclipState();
            if (player.CollisionController != null)
                player.CollisionController.ResetFalling();
        }

        private void NoclipLateUpdate()
        {
            PlayerController player = PlayerController.instance;
            if (!CanRunNoclip(player))
            {
                DisableNoclip(true);
                return;
            }

            MaintainNoclipState();
        }

        // -----------------------------------------------------------------
        // Force-based flight
        // -----------------------------------------------------------------

        private void NoclipFixedStep(PlayerController player)
        {
            if (player == null || player.rb == null)
                return;

            MaintainNoclipState();

            Rigidbody body = player.rb;
            body.isKinematic = false;
            body.useGravity = false;
            body.drag = 0f;

            Transform view = null;
            if (player.cameraGameObjectLocal != null)
                view = player.cameraGameObjectLocal.transform;
            else if (player.cameraGameObject != null)
                view = player.cameraGameObject.transform;
            else if (Camera.main != null)
                view = Camera.main.transform;

            Vector3 forward = view != null ? view.forward : player.transform.forward;
            Vector3 right = view != null ? view.right : player.transform.right;
            Vector3 input = Vector3.zero;

            if (Input.GetKey(KeyCode.W) || Input.GetKey(KeyCode.UpArrow)) input += forward;
            if (Input.GetKey(KeyCode.S) || Input.GetKey(KeyCode.DownArrow)) input -= forward;
            if (Input.GetKey(KeyCode.D) || Input.GetKey(KeyCode.RightArrow)) input += right;
            if (Input.GetKey(KeyCode.A) || Input.GetKey(KeyCode.LeftArrow)) input -= right;
            if (Input.GetKey(KeyCode.Space)) input += Vector3.up;
            if (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)) input -= Vector3.up;

            if (input.sqrMagnitude > 1f)
                input.Normalize();

            float boost = (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift))
                ? NoclipBoostMultiplier
                : 1f;
            Vector3 targetVelocity = input * Mathf.Clamp(noclipSpeed, 2f, 35f) * boost;

            // ForceMode.Acceleration keeps this independent of Rigidbody mass.
            // The velocity-error controller also slows the player when no key is held.
            body.AddForce(
                (targetVelocity - body.velocity) * NoclipAcceleration,
                ForceMode.Acceleration);
            body.angularVelocity = Vector3.zero;

            player.InputDirectionRaw = input;
            player.InputDirection = input;
            player.Velocity = body.velocity;
            player.VelocityRelative = player.transform.InverseTransformDirection(body.velocity);
            player.Crouching = false;
            player.Crawling = false;
            player.Sliding = false;
            player.sprinting = boost > 1f && input.sqrMagnitude > 0.001f;
            player.moving = input.sqrMagnitude > 0.001f;
            player.ChangeState();
        }

        // -----------------------------------------------------------------
        // Snapshot / maintain only colliders and bodies belonging to our player
        // -----------------------------------------------------------------

        private void CaptureColliderTree(Transform root)
        {
            if (root == null)
                return;

            Collider[] colliders = root.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < colliders.Length; i++)
                CaptureCollider(colliders[i]);
        }

        private void CaptureCollider(Collider collider)
        {
            if (collider == null || noclipColliderStates.ContainsKey(collider))
                return;

            noclipColliderStates.Add(collider, collider.enabled);
            collider.enabled = false;
        }

        private void CaptureBody(Rigidbody body)
        {
            if (body == null || noclipBodyStates.ContainsKey(body))
                return;

            noclipBodyStates.Add(body, new NoclipBodySnapshot
            {
                UseGravity = body.useGravity,
                Drag = body.drag,
                IsKinematic = body.isKinematic
            });

            body.useGravity = false;
            body.drag = 0f;
        }

        private void MaintainNoclipState()
        {
            foreach (KeyValuePair<Collider, bool> pair in noclipColliderStates)
            {
                if (pair.Key != null && pair.Key.enabled)
                {
                    try { pair.Key.enabled = false; }
                    catch { }
                }
            }

            foreach (KeyValuePair<Rigidbody, NoclipBodySnapshot> pair in noclipBodyStates)
            {
                if (pair.Key == null)
                    continue;

                try
                {
                    pair.Key.useGravity = false;
                    pair.Key.drag = 0f;
                }
                catch { }
            }
        }
    }
}
