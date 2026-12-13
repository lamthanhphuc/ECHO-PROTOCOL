using System.Security.Claims;
using System.Collections.Concurrent;
using System.Text.Json;
using EchoProtocol.Api.Common;
using EchoProtocol.Api.Configurations;
using EchoProtocol.Api.Controllers;
using EchoProtocol.Api.Data;
using EchoProtocol.Api.Data.Telemetry;
using EchoProtocol.Api.DTOs.MatchResults;
using EchoProtocol.Api.DTOs.Leaderboards;
using EchoProtocol.Api.DTOs.Inventory;
using EchoProtocol.Api.DTOs.MatchAuthority;
using EchoProtocol.Api.DTOs.Admin;
using EchoProtocol.Api.DTOs.Payments;
using EchoProtocol.Api.DTOs.Shop;
using EchoProtocol.Api.DTOs.Scenarios;
using EchoProtocol.Api.Entities;
using EchoProtocol.Api.Enums;
using EchoProtocol.Api.Services;
using EchoProtocol.Api.Services.Interfaces;
using EchoProtocol.Api.Services.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using MongoDB.Bson;
using MongoDB.Driver;
using Xunit;

namespace EchoProtocol.Api.Tests;

[CollectionDefinition("M4 PostgreSQL", DisableParallelization = true)]
public sealed class M4PostgreSqlCollectionDefinition;

[Collection("M4 PostgreSQL")]
public sealed partial class MatchResultPostgreSqlIntegrationTests
{
    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task MilestoneMigrationPreservesOwnersAndConcurrentXpGrantAppliesOnce()
    {
        const string previous = "20261122051905_AddRewardProgressionV3";
        await using var scope = await PostgresScope.CreateAsync(previous);
        var seed = await scope.SeedRewardMatchAsync(legacyBindings: true);
        await using (var db = scope.CreateDbContext())
        {
            // Seed the columns available at the original milestone, before commerce migrations.
            var scannerId = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "ShopItems" ("ItemId", "AssetReference", "Category", "Description", "IsActive", "ItemName",
                    "Price", "RequiredLevel", "CreatedAtUtc", "UpdatedAtUtc")
                VALUES ({scannerId}, 'tool_field_scanner', 'TEAM_TOOL', '', TRUE, 'Field Scanner', 100, 1, {Now.UtcDateTime}, {Now.UtcDateTime}),
                       ({Guid.NewGuid()}, 'tool_core_stabilizer', 'TEAM_TOOL', '', TRUE, 'Core Stabilizer', 100, 1, {Now.UtcDateTime}, {Now.UtcDateTime}),
                       ({Guid.NewGuid()}, 'pet_soul_eater', 'PET', '', TRUE, 'Soul Eater', 100, 5, {Now.UtcDateTime}, {Now.UtcDateTime}),
                       ({Guid.NewGuid()}, 'pet_usurper', 'PET', '', TRUE, 'Usurper', 100, 12, {Now.UtcDateTime}, {Now.UtcDateTime});
                INSERT INTO "InventoryItems" ("InventoryItemId", "UserId", "ShopItemId", "Source", "AcquiredAtUtc")
                VALUES ({Guid.NewGuid()}, {seed.HostId}, {scannerId}, 'PURCHASE', {Now.UtcDateTime});
                UPDATE "PlayerProfiles" SET "LevelCurveVersion" = 'LEVEL_V3', "ExperiencePoints" = 240, "LifetimeExperiencePoints" = 240
                WHERE "UserId" = {seed.HostId};
                """);
            await db.GetService<IMigrator>().MigrateAsync();
            db.ChangeTracker.Clear();
            Assert.Equal(6, (await db.ShopItems.SingleAsync(x => x.ItemName == "Field Scanner")).RequiredLevel);
            Assert.Equal(4, (await db.ShopItems.SingleAsync(x => x.ItemName == "Core Stabilizer")).RequiredLevel);
            Assert.Equal(12, (await db.ShopItems.SingleAsync(x => x.ItemName == "Soul Eater")).RequiredLevel);
            Assert.Equal(5, (await db.ShopItems.SingleAsync(x => x.ItemName == "Usurper")).RequiredLevel);
            Assert.True(await db.InventoryItems.AnyAsync(x => x.UserId == seed.HostId && x.ShopItemId == scannerId));
        }
        var request = new AdminGrantExperienceRequest { RequestId = Guid.NewGuid(), Amount = 100, Reason = "Concurrent XP grant test" };
        async Task<ServiceResult<object>> Grant()
        { await using var context = scope.CreateDbContext(); return await new AdminQueryService(context).GrantExperienceAsync(seed.HostId, seed.HostId, request); }
        var results = await Task.WhenAll(Grant(), Grant());
        Assert.All(results, x => Assert.True(x.IsSuccess, x.Message));
        await using var verify = scope.CreateDbContext();
        var current = await verify.PlayerProfiles.SingleAsync(x => x.UserId == seed.HostId);
        Assert.Equal(340, current.ExperiencePoints); Assert.Equal(340, current.LifetimeExperiencePoints); Assert.Equal(2, current.Level);
        Assert.Equal(0, current.TotalMatches); Assert.Equal(0, current.TotalWins);
        Assert.Single(await verify.AdminExperienceGrants.ToListAsync());
        await verify.GetService<IMigrator>().MigrateAsync(previous);
        await verify.GetService<IMigrator>().MigrateAsync();
        verify.ChangeTracker.Clear();
        Assert.Equal(340, (await verify.PlayerProfiles.SingleAsync(x => x.UserId == seed.HostId)).ExperiencePoints);
        Assert.True(await verify.InventoryItems.AnyAsync(x => x.UserId == seed.HostId));
    }

    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task RewardV3MigrationPreservesLevelFractionLifetimeAndLegacyOwners()
    {
        const string previous = "20261119043014_RaiseRewardV2Maximum320";
        await using var scope = await PostgresScope.CreateAsync(previous);
        var seed = await scope.SeedMatchAsync(legacyBindings: true);
        await using var db = scope.CreateDbContext();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "PlayerProfiles" ("Id", "UserId", "DisplayName", "Level", "ExperiencePoints", "CreatedAt", "UpdatedAt")
            VALUES ({Guid.NewGuid()}, {seed.HostId}, 'Veteran', 7, 3495, {Now.UtcDateTime}, {Now.UtcDateTime}),
                   ({Guid.NewGuid()}, {seed.PlayerId}, 'Legacy', 35, 17000, {Now.UtcDateTime}, {Now.UtcDateTime});
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "RewardConfigurations" ("Id", "EffectiveAtUtc", "UpdatedByUserId", "Participation", "Objective", "Win",
                "Survival", "Contribution", "Disconnected", "Maximum", "PolicyKey")
            VALUES ({RewardConfiguration.SharedId}, {Now.UtcDateTime}, {seed.HostId}, 0, 70, 150, 10, 70, 0, 320, 'REWARD_V2');
            """);
        await db.GetService<IMigrator>().MigrateAsync();
        Assert.True((await db.RewardConfigurations.SingleAsync()).HasValidV3Settings());
        var host = await db.PlayerProfiles.SingleAsync(x => x.UserId == seed.HostId);
        var legacy = await db.PlayerProfiles.SingleAsync(x => x.UserId == seed.PlayerId);
        Assert.Equal(7, host.Level); Assert.Equal(2619, host.ExperiencePoints);
        Assert.Equal(3495, host.LifetimeExperiencePoints); Assert.Equal("LEVEL_V3", host.LevelCurveVersion);
        Assert.Equal(35, legacy.Level); Assert.Equal(40850, legacy.ExperiencePoints);
        await ShopCatalogSeeder.SeedProductionCatalogAsync(db, TimeProvider.System, NullLogger.Instance);
        var priest = await db.ShopItems.SingleAsync(x => x.ItemName == "Cursed Priest");
        Assert.Equal(6, priest.RequiredLevel);
        Assert.All(await db.ShopItems.Where(x => x.Category == "TEAM_TOOL" && x.ItemName != "Core Stabilizer" && x.ItemName != "Field Scanner").ToListAsync(), x => Assert.Equal(1, x.RequiredLevel));
        Assert.Equal(4, (await db.ShopItems.SingleAsync(x => x.ItemName == "Core Stabilizer")).RequiredLevel);
        Assert.Equal(6, (await db.ShopItems.SingleAsync(x => x.ItemName == "Field Scanner")).RequiredLevel);
        db.InventoryItems.Add(new InventoryItem { InventoryItemId = Guid.NewGuid(), UserId = seed.HostId,
            ShopItemId = priest.ItemId, Source = InventoryAcquisitionSource.PURCHASE, AcquiredAtUtc = Now.UtcDateTime });
        await db.SaveChangesAsync();
        var admin = new EconomyAdminService(db, new FixedTimeProvider(Now));
        var update = await admin.ApplyPriceAsync(seed.HostId, new ProposeShopPrice(priest.ItemId, priest.Price,
            priest.Price, "Test level unlock configuration", 8, 6), CancellationToken.None);
        Assert.True(update.IsSuccess, update.Message);
        db.ChangeTracker.Clear();
        Assert.Equal(8, (await db.ShopItems.SingleAsync(x => x.ItemId == priest.ItemId)).RequiredLevel);
        Assert.True(await db.InventoryItems.AnyAsync(x => x.UserId == seed.HostId && x.ShopItemId == priest.ItemId));
        Assert.Equal(8, (await db.Set<ShopPriceProposal>().SingleAsync()).ProposedRequiredLevel);
        // Debug markers also work for older matches without a remote balance snapshot.
        var debugMatch = await db.MatchAuthorityBindings.SingleAsync();
        debugMatch.MatchDataPolicy = RemoteFixedBalanceContract.TestOnly;
        await db.SaveChangesAsync();
        debugMatch.MatchDataPolicy = RemoteFixedBalanceContract.Standard;
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();
        await db.GetService<IMigrator>().MigrateAsync(previous);
        await db.GetService<IMigrator>().MigrateAsync();
        db.ChangeTracker.Clear();
        Assert.Equal(7, (await db.PlayerProfiles.SingleAsync(x => x.UserId == seed.HostId)).Level);
        Assert.Equal(3495, (await db.PlayerProfiles.SingleAsync(x => x.UserId == seed.HostId)).LifetimeExperiencePoints);
        Assert.True(await db.InventoryItems.AnyAsync(x => x.UserId == seed.HostId && x.ShopItemId == priest.ItemId));
        Assert.Equal(RemoteFixedBalanceContract.TestOnly, (await db.MatchAuthorityBindings.SingleAsync()).MatchDataPolicy);
    }

