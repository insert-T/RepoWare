using HarmonyLib;
using Insightware.Styles;
using Photon.Pun;
using System;
using System.Reflection;
using UnityEngine;

namespace RepoInsighware
{
    // Name + fake-ping controls for the Spoofing tab.
    // Only network-visible nickname and outgoing playerPing are touched.
    public partial class MainController
    {
        // Card heights expected by SpoofingTab.cs.
        private const float SpoofIdentityCardH = 160f;
        private const float NameSpoofKeepInterval = 2f;
        private const int FakePingInputMaxLength = 10; // parse first, then validate ushort range

        private string nameSpoofInput = "";
        private string nameSpoofOriginal = "";
        private string nameSpoofActive = "";
        private string nameSpoofCommitted = "";
        private bool nameSpoofKeep;
        private bool nameSpoofKeepPrev;
        private float nameSpoofKeepTimer;
        private bool nameSpoofInputInitialized;

        // Fake ping is injected only into this avatar's outgoing Photon serialization.
        private bool fakePingEnabled;
        private string fakePingInput = "100";
        private int fakePingCommitted = 100;

        // Jitter: while enabled, the value sent in each serialization is a random
        // number from [min..max], re-rolled a few times per second. It only
        // modulates the value while fake ping itself is enabled.
        private bool fakePingJitter;
        private string fakePingJitterMinInput = "40";
        private string fakePingJitterMaxInput = "220";
        private int fakePingJitterMin = 40;
        private int fakePingJitterMax = 220;
        private int fakePingJitterCurrent = 100;
        private float fakePingJitterTimer;
        private bool jitterInputsInitialized;

        // SteamID spoof: only the id that OTHER clients receive is replaced.
        // PlayerAvatar.steamID of the local avatar and the local stats keys
        // always keep the real id (captured once in ApplySteamIdSpoof).
        private string steamIdSpoofInput = "";
        private string steamIdSpoofActive = "";
        private string steamIdSpoofOriginal = "";
        private bool steamIdSpoofEnabled;
        private float steamIdSpoofKeepTimer;

        private static Harmony nameSpoofHarmony;
        private static bool nameSpoofHarmonyAttempted;
        private static bool nameSpoofFakePingPatchAttempted;
        private static bool nameSpoofAddToStatsManagerRpcPatchAttempted;

        // ------------------------------------------------------------
        // UI (Spoofing tab cards)
        // ------------------------------------------------------------

        private void DrawIdentityCard(Rect card)
        {
            DrawCard(card, "NAME");
            EnsureNameSpoofRuntimeHooks();

            if (!nameSpoofInputInitialized)
            {
                RefreshLocalPlayer(false);
                if (localPlayer != null)
                {
                    nameSpoofInput = NormalizeNetworkNickname(PhotonNetwork.NickName);
                    if (string.IsNullOrEmpty(nameSpoofInput))
                        nameSpoofInput = NormalizeNetworkNickname(GetPlayerDisplayName(localPlayer));
                    nameSpoofInputInitialized = true;
                }
            }

            float x = card.x + SpoofPad;
            float w = card.width - SpoofPad * 2f;
            float y = card.y + SpoofHeaderH;

            string typed = DrawLabeledField(new Rect(x, y, w, SpoofRowH), "Custom Name", nameSpoofInput);
            if (typed.Length > 24)
                typed = typed.Substring(0, 24);
            nameSpoofInput = typed;
            y += SpoofRowH + SpoofRowGap;

            DrawToggle(new Rect(x, y, w, SpoofRowH), "Keep Spoofed Name", ref nameSpoofKeep);
            y += SpoofRowH + 4f;

            DrawCardDescription(
                new Rect(x, y, w, 14f),
                "Best set before joining. Some in-room screens cache names until the avatar refreshes."
            );
            y += 14f + SpoofRowGap;

            float half = (w - SpoofRowGap) * 0.5f;
            if (DrawActionButton(new Rect(x, y, half, 26f), "Apply Name", UIThemeStyleRender.Accent))
                ApplyNameSpoof(nameSpoofInput);
            if (DrawActionButton(new Rect(x + half + SpoofRowGap, y, half, 26f), "Restore Original", UIThemeStyleRender.Accent))
                ResetNameSpoof();
        }

