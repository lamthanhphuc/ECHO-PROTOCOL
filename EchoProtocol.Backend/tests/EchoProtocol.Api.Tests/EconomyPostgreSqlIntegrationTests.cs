using System.Security.Claims;
using System.Text.Json;
using EchoProtocol.Api.Common;
using EchoProtocol.Api.Controllers;
using EchoProtocol.Api.DTOs.Shop;
using EchoProtocol.Api.DTOs.MatchAuthority;
using EchoProtocol.Api.DTOs.Inventory;
using EchoProtocol.Api.Enums;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using EchoProtocol.Api.Configurations;
using EchoProtocol.Api.DTOs.Payments;
using EchoProtocol.Api.DTOs.Admin;
using EchoProtocol.Api.DTOs.Player;
using EchoProtocol.Api.Entities;
using EchoProtocol.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MongoDB.Driver;
using Xunit;

namespace EchoProtocol.Api.Tests;

public sealed partial class MatchResultPostgreSqlIntegrationTests
{
    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task AdminProfileJobsListsOnlyFailuresAndExpiredClaimsWithAccuratePagination()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedRewardMatchAsync();
        await using var db = scope.CreateDbContext();
        var otherId = Guid.NewGuid();
        db.MatchProfileProcessingJobs.AddRange(
            new MatchProfileProcessingJob { MatchId = otherId, Status = "FAILED", Attempts = 21,
                LastError = "DbUpdateException", NextAttemptAtUtc = Now.UtcDateTime },
            new MatchProfileProcessingJob { MatchId = seed.MatchId, Status = "FAILED", Attempts = 20,
                LastError = "TERMINAL_TELEMETRY_MISSING", NextAttemptAtUtc = Now.UtcDateTime },
            new MatchProfileProcessingJob { MatchId = Guid.NewGuid(), Status = "PROCESSING", Attempts = 3,
                LeaseExpiresAtUtc = Now.AddMinutes(-1).UtcDateTime, NextAttemptAtUtc = Now.UtcDateTime },
            new MatchProfileProcessingJob { MatchId = Guid.NewGuid(), Status = "PROCESSING", Attempts = 2,
                LeaseExpiresAtUtc = Now.AddMinutes(1).UtcDateTime, NextAttemptAtUtc = Now.UtcDateTime },
            new MatchProfileProcessingJob { MatchId = Guid.NewGuid(), Status = "PENDING", Attempts = 1, NextAttemptAtUtc = Now.UtcDateTime });
        await db.SaveChangesAsync();
        var controller = new AdminController(new AdminQueryService(db), NullLogger<AdminController>.Instance);
        var clock = new FixedTimeProvider(Now);
        var first = await controller.ProfileJobs(new AdminProfileJobsQuery { PageSize = 1 }, db, clock, default);
        var page = Assert.IsType<ApiResponse<AdminProfileJobsResponse>>(Assert.IsType<OkObjectResult>(first).Value).Data!;
        Assert.Equal(3, page.TotalItems);
        Assert.Equal(3, page.TotalPages);
        Assert.Contains("other", page.Reasons);
        Assert.DoesNotContain("DbUpdateException", page.Reasons);
        Assert.Equal(seed.MatchId, Assert.Single(page.Items).MatchId);

        var expired = await controller.ProfileJobs(new AdminProfileJobsQuery { Status = "expired" }, db, clock, default);
        var expiredJob = Assert.Single(Assert.IsType<ApiResponse<AdminProfileJobsResponse>>(
            Assert.IsType<OkObjectResult>(expired).Value).Data!.Items);
        Assert.Equal("EXPIRED", expiredJob.Status);
        Assert.False(expiredJob.HasMatch);

