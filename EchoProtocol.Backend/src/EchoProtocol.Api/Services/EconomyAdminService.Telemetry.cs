using System.Data;
using System.Text.Json;
using EchoProtocol.Api.Enums;
using Microsoft.EntityFrameworkCore;

namespace EchoProtocol.Api.Services;

public sealed partial class EconomyAdminService
{
    private sealed record UnlockPriceSnapshot(Guid ItemId, string ItemName, int RequiredLevel, int? Price);

    private static decimal? Percentile(IEnumerable<decimal> values, decimal percentile)
    {
        var sorted = values.Order().ToArray();
        return sorted.Length == 0 ? null : sorted[Math.Max(0, (int)Math.Ceiling(sorted.Length * percentile) - 1)];
    }

    private async Task<object> RewardAuditAsync(DateTime now, CancellationToken ct)
    {
        const int days = 30, detailLimit = 20;
        var from = ShopCatalogService.RentalDay(now).Start.AddDays(1 - days);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var matches = db.MatchResults.AsNoTracking().Where(MatchEligibility.ForProductionResults)
            .Where(result => result.EndedAtUtc >= from && result.EndedAtUtc <= now
                && result.Match.Status == MatchAuthorityStatus.Ended
                && result.PlayerCount > 0 && result.PlayerCount == result.Players.Count);
        var settlement = matches.Select(result => new
        {
            result.MatchId, result.Match.MapId, result.Match.Difficulty, result.EndedAtUtc,
            Expected = result.PlayerCount, Pending = result.RewardStatus == MatchRewardStatus.Pending,
            Received = result.Players.Count(player => player.RewardGrant != null && player.RewardGrant.ProcessedAtUtc <= now)
        });
        var status = await settlement.GroupBy(_ => 1).Select(group => new
        {
            Complete = group.Count(row => !row.Pending && row.Received == row.Expected),
            Pending = group.Count(row => row.Pending),
            Missing = group.Count(row => !row.Pending && row.Received < row.Expected)
        }).SingleOrDefaultAsync(ct) ?? new { Complete = 0, Pending = 0, Missing = 0 };
        var missing = await settlement.Where(row => !row.Pending && row.Received < row.Expected)
            .OrderByDescending(row => row.EndedAtUtc).ThenBy(row => row.MatchId)
            .Take(detailLimit).ToArrayAsync(ct);

        var receipts = await matches.Where(result => result.RewardStatus == MatchRewardStatus.Completed)
            .SelectMany(result => result.Players)
            .Where(player => player.RewardGrant != null && player.RewardGrant.ProcessedAtUtc <= now)
            .Select(player => new
            {
                player.MatchResult.Match.MapId, player.MatchResult.Match.Difficulty,
                Credits = player.RewardGrant!.CurrencyAmount,
                Experience = player.RewardGrant.ProgressionPolicyVersion != ""
                    && player.RewardGrant.ProgressionPolicyVersion != "LEGACY_UNVERSIONED"
                    ? (long?)player.RewardGrant.ExperiencePointsAwarded : null
            })
            .GroupBy(row => new { row.MapId, row.Difficulty })
            .Select(group => new { group.Key.MapId, group.Key.Difficulty,
                Credits = group.Sum(row => (long)row.Credits), Receipts = group.Count(),
                Experience = group.Sum(row => row.Experience ?? 0L), XpSamples = group.Count(row => row.Experience != null) })
            .OrderBy(row => row.MapId).ThenBy(row => row.Difficulty).ToArrayAsync(ct);
        var progression = await ProgressionReportAsync(from, now, ct);
        await transaction.CommitAsync(ct);
        var groups = receipts.GroupBy(row => new { MapId = RewardAuditMap(row.MapId), row.Difficulty })
            .Select(group => new
            {
                group.Key.MapId, group.Key.Difficulty, Credits = group.Sum(row => row.Credits),
                Receipts = group.Sum(row => row.Receipts), Experience = group.Sum(row => row.Experience),
                XpSamples = group.Sum(row => row.XpSamples),
                Mode = MatchContentCatalog.IsSalvage(group.Key.MapId) ? "SALVAGE"
                    : MatchContentCatalog.Entries.FirstOrDefault(entry => entry.Map == group.Key.MapId)?.Mode
            }).OrderBy(row => row.MapId).ThenBy(row => row.Difficulty).ToArray();
        var missingMatches = missing.Select(row => new { row.MatchId, MapId = RewardAuditMap(row.MapId),
            row.Difficulty, row.EndedAtUtc, row.Expected, row.Received }).ToArray();
        return new { Days = days, status.Complete, status.Pending, status.Missing, MissingMatches = missingMatches,
            XpSamples = receipts.Sum(row => row.XpSamples), Experience = receipts.Sum(row => row.Experience), Groups = groups,
            Progression = progression };
    }

