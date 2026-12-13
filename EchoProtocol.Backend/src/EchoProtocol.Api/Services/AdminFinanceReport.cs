using System.Data;
using EchoProtocol.Api.Data;
using EchoProtocol.Api.Enums;
using Microsoft.EntityFrameworkCore;

namespace EchoProtocol.Api.Services;

public static class AdminFinanceReport
{
    private sealed record UnspentTopUp(Guid UserId, string Username, int Balance, long CreditsAdded,
        DateTime LastTopUp, int Total);

    public static async Task<object> GetAsync(AppDbContext db, DateTime now, int days, Guid? userId, CancellationToken ct,
        bool details = false)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var from = ShopCatalogService.RentalDay(now).Start.AddDays(1 - days);
        var orders = db.PaymentOrders.AsNoTracking().Where(order =>
            (order.FulfillmentKind == PaymentFulfillmentKind.WALLET_CREDIT ||
             order.Purpose == nameof(PaymentFulfillmentKind.WALLET_CREDIT)) &&
            (!userId.HasValue || order.UserId == userId.Value));
        var confirmedOrders = orders.Where(order => order.PaidAtUtc <= now &&
            (order.Status == PaymentOrderStatus.PAID || order.Status == PaymentOrderStatus.FULFILLED));
        var paid = confirmedOrders.Where(order => order.PaidAtUtc >= from);
        var paidTotals = await paid.GroupBy(order => new { order.Currency, order.UserId })
            .Select(group => new { group.Key.Currency, Amount = group.Sum(order => order.Amount), Orders = group.Count() })
            .GroupBy(payer => payer.Currency)
            .Select(group => new
            {
                Currency = group.Key, Amount = group.Sum(payer => payer.Amount), Orders = group.Sum(payer => payer.Orders),
                Payers = group.Count()
            })
            .OrderBy(row => row.Currency).ToArrayAsync(ct);
        var awaitingCredits = await paid.Where(order => order.Status == PaymentOrderStatus.PAID)
            .OrderBy(order => order.PaidAtUtc).ThenBy(order => order.PaymentOrderId).Take(5)
            .Select(order => new { order.PaymentOrderId, order.UserId, order.User.Username, order.Amount, order.Currency,
                order.PaidAtUtc }).ToArrayAsync(ct);
        var awaitingCreditsCount = await paid.CountAsync(order => order.Status == PaymentOrderStatus.PAID, ct);

        var ledger = db.WalletTransactions.AsNoTracking().Where(entry =>
            entry.CreatedAtUtc >= from && entry.CreatedAtUtc <= now &&
            (!userId.HasValue || entry.Wallet.UserId == userId.Value));
        var creditsAdded = await ledger.Where(entry => entry.Type == WalletTransactionType.PAYMENT_FULFILLMENT)
            .SumAsync(entry => (long)entry.Amount, ct);
        var purchases = db.PurchaseTransactions.AsNoTracking().Where(item => item.Status == PurchaseTransactionStatus.COMPLETED &&
            item.CreatedAtUtc >= from && item.CreatedAtUtc <= now && (!userId.HasValue || item.UserId == userId.Value));
        var purchaseTotals = await purchases.GroupBy(_ => 1)
            .Select(group => new { Spent = group.Sum(item => (long)item.PriceAtPurchase), Count = group.Count() })
            .SingleOrDefaultAsync(ct);
        var creditsSpent = purchaseTotals?.Spent ?? 0L;
        var purchaseCount = purchaseTotals?.Count ?? 0;
        var spendingByItem = purchases.GroupBy(item => new { item.ShopItemId, item.ShopItem.ItemName, item.ShopItem.Category })
            .Select(group => new { ItemId = group.Key.ShopItemId, Name = group.Key.ItemName, group.Key.Category, Purchases = group.Count(),
                CreditsSpent = group.Sum(item => (long)item.PriceAtPurchase),
                RentalCredits = group.Where(item => item.ExpiresAtUtc != null && item.ShopItem.Category == "TEAM_TOOL")
                    .Sum(item => (long)item.PriceAtPurchase) })
            .OrderByDescending(item => item.Purchases).ThenByDescending(item => item.CreditsSpent).ThenBy(item => item.ItemId);
        var itemRows = await (details ? spendingByItem : spendingByItem.Take(8)).ToArrayAsync(ct);

