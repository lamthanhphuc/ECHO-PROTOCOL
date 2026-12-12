using System.ComponentModel.DataAnnotations;
using System.Data;
using EchoProtocol.Api.Common;
using EchoProtocol.Api.Data;
using EchoProtocol.Api.Entities;
using EchoProtocol.Api.Enums;
using Microsoft.EntityFrameworkCore;

namespace EchoProtocol.Api.Services;

public sealed record SaveEventGift([Required, StringLength(100)] string TitleVi, [Required, StringLength(100)] string TitleEn,
    [Range(1, 10000)] int Credits, [Range(1, 100000)] int Quantity, DateTimeOffset StartsAtUtc, DateTimeOffset EndsAtUtc,
    int? ExpectedVersion);

public sealed record ClaimEventGift([Range(1, int.MaxValue)] int ExpectedVersion);

public sealed record EventGiftView(Guid Id, string TitleVi, string TitleEn, int Credits, int Quantity, int ClaimedCount,
    int Remaining, DateTime StartsAtUtc, DateTime EndsAtUtc, string State, int Version, Guid? ReceiptId, int? ClaimedCredits);

public sealed record EventGiftReceipt(Guid ReceiptId, int Credits, bool AlreadyClaimed);

public sealed record EventGiftCampaignTotals(int AccountsInPeriod, long CreditsInPeriod, long CreditsIssued);

public sealed record AdminEventGiftReport(EventGiftView[] Gifts, int AccountsInPeriod,
    IReadOnlyDictionary<Guid, EventGiftCampaignTotals> Campaigns);

public sealed class EventGiftService(AppDbContext db, TimeProvider clock)
{
    public const string NotOpen = "EVENT_GIFT_NOT_OPEN";
    public const string SoldOut = "EVENT_GIFT_SOLD_OUT";
    public const string Changed = "EVENT_GIFT_CHANGED";

    public async Task<ServiceResult<EventGiftView[]>> GetAdminAsync(CancellationToken ct) =>
        ServiceResult<EventGiftView[]>.Success(await ReadAdminGiftsAsync(clock.GetUtcNow().UtcDateTime, ct));

    public async Task<ServiceResult<AdminEventGiftReport>> GetAdminReportAsync(int days, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var from = ShopCatalogService.RentalDay(now).Start.AddDays(1 - days);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var gifts = await ReadAdminGiftsAsync(now, ct);
        var receipts = db.WalletTransactions.AsNoTracking()
            .Where(receipt => receipt.Type == WalletTransactionType.EVENT_GIFT && receipt.CreatedAtUtc <= now
                && db.EventGifts.Any(gift => gift.Id == receipt.ReferenceId));
        var accountsInPeriod = await receipts.Where(receipt => receipt.CreatedAtUtc >= from)
            .Select(receipt => receipt.Wallet.UserId).Distinct().CountAsync(ct);
        var campaigns = await receipts.GroupBy(receipt => receipt.ReferenceId)
            .Select(group => new
            {
                Id = group.Key,
                AccountsInPeriod = group.Where(receipt => receipt.CreatedAtUtc >= from)
                    .Select(receipt => receipt.Wallet.UserId).Distinct().Count(),
                CreditsInPeriod = group.Where(receipt => receipt.CreatedAtUtc >= from).Sum(receipt => (long)receipt.Amount),
                CreditsIssued = group.Sum(receipt => (long)receipt.Amount)
            })
            .ToDictionaryAsync(row => row.Id,
                row => new EventGiftCampaignTotals(row.AccountsInPeriod, row.CreditsInPeriod, row.CreditsIssued), ct);
        await transaction.CommitAsync(ct);
        return ServiceResult<AdminEventGiftReport>.Success(new(gifts, accountsInPeriod, campaigns));
    }

    private async Task<EventGiftView[]> ReadAdminGiftsAsync(DateTime now, CancellationToken ct)
    {
        var gifts = await db.EventGifts.AsNoTracking().OrderByDescending(x => x.StartsAtUtc).ThenBy(x => x.Id).ToArrayAsync(ct);
        return gifts.Select(gift => View(gift, now)).ToArray();
    }

    public async Task<ServiceResult<EventGiftView[]>> GetPlayerAsync(Guid user, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var gifts = await db.EventGifts.AsNoTracking().Where(x => x.EndsAtUtc > now)
            .OrderBy(x => x.StartsAtUtc).ThenBy(x => x.Id)
            .Select(x => new
            {
                Gift = x,
                Receipt = db.WalletTransactions.Where(t => t.Wallet.UserId == user &&
                    t.Type == WalletTransactionType.EVENT_GIFT && t.ReferenceId == x.Id)
                    .Select(t => new { t.Id, t.Amount }).FirstOrDefault()
            }).ToArrayAsync(ct);
        return ServiceResult<EventGiftView[]>.Success(gifts.Select(x => View(x.Gift, now, x.Receipt?.Id, x.Receipt?.Amount)).ToArray());
    }

