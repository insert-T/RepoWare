using System;
using System.Reflection;
using ExitGames.Client.Photon;
using HarmonyLib;
using Photon.Pun;
using Photon.Realtime;
using UnityEngine;

namespace RepoInsighware
{
    // Host-kick protection (trial).
    //
    // REPO's kick chain, verified against the decompiled game:
    //   host -> RaiseEvent(199) -> NetworkManager.OnEventReceivedCustom
    //        -> "Kicked" popup + TriggerLeavePhotonRoomForced()  (client leaves by itself)
    //   Photon's built-in kick is event203 -> PhotonNetwork.OnEvent, which is
    //   ignored while PhotonNetwork.EnableCloseConnection == false (the default).
    //
    // While Anti-Kick is on this file:
    //   1. A Harmony prefix swallows event199 before the game reacts.
    //   2. EnableCloseConnection is forced false every tick.
    //   3. Best-effort auto-reconnect if the server drops the connection anyway.
    public partial class MainController
    {
        private bool antiKickEnabled;
        private bool antiKickReconnect = true;

        private string antiKickRoomName = "";
        private float antiKickLastInRoomTime = -999f;
        private bool antiKickReconnectPending;
        private float antiKickReconnectTimer;
        private int antiKickReconnectAttempts;

        private static Harmony antiKickHarmony;
        private static bool antiKickHooksAttempted;

        internal bool AntiKickActive
        {
            get { return antiKickEnabled; }
        }

        // ------------------------------------------------------------
        // UI (Lobby tab card)
        // ------------------------------------------------------------

        private float GetAntiKickCardHeight()
        {
            return SpoofHeaderH +
                   (SpoofRowH + SpoofRowGap) * 2f +   // two toggles
                   28f + SpoofRowGap +                // restriction note
                   10f;
        }

        private void DrawAntiKickCard(Rect card)
        {
            DrawCard(card, "ANTI-KICK");
            EnsureAntiKickHooks();

            float x = card.x + SpoofPad;
            float w = card.width - SpoofPad * 2f;
            float y = card.y + SpoofHeaderH;

            DrawToggle(
                new Rect(x, y, w, SpoofRowH),
                "Anti-Kick (block host kick)",
                ref antiKickEnabled
            );
            y += SpoofRowH + SpoofRowGap;

            DrawToggle(
                new Rect(x, y, w, SpoofRowH),
                "Auto-Reconnect",
                ref antiKickReconnect
            );
            y += SpoofRowH + SpoofRowGap;

            DrawRestrictionNote(
                new Rect(x, y, w, 28f),
                "Swallows the kick event (199) and the Photon CloseConnection kick, then rejoins if the server drops you. The host can still close the room."
            );
        }

        // ------------------------------------------------------------
        // Tick (called from Update next to NameSpoofTick)
        // ------------------------------------------------------------

        private void AntiKickTick()
        {
            AntiKickRuntimeHooks.Controller = this;
            EnsureAntiKickHooks();

            // Photon's built-in kick (event203) is ignored while this is false.
            if (antiKickEnabled && PhotonNetwork.EnableCloseConnection)
                PhotonNetwork.EnableCloseConnection = false;

            if (PhotonNetwork.InRoom && PhotonNetwork.CurrentRoom != null)
            {
                antiKickRoomName = PhotonNetwork.CurrentRoom.Name;
                antiKickLastInRoomTime = Time.realtimeSinceStartup;
                antiKickReconnectPending = false;
                antiKickReconnectAttempts = 0;
            }
            else if (antiKickReconnectPending)
            {
                antiKickReconnectTimer -= Time.unscaledDeltaTime;
                if (antiKickReconnectTimer <= 0f)
                    AntiKickReconnectStep();
            }
        }

        // Called from the NetworkManager.OnDisconnected postfix.
        internal void OnAntiKickDisconnected(DisconnectCause cause)
        {
            if (!antiKickEnabled || !antiKickReconnect)
                return;

            // Own quit / own leave: nothing to undo, drop the cached room.
            if (cause == DisconnectCause.ApplicationQuit ||
                cause == DisconnectCause.DisconnectByClientLogic)
            {
                antiKickRoomName = "";
                antiKickReconnectPending = false;
                return;
            }

            // Only rejoin a room we were in very recently.
            if (string.IsNullOrEmpty(antiKickRoomName))
                return;
            if (Time.realtimeSinceStartup - antiKickLastInRoomTime > 30f)
                return;

            antiKickReconnectPending = true;
            antiKickReconnectTimer = 1.5f;
            antiKickReconnectAttempts = 0;
            featureStatus = "Anti-kick: connection lost (" + cause + "), reconnecting...";
            Debug.Log("[AntiKick] Disconnected (" + cause +
                      "), scheduling rejoin to '" + antiKickRoomName + "'");
        }

