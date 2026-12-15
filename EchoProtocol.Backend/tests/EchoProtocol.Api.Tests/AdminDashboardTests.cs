using EchoProtocol.Api.Common;
using EchoProtocol.Api.Controllers;
using EchoProtocol.Api.DTOs.Admin;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using EchoProtocol.Api.Data;
using EchoProtocol.Api.Entities;
using EchoProtocol.Api.Enums;
using EchoProtocol.Api.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace EchoProtocol.Api.Tests;

public sealed class AdminDashboardTests
{
    [Fact]
    public async Task CountsOnlyCurrentLiveRoomRosterAndLabelsStaleRoomsSeparately()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        var now = DateTime.UtcNow;
        var host = Guid.NewGuid();
        var connected = Guid.NewGuid();
        var kicked = Guid.NewGuid();
        var stale = Guid.NewGuid();
        var roomId = Guid.NewGuid();
        var staleRoomId = Guid.NewGuid();
        var matchId = Guid.NewGuid();
        var staleMatchId = Guid.NewGuid();
        db.Users.AddRange(new[] { host, connected, kicked, stale }.Select((id, index) => new User
        {
            Id = id, Username = $"dashboard-{index}", Email = $"dashboard-{index}@test.invalid",
            PasswordHash = "hash", Role = UserRole.PLAYER, Status = UserStatus.ACTIVE
        }));
        db.RoomSessions.AddRange(
            new RoomSession { Id = roomId, CreateRequestId = Guid.NewGuid(), FusionSessionName = "live-room",
                Region = "asia", HostUserId = host, CreatedAtUtc = now.AddMinutes(-2), ActivatedAtUtc = now.AddMinutes(-1),
                LeaseExpiresAtUtc = now.AddMinutes(1), CurrentMatchId = matchId, MatchPublished = true },
            new RoomSession { Id = staleRoomId, CreateRequestId = Guid.NewGuid(), FusionSessionName = "stale-room",
                Region = "asia", HostUserId = stale, CreatedAtUtc = now.AddMinutes(-3), ActivatedAtUtc = now.AddMinutes(-2),
                LeaseExpiresAtUtc = now.AddMinutes(-1), CurrentMatchId = staleMatchId, MatchPublished = true });
        db.MatchAuthorityBindings.AddRange(
            new MatchAuthorityBinding { MatchId = matchId, RoomSessionId = roomId, FusionSessionName = "live-room", HostUserId = host,
                MaxPlayers = 4, Status = MatchAuthorityStatus.InMatch, CreatedAtUtc = now, UpdatedAtUtc = now,
                LeaseExpiresAtUtc = now.AddMinutes(1) },
            new MatchAuthorityBinding { MatchId = staleMatchId, RoomSessionId = staleRoomId, FusionSessionName = "stale-room", HostUserId = stale,
                MaxPlayers = 4, Status = MatchAuthorityStatus.InMatch, CreatedAtUtc = now, UpdatedAtUtc = now,
                LeaseExpiresAtUtc = now.AddMinutes(1) });
        db.MatchPlayerBindings.AddRange(new[]
        {
            new MatchPlayerBinding { Id = Guid.NewGuid(), MatchId = matchId, UserId = host, FusionActorNumber = 1, JoinProofId = Guid.NewGuid(), BoundAtUtc = now, LastSeenAtUtc = now },
            new MatchPlayerBinding { Id = Guid.NewGuid(), MatchId = matchId, UserId = connected, FusionActorNumber = 2, JoinProofId = Guid.NewGuid(), BoundAtUtc = now, LastSeenAtUtc = now },
            new MatchPlayerBinding { Id = Guid.NewGuid(), MatchId = matchId, UserId = kicked, FusionActorNumber = 3, JoinProofId = Guid.NewGuid(), BoundAtUtc = now, LastSeenAtUtc = now, KickedAtUtc = now },
            new MatchPlayerBinding { Id = Guid.NewGuid(), MatchId = staleMatchId, UserId = stale, FusionActorNumber = 1, JoinProofId = Guid.NewGuid(), BoundAtUtc = now, LastSeenAtUtc = now }
        });
        await db.SaveChangesAsync();

        var result = await new AdminDashboardService(db).GetAsync(default);
        Assert.Equal(2, result.OnlinePlayersEstimate);
        Assert.Equal(1, result.ActiveRooms);
        Assert.Equal(1, result.ActiveMatches);
        Assert.Equal(4, result.RegisteredPlayers);
        Assert.Equal(2, result.RecentRooms.Count);
        Assert.Equal("live-room", result.RecentRooms[0].FusionSessionName);
        Assert.True(result.RecentRooms[0].MatchInProgress);
        Assert.False(result.RecentRooms[1].MatchInProgress);

