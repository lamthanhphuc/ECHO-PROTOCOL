using System.ComponentModel.DataAnnotations;
using EchoProtocol.Api.Common;
using EchoProtocol.Api.Entities;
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
        var rows = await db.ShopPromotions.AsNoTracking().Include(x => x.ShopItem)
            .OrderByDescending(x => x.StartsAtUtc).ToArrayAsync(ct);
        var promotions = rows.Select(x => new
        {
            x.Id, x.ShopItemId, x.ShopItem.ItemName, x.Price, OriginalPrice = x.ShopItem.Price,
            x.StartsAtUtc, x.EndsAtUtc, x.Version,
            State = now >= x.EndsAtUtc ? "ENDED" : x.Price >= x.ShopItem.Price ? "UNAVAILABLE"
                : now < x.StartsAtUtc ? "UPCOMING" : "OPEN"
        });
        return ServiceResult<object>.Success(new { items, promotions });
    }

    public async Task<ServiceResult<object>> SavePromotionAsync(Guid? id, Guid admin, SaveShopPromotion request, CancellationToken ct)
    {
        var start = request.StartsAtUtc.UtcDateTime;
        var end = request.EndsAtUtc.UtcDateTime;
        if (request.ItemId == Guid.Empty || request.Price is < 0 or > 1000000 || start >= end ||
            (!id.HasValue && end <= clock.GetUtcNow().UtcDateTime))
            return Fail("Giá hoặc khung giờ ưu đãi chưa hợp lệ.", ErrorCodes.ValidationError);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Checkout and changes to the base price serialize on the same shop item row.
        var item = db.Database.IsNpgsql()
            ? await db.ShopItems.FromSqlInterpolated($"SELECT * FROM \"ShopItems\" WHERE \"ItemId\" = {request.ItemId} FOR NO KEY UPDATE")
                .AsNoTracking().SingleOrDefaultAsync(ct)
            : await db.ShopItems.AsNoTracking().SingleOrDefaultAsync(x => x.ItemId == request.ItemId, ct);
        if (item?.Category is not (ShopItemCategories.CharacterOutfit or ShopItemCategories.PetSkin))
            return Fail("Ưu đãi giờ vàng áp dụng cho trang phục và ngoại hình thú cưng.", ErrorCodes.ValidationError);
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
