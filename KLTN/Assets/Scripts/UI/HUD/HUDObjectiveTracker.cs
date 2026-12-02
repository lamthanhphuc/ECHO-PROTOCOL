using EchoProtocol.Settings;
using static EchoProtocol.Settings.GameLanguage;
using UnityEngine;
using UnityEngine.UI;
using TMPro;

namespace EchoProtocol.UI.HUD
{
    public class HUDObjectiveTracker : MonoBehaviour
    {
        private static readonly int[] RelayWarningThresholds = { 60, 30, 10 };

        [Header("References")]
        [SerializeField] private MatchFlowController matchFlow;
        [SerializeField] private EnergyCoreObjectiveProgress coreProgress;
        [SerializeField] private PowerPuzzleController powerPuzzle;
        [SerializeField] private SecurityTerminalDownload securityTerminal;
        [SerializeField] private EscapeDoorCountdown escapeDoor;

        [Header("UI Elements (Legacy Text)")]
        [SerializeField] private Text phaseBadgeText;
        [SerializeField] private Text objectiveTitleText;
        [SerializeField] private Text objectiveDetailText;

        [Header("UI Elements (TextMeshPro)")]
        [SerializeField] private TMP_Text phaseBadgeTmp;
        [SerializeField] private TMP_Text objectiveTitleTmp;
        [SerializeField] private TMP_Text objectiveDetailTmp;

        [Header("Visual Feedback")]
        [SerializeField] private Image progressBarFill;
        [SerializeField] private Image headerGlow;
        [SerializeField] private RectTransform containerRect;

        private MatchPhase _lastPhase = (MatchPhase)(-1);
        private int _lastZone2Stage = -1;
        private float _pulseTimer;
        private Image[] _progressSteps;
        private float _lastRelayRemaining = -1f;
        private int _lastRelayWarningThreshold = -1;
        private float _localRelayResetNoticeUntil = -1f;
        private CanvasGroup _visibilityGroup;
        private bool _hideZone1Objective;

        public string PresentationText => (phaseBadgeTmp != null ? phaseBadgeTmp.text : phaseBadgeText != null ? phaseBadgeText.text : "")
            + " · " + (objectiveTitleTmp != null ? objectiveTitleTmp.text : objectiveTitleText != null ? objectiveTitleText.text : "")
            + "\n" + (objectiveDetailTmp != null ? objectiveDetailTmp.text : objectiveDetailText != null ? objectiveDetailText.text : "");

        public void HideZone1Objective()
        {
            _hideZone1Objective = true;
            RefreshVisibility();
        }

        public void BindMatchFlow(
            MatchFlowController flow,
            EnergyCoreObjectiveProgress core,
            PowerPuzzleController puzzle,
            SecurityTerminalDownload terminal,
            EscapeDoorCountdown door)
        {
            matchFlow = flow;
            coreProgress = core;
            powerPuzzle = puzzle;
            securityTerminal = terminal;
            escapeDoor = door;
        }

        private void Awake()
        {
            ResolveComponents();
        }

        private void Start()
        {
            ResolveReferences();
            if (matchFlow != null)
            {
                UpdateUI(matchFlow.Phase);
            }
            else
            {
                UpdateUI(MatchPhase.ExploreCore);
            }
        }

        private void ResolveComponents()
        {
            if (phaseBadgeTmp == null && phaseBadgeText != null) phaseBadgeTmp = phaseBadgeText.GetComponent<TMP_Text>();
            if (objectiveTitleTmp == null && objectiveTitleText != null) objectiveTitleTmp = objectiveTitleText.GetComponent<TMP_Text>();
            if (objectiveDetailTmp == null && objectiveDetailText != null) objectiveDetailTmp = objectiveDetailText.GetComponent<TMP_Text>();
            if (containerRect == null) containerRect = GetComponent<RectTransform>();
            if (_visibilityGroup == null)
            {
                _visibilityGroup = GetComponent<CanvasGroup>();
                if (_visibilityGroup == null) _visibilityGroup = gameObject.AddComponent<CanvasGroup>();
            }
        }

