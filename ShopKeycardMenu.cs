using HarmonyLib;
using System;
using System.Reflection;
using UnityEngine;
using Object = UnityEngine.Object;
using Insightware.Styles;

namespace RepoInsighware
{
    // SHOP KEYCARD: spawn backend for the secret shop door keycard. The
    // Overview card and the ESP row both expose a spawn button; every other
    // keycard function (teleports to crosshair/door, visibility, destroy,
    // door spawn/unlock, auto-deliver) was removed on request.
    //
    // A Harmony prefix on ShopKeycard.Start makes spawning reliable:
    //   - the game's LateStart would destroy the card when no shop door
    //     exists, so the prefix keeps the safe half of Start (instance slot
    //     + physGrabObject) and skips the coroutine;
    //   - cards spawn infinitely: each new clone takes the static instance
    //     slot instead of dying as a duplicate - older cards stay alive.
    public partial class MainController
    {
        // ------------------------------------------------------------
        // Cached reflection for the card's private physGrabObject field.
        // ------------------------------------------------------------
        private static FieldInfo _fiKeycardPhys;

        private static FieldInfo KeycardPhysField()
        {
            if (_fiKeycardPhys == null)
                _fiKeycardPhys = typeof(ShopKeycard).GetField(
                    "physGrabObject", BindingFlags.Instance | BindingFlags.NonPublic);
            return _fiKeycardPhys;
        }

        // ------------------------------------------------------------
        // Teleport
        // ------------------------------------------------------------
        private static PhysGrabObject GetCardPhys(ShopKeycard kc)
        {
            FieldInfo field = KeycardPhysField();
            return field != null ? field.GetValue(kc) as PhysGrabObject : null;
        }

        private static bool TeleportCardTo(ShopKeycard kc, Vector3 pos, Quaternion rot)
        {
            PhysGrabObject phys = GetCardPhys(kc);
            if (phys == null)
                return false;
            phys.Teleport(pos, rot);
            return true;
        }

        private Transform GetShopEye()
        {
            Camera cam = Camera.main;
            if (cam != null)
                return cam.transform;
            return localPlayer != null ? localPlayer.transform : null;
        }

        private Vector3 GetShopSpawnPosition()
        {
            Transform eye = GetShopEye();
            if (eye == null)
                return Vector3.zero;

            Ray ray = new Ray(eye.position, eye.forward);
            if (Physics.Raycast(ray, out RaycastHit hit, 5f))
                return hit.point + Vector3.up * 0.2f;

            return ray.GetPoint(4f);
        }

        private void TeleportKeycardToMe()
        {
            ShopKeycard kc = ShopKeycard.instance;
            if (kc == null)
            {
                featureStatus = "No keycard found.";
                return;
            }

            Transform target = localPlayer != null
                ? localPlayer.transform
                : (Camera.main != null ? Camera.main.transform : null);
            if (target == null)
                return;

            if (TeleportCardTo(kc, target.position + target.forward * 1.2f + Vector3.down * 0.3f, target.rotation))
                featureStatus = "Keycard teleported to you.";
        }

        // ------------------------------------------------------------
        // Spawn (unlimited)
        // ------------------------------------------------------------
        // The prefab/asset copy of the keycard is found once and cached; Unity's
        // fake-null keeps the cache valid across scene loads and drops it after
        // a domain reload automatically.
        private static ShopKeycard _keycardAssetSource;

        private ShopKeycard FindKeycardSource()
        {
            if (_keycardAssetSource != null)
                return _keycardAssetSource;

            ShopKeycard[] all = Resources.FindObjectsOfTypeAll<ShopKeycard>();
            for (int i = 0; i < all.Length; i++)
            {
                ShopKeycard candidate = all[i];
                if (candidate != null && candidate.gameObject != null && !candidate.gameObject.scene.IsValid())
                {
                    _keycardAssetSource = candidate;
                    break;
                }
            }

            return _keycardAssetSource;
        }

        // ------------------------------------------------------------
        // Guaranteed spawn: Harmony prefix on ShopKeycard.Start.
        //
        // The game's Start -> LateStart chain has two killers for a force
        // spawned card:
        //   1) LateStart destroys the card when ShopKeycardDoor.instance is
        //      null (levels without the secret shop);
        //   2) the same coroutine NREs when LevelGenerator.Instance is null.
        // For OUR clone the prefix keeps the safe half of Start (instance
        // slot + physGrabObject) and skips the coroutine entirely, so the
        // card always survives. The game's own keycard is untouched: the
        // prefix returns true unless the pending slot is this exact clone.
        // ------------------------------------------------------------
        private static bool _keycardHookAttempted;
        private static bool _keycardHookInstalled;

        internal static class KeycardSpawnRuntimeHooks
        {
            // The exact clone whose Start must be overridden; set right after
            // Instantiate (before activation), cleared by the prefix itself.
            internal static ShopKeycard PendingStartCard;

