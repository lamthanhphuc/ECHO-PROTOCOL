using EchoProtocol.Api.Data;
using EchoProtocol.Api.DTOs.Admin;
using EchoProtocol.Api.DTOs.Auth;
using EchoProtocol.Api.Entities;
using EchoProtocol.Api.Enums;
using Microsoft.EntityFrameworkCore;

namespace EchoProtocol.Api.Services;

public static class GameActivityService
{
    private static DateOnly LocalDay(DateTime utc) => DateOnly.FromDateTime(utc.AddHours(7));

    public static async Task ObserveAsync(AppDbContext db, Guid userId, DateTime nowUtc, CancellationToken ct,
        Guid? sessionId = null, GameQualityWindowRequest? quality = null)
    {
        var day = LocalDay(nowUtc);
        var start = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(-7);
        var cutoff = nowUtc.AddSeconds(-15);
        var threshold = cutoff > start ? cutoff : start;
        // The heartbeat update serializes concurrent requests for the same player.
        // Store the daily observation in the same transaction so failed writes can be retried.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var hasSession = sessionId is { } supplied && supplied != Guid.Empty;
        var changed = await db.Users.Where(user => user.Id == userId &&
            (hasSession || user.LastGameHeartbeatAtUtc == null || user.LastGameHeartbeatAtUtc < threshold))
            .ExecuteUpdateAsync(update => update.SetProperty(user => user.LastGameHeartbeatAtUtc,
                user => user.LastGameHeartbeatAtUtc == null || user.LastGameHeartbeatAtUtc < threshold
                    ? nowUtc : user.LastGameHeartbeatAtUtc), ct);
        if (changed > 0 && await db.Users.AnyAsync(user => user.Id == userId && user.Role == UserRole.PLAYER, ct))
        {
            if (!await db.GameActivityDays.AnyAsync(item => item.UserId == userId && item.ObservedOn == day, ct))
                db.GameActivityDays.Add(new GameActivityDay { UserId = userId, ObservedOn = day });

            if (hasSession && await ObserveSessionAsync(db, userId, sessionId!.Value, nowUtc, ct)
                && quality is not null && quality.IsValid())
                await GameQualityReport.ObserveAsync(db, userId, sessionId.Value, quality, nowUtc, ct);

            await db.SaveChangesAsync(ct);
        }
        await transaction.CommitAsync(ct);
    }

    private static async Task<bool> ObserveSessionAsync(AppDbContext db, Guid userId, Guid sessionId, DateTime nowUtc, CancellationToken ct)
    {
        var session = await db.GameClientSessions.SingleOrDefaultAsync(item => item.UserId == userId && item.SessionId == sessionId, ct);
        if (session == null)
        {
            if (await db.GameClientSessions.CountAsync(item => item.UserId == userId
                    && item.FirstSeenAtUtc >= nowUtc.AddHours(-1), ct) >= 16) return false;

            db.GameClientSessions.Add(new GameClientSession
            {
                UserId = userId, SessionId = sessionId, FirstSeenAtUtc = nowUtc, LastSeenAtUtc = nowUtc
            });
            return true;
        }

        if (nowUtc <= session.LastSeenAtUtc) return true;
        var gap = nowUtc - session.LastSeenAtUtc;
        // A missing heartbeat can be a suspended or offline client. Do not count the gap as time spent in game.
        if (gap <= TimeSpan.FromSeconds(90))
            session.ObservedMilliseconds += (long)gap.TotalMilliseconds;
        session.LastSeenAtUtc = nowUtc;
        return true;
    }

