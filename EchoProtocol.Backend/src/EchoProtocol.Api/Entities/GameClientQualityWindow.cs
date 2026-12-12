namespace EchoProtocol.Api.Entities;

public sealed class GameClientQualityWindow
{
    public Guid UserId { get; init; }
    public Guid SessionId { get; init; }
    public Guid WindowId { get; init; }
    public Guid BuildId { get; init; }
    public string Version { get; init; } = string.Empty;
    public DateTime RecordedAtUtc { get; init; }
    public int HostFrames { get; init; }
    public int HostMilliseconds { get; init; }
    public int ClientFrames { get; init; }
    public int ClientMilliseconds { get; init; }
    public int PingSamples { get; init; }
    public int PingMilliseconds { get; init; }
    public int[]? PingValues { get; init; }
    public int JoinAttempts { get; init; }
    public int JoinFailures { get; init; }
    public int CreateFailures { get; init; }
    public int MatchInterruptions { get; init; }
    public int ReconnectFailures { get; init; }
}
