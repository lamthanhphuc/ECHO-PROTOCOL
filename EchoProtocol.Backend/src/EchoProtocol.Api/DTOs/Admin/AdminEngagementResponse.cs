namespace EchoProtocol.Api.DTOs.Admin;

public sealed record AdminEngagementResponse(DateOnly? CoverageFrom, DateOnly Today, int? TodayPlayers,
    int? SevenDayPlayers, int? ThirtyDayPlayers, IReadOnlyList<AdminEngagementDay> Daily,
    IReadOnlyList<AdminEngagementRetention> Retention, AdminEngagementFunnel? Funnel,
    AdminGameSessionSummary? GameSessions, AdminPlayerOverview Players);

public sealed record AdminGameSessionSummary(DateTime CoverageFromUtc, int Sessions, int Players,
    int SessionsWithDuration, double? AverageObservedMilliseconds);

public sealed record AdminEngagementFunnel(DateOnly From, int Registered, int OpenedGame, int EnteredMatch,
    int HasMatchResult, int HasRewardReceipt, int PlayedAgain, double? AverageSecondsToFirstMatch);
public sealed record AdminEngagementDay(DateOnly Date, int? Players, int Registrations = 0);
public sealed record AdminPlayerOverview(int Registrations, int? ReturningPlayers, IReadOnlyList<AdminPlayerLevel> Levels);
public sealed record AdminPlayerLevel(int Level, int Players);
public sealed record AdminEngagementRetention(int Day, int Eligible, int Returned, int ReturnedOnOrAfter);