        var filtered = await controller.ProfileJobs(new AdminProfileJobsQuery
            { Status = "failed", MinAttempts = 20, Reason = "TERMINAL_TELEMETRY_MISSING" }, db, clock, default);
        Assert.Equal(seed.MatchId, Assert.Single(Assert.IsType<ApiResponse<AdminProfileJobsResponse>>(
            Assert.IsType<OkObjectResult>(filtered).Value).Data!.Items).MatchId);
        var other = await controller.ProfileJobs(new AdminProfileJobsQuery { Reason = "other", MinAttempts = 20 }, db, clock, default);
        var otherJob = Assert.Single(Assert.IsType<ApiResponse<AdminProfileJobsResponse>>(
            Assert.IsType<OkObjectResult>(other).Value).Data!.Items);
        Assert.Equal(otherId, otherJob.MatchId);
        Assert.Equal(5, await db.MatchProfileProcessingJobs.CountAsync());
    }

    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task AdminRoomClosurePreservesHistoryAndRejectsInactiveMatchActions()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedMatchAsync();
        await using var db = scope.CreateDbContext();
        var now = DateTime.UtcNow;
        var admin = new User
        {
            Id = Guid.NewGuid(), Username = "room-admin", Email = "room-admin@example.test", PasswordHash = "fixture",
            Role = UserRole.ADMIN, Status = UserStatus.ACTIVE, CreatedAt = now, UpdatedAt = now
        };
        var match = await db.MatchAuthorityBindings.SingleAsync(item => item.MatchId == seed.MatchId);
        var room = new RoomSession
        {
            Id = Guid.NewGuid(), CreateRequestId = Guid.NewGuid(), HostUserId = seed.HostId,
            FusionSessionName = match.FusionSessionName!, Region = "auto", CreatedAtUtc = now,
            ActivatedAtUtc = now, LeaseExpiresAtUtc = now.AddMinutes(10)
        };
        db.AddRange(admin, room);
        await db.SaveChangesAsync();
        match.RoomSessionId = room.Id;
        room.CurrentMatchId = match.MatchId;
        room.MatchPublished = true;
        await db.SaveChangesAsync();

        var rooms = new RoomSessionService(db);
        var controller = new AdminController(new AdminQueryService(db), NullLogger<AdminController>.Instance);
        Assert.True((await rooms.GetForAdminAsync(admin.Id, room.Id, default)).Data!.MatchInProgress);
        Assert.True((await MatchDetail()).IsLive);
        var moderation = new AdminModerationService(db);
        const string reason = "Stop this inactive room from a stale screen";
        match.LeaseExpiresAtUtc = now.AddMinutes(-1);
        await db.SaveChangesAsync();

        Assert.False((await MatchDetail()).IsLive);
        var list = Assert.IsType<OkObjectResult>(await controller.MatchLogs(new AdminMatchesQuery { Statuses = "InMatch" }, db, default));
        Assert.Empty(Assert.IsType<ApiResponse<AdminPagedResponse<AdminMatchResponse>>>(list.Value).Data!.Items);
        Assert.Equal(ErrorCodes.Conflict, (await moderation.ApplyAsync(admin.Id, match.MatchId, "STOP_MATCH", reason, default)).ErrorCode);
        Assert.Equal(ErrorCodes.Conflict, (await moderation.KickPlayerAsync(admin.Id, match.MatchId, seed.PlayerId,
            Guid.NewGuid(), reason, default)).ErrorCode);

        room.LeaseExpiresAtUtc = now.AddMinutes(-1);
        await db.SaveChangesAsync();
        var closeRequest = new CloseRoomRequest(Guid.NewGuid(), reason);
        Assert.Equal(ErrorCodes.Conflict, (await rooms.CloseAsync(admin.Id, room.Id, closeRequest, default)).ErrorCode);
        Assert.Null((await rooms.GetForAdminAsync(admin.Id, room.Id, default)).Data!.ClosedAtUtc);

        var naturalClose = Now.UtcDateTime;
        room.ClosedAtUtc = naturalClose;
        room.CloseReason = "ROOM_LEASE_EXPIRED";
        await db.SaveChangesAsync();
        Assert.Equal(ErrorCodes.Conflict, (await rooms.CloseAsync(admin.Id, room.Id, closeRequest, default)).ErrorCode);
        var closed = (await rooms.GetForAdminAsync(admin.Id, room.Id, default)).Data!;
        Assert.Equal(naturalClose, closed.ClosedAtUtc);
        Assert.Equal("ROOM_LEASE_EXPIRED", closed.CloseReason);
        Assert.False(closed.AdminCloseRequested);
        Assert.Empty(await db.AdminModerationActions.ToArrayAsync());

        async Task<AdminMatchResponse> MatchDetail()
        {
            var response = Assert.IsType<OkObjectResult>(await controller.MatchDetail(match.MatchId, db, default));
            return Assert.IsType<ApiResponse<AdminMatchDetailResponse>>(response.Value).Data!.Match;
        }
    }

    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task ConcurrentCreditGrantRetriesReturnTheSameReceipt()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedRewardMatchAsync();
        await using var first = scope.CreateDbContext();
        await using var second = scope.CreateDbContext();
        var wallet = await first.Wallets.AsNoTracking().SingleAsync(item => item.UserId == seed.PlayerId);
        var admin = new User
        {
            Id = Guid.NewGuid(), Username = "grant-admin", Email = "grant-admin@example.test", PasswordHash = "fixture",
            Role = UserRole.ADMIN, Status = UserStatus.ACTIVE, CreatedAt = Now.UtcDateTime, UpdatedAt = Now.UtcDateTime
        };
        first.Users.Add(admin);
        await first.SaveChangesAsync();

        var requestId = Guid.NewGuid();
        var request = new AdminGrantCreditsRequest { RequestId = requestId, Amount = 25, Reason = "Support adjustment" };
        var grants = await Task.WhenAll(
            new AdminQueryService(first).GrantCreditsAsync(admin.Id, seed.PlayerId, request),
            new AdminQueryService(second).GrantCreditsAsync(admin.Id, seed.PlayerId, request));
        Assert.All(grants, grant => Assert.True(grant.IsSuccess, grant.Message));
        Assert.Equal(grants[0].Data!.TransactionId, grants[1].Data!.TransactionId);
        Assert.Equal(wallet.Balance, grants[1].Data!.BalanceBefore);
        Assert.Equal(wallet.Balance + 25, grants[1].Data!.BalanceAfter);

        var conflict = await new AdminQueryService(first).GrantCreditsAsync(admin.Id, seed.PlayerId,
            new AdminGrantCreditsRequest { RequestId = requestId, Amount = 26, Reason = request.Reason });
        Assert.Equal(ErrorCodes.Conflict, conflict.ErrorCode);

        await using var verify = scope.CreateDbContext();
        var updated = await verify.Wallets.AsNoTracking().SingleAsync(item => item.Id == wallet.Id);
        Assert.Equal(wallet.Balance + 25, updated.Balance);
        var entry = await verify.WalletTransactions.AsNoTracking().SingleAsync(item => item.WalletId == wallet.Id &&
            item.Type == WalletTransactionType.ADMIN_GRANT && item.ReferenceId == requestId);
        Assert.Equal(grants[0].Data!.TransactionId, entry.Id);
    }

    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task ShopImageCanBeReplacedAndRestoredForTheSameItem()
    {
        await using var scope = await PostgresScope.CreateAsync();
        await using var db = scope.CreateDbContext();
        var item = new ShopItem { ItemId = Guid.NewGuid(), ItemName = "Scanner test", Category = "TEAM_TOOL",
            Price = 25, RequiredLevel = 1, CreatedAtUtc = Now.UtcDateTime, UpdatedAtUtc = Now.UtcDateTime };
        db.ShopItems.Add(item);
        await db.SaveChangesAsync();
        const string webp = "UklGRmQAAABXRUJQVlA4WAoAAAAQAAAAPwAAPwAAQUxQSA8AAAABBxAREQASwv/3WkT/Uz8AVlA4IC4AAACQAwCdASpAAEAAPm02mEkkIyKhIggAgA2JaQAAEDdTUAV4hbkAAP77nMAAAAAA";
        var client = new MongoClient(RequiredLocalMongoUri());
        var database = "shop_image_" + Guid.NewGuid().ToString("N");
        try
        {
            var controller = new ShopImageController(client.GetDatabase(database), db);
            Assert.IsType<NotFoundResult>(await controller.Get(item.ItemId, default));
            Assert.IsType<NotFoundObjectResult>(await controller.Save(Guid.NewGuid(), new(webp), default));
            Assert.IsType<BadRequestObjectResult>(await controller.Save(item.ItemId, new("abc"), default));
            Assert.IsType<OkObjectResult>(await controller.Save(item.ItemId, new(webp), default));
            var saved = Assert.IsType<OkObjectResult>(await controller.Get(item.ItemId, default));
            Assert.Equal(webp, JsonSerializer.SerializeToElement(saved.Value).GetProperty("Data").GetProperty("Image").GetString());
            Assert.IsType<OkObjectResult>(await controller.Save(item.ItemId, new(null), default));
            Assert.IsType<NotFoundResult>(await controller.Get(item.ItemId, default));
        }
        finally { await client.DropDatabaseAsync(database); }
    }

    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task FinanceUsesConfirmedPaymentsAndActualWalletCreditsWithoutCountingGifts()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedRewardMatchAsync();
        await using var db = scope.CreateDbContext();
        var now = Now.UtcDateTime;
        var paidAt = now.AddMinutes(-1);
        PaymentOrder Order(Guid user, string key, int amount, int credits, PaymentOrderStatus status) => new()
        {
            PaymentOrderId = Guid.NewGuid(), UserId = user, Provider = "PAYOS", Purpose = "WALLET_CREDIT",
            ProviderOrderId = key, ProviderTransactionId = status == PaymentOrderStatus.PAID ? key : null,
            ProductReference = "FINANCE_CREDIT", Amount = amount, Currency = "VND", Status = status,
            FulfillmentKind = PaymentFulfillmentKind.WALLET_CREDIT, WalletCreditAmount = credits,
            IdempotencyKey = key, RequestFingerprint = new string('b', 64), CreatedAtUtc = now.AddDays(-10),
            PaidAtUtc = status == PaymentOrderStatus.PAID ? paidAt : null, UpdatedAtUtc = paidAt
        };
        var credited = Order(seed.PlayerId, "finance-credited", 20000, 500, PaymentOrderStatus.PAID);
        var pending = Order(seed.HostId, "finance-paid", 30000, 750, PaymentOrderStatus.PAID);
        var unpaid = Order(seed.PlayerId, "finance-unpaid", 50000, 1000, PaymentOrderStatus.PENDING_PAYMENT);
        var item = new ShopItem { ItemId = Guid.NewGuid(), ItemName = "Shop report item", Category = "CHARACTER",
            Price = 25, RequiredLevel = 1, IsActive = true, CreatedAtUtc = paidAt, UpdatedAtUtc = paidAt };
        db.PaymentOrders.AddRange(credited, pending, unpaid);
        db.ShopItems.Add(item);
        await db.SaveChangesAsync();
        var clock = new FixedTimeProvider(Now);
        var grant = await new PaymentFulfillmentService(db, Options.Create(new PaymentCatalogSettings()), clock)
            .FulfillAsync(credited.PaymentOrderId);
        Assert.True(grant.IsSuccess, grant.Message);
        var purchase = await new PurchaseService(db, clock).PurchaseAsync(seed.HostId,
            new PurchaseRequest { ItemId = item.ItemId, IdempotencyKey = "finance-purchase", ExpectedPrice = 25 });
        Assert.True(purchase.IsSuccess, purchase.Message);
        var playerWallet = await db.Wallets.SingleAsync(wallet => wallet.UserId == seed.PlayerId);
        db.WalletTransactions.Add(new WalletTransaction {
            Id = Guid.NewGuid(), WalletId = playerWallet.Id, Type = WalletTransactionType.EVENT_GIFT,
            Amount = 40, BalanceBefore = playerWallet.Balance, BalanceAfter = playerWallet.Balance + 40,
            ReferenceId = Guid.NewGuid(), Description = "Fixture event gift", CreatedAtUtc = now
        });
        playerWallet.Balance += 40;
        await db.SaveChangesAsync();

        var query = new AdminQueryService(db);
        var paid = await query.GetPaymentsAsync(new AdminPaymentsQuery { DateBy = "paid", FromUtc = now.AddHours(-1) });
        Assert.True(paid.IsSuccess, paid.Message);
        Assert.Equal(2, paid.Data!.TotalItems);
        Assert.Equal(500, paid.Data.Items.Single(row => row.PaymentOrderId == credited.PaymentOrderId).CreditsCredited);
        var pendingRow = paid.Data.Items.Single(row => row.PaymentOrderId == pending.PaymentOrderId);
        Assert.Null(pendingRow.CreditsCredited);
        Assert.Equal(750, pendingRow.WalletCreditAmount);
        var detail = await query.GetPaymentAsync(pending.PaymentOrderId);
        Assert.Equal(750, detail.Data!.Order.WalletCreditAmount);

        var report = JsonSerializer.SerializeToElement(await AdminFinanceReport.GetAsync(db, now, 7, null, default));
        var total = Assert.Single(report.GetProperty("paidTotals").EnumerateArray());
        Assert.Equal(50000m, total.GetProperty("Amount").GetDecimal());
        Assert.Equal(500, report.GetProperty("creditsAdded").GetInt64());
        Assert.Equal(25, report.GetProperty("creditsSpent").GetInt64());
        Assert.Equal(1, report.GetProperty("awaitingCreditsCount").GetInt32());
        Assert.Equal(seed.PlayerId, Assert.Single(report.GetProperty("withoutPurchase").EnumerateArray()).GetProperty("UserId").GetGuid());
        Assert.Equal(item.ItemId, Assert.Single(report.GetProperty("topItems").EnumerateArray()).GetProperty("ItemId").GetGuid());
    }

    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task ShopPromotionUsesOneWindowAndPreservesTheOriginalPriceInTheReceipt()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedRewardMatchAsync();
        var item = Guid.NewGuid();
        var window = new SaveShopPromotion(item, 70, Now, Now.AddHours(1), null);
        await using (var db = scope.CreateDbContext())
        {
            db.ShopItems.Add(new ShopItem { ItemId = item, ItemName = "Test skin", Category = "PET_SKIN",
                Price = 100, IsActive = true, RequiredLevel = 1, CreatedAtUtc = Now.UtcDateTime, UpdatedAtUtc = Now.UtcDateTime });
            await db.SaveChangesAsync();
        }

        async Task<ServiceResult<object>> Schedule(SaveShopPromotion request)
        {
            await using var db = scope.CreateDbContext();
            return await new EconomyAdminService(db, new FixedTimeProvider(Now.AddMinutes(-1)))
                .SavePromotionAsync(null, seed.HostId, request, default);
        }
        var created = await Task.WhenAll(Schedule(window), Schedule(window));
        Assert.Single(created, x => x.IsSuccess);
        Assert.Single(created, x => x.ErrorCode == ErrorCodes.Conflict);

        async Task<ServiceResult<PurchaseResponse>> Buy(Guid user, int price, DateTimeOffset time, Guid? expectedPromotion = null)
        {
            await using var db = scope.CreateDbContext();
            return await new PurchaseService(db, new FixedTimeProvider(time)).PurchaseAsync(user,
                new PurchaseRequest { ItemId = item, IdempotencyKey = "promotion-purchase", ExpectedPrice = price, ExpectedPromotionId = expectedPromotion });
        }

        Guid promotionId;
        await using (var db = scope.CreateDbContext())
        {
            var before = await new ShopCatalogService(db, new FixedTimeProvider(Now.AddSeconds(-1))).GetItemsAsync("PET_SKIN", 1, 100);
            Assert.Equal(100, before.Data!.Items.Single(x => x.ItemId == item).Price);
            var live = await new ShopCatalogService(db, new FixedTimeProvider(Now)).GetItemsAsync("PET_SKIN", 1, 100);
            var offer = live.Data!.Items.Single(x => x.ItemId == item);
            Assert.Equal(70, offer.Price);
            Assert.Equal(100, offer.Promotion!.OriginalPrice);
            promotionId = offer.Promotion.Id;
        }

        var purchased = await Buy(seed.HostId, 70, Now, promotionId);
        Assert.True(purchased.IsSuccess, purchased.Message);
        Assert.Equal(30, purchased.Data!.WalletBalance);
        Assert.Equal(ErrorCodes.ShopPriceChanged, (await Buy(seed.PlayerId, 70, Now.AddHours(1), promotionId)).ErrorCode);
        Assert.True((await Buy(seed.PlayerId, 100, Now.AddHours(1))).IsSuccess);

        await using var verify = scope.CreateDbContext();
        var admin = new EconomyAdminService(verify, new FixedTimeProvider(Now.AddMinutes(1)));
        Assert.True((await admin.SavePromotionAsync(promotionId, seed.HostId,
            window with { Price = 60, ExpectedVersion = 1 }, default)).IsSuccess);
        var history = await verify.PurchaseTransactions.SingleAsync(x => x.PurchaseId == purchased.Data.PurchaseId);
        Assert.Equal(100, history.OriginalPriceAtPurchase);
        Assert.Equal(70, history.PriceAtPurchase);
        Assert.Equal(promotionId, history.ShopPromotionId);
        Assert.Null((await verify.PurchaseTransactions.SingleAsync(x => x.UserId == seed.PlayerId)).OriginalPriceAtPurchase);
    }

    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task AnnouncementObeysTheScheduleAndTracksReadStatusPerVersion()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedRewardMatchAsync();
        await using var db = scope.CreateDbContext();
        var giftService = new EventGiftService(db, new FixedTimeProvider(Now.AddMinutes(-1)));
        var gift = await giftService.SaveAsync(null, seed.HostId,
            new SaveEventGift("Quà nhiệm vụ", "Mission gift", 50, 1, Now, Now.AddMinutes(30), null), default);
        Assert.True(gift.IsSuccess, gift.Message);
        var settings = new SaveGameAnnouncement("Tin nhiệm vụ", "Mission notice", "Đã mở nhiệm vụ.", "Mission open.",
            Now, Now.AddHours(1), null, gift.Data!.Id);
        var before = new GameAnnouncementService(db, new FixedTimeProvider(Now.AddMinutes(-1)));
        Assert.False((await before.SaveAsync(null, seed.HostId, settings with { EventGiftId = Guid.NewGuid() }, default)).IsSuccess);
        Assert.False((await before.SaveAsync(null, seed.HostId, settings with { StartsAtUtc = Now.AddMinutes(40) }, default)).IsSuccess);
        Assert.True((await before.SaveAsync(null, seed.HostId, settings, default)).IsSuccess);
        var id = (await db.GameAnnouncements.SingleAsync()).Id;
        Assert.Equal("[]", JsonSerializer.Serialize((await before.GetPlayerAsync(seed.PlayerId, default)).Data));
        Assert.False((await before.MarkReadAsync(seed.PlayerId, id, 1, default)).IsSuccess);

        var live = new GameAnnouncementService(db, new FixedTimeProvider(Now));
        var visible = JsonSerializer.Serialize((await live.GetPlayerAsync(seed.PlayerId, default)).Data);
        Assert.Contains("Mission open.", visible);
        Assert.Contains(gift.Data.Id.ToString("D"), visible);
        var claim = await giftService.GetPlayerAsync(seed.PlayerId, default);
        Assert.Equal(gift.Data.Id, Assert.Single(claim.Data!).Id);
        var received = await new EventGiftService(db, new FixedTimeProvider(Now)).ClaimAsync(seed.PlayerId, gift.Data.Id, 1, default);
        Assert.True(received.IsSuccess, received.Message);
        Assert.Equal(50, received.Data!.Credits);
        Assert.Contains(received.Data.ReceiptId.ToString("D"), JsonSerializer.Serialize(
            (await new EventGiftService(db, new FixedTimeProvider(Now)).GetPlayerAsync(seed.PlayerId, default)).Data));
        Assert.Contains("\"EventGiftId\":null", JsonSerializer.Serialize((await new GameAnnouncementService(
            db, new FixedTimeProvider(Now.AddMinutes(30))).GetPlayerAsync(seed.PlayerId, default)).Data));
        Assert.Contains("\"IsRead\":false", visible);

        async Task<ServiceResult<object>> MarkRead()
        {
            await using var write = scope.CreateDbContext();
            return await new GameAnnouncementService(write, new FixedTimeProvider(Now)).MarkReadAsync(seed.PlayerId, id, 1, default);
        }
        Assert.All(await Task.WhenAll(MarkRead(), MarkRead()), result => Assert.True(result.IsSuccess, result.Message));
        Assert.Equal(1, await db.GameAnnouncementReads.CountAsync());
        Assert.Contains("\"IsRead\":true", JsonSerializer.Serialize((await live.GetPlayerAsync(seed.PlayerId, default)).Data));
        Assert.Contains("\"IsRead\":false", JsonSerializer.Serialize((await live.GetPlayerAsync(seed.HostId, default)).Data));
        Assert.Contains("\"ReadCount\":1", JsonSerializer.Serialize((await live.GetAdminAsync(default)).Data));

        Assert.True((await live.SaveAsync(id, seed.HostId, settings with
        {
            BodyEn = "Updated mission", ExpectedVersion = 1
        }, default)).IsSuccess);
        Assert.Contains("\"IsRead\":false", JsonSerializer.Serialize((await live.GetPlayerAsync(seed.PlayerId, default)).Data));
        Assert.True((await live.MarkReadAsync(seed.PlayerId, id, 2, default)).IsSuccess);
        var after = new GameAnnouncementService(db, new FixedTimeProvider(Now.AddHours(1)));
        Assert.Equal("[]", JsonSerializer.Serialize((await after.GetPlayerAsync(seed.PlayerId, default)).Data));
        Assert.False((await after.MarkReadAsync(seed.HostId, id, 2, default)).IsSuccess);
    }

    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task EventGiftConcurrentClaimsRespectStockAndKeepOriginalReceipts()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedRewardMatchAsync();
        var settings = new SaveEventGift("Quà cuối tuần", "Weekend gift", 50, 1, Now, Now.AddHours(2), null);
        Guid id;
        await using (var db = scope.CreateDbContext())
        {
            var service = new EventGiftService(db, new FixedTimeProvider(Now.AddMinutes(-1)));
            var created = await service.SaveAsync(null, seed.HostId, settings, default);
            Assert.True(created.IsSuccess, created.Message);
            id = created.Data!.Id;
            Assert.Equal("UPCOMING", created.Data.State);
        }

        async Task<ServiceResult<EventGiftReceipt>> Claim(Guid user, int version, DateTimeOffset at)
        {
            await using var db = scope.CreateDbContext();
            return await new EventGiftService(db, new FixedTimeProvider(at)).ClaimAsync(user, id, version, default);
        }

        Assert.Equal(EventGiftService.NotOpen, (await Claim(seed.HostId, 1, Now.AddTicks(-1))).ErrorCode);
        var users = new[] { seed.HostId, seed.PlayerId };
        var first = await Task.WhenAll(users.Select(user => Claim(user, 1, Now)));
        Assert.Single(first, result => result.IsSuccess);
        Assert.Single(first, result => result.ErrorCode == EventGiftService.SoldOut);
        var winner = Array.FindIndex(first, result => result.IsSuccess);
        var buyer = users[winner];
        var other = users[1 - winner];
        var original = first[winner].Data!;
        var repeats = await Task.WhenAll(Claim(buyer, 1, Now), Claim(buyer, 1, Now));
        Assert.All(repeats, result =>
        {
            Assert.True(result.Data!.AlreadyClaimed);
            Assert.Equal(original.ReceiptId, result.Data.ReceiptId);
        });

        await using (var db = scope.CreateDbContext())
        {
            var service = new EventGiftService(db, new FixedTimeProvider(Now));
            var edited = await service.SaveAsync(id, seed.HostId, settings with
            {
                TitleVi = "Quà cập nhật", Credits = 75, Quantity = 2, ExpectedVersion = 1
            }, default);
            Assert.True(edited.IsSuccess, edited.Message);
            Assert.Equal(1, edited.Data!.Remaining);
            Assert.Equal(2, edited.Data.Version);
            var mine = (await service.GetPlayerAsync(buyer, default)).Data!.Single(x => x.Id == id);
            Assert.Equal(original.ReceiptId, mine.ReceiptId);
            Assert.Equal(50, mine.ClaimedCredits);
            Assert.Null((await service.GetPlayerAsync(other, default)).Data!.Single(x => x.Id == id).ReceiptId);
        }

        Assert.Equal(EventGiftService.Changed, (await Claim(other, 1, Now)).ErrorCode);
        Assert.Equal(EventGiftService.NotOpen, (await Claim(other, 2, Now.AddHours(2))).ErrorCode);
        Assert.Equal(75, (await Claim(other, 2, Now.AddMinutes(1))).Data!.Credits);
        Assert.Equal(original.ReceiptId, (await Claim(buyer, 1, Now.AddDays(1))).Data!.ReceiptId);

        await using var verify = scope.CreateDbContext();
        var admin = new EventGiftService(verify, new FixedTimeProvider(Now.AddMinutes(1)));
        var cannotReduce = await admin.SaveAsync(id, seed.HostId, settings with { ExpectedVersion = 2 }, default);
        Assert.Equal(ErrorCodes.Conflict, cannotReduce.ErrorCode);
        Assert.Equal(0, (await admin.GetAdminAsync(default)).Data!.Single(x => x.Id == id).Remaining);
        Assert.Equal(150, (await verify.Wallets.SingleAsync(x => x.UserId == buyer)).Balance);
        Assert.Equal(175, (await verify.Wallets.SingleAsync(x => x.UserId == other)).Balance);
        var entries = await verify.WalletTransactions.Where(x => x.Type == WalletTransactionType.EVENT_GIFT && x.ReferenceId == id).ToListAsync();
        Assert.Equal(2, entries.Count);
        Assert.Equal("Quà cuối tuần", entries.Single(x => x.Id == original.ReceiptId).Description);

        var controller = new PlayerController(new PlayerProfileService(verify), NullLogger<PlayerController>.Instance);
        void UseAccount(Guid user) => controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, user.ToString())])) }
        };
        UseAccount(buyer);
        Assert.IsType<OkObjectResult>(await controller.WalletTransaction(original.ReceiptId, verify, default));
        UseAccount(other);
        Assert.IsType<NotFoundObjectResult>(await controller.WalletTransaction(original.ReceiptId, verify, default));
    }

    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task DailyToolRentalResetsAtVietnamMidnightAndExpiresWithoutChangingLegacyOwnership()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedRewardMatchAsync();
        var tool = Guid.NewGuid();
        var legacy = Guid.NewGuid();
        var rentalMatchId = Guid.NewGuid();
        var beforeMidnight = new DateTimeOffset(2026, 12, 8, 16, 59, 0, TimeSpan.Zero);
        var midnight = beforeMidnight.AddMinutes(1);
        var expires = beforeMidnight.AddHours(24);
        await using (var db = scope.CreateDbContext())
        {
            db.ShopItems.AddRange(new[] { tool, legacy }.Select(id => new ShopItem
            {
                ItemId = id, ItemName = $"Tool {id}", Category = "TEAM_TOOL", Price = 30, DailyRentalLimit = 1,
                IsActive = true, RequiredLevel = 1, CreatedAtUtc = beforeMidnight.UtcDateTime, UpdatedAtUtc = beforeMidnight.UtcDateTime
            }));
            db.InventoryItems.Add(new InventoryItem { InventoryItemId = Guid.NewGuid(), UserId = seed.HostId, ShopItemId = legacy,
                Source = InventoryAcquisitionSource.PURCHASE, AcquiredAtUtc = beforeMidnight.AddDays(-30).UtcDateTime });
            db.MatchAuthorityBindings.Add(new MatchAuthorityBinding
            {
                MatchId = rentalMatchId, FusionSessionName = $"rental-{rentalMatchId:N}",
                HostUserId = seed.HostId, Status = MatchAuthorityStatus.Lobby, MaxPlayers = 2,
                CreatedAtUtc = beforeMidnight.UtcDateTime, UpdatedAtUtc = beforeMidnight.UtcDateTime,
                LeaseExpiresAtUtc = expires.AddDays(1).UtcDateTime,
                Players = new[] { seed.HostId, seed.PlayerId }.Select((user, index) => new MatchPlayerBinding
                {
                    Id = Guid.NewGuid(), UserId = user, FusionActorNumber = index + 1, JoinProofId = Guid.NewGuid(),
                    BoundAtUtc = beforeMidnight.UtcDateTime, LastSeenAtUtc = beforeMidnight.UtcDateTime
                }).ToArray()
            });
            await db.SaveChangesAsync();
        }

        async Task<ServiceResult<PurchaseResponse>> Buy(Guid user, string key, DateTimeOffset at,
            bool terms = true, int price = 30, Guid? item = null)
        {
            await using var db = scope.CreateDbContext();
            return await new PurchaseService(db, new FixedTimeProvider(at)).PurchaseAsync(user,
                new PurchaseRequest { ItemId = item ?? tool, ExpectedPrice = price, Accepts24HourRental = terms, IdempotencyKey = key });
        }

        Assert.Equal(ErrorCodes.ShopSaleChanged, (await Buy(seed.HostId, "old-build", beforeMidnight, terms: false)).ErrorCode);
        Assert.Equal(ErrorCodes.ShopItemAlreadyOwned, (await Buy(seed.HostId, "legacy", beforeMidnight, item: legacy)).ErrorCode);
        var users = new[] { seed.HostId, seed.PlayerId };
        var keys = new[] { "host-daily", "client-daily" };
        var results = await Task.WhenAll(users.Select((user, i) => Buy(user, keys[i], beforeMidnight)));
        var winner = Array.FindIndex(results, x => x.IsSuccess);
        Assert.Single(results, x => x.IsSuccess);
        Assert.Single(results, x => x.ErrorCode == ErrorCodes.ShopSoldOut);
        var buyer = users[winner];
        var other = users[1 - winner];
        var first = results[winner].Data!;
        Assert.Equal(expires.UtcDateTime, first.ExpiresAtUtc);
        Assert.Equal(70, first.WalletBalance);
        Assert.True((await Buy(other, "next-local-day", midnight)).IsSuccess);
        Assert.Equal(ErrorCodes.ShopItemAlreadyOwned, (await Buy(buyer, "still-valid", midnight)).ErrorCode);
        Assert.True((await Buy(buyer, keys[winner], expires)).Data!.IsReplay);

        var loadoutSettings = Options.Create(new LoadoutSettings { TeamToolSlotCount = 1 });
        var matchSettings = Options.Create(new MatchAuthoritySettings { ProofSigningKey = "test-proof-key-that-is-at-least-32-bytes" });
        var expiryClock = new FixedTimeProvider(expires);
        await using (var db = scope.CreateDbContext())
        {
            var item = new EquipLoadoutRequest { ItemId = tool, SlotId = "TEAM_TOOL_1" };
            var loadout = new LoadoutService(db, new FixedTimeProvider(midnight), loadoutSettings);
            Assert.True((await loadout.EquipAsync(buyer, item)).IsSuccess);
            var expiredLoadout = new LoadoutService(db, expiryClock, loadoutSettings);
            Assert.Empty((await expiredLoadout.GetCurrentAsync(buyer)).Data!.TeamTools);
            Assert.Equal(ErrorCodes.LoadoutItemNotOwned, (await expiredLoadout.EquipAsync(buyer, item)).ErrorCode);
            Assert.Equal(ErrorCodes.LoadoutItemNotOwned, (await expiredLoadout.SavePreferredAsync(buyer,
                new(1, null, null, null, null, tool), default)).ErrorCode);

            var matchService = new MatchAuthorityService(db, new MatchJoinProofService(matchSettings, expiryClock), matchSettings, expiryClock);
            var inventory = (await new InventoryService(db, expiryClock).GetCurrentAsync(buyer)).Data!;
            Assert.False(inventory.Items.Single(x => x.ItemId == tool).IsUsable);
            var lobby = (await matchService.GetPlayerEntitlementsAsync(seed.HostId, rentalMatchId, winner + 1, default)).Data!;
            Assert.DoesNotContain(tool, lobby.ShopItemIds);
            var permanent = (await matchService.GetPlayerEntitlementsAsync(seed.HostId, rentalMatchId, 1, default)).Data!;
            Assert.Contains(legacy, permanent.ShopItemIds);

            var match = await db.MatchAuthorityBindings.SingleAsync(x => x.MatchId == rentalMatchId);
            match.Status = MatchAuthorityStatus.InMatch;
            match.StartedAtUtc = midnight.UtcDateTime;
            await db.SaveChangesAsync();
            var running = (await matchService.GetPlayerEntitlementsAsync(seed.HostId, rentalMatchId, winner + 1, default)).Data!;
            Assert.Contains(tool, running.ShopItemIds);

            var catalog = new ShopCatalogService(db, expiryClock);
            var sale = (await catalog.GetItemsAsync("TEAM_TOOL", 1, 100)).Data!.Items.Single(x => x.ItemId == tool).DailyRental!;
            Assert.Equal(0, sale.Remaining);
            Assert.Equal(midnight.AddDays(1).UtcDateTime, sale.ResetsAtUtc);
            var admin = new EconomyAdminService(db, expiryClock);
            Assert.True((await admin.UpdateToolRentalAsync(seed.HostId, new(tool, 35, 2, beforeMidnight), default)).IsSuccess);
        }

        Assert.Equal(ErrorCodes.ShopPriceChanged, (await Buy(buyer, "old-price", expires)).ErrorCode);
        var renewal = (await Buy(buyer, "renewal", expires, price: 35)).Data!;
        Assert.Equal(expires.AddHours(24).UtcDateTime, renewal.ExpiresAtUtc);
        Assert.Equal(35, renewal.WalletBalance);

        await using var verify = scope.CreateDbContext();
        var holding = await verify.InventoryItems.SingleAsync(x => x.UserId == buyer && x.ShopItemId == tool);
        Assert.Equal(renewal.PurchaseId, holding.PurchaseId);
        Assert.Equal(expires.AddHours(24).UtcDateTime, holding.ExpiresAtUtc);
        Assert.Null((await verify.InventoryItems.SingleAsync(x => x.ShopItemId == legacy)).ExpiresAtUtc);
        Assert.Equal(expires.UtcDateTime, (await verify.PurchaseTransactions.SingleAsync(x => x.PurchaseId == first.PurchaseId)).ExpiresAtUtc);
        Assert.Equal(3, await verify.PurchaseTransactions.CountAsync(x => x.ShopItemId == tool));

        var request = new ChangeInventoryGrant(tool, true, "Verified replacement for expired rental.");
        var activeAdmin = new EconomyAdminService(verify, expiryClock);
        Assert.False((await activeAdmin.ChangeInventoryGrantAsync(seed.HostId, buyer, request, default)).IsSuccess);
        var later = new FixedTimeProvider(expires.AddHours(24));
        var grantingAdmin = new EconomyAdminService(verify, later);
        Assert.True((await grantingAdmin.ChangeInventoryGrantAsync(seed.HostId, buyer, request, default)).IsSuccess);
        Assert.Equal(InventoryAcquisitionSource.ADMIN_GRANT, holding.Source);
        Assert.Null(holding.ExpiresAtUtc);
        Assert.Null(holding.PurchaseId);
        Assert.Equal(3, await verify.PurchaseTransactions.CountAsync(x => x.ShopItemId == tool));
        Assert.Equal(35, await verify.Wallets.Where(x => x.UserId == buyer).Select(x => x.Balance).SingleAsync());
    }

    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task SaleBatchLastSlotChargesOnlyOneBuyerAndLinksTheReceipt()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedRewardMatchAsync();
        var itemId = Guid.NewGuid();
        var clock = new FixedTimeProvider(Now);
        Guid batchId;
        await using (var db = scope.CreateDbContext())
        {
            db.ShopItems.Add(new ShopItem
            {
                ItemId = itemId, ItemName = "Limited outfit", Category = "CHARACTER_OUTFIT",
                Price = 60, IsActive = true, RequiredLevel = 1,
                CreatedAtUtc = Now.UtcDateTime, UpdatedAtUtc = Now.UtcDateTime
            });
            await db.SaveChangesAsync();
            var admin = new EconomyAdminService(db, clock);
            var schedule = new CreateShopSaleBatch(itemId, 1, Now.AddHours(1), Now.AddHours(2));
            var created = await admin.CreateSaleBatchAsync(seed.HostId, schedule, default);
            Assert.True(created.IsSuccess, created.Message);
            batchId = Assert.IsType<ShopSaleBatch>(created.Data).Id;

            var overlap = await admin.CreateSaleBatchAsync(seed.HostId, schedule with { EndsAtUtc = Now.AddHours(3) }, default);
            Assert.False(overlap.IsSuccess);
            var catalog = await new ShopCatalogService(db, clock).GetItemsAsync("CHARACTER_OUTFIT", 1, 100);
            Assert.Equal("UPCOMING", Assert.Single(catalog.Data!.Items, x => x.ItemId == itemId).SaleBatch!.State);
        }

        var attempts = new[]
        {
            (User: seed.HostId, Key: "sale-host"),
            (User: seed.PlayerId, Key: "sale-player")
        };
        async Task<ServiceResult<PurchaseResponse>> Buy(Guid user, string key, DateTimeOffset at,
            Guid? expectedBatch, bool legacyClient = false)
        {
            await using var db = scope.CreateDbContext();
            var json = JsonSerializer.Serialize(new { itemId, expectedPrice = 60, idempotencyKey = key });
            var request = JsonSerializer.Deserialize<PurchaseRequest>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            if (!legacyClient) request.ExpectedSaleBatchId = expectedBatch;
            return await new PurchaseService(db, new FixedTimeProvider(at)).PurchaseAsync(user, request);
        }

        Assert.Equal(ErrorCodes.ShopSaleNotOpen, (await Buy(seed.HostId, "too-early", Now, null, legacyClient: true)).ErrorCode);
        var unseenBatch = JsonSerializer.Deserialize<PurchaseRequest>(
            $$"""{"itemId":"{{itemId}}","idempotencyKey":"unseen-batch","expectedPrice":60,"expectedSaleBatchId":null}""",
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        await using (var db = scope.CreateDbContext())
        {
            var checkout = new PurchaseService(db, new FixedTimeProvider(Now.AddHours(1)));
            Assert.Equal(ErrorCodes.ShopSaleChanged, (await checkout.PurchaseAsync(seed.HostId, unseenBatch)).ErrorCode);
            Assert.Equal(100, (await db.Wallets.SingleAsync(x => x.UserId == seed.HostId)).Balance);
            Assert.Equal(0, (await db.ShopSaleBatches.SingleAsync(x => x.Id == batchId)).SoldCount);
        }
        Assert.Equal(ErrorCodes.ShopSaleChanged, (await Buy(seed.HostId, "stale-batch", Now.AddHours(1), Guid.NewGuid())).ErrorCode);
        var results = await Task.WhenAll(attempts.Select(x => Buy(x.User, x.Key, Now.AddHours(1), batchId)));
        Assert.Single(results, x => x.IsSuccess);
        Assert.Single(results, x => x.ErrorCode == ErrorCodes.ShopSoldOut);
        var winner = Array.FindIndex(results, x => x.IsSuccess);
        var buyer = attempts[winner];
        var other = attempts[1 - winner];
        var receiptId = results[winner].Data!.WalletTransactionId;
        var replay = await Buy(buyer.User, buyer.Key, Now.AddHours(3), batchId);
        Assert.True(replay.Data!.IsReplay);
        Assert.Equal(receiptId, replay.Data.WalletTransactionId);
        Assert.Equal(ErrorCodes.ShopSaleNotOpen, (await Buy(other.User, "too-late", Now.AddHours(2), batchId)).ErrorCode);

        await using var verify = scope.CreateDbContext();
        Assert.Equal(1, (await verify.ShopSaleBatches.SingleAsync(x => x.Id == batchId)).SoldCount);
        Assert.Equal(40, (await verify.Wallets.SingleAsync(x => x.UserId == buyer.User)).Balance);
        Assert.Equal(100, (await verify.Wallets.SingleAsync(x => x.UserId == other.User)).Balance);
        Assert.Equal(batchId, (await verify.PurchaseTransactions.SingleAsync(x => x.ShopItemId == itemId)).ShopSaleBatchId);
        Assert.Equal(buyer.User, (await verify.InventoryItems.SingleAsync(x => x.ShopItemId == itemId)).UserId);
        var soldCatalog = await new ShopCatalogService(verify, new FixedTimeProvider(Now.AddHours(1)))
            .GetItemsAsync("CHARACTER_OUTFIT", 1, 100);
        Assert.Equal("SOLD_OUT", Assert.Single(soldCatalog.Data!.Items, x => x.ItemId == itemId).SaleBatch!.State);

        PlayerController Player(Guid user) => new(new PlayerProfileService(verify), NullLogger<PlayerController>.Instance)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim(ClaimTypes.NameIdentifier, user.ToString())])) }
            }
        };
        var own = Assert.IsType<OkObjectResult>(await Player(buyer.User).WalletTransaction(receiptId, verify, default));
        Assert.Contains(batchId.ToString(), JsonSerializer.Serialize(own.Value));
        Assert.IsType<NotFoundObjectResult>(await Player(other.User).WalletTransaction(receiptId, verify, default));

        var endsEarly = Now.AddHours(1).AddMinutes(10);
        var adminEnding = new EconomyAdminService(verify, new FixedTimeProvider(endsEarly));
        Assert.True((await adminEnding.EndSaleBatchAsync(seed.HostId, batchId, new(true), default)).IsSuccess);
        Assert.False((await adminEnding.EndSaleBatchAsync(seed.HostId, batchId, new(false), default)).IsSuccess);
        var regularCatalog = await new ShopCatalogService(verify, new FixedTimeProvider(endsEarly))
            .GetItemsAsync(null, 1, 1, itemId: itemId);
        Assert.Null(Assert.Single(regularCatalog.Data!.Items).SaleBatch);
        Assert.Equal(ErrorCodes.ShopSaleChanged, (await Buy(other.User, "expired-offer", endsEarly, batchId)).ErrorCode);
        Assert.True((await Buy(other.User, "regular-after-sale", endsEarly, null)).IsSuccess);
        Assert.Equal(1, await verify.PurchaseTransactions.CountAsync(x => x.ShopSaleBatchId == batchId));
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
