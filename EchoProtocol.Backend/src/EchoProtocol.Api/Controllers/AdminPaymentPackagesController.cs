using System.Security.Claims;
using System.Text.Json;
using EchoProtocol.Api.Common;
using EchoProtocol.Api.Configurations;
using EchoProtocol.Api.Data;
using EchoProtocol.Api.DTOs.Payments;
using EchoProtocol.Api.Entities;
using EchoProtocol.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace EchoProtocol.Api.Controllers;

[ApiController]
[Authorize(Roles = "ADMIN")]
[Route("api/admin/payment-packages")]
public sealed class AdminPaymentPackagesController(
    AppDbContext db, IOptions<PaymentCatalogSettings> catalog, TimeProvider clock) : ControllerBase
{
    private static bool IsWallet(PaymentProductSettings item) =>
        item.Purpose.Trim().Equals("WALLET_CREDIT", StringComparison.OrdinalIgnoreCase) &&
        item.FulfillmentKind?.Trim().Equals("WALLET_CREDIT", StringComparison.OrdinalIgnoreCase) == true &&
        item.Currency.Trim().Equals("VND", StringComparison.OrdinalIgnoreCase) &&
        item.WalletCreditAmount > 0 && item.ShopItemId is null;

    [HttpGet("references")]
    public async Task<IActionResult> References(CancellationToken ct)
    {
        var codes = await db.PaymentOrders.AsNoTracking()
            .Select(order => order.ProductReference).Distinct().OrderBy(code => code).ToArrayAsync(ct);
        return Ok(ApiResponse<string[]>.Ok(codes));
    }

    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct, int page = 1)
    {
        const int size = 20;
        if (page < 1 || page > int.MaxValue / size)
            return BadRequest(ApiResponse<object>.Fail("Invalid page", ErrorCodes.ValidationError));

        var products = PaymentPackages.Merge(catalog.Value.Products, await PaymentPackages.LatestAsync(db, ct))
            .Where(IsWallet).Select(PaymentPackages.Summary)
            .OrderBy(x => x.Amount).ThenBy(x => x.ProductReference).ToArray();

        var history = await db.PaymentPackageVersions.AsNoTracking()
            .OrderByDescending(x => x.ChangedAtUtc).ThenBy(x => x.ProductReference).ThenByDescending(x => x.Revision)
            .Skip((page - 1) * size).Take(size)
            .Select(x => new { Version = x, Admin = db.Users.Where(u => u.Id == x.AdminUserId)
                .Select(u => u.Username).FirstOrDefault() })
            .ToListAsync(ct);
        var total = await db.PaymentPackageVersions.CountAsync(ct);
        return Ok(ApiResponse<object>.Ok(new
        {
            Items = products, Page = page, TotalPages = (int)Math.Ceiling((double)total / size),
            History = history.Select(x => new
            {
                x.Admin, x.Version.AdminUserId, x.Version.ChangedAtUtc,
                Before = x.Version.PreviousJson == null ? null : JsonSerializer.Deserialize<PaymentPackage>(x.Version.PreviousJson),
                After = PaymentPackages.Summary(PaymentPackages.Product(x.Version, null))
            })
        }));
    }

    [HttpPost]
    public async Task<IActionResult> Save(SavePaymentPackage input, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var actor)) return Unauthorized();
        var reference = input.ProductReference;
        var original = catalog.Value.Products.SingleOrDefault(p => p.ProductReference.Trim() == reference);
        var latest = await db.PaymentPackageVersions.AsNoTracking().Where(x => x.ProductReference == reference)
            .OrderByDescending(x => x.Revision).FirstOrDefaultAsync(ct);
        var current = latest is null ? original : PaymentPackages.Product(latest, original);
        if (input.ExpectedRevision != (current?.Revision ?? -1)) return Stale();
        if (input.DisplayName.Any(char.IsControl) || (original is not null && !IsWallet(original)) ||
            (current is null && (!reference.StartsWith("TOPUP_", StringComparison.Ordinal) ||
                !Guid.TryParseExact(reference[6..], "N", out _) || reference.Length != 38 ||
                await db.PaymentOrders.AnyAsync(x => x.ProductReference == reference, ct))))
            return BadRequest(ApiResponse<object>.Fail("Invalid package", ErrorCodes.ValidationError));

        if (input.IsActive == true && await db.Wallets.AnyAsync(w => w.Balance > int.MaxValue - input.WalletCredit, ct))
            return BadRequest(ApiResponse<object>.Fail("Wallet credit limit exceeded", ErrorCodes.PaymentFulfillmentTargetInvalid));

        var before = current is null ? null : PaymentPackages.Summary(current);
        var version = new PaymentPackageVersion
        {
            ProductReference = reference, Revision = (current?.Revision ?? 0) + 1,
            DisplayName = input.DisplayName.Trim(), Amount = input.Amount,
            WalletCredit = input.WalletCredit, IsActive = input.IsActive!.Value,
            AdminUserId = actor, ChangedAtUtc = clock.GetUtcNow().UtcDateTime,
            PreviousJson = before is null ? null : JsonSerializer.Serialize(before)
        };
        var after = PaymentPackages.Summary(PaymentPackages.Product(version, null));
        if (before is not null && before == after with { Revision = before.Revision })
            return Ok(ApiResponse<PaymentPackage>.Ok(before));

        db.PaymentPackageVersions.Add(version);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException error) when (error.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return Stale();
        }
        return Ok(ApiResponse<PaymentPackage>.Ok(after));
    }

    private ConflictObjectResult Stale() =>
        Conflict(ApiResponse<object>.Fail("Package changed. Reload before editing.", ErrorCodes.PaymentPackageChanged));
}