        private void Update()
        {
            if (EchoProtocol.Networking.AlienHuntMission.TryDescribe(out var huntTitle, out var huntDetail, out var huntProgress))
            {
                ResolveComponents();
                RefreshVisibility();
                SetPhaseBadge(Choose("THANH TRỪNG", "PURGE"), "#7EA6A4");
                SetObjective(huntTitle, huntDetail, huntProgress, new Color(.49f, .65f, .64f));
                return;
            }
            if (EchoProtocol.Networking.FloodedMapMission.TryDescribe(out var mapTitle, out var mapDetail, out var mapProgress))
            {
                ResolveComponents();
                RefreshVisibility();
                SetPhaseBadge(Choose("VÙNG NGẬP", "FLOODED GROUNDS"), "#7EA6A4");
                SetObjective(mapTitle, mapDetail, mapProgress, new Color(.49f, .65f, .64f));
                return;
            }
            if (matchFlow == null)
            {
                ResolveReferences();
                if (matchFlow == null)
                {
                    RefreshVisibility();
                    return;
                }
            }

            MatchPhase currentPhase = matchFlow.Phase;
            RefreshVisibility();
            int z2Stage = -1;
            if (EchoProtocol.MatchFlow.Zone2MissionDirector.Instance != null
                && currentPhase != MatchPhase.Zone3FindFrigate
                && currentPhase != MatchPhase.Zone3PushFrigate
                && currentPhase != MatchPhase.FinalHunt
                && currentPhase != MatchPhase.ExitCountdown
                && currentPhase != MatchPhase.Win
                && currentPhase != MatchPhase.Lose)
            {
                z2Stage = (int)EchoProtocol.MatchFlow.Zone2MissionDirector.Instance.CurrentStage;
            }

            if (currentPhase != _lastPhase || z2Stage != _lastZone2Stage)
            {
                _lastPhase = currentPhase;
                _lastZone2Stage = z2Stage;
                _pulseTimer = 0.2f; // Brief fade when the objective changes.
            }

            UpdateUI(currentPhase);
            UpdateRelayWarning();
            ShowRelayResetNotice();
            UpdatePulseAnimation();
        }

        private void RefreshVisibility()
        {
            if (_visibilityGroup == null) return;

            var director = EchoProtocol.MatchFlow.Zone2MissionDirector.Instance;
            bool isZone1 = director != null
                ? director.CurrentStage == EchoProtocol.MatchFlow.Zone2MissionStage.Zone1CoreObjective
                : matchFlow == null || matchFlow.Phase == MatchPhase.ExploreCore;
            bool visible = (EchoProtocol.Networking.AlienHuntMission.Instance != null || ! _hideZone1Objective || !isZone1)
                && !PlayerInteractionControlLock.HasModal;
            _visibilityGroup.alpha = visible ? 1f : 0f;
            _visibilityGroup.blocksRaycasts = visible;
        }

        private void ResolveReferences()
        {
            if (matchFlow == null) matchFlow = FindAnyObjectByType<MatchFlowController>();
            if (coreProgress == null) coreProgress = FindAnyObjectByType<EnergyCoreObjectiveProgress>();
            if (powerPuzzle == null) powerPuzzle = FindAnyObjectByType<PowerPuzzleController>();
            if (securityTerminal == null) securityTerminal = FindAnyObjectByType<SecurityTerminalDownload>();
            if (escapeDoor == null) escapeDoor = FindAnyObjectByType<EscapeDoorCountdown>();
            ResolveComponents();
        }

        // Fusion is the authoritative source for Core progress in multiplayer.
        // Log only when the authoritative value changes, so a failed read can be diagnosed
        // without producing one Console entry per frame.
        private int _coreObjectiveRequiredCount = 4;
        private string _lastCoreProgressLogKey;
        private string _lastCoreProgressFailureKey;

