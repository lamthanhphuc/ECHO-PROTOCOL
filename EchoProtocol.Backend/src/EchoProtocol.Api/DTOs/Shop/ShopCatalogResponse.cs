namespace EchoProtocol.Api.DTOs.Shop;

public sealed class ShopCatalogResponse
{
    public IReadOnlyList<ShopItemResponse> Items { get; init; } = [];
    public int Page { get; init; }
    public int PageSize { get; init; }
    public int TotalItems { get; init; }
    public int TotalPages { get; init; }
    public DateTime? RefreshAtUtc { get; init; }
}

public sealed record ShopSaleBatchResponse(Guid Id, int Quantity, int SoldCount, int Remaining,
    DateTime StartsAtUtc, DateTime EndsAtUtc, string State);

public sealed record ShopDailyRentalResponse(int Quantity, int SoldCount, int Remaining, DateTime ResetsAtUtc);

public sealed record ShopPromotionResponse(Guid Id, int OriginalPrice, int Price, DateTime StartsAtUtc, DateTime EndsAtUtc);

public sealed class ShopItemResponse
{
    public Guid ItemId { get; init; }
    public string Name { get; init; } = string.Empty;
    public string Category { get; init; } = string.Empty;
    public int Price { get; set; }
    public int RequiredLevel { get; init; } = 1;
    public string Description { get; init; } = string.Empty;
    public Guid? ParentItemId { get; set; }
    public ShopSaleBatchResponse? SaleBatch { get; set; }
    public ShopDailyRentalResponse? DailyRental { get; set; }
    public ShopPromotionResponse? Promotion { get; set; }
    public string AssetReference { get; init; } = string.Empty;
}
