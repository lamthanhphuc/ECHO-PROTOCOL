using EchoProtocol.Api.Entities;
using EchoProtocol.Api.Enums;
using EchoProtocol.Api.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace EchoProtocol.Api.Tests;

public sealed partial class MatchResultPostgreSqlIntegrationTests
{
    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task GameActivityUsesVietnamDaysAndCountsOnlyMatureNewPlayerCohorts()
    {
        await using var scope = await PostgresScope.CreateAsync("20261211035655_AddMatchConnectionEvents");
        await using var db = scope.CreateDbContext();
        var beforeMidnight = new DateTime(2026, 12, 1, 16, 59, 58, DateTimeKind.Utc);
        User NewUser(string username, DateTime created, UserRole role = UserRole.PLAYER) => new()
        {
            Id = Guid.NewGuid(), Username = username, Email = username + "@example.test", PasswordHash = "fixture",
            Role = role, Status = UserStatus.ACTIVE, CreatedAt = created, UpdatedAt = created
        };
        var returning = NewUser("returns", beforeMidnight.AddHours(-1));
        var oneDayOnly = NewUser("one-day", beforeMidnight.AddHours(-1));
        var lateReturn = NewUser("late-return", beforeMidnight.AddHours(-1));
        var existing = NewUser("existing", beforeMidnight.AddDays(-15));
        var admin = NewUser("admin", beforeMidnight.AddHours(-1), UserRole.ADMIN);
        db.Users.AddRange(returning, oneDayOnly, lateReturn, existing, admin);
        await db.SaveChangesAsync();
        await db.Database.MigrateAsync();
        var noData = await GameActivityService.ReadAsync(db, beforeMidnight, 7, default);
        Assert.Null(noData.CoverageFrom);
        Assert.All(noData.Daily, day => Assert.Null(day.Players));

        async Task Observe(Guid user, DateTime time)
        {
            await using var independent = scope.CreateDbContext();
            await GameActivityService.ObserveAsync(independent, user, time, default);
        }
        await Task.WhenAll(Observe(returning.Id, beforeMidnight), Observe(returning.Id, beforeMidnight));
        await Observe(returning.Id, beforeMidnight.AddSeconds(3));
        await Observe(oneDayOnly.Id, beforeMidnight.AddSeconds(3));
        await Observe(lateReturn.Id, beforeMidnight);
        await Observe(lateReturn.Id, beforeMidnight.AddDays(2));
        await Observe(existing.Id, beforeMidnight.AddDays(2));
        await Observe(admin.Id, beforeMidnight.AddDays(2));

        void AddStart(User user, int hours, string purpose)
        {
            var start = beforeMidnight.AddHours(hours);
            var matchId = Guid.NewGuid();
            db.MatchAuthorityBindings.Add(new MatchAuthorityBinding
            {
                MatchId = matchId, HostUserId = user.Id, FusionSessionName = matchId.ToString("N"),
                MapId = "SciFi", Difficulty = "NORMAL", StartedAtUtc = start, MatchPurpose = purpose, MaxPlayers = 4,
                CreatedAtUtc = start, UpdatedAtUtc = start, LeaseExpiresAtUtc = start.AddHours(1),
                Status = MatchAuthorityStatus.InMatch,
                Players = [new MatchPlayerBinding
                {
                    Id = Guid.NewGuid(), MatchId = matchId, UserId = user.Id, JoinProofId = Guid.NewGuid(),
                    FusionActorNumber = 1, BoundAtUtc = start, LastSeenAtUtc = start, Participated = true
                }]
            });
        }
        AddStart(returning, 1, "PRODUCTION");
        AddStart(returning, 2, "PRODUCTION");
        AddStart(oneDayOnly, 1, "PRODUCTION");
        AddStart(oneDayOnly, 2, "PRACTICE");
        await db.SaveChangesAsync();

        var report = await GameActivityService.ReadAsync(db, beforeMidnight.AddDays(3), 7, default);
        Assert.Equal(new DateOnly(2026, 12, 1), report.CoverageFrom);
        Assert.Equal(new int?[] { null, null, null, 2, 2, 2, 0 }, report.Daily.Select(day => day.Players));
        Assert.Null(report.SevenDayPlayers);
        Assert.Null(report.ThirtyDayPlayers);
        Assert.Equal(3, report.Players.Registrations);
        Assert.Equal(3, Assert.Single(report.Daily, day => day.Date == new DateOnly(2026, 12, 1)).Registrations);
        Assert.Null(report.Players.ReturningPlayers);
        var d1 = Assert.Single(report.Retention, item => item.Day == 1);
        Assert.Equal(3, d1.Eligible);
        Assert.Equal(1, d1.Returned);
        Assert.Equal(2, d1.ReturnedOnOrAfter);
        Assert.Equal(0, Assert.Single(report.Retention, item => item.Day == 3).Eligible);
        Assert.Equal(6, await db.GameActivityDays.CountAsync());
        Assert.Equal(5, await db.Users.CountAsync());
        var funnel = Assert.IsType<EchoProtocol.Api.DTOs.Admin.AdminEngagementFunnel>(report.Funnel);
        Assert.Equal(3, funnel.Registered);
        Assert.Equal(3, funnel.OpenedGame);
        Assert.Equal(2, funnel.EnteredMatch);
        Assert.Equal(1, funnel.PlayedAgain);
        Assert.Equal(7200d, funnel.AverageSecondsToFirstMatch);
    }
}