    [Fact, Trait("Category", "M4RewardPostgreSqlIntegration")]
    public async Task V3ConcurrentRewardUsesSnapshotAndFeedsEconomyTelemetry()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedRewardMatchAsync(mapId: "Scene_A");
        var settings = new RewardConfiguration { PolicyKey = "REWARD_V3" };
        var preview = RewardPreview.Calculate(new(settings, "Scene_A", "NORMAL", "WIN", "STANDARD",
            120, 120, 1m, 4, 2, 0, true, false));
        Assert.NotNull(preview);
        await using (var db = scope.CreateDbContext())
        {
            var match = await db.MatchAuthorityBindings.SingleAsync();
            match.RewardPolicyVersion = "REWARD_V3"; match.ProgressionPolicyVersion = "PROGRESSION_V3";
            match.RewardConfigurationJson = JsonSerializer.Serialize(settings);
            var result = await db.MatchResults.Include(x => x.Players).SingleAsync();
            result.EvidenceVersion = 2;
            foreach (var player in result.Players)
            { player.ObjectiveActions = 4; player.RescueActions = 2; player.EvidenceComplete = true; }
            foreach (var profile in await db.PlayerProfiles.ToListAsync())
            { profile.LevelCurveVersion = "LEVEL_V3"; profile.ExperiencePoints = 249; }
            await db.SaveChangesAsync();
        }
        var results = await Task.WhenAll(ProcessRewardAsync(scope, seed.MatchId), ProcessRewardAsync(scope, seed.MatchId));
        Assert.All(results, result => Assert.True(result.IsSuccess, result.Message));
        Assert.Single(results, x => x.Data!.IsReplay);
        await using var verify = scope.CreateDbContext();
        Assert.All(await verify.PlayerProfiles.ToListAsync(), x => { Assert.Equal(424, x.ExperiencePoints); Assert.Equal(2, x.Level); });
        Assert.All(await verify.MatchRewardGrants.ToListAsync(), grant =>
        {
            Assert.Equal(320, grant.CurrencyAmount);
            Assert.Equal(preview.Credits, grant.CurrencyAmount);
            Assert.Equal(preview.Experience, grant.ExperiencePointsAwarded);
        });
        var telemetry = await new EconomyAdminService(verify, new FixedTimeProvider(Now))
            .GetAsync(seed.HostId, default, includeRewardAudit: true);
        var json = JsonSerializer.SerializeToElement(telemetry.Data);
        var audit = json.GetProperty("RewardAudit");
        Assert.Equal(1, audit.GetProperty("Complete").GetInt32());
        Assert.Equal(350, audit.GetProperty("Experience").GetInt64());
        Assert.Equal(2, audit.GetProperty("XpSamples").GetInt32());
        Assert.Equal(640, Assert.Single(audit.GetProperty("Groups").EnumerateArray()).GetProperty("Credits").GetInt64());
        var cohort = Assert.Single(json.GetProperty("RewardTelemetry").GetProperty("Cohorts").EnumerateArray());
        Assert.Equal(1, cohort.GetProperty("Matches").GetInt32());
        Assert.Equal(JsonValueKind.Null, cohort.GetProperty("SuggestedReferenceMinutes").ValueKind);
        (await verify.MatchAuthorityBindings.SingleAsync()).MatchDataPolicy = RemoteFixedBalanceContract.TestOnly;
        await verify.SaveChangesAsync();
        telemetry = await new EconomyAdminService(verify, new FixedTimeProvider(Now)).GetAsync(seed.HostId, default);
        Assert.Empty(JsonSerializer.SerializeToElement(telemetry.Data).GetProperty("RewardTelemetry").GetProperty("Cohorts").EnumerateArray());
    }

    [Fact, Trait("Category", "M4PostgreSqlIntegration"), Trait("Feature", "AEDV02")]
    public async Task AEDV02PilotMigrationRoundTripPreservesExistingMatchAndUserRows()
    {
        const string previous = "20261011053603_AddAEDPhase8DirectorApprovals";
        const string pilot = "20261014102100_AddAEDV02PilotLedger";
        await using var scope = await PostgresScope.CreateAsync(previous);
        await using var db = scope.CreateDbContext();
        Assert.Equal(0, await LeaderboardContextColumnCountAsync(db));
        var seed = await scope.SeedMatchAsync(legacyBindings: true);
        int users = await db.Users.CountAsync();
        await db.GetService<IMigrator>().MigrateAsync();
        Assert.Equal(2, await LeaderboardContextColumnCountAsync(db));
        Assert.Contains(pilot, await db.Database.GetAppliedMigrationsAsync());
        Assert.Equal(2, await db.MatchPlayerBindings.CountAsync(x => x.MatchId == seed.MatchId));
        Assert.All(await db.MatchPlayerBindings.Where(x => x.MatchId == seed.MatchId).ToArrayAsync(), x => Assert.False(x.HadGameplayDisconnect));
        var disconnected = await db.MatchPlayerBindings.SingleAsync(x => x.MatchId == seed.MatchId && x.UserId == seed.HostId);
        disconnected.HadGameplayDisconnect = true;
        await db.SaveChangesAsync();
        Assert.Equal(0, await db.AEDV02Decisions.CountAsync());
        Assert.Equal(0, await db.AEDV02VerifiedSources.CountAsync());
        Assert.Equal(0, await db.AEDV02SkillObservations.CountAsync());
        Assert.Equal(0, await db.AEDV02SceneContents.CountAsync());
        await db.GetService<IMigrator>().MigrateAsync(previous);
        Assert.Equal(0, await LeaderboardContextColumnCountAsync(db));
        Assert.Contains(pilot, await db.Database.GetPendingMigrationsAsync());
        Assert.Equal(users, await db.Users.CountAsync());
        Assert.True(await db.MatchAuthorityBindings.AnyAsync(x => x.MatchId == seed.MatchId));
        await db.GetService<IMigrator>().MigrateAsync();
        await db.GetService<IMigrator>().MigrateAsync();
        Assert.Equal(2, await LeaderboardContextColumnCountAsync(db));
        Assert.Equal(0, await db.AEDV02Decisions.CountAsync());
        Assert.Equal(users, await db.Users.CountAsync());
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        db.ChangeTracker.Clear();
        Assert.Equal(2, await db.MatchPlayerBindings.CountAsync(x => x.MatchId == seed.MatchId));
        Assert.All(await db.MatchPlayerBindings.Where(x => x.MatchId == seed.MatchId).ToArrayAsync(), x => Assert.False(x.HadGameplayDisconnect));
    }
    private static readonly DateTimeOffset Now =
        new(2026, 9, 20, 12, 0, 0, TimeSpan.Zero);

    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task SalvageLeaderboardMigrationRanksAResultFromAnExistingCheckpoint()
    {
        await using var scope = await PostgresScope.CreateAsync("20261127043652_AddSalvageServerCheckpoints");
        var seed = await scope.SeedMatchAsync(legacyBindings: true, testOnly: true,
            mapId: MatchContentCatalog.SalvageMap, rewardPolicyVersion: SalvageRewardPolicy.PolicyVersion);
        await using var db = scope.CreateDbContext();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "MatchPlayerBindings" SET "Participated" = TRUE WHERE "MatchId" = {seed.MatchId};
            """);
        db.SalvageCheckpoints.Add(new SalvageCheckpoint
        {
            MatchId = seed.MatchId, OwnerId = seed.HostId, Revision = 4,
            StateJson = "{\"cycle\":8}", ResultJson = "{}", SavedAtUtc = Now.UtcDateTime
        });
        await db.SaveChangesAsync();
        await db.GetService<IMigrator>().MigrateAsync();
        db.ChangeTracker.Clear();
        Assert.Equal("{\"cycle\":8}", (await db.SalvageCheckpoints.SingleAsync()).StateJson);
        Assert.Null((await db.MatchAuthorityBindings.SingleAsync()).SalvageRulesVersion);

        var request = CreateRequest(seed);
        request.Outcome = MatchOutcome.LOSE;
        request.ObjectiveCompletion = 0;
        request.EvidenceVersion = 2;
        request.SalvageCompletedDays = 3;
        request.SalvageCompletedLevels = 0;
        request.SalvageRunFailed = true;
        foreach (var player in request.Players)
        {
            player.Survived = false;
            player.EvidenceComplete = true;
            player.ObjectiveActions = 0;
            player.RescueActions = 0;
        }

        var result = await new MatchResultService(db, new FixedTimeProvider(Now)).SubmitAsync(seed.HostId, seed.MatchId, request);
        Assert.True(result.IsSuccess, result.Message);
        Assert.True((await db.SalvageCheckpoints.SingleAsync()).Failed);
        var page = await new LeaderboardService(db).GetAsync(LeaderboardMode.TEAM, MatchContentCatalog.SalvageMap, "NORMAL", 1, 10, default);
        Assert.Equal(8, Assert.Single(page.Items).ReachedLevel);
    }

    private static Task<int> LeaderboardContextColumnCountAsync(AppDbContext db) =>
        db.Database.SqlQueryRaw<int>("""
            SELECT count(*)::int AS "Value" FROM information_schema.columns
            WHERE table_schema = current_schema() AND table_name = 'MatchAuthorityBindings'
              AND column_name IN ('MapId', 'Difficulty')
            """).SingleAsync();

    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task ValidHostResultPersistsExactAuthorizedRosterAndPayload()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedMatchAsync();
        var request = CreateRequest(seed);

        var submitted = await SubmitAsync(scope, seed, request);

        Assert.True(submitted.IsSuccess, submitted.Message);
        await using var verify = scope.CreateDbContext();
        var stored = await verify.MatchResults.AsNoTracking().Include(item => item.Players)
            .SingleAsync(item => item.MatchId == seed.MatchId);
        Assert.Equal(seed.HostId, stored.SubmittedByUserId);
        Assert.Equal(request.Outcome, stored.Outcome);
        Assert.Equal(request.ObjectiveCompletion, stored.ObjectiveCompletion);
        Assert.Equal(request.Players.Select(item => item.UserId).Order().ToArray(),
            stored.Players.Select(item => item.UserId).Order().ToArray());
        Assert.All(request.Players, submittedPlayer =>
        {
            var persistedPlayer = Assert.Single(stored.Players, item => item.UserId == submittedPlayer.UserId);
            Assert.Equal(submittedPlayer.Survived, persistedPlayer.Survived);
            Assert.Equal(submittedPlayer.DetectionCount, persistedPlayer.DetectionCount);
            Assert.Equal(submittedPlayer.DownedCount, persistedPlayer.DownedCount);
            Assert.Equal(submittedPlayer.ReviveCount, persistedPlayer.ReviveCount);
            Assert.Equal(submittedPlayer.ObjectiveContribution, persistedPlayer.ObjectiveContribution);
        });
        Assert.Equal(MatchAuthorityStatus.Ended,
            (await verify.MatchAuthorityBindings.AsNoTracking().SingleAsync(item => item.MatchId == seed.MatchId)).Status);
    }

    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task MigrationAppliesToRealPostgreSql()
    {
        await using var scope = await PostgresScope.CreateAsync();
        await using var db = scope.CreateDbContext();

        var applied = await db.Database.GetAppliedMigrationsAsync();
        var pending = await db.Database.GetPendingMigrationsAsync();

        Assert.Contains(applied, name => name.EndsWith("AddMatchResultsM4009"));
        Assert.Contains(applied, name => name.EndsWith("AddRewardWalletLedgerM4010"));
        Assert.Contains(applied, name => name.EndsWith("AddPlayerProgressionM4011"));
        Assert.Contains(applied, name => name.EndsWith("AddShopCatalogM4012M4013"));
        Assert.Contains(applied, name => name.EndsWith("AddPurchaseInventoryM4014M4015"));
        Assert.Contains(applied, name => name.EndsWith("AddPlayerAIProfileMatchScoreM4027M4038M4039"));
        Assert.Contains(applied, name => name.EndsWith("AddTeamProfileM4040"));
        Assert.Contains(applied, name => name.EndsWith("AddScenarioConfigRegistryM4043M4045"));
        Assert.Contains(applied, name => name.EndsWith("AddScenarioDecisionsM4051M4049"));
        Assert.Contains(applied, name => name.EndsWith("AddPaymentOrdersM4054"));
        Assert.Contains(applied, name => name.EndsWith("AddPayOSCheckoutWebhookFulfillmentM4055M4056M4057"));
        Assert.Contains(applied, name => name.EndsWith("ExtendMatchDurationTo45Minutes"));
        Assert.Contains(applied, name => name.EndsWith("AddRemoteFixedBalanceV1"));
        Assert.Empty(pending);
    }

    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task RemoteFixedMigrationPreservesLegacyMatches()
    {
        const string beforeRfb = "20261030090842_AddUserAgreementAcceptance";
        await using var scope = await PostgresScope.CreateAsync(beforeRfb);
        var hostId = Guid.NewGuid();
        var matchId = Guid.NewGuid();
        await using (var db = scope.CreateDbContext())
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "Users" ("Id", "Email", "Username", "PasswordHash", "Role", "Status", "CreatedAt", "UpdatedAt")
                VALUES ({hostId}, {$"{hostId:N}@echo.invalid"}, {$"legacy-{hostId:N}"}, {"unused"}, {"PLAYER"}, {"ACTIVE"}, {Now.UtcDateTime}, {Now.UtcDateTime})
                """);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "MatchAuthorityBindings"
                    ("MatchId", "FusionSessionName", "HostUserId", "MaxPlayers", "Status", "LeaseExpiresAtUtc", "CreatedAtUtc", "UpdatedAtUtc", "StartedAtUtc", "EndedAtUtc", "MapId", "Difficulty")
                VALUES ({matchId}, {$"legacy-{matchId:N}"}, {hostId}, {4}, {"Lobby"}, {Now.AddMinutes(1).UtcDateTime}, {Now.UtcDateTime}, {Now.UtcDateTime}, {null}, {null}, {null}, {null})
                """);
            await db.GetService<IMigrator>().MigrateAsync();
        }

        await using var verify = scope.CreateDbContext();
        var legacy = await verify.MatchAuthorityBindings.SingleAsync(item => item.MatchId == matchId);
        Assert.Equal("STANDARD", legacy.MatchDataPolicy);
        Assert.Null(legacy.ResolutionMode);
        Assert.Null(legacy.BalanceVersion);
    }

    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task BalancePolicyRejectsPartialContext()
    {
        await using var scope = await PostgresScope.CreateAsync();
        await using var db = scope.CreateDbContext();

        var hostId = Guid.NewGuid();

        db.Users.Add(CreateScenarioUser(hostId, "rfb-policy-check"));

        db.MatchAuthorityBindings.Add(new MatchAuthorityBinding
        {
            MatchId = Guid.NewGuid(),
            FusionSessionName = $"rfb-partial-{Guid.NewGuid():N}",
            HostUserId = hostId,
            MaxPlayers = 2,

            Status = MatchAuthorityStatus.Lobby,
            LeaseExpiresAtUtc = Now.AddMinutes(5).UtcDateTime,
            CreatedAtUtc = Now.UtcDateTime,
            UpdatedAtUtc = Now.UtcDateTime,

            MapId = "SciFi",
            Difficulty = "NORMAL",

            ResolutionMode = "FIXED",
            BalanceSource = null,
            BalanceProtocolVersion = "RFB-1",
            BalanceVersion = null,
            BalanceHash = null,
            MatchDataPolicy = "STANDARD"
        });

        var error = await Assert.ThrowsAsync<DbUpdateException>(
            () => db.SaveChangesAsync());

        var postgres = Assert.IsType<PostgresException>(
            error.InnerException);

        Assert.Equal(
            PostgresErrorCodes.CheckViolation,
            postgres.SqlState);

        Assert.Equal(
            "CK_MatchAuthorityBindings_BalancePolicy",
            postgres.ConstraintName);
    }

    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task RemoteFixedOnlyOneActiveVersionPerMapDifficultyProtocol()
    {
        await using var scope = await PostgresScope.CreateAsync();
        await using var db = scope.CreateDbContext();
        db.RemoteFixedBalanceVersions.Add(CreateRemoteBalance("RFB-UNIQUE-1"));
        await db.SaveChangesAsync();
        db.RemoteFixedBalanceVersions.Add(CreateRemoteBalance("RFB-UNIQUE-2"));
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public Task RemoteFixedPublishedVersionCannotChangePayload() =>
        AssertRemoteVersionUpdateRejected("SnapshotJson", "{}");

    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public Task RemoteFixedPublishedVersionCannotChangeHash() =>
        AssertRemoteVersionUpdateRejected("ContentHash", new string('0', 64));

    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task RemoteFixedVersionCanBeDeactivated()
    {
        await using var scope = await PostgresScope.CreateAsync();
        await using (var db = scope.CreateDbContext())
        {
            db.RemoteFixedBalanceVersions.Add(CreateRemoteBalance("RFB-DEACTIVATE"));
            await db.SaveChangesAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"RemoteFixedBalanceVersions\" SET \"IsActive\" = FALSE WHERE \"Version\" = {"RFB-DEACTIVATE"}");
        }
        await using var verify = scope.CreateDbContext();
        Assert.False((await verify.RemoteFixedBalanceVersions.SingleAsync()).IsActive);
    }

    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task RemoteFixedVersionCannotBeDeleted()
    {
        await using var scope = await PostgresScope.CreateAsync();
        await using var db = scope.CreateDbContext();
        db.RemoteFixedBalanceVersions.Add(CreateRemoteBalance("RFB-DELETE"));
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync(
            $"DELETE FROM \"RemoteFixedBalanceVersions\" WHERE \"Version\" = {"RFB-DELETE"}"));
    }

    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task StartedMatchContextCannotChange()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedMatchAsync();
        await using var db = scope.CreateDbContext();
        await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE \"MatchAuthorityBindings\" SET \"StartedAtUtc\" = {null}, \"ResolutionMode\" = {"FIXED"} WHERE \"MatchId\" = {seed.MatchId}"));
    }

    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task StartedMatchCanRenewLease()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedMatchAsync();
        await using var db = scope.CreateDbContext();
        var extended = Now.AddMinutes(10).UtcDateTime;
        Assert.Equal(1, await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE \"MatchAuthorityBindings\" SET \"LeaseExpiresAtUtc\" = {extended} WHERE \"MatchId\" = {seed.MatchId}"));
    }

    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task ConcurrentIdenticalV2StartReturnsSameBalance()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await SeedRemoteStartMatchAsync(scope);
        await using var firstDb = scope.CreateDbContext();
        await using var secondDb = scope.CreateDbContext();
        var request = RemoteStartRequest();
        var results = await Task.WhenAll(
            CreateRemoteMatchService(firstDb).StartV2Async(seed.HostId, seed.MatchId, request, CancellationToken.None),
            CreateRemoteMatchService(secondDb).StartV2Async(seed.HostId, seed.MatchId, request, CancellationToken.None));
        Assert.All(results, item => Assert.True(item.IsSuccess));
        Assert.Single(results.Select(item => item.Data!.BalanceVersion).Distinct());
    }

    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task ConcurrentConflictingV2StartHasOneWinner()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await SeedRemoteStartMatchAsync(scope);
        await using var firstDb = scope.CreateDbContext();
        await using var secondDb = scope.CreateDbContext();
        var first = RemoteStartRequest();
        var second = new StartMatchV2Request
        {
            MapId = "SciFi", Difficulty = "NORMAL", ResolutionMode = "ADAPTIVE",
            BalanceSource = "LOCAL", BalanceProtocolVersion = "RFB-1"
        };
        var results = await Task.WhenAll(
            CreateRemoteMatchService(firstDb).StartV2Async(seed.HostId, seed.MatchId, first, CancellationToken.None),
            CreateRemoteMatchService(secondDb).StartV2Async(seed.HostId, seed.MatchId, second, CancellationToken.None));
        Assert.Single(results, item => item.IsSuccess);
        Assert.Single(results, item => !item.IsSuccess && item.ErrorCode == ErrorCodes.MatchSessionConflict);
    }

    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task RemoteFixedSelectionRemainsValidDuringPublish()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await SeedRemoteStartMatchAsync(scope);
        await using var publishDb = scope.CreateDbContext();
        await using var startDb = scope.CreateDbContext();
        var json = RemoteFixedBalanceTests.ValidSnapshot.Replace("\"maxHealth\": 100", "\"maxHealth\": 101");
        var replacement = CreateRemoteBalance("RFB-PUBLISH-2", json);
        var publish = Task.Run(async () =>
        {
            await using var tx = await publishDb.Database.BeginTransactionAsync();
            await publishDb.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE \"RemoteFixedBalanceVersions\" SET \"IsActive\" = FALSE WHERE \"Version\" = {"RFB-START-1"}");
            publishDb.RemoteFixedBalanceVersions.Add(replacement);
            await publishDb.SaveChangesAsync();
            await tx.CommitAsync();
        });
        var start = CreateRemoteMatchService(startDb).StartV2Async(seed.HostId, seed.MatchId,
            RemoteStartRequest(), CancellationToken.None);
        await Task.WhenAll(publish, start);
        var started = await start;
        Assert.True(started.IsSuccess);
        await using var verify = scope.CreateDbContext();
        var locked = await verify.MatchAuthorityBindings.SingleAsync(item => item.MatchId == seed.MatchId);
        var selected = await verify.RemoteFixedBalanceVersions.SingleAsync(item => item.Version == locked.BalanceVersion);
        Assert.Equal(selected.ContentHash, locked.BalanceHash);
        Assert.True(RemoteFixedBalanceContract.IsValidSnapshot(selected.SnapshotJson));
    }

    [Fact, Trait("Category", "M4ScenarioPostgreSqlIntegration")]
    public async Task ScenarioRegistry_PersistsAndResolvesApprovedFixedFallback()
    {
        await using var scope = await PostgresScope.CreateAsync();
        await using var db = scope.CreateDbContext();
        db.ScenarioContentDefinitions.AddRange(CreateScenarioContent());
        db.ScenarioConfigs.Add(CreateScenarioFallback());
        await db.SaveChangesAsync();

        var result = await new ScenarioConfigRegistry(db).ResolveWithFixedFallbackAsync(
            "unknown", "unknown", "TEST_UNITY_CONTRACT_V1");

        Assert.True(result.IsSuccess);
        Assert.True(result.Data!.UsedFixedFallback);
        Assert.Equal("TEST_FIXED", result.Data.Config.ScenarioConfigId);
    }

    [Fact, Trait("Category", "M4ScenarioPostgreSqlIntegration")]
    public async Task ScenarioRegistry_AllowsOnlyOneProductionFallbackPerCompatibilityVersion()
    {
        await using var scope = await PostgresScope.CreateAsync();
        await using var db = scope.CreateDbContext();
        db.ScenarioConfigs.Add(CreateScenarioFallback());
        var duplicate = CreateScenarioFallback();
        duplicate.ScenarioConfigId = "TEST_FIXED_DUPLICATE";
        duplicate.ScenarioConfigVersion = "TEST_FIXED_DUPLICATE_V1";
        db.ScenarioConfigs.Add(duplicate);

        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact, Trait("Category", "M4ScenarioDecisionPostgreSqlIntegration")]
    public async Task ScenarioDecision_ConcurrentIdenticalRequests_CommitExactlyOnce()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await SeedScenarioDecisionAsync(scope);
        await using var firstDb = scope.CreateDbContext();
        await using var secondDb = scope.CreateDbContext();
        var first = CreateScenarioService(firstDb);
        var second = CreateScenarioService(secondDb);
        var request = new ResolveScenarioRequest
        { DecisionId = Guid.NewGuid(), ResolutionMode = ScenarioResolutionMode.Fixed, UnityCompatibilityVersion = "TEST_UNITY_CONTRACT_V1" };

        var results = await Task.WhenAll(
            first.ResolvePreMatchAsync(seed.HostId, seed.MatchId, request),
            second.ResolvePreMatchAsync(seed.HostId, seed.MatchId, request));

        Assert.All(results, item => Assert.True(item.IsSuccess));
        Assert.Single(results, item => item.Data!.IsReplay);
        await using var verify = scope.CreateDbContext();
        Assert.Equal(1, await verify.ScenarioDecisions.CountAsync());
        Assert.Equal(1, await verify.AdaptiveInputSnapshots.CountAsync());
        Assert.Empty(await verify.ScenarioApplyReceipts.ToArrayAsync());
    }

    [Fact, Trait("Category", "M4ScenarioDecisionPostgreSqlIntegration")]
    public async Task ScenarioDecision_ConcurrentConflictingRequests_HasOneCurrentWinner()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await SeedScenarioDecisionAsync(scope);
        await using var firstDb = scope.CreateDbContext();
        await using var secondDb = scope.CreateDbContext();
        var first = CreateScenarioService(firstDb);
        var second = CreateScenarioService(secondDb);

        var results = await Task.WhenAll(
            first.ResolvePreMatchAsync(seed.HostId, seed.MatchId, new ResolveScenarioRequest
            { DecisionId = Guid.NewGuid(), ResolutionMode = ScenarioResolutionMode.Fixed, UnityCompatibilityVersion = "TEST_UNITY_CONTRACT_V1" }),
            second.ResolvePreMatchAsync(seed.HostId, seed.MatchId, new ResolveScenarioRequest
            { DecisionId = Guid.NewGuid(), ResolutionMode = ScenarioResolutionMode.Adaptive, UnityCompatibilityVersion = "TEST_UNITY_CONTRACT_V1" }));

        Assert.Single(results, item => item.IsSuccess);
        Assert.Single(results, item => !item.IsSuccess && item.ErrorCode == ErrorCodes.ScenarioDecisionConflict);
        await using var verify = scope.CreateDbContext();
        Assert.Equal(1, await verify.ScenarioDecisions.CountAsync(item => item.IsCurrent));
    }

    [Fact, Trait("Category", "M4PlayerAIProfilePostgreSqlIntegration")]
    public async Task PlayerAIProfile_PersistsProfileAndDimensionReceipts()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedRewardMatchAsync();
        await using var db = scope.CreateDbContext();
        var aggregation = CreateProfileAggregation(seed.MatchId, seed.HostId, Now.UtcDateTime);
        var updater = new PlayerAIProfileUpdater(
            db, new StaticProfileAggregator(aggregation), CreateProfilePolicy(),
            new FixedTimeProvider(Now));

        var result = await updater.ProcessAsync(seed.MatchId, seed.HostId);

        Assert.True(result.IsSuccess);
        db.ChangeTracker.Clear();
        var profile = await db.PlayerAIProfiles.Include(item => item.MatchScores)
            .SingleAsync(item => item.UserId == seed.HostId);
        Assert.Equal(1, profile.ProfileRevision);
        Assert.Equal(2, profile.MatchScores.Count);
        Assert.Equal(100m, profile.SurvivalScore);
        Assert.Null(profile.ObjectiveScore);
    }

    [Fact, Trait("Category", "M4TelemetryProfileMongoPostgreSqlIntegration")]
    public async Task IngestedMongoTelemetryPersistsPlayerAndTeamLineageAndReplayIsIdempotent()
    {
        var mongoUri = RequiredLocalMongoUri();
        var databaseName = $"echo_protocol_bm04_profile_{Guid.NewGuid():N}";
        var mongoClient = new MongoClient(mongoUri);
        try
        {
            await using var scope = await PostgresScope.CreateAsync();
            var seed = await scope.SeedRewardMatchAsync();
            var mongoDatabase = mongoClient.GetDatabase(databaseName);
            var mongoSettings = Options.Create(new MongoDbSettings
            {
                DatabaseName = databaseName,
                TelemetryCollectionName = "telemetry_events",
                MaxBatchSize = 500,
                SupportedSchemaVersion = "1.1",
                MaxValueJsonBytes = 32_768,
                MaxFutureSkewMinutes = 5,
                MaxEventAgeDays = 7
            });
            var repository = new MongoTelemetryEventRepository(mongoDatabase, mongoSettings);
            await repository.EnsureIndexesAsync();
            await using var db = scope.CreateDbContext();
            var authority = CreateRemoteMatchService(db);
            var accepted = await TelemetryServiceTests.IngestV02Trace(
                seed.MatchId, CreateIngestedProfileTelemetry(seed), Now.UtcDateTime,
                authority, seed.HostId, repository, teamSize: 2);
            Assert.Equal(8, accepted.Length);
            Assert.All(accepted, item => Assert.Equal(seed.MatchId, item.MatchId));
            Assert.Equal(2, accepted.Where(item => item.EventType == "PLAYER_ESCAPED").Select(item => item.UserId).Distinct().Count());

            var persistedEvents = await repository.LoadAcceptedMatchEventsAsync(seed.MatchId);
            Assert.Equal(accepted.Select(item => item.Id).Order(), persistedEvents.Select(item => item.Id).Order());
            var aggregator = new MatchTelemetryAggregator(db, repository, CreateProfilePolicy());
            var aggregation = await aggregator.AggregateAsync(seed.MatchId, seed.HostId);
            Assert.Equal(MatchProfileEligibilityStatus.Eligible, aggregation.Eligibility);
            Assert.Equal(TelemetryCompleteness.Complete, aggregation.Completeness);
            Assert.Equal(seed.MatchId, aggregation.MatchId);
            Assert.Equal(seed.HostId, aggregation.UserId);

            var updater = new PlayerAIProfileUpdater(
                db, aggregator, CreateProfilePolicy(), new FixedTimeProvider(Now));
            var playerResult = await updater.ProcessAsync(seed.MatchId, seed.HostId);
            Assert.True(playerResult.IsSuccess, playerResult.Message);
            db.ChangeTracker.Clear();
            var profileBeforeReplay = await db.PlayerAIProfiles.AsNoTracking()
                .SingleAsync(item => item.UserId == seed.HostId);
            var playerReceiptsBeforeReplay = await db.MatchScores.AsNoTracking()
                .Where(item => item.MatchId == seed.MatchId && item.UserId == seed.HostId)
                .OrderBy(item => item.Dimension).ToArrayAsync();
            Assert.NotEmpty(playerReceiptsBeforeReplay);
            Assert.All(playerReceiptsBeforeReplay, receipt =>
            {
                Assert.Equal(profileBeforeReplay.ProfileLineageId, receipt.ProfileLineageId);
                Assert.Equal(ProfileContributionStatus.Contributing, receipt.ContributionStatus);
                Assert.Equal("1.1", receipt.SourceTelemetrySchemaVersion);
                Assert.False(string.IsNullOrWhiteSpace(receipt.SourceEvidenceFingerprint));
            });

            var teamService = new TeamProfileService(
                db, repository, CreateTeamProfilePolicy(), new FixedTimeProvider(Now));
            var teamResult = await teamService.ProcessAsync(seed.MatchId);
            Assert.True(teamResult.IsSuccess, teamResult.Message);
            db.ChangeTracker.Clear();
            var teamBeforeReplay = await db.TeamProfiles.AsNoTracking()
                .SingleAsync(item => item.MatchId == seed.MatchId);
            Assert.Equal(30m, teamBeforeReplay.ObjectiveTimeSeconds);
            Assert.Equal("1.1", teamBeforeReplay.SourceTelemetrySchemaVersion);
            Assert.False(string.IsNullOrWhiteSpace(teamBeforeReplay.SourceFingerprint));

            var duplicate = await TelemetryServiceTests.IngestV02Trace(
                seed.MatchId, accepted, Now.UtcDateTime, authority, seed.HostId, repository, teamSize: 2);
            Assert.Equal(accepted.Select(item => item.Id).Order(), duplicate.Select(item => item.Id).Order());
            Assert.Equal(8, (await repository.LoadAcceptedMatchEventsAsync(seed.MatchId)).Count);
            Assert.True((await updater.ProcessAsync(seed.MatchId, seed.HostId)).IsSuccess);
            Assert.True((await teamService.ProcessAsync(seed.MatchId)).Data!.IsDuplicate);

            db.ChangeTracker.Clear();
            var profileAfterReplay = await db.PlayerAIProfiles.AsNoTracking()
                .SingleAsync(item => item.UserId == seed.HostId);
            var playerReceiptsAfterReplay = await db.MatchScores.AsNoTracking()
                .Where(item => item.MatchId == seed.MatchId && item.UserId == seed.HostId)
                .OrderBy(item => item.Dimension).ToArrayAsync();
            var teamAfterReplay = await db.TeamProfiles.AsNoTracking()
                .SingleAsync(item => item.MatchId == seed.MatchId);
            Assert.Equal(profileBeforeReplay.ProfileRevision, profileAfterReplay.ProfileRevision);
            Assert.Equal(playerReceiptsBeforeReplay.Select(item => item.Id), playerReceiptsAfterReplay.Select(item => item.Id));
            Assert.Equal(teamBeforeReplay.ProcessingRevision, teamAfterReplay.ProcessingRevision);
            Assert.Equal(teamBeforeReplay.SourceFingerprint, teamAfterReplay.SourceFingerprint);
        }
        finally
        {
            await mongoClient.DropDatabaseAsync(databaseName);
        }
    }

    [Fact, Trait("Category", "M4PlayerAIProfilePostgreSqlIntegration")]
    public async Task PlayerAIProfile_ConcurrentDuplicate_IsAppliedExactlyOnce()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedRewardMatchAsync();
        var aggregation = CreateProfileAggregation(seed.MatchId, seed.HostId, Now.UtcDateTime);
        await using var firstDb = scope.CreateDbContext();
        await using var secondDb = scope.CreateDbContext();
        var first = new PlayerAIProfileUpdater(firstDb, new StaticProfileAggregator(aggregation),
            CreateProfilePolicy(), new FixedTimeProvider(Now));
        var second = new PlayerAIProfileUpdater(secondDb, new StaticProfileAggregator(aggregation),
            CreateProfilePolicy(), new FixedTimeProvider(Now));

        var results = await Task.WhenAll(
            first.ProcessAsync(seed.MatchId, seed.HostId),
            second.ProcessAsync(seed.MatchId, seed.HostId));

        Assert.All(results, item => Assert.True(item.IsSuccess));
        Assert.Single(results, item => item.Data!.IsDuplicate);
        await using var verify = scope.CreateDbContext();
        Assert.Equal(2, await verify.MatchScores.CountAsync(item => item.UserId == seed.HostId));
        Assert.Equal(1, (await verify.PlayerAIProfiles.SingleAsync(item => item.UserId == seed.HostId)).ProfileRevision);
    }

    [Fact, Trait("Category", "M4PlayerAIProfilePostgreSqlIntegration")]
    public async Task PlayerAIProfile_SourceChange_RollsBackProfileAndScores()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedRewardMatchAsync();
        await using var db = scope.CreateDbContext();
        var initial = CreateProfileAggregation(seed.MatchId, seed.HostId, Now.UtcDateTime);
        var changed = initial with { SourceFingerprint = new string('D', 64) };
        var updater = new PlayerAIProfileUpdater(db,
            new SequencedProfileAggregator(initial, changed), CreateProfilePolicy(),
            new FixedTimeProvider(Now));

        var result = await updater.ProcessAsync(seed.MatchId, seed.HostId);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCodes.AIProfileSourceChanged, result.ErrorCode);
        db.ChangeTracker.Clear();
        Assert.Empty(await db.PlayerAIProfiles.ToArrayAsync());
        Assert.Empty(await db.MatchScores.ToArrayAsync());
    }

    [Fact, Trait("Category", "M4TeamProfilePostgreSqlIntegration")]
    public async Task TeamProfile_MigrationAndPersistence_UseMatchScopedPrimaryKey()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedRewardMatchAsync();
        await using var db = scope.CreateDbContext();
        var service = new TeamProfileService(db,
            new StaticTeamTelemetryRepository(CreateTeamTelemetry(seed.MatchId)),
            CreateTeamProfilePolicy(), new FixedTimeProvider(Now));

        var result = await service.ProcessAsync(seed.MatchId);

        Assert.True(result.IsSuccess);
        db.ChangeTracker.Clear();
        var stored = await db.TeamProfiles.SingleAsync();
        Assert.Equal(seed.MatchId, stored.MatchId);
        Assert.Equal(30m, stored.ObjectiveTimeSeconds);
        Assert.Equal(TeamMetricStatus.Deferred, stored.TeamworkStatus);
        Assert.Null(stored.TeamPerformanceScore);
        Assert.Equal(TeamPerformanceStatus.Incomplete, stored.TeamPerformanceStatus);
    }

    [Fact, Trait("Category", "M4TeamProfilePostgreSqlIntegration")]
    public async Task TeamProfile_ConcurrentProcessing_ConvergesToOneRevision()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedRewardMatchAsync();
        var repository = new StaticTeamTelemetryRepository(CreateTeamTelemetry(seed.MatchId));
        await using var firstDb = scope.CreateDbContext();
        await using var secondDb = scope.CreateDbContext();
        var first = new TeamProfileService(firstDb, repository,
            CreateTeamProfilePolicy(), new FixedTimeProvider(Now));
        var second = new TeamProfileService(secondDb, repository,
            CreateTeamProfilePolicy(), new FixedTimeProvider(Now));

        var results = await Task.WhenAll(
            first.ProcessAsync(seed.MatchId), second.ProcessAsync(seed.MatchId));

        Assert.All(results, item => Assert.True(item.IsSuccess));
        Assert.Single(results, item => item.Data!.IsDuplicate);
        await using var verify = scope.CreateDbContext();
        Assert.Equal(1, await verify.TeamProfiles.CountAsync());
        Assert.Equal(1, (await verify.TeamProfiles.SingleAsync()).ProcessingRevision);
    }

    [Fact, Trait("Category", "M4PurchasePostgreSqlIntegration")]
    public async Task PurchaseAtomicallyDebitsWalletAndPersistsLedgerPurchaseAndInventory()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedPurchaseAsync();
        await using (var setup = scope.CreateDbContext())
        {
            var item = await setup.ShopItems.SingleAsync(
                shopItem => shopItem.ItemId == seed.FirstItemId);
            item.Category = "TEAM_TOOL";
            await setup.SaveChangesAsync();
        }

        var result = await ProcessPurchaseAsync(
            scope, seed.UserId, seed.FirstItemId, "atomic-purchase");

        Assert.True(result.IsSuccess);
        Assert.False(result.Data!.IsReplay);
        await using var verify = scope.CreateDbContext();
        Assert.Equal(400, (await verify.Wallets.AsNoTracking().SingleAsync()).Balance);
        var ledger = await verify.WalletTransactions.AsNoTracking().SingleAsync();
        Assert.Equal(WalletTransactionType.PURCHASE, ledger.Type);
        Assert.Equal(-100, ledger.Amount);
        Assert.Equal(500, ledger.BalanceBefore);
        Assert.Equal(400, ledger.BalanceAfter);
        var purchase = await verify.PurchaseTransactions.AsNoTracking().SingleAsync();
        Assert.Equal(ledger.Id, purchase.WalletTransactionId);
        var inventory = await verify.InventoryItems.AsNoTracking().SingleAsync();
        Assert.Equal(purchase.PurchaseId, inventory.PurchaseId);

        var equip = await EquipLoadoutAsync(
            scope, seed.UserId, "TEAM_TOOL_1", seed.FirstItemId);
        Assert.True(equip.IsSuccess, equip.Message);
        await using var reloaded = scope.CreateDbContext();
        var loadout = await CreateLoadoutService(reloaded).GetCurrentAsync(seed.UserId);
        Assert.Equal(seed.FirstItemId, Assert.Single(loadout.Data!.TeamTools).ItemId);
    }

    [Fact, Trait("Category", "M4PurchasePostgreSqlIntegration")]
    public async Task InventoryGrantDatabaseFailureRollsBackEntirePurchase()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedPurchaseAsync();
        await using (var setup = scope.CreateDbContext())
        {
            await setup.Database.ExecuteSqlRawAsync("""
                CREATE FUNCTION reject_inventory_grant() RETURNS trigger AS $$
                BEGIN
                    RAISE EXCEPTION 'forced inventory grant failure' USING ERRCODE = '23514';
                END;
                $$ LANGUAGE plpgsql;
                CREATE TRIGGER reject_inventory_grant_trigger
                BEFORE INSERT ON "InventoryItems"
                FOR EACH ROW EXECUTE FUNCTION reject_inventory_grant();
                """);
        }

        await Assert.ThrowsAsync<DbUpdateException>(async () =>
        {
            await using var db = scope.CreateDbContext();
            await new PurchaseService(db, new FixedTimeProvider(Now)).PurchaseAsync(
                seed.UserId,
                new PurchaseRequest
                {
                    ItemId = seed.FirstItemId,
                    IdempotencyKey = "forced-rollback"
                });
        });

        await using var verify = scope.CreateDbContext();
        Assert.Equal(500, (await verify.Wallets.AsNoTracking().SingleAsync()).Balance);
        Assert.Empty(await verify.WalletTransactions.AsNoTracking().ToListAsync());
        Assert.Empty(await verify.PurchaseTransactions.AsNoTracking().ToListAsync());
        Assert.Empty(await verify.InventoryItems.AsNoTracking().ToListAsync());
    }

    [Fact, Trait("Category", "M4PurchasePostgreSqlIntegration")]
    public async Task ConcurrentIdenticalIdempotencyRequestsDebitOnceAndReplayOnce()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedPurchaseAsync();

        var results = await Task.WhenAll(
            ProcessPurchaseAsync(scope, seed.UserId, seed.FirstItemId, "same-key"),
            ProcessPurchaseAsync(scope, seed.UserId, seed.FirstItemId, "same-key"));

        Assert.All(results, result => Assert.True(result.IsSuccess));
        Assert.Single(results, result => !result.Data!.IsReplay);
        Assert.Single(results, result => result.Data!.IsReplay);
        await using var verify = scope.CreateDbContext();
        Assert.Equal(400, (await verify.Wallets.AsNoTracking().SingleAsync()).Balance);
        Assert.Equal(1, await verify.WalletTransactions.CountAsync());
        Assert.Equal(1, await verify.PurchaseTransactions.CountAsync());
        Assert.Equal(1, await verify.InventoryItems.CountAsync());
    }

    [Fact, Trait("Category", "M4PurchasePostgreSqlIntegration")]
    public async Task ConcurrentDifferentKeysForSameItemGrantAndDebitOnce()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedPurchaseAsync();

        var results = await Task.WhenAll(
            ProcessPurchaseAsync(scope, seed.UserId, seed.FirstItemId, "same-item-a"),
            ProcessPurchaseAsync(scope, seed.UserId, seed.FirstItemId, "same-item-b"));

        Assert.Single(results, result => result.IsSuccess);
        var rejected = Assert.Single(results, result => !result.IsSuccess);
        Assert.Equal(ErrorCodes.ShopItemAlreadyOwned, rejected.ErrorCode);
        await using var verify = scope.CreateDbContext();
        Assert.Equal(400, (await verify.Wallets.AsNoTracking().SingleAsync()).Balance);
        Assert.Equal(1, await verify.PurchaseTransactions.CountAsync());
        Assert.Equal(1, await verify.InventoryItems.CountAsync());
    }

    [Fact, Trait("Category", "M4PurchasePostgreSqlIntegration")]
    public async Task ConcurrentDifferentItemsOnSameWalletDoNotLoseDebits()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedPurchaseAsync();

        var results = await Task.WhenAll(
            ProcessPurchaseAsync(scope, seed.UserId, seed.FirstItemId, "different-item-a"),
            ProcessPurchaseAsync(scope, seed.UserId, seed.SecondItemId, "different-item-b"));

        Assert.All(results, result => Assert.True(result.IsSuccess));
        await using var verify = scope.CreateDbContext();
        Assert.Equal(250, (await verify.Wallets.AsNoTracking().SingleAsync()).Balance);
        Assert.Equal(2, await verify.PurchaseTransactions.CountAsync());
        Assert.Equal(2, await verify.InventoryItems.CountAsync());
    }

    [Fact, Trait("Category", "M4PurchasePostgreSqlIntegration")]
    public async Task ConcurrentRewardPurchaseAndPaymentTopUpReconcileSameWallet()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var rewardSeed = await scope.SeedRewardMatchAsync();
        var itemId = await scope.SeedShopItemAsync(30);
        int initialHostBalance;
        await using (var initial = scope.CreateDbContext())
            initialHostBalance = await initial.Wallets.AsNoTracking()
                .Where(wallet => wallet.UserId == rewardSeed.HostId)
                .Select(wallet => wallet.Balance)
                .SingleAsync();

        var rewardTask = ProcessRewardAsync(scope, rewardSeed.MatchId);
        var purchaseTask = ProcessPurchaseAsync(
            scope, rewardSeed.HostId, itemId, "reward-purchase-race");
        await Task.WhenAll(rewardTask, purchaseTask);

        var rewardResult = await rewardTask;
        var purchaseResult = await purchaseTask;

        Assert.True(rewardResult.IsSuccess);
        Assert.True(purchaseResult.IsSuccess);
        await using var verify = scope.CreateDbContext();
        var hostWallet = await verify.Wallets.AsNoTracking().SingleAsync(
            wallet => wallet.UserId == rewardSeed.HostId);
        Assert.Equal(95, hostWallet.Balance);
        Assert.Equal(1, await verify.PurchaseTransactions.CountAsync());
        Assert.Equal(1, await verify.InventoryItems.CountAsync());
        Assert.Equal(3, await verify.WalletTransactions.CountAsync());

        var paymentOrderId = Guid.NewGuid();
        await using (var setup = scope.CreateDbContext())
        {
            setup.PaymentOrders.Add(new PaymentOrder
            {
                PaymentOrderId = paymentOrderId,
                UserId = rewardSeed.HostId,
                Provider = "PAYOS",
                ProviderOrderId = $"topup-{paymentOrderId:N}",
                Purpose = "AUTOMATED_TEST_ONLY",
                ProductReference = "TEST_TOPUP",
                FulfillmentKind = PaymentFulfillmentKind.WALLET_CREDIT,
                WalletCreditAmount = 150,
                Amount = 125_000,
                Currency = "VND",
                Status = PaymentOrderStatus.PAID,
                IdempotencyKey = $"topup-key-{paymentOrderId:N}",
                RequestFingerprint = new string('A', 64),
                ProviderTransactionId = $"topup-payment-{paymentOrderId:N}",
                CreatedAtUtc = Now.UtcDateTime,
                UpdatedAtUtc = Now.UtcDateTime,
                PaidAtUtc = Now.UtcDateTime
            });
            await setup.SaveChangesAsync();
        }

        await using (var fulfillmentDb = scope.CreateDbContext())
        {
            var fulfillment = new PaymentFulfillmentService(
                fulfillmentDb,
                Options.Create(new PaymentCatalogSettings()),
                new FixedTimeProvider(Now));
            var topUp = await fulfillment.FulfillAsync(paymentOrderId);
            Assert.True(topUp.IsSuccess, topUp.Message);
        }

        await using var reconciled = scope.CreateDbContext();
        var reconciledWallet = await reconciled.Wallets.AsNoTracking()
            .SingleAsync(wallet => wallet.UserId == rewardSeed.HostId);
        var hostLedger = await reconciled.WalletTransactions.AsNoTracking()
            .Where(item => item.WalletId == reconciledWallet.Id)
            .ToListAsync();
        Assert.Equal(245, reconciledWallet.Balance);
        Assert.Equal(initialHostBalance + hostLedger.Sum(item => item.Amount),
            reconciledWallet.Balance);
        Assert.Equal(3, hostLedger.Count);
        Assert.Equal(150, hostLedger.Single(
            item => item.Type == WalletTransactionType.PAYMENT_FULFILLMENT).Amount);
        Assert.Equal(paymentOrderId,
            (await reconciled.PaymentFulfillments.AsNoTracking().SingleAsync())
                .PaymentOrderId);
    }

    [Fact, Trait("Category", "M4PurchasePostgreSqlIntegration")]
    public async Task PurchaseDatabaseUniqueConstraintsRejectDuplicateOwnershipAndKey()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedPurchaseAsync();
        var first = await ProcessPurchaseAsync(
            scope, seed.UserId, seed.FirstItemId, "database-unique-key");
        Assert.True(first.IsSuccess);

        await using (var inventoryDb = scope.CreateDbContext())
        {
            inventoryDb.InventoryItems.Add(new InventoryItem
            {
                InventoryItemId = Guid.NewGuid(),
                UserId = seed.UserId,
                ShopItemId = seed.FirstItemId,
                Source = InventoryAcquisitionSource.PURCHASE,
                AcquiredAtUtc = Now.UtcDateTime
            });
            var exception = await Assert.ThrowsAsync<DbUpdateException>(
                () => inventoryDb.SaveChangesAsync());
            Assert.Equal(
                PostgresErrorCodes.UniqueViolation,
                Assert.IsType<PostgresException>(exception.InnerException).SqlState);
        }

        await using (var purchaseDb = scope.CreateDbContext())
        {
            var wallet = await purchaseDb.Wallets.SingleAsync();
            var walletTransactionId = Guid.NewGuid();
            var purchaseId = Guid.NewGuid();
            purchaseDb.WalletTransactions.Add(new WalletTransaction
            {
                Id = walletTransactionId,
                WalletId = wallet.Id,
                Type = WalletTransactionType.PURCHASE,
                Amount = 0,
                BalanceBefore = wallet.Balance,
                BalanceAfter = wallet.Balance,
                ReferenceId = purchaseId,
                Description = "duplicate idempotency constraint test",
                CreatedAtUtc = Now.UtcDateTime
            });
            purchaseDb.PurchaseTransactions.Add(new PurchaseTransaction
            {
                PurchaseId = purchaseId,
                UserId = seed.UserId,
                ShopItemId = seed.SecondItemId,
                IdempotencyKey = "database-unique-key",
                PriceAtPurchase = 0,
                WalletTransactionId = walletTransactionId,
                Status = PurchaseTransactionStatus.COMPLETED,
                CreatedAtUtc = Now.UtcDateTime
            });
            var exception = await Assert.ThrowsAsync<DbUpdateException>(
                () => purchaseDb.SaveChangesAsync());
            Assert.Equal(
                PostgresErrorCodes.UniqueViolation,
                Assert.IsType<PostgresException>(exception.InnerException).SqlState);
        }
    }

    [Fact, Trait("Category", "M4ShopPostgreSqlIntegration")]
    public async Task ShopCatalogDatabaseEnforcesItemIdAndNonNegativePrice()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var itemId = Guid.NewGuid();
        await using (var validDb = scope.CreateDbContext())
        {
            validDb.ShopItems.Add(CreateShopItem(itemId, 100));
            await validDb.SaveChangesAsync();
        }

        await using (var duplicateDb = scope.CreateDbContext())
        {
            duplicateDb.ShopItems.Add(CreateShopItem(itemId, 200));
            var exception = await Assert.ThrowsAsync<DbUpdateException>(
                () => duplicateDb.SaveChangesAsync());
            Assert.Equal(
                PostgresErrorCodes.UniqueViolation,
                Assert.IsType<PostgresException>(exception.InnerException).SqlState);
        }

        await using (var invalidPriceDb = scope.CreateDbContext())
        {
            invalidPriceDb.ShopItems.Add(CreateShopItem(Guid.NewGuid(), -1));
            var exception = await Assert.ThrowsAsync<DbUpdateException>(
                () => invalidPriceDb.SaveChangesAsync());
            Assert.Equal(
                PostgresErrorCodes.CheckViolation,
                Assert.IsType<PostgresException>(exception.InnerException).SqlState);
        }
    }

    [Fact, Trait("Category", "M4ProfilePostgreSqlIntegration")]
    public async Task ExistingPlayerProfileMigrationPreservesRowAndAddsSafeDefaults()
    {
        const string rewardMigration = "20260920102130_AddRewardWalletLedgerM4010";
        await using var scope = await PostgresScope.CreateAsync(rewardMigration);
        var userId = Guid.NewGuid();
        var profileId = Guid.NewGuid();
        await using (var beforeMigration = scope.CreateDbContext())
        {
            await beforeMigration.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "Users"
                    ("Id", "Email", "Username", "PasswordHash", "Role", "Status", "CreatedAt", "UpdatedAt")
                VALUES
                    ({userId}, {"existing@echo.invalid"}, {"existing-user"}, {"not-used"}, {"PLAYER"}, {"ACTIVE"}, {Now.UtcDateTime}, {Now.UtcDateTime})
                """);
            await beforeMigration.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "PlayerProfiles"
                    ("Id", "UserId", "DisplayName", "TotalMatches", "TotalWins", "CreatedAt", "UpdatedAt")
                VALUES
                    ({profileId}, {userId}, {"Existing Player"}, {7}, {3}, {Now.UtcDateTime}, {Now.UtcDateTime})
                """);
            await beforeMigration.GetService<IMigrator>().MigrateAsync();
        }

        await using var verify = scope.CreateDbContext();
        var profile = await verify.PlayerProfiles.AsNoTracking().SingleAsync();
        Assert.Equal(profileId, profile.Id);
        Assert.Equal(7, profile.TotalMatches);
        Assert.Equal(3, profile.TotalWins);
        Assert.Equal(0, profile.ExperiencePoints);
        Assert.Equal(1, profile.Level);
    }

    [Fact, Trait("Category", "M4RewardPostgreSqlIntegration")]
    public async Task ConcurrentRewardRequestsCreditEachWalletExactlyOnce()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedRewardMatchAsync();

        var results = await Task.WhenAll(
            ProcessRewardAsync(scope, seed.MatchId),
            ProcessRewardAsync(scope, seed.MatchId));

        Assert.All(results, result => Assert.True(result.IsSuccess));
        Assert.Single(results, result => !result.Data!.IsReplay);
        Assert.Single(results, result => result.Data!.IsReplay);
        await using var verify = scope.CreateDbContext();
        Assert.Equal(2, await verify.MatchRewardGrants.CountAsync());
        Assert.Equal(2, await verify.WalletTransactions.CountAsync());
        Assert.All(await verify.Wallets.AsNoTracking().ToListAsync(), wallet =>
            Assert.Equal(125, wallet.Balance));
        Assert.All(await verify.PlayerProfiles.AsNoTracking().ToListAsync(), profile =>
        {
            Assert.Equal(1, profile.TotalMatches);
            Assert.Equal(1, profile.TotalWins);
            Assert.Equal(10, profile.ExperiencePoints);
            Assert.Equal(2, profile.Level);
        });
        Assert.Equal(
            MatchRewardStatus.Completed,
            (await verify.MatchResults.AsNoTracking().SingleAsync()).RewardStatus);
    }

    [Fact, Trait("Category", "PR4PostgreSqlIntegration")]
    public async Task MissingLegacyDebugMarkerCannotGrantProductionCreditsOrXpOnRetry()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedMatchAsync();
        await using (var db = scope.CreateDbContext())
        {
            foreach (var userId in new[] { seed.HostId, seed.PlayerId })
            {
                db.Wallets.Add(new Wallet { Id = Guid.NewGuid(), UserId = userId, Balance = 100, UpdatedAt = Now.UtcDateTime });
                db.PlayerProfiles.Add(new PlayerProfile
                {
                    Id = Guid.NewGuid(), UserId = userId, DisplayName = "Player", Level = 1,
                    CreatedAt = Now.UtcDateTime, UpdatedAt = Now.UtcDateTime
                });
            }
            await db.SaveChangesAsync();
        }
        var request = CreateRequest(seed);
        request.UsedDebugCheats = null;

        var submission = await SubmitAsync(scope, seed, request);
        Assert.True(submission.IsSuccess, submission.Message);
        Assert.Equal("UNKNOWN_V1", submission.Data!.Eligibility);
        await using (var db = scope.CreateDbContext())
            await new MatchProfilePostProcessingService(db, new FixedTimeProvider(Now)).EnqueueAsync(seed.MatchId);
        var settlement = await ProcessRewardAsync(scope, seed.MatchId);
        Assert.True(settlement.IsSuccess, settlement.Message);
        var replay = await ProcessRewardAsync(scope, seed.MatchId);
        Assert.True(replay.IsSuccess, replay.Message);

        await using var verify = scope.CreateDbContext();
        Assert.Equal("UNKNOWN_V1", (await verify.MatchResults.SingleAsync()).Eligibility);
        Assert.Empty(await verify.MatchProfileProcessingJobs.ToListAsync());
        Assert.Equal(2, await verify.MatchRewardGrants.CountAsync());
        Assert.All(await verify.MatchRewardGrants.ToListAsync(), grant => Assert.Equal(0, grant.CurrencyAmount));
        Assert.All(await verify.WalletTransactions.ToListAsync(), transaction => Assert.Equal(0, transaction.Amount));
        Assert.All(await verify.Wallets.ToListAsync(), wallet => Assert.Equal(100, wallet.Balance));
        Assert.All(await verify.PlayerProfiles.ToListAsync(), profile => Assert.Equal(0, profile.ExperiencePoints));
    }

    [Fact, Trait("Category", "PR4PostgreSqlIntegration")]
    public async Task TestOnlyRewardAtomicCompletion()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedRewardMatchAsync(testOnly: true);

        var result = await ProcessRewardAsync(scope, seed.MatchId);

        Assert.True(result.IsSuccess);
        await using var verify = scope.CreateDbContext();
        Assert.All(await verify.MatchRewardGrants.ToListAsync(), grant => Assert.Equal(0, grant.CurrencyAmount));
        Assert.All(await verify.WalletTransactions.ToListAsync(), ledger => Assert.Equal(0, ledger.Amount));
        Assert.Equal(MatchRewardStatus.Completed, (await verify.MatchResults.SingleAsync()).RewardStatus);
        Assert.All(await verify.Wallets.ToListAsync(), wallet => Assert.Equal(100, wallet.Balance));
    }

    [Fact, Trait("Category", "PR4PostgreSqlIntegration")]
    public async Task TestOnlyConcurrentRewardIsIdempotent()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedRewardMatchAsync(testOnly: true);

        var results = await Task.WhenAll(
            ProcessRewardAsync(scope, seed.MatchId), ProcessRewardAsync(scope, seed.MatchId));

        Assert.All(results, result => Assert.True(result.IsSuccess));
        Assert.Single(results, result => !result.Data!.IsReplay);
        await using var verify = scope.CreateDbContext();
        Assert.Equal(2, await verify.MatchRewardGrants.CountAsync());
        Assert.Equal(2, await verify.WalletTransactions.CountAsync());
    }

    [Fact, Trait("Category", "PR4PostgreSqlIntegration")]
    public async Task TestOnlyRewardFailureRollsBack()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedRewardMatchAsync(testOnly: true);
        await using (var arrange = scope.CreateDbContext())
        {
            var wallet = await arrange.Wallets.SingleAsync(item => item.UserId == seed.HostId);
            arrange.WalletTransactions.Add(new WalletTransaction
            {
                Id = Guid.NewGuid(), WalletId = wallet.Id, Type = WalletTransactionType.MATCH_REWARD,
                Amount = 0, BalanceBefore = 100, BalanceAfter = 100, ReferenceId = seed.MatchId,
                Description = "pre-existing conflict", CreatedAtUtc = Now.UtcDateTime
            });
            await arrange.SaveChangesAsync();
        }

        var result = await ProcessRewardAsync(scope, seed.MatchId);

        Assert.False(result.IsSuccess);
        await using var verify = scope.CreateDbContext();
        Assert.Empty(await verify.MatchRewardGrants.ToListAsync());
        Assert.Equal(MatchRewardStatus.Pending, (await verify.MatchResults.SingleAsync()).RewardStatus);
    }

    [Fact, Trait("Category", "M4RewardPostgreSqlIntegration")]
    public async Task ConcurrentDifferentMatchesDoNotLoseWalletUpdates()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var first = await scope.SeedRewardMatchAsync();
        var second = await scope.SeedAdditionalRewardMatchAsync(first);

        var results = await Task.WhenAll(
            ProcessRewardAsync(scope, first.MatchId),
            ProcessRewardAsync(scope, second.MatchId));

        Assert.All(results, result =>
        {
            Assert.True(result.IsSuccess);
            Assert.False(result.Data!.IsReplay);
        });
        await using var verify = scope.CreateDbContext();
        Assert.Equal(4, await verify.MatchRewardGrants.CountAsync());
        Assert.Equal(4, await verify.WalletTransactions.CountAsync());
        Assert.All(await verify.Wallets.AsNoTracking().ToListAsync(), wallet =>
            Assert.Equal(150, wallet.Balance));
        Assert.All(await verify.PlayerProfiles.AsNoTracking().ToListAsync(), profile =>
        {
            Assert.Equal(2, profile.TotalMatches);
            Assert.Equal(2, profile.TotalWins);
            Assert.Equal(20, profile.ExperiencePoints);
        });
    }

    [Fact, Trait("Category", "M4RewardPostgreSqlIntegration")]
    public async Task LedgerConflictRollsBackGrantBalanceAndRewardStatus()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedRewardMatchAsync();
        await using (var arrange = scope.CreateDbContext())
        {
            var wallet = await arrange.Wallets.SingleAsync(item => item.UserId == seed.HostId);
            arrange.WalletTransactions.Add(new WalletTransaction
            {
                Id = Guid.NewGuid(),
                WalletId = wallet.Id,
                Type = WalletTransactionType.MATCH_REWARD,
                Amount = 0,
                BalanceBefore = wallet.Balance,
                BalanceAfter = wallet.Balance,
                ReferenceId = seed.MatchId,
                Description = "pre-existing conflict",
                CreatedAtUtc = Now.UtcDateTime
            });
            await arrange.SaveChangesAsync();
        }

        var result = await ProcessRewardAsync(scope, seed.MatchId);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCodes.RewardConflict, result.ErrorCode);
        await using var verify = scope.CreateDbContext();
        Assert.Empty(await verify.MatchRewardGrants.AsNoTracking().ToListAsync());
        Assert.Single(await verify.WalletTransactions.AsNoTracking().ToListAsync());
        Assert.All(await verify.Wallets.AsNoTracking().ToListAsync(), wallet =>
            Assert.Equal(100, wallet.Balance));
        Assert.All(await verify.PlayerProfiles.AsNoTracking().ToListAsync(), profile =>
        {
            Assert.Equal(0, profile.TotalMatches);
            Assert.Equal(0, profile.ExperiencePoints);
            Assert.Equal(1, profile.Level);
        });
        Assert.Equal(
            MatchRewardStatus.Pending,
            (await verify.MatchResults.AsNoTracking().SingleAsync()).RewardStatus);
    }

    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task MatchResultPrimaryKeyRejectsSecondRowForSameMatch()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedMatchAsync();
        await using (var firstDb = scope.CreateDbContext())
        {
            var service = new MatchResultService(firstDb, new FixedTimeProvider(Now));
            var first = await service.SubmitAsync(
                seed.HostId, seed.MatchId, CreateRequest(seed), CancellationToken.None);
            Assert.True(first.IsSuccess);
        }

        await using var secondDb = scope.CreateDbContext();
        secondDb.MatchResults.Add(CreateStoredResult(seed));
        var exception = await Assert.ThrowsAsync<DbUpdateException>(
            () => secondDb.SaveChangesAsync());
        var postgres = Assert.IsType<PostgresException>(exception.InnerException);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, postgres.SqlState);
    }

    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task MatchResultPlayerForeignKeyRejectsUnboundUser()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedMatchAsync();
        await using var db = scope.CreateDbContext();
        var result = CreateStoredResult(seed);
        result.Players.Add(new MatchResultPlayer
        {
            MatchId = seed.MatchId,
            UserId = Guid.NewGuid(),
            Survived = true
        });
        db.MatchResults.Add(result);

        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        var postgres = Assert.IsType<PostgresException>(exception.InnerException);
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, postgres.SqlState);
    }

    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task PostgreSqlCheckConstraintsRejectInvalidOutcomeAndGameplayStats()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedMatchAsync();
        await using (var outcomeDb = scope.CreateDbContext())
        {
            var invalidOutcome = CreateStoredResult(seed);
            invalidOutcome.Outcome = (MatchOutcome)999;
            outcomeDb.MatchResults.Add(invalidOutcome);
            var exception = await Assert.ThrowsAsync<DbUpdateException>(
                () => outcomeDb.SaveChangesAsync());
            Assert.Equal(
                PostgresErrorCodes.CheckViolation,
                Assert.IsType<PostgresException>(exception.InnerException).SqlState);
        }

        await using (var statsDb = scope.CreateDbContext())
        {
            var invalidStats = CreateStoredResult(seed);
            invalidStats.Players.Add(new MatchResultPlayer
            {
                MatchId = seed.MatchId,
                UserId = seed.HostId,
                Survived = true,
                DetectionCount = -1
            });
            statsDb.MatchResults.Add(invalidStats);
            var exception = await Assert.ThrowsAsync<DbUpdateException>(
                () => statsDb.SaveChangesAsync());
            Assert.Equal(
                PostgresErrorCodes.CheckViolation,
                Assert.IsType<PostgresException>(exception.InnerException).SqlState);
        }
    }

    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task PostgreSqlTransactionRollbackLeavesMatchUnchanged()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedMatchAsync();
        await using (var db = scope.CreateDbContext())
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            var match = await db.MatchAuthorityBindings.SingleAsync(
                item => item.MatchId == seed.MatchId);
            match.Status = MatchAuthorityStatus.Ended;
            match.EndedAtUtc = Now.UtcDateTime;
            db.MatchResults.Add(CreateStoredResult(seed));
            await db.SaveChangesAsync();
            await transaction.RollbackAsync();
        }

        await using var verify = scope.CreateDbContext();
        Assert.Empty(verify.MatchResults);
        var storedMatch = await verify.MatchAuthorityBindings.AsNoTracking().SingleAsync();
        Assert.Equal(MatchAuthorityStatus.InMatch, storedMatch.Status);
        Assert.Null(storedMatch.EndedAtUtc);
    }

    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task IdenticalConcurrentSubmissionsPersistOnceAndReplayOnce()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedMatchAsync();

        var results = await Task.WhenAll(
            SubmitAsync(scope, seed, CreateRequest(seed)),
            SubmitAsync(scope, seed, CreateRequest(seed)));

        Assert.All(results, result => Assert.True(result.IsSuccess));
        Assert.Single(results, result => !result.Data!.IsReplay);
        Assert.Single(results, result => result.Data!.IsReplay);
        await using var verify = scope.CreateDbContext();
        Assert.Equal(1, await verify.MatchResults.CountAsync());
        Assert.Equal(2, await verify.MatchResultPlayers.CountAsync());
    }

    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task ConflictingConcurrentSubmissionsAcceptOneAndConflictOne()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedMatchAsync();
        var win = CreateRequest(seed);
        var lose = CreateRequest(seed);
        lose.Outcome = MatchOutcome.LOSE;
        lose.ObjectiveCompletion = 0.5m;

        var results = await Task.WhenAll(
            SubmitAsync(scope, seed, win),
            SubmitAsync(scope, seed, lose));

        Assert.Single(results, result => result.IsSuccess);
        var conflict = Assert.Single(results, result => !result.IsSuccess);
        Assert.Equal(ErrorCodes.MatchResultConflict, conflict.ErrorCode);
        await using var verify = scope.CreateDbContext();
        Assert.Equal(1, await verify.MatchResults.CountAsync());
    }

    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task ConcurrentKicksCreateOneAuditAndStillAllowValidResult()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedMatchAsync();
        var adminId = Guid.NewGuid();
        await using (var setup = scope.CreateDbContext())
        {
            setup.Users.Add(new User
            {
                Id = adminId, Username = $"admin-{adminId:N}", Email = $"admin-{adminId:N}@echo.invalid",
                PasswordHash = "unused", Role = UserRole.ADMIN, Status = UserStatus.ACTIVE
            });
            await setup.SaveChangesAsync();
        }

        async Task<ServiceResult<AdminModerationAction>> KickAsync()
        {
            await using var db = scope.CreateDbContext();
            return await new AdminModerationService(db).KickPlayerAsync(
                adminId, seed.MatchId, seed.PlayerId, Guid.NewGuid(), "Admin removed player from match", default);
        }

        var results = await Task.WhenAll(KickAsync(), KickAsync());
        Assert.Single(results, item => item.IsSuccess);
        var result = await SubmitAsync(scope, seed, CreateRequest(seed));
        Assert.True(result.IsSuccess);
        await using var verify = scope.CreateDbContext();
        Assert.Single(await verify.AdminModerationActions.Where(item => item.Action == "KICK_PLAYER").ToArrayAsync());
        Assert.NotNull((await verify.MatchPlayerBindings.SingleAsync(item => item.UserId == seed.PlayerId)).KickedAtUtc);
    }

    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task KickRacingResultNeverReportsSuccessAfterResultCommitted()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedMatchAsync();
        var adminId = Guid.NewGuid();
        await using (var setup = scope.CreateDbContext())
        {
            setup.Users.Add(new User
            {
                Id = adminId, Username = $"admin-{adminId:N}", Email = $"admin-{adminId:N}@echo.invalid",
                PasswordHash = "unused", Role = UserRole.ADMIN, Status = UserStatus.ACTIVE
            });
            await setup.SaveChangesAsync();
        }
        async Task<ServiceResult<AdminModerationAction>> KickAsync()
        {
            await using var db = scope.CreateDbContext();
            return await new AdminModerationService(db).KickPlayerAsync(
                adminId, seed.MatchId, seed.PlayerId, Guid.NewGuid(), "Admin removed player from match", default);
        }

        var kickTask = KickAsync();
        var resultTask = SubmitAsync(scope, seed, CreateRequest(seed));
        await Task.WhenAll(kickTask, resultTask);
        var kick = await kickTask;
        Assert.True((await resultTask).IsSuccess);
        await using var verify = scope.CreateDbContext();
        Assert.Equal(MatchAuthorityStatus.Ended,
            (await verify.MatchAuthorityBindings.SingleAsync(item => item.MatchId == seed.MatchId)).Status);
        Assert.Equal(kick.IsSuccess,
            await verify.AdminModerationActions.AnyAsync(item => item.TargetId == seed.MatchId && item.Action == "KICK_PLAYER"));
    }

    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task KickRacingBindLeavesPlayerRevoked()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedMatchAsync();
        var adminId = Guid.NewGuid();
        await using (var setup = scope.CreateDbContext())
        {
            setup.Users.Add(new User
            {
                Id = adminId, Username = $"admin-{adminId:N}", Email = $"admin-{adminId:N}@echo.invalid",
                PasswordHash = "unused", Role = UserRole.ADMIN, Status = UserStatus.ACTIVE
            });
            await setup.SaveChangesAsync();
        }
        var settings = Options.Create(new MatchAuthoritySettings
        {
            ProofSigningKey = "test-proof-key-that-is-at-least-32-bytes",
            JoinProofLifetimeSeconds = 120
        });
        var time = new FixedTimeProvider(Now);
        string proof;
        await using (var proofDb = scope.CreateDbContext())
        {
            var authority = new MatchAuthorityService(proofDb, new MatchJoinProofService(settings, time), settings, time);
            proof = (await authority.IssueJoinProofAsync(seed.PlayerId, seed.MatchId,
                new IssueJoinProofRequest { FusionSessionName = $"integration-{seed.MatchId:N}", FusionActorNumber = 3 }, default)).Data!.Proof;
        }
        async Task<ServiceResult<AdminModerationAction>> KickAsync()
        {
            await using var db = scope.CreateDbContext();
            return await new AdminModerationService(db).KickPlayerAsync(
                adminId, seed.MatchId, seed.PlayerId, Guid.NewGuid(), "Admin removed player from match", default);
        }
        async Task<ServiceResult<MatchPlayerBindingResponse>> BindAsync()
        {
            await using var db = scope.CreateDbContext();
            var authority = new MatchAuthorityService(db, new MatchJoinProofService(settings, time), settings, time);
            return await authority.BindPlayerAsync(seed.HostId, seed.MatchId,
                new BindMatchPlayerRequest { FusionActorNumber = 3, JoinProof = proof }, default);
        }

        var kickTask = KickAsync();
        var bindTask = BindAsync();
        await Task.WhenAll(kickTask, bindTask);
        Assert.True((await kickTask).IsSuccess);
        await using var verify = scope.CreateDbContext();
        Assert.NotNull((await verify.MatchPlayerBindings.SingleAsync(item => item.UserId == seed.PlayerId)).KickedAtUtc);
        var authorityAfterKick = new MatchAuthorityService(verify, new MatchJoinProofService(settings, time), settings, time);
        Assert.False((await authorityAfterKick.BindPlayerAsync(seed.HostId, seed.MatchId,
            new BindMatchPlayerRequest { FusionActorNumber = 3, JoinProof = proof }, default)).IsSuccess);
    }

    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task ResultCommittedBeforeKickRejectsKickWithoutAudit()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedMatchAsync();
        var adminId = Guid.NewGuid();
        await using (var setup = scope.CreateDbContext())
        {
            setup.Users.Add(new User
            {
                Id = adminId, Username = $"admin-{adminId:N}", Email = $"admin-{adminId:N}@echo.invalid",
                PasswordHash = "unused", Role = UserRole.ADMIN, Status = UserStatus.ACTIVE
            });
            await setup.SaveChangesAsync();
        }
        Assert.True((await SubmitAsync(scope, seed, CreateRequest(seed))).IsSuccess);
        await using var db = scope.CreateDbContext();
        var kick = await new AdminModerationService(db).KickPlayerAsync(
            adminId, seed.MatchId, seed.PlayerId, Guid.NewGuid(), "Late admin kick request", default);
        Assert.False(kick.IsSuccess);
        Assert.False(await db.AdminModerationActions.AnyAsync(item => item.TargetId == seed.MatchId && item.Action == "KICK_PLAYER"));
    }

    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task ControllerSubmissionReturns201AndPersistsInPostgreSql()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedMatchAsync();
        await using var db = scope.CreateDbContext();
        db.Wallets.AddRange(
            new Wallet
            {
                Id = Guid.NewGuid(), UserId = seed.HostId, Balance = 100,
                UpdatedAt = Now.UtcDateTime
            },
            new Wallet
            {
                Id = Guid.NewGuid(), UserId = seed.PlayerId, Balance = 100,
                UpdatedAt = Now.UtcDateTime
            });
        db.PlayerProfiles.AddRange(
            new PlayerProfile
            {
                Id = Guid.NewGuid(),
                UserId = seed.HostId,
                DisplayName = "Host",
                Level = 1,
                CreatedAt = Now.UtcDateTime,
                UpdatedAt = Now.UtcDateTime
            },
            new PlayerProfile
            {
                Id = Guid.NewGuid(),
                UserId = seed.PlayerId,
                DisplayName = "Player",
                Level = 1,
                CreatedAt = Now.UtcDateTime,
                UpdatedAt = Now.UtcDateTime
            });
        await db.SaveChangesAsync();

        var controller = new MatchResultsController(
            new MatchResultService(db, new FixedTimeProvider(Now)),
            new RewardService(
                db,
                new RewardPolicyV1(),
                new ProgressionService(new ProgressionPolicyV1()),
                new FixedTimeProvider(Now)),
            new MatchProfilePostProcessingService(db, new FixedTimeProvider(Now)),
            NullLogger<MatchResultsController>.Instance)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        [new Claim(ClaimTypes.NameIdentifier, seed.HostId.ToString())],
                        "Test"))
                }
            }
        };

        var action = await controller.Submit(
            seed.MatchId, CreateRequest(seed), CancellationToken.None);

        var response = Assert.IsType<ObjectResult>(action);
        Assert.Equal(StatusCodes.Status201Created, response.StatusCode);
        await using var verify = scope.CreateDbContext();
        var stored = await verify.MatchResults.AsNoTracking()
            .Include(item => item.Players)
            .SingleAsync(item => item.MatchId == seed.MatchId);
        Assert.Equal(MatchRewardStatus.Completed, stored.RewardStatus);
        var processing = await verify.MatchProfileProcessingJobs.AsNoTracking()
            .SingleAsync(job => job.MatchId == seed.MatchId);
        Assert.Equal("PENDING", processing.Status);
        Assert.Equal(2, stored.Players.Count);
        Assert.All(await verify.Wallets.AsNoTracking().ToListAsync(), wallet =>
            Assert.Equal(230, wallet.Balance));
        Assert.All(await verify.PlayerProfiles.AsNoTracking().ToListAsync(), profile =>
        {
            Assert.Equal(1, profile.TotalMatches);
            Assert.Equal(1, profile.TotalWins);
            Assert.Equal(225, profile.ExperiencePoints);
            Assert.Equal(1, profile.Level);
        });
        Assert.Equal(MatchAuthorityStatus.Ended,
            (await verify.MatchAuthorityBindings.AsNoTracking().SingleAsync()).Status);
    }

    [Fact, Trait("Category", "M4PaymentOrderPostgreSqlIntegration")]
    public async Task PaymentOrderDatabaseRejectsDuplicateUserIdAndIdempotencyKey()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedPurchaseAsync();
        await using var db = scope.CreateDbContext();
        db.PaymentOrders.AddRange(
            DirectPaymentOrder(seed.UserId, "duplicate-key", "A"),
            DirectPaymentOrder(seed.UserId, "duplicate-key", "B"));

        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact, Trait("Category", "M4PaymentOrderPostgreSqlIntegration")]
    public async Task ConcurrentIdenticalPaymentOrderCreationConvergesToOneOrder()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedPurchaseAsync();

        var results = await Task.WhenAll(
            ProcessPaymentCreateAsync(scope, seed.UserId, "concurrent-identical", "TEST_PRODUCT"),
            ProcessPaymentCreateAsync(scope, seed.UserId, "concurrent-identical", "TEST_PRODUCT"));

        Assert.All(results, result => Assert.True(result.IsSuccess));
        Assert.Single(results, result => result.Data!.IsReplay);
        Assert.Single(results, result => !result.Data!.IsReplay);
        await using var verify = scope.CreateDbContext();
        Assert.Equal(1, await verify.PaymentOrders.CountAsync());
    }

    [Fact, Trait("Category", "M4PaymentOrderPostgreSqlIntegration")]
    public async Task ConcurrentConflictingPaymentOrderCreationAcceptsOneAndConflictsOne()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedPurchaseAsync();

        var results = await Task.WhenAll(
            ProcessPaymentCreateAsync(scope, seed.UserId, "concurrent-conflict", "TEST_PRODUCT"),
            ProcessPaymentCreateAsync(scope, seed.UserId, "concurrent-conflict", "SECOND_TEST_PRODUCT"));

        Assert.Single(results, result => result.IsSuccess);
        Assert.Equal(ErrorCodes.PaymentIdempotencyConflict,
            Assert.Single(results, result => !result.IsSuccess).ErrorCode);
        await using var verify = scope.CreateDbContext();
        Assert.Equal(1, await verify.PaymentOrders.CountAsync());
    }

    [Fact, Trait("Category", "M4PaymentOrderPostgreSqlIntegration")]
    public async Task PaymentOrderDatabaseRejectsInvalidAmountAndStatus()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedPurchaseAsync();
        await using (var amountDb = scope.CreateDbContext())
        {
            var invalidAmount = DirectPaymentOrder(seed.UserId, "invalid-amount", "A");
            invalidAmount.Amount = 0;
            amountDb.PaymentOrders.Add(invalidAmount);
            await Assert.ThrowsAsync<DbUpdateException>(() => amountDb.SaveChangesAsync());
        }

        await using (var statusDb = scope.CreateDbContext())
        {
            var invalidStatus = DirectPaymentOrder(seed.UserId, "invalid-status", "B");
            invalidStatus.Status = (PaymentOrderStatus)999;
            statusDb.PaymentOrders.Add(invalidStatus);
            await Assert.ThrowsAsync<DbUpdateException>(() => statusDb.SaveChangesAsync());
        }
    }

    [Fact, Trait("Category", "M4PaymentOrderPostgreSqlIntegration")]
    public async Task FailedPaymentTransitionRollsBackStatusAndProviderMetadata()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedPurchaseAsync();
        var created = await ProcessPaymentCreateAsync(
            scope, seed.UserId, "transition-rollback", "TEST_PRODUCT");

        await using (var setup = scope.CreateDbContext())
        {
            await setup.Database.ExecuteSqlRawAsync("""
                CREATE FUNCTION reject_pending_payment_order() RETURNS trigger AS $$
                BEGIN
                    IF NEW."Status" = 'PENDING_PAYMENT' THEN
                        RAISE EXCEPTION 'forced payment transition failure' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END;
                $$ LANGUAGE plpgsql;
                CREATE TRIGGER reject_pending_payment_order_trigger
                BEFORE UPDATE ON "PaymentOrders"
                FOR EACH ROW EXECUTE FUNCTION reject_pending_payment_order();
                """);
        }

        await Assert.ThrowsAsync<DbUpdateException>(() => ProcessPaymentTransitionAsync(
            scope,
            created.Data!.PaymentOrderId,
            new PaymentOrderTransition(
                PaymentOrderStatus.PENDING_PAYMENT,
                ProviderOrderId: "must-roll-back")));

        await using var verify = scope.CreateDbContext();
        var stored = await verify.PaymentOrders.AsNoTracking().SingleAsync();
        Assert.Equal(PaymentOrderStatus.CREATED, stored.Status);
        Assert.Null(stored.ProviderOrderId);
        Assert.Null(stored.PaidAtUtc);
    }

    [Fact, Trait("Category", "M4PaymentProcessingPostgreSqlIntegration")]
    public async Task PaymentProviderEventIdentityIsDatabaseUnique()
    {
        await using var scope = await PostgresScope.CreateAsync();
        await using var db = scope.CreateDbContext();
        db.PaymentProviderEvents.AddRange(
            DirectProviderEvent("duplicate-provider-event", "A"),
            DirectProviderEvent("duplicate-provider-event", "B"));

        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact, Trait("Category", "M4PaymentProcessingPostgreSqlIntegration")]
    public async Task ConcurrentCheckoutRetriesUseOneStableProviderOrder()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await SeedCheckoutPaymentAsync(scope);
        var provider = new IdempotentCheckoutProvider();

        var results = await Task.WhenAll(
            ProcessCheckoutAsync(scope, seed, provider),
            ProcessCheckoutAsync(scope, seed, provider));

        Assert.All(results, result => Assert.True(result.IsSuccess));
        Assert.Equal(1, provider.UniqueOrderCount);
        await using var verify = scope.CreateDbContext();
        Assert.Equal(1, await verify.PaymentCheckouts.CountAsync());
        Assert.Equal(PaymentOrderStatus.PENDING_PAYMENT,
            (await verify.PaymentOrders.SingleAsync()).Status);
    }

    [Fact, Trait("Category", "M4PaymentProcessingPostgreSqlIntegration")]
    public async Task ConcurrentIdenticalWebhooksPayAndFulfillExactlyOnce()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await SeedProcessingPaymentAsync(scope, PaymentOrderStatus.PENDING_PAYMENT);
        var paymentEvent = ProcessingEvent("concurrent-webhook", seed.ProviderOrderId);

        var results = await Task.WhenAll(
            ProcessWebhookAsync(scope, seed, paymentEvent),
            ProcessWebhookAsync(scope, seed, paymentEvent));

        Assert.All(results, result => Assert.True(result.IsSuccess));
        await using var verify = scope.CreateDbContext();
        Assert.Equal(1, await verify.PaymentProviderEvents.CountAsync());
        Assert.Equal(1, await verify.PaymentFulfillments.CountAsync());
        Assert.Equal(1, await verify.WalletTransactions.CountAsync());
        Assert.Equal(250, (await verify.Wallets.SingleAsync()).Balance);
        Assert.Equal(PaymentOrderStatus.FULFILLED,
            (await verify.PaymentOrders.SingleAsync()).Status);
    }

    [Fact, Trait("Category", "M4PaymentProcessingPostgreSqlIntegration")]
    public async Task ConcurrentFulfillmentAttemptsGrantWalletExactlyOnce()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await SeedProcessingPaymentAsync(scope, PaymentOrderStatus.PAID);

        var results = await Task.WhenAll(
            ProcessFulfillmentAsync(scope, seed, PaymentCatalogFor(seed)),
            ProcessFulfillmentAsync(scope, seed, PaymentCatalogFor(seed)));

        Assert.All(results, result => Assert.True(result.IsSuccess));
        Assert.Single(results, result => result.Data!.IsReplay);
        await using var verify = scope.CreateDbContext();
        Assert.Equal(1, await verify.PaymentFulfillments.CountAsync());
        Assert.Equal(1, await verify.WalletTransactions.CountAsync());
        Assert.Equal(250, (await verify.Wallets.SingleAsync()).Balance);
    }

    [Fact, Trait("Category", "M4PaymentProcessingPostgreSqlIntegration")]
    public async Task InventoryFulfillmentPersistsGrantAndOrderAtomically()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await SeedProcessingPaymentAsync(
            scope, PaymentOrderStatus.PAID, includeInventoryTarget: true);

        var result = await ProcessFulfillmentAsync(
            scope, seed, PaymentCatalogFor(seed, inventory: true));

        Assert.True(result.IsSuccess);
        await using var verify = scope.CreateDbContext();
        Assert.Equal(1, await verify.InventoryItems.CountAsync());
        Assert.Equal(1, await verify.PaymentFulfillments.CountAsync());
        Assert.Equal(PaymentOrderStatus.FULFILLED,
            (await verify.PaymentOrders.SingleAsync()).Status);
    }

    [Fact, Trait("Category", "M4PaymentProcessingPostgreSqlIntegration")]
    public async Task FulfillmentDatabaseFailureRollsBackWalletGrantAndOrderState()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await SeedProcessingPaymentAsync(scope, PaymentOrderStatus.PAID);
        await using (var setup = scope.CreateDbContext())
        {
            await setup.Database.ExecuteSqlRawAsync("""
                CREATE FUNCTION reject_payment_fulfillment_ledger() RETURNS trigger AS $$
                BEGIN
                    IF NEW."Type" = 'PAYMENT_FULFILLMENT' THEN
                        RAISE EXCEPTION 'forced payment fulfillment failure' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END;
                $$ LANGUAGE plpgsql;
                CREATE TRIGGER reject_payment_fulfillment_ledger_trigger
                BEFORE INSERT ON "WalletTransactions"
                FOR EACH ROW EXECUTE FUNCTION reject_payment_fulfillment_ledger();
                """);
        }

        await Assert.ThrowsAsync<DbUpdateException>(() =>
            ProcessFulfillmentAsync(scope, seed, PaymentCatalogFor(seed)));

        await using var verify = scope.CreateDbContext();
        Assert.Equal(PaymentOrderStatus.PAID,
            (await verify.PaymentOrders.SingleAsync()).Status);
        Assert.Equal(100, (await verify.Wallets.SingleAsync()).Balance);
        Assert.Empty(await verify.WalletTransactions.ToListAsync());
        Assert.Empty(await verify.PaymentFulfillments.ToListAsync());
    }

    [Fact, Trait("Category", "M4LoadoutPostgreSqlIntegration")]
    public async Task LoadoutMigrationAppliesToRealPostgreSql()
    {
        await using var scope = await PostgresScope.CreateAsync();
        await using var db = scope.CreateDbContext();
        var applied = await db.Database.GetAppliedMigrationsAsync();
        Assert.Contains("20260922090000_AddPlayerLoadoutM4052", applied);
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
    }

    [Fact, Trait("Category", "M4LoadoutPostgreSqlIntegration")]
    public async Task LoadoutUniqueUserAndSlotConstraintRejectsDuplicate()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedLoadoutAsync();
        await using var db = scope.CreateDbContext();
        var now = Now.UtcDateTime;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "PlayerLoadoutItems"
                ("UserId", "SlotId", "InventoryItemId", "EquippedAtUtc", "UpdatedAtUtc")
            VALUES ({seed.UserId}, 'CHARACTER', {seed.CharacterOneInventoryId}, {now}, {now})
            """);

        var exception = await Assert.ThrowsAsync<PostgresException>(() =>
            db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "PlayerLoadoutItems"
                    ("UserId", "SlotId", "InventoryItemId", "EquippedAtUtc", "UpdatedAtUtc")
                VALUES ({seed.UserId}, 'CHARACTER', {seed.CharacterTwoInventoryId}, {now}, {now})
                """));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, exception.SqlState);
    }

    [Fact, Trait("Category", "M4LoadoutPostgreSqlIntegration")]
    public async Task CharacterReplacementIsAtomic()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedLoadoutAsync();
        Assert.True((await EquipLoadoutAsync(
            scope, seed.UserId, "CHARACTER", seed.CharacterOneId)).IsSuccess);
        Assert.True((await EquipLoadoutAsync(
            scope, seed.UserId, "CHARACTER", seed.CharacterTwoId)).IsSuccess);

        await using var verify = scope.CreateDbContext();
        var row = Assert.Single(await verify.PlayerLoadoutItems.ToArrayAsync());
        Assert.Equal(seed.CharacterTwoInventoryId, row.InventoryItemId);
    }

    [Fact, Trait("Category", "M4LoadoutPostgreSqlIntegration")]
    public async Task ConcurrentEquipSameSlotLeavesExactlyOneValidItem()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedLoadoutAsync();

        var results = await Task.WhenAll(
            EquipLoadoutAsync(scope, seed.UserId, "CHARACTER", seed.CharacterOneId),
            EquipLoadoutAsync(scope, seed.UserId, "CHARACTER", seed.CharacterTwoId));

        Assert.All(results, result => Assert.True(result.IsSuccess));
        await using var verify = scope.CreateDbContext();
        var row = Assert.Single(await verify.PlayerLoadoutItems.ToArrayAsync());
        Assert.Contains(row.InventoryItemId,
            new[] { seed.CharacterOneInventoryId, seed.CharacterTwoInventoryId });
    }

    [Fact, Trait("Category", "M4LoadoutPostgreSqlIntegration")]
    public async Task InventoryOwnershipForeignKeyRejectsCrossUserLoadout()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedLoadoutAsync();
        await using var db = scope.CreateDbContext();
        var now = Now.UtcDateTime;
        var exception = await Assert.ThrowsAsync<PostgresException>(() =>
            db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "PlayerLoadoutItems"
                    ("UserId", "SlotId", "InventoryItemId", "EquippedAtUtc", "UpdatedAtUtc")
                VALUES ({seed.OtherUserId}, 'CHARACTER', {seed.CharacterOneInventoryId}, {now}, {now})
                """));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, exception.SqlState);
    }

    [Fact, Trait("Category", "M4LoadoutPostgreSqlIntegration")]
    public async Task EquipPersistenceFailureRollsBackEntireChange()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedLoadoutAsync();
        await using (var setup = scope.CreateDbContext())
        {
            await setup.Database.ExecuteSqlRawAsync("""
                CREATE FUNCTION reject_loadout_write() RETURNS trigger AS $$
                BEGIN
                    RAISE EXCEPTION 'forced loadout failure' USING ERRCODE = '23514';
                END;
                $$ LANGUAGE plpgsql;
                CREATE TRIGGER reject_loadout_write_trigger
                BEFORE INSERT OR UPDATE ON "PlayerLoadoutItems"
                FOR EACH ROW EXECUTE FUNCTION reject_loadout_write();
                """);
        }

        var result = await EquipLoadoutAsync(
            scope, seed.UserId, "CHARACTER", seed.CharacterOneId);
        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCodes.LoadoutConflict, result.ErrorCode);
        await using var verify = scope.CreateDbContext();
        Assert.Empty(await verify.PlayerLoadoutItems.ToArrayAsync());
    }

    [Fact, Trait("Category", "M4LoadoutPostgreSqlIntegration")]
    public async Task LoadoutPersistsAfterDbContextReload()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedLoadoutAsync();
        Assert.True((await EquipLoadoutAsync(
            scope, seed.UserId, "TEAM_TOOL_1", seed.TeamToolId)).IsSuccess);

        await using var reloaded = scope.CreateDbContext();
        var result = await CreateLoadoutService(reloaded).GetCurrentAsync(seed.UserId);
        Assert.Equal(seed.TeamToolId, Assert.Single(result.Data!.TeamTools).ItemId);
    }

    [Fact, Trait("Category", "AdminApiPostgreSqlIntegration")]
    public async Task AdminPaymentPaginationUsesDeterministicTieBreak()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await SeedAdminQueryAsync(scope);
        await using var db = scope.CreateDbContext();
        var service = new AdminQueryService(db);
        var first = await service.GetPaymentsAsync(new AdminPaymentsQuery
        {
            Page = 1, PageSize = 1
        });
        var second = await service.GetPaymentsAsync(new AdminPaymentsQuery
        {
            Page = 2, PageSize = 1
        });
        var expected = new[] { seed.PaymentOrderId, seed.SecondPaymentOrderId }
            .OrderByDescending(id => id).ToArray();
        Assert.Equal(expected[0], Assert.Single(first.Data!.Items).PaymentOrderId);
        Assert.Equal(expected[1], Assert.Single(second.Data!.Items).PaymentOrderId);
    }

    [Fact, Trait("Category", "AdminApiPostgreSqlIntegration")]
    public async Task AdminPaymentDetailLoadsAggregateRelationships()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await SeedAdminQueryAsync(scope);
        await using var db = scope.CreateDbContext();
        var detail = await new AdminQueryService(db).GetPaymentAsync(seed.PaymentOrderId);
        Assert.True(detail.IsSuccess);
        Assert.NotNull(detail.Data!.Checkout);
        Assert.Single(detail.Data.ProviderEvents);
        Assert.NotNull(detail.Data.Fulfillment);
        Assert.NotNull(detail.Data.WalletTransaction);
    }

    [Fact, Trait("Category", "AdminApiPostgreSqlIntegration")]
    public async Task AdminFiltersReturnOnlyMatchingRows()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await SeedAdminQueryAsync(scope);
        await using var db = scope.CreateDbContext();
        var service = new AdminQueryService(db);
        var payments = await service.GetPaymentsAsync(new AdminPaymentsQuery
        {
            Status = PaymentOrderStatus.FULFILLED,
            UserId = seed.UserId,
            Username = "admin query user",
            MinAmount = 100,
            MaxAmount = 100,
            FromUtc = Now.UtcDateTime,
            ToUtc = Now.UtcDateTime.AddTicks(10),
            ProductReference = "ADMIN_TEST_PRODUCT",
            PaymentOrderId = seed.PaymentOrderId,
            ProviderTransactionId = $" txn-{seed.PaymentOrderId:N} "
        });
        var mismatchedIds = await service.GetPaymentsAsync(new AdminPaymentsQuery
        {
            PaymentOrderId = seed.SecondPaymentOrderId,
            ProviderTransactionId = $"txn-{seed.PaymentOrderId:N}"
        });
        Assert.Empty(mismatchedIds.Data!.Items);
        var wallets = await service.GetWalletTransactionsAsync(
            new AdminWalletTransactionsQuery
            {
                UserId = seed.UserId,
                Username = "admin-query",
                Direction = AdminWalletAmountDirection.Credit,
                MinBalance = 150,
                MaxBalance = 150,
                Type = WalletTransactionType.PAYMENT_FULFILLMENT,
                Reference = seed.PaymentOrderId
            });
        var purchases = await service.GetPurchasesAsync(new AdminPurchasesQuery
        {
            UserId = seed.UserId,
            ShopItemId = seed.ShopItemId,
            Username = "admin-query",
            MinPrice = 50,
            MaxPrice = 50
        });
        Assert.Equal(seed.PaymentOrderId, Assert.Single(payments.Data!.Items).PaymentOrderId);
        Assert.Equal(seed.PaymentOrderId, Assert.Single(wallets.Data!.Items).Reference);
        Assert.Equal(seed.ShopItemId, Assert.Single(purchases.Data!.Items).ShopItemId);
        var walletId = await db.Wallets.Where(wallet => wallet.UserId == seed.UserId).Select(wallet => wallet.Id).SingleAsync();
        db.WalletTransactions.Add(new WalletTransaction
        {
            Id = Guid.NewGuid(), WalletId = walletId, Type = WalletTransactionType.MATCH_REWARD,
            Amount = 0, BalanceBefore = 150, BalanceAfter = 150, ReferenceId = Guid.NewGuid(),
            Description = "Match reward (TEST_ONLY_ZERO_V1)", CreatedAtUtc = Now.UtcDateTime.AddSeconds(1)
        });
        await db.SaveChangesAsync();
        var unchanged = await service.GetWalletTransactionsAsync(new AdminWalletTransactionsQuery
        {
            Username = "admin query user", Direction = AdminWalletAmountDirection.Unchanged
        });
        Assert.Equal(0, Assert.Single(unchanged.Data!.Items).Amount);
    }

    [Fact, Trait("Category", "AdminApiPostgreSqlIntegration")]
    public async Task AdminQueryIndexMigrationIsApplied()
    {
        await using var scope = await PostgresScope.CreateAsync();
        await using var db = scope.CreateDbContext();
        var applied = await db.Database.GetAppliedMigrationsAsync();
        Assert.Contains("20260922110000_AddAdminQueryIndexes", applied);
        var indexNames = await db.Database.SqlQueryRaw<string>("""
            SELECT indexname AS "Value"
            FROM pg_indexes
            WHERE schemaname = current_schema()
              AND indexname LIKE 'IX_Admin_%'
            """).ToListAsync();

        string[] requiredIndexes =
        [
            "IX_Admin_PaymentOrders_Created",
            "IX_Admin_PaymentOrders_Status_Created",
            "IX_Admin_PaymentOrders_Provider_Created",
            "IX_Admin_PaymentOrders_Product_Created",
            "IX_Admin_WalletTransactions_Created",
            "IX_Admin_WalletTransactions_Wallet_Created",
            "IX_Admin_WalletTransactions_Type_Created",
            "IX_Admin_Purchases_Created",
            "IX_Admin_Purchases_User_Created",
            "IX_Admin_Purchases_Item_Created"
        ];

        foreach (var index in requiredIndexes)
            Assert.Contains(index, indexNames);
    }

    private static async Task<AdminQuerySeed> SeedAdminQueryAsync(PostgresScope scope)
    {
        var userId = Guid.NewGuid();
        var shopItemId = Guid.NewGuid();
        var purchaseId = Guid.NewGuid();
        var purchaseWalletTransactionId = Guid.NewGuid();
        var paymentOrderId = Guid.NewGuid();
        var secondPaymentOrderId = Guid.NewGuid();
        var fulfillmentWalletTransactionId = Guid.NewGuid();
        await using var db = scope.CreateDbContext();
        db.Users.Add(new User
        {
            Id = userId, Email = $"admin-query-{userId:N}@echo.invalid",
            Username = $"admin-query-{userId:N}", PasswordHash = "not-used",
            Role = UserRole.ADMIN, Status = UserStatus.ACTIVE,
            CreatedAt = Now.UtcDateTime, UpdatedAt = Now.UtcDateTime,
            PlayerProfile = new PlayerProfile
            {
                Id = Guid.NewGuid(), DisplayName = "Admin Query User", Level = 1,
                CreatedAt = Now.UtcDateTime, UpdatedAt = Now.UtcDateTime
            },
            Wallet = new Wallet
            {
                Id = Guid.NewGuid(), Balance = 150, UpdatedAt = Now.UtcDateTime,
                Transactions =
                [
                    new WalletTransaction
                    {
                        Id = purchaseWalletTransactionId,
                        Type = WalletTransactionType.PURCHASE,
                        Amount = -50, BalanceBefore = 100, BalanceAfter = 50,
                        ReferenceId = purchaseId, Description = "Admin query purchase",
                        CreatedAtUtc = Now.UtcDateTime
                    },
                    new WalletTransaction
                    {
                        Id = fulfillmentWalletTransactionId,
                        Type = WalletTransactionType.PAYMENT_FULFILLMENT,
                        Amount = 100, BalanceBefore = 50, BalanceAfter = 150,
                        ReferenceId = paymentOrderId, Description = "Admin query fulfillment",
                        CreatedAtUtc = Now.UtcDateTime
                    }
                ]
            },
            PurchaseTransactions =
            [
                new PurchaseTransaction
                {
                    PurchaseId = purchaseId, ShopItemId = shopItemId,
                    IdempotencyKey = "admin-query-purchase", PriceAtPurchase = 50,
                    WalletTransactionId = purchaseWalletTransactionId,
                    Status = PurchaseTransactionStatus.COMPLETED,
                    CreatedAtUtc = Now.UtcDateTime,
                    InventoryItem = new InventoryItem
                    {
                        InventoryItemId = Guid.NewGuid(), UserId = userId,
                        ShopItemId = shopItemId, Source = InventoryAcquisitionSource.PURCHASE,
                        AcquiredAtUtc = Now.UtcDateTime
                    }
                }
            ],
            PaymentOrders =
            [
                new PaymentOrder
                {
                    PaymentOrderId = paymentOrderId, Provider = "PAYOS",
                    ProviderOrderId = $"admin-{paymentOrderId:N}",
                    ProviderTransactionId = $"txn-{paymentOrderId:N}",
                    Purpose = "WALLET_CREDIT", ProductReference = "ADMIN_TEST_PRODUCT",
                    Amount = 100, Currency = "VND", Status = PaymentOrderStatus.FULFILLED,
                    IdempotencyKey = "admin-query-payment-1", RequestFingerprint = new string('D', 64),
                    CreatedAtUtc = Now.UtcDateTime, UpdatedAtUtc = Now.UtcDateTime,
                    PaidAtUtc = Now.UtcDateTime, FulfilledAtUtc = Now.UtcDateTime,
                    FulfillmentReference = $"fulfill-{paymentOrderId:N}",
                    Checkout = new PaymentCheckout
                    {
                        Provider = "PAYOS", ProviderOrderId = $"admin-{paymentOrderId:N}",
                        ProviderPaymentLinkId = $"link-{paymentOrderId:N}",
                        CheckoutUrl = $"https://pay.test/{paymentOrderId:N}",
                        Status = PaymentCheckoutStatus.READY,
                        ReservedAtUtc = Now.UtcDateTime, ReadyAtUtc = Now.UtcDateTime
                    },
                    ProviderEvents =
                    [
                        new PaymentProviderEvent
                        {
                            PaymentProviderEventId = Guid.NewGuid(), Provider = "PAYOS",
                            ProviderEventId = $"event-{paymentOrderId:N}",
                            ProviderOrderId = $"admin-{paymentOrderId:N}", Amount = 100,
                            Currency = "VND", NormalizedStatus = PaymentProviderEventStatus.PAID,
                            SemanticFingerprint = new string('E', 64), VerificationStatus = "VERIFIED",
                            ReceivedAtUtc = Now.UtcDateTime, ProcessedAtUtc = Now.UtcDateTime,
                            ProcessingOutcome = PaymentProviderEventOutcome.FULFILLED
                        }
                    ],
                    Fulfillment = new PaymentFulfillment
                    {
                        FulfillmentReference = $"fulfill-{paymentOrderId:N}",
                        Kind = PaymentFulfillmentKind.WALLET_CREDIT,
                        WalletTransactionId = fulfillmentWalletTransactionId,
                        CompletedAtUtc = Now.UtcDateTime
                    }
                },
                new PaymentOrder
                {
                    PaymentOrderId = secondPaymentOrderId, Provider = "PAYOS",
                    Purpose = "WALLET_CREDIT", ProductReference = "OTHER_PRODUCT",
                    Amount = 200, Currency = "VND", Status = PaymentOrderStatus.CREATED,
                    IdempotencyKey = "admin-query-payment-2", RequestFingerprint = new string('F', 64),
                    CreatedAtUtc = Now.UtcDateTime, UpdatedAtUtc = Now.UtcDateTime
                }
            ]
        });
        db.ShopItems.Add(new ShopItem
        {
            ItemId = shopItemId, ItemName = "Admin Query Character",
            Description = "PostgreSQL admin fixture", Category = "CHARACTER",
            Price = 50, AssetReference = "test://admin-query/character", IsActive = true,
            CreatedAtUtc = Now.UtcDateTime, UpdatedAtUtc = Now.UtcDateTime
        });
        await db.SaveChangesAsync();
        return new AdminQuerySeed(
            userId, paymentOrderId, secondPaymentOrderId, shopItemId);
    }

    private static async Task<ServiceResult<LoadoutItemResponse>> EquipLoadoutAsync(
        PostgresScope scope,
        Guid userId,
        string slotId,
        Guid itemId)
    {
        await using var db = scope.CreateDbContext();
        return await CreateLoadoutService(db).EquipAsync(userId, new EquipLoadoutRequest
        {
            SlotId = slotId,
            ItemId = itemId
        });
    }

    private static LoadoutService CreateLoadoutService(AppDbContext db) => new(
        db,
        new FixedTimeProvider(Now),
        Options.Create(new LoadoutSettings { TeamToolSlotCount = 1 }));

    private static async Task<ServiceResult<MatchResultResponse>> SubmitAsync(
        PostgresScope scope,
        MatchSeed seed,
        SubmitMatchResultRequest request)
    {
        await using var db = scope.CreateDbContext();
        return await new MatchResultService(db, new FixedTimeProvider(Now)).SubmitAsync(
            seed.HostId, seed.MatchId, request, CancellationToken.None);
    }

    private static async Task<ServiceResult<EchoProtocol.Api.DTOs.Rewards.RewardProcessingResponse>>
        ProcessRewardAsync(PostgresScope scope, Guid matchId)
    {
        await using var db = scope.CreateDbContext();
        return await new RewardService(
                db,
                new FixedTestRewardPolicy(),
                new ProgressionService(new FixedTestProgressionPolicy()),
                new FixedTimeProvider(Now))
            .ProcessAsync(matchId, CancellationToken.None);
    }

    private static async Task<ServiceResult<PurchaseResponse>> ProcessPurchaseAsync(
        PostgresScope scope,
        Guid userId,
        Guid itemId,
        string idempotencyKey)
    {
        await using var db = scope.CreateDbContext();
        return await new PurchaseService(db, new FixedTimeProvider(Now)).PurchaseAsync(
            userId,
            new PurchaseRequest
            {
                ItemId = itemId,
                IdempotencyKey = idempotencyKey
            },
            CancellationToken.None);
    }

    private static async Task<ServiceResult<PaymentOrderResponse>> ProcessPaymentCreateAsync(
        PostgresScope scope,
        Guid userId,
        string idempotencyKey,
        string productReference)
    {
        await using var db = scope.CreateDbContext();
        return await CreatePaymentService(db).CreateAsync(
            userId,
            new CreatePaymentOrderRequest
            {
                ProductReference = productReference,
                Provider = "TEST_PROVIDER",
                IdempotencyKey = idempotencyKey
            });
    }

    private static async Task<ServiceResult<PaymentOrderResponse>> ProcessPaymentTransitionAsync(
        PostgresScope scope,
        Guid paymentOrderId,
        PaymentOrderTransition transition)
    {
        await using var db = scope.CreateDbContext();
        return await CreatePaymentService(db).TransitionAsync(paymentOrderId, transition);
    }

    private static PaymentOrderService CreatePaymentService(AppDbContext db) => new(
        db,
        Options.Create(PaymentCatalog()),
        new FixedTimeProvider(Now));

    private static PaymentCatalogSettings PaymentCatalog() => new()
    {
        AllowedProviders = ["TEST_PROVIDER"],
        Products =
        [
            new PaymentProductSettings
            {
                ProductReference = "TEST_PRODUCT", Purpose = "AUTOMATED_TEST_ONLY",
                Amount = 125_000m, Currency = "VND", IsActive = true, ExpiresAfterMinutes = 30,
                FulfillmentKind = "WALLET_CREDIT", WalletCreditAmount = 150
            },
            new PaymentProductSettings
            {
                ProductReference = "SECOND_TEST_PRODUCT", Purpose = "AUTOMATED_TEST_ONLY",
                Amount = 250_000m, Currency = "VND", IsActive = true, ExpiresAfterMinutes = 30,
                FulfillmentKind = "WALLET_CREDIT", WalletCreditAmount = 300
            }
        ]
    };

    private static PaymentOrder DirectPaymentOrder(Guid userId, string key, string discriminator) => new()
    {
        PaymentOrderId = Guid.NewGuid(), UserId = userId, Provider = "TEST_PROVIDER",
        Purpose = "AUTOMATED_TEST_ONLY", ProductReference = "TEST_PRODUCT",
        Amount = 125_000m, Currency = "VND", Status = PaymentOrderStatus.CREATED,
        IdempotencyKey = key, RequestFingerprint = new string(discriminator[0], 64),
        CreatedAtUtc = Now.UtcDateTime, UpdatedAtUtc = Now.UtcDateTime,
        ExpiresAtUtc = Now.AddMinutes(30).UtcDateTime
    };

    private static EchoProtocol.Api.Entities.PaymentProviderEvent DirectProviderEvent(
        string eventId, string discriminator) => new()
    {
        PaymentProviderEventId = Guid.NewGuid(), Provider = "PAYOS",
        ProviderEventId = eventId, ProviderOrderId = "unknown-order", Amount = 125_000,
        Currency = "VND", NormalizedStatus = PaymentProviderEventStatus.PAID,
        SemanticFingerprint = new string(discriminator[0], 64), VerificationStatus = "VERIFIED",
        ReceivedAtUtc = Now.UtcDateTime, ProcessedAtUtc = Now.UtcDateTime,
        ProcessingOutcome = PaymentProviderEventOutcome.UNKNOWN_ORDER
    };

    private static async Task<PaymentProcessingSeed> SeedProcessingPaymentAsync(
        PostgresScope scope,
        PaymentOrderStatus status,
        bool includeInventoryTarget = false)
    {
        var userId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        var itemId = includeInventoryTarget ? Guid.NewGuid() : (Guid?)null;
        await using var db = scope.CreateDbContext();
        db.Users.Add(CreateScenarioUser(userId, "payment-processing"));
        db.Wallets.Add(new Wallet
        {
            Id = Guid.NewGuid(), UserId = userId, Balance = 100, UpdatedAt = Now.UtcDateTime
        });
        if (itemId is not null)
            db.ShopItems.Add(CreateShopItem(itemId.Value, 0));
        db.PaymentOrders.Add(new PaymentOrder
        {
            PaymentOrderId = orderId, UserId = userId, Provider = "PAYOS",
            ProviderOrderId = "processing-501", Purpose = "AUTOMATED_TEST_ONLY",
            ProductReference = includeInventoryTarget ? "TEST_PAYMENT_ITEM" : "TEST_PAYMENT_WALLET",
            Amount = 125_000, Currency = "VND", Status = status,
            IdempotencyKey = $"processing-{orderId:N}", RequestFingerprint = new string('D', 64),
            CreatedAtUtc = Now.AddMinutes(-5).UtcDateTime, UpdatedAtUtc = Now.UtcDateTime,
            ExpiresAtUtc = Now.AddMinutes(30).UtcDateTime,
            ProviderTransactionId = status == PaymentOrderStatus.PAID ? "seed-provider-tx" : null,
            PaidAtUtc = status == PaymentOrderStatus.PAID ? Now.UtcDateTime : null
        });
        db.PaymentCheckouts.Add(new PaymentCheckout
        {
            PaymentOrderId = orderId, Provider = "PAYOS", ProviderOrderId = "processing-501",
            ProviderPaymentLinkId = "processing-link", CheckoutUrl = "https://pay.test/processing-link",
            Status = PaymentCheckoutStatus.READY, ReservedAtUtc = Now.AddMinutes(-5).UtcDateTime,
            ReadyAtUtc = Now.AddMinutes(-4).UtcDateTime
        });
        await db.SaveChangesAsync();
        return new PaymentProcessingSeed(orderId, userId, "processing-501", itemId);
    }

    private static async Task<PaymentProcessingSeed> SeedCheckoutPaymentAsync(PostgresScope scope)
    {
        var userId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        await using var db = scope.CreateDbContext();
        db.Users.Add(CreateScenarioUser(userId, "checkout-processing"));
        db.PaymentOrders.Add(new PaymentOrder
        {
            PaymentOrderId = orderId, UserId = userId, Provider = "PAYOS",
            Purpose = "AUTOMATED_TEST_ONLY", ProductReference = "TEST_PAYMENT_WALLET",
            Amount = 125_000, Currency = "VND", Status = PaymentOrderStatus.CREATED,
            IdempotencyKey = $"checkout-{orderId:N}", RequestFingerprint = new string('F', 64),
            CreatedAtUtc = Now.UtcDateTime, UpdatedAtUtc = Now.UtcDateTime,
            ExpiresAtUtc = Now.AddMinutes(30).UtcDateTime
        });
        await db.SaveChangesAsync();
        return new PaymentProcessingSeed(orderId, userId, string.Empty, null);
    }

    private static PaymentCatalogSettings PaymentCatalogFor(
        PaymentProcessingSeed seed, bool inventory = false) => new()
    {
        AllowedProviders = ["PAYOS"],
        Products =
        [
            new PaymentProductSettings
            {
                ProductReference = inventory ? "TEST_PAYMENT_ITEM" : "TEST_PAYMENT_WALLET",
                Purpose = "AUTOMATED_TEST_ONLY", Amount = 125_000, Currency = "VND",
                IsActive = true, ExpiresAfterMinutes = 30,
                FulfillmentKind = inventory ? "INVENTORY_ITEM" : "WALLET_CREDIT",
                WalletCreditAmount = inventory ? null : 150,
                ShopItemId = inventory ? seed.ShopItemId : null
            }
        ]
    };

    private static NormalizedPaymentProviderEvent ProcessingEvent(
        string eventId, string providerOrderId) => new(
        "PAYOS", eventId, providerOrderId, 125_000, "VND",
        PaymentProviderEventStatus.PAID, Now.UtcDateTime, new string('E', 64));

    private static async Task<ServiceResult<PaymentWebhookResponse>> ProcessWebhookAsync(
        PostgresScope scope,
        PaymentProcessingSeed seed,
        NormalizedPaymentProviderEvent paymentEvent)
    {
        await using var db = scope.CreateDbContext();
        var fulfillment = new PaymentFulfillmentService(
            db, Options.Create(PaymentCatalogFor(seed)), new FixedTimeProvider(Now));
        return await new PaymentWebhookService(db, fulfillment, new FixedTimeProvider(Now))
            .ProcessVerifiedAsync(paymentEvent);
    }

    private static async Task<ServiceResult<PaymentCheckoutResponse>> ProcessCheckoutAsync(
        PostgresScope scope,
        PaymentProcessingSeed seed,
        IPaymentProvider provider)
    {
        await using var db = scope.CreateDbContext();
        return await new PaymentCheckoutService(
            db, new PaymentProviderRegistry([provider]), new FixedTimeProvider(Now))
            .CreateCheckoutAsync(seed.UserId, seed.OrderId);
    }

    private static async Task<ServiceResult<PaymentFulfillmentResponse>> ProcessFulfillmentAsync(
        PostgresScope scope,
        PaymentProcessingSeed seed,
        PaymentCatalogSettings catalog)
    {
        await using var db = scope.CreateDbContext();
        return await new PaymentFulfillmentService(
            db, Options.Create(catalog), new FixedTimeProvider(Now))
            .FulfillAsync(seed.OrderId);
    }

    private static SubmitMatchResultRequest CreateRequest(MatchSeed seed) => new()
    {
        UsedDebugCheats = false,
        Outcome = MatchOutcome.WIN,
        ObjectiveCompletion = 1m,
        Players =
        [
            new SubmitMatchResultPlayerRequest
            {
                UserId = seed.HostId,
                Survived = true,
                DetectionCount = 1,
                ReviveCount = 1,
                ObjectiveContribution = 1
            },
            new SubmitMatchResultPlayerRequest
            {
                UserId = seed.PlayerId,
                Survived = true,
                DetectionCount = 2,
                DownedCount = 1,
                ObjectiveContribution = 1
            }
        ]
    };

    private static MatchResult CreateStoredResult(MatchSeed seed) => new()
    {
        MatchId = seed.MatchId,
        SubmittedByUserId = seed.HostId,
        Outcome = MatchOutcome.WIN,
        StartedAtUtc = Now.AddMinutes(-2).UtcDateTime,
        EndedAtUtc = Now.UtcDateTime,
        DurationSeconds = 120,
        ObjectiveCompletion = 1m,
        PlayerCount = 2,
        PayloadHash = new string('A', 64),
        RewardStatus = MatchRewardStatus.Pending,
        SubmittedAtUtc = Now.UtcDateTime
    };

    private static IPlayerAIProfilePolicy CreateProfilePolicy() =>
        new ConfiguredPlayerAIProfilePolicy(Options.Create(new PlayerAIProfileSettings
        {
            NormalizationConfigVersion = "TEST_NORM_V1",
            ProfileNoiseFilterVersion = "TEST_FILTER_V1",
            AlphaConfigVersion = "TEST_ALPHA_V1",
            SurvivalAlpha = 0.5m,
            NoiseAlpha = 0.5m,
            ProfileNoiseCountMin = 0m,
            ProfileNoiseCountMax = 10m,
            NoisePenaltyTypes = ["SPRINT"]
        }));

    private static ITeamProfilePolicy CreateTeamProfilePolicy() =>
        new ConfiguredTeamProfilePolicy(Options.Create(new TeamProfileSettings
        {
            TeamPerformanceFormulaVersion = "TEST_TEAM_PERFORMANCE_FOUR_COMPONENT_V0",
            PhaseRegistryVersion = "TEST_PHASE_REGISTRY_V1",
            NormalizationConfigVersion = "TEST_OBJECTIVE_NORMALIZATION_V1",
            ObjectiveBearingPhases = ["TEST_OBJECTIVE"],
            ObjectiveTimeMin = 0,
            ObjectiveTimeMax = 60,
            ObjectiveWeight = 0.25m,
            SurvivalWeight = 0.25m,
            TeamworkWeight = 0.25m,
            ResourceWeight = 0.25m
        }));

    private static TelemetryEventDocument[] CreateTeamTelemetry(Guid matchId) =>
    [
        TeamEvent(matchId, "MATCH_STARTED", 1, Now.AddMinutes(-2).UtcDateTime,
            new BsonDocument
            {
                ["context"] = new BsonDocument { ["teamSize"] = 2 },
                ["data"] = new BsonDocument { ["mapId"] = "test" }
            }, "MATCH_READY"),
        TeamEvent(matchId, "PHASE_STARTED", 2, Now.AddSeconds(-60).UtcDateTime,
            new BsonDocument
            {
                ["context"] = new BsonDocument { ["phase"] = "TEST_OBJECTIVE" },
                ["data"] = new BsonDocument()
            }, null),
        TeamEvent(matchId, "PHASE_COMPLETED", 3, Now.AddSeconds(-30).UtcDateTime,
            new BsonDocument
            {
                ["context"] = new BsonDocument { ["phase"] = "TEST_OBJECTIVE" },
                ["data"] = new BsonDocument()
            }, "OBJECTIVE_COMPLETED"),
        TeamEvent(matchId, "MATCH_ENDED", 4, Now.UtcDateTime,
            new BsonDocument
            {
                ["context"] = new BsonDocument { ["phase"] = "MATCH_END" },
                ["data"] = new BsonDocument { ["outcome"] = "SUCCESS", ["durationSeconds"] = 120, ["survivorCount"] = 2 }
            }, "TEAM_ESCAPED")
    ];

    private static TelemetryEventDocument[] CreateIngestedProfileTelemetry(MatchSeed seed)
    {
        var now = Now.UtcDateTime;
        BsonDocument Context(string phase) => new()
        {
            ["eventSequence"] = 1L,
            ["authorityTick"] = 42L,
            ["scenarioConfigVersion"] = "TEST-SCENARIO-1",
            ["policyVersion"] = "TEST-POLICY-1",
            ["configSource"] = "FIXED",
            ["phase"] = phase
        };
        TelemetryEventDocument Event(
            string type, long sequence, DateTime timestamp, Guid? userId, string? reason,
            string phase, BsonDocument data, BsonDocument? extraContext = null)
        {
            var context = Context(phase);
            if (extraContext is not null)
                foreach (var field in extraContext) context[field.Name] = field.Value;
            return new TelemetryEventDocument
            {
                Id = Guid.NewGuid(), MatchId = seed.MatchId, UserId = userId,
                EventType = type, EventSequence = sequence, Ts = timestamp,
                ValueJson = new BsonDocument { ["context"] = context, ["data"] = data },
                ReasonCode = reason, SchemaVersion = "1.1",
                SemanticFingerprint = new string((char)('a' + (int)(sequence % 20)), 64),
                IngestedAt = now
            };
        }

        return
        [
            Event("PHASE_STARTED", 1, now.AddSeconds(-50), null, null, "TEST_OBJECTIVE", new BsonDocument()),
            Event("PHASE_COMPLETED", 2, now.AddSeconds(-20), null, "OBJECTIVE_COMPLETED", "TEST_OBJECTIVE", new BsonDocument()),
            Event("PHASE_STARTED", 3, now.AddSeconds(-18), null, "PREVIOUS_PHASE_COMPLETED", "FINAL_HUNT", new BsonDocument()),
            Event("PLAYER_ESCAPED", 4, now.AddSeconds(-17), seed.HostId, "EXIT_REACHED", "FINAL_HUNT", new BsonDocument()),
            Event("PLAYER_ESCAPED", 5, now.AddSeconds(-16), seed.PlayerId, "EXIT_REACHED", "FINAL_HUNT", new BsonDocument()),
            Event("NOISE_EMITTED", 6, now.AddSeconds(-15), seed.HostId, "PLAYER_SPRINT", "FINAL_HUNT",
                new BsonDocument { ["noiseEventId"] = Guid.NewGuid().ToString("D"), ["noiseType"] = "SPRINT", ["loudness"] = 0.7, ["hearingRadius"] = 12.0 },
                new BsonDocument { ["position"] = new BsonDocument { ["x"] = 1.0, ["y"] = 2.0, ["z"] = 3.0 } }),
            Event("MATCH_ENDED", 7, now, null, "TEAM_ESCAPED", "MATCH_END",
                new BsonDocument { ["outcome"] = "SUCCESS", ["durationSeconds"] = 120, ["survivorCount"] = 2 })
        ];
    }

    private static string RequiredLocalMongoUri()
    {
        var uri = Environment.GetEnvironmentVariable("ECHO_PHASE6R_MONGO_URI");
        if (string.IsNullOrWhiteSpace(uri))
            throw new InvalidOperationException("MongoDB integration tests require ECHO_PHASE6R_MONGO_URI.");
        MongoUrl target;
        try { target = new MongoUrl(uri); }
        catch (Exception exception) when (exception is MongoConfigurationException or FormatException)
        { throw new InvalidOperationException("MongoDB integration connection is invalid."); }
        if (target.Servers.Any(server => server.Host is not ("127.0.0.1" or "localhost" or "::1")) ||
            target.DirectConnection != true)
            throw new InvalidOperationException("Profile integration requires loopback MongoDB with directConnection=true.");
        return uri;
    }

    private static TelemetryEventDocument TeamEvent(
        Guid matchId, string type, long sequence, DateTime timestamp,
        BsonDocument value, string? reason) => new()
    {
        Id = Guid.NewGuid(), MatchId = matchId, EventType = type,
        EventSequence = sequence, Ts = timestamp, ValueJson = value,
        ReasonCode = reason, SchemaVersion = "1.1",
        SemanticFingerprint = new string((char)('0' + sequence), 64),
        IngestedAt = Now.UtcDateTime
    };

    private sealed class StaticTeamTelemetryRepository(
        IReadOnlyList<TelemetryEventDocument> events) : ITelemetryEventRepository
    {
        public Task<IReadOnlyList<TelemetryEventDocument>> LoadAcceptedMatchEventsAsync(
            Guid matchId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<TelemetryEventDocument>>(
                events.Where(item => item.MatchId == matchId).ToArray());
        public Task EnsureIndexesAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<TelemetryWriteResult> AtomicCommitBatchAsync(IReadOnlyCollection<TelemetryEventDocument> documents, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<TelemetryWriteResult> InsertBatchAsync(IReadOnlyCollection<TelemetryEventDocument> documents, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<Guid, TelemetryWriteItemResult>> LoadConflictsAsync(IReadOnlyCollection<TelemetryEventDocument> documents, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<Guid, TelemetryMatchBoundary>> LoadMatchBoundariesAsync(IReadOnlyCollection<Guid> matchIds, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private static MatchTelemetryAggregation CreateProfileAggregation(
        Guid matchId, Guid userId, DateTime endedAt)
    {
        IReadOnlyDictionary<PlayerAIDimension, AggregatedMetric> metrics =
            new Dictionary<PlayerAIDimension, AggregatedMetric>
            {
                [PlayerAIDimension.Survival] = new(PlayerAIDimension.Survival, 100m,
                    MetricAvailability.Available, "test", new string('A', 64)),
                [PlayerAIDimension.Noise] = new(PlayerAIDimension.Noise, 2m,
                    MetricAvailability.Available, "test", new string('B', 64))
            };
        return new(matchId, userId, endedAt, MatchProfileEligibilityStatus.Eligible,
            TelemetryCompleteness.Complete, [], "1.1", new string('C', 64), true, null, metrics);
    }

    private sealed class StaticProfileAggregator(MatchTelemetryAggregation value) : IMatchTelemetryAggregator
    {
        public Task<MatchTelemetryAggregation> AggregateAsync(
            Guid matchId, Guid userId, CancellationToken cancellationToken = default) =>
            Task.FromResult(value);
    }

    private sealed class SequencedProfileAggregator(params MatchTelemetryAggregation[] values) : IMatchTelemetryAggregator
    {
        private int _index;
        public Task<MatchTelemetryAggregation> AggregateAsync(
            Guid matchId, Guid userId, CancellationToken cancellationToken = default)
        {
            var index = Math.Min(Interlocked.Increment(ref _index) - 1, values.Length - 1);
            return Task.FromResult(values[index]);
        }
    }

    private static ShopItem CreateShopItem(Guid itemId, int price) => new()
    {
        ItemId = itemId,
        ItemName = $"Test Item {itemId:N}",
        Description = "PostgreSQL catalog constraint test item",
        Category = "TEST_COSMETIC",
        Price = price,
        AssetReference = $"test://catalog/{itemId:N}",
        IsActive = true,
        CreatedAtUtc = Now.UtcDateTime,
        UpdatedAtUtc = Now.UtcDateTime
    };

    private static ScenarioConfigDefinition CreateScenarioFallback() => new()
    {
        ScenarioConfigId = "TEST_FIXED", ScenarioConfigVersion = "TEST_FIXED_V1",
        SchemaVersion = "1.1", PolicyVersion = ScenarioConfigValidator.SupportedPolicyVersion,
        ConfigSource = ScenarioConfigSource.Fixed, MapId = "test-map", MonsterType = "test-monster",
        ObjectiveSpawnSetId = "test-objectives", SupportItemBudget = 1,
        DetectionFillRate = 1, DetectionDecayRate = 1, ChaseSpeed = 1, SearchDuration = 1,
        RouteModifier = "test-route", EscapeDoorTimerSeconds = 45,
        FallbackConfigId = "TEST_FIXED", FallbackConfigVersion = "TEST_FIXED_V1",
        ContentWhitelistVersion = "TEST_WHITELIST_V1", UnityCompatibilityVersion = "TEST_UNITY_CONTRACT_V1",
        IsActive = true, IsProductionApproved = true, IsFixedFallback = true,
        Provenance = "AUTOMATED_TEST_FIXTURE", CreatedAtUtc = Now.UtcDateTime, UpdatedAtUtc = Now.UtcDateTime
    };

    private static ScenarioService CreateScenarioService(AppDbContext db)
    {
        var clock = new FixedTimeProvider(Now);
        var builder = new AdaptiveInputSnapshotBuilder(db, clock);
        return new ScenarioService(
            db,
            new ScenarioConfigRegistry(db),
            builder,
            clock,
            Options.Create(new AEDPreMatchPolicySettings { Enabled = false }));
    }

    private static async Task<MatchSeed> SeedScenarioDecisionAsync(PostgresScope scope)
    {
        var hostId = Guid.NewGuid();
        var playerId = Guid.NewGuid();
        var matchId = Guid.NewGuid();
        await using var db = scope.CreateDbContext();
        db.Users.AddRange(CreateScenarioUser(hostId, "scenario-host"), CreateScenarioUser(playerId, "scenario-player"));
        db.MatchAuthorityBindings.Add(new MatchAuthorityBinding
        {
            MatchId = matchId, FusionSessionName = $"scenario-{matchId:N}", HostUserId = hostId,
            MaxPlayers = 4, Status = MatchAuthorityStatus.Lobby,
            LeaseExpiresAtUtc = Now.AddMinutes(5).UtcDateTime,
            CreatedAtUtc = Now.UtcDateTime, UpdatedAtUtc = Now.UtcDateTime,
            Players = [CreateScenarioBinding(matchId, hostId, 1), CreateScenarioBinding(matchId, playerId, 2)]
        });
        db.PlayerAIProfiles.AddRange(
            CreateScenarioAIProfile(hostId, 80m), CreateScenarioAIProfile(playerId, 70m));
        db.ScenarioContentDefinitions.AddRange(CreateScenarioContent());
        db.ScenarioConfigs.Add(CreateScenarioFallback());
        await db.SaveChangesAsync();
        return new MatchSeed(matchId, hostId, playerId);
    }

    private static PlayerAIProfile CreateScenarioAIProfile(Guid userId, decimal score) => new()
    {
        UserId = userId, ProfileLineageId = Guid.NewGuid(), ProfileRevision = 1,
        ProfileFormulaVersion = "PROFILE_FORMULA_V1_1", MatchScoreFormulaVersion = "TEST_SCORE_V1",
        NormalizationConfigVersion = "TEST_NORM_V1", ProfileNoiseFilterVersion = "TEST_FILTER_V1",
        AlphaConfigVersion = "TEST_ALPHA_V1", SurvivalScore = score,
        SurvivalStatus = ProfileDimensionStatus.Active, SurvivalSampleCount = 2,
        NoiseScore = score, NoiseStatus = ProfileDimensionStatus.Active, NoiseSampleCount = 2,
        CreatedAtUtc = Now.UtcDateTime, UpdatedAtUtc = Now.UtcDateTime
    };

    private static User CreateScenarioUser(Guid id, string name) => new()
    {
        Id = id, Email = $"{name}-{id:N}@test.local", Username = $"{name}-{id:N}",
        PasswordHash = "hash", Role = UserRole.PLAYER, Status = UserStatus.ACTIVE,
        CreatedAt = Now.UtcDateTime, UpdatedAt = Now.UtcDateTime
    };

    private static MatchPlayerBinding CreateScenarioBinding(Guid matchId, Guid userId, int actor) => new()
    {
            Participated = true,
        Id = Guid.NewGuid(), MatchId = matchId, UserId = userId, FusionActorNumber = actor,
        JoinProofId = Guid.NewGuid(), BoundAtUtc = Now.UtcDateTime, LastSeenAtUtc = Now.UtcDateTime
    };

    private static ScenarioContentDefinition[] CreateScenarioContent() =>
    [
        CreateScenarioContent(ScenarioContentType.Map, "test-map"),
        CreateScenarioContent(ScenarioContentType.Monster, "test-monster"),
        CreateScenarioContent(ScenarioContentType.ObjectiveSpawnSet, "test-objectives"),
        CreateScenarioContent(ScenarioContentType.RouteModifier, "test-route")
    ];

    private static ScenarioContentDefinition CreateScenarioContent(ScenarioContentType type, string id) => new()
    {
        Id = Guid.NewGuid(), ContentType = type, ContentId = id,
        ContentWhitelistVersion = "TEST_WHITELIST_V1", UnityCompatibilityVersion = "TEST_UNITY_CONTRACT_V1",
        IsActive = true, IsProductionApproved = true, Provenance = "AUTOMATED_TEST_FIXTURE",
        CreatedAtUtc = Now.UtcDateTime, UpdatedAtUtc = Now.UtcDateTime
    };

    [Fact, Trait("Category", "PR5PostgreSqlIntegration")]
    public async Task ActivateReplacesCurrentVersionAtomically()
    {
        await using var scope = await PostgresScope.CreateAsync();
        await SeedAdminVersions(scope, true, "OLD", "NEW");
        await using var db = scope.CreateDbContext(); var service = CreateRemoteAdminService(db);
        var result = await service.ActivateVersionAsync(Guid.NewGuid(), "NEW", Change("OLD"), default);
        Assert.True(result.IsSuccess);
        Assert.Equal("NEW", (await db.RemoteFixedBalanceVersions.SingleAsync(x => x.IsActive)).Version);
    }

    [Fact, Trait("Category", "PR5PostgreSqlIntegration")]
    public async Task DeactivateLeavesNoActiveVersion()
    {
        await using var scope = await PostgresScope.CreateAsync(); await SeedAdminVersions(scope, true, "OLD");
        await using var db = scope.CreateDbContext(); var result = await CreateRemoteAdminService(db)
            .DeactivateVersionAsync(Guid.NewGuid(), "OLD", Change("OLD"), default);
        Assert.True(result.IsSuccess); Assert.False(await db.RemoteFixedBalanceVersions.AnyAsync(x => x.IsActive));
    }

    [Fact, Trait("Category", "PR5PostgreSqlIntegration")]
    public async Task RollbackReactivatesOldImmutableVersion()
    {
        await using var scope = await PostgresScope.CreateAsync(); await SeedAdminVersions(scope, true, "OLD", "NEW");
        await using var db = scope.CreateDbContext(); var service = CreateRemoteAdminService(db);
        await service.ActivateVersionAsync(Guid.NewGuid(), "NEW", Change("OLD"), default); db.ChangeTracker.Clear();
        await service.ActivateVersionAsync(Guid.NewGuid(), "OLD", Change("NEW"), default); db.ChangeTracker.Clear();
        var old = await db.RemoteFixedBalanceVersions.SingleAsync(x => x.Version == "OLD");
        Assert.True(old.IsActive); Assert.Equal(RemoteFixedBalanceTests.ValidSnapshot, old.SnapshotJson);
        Assert.Equal(RemoteFixedBalanceContract.ComputeHash(old.SnapshotJson), old.ContentHash);
    }

    [Fact, Trait("Category", "PR5PostgreSqlIntegration")]
    public async Task ConcurrentActivationCannotLeaveTwoActiveVersions()
    {
        await using var scope = await PostgresScope.CreateAsync(); await SeedAdminVersions(scope, false, "A", "B");
        async Task<ServiceResult<RemoteFixedActivationResponse>> Activate(string version)
        { await using var db = scope.CreateDbContext(); return await CreateRemoteAdminService(db).ActivateVersionAsync(Guid.NewGuid(), version, Change(null), default); }
        var results = await Task.WhenAll(Activate("A"), Activate("B"));
        await using var verify = scope.CreateDbContext(); Assert.Single(await verify.RemoteFixedBalanceVersions.Where(x => x.IsActive).ToListAsync());
        Assert.Single(results, x => x.IsSuccess); Assert.Single(results, x => x.ErrorCode == ErrorCodes.Conflict);
    }

    [Fact, Trait("Category", "PR5PostgreSqlIntegration")]
    public async Task StaleActivationExpectationIsRejected()
    {
        await using var scope = await PostgresScope.CreateAsync(); await SeedAdminVersions(scope, true, "OLD", "NEW");
        await using var db = scope.CreateDbContext(); var result = await CreateRemoteAdminService(db)
            .ActivateVersionAsync(Guid.NewGuid(), "NEW", Change("STALE"), default);
        Assert.Equal(ErrorCodes.Conflict, result.ErrorCode); Assert.Equal("OLD", (await db.RemoteFixedBalanceVersions.SingleAsync(x => x.IsActive)).Version);
    }

    [Fact, Trait("Category", "PR5PostgreSqlIntegration")]
    public async Task AdminAuditIsPersistedAtomically()
    {
        await using var scope = await PostgresScope.CreateAsync();
        await using var db = scope.CreateDbContext(); var service = CreateRemoteAdminService(db);
        var result = await service.CreateVersionAsync(Guid.NewGuid(), new() { Version = "CREATE", MapId = "SciFi", Difficulty = "NORMAL", SnapshotJson = RemoteFixedBalanceTests.ValidSnapshot }, default);
        Assert.True(result.IsSuccess); Assert.Equal("CREATE", (await db.RemoteFixedBalanceAuditEntries.SingleAsync()).Action);
    }

    [Fact, Trait("Category", "PR5PostgreSqlIntegration")]
    public async Task AdminAuditCannotBeUpdatedOrDeleted()
    {
        await using var scope = await PostgresScope.CreateAsync();
        await using var db = scope.CreateDbContext(); var service = CreateRemoteAdminService(db);
        await service.CreateVersionAsync(Guid.NewGuid(), new() { Version = "CREATE", MapId = "SciFi", Difficulty = "NORMAL", SnapshotJson = RemoteFixedBalanceTests.ValidSnapshot }, default);
        await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlRawAsync("UPDATE \"RemoteFixedBalanceAuditEntries\" SET \"Reason\" = 'changed'"));
        db.ChangeTracker.Clear();
        await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlRawAsync("DELETE FROM \"RemoteFixedBalanceAuditEntries\""));
    }
    [Fact, Trait("Category", "PR5PostgreSqlIntegration")]
    public async Task AdminModerationActionsCannotBeUpdatedOrDeleted()
    {
        await using var scope = await PostgresScope.CreateAsync();
        await using var db = scope.CreateDbContext();
        var entry = new AdminModerationAction
        {
            Id = Guid.NewGuid(),
            TargetId = Guid.NewGuid(),
            Action = "FLAG_MATCH",
            AdminUserId = Guid.NewGuid(),
            Reason = "Initial review note",
            CreatedAtUtc = DateTime.UtcNow
        };
        db.AdminModerationActions.Add(entry);
        await db.SaveChangesAsync();

        await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlRawAsync("UPDATE \"AdminModerationActions\" SET \"Reason\" = 'tampered'"));
        db.ChangeTracker.Clear();
        await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlRawAsync("DELETE FROM \"AdminModerationActions\""));
    }

    [Fact, Trait("Category", "PR5PostgreSqlIntegration")]
    public async Task PublishingDoesNotAlterOtherScopes()
    {
        await using var scope = await PostgresScope.CreateAsync(); await SeedAdminVersions(scope, true, "OLD", "NEW");
        await using (var seed = scope.CreateDbContext()) { var other = CreateRemoteBalance("OTHER"); other.MapId = "Scene_A"; seed.Add(other); await seed.SaveChangesAsync(); }
        await using var db = scope.CreateDbContext(); await CreateRemoteAdminService(db).ActivateVersionAsync(Guid.NewGuid(), "NEW", Change("OLD"), default);
        Assert.True((await db.RemoteFixedBalanceVersions.SingleAsync(x => x.Version == "OTHER")).IsActive);
    }

    [Fact, Trait("Category", "PR5PostgreSqlIntegration")]
    public async Task ActivationFailureRollsBackAndPreservesPreviousVersion()
    {
        await using var scope = await PostgresScope.CreateAsync(); await SeedAdminVersions(scope, true, "OLD", "NEW");
        await using (var setup = scope.CreateDbContext()) await setup.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION fail_pr5_audit() RETURNS trigger AS $$ BEGIN RAISE EXCEPTION 'test failure'; END; $$ LANGUAGE plpgsql;
            CREATE TRIGGER trg_fail_pr5_audit BEFORE INSERT ON "RemoteFixedBalanceAuditEntries" FOR EACH ROW EXECUTE FUNCTION fail_pr5_audit();
            """);
        await using (var db = scope.CreateDbContext())
            await Assert.ThrowsAsync<DbUpdateException>(() => CreateRemoteAdminService(db).ActivateVersionAsync(Guid.NewGuid(), "NEW", Change("OLD"), default));
        await using var verify = scope.CreateDbContext(); Assert.Equal("OLD", (await verify.RemoteFixedBalanceVersions.SingleAsync(x => x.IsActive)).Version);
    }

    [Fact, Trait("Category", "PR5PostgreSqlIntegration")]
    public async Task StartedMatchKeepsLockedVersionAfterPublish()
    {
        await using var scope = await PostgresScope.CreateAsync(); var seed = await SeedRemoteStartMatchAsync(scope);
        var adaptiveVersion = AdaptiveConfigurationService.VersionPrefix + "PRESERVE";
        var adaptiveJson = JsonSerializer.Serialize(new AdaptiveConfiguration(
            true, 30, 70, 30, 70, 1, 1, true, null, null, null,
            new Dictionary<string, AdaptiveParameter>
            {
                ["ChaseSpeed"] = new(9, [8, 9, 10])
            },
            AdaptiveConfigurationService.DefaultPilot));
        var nextSnapshot = RemoteFixedBalanceTests.ValidSnapshot
            .Replace("\"maxHealth\": 100", "\"maxHealth\": 101");
        await using (var add = scope.CreateDbContext())
        {
            var next = CreateRemoteBalance("RFB-NEXT", nextSnapshot);
            next.IsActive = false;
            add.Add(next);
            add.AdaptiveConfigurationVersions.Add(new AdaptiveConfigurationVersion
            {
                Version = adaptiveVersion,
                Compatibility = MatchAuthoritySettings.CurrentGameVersion,
                Revision = 1,
                ConfigurationJson = adaptiveJson,
                PublishedByUserId = Guid.NewGuid(),
                PublishedAtUtc = Now.UtcDateTime
            });
            add.MatchAuthorityBindings.Add(new MatchAuthorityBinding
            {
                MatchId = Guid.NewGuid(),
                FusionSessionName = $"aed-preserve-{Guid.NewGuid():N}",
                HostUserId = seed.HostId,
                MaxPlayers = 4,
                MapId = "SciFi",
                Difficulty = "NORMAL",
                ResolutionMode = "ADAPTIVE",
                BalanceSource = "LOCAL",
                BalanceProtocolVersion = RemoteFixedBalanceContract.ProtocolVersion,
                AdaptivePolicyConfigVersion = adaptiveVersion,
                MatchDataPolicy = RemoteFixedBalanceContract.Standard,
                Status = MatchAuthorityStatus.Lobby,
                LeaseExpiresAtUtc = Now.AddMinutes(1).UtcDateTime,
                CreatedAtUtc = Now.UtcDateTime,
                UpdatedAtUtc = Now.UtcDateTime
            });
            await add.SaveChangesAsync();
        }
        string persistedAdaptiveSnapshot;
        await using (var read = scope.CreateDbContext())
            persistedAdaptiveSnapshot = await read.AdaptiveConfigurationVersions
                .Where(x => x.Version == adaptiveVersion)
                .Select(x => x.ConfigurationJson)
                .SingleAsync();
        await using (var start = scope.CreateDbContext()) Assert.True((await CreateRemoteMatchService(start).StartV2Async(seed.HostId, seed.MatchId, RemoteStartRequest(), default)).IsSuccess);
        var adminId = Guid.NewGuid();
        const string reason = "Publish verified balance version";
        await using (var publish = scope.CreateDbContext())
        {
            var result = await CreateRemoteAdminService(publish).ActivateVersionAsync(adminId, "RFB-NEXT",
                new ChangeRemoteFixedActivationRequest
                {
                    ExpectedActiveVersion = "RFB-START-1",
                    Reason = reason
                }, default);
            Assert.True(result.IsSuccess, result.Message);
        }

        await using var verify = scope.CreateDbContext();
        var match = await verify.MatchAuthorityBindings.SingleAsync(x => x.MatchId == seed.MatchId);
        Assert.Equal("RFB-START-1", match.BalanceVersion);
        Assert.Equal(RemoteFixedBalanceContract.ComputeHash(RemoteFixedBalanceTests.ValidSnapshot),
            match.BalanceHash);
        var active = await verify.RemoteFixedBalanceVersions.SingleAsync(x => x.IsActive);
        Assert.Equal("RFB-NEXT", active.Version);
        Assert.Equal(RemoteFixedBalanceContract.ComputeHash(nextSnapshot), active.ContentHash);
        var audit = await verify.RemoteFixedBalanceAuditEntries.SingleAsync(x => x.Action == "ACTIVATE");
        Assert.Equal(adminId, audit.AdminUserId);
        Assert.Equal("RFB-START-1", audit.PreviousVersion);
        Assert.Equal("RFB-NEXT", audit.TargetVersion);
        Assert.Equal(reason, audit.Reason);
        Assert.Equal(Now.UtcDateTime, audit.CreatedAtUtc);

        var adaptiveMatch = await verify.MatchAuthorityBindings
            .SingleAsync(x => x.AdaptivePolicyConfigVersion == adaptiveVersion);
        var adaptiveSnapshot = await verify.AdaptiveConfigurationVersions
            .SingleAsync(x => x.Version == adaptiveVersion);
        Assert.Equal(adaptiveVersion, adaptiveMatch.AdaptivePolicyConfigVersion);
        Assert.Equal(persistedAdaptiveSnapshot, adaptiveSnapshot.ConfigurationJson);
        using var snapshotJson = JsonDocument.Parse(adaptiveSnapshot.ConfigurationJson);
        Assert.Equal(9, snapshotJson.RootElement.GetProperty("Parameters")
            .GetProperty("ChaseSpeed").GetProperty("Baseline").GetDouble());
        Assert.Equal([8d, 9d, 10d], snapshotJson.RootElement.GetProperty("Parameters")
            .GetProperty("ChaseSpeed").GetProperty("Tiers").EnumerateArray()
            .Select(value => value.GetDouble()).ToArray());
    }

    [Fact, Trait("Category", "PR5PostgreSqlIntegration")]
    public async Task InactiveVersionCannotBeSelectedByNewMatch()
    {
        await using var scope = await PostgresScope.CreateAsync(); var seed = await SeedRemoteStartMatchAsync(scope);
        await using (var db = scope.CreateDbContext()) { var active = await db.RemoteFixedBalanceVersions.SingleAsync(); active.IsActive = false; await db.SaveChangesAsync(); }
        await using var start = scope.CreateDbContext(); var result = await CreateRemoteMatchService(start).StartV2Async(seed.HostId, seed.MatchId, RemoteStartRequest(), default);
        Assert.False(result.IsSuccess); Assert.Equal(ErrorCodes.BalanceVersionUnavailable, result.ErrorCode);
    }
    [Fact, Trait("Category", "PR5PostgreSqlIntegration")]
    public async Task TrackedOldVersionCanBeReactivatedAfterPublish()
    {
        await using var scope = await PostgresScope.CreateAsync();
        await SeedAdminVersions(scope, true, "OLD", "NEW");

        await using var staleDb = scope.CreateDbContext();

        var old = await staleDb.RemoteFixedBalanceVersions
            .SingleAsync(x => x.Version == "OLD");

        Assert.True(old.IsActive);

        await using (var publishDb = scope.CreateDbContext())
        {
            var published = await CreateRemoteAdminService(publishDb)
                .ActivateVersionAsync(
                    Guid.NewGuid(), "NEW", Change("OLD"), default);

            Assert.True(published.IsSuccess);
        }

        var rollback = await CreateRemoteAdminService(staleDb)
            .ActivateVersionAsync(
                Guid.NewGuid(), "OLD", Change("NEW"), default);

        Assert.True(rollback.IsSuccess);

        await using var verifyDb = scope.CreateDbContext();
        var active = await verifyDb.RemoteFixedBalanceVersions
            .Where(x => x.IsActive)
            .ToListAsync();

        Assert.Equal("OLD", Assert.Single(active).Version);
    }

    private static ChangeRemoteFixedActivationRequest Change(string? expected) => new() { ExpectedActiveVersion = expected ?? "", Reason = "PR5 integration test" };
    private static RemoteFixedBalanceAdminService CreateRemoteAdminService(AppDbContext db) =>
        new(db, new FixedTimeProvider(Now), Options.Create(new MatchAuthoritySettings { EnableRemoteFixed = true }));
    private static async Task SeedAdminVersions(PostgresScope scope, bool firstActive, params string[] versions)
    {
        await using var db = scope.CreateDbContext();
        for (var i = 0; i < versions.Length; i++) { var item = CreateRemoteBalance(versions[i]); item.IsActive = firstActive && i == 0; db.Add(item); }
        await db.SaveChangesAsync();
    }

    private static async Task AssertRemoteVersionUpdateRejected(string column, string value)
    {
        await using var scope = await PostgresScope.CreateAsync();
        await using var db = scope.CreateDbContext();
        db.RemoteFixedBalanceVersions.Add(CreateRemoteBalance("RFB-IMMUTABLE"));
        await db.SaveChangesAsync();
        var update = column switch
        {
            "SnapshotJson" => db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE \"RemoteFixedBalanceVersions\" SET \"SnapshotJson\" = {value} WHERE \"Version\" = {"RFB-IMMUTABLE"}"),
            "ContentHash" => db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE \"RemoteFixedBalanceVersions\" SET \"ContentHash\" = {value} WHERE \"Version\" = {"RFB-IMMUTABLE"}"),
            _ => throw new ArgumentOutOfRangeException(nameof(column))
        };
        await Assert.ThrowsAsync<PostgresException>(() => update);
    }

    private static RemoteFixedBalanceVersion CreateRemoteBalance(string version, string? snapshot = null)
    {
        var json = snapshot ?? RemoteFixedBalanceTests.ValidSnapshot;
        return new RemoteFixedBalanceVersion
        {
            Version = version, MapId = "SciFi", Difficulty = "NORMAL",
            ProtocolVersion = RemoteFixedBalanceContract.ProtocolVersion,
            SnapshotJson = json, ContentHash = RemoteFixedBalanceContract.ComputeHash(json),
            IsActive = true, CreatedAtUtc = Now.UtcDateTime
        };
    }

    private static async Task<MatchSeed> SeedRemoteStartMatchAsync(PostgresScope scope)
    {
        var hostId = Guid.NewGuid();
        var matchId = Guid.NewGuid();
        await using var db = scope.CreateDbContext();
        db.Users.Add(new User
        {
            Id = hostId, Email = $"rfb-{hostId:N}@echo.invalid", Username = $"rfb-{hostId:N}",
            PasswordHash = "unused", Role = UserRole.PLAYER, Status = UserStatus.ACTIVE,
            CreatedAt = Now.UtcDateTime, UpdatedAt = Now.UtcDateTime
        });
        db.RemoteFixedBalanceVersions.Add(CreateRemoteBalance("RFB-START-1"));
        db.MatchAuthorityBindings.Add(new MatchAuthorityBinding
        {
            MatchId = matchId, FusionSessionName = $"rfb-{matchId:N}", HostUserId = hostId,
            MaxPlayers = 4, Status = MatchAuthorityStatus.Lobby,
            LeaseExpiresAtUtc = Now.AddMinutes(1).UtcDateTime,
            CreatedAtUtc = Now.UtcDateTime, UpdatedAtUtc = Now.UtcDateTime,
            Players = [new MatchPlayerBinding
            {
                Id = Guid.NewGuid(), MatchId = matchId, UserId = hostId,
                FusionActorNumber = 1, JoinProofId = Guid.NewGuid(), Participated = false,
                BoundAtUtc = Now.UtcDateTime, LastSeenAtUtc = Now.UtcDateTime
            }]
        });
        await db.SaveChangesAsync();
        return new MatchSeed(matchId, hostId, hostId);
    }

    private static StartMatchV2Request RemoteStartRequest() => new()
    {
        MapId = "SciFi", Difficulty = "NORMAL", ResolutionMode = "FIXED",
        BalanceSource = "REMOTE_FIXED", BalanceProtocolVersion = "RFB-1"
    };

    private static MatchAuthorityService CreateRemoteMatchService(AppDbContext db)
    {
        var time = new FixedTimeProvider(Now);
        var settings = Options.Create(new MatchAuthoritySettings
        {
            ProofSigningKey = "test-proof-key-that-is-at-least-32-bytes",
            EnableRemoteFixed = true
        });
        return new MatchAuthorityService(db, new MatchJoinProofService(settings, time), settings, time);
    }

    private sealed class PostgresScope : IAsyncDisposable
    {
        private const string ConnectionEnvironmentVariable =
            "ECHO_M4_POSTGRES_CONNECTION";
        private readonly string _adminConnectionString;
        private readonly string _schema;
        private readonly DbContextOptions<AppDbContext> _options;

        private PostgresScope(
            string adminConnectionString,
            string schema,
            DbContextOptions<AppDbContext> options)
        {
            _adminConnectionString = adminConnectionString;
            _schema = schema;
            _options = options;
        }

        public static async Task<PostgresScope> CreateAsync(string? targetMigration = null)
        {
            var connectionString = Environment.GetEnvironmentVariable(
                ConnectionEnvironmentVariable);
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                throw new InvalidOperationException(
                    $"PostgreSQL integration tests are NOT RUN. Set {ConnectionEnvironmentVariable} first.");
            }

            var schema = $"m4_{Guid.NewGuid():N}";
            await using (var connection = new NpgsqlConnection(connectionString))
            {
                await connection.OpenAsync();
                await using var command = new NpgsqlCommand(
                    $"CREATE SCHEMA \"{schema}\"", connection);
                await command.ExecuteNonQueryAsync();
            }

            var scopedConnection = new NpgsqlConnectionStringBuilder(connectionString)
            {
                SearchPath = schema,
                Pooling = false
            }.ConnectionString;
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(scopedConnection, postgres =>
                    postgres.MigrationsHistoryTable("__EFMigrationsHistory", schema))
                .Options;
            var scope = new PostgresScope(connectionString, schema, options);
            await using var db = scope.CreateDbContext();
            await db.GetService<IMigrator>().MigrateAsync(targetMigration);
            return scope;
        }

        public AppDbContext CreateDbContext() => new(_options);

        public async Task<MatchSeed> SeedMatchAsync(bool legacyBindings = false, bool testOnly = false,
            string? mapId = null, string? rewardPolicyVersion = null, bool lobby = false, string difficulty = "NORMAL",
            DateTime? startedAtUtc = null, string? matchPurpose = null)
        {
            var hostId = Guid.NewGuid();
            var playerId = Guid.NewGuid();
            var matchId = Guid.NewGuid();
            await using var db = CreateDbContext();
            if (legacyBindings)
            {
                foreach (var user in new[] { CreateUser(hostId, "host"), CreateUser(playerId, "player") })
                    await db.Database.ExecuteSqlInterpolatedAsync($"""
                        INSERT INTO "Users" ("Id", "Email", "Username", "PasswordHash", "Role", "Status", "CreatedAt", "UpdatedAt")
                        VALUES ({user.Id}, {user.Email}, {user.Username}, {user.PasswordHash}, {user.Role.ToString()},
                                {user.Status.ToString()}, {user.CreatedAt}, {user.UpdatedAt})
                        """);
                if (mapId == null)
                    await db.Database.ExecuteSqlInterpolatedAsync($"""
                        INSERT INTO "MatchAuthorityBindings"
                            ("MatchId", "FusionSessionName", "HostUserId", "MaxPlayers", "Status",
                             "LeaseExpiresAtUtc", "CreatedAtUtc", "UpdatedAtUtc", "StartedAtUtc")
                        VALUES ({matchId}, {$"integration-{matchId:N}"}, {hostId}, {4}, {nameof(MatchAuthorityStatus.InMatch)},
                                {DateTime.UtcNow.AddMinutes(10)}, {Now.AddMinutes(-3).UtcDateTime},
                                {Now.AddMinutes(-2).UtcDateTime}, {Now.AddMinutes(-2).UtcDateTime})
                        """);
                else
                    await db.Database.ExecuteSqlInterpolatedAsync($"""
                        INSERT INTO "MatchAuthorityBindings"
                            ("MatchId", "FusionSessionName", "HostUserId", "MaxPlayers", "Status", "LeaseExpiresAtUtc",
                             "CreatedAtUtc", "UpdatedAtUtc", "StartedAtUtc", "MapId", "Difficulty", "MatchDataPolicy", "RewardPolicyVersion")
                        VALUES ({matchId}, {$"integration-{matchId:N}"}, {hostId}, {4}, {nameof(MatchAuthorityStatus.InMatch)},
                                {DateTime.UtcNow.AddMinutes(10)}, {Now.AddMinutes(-3).UtcDateTime}, {Now.AddMinutes(-2).UtcDateTime},
                                {Now.AddMinutes(-2).UtcDateTime}, {mapId}, {difficulty},
                                {(testOnly ? RemoteFixedBalanceContract.TestOnly : RemoteFixedBalanceContract.Standard)}, {rewardPolicyVersion})
                        """);
                foreach (var binding in new[] { CreateBinding(matchId, hostId, 1), CreateBinding(matchId, playerId, 2) })
                    await db.Database.ExecuteSqlInterpolatedAsync($"""
                        INSERT INTO "MatchPlayerBindings"
                            ("Id", "MatchId", "UserId", "FusionActorNumber", "JoinProofId", "BoundAtUtc", "LastSeenAtUtc")
                        VALUES ({binding.Id}, {binding.MatchId}, {binding.UserId}, {binding.FusionActorNumber},
                            {binding.JoinProofId}, {binding.BoundAtUtc}, {binding.LastSeenAtUtc})
                        """);
                return new MatchSeed(matchId, hostId, playerId);
            }
            db.Users.AddRange(CreateUser(hostId, "host"), CreateUser(playerId, "player"));
            if (testOnly)
                db.RemoteFixedBalanceVersions.Add(CreateRemoteBalance("TEST-RFB-1"));
            db.MatchAuthorityBindings.Add(new MatchAuthorityBinding
            {
                MatchId = matchId,
                FusionSessionName = $"integration-{matchId:N}",
                HostUserId = hostId,
                MaxPlayers = 4,
                MapId = testOnly ? "SciFi" : mapId,
                Difficulty = testOnly || mapId != null ? difficulty : null,
                ResolutionMode = testOnly ? "FIXED" : null,
                BalanceSource = testOnly ? "REMOTE_FIXED" : null,
                BalanceProtocolVersion = testOnly ? "RFB-1" : null,
                BalanceVersion = testOnly ? "TEST-RFB-1" : null,
                BalanceHash = testOnly
                    ? RemoteFixedBalanceContract.ComputeHash(RemoteFixedBalanceTests.ValidSnapshot)
                    : null,
                MatchDataPolicy = testOnly ? RemoteFixedBalanceContract.TestOnly : RemoteFixedBalanceContract.Standard,
                MatchPurpose = matchPurpose,
                Status = lobby ? MatchAuthorityStatus.Lobby : MatchAuthorityStatus.InMatch,
                LeaseExpiresAtUtc = DateTime.UtcNow.AddMinutes(10),
                CreatedAtUtc = Now.AddMinutes(-3).UtcDateTime,
                UpdatedAtUtc = Now.AddMinutes(-2).UtcDateTime,
                StartedAtUtc = lobby ? null : startedAtUtc ?? Now.AddMinutes(-2).UtcDateTime,
                Players =
                [
                    CreateBinding(matchId, hostId, 1),
                    CreateBinding(matchId, playerId, 2)
                ]
            });
            await db.SaveChangesAsync();
            return new MatchSeed(matchId, hostId, playerId);
        }

        public async Task<MatchSeed> SeedRewardMatchAsync(bool testOnly = false, string? mapId = null,
            bool legacyBindings = false, string difficulty = "NORMAL", string? matchPurpose = null)
        {
            var seed = await SeedMatchAsync(legacyBindings: legacyBindings, testOnly: testOnly, mapId: mapId,
                difficulty: difficulty, matchPurpose: matchPurpose);
            await using var db = CreateDbContext();
            if (legacyBindings)
            {
                // The current match model selects columns that do not exist in the historical schema.
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE "MatchAuthorityBindings"
                    SET "Status" = {nameof(MatchAuthorityStatus.Ended)},
                        "EndedAtUtc" = {Now.UtcDateTime}, "UpdatedAtUtc" = {Now.UtcDateTime}
                    WHERE "MatchId" = {seed.MatchId};
                    """);
            }
            else
            {
                var match = await db.MatchAuthorityBindings.SingleAsync(item => item.MatchId == seed.MatchId);
                match.Status = MatchAuthorityStatus.Ended;
                match.EndedAtUtc = Now.UtcDateTime;
                match.UpdatedAtUtc = Now.UtcDateTime;
            }
            db.Wallets.AddRange(
                new Wallet
                {
                    Id = Guid.NewGuid(),
                    UserId = seed.HostId,
                    Balance = 100,
                    UpdatedAt = Now.UtcDateTime
                },
                new Wallet
                {
                    Id = Guid.NewGuid(),
                    UserId = seed.PlayerId,
                    Balance = 100,
                    UpdatedAt = Now.UtcDateTime
                });
            var result = CreateStoredResult(seed);
            result.Players =
            [
                new MatchResultPlayer
                {
                    MatchId = seed.MatchId,
                    UserId = seed.HostId,
                    Survived = true
                },
                new MatchResultPlayer
                {
                    MatchId = seed.MatchId,
                    UserId = seed.PlayerId,
                    Survived = true
                }
            ];
            if (legacyBindings)
            {
                // This fixture deliberately predates newer result columns. Seed the historical
                // contract directly, then let the test exercise the complete migration chain.
                await db.SaveChangesAsync();
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO "PlayerProfiles" ("Id", "UserId", "DisplayName", "CreatedAt", "UpdatedAt", "LifetimeExperiencePoints")
                    VALUES ({Guid.NewGuid()}, {seed.HostId}, 'Host', {Now.UtcDateTime}, {Now.UtcDateTime}, 0),
                           ({Guid.NewGuid()}, {seed.PlayerId}, 'Player', {Now.UtcDateTime}, {Now.UtcDateTime}, 0);
                    INSERT INTO "MatchResults" ("MatchId", "SubmittedByUserId", "Outcome", "StartedAtUtc", "EndedAtUtc",
                        "DurationSeconds", "ObjectiveCompletion", "PlayerCount", "PayloadHash", "RewardStatus", "SubmittedAtUtc")
                    VALUES ({result.MatchId}, {result.SubmittedByUserId}, 'WIN', {result.StartedAtUtc}, {result.EndedAtUtc},
                        {result.DurationSeconds}, {result.ObjectiveCompletion}, {result.PlayerCount}, {result.PayloadHash}, 'Pending', {result.SubmittedAtUtc});
                    """);
                foreach (var player in result.Players)
                    await db.Database.ExecuteSqlInterpolatedAsync($"""
                        INSERT INTO "MatchResultPlayers" ("MatchId", "UserId", "Survived", "Disconnected", "DetectionCount", "DownedCount", "ReviveCount", "ObjectiveContribution")
                        VALUES ({player.MatchId}, {player.UserId}, {player.Survived}, {player.Disconnected}, 0, 0, 0, 0);
                        """);
            }
            else
            {
                db.PlayerProfiles.AddRange(
                    CreateProfile(seed.HostId, "Host"),
                    CreateProfile(seed.PlayerId, "Player"));
                db.MatchResults.Add(result);
                await db.SaveChangesAsync();
            }
            return seed;
        }

        public async Task<MatchSeed> SeedAdditionalRewardMatchAsync(MatchSeed existingPlayers)
        {
            var seed = new MatchSeed(
                Guid.NewGuid(),
                existingPlayers.HostId,
                existingPlayers.PlayerId);
            await using var db = CreateDbContext();
            db.MatchAuthorityBindings.Add(new MatchAuthorityBinding
            {
                MatchId = seed.MatchId,
                FusionSessionName = $"reward-{seed.MatchId:N}",
                HostUserId = seed.HostId,
                MaxPlayers = 4,
                Status = MatchAuthorityStatus.Ended,
                LeaseExpiresAtUtc = Now.UtcDateTime,
                CreatedAtUtc = Now.AddMinutes(-3).UtcDateTime,
                UpdatedAtUtc = Now.UtcDateTime,
                StartedAtUtc = Now.AddMinutes(-2).UtcDateTime,
                EndedAtUtc = Now.UtcDateTime,
                Players =
                [
                    CreateBinding(seed.MatchId, seed.HostId, 1),
                    CreateBinding(seed.MatchId, seed.PlayerId, 2)
                ],
                Result = new MatchResult
                {
                    MatchId = seed.MatchId,
                    SubmittedByUserId = seed.HostId,
                    Outcome = MatchOutcome.WIN,
                    StartedAtUtc = Now.AddMinutes(-2).UtcDateTime,
                    EndedAtUtc = Now.UtcDateTime,
                    DurationSeconds = 120,
                    ObjectiveCompletion = 1m,
                    PlayerCount = 2,
                    PayloadHash = new string('C', 64),
                    RewardStatus = MatchRewardStatus.Pending,
                    SubmittedAtUtc = Now.UtcDateTime,
                    Players =
                    [
                        new MatchResultPlayer
                        {
                            MatchId = seed.MatchId,
                            UserId = seed.HostId,
                            Survived = true
                        },
                        new MatchResultPlayer
                        {
                            MatchId = seed.MatchId,
                            UserId = seed.PlayerId,
                            Survived = true
                        }
                    ]
                }
            });
            await db.SaveChangesAsync();
            return seed;
        }

        public async Task<PurchaseSeed> SeedPurchaseAsync(int balance = 500)
        {
            var userId = Guid.NewGuid();
            var firstItemId = Guid.NewGuid();
            var secondItemId = Guid.NewGuid();
            await using var db = CreateDbContext();
            db.Users.Add(CreateUser(userId, "buyer"));
            db.PlayerProfiles.Add(CreateProfile(userId, "Buyer"));
            db.Wallets.Add(new Wallet
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                Balance = balance,
                UpdatedAt = Now.UtcDateTime
            });
            db.ShopItems.AddRange(
                CreatePurchaseShopItem(firstItemId, "First Purchase Cosmetic", 100),
                CreatePurchaseShopItem(secondItemId, "Second Purchase Cosmetic", 150));
            await db.SaveChangesAsync();
            return new PurchaseSeed(userId, firstItemId, secondItemId);
        }

        public async Task<Guid> SeedShopItemAsync(int price)
        {
            var itemId = Guid.NewGuid();
            await using var db = CreateDbContext();
            db.ShopItems.Add(CreatePurchaseShopItem(itemId, "Reward Race Cosmetic", price));
            await db.SaveChangesAsync();
            return itemId;
        }

        public async Task<LoadoutSeed> SeedLoadoutAsync()
        {
            var userId = Guid.NewGuid();
            var otherUserId = Guid.NewGuid();
            var characterOne = CreateLoadoutShopItem("Character One", "CHARACTER");
            var characterTwo = CreateLoadoutShopItem("Character Two", "CHARACTER");
            var teamTool = CreateLoadoutShopItem("Team Tool", "TEAM_TOOL");
            var characterOneInventory = CreateLoadoutInventory(userId, characterOne.ItemId);
            var characterTwoInventory = CreateLoadoutInventory(userId, characterTwo.ItemId);
            var teamToolInventory = CreateLoadoutInventory(userId, teamTool.ItemId);

            await using var db = CreateDbContext();
            db.Users.AddRange(
                CreateUser(userId, "loadout-owner"),
                CreateUser(otherUserId, "loadout-other"));
            db.ShopItems.AddRange(characterOne, characterTwo, teamTool);
            db.InventoryItems.AddRange(
                characterOneInventory, characterTwoInventory, teamToolInventory);
            await db.SaveChangesAsync();

            return new LoadoutSeed(
                userId,
                otherUserId,
                characterOne.ItemId,
                characterTwo.ItemId,
                teamTool.ItemId,
                characterOneInventory.InventoryItemId,
                characterTwoInventory.InventoryItemId);
        }

        public async ValueTask DisposeAsync()
        {
            await using var connection = new NpgsqlConnection(_adminConnectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(
                $"DROP SCHEMA IF EXISTS \"{_schema}\" CASCADE", connection);
            await command.ExecuteNonQueryAsync();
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

        private static MatchPlayerBinding CreateBinding(Guid matchId, Guid userId, int actor) => new()
        {
            Participated = true,
            Id = Guid.NewGuid(),
            MatchId = matchId,
            UserId = userId,
            FusionActorNumber = actor,
            JoinProofId = Guid.NewGuid(),
            BoundAtUtc = Now.AddMinutes(-3).UtcDateTime,
            LastSeenAtUtc = Now.AddMinutes(-1).UtcDateTime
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

        private static ShopItem CreatePurchaseShopItem(
            Guid itemId,
            string name,
            int price) => new()
        {
            ItemId = itemId,
            ItemName = name,
            Description = $"{name} description",
            Category = "CHARACTER",
            Price = price,
            AssetReference = $"test://purchase/{itemId:N}",
            IsActive = true,
            CreatedAtUtc = Now.UtcDateTime,
            UpdatedAtUtc = Now.UtcDateTime
        };

        private static ShopItem CreateLoadoutShopItem(string name, string category) => new()
        {
            ItemId = Guid.NewGuid(),
            ItemName = name,
            Description = $"{name} PostgreSQL loadout fixture",
            Category = category,
            Price = 100,
            AssetReference = $"test://loadout/{Guid.NewGuid():N}",
            IsActive = true,
            CreatedAtUtc = Now.UtcDateTime,
            UpdatedAtUtc = Now.UtcDateTime
        };

        private static InventoryItem CreateLoadoutInventory(Guid userId, Guid shopItemId) => new()
        {
            InventoryItemId = Guid.NewGuid(),
            UserId = userId,
            ShopItemId = shopItemId,
            Source = InventoryAcquisitionSource.PURCHASE,
            AcquiredAtUtc = Now.UtcDateTime
        };
    }

    private sealed record MatchSeed(Guid MatchId, Guid HostId, Guid PlayerId);
    private sealed record PurchaseSeed(Guid UserId, Guid FirstItemId, Guid SecondItemId);
    private sealed record LoadoutSeed(
        Guid UserId,
        Guid OtherUserId,
        Guid CharacterOneId,
        Guid CharacterTwoId,
        Guid TeamToolId,
        Guid CharacterOneInventoryId,
        Guid CharacterTwoInventoryId);
    private sealed record AdminQuerySeed(
        Guid UserId,
        Guid PaymentOrderId,
        Guid SecondPaymentOrderId,
        Guid ShopItemId);
    private sealed record PaymentProcessingSeed(
        Guid OrderId,
        Guid UserId,
        string ProviderOrderId,
        Guid? ShopItemId);

    private sealed class IdempotentCheckoutProvider : IPaymentProvider
    {
        private readonly ConcurrentDictionary<long, PaymentProviderCheckoutResult> _orders = new();
        public string ProviderKey => "PAYOS";
        public bool IsConfigured => true;
        public int UniqueOrderCount => _orders.Count;

        public Task<PaymentProviderCheckoutResult> CreateCheckoutAsync(
            PaymentProviderCheckoutRequest request,
            CancellationToken cancellationToken = default) => Task.FromResult(
            _orders.GetOrAdd(request.OrderCode, code => new PaymentProviderCheckoutResult(
                code.ToString(), $"integration-{code}",
                new Uri($"https://pay.test/integration-{code}"), "PENDING",
                request.Amount, "VND")));

        public Task<PaymentProviderCheckoutResult?> QueryPaymentAsync(
            string providerOrderId,
            CancellationToken cancellationToken = default)
        {
            var found = long.TryParse(providerOrderId, out var code) &&
                        _orders.TryGetValue(code, out var result)
                ? result
                : null;
            return Task.FromResult<PaymentProviderCheckoutResult?>(found);
        }

        public PaymentWebhookVerificationResult VerifyAndParseWebhook(JsonElement payload) =>
            throw new NotSupportedException();
    }

    private sealed class FixedTestRewardPolicy : IRewardPolicy
    {
        public string Version => "TEST-POLICY-v1";
        public bool IsConfigured => true;

        public IReadOnlyList<RewardAllocation> Calculate(RewardMatchSnapshot match) =>
            match.Players.Select(item => new RewardAllocation(item.UserId, 25)).ToArray();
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
