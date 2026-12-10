using System.Text.Json;
using EchoProtocol.Api.DTOs.Admin;
using EchoProtocol.Api.Entities;
using EchoProtocol.Api.Enums;
using EchoProtocol.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace EchoProtocol.Api.Tests;

public sealed partial class MatchResultPostgreSqlIntegrationTests
{
    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task EconomyHistoryMigrationCarriesForwardKnownFactsAndAuditsNewChanges()
    {
        const string previousMigration = "20261208091851_AddScheduledMatchMaintenance";
        await using var scope = await PostgresScope.CreateAsync(previousMigration);
        var seed = await scope.SeedRewardMatchAsync();
        var itemId = Guid.NewGuid();
        var oldBatchId = Guid.NewGuid();
        var oldEndId = Guid.NewGuid();
        var oldEnd = Now.AddMinutes(-10);
        await using var db = scope.CreateDbContext();
        db.ShopItems.Add(new ShopItem
        {
            ItemId = itemId, ItemName = "History outfit", Category = "CHARACTER_OUTFIT", IsActive = true,
            RequiredLevel = 1, Price = 100, CreatedAtUtc = Now.AddDays(-1).UtcDateTime, UpdatedAtUtc = Now.UtcDateTime
        });
        db.RewardConfigurations.Add(new RewardConfiguration
        {
            Id = RewardConfiguration.SharedId, PolicyKey = "REWARD_V3",
            UpdatedByUserId = seed.HostId, EffectiveAtUtc = Now.AddHours(-1).UtcDateTime
        });
        await db.SaveChangesAsync();
        db.ShopSaleBatches.Add(new ShopSaleBatch
        {
            Id = oldBatchId, ShopItemId = itemId, Quantity = 2, StartsAtUtc = Now.AddMinutes(-30).UtcDateTime,
            EndsAtUtc = Now.AddHours(2).UtcDateTime, EndedEarlyAtUtc = oldEnd.UtcDateTime, ReturnToRegularSale = true,
            CreatedBy = seed.HostId, CreatedAtUtc = Now.AddHours(-2).UtcDateTime
        });
        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "AdminModerationActions" ("Id", "Action", "AdminUserId", "TargetId", "CreatedAtUtc", "Reason")
            VALUES ({oldEndId}, 'SHOP_SALE_BATCH_END', {seed.PlayerId}, {oldBatchId}, {oldEnd.UtcDateTime}, 'Return to regular sale')
            """);
        await db.GetService<IMigrator>().MigrateAsync();
        db.ChangeTracker.Clear();
        // The historical seed includes a pending result. Complete it so the existing reward migration
        // guard does not treat the match as a V1 result that still needs its reward configuration.
        var seededResult = await db.MatchResults.SingleAsync(result => result.MatchId == seed.MatchId);
        seededResult.RewardStatus = MatchRewardStatus.Completed;
        await db.SaveChangesAsync();
        var service = new EconomyAdminService(db, new FixedTimeProvider(Now.AddTicks(7)));

        async Task<AdminPagedResponse<EconomyHistoryEntry>> Read(string? action = null, int page = 1, int size = 25)
        {
            var result = await service.GetHistoryAsync(new() { Action = action, Page = page, PageSize = size }, default);
            Assert.True(result.IsSuccess, result.Message);
            return Assert.IsType<AdminPagedResponse<EconomyHistoryEntry>>(result.Data);
        }

        var imported = await Read();
        Assert.Equal(3, imported.TotalItems);
        var previous = Assert.Single(imported.Items, entry => entry.Action == "REWARD_SAVE");
        Assert.Equal(seed.HostId, previous.AdminUserId);
        Assert.Null(previous.Before);
        Assert.Equal("REWARD_V3", previous.After!.Value.GetProperty("policyKey").GetString());
        var importedCreate = Assert.Single(imported.Items, entry => entry.Action == "SHOP_SALE_BATCH_NEW");
        Assert.Equal("History outfit", importedCreate.ItemName);
        Assert.Equal(JsonValueKind.Null, importedCreate.After!.Value.GetProperty("returnToRegularSale").ValueKind);
        var importedEnd = Assert.Single(imported.Items, entry => entry.Id == oldEndId);
        Assert.Equal(seed.PlayerId, importedEnd.AdminUserId);
        Assert.Null(importedEnd.Before);
        Assert.Null(importedEnd.Reason);
        Assert.True(importedEnd.After!.Value.GetProperty("returnToRegularSale").GetBoolean());

        var request = new RewardConfiguration
        {
            PolicyKey = "REWARD_V3", EffectiveAtUtc = previous.CreatedAtUtc,
            V3LossCreditsPerMinute = 5, AuditReason = "  Điều chỉnh thưởng thua  "
        };
        var accepted = await service.SaveRewardsAsync(seed.PlayerId, request, default);
        Assert.True(accepted.IsSuccess, accepted.Message);
        Assert.False((await service.SaveRewardsAsync(seed.PlayerId, new RewardConfiguration
        {
            PolicyKey = "REWARD_V3", EffectiveAtUtc = previous.CreatedAtUtc, V3LossCreditsPerMinute = 6
        }, default)).IsSuccess);
        var saved = Assert.Single((await Read("REWARD_SAVE", 1, 1)).Items);
        Assert.Equal(seed.PlayerId, saved.AdminUserId);
        Assert.False(string.IsNullOrWhiteSpace(saved.AdminName));
        Assert.Equal("Điều chỉnh thưởng thua", saved.Reason);
        Assert.Equal(4m, saved.Before!.Value.GetProperty("v3LossCreditsPerMinute").GetDecimal());
        Assert.Equal(5m, saved.After!.Value.GetProperty("v3LossCreditsPerMinute").GetDecimal());
        var original = await Read("REWARD_SAVE", 2, 1);
        Assert.Equal(previous.Id, Assert.Single(original.Items).Id);
        Assert.Equal(2, original.TotalPages);

        var firstVersion = Assert.IsType<RewardConfiguration>(accepted.Data).EffectiveAtUtc;
        await using (var nextRequest = scope.CreateDbContext())
        {
            var persisted = await nextRequest.RewardConfigurations.SingleAsync();
            Assert.Equal(persisted.EffectiveAtUtc, firstVersion);
            var next = new EconomyAdminService(nextRequest, new FixedTimeProvider(Now.AddTicks(7)));
            var resaved = await next.SaveRewardsAsync(seed.PlayerId, new RewardConfiguration
            {
                PolicyKey = "REWARD_V3", EffectiveAtUtc = firstVersion, V3LossCreditsPerMinute = 6
            }, default);
            Assert.True(resaved.IsSuccess, resaved.Message);
            Assert.True(Assert.IsType<RewardConfiguration>(resaved.Data).EffectiveAtUtc > firstVersion);
        }
        var resaveHistory = Assert.Single((await Read("REWARD_SAVE", 1, 1)).Items);
        Assert.Equal(5m, resaveHistory.Before!.Value.GetProperty("v3LossCreditsPerMinute").GetDecimal());
        Assert.Equal(6m, resaveHistory.After!.Value.GetProperty("v3LossCreditsPerMinute").GetDecimal());

        var newBatch = await service.CreateSaleBatchAsync(seed.HostId,
            new(itemId, 10, Now.AddHours(2), Now.AddHours(3), AuditReason: "Mở suất mới"), default);
        Assert.True(newBatch.IsSuccess, newBatch.Message);
        var batch = Assert.IsType<ShopSaleBatch>(newBatch.Data);
        db.ChangeTracker.Clear();
        var endService = new EconomyAdminService(db, new FixedTimeProvider(Now.AddMinutes(1)));
        Assert.True((await endService.EndSaleBatchAsync(seed.PlayerId, batch.Id, new(true, "Dừng sớm"), default)).IsSuccess);
        Assert.False((await endService.EndSaleBatchAsync(seed.HostId, batch.Id, new(false), default)).IsSuccess);
        var end = Assert.Single((await Read("SHOP_SALE_BATCH_END")).Items, entry => entry.TargetId == batch.Id);
        Assert.Equal("Dừng sớm", end.Reason);
        Assert.False(end.Before!.Value.GetProperty("returnToRegularSale").GetBoolean());
        Assert.True(end.After!.Value.GetProperty("returnToRegularSale").GetBoolean());
        Assert.Equal(JsonValueKind.Null, end.Before.Value.GetProperty("endedEarlyAtUtc").ValueKind);
        Assert.Equal(Now.AddMinutes(1).UtcDateTime, end.After.Value.GetProperty("endedEarlyAtUtc").GetDateTime());
        var created = Assert.Single((await Read("SHOP_SALE_BATCH_NEW")).Items, entry => entry.TargetId == batch.Id);
        Assert.Equal("Mở suất mới", created.Reason);
        Assert.False(created.After!.Value.GetProperty("returnToRegularSale").GetBoolean());
        var beforeRollback = await Read();
        Assert.Equal(7, beforeRollback.TotalItems);
        await db.GetService<IMigrator>().MigrateAsync(previousMigration);
        var oldVersionTime = Now.AddMinutes(2).UtcDateTime;
        // Simulate a save by the previous backend, which only persists the active configuration.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "RewardConfigurations"
            SET "V3LossCreditsPerMinute" = 7, "EffectiveAtUtc" = {oldVersionTime}, "UpdatedByUserId" = {seed.HostId}
            WHERE "Id" = {RewardConfiguration.SharedId}
            """);
        await db.GetService<IMigrator>().MigrateAsync();
        var afterRollback = await Read();
        Assert.Equal(8, afterRollback.TotalItems);
        foreach (var entry in beforeRollback.Items)
        {
            var retained = Assert.Single(afterRollback.Items, row => row.Id == entry.Id);
            Assert.Equal(entry.Before?.GetRawText(), retained.Before?.GetRawText());
            Assert.Equal(entry.After?.GetRawText(), retained.After?.GetRawText());
            Assert.Equal(entry.Reason, retained.Reason);
        }
        var legacySave = Assert.Single(afterRollback.Items, row => row.CreatedAtUtc == oldVersionTime);
        Assert.Null(legacySave.Before);
        Assert.Equal(7m, legacySave.After!.Value.GetProperty("v3LossCreditsPerMinute").GetDecimal());
    }

    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task EconomyUnlocksDistinguishFreePriceFromMissingLegacyPrice()
    {
        await using var scope = await PostgresScope.CreateAsync("20261208091851_AddScheduledMatchMaintenance");
        var seed = await scope.SeedRewardMatchAsync();
        await using var db = scope.CreateDbContext();
        var wallet = await db.Wallets.SingleAsync(row => row.UserId == seed.PlayerId);
        var itemId = Guid.NewGuid();
        var now = Now.UtcDateTime;
        db.ShopItems.Add(new ShopItem
        {
            ItemId = itemId, ItemName = "Outfit", Category = "CHARACTER_OUTFIT", RequiredLevel = 2,
            Price = 300, CreatedAtUtc = now, UpdatedAtUtc = now
        });
        db.WalletTransactions.Add(new WalletTransaction
        {
            Id = Guid.NewGuid(), WalletId = wallet.Id, ReferenceId = seed.MatchId, Type = WalletTransactionType.MATCH_REWARD,
            Amount = 20, BalanceBefore = 80, BalanceAfter = 100, CreatedAtUtc = now
        });
        db.MatchRewardGrants.Add(new MatchRewardGrant
        {
            Id = Guid.NewGuid(), MatchId = seed.MatchId, UserId = seed.PlayerId, WalletId = wallet.Id,
            CurrencyAmount = 20, PolicyVersion = "REWARD_V3", ProgressionPolicyVersion = "PROGRESSION_V3", ProcessedAtUtc = now,
            UnlockedItemsJson = $$"""
                [{"ItemId":"{{itemId}}","ItemName":"Free at unlock","RequiredLevel":2,"Price":0},
                 {"ItemId":"{{itemId}}","ItemName":"Legacy without price","RequiredLevel":2}]
                """
        });
        await db.SaveChangesAsync();
        await db.GetService<IMigrator>().MigrateAsync();

        var result = await new EconomyAdminService(db, new FixedTimeProvider(Now)).GetAsync(seed.HostId, default);
        Assert.True(result.IsSuccess, result.Message);
        var unlocks = JsonSerializer.SerializeToElement(result.Data).GetProperty("WalletTelemetry").GetProperty("Unlocks")
            .EnumerateArray().ToDictionary(row => row.GetProperty("ItemName").GetString()!);
        var free = unlocks["Free at unlock"];
        Assert.Equal(0, free.GetProperty("Price").GetInt32());
        Assert.True(free.GetProperty("PriceWasSnapshotted").GetBoolean());
        Assert.Equal(JsonValueKind.Null, free.GetProperty("AffordabilityRatio").ValueKind);
        var legacy = unlocks["Legacy without price"];
        Assert.Equal(300, legacy.GetProperty("Price").GetInt32());
        Assert.False(legacy.GetProperty("PriceWasSnapshotted").GetBoolean());
    }
}
