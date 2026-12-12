namespace EchoProtocol.Api.Entities;

public enum MatchConnectionKind
{
    PlayerLeft,
    PlayerDisconnected,
    PlayerReconnected,
    HostTransferred,
    HandoffSnapshotFailed,
    HandoffAuthorityRejected,
    HandoffRestoreFailed
}

public sealed class MatchConnectionEvent
{
    public Guid MatchId { get; init; }
    public Guid UserId { get; init; }
    public Guid EventId { get; init; }
    public MatchConnectionKind Kind { get; init; }
    public DateTime RecordedAtUtc { get; init; }
}
