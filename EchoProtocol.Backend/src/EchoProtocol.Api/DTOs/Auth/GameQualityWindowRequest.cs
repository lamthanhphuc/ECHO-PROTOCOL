namespace EchoProtocol.Api.DTOs.Auth;

public sealed record GameQualityWindowRequest(Guid WindowId, Guid BuildId, string? Version, int HostFrames,
    int HostMilliseconds, int ClientFrames, int ClientMilliseconds, int PingSamples, int PingMilliseconds,
    int JoinAttempts, int JoinFailures, int CreateFailures, int MatchInterruptions, int ReconnectFailures, int[]? PingValues = null)
{
    public bool IsValid() =>
        WindowId != Guid.Empty && BuildId != Guid.Empty && Version is { Length: > 0 and <= 32 }
        && Version.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '+' or '_')
        && ValidFrames(HostFrames, HostMilliseconds) && ValidFrames(ClientFrames, ClientMilliseconds)
        && HostMilliseconds + ClientMilliseconds <= 36000
        && PingSamples is >= 0 and <= 20 && PingMilliseconds >= PingSamples && PingMilliseconds <= 3000 * PingSamples
        && (PingValues == null || (PingValues.Length == PingSamples
            && PingValues.All(value => value is >= 1 and <= 3000) && PingValues.Sum() == PingMilliseconds))
        && JoinAttempts is >= 0 and <= 60 && JoinFailures >= 0 && JoinFailures <= JoinAttempts
        && CreateFailures is >= 0 and <= 60 && MatchInterruptions is >= 0 and <= 60 && ReconnectFailures is >= 0 and <= 60
        && HostFrames + ClientFrames + PingSamples + JoinAttempts + CreateFailures + MatchInterruptions + ReconnectFailures > 0;

    private static bool ValidFrames(int frames, int milliseconds) =>
        frames is >= 0 and <= 100000 && milliseconds is >= 0 and <= 36000
        && (frames == 0 ? milliseconds == 0 : milliseconds > 0 && frames <= milliseconds * 4);
}
