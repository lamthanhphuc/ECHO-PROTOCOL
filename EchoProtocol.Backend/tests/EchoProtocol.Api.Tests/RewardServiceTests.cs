using EchoProtocol.Api.Common;
using EchoProtocol.Api.Data;
using EchoProtocol.Api.Entities;
using EchoProtocol.Api.Enums;
using EchoProtocol.Api.Services;
using EchoProtocol.Api.Services.Interfaces;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace EchoProtocol.Api.Tests;

public sealed class RewardServiceTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 9, 20, 13, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LegacySalvageWithoutApprovedPolicyNeverGrantsAccountRewards(bool testOnly)
    {
        await using var harness = await RewardHarness.CreateAsync(testOnly: testOnly);
        var match = await harness.Db.MatchAuthorityBindings.SingleAsync(x => x.MatchId == harness.MatchId);
        match.MapId = MatchContentCatalog.SalvageMap;
        match.Difficulty = "NORMAL";
        match.ResolutionMode = null; match.BalanceSource = null; match.BalanceProtocolVersion = null;
        match.BalanceVersion = null; match.BalanceHash = null; match.BalanceBuildVersion = null;
        await harness.Db.SaveChangesAsync();
        var result = await harness.Service.ProcessAsync(harness.MatchId);
        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCodes.RewardPolicyInvalid, result.ErrorCode);
        Assert.Empty(await harness.Db.MatchRewardGrants.ToListAsync());
        Assert.Empty(await harness.Db.WalletTransactions.ToListAsync());
        Assert.All(await harness.Db.Wallets.ToListAsync(), wallet => Assert.Equal(100, wallet.Balance));
        Assert.All(await harness.Db.PlayerProfiles.ToListAsync(), profile => Assert.Equal(0, profile.ExperiencePoints));
    }

    [Fact, Trait("Category", "M4RewardUnit")]
    public async Task ApprovedPolicyProcessesRewardSuccessfully()
    {
        await using var harness = await RewardHarness.CreateAsync();

        var result = await harness.Service.ProcessAsync(harness.MatchId);

        Assert.True(result.IsSuccess);
        Assert.False(result.Data!.IsReplay);
        Assert.Equal("TEST-POLICY-v1", result.Data.PolicyVersion);
        Assert.Equal(2, result.Data.Grants.Count);
        Assert.Equal(2, await harness.Db.MatchRewardGrants.CountAsync());
        Assert.Equal(2, await harness.Db.WalletTransactions.CountAsync());
        Assert.All(await harness.Db.PlayerProfiles.ToListAsync(), profile =>
        {
            Assert.Equal(1, profile.TotalMatches);
            Assert.Equal(1, profile.TotalWins);
            Assert.Equal(10, profile.ExperiencePoints);
            Assert.Equal(2, profile.Level);
        });
    }

    [Fact, Trait("Category", "M4RewardUnit")]
    public async Task ProductionV1PoliciesUpdateWalletAndProgression()
    {
        await using var harness = await RewardHarness.CreateAsync(
            policy: new RewardPolicyV1(),
            progressionPolicy: new ProgressionPolicyV1());

        var result = await harness.Service.ProcessAsync(harness.MatchId);

        Assert.True(result.IsSuccess);
        Assert.Equal(RewardPolicyV1.PolicyVersion, result.Data!.PolicyVersion);
        Assert.All(result.Data.Grants, grant => Assert.Equal(120, grant.CurrencyAmount));
        Assert.All(await harness.Db.Wallets.AsNoTracking().ToListAsync(), wallet =>
            Assert.Equal(220, wallet.Balance));
        Assert.All(await harness.Db.PlayerProfiles.AsNoTracking().ToListAsync(), profile =>
        {
            Assert.Equal(1, profile.TotalMatches);
            Assert.Equal(1, profile.TotalWins);
            Assert.Equal(200, profile.ExperiencePoints);
            Assert.Equal(1, profile.Level);
        });
        Assert.All(await harness.Db.MatchRewardGrants.AsNoTracking().ToListAsync(), grant =>
        {
            Assert.Equal(120, grant.CurrencyAmount);
            Assert.Equal(200, grant.ExperiencePointsAwarded);
            Assert.Equal(ProgressionPolicyV1.PolicyVersion, grant.ProgressionPolicyVersion);
        });
    }

    [Fact, Trait("Category", "M4RewardUnit")]
    public async Task DuplicateRewardReturnsReplayWithoutCreditingAgain()
    {
        await using var harness = await RewardHarness.CreateAsync();
        var first = await harness.Service.ProcessAsync(harness.MatchId);

        var duplicate = await harness.Service.ProcessAsync(harness.MatchId);

        Assert.True(first.IsSuccess);
        Assert.True(duplicate.IsSuccess);
        Assert.True(duplicate.Data!.IsReplay);
        Assert.Equal(2, await harness.Db.MatchRewardGrants.CountAsync());
        Assert.Equal(2, await harness.Db.WalletTransactions.CountAsync());
        Assert.All(await harness.Db.Wallets.ToListAsync(), wallet => Assert.Equal(125, wallet.Balance));
        Assert.All(await harness.Db.PlayerProfiles.ToListAsync(), profile =>
        {
            Assert.Equal(1, profile.TotalMatches);
            Assert.Equal(1, profile.TotalWins);
            Assert.Equal(10, profile.ExperiencePoints);
        });
    }

    [Fact, Trait("Category", "M4RewardUnit")]
    public async Task GetForUserReturnsStoredCreditsXpAndCurrentProgression()
    {
        await using var harness = await RewardHarness.CreateAsync(
            policy: new RewardPolicyV1(),
            progressionPolicy: new ProgressionPolicyV1());
        var processed = await harness.Service.ProcessAsync(harness.MatchId);
        var userId = processed.Data!.Grants[0].UserId;

        var result = await harness.Service.GetForUserAsync(harness.MatchId, userId);

        Assert.True(result.IsSuccess);
        Assert.Equal(MatchRewardStatus.Completed, result.Data!.RewardStatus);
        Assert.Equal(120, result.Data.CurrencyAmount);
        Assert.Equal(100, result.Data.BalanceBefore);
        Assert.Equal(220, result.Data.BalanceAfter);
        Assert.Equal(200, result.Data.ExperiencePointsAwarded);
        Assert.Equal(200, result.Data.CurrentExperiencePoints);
        Assert.Equal(1, result.Data.CurrentLevel);
        Assert.Equal(RewardPolicyV1.PolicyVersion, result.Data.PolicyVersion);
        Assert.Equal(ProgressionPolicyV1.PolicyVersion, result.Data.ProgressionPolicyVersion);
    }

    [Fact, Trait("Category", "M4RewardUnit")]
    public async Task GetForUserReturnsPendingBeforeRewardCompletes()
    {
        await using var harness = await RewardHarness.CreateAsync();
        var userId = (await harness.Db.MatchResults
            .Include(item => item.Players)
            .SingleAsync()).Players.First().UserId;

        var result = await harness.Service.GetForUserAsync(harness.MatchId, userId);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCodes.RewardPending, result.ErrorCode);
    }

    [Fact, Trait("Category", "M4RewardUnit")]
    public async Task GetForUserDoesNotExposeAnotherUsersGrant()
    {
        await using var harness = await RewardHarness.CreateAsync();
        await harness.Service.ProcessAsync(harness.MatchId);

        var result = await harness.Service.GetForUserAsync(harness.MatchId, Guid.NewGuid());

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCodes.RewardGrantNotFound, result.ErrorCode);
    }

    [Fact, Trait("Category", "M4RewardUnit")]
    public async Task MissingMatchResultIsRejected()
    {
        await using var harness = await RewardHarness.CreateAsync();

        var result = await harness.Service.ProcessAsync(Guid.NewGuid());

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCodes.RewardResultNotFound, result.ErrorCode);
    }

    [Fact, Trait("Category", "M4RewardUnit")]
    public async Task ResultWhoseMatchIsNotEndedIsRejected()
    {
        await using var harness = await RewardHarness.CreateAsync();
        var match = await harness.Db.MatchAuthorityBindings.SingleAsync();
        match.Status = MatchAuthorityStatus.InMatch;
        match.EndedAtUtc = null;
        await harness.Db.SaveChangesAsync();

        var result = await harness.Service.ProcessAsync(harness.MatchId);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCodes.RewardInvalidResult, result.ErrorCode);
        Assert.Empty(await harness.Db.MatchRewardGrants.ToListAsync());
        Assert.All(await harness.Db.Wallets.ToListAsync(), wallet => Assert.Equal(100, wallet.Balance));
    }

    [Fact, Trait("Category", "M4RewardUnit")]
    public async Task WalletBalancePersistsWithAuditableBeforeAndAfterValues()
    {
        await using var harness = await RewardHarness.CreateAsync();

        var result = await harness.Service.ProcessAsync(harness.MatchId);

        Assert.True(result.IsSuccess);
        harness.Db.ChangeTracker.Clear();
        Assert.All(await harness.Db.Wallets.AsNoTracking().ToListAsync(), wallet =>
            Assert.Equal(125, wallet.Balance));
        Assert.All(await harness.Db.WalletTransactions.AsNoTracking().ToListAsync(), entry =>
        {
            Assert.Equal(25, entry.Amount);
            Assert.Equal(100, entry.BalanceBefore);
            Assert.Equal(125, entry.BalanceAfter);
        });
    }

    [Fact, Trait("Category", "M4RewardUnit")]
    public async Task SuccessfulRewardTransitionsStatusToCompleted()
    {
        await using var harness = await RewardHarness.CreateAsync();

        var result = await harness.Service.ProcessAsync(harness.MatchId);

        Assert.True(result.IsSuccess);
        harness.Db.ChangeTracker.Clear();
        Assert.Equal(
            MatchRewardStatus.Completed,
            (await harness.Db.MatchResults.AsNoTracking().SingleAsync()).RewardStatus);
    }

    [Fact, Trait("Category", "M4RewardUnit")]
    public async Task MissingWalletRollsBackAllRewardMutation()
    {
        await using var harness = await RewardHarness.CreateAsync(removePlayerWallet: true);

        var result = await harness.Service.ProcessAsync(harness.MatchId);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCodes.RewardWalletNotFound, result.ErrorCode);
        harness.Db.ChangeTracker.Clear();
        Assert.Empty(await harness.Db.MatchRewardGrants.AsNoTracking().ToListAsync());
        Assert.Empty(await harness.Db.WalletTransactions.AsNoTracking().ToListAsync());
        Assert.Equal(
            MatchRewardStatus.Pending,
            (await harness.Db.MatchResults.AsNoTracking().SingleAsync()).RewardStatus);
        Assert.All(await harness.Db.Wallets.AsNoTracking().ToListAsync(), wallet =>
            Assert.Equal(100, wallet.Balance));
    }

    [Fact, Trait("Category", "M4RewardUnit")]
    public async Task InvalidPolicyAllocationDoesNotMutateWalletOrResult()
    {
        await using var harness = await RewardHarness.CreateAsync(
            policy: new InvalidTestRewardPolicy());

        var result = await harness.Service.ProcessAsync(harness.MatchId);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCodes.RewardPolicyInvalid, result.ErrorCode);
        harness.Db.ChangeTracker.Clear();
        Assert.Empty(await harness.Db.MatchRewardGrants.AsNoTracking().ToListAsync());
        Assert.Equal(
            MatchRewardStatus.Pending,
            (await harness.Db.MatchResults.AsNoTracking().SingleAsync()).RewardStatus);
    }

    [Fact, Trait("Category", "M4RewardUnit")]
    public async Task UnconfiguredProductionPolicyRefusesToIssueRewards()
    {
        await using var harness = await RewardHarness.CreateAsync(
            policy: new UnconfiguredRewardPolicy());

        var result = await harness.Service.ProcessAsync(harness.MatchId);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCodes.RewardPolicyNotConfigured, result.ErrorCode);
        Assert.Empty(await harness.Db.MatchRewardGrants.ToListAsync());
    }

    [Fact, Trait("Category", "M4ProfileUnit")]
    public async Task UnconfiguredProgressionPolicyRefusesRewardWithoutMutation()
    {
        await using var harness = await RewardHarness.CreateAsync(
            progressionPolicy: new UnconfiguredProgressionPolicy());

        var result = await harness.Service.ProcessAsync(harness.MatchId);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCodes.ProgressionPolicyNotConfigured, result.ErrorCode);
        Assert.Empty(await harness.Db.MatchRewardGrants.ToListAsync());
        Assert.All(await harness.Db.Wallets.ToListAsync(), wallet => Assert.Equal(100, wallet.Balance));
        Assert.All(await harness.Db.PlayerProfiles.ToListAsync(), profile =>
            Assert.Equal(0, profile.TotalMatches));
    }

    [Theory]
    [InlineData("SciFi")]
    [InlineData("Scene_B")]
    public async Task OfficialRemoteFixedResultsAwardCreditsAndExperience(string map)
    {
        await using var harness = await RewardHarness.CreateAsync(officialRemoteMap: map);
        var result = await harness.Service.ProcessAsync(harness.MatchId);

        Assert.True(result.IsSuccess, result.Message);
        Assert.Equal(2, result.Data!.Grants.Count);
        Assert.All(result.Data.Grants, grant => Assert.True(grant.CurrencyAmount > 0));
        Assert.All(await harness.Db.MatchRewardGrants.ToListAsync(), grant => Assert.True(grant.ExperiencePointsAwarded > 0));
        Assert.All(await harness.Db.Wallets.ToListAsync(), wallet => Assert.True(wallet.Balance > 100));
    }

    [Fact, Trait("Category", "PR4MatchDataIsolation")]
    public async Task TestOnlyProcessesZeroRewardAndCompletes()
    {
        await using var harness = await RewardHarness.CreateAsync(testOnly: true);

        var result = await harness.Service.ProcessAsync(harness.MatchId);

        Assert.True(result.IsSuccess);
        Assert.Equal(MatchRewardStatus.Completed, result.Data!.RewardStatus);
        Assert.All(result.Data.Grants, grant => Assert.Equal(0, grant.CurrencyAmount));
        Assert.All(await harness.Db.MatchRewardGrants.AsNoTracking().ToListAsync(), grant =>
            Assert.Equal(0, grant.ExperiencePointsAwarded));
    }

    [Fact, Trait("Category", "PR4MatchDataIsolation")]
    public async Task TestOnlyDoesNotChangeWalletOrProgression()
    {
        await using var harness = await RewardHarness.CreateAsync(testOnly: true);

        await harness.Service.ProcessAsync(harness.MatchId);

        Assert.All(await harness.Db.Wallets.AsNoTracking().ToListAsync(), wallet => Assert.Equal(100, wallet.Balance));
        Assert.All(await harness.Db.PlayerProfiles.AsNoTracking().ToListAsync(), profile =>
        {
            Assert.Equal(0, profile.TotalMatches);
            Assert.Equal(0, profile.TotalWins);
            Assert.Equal(0, profile.ExperiencePoints);
            Assert.Equal(1, profile.Level);
        });
    }

    [Fact, Trait("Category", "PR4MatchDataIsolation")]
    public async Task TestOnlyPreservesWalletAndProfileTimestamps()
    {
        await using var harness = await RewardHarness.CreateAsync(testOnly: true);

        await harness.Service.ProcessAsync(harness.MatchId);

        Assert.All(await harness.Db.Wallets.AsNoTracking().ToListAsync(), wallet => Assert.Equal(Now.UtcDateTime, wallet.UpdatedAt));
        Assert.All(await harness.Db.PlayerProfiles.AsNoTracking().ToListAsync(), profile => Assert.Equal(Now.UtcDateTime, profile.UpdatedAt));
    }

    [Fact, Trait("Category", "PR4MatchDataIsolation")]
    public async Task TestOnlyWritesCorrectPolicyVersions()
    {
        await using var harness = await RewardHarness.CreateAsync(testOnly: true);

        var result = await harness.Service.ProcessAsync(harness.MatchId);

        Assert.Equal("TEST_ONLY_ZERO_V1", result.Data!.PolicyVersion);
        Assert.All(await harness.Db.MatchRewardGrants.AsNoTracking().ToListAsync(), grant =>
        {
            Assert.Equal("TEST_ONLY_ZERO_V1", grant.PolicyVersion);
            Assert.Equal("TEST_ONLY_NO_PROGRESS_V1", grant.ProgressionPolicyVersion);
        });
        Assert.All(await harness.Db.WalletTransactions.AsNoTracking().ToListAsync(), ledger =>
            Assert.Equal("Match reward (TEST_ONLY_ZERO_V1)", ledger.Description));
    }

    [Fact, Trait("Category", "PR4MatchDataIsolation")]
    public async Task TestOnlyReplayDoesNotDuplicateLedger()
    {
        await using var harness = await RewardHarness.CreateAsync(testOnly: true);
        await harness.Service.ProcessAsync(harness.MatchId);

        var replay = await harness.Service.ProcessAsync(harness.MatchId);

        Assert.True(replay.Data!.IsReplay);
        Assert.Equal(2, await harness.Db.MatchRewardGrants.CountAsync());
        Assert.Equal(2, await harness.Db.WalletTransactions.CountAsync());
    }

    [Fact, Trait("Category", "PR4MatchDataIsolation")]
    public async Task TestOnlyRewardMeReturnsZeroAmounts()
    {
        await using var harness = await RewardHarness.CreateAsync(testOnly: true);
        var processed = await harness.Service.ProcessAsync(harness.MatchId);

        var result = await harness.Service.GetForUserAsync(harness.MatchId, processed.Data!.Grants[0].UserId);

        Assert.Equal(0, result.Data!.CurrencyAmount);
        Assert.Equal(0, result.Data.ExperiencePointsAwarded);
        Assert.Equal("TEST_ONLY_ZERO_V1", result.Data.PolicyVersion);
        Assert.Equal("TEST_ONLY_NO_PROGRESS_V1", result.Data.ProgressionPolicyVersion);
    }

    [Fact, Trait("Category", "PR4MatchDataIsolation")]
    public async Task StandardRewardBehaviorRemainsUnchanged()
    {
        await using var harness = await RewardHarness.CreateAsync(
            policy: new RewardPolicyV1(), progressionPolicy: new ProgressionPolicyV1());

        var result = await harness.Service.ProcessAsync(harness.MatchId);

        Assert.Equal(RewardPolicyV1.PolicyVersion, result.Data!.PolicyVersion);
        Assert.All(await harness.Db.MatchRewardGrants.ToListAsync(), grant =>
            Assert.Equal(ProgressionPolicyV1.PolicyVersion, grant.ProgressionPolicyVersion));
    }

    [Fact]
    public async Task V2MatchUsesPinnedConfigurationAndReplayDoesNotCreditTwice()
    {
        await using var harness = await RewardHarness.CreateAsync();
        var match = await harness.Db.MatchAuthorityBindings.SingleAsync(item => item.MatchId == harness.MatchId);
        match.RewardPolicyVersion = "REWARD_V2";
        match.ProgressionPolicyVersion = "PROGRESSION_V2";
        match.RewardConfigurationJson = System.Text.Json.JsonSerializer.Serialize(new RewardConfiguration
        {
            PolicyKey = "REWARD_V2", Participation = 0, Objective = 70, Win = 150,
            Survival = 10, Contribution = 70, Disconnected = 0, Maximum = 300,
            LossCapCreditsPerMinute = 2m, WinExperience = 95
        });
        var result = await harness.Db.MatchResults.Include(item => item.Players).SingleAsync(item => item.MatchId == harness.MatchId);
        result.EvidenceVersion = 2;
        harness.Db.RewardConfigurations.Add(new RewardConfiguration
        {
            Id = RewardConfiguration.SharedId, PolicyKey = "REWARD_V1", Win = 0,
            EffectiveAtUtc = Now.UtcDateTime
        });
        foreach (var player in result.Players)
        {
            player.ObjectiveActions = player.UserId == match.HostUserId ? 4 : 0;
            player.RescueActions = player.UserId == match.HostUserId ? 2 : 0;
            player.EvidenceComplete = true;
        }
        await harness.Db.SaveChangesAsync();

        var first = await harness.Service.ProcessAsync(harness.MatchId);
        Assert.True(first.IsSuccess);
        Assert.Equal("REWARD_V2", first.Data!.PolicyVersion);
        Assert.Equal(300, first.Data.Grants.Single(item => item.UserId == match.HostUserId).CurrencyAmount);
        Assert.Equal(195, (await harness.Db.MatchRewardGrants.SingleAsync(item => item.UserId == match.HostUserId)).ExperiencePointsAwarded);
        Assert.Equal(0, first.Data.Grants.Single(item => item.UserId != match.HostUserId).CurrencyAmount);
        var replay = await harness.Service.ProcessAsync(harness.MatchId);
        Assert.True(replay.Data!.IsReplay);
        Assert.Equal(2, await harness.Db.MatchRewardGrants.CountAsync());
        Assert.Equal(0, (await harness.Db.PlayerProfiles.SingleAsync(item => item.UserId != match.HostUserId)).TotalMatches);
    }

    [Fact]
    public async Task LegacyPendingMatchDoesNotUseV2Configuration()
    {
        await using var harness = await RewardHarness.CreateAsync();
        harness.Db.RewardConfigurations.Add(new RewardConfiguration
        {
            Id = RewardConfiguration.SharedId, PolicyKey = "REWARD_V2", Participation = 0,
            Disconnected = 0, Maximum = 300, LossCapCreditsPerMinute = 2m,
            EffectiveAtUtc = Now.UtcDateTime
        });
        await harness.Db.SaveChangesAsync();
        var before = await harness.Db.Wallets.SumAsync(item => item.Balance);
        var processed = await harness.Service.ProcessAsync(harness.MatchId);
        Assert.False(processed.IsSuccess);
        Assert.Equal(ErrorCodes.RewardPolicyInvalid, processed.ErrorCode);
        Assert.Equal(before, await harness.Db.Wallets.SumAsync(item => item.Balance));
    }

    [Fact]
    public async Task IncompleteV2EvidenceDoesNotMutateWallet()
    {
        await using var harness = await RewardHarness.CreateAsync();
        var match = await harness.Db.MatchAuthorityBindings.SingleAsync(item => item.MatchId == harness.MatchId);
        match.RewardPolicyVersion = "REWARD_V2";
        match.ProgressionPolicyVersion = "PROGRESSION_V2";
        match.RewardConfigurationJson = System.Text.Json.JsonSerializer.Serialize(new RewardConfiguration
        {
            PolicyKey = "REWARD_V2", Participation = 0, Disconnected = 0, Maximum = 300
        });
        await harness.Db.SaveChangesAsync();
        var processed = await harness.Service.ProcessAsync(harness.MatchId);
        Assert.False(processed.IsSuccess);
        Assert.Empty(await harness.Db.MatchRewardGrants.ToListAsync());
        Assert.Equal(200, await harness.Db.Wallets.SumAsync(item => item.Balance));
    }

    [Fact]
    public async Task InvalidV2ConfigurationDoesNotMutateWallet()
    {
        await using var harness = await RewardHarness.CreateAsync();
        var match = await harness.Db.MatchAuthorityBindings.SingleAsync();
        match.RewardPolicyVersion = "REWARD_V2";
        match.ProgressionPolicyVersion = "PROGRESSION_V2";
        match.RewardConfigurationJson = System.Text.Json.JsonSerializer.Serialize(new RewardConfiguration
        {
            PolicyKey = "REWARD_V2", Participation = 20, Disconnected = 0, Maximum = 300
        });
        var result = await harness.Db.MatchResults.Include(item => item.Players).SingleAsync();
        result.EvidenceVersion = 2;
        foreach (var player in result.Players)
        {
            player.ObjectiveActions = 1;
            player.RescueActions = 0;
            player.EvidenceComplete = true;
        }
        await harness.Db.SaveChangesAsync();
        var processed = await harness.Service.ProcessAsync(harness.MatchId);
        Assert.Equal(ErrorCodes.RewardPolicyInvalid, processed.ErrorCode);
        Assert.Empty(await harness.Db.MatchRewardGrants.ToListAsync());
        Assert.Equal(200, await harness.Db.Wallets.SumAsync(item => item.Balance));
    }

    [Theory]
    [InlineData("REWARD_V2", "PROGRESSION_V2")]
    [InlineData("REWARD_V3", "PROGRESSION_V3")]
    public async Task SnapshottedRewardUsesMigratedCurveAndIsIdempotent(string rewardVersion, string progressionVersion)
    {
        await using var harness = await RewardHarness.CreateAsync();
        var match = await harness.Db.MatchAuthorityBindings.SingleAsync();
        match.MapId = "Scene_A"; match.Difficulty = "NORMAL";
        match.RewardPolicyVersion = rewardVersion; match.ProgressionPolicyVersion = progressionVersion;
        match.RewardConfigurationJson = System.Text.Json.JsonSerializer.Serialize(new RewardConfiguration { PolicyKey = rewardVersion });
        var stored = await harness.Db.MatchResults.Include(x => x.Players).SingleAsync();
        stored.EvidenceVersion = 2;
        foreach (var player in stored.Players)
        { player.ObjectiveActions = 4; player.RescueActions = 2; player.EvidenceComplete = true; }
        foreach (var profile in await harness.Db.PlayerProfiles.ToListAsync())
        { profile.Level = 2; profile.LevelCurveVersion = "LEVEL_V3"; profile.ExperiencePoints = 500; profile.LifetimeExperiencePoints = 1000; }
        // Live configuration must not change an already started match.
        var unlockItem = new ShopItem { ItemId = Guid.NewGuid(), ItemName = "Jammo", Category = "CHARACTER",
            RequiredLevel = 3, Price = 600, IsActive = true, CreatedAtUtc = Now.UtcDateTime, UpdatedAtUtc = Now.UtcDateTime };
        harness.Db.ShopItems.Add(unlockItem);
        harness.Db.RewardConfigurations.Add(new RewardConfiguration { Id = RewardConfiguration.SharedId, PolicyKey = "REWARD_V3", FloodedReferenceMinutes = 30 });
        await harness.Db.SaveChangesAsync();
        var result = await harness.Service.ProcessAsync(harness.MatchId);
        Assert.True(result.IsSuccess, result.Message);
        Assert.All(result.Data!.Grants, x => Assert.Equal(320, x.CurrencyAmount));
        Assert.True((await harness.Service.ProcessAsync(harness.MatchId)).Data!.IsReplay);
        // Changing the catalog later must not rewrite the original level-up notification.
        unlockItem.RequiredLevel = 10; unlockItem.ItemName = "Renamed later";
        await harness.Db.SaveChangesAsync();
        var notification = await harness.Service.GetForUserAsync(harness.MatchId, result.Data.Grants[0].UserId);
        Assert.Equal(2, notification.Data!.LevelBefore); Assert.Equal(3, notification.Data.LevelAfter);
        Assert.Equal("Jammo", Assert.Single(notification.Data.UnlockedItems).ItemName);
        Assert.All(await harness.Db.PlayerProfiles.AsNoTracking().ToListAsync(), x =>
        { Assert.Equal(675, x.ExperiencePoints); Assert.Equal(1175, x.LifetimeExperiencePoints); Assert.Equal(3, x.Level); });
    }

    [Fact]
    public async Task V3DisconnectedPlayerIsLimitedByBindingDuration()
    {
        await using var harness = await RewardHarness.CreateAsync();
        var match = await harness.Db.MatchAuthorityBindings.Include(x => x.Players).SingleAsync();
        match.MapId = "Scene_A"; match.Difficulty = "NORMAL";
        match.RewardPolicyVersion = "REWARD_V3"; match.ProgressionPolicyVersion = "PROGRESSION_V3";
        match.RewardConfigurationJson = System.Text.Json.JsonSerializer.Serialize(new RewardConfiguration { PolicyKey = "REWARD_V3" });
        var stored = await harness.Db.MatchResults.Include(x => x.Players).SingleAsync();
        stored.EvidenceVersion = 2;
        foreach (var player in stored.Players)
        {
            player.ObjectiveActions = 4; player.RescueActions = 2; player.EvidenceComplete = true;
            player.Disconnected = true;
            match.Players.Single(x => x.UserId == player.UserId).DisconnectedAtUtc = stored.StartedAtUtc.AddSeconds(30);
        }
        await harness.Db.SaveChangesAsync();
        var result = await harness.Service.ProcessAsync(harness.MatchId);
        Assert.True(result.IsSuccess, result.Message);
        Assert.All(result.Data!.Grants, x => Assert.Equal(2, x.CurrencyAmount));
        Assert.All(await harness.Db.MatchRewardGrants.ToListAsync(), x => Assert.Equal(1, x.ExperiencePointsAwarded));
    }

    [Fact]
    public async Task ReconnectedV3LossSubtractsAccumulatedOfflineTimeAndReplayCannotGrantAgain()
    {
        await using var harness = await RewardHarness.CreateAsync();
        var match = await harness.Db.MatchAuthorityBindings.Include(m => m.Players).SingleAsync();
        match.MapId = "Scene_A"; match.Difficulty = "NORMAL";
        match.RewardPolicyVersion = "REWARD_V3"; match.ProgressionPolicyVersion = "PROGRESSION_V3";
        match.RewardConfigurationJson = System.Text.Json.JsonSerializer.Serialize(new RewardConfiguration { PolicyKey = "REWARD_V3" });
        var result = await harness.Db.MatchResults.Include(r => r.Players).SingleAsync();
        result.EvidenceVersion = 2; result.Outcome = MatchOutcome.LOSE;
        foreach (var player in result.Players)
        {
            player.ObjectiveActions = 4; player.RescueActions = 2; player.EvidenceComplete = true;
            var binding = match.Players.Single(b => b.UserId == player.UserId);
            binding.BoundAtUtc = result.StartedAtUtc;
            binding.GameplayDisconnectedMilliseconds = 90_000;
        }
        await harness.Db.SaveChangesAsync();
        var processed = await harness.Service.ProcessAsync(harness.MatchId);
        Assert.True(processed.IsSuccess, processed.Message);
        Assert.All(processed.Data!.Grants, g => Assert.Equal(2, g.CurrencyAmount));
        Assert.All(await harness.Db.MatchRewardGrants.ToListAsync(), g => Assert.Equal(1, g.ExperiencePointsAwarded));
        Assert.True((await harness.Service.ProcessAsync(harness.MatchId)).Data!.IsReplay);
        Assert.Equal(2, await harness.Db.WalletTransactions.CountAsync());
    }

    [Fact]
    public async Task RewardsDoNotGrantRetiredCosmeticsAndKeepExistingExperience()
    {
        foreach (bool testOnly in new[] { false, true })
        {
            await using var harness = await RewardHarness.CreateAsync(testOnly: testOnly);
            foreach (var profile in await harness.Db.PlayerProfiles.ToListAsync())
            { profile.Level = 30; profile.LevelCurveVersion = "LEVEL_V3"; profile.ExperiencePoints = ProgressionCurveV3.Threshold(30); }
            await harness.Db.SaveChangesAsync();
            Assert.True((await harness.Service.ProcessAsync(harness.MatchId)).IsSuccess);
            Assert.True((await harness.Service.ProcessAsync(harness.MatchId)).Data!.IsReplay);
            Assert.Empty(await harness.Db.ProgressionCosmeticGrants.ToListAsync());
            Assert.All(await harness.Db.PlayerProfiles.ToListAsync(),
                profile => Assert.True(profile.ExperiencePoints >= ProgressionCurveV3.Threshold(30)));
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task ApprovedSalvagePaysOnlyUnassistedRunsAndReplayIsStable(bool debug, bool checkpointAssisted)
    {
        await using var harness=await RewardHarness.CreateAsync();
        var match=await harness.Db.MatchAuthorityBindings.Include(m=>m.Result).ThenInclude(r=>r!.Players).Include(m=>m.Players).SingleAsync();
        match.MapId=MatchContentCatalog.SalvageMap;match.Difficulty="NORMAL";
        match.MatchDataPolicy=RemoteFixedBalanceContract.TestOnly;
        match.RewardPolicyVersion=SalvageRewardPolicy.PolicyVersion;
        match.ProgressionPolicyVersion=SalvageProgressionPolicy.PolicyVersion;
        match.StartedAtUtc=Now.AddMinutes(-10).UtcDateTime;
        foreach(var binding in match.Players)binding.BoundAtUtc=Now.AddMinutes(-12).UtcDateTime;
        var stored=match.Result!;stored.StartedAtUtc=match.StartedAtUtc.Value;stored.DurationSeconds=600;
        stored.EvidenceVersion=2;stored.SalvageCompletedLevels=2;stored.SalvageCompletedDays=6;stored.SalvageUsedDebugCheats=debug;
        foreach(var player in stored.Players){player.EvidenceComplete=true;player.ObjectiveActions=0;player.RescueActions=0;}
        if (checkpointAssisted)
            harness.Db.SalvageCheckpoints.Add(new SalvageCheckpoint
            {
                MatchId = harness.MatchId,
                StateJson = """{"demoAssistanceUsed":true}"""
            });
        await harness.Db.SaveChangesAsync();
        var first=await harness.Service.ProcessAsync(harness.MatchId);Assert.True(first.IsSuccess,first.Message);
        var replay=await harness.Service.ProcessAsync(harness.MatchId);Assert.True(replay.IsSuccess,replay.Message);Assert.True(replay.Data!.IsReplay);
        Assert.Equal(2,await harness.Db.MatchRewardGrants.CountAsync());
        bool assisted = debug || checkpointAssisted;
        Assert.All(await harness.Db.Wallets.ToListAsync(), w => Assert.Equal(assisted ? 100 : 180, w.Balance));
        Assert.All(await harness.Db.PlayerProfiles.ToListAsync(), p => Assert.Equal(assisted ? 0 : 200, p.ExperiencePoints));
        Assert.Equal(assisted ? "DEBUG_ASSISTED_V1" : "ELIGIBLE_V1",
            await harness.Db.MatchResults.Select(result => result.Eligibility).SingleAsync());
    }

    [Theory]
    [InlineData("PRACTICE", null, "PRACTICE_V1")]
    [InlineData("QA", null, "QA_V1")]
    [InlineData("PRODUCTION", "DEBUG_ASSISTED_V1", "DEBUG_ASSISTED_V1")]
    public async Task NonCompetitiveResultsPreserveBalancesAndProfiles(string purpose, string? storedEligibility, string expected)
    {
        await using var harness = await RewardHarness.CreateAsync();
        var result = await harness.Db.MatchResults.Include(x => x.Match).SingleAsync();
        result.Match.MatchPurpose = purpose;
        result.Eligibility = storedEligibility;
        await harness.Db.SaveChangesAsync();

        Assert.True((await harness.Service.ProcessAsync(result.MatchId)).IsSuccess);
        Assert.True((await harness.Service.ProcessAsync(result.MatchId)).Data!.IsReplay);
        Assert.Equal(expected, await harness.Db.MatchResults.Select(x => x.Eligibility).SingleAsync());
        var playerId = await harness.Db.Wallets.Select(x => x.UserId).FirstAsync();
        Assert.Equal(expected, (await harness.Service.GetForUserAsync(result.MatchId, playerId)).Data!.Eligibility);
        Assert.All(await harness.Db.Wallets.ToListAsync(), wallet => Assert.Equal(100, wallet.Balance));
        Assert.All(await harness.Db.PlayerProfiles.ToListAsync(), profile => Assert.Equal(0, profile.TotalMatches));
        Assert.All(await harness.Db.MatchRewardGrants.ToListAsync(), grant => Assert.Equal(0, grant.ExperiencePointsAwarded));
    }

    private sealed class RewardHarness : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;

        private RewardHarness(
            SqliteConnection connection,
            AppDbContext db,
            RewardService service,
            Guid matchId)
        {
            _connection = connection;
            Db = db;
            Service = service;
            MatchId = matchId;
        }

        public AppDbContext Db { get; }
        public RewardService Service { get; }
        public Guid MatchId { get; }

        public static async Task<RewardHarness> CreateAsync(
            bool removePlayerWallet = false,
            IRewardPolicy? policy = null,
            IProgressionPolicy? progressionPolicy = null,
            bool testOnly = false,
            string? officialRemoteMap = null)
        {
            var remoteMap = officialRemoteMap ?? (testOnly ? "SciFi" : null);
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(connection)
                .Options;
            var db = new AppDbContext(options);
            await db.Database.EnsureCreatedAsync();

            var hostId = Guid.NewGuid();
            var playerId = Guid.NewGuid();
            var matchId = Guid.NewGuid();
            if (remoteMap != null)
            {
                db.RemoteFixedBalanceVersions.Add(new RemoteFixedBalanceVersion
                {
                    Version = "REWARD-REMOTE", MapId = remoteMap, Difficulty = "NORMAL",
                    SnapshotJson = "{}", ContentHash = new string('A', 64), IsActive = true,
                    CreatedAtUtc = Now.UtcDateTime
                });
            }
            db.Users.AddRange(CreateUser(hostId, "host"), CreateUser(playerId, "player"));
            db.PlayerProfiles.AddRange(
                CreateProfile(hostId, "Host"),
                CreateProfile(playerId, "Player"));
            db.Wallets.Add(new Wallet
            {
                Id = Guid.NewGuid(), UserId = hostId, Balance = 100, UpdatedAt = Now.UtcDateTime
            });
            if (!removePlayerWallet)
            {
                db.Wallets.Add(new Wallet
                {
                    Id = Guid.NewGuid(), UserId = playerId, Balance = 100, UpdatedAt = Now.UtcDateTime
                });
            }

            db.MatchAuthorityBindings.Add(new MatchAuthorityBinding
            {
                MatchId = matchId,
                FusionSessionName = $"reward-{matchId:N}",
                HostUserId = hostId,
                MaxPlayers = 4,
                MapId = remoteMap,
                Difficulty = remoteMap != null ? "NORMAL" : null,
                ResolutionMode = remoteMap != null ? "FIXED" : null,
                BalanceSource = remoteMap != null ? "REMOTE_FIXED" : null,
                BalanceProtocolVersion = remoteMap != null ? "RFB-1" : null,
                BalanceVersion = remoteMap != null ? "REWARD-REMOTE" : null,
                BalanceHash = remoteMap != null ? new string('A', 64) : null,
                MatchDataPolicy = testOnly ? RemoteFixedBalanceContract.TestOnly : RemoteFixedBalanceContract.Standard,
                Status = MatchAuthorityStatus.Ended,
                LeaseExpiresAtUtc = Now.UtcDateTime,
                CreatedAtUtc = Now.AddMinutes(-3).UtcDateTime,
                UpdatedAtUtc = Now.UtcDateTime,
                StartedAtUtc = Now.AddMinutes(-2).UtcDateTime,
                EndedAtUtc = Now.UtcDateTime,
                Players =
                [
                    CreateBinding(matchId, hostId, 1),
                    CreateBinding(matchId, playerId, 2)
                ],
                Result = CreateResult(matchId, hostId, playerId)
            });
            await db.SaveChangesAsync();

            var rewardPolicy = policy ?? new FixedTestRewardPolicy();
            var progression = new ProgressionService(
                progressionPolicy ?? new FixedTestProgressionPolicy());
            return new RewardHarness(
                connection,
                db,
                new RewardService(db, rewardPolicy, progression, new FixedTimeProvider(Now)),
                matchId);
        }

        public async ValueTask DisposeAsync()
        {
            await Db.DisposeAsync();
            await _connection.DisposeAsync();
        }

        private static User CreateUser(Guid id, string name) => new()
        {
            Id = id,
            Email = $"{name}-{id:N}@echo.invalid",
            Username = $"{name}-{id:N}",
            PasswordHash = "not-used",
            Role = UserRole.PLAYER,
            Status = UserStatus.ACTIVE,
            CreatedAt = Now.UtcDateTime,
            UpdatedAt = Now.UtcDateTime
        };

        private static PlayerProfile CreateProfile(Guid userId, string displayName) => new()
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            DisplayName = displayName,
            Level = 1,
            CreatedAt = Now.UtcDateTime,
            UpdatedAt = Now.UtcDateTime
        };

        private static MatchPlayerBinding CreateBinding(Guid matchId, Guid userId, int actor) => new()
        {
            Id = Guid.NewGuid(),
            MatchId = matchId,
            UserId = userId,
            FusionActorNumber = actor,
            JoinProofId = Guid.NewGuid(),
            BoundAtUtc = Now.AddMinutes(-3).UtcDateTime,
            LastSeenAtUtc = Now.UtcDateTime
        };

        private static MatchResult CreateResult(Guid matchId, Guid hostId, Guid playerId) => new()
        {
            MatchId = matchId,
            SubmittedByUserId = hostId,
            Outcome = MatchOutcome.WIN,
            StartedAtUtc = Now.AddMinutes(-2).UtcDateTime,
            EndedAtUtc = Now.UtcDateTime,
            DurationSeconds = 120,
            ObjectiveCompletion = 1m,
            PlayerCount = 2,
            PayloadHash = new string('B', 64),
            RewardStatus = MatchRewardStatus.Pending,
            SubmittedAtUtc = Now.UtcDateTime,
            Players =
            [
                new MatchResultPlayer { MatchId = matchId, UserId = hostId, Survived = true },
                new MatchResultPlayer { MatchId = matchId, UserId = playerId, Survived = true }
            ]
        };
    }

    private sealed class FixedTestRewardPolicy : IRewardPolicy
    {
        public string Version => "TEST-POLICY-v1";
        public bool IsConfigured => true;

        public IReadOnlyList<RewardAllocation> Calculate(RewardMatchSnapshot match) =>
            match.Players.Select(item => new RewardAllocation(item.UserId, 25)).ToArray();
    }

    private sealed class InvalidTestRewardPolicy : IRewardPolicy
    {
        public string Version => "TEST-INVALID-v1";
        public bool IsConfigured => true;

        public IReadOnlyList<RewardAllocation> Calculate(RewardMatchSnapshot match) =>
            [new(Guid.NewGuid(), -1)];
    }

    private sealed class FixedTestProgressionPolicy : IProgressionPolicy
    {
        public string Version => "TEST-PROGRESSION-v1";
        public bool IsConfigured => true;

        public IReadOnlyList<ProgressionAllocation> Calculate(RewardMatchSnapshot match) =>
            match.Players.Select(item => new ProgressionAllocation(item.UserId, 10, true)).ToArray();

        public int GetLevel(long totalExperiencePoints) => totalExperiencePoints >= 10 ? 2 : 1;
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
