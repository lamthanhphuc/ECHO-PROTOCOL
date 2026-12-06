using System.Net;
using System.Net.Http.Json;
using EchoProtocol.Api.Common;
using EchoProtocol.Api.Configurations;
using EchoProtocol.Api.DTOs.Payments;
using EchoProtocol.Api.DTOs.Player;
using EchoProtocol.Api.DTOs.Shop;
using EchoProtocol.Api.Entities;
using EchoProtocol.Api.Legal;
using EchoProtocol.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Xunit;

namespace EchoProtocol.Api.Tests;

public sealed partial class MatchResultPostgreSqlIntegrationTests
{
    [Fact, Trait("Category", "M4PurchasePostgreSqlIntegration")]
    public async Task ActiveListingPurchaseRequestUsesConsentAndPreservesOneLedgerEntry()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var buyer = await scope.SeedPurchaseAsync();
        await using var setup = scope.CreateDbContext();
        (await setup.ShopItems.SingleAsync(item => item.ItemId == buyer.FirstItemId)).Category = "TEAM_TOOL";
        setup.UserAgreementAcceptances.Add(AgreementHttpTests.Acceptance(buyer.UserId, AgreementCatalog.Version));
        await setup.SaveChangesAsync();
        Assert.Equal(500, await setup.Wallets.Where(row => row.UserId == buyer.UserId).Select(row => row.Balance).SingleAsync());
        Assert.Empty(await setup.PurchaseTransactions.ToListAsync());
        Assert.Empty(await setup.InventoryItems.ToListAsync());
        using var server = AgreementHttpTests.Server(setup);
        using var client = server.CreateClient();
        client.DefaultRequestHeaders.Authorization = AgreementHttpTests.Token(buyer.UserId);
        var catalog = await client.GetFromJsonAsync<ApiResponse<ShopCatalogResponse>>("/api/shop/items?category=TEAM_TOOL");
        var listing = Assert.Single(catalog!.Data!.Items, item => item.ItemId == buyer.FirstItemId);
        Assert.Equal(100, listing.Price);

        var request = new PurchaseRequest { ItemId = listing.ItemId, IdempotencyKey = "listing-request" };
        using var response = await client.PostAsJsonAsync("/api/shop/purchase", request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var purchase = (await response.Content.ReadFromJsonAsync<ApiResponse<PurchaseResponse>>())!.Data!;
        Assert.Equal(listing.Price, purchase.PricePaid);
        Assert.Equal(400, purchase.WalletBalance);
        Assert.False(purchase.IsReplay);
        using var retry = await client.PostAsJsonAsync("/api/shop/purchase", request);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        var replay = (await retry.Content.ReadFromJsonAsync<ApiResponse<PurchaseResponse>>())!.Data!;
        Assert.True(replay.IsReplay);
        Assert.Equal(purchase.PurchaseId, replay.PurchaseId);

        await using var verify = scope.CreateDbContext();
        Assert.Equal(purchase.PurchaseId, (await verify.PurchaseTransactions.SingleAsync()).PurchaseId);
        Assert.Equal(purchase.WalletTransactionId, (await verify.WalletTransactions.SingleAsync()).Id);
        Assert.Equal(purchase.PurchaseId, (await verify.InventoryItems.SingleAsync(item => item.UserId == buyer.UserId)).PurchaseId);
        Assert.Equal(400, await verify.Wallets.Where(row => row.UserId == buyer.UserId).Select(row => row.Balance).SingleAsync());
    }

    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task ConcurrentCosmeticEquipPreservesOwnedRewardWithoutGrantingRetiredMilestones()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedRewardMatchAsync();
        await using (var db = scope.CreateDbContext())
        {
            var profile = await db.PlayerProfiles.SingleAsync(p => p.UserId == seed.HostId);
            profile.Level = 30; profile.ExperiencePoints = ProgressionCurveV3.Threshold(30);
            db.ProgressionCosmeticGrants.Add(new ProgressionCosmeticGrant
                { UserId = seed.HostId, RewardKey = "level15_badge", GrantedAtUtc = Now.UtcDateTime });
            await db.SaveChangesAsync();
        }
        async Task<ServiceResult<ProgressionCosmeticResponse[]>> Grant()
        {
            await using var db = scope.CreateDbContext();
            return await ProgressionCosmeticService.ReconcileAsync(db, seed.HostId, Now.UtcDateTime, default, new("BADGE", "level15_badge"));
        }
        var replies = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Grant()));
        Assert.All(replies, reply => Assert.True(reply.IsSuccess, reply.Message));
        await using var verify = scope.CreateDbContext();
        Assert.Equal(1, await verify.ProgressionCosmeticGrants.CountAsync());
        Assert.Single(await verify.ProgressionCosmeticGrants.Where(g => g.Equipped).ToListAsync());
        Assert.Equal(100, (await verify.Wallets.SingleAsync(w => w.UserId == seed.HostId)).Balance);
        Assert.Empty(await verify.WalletTransactions.ToListAsync());
    }

    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task ConcurrentDirectCosmeticCheckoutsReserveOnlyOneOrder()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedRewardMatchAsync();
        var id = Guid.NewGuid();
        await using (var db = scope.CreateDbContext())
        {
            db.ShopItems.Add(new ShopItem { ItemId = id, ItemName = "PG cosmetic test", Category = "CHARACTER_OUTFIT",
                Price = 100, IsActive = true, RequiredLevel = 1, CreatedAtUtc = Now.UtcDateTime, UpdatedAtUtc = Now.UtcDateTime });
            await db.SaveChangesAsync();
        }
        var options = Options.Create(new PaymentCatalogSettings { AllowedProviders = ["TEST"], Products = [new PaymentProductSettings {
            ProductReference = "PG_COSMETIC", Purpose = "COSMETIC", IsActive = true, Amount = 100, Currency = "VND", ExpiresAfterMinutes = 30,
            FulfillmentKind = "INVENTORY_ITEM", ShopItemId = id, UsesDefaultCharacter = true }] });
        async Task<bool> Checkout(string key)
        {
            await using var db = scope.CreateDbContext();
            var result = await new PaymentOrderService(db, options, TimeProvider.System).CreateAsync(seed.HostId,
                new CreatePaymentOrderRequest { Provider = "TEST", ProductReference = "PG_COSMETIC", IdempotencyKey = key });
            Assert.True(result.IsSuccess || result.ErrorCode == ErrorCodes.PaymentOrderConflict, result.Message);
            return result.IsSuccess;
        }
        var results = await Task.WhenAll(Checkout("cosmetic-a"), Checkout("cosmetic-b"));
        Assert.Single(results, success => success);
        await using var verify = scope.CreateDbContext();
        Assert.Single(await verify.PaymentOrders.ToListAsync());
        Assert.Empty(await verify.InventoryItems.ToListAsync());
    }
}
