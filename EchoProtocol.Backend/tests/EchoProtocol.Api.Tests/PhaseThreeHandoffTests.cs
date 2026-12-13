using EchoProtocol.Api.DTOs.MatchAuthority;
using EchoProtocol.Api.Entities;
using EchoProtocol.Api.Enums;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace EchoProtocol.Api.Tests;

public sealed partial class MatchResultPostgreSqlIntegrationTests
{
    [Theory, Trait("Category", "M4PostgreSqlIntegration")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PhaseThreeHandoffKeepsBalanceAndSettlesOnceAfterReplay(bool testOnly)
    {
        await using var scope = await PostgresScope.CreateAsync();
        var seed = await scope.SeedMatchAsync(testOnly: testOnly, mapId: "SciFi");
        await using (var db = scope.CreateDbContext())
        {
            foreach (var id in new[] { seed.HostId, seed.PlayerId })
            {
                db.Wallets.Add(new Wallet { Id = Guid.NewGuid(), UserId = id, Balance = 100, UpdatedAt = Now.UtcDateTime });
                db.PlayerProfiles.Add(new PlayerProfile
                {
                    Id = Guid.NewGuid(), UserId = id, DisplayName = id.ToString("N"),
                    CreatedAt = Now.UtcDateTime, UpdatedAt = Now.UtcDateTime, Level = 1
                });
            }
            var match = await db.MatchAuthorityBindings.SingleAsync();
            match.LeaseExpiresAtUtc = Now.AddSeconds(-1).UtcDateTime;
            await db.SaveChangesAsync();
            var version = match.BalanceVersion;
            var hash = match.BalanceHash;
            var authority = CreateRemoteMatchService(db);
            var request = new TakeoverMatchAuthorityRequest { FusionSessionName = match.FusionSessionName, FusionActorNumber = 2 };
            for (var attempt = 0; attempt < 2; attempt++)
            {
                var transfer = await authority.TakeoverAsync(seed.PlayerId, seed.MatchId, request, default);
                Assert.True(transfer.IsSuccess, transfer.Message);
                Assert.Equal(seed.PlayerId, transfer.Data!.HostUserId);
                Assert.Equal(version, transfer.Data.BalanceVersion);
                Assert.Equal(hash, transfer.Data.BalanceHash);
                if (testOnly)
                {
                    Assert.Equal("RFB-1", transfer.Data.BalanceProtocolVersion);
                    Assert.False(string.IsNullOrEmpty(hash));
                }
            }
        }

        var result = CreateRequest(seed);
        var formerHost = result.Players.Single(player => player.UserId == seed.HostId);
        formerHost.Disconnected = true;
        formerHost.Survived = false;
        Assert.False((await SubmitAsync(scope, seed, result)).IsSuccess);
        var successor = seed with { HostId = seed.PlayerId, PlayerId = seed.HostId };
        var first = await SubmitAsync(scope, successor, result);
        Assert.True(first.IsSuccess, first.Message);
        Assert.False(first.Data!.IsReplay);
        Assert.True((await ProcessRewardAsync(scope, seed.MatchId)).IsSuccess);
        var replay = await SubmitAsync(scope, successor, result);
        Assert.True(replay.IsSuccess, replay.Message);
        Assert.True(replay.Data!.IsReplay);
        Assert.True((await ProcessRewardAsync(scope, seed.MatchId)).IsSuccess);

        await using var verify = scope.CreateDbContext();
        Assert.Equal(1, await verify.MatchConnectionEvents.CountAsync(e => e.Kind == MatchConnectionKind.HostTransferred));
        var stored = await verify.MatchResults.SingleAsync();
        Assert.Equal(seed.PlayerId, stored.SubmittedByUserId);
        Assert.Equal(MatchRewardStatus.Completed, stored.RewardStatus);
        var receipts = await verify.MatchRewardGrants.ToArrayAsync();
        var ledger = await verify.WalletTransactions.ToArrayAsync();
        Assert.Equal(2, receipts.Length);
        Assert.Equal(2, ledger.Length);
        var amount = testOnly ? 0 : 25;
        foreach (var id in new[] { seed.HostId, seed.PlayerId })
        {
            var wallet = await verify.Wallets.SingleAsync(w => w.UserId == id);
            var grant = Assert.Single(receipts, row => row.MatchId == seed.MatchId && row.UserId == id);
            var entry = Assert.Single(ledger, row => row.ReferenceId == seed.MatchId && row.WalletId == wallet.Id);
            Assert.Equal(wallet.Id, grant.WalletId);
            Assert.Equal(amount, grant.CurrencyAmount);
            Assert.Equal(testOnly ? 0L : 10L, grant.ExperiencePointsAwarded);
            Assert.Equal(WalletTransactionType.MATCH_REWARD, entry.Type);
            Assert.Equal(amount, entry.Amount);
            Assert.Equal(100, entry.BalanceBefore);
            Assert.Equal(100 + amount, entry.BalanceAfter);
            Assert.Equal(entry.BalanceAfter, wallet.Balance);
        }
    }
}
