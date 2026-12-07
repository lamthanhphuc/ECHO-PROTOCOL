using EchoProtocol.Api.Data;
using EchoProtocol.Api.DTOs.Admin;
using EchoProtocol.Api.Enums;
using Microsoft.EntityFrameworkCore;

namespace EchoProtocol.Api.Services;

public sealed class AdminDashboardService(AppDbContext db)
{
    public async Task<AdminDashboardResponse> GetAsync(CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var activeRooms = db.RoomSessions.AsNoTracking().Where(room => room.ClosedAtUtc == null
            && room.ActivatedAtUtc != null && room.LeaseExpiresAtUtc > now);
        var activeMatches = db.MatchAuthorityBindings.AsNoTracking().Where(match =>
            (match.Status == MatchAuthorityStatus.Lobby || match.Status == MatchAuthorityStatus.InMatch)
            && match.LeaseExpiresAtUtc > now
            && (match.RoomSessionId == null || activeRooms.Any(room => room.Id == match.RoomSessionId
                && room.CurrentMatchId == match.MatchId && room.MatchPublished)));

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
                room.CurrentMatchId, room.CreatedAtUtc, room.LeaseExpiresAtUtc, room.ActivatedAtUtc, room.ClosedAtUtc))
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
            registeredPlayers, recentRooms, processing);
    }
}