        private void DrawFakePingCard(Rect card)
        {
            DrawCard(card, "FAKE PING");
            EnsureNameSpoofRuntimeHooks();

            float x = card.x + SpoofPad;
            float w = card.width - SpoofPad * 2f;
            float y = card.y + SpoofHeaderH;

            DrawCardDescription(
                new Rect(x, y, w, 14f),
                "Changes the ping value sent in your player network data."
            );
            y += 14f + SpoofRowGap;

            string typedPing = DrawLabeledField(
                new Rect(x, y, w, SpoofRowH),
                "Custom Ping (0-65535 ms)",
                fakePingInput
            );
            fakePingInput = SanitizePingInput(typedPing);
            y += SpoofRowH + SpoofRowGap;

            DrawToggle(new Rect(x, y, w, SpoofRowH), "Enable Fake Ping", ref fakePingEnabled);
            y += SpoofRowH + SpoofRowGap;

            // Jitter: a random value inside [min..max], re-rolled a few times
            // per second while fake ping is enabled.
            DrawToggle(new Rect(x, y, w, SpoofRowH), "Jitter (random ping)", ref fakePingJitter);
            y += SpoofRowH + SpoofRowGap;

            // Show config-loaded min/max before the first edit (after that the
            // input fields drive the committed values).
            if (!jitterInputsInitialized)
            {
                jitterInputsInitialized = true;
                fakePingJitterMinInput = fakePingJitterMin.ToString();
                fakePingJitterMaxInput = fakePingJitterMax.ToString();
            }

            float halfPing = (w - SpoofRowGap) * 0.5f;
            fakePingJitterMinInput = DrawLabeledField(
                new Rect(x, y, halfPing, SpoofRowH),
                "Min (ms)",
                fakePingJitterMinInput
            );
            fakePingJitterMaxInput = DrawLabeledField(
                new Rect(x + halfPing + SpoofRowGap, y, halfPing, SpoofRowH),
                "Max (ms)",
                fakePingJitterMaxInput
            );
            ParseJitterRange();
            y += SpoofRowH + SpoofRowGap;

            DrawRestrictionNote(
                new Rect(x, y, w, 28f),
                "Other clients receive this value as your player ping. Your actual connection latency is unchanged."
            );
            y += 28f + SpoofRowGap;

            if (DrawActionButton(new Rect(x, y, w, 26f), "Apply Ping", UIThemeStyleRender.Accent))
                ApplyFakePingInput();
        }

        private float GetSpoofFakePingCardHeight()
        {
            return SpoofHeaderH + 14f + SpoofRowGap +
                   SpoofRowH + SpoofRowGap +          // custom ping field
                   SpoofRowH + SpoofRowGap +          // enable toggle
                   SpoofRowH + SpoofRowGap +          // jitter toggle
                   SpoofRowH + SpoofRowGap +          // min/max fields
                   28f + SpoofRowGap + 26f + 10f;
        }

        // ------------------------------------------------------------
        // SteamID spoof card
        // ------------------------------------------------------------

        private void DrawSteamIdCard(Rect card)
        {
            DrawCard(card, "STEAM ID");
            EnsureNameSpoofRuntimeHooks();

            float x = card.x + SpoofPad;
            float w = card.width - SpoofPad * 2f;
            float y = card.y + SpoofHeaderH;

            DrawCardDescription(
                new Rect(x, y, w, 14f),
                "Changes the SteamID other clients see. Local stats and avatar keep the real one."
            );
            y += 14f + SpoofRowGap;

            steamIdSpoofInput = DrawLabeledField(
                new Rect(x, y, w, SpoofRowH),
                "SteamID (5-20 digits)",
                steamIdSpoofInput
            );
            y += SpoofRowH + SpoofRowGap;

            DrawToggle(new Rect(x, y, w, SpoofRowH), "Enable SteamID Spoof", ref steamIdSpoofEnabled);
            y += SpoofRowH + SpoofRowGap;

            float half = (w - SpoofRowGap) * 0.5f;
            if (DrawActionButton(new Rect(x, y, half, 26f), "Apply SteamID", UIThemeStyleRender.Accent))
                ApplySteamIdSpoof();
            if (DrawActionButton(new Rect(x + half + SpoofRowGap, y, half, 26f), "Restore Original", UIThemeStyleRender.Accent))
                ResetSteamIdSpoof();
            y += 26f + SpoofRowGap;

            DrawRestrictionNote(
                new Rect(x, y, w, 28f),
                "Others keep the first ID they received - rejoin to refresh. Best applied before joining."
            );
        }

        private float GetSpoofSteamIdCardHeight()
        {
            return SpoofHeaderH + 14f + SpoofRowGap +
                   SpoofRowH + SpoofRowGap +          // steamid field
                   SpoofRowH + SpoofRowGap +          // enable toggle
                   26f + SpoofRowGap +                // apply / restore
                   28f + 10f;                         // restriction note
        }

