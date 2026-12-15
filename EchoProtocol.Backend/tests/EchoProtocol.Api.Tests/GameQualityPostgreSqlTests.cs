using EchoProtocol.Api.DTOs.Auth;
using EchoProtocol.Api.Entities;
using EchoProtocol.Api.Enums;
using EchoProtocol.Api.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace EchoProtocol.Api.Tests;

public sealed partial class MatchResultPostgreSqlIntegrationTests
{
    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task GameQualityKeepsLegacyActivityAndSeparatesBuildsWithoutCountingRetries()
    {
        await using var scope = await PostgresScope.CreateAsync("20261211051737_AddClientSessionTimings");
        var now = new DateTime(2026, 12, 11, 0, 0, 0, DateTimeKind.Utc);
        var player = Guid.NewGuid();
        var secondPlayer = Guid.NewGuid();
        var session = Guid.NewGuid();
        var otherSession = Guid.NewGuid();
        var build = Guid.NewGuid();
        await using var db = scope.CreateDbContext();
        User Account(Guid id) => new()
        {
            Id = id, Username = id.ToString("N"), Email = id.ToString("N") + "@example.test", PasswordHash = "fixture",
            Role = UserRole.PLAYER, Status = UserStatus.ACTIVE, CreatedAt = now.AddDays(-10), UpdatedAt = now.AddDays(-10)
        };
        db.Users.AddRange(Account(player), Account(secondPlayer));
        await db.SaveChangesAsync();

        await GameActivityService.ObserveAsync(db, player, now.AddDays(-8), default, session);
        await db.Database.MigrateAsync();
        var window = new GameQualityWindowRequest(Guid.NewGuid(), build, "0.1.1", 600, 10000, 300, 10000,
            2, 120, 3, 1, 0, 1, 0);
        async Task Observe(Guid account, Guid? sessionId, DateTime time, GameQualityWindowRequest? sample)
        {
            await using var context = scope.CreateDbContext();
            await GameActivityService.ObserveAsync(context, account, time, default, sessionId, sample);
        }

        await Task.WhenAll(Observe(player, session, now, window), Observe(player, session, now, window));
        await Observe(player, session, now.AddSeconds(30), window);
        await Observe(player, session, now.AddSeconds(31), window with { WindowId = Guid.NewGuid(), PingSamples = 0 });
        await Observe(player, session, now.AddSeconds(32), window with { WindowId = Guid.NewGuid(), JoinAttempts = 0 });
        await Observe(player, session, now.AddSeconds(33), window with { WindowId = Guid.NewGuid(), Version = "invalid version" });
        await Observe(player, null, now.AddSeconds(34), window with { WindowId = Guid.NewGuid() });
        await Observe(player, session, now.AddSeconds(34), window with { WindowId = Guid.NewGuid(), PingValues = [120, 1] });
        await Observe(player, session, now.AddSeconds(35), window with
        {
            WindowId = Guid.NewGuid(), ClientFrames = 900, PingValues = [45, 75]
        });
        await Observe(player, otherSession, now.AddSeconds(45), window with { WindowId = Guid.NewGuid(), Version = "0.1.2" });
        await Observe(secondPlayer, otherSession, now.AddSeconds(46), window with
        {
            WindowId = Guid.NewGuid(), BuildId = Guid.NewGuid(), ClientFrames = 0, ClientMilliseconds = 0,
            PingSamples = 0, PingMilliseconds = 0, ReconnectFailures = 1
        });

        var at = now.AddMinutes(1);
        var all = await GameQualityReport.ReadAsync(db, at, 7, null, default);
        Assert.Equal(2, all.Players);
        Assert.Equal(2, all.Builds.Count);
        Assert.Equal(new[] { "0.1.1" }, all.Versions);
        var original = Assert.Single(all.Builds, row => row.BuildId == build);
        Assert.Equal(2, original.Windows);
        Assert.Equal(1200, original.HostFrames);
        Assert.Equal(20000, original.ClientMilliseconds);
        Assert.Equal(240, original.PingMilliseconds);
        Assert.Equal(6, original.JoinAttempts);
        Assert.Equal(2, original.JoinFailures);
        Assert.Equal(75, Assert.IsType<EchoProtocol.Api.DTOs.Admin.AdminPingPercentile>(original.PingP95).Milliseconds);
        Assert.Equal(2, all.PingP95!.Samples);
        var other = Assert.Single(all.Builds, row => row.BuildId != build);
        Assert.Equal(1, other.ReconnectFailures);
        Assert.Equal(0, other.PingSamples);
        Assert.Null(other.PingP95);
        Assert.Empty((await GameQualityReport.ReadAsync(db, at, 7, "0.1.2", default)).Builds);
        Assert.Equal(2, (await GameQualityReport.ReadAsync(db, at, 7, "0.1.1", default)).Builds.Count);
        var selected = await GameQualityReport.ReadAsync(db, at, 7, "0.1.1", default, build);
        Assert.Equal(1, selected.Players);
        Assert.Equal(build, Assert.Single(selected.Builds).BuildId);
        var empty = await GameQualityReport.ReadAsync(db, at, 7, null, default, Guid.Empty);
        Assert.Empty(empty.Builds);
        Assert.Null(empty.PingP95);

        Assert.Equal(3, await db.GameActivityDays.CountAsync());
        Assert.Equal(3, await db.GameClientSessions.CountAsync());
        var activity = await GameActivityService.ReadAsync(db, at, 7, default);
        Assert.Equal(1, activity.Players.ReturningPlayers);
        Assert.Equal(0, activity.Players.Registrations);
    }
}
