using System;
using System.Collections.Generic;
using System.Globalization;
using EchoProtocol.Api;
using EchoProtocol.Auth;
using EchoProtocol.Settings;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace EchoProtocol.UI.MainMenu
{
  public sealed partial class UtilityProfileOverlay
  {
    private const string WalletEndpoint = "/api/player/me/wallet/transactions";
    private const int RecordsPerPage = 6;

    [Serializable] private sealed class RecordsReply<T> { public bool success; public T data; }
    [Serializable] private sealed class WalletPage { public WalletRecord[] items; public int totalPages; }
    [Serializable] private sealed class WalletReceipt { public WalletRecord entry; }
    [Serializable] private sealed class WalletRecord
    {
      public string id, type, itemName, eventGiftTitle, createdAtUtc;
      public int amount, balanceBefore, balanceAfter;
      public PurchaseRecord purchase;
    }
    [Serializable] private sealed class PurchaseRecord { public string itemName, expiresAtUtc; }
    [Serializable] private sealed class AccountInventory { public OwnedRecord[] items; }
    [Serializable] private sealed class OwnedRecord
    {
      public string itemName, category, source, acquiredAtUtc, expiresAtUtc, walletTransactionId;
      public bool isUsable;
    }

    private RectTransform _recordsRoot, _recordsPanel;
    private TMP_Text _recordsTitle, _recordsMessage, _recordsPageLabel;
    private Button _recordsBack, _recordsReload, _recordsPrevious, _recordsNext;
    private readonly Button[] _recordButtons = new Button[RecordsPerPage];
    private readonly TMP_Text[] _recordNames = new TMP_Text[RecordsPerPage];
    private readonly TMP_Text[] _recordMeta = new TMP_Text[RecordsPerPage];
    private readonly string[] _recordReceiptIds = new string[RecordsPerPage];
    private WalletRecord[] _walletRecords = Array.Empty<WalletRecord>();
    private OwnedRecord[] _ownedRecords = Array.Empty<OwnedRecord>();
    private WalletRecord _shownReceipt;
    private string _recordsAccount, _receiptId;
    private int _recordsPage, _recordsPageCount, _recordsRequest;
    private bool _showPurchased, _recordsLoading, _recordsFailed;

    private bool AccountRecordsOpen => _recordsRoot != null && _recordsRoot.gameObject.activeSelf;

    private void BuildAccountRecords()
    {
      _recordsRoot = SettingsMenuWidgets.Panel("AccountRecordsOverlay", _root, 0, 0, 0, 0,
        new Color(.015f, .018f, .02f));
      SettingsMenuWidgets.Stretch(_recordsRoot);
      _recordsPanel = SettingsMenuWidgets.Panel("AccountRecordsPanel", _recordsRoot, 0, 0, 1100, 640,
        new Color(.07f, .065f, .063f));
      _recordsPanel.anchorMin = _recordsPanel.anchorMax = _recordsPanel.pivot = new Vector2(.5f, .5f);
      _recordsPanel.anchoredPosition = Vector2.zero;
      var surface = _recordsPanel.GetComponent<Image>();
      var texture = Resources.Load<LeaderboardArchiveVisuals>("LeaderboardArchive/Visuals")?.dossierMetal;
      if (texture != null)
      {
        surface.sprite = texture;
        surface.color = Color.white;
      }

      _recordsTitle = SettingsMenuWidgets.Label("Heading", _recordsPanel, 40, 14, 1020, 72, "", 34,
        SettingsMenuWidgets.Accent, TextAlignmentOptions.Center, true);
      _recordsTitle.overflowMode = TextOverflowModes.Overflow;
      SettingsMenuWidgets.Line("HeaderRule", _recordsPanel, 40, 91, 1020);
      _recordsMessage = SettingsMenuWidgets.Label("Message", _recordsPanel, 58, 125, 984, 380, "", 25,
        align: TextAlignmentOptions.TopLeft);
      _recordsMessage.textWrappingMode = TextWrappingModes.Normal;
      _recordsMessage.richText = false;

      for (int i = 0; i < RecordsPerPage; i++)
      {
        int index = i;
        var row = _recordButtons[i] = SettingsMenuWidgets.Button($"Record{i}", _recordsPanel, 40, 110 + i * 71, 1020, 63, "");
        _recordNames[i] = SettingsMenuWidgets.Label("Name", row.transform, 17, -1, 980, 41, "", 22, bold: true);
        _recordMeta[i] = SettingsMenuWidgets.Label("Details", row.transform, 17, 29, 986, 34, "", 18, SettingsMenuWidgets.Muted);
        _recordNames[i].richText = _recordMeta[i].richText = false;
        _recordNames[i].enableAutoSizing = _recordMeta[i].enableAutoSizing = true;
        _recordNames[i].fontSizeMin = _recordMeta[i].fontSizeMin = 14f;
        _recordNames[i].fontSizeMax = 22f;
        _recordMeta[i].fontSizeMax = 18f;
        row.onClick.AddListener(() =>
        {
          if (Guid.TryParse(_recordReceiptIds[index], out var id))
          {
            _receiptId = id.ToString("D");
            LoadAccountRecords();
          }
        });
      }

      SettingsMenuWidgets.Line("FooterRule", _recordsPanel, 40, 547, 1020);
      _recordsBack = SettingsMenuWidgets.Button("Back", _recordsPanel, 40, 570, 200, 42, "");
      _recordsReload = SettingsMenuWidgets.Button("Reload", _recordsPanel, 256, 570, 150, 42, "");
      _recordsPrevious = SettingsMenuWidgets.Button("Previous", _recordsPanel, 830, 570, 52, 42, "‹");
      _recordsPageLabel = SettingsMenuWidgets.Label("Page", _recordsPanel, 886, 570, 112, 42, "", 20,
        align: TextAlignmentOptions.Center);
      _recordsNext = SettingsMenuWidgets.Button("Next", _recordsPanel, 1008, 570, 52, 42, "›");
      _recordsBack.onClick.AddListener(BackFromAccountRecords);
      _recordsReload.onClick.AddListener(LoadAccountRecords);
      _recordsPrevious.onClick.AddListener(() => ChangeRecordsPage(-1));
      _recordsNext.onClick.AddListener(() => ChangeRecordsPage(1));
      _recordsRoot.gameObject.SetActive(false);
    }

    private void FitAccountRecords(float width, float height)
    {
      if (_recordsPanel == null) return;
      _recordsPanel.anchorMin = _recordsPanel.anchorMax = _panel.anchorMin;
      _recordsPanel.localScale = Vector3.one * Mathf.Min(width / 1200f, height / 710f);
    }

    private void OpenAccountRecords(bool purchased)
    {
      if (!AuthSession.IsAuthenticated || AccountRecordsOpen) return;
      if (_recordsRoot == null) BuildAccountRecords();

      _showPurchased = purchased;
      _recordsAccount = AuthSession.CurrentUserId;
      _recordsPage = _recordsPageCount = 1;
      _recordsRoot.SetAsLastSibling();
      _recordsRoot.gameObject.SetActive(true);
      _profilePanelInput.interactable = _profilePanelInput.blocksRaycasts = false;
      EventSystem.current?.SetSelectedGameObject(_recordsBack.gameObject);
      UpdateLayout();
      LoadAccountRecords();
    }

    private void CloseAccountRecords()
    {
      if (!AccountRecordsOpen) return;
      _recordsRequest++;
      _recordsRoot.gameObject.SetActive(false);
      _profilePanelInput.interactable = _profilePanelInput.blocksRaycasts = true;
      _recordsAccount = _receiptId = null;
      _shownReceipt = null;
      _walletRecords = Array.Empty<WalletRecord>();
      _ownedRecords = Array.Empty<OwnedRecord>();
    }

    private void BackFromAccountRecords()
    {
      if (_receiptId != null)
      {
        _recordsRequest++;
        _receiptId = null;
        _shownReceipt = null;
        _recordsLoading = _recordsFailed = false;
        RenderAccountRecords();
        return;
      }

      CloseAccountRecords();
      EventSystem.current?.SetSelectedGameObject((_showPurchased ? _purchasedInventory : _walletHistory).gameObject);
    }

    private void ChangeRecordsPage(int offset)
    {
      if (_recordsLoading || _receiptId != null) return;
      int page = Mathf.Clamp(_recordsPage + offset, 1, _recordsPageCount);
      if (page == _recordsPage) return;
      _recordsPage = page;
      if (_showPurchased) RenderAccountRecords();
      else LoadAccountRecords();
    }

    private void LoadAccountRecords()
    {
      if (!AccountRecordsOpen || !AuthSession.IsAuthenticated || _recordsAccount != AuthSession.CurrentUserId)
      {
        CloseAccountRecords();
        return;
      }

      int request = ++_recordsRequest;
      _recordsLoading = true;
      _recordsFailed = false;
      RenderAccountRecords();
      var client = AuthRuntime.EnsureExists()?.Client;
      if (client == null)
      {
        CompleteAccountLoad(request, false);
        return;
      }

      if (_receiptId != null)
        client.GetJson<RecordsReply<WalletReceipt>>($"{WalletEndpoint}/{_receiptId}", true, result =>
        {
          if (!IsCurrentRecordsRequest(request)) return;
          _shownReceipt = result.IsSuccess && result.Data?.success == true ? result.Data.data?.entry : null;
          CompleteAccountLoad(request, _shownReceipt != null);
        });
      else if (_showPurchased)
        client.GetJson<RecordsReply<AccountInventory>>(ApiEndpoints.InventoryMe, true, result =>
        {
          if (!IsCurrentRecordsRequest(request)) return;
          var items = result.IsSuccess && result.Data?.success == true ? result.Data.data?.items : null;
          if (items != null)
          {
            var owned = new List<OwnedRecord>();
            foreach (var item in items)
              if (item?.source is "PURCHASE" or "PAYMENT") owned.Add(item);
            _ownedRecords = owned.ToArray();
            _recordsPageCount = Mathf.Max(1, Mathf.CeilToInt(_ownedRecords.Length / (float)RecordsPerPage));
            _recordsPage = Mathf.Min(_recordsPage, _recordsPageCount);
          }
          CompleteAccountLoad(request, items != null);
        });
      else
        client.GetJson<RecordsReply<WalletPage>>($"{WalletEndpoint}?page={_recordsPage}&pageSize={RecordsPerPage}", true, result =>
        {
          if (!IsCurrentRecordsRequest(request)) return;
          var page = result.IsSuccess && result.Data?.success == true ? result.Data.data : null;
          if (page != null)
          {
            _recordsPageCount = Mathf.Max(1, page.totalPages);
            if (_recordsPage > _recordsPageCount)
            {
              _recordsPage = _recordsPageCount;
              LoadAccountRecords();
              return;
            }
            _walletRecords = page.items ?? Array.Empty<WalletRecord>();
          }
          CompleteAccountLoad(request, page != null);
        });
    }

    private bool IsCurrentRecordsRequest(int request) => this != null && AccountRecordsOpen
      && request == _recordsRequest && _recordsAccount == AuthSession.CurrentUserId;

    private void CompleteAccountLoad(int request, bool success)
    {
      if (!IsCurrentRecordsRequest(request)) return;
      _recordsLoading = false;
      _recordsFailed = !success;
      RenderAccountRecords();
    }

    private void RenderAccountRecords()
    {
      bool detail = _receiptId != null;
      int offset = _showPurchased ? (_recordsPage - 1) * RecordsPerPage : 0;
      bool visible = !_recordsLoading && !_recordsFailed && !detail;
      int length = _showPurchased ? _ownedRecords.Length : _walletRecords.Length;
      _recordsTitle.text = detail ? GameLanguage.Choose("CHI TIẾT GIAO DỊCH", "TRANSACTION DETAILS")
        : _showPurchased ? GameLanguage.Choose("VẬT PHẨM ĐÃ MUA", "PURCHASED ITEMS")
        : GameLanguage.Choose("LỊCH SỬ CREDITS", "CREDIT HISTORY");
      SetRecordCaption(_recordsBack, GameLanguage.Choose("Quay lại", "Back"));
      SetRecordCaption(_recordsReload, GameLanguage.Choose("Tải lại", "Reload"));
      _recordsReload.interactable = !_recordsLoading;
      _recordsPrevious.gameObject.SetActive(visible && _recordsPageCount > 1);
      _recordsNext.gameObject.SetActive(visible && _recordsPageCount > 1);
      _recordsPrevious.interactable = visible && _recordsPage > 1;
      _recordsNext.interactable = visible && _recordsPage < _recordsPageCount;
      _recordsPageLabel.text = visible && length > 0 ? $"{_recordsPage} / {_recordsPageCount}" : "";
      _recordsMessage.text = _recordsLoading ? GameLanguage.Choose("Đang tải…", "Loading…")
        : _recordsFailed ? GameLanguage.Choose("Không tải được dữ liệu. Bấm Tải lại để thử lại.", "Could not load records. Select Reload to retry.")
        : detail && _shownReceipt != null ? ReceiptDescription(_shownReceipt)
        : length == 0 ? (_showPurchased ? GameLanguage.Choose("Chưa có vật phẩm đã mua.", "No purchased items yet.")
          : GameLanguage.Choose("Chưa có giao dịch Credits.", "No Credits transactions yet.")) : "";

      for (int i = 0; i < RecordsPerPage; i++)
      {
        int index = offset + i;
        _recordButtons[i].gameObject.SetActive(visible && index < length);
        if (!visible || index >= length) continue;

        if (_showPurchased)
        {
          var item = _ownedRecords[index];
          _recordNames[i].text = GameLanguage.Translate(item.itemName);
          _recordMeta[i].text = $"{RecordCategory(item.category)} · {RecordDate(item.acquiredAtUtc)}";
          if (!string.IsNullOrEmpty(item.expiresAtUtc))
            _recordMeta[i].text += " · " + (item.isUsable ? GameLanguage.Choose("Dùng đến", "Access until")
              : GameLanguage.Choose("Đã hết hạn", "Expired")) + " " + RecordDate(item.expiresAtUtc);
          _recordReceiptIds[i] = item.walletTransactionId;
        }
        else
        {
          var entry = _walletRecords[index];
          string name = WalletRecordName(entry);
          _recordNames[i].text = $"{name}   ·   {CreditDelta(entry.amount)} Credits";
          _recordMeta[i].text = $"{RecordDate(entry.createdAtUtc)} · "
            + GameLanguage.Choose($"Số dư sau {entry.balanceAfter:N0} Credits", $"Balance after {entry.balanceAfter:N0} Credits");
          _recordReceiptIds[i] = entry.id;
        }
        _recordButtons[i].interactable = Guid.TryParse(_recordReceiptIds[i], out _);
      }
    }

    private static string ReceiptDescription(WalletRecord entry)
    {
      string description = $"{WalletRecordName(entry)}\n{RecordDate(entry.createdAtUtc)}\n\n"
        + GameLanguage.Choose("Thay đổi", "Change") + $"   {CreditDelta(entry.amount)} Credits\n"
        + GameLanguage.Choose("Số dư trước → sau", "Balance before → after") + $"   {entry.balanceBefore:N0} → {entry.balanceAfter:N0} Credits";
      if (!string.IsNullOrEmpty(entry.purchase?.expiresAtUtc))
        description += "\n\n" + GameLanguage.Choose("Hạn sử dụng khi mua", "Expiry at purchase") + "   " + RecordDate(entry.purchase.expiresAtUtc);
      return description;
    }

    private static string WalletRecordName(WalletRecord entry)
    {
      string name = entry.itemName ?? entry.purchase?.itemName ?? entry.eventGiftTitle;
      if (!string.IsNullOrWhiteSpace(name)) return GameLanguage.Translate(name);

      return entry.type switch
      {
        "PURCHASE" => GameLanguage.Choose("Mua vật phẩm", "Item purchase"),
        "MATCH_REWARD" => GameLanguage.Choose("Thưởng trận", "Match reward"),
        "PAYMENT_FULFILLMENT" => GameLanguage.Choose("Nạp Credits", "Credits top-up"),
        "ADMIN_GRANT" => GameLanguage.Choose("Credits do quản trị cấp", "Admin Credits grant"),
        "EVENT_GIFT" => GameLanguage.Choose("Quà sự kiện", "Event gift"),
        _ => GameLanguage.Choose("Giao dịch Credits", "Credits transaction")
      };
    }

    private static string RecordCategory(string category) => category switch
    {
      "CHARACTER" => GameLanguage.Choose("Nhân vật", "Character"),
      "CHARACTER_OUTFIT" => GameLanguage.Choose("Trang phục", "Outfit"),
      "PET" => GameLanguage.Choose("Thú cưng", "Pet"),
      "PET_SKIN" => GameLanguage.Choose("Ngoại hình thú cưng", "Pet skin"),
      "TEAM_TOOL" => GameLanguage.Choose("Dụng cụ đội", "Team tool"),
      _ => GameLanguage.Choose("Vật phẩm", "Item")
    };

    private static string CreditDelta(int amount) => amount.ToString("+#,0;-#,0;0");
    private static string RecordDate(string utc) => DateTimeOffset.TryParse(utc, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date)
      ? date.LocalDateTime.ToString(GameLanguage.Choose("dd/MM/yyyy HH:mm", "MMM d, yyyy HH:mm"),
          CultureInfo.GetCultureInfo(GameLanguage.Choose("vi-VN", "en-US"))) : "—";
    private static void SetRecordCaption(Button button, string value) => button.GetComponentInChildren<TMP_Text>(true).text = value;
  }
}