        private static string DescribeFirstPowerObjective(bool hasProgress, int placed, int required)
        {
            var instruction = GameLanguage.Choose(
                "Tìm lõi năng lượng, rồi nạp vào trạm cấp điện.",
                "Find energy cores and load them into the power stations.");
            return hasProgress ? $"{instruction}  {placed}/{required}" : instruction;
        }

        private bool TryGetCoreObjectiveProgress(out int placed, out int required)
        {
            placed = 0;
            required = 4;

            var networkMatch = EchoProtocol.Networking.NetworkMatchState.Instance;
            if (!IsRunningNetworkMatch(networkMatch))
            {
                networkMatch = null;
                var candidates = FindObjectsByType<EchoProtocol.Networking.NetworkMatchState>(FindObjectsInactive.Exclude);
                for (int i = 0; i < candidates.Length; i++)
                {
                    if (!IsRunningNetworkMatch(candidates[i])) continue;
                    networkMatch = candidates[i];
                    break;
                }
            }

            if (IsRunningNetworkMatch(networkMatch))
            {
                if (networkMatch.TryGetObjectiveProgress(out int networkPlaced, out int networkRequired))
                {
                    required = Mathf.Max(1, networkRequired);
                    placed = Mathf.Clamp(networkPlaced, 0, required);
                    _coreObjectiveRequiredCount = required;

                    string logKey = $"{networkMatch.Object.Id}:{placed}/{required}:{networkMatch.CurrentPhase}";
                    if (_lastCoreProgressLogKey != logKey)
                    {
                        Debug.Log($"[HUDObjectiveTracker] HUD_CORE_PROGRESS|source=Fusion|match={networkMatch.Object.Id}|phase={networkMatch.CurrentPhase}|placed={placed}|required={required}");
                        _lastCoreProgressLogKey = logKey;
                    }
                    _lastCoreProgressFailureKey = null;
                    return true;
                }

                // Never fall back to a potentially stale legacy counter during an active
                // network match. That fallback can silently keep showing 0/4 after migration.
                string failureKey = $"{networkMatch.Object.Id}:{networkMatch.ObjectiveSourceId}:{networkMatch.CurrentPhase}";
                if (_lastCoreProgressFailureKey != failureKey)
                {
                    Debug.LogWarning($"[HUDObjectiveTracker] HUD_CORE_PROGRESS_UNAVAILABLE|match={networkMatch.Object.Id}|phase={networkMatch.CurrentPhase}|objectiveSource={networkMatch.ObjectiveSourceId}|reason=TryGetObjectiveProgress returned false");
                    _lastCoreProgressFailureKey = failureKey;
                }
                _coreObjectiveRequiredCount = 4;
                return false;
            }

            // Offline/legacy fallback only when there is no active Fusion match.
            if (coreProgress != null)
            {
                required = Mathf.Max(1, coreProgress.RequiredCoreCount);
                placed = Mathf.Clamp(coreProgress.PlacedCoreCount, 0, required);
                _coreObjectiveRequiredCount = required;
                return true;
            }

            _coreObjectiveRequiredCount = required;
            return false;
        }

        private static bool IsRunningNetworkMatch(EchoProtocol.Networking.NetworkMatchState match)
        {
            return match != null
                && match.Object != null
                && match.Object.IsValid
                && match.Runner != null
                && match.Runner.IsRunning;
        }

