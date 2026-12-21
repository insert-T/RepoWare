using HarmonyLib;
using Insightware;
using Insightware.Styles;
using Photon.Pun;
using RepoInsighware.Design;
using System;
using System.Reflection;
using UnityEngine;

namespace RepoInsighware
{
    // LOBBY category: "Spoofing" tab (network nickname and fake ping) and
    // "Lobby" tab (Force Start Game for non-host clients).
    //
    // NOTE: game-internal names used below (SemiFunc.IsMasterClient*, the lobby
    // menu start handler, RunManager.ChangeLevel) are resolved by reflection and
    // are best guesses. Verify them against Assembly-CSharp (dnSpy) and adjust
    // the *Names arrays if a method is not found.
    public partial class MainController
    {
        private const float ForceStartBypassSeconds = 3f;

        // Host-check methods on SemiFunc that get forced while the bypass is on.
        private static readonly string[] HostTrueNames =
            { "IsMasterClient", "IsMasterClientOrSingleplayer" };
        private static readonly string[] HostFalseNames =
            { "IsNotMasterClient" };

        // Lobby-menu handlers that start the run, tried in order.
        private static readonly string[] LobbyStartTypeNames = { "MenuPageLobby" };
        private static readonly string[] LobbyStartMethodNames = { "ButtonStart", "StartGame" };

        private float lobbyBypassTimer;
        private static Harmony lobbyHarmony;
        private static bool lobbyHarmonyAttempted;

        // ------------------------------------------------------------
        // Spoofing tab: only features the game can replicate to unmodified peers.
        // ------------------------------------------------------------

        private const float SpoofHeaderBlockH = 49f;   // page header (title + subtitle + divider)
        private const float SpoofStatusH = 28f;

        // Total scroll height of the Spoofing tab (used by GetContentHeight).
        private float GetSpoofingContentHeight()
        {
            return SpoofHeaderBlockH +
                   SpoofIdentityCardH + SpoofCardGap +
                   GetSpoofFakePingCardHeight() + SpoofCardGap +
                   SpoofStatusH + 12f;
        }

        private void DrawSpoofingTab(Rect area)
        {
            DrawPageHeader(
                area,
                "Spoofing",
                "Photon nickname and network-transmitted fake ping."
            );

            float y = area.y + SpoofHeaderBlockH;

            Rect identityCard = new Rect(area.x, y, area.width, SpoofIdentityCardH);
            DrawIdentityCard(identityCard);
            y = identityCard.yMax + SpoofCardGap;

            Rect pingCard = new Rect(area.x, y, area.width, GetSpoofFakePingCardHeight());
            DrawFakePingCard(pingCard);
            y = pingCard.yMax + SpoofCardGap;

            DrawStatus(area, y - area.y);
        }

        // ------------------------------------------------------------
        // Lobby tab: ROOM info, PARTICIPANTS list, SINGLEPLAYER (force start)
        // ------------------------------------------------------------

        private const float LobbyRoomCardH = 92f;
        private const float LobbyForceCardH = 118f;
        private const float LobbyRowH = 28f;
        private const float LobbyRowPitch = 30f;
        private const float LobbyCardGap = 10f;

        private struct LobbyRow
        {
            public int Actor;          // Photon actor number, 0 when offline
            public string Name;
            public string SteamId;
            public bool Host;
            public bool Local;
        }

        private readonly System.Collections.Generic.List<LobbyRow> lobbyRows =
            new System.Collections.Generic.List<LobbyRow>();
        private float lobbyRowsNextRefresh;
        private bool lobbyInRoom;
        private string lobbyRoomName = "-";
        private string lobbyRegion = "-";
        private int lobbyPing = -1;
        private int lobbyMaxPlayers;

        private GUIStyle lobbyValueStyle;
        private GUIStyle lobbyTagStyle;
        private GUIStyle lobbyBadgeStyle;
        private GUIStyle lobbyTextStyle;

        private bool lobbyVersionLogged;

