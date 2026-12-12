namespace EchoProtocol.Api.DTOs.Admin;

public sealed record AdminGameQualityResponse(DateOnly From, int Players, IReadOnlyList<string> Versions,
    IReadOnlyList<AdminGameQualityBuild> Builds, AdminPingPercentile? PingP95);

public sealed record AdminPingPercentile(int Milliseconds, long Samples);

public sealed record AdminGameQualityBuild(string Version, Guid BuildId, int Players, int Windows,
    long HostFrames, long HostMilliseconds, long ClientFrames, long ClientMilliseconds,
    long PingSamples, long PingMilliseconds, long JoinAttempts, long JoinFailures, long CreateFailures,
    long MatchInterruptions, long ReconnectFailures, DateTime LastSeenAtUtc)
{
    public AdminPingPercentile? PingP95 { get; init; }
}
