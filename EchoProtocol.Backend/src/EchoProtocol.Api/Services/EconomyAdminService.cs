using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Text.Json.Serialization;
using EchoProtocol.Api.Common;
using EchoProtocol.Api.Data;
using EchoProtocol.Api.Entities;
using EchoProtocol.Api.Enums;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace EchoProtocol.Api.Services;

public sealed record ProposeShopPrice(Guid ItemId, int ExpectedPrice,
    [property: JsonRequired] [Range(0, 1000000)] int Price, [Required, StringLength(500, MinimumLength = 10)] string Reason,
    [Range(1, ProgressionCurveV3.LevelCap)] int? RequiredLevel = null, int? ExpectedRequiredLevel = null);

public sealed record ChangeShopAvailability(bool IsActive, DateTimeOffset ExpectedUpdatedAtUtc,
    [Required, StringLength(500, MinimumLength = 10)] string Reason,
    bool UpdateSchedule = false, DateTimeOffset? SaleStartsAtUtc = null, DateTimeOffset? SaleEndsAtUtc = null);

public sealed record ReviewShopPrice([Required] bool? Approve, [Required, StringLength(500, MinimumLength = 10)] string Reason);

public sealed partial class EconomyAdminService(AppDbContext db, TimeProvider clock)
{
    public async Task<ServiceResult<object>> GetAsync(Guid admin, CancellationToken ct,
        bool includeRewardAudit = false, bool includeItemUsage = false, int batchPage = 1, Guid? batchItemId = null)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var (start, end) = ShopCatalogService.RentalDay(now);
        var rentalFrom = start.AddDays(-29);
        var rentals = ShopCatalogService.DailyRentalPurchases(db, rentalFrom, end).AsNoTracking();
        var rentalCounts = await rentals.GroupBy(purchase => purchase.ShopItemId)
            .Select(group => new
            {
                ItemId = group.Key,
                SoldToday = group.Count(purchase => purchase.CreatedAtUtc >= start),
                CompletedLast30Days = group.Count(purchase => purchase.Status == PurchaseTransactionStatus.COMPLETED
                    && purchase.CreatedAtUtc <= now),
                CreditsSpent = group.Where(purchase => purchase.Status == PurchaseTransactionStatus.COMPLETED
                    && purchase.CreatedAtUtc <= now).Sum(purchase => (long)purchase.PriceAtPurchase)
            }).ToArrayAsync(ct);
        var soldToday = rentalCounts.Where(row => row.SoldToday > 0).ToDictionary(row => row.ItemId, row => row.SoldToday);
        var rentalsLast30Days = rentalCounts.Where(row => row.CompletedLast30Days > 0)
            .ToDictionary(row => row.ItemId, row => row.CompletedLast30Days);
        const int repeatWindowDays = 7;
        var matureBy = now.AddDays(-repeatWindowDays);
        var completedRentals = rentals.Where(purchase => purchase.Status == PurchaseTransactionStatus.COMPLETED
            && purchase.CreatedAtUtc <= now);
        var earlierRentals = db.PurchaseTransactions.AsNoTracking().Where(purchase => purchase.ExpiresAtUtc != null
            && purchase.Status == PurchaseTransactionStatus.COMPLETED && purchase.CreatedAtUtc < rentalFrom);
        var repeatCounts = await completedRentals.GroupBy(purchase => new { purchase.ShopItemId, purchase.UserId })
            .Select(group => new { group.Key.ShopItemId, group.Key.UserId, FirstAt = group.Min(purchase => purchase.CreatedAtUtc) })
            .Where(first => first.FirstAt <= matureBy && !earlierRentals.Any(purchase => purchase.ShopItemId == first.ShopItemId
                && purchase.UserId == first.UserId))
            .Select(first => new
            {
                first.ShopItemId,
                Repeated = completedRentals.Any(purchase => purchase.ShopItemId == first.ShopItemId
                    && purchase.UserId == first.UserId && purchase.CreatedAtUtc > first.FirstAt
                    && purchase.CreatedAtUtc <= first.FirstAt.AddDays(repeatWindowDays))
            })
            .GroupBy(first => first.ShopItemId)
            .Select(group => new { ItemId = group.Key, Observed = group.Count(), Repeated = group.Count(first => first.Repeated) })
            .ToDictionaryAsync(row => row.ItemId, ct);
        var rentalStats = rentalCounts.Where(row => row.CompletedLast30Days > 0).ToDictionary(row => row.ItemId,
            row =>
            {
                var repeat = repeatCounts.GetValueOrDefault(row.ItemId);
                return new { row.CreditsSpent, Observed = repeat?.Observed ?? 0, Repeated = repeat?.Repeated ?? 0 };
            });