        private void UpdateUI(MatchPhase phase)
        {
            if (EchoProtocol.MatchFlow.Zone2MissionDirector.Instance != null
                && phase != MatchPhase.Zone3FindFrigate
                && phase != MatchPhase.Zone3PushFrigate
                && phase != MatchPhase.FinalHunt
                && phase != MatchPhase.ExitCountdown
                && phase != MatchPhase.Win
                && phase != MatchPhase.Lose)
            {
                var z2 = EchoProtocol.MatchFlow.Zone2MissionDirector.Instance;
                switch (z2.CurrentStage)
                {
                    case EchoProtocol.MatchFlow.Zone2MissionStage.Zone1CoreObjective:
                        SetPhaseBadge("ZONE 1", "#00E5FF");
                        bool hasCoreProgress = TryGetCoreObjectiveProgress(out int placed, out int required);
                        string coreProgressText = DescribeFirstPowerObjective(hasCoreProgress, placed, required);
                        SetObjective(
                            "Khôi phục nguồn điện",
                            coreProgressText,
                            hasCoreProgress && required > 0 ? (float)placed / required : 0f,
                            new Color(0f, 0.85f, 1f, 1f));
                        return;

                    case EchoProtocol.MatchFlow.Zone2MissionStage.FindSecurityTerminal:
                        SetPhaseBadge("ZONE 2 // FIND SECURITY TERMINAL", "#00E5FF");
                        SetObjective(
                            "Tìm trạm an ninh",
                            Choose("Qua cửa khóa khí và tìm trạm an ninh.", "Go through the airlock and find the security terminal."),
                            0f,
                            new Color(0f, 0.85f, 1f, 1f));
                        return;

                    case EchoProtocol.MatchFlow.Zone2MissionStage.RepairRelays:
                        SetPhaseBadge("ZONE 2 // Khôi phục hệ thống relay", "#FFB300");
                        int online = z2.CompletedRelayCount;
                        SetObjective(
                            "Khôi phục hệ thống relay",
                            $"Sửa và đồng bộ relay    {online}/4",
                            (float)online / 4f,
                            new Color(1f, 0.7f, 0.1f, 1f));
                        return;

                    case EchoProtocol.MatchFlow.Zone2MissionStage.SecurityHoldReady:
                        SetPhaseBadge("ZONE 2 // SECURITY HOLD READY", "#00E676");
                        SetObjective(
                            "Trở về trạm an ninh",
                            Choose($"Relay 4/4 · Trở về trạm\nĐặt lại sau {RelayTimeText(z2)}", $"Relays 4/4 · Return to the terminal\nReset in {RelayTimeText(z2)}"),
                            1f,
                            new Color(0f, 0.9f, 0.4f, 1f));
                        return;

                    case EchoProtocol.MatchFlow.Zone2MissionStage.SecurityHold:
                        SetPhaseBadge("ZONE 2 // Xác thực bảo mật", "#FF3D00");
                        float secProgress = securityTerminal != null ? securityTerminal.Progress01 : 0f;
                        int secPercent = Mathf.RoundToInt(secProgress * 100f);
                        var matchState = EchoProtocol.Networking.NetworkMatchState.Instance;
                        int holders = matchState != null && matchState.Object != null && matchState.Object.IsValid
                            ? matchState.SecurityHoldParticipantCount : 1;
                        SetObjective(
                            "Xác thực bảo mật",
                            Choose($"Giữ {GameplayInputSettings.GetKeyLabel(GameplayAction.Interact)} · {secPercent}% · {holders}/4 người\nCòn {SecurityHoldEtaText(matchState)} · Đặt lại {RelayTimeText(z2)}", $"Hold {GameplayInputSettings.GetKeyLabel(GameplayAction.Interact)} · {secPercent}% · {holders}/4 players\nTime left {SecurityHoldEtaText(matchState)} · Relay reset in {RelayTimeText(z2)}"),
                            secProgress,
                            new Color(1f, 0.3f, 0.1f, 1f));
                        return;

                    case EchoProtocol.MatchFlow.Zone2MissionStage.AuthorizationCodeGranted:
                    case EchoProtocol.MatchFlow.Zone2MissionStage.UnlockZoneDoors:
                        SetPhaseBadge("ZONE 2 // Mở lối sang khu vực tiếp theo", "#00FF99");
                        SetObjective(
                            "Mở lối sang khu vực tiếp theo",
                            "Nhập mã xác thực tại bảng mở cửa.",
                            1f,
                            new Color(0f, 1f, 0.6f, 1f));
                        return;

                    case EchoProtocol.MatchFlow.Zone2MissionStage.Zone2Completed:
                        SetPhaseBadge("ZONE 2 // FACILITY ACCESS GRANTED", "#00E676");
                        SetObjective(
                            "Đã mở cửa an ninh",
                            "Đi tiếp đến hành lang sơ tán.",
                            1f,
                            new Color(0f, 0.9f, 0.4f, 1f));
                        return;
                }
            }

            switch (phase)
            {
                case MatchPhase.Zone3FindFrigate:
                    SetPhaseBadge("ZONE 3 // EMERGENCY POWER", "#00E5FF");
                    SetObjective("Tìm tàu", "Tìm nguồn dự phòng và chuẩn bị vận chuyển.", 0f,
                        new Color(0f, 0.85f, 1f, 1f));
                    break;

                case MatchPhase.Zone3PushFrigate:
                    bool docked = EchoProtocol.Networking.Zone3MissionDirector.Instance?.IsFrigateAtDestination == true;
                    var convoy = EchoProtocol.Networking.Zone3MissionDirector.Instance?.Convoy;
                    float chargeProgress = EchoProtocol.Networking.Zone3MissionDirector.Instance?.ChargeStation?.Progress01 ?? 0f;
                    SetPhaseBadge(docked ? "ZONE 3 // POWER DOCK" : "ZONE 3 // EMERGENCY POWER", "#00E5FF");
                    if (docked)
                    {
                        SetObjective("Chuyển nguồn điện",
                            Choose($"Cấp điện cho hệ thống sơ tán · {Mathf.RoundToInt(chargeProgress * 100f)}%\nThả tay sẽ làm giảm tiến độ.", $"Power the evacuation system · {Mathf.RoundToInt(chargeProgress * 100f)}%\nReleasing the control reduces progress."),
                            chargeProgress, new Color(0f, 0.85f, 1f, 1f));
                    }
                    else if (EchoProtocol.MatchFlow.Zone3FuelCell.FindCarried(
                        EchoProtocol.Visuals.ObjectiveGlowHighlight.GetLocalPlayerTransform()?.gameObject) != null)
                    {
                        SetObjective("Nạp nhiên liệu cho tàu",
                            "Mang pin nhiên liệu về cổng nạp nhiên liệu.\nGiữ E để nạp khi hết nhiên liệu · G để thả.",
                            convoy != null ? convoy.Fuel01 : 0f, new Color(1f, 0.65f, 0.1f, 1f));
                    }
                    else if (convoy != null && convoy.IsFuelEmpty)
                    {
                        SetObjective("Tìm pin nhiên liệu",
                            "Hết nhiên liệu. Tìm pin nhiên liệu trong khu bảo trì\nrồi mang về cổng nạp nhiên liệu.",
                            0f, new Color(1f, 0.35f, 0.1f, 1f));
                    }
                    else if (convoy != null && convoy.WasFuelRestoredRecently)
                    {
                        SetObjective("Đã nạp nhiên liệu", convoy.FuelDisplay + "\n" + Choose("Tiếp tục hộ tống tàu.", "Continue escorting the ship."),
                            convoy.Fuel01, new Color(0.2f, 1f, 0.5f, 1f));
                    }
                    else if (convoy != null && convoy.IsWaitingForRouteChoice)
                    {
                        SetObjective("Chọn hướng di chuyển",
                            convoy.FuelDisplay + "\n" + Choose("1 Trái · 2 Thẳng · 3 Phải · 4 Lùi", "1 Left · 2 Straight · 3 Right · 4 Back"),
                            0.5f, new Color(0f, 0.85f, 1f, 1f));
                    }
                    else
                    {
                        SetObjective("Hộ tống tàu",
                            (convoy != null ? convoy.FuelDisplay + "\n" : "") + "Đứng gần tàu để tiếp tục di chuyển.",
                            0.35f,
                            new Color(0f, 0.85f, 1f, 1f));
                    }
                    break;

                case MatchPhase.ExploreCore:
                    SetPhaseBadge("PHASE 1 // COLLECT ENERGY CORES", "#00E5FF");
                    bool hasCoreProgress = TryGetCoreObjectiveProgress(out int placed, out int required);
                    string coreProgressText = DescribeFirstPowerObjective(hasCoreProgress, placed, required);
                    SetObjective(
                        "Khôi phục nguồn điện",
                        coreProgressText,
                        hasCoreProgress && required > 0 ? (float)placed / required : 0f,
                        new Color(0f, 0.85f, 1f, 1f));
                    break;

                case MatchPhase.SecurityHold:
                    SetPhaseBadge("PRIMARY OBJECTIVE // Xác thực bảo mật", "#FF3D00");
                    float progress = securityTerminal != null ? securityTerminal.Progress01 : 0f;
                    int percent = Mathf.RoundToInt(progress * 100f);
                    SetObjective(
                        "Xác thực bảo mật",
                        $"Tải dữ liệu tại trạm an ninh · {percent}%",
                        progress,
                        new Color(1f, 0.3f, 0.1f, 1f));
                    break;

                case MatchPhase.PowerPuzzle:
                    SetPhaseBadge("PRIMARY OBJECTIVE // RESTORE MAIN POWER", "#FFB300");
                    SetObjective(
                        "Nhập mã truy cập",
                        Choose("Nhập mã xác thực tại bảng điều khiển nguồn điện.", "Enter the access code at the power control panel."),
                        1f,
                        new Color(1f, 0.7f, 0.1f, 1f));
                    break;

                case MatchPhase.FinalHunt:
                case MatchPhase.ExitCountdown:
                    bool escapePhase = phase == MatchPhase.ExitCountdown;
                    SetPhaseBadge(escapePhase ? "ESCAPE // EXIT ONLINE" : "FINAL HUNT // EMERGENCY POWER ACTIVE", "#FF1744");
                    float secondsRemaining = GetEmergencyPowerRemainingSeconds();
                    bool timerRunning = IsEmergencyPowerTimerRunning();
                    string timeFormatted = FormatTime(secondsRemaining);
                    string statusMsg = timerRunning
                        ? Choose($"Cửa thoát đã mở · Còn {timeFormatted}\nTrở về cửa thoát để sơ tán.", $"Exit open · {timeFormatted} remaining\nReturn to the exit to evacuate.")
                        : "Cửa thoát đã mở. Trở về cửa thoát để sơ tán.";

                    SetObjective(
                        escapePhase ? "Thoát khỏi cơ sở" : "Trở về cửa thoát hiểm",
                        statusMsg,
                        timerRunning ? Mathf.Clamp01(secondsRemaining / GetEmergencyPowerDurationSeconds()) : 1f,
                        new Color(1f, 0.15f, 0.25f, 1f));
                    break;

                case MatchPhase.Win:
                    SetPhaseBadge("MISSION ACCOMPLISHED", "#00E676");
                    SetObjective(
                        "Sơ tán thành công",
                        "Đội đã hoàn thành cuộc sơ tán.",
                        1f,
                        new Color(0f, 0.9f, 0.4f, 1f));
                    break;

                case MatchPhase.Lose:
                    SetPhaseBadge("MISSION FAILED", "#D50000");
                    SetObjective(
                        "Nhiệm vụ thất bại",
                        "Không thể hoàn thành cuộc sơ tán.",
                        0f,
                        new Color(0.8f, 0.1f, 0.1f, 1f));
                    break;
            }
        }