        private void AntiKickReconnectStep()
        {
            antiKickReconnectAttempts++;
            if (antiKickReconnectAttempts > 6)
            {
                antiKickReconnectPending = false;
                featureStatus = "Anti-kick: reconnect failed (room '" + antiKickRoomName + "').";
                Debug.LogWarning("[AntiKick] Reconnect gave up after6 attempts.");
                return;
            }

            ClientState state = PhotonNetwork.NetworkingClient != null
                ? PhotonNetwork.NetworkingClient.State
                : ClientState.Disconnected;

            if (state == ClientState.ConnectedToMasterServer ||
                state == ClientState.JoinedLobby)
            {
                if (PhotonNetwork.JoinRoom(antiKickRoomName))
                {
                    featureStatus = "Anti-kick: rejoining room '" + antiKickRoomName + "'...";
                    antiKickReconnectTimer = 3f;
                    return;
                }
            }
            else if (state == ClientState.Disconnected ||
                     state == ClientState.Disconnecting)
            {
                PhotonNetwork.ConnectUsingSettings();
                antiKickReconnectTimer = 4f;
                return;
            }

            // Still connecting - wait.
            antiKickReconnectTimer =2f;
        }

        // Status line when a kick was swallowed.
        internal void OnKickBlocked()
        {
            featureStatus = "Anti-kick: host kick blocked.";
            Debug.Log("[AntiKick] Blocked kick event199 - staying in the room.");
        }

        // ------------------------------------------------------------
        // Harmony install (same pattern as EnsureNameSpoofRuntimeHooks)
        // ------------------------------------------------------------

        private void EnsureAntiKickHooks()
        {
            if (antiKickHooksAttempted)
                return;
            antiKickHooksAttempted = true;

            try
            {
                antiKickHarmony = new Harmony("RepoInsighware.AntiKick");
                BindingFlags flags = BindingFlags.Instance |
                                     BindingFlags.Public |
                                     BindingFlags.NonPublic;

                MethodInfo kickEvent = typeof(NetworkManager)
                    .GetMethod("OnEventReceivedCustom", flags);
                MethodInfo kickPrefix = typeof(AntiKickRuntimeHooks)
                    .GetMethod("KickEventPrefix", BindingFlags.Static | BindingFlags.Public);
                if (kickEvent != null && kickPrefix != null)
                {
                    antiKickHarmony.Patch(kickEvent, prefix: new HarmonyMethod(kickPrefix));
                    Debug.Log("[AntiKick] Kick event hook installed.");
                }
                else
                {
                    Debug.LogWarning("[AntiKick] NetworkManager.OnEventReceivedCustom not found.");
                }

                MethodInfo disconnected = typeof(NetworkManager)
                    .GetMethod("OnDisconnected", flags);
                MethodInfo discPostfix = typeof(AntiKickRuntimeHooks)
                    .GetMethod("OnDisconnectedPostfix", BindingFlags.Static | BindingFlags.Public);
                if (disconnected != null && discPostfix != null)
                {
                    antiKickHarmony.Patch(disconnected, postfix: new HarmonyMethod(discPostfix));
                    Debug.Log("[AntiKick] Disconnect hook installed.");
                }
                else
                {
                    Debug.LogWarning("[AntiKick] NetworkManager.OnDisconnected not found.");
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[AntiKick] Could not install hooks: " + ex);
            }
        }
    }

    // Static Harmony bridge (same pattern as NameSpoofRuntimeHooks).
    internal static class AntiKickRuntimeHooks
    {
        internal static MainController Controller;

        // Swallows the game's kick event (199) before NetworkManager reacts.
        public static bool KickEventPrefix(EventData photonEvent)
        {
            try
            {
                MainController controller = Controller;
                if (controller != null && controller.AntiKickActive &&
                    photonEvent != null && photonEvent.Code ==199)
                {
                    controller.OnKickBlocked();
                    return false;
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[AntiKick] KickEventPrefix failed: " + ex.Message);
            }
            return true;
        }

        public static void OnDisconnectedPostfix(DisconnectCause cause)
        {
            try
            {
                MainController controller = Controller;
                if (controller != null)
                    controller.OnAntiKickDisconnected(cause);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[AntiKick] OnDisconnectedPostfix failed: " + ex.Message);
            }
        }
    }
}
