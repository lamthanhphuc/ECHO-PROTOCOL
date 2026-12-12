namespace EchoProtocol.Api.Entities;

public sealed class GameActivityDay
{
    public Guid UserId { get; init; }
    public DateOnly ObservedOn { get; init; }
}