        private void ParseJitterRange()
        {
            int min;
            if (int.TryParse(fakePingJitterMinInput, out min))
                fakePingJitterMin = Mathf.Clamp(min, 0, ushort.MaxValue);
            int max;
            if (int.TryParse(fakePingJitterMaxInput, out max))
                fakePingJitterMax = Mathf.Clamp(max, 0, ushort.MaxValue);
        }

        private void ApplySteamIdSpoof()
        {
            // Digits only,5-20 chars (a steamID64 is17 digits).
            string raw = steamIdSpoofInput ?? "";
            string digits = "";
            for (int i = 0; i < raw.Length && digits.Length < 20; i++)
            {
                if (raw[i] >= '0' && raw[i] <= '9')
                    digits += raw[i];
            }
            if (digits.Length < 5 || digits.Length > 20)
            {
                featureStatus = "SteamID must be 5-20 digits.";
                return;
            }

            RefreshLocalPlayer(false);
            if (localPlayer == null)
            {
                featureStatus = "Local player not found.";
                return;
            }

            // Capture the real id once - it stays on the local avatar forever.
            if (string.IsNullOrEmpty(steamIdSpoofOriginal))
            {
                string real = NameSpoofRuntimeHooks.GetSteamId(localPlayer);
                if (string.IsNullOrEmpty(real))
                {
                    try
                    {
                        real = PhotonNetwork.LocalPlayer != null
                            ? PhotonNetwork.LocalPlayer.UserId ?? ""
                            : "";
                    }
                    catch { }
                }
                steamIdSpoofOriginal = real;
            }

            steamIdSpoofInput = digits;
            steamIdSpoofActive = digits;
            steamIdSpoofEnabled = true;
            steamIdSpoofKeepTimer = 0f;
            EnsureNameSpoofRuntimeHooks();

            string result = "";
            try
            {
                if (GameManager.Multiplayer() && PhotonNetwork.InRoom)
                {
                    result = PushPlayerName(
                        !string.IsNullOrEmpty(nameSpoofActive) ? nameSpoofActive : PhotonNetwork.NickName);
                }
            }
            catch (Exception ex)
            {
                result = "Network error: " + ex.Message;
            }

            featureStatus = "SteamID set: " + digits + ". " + result;
            Debug.Log("[NameSpoof] ApplySteamIdSpoof: '" + digits +
                      "' original='" + steamIdSpoofOriginal + "'");
        }

        private void ResetSteamIdSpoof()
        {
            if (string.IsNullOrEmpty(steamIdSpoofActive))
            {
                steamIdSpoofEnabled = false;
                featureStatus = "No SteamID spoof to restore.";
                return;
            }

            steamIdSpoofEnabled = false;
            steamIdSpoofActive = "";
            // Push the real id back; clients that already applied a spoofed id
            // keep it until they rejoin (the vanilla RPC is blocked there).
            try
            {
                if (GameManager.Multiplayer() && PhotonNetwork.InRoom)
                {
                    PushPlayerName(
                        !string.IsNullOrEmpty(nameSpoofActive) ? nameSpoofActive : PhotonNetwork.NickName);
                }
            }
            catch { }

            featureStatus = "SteamID spoof disabled. Rejoin to restore it for other players.";
            Debug.Log("[NameSpoof] ResetSteamIdSpoof: original='" + steamIdSpoofOriginal + "'");
        }

        // ------------------------------------------------------------
        // Name spoof logic
        // ------------------------------------------------------------

        private bool ApplyNameSpoof(string rawName)
        {
            string name = NormalizeNetworkNickname(rawName);
            if (string.IsNullOrEmpty(name))
            {
                featureStatus = "Name cannot be empty.";
                return false;
            }

            RefreshLocalPlayer(false);
            if (localPlayer == null)
            {
                featureStatus = "Local player not found.";
                return false;
            }

            if (string.IsNullOrEmpty(nameSpoofOriginal) && string.IsNullOrEmpty(nameSpoofActive))
            {
                string original = "";
                try { original = PhotonNetwork.NickName; } catch { }
                if (string.IsNullOrEmpty(original))
                    original = GetPlayerDisplayName(localPlayer);
                nameSpoofOriginal = NormalizeNetworkNickname(original);
                if (string.IsNullOrEmpty(nameSpoofOriginal))
                    nameSpoofOriginal = "Player";
            }

            string result = PushPlayerName(name);
            nameSpoofActive = name;
            nameSpoofCommitted = name;
            nameSpoofKeepTimer = NameSpoofKeepInterval;
            featureStatus = "Name set: " + name + ". " + result;
            Debug.Log("[NameSpoof] ApplyNameSpoof: '" + name + "' -> " + result);
            return true;
        }

