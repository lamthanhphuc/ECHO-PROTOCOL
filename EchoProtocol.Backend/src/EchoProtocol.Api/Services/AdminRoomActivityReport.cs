using EchoProtocol.Api.Data;
using EchoProtocol.Api.DTOs.Admin;
using Microsoft.EntityFrameworkCore;

namespace EchoProtocol.Api.Services;

public static class AdminRoomActivityReport
{
    public static async Task<AdminRoomActivityResponse> ReadAsync(AppDbContext db, DateTime nowUtc, int days, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(nowUtc.AddHours(7));
        var first = today.AddDays(1 - days);
        var since = first.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(-7);
        var rooms = db.RoomSessions.AsNoTracking().Where(room => room.ActivatedAtUtc != null);
        var matches = db.MatchAuthorityBindings.AsNoTracking().Where(match => match.StartedAtUtc != null);
        var adminClosures = db.AdminModerationActions.AsNoTracking().Where(action => action.Action == "CLOSE_ROOM");

        var closures = await rooms.Where(room => room.ClosedAtUtc >= since && room.ClosedAtUtc <= nowUtc
                && room.ActivatedAtUtc <= room.ClosedAtUtc)
            .Select(room => new
            {
                Reason = adminClosures.Any(action => action.TargetId == room.Id && action.CreatedAtUtc == room.ClosedAtUtc)
                    ? "ADMIN" : room.CloseReason == "HOST_LEFT" ? "HOST_LEFT"
                    : room.CloseReason == "ROOM_LEASE_EXPIRED" ? "ROOM_LEASE_EXPIRED"
                    : string.IsNullOrWhiteSpace(room.CloseReason) ? "UNKNOWN" : "OTHER",
                WithoutMatch = !matches.Any(match => match.RoomSessionId == room.Id
                    && match.StartedAtUtc >= room.ActivatedAtUtc && match.StartedAtUtc <= room.ClosedAtUtc)
            })
            .GroupBy(room => room.Reason)
            .Select(group => new { Reason = group.Key, Count = group.Count(), WithoutMatch = group.Count(room => room.WithoutMatch) })
            .ToArrayAsync(ct);

        var openedByRegion = await rooms.Where(room => room.ActivatedAtUtc >= since && room.ActivatedAtUtc <= nowUtc)
            .GroupBy(room => room.ActualRegion).Select(group => new AdminRoomRegionCount(group.Key, group.Count(), 0))
            .ToArrayAsync(ct);
        var startedByRegion = await (
            from match in matches
            where match.StartedAtUtc >= since && match.StartedAtUtc <= nowUtc
            join room in rooms on match.RoomSessionId equals (Guid?)room.Id into linkedRooms
            from room in linkedRooms.DefaultIfEmpty()
            select room.ActivatedAtUtc <= match.StartedAtUtc
                && (room.ClosedAtUtc == null || match.StartedAtUtc <= room.ClosedAtUtc) ? room.ActualRegion : null)
            .GroupBy(region => region).Select(group => new AdminRoomRegionCount(group.Key, 0, group.Count()))
            .ToArrayAsync(ct);
        var regions = openedByRegion.Concat(startedByRegion).GroupBy(row => NormalizeRegion(row.Region))
            .Select(group => new AdminRoomRegionCount(group.Key, group.Sum(row => row.Rooms), group.Sum(row => row.Matches)))
            .OrderBy(row => row.Region == null).ThenByDescending(row => row.Rooms).ThenByDescending(row => row.Matches)
            .ThenBy(row => row.Region, StringComparer.Ordinal).ToArray();

        return new AdminRoomActivityResponse(first, today, closures.Sum(row => row.Count),
            closures.Sum(row => row.WithoutMatch), closures.Select(row => new AdminRoomClosureCount(row.Reason, row.Count)).ToArray(), regions);
    }

    private static string? NormalizeRegion(string? value)
    {
        var region = value?.Split('/', 2)[0].Trim().ToLowerInvariant();
        return region is null or "" or "auto" ? null : region;
    }
}
