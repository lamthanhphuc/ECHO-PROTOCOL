using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace EchoProtocol.Api.DTOs.Payments;

public sealed record PaymentPackage(string ProductReference, int Revision, string DisplayName,
    decimal Amount, int WalletCredit, bool IsActive);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class SavePaymentPackage
{
    [Required, MaxLength(128)] public string ProductReference { get; init; } = "";
    [Required, Range(-1, int.MaxValue - 1)] public int? ExpectedRevision { get; init; }
    [Required, MaxLength(100)] public string DisplayName { get; init; } = "";
    [Range(1, int.MaxValue)] public int Amount { get; init; }
    [Range(1, int.MaxValue)] public int WalletCredit { get; init; }
    [Required] public bool? IsActive { get; init; }
}