        private static string NormalizeNetworkNickname(string rawName)
        {
            string name = NameTagRegex.Replace(rawName ?? "", "");
            name = name.Replace("\r", " ").Replace("\n", " ").Trim();
            if (name.Length > 24)
                name = name.Substring(0, 24);
            return name;
        }

        private void ResetNameSpoof()
        {
            if (string.IsNullOrEmpty(nameSpoofOriginal))
            {
                nameSpoofActive = "";
                featureStatus = "Nothing to reset.";
                return;
            }

            RefreshLocalPlayer(false);
            if (localPlayer == null)
            {
                featureStatus = "Local player not found.";
                return;
            }

            string original = nameSpoofOriginal;
            string result = PushPlayerName(original);
            nameSpoofActive = "";
            nameSpoofCommitted = "";
            nameSpoofOriginal = "";
            nameSpoofInput = NormalizeNetworkNickname(original);
            featureStatus = "Name restored: " + original + ". " + result;
            Debug.Log("[NameSpoof] ResetNameSpoof: '" + original + "' -> " + result);
        }

        private string PushPlayerName(string name)
        {
            if (localPlayer == null)
                return "Local player not found.";

            string steamId = "";
            try
            {
                if (PhotonNetwork.LocalPlayer != null)
                    steamId = PhotonNetwork.LocalPlayer.UserId ?? "";
            }
            catch { }
            if (string.IsNullOrEmpty(steamId))
                steamId = NameSpoofRuntimeHooks.GetSteamId(localPlayer);

            // SteamID spoof: other clients must receive the selected id instead
            // of the real one. The local avatar is never touched.
            string spoofedSteamId = NameSpoofSteamIdActive;
            if (!string.IsNullOrEmpty(spoofedSteamId))
                steamId = spoofedSteamId;

            bool multiplayer = false;
            try { multiplayer = GameManager.Multiplayer(); } catch { }

            if (multiplayer)
            {
                try { PhotonNetwork.NickName = name; } catch { }
            }

            if (multiplayer && PhotonNetwork.InRoom &&
                localPlayer.photonView != null && localPlayer.photonView.IsMine)
            {
                try
                {
                    RemoveBufferedNameRegistration(localPlayer.photonView);
                    localPlayer.photonView.RPC(
                        "AddToStatsManagerRPC",
                        RpcTarget.AllBuffered,
                        new object[] { name, steamId }
                    );
                    Debug.Log("[NameSpoof] PushPlayerName: '" + name + "' inRoom=True isMine=True");
                    return "Sent to all players.";
                }
                catch (Exception ex)
                {
                    Debug.LogWarning("[NameSpoof] PushPlayerName failed: " + ex);
                    return "Network error: " + ex.Message;
                }
            }

            Debug.Log("[NameSpoof] PushPlayerName: '" + name + "' inRoom=" + PhotonNetwork.InRoom +
                      " multiplayer=" + multiplayer);
            return multiplayer ? "Not sent (no owned PhotonView)." : "Singleplayer: nothing to send.";
        }

        private void RemoveBufferedNameRegistration(PhotonView view)
        {
            if (view == null || PhotonNetwork.LocalPlayer == null)
                return;

            PhotonNetwork.RemoveBufferedRPCs(
                view.ViewID,
                "AddToStatsManagerRPC",
                new int[] { PhotonNetwork.LocalPlayer.ActorNumber }
            );
        }

        private string NameSpoofCommittedRaw()
        {
            return string.IsNullOrEmpty(nameSpoofCommitted) ? nameSpoofInput : nameSpoofCommitted;
        }

        private static string SanitizePingInput(string value)
        {
            if (string.IsNullOrEmpty(value))
                return string.Empty;

            char[] digits = new char[Math.Min(value.Length, FakePingInputMaxLength)];
            int count = 0;
            for (int i = 0; i < value.Length && count < FakePingInputMaxLength; i++)
            {
                char c = value[i];
                if (c >= '0' && c <= '9')
                    digits[count++] = c;
            }

            return count == 0 ? string.Empty : new string(digits, 0, count);
        }