    public static async Task<AdminEngagementResponse> ReadAsync(AppDbContext db, DateTime nowUtc, int days, CancellationToken ct)
    {
        var today = LocalDay(nowUtc);
        var activity = db.GameActivityDays.AsNoTracking().Where(item => item.ObservedOn <= today);
        var coverage = await activity.MinAsync(item => (DateOnly?)item.ObservedOn, ct);
        var from = today.AddDays(1 - days);
        var daily = await activity.Where(item => item.ObservedOn >= from)
            .GroupBy(item => item.ObservedOn)
            .Select(group => new { Date = group.Key, Players = group.Count() })
            .ToDictionaryAsync(row => row.Date, row => row.Players, ct);
        var fromUtc = from.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(-7);
        var playerAccounts = db.Users.AsNoTracking().Where(user => user.Role == UserRole.PLAYER && user.CreatedAt <= nowUtc);
        var registrations = await playerAccounts.Where(user => user.CreatedAt >= fromUtc)
            .GroupBy(user => user.CreatedAt.AddHours(7).Date)
            .Select(group => new { Day = group.Key, Accounts = group.Count() }).ToArrayAsync(ct);
        var registeredByDay = registrations.ToDictionary(item => DateOnly.FromDateTime(item.Day), item => item.Accounts);
        int? returningPlayers = coverage < from
            ? await activity.Where(item => item.ObservedOn >= from
                    && activity.Any(previous => previous.UserId == item.UserId && previous.ObservedOn < from))
                .Select(item => item.UserId).Distinct().CountAsync(ct)
            : null;
        var levels = await db.PlayerProfiles.AsNoTracking()
            .Where(profile => playerAccounts.Any(user => user.Id == profile.UserId))
            .GroupBy(profile => profile.Level).OrderBy(group => group.Key)
            .Select(group => new AdminPlayerLevel(group.Key, group.Count())).ToArrayAsync(ct);
        var series = Enumerable.Range(0, days).Select(i =>
        {
            var date = from.AddDays(i);
            return new AdminEngagementDay(date, coverage is { } start && start <= date
                ? daily.GetValueOrDefault(date) : null, registeredByDay.GetValueOrDefault(date));
        }).ToArray();

        async Task<int?> ActivePlayers(int window)
        {
            var firstDay = today.AddDays(1 - window);
            if (coverage is null || coverage > firstDay) return null;
            return await activity.Where(item => item.ObservedOn >= firstDay)
                .Select(item => item.UserId).Distinct().CountAsync(ct);
        }

        var weekly = await ActivePlayers(7);
        var monthly = await ActivePlayers(30);
        List<AdminEngagementRetention> retention = [];
        if (coverage is { } observedFrom)
        {
            var recordedFromUtc = observedFrom.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(-7);
            // Accounts created before coverage cannot be called new players from their first recorded heartbeat.
            var firstDays = activity.Where(item => db.Users.Any(user =>
                    user.Id == item.UserId && user.CreatedAt >= recordedFromUtc))
                .GroupBy(item => item.UserId)
                .Select(group => new { UserId = group.Key, FirstDay = group.Min(item => item.ObservedOn) })
                .Where(item => item.FirstDay >= from);
            foreach (var offset in new[] { 1, 3, 7, 14, 30 })
            {
                var lastMatureDay = today.AddDays(-offset - 1);
                var matured = firstDays.Where(item => item.FirstDay <= lastMatureDay);
                var eligible = await matured.CountAsync(ct);
                var returned = eligible == 0 ? 0 : await matured.CountAsync(first =>
                    activity.Any(item => item.UserId == first.UserId &&
                        item.ObservedOn == first.FirstDay.AddDays(offset)), ct);
                var returnedOnOrAfter = eligible == 0 ? 0 : await matured.CountAsync(first =>
                    activity.Any(item => item.UserId == first.UserId && item.ObservedOn < today
                        && item.ObservedOn >= first.FirstDay.AddDays(offset)), ct);
                retention.Add(new AdminEngagementRetention(offset, eligible, returned, returnedOnOrAfter));
            }
        }

        var funnel = coverage is { } trackedFrom
            ? await ReadNewPlayerFunnelAsync(db, trackedFrom > from ? trackedFrom : from, today, nowUtc, ct)
            : null;
        var sessions = db.GameClientSessions.AsNoTracking().Where(item => item.FirstSeenAtUtc <= nowUtc);
        var sessionCoverage = await sessions.MinAsync(item => (DateTime?)item.FirstSeenAtUtc, ct);
        AdminGameSessionSummary? gameSessions = null;
        if (sessionCoverage is { } firstSession)
        {
            var since = from.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(-7);
            var sessionCounts = await sessions.Where(item => item.FirstSeenAtUtc >= since).GroupBy(_ => 1)
                .Select(group => new
                {
                    Sessions = group.Count(), Players = group.Select(item => item.UserId).Distinct().Count(),
                    WithDuration = group.Count(item => item.ObservedMilliseconds > 0),
                    Average = group.Where(item => item.ObservedMilliseconds > 0)
                        .Average(item => (double?)item.ObservedMilliseconds)
                }).SingleOrDefaultAsync(ct);
            gameSessions = new AdminGameSessionSummary(firstSession, sessionCounts?.Sessions ?? 0,
                sessionCounts?.Players ?? 0, sessionCounts?.WithDuration ?? 0, sessionCounts?.Average);
        }
        return new AdminEngagementResponse(coverage, today, series[^1].Players, weekly, monthly, series, retention, funnel,
            gameSessions, new AdminPlayerOverview(registrations.Sum(item => item.Accounts), returningPlayers, levels));
    }

