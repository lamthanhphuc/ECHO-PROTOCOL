using EchoProtocol.Api.Entities;

namespace EchoProtocol.Api.DTOs.Admin;

public sealed record AdminMatchAnalyticsResponse(DateOnly From, DateOnly Through, DateOnly? ConnectionCoverageFrom,
    IReadOnlyList<AdminMatchAnalyticsRow> Results, IReadOnlyList<AdminMatchConnectionCount> Connections,
    IReadOnlyList<AdminMatchGameplayRow> Gameplay, AdminDisconnectSummary Disconnections,
    IReadOnlyList<AdminMatchTimingSummary> Timings, AdminMatchParticipationSummary Participation,
    IReadOnlyList<AdminMapReplayRow> ReplayByMap, IReadOnlyList<AdminMapDepartureRow> DeparturesByMap,
    AdminMapActivity Activity, IReadOnlyList<AdminReplayAfterMatchRow> ReplayAfterMatch,
    AdminDepartureTiming DepartureTiming, IReadOnlyList<AdminDepartureBreakdownRow> DeparturesByMode,
    IReadOnlyList<AdminDepartureBreakdownRow> DeparturesByDifficulty, AdminSevenDayReturn AfterLeaving,
    AdminDepartureRate DepartureRate, AdminHostHandoffEvidence HostHandoff,
    IReadOnlyList<AdminReconnectBreakdownRow> ReconnectByMapAndDifficulty, DateTime ObservedAtUtc);

public sealed record AdminReplayAfterMatchRow(string Outcome, int Observed, int PlayedAgain, int ObservedPlayers, int ReturningPlayers);
public sealed record AdminDepartureTiming(int Voluntary, int FirstFiveMinutes, int AfterTeammate, double? MedianSeconds);
public sealed record AdminSevenDayReturn(int ObservedPlayers, int PlayersWithoutReturn);
public sealed record AdminDepartureRate(int ClassifiedParticipations, int ConfirmedDepartures, int ConfirmedPlayers,
    int UnclearWithResult);
public sealed record AdminHostHandoffEvidence(int ConfirmedOnly, int ReportedErrorOnly, int ConfirmedAndReportedError);

public sealed record AdminMapActivity(int AllMapStarts, int Players, int SingleStartPlayers, int SecondMatchPlayers,
    IReadOnlyList<AdminMapActivityRow> Maps, IReadOnlyList<AdminMatchStartCount> StartsByModeAndDifficulty,
    IReadOnlyList<AdminMatchStartDay> StartsByDay, IReadOnlyList<AdminMapDifficultyShare> StartsByMapAndDifficulty);
public sealed record AdminMatchStartDay(DateOnly Day, int Started);
public sealed record AdminMapDifficultyShare(string MapId, string Difficulty, int Started, int DifficultyTotal);
public sealed record AdminMatchStartCount(string? Mode, string? Difficulty, int Started);
public sealed record AdminMapActivityRow(string? MapId, int Started, int Players, int Ended, int WithResult);

public sealed record AdminMapReplayRow(string? MapId, int Observed, int PlayedAgain, int KnownNextMap, int SameMap,
    int KnownNextMode, int SameMode, double? MedianSecondsToNext, double? AverageSecondsToNext);
public sealed record AdminMapDepartureRow(string? MapId, int Voluntary, int NotReconnected, int Removed, int Unclear,
    int PendingRemoval = 0, int AfterFailedReconnect = 0);
public sealed record AdminDepartureBreakdownRow(string? Key, int Voluntary, int NotReconnected, int Removed, int Unclear,
    int PendingRemoval = 0, int AfterFailedReconnect = 0);
public sealed record AdminReconnectBreakdownRow(string? MapId, string? Difficulty, int Succeeded, int Failed, int Cancelled,
    int Pending, int DurationSamples, int? P50Milliseconds, int? P95Milliseconds);

public sealed record AdminMatchParticipationSummary(int Players, int Participations, int SingleMatchPlayers,
    IReadOnlyList<AdminMatchTeamSizeCount> TeamSizes);

public sealed record AdminMatchTeamSizeCount(int Players, int Matches);

public sealed record AdminDisconnectSummary(int Events, int Players, int ParticipantsWithDuration, long ObservedMilliseconds,
    int ObservedParticipations, int DisconnectedParticipations);

public sealed record AdminMatchTimingSummary(MatchClientTimingKind Kind, int Attempts, int Succeeded, int Failed,
    int Cancelled, int Pending, int SuccessfulPlayers, double? SuccessfulAverageMilliseconds);

public sealed record AdminMatchGameplayRow(string? MapId, string? Difficulty, int Participations,
    long Downed, long Revived, long Detections, long Contribution, long? ObjectiveActions, long? RescueActions);

public sealed record AdminMatchAnalyticsRow(string? MapId, string? Difficulty, int Results, int Wins,
    double AverageSeconds, int EndedParticipants, int Survivors, decimal? ObjectiveCompletion,
    double? AverageWinSeconds, double? AverageLossSeconds);

public sealed record AdminMatchConnectionCount(MatchConnectionKind Kind, int Events, int Matches);