        private void ApplyFakePingInput()
        {
            string valueText = SanitizePingInput(fakePingInput);
            int value;
            if (string.IsNullOrEmpty(valueText) || !int.TryParse(valueText, out value) ||
                value < 0 || value > ushort.MaxValue)
            {
                featureStatus = "Fake ping must be between 0 and 65535 ms.";
                return;
            }

            fakePingInput = value.ToString();
            fakePingCommitted = value;
            EnsureNameSpoofRuntimeHooks();

            featureStatus = fakePingEnabled
                ? "Fake ping applied: " + fakePingCommitted + " ms."
                : "Fake ping saved: " + fakePingCommitted + " ms. Enable Fake Ping to send it.";
            Debug.Log("[NameSpoof] ApplyFakePingInput: " + fakePingCommitted + " ms, enabled=" + fakePingEnabled);
        }

        internal bool NameSpoofFakePingEnabled
        {
            get { return fakePingEnabled; }
        }

        internal int NameSpoofFakePingValue
        {
            // Jitter modulates the outgoing value; the committed value stays the
            // fallback whenever jitter or fake ping is off.
            get { return fakePingJitter && fakePingEnabled && fakePingJitterCurrent > 0
                ? fakePingJitterCurrent
                : fakePingCommitted; }
        }

        // "" when no spoof is active - callers treat it as "use the real id".
        internal string NameSpoofSteamIdActive
        {
            get { return steamIdSpoofEnabled ? steamIdSpoofActive : ""; }
        }

        // The real id captured at apply time; never written back to the avatar.
        internal string NameSpoofSteamIdOriginal
        {
            get { return steamIdSpoofOriginal; }
        }

        private void NameSpoofTick()
        {
            EnsureNameSpoofRuntimeHooks();

            // Jitter rolls a new random ping every ~0.6-1.6 s.
            if (fakePingJitter && fakePingEnabled)
            {
                if (fakePingJitterMin > fakePingJitterMax)
                {
                    int swap = fakePingJitterMin;
                    fakePingJitterMin = fakePingJitterMax;
                    fakePingJitterMax = swap;
                    fakePingJitterMinInput = fakePingJitterMin.ToString();
                    fakePingJitterMaxInput = fakePingJitterMax.ToString();
                }

                fakePingJitterTimer -= Time.unscaledDeltaTime;
                if (fakePingJitterTimer <= 0f)
                {
                    fakePingJitterTimer = UnityEngine.Random.Range(0.6f, 1.6f);
                    fakePingJitterCurrent = UnityEngine.Random.Range(
                        fakePingJitterMin, fakePingJitterMax + 1);
                }
            }
            else
            {
                fakePingJitterCurrent = fakePingCommitted;
            }

            // SteamID spoof keep-alive: re-send the registration so late joiners
            // still end up with the selected id (RemoveBufferedRPCs / races).
            if (steamIdSpoofEnabled && !string.IsNullOrEmpty(steamIdSpoofActive))
            {
                steamIdSpoofKeepTimer -= Time.unscaledDeltaTime;
                if (steamIdSpoofKeepTimer <= 0f)
                {
                    steamIdSpoofKeepTimer = NameSpoofKeepInterval;
                    try
                    {
                        if (GameManager.Multiplayer() && PhotonNetwork.InRoom)
                        {
                            string keepName = !string.IsNullOrEmpty(nameSpoofActive)
                                ? nameSpoofActive
                                : PhotonNetwork.NickName;
                            PushPlayerName(keepName);
                        }
                    }
                    catch { }
                }
            }

            // A config can turn the name on before there is a player: wait for one.
            if (configWaitName)
            {
                if (nameSpoofKeep && localPlayer == null)
                    return;
                configWaitName = false;
                nameSpoofKeepPrev = false;
            }

            if (nameSpoofKeep != nameSpoofKeepPrev)
            {
                nameSpoofKeepPrev = nameSpoofKeep;
                if (nameSpoofKeep)
                {
                    if (!ApplyNameSpoof(nameSpoofInput))
                    {
                        nameSpoofKeep = false;
                        nameSpoofKeepPrev = false;
                    }
                }
                else
                {
                    ResetNameSpoof();
                }
                return;
            }

            if (!nameSpoofKeep || string.IsNullOrEmpty(nameSpoofActive))
                return;

            nameSpoofKeepTimer -= Time.unscaledDeltaTime;
            if (nameSpoofKeepTimer > 0f)
                return;
            nameSpoofKeepTimer = NameSpoofKeepInterval;

            RefreshLocalPlayer(false);
            if (localPlayer == null)
                return;

            string wanted = NormalizeNetworkNickname(NameSpoofCommittedRaw());
            if (wanted.Length > 0 && wanted != nameSpoofActive)
            {
                ApplyNameSpoof(wanted);
                return;
            }

            try
            {
                if (GameManager.Multiplayer() && PhotonNetwork.InRoom &&
                    PhotonNetwork.NickName != nameSpoofActive)
                {
                    PushPlayerName(nameSpoofActive);
                }
            }
            catch { }
        }