        private void EnsureLobbyStyles()
        {
            if (!lobbyVersionLogged)
            {
                lobbyVersionLogged = true;
                UnityEngine.Debug.Log("[Lobby] Lobby tab v2 (ROOM / PARTICIPANTS / SINGLEPLAYER) is active.");
            }

            if (lobbyValueStyle == null)
            {
                lobbyValueStyle = new GUIStyle(buttonStyle);
                lobbyValueStyle.alignment = TextAnchor.MiddleLeft;
                lobbyValueStyle.fontSize = 14;
                lobbyValueStyle.padding = new RectOffset(0, 0, 0, 0);
            }

            if (lobbyTagStyle == null)
            {
                lobbyTagStyle = new GUIStyle(buttonStyle);
                lobbyTagStyle.alignment = TextAnchor.MiddleLeft;
                lobbyTagStyle.fontSize = 10;
                lobbyTagStyle.padding = new RectOffset(0, 0, 0, 0);
            }

            if (lobbyBadgeStyle == null)
            {
                lobbyBadgeStyle = new GUIStyle(buttonStyle);
                lobbyBadgeStyle.alignment = TextAnchor.MiddleCenter;
                lobbyBadgeStyle.fontSize = 10;
                lobbyBadgeStyle.padding = new RectOffset(0, 0, 0, 0);
            }

            if (lobbyTextStyle == null)
            {
                lobbyTextStyle = new GUIStyle(bodyStyle);
                lobbyTextStyle.wordWrap = false;
                lobbyTextStyle.clipping = TextClipping.Clip;
                lobbyTextStyle.alignment = TextAnchor.MiddleLeft;
            }
        }

        // Collected twice a second: room info and one row per participant.
        private void RefreshLobbyData(bool force)
        {
            if (!force && Time.unscaledTime < lobbyRowsNextRefresh)
                return;
            lobbyRowsNextRefresh = Time.unscaledTime + 0.5f;

            lobbyRows.Clear();
            lobbyInRoom = false;
            lobbyRoomName = "-";
            lobbyRegion = "-";
            lobbyPing = -1;
            lobbyMaxPlayers = 0;

            try { lobbyInRoom = PhotonNetwork.InRoom; } catch { }

            System.Collections.IList avatars = null;
            try { avatars = SemiFunc.PlayerGetList() as System.Collections.IList; } catch { }

            if (lobbyInRoom)
            {
                try
                {
                    Photon.Realtime.Room room = PhotonNetwork.CurrentRoom;
                    if (room != null)
                    {
                        lobbyRoomName = string.IsNullOrEmpty(room.Name) ? "-" : room.Name;
                        lobbyMaxPlayers = room.MaxPlayers;
                    }
                    lobbyRegion = string.IsNullOrEmpty(PhotonNetwork.CloudRegion) ? "-" : PhotonNetwork.CloudRegion;
                    lobbyPing = PhotonNetwork.GetPing();
                }
                catch { }

                try
                {
                    Photon.Realtime.Player[] players = PhotonNetwork.PlayerList;
                    for (int i = 0; i < players.Length; i++)
                    {
                        Photon.Realtime.Player p = players[i];
                        if (p == null)
                            continue;

                        LobbyRow row = new LobbyRow();
                        row.Actor = p.ActorNumber;
                        row.Host = p.IsMasterClient;
                        row.Local = p.IsLocal;
                        row.Name = string.IsNullOrEmpty(p.NickName) ? "Player" : p.NickName;
                        row.SteamId = "";

                        if (avatars != null)
                        {
                            for (int a = 0; a < avatars.Count; a++)
                            {
                                PlayerAvatar av = avatars[a] as PlayerAvatar;
                                if (av == null || av.photonView == null || av.photonView.Owner == null ||
                                    av.photonView.Owner.ActorNumber != p.ActorNumber)
                                    continue;

                                // Photon NickName is the room-synchronized identity.
                                // Do not prefer PlayerAvatar.playerName here: it can be a
                                // cached value from the initial registration RPC.
                                row.Name = string.IsNullOrEmpty(p.NickName) ? "Player" : p.NickName;
                                row.SteamId = ReadMemberString(av, "steamID") ?? "";
                                break;
                            }
                        }

                        row.Name = NameTagRegex.Replace(row.Name ?? "", "").Trim();
                        if (row.Name.Length == 0)
                            row.Name = "Player";
                        lobbyRows.Add(row);
                    }
                }
                catch { }
            }
            else
            {
                // Singleplayer / not in a room: only the local player.
                RefreshLocalPlayer(false);
                LobbyRow row = new LobbyRow();
                row.Actor = 0;
                row.Host = true;
                row.Local = true;
                row.Name = localPlayer != null ? GetPlayerDisplayName(localPlayer) : "Player";
                row.Name = NameTagRegex.Replace(row.Name ?? "", "").Trim();
                if (row.Name.Length == 0)
                    row.Name = "Player";
                row.SteamId = localPlayer != null ? (ReadMemberString(localPlayer, "steamID") ?? "") : "";
                lobbyMaxPlayers = 1;
                lobbyRows.Add(row);
            }
        }

