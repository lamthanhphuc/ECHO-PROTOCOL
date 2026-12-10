namespace EchoProtocol.Api.Entities;

public sealed class ShopItem
{
    public Guid ItemId { get; set; }
    public string ItemName { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public int Price { get; set; }
    public int? DailyRentalLimit { get; set; }
    public int RequiredLevel { get; set; } = 1;
    public string AssetReference { get; set; } = string.Empty;
    public bool IsActive { get; set; }
    public DateTime? SaleStartsAtUtc { get; set; }
    public DateTime? SaleEndsAtUtc { get; set; }

    public bool IsOnSaleAt(DateTime utc) => IsActive &&
        (SaleStartsAtUtc == null || SaleStartsAtUtc <= utc) && (SaleEndsAtUtc == null || SaleEndsAtUtc > utc);
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }

    public ICollection<InventoryItem> InventoryItems { get; set; } = [];
    public ICollection<PurchaseTransaction> PurchaseTransactions { get; set; } = [];
}
