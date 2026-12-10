using EchoProtocol.Api.Common;
using EchoProtocol.Api.Data;
using EchoProtocol.Api.Enums;
using Microsoft.EntityFrameworkCore;

namespace EchoProtocol.Api.Services;

internal static class WalletHistory
{
    internal static async Task<ServiceResult<object>> DetailAsync(AppDbContext db, Guid id, Guid? owner, CancellationToken ct)
    {
        var query = db.WalletTransactions.AsNoTracking().Where(x => x.Id == id);
        if (owner.HasValue) query = query.Where(x => x.Wallet.UserId == owner.Value);
        var entry = await query.Select(x => new
        {
            x.Id, x.Type, x.Amount, x.BalanceBefore, x.BalanceAfter, x.ReferenceId, x.CreatedAtUtc,
            x.Wallet.UserId,
            EventGiftTitle = x.Type == WalletTransactionType.EVENT_GIFT ? x.Description : null,
            Purchase = x.PurchaseTransaction == null ? null : new
            {
                x.PurchaseTransaction.PurchaseId, x.PurchaseTransaction.ShopItemId,
                x.PurchaseTransaction.ShopItem.ItemName, x.PurchaseTransaction.PriceAtPurchase,
                x.PurchaseTransaction.OriginalPriceAtPurchase, x.PurchaseTransaction.ShopPromotionId,
                x.PurchaseTransaction.Status, x.PurchaseTransaction.ShopSaleBatchId, x.PurchaseTransaction.ExpiresAtUtc
            }
        }).SingleOrDefaultAsync(ct);
        if (entry == null) return ServiceResult<object>.Failure("Wallet transaction not found", ErrorCodes.NotFound);

        object? payment = entry.Type == WalletTransactionType.PAYMENT_FULFILLMENT
            ? await db.PaymentOrders.AsNoTracking()
                .Where(x => x.UserId == entry.UserId && x.PaymentOrderId == entry.ReferenceId)
                .Select(x => new { x.PaymentOrderId, x.ProductReference, x.Provider, x.Status, x.Amount, x.Currency, x.PaidAtUtc, x.FulfilledAtUtc })
                .SingleOrDefaultAsync(ct)
            : null;
        object? match = entry.Type == WalletTransactionType.MATCH_REWARD
            ? await db.MatchResultPlayers.AsNoTracking()
                .Where(x => x.UserId == entry.UserId && x.MatchId == entry.ReferenceId)
                .Select(x => new { x.MatchId, x.MatchResult.Match.MapId, x.MatchResult.Match.Difficulty,
                    x.MatchResult.Outcome, x.MatchResult.EndedAtUtc,
                    Experience = x.RewardGrant == null ? (long?)null : x.RewardGrant.ExperiencePointsAwarded })
                .SingleOrDefaultAsync(ct)
            : null;
        var adminGrant = !owner.HasValue && entry.Type == WalletTransactionType.ADMIN_GRANT
            ? await query.Select(x => new
            {
                Reason = x.Description,
                AdminUserId = x.ActorAdminUserId,
                AdminUsername = db.Users.Where(user => user.Id == x.ActorAdminUserId)
                    .Select(user => user.Username).FirstOrDefault(),
            }).SingleOrDefaultAsync(ct)
            : null;
        return ServiceResult<object>.Success(new { entry, payment, match, adminGrant });
    }
}
