namespace EchoProtocol.Api.DTOs.Admin;

public sealed record AdminRoomActivityResponse(DateOnly From, DateOnly Through, int ClosedRooms, int ClosedWithoutMatch,
    IReadOnlyList<AdminRoomClosureCount> ClosuresByReason, IReadOnlyList<AdminRoomRegionCount> Regions);

public sealed record AdminRoomClosureCount(string Reason, int Count);
public sealed record AdminRoomRegionCount(string? Region, int Rooms, int Matches);
