using System;
using System.Collections.Generic;
using EchoProtocol.Api;
using EchoProtocol.Auth;
using EchoProtocol.Settings;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace EchoProtocol.UI.MainMenu
{
    [DisallowMultipleComponent]
    internal sealed class EventGiftOverlay : MonoBehaviour
    {
        private const string Endpoint = "/api/player/me/event-gifts";
        private const string AnnouncementsEndpoint = "/api/player/me/announcements";
        private const float PanelWidth = 1440f;
        private const float PanelHeight = 800f;

        [Serializable]
        private sealed class Gift
        {
            public string id, titleVi, titleEn, startsAtUtc, endsAtUtc, state, receiptId;
            public int credits, remaining, version, claimedCredits;
        }

        [Serializable]
        private sealed class ListResponse
        {
            public bool success;
            public Gift[] data;
        }

        [Serializable]
        private sealed class ClaimResponse
        {
            public bool success;
            public ClaimReceipt data;
        }

        [Serializable]
        private sealed class ClaimReceipt
        {
            public string receiptId;
            public int credits;
            public bool alreadyClaimed;
        }

        [Serializable]
        private sealed class Notice
        {
            public string id, titleVi, titleEn, bodyVi, bodyEn, endsAtUtc, eventGiftId;
            public int version;
            public bool isRead, blocksNewMatches;
        }

        [Serializable]
        private sealed class NoticesResponse
        {
            public bool success;
            public Notice[] data;
        }

        [Serializable]
        private sealed class ReadResponse
        {
            public bool success;
        }

        private readonly List<(CanvasGroup Group, float Alpha, bool Interactable, bool Blocks)> _locked = new();
        private Gift[] _gifts = Array.Empty<Gift>();
        private Notice[] _notices = Array.Empty<Notice>();
        private RectTransform _root, _panel;
        private Button _launcher, _noticesTab, _giftsTab, _claim, _receipt, _previous, _next, _reload, _close, _linkedGift;
        private TMP_Text _unreadBadge, _heading, _title, _details, _status, _pageCount;
        private ScrollRect _scroll;
        private GameObject _previousSelection;
        private Uri _portal;
        private Action _onClaimed;
        private string _requestedGiftId;
        private int _selected, _request, _unreadRevision;
        private bool _busy, _showNotices, _unreadPending;
        private float _nextUnreadRefresh;
        private int _unreadCount;
        private Vector2Int _screen;

        public bool IsOpen => _root != null && _root.gameObject.activeSelf;

        public static void Install(Canvas canvas, RectTransform toolbar, string portalUrl, Action onClaimed)
        {
            if (canvas == null || toolbar == null || canvas.GetComponent<EventGiftOverlay>() != null) return;
            var overlay = canvas.gameObject.AddComponent<EventGiftOverlay>();
            overlay._onClaimed = onClaimed;
            if (Uri.TryCreate(portalUrl, UriKind.Absolute, out var portal) &&
                (portal.Scheme == Uri.UriSchemeHttp || portal.Scheme == Uri.UriSchemeHttps))
                overlay._portal = portal;

            overlay._launcher = UtilityBarStyle.EnsureButton(toolbar, "EventInboxButton", SettingsIcon.Bell,
                UtilityBarStyle.InboxOffset);
            EchoProtocol.Audio.GameAudioRuntime.RegisterButton(overlay._launcher);
            var badge = SettingsMenuWidgets.Panel("UnreadBadge", overlay._launcher.transform, 27, 1, 24, 18,
                new Color(.52f, .07f, .09f));
            badge.GetComponent<Image>().raycastTarget = false;
            overlay._unreadBadge = SettingsMenuWidgets.Label("Count", badge, 0, 0, 24, 18, "", 12,
                Color.white, TextAlignmentOptions.Center, true);
            overlay._launcher.onClick.AddListener(overlay.Open);
            overlay.RenderUnreadBadge();
        }

        private void OnEnable() => GameLanguage.Changed += Render;

        private void OnDisable()
        {
            GameLanguage.Changed -= Render;
            Close();
        }

        private void Update()
        {
            if (_launcher != null && _launcher.gameObject.activeInHierarchy
                && AuthSession.IsAuthenticated && !_unreadPending && !_busy && Time.unscaledTime >= _nextUnreadRefresh)
                RefreshUnread();

            if (_root == null || !_root.gameObject.activeSelf) return;
            if (Keyboard.current?.escapeKey.wasPressedThisFrame == true) Close();
            if (_screen.x != Screen.width || _screen.y != Screen.height) Fit();
        }

        private void Open()
        {
            if (!AuthSession.IsAuthenticated || _root != null && _root.gameObject.activeSelf) return;
            if (_root == null) Build();
            ShowPage(true);
            Render();
            _root.SetAsLastSibling();
            _root.gameObject.SetActive(true);
            foreach (Transform child in transform)
            {
                if (child == _root) continue;
                var group = child.GetComponent<CanvasGroup>() ?? child.gameObject.AddComponent<CanvasGroup>();
                _locked.Add((group, group.alpha, group.interactable, group.blocksRaycasts));
                group.alpha = 0f;
                group.interactable = group.blocksRaycasts = false;
            }
            _previousSelection = EventSystem.current?.currentSelectedGameObject;
            EventSystem.current?.SetSelectedGameObject(_close.gameObject);
            Fit();
            Load();
        }

        private void SwitchTab(bool showNotices)
        {
            if (_busy || _showNotices == showNotices) return;
            ShowTab(showNotices);
        }

        private void ShowTab(bool showNotices)
        {
            _selected = 0;
            ShowPage(showNotices);
            Fit();
            Load();
        }

        private void ShowPage(bool showNotices)
        {
            _showNotices = showNotices;
            _noticesTab.GetComponent<HorrorFrameGraphic>().Configure(
                showNotices ? IndustrialUiStyle.Blood : SettingsMenuWidgets.Ink, showNotices);
            _giftsTab.GetComponent<HorrorFrameGraphic>().Configure(
                showNotices ? SettingsMenuWidgets.Ink : IndustrialUiStyle.Blood, !showNotices);
            _receipt.gameObject.SetActive(!showNotices);
            _linkedGift.gameObject.SetActive(false);
            _scroll.verticalNormalizedPosition = 1f;
        }

        private void Close()
        {
            if (_root == null || !_root.gameObject.activeSelf) return;
            _request++;
            _busy = false;
            _gifts = Array.Empty<Gift>();
            _notices = Array.Empty<Notice>();
            _requestedGiftId = null;
            _selected = 0;
            _root.gameObject.SetActive(false);
            foreach (var (group, alpha, interactable, blocks) in _locked)
            {
                if (group == null) continue;
                group.alpha = alpha;
                group.interactable = interactable;
                group.blocksRaycasts = blocks;
            }
            _locked.Clear();
            if (_previousSelection != null && _previousSelection.activeInHierarchy)
                EventSystem.current?.SetSelectedGameObject(_previousSelection);
        }

        private void Build()
        {
            _root = SettingsMenuWidgets.Panel("EventGiftOverlay", transform, 0, 0, 0, 0, new Color(.015f, .018f, .02f));
            SettingsMenuWidgets.Stretch(_root);

            _panel = SettingsMenuWidgets.Panel("InboxDossier", _root, 0, 0, PanelWidth, PanelHeight,
                new Color(.08f, .09f, .09f));
            _panel.anchorMin = _panel.anchorMax = _panel.pivot = new Vector2(.5f, .5f);
            _panel.anchoredPosition = Vector2.zero;
            var visuals = Resources.Load<LeaderboardArchiveVisuals>("LeaderboardArchive/Visuals");
            if (visuals != null && visuals.dossierMetal != null)
            {
                var surface = _panel.GetComponent<Image>();
                surface.sprite = visuals.dossierMetal;
                surface.color = Color.white;
            }
            var border = _panel.gameObject.AddComponent<Outline>();
            border.effectColor = new Color(.42f, .27f, .23f, 1f);
            border.effectDistance = new Vector2(2f, -2f);
            SettingsMenuWidgets.Panel("TopRule", _panel, 0, 0, PanelWidth, 3, IndustrialUiStyle.Blood)
                .GetComponent<Image>().raycastTarget = false;
            _heading = SettingsMenuWidgets.Label("ScreenHeading", _panel, 290, 24, 860, 68, "", 44,
                SettingsMenuWidgets.Accent, TextAlignmentOptions.Center);
            _close = SettingsMenuWidgets.Button("Close", _panel, 1330, 35, 58, 52, "×", fontSize: 32);
            SettingsMenuWidgets.Line("HeaderRule", _panel, 52, 108, 1336);

            _noticesTab = SettingsMenuWidgets.Button("NoticesTab", _panel, 52, 136, 662, 58, "", fontSize: 25);
            _giftsTab = SettingsMenuWidgets.Button("GiftsTab", _panel, 726, 136, 662, 58, "", fontSize: 25);
            _noticesTab.onClick.AddListener(() => SwitchTab(true));
            _giftsTab.onClick.AddListener(() => SwitchTab(false));

            var body = SettingsMenuWidgets.Panel("MessageCard", _panel, 52, 222, 1336, 423,
                new Color(.026f, .025f, .025f, .97f));
            _title = SettingsMenuWidgets.Label("MessageTitle", body, 32, 25, 1272, 86, "", 34,
                SettingsMenuWidgets.Accent, bold: true);
            _title.textWrappingMode = TextWrappingModes.Normal;
            _title.richText = false;

            var viewport = SettingsMenuWidgets.Panel("MessageViewport", body, 32, 119, 1272, 270, Color.clear);
            viewport.gameObject.AddComponent<RectMask2D>();
            _scroll = viewport.gameObject.AddComponent<ScrollRect>();
            _scroll.viewport = viewport;
            _scroll.horizontal = false;
            _scroll.movementType = ScrollRect.MovementType.Clamped;
            _details = SettingsMenuWidgets.Label("MessageBody", viewport, 0, 0, 1272, 0, "", 28,
                align: TextAlignmentOptions.TopLeft);
            _details.textWrappingMode = TextWrappingModes.Normal;
            _details.overflowMode = TextOverflowModes.Overflow;
            _details.richText = false;
            _details.rectTransform.anchorMax = Vector2.one;
            _details.rectTransform.sizeDelta = Vector2.zero;
            _details.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            _scroll.content = _details.rectTransform;

            _status = SettingsMenuWidgets.Label("Status", _panel, 52, 657, 1336, 34, "", 23, SettingsMenuWidgets.Muted);
            SettingsMenuWidgets.Line("FooterRule", _panel, 52, 703, 1336);
            _previous = SettingsMenuWidgets.Button("Previous", _panel, 52, 720, 56, 48, "‹", fontSize: 26);
            _pageCount = SettingsMenuWidgets.Label("PageCount", _panel, 118, 720, 88, 48, "", 21,
                SettingsMenuWidgets.Muted, TextAlignmentOptions.Center);
            _next = SettingsMenuWidgets.Button("Next", _panel, 216, 720, 56, 48, "›", fontSize: 26);
            _reload = SettingsMenuWidgets.Button("Reload", _panel, 292, 720, 150, 48, "", fontSize: 21);
            _claim = SettingsMenuWidgets.Button("Claim", _panel, 1110, 720, 278, 48, "", true, 24);
            _receipt = SettingsMenuWidgets.Button("Receipt", _panel, 854, 720, 236, 48, "", fontSize: 22);
            _linkedGift = SettingsMenuWidgets.Button("LinkedGift", _panel, 854, 720, 236, 48, "", fontSize: 22);
            _previous.onClick.AddListener(() => Move(-1));
            _next.onClick.AddListener(() => Move(1));
            _reload.onClick.AddListener(Load);
            _claim.onClick.AddListener(() =>
            {
                if (_showNotices) MarkRead();
                else Claim();
            });
            _receipt.onClick.AddListener(OpenReceipt);
            _linkedGift.onClick.AddListener(OpenLinkedGift);
            _close.onClick.AddListener(Close);
        }

        private void Fit()
        {
            _screen = new Vector2Int(Screen.width, Screen.height);
            _panel.localScale = Vector3.one * Mathf.Clamp(
                Mathf.Min(_root.rect.width * .92f / PanelWidth, _root.rect.height * .91f / PanelHeight), .08f, 2f);
        }

        private Gift Selected => _selected < _gifts.Length ? _gifts[_selected] : null;

        private Notice SelectedNotice => _selected < _notices.Length ? _notices[_selected] : null;

        private void Move(int offset)
        {
            _selected = Mathf.Clamp(_selected + offset, 0, (_showNotices ? _notices.Length : _gifts.Length) - 1);
            _status.text = "";
            _scroll.verticalNormalizedPosition = 1f;
            Render();
        }

        private void Load()
        {
            if (_showNotices)
            {
                LoadNotices();
                return;
            }
            var client = AuthRuntime.EnsureExists()?.Client;
            if (client == null) { _status.text = L("Không thể kết nối.", "Unable to connect."); return; }
            var selectedId = _requestedGiftId ?? Selected?.id;
            int request = ++_request;
            var account = AuthSession.CurrentUserId;
            _busy = true;
            _status.text = L("Đang tải quà sự kiện…", "Loading event gifts…");
            Render();
            client.GetJson<ListResponse>(Endpoint, true, result =>
            {
                if (this == null || request != _request || account != AuthSession.CurrentUserId) return;
                _busy = false;
                if (result.IsSuccess && result.Data?.success == true)
                {
                    _gifts = result.Data.data ?? Array.Empty<Gift>();
                    var index = Array.FindIndex(_gifts, gift => gift.id == selectedId);
                    bool missingLinkedGift = _requestedGiftId != null && index < 0;
                    _selected = missingLinkedGift ? _gifts.Length : Mathf.Max(0, index);
                    _status.text = missingLinkedGift
                        ? L("Quà liên kết hiện đã đóng.", "The linked gift is closed.") : "";
                    _requestedGiftId = null;
                }
                else
                    _status.text = L("Không tải được quà. Bấm Tải lại.", "Could not load gifts. Select Reload.");
                Render();
            });
        }

        private void Claim()
        {
            var gift = Selected;
            var client = AuthRuntime.EnsureExists()?.Client;
            if (_busy || gift == null || gift.state != "OPEN" || !string.IsNullOrEmpty(gift.receiptId) ||
                client == null || !Guid.TryParse(gift.id, out var id)) return;

            var account = AuthSession.CurrentUserId;
            int request = ++_request;
            _busy = true;
            _status.text = L("Đang xác nhận…", "Confirming…");
            Render();
            client.PostRawJson<ClaimResponse>($"{Endpoint}/{id:D}/claim",
                Newtonsoft.Json.JsonConvert.SerializeObject(new { expectedVersion = gift.version }), true, result =>
                {
                    if (this == null || account != AuthSession.CurrentUserId) return;
                    var receipt = result.IsSuccess && result.Data?.success == true ? result.Data.data : null;
                    if (receipt != null) _onClaimed?.Invoke();
                    if (request != _request) return;
                    _busy = false;
                    if (receipt != null)
                    {
                        gift.receiptId = receipt.receiptId;
                        gift.claimedCredits = receipt.credits;
                        if (!receipt.alreadyClaimed) gift.remaining = Mathf.Max(0, gift.remaining - 1);
                        _status.text = receipt.alreadyClaimed
                            ? L("Quà này đã được nhận.", "This gift was already claimed.")
                            : L($"+{receipt.credits:N0} Credits vào ví", $"+{receipt.credits:N0} Credits added");
                    }
                    else
                    {
                        _status.text = result.ErrorCode switch
                        {
                            "EVENT_GIFT_SOLD_OUT" => L("Quà đã hết suất.", "This gift is sold out."),
                            "EVENT_GIFT_NOT_OPEN" => L("Đợt phát quà hiện đã đóng.", "This gift is currently closed."),
                            "EVENT_GIFT_CHANGED" => L("Thông tin quà đã đổi. Bấm Tải lại.", "The gift changed. Select Reload."),
                            _ => L("Chưa xác nhận được lượt nhận. Hãy thử lại.", "Claim could not be confirmed. Please retry.")
                        };
                        if (result.ErrorCode == "EVENT_GIFT_SOLD_OUT") { gift.remaining = 0; gift.state = "SOLD_OUT"; }
                        if (result.ErrorCode is "EVENT_GIFT_NOT_OPEN" or "EVENT_GIFT_CHANGED") gift.state = "UNAVAILABLE";
                    }
                    Render();
                });
        }

        private void RefreshUnread()
        {
            _nextUnreadRefresh = Time.unscaledTime + 30f;
            var client = AuthRuntime.EnsureExists()?.Client;
            if (client == null) return;
            _unreadPending = true;
            string account = AuthSession.CurrentUserId;
            int revision = _unreadRevision;
            client.GetJson<NoticesResponse>(AnnouncementsEndpoint, true, result =>
            {
                if (this == null) return;
                _unreadPending = false;
                if (revision != _unreadRevision || account != AuthSession.CurrentUserId
                    || !result.IsSuccess || result.Data?.success != true) return;
                UpdateUnread(result.Data.data);
            });
        }

        private void UpdateUnread(Notice[] notices)
        {
            _unreadRevision++;
            _unreadCount = notices == null ? 0 : Array.FindAll(notices, notice => notice != null && !notice.isRead).Length;
            RenderUnreadBadge();
        }

        private void RenderUnreadBadge()
        {
            if (_unreadBadge == null) return;
            _unreadBadge.transform.parent.gameObject.SetActive(_unreadCount > 0);
            _unreadBadge.text = _unreadCount > 99 ? "99+" : _unreadCount.ToString();
        }

        private void LoadNotices()
        {
            var client = AuthRuntime.EnsureExists()?.Client;
            if (client == null) { _status.text = L("Không thể kết nối.", "Unable to connect."); return; }
            var selectedId = SelectedNotice?.id;
            var account = AuthSession.CurrentUserId;
            int request = ++_request;
            _busy = true;
            _status.text = L("Đang tải thông báo…", "Loading announcements…");
            RenderNotices();
            client.GetJson<NoticesResponse>(AnnouncementsEndpoint, true, result =>
            {
                if (this == null || request != _request || account != AuthSession.CurrentUserId) return;
                _busy = false;
                if (result.IsSuccess && result.Data?.success == true)
                {
                    _notices = result.Data.data ?? Array.Empty<Notice>();
                    UpdateUnread(_notices);
                    _selected = Mathf.Max(0, Array.FindIndex(_notices, item => item.id == selectedId));
                    _status.text = "";
                }
                else _status.text = L("Không tải được thông báo. Bấm Tải lại.", "Could not load announcements. Select Reload.");
                RenderNotices();
            });
        }

        private void MarkRead()
        {
            var notice = SelectedNotice;
            var client = AuthRuntime.EnsureExists()?.Client;
            if (_busy || notice == null || notice.isRead || client == null || !Guid.TryParse(notice.id, out var id)) return;
            var account = AuthSession.CurrentUserId;
            int request = ++_request;
            _busy = true;
            RenderNotices();
            client.PostRawJson<ReadResponse>($"{AnnouncementsEndpoint}/{id:D}/read",
                Newtonsoft.Json.JsonConvert.SerializeObject(new { expectedVersion = notice.version }), true, result =>
                {
                    if (this == null || account != AuthSession.CurrentUserId) return;
                    if (result.IsSuccess && result.Data?.success == true)
                    {
                        notice.isRead = true;
                        if (Array.IndexOf(_notices, notice) >= 0) UpdateUnread(_notices);
                        else
                        {
                            _unreadRevision++;
                            _nextUnreadRefresh = Time.unscaledTime;
                        }
                    }
                    if (request != _request) return;
                    _busy = false;
                    if (notice.isRead) _status.text = "";
                    else _status.text = L("Chưa lưu được. Bấm Tải lại rồi thử lại.", "Could not save. Reload and try again.");
                    RenderNotices();
                });
        }

        private void RenderNotices()
        {
            var notice = SelectedNotice;
            _title.text = notice == null ? L("Chưa có thông báo", "No announcements") : L(notice.titleVi, notice.titleEn);
            _details.text = notice == null ? "" : L(notice.bodyVi, notice.bodyEn) + (notice.blocksNewMatches
                ? "\n\n" + L($"Tạm khóa tạo phòng và bắt đầu trận đến {LocalTime(notice.endsAtUtc)}.",
                    $"Room creation and match starts are paused until {LocalTime(notice.endsAtUtc)}.") : "");
            _previous.interactable = !_busy && _selected > 0;
            _next.interactable = !_busy && _selected + 1 < _notices.Length;
            _reload.interactable = !_busy;
            _claim.interactable = !_busy && notice != null && !notice.isRead;
            _linkedGift.gameObject.SetActive(Guid.TryParse(notice?.eventGiftId, out _));
            _linkedGift.interactable = !_busy;
            Caption(_linkedGift, L("Xem quà", "View gift"));
            Caption(_reload, L("Tải lại", "Reload"));
            Caption(_claim, notice?.isRead == true ? L("Đã đọc", "Read") : L("Đánh dấu đã đọc", "Mark as read"));
            _claim.gameObject.SetActive(notice != null);
            RenderPager(_notices.Length);
        }

        private void OpenLinkedGift()
        {
            var notice = SelectedNotice;
            if (_busy || !Guid.TryParse(notice?.eventGiftId, out _)) return;

            if (!notice.isRead) MarkRead();
            _requestedGiftId = notice.eventGiftId;
            EventSystem.current?.SetSelectedGameObject(_close.gameObject);
            ShowTab(false);
        }

        private void OpenReceipt()
        {
            if (_portal != null && Guid.TryParse(Selected?.receiptId, out var receipt))
                Application.OpenURL(new Uri(_portal, $"/wallet/ledger/{receipt:D}").AbsoluteUri);
        }

        private void Render()
        {
            if (_root == null) return;
            _heading.text = L("HỘP THƯ", "INBOX");
            Caption(_noticesTab, L("THÔNG BÁO", "ANNOUNCEMENTS"));
            Caption(_giftsTab, L("QUÀ SỰ KIỆN", "EVENT GIFTS"));
            if (_showNotices)
            {
                RenderNotices();
                return;
            }
            var gift = Selected;
            bool claimed = !string.IsNullOrEmpty(gift?.receiptId);
            _title.text = gift == null ? L("Chưa có đợt phát quà", "No event gifts available") : L(gift.titleVi, gift.titleEn);
            _details.text = gift == null ? "" :
                (claimed ? L($"Đã nhận {gift.claimedCredits:N0} Credits", $"Received {gift.claimedCredits:N0} Credits")
                    : L($"{gift.credits:N0} Credits · Còn {gift.remaining:N0} suất", $"{gift.credits:N0} Credits · {gift.remaining:N0} left"))
                + "\n" + L($"Mở {LocalTime(gift.startsAtUtc)} · Đến {LocalTime(gift.endsAtUtc)}",
                    $"Opens {LocalTime(gift.startsAtUtc)} · Ends {LocalTime(gift.endsAtUtc)}");
            _previous.interactable = !_busy && _selected > 0;
            _next.interactable = !_busy && _selected + 1 < _gifts.Length;
            _reload.interactable = !_busy;
            _claim.interactable = !_busy && !claimed && gift?.state == "OPEN" && gift.remaining > 0;
            _receipt.interactable = !_busy && claimed && _portal != null;
            Caption(_reload, L("Tải lại", "Reload"));
            Caption(_claim, claimed ? L("Đã nhận", "Claimed") : gift?.state switch
            {
                "UPCOMING" => L("Sắp mở", "Upcoming"),
                "SOLD_OUT" => L("Hết suất", "Sold out"),
                "OPEN" => L("Nhận quà", "Claim"),
                _ => L("Chưa mở", "Unavailable")
            });
            Caption(_receipt, L("Xem biên nhận", "View receipt"));
            _claim.gameObject.SetActive(gift != null);
            _receipt.gameObject.SetActive(claimed && _portal != null);
            RenderPager(_gifts.Length);
        }

        private void RenderPager(int count)
        {
            _pageCount.text = count == 0 ? "" : $"{_selected + 1} / {count}";
            _previous.gameObject.SetActive(count > 1);
            _next.gameObject.SetActive(count > 1);
        }

        private static void Caption(Button button, string value) => button.GetComponentInChildren<TMP_Text>(true).text = value;
        private static string L(string vi, string en) => GameLanguage.Choose(vi, en);
        private static string LocalTime(string utc) => DateTimeOffset.TryParse(utc, out var date)
            ? date.LocalDateTime.ToString(L("dd/MM/yyyy HH:mm", "MMM d, yyyy HH:mm"),
                System.Globalization.CultureInfo.GetCultureInfo(L("vi-VN", "en-US")))
            : "—";
    }
}
