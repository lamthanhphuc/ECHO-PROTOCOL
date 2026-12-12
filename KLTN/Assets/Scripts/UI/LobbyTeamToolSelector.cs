using System;
using System.Collections.Generic;
using EchoProtocol.Settings;
using EchoProtocol.Networking;
using EchoProtocol.UI.MainMenu;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace EchoProtocol.UI
{
    [DisallowMultipleComponent]
    public sealed class LobbyTeamToolSelector : MonoBehaviour
    {
        [Header("Controls")]
        [SerializeField] private Button previousButton;
        [SerializeField] private Button nextButton;
        [SerializeField] private TMP_Text valueText;
        [SerializeField] private RawImage thumbnail;
        [SerializeField] private TMP_Text feedbackText;

        [Header("Networking")]
        [SerializeField] private LobbyManager lobbyManager;

        private RoomInfoViewModel _room =
            new RoomInfoViewModel();

        private float _feedbackClearAt;
        private float _nextRentalDisplay;
        private float _nextRentalVerification;
        private int _lastRentalTool;
        private TMP_Text _rentalTime;
        private Vector4 _toolNameMargin;

        private void OnEnable()
        {
            ResolveLobbyManager();

            if (previousButton != null)
                previousButton.onClick.AddListener(OnPrevious);

            if (nextButton != null)
                nextButton.onClick.AddListener(OnNext);

            Subscribe();

            TeamToolOwnershipSession.Changed +=
                HandleOwnershipChanged;

            GameLanguage.Changed += Refresh;
            TeamToolOwnershipSession.Refresh();
            Refresh();
        }

        private void OnDisable()
        {
            if (previousButton != null)
                previousButton.onClick.RemoveListener(OnPrevious);

            if (nextButton != null)
                nextButton.onClick.RemoveListener(OnNext);

            TeamToolOwnershipSession.Changed -=
                HandleOwnershipChanged;

            GameLanguage.Changed -= Refresh;
            Unsubscribe();
        }

        private void Update()
        {
            if (Time.unscaledTime >= _nextRentalDisplay)
            {
                _nextRentalDisplay = Time.unscaledTime + 1f;
                RefreshRentalTime(GetLocalToolId());
            }
            if (_feedbackClearAt > 0f
                && Time.unscaledTime >= _feedbackClearAt)
            {
                _feedbackClearAt = 0f;

                if (feedbackText != null)
                    feedbackText.text = string.Empty;
            }
        }

        private void ResolveLobbyManager()
        {
            if (lobbyManager == null)
            {
                lobbyManager =
                    FindAnyObjectByType<LobbyManager>();
            }
        }

        private void Subscribe()
        {
            if (lobbyManager == null)
                return;

            lobbyManager.OnRoomUpdated += HandleRoomUpdated;

            lobbyManager.OnSelectionRequestCompleted +=
                HandleSelectionResult;
        }

        private void Unsubscribe()
        {
            if (lobbyManager == null)
                return;

            lobbyManager.OnRoomUpdated -= HandleRoomUpdated;

            lobbyManager.OnSelectionRequestCompleted -=
                HandleSelectionResult;
        }

        private void HandleOwnershipChanged() => Refresh();

        private void HandleRoomUpdated(
            RoomInfoViewModel room)
        {
            _room =
                room ?? new RoomInfoViewModel();

            Refresh();
        }

        private void OnPrevious()
        {
            Cycle(-1);
        }

        private void OnNext()
        {
            Cycle(1);
        }

        private void Cycle(int direction)
        {
            ResolveLobbyManager();

            if (lobbyManager == null)
            {
                ShowFeedback(
                    "NETWORK UNAVAILABLE");
                return;
            }

            if (_room == null || _room.IsReady)
            {
                ShowFeedback(
                    "UNREADY TO CHANGE TOOL");
                return;
            }

            if (!lobbyManager.TryGetLocalPlayerState(
                    out var playerState,
                    false))
            {
                ShowFeedback(
                    "PLAYER NOT AVAILABLE");
                return;
            }

            var toolIds =
                BuildToolIdList(playerState);

            if (toolIds.Count <= 1)
            {
                ShowFeedback(
                    "NO TEAM TOOLS");
                return;
            }

            int current =
                GetLocalToolId();

            int index =
                toolIds.IndexOf(current);

            if (index < 0)
                index = 0;

            index =
                (index + direction)
                % toolIds.Count;

            if (index < 0)
                index += toolIds.Count;

            int requested =
                toolIds[index];

            ShowFeedback(
                "REQUESTING...",
                1f);

            if (!lobbyManager.RequestTool(requested))
            {
                ShowFeedback(
                    "REQUEST REJECTED");
            }
        }

        private static List<int> BuildToolIdList(
            LobbyPlayerState playerState)
        {
            var result =
                new List<int> { 0 };

            if (playerState?.ToolDefinitions == null
                || !TeamToolOwnershipSession.IsLoaded)
            {
                return result;
            }

            foreach (var definition
                     in playerState.ToolDefinitions)
            {
                if (definition == null)
                    continue;

                // First Aid / Medkit is world pickup only.
                if (definition.Id ==
                    LobbyPlayerState.FirstAidKitToolId)
                {
                    continue;
                }

                // Purchasable Team Tools must be owned
                // before they can be selected in Lobby.
                if (!TeamToolOwnershipSession.OwnsTool(
                        definition.Id))
                {
                    continue;
                }

                if (!result.Contains(definition.Id))
                    result.Add(definition.Id);
            }

            return result;
        }

        private int GetLocalToolId()
        {
            if (_room?.Members == null)
                return 0;

            foreach (var member in _room.Members)
            {
                if (member != null && member.IsLocal)
                    return member.ToolId;
            }

            return 0;
        }

        private void Refresh()
        {
            ResolveLobbyManager();

            if (lobbyManager != null)
            {
                _room =
                    lobbyManager.CurrentState
                    ?? new RoomInfoViewModel();
            }

            LobbyPlayerState playerState = null;

            bool hasPlayer =
                lobbyManager != null
                && lobbyManager.TryGetLocalPlayerState(
                    out playerState,
                    false);

            bool hasOwnedTools =
                hasPlayer
                && TeamToolOwnershipSession.IsLoaded
                && BuildToolIdList(playerState).Count > 1;

            bool canChange =
                hasOwnedTools
                && !_room.IsReady
                && lobbyManager.IsInRoom;

            if (previousButton != null)
                previousButton.interactable = canChange;

            if (nextButton != null)
                nextButton.interactable = canChange;

            RefreshValue(
                hasPlayer
                    ? playerState
                    : null);
        }

        private void RefreshValue(
            LobbyPlayerState playerState)
        {
            int toolId =
                GetLocalToolId();
            RefreshRentalTime(toolId);

            if (toolId == 0)
            {
                if (valueText != null)
                {
                    valueText.text =
                        EchoProtocol.Settings.GameLanguage.Choose("Không có", "None");
                }

                if (thumbnail != null)
                {
                    thumbnail.texture = null;
                    thumbnail.color = Color.clear;
                }

                return;
            }

            if (playerState?.ToolDefinitions != null)
            {
                foreach (var definition
                         in playerState.ToolDefinitions)
                {
                    if (definition == null
                        || definition.Id != toolId)
                    {
                        continue;
                    }

                    if (valueText != null)
                    {
                        valueText.text =
                            EchoProtocol.Settings.GameLanguage.TeamToolName(toolId);
                    }

                    RefreshThumbnail(
                        toolId);

                    return;
                }
            }

            if (valueText != null)
            {
                valueText.text =
                    EchoProtocol.Settings.GameLanguage.Choose($"Công cụ {toolId}", $"Tool {toolId}");
            }

            RefreshThumbnail(
                toolId);
        }


        private void RefreshRentalTime(int toolId)
        {
            if (_lastRentalTool != toolId)
            {
                _lastRentalTool = toolId;
                _nextRentalVerification = 0f;
            }
            var expiry = TeamToolShopAssets.TryGetByToolId(toolId, out var item)
                ? TeamToolOwnershipSession.GetExpiry(item.ItemId) : null;
            if (!expiry.HasValue || expiry.Value == DateTimeOffset.MinValue)
            {
                if (_rentalTime != null)
                {
                    _rentalTime.gameObject.SetActive(false);
                    valueText.margin = _toolNameMargin;
                }
                return;
            }

            if (_rentalTime == null && valueText != null)
            {
                var label = new GameObject("ToolRentalTime", typeof(RectTransform), typeof(TextMeshProUGUI));
                var rect = (RectTransform)label.transform;
                rect.SetParent(valueText.transform, false);
                rect.anchorMin = new Vector2(0f, 0f);
                rect.anchorMax = new Vector2(1f, 0f);
                rect.offsetMin = new Vector2(0f, 1f);
                rect.offsetMax = new Vector2(0f, 17f);
                _rentalTime = label.GetComponent<TMP_Text>();
                _rentalTime.font = valueText.font;
                _rentalTime.fontSize = 14f;
                _rentalTime.alignment = TextAlignmentOptions.Center;
                _rentalTime.color = valueText.color;
                _rentalTime.raycastTarget = false;
                _toolNameMargin = valueText.margin;
            }

            var remaining = expiry.Value - DateTimeOffset.UtcNow;
            if (_rentalTime != null)
            {
                valueText.margin = _toolNameMargin + new Vector4(0f, 0f, 0f, 16f);
                _rentalTime.gameObject.SetActive(true);
                _rentalTime.text = remaining > TimeSpan.Zero
                    ? TeamToolOwnershipSession.FormatRemaining(remaining)
                        + GameLanguage.Choose($" · đến {expiry.Value.LocalDateTime:t}", $" · until {expiry.Value.LocalDateTime:t}")
                    : GameLanguage.Choose("Đang xác minh thời hạn", "Checking rental access");
            }

            if (remaining <= TimeSpan.Zero && Time.unscaledTime >= _nextRentalVerification
                && lobbyManager != null && lobbyManager.IsInRoom
                && lobbyManager.TryGetLocalPlayerState(out var state, false) && state != null)
            {
                _nextRentalVerification = Time.unscaledTime + 10f;
                state.RequestLobbyToolVerification();
                TeamToolOwnershipSession.Refresh();
            }
        }

        private void RefreshThumbnail(
            int toolId)
        {
            if (thumbnail == null)
                return;

            if (!TeamToolShopAssets.TryGetByToolId(
                    toolId,
                    out var item))
            {
                thumbnail.texture = null;
                thumbnail.color = Color.clear;
                return;
            }

            thumbnail.texture =
                Resources.Load<Texture2D>(
                    item.ThumbnailResource);

            thumbnail.color =
                thumbnail.texture != null
                    ? Color.white
                    : Color.clear;
        }

        private void HandleSelectionResult(
            LobbySelectionResult result)
        {
            if (result.Kind != LobbySelectionKind.Tool)
                return;

            if (result.Error == LobbySelectionError.ToolEntitlementExpired)
            {
                string name = GameLanguage.TeamToolName(result.RequestedId);
                ShowFeedback(null, 0f);
                GameUIFeedback.Instance.Toast(GameLanguage.Choose(
                    $"{name} đã hết quyền sử dụng. Hãy chọn lại dụng cụ.",
                    $"Access to {name} ended. Choose a tool again."));
            }
            else if (result.Accepted)
            {
                ShowFeedback(
                    "SELECTED",
                    1.5f);
            }
            else
            {
                ShowFeedback(
                    GetErrorMessage(result.Error));
            }

            Refresh();
        }

        private static string GetErrorMessage(
            LobbySelectionError error)
        {
            return error switch
            {
                LobbySelectionError.ToolAlreadyClaimed =>
                    "TOOL ALREADY CLAIMED",

                LobbySelectionError.SelectionLockedWhileReady =>
                    "UNREADY TO CHANGE TOOL",

                LobbySelectionError.InvalidSelection =>
                    "INVALID TOOL",

                LobbySelectionError.OwnershipNotVerified =>
                    EchoProtocol.Settings.GameLanguage.Choose(
                        "KHÔNG XÁC MINH ĐƯỢC QUYỀN SỞ HỮU",
                        "OWNERSHIP COULD NOT BE VERIFIED"),

                LobbySelectionError.NotInputAuthority =>
                    "NO PLAYER AUTHORITY",

                LobbySelectionError.InvalidPlayer =>
                    "PLAYER NOT AVAILABLE",

                _ =>
                    "SELECTION REJECTED"
            };
        }

        private void ShowFeedback(
            string message,
            float duration = 2.5f)
        {
            if (feedbackText == null)
                return;

            feedbackText.text =
                message ?? string.Empty;

            _feedbackClearAt =
                duration > 0f
                    ? Time.unscaledTime + duration
                    : 0f;
        }
    }
}