    private async Task<object> ProgressionReportAsync(DateTime from, DateTime now, CancellationToken ct)
    {
        var results = db.MatchResults.AsNoTracking().Where(result => result.RewardStatus == MatchRewardStatus.Completed);
        // A recorded demo receipt is reportable without enabling demo rewards.
        var rewardedMatches = results.Where(MatchEligibility.ForProductionResults).Select(result => result.MatchId)
            .Union(results.Where(result => result.Match.MatchPurpose == MatchEligibility.Production
                && result.Eligibility == "DEMO_REWARDED_V1").Select(result => result.MatchId));
        var matchXp = db.MatchRewardGrants.AsNoTracking().Where(grant => grant.ProcessedAtUtc <= now
            && rewardedMatches.Contains(grant.MatchId));
        var adminXp = db.AdminExperienceGrants.AsNoTracking().Where(grant => grant.CreatedAtUtc <= now);
        var xpFrom = now.AddDays(-30);
        var experienceTotals = new
        {
            Gameplay = await matchXp.Where(grant => grant.ProcessedAtUtc >= xpFrom).SumAsync(grant => grant.ExperiencePointsAwarded, ct),
            Admin = await adminXp.Where(grant => grant.CreatedAtUtc >= xpFrom).SumAsync(grant => (long)grant.Amount, ct)
        };

        var fromMatches = matchXp
            .Where(grant => grant.ProcessedAtUtc >= from
                && grant.ExperiencePointsAwarded > 0 && grant.LevelBefore >= 1 && grant.LevelAfter > grant.LevelBefore)
            .Select(grant => new { grant.UserId, Before = grant.LevelBefore!.Value, After = grant.LevelAfter!.Value, FromAdmin = false });
        var fromAdmins = adminXp
            .Where(grant => grant.CreatedAtUtc >= from
                && grant.Amount > 0 && grant.LevelBefore >= 1 && grant.LevelAfter > grant.LevelBefore)
            .Select(grant => new { grant.UserId, Before = grant.LevelBefore, After = grant.LevelAfter, FromAdmin = true });

        var changes = await fromMatches.Concat(fromAdmins).Distinct().ToArrayAsync(ct);
        var milestones = Enumerable.Range(2, ProgressionCurveV3.LevelCap - 1)
            .Select(level =>
            {
                var reaching = changes.Where(change => change.Before < level && change.After >= level).ToArray();
                return new
                {
                    Level = level, Players = reaching.Select(change => change.UserId).Distinct().Count(),
                    MatchPlayers = reaching.Where(change => !change.FromAdmin).Select(change => change.UserId).Distinct().Count(),
                    AdminPlayers = reaching.Where(change => change.FromAdmin).Select(change => change.UserId).Distinct().Count()
                };
            }).Where(row => row.Players > 0).ToArray();

        var cosmeticCounts = await db.ProgressionCosmeticGrants.AsNoTracking().Where(grant => grant.GrantedAtUtc <= now)
            .GroupBy(grant => grant.RewardKey)
            .Select(group => new { RewardKey = group.Key, Received = group.Count(), InPeriod = group.Count(grant => grant.GrantedAtUtc >= from) })
            .ToArrayAsync(ct);
        var names = ProgressionCosmeticService.Catalog.ToDictionary(cosmetic => cosmetic.RewardKey, cosmetic => cosmetic.DisplayName);
        var cosmetics = cosmeticCounts.Select(row => new
            {
                row.RewardKey, Name = names.GetValueOrDefault(row.RewardKey, "Ngoại trang tiến trình cũ"), row.Received, row.InPeriod
            }).OrderByDescending(row => row.InPeriod).ThenBy(row => row.Name).ThenBy(row => row.RewardKey).ToArray();
        return new { experienceTotals, milestones, cosmetics };
    }

