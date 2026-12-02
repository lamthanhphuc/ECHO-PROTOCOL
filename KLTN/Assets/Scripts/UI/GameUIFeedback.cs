using System;
using EchoProtocol.Networking;
using EchoProtocol.Settings;
using EchoProtocol.UI.Loading;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace EchoProtocol.UI
{
    /// <summary>Persistent confirmations, network transitions and non-modal interaction feedback.</summary>
    public sealed class GameUIFeedback : MonoBehaviour
    {
        private static GameUIFeedback _instance;
        private readonly PlayerInteractionControlLock _lock = new();
        private GameObject _modal, _toast;
        private TMP_Text _title, _body, _acceptText, _cancelText, _toastText;
        private Button _accept, _cancel;
        private RectTransform _confirmationCard, _bodyViewport;
        private ScrollRect _bodyScroll;
        private Action _accepted, _cancelled;
        private Func<string> _bodyProvider;
        private bool _resolutionDialog, _returning, _startup, _sceneTransition;
        private int _sceneChangeFrame = -1;
        private float _toastUntil, _lastRejection;
        private NetworkSessionState _previousState;
        private NetworkBootstrap _previousBootstrap;
        private string _toastSource;
        private string _pendingSessionFailure, _pendingSessionSuccess;
        private bool _wasReconnecting, _wasMigrating;

        public static GameUIFeedback Instance
        {
            get
            {
                if (_instance == null) new GameObject("GameUIFeedback", typeof(RectTransform)).AddComponent<GameUIFeedback>();
                return _instance;
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset() => _instance = null;
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Initialize() { _ = Instance; }

        private void Awake()
        {
            if (_instance != null && _instance != this) { Destroy(gameObject); return; }
            _instance = this;
            DontDestroyOnLoad(gameObject);
            var canvas = gameObject.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 500;
            var scaler = gameObject.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1600, 900);
            scaler.matchWidthOrHeight = 0.5f;
            gameObject.AddComponent<GraphicRaycaster>();

            _modal = Layer("Confirmation", new Color(0, 0, 0, 0.76f));
            // Confirmations must render and receive input above menus and settings.
            var modalCanvas = _modal.AddComponent<Canvas>();
            modalCanvas.overrideSorting = true;
            modalCanvas.sortingOrder = 2000;
            _modal.AddComponent<GraphicRaycaster>();
            var card = Card(_modal.transform, 560, 260);
            _confirmationCard = (RectTransform)card;
            _title = Label(card, 24, 22, 512, 36, 22);
            _body = Label(card, 24, 70, 512, 105, 17);
            _bodyViewport = SettingsMenuWidgets.Rect("BodyViewport", card, 24, 70, 512, 105);
            _bodyViewport.gameObject.AddComponent<RectMask2D>();
            var scrollHit = _bodyViewport.gameObject.AddComponent<Image>();
            scrollHit.color = Color.clear;
            _body.rectTransform.SetParent(_bodyViewport, false);
            _body.rectTransform.anchorMin = new Vector2(0,1);
            _body.rectTransform.anchorMax = Vector2.one;
            _body.rectTransform.pivot = new Vector2(0,1);
            _body.rectTransform.anchoredPosition = Vector2.zero;
            _body.rectTransform.sizeDelta = new Vector2(0,105);
            _bodyScroll = _bodyViewport.gameObject.AddComponent<ScrollRect>();
            _bodyScroll.viewport = _bodyViewport;
            _bodyScroll.content = _body.rectTransform;
            _bodyScroll.horizontal = false;
            _bodyScroll.movementType = ScrollRect.MovementType.Clamped;
            _bodyScroll.scrollSensitivity = 24;
            _cancel = Button(card, "Cancel", 24, 194, 248, 48, out _cancelText);
            _accept = Button(card, "Accept", 288, 194, 248, 48, out _acceptText);
            IndustrialUiStyle.Button(_accept, true);
            _cancel.onClick.AddListener(() => Complete(false));
            _accept.onClick.AddListener(() => Complete(true));
            _cancel.navigation = new Navigation { mode = Navigation.Mode.Explicit, selectOnRight = _accept, selectOnUp = _accept, selectOnDown = _accept };
            _accept.navigation = new Navigation { mode = Navigation.Mode.Explicit, selectOnLeft = _cancel, selectOnUp = _cancel, selectOnDown = _cancel };

            _toast = new GameObject("InteractionFeedback", typeof(RectTransform), typeof(Image));
            _toast.transform.SetParent(transform, false);
            var toastRect = _toast.GetComponent<RectTransform>();
            toastRect.anchorMin = toastRect.anchorMax = new Vector2(0.5f, 0);
            toastRect.pivot = new Vector2(0.5f, 0);
            toastRect.anchoredPosition = new Vector2(0, 220);
            toastRect.sizeDelta = new Vector2(560, 58);
            _toast.GetComponent<Image>().color = new Color(0.04f, 0.045f, 0.045f, 0.96f);
            _toast.GetComponent<Image>().raycastTarget = false;
            _toastText = Label(_toast.transform, 16, 8, 528, 42, 16);
            _modal.SetActive(false); _toast.SetActive(false);
            NetworkPlayerInteractor.LocalRequestCompleted += InteractionCompleted;
            SceneManager.activeSceneChanged += SceneChanged;
        }

        public void Confirm(string title, Func<string> body, Action accepted, string acceptLabel = null, Action cancelled = null, bool allowWhileSpectating = false)
        {
            if (_modal.activeSelf) return;
            EnsureEventSystem();
            _accepted = accepted; _cancelled = cancelled; _bodyProvider = body;
            _title.text = title;
            _body.text = body();
            LayoutConfirmation();
            _acceptText.text = acceptLabel ?? GameLanguage.Choose("Xác nhận", "Confirm");
            _cancelText.text = GameLanguage.Choose("Hủy", "Cancel");
            _lock.Acquire(LocalPlayer(), () => Complete(false), allowWhileDowned: true, allowWhileSpectating: allowWhileSpectating);
            _modal.SetActive(true);
            _cancel.Select();
        }

        public void DismissConfirmation()
        {
            if (!_modal.activeSelf) return;
            _modal.SetActive(false);
            _accepted = _cancelled = null;
            _bodyProvider = null;
            _resolutionDialog = false;
            _lock.Release();
        }

        private void LayoutConfirmation()
        {
            float contentHeight = Mathf.Max(72, _body.GetPreferredValues(_body.text, 512, Mathf.Infinity).y);
            float visibleHeight = Mathf.Min(220, contentHeight);
            _bodyViewport.sizeDelta = new Vector2(512, visibleHeight);
            _body.rectTransform.sizeDelta = new Vector2(0, contentHeight);
            float buttonY = 70 + visibleHeight + 24;
            ((RectTransform)_cancel.transform).anchoredPosition = new Vector2(24, -buttonY);
            ((RectTransform)_accept.transform).anchoredPosition = new Vector2(288, -buttonY);
            _confirmationCard.sizeDelta = new Vector2(560, buttonY + 72);
            _bodyScroll.verticalNormalizedPosition = 1;
        }

        public void EndStartupForAgreement() { _startup = false; _sceneTransition = false; _sceneChangeFrame = -1; }
        public void ShowStartup() => _startup = true;
        public void BeginSceneTransition() => _sceneTransition = true;
        public void CancelSceneTransition() => _sceneTransition = false;

        public static async System.Threading.Tasks.Task LoadNetworkSceneAsync(Fusion.NetworkRunner runner, string sceneName)
        {
            var feedback = Instance;
            feedback.BeginSceneTransition();
            try
            {
                await runner.LoadScene(sceneName, LoadSceneMode.Single);
            }
            finally
            {
                // On success SceneChanged already handed off to the settling/readiness gate.
                // On failure there may be no scene callback to clear this flag.
                if (feedback != null) feedback.CancelSceneTransition();
            }
        }
        public static void LoadScene(string sceneName, LoadSceneMode mode = LoadSceneMode.Single)
        {
            Instance.BeginSceneTransition();
            try { SceneManager.LoadScene(sceneName, mode); }
            catch { Instance.CancelSceneTransition(); throw; }
        }

        public static string LeaveWarning() => NetworkBootstrap.Instance != null && NetworkBootstrap.Instance.Runner != null
            && NetworkBootstrap.Instance.Runner.IsServer
            ? GameLanguage.Choose("Bạn là host. Rời phòng sẽ ngắt kết nối cả đội và kết thúc trận đang chơi.",
                "You are the host. Leaving will disconnect the team and end any active match.")
            : GameLanguage.Choose("Bạn sẽ rời phòng hiện tại và ngắt kết nối với đồng đội.", "You will leave the current room and disconnect from your teammates.");

        private void Complete(bool accept)
        {
            if (!_modal.activeSelf) return;
            var action = accept ? _accepted : _cancelled;
            _modal.SetActive(false);
            _accepted = _cancelled = null; _bodyProvider = null; _resolutionDialog = false;
            _lock.Release();
            action?.Invoke();
        }

        private void Update()
        {
            GameGraphicsSettings.TickResolutionPreview();
            if (GameGraphicsSettings.HasResolutionPreview && !_modal.activeSelf)
            {
                Confirm(GameLanguage.Choose("Giữ thay đổi hiển thị?", "Keep display changes?"),
                    () => GameLanguage.Choose($"Tự khôi phục cấu hình cũ sau {GameGraphicsSettings.ResolutionPreviewSecondsRemaining:0} giây.",
                        $"Previous settings will be restored in {GameGraphicsSettings.ResolutionPreviewSecondsRemaining:0} seconds."),
                    GameGraphicsSettings.ConfirmResolution, GameLanguage.Choose("Giữ thay đổi", "Keep changes"), GameGraphicsSettings.RevertResolution);
                _resolutionDialog = true;
            }
            if (_modal.activeSelf)
            {
                if (_resolutionDialog && !GameGraphicsSettings.HasResolutionPreview) Complete(false);
                else if (_lock.ConsumeEscape()) Complete(false);
                else if (_bodyProvider != null)
                {
                    string body = _bodyProvider();
                    if (_body.text != body) { _body.text = body; LayoutConfirmation(); }
                }
            }
            var network = NetworkBootstrap.Instance;
            if (network != _previousBootstrap) { _previousBootstrap = network; _previousState = network != null ? network.State : NetworkSessionState.Disconnected; }
            bool retry = network != null && network.IsReconnecting;
            bool migration = NetworkBootstrap.IsHostMigrationReconciliationPending;
            bool loading = network != null && (network.IsSceneLoading
                || (network.Runner != null && network.Runner.IsSceneManagerBusy));
            // A successful connection precedes Fusion's scene-load callbacks.
            // Keep covering the menu until the destination lobby actually arrives.
            string activeScene = SceneManager.GetActiveScene().name;
            bool enteringLobby = network != null && network.State == NetworkSessionState.InLobby
                && (activeScene == EchoProtocol.Core.GameConstants.SceneMainMenu
                    || activeScene == NetworkBootstrap.BootstrapSceneName);
            bool joining = network != null && network.State == NetworkSessionState.Connecting;
            bool leaving = network != null && network.State == NetworkSessionState.ShuttingDown;
            bool settling = _sceneChangeFrame >= 0 &&
                (Time.frameCount <= _sceneChangeFrame + 1 ||
                 (network != null && network.Runner != null &&
                  LobbyMapCatalog.IsGameplayScene(SceneManager.GetActiveScene().name) &&
                  !LocalGameplaySpawnReady(network)));
            if (!settling) _sceneChangeFrame = -1;
            bool cinematic = MatchLoadingCoordinator.OwnsPresentation;
            bool show = _startup || _sceneTransition || settling || retry || migration || loading || enteringLobby || leaving || _returning || joining;
            string transitionMessage;
            if (retry)
                transitionMessage = GameLanguage.Choose(
                    $"Đang kết nối lại…\nLần thử {network.ReconnectAttempt} · Còn {Mathf.CeilToInt(network.ReconnectSecondsRemaining)} giây\nKiểm tra mạng hoặc hủy để về menu.",
                    $"Reconnecting…\nAttempt {network.ReconnectAttempt} · {Mathf.CeilToInt(network.ReconnectSecondsRemaining)} seconds remaining\nCheck your network, or cancel to return to the menu.");
            else
                transitionMessage = migration ? GameLanguage.Choose(
                    "Đang chuyển quyền chủ phòng và khôi phục phiên chơi…",
                    "Transferring host control and restoring the session…")
                    : _startup ? GameLanguage.Choose("Đang khởi động…\nVui lòng chờ.", "Starting…\nPlease wait.")
                    : _returning || leaving ? GameLanguage.Choose("Đang rời phòng…", "Leaving room…")
                    : enteringLobby ? GameLanguage.Choose("Đang mở phòng chờ…", "Opening the lobby…")
                    : joining ? network.IsCreatingRoom
                        ? GameLanguage.Choose("Đang tạo phòng…", "Creating room…")
                        : GameLanguage.Choose("Đang vào phòng…", "Joining room…")
                    : loading ? GameLanguage.Choose("Đang tải khu vực…\nVui lòng chờ.", "Loading area…\nPlease wait.")
                    : GameLanguage.Choose("Đang chuyển màn hình…", "Loading the next screen…");
            CinematicMatchLoadingScreen.EnsureExists().SetSessionTransition(show, transitionMessage,
                retry && !_returning ? ReturnToMenu : null);
            if (network != null && (network.State != _previousState
                || (_wasReconnecting && !retry) || (_wasMigrating && !migration)))
            {
                bool inRoom = activeScene == NetworkBootstrap.LobbySceneName || LobbyMapCatalog.IsGameplayScene(activeScene)
                    || activeScene == EchoProtocol.Core.GameConstants.SceneResult;
                if (network.State == NetworkSessionState.Failed && !retry && !cinematic
                    && (inRoom || _wasReconnecting || _wasMigrating))
                    _pendingSessionFailure = network.LastError ?? string.Empty;
                _previousState = network.State;
            }
            if (!retry && !migration && !_returning && network != null
                && (network.State == NetworkSessionState.InMatch || network.State == NetworkSessionState.InLobby))
            {
                if (_wasMigrating)
                    _pendingSessionSuccess = GameLanguage.Choose("Đã khôi phục phiên chơi.", "Session restored.");
                else if (_wasReconnecting)
                    _pendingSessionSuccess = GameLanguage.Choose("Đã kết nối lại.", "Reconnected.");
            }
            _wasReconnecting = retry;
            _wasMigrating = migration;
            if (!show && !cinematic && !_modal.activeSelf)
            {
                if (_pendingSessionFailure != null)
                {
                    string detail = _pendingSessionFailure;
                    _pendingSessionFailure = _pendingSessionSuccess = null;
                    Confirm(GameLanguage.Choose("Mất kết nối", "Disconnected"),
                        () => NetworkLobbyUI.ConnectionFeedback(detail),
                        ReturnToMenu, GameLanguage.Choose("Về menu chính", "Main menu"));
                }
                else if (_pendingSessionSuccess != null)
                {
                    Toast(_pendingSessionSuccess);
                    _pendingSessionSuccess = null;
                }
            }
            _toast.SetActive(Time.unscaledTime < _toastUntil && !show && !cinematic && !_modal.activeSelf);
            if (_toast.activeSelf) _toastText.text = GameLanguage.Translate(_toastSource);
        }

        private async void ReturnToMenu()
        {
            if (_returning) return;
            _returning = true;
            try
            {
                if (NetworkBootstrap.Instance != null) await NetworkBootstrap.Instance.LeaveToMainMenuAsync();
                else LoadScene(EchoProtocol.Core.GameConstants.SceneMainMenu);
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);
                Toast(GameLanguage.Choose("Không thể rời phòng. Vui lòng thử lại.", "Could not leave the room. Please retry."));
            }
            finally { _returning = false; }
        }

        public void Toast(string message)
        {
            _toastSource = message;
            _toastUntil = Time.unscaledTime + 3f;
        }

        private void InteractionCompleted(InteractionRequestResult response)
        {
            if (response.Accepted || response.Result == InteractionValidationResult.DuplicateRequest
                || Time.unscaledTime - _lastRejection < 0.75f) return;
            _lastRejection = Time.unscaledTime;
            string message = response.Result switch
            {
                InteractionValidationResult.OutOfRange => GameLanguage.Choose("Đứng gần vật thể hơn để tương tác.", "Move closer to interact."),
                InteractionValidationResult.MissingRequiredTool => GameLanguage.Choose("Bạn chưa có công cụ cần thiết.", "You do not have the required tool."),
                InteractionValidationResult.MedkitRequired => GameLanguage.Choose("Cần hộp cứu thương còn lượt dùng để cứu đồng đội.", "You need a medkit with a charge left to revive a teammate."),
                InteractionValidationResult.ReviveOutOfRange => GameLanguage.Choose("Đứng gần đồng đội hơn để cứu.", "Move closer to revive your teammate."),
                InteractionValidationResult.OnCooldown => GameLanguage.Choose("Thao tác đang hồi. Chờ một chút rồi thử lại.", "This action is on cooldown. Wait a moment and retry."),
                InteractionValidationResult.InvalidTarget => GameLanguage.Choose("Vật thể không còn khả dụng. Chọn lại mục tiêu.", "This object is no longer available. Select another target."),
                InteractionValidationResult.InvalidTargetState => GameLanguage.Choose("Vật thể chưa sẵn sàng cho thao tác này.", "This object is not ready for that action."),
                _ => GameLanguage.Choose("Chưa thể tương tác lúc này. Kiểm tra trạng thái nhân vật rồi thử lại.", "Cannot interact now. Check your character state and retry.")
            };
            Toast(message);
        }

        private void SceneChanged(Scene oldScene, Scene newScene)
        {
            _startup = false;
            _sceneTransition = false;
            _sceneChangeFrame = Time.frameCount;
            Complete(false);
            _toastUntil = 0;
            _lock.Release();
        }
        private void OnDestroy()
        {
            NetworkPlayerInteractor.LocalRequestCompleted -= InteractionCompleted;
            SceneManager.activeSceneChanged -= SceneChanged;
            if (GameGraphicsSettings.HasResolutionPreview) GameGraphicsSettings.RevertResolution();
            _lock.Release();
            if (_instance == this) _instance = null;
        }
        private GameObject LocalPlayer()
        {
            var camera = FindAnyObjectByType<PlayerCamera>();
            return camera != null && camera.Target != null ? camera.Target.gameObject : gameObject;
        }
        private static bool LocalGameplaySpawnReady(NetworkBootstrap network)
        {
            var runner = network.Runner;
            if (!runner.LocalPlayer.IsRealPlayer ||
                !runner.TryGetPlayerObject(runner.LocalPlayer, out var playerObject) ||
                playerObject == null || !playerObject.IsValid ||
                !playerObject.TryGetComponent<LobbyPlayerState>(out var playerState) ||
                !playerState.IsGameplayPlayer || !playerState.GameplaySpawnReady) return false;
            var camera = FindAnyObjectByType<PlayerCamera>();
            return camera != null && camera.Target == playerObject.transform;
        }
        private static void EnsureEventSystem()
        {
            if (EventSystem.current == null)
                new GameObject("FeedbackEventSystem", typeof(EventSystem), typeof(InputSystemUIInputModule))
                    .GetComponent<InputSystemUIInputModule>().AssignDefaultActions();
        }
        private GameObject Layer(string name, Color color)
        {
            var owner = new GameObject(name, typeof(RectTransform), typeof(Image));
            owner.transform.SetParent(transform, false);
            SettingsMenuWidgets.Stretch(owner.GetComponent<RectTransform>());
            owner.GetComponent<Image>().color = color;
            return owner;
        }
        private static Transform Card(Transform parent, float width, float height)
        {
            var owner = new GameObject("Card", typeof(RectTransform), typeof(Image));
            owner.transform.SetParent(parent, false);
            var rect = owner.GetComponent<RectTransform>();
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
            rect.sizeDelta = new Vector2(width, height);
            owner.GetComponent<Image>().color = new Color32(24, 29, 30, 255);
            IndustrialUiStyle.Frame(owner);
            return owner.transform;
        }
        private static TMP_Text Label(Transform parent, float x, float y, float w, float h, float size)
        {
            var label = SettingsMenuWidgets.Label("Label", parent, x, y, w, h, string.Empty, size);
            label.textWrappingMode = TextWrappingModes.Normal;
            label.overflowMode = TextOverflowModes.Overflow;
            return label;
        }
        private static Button Button(Transform parent, string name, float x, float y, float w, float h, out TMP_Text text)
        {
            var button = SettingsMenuWidgets.Button(name, parent, x, y, w, h, string.Empty, false, 16);
            text = button.GetComponentInChildren<TMP_Text>();
            return button;
        }
    }
}
