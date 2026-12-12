namespace EchoProtocol.Api.Entities;

public enum MatchClientTimingKind { Loading, Reconnect }
public enum MatchClientTimingOutcome { Succeeded, Failed, Cancelled }

public sealed class MatchClientTiming
{
    public Guid MatchId { get; init; }
    public Guid UserId { get; init; }
    public Guid AttemptId { get; init; }
    public MatchClientTimingKind Kind { get; init; }
    public DateTime RecordedAtUtc { get; init; }
    public DateTime? StartedAtUtc { get; set; }
    public DateTime? FinishedAtUtc { get; set; }
    public MatchClientTimingOutcome? Outcome { get; set; }
    public int? DurationMilliseconds { get; set; }
    public Guid? ReconnectEvidenceEventId { get; set; }
}
