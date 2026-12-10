namespace EchoProtocol.Api.Entities;

public sealed class EventGift
{
    public Guid Id { get; set; }
    public string TitleVi { get; set; } = string.Empty;
    public string TitleEn { get; set; } = string.Empty;
    public int Credits { get; set; }
    public int Quantity { get; set; }
    public int ClaimedCount { get; set; }
    public DateTime StartsAtUtc { get; set; }
    public DateTime EndsAtUtc { get; set; }
    public int Version { get; set; } = 1;
    public Guid UpdatedBy { get; set; }
    public DateTime UpdatedAtUtc { get; set; }

    public string StateAt(DateTime utc) => utc < StartsAtUtc ? "UPCOMING" : utc >= EndsAtUtc ? "ENDED"
        : ClaimedCount >= Quantity ? "SOLD_OUT" : "OPEN";
}