        private float GetLobbyPlayersCardHeight()
        {
            int n = lobbyRows.Count;
            float rows = n > 0 ? n * LobbyRowPitch : 24f;
            return SpoofHeaderH + 16f + rows + 10f;
        }

        // Total scroll height of the tab (used by GetContentHeight).
        private float GetLobbyContentHeight()
        {
            RefreshLobbyData(false);
            return 49f +
                   LobbyRoomCardH + LobbyCardGap +
                   GetLobbyPlayersCardHeight() + LobbyCardGap +
                   LobbyForceCardH + LobbyCardGap +
                   28f + 12f;
        }

        private void DrawLobbyTab(Rect area)
        {
            EnsureLobbyStyles();
            RefreshLobbyData(false);

            DrawPageHeader(
                area,
                "Lobby",
                "Room info, participants and start controls."
            );

            float y = area.y + 49f;

            Rect roomCard = new Rect(area.x, y, area.width, LobbyRoomCardH);
            DrawLobbyRoomCard(roomCard);
            y = roomCard.yMax + LobbyCardGap;

            Rect playersCard = new Rect(area.x, y, area.width, GetLobbyPlayersCardHeight());
            DrawLobbyPlayersCard(playersCard);
            y = playersCard.yMax + LobbyCardGap;

            Rect forceCard = new Rect(area.x, y, area.width, LobbyForceCardH);
            DrawLobbyForceCard(forceCard);
            y = forceCard.yMax + LobbyCardGap;

            DrawStatus(area, y - area.y);
        }

        // Card 1: four small stat blocks.
        private void DrawLobbyRoomCard(Rect card)
        {
            DrawCard(card, "ROOM");

            float x = card.x + SpoofPad;
            float w = card.width - SpoofPad * 2f;
            float y = card.y + SpoofHeaderH;
            const float gap = 8f;
            float cw = (w - gap * 3f) / 4f;

            string players = lobbyMaxPlayers > 0
                ? lobbyRows.Count + " / " + lobbyMaxPlayers
                : lobbyRows.Count.ToString();

            DrawLobbyStat(new Rect(x, y, cw, 40f), "ROOM", lobbyInRoom ? lobbyRoomName : "Singleplayer");
            DrawLobbyStat(new Rect(x + (cw + gap), y, cw, 40f), "PLAYERS", players);
            DrawLobbyStat(new Rect(x + (cw + gap) * 2f, y, cw, 40f), "PING", lobbyPing >= 0 ? lobbyPing + " ms" : "-");
            DrawLobbyStat(new Rect(x + (cw + gap) * 3f, y, cw, 40f), "REGION", lobbyRegion);
        }

