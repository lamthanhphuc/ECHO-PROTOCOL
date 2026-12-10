using System.ComponentModel.DataAnnotations;
using EchoProtocol.Api.Common;
using EchoProtocol.Api.Entities;
using Microsoft.EntityFrameworkCore;

namespace EchoProtocol.Api.Services;

public sealed record CreateShopSaleBatch(Guid ItemId, [Range(1, 100000)] int Quantity,
    DateTimeOffset StartsAtUtc, DateTimeOffset EndsAtUtc, bool ReturnToRegularSale = false, [StringLength(500)] string? AuditReason = null);

public sealed record EndShopSaleBatch(bool ReturnToRegularSale, [StringLength(500)] string? AuditReason = null);

public sealed record UpdateToolRental(Guid ItemId, [Range(0, 1000000)] int Price,
    [Range(0, 100000)] int DailyLimit, DateTimeOffset ExpectedUpdatedAtUtc);

public sealed partial class EconomyAdminService
{
    public async Task<ServiceResult<object>> UpdateToolRentalAsync(Guid admin, UpdateToolRental request, CancellationToken ct)
    {
        if (request.ItemId == Guid.Empty || request.Price is < 0 or > 1000000 || request.DailyLimit is < 0 or > 100000)
            return Fail("Giá hoặc số suất mỗi ngày không hợp lệ.", ErrorCodes.ValidationError);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var expected = request.ExpectedUpdatedAtUtc.UtcDateTime;
        var count = await db.ShopItems.Where(x => x.ItemId == request.ItemId && x.Category == ShopItemCategories.TeamTool &&
                x.UpdatedAtUtc == expected)
            .ExecuteUpdateAsync(update => update.SetProperty(x => x.Price, request.Price)
                .SetProperty(x => x.DailyRentalLimit, request.DailyLimit)
                .SetProperty(x => x.UpdatedAtUtc, now), ct);
        if (count != 1) return Fail("Dụng cụ không tồn tại hoặc đã thay đổi. Hãy tải lại.");
        db.AdminModerationActions.Add(new AdminModerationAction
        {
            Id = Guid.NewGuid(), AdminUserId = admin, TargetId = request.ItemId,
            Action = "SHOP_TOOL_RENTAL", Reason = $"24h: {request.Price} Credits / {request.DailyLimit} per day", CreatedAtUtc = now
        });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return ServiceResult<object>.Success(new { request.ItemId, request.Price, request.DailyLimit, UpdatedAtUtc = now });
    }

    public async Task<ServiceResult<object>> CreateSaleBatchAsync(Guid admin, CreateShopSaleBatch request, CancellationToken ct)
    {
        if (request.AuditReason?.Length > 500)
            return Fail("Lý do dài tối đa 500 ký tự.", ErrorCodes.ValidationError);
        var starts = request.StartsAtUtc.UtcDateTime;
        var ends = request.EndsAtUtc.UtcDateTime;
        var now = clock.GetUtcNow().UtcDateTime;
        if (request.ItemId == Guid.Empty || request.Quantity is < 1 or > 100000 || ends <= now || starts >= ends)
            return Fail("Số lượng hoặc thời gian đợt bán không hợp lệ.", ErrorCodes.ValidationError);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Serialize publishing with other batches and with Credits purchases for this item.
        var item = db.Database.IsNpgsql()
            ? await db.ShopItems.FromSqlInterpolated($"SELECT * FROM \"ShopItems\" WHERE \"ItemId\" = {request.ItemId} FOR UPDATE")
                .AsNoTracking().SingleOrDefaultAsync(ct)
            : await db.ShopItems.AsNoTracking().SingleOrDefaultAsync(x => x.ItemId == request.ItemId, ct);
        if (item?.Category is not (ShopItemCategories.CharacterOutfit or ShopItemCategories.PetSkin))
            return Fail("Đợt bán giới hạn áp dụng cho trang phục và ngoại hình thú cưng.", ErrorCodes.ValidationError);

        if (await db.ShopSaleBatches.AnyAsync(x => x.ShopItemId == request.ItemId && x.StartsAtUtc < ends && (x.EndedEarlyAtUtc ?? x.EndsAtUtc) > starts
            && (x.EndedEarlyAtUtc ?? x.EndsAtUtc) > x.StartsAtUtc, ct))
            return Fail("Mặt hàng đã có đợt bán trùng thời gian.");
        var batch = new ShopSaleBatch
        {
            Id = Guid.NewGuid(), ShopItemId = request.ItemId, Quantity = request.Quantity,
            StartsAtUtc = starts, EndsAtUtc = ends, CreatedAtUtc = now, CreatedBy = admin,
            ReturnToRegularSale = request.ReturnToRegularSale
        };
        db.ShopSaleBatches.Add(batch);
        RecordEconomyChange(admin, batch.Id, "SHOP_SALE_BATCH_NEW", now, null, SaleHistorySnapshot(batch), request.AuditReason);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return ServiceResult<object>.Success(batch);
    }

    public async Task<ServiceResult<object>> EndSaleBatchAsync(Guid admin, Guid id, EndShopSaleBatch request, CancellationToken ct)
    {
        if (request.AuditReason?.Length > 500)
            return Fail("Lý do dài tối đa 500 ký tự.", ErrorCodes.ValidationError);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var itemId = await db.ShopSaleBatches.Where(x => x.Id == id).Select(x => (Guid?)x.ShopItemId).SingleOrDefaultAsync(ct);
        if (itemId == null) return Fail("Không tìm thấy đợt bán.", ErrorCodes.NotFound);
        if (db.Database.IsNpgsql())
            await db.ShopItems.FromSqlInterpolated($"SELECT * FROM \"ShopItems\" WHERE \"ItemId\" = {itemId.Value} FOR UPDATE")
                .AsNoTracking().SingleAsync(ct);

        var now = clock.GetUtcNow().UtcDateTime;
        var batch = await db.ShopSaleBatches.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (batch == null) return Fail("Không tìm thấy đợt bán.", ErrorCodes.NotFound);
        var before = SaleHistorySnapshot(batch);
        var count = await db.ShopSaleBatches.Where(x => x.Id == id && x.EndedEarlyAtUtc == null && x.EndsAtUtc > now)
            .ExecuteUpdateAsync(update => update.SetProperty(x => x.EndedEarlyAtUtc, now)
                .SetProperty(x => x.ReturnToRegularSale, request.ReturnToRegularSale), ct);
        if (count != 1) return Fail("Đợt bán đã kết thúc. Hãy tải lại.");

        batch.EndedEarlyAtUtc = now;
        batch.ReturnToRegularSale = request.ReturnToRegularSale;
        RecordEconomyChange(admin, id, "SHOP_SALE_BATCH_END", now, before, SaleHistorySnapshot(batch), request.AuditReason);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return ServiceResult<object>.Success(new { Id = id, EndedEarlyAtUtc = now, request.ReturnToRegularSale });
    }
}