        // Each player has one wallet. Aggregate before checking lifetime purchases and
        // count the entire eligible set before limiting the username lookup to 20 rows.
        var unspent = await db.Database.SqlQuery<UnspentTopUp>($"""
            WITH deposits AS (
                SELECT t."WalletId", sum(t."Amount") AS "CreditsAdded", max(t."CreatedAtUtc") AS "LastTopUp"
                FROM "WalletTransactions" t
                WHERE t."Type" = 'PAYMENT_FULFILLMENT' AND t."CreatedAtUtc" BETWEEN {from} AND {now}
                  AND ({userId}::uuid IS NULL OR t."WalletId" = (SELECT "Id" FROM "Wallets" WHERE "UserId" = {userId}))
                GROUP BY t."WalletId"
            ), ranked AS (
                SELECT w."UserId", w."Balance", d."CreditsAdded", d."LastTopUp", count(*) OVER ()::int AS "Total"
                FROM deposits d JOIN "Wallets" w ON w."Id" = d."WalletId"
                WHERE NOT EXISTS (
                    SELECT 1 FROM "PurchaseTransactions" p
                    WHERE p."UserId" = w."UserId" AND p."Status" = 'COMPLETED')
                ORDER BY d."LastTopUp" DESC, w."UserId"
                LIMIT 20
            )
            SELECT r.*, u."Username" FROM ranked r JOIN "Users" u ON u."Id" = r."UserId"
            ORDER BY r."LastTopUp" DESC, r."UserId"
            """).ToArrayAsync(ct);
        var withoutPurchaseCount = unspent.FirstOrDefault()?.Total ?? 0;
        var withoutPurchase = unspent.Select(row => new
            { row.UserId, row.Username, row.Balance, row.CreditsAdded, row.LastTopUp }).ToArray();

