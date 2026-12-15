using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using EchoProtocol.Api.Configurations;
using EchoProtocol.Api.Common;
using EchoProtocol.Api.Controllers;
using EchoProtocol.Api.Data;
using EchoProtocol.Api.DTOs.Admin;
using EchoProtocol.Api.DTOs.Payments;
using EchoProtocol.Api.Entities;
using EchoProtocol.Api.Enums;
using EchoProtocol.Api.Services;
using EchoProtocol.Api.Services.Interfaces;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace EchoProtocol.Api.Tests;

public sealed class AdminApiTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 9, 22, 12, 0, 0, TimeSpan.Zero);

    [Fact] public async Task AdminCanAccessRemoteFixedEndpoints() =>
        Assert.True((await EvaluateAdminPolicy(Principal(UserRole.ADMIN))).Succeeded);

    [Fact] public async Task PlayerCannotAccessRemoteFixedEndpoints() =>
        Assert.True((await EvaluateAdminPolicy(Principal(UserRole.PLAYER))).Forbidden);

    [Fact] public async Task UnauthenticatedCannotAccessRemoteFixedEndpoints() =>
        Assert.True((await EvaluateAdminPolicy(new ClaimsPrincipal())).Challenged);

    [Fact]
    public async Task ConflictingActivationReturns409()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        var remote = new RemoteFixedBalanceAdminService(db, TimeProvider.System, Options.Create(new MatchAuthoritySettings()));
        var adminId = Guid.NewGuid();
        await remote.CreateVersionAsync(adminId, new CreateRemoteFixedVersionRequest
        { Version = "RFB-001", MapId = "SciFi", Difficulty = "NORMAL", SnapshotJson = RemoteFixedBalanceTests.ValidSnapshot }, default);
        var controller = new AdminController(new AdminQueryService(db), NullLogger<AdminController>.Instance)
        { ControllerContext = new() { HttpContext = new DefaultHttpContext { User = Principal(UserRole.ADMIN) } } };
        var result = await controller.ActivateRemoteFixedVersion("RFB-001", new()
        { ExpectedActiveVersion = "stale", Reason = "test conflict" }, remote, default);
        Assert.Equal(StatusCodes.Status409Conflict, Assert.IsType<ObjectResult>(result).StatusCode);
    }

    [Fact, Trait("Category", "AdminApiUnit")]
    public async Task UnauthenticatedPrincipalIsRejectedByAdminPolicy()
    {
        var result = await EvaluateAdminPolicy(new ClaimsPrincipal());
        Assert.True(result.Challenged); // Authorization middleware emits HTTP 401.
        AssertAdminControllerRequiresAdminRole();
    }

    [Fact, Trait("Category", "AdminApiUnit")]
    public async Task PlayerPrincipalIsForbiddenByAdminPolicy()
    {
        var result = await EvaluateAdminPolicy(Principal(UserRole.PLAYER));
        Assert.True(result.Forbidden); // Authorization middleware emits HTTP 403.
        AssertAdminControllerRequiresAdminRole();
    }

    [Fact, Trait("Category", "AdminApiUnit")]
    public async Task AdminPrincipalCanReadUsers()
    {
        Assert.True((await EvaluateAdminPolicy(Principal(UserRole.ADMIN))).Succeeded);
        await using var harness = await AdminHarness.CreateAsync();
        var controller = new AdminController(
            harness.Service, NullLogger<AdminController>.Instance)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext
                {
                    User = Principal(UserRole.ADMIN)
                }
            }
        };
        Assert.IsType<OkObjectResult>(await controller.Users(
            new AdminUsersQuery(), CancellationToken.None));
    }

    [Fact, Trait("Category", "AdminApiUnit")]
    public async Task UsersPaginationIsStable()
    {
        await using var harness = await AdminHarness.CreateAsync();
        var result = await harness.Service.GetUsersAsync(new AdminUsersQuery
        {
            Page = 1,
            PageSize = 1
        });
        Assert.True(result.IsSuccess);
        Assert.Single(result.Data!.Items);
        Assert.Equal(2, result.Data.TotalItems);
        Assert.Equal(2, result.Data.TotalPages);
    }

    [Fact, Trait("Category", "AdminApiUnit")]
    public async Task UserRoleAndStatusFilterTheTotalBeforePaging()
    {
        await using var harness = await AdminHarness.CreateAsync();
        var playerId = await harness.Db.Users.Where(user => user.Role == UserRole.PLAYER).Select(user => user.Id).SingleAsync();
        await harness.Db.Users.Where(user => user.Id == playerId)
            .ExecuteUpdateAsync(update => update.SetProperty(user => user.Status, UserStatus.LOCKED));

        var result = await harness.Service.GetUsersAsync(new AdminUsersQuery
        {
            Role = UserRole.PLAYER, Status = UserStatus.LOCKED, Search = "Player Display", PageSize = 1
        });
        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Data!.TotalItems);
        Assert.Equal(playerId, Assert.Single(result.Data.Items).UserId);

        var admins = await harness.Service.GetUsersAsync(new AdminUsersQuery
        {
            Role = UserRole.ADMIN, Status = UserStatus.LOCKED
        });
        Assert.Empty(admins.Data!.Items);
        var invalid = await harness.Service.GetUsersAsync(new AdminUsersQuery { Role = (UserRole)99 });
        Assert.Equal(ErrorCodes.ValidationError, invalid.ErrorCode);
    }

    private sealed class RoomClock : TimeProvider
    {
        public DateTimeOffset NowUtc { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => NowUtc;
    }

    [Fact, Trait("Category", "AdminApiUnit")]
    public async Task MatchDetailUsesOnlyThePlayersCurrentRoomSignal()
    {
        await using var harness = await AdminHarness.CreateAsync();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var db = harness.Db;
        var host = harness.AdminUserId;
        var guest = await db.Users.SingleAsync(user => user.Role == UserRole.PLAYER);
        var now = DateTime.UtcNow;
        guest.LastGameHeartbeatAtUtc = now;
        var room = new RoomSession
        {
            Id = Guid.NewGuid(), CreateRequestId = Guid.NewGuid(), HostUserId = host,
            FusionSessionName = "signal-test", Region = "asia", ActivatedAtUtc = now,
            CreatedAtUtc = now, LeaseExpiresAtUtc = now.AddMinutes(2), MatchPublished = true
        };
        db.RoomSessions.Add(room);
        await db.SaveChangesAsync();
        var match = new MatchAuthorityBinding
        {
            MatchId = Guid.NewGuid(), RoomSessionId = room.Id, HostUserId = host,
            FusionSessionName = room.FusionSessionName, MaxPlayers = 4, Status = MatchAuthorityStatus.InMatch,
            CreatedAtUtc = now, UpdatedAtUtc = now, LeaseExpiresAtUtc = room.LeaseExpiresAtUtc
        };
        foreach (var id in new[] { host, guest.Id })
            match.Players.Add(new MatchPlayerBinding
            {
                Id = Guid.NewGuid(), UserId = id, JoinProofId = Guid.NewGuid(), FusionActorNumber = match.Players.Count + 1,
                BoundAtUtc = now.AddMinutes(-1), LastSeenAtUtc = now.AddMinutes(-1), Participated = true
            });
        db.MatchAuthorityBindings.Add(match);
        room.CurrentMatchId = match.MatchId;
        await db.SaveChangesAsync();
        var clock = new RoomClock();
        var rooms = new RoomSessionService(db, cache: cache, clock: clock);
        var controller = new AdminController(harness.Service, NullLogger<AdminController>.Instance);
        async Task<AdminMatchPlayerResponse> Player(Guid id)
        {
            var result = Assert.IsType<OkObjectResult>(await controller.MatchDetail(match.MatchId, db, default, cache, clock));
            var detail = Assert.IsType<ApiResponse<AdminMatchDetailResponse>>(result.Value).Data!;
            return detail.Players.Single(p => p.UserId == id);
        }

        Assert.False((await rooms.GetCloseStatusAsync(Guid.NewGuid(), room.Id, default)).IsSuccess);
        Assert.True((await rooms.GetCloseStatusAsync(host, room.Id, default)).IsSuccess);
        Assert.True((await Player(host)).HasRecentRoomSignal);
        Assert.Null((await Player(guest.Id)).LastRoomSignalAtUtc);
        Assert.True((await rooms.GetCloseStatusAsync(guest.Id, room.Id, default)).IsSuccess);
        var signal = (await Player(guest.Id)).LastRoomSignalAtUtc!.Value;
        clock.NowUtc = signal.AddSeconds(15);
        var stale = await Player(guest.Id);
        Assert.NotNull(stale.LastRoomSignalAtUtc);
        Assert.False(stale.HasRecentRoomSignal);
        var binding = match.Players.Single(p => p.UserId == guest.Id);
        binding.LastSeenAtUtc = signal.AddTicks(1);
        await db.SaveChangesAsync();
        Assert.Null((await Player(guest.Id)).LastRoomSignalAtUtc);
        Assert.True((await rooms.GetCloseStatusAsync(guest.Id, room.Id, default)).IsSuccess);
        Assert.True((await Player(guest.Id)).HasRecentRoomSignal);
        binding.DisconnectedAtUtc = now;
        await db.SaveChangesAsync();
        Assert.Null((await Player(guest.Id)).LastRoomSignalAtUtc);
        room.ClosedAtUtc = now;
        await db.SaveChangesAsync();
        Assert.Null((await Player(host)).LastRoomSignalAtUtc);
    }

    [Fact, Trait("Category", "AdminApiUnit")]
    public async Task MatchLogsOnlyIncludeStartedMatchesAndFilterParticipant()
    {
        await using var harness = await AdminHarness.CreateAsync();
        var startedId = Guid.NewGuid();
        var lobbyId = Guid.NewGuid();
        var hash = new string('a', 64);
        harness.Db.RemoteFixedBalanceVersions.Add(new RemoteFixedBalanceVersion
        {
            Version = "fixture-fixed", MapId = "SciFi", Difficulty = "NORMAL",
            SnapshotJson = "{}", ContentHash = hash, CreatedAtUtc = Now.UtcDateTime
        });
        harness.Db.MatchAuthorityBindings.AddRange(
            new MatchAuthorityBinding
            {
                MatchId = startedId, HostUserId = harness.AdminUserId,
                FusionSessionName = "started-match", MaxPlayers = 4,
                MapId = "SciFi", Difficulty = "NORMAL", ResolutionMode = "FIXED",
                BalanceSource = "REMOTE_FIXED", BalanceProtocolVersion = "RFB-1",
                BalanceVersion = "fixture-fixed", BalanceHash = hash,
                Status = MatchAuthorityStatus.Ended,
                CreatedAtUtc = Now.UtcDateTime, UpdatedAtUtc = Now.UtcDateTime,
                StartedAtUtc = Now.UtcDateTime, EndedAtUtc = Now.AddMinutes(5).UtcDateTime,
                Players = [new MatchPlayerBinding
                {
                    Id = Guid.NewGuid(), UserId = harness.AdminUserId,
                    Participated = true, BoundAtUtc = Now.UtcDateTime, LastSeenAtUtc = Now.UtcDateTime
                }]
            },
            new MatchAuthorityBinding
            {
                MatchId = lobbyId, HostUserId = harness.AdminUserId,
                FusionSessionName = "lobby-match", MaxPlayers = 4,
                MapId = "Salvage_SciFi", Difficulty = "NORMAL", SalvageRulesVersion = "fixture-salvage",
                Status = MatchAuthorityStatus.Lobby,
                CreatedAtUtc = Now.UtcDateTime, UpdatedAtUtc = Now.UtcDateTime
            });
        await harness.Db.SaveChangesAsync();
        var controller = new AdminController(harness.Service, NullLogger<AdminController>.Instance);
        var response = Assert.IsType<OkObjectResult>(await controller.MatchLogs(
            new AdminMatchesQuery { UserId = harness.AdminUserId }, harness.Db, default));
        var page = Assert.IsType<ApiResponse<AdminPagedResponse<AdminMatchResponse>>>(response.Value);
        Assert.Equal(startedId, Assert.Single(page.Data!.Items).MatchId);
        Assert.Equal(1, page.Data.TotalItems);

        var lobby = await harness.Db.MatchAuthorityBindings.SingleAsync(item => item.MatchId == lobbyId);
        lobby.Status = MatchAuthorityStatus.Ended;
        lobby.EndedAtUtc = Now.UtcDateTime;
        await harness.Db.SaveChangesAsync();
        var all = Assert.IsType<OkObjectResult>(await controller.MatchLogs(new AdminMatchesQuery(), harness.Db, default));
        var allPage = Assert.IsType<ApiResponse<AdminPagedResponse<AdminMatchResponse>>>(all.Value);
        Assert.Equal(2, allPage.Data!.TotalItems);
        Assert.Null(allPage.Data.Items.Single(item => item.MatchId == lobbyId).StartedAtUtc);
        var active = Assert.IsType<OkObjectResult>(await controller.MatchLogs(
            new AdminMatchesQuery { Status = MatchAuthorityStatus.InMatch }, harness.Db, default));
        Assert.Empty(Assert.IsType<ApiResponse<AdminPagedResponse<AdminMatchResponse>>>(active.Value).Data!.Items);
        var detail = Assert.IsType<OkObjectResult>(await controller.MatchDetail(startedId, harness.Db, default));
        var roster = Assert.IsType<ApiResponse<AdminMatchDetailResponse>>(detail.Value).Data!;
        Assert.Equal(1, roster.Match.ConnectedCount);
        Assert.Equal("REMOTE_FIXED", roster.Match.BalanceSource);
        Assert.Equal("fixture-fixed", roster.Match.BalanceVersion);
        var salvageDetail = Assert.IsType<OkObjectResult>(await controller.MatchDetail(lobbyId, harness.Db, default));
        Assert.Equal("fixture-salvage",
            Assert.IsType<ApiResponse<AdminMatchDetailResponse>>(salvageDetail.Value).Data!.Match.SalvageRulesVersion);
        Assert.Equal(harness.AdminUserId, Assert.Single(roster.Players).UserId);
        harness.Db.AdminModerationActions.Add(new AdminModerationAction
        {
            Id = Guid.NewGuid(), TargetId = startedId, Action = "FLAG_MATCH",
            AdminUserId = harness.AdminUserId, Reason = "Review this match", CreatedAtUtc = Now.UtcDateTime
        });
        await harness.Db.SaveChangesAsync();
        var flagged = Assert.IsType<OkObjectResult>(await controller.MatchLogs(
            new AdminMatchesQuery { FlaggedOnly = true }, harness.Db, default));
        var flaggedPage = Assert.IsType<ApiResponse<AdminPagedResponse<AdminMatchResponse>>>(flagged.Value);
        Assert.Equal(startedId, Assert.Single(flaggedPage.Data!.Items).MatchId);
        Assert.True(flaggedPage.Data.Items[0].IsFlagged);
    }

    [Theory, Trait("Category", "AdminApiUnit")]
    [InlineData("Admin Display")]
    [InlineData("admin@echo.invalid")]
    public async Task UsersSearchesDisplayNameAndEmail(string search)
    {
        await using var harness = await AdminHarness.CreateAsync();
        var result = await harness.Service.GetUsersAsync(new AdminUsersQuery { Search = search });
        Assert.Equal(harness.AdminUserId, Assert.Single(result.Data!.Items).UserId);
    }

    [Fact, Trait("Category", "AdminApiUnit")]
    public async Task PaymentsSupportCombinedFilters()
    {
        await using var harness = await AdminHarness.CreateAsync();
        var result = await harness.Service.GetPaymentsAsync(new AdminPaymentsQuery
        {
            Status = PaymentOrderStatus.FULFILLED,
            Provider = " payos ",
            UserId = harness.AdminUserId,
            ProductReference = "TEST_WALLET_PACK",
            FromUtc = Now.AddMinutes(-2).UtcDateTime,
            ToUtc = Now.AddMinutes(2).UtcDateTime
        });
        Assert.Equal(harness.PaymentOrderId, Assert.Single(result.Data!.Items).PaymentOrderId);
    }

    [Fact, Trait("Category", "AdminApiUnit")]
    public async Task TransactionFiltersSearchAndApplyRangesBeforePagination()
    {
        await using var harness = await AdminHarness.CreateAsync();
        var db = harness.Db;
        var walletId = await db.Wallets.Where(wallet => wallet.UserId == harness.AdminUserId).Select(wallet => wallet.Id).SingleAsync();
        db.WalletTransactions.Add(new WalletTransaction
        {
            Id = Guid.NewGuid(), WalletId = walletId, Type = WalletTransactionType.MATCH_REWARD,
            Amount = 0, BalanceBefore = 550, BalanceAfter = 550, ReferenceId = Guid.NewGuid(),
            Description = "Match reward (TEST_ONLY_ZERO_V1)", CreatedAtUtc = Now.AddSeconds(2).UtcDateTime
        });
        var item = await db.ShopItems.SingleAsync(item => item.ItemId == harness.ShopItemId);
        item.Price = 800;
        await db.SaveChangesAsync();

        var orders = await harness.Service.GetPaymentsAsync(new AdminPaymentsQuery
        {
            Username = " ADMIN display ", MinAmount = 100, MaxAmount = 100, PageSize = 1,
            FromUtc = Now.UtcDateTime, ToUtc = Now.UtcDateTime
        });
        Assert.Equal(harness.PaymentOrderId, Assert.Single(orders.Data!.Items).PaymentOrderId);
        Assert.Equal(1, orders.Data.TotalItems);

        var all = await harness.Service.GetWalletTransactionsAsync(new AdminWalletTransactionsQuery { Username = "admin", PageSize = 1 });
        Assert.Equal(3, all.Data!.TotalItems);
        Assert.Equal(0, Assert.Single(all.Data.Items).Amount);
        foreach (var (direction, amount) in new[]
        {
            (AdminWalletAmountDirection.Credit, 100),
            (AdminWalletAmountDirection.Debit, -50),
            (AdminWalletAmountDirection.Unchanged, 0),
        })
        {
            var wallet = await harness.Service.GetWalletTransactionsAsync(new AdminWalletTransactionsQuery
            {
                Direction = direction, Username = "Admin Display", MinAmount = -50, MaxAmount = 100,
                MinBalance = 450, MaxBalance = 550, PageSize = 1
            });
            Assert.Equal(1, wallet.Data!.TotalItems);
            Assert.Equal(amount, Assert.Single(wallet.Data.Items).Amount);
        }
        var nextPage = await harness.Service.GetWalletTransactionsAsync(new AdminWalletTransactionsQuery
        {
            Username = "admin", PageSize = 1, Page = 2, MinBalance = 550, MaxBalance = 550
        });
        Assert.Equal(2, nextPage.Data!.TotalItems);
        Assert.Equal(100, Assert.Single(nextPage.Data.Items).Amount);

        var purchases = await harness.Service.GetPurchasesAsync(new AdminPurchasesQuery
        {
            Username = "admin", ItemName = "CHARACTER", Category = "character", MinPrice = 50, MaxPrice = 50
        });
        Assert.Equal(50, Assert.Single(purchases.Data!.Items).PriceAtPurchase);

        Assert.False((await harness.Service.GetPaymentsAsync(new AdminPaymentsQuery { MinAmount = 2, MaxAmount = 1 })).IsSuccess);
        Assert.False((await harness.Service.GetWalletTransactionsAsync(new AdminWalletTransactionsQuery { MinBalance = -1 })).IsSuccess);
        Assert.False((await harness.Service.GetPurchasesAsync(new AdminPurchasesQuery { MinPrice = -1 })).IsSuccess);
    }

    [Fact, Trait("Category", "AdminApiUnit")]
    public async Task PaymentDetailReturnsAggregateRelationships()
    {
        await using var harness = await AdminHarness.CreateAsync();
        var result = await harness.Service.GetPaymentAsync(harness.PaymentOrderId);
        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Data!.Checkout);
        Assert.Single(result.Data.ProviderEvents);
        Assert.NotNull(result.Data.Fulfillment);
        Assert.NotNull(result.Data.WalletTransaction);
    }

    [Fact, Trait("Category", "AdminApiUnit")]
    public async Task UnknownPaymentReturnsNotFound()
    {
        await using var harness = await AdminHarness.CreateAsync();
        var result = await harness.Service.GetPaymentAsync(Guid.NewGuid());
        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCodes.PaymentOrderNotFound, result.ErrorCode);
    }

    [Fact, Trait("Category", "AdminApiUnit")]
    public async Task WalletTransactionsSupportUserTypeAndReferenceFilters()
    {
        await using var harness = await AdminHarness.CreateAsync();
        var result = await harness.Service.GetWalletTransactionsAsync(
            new AdminWalletTransactionsQuery
            {
                UserId = harness.AdminUserId,
                Type = WalletTransactionType.PAYMENT_FULFILLMENT,
                Reference = harness.PaymentOrderId
            });
        var transaction = Assert.Single(result.Data!.Items);
        Assert.Equal(100, transaction.Amount);
        Assert.Equal(550, transaction.BalanceAfter);
    }

    [Fact, Trait("Category", "AdminApiUnit")]
    public async Task PurchasesSupportUserShopItemAndDateFilters()
    {
        await using var harness = await AdminHarness.CreateAsync();
        var result = await harness.Service.GetPurchasesAsync(new AdminPurchasesQuery
        {
            UserId = harness.AdminUserId,
            ShopItemId = harness.ShopItemId,
            FromUtc = Now.AddMinutes(-2).UtcDateTime,
            ToUtc = Now.AddMinutes(2).UtcDateTime
        });
        var purchase = Assert.Single(result.Data!.Items);
        Assert.Equal(50, purchase.PriceAtPurchase);
        Assert.Equal("Test Character", purchase.ShopItemName);
    }    [Fact, Trait("Category", "AdminApiUnit")]
    public async Task AdminCanGrantCreditsAndCreateLedgerEntry()
    {
        await using var harness =
            await AdminHarness.CreateAsync();

        var result =
            await harness.Service.GrantCreditsAsync(
                harness.AdminUserId,
                harness.AdminUserId,
                new AdminGrantCreditsRequest
                {
                    Amount = 1_000,
                    Reason = "Shop testing"
                });

        Assert.True(result.IsSuccess);

        Assert.Equal(
            550,
            result.Data!.BalanceBefore);

        Assert.Equal(
            1_550,
            result.Data.BalanceAfter);

        Assert.Equal(
            1_000,
            result.Data.Amount);
        Assert.Equal(harness.AdminUserId, result.Data.ActorAdminUserId);
        Assert.Equal(harness.AdminUserId, result.Data.UserId);

        var wallet =
            await harness.Db.Wallets
                .SingleAsync(
                    item =>
                        item.UserId ==
                        harness.AdminUserId);

        Assert.Equal(
            1_550,
            wallet.Balance);

        harness.Db.ChangeTracker.Clear();

        var ledger =
            await harness.Service
                .GetWalletTransactionsAsync(
                    new AdminWalletTransactionsQuery
                    {
                        UserId =
                            harness.AdminUserId,

                        Type =
                            WalletTransactionType.ADMIN_GRANT,

                        Reference =
                            result.Data.Reference
                    });

        var transaction =
            Assert.Single(
                ledger.Data!.Items);

        Assert.Equal(
            1_000,
            transaction.Amount);

        Assert.Equal(
            550,
            transaction.BalanceBefore);

        Assert.Equal(
            1_550,
            transaction.BalanceAfter);

        Assert.Contains(
            "Shop testing",
            transaction.Description);
        var storedTransaction = await harness.Db.WalletTransactions
            .SingleAsync(item => item.Id == result.Data.TransactionId);
        Assert.Equal(WalletTransactionType.ADMIN_GRANT, storedTransaction.Type);
        Assert.Equal(result.Data.Amount, storedTransaction.Amount);
        Assert.Equal(result.Data.CreatedAtUtc, storedTransaction.CreatedAtUtc);
        Assert.Equal(harness.AdminUserId, storedTransaction.ActorAdminUserId);
        Assert.Equal(harness.AdminUserId, transaction.ActorAdminUserId);
    }

    [Fact, Trait("Category", "AdminApiUnit")]
    public async Task AdminGrantUsesFreshBalanceWhenContextTrackedAnOlderWallet()
    {
        await using var harness = await AdminHarness.CreateAsync();
        var tracked = await harness.Db.Wallets.SingleAsync(item => item.UserId == harness.AdminUserId);
        Assert.Equal(550, tracked.Balance);

        await using (var concurrentWriter = harness.CreateSiblingDb())
        {
            var wallet = await concurrentWriter.Wallets.SingleAsync(item => item.UserId == harness.AdminUserId);
            wallet.Balance += 75;
            await concurrentWriter.SaveChangesAsync();
        }

        var result = await harness.Service.GrantCreditsAsync(harness.AdminUserId, harness.AdminUserId,
            new AdminGrantCreditsRequest { Amount = 25, Reason = "concurrent balance update" });

        Assert.True(result.IsSuccess);
        Assert.Equal(625, result.Data!.BalanceBefore);
        Assert.Equal(650, result.Data.BalanceAfter);
        harness.Db.ChangeTracker.Clear();
        Assert.Equal(650, (await harness.Db.Wallets.SingleAsync(item => item.UserId == harness.AdminUserId)).Balance);
        var grant = await harness.Db.WalletTransactions.SingleAsync(item => item.Id == result.Data.TransactionId);
        Assert.Equal(625, grant.BalanceBefore);
        Assert.Equal(650, grant.BalanceAfter);
    }

    [Theory, Trait("Category", "AdminApiUnit")]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(100001)]
    public async Task AdminGrantCreditsRejectsInvalidAmount(
        int amount)
    {
        await using var harness =
            await AdminHarness.CreateAsync();

        var result =
            await harness.Service.GrantCreditsAsync(
                harness.AdminUserId,
                harness.AdminUserId,
                new AdminGrantCreditsRequest
                {
                    Amount = amount
                });

        Assert.False(result.IsSuccess);

        Assert.Equal(
            ErrorCodes.ValidationError,
            result.ErrorCode);
    }

    [Fact, Trait("Category", "AdminApiUnit")]
    public async Task AdminGrantToUnknownTargetDoesNotChangeWalletsOrLedger()
    {
        await using var harness = await AdminHarness.CreateAsync();
        var balancesBefore = await harness.Db.Wallets.AsNoTracking()
            .ToDictionaryAsync(item => item.UserId, item => item.Balance);
        var ledgerCountBefore = await harness.Db.WalletTransactions.CountAsync();

        var result = await harness.Service.GrantCreditsAsync(
            harness.AdminUserId,
            Guid.NewGuid(),
            new AdminGrantCreditsRequest { Amount = 25, Reason = "unknown target" });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCodes.NotFound, result.ErrorCode);
        harness.Db.ChangeTracker.Clear();
        var balancesAfter = await harness.Db.Wallets.AsNoTracking()
            .ToDictionaryAsync(item => item.UserId, item => item.Balance);
        Assert.Equal(
            balancesBefore.OrderBy(item => item.Key),
            balancesAfter.OrderBy(item => item.Key));
        Assert.Equal(ledgerCountBefore, await harness.Db.WalletTransactions.CountAsync());
    }

    [Fact, Trait("Category", "AdminApiHttp")]
    public async Task AdminCreditAndRemoteFixedMutationsRequireHttpAuthorizationAndRecordClaimActor()
    {
        await using var harness = await AdminHarness.CreateAsync();
        var playerId = await harness.Db.Users
            .Where(item => item.Role == UserRole.PLAYER)
            .Select(item => item.Id)
            .SingleAsync();
        var player = await harness.Db.Users.SingleAsync(item => item.Id == playerId);
        var playerBalanceBefore = await harness.Db.Wallets.AsNoTracking()
            .Where(item => item.UserId == playerId)
            .Select(item => item.Balance)
            .SingleAsync();
        var ledgerCountBefore = await harness.Db.WalletTransactions.CountAsync();

        var remote = new RemoteFixedBalanceAdminService(
            harness.Db, TimeProvider.System, Options.Create(new MatchAuthoritySettings()));
        var oldVersion = await remote.CreateVersionAsync(harness.AdminUserId,
            new CreateRemoteFixedVersionRequest
            {
                Version = "RFB-HTTP-OLD",
                MapId = "SciFi",
                Difficulty = "NORMAL",
                SnapshotJson = RemoteFixedBalanceTests.ValidSnapshot
            }, default);
        Assert.True(oldVersion.IsSuccess, oldVersion.Message);
        Assert.True((await remote.ActivateVersionAsync(harness.AdminUserId, "RFB-HTTP-OLD",
            new ChangeRemoteFixedActivationRequest
            {
                ExpectedActiveVersion = string.Empty,
                Reason = "HTTP authorization fixture"
            }, default)).IsSuccess);
        var nextVersion = await remote.CreateVersionAsync(harness.AdminUserId,
            new CreateRemoteFixedVersionRequest
            {
                Version = "RFB-HTTP-NEXT",
                MapId = "SciFi",
                Difficulty = "NORMAL",
                SnapshotJson = RemoteFixedBalanceTests.ValidSnapshot
            }, default);
        Assert.True(nextVersion.IsSuccess, nextVersion.Message);
        var auditCountBefore = await harness.Db.RemoteFixedBalanceAuditEntries.CountAsync();

        using var server = CreateHttpServer(harness.Db);
        using var client = server.CreateClient();
        var creditPath = $"/api/admin/users/{playerId}/wallet/credit";
        var activatePath = "/api/admin/remote-fixed/versions/RFB-HTTP-NEXT/activate";
        var grantBody = new
        {
            amount = 25,
            reason = "support credit",
            actorAdminUserId = playerId
        };

        var anonymousGrant = await client.PostAsJsonAsync(creditPath, grantBody);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousGrant.StatusCode);

        client.DefaultRequestHeaders.Authorization = Bearer(CreateAccessToken(player));
        var playerGrant = await client.PostAsJsonAsync(creditPath, grantBody);
        Assert.Equal(HttpStatusCode.Forbidden, playerGrant.StatusCode);
        var playerAnalytics = await client.GetAsync("/api/admin/balance-analytics");
        Assert.Equal(HttpStatusCode.Forbidden, playerAnalytics.StatusCode);
        var playerActivation = await client.PostAsJsonAsync(activatePath,
            new ChangeRemoteFixedActivationRequest
            {
                ExpectedActiveVersion = "RFB-HTTP-OLD",
                Reason = "unauthorized activation"
            });
        Assert.Equal(HttpStatusCode.Forbidden, playerActivation.StatusCode);

        harness.Db.ChangeTracker.Clear();
        Assert.Equal(playerBalanceBefore, await harness.Db.Wallets.AsNoTracking()
            .Where(item => item.UserId == playerId)
            .Select(item => item.Balance)
            .SingleAsync());
        Assert.Equal(ledgerCountBefore, await harness.Db.WalletTransactions.CountAsync());
        Assert.Equal(auditCountBefore, await harness.Db.RemoteFixedBalanceAuditEntries.CountAsync());
        Assert.Equal("RFB-HTTP-OLD", await harness.Db.RemoteFixedBalanceVersions
            .Where(item => item.IsActive)
            .Select(item => item.Version)
            .SingleAsync());

        var admin = await harness.Db.Users.SingleAsync(item => item.Id == harness.AdminUserId);
        client.DefaultRequestHeaders.Authorization = Bearer(CreateAccessToken(admin));
        var adminAnalytics = await client.GetAsync("/api/admin/balance-analytics");
        Assert.Equal(HttpStatusCode.OK, adminAnalytics.StatusCode);
        using (var analyticsJson = JsonDocument.Parse(await adminAnalytics.Content.ReadAsStringAsync()))
        {
            var analytics = analyticsJson.RootElement.GetProperty("data");
            Assert.Equal(0, analytics.GetProperty("total").GetInt32());
            Assert.Equal("NO_DATA", analytics.GetProperty("qualification").GetString());
        }
        var adminGrant = await client.PostAsJsonAsync(creditPath, grantBody);
        Assert.Equal(HttpStatusCode.OK, adminGrant.StatusCode);
        using var grantJson = JsonDocument.Parse(await adminGrant.Content.ReadAsStringAsync());
        var grantData = grantJson.RootElement.GetProperty("data");
        Assert.Equal(harness.AdminUserId, grantData.GetProperty("actorAdminUserId").GetGuid());
        Assert.Equal(playerId, grantData.GetProperty("userId").GetGuid());
        Assert.Equal(25, grantData.GetProperty("amount").GetInt32());
        Assert.Equal("support credit", grantData.GetProperty("reason").GetString());

        var grantId = grantData.GetProperty("transactionId").GetGuid();
        var grantTime = grantData.GetProperty("createdAtUtc").GetDateTime();
        harness.Db.ChangeTracker.Clear();
        var walletTransaction = await harness.Db.WalletTransactions
            .SingleAsync(item => item.Id == grantId);
        Assert.Equal(harness.AdminUserId, walletTransaction.ActorAdminUserId);
        Assert.Equal(25, walletTransaction.Amount);
        Assert.Contains("support credit", walletTransaction.Description);
        Assert.Equal(grantTime, walletTransaction.CreatedAtUtc);

        var history = await client.GetAsync(
            $"/api/admin/wallet-transactions?userId={playerId}&type=ADMIN_GRANT");
        Assert.Equal(HttpStatusCode.OK, history.StatusCode);
        using var historyJson = JsonDocument.Parse(await history.Content.ReadAsStringAsync());
        var audit = Assert.Single(historyJson.RootElement.GetProperty("data")
            .GetProperty("items").EnumerateArray().ToArray());
        Assert.Equal(harness.AdminUserId, audit.GetProperty("actorAdminUserId").GetGuid());
        Assert.Equal("admin", audit.GetProperty("actorAdminUsername").GetString());
        Assert.Equal(playerId, audit.GetProperty("userId").GetGuid());
        Assert.Equal(25, audit.GetProperty("amount").GetInt32());
        Assert.Equal(grantId, audit.GetProperty("transactionId").GetGuid());
        Assert.Equal(grantTime, audit.GetProperty("createdAtUtc").GetDateTime());
    }

    [Fact, Trait("Category", "AdminApiHttp")]
    public async Task PaymentHistoryHttpEndpointUsesOnlyAuthenticatedOwner()
    {
        await using var harness = await AdminHarness.CreateAsync();
        var player = await harness.Db.Users
            .SingleAsync(item => item.Role == UserRole.PLAYER);
        var playerOrder = await harness.Db.PaymentOrders.AsNoTracking()
            .SingleAsync(item => item.UserId == player.Id);
        var adminOrder = await harness.Db.PaymentOrders.AsNoTracking()
            .SingleAsync(item => item.UserId == harness.AdminUserId);

        using var server = CreateHttpServer(harness.Db);
        using var client = server.CreateClient();
        client.DefaultRequestHeaders.Authorization = Bearer(CreateAccessToken(player));
        var playerResponse = await client.GetAsync("/api/payments/orders?page=1&pageSize=20");
        Assert.Equal(HttpStatusCode.OK, playerResponse.StatusCode);
        using var playerJson = JsonDocument.Parse(await playerResponse.Content.ReadAsStringAsync());
        var playerResult = playerJson.RootElement.GetProperty("data");
        var playerHistory = playerResult.GetProperty("items").EnumerateArray().ToArray();
        var playerItem = Assert.Single(playerHistory);
        Assert.Equal(playerOrder.PaymentOrderId,
            playerItem.GetProperty("paymentOrderId").GetGuid());
        Assert.Equal(playerOrder.Status.ToString(),
            playerItem.GetProperty("status").GetString());
        Assert.Equal(1, playerResult.GetProperty("totalItems").GetInt32());

        var admin = await harness.Db.Users.SingleAsync(item => item.Id == harness.AdminUserId);
        client.DefaultRequestHeaders.Authorization = Bearer(CreateAccessToken(admin));
        var adminResponse = await client.GetAsync("/api/payments/orders?page=1&pageSize=20");
        Assert.Equal(HttpStatusCode.OK, adminResponse.StatusCode);
        using var adminJson = JsonDocument.Parse(await adminResponse.Content.ReadAsStringAsync());
        var adminItem = Assert.Single(adminJson.RootElement.GetProperty("data")
            .GetProperty("items").EnumerateArray().ToArray());
        Assert.Equal(adminOrder.PaymentOrderId,
            adminItem.GetProperty("paymentOrderId").GetGuid());
        Assert.NotEqual(playerOrder.PaymentOrderId,
            adminItem.GetProperty("paymentOrderId").GetGuid());
    }

    [Fact, Trait("Category", "AdminApiHttp")]
    public async Task ExpiredAccessTokenIsRejectedByProtectedHttpEndpoint()
    {
        await using var harness = await AdminHarness.CreateAsync();
        var admin = await harness.Db.Users.SingleAsync(item => item.Id == harness.AdminUserId);
        using var server = CreateHttpServer(harness.Db);
        using var client = server.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            Bearer(CreateAccessToken(admin, expiryMinutes: -5));

        var response = await client.GetAsync("/api/admin/users");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);

        var player = await harness.Db.Users.SingleAsync(item => item.Role == UserRole.PLAYER);
        client.DefaultRequestHeaders.Authorization =
            Bearer(CreateAccessToken(player, expiryMinutes: -5));
        var playerResponse = await client.GetAsync("/api/payments/orders?page=1&pageSize=20");
        Assert.Equal(HttpStatusCode.Unauthorized, playerResponse.StatusCode);
    }

    [Fact, Trait("Category", "AdminApiUnit")]
    public async Task AdminGrantRequiresReasonWithoutChangingWalletOrLedger()
    {
        await using var harness = await AdminHarness.CreateAsync();
        var balanceBefore = await harness.Db.Wallets.AsNoTracking()
            .Where(item => item.UserId == harness.AdminUserId)
            .Select(item => item.Balance)
            .SingleAsync();
        var ledgerCountBefore = await harness.Db.WalletTransactions.CountAsync();

        var result = await harness.Service.GrantCreditsAsync(
            harness.AdminUserId,
            harness.AdminUserId,
            new AdminGrantCreditsRequest { Amount = 25, Reason = "  " });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCodes.ValidationError, result.ErrorCode);
        harness.Db.ChangeTracker.Clear();
        Assert.Equal(balanceBefore, await harness.Db.Wallets.AsNoTracking()
            .Where(item => item.UserId == harness.AdminUserId)
            .Select(item => item.Balance)
            .SingleAsync());
        Assert.Equal(ledgerCountBefore, await harness.Db.WalletTransactions.CountAsync());
    }

    [Fact, Trait("Category", "AdminApiUnit")]
    public async Task FailedAdminGrantRollsBackLedgerAndBalanceAndCanRetry()
    {
        await using var harness = await AdminHarness.CreateAsync();
        const string trigger = "fail_admin_grant_insert";
        await harness.Db.Database.ExecuteSqlRawAsync($"""
            CREATE TRIGGER "{trigger}"
            BEFORE INSERT ON "WalletTransactions"
            WHEN NEW."Type" = 'ADMIN_GRANT'
            BEGIN
                SELECT RAISE(ABORT, 'test failure');
            END;
            """);
        var balanceBefore = await harness.Db.Wallets.AsNoTracking()
            .Where(item => item.UserId == harness.AdminUserId)
            .Select(item => item.Balance)
            .SingleAsync();
        var ledgerCountBefore = await harness.Db.WalletTransactions.CountAsync();

        await Assert.ThrowsAsync<DbUpdateException>(() => harness.Service.GrantCreditsAsync(
            harness.AdminUserId,
            harness.AdminUserId,
            new AdminGrantCreditsRequest { Amount = 25, Reason = "retry after storage failure" }));

        harness.Db.ChangeTracker.Clear();
        Assert.Equal(balanceBefore, await harness.Db.Wallets.AsNoTracking()
            .Where(item => item.UserId == harness.AdminUserId)
            .Select(item => item.Balance)
            .SingleAsync());
        Assert.Equal(ledgerCountBefore, await harness.Db.WalletTransactions.CountAsync());

        await harness.Db.Database.ExecuteSqlRawAsync($"""DROP TRIGGER "{trigger}";""");
        var retry = await harness.Service.GrantCreditsAsync(
            harness.AdminUserId,
            harness.AdminUserId,
            new AdminGrantCreditsRequest { Amount = 25, Reason = "retry after storage failure" });

        Assert.True(retry.IsSuccess, retry.Message);
        harness.Db.ChangeTracker.Clear();
        Assert.Equal(balanceBefore + 25, await harness.Db.Wallets.AsNoTracking()
            .Where(item => item.UserId == harness.AdminUserId)
            .Select(item => item.Balance)
            .SingleAsync());
        Assert.Equal(ledgerCountBefore + 1, await harness.Db.WalletTransactions.CountAsync());
        Assert.Equal(harness.AdminUserId,
            (await harness.Db.WalletTransactions.SingleAsync(item => item.Id == retry.Data!.TransactionId))
            .ActorAdminUserId);
    }


    [Fact, Trait("Category", "AdminApiUnit")]
    public async Task AdminContractsDoNotExposeSensitiveFields()
    {
        await using var harness = await AdminHarness.CreateAsync();
        var detail = await harness.Service.GetPaymentAsync(harness.PaymentOrderId);
        var users = await harness.Service.GetUsersAsync(new AdminUsersQuery());
        var json = JsonSerializer.Serialize(new
        {
            Payment = detail.Data,
            Users = users.Data
        }).ToLowerInvariant();
        Assert.DoesNotContain("passwordhash", json);
        Assert.DoesNotContain("requestfingerprint", json);
        Assert.DoesNotContain("semanticfingerprint", json);
        Assert.DoesNotContain("idempotencykey", json);
        Assert.DoesNotContain("checksumkey", json);
        Assert.DoesNotContain("apikey", json);
    }

    [Theory, Trait("Category", "AdminApiUnit")]
    [InlineData("vi-VN")]
    [InlineData("en-US")]
    [InlineData("")]
    public async Task EconomyHistoryHttpRequiresAdminAndAuditsTheAuthenticatedActor(string culture)
    {
        System.Globalization.CultureInfo.CurrentCulture = new(culture);
        await using var harness = await AdminHarness.CreateAsync();
        var admin = await harness.Db.Users.SingleAsync(user => user.Id == harness.AdminUserId);
        var player = await harness.Db.Users.FirstAsync(user => user.Role == UserRole.PLAYER);
        using var server = CreateHttpServer(harness.Db);
        using var client = server.CreateClient();
        const string path = "/api/admin/economy/history";
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(path)).StatusCode);
        client.DefaultRequestHeaders.Authorization = Bearer(CreateAccessToken(player));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(path)).StatusCode);

        client.DefaultRequestHeaders.Authorization = Bearer(CreateAccessToken(admin));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(path + "?action=KICK_PLAYER")).StatusCode);
        foreach (var (easy, hard) in new[] { (.49m, 1m), (1m, 1.16m) })
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/admin/economy/rewards",
                new { policyKey = "REWARD_V1", easyMultiplier = easy, hardMultiplier = hard, auditReason = "Invalid limit" })).StatusCode);
        var saved = await client.PostAsJsonAsync("/api/admin/economy/rewards", new
        {
            policyKey = "REWARD_V1", win = 12, easyMultiplier = .5m, hardMultiplier = 1.15m, updatedByUserId = player.Id, auditReason = "HTTP audit test"
        });
        saved.EnsureSuccessStatusCode();
        var audit = await client.GetFromJsonAsync<ApiResponse<AdminPagedResponse<EconomyHistoryEntry>>>(path + "?action=REWARD_SAVE");
        var entry = Assert.Single(audit!.Data!.Items);
        Assert.Equal(admin.Id, entry.AdminUserId);
        Assert.Equal("HTTP audit test", entry.Reason);
        Assert.Equal(12, entry.After!.Value.GetProperty("win").GetInt32());
        Assert.False(entry.After.Value.TryGetProperty("updatedByUserId", out _));
    }

    private static void AssertAdminControllerRequiresAdminRole()
    {
        var attribute = Assert.Single(typeof(AdminController)
            .GetCustomAttributes(typeof(AuthorizeAttribute), true)
            .Cast<AuthorizeAttribute>());
        Assert.Equal(nameof(UserRole.ADMIN), attribute.Roles);
    }

    [Theory]
    [InlineData("vi-VN")]
    [InlineData("en-US")]
    [InlineData("")]
    public async Task RewardPreviewRequiresAdminAndDoesNotWriteEvenAnAuditRow(string culture)
    {
        System.Globalization.CultureInfo.CurrentCulture = new(culture);
        await using var harness = await AdminHarness.CreateAsync();
        using var server = CreateHttpServer(harness.Db);
        using var client = server.CreateClient();
        using var writes = harness.Db.Database.GetDbConnection().CreateCommand();
        writes.CommandText = "SELECT total_changes()";
        var before = await writes.ExecuteScalarAsync();
        var admin = await harness.Db.Users.SingleAsync(user => user.Id == harness.AdminUserId);
        var player = await harness.Db.Users.SingleAsync(user => user.Role == UserRole.PLAYER);
        const string path = "/api/admin/economy/rewards/preview";
        var request = new RewardPreviewRequest(new() { PolicyKey = "REWARD_V3", EasyMultiplier = .5m, HardMultiplier = 1.15m }, "Scene_A", "NORMAL",
            "WIN", "STANDARD", 120, 120, 1m, 4, 2, 0, true, false);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync(path, request)).StatusCode);
        client.DefaultRequestHeaders.Authorization = Bearer(CreateAccessToken(player));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(path, request)).StatusCode);
        client.DefaultRequestHeaders.Authorization = Bearer(CreateAccessToken(admin));
        foreach (var invalid in new[] { request with { ParticipationSeconds = 121 }, request with { Mode = "UNKNOWN" },
            request with { ObjectiveCompletion = 2 }, request with { MapId = "Salvage_SciFi" },
            request with { Settings = new() { EasyMultiplier = .49m } },
            request with { Settings = new() { HardMultiplier = 1.16m } },
            request with { Settings = new() { PolicyKey = "REWARD_V3", Maximum = 999 } } })
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(path, invalid)).StatusCode);
        var incomplete = new { request.Settings, request.Mode, request.Outcome, request.Difficulty, request.MapId, request.DurationSeconds };
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(path, incomplete)).StatusCode);
        var response = await client.PostAsJsonAsync(path, request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync()).GetProperty("data");
        Assert.Equal(320, result.GetProperty("credits").GetInt32());
        Assert.Equal(175, result.GetProperty("experience").GetInt64());
        Assert.Equal(before, await writes.ExecuteScalarAsync());
    }

    [Fact]
    public async Task PlayerPortalPaymentRoutesMatchRegisteredEndpoints()
    {
        await using var harness = await AdminHarness.CreateAsync();
        using var server = CreateHttpServer(harness.Db);
        var routes = server.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.RoutePattern.RawText?.StartsWith("api/payments/", StringComparison.Ordinal) == true)
            .SelectMany(endpoint => endpoint.Metadata.GetRequiredMetadata<IHttpMethodMetadata>().HttpMethods
                .Select(method => $"{method} /{endpoint.RoutePattern.RawText}"))
            .ToHashSet(StringComparer.Ordinal);
        string[] examples =
        [
            "GET /api/payments/catalog",
            "POST /api/payments/orders",
            "POST /api/payments/orders/{paymentOrderId:guid}/checkout",
            "GET /api/payments/orders",
            "GET /api/payments/orders/{paymentOrderId:guid}"
        ];
        Assert.Equal(5, examples.Distinct().Count());
        Assert.All(examples, example => Assert.Contains(example, routes));
    }

    [Fact]
    public async Task ShopCreationRequiresExplicitPriceAndAdminEvenForFreeItems()
    {
        await using var harness = await AdminHarness.CreateAsync();
        var db = harness.Db;
        using var server = CreateHttpServer(db);
        using var client = server.CreateClient();
        const string path = "/api/admin/economy/items";
        var itemId = Guid.Parse("13000000-0000-0000-0000-000000000001");
        var listing = new { itemName = "Jammo", description = "Character", reason = "Publish approved item" };
        var free = new { itemId, listing, price = 0, isActive = true };
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync(path, free)).StatusCode);
        client.DefaultRequestHeaders.Authorization = Bearer(CreateAccessToken(await db.Users.FirstAsync(x => x.Role == UserRole.PLAYER)));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(path, free)).StatusCode);
        client.DefaultRequestHeaders.Authorization = Bearer(CreateAccessToken(await db.Users.SingleAsync(x => x.Id == harness.AdminUserId)));
        var missingPrice = new { itemId = harness.ShopItemId, expectedPrice = 50, reason = "Review catalog price" };
        foreach (var endpoint in new[] { "/api/admin/economy/prices", "/api/admin/economy/prices/apply" })
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(endpoint, missingPrice)).StatusCode);
        Assert.Equal(50, await db.ShopItems.Where(x => x.ItemId == harness.ShopItemId).Select(x => x.Price).SingleAsync());
        var missing = await client.PostAsJsonAsync(path, new { itemId, listing, isActive = true });
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.False(await db.ShopItems.AnyAsync(x => x.ItemId == itemId));
        Assert.False(await db.AdminModerationActions.AnyAsync(x => x.TargetId == itemId));
        (await client.PostAsJsonAsync(path, free)).EnsureSuccessStatusCode();
        var created = await db.ShopItems.SingleAsync(x => x.ItemId == itemId);
        Assert.Equal(0, created.Price);
        Assert.Equal("CHARACTER", created.Category);
        Assert.Equal(harness.AdminUserId, (await db.AdminModerationActions.SingleAsync(x => x.TargetId == itemId)).AdminUserId);
    }

    [Fact]
    public async Task PaymentPackageChangesAreAdminOnlyAndPreserveOrdersAndAudit()
    {
        await using var harness = await AdminHarness.CreateAsync();
        var db = harness.Db;
        var admin = await db.Users.SingleAsync(x => x.Id == harness.AdminUserId);
        var player = await db.Users.SingleAsync(x => x.Username == "player");
        using var server = CreateHttpServer(db);
        using var client = server.CreateClient();
        const string path = "/api/admin/payment-packages";
        const string references = path + "/references";
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(references)).StatusCode);
        const string code = "WALLET_COIN_500";
        const string orders = "/api/payments/orders";
        var edit = new { productReference = code, expectedRevision = 0, displayName = "New", amount = 30000, walletCredit = 800, isActive = true };
        var order = new { productReference = code, expectedRevision = 0, provider = "PAYOS", idempotencyKey = "original" };
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(path)).StatusCode);
        client.DefaultRequestHeaders.Authorization = Bearer(CreateAccessToken(player));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(path, edit)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(references)).StatusCode);
        (await client.PostAsJsonAsync(orders, order)).EnsureSuccessStatusCode();
        var first = await db.PaymentOrders.AsNoTracking().SingleAsync(x => x.IdempotencyKey == "original");

        client.DefaultRequestHeaders.Authorization = Bearer(CreateAccessToken(admin));
        var codes = await client.GetFromJsonAsync<ApiResponse<string[]>>(references);
        Assert.Contains(code, codes!.Data!);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(path, edit with { walletCredit = int.MaxValue })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(path, edit with { walletCredit = 0 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(path, edit with { amount = -1 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(path, edit with { displayName = " " })).StatusCode);
        (await client.PostAsJsonAsync(path, edit)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(path, edit)).StatusCode);
        var change = await db.PaymentPackageVersions.SingleAsync();
        Assert.Equal(admin.Id, change.AdminUserId);
        Assert.Equal(500, JsonSerializer.Deserialize<PaymentPackage>(change.PreviousJson!)!.WalletCredit);
        var published = await client.GetFromJsonAsync<ApiResponse<PaymentCatalogResponse>>("/api/payments/catalog");
        var item = Assert.Single(published!.Data!.Items);
        Assert.Equal(("New", 30000m, 800, 1), (item.DisplayName, item.Amount, item.WalletCredit, item.Revision));

        client.DefaultRequestHeaders.Authorization = Bearer(CreateAccessToken(player));
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(orders, order with { idempotencyKey = "stale" })).StatusCode);
        (await client.PostAsJsonAsync(orders, order with { expectedRevision = 1, idempotencyKey = "new" })).EnsureSuccessStatusCode();
        var second = await db.PaymentOrders.SingleAsync(x => x.IdempotencyKey == "new");
        Assert.Equal((30000m, 800), (second.Amount, second.WalletCreditAmount!.Value));
        client.DefaultRequestHeaders.Authorization = Bearer(CreateAccessToken(admin));
        (await client.PostAsJsonAsync(path, edit with { expectedRevision = 1, isActive = false })).EnsureSuccessStatusCode();
        Assert.Empty((await client.GetFromJsonAsync<ApiResponse<PaymentCatalogResponse>>("/api/payments/catalog"))!.Data!.Items);
        var added = edit with { productReference = $"TOPUP_{Guid.NewGuid():N}", expectedRevision = -1 };
        (await client.PostAsJsonAsync(path, added)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(path, added)).StatusCode);
        var history = (await client.GetFromJsonAsync<ApiResponse<JsonElement>>(path))!.Data.GetProperty("history");
        Assert.Equal(3, history.GetArrayLength());
        Assert.Equal(admin.Username, history[0].GetProperty("admin").GetString());

        client.DefaultRequestHeaders.Authorization = Bearer(CreateAccessToken(player));
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync(orders, order with { idempotencyKey = "off" })).StatusCode);
        (await client.PostAsJsonAsync(orders, order)).EnsureSuccessStatusCode();
        var original = await db.PaymentOrders.AsNoTracking().SingleAsync(x => x.IdempotencyKey == "original");
        Assert.Equal((first.PaymentOrderId, 20000m, 500), (original.PaymentOrderId, original.Amount, original.WalletCreditAmount!.Value));
        (await client.PostAsJsonAsync(orders, order with { productReference = added.productReference,
            expectedRevision = 1, idempotencyKey = "added" })).EnsureSuccessStatusCode();
        Assert.False(await db.PaymentOrders.AnyAsync(x => x.IdempotencyKey == "stale" || x.IdempotencyKey == "off"));
    }

    [Fact]
    public async Task PlayerLogoutRevokesOnlyTheSignedInFamilyAndKeepsExistingGameSessions()
    {
        await using var harness = await AdminHarness.CreateAsync();
        var db = harness.Db;
        var player = await db.Users.SingleAsync(x => x.Username == "player");
        var jwt = Options.Create(new JwtSettings { Issuer = TestJwtIssuer, Audience = TestJwtAudience,
            SecretKey = TestJwtSecret, ExpiryMinutes = 5, RefreshTokenExpiryDays = 1 });
        var tokens = new JwtTokenService(jwt);
        var hasher = new BCryptPasswordHasher();
        var password = Guid.NewGuid().ToString("N");
        player.PasswordHash = hasher.Hash(password);
        await db.SaveChangesAsync();
        var auth = new AuthService(db, hasher, tokens, jwt);
        using var server = CreateHttpServer(db, auth);
        using var client = server.CreateClient();
        var web = (await auth.LoginAsync(new() { Username = player.Username, Password = password })).Data!;
        var game = (await auth.LoginAsync(new() { Username = player.Username, Password = password })).Data!;
        var rotated = (await auth.RefreshAsync(new() { RefreshToken = web.RefreshToken })).Data!;

        async Task<HttpStatusCode> Me(string token)
        {
            client.DefaultRequestHeaders.Authorization = Bearer(token);
            return (await client.GetAsync("/api/auth/me")).StatusCode;
        }

        var legacy = CreateAccessToken(player);
        Assert.Equal(HttpStatusCode.OK, await Me(legacy));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync("/api/auth/logout-current", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, await Me(web.AccessToken));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/admin/economy/history")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync("/api/auth/logout-current", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await Me(web.AccessToken));
        Assert.Equal(HttpStatusCode.Unauthorized, await Me(rotated.AccessToken));
        Assert.False((await auth.RefreshAsync(new() { RefreshToken = rotated.RefreshToken })).IsSuccess);
        Assert.Equal(HttpStatusCode.OK, await Me(legacy));
        Assert.Equal(HttpStatusCode.OK, await Me(game.AccessToken));
        var next = (await auth.RefreshAsync(new() { RefreshToken = game.RefreshToken })).Data!;
        Assert.Equal(HttpStatusCode.OK, await Me(next.AccessToken));
        (await client.PostAsJsonAsync("/api/auth/logout", new { next.RefreshToken })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Unauthorized, await Me(next.AccessToken));
    }

    [Fact]
    public async Task AdminSessionHttpHonorsExpiryLogoutAndLock()
    {
        await using var harness = await AdminHarness.CreateAsync();
        var db = harness.Db;
        var admin = await db.Users.SingleAsync(x => x.Id == harness.AdminUserId);
        var jwt = Options.Create(new JwtSettings { Issuer = TestJwtIssuer, Audience = TestJwtAudience,
            SecretKey = TestJwtSecret, ExpiryMinutes = 5, RefreshTokenExpiryDays = 1 });
        var tokens = new JwtTokenService(jwt);
        var auth = new AuthService(db, new BCryptPasswordHasher(), tokens, jwt);
        using var server = CreateHttpServer(db, auth);
        using var client = server.CreateClient();
        var first = Guid.NewGuid();
        var other = Guid.NewGuid();
        foreach (var id in new[] { first, other })
            db.RefreshSessions.Add(new RefreshSession { Id = Guid.NewGuid(), UserId = admin.Id, FamilyId = id,
                TokenHash = Guid.NewGuid().ToString("N"), CreatedAtUtc = DateTime.UtcNow, ExpiresAtUtc = DateTime.UtcNow.AddDays(1) });
        await db.SaveChangesAsync();
        const string path = "/api/admin/economy/history";
        var current = Bearer(tokens.GenerateToken(admin, first).AccessToken);
        var second = Bearer(tokens.GenerateToken(admin, other).AccessToken);
        client.DefaultRequestHeaders.Authorization = Bearer(CreateAccessToken(admin));
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(path)).StatusCode);
        jwt.Value.ExpiryMinutes = -5;
        client.DefaultRequestHeaders.Authorization = Bearer(tokens.GenerateToken(admin, first).AccessToken);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(path)).StatusCode);
        client.DefaultRequestHeaders.Authorization = current;
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync("/api/auth/logout-current", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(path)).StatusCode);
        client.DefaultRequestHeaders.Authorization = second;
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(path)).StatusCode);
        admin.Status = UserStatus.LOCKED;
        await db.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(path)).StatusCode);
    }

    private static TestServer CreateHttpServer(AppDbContext db, IAuthService? auth = null) =>
        new(new WebHostBuilder()
            .ConfigureServices(services =>
            {
                services.AddLogging();
                services.AddSingleton(db);
                services.AddSingleton(TimeProvider.System);
                services.AddSingleton(Options.Create(new PaymentCatalogSettings
                {
                    AllowedProviders = ["PAYOS"],
                    Products = [new PaymentProductSettings
                    {
                        ProductReference = "WALLET_COIN_500", Purpose = "WALLET_CREDIT", DisplayName = "Original",
                        Currency = "VND", Amount = 20000, WalletCreditAmount = 500, IsActive = true,
                        FulfillmentKind = "WALLET_CREDIT", ExpiresAfterMinutes = 30
                    }]
                }));
                services.AddScoped<IPaymentCatalogService, PaymentCatalogService>();
                if (auth != null) services.AddSingleton(auth);
                services.AddControllers()
                    .AddApplicationPart(typeof(AdminController).Assembly)
                    .AddJsonOptions(options =>
                        options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
                services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
                    .AddJwtBearer(options =>
                    {
                        if (auth != null) options.Events = new JwtBearerEvents { OnTokenValidated = async context =>
                        {
                            if (!await JwtTokenService.IsSessionActiveAsync(context.Principal, db, context.HttpContext.RequestAborted))
                                context.Fail("Session revoked");
                        } };
                        options.TokenValidationParameters = new TokenValidationParameters
                        {
                            ValidateIssuerSigningKey = true,
                            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(TestJwtSecret)),
                            ValidateIssuer = true,
                            ValidIssuer = TestJwtIssuer,
                            ValidateAudience = true,
                            ValidAudience = TestJwtAudience,
                            ValidateLifetime = true,
                            ClockSkew = TimeSpan.FromSeconds(30),
                            NameClaimType = ClaimTypes.Name,
                            RoleClaimType = ClaimTypes.Role
                        };
                    });
                services.AddAuthorization();
                services.AddScoped<IAdminQueryService>(_ => new AdminQueryService(db));
                services.AddScoped<IPaymentOrderService, PaymentOrderService>();
                services.AddScoped<IPaymentCheckoutService, UnusedPaymentCheckoutService>();
                services.AddScoped(_ => new AdminBalanceAnalyticsService(db));
                services.AddScoped(_ => new EconomyAdminService(db, TimeProvider.System));
                services.AddScoped(_ => new RemoteFixedBalanceAdminService(
                    db, TimeProvider.System, Options.Create(new MatchAuthoritySettings())));
            })
            .Configure(app =>
            {
                app.UseRouting();
                app.UseAuthentication();
                app.UseAuthorization();
                app.UseEndpoints(endpoints => endpoints.MapControllers());
            }));

    private const string TestJwtIssuer = "echo-protocol-tests";
    private const string TestJwtAudience = "echo-protocol-test-client";
    private const string TestJwtSecret = "test-jwt-signing-key-for-backend-integration-at-least-32-bytes";

    private static string CreateAccessToken(User user, int expiryMinutes = 5) =>
        new JwtTokenService(Options.Create(new JwtSettings
        {
            Issuer = TestJwtIssuer,
            Audience = TestJwtAudience,
            SecretKey = TestJwtSecret,
            ExpiryMinutes = expiryMinutes
        })).GenerateToken(user).AccessToken;

    private static AuthenticationHeaderValue Bearer(string token) =>
        new(JwtBearerDefaults.AuthenticationScheme, token);

    private sealed class UnusedPaymentCheckoutService : IPaymentCheckoutService
    {
        public Task<ServiceResult<PaymentCheckoutResponse>> CreateCheckoutAsync(
            Guid userId,
            Guid paymentOrderId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(ServiceResult<PaymentCheckoutResponse>.Failure(
                "Checkout is not used by this test host",
                ErrorCodes.PaymentOrderNotFound));
    }

    private static async Task<PolicyAuthorizationResult> EvaluateAdminPolicy(
        ClaimsPrincipal principal)
    {
        var services = new ServiceCollection()
            .AddLogging()
            .AddAuthorizationCore()
            .BuildServiceProvider();
        var authorization = services.GetRequiredService<IAuthorizationService>();
        var policy = new AuthorizationPolicyBuilder()
            .RequireAuthenticatedUser()
            .RequireRole(nameof(UserRole.ADMIN))
            .Build();
        var evaluator = new PolicyEvaluator(authorization);
        var context = new DefaultHttpContext { User = principal };
        var authentication = principal.Identity?.IsAuthenticated == true
            ? AuthenticateResult.Success(new AuthenticationTicket(principal, "Test"))
            : AuthenticateResult.NoResult();
        return await evaluator.AuthorizeAsync(policy, authentication, context, null);
    }

    private static ClaimsPrincipal Principal(UserRole role) => new(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
            new Claim(ClaimTypes.Role, role.ToString())
        ], "Test"));

    private sealed class AdminHarness : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;

        private AdminHarness(
            SqliteConnection connection,
            AppDbContext db,
            Guid adminUserId,
            Guid paymentOrderId,
            Guid shopItemId)
        {
            _connection = connection;
            Db = db;
            Service = new AdminQueryService(db);
            AdminUserId = adminUserId;
            PaymentOrderId = paymentOrderId;
            ShopItemId = shopItemId;
        }

        public AppDbContext Db { get; }
        public AdminQueryService Service { get; }
        public Guid AdminUserId { get; }
        public Guid PaymentOrderId { get; }
        public Guid ShopItemId { get; }

        public AppDbContext CreateSiblingDb() => new(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_connection).Options);

        public static async Task<AdminHarness> CreateAsync()
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(connection).Options);
            await db.Database.EnsureCreatedAsync();

            var admin = CreateUser("admin", UserRole.ADMIN, "Admin Display", Now.AddMinutes(-2));
            admin.Email = "admin@echo.invalid";
            var player = CreateUser("player", UserRole.PLAYER, "Player Display", Now.AddMinutes(-1));
            var shopItem = new ShopItem
            {
                ItemId = Guid.NewGuid(), ItemName = "Test Character",
                Description = "Admin API test fixture", Category = "CHARACTER", Price = 50,
                AssetReference = "test://admin/character", IsActive = true,
                CreatedAtUtc = Now.UtcDateTime, UpdatedAtUtc = Now.UtcDateTime
            };
            var purchaseId = Guid.NewGuid();
            var purchaseWalletTransactionId = Guid.NewGuid();
            var paymentOrderId = Guid.NewGuid();
            var fulfillmentWalletTransactionId = Guid.NewGuid();
            admin.Wallet!.Transactions.Add(new WalletTransaction
            {
                Id = purchaseWalletTransactionId,
                Type = WalletTransactionType.PURCHASE,
                Amount = -50, BalanceBefore = 500, BalanceAfter = 450,
                ReferenceId = purchaseId, Description = "Test purchase",
                CreatedAtUtc = Now.UtcDateTime
            });
            admin.Wallet.Transactions.Add(new WalletTransaction
            {
                Id = fulfillmentWalletTransactionId,
                Type = WalletTransactionType.PAYMENT_FULFILLMENT,
                Amount = 100, BalanceBefore = 450, BalanceAfter = 550,
                ReferenceId = paymentOrderId, Description = "Test payment fulfillment",
                CreatedAtUtc = Now.AddSeconds(1).UtcDateTime
            });
            admin.PurchaseTransactions.Add(new PurchaseTransaction
            {
                PurchaseId = purchaseId,
                ShopItem = shopItem,
                IdempotencyKey = "sensitive-purchase-key",
                PriceAtPurchase = 50,
                WalletTransactionId = purchaseWalletTransactionId,
                Status = PurchaseTransactionStatus.COMPLETED,
                CreatedAtUtc = Now.UtcDateTime,
                InventoryItem = new InventoryItem
                {
                    InventoryItemId = Guid.NewGuid(),
                    UserId = admin.Id,
                    ShopItem = shopItem,
                    Source = InventoryAcquisitionSource.PURCHASE,
                    AcquiredAtUtc = Now.UtcDateTime
                }
            });
            admin.PaymentOrders.Add(new PaymentOrder
            {
                PaymentOrderId = paymentOrderId,
                Provider = "PAYOS", ProviderOrderId = "provider-order",
                ProviderTransactionId = "provider-transaction",
                Purpose = "WALLET_CREDIT", ProductReference = "TEST_WALLET_PACK",
                Amount = 100, Currency = "VND", Status = PaymentOrderStatus.FULFILLED,
                IdempotencyKey = "sensitive-payment-key",
                RequestFingerprint = new string('A', 64),
                CreatedAtUtc = Now.UtcDateTime, UpdatedAtUtc = Now.AddSeconds(2).UtcDateTime,
                PaidAtUtc = Now.AddSeconds(1).UtcDateTime,
                FulfilledAtUtc = Now.AddSeconds(2).UtcDateTime,
                FulfillmentReference = "fulfillment-reference",
                Checkout = new PaymentCheckout
                {
                    Provider = "PAYOS", ProviderOrderId = "provider-order",
                    ProviderPaymentLinkId = "payment-link",
                    CheckoutUrl = "https://pay.test/order",
                    Status = PaymentCheckoutStatus.READY,
                    ReservedAtUtc = Now.UtcDateTime, ReadyAtUtc = Now.UtcDateTime
                },
                ProviderEvents =
                [
                    new PaymentProviderEvent
                    {
                        PaymentProviderEventId = Guid.NewGuid(), Provider = "PAYOS",
                        ProviderEventId = "event-1", ProviderOrderId = "provider-order",
                        Amount = 100, Currency = "VND",
                        NormalizedStatus = PaymentProviderEventStatus.PAID,
                        SemanticFingerprint = new string('B', 64),
                        VerificationStatus = "VERIFIED",
                        ReceivedAtUtc = Now.AddSeconds(1).UtcDateTime,
                        ProcessedAtUtc = Now.AddSeconds(2).UtcDateTime,
                        ProcessingOutcome = PaymentProviderEventOutcome.FULFILLED
                    }
                ],
                Fulfillment = new PaymentFulfillment
                {
                    FulfillmentReference = "fulfillment-reference",
                    Kind = PaymentFulfillmentKind.WALLET_CREDIT,
                    WalletTransactionId = fulfillmentWalletTransactionId,
                    CompletedAtUtc = Now.AddSeconds(2).UtcDateTime
                }
            });
            player.PaymentOrders.Add(new PaymentOrder
            {
                PaymentOrderId = Guid.NewGuid(), Provider = "PAYOS",
                Purpose = "WALLET_CREDIT", ProductReference = "OTHER_PRODUCT",
                Amount = 200, Currency = "VND", Status = PaymentOrderStatus.CREATED,
                IdempotencyKey = "other-key", RequestFingerprint = new string('C', 64),
                CreatedAtUtc = Now.AddMinutes(-1).UtcDateTime,
                UpdatedAtUtc = Now.AddMinutes(-1).UtcDateTime
            });

            db.Users.AddRange(admin, player);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            return new AdminHarness(connection, db, admin.Id, paymentOrderId, shopItem.ItemId);
        }

        public async ValueTask DisposeAsync()
        {
            await Db.DisposeAsync();
            await _connection.DisposeAsync();
        }

        private static User CreateUser(
            string username,
            UserRole role,
            string displayName,
            DateTimeOffset createdAt)
        {
            var userId = Guid.NewGuid();
            return new User
            {
                Id = userId,
                Email = $"{username}@echo.invalid",
                Username = username,
                PasswordHash = "sensitive-password-hash",
                Role = role,
                Status = UserStatus.ACTIVE,
                CreatedAt = createdAt.UtcDateTime,
                UpdatedAt = createdAt.UtcDateTime,
                PlayerProfile = new PlayerProfile
                {
                    Id = Guid.NewGuid(), DisplayName = displayName,
                    Level = 1, CreatedAt = createdAt.UtcDateTime,
                    UpdatedAt = createdAt.UtcDateTime
                },
                Wallet = new Wallet
                {
                    Id = Guid.NewGuid(), Balance = username == "admin" ? 550 : 100,
                    UpdatedAt = createdAt.UtcDateTime
                }
            };
        }
    }
}
