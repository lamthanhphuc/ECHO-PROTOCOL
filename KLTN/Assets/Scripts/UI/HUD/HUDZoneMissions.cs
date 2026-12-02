using EchoProtocol.MatchFlow;
using EchoProtocol.Networking;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using static EchoProtocol.Settings.GameLanguage;

namespace EchoProtocol.UI.HUD
{
    [DisallowMultipleComponent]
    public sealed class HUDZoneMissions : MonoBehaviour
    {
        private GameObject _panel;
        private Text _body;
        private Text _title;
        private Text _closeHint;
        private GameObject _compactPanel;
        private Text _compactText;
        private EnergyCoreObjectiveProgress _cores;
        private SecurityTerminalDownload _terminal;
        private MatchFlowController _flow;
        private EscapeDoorCountdown _escape;

        private void Awake()
        {
            var canvas = GetComponentInParent<Canvas>();
            if (canvas == null) return;

            _panel = new GameObject("ZoneMissionsPanel", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
            _panel.transform.SetParent(canvas.transform, false);
            var rect = (RectTransform)_panel.transform;
            rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.sizeDelta = new Vector2(610f, 590f);
            _panel.GetComponent<Image>().color = new Color(0.045f, 0.055f, 0.055f, 0.96f);

            var label = new GameObject("MissionsText", typeof(RectTransform), typeof(CanvasRenderer), typeof(Text));
            label.transform.SetParent(_panel.transform, false);
            var labelRect = (RectTransform)label.transform;
            labelRect.anchorMin = Vector2.zero;
            labelRect.anchorMax = Vector2.one;
            labelRect.offsetMin = new Vector2(32f, 24f);
            labelRect.offsetMax = new Vector2(-32f, -76f);
            _body = label.GetComponent<Text>();
            _body.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            _body.fontSize = 18;
            _body.color = HUDPresentationStyle.Ink;
            _body.alignment = TextAnchor.UpperLeft;
            _body.supportRichText = true;
            _body.raycastTarget = false;
            _title = CreateHeader("MissionsTitle", false);
            _closeHint = CreateHeader("MissionsCloseHint", true);
            _panel.SetActive(false);

            _compactPanel = new GameObject("ZoneMissionCompact", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
            _compactPanel.transform.SetParent(canvas.transform, false);
            var compactRect = (RectTransform)_compactPanel.transform;
            compactRect.anchorMin = compactRect.anchorMax = new Vector2(0f, 1f);
            compactRect.pivot = new Vector2(0f, 1f);
            compactRect.anchoredPosition = new Vector2(20f, -20f);
            compactRect.sizeDelta = new Vector2(310f, 76f);
            var compactBackground = _compactPanel.GetComponent<Image>();
            compactBackground.color = new Color(0.025f, 0.045f, 0.06f, 0.82f);
            compactBackground.raycastTarget = false;

            var compactLabel = new GameObject("ProgressText", typeof(RectTransform), typeof(CanvasRenderer), typeof(Text));
            compactLabel.transform.SetParent(_compactPanel.transform, false);
            var compactLabelRect = (RectTransform)compactLabel.transform;
            compactLabelRect.anchorMin = Vector2.zero;
            compactLabelRect.anchorMax = Vector2.one;
            compactLabelRect.offsetMin = new Vector2(12f, 8f);
            compactLabelRect.offsetMax = new Vector2(-12f, -8f);
            _compactText = compactLabel.GetComponent<Text>();
            _compactText.font = _body.font;
            _compactText.fontSize = 14;
            _compactText.alignment = TextAnchor.MiddleLeft;
            _compactText.color = Color.white;
            _compactText.supportRichText = true;
            _compactText.raycastTarget = false;
        }

        private Text CreateHeader(string name, bool rightAligned)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Text));
            go.transform.SetParent(_panel.transform, false);
            var rect = (RectTransform)go.transform;
            rect.anchorMin = rect.anchorMax = new Vector2(rightAligned ? 1f : 0f, 1f);
            rect.pivot = new Vector2(rightAligned ? 1f : 0f, 1f);
            rect.anchoredPosition = new Vector2(rightAligned ? -32f : 32f, -24f);
            rect.sizeDelta = new Vector2(rightAligned ? 180f : 340f, 32f);
            var text = go.GetComponent<Text>();
            text.font = _body.font;
            text.fontSize = rightAligned ? 13 : 22;
            text.fontStyle = rightAligned ? FontStyle.Normal : FontStyle.Bold;
            text.color = rightAligned ? HUDPresentationStyle.Muted : HUDPresentationStyle.Ink;
            text.alignment = rightAligned ? TextAnchor.MiddleRight : TextAnchor.MiddleLeft;
            text.raycastTarget = false;
            return text;
        }