        private void SetPhaseBadge(string badge, string hexColor)
        {
            string label = badge.StartsWith("ZONE 1") ? "ZONE 01"
                : badge.StartsWith("ZONE 2") ? "ZONE 02"
                : badge.StartsWith("ZONE 3") ? "ZONE 03"
                : badge.StartsWith("PHASE 1") ? "ZONE 01"
                : badge.StartsWith("PRIMARY OBJECTIVE") ? "ZONE 02"
                : badge.StartsWith("FINAL HUNT") || badge.StartsWith("ESCAPE") ? "THOÁT HIỂM"
                : badge == "MISSION ACCOMPLISHED" ? "HOÀN THÀNH"
                : badge == "MISSION FAILED" ? "THẤT BẠI" : badge;
            SetText(phaseBadgeTmp, phaseBadgeText, label);
        }

        private static string RelayTimeText(EchoProtocol.MatchFlow.Zone2MissionDirector director)
        {
            return FormatTime(director.RelayRepairRemainingSeconds);
        }

        private string SecurityHoldEtaText(EchoProtocol.Networking.NetworkMatchState matchState)
        {
            if (matchState != null && matchState.Object != null && matchState.Object.IsValid)
                return FormatTime(matchState.SecurityHoldEstimatedRemainingSeconds);
            return securityTerminal != null
                ? FormatTime(securityTerminal.DownloadDurationSeconds * (1f - securityTerminal.Progress01))
                : "--:--";
        }

