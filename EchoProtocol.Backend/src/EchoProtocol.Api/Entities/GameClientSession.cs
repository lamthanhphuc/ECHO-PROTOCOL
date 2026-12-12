namespace EchoProtocol.Api.Entities;

public sealed class GameClientSession
{
    public Guid UserId { get; init; }
    public Guid SessionId { get; init; }
    public DateTime FirstSeenAtUtc { get; init; }
    public DateTime LastSeenAtUtc { get; set; }
    public long ObservedMilliseconds { get; set; }
}
