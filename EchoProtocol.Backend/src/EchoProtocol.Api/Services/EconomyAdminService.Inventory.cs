using System.ComponentModel.DataAnnotations;
using EchoProtocol.Api.Common;
using EchoProtocol.Api.Data;
using EchoProtocol.Api.Entities;
using EchoProtocol.Api.Enums;
using Microsoft.EntityFrameworkCore;

namespace EchoProtocol.Api.Services;

public sealed record ChangeInventoryGrant(Guid ItemId, bool Grant,
    [Required, StringLength(500, MinimumLength = 10)] string Reason);

public sealed partial class EconomyAdminService
{
    private async Task<object> ItemUsageAsync(DateTime now, CancellationToken ct)
    {
        // GetCurrentAsync exposes four cosmetic slots and the single team-tool slot.
        string[] slots = [LoadoutService.CharacterSlot, ShopItemCategories.CharacterOutfit,
            ShopItemCategories.Pet, ShopItemCategories.PetSkin, "TEAM_TOOL_1"];
        return await db.InventoryItems.AsNoTracking()
            .Where(item => item.User.Role == UserRole.PLAYER && (item.ExpiresAtUtc == null || item.ExpiresAtUtc > now))
            .GroupBy(item => item.ShopItemId)
            .Select(group => new
            {
                ItemId = group.Key, Holders = group.Count(),
                Equipped = group.Count(item => item.LoadoutItems.Any(loadout => slots.Contains(loadout.SlotId)))
            })
            .ToDictionaryAsync(row => row.ItemId, row => new { row.Holders, row.Equipped }, ct);
    }

    public async Task<ServiceResult<object>> GetUserInventoryAsync(Guid user, CancellationToken ct)
    {
        if (!await db.Users.AnyAsync(x => x.Id == user, ct))
            return Fail("Không tìm thấy tài khoản.", ErrorCodes.NotFound);
        var holdings = (await new InventoryService(db, clock).GetCurrentAsync(user, ct)).Data!.Items;
        var catalog = await db.ShopItems.AsNoTracking().OrderBy(x => x.ItemName)
            .Select(x => new { x.ItemId, x.ItemName, x.Category }).ToArrayAsync(ct);
        var history = await db.AdminModerationActions.AsNoTracking()
            .Where(x => x.TargetUserId == user && (x.Action == "INVENTORY_GRANT" || x.Action == "INVENTORY_REVOKE"))
            .OrderByDescending(x => x.CreatedAtUtc).Take(20).ToArrayAsync(ct);
        return ServiceResult<object>.Success(new
        {
            holdings, catalog = catalog.Where(x => ShopItemCategories.IsSupported(x.Category)), history
        });
    }

    public async Task<ServiceResult<object>> ChangeInventoryGrantAsync(
        Guid admin, Guid user, ChangeInventoryGrant request, CancellationToken ct)
    {
        var reason = request.Reason?.Trim();
        if (request.ItemId == Guid.Empty || reason is null || reason.Length is < 10 or > 500)
            return Fail("Vật phẩm hoặc lý do không hợp lệ.", ErrorCodes.ValidationError);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        // Use the same wallet serialization as purchase and checkout.
        var wallet = db.Database.IsNpgsql()
            ? await db.Wallets.FromSqlInterpolated($"SELECT * FROM \"Wallets\" WHERE \"UserId\" = {user} FOR UPDATE").SingleOrDefaultAsync(ct)
            : await db.Wallets.SingleOrDefaultAsync(x => x.UserId == user, ct);
        if (wallet is null) return Fail("Không tìm thấy ví của tài khoản.", ErrorCodes.NotFound);
        if (db.Database.IsNpgsql())
            await db.Users.FromSqlInterpolated($"SELECT * FROM \"Users\" WHERE \"Id\" = {user} FOR NO KEY UPDATE")
                .SingleAsync(ct);

        var item = await db.ShopItems.AsNoTracking().SingleOrDefaultAsync(x => x.ItemId == request.ItemId, ct);
        if (item == null || !ShopItemCategories.IsSupported(item.Category))
            return Fail("Không tìm thấy vật phẩm có thể cấp.", ErrorCodes.NotFound);
        var owned = await db.InventoryItems.SingleOrDefaultAsync(x => x.UserId == user && x.ShopItemId == item.ItemId, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        if (request.Grant)
        {
            if (owned != null && (owned.ExpiresAtUtc == null || owned.ExpiresAtUtc > now))
                return Fail(owned.ExpiresAtUtc == null ? "Tài khoản đã sở hữu vật phẩm vĩnh viễn." : "Gói thuê của tài khoản vẫn còn hiệu lực.");
            if (ShopCatalogSeeder.ParentItemId(item.ItemId) is Guid parent &&
                !await db.InventoryItems.AnyAsync(x => x.UserId == user && x.ShopItemId == parent, ct))
                return Fail("Tài khoản cần sở hữu nhân vật hoặc thú cưng gốc.");
            if (await db.PaymentOrders.AnyAsync(x => x.UserId == user && x.FulfillmentShopItemId == item.ItemId &&
                (x.Status == PaymentOrderStatus.PAID || ((x.Status == PaymentOrderStatus.CREATED ||
                    x.Status == PaymentOrderStatus.PENDING_PAYMENT) && (x.ExpiresAtUtc == null || x.ExpiresAtUtc > now))), ct))
                return Fail("Vật phẩm đang được giữ cho một đơn thanh toán.");

            if (owned == null)
            {
                owned = new InventoryItem { InventoryItemId = Guid.NewGuid(), UserId = user, ShopItemId = item.ItemId };
                db.InventoryItems.Add(owned);
            }
            owned.Source = InventoryAcquisitionSource.ADMIN_GRANT;
            owned.PurchaseId = null;
            owned.ExpiresAtUtc = null;
            owned.AcquiredAtUtc = now;
        }
        else
        {
            if (owned?.Source != InventoryAcquisitionSource.ADMIN_GRANT)
                return Fail("Chỉ có thể thu hồi vật phẩm do quản trị viên cấp.");
            var equipped = await db.PlayerLoadoutItems.Include(x => x.InventoryItem)
                .Where(x => x.UserId == user).ToListAsync(ct);
            var affected = equipped.Where(x => x.InventoryItemId == owned.InventoryItemId ||
                ShopCatalogSeeder.ParentItemId(x.InventoryItem.ShopItemId) == item.ItemId).ToArray();
            if (affected.Length > 0)
            {
                db.PlayerLoadoutItems.RemoveRange(affected);
                await db.SaveChangesAsync(ct);
                await db.PlayerProfiles.Where(x => x.UserId == user)
                    .ExecuteUpdateAsync(x => x.SetProperty(p => p.PreferredLoadoutRevision, p => p.PreferredLoadoutRevision + 1), ct);
            }
            db.InventoryItems.Remove(owned);
        }
        db.AdminModerationActions.Add(new AdminModerationAction
        {
            Id = Guid.NewGuid(), AdminUserId = admin, TargetId = item.ItemId, TargetUserId = user,
            Action = request.Grant ? "INVENTORY_GRANT" : "INVENTORY_REVOKE", Reason = reason, CreatedAtUtc = now
        });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return ServiceResult<object>.Success(new { request.Grant, request.ItemId });
    }
}
