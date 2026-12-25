using Insightware;
using Insightware.Styles;
using Photon.Pun;
using RepoInsighware.Design;
using System;
using UnityEngine;

namespace RepoInsighware
{
    // LOBBY category: "Spoofing" tab (network nickname and fake ping) and
    // "Lobby" tab (room info + participants, SteamID copy/open).
    public partial class MainController
    {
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
                   GetSpoofSteamIdCardHeight() + SpoofCardGap +
                   SpoofStatusH + 12f;
        }

        private void DrawSpoofingTab(Rect area)
        {
            DrawPageHeader(
                area,
                "Spoofing",
                "Photon nickname, network-transmitted fake ping, and SteamID spoofing."
            );

            float y = area.y + SpoofHeaderBlockH;

            Rect identityCard = new Rect(area.x, y, area.width, SpoofIdentityCardH);
            DrawIdentityCard(identityCard);
            y = identityCard.yMax + SpoofCardGap;

            Rect pingCard = new Rect(area.x, y, area.width, GetSpoofFakePingCardHeight());
            DrawFakePingCard(pingCard);
            y = pingCard.yMax + SpoofCardGap;

            Rect steamIdCard = new Rect(area.x, y, area.width, GetSpoofSteamIdCardHeight());
            DrawSteamIdCard(steamIdCard);
            y = steamIdCard.yMax + SpoofCardGap;

            DrawStatus(area, y - area.y);
        }

        // ------------------------------------------------------------
        // Lobby tab (L1): one-line header strip + PARTICIPANTS list
        // ------------------------------------------------------------

        private const float LobbyStripH = 48f;
        private const float LobbyRowH = 38f;
        private const float LobbyRowPitch = 42f;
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
        private GUIStyle lobbyNameStyle;

        private bool lobbyVersionLogged;