    public async Task<ServiceResult<EventGiftView>> SaveAsync(Guid? id, Guid admin, SaveEventGift request, CancellationToken ct)
    {
        var start = request.StartsAtUtc.UtcDateTime;
        var end = request.EndsAtUtc.UtcDateTime;
        var titleVi = request.TitleVi?.Trim();
        var titleEn = request.TitleEn?.Trim();
        var now = clock.GetUtcNow().UtcDateTime;
        if (titleVi is not { Length: >= 1 and <= 100 } || titleEn is not { Length: >= 1 and <= 100 } ||
            request.Credits is < 1 or > 10000 || request.Quantity is < 1 or > 100000 ||
            end <= start || (!id.HasValue && end <= now))
            return ServiceResult<EventGiftView>.Failure("Tên, Credits, số suất hoặc thời gian chưa hợp lệ.", ErrorCodes.ValidationError);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var gift = id.HasValue ? await LockGiftAsync(id.Value, ct) : null;
        if (id.HasValue)
        {
            if (gift == null)
                return ServiceResult<EventGiftView>.Failure("Không tìm thấy quà sự kiện.", ErrorCodes.NotFound);
            if (gift.Version != request.ExpectedVersion)
                return ServiceResult<EventGiftView>.Failure("Quà vừa được chỉnh sửa. Hãy tải lại.", ErrorCodes.Conflict);
            if (request.Quantity < gift.ClaimedCount)
                return ServiceResult<EventGiftView>.Failure("Tổng suất phải ít nhất bằng số suất đã nhận.", ErrorCodes.Conflict);
            gift.Version++;
        }
        else
        {
            gift = new EventGift { Id = Guid.NewGuid() };
            db.EventGifts.Add(gift);
        }
        gift.TitleVi = titleVi;
        gift.TitleEn = titleEn;
        gift.Credits = request.Credits;
        gift.Quantity = request.Quantity;
        gift.StartsAtUtc = start;
        gift.EndsAtUtc = end;
        gift.UpdatedBy = admin;
        gift.UpdatedAtUtc = now;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return ServiceResult<EventGiftView>.Success(View(gift, now));
    }

    public async Task<ServiceResult<EventGiftReceipt>> ClaimAsync(Guid user, Guid id, int expectedVersion, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var gift = await LockGiftAsync(id, ct);
        if (gift == null)
            return ServiceResult<EventGiftReceipt>.Failure("Event gift not found", ErrorCodes.NotFound);

        var receipt = await db.WalletTransactions.AsNoTracking().SingleOrDefaultAsync(x => x.Wallet.UserId == user &&
            x.Type == WalletTransactionType.EVENT_GIFT && x.ReferenceId == id, ct);
        if (receipt != null)
            return ServiceResult<EventGiftReceipt>.Success(new(receipt.Id, receipt.Amount, true));

        if (gift.Version != expectedVersion)
            return ServiceResult<EventGiftReceipt>.Failure("Event gift has changed", Changed);
        var wallet = db.Database.IsNpgsql()
            ? await db.Wallets.FromSqlInterpolated($"SELECT * FROM \"Wallets\" WHERE \"UserId\" = {user} FOR UPDATE").SingleOrDefaultAsync(ct)
            : await db.Wallets.SingleOrDefaultAsync(x => x.UserId == user, ct);
        if (wallet == null)
            return ServiceResult<EventGiftReceipt>.Failure("Wallet not found", ErrorCodes.NotFound);

        var now = clock.GetUtcNow().UtcDateTime;
        if (now < gift.StartsAtUtc || now >= gift.EndsAtUtc)
            return ServiceResult<EventGiftReceipt>.Failure("Event gift is not open", NotOpen);
        if (gift.ClaimedCount >= gift.Quantity)
            return ServiceResult<EventGiftReceipt>.Failure("Event gift is sold out", SoldOut);
        if (wallet.Balance > int.MaxValue - gift.Credits)
            return ServiceResult<EventGiftReceipt>.Failure("Wallet balance limit reached", ErrorCodes.Conflict);

        receipt = new WalletTransaction
        {
            Id = Guid.NewGuid(), WalletId = wallet.Id, Type = WalletTransactionType.EVENT_GIFT, Amount = gift.Credits,
            BalanceBefore = wallet.Balance, BalanceAfter = wallet.Balance + gift.Credits,
            ReferenceId = id, Description = gift.TitleVi, CreatedAtUtc = now
        };
        db.WalletTransactions.Add(receipt);
        wallet.Balance = receipt.BalanceAfter;
        wallet.UpdatedAt = now;
        gift.ClaimedCount++;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return ServiceResult<EventGiftReceipt>.Success(new(receipt.Id, receipt.Amount, false));
    }

    private Task<EventGift?> LockGiftAsync(Guid id, CancellationToken ct) => db.Database.IsNpgsql()
        ? db.EventGifts.FromSqlInterpolated($"SELECT * FROM \"EventGifts\" WHERE \"Id\" = {id} FOR NO KEY UPDATE").SingleOrDefaultAsync(ct)
        : db.EventGifts.SingleOrDefaultAsync(x => x.Id == id, ct);

    private static EventGiftView View(EventGift gift, DateTime now, Guid? receipt = null, int? claimedCredits = null) =>
        new(gift.Id, gift.TitleVi, gift.TitleEn, gift.Credits, gift.Quantity, gift.ClaimedCount, gift.Quantity - gift.ClaimedCount,
            gift.StartsAtUtc, gift.EndsAtUtc, gift.StateAt(now), gift.Version, receipt, claimedCredits);
}