        var items = await db.ShopItems.AsNoTracking().OrderBy(x => x.ItemName).ThenBy(x => x.ItemId)
            .Select(x => new { x.ItemId, x.ItemName, x.Description, x.Category, x.Price, x.RequiredLevel, x.IsActive, x.UpdatedAtUtc, x.SaleStartsAtUtc, x.SaleEndsAtUtc, x.DailyRentalLimit }).ToArrayAsync(ct);
        var availabilityHistory = await db.AdminModerationActions.AsNoTracking()
            .Where(x => x.Action == "SHOP_CREATE" || x.Action == "SHOP_EDIT" || x.Action == "SHOP_LIST" || x.Action == "SHOP_UNLIST" || x.Action == "SHOP_SCHEDULE" || x.Action == "SHOP_TOOL_RENTAL")
            .OrderByDescending(x => x.CreatedAtUtc).Take(30).ToArrayAsync(ct);
        var proposals = await db.Set<ShopPriceProposal>().AsNoTracking().OrderBy(x => x.Status == "PENDING" ? 0 : 1)
            .ThenByDescending(x => x.ProposedAtUtc).Take(100).ToArrayAsync(ct);
        const int batchSize = 100;
        var batches = db.ShopSaleBatches.AsNoTracking();
        if (batchItemId.HasValue) batches = batches.Where(x => x.ShopItemId == batchItemId.Value);
        var batchPages = (int)Math.Ceiling(await batches.CountAsync(ct) / (double)batchSize);
        batchPage = Math.Clamp(batchPage, 1, Math.Max(1, batchPages));
        var recentBatches = await batches.OrderByDescending(x => x.StartsAtUtc).ThenBy(x => x.Id)
            .Skip((batchPage - 1) * batchSize).Take(batchSize).ToArrayAsync(ct);
        var batchIds = recentBatches.Select(batch => batch.Id).ToArray();
        var batchPurchases = await db.PurchaseTransactions.AsNoTracking()
            .Where(purchase => purchase.ShopSaleBatchId != null && batchIds.Contains(purchase.ShopSaleBatchId.Value)
                && purchase.Status == PurchaseTransactionStatus.COMPLETED && purchase.CreatedAtUtc <= now)
            .GroupBy(purchase => purchase.ShopSaleBatchId!.Value)
            .Select(group => new { BatchId = group.Key, Purchases = group.Count(),
                CreditsCollected = group.Sum(purchase => (long)purchase.PriceAtPurchase) })
            .ToDictionaryAsync(row => row.BatchId, ct);
        var saleBatches = recentBatches.Select(batch =>
        {
            var totals = batchPurchases.GetValueOrDefault(batch.Id);
            return new
            {
                batch.Id, batch.ShopItemId, batch.StartsAtUtc, batch.EndsAtUtc, batch.EndedEarlyAtUtc, batch.ReturnToRegularSale,
                batch.Quantity, batch.SoldCount, State = batch.StateAt(now),
                Purchases = totals?.Purchases ?? 0, CreditsCollected = totals?.CreditsCollected ?? 0
            };
        }).ToArray();
        var rewards = await db.RewardConfigurations.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == RewardConfiguration.SharedId, ct)
            ?? new RewardConfiguration { PolicyKey = RewardPolicyV3.PolicyVersion };
        return ServiceResult<object>.Success(new { items,
            AvailableItems = ShopCatalogSeeder.AuthoredItems.Where(def => items.All(x => x.ItemId != def.ItemId)
                && (ShopCatalogSeeder.ParentItemId(def.ItemId) is not Guid parent || items.Any(x => x.ItemId == parent)))
                .Select(def => new { def.ItemId, def.ItemName, def.Description, def.Category, def.Price }),
            proposals, availabilityHistory, saleBatches, batchPage, batchPages, batchItemId,
            ToolRentalSoldToday = soldToday, ToolRentalCountLast30Days = rentalsLast30Days,
            ToolRentalStatsLast30Days = rentalStats, Rewards = rewards,
            RewardPolicy = rewards.PolicyKey, MaximumCurrencyPerMatch = rewards.Maximum,
            RewardTelemetry = await RewardTelemetryAsync(ct), WalletTelemetry = await WalletTelemetryAsync(now, ct),
            RewardAudit = includeRewardAudit ? await RewardAuditAsync(now, ct) : null,
            ItemUsage = includeItemUsage ? await ItemUsageAsync(now, ct) : null });
    }

    private async Task<object> RewardTelemetryAsync(CancellationToken ct)
    {
        var cutoff = clock.GetUtcNow().UtcDateTime.AddDays(-30);
        const int limit = 2000;
        var rows = await db.MatchResults.AsNoTracking().Where(MatchEligibility.ForProductionResults).Where(x => x.EndedAtUtc >= cutoff &&
                x.RewardStatus == MatchRewardStatus.Completed && x.DurationSeconds > 0)
            .OrderByDescending(x => x.EndedAtUtc).ThenBy(x => x.MatchId).Take(limit + 1)
            .Select(x => new { x.MatchId, x.Match.MapId, x.Match.Difficulty, x.PlayerCount,
                x.Match.RewardPolicyVersion, x.DurationSeconds, x.Outcome,
                HasDisconnect = x.Players.Any(p => p.Disconnected) }).ToListAsync(ct);
        bool truncated = rows.Count > limit;
        if (truncated) rows.RemoveAt(limit);
        var ids = rows.Select(x => x.MatchId).ToArray();
        var grants = (await db.MatchRewardGrants.AsNoTracking().Where(x => ids.Contains(x.MatchId))
            .Select(x => new { x.MatchId, x.CurrencyAmount, x.ExperiencePointsAwarded }).ToListAsync(ct))
            .ToLookup(x => x.MatchId);
        var cohorts = rows.GroupBy(x => new { x.MapId, x.Difficulty, x.PlayerCount, x.RewardPolicyVersion })
            .Select(group =>
            {
                var wins = group.Where(x => x.Outcome == MatchOutcome.WIN && !x.HasDisconnect)
                    .Select(x => x.DurationSeconds / 60m).Order().ToArray();
                decimal? median = wins.Length == 0 ? null : wins.Length % 2 == 1 ? wins[wins.Length / 2]
                    : (wins[wins.Length / 2 - 1] + wins[wins.Length / 2]) / 2m;
                decimal playerHours = group.Sum(x => (decimal)x.DurationSeconds * x.PlayerCount) / 3600m;
                return new { group.Key.MapId, group.Key.Difficulty, group.Key.PlayerCount, group.Key.RewardPolicyVersion,
                    Matches = group.Count(), EligibleWins = wins.Length, MedianWinMinutes = median,
                    SuggestedReferenceMinutes = wins.Length >= 50 ? median : null,
                    CreditsPerPlayerHour = group.Sum(x => grants[x.MatchId].Sum(g => (decimal)g.CurrencyAmount)) / playerHours,
                    XpPerPlayerHour = group.Sum(x => grants[x.MatchId].Sum(g => (decimal)g.ExperiencePointsAwarded)) / playerHours };
            }).OrderBy(x => x.MapId).ThenBy(x => x.Difficulty).ThenBy(x => x.PlayerCount).ToArray();
        var normalExpeditionWinCredits = rows.Where(x => x.Difficulty == "NORMAL"
                && (x.MapId == "SciFi" || x.MapId == "Scene_A")
                && x.Outcome == MatchOutcome.WIN && !x.HasDisconnect)
            .SelectMany(x => grants[x.MatchId]).Select(x => x.CurrencyAmount).Order().ToArray();
        int middle = normalExpeditionWinCredits.Length / 2;
        int? normalExpeditionWinCreditsMedian = normalExpeditionWinCredits.Length == 0 ? null :
            (int)Math.Round((normalExpeditionWinCredits[middle] +
                normalExpeditionWinCredits[(normalExpeditionWinCredits.Length - 1) / 2]) / 2m, MidpointRounding.AwayFromZero);

        return new { Days = 30, Limit = limit, Truncated = truncated, Cohorts = cohorts,
            NormalExpeditionWinCreditsMedian = normalExpeditionWinCreditsMedian,
            NormalExpeditionWinGrants = normalExpeditionWinCredits.Length };

    }

    public async Task<ServiceResult<object>> SaveRewardsAsync(Guid admin, RewardConfiguration rewards, CancellationToken ct)
    {
        if (rewards.PolicyKey is not ("REWARD_V1" or "REWARD_V2" or "REWARD_V3"))
            return Fail("Invalid reward policy", ErrorCodes.ValidationError);
        if (rewards.PolicyKey == "REWARD_V2" && !rewards.HasValidV2Settings())
            return Fail("Invalid V2 reward settings", ErrorCodes.ValidationError);
        if (rewards.AuditReason?.Length > 500)
            return Fail("Lý do dài tối đa 500 ký tự.", ErrorCodes.ValidationError);
        var expectedEffectiveAtUtc = rewards.EffectiveAtUtc;
        if (rewards.PolicyKey == "REWARD_V3" && !rewards.HasValidV3Settings())
            return ServiceResult<object>.Failure("Invalid V3 reward configuration", ErrorCodes.ValidationError);

        rewards.Id = RewardConfiguration.SharedId;
        rewards.UpdatedByUserId = admin;

        var current = await db.RewardConfigurations.FindAsync(new object[] { rewards.Id }, ct);
        if (current != null && current.EffectiveAtUtc != expectedEffectiveAtUtc)
            return Fail("Mức thưởng vừa được cập nhật. Hãy tải lại rồi thử lại.");
        if (rewards.PolicyKey is "REWARD_V2" or "REWARD_V3")
        {
            var legacy = await db.MatchAuthorityBindings.Where(m => m.RewardPolicyVersion == null &&
                (m.Status == MatchAuthorityStatus.InMatch || db.MatchResults.Any(r =>
                    r.MatchId == m.MatchId && r.RewardStatus == MatchRewardStatus.Pending))).ToListAsync(ct);
            if (legacy.Count > 0 && current?.PolicyKey is "REWARD_V2" or "REWARD_V3")
                return Fail("Còn trận cũ chưa có cấu hình thưởng V1 để xử lý an toàn.", ErrorCodes.Conflict);
            var previous = current ?? new RewardConfiguration { PolicyKey = "REWARD_V1", Participation = 20,
                Objective = 30, Win = 50, Survival = 20, Contribution = 10, Disconnected = 10, Maximum = 130 };
            var snapshot = System.Text.Json.JsonSerializer.Serialize(previous);
            foreach (var match in legacy)
            {
                match.RewardPolicyVersion = "REWARD_V1";
                match.ProgressionPolicyVersion = "PROGRESSION_V1";
                match.RewardConfigurationJson = snapshot;
            }
        }
        var before = RewardHistorySnapshot(current ?? new RewardConfiguration { PolicyKey = RewardPolicyV3.PolicyVersion });
        // PostgreSQL stores microseconds. Use the persisted precision in the response and concurrency check.
        const long ticksPerMicrosecond = TimeSpan.TicksPerMicrosecond;
        var nowTicks = clock.GetUtcNow().UtcDateTime.Ticks;
        var storedTicks = nowTicks - nowTicks % ticksPerMicrosecond;
        if (current != null)
        {
            var previousTicks = current.EffectiveAtUtc.Ticks;
            storedTicks = Math.Max(storedTicks, previousTicks - previousTicks % ticksPerMicrosecond + ticksPerMicrosecond);
        }
        rewards.EffectiveAtUtc = new DateTime(storedTicks, DateTimeKind.Utc);
        RecordEconomyChange(admin, rewards.Id, "REWARD_SAVE", rewards.EffectiveAtUtc,
            before, RewardHistorySnapshot(rewards), rewards.AuditReason);
        rewards.AuditReason = null;
        if (current == null) db.RewardConfigurations.Add(rewards);
        else db.Entry(current).CurrentValues.SetValues(rewards);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException error) when (error.GetBaseException() is PostgresException { SqlState: "23505" })
        {
            return Fail("Mức thưởng vừa được cập nhật. Hãy tải lại rồi thử lại.");
        }
        catch (DbUpdateConcurrencyException)
        {
            return Fail("Mức thưởng vừa được cập nhật. Hãy tải lại rồi thử lại.");
        }
        return ServiceResult<object>.Success(rewards);
    }

    public async Task<ServiceResult<object>> ProposeAsync(Guid admin, ProposeShopPrice request, CancellationToken ct)
    {
        if (request.Price is < 0 or > 1000000 || request.Reason.Trim().Length < 10)
            return Fail("Giá hoặc lý do không hợp lệ.", ErrorCodes.ValidationError);
        if (request.RequiredLevel is < 1 or > ProgressionCurveV3.LevelCap ||
            (request.RequiredLevel.HasValue && !request.ExpectedRequiredLevel.HasValue))
            return Fail($"Cấp mua phải từ 1 đến {ProgressionCurveV3.LevelCap}.", ErrorCodes.ValidationError);
        var item = await db.ShopItems.AsNoTracking().SingleOrDefaultAsync(x => x.ItemId == request.ItemId, ct);
        if (item is null || !ShopItemCategories.IsSupported(item.Category))
            return Fail("Mặt hàng không có giá được quản trị.", ErrorCodes.NotFound);
        if (request.ExpectedPrice != item.Price ||
            (request.RequiredLevel.HasValue && request.ExpectedRequiredLevel != item.RequiredLevel))
            return Fail("Mặt hàng đã thay đổi. Hãy tải lại.");
        if (request.Price == item.Price && (request.RequiredLevel ?? item.RequiredLevel) == item.RequiredLevel)
            return Fail("Không có thay đổi giá hoặc cấp mua.");
        if (item.Category == ShopItemCategories.TeamTool && request.RequiredLevel is > 1 &&
            item.ItemId.ToString() is not ("12000000-0000-0000-0000-000000000006" or "12000000-0000-0000-0000-000000000001"))
            return Fail("Công cụ đội thiết yếu phải mở từ cấp 1.", ErrorCodes.ValidationError);
        var proposal = new ShopPriceProposal
        {
            Id = Guid.NewGuid(), ItemId = item.ItemId, PreviousPrice = item.Price, ProposedPrice = request.Price,
            ItemUpdatedAtUtc = item.UpdatedAtUtc, ProposedByUserId = admin, ProposedAtUtc = clock.GetUtcNow().UtcDateTime,
            Reason = request.Reason.Trim()
        };
        proposal.PreviousRequiredLevel = request.RequiredLevel.HasValue ? item.RequiredLevel : null;
        proposal.ProposedRequiredLevel = request.RequiredLevel;
        db.Add(proposal);
        await db.SaveChangesAsync(ct);
        return ServiceResult<object>.Success(proposal);
    }

    public async Task<ServiceResult<object>> ApplyPriceAsync(Guid admin, ProposeShopPrice request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var audit = await ProposeAsync(admin, request, ct);
        if (!audit.IsSuccess) return audit;
        var change = (ShopPriceProposal)audit.Data!;
        var now = clock.GetUtcNow().UtcDateTime;
        var count = await db.ShopItems.Where(item => item.ItemId == change.ItemId &&
            item.Price == change.PreviousPrice && item.UpdatedAtUtc == change.ItemUpdatedAtUtc &&
            (change.PreviousRequiredLevel == null || item.RequiredLevel == change.PreviousRequiredLevel))
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.Price, change.ProposedPrice)
                .SetProperty(item => item.RequiredLevel, item => change.ProposedRequiredLevel ?? item.RequiredLevel)
                .SetProperty(item => item.UpdatedAtUtc, now), ct);
        if (count != 1) return Fail("Giá hiện hành đã thay đổi. Hãy tải lại bảng giá.");
        change.Status = "APPROVED";
        change.ReviewedByUserId = admin;
        change.ReviewedAtUtc = now;
        change.ReviewReason = "Áp dụng trực tiếp bởi quản trị viên";
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return audit;
    }

    public async Task<ServiceResult<object>> ReviewAsync(Guid admin, Guid id, ReviewShopPrice request, CancellationToken ct)
    {
        if (request.Approve is null || request.Reason.Trim().Length < 10)
            return Fail("Cần quyết định duyệt và lý do từ 10 ký tự.", ErrorCodes.ValidationError);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        try
        {
            var proposal = await db.Set<ShopPriceProposal>().SingleOrDefaultAsync(x => x.Id == id, ct);
            if (proposal is null) return Fail("Không tìm thấy đề xuất.", ErrorCodes.NotFound);
            if (proposal.Status != "PENDING") return Fail("Đề xuất đã được xử lý.");
            var now = clock.GetUtcNow().UtcDateTime;
            if (request.Approve.Value)
            {
                if (proposal.ProposedRequiredLevel is < 1 or > ProgressionCurveV3.LevelCap)
                    return Fail($"Đề xuất vượt trần cấp mua {ProgressionCurveV3.LevelCap}.", ErrorCodes.ValidationError);
                var applied = await db.ShopItems.Where(x => x.ItemId == proposal.ItemId && x.Price == proposal.PreviousPrice &&
                    x.UpdatedAtUtc == proposal.ItemUpdatedAtUtc &&
                    (proposal.PreviousRequiredLevel == null || x.RequiredLevel == proposal.PreviousRequiredLevel))
                    .ExecuteUpdateAsync(update => update.SetProperty(x => x.Price, proposal.ProposedPrice)
                        .SetProperty(x => x.RequiredLevel, x => proposal.ProposedRequiredLevel ?? x.RequiredLevel)
                        .SetProperty(x => x.UpdatedAtUtc, now), ct);
                if (applied != 1) return Fail("Mặt hàng đã thay đổi. Hãy tạo đề xuất mới.");
            }
            proposal.Status = request.Approve.Value ? "APPROVED" : "REJECTED";
            proposal.ReviewedByUserId = admin;
            proposal.ReviewedAtUtc = now;
            proposal.ReviewReason = request.Reason.Trim();
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return ServiceResult<object>.Success(proposal);
        }
        catch (Exception e) when (e.GetBaseException() is PostgresException { SqlState: "40001" or "40P01" })
        { return Fail("Đề xuất hoặc giá đã thay đổi trong lúc duyệt."); }
    }

    public async Task<ServiceResult<object>> ChangeAvailabilityAsync(Guid admin, Guid itemId, ChangeShopAvailability request, CancellationToken ct)
    {
        var reason = request.Reason?.Trim();
        if (reason is null || reason.Length is < 10 or > 500)
            return Fail("Lý do phải có từ 10 đến 500 ký tự.", ErrorCodes.ValidationError);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var item = await db.ShopItems.AsNoTracking().SingleOrDefaultAsync(x => x.ItemId == itemId, ct);
        if (item is null || !ShopItemCategories.IsSupported(item.Category))
            return Fail("Không tìm thấy mặt hàng có thể quản trị.", ErrorCodes.NotFound);
        var starts = request.UpdateSchedule ? request.SaleStartsAtUtc?.UtcDateTime : item.SaleStartsAtUtc;
        var ends = request.UpdateSchedule ? request.SaleEndsAtUtc?.UtcDateTime : item.SaleEndsAtUtc;
        if (starts >= ends) return Fail("Giờ kết thúc phải sau giờ mở bán.", ErrorCodes.ValidationError);
        var now = clock.GetUtcNow().UtcDateTime;
        var expected = request.ExpectedUpdatedAtUtc.UtcDateTime;
        var affected = await db.ShopItems.Where(x => x.ItemId == itemId && x.UpdatedAtUtc == expected)
            .ExecuteUpdateAsync(x => x.SetProperty(i => i.IsActive, request.IsActive)
                .SetProperty(i => i.SaleStartsAtUtc, starts).SetProperty(i => i.SaleEndsAtUtc, ends)
                .SetProperty(i => i.UpdatedAtUtc, now), ct);
        if (affected != 1) return Fail("Trạng thái bán đã thay đổi. Hãy tải lại.");
        db.AdminModerationActions.Add(new AdminModerationAction
        {
            Id = Guid.NewGuid(), AdminUserId = admin, TargetId = itemId, Reason = reason,
            Action = request.UpdateSchedule ? "SHOP_SCHEDULE" : request.IsActive ? "SHOP_LIST" : "SHOP_UNLIST",
            CreatedAtUtc = now
        });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return ServiceResult<object>.Success(new { itemId, request.IsActive });
    }

    private static ServiceResult<object> Fail(string message, string code = ErrorCodes.Conflict) =>
        ServiceResult<object>.Failure(message, code);
}
