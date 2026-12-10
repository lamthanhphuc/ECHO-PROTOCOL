using EchoProtocol.Api.Common;
using EchoProtocol.Api.Data;
using EchoProtocol.Api.DTOs.Shop;
using EchoProtocol.Api.Entities;
using EchoProtocol.Api.Enums;
using EchoProtocol.Api.Services.Interfaces;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace EchoProtocol.Api.Services;

public sealed class PurchaseService : IPurchaseService
{
    private const int MaximumIdempotencyKeyLength = 100;
    private const int MaximumHistoryPageSize = 100;

    private readonly AppDbContext _db;
    private readonly TimeProvider _timeProvider;

    public PurchaseService(AppDbContext db, TimeProvider timeProvider)
    {
        _db = db;
        _timeProvider = timeProvider;
    }

    public async Task<ServiceResult<PurchaseHistoryResponse>> GetOwnedHistoryAsync(
        Guid userId,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        var offset = ((long)page - 1) * pageSize;
        if (page < 1 || pageSize is < 1 or > MaximumHistoryPageSize || offset > int.MaxValue)
            return ServiceResult<PurchaseHistoryResponse>.Failure(
                "Page must be positive with a supported offset and pageSize must be between 1 and 100",
                ErrorCodes.ValidationError);

        var purchases = _db.PurchaseTransactions.AsNoTracking()
            .Where(purchase => purchase.UserId == userId);
        var totalItems = await purchases.CountAsync(cancellationToken);
        var totalPages = totalItems == 0
            ? 0
            : (int)Math.Ceiling(totalItems / (double)pageSize);
        var items = page > totalPages
            ? Array.Empty<PurchaseHistoryItemResponse>()
            : await purchases
                .OrderByDescending(purchase => purchase.CreatedAtUtc)
                .ThenByDescending(purchase => purchase.PurchaseId)
                .Skip((int)offset)
                .Take(pageSize)
                .Select(purchase => new PurchaseHistoryItemResponse(
                    purchase.PurchaseId,
                    purchase.ShopItemId,
                    purchase.ShopItem.ItemName,
                    purchase.ShopItem.Category,
                    purchase.PriceAtPurchase,
                    purchase.Status.ToString(),
                    purchase.CreatedAtUtc,
                    purchase.ExpiresAtUtc))
                .ToArrayAsync(cancellationToken);

        return ServiceResult<PurchaseHistoryResponse>.Success(new PurchaseHistoryResponse(
            items, page, pageSize, totalItems, totalPages), "Purchase history retrieved");
    }

