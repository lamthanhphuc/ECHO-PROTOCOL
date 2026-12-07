using EchoProtocol.Api.Enums;

namespace EchoProtocol.Api.Entities;

public sealed class MatchAuthorityBinding
{
    public Guid MatchId { get; set; }
    public Guid? RoomSessionId { get; set; }
    public Guid? RoomMatchRequestId { get; set; }
    public string FusionSessionName { get; set; } = string.Empty;
    [System.ComponentModel.DataAnnotations.ConcurrencyCheck]
    public Guid HostUserId { get; set; }
    public int MaxPlayers { get; set; }
    public string? MapId { get; set; }
    public string? Difficulty { get; set; }
    public string? ResolutionMode { get; set; }
    public string? BalanceSource { get; set; }
    public string? BalanceBuildVersion { get; set; }
    public string? AdaptivePolicyConfigVersion { get; set; }
    public string? BalanceProtocolVersion { get; set; }
    public string? BalanceVersion { get; set; }
    [System.ComponentModel.DataAnnotations.MaxLength(80)]
    public string? SalvageRulesVersion { get; set; }
    public string? BalanceHash { get; set; }
    public string MatchDataPolicy { get; set; } = "STANDARD";
    [System.ComponentModel.DataAnnotations.MaxLength(16)]
    public string? MatchPurpose { get; set; }
    public string? RewardPolicyVersion { get; set; }
    public string? ProgressionPolicyVersion { get; set; }
    public string? RewardConfigurationJson { get; set; }
    public MatchAuthorityStatus Status { get; set; }
    public DateTime LeaseExpiresAtUtc { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public DateTime? StartedAtUtc { get; set; }
    public DateTime? EndedAtUtc { get; set; }

    public User? HostUser { get; set; }
    public ICollection<MatchPlayerBinding> Players { get; set; } = [];
    public MatchResult? Result { get; set; }
}
