using EchoProtocol.Api.Enums;

namespace EchoProtocol.Api.DTOs.Inventory;

public sealed class InventoryResponse
{
    public IReadOnlyList<InventoryItemResponse> Items { get; init; } = [];
}

public sealed class InventoryItemResponse
{
    public Guid InventoryItemId { get; init; }
    public Guid ItemId { get; init; }
    public string ItemName { get; init; } = string.Empty;
    public string Category { get; init; } = string.Empty;
    public Guid? ParentItemId { get; set; }
    public string AssetReference { get; init; } = string.Empty;
    public InventoryAcquisitionSource Source { get; init; }
    public Guid? PurchaseId { get; init; }
    public Guid? WalletTransactionId { get; init; }
    public int? PricePaid { get; init; }
    public Guid? PaymentOrderId { get; init; }
    public decimal? PaymentAmount { get; init; }
    public string? PaymentCurrency { get; init; }
    public DateTime AcquiredAtUtc { get; init; }
    public DateTime? ExpiresAtUtc { get; init; }
    public bool IsUsable { get; init; }
}
