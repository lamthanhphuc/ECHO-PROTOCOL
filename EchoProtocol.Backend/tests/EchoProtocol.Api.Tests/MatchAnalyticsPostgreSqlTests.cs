using EchoProtocol.Api.Common;
using EchoProtocol.Api.Controllers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using EchoProtocol.Api.DTOs.Admin;
using EchoProtocol.Api.Entities;
using EchoProtocol.Api.Enums;
using EchoProtocol.Api.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace EchoProtocol.Api.Tests;

public sealed partial class MatchResultPostgreSqlIntegrationTests
{
    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task MatchStartsUseVietnamCalendarAndShareAcrossMapsWithinDifficulty()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var midnight = Now.UtcDateTime.Date.AddHours(17);
        await scope.SeedMatchAsync(mapId: "SciFi", startedAtUtc: midnight.AddSeconds(-1));
        await scope.SeedMatchAsync(mapId: "Scene_A", startedAtUtc: midnight);
        await scope.SeedMatchAsync(mapId: "Scene_B", difficulty: "HARD");
        await scope.SeedMatchAsync(mapId: "SciFi", difficulty: "NORMAL", lobby: true);
        await scope.SeedMatchAsync(mapId: "SciFi", difficulty: "NORMAL", testOnly: true);
        await using var db = scope.CreateDbContext();

        var normal = await AdminMatchAnalyticsReport.ReadAsync(db, midnight.AddHours(1), 7, null, "NORMAL", default);
        Assert.Equal(new[] { new AdminMatchStartDay(new DateOnly(2026, 9, 20), 1),
            new AdminMatchStartDay(new DateOnly(2026, 9, 21), 1) }, normal.Activity.StartsByDay);
        Assert.All(normal.Activity.StartsByMapAndDifficulty, row => Assert.Equal(2, row.DifficultyTotal));

