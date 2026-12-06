using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace EchoProtocol.Api.Tests;

public sealed partial class MatchResultPostgreSqlIntegrationTests
{
    [Bm04RestoreFact]
    public async Task IsolatedBackupRestorePreservesWalletOwnershipResultAndTelemetry()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var match = await scope.SeedRewardMatchAsync();
        var buyer = await scope.SeedPurchaseAsync();
        await using (var db = scope.CreateDbContext())
        {
            (await db.ShopItems.SingleAsync(item => item.ItemId == buyer.FirstItemId)).Category = "TEAM_TOOL";
            await db.SaveChangesAsync();
        }
        var purchase = await ProcessPurchaseAsync(scope, buyer.UserId, buyer.FirstItemId, "restore-fixture");
        Assert.True(purchase.IsSuccess, purchase.Message);

        await MongoTelemetryEventRepositoryIntegrationTests.WithRestoreFixtureAsync(match.MatchId, async database =>
        {
            var script = Environment.GetEnvironmentVariable("ECHO_BM04_RESTORE_SCRIPT")!;
            var start = new ProcessStartInfo("bash") { UseShellExecute = false };
            start.ArgumentList.Add(script);
            start.ArgumentList.Add(scope.Schema);
            start.ArgumentList.Add(database);
            using var process = Process.Start(start)!;
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
            try
            {
                await process.WaitForExitAsync(timeout.Token);
                Assert.Equal(0, process.ExitCode);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                throw;
            }
        });
    }
}

public sealed class Bm04RestoreFactAttribute : FactAttribute
{
    public Bm04RestoreFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ECHO_BM04_RESTORE_SCRIPT")))
            Skip = "Requires the isolated CI PostgreSQL/MongoDB backup and restore containers.";
    }
}
