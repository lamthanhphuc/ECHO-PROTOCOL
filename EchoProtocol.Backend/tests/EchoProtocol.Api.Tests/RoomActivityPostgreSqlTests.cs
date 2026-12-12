using EchoProtocol.Api.DTOs.Admin;
using EchoProtocol.Api.Entities;
using EchoProtocol.Api.Enums;
using EchoProtocol.Api.Services;
using Xunit;

namespace EchoProtocol.Api.Tests;

public sealed partial class MatchResultPostgreSqlIntegrationTests
{
    [Fact, Trait("Category", "M4PostgreSqlIntegration")]
    public async Task RoomActivityUsesClosureTimeHistoricalStartsAndActualRegion()
    {
        await using var scope = await PostgresScope.CreateAsync();
        await using var db = scope.CreateDbContext();
        var now = new DateTime(2026, 12, 11, 17, 30, 0, DateTimeKind.Utc);
        var since = new DateTime(2026, 12, 5, 17, 0, 0, DateTimeKind.Utc);
        var host = Guid.NewGuid();
        db.Users.Add(new User
        {
            Id = host, Username = "room-host", Email = "room-host@example.test", PasswordHash = "fixture",
            Role = UserRole.PLAYER, Status = UserStatus.ACTIVE, CreatedAt = since.AddDays(-1), UpdatedAt = since
        });

        RoomSession AddRoom(DateTime? activated, DateTime? closed, string? reason, string? actualRegion)
        {
            var id = Guid.NewGuid();
            var room = new RoomSession
            {
                Id = id, CreateRequestId = Guid.NewGuid(), FusionSessionName = id.ToString("N"),
                HostUserId = host, Region = "jp", ActualRegion = actualRegion, ClosedAtUtc = closed, CloseReason = reason,
                CreatedAtUtc = (activated ?? since).AddMinutes(-1), ActivatedAtUtc = activated,
                LeaseExpiresAtUtc = closed ?? now.AddMinutes(-1)
            };
            db.RoomSessions.Add(room);
            return room;
        }

        void AddMatch(RoomSession? room, DateTime? started)
        {
            var id = Guid.NewGuid();
            db.MatchAuthorityBindings.Add(new MatchAuthorityBinding
            {
                MatchId = id, RoomSessionId = room?.Id, HostUserId = host, FusionSessionName = id.ToString("N"),
                MaxPlayers = 4, MapId = "SciFi", Difficulty = "NORMAL", StartedAtUtc = started,
                Status = started.HasValue ? MatchAuthorityStatus.InMatch : MatchAuthorityStatus.Lobby,
                CreatedAtUtc = (started ?? since).AddMinutes(-1), UpdatedAtUtc = started ?? since,
                LeaseExpiresAtUtc = now.AddMinutes(1)
            });
        }

        var previous = AddRoom(since.AddMinutes(-2), since, "HOST_LEFT", "asia");
        AddMatch(previous, since.AddMinutes(-1));
        var expired = AddRoom(since.AddMinutes(20), since.AddMinutes(30), "ROOM_LEASE_EXPIRED", "ASIA/cluster");
        AddMatch(expired, null);
        var adminClosed = AddRoom(since.AddMinutes(35), since.AddMinutes(40), "HOST_LEFT", "eu");
        db.AdminModerationActions.Add(new AdminModerationAction
        {
            Id = Guid.NewGuid(), TargetId = adminClosed.Id, Action = "CLOSE_ROOM", AdminUserId = host,
            CreatedAtUtc = adminClosed.ClosedAtUtc!.Value, Reason = "HOST_LEFT"
        });
        var unknown = AddRoom(since.AddMinutes(45), since.AddMinutes(49), " ", null);
        AddMatch(unknown, since.AddMinutes(46));
        var other = AddRoom(since.AddMinutes(50), since.AddMinutes(52), "Other recorded closure", "au");
        AddMatch(other, since.AddMinutes(53));
        var open = AddRoom(since.AddMinutes(54), null, null, "asia");
        AddMatch(open, since.AddMinutes(55));
        AddMatch(open, since.AddMinutes(60));
        AddMatch(null, since.AddMinutes(60));
        AddRoom(since.AddMinutes(-5), since.AddMinutes(-1), "ROOM_LEASE_EXPIRED", "eu");
        AddRoom(null, since.AddMinutes(70), "ROOM_LEASE_EXPIRED", null);
        AddRoom(now.AddMinutes(1), now.AddMinutes(2), "HOST_LEFT", "eu");
        await db.SaveChangesAsync();

        var report = await AdminRoomActivityReport.ReadAsync(db, now, 7, default);
        Assert.Equal(new DateOnly(2026, 12, 6), report.From);
        Assert.Equal(new DateOnly(2026, 12, 12), report.Through);
        Assert.Equal(5, report.ClosedRooms);
        Assert.Equal(3, report.ClosedWithoutMatch);
        Assert.Equal(5, report.ClosuresByReason.Count);
        Assert.All(report.ClosuresByReason, row => Assert.Equal(1, row.Count));
        Assert.Contains(new AdminRoomClosureCount("ADMIN", 1), report.ClosuresByReason);
        Assert.Contains(new AdminRoomClosureCount("ROOM_LEASE_EXPIRED", 1), report.ClosuresByReason);
        Assert.Contains(new AdminRoomClosureCount("UNKNOWN", 1), report.ClosuresByReason);
        Assert.Contains(new AdminRoomRegionCount("asia", 2, 2), report.Regions);
        Assert.Contains(new AdminRoomRegionCount("eu", 1, 0), report.Regions);
        Assert.Contains(new AdminRoomRegionCount("au", 1, 0), report.Regions);
        Assert.Contains(new AdminRoomRegionCount(null, 1, 3), report.Regions);
        Assert.DoesNotContain(report.Regions, row => row.Region == "jp");

        var empty = await AdminRoomActivityReport.ReadAsync(db, now.AddDays(-7), 7, default);
        Assert.Equal(0, empty.ClosedRooms);
        Assert.Equal(0, empty.ClosedWithoutMatch);
        Assert.Empty(empty.Regions);
    }
}
