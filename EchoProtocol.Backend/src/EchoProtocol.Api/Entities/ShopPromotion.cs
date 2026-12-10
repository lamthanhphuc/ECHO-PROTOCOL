namespace EchoProtocol.Api.Entities;

public sealed class ShopPromotion
{
    public Guid Id { get; set; }
    public Guid ShopItemId { get; set; }
    public int Price { get; set; }
    public DateTime StartsAtUtc { get; set; }
    public DateTime EndsAtUtc { get; set; }
    public int Version { get; set; } = 1;
    public Guid UpdatedBy { get; set; }
    public ShopItem ShopItem { get; set; } = null!;
}