        // ------------------------------------------------------------
        // Harmony hooks
        // ------------------------------------------------------------

        private void EnsureNameSpoofRuntimeHooks()
        {
            NameSpoofRuntimeHooks.Controller = this;
            if (nameSpoofHarmonyAttempted)
                return;

            nameSpoofHarmonyAttempted = true;
            try
            {
                nameSpoofHarmony = new Harmony("RepoInsighware.NetworkSpoofing");
                EnsureFakePingPatch(nameSpoofHarmony);
                EnsureAddToStatsManagerPatch(nameSpoofHarmony);
                EnsureAddToStatsManagerRpcPatch(nameSpoofHarmony);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[NameSpoof] Could not install runtime hooks: " + ex);
            }
        }

        private static void EnsureAddToStatsManagerPatch(Harmony harmony)
        {
            if (harmony == null)
                return;

            try
            {
                BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                MethodInfo original = typeof(PlayerAvatar).GetMethod(
                    "AddToStatsManager", flags, null, Type.EmptyTypes, null);
                MethodInfo prefix = typeof(NameSpoofRuntimeHooks).GetMethod(
                    "AddToStatsManagerPrefix", BindingFlags.Static | BindingFlags.Public);

                if (original == null || prefix == null)
                {
                    Debug.LogWarning("[NameSpoof] AddToStatsManager not found; initial RPC interception unavailable.");
                    return;
                }

                harmony.Patch(original, prefix: new HarmonyMethod(prefix));
                Debug.Log("[NameSpoof] AddToStatsManager hook installed.");
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[NameSpoof] Could not install AddToStatsManager hook: " + ex);
            }
        }

        private static void EnsureAddToStatsManagerRpcPatch(Harmony harmony)
        {
            if (nameSpoofAddToStatsManagerRpcPatchAttempted || harmony == null)
                return;

            nameSpoofAddToStatsManagerRpcPatchAttempted = true;
            try
            {
                BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                MethodInfo original = typeof(PlayerAvatar).GetMethod("AddToStatsManagerRPC", flags);
                MethodInfo prefix = typeof(NameSpoofRuntimeHooks).GetMethod(
                    "AddToStatsManagerRpcPrefix", BindingFlags.Static | BindingFlags.Public);

                if (original == null || prefix == null)
                {
                    Debug.LogWarning("[NameSpoof] AddToStatsManagerRPC not found; in-room nickname update unavailable.");
                    return;
                }

                harmony.Patch(original, prefix: new HarmonyMethod(prefix));
                Debug.Log("[NameSpoof] AddToStatsManagerRPC hook installed.");
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[NameSpoof] Could not install AddToStatsManagerRPC hook: " + ex);
            }
        }