        var detail = details ? await GetDetailAsync(db, orders, confirmedOrders, ledger, from, now, userId, ct) : null;
        await transaction.CommitAsync(ct);
        return new { FromUtc = from, ToUtc = now, paidTotals, creditsAdded, creditsSpent, purchaseCount,
            topItems = itemRows.Take(8).ToArray(), itemSpending = details ? itemRows : null,
            rentalCreditsSpent = details ? (long?)itemRows.Sum(item => item.RentalCredits) : null,
            awaitingCredits, awaitingCreditsCount, withoutPurchase, withoutPurchaseCount, detail };
    }

    private static async Task<object> GetDetailAsync(AppDbContext db, IQueryable<Entities.PaymentOrder> orders,
        IQueryable<Entities.PaymentOrder> confirmedOrders, IQueryable<Entities.WalletTransaction> ledger,
        DateTime from, DateTime now, Guid? userId, CancellationToken ct)
    {
        var paid = confirmedOrders.Where(order => order.PaidAtUtc >= from);
        var createdOrders = orders.Where(order => order.CreatedAtUtc >= from && order.CreatedAtUtc <= now);
        var statuses = await createdOrders.GroupBy(order => order.Status)
            .Select(group => new { Status = group.Key, Orders = group.Count(),
                Confirmed = group.Count(order => order.PaidAtUtc >= order.CreatedAtUtc && order.PaidAtUtc <= now) })
            .ToArrayAsync(ct);
        var paymentStatuses = statuses.Select(row => new { Status = row.Status.ToString(), row.Orders }).ToArray();
        var successful = statuses.Where(row => row.Status is PaymentOrderStatus.PAID or PaymentOrderStatus.FULFILLED)
            .Sum(row => row.Confirmed);
        var unsuccessful = statuses.Where(row => row.Status is PaymentOrderStatus.FAILED or PaymentOrderStatus.CANCELLED
            or PaymentOrderStatus.EXPIRED).Sum(row => row.Orders);
        var paymentSuccess = new { Successful = successful, Resolved = successful + unsuccessful };
        var packageCounts = await paid.Where(order => order.ProductReference.Trim() != "")
            .Select(order => new
            {
                order.ProductReference,
                Credits = order.WalletCreditAmount > 0 ? order.WalletCreditAmount
                    : order.Fulfillment != null && order.Fulfillment.Kind == PaymentFulfillmentKind.WALLET_CREDIT
                        && order.Fulfillment.WalletTransaction != null
                        && order.Fulfillment.WalletTransaction.Type == WalletTransactionType.PAYMENT_FULFILLMENT
                        && order.Fulfillment.WalletTransaction.Wallet.UserId == order.UserId
                        && order.Fulfillment.WalletTransaction.Amount > 0
                        && order.Fulfillment.WalletTransaction.CreatedAtUtc <= now
                            ? (int?)order.Fulfillment.WalletTransaction.Amount : null
            })
            .GroupBy(order => order.ProductReference)
            .Select(group => new { ProductReference = group.Key, Orders = group.Count(),
                MinCredits = group.Min(order => order.Credits), MaxCredits = group.Max(order => order.Credits) })
            .OrderByDescending(package => package.Orders).ThenBy(package => package.ProductReference)
            .ToArrayAsync(ct);
        var leadingOrderCount = packageCounts.FirstOrDefault()?.Orders;
        // Classify payers and measure both intervals from the same per-player history.
        var payerPeriods = confirmedOrders.GroupBy(order => new { order.UserId, Registered = order.User.CreatedAt })
            .Select(group => new
            {
                group.Key.Registered,
                LastBeforePeriod = group.Where(order => order.PaidAtUtc < from).Max(order => order.PaidAtUtc),
                FirstInPeriod = group.Where(order => order.PaidAtUtc >= from).Min(order => order.PaidAtUtc),
                LastInPeriod = group.Max(order => order.PaidAtUtc),
                OrdersInPeriod = group.Count(order => order.PaidAtUtc >= from)
            });
        // Consecutive intervals for each payer add up to the span between the first and last payment used.
        var activity = await payerPeriods.Where(row => row.OrdersInPeriod > 0)
            .GroupBy(_ => 1).Select(group => new
            {
                FirstTime = group.Count(row => row.LastBeforePeriod == null),
                Repeat = group.Count(row => row.LastBeforePeriod != null),
                FirstSamples = group.Count(row => row.LastBeforePeriod == null && row.FirstInPeriod >= row.Registered),
                FirstSeconds = group.Average(row => row.LastBeforePeriod == null && row.FirstInPeriod >= row.Registered
                    ? (double?)(row.FirstInPeriod!.Value - row.Registered).TotalSeconds : null),
                RepeatSamples = group.Sum(row => (long)row.OrdersInPeriod - (row.LastBeforePeriod == null ? 1 : 0)),
                TotalSeconds = group.Sum(row => (row.LastInPeriod!.Value
                    - (row.LastBeforePeriod ?? row.FirstInPeriod)!.Value).TotalSeconds)
            }).SingleOrDefaultAsync(ct);
        var firstTopUpTime = new { Samples = activity?.FirstSamples ?? 0, AverageSeconds = activity?.FirstSeconds };
        var repeatSamples = activity?.RepeatSamples ?? 0;
        var repeatTopUpTime = new { Samples = repeatSamples,
            AverageSeconds = repeatSamples > 0 ? activity!.TotalSeconds / repeatSamples : (double?)null };
        var payerIds = userId.HasValue ? new[] { userId.Value } : await paid.GroupBy(order => order.UserId)
            .Select(group => new { UserId = group.Key, LastPaidAt = group.Max(order => order.PaidAtUtc) })
            .OrderByDescending(row => row.LastPaidAt).ThenBy(row => row.UserId).Take(20).Select(row => row.UserId)
            .ToArrayAsync(ct);
        var payerTopUps = await confirmedOrders.Where(order => payerIds.Contains(order.UserId))
            .GroupBy(order => new { order.UserId, order.User.Username, order.Currency })
            .Select(group => new
            {
                group.Key.UserId, group.Key.Username, group.Key.Currency,
                LifetimeAmount = group.Sum(order => order.Amount),
                PeriodAmount = group.Where(order => order.PaidAtUtc >= from).Sum(order => order.Amount),
                LastPaidAt = group.Max(order => order.PaidAtUtc)
            })
            .OrderByDescending(row => row.LastPaidAt).ThenBy(row => row.UserId).ThenBy(row => row.Currency).ToArrayAsync(ct);
        var topUpActivity = new { FirstTime = activity?.FirstTime ?? 0, Repeat = activity?.Repeat ?? 0, FirstTopUpTime = firstTopUpTime,
            RepeatTopUpTime = repeatTopUpTime, PayerTopUps = payerTopUps,
            TopPackages = packageCounts.TakeWhile(package => package.Orders == leadingOrderCount).ToArray() };
        var creditPostingTime = await paid.Where(order => order.Status == PaymentOrderStatus.FULFILLED
                && order.Fulfillment != null && order.Fulfillment.Kind == PaymentFulfillmentKind.WALLET_CREDIT
                && order.Fulfillment.WalletTransaction != null)
            .Select(order => new { order.UserId, PaidAt = order.PaidAtUtc!.Value, Entry = order.Fulfillment!.WalletTransaction! })
            .Where(row => row.Entry.Type == WalletTransactionType.PAYMENT_FULFILLMENT && row.Entry.Amount > 0
                && row.Entry.Wallet.UserId == row.UserId && row.Entry.CreatedAtUtc >= row.PaidAt && row.Entry.CreatedAtUtc <= now)
            .GroupBy(_ => 1)
            .Select(group => new
            {
                Samples = group.Count(),
                AverageSeconds = group.Average(row => (double?)(row.Entry.CreatedAtUtc - row.PaidAt).TotalSeconds)
            }).SingleOrDefaultAsync(ct) ?? new { Samples = 0, AverageSeconds = (double?)null };
        // Buckets use the same Vietnam calendar day as RentalDay.
        var paidByDay = await paid.GroupBy(order => new { Day = order.PaidAtUtc!.Value.AddHours(7).Date, order.Currency })
            .Select(group => new { group.Key.Day, group.Key.Currency, Amount = group.Sum(order => order.Amount) })
            .OrderBy(row => row.Day).ToArrayAsync(ct);
        var walletByDay = await ledger.GroupBy(entry => new { Day = entry.CreatedAtUtc.AddHours(7).Date, entry.Type })
            .Select(group => new { group.Key.Day, Type = group.Key.Type.ToString(),
                Inflow = group.Sum(entry => entry.Amount > 0 ? (long)entry.Amount : 0),
                Outflow = group.Sum(entry => entry.Amount < 0 ? -(long)entry.Amount : 0) })
            .OrderBy(row => row.Day).ToArrayAsync(ct);
        var walletBalance = await db.Wallets.AsNoTracking().Where(wallet => !userId.HasValue || wallet.UserId == userId.Value)
            .SumAsync(wallet => (long)wallet.Balance, ct);
        return new { paymentStatuses, paidByDay, walletByDay, walletBalance, creditPostingTime, paymentSuccess, topUpActivity };
    }
}
