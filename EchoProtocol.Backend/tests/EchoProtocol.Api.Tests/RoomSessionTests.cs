using EchoProtocol.Api.Data;
using EchoProtocol.Api.Common;
using EchoProtocol.Api.Configurations;
using EchoProtocol.Api.DTOs.MatchAuthority;
using EchoProtocol.Api.Entities;
using EchoProtocol.Api.Enums;
using EchoProtocol.Api.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Xunit;

namespace EchoProtocol.Api.Tests;

public sealed class RoomSessionTests
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task ActiveHandoffClosesOnlyAnExpiredReservationAndTransfersBothHosts(bool roomExpired, bool matchExpired)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        var host = Guid.NewGuid();
        var successor = Guid.NewGuid();
        db.Users.AddRange(
            new User { Id = host, Username = "previous-host", Email = "previous@test.invalid", PasswordHash = "hash" },
            new User { Id = successor, Username = "successor", Email = "successor@test.invalid", PasswordHash = "hash" });
        await db.SaveChangesAsync();
        var rooms = new RoomSessionService(db);
        var settings = Options.Create(new MatchAuthoritySettings());
        var authority = new MatchAuthorityService(db, new MatchJoinProofService(settings, TimeProvider.System), settings, TimeProvider.System);
        var roomId = (await rooms.CreateAsync(host, new CreateRoomRequest(Guid.NewGuid(), "current-room", "asia"), default)).Data!.RoomInstanceId;
        var matchId = (await rooms.PrepareMatchAsync(host, roomId, new PrepareRoomMatchRequest(Guid.NewGuid(), 2), default)).Data!.MatchId;
        Assert.True((await rooms.ActivateAsync(host, roomId, new ActivateRoomRequest("asia"), default)).IsSuccess);
        Assert.True((await rooms.ConfirmPublicationAsync(host, roomId, matchId, default)).IsSuccess);
        var previousRoomId = (await rooms.CreateAsync(successor, new CreateRoomRequest(Guid.NewGuid(), "previous-room", "asia"), default)).Data!.RoomInstanceId;
        var previousMatchId = (await rooms.PrepareMatchAsync(successor, previousRoomId, new PrepareRoomMatchRequest(Guid.NewGuid(), 2), default)).Data!.MatchId;
        var now = DateTime.UtcNow;
        var match = await db.MatchAuthorityBindings.SingleAsync(x => x.MatchId == matchId);
        match.Status = MatchAuthorityStatus.InMatch;
        match.LeaseExpiresAtUtc = now.AddSeconds(-1);
        var previousMatch = await db.MatchAuthorityBindings.SingleAsync(x => x.MatchId == previousMatchId);
        previousMatch.Status = MatchAuthorityStatus.InMatch;
        previousMatch.LeaseExpiresAtUtc = now.AddMinutes(matchExpired ? -2 : 2);
        var previousRoom = await db.RoomSessions.SingleAsync(x => x.Id == previousRoomId);
        previousRoom.LeaseExpiresAtUtc = now.AddMinutes(roomExpired ? -2 : 2);
        db.MatchPlayerBindings.AddRange(
            new MatchPlayerBinding { Id = Guid.NewGuid(), MatchId = matchId, UserId = host, JoinProofId = Guid.NewGuid(), FusionActorNumber = 1, Participated = true },
            new MatchPlayerBinding { Id = Guid.NewGuid(), MatchId = matchId, UserId = successor, JoinProofId = Guid.NewGuid(), FusionActorNumber = 2, Participated = true });
        await db.SaveChangesAsync();

        var request = new TakeoverMatchAuthorityRequest { FusionSessionName = "current-room", FusionActorNumber = 1 };
        var transfer = await authority.TakeoverAsync(successor, matchId, request, default);
        bool canTransfer = roomExpired && matchExpired;
        Assert.Equal(canTransfer, transfer.IsSuccess);
        db.ChangeTracker.Clear();

        var room = await db.RoomSessions.SingleAsync(x => x.Id == roomId);
        match = await db.MatchAuthorityBindings.SingleAsync(x => x.MatchId == matchId);
        Assert.Equal(canTransfer ? successor : host, room.HostUserId);
        Assert.Equal(room.HostUserId, match.HostUserId);
        var oldReservation = await db.RoomSessions.SingleAsync(x => x.Id == previousRoomId);
        Assert.Equal(canTransfer ? "ROOM_LEASE_EXPIRED" : null, oldReservation.CloseReason);
        Assert.Equal(canTransfer, oldReservation.ClosedAtUtc.HasValue);
        Assert.Equal(MatchAuthorityStatus.InMatch,
            (await db.MatchAuthorityBindings.SingleAsync(x => x.MatchId == previousMatchId)).Status);
        if (canTransfer)
        {
            Assert.Equal(room.LeaseExpiresAtUtc, match.LeaseExpiresAtUtc);
            Assert.True((await rooms.SyncHostAfterTakeoverAsync(successor, roomId, default)).IsSuccess);
            Assert.True((await authority.TakeoverAsync(successor, matchId, request, default)).IsSuccess);
        }
        else
        {
            Assert.Equal(matchExpired ? ErrorCodes.Conflict : ErrorCodes.AccountAlreadyInActiveMatch, transfer.ErrorCode);
            Assert.Null((await db.MatchPlayerBindings.SingleAsync(x => x.MatchId == matchId && x.UserId == host)).DisconnectedAtUtc);
        }
    }

    [Fact]
    public async Task CompletedRoomCanTransferToRosterMemberWithoutChangingTheEndedMatch()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        var host = AddPlayer("old-host");
        var successor = AddPlayer("new-host");
        var stranger = AddPlayer("stranger");
        await db.SaveChangesAsync();
        var rooms = new RoomSessionService(db);
        var roomId = (await rooms.CreateAsync(host, new CreateRoomRequest(Guid.NewGuid(), "handoff", "asia"), default)).Data!.RoomInstanceId;
        var matchId = (await rooms.PrepareMatchAsync(host, roomId, new PrepareRoomMatchRequest(Guid.NewGuid(), 2), default)).Data!.MatchId;
        Assert.True((await rooms.ActivateAsync(host, roomId, new ActivateRoomRequest("asia"), default)).IsSuccess);
        Assert.True((await rooms.ConfirmPublicationAsync(host, roomId, matchId, default)).IsSuccess);
        var match = await db.MatchAuthorityBindings.SingleAsync(item => item.MatchId == matchId);
        match.Status = MatchAuthorityStatus.Ended;
        db.Add(new MatchPlayerBinding { Id = Guid.NewGuid(), MatchId = matchId, UserId = successor,
            FusionActorNumber = 2, Participated = true });
        await db.SaveChangesAsync();

        Assert.Equal(ErrorCodes.MatchAuthorityTakeoverNotReady,
            (await rooms.SyncHostAfterTakeoverAsync(successor, roomId, default, matchId)).ErrorCode);
        var room = await db.RoomSessions.SingleAsync(item => item.Id == roomId);
        room.LeaseExpiresAtUtc = DateTime.UtcNow.AddSeconds(-1);
        var staleRoomId = (await rooms.CreateAsync(successor, new CreateRoomRequest(Guid.NewGuid(), "stale-handoff", "asia"), default)).Data!.RoomInstanceId;
        await db.RoomSessions.Where(item => item.Id == staleRoomId)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.LeaseExpiresAtUtc, DateTime.UtcNow.AddSeconds(-1)));
        await db.SaveChangesAsync();
        Assert.False((await rooms.SyncHostAfterTakeoverAsync(stranger, roomId, default, matchId)).IsSuccess);
        Assert.False((await rooms.SyncHostAfterTakeoverAsync(successor, roomId, default, Guid.NewGuid())).IsSuccess);
        Assert.True((await rooms.SyncHostAfterTakeoverAsync(successor, roomId, default, matchId)).IsSuccess);
        Assert.NotNull((await db.RoomSessions.AsNoTracking().SingleAsync(item => item.Id == staleRoomId)).ClosedAtUtc);
        Assert.True((await rooms.SyncHostAfterTakeoverAsync(successor, roomId, default, matchId)).IsSuccess);
        Assert.True((await rooms.ActivateAsync(successor, roomId, new ActivateRoomRequest(""), default)).IsSuccess);
        Assert.False((await rooms.ActivateAsync(successor, roomId, new ActivateRoomRequest("eu"), default)).IsSuccess);
        Assert.Equal(host, match.HostUserId);
        Assert.Equal(MatchAuthorityStatus.Ended, match.Status);

        var next = await rooms.PrepareMatchAsync(successor, roomId, new PrepareRoomMatchRequest(Guid.NewGuid(), 2), default);
        Assert.True(next.IsSuccess);
        Assert.NotEqual(matchId, next.Data!.MatchId);
        Assert.False((await rooms.SyncHostAfterTakeoverAsync(successor, roomId, default, matchId)).IsSuccess);

        Guid AddPlayer(string name)
        {
            var id = Guid.NewGuid();
            db.Users.Add(new User { Id = id, Username = name, Email = name + "@test.invalid", PasswordHash = "hash",
                Role = UserRole.PLAYER, Status = UserStatus.ACTIVE });
            return id;
        }
    }

    [Fact]
    public async Task RoomSurvivesMatchesAndCloseRevokesItsCurrentMatch()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        var host = Guid.NewGuid();
        var admin = Guid.NewGuid();
        db.Users.AddRange(new User { Id = host, Username = "room-host", Email = "room-host@test.invalid", PasswordHash = "hash", Role = UserRole.PLAYER, Status = UserStatus.ACTIVE },
            new User { Id = admin, Username = "room-admin", Email = "room-admin@test.invalid", PasswordHash = "hash", Role = UserRole.ADMIN, Status = UserStatus.ACTIVE });
        await db.SaveChangesAsync();
        var rooms = new RoomSessionService(db);
        var create = new CreateRoomRequest(Guid.NewGuid(), "room-1", "asia");
        var first = await rooms.CreateAsync(host, create, default);
        Assert.True(first.IsSuccess);
        Assert.Equal(first.Data!.RoomInstanceId, (await rooms.CreateAsync(host, create, default)).Data!.RoomInstanceId);
        Assert.False((await rooms.CreateAsync(Guid.NewGuid(), new CreateRoomRequest(Guid.NewGuid(), "room-1", "asia"), default)).IsSuccess);
        var roomId = first.Data.RoomInstanceId;
        Assert.Single((await rooms.ListForAdminAsync(admin, default)).Data!);
        Assert.Single((await rooms.ListForAdminAsync(admin, default, "ROOM-1")).Data!);
        Assert.Empty((await rooms.ListForAdminAsync(admin, default, "different-code")).Data!);
        Assert.Empty((await rooms.ListForAdminAsync(admin, default, activeOnly: true)).Data!);
        Assert.False((await rooms.ListForAdminAsync(host, default)).IsSuccess);
        Assert.Equal(roomId, (await rooms.GetForAdminAsync(admin, roomId, default)).Data!.RoomInstanceId);
        var requestA = new PrepareRoomMatchRequest(Guid.NewGuid(), 4);
        var matchA = (await rooms.PrepareMatchAsync(host, roomId, requestA, default)).Data!.MatchId;
        Assert.Equal(matchA, (await rooms.PrepareMatchAsync(host, roomId, requestA, default)).Data!.MatchId);
        Assert.False((await rooms.PrepareMatchAsync(host, roomId, new PrepareRoomMatchRequest(Guid.NewGuid(), 4), default)).IsSuccess);
        Assert.False((await rooms.ConfirmPublicationAsync(host, roomId, matchA, default)).IsSuccess);
        Assert.True((await rooms.ActivateAsync(host, roomId, new ActivateRoomRequest("asia"), default)).IsSuccess);
        Assert.Equal(roomId, Assert.Single((await rooms.ListForAdminAsync(admin, default, activeOnly: true)).Data!).RoomInstanceId);
        Assert.True((await rooms.ConfirmPublicationAsync(host, roomId, matchA, default)).IsSuccess);
        var ended = await db.MatchAuthorityBindings.SingleAsync(x => x.MatchId == matchA);
        ended.Status = MatchAuthorityStatus.Ended;
        await db.SaveChangesAsync();
        var matchB = (await rooms.PrepareMatchAsync(host, roomId, new PrepareRoomMatchRequest(Guid.NewGuid(), 4), default)).Data!.MatchId;
        Assert.NotEqual(matchA, matchB);
        Assert.Equal(matchA, (await rooms.PrepareMatchAsync(host, roomId, requestA, default)).Data!.MatchId);
        Assert.False((await rooms.ConfirmPublicationAsync(host, roomId, matchA, default)).IsSuccess);
        var close = new CloseRoomRequest(Guid.NewGuid(), "Admin closed this room");
        Assert.True((await rooms.CloseAsync(admin, roomId, close, default)).IsSuccess);
        var pendingAdminClose = (await rooms.GetForAdminAsync(admin, roomId, default)).Data!;
        Assert.True(pendingAdminClose.AdminCloseRequested);
        Assert.Null(pendingAdminClose.HostExecutedAtUtc);
        Assert.True(Assert.Single((await rooms.ListForAdminAsync(admin, default)).Data!).AdminCloseRequested);
        Assert.True((await rooms.GetCloseStatusAsync(host, roomId, default)).Data!.Closed);
        Assert.False((await rooms.GetCloseStatusAsync(Guid.NewGuid(), roomId, default)).IsSuccess);
        Assert.False((await rooms.AckCloseAsync(Guid.NewGuid(), roomId, default)).IsSuccess);
        Assert.True((await rooms.AckCloseAsync(host, roomId, default)).IsSuccess);
        Assert.True((await rooms.AckCloseAsync(host, roomId, default)).IsSuccess);
        Assert.NotNull((await rooms.GetForAdminAsync(admin, roomId, default)).Data!.HostExecutedAtUtc);
        Assert.True((await rooms.CloseAsync(admin, roomId, close, default)).IsSuccess);
        Assert.False((await rooms.ActivateAsync(host, roomId, null, default)).IsSuccess);
        Assert.False((await rooms.PrepareMatchAsync(host, roomId, new PrepareRoomMatchRequest(Guid.NewGuid(), 4), default)).IsSuccess);
        Assert.False((await rooms.ConfirmPublicationAsync(host, roomId, matchB, default)).IsSuccess);
        Assert.Equal(MatchAuthorityStatus.Ended, (await db.MatchAuthorityBindings.SingleAsync(x => x.MatchId == matchB)).Status);
    }

    [Fact]
    public async Task ExpiredRoomLeaseReleasesNameAndHostReservation()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        var host = Guid.NewGuid();
        var rooms = new RoomSessionService(db);
        var first = (await rooms.CreateAsync(host, new CreateRoomRequest(Guid.NewGuid(), "room-reuse", "auto"), default)).Data!;
        await db.RoomSessions.Where(x => x.Id == first.RoomInstanceId)
            .ExecuteUpdateAsync(update => update.SetProperty(x => x.LeaseExpiresAtUtc, DateTime.UtcNow.AddSeconds(-1)));
        var second = await rooms.CreateAsync(host, new CreateRoomRequest(Guid.NewGuid(), "room-reuse", "auto"), default);
        Assert.True(second.IsSuccess);
        Assert.NotEqual(first.RoomInstanceId, second.Data!.RoomInstanceId);
        Assert.NotNull((await db.RoomSessions.AsNoTracking().SingleAsync(x => x.Id == first.RoomInstanceId)).ClosedAtUtc);
    }

    [Fact]
    public async Task HostReleaseClosesRoomWithoutAdminAction()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        var host = Guid.NewGuid();
        var rooms = new RoomSessionService(db);
        var first = (await rooms.CreateAsync(host, new CreateRoomRequest(Guid.NewGuid(), "host-left", "auto"), default)).Data!;
        Assert.False((await rooms.ReleaseAsync(Guid.NewGuid(), first.RoomInstanceId, default)).IsSuccess);
        Assert.True((await rooms.ReleaseAsync(host, first.RoomInstanceId, default)).IsSuccess);
        Assert.False((await rooms.GetCloseStatusAsync(host, first.RoomInstanceId, default)).Data!.Closed);
        Assert.True((await rooms.ReleaseAsync(host, first.RoomInstanceId, default)).IsSuccess);
        Assert.True((await rooms.CreateAsync(host, new CreateRoomRequest(Guid.NewGuid(), "host-left", "auto"), default)).IsSuccess);
        Assert.Empty(db.AdminModerationActions);
    }
}
