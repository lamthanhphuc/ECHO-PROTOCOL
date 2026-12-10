using System.Text.Json.Serialization;

namespace EchoProtocol.Api.Entities;

public sealed class AdminModerationAction
{
    public Guid Id { get; set; }
    public Guid TargetId { get; set; }
    public Guid? TargetUserId { get; set; }
    public string Action { get; set; } = "";
    public Guid AdminUserId { get; set; }
    public string Reason { get; set; } = "";
    [JsonIgnore] public string? EconomyBeforeJson { get; set; }
    [JsonIgnore] public string? EconomyAfterJson { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? HostExecutedAtUtc { get; set; }
}