        private void DrawLobbyStat(Rect r, string caption, string value)
        {
            Event e = Event.current;
            if (e == null || e.type != EventType.Repaint)
                return;

            Color previous = GUI.color;
            Color accent = UIThemeStyleRender.Accent;

            GUI.color = new Color(1f, 1f, 1f, 0.72f);
            DrawRoundedSurface(r, buttonBackground);
            GUI.color = new Color(accent.r, accent.g, accent.b, 0.42f);
            GUI.DrawTexture(new Rect(r.x + 1f, r.y + 6f, 2f, r.height - 12f), Texture2D.whiteTexture);

            GUI.color = Color.white;
            GUI.Label(new Rect(r.x + 9f, r.y + 3f, r.width - 12f, 14f), caption, featureStatusStyle ?? bodyStyle);
            GUI.Label(new Rect(r.x + 9f, r.y + 17f, r.width - 12f, 20f), value, lobbyValueStyle);
            GUI.color = previous;
        }

        // Card 2: participants (actor number, name, host/you tag, SteamID, copy / open).
        private void DrawLobbyPlayersCard(Rect card)
        {
            DrawCard(card, "PARTICIPANTS");

            float x = card.x + SpoofPad;
            float w = card.width - SpoofPad * 2f;
            Color accent = UIThemeStyleRender.Accent;

            // Header button: copy every SteamID.
            if (DrawMiniTextButton(new Rect(card.xMax - SpoofPad - 96f, card.y + 8f, 96f, 20f), "Copy all IDs", accent))
                CopyAllLobbySteamIds();

            // Column captions.
            float y = card.y + SpoofHeaderH;
            LobbyColumns cap = GetLobbyColumns(new Rect(x, y, w, LobbyRowH));
            GUI.color = new Color(1f, 1f, 1f, 0.75f);
            GUI.Label(new Rect(cap.BadgeX, y, 40f, 14f), "ACTOR", featureStatusStyle ?? bodyStyle);
            GUI.Label(new Rect(cap.NameX, y, 80f, 14f), "NAME", featureStatusStyle ?? bodyStyle);
            GUI.Label(new Rect(cap.SteamX, y, 100f, 14f), "STEAM ID", featureStatusStyle ?? bodyStyle);
            GUI.color = Color.white;
            y += 16f;

            if (lobbyRows.Count == 0)
            {
                GUI.Label(new Rect(x + 8f, y, w - 16f, 20f), "No players found.", featureStatusStyle ?? bodyStyle);
                return;
            }

            for (int i = 0; i < lobbyRows.Count; i++)
            {
                DrawLobbyRow(new Rect(x, y, w, LobbyRowH), lobbyRows[i]);
                y += LobbyRowPitch;
            }
        }

        private struct LobbyColumns
        {
            public float BadgeX, NameX, NameW, RoleX, SteamX, CopyX, OpenX;
        }

        private const float LobbyRoleW = 70f;
        private const float LobbySteamW = 134f;
        private const float LobbyBtnW = 38f;

        private static LobbyColumns GetLobbyColumns(Rect r)
        {
            LobbyColumns c = new LobbyColumns();
            float right = r.xMax - 8f;
            c.OpenX = right - LobbyBtnW;
            c.CopyX = c.OpenX - 4f - LobbyBtnW;
            c.SteamX = c.CopyX - 8f - LobbySteamW;
            c.RoleX = c.SteamX - 6f - LobbyRoleW;
            c.BadgeX = r.x + 8f;
            c.NameX = c.BadgeX + 34f + 8f;
            c.NameW = Mathf.Max(24f, c.RoleX - 6f - c.NameX);
            return c;
        }