    public async Task<ServiceResult<PurchaseResponse>> PurchaseAsync(
        Guid userId,
        PurchaseRequest request,
        CancellationToken cancellationToken = default)
    {
        var validation = Validate(request);
        if (validation is not null)
        {
            return Failure(validation, ErrorCodes.ValidationError);
        }

        var idempotencyKey = request.IdempotencyKey.Trim();
        var existing = await LoadPurchaseAsync(userId, idempotencyKey, cancellationToken);
        if (existing is not null)
        {
            return ResolveReplay(existing, request.ItemId);
        }

        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var item = await LockShopItemAsync(request.ItemId, cancellationToken);
            if (item is null)
            {
                return Failure("Shop item not found", ErrorCodes.ShopItemNotFound);
            }

            if (!item.IsOnSaleAt(_timeProvider.GetUtcNow().UtcDateTime))
            {
                return Failure("Shop item is not available for purchase", ErrorCodes.ShopItemInactive);
            }

            if (!ShopItemCategories.IsSupported(item.Category))
            {
                return Failure(
                    "Shop item category is not available for purchase",
                    ErrorCodes.ShopItemInactive);
            }

            var wallet = await LoadWalletForUpdateAsync(userId, cancellationToken);
            if (wallet is null)
            {
                return Failure("Wallet not found", ErrorCodes.PurchaseWalletNotFound);
            }

            existing = await LoadPurchaseAsync(userId, idempotencyKey, cancellationToken);
            if (existing is not null)
            {
                await transaction.RollbackAsync(cancellationToken);
                _db.ChangeTracker.Clear();
                return ResolveReplay(existing, request.ItemId);
            }

            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var promotion = await ShopCatalogService.ActivePromotions(_db, now)
                .SingleOrDefaultAsync(x => x.ShopItemId == item.ItemId && x.Price < item.Price, cancellationToken);
            var price = promotion?.Price ?? item.Price;
            if ((request.ExpectedPrice is int expectedPrice && expectedPrice != price) ||
                (request.HasPromotionExpectation && request.ExpectedPromotionId != promotion?.Id))
                return Failure("The displayed price changed. Refresh the catalog before purchasing.", ErrorCodes.ShopPriceChanged);
            if (!item.IsOnSaleAt(now))
                return Failure("Shop item is not available for purchase", ErrorCodes.ShopItemInactive);
            var rentalLimit = item.DailyRentalLimit;
            if (request.Accepts24HourRental != rentalLimit.HasValue)
                return Failure("Review and confirm the 24-hour rental terms before purchasing.", ErrorCodes.ShopSaleChanged);

            var parentId = ShopCatalogSeeder.ParentItemId(item.ItemId);
            if (parentId.HasValue && !await _db.InventoryItems.AnyAsync(inventory =>
                    inventory.UserId == userId && inventory.ShopItemId == parentId.Value, cancellationToken))
                return Failure("Own the base character or pet before purchasing a variant.", ErrorCodes.ShopParentRequired);

            var owned = await _db.InventoryItems.SingleOrDefaultAsync(
                inventory => inventory.UserId == userId && inventory.ShopItemId == item.ItemId, cancellationToken);
            if (owned != null && (owned.ExpiresAtUtc == null || owned.ExpiresAtUtc > now || !rentalLimit.HasValue))
            {
                return Failure(
                    "Player already owns this cosmetic item",
                    ErrorCodes.ShopItemAlreadyOwned);
            }

            var level = await _db.PlayerProfiles.Where(profile => profile.UserId == userId)
                .Select(profile => profile.Level).SingleOrDefaultAsync(cancellationToken);
            if (level < item.RequiredLevel)
                return Failure($"This item requires level {item.RequiredLevel}", ErrorCodes.ShopLevelRequired);

            if (await _db.PaymentOrders.AnyAsync(o => o.UserId == userId && o.FulfillmentShopItemId == item.ItemId &&
                (o.Status == PaymentOrderStatus.PAID || ((o.Status == PaymentOrderStatus.CREATED || o.Status == PaymentOrderStatus.PENDING_PAYMENT)
                    && (o.ExpiresAtUtc == null || o.ExpiresAtUtc > now))), cancellationToken))
                return Failure("An active payment already reserves this item", ErrorCodes.PaymentOrderConflict);

            if (wallet.Balance < price)
            {
                return Failure(
                    "Wallet balance is insufficient for this purchase",
                    ErrorCodes.InsufficientWalletBalance);
            }

            DateTime? expiresAtUtc = null;
            if (rentalLimit is int limit)
            {
                var (start, end) = ShopCatalogService.RentalDay(now);
                var sold = await ShopCatalogService.DailyRentalPurchases(_db, start, end)
                    .CountAsync(x => x.ShopItemId == item.ItemId, cancellationToken);
                // The locked shop row serializes sales and changes to the item's limit.
                if (sold >= limit)
                    return Failure("Today's rental allocation is sold out.", ErrorCodes.ShopSoldOut);
                expiresAtUtc = now.AddHours(24);
            }

            var offers = _db.ShopSaleBatches.AsNoTracking().Where(x => x.ShopItemId == item.ItemId);
            var batch = ShopSaleBatch.OfferAt(await offers.ToArrayAsync(cancellationToken), now);
            if (request.HasSaleBatchExpectation && request.ExpectedSaleBatchId != batch?.Id)
                return Failure("This sale batch changed. Refresh the catalog.", ErrorCodes.ShopSaleChanged);
            if (batch != null)
            {
                if (batch.StateAt(now) is "UPCOMING" or "ENDED")
                    return Failure("This Credits sale is not open.", ErrorCodes.ShopSaleNotOpen);
                var remaining = await offers.Where(x => x.Id == batch.Id && x.SoldCount < x.Quantity)
                    .ExecuteUpdateAsync(set => set.SetProperty(x => x.SoldCount, x => x.SoldCount + 1), cancellationToken);
                if (remaining != 1) return Failure("This Credits sale sold out.", ErrorCodes.ShopSoldOut);
            }

            var balanceAfter = checked(wallet.Balance - price);
            var purchaseId = Guid.NewGuid();
            var walletTransactionId = Guid.NewGuid();

            _db.WalletTransactions.Add(new WalletTransaction
            {
                Id = walletTransactionId,
                WalletId = wallet.Id,
                Type = WalletTransactionType.PURCHASE,
                Amount = -price,
                BalanceBefore = wallet.Balance,
                BalanceAfter = balanceAfter,
                ReferenceId = purchaseId,
                Description = $"Purchase shop item {item.ItemId:D}",
                CreatedAtUtc = now
            });
            _db.PurchaseTransactions.Add(new PurchaseTransaction
            {
                PurchaseId = purchaseId,
                UserId = userId,
                ShopItemId = item.ItemId,
                IdempotencyKey = idempotencyKey,
                PriceAtPurchase = price,
                OriginalPriceAtPurchase = promotion == null ? null : item.Price,
                ShopPromotionId = promotion?.Id,
                ShopSaleBatchId = batch?.Id,
                WalletTransactionId = walletTransactionId,
                Status = PurchaseTransactionStatus.COMPLETED,
                CreatedAtUtc = now,
                ExpiresAtUtc = expiresAtUtc
            });
            if (owned == null)
            {
                owned = new InventoryItem { InventoryItemId = Guid.NewGuid(), UserId = userId, ShopItemId = item.ItemId };
                _db.InventoryItems.Add(owned);
            }
            owned.Source = InventoryAcquisitionSource.PURCHASE;
            owned.PurchaseId = purchaseId;
            owned.AcquiredAtUtc = now;
            owned.ExpiresAtUtc = expiresAtUtc;

            wallet.Balance = balanceAfter;
            wallet.UpdatedAt = now;

            await _db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return ServiceResult<PurchaseResponse>.Success(new PurchaseResponse
            {
                PurchaseId = purchaseId,
                WalletTransactionId = walletTransactionId,
                ItemId = item.ItemId,
                PricePaid = price,
                WalletBalance = balanceAfter,
                PurchasedAtUtc = now,
                ExpiresAtUtc = expiresAtUtc,
                IsReplay = false
            }, "Purchase completed");
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);
            _db.ChangeTracker.Clear();

