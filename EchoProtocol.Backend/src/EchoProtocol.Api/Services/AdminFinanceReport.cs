using System.Data;
using EchoProtocol.Api.Data;
using EchoProtocol.Api.Enums;
using Microsoft.EntityFrameworkCore;

namespace EchoProtocol.Api.Services;

public static class AdminFinanceReport
{
    public static async Task<object> GetAsync(AppDbContext db, DateTime now, int days, Guid? userId, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var from = ShopCatalogService.RentalDay(now).Start.AddDays(1 - days);
        var orders = db.PaymentOrders.AsNoTracking().Where(order =>
            (order.FulfillmentKind == PaymentFulfillmentKind.WALLET_CREDIT ||
             order.Purpose == nameof(PaymentFulfillmentKind.WALLET_CREDIT)) &&
            (!userId.HasValue || order.UserId == userId.Value));
        var paid = orders.Where(order => order.PaidAtUtc >= from && order.PaidAtUtc <= now &&
            (order.Status == PaymentOrderStatus.PAID || order.Status == PaymentOrderStatus.FULFILLED));
        var paidTotals = await paid.GroupBy(order => order.Currency)
            .Select(group => new { Currency = group.Key, Amount = group.Sum(order => order.Amount), Orders = group.Count() })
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
        var creditsSpent = await purchases.SumAsync(item => (long)item.PriceAtPurchase, ct);
        var purchaseCount = await purchases.CountAsync(ct);
        var topItems = await purchases.GroupBy(item => new { item.ShopItemId, item.ShopItem.ItemName })
            .Select(group => new { ItemId = group.Key.ShopItemId, Name = group.Key.ItemName, Purchases = group.Count(),
                CreditsSpent = group.Sum(item => (long)item.PriceAtPurchase) })
            .OrderByDescending(item => item.Purchases).ThenByDescending(item => item.CreditsSpent).ThenBy(item => item.ItemId)
            .Take(8).ToArrayAsync(ct);

        var neverPurchased = ledger.Where(entry => entry.Type == WalletTransactionType.PAYMENT_FULFILLMENT &&
            !db.PurchaseTransactions.Any(purchase => purchase.UserId == entry.Wallet.UserId &&
                purchase.Status == PurchaseTransactionStatus.COMPLETED));
        var withoutPurchaseCount = await neverPurchased.Select(entry => entry.WalletId).Distinct().CountAsync(ct);
        var withoutPurchase = await neverPurchased.GroupBy(entry => new
            { entry.Wallet.UserId, entry.Wallet.User.Username, entry.Wallet.Balance })
            .Select(group => new { group.Key.UserId, group.Key.Username, group.Key.Balance, CreditsAdded = group.Sum(entry => (long)entry.Amount),
                LastTopUp = group.Max(entry => entry.CreatedAtUtc) })
            .OrderByDescending(row => row.LastTopUp).ThenBy(row => row.UserId).Take(20).ToArrayAsync(ct);

        await transaction.CommitAsync(ct);
        return new { FromUtc = from, ToUtc = now, paidTotals, creditsAdded, creditsSpent, purchaseCount, topItems,
            awaitingCredits, awaitingCreditsCount, withoutPurchase, withoutPurchaseCount };
    }
}
