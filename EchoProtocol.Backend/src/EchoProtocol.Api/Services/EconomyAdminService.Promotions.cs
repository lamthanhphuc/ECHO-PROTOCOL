using System.ComponentModel.DataAnnotations;
using EchoProtocol.Api.Common;
using EchoProtocol.Api.Entities;
using EchoProtocol.Api.Enums;
using Microsoft.EntityFrameworkCore;

namespace EchoProtocol.Api.Services;

public sealed record SaveShopPromotion(Guid ItemId, [Range(0, 1000000)] int Price,
    DateTimeOffset StartsAtUtc, DateTimeOffset EndsAtUtc, int? ExpectedVersion);

public sealed partial class EconomyAdminService
{
    public async Task<ServiceResult<object>> GetPromotionsAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var items = await db.ShopItems.AsNoTracking()
            .Where(x => x.Category == ShopItemCategories.CharacterOutfit || x.Category == ShopItemCategories.PetSkin)
            .OrderBy(x => x.ItemName).Select(x => new { x.ItemId, x.ItemName, x.Price }).ToArrayAsync(ct);
        var purchases = db.PurchaseTransactions.AsNoTracking().Where(purchase =>
            purchase.Status == PurchaseTransactionStatus.COMPLETED && purchase.CreatedAtUtc <= now);
        var attributed = purchases.Where(purchase => purchase.ShopPromotionId != null)
            .GroupBy(purchase => purchase.ShopPromotionId)
            .Select(group => new
            {
                Id = group.Key, Purchases = group.Count(),
                CreditsPaid = group.Sum(purchase => (long)purchase.PriceAtPurchase),
                CreditsDiscounted = group.Where(purchase => purchase.OriginalPriceAtPurchase > purchase.PriceAtPurchase)
                    .Sum(purchase => (long?)purchase.OriginalPriceAtPurchase - purchase.PriceAtPurchase) ?? 0L
            });
        var onSale = ShopCatalogService.OnSale(db.ShopItems.AsNoTracking(), now);
        var activeItemIds = ShopCatalogService.ActivePromotions(db, now).Select(x => x.ShopItemId);
        var batches = await db.ShopSaleBatches.AsNoTracking()
            .Where(x => activeItemIds.Contains(x.ShopItemId)).ToArrayAsync(ct);
        var blocked = batches.GroupBy(x => x.ShopItemId)
            .Where(group => ShopSaleBatch.OfferAt(group, now)?.StateAt(now) is "SOLD_OUT" or "ENDED" or "UPCOMING")
            .Select(group => group.Key).ToArray();
        var promotions = await (
            from offer in db.ShopPromotions.AsNoTracking()
            join totals in attributed on (Guid?)offer.Id equals totals.Id into activity
            from totals in activity.DefaultIfEmpty()
            let observedEnd = offer.EndsAtUtc < now ? offer.EndsAtUtc : now
            let baselineStart = offer.StartsAtUtc - (observedEnd - offer.StartsAtUtc)
            orderby offer.StartsAtUtc descending, offer.Id
            select new
            {
                offer.Id, offer.ShopItemId, offer.ShopItem.ItemName, offer.Price, OriginalPrice = offer.ShopItem.Price,
                offer.StartsAtUtc, offer.EndsAtUtc, offer.Version,
                State = now >= offer.EndsAtUtc ? "ENDED" : offer.Price >= offer.ShopItem.Price ? "UNAVAILABLE"
                    : !offer.ShopItem.IsActive || offer.ShopItem.SaleStartsAtUtc >= offer.EndsAtUtc ||
                      offer.ShopItem.SaleEndsAtUtc <= offer.StartsAtUtc ? "OFF_SALE"
                    : now < offer.StartsAtUtc ? "UPCOMING"
                    : blocked.Contains(offer.ShopItemId) || !onSale.Any(x => x.ItemId == offer.ShopItemId) ? "OFF_SALE"
                    : "OPEN",
                PurchasesWithOffer = (int?)totals!.Purchases ?? 0,
                CreditsPaid = (long?)totals!.CreditsPaid ?? 0L,
                CreditsDiscounted = (long?)totals!.CreditsDiscounted ?? 0L,
                PurchasesBefore = now <= offer.StartsAtUtc ? (int?)null : purchases.Count(purchase =>
                    purchase.ShopItemId == offer.ShopItemId && purchase.CreatedAtUtc >= baselineStart
                    && purchase.CreatedAtUtc < offer.StartsAtUtc),
                PurchasesDuring = now <= offer.StartsAtUtc ? (int?)null : purchases.Count(purchase =>
                    purchase.ShopItemId == offer.ShopItemId && purchase.CreatedAtUtc >= offer.StartsAtUtc
                    && purchase.CreatedAtUtc < offer.EndsAtUtc)
            }).ToArrayAsync(ct);
        return ServiceResult<object>.Success(new { items, promotions });
    }

    public async Task<ServiceResult<object>> SavePromotionAsync(Guid? id, Guid admin, SaveShopPromotion request, CancellationToken ct)
    {
        var start = request.StartsAtUtc.UtcDateTime;
        var end = request.EndsAtUtc.UtcDateTime;
        var now = clock.GetUtcNow().UtcDateTime;
        if (request.ItemId == Guid.Empty || request.Price is < 0 or > 1000000 || start >= end ||
            (!id.HasValue && end <= now))
            return Fail("Giá hoặc khung giờ ưu đãi chưa hợp lệ.", ErrorCodes.ValidationError);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Checkout and changes to the base price serialize on the same shop item row.
        var item = db.Database.IsNpgsql()
            ? await db.ShopItems.FromSqlInterpolated($"SELECT * FROM \"ShopItems\" WHERE \"ItemId\" = {request.ItemId} FOR NO KEY UPDATE")
                .AsNoTracking().SingleOrDefaultAsync(ct)
            : await db.ShopItems.AsNoTracking().SingleOrDefaultAsync(x => x.ItemId == request.ItemId, ct);
        if (item?.Category is not (ShopItemCategories.CharacterOutfit or ShopItemCategories.PetSkin))
            return Fail("Ưu đãi giờ vàng áp dụng cho trang phục và ngoại hình thú cưng.", ErrorCodes.ValidationError);
        if (end > now && (!item.IsActive || item.SaleStartsAtUtc >= end ||
            item.SaleEndsAtUtc <= start || item.SaleEndsAtUtc <= now))
            return Fail("Vật phẩm đang tắt bán hoặc lịch bán không trùng với ưu đãi.", ErrorCodes.ValidationError);
        if (request.Price >= item.Price)
            return Fail("Giá ưu đãi phải thấp hơn giá gốc hiện tại.", ErrorCodes.ValidationError);

        ShopPromotion promotion;
        if (id.HasValue)
        {
            var current = await db.ShopPromotions.SingleOrDefaultAsync(x => x.Id == id && x.ShopItemId == item.ItemId, ct);
            if (current == null) return Fail("Không tìm thấy ưu đãi của vật phẩm.", ErrorCodes.NotFound);
            if (current.Version != request.ExpectedVersion) return Fail("Ưu đãi vừa thay đổi. Hãy tải lại.");
            promotion = current;
        }
        else
        {
            promotion = new ShopPromotion { Id = Guid.NewGuid(), ShopItemId = item.ItemId };
        }

        if (await db.ShopPromotions.AnyAsync(x => x.ShopItemId == item.ItemId && x.Id != promotion.Id &&
            x.StartsAtUtc < end && x.EndsAtUtc > start, ct))
            return Fail("Mặt hàng đã có ưu đãi trùng khung giờ.");

        if (id.HasValue) promotion.Version++;
        else db.ShopPromotions.Add(promotion);
        promotion.Price = request.Price;
        promotion.StartsAtUtc = start;
        promotion.EndsAtUtc = end;
        promotion.UpdatedBy = admin;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return ServiceResult<object>.Success(new { promotion.Id, promotion.Version });
    }
}