        private static string FormatTime(float seconds)
        {
            int remaining = Mathf.CeilToInt(Mathf.Max(0f, seconds));
            return $"{remaining / 60:00}:{remaining % 60:00}";
        }

        private float GetEmergencyPowerRemainingSeconds()
        {
            var match = EchoProtocol.Networking.NetworkMatchState.Instance;
            if (match != null && match.Object != null && match.Object.IsValid)
                return match.EscapeRemainingSeconds;
            return escapeDoor != null ? escapeDoor.RemainingSeconds : 45f;
        }

        private bool IsEmergencyPowerTimerRunning()
        {
            var match = EchoProtocol.Networking.NetworkMatchState.Instance;
            if (match != null && match.Object != null && match.Object.IsValid)
                return match.IsEscapeTimerRunning;
            return escapeDoor != null && escapeDoor.IsCountingDown;
        }

        private float GetEmergencyPowerDurationSeconds()
        {
            var match = EchoProtocol.Networking.NetworkMatchState.Instance;
            if (match != null && match.Object != null && match.Object.IsValid)
                return Mathf.Max(1f, match.EscapeDurationSeconds);
            return escapeDoor != null ? escapeDoor.DurationSeconds : 1f;
        }

        private void UpdateRelayWarning()
        {
            var director = EchoProtocol.MatchFlow.Zone2MissionDirector.Instance;
            if (director == null || !director.IsRelayRepairWindowRunning)
            {
                if (_lastRelayRemaining > 0f && director != null && !director.IsSecurityHoldComplete
                    && director.CurrentStage == EchoProtocol.MatchFlow.Zone2MissionStage.RepairRelays)
                {
                    EchoProtocol.Audio.GameAudioRuntime.UI("security_terminal/access_denied");
                    _localRelayResetNoticeUntil = Time.unscaledTime + 6f;
                }
                _lastRelayRemaining = -1f;
                _lastRelayWarningThreshold = -1;
                return;
            }

            float remaining = director.RelayRepairRemainingSeconds;
            foreach (int threshold in RelayWarningThresholds)
            {
                if (_lastRelayRemaining > threshold && remaining <= threshold && _lastRelayWarningThreshold != threshold)
                {
                    EchoProtocol.Audio.GameAudioRuntime.UI("escape_endgame/countdown_tick");
                    _lastRelayWarningThreshold = threshold;
                    break;
                }
            }
            _lastRelayRemaining = remaining;
        }

