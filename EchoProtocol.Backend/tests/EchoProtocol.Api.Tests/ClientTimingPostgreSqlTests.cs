using EchoProtocol.Api.Common;
using EchoProtocol.Api.DTOs.Admin;
using EchoProtocol.Api.DTOs.MatchAuthority;
using EchoProtocol.Api.Entities;
using EchoProtocol.Api.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace EchoProtocol.Api.Tests;

public sealed partial class MatchResultPostgreSqlIntegrationTests
{
    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task ClientSessionTrackingPreservesOldActivityAndSkipsLongHeartbeatGaps()
    {
        await using var scope = await PostgresScope.CreateAsync("20261211044802_AddGameActivityDays");
        var seed = await scope.SeedMatchAsync();
        await using var db = scope.CreateDbContext();
        var now = Now.UtcDateTime;
        var day = DateOnly.FromDateTime(now.AddHours(7));
        db.GameActivityDays.Add(new GameActivityDay { UserId = seed.HostId, ObservedOn = day.AddDays(-1) });
        await db.SaveChangesAsync();
        await db.Database.MigrateAsync();

        var sessionId = Guid.NewGuid();
        async Task Heartbeat(DateTime time, Guid? session)
        {
            await using var requestDb = scope.CreateDbContext();
            await GameActivityService.ObserveAsync(requestDb, seed.PlayerId, time, default, session);
        }
        await Heartbeat(now, null);
        Assert.Empty(await db.GameClientSessions.ToArrayAsync());
        await Task.WhenAll(Heartbeat(now.AddSeconds(2), sessionId), Heartbeat(now.AddSeconds(2), sessionId));
        await Heartbeat(now.AddSeconds(32), sessionId);
        await Heartbeat(now.AddSeconds(11), sessionId);
        await Heartbeat(now.AddMinutes(4), sessionId);
        await Heartbeat(now.AddMinutes(4).AddSeconds(31), sessionId);
        await Heartbeat(now.AddMinutes(4).AddSeconds(31), Guid.NewGuid());

        var stored = await db.GameClientSessions.AsNoTracking().SingleAsync(item => item.SessionId == sessionId);
        Assert.Equal(61000, stored.ObservedMilliseconds);
        Assert.Equal(now.AddSeconds(2), stored.FirstSeenAtUtc);
        Assert.Equal(2, await db.GameClientSessions.CountAsync());
        Assert.True(await db.GameActivityDays.AnyAsync(item => item.UserId == seed.HostId && item.ObservedOn == day.AddDays(-1)));

        var report = await GameActivityService.ReadAsync(db, now.AddMinutes(5), 7, default);
        Assert.NotNull(report.GameSessions);
        Assert.Equal(2, report.GameSessions.Sessions);
        Assert.Equal(1, report.GameSessions.Players);
        Assert.Equal(1, report.GameSessions.SessionsWithDuration);
        Assert.Equal(61000d, report.GameSessions.AverageObservedMilliseconds);
    }

    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task ClientTimingsRequireParticipationAndConsumeReconnectEvidenceOnce()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedMatchAsync(mapId: "SciFi");
        await using var db = scope.CreateDbContext();
        var service = CreateRemoteMatchService(db);
        var now = Now.UtcDateTime;
        var attempt = Guid.NewGuid();
        var start = new MatchClientTimingRequest(attempt, MatchClientTimingKind.Reconnect, null, null);
        var end = start with { Outcome = MatchClientTimingOutcome.Succeeded, DurationMilliseconds = 2400 };
        Assert.Equal(ErrorCodes.MatchAuthorityForbidden,
            (await service.RecordClientTimingAsync(Guid.NewGuid(), seed.MatchId, start, default)).ErrorCode);
        Assert.True((await service.RecordClientTimingAsync(seed.PlayerId, seed.MatchId, start, default)).IsSuccess);
        Assert.Equal(ErrorCodes.MatchAuthorityForbidden,
            (await service.RecordClientTimingAsync(seed.PlayerId, seed.MatchId, end, default)).ErrorCode);

        var evidence = Guid.NewGuid();
        db.MatchConnectionEvents.Add(new MatchConnectionEvent
        {
            MatchId = seed.MatchId, UserId = seed.PlayerId, EventId = evidence,
            Kind = MatchConnectionKind.PlayerReconnected, RecordedAtUtc = now
        });
        var binding = await db.MatchPlayerBindings.SingleAsync(item => item.MatchId == seed.MatchId && item.UserId == seed.PlayerId);
        binding.GameplayDisconnectedMilliseconds = 3400;
        await db.SaveChangesAsync();
        Assert.True((await service.RecordClientTimingAsync(seed.PlayerId, seed.MatchId, end, default)).IsSuccess);
        Assert.True((await service.RecordClientTimingAsync(seed.PlayerId, seed.MatchId, end, default)).IsSuccess);
        Assert.Equal(ErrorCodes.MatchPlayerBindingConflict, (await service.RecordClientTimingAsync(seed.PlayerId, seed.MatchId,
            end with { DurationMilliseconds = 2500 }, default)).ErrorCode);
        Assert.Equal(ErrorCodes.MatchAuthorityForbidden, (await service.RecordClientTimingAsync(seed.PlayerId, seed.MatchId,
            end with { AttemptId = Guid.NewGuid() }, default)).ErrorCode);