    private static string? RewardAuditMap(string? mapId) => mapId switch
    {
        "M2-MAP-1" => "SciFi",
        "EXPEDITION-SCENE-A" => "Scene_A",
        "PURGE-SCENE-B" => "Scene_B",
        _ => mapId
    };

    private async Task<object> WalletTelemetryAsync(CancellationToken ct)
    {
        var cutoff = clock.GetUtcNow().UtcDateTime.AddDays(-30);
        const int playerLimit = 2000, eventLimit = 20000;
        var wallets = await db.Wallets.AsNoTracking().OrderByDescending(w => w.UpdatedAt).ThenBy(w => w.Id)
            .Take(playerLimit + 1).Select(w => new { w.Id, w.UserId, w.Balance, CreatedAt = w.User.CreatedAt }).ToListAsync(ct);
        bool playersTruncated = wallets.Count > playerLimit;
        if (playersTruncated) wallets.RemoveAt(playerLimit);
        var walletIds = wallets.Select(w => w.Id).ToArray();
        var users = wallets.Select(w => w.UserId).ToArray();
        var ledger = await db.WalletTransactions.AsNoTracking().Where(t => walletIds.Contains(t.WalletId) && t.CreatedAtUtc >= cutoff)
            .OrderByDescending(t => t.CreatedAtUtc).ThenBy(t => t.Id).Take(eventLimit + 1)
            .Select(t => new { t.WalletId, t.Type, t.Amount, t.BalanceBefore, t.BalanceAfter, t.CreatedAtUtc, t.ReferenceId,
                Category = t.PurchaseTransaction == null ? null : t.PurchaseTransaction.ShopItem.Category }).ToListAsync(ct);
        bool ledgerTruncated = ledger.Count > eventLimit;
        if (ledgerTruncated) ledger.RemoveAt(eventLimit);
        var eligibleMatches = db.MatchResults.Where(MatchEligibility.ForProductionResults).Select(x => x.MatchId);
        var grants = await db.MatchRewardGrants.AsNoTracking().Where(g => users.Contains(g.UserId) &&
                g.ProcessedAtUtc >= cutoff && eligibleMatches.Contains(g.MatchId))
            .OrderByDescending(g => g.ProcessedAtUtc).ThenBy(g => g.Id).Take(eventLimit + 1)
            .Select(g => new { g.UserId, g.WalletId, g.MatchId, g.CurrencyAmount, g.ExperiencePointsAwarded,
                g.ProcessedAtUtc, g.UnlockedItemsJson, g.ResultPlayer.MatchResult.DurationSeconds }).ToListAsync(ct);
        bool grantsTruncated = grants.Count > eventLimit;
        if (grantsTruncated) grants.RemoveAt(eventLimit);
        var adminXp = await db.AdminExperienceGrants.AsNoTracking().Where(g => users.Contains(g.UserId) && g.CreatedAtUtc >= cutoff)
            .OrderByDescending(g => g.CreatedAtUtc).Take(eventLimit + 1)
            .Select(g => new { g.UserId, g.Amount, g.CreatedAtUtc }).ToListAsync(ct);
        bool adminXpTruncated = adminXp.Count > eventLimit;
        if (adminXpTruncated) adminXp.RemoveAt(eventLimit);
        var adminHistory = adminXp.ToLookup(g => g.UserId);
        var rewardLedger = ledger.Where(t => t.Type == WalletTransactionType.MATCH_REWARD)
            .ToLookup(t => (t.WalletId, t.ReferenceId));
        var prices = await db.ShopItems.AsNoTracking().ToDictionaryAsync(i => i.ItemId, i => i.Price, ct);
        var ledgerHistory = ledger.ToLookup(t => t.WalletId);
        var grantHistory = grants.ToLookup(g => g.UserId);
        var unlocks = new List<object>();
        var unlockEvents = grants.Where(g => g.UnlockedItemsJson != "[]").ToArray();
        foreach (var grant in unlockEvents.Take(200))
        {
            var reward = rewardLedger[(grant.WalletId, grant.MatchId)].SingleOrDefault();
            if (reward is null) continue;
            var wallet = wallets.Single(w => w.UserId == grant.UserId);
            var ownLedger = ledgerHistory[wallet.Id].Where(t => t.CreatedAtUtc <= grant.ProcessedAtUtc).ToArray();
            bool adminExperience = adminHistory[grant.UserId].Any(g => g.CreatedAtUtc <= grant.ProcessedAtUtc);
            var firstLedger = ownLedger.OrderBy(t => t.CreatedAtUtc).FirstOrDefault();
            var historyComplete = wallet.CreatedAt >= cutoff && firstLedger?.BalanceBefore == 0 && !ledgerTruncated && !grantsTruncated;
            foreach (var item in JsonSerializer.Deserialize<UnlockPriceSnapshot[]>(grant.UnlockedItemsJson) ?? [])
            {
                int price = item.Price ?? prices.GetValueOrDefault(item.ItemId);
                var affordAt = ownLedger.Where(t => t.BalanceAfter >= price).Select(t => (DateTime?)t.CreatedAtUtc).Min();
                unlocks.Add(new { grant.UserId, item.ItemId, item.ItemName, item.RequiredLevel,
                    UnlockedAtUtc = grant.ProcessedAtUtc, Price = price, PriceWasSnapshotted = item.Price.HasValue,
                    WalletAtUnlock = reward.BalanceAfter,
                    AffordabilityRatio = price > 0 ? (decimal?)reward.BalanceAfter / price : null,
                    ExternalFundsBeforeUnlock = ownLedger.Any(t => t.Type is WalletTransactionType.ADMIN_GRANT or WalletTransactionType.PAYMENT_FULFILLMENT or WalletTransactionType.EVENT_GIFT),
                    AdminExperienceBeforeUnlock = adminExperience,
                    HistoryComplete = historyComplete,
                    MinutesToUnlock = historyComplete && !adminExperience && !adminXpTruncated ? (decimal?)grantHistory[grant.UserId].Where(g =>
                        g.ProcessedAtUtc <= grant.ProcessedAtUtc).Sum(g => (decimal)g.DurationSeconds) / 60m : null,
                    UnlockGapWallMinutes = historyComplete && affordAt.HasValue
                        ? (decimal?)(grant.ProcessedAtUtc - affordAt.Value).TotalMinutes : null });
            }
        }
        var activity = grants.ToLookup(g => g.UserId);
        var cohorts = wallets.GroupBy(w => activity[w.UserId].Count() switch { < 5 => "0-4", < 20 => "5-19", _ => "20+" })
            .Select(group => new { MatchesInWindow = group.Key, Players = group.Count(),
                WalletP50 = Percentile(group.Select(w => (decimal)w.Balance), .5m),
                WalletP90 = Percentile(group.Select(w => (decimal)w.Balance), .9m),
                GameplayCredits = group.Sum(w => activity[w.UserId].Sum(g => (long)g.CurrencyAmount)),
                Purchases = ledger.Count(t => group.Any(w => w.Id == t.WalletId) && t.Type == WalletTransactionType.PURCHASE) }).ToArray();
        return new { Days = 30, PlayerLimit = playerLimit, EventLimit = eventLimit, Players = wallets.Count,
            PlayersTruncated = playersTruncated, LedgerTruncated = ledgerTruncated, GrantsTruncated = grantsTruncated,
            ExperienceSources = new { Gameplay = grants.Sum(g => g.ExperiencePointsAwarded),
                Admin = adminXp.Sum(g => (long)g.Amount), AdminGrants = adminXp.Count, AdminTruncated = adminXpTruncated },
            WalletP50 = Percentile(wallets.Select(w => (decimal)w.Balance), .5m),
            WalletP90 = Percentile(wallets.Select(w => (decimal)w.Balance), .9m),
            Flows = ledger.GroupBy(t => t.Type).Select(group => new { Source = group.Key.ToString(),
                Credits = group.Sum(t => (long)t.Amount), Transactions = group.Count() }).ToArray(),
            PurchasesByCategory = ledger.Where(t => t.Type == WalletTransactionType.PURCHASE)
                .GroupBy(t => t.Category ?? "UNKNOWN").Select(group => new { Category = group.Key,
                    CreditsSpent = -group.Sum(t => (long)t.Amount), Purchases = group.Count() }).ToArray(),
            Cohorts = cohorts, Unlocks = unlocks, UnlockEventsTruncated = unlockEvents.Length > 200,
            TimeBasis = "MinutesToUnlock sums match durations, including downed time, excluding lobby. UnlockGapWallMinutes includes offline/lobby time. Wallets are current, flows cover the sampled 30-day window." };
    }
}