        private void ShowRelayResetNotice()
        {
            var match = EchoProtocol.Networking.NetworkMatchState.Instance;
            bool networkNotice = match != null && match.Object != null && match.Object.IsValid
                && match.IsRelayRepairResetNoticeActive;
            if (!networkNotice && Time.unscaledTime >= _localRelayResetNoticeUntil) return;
            SetPhaseBadge(Choose("HẾT HẠN XÁC THỰC", "SECURITY HOLD EXPIRED"), "#FF3D00");
            SetText(objectiveDetailTmp, objectiveDetailText,
                Choose("Cả 4 Relay đã bị đặt lại vì xác thực bảo mật quá hạn. Hãy sửa lại các Relay.", "All four relays reset because authentication expired. Repair the relays again."));
        }

        private void SetObjective(string title, string detail, float progress01, Color accentColor)
        {
            SetText(objectiveTitleTmp, objectiveTitleText, title);
            SetText(objectiveDetailTmp, objectiveDetailText, detail);

            if (progressBarFill != null)
            {
                progressBarFill.fillAmount = Mathf.Clamp01(progress01);
                progressBarFill.color = accentColor.r > 0.7f && accentColor.g < 0.5f
                    ? HUDPresentationStyle.Danger : HUDPresentationStyle.Accent;
                UpdateProgressSteps(title, progress01);
            }
        }