        var lateLoad = new MatchClientTimingRequest(Guid.NewGuid(), MatchClientTimingKind.Loading,
            MatchClientTimingOutcome.Failed, 7000);
        Assert.True((await service.RecordClientTimingAsync(seed.HostId, seed.MatchId, lateLoad, default)).IsSuccess);
        Assert.True((await service.RecordClientTimingAsync(seed.HostId, seed.MatchId,
            lateLoad with { Outcome = null, DurationMilliseconds = null }, default)).IsSuccess);
        Assert.True((await service.RecordClientTimingAsync(seed.PlayerId, seed.MatchId,
            new MatchClientTimingRequest(Guid.NewGuid(), MatchClientTimingKind.Loading, null, null), default)).IsSuccess);
        Assert.Equal(3, await db.MatchClientTimings.CountAsync());
        var stored = await db.MatchClientTimings.AsNoTracking().SingleAsync(item => item.AttemptId == attempt);
        Assert.Equal(evidence, stored.ReconnectEvidenceEventId);

        var report = await AdminMatchAnalyticsReport.ReadAsync(db, now, 7, "SciFi", "NORMAL", default);
        var reconnect = Assert.Single(report.Timings, row => row.Kind == MatchClientTimingKind.Reconnect);
        var loading = Assert.Single(report.Timings, row => row.Kind == MatchClientTimingKind.Loading);
        Assert.Equal(1, reconnect.Succeeded);
        Assert.Equal(2400d, reconnect.SuccessfulAverageMilliseconds);
        Assert.Equal(1, loading.Failed);
        Assert.Equal(1, loading.Pending);
        Assert.Null(loading.SuccessfulAverageMilliseconds);
        Assert.Equal(3400, report.Disconnections.ObservedMilliseconds);
        Assert.Equal(new AdminReconnectBreakdownRow("SciFi", "NORMAL", 1, 0, 0, 0, 1, 2400, 2400),
            Assert.Single(report.ReconnectByMapAndDifficulty));

        var hard = await scope.SeedMatchAsync(mapId: "SciFi", difficulty: "HARD");
        var flooded = await scope.SeedMatchAsync(mapId: "Scene_A");
        MatchClientTiming Measured(MatchSeed match, MatchClientTimingOutcome? outcome, int? duration) => new()
        {
            MatchId = match.MatchId, UserId = match.PlayerId, Kind = MatchClientTimingKind.Reconnect, AttemptId = Guid.NewGuid(),
            RecordedAtUtc = now, FinishedAtUtc = outcome == null ? null : now, Outcome = outcome, DurationMilliseconds = duration
        };
        db.MatchClientTimings.AddRange(
            Measured(seed, MatchClientTimingOutcome.Succeeded, 4800),
            Measured(seed, MatchClientTimingOutcome.Succeeded, 10000),
            Measured(seed, MatchClientTimingOutcome.Failed, 25000),
            Measured(seed, MatchClientTimingOutcome.Cancelled, 14000),
            Measured(seed, null, null),
            Measured(hard, MatchClientTimingOutcome.Failed, 20000),
            Measured(flooded, MatchClientTimingOutcome.Succeeded, 8800));
        await db.SaveChangesAsync();
        var all = await AdminMatchAnalyticsReport.ReadAsync(db, now, 7, null, null, default);
        Assert.Equal(3, all.ReconnectByMapAndDifficulty.Count);
        Assert.Contains(new AdminReconnectBreakdownRow("SciFi", "NORMAL", 3, 1, 1, 1, 3, 4800, 10000),
            all.ReconnectByMapAndDifficulty);
        Assert.Contains(new AdminReconnectBreakdownRow("Scene_A", "NORMAL", 1, 0, 0, 0, 1, 8800, 8800),
            all.ReconnectByMapAndDifficulty);
        var onlyHard = await AdminMatchAnalyticsReport.ReadAsync(db, now, 7, "SciFi", "HARD", default);
        Assert.Equal(new AdminReconnectBreakdownRow("SciFi", "HARD", 0, 1, 0, 0, 0, null, null),
            Assert.Single(onlyHard.ReconnectByMapAndDifficulty));
    }
}