        private void DrawLobbyRow(Rect r, LobbyRow row)
        {
            Event e = Event.current;
            Color accent = UIThemeStyleRender.Accent;
            LobbyColumns c = GetLobbyColumns(r);
            bool hasId = !string.IsNullOrEmpty(row.SteamId);

            if (e != null && e.type == EventType.Repaint)
            {
                bool hover = r.Contains(e.mousePosition);
                float hb = Anim.HoverProgress(r, "lobrow:" + row.Actor + ":" + row.Name, hover, Anim.KindCardHover);
                Color previous = GUI.color;

                GUI.color = new Color(1f, 1f, 1f, 0.54f + 0.12f * hb);
                DrawRoundedSurface(r, buttonBackground);
                if (hb > 0.001f)
                {
                    GUI.color = new Color(1f, 1f, 1f, hb * 0.45f);
                    DrawRoundedSurface(r, buttonHoverBackground);
                }

                if (row.Local)
                {
                    GUI.color = new Color(accent.r, accent.g, accent.b, 0.95f);
                    GUI.DrawTexture(new Rect(r.x, r.y, 2f, r.height), Texture2D.whiteTexture);
                }

                // Actor badge.
                Rect badge = new Rect(c.BadgeX, r.y + 5f, 34f, 18f);
                GUI.color = row.Host
                    ? new Color(1f, 1f, 1f, 0.70f)
                    : new Color(1f, 1f, 1f, 0.42f);
                DrawRoundedSurface(badge, row.Host ? buttonActiveBackground : buttonBackground);
                GUI.color = Color.white;
                GUI.Label(badge, row.Actor > 0 ? "#" + row.Actor : "-", lobbyBadgeStyle);

                // Name.
                GUI.color = Color.white;
                GUI.Label(new Rect(c.NameX, r.y, c.NameW, r.height), row.Name, lobbyTextStyle);

                // Role tags.
                string role = row.Host && row.Local ? "HOST  YOU" : (row.Host ? "HOST" : (row.Local ? "YOU" : ""));
                if (role.Length > 0)
                {
                    GUI.color = row.Host ? accent : new Color(1f, 1f, 1f, 0.65f);
                    GUI.Label(new Rect(c.RoleX, r.y, LobbyRoleW, r.height), role, lobbyTagStyle);
                }

                // SteamID.
                GUI.color = new Color(1f, 1f, 1f, hasId ? 0.80f : 0.40f);
                GUI.Label(new Rect(c.SteamX, r.y, LobbySteamW, r.height), hasId ? row.SteamId : "-", lobbyTextStyle);

                GUI.color = previous;
            }

            // Buttons (every event type so clicks are handled).
            float by = r.y + 4f;
            if (DrawMiniTextButton(new Rect(c.CopyX, by, LobbyBtnW, 20f), "Copy", accent, hasId))
            {
                GUIUtility.systemCopyBuffer = row.SteamId;
                featureStatus = "Copied SteamID of " + row.Name + ": " + row.SteamId;
            }

            if (DrawMiniTextButton(new Rect(c.OpenX, by, LobbyBtnW, 20f), "Open", accent, hasId))
            {
                try
                {
                    Application.OpenURL("https://steamcommunity.com/profiles/" + row.SteamId);
                    featureStatus = "Opened Steam profile of " + row.Name + ".";
                }
                catch (Exception ex)
                {
                    featureStatus = "Could not open profile: " + ex.Message;
                }
            }
        }

        private void CopyAllLobbySteamIds()
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            int count = 0;
            for (int i = 0; i < lobbyRows.Count; i++)
            {
                LobbyRow row = lobbyRows[i];
                if (string.IsNullOrEmpty(row.SteamId))
                    continue;

                if (sb.Length > 0)
                    sb.Append('\n');
                sb.Append(row.Name).Append(" | #").Append(row.Actor).Append(" | ").Append(row.SteamId);
                if (row.Host)
                    sb.Append(" | host");
                count++;
            }

            if (count == 0)
            {
                featureStatus = "No SteamIDs to copy.";
                return;
            }

            GUIUtility.systemCopyBuffer = sb.ToString();
            featureStatus = "Copied " + count + " SteamID(s).";
        }

        // Card 3: force start.
        private void DrawLobbyForceCard(Rect card)
        {
            DrawCard(card, "SINGLEPLAYER");

            float x = card.x + SpoofPad;
            float w = card.width - SpoofPad * 2f;
            float y = card.y + SpoofHeaderH;

            if (DrawActionButton(new Rect(x, y, w, 28f), "Force Start Game", UIThemeStyleRender.Accent))
                ForceStartGame();
            y += 28f + SpoofRowGap;

            DrawRestrictionNote(
                new Rect(x, y, w, 30f),
                "Calls the lobby start path with the host check forced on this client. Works only if the game accepts it from a non-host."
            );
        }

