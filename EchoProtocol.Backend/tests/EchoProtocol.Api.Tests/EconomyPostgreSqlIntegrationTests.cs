using System.Security.Claims;
using System.Text.Json;
using EchoProtocol.Api.Common;
using EchoProtocol.Api.Data.Telemetry;
using Microsoft.Extensions.DependencyInjection;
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
    [Theory, Trait("Category", "M4PostgreSqlIntegration")]
    [InlineData("missing", "PENDING", "TERMINAL_TELEMETRY_MISSING")]
    [InlineData("expired", "FAILED", "TERMINAL_TELEMETRY_MISSING")]
    [InlineData("gap", "PENDING", "PROFILE_STREAM_INCOMPLETE")]
    [InlineData("conflict", "FAILED", ErrorCodes.AIProfileLineageVersionConflict)]
    [InlineData("test", "INELIGIBLE", "")]
    [InlineData("invalid", "INVALID", "TERMINAL_TELEMETRY_CONFLICT")]
    [InlineData("ready", "COMPLETED", "")]
    public async Task ProfileWorkerChecksWholeMatchBeforeCommitting(string scenario, string expected, string reason)
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedRewardMatchAsync(testOnly: scenario == "test");
        await using var db = scope.CreateDbContext();
        var clock = new FixedTimeProvider(Now.AddMinutes(scenario == "expired" ? 1500 : 5));
        var events = CreateTeamTelemetry(seed.MatchId);
        if (scenario == "conflict")
        {
            var last = await db.MatchPlayerBindings.Where(b => b.MatchId == seed.MatchId)
                .OrderByDescending(b => b.UserId).Select(b => b.UserId).FirstAsync();
            db.PlayerAIProfiles.Add(CreateScenarioAIProfile(last, 50m));
        }
        db.MatchProfileProcessingJobs.Add(new MatchProfileProcessingJob
        {
            MatchId = seed.MatchId, NextAttemptAtUtc = Now.UtcDateTime, Attempts = 19
        });
        await db.SaveChangesAsync();

        await using var services = new ServiceCollection()
            .AddScoped(_ => scope.CreateDbContext())
            .AddSingleton<ITelemetryEventRepository>(new StaticTeamTelemetryRepository(scenario switch
            {
                "missing" or "expired" => events[..^1],
                "invalid" => [..events, events[^1]],
                "gap" => [events[0], events[^1]],
                _ => events
            }))
            .AddSingleton(CreateProfilePolicy()).AddSingleton(CreateTeamProfilePolicy())
            .AddScoped(sp => new ProfileTuningService(sp.GetRequiredService<EchoProtocol.Api.Data.AppDbContext>(),
                Options.Create(new PlayerAIProfileSettings()), Options.Create(new TeamProfileSettings()), clock))
            .BuildServiceProvider();
        using var worker = new MatchProfilePostProcessingWorker(services.GetRequiredService<IServiceScopeFactory>(),
            clock, NullLogger<MatchProfilePostProcessingWorker>.Instance);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await worker.StartAsync(timeout.Token);
        MatchProfileProcessingJob job;
        try
        {
            do
            {
                await Task.Delay(30, timeout.Token);
                job = await db.MatchProfileProcessingJobs.AsNoTracking().SingleAsync(timeout.Token);
            } while (job.Attempts == 19 || job.Status == "PROCESSING");
        }
        finally { await worker.StopAsync(CancellationToken.None); }

        Assert.Equal(reason, job.LastError);
        Assert.Equal(expected, job.Status);
        Assert.Null(job.LeaseExpiresAtUtc);
        Assert.Equal(scenario == "ready" ? 2 : 0, await db.MatchScores.CountAsync());
        Assert.Equal(scenario == "ready" ? 1 : 0, await db.TeamProfiles.CountAsync());
        Assert.Equal(scenario == "ready" ? 2 : scenario == "conflict" ? 1 : 0, await db.PlayerAIProfiles.CountAsync());
        var controller = new AdminController(new AdminQueryService(db), NullLogger<AdminController>.Instance);
        var response = await controller.ProfileJobs(new(), db, clock, default);
        var jobs = Assert.IsType<ApiResponse<AdminProfileJobsResponse>>(Assert.IsType<OkObjectResult>(response).Value).Data!;
        if (scenario is "ready" or "test") Assert.Empty(jobs.Items);
        else Assert.Equal(expected == "PENDING" ? "WAITING" : expected, Assert.Single(jobs.Items).Status);
        if (scenario == "ready")
        {
            await db.TeamProfiles.ExecuteUpdateAsync(u => u.SetProperty(t => t.ProcessingStatus, TeamProfileProcessingStatus.Invalid));
            var invalid = await controller.ProfileJobs(new() { Status = "invalid" }, db, clock, default);
            var historical = Assert.IsType<ApiResponse<AdminProfileJobsResponse>>(Assert.IsType<OkObjectResult>(invalid).Value).Data!;
            Assert.Equal("TEAM_PROFILE_INVALID", Assert.Single(historical.Items).LastError);

            await db.MatchProfileProcessingJobs.ExecuteUpdateAsync(u => u.SetProperty(j => j.Status, "FAILED"));
            var failed = await controller.ProfileJobs(new() { Reason = "PARTIAL_SCORES" }, db, clock, default);
            var partial = Assert.IsType<ApiResponse<AdminProfileJobsResponse>>(Assert.IsType<OkObjectResult>(failed).Value).Data!;
            Assert.Equal(seed.MatchId, Assert.Single(partial.Items).MatchId);
            var tuning = new ProfileTuningService(db, Options.Create(new PlayerAIProfileSettings()),
                Options.Create(new TeamProfileSettings()), clock);
            Assert.False((await tuning.RequeueAsync(seed.MatchId, default)).IsSuccess);
            Assert.Equal("FAILED", (await db.MatchProfileProcessingJobs.AsNoTracking().SingleAsync()).Status);
        }
        if (expected == "PENDING")
        {
            Assert.True(job.NextAttemptAtUtc > clock.GetUtcNow().UtcDateTime);
            var early = await controller.ProfileJobs(new() { Status = "waiting" }, db, new FixedTimeProvider(Now.AddMinutes(4)), default);
            Assert.Empty(Assert.IsType<ApiResponse<AdminProfileJobsResponse>>(Assert.IsType<OkObjectResult>(early).Value).Data!.Items);
        }
    }

    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task AdminProfileJobsListsOnlyFailuresAndExpiredClaimsWithAccuratePagination()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedRewardMatchAsync();
        await using var db = scope.CreateDbContext();
        var expiredId = Guid.NewGuid();
        var otherId = Guid.NewGuid();
        db.MatchProfileProcessingJobs.AddRange(
            new MatchProfileProcessingJob { MatchId = otherId, Status = "FAILED", Attempts = 21,
                LastError = "DbUpdateException", NextAttemptAtUtc = Now.UtcDateTime },
            new MatchProfileProcessingJob { MatchId = seed.MatchId, Status = "FAILED", Attempts = 20,
                LastError = "TERMINAL_TELEMETRY_MISSING", NextAttemptAtUtc = Now.UtcDateTime },
            new MatchProfileProcessingJob { MatchId = expiredId, Status = "PROCESSING", Attempts = 3,
                LeaseExpiresAtUtc = Now.AddMinutes(-1).UtcDateTime, NextAttemptAtUtc = Now.UtcDateTime },
            new MatchProfileProcessingJob { MatchId = Guid.NewGuid(), Status = "PROCESSING", Attempts = 2,
                LeaseExpiresAtUtc = Now.AddMinutes(1).UtcDateTime, NextAttemptAtUtc = Now.UtcDateTime },
            new MatchProfileProcessingJob { MatchId = Guid.NewGuid(), Status = "PENDING", Attempts = 1, NextAttemptAtUtc = Now.UtcDateTime });
        await db.SaveChangesAsync();
        var controller = new AdminController(new AdminQueryService(db), NullLogger<AdminController>.Instance);
        var clock = new FixedTimeProvider(Now);
        var summary = (await new AdminDashboardService(db, clock).GetAsync(default)).ProfileProcessing;
        Assert.Equal(new AdminProfileProcessingSummary(1, 2, 1, 2), summary);
        var failed = await controller.ProfileJobs(new AdminProfileJobsQuery { Status = "failed" }, db, clock, default);
        var failedJobs = Assert.IsType<ApiResponse<AdminProfileJobsResponse>>(Assert.IsType<OkObjectResult>(failed).Value).Data!;
        Assert.Equal(summary.Failed, failedJobs.TotalItems);
        Assert.Equal(new[] { seed.MatchId, otherId }.Order(), failedJobs.Items.Select(job => job.MatchId).Order());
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
        Assert.Equal(expiredId, expiredJob.MatchId);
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

        foreach (var code in new[] { "MATCH_OR_TELEMETRY_PENDING", "AI_PROFILE_APPLY_CONFLICT",
            "AI_PROFILE_SOURCE_INVALID", "PostgresException" })
        {
            await db.MatchProfileProcessingJobs.Where(job => job.MatchId == otherId)
                .ExecuteUpdateAsync(update => update.SetProperty(job => job.LastError, code));
            var response = await controller.ProfileJobs(new AdminProfileJobsQuery { Reason = code }, db, clock, default);
            var jobs = Assert.IsType<ApiResponse<AdminProfileJobsResponse>>(Assert.IsType<OkObjectResult>(response).Value).Data!;
            Assert.Contains(code, jobs.Reasons);
            Assert.DoesNotContain("other", jobs.Reasons);
            Assert.Equal(otherId, Assert.Single(jobs.Items).MatchId);
        }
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
    public async Task FinanceCountsDistinctWalletsBeforeLimitingAndExcludesPastBuyers()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedRewardMatchAsync();
        await using var db = scope.CreateDbContext();
        var now = Now.UtcDateTime;
        var past = Now.AddDays(-10);
        var item = new ShopItem
        {
            ItemId = Guid.NewGuid(), ItemName = "Earlier purchase", Category = "CHARACTER",
            Price = 0, RequiredLevel = 1, IsActive = true,
            CreatedAtUtc = past.UtcDateTime, UpdatedAtUtc = past.UtcDateTime
        };
        db.ShopItems.Add(item);
        await db.SaveChangesAsync();
        var purchase = await new PurchaseService(db, new FixedTimeProvider(past)).PurchaseAsync(seed.HostId,
            new PurchaseRequest { ItemId = item.ItemId, ExpectedPrice = 0, IdempotencyKey = "prior-purchase" });
        Assert.True(purchase.IsSuccess, purchase.Message);

        void Credit(Wallet wallet, int amount)
        {
            db.WalletTransactions.Add(new WalletTransaction
            {
                Id = Guid.NewGuid(), WalletId = wallet.Id, Type = WalletTransactionType.PAYMENT_FULFILLMENT,
                Amount = amount, BalanceBefore = wallet.Balance, BalanceAfter = wallet.Balance + amount,
                ReferenceId = Guid.NewGuid(), CreatedAtUtc = now
            });
            wallet.Balance += amount;
        }
        Credit(await db.Wallets.SingleAsync(w => w.UserId == seed.HostId), 70);
        var ids = Enumerable.Range(1, 21).Select(i => Guid.Parse($"00000000-0000-0000-0000-{i:D12}")).ToArray();
        foreach (var id in ids)
        {
            var name = "payer" + id.ToString("N")[^2..];
            db.Users.Add(new User { Id = id, Username = name, Email = name + "@example.invalid",
                PasswordHash = "fixture", Role = UserRole.PLAYER, Status = UserStatus.ACTIVE,
                CreatedAt = past.UtcDateTime, UpdatedAt = now });
            var wallet = new Wallet { Id = Guid.NewGuid(), UserId = id, UpdatedAt = now };
            db.Wallets.Add(wallet);
            Credit(wallet, 20);
            Credit(wallet, 30);
        }
        await db.SaveChangesAsync();
        async Task<JsonElement> Report(Guid? userId) =>
            JsonSerializer.SerializeToElement(await AdminFinanceReport.GetAsync(db, now, 7, userId, default));

        var all = await Report(null);
        Assert.Equal(21, all.GetProperty("withoutPurchaseCount").GetInt32());
        var rows = all.GetProperty("withoutPurchase").EnumerateArray().ToArray();
        Assert.Equal(ids.Take(20), rows.Select(row => row.GetProperty("UserId").GetGuid()));
        Assert.All(rows, row =>
        {
            Assert.Equal(50, row.GetProperty("CreditsAdded").GetInt64());
            Assert.False(row.TryGetProperty("Total", out _));
        });
        Assert.Equal(0, (await Report(seed.HostId)).GetProperty("withoutPurchaseCount").GetInt32());
        Assert.Equal(1, (await Report(ids.Last())).GetProperty("withoutPurchaseCount").GetInt32());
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
        unpaid.CreatedAtUtc = paidAt;
        var failed = Order(seed.PlayerId, "finance-failed", 20000, 500, PaymentOrderStatus.FAILED);
        failed.CreatedAtUtc = paidAt;
        var from = now.AddHours(7).Date.AddDays(-6).AddHours(-7);
        var beforeRange = Order(seed.PlayerId, "finance-before-range", 40000, 900, PaymentOrderStatus.PAID);
        beforeRange.PaidAtUtc = from.AddSeconds(-1);
        var item = new ShopItem { ItemId = Guid.NewGuid(), ItemName = "Shop report item", Category = "CHARACTER",
            Price = 25, RequiredLevel = 1, IsActive = true, CreatedAtUtc = paidAt, UpdatedAtUtc = paidAt };
        db.PaymentOrders.AddRange(credited, pending, unpaid, failed, beforeRange);
        db.ShopItems.Add(item);
        await db.SaveChangesAsync();
        var clock = new FixedTimeProvider(Now);
        var fulfillment = new PaymentFulfillmentService(db, Options.Create(new PaymentCatalogSettings()), clock);
        var grant = await fulfillment.FulfillAsync(credited.PaymentOrderId);
        Assert.True(grant.IsSuccess, grant.Message);
        Assert.True((await fulfillment.FulfillAsync(credited.PaymentOrderId)).IsSuccess);
        var purchase = await new PurchaseService(db, clock).PurchaseAsync(seed.HostId,
            new PurchaseRequest { ItemId = item.ItemId, IdempotencyKey = "finance-purchase", ExpectedPrice = 25 });
        Assert.True(purchase.IsSuccess, purchase.Message);
        var rejectedPurchase = await new PurchaseService(db, clock).PurchaseAsync(seed.PlayerId,
            new PurchaseRequest { ItemId = item.ItemId, IdempotencyKey = "finance-wrong-price", ExpectedPrice = 24 });
        Assert.False(rejectedPurchase.IsSuccess);
        item.Price = 100;
        item.IsActive = false;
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

        var report = JsonSerializer.SerializeToElement(await AdminFinanceReport.GetAsync(db, now, 7, null, default, details: true));
        Assert.Equal(from, report.GetProperty("FromUtc").GetDateTime());
        var total = Assert.Single(report.GetProperty("paidTotals").EnumerateArray());
        Assert.Equal(50000m, total.GetProperty("Amount").GetDecimal());
        Assert.Equal(2, total.GetProperty("Orders").GetInt32());
        Assert.Equal(500, report.GetProperty("creditsAdded").GetInt64());
        Assert.Equal(25, report.GetProperty("creditsSpent").GetInt64());
        Assert.Equal(1, report.GetProperty("awaitingCreditsCount").GetInt32());
        Assert.Equal(seed.PlayerId, Assert.Single(report.GetProperty("withoutPurchase").EnumerateArray()).GetProperty("UserId").GetGuid());
        var topItem = Assert.Single(report.GetProperty("topItems").EnumerateArray());
        Assert.Equal(item.ItemId, topItem.GetProperty("ItemId").GetGuid());
        Assert.Equal("CHARACTER", topItem.GetProperty("Category").GetString());
        Assert.Equal(25, topItem.GetProperty("CreditsSpent").GetInt64());
        var detailReport = report.GetProperty("detail");
        var creditTime = detailReport.GetProperty("creditPostingTime");
        Assert.Equal(1, creditTime.GetProperty("Samples").GetInt32());
        Assert.Equal(60d, creditTime.GetProperty("AverageSeconds").GetDouble());
        var paymentSuccess = detailReport.GetProperty("paymentSuccess");
        Assert.Equal(0, paymentSuccess.GetProperty("Successful").GetInt32());
        Assert.Equal(1, paymentSuccess.GetProperty("Resolved").GetInt32());
        var day = Assert.Single(detailReport.GetProperty("paidByDay").EnumerateArray());
        Assert.Equal(now.AddHours(7).Date, day.GetProperty("Day").GetDateTime().Date);
        Assert.Equal(50000m, day.GetProperty("Amount").GetDecimal());
        Assert.Equal(new[] { "FAILED", "PENDING_PAYMENT" },
            detailReport.GetProperty("paymentStatuses").EnumerateArray().Select(row => row.GetProperty("Status").GetString()!).Order().ToArray());
        var wallet = detailReport.GetProperty("walletByDay").EnumerateArray().ToArray();
        Assert.Equal(540, wallet.Sum(row => row.GetProperty("Inflow").GetInt64()));
        Assert.Equal(25, wallet.Sum(row => row.GetProperty("Outflow").GetInt64()));
        Assert.Equal(await db.Wallets.SumAsync(row => (long)row.Balance), detailReport.GetProperty("walletBalance").GetInt64());

        var empty = JsonSerializer.SerializeToElement(await AdminFinanceReport.GetAsync(db, now, 7, Guid.NewGuid(), default, details: true));
        Assert.Empty(empty.GetProperty("paidTotals").EnumerateArray());
        Assert.Equal(0, empty.GetProperty("purchaseCount").GetInt32());
        Assert.Empty(empty.GetProperty("detail").GetProperty("walletByDay").EnumerateArray());
        Assert.Equal(0, empty.GetProperty("detail").GetProperty("creditPostingTime").GetProperty("Samples").GetInt32());
        Assert.Equal(JsonValueKind.Null, empty.GetProperty("detail").GetProperty("creditPostingTime").GetProperty("AverageSeconds").ValueKind);

        var immediate = Order(seed.PlayerId, "finance-immediate", 10000, 250, PaymentOrderStatus.PAID);
        immediate.PaidAtUtc = now;
        var creditedLater = Order(seed.PlayerId, "finance-credited-later", 10000, 250, PaymentOrderStatus.PAID);
        db.PaymentOrders.AddRange(immediate, creditedLater);
        await db.SaveChangesAsync();
        Assert.True((await fulfillment.FulfillAsync(immediate.PaymentOrderId)).IsSuccess);
        Assert.True((await fulfillment.FulfillAsync(beforeRange.PaymentOrderId)).IsSuccess);
        var later = new PaymentFulfillmentService(db, Options.Create(new PaymentCatalogSettings()),
            new FixedTimeProvider(Now.AddSeconds(1)));
        Assert.True((await later.FulfillAsync(creditedLater.PaymentOrderId)).IsSuccess);
        immediate.CreatedAtUtc = paidAt;
        pending.CreatedAtUtc = pending.PaidAtUtc!.Value;
        await db.SaveChangesAsync();
        var playerReport = JsonSerializer.SerializeToElement(
            await AdminFinanceReport.GetAsync(db, now, 7, seed.PlayerId, default, details: true));
        var playerDetail = playerReport.GetProperty("detail");
        Assert.Equal(1, playerDetail.GetProperty("paymentSuccess").GetProperty("Successful").GetInt32());
        Assert.Equal(2, playerDetail.GetProperty("paymentSuccess").GetProperty("Resolved").GetInt32());
        var allPayments = JsonSerializer.SerializeToElement(
            await AdminFinanceReport.GetAsync(db, now, 7, null, default, details: true));
        Assert.Equal(2, allPayments.GetProperty("detail").GetProperty("paymentSuccess").GetProperty("Successful").GetInt32());
        Assert.Equal(3, allPayments.GetProperty("detail").GetProperty("paymentSuccess").GetProperty("Resolved").GetInt32());
        var playerCreditTime = playerDetail.GetProperty("creditPostingTime");
        Assert.Equal(2, playerCreditTime.GetProperty("Samples").GetInt32());
        Assert.Equal(30d, playerCreditTime.GetProperty("AverageSeconds").GetDouble());

        var freeItems = Enumerable.Range(1, 8).Select(index => new ShopItem
        {
            ItemId = Guid.NewGuid(), ItemName = $"Free item {index}", Category = "CHARACTER",
            Price = 0, RequiredLevel = 1, IsActive = true, CreatedAtUtc = paidAt, UpdatedAtUtc = paidAt
        }).ToArray();
        db.ShopItems.AddRange(freeItems);
        await db.SaveChangesAsync();
        foreach (var freeItem in freeItems)
        {
            var freePurchase = await new PurchaseService(db, clock).PurchaseAsync(seed.HostId,
                new PurchaseRequest { ItemId = freeItem.ItemId, IdempotencyKey = $"finance-{freeItem.ItemId:N}", ExpectedPrice = 0 });
            Assert.True(freePurchase.IsSuccess, freePurchase.Message);
        }
        var fullReport = JsonSerializer.SerializeToElement(await AdminFinanceReport.GetAsync(db, now, 7, null, default, details: true));
        Assert.Equal(8, fullReport.GetProperty("topItems").GetArrayLength());
        var perItem = fullReport.GetProperty("itemSpending").EnumerateArray().ToArray();
        Assert.Equal(9, perItem.Length);
        Assert.Equal(25, perItem.Single(row => row.GetProperty("ItemId").GetGuid() == item.ItemId)
            .GetProperty("CreditsSpent").GetInt64());
        Assert.Equal(8, perItem.Count(row => row.GetProperty("CreditsSpent").GetInt64() == 0));
        Assert.Equal(0, fullReport.GetProperty("rentalCreditsSpent").GetInt64());
        var overview = JsonSerializer.SerializeToElement(await AdminFinanceReport.GetAsync(db, now, 7, null, default));
        Assert.Equal(8, overview.GetProperty("topItems").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, overview.GetProperty("itemSpending").ValueKind);
    }

    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task AdminItemUsageCountsEffectivePlayerEntitlementsAndSavedLoadouts()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var players = await scope.SeedRewardMatchAsync();
        var staff = await scope.SeedMatchAsync();
        await using var db = scope.CreateDbContext();
        var now = Now.UtcDateTime;
        (await db.Users.SingleAsync(user => user.Id == staff.HostId)).Role = UserRole.ADMIN;
        (await db.Users.SingleAsync(user => user.Id == players.PlayerId)).Status = UserStatus.LOCKED;

        ShopItem Item(string name, string category, bool listed = true) => new()
        {
            ItemId = Guid.NewGuid(), ItemName = name, Category = category, Price = 30, RequiredLevel = 1,
            IsActive = listed, CreatedAtUtc = now.AddDays(-2), UpdatedAtUtc = now
        };
        var permanent = Item("Retired character", "CHARACTER", listed: false);
        var rented = Item("Rental tool", "TEAM_TOOL");
        var revoked = Item("Granted character", "CHARACTER");
        var unowned = Item("Unowned pet", "PET");
        db.ShopItems.AddRange(permanent, rented, revoked, unowned);

        void Hold(Guid user, ShopItem item, InventoryAcquisitionSource source,
            string? slot = null, DateTime? expires = null)
        {
            var holdingId = Guid.NewGuid();
            db.InventoryItems.Add(new InventoryItem
            {
                InventoryItemId = holdingId, UserId = user, ShopItemId = item.ItemId, Source = source,
                AcquiredAtUtc = now.AddDays(-1), ExpiresAtUtc = expires
            });
            if (slot != null)
                db.PlayerLoadoutItems.Add(new PlayerLoadoutItem { UserId = user, SlotId = slot,
                    InventoryItemId = holdingId, EquippedAtUtc = now.AddHours(-1), UpdatedAtUtc = now.AddHours(-1) });
        }
        Hold(players.HostId, permanent, InventoryAcquisitionSource.PURCHASE, "CHARACTER");
        Hold(players.PlayerId, permanent, InventoryAcquisitionSource.PAYMENT);
        Hold(staff.HostId, permanent, InventoryAcquisitionSource.ADMIN_GRANT, "CHARACTER");
        Hold(players.HostId, rented, InventoryAcquisitionSource.PURCHASE, "TEAM_TOOL_1", now);
        Hold(players.PlayerId, rented, InventoryAcquisitionSource.PURCHASE, "TEAM_TOOL_2", now.AddHours(1));
        Hold(players.PlayerId, revoked, InventoryAcquisitionSource.ADMIN_GRANT, "CHARACTER");
        await db.SaveChangesAsync();

        async Task<JsonElement> ReadUsage(DateTimeOffset time)
        {
            var report = await new EconomyAdminService(db, new FixedTimeProvider(time))
                .GetAsync(staff.HostId, default, includeItemUsage: true);
            return JsonSerializer.SerializeToElement(report.Data).GetProperty("ItemUsage");
        }

        static void AssertUsage(JsonElement stats, ShopItem item, int holders, int equipped)
        {
            var row = stats.GetProperty(item.ItemId.ToString());
            Assert.Equal(holders, row.GetProperty("Holders").GetInt32());
            Assert.Equal(equipped, row.GetProperty("Equipped").GetInt32());
        }

        var current = await ReadUsage(Now);
        AssertUsage(current, permanent, holders: 2, equipped: 1);
        AssertUsage(current, rented, holders: 1, equipped: 0);
        AssertUsage(current, revoked, holders: 1, equipped: 1);
        Assert.False(current.TryGetProperty(unowned.ItemId.ToString(), out _));

        var beforeExpiry = await ReadUsage(Now.AddSeconds(-1));
        AssertUsage(beforeExpiry, rented, holders: 2, equipped: 1);
        var service = new EconomyAdminService(db, new FixedTimeProvider(Now));
        var change = await service.ChangeInventoryGrantAsync(staff.HostId, players.PlayerId,
            new ChangeInventoryGrant(revoked.ItemId, false, "Revoke the fixture entitlement."), default);
        Assert.True(change.IsSuccess, change.Message);
        Assert.False((await ReadUsage(Now)).TryGetProperty(revoked.ItemId.ToString(), out _));
        var defaultReport = await service.GetAsync(staff.HostId, default);
        Assert.Equal(JsonValueKind.Null, JsonSerializer.SerializeToElement(defaultReport.Data).GetProperty("ItemUsage").ValueKind);
    }

    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task AdminRewardAuditSeparatesMissingReceiptsFromPendingAndCountsRecordedXp()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var exploration = await scope.SeedRewardMatchAsync(mapId: "SciFi");
        var partial = await scope.SeedRewardMatchAsync(mapId: "SciFi");
        var purge = await scope.SeedRewardMatchAsync(mapId: "Scene_B", difficulty: "HARD");
        var pending = await scope.SeedRewardMatchAsync(mapId: "Scene_A");
        var qa = await scope.SeedRewardMatchAsync(testOnly: true);
        await using var db = scope.CreateDbContext();
        var now = Now.UtcDateTime;

        async Task Settle(MatchSeed seed, params (Guid UserId, int Credits, long Xp, string Progression, DateTime Processed)[] receipts)
        {
            var result = await db.MatchResults.SingleAsync(result => result.MatchId == seed.MatchId);
            result.RewardStatus = MatchRewardStatus.Completed;
            foreach (var receipt in receipts)
            {
                var walletId = await db.Wallets.Where(wallet => wallet.UserId == receipt.UserId).Select(wallet => wallet.Id).SingleAsync();
                db.MatchRewardGrants.Add(new MatchRewardGrant
                {
                    Id = Guid.NewGuid(), MatchId = seed.MatchId, UserId = receipt.UserId, WalletId = walletId,
                    CurrencyAmount = receipt.Credits, ExperiencePointsAwarded = receipt.Xp, PolicyVersion = "REWARD_V1",
                    ProgressionPolicyVersion = receipt.Progression, ProcessedAtUtc = receipt.Processed
                });
            }
        }
        await Settle(exploration, (exploration.HostId, 0, 0, "PROGRESSION_V1", now),
            (exploration.PlayerId, 70, 40, "PROGRESSION_V1", now));
        await Settle(partial, (partial.HostId, 30, 0, "LEGACY_UNVERSIONED", now),
            (partial.PlayerId, 500, 500, "PROGRESSION_V1", now.AddSeconds(1)));
        await Settle(purge, (purge.HostId, 20, 70, "PROGRESSION_V1", now),
            (purge.PlayerId, 30, 90, "PROGRESSION_V1", now));
        await Settle(qa, (qa.HostId, 0, 30, "TEST_ONLY_NO_PROGRESS_V1", now));
        foreach (var userId in new[] { exploration.PlayerId, partial.PlayerId, qa.HostId })
        {
            var reward = db.MatchRewardGrants.Local.Single(row => row.UserId == userId);
            reward.LevelBefore = 2;
            reward.LevelAfter = 4;
        }
        AdminExperienceGrant AdminGrant(Guid userId) => new()
        {
            Id = Guid.NewGuid(), UserId = userId, AdminUserId = exploration.HostId,
            Amount = 100, ExperienceBefore = 200, ExperienceAfter = 300,
            LevelBefore = 3, LevelAfter = 4, Reason = "Progression report fixture", CreatedAtUtc = now
        };
        db.AdminExperienceGrants.AddRange(AdminGrant(exploration.PlayerId), AdminGrant(exploration.PlayerId), AdminGrant(purge.PlayerId));
        db.ProgressionCosmeticGrants.AddRange(
            new ProgressionCosmeticGrant { UserId = exploration.PlayerId, RewardKey = "level15_badge", GrantedAtUtc = now },
            new ProgressionCosmeticGrant { UserId = purge.PlayerId, RewardKey = "level15_badge", GrantedAtUtc = now.AddDays(-31) },
            new ProgressionCosmeticGrant { UserId = partial.PlayerId, RewardKey = "level20_frame", GrantedAtUtc = now.AddSeconds(1) });
        await db.SaveChangesAsync();

        var service = new EconomyAdminService(db, new FixedTimeProvider(Now));
        var data = JsonSerializer.SerializeToElement((await service.GetAsync(exploration.HostId, default, includeRewardAudit: true)).Data);
        var audit = data.GetProperty("RewardAudit");
        Assert.Equal(2, audit.GetProperty("Complete").GetInt32());
        Assert.Equal(1, audit.GetProperty("Pending").GetInt32());
        Assert.Equal(1, audit.GetProperty("Missing").GetInt32());
        var missing = Assert.Single(audit.GetProperty("MissingMatches").EnumerateArray());
        Assert.Equal(partial.MatchId, missing.GetProperty("MatchId").GetGuid());
        Assert.Equal(2, missing.GetProperty("Expected").GetInt32());
        Assert.Equal(1, missing.GetProperty("Received").GetInt32());
        Assert.NotEqual(pending.MatchId, missing.GetProperty("MatchId").GetGuid());
        Assert.Equal(200, audit.GetProperty("Experience").GetInt64());
        Assert.Equal(4, audit.GetProperty("XpSamples").GetInt32());
        var groups = audit.GetProperty("Groups").EnumerateArray().ToArray();
        Assert.Equal(2, groups.Length);
        var sciFiRow = Assert.Single(groups, row => row.GetProperty("MapId").GetString() == "SciFi");
        Assert.Equal("EXPEDITION", sciFiRow.GetProperty("Mode").GetString());
        Assert.Equal(100, sciFiRow.GetProperty("Credits").GetInt64());
        Assert.Equal(3, sciFiRow.GetProperty("Receipts").GetInt32());
        Assert.Equal(2, sciFiRow.GetProperty("XpSamples").GetInt32());
        var purgeRow = Assert.Single(groups, row => row.GetProperty("Mode").GetString() == "PURGE");
        Assert.Equal("HARD", purgeRow.GetProperty("Difficulty").GetString());
        Assert.Equal(50, purgeRow.GetProperty("Credits").GetInt64());

        var progression = audit.GetProperty("Progression");
        var experience = progression.GetProperty("experienceTotals");
        Assert.Equal(200, experience.GetProperty("Gameplay").GetInt64());
        Assert.Equal(300, experience.GetProperty("Admin").GetInt64());
        var milestones = progression.GetProperty("milestones").EnumerateArray()
            .ToDictionary(row => row.GetProperty("Level").GetInt32());
        Assert.Equal(new[] { 3, 4 }, milestones.Keys);
        Assert.Equal(1, milestones[3].GetProperty("Players").GetInt32());
        Assert.Equal(2, milestones[4].GetProperty("Players").GetInt32());
        Assert.Equal(1, milestones[4].GetProperty("MatchPlayers").GetInt32());
        Assert.Equal(2, milestones[4].GetProperty("AdminPlayers").GetInt32());
        var cosmetic = Assert.Single(progression.GetProperty("cosmetics").EnumerateArray());
        Assert.Equal("Dấu ấn thám hiểm", cosmetic.GetProperty("Name").GetString());
        Assert.Equal(1, cosmetic.GetProperty("InPeriod").GetInt32());
        Assert.Equal(2, cosmetic.GetProperty("Received").GetInt32());

        var later = new EconomyAdminService(db, new FixedTimeProvider(Now.AddDays(31)));
        var outside = JsonSerializer.SerializeToElement((await later.GetAsync(exploration.HostId, default, includeRewardAudit: true)).Data)
            .GetProperty("RewardAudit");
        Assert.Empty(outside.GetProperty("Groups").EnumerateArray());
        Assert.Equal(0, outside.GetProperty("XpSamples").GetInt32());
        Assert.Equal(0, outside.GetProperty("Missing").GetInt32());
        Assert.Empty(outside.GetProperty("Progression").GetProperty("milestones").EnumerateArray());
    }

    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task ProgressionExperienceTotalsIncludeRecordsBeyondWalletAndEventSampleLimits()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedRewardMatchAsync(mapId: "SciFi");
        var demo = await scope.SeedRewardMatchAsync(mapId: "SciFi", matchPurpose: "PRODUCTION");
        await using var db = scope.CreateDbContext();
        var now = Now.UtcDateTime;
        var cutoff = now.AddDays(-30);
        var demoResult = await db.MatchResults.SingleAsync(row => row.MatchId == demo.MatchId);
        demoResult.Eligibility = "DEMO_REWARDED_V1";
        demoResult.RewardStatus = MatchRewardStatus.Completed;
        var demoWalletId = await db.Wallets.Where(row => row.UserId == demo.PlayerId).Select(row => row.Id).SingleAsync();
        db.MatchRewardGrants.Add(new MatchRewardGrant
        {
            Id = Guid.NewGuid(), UserId = demo.PlayerId, MatchId = demo.MatchId, WalletId = demoWalletId,
            ExperiencePointsAwarded = 18, PolicyVersion = "REWARD_V1", ProgressionPolicyVersion = "PROGRESSION_V1",
            ProcessedAtUtc = now
        });
        var result = await db.MatchResults.SingleAsync(row => row.MatchId == seed.MatchId);
        result.RewardStatus = MatchRewardStatus.Completed;
        var wallet = await db.Wallets.SingleAsync(row => row.UserId == seed.PlayerId);
        wallet.UpdatedAt = now.AddDays(-1);
        var sampledWallet = await db.Wallets.SingleAsync(row => row.UserId == seed.HostId);
        sampledWallet.UpdatedAt = now.AddSeconds(1);
        db.MatchRewardGrants.Add(new MatchRewardGrant
        {
            Id = Guid.NewGuid(), UserId = seed.PlayerId, MatchId = seed.MatchId, WalletId = wallet.Id,
            ExperiencePointsAwarded = 42, PolicyVersion = "REWARD_V1", ProgressionPolicyVersion = "PROGRESSION_V1",
            ProcessedAtUtc = now
        });
        AdminExperienceGrant Grant(DateTime time, int amount) => new()
        {
            Id = Guid.NewGuid(), AdminUserId = seed.HostId, UserId = seed.PlayerId, Amount = amount,
            ExperienceAfter = amount, LevelBefore = 1, LevelAfter = 1, Reason = "XP report fixture", CreatedAtUtc = time
        };
        db.AdminExperienceGrants.AddRange(Grant(cutoff, 7), Grant(cutoff.AddSeconds(-1), 50), Grant(now.AddSeconds(1), 100));
        await db.SaveChangesAsync();

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            WITH added AS (
                INSERT INTO "Users" ("Id", "Email", "Username", "PasswordHash", "Role", "Status", "CreatedAt", "UpdatedAt")
                SELECT gen_random_uuid(), 'xp-fixture-' || seq || '@example.test', 'xp-fixture-' || seq, 'fixture',
                    'PLAYER', 'ACTIVE', {now}, {now}
                FROM generate_series(1, 2000) AS seq
                RETURNING "Id"
            )
            INSERT INTO "Wallets" ("Id", "UserId", "Balance", "UpdatedAt")
            SELECT gen_random_uuid(), "Id", 0, {now} FROM added
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "AdminExperienceGrants" ("Id", "UserId", "AdminUserId", "Amount", "ExperienceBefore",
                "ExperienceAfter", "LevelBefore", "LevelAfter", "Reason", "CreatedAtUtc")
            SELECT gen_random_uuid(), {seed.HostId}, {seed.HostId}, 1, 0, 1, 1, 1, 'XP report fixture', {now}
            FROM generate_series(1, 20001)
            """);

        var service = new EconomyAdminService(db, new FixedTimeProvider(Now));
        var data = JsonSerializer.SerializeToElement((await service.GetAsync(seed.HostId, default, includeRewardAudit: true)).Data);
        var sampled = data.GetProperty("WalletTelemetry");
        Assert.True(sampled.GetProperty("PlayersTruncated").GetBoolean());
        var sampledXp = sampled.GetProperty("ExperienceSources");
        Assert.True(sampledXp.GetProperty("AdminTruncated").GetBoolean());
        Assert.Equal(20000, sampledXp.GetProperty("Admin").GetInt64());
        Assert.Equal(0, sampledXp.GetProperty("Gameplay").GetInt64());

        var totals = data.GetProperty("RewardAudit").GetProperty("Progression").GetProperty("experienceTotals");
        Assert.Equal(60, totals.GetProperty("Gameplay").GetInt64());
        var rewardAudit = data.GetProperty("RewardAudit");
        Assert.Equal(42, rewardAudit.GetProperty("Experience").GetInt64());
        Assert.Equal(1, rewardAudit.GetProperty("XpSamples").GetInt32());
        Assert.Equal(20008, totals.GetProperty("Admin").GetInt64());
    }

    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task FinanceRanksConfirmedTopUpPackagesAndClassifiesPayersAcrossPeriods()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedMatchAsync();
        await using var db = scope.CreateDbContext();
        var firstPayer = seed.PlayerId;
        var returningPayer = seed.HostId;
        var now = Now.UtcDateTime;
        var from = now.AddHours(7).Date.AddDays(-6).AddHours(-7);

        PaymentOrder Order(Guid user, string reference, DateTime time, int? credits, PaymentOrderStatus status)
        {
            var id = Guid.NewGuid();
            return new PaymentOrder
            {
                PaymentOrderId = id, UserId = user, Provider = "PAYOS", Purpose = "WALLET_CREDIT",
                ProviderOrderId = id.ToString("N"),
                ProviderTransactionId = status == PaymentOrderStatus.PAID ? id.ToString("N") : null,
                ProductReference = reference, Amount = 25000, Currency = "VND", WalletCreditAmount = credits,
                FulfillmentKind = credits.HasValue ? PaymentFulfillmentKind.WALLET_CREDIT : null,
                Status = status, IdempotencyKey = id.ToString("N"), RequestFingerprint = new string('c', 64),
                CreatedAtUtc = time.AddMinutes(-5), UpdatedAtUtc = time,
                PaidAtUtc = status == PaymentOrderStatus.PAID ? time : null
            };
        }

        const string legacy = "WALLET_COIN_250";
        const string changed = "HISTORICAL_PACK";
        var user = await db.Users.SingleAsync(user => user.Id == firstPayer);
        user.CreatedAt = from.AddHours(-26);
        var usdOrder = Order(firstPayer, changed, from.AddMinutes(1), 500, PaymentOrderStatus.PAID);
        usdOrder.Currency = "USD";
        usdOrder.Amount = 10;
        db.PaymentOrders.AddRange(
            Order(firstPayer, legacy, from.AddDays(-1), null, PaymentOrderStatus.FAILED),
            Order(returningPayer, changed, from.AddSeconds(-1), 300, PaymentOrderStatus.PAID),
            Order(firstPayer, changed, from, 400, PaymentOrderStatus.PAID),
            usdOrder,
            Order(firstPayer, changed, from.AddMinutes(2), 900, PaymentOrderStatus.PENDING_PAYMENT),
            Order(returningPayer, legacy, now.AddMinutes(-2), null, PaymentOrderStatus.PAID),
            Order(returningPayer, legacy, now, null, PaymentOrderStatus.PAID),
            Order(returningPayer, legacy, now.AddSeconds(1), null, PaymentOrderStatus.PAID));
        await db.SaveChangesAsync();

        async Task<JsonElement> Activity(Guid? userId)
        {
            var report = await AdminFinanceReport.GetAsync(db, now, 7, userId, default, details: true);
            return JsonSerializer.SerializeToElement(report);
        }

        var all = await Activity(null);
        var totals = all.GetProperty("paidTotals").EnumerateArray().ToDictionary(row => row.GetProperty("Currency").GetString()!);
        Assert.Equal(75000m, totals["VND"].GetProperty("Amount").GetDecimal());
        Assert.Equal(3, totals["VND"].GetProperty("Orders").GetInt32());
        Assert.Equal(2, totals["VND"].GetProperty("Payers").GetInt32());
        Assert.Equal(10m, totals["USD"].GetProperty("Amount").GetDecimal());
        Assert.Equal(1, totals["USD"].GetProperty("Payers").GetInt32());
        var activity = all.GetProperty("detail").GetProperty("topUpActivity");
        var repeatTime = activity.GetProperty("RepeatTopUpTime");
        Assert.Equal(3, repeatTime.GetProperty("Samples").GetInt64());
        Assert.Equal(((now - from).TotalSeconds + 61) / 3, repeatTime.GetProperty("AverageSeconds").GetDouble());
        var playerTotals = activity.GetProperty("PayerTopUps").EnumerateArray()
            .ToDictionary(row => (row.GetProperty("UserId").GetGuid(), row.GetProperty("Currency").GetString()));
        Assert.Equal(3, playerTotals.Count);
        Assert.Equal(25000m, playerTotals[(firstPayer, "VND")].GetProperty("LifetimeAmount").GetDecimal());
        Assert.Equal(10m, playerTotals[(firstPayer, "USD")].GetProperty("LifetimeAmount").GetDecimal());
        Assert.Equal(75000m, playerTotals[(returningPayer, "VND")].GetProperty("LifetimeAmount").GetDecimal());
        Assert.Equal(50000m, playerTotals[(returningPayer, "VND")].GetProperty("PeriodAmount").GetDecimal());
        var firstTime = activity.GetProperty("FirstTopUpTime");
        Assert.Equal(1, firstTime.GetProperty("Samples").GetInt32());
        Assert.Equal(TimeSpan.FromHours(26).TotalSeconds, firstTime.GetProperty("AverageSeconds").GetDouble());
        Assert.Equal(1, activity.GetProperty("FirstTime").GetInt32());
        Assert.Equal(1, activity.GetProperty("Repeat").GetInt32());
        var leaders = activity.GetProperty("TopPackages").EnumerateArray().ToArray();
        Assert.Equal(new[] { changed, legacy }, leaders.Select(row => row.GetProperty("ProductReference").GetString()));
        Assert.All(leaders, row => Assert.Equal(2, row.GetProperty("Orders").GetInt32()));
        Assert.Equal(400, leaders[0].GetProperty("MinCredits").GetInt32());
        Assert.Equal(500, leaders[0].GetProperty("MaxCredits").GetInt32());
        Assert.Equal(JsonValueKind.Null, leaders[1].GetProperty("MinCredits").ValueKind);
        var filteredReport = await Activity(returningPayer);
        Assert.Equal(1, Assert.Single(filteredReport.GetProperty("paidTotals").EnumerateArray()).GetProperty("Payers").GetInt32());
        var filtered = filteredReport.GetProperty("detail").GetProperty("topUpActivity");
        var returningTime = filtered.GetProperty("FirstTopUpTime");
        Assert.Equal(0, returningTime.GetProperty("Samples").GetInt32());
        Assert.Equal(JsonValueKind.Null, returningTime.GetProperty("AverageSeconds").ValueKind);
        Assert.Equal(0, filtered.GetProperty("FirstTime").GetInt32());
        Assert.Equal(1, filtered.GetProperty("Repeat").GetInt32());
        Assert.Equal(legacy, Assert.Single(filtered.GetProperty("TopPackages").EnumerateArray())
            .GetProperty("ProductReference").GetString());
        var todayReport = JsonSerializer.SerializeToElement(
            await AdminFinanceReport.GetAsync(db, now, 1, firstPayer, default, details: true));
        Assert.Empty(todayReport.GetProperty("paidTotals").EnumerateArray());
        var today = todayReport.GetProperty("detail").GetProperty("topUpActivity");
        Assert.Equal(JsonValueKind.Null, today.GetProperty("RepeatTopUpTime").GetProperty("AverageSeconds").ValueKind);
        var historical = today.GetProperty("PayerTopUps").EnumerateArray().ToArray();
        Assert.Equal(2, historical.Length);
        Assert.All(historical, row => Assert.Equal(0m, row.GetProperty("PeriodAmount").GetDecimal()));

        var emptyReport = await Activity(Guid.NewGuid());
        Assert.Empty(emptyReport.GetProperty("paidTotals").EnumerateArray());
        var empty = emptyReport.GetProperty("detail").GetProperty("topUpActivity");
        Assert.Empty(empty.GetProperty("TopPackages").EnumerateArray());
        Assert.Equal(0, empty.GetProperty("FirstTime").GetInt32());
        Assert.Equal(0, empty.GetProperty("Repeat").GetInt32());
    }

    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task PromotionTracksTheSaleScheduleAndBlocksDisjointWindows()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedRewardMatchAsync();
        await using var db = scope.CreateDbContext();
        var item = new ShopItem
        {
            ItemId = Guid.NewGuid(), ItemName = "Scheduled skin", Category = "PET_SKIN", Price = 100,
            IsActive = true, RequiredLevel = 1, SaleStartsAtUtc = Now.AddMinutes(30).UtcDateTime,
            CreatedAtUtc = Now.UtcDateTime, UpdatedAtUtc = Now.UtcDateTime
        };
        db.ShopItems.Add(item);
        await db.SaveChangesAsync();
        var window = new SaveShopPromotion(item.ItemId, 70, Now, Now.AddHours(1), null);
        EconomyAdminService At(DateTimeOffset time) => new(db, new FixedTimeProvider(time));
        async Task<string?> State(DateTimeOffset time)
        {
            var report = await At(time).GetPromotionsAsync(default);
            return Assert.Single(JsonSerializer.SerializeToElement(report.Data)
                .GetProperty("promotions").EnumerateArray()).GetProperty("State").GetString();
        }

        Assert.False((await At(Now).SavePromotionAsync(null, seed.HostId,
            window with { EndsAtUtc = Now.AddMinutes(30) }, default)).IsSuccess);
        Assert.True((await At(Now).SavePromotionAsync(null, seed.HostId, window, default)).IsSuccess);
        Assert.Equal("OFF_SALE", await State(Now));
        Assert.Equal("OPEN", await State(Now.AddMinutes(30)));
        item.IsActive = false;
        await db.SaveChangesAsync();
        Assert.Equal("OFF_SALE", await State(Now.AddMinutes(30)));
        Assert.False((await At(Now).SavePromotionAsync(null, seed.HostId,
            window with { StartsAtUtc = Now.AddHours(1), EndsAtUtc = Now.AddHours(2) }, default)).IsSuccess);
        Assert.Equal("ENDED", await State(Now.AddHours(1)));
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

        var previousBuyer = await scope.SeedRewardMatchAsync();
        Assert.True((await Buy(previousBuyer.HostId, 100, Now.AddMinutes(-30))).IsSuccess);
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

        async Task<JsonElement> Report(DateTimeOffset at)
        {
            var result = await new EconomyAdminService(verify, new FixedTimeProvider(at)).GetPromotionsAsync(default);
            return Assert.Single(JsonSerializer.SerializeToElement(result.Data).GetProperty("promotions").EnumerateArray());
        }

        var upcoming = await Report(Now.AddSeconds(-1));
        Assert.Equal(0, upcoming.GetProperty("PurchasesWithOffer").GetInt32());
        Assert.Equal(0, upcoming.GetProperty("CreditsPaid").GetInt64());
        Assert.Equal(JsonValueKind.Null, upcoming.GetProperty("PurchasesBefore").ValueKind);
        var liveReport = await Report(Now.AddMinutes(1));
        Assert.Equal(0, liveReport.GetProperty("PurchasesBefore").GetInt32());
        Assert.Equal(1, liveReport.GetProperty("PurchasesDuring").GetInt32());
        Assert.Equal(70, liveReport.GetProperty("CreditsPaid").GetInt64());

        var laterBuyer = await scope.SeedRewardMatchAsync();
        Assert.True((await Buy(laterBuyer.HostId, 60, Now.AddMinutes(2), promotionId)).IsSuccess);
        var ended = await Report(Now.AddHours(2));
        Assert.Equal(1, ended.GetProperty("PurchasesBefore").GetInt32());
        Assert.Equal(2, ended.GetProperty("PurchasesDuring").GetInt32());
        Assert.Equal(2, ended.GetProperty("PurchasesWithOffer").GetInt32());
        Assert.Equal(130, ended.GetProperty("CreditsPaid").GetInt64());
        Assert.Equal(70, ended.GetProperty("CreditsDiscounted").GetInt64());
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
    public async Task EventGiftAdminReportCountsDistinctAccountsAndActualCreditsAcrossCampaigns()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedRewardMatchAsync();
        await using var db = scope.CreateDbContext();
        var midnight = new DateTimeOffset(2026, 12, 12, 17, 0, 0, TimeSpan.Zero);
        var now = midnight.AddHours(2);
        var settings = new SaveEventGift("Quà cuối tuần", "Weekend gift", 50, 5, midnight.AddDays(-2), now.AddDays(1), null);
        var setup = new EventGiftService(db, new FixedTimeProvider(midnight.AddDays(-2)));
        var first = await setup.SaveAsync(null, seed.HostId, settings, default);
        var second = await setup.SaveAsync(null, seed.HostId, settings with
        {
            TitleVi = "Quà nhiệm vụ", TitleEn = "Mission gift", Credits = 20
        }, default);
        var empty = await setup.SaveAsync(null, seed.HostId, settings with { TitleVi = "Chưa có lượt nhận" }, default);
        Assert.True(first.IsSuccess, first.Message);
        Assert.True(second.IsSuccess, second.Message);
        Assert.True(empty.IsSuccess, empty.Message);
        var firstGift = first.Data!.Id;
        var secondGift = second.Data!.Id;
        var before = new EventGiftService(db, new FixedTimeProvider(midnight.AddSeconds(-1)));
        Assert.True((await before.ClaimAsync(seed.HostId, firstGift, 1, default)).IsSuccess);
        var atBoundary = new EventGiftService(db, new FixedTimeProvider(midnight));
        Assert.True((await atBoundary.SaveAsync(firstGift, seed.HostId,
            settings with { Credits = 75, ExpectedVersion = 1 }, default)).IsSuccess);
        Assert.True((await atBoundary.ClaimAsync(seed.PlayerId, firstGift, 2, default)).IsSuccess);
        Assert.True((await atBoundary.ClaimAsync(seed.PlayerId, firstGift, 2, default)).Data!.AlreadyClaimed);
        var atReport = new EventGiftService(db, new FixedTimeProvider(now));
        Assert.True((await atReport.ClaimAsync(seed.PlayerId, secondGift, 1, default)).IsSuccess);
        var later = new EventGiftService(db, new FixedTimeProvider(now.AddSeconds(1)));
        Assert.True((await later.ClaimAsync(seed.HostId, secondGift, 1, default)).IsSuccess);

        var daily = (await atReport.GetAdminReportAsync(1, default)).Data!;
        Assert.Equal(1, daily.AccountsInPeriod);
        Assert.Equal(new EventGiftCampaignTotals(1, 75, 125), daily.Campaigns[firstGift]);
        Assert.Equal(new EventGiftCampaignTotals(1, 20, 20), daily.Campaigns[secondGift]);
        Assert.Contains(daily.Gifts, gift => gift.Id == empty.Data!.Id);
        Assert.False(daily.Campaigns.ContainsKey(empty.Data!.Id));

        var weekly = (await atReport.GetAdminReportAsync(7, default)).Data!;
        Assert.Equal(2, weekly.AccountsInPeriod);
        Assert.Equal(new EventGiftCampaignTotals(2, 125, 125), weekly.Campaigns[firstGift]);
        Assert.Equal(new EventGiftCampaignTotals(1, 20, 20), weekly.Campaigns[secondGift]);
        Assert.Equal(75, weekly.Gifts.Single(gift => gift.Id == firstGift).Credits);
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
        var tool = Guid.Parse("12000000-0000-0000-0000-000000000001");
        var legacy = Guid.NewGuid();
        var rentalMatchId = Guid.NewGuid();
        var beforeMidnight = new DateTimeOffset(2026, 12, 8, 16, 59, 0, TimeSpan.Zero);
        var midnight = beforeMidnight.AddMinutes(1);
        var expires = beforeMidnight.AddHours(24);
        await using (var db = scope.CreateDbContext())
        {
            db.ShopItems.AddRange(new[] { tool, legacy }.Select(id => new ShopItem
            {
                ItemId = id, ItemName = id == tool ? "Field Scanner" : "Legacy tool", Category = "TEAM_TOOL", Price = 30, DailyRentalLimit = 1,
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
            Assert.True((await admin.UpdateToolRentalAsync(seed.HostId, new(tool, 35, 20, beforeMidnight), default)).IsSuccess);
            var updated = (await catalog.GetItemsAsync("TEAM_TOOL", 1, 100)).Data!.Items.Single(x => x.ItemId == tool).DailyRental!;
            Assert.Equal(20, updated.Quantity);
            Assert.Equal(19, updated.Remaining);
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
        var rentalReport = JsonSerializer.SerializeToElement((await activeAdmin.GetAsync(seed.HostId, default)).Data);
        Assert.Equal(2, rentalReport.GetProperty("ToolRentalSoldToday").GetProperty(tool.ToString()).GetInt32());
        Assert.Equal(3, rentalReport.GetProperty("ToolRentalCountLast30Days").GetProperty(tool.ToString()).GetInt32());
        Assert.False(rentalReport.GetProperty("ToolRentalCountLast30Days").TryGetProperty(legacy.ToString(), out _));
        var tooEarly = rentalReport.GetProperty("ToolRentalStatsLast30Days").GetProperty(tool.ToString());
        Assert.Equal(95, tooEarly.GetProperty("CreditsSpent").GetInt64());
        Assert.Equal(0, tooEarly.GetProperty("Observed").GetInt32());
        Assert.Equal(0, tooEarly.GetProperty("Repeated").GetInt32());

        var matureAdmin = new EconomyAdminService(verify, new FixedTimeProvider(expires.AddDays(7)));
        var matureReport = JsonSerializer.SerializeToElement((await matureAdmin.GetAsync(seed.HostId, default)).Data);
        var mature = matureReport.GetProperty("ToolRentalStatsLast30Days").GetProperty(tool.ToString());
        Assert.Equal(95, mature.GetProperty("CreditsSpent").GetInt64());
        Assert.Equal(2, mature.GetProperty("Observed").GetInt32());
        Assert.Equal(1, mature.GetProperty("Repeated").GetInt32());

        var filteredAdmin = new EconomyAdminService(verify, new FixedTimeProvider(expires.AddDays(29)));
        var filtered = JsonSerializer.SerializeToElement((await filteredAdmin.GetAsync(seed.HostId, default)).Data)
            .GetProperty("ToolRentalStatsLast30Days").GetProperty(tool.ToString());
        Assert.Equal(65, filtered.GetProperty("CreditsSpent").GetInt64());
        Assert.Equal(1, filtered.GetProperty("Observed").GetInt32());
        Assert.Equal(0, filtered.GetProperty("Repeated").GetInt32());

        var finance = JsonSerializer.SerializeToElement(
            await AdminFinanceReport.GetAsync(verify, expires.UtcDateTime, 7, buyer, default, details: true));
        Assert.Equal(65, finance.GetProperty("rentalCreditsSpent").GetInt64());
        var spending = Assert.Single(finance.GetProperty("itemSpending").EnumerateArray());
        Assert.Equal(tool, spending.GetProperty("ItemId").GetGuid());
        Assert.Equal(65, spending.GetProperty("CreditsSpent").GetInt64());
        Assert.Equal(65, spending.GetProperty("RentalCredits").GetInt64());
        var outsideRentalPeriod = new EconomyAdminService(verify, new FixedTimeProvider(expires.AddDays(30)));
        var expiredPeriod = JsonSerializer.SerializeToElement((await outsideRentalPeriod.GetAsync(seed.HostId, default)).Data);
        Assert.False(expiredPeriod.GetProperty("ToolRentalCountLast30Days").TryGetProperty(tool.ToString(), out _));
        Assert.False(expiredPeriod.GetProperty("ToolRentalStatsLast30Days").TryGetProperty(tool.ToString(), out _));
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
    public async Task SaleBatchFilterRunsBeforePaginationAndKeepsOlderSalesReachable()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedRewardMatchAsync();
        await using var db = scope.CreateDbContext();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        foreach (var id in new[] { first, second })
            db.ShopItems.Add(new ShopItem { ItemId = id, ItemName = $"Skin {id:N}", Category = "PET_SKIN",
                Price = 100, IsActive = true, RequiredLevel = 1, CreatedAtUtc = Now.UtcDateTime, UpdatedAtUtc = Now.UtcDateTime });
        await db.SaveChangesAsync();
        for (var i = 0; i <= 100; i++)
            db.ShopSaleBatches.Add(new ShopSaleBatch
            {
                Id = Guid.NewGuid(), ShopItemId = i == 0 ? first : second, Quantity = 10,
                StartsAtUtc = Now.AddDays(i).UtcDateTime, EndsAtUtc = Now.AddDays(i).AddHours(1).UtcDateTime,
                CreatedBy = seed.HostId, CreatedAtUtc = Now.AddHours(-1).UtcDateTime
            });
        await db.SaveChangesAsync();
        var service = new EconomyAdminService(db, new FixedTimeProvider(Now));
        var page = JsonSerializer.SerializeToElement((await service.GetAsync(seed.HostId, default, batchPage: 2)).Data);
        Assert.Equal(2, page.GetProperty("batchPages").GetInt32());
        Assert.Equal(first, Assert.Single(page.GetProperty("saleBatches").EnumerateArray()).GetProperty("ShopItemId").GetGuid());
        var filtered = JsonSerializer.SerializeToElement((await service.GetAsync(seed.HostId, default, batchItemId: first)).Data);
        Assert.Equal(1, filtered.GetProperty("batchPages").GetInt32());
        Assert.Equal("OPEN", Assert.Single(filtered.GetProperty("saleBatches").EnumerateArray()).GetProperty("State").GetString());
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
        var report = JsonSerializer.SerializeToElement((await adminEnding.GetAsync(seed.HostId, default)).Data);
        var batchReport = Assert.Single(report.GetProperty("saleBatches").EnumerateArray());
        Assert.Equal(1, batchReport.GetProperty("Purchases").GetInt32());
        Assert.Equal(60, batchReport.GetProperty("CreditsCollected").GetInt64());
        Assert.Equal("ENDED", batchReport.GetProperty("State").GetString());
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
