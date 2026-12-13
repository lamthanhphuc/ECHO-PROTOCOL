using System.Security.Claims;
using System.Text.Json;
using EchoProtocol.Api.Common;
using EchoProtocol.Api.Configurations;
using EchoProtocol.Api.Controllers;
using EchoProtocol.Api.Entities;
using EchoProtocol.Api.Enums;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace EchoProtocol.Api.Tests;

public sealed partial class MatchResultPostgreSqlIntegrationTests
{
    private static ControllerContext PhaseTwoContext(Guid id) => new()
    {
        HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, id.ToString())], "test")) }
    };

    [Fact]
    public async Task PhaseTwoChatConcurrentWritersCannotOverwrite()
    {
        await using var scope = await PostgresScope.CreateAsync();
        await using var left = scope.CreateDbContext();
        await using var right = scope.CreateDbContext();
        var a = new ChatWordsController(left) { ControllerContext = PhaseTwoContext(Guid.NewGuid()) };
        var b = new ChatWordsController(right) { ControllerContext = PhaseTwoContext(Guid.NewGuid()) };
        var first = await Task.WhenAll(a.Update(new(["first"]), default), b.Update(new(["second"]), default));
        Assert.Single(first.OfType<OkObjectResult>());
        Assert.Single(first.OfType<ConflictObjectResult>());
        left.ChangeTracker.Clear();
        right.ChangeTracker.Clear();
        var revision = (await left.ChatWordPolicies.SingleAsync()).UpdatedAtUtc;
        Assert.Equal(revision, (await right.ChatWordPolicies.SingleAsync()).UpdatedAtUtc);
        var saves = await Task.WhenAll(a.Update(new(["left"], revision), default), b.Update(new(["right"], revision), default));
        var winner = Assert.IsType<ApiResponse<ChatWordsResponse>>(Assert.Single(saves.OfType<OkObjectResult>()).Value);
        Assert.Single(saves.OfType<ConflictObjectResult>());
        await using var verify = scope.CreateDbContext();
        var stored = await verify.ChatWordPolicies.SingleAsync();
        Assert.Equal(winner.Data!.UpdatedAtUtc, stored.UpdatedAtUtc);
        Assert.Equal(winner.Data.Words, JsonSerializer.Deserialize<string[]>(stored.WordsJson));
    }

    [Fact]
    public async Task PhaseTwoOpeningIsIndependentOfFiltersAndDoesNotGrantCredits()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedPurchaseAsync(375);
        await using var db = scope.CreateDbContext();
        var controller = new PlayerController(null!, null!) { ControllerContext = PhaseTwoContext(seed.UserId) };
        async Task Check(string source, int net, int difference)
        {
            var response = await controller.WalletTransactions(db, default, type: WalletTransactionType.PURCHASE);
            var data = Assert.IsType<ApiResponse<object>>(Assert.IsType<OkObjectResult>(response).Value).Data;
            var totals = JsonSerializer.SerializeToElement(data).GetProperty("reconciliation");
            Assert.Equal(source, totals.GetProperty("OpeningSource").GetString());
            Assert.Equal(375, totals.GetProperty("Opening").GetInt32());
            Assert.Equal(net, totals.GetProperty("Net").GetInt32());
            Assert.Equal(difference, totals.GetProperty("Difference").GetInt32());
        }
        await Check("WALLET_ONLY", 0, 0);
        Assert.False(await db.WalletTransactions.AnyAsync());
        var wallet = await db.Wallets.SingleAsync();
        wallet.Balance += 25;
        db.WalletTransactions.Add(new WalletTransaction
        {
            Id = Guid.NewGuid(), WalletId = wallet.Id, Type = WalletTransactionType.EVENT_GIFT,
            Amount = 25, BalanceBefore = 375, BalanceAfter = 400, ReferenceId = Guid.NewGuid(), CreatedAtUtc = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
        await Check("FIRST_TRANSACTION", 25, 0);
        await Check("FIRST_TRANSACTION", 25, 0);
        wallet.Balance++;
        await db.SaveChangesAsync();
        await Check("FIRST_TRANSACTION", 25, 1);
        Assert.Equal(1, await db.WalletTransactions.CountAsync());
    }

    [Theory]
    [InlineData(false, true, false, true)]
    [InlineData(true, true, false, true)]
    [InlineData(true, true, true, true)]
    [InlineData(false, false, false, true)]
    [InlineData(true, false, false, false)]
    [InlineData(true, false, true, true)]
    public void PhaseTwoProductionDemoPolicy(bool enabled, bool unlimited, bool bounded, bool allowed)
    {
        var settings = new MatchAuthoritySettings
        {
            AllowRewardedDemos = enabled, RewardedDemosWithoutExpiry = unlimited,
            RewardedDemosUntilUtc = bounded ? DateTimeOffset.UnixEpoch : null
        };
        Assert.Equal(allowed, settings.HasValidDemoPolicy());
    }
}
