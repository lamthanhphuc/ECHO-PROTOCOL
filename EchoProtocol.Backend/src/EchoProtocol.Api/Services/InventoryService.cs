using EchoProtocol.Api.Common;
using EchoProtocol.Api.Data;
using EchoProtocol.Api.DTOs.Inventory;
using EchoProtocol.Api.Services.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace EchoProtocol.Api.Services;

public sealed class InventoryService : IInventoryService
{
    private readonly AppDbContext _db;

    private readonly TimeProvider _clock;

    public InventoryService(AppDbContext db, TimeProvider? clock = null)
    {
        _db = db;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<ServiceResult<InventoryResponse>> GetCurrentAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        var items = await _db.InventoryItems.AsNoTracking()
            .Where(inventory => inventory.UserId == userId)
            .OrderBy(inventory => inventory.AcquiredAtUtc)
            .ThenBy(inventory => inventory.InventoryItemId)
            .Select(inventory => new InventoryItemResponse
            {
                InventoryItemId = inventory.InventoryItemId,
                ItemId = inventory.ShopItemId,
                ItemName = inventory.ShopItem.ItemName,
                Category = inventory.ShopItem.Category,
                AssetReference = inventory.ShopItem.AssetReference,
                Source = inventory.Source,
                PurchaseId = inventory.PurchaseId,
                WalletTransactionId = inventory.PurchaseTransaction == null ? null : inventory.PurchaseTransaction.WalletTransactionId,
                PricePaid = inventory.PurchaseTransaction == null ? null : inventory.PurchaseTransaction.PriceAtPurchase,
                PaymentOrderId = _db.PaymentFulfillments.Where(x => x.InventoryItemId == inventory.InventoryItemId && x.PaymentOrder.UserId == userId)
                    .Select(x => (Guid?)x.PaymentOrderId).FirstOrDefault(),
                ExpiresAtUtc = inventory.ExpiresAtUtc,
                IsUsable = inventory.ExpiresAtUtc == null || inventory.ExpiresAtUtc > now,
                AcquiredAtUtc = inventory.AcquiredAtUtc
            })
            .ToArrayAsync(cancellationToken);

        foreach (var item in items) item.ParentItemId = ShopCatalogSeeder.ParentItemId(item.ItemId);

        return ServiceResult<InventoryResponse>.Success(
            new InventoryResponse { Items = items },
            "Inventory retrieved");
    }
}