            existing = await LoadPurchaseAsync(userId, idempotencyKey, cancellationToken);
            if (existing is not null)
            {
                return ResolveReplay(existing, request.ItemId);
            }

            var ownsItem = await _db.InventoryItems.AsNoTracking().AnyAsync(
                inventory => inventory.UserId == userId &&
                             inventory.ShopItemId == request.ItemId,
                cancellationToken);
            return ownsItem
                ? Failure(
                    "Player already owns this cosmetic item",
                    ErrorCodes.ShopItemAlreadyOwned)
                : Failure(
                    "Purchase conflicted with another transaction",
                    ErrorCodes.PurchaseConflict);
        }
    }

    private async Task<ShopItem?> LockShopItemAsync(
        Guid itemId,
        CancellationToken cancellationToken)
    {
        if (_db.Database.ProviderName == "Npgsql.EntityFrameworkCore.PostgreSQL")
        {
            return await _db.ShopItems
                .FromSqlInterpolated(
                    $"SELECT * FROM \"ShopItems\" WHERE \"ItemId\" = {itemId} FOR NO KEY UPDATE")
                .SingleOrDefaultAsync(cancellationToken);
        }

        return await _db.ShopItems.SingleOrDefaultAsync(
            item => item.ItemId == itemId,
            cancellationToken);
    }

    private async Task<Wallet?> LoadWalletForUpdateAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        if (_db.Database.ProviderName == "Npgsql.EntityFrameworkCore.PostgreSQL")
        {
            return await _db.Wallets
                .FromSqlInterpolated(
                    $"SELECT * FROM \"Wallets\" WHERE \"UserId\" = {userId} FOR UPDATE")
                .SingleOrDefaultAsync(cancellationToken);
        }

        return await _db.Wallets.SingleOrDefaultAsync(
            wallet => wallet.UserId == userId,
            cancellationToken);
    }

    private async Task<PurchaseTransaction?> LoadPurchaseAsync(
        Guid userId,
        string idempotencyKey,
        CancellationToken cancellationToken) =>
        await _db.PurchaseTransactions.AsNoTracking()
            .Include(purchase => purchase.WalletTransaction)
            .SingleOrDefaultAsync(
                purchase => purchase.UserId == userId &&
                            purchase.IdempotencyKey == idempotencyKey,
                cancellationToken);

    private static ServiceResult<PurchaseResponse> ResolveReplay(
        PurchaseTransaction purchase,
        Guid requestedItemId)
    {
        if (purchase.ShopItemId != requestedItemId)
        {
            return Failure(
                "Idempotency key was already used for a different item",
                ErrorCodes.PurchaseIdempotencyConflict);
        }

        return ServiceResult<PurchaseResponse>.Success(new PurchaseResponse
        {
            PurchaseId = purchase.PurchaseId,
            WalletTransactionId = purchase.WalletTransactionId,
            ItemId = purchase.ShopItemId,
            PricePaid = purchase.PriceAtPurchase,
            WalletBalance = purchase.WalletTransaction.BalanceAfter,
            PurchasedAtUtc = purchase.CreatedAtUtc,
            ExpiresAtUtc = purchase.ExpiresAtUtc,
            IsReplay = true
        }, "Purchase already completed");
    }

    private static string? Validate(PurchaseRequest request)
    {
        if (request.ExpectedPrice < 0) return "ExpectedPrice cannot be negative";

        if (request.ItemId == Guid.Empty)
        {
            return "ItemId is required";
        }

        if (string.IsNullOrWhiteSpace(request.IdempotencyKey) ||
            request.IdempotencyKey.Trim().Length > MaximumIdempotencyKeyLength)
        {
            return $"IdempotencyKey must contain between 1 and {MaximumIdempotencyKeyLength} characters";
        }

        return request.ExtensionData is { Count: > 0 }
            ? "Purchase request contains unsupported fields"
            : null;
    }

    private static bool IsUniqueViolation(DbUpdateException exception) =>
        exception.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation
        };

    private static ServiceResult<PurchaseResponse> Failure(string message, string code) =>
        ServiceResult<PurchaseResponse>.Failure(message, code);
}
