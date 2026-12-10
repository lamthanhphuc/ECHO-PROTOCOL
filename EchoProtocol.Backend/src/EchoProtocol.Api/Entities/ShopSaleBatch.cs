namespace EchoProtocol.Api.Entities;

public sealed class ShopSaleBatch
{
    public Guid Id { get; set; }
    public Guid ShopItemId { get; set; }
    public int Quantity { get; set; }
    public int SoldCount { get; set; }
    public DateTime StartsAtUtc { get; set; }
    public DateTime EndsAtUtc { get; set; }
    public bool ReturnToRegularSale { get; set; }
    public DateTime? EndedEarlyAtUtc { get; set; }
    public Guid CreatedBy { get; set; }
    public DateTime CreatedAtUtc { get; set; }

    public DateTime EffectiveEnd => EndedEarlyAtUtc ?? EndsAtUtc;

    public string StateAt(DateTime now) => now >= EffectiveEnd ? "ENDED"
        : now < StartsAtUtc ? "UPCOMING" : SoldCount >= Quantity ? "SOLD_OUT" : "OPEN";

    internal static ShopSaleBatch? OfferAt(IEnumerable<ShopSaleBatch> batches, DateTime now)
    {
        var active = batches.FirstOrDefault(x => x.StartsAtUtc <= now && x.EffectiveEnd > now);
        if (active != null) return active;

        var last = batches.Where(x => x.EffectiveEnd <= now).OrderByDescending(x => x.EffectiveEnd)
            .ThenByDescending(x => x.CreatedAtUtc).ThenByDescending(x => x.Id).FirstOrDefault();
        if (last?.ReturnToRegularSale == true) return null;

        return batches.Where(x => x.StartsAtUtc > now && x.EffectiveEnd > now)
            .OrderBy(x => x.StartsAtUtc).FirstOrDefault() ?? last;
    }
}