    private static async Task<AdminEngagementFunnel> ReadNewPlayerFunnelAsync(AppDbContext db, DateOnly from,
        DateOnly today, DateTime nowUtc, CancellationToken ct)
    {
        var start = from.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(-7);
        var users = db.Users.AsNoTracking().Where(user => user.Role == UserRole.PLAYER
            && user.CreatedAt >= start && user.CreatedAt <= nowUtc);
        var played = db.GameActivityDays.Where(item => item.ObservedOn >= from && item.ObservedOn <= today);
        var openedGame = users.Where(user => played.Any(item => item.UserId == user.Id));
        var startedMatches = db.MatchAuthorityBindings.AsNoTracking().Where(MatchEligibility.ForProductionBindings)
            .Where(match => match.StartedAtUtc >= start && match.StartedAtUtc <= nowUtc);
        var attended = db.MatchPlayerBindings.AsNoTracking().Where(player => player.Participated
            && startedMatches.Any(match => match.MatchId == player.MatchId));
        var results = db.MatchResults.AsNoTracking().Where(MatchEligibility.ForProductionResults)
            .Where(result => result.EndedAtUtc <= nowUtc);
        var attendedResult = attended.Where(player => results.Any(result => result.MatchId == player.MatchId));
        var receipts = db.MatchRewardGrants.AsNoTracking().Where(row => row.ProcessedAtUtc <= nowUtc);
        var firstMatchDelays = openedGame.Select(user => (attended
                .Where(player => player.UserId == user.Id && player.Match!.StartedAtUtc >= user.CreatedAt
                    && (player.Match.Result == null || results.Any(result => result.MatchId == player.MatchId)))
                .Min(player => player.Match!.StartedAtUtc) - user.CreatedAt)!.Value.TotalSeconds);
        var averageSecondsToFirstMatch = await firstMatchDelays.Select(seconds => (double?)seconds).AverageAsync(ct);
        return new AdminEngagementFunnel(from, await users.CountAsync(ct), await openedGame.CountAsync(ct),
            await openedGame.CountAsync(user => attended.Any(player => player.UserId == user.Id), ct),
            await openedGame.CountAsync(user => attendedResult.Any(player => player.UserId == user.Id), ct),
            await openedGame.CountAsync(user => attendedResult.Any(player => player.UserId == user.Id
                && receipts.Any(receipt => receipt.MatchId == player.MatchId && receipt.UserId == user.Id)), ct),
            await openedGame.CountAsync(user => attended.Count(player => player.UserId == user.Id
                && (player.Match!.Result == null || results.Any(result => result.MatchId == player.MatchId))) >= 2, ct),
            averageSecondsToFirstMatch);
    }
}