        // Small text button without the inner padding of DrawActionButton, so short labels fit.
        private bool DrawMiniTextButton(Rect rect, string label, Color accent, bool enabled = true)
        {
            Event e = Event.current;
            bool hover = enabled && e != null && rect.Contains(e.mousePosition);
            bool clicked = false;
            string key = "mini:" + label;

            if (enabled && e != null && e.type == EventType.MouseDown && e.button == 0 && hover)
            {
                e.Use();
                clicked = true;
                Anim.TriggerPress(rect, key, Anim.KindButtonPress);
            }

            if (e != null && e.type == EventType.Repaint)
            {
                float hb = Anim.HoverProgress(rect, key, hover, Anim.KindButtonHover);
                float pb = Anim.PressProgress(rect, key, Anim.KindButtonPress);
                Color previous = GUI.color;

                GUI.color = new Color(1f, 1f, 1f, enabled ? 1f : 0.45f);
                if (buttonBackground != null)
                    DrawRoundedSurface(rect, buttonBackground);

                if (buttonHoverBackground != null && hb > 0.001f)
                {
                    GUI.color = new Color(1f, 1f, 1f, hb);
                    DrawRoundedSurface(rect, buttonHoverBackground);
                }

                if (buttonActiveBackground != null && pb > 0.001f)
                {
                    GUI.color = new Color(1f, 1f, 1f, pb);
                    DrawRoundedSurface(rect, buttonActiveBackground);
                }

                GUI.color = new Color(accent.r, accent.g, accent.b, Mathf.Clamp01(hb * 0.08f + pb * 0.14f));
                DrawRoundedSurface(rect, surfaceFillControl);

                GUI.color = enabled
                    ? new Color(accent.r, accent.g, accent.b, Mathf.Lerp(0.14f, 0.42f, Mathf.Max(hb, pb)))
                    : new Color(0.62f, 0.62f, 0.65f, 0.40f);
                GUI.DrawTexture(new Rect(rect.x + 5f, rect.yMax - 2f, Mathf.Max(0f, rect.width - 10f), 1f), Texture2D.whiteTexture);

                GUI.color = enabled ? Color.white : new Color(1f, 1f, 1f, 0.45f);
                GUI.Label(new Rect(rect.x, rect.y, rect.width, rect.height - 1f), label, lobbyBadgeStyle);
                GUI.color = previous;
            }

            return clicked;
        }

        // ------------------------------------------------------------
        // Force start
        // ------------------------------------------------------------

        private void ForceStartGame()
        {
            bool multiplayer = false;
            try { multiplayer = GameManager.Multiplayer(); } catch { }
            bool isHost = !multiplayer || PhotonNetwork.IsMasterClient;

            if (!isHost)
                EnsureLobbyHooks();

            lobbyBypassTimer = isHost ? 0f : ForceStartBypassSeconds;
            LobbyForceStartHooks.Bypass = lobbyBypassTimer > 0f;

            try
            {
                string path = InvokeLobbyStart();
                if (path == null)
                {
                    LobbyForceStartHooks.Bypass = false;
                    lobbyBypassTimer = 0f;
                    featureStatus = "Force start: no start method found (check names in MainController.Lobby.cs).";
                    return;
                }

                featureStatus = "Force start sent via " + path + (isHost ? "." : " (host check bypassed).");
            }
            catch (Exception ex)
            {
                LobbyForceStartHooks.Bypass = false;
                lobbyBypassTimer = 0f;
                Exception inner = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
                featureStatus = "Force start failed: " + inner.Message;
                Debug.LogWarning("[Lobby] Force start failed: " + inner);
            }
        }

        // Returns a description of the path used, or null when nothing was found.
        private string InvokeLobbyStart()
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            Assembly asm = typeof(PlayerAvatar).Assembly;

