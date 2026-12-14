using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;
using EchoProtocol.Api.Common;
using EchoProtocol.Api.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace EchoProtocol.Api.Services;

public sealed record ShopListing([Required, MaxLength(100)] string ItemName,
    [Required, MaxLength(1000)] string Description, [Required, StringLength(500, MinimumLength = 10)] string Reason);

public sealed record CreateShopListing(Guid ItemId, ShopListing Listing, [property: JsonRequired] [Range(0, 1000000)] int Price, [Required] bool? IsActive);
public sealed record EditShopListing(ShopListing Listing, DateTimeOffset ExpectedUpdatedAtUtc);

public sealed partial class EconomyAdminService
{
    private static bool ValidListing(ShopListing value) =>
        value.ItemName?.Trim().Length is >= 1 and <= 100 && value.Description?.Trim().Length is >= 1 and <= 1000 &&
        value.Reason?.Trim().Length is >= 10 and <= 500;

    public async Task<ServiceResult<object>> CreateItemAsync(Guid admin, CreateShopListing request, CancellationToken ct)
    {
        var definition = ShopCatalogSeeder.AuthoredItems.SingleOrDefault(x => x.ItemId == request.ItemId);
        if (definition is null || !ValidListing(request.Listing) || request.Price is < 0 or > 1000000 || request.IsActive is null)
            return Fail("Kiểm tra mã và thông tin vật phẩm.", ErrorCodes.ValidationError);
        if (await db.ShopItems.AnyAsync(x => x.ItemId == request.ItemId, ct))
            return Fail("Vật phẩm đã có trong danh mục.");
        if (ShopCatalogSeeder.ParentItemId(request.ItemId) is Guid parent && !await db.ShopItems.AnyAsync(x => x.ItemId == parent, ct))
            return Fail("Cần thêm vật phẩm gốc trước.");
        var now = clock.GetUtcNow().UtcDateTime;
        var item = ShopCatalogSeeder.NewItem(definition, now);
        item.ItemName = request.Listing.ItemName.Trim();
        item.Description = request.Listing.Description.Trim();
        item.Price = request.Price;
        item.IsActive = request.IsActive.Value;
        db.ShopItems.Add(item);
        RecordEconomyChange(admin, item.ItemId, "SHOP_CREATE", now, null, JsonSerializer.Serialize(new
        {
            item.ItemName, item.Description, item.Price, item.Category, item.IsActive
        }, HistoryJson), request.Listing.Reason);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (ex.GetBaseException() is PostgresException { SqlState: "23505" })
        { return Fail("Vật phẩm đã có trong danh mục."); }
        return ServiceResult<object>.Success(new { item.ItemId });
    }

    public async Task<ServiceResult<object>> EditItemAsync(Guid admin, Guid itemId, EditShopListing request, CancellationToken ct)
    {
        if (!ValidListing(request.Listing)) return Fail("Kiểm tra thông tin vật phẩm.", ErrorCodes.ValidationError);
        var name = request.Listing.ItemName.Trim();
        var description = request.Listing.Description.Trim();
        var now = clock.GetUtcNow().UtcDateTime;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var items = db.ShopItems.Where(x => x.ItemId == itemId && x.UpdatedAtUtc == request.ExpectedUpdatedAtUtc.UtcDateTime);
        var before = await items.Select(x => new { x.ItemName, x.Description }).SingleOrDefaultAsync(ct);
        if (before is null || await items.ExecuteUpdateAsync(x => x.SetProperty(i => i.ItemName, name)
                .SetProperty(i => i.Description, description).SetProperty(i => i.UpdatedAtUtc, now), ct) != 1)
            return Fail("Vật phẩm đã thay đổi. Hãy tải lại.");
        RecordEconomyChange(admin, itemId, "SHOP_EDIT", now, JsonSerializer.Serialize(before, HistoryJson),
            JsonSerializer.Serialize(new { ItemName = name, Description = description }, HistoryJson), request.Listing.Reason);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return ServiceResult<object>.Success(new { itemId });
    }
}
