using EchoProtocol.Api.Data;
using EchoProtocol.Api.DTOs.Admin;
using EchoProtocol.Api.Entities;
using EchoProtocol.Api.Enums;
using Microsoft.EntityFrameworkCore;

namespace EchoProtocol.Api.Services;

public sealed class AdminDashboardService(AppDbContext db, TimeProvider? clock = null)
{
    internal static IQueryable<RoomSession> ActiveRooms(AppDbContext db, DateTime now) =>
        db.RoomSessions.AsNoTracking().Where(room => room.ClosedAtUtc == null
            && room.ActivatedAtUtc != null && room.LeaseExpiresAtUtc > now);

    internal static IQueryable<MatchAuthorityBinding> LiveMatches(AppDbContext db, DateTime now)
    {
        var rooms = ActiveRooms(db, now);
        return db.MatchAuthorityBindings.AsNoTracking().Where(match =>
            (match.Status == MatchAuthorityStatus.Lobby || match.Status == MatchAuthorityStatus.InMatch)
            && match.LeaseExpiresAtUtc > now
            && (match.RoomSessionId == null || rooms.Any(room => room.Id == match.RoomSessionId
                && room.CurrentMatchId == match.MatchId && room.MatchPublished)));
    }

    internal static IQueryable<MatchAuthorityBinding> WithoutResult(IQueryable<MatchAuthorityBinding> matches) =>
        matches.Where(match => match.Status == MatchAuthorityStatus.Ended
            && match.StartedAtUtc != null && match.Result == null);

    public async Task<AdminDashboardResponse> GetAsync(CancellationToken ct, int? days = null)
    {
        var now = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        var activeRooms = ActiveRooms(db, now);
        var activeMatches = LiveMatches(db, now);

        var sessionPlayers = db.MatchPlayerBindings.AsNoTracking()
            .Where(player => player.DisconnectedAtUtc == null && player.KickedAtUtc == null
                && activeMatches.Any(match => match.MatchId == player.MatchId))
            .Select(player => player.UserId);
        var cutoff = now.AddSeconds(-90);
        var onlinePlayers = await db.Users.Where(user => user.Role == UserRole.PLAYER &&
            (user.LastGameHeartbeatAtUtc > cutoff || sessionPlayers.Contains(user.Id))).CountAsync(ct);
        var activeRoomCount = await activeRooms.CountAsync(ct);
        var activeMatchCount = await activeMatches.CountAsync(match => match.Status == MatchAuthorityStatus.InMatch, ct);
        var registeredPlayers = await db.Users.AsNoTracking().CountAsync(user => user.Role == UserRole.PLAYER, ct);
        var recentRooms = await db.RoomSessions.AsNoTracking()
            .OrderByDescending(room => room.CreatedAtUtc).ThenByDescending(room => room.Id).Take(5)
            .Select(room => new AdminDashboardRoom(room.Id, room.FusionSessionName,
                db.Users.Where(user => user.Id == room.HostUserId).Select(user => user.Username).FirstOrDefault() ?? "",
                room.CurrentMatchId, room.CreatedAtUtc, room.LeaseExpiresAtUtc, room.ActivatedAtUtc, room.ClosedAtUtc,
                activeMatches.Any(match => match.MatchId == room.CurrentMatchId && match.Status == MatchAuthorityStatus.InMatch),
                db.AdminModerationActions.Any(action => action.TargetId == room.Id && action.Action == "CLOSE_ROOM"),
                db.AdminModerationActions.Where(action => action.TargetId == room.Id && action.Action == "CLOSE_ROOM")
                    .Select(action => action.HostExecutedAtUtc).FirstOrDefault()))
            .ToArrayAsync(ct);
        var processing = await db.MatchProfileProcessingJobs.AsNoTracking()
            .Where(job => job.Status == "PENDING" || job.Status == "PROCESSING" || job.Status == "FAILED")
            .GroupBy(job => 1)
            .Select(jobs => new AdminProfileProcessingSummary(
                jobs.Count(job => job.Status == "PENDING"),
                jobs.Count(job => job.Status == "PROCESSING"),
                jobs.Count(job => job.Status == "PROCESSING" && job.LeaseExpiresAtUtc < now),
                jobs.Count(job => job.Status == "FAILED")))
            .SingleOrDefaultAsync(ct) ?? new AdminProfileProcessingSummary(0, 0, 0, 0);
        return new AdminDashboardResponse(now, onlinePlayers, activeRoomCount, activeMatchCount,
            registeredPlayers, recentRooms, processing, days.HasValue ? await ActivityAsync(now, days.Value, ct) : null);
    }

    private async Task<AdminDashboardActivity> ActivityAsync(DateTime now, int days, CancellationToken ct)
    {
        var from = now.AddHours(7).Date.AddHours(-7).AddDays(1 - days);
        var started = db.MatchAuthorityBindings.AsNoTracking()
            .Where(match => match.StartedAtUtc >= from && match.StartedAtUtc <= now);
        var counts = await started.GroupBy(_ => 1)
            .Select(matches => new
            {
                Started = matches.Count(),
                WithResult = matches.Count(match => match.Result != null),
                MissingResult = matches.Count(match => match.Status == MatchAuthorityStatus.Ended && match.Result == null)
            }).SingleOrDefaultAsync(ct);
        var players = await db.MatchPlayerBindings.AsNoTracking()
            .Where(player => (player.Participated || player.ResultPlayer != null)
                && started.Any(match => match.MatchId == player.MatchId))
            .Select(player => player.UserId).Distinct().CountAsync(ct);
        return new(from, players, counts?.Started ?? 0, counts?.WithResult ?? 0, counts?.MissingResult ?? 0);
    }
}
