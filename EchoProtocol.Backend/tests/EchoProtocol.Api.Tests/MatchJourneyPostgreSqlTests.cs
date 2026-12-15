using EchoProtocol.Api.DTOs.Admin;
using EchoProtocol.Api.DTOs.MatchAuthority;
using EchoProtocol.Api.Entities;
using EchoProtocol.Api.Enums;
using EchoProtocol.Api.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace EchoProtocol.Api.Tests;

public sealed partial class MatchResultPostgreSqlIntegrationTests
{
    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task StopMatchClosesOnlyItsCurrentRoomOnceAndHostCanConfirm()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedMatchAsync();
        await using var db = scope.CreateDbContext();
        await db.Users.Where(user => user.Id == seed.PlayerId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(user => user.Role, UserRole.ADMIN));
        var rooms = new RoomSessionService(db);
        var room = await rooms.CreateAsync(seed.HostId, new CreateRoomRequest(Guid.NewGuid(), "stop-test", "asia"), default);
        var id = room.Data!.RoomInstanceId;
        await rooms.ActivateAsync(seed.HostId, id, new ActivateRoomRequest("asia"), default);
        var prepared = await rooms.PrepareMatchAsync(seed.HostId, id, new PrepareRoomMatchRequest(Guid.NewGuid(), 4), default);
        var previousId = prepared.Data!.MatchId;
        await rooms.ConfirmPublicationAsync(seed.HostId, id, previousId, default);
        await db.MatchAuthorityBindings.Where(m => m.MatchId == previousId)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.Status, MatchAuthorityStatus.Ended)
                .SetProperty(m => m.EndedAtUtc, DateTime.UtcNow));
        db.ChangeTracker.Clear();
        var next = await rooms.PrepareMatchAsync(seed.HostId, id, new PrepareRoomMatchRequest(Guid.NewGuid(), 4), default);
        var matchId = next.Data!.MatchId;
        await rooms.ConfirmPublicationAsync(seed.HostId, id, matchId, default);
        await db.MatchAuthorityBindings.Where(m => m.MatchId == matchId)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.Status, MatchAuthorityStatus.InMatch));
        const string reason = "Internal moderation notes";
        async Task<bool> Stop(Guid target)
        {
            await using var context = scope.CreateDbContext();
            var service = new AdminModerationService(context);
            return (await service.ApplyAsync(seed.PlayerId, target, "STOP_MATCH", reason, default)).IsSuccess;
        }

        Assert.False(await Stop(previousId));
        Assert.False((await rooms.GetCloseStatusAsync(seed.HostId, id, default)).Data!.Closed);
        var stops = await Task.WhenAll(Stop(matchId), Stop(matchId));
        Assert.Single(stops, accepted => accepted);
        db.ChangeTracker.Clear();
        var ended = await db.MatchAuthorityBindings.SingleAsync(m => m.MatchId == matchId);
        Assert.Equal(MatchAuthorityStatus.Ended, ended.Status);
        Assert.NotNull(ended.EndedAtUtc);
        Assert.Equal(ended.EndedAtUtc, (await db.RoomSessions.SingleAsync(r => r.Id == id)).ClosedAtUtc);
        var stop = await db.AdminModerationActions.SingleAsync(a => a.TargetId == matchId && a.Action == "STOP_MATCH");
        Assert.Equal(reason, stop.Reason);
        var close = await db.AdminModerationActions.SingleAsync(a => a.TargetId == id && a.Action == "CLOSE_ROOM");
        Assert.Null(close.HostExecutedAtUtc);
        var status = (await rooms.GetCloseStatusAsync(seed.HostId, id, default)).Data!;
        Assert.True(status.Closed);
        Assert.DoesNotContain(reason, status.Reason!);
        Assert.True((await rooms.AckCloseAsync(seed.HostId, id, default)).IsSuccess);
        Assert.NotNull((await rooms.GetForAdminAsync(seed.PlayerId, id, default)).Data!.HostExecutedAtUtc);
    }

    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task RoomCloseAcknowledgementPreservesAuditHistoryAndRequiresTheHost()
    {
        await using var scope = await PostgresScope.CreateAsync("20261214083403_AddPaymentPackageVersions");
        var seed = await scope.SeedMatchAsync();
        await using var db = scope.CreateDbContext();
        await db.Users.Where(user => user.Id == seed.PlayerId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(user => user.Role, UserRole.ADMIN));
        var rooms = new RoomSessionService(db);
        var room = await rooms.CreateAsync(seed.HostId, new CreateRoomRequest(Guid.NewGuid(), "close-test", "asia"), default);
        var id = room.Data!.RoomInstanceId;
        var close = new CloseRoomRequest(Guid.NewGuid(), "Admin closed this room");
        Assert.True((await rooms.CloseAsync(seed.PlayerId, id, close, default)).IsSuccess);
        await db.Database.MigrateAsync();

        Assert.False((await rooms.AckCloseAsync(seed.PlayerId, id, default)).IsSuccess);
        Assert.Null((await rooms.GetForAdminAsync(seed.PlayerId, id, default)).Data!.HostExecutedAtUtc);
        var action = db.AdminModerationActions.Where(row => row.Id == close.ActionId);
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() =>
            action.ExecuteUpdateAsync(setters => setters.SetProperty(row => row.HostExecutedAtUtc, row => row.CreatedAtUtc.AddMinutes(-1))));
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() =>
            action.ExecuteUpdateAsync(setters => setters.SetProperty(row => row.HostExecutedAtUtc, DateTime.UtcNow)
                .SetProperty(row => row.Reason, "Changed")));
        Assert.True((await rooms.AckCloseAsync(seed.HostId, id, default)).IsSuccess);
        var confirmed = (await rooms.GetForAdminAsync(seed.PlayerId, id, default)).Data!.HostExecutedAtUtc;
        Assert.NotNull(confirmed);
        Assert.True((await rooms.AckCloseAsync(seed.HostId, id, default)).IsSuccess);
        var listed = Assert.Single((await rooms.ListForAdminAsync(seed.PlayerId, default)).Data!);
        Assert.Equal(confirmed, listed.HostExecutedAtUtc);

        await Assert.ThrowsAsync<Npgsql.PostgresException>(() =>
            action.ExecuteUpdateAsync(setters => setters.SetProperty(row => row.HostExecutedAtUtc, DateTime.UtcNow.AddMinutes(1))));
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() =>
            action.ExecuteUpdateAsync(setters => setters.SetProperty(row => row.HostExecutedAtUtc, (DateTime?)null)));
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() => action.ExecuteDeleteAsync());
    }

    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task KickAcknowledgementMigrationPreservesExistingActionsAndProtectsTheirHistory()
    {
        await using var scope = await PostgresScope.CreateAsync("20261211062507_AddPingSamplesAndReplayIndex");
        var seed = await scope.SeedMatchAsync(mapId: "SciFi");
        await using var db = scope.CreateDbContext();
        var kick = new AdminModerationAction
        {
            Id = Guid.NewGuid(), TargetId = seed.MatchId, TargetUserId = seed.PlayerId, AdminUserId = seed.HostId,
            Action = "KICK_PLAYER", Reason = "Existing kick request", CreatedAtUtc = DateTime.UtcNow.AddMinutes(-1)
        };
        db.AdminModerationActions.Add(kick);
        await db.SaveChangesAsync();
        await db.Database.MigrateAsync();

        var service = new AdminModerationService(db);
        Assert.False((await service.AckKickAsync(seed.PlayerId, seed.MatchId, kick.Id, default)).IsSuccess);
        var acknowledged = await service.AckKickAsync(seed.HostId, seed.MatchId, kick.Id, default);
        Assert.True(acknowledged.IsSuccess);
        Assert.NotNull(acknowledged.Data!.HostExecutedAtUtc);
        Assert.Equal(acknowledged.Data.HostExecutedAtUtc,
            (await service.AckKickAsync(seed.HostId, seed.MatchId, kick.Id, default)).Data!.HostExecutedAtUtc);

        var action = db.AdminModerationActions.Where(row => row.Id == kick.Id);
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() =>
            action.ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Reason, "Changed")));
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() =>
            action.ExecuteUpdateAsync(setters => setters.SetProperty(row => row.HostExecutedAtUtc, (DateTime?)null)));
        var stored = await action.AsNoTracking().SingleAsync();
        Assert.Equal("Existing kick request", stored.Reason);
        Assert.NotNull(stored.HostExecutedAtUtc);
    }

    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task MatchJourneyUsesMaturePreviousMatchesAndFinalEvidencePerPlayer()
    {
        await using var scope = await PostgresScope.CreateAsync();
        await using var db = scope.CreateDbContext();
        var now = Now.UtcDateTime;
        Guid AddUser(string name)
        {
            var id = Guid.NewGuid();
            db.Users.Add(new User
            {
                Id = id, Username = name, Email = name + "@example.test", PasswordHash = "fixture",
                Role = UserRole.PLAYER, Status = UserStatus.ACTIVE, CreatedAt = now.AddDays(-7), UpdatedAt = now
            });
            return id;
        }

        MatchSeed AddMatch(Guid host, Guid client, string map, int hoursAgo, bool isPractice = false, bool hasResult = true,
            bool hasEnded = true, MatchOutcome outcome = MatchOutcome.WIN, string difficulty = "NORMAL")
        {
            var seed = new MatchSeed(Guid.NewGuid(), host, client);
            var start = now.AddHours(-hoursAgo);
            var end = start.AddMinutes(20);
            MatchPlayerBinding Bind(Guid user, int actor) => new()
            {
                Id = Guid.NewGuid(), MatchId = seed.MatchId, UserId = user, FusionActorNumber = actor,
                JoinProofId = Guid.NewGuid(), BoundAtUtc = start, LastSeenAtUtc = end, Participated = true
            };
            db.MatchAuthorityBindings.Add(new MatchAuthorityBinding
            {
                MatchId = seed.MatchId, FusionSessionName = seed.MatchId.ToString("N"), HostUserId = host,
                MaxPlayers = 4, MapId = map, Difficulty = difficulty, StartedAtUtc = start, EndedAtUtc = hasEnded ? end : null,
                CreatedAtUtc = start, UpdatedAtUtc = end, LeaseExpiresAtUtc = end,
                Status = hasEnded ? MatchAuthorityStatus.Ended : MatchAuthorityStatus.InMatch,
                MatchPurpose = isPractice ? "PRACTICE" : "PRODUCTION", Players = [Bind(host, 1), Bind(client, 2)]
            });
            if (!hasResult) return seed;
            var result = CreateStoredResult(seed);
            result.Outcome = outcome;
            result.StartedAtUtc = start;
            result.EndedAtUtc = end;
            result.Players =
            [
                new MatchResultPlayer { MatchId = seed.MatchId, UserId = host },
                new MatchResultPlayer { MatchId = seed.MatchId, UserId = client }
            ];
            db.MatchResults.Add(result);
            return seed;
        }

        var host = AddUser("journey-host");
        var client = AddUser("journey-client");
        var first = AddMatch(host, client, "SciFi", 32);
        var practice = AddMatch(host, client, "SciFi", 31, isPractice: true);
        var different = AddMatch(host, client, "Scene_A", 23);
        var same = AddMatch(host, client, "SciFi", 19);
        var recent = AddMatch(AddUser("recent-host"), AddUser("recent-client"), "SciFi", 4);
        AddMatch(host, client, "Scene_A", 3, hasResult: false);
        AddMatch(host, client, "SciFi", 2, hasResult: false, hasEnded: false);
        await db.SaveChangesAsync();

        var differentClient = await db.MatchPlayerBindings.SingleAsync(p => p.MatchId == different.MatchId
            && p.UserId == first.PlayerId);
        differentClient.Participated = false;
        var kicked = await db.MatchPlayerBindings.SingleAsync(p => p.MatchId == different.MatchId && p.UserId == first.HostId);
        kicked.KickedAtUtc = now.AddHours(-23).AddMinutes(8);
        var kick = new AdminModerationAction
        {
            Id = Guid.NewGuid(), TargetId = different.MatchId, TargetUserId = host, AdminUserId = client,
            Action = "KICK_PLAYER", Reason = "Fixture kick request", CreatedAtUtc = kicked.KickedAtUtc.Value
        };
        db.AdminModerationActions.Add(kick);
        var missingReason = await db.MatchResultPlayers.SingleAsync(p => p.MatchId == recent.MatchId
            && p.UserId == recent.PlayerId);
        missingReason.Disconnected = true;
        (await db.MatchResultPlayers.SingleAsync(p => p.MatchId == first.MatchId && p.UserId == first.HostId)).Disconnected = true;
        (await db.MatchResultPlayers.SingleAsync(p => p.MatchId == same.MatchId && p.UserId == same.PlayerId)).Disconnected = true;

        MatchConnectionEvent Event(MatchSeed seed, Guid user, MatchConnectionKind kind, int hoursAgo, int offset) => new()
        {
            MatchId = seed.MatchId, UserId = user, Kind = kind, EventId = Guid.NewGuid(),
            RecordedAtUtc = now.AddHours(-hoursAgo).AddMinutes(offset)
        };
        db.MatchConnectionEvents.AddRange(
            Event(first, first.HostId, MatchConnectionKind.PlayerLeft, 32, 12),
            Event(first, first.HostId, MatchConnectionKind.PlayerDisconnected, 32, 13),
            Event(first, first.PlayerId, MatchConnectionKind.PlayerDisconnected, 32, 8),
            Event(first, first.PlayerId, MatchConnectionKind.PlayerReconnected, 32, 10),
            Event(same, same.PlayerId, MatchConnectionKind.PlayerDisconnected, 19, 5),
            Event(practice, practice.PlayerId, MatchConnectionKind.PlayerLeft, 31, 8));
        foreach (var minute in new[] { 6, 8 })
        {
            var started = now.AddHours(-19).AddMinutes(minute);
            db.MatchClientTimings.Add(new MatchClientTiming
            {
                MatchId = same.MatchId, UserId = same.PlayerId, AttemptId = Guid.NewGuid(), Kind = MatchClientTimingKind.Reconnect,
                RecordedAtUtc = started, StartedAtUtc = started, FinishedAtUtc = started.AddSeconds(20),
                Outcome = MatchClientTimingOutcome.Failed, DurationMilliseconds = 20_000
            });
        }
        await db.SaveChangesAsync();

        var report = await AdminMatchAnalyticsReport.ReadAsync(db, now, 7, "SciFi", null, default);
        var replay = Assert.Single(report.ReplayByMap);
        Assert.Equal(2, replay.Observed);
        Assert.Equal(2, replay.PlayedAgain);
        Assert.Equal(2, replay.KnownNextMap);
        Assert.Equal(1, replay.SameMap);
        Assert.Equal(2, replay.KnownNextMode);
        Assert.Equal(2, replay.SameMode);
        Assert.Equal(38_400d, replay.MedianSecondsToNext);
        Assert.Equal(38_400d, replay.AverageSecondsToNext);
        Assert.Equal(6, report.Activity.AllMapStarts);
        Assert.Equal(4, report.Activity.Players);
        Assert.Equal(2, report.Activity.SingleStartPlayers);
        Assert.Equal(1, report.Activity.SecondMatchPlayers);
        var scifiActivity = Assert.Single(report.Activity.Maps);
        Assert.Equal(4, scifiActivity.Started);
        Assert.Equal(4, scifiActivity.Players);
        Assert.Equal(3, scifiActivity.Ended);
        Assert.Equal(3, scifiActivity.WithResult);
        var departure = Assert.Single(report.DeparturesByMap);
        Assert.Equal(1, departure.Voluntary);
        Assert.Equal(1, departure.NotReconnected);
        Assert.Equal(1, departure.Unclear);
        Assert.Equal(0, departure.Removed);
        Assert.Equal(1, departure.AfterFailedReconnect);
        Assert.Equal(new AdminDepartureBreakdownRow("EXPEDITION", 1, 1, 0, 1, AfterFailedReconnect: 1), Assert.Single(report.DeparturesByMode));
        Assert.Equal(new AdminDepartureBreakdownRow("NORMAL", 1, 1, 0, 1, AfterFailedReconnect: 1), Assert.Single(report.DeparturesByDifficulty));
        Assert.Equal(new AdminSevenDayReturn(0, 0), report.AfterLeaving);
        Assert.Equal(new AdminDepartureRate(5, 2, 2, 1), report.DepartureRate);
        var flooded = await AdminMatchAnalyticsReport.ReadAsync(db, now, 7, "Scene_A", "NORMAL", default);
        Assert.Empty(flooded.ReplayByMap);
        Assert.Equal(0, Assert.Single(flooded.DeparturesByMap).Removed);
        Assert.Equal(1, Assert.Single(flooded.DeparturesByMap).PendingRemoval);
        Assert.Equal(new AdminDepartureRate(1, 0, 0, 0), flooded.DepartureRate);
        Assert.Equal(6, flooded.Activity.AllMapStarts);
        Assert.Equal(1, flooded.Activity.SingleStartPlayers);
        Assert.Equal(1, flooded.Activity.SecondMatchPlayers);
        var floodedActivity = Assert.Single(flooded.Activity.Maps);
        Assert.Equal(2, floodedActivity.Started);
        Assert.Equal(2, floodedActivity.Ended);
        Assert.Equal(1, floodedActivity.WithResult);
        Assert.Equal(new AdminDepartureTiming(1, 0, 0, 720), report.DepartureTiming);
        Assert.Equal(new AdminReplayAfterMatchRow("WIN", 1, 1, 1, 1), Assert.Single(report.ReplayAfterMatch, row => row.Outcome == "WIN"));
        Assert.Equal(new AdminReplayAfterMatchRow("LEFT", 1, 1, 1, 1), Assert.Single(report.ReplayAfterMatch, row => row.Outcome == "LEFT"));
        Assert.DoesNotContain(report.ReplayAfterMatch, row => row.Outcome == "DISCONNECTED");
        kick.HostExecutedAtUtc = now.AddHours(-23).AddMinutes(21);
        await db.SaveChangesAsync();
        var mature = await AdminMatchAnalyticsReport.ReadAsync(db, now.AddHours(6), 7, null, "NORMAL", default);
        Assert.Collection(mature.ReplayByMap,
            row => { Assert.Equal("Scene_A", row.MapId); Assert.Equal(2, row.Observed); },
            row => { Assert.Equal("SciFi", row.MapId); Assert.Equal(4, row.Observed); });
        Assert.Equal(new AdminReplayAfterMatchRow("DISCONNECTED", 1, 1, 1, 1),
            Assert.Single(mature.ReplayAfterMatch, row => row.Outcome == "DISCONNECTED"));
        var acknowledged = Assert.Single(mature.DeparturesByMap, row => row.MapId == "Scene_A");
        Assert.Equal(1, acknowledged.Removed);
        Assert.Equal(0, acknowledged.PendingRemoval);

        db.MatchConnectionEvents.AddRange(
            Event(first, first.PlayerId, MatchConnectionKind.PlayerLeft, 32, 3),
            Event(same, same.HostId, MatchConnectionKind.PlayerLeft, 19, 3),
            Event(same, same.PlayerId, MatchConnectionKind.PlayerLeft, 19, 5));
        AddMatch(host, client, "Scene_B", 34, outcome: MatchOutcome.LOSE);
        await db.SaveChangesAsync();

        var withEarlyLeaves = await AdminMatchAnalyticsReport.ReadAsync(db, now, 7, "SciFi", "NORMAL", default);
        Assert.Equal(new AdminDepartureTiming(3, 1, 1, 300), withEarlyLeaves.DepartureTiming);
        Assert.Equal(new AdminReplayAfterMatchRow("LEFT", 1, 1, 1, 1),
            Assert.Single(withEarlyLeaves.ReplayAfterMatch, row => row.Outcome == "LEFT"));
        var purge = await AdminMatchAnalyticsReport.ReadAsync(db, now, 7, "Scene_B", "NORMAL", default);
        Assert.Equal(new AdminReplayAfterMatchRow("LOSE", 2, 2, 2, 2), Assert.Single(purge.ReplayAfterMatch));
        Assert.Null(purge.DepartureTiming.MedianSeconds);

        var returned = AddUser("seven-day-returned");
        var absent = AddUser("seven-day-absent");
        var earlier = AddMatch(returned, absent, "Scene_B", 24 * 40, difficulty: "HARD");
        var watched = AddMatch(returned, absent, "Scene_B", 24 * 10, hasResult: false, difficulty: "HARD");
        var repeatLeave = AddMatch(returned, absent, "Scene_B", 24 * 8, difficulty: "HARD");
        AddMatch(returned, AddUser("other-map"), "Salvage_SciFi", 24 * 2);
        db.MatchConnectionEvents.AddRange(
            Event(earlier, absent, MatchConnectionKind.PlayerLeft, 24 * 40, 5),
            Event(watched, returned, MatchConnectionKind.PlayerLeft, 24 * 10, 5),
            Event(watched, absent, MatchConnectionKind.PlayerLeft, 24 * 10, 5),
            Event(repeatLeave, returned, MatchConnectionKind.PlayerLeft, 24 * 8, 4),
            Event(repeatLeave, absent, MatchConnectionKind.PlayerLeft, 24 * 8, 5));
        await db.SaveChangesAsync();

        var history = await AdminMatchAnalyticsReport.ReadAsync(db, now, 30, null, null, default);
        Assert.Equal(4, history.Activity.SecondMatchPlayers);
        Assert.Equal(new AdminDepartureBreakdownRow("PURGE", 4, 0, 0, 0),
            Assert.Single(history.DeparturesByMode, row => row.Key == "PURGE"));
        Assert.Equal(new AdminDepartureBreakdownRow("HARD", 4, 0, 0, 0),
            Assert.Single(history.DeparturesByDifficulty, row => row.Key == "HARD"));
        var hard = await AdminMatchAnalyticsReport.ReadAsync(db, now, 30, "Scene_B", "HARD", default);
        Assert.Equal(2, hard.Activity.SecondMatchPlayers);
        Assert.Equal(new AdminSevenDayReturn(2, 1), hard.AfterLeaving);
        Assert.Equal(new AdminDepartureRate(2, 0, 0, 0), hard.DepartureRate);
        Assert.Equal(new AdminReplayAfterMatchRow("LEFT", 4, 0, 2, 0), Assert.Single(hard.ReplayAfterMatch, row => row.Outcome == "LEFT"));

        var repeatedHost = await db.MatchResultPlayers.SingleAsync(p => p.MatchId == same.MatchId && p.UserId == same.HostId);
        repeatedHost.Disconnected = true;
        await db.SaveChangesAsync();
        var repeated = await AdminMatchAnalyticsReport.ReadAsync(db, now, 7, "SciFi", null, default);
        Assert.Equal(new AdminDepartureRate(5, 3, 2, 1), repeated.DepartureRate);
    }
}
