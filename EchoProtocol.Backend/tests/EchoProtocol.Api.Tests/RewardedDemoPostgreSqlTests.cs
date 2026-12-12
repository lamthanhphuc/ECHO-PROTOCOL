using System.Text.Json;
using EchoProtocol.Api.Configurations;
using EchoProtocol.Api.DTOs.Leaderboards;
using EchoProtocol.Api.DTOs.MatchAuthority;
using EchoProtocol.Api.Entities;
using EchoProtocol.Api.Enums;
using EchoProtocol.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Xunit;

namespace EchoProtocol.Api.Tests;

public sealed partial class MatchResultPostgreSqlIntegrationTests
{
    [Theory, Trait("Category", "M4RewardPostgreSqlIntegration")]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task ApprovedDemoPaysBothPlayersAndRanksTheTeamOnce(bool salvage, bool withoutExpiry)
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedMatchAsync(lobby: true);
        await using var db = scope.CreateDbContext();
        var map = salvage ? MatchContentCatalog.SalvageMap : "SciFi";
        var settings = new MatchAuthoritySettings
        {
            AllowRewardedDemos = true,
            RewardedDemosWithoutExpiry = withoutExpiry,
            RewardedDemosUntilUtc = withoutExpiry ? null : Now.AddSeconds(-60),
            LeaseLifetimeSeconds = 120
        };
        var started = await StartDemoMatchAsync(db, seed, settings, Now.AddMinutes(-3), map);
        Assert.True(started.IsSuccess, started.Message);
        Assert.Equal("PRODUCTION", started.Data!.MatchPurpose);
        var afterExpiry = await StartDemoMatchAsync(db, seed, new MatchAuthoritySettings(), Now, map);
        Assert.True(afterExpiry.IsSuccess, afterExpiry.Message);
        Assert.Equal("PRODUCTION", afterExpiry.Data!.MatchPurpose);

        foreach (var userId in new[] { seed.HostId, seed.PlayerId })
        {
            db.Wallets.Add(new Wallet { Id = Guid.NewGuid(), UserId = userId, Balance = 100, UpdatedAt = Now.UtcDateTime });
            db.PlayerProfiles.Add(new PlayerProfile
            {
                Id = Guid.NewGuid(), UserId = userId, DisplayName = "Demo player", Level = 1,
                CreatedAt = Now.UtcDateTime, UpdatedAt = Now.UtcDateTime
            });
        }

        var request = CreateRequest(seed);
        request.UsedDebugCheats = !salvage;
        request.EvidenceVersion = 2;
        foreach (var player in request.Players)
        {
            player.EvidenceComplete = true;
            player.ObjectiveActions = salvage ? 0 : 1;
            player.RescueActions = 0;
        }

        if (salvage)
        {
            request.SalvageCompletedLevels = request.SalvageCompletedDays = 1;
            var quota = SalvageDailyCheckpoint.Quota(8, 2);
            db.SalvageCheckpoints.Add(new SalvageCheckpoint
            {
                MatchId = seed.MatchId, OwnerId = seed.HostId, Revision = 1, SavedAtUtc = Now.UtcDateTime,
                StateJson = JsonSerializer.Serialize(new
                {
                    version = 2, cycle = 8, day = 1, crew = 2, completed = true,
                    quota, sold = quota, total = quota, funds = quota, next = 1,
                    demoStartDay = 8, demoAssistanceUsed = true,
                    cargo = Enumerable.Repeat(new { State = 0, Definition = 0, Integrity = 0, BaseValue = 0 }, 128),
                    positions = Enumerable.Repeat(new { x = 0, y = 0, z = 0 }, 128),
                    rotations = Enumerable.Repeat(new { x = 0, y = 0, z = 0, w = 1 }, 128),
                    cargoOwners = new string?[128], players = Array.Empty<object>(), shop = new int[6]
                })
            });
        }
        await db.SaveChangesAsync();

        var received = await SubmitAsync(scope, seed, request);
        Assert.True(received.IsSuccess, received.Message);
        Assert.Equal("DEMO_REWARDED_V1", received.Data!.Eligibility);
        var time = new FixedTimeProvider(Now);
        await using var verified = scope.CreateDbContext();
        var service = new RewardService(verified, new FixedTestRewardPolicy(),
            new ProgressionService(new FixedTestProgressionPolicy()), time);
        var leaderboard = new LeaderboardService(verified);
        Assert.Empty((await leaderboard.GetAsync(LeaderboardMode.TEAM, map, "NORMAL", 1, 10, default, salvageDays: salvage)).Items);
        var paid = await service.ProcessAsync(seed.MatchId, default);
        Assert.True(paid.IsSuccess, paid.Message);
        Assert.True((await ProcessRewardAsync(scope, seed.MatchId)).Data!.IsReplay);