        var users = new AdminQueryService(db);
        var online = await users.GetUsersAsync(new AdminUsersQuery { OnlineEstimateOnly = true });
        Assert.Equal(result.OnlinePlayersEstimate, online.Data!.TotalItems);
        Assert.Equal(new[] { host, connected }.Order(), online.Data.Items.Select(player => player.UserId).Order());

        var controller = new AdminController(users, NullLogger<AdminController>.Instance);
        var filtered = Assert.IsType<OkObjectResult>(await controller.MatchLogs(
            new AdminMatchesQuery { ActiveRoomOnly = true, RoomCode = "ROOM", Statuses = "InMatch" }, db, default));
        var page = Assert.IsType<ApiResponse<AdminPagedResponse<AdminMatchResponse>>>(filtered.Value).Data!;
        Assert.Equal(matchId, Assert.Single(page.Items).MatchId);

        var missed = Assert.IsType<OkObjectResult>(await controller.MatchLogs(
            new AdminMatchesQuery { ActiveRoomOnly = true, RoomCode = "stale" }, db, default));
        Assert.Empty(Assert.IsType<ApiResponse<AdminPagedResponse<AdminMatchResponse>>>(missed.Value).Data!.Items);

        var live = Assert.IsType<OkObjectResult>(await controller.MatchLogs(
            new AdminMatchesQuery { LiveOnly = true, Status = MatchAuthorityStatus.InMatch }, db, default));
        var livePage = Assert.IsType<ApiResponse<AdminPagedResponse<AdminMatchResponse>>>(live.Value).Data!;
        Assert.Equal(result.ActiveMatches, livePage.TotalItems);
        Assert.Equal(matchId, Assert.Single(livePage.Items).MatchId);
    }

    [Fact]
    public async Task ActivityCountsStartedMatchesAndDistinctParticipantsWithinVietnamDay()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        var now = new DateTime(2026, 12, 10, 19, 0, 0, DateTimeKind.Utc);
        var startOfDay = now.AddHours(-2);
        var host = Guid.NewGuid();
        var guest = Guid.NewGuid();
        db.Users.AddRange(
            new User { Id = host, Username = "period-host", Email = "period-host@test.invalid", PasswordHash = "hash" },
            new User { Id = guest, Username = "period-guest", Email = "period-guest@test.invalid", PasswordHash = "hash" });
        var missing = Match("missing", startOfDay, MatchAuthorityStatus.Ended);
        var complete = Match("complete", startOfDay.AddMinutes(5), MatchAuthorityStatus.Ended);
        var live = Match("live", startOfDay.AddHours(1), MatchAuthorityStatus.InMatch);
        db.MatchAuthorityBindings.AddRange(missing, complete, live,
            Match("lobby", null, MatchAuthorityStatus.Ended),
            Match("previous", startOfDay.AddSeconds(-1), MatchAuthorityStatus.Ended));
        db.MatchPlayerBindings.AddRange(Participation(missing, host, 1, true),
            Participation(complete, host, 1, true), Participation(live, guest, 1, false));
        db.MatchResults.Add(new MatchResult
        {
            MatchId = complete.MatchId, SubmittedByUserId = host, Outcome = MatchOutcome.WIN,
            StartedAtUtc = complete.StartedAtUtc!.Value, EndedAtUtc = now, SubmittedAtUtc = now,
            DurationSeconds = 6900, ObjectiveCompletion = 1, PlayerCount = 1, PayloadHash = new('a', 64)
        });
        await db.SaveChangesAsync();

        var dashboard = await new AdminDashboardService(db, new FixedClock(now)).GetAsync(default, days: 1);
        Assert.Equal(new AdminDashboardActivity(startOfDay, 1, 3, 1, 1, 1, 0, 0), dashboard.Activity);
        var controller = new AdminController(new AdminQueryService(db), NullLogger<AdminController>.Instance);
        var filtered = Assert.IsType<OkObjectResult>(await controller.MatchLogs(
            new AdminMatchesQuery { MissingResultOnly = true, StartedFrom = new DateTime(2026, 12, 11) },
            db, default));
        var page = Assert.IsType<ApiResponse<AdminPagedResponse<AdminMatchResponse>>>(filtered.Value).Data!;
        Assert.Equal(missing.MatchId, Assert.Single(page.Items).MatchId);

        var qa = Match("qa", startOfDay, MatchAuthorityStatus.Ended);
        qa.MatchPurpose = "QA";
        var practice = Match("practice", startOfDay, MatchAuthorityStatus.Ended);
        practice.MatchPurpose = "PRACTICE";
        var demo = Match("demo", startOfDay, MatchAuthorityStatus.Ended);
        var future = Match("future", now.AddMinutes(1), MatchAuthorityStatus.InMatch);
        db.MatchAuthorityBindings.AddRange(qa, practice, demo, future);
        db.MatchResults.Add(new MatchResult
        {
            MatchId = demo.MatchId, SubmittedByUserId = host, Outcome = MatchOutcome.WIN,
            Eligibility = "DEMO_REWARDED_V1", RewardStatus = MatchRewardStatus.Completed,
            StartedAtUtc = startOfDay, EndedAtUtc = now, SubmittedAtUtc = now,
            DurationSeconds = 7200, ObjectiveCompletion = 1, PlayerCount = 1, PayloadHash = new('b', 64)
        });
        await db.SaveChangesAsync();

        async Task<Guid[]> Ids(string scope, bool missingOnly = false, string? state = null)
        {
            var query = new AdminMatchesQuery
            {
                ReportScope = scope, ObservedAtUtc = now, MissingResultOnly = missingOnly, OperationState = state,
                StartedFrom = scope == "officialResults" ? null : new DateTime(2026, 12, 11),
                EndedFrom = scope == "officialResults" ? new DateTime(2026, 12, 11) : null
            };
            var ok = Assert.IsType<OkObjectResult>(await controller.MatchLogs(query, db, default));
            return Assert.IsType<ApiResponse<AdminPagedResponse<AdminMatchResponse>>>(ok.Value)
                .Data!.Items.Select(item => item.MatchId).Order().ToArray();
        }
        var operations = await Ids("operations");
        Assert.Equal(new[] { qa, practice, demo, missing, complete, live }.Select(m => m.MatchId).Order(), operations);
        var totals = (await new AdminDashboardService(db, new FixedClock(now)).GetAsync(default, 1)).Activity!;
        Assert.Equal(operations.Length, totals.Started);
        Assert.Equal(2, totals.WithResult);
        Assert.Equal(new[] { qa, practice, missing }.Select(m => m.MatchId).Order(), await Ids("operations", true));
        Assert.Equal(new[] { missing, complete, live }.Select(m => m.MatchId).Order(), await Ids("officialStarts"));
        Assert.Equal(complete.MatchId, Assert.Single(await Ids("officialResults")));
        Assert.IsType<BadRequestObjectResult>(await controller.MatchLogs(new AdminMatchesQuery { ReportScope = "unknown" }, db, default));

        var expired = Match("expired", startOfDay, MatchAuthorityStatus.InMatch);
        expired.LeaseExpiresAtUtc = now;
        var unclear = Match("unclear", startOfDay, MatchAuthorityStatus.Lobby);
        db.MatchAuthorityBindings.AddRange(expired, unclear);
        await db.SaveChangesAsync();
        var activity = (await new AdminDashboardService(db, new FixedClock(now)).GetAsync(default, 1)).Activity!;
        Assert.Equal(new AdminDashboardActivity(startOfDay, 1, 8, 2, 3, 1, 1, 1), activity);
        Assert.Equal(live.MatchId, Assert.Single(await Ids("operations", state: "inProgress")));
        Assert.Equal(expired.MatchId, Assert.Single(await Ids("operations", state: "expired")));
        Assert.Equal(unclear.MatchId, Assert.Single(await Ids("operations", state: "unclassified")));
        foreach (var invalid in new[]
        {
            new AdminMatchesQuery { ReportScope = "operations", OperationState = "unknown" },
            new AdminMatchesQuery { ReportScope = "officialStarts", OperationState = "expired" },
            new AdminMatchesQuery { StartedFrom = DateTime.MinValue },
            new AdminMatchesQuery { StartedTo = DateTime.MaxValue },
            new AdminMatchesQuery { EndedFrom = DateTime.MinValue },
            new AdminMatchesQuery { EndedTo = DateTime.MaxValue }
        })
            Assert.IsType<BadRequestObjectResult>(await controller.MatchLogs(invalid, db, default));

        MatchAuthorityBinding Match(string room, DateTime? start, MatchAuthorityStatus status) => new()
        {
            MatchId = Guid.NewGuid(), HostUserId = host, MaxPlayers = 4, FusionSessionName = room, Status = status,
            MapId = "SciFi", Difficulty = "NORMAL", MatchPurpose = "PRODUCTION", StartedAtUtc = start, CreatedAtUtc = start ?? now, UpdatedAtUtc = now, LeaseExpiresAtUtc = now.AddMinutes(1)
        };

        MatchPlayerBinding Participation(MatchAuthorityBinding match, Guid player, int actor, bool joined) => new()
        {
            Id = Guid.NewGuid(), MatchId = match.MatchId, UserId = player, FusionActorNumber = actor,
            JoinProofId = Guid.NewGuid(), BoundAtUtc = match.CreatedAtUtc, LastSeenAtUtc = now, Participated = joined
        };
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
