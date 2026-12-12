using System;
using EchoProtocol.AI.AED;
using EchoProtocol.AI.Common.AED;
using EchoProtocol.Core;
using EchoProtocol.Gameplay;
using EchoProtocol.Networking;
using EchoProtocol.Networking.Authority;
using EchoProtocol.UI.MainMenu;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace EchoProtocol.UI
{
    [DisallowMultipleComponent]
    public sealed class LobbyRuntimeBindingsController : MonoBehaviour
    {
        [Header("Services")]
        [SerializeField] private LobbyManager lobbyManager;
        [SerializeField] private NetworkBootstrap bootstrap;

        [Header("Lobby Actions")]
        [SerializeField] private Button exitButton;
        [SerializeField] private Button leaveButton;
        [SerializeField] private Button readyButton;
        [SerializeField] private Button startButton;
        private Button _adaptiveTestButton;
        private bool _adaptiveTestSelected;
        private float _nextAdaptiveTestRefresh;
        [SerializeField] private TMP_Dropdown difficultyDropdown;

        [Header("Character")]
        [SerializeField] private Button characterPreviousButton;
        [SerializeField] private Button characterNextButton;
        [SerializeField] private RawImage characterPortrait;
        [SerializeField] private TMP_Text characterNameText;

        [Header("Character Locked Preview")]
        [SerializeField] private GameObject characterLockOverlay;
        [SerializeField] private TMP_Text characterLockText;

        [SerializeField]
        private Color characterOwnedTint =
            Color.white;

        [SerializeField]
        private Color characterLockedTint =
            new Color(
                0.34f,
                0.34f,
                0.34f,
                0.72f);

        private RoomInfoViewModel _room =
            new RoomInfoViewModel();

        private LobbyManager _subscribedLobby;
        private bool _exitInProgress;

        private int _previewCharacterId = -1;
        private int _lastEquippedCharacterId = -1;


        public int PreviewCharacterId
        {
            get
            {
                if (_previewCharacterId >= 0)
                    return _previewCharacterId;

                return CharacterShopAssets
                    .AstronautCharacterId;
            }
        }


        public bool PreviewCharacterOwned =>
            CharacterShopAssets.IsOwned(
                PreviewCharacterId);


        public void Configure(
            LobbyManager manager,
            NetworkBootstrap networkBootstrap,
            Button exit,
            Button leave,
            Button ready,
            Button start,
            TMP_Dropdown difficulty,
            Button characterPrevious,
            Button characterNext,
            RawImage portrait,
            TMP_Text characterName)
        {
            lobbyManager = manager;
            bootstrap = networkBootstrap;

            exitButton = exit;
            leaveButton = leave;
            readyButton = ready;
            startButton = start;
            difficultyDropdown = difficulty;

            characterPreviousButton =
                characterPrevious;

            characterNextButton =
                characterNext;

            characterPortrait =
                portrait;

            characterNameText =
                characterName;
        }


        public void ConfigureCharacterPreview(
            GameObject lockOverlay,
            TMP_Text lockText)
        {
            characterLockOverlay =
                lockOverlay;

            characterLockText =
                lockText;
        }


        private void OnEnable()
        {
            _previewCharacterId = -1;
            _lastEquippedCharacterId = -1;

            if (exitButton != null)
                exitButton.onClick.AddListener(OnExit);

            if (leaveButton != null)
                leaveButton.onClick.AddListener(OnLeave);

            if (readyButton != null)
                readyButton.onClick.AddListener(OnReady);

            if (startButton != null)
                startButton.onClick.AddListener(OnStart);

            if (difficultyDropdown != null)
            {
                difficultyDropdown
                    .onValueChanged
                    .AddListener(
                        OnDifficultyChanged);
            }

            if (characterPreviousButton != null)
            {
                characterPreviousButton
                    .onClick
                    .AddListener(
                        OnCharacterPrevious);
            }

            if (characterNextButton != null)
            {
                characterNextButton
                    .onClick
                    .AddListener(
                        OnCharacterNext);
            }

            TeamToolOwnershipSession.Changed +=
                HandleOwnershipChanged;

            ResolveServices();
            SyncLobbySubscription();

            if (!TeamToolOwnershipSession.IsLoaded
                && !TeamToolOwnershipSession.IsLoading)
            {
                TeamToolOwnershipSession.Refresh();
            }

            Refresh();
        }


        private void OnApplicationFocus(bool focused)
        {
            if (focused && isActiveAndEnabled) TeamToolOwnershipSession.Refresh();
        }

        private void OnDisable()
        {
            if (exitButton != null)
                exitButton.onClick.RemoveListener(OnExit);

            if (leaveButton != null)
                leaveButton.onClick.RemoveListener(OnLeave);

            if (readyButton != null)
                readyButton.onClick.RemoveListener(OnReady);

            if (startButton != null)
                startButton.onClick.RemoveListener(OnStart);

            if (difficultyDropdown != null)
            {
                difficultyDropdown
                    .onValueChanged
                    .RemoveListener(
                        OnDifficultyChanged);
            }

            if (characterPreviousButton != null)
            {
                characterPreviousButton
                    .onClick
                    .RemoveListener(
                        OnCharacterPrevious);
            }

            if (characterNextButton != null)
            {
                characterNextButton
                    .onClick
                    .RemoveListener(
                        OnCharacterNext);
            }

            TeamToolOwnershipSession.Changed -=
                HandleOwnershipChanged;

            if (_subscribedLobby != null)
            {
                _subscribedLobby.OnRoomUpdated -=
                    HandleRoomUpdated;
            }

            _subscribedLobby = null;
        }


        private void ResolveServices()
        {
            if (bootstrap == null)
            {
                bootstrap =
                    NetworkBootstrap.Instance
                    ?? FindAnyObjectByType<
                        NetworkBootstrap>();
            }

            if (lobbyManager == null)
            {
                lobbyManager =
                    FindAnyObjectByType<
                        LobbyManager>();
            }
        }


        private void SyncLobbySubscription()
        {
            if (_subscribedLobby
                == lobbyManager)
            {
                return;
            }

            if (_subscribedLobby != null)
            {
                _subscribedLobby.OnRoomUpdated -=
                    HandleRoomUpdated;
            }

            _subscribedLobby =
                lobbyManager;

            if (_subscribedLobby != null)
            {
                _subscribedLobby.OnRoomUpdated +=
                    HandleRoomUpdated;
            }
        }


        private void HandleRoomUpdated(
            RoomInfoViewModel room)
        {
            _room =
                room ?? new RoomInfoViewModel();

            Refresh();
        }


        private void HandleOwnershipChanged()
        {
            Refresh();
        }


        internal Button LobbyStartButton => startButton;

        private Button _roomCodeButton;
        private bool _showRoomCode;
        private string _roomCode;
        private Sprite _unreadySprite;
        private Color _unreadyColor;
        private bool _readyStyleCaptured;

        private void RefreshRoomCode(bool inRoom)
        {
            if (startButton == null) return;
            string code = inRoom ? bootstrap?.CurrentSessionName : null;
            if (_roomCode != code)
            {
                _roomCode = code;
                _showRoomCode = false;
            }

            var startRect = (RectTransform)startButton.transform;
            if (_roomCodeButton == null && !string.IsNullOrEmpty(code))
            {
                _roomCodeButton = Instantiate(startButton, startRect.parent);
                _roomCodeButton.name = "RoomCodeButton";
                _roomCodeButton.onClick = new Button.ButtonClickedEvent();
                _roomCodeButton.onClick.AddListener(() =>
                {
                    _showRoomCode = !_showRoomCode;
                    RefreshRoomCode(true);
                });
                var label = _roomCodeButton.GetComponentInChildren<TMP_Text>(true);
                var labelRect = label.rectTransform;
                labelRect.anchorMin = Vector2.zero;
                labelRect.anchorMax = Vector2.one;
                labelRect.offsetMin = new Vector2(12f, 2f);
                labelRect.offsetMax = new Vector2(-12f, -2f);
                label.alignment = TextAlignmentOptions.Center;
                label.enableAutoSizing = true;
                label.fontSizeMin = 15f;
                label.fontSizeMax = label.fontSize;
                label.textWrappingMode = TextWrappingModes.NoWrap;
                label.overflowMode = TextOverflowModes.Ellipsis;

            }
            if (_roomCodeButton == null) return;

            var rect = (RectTransform)_roomCodeButton.transform;
            rect.sizeDelta = new Vector2(270f, startRect.sizeDelta.y);
            rect.anchoredPosition = startRect.anchoredPosition - new Vector2(rect.sizeDelta.x + 165f, 0f);
            _roomCodeButton.gameObject.SetActive(!string.IsNullOrEmpty(code));
            _roomCodeButton.interactable = true;
            var colors = startButton.colors;
            if (!_showRoomCode)
            {
                colors.normalColor = colors.disabledColor;
                colors.highlightedColor = colors.disabledColor;
                colors.selectedColor = colors.disabledColor;
                colors.pressedColor = colors.disabledColor;
            }
            if (!_roomCodeButton.colors.Equals(colors))
                _roomCodeButton.colors = colors;
            _roomCodeButton.GetComponentInChildren<TMP_Text>(true).text = _showRoomCode
                ? code : EchoProtocol.Settings.GameLanguage.Choose("MÃ PHÒNG", "ROOM CODE");
        }

        private void RefreshReadyStyle()
        {
            if (!(readyButton.targetGraphic is Image readyImage)
                || !(startButton?.targetGraphic is Image startImage)) return;
            if (!_readyStyleCaptured)
            {
                _unreadySprite = readyImage.sprite;
                _unreadyColor = readyImage.color;
                _readyStyleCaptured = true;
            }
            readyImage.sprite = _room.IsReady ? startImage.sprite : _unreadySprite;
            readyImage.color = _room.IsReady ? startImage.color : _unreadyColor;
        }

        private LobbySelectionMemory.SyncStatus _lastEquipmentSync;

        private LobbySelectionMemory.SyncStatus EquipmentSync() => lobbyManager != null && lobbyManager.IsInRoom
            && lobbyManager.TryGetLocalPlayerState(out var state, false)
            ? LobbySelectionMemory.GetSyncStatus(state) : LobbySelectionMemory.SyncStatus.Complete;

        private bool RetryEquipmentSync()
        {
            if (!lobbyManager.TryGetLocalPlayerState(out var state, false) || !LobbySelectionMemory.Retry(state))
                return false;
            Refresh();
            return true;
        }

        private void Refresh()
        {
            ResolveServices();
            SyncLobbySubscription();

            if (lobbyManager != null)
            {
                _room =
                    lobbyManager.CurrentState
                    ?? new RoomInfoViewModel();
            }

            bool inRoom =
                lobbyManager != null
                && lobbyManager.IsInRoom;

            var equipmentSync = _lastEquipmentSync = EquipmentSync();
            bool retryEquipment = equipmentSync == LobbySelectionMemory.SyncStatus.TimedOut;
            bool syncingEquipment = equipmentSync == LobbySelectionMemory.SyncStatus.Syncing;
            string syncLabel = LobbySelectionMemory.ActionLabel(equipmentSync);
            if (readyButton != null)
            {
                readyButton.gameObject.SetActive(inRoom && !_room.IsHost);
                if (startButton != null)
                {
                    var readyRect = (RectTransform)readyButton.transform;
                    var startRect = (RectTransform)startButton.transform;
                    readyRect.anchorMin = startRect.anchorMin;
                    readyRect.anchorMax = startRect.anchorMax;
                    readyRect.pivot = startRect.pivot;
                    readyRect.anchoredPosition = new Vector2(startRect.anchoredPosition.x, -880f);
                    readyRect.sizeDelta = startRect.sizeDelta;
                    RefreshReadyStyle();
                }
                readyButton.interactable = inRoom && (!syncingEquipment || _room.IsReady);

                var readyText =
                    readyButton
                        .GetComponentInChildren<
                            TMP_Text>(true);

                if (readyText != null)
                {
                    readyText.text = !_room.IsReady && syncLabel != null
                        ? syncLabel : EchoProtocol.Settings.GameLanguage.Choose(
                            _room.IsReady ? "HỦY SẴN SÀNG" : "SẴN SÀNG",
                            _room.IsReady ? "CANCEL READY" : "READY");
                }
            }

            if (startButton != null)
            {
                startButton.gameObject.SetActive(inRoom && _room.IsHost);
                var startRect = (RectTransform)startButton.transform;
                startRect.anchoredPosition = new Vector2(startRect.anchoredPosition.x, -880f);
                startButton.interactable =
                    inRoom
                    && _room.IsHost
                    && (retryEquipment || (_room.CanStartMatch && !_checkingHostTool && !syncingEquipment));
                if (inRoom && _room.IsHost && startButton.GetComponentInChildren<TMP_Text>(true) is { } startLabel)
                    startLabel.text = retryEquipment ? syncLabel
                        : EchoProtocol.Settings.GameLanguage.Choose("BẮT ĐẦU TRẬN", "START MATCH");
                RefreshAdaptiveTestButton(startRect, inRoom && _room.IsHost);
            }

            RefreshRoomCode(inRoom);

            if (leaveButton != null)
            {
                leaveButton.interactable =
                    inRoom;
            }

            if (exitButton != null)
            {
                exitButton.interactable =
                    !_exitInProgress;
            }

            LobbyPlayerState state = null;

            bool hasPlayer =
                inRoom
                && lobbyManager
                    .TryGetLocalPlayerState(
                        out state,
                        false)
                && state != null;

            bool canBrowseCharacter =
                hasPlayer
                && CharacterShopAssets.Items.Length
                    > 1;

            if (characterPreviousButton != null)
            {
                characterPreviousButton.interactable =
                    canBrowseCharacter;
            }

            if (characterNextButton != null)
            {
                characterNextButton.interactable =
                    canBrowseCharacter;
            }

            if (state != null)
            {
                RefreshCharacter(
                    state);
            }

            RefreshDifficulty(
                inRoom);
        }


        private void RefreshDifficulty(
            bool inRoom)
        {
            if (difficultyDropdown == null)
                return;

            var difficulty =
                MatchAuthorityRuntime.Instance != null
                    ? MatchAuthorityRuntime
                        .Instance
                        .Difficulty
                    : MatchDifficulty.Normal;

            difficultyDropdown
                .SetValueWithoutNotify(
                    (int)difficulty);

            difficultyDropdown
                .RefreshShownValue();

            difficultyDropdown.interactable =
                inRoom
                && _room.IsHost;
        }


        private void OnDifficultyChanged(
            int value)
        {
            ResolveServices();
            SyncLobbySubscription();

            if (bootstrap == null
                || lobbyManager == null
                || bootstrap.State
                    != NetworkSessionState.InLobby
                || !_room.IsHost)
            {
                RefreshDifficulty(
                    lobbyManager != null
                    && lobbyManager.IsInRoom);

                return;
            }

            var difficulty =
                (MatchDifficulty)Mathf.Clamp(
                    value,
                    (int)MatchDifficulty.Easy,
                    (int)MatchDifficulty.Hard);

            if (!lobbyManager.TrySetDifficulty(difficulty))
                RefreshDifficulty(lobbyManager.IsInRoom);
        }


        private void OnReady()
        {
            if (lobbyManager == null
                || !lobbyManager.IsInRoom)
            {
                return;
            }

            if (!_room.IsReady && RetryEquipmentSync()) return;
            lobbyManager.SetReady(
                !_room.IsReady);
        }


        private bool CanTestAdaptive =>
            MatchAuthorityRuntime.Instance?.Difficulty == MatchDifficulty.Normal
            && bootstrap?.Runner != null
            && LobbyMapCatalog.Selected(bootstrap.Runner) == 0;

        private void LateUpdate()
        {
            if (_lastEquipmentSync != EquipmentSync()) Refresh();
            if (_adaptiveTestButton == null || !_adaptiveTestButton.gameObject.activeSelf
                || Time.unscaledTime < _nextAdaptiveTestRefresh) return;
            _nextAdaptiveTestRefresh = Time.unscaledTime + 0.15f;
            RefreshAdaptiveTestButton((RectTransform)startButton.transform,
                lobbyManager != null && lobbyManager.IsInRoom && _room.IsHost);
        }

        private void RefreshAdaptiveTestButton(RectTransform startRect, bool visible)
        {
            if (!Debug.isDebugBuild) return;
            if (!visible) _adaptiveTestSelected = false;
            if (_adaptiveTestButton == null)
            {
                if (!visible) return;
                _adaptiveTestButton = Instantiate(startButton, startRect.parent);
                _adaptiveTestButton.name = "AdaptiveTestButton";
                _adaptiveTestButton.onClick = new Button.ButtonClickedEvent();
                _adaptiveTestButton.onClick.AddListener(() =>
                {
                    if (!_room.IsHost || lobbyManager.IsStartingMatch || !CanTestAdaptive) return;
                    _adaptiveTestSelected = !_adaptiveTestSelected;
                    Refresh();
                });
            }

            var rect = (RectTransform)_adaptiveTestButton.transform;
            rect.anchoredPosition = startRect.anchoredPosition - new Vector2(0f, startRect.rect.height + 8f);
            rect.sizeDelta = new Vector2(startRect.sizeDelta.x, 36f);
            bool available = visible && CanTestAdaptive;
            if (!available) _adaptiveTestSelected = false;
            _adaptiveTestButton.gameObject.SetActive(visible);
            _adaptiveTestButton.interactable = available && !lobbyManager.IsStartingMatch;
            var label = _adaptiveTestButton.GetComponentInChildren<TMP_Text>(true);
            if (label != null)
            {
                label.fontSize = 22f;
                label.text = available
                    ? (_adaptiveTestSelected ? "AI TEST: ADAPTIVE" : "AI TEST: FIXED")
                    : EchoProtocol.Settings.GameLanguage.Choose("AI TEST: Cần map SciFi và độ khó Thường", "AI TEST: Requires SciFi and Normal");
            }
        }

        private bool _checkingHostTool;

        private async void OnStart()
        {
            if (lobbyManager == null || !_room.IsHost || _checkingHostTool || lobbyManager.IsStartingMatch)
                return;
            if (RetryEquipmentSync() || !_room.CanStartMatch || EquipmentSync() != LobbySelectionMemory.SyncStatus.Complete)
                return;

            if (bootstrap?.Runner != null && LobbyMapCatalog.RoomGameMode(bootstrap.Runner) != LobbyMapCatalog.SalvageMode
                && lobbyManager.TryGetLocalPlayerState(out var state, false) && state != null && state.ToolId != 0)
            {
                _checkingHostTool = true;
                Refresh();
                bool canStart = await state.RevalidateLobbyToolAsync(state.Object.InputAuthority);
                if (this == null) return;
                _checkingHostTool = false;
                Refresh();
                if (!canStart || !isActiveAndEnabled || !_room.IsHost || !_room.CanStartMatch)
                    return;
            }

            if (Debug.isDebugBuild && !lobbyManager.IsStartingMatch)
            {
                if (_adaptiveTestSelected && !CanTestAdaptive)
                {
                    Refresh();
                    return;
                }
                var runtime = _adaptiveTestSelected
                    ? ScenarioConfigAuthorityRuntime.EnsureExists()
                    : ScenarioConfigAuthorityRuntime.Instance;
                var authority = MatchAuthorityRuntime.Instance;
                authority?.RequestScenarioResolutionMode(
                    _adaptiveTestSelected ? ScenarioResolutionMode.Adaptive : ScenarioResolutionMode.Fixed);
                runtime?.RuntimeSettings?.ConfigureLobbyTest(_adaptiveTestSelected);
            }
            lobbyManager.TryStartMatch();
        }


        private void OnLeave()
        {
            if (lobbyManager == null
                || !lobbyManager.IsInRoom)
            {
                return;
            }

            lobbyManager.LeaveRoom();
        }


        private async void OnExit()
        {
            if (_exitInProgress)
                return;

            _exitInProgress = true;

            Refresh();

            try
            {
                ResolveServices();

                if (bootstrap != null)
                {
                    await bootstrap
                        .ShutdownRunnerAsync();
                }

                GameUIFeedback.LoadScene(
                    GameConstants.SceneMainMenu);
            }
            catch (Exception exception)
            {
                Debug.LogError(
                    "[Lobby] Exit failed: "
                    + exception);

                _exitInProgress =
                    false;

                Refresh();
            }
        }


        private void OnCharacterPrevious()
        {
            CycleCharacter(-1);
        }


        private void OnCharacterNext()
        {
            CycleCharacter(1);
        }


        private void CycleCharacter(
            int direction)
        {
            ResolveServices();
            SyncLobbySubscription();

            if (lobbyManager == null
                || !lobbyManager
                    .TryGetLocalPlayerState(
                        out var state,
                        false)
                || state == null)
            {
                return;
            }

            EnsureCharacterPreview(
                state);

            var items =
                CharacterShopAssets.Items;

            if (items == null
                || items.Length == 0)
            {
                return;
            }

            int currentIndex = 0;

            for (int index = 0;
                 index < items.Length;
                 index++)
            {
                if (items[index].CharacterId
                    == _previewCharacterId)
                {
                    currentIndex =
                        index;

                    break;
                }
            }

            int nextIndex =
                (
                    currentIndex
                    + direction
                    + items.Length
                )
                % items.Length;

            _previewCharacterId =
                items[nextIndex]
                    .CharacterId;

            bool owned =
                CharacterShopAssets.IsOwned(
                    _previewCharacterId);

            if (owned
                && !state.IsReady
                && state.CharacterId
                    != _previewCharacterId)
            {
                state.RequestCharacter(
                    _previewCharacterId);
            }

            RefreshCharacter(
                state);
        }


        private void EnsureCharacterPreview(
            LobbyPlayerState state)
        {
            if (state == null)
                return;

            if (_previewCharacterId < 0)
            {
                _previewCharacterId =
                    state.CharacterId;
            }
            else if (
                _lastEquippedCharacterId >= 0
                && state.CharacterId
                    != _lastEquippedCharacterId
                && _previewCharacterId
                    == _lastEquippedCharacterId)
            {
                _previewCharacterId =
                    state.CharacterId;
            }

            _lastEquippedCharacterId =
                state.CharacterId;
        }


        private void RefreshCharacter(
            LobbyPlayerState state)
        {
            EnsureCharacterPreview(
                state);

            int previewId =
                PreviewCharacterId;

            CharacterShopAssets.Item item;

            if (!CharacterShopAssets
                    .TryGetByCharacterId(
                        previewId,
                        out item))
            {
                return;
            }

            bool owned =
                CharacterShopAssets.IsOwned(
                    previewId);

            if (characterNameText != null)
            {
                characterNameText.text =
                    item.Name
                    + (
                        owned
                            ? string.Empty
                            : " // LOCKED"
                    );
            }

            if (characterPortrait != null)
            {
                string resource = LobbyCharacterSelector.GetThumbnailResource(previewId);

                var texture =
                    Resources.Load<Texture2D>(
                        resource);

                characterPortrait.texture =
                    texture;

                characterPortrait.color =
                    texture == null
                        ? Color.clear
                        : (
                            owned
                                ? characterOwnedTint
                                : characterLockedTint
                        );
            }

            if (characterLockOverlay != null)
            {
                characterLockOverlay.SetActive(
                    !owned);
            }

            if (characterLockText != null)
            {
                characterLockText.text =
                    "LOCKED";
            }
        }
    }
}
