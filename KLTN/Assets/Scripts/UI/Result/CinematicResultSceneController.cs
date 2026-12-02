using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using EchoProtocol.Audio;
using EchoProtocol.Auth;
using EchoProtocol.Core;
using EchoProtocol.UI.Credits;
using EchoProtocol.Networking;
using EchoProtocol.Networking.Authority;
using static EchoProtocol.Settings.GameLanguage;
using Fusion;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace EchoProtocol.UI.Result
{
    /// <summary>Presentation of the replicated match result. It never computes or submits rewards.</summary>
    [DisallowMultipleComponent]
    public sealed class CinematicResultSceneController : MonoBehaviour
    {
        private static readonly Color VictoryAccent = new(0.43f, 0.65f, 0.57f, 1f);
        private static readonly Color DefeatAccent = new(0.76f, 0.25f, 0.27f, 1f);
        private static readonly Color Muted = new(0.62f, 0.65f, 0.62f, 1f);
        private static readonly Color PrimaryButtonFill = new(0.20f, 0.035f, 0.045f, 0.96f);
        private static readonly Color PrimaryButtonBorder = new(0.77f, 0.13f, 0.16f, 1f);
        private static readonly Color PrimaryButtonText = IndustrialUiStyle.Accent;
        private static readonly Color SecondaryButtonFill = new(0.07f, 0.085f, 0.09f, 0.94f);
        private static readonly Color SecondaryButtonBorder = new(0.48f, 0.49f, 0.47f, 0.9f);
        private static readonly Color SecondaryButtonText = IndustrialUiStyle.Accent;

        [SerializeField] private bool previewDefeatWithoutMatch;

        private ResultSnapshot _snapshot;
        private CanvasGroup _titleGroup;
        private CanvasGroup _statsGroup;
        private CanvasGroup _mediaGroup;
        private CanvasGroup _teamGroup;
        private CanvasGroup _rewardGroup;
        private CanvasGroup _actionsGroup;
        private CanvasGroup _introBlack;
        private CanvasGroup[] _statRows;
        private Button _returnButton;
        private Button _creditsButton;
        private bool _viewingCredits;
        private float _returnButtonWidth;
        private Button _retryButton;
        private Image _recordingDot;
        private Image _glitchBand;
        private Image _defeatFlash;
        private Image _backgroundShade;
        private RectTransform _canvasRect;
        private RectTransform _designRoot;
        private RectTransform _titleRect;
        private RectTransform _subtitleRect;
        private RectTransform _titleRuleRect;
        private Vector2 _lastCanvasSize;
        private AudioSource _ambience;
        private CancellationTokenSource _rewardCancellation;
        private Coroutine _intro;
        private ResultEndingPresentation _ending;
        private bool _introComplete;
        private bool _lastWaitingForHost;
        private bool _lastMigrationPending;
        private bool _navigating;
        private bool _victory;
        private bool _rewardConfirmed;
        public bool CanShowCredits => CreditsRollPlayback.CanPresentAfterResult(
            _snapshot?.Outcome == NetworkMatchResult.Win && !_snapshot.SalvageStoppedByCrew, _rewardConfirmed);
        private float _introStartedAt;
        private Vector2 _titleBasePosition;

        private void Awake()
        {
            _snapshot = ResultSession.Current;
            _titleGroup = Find<CanvasGroup>("TitleGroup");
            _statsGroup = Find<CanvasGroup>("StatsGroup");
            _mediaGroup = Find<CanvasGroup>("MediaGroup");
            _teamGroup = Find<CanvasGroup>("TeamGroup");
            _rewardGroup = Find<CanvasGroup>("RewardGroup");
            _actionsGroup = Find<CanvasGroup>("ActionsGroup");
            _introBlack = Find<CanvasGroup>("IntroBlack");
            _statRows = new CanvasGroup[3];
            for (int i = 0; i < _statRows.Length; i++)
                _statRows[i] = Find<CanvasGroup>($"StatRow{i}");

            _returnButton = Find<Button>("ReturnButton");
            if (_returnButton != null)
            {
                var rect = (RectTransform)_returnButton.transform;
                _returnButtonWidth = rect.sizeDelta.x;
                _creditsButton = Instantiate(_returnButton, rect.parent);
                _creditsButton.name = "CreditsButton";
                var label = _creditsButton.GetComponentInChildren<Text>(true);
                if (label != null)
                {
                    label.name = "CreditsLabel";
                    label.text = Choose("XEM ĐỘI NGŨ SẢN XUẤT", "VIEW CREDITS");
                    label.fontSize = 17;
                }
                _creditsButton.onClick.AddListener(ViewCredits);
                _creditsButton.gameObject.SetActive(false);
            }
            _retryButton = Find<Button>("RetryButton");
            _recordingDot = Find<Image>("RecordingDot");
            _glitchBand = Find<Image>("GlitchBand");
            _defeatFlash = Find<Image>("DefeatFlash");
            _backgroundShade = Find<Image>("BackgroundShade");
            _canvasRect = GetComponent<RectTransform>();
            _designRoot = Find<RectTransform>("DesignRoot");
            _titleRect = Find<RectTransform>("TitleMain");
            _subtitleRect = Find<RectTransform>("TitleSub");
            _titleRuleRect = Find<RectTransform>("AccentTitleRule");
            if (_titleRect != null) _titleBasePosition = _titleRect.anchoredPosition;
            var photoCaption = Find<RectTransform>("PhotoCaption");
            if (photoCaption != null) photoCaption.anchoredPosition += Vector2.up * 12f;

            if (_returnButton != null) _returnButton.onClick.AddListener(ReturnToLobby);
            if (_retryButton != null) _retryButton.onClick.AddListener(RetryOrLeave);
            IndustrialUiStyle.Controls(transform);
        }

        private void Start()
        {
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
            bool victory = _snapshot != null
                ? _snapshot.Outcome == NetworkMatchResult.Win
                : !previewDefeatWithoutMatch;
            _victory = victory;
            SetActive("BackgroundVictory", victory);
            SetActive("BackgroundDefeat", !victory);
            BindReport(victory);
            SetTitleLayout(victory);
            ApplyPalette(victory);
            UpdateResponsiveLayout(force: true);

            GameAudioRuntime.EnsureInitialized();
            if (_canvasRect != null)
                _ending = ResultEndingPresentation.Create(_canvasRect, _snapshot, UiTypographyTheme.BodyLegacy, FinishIntro);
            if (_ending == null) StartReportAmbience();

            _rewardCancellation = new CancellationTokenSource();
            if (_snapshot != null && Guid.TryParse(_snapshot.MatchId, out var matchId))
                _ = PollRewardAsync(matchId, _rewardCancellation.Token);

            if (_snapshot?.IsSalvage == true || _snapshot?.SceneName == LobbyMapCatalog.SalvageScene)
            {
                FinishIntro();
                return;
            }

            _introStartedAt = Time.unscaledTime;
            _intro = StartCoroutine(Reveal());
        }

        private void Update()
        {
            UpdateResponsiveLayout();
            if (_recordingDot != null)
                _recordingDot.color = new Color(0.78f, 0.15f, 0.18f,
                    0.55f + 0.45f * Mathf.Sin(Time.unscaledTime * 2.8f));
            if (_backgroundShade != null)
                _backgroundShade.color = new Color(0.025f, 0.028f, 0.028f,
                    0.55f + Mathf.PerlinNoise(Time.unscaledTime * 0.65f, 0.37f) * 0.025f);

            if (_introComplete)
            {
                if (!_navigating && !_viewingCredits && (_lastWaitingForHost != WaitingForHost
                        || _lastMigrationPending != NetworkBootstrap.IsHostMigrationReconciliationPending))
                    SetActionsEnabled(true);
                return;
            }
            if (_ending == null && (Keyboard.current != null && Keyboard.current.anyKey.wasPressedThisFrame
                || Mouse.current != null && Mouse.current.leftButton.wasPressedThisFrame))
                FinishIntro();
        }

        private void StartReportAmbience()
        {
            _ambience = GameAudioRuntime.CreateSource(gameObject, false);
            GameAudioRuntime.Loop(_ambience, _victory
                ? "map_ambience/fluorescent_buzz_loop"
                : "horror_ambience/tension_drone_loop", .18f);
        }

        private void OnDestroy()
        {
            if (_returnButton != null) _returnButton.onClick.RemoveListener(ReturnToLobby);
            if (_retryButton != null) _retryButton.onClick.RemoveListener(RetryOrLeave);
            _rewardCancellation?.Cancel();
            _rewardCancellation?.Dispose();
            if (_ambience != null) _ambience.Stop();
        }

        private T Find<T>(string objectName) where T : Component
        {
            foreach (var component in GetComponentsInChildren<T>(true))
                if (component.gameObject.name == objectName) return component;
            return null;
        }

        private void SetActive(string objectName, bool active)
        {
            foreach (var child in GetComponentsInChildren<Transform>(true))
                if (child.name == objectName) { child.gameObject.SetActive(active); return; }
        }

        private void SetText(string objectName, string value)
        {
            var label = Find<Text>(objectName);
            if (label != null) label.text = value;
        }

        private void BindReport(bool victory)
        {
            var now = DateTime.Now;
            bool salvage = _snapshot?.IsSalvage == true;
            SetText("TimeStamp", now.ToString("HH:mm:ss"));
            SetText("DateStamp", now.ToString("dd MMM yyyy").ToUpperInvariant());
            SetText("StatsHeading", Choose("THỐNG KÊ NHIỆM VỤ", "MISSION STATISTICS"));
            SetText("StatLabel0", salvage ? Choose("SỐ NGÀY ĐÃ VƯỢT QUA", "DAYS COMPLETED")
                : Choose("THỜI GIAN SINH TỒN", "SURVIVAL TIME"));
            SetText("StatLabel1", Choose("TIẾN ĐỘ MỤC TIÊU", "OBJECTIVES COMPLETED"));
            SetText("StatLabel2", Choose("THÀNH VIÊN SỐNG SÓT", "TEAM SURVIVORS"));
            SetText("TeamHeading", Choose("BÁO CÁO ĐỘI", "TEAM REPORT"));
            SetText("TeamSubheading", Choose("TÌNH TRẠNG THÀNH VIÊN", "TEAM STATUS"));
            SetText("TeamEmpty", Choose("CHƯA CÓ DỮ LIỆU THÀNH VIÊN", "NO PERSONNEL RECORDS AVAILABLE"));
            SetText("RewardHeading", Choose("PHẦN THƯỞNG", "REWARDS"));
            SetText("ActionHeading", Choose("TIẾP THEO", "WHAT'S NEXT"));
            SetText("TitleMain", victory
                ? Choose("HOÀN TẤT NHIỆM VỤ", "MISSION COMPLETE")
                : Choose("NHIỆM VỤ THẤT BẠI", "MISSION FAILED"));
            SetText("TitleSub", _snapshot != null && LobbyMapCatalog.IsGameplayScene(_snapshot.SceneName)
                ? ResultEndingPresentation.EndingCaption(_snapshot)
                : Choose("Báo cáo nhiệm vụ", "Mission debrief"));
            SetText("PhotoCaption", Choose("BÁO CÁO HIỆN TRƯỜNG", "FIELD REPORT"));
            if (salvage)
            {
                SetText("TitleMain", _snapshot.SalvageStoppedByCrew
                    ? Choose("ĐÃ DỪNG CHUYẾN", "RUN ENDED")
                    : Choose("CHUYẾN THẤT BẠI", "RUN FAILED"));
                SetText("TitleSub", EchoProtocol.Settings.GameLanguage.Choose(
                    $"Ngày {_snapshot.SalvageLevel} • Đã bán $ {_snapshot.SalvageTotalSold:N0}",
                    $"Day {_snapshot.SalvageLevel} • Total sales $ {_snapshot.SalvageTotalSold:N0}"));
                SetText("PhotoCaption", EchoProtocol.Settings.GameLanguage.Choose("KẾT QUẢ THU HỒI", "SALVAGE RESULTS"));
            }

            bool hasResult = _snapshot != null;
            SetText("StatValue0", salvage ? _snapshot.SalvageCompletedDays.ToString("N0")
                : hasResult && _snapshot.DurationSeconds >= 0f
                ? FormatDuration(_snapshot.DurationSeconds) : "--:--");
            SetText("StatValue1", hasResult && _snapshot.ObjectiveCompletion >= 0f
                ? $"{Mathf.RoundToInt(_snapshot.ObjectiveCompletion * 100f)}%" : "—");
            SetText("StatValue2", hasResult && _snapshot.Survivors >= 0 && _snapshot.TeamSize > 0
                ? $"{_snapshot.Survivors} / {_snapshot.TeamSize}" : "—");

            int count = hasResult ? Mathf.Min(4, _snapshot.Players.Count) : 0;
            SetActive("TeamEmpty", count == 0);
            for (int i = 0; i < 4; i++)
            {
                SetActive($"TeamRow{i}", i < count);
                if (i >= count) continue;
                var player = _snapshot.Players[i];
                var name = Find<Text>($"TeamName{i}");
                if (name != null)
                {
                    name.supportRichText = false;
                    name.text = string.IsNullOrWhiteSpace(player.Name)
                        || player.Name == "UNKNOWN OPERATOR" ? Choose("Không rõ", "Unknown operator") : player.Name;
                    name.horizontalOverflow = HorizontalWrapMode.Wrap;
                    name.verticalOverflow = VerticalWrapMode.Truncate;
                    name.resizeTextForBestFit = true;
                    name.resizeTextMinSize = 12;
                    name.resizeTextMaxSize = 20;
                }
                SetText($"TeamStatus{i}", player.Status switch
                {
                    "SURVIVED" => Choose("SỐNG SÓT", "SURVIVED"),
                    "DECEASED" => Choose("ĐÃ CHẾT", "DECEASED"),
                    "DISCONNECTED" => Choose("MẤT KẾT NỐI", "DISCONNECTED"),
                    "MISSING" => Choose("MẤT TÍCH", "MISSING"),
                    _ => Choose("CHƯA RÕ", "UNKNOWN")
                });
                SetText($"TeamMeta{i}", player.DownedCount >= 0 && player.ReviveCount >= 0
                    ? Choose($"GỤC {player.DownedCount} / CỨU {player.ReviveCount}",
                        $"DOWN {player.DownedCount} / RESCUES {player.ReviveCount}") : "—");
                var status = Find<Text>($"TeamStatus{i}");
                if (status != null) status.color = player.Status == "SURVIVED"
                    ? new Color(0.47f, 0.82f, 0.69f)
                    : player.Status == "DECEASED" ? DefeatAccent : Muted;
            }

            SetText("RewardXp", "-- XP");
            SetText("RewardCredits", Choose("-- TÍN DỤNG", "-- CREDITS"));
            SetText("RewardStatus", hasResult ? Choose("Đang cập nhật thưởng…", "Updating rewards…")
                : Choose("Chưa có kết quả trận", "No match result"));
            var runner = NetworkBootstrap.Instance?.Runner;
            bool inRoom = runner != null && runner.IsRunning;
            bool host = inRoom && runner.IsSceneAuthority && runner.IsServer;
            SetText("RetryLabel", host ? Choose("CHƠI LẠI NHIỆM VỤ", "RETRY MISSION")
                : Choose("VỀ MENU CHÍNH", "MAIN MENU"));
            SetText("ReturnLabel", Choose("VỀ PHÒNG CHỜ", "RETURN TO LOBBY"));
        }

        private void SetTitleLayout(bool victory)
        {
            var title = _titleRect != null ? _titleRect.GetComponent<Text>() : null;
            var subtitle = _subtitleRect != null ? _subtitleRect.GetComponent<Text>() : null;
            if (title != null)
            {
                title.resizeTextForBestFit = true;
                title.resizeTextMinSize = 32;
                title.resizeTextMaxSize = victory ? 92 : 58;
            }
            if (subtitle != null)
            {
                subtitle.resizeTextForBestFit = true;
                subtitle.resizeTextMinSize = 18;
                subtitle.resizeTextMaxSize = victory ? 34 : 26;
            }

            if (_titleRect != null)
            {
                _titleRect.anchoredPosition = new Vector2(_titleRect.anchoredPosition.x,
                    victory ? -140f : -102f);
                _titleRect.sizeDelta = new Vector2(_titleRect.sizeDelta.x,
                    victory ? 125f : 178f);
                _titleBasePosition = _titleRect.anchoredPosition;
            }
            if (_subtitleRect != null)
            {
                _subtitleRect.anchoredPosition = new Vector2(_subtitleRect.anchoredPosition.x,
                    victory ? -260f : -282f);
                _subtitleRect.sizeDelta = new Vector2(_subtitleRect.sizeDelta.x,
                    victory ? 50f : 38f);
            }
            if (_titleRuleRect != null)
                _titleRuleRect.anchoredPosition = new Vector2(_titleRuleRect.anchoredPosition.x,
                    victory ? -309f : -324f);
        }

        private void UpdateResponsiveLayout(bool force = false)
        {
            if (_canvasRect == null) return;
            var canvasSize = _canvasRect.rect.size;
            if (!force && canvasSize == _lastCanvasSize) return;
            _lastCanvasSize = canvasSize;
            float scale = Mathf.Min(canvasSize.x / 1920f, canvasSize.y / 1080f);
            if (float.IsNaN(scale) || float.IsInfinity(scale) || scale <= 0f) return;
            if (_designRoot != null) _designRoot.localScale = Vector3.one * scale;
        }

        private static string FormatDuration(float seconds)
        {
            int total = Mathf.Max(0, Mathf.RoundToInt(seconds));
            return total >= 3600
                ? $"{total / 3600:00}:{total / 60 % 60:00}:{total % 60:00}"
                : $"{total / 60:00}:{total % 60:00}";
        }

        private void ApplyPalette(bool victory)
        {
            Color accent = victory ? VictoryAccent : DefeatAccent;
            foreach (var image in GetComponentsInChildren<Image>(true))
                if (image.name.StartsWith("Accent", StringComparison.Ordinal)) image.color = accent;
            var runner = NetworkBootstrap.Instance?.Runner;
            bool canRetry = runner != null && runner.IsRunning && runner.IsServer && runner.IsSceneAuthority;
            bool retryIsPrimary = !victory && canRetry;
            StyleActionButton("RetryButton", "RetryLabel", retryIsPrimary, true);
            StyleActionButton("ReturnButton", "ReturnLabel", !retryIsPrimary, true);
            var photo = Find<Image>("SurveillancePhoto");
            if (photo != null) photo.color = victory
                ? new Color(0.70f, 0.84f, 0.81f, 1f)
                : new Color(0.90f, 0.50f, 0.50f, 1f);
        }

        private void StyleActionButton(string buttonName, string labelName, bool primary, bool enabled)
        {
            var fill = Find<Image>(buttonName);
            if (fill != null) fill.color = primary ? PrimaryButtonFill : SecondaryButtonFill;

            Color borderColor = !enabled ? new Color(0.28f, 0.29f, 0.28f, 0.7f)
                : primary ? PrimaryButtonBorder : SecondaryButtonBorder;
            foreach (string side in new[] { "Top", "Bottom", "Left", "Right" })
            {
                var border = Find<Image>($"{buttonName}Border{side}");
                if (border != null) border.color = borderColor;
            }

            var label = Find<Text>(labelName);
            if (label != null) label.color = !enabled ? Muted
                : primary ? PrimaryButtonText : SecondaryButtonText;

            var button = Find<Button>(buttonName);
            if (button == null) return;
            IndustrialUiStyle.Button(button, primary);
        }

        private IEnumerator Reveal()
        {
            SetAlpha(_titleGroup, 0f);
            SetAlpha(_statsGroup, 0f);
            SetAlpha(_mediaGroup, 0f);
            SetAlpha(_teamGroup, 0f);
            SetAlpha(_rewardGroup, 0f);
            SetAlpha(_actionsGroup, 0f);
            SetAlpha(_introBlack, 1f);
            foreach (var row in _statRows) SetAlpha(row, 0f);
            SetActionsEnabled(false);

            if (_ending != null)
            {
                SetAlpha(_introBlack, 0f);
                while (!_introComplete)
                {
                    if (_ending.Present()) { FinishIntro(); yield break; }
                    if (!_introComplete) yield return null;
                }
                yield break;
            }

            while (!_introComplete)
            {
                float t = Time.unscaledTime - _introStartedAt;
                SetAlpha(_introBlack, 1f - Ease(t, 0.15f, 1.0f));
                if (_defeatFlash != null)
                {
                    float flash = _victory ? 0f : Mathf.Min(
                        Ease(t, 0.32f, 0.45f), 1f - Ease(t, 0.68f, 1.08f)) * 0.22f;
                    _defeatFlash.color = new Color(0.69f, 0.07f, 0.09f, flash);
                }
                SetAlpha(_titleGroup, Ease(t, 2.5f, 4.0f));
                SetAlpha(_mediaGroup, Ease(t, 2.9f, 4.1f));
                SetAlpha(_statsGroup, Ease(t, 4.0f, 4.45f));
                for (int i = 0; i < _statRows.Length; i++)
                    SetAlpha(_statRows[i], Ease(t, 4.1f + i * 0.25f, 4.55f + i * 0.25f));
                SetAlpha(_teamGroup, Ease(t, 5.5f, 6.4f));
                SetAlpha(_rewardGroup, Ease(t, 5.7f, 6.5f));
                SetAlpha(_actionsGroup, Ease(t, 6.7f, 7.0f));
                if (_glitchBand != null)
                    _glitchBand.color = new Color(0.55f, 0.66f, 0.64f,
                        t >= 1.0f && t < 4.1f
                            ? 0.035f + 0.05f * Mathf.Abs(Mathf.Sin(t * 17f)) : 0f);
                if (_titleRect != null)
                    _titleRect.anchoredPosition = _titleBasePosition
                        + new Vector2(t > 2.5f && t < 4.0f ? Mathf.Sin(t * 31f) * 1.7f : 0f, 0f);
                if (t >= 7.0f) { FinishIntro(); yield break; }
                yield return null;
            }
        }

        private static float Ease(float t, float start, float end)
        {
            float x = Mathf.InverseLerp(start, end, t);
            return x * x * (3f - 2f * x);
        }

        private static void SetAlpha(CanvasGroup group, float alpha)
        {
            if (group != null) group.alpha = alpha;
        }

        public void FinishIntro()
        {
            if (_introComplete) return;
            _introComplete = true;
            if (_intro != null) StopCoroutine(_intro);
            if (_ending != null)
            {
                _ending.Stop();
                _ending = null;
                StartReportAmbience();
            }
            SetAlpha(_introBlack, 0f);
            if (_defeatFlash != null) _defeatFlash.color = Color.clear;
            SetAlpha(_titleGroup, 1f);
            SetAlpha(_statsGroup, 1f);
            SetAlpha(_mediaGroup, 1f);
            SetAlpha(_teamGroup, 1f);
            SetAlpha(_rewardGroup, 1f);
            SetAlpha(_actionsGroup, 1f);
            foreach (var row in _statRows) SetAlpha(row, 1f);
            if (_glitchBand != null) _glitchBand.color = Color.clear;
            if (_titleRect != null) _titleRect.anchoredPosition = _titleBasePosition;
            SetActionsEnabled(true);
        }

        private bool WaitingForHost
        {
            get
            {
                var runner = NetworkBootstrap.Instance?.Runner;
                return runner != null && runner.IsRunning && (!runner.IsServer || !runner.IsSceneAuthority);
            }
        }

        private void SetActionsEnabled(bool enabled)
        {
            bool waiting = WaitingForHost;
            _lastWaitingForHost = waiting;
            _lastMigrationPending = NetworkBootstrap.IsHostMigrationReconciliationPending;
            if (enabled && _lastMigrationPending)
                SetText("ActionStatus", Choose("Đang chuyển quyền chủ phòng…", "Transferring host authority…"));
            else if (enabled)
                SetText("ActionStatus", waiting
                    ? Choose("Đợi chủ phòng đưa cả đội về sảnh.", "Waiting for the host to return the team to the lobby.")
                    : string.Empty);
            enabled &= !_lastMigrationPending;
            if (_returnButton != null) _returnButton.interactable = enabled && !waiting;
            RefreshCreditsButton(enabled);
            if (_retryButton != null)
            {
                var runner = NetworkBootstrap.Instance?.Runner;
                bool canRetry = runner != null && runner.IsRunning && runner.IsServer && runner.IsSceneAuthority;
                SetText("RetryLabel", canRetry ? Choose("CHƠI LẠI NHIỆM VỤ", "RETRY MISSION")
                    : Choose("VỀ MENU CHÍNH", "MAIN MENU"));
                _retryButton.interactable = enabled;
            }
        }

        private void RefreshCreditsButton(bool enabled)
        {
            if (_creditsButton == null) return;
            bool visible = CanShowCredits;
            _creditsButton.gameObject.SetActive(visible);
            _creditsButton.interactable = enabled && visible && !_viewingCredits;
            var returnRect = (RectTransform)_returnButton.transform;
            var creditsRect = (RectTransform)_creditsButton.transform;
            float width = (_returnButtonWidth - 12f) * .5f;
            returnRect.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, visible ? width : _returnButtonWidth);
            creditsRect.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, width);
            creditsRect.anchoredPosition = returnRect.anchoredPosition + Vector2.right * (width + 12f);
            var returnLabel = _returnButton.GetComponentInChildren<Text>(true);
            var creditsLabel = _creditsButton.GetComponentInChildren<Text>(true);
            if (returnLabel != null)
                returnLabel.rectTransform.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, returnRect.rect.width - 16f);
            if (creditsLabel != null)
                creditsLabel.rectTransform.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, width - 16f);
        }

        private async void ViewCredits()
        {
            if (!CanShowCredits || !_introComplete || _navigating || _viewingCredits) return;
            _viewingCredits = true;
            SetActionsEnabled(false);
            try { await CreditsFlow.PlayFromResultAsync(); }
            finally
            {
                if (this != null)
                {
                    _viewingCredits = false;
                    SetActionsEnabled(!_navigating);
                }
            }
        }

        private async Task PollRewardAsync(Guid matchId, CancellationToken token)
        {
            string resultId = matchId.ToString("D");
            while (!token.IsCancellationRequested)
            {
                var authority = MatchAuthorityRuntime.Instance;
                if (authority != null && authority.IsResultPermanentlyRejected(resultId))
                {
                    SetText("RewardStatus", Choose("Máy chủ chưa xác nhận kết quả. Chưa có thưởng cho trận này.",
                        "The server did not confirm the result. No rewards were granted for this match."));
                    return;
                }
                var reward = await ResultRewardBridge.LoadAsync(matchId, token);
                if (token.IsCancellationRequested) return;
                if (reward.HasConfirmedReward && reward.MatchId == matchId)
                {
                    _rewardConfirmed = true;
                    RefreshCreditsButton(_introComplete && !_navigating);
                    SetText("RewardXp", $"+{reward.ExperienceAwarded.Value:N0} XP");
                    SetText("RewardCredits", Choose($"+{reward.CreditsAwarded.Value:N0} TÍN DỤNG",
                        $"+{reward.CreditsAwarded.Value:N0} CREDITS"));
                    var levelNotice = Find<Text>("RewardStatus");
                    if (levelNotice != null && !string.IsNullOrEmpty(reward.LevelNotification))
                    {
                        levelNotice.rectTransform.anchoredPosition = new Vector2(868, -971);
                        levelNotice.rectTransform.sizeDelta = new Vector2(500, 64);
                        levelNotice.horizontalOverflow = HorizontalWrapMode.Wrap;
                        levelNotice.verticalOverflow = VerticalWrapMode.Truncate;
                        levelNotice.alignment = TextAnchor.UpperCenter;
                        levelNotice.supportRichText = false;
                        levelNotice.fontSize = 17;
                        levelNotice.font = EchoProtocol.UI.UiTypographyTheme.BodyLegacy;
                        levelNotice.color = new Color(.79f, .76f, .58f);
                    }
                    SetText("RewardStatus", reward.LevelNotification);
                    return;
                }
                SetText("RewardStatus", reward.Status switch
                {
                    ResultRewardStatus.Pending or ResultRewardStatus.NotFound =>
                        Choose("Đang chờ xác nhận thưởng…", "Waiting for reward confirmation…"),
                    ResultRewardStatus.Unauthenticated => Choose("Đăng nhập để xem thưởng", "Sign in to view rewards"),
                    ResultRewardStatus.Unavailable when !string.IsNullOrEmpty(authority?.GetResultSaveStatus(resultId)) =>
                        authority.GetResultSaveStatus(resultId),
                    _ => Choose("Chưa tải được phần thưởng", "Rewards unavailable")
                });
                if (reward.Status == ResultRewardStatus.Unauthenticated
                    || reward.Status == ResultRewardStatus.InvalidMatchId) return;
                try { await Task.Delay(TimeSpan.FromSeconds(3), token); }
                catch (OperationCanceledException) { return; }
            }
        }

        private void ReturnToLobby() => NavigateToLobby(false);

        private async void RetryOrLeave()
        {
            if (_navigating || !_introComplete || _viewingCredits) return;
            var bootstrap = NetworkBootstrap.Instance;
            var runner = bootstrap?.Runner;
            if (runner != null && runner.IsRunning && runner.IsServer && runner.IsSceneAuthority)
            {
                NavigateToLobby(true);
                return;
            }

            _navigating = true;
            SetActionsEnabled(false);
            SetText("ActionStatus", Choose("Đang về menu chính…", "Returning to the main menu…"));
            try
            {
                if (bootstrap != null) await bootstrap.LeaveToMainMenuAsync();
                else
                {
                    ResultSession.Clear();
                    GameUIFeedback.LoadScene(GameConstants.SceneMainMenu, LoadSceneMode.Single);
                }
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);
                if (this == null) return;
                _navigating = false;
                SetActionsEnabled(true);
                SetText("ActionStatus", Choose("Chưa thể rời phòng. Hãy thử lại.", "Could not leave the room. Try again."));
            }
        }

        private async void NavigateToLobby(bool retry)
        {
            if (_navigating || !_introComplete || _viewingCredits || WaitingForHost) return;
            var bootstrap = NetworkBootstrap.Instance;
            NetworkRunner runner = bootstrap?.Runner;
            bool inRoom = runner != null && runner.IsRunning;
            bool host = inRoom && runner.IsServer && runner.IsSceneAuthority;
            if (retry && !host) return;
            _navigating = true;
            SetActionsEnabled(false);
            if (retry) SetText("ActionStatus", Choose("Đang chuẩn bị chơi lại nhiệm vụ…", "Preparing the rematch…"));
            else SetText("ActionStatus", host ? Choose("Đang đưa đội về phòng chờ…", "Returning the team to the lobby…")
                : Choose("Đang mở phòng chờ…", "Opening lobby…"));

            try
            {
                await NavigateSessionToLobbyAsync(retry);
            }
            catch (OperationCanceledException) when (this == null || !Application.isPlaying) { }
            catch (Exception exception)
            {
                if (retry && !NetworkBootstrap.IsHostMigrationReconciliationPending)
                    ResultRetryCoordinator.Cancel(runner);
                Debug.LogError($"[Result] Lobby navigation failed: {exception.Message}");
                if (this == null) return;
                _navigating = false;
                SetActionsEnabled(true);
                SetText("ActionStatus", retry
                    ? Choose("Chưa thể chơi lại. Hãy thử lại hoặc về phòng chờ.", "Could not start the rematch. Try again or return to the lobby.")
                    : Choose("Chưa thể về phòng chờ. Hãy thử lại.", "Could not return to the lobby. Try again."));
            }
        }

        // Shared by the existing Result buttons and the local credits handoff. Resolve the current
        // runner AFTER viewing: a host may already have returned the shared session to Lobby.
        internal static async Task NavigateSessionToLobbyAsync(bool retry)
        {
            var bootstrap = NetworkBootstrap.Instance;
            var runner = bootstrap?.Runner;
            bool inRoom = runner != null && runner.IsRunning;
            bool host = inRoom && runner.IsServer && runner.IsSceneAuthority;
            if (!retry && SceneManager.GetActiveScene().name == GameConstants.SceneLobby)
            {
                ResultSession.Clear();
                return;
            }
            if (!host && (retry || inRoom)) return;
            if (host)
            {
                if (retry) ResultRetryCoordinator.Request(runner);
                await GameUIFeedback.LoadNetworkSceneAsync(runner, NetworkBootstrap.LobbySceneName);
            }
            else
            {
                ResultSession.Clear();
                if (bootstrap != null && AuthSession.IsAuthenticated)
                    GameUIFeedback.LoadScene(GameConstants.SceneLobby, LoadSceneMode.Single);
                else
                {
                    BootstrapSceneFlowController.RequestLobbyAfterAuthentication();
                    GameUIFeedback.LoadScene(GameConstants.SceneBootstrap, LoadSceneMode.Single);
                }
            }
        }
    }

    /// <summary>Starts another match for the retained team once its new lobby is ready.</summary>
    internal sealed class ResultRetryCoordinator : MonoBehaviour
    {
        private static ResultRetryCoordinator _instance;
        private NetworkRunner _runner;
        private HashSet<PlayerRef> _previousCrew;
        private int _mode, _map;
        private float _nextAttemptAt;
        private float _deadline;
        private bool _enteredLobby;

        internal static void Request(NetworkRunner runner)
        {
            SetRematchRequest(runner, true);
            Begin(runner);
        }

        private static void Begin(NetworkRunner runner)
        {
            if (_instance != null && _instance._runner == runner) return;
            var root = new GameObject("Result Retry Coordinator");
            DontDestroyOnLoad(root);
            _instance = root.AddComponent<ResultRetryCoordinator>();
            _instance._runner = runner;
            _instance._previousCrew = new HashSet<PlayerRef>(runner.ActivePlayers);
            _instance._mode = LobbyMapCatalog.RoomGameMode(runner);
            _instance._map = LobbyMapCatalog.Selected(runner);
            _instance._deadline = Time.unscaledTime + 90f;
        }

        internal static bool HasRequest(NetworkRunner runner)
        {
            if (runner == null || !runner.IsRunning) return false;
            foreach (var actor in runner.ActivePlayers)
                if (runner.TryGetPlayerObject(actor, out var player) && player != null && player.IsValid
                    && player.TryGetComponent<LobbyPlayerState>(out var state) && state.RematchRequested)
                    return true;
            return false;
        }

        private static void SetRematchRequest(NetworkRunner runner, bool requested)
        {
            if (runner == null || !runner.IsRunning || !runner.IsServer) return;
            foreach (var actor in runner.ActivePlayers)
                if (runner.TryGetPlayerObject(actor, out var player) && player != null && player.IsValid
                    && player.TryGetComponent<LobbyPlayerState>(out var state))
                    state.RematchRequested = requested;
        }

        internal static void ClearRequest(NetworkRunner runner) => SetRematchRequest(runner, false);

        internal static void Cancel(NetworkRunner runner)
        {
            ClearRequest(runner);
            if (_instance != null && _instance._runner == runner) Destroy(_instance.gameObject);
        }

        internal static async Task ResumeAfterHostMigrationAsync(NetworkRunner runner, bool observedRequest)
        {
            if (runner == null || !runner.IsRunning || !runner.IsServer || (!observedRequest && !HasRequest(runner))) return;
            string scene = SceneManager.GetActiveScene().name;
            if (scene != GameConstants.SceneResult && scene != NetworkBootstrap.LobbySceneName) return;
            Request(runner);
            try
            {
                if (scene == GameConstants.SceneResult)
                    await CinematicResultSceneController.NavigateSessionToLobbyAsync(retry: false);
            }
            catch (Exception exception)
            {
                if (!NetworkBootstrap.IsHostMigrationReconciliationPending) Cancel(runner);
                Debug.LogWarning($"[Result] Could not resume the rematch: {exception.Message}");
            }
        }

        private void Update()
        {
            var bootstrap = NetworkBootstrap.Instance;
            var runner = bootstrap?.Runner;
            if (runner == null || runner != _runner || !runner.IsRunning || !runner.IsServer)
            {
                Destroy(gameObject);
                return;
            }
            if (SceneManager.GetActiveScene().name != NetworkBootstrap.LobbySceneName)
            {
                if (_enteredLobby || Time.unscaledTime >= _deadline) Destroy(gameObject);
                return;
            }
            if (!_enteredLobby)
            {
                _enteredLobby = true;
                GameUIFeedback.Instance?.Toast(Choose("Đang chuẩn bị trận chơi lại…", "Preparing the rematch…"));
            }
            if (Time.unscaledTime >= _deadline
                || LobbyMapCatalog.RoomGameMode(runner) != _mode || LobbyMapCatalog.Selected(runner) != _map
                || !_previousCrew.IsSupersetOf(runner.ActivePlayers))
            {
                GameUIFeedback.Instance?.Toast(Choose("Hãy bắt đầu trận mới từ phòng chờ.",
                    "Start the next match from the lobby."));
                Cancel(runner);
                return;
            }
            if (bootstrap.State != NetworkSessionState.InLobby || runner.IsSceneManagerBusy) return;
            if (Time.unscaledTime < _nextAttemptAt) return;
            _nextAttemptAt = Time.unscaledTime + 1f;
            var lobby = FindAnyObjectByType<LobbyManager>();
            if (lobby != null && (lobby.IsStartingMatch || lobby.TryStartRetainedRematch()))
                Destroy(gameObject);
        }

        private void OnDestroy()
        {
            if (_instance == this) _instance = null;
        }
    }
}
