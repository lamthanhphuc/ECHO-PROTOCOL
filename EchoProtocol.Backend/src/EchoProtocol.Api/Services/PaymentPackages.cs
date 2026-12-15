using EchoProtocol.Api.Configurations;
using EchoProtocol.Api.Data;
using EchoProtocol.Api.DTOs.Payments;
using EchoProtocol.Api.Entities;
using EchoProtocol.Api.Enums;
using Microsoft.EntityFrameworkCore;

namespace EchoProtocol.Api.Services;

internal static class PaymentPackages
{
    internal static async Task<Wallet?> LoadWalletForUpdateAsync(AppDbContext db, Guid userId, CancellationToken cancellationToken)
    {
        if (db.Database.ProviderName == "Npgsql.EntityFrameworkCore.PostgreSQL")
            return await db.Wallets.FromSqlInterpolated(
                $"SELECT * FROM \"Wallets\" WHERE \"UserId\" = {userId} FOR UPDATE")
                .SingleOrDefaultAsync(cancellationToken);
        return await db.Wallets.SingleOrDefaultAsync(
            item => item.UserId == userId, cancellationToken);
    }

    internal static async Task<bool> HasCapacityAsync(AppDbContext db, Wallet wallet, int credits, DateTime now,
        Guid? currentOrder, CancellationToken ct)
    {
        var pending = await db.PaymentOrders.Where(o => o.UserId == wallet.UserId && o.PaymentOrderId != currentOrder &&
            o.WalletCreditAmount > 0 && (o.Status == PaymentOrderStatus.PAID ||
                ((o.Status == PaymentOrderStatus.CREATED || o.Status == PaymentOrderStatus.PENDING_PAYMENT) &&
                    (o.ExpiresAtUtc == null || o.ExpiresAtUtc > now))))
            .SumAsync(o => (long?)o.WalletCreditAmount, ct) ?? 0;
        return credits > 0 && pending <= (long)int.MaxValue - wallet.Balance - credits;
    }

    public static Task<List<PaymentPackageVersion>> LatestAsync(AppDbContext db, CancellationToken ct) =>
        db.PaymentPackageVersions.AsNoTracking()
            .Where(row => !db.PaymentPackageVersions.Any(newer =>
                newer.ProductReference == row.ProductReference && newer.Revision > row.Revision))
            .ToListAsync(ct);

    public static PaymentProductSettings Product(PaymentPackageVersion version, PaymentProductSettings? original) =>
        new()
        {
            ProductReference = version.ProductReference,
            Revision = version.Revision,
            DisplayName = version.DisplayName,
            Amount = version.Amount,
            Currency = "VND",
            WalletCreditAmount = version.WalletCredit,
            IsActive = version.IsActive,
            Purpose = "WALLET_CREDIT",
            FulfillmentKind = "WALLET_CREDIT",
            ExpiresAfterMinutes = original?.ExpiresAfterMinutes ?? 30
        };

    public static IEnumerable<PaymentProductSettings> Merge(PaymentProductSettings[] configured,
        IEnumerable<PaymentPackageVersion> versions)
    {
        var latest = versions.ToDictionary(x => x.ProductReference);
        foreach (var product in configured)
            yield return latest.Remove(product.ProductReference.Trim(), out var edited) ? Product(edited, product) : product;
        foreach (var added in latest.Values)
            yield return Product(added, null);
    }

    public static PaymentPackage Summary(PaymentProductSettings item) =>
        new(item.ProductReference.Trim(), item.Revision, item.DisplayName.Trim(), item.Amount,
            item.WalletCreditAmount!.Value, item.IsActive);
}