        private void EnsureLobbyStyles()
        {
            if (!lobbyVersionLogged)
            {
                lobbyVersionLogged = true;
                UnityEngine.Debug.Log("[Lobby] Lobby tab v3 (header strip / PARTICIPANTS) is active.");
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

            if (lobbyNameStyle == null)
            {
                lobbyNameStyle = new GUIStyle(lobbyTextStyle != null ? lobbyTextStyle : bodyStyle);
                lobbyNameStyle.fontStyle = FontStyle.Bold;
                lobbyNameStyle.fontSize = 12;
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
        // L1: a one-line header strip on top, then the participants card
        // stretches to fill the window (page scroll only takes over when
        // there are many participants).
        private float GetLobbyContentHeight()
        {
            float needed = GetLobbyNeededHeight();
            return Mathf.Max(needed, mainWindowRect.height - 72f);
        }

        private float GetLobbyNeededHeight()
        {
            RefreshLobbyData(false);
            return 49f +
                   LobbyStripH + LobbyCardGap +
                   GetLobbyPlayersCardHeight() + LobbyCardGap +
                   28f + 12f;
        }

        private void DrawLobbyTab(Rect area)
        {
            EnsureLobbyStyles();
            RefreshLobbyData(false);

            DrawPageHeader(
                area,
                "Lobby",
                "Room info and participants. Copy a SteamID or open a profile."
            );

            float y = area.y + 49f;

            Rect strip = new Rect(area.x, y, area.width, LobbyStripH);
            DrawLobbyHeaderStrip(strip);
            y = strip.yMax + LobbyCardGap;

            Rect playersCard = new Rect(area.x, y, area.width, GetLobbyPlayersCardHeight());
            DrawLobbyPlayersCard(playersCard);
            y = playersCard.yMax + LobbyCardGap;

            DrawStatus(area, y - area.y);
        }

        // L1 header strip: room / players / ping / region on one line,
        // Copy-all-IDs pinned at the right. Replaces the old 92px ROOM card.
        private void DrawLobbyHeaderStrip(Rect strip)
        {
            DrawFlatSurface(strip);

            float x = strip.x + SpoofPad;
            float w = strip.width - SpoofPad * 2f;
            float gap = 14f;

            Color accent = UIThemeStyleRender.Accent;
            const float copyW = 112f;
            float statsW = w - copyW - gap;
            float playersW = 80f;
            float pingW = 84f;
            float regionW = 92f;
            float roomW = Mathf.Max(110f, statsW - playersW - pingW - regionW - gap * 3f);

            string players = lobbyMaxPlayers > 0
                ? lobbyRows.Count + " / " + lobbyMaxPlayers
                : lobbyRows.Count.ToString();

            Color pingColor = UIThemeStyleRender.TextMuted;
            if (lobbyPing >= 0 && lobbyPing < 80)
                pingColor = new Color(0.35f, 0.85f, 0.45f, 1f);
            else if (lobbyPing >= 80 && lobbyPing < 160)
                pingColor = new Color(0.98f, 0.75f, 0.30f, 1f);
            else if (lobbyPing >= 160)
                pingColor = new Color(0.95f, 0.38f, 0.35f, 1f);

            float cx = x;
            DrawLobbyStripStat(new Rect(cx, strip.y, roomW, strip.height),
                "ROOM", lobbyInRoom ? lobbyRoomName : "Singleplayer", UIThemeStyleRender.TextHeader);
            cx += roomW + gap;
            DrawLobbyStripStat(new Rect(cx, strip.y, playersW, strip.height),
                "PLAYERS", players, UIThemeStyleRender.TextHeader);
            cx += playersW + gap;
            DrawLobbyStripStat(new Rect(cx, strip.y, pingW, strip.height),
                "PING", lobbyPing >= 0 ? lobbyPing + " ms" : "-", pingColor);
            cx += pingW + gap;
            DrawLobbyStripStat(new Rect(cx, strip.y, regionW, strip.height),
                "REGION", lobbyRegion, UIThemeStyleRender.TextHeader);

            // Copy every SteamID (moved here from the old card header).
            float copyY = strip.y + (strip.height - 28f) * 0.5f;
            if (DrawMiniTextButton(
                    new Rect(strip.xMax - SpoofPad - copyW, copyY, copyW, 28f),
                    "Copy all IDs", accent))
                CopyAllLobbySteamIds();
        }

        private void DrawLobbyStripStat(Rect r, string caption, string value, Color valueColor)
        {
            if (!IsRepaintEvent())
                return;

            Color previous = GUI.color;
            Color accent = UIThemeStyleRender.Accent;

            GUI.color = new Color(accent.r, accent.g, accent.b, 0.35f);
            GUI.DrawTexture(new Rect(r.x, r.y + 9f, 2f, r.height - 18f),
                Texture2D.whiteTexture, ScaleMode.StretchToFill, true);

            float tx = r.x + 9f;
            float tw = Mathf.Max(20f, r.width - 11f);
            GUI.color = UIThemeStyleRender.TextMuted;
            GUI.Label(new Rect(tx, r.y + 6f, tw, 12f), Loc.T(caption), featureStatusStyle ?? bodyStyle);

            GUI.color = valueColor;
            GUI.Label(new Rect(tx, r.y + 19f, tw, 20f), Loc.T(value), lobbyValueStyle ?? bodyStyle);
            GUI.color = previous;
        }

        // Participants (actor number, name, host/you chip, SteamID, copy / open).
        private void DrawLobbyPlayersCard(Rect card)
        {
            DrawCard(card, "PARTICIPANTS");

            float x = card.x + SpoofPad;
            float w = card.width - SpoofPad * 2f;

            // Column captions.
            float y = card.y + SpoofHeaderH;
            LobbyColumns cap = GetLobbyColumns(new Rect(x, y, w, LobbyRowH));
            GUI.color = new Color(1f, 1f, 1f, 0.75f);
            GUI.Label(new Rect(cap.BadgeX, y, 44f, 14f), Loc.T("ACTOR"), featureStatusStyle ?? bodyStyle);
            GUI.Label(new Rect(cap.NameX, y, 80f, 14f), Loc.T("NAME"), featureStatusStyle ?? bodyStyle);
            GUI.Label(new Rect(cap.RoleX, y, LobbyRoleW, 14f), Loc.T("ROLE"), featureStatusStyle ?? bodyStyle);
            GUI.Label(new Rect(cap.SteamX, y, 100f, 14f), Loc.T("STEAM ID"), featureStatusStyle ?? bodyStyle);
            GUI.color = Color.white;
            y += 18f;

            if (lobbyRows.Count == 0)
            {
                GUI.Label(new Rect(x + 8f, y, w - 16f, 20f), Loc.T("No players found."), featureStatusStyle ?? bodyStyle);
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

        private const float LobbyRoleW = 84f;
        private const float LobbySteamW = 148f;
        private const float LobbyBtnW = 54f;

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
                float hb = Anim.HoverProgress(r, "lobrow", row.Actor, hover, Anim.KindCardHover);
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
                    GUI.DrawTexture(new Rect(r.x + 1f, r.y + 6f, 2f, r.height - 12f),
                        Texture2D.whiteTexture, ScaleMode.StretchToFill, true);
                }

                // Actor badge.
                Rect badge = new Rect(c.BadgeX, r.y + (LobbyRowH - 20f) * 0.5f, 36f, 20f);
                GUI.color = row.Host
                    ? new Color(1f, 1f, 1f, 0.70f)
                    : new Color(1f, 1f, 1f, 0.42f);
                DrawRoundedSurface(badge, row.Host ? buttonActiveBackground : buttonBackground);
                GUI.color = Color.white;
                GUI.Label(badge, row.Actor > 0 ? Loc.T("#") + row.Actor : Loc.T("-"), lobbyBadgeStyle);

                // Name.
                GUI.color = UIThemeStyleRender.TextHeader;
                GUI.Label(new Rect(c.NameX, r.y, c.NameW, r.height), row.Name, lobbyNameStyle ?? lobbyTextStyle ?? bodyStyle);

                // Role chip.
                string role = row.Host && row.Local ? "HOST YOU" : (row.Host ? "HOST" : (row.Local ? "YOU" : ""));
                if (role.Length > 0)
                {
                    Rect chip = new Rect(c.RoleX, r.y + (LobbyRowH - 18f) * 0.5f, LobbyRoleW, 18f);
                    GUI.color = new Color(1f, 1f, 1f, 0.85f);
                    DrawRoundedSurface(chip, row.Host ? buttonActiveBackground : buttonBackground);
                    if (row.Host)
                    {
                        GUI.color = new Color(accent.r, accent.g, accent.b, 0.35f);
                        DrawRoundedSurface(chip, surfaceRingControl);
                    }
                    GUI.color = row.Host ? Color.white : UIThemeStyleRender.TextMuted;
                    GUI.Label(chip, Loc.T(role), lobbyBadgeStyle);
                }

                // SteamID.
                GUI.color = new Color(1f, 1f, 1f, hasId ? 0.80f : 0.40f);
                GUI.Label(new Rect(c.SteamX, r.y, LobbySteamW, r.height), hasId ? row.SteamId : Loc.T("-"), lobbyTextStyle ?? bodyStyle);

                GUI.color = previous;
            }

            // Buttons (every event type so clicks are handled).
            float by = r.y + (LobbyRowH - 26f) * 0.5f;
            if (DrawMiniTextButton(new Rect(c.CopyX, by, LobbyBtnW, 26f), "Copy", accent, hasId))
            {
                GUIUtility.systemCopyBuffer = row.SteamId;
                featureStatus = "Copied SteamID of " + row.Name + ": " + row.SteamId;
            }

            if (DrawMiniTextButton(new Rect(c.OpenX, by, LobbyBtnW, 26f), "Open", accent, hasId))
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
                GUI.Label(new Rect(rect.x, rect.y, rect.width, rect.height - 1f), Loc.T(label), lobbyBadgeStyle);
                GUI.color = previous;
            }

            return clicked;
        }

    }
}
