using System.ComponentModel.DataAnnotations;
using EchoProtocol.Api.Common;
using EchoProtocol.Api.Data;
using EchoProtocol.Api.Entities;
using Microsoft.EntityFrameworkCore;

namespace EchoProtocol.Api.Services;

public sealed record SaveGameAnnouncement(
    [Required, StringLength(100)] string TitleVi, [Required, StringLength(100)] string TitleEn,
    [Required, StringLength(320)] string BodyVi, [Required, StringLength(320)] string BodyEn,
    DateTimeOffset StartsAtUtc, DateTimeOffset EndsAtUtc, int? ExpectedVersion, Guid? EventGiftId = null,
    bool BlocksNewMatches = false);

public sealed record ReadGameAnnouncement([Range(1, int.MaxValue)] int ExpectedVersion);

public sealed class GameAnnouncementService(AppDbContext db, TimeProvider clock)
{
    internal const string MatchAdmissionPausedMessage = "Scheduled maintenance. Creating rooms and starting matches are temporarily paused.";

    internal static Task<bool> IsMatchAdmissionPausedAsync(AppDbContext db, DateTime now, CancellationToken ct) =>
        db.GameAnnouncements.AnyAsync(announcement => announcement.BlocksNewMatches &&
            announcement.StartsAtUtc <= now && announcement.EndsAtUtc > now, ct);

    public async Task<ServiceResult<object>> GetAdminAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var rows = await db.GameAnnouncements.AsNoTracking().OrderByDescending(x => x.StartsAtUtc)
            .Select(x => new
            {
                x.Id, x.TitleVi, x.TitleEn, x.BodyVi, x.BodyEn, x.StartsAtUtc, x.EndsAtUtc, x.Version, x.EventGiftId, x.BlocksNewMatches,
                State = now < x.StartsAtUtc ? "UPCOMING" : now >= x.EndsAtUtc ? "ENDED" : "OPEN",
                ReadCount = db.GameAnnouncementReads.Count(read => read.AnnouncementId == x.Id && read.Version == x.Version)
            }).ToArrayAsync(ct);
        return ServiceResult<object>.Success(rows);
    }

    public async Task<ServiceResult<object>> GetPlayerAsync(Guid user, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var rows = await db.GameAnnouncements.AsNoTracking().Where(x => x.StartsAtUtc <= now && now < x.EndsAtUtc)
            .OrderByDescending(x => x.StartsAtUtc).ThenBy(x => x.Id)
            .Select(x => new
            {
                x.Id, x.TitleVi, x.TitleEn, x.BodyVi, x.BodyEn, x.EndsAtUtc, x.Version, x.BlocksNewMatches,
                EventGiftId = db.EventGifts.Any(gift => gift.Id == x.EventGiftId && gift.EndsAtUtc > now)
                    ? x.EventGiftId : null,
                IsRead = db.GameAnnouncementReads.Any(read => read.AnnouncementId == x.Id &&
                    read.UserId == user && read.Version == x.Version)
            }).ToArrayAsync(ct);
        return ServiceResult<object>.Success(rows);
    }

    public async Task<ServiceResult<object>> SaveAsync(Guid? id, Guid admin, SaveGameAnnouncement request, CancellationToken ct)
    {
        var start = request.StartsAtUtc.UtcDateTime;
        var end = request.EndsAtUtc.UtcDateTime;
        var titleVi = request.TitleVi?.Trim();
        var titleEn = request.TitleEn?.Trim();
        var bodyVi = request.BodyVi?.Trim();
        var bodyEn = request.BodyEn?.Trim();
        if (titleVi is not { Length: >= 1 and <= 100 } || titleEn is not { Length: >= 1 and <= 100 } ||
            bodyVi is not { Length: >= 1 and <= 320 } || bodyEn is not { Length: >= 1 and <= 320 } ||
            start >= end || (!id.HasValue && end <= clock.GetUtcNow().UtcDateTime))
            return ServiceResult<object>.Failure("Nội dung hoặc thời gian chưa hợp lệ.", ErrorCodes.ValidationError);

        if (request.EventGiftId.HasValue && !await db.EventGifts.AnyAsync(gift =>
                gift.Id == request.EventGiftId && gift.StartsAtUtc < end && gift.EndsAtUtc > start, ct))
            return ServiceResult<object>.Failure("Chọn quà sự kiện có thời gian trùng với lịch thông báo.", ErrorCodes.ValidationError);

        if (!id.HasValue)
        {
            var announcement = new GameAnnouncement
            {
                Id = Guid.NewGuid(), TitleVi = titleVi, TitleEn = titleEn, BodyVi = bodyVi, BodyEn = bodyEn,
                StartsAtUtc = start, EndsAtUtc = end, UpdatedBy = admin, EventGiftId = request.EventGiftId,
                BlocksNewMatches = request.BlocksNewMatches
            };
            db.GameAnnouncements.Add(announcement);
            await db.SaveChangesAsync(ct);
            return ServiceResult<object>.Success(new { announcement.Id, announcement.Version });
        }

        var count = await db.GameAnnouncements.Where(x => x.Id == id && x.Version == request.ExpectedVersion)
            .ExecuteUpdateAsync(update => update.SetProperty(x => x.TitleVi, titleVi).SetProperty(x => x.TitleEn, titleEn)
                .SetProperty(x => x.BodyVi, bodyVi).SetProperty(x => x.BodyEn, bodyEn)
                .SetProperty(x => x.StartsAtUtc, start).SetProperty(x => x.EndsAtUtc, end)
                .SetProperty(x => x.BlocksNewMatches, request.BlocksNewMatches)
                .SetProperty(x => x.UpdatedBy, admin).SetProperty(x => x.EventGiftId, request.EventGiftId)
                .SetProperty(x => x.Version, x => x.Version + 1), ct);
        return count == 1 ? ServiceResult<object>.Success(new { Id = id.Value })
            : ServiceResult<object>.Failure("Thông báo đã thay đổi. Hãy tải lại.", ErrorCodes.Conflict);
    }

    public async Task<ServiceResult<object>> MarkReadAsync(Guid user, Guid id, int version, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "GameAnnouncementReads" ("AnnouncementId", "UserId", "Version", "ReadAtUtc")
            SELECT "Id", {user}, "Version", {now} FROM "GameAnnouncements"
            WHERE "Id" = {id} AND "Version" = {version} AND "StartsAtUtc" <= {now} AND "EndsAtUtc" > {now}
            ON CONFLICT ("AnnouncementId", "UserId", "Version") DO NOTHING
            """, ct);
        if (inserted == 0 && !await db.GameAnnouncementReads.AnyAsync(x =>
            x.AnnouncementId == id && x.UserId == user && x.Version == version, ct))
            return ServiceResult<object>.Failure("Announcement changed or is no longer visible.", ErrorCodes.Conflict);
        return ServiceResult<object>.Success(new { Id = id, Version = version, IsRead = true });
    }
}