        private void UpdateProgressSteps(string title, float progress)
        {
            bool discrete = title == "Khôi phục nguồn điện" || title == "Khôi phục hệ thống relay";
            int count = title == "Khôi phục nguồn điện"
                ? Mathf.Clamp(_coreObjectiveRequiredCount, 1, 12) : 4;
            if (discrete && (_progressSteps == null || _progressSteps.Length != count))
            {
                if (_progressSteps != null)
                    foreach (var step in _progressSteps) if (step != null) Destroy(step.gameObject);
                _progressSteps = new Image[count];
                float width = (392f - (count - 1) * 6f) / count;
                for (int i = 0; i < count; i++)
                {
                    var go = new GameObject("ObjectiveStep", typeof(RectTransform), typeof(Image));
                    go.transform.SetParent(progressBarFill.transform.parent, false);
                    var rect = go.GetComponent<RectTransform>();
                    rect.anchorMin = rect.anchorMax = rect.pivot = Vector2.zero;
                    rect.anchoredPosition = new Vector2(i * (width + 6f), 0f);
                    rect.sizeDelta = new Vector2(width, 3f);
                    var image = go.GetComponent<Image>();
                    image.sprite = HUDTextureUtility.WhitePixel;
                    image.raycastTarget = false;
                    _progressSteps[i] = image;
                }
            }
            progressBarFill.gameObject.SetActive(!discrete);
            var track = progressBarFill.transform.parent.GetComponent<Image>();
            if (track != null) track.color = discrete ? Color.clear : HUDPresentationStyle.Track;
            if (_progressSteps == null) return;
            int completed = Mathf.RoundToInt(Mathf.Clamp01(progress) * count);
            for (int i = 0; i < _progressSteps.Length; i++)
            {
                _progressSteps[i].gameObject.SetActive(discrete);
                _progressSteps[i].color = i < completed ? HUDPresentationStyle.Accent : HUDPresentationStyle.Track;
            }
        }

        private void UpdatePulseAnimation()
        {
            if (containerRect != null) containerRect.localScale = Vector3.one;
            if (_pulseTimer <= 0f) return;
            _pulseTimer = Mathf.Max(0f, _pulseTimer - Time.deltaTime);
            if (_visibilityGroup != null)
                _visibilityGroup.alpha *= Mathf.Lerp(0.65f, 1f, 1f - _pulseTimer / 0.2f);
        }

        private static void SetText(TMP_Text tmp, Text legacy, string content)
        {
            string localized = Translate(content);
            if (tmp != null) tmp.text = localized;
            if (legacy != null) legacy.text = localized;
        }
    }
}