        private void Update()
        {
            if (_panel == null) return;
            RefreshText();
            var match = NetworkMatchState.Instance;
            var presentation = GetComponent<HUDPurgePresentation>();
            bool unavailable = presentation != null && !presentation.CanOpenExpeditionMissions;
            if (unavailable || PlayerInteractionControlLock.HasModal || PlayerInteractionControlLock.IsGameplayInputBlocked())
            {
                _panel.SetActive(false);
                _compactPanel.SetActive(false);
                return;
            }

            // The objective tracker owns the compact overview; J retains the full checklist.
            _compactPanel.SetActive(GetComponentInChildren<HUDObjectiveTracker>(true) == null);

            if (Keyboard.current != null && Keyboard.current.jKey.wasPressedThisFrame)
                _panel.SetActive(!_panel.activeSelf);

        }

        private void RefreshText()
        {
            if (AlienHuntMission.TryDescribe(out var huntTitle, out var huntDetail, out _))
            {
                _title.text = Choose("Nhiệm vụ · Thanh trừng", "Objectives · Purge");
                _closeHint.text = Choose("[J] Đóng", "[J] Close");
                _compactText.text = huntTitle + "\n" + huntDetail;
                _body.text = huntTitle + "\n\n" + huntDetail;
                return;
            }
            if (FloodedMapMission.TryDescribe(out var mapTitle, out var mapDetail, out _))
            {
                _title.text = EchoProtocol.Settings.GameLanguage.Choose("Nhiệm vụ · Vùng ngập", "Objectives · Flooded Grounds");
                _closeHint.text = EchoProtocol.Settings.GameLanguage.Choose("[J] Đóng", "[J] Close");
                _compactText.text = mapTitle + "\n" + mapDetail;
                _body.text = EchoProtocol.Settings.GameLanguage.Choose("1. Tìm và nạp đủ lõi vào hai trạm cấp điện.\n\n"
                    + "2. Kiểm tra terminal, sửa 4 relay và xác thực để nhận mã.\n"
                    + "Nhập mã tại bảng điều khiển đĩa bay.\n\n"
                    + "3. Giữ [E] để nạp điện, sau đó đi gần hộ tống đĩa bay tới bến.\n"
                    + "Tuyến cố định · Không cần tiếp nhiên liệu.\n\n",
                    "1. Find and insert the required cores into both power stations.\n\n"
                    + "2. Inspect the terminal, repair all 4 relays and authenticate to receive the code.\n"
                    + "Enter the code at the saucer control panel.\n\n"
                    + "3. Hold [E] to charge, then stay nearby to escort the saucer to the dock.\n"
                    + "Fixed route · No refueling required.\n\n") + mapTitle + "\n" + mapDetail;
                return;
            }
            _title.text = EchoProtocol.Settings.GameLanguage.Choose("Nhiệm vụ", "Objectives");
            _closeHint.text = EchoProtocol.Settings.GameLanguage.Choose("[J] Đóng", "[J] Close");
            if (_cores == null) _cores = FindAnyObjectByType<EnergyCoreObjectiveProgress>();
            if (_terminal == null) _terminal = FindAnyObjectByType<SecurityTerminalDownload>();
            if (_flow == null) _flow = FindAnyObjectByType<MatchFlowController>();
            if (_escape == null) _escape = FindAnyObjectByType<EscapeDoorCountdown>();

            var match = NetworkMatchState.Instance;
            bool hasNetworkMatch = match != null
                && match.Object != null
                && match.Object.IsValid
                && match.Runner != null
                && match.Runner.IsRunning;

            int placed = 0;
            int required = 4;
            if (hasNetworkMatch
                && match.TryGetObjectiveProgress(out int networkPlaced, out int networkRequired))
            {
                placed = networkPlaced;
                required = Mathf.Max(1, networkRequired);
            }
            else if (_cores != null)
            {
                placed = _cores.PlacedCoreCount;
                required = Mathf.Max(1, _cores.RequiredCoreCount);
            }

            var director = Zone2MissionDirector.Instance;
            var stage = hasNetworkMatch
                ? match.Zone2Stage
                : director != null
                    ? director.CurrentStage
                    : Zone2MissionStage.Zone1CoreObjective;
            int relays = hasNetworkMatch
                ? match.CompletedRelayCount
                : director != null
                    ? director.CompletedRelayCount
                    : 0;
            int security = hasNetworkMatch
                ? Mathf.RoundToInt(match.SecurityHoldProgress01 * 100f)
                : _terminal != null
                    ? Mathf.RoundToInt(_terminal.Progress01 * 100f)
                    : 0;
            bool zone2Available = stage > Zone2MissionStage.Zone1CoreObjective;

            if (!zone2Available)
                _compactText.text = EchoProtocol.Settings.GameLanguage.Choose(
                    $"<color=#7EA6A4><b>Khu vực 01</b></color>  [J] Nhiệm vụ\nTìm lõi năng lượng · {placed}/{required}",
                    $"<color=#7EA6A4><b>Area 01</b></color>  [J] Objectives\nFind energy cores · {placed}/{required}");
            else if (stage == Zone2MissionStage.FindSecurityTerminal)
                _compactText.text = Choose("<color=#7EA6A4><b>Khu vực 02</b></color>  [J] Nhiệm vụ\nTìm trạm an ninh",
                    "<color=#7EA6A4><b>Area 02</b></color>  [J] Objectives\nFind the security terminal");
            else if (stage == Zone2MissionStage.RepairRelays)
                _compactText.text = Choose($"<color=#7EA6A4><b>Khu vực 02</b></color>  [J] Nhiệm vụ\nKhôi phục relay {relays}/4",
                    $"<color=#7EA6A4><b>Area 02</b></color>  [J] Objectives\nRestore relays {relays}/4");
            else if (stage == Zone2MissionStage.SecurityHoldReady || stage == Zone2MissionStage.SecurityHold)
                _compactText.text = Choose($"<color=#7EA6A4><b>Khu vực 02</b></color>  [J] Nhiệm vụ\nXác thực {security}%",
                    $"<color=#7EA6A4><b>Area 02</b></color>  [J] Objectives\nVerify access {security}%");
            else if (stage < Zone2MissionStage.Zone2Completed)
                _compactText.text = Choose("<color=#7EA6A4><b>Khu vực 02</b></color>  [J] Nhiệm vụ\nNhập mã ở bảng mở cửa",
                    "<color=#7EA6A4><b>Area 02</b></color>  [J] Objectives\nEnter the code at an access panel");
            else
                _compactText.text = Choose("<color=#7EA6A4><b>Khu vực 02</b></color>  [J] Nhiệm vụ\nHoàn thành",
                    "<color=#7EA6A4><b>Area 02</b></color>  [J] Objectives\nComplete");

            _body.text = Choose("<color=#7EA6A4><b>Khu vực 01 · Khôi phục nguồn điện</b></color>\n",
                "<color=#7EA6A4><b>Area 01 · Restore power</b></color>\n")
                + Choose($"Tìm và lắp lõi năng lượng vào trạm cấp điện: {placed}/{required}",
                    $"Find and load energy cores into the power stations: {placed}/{required}")
                + (zone2Available ? "  ✓" : "");

            if (!zone2Available) return;

            _body.text += Choose("\n\n<color=#7EA6A4><b>Khu vực 02 · An ninh</b></color>\n",
                    "\n\n<color=#7EA6A4><b>Area 02 · Security</b></color>\n")
                + Choose("Tìm trạm an ninh: ", "Find the security terminal: ") + Done(stage >= Zone2MissionStage.RepairRelays) + "\n"
                + Choose($"Sửa 4 relay: {relays}/4\nXác thực bảo mật: {security}% ",
                    $"Restore 4 relays: {relays}/4\nVerify access: {security}% ") + Done(stage >= Zone2MissionStage.AuthorizationCodeGranted)
                + Choose("\nNhập mã tại bảng mở cửa: ", "\nEnter the code at an access panel: ") + Done(stage >= Zone2MissionStage.Zone2Completed);

            var zone3 = Zone3MissionDirector.Instance;
            MatchPhase phase = _flow != null ? _flow.Phase : MatchPhase.ExploreCore;
            bool escaping = hasNetworkMatch
                ? match.CurrentPhase == NetworkMatchPhase.FinalHunt || match.CurrentPhase == NetworkMatchPhase.Escape
                : phase == MatchPhase.FinalHunt || phase == MatchPhase.ExitCountdown;
            bool won = hasNetworkMatch ? match.Result == NetworkMatchResult.Win : phase == MatchPhase.Win;
            bool zone3Started = escaping || won || (hasNetworkMatch
                ? match.CurrentPhase == NetworkMatchPhase.Zone3FindFrigate || match.CurrentPhase == NetworkMatchPhase.Zone3PushFrigate
                : phase == MatchPhase.Zone3FindFrigate || phase == MatchPhase.Zone3PushFrigate);
            if (!zone3Started && stage < Zone2MissionStage.Zone2Completed) return;
            bool found = escaping || won || (hasNetworkMatch
                ? match.CurrentPhase == NetworkMatchPhase.Zone3PushFrigate
                : phase == MatchPhase.Zone3PushFrigate);
            bool docked = escaping || won || (zone3 != null && zone3.IsFrigateAtDestination);
            float charge = hasNetworkMatch ? match.Zone3ChargeProgress01
                : zone3 != null && zone3.ChargeStation != null ? zone3.ChargeStation.Progress01 : 0f;
            bool transferred = escaping || won || charge >= 0.999f;
            _body.text += Choose("\n\n<color=#7EA6A4><b>Khu vực 03 · Nguồn dự phòng</b></color>\n",
                    "\n\n<color=#7EA6A4><b>Area 03 · Backup power</b></color>\n")
                + Choose("Tìm tàu: ", "Find the ship: ") + Done(found)
                + Choose(" · Đưa tàu về bến: ", " · Escort the ship to the dock: ") + Done(docked)
                + Choose("\nChuyển nguồn điện: ", "\nTransfer power: ")
                + (transferred ? Choose("Hoàn tất", "Complete") : Mathf.RoundToInt(charge * 100f) + "%");
            if (zone3 != null && zone3.Convoy != null && found && !docked)
                _body.text += "\n" + zone3.Convoy.FuelDisplay;
            _body.text += Choose("\n\n<color=#7EA6A4><b>THOÁT HIỂM</b></color>\n", "\n\n<color=#7EA6A4><b>EVACUATION</b></color>\n");
            if (won) _body.text += Choose("Đội đã sơ tán thành công.", "The team evacuated successfully.");
            else if ((hasNetworkMatch && match.IsEnded) || phase == MatchPhase.Lose)
                _body.text += Choose("Nhiệm vụ đã kết thúc.", "The mission has ended.");
            else if (escaping)
            {
                float remaining = hasNetworkMatch ? match.EscapeRemainingSeconds : _escape != null ? _escape.RemainingSeconds : 0f;
                int seconds = Mathf.CeilToInt(remaining);
                _body.text += seconds > 0 ? Choose($"Trở về cửa thoát · Còn {seconds / 60:00}:{seconds % 60:00}",
                    $"Return to the exit · {seconds / 60:00}:{seconds % 60:00} left")
                    : Choose("Trở về cửa thoát để sơ tán.", "Return to the exit to evacuate.");
            }
            else _body.text += Choose("Cấp điện để mở lối sơ tán.", "Restore power to open the evacuation route.");
            if (zone3Started) _compactText.text = escaping ? Choose("THOÁT HIỂM\nTrở về cửa thoát", "EVACUATION\nReturn to the exit")
                : won ? Choose("HOÀN THÀNH\nĐội đã sơ tán", "COMPLETE\nThe team evacuated")
                : Choose("Khu vực 03\n", "Area 03\n") + (docked ? Choose("Chuyển nguồn điện", "Transfer power") : Choose("Hộ tống tàu", "Escort the ship"));
        }

        private static string Done(bool completed) => completed ? "✓" : Choose("Chưa hoàn thành", "Incomplete");

        private void OnDestroy()
        {
            if (_panel != null) Destroy(_panel);
            if (_compactPanel != null) Destroy(_compactPanel);
        }
    }
}