        private static void EnsureFakePingPatch(Harmony harmony)
        {
            if (nameSpoofFakePingPatchAttempted || harmony == null)
                return;

            nameSpoofFakePingPatchAttempted = true;
            try
            {
                BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                MethodInfo original = null;
                MethodInfo[] methods = typeof(PlayerAvatar).GetMethods(flags);
                for (int i = 0; i < methods.Length; i++)
                {
                    MethodInfo method = methods[i];
                    if (method.Name != "OnPhotonSerializeView")
                        continue;

                    ParameterInfo[] parameters = method.GetParameters();
                    if (parameters.Length > 0 && parameters[0].ParameterType == typeof(PhotonStream))
                    {
                        original = method;
                        break;
                    }
                }

                MethodInfo prefix = typeof(NameSpoofRuntimeHooks).GetMethod(
                    "FakePingPrefix", BindingFlags.Static | BindingFlags.Public);
                MethodInfo postfix = typeof(NameSpoofRuntimeHooks).GetMethod(
                    "FakePingPostfix", BindingFlags.Static | BindingFlags.Public);

                if (original == null || prefix == null || postfix == null)
                {
                    Debug.LogWarning("[NameSpoof] OnPhotonSerializeView not found; fake ping unavailable.");
                    return;
                }

                harmony.Patch(
                    original,
                    prefix: new HarmonyMethod(prefix),
                    postfix: new HarmonyMethod(postfix)
                );
                Debug.Log("[NameSpoof] Fake ping serialization hooks installed.");

                MethodInfo fixedUpdate = typeof(PlayerAvatar).GetMethod(
                    "FixedUpdate", flags, null, Type.EmptyTypes, null);
                MethodInfo localPostfix = typeof(NameSpoofRuntimeHooks).GetMethod(
                    "FakePingLocalPostfix", BindingFlags.Static | BindingFlags.Public);
                if (fixedUpdate != null && localPostfix != null)
                {
                    harmony.Patch(fixedUpdate, postfix: new HarmonyMethod(localPostfix));
                    Debug.Log("[NameSpoof] Fake ping local display hook installed.");
                }
                else
                {
                    Debug.LogWarning("[NameSpoof] PlayerAvatar.FixedUpdate not found; local ping display stays real.");
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[NameSpoof] Could not install fake ping hooks: " + ex);
            }
        }

        internal bool HandleAddToStatsManagerPrefix(PlayerAvatar avatar)
        {
            if (avatar == null || avatar.photonView == null || !avatar.photonView.IsMine)
                return true;

            bool multiplayer = false;
            try { multiplayer = GameManager.Multiplayer() && PhotonNetwork.InRoom; } catch { }
            if (!multiplayer)
                return true;

            // Replace the initial registration only when a spoofed name OR a
            // spoofed SteamID is active. Otherwise let the vanilla call run
            // untouched.
            string spoofedSteamId = NameSpoofSteamIdActive;
            bool spoofedName = !string.IsNullOrEmpty(nameSpoofActive);
            if (!spoofedName && string.IsNullOrEmpty(spoofedSteamId))
                return true;

            try
            {
                localPlayer = avatar;
                string realSteamId = "";
                try
                {
                    if (PhotonNetwork.LocalPlayer != null)
                        realSteamId = PhotonNetwork.LocalPlayer.UserId ?? "";
                }
                catch { }
                if (string.IsNullOrEmpty(realSteamId))
                    realSteamId = NameSpoofRuntimeHooks.GetSteamId(avatar);

                // When only the SteamID is spoofed the name stays whatever the
                // owner currently has (NickName is ours on the owner side).
                string rpcName = spoofedName ? nameSpoofActive : PhotonNetwork.NickName;
                if (string.IsNullOrEmpty(rpcName))
                    return true;

                string rpcSteamId = !string.IsNullOrEmpty(spoofedSteamId)
                    ? spoofedSteamId
                    : realSteamId;
                if (string.IsNullOrEmpty(rpcSteamId))
                    return true; // nothing sensible to send - vanilla path

                avatar.photonView.RPC(
                    "AddToStatsManagerRPC",
                    RpcTarget.AllBuffered,
                    new object[] { rpcName, rpcSteamId }
                );
                Debug.Log("[NameSpoof] AddToStatsManagerPrefix: replaced initial RPC with '" +
                          rpcName + "' steamId='" + rpcSteamId + "'");
                return false; // skip vanilla registration with the real name
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[NameSpoof] AddToStatsManager prefix failed: " + ex.Message);
                return true;
            }
        }
    }

    // Static Harmony bridge.
    internal static class NameSpoofRuntimeHooks
    {
        internal static MainController Controller;

        private static bool fakePingSendLogged;

        // PlayerAvatar.steamID is internal; this assembly cannot reference it directly.
        private static FieldInfo steamIdField;
        private static bool steamIdFieldSearched;

        internal static string GetSteamId(PlayerAvatar avatar)
        {
            if (avatar == null)
                return "";

            if (!steamIdFieldSearched)
            {
                steamIdFieldSearched = true;
                BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                steamIdField = typeof(PlayerAvatar).GetField("steamID", flags);
                if (steamIdField == null)
                    Debug.LogWarning("[NameSpoof] PlayerAvatar.steamID field not found.");
            }

            if (steamIdField == null)
                return "";

            try { return steamIdField.GetValue(avatar) as string ?? ""; }
            catch { return ""; }
        }

        internal static void SetSteamId(PlayerAvatar avatar, string value)
        {
            if (avatar == null)
                return;

            if (!steamIdFieldSearched)
            {
                steamIdFieldSearched = true;
                BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                steamIdField = typeof(PlayerAvatar).GetField("steamID", flags);
            }

            if (steamIdField == null)
                return;

            try { steamIdField.SetValue(avatar, value ?? ""); }
            catch { }
        }

        public struct FakePingPatchState
        {
            public int OriginalPing;
            public bool Overridden;
        }

