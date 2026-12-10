namespace EchoProtocol.Api.Entities;

public sealed class GameAnnouncement
{
    public Guid Id { get; set; }
    public string TitleVi { get; set; } = string.Empty;
    public string TitleEn { get; set; } = string.Empty;
    public string BodyVi { get; set; } = string.Empty;
    public string BodyEn { get; set; } = string.Empty;
    public DateTime StartsAtUtc { get; set; }
    public DateTime EndsAtUtc { get; set; }
    public int Version { get; set; } = 1;
    public Guid UpdatedBy { get; set; }
    public Guid? EventGiftId { get; set; }
    public bool BlocksNewMatches { get; set; }
}

public sealed class GameAnnouncementRead
{
    public Guid AnnouncementId { get; set; }
    public Guid UserId { get; set; }
    public int Version { get; set; }
    public DateTime ReadAtUtc { get; set; }
}