            internal static bool StartPrefix(ShopKeycard __instance)
            {
                ShopKeycard pending = PendingStartCard;
                if (pending == null || __instance != pending)
                    return true; // the game's own keycard: run normal Start

                PendingStartCard = null;

                // Unlimited spawn: the newest clone takes the static slot and
                // older spawned cards stay alive (nothing re-checks the slot
                // after Start runs).
                ShopKeycard.instance = __instance;

                // What LateStart would have assigned right after the door check.
                FieldInfo phys = KeycardPhysField();
                if (phys != null)
                    phys.SetValue(__instance, __instance.GetComponent<PhysGrabObject>());

                // Returning false skips the original Start, so LateStart never
                // runs: no door destroy, no LevelGenerator NRE, no forced
                // relocate / volume wipe for our spawned cards.
                return false;
            }
        }

        private void EnsureKeycardHooks()
        {
            if (_keycardHookAttempted)
                return;
            _keycardHookAttempted = true;

            try
            {
                Harmony harmony = new Harmony("RepoInsighware.KeycardSpawn");
                MethodInfo start = typeof(ShopKeycard).GetMethod(
                    "Start", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                MethodInfo prefix = typeof(KeycardSpawnRuntimeHooks).GetMethod(
                    "StartPrefix", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);

                if (start != null && prefix != null)
                {
                    harmony.Patch(start, prefix: new HarmonyMethod(prefix));
                    _keycardHookInstalled = true;
                    Debug.Log("[Keycard] Start hook installed (spawn bypass active).");
                }
                else
                {
                    Debug.LogWarning("[Keycard] ShopKeycard.Start not found; door check may destroy spawned cards.");
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[Keycard] Could not install spawn hook: " + ex);
            }
        }

        // Position hold after a force spawn: physics settles each card at the
        // crosshair spot for a short window (replaces the original blocking
        // while-loop; the game's relocate never runs for our cards).
        private ShopKeycard _pendingSpawn;
        private Vector3 _pendingSpawnPos;
        private float _pendingSpawnUntil;
        private float _spawnGiveUpAt;

        private void ForceSpawnKeycard()
        {
            if (KeycardSpawnRuntimeHooks.PendingStartCard != null)
            {
                featureStatus = "Spawn already pending.";
                return;
            }

            ShopKeycard source = FindKeycardSource();
            if (source == null || source.gameObject == null)
            {
                featureStatus = "Keycard source not found.";
                return;
            }

            EnsureKeycardHooks();

            Vector3 pos = GetShopSpawnPosition();

            // One live clone straight from the cached asset (no intermediate
            // template: a second live copy would steal ShopKeycard.instance
            // in Start and the real spawn would destroy itself as a duplicate).
            ShopKeycard spawned;
            try
            {
                spawned = Object.Instantiate(source);
            }
            catch (Exception ex)
            {
                featureStatus = "Spawn failed: " + ex.Message;
                return;
            }

            // Register the clone BEFORE activation so its Start is intercepted
            // by KeycardSpawnRuntimeHooks.StartPrefix (covers inactive assets).
            KeycardSpawnRuntimeHooks.PendingStartCard = spawned;

            spawned.gameObject.SetActive(true);
            spawned.transform.position = pos;
            spawned.transform.rotation = Quaternion.identity;
            spawned.enabled = true;

            _pendingSpawn = spawned;
            _pendingSpawnPos = pos;
            _pendingSpawnUntil = Time.time + 1.5f;
            _spawnGiveUpAt = Time.time + 5f;

            featureStatus = _keycardHookInstalled
                ? "Keycard spawned at crosshair (door check bypassed)."
                : "Keycard spawned - WARNING: bypass hook not installed, door check may destroy it.";
        }

        private void TickForceSpawn()
        {
            if (_pendingSpawn == null)
                return;

            if (Time.time < _pendingSpawnUntil)
            {
                _pendingSpawn.transform.position = _pendingSpawnPos;
                _pendingSpawn.transform.rotation = Quaternion.identity;
                return;
            }

            if (Time.time >= _spawnGiveUpAt || _pendingSpawn == null)
                _pendingSpawn = null;
        }

        // Called from Update: owns the spawn position hold.
        private void ShopKeycardTick()
        {
            TickForceSpawn();
        }

        // ------------------------------------------------------------
        // Overview card: spawn only (everything else was removed).
        // ------------------------------------------------------------
        private void DrawShopKeycardCard(Rect card)
        {
            DrawCard(card, "SHOP KEYCARD");

            if (DrawActionButton(
                    new Rect(card.x + 12f, card.y + 42f, card.width - 24f, 28f),
                    "Spawn Card", UIThemeStyleRender.Accent))
                ForceSpawnKeycard();
        }
    }
}
