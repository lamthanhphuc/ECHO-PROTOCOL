using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace EchoProtocol.Api.Entities;

[PrimaryKey(nameof(ProductReference), nameof(Revision))]
[Index(nameof(ChangedAtUtc))]
public sealed class PaymentPackageVersion
{
    [MaxLength(128)] public required string ProductReference { get; init; }
    public int Revision { get; init; }
    [MaxLength(100)] public required string DisplayName { get; init; }
    public int Amount { get; init; }
    public int WalletCredit { get; init; }
    public bool IsActive { get; init; }
    public Guid AdminUserId { get; init; }
    public DateTime ChangedAtUtc { get; init; }
    public string? PreviousJson { get; init; }
}
