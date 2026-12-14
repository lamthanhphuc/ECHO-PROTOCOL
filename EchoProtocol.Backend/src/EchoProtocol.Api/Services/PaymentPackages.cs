using EchoProtocol.Api.Configurations;
using EchoProtocol.Api.Data;
using EchoProtocol.Api.DTOs.Payments;
using EchoProtocol.Api.Entities;
using Microsoft.EntityFrameworkCore;

namespace EchoProtocol.Api.Services;

internal static class PaymentPackages
{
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
