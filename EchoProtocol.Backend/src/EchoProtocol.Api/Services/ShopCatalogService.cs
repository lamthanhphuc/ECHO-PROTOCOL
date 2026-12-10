using EchoProtocol.Api.Common;
using EchoProtocol.Api.Data;
using EchoProtocol.Api.DTOs.Shop;
using EchoProtocol.Api.Entities;
using EchoProtocol.Api.Services.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace EchoProtocol.Api.Services;

public sealed class ShopCatalogService : IShopCatalogService
{
    public const int DefaultPageSize = 20;
    public const int MaximumPageSize = 100;

    private readonly AppDbContext _db;

    private readonly TimeProvider _clock;

    public ShopCatalogService(AppDbContext db, TimeProvider? clock = null)
    {
        _db = db;
        _clock = clock ?? TimeProvider.System;
    }

    internal static (DateTime Start, DateTime End) RentalDay(DateTime utc)
    {
        var start = utc.AddHours(7).Date.AddHours(-7);
        return (start, start.AddDays(1));
    }

    internal static IQueryable<PurchaseTransaction> DailyRentalPurchases(AppDbContext db, DateTime start, DateTime end) =>
        db.PurchaseTransactions.Where(x => x.ExpiresAtUtc != null && x.CreatedAtUtc >= start && x.CreatedAtUtc < end);

    internal static IQueryable<ShopPromotion> ActivePromotions(AppDbContext db, DateTime now) =>
        db.ShopPromotions.AsNoTracking().Where(x => x.StartsAtUtc <= now && x.EndsAtUtc > now);

    internal static IQueryable<ShopItem> OnSale(IQueryable<ShopItem> items, DateTime now) => items.Where(item =>
        item.IsActive && (item.SaleStartsAtUtc == null || item.SaleStartsAtUtc <= now) &&
        (item.SaleEndsAtUtc == null || item.SaleEndsAtUtc > now));

    public async Task<ServiceResult<ShopCatalogResponse>> GetItemsAsync(
        string? category,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default,
        Guid? itemId = null)
    {
        if (page < 1 || pageSize is < 1 or > MaximumPageSize)
        {
            return ServiceResult<ShopCatalogResponse>.Failure(
                $"Page must be at least 1 and pageSize must be between 1 and {MaximumPageSize}",
                ErrorCodes.ValidationError);
        }

        var skip = (long)(page - 1) * pageSize;
        if (skip > int.MaxValue)
        {
            return ServiceResult<ShopCatalogResponse>.Failure(
                "Requested page is outside the supported pagination range",
                ErrorCodes.ValidationError);
        }

        var normalizedCategory = string.IsNullOrWhiteSpace(category)
            ? null
            : category.Trim().ToUpperInvariant();
        if (normalizedCategory is { Length: > 50 })
        {
            return ServiceResult<ShopCatalogResponse>.Failure(
                "Category must not exceed 50 characters",
                ErrorCodes.ValidationError);
        }

        var now = _clock.GetUtcNow().UtcDateTime;
        var query = OnSale(_db.ShopItems.AsNoTracking(), now).Where(item =>
            (item.Category == ShopItemCategories.Character ||
             item.Category == ShopItemCategories.TeamTool ||
             item.Category == ShopItemCategories.Pet ||
             item.Category == ShopItemCategories.PetSkin ||
             item.Category == ShopItemCategories.CharacterOutfit));
        if (normalizedCategory is not null)
        {
            query = query.Where(item => item.Category == normalizedCategory);
        }

        if (itemId.HasValue) query = query.Where(item => item.ItemId == itemId.Value);
        var totalItems = await query.CountAsync(cancellationToken);
        var items = await query
            .OrderBy(item => item.ItemName)
            .ThenBy(item => item.ItemId)
            .Skip((int)skip)
            .Take(pageSize)
            .Select(item => new ShopItemResponse
            {
                ItemId = item.ItemId,
                Name = item.ItemName,
                Category = item.Category,
                Price = item.Price,
                RequiredLevel = item.RequiredLevel,
                Description = item.Description,
                AssetReference = item.AssetReference
            })
            .ToArrayAsync(cancellationToken);

        var ids = items.Select(x => x.ItemId).ToArray();
        var promotionWindows = await _db.ShopPromotions.AsNoTracking().Where(x => ids.Contains(x.ShopItemId) && x.EndsAtUtc > now)
            .ToArrayAsync(cancellationToken);
        var promotions = promotionWindows.Where(x => x.StartsAtUtc <= now).ToDictionary(x => x.ShopItemId);
        var batches = (await _db.ShopSaleBatches.AsNoTracking().Where(x => ids.Contains(x.ShopItemId))
            .OrderBy(x => x.StartsAtUtc).ToArrayAsync(cancellationToken)).ToLookup(x => x.ShopItemId);
        var limits = await _db.ShopItems.AsNoTracking().Where(x => ids.Contains(x.ItemId) && x.DailyRentalLimit != null)
            .Select(x => new { x.ItemId, Limit = x.DailyRentalLimit!.Value }).ToDictionaryAsync(x => x.ItemId, x => x.Limit, cancellationToken);
        var (start, end) = RentalDay(now);
        var soldToday = limits.Count == 0 ? new Dictionary<Guid, int>()
            : await DailyRentalPurchases(_db, start, end).Where(x => ids.Contains(x.ShopItemId))
                .GroupBy(x => x.ShopItemId).Select(g => new { ItemId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.ItemId, x => x.Count, cancellationToken);
        foreach (var item in items)
        {
            item.ParentItemId = ShopCatalogSeeder.ParentItemId(item.ItemId);
            if (promotions.TryGetValue(item.ItemId, out var promo) && promo.Price < item.Price)
            {
                item.Promotion = new(promo.Id, item.Price, promo.Price, promo.StartsAtUtc, promo.EndsAtUtc);
                item.Price = promo.Price;
            }
            if (limits.TryGetValue(item.ItemId, out var limit))
            {
                var sold = soldToday.GetValueOrDefault(item.ItemId);
                item.DailyRental = new(limit, sold, Math.Max(0, limit - sold), end);
            }
            var batch = ShopSaleBatch.OfferAt(batches[item.ItemId], now);
            if (batch != null)
                item.SaleBatch = new(batch.Id, batch.Quantity, batch.SoldCount, batch.Quantity - batch.SoldCount,
                    batch.StartsAtUtc, batch.EffectiveEnd, batch.StateAt(now));
        }

        var refreshAt = promotionWindows.SelectMany(x => new[] { x.StartsAtUtc, x.EndsAtUtc })
            .Concat(batches.SelectMany(group => group.Where(x => x.EffectiveEnd > now)
                .SelectMany(x => new[] { x.StartsAtUtc, x.EffectiveEnd })))
            .Concat(limits.Count > 0 ? new[] { end } : [])
            .Where(x => x > now).Select(x => (DateTime?)x).Min();
        return ServiceResult<ShopCatalogResponse>.Success(new ShopCatalogResponse
        {
            Items = items,
            Page = page,
            PageSize = pageSize,
            TotalItems = totalItems,
            RefreshAtUtc = refreshAt,
            TotalPages = totalItems == 0
                ? 0
                : (int)Math.Ceiling(totalItems / (double)pageSize)
        }, "Shop catalog retrieved");
    }
}