            // 1) Lobby menu start handler (same code path as the Start button).
            foreach (string typeName in LobbyStartTypeNames)
            {
                Type type = asm.GetType(typeName, false);
                if (type == null)
                    continue;

                UnityEngine.Object target = UnityEngine.Object.FindObjectOfType(type);
                if (target == null)
                    continue;

                foreach (string methodName in LobbyStartMethodNames)
                {
                    MethodInfo method = type.GetMethod(methodName, flags, null, Type.EmptyTypes, null);
                    if (method == null)
                        continue;

                    method.Invoke(target, null);
                    return typeName + "." + methodName;
                }
            }

            // 2) Direct level change: RunManager.ChangeLevel(true, false, <default type>).
            RunManager run = RunManager.instance;
            if (run != null)
            {
                foreach (MethodInfo method in typeof(RunManager).GetMethods(flags))
                {
                    if (method.Name != "ChangeLevel")
                        continue;

                    ParameterInfo[] ps = method.GetParameters();
                    if (ps.Length < 2 || ps[0].ParameterType != typeof(bool) || ps[1].ParameterType != typeof(bool))
                        continue;

                    object[] args = new object[ps.Length];
                    args[0] = true;
                    args[1] = false;
                    for (int i = 2; i < ps.Length; i++)
                    {
                        Type pt = ps[i].ParameterType;
                        args[i] = ps[i].HasDefaultValue
                            ? ps[i].DefaultValue
                            : (pt.IsValueType ? Activator.CreateInstance(pt) : null);
                    }

                    method.Invoke(run, args);
                    return "RunManager.ChangeLevel";
                }
            }

            return null;
        }

        // Called from Update(): keeps the host-check bypass alive for a short window only.
        private void LobbyForceStartTick()
        {
            if (lobbyBypassTimer <= 0f)
            {
                LobbyForceStartHooks.Bypass = false;
                return;
            }

            lobbyBypassTimer -= Time.unscaledDeltaTime;
            LobbyForceStartHooks.Bypass = lobbyBypassTimer > 0f;
        }

        private void EnsureLobbyHooks()
        {
            if (lobbyHarmonyAttempted)
                return;
            lobbyHarmonyAttempted = true;

            try
            {
                lobbyHarmony = new Harmony("RepoInsighware.LobbyForceStart");
                Type semi = typeof(PlayerAvatar).Assembly.GetType("SemiFunc", false);
                if (semi == null)
                {
                    Debug.LogWarning("[Lobby] SemiFunc type not found.");
                    lobbyHarmony = null;
                    return;
                }

                MethodInfo toTrue = typeof(LobbyForceStartHooks).GetMethod("ForceTrue", BindingFlags.Static | BindingFlags.Public);
                MethodInfo toFalse = typeof(LobbyForceStartHooks).GetMethod("ForceFalse", BindingFlags.Static | BindingFlags.Public);
                const BindingFlags sf = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
                int patched = 0;

                foreach (string n in HostTrueNames)
                {
                    MethodInfo m = semi.GetMethod(n, sf, null, Type.EmptyTypes, null);
                    if (m == null || m.ReturnType != typeof(bool))
                        continue;
                    lobbyHarmony.Patch(m, postfix: new HarmonyMethod(toTrue));
                    patched++;
                }
                foreach (string n in HostFalseNames)
                {
                    MethodInfo m = semi.GetMethod(n, sf, null, Type.EmptyTypes, null);
                    if (m == null || m.ReturnType != typeof(bool))
                        continue;
                    lobbyHarmony.Patch(m, postfix: new HarmonyMethod(toFalse));
                    patched++;
                }

                Debug.Log("[Lobby] Host-check hooks installed: " + patched);
            }
            catch (Exception ex)
            {
                lobbyHarmony = null;
                Debug.LogWarning("[Lobby] Could not install hooks: " + ex);
            }
        }
    }

    internal static class LobbyForceStartHooks
    {
        internal static bool Bypass;

        public static void ForceTrue(ref bool __result)
        {
            if (Bypass) __result = true;
        }

        public static void ForceFalse(ref bool __result)
        {
            if (Bypass) __result = false;
        }
    }
}