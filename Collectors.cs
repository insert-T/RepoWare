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
    // COLLECTORS tab (WORLD category).
    //   - AUTOMATION : auto-detect / auto-activate
    //   - ACTIONS    : detect + activate all, activate next, complete all
    //   - COLLECTORS : live list of every collection point with its state,
    //                  per-point Activate / TP buttons, click a row to select it
    //   - COLLECTOR STATE : force the selected collector into any state, lock / unlock
    public partial class MainController
    {
        private const float CollectorsTopCardHeight = 168f;
        private const float CollectorsListCardHeight = 210f;
        private const float CollectorsStateCardHeight = 136f;
        private const float CollectorsListRefreshInterval = 0.5f;

        private readonly List<ExtractionPoint> collectorEntries = new List<ExtractionPoint>(8);
        private Vector2 collectorListScroll;
        private int collectorSelected;
        private float collectorListRefreshAt;

        private static readonly Color CollectorColorReady = new Color(1.00f, 0.62f, 0.20f, 1f);
        private static readonly Color CollectorColorActive = new Color(0.35f, 0.88f, 0.50f, 1f);
        private static readonly Color CollectorColorBusy = new Color(1.00f, 0.80f, 0.25f, 1f);
        private static readonly Color CollectorColorDone = new Color(0.55f, 0.78f, 0.60f, 1f);
        private static readonly Color CollectorColorBad = new Color(0.95f, 0.35f, 0.35f, 1f);

        // ------------------------------------------------------------
        // TAB
        // ------------------------------------------------------------

        private void DrawCollectorsTab(Rect area)
        {
            DrawPageHeader(
                area,
                "Collectors",
                "Collection points: automation, controls, and live status."
            );

            const float gap = 12f;
            float cardTop = area.y + 49f;
            float columnWidth = (area.width - gap) * 0.5f;

            // ---------------- AUTOMATION (left) ----------------
            Rect autoCard = new Rect(area.x, cardTop, columnWidth, CollectorsTopCardHeight);
            DrawCard(autoCard, "AUTOMATION");

            float ax = autoCard.x + 12f;
            float aw = autoCard.width - 24f;

            DrawToggle(
                new Rect(ax, autoCard.y + 35f, aw, 20f),
                "Auto-Detect",
                ref autoDiscoverExtractionPoints
            );

            Rect autoActivateRow = new Rect(ax, autoCard.y + 58f, aw, 20f);
            DrawToggle(
                autoActivateRow,
                "Auto-Activate",
                ref autoCompleteExtractionPoints
            );
            DrawHostBadge(autoActivateRow.xMax - 15f, autoActivateRow.y + 4f);

            GUI.Label(
                new Rect(ax, autoCard.y + 84f, aw, 36f),
                "Through-wall collection-point ESP is under\nESP → Truck & Collection.",
                bodyStyle
            );

            DrawRestrictionNote(
                new Rect(ax, autoCard.y + 121f, aw, 12f),
                "Auto-activation: host / solo only."
            );

            // ---------------- ACTIONS (right) ----------------
            Rect actionsCard = new Rect(
                area.x + columnWidth + gap,
                cardTop,
                columnWidth,
                CollectorsTopCardHeight
            );
            DrawCard(actionsCard, "ACTIONS");

            float bx = actionsCard.x + 12f;
            float bw = actionsCard.width - 24f;

            Rect detectAllBtn = new Rect(bx, actionsCard.y + 35f, bw, 24f);
            if (DrawActionButton(
                detectAllBtn,
                "Detect and Activate All Points",
                UIThemeStyleRender.Accent))
            {
                RefreshHostState(true);
                DiscoverAllExtractionPoints();
                collectorListRefreshAt = 0f;
            }
            DrawHostBadge(detectAllBtn.xMax - 15f, detectAllBtn.y + 6f);

            Rect activateNextBtn = new Rect(bx, actionsCard.y + 63f, bw, 24f);
            if (DrawActionButton(
                activateNextBtn,
                "Activate Next",
                UIThemeStyleRender.Accent))
            {
                ActivateNextExtractionPoint();
                collectorListRefreshAt = 0f;
            }
            DrawHostBadge(activateNextBtn.xMax - 15f, activateNextBtn.y + 6f);

            Rect completeAllBtn = new Rect(bx, actionsCard.y + 91f, bw, 24f);
            if (DrawActionButton(
                completeAllBtn,
                "Complete All Collectors",
                UIThemeStyleRender.Accent))
            {
                CompleteAllExtractionPoints();
                collectorListRefreshAt = 0f;
            }
            DrawHostBadge(completeAllBtn.xMax - 15f, completeAllBtn.y + 6f);

            Rect spawnLootBtn = new Rect(bx, actionsCard.y + 119f, bw, 24f);
            if (DrawActionButton(
                spawnLootBtn,
                "Spawn Loot For Quota",
                UIThemeStyleRender.Accent))
            {
                SpawnQuotaLoot();
            }
            DrawHostBadge(spawnLootBtn.xMax - 15f, spawnLootBtn.y + 6f);

            DrawRestrictionNote(
                new Rect(bx, actionsCard.y + 149f, bw, 12f),
                "Detect / Activate / Complete: host / solo only.  Spawn Loot: host / solo."
            );

            // ---------------- COLLECTORS LIST ----------------
            Rect listCard = new Rect(
                area.x,
                autoCard.yMax + gap,
                area.width,
                CollectorsListCardHeight
            );
            DrawCard(listCard, "COLLECTORS");

            RefreshCollectorEntries(false);

            if (collectorSelected < 0 || collectorSelected >= collectorEntries.Count)
                collectorSelected = 0;

            int completed = ReadRoundDirectorInt("extractionPointsCompleted");
            int total = ReadRoundDirectorInt("extractionPoints");
            string summary = collectorEntries.Count + " found";
            if (total > 0)
                summary += "  |  Completed " + Mathf.Max(0, completed) + " / " + total;

            DrawRestrictionNote(
                new Rect(listCard.x + 12f, listCard.y + 31f, listCard.width - 24f, 13f),
                summary + "  |  Click a row to select it. TP is a local action."
            );

            Rect listArea = new Rect(
                listCard.x + 12f,
                listCard.y + 47f,
                listCard.width - 24f,
                listCard.height - 57f
            );

            if (collectorEntries.Count == 0)
            {
                GUI.Label(
                    new Rect(listArea.x, listArea.y + 4f, listArea.width, 24f),
                    "No collection points found.",
                    bodyStyle
                );
            }
            else
            {
                DrawCollectorRows(listArea);
            }

            Rect stateCard = new Rect(
                area.x,
                listCard.yMax + gap,
                area.width,
                CollectorsStateCardHeight
            );
            DrawCollectorStateCard(stateCard);

            DrawStatus(area, stateCard.yMax - area.y + 8f);
        }

        private void DrawCollectorRows(Rect listArea)
        {
            const float rowHeight = 30f;
            const float rowGap = 6f;
            const float btnW = 70f;
            const float btnH = 22f;
            const float btnGap = 4f;

            float contentHeight = collectorEntries.Count * (rowHeight + rowGap);
            bool needsScroll = contentHeight > listArea.height;
            float innerWidth = listArea.width - (needsScroll ? 16f : 0f);

            collectorListScroll = GUI.BeginScrollView(
                listArea,
                collectorListScroll,
                new Rect(0f, 0f, innerWidth, contentHeight),
                false,
                needsScroll
            );

            Vector3 playerPos = Vector3.zero;
            bool hasPlayerPos = false;
            if (localPlayer != null && localPlayer.playerTransform != null)
            {
                playerPos = localPlayer.playerTransform.position;
                hasPlayerPos = true;
            }

            for (int i = 0; i < collectorEntries.Count; i++)
            {
                ExtractionPoint point = collectorEntries[i];
                if (point == null)
                    continue;

                Rect row = new Rect(0f, i * (rowHeight + rowGap), innerWidth, rowHeight);

                bool selected = i == collectorSelected;
                Color prev = GUI.color;
                GUI.color = Color.white;
                DrawRoundedSurface(row, selected ? buttonActiveBackground : buttonBackground);
                if (selected)
                {
                    GUI.color = UIThemeStyleRender.Accent;
                    GUI.DrawTexture(new Rect(row.x, row.y + 6f, 2f, row.height - 12f), Texture2D.whiteTexture);
                }
                GUI.color = prev;

                string stateName = GetCollectorStateName(point);
                bool locked = point.isLocked;
                bool idle = stateName == "Idle";
                bool canActivate = idle && !locked;

                string label;
                Color stateColor = GetCollectorStateDisplay(stateName, locked, out label);

                // Name
                GUI.Label(
                    new Rect(row.x + 8f, row.y, 110f, row.height),
                    "Collector #" + (i + 1),
                    bodyStyle
                );

                // State
                Color prevContent = GUI.contentColor;
                GUI.contentColor = stateColor;
                GUI.Label(
                    new Rect(row.x + 124f, row.y, 120f, row.height),
                    label,
                    bodyStyle
                );
                GUI.contentColor = prevContent;

                // Distance
                if (hasPlayerPos)
                {
                    float dist = Vector3.Distance(playerPos, point.transform.position);
                    GUI.Label(
                        new Rect(row.x + 250f, row.y, 80f, row.height),
                        dist.ToString("0") + " m",
                        bodyStyle
                    );
                }

                // Buttons
                float by = row.y + (row.height - btnH) * 0.5f;
                float tpX = row.xMax - btnW - 6f;
                float actX = tpX - btnW - btnGap;

                // Click anywhere on the row (left of the buttons) to select it.
                Event rowEvent = Event.current;
                Rect clickArea = new Rect(row.x, row.y, actX - 4f - row.x, row.height);
                if (rowEvent != null &&
                    rowEvent.type == EventType.MouseDown &&
                    rowEvent.button == 0 &&
                    clickArea.Contains(rowEvent.mousePosition))
                {
                    collectorSelected = i;
                    rowEvent.Use();
                }

                bool activatePressed = DrawActionButton(
                    new Rect(actX, by, btnW, btnH),
                    "Activate",
                    canActivate ? UIThemeStyleRender.Accent : UIThemeStyleRender.TextMuted
                );
                DrawHostBadge(actX + btnW - 14f, by + 5f,
                    new Vector2(listArea.x - collectorListScroll.x,
                                listArea.y - collectorListScroll.y));

                bool tpPressed = DrawActionButton(
                    new Rect(tpX, by, btnW, btnH),
                    "TP",
                    UIThemeStyleRender.Accent
                );

                if (activatePressed)
                    ActivateCollector(point, i + 1, canActivate);

                if (tpPressed)
                    TeleportToCollector(point, i + 1);
            }

            GUI.EndScrollView();
        }

        // ------------------------------------------------------------
        // DATA
        // ------------------------------------------------------------

        private void RefreshCollectorEntries(bool force)
        {
            if (!force && Time.unscaledTime < collectorListRefreshAt)
                return;

            collectorListRefreshAt = Time.unscaledTime + CollectorsListRefreshInterval;
            collectorEntries.Clear();

            RefreshLocalPlayer(false);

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

                if (point != null && !collectorEntries.Contains(point))
                    collectorEntries.Add(point);
            }
        }

        private static string GetCollectorStateName(ExtractionPoint point)
        {
            FieldInfo stateField = CollectorGetCachedField(typeof(ExtractionPoint), "currentState");
            if (stateField == null)
                return "Unknown";

            try
            {
                object value = stateField.GetValue(point);
                return value != null ? value.ToString() : "Unknown";
            }
            catch
            {
                return "Unknown";
            }
        }

        private static Color GetCollectorStateDisplay(string state, bool locked, out string label)
        {
            switch (state)
            {
                case "Idle":
                    if (locked)
                    {
                        label = "LOCKED";
                        return CollectorColorBad;
                    }
                    label = "READY";
                    return CollectorColorReady;

                case "Active":
                    label = "ACTIVE";
                    return CollectorColorActive;

                case "Success":
                    label = "SUCCESS";
                    return CollectorColorActive;

                case "Surplus":
                    label = "SURPLUS";
                    return CollectorColorActive;

                case "TaxReturn":
                    label = "TAX RETURN";
                    return CollectorColorActive;

                case "Warning":
                    label = "WARNING";
                    return CollectorColorBusy;

                case "Extracting":
                    label = "EXTRACTING";
                    return CollectorColorBusy;

                case "Cancel":
                    label = "CANCELED";
                    return CollectorColorBad;

                case "Complete":
                    label = "COMPLETED";
                    return CollectorColorDone;

                default:
                    label = state.ToUpperInvariant();
                    return UIThemeStyleRender.TextMuted;
            }
        }

        private static int ReadRoundDirectorInt(string fieldName)
        {
            RoundDirector director = RoundDirector.instance;
            if (director == null)
                return 0;

            try
            {
                FieldInfo field = GetCachedField(typeof(RoundDirector), fieldName);
                if (field != null)
                    return Convert.ToInt32(field.GetValue(director));
            }
            catch { }

            return 0;
        }

        // ------------------------------------------------------------
        // ACTIONS
        // ------------------------------------------------------------

        private void ActivateCollector(ExtractionPoint point, int number, bool canActivate)
        {
            if (!canActivate)
            {
                featureStatus = "Collector #" + number + " cannot be activated right now.";
                return;
            }

            try
            {
                point.OnClick();
                collectorListRefreshAt = 0f;
                featureStatus = "Collector #" + number + ": activation requested.";
            }
            catch (Exception ex)
            {
                featureStatus = "Collector #" + number + ": " + (ex.InnerException ?? ex).Message;
            }
        }

        private void TeleportToCollector(ExtractionPoint point, int number)
        {
            RefreshLocalPlayer(true);

            if (localPlayer == null || localPlayer.playerTransform == null)
            {
                featureStatus = "Local player not found.";
                return;
            }

            try
            {
                localPlayer.playerTransform.position = point.transform.position;
                featureStatus = "Teleported to collector #" + number + ".";
            }
            catch (Exception ex)
            {
                featureStatus = "Collector TP: " + ex.Message;
            }
        }

        // ------------------------------------------------------------
        // STATE CONTROL
        // ------------------------------------------------------------

        private void DrawCollectorStateCard(Rect card)
        {
            DrawCard(card, "COLLECTOR STATE");

            float x = card.x + 12f;
            float w = card.width - 24f;

            ExtractionPoint point = null;
            if (collectorSelected >= 0 && collectorSelected < collectorEntries.Count)
                point = collectorEntries[collectorSelected];

            if (point == null)
            {
                GUI.Label(
                    new Rect(x, card.y + 35f, w, 24f),
                    "Select a collector in the list above.",
                    bodyStyle
                );
                return;
            }

            string currentName = GetCollectorStateName(point);
            string currentLabel;
            Color currentColor = GetCollectorStateDisplay(currentName, point.isLocked, out currentLabel);

            GUI.Label(
                new Rect(x, card.y + 33f, 160f, 20f),
                "Selected: Collector #" + (collectorSelected + 1),
                bodyStyle
            );

            Color prevContent = GUI.contentColor;
            GUI.contentColor = currentColor;
            GUI.Label(
                new Rect(x + 170f, card.y + 33f, w - 170f, 20f),
                "State: " + currentLabel,
                bodyStyle
            );
            GUI.contentColor = prevContent;

            const float gap = 4f;
            const float h = 24f;
            float colW = (w - gap * 3f) / 4f;

            ExtractionPoint.State[] states =
            {
                ExtractionPoint.State.Idle,
                ExtractionPoint.State.Active,
                ExtractionPoint.State.Success,
                ExtractionPoint.State.Warning,
                ExtractionPoint.State.Extracting,
                ExtractionPoint.State.Cancel,
                ExtractionPoint.State.Complete,
                ExtractionPoint.State.Surplus
            };
            string[] labels =
            {
                "Ready", "Active", "Success", "Warning",
                "Extracting", "Cancel", "Complete", "Surplus"
            };

            for (int i = 0; i < states.Length; i++)
            {
                int col = i % 4;
                int rowIndex = i / 4;
                Rect r = new Rect(
                    x + col * (colW + gap),
                    card.y + 56f + rowIndex * (h + gap),
                    colW,
                    h
                );

                bool isCurrent = states[i].ToString() == currentName;
                if (DrawActionButton(
                    r,
                    labels[i],
                    isCurrent ? currentColor : UIThemeStyleRender.Accent))
                {
                    SetCollectorState(point, collectorSelected + 1, states[i]);
                }
            }

            // Last row: Tax Return / Lock / Unlock.
            float thirdW = (w - gap * 2f) / 3f;
            float lastY = card.y + 56f + 2f * (h + gap);

            bool taxCurrent = currentName == ExtractionPoint.State.TaxReturn.ToString();
            if (DrawActionButton(
                new Rect(x, lastY, thirdW, h),
                "Tax Return",
                taxCurrent ? currentColor : UIThemeStyleRender.Accent))
            {
                SetCollectorState(point, collectorSelected + 1, ExtractionPoint.State.TaxReturn);
            }

            if (DrawActionButton(
                new Rect(x + thirdW + gap, lastY, thirdW, h),
                "Lock",
                point.isLocked ? CollectorColorBad : UIThemeStyleRender.Accent))
            {
                SetCollectorLock(point, collectorSelected + 1, true);
            }

            if (DrawActionButton(
                new Rect(x + (thirdW + gap) * 2f, lastY, thirdW, h),
                "Unlock",
                UIThemeStyleRender.Accent))
            {
                SetCollectorLock(point, collectorSelected + 1, false);
            }

            DrawRestrictionNote(
                new Rect(x, card.y + 123f, w, 12f),
                "State change: host / solo only (skips the normal flow). Lock / Unlock: this client only."
            );
        }

        private void SetCollectorState(ExtractionPoint point, int number, ExtractionPoint.State state)
        {
            RefreshHostState(true);

            if (!cachedHostOrSolo)
            {
                featureStatus = "Changing collector state is available only in host or solo mode.";
                return;
            }

            try
            {
                if (SemiFunc.IsMultiplayer())
                {
                    PhotonView view = point.GetComponent<PhotonView>();
                    if (view == null)
                    {
                        featureStatus = "Collector #" + number + ": PhotonView not found.";
                        return;
                    }

                    // Same call the game uses internally; MasterOnlyRPC accepts it from the host.
                    view.RPC("StateSetRPC", RpcTarget.All, new object[] { state });
                }
                else
                {
                    point.StateSetRPC(state, default(PhotonMessageInfo));
                }

                collectorListRefreshAt = 0f;
                featureStatus = "Collector #" + number + " -> " + state + ".";
            }
            catch (Exception ex)
            {
                featureStatus = "Collector #" + number + " state: " + (ex.InnerException ?? ex).Message;
            }
        }

        private void SetCollectorLock(ExtractionPoint point, int number, bool locked)
        {
            try
            {
                point.UpdateLock(locked);
                collectorListRefreshAt = 0f;
                featureStatus = "Collector #" + number + (locked ? " locked" : " unlocked") + " (local).";
            }
            catch (Exception ex)
            {
                featureStatus = "Collector #" + number + " lock: " + (ex.InnerException ?? ex).Message;
            }
        }
    }
}