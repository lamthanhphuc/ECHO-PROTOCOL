using EchoProtocol.Api.Common;
using EchoProtocol.Api.Data;
using EchoProtocol.Api.DTOs.Inventory;
using EchoProtocol.Api.Enums;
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
        var items = await (
            from inventory in _db.InventoryItems.AsNoTracking()
            where inventory.UserId == userId
            orderby inventory.AcquiredAtUtc, inventory.InventoryItemId
            let paymentOrderId = _db.PaymentFulfillments
                .Where(payment => payment.InventoryItemId == inventory.InventoryItemId && payment.PaymentOrder.UserId == userId)
                .OrderBy(payment => payment.CompletedAtUtc).ThenBy(payment => payment.PaymentOrderId)
                .Select(payment => (Guid?)payment.PaymentOrderId).FirstOrDefault()
            join order in _db.PaymentOrders on paymentOrderId equals (Guid?)order.PaymentOrderId into orders
            from payment in orders.DefaultIfEmpty()
            select new InventoryItemResponse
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
                PaymentOrderId = paymentOrderId,
                PaymentAmount = payment != null && inventory.Source == InventoryAcquisitionSource.PAYMENT ? payment.Amount : null,
                PaymentCurrency = payment != null && inventory.Source == InventoryAcquisitionSource.PAYMENT ? payment.Currency : null,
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