        foreach (var userId in new[] { seed.HostId, seed.PlayerId })
        {
            var receipt = await service.GetForUserAsync(seed.MatchId, userId, default);
            Assert.True(receipt.IsSuccess, receipt.Message);
            Assert.Equal("DEMO_REWARDED_V1", receipt.Data!.Eligibility);
            Assert.True(receipt.Data.CurrencyAmount > 0);
            Assert.True(receipt.Data.ExperiencePointsAwarded > 0);
            Assert.Equal(100 + receipt.Data.CurrencyAmount, receipt.Data.BalanceAfter);
            Assert.Equal(receipt.Data.ExperiencePointsAwarded, receipt.Data.CurrentExperiencePoints);
            if (salvage)
            {
                Assert.Equal(15, receipt.Data.CurrencyAmount);
                Assert.Equal(35, receipt.Data.ExperiencePointsAwarded);
            }
        }
        Assert.Equal(2, await verified.MatchRewardGrants.CountAsync());
        Assert.Equal(2, await verified.WalletTransactions.CountAsync());
        var ranked = Assert.Single((await leaderboard.GetAsync(
            LeaderboardMode.TEAM, map, "NORMAL", 1, 10, default, salvageDays: salvage)).Items);
        Assert.Equal(seed.MatchId, ranked.MatchId);
        if (salvage) Assert.Equal(1, ranked.ReachedLevel);
        await new MatchProfilePostProcessingService(verified, time).EnqueueAsync(seed.MatchId);
        Assert.Empty(await verified.MatchProfileProcessingJobs.ToListAsync());
    }

    [Theory, Trait("Category", "M4RewardPostgreSqlIntegration")]
    [InlineData(false, 60, true, false)]
    [InlineData(false, null, true, true)]
    [InlineData(true, 0, true, false)]
    [InlineData(true, null, true, false)]
    [InlineData(true, 60, false, false)]
    [InlineData(true, null, false, true)]
    public async Task DemoRewardRequiresExplicitApprovalAndDoesNotChangeUnassistedResults(
        bool enabled, int? secondsUntilExpiry, bool usedCheats, bool withoutExpiry)
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedMatchAsync(lobby: true);
        await using var db = scope.CreateDbContext();
        var settings = new MatchAuthoritySettings
        {
            AllowRewardedDemos = enabled,
            RewardedDemosWithoutExpiry = withoutExpiry,
            RewardedDemosUntilUtc = secondsUntilExpiry is int seconds ? Now.AddSeconds(seconds) : null,
            LeaseLifetimeSeconds = 120
        };
        var started = await StartDemoMatchAsync(db, seed, settings, Now, "SciFi");
        Assert.True(started.IsSuccess, started.Message);
        Assert.Equal("PRODUCTION", started.Data!.MatchPurpose);
        var request = CreateRequest(seed);
        request.UsedDebugCheats = usedCheats;
        request.EvidenceVersion = 2;
        foreach (var player in request.Players)
        {
            player.EvidenceComplete = true;
            player.ObjectiveActions = 1;
            player.RescueActions = 0;
        }
        var result = await new MatchResultService(db, new FixedTimeProvider(Now.AddMinutes(2)))
            .SubmitAsync(seed.HostId, seed.MatchId, request);
        Assert.True(result.IsSuccess, result.Message);
        Assert.Equal(usedCheats ? "DEBUG_ASSISTED_V1" : "ELIGIBLE_V1", result.Data!.Eligibility);
    }

    private static Task<EchoProtocol.Api.Common.ServiceResult<MatchAuthorityResponse>> StartDemoMatchAsync(
        EchoProtocol.Api.Data.AppDbContext db, MatchSeed seed, MatchAuthoritySettings options, DateTimeOffset now, string map)
    {
        var time = new FixedTimeProvider(now);
        var settings = Options.Create(options);
        return new MatchAuthorityService(db, new MatchJoinProofService(settings, time), settings, time)
            .StartAsync(seed.HostId, seed.MatchId, default, new StartMatchAuthorityRequest
            {
                MapId = map, Difficulty = "NORMAL", SupportsSalvageDaily = MatchContentCatalog.IsSalvage(map)
            });
    }
}