        // Runs on the owner before PlayerAvatar.AddToStatsManager() sends the
        // initial RPC. Replaces the vanilla registration with the spoofed name.
        public static bool AddToStatsManagerPrefix(PlayerAvatar __instance)
        {
            try
            {
                MainController controller = Controller;
                if (controller == null)
                    return true;
                return controller.HandleAddToStatsManagerPrefix(__instance);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[NameSpoof] AddToStatsManager prefix failed: " + ex.Message);
                return true;
            }
        }

        // Runs on every client that receives AddToStatsManagerRPC.
        // Vanilla blocks re-application when steamID is already set; we allow a
        // nickname update when the RPC carries a name different from the stored one.
        public static bool AddToStatsManagerRpcPrefix(
            PlayerAvatar __instance,
            ref string _playerName,
            ref string _steamID,
            PhotonMessageInfo _info)
        {
            try
            {
                if (__instance == null || __instance.photonView == null)
                    return true;

                if (!SemiFunc.OwnerOnlyRPC(_info, __instance.photonView))
                    return true;

                string existingSteamId = GetSteamId(__instance);

                // SteamID spoof on our own avatar: the local field must keep the
                // real id (stats keys, avatar lookup) while other clients have
                // already received the spoofed one through the owner's send.
                if (__instance.photonView.IsMine)
                {
                    MainController controller = Controller;
                    string spoofedSteamId = controller != null
                        ? controller.NameSpoofSteamIdActive
                        : "";
                    if (!string.IsNullOrEmpty(spoofedSteamId))
                    {
                        string keepSteamId = controller.NameSpoofSteamIdOriginal;
                        if (string.IsNullOrEmpty(keepSteamId) &&
                            PhotonNetwork.LocalPlayer != null)
                            keepSteamId = PhotonNetwork.LocalPlayer.UserId ?? "";
                        if (string.IsNullOrEmpty(keepSteamId))
                            keepSteamId = existingSteamId;

                        if (string.IsNullOrEmpty(keepSteamId))
                            return true; // no real id yet - vanilla applies its values

                        __instance.AddToStatsManagerForced(_playerName, keepSteamId);
                        return false; // skip vanilla entirely
                    }
                }

                // If steamID is still empty, let vanilla run - it will apply the name.
                if (string.IsNullOrEmpty(existingSteamId))
                    return true;

                string newName = _playerName;
                if (string.IsNullOrEmpty(newName))
                    return false;

                Debug.Log("[NameSpoof] AddToStatsManagerRpcPrefix: name='" + newName +
                          "' existingSteamID='" + existingSteamId + "'");

                // steamID already set: vanilla would ignore this RPC. Apply the new
                // name directly, keeping the existing steamID so StatsManager stays
                // consistent.
                __instance.AddToStatsManagerForced(newName, existingSteamId);
                return false; // skip vanilla
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[NameSpoof] AddToStatsManagerRPC prefix failed: " + ex.Message);
                return true;
            }
        }

        public static void FakePingPrefix(
            PlayerAvatar __instance,
            PhotonStream stream,
            ref int ___playerPing,
            out FakePingPatchState __state)
        {
            __state = new FakePingPatchState
            {
                OriginalPing = ___playerPing,
                Overridden = false
            };

            try
            {
                MainController controller = Controller;
                if (controller == null || !controller.NameSpoofFakePingEnabled ||
                    stream == null || !stream.IsWriting || __instance == null)
                    return;

                PhotonView view = __instance.photonView;
                if (view == null || !view.IsMine)
                    return;

                __state.Overridden = true;
                ___playerPing = controller.NameSpoofFakePingValue;
                if (!fakePingSendLogged)
                {
                    fakePingSendLogged = true;
                    Debug.Log("[NameSpoof] Fake ping is being sent: " + ___playerPing + " ms.");
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[NameSpoof] Fake ping Prefix failed: " + ex.Message);
            }
        }

        public static void FakePingLocalPostfix(PlayerAvatar __instance, ref int ___playerPing)
        {
            try
            {
                MainController controller = Controller;
                if (controller == null || !controller.NameSpoofFakePingEnabled || __instance == null)
                    return;

                PhotonView view = __instance.photonView;
                if (view == null || !view.IsMine)
                    return;

                ___playerPing = controller.NameSpoofFakePingValue;
            }
            catch { }
        }

        public static void FakePingPostfix(ref int ___playerPing, FakePingPatchState __state)
        {
            if (__state.Overridden)
                ___playerPing = __state.OriginalPing;
        }
    }
}