namespace EchoProtocol.Api.DTOs.Auth;

public sealed record GameHeartbeatRequest(Guid? SessionId, GameQualityWindowRequest? Quality = null);