        var filtered = await AdminMatchAnalyticsReport.ReadAsync(db, midnight.AddHours(1), 7, "SciFi", "NORMAL", default);
        Assert.Equal(new AdminMatchStartDay(new DateOnly(2026, 9, 20), 1), Assert.Single(filtered.Activity.StartsByDay));
        Assert.Equal(new AdminMapDifficultyShare("SciFi", "NORMAL", 1, 2),
            Assert.Single(filtered.Activity.StartsByMapAndDifficulty));
    }

    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task MatchAnalyticsUsesVerifiedResultsAndFiltersConnectionEvidence()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var production = await scope.SeedRewardMatchAsync(mapId: "SciFi");
        var qa = await scope.SeedRewardMatchAsync(testOnly: true);
        var otherMap = await scope.SeedRewardMatchAsync(mapId: "Scene_A");
        await scope.SeedMatchAsync(mapId: "Scene_B", difficulty: "HARD");
        await scope.SeedMatchAsync(mapId: "Salvage_SciFi", difficulty: "EASY");
        await scope.SeedMatchAsync(mapId: "Scene_B", difficulty: "EASY", lobby: true);
        await using var db = scope.CreateDbContext();
        var result = await db.MatchResults.SingleAsync(item => item.MatchId == production.MatchId);
        result.EvidenceVersion = 1;
        result.ObjectiveCompletion = .75m;
        var player = await db.MatchResultPlayers.SingleAsync(item => item.MatchId == production.MatchId
            && item.UserId == production.PlayerId);
        player.EvidenceComplete = true;
        var host = await db.MatchResultPlayers.SingleAsync(item => item.MatchId == production.MatchId
            && item.UserId == production.HostId);
        host.EvidenceComplete = true;
        player.DownedCount = 2;
        player.ReviveCount = 1;
        player.DetectionCount = 3;
        player.ObjectiveContribution = 4;
        player.ObjectiveActions = 4;
        MatchConnectionEvent Event(MatchSeed match, MatchConnectionKind kind, DateTime time, Guid? user = null) => new()
        {
            MatchId = match.MatchId, UserId = user ?? match.PlayerId, EventId = Guid.NewGuid(),
            Kind = kind, RecordedAtUtc = time
        };
        var now = Now.UtcDateTime;
        db.MatchConnectionEvents.AddRange(
            Event(production, MatchConnectionKind.PlayerDisconnected, now.AddMinutes(-1)),
            Event(production, MatchConnectionKind.PlayerReconnected, now.AddSeconds(-20)),
            Event(production, MatchConnectionKind.PlayerDisconnected, now.AddMinutes(-2)),
            Event(production, MatchConnectionKind.PlayerLeft, now),
            Event(production, MatchConnectionKind.PlayerLeft, now.AddSeconds(-16), production.HostId),
            Event(production, MatchConnectionKind.PlayerDisconnected, now.AddSeconds(-15), production.HostId),
            Event(otherMap, MatchConnectionKind.PlayerDisconnected, now.AddSeconds(-10)),
            Event(qa, MatchConnectionKind.PlayerLeft, now),
            Event(otherMap, MatchConnectionKind.HandoffRestoreFailed, now),
            Event(production, MatchConnectionKind.HandoffSnapshotFailed, now.AddDays(-10)));
        await db.SaveChangesAsync();

        var report = await AdminMatchAnalyticsReport.ReadAsync(db, now, 7, "SciFi", "NORMAL", default);
        var controller = new AdminController(new AdminQueryService(db), NullLogger<AdminController>.Instance);
        foreach (var scopeName in new[] { "officialStarts", "officialResults" })
        {
            var start = scopeName == "officialStarts";
            var from = report.From.ToDateTime(TimeOnly.MinValue);
            var through = report.Through.ToDateTime(TimeOnly.MinValue);
            var response = await controller.MatchLogs(new AdminMatchesQuery
            {
                ReportScope = scopeName, ObservedAtUtc = report.ObservedAtUtc, Maps = "SciFi", Difficulties = "NORMAL",
                StartedFrom = start ? from : null, StartedTo = start ? through : null,
                EndedFrom = start ? null : from, EndedTo = start ? null : through
            }, db, default);
            var logs = Assert.IsType<ApiResponse<AdminPagedResponse<AdminMatchResponse>>>(Assert.IsType<OkObjectResult>(response).Value).Data!;
            Assert.Equal(production.MatchId, Assert.Single(logs.Items).MatchId);
        }
        var row = Assert.Single(report.Results);
        Assert.Equal(1, row.Results);
        Assert.Equal(1, row.Wins);
        Assert.Equal(120d, row.AverageWinSeconds);
        Assert.Null(row.AverageLossSeconds);
        Assert.Equal(2, row.EndedParticipants);
        Assert.Equal(2, row.Survivors);
        Assert.Equal(2, report.Participation.Players);
        Assert.Equal(2, report.Participation.Participations);
        Assert.Equal(2, report.Participation.SingleMatchPlayers);
        var team = Assert.Single(report.Participation.TeamSizes);
        Assert.Equal(2, team.Players);
        Assert.Equal(1, team.Matches);
        Assert.Equal(.75m, row.ObjectiveCompletion);
        var gameplay = Assert.Single(report.Gameplay);
        Assert.Equal(2, gameplay.Participations);
        Assert.Equal(2, gameplay.Downed);
        Assert.Equal(1, gameplay.Revived);
        Assert.Equal(4, gameplay.ObjectiveActions);
        Assert.Null(gameplay.RescueActions);
        var disconnect = Assert.Single(report.Connections, item => item.Kind == MatchConnectionKind.PlayerDisconnected);
        Assert.Equal(3, disconnect.Events);
        Assert.Equal(1, disconnect.Matches);
        Assert.Equal(3, report.Connections.Count);
        Assert.Equal(2, report.Disconnections.ObservedParticipations);
        Assert.Equal(1, report.Disconnections.DisconnectedParticipations);
        Assert.Equal(new AdminMatchStartCount("EXPEDITION", "NORMAL", 1), Assert.Single(report.Activity.StartsByModeAndDifficulty));
        Assert.True(report.ConnectionCoverageFrom < report.From);

        var flooded = await AdminMatchAnalyticsReport.ReadAsync(db, now, 7, "Scene_A", null, default);
        var floodedRow = Assert.Single(flooded.Results);
        Assert.Equal("Scene_A", floodedRow.MapId);
        Assert.Null(floodedRow.ObjectiveCompletion);
        Assert.Contains(flooded.Connections, row => row.Kind == MatchConnectionKind.HandoffRestoreFailed);
        Assert.Equal(0, flooded.Disconnections.ObservedParticipations);
        var hard = await AdminMatchAnalyticsReport.ReadAsync(db, now, 7, null, "HARD", default);
        Assert.Empty(hard.Results);
        Assert.Empty(hard.Connections);
        Assert.Equal(0, hard.Participation.Players);
        Assert.Empty(hard.Participation.TeamSizes);
        Assert.Equal(new AdminMatchStartCount("PURGE", "HARD", 1), Assert.Single(hard.Activity.StartsByModeAndDifficulty));
        var allStarts = await AdminMatchAnalyticsReport.ReadAsync(db, now, 7, null, null, default);
        Assert.Equal(4, allStarts.Activity.AllMapStarts);
        Assert.Contains(new AdminMatchStartCount("EXPEDITION", "NORMAL", 2), allStarts.Activity.StartsByModeAndDifficulty);
        Assert.Contains(new AdminMatchStartCount("SALVAGE", "EASY", 1), allStarts.Activity.StartsByModeAndDifficulty);
        Assert.Equal(new AdminDepartureRate(0, 0, 0, 0), hard.DepartureRate);
        Assert.Equal(new AdminHostHandoffEvidence(0, 0, 0), report.HostHandoff);
        Assert.Equal(new AdminHostHandoffEvidence(0, 1, 0), flooded.HostHandoff);

        var confirmedOnly = await scope.SeedRewardMatchAsync(mapId: "SciFi");
        var loss = await db.MatchResults.SingleAsync(item => item.MatchId == confirmedOnly.MatchId);
        loss.Outcome = MatchOutcome.LOSE;
        loss.DurationSeconds = 600;
        db.MatchConnectionEvents.AddRange(
            Event(confirmedOnly, MatchConnectionKind.HostTransferred, now),
            Event(confirmedOnly, MatchConnectionKind.HostTransferred, now.AddMinutes(-1)),
            Event(production, MatchConnectionKind.HostTransferred, now.AddMinutes(-2)),
            Event(production, MatchConnectionKind.HandoffRestoreFailed, now),
            Event(production, MatchConnectionKind.HandoffAuthorityRejected, now),
            Event(qa, MatchConnectionKind.HandoffAuthorityRejected, now));
        await db.SaveChangesAsync();

        var handoffs = await AdminMatchAnalyticsReport.ReadAsync(db, now, 7, null, "NORMAL", default);
        Assert.Equal(new AdminHostHandoffEvidence(1, 1, 1), handoffs.HostHandoff);
        var scifi = await AdminMatchAnalyticsReport.ReadAsync(db, now, 7, "SciFi", "NORMAL", default);
        Assert.Equal(new AdminHostHandoffEvidence(1, 0, 1), scifi.HostHandoff);
        var durations = Assert.Single(scifi.Results);
        Assert.Equal(360d, durations.AverageSeconds);
        Assert.Equal(120d, durations.AverageWinSeconds);
        Assert.Equal(600d, durations.AverageLossSeconds);
    }
}
